using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using SHIKI.AvatarOptimization;

namespace AvatarTransmute
{
    /// <summary>Disposable side-by-side inspection of the source and the exact VRM bytes on disk.</summary>
    internal sealed class VrmVerificationWindow : EditorWindow
    {
        private GameObject source, imported, sourcePreview, outputPreview;
        private string filePath, importFolder, preset = "happy";
        private AvatarReport report;
        private VrmExportOptions expressions;
        private Vector2 scroll;
        private int pose;
        private bool showMarkers = true;
        private readonly List<Vector3> markers = new List<Vector3>();
        private readonly List<Dictionary<HumanBodyBones, Transform>> humanoid = new List<Dictionary<HumanBodyBones, Transform>>();
        private readonly List<Dictionary<Transform, Quaternion>> rest = new List<Dictionary<Transform, Quaternion>>();
        private static readonly HumanBodyBones[] limbs = { HumanBodyBones.LeftUpperArm, HumanBodyBones.RightUpperArm,
            HumanBodyBones.LeftUpperLeg, HumanBodyBones.RightUpperLeg, HumanBodyBones.LeftLowerLeg, HumanBodyBones.RightLowerLeg };
        private const string VerificationRoot = "Assets/AvatarTransmuteVerification";

        internal static void Open(GameObject source, VrmExportOptions settings, ExportResult result)
        {
            var w = GetWindow<VrmVerificationWindow>(Localizer.Get("ui.panels.text078"));
            w.Release();
            w.source = source; w.report = result.report; w.filePath = result.filePath;
            // Reconstruct bindings from the imported result, never from source renderer IDs.
            w.expressions = new VrmExportOptions { preserveImportedVrmData = true, vrmVersion = settings.vrmVersion };
            w.minSize = new Vector2(450, 420);
            w.Load(); w.Show();
        }

        private void Load()
        {
            if (!File.Exists(filePath)) return;
            const string parent = VerificationRoot;
            if (!AssetDatabase.IsValidFolder(parent)) AssetDatabase.CreateFolder("Assets", "AvatarTransmuteVerification");
            importFolder = parent + "/Preview_" + Guid.NewGuid().ToString("N");
            if (string.IsNullOrEmpty(AssetDatabase.CreateFolder(parent, Path.GetFileName(importFolder))))
                throw new IOException(Localizer.Get("ui.panels.text079"));
            try
            {
                var asset = importFolder + "/Preview.vrm";
                File.Copy(filePath, Path.GetFullPath(asset));
                AssetDatabase.ImportAsset(asset, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
                imported = AssetDatabase.LoadAssetAtPath<GameObject>(asset);
                if (!imported || !ImportedVrmAdapter.IsImported(imported)) return;
                var diagnostics = new AvatarReport();
                ImportedVrmAdapter.Prepare(imported, expressions, diagnostics);
            }
            catch (Exception e)
            {
                report?.Add(Severity.Warning, "ROUNDTRIP_PREVIEW_IMPORT", "", e.Message);
                imported = null;
            }
            SceneView.duringSceneGui += DrawScene;
        }

        private void OnGUI()
        {
            EditorGUILayout.LabelField(Localizer.Get("ui.panels.text080"), EditorStyles.boldLabel);
            EditorGUILayout.SelectableLabel(filePath ?? "", GUILayout.Height(32));
            if (!imported) EditorGUILayout.HelpBox(Localizer.Get("ui.panels.text081"), MessageType.Warning);
            if (imported && source)
            {
                EditorGUILayout.BeginHorizontal();
                if (GUILayout.Button(Localizer.Get("ui.panels.text082"))) BuildScene();
                if (GUILayout.Button(Localizer.Get("ui.panels.text083"))) ClearScene();
                EditorGUILayout.EndHorizontal();
                int next = GUILayout.Toolbar(pose, new[] { Localizer.Get("ui.panels.text084"), Localizer.Get("ui.panels.text085"), Localizer.Get("ui.panels.text086"), Localizer.Get("ui.panels.text087") });
                if (next != pose) { pose = next; ApplyPose(); }
                showMarkers = EditorGUILayout.ToggleLeft(Localizer.Get("ui.panels.text088"), showMarkers);
                if (sourcePreview && outputPreview)
                {
                    if (GUILayout.Button(Localizer.Get("ui.panels.text089"))) FindPenetrations();
                    EditorGUILayout.LabelField(Localizer.Format("ui.panels.format006", markers.Count), EditorStyles.wordWrappedMiniLabel);
                }
                EditorGUILayout.Space();
                EditorGUILayout.LabelField(Localizer.Get("ui.panels.text090"), EditorStyles.boldLabel);
                var names = (expressions.expressions ?? new List<ExpressionBinding>()).Select(x => x.preset)
                    .Concat(VrmExporter.Presets).Distinct().ToArray();
                int selected = Array.IndexOf(names, preset);
                int changed = EditorGUILayout.Popup(Localizer.Get("ui.panels.text091"), Mathf.Max(0, selected), names.Select(JapaneseExportSettings.Expression).ToArray());
                if (changed >= 0 && changed < names.Length) preset = names[changed];
                if (GUILayout.Button(Localizer.Get("ui.panels.text092"))) ExpressionFacePreview.Open(imported, expressions, preset);
                if (GUILayout.Button(Localizer.Get("ui.panels.text093"))) ExpressionFacePreview.OpenContactSheet(imported, expressions);
                EditorGUILayout.HelpBox(Localizer.Get("ui.panels.text094"), MessageType.Info);
            }
            EditorGUILayout.Space();
            EditorGUILayout.LabelField(Localizer.Get("ui.panels.text095"), EditorStyles.boldLabel);
            scroll = EditorGUILayout.BeginScrollView(scroll);
            foreach (var f in report?.findings.Where(x => x.code.StartsWith("ROUNDTRIP_") ||
                x.code.StartsWith("MATERIAL_IMPORTED_") || x.code == "MATERIAL_LILTOON_CONVERTED" || x.code == "MATERIAL_OTHER_CONVERTED") ?? Enumerable.Empty<Finding>())
                EditorGUILayout.HelpBox(f.code + " / " + f.path + "\n" + f.message,
                    f.severity == Severity.Error ? MessageType.Error : f.severity == Severity.Warning ? MessageType.Warning : MessageType.Info);
            EditorGUILayout.EndScrollView();
        }

        private void BuildScene()
        {
            ClearScene();
            sourcePreview = CopyWithoutScripts(source, Vector3.left * .7f);
            outputPreview = CopyWithoutScripts(imported, Vector3.right * .7f);
            ApplyPose();
            Selection.activeGameObject = outputPreview;
            SceneView.lastActiveSceneView?.Frame(new Bounds((sourcePreview.transform.position + outputPreview.transform.position) * .5f + Vector3.up,
                new Vector3(3, 2.5f, 2.5f)), false);
        }

        private GameObject CopyWithoutScripts(GameObject original, Vector3 offset)
        {
            var holder = new GameObject("AvatarTransmute Preview Inactive") { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                holder.SetActive(false);
                var clone = Instantiate(original, holder.transform, false);
                clone.name = original.name + Localizer.Get("ui.panels.text096");
                clone.hideFlags = HideFlags.DontSave;
                var animator = clone.GetComponent<Animator>();
                var bones = new Dictionary<HumanBodyBones, Transform>();
                if (animator && animator.avatar && animator.avatar.isHuman)
                    foreach (var bone in limbs)
                    {
                        try { bones[bone] = animator.GetBoneTransform(bone); } catch { }
                    }
                foreach (var script in clone.GetComponentsInChildren<Behaviour>(true)) DestroyImmediate(script);
                var rotations = clone.GetComponentsInChildren<Transform>(true).ToDictionary(t => t, t => t.localRotation);
                clone.transform.SetParent(null, true);
                clone.transform.position = offset;
                clone.SetActive(true);
                humanoid.Add(bones);
                rest.Add(rotations);
                return clone;
            }
            finally
            {
                if (holder) DestroyImmediate(holder);
            }
        }

        private void ApplyPose()
        {
            for (int i = 0; i < rest.Count; i++)
            {
                foreach (var kv in rest[i]) if (kv.Key) kv.Key.localRotation = kv.Value;
                void Rotate(HumanBodyBones key, float angle)
                {
                    if (humanoid[i].TryGetValue(key, out var t) && t) t.localRotation *= Quaternion.Euler(0, 0, angle);
                }
                if (pose == 1) { Rotate(HumanBodyBones.LeftUpperArm, -45); Rotate(HumanBodyBones.RightUpperArm, 45); }
                if (pose == 2) { Rotate(HumanBodyBones.LeftUpperLeg, 35); Rotate(HumanBodyBones.LeftLowerLeg, -55); }
                if (pose == 3) { Rotate(HumanBodyBones.LeftUpperLeg, 25); Rotate(HumanBodyBones.RightUpperLeg, -20);
                    Rotate(HumanBodyBones.LeftUpperArm, -18); Rotate(HumanBodyBones.RightUpperArm, -18); }
            }
            markers.Clear(); SceneView.RepaintAll();
        }

        private static Vector3[] BakedWorld(SkinnedMeshRenderer renderer)
        {
            var baked = new Mesh();
            try
            {
                renderer.BakeMesh(baked);
                return baked.vertices.Select(renderer.transform.TransformPoint).ToArray();
            }
            finally { DestroyImmediate(baked); }
        }

        private void FindPenetrations()
        {
            markers.Clear();
            if (!outputPreview) return;
            var skins = outputPreview.GetComponentsInChildren<SkinnedMeshRenderer>(true)
                .Where(s => s.enabled && s.gameObject.activeInHierarchy && s.sharedMesh && s.sharedMesh.isReadable).ToArray();
            var bodies = skins.Where(s => s.name.IndexOf("body", StringComparison.OrdinalIgnoreCase) >= 0 || s.name.Contains("素体")).ToArray();
            var clothes = skins.Except(bodies).Where(s => new[] { "cloth", "dress", "skirt", "sleeve", "shirt", "衣装", "服", "袖", "スカート" }
                .Any(n => s.name.IndexOf(n, StringComparison.OrdinalIgnoreCase) >= 0)).ToArray();
            foreach (var body in bodies.Take(2))
            {
                var bodyVertices = BakedWorld(body);
                var triangles = body.sharedMesh.triangles;
                if (bodyVertices.Length != body.sharedMesh.vertexCount || triangles.Length == 0) continue;
                var index = new SurfaceIndex(bodyVertices, triangles);
                foreach (var cloth in clothes)
                {
                    var points = BakedWorld(cloth);
                    for (int k = 0; k < points.Length && markers.Count < 64; k += Math.Max(1, points.Length / 500))
                    {
                        if (!index.Nearest(points[k], out var hit)) continue;
                        var normal = Vector3.Cross(bodyVertices[hit.b] - bodyVertices[hit.a], bodyVertices[hit.c] - bodyVertices[hit.a]).normalized;
                        if (Vector3.Dot(points[k] - hit.point, normal) < -.003f && Vector3.Distance(points[k], hit.point) < .03f)
                            markers.Add(points[k]);
                    }
                }
            }
            SceneView.RepaintAll();
        }

        private void DrawScene(SceneView view)
        {
            if (!showMarkers || !outputPreview) return;
            Handles.color = Color.red;
            foreach (var point in markers) Handles.SphereHandleCap(0, point, Quaternion.identity, .018f, EventType.Repaint);
        }
        private void ClearScene()
        {
            if (sourcePreview) DestroyImmediate(sourcePreview);
            if (outputPreview) DestroyImmediate(outputPreview);
            sourcePreview = outputPreview = null; humanoid.Clear(); rest.Clear(); markers.Clear();
            SceneView.RepaintAll();
        }
        private void Release()
        {
            SceneView.duringSceneGui -= DrawScene;
            ClearScene(); imported = null;
            if (!string.IsNullOrEmpty(importFolder)) AssetDatabase.DeleteAsset(importFolder);
            importFolder = null;
            PruneEmptyVerificationRoot();
        }

        // The verification root is shared with the round-trip inspector; only remove it once it is
        // genuinely empty so a leftover folder is not orphaned after the last preview closes.
        private static void PruneEmptyVerificationRoot()
        {
            if (!AssetDatabase.IsValidFolder(VerificationRoot)) return;
            string disk = VerificationRoot;
            if (Directory.Exists(disk) && Directory.GetFileSystemEntries(disk)
                    .Any(entry => !entry.EndsWith(".meta", StringComparison.OrdinalIgnoreCase))) return;
            if (AssetDatabase.FindAssets(string.Empty, new[] { VerificationRoot }).Length > 0) return;
            AssetDatabase.DeleteAsset(VerificationRoot);
        }
        private void OnDisable() => Release();
    }
}
