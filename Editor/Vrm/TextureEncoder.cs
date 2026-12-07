using System;
using System.Collections.Generic;
using UnityEngine;

namespace AvatarTransmute
{
    internal static class TextureEncoder
    {
        private readonly struct PngKey : IEquatable<PngKey>
        {
            private readonly Texture texture;
            private readonly int maxSize, width, height, anisoLevel;
            private readonly bool normal, linear;
            private readonly FilterMode filterMode;
            private readonly TextureWrapMode wrapU, wrapV;
            private readonly float mipMapBias;

            internal PngKey(Texture texture, int maxSize, bool normal)
            {
                this.texture = texture;
                this.maxSize = maxSize;
                this.normal = normal;
                width = texture.width;
                height = texture.height;
                anisoLevel = texture.anisoLevel;
                filterMode = texture.filterMode;
                wrapU = texture.wrapModeU;
                wrapV = texture.wrapModeV;
                mipMapBias = texture.mipMapBias;
                linear = QualitySettings.activeColorSpace == ColorSpace.Linear;
            }

            public bool Equals(PngKey other) => object.ReferenceEquals(texture, other.texture) &&
                maxSize == other.maxSize && normal == other.normal && width == other.width && height == other.height &&
                anisoLevel == other.anisoLevel && filterMode == other.filterMode && wrapU == other.wrapU &&
                wrapV == other.wrapV && mipMapBias.Equals(other.mipMapBias) && linear == other.linear;

            public override bool Equals(object obj) => obj is PngKey other && Equals(other);

            public override int GetHashCode()
            {
                unchecked
                {
                    int hash = texture ? texture.GetInstanceID() : 0;
                    hash = hash * 397 ^ maxSize;
                    hash = hash * 397 ^ (normal ? 1 : 0);
                    hash = hash * 397 ^ width;
                    hash = hash * 397 ^ height;
                    hash = hash * 397 ^ anisoLevel;
                    hash = hash * 397 ^ (int)filterMode;
                    hash = hash * 397 ^ (int)wrapU;
                    hash = hash * 397 ^ (int)wrapV;
                    hash = hash * 397 ^ mipMapBias.GetHashCode();
                    return hash * 397 ^ (linear ? 1 : 0);
                }
            }
        }

        private struct PixelCacheEntry
        {
            internal Color32[] pixels;
            internal int width;
            internal int height;
        }

        private static readonly Dictionary<PngKey, byte[]> pngCache = new Dictionary<PngKey, byte[]>();
        private static readonly Dictionary<PngKey, PixelCacheEntry> pixelCache = new Dictionary<PngKey, PixelCacheEntry>();
        private const long MaxCachedPngBytes = 32L * 1024 * 1024;
        private const long MaxCachedPixelBytes = 64L * 1024 * 1024;
        private static long cachedPngBytes;
        private static long cachedPixelBytes;

        private static void ClearPngCache()
        {
            pngCache.Clear();
            pixelCache.Clear();
            cachedPngBytes = 0;
            cachedPixelBytes = 0;
        }

        private static Shader cachedReadbackShader;
        private static Shader GetReadbackShader() =>
            cachedReadbackShader ? cachedReadbackShader : (cachedReadbackShader = Shader.Find("Hidden/AvatarTransmute/TextureReadback"));

        internal static Color32[] ReadPixels(Texture texture, int maxSize, bool normal, out int width, out int height)
        {
            if (!(texture is Texture2D))
                throw new InvalidOperationException("VRM画像出力はTexture2Dのみ対応しています: " +
                                                    (texture ? texture.name : "(null)"));
            var key = new PngKey(texture, maxSize, normal);
            if (MaterialTiming.IsActive && pixelCache.TryGetValue(key, out var cached))
            {
                width = cached.width;
                height = cached.height;
                return cached.pixels;
            }
            float ratio = Mathf.Min(1f, (float)maxSize / Mathf.Max(texture.width, texture.height));
            width = Mathf.Max(1, Mathf.RoundToInt(texture.width * ratio));
            height = Mathf.Max(1, Mathf.RoundToInt(texture.height * ratio));
            var shader = GetReadbackShader();
            if (!shader)
                throw new InvalidOperationException("TextureReadback.shaderが見つかりません。");
            var material = new Material(shader);
            material.SetFloat("_NormalMap", normal ? 1 : 0);
            var rt = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32,
                                                normal ? RenderTextureReadWrite.Linear
                                                       : RenderTextureReadWrite.sRGB);
            var previous = RenderTexture.active;
            bool oldSRGB = GL.sRGBWrite;
            Texture2D read = null;
            try
            {
                GL.sRGBWrite = !normal && QualitySettings.activeColorSpace == ColorSpace.Linear;
                Color32[] pixels;
                using (MaterialTiming.Measure("texReadback"))
                {
                    Graphics.Blit(texture, rt, material);
                    RenderTexture.active = rt;
                    read = new Texture2D(width, height, TextureFormat.RGBA32, false, normal);
                    read.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                    pixels = read.GetRawTextureData<Color32>().ToArray();
                }
                long byteSize = (long)pixels.Length * 4;
                if (MaterialTiming.IsActive && byteSize <= 16L * 1024 * 1024 &&
                    cachedPixelBytes + byteSize <= MaxCachedPixelBytes)
                {
                    pixelCache[key] = new PixelCacheEntry { pixels = pixels, width = width, height = height };
                    cachedPixelBytes += byteSize;
                    MaterialTiming.RegisterCleanup(ClearPngCache);
                }
                return pixels;
            }
            finally
            {
                RenderTexture.active = previous;
                GL.sRGBWrite = oldSRGB;
                RenderTexture.ReleaseTemporary(rt);
                UnityEngine.Object.DestroyImmediate(material);
                if (read)
                    UnityEngine.Object.DestroyImmediate(read);
            }
        }

        public static byte[] Png(Texture texture, int maxSize, bool normal)
        {
            if (!(texture is Texture2D))
                throw new InvalidOperationException("VRM画像出力はTexture2Dのみ対応しています: " +
                                                    (texture ? texture.name : "(null)"));
            var key = new PngKey(texture, maxSize, normal);
            if (MaterialTiming.IsActive && pngCache.TryGetValue(key, out var cached))
            {
                MaterialTiming.Count("texturePng");
                if (MaterialTiming.IsDeferredPng(cached)) return cached;
                var clone = (byte[])cached.Clone();
                if (pixelCache.TryGetValue(key, out var px))
                    MaterialTiming.RegisterDecodedPixels(clone, px.pixels, px.width, px.height);
                return clone;
            }
            var pixels = ReadPixels(texture, maxSize, normal, out int width, out int height);
            var png = MaterialTiming.EncodeToPng(pixels, width, height, normal);
            if (MaterialTiming.IsActive && png != null)
            {
                if (MaterialTiming.IsDeferredPng(png))
                {
                    pngCache[key] = png;
                    MaterialTiming.RegisterCleanup(ClearPngCache);
                }
                else if (png.Length <= 8 * 1024 * 1024 && cachedPngBytes + png.Length <= MaxCachedPngBytes)
                {
                    pngCache[key] = (byte[])png.Clone();
                    cachedPngBytes += png.Length;
                    MaterialTiming.RegisterCleanup(ClearPngCache);
                }
            }
            return png;
        }
    }
}
