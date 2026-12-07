using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace AvatarTransmute
{
    /// <summary>
    /// Collects inclusive timings for one synchronous material export. The exporter
    /// completes and clears the session in its finally block; delayCall is a fallback.
    /// </summary>
    internal static class MaterialTiming
    {
        private static readonly string[] TimingNames =
        {
            "atlasCompare", "comparisonReuse", "atlasWrite", "atlasCompose", "lilBake", "shadeBake", "shadowFit",
            "matcap", "matcapCompose", "lightLimit", "texReadback", "pngHash", "pngEncode", "pngDecode",
            "representative", "maskAverage", "hairMask", "normalMap", "rim", "outline"
        };

        private static readonly string[] CounterNames =
        {
            "texturePng", "lilBakePixels", "shadeBake", "shadowFit", "shadowMean", "lightLimit",
            "representative", "maskAverage", "matcapComposeCache", "comparisonMaterial", "pngContent"
        };

        private readonly struct PngContentKey : IEquatable<PngContentKey>
        {
            private readonly int width, height, format;
            private readonly ColorSpace colorSpace;
            private readonly bool linear;
            private readonly ulong pixelHash;

            internal PngContentKey(Texture2D texture, bool linear, ulong pixelHash)
                : this(texture.width, texture.height, (int)texture.format, linear, pixelHash)
            {
            }

            internal PngContentKey(int width, int height, int format, bool linear, ulong pixelHash)
            {
                this.width = width;
                this.height = height;
                this.format = format;
                colorSpace = QualitySettings.activeColorSpace;
                this.linear = linear;
                this.pixelHash = pixelHash;
            }

            public bool Equals(PngContentKey other) => width == other.width && height == other.height &&
                format == other.format && colorSpace == other.colorSpace && linear == other.linear &&
                pixelHash == other.pixelHash;

            public override bool Equals(object obj) => obj is PngContentKey other && Equals(other);

            public override int GetHashCode()
            {
                unchecked
                {
                    int hash = width;
                    hash = hash * 397 ^ height;
                    hash = hash * 397 ^ format;
                    hash = hash * 397 ^ (int)colorSpace;
                    hash = hash * 397 ^ (linear ? 1 : 0);
                    hash = hash * 397 ^ (int)pixelHash;
                    return hash * 397 ^ (int)(pixelHash >> 32);
                }
            }
        }

        private sealed class PngContentEntry
        {
            internal PngContentKey key;
            internal ulong hash2;
            internal byte[] png;
            internal long entryBytes;
        }

        private static readonly Dictionary<string, long> elapsedTicks = new Dictionary<string, long>();
        private static readonly Dictionary<string, int> counters = new Dictionary<string, int>();
        private static readonly List<Action> cleanupActions = new List<Action>();
        private static readonly HashSet<Action> cleanupSet = new HashSet<Action>();
        private static readonly HashSet<Material> duplicateBakeMaterials = new HashSet<Material>();
        private static readonly Dictionary<PngContentKey, List<PngContentEntry>> pngContentCache =
            new Dictionary<PngContentKey, List<PngContentEntry>>();
        private static readonly Queue<PngContentEntry> pngContentFifo = new Queue<PngContentEntry>();
        private const long MaxPngContentCacheBytes = 64L * 1024 * 1024;
        private const long MaxPngContentEntryBytes = 20L * 1024 * 1024;
        private const int MaxPngContentEntries = 256;
        private static long pngContentCacheBytes;
        private static int pngContentCacheEntries;
        private static bool active;
        private static int session;

        internal static bool IsActive => active;

        internal static void CompleteExport() => Complete();

        internal static void BeginExport()
        {
            if (active) Complete();

            active = true;
            session++;
            elapsedTicks.Clear();
            counters.Clear();
            cleanupActions.Clear();
            cleanupSet.Clear();
            duplicateBakeMaterials.Clear();
            deferredPngs.Clear();
            deferPngEncoding = false;
            EditorApplication.delayCall -= CompleteOnDelayCall;
            EditorApplication.delayCall += CompleteOnDelayCall;
        }

        internal static Scope Measure(string name, bool enabled = true)
        {
            return active && enabled
                ? new Scope(name, session, Stopwatch.GetTimestamp())
                : default;
        }

        private sealed class DeferredPngEntry
        {
            internal ulong hash1;
            internal ulong hash2;
            internal int width;
            internal int height;
            internal System.Threading.Tasks.Task<byte[]> task;
        }

        private static readonly object pngCacheLock = new object();
        private static readonly System.Threading.SemaphoreSlim pngEncodeConcurrency =
            new System.Threading.SemaphoreSlim(Math.Max(2, Environment.ProcessorCount - 2));
        private static readonly Dictionary<byte[], DeferredPngEntry> deferredPngs =
            new Dictionary<byte[], DeferredPngEntry>(ReferenceEqualityComparer<byte[]>.Instance);
        private static bool deferPngEncoding;

        internal static bool DeferPngEncoding
        {
            get => deferPngEncoding;
            set => deferPngEncoding = value;
        }

        internal static bool IsDeferredPng(byte[] png) => png != null && deferredPngs.ContainsKey(png);

        internal static bool TryGetDeferredPng(byte[] png, out ulong hash1, out ulong hash2, out System.Threading.Tasks.Task<byte[]> task)
        {
            return TryGetDeferredPng(png, out hash1, out hash2, out _, out _, out task);
        }

        internal static bool TryGetDeferredPng(byte[] png, out ulong hash1, out ulong hash2,
            out int width, out int height, out System.Threading.Tasks.Task<byte[]> task)
        {
            if (png != null && deferredPngs.TryGetValue(png, out var entry))
            {
                hash1 = entry.hash1;
                hash2 = entry.hash2;
                width = entry.width;
                height = entry.height;
                task = entry.task;
                return true;
            }
            hash1 = 0; hash2 = 0; width = 0; height = 0; task = null;
            return false;
        }

        internal static byte[] ResolvePng(byte[] png)
        {
            if (png != null && deferredPngs.TryGetValue(png, out var entry))
                return entry.task.GetAwaiter().GetResult();
            return png;
        }

        private static byte[] RegisterDeferredPng(
            ulong hash1, ulong hash2, Color32[] pixels, int width, int height,
            System.Threading.Tasks.Task<byte[]> task)
        {
            var token = new byte[16];
            deferredPngs[token] = new DeferredPngEntry
            {
                hash1 = hash1,
                hash2 = hash2,
                width = width,
                height = height,
                task = task
            };
            CacheDecodedPixels(token, pixels, width, height);
            RegisterCleanup(ClearDeferredPngs);
            return token;
        }

        private static void ClearDeferredPngs()
        {
            deferredPngs.Clear();
            deferPngEncoding = false;
        }

        internal static byte[] EncodeToPng(Color32[] pixels, int width, int height, bool linear = false)
        {
            if (pixels == null || width <= 0 || height <= 0 || pixels.Length != width * height)
                throw new ArgumentException("Invalid pixel buffer for PNG encoding.");

            PngContentKey key;
            ulong hash1, hash2;
            using (Measure("pngHash"))
            {
                hash1 = HashPixels128(pixels, out hash2);
                key = new PngContentKey(width, height, (int)TextureFormat.RGBA32, linear, hash1);
                byte[] cached;
                lock (pngCacheLock)
                    TryGetCachedPng(key, hash2, out cached);
                if (cached != null)
                {
                    Count("pngContent");
                    var clone = (byte[])cached.Clone();
                    if (active && deferPngEncoding)
                        return RegisterDeferredPng(hash1, hash2, (Color32[])pixels.Clone(), width, height,
                            System.Threading.Tasks.Task.FromResult(clone));
                    if (active) CacheDecodedPixels(clone, (Color32[])pixels.Clone(), width, height);
                    return clone;
                }
            }

            if (active && deferPngEncoding)
            {
                var capturedPixels = (Color32[])pixels.Clone();
                var capturedKey = key;
                var capturedHash2 = hash2;
                var task = System.Threading.Tasks.Task.Run(() =>
                {
                    pngEncodeConcurrency.Wait();
                    try
                    {
                        var encoded = FastPngEncoder.Encode(capturedPixels, width, height);
                        if (encoded != null)
                        {
                            lock (pngCacheLock)
                                CachePng(capturedKey, capturedHash2, encoded);
                        }
                        return encoded;
                    }
                    finally { pngEncodeConcurrency.Release(); }
                });
                return RegisterDeferredPng(hash1, hash2, capturedPixels, width, height, task);
            }

            byte[] png;
            using (Measure("pngEncode"))
                png = FastPngEncoder.Encode(pixels, width, height);
            if (png != null)
            {
                lock (pngCacheLock)
                    CachePng(key, hash2, png);
                if (active) CacheDecodedPixels(png, (Color32[])pixels.Clone(), width, height);
            }
            return png;
        }

        internal static byte[] EncodeToPng(Texture2D texture)
        {
            return EncodeToPng(texture, false);
        }

        internal static byte[] EncodeToPng(Texture2D texture, bool linear)
        {
            if (texture.format != TextureFormat.RGBA32)
            {
                using (Measure("pngEncode"))
                    return texture.EncodeToPNG();
            }

            Color32[] pixels = null;
            PngContentKey key = default;
            ulong hash2 = 0;
            using (Measure("pngHash"))
            {
                try
                {
                    pixels = texture.GetPixels32();
                    ulong hash1 = HashPixels128(pixels, out hash2);
                    key = new PngContentKey(texture, linear, hash1);
                    byte[] cached;
                    lock (pngCacheLock)
                        TryGetCachedPng(key, hash2, out cached);
                    if (cached != null)
                    {
                        Count("pngContent");
                        var clone = (byte[])cached.Clone();
                        if (active) CacheDecodedPixels(clone, pixels, texture.width, texture.height);
                        return clone;
                    }
                }
                catch (Exception)
                {
                    // Preserve the original encoder path for any texture that cannot be
                    // read through GetPixels32; EncodeToPNG remains the authority.
                    pixels = null;
                }
            }

            byte[] png;
            using (Measure("pngEncode"))
                png = pixels != null
                    ? FastPngEncoder.Encode(pixels, texture.width, texture.height)
                    : texture.EncodeToPNG();
            if (pixels != null && png != null)
            {
                lock (pngCacheLock)
                    CachePng(key, hash2, png);
                if (active) CacheDecodedPixels(png, pixels, texture.width, texture.height);
            }
            return png;
        }

        private struct DecodedPixelsEntry
        {
            internal Color32[] pixels;
            internal int width;
            internal int height;
        }

        private sealed class ReferenceEqualityComparer<T> : IEqualityComparer<T> where T : class
        {
            internal static readonly ReferenceEqualityComparer<T> Instance = new ReferenceEqualityComparer<T>();
            public bool Equals(T x, T y) => ReferenceEquals(x, y);
            public int GetHashCode(T obj) => RuntimeHelpers.GetHashCode(obj);
        }

        private static readonly Dictionary<byte[], DecodedPixelsEntry> decodedPixelCache =
            new Dictionary<byte[], DecodedPixelsEntry>(ReferenceEqualityComparer<byte[]>.Instance);
        private static readonly Queue<byte[]> decodedPixelFifo = new Queue<byte[]>();
        private const long MaxDecodedPixelCacheBytes = 64L * 1024 * 1024;
        private static long decodedPixelCacheBytes;

        internal static bool TryGetPixels(byte[] png, out Color32[] pixels, out int width, out int height)
        {
            pixels = null;
            width = 0;
            height = 0;
            if (png == null || png.Length == 0) return false;
            if (active && decodedPixelCache.TryGetValue(png, out var cached))
            {
                pixels = cached.pixels;
                width = cached.width;
                height = cached.height;
                return true;
            }
            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false, false);
            try
            {
                if (!LoadPng(tex, png)) return false;
                pixels = tex.GetPixels32();
                width = tex.width;
                height = tex.height;
                if (active) CacheDecodedPixels(png, pixels, width, height);
                return true;
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(tex);
            }
        }

        internal static void RegisterDecodedPixels(byte[] png, Color32[] pixels, int width, int height)
        {
            if (active) CacheDecodedPixels(png, pixels, width, height);
        }

        private static void CacheDecodedPixels(byte[] png, Color32[] pixels, int width, int height)
        {
            if (png == null || pixels == null || decodedPixelCache.ContainsKey(png)) return;
            long byteSize = (long)pixels.Length * 4;
            if (byteSize > 32L * 1024 * 1024) return;
            while (decodedPixelFifo.Count > 0 && decodedPixelCacheBytes + byteSize > MaxDecodedPixelCacheBytes)
            {
                var oldest = decodedPixelFifo.Dequeue();
                if (decodedPixelCache.TryGetValue(oldest, out var evicted))
                {
                    decodedPixelCache.Remove(oldest);
                    decodedPixelCacheBytes -= (long)evicted.pixels.Length * 4;
                }
            }
            if (decodedPixelCacheBytes + byteSize > MaxDecodedPixelCacheBytes) return;
            decodedPixelCache[png] = new DecodedPixelsEntry { pixels = pixels, width = width, height = height };
            decodedPixelFifo.Enqueue(png);
            decodedPixelCacheBytes += byteSize;
            RegisterCleanup(ClearDecodedPixelCache);
        }

        internal static bool LoadPngGpuOnly(Texture2D texture, byte[] png)
        {
            if (active && png != null && decodedPixelCache.TryGetValue(png, out var cached))
            {
                texture.Reinitialize(cached.width, cached.height, TextureFormat.RGBA32, false);
                var raw = texture.GetRawTextureData<Color32>();
                raw.CopyFrom(cached.pixels);
                texture.Apply(false, true);
                return true;
            }
            png = ResolvePng(png);
            using (Measure("pngDecode"))
                return texture.LoadImage(png, true);
        }

        internal static bool LoadPng(Texture2D texture, byte[] png)
        {
            if (active && png != null && decodedPixelCache.TryGetValue(png, out var cached))
            {
                texture.Reinitialize(cached.width, cached.height, TextureFormat.RGBA32, false);
                texture.SetPixels32(cached.pixels);
                texture.Apply(false, false);
                return true;
            }
            png = ResolvePng(png);
            using (Measure("pngDecode"))
                return texture.LoadImage(png);
        }

        internal static void Count(string name)
        {
            if (!active) return;
            counters.TryGetValue(name, out int count);
            counters[name] = count + 1;
        }

        internal static void RegisterCleanup(Action cleanup)
        {
            if (!active || cleanup == null || !cleanupSet.Add(cleanup)) return;
            cleanupActions.Add(cleanup);
        }

        private static ulong HashPixels128(Color32[] pixels, out ulong hash2)
        {
            unchecked
            {
                ulong h1 = 14695981039346656037UL;
                ulong h2 = 0x9E3779B97F4A7C15UL ^ (ulong)pixels.Length;
                const ulong p1 = 1099511628211UL;
                const ulong p2 = 0xBF58476D1CE4E5B9UL;
                var span64 = MemoryMarshal.Cast<Color32, ulong>(pixels.AsSpan());
                for (int i = 0; i < span64.Length; i++)
                {
                    ulong v = span64[i];
                    h1 = (h1 ^ v) * p1;
                    h2 = ((h2 + v) * p2) ^ (h2 >> 27);
                }
                if ((pixels.Length & 1) != 0)
                {
                    var last = pixels[pixels.Length - 1];
                    ulong packed = (uint)(last.r | (last.g << 8) | (last.b << 16) | (last.a << 24));
                    h1 = (h1 ^ packed) * p1;
                    h2 = ((h2 + packed) * p2) ^ (h2 >> 27);
                }
                h2 ^= h2 >> 31;
                h2 *= 0x94D049BB133111EBUL;
                h2 ^= h2 >> 31;
                hash2 = h2;
                return h1;
            }
        }

        private static bool TryGetCachedPng(PngContentKey key, ulong hash2, out byte[] png)
        {
            png = null;
            if (!pngContentCache.TryGetValue(key, out var entries)) return false;
            for (int entryIndex = 0; entryIndex < entries.Count; entryIndex++)
            {
                var entry = entries[entryIndex];
                if (entry.hash2 == hash2)
                {
                    png = entry.png;
                    return true;
                }
            }
            return false;
        }

        private static void CachePng(PngContentKey key, ulong hash2, byte[] png)
        {
            long entryBytes = png.Length + 64L;
            if (entryBytes > MaxPngContentEntryBytes)
                return;

            while (pngContentFifo.Count > 0 &&
                (pngContentCacheEntries >= MaxPngContentEntries || pngContentCacheBytes + entryBytes > MaxPngContentCacheBytes))
            {
                var oldest = pngContentFifo.Dequeue();
                if (pngContentCache.TryGetValue(oldest.key, out var list))
                {
                    list.Remove(oldest);
                    if (list.Count == 0) pngContentCache.Remove(oldest.key);
                }
                pngContentCacheBytes -= oldest.entryBytes;
                pngContentCacheEntries--;
            }

            if (pngContentCacheBytes + entryBytes > MaxPngContentCacheBytes)
                return;

            if (!pngContentCache.TryGetValue(key, out var entries))
            {
                entries = new List<PngContentEntry>();
                pngContentCache.Add(key, entries);
            }
            var entry = new PngContentEntry { key = key, hash2 = hash2, png = (byte[])png.Clone(), entryBytes = entryBytes };
            entries.Add(entry);
            pngContentFifo.Enqueue(entry);
            pngContentCacheBytes += entryBytes;
            pngContentCacheEntries++;
        }

        private static void ClearDecodedPixelCache()
        {
            decodedPixelCache.Clear();
            decodedPixelFifo.Clear();
            decodedPixelCacheBytes = 0;
        }

        internal static void ClearPersistentCaches()
        {
            lock (pngCacheLock)
            {
                pngContentCache.Clear();
                pngContentFifo.Clear();
                pngContentCacheBytes = 0;
                pngContentCacheEntries = 0;
            }
            ClearDecodedPixelCache();
        }

        internal static void MarkMaterialForDuplicateBake(Material material)
        {
            if (!active || !material || !duplicateBakeMaterials.Add(material)) return;
            RegisterCleanup(ClearDuplicateBakeMaterials);
        }

        internal static bool ShouldCacheDuplicateBake(Material material) =>
            active && material && duplicateBakeMaterials.Contains(material);

        private static void ClearDuplicateBakeMaterials() => duplicateBakeMaterials.Clear();

        private static void CompleteOnDelayCall()
        {
            EditorApplication.delayCall -= CompleteOnDelayCall;
            Complete();
        }

        private static void Complete()
        {
            if (!active) return;
            active = false;
            deferPngEncoding = false;
            deferredPngs.Clear();
            EditorApplication.delayCall -= CompleteOnDelayCall;

            var line = new StringBuilder("[AvatarTransmute] material timing:");
            foreach (var name in TimingNames)
            {
                elapsedTicks.TryGetValue(name, out long ticks);
                double seconds = ticks / (double)Stopwatch.Frequency;
                line.Append(' ').Append(name).Append('=')
                    .Append(seconds.ToString("F3", CultureInfo.InvariantCulture)).Append('s');
            }
            line.Append(" cacheHits(");
            for (int i = 0; i < CounterNames.Length; i++)
            {
                if (i > 0) line.Append(' ');
                var name = CounterNames[i];
                counters.TryGetValue(name, out int count);
                line.Append(name).Append('=').Append(count);
            }
            line.Append(')');
            UnityEngine.Debug.Log(line.ToString());

            for (int i = 0; i < cleanupActions.Count; i++)
            {
                try { cleanupActions[i](); }
                catch (Exception exception) { UnityEngine.Debug.LogException(exception); }
            }
            cleanupActions.Clear();
            cleanupSet.Clear();
        }

        private static void AddTicks(string name, int scopeSession, long ticks)
        {
            if (!active || scopeSession != session) return;
            elapsedTicks.TryGetValue(name, out long previous);
            elapsedTicks[name] = previous + ticks;
        }

        internal readonly struct Scope : IDisposable
        {
            private readonly string name;
            private readonly int scopeSession;
            private readonly long started;

            internal Scope(string name, int scopeSession, long started)
            {
                this.name = name;
                this.scopeSession = scopeSession;
                this.started = started;
            }

            public void Dispose()
            {
                if (name != null)
                    AddTicks(name, scopeSession, Stopwatch.GetTimestamp() - started);
            }
        }
    }
}
