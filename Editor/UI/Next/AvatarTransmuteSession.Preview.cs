using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AvatarTransmute
{
    internal sealed partial class AvatarTransmuteSession
    {
        internal AvatarReport LastValidation { get; private set; }
        internal string OutputPath { get; private set; }
        internal string SelectedAvatarId => State.avatarGlobalObjectId;
        internal string EligibilityKey => !Avatar ? "ui.window.select_root"
            : !Avatar.activeInHierarchy ? "ui.window.inactive"
            : !Avatar.scene.IsValid() ? "ui.window.prefab" : null;

        internal const int OutputTargetGeneralVrm1 = 0, OutputTargetGeneralVrm0 = 1;
        internal const int OutputTargetClusterVrm1 = 2, OutputTargetClusterVrm0 = 3;

        internal bool IsCluster => ExportOptions.targetPlatform == TargetPlatform.Cluster;
        internal int OutputTarget => IsCluster
            ? (OutputVersion == VrmSpecVersion.Vrm0 ? OutputTargetClusterVrm0 : OutputTargetClusterVrm1)
            : (OutputVersion == VrmSpecVersion.Vrm0 ? OutputTargetGeneralVrm0 : OutputTargetGeneralVrm1);
        internal VrmSpecVersion OutputVersion => ExportOptions.vrmVersion;
        internal int OutputLimit => ExportOptions.maxOutputMegabytes;

        private void ApplyPreviewOutputLimit()
        {
            if (IsCluster) ExportOptions.maxOutputMegabytes = 100;
        }

        internal void SetOutputTarget(int index)
        {
            switch (index)
            {
                case OutputTargetClusterVrm1: ApplyClusterTarget(VrmSpecVersion.Vrm1); return;
                case OutputTargetClusterVrm0: ApplyClusterTarget(VrmSpecVersion.Vrm0); return;
                default: ApplyGeneralTarget(index == OutputTargetGeneralVrm0 ? VrmSpecVersion.Vrm0 : VrmSpecVersion.Vrm1); return;
            }
        }

        internal void SetOutputVersion(VrmSpecVersion version)
        {
            if (IsCluster) ApplyClusterTarget(version);
            else ApplyGeneralTarget(version);
        }

        internal void SetCluster(bool enabled)
        {
            if (enabled) ApplyClusterTarget(OutputVersion);
            else ApplyGeneralTarget(OutputVersion);
        }

        private void ApplyClusterTarget(VrmSpecVersion version)
        {
            AvatarTransmuteApi.ApplyClusterPreset(Optimization, ExportOptions, version,
                ClusterPreset.CountUniqueTextures(Avatar));
            InvalidatePreviewValidation();
            QueueSettingsSave();
        }

        private void ApplyGeneralTarget(VrmSpecVersion version)
        {
            Optimization.targetPlatform = ExportOptions.targetPlatform = TargetPlatform.General;
            ExportOptions.vrmVersion = version;
            InvalidatePreviewValidation();
            QueueSettingsSave();
        }

        internal void SetOutputLimit(int value)
        {
            ExportOptions.maxOutputMegabytes = IsCluster ? 100
                : Mathf.Clamp(value, 1, VrmExportOptions.MaxOutputMegabytesGeneral);
            InvalidatePreviewValidation();
            QueueSettingsSave();
        }

        internal void InvalidatePreviewValidation()
        {
            if (ReferenceEquals(Report, LastValidation)) Report = null;
            LastValidation = null;
        }

        internal void FlushPreviewSettings()
        {
            if (settingsSaveQueued) PersistSettings();
        }

        internal void RestorePreviewAvatar()
        {
            if (Avatar) return;
            var previous = Avatar;
            RestoreAvatar();
            ClearPreviewResultIfAvatarChanged(previous);
        }

        private GameObject cachedSnapshotAvatar;
        private NextAvatarSnapshot cachedGeometrySnapshot;
        private GameObject analyzedSnapshotAvatar;
        private GameObject requestedExpressionAvatar;
        private string requestedExpressionKey;
        private NextIncrementalPreviewRunner<NextAvatarSnapshot> snapshotWork;
        private NextIncrementalPreviewRunner<bool> expressionWork;
        internal int GeometryInspectionCount { get; private set; }

        internal event Action PreviewSnapshotUpdated;
        internal bool PreviewWorkPending => snapshotWork?.IsRunning == true || expressionWork?.IsRunning == true;

        private void ClearPreviewResultIfAvatarChanged(GameObject previous)
        {
            if (ReferenceEquals(Avatar, previous)) return;
            CancelPreviewAnalysis();
            expressionWork?.Cancel();
            requestedExpressionAvatar = null;
            requestedExpressionKey = null;
            cachedSnapshotAvatar = null;
            cachedGeometrySnapshot = null;
            InvalidateExpressions();
            Report = null;
            LastValidation = null;
            OutputPath = null;
        }

        internal void FlushPreviewWork()
        {
            snapshotWork?.DriveToCompletion();
            expressionWork?.DriveToCompletion();
        }

        internal void DisposePreviewWork()
        {
            CancelPreviewAnalysis();
            expressionWork?.Dispose();
            expressionWork = null;
            requestedExpressionAvatar = null;
            requestedExpressionKey = null;
            PreviewSnapshotUpdated = null;
        }

        private void CancelPreviewAnalysis()
        {
            snapshotWork?.Cancel();
            analyzedSnapshotAvatar = null;
        }

        internal string PreviewExportSettings() => JsonUtility.ToJson(ExportOptions);

        internal void ChoosePreviewDestination()
        {
            if (EligibilityKey != null) return;
            var path = ChooseNewVrmPath();
            if (!string.IsNullOrEmpty(path)) OutputPath = path;
        }

        private string ChoosePreviewExportPath()
        {
            if (!string.IsNullOrEmpty(OutputPath))
            {
                if (!File.Exists(OutputPath) && !File.Exists(OutputPath + ".report.json")) return OutputPath;
                if (!ConfirmAnotherOutputName(OutputPath)) return null;
            }
            var path = ChooseNewVrmPath();
            if (!string.IsNullOrEmpty(path)) OutputPath = path;
            return path;
        }

        internal void SavePreviewReport()
        {
            if (Report == null) return;
            string path = EditorUtility.SaveFilePanel(Localizer.Get("ui.window.save_report_title"), "", "AvatarTransmuteReport", "json");
            if (!string.IsNullOrEmpty(path))
                Run(() => File.WriteAllText(path, SupportDiagnostics.Build(Avatar, ExportOptions, Optimization, Report, false)
                    .ToString(AvatarTransmute.ThirdParty.Newtonsoft.Json.Formatting.Indented)));
        }

        internal void OpenPreviewSupport() => SupportRequestWindow.Open(Avatar, ExportOptions, Optimization, Report);

        internal NextAvatarSnapshot InspectPreviewAvatar(bool forceGeometryRefresh = false)
        {
            var snapshot = new NextAvatarSnapshot();
            if (!Avatar || !Avatar.scene.IsValid())
            {
                CancelPreviewAnalysis();
                cachedSnapshotAvatar = null;
                cachedGeometrySnapshot = null;
                return snapshot;
            }

            if (forceGeometryRefresh || !ReferenceEquals(cachedSnapshotAvatar, Avatar) || cachedGeometrySnapshot == null)
                RequestGeometryAnalysis(Avatar, forceGeometryRefresh);

            if (cachedGeometrySnapshot != null && ReferenceEquals(cachedSnapshotAvatar, Avatar))
                CopyGeometry(cachedGeometrySnapshot, snapshot);

            snapshot.ForceMToon = ExportOptions.forceMToon;
            snapshot.AutoNdmf = !snapshot.HasModularAvatar || ExportOptions.autoBakeModularAvatar;
            snapshot.ConvertSprings = ExportOptions.convertPhysBones;
            snapshot.NeedsAuthor = string.IsNullOrWhiteSpace(ExportOptions.author);
            snapshot.NeedsTitle = string.IsNullOrWhiteSpace(ExportOptions.title);
            ApplyExpressionSummary(snapshot);
            RequestExpressionSummary(Avatar);
            return snapshot;
        }

        private void RequestGeometryAnalysis(GameObject avatar, bool force)
        {
            if (!avatar) return;
            if (snapshotWork == null)
                snapshotWork = new NextIncrementalPreviewRunner<NextAvatarSnapshot>(0.02, 0.004);
            if (!force && ReferenceEquals(analyzedSnapshotAvatar, avatar) && snapshotWork.IsRunning) return;

            analyzedSnapshotAvatar = avatar;
            GeometryInspectionCount++;
            snapshotWork.Request(() => new PreviewGeometryJob(avatar),
                result =>
                {
                    if (result == null || !ReferenceEquals(Avatar, avatar)) return;
                    cachedSnapshotAvatar = avatar;
                    cachedGeometrySnapshot = result;
                    ApplyCachedExpressionSummary();
                    PreviewSnapshotUpdated?.Invoke();
                },
                _ =>
                {
                    if (ReferenceEquals(analyzedSnapshotAvatar, avatar)) analyzedSnapshotAvatar = null;
                });
        }

        private void RequestExpressionSummary(GameObject avatar)
        {
            if (!avatar) return;
            string key = BuildExpressionCacheKey(ExportOptions);
            if (expressionWork == null)
                expressionWork = new NextIncrementalPreviewRunner<bool>(0.18, 0.0035);

            if (expressions != null && ReferenceEquals(expressionAvatar, avatar) &&
                string.Equals(expressionKey, key, StringComparison.Ordinal)) return;
            if (expressionWork.IsRunning && ReferenceEquals(requestedExpressionAvatar, avatar) &&
                string.Equals(requestedExpressionKey, key, StringComparison.Ordinal)) return;

            requestedExpressionAvatar = avatar;
            requestedExpressionKey = key;
            expressionWork.Request(() => new PreviewExpressionSummaryJob(this, avatar, key),
                _ =>
                {
                    if (!ReferenceEquals(Avatar, avatar)) return;
                    ApplyCachedExpressionSummary();
                    PreviewSnapshotUpdated?.Invoke();
                });
        }

        private void ApplyCachedExpressionSummary()
        {
            if (cachedGeometrySnapshot == null || !ReferenceEquals(cachedSnapshotAvatar, Avatar)) return;
            ApplyExpressionSummary(cachedGeometrySnapshot);
        }

        private void ApplyExpressionSummary(NextAvatarSnapshot snapshot)
        {
            snapshot.ExpressionsMeasured = expressions != null &&
                ReferenceEquals(expressionAvatar, Avatar) &&
                string.Equals(expressionKey, BuildExpressionCacheKey(ExportOptions), StringComparison.Ordinal);
            if (!snapshot.ExpressionsMeasured) return;

            var presets = expressions.Presets
                .Where(p => p.Applicable && VrmExporter.Presets.Contains(p.Name))
                .ToArray();
            snapshot.TotalPresets = presets.Length;
            snapshot.AssignedPresets = presets.Count(p => p.Assigned);
        }

        private static void CopyGeometry(NextAvatarSnapshot source, NextAvatarSnapshot target)
        {
            target.Humanoid = source.Humanoid;
            target.HumanoidBones = source.HumanoidBones;
            target.RearFacingFoot = source.RearFacingFoot;
            target.FeetMeasured = source.FeetMeasured;
            target.Renderers = source.Renderers;
            target.SubMeshes = source.SubMeshes;
            target.Triangles = source.Triangles;
            target.Materials = source.Materials;
            target.HasLilToon = source.HasLilToon;
            target.PendingNdmf = source.PendingNdmf;
            target.HasModularAvatar = source.HasModularAvatar;
        }

        private sealed class PreviewGeometryJob : NextIncrementalPreviewJob<NextAvatarSnapshot>
        {
            private readonly GameObject avatar;
            private readonly NextAvatarSnapshot snapshot = new NextAvatarSnapshot();
            private readonly System.Collections.Generic.HashSet<Material> materials =
                new System.Collections.Generic.HashSet<Material>();
            private Renderer[] renderers;
            private int rendererIndex;
            private int phase;
            private bool hasLilToon;
            private bool complete;

            internal PreviewGeometryJob(GameObject avatar)
            {
                this.avatar = avatar;
            }

            internal override bool IsComplete => complete;

            internal override float Progress
            {
                get
                {
                    if (complete) return 1f;
                    if (phase < 2 || renderers == null || renderers.Length == 0) return 0.1f;
                    return 0.1f + 0.8f * Mathf.Clamp01(rendererIndex / (float)renderers.Length);
                }
            }

            internal override void Step(NextPreviewWorkBudget budget)
            {
                if (complete) return;
                if (!avatar)
                {
                    complete = true;
                    return;
                }

                switch (phase)
                {
                    case 0:
                        MeasureAnimator();
                        phase = 1;
                        break;
                    case 1:
                        renderers = avatar.GetComponentsInChildren<Renderer>();
                        phase = 2;
                        break;
                    case 2:
                        ScanRenderers(budget);
                        if (renderers == null || rendererIndex >= renderers.Length)
                        {
                            snapshot.Materials = materials.Count;
                            snapshot.HasLilToon = hasLilToon;
                            phase = 3;
                        }
                        break;
                    default:
                        snapshot.PendingNdmf = AvatarTransmuteApi.HasPendingNdmfBuild(avatar);
                        snapshot.HasModularAvatar = snapshot.PendingNdmf &&
                            AvatarTransmuteApi.HasModularAvatar(avatar);
                        complete = true;
                        break;
                }
            }

            private void MeasureAnimator()
            {
                var animator = avatar.GetComponent<Animator>();
                snapshot.Humanoid = animator && animator.avatar && animator.avatar.isValid && animator.avatar.isHuman;
                if (!snapshot.Humanoid) return;
                for (int i = 0; i < (int)HumanBodyBones.LastBone; i++)
                    if (animator.GetBoneTransform((HumanBodyBones)i)) snapshot.HumanoidBones++;
                snapshot.RearFacingFoot = FacesBack(animator, HumanBodyBones.LeftFoot, HumanBodyBones.LeftToes)
                    || FacesBack(animator, HumanBodyBones.RightFoot, HumanBodyBones.RightToes);
                snapshot.FeetMeasured = HasFootDirection(animator, HumanBodyBones.LeftFoot, HumanBodyBones.LeftToes)
                    && HasFootDirection(animator, HumanBodyBones.RightFoot, HumanBodyBones.RightToes);
            }

            private void ScanRenderers(NextPreviewWorkBudget budget)
            {
                if (renderers == null) return;
                while (rendererIndex < renderers.Length && budget.HasTime)
                {
                    var renderer = renderers[rendererIndex++];
                    if (!renderer || !renderer.enabled) continue;
                    var mesh = AvatarAnalyzer.MeshOf(renderer);
                    if (!mesh) continue;
                    snapshot.Renderers++;
                    snapshot.SubMeshes += mesh.subMeshCount;
                    for (int i = 0; i < mesh.subMeshCount; i++)
                        if (mesh.GetTopology(i) == MeshTopology.Triangles)
                            snapshot.Triangles += (long)mesh.GetIndexCount(i) / 3;
                    foreach (var material in renderer.sharedMaterials)
                        if (material && materials.Add(material) && LilToonBaker.IsLilToon(material))
                            hasLilToon = true;
                }
            }

            internal override NextAvatarSnapshot TakeResult() => snapshot;

            private Vector3 FootDirection(Animator anim, HumanBodyBones foot, HumanBodyBones toes)
            {
                var start = anim.GetBoneTransform(foot);
                var end = anim.GetBoneTransform(toes);
                return start && end
                    ? Vector3.ProjectOnPlane(end.position - start.position, avatar.transform.up)
                    : Vector3.zero;
            }

            private bool HasFootDirection(Animator anim, HumanBodyBones foot, HumanBodyBones toes) =>
                FootDirection(anim, foot, toes).sqrMagnitude > 1e-8f;

            private bool FacesBack(Animator anim, HumanBodyBones foot, HumanBodyBones toes) =>
                Vector3.Dot(FootDirection(anim, foot, toes).normalized, avatar.transform.forward) < -0.5f;
        }

        private sealed class PreviewExpressionSummaryJob : NextIncrementalPreviewJob<bool>
        {
            private readonly AvatarTransmuteSession session;
            private readonly GameObject avatar;
            private readonly string key;
            private bool complete;
            private bool result;

            internal PreviewExpressionSummaryJob(AvatarTransmuteSession session, GameObject avatar, string key)
            {
                this.session = session;
                this.avatar = avatar;
                this.key = key;
            }

            internal override bool IsComplete => complete;

            internal override void Step(NextPreviewWorkBudget budget)
            {
                if (complete) return;
                complete = true;
                if (!avatar || !ReferenceEquals(session.Avatar, avatar)) return;
                if (session.expressions == null || !ReferenceEquals(session.expressionAvatar, avatar) ||
                    !string.Equals(session.expressionKey, key, StringComparison.Ordinal))
                    session.InspectExpressions();
                result = session.expressions != null && ReferenceEquals(session.expressionAvatar, avatar) &&
                    string.Equals(session.expressionKey, key, StringComparison.Ordinal);
            }

            internal override bool TakeResult() => result;
        }
    }

    internal sealed class NextAvatarSnapshot
    {
        internal bool Humanoid, RearFacingFoot, FeetMeasured, PendingNdmf, HasModularAvatar, AutoNdmf;
        internal bool HasLilToon, ForceMToon, ConvertSprings, NeedsTitle, NeedsAuthor, ExpressionsMeasured;
        internal int HumanoidBones, AssignedPresets, TotalPresets, Materials, Renderers, SubMeshes;
        internal long Triangles;
    }
}

