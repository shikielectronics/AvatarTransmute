using System;
using System.Collections.Generic;
using UnityEngine;

namespace AvatarTransmute
{
    internal enum LilNormalMapPlan
    {
        Omitted,
        ExistingMap,
        BakeCombined,
        BakeSecondOnly,
        SkipNonUv0
    }

    internal sealed class LilNormalBakeResult
    {
        internal byte[] png;
        internal int width, height;
        internal int mainWidth, mainHeight, secondWidth, secondHeight;
        internal float mainScale, secondScale;
        internal Vector2 uvScale, uvOffset;
        internal TextureWrapMode wrapU, wrapV;
        internal FilterMode filterMode;
        internal string scaleMaskName;
    }

    internal static class LilNormalBlend
    {
        private readonly struct BakeKey : IEquatable<BakeKey>
        {
            private readonly Texture main, second, mask, mainSampler;
            private readonly int maxSize;
            private readonly float mainScale, secondScale;
            private readonly Vector2 uvScale, uvOffset, secondUvScale, secondUvOffset;
            private readonly Vector2 mainTexScale, mainTexOffset, maskScale, maskOffset;
            private readonly ColorSpace colorSpace;
            private readonly TextureWrapMode wrapU, wrapV;
            private readonly FilterMode filterMode;

            internal BakeKey(Texture main, Texture second, Texture mask, Texture mainSampler, int maxSize,
                float mainScale, float secondScale, Vector2 uvScale, Vector2 uvOffset,
                Vector2 secondUvScale, Vector2 secondUvOffset, Vector2 mainTexScale,
                Vector2 mainTexOffset, Vector2 maskScale, Vector2 maskOffset,
                ColorSpace colorSpace, TextureWrapMode wrapU, TextureWrapMode wrapV, FilterMode filterMode)
            {
                this.main = main;
                this.second = second;
                this.mask = mask;
                this.mainSampler = mainSampler;
                this.maxSize = maxSize;
                this.mainScale = mainScale;
                this.secondScale = secondScale;
                this.uvScale = uvScale;
                this.uvOffset = uvOffset;
                this.secondUvScale = secondUvScale;
                this.secondUvOffset = secondUvOffset;
                this.mainTexScale = mainTexScale;
                this.mainTexOffset = mainTexOffset;
                this.maskScale = maskScale;
                this.maskOffset = maskOffset;
                this.colorSpace = colorSpace;
                this.wrapU = wrapU;
                this.wrapV = wrapV;
                this.filterMode = filterMode;
            }

            public bool Equals(BakeKey other) =>
                object.ReferenceEquals(main, other.main) && object.ReferenceEquals(second, other.second) &&
                object.ReferenceEquals(mask, other.mask) && object.ReferenceEquals(mainSampler, other.mainSampler) &&
                maxSize == other.maxSize && mainScale.Equals(other.mainScale) && secondScale.Equals(other.secondScale) &&
                uvScale.Equals(other.uvScale) && uvOffset.Equals(other.uvOffset) &&
                secondUvScale.Equals(other.secondUvScale) && secondUvOffset.Equals(other.secondUvOffset) &&
                mainTexScale.Equals(other.mainTexScale) && mainTexOffset.Equals(other.mainTexOffset) &&
                maskScale.Equals(other.maskScale) && maskOffset.Equals(other.maskOffset) &&
                colorSpace == other.colorSpace && wrapU == other.wrapU && wrapV == other.wrapV &&
                filterMode == other.filterMode;

            public override bool Equals(object obj) => obj is BakeKey other && Equals(other);

            public override int GetHashCode()
            {
                unchecked
                {
                    int hash = main ? main.GetInstanceID() : 0;
                    hash = hash * 397 ^ (second ? second.GetInstanceID() : 0);
                    hash = hash * 397 ^ (mask ? mask.GetInstanceID() : 0);
                    hash = hash * 397 ^ (mainSampler ? mainSampler.GetInstanceID() : 0);
                    hash = hash * 397 ^ maxSize;
                    hash = hash * 397 ^ mainScale.GetHashCode();
                    hash = hash * 397 ^ secondScale.GetHashCode();
                    hash = hash * 397 ^ uvScale.GetHashCode();
                    hash = hash * 397 ^ uvOffset.GetHashCode();
                    hash = hash * 397 ^ secondUvScale.GetHashCode();
                    hash = hash * 397 ^ secondUvOffset.GetHashCode();
                    hash = hash * 397 ^ mainTexScale.GetHashCode();
                    hash = hash * 397 ^ mainTexOffset.GetHashCode();
                    hash = hash * 397 ^ maskScale.GetHashCode();
                    hash = hash * 397 ^ maskOffset.GetHashCode();
                    hash = hash * 397 ^ (int)colorSpace;
                    hash = hash * 397 ^ (int)wrapU;
                    hash = hash * 397 ^ (int)wrapV;
                    return hash * 397 ^ (int)filterMode;
                }
            }
        }

        private static readonly Dictionary<BakeKey, byte[]> pngCache = new Dictionary<BakeKey, byte[]>();
        private const long MaxCachedPngBytes = 32L * 1024 * 1024;
        private static long cachedPngBytes;

        internal static LilNormalMapPlan ResolvePlan(bool omitNormalMaps, bool mainEnabled, bool hasMain,
            bool secondEnabled, bool hasSecond, int secondUvMode)
        {
            if (omitNormalMaps) return LilNormalMapPlan.Omitted;
            if (!secondEnabled || !hasSecond) return LilNormalMapPlan.ExistingMap;
            if (secondUvMode != 0) return LilNormalMapPlan.SkipNonUv0;
            return mainEnabled && hasMain ? LilNormalMapPlan.BakeCombined : LilNormalMapPlan.BakeSecondOnly;
        }

        internal static bool IsSecondMapEnabled(Material material) => material &&
            material.HasProperty("_UseBump2ndMap") && material.GetFloat("_UseBump2ndMap") != 0 &&
            material.HasProperty("_Bump2ndMap") && material.GetTexture("_Bump2ndMap");

        internal static int SecondMapUvMode(Material material)
        {
            if (!material || !material.HasProperty("_Bump2ndMap_UVMode")) return 0;
            float mode = material.GetFloat("_Bump2ndMap_UVMode");
            // Match lilToon's shader comparisons, which select UV1/2/3 only for exact values 1/2/3.
            return mode == 1 ? 1 : mode == 2 ? 2 : mode == 3 ? 3 : 0;
        }

        internal static Vector3 UnpackNormalScale(Vector3 normal, float scale)
        {
            normal.x *= scale;
            normal.y *= scale;
            normal.z = Mathf.Sqrt(1f - Mathf.Clamp01(normal.x * normal.x + normal.y * normal.y));
            return normal;
        }

        internal static Vector3 BlendNormal(Vector3 destination, Vector3 source)
        {
            // lilBlendNormal returns this unnormalized tangent-space vector. Normalize after
            // blending because the final VRM normal texture stores a unit normal.
            var blended = new Vector3(destination.x + source.x, destination.y + source.y,
                destination.z * source.z);
            return blended.sqrMagnitude < 1e-8f ? Vector3.forward : blended.normalized;
        }

        internal static bool TryBake(Material material, int maxSize, out LilNormalBakeResult result,
            out string skipReason)
        {
            result = null;
            skipReason = null;
            if (!IsSecondMapEnabled(material))
            {
                skipReason = "The second normal map is not enabled or has no texture.";
                return false;
            }

            if (SecondMapUvMode(material) != 0)
            {
                skipReason = "The second normal map uses a UV set other than UV0.";
                return false;
            }
            if (material.HasProperty("_MainTex_ScrollRotate") &&
                material.GetVector("_MainTex_ScrollRotate") != Vector4.zero)
            {
                skipReason = "The main UV is animated or rotated and cannot be represented by a static normal texture.";
                return false;
            }
            if (FloatOf(material, "_ShiftBackfaceUV", 0) != 0)
            {
                skipReason = "The main normal UV differs on backfaces and cannot be represented by one baked texture.";
                return false;
            }
            if (FloatOf(material, "_UseParallax", 0) != 0 || FloatOf(material, "_UsePOM", 0) != 0)
            {
                skipReason = "Parallax changes the main normal UV per view and cannot be represented by a static normal texture.";
                return false;
            }

            var mainSource = material.HasProperty("_BumpMap") ? material.GetTexture("_BumpMap") : null;
            bool mainEnabled = mainSource && material.HasProperty("_UseBumpMap") &&
                material.GetFloat("_UseBumpMap") != 0;
            if (!mainEnabled) mainSource = null;
            var secondSource = material.GetTexture("_Bump2ndMap");
            var scaleMask = material.HasProperty("_Bump2ndScaleMask")
                ? material.GetTexture("_Bump2ndScaleMask") : null;

            if (!(secondSource is Texture2D))
            {
                skipReason = "The second normal map is not a Texture2D.";
                return false;
            }
            if (mainSource && !(mainSource is Texture2D))
            {
                skipReason = "The main normal map is not a Texture2D.";
                return false;
            }
            if (scaleMask && !(scaleMask is Texture2D))
            {
                skipReason = "The second normal scale mask is not a Texture2D.";
                return false;
            }

            var mainTexture = mainSource as Texture2D;
            var secondTexture = (Texture2D)secondSource;
            var maskTexture = scaleMask as Texture2D;
            var mainSampler = material.HasProperty("_MainTex") ? material.GetTexture("_MainTex") : null;
            Vector2 mainTexScale = TextureScale(material, "_MainTex");
            Vector2 mainTexOffset = TextureOffset(material, "_MainTex");
            Vector2 mainMapScale = TextureScale(material, "_BumpMap");
            Vector2 mainMapOffset = TextureOffset(material, "_BumpMap");
            Vector2 secondUvScale = TextureScale(material, "_Bump2ndMap");
            Vector2 secondUvOffset = TextureOffset(material, "_Bump2ndMap");
            Vector2 maskScale = TextureScale(material, "_Bump2ndScaleMask");
            Vector2 maskOffset = TextureOffset(material, "_Bump2ndScaleMask");

            Vector2 uvScale = mainTexture
                ? Vector2.Scale(mainTexScale, mainMapScale)
                : secondUvScale;
            Vector2 uvOffset = mainTexture
                ? Vector2.Scale(mainTexOffset, mainMapScale) + mainMapOffset
                : secondUvOffset;
            if (!HasNonZeroFiniteScale(uvScale))
            {
                skipReason = "The main normal UV transform has a zero or invalid tiling component.";
                return false;
            }

            TextureWrapMode mainWrapU = mainSampler ? mainSampler.wrapModeU : TextureWrapMode.Repeat;
            TextureWrapMode mainWrapV = mainSampler ? mainSampler.wrapModeV : TextureWrapMode.Repeat;
            TextureWrapMode wrapU = mainTexture ? mainWrapU : TextureWrapMode.Repeat;
            TextureWrapMode wrapV = mainTexture ? mainWrapV : TextureWrapMode.Repeat;
            FilterMode filterMode = mainTexture && mainSampler ? mainSampler.filterMode : FilterMode.Bilinear;
            if (mainTexture && (wrapU != TextureWrapMode.Repeat || wrapV != TextureWrapMode.Repeat))
            {
                skipReason = "The main normal sampler does not repeat, so it cannot share one texture sampler with lilToon's repeating second map.";
                return false;
            }
            if (mainTexture && filterMode == FilterMode.Point)
            {
                skipReason = "The main normal sampler uses point filtering while lilToon's second map uses linear filtering.";
                return false;
            }
            if (maskTexture && (mainWrapU != TextureWrapMode.Repeat || mainWrapV != TextureWrapMode.Repeat))
            {
                skipReason = "The scale mask sampler does not repeat and cannot be represented by the baked normal texture.";
                return false;
            }
            if (maskTexture && mainSampler && mainSampler.filterMode == FilterMode.Point)
            {
                skipReason = "The scale mask sampler uses point filtering while the baked normal texture requires linear filtering.";
                return false;
            }
            if (mainTexture && (!HasIntegralRepeatRatio(secondUvScale.x, uvScale.x) ||
                                !HasIntegralRepeatRatio(secondUvScale.y, uvScale.y)))
            {
                skipReason = "The second map tiling cannot be represented at the configured output resolution without ambiguous resampling.";
                return false;
            }
            if (maskTexture)
            {
                Vector2 maskUvScale = Vector2.Scale(mainTexScale, maskScale);
                if (!HasIntegralRepeatRatio(maskUvScale.x, uvScale.x) ||
                    !HasIntegralRepeatRatio(maskUvScale.y, uvScale.y))
                {
                    skipReason = "The scale mask tiling cannot be represented at the configured output resolution without ambiguous resampling.";
                    return false;
                }
            }

            int safeMaxSize = Mathf.Max(1, maxSize);
            float mainStrength = mainTexture ? FloatOf(material, "_BumpScale", 1f) : 1f;
            float secondStrength = FloatOf(material, "_Bump2ndScale", 1f);
            var key = new BakeKey(mainTexture, secondTexture, maskTexture, mainSampler, safeMaxSize,
                mainStrength, secondStrength, uvScale, uvOffset, secondUvScale, secondUvOffset,
                mainTexScale, mainTexOffset, maskScale, maskOffset, QualitySettings.activeColorSpace,
                wrapU, wrapV, filterMode);
            bool cache = MaterialTiming.ShouldCacheDuplicateBake(material);
            if (cache && pngCache.TryGetValue(key, out var cachedPng))
            {
                MaterialTiming.Count("lilNormalBakePng");
                result = CreateResult((byte[])cachedPng.Clone(), mainTexture, secondTexture, safeMaxSize,
                    mainStrength, secondStrength, uvScale, uvOffset, wrapU, wrapV, filterMode,
                    maskTexture ? maskTexture.name : null);
                return true;
            }

            Color32[] mainPixels = null, secondPixels, maskPixels = null;
            int mainW = 0, mainH = 0, secondW, secondH, maskW = 0, maskH = 0;
            if (mainTexture)
                mainPixels = TextureEncoder.ReadPixels(mainTexture, safeMaxSize, true, out mainW, out mainH);
            secondPixels = TextureEncoder.ReadPixels(secondTexture, safeMaxSize, true, out secondW, out secondH);
            if (maskTexture)
                maskPixels = TextureEncoder.ReadPixels(maskTexture, safeMaxSize, false, out maskW, out maskH);

            int sourceWidth = mainTexture ? Mathf.Max(mainTexture.width, secondTexture.width) : secondTexture.width;
            int sourceHeight = mainTexture ? Mathf.Max(mainTexture.height, secondTexture.height) : secondTexture.height;
            float ratio = Mathf.Min(1f, (float)safeMaxSize / Mathf.Max(sourceWidth, sourceHeight));
            int width = Mathf.Max(1, Mathf.RoundToInt(sourceWidth * ratio));
            int height = Mathf.Max(1, Mathf.RoundToInt(sourceHeight * ratio));
            var pixels = new Color32[width * height];

            float invW = 1f / width;
            float invH = 1f / height;
            float invUvScaleX = 1f / uvScale.x;
            float invUvScaleY = 1f / uvScale.y;
            bool hasMain = mainPixels != null;
            bool hasMask = maskPixels != null;

            System.Threading.Tasks.Parallel.For(0, height, y =>
            {
                float uvY = (y + 0.5f) * invH;
                float uv0Y = (uvY - uvOffset.y) * invUvScaleY;
                float secondUvY = uv0Y * secondUvScale.y + secondUvOffset.y;
                float scaleMaskUvY = hasMask ? (uv0Y * mainTexScale.y + mainTexOffset.y) * maskScale.y + maskOffset.y : 0f;
                int rowOffset = y * width;
                for (int x = 0; x < width; x++)
                {
                    float uvX = (x + 0.5f) * invW;
                    float uv0X = (uvX - uvOffset.x) * invUvScaleX;
                    Vector3 normal = hasMain
                        ? UnpackNormalScale(SampleNormal(mainPixels, mainW, mainH, wrapU, wrapV, uvX, uvY), mainStrength)
                        : Vector3.forward;

                    float secondUvX = uv0X * secondUvScale.x + secondUvOffset.x;
                    float effectiveSecondScale = secondStrength;
                    if (hasMask)
                    {
                        float scaleMaskUvX = (uv0X * mainTexScale.x + mainTexOffset.x) * maskScale.x + maskOffset.x;
                        effectiveSecondScale *= FastPixelUtility.SampleBilinear(
                            maskPixels, maskW, maskH, mainWrapU, mainWrapV, scaleMaskUvX, scaleMaskUvY).r;
                    }
                    Vector3 secondNormal = UnpackNormalScale(
                        SampleNormal(secondPixels, secondW, secondH, TextureWrapMode.Repeat, TextureWrapMode.Repeat,
                            secondUvX, secondUvY),
                        effectiveSecondScale);
                    Vector3 blended = BlendNormal(normal, secondNormal);
                    pixels[rowOffset + x] = new Color32(
                        FastPixelUtility.FloatToByte(blended.x * 0.5f + 0.5f),
                        FastPixelUtility.FloatToByte(blended.y * 0.5f + 0.5f),
                        FastPixelUtility.FloatToByte(blended.z * 0.5f + 0.5f), 255);
                }
            });

            byte[] png = MaterialTiming.EncodeToPng(pixels, width, height, true);
            if (png == null || png.Length == 0)
                throw new InvalidOperationException("A lilToon combined normal map could not be encoded.");
            result = CreateResult(png, mainTexture, secondTexture, width, height,
                mainStrength, secondStrength, uvScale, uvOffset, wrapU, wrapV, filterMode,
                maskTexture ? maskTexture.name : null);
            if (cache && png != null && png.Length <= 8 * 1024 * 1024 &&
                cachedPngBytes + png.Length <= MaxCachedPngBytes)
            {
                pngCache[key] = (byte[])png.Clone();
                cachedPngBytes += png.Length;
                MaterialTiming.RegisterCleanup(ClearPngCache);
            }
            return true;
        }

        private static LilNormalBakeResult CreateResult(byte[] png, Texture2D mainTexture,
            Texture2D secondTexture, int maxSize, float mainScale, float secondScale,
            Vector2 uvScale, Vector2 uvOffset, TextureWrapMode wrapU, TextureWrapMode wrapV,
            FilterMode filterMode, string scaleMaskName)
        {
            int width, height;
            if (mainTexture == null)
            {
                float ratio = Mathf.Min(1f, (float)maxSize / Mathf.Max(secondTexture.width, secondTexture.height));
                width = Mathf.Max(1, Mathf.RoundToInt(secondTexture.width * ratio));
                height = Mathf.Max(1, Mathf.RoundToInt(secondTexture.height * ratio));
            }
            else
            {
                int sourceWidth = Mathf.Max(mainTexture.width, secondTexture.width);
                int sourceHeight = Mathf.Max(mainTexture.height, secondTexture.height);
                float ratio = Mathf.Min(1f, (float)maxSize / Mathf.Max(sourceWidth, sourceHeight));
                width = Mathf.Max(1, Mathf.RoundToInt(sourceWidth * ratio));
                height = Mathf.Max(1, Mathf.RoundToInt(sourceHeight * ratio));
            }
            return CreateResult(png, mainTexture, secondTexture, width, height, mainScale,
                secondScale, uvScale, uvOffset, wrapU, wrapV, filterMode, scaleMaskName);
        }

        private static LilNormalBakeResult CreateResult(byte[] png, Texture2D mainTexture,
            Texture2D secondTexture, int width, int height, float mainScale, float secondScale,
            Vector2 uvScale, Vector2 uvOffset, TextureWrapMode wrapU, TextureWrapMode wrapV,
            FilterMode filterMode, string scaleMaskName) => new LilNormalBakeResult
        {
            png = png,
            width = width,
            height = height,
            mainWidth = mainTexture ? mainTexture.width : 0,
            mainHeight = mainTexture ? mainTexture.height : 0,
            secondWidth = secondTexture.width,
            secondHeight = secondTexture.height,
            mainScale = mainScale,
            secondScale = secondScale,
            uvScale = uvScale,
            uvOffset = uvOffset,
            wrapU = wrapU,
            wrapV = wrapV,
            filterMode = filterMode,
            scaleMaskName = scaleMaskName
        };

        private static Vector3 SampleNormal(Color32[] pixels, int width, int height,
            TextureWrapMode wrapU, TextureWrapMode wrapV, float u, float v)
        {
            Color sample = FastPixelUtility.SampleBilinear(pixels, width, height, wrapU, wrapV, u, v);
            return new Vector3(sample.r * 2f - 1f, sample.g * 2f - 1f, sample.b * 2f - 1f);
        }

        private static bool HasNonZeroFiniteScale(Vector2 scale) => IsFinite(scale.x) && IsFinite(scale.y) &&
            Mathf.Abs(scale.x) > 1e-6f && Mathf.Abs(scale.y) > 1e-6f;

        private static bool HasIntegralRepeatRatio(float numerator, float denominator)
        {
            if (!IsFinite(numerator) || !IsFinite(denominator) || Mathf.Abs(denominator) <= 1e-6f)
                return false;
            float ratio = numerator / denominator;
            // The output is capped at the largest source resolution, so a higher relative
            // frequency would alias and cannot be represented unambiguously in that texture.
            return IsFinite(ratio) && Mathf.Abs(ratio) <= 1f &&
                Mathf.Abs(ratio - Mathf.Round(ratio)) <= 1e-4f;
        }

        private static bool IsFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

        private static Vector2 TextureScale(Material material, string property) =>
            material.HasProperty(property) ? material.GetTextureScale(property) : Vector2.one;

        private static Vector2 TextureOffset(Material material, string property) =>
            material.HasProperty(property) ? material.GetTextureOffset(property) : Vector2.zero;

        private static float FloatOf(Material material, string property, float fallback) =>
            material.HasProperty(property) ? material.GetFloat(property) : fallback;

        private static void ClearPngCache()
        {
            pngCache.Clear();
            cachedPngBytes = 0;
        }
    }
}
