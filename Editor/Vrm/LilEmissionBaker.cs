using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

namespace AvatarTransmute
{
    internal static class LilEmissionBaker
    {
        private static readonly string[] LayerSuffixes = { "", "2nd" };

        internal static bool Active(Material material)
        {
            if (!material || !LilToonBaker.IsLilToon(material)) return false;
            foreach (string s in LayerSuffixes)
                if (FloatOf(material, "_UseEmission" + s, 0) != 0) return true;
            return false;
        }

        internal static byte[] Bake(Material material, int maxSize, AvatarReport report,
            out float strength, byte[] albedoPng = null, Action<Color[], int, int> surface = null)
        {
            strength = 1;
            int w = 4, h = 4;
            var layers = new List<(Color tint, Vector2 mapScale, Vector2 mapOffset,
                TextureWrapMode mapWrapU, TextureWrapMode mapWrapV, Color32[] mapPixels, int mapW, int mapH,
                Vector2 maskScale, Vector2 maskOffset,
                TextureWrapMode maskWrapU, TextureWrapMode maskWrapV, Color32[] maskPixels, int maskW, int maskH,
                int mode, float mainStrength)>();
            {
                foreach (string s in LayerSuffixes)
                {
                    if (FloatOf(material, "_UseEmission" + s, 0) == 0) continue;
                    var map = material.HasProperty("_Emission" + s + "Map") ? material.GetTexture("_Emission" + s + "Map") : null;
                    var mask = material.HasProperty("_Emission" + s + "BlendMask") ? material.GetTexture("_Emission" + s + "BlendMask") : null;
                    Color32[] mapPixels = null; int mapW = 0, mapH = 0;
                    if (map is Texture2D)
                    {
                        mapPixels = TextureEncoder.ReadPixels(map, maxSize, false, out mapW, out mapH);
                        w = Mathf.Max(w, mapW); h = Mathf.Max(h, mapH);
                    }
                    Color32[] maskPixels = null; int maskW = 0, maskH = 0;
                    if (mask is Texture2D)
                    {
                        maskPixels = TextureEncoder.ReadPixels(mask, maxSize, false, out maskW, out maskH);
                        w = Mathf.Max(w, maskW); h = Mathf.Max(h, maskH);
                    }
                    layers.Add((ColorOf(material, "_Emission" + s + "Color", Color.black),
                        ScaleOf(material, "_Emission" + s + "Map"), OffsetOf(material, "_Emission" + s + "Map"),
                        map ? map.wrapModeU : TextureWrapMode.Repeat, map ? map.wrapModeV : TextureWrapMode.Repeat,
                        mapPixels, mapW, mapH,
                        ScaleOf(material, "_Emission" + s + "BlendMask"), OffsetOf(material, "_Emission" + s + "BlendMask"),
                        mask ? mask.wrapModeU : TextureWrapMode.Repeat, mask ? mask.wrapModeV : TextureWrapMode.Repeat,
                        maskPixels, maskW, maskH,
                        Mathf.RoundToInt(FloatOf(material, "_Emission" + s + "BlendMode", 1)),
                        Mathf.Clamp01(FloatOf(material, "_Emission" + s + "MainStrength", 0))));
                }
                if (layers.Count == 0) return null;

                Color32[] albedoPixels = null;
                int albedoW = 0, albedoH = 0;
                if (albedoPng != null && MaterialTiming.TryGetPixels(albedoPng, out albedoPixels, out albedoW, out albedoH))
                {
                    w = Mathf.Max(w, albedoW);
                    h = Mathf.Max(h, albedoH);
                }

                var raw = new Color[w * h];
                var factors = new Color[w * h];
                for (int i = 0; i < factors.Length; i++) factors[i] = Color.white;
                var mainScale = ScaleOf(material, "_MainTex");
                var mainOffset = OffsetOf(material, "_MainTex");
                float invW = 1f / w, invH = 1f / h;
                bool anySurfaceModified = false;
                float peak = 0f;
                object peakLock = new object();

                Parallel.For(0, h,
                    () => (localPeak: 0f, localModified: false),
                    (y, _, state) =>
                    {
                        float v = (y + 0.5f) * invH;
                        float mainV = v * mainScale.y + mainOffset.y;
                        int rowOffset = y * w;
                        for (int x = 0; x < w; x++)
                        {
                            float u = (x + 0.5f) * invW;
                            float mainU = u * mainScale.x + mainOffset.x;
                            int i = rowOffset + x;
                            Color sum = Color.black;
                            Color factor = Color.white;
                            for (int l = 0; l < layers.Count; l++)
                            {
                                var layer = layers[l];
                                Color tex = Color.white;
                                if (layer.mapPixels != null)
                                {
                                    float lu = u * layer.mapScale.x + layer.mapOffset.x;
                                    float lv = v * layer.mapScale.y + layer.mapOffset.y;
                                    tex = FastPixelUtility.SampleBilinear(layer.mapPixels, layer.mapW, layer.mapH,
                                        layer.mapWrapU, layer.mapWrapV, lu, lv);
                                }
                                Color mask = Color.white;
                                if (layer.maskPixels != null)
                                {
                                    float mu = mainU * layer.maskScale.x + layer.maskOffset.x;
                                    float mv = mainV * layer.maskScale.y + layer.maskOffset.y;
                                    mask = FastPixelUtility.SampleBilinear(layer.maskPixels, layer.maskW, layer.maskH,
                                        layer.maskWrapU, layer.maskWrapV, mu, mv);
                                }
                                Color albedoLinear = Color.white;
                                if (albedoPixels != null)
                                {
                                    albedoLinear = (albedoW == w && albedoH == h)
                                        ? FastPixelUtility.ToLinear(albedoPixels[i])
                                        : FastPixelUtility.SampleBilinearLinear(albedoPixels, albedoW, albedoH,
                                            TextureWrapMode.Clamp, TextureWrapMode.Clamp, mainU, mainV);
                                }
                                Color tintLinear = layer.tint.linear;
                                Color texLinear = new Color(
                                    FastPixelUtility.SrgbToLinearExact(tex.r),
                                    FastPixelUtility.SrgbToLinearExact(tex.g),
                                    FastPixelUtility.SrgbToLinearExact(tex.b),
                                    tex.a);
                                Color e = new Color(
                                    texLinear.r * tintLinear.r,
                                    texLinear.g * tintLinear.g,
                                    texLinear.b * tintLinear.b,
                                    texLinear.a * tintLinear.a);
                                e.r *= Mathf.Lerp(1f, albedoLinear.r, layer.mainStrength);
                                e.g *= Mathf.Lerp(1f, albedoLinear.g, layer.mainStrength);
                                e.b *= Mathf.Lerp(1f, albedoLinear.b, layer.mainStrength);
                                float alpha = Mathf.Clamp01(e.a * mask.r * mask.a);
                                if (layer.mode == 0)
                                {
                                    float k = 1f - alpha;
                                    factor.r *= k; factor.g *= k; factor.b *= k;
                                    sum.r += e.r * alpha; sum.g += e.g * alpha; sum.b += e.b * alpha;
                                    if (alpha > 0f) state.localModified = true;
                                }
                                else if (layer.mode == 2)
                                {
                                    sum.r = sum.r + e.r * alpha - sum.r * e.r * alpha;
                                    sum.g = sum.g + e.g * alpha - sum.g * e.g * alpha;
                                    sum.b = sum.b + e.b * alpha - sum.b * e.b * alpha;
                                }
                                else if (layer.mode == 3)
                                {
                                    factor.r *= Mathf.Lerp(1f, e.r, alpha);
                                    factor.g *= Mathf.Lerp(1f, e.g, alpha);
                                    factor.b *= Mathf.Lerp(1f, e.b, alpha);
                                    if (alpha > 0f) state.localModified = true;
                                }
                                else
                                {
                                    sum.r += e.r * alpha; sum.g += e.g * alpha; sum.b += e.b * alpha;
                                }
                            }
                            raw[i] = sum;
                            factors[i] = factor;
                            if (sum.r > state.localPeak) state.localPeak = sum.r;
                            if (sum.g > state.localPeak) state.localPeak = sum.g;
                            if (sum.b > state.localPeak) state.localPeak = sum.b;
                        }
                        return state;
                    },
                    state =>
                    {
                        lock (peakLock)
                        {
                            if (state.localPeak > peak) peak = state.localPeak;
                            if (state.localModified) anySurfaceModified = true;
                        }
                    });

                strength = Mathf.Max(1f, peak);
                float invStrength = 1f / strength;
                var outPixels = new Color32[raw.Length];
                Parallel.For(0, raw.Length, i =>
                {
                    Color c = raw[i];
                    outPixels[i] = new Color32(
                        FastPixelUtility.LinearToSrgbByte(c.r * invStrength),
                        FastPixelUtility.LinearToSrgbByte(c.g * invStrength),
                        FastPixelUtility.LinearToSrgbByte(c.b * invStrength),
                        255);
                });

                if (anySurfaceModified)
                    surface?.Invoke(factors, w, h);

                report?.Add(Severity.Info, "LILTOON_EMISSION_BAKED", material.name,
                    $"lilToonのEmissionをベイクしました（強さ {strength:F2}、{w}x{h}）。");
                return MaterialTiming.EncodeToPng(outPixels, w, h, true);
            }
        }

        internal static byte[] AdjustSurface(byte[] png, Material material, Color[] factors, int fw, int fh)
        {
            if (png == null || factors == null || fw <= 0 || fh <= 0) return png;
            bool allWhite = true;
            for (int i = 0; i < factors.Length; i++)
            {
                var f = factors[i];
                if (Mathf.Abs(f.r - 1f) > 1e-5f || Mathf.Abs(f.g - 1f) > 1e-5f || Mathf.Abs(f.b - 1f) > 1e-5f)
                {
                    allWhite = false;
                    break;
                }
            }
            if (allWhite) return png;

            if (!MaterialTiming.TryGetPixels(png, out var pixels, out int w, out int h))
                return png;

            var outPixels = new Color32[pixels.Length];
            bool exactSize = fw == w && fh == h;
            float invW = 1f / w, invH = 1f / h;
            Parallel.For(0, h, y =>
            {
                float v = (y + 0.5f) * invH;
                int rowOffset = y * w;
                for (int x = 0; x < w; x++)
                {
                    int i = rowOffset + x;
                    Color32 src = pixels[i];
                    Color f = exactSize
                        ? factors[i]
                        : FastPixelUtility.SampleBilinearFloat(factors, fw, fh,
                            TextureWrapMode.Clamp, TextureWrapMode.Clamp, (x + 0.5f) * invW, v);
                    outPixels[i] = new Color32(
                        FastPixelUtility.LinearToSrgbByte(FastPixelUtility.SrgbByteToLinear[src.r] * f.r),
                        FastPixelUtility.LinearToSrgbByte(FastPixelUtility.SrgbByteToLinear[src.g] * f.g),
                        FastPixelUtility.LinearToSrgbByte(FastPixelUtility.SrgbByteToLinear[src.b] * f.b),
                        src.a);
                }
            });

            return MaterialTiming.EncodeToPng(outPixels, w, h, true);
        }

        private static float FloatOf(Material m, string p, float d) => m.HasProperty(p) ? m.GetFloat(p) : d;
        private static Color ColorOf(Material m, string p, Color d) => m.HasProperty(p) ? m.GetColor(p) : d;
        private static Vector2 ScaleOf(Material m, string p) => m.HasProperty(p) ? m.GetTextureScale(p) : Vector2.one;
        private static Vector2 OffsetOf(Material m, string p) => m.HasProperty(p) ? m.GetTextureOffset(p) : Vector2.zero;
    }
}
