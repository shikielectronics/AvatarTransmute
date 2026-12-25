using System;
using System.Collections.Generic;
using System.Linq;
using AvatarTransmute.ThirdParty.Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Rendering;

namespace AvatarTransmute
{
    internal sealed class SharedMaterialRendererMergePreview
    {
        internal string materialName = "";
        internal readonly List<string> renderers = new List<string>();
    }

    /// <summary>
    /// 同じ出力Materialを使う複数Rendererを、元Assetを変更せず1 mesh / 1 primitiveへまとめる。
    /// 座標系・skin・保持BlendShape・頂点属性が一致する場合だけ統合し、それ以外は従来経路へ戻す。
    /// </summary>
    internal static class SharedMaterialRendererMerger
    {
        private const float MatrixTolerance = 0.0001f;
        private const float WeightEpsilon = 0.0000001f;

        private sealed class Candidate
        {
            internal Renderer renderer;
            internal Mesh mesh;
            internal Material material;
            internal int materialId;
            internal bool ignoreVertexColor;
            internal bool hasUv, hasTangents, hasColors, skinned;
            internal SkinBindingRepairResult skin;
        }

        internal static HashSet<Renderer> Write(
            GlbBuilder glb, GameObject root, IEnumerable<Renderer> renderers,
            Dictionary<Transform, int> nodes, MaterialWriter materials,
            VrmExportOptions options, AvatarReport report)
        {
            var consumed = new HashSet<Renderer>();
            if (!options.mergeSharedMaterialRenderers) return consumed;

            var candidates = new List<Candidate>();
            foreach (var renderer in renderers)
            {
                if (!TryCandidate(root, renderer, materials, options, out var candidate)) continue;
                candidates.Add(candidate);
            }
            foreach (var group in Groups(candidates, root))
            {
                if (options.vrmVersion == VrmSpecVersion.Vrm1 && group[0].skinned)
                    foreach (var candidate in group)
                        SkinBindingRepair.OrderByOutputNode(candidate.skin, nodes);
                WriteGroup(glb, root, group, nodes, materials.OutlineFaces, report);
                foreach (var candidate in group) consumed.Add(candidate.renderer);
            }
            return consumed;
        }

        internal static List<SharedMaterialRendererMergePreview> Preview(
            GameObject root, IEnumerable<Renderer> renderers, VrmExportOptions options)
        {
            var result = new List<SharedMaterialRendererMergePreview>();
            if (!root || options == null || !options.mergeSharedMaterialRenderers) return result;
            var candidates = new List<Candidate>();
            foreach (var renderer in renderers)
                if (TryCandidate(root, renderer, null, options, out var candidate)) candidates.Add(candidate);
            foreach (var group in Groups(candidates, root))
            {
                var item = new SharedMaterialRendererMergePreview {
                    materialName = group[0].material ? group[0].material.name : "(Materialなし)"
                };
                item.renderers.AddRange(group.Select(c => AvatarIds.Label(root.transform, c.renderer.transform)));
                result.Add(item);
            }
            return result;
        }

        private static List<List<Candidate>> Groups(List<Candidate> candidates, GameObject root)
        {
            var result = new List<List<Candidate>>();
            // 同じ出力Material・属性構成を持つ候補から、座標系とskinが一致する組を貪欲に抽出する。
            // 実出力ではMaterialWriterのmaterialIdを使うため、別Material assetでも最終MToonが完全一致すれば統合できる。
            foreach (var bucket in candidates.GroupBy(c => new {
                c.materialId, c.ignoreVertexColor, c.skinned, c.hasUv, c.hasTangents, c.hasColors
            }))
            {
                var remaining = bucket.OrderBy(c => AvatarIds.Label(root.transform, c.renderer.transform)).ToList();
                while (remaining.Count > 0)
                {
                    var anchor = remaining[0];
                    remaining.RemoveAt(0);
                    var group = new List<Candidate> { anchor };
                    for (int i = remaining.Count - 1; i >= 0; i--)
                    {
                        if (!Compatible(anchor, remaining[i])) continue;
                        group.Add(remaining[i]);
                        remaining.RemoveAt(i);
                    }
                    if (group.Count >= 2)
                        result.Add(group.OrderBy(c => AvatarIds.Label(root.transform, c.renderer.transform)).ToList());
                }
            }
            return result;
        }

        private static bool TryCandidate(GameObject root, Renderer renderer, MaterialWriter materials,
            VrmExportOptions options, out Candidate candidate)
        {
            candidate = null;
            if (!renderer || !renderer.enabled || !renderer.gameObject.activeInHierarchy) return false;
            if (!(renderer is MeshRenderer) && !(renderer is SkinnedMeshRenderer)) return false;
            var mesh = AvatarAnalyzer.MeshOf(renderer);
            if (!mesh || !mesh.isReadable || mesh.vertexCount == 0 || mesh.subMeshCount == 0) return false;
            if (mesh.vertices.Length != mesh.vertexCount || mesh.normals.Length != mesh.vertexCount) return false;
            if (BlendShapeUsage.Baked(root, renderer, options).Count > 0 ||
                BlendShapeUsage.Retained(root, renderer, options).Count > 0) return false;

            var sourceMaterials = renderer.sharedMaterials;
            Material representative = null;
            bool hasFaces = false;
            for (int sub = 0; sub < mesh.subMeshCount; sub++)
            {
                if (mesh.GetTopology(sub) != MeshTopology.Triangles) return false;
                if (mesh.GetIndexCount(sub) == 0) continue;
                hasFaces = true;
                var material = sub < sourceMaterials.Length ? sourceMaterials[sub] : null;
                if (!material) return false;
                if (!representative) representative = material;
                else if (representative != material) return false;
            }
            if (!hasFaces || !representative) return false;
            // Previewでは同一Material assetだけを保守的に数える。実出力ではMaterialWriterにより
            // 内容が完全一致する別Material assetも同じidとなり、追加で統合される場合がある。
            int materialId = materials != null ? materials.Add(representative) : representative.GetInstanceID();
            bool ignoreVertexColor = LilToonBaker.IsLilToon(representative);

            bool skinned = renderer is SkinnedMeshRenderer;
            // Clothing rebind is performed by WriteMesh; do not merge before per-skin correction.
            if (skinned && options.autoRetargetDetachedClothing &&
                SkinBindingRepair.IsDetachedClothing(root, (SkinnedMeshRenderer)renderer)) return false;
            SkinBindingRepairResult skin = null;
            if (skinned)
            {
                skin = SkinBindingRepair.Prepare(root, (SkinnedMeshRenderer)renderer, mesh);
                if (!skin.valid || skin.weights.Length != mesh.vertexCount ||
                    skin.bones.Length == 0 || skin.bones.Length != skin.bindposes.Length ||
                    !ValidWeights(skin.weights, skin.bones.Length)) return false;
            }

            candidate = new Candidate {
                renderer = renderer,
                mesh = mesh,
                material = representative,
                materialId = materialId,
                ignoreVertexColor = ignoreVertexColor,
                skinned = skinned,
                skin = skin,
                hasUv = mesh.uv.Length == mesh.vertexCount,
                hasTangents = options.exportTangents && mesh.tangents.Length == mesh.vertexCount,
                hasColors = mesh.colors.Length == mesh.vertexCount
            };
            return true;
        }

        private static bool Compatible(Candidate a, Candidate b)
        {
            if (!MatrixApproximately(a.renderer.localToWorldMatrix, b.renderer.localToWorldMatrix)) return false;
            if (!a.skinned) return a.renderer.transform.parent == b.renderer.transform.parent;
            if (a.skin.bones.Length != b.skin.bones.Length || a.skin.bindposes.Length != b.skin.bindposes.Length) return false;
            for (int i = 0; i < a.skin.bones.Length; i++)
                if (a.skin.bones[i] != b.skin.bones[i] || !MatrixApproximately(a.skin.bindposes[i], b.skin.bindposes[i]))
                    return false;
            return true;
        }

        private static void WriteGroup(GlbBuilder glb, GameObject root, List<Candidate> group,
            Dictionary<Transform, int> nodes, OutlineFaceSplitter outlineFaces, AvatarReport report)
        {
            var anchor = group[0];
            var positions = new List<Vector3>();
            var normals = new List<Vector3>();
            var uv = new List<Vector2>();
            var tangents = new List<Vector4>();
            var colors = new List<Color>();
            var indices = new List<int>();
            var deletedOutline = new List<bool>();
            var joints = new List<int>();
            var weights = new List<float>();

            foreach (var item in group)
            {
                int vertexOffset = positions.Count;
                positions.AddRange(item.mesh.vertices);
                normals.AddRange(item.mesh.normals.Select(n => n.normalized));
                if (anchor.hasUv) uv.AddRange(item.mesh.uv);
                if (anchor.hasTangents) tangents.AddRange(item.mesh.tangents);
                if (anchor.hasColors) colors.AddRange(item.mesh.colors);
                if (anchor.skinned) AppendWeights(item.skin.weights, joints, weights);
                for (int sub = 0; sub < item.mesh.subMeshCount; sub++)
                {
                    var triangles = item.mesh.GetTriangles(sub);
                    foreach (int index in triangles) indices.Add(checked(index + vertexOffset));
                    deletedOutline.AddRange(outlineFaces.DeletedFaces(anchor.materialId, item.material, item.mesh, triangles));
                }
            }
            for (int i = 0; i < indices.Count; i += 3)
            {
                int tmp = indices[i + 1]; indices[i + 1] = indices[i + 2]; indices[i + 2] = tmp;
            }

            var attributes = new JObject {
                ["POSITION"] = glb.Floats(Vectors(positions), 3, "VEC3", true),
                ["NORMAL"] = glb.Floats(Vectors(normals), 3, "VEC3")
            };
            if (anchor.hasUv)
                attributes["TEXCOORD_0"] = glb.Floats(uv.SelectMany(v => new[] { v.x, 1 - v.y }).ToArray(), 2, "VEC2");
            if (anchor.hasTangents)
                attributes["TANGENT"] = glb.Floats(tangents.SelectMany(t => {
                    var v = VrmExporter.ExportTangent(t);
                    return new[] { v.x, v.y, v.z, v.w };
                }).ToArray(), 4, "VEC4");
            if (anchor.hasColors)
                attributes["COLOR_0"] = glb.Floats(colors.SelectMany(c => new[] { c.r, c.g, c.b, c.a }).ToArray(), 4, "VEC4");
            if (anchor.skinned)
            {
                attributes["JOINTS_0"] = glb.Indices(joints.ToArray(), true);
                attributes["WEIGHTS_0"] = glb.Floats(weights.ToArray(), 4, "VEC4");
                WriteSkin(glb, anchor, nodes);
            }

            var primitive = new JObject {
                ["attributes"] = MeshAttributePolicy.ForMaterial(attributes, anchor.ignoreVertexColor),
                ["indices"] = outlineFaces.Indices(indices.ToArray(), deletedOutline.ToArray()),
                ["material"] = anchor.materialId,
                ["mode"] = 4
            };
            outlineFaces.Register(primitive, indices.ToArray(), deletedOutline.ToArray());
            var mesh = new JObject {
                ["name"] = "Merged_" + SafeName(anchor.material ? anchor.material.name : "Material"),
                ["primitives"] = new JArray(primitive)
            };
            ((JObject)glb.Nodes[nodes[anchor.renderer.transform]])["mesh"] = glb.Meshes.Count;
            glb.Meshes.Add(mesh);

            int sourcePrimitives = group.Sum(x => Enumerable.Range(0, x.mesh.subMeshCount)
                .Count(sub => x.mesh.GetIndexCount(sub) > 0));
            report.Add(Severity.Info, "SHARED_MATERIAL_RENDERERS_MERGED",
                AvatarIds.Label(root.transform, anchor.renderer.transform),
                $"同じ出力Materialと変形条件を持つRenderer {group.Count}件を1 Mesh / 1 Primitiveへ統合しました。" +
                $" 元subMesh {sourcePrimitives} / 頂点 {positions.Count:N0} / 面 {indices.Count / 3:N0}。対象: " +
                string.Join(" / ", group.Select(x => AvatarIds.Label(root.transform, x.renderer.transform))));
        }

        private static void WriteSkin(GlbBuilder glb, Candidate anchor, Dictionary<Transform, int> nodes)
        {
            var reflection = Matrix4x4.Scale(new Vector3(-1, 1, 1));
            var bind = new List<float>();
            foreach (var matrix in anchor.skin.bindposes)
            {
                var value = reflection * matrix * reflection;
                for (int c = 0; c < 4; c++)
                    for (int r = 0; r < 4; r++) bind.Add(value[r, c]);
            }
            int skinIndex = glb.Skins.Count;
            glb.Skins.Add(new JObject {
                ["inverseBindMatrices"] = glb.Floats(bind.ToArray(), 16, "MAT4"),
                ["joints"] = new JArray(anchor.skin.bones.Select(b => nodes[b]))
            });
            ((JObject)glb.Nodes[nodes[anchor.renderer.transform]])["skin"] = skinIndex;
        }

        private static void AppendWeights(BoneWeight[] source, List<int> joints, List<float> weights)
        {
            foreach (var w in source)
            {
                var values = new[] { w.weight0, w.weight1, w.weight2, w.weight3 };
                var indices = new[] { w.boneIndex0, w.boneIndex1, w.boneIndex2, w.boneIndex3 };
                float total = values.Sum();
                for (int i = 0; i < 4; i++)
                {
                    joints.Add(values[i] > WeightEpsilon ? indices[i] : 0);
                    weights.Add(values[i] / total);
                }
            }
        }

        private static bool ValidWeights(BoneWeight[] weights, int boneCount)
        {
            foreach (var w in weights)
            {
                var values = new[] { w.weight0, w.weight1, w.weight2, w.weight3 };
                var indices = new[] { w.boneIndex0, w.boneIndex1, w.boneIndex2, w.boneIndex3 };
                float total = values.Sum();
                if (!(total > WeightEpsilon) || float.IsNaN(total) || float.IsInfinity(total)) return false;
                for (int i = 0; i < 4; i++)
                    if ((float.IsNaN(values[i]) || float.IsInfinity(values[i])) ||
                        (values[i] > WeightEpsilon && (indices[i] < 0 || indices[i] >= boneCount))) return false;
            }
            return true;
        }

        private static bool MatrixApproximately(Matrix4x4 a, Matrix4x4 b)
        {
            for (int r = 0; r < 4; r++)
                for (int c = 0; c < 4; c++)
                    if (Mathf.Abs(a[r, c] - b[r, c]) > MatrixTolerance) return false;
            return true;
        }

        private static float[] Vectors(IEnumerable<Vector3> values) =>
            values.SelectMany(v => new[] { -v.x, v.y, v.z }).ToArray();

        private static string SafeName(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return "Material";
            return new string(value.Select(c => char.IsLetterOrDigit(c) || c == '_' || c == '-' ? c : '_').ToArray());
        }
    }
}
