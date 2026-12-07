using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace AvatarTransmute
{
    internal static class AvatarAnalyzer
    {
        public static AvatarReport Analyze(GameObject root) => Analyze(root, includeSkinBindings: false);

        public static AvatarReport Analyze(GameObject root, bool includeSkinBindings)
        {
            if (!root)
                throw new ArgumentNullException(nameof(root));
            var r = new AvatarReport { avatarName = root.name };
            var mats = new HashSet<Material>();
            var textures = new HashSet<Texture>();
            var bones = new HashSet<Transform>();
            foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
            {
                if (!renderer.enabled || !renderer.gameObject.activeInHierarchy)
                    continue;
                var mesh = MeshOf(renderer);
                if (!mesh)
                    continue;
                r.renderers++;
                r.vertices += mesh.vertexCount;
                for (int s = 0; s < mesh.subMeshCount; s++)
                    if (mesh.GetTopology(s) == MeshTopology.Triangles)
                        r.triangles += (long)mesh.GetIndexCount(s) / 3;
                var path = AvatarIds.Label(root.transform, renderer.transform);
                if (!mesh.isReadable)
                    r.Add(Severity.Warning, "MESH_NOT_READABLE", path,
                          "Read/Writeが無効です。メッシュ編集・VRM出力には有効化が必要です。");
                r.materialSlots += renderer.sharedMaterials.Length;
                foreach (var mat in renderer.sharedMaterials)
                {
                    if (!mat)
                    {
                        r.Add(Severity.Warning, "NULL_MATERIAL", path,
                              "未設定のマテリアルがあります。");
                        continue;
                    }
                    mats.Add(mat);
                    foreach (var property in mat.GetTexturePropertyNames())
                    {
                        var tex = mat.GetTexture(property);
                        if (tex)
                            textures.Add(tex);
                    }
                }
                if (renderer is SkinnedMeshRenderer skinned)
                    foreach (var bone in skinned.bones)
                        if (bone)
                            bones.Add(bone);
            }
            r.materials = mats.Count;
            r.bones = bones.Count;
            // GPU実使用量ではなく RGBA32 + mip の比較用概算。
            foreach (var tex in textures)
                r.textureBytesEstimate +=
                    (long)tex.width * tex.height * 4 * (tex.mipmapCount > 1 ? 4 : 3) / 3;
            foreach (var t in root.GetComponentsInChildren<Transform>(true))
                foreach (var c in t.GetComponents<Component>())
                {
                    if (!c)
                    {
                        r.Add(Severity.Error, "MISSING_SCRIPT", AvatarIds.Label(root.transform, t),
                              "Missing Scriptを修復してください。");
                        continue;
                    }
                    var name = c.GetType().FullName ?? "";
                    if (name.EndsWith(".VRCPhysBone") && IsEnabled(c))
                        r.physBones++;
                    if (name.EndsWith(".VRCPhysBoneCollider") && IsEnabled(c))
                        r.colliders++;
                    if (name == "Meshia.MeshSimplification.Ndmf.MeshiaMeshSimplifier" ||
                        name == "Meshia.MeshSimplification.Ndmf.MeshiaCascadingAvatarMeshSimplifier")
                        r.Add(Severity.Warning, "MESHIA_BUILD_PROCESSOR",
                              AvatarIds.Label(root.transform, t),
                              "Meshia Mesh Simplificationの未処理設定があります。解析・軽量化・VRM出力ではNDMF確定後のMeshを使用します。");
                    else if (name.StartsWith("Anatawa12.AvatarOptimizer.", StringComparison.Ordinal))
                        r.Add(Severity.Warning, "AAO_BUILD_PROCESSOR",
                              AvatarIds.Label(root.transform, t),
                              "AAO: Avatar Optimizerの未処理設定があります。NDMFで確定した結果を解析・軽量化・VRM出力に使用します。");
                    else if (name.Contains("nadena.dev.modular_avatar") ||
                             name.Contains("ModularAvatar"))
                        r.Add(Severity.Warning, "BUILD_PROCESSOR",
                              AvatarIds.Label(root.transform, t),
                              "Modular Avatarの未処理設定があります。解析では一時NDMFコピーを使用し、軽量化・VRM出力では先にNDMFコピーを作成してください。");
                }
            if (includeSkinBindings)
                SkinBindingDiagnostics.Capture(root, r);
            return r;
        }
        public static bool IsEnabled(Component c)
        {
            return c.gameObject.activeInHierarchy && (!(c is Behaviour b) || b.enabled);
        }
        public static Mesh MeshOf(Renderer r)
        {
            if (!r) return null;
            if (r is SkinnedMeshRenderer s)
                return s ? s.sharedMesh : null;
            if (r is MeshRenderer)
            {
                // GetComponent returns a fake-null UnityEngine.Object in the editor for a
                // missing engine component, which ?. does not treat as null and whose
                // member access throws MissingComponentException. TryGetComponent reports
                // the same absence without producing that object.
                return r.TryGetComponent<MeshFilter>(out var filter) && filter
                    ? filter.sharedMesh : null;
            }
            return null;
        }
        public static void SetMesh(Renderer r, Mesh mesh)
        {
            if (r is SkinnedMeshRenderer s)
            {
                var previous = s.sharedMesh;
                var weightsByName = new Dictionary<string, float>();
                if (previous)
                    for (int i = 0; i < previous.blendShapeCount; i++)
                        weightsByName[previous.GetBlendShapeName(i)] = s.GetBlendShapeWeight(i);
                s.sharedMesh = mesh;
                if (mesh)
                {
                    for (int i = 0; i < mesh.blendShapeCount; i++)
                        s.SetBlendShapeWeight(i, 0f);
                    for (int i = 0; i < mesh.blendShapeCount; i++)
                        if (weightsByName.TryGetValue(mesh.GetBlendShapeName(i), out var weight))
                            s.SetBlendShapeWeight(i, weight);
                }
            }
            else
                r.GetComponent<MeshFilter>().sharedMesh = mesh;
        }
    }
}
