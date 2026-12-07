using System;
using AvatarTransmute.ThirdParty.Newtonsoft.Json.Linq;
using UnityEngine;

namespace AvatarTransmute
{
    // Approximates lilToon RimLight, RimShade (VRM 1.0 inverted-additive), and upper-hemisphere
    // Backlight within MToon 0.x / 1.0's matcap + parametricRim + rimMultiplyTexture slots.
    internal static class LilRimApproximation
    {
        internal const int DefaultLutSize = 256;
        internal const float BacklightCompromiseGain = 0.35f;

        internal static float EvaluateLilToonStep(float value, float border, float blur)
        {
            float borderMin = Mathf.Clamp01(border - blur * 0.5f);
            float borderMax = Mathf.Clamp01(border + blur * 0.5f);
            return Mathf.Clamp01((value - borderMin) / Mathf.Clamp(borderMax - borderMin, 0.0001f, 1f));
        }

        internal static float EvaluateRimFactor(float nv, float fresnelPower, float border, float blur)
        {
            float fresnel = Mathf.Pow(Mathf.Clamp01(1f - Mathf.Abs(nv)), Mathf.Max(0.001f, fresnelPower));
            return EvaluateLilToonStep(fresnel, border, blur);
        }

        internal static Color[] GenerateRimLutPixels(int size, Color linearColor, float fresnelPower,
            float border, float blur, float upperHemisphereWeight = 0f)
        {
            size = Mathf.Max(4, size);
            var pixels = new Color[size * size];
            float upperWeight = Mathf.Clamp01(upperHemisphereWeight);
            for (int y = 0; y < size; y++)
            {
                float nvy = (y + 0.5f) / size * 2f - 1f;
                float hemi = upperWeight > 0f
                    ? Mathf.Lerp(1f, Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.15f, 0.55f, nvy)), upperWeight)
                    : 1f;
                for (int x = 0; x < size; x++)
                {
                    float nvx = (x + 0.5f) / size * 2f - 1f;
                    float r2 = Mathf.Min(1f, nvx * nvx + nvy * nvy);
                    float nvz = Mathf.Sqrt(Mathf.Max(0f, 1f - r2));
                    float factor = EvaluateRimFactor(nvz, fresnelPower, border, blur) * hemi;
                    pixels[y * size + x] = new Color(
                        linearColor.r * factor,
                        linearColor.g * factor,
                        linearColor.b * factor,
                        1f);
                }
            }
            return pixels;
        }

        internal static void FitParametricRim(float fresnelPower, float border, float blur,
            out float outFresnelPower, out float outLift)
        {
            const int samples = 64;
            var targets = new float[samples];
            for (int i = 0; i < samples; i++)
            {
                float nv = (i + 0.5f) / samples;
                targets[i] = EvaluateRimFactor(nv, fresnelPower, border, blur);
            }

            float bestPower = 5f;
            float bestLift = 0f;
            double bestError = double.PositiveInfinity;

            for (int li = -10; li <= 10; li++)
            {
                float lift = li * 0.05f;
                for (int pi = 1; pi <= 20; pi++)
                {
                    float power = pi <= 10 ? pi * 0.5f : 5f + (pi - 10) * 1.5f;
                    double err = EvaluateParametricError(targets, power, lift);
                    if (err < bestError)
                    {
                        bestError = err;
                        bestPower = power;
                        bestLift = lift;
                    }
                }
            }

            // Local refinement around the coarse optimum.
            float centerPower = bestPower;
            float centerLift = bestLift;
            for (int li = -5; li <= 5; li++)
            {
                float lift = Mathf.Clamp(centerLift + li * 0.01f, -0.5f, 0.5f);
                for (int pi = -5; pi <= 5; pi++)
                {
                    float power = Mathf.Clamp(centerPower + pi * 0.15f, 0.5f, 20f);
                    double err = EvaluateParametricError(targets, power, lift);
                    if (err < bestError)
                    {
                        bestError = err;
                        bestPower = power;
                        bestLift = lift;
                    }
                }
            }

            outFresnelPower = bestPower;
            outLift = bestLift;
        }

        private static double EvaluateParametricError(float[] targets, float power, float lift)
        {
            double error = 0d;
            for (int i = 0; i < targets.Length; i++)
            {
                float nv = (i + 0.5f) / targets.Length;
                float pred = Mathf.Pow(Mathf.Clamp01(1f - nv + lift), power);
                double diff = pred - targets[i];
                error += diff * diff;
            }
            return error;
        }

        internal static Color ComputeRimShadeScale(Color linearRimShadeColor, float alpha, float strength)
        {
            float a = Mathf.Clamp01(alpha) * Mathf.Clamp01(strength);
            return new Color(
                Mathf.Clamp(1f - a * (1f - Mathf.Clamp01(linearRimShadeColor.r)), 0.15f, 1f),
                Mathf.Clamp(1f - a * (1f - Mathf.Clamp01(linearRimShadeColor.g)), 0.15f, 1f),
                Mathf.Clamp(1f - a * (1f - Mathf.Clamp01(linearRimShadeColor.b)), 0.15f, 1f),
                1f);
        }

        internal static Color[] GenerateRimShadeInvertedMatcapPixels(int size, float fresnelPower,
            float border, float blur)
        {
            size = Mathf.Max(4, size);
            var pixels = new Color[size * size];
            for (int y = 0; y < size; y++)
            {
                float nvy = (y + 0.5f) / size * 2f - 1f;
                for (int x = 0; x < size; x++)
                {
                    float nvx = (x + 0.5f) / size * 2f - 1f;
                    float r2 = Mathf.Min(1f, nvx * nvx + nvy * nvy);
                    float nvz = Mathf.Sqrt(Mathf.Max(0f, 1f - r2));
                    float v = 1f - EvaluateRimFactor(nvz, fresnelPower, border, blur);
                    pixels[y * size + x] = new Color(v, v, v, 1f);
                }
            }
            return pixels;
        }

        internal static bool HasExportableRimLight(Material m, VrmExportOptions options)
        {
            if (!m || options == null || !options.exportLilToonRimLight || !options.forceMToon ||
                !LilToonBaker.IsLilToon(m))
                return false;
            if (FloatOf(m, "_UseRim", 0f) <= 0.5f) return false;
            int mode = Mathf.RoundToInt(FloatOf(m, "_RimBlendMode", 1f));
            if (mode != 1 && mode != 2) return false;
            return HasVisibleAdditiveColor(ColorOf(m, "_RimColor", Color.clear));
        }

        internal static bool HasExportableRimShade(Material m, VrmExportOptions options)
        {
            if (!m || options == null || !options.approximateLilToonRimShade || !options.forceMToon ||
                options.vrmVersion != VrmSpecVersion.Vrm1 || !options.exportMatcap ||
                !LilToonBaker.IsLilToon(m))
                return false;
            if (FloatOf(m, "_UseRimShade", 0f) <= 0.5f) return false;
            return HasVisibleRimShade(ColorOf(m, "_RimShadeColor", Color.white));
        }

        internal static bool HasExportableBacklight(Material m, VrmExportOptions options)
        {
            if (!m || options == null || !options.approximateLilToonBacklight || !options.forceMToon ||
                !LilToonBaker.IsLilToon(m))
                return false;
            if (FloatOf(m, "_UseBacklight", 0f) <= 0.5f) return false;
            return HasVisibleAdditiveColor(ColorOf(m, "_BacklightColor", Color.clear));
        }

        internal static bool TryApplyRimShadeInverted(Material source, byte[] basePng, byte[] shadePng,
            int maxSize, float strength, out byte[] darkenedBasePng, out byte[] darkenedShadePng,
            out byte[] rimMultiplyPng, out byte[] matcapPng)
        {
            darkenedBasePng = basePng;
            darkenedShadePng = shadePng;
            rimMultiplyPng = null;
            matcapPng = null;
            if (!source || basePng == null || basePng.Length == 0) return false;
            if (FloatOf(source, "_UseRimShade", 0f) <= 0.5f) return false;
            var rimShadeColor = ColorOf(source, "_RimShadeColor", Color.white);
            if (!HasVisibleRimShade(rimShadeColor)) return false;

            Color scale = ComputeRimShadeScale(rimShadeColor.linear, rimShadeColor.a, strength);
            if (!MaterialTiming.TryGetPixels(basePng, out var basePixels, out int w, out int h) ||
                basePixels == null || w <= 0 || h <= 0)
                return false;

            Color32[] shadePixels = null;
            if (shadePng != null && shadePng.Length > 0 &&
                MaterialTiming.TryGetPixels(shadePng, out var decodedShade, out int sw, out int sh) &&
                sw == w && sh == h)
                shadePixels = decodedShade;

            Color32[] maskPixels = null;
            int mw = 0, mh = 0;
            var maskSource = source.HasProperty("_RimShadeMask") ? source.GetTexture("_RimShadeMask") : null;
            if (maskSource is Texture2D)
                maskPixels = TextureEncoder.ReadPixels(maskSource, maxSize, false, out mw, out mh);

            var outBase = new Color32[basePixels.Length];
            var outShade = shadePixels != null ? new Color32[shadePixels.Length] : null;
            var outRimMul = new Color32[basePixels.Length];
            bool hasMask = maskPixels != null && mw > 0 && mh > 0;
            var srgbLut = FastPixelUtility.SrgbByteToLinear;
            float scaleR = scale.r, scaleG = scale.g, scaleB = scale.b;

            System.Threading.Tasks.Parallel.For(0, h, y =>
            {
                int rowOffset = y * w;
                int my = hasMask ? Math.Max(0, Math.Min(mh - 1, y * mh / h)) : 0;
                int maskRow = my * mw;
                for (int x = 0; x < w; x++)
                {
                    int i = rowOffset + x;
                    float maskR = 1f;
                    if (hasMask)
                    {
                        int mx = Math.Max(0, Math.Min(mw - 1, x * mw / w));
                        maskR = maskPixels[maskRow + mx].r * (1f / 255f);
                    }
                    float sr = 1f + (scaleR - 1f) * maskR;
                    float sg = 1f + (scaleG - 1f) * maskR;
                    float sb = 1f + (scaleB - 1f) * maskR;

                    Color32 bp = basePixels[i];
                    float br = srgbLut[bp.r];
                    float bg = srgbLut[bp.g];
                    float bb = srgbLut[bp.b];
                    outBase[i] = new Color32(
                        FastPixelUtility.LinearToSrgbByte(br * sr),
                        FastPixelUtility.LinearToSrgbByte(bg * sg),
                        FastPixelUtility.LinearToSrgbByte(bb * sb),
                        bp.a);
                    outRimMul[i] = new Color32(
                        FastPixelUtility.LinearToSrgbByte(br * (1f - sr)),
                        FastPixelUtility.LinearToSrgbByte(bg * (1f - sg)),
                        FastPixelUtility.LinearToSrgbByte(bb * (1f - sb)),
                        255);

                    if (outShade != null)
                    {
                        Color32 sp = shadePixels[i];
                        outShade[i] = new Color32(
                            FastPixelUtility.LinearToSrgbByte(srgbLut[sp.r] * sr),
                            FastPixelUtility.LinearToSrgbByte(srgbLut[sp.g] * sg),
                            FastPixelUtility.LinearToSrgbByte(srgbLut[sp.b] * sb),
                            sp.a);
                    }
                }
            });

            darkenedBasePng = MaterialTiming.EncodeToPng(outBase, w, h, false);
            if (outShade != null)
                darkenedShadePng = MaterialTiming.EncodeToPng(outShade, w, h, false);
            rimMultiplyPng = MaterialTiming.EncodeToPng(outRimMul, w, h, false);

            float fresnel = Mathf.Max(0.001f, FloatOf(source, "_RimShadeFresnelPower", 1f));
            float border = FloatOf(source, "_RimShadeBorder", 0.5f);
            float blur = FloatOf(source, "_RimShadeBlur", 0.1f);
            var matcapPixels = GenerateRimShadeInvertedMatcapPixels(DefaultLutSize, fresnel, border, blur);
            matcapPng = EncodeLinearPixelsPng(matcapPixels, DefaultLutSize, DefaultLutSize, 1f);
            return true;
        }

        internal static void WriteRimAndBacklight(Material source, GlbBuilder glb, VrmExportOptions options,
            AvatarReport report, JObject mtoon, byte[] albedoPng, bool existingMatcapExported,
            bool rimShadeExported, out bool rimLightHandled, out bool backlightHandled)
        {
            rimLightHandled = false;
            backlightHandled = false;
            if (!source || glb == null || options == null || mtoon == null || !options.forceMToon ||
                !LilToonBaker.IsLilToon(source))
                return;

            bool hasRim = HasExportableRimLight(source, options);
            bool hasBacklight = HasExportableBacklight(source, options);
            if (!hasRim && !hasBacklight) return;

            Color meanAlbedo = albedoPng != null ? MeanLinearAlbedoFromPng(albedoPng) :
                (source.HasProperty("_Color") ? source.GetColor("_Color").linear : Color.white);

            if (hasRim)
            {
                Color raw = ColorOf(source, "_RimColor", Color.clear);
                Color lin = raw.linear * Mathf.Clamp01(raw.a);
                float mainStrength = Mathf.Clamp01(FloatOf(source, "_RimMainStrength", 0f));
                float shadowScale = MatcapWriter.ShadowScale(Mathf.Clamp01(FloatOf(source, "_RimShadowMask", 0f)));
                Color rimColor = new Color(
                    lin.r * Mathf.Lerp(1f, meanAlbedo.r, mainStrength) * shadowScale,
                    lin.g * Mathf.Lerp(1f, meanAlbedo.g, mainStrength) * shadowScale,
                    lin.b * Mathf.Lerp(1f, meanAlbedo.b, mainStrength) * shadowScale, 1f);
                float fresnel = Mathf.Max(0.001f, FloatOf(source, "_RimFresnelPower", 1f));
                float border = FloatOf(source, "_RimBorder", 0.5f);
                float blur = FloatOf(source, "_RimBlur", 0.1f);
                float lightingMix = Mathf.Clamp01(FloatOf(source, "_RimEnableLighting", 1f));
                var rimTex = source.HasProperty("_RimColorTex") ? source.GetTexture("_RimColorTex") as Texture2D : null;

                if (!rimShadeExported && options.vrmVersion == VrmSpecVersion.Vrm1 &&
                    options.exportMatcap && !existingMatcapExported && mtoon["matcapTexture"] == null)
                {
                    var pixels = GenerateRimLutPixels(DefaultLutSize, rimColor, fresnel, border, blur);
                    float peak = MaxChannel(pixels);
                    float factor = Mathf.Max(1f, peak);
                    byte[] png = EncodeLinearPixelsPng(pixels, DefaultLutSize, DefaultLutSize, factor);
                    int texIndex = glb.Texture(png, 33071, 33071, 9729);
                    mtoon["matcapTexture"] = new JObject { ["index"] = texIndex };
                    mtoon["matcapFactor"] = new JArray(factor, factor, factor);
                    mtoon["rimLightingMixFactor"] = lightingMix;
                    if (rimTex && mtoon["rimMultiplyTexture"] == null)
                    {
                        byte[] maskPng = TextureEncoder.Png(rimTex, options.maxTextureSize, false);
                        int maskIndex = glb.Texture(maskPng, Wrap(rimTex.wrapModeU), Wrap(rimTex.wrapModeV), 9729);
                        mtoon["rimMultiplyTexture"] = new JObject { ["index"] = maskIndex };
                    }
                    report?.Add(Severity.Info, "LILTOON_RIM_MATCAP_EXPORTED", source.name,
                        $"lilToon RimLight をカスタム Rim LUT MatCap ({DefaultLutSize}x{DefaultLutSize}) として出力しました。");
                    rimLightHandled = true;
                }
                else if (!rimShadeExported && mtoon["rimMultiplyTexture"] == null)
                {
                    FitParametricRim(fresnel, border, blur, out float fitPower, out float fitLift);
                    mtoon["parametricRimColorFactor"] = new JArray(rimColor.r, rimColor.g, rimColor.b);
                    mtoon["parametricRimFresnelPowerFactor"] = fitPower;
                    mtoon["parametricRimLiftFactor"] = fitLift;
                    mtoon["rimLightingMixFactor"] = lightingMix;
                    if (rimTex)
                    {
                        byte[] maskPng = TextureEncoder.Png(rimTex, options.maxTextureSize, false);
                        int maskIndex = glb.Texture(maskPng, Wrap(rimTex.wrapModeU), Wrap(rimTex.wrapModeV), 9729);
                        mtoon["rimMultiplyTexture"] = new JObject { ["index"] = maskIndex };
                    }
                    report?.Add(Severity.Info, "LILTOON_RIM_PARAMETRIC_EXPORTED", source.name,
                        $"lilToon RimLight を MToon ParametricRim (power={fitPower:F2}, lift={fitLift:F2}) で近似出力しました。");
                    rimLightHandled = true;
                }
                else
                {
                    report?.Add(Severity.Warning, "LILTOON_RIM_MATCAP_CONFLICT", source.name,
                        "既存の MatCap / RimShade マスクと競合するため、lilToon RimLight の出力を省略しました。");
                }
            }

            if (hasBacklight)
            {
                Color raw = ColorOf(source, "_BacklightColor", Color.clear);
                Color lin = raw.linear * Mathf.Clamp01(raw.a) * BacklightCompromiseGain;
                float mainStrength = Mathf.Clamp01(FloatOf(source, "_BacklightMainStrength", 0f));
                Color backColor = new Color(
                    lin.r * Mathf.Lerp(1f, meanAlbedo.r, mainStrength),
                    lin.g * Mathf.Lerp(1f, meanAlbedo.g, mainStrength),
                    lin.b * Mathf.Lerp(1f, meanAlbedo.b, mainStrength), 1f);
                float border = FloatOf(source, "_BacklightBorder", 0.35f);
                float blur = FloatOf(source, "_BacklightBlur", 0.25f);

                if (!rimShadeExported && options.vrmVersion == VrmSpecVersion.Vrm1 &&
                    options.exportMatcap && mtoon["matcapTexture"] == null)
                {
                    var pixels = GenerateRimLutPixels(DefaultLutSize, backColor, 2f, border, blur, 1f);
                    float factor = Mathf.Max(1f, MaxChannel(pixels));
                    byte[] png = EncodeLinearPixelsPng(pixels, DefaultLutSize, DefaultLutSize, factor);
                    int texIndex = glb.Texture(png, 33071, 33071, 9729);
                    mtoon["matcapTexture"] = new JObject { ["index"] = texIndex };
                    mtoon["matcapFactor"] = new JArray(factor, factor, factor);
                    mtoon["rimLightingMixFactor"] = 1f;
                    report?.Add(Severity.Warning, "LILTOON_BACKLIGHT_APPROXIMATED", source.name,
                        "lilToon Backlight を上半球擬似バックライト MatCap で弱く近似しました。光源方向に応じた動的な逆光は MToon 仕様上再現できません。");
                    backlightHandled = true;
                }
                else if (!rimShadeExported && mtoon["rimMultiplyTexture"] == null)
                {
                    var existing = mtoon["parametricRimColorFactor"] as JArray ?? new JArray(0, 0, 0);
                    mtoon["parametricRimColorFactor"] = new JArray(
                        (float)existing[0] + backColor.r,
                        (float)existing[1] + backColor.g,
                        (float)existing[2] + backColor.b);
                    if (mtoon["parametricRimFresnelPowerFactor"] == null)
                        mtoon["parametricRimFresnelPowerFactor"] = 2.5f;
                    mtoon["rimLightingMixFactor"] = 1f;
                    report?.Add(Severity.Warning, "LILTOON_BACKLIGHT_APPROXIMATED", source.name,
                        "lilToon Backlight を ParametricRim で弱く近似しました。光源方向に応じた動的な逆光は MToon 仕様上再現できません。");
                    backlightHandled = true;
                }
            }
        }

        private static Color MeanLinearAlbedoFromPng(byte[] png)
        {
            return MaterialTiming.TryGetPixels(png, out var pixels, out _, out _)
                ? MatcapWriter.MeanLinearAlbedo(pixels)
                : Color.white;
        }

        private static float MaxChannel(Color[] pixels)
        {
            float max = 0f;
            for (int i = 0; i < pixels.Length; i++)
                max = Mathf.Max(max, pixels[i].r, pixels[i].g, pixels[i].b);
            return max;
        }

        internal static byte[] EncodeLinearPixelsPng(Color[] linearPixels, int width, int height, float divisor)
        {
            float inv = divisor > 1e-6f ? 1f / divisor : 1f;
            var outPixels = new Color32[linearPixels.Length];
            if (linearPixels.Length >= 16384)
            {
                System.Threading.Tasks.Parallel.For(0, linearPixels.Length, i =>
                {
                    Color c = linearPixels[i];
                    outPixels[i] = new Color32(
                        FastPixelUtility.LinearToSrgbByte(c.r * inv),
                        FastPixelUtility.LinearToSrgbByte(c.g * inv),
                        FastPixelUtility.LinearToSrgbByte(c.b * inv),
                        255);
                });
            }
            else
            {
                for (int i = 0; i < linearPixels.Length; i++)
                {
                    Color c = linearPixels[i];
                    outPixels[i] = new Color32(
                        FastPixelUtility.LinearToSrgbByte(c.r * inv),
                        FastPixelUtility.LinearToSrgbByte(c.g * inv),
                        FastPixelUtility.LinearToSrgbByte(c.b * inv),
                        255);
                }
            }
            return MaterialTiming.EncodeToPng(outPixels, width, height, false);
        }

        private static bool HasVisibleAdditiveColor(Color color) =>
            color.a > 0.0001f &&
            (Mathf.Abs(color.r) > 0.0001f || Mathf.Abs(color.g) > 0.0001f || Mathf.Abs(color.b) > 0.0001f);

        private static bool HasVisibleRimShade(Color color) =>
            color.a > 0.0001f &&
            (Mathf.Abs(color.r - 1f) > 0.0001f || Mathf.Abs(color.g - 1f) > 0.0001f ||
             Mathf.Abs(color.b - 1f) > 0.0001f);

        private static float FloatOf(Material m, string p, float d) => m.HasProperty(p) ? m.GetFloat(p) : d;
        private static Color ColorOf(Material m, string p, Color d) => m.HasProperty(p) ? m.GetColor(p) : d;
        private static int Wrap(TextureWrapMode w) => w == TextureWrapMode.Clamp ? 33071 :
            w == TextureWrapMode.Mirror ? 33648 : 10497;
    }
}
