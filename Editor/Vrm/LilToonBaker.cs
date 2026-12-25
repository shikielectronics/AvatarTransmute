using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace AvatarTransmute
{
    internal static class LilToonBaker
    {
        private readonly struct BakedPixelsKey : IEquatable<BakedPixelsKey>
        {
            private readonly Material material;
            private readonly int maxSize, width, height;
            private readonly bool resetColorAlpha;
            private readonly ColorSpace colorSpace;

            internal BakedPixelsKey(Material material, int maxSize, int width, int height,
                bool resetColorAlpha, ColorSpace colorSpace)
            {
                this.material = material;
                this.maxSize = maxSize;
                this.width = width;
                this.height = height;
                this.resetColorAlpha = resetColorAlpha;
                this.colorSpace = colorSpace;
            }

            public bool Equals(BakedPixelsKey other) => object.ReferenceEquals(material, other.material) &&
                maxSize == other.maxSize && width == other.width && height == other.height &&
                resetColorAlpha == other.resetColorAlpha && colorSpace == other.colorSpace;

            public override bool Equals(object obj) => obj is BakedPixelsKey other && Equals(other);

            public override int GetHashCode()
            {
                unchecked
                {
                    int hash = material ? material.GetInstanceID() : 0;
                    hash = hash * 397 ^ maxSize;
                    hash = hash * 397 ^ width;
                    hash = hash * 397 ^ height;
                    hash = hash * 397 ^ (resetColorAlpha ? 1 : 0);
                    return hash * 397 ^ (int)colorSpace;
                }
            }
        }

        private struct BakedPixels
        {
            internal int width, height;
            internal Color32[] pixels;
        }

        private readonly struct ShadeCacheBaseKey : IEquatable<ShadeCacheBaseKey>
        {
            private readonly Material material;
            private readonly int maxSize;
            private readonly ColorSpace colorSpace;

            internal ShadeCacheBaseKey(Material material, int maxSize, ColorSpace colorSpace)
            {
                this.material = material;
                this.maxSize = maxSize;
                this.colorSpace = colorSpace;
            }

            public bool Equals(ShadeCacheBaseKey other) =>
                object.ReferenceEquals(material, other.material) && maxSize == other.maxSize &&
                colorSpace == other.colorSpace;

            public override bool Equals(object obj) => obj is ShadeCacheBaseKey other && Equals(other);

            public override int GetHashCode()
            {
                unchecked
                {
                    int hash = material ? material.GetInstanceID() : 0;
                    hash = hash * 397 ^ maxSize;
                    return hash * 397 ^ (int)colorSpace;
                }
            }
        }

        private sealed class ShadeCacheEntry
        {
            internal byte[] mainPng, outputPng;
        }

        private readonly struct SampleCacheKey : IEquatable<SampleCacheKey>
        {
            private readonly Texture texture;
            private readonly int maxSize;
            private readonly Color tint;
            private readonly bool linear;

            internal SampleCacheKey(Texture texture, int maxSize, Color tint)
            {
                this.texture = texture;
                this.maxSize = maxSize;
                this.tint = tint;
                linear = QualitySettings.activeColorSpace == ColorSpace.Linear;
            }

            public bool Equals(SampleCacheKey other) => object.ReferenceEquals(texture, other.texture) &&
                maxSize == other.maxSize && tint.r.Equals(other.tint.r) && tint.g.Equals(other.tint.g) &&
                tint.b.Equals(other.tint.b) && tint.a.Equals(other.tint.a) && linear == other.linear;

            public override bool Equals(object obj) => obj is SampleCacheKey other && Equals(other);

            public override int GetHashCode()
            {
                unchecked
                {
                    int hash = texture ? texture.GetInstanceID() : 0;
                    hash = hash * 397 ^ maxSize;
                    hash = hash * 397 ^ tint.r.GetHashCode();
                    hash = hash * 397 ^ tint.g.GetHashCode();
                    hash = hash * 397 ^ tint.b.GetHashCode();
                    hash = hash * 397 ^ tint.a.GetHashCode();
                    return hash * 397 ^ (linear ? 1 : 0);
                }
            }
        }

        private static readonly Dictionary<SampleCacheKey, Color> representativeCache =
            new Dictionary<SampleCacheKey, Color>();
        private static readonly Dictionary<SampleCacheKey, float> maskAverageCache =
            new Dictionary<SampleCacheKey, float>();
        private static readonly Dictionary<BakedPixelsKey, BakedPixels> bakedPixelsCache =
            new Dictionary<BakedPixelsKey, BakedPixels>();
        private static readonly Dictionary<ShadeCacheBaseKey, List<ShadeCacheEntry>> shadePngCache =
            new Dictionary<ShadeCacheBaseKey, List<ShadeCacheEntry>>();
        private const long MaxBakedPixelCacheBytes = 32L * 1024 * 1024;
        private static long bakedPixelCacheBytes;
        private const long MaxShadePngCacheBytes = 32L * 1024 * 1024;
        private static long shadePngCacheBytes;

        private static void ClearSampleCaches()
        {
            representativeCache.Clear();
            maskAverageCache.Clear();
            bakedPixelsCache.Clear();
            shadePngCache.Clear();
            bakedPixelCacheBytes = 0;
            shadePngCacheBytes = 0;
        }

        private static bool TryGetShadePng(ShadeCacheBaseKey key, byte[] mainPng, out byte[] outputPng)
        {
            outputPng = null;
            if (!shadePngCache.TryGetValue(key, out var entries)) return false;
            foreach (var entry in entries)
            {
                if (object.ReferenceEquals(entry.mainPng, mainPng))
                {
                    outputPng = (byte[])entry.outputPng.Clone();
                    return true;
                }
                if (entry.mainPng.Length != mainPng.Length) continue;
                int i = 0;
                while (i < mainPng.Length && entry.mainPng[i] == mainPng[i]) i++;
                if (i != mainPng.Length) continue;
                outputPng = (byte[])entry.outputPng.Clone();
                return true;
            }
            return false;
        }

        private static void CacheShadePng(ShadeCacheBaseKey key, byte[] mainPng, byte[] outputPng)
        {
            long entryBytes = (long)mainPng.Length + outputPng.Length;
            if (entryBytes > 32L * 1024 * 1024 || shadePngCacheBytes + entryBytes > MaxShadePngCacheBytes)
                return;
            if (!shadePngCache.TryGetValue(key, out var entries))
            {
                entries = new List<ShadeCacheEntry>();
                shadePngCache.Add(key, entries);
            }
            entries.Add(new ShadeCacheEntry
            {
                mainPng = (byte[])mainPng.Clone(), outputPng = (byte[])outputPng.Clone()
            });
            shadePngCacheBytes += entryBytes;
            MaterialTiming.RegisterCleanup(ClearSampleCaches);
        }

        private static Shader cachedBakerShader;
        private static Shader GetBakerShader() =>
            cachedBakerShader ? cachedBakerShader : (cachedBakerShader = Shader.Find("Hidden/ltsother_baker"));

        internal static bool IsLilToon(Material m) => m && m.shader &&
            LilShaderIdentity.NameOf(m).IndexOf("liltoon", StringComparison.OrdinalIgnoreCase) >= 0;
        internal static void Validate(Material m)
        {
            if (!IsLilToon(m)) return;
            var shader = GetBakerShader();
            if (!shader || !shader.isSupported)
                throw new InvalidOperationException("lilToonのベイク用Shaderが利用できません: " + m.name);
            foreach (string layer in new[] { "2nd", "3rd" })
            {
                if (F(m, "_UseMain" + layer + "Tex") == 0) continue;
                foreach (string suffix in new[] { "UVMode", "_UVMode", "AlphaMode" })
                    if (F(m, "_Main" + layer + "Tex" + suffix) != 0)
                        throw new InvalidOperationException(m.name + ": レイヤーのUVMode/AlphaModeは標準値0のみベイク対応です。先にlilToon側で固定テクスチャへ焼き込んでください。");
                string animation = "_Main" + layer + "TexDecalAnimation";
                if (m.HasProperty(animation))
                {
                    var v = m.GetVector(animation);
                    if (v.x > 1 || v.y > 1 || v.z > 1)
                        throw new InvalidOperationException(m.name + ": 動画デカールは固定テクスチャに事前ベイクしてください。");
                }
                if (m.HasProperty("_Main" + layer + "DissolveParams") && m.GetVector("_Main" + layer + "DissolveParams").x != 0)
                    throw new InvalidOperationException(m.name + ": レイヤーDissolveの固定ベイクは対象外です。");
            }
            // ベイカーはmain UVのSTを評価しない。複数レイヤーではUV基準の差を黙って失わない。
            if ((F(m, "_UseMain2ndTex") != 0 || F(m, "_UseMain3rdTex") != 0) &&
                (m.GetTextureScale("_MainTex") != Vector2.one || m.GetTextureOffset("_MainTex") != Vector2.zero))
                throw new InvalidOperationException(m.name + ": 複数レイヤーと非標準MainTexのTiling/Offsetの組合せは事前ベイクが必要です。");
            if (m.HasProperty("_MainTex_ScrollRotate") && m.GetVector("_MainTex_ScrollRotate") != Vector4.zero)
                throw new InvalidOperationException(m.name + ": MainTexのUV回転・アニメーションは事前ベイクが必要です。");
        }
        internal static byte[] Png(Material source, int maxSize, AvatarReport report = null, bool resetColorAlpha = false, string outputAlphaMode = null, float? outputCutoff = null, bool includeMatcapFallback = true)
        {
            using var timing = MaterialTiming.Measure("lilBake");
            Validate(source);
            var baker = new Material(GetBakerShader());
            var previous = RenderTexture.active;
            bool oldSrgb = GL.sRGBWrite;
            Texture2D read = null;
            RenderTexture rt = null;
            try
            {
                baker.CopyPropertiesFromMaterial(source);
                // 不透明化は全画素のAlphaを塗り潰さず、明示指定された色のAlphaだけ解除する。
                if (resetColorAlpha && baker.HasProperty("_Color"))
                {
                    var tint = baker.GetColor("_Color"); tint.a = 1; baker.SetColor("_Color", tint);
                }
                baker.shaderKeywords = new string[0];
                // 空のレイヤー画像・マスクは白として合成する。
                foreach (string prop in new[] { "_MainTex", "_Main2ndTex", "_Main3rdTex", "_Main2ndBlendMask", "_Main3rdBlendMask", "_MainColorAdjustMask", "_MainGradationTex", "_AlphaMask" })
                    if (baker.HasProperty(prop) && !baker.GetTexture(prop)) baker.SetTexture(prop, Texture2D.whiteTexture);
                int width = 4, height = 4;
                foreach (string prop in new[] { "_MainTex", "_Main2ndTex", "_Main3rdTex", "_Main2ndBlendMask", "_Main3rdBlendMask", "_MainColorAdjustMask", "_AlphaMask", "_MatCapBlendMask", "_MatCap2ndBlendMask" })
                {
                    var tex = source.HasProperty(prop) ? source.GetTexture(prop) : null;
                    if (!tex) continue;
                    if (!(tex is Texture2D)) throw new InvalidOperationException(source.name + ": ベイク画像はTexture2Dのみ対応しています。");
                    width = Mathf.Max(width, tex.width); height = Mathf.Max(height, tex.height);
                }
                // Reflection attenuates the baked diffuse by the metallic gloss map.
                // Preserve that map's texel grid even when _MainTex is empty.
                if (F(source, "_UseReflection") != 0 && F(source, "_Metallic") > 0)
                {
                    var metallicMap = source.HasProperty("_MetallicGlossMap")
                        ? source.GetTexture("_MetallicGlossMap") : null;
                    if (metallicMap is Texture2D metallicTexture)
                    {
                        width = Mathf.Max(width, metallicTexture.width);
                        height = Mathf.Max(height, metallicTexture.height);
                    }
                }
                // UV域全体を合成するため、レイヤー毎の画像サイズが異なっても同じUV域を保持する。
                float ratio = Mathf.Min(1, (float)maxSize / Mathf.Max(width, height));
                width = Mathf.Max(1, Mathf.RoundToInt(width * ratio)); height = Mathf.Max(1, Mathf.RoundToInt(height * ratio));
                var cacheKey = new BakedPixelsKey(source, maxSize, width, height, resetColorAlpha,
                    QualitySettings.activeColorSpace);
                Color32[] pixels;
                if (MaterialTiming.ShouldCacheDuplicateBake(source) && bakedPixelsCache.TryGetValue(cacheKey, out var cachedPixels))
                {
                    MaterialTiming.Count("lilBakePixels");
                    pixels = (Color32[])cachedPixels.pixels.Clone();
                }
                else
                {
                    rt = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                    GL.sRGBWrite = QualitySettings.activeColorSpace == ColorSpace.Linear;
                    Graphics.Blit(baker.GetTexture("_MainTex"), rt, baker);
                    // AlphaMaskは公式ベイカーの専用パスを2回目として適用。
                    if (F(source, "_AlphaMaskMode") != 0)
                    {
                        var second = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                        try
                        {
                            baker.EnableKeyword("_ALPHAMASK");
                            Graphics.Blit(rt, second, baker);
                            Graphics.Blit(second, rt);
                        }
                        finally { RenderTexture.ReleaseTemporary(second); }
                    }
                    RenderTexture.active = rt;
                    read = new Texture2D(width, height, TextureFormat.RGBA32, false, false);
                    using (MaterialTiming.Measure("texReadback"))
                    {
                        read.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                        pixels = read.GetRawTextureData<Color32>().ToArray();
                    }
                    long pixelBytes = (long)width * height * 4;
                    if (MaterialTiming.ShouldCacheDuplicateBake(source) && pixelBytes <= 16L * 1024 * 1024 &&
                        bakedPixelCacheBytes + pixelBytes <= MaxBakedPixelCacheBytes)
                    {
                        bakedPixelsCache[cacheKey] = new BakedPixels
                        {
                            width = width, height = height, pixels = (Color32[])pixels.Clone()
                        };
                        bakedPixelCacheBytes += pixelBytes;
                        MaterialTiming.RegisterCleanup(ClearSampleCaches);
                    }
                }
                ApplyStaticSpecialColorFallback(pixels, width, height, source, maxSize, report, includeMatcapFallback);
                if (report != null)
                {
                    if (IsLilToon(source))
                    {
                        var tint = source.HasProperty("_Color") ? source.GetColor("_Color") : Color.white;
                        report.Add(Severity.Info, "LILTOON_COLOR_SOURCE", source.name,
                            $"Shader={source.shader.name}; MainTint={tint}; MainTex={(source.GetTexture("_MainTex") ? source.GetTexture("_MainTex").name : "none")}; " +
                            $"2nd={F(source, "_UseMain2ndTex")}, 3rd={F(source, "_UseMain3rdTex")}, Gradation={F(source, "_MainGradationStrength")}, Shadow={F(source, "_UseShadow")}");
                    }
                    byte min = 255, max = 0;
                    byte minR=255,minG=255,minB=255,maxR=0,maxG=0,maxB=0;
                    int visible = 0;
                    float cutoff = MaterialAlphaPolicy.NormalizeCutoff(outputCutoff ??
                        (source.HasProperty("_Cutoff") ? source.GetFloat("_Cutoff") : MaterialAlphaPolicy.DefaultCutoff));
                    int cutoffByte = (int)Math.Ceiling(cutoff * 255.0 - 1e-6);
                    int chunkCount = pixels.Length >= 65536 ? Math.Min(16, Environment.ProcessorCount) : 1;
                    if (chunkCount <= 1)
                    {
                        for (int i = 0; i < pixels.Length; i++)
                        {
                            var pixel = pixels[i];
                            if (pixel.r < minR) minR = pixel.r; if (pixel.r > maxR) maxR = pixel.r;
                            if (pixel.g < minG) minG = pixel.g; if (pixel.g > maxG) maxG = pixel.g;
                            if (pixel.b < minB) minB = pixel.b; if (pixel.b > maxB) maxB = pixel.b;
                            if (pixel.a < min) min = pixel.a; if (pixel.a > max) max = pixel.a;
                            if (pixel.a >= cutoffByte) visible++;
                        }
                    }
                    else
                    {
                        var rMinR = new byte[chunkCount]; var rMaxR = new byte[chunkCount];
                        var rMinG = new byte[chunkCount]; var rMaxG = new byte[chunkCount];
                        var rMinB = new byte[chunkCount]; var rMaxB = new byte[chunkCount];
                        var rMinA = new byte[chunkCount]; var rMaxA = new byte[chunkCount];
                        var rVis = new int[chunkCount];
                        int chunkSize = (pixels.Length + chunkCount - 1) / chunkCount;
                        System.Threading.Tasks.Parallel.For(0, chunkCount, c =>
                        {
                            int start = c * chunkSize;
                            int end = Math.Min(pixels.Length, start + chunkSize);
                            byte lMinR = 255, lMinG = 255, lMinB = 255, lMinA = 255;
                            byte lMaxR = 0, lMaxG = 0, lMaxB = 0, lMaxA = 0;
                            int lVis = 0;
                            for (int i = start; i < end; i++)
                            {
                                var p = pixels[i];
                                if (p.r < lMinR) lMinR = p.r; if (p.r > lMaxR) lMaxR = p.r;
                                if (p.g < lMinG) lMinG = p.g; if (p.g > lMaxG) lMaxG = p.g;
                                if (p.b < lMinB) lMinB = p.b; if (p.b > lMaxB) lMaxB = p.b;
                                if (p.a < lMinA) lMinA = p.a; if (p.a > lMaxA) lMaxA = p.a;
                                if (p.a >= cutoffByte) lVis++;
                            }
                            rMinR[c] = lMinR; rMaxR[c] = lMaxR; rMinG[c] = lMinG; rMaxG[c] = lMaxG;
                            rMinB[c] = lMinB; rMaxB[c] = lMaxB; rMinA[c] = lMinA; rMaxA[c] = lMaxA;
                            rVis[c] = lVis;
                        });
                        for (int c = 0; c < chunkCount; c++)
                        {
                            if (rMinR[c] < minR) minR = rMinR[c]; if (rMaxR[c] > maxR) maxR = rMaxR[c];
                            if (rMinG[c] < minG) minG = rMinG[c]; if (rMaxG[c] > maxG) maxG = rMaxG[c];
                            if (rMinB[c] < minB) minB = rMinB[c]; if (rMaxB[c] > maxB) maxB = rMaxB[c];
                            if (rMinA[c] < min) min = rMinA[c]; if (rMaxA[c] > max) max = rMaxA[c];
                            visible += rVis[c];
                        }
                    }
                    bool uniform = minR == maxR && minG == maxG && minB == maxB;
                    report.Add(uniform ? Severity.Warning : Severity.Info, "BAKED_RGB_RANGE", source.name,
                        $"合成画像RGB範囲 R:{minR}–{maxR} G:{minG}–{maxG} B:{minB}–{maxB}（0–255）。" +
                        (uniform ? "画像全体が単色です。意図した単色材質か、ベイク時点で模様が失われたか確認してください。" : ""));
                    string mode = outputAlphaMode ?? MaterialAlphaPolicy.Resolve(LilShaderIdentity.NameOf(source),
                        source.GetTag("RenderType", false, ""), (int)F(source, "_TransparentMode"));
                    bool invisible = mode == "BLEND" && max == 0 || mode == "MASK" && visible == 0;
                    report.Add(invisible ? Severity.Warning : Severity.Info, "BAKED_ALPHA_RANGE", source.name,
                        $"合成画像 {width}x{height}: Alpha {min}/255～{max}/255、Cutoff以上 {visible}/{pixels.Length}画素、出力 {mode}。" +
                        (invisible ? "この材質は全画素が不可視になります。元の色Alpha・AlphaMaskを確認してください。" : ""));
                }
                return MaterialTiming.EncodeToPng(pixels, width, height, false);
            }
            finally
            {
                RenderTexture.active = previous;
                GL.sRGBWrite = oldSrgb;
                if (rt) RenderTexture.ReleaseTemporary(rt);
                if (read) UnityEngine.Object.DestroyImmediate(read);
                UnityEngine.Object.DestroyImmediate(baker);
            }
        }
        // lilToon公式AutoBakeShadowTextureと同じレイヤー合成を利用。
        // 動的な影をMainTexへ固定せず、MToonのShade用テクスチャとして出力する。
        internal static byte[] ShadePng(Material source, byte[] mainPng, int maxSize)
        {
            using var timing = MaterialTiming.Measure("shadeBake");
            var cacheKey = new ShadeCacheBaseKey(source, maxSize, QualitySettings.activeColorSpace);
            if (MaterialTiming.ShouldCacheDuplicateBake(source) && mainPng != null &&
                TryGetShadePng(cacheKey, mainPng, out var cached))
            {
                MaterialTiming.Count("shadeBake");
                return cached;
            }
            var main = new Texture2D(2, 2, TextureFormat.RGBA32, false, false);
            var baker = new Material(GetBakerShader());
            try
            {
                if (!MaterialTiming.LoadPngGpuOnly(main, mainPng)) throw new InvalidOperationException("ベイク画像の読み戻しに失敗しました。");
                baker.SetTexture("_MainTex", main);
                baker.SetColor("_Color", Color.white);
                baker.SetVector("_MainTexHSVG", new Vector4(0, 1, 1, 1));
                baker.SetFloat("_UseMain2ndTex", 1);
                baker.SetFloat("_UseMain3rdTex", 1);
                // MToon has a single shade band; use the lilToon band that survives the multi-band reduction.
                var bands = LilShadowBands.Resolve(source);
                var shadow = new Color(bands.multiplier.x, bands.multiplier.y, bands.multiplier.z,
                    Mathf.Clamp01(F(source, "_ShadowStrength")));
                baker.SetColor("_Color2nd", shadow);
                baker.SetColor("_Color3rd", new Color(1, 1, 1, Mathf.Clamp01(F(source, "_ShadowMainStrength"))));
                baker.SetFloat("_Main2ndTexBlendMode", 0);
                baker.SetFloat("_Main3rdTexBlendMode", 3);
                var shadeTexture = source.HasProperty("_ShadowColorTex") ? source.GetTexture("_ShadowColorTex") : null;
                // Layer 2 uses NORMAL blending: it replaces the base, not multiplies it.
                // Without a shadow texture, use the baked albedo so shade retains its color/pattern.
                // Layer 3 multiplies by albedo only according to the explicit contrast setting.
                baker.SetTexture("_Main2ndTex", shadeTexture ? shadeTexture : main);
                baker.SetTexture("_Main3rdTex", main);
                var mask = source.HasProperty("_ShadowStrengthMask") ? source.GetTexture("_ShadowStrengthMask") : null;
                baker.SetTexture("_Main2ndBlendMask", mask ? mask : Texture2D.whiteTexture);
                baker.SetTexture("_Main3rdBlendMask", mask ? mask : Texture2D.whiteTexture);
                var png = Png(baker, maxSize);
                if (MaterialTiming.ShouldCacheDuplicateBake(source) && mainPng != null && png != null &&
                    !MaterialTiming.IsDeferredPng(mainPng) && !MaterialTiming.IsDeferredPng(png) &&
                    mainPng.Length <= 16 * 1024 * 1024 && png.Length <= 16 * 1024 * 1024 &&
                    shadePngCacheBytes + mainPng.Length + png.Length <= MaxShadePngCacheBytes)
                    CacheShadePng(cacheKey, mainPng, png);
                return png;
            }
            finally { UnityEngine.Object.DestroyImmediate(baker); UnityEngine.Object.DestroyImmediate(main); }
        }
        internal static float ShadowAoMask(float channel, float multiplier, float offset) =>
            Mathf.Clamp01(channel * multiplier + offset);

        // Before toon: m * (dotNL + 1) / 2 = border. After toon, a shift can only
        // approximate the changed slope; match the midpoint of the transition.
        internal static float ShadowAoShift(float mask, float border, float blur, bool postAo)
        {
            mask = Mathf.Clamp01(mask);
            if (postAo) return -Mathf.Clamp01(blur) * (1f - mask);
            if (mask <= 0.000001f) return border <= 0f ? 0f : -2f;
            return Mathf.Clamp(2f * Mathf.Clamp01(border) * (1f - 1f / mask), -2f, 0f);
        }

        internal static float ShadowAoGrade(float mask, float border, float blur, bool postAo)
        {
            mask = Mathf.Clamp01(mask);
            if (!postAo) return mask;
            // Match PostAO at the unmasked border; VRM0 multiplies light before tooning.
            float center = Mathf.Clamp01(border);
            if (center <= 0.000001f) return 1f;
            return Mathf.Clamp01(1f - Mathf.Clamp01(blur) * 0.5f * (1f - mask) / center);
        }

        internal static byte[] ShadowAoPng(Texture texture, int maxSize, int channel, float multiplier,
            float offset, float border, float blur, bool postAo, bool vrm0, out float minShift, out float maxShift)
        {
            if (!(texture is Texture2D)) throw new InvalidOperationException("Shadow border mask must be a Texture2D.");
            float ratio = Mathf.Min(1f, (float)maxSize / Mathf.Max(texture.width, texture.height));
            int width = Mathf.Max(1, Mathf.RoundToInt(texture.width * ratio));
            int height = Mathf.Max(1, Mathf.RoundToInt(texture.height * ratio));
            var rt = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            var previous = RenderTexture.active;
            bool oldSrgb = GL.sRGBWrite;
            Texture2D read = null;
            try
            {
                Color32[] pixels;
                using (MaterialTiming.Measure("texReadback"))
                {
                    GL.sRGBWrite = false;
                    Graphics.Blit(texture, rt);
                    RenderTexture.active = rt;
                    read = new Texture2D(width, height, TextureFormat.RGBA32, false, true);
                    read.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                    pixels = read.GetPixels32();
                }
                minShift = float.PositiveInfinity; maxShift = float.NegativeInfinity;
                int chunks = pixels.Length >= 65536 ? Math.Min(16, Environment.ProcessorCount) : 1;
                if (chunks <= 1)
                {
                    for (int i = 0; i < pixels.Length; i++)
                    {
                        var pixel = pixels[i];
                        float sample = (channel == 0 ? pixel.r : channel == 1 ? pixel.g : pixel.b) / 255f;
                        float mask = ShadowAoMask(sample, multiplier, offset);
                        float shift = ShadowAoShift(mask, border, blur, postAo);
                        if (shift < minShift) minShift = shift;
                        if (shift > maxShift) maxShift = shift;
                        byte value = vrm0
                            ? FastPixelUtility.LinearToSrgbByte(ShadowAoGrade(mask, border, blur, postAo))
                            : (byte)Mathf.RoundToInt(255f * Mathf.Clamp01(-shift * 0.5f));
                        pixels[i] = new Color32(value, value, value, 255);
                    }
                }
                else
                {
                    var lMins = new float[chunks]; var lMaxs = new float[chunks];
                    int chunkSize = (pixels.Length + chunks - 1) / chunks;
                    System.Threading.Tasks.Parallel.For(0, chunks, c =>
                    {
                        int start = c * chunkSize;
                        int end = Math.Min(pixels.Length, start + chunkSize);
                        float lo = float.PositiveInfinity, hi = float.NegativeInfinity;
                        for (int i = start; i < end; i++)
                        {
                            var pixel = pixels[i];
                            float sample = (channel == 0 ? pixel.r : channel == 1 ? pixel.g : pixel.b) / 255f;
                            float mask = ShadowAoMask(sample, multiplier, offset);
                            float shift = ShadowAoShift(mask, border, blur, postAo);
                            if (shift < lo) lo = shift;
                            if (shift > hi) hi = shift;
                            byte value = vrm0
                                ? FastPixelUtility.LinearToSrgbByte(ShadowAoGrade(mask, border, blur, postAo))
                                : (byte)Mathf.RoundToInt(255f * Mathf.Clamp01(-shift * 0.5f));
                            pixels[i] = new Color32(value, value, value, 255);
                        }
                        lMins[c] = lo; lMaxs[c] = hi;
                    });
                    for (int c = 0; c < chunks; c++)
                    {
                        if (lMins[c] < minShift) minShift = lMins[c];
                        if (lMaxs[c] > maxShift) maxShift = lMaxs[c];
                    }
                }
                return MaterialTiming.EncodeToPng(pixels, width, height, true);
            }
            finally
            {
                RenderTexture.active = previous; GL.sRGBWrite = oldSrgb;
                RenderTexture.ReleaseTemporary(rt);
                if (read) UnityEngine.Object.DestroyImmediate(read);
            }
        }

        internal static Vector2 ShadowRange(float border, float blur)
        {
            // lilToonの陰影範囲をMToon 1.0の中心と幅へ変換。ゼロ除算なし。
            float lo = Mathf.Clamp01(border - blur * 0.5f) * 2 - 1;
            float hi = Mathf.Clamp01(border + blur * 0.5f) * 2 - 1;
            return new Vector2(-(lo + hi) * 0.5f, Mathf.Clamp01(1 - (hi - lo) * 0.5f));
        }

        // MToon exports lilToon's additive MatCap only when _MatCapBlendMode is 1, yet the
        // composed texture can still be effectively black: every mask texel can be 0, or a
        // second layer can be dropped because its mask/lighting differs from the first.
        // Evaluate the same surviving layers that MatcapWriter would emit and report whether
        // their peak additive contribution is negligible. MatCapWriter uses Add blending
        // (Blender-like _MatCapBlendMode=1) and samples _MatCapBlendMask; the peak (not the
        // average) is used so a small but intentional decoration stays dynamic.
        // lilToon property defaults come from Packages/jp.lilxyzw.liltoon/Shader/lts.shader:
        // _MatCapColor:253, _MatCapTex:254, _MatCapBlend:260, _MatCapBlendMask:261,
        // _MatCapEnableLighting:262, _MatCapBlendMode:266 (2nd layer mirrors these at :276-289).
        // MAT-02 documents the weak cutoff as about 0.001214 in a Linear project and
        // 2/255 (0.007843) in a Gamma project. ByteToWorkingLinear(2) is only 0.000607 in
        // Linear because bytes 2 and 4 both sit in the sRGB toe (v/255/12.92), so that
        // formula made the 0.001 working-space blend in the weak fixtures look dynamic.
        // SrgbByteToLinear[4] restores the documented Linear value without changing Gamma.
        internal static readonly float WeakMatcapPeakThreshold =
            FastPixelUtility.WorkingColorSpaceIsLinear
                ? FastPixelUtility.SrgbByteToLinear[4]
                : 2f / 255f;

        internal sealed class LilMatcapEvaluation
        {
            internal bool firstEnabled, secondEnabled;
            internal bool firstWeak = true, secondWeak = true;
            internal bool firstStaticCapable, secondStaticCapable;
            internal float firstPeak, secondPeak;
        }

        // Evaluates both lilToon layers with their own masks, lighting gain and
        // _MatCapMainStrength. The baked albedo is used for MainStrength so a black base
        // multiplied by main strength is correctly seen as zero contribution.
        internal static LilMatcapEvaluation EvaluateLilMatcapLayers(Material source, int maxSize,
            VrmSpecVersion version, Color32[] albedo, int albedoWidth, int albedoHeight)
        {
            var result = new LilMatcapEvaluation();
            if (!source || !IsLilToon(source)) return result;
            float lightMax = source.HasProperty("_LightMaxLimit")
                ? source.GetFloat("_LightMaxLimit") : 1f;
            EvaluateLilLayer(source, "", maxSize, version, lightMax, albedo, albedoWidth, albedoHeight,
                out result.firstEnabled, out result.firstWeak, out result.firstStaticCapable,
                out result.firstPeak);
            EvaluateLilLayer(source, "2nd", maxSize, version, lightMax, albedo, albedoWidth, albedoHeight,
                out result.secondEnabled, out result.secondWeak, out result.secondStaticCapable,
                out result.secondPeak);
            return result;
        }

        private static void EvaluateLilLayer(Material source, string suffix, int maxSize,
            VrmSpecVersion version, float lightMax, Color32[] albedo, int albedoWidth, int albedoHeight,
            out bool enabled, out bool weak, out bool staticCapable, out float peak)
        {
            enabled = false;
            weak = true;
            staticCapable = false;
            peak = 0f;
            string enabledProperty = suffix.Length == 0 ? "_UseMatCap" : "_UseMatCap2nd";
            if (!source.HasProperty(enabledProperty) || source.GetFloat(enabledProperty) == 0) return;
            enabled = true;
            string prefix = "_MatCap" + suffix;
            int mode = source.HasProperty(prefix + "BlendMode")
                ? Mathf.RoundToInt(source.GetFloat(prefix + "BlendMode")) : 1;
            var image = source.HasProperty(prefix + "Tex") ? source.GetTexture(prefix + "Tex") : null;
            string maskProperty = prefix + "BlendMask";
            var mask = source.HasProperty(maskProperty) ? source.GetTexture(maskProperty) : null;
            staticCapable = mode != 3 && image is Texture2D && (!mask || mask is Texture2D);
            if (!(image is Texture2D)) return;
            float blend = source.HasProperty(prefix + "Blend")
                ? Mathf.Clamp01(source.GetFloat(prefix + "Blend")) : 1f;
            var tint = source.HasProperty(prefix + "Color")
                ? source.GetColor(prefix + "Color") : Color.white;
            if (blend * tint.a < 0.0001f) return;
            float imagePeak = PeakWorkingLinear(image, maxSize, true);
            float maskPeak = mask is Texture2D ? PeakWorkingLinear(mask, maxSize, false) : 1f;
            float lighting = source.HasProperty(prefix + "EnableLighting")
                ? Mathf.Clamp01(source.GetFloat(prefix + "EnableLighting")) : 0f;
            float shadow = MatcapWriter.ShadowScale(source.HasProperty(prefix + "ShadowMask")
                ? Mathf.Clamp01(source.GetFloat(prefix + "ShadowMask")) : 0f);
            float strength = source.HasProperty(prefix + "MainStrength")
                ? Mathf.Clamp01(source.GetFloat(prefix + "MainStrength")) : 0f;
            float albedoPeak = PeakAlbedoFactor(albedo, albedoWidth, albedoHeight, strength);
            var factors = MatcapWriter.LightingFactors(lighting, lightMax, version);
            Color tintLinear = tint.linear;
            float tintPeak = Mathf.Max(tintLinear.r, Mathf.Max(tintLinear.g, tintLinear.b));
            peak = blend * Mathf.Clamp01(tint.a) * imagePeak * tintPeak * maskPeak *
                albedoPeak * factors.gain * shadow;
            weak = peak <= WeakMatcapPeakThreshold;
        }

        private static float PeakWorkingLinear(Texture texture, int maxSize, bool useAlpha)
        {
            if (!(texture is Texture2D)) return 0f;
            var pixels = TextureEncoder.ReadPixels(texture, Mathf.Max(4, maxSize), false,
                out _, out _);
            if (pixels == null || pixels.Length == 0) return 0f;
            float peak = 0f;
            for (int i = 0; i < pixels.Length; i++)
            {
                var color = FastPixelUtility.ToWorkingLinear(pixels[i]);
                float value = Mathf.Max(color.r, Mathf.Max(color.g, color.b));
                if (useAlpha) value *= Mathf.Clamp01(color.a);
                if (value > peak) peak = value;
            }
            return peak;
        }

        private static float PeakAlbedoFactor(Color32[] albedo, int width, int height, float strength)
        {
            if (strength <= 0.0001f || albedo == null || albedo.Length == 0) return 1f;
            float peak = 0f;
            int count = width > 0 && height > 0 ? Mathf.Min(albedo.Length, width * height) : albedo.Length;
            for (int i = 0; i < count; i++)
            {
                var color = FastPixelUtility.ToWorkingLinear(albedo[i]);
                float value = Mathf.Max(
                    Mathf.Lerp(1f, color.r, strength),
                    Mathf.Max(Mathf.Lerp(1f, color.g, strength), Mathf.Lerp(1f, color.b, strength)));
                if (value > peak) peak = value;
            }
            return peak;
        }

        internal static bool MatcapContributionIsWeak(Material source, int maxSize,
            VrmSpecVersion version, float lightMax)
        {
            var evaluation = EvaluateLilMatcapLayers(source, maxSize, version, null, 0, 0);
            if (!evaluation.firstEnabled && !evaluation.secondEnabled) return true;
            return evaluation.firstWeak && evaluation.secondWeak;
        }

        internal sealed class SpecialColorFallbackSelection
        {
            internal bool matcap1 = true, matcap2 = true, reflection = true;
            // Weak layers are only removed from the dynamic MatCap when the static
            // complement covers every contributing pixel. Otherwise the dynamic layer stays.
            internal bool requireFullCoverage;
            // Black lines and letters on a colored base are artwork. Unless most of the area under the MatCap
            // is black, black receives the average light of the MatCap instead of its brightest color.
            internal bool averageOnMinorBlack;
            internal bool reportUnresolved = true;
        }

        internal sealed class SpecialColorFallbackResult
        {
            internal int changedTotal;
            internal int matcap1Changed, matcap2Changed, reflectionChanged;
            internal bool matcap1Applied, matcap2Applied, reflectionApplied;
            internal bool blackIsArtwork;
        }

        // Reproduces lilToon's metallic diffuse attenuation in lilReflection:
        //   fd.col.rgb = fd.col.rgb - metallic * fd.col.rgb;
        // where metallic = _Metallic * _MetallicGlossMap.r(_MetallicGlossMap_ST * uvMain).
        // The shader stores fd.albedo before this step, so callers that evaluate MatCap or
        // other MainStrength factors must keep a pre-attenuation albedo reference.
        // Modifies pixels in place and returns the number of changed pixels.
        internal static int ApplyMetallicDiffuseAttenuation(Color32[] pixels, int width, int height,
            Material source, int maxSize)
        {
            if (pixels == null || pixels.Length == 0 || !source || width <= 0 || height <= 0) return 0;
            if (F(source, "_UseReflection") == 0) return 0;
            float metallic = Mathf.Clamp01(F(source, "_Metallic"));
            if (!(metallic > 0f)) return 0;

            var glossMap = source.HasProperty("_MetallicGlossMap")
                ? source.GetTexture("_MetallicGlossMap") : null;
            Color32[] glossPixels = null;
            int glossWidth = 0, glossHeight = 0;
            Vector2 glossScale = Vector2.one, glossOffset = Vector2.zero;
            TextureWrapMode glossWrapU = TextureWrapMode.Repeat, glossWrapV = TextureWrapMode.Repeat;
            FilterMode glossFilter = FilterMode.Bilinear;
            // Non-Texture2D maps cannot be sampled safely; ignore them and keep the uniform _Metallic.
            if (glossMap is Texture2D glossTexture)
            {
                glossPixels = TextureEncoder.ReadPixels(glossTexture, Mathf.Max(4, maxSize), false,
                    out glossWidth, out glossHeight);
                if (glossPixels != null && glossPixels.Length > 0)
                {
                    glossScale = source.GetTextureScale("_MetallicGlossMap");
                    glossOffset = source.GetTextureOffset("_MetallicGlossMap");
                    glossWrapU = glossTexture.wrapModeU;
                    glossWrapV = glossTexture.wrapModeV;
                    glossFilter = glossTexture.filterMode;
                }
                else glossPixels = null;
            }

            int count = Mathf.Min(pixels.Length, width * height);
            int changed = 0;
            for (int i = 0; i < count; i++)
            {
                float metallicSample = 1f;
                if (glossPixels != null)
                {
                    var uv = new Vector2((i % width + .5f) / width, (i / width + .5f) / height);
                    uv = Vector2.Scale(uv, glossScale) + glossOffset;
                    metallicSample = FastPixelUtility.SampleTextureLinear(glossPixels, glossWidth, glossHeight,
                        glossWrapU, glossWrapV, glossFilter, uv.x, uv.y).r;
                }
                float factor = 1f - metallic * metallicSample;
                Color working = FastPixelUtility.ToWorkingLinear(pixels[i]);
                Color attenuated = new Color(working.r * factor, working.g * factor,
                    working.b * factor, working.a);
                Color32 result = FastPixelUtility.FromWorkingLinear(attenuated, pixels[i].a);
                if (result.r == pixels[i].r && result.g == pixels[i].g && result.b == pixels[i].b)
                    continue;
                pixels[i] = result;
                changed++;
            }
            return changed;
        }

        // MToon has no view-space lilToon MatCap/reflection equivalent. Most materials should keep the
        // ordinary Main texture untouched; however, small ornaments are sometimes authored
        // as a black/textureless base whose entire visible red/metal color comes from MatCap.
        // Exporting that base verbatim makes the object solid black. Only that loss case is
        // converted to a stable representative color. Textured/non-black materials are never
        // changed, so hair gradients and clothing artwork remain byte-for-byte baker output.
        internal static int ApplyStaticSpecialColorFallback(Color32[] pixels, int mainWidth, int mainHeight,
            Material source, int maxSize, AvatarReport report, bool includeMatcapFallback,
            Color32[] albedoPixels = null)
        {
            var selection = new SpecialColorFallbackSelection
            {
                matcap1 = includeMatcapFallback,
                matcap2 = includeMatcapFallback,
                reflection = true,
                requireFullCoverage = false
            };
            return ApplySpecialColorFallback(pixels, mainWidth, mainHeight, source, maxSize,
                report, selection, albedoPixels).changedTotal;
        }

        internal static SpecialColorFallbackResult ApplySpecialColorFallback(Color32[] pixels,
            int mainWidth, int mainHeight, Material source, int maxSize, AvatarReport report,
            SpecialColorFallbackSelection selection, Color32[] albedoPixels = null)
        {
            var result = new SpecialColorFallbackResult();
            if (pixels == null || pixels.Length == 0 || !source) return result;
            selection ??= new SpecialColorFallbackSelection();
            var original = (Color32[])pixels.Clone();
            float darkFraction = DarkCoverage(pixels, out int visible, out int dark);
            report?.Add(Severity.Info, "LILTOON_SPECIAL_COLOR_COVERAGE", source.name,
                $"visible={visible}, dark={dark}, darkFraction={darkFraction:F4}, " +
                $"matcap1={selection.matcap1}, matcap2={selection.matcap2}, reflection={selection.reflection}, " +
                $"fullCoverage={selection.requireFullCoverage}");
            if (selection.matcap1)
                ApplyMatcapFallbackLayer(pixels, mainWidth, mainHeight, source, maxSize, report, "",
                    selection, albedoPixels, ref result.blackIsArtwork,
                    out result.matcap1Changed, out result.matcap1Applied);
            if (selection.matcap2)
                ApplyMatcapFallbackLayer(pixels, mainWidth, mainHeight, source, maxSize, report, "2nd",
                    selection, albedoPixels, ref result.blackIsArtwork,
                    out result.matcap2Changed, out result.matcap2Applied);
            if (selection.reflection)
                result.reflectionChanged = ApplyReflectionFallback(pixels, mainWidth, mainHeight,
                    source, maxSize, report);
            result.reflectionApplied = result.reflectionChanged > 0;
            result.changedTotal = CountChangedPixels(original, pixels);

            bool matcapApplied = result.matcap1Applied || result.matcap2Applied;
            if (matcapApplied)
                report?.Add(Severity.Info, "LILTOON_MATCAP_BASE_FALLBACK", source.name,
                    "主色が黒一色で外観をMatCapに依存していたため、代表色を基本色へ固定しました。" +
                    "VRMで赤い飾り・金属小物が黒くなるのを防ぎます。" +
                    $" 変更画素 {result.changedTotal}（位置の重複は1回）。");
            if (result.reflectionApplied)
                report?.Add(Severity.Info, "LILTOON_REFLECTION_BASE_FALLBACK", source.name,
                    "主色が黒一色で外観を色付き反射に依存していたため、画素ごとの反射テクスチャ色を基本色へ固定しました。" +
                    $" 変更画素 {result.reflectionChanged}。");
            if (selection.reportUnresolved && !result.blackIsArtwork && !matcapApplied && !result.reflectionApplied &&
                ((selection.matcap1 && F(source, "_UseMatCap") != 0) ||
                 (selection.matcap2 && F(source, "_UseMatCap2nd") != 0) ||
                 (selection.reflection && F(source, "_UseReflection") != 0)))
                report?.Add(Severity.Warning, "LILTOON_SPECIAL_COLOR_UNRESOLVED", source.name,
                    "MatCap/反射の静的変換後も基本色がほぼ黒です。成功扱いにせず記録します。元のMatCap画像・色・マスクを確認してください。");
            return result;
        }

        private static void ApplyMatcapFallbackLayer(Color32[] pixels, int mainWidth, int mainHeight,
            Material source, int maxSize, AvatarReport report, string suffix, SpecialColorFallbackSelection selection,
            Color32[] albedoPixels, ref bool blackIsArtwork, out int changed, out bool applied)
        {
            bool requireFullCoverage = selection.requireFullCoverage;
            changed = 0;
            applied = false;
            string use = suffix.Length == 0 ? "_UseMatCap" : "_UseMatCap2nd";
            string textureName = suffix.Length == 0 ? "_MatCapTex" : "_MatCap2ndTex";
            string colorName = suffix.Length == 0 ? "_MatCapColor" : "_MatCap2ndColor";
            string blendName = suffix.Length == 0 ? "_MatCapBlend" : "_MatCap2ndBlend";
            string modeName = suffix.Length == 0 ? "_MatCapBlendMode" : "_MatCap2ndBlendMode";
            string maskName = suffix.Length == 0 ? "_MatCapBlendMask" : "_MatCap2ndBlendMask";
            string uv1Name = suffix.Length == 0 ? "_MatCapBlendUV1" : "_MatCap2ndBlendUV1";
            if (F(source, use) == 0) return;
            float blend = source.HasProperty(blendName) ? Mathf.Clamp01(source.GetFloat(blendName)) : 1f;
            if (blend <= 0) return;
            int mode = source.HasProperty(modeName) ? Mathf.RoundToInt(source.GetFloat(modeName)) : 1;
            // Multiply cannot create color from a black base, therefore it is not a safe fallback.
            if (mode == 3) return;
            Color tint = source.HasProperty(colorName) ? source.GetColor(colorName) : Color.white;
            var image = source.HasProperty(textureName) ? source.GetTexture(textureName) : null;
            if (image && !(image is Texture2D)) return;
            Color sampled = Representative(image, maxSize, tint);
            var maskTexture = source.HasProperty(maskName) ? source.GetTexture(maskName) : null;
            if (maskTexture && !(maskTexture is Texture2D)) return;
            Color32[] maskPixels = null; int maskW = 0, maskH = 0;
            if (maskTexture)
                maskPixels = TextureEncoder.ReadPixels(maskTexture, Mathf.Max(4, maxSize), false,
                    out maskW, out maskH);
            Color capLinear = LinearProduct(sampled, tint);
            float amount = Mathf.Clamp01(blend * sampled.a * tint.a);
            if (amount <= 0 || Mathf.Max(capLinear.r, Mathf.Max(capLinear.g, capLinear.b)) <= 0.0001f)
                return;
            Vector2 maskScale = maskTexture ? source.GetTextureScale(maskName) : Vector2.one;
            Vector2 maskOffset = maskTexture ? source.GetTextureOffset(maskName) : Vector2.zero;
            bool hasMaskTexture = maskTexture && maskPixels != null;
            var wrapU = maskTexture ? maskTexture.wrapModeU : TextureWrapMode.Repeat;
            var wrapV = maskTexture ? maskTexture.wrapModeV : TextureWrapMode.Repeat;
            var filter = maskTexture ? maskTexture.filterMode : FilterMode.Bilinear;
            float lighting = source.HasProperty(suffix.Length == 0 ? "_MatCapEnableLighting" : "_MatCap2ndEnableLighting")
                ? Mathf.Clamp01(source.GetFloat(suffix.Length == 0 ? "_MatCapEnableLighting" : "_MatCap2ndEnableLighting"))
                : 0f;
            var lightingFactors = MatcapWriter.LightingFactors(lighting,
                source.HasProperty("_LightMaxLimit") ? source.GetFloat("_LightMaxLimit") : 1f,
                VrmSpecVersion.Vrm1);
            float gain = lightingFactors.gain;
            float shadow = MatcapWriter.ShadowScale(source.HasProperty(suffix.Length == 0 ? "_MatCapShadowMask" : "_MatCap2ndShadowMask")
                ? Mathf.Clamp01(source.GetFloat(suffix.Length == 0 ? "_MatCapShadowMask" : "_MatCap2ndShadowMask"))
                : 0f);
            float mainStrength = source.HasProperty(suffix.Length == 0 ? "_MatCapMainStrength" : "_MatCap2ndMainStrength")
                ? Mathf.Clamp01(source.GetFloat(suffix.Length == 0 ? "_MatCapMainStrength" : "_MatCap2ndMainStrength"))
                : 0f;
            float contributionScale = gain * shadow;
            float negligible = FastPixelUtility.ByteToWorkingLinear(1) * 0.5f;
            Color CoverageAt(int i)
            {
                if (!hasMaskTexture) return Color.white;
                var uv = new Vector2((i % mainWidth + .5f) / mainWidth, (i / mainWidth + .5f) / mainHeight);
                uv = Vector2.Scale(uv, maskScale) + maskOffset;
                return FastPixelUtility.SampleTextureLinear(maskPixels, maskW, maskH, wrapU, wrapV,
                    filter, uv.x, uv.y);
            }
            // UV1-blended layers do not sample the normal disc, so keep the released representative color.
            Vector4 blendUV1 = source.HasProperty(uv1Name) ? source.GetVector(uv1Name) : Vector4.zero;
            bool samplesUV1 = blendUV1.x != 0f || blendUV1.y != 0f;
            if (selection.averageOnMinorBlack && !samplesUV1)
            {
                double covered = 0, black = 0;
                for (int i = 0; i < pixels.Length; i++)
                {
                    if (pixels[i].a <= 5) continue;
                    Color coverage = CoverageAt(i);
                    float weight = Mathf.Max(coverage.r, Mathf.Max(coverage.g, coverage.b));
                    covered += weight;
                    if (IsDarkVisible(pixels[i])) black += weight;
                }
                if (black * 2 <= covered)
                {
                    blackIsArtwork |= covered > 0;
                    if (image)
                    {
                        sampled = DiscAverage((Texture2D)image, maxSize,
                            source.GetTextureScale(textureName), source.GetTextureOffset(textureName));
                        capLinear = LinearProduct(sampled, tint);
                        amount = Mathf.Clamp01(blend * sampled.a * tint.a);
                    }
                    report?.Add(Severity.Info, "LILTOON_MATCAP_SAMPLE", source.name,
                        $"{textureName}: blackShareUnderMatcap={(covered > 0 ? black / covered : 0):F4}。" +
                        "MatCapの範囲の大半が黒ではないため、黒い部分には代表色ではなくMatCapの平均の明るさを加えます。");
                }
            }
            var beforeLayer = requireFullCoverage ? (Color32[])pixels.Clone() : null;
            bool uncovered = false;
            for (int i = 0; i < pixels.Length; i++)
            {
                if (pixels[i].a <= 5) continue;
                Color coverage = CoverageAt(i);
                float maskPeak = Mathf.Max(coverage.r, Mathf.Max(coverage.g, coverage.b));
                if (maskPeak <= 0.0001f) continue;
                // lilToon's _MatCapMainStrength multiplies by fd.albedo, which is saved
                // before the Reflection metallic attenuation. When the output pixels are
                // already attenuated, use the supplied pre-attenuation albedo reference.
                Color32 albedoPixel = albedoPixels != null && i < albedoPixels.Length
                    ? albedoPixels[i] : pixels[i];
                Color baseLinear = FastPixelUtility.ToWorkingLinear(albedoPixel);
                var albedoFactor = new Color(
                    Mathf.Lerp(1f, baseLinear.r, mainStrength),
                    Mathf.Lerp(1f, baseLinear.g, mainStrength),
                    Mathf.Lerp(1f, baseLinear.b, mainStrength), 1f);
                float albedoPeak = Mathf.Max(albedoFactor.r, Mathf.Max(albedoFactor.g, albedoFactor.b));
                float peak = amount * Mathf.Max(capLinear.r, Mathf.Max(capLinear.g, capLinear.b)) *
                    albedoPeak * contributionScale * maskPeak;
                bool bright = !IsDarkVisible(pixels[i]);
                if (requireFullCoverage && bright)
                {
                    if (peak > negligible) { uncovered = true; break; }
                    continue;
                }
                if (!requireFullCoverage && bright) continue;
                Color32 before = pixels[i];
                Color32 after = CompositeSpecialColor(before, sampled, tint, blend, mode, coverage,
                    new Color(albedoFactor.r * contributionScale, albedoFactor.g * contributionScale,
                        albedoFactor.b * contributionScale), 1f);
                if (after.r == before.r && after.g == before.g &&
                    after.b == before.b && after.a == before.a)
                {
                    if (requireFullCoverage && peak > negligible) uncovered = true;
                    continue;
                }
                pixels[i] = after;
                changed++;
            }
            if (requireFullCoverage && (uncovered || changed == 0))
            {
                Array.Copy(beforeLayer, pixels, pixels.Length);
                changed = 0;
            }
            applied = changed > 0;
            report?.Add(Severity.Info, "LILTOON_MATCAP_SAMPLE", source.name,
                $"{textureName}: sample={sampled}, tint={tint}, blend={blend:F4}, amount={amount:F4}, " +
                $"mainStrength={mainStrength:F3}, gain={gain:F3}, shadow={shadow:F3}, " +
                $"mask={(maskTexture ? maskTexture.name : "white")}, filter={(maskTexture ? filter.ToString() : "none")}, " +
                $"fullCoverage={requireFullCoverage}, applied={applied}, changedPixels={changed}");
        }

        private static int ApplyReflectionFallback(Color32[] pixels, int mainWidth, int mainHeight,
            Material source, int maxSize, AvatarReport report)
        {
            if (F(source, "_UseReflection") == 0) return 0;
            Color tint = source.HasProperty("_ReflectionColor") ? source.GetColor("_ReflectionColor") : Color.white;
            int mode = source.HasProperty("_ReflectionBlendMode")
                ? Mathf.RoundToInt(source.GetFloat("_ReflectionBlendMode")) : 1;
            float blend = Mathf.Max(0.25f, F(source, "_Smoothness"));
            if (mode == 3 || blend <= 0 || tint.a <= 0) return 0;
            var reflectionTexture = source.HasProperty("_ReflectionColorTex")
                ? source.GetTexture("_ReflectionColorTex") : null;
            if (reflectionTexture && !(reflectionTexture is Texture2D)) return 0;
            Color32[] reflectionPixels = null; int reflectionW = 0, reflectionH = 0;
            if (reflectionTexture)
                reflectionPixels = TextureEncoder.ReadPixels(reflectionTexture,
                    Mathf.Max(4, maxSize), false, out reflectionW, out reflectionH);
            var wrapU = reflectionTexture ? reflectionTexture.wrapModeU : TextureWrapMode.Repeat;
            var wrapV = reflectionTexture ? reflectionTexture.wrapModeV : TextureWrapMode.Repeat;
            var filter = reflectionTexture ? reflectionTexture.filterMode : FilterMode.Bilinear;
            Vector2 scale = source.HasProperty("_ReflectionColorTex")
                ? source.GetTextureScale("_ReflectionColorTex") : Vector2.one;
            Vector2 offset = source.HasProperty("_ReflectionColorTex")
                ? source.GetTextureOffset("_ReflectionColorTex") : Vector2.zero;
            bool applyTransparency = F(source, "_ReflectionApplyTransparency") != 0;
            float negligible = FastPixelUtility.ByteToWorkingLinear(1) * 0.5f;
            int changed = 0;
            for (int i = 0; i < pixels.Length; i++)
            {
                if (!IsDarkVisible(pixels[i])) continue;
                var uv = new Vector2((i % mainWidth + .5f) / mainWidth, (i / mainWidth + .5f) / mainHeight);
                uv = Vector2.Scale(uv, scale) + offset;
                Color texel = reflectionPixels != null && reflectionW > 0 && reflectionH > 0
                    ? FastPixelUtility.SampleTextureLinear(reflectionPixels, reflectionW, reflectionH,
                        wrapU, wrapV, filter, uv.x, uv.y)
                    : Color.white;
                Color tintLinear = tint.linear;
                Color cap = new Color(texel.r * tintLinear.r, texel.g * tintLinear.g,
                    texel.b * tintLinear.b, texel.a * tint.a);
                float maximum = Mathf.Max(cap.r, Mathf.Max(cap.g, cap.b));
                float minimum = Mathf.Min(cap.r, Mathf.Min(cap.g, cap.b));
                if (maximum <= 0.05f || maximum - minimum <= 0.05f) continue;
                Color coverage = Color.white;
                if (applyTransparency)
                {
                    float alpha = pixels[i].a / 255f;
                    coverage = new Color(alpha, alpha, alpha, 1f);
                }
                float amount = Mathf.Clamp01(blend * texel.a * tint.a);
                float peak = amount * maximum * Mathf.Max(coverage.r, Mathf.Max(coverage.g, coverage.b));
                if (peak <= negligible) continue;
                Color32 before = pixels[i];
                Color32 after = CompositeSpecialColor(before, texel.gamma, tint, blend, mode, coverage);
                if (after.r == before.r && after.g == before.g &&
                    after.b == before.b && after.a == before.a) continue;
                pixels[i] = after;
                changed++;
            }
            report?.Add(Severity.Info, "LILTOON_REFLECTION_SAMPLE", source.name,
                $"Reflection: blend={blend:F3}, applyTransparency={applyTransparency}, " +
                $"ST=({scale.x:F3},{scale.y:F3},{offset.x:F3},{offset.y:F3}), filter={filter}, changedPixels={changed}");
            return changed;
        }

        private static int CountChangedPixels(Color32[] before, Color32[] after)
        {
            int changed = 0;
            for (int i = 0; i < before.Length; i++)
            {
                var a = before[i];
                var b = after[i];
                if (a.r != b.r || a.g != b.g || a.b != b.b || a.a != b.a) changed++;
            }
            return changed;
        }

        internal static Color CompositeSpecialColor(Color32 sourcePixel, Color sampled, Color tint,
            float blend, int mode, Color coverage) =>
            CompositeSpecialColor(sourcePixel, sampled, tint, blend, mode, coverage, Color.white, 1f);

        internal static Color CompositeSpecialColor(Color32 sourcePixel, Color sampled, Color tint,
            float blend, int mode, Color coverageLinear, Color capScale, float amountScale)
        {
            Color value = ((Color)sourcePixel).linear;
            Color cap = LinearProduct(sampled, tint);
            cap = new Color(cap.r * capScale.r, cap.g * capScale.g, cap.b * capScale.b, cap.a);
            float amount = Mathf.Clamp01(blend * sampled.a * tint.a * amountScale);
            Color next;
            if (mode == 0) next = Color.Lerp(value, cap, amount);
            else if (mode == 2) next = new Color(
                1f - (1f - value.r) * (1f - cap.r * amount),
                1f - (1f - value.g) * (1f - cap.g * amount),
                1f - (1f - value.b) * (1f - cap.b * amount), value.a);
            else next = new Color(value.r + cap.r * amount, value.g + cap.g * amount,
                value.b + cap.b * amount, value.a);

            Color mask = coverageLinear;
            next.r = Mathf.Clamp01(Mathf.Lerp(value.r, next.r, mask.r));
            next.g = Mathf.Clamp01(Mathf.Lerp(value.g, next.g, mask.g));
            next.b = Mathf.Clamp01(Mathf.Lerp(value.b, next.b, mask.b));
            next.a = value.a;
            return next.gamma;
        }

        private static Color LinearProduct(Color leftGamma, Color rightGamma)
        {
            Color left = leftGamma.linear;
            Color right = rightGamma.linear;
            return new Color(left.r * right.r, left.g * right.g, left.b * right.b,
                leftGamma.a * rightGamma.a);
        }

        internal static bool IsDarkVisible(Color32 p) => p.a > 5 &&
            (0.2126f * p.r + 0.7152f * p.g + 0.0722f * p.b) < 25.5f;

        internal static float DarkCoverage(Color32[] pixels, out int visible, out int dark)
        {
            visible = dark = 0;
            if (pixels == null || pixels.Length == 0) return 0;
            int chunks = pixels.Length >= 65536 ? Math.Min(16, Environment.ProcessorCount) : 1;
            if (chunks <= 1)
            {
                for (int i = 0; i < pixels.Length; i++)
                {
                    var p = pixels[i];
                    if (p.a <= 5) continue;
                    visible++;
                    if (IsDarkVisible(p)) dark++;
                }
            }
            else
            {
                var rVis = new int[chunks]; var rDark = new int[chunks];
                int chunkSize = (pixels.Length + chunks - 1) / chunks;
                System.Threading.Tasks.Parallel.For(0, chunks, c =>
                {
                    int start = c * chunkSize;
                    int end = Math.Min(pixels.Length, start + chunkSize);
                    int lv = 0, ld = 0;
                    for (int i = start; i < end; i++)
                    {
                        var p = pixels[i];
                        if (p.a <= 5) continue;
                        lv++;
                        if (0.2126f * p.r + 0.7152f * p.g + 0.0722f * p.b < 25.5f) ld++;
                    }
                    rVis[c] = lv; rDark[c] = ld;
                });
                for (int c = 0; c < chunks; c++) { visible += rVis[c]; dark += rDark[c]; }
            }
            return visible == 0 ? 0 : (float)dark / visible;
        }

        // Average look on black over all view directions of a sphere, whose normals fill the disc evenly.
        // The average is taken as displayed: a linear one would turn black gray for a small, bright highlight.
        internal static Color DiscAverage(Texture2D texture, int maxSize, Vector2 scale, Vector2 offset) =>
            DiscAverage(texture, maxSize, scale, offset, FastPixelUtility.WorkingColorSpaceIsLinear);

        // workingLinear is explicit so tests can cover both spaces without changing the project setting.
        internal static Color DiscAverage(Texture2D texture, int maxSize, Vector2 scale, Vector2 offset,
            bool workingLinear)
        {
            const int steps = 128;
            var pixels = TextureEncoder.ReadPixels(texture, Mathf.Min(256, Mathf.Max(4, maxSize)), false,
                out int width, out int height);
            Color[] alternate = null;
            if (workingLinear != FastPixelUtility.WorkingColorSpaceIsLinear)
            {
                // SampleTextureLinear follows the project space, so convert the texels for the requested one.
                alternate = new Color[pixels.Length];
                for (int i = 0; i < pixels.Length; i++)
                {
                    Color32 pixel = pixels[i];
                    alternate[i] = workingLinear
                        ? FastPixelUtility.ToLinear(pixel)
                        : new Color(pixel.r * (1f / 255f), pixel.g * (1f / 255f),
                            pixel.b * (1f / 255f), pixel.a * (1f / 255f));
                }
            }
            double r = 0, g = 0, b = 0, a = 0;
            int count = 0;
            for (int y = 0; y < steps; y++)
                for (int x = 0; x < steps; x++)
                {
                    var normal = new Vector2((x + .5f) / steps * 2 - 1, (y + .5f) / steps * 2 - 1);
                    if (normal.sqrMagnitude > 1) continue;
                    var uv = (Vector2.Scale(normal, scale) + offset) * .5f + Vector2.one * .5f;
                    Color color = alternate == null
                        ? FastPixelUtility.SampleTextureLinear(pixels, width, height,
                            TextureWrapMode.Repeat, TextureWrapMode.Repeat, FilterMode.Bilinear, uv.x, uv.y)
                        : FastPixelUtility.SampleBilinearFloat(alternate, width, height,
                            TextureWrapMode.Repeat, TextureWrapMode.Repeat, uv.x, uv.y);
                    Color premultiplied = new Color(color.r * color.a, color.g * color.a, color.b * color.a);
                    // Working values are display-encoded only in a gamma project.
                    Color shown = workingLinear ? premultiplied.gamma : premultiplied;
                    r += shown.r; g += shown.g; b += shown.b;
                    a += color.a;
                    count++;
                }
            if (a <= 0) return Color.clear;
            float alpha = (float)(a / count);
            float averageR = (float)(r / count);
            float averageG = (float)(g / count);
            float averageB = (float)(b / count);
            if (!workingLinear)
            {
                Color display = new Color(averageR / alpha, averageG / alpha, averageB / alpha);
                display.a = alpha;
                return display;
            }
            Color light = new Color(averageR, averageG, averageB).linear;
            Color average = new Color(light.r / alpha, light.g / alpha, light.b / alpha).gamma;
            average.a = alpha;
            return average;
        }

        private static Color Representative(Texture texture, int maxSize, Color? tint = null)
        {
            using var timing = MaterialTiming.Measure("representative");
            if (!texture) return Color.white;
            var key = new SampleCacheKey(texture, maxSize, tint ?? Color.white);
            if (MaterialTiming.IsActive && representativeCache.TryGetValue(key, out var cached))
            {
                MaterialTiming.Count("representative");
                return cached;
            }
            var pixels = TextureEncoder.ReadPixels(texture, Mathf.Min(256, Mathf.Max(4, maxSize)), false, out _, out _);
            {
                Color rankingTint = (tint ?? Color.white).linear;
                // MatCapは大半が暗く、狭い色付きハイライトだけで外観を作ることがある。
                // 全画素平均ではその色が1/255程度まで沈み、黒い装飾を救済できない。
                // 明るさだけを最大化すると白い鏡面を拾うため、彩度も含むスコアの上位12%を
                // 面積加重平均し、安定した「代表的な有彩色」を得る。
                var ranked = pixels.Select(p =>
                {
                    double alpha = p.a / 255.0;
                    // Rank after tint: a bright cyan texel multiplied by a red tint is black.
                    // Ranking untinted texels can discard the red region that actually contributes.
                    Color pixelLinear = ((Color)p).linear;
                    double red=pixelLinear.r*rankingTint.r, green=pixelLinear.g*rankingTint.g, blue=pixelLinear.b*rankingTint.b;
                    double maximum = Math.Max(red, Math.Max(green, blue));
                    double minimum = Math.Min(red, Math.Min(green, blue));
                    double saturation = maximum <= 1e-8 ? 0 : (maximum - minimum) / maximum;
                    return new { pixel = p, score = alpha * maximum * (0.25 + 0.75 * saturation) };
                }).Where(x => x.score > 0.002).OrderByDescending(x => x.score).ToArray();
                int take = Math.Max(1, (int)Math.Ceiling(ranked.Length * 0.12));
                double r = 0, g = 0, b = 0, a = 0, weight = 0;
                foreach (var x in ranked.Take(take))
                {
                    double w = x.score * x.score;
                    Color pixelLinear = ((Color)x.pixel).linear;
                    r += pixelLinear.r * w; g += pixelLinear.g * w; b += pixelLinear.b * w;
                    a += x.pixel.a * w; weight += w;
                }
                Color result = weight <= 0 ? Color.clear : new Color((float)(r / weight),
                    (float)(g / weight), (float)(b / weight), (float)(a / weight / 255.0)).gamma;
                if (MaterialTiming.IsActive)
                {
                    representativeCache[key] = result;
                    MaterialTiming.RegisterCleanup(ClearSampleCaches);
                }
                return result;
            }
        }

        private static float MaskAverage(Texture texture, int maxSize)
        {
            using var timing = MaterialTiming.Measure("maskAverage");
            if (!texture) return 1f;
            var key = new SampleCacheKey(texture, maxSize, Color.white);
            if (MaterialTiming.IsActive && maskAverageCache.TryGetValue(key, out var cached))
            {
                MaterialTiming.Count("maskAverage");
                return cached;
            }
            var pixels = TextureEncoder.ReadPixels(texture, Mathf.Min(256, Mathf.Max(4, maxSize)), false, out _, out _);
            if (pixels.Length == 0) return 1f;
            long sumR = 0;
            for (int i = 0; i < pixels.Length; i++) sumR += pixels[i].r;
            float average = Mathf.Clamp01((float)sumR / (pixels.Length * 255f));
            if (MaterialTiming.IsActive)
            {
                maskAverageCache[key] = average;
                MaterialTiming.RegisterCleanup(ClearSampleCaches);
            }
            return average;
        }
        private static float F(Material m, string p) => m.HasProperty(p) ? m.GetFloat(p) : 0;
    }
}
