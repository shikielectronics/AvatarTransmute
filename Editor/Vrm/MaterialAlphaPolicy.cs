using System;
using UnityEngine;

namespace AvatarTransmute
{
    internal static class MaterialAlphaPolicy
    {
        internal const float DefaultCutoff = 0.5f;

        internal static bool BinaryAlphaSuitable(Color32[] pixels, out int covered, out int semi)
        {
            covered = semi = 0;
            if (pixels != null) foreach (var p in pixels)
            {
                if (p.a <= 5) continue;
                covered++;
                if (p.a < 250) semi++;
            }
            return covered > 0 && semi <= covered * 0.05f;
        }

        internal static bool HairMaskSuitable(string sourceMode, Color32[] pixels, out int covered, out int semi)
        {
            bool binary = BinaryAlphaSuitable(pixels, out covered, out semi);
            return sourceMode != "OPAQUE" && binary;
        }

        internal static float NormalizeCutoff(float value)
        {
            return float.IsNaN(value) || float.IsInfinity(value) || value < 0f || value > 1f
                ? DefaultCutoff
                : value;
        }
        // lilToonのTransparentはRenderType=TransparentCutoutの場合がある。
        // Queueはユーザーが変更できるため、描画モードの判定には用いない。
        internal static string Resolve(string shaderName, string renderType, int multiMode)
        {
            string name = (shaderName ?? "").ToLowerInvariant();
            if (name.Contains("liltoon"))
            {
                if (name.Contains("multi"))
                {
                    if (multiMode == 1 || multiMode == 5) return "MASK";
                    if (multiMode >= 2 && multiMode <= 6) return "BLEND";
                    return "OPAQUE";
                }
                // lilToonTransparentシェーダーでもCutout用途では RenderType=TransparentCutout になる。
                // Shader名だけで先にBLEND判定すると、靴などのCutout材質まで半透明化してしまうため
                // RenderTypeを優先する。Multiは専用モード値が最も確実なので上で処理済み。
                if (renderType == "TransparentCutout" || name.Contains("cutout")) return "MASK";
                if (renderType == "Transparent" || name.Contains("transparent")) return "BLEND";
            }
            return renderType == "TransparentCutout" ? "MASK" :
                renderType == "Transparent" ? "BLEND" : "OPAQUE";
        }

        // lilToon Transparent can report RenderType=TransparentCutout even when its
        // actual soft transparency is intended. With cutoff 0, a glTF MASK material
        // passes *every* texel, including alpha=0, making cheek decals solid quads.
        // Do not alter explicit Cutout materials or hair deliberately converted to MASK.
        internal static bool MaskHidesEverything(UnityEngine.Color32[] pixels, float cutoff, out byte maxAlpha)
        {
            maxAlpha = 0;
            if (pixels == null || pixels.Length == 0) return false;
            byte threshold = (byte)UnityEngine.Mathf.Clamp(UnityEngine.Mathf.CeilToInt(NormalizeCutoff(cutoff) * 255f), 0, 255);
            foreach (var p in pixels)
            {
                if (p.a > maxAlpha) maxAlpha = p.a;
                if (p.a >= threshold) return false;
            }
            return maxAlpha > 0;
        }
        internal static bool NeedsSoftTransparency(string shaderName, float cutoff) =>
            !float.IsNaN(cutoff) && cutoff >= 0 && cutoff <= 0.01f &&
            (shaderName ?? "").IndexOf("liltoontransparent", StringComparison.OrdinalIgnoreCase) >= 0;
    }
}
