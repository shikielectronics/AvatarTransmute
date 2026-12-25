using System;
using System.Linq;
using UnityEngine;
using AvatarTransmute.ThirdParty.Newtonsoft.Json.Linq;
namespace AvatarTransmute
{
    internal static class ExpressionMaterialSupport
    {
        internal static Material Resolve(GameObject root, ExpressionMaterialBinding b)
        {
            var t = root ? AvatarIds.Resolve(root.transform, b.rendererId) : null;
            var r = t ? t.GetComponent<Renderer>() : null;
            return r && b.materialSlot >= 0 && b.materialSlot < r.sharedMaterials.Length ? r.sharedMaterials[b.materialSlot] : null;
        }
        internal static bool IsAnimated(GameObject root, VrmExportOptions o, Material m) =>
            root && o != null && (o.expressionMaterials ?? new System.Collections.Generic.List<ExpressionMaterialBinding>())
                .Any(b => b != null && Resolve(root, b) == m);
        internal static bool IsBaseColorAnimated(GameObject root, VrmExportOptions o, Material m) =>
            root && o != null && (o.expressionMaterials ?? new System.Collections.Generic.List<ExpressionMaterialBinding>())
                .Any(b => b != null && b.colorType != "shadeColor" && Resolve(root, b) == m);
        internal static byte[] BakeBase(Material m, bool animated, int size, AvatarReport report, bool reset, string alpha, float cutoff, bool includeMatcapFallback = true)
        {
            if (!animated) return LilToonBaker.Png(m, size, report, reset, alpha, cutoff, includeMatcapFallback);
            var copy = new Material(m);
            try
            {
                copy.SetColor("_Color", Color.white);
                report.Add(Severity.Warning, "EXPRESSION_MATERIAL_BAKE", m.name,
                    "表情の基本色・透明度を画像へ固定せず、VRM材質バインドとして保持します。多層色への影響は近似です。共有材質を使う全メッシュへ適用されます。");
                return LilToonBaker.Png(copy, size, report, false, alpha, cutoff, includeMatcapFallback);
            }
            finally { UnityEngine.Object.DestroyImmediate(copy); }
        }
        internal static byte[] BakeShade(Material m, bool animated, byte[] main, int size)
        {
            if (!animated) return LilToonBaker.ShadePng(m, main, size);
            var copy = new Material(m);
            try { copy.SetColor("_Color", Color.white); return LilToonBaker.ShadePng(copy, main, size); }
            finally { UnityEngine.Object.DestroyImmediate(copy); }
        }
        internal static JArray Build(GameObject root, VrmExportOptions o, string preset, MaterialWriter writer)
        {
            var result = new JArray();
            if (o == null) return result;
            var bindings = o.expressionMaterials ?? new System.Collections.Generic.List<ExpressionMaterialBinding>();
            foreach (var group in bindings.Where(b => b != null && b.preset == preset)
                .GroupBy(b => new { material = Resolve(root,b), type = b.colorType == "shadeColor" ? "shadeColor" : "color" }))
            {
                var b = group.First(); var m = group.Key.material;
                if (!m) continue;
                var ids = writer.OutputIds(m).ToArray();
                float brightness = (o.materialRules ?? new System.Collections.Generic.List<MaterialConversionRule>())
                    .FirstOrDefault(r => r != null && r.material == m)?.baseBrightness ?? 1;
                var c = b.color.linear; c.r *= brightness; c.g *= brightness; c.b *= brightness;
                foreach (int id in ids) result.Add(new JObject { ["material"] = id, ["type"] = group.Key.type,
                    ["targetValue"] = group.Key.type == "shadeColor" ? new JArray(c.r,c.g,c.b,1f) : new JArray(c.r,c.g,c.b,c.a) });
                if (o.forceMToon && group.Key.type == "color" &&
                    !bindings.Any(other => other != null && other.preset == preset && other.colorType == "shadeColor" && Resolve(root,other) == m))
                    foreach (int id in ids) result.Add(new JObject { ["material"] = id, ["type"] = "shadeColor", ["targetValue"] = new JArray(c.r,c.g,c.b,1f) });
            }
            return result;
        }
    }
}
