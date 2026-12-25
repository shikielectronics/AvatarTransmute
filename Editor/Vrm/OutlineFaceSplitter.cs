using System.Collections.Generic;
using System.Linq;
using AvatarTransmute.ThirdParty.Newtonsoft.Json.Linq;
using UnityEngine;

namespace AvatarTransmute
{
    // lilToon can delete the outline where its width is 0. MToon draws those faces anyway and they can
    // cover the eyes, so they move to a copy of the material that has no outline.
    internal sealed class OutlineFaceSplitter
    {
        // Limits the temporary buffers of a readback, which take 12 bytes per pixel.
        internal const int MaxMaskSize = 4096;
        private const long MaxCachedMaskBytes = 32L * 1024 * 1024;

        internal sealed class WidthMask
        {
            internal byte[] values;
            internal int width, height;

            // lilToon always reads the mask with lil_sampler_linear_repeat, whatever the texture settings are.
            internal float Sample(Vector2 uv)
            {
                float x = Mathf.Repeat(uv.x, 1) * width - .5f, y = Mathf.Repeat(uv.y, 1) * height - .5f;
                int left = Mathf.FloorToInt(x), bottom = Mathf.FloorToInt(y);
                float At(int column, int row) =>
                    values[(row + height) % height * width + (column + width) % width] / 255f;
                return Mathf.Lerp(Mathf.Lerp(At(left, bottom), At(left + 1, bottom), x - left),
                    Mathf.Lerp(At(left, bottom + 1), At(left + 1, bottom + 1), x - left), y - bottom);
            }
        }

        private sealed class Pending
        {
            internal JObject primitive;
            internal int[] triangles;
            internal bool[] deleted;
        }

        private readonly GlbBuilder glb;
        private readonly VrmExportOptions options;
        private readonly AvatarReport report;
        private readonly List<Pending> pending = new List<Pending>();
        private readonly Dictionary<int, int> copies = new Dictionary<int, int>();
        private readonly Dictionary<Texture, WidthMask> masks = new Dictionary<Texture, WidthMask>();
        private long cachedMaskBytes;

        internal OutlineFaceSplitter(GlbBuilder glb, VrmExportOptions options, AvatarReport report)
        {
            this.glb = glb;
            this.options = options;
            this.report = report;
        }

        internal IEnumerable<KeyValuePair<int, int>> Copies => copies;

        // One entry per face, following lilToon: a face disappears when any of its vertices has no width.
        internal bool[] DeletedFaces(int materialId, Material material, Mesh mesh, int[] triangles)
        {
            var result = new bool[triangles.Length / 3];
            if (!Outlined((JObject)glb.Materials[materialId]) || !OutlineWriter.HasOutline(material) ||
                FloatOf(material, "_OutlineDeleteMesh") <= .5f) return result;
            float width = FloatOf(material, "_OutlineWidth") * .01f;
            var texture = material.HasProperty("_OutlineWidthMask") ? material.GetTexture("_OutlineWidthMask") : null;
            var mask = texture ? MaskOf(texture) : null;
            var uv = mesh.uv;
            var scale = material.HasProperty("_MainTex") ? material.GetTextureScale("_MainTex") : Vector2.one;
            var offset = material.HasProperty("_MainTex") ? material.GetTextureOffset("_MainTex") : Vector2.zero;
            int colorMode = Mathf.RoundToInt(FloatOf(material, "_OutlineVertexR2Width"));
            var colors = colorMode == 1 || colorMode == 2 ? mesh.colors : new Color[0];
            var state = new Dictionary<int, bool>();
            bool Deleted(int vertex)
            {
                if (state.TryGetValue(vertex, out bool known)) return known;
                float value = width;
                if (mask != null)
                    value *= mask.Sample(Vector2.Scale(uv.Length > 0 ? uv[vertex] : Vector2.zero, scale) + offset);
                if (colors.Length > 0) value *= colorMode == 1 ? colors[vertex].r : colors[vertex].a;
                return state[vertex] = Mathf.Abs(value) < .000001f;
            }
            for (int face = 0; face < result.Length; face++)
                result[face] = Deleted(triangles[face * 3]) || Deleted(triangles[face * 3 + 1]) || Deleted(triangles[face * 3 + 2]);
            return result;
        }

        internal WidthMask MaskOf(Texture texture)
        {
            if (masks.TryGetValue(texture, out var mask)) return mask;
            // The size limit of the output is not used: downscaling would blur the border of the deleted part.
            var pixels = TextureEncoder.ReadPixels(texture, Mathf.Min(MaxMaskSize, Mathf.Max(texture.width, texture.height)),
                false, out int width, out int height);
            mask = new WidthMask { values = new byte[pixels.Length], width = width, height = height };
            for (int i = 0; i < pixels.Length; i++) mask.values[i] = pixels[i].r;
            if (cachedMaskBytes + pixels.Length > MaxCachedMaskBytes)
            {
                masks.Clear();
                cachedMaskBytes = 0;
            }
            cachedMaskBytes += pixels.Length;
            return masks[texture] = mask;
        }

        // Returns null when the faces have to wait for Finish.
        internal JToken Indices(int[] triangles, bool[] deleted) =>
            deleted.Contains(true) ? JValue.CreateNull() : (JToken)glb.Indices(triangles);

        internal void Register(JObject primitive, int[] triangles, bool[] deleted)
        {
            if (deleted.Contains(true))
                pending.Add(new Pending { primitive = primitive, triangles = triangles, deleted = deleted });
        }

        internal void Finish()
        {
            foreach (var group in pending.GroupBy(x => (int)x.primitive["material"]).ToArray())
                Finish(group.Key, group.ToArray());
            pending.Clear();
            masks.Clear();
            cachedMaskBytes = 0;
        }

        private void Finish(int id, Pending[] group)
        {
            var material = (JObject)glb.Materials[id];
            var toon = material["extensions"]?["VRMC_materials_mtoon"] as JObject;
            bool outlined = Outlined(material);
            var own = new HashSet<JObject>(group.Select(x => x.primitive));
            var primitives = glb.Meshes.SelectMany(mesh => (JArray)mesh["primitives"]).Cast<JObject>().ToArray();
            bool keepsOutline = group.Any(x => x.deleted.Contains(false)) ||
                primitives.Any(x => (int)x["material"] == id && !own.Contains(x));
            string reason = null;
            if (outlined && keepsOutline)
            {
                int added = group.Count(x => x.deleted.Contains(false));
                if ((string)material["alphaMode"] == "BLEND")
                    reason = "半透明の素材を分けると重なりの描画順が変わる";
                else if (options.targetPlatform == TargetPlatform.Cluster && options.vrmVersion == VrmSpecVersion.Vrm1 &&
                         (Crosses(glb.Materials.Count, 1, ClusterPreset.MaxMaterialsVrm1) ||
                          Crosses(primitives.Length, added, ClusterPreset.MaxSubMeshesVrm1)))
                    reason = "素材を分けると cluster の素材数か subMesh 数の上限を超える";
            }
            if (!outlined || !keepsOutline || reason != null)
            {
                if (outlined) RemoveOutline(toon);
                foreach (var item in group) item.primitive["indices"] = glb.Indices(item.triangles);
                if (reason != null)
                    report.Add(Severity.Warning, "LILTOON_OUTLINE_DELETE_MESH_OMITTED", (string)material["name"],
                        "幅が 0 の部分の輪郭線を消す設定（DeleteMesh）があります。" + reason +
                        "ため、目などが線の色で隠れないように、この素材の輪郭線を出力しませんでした。");
                return;
            }

            var copy = (JObject)material.DeepClone();
            RemoveOutline((JObject)copy["extensions"]["VRMC_materials_mtoon"]);
            int copyId = glb.Materials.Count;
            copy["name"] = (string)material["name"] + "_NoOutline";
            glb.Materials.Add(copy);
            copies[id] = copyId;
            foreach (var item in group)
            {
                var kept = Select(item, false);
                var removed = Select(item, true);
                if (kept.Length == 0)
                {
                    item.primitive["indices"] = glb.Indices(removed);
                    item.primitive["material"] = copyId;
                    continue;
                }
                var second = (JObject)item.primitive.DeepClone();
                item.primitive["indices"] = glb.Indices(kept);
                second["indices"] = glb.Indices(removed);
                second["material"] = copyId;
                item.primitive.AddAfterSelf(second);
            }
            report.Add(Severity.Info, "LILTOON_OUTLINE_DELETE_MESH_SPLIT", (string)material["name"],
                $"幅が 0 の部分の輪郭線を消す設定（DeleteMesh）に合わせ、{group.Sum(x => x.deleted.Count(value => value)):N0} 面を輪郭線の無い素材へ分けました（素材 +1）。");
        }

        private static bool Outlined(JObject material) =>
            ((string)material["extensions"]?["VRMC_materials_mtoon"]?["outlineWidthMode"] ?? "none") != "none";

        private static bool Crosses(int count, int added, int max) => count <= max && count + added > max;

        private static int[] Select(Pending item, bool deleted) =>
            item.triangles.Where((_, index) => item.deleted[index / 3] == deleted).ToArray();

        private static void RemoveOutline(JObject toon)
        {
            foreach (string key in new[] { "outlineWidthFactor", "outlineLightingMixFactor", "outlineColorFactor", "outlineWidthMultiplyTexture" })
                toon.Remove(key);
            toon["outlineWidthMode"] = "none";
        }

        private static float FloatOf(Material material, string name) => material.HasProperty(name) ? material.GetFloat(name) : 0;
    }
}
