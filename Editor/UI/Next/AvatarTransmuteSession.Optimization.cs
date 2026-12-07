using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using SHIKI.AvatarOptimization;

namespace AvatarTransmute
{
    // 軽量化コピーの4ページ（ポリゴン削減・隠れた面・ボーン・メッシュ）が
    // 旧 UI と同じ OptimizationOptions を編集・表示するためのセッション拡張。
    internal sealed partial class AvatarTransmuteSession
    {
        internal event Action OptimizationChanged;
        internal event Action PreviewResultsChanged;
        internal void RaisePreviewResultsChanged() => PreviewResultsChanged?.Invoke();

        internal OptimizationOptions PageOptimization => State.optimization;
        internal NextDecimationPreviewController DecimationPreview { get; private set; }

        internal NextDecimationPreviewController AttachDecimationPreview(NextOptimizationPreview preview)
        {
            // The scene clone may hold meshes owned by the previous controller. Drop it before
            // that controller disposes its staged meshes.
            ClearSceneDecimatePreview();
            DecimationPreview?.Dispose();
            DecimationPreview = new NextDecimationPreviewController(this, preview);
            return DecimationPreview;
        }

        internal void RefreshDecimationPreviewSoon() => DecimationPreview?.RequestRefresh();

        internal void EditPageOptimization(string undoLabel, Action<OptimizationOptions> edit)
        {
            Undo.RecordObject(State, undoLabel);
            edit(State.optimization);
            EditorUtility.SetDirty(State);
            QueueSettingsSave();
            OptimizationChanged?.Invoke();
            RaiseRepaintRequested();
        }

        internal string OptimizationSettingsKey() => JsonUtility.ToJson(State.optimization);

        // 両方のウィンドウが設定変更（Undo 含む）を検出できるよう、
        // 書き出し設定と軽量化設定をまとめた観測キーを返す。
        internal string PreviewSettingsKey() =>
            PreviewExportSettings() + "\n" + OptimizationSettingsKey();

        internal MeshRule PageMeshRule(string rendererId) =>
            State.optimization.meshRules?.Find(rule => rule != null && rule.rendererId == rendererId);

        internal void ClearOptimizationPageState()
        {
            ClearSceneDecimatePreview();
            DecimationPreview?.Dispose();
            DecimationPreview = null;
            LastCoverReport = null;
            LastCoverDeleted = LastCoverProtected = -1;
            LastCoverProtectedFaceCount = -1;
            LastCoverSettingsKey = null;
            LastCoverRemovedByRendererId.Clear();
            LastCoverProtectedByRendererId.Clear();
            LastBonePreview = null;
            LastBonePreviewKey = null;
        }

        // ---- 隠れた面の削除: オンスクリーン解析 ----

        internal AvatarReport LastCoverReport;
        internal int LastCoverDeleted = -1, LastCoverProtected = -1;
        internal int LastCoverProtectedFaceCount = -1;
        internal string LastCoverSettingsKey;
        internal readonly Dictionary<string, HashSet<int>> LastCoverRemovedByRendererId =
            new Dictionary<string, HashSet<int>>(StringComparer.Ordinal);
        internal readonly Dictionary<string, HashSet<int>> LastCoverProtectedByRendererId =
            new Dictionary<string, HashSet<int>>(StringComparer.Ordinal);
        internal string CoverPreviewKey => Avatar
            ? Avatar.GetInstanceID().ToString(System.Globalization.CultureInfo.InvariantCulture) + "|" + JsonUtility.ToJson(State.optimization)
            : null;

        internal void AnalyzeCoveredFaces()
        {
            Run(() =>
            {
                // The preview works on a temporary copy. The source avatar is not modified.
                var report = OccludedFaceRemover.Preview(Avatar, State.optimization, null, out var faceData);
                SetReport(report);
                LastCoverReport = report;
                LastCoverDeleted = faceData.RemovedCount;
                LastCoverProtected = faceData.MorphProtectedCount;
                LastCoverProtectedFaceCount = faceData.ProtectedCount;
                LastCoverRemovedByRendererId.Clear();
                LastCoverProtectedByRendererId.Clear();
                foreach (var pair in faceData.RemovedByRendererId)
                    LastCoverRemovedByRendererId[pair.Key] = new HashSet<int>(pair.Value);
                foreach (var pair in faceData.ProtectedByRendererId)
                    LastCoverProtectedByRendererId[pair.Key] = new HashSet<int>(pair.Value);
                LastCoverSettingsKey = CoverPreviewKey;
            });
        }

        // ---- ボーン統合: プレビュー ----

        internal BoneMergePreview LastBonePreview;
        internal string LastBonePreviewKey;
        // Per-window bone preview display state, kept across page rebuilds.
        internal SHIKI.AvatarOptimization.UI.AvatarPreviewBoneView BonePreviewView =
            SHIKI.AvatarOptimization.UI.AvatarPreviewBoneView.Before;
        internal bool ShowAlwaysKeptBones;

        internal void RefreshBonePreview() => Run(() =>
        {
            LastBonePreview = BoneMergeOptimizer.Preview(Avatar, State.optimization);
            LastBonePreviewKey = JsonUtility.ToJson(State.optimization);
        });

        internal void ClearBonePreview()
        {
            LastBonePreview = null;
            LastBonePreviewKey = null;
        }

        internal void AddSelectedBonePaths()
        {
            if (!Avatar) return;
            EditPageOptimization(NextUi.T("bones"), options =>
            {
                options.selectedBoneMergePaths ??= new List<string>();
                foreach (var transform in Selection.transforms)
                {
                    if (!transform || transform == Avatar.transform || !transform.IsChildOf(Avatar.transform)) continue;
                    string path = AvatarIds.Label(Avatar.transform, transform);
                    if (!options.selectedBoneMergePaths.Contains(path)) options.selectedBoneMergePaths.Add(path);
                }
            });
        }

        // ---- Scene preview: the clone only mirrors the staged production result. ----
        // The preview always uses the SHIKI staged meshes and the hierarchy currently assigned.
        // It never runs NDMF/Modular Avatar or any other external preprocessor, so it behaves the
        // same on standalone avatars and avatars with those components.

        private GameObject sceneDecimatePreviewRoot;
        private GameObject sceneDecimatePreviewCopy;
        private readonly List<Renderer> sceneDecimatePreviewRenderers = new List<Renderer>();
        private readonly Dictionary<string, Mesh> sceneDecimatePreviewOriginalMeshes =
            new Dictionary<string, Mesh>(StringComparer.Ordinal);
        private bool sceneDecimatePreviewSubscribed;
        private string sceneDecimatePreviewSummary;

        internal bool SceneDecimatePreviewActive => sceneDecimatePreviewRoot != null;
        internal string SceneDecimatePreviewSummary => sceneDecimatePreviewSummary;

        internal void SetSceneDecimatePreview(bool enabled)
        {
            if (enabled && sceneDecimatePreviewRoot == null) Run(BuildSceneDecimatePreview);
            else if (!enabled && sceneDecimatePreviewRoot != null) ClearSceneDecimatePreview();
        }

        internal void RefreshSceneDecimateSoon()
        {
            if (sceneDecimatePreviewRoot == null) return;
            DecimationPreview?.RequestRefresh();
        }

        internal void ClearSceneDecimatePreview()
        {
            if (sceneDecimatePreviewSubscribed && DecimationPreview != null)
                DecimationPreview.Changed -= ApplySceneDecimatePreview;
            sceneDecimatePreviewSubscribed = false;
            // Restore the clone to its source meshes before the staged controller can dispose
            // the meshes it owns.
            RestoreSceneDecimatePreviewMeshes();
            sceneDecimatePreviewCopy = null;
            sceneDecimatePreviewRenderers.Clear();
            sceneDecimatePreviewOriginalMeshes.Clear();
            if (sceneDecimatePreviewRoot) UnityEngine.Object.DestroyImmediate(sceneDecimatePreviewRoot);
            sceneDecimatePreviewRoot = null;
            sceneDecimatePreviewSummary = null;
            SceneView.RepaintAll();
        }

        private void BuildSceneDecimatePreview()
        {
            var optimization = State.optimization;
            if (!Avatar || !Avatar.activeInHierarchy || !optimization.reducePolygons ||
                (!optimization.decimatePolygons && !optimization.appearanceAwareReduction))
                throw new InvalidOperationException(Localizer.Get("ui.window.preview_requires_avatar"));
            ClearSceneDecimatePreview();
            var holder = new GameObject("Avatar Transmute - decimate preview");
            holder.SetActive(false);
            holder.hideFlags = HideFlags.HideInHierarchy | HideFlags.DontSaveInEditor | HideFlags.DontSaveInBuild;
            try
            {
                var copy = UnityEngine.Object.Instantiate(Avatar, holder.transform, true);
                copy.name = Avatar.name + " (Decimate Preview)";
                foreach (var id in optimization.excludedObjectIds ?? new List<string>())
                {
                    var excluded = AvatarIds.Resolve(copy.transform, id);
                    if (excluded && excluded != copy.transform) excluded.gameObject.SetActive(false);
                }
                foreach (var behaviour in copy.GetComponentsInChildren<MonoBehaviour>(true))
                    if (behaviour) behaviour.enabled = false;
                var animator = copy.GetComponent<Animator>();
                if (animator) animator.enabled = false;
                foreach (var collider in copy.GetComponentsInChildren<Collider>(true))
                    collider.enabled = false;
                holder.SetActive(true);
                sceneDecimatePreviewRoot = holder;
                sceneDecimatePreviewCopy = copy;
                foreach (var renderer in copy.GetComponentsInChildren<Renderer>(true))
                {
                    sceneDecimatePreviewRenderers.Add(renderer);
                    var mesh = AvatarAnalyzer.MeshOf(renderer);
                    if (!mesh) continue;
                    string id = AvatarIds.Of(copy.transform, renderer.transform);
                    if (!string.IsNullOrEmpty(id)) sceneDecimatePreviewOriginalMeshes[id] = mesh;
                }
                float width = Mathf.Max(0.7f, Avatar.GetComponentsInChildren<Renderer>()
                    .Where(r => r.enabled).Select(r => r.bounds.size.x).DefaultIfEmpty(1f).Max());
                holder.transform.position = Avatar.transform.right * (width + 0.4f);
                if (DecimationPreview != null)
                {
                    DecimationPreview.Changed += ApplySceneDecimatePreview;
                    sceneDecimatePreviewSubscribed = true;
                    if (!ApplySceneDecimatePreviewCore()) SceneView.RepaintAll();
                }
                else
                {
                    sceneDecimatePreviewSummary = Localizer.Get("ui.next.reduce_preview_waiting");
                    SceneView.RepaintAll();
                }
            }
            catch
            {
                ClearSceneDecimatePreview();
                throw;
            }
        }

        private void RestoreSceneDecimatePreviewMeshes()
        {
            if (!sceneDecimatePreviewCopy) return;
            foreach (var renderer in sceneDecimatePreviewRenderers)
            {
                if (!renderer) continue;
                string id = AvatarIds.Of(sceneDecimatePreviewCopy.transform, renderer.transform);
                if (string.IsNullOrEmpty(id)) continue;
                if (!sceneDecimatePreviewOriginalMeshes.TryGetValue(id, out var original)) continue;
                if (AvatarAnalyzer.MeshOf(renderer) == original) continue;
                AvatarAnalyzer.SetMesh(renderer, original);
            }
        }

        private void ApplySceneDecimatePreview() => ApplySceneDecimatePreviewCore();

        private bool ApplySceneDecimatePreviewCore()
        {
            if (!sceneDecimatePreviewCopy) return false;
            var reduced = DecimationPreview?.CurrentMeshes;
            bool changed = false;
            foreach (var renderer in sceneDecimatePreviewRenderers)
            {
                if (!renderer || !renderer.enabled || !renderer.gameObject.activeInHierarchy) continue;
                string id = AvatarIds.Of(sceneDecimatePreviewCopy.transform, renderer.transform);
                if (string.IsNullOrEmpty(id)) continue;
                Mesh mesh = null;
                if (reduced != null && reduced.TryGetValue(id, out var candidate) && candidate)
                    mesh = candidate;
                else if (sceneDecimatePreviewOriginalMeshes.TryGetValue(id, out var original))
                    mesh = original;
                if (!mesh) continue;
                if (AvatarAnalyzer.MeshOf(renderer) == mesh) continue;
                AvatarAnalyzer.SetMesh(renderer, mesh);
                changed = true;
            }
            sceneDecimatePreviewSummary = DecimationPreview != null
                ? DecimationPreview.StatusText
                : Localizer.Get("ui.next.reduce_preview_waiting");
            if (changed) SceneView.RepaintAll();
            return changed;
        }


    }
}
