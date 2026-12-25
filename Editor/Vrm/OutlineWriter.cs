using System;
using AvatarTransmute.ThirdParty.Newtonsoft.Json.Linq;
using UnityEngine;

namespace AvatarTransmute
{
    internal static class OutlineWriter
    {
        internal static float WidthFactor(float centimeters) => Mathf.Max(0, centimeters) * .01f;
        internal static Color32 MaskChannels(Color32 source) => new Color32(source.r, source.r, source.r, 255);

        internal static bool HasOutline(Material m)
        {
            if (!m || !m.shader || !LilToonBaker.IsLilToon(m)) return false;
            string name = LilShaderIdentity.NameOf(m);
            return name.IndexOf("outline", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   (m.FindPass("FORWARD_OUTLINE") >= 0 && m.HasProperty("_UseOutline") && m.GetFloat("_UseOutline") > .5f);
        }

        internal static void Write(Material m, GlbBuilder glb, VrmExportOptions options, AvatarReport report, JObject toon, float avatarScale)
        {
            if (!HasOutline(m)) return;
            float width = WidthFactor(GetFloat(m, "_OutlineWidth", 0));
            // Skinned normals keep the length of the root scale, so lilToon scales the outline with the avatar.
            width *= avatarScale;
            float fix = GetFloat(m, "_OutlineFixWidth", 0);
            bool screen = fix > .5f;
            toon["outlineWidthMode"] = screen ? "screenCoordinates" : "worldCoordinates";
            toon["outlineWidthFactor"] = width;
            float lighting = Mathf.Clamp01(GetFloat(m, "_OutlineEnableLighting", 1));
            toon["outlineLightingMixFactor"] = lighting;
            Color color = m.HasProperty("_OutlineColor") ? m.GetColor("_OutlineColor").linear : Color.black;
            Color32[] maskPixels = null;
            int maskW = 0, maskH = 0;
            TextureWrapMode maskWrapU = TextureWrapMode.Repeat, maskWrapV = TextureWrapMode.Repeat;
            var mask = m.HasProperty("_OutlineWidthMask") ? m.GetTexture("_OutlineWidthMask") : null;
            if (mask)
            {
                var rawMask = TextureEncoder.ReadPixels(mask, options.maxTextureSize, false, out maskW, out maskH);
                maskWrapU = mask.wrapModeU;
                maskWrapV = mask.wrapModeV;
                maskPixels = new Color32[rawMask.Length];
                for (int i = 0; i < rawMask.Length; i++) maskPixels[i] = MaskChannels(rawMask[i]);
                int id = glb.Texture(MaterialTiming.EncodeToPng(maskPixels, maskW, maskH, false), 10497, 10497, 9729);
                var info = new JObject { ["index"] = id };
                if (m.HasProperty("_MainTex"))
                {
                    var scale = m.GetTextureScale("_MainTex");
                    var offset = m.GetTextureOffset("_MainTex");
                    if (scale != Vector2.one || offset != Vector2.zero)
                        info["extensions"] = new JObject { ["KHR_texture_transform"] = new JObject {
                            ["offset"] = new JArray(offset.x, 1 - scale.y - offset.y),
                            ["scale"] = new JArray(scale.x, scale.y) } };
                }
                toon["outlineWidthMultiplyTexture"] = info;
            }
            var tex = m.HasProperty("_OutlineTex") ? m.GetTexture("_OutlineTex") : null;
            if (tex)
            {
                var colorPixels = TextureEncoder.ReadPixels(tex, options.maxTextureSize, false, out int colorW, out int colorH);
                bool sameMaskSize = maskPixels != null && maskW == colorW && maskH == colorH;
                double sumR = 0, sumG = 0, sumB = 0, sumA = 0, totalW = 0;
                object sumLock = new object();
                float invW = 1f / colorW, invH = 1f / colorH;
                System.Threading.Tasks.Parallel.For(0, colorH,
                    () => (r: 0.0, g: 0.0, b: 0.0, a: 0.0, w: 0.0),
                    (y, _, acc) =>
                    {
                        float v = (y + 0.5f) * invH;
                        int rowOffset = y * colorW;
                        for (int x = 0; x < colorW; x++)
                        {
                            int idx = rowOffset + x;
                            float weight;
                            if (maskPixels == null) weight = 1f;
                            else if (sameMaskSize) weight = maskPixels[idx].r / 255f;
                            else weight = FastPixelUtility.SampleBilinear(maskPixels, maskW, maskH, maskWrapU, maskWrapV, (x + 0.5f) * invW, v).r;
                            Color32 cp = colorPixels[idx];
                            acc.r += FastPixelUtility.SrgbByteToLinear[cp.r] * weight;
                            acc.g += FastPixelUtility.SrgbByteToLinear[cp.g] * weight;
                            acc.b += FastPixelUtility.SrgbByteToLinear[cp.b] * weight;
                            acc.a += (cp.a / 255f) * weight;
                            acc.w += weight;
                        }
                        return acc;
                    },
                    acc => { lock (sumLock) { sumR += acc.r; sumG += acc.g; sumB += acc.b; sumA += acc.a; totalW += acc.w; } });
                if (totalW > 0)
                    color *= new Color((float)(sumR / totalW), (float)(sumG / totalW), (float)(sumB / totalW), (float)(sumA / totalW));
                report.Add(Severity.Warning, "LILTOON_OUTLINE_COLOR_APPROXIMATION", m.name, "輪郭テクスチャは幅マスクで重み付けした平均色に近似しました。UV変換やアニメーションは再現しません。");
            }
            toon["outlineColorFactor"] = new JArray(Mathf.Clamp01(color.r), Mathf.Clamp01(color.g), Mathf.Clamp01(color.b));
            report.Add(Severity.Info, "LILTOON_OUTLINE_EXPORTED", m.name, $"mode={(screen ? "screenCoordinates" : "worldCoordinates")}, width={width}, color=({color.r}, {color.g}, {color.b}), lighting={lighting}, fixWidth={fix}。幅マスクのRをMToonのGに変換しました。");
            report.Add(Severity.Warning, "LILTOON_OUTLINE_APPROXIMATION", m.name, "画面幅は基準距離1mの世界幅に相当するcm×0.01を係数とする目安です。投影や距離によって差が出ます。中間のFixWidth、頂点色による幅・方向、ベクトルテクスチャ、LitColor、ZBiasは再現しません。");
        }

        private static float GetFloat(Material m, string name, float fallback) => m.HasProperty(name) ? m.GetFloat(name) : fallback;
    }
}
