using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEditor;
using UnityEngine;
using Core = SHIKI.AvatarOptimization;

namespace AvatarTransmute
{
    [InitializeOnLoad]
    internal static class AvatarTransmuteCoreHookRegistrar
    {
        private static readonly List<(GameObject baked, ModularAvatarBake.GeneratedAssets assets)> PendingPreprocessAssets =
            new List<(GameObject, ModularAvatarBake.GeneratedAssets)>();
        private static bool cleanupHooked;

        static AvatarTransmuteCoreHookRegistrar()
        {
            Core.CoreExternalHooks.HasExternalPreprocessComponents = ModularAvatarBake.HasComponents;
            Core.CoreExternalHooks.RunExternalPreprocess = (source, pc, onForced) =>
            {
                var baked = ModularAvatarBake.Run(source, false, pc, onForced, out var generatedAssets);
                TrackPreprocessGeneratedAssets(baked, generatedAssets);
                return baked;
            };
        }

        internal static void TrackPreprocessGeneratedAssets(GameObject baked,
            ModularAvatarBake.GeneratedAssets generatedAssets)
        {
            if (generatedAssets == null) return;
            if (!baked)
            {
                generatedAssets.Delete();
                return;
            }
            PendingPreprocessAssets.Add((baked, generatedAssets));
            if (!cleanupHooked)
            {
                cleanupHooked = true;
                EditorApplication.update -= PollPendingPreprocessCleanup;
                EditorApplication.update += PollPendingPreprocessCleanup;
            }
        }

        internal static void PollPendingPreprocessCleanup()
        {
            for (int i = PendingPreprocessAssets.Count - 1; i >= 0; i--)
            {
                var entry = PendingPreprocessAssets[i];
                if (entry.baked) continue;
                PendingPreprocessAssets.RemoveAt(i);
                entry.assets?.Delete();
            }
            if (PendingPreprocessAssets.Count == 0 && cleanupHooked)
            {
                cleanupHooked = false;
                EditorApplication.update -= PollPendingPreprocessCleanup;
            }
        }
    }

    internal static class OccludedFaceRemover
    {
        internal static AvatarReport Preview(GameObject source, OptimizationOptions options,
            Action<Vector3[], int[], HashSet<int>, HashSet<int>> preview = null)
        {
            var r = Core.OccludedFaceRemover.Preview(source, AvatarTransmuteOptimizationAdapter.ToCoreConfig(options),
                preview, out _, false);
            return AvatarTransmuteOptimizationAdapter.ToAvatarReport(r);
        }

        internal static AvatarReport Preview(GameObject source, OptimizationOptions options,
            Action<Vector3[], int[], HashSet<int>, HashSet<int>> preview, out Core.OccludedFacePreviewData faceData,
            bool collectDiagnostics = false)
        {
            var r = Core.OccludedFaceRemover.Preview(source, AvatarTransmuteOptimizationAdapter.ToCoreConfig(options),
                preview, out faceData, collectDiagnostics);
            return AvatarTransmuteOptimizationAdapter.ToAvatarReport(r);
        }

        internal static OcclusionRole Role(Renderer renderer, MeshRule rule) =>
            (OcclusionRole)(int)Core.OccludedFaceRemover.Role(renderer, AvatarTransmuteOptimizationAdapter.ToCoreRule(rule));

        internal static Dictionary<Renderer, HashSet<int>> Analyze(GameObject root, OptimizationOptions options,
            Dictionary<Renderer, MeshRule> rules, AvatarReport report,
            Action<Vector3[], int[], HashSet<int>, HashSet<int>> preview = null)
        {
            var coreRules = rules?.ToDictionary(k => k.Key, k => AvatarTransmuteOptimizationAdapter.ToCoreRule(k.Value));
            var coreReport = AvatarTransmuteOptimizationAdapter.ToCoreReport(report);
            var res = Core.OccludedFaceRemover.Analyze(root, AvatarTransmuteOptimizationAdapter.ToCoreConfig(options),
                coreRules, coreReport, preview);
            AvatarTransmuteOptimizationAdapter.MergeFindings(coreReport, report);
            return res;
        }

        internal static Dictionary<Renderer, HashSet<int>> Analyze(GameObject root, OptimizationOptions options,
            Dictionary<Renderer, MeshRule> rules, AvatarReport report,
            Action<Vector3[], int[], HashSet<int>, HashSet<int>> preview,
            Dictionary<Renderer, HashSet<int>> protectedFaces,
            Core.OcclusionDiagnostics diagnostics = null,
            Dictionary<Renderer, HashSet<int>> keep = null)
        {
            var coreRules = rules?.ToDictionary(k => k.Key, k => AvatarTransmuteOptimizationAdapter.ToCoreRule(k.Value));
            var coreReport = AvatarTransmuteOptimizationAdapter.ToCoreReport(report);
            var res = Core.OccludedFaceRemover.Analyze(root, AvatarTransmuteOptimizationAdapter.ToCoreConfig(options),
                coreRules, coreReport, preview, protectedFaces, diagnostics, keep);
            AvatarTransmuteOptimizationAdapter.MergeFindings(coreReport, report);
            return res;
        }

        internal static Core.OcclusionScene CapturePose(GameObject root, OptimizationOptions options,
            Dictionary<Renderer, MeshRule> rules, AvatarReport report, Core.OcclusionDiagnostics diagnostics)
        {
            var coreRules = rules?.ToDictionary(k => k.Key, k => AvatarTransmuteOptimizationAdapter.ToCoreRule(k.Value));
            var coreReport = AvatarTransmuteOptimizationAdapter.ToCoreReport(report);
            var res = Core.OccludedFaceRemover.CapturePose(root, AvatarTransmuteOptimizationAdapter.ToCoreConfig(options),
                coreRules, coreReport, diagnostics);
            AvatarTransmuteOptimizationAdapter.MergeFindings(coreReport, report);
            return res;
        }

        internal static Dictionary<Renderer, HashSet<int>> CoveredFaces(Core.OcclusionScene scene,
            Dictionary<Renderer, HashSet<int>> candidates) =>
            Core.OccludedFaceRemover.CoveredFaces(scene, candidates);

        internal static Core.OcclusionVisibilityProbe BuildProbe(Core.OcclusionScene scene,
            Dictionary<Renderer, HashSet<int>> removals, AvatarReport report)
        {
            var coreReport = AvatarTransmuteOptimizationAdapter.ToCoreReport(report);
            var res = Core.OccludedFaceRemover.BuildProbe(scene, removals, coreReport);
            AvatarTransmuteOptimizationAdapter.MergeFindings(coreReport, report);
            return res;
        }

        internal static Core.OcclusionVisibilityProbe BuildGarmentProbe(Core.OcclusionScene scene) =>
            Core.OccludedFaceRemover.BuildGarmentProbe(scene);

        internal static int[] OrientSoleFaceForProbe(Core.OcclusionSceneEntry entry, int face,
            Bounds avatarBounds, float avatarHeight) =>
            Core.OccludedFaceRemover.OrientSoleFaceForProbe(entry, face, avatarBounds, avatarHeight);
    }

    internal static class PoseCheckedOcclusion
    {
        internal static Core.OccludedFaceAnalysis AnalyzeDetailed(GameObject root, OptimizationOptions options,
            Dictionary<Renderer, MeshRule> rules, AvatarReport report,
            Action<Vector3[], int[], HashSet<int>, HashSet<int>> preview = null,
            Core.OcclusionDiagnostics diagnostics = null)
        {
            var coreRules = rules?.ToDictionary(k => k.Key, k => AvatarTransmuteOptimizationAdapter.ToCoreRule(k.Value));
            var coreReport = AvatarTransmuteOptimizationAdapter.ToCoreReport(report);
            var res = Core.PoseCheckedOcclusion.AnalyzeDetailed(root, AvatarTransmuteOptimizationAdapter.ToCoreConfig(options),
                coreRules, coreReport, preview, diagnostics);
            AvatarTransmuteOptimizationAdapter.MergeFindings(coreReport, report);
            return res;
        }

        internal static Core.OcclusionVisibilityMeasurement Measure(GameObject root, OptimizationOptions options,
            Dictionary<Renderer, MeshRule> rules, Core.OcclusionPoseSet poseSet,
            Dictionary<Renderer, HashSet<int>> candidates, Dictionary<Renderer, HashSet<int>> removals,
            Core.OcclusionDiagnostics diagnostics, string progressTitle, int pass = 1)
        {
            var coreRules = rules?.ToDictionary(k => k.Key, k => AvatarTransmuteOptimizationAdapter.ToCoreRule(k.Value));
            return Core.PoseCheckedOcclusion.Measure(root, AvatarTransmuteOptimizationAdapter.ToCoreConfig(options),
                coreRules, poseSet, candidates, removals, diagnostics, progressTitle, pass);
        }

        internal static OcclusionRole Role(Renderer renderer, MeshRule rule) =>
            (OcclusionRole)(int)Core.OccludedFaceRemover.Role(renderer, AvatarTransmuteOptimizationAdapter.ToCoreRule(rule));

        internal static Dictionary<Renderer, HashSet<int>> Analyze(GameObject root, OptimizationOptions options,
            Dictionary<Renderer, MeshRule> rules, AvatarReport report)
        {
            var coreRules = rules?.ToDictionary(k => k.Key, k => AvatarTransmuteOptimizationAdapter.ToCoreRule(k.Value));
            var coreReport = AvatarTransmuteOptimizationAdapter.ToCoreReport(report);
            var res = Core.PoseCheckedOcclusion.Analyze(root, AvatarTransmuteOptimizationAdapter.ToCoreConfig(options),
                coreRules, coreReport);
            AvatarTransmuteOptimizationAdapter.MergeFindings(coreReport, report);
            return res;
        }

        internal static Dictionary<Renderer, HashSet<int>> Analyze(GameObject root, OptimizationOptions options,
            Dictionary<Renderer, MeshRule> rules, AvatarReport report,
            Action<Vector3[], int[], HashSet<int>, HashSet<int>> preview,
            Dictionary<Renderer, HashSet<int>> protectedFaces,
            Core.OcclusionDiagnostics diagnostics = null,
            Dictionary<Renderer, HashSet<int>> keep = null)
        {
            var coreRules = rules?.ToDictionary(k => k.Key, k => AvatarTransmuteOptimizationAdapter.ToCoreRule(k.Value));
            var coreReport = AvatarTransmuteOptimizationAdapter.ToCoreReport(report);
            var res = Core.OccludedFaceRemover.Analyze(root, AvatarTransmuteOptimizationAdapter.ToCoreConfig(options),
                coreRules, coreReport, preview, protectedFaces, diagnostics, keep);
            AvatarTransmuteOptimizationAdapter.MergeFindings(coreReport, report);
            return res;
        }

        internal static Core.OcclusionScene CapturePose(GameObject root, OptimizationOptions options,
            Dictionary<Renderer, MeshRule> rules, AvatarReport report, Core.OcclusionDiagnostics diagnostics)
        {
            var coreRules = rules?.ToDictionary(k => k.Key, k => AvatarTransmuteOptimizationAdapter.ToCoreRule(k.Value));
            var coreReport = AvatarTransmuteOptimizationAdapter.ToCoreReport(report);
            var res = Core.OccludedFaceRemover.CapturePose(root, AvatarTransmuteOptimizationAdapter.ToCoreConfig(options),
                coreRules, coreReport, diagnostics);
            AvatarTransmuteOptimizationAdapter.MergeFindings(coreReport, report);
            return res;
        }

        internal static Dictionary<Renderer, HashSet<int>> CoveredFaces(Core.OcclusionScene scene,
            Dictionary<Renderer, HashSet<int>> candidates) =>
            Core.OccludedFaceRemover.CoveredFaces(scene, candidates);

        internal static Core.OcclusionVisibilityProbe BuildProbe(Core.OcclusionScene scene,
            Dictionary<Renderer, HashSet<int>> removals, AvatarReport report)
        {
            var coreReport = AvatarTransmuteOptimizationAdapter.ToCoreReport(report);
            var res = Core.OccludedFaceRemover.BuildProbe(scene, removals, coreReport);
            AvatarTransmuteOptimizationAdapter.MergeFindings(coreReport, report);
            return res;
        }

        internal static Core.OcclusionVisibilityProbe BuildGarmentProbe(Core.OcclusionScene scene) =>
            Core.OccludedFaceRemover.BuildGarmentProbe(scene);

        internal static int[] OrientSoleFaceForProbe(Core.OcclusionSceneEntry entry, int face,
            Bounds avatarBounds, float avatarHeight) =>
            Core.OccludedFaceRemover.OrientSoleFaceForProbe(entry, face, avatarBounds, avatarHeight);
    }

    internal static class BoneMergeOptimizer
    {
        internal static bool LooksLikeOutfitBone(Transform bone) => Core.BoneMergeOptimizer.LooksLikeOutfitBone(bone);
        internal static bool LooksLikeOutfitRenderer(SkinnedMeshRenderer renderer) => Core.BoneMergeOptimizer.LooksLikeOutfitRenderer(renderer);
        internal static bool LooksLikeBodyRenderer(SkinnedMeshRenderer renderer) => Core.BoneMergeOptimizer.LooksLikeBodyRenderer(renderer);

        internal static void Validate(OptimizationOptions options) =>
            Core.BoneMergeOptimizer.Validate(AvatarTransmuteOptimizationAdapter.ToCoreConfig(options));

        internal static Core.BoneMergePreview Preview(GameObject avatar, OptimizationOptions options) =>
            Core.BoneMergeOptimizer.Preview(avatar, AvatarTransmuteOptimizationAdapter.ToCoreConfig(options));

        internal static void Run(GameObject avatar, OptimizationOptions options, AvatarReport report)
        {
            var coreReport = AvatarTransmuteOptimizationAdapter.ToCoreReport(report);
            Core.BoneMergeOptimizer.Run(avatar, AvatarTransmuteOptimizationAdapter.ToCoreConfig(options), coreReport);
            AvatarTransmuteOptimizationAdapter.MergeFindings(coreReport, report);
        }
    }

    internal static class DecimateMeshReducer
    {
        internal static bool Selected(OptimizationOptions options, string rendererId) =>
            Core.DecimateMeshReducer.Selected(AvatarTransmuteOptimizationAdapter.ToCoreConfig(options), rendererId);

        internal static bool Protected(GameObject avatar, Renderer renderer, MeshRule rule, bool explicitlySelected, OptimizationOptions options = null) =>
            Core.DecimateMeshReducer.Protected(avatar, renderer, AvatarTransmuteOptimizationAdapter.ToCoreRule(rule),
                explicitlySelected, options != null ? AvatarTransmuteOptimizationAdapter.ToCoreConfig(options) : null);

        internal static void ValidateRatio(float ratio) => Core.DecimateMeshReducer.ValidateRatio(ratio);

        internal static string UnsupportedReason(Mesh source, Renderer renderer) =>
            Core.DecimateMeshReducer.UnsupportedReason(source, renderer);

        internal static bool Compatible(Mesh source, Mesh candidate, out string reason) =>
            Core.DecimateMeshReducer.Compatible(source, candidate, out reason);

        internal static SHIKI.AvatarOptimization.Decimation.DecimationOptions BatchOptions(
            OptimizationOptions options, bool[] vertexLocks) =>
            Core.DecimateMeshReducer.CreateBatchOptions(
                AvatarTransmuteOptimizationAdapter.ToCoreConfig(options), vertexLocks);

        internal static Dictionary<Renderer, Mesh> ReduceBatch(GameObject avatar,
            IReadOnlyList<(Renderer renderer, Mesh source, MeshRule rule, int? plannedTarget)> items,
            OptimizationOptions options, AvatarReport report,
            CancellationToken cancellationToken = default)
        {
            var coreItems = items?.Select(i => (i.renderer, i.source, AvatarTransmuteOptimizationAdapter.ToCoreRule(i.rule), i.plannedTarget)).ToList();
            var coreReport = AvatarTransmuteOptimizationAdapter.ToCoreReport(report);
            var res = Core.DecimateMeshReducer.ReduceBatch(avatar, coreItems,
                AvatarTransmuteOptimizationAdapter.ToCoreConfig(options), coreReport, cancellationToken);
            AvatarTransmuteOptimizationAdapter.MergeFindings(coreReport, report);
            return res;
        }

        internal static Mesh Reduce(GameObject avatar, Renderer renderer, Mesh source,
            OptimizationOptions options, MeshRule rule, AvatarReport report,
            int? plannedTargetTriangles = null, CancellationToken cancellationToken = default)
        {
            var coreReport = AvatarTransmuteOptimizationAdapter.ToCoreReport(report);
            var res = Core.DecimateMeshReducer.Reduce(avatar, renderer, source,
                AvatarTransmuteOptimizationAdapter.ToCoreConfig(options),
                AvatarTransmuteOptimizationAdapter.ToCoreRule(rule),
                coreReport, plannedTargetTriangles, cancellationToken);
            AvatarTransmuteOptimizationAdapter.MergeFindings(coreReport, report);
            return res;
        }

        internal static Dictionary<Renderer, HashSet<int>> Analyze(GameObject root, OptimizationOptions options,
            Dictionary<Renderer, MeshRule> rules, AvatarReport report,
            Action<Vector3[], int[], HashSet<int>, HashSet<int>> preview,
            Dictionary<Renderer, HashSet<int>> protectedFaces,
            Core.OcclusionDiagnostics diagnostics = null,
            Dictionary<Renderer, HashSet<int>> keep = null)
        {
            var coreRules = rules?.ToDictionary(k => k.Key, k => AvatarTransmuteOptimizationAdapter.ToCoreRule(k.Value));
            var coreReport = AvatarTransmuteOptimizationAdapter.ToCoreReport(report);
            var res = Core.OccludedFaceRemover.Analyze(root, AvatarTransmuteOptimizationAdapter.ToCoreConfig(options),
                coreRules, coreReport, preview, protectedFaces, diagnostics, keep);
            AvatarTransmuteOptimizationAdapter.MergeFindings(coreReport, report);
            return res;
        }

        internal static Core.OcclusionScene CapturePose(GameObject root, OptimizationOptions options,
            Dictionary<Renderer, MeshRule> rules, AvatarReport report, Core.OcclusionDiagnostics diagnostics)
        {
            var coreRules = rules?.ToDictionary(k => k.Key, k => AvatarTransmuteOptimizationAdapter.ToCoreRule(k.Value));
            var coreReport = AvatarTransmuteOptimizationAdapter.ToCoreReport(report);
            var res = Core.OccludedFaceRemover.CapturePose(root, AvatarTransmuteOptimizationAdapter.ToCoreConfig(options),
                coreRules, coreReport, diagnostics);
            AvatarTransmuteOptimizationAdapter.MergeFindings(coreReport, report);
            return res;
        }

        internal static Dictionary<Renderer, HashSet<int>> CoveredFaces(Core.OcclusionScene scene,
            Dictionary<Renderer, HashSet<int>> candidates) =>
            Core.OccludedFaceRemover.CoveredFaces(scene, candidates);

        internal static Core.OcclusionVisibilityProbe BuildProbe(Core.OcclusionScene scene,
            Dictionary<Renderer, HashSet<int>> removals, AvatarReport report)
        {
            var coreReport = AvatarTransmuteOptimizationAdapter.ToCoreReport(report);
            var res = Core.OccludedFaceRemover.BuildProbe(scene, removals, coreReport);
            AvatarTransmuteOptimizationAdapter.MergeFindings(coreReport, report);
            return res;
        }

        internal static Core.OcclusionVisibilityProbe BuildGarmentProbe(Core.OcclusionScene scene) =>
            Core.OccludedFaceRemover.BuildGarmentProbe(scene);

        internal static int[] OrientSoleFaceForProbe(Core.OcclusionSceneEntry entry, int face,
            Bounds avatarBounds, float avatarHeight) =>
            Core.OccludedFaceRemover.OrientSoleFaceForProbe(entry, face, avatarBounds, avatarHeight);
    }

    internal static class DecimateTargetPlanner
    {
        internal static float EstimateErrorImportance(Mesh mesh) =>
            Core.DecimateTargetPlanner.EstimateErrorImportance(mesh);

        internal static bool IsLocked(OptimizationOptions options, MeshRule rule, string id) =>
            Core.DecimateTargetPlanner.IsLocked(AvatarTransmuteOptimizationAdapter.ToCoreConfig(options),
                AvatarTransmuteOptimizationAdapter.ToCoreRule(rule), id);

        internal static Core.DecimateTargetPlanner.Plan Calculate(GameObject avatar, OptimizationOptions options, bool distribute = true) =>
            Core.DecimateTargetPlanner.Calculate(avatar, AvatarTransmuteOptimizationAdapter.ToCoreConfig(options), distribute);

        internal static Core.DecimateTargetPlanner.Plan Apply(GameObject avatar, OptimizationOptions options, AvatarReport report = null)
        {
            var coreConfig = AvatarTransmuteOptimizationAdapter.ToCoreConfig(options);
            var coreReport = AvatarTransmuteOptimizationAdapter.ToCoreReport(report);
            var plan = Core.DecimateTargetPlanner.Apply(avatar, coreConfig, coreReport);
            if (options != null)
            {
                options.decimateAutoManagedRendererIds = coreConfig.decimateAutoManagedRendererIds;
                options.meshRules = coreConfig.meshRules.Select(r => new MeshRule
                {
                    rendererId = r.rendererId,
                    useCustomProtection = r.useCustomProtection,
                    clusterProtection = (MeshProtection)(int)r.protection,
                    occlusionRole = (OcclusionRole)(int)r.occlusionRole,
                    coverUseCurrentMorphPose = r.coverUseCurrentMorphPose,
                    coverTightFit = r.coverTightFit,
                    coverFixedBlendShapes = r.coverFixedBlendShapes,
                    triangleRatio = r.triangleRatio,
                    maxEdgeLength = r.maxEdgeLength,
                    useCustomDecimateRatio = r.useCustomDecimateRatio,
                    decimateRatio = r.decimateRatio,
                    useTargetTriangles = r.useTargetTriangles,
                    targetTriangles = r.targetTriangles,
                    removeInsideBox = r.removeInsideBox,
                    localRemovalBox = r.localRemovalBox,
                    removalBoxes = r.removalBoxes.Select(b => new RemovalBoxRule { name = b.name, enabled = b.enabled, bounds = b.bounds }).ToList(),
                    protectBlendShapes = r.protectBlendShapes
                }).ToList();
            }
            AvatarTransmuteOptimizationAdapter.MergeFindings(coreReport, report);
            return plan;
        }
    }

    internal static class MeshProtectionPolicy
    {
        internal static MeshProtection Resolve(OptimizationOptions options, MeshRule rule) =>
            (MeshProtection)(int)Core.MeshProtectionPolicy.Resolve(
                AvatarTransmuteOptimizationAdapter.ToCoreConfig(options),
                AvatarTransmuteOptimizationAdapter.ToCoreRule(rule));
    }

    internal static class MeshReducer
    {
        internal static Mesh Process(Mesh source, MeshRule rule, AvatarReport report,
            HashSet<int> hiddenFaces = null, Vector3[] posedVertices = null, Renderer renderer = null)
        {
            var coreReport = AvatarTransmuteOptimizationAdapter.ToCoreReport(report);
            var res = Core.MeshReducer.Process(source, AvatarTransmuteOptimizationAdapter.ToCoreRule(rule),
                coreReport, hiddenFaces, posedVertices, renderer);
            AvatarTransmuteOptimizationAdapter.MergeFindings(coreReport, report);
            return res;
        }

        internal static Dictionary<Renderer, HashSet<int>> Analyze(GameObject root, OptimizationOptions options,
            Dictionary<Renderer, MeshRule> rules, AvatarReport report,
            Action<Vector3[], int[], HashSet<int>, HashSet<int>> preview,
            Dictionary<Renderer, HashSet<int>> protectedFaces,
            Core.OcclusionDiagnostics diagnostics = null,
            Dictionary<Renderer, HashSet<int>> keep = null)
        {
            var coreRules = rules?.ToDictionary(k => k.Key, k => AvatarTransmuteOptimizationAdapter.ToCoreRule(k.Value));
            var coreReport = AvatarTransmuteOptimizationAdapter.ToCoreReport(report);
            var res = Core.OccludedFaceRemover.Analyze(root, AvatarTransmuteOptimizationAdapter.ToCoreConfig(options),
                coreRules, coreReport, preview, protectedFaces, diagnostics, keep);
            AvatarTransmuteOptimizationAdapter.MergeFindings(coreReport, report);
            return res;
        }

        internal static Core.OcclusionScene CapturePose(GameObject root, OptimizationOptions options,
            Dictionary<Renderer, MeshRule> rules, AvatarReport report, Core.OcclusionDiagnostics diagnostics)
        {
            var coreRules = rules?.ToDictionary(k => k.Key, k => AvatarTransmuteOptimizationAdapter.ToCoreRule(k.Value));
            var coreReport = AvatarTransmuteOptimizationAdapter.ToCoreReport(report);
            var res = Core.OccludedFaceRemover.CapturePose(root, AvatarTransmuteOptimizationAdapter.ToCoreConfig(options),
                coreRules, coreReport, diagnostics);
            AvatarTransmuteOptimizationAdapter.MergeFindings(coreReport, report);
            return res;
        }

        internal static Dictionary<Renderer, HashSet<int>> CoveredFaces(Core.OcclusionScene scene,
            Dictionary<Renderer, HashSet<int>> candidates) =>
            Core.OccludedFaceRemover.CoveredFaces(scene, candidates);

        internal static Core.OcclusionVisibilityProbe BuildProbe(Core.OcclusionScene scene,
            Dictionary<Renderer, HashSet<int>> removals, AvatarReport report)
        {
            var coreReport = AvatarTransmuteOptimizationAdapter.ToCoreReport(report);
            var res = Core.OccludedFaceRemover.BuildProbe(scene, removals, coreReport);
            AvatarTransmuteOptimizationAdapter.MergeFindings(coreReport, report);
            return res;
        }

        internal static Core.OcclusionVisibilityProbe BuildGarmentProbe(Core.OcclusionScene scene) =>
            Core.OccludedFaceRemover.BuildGarmentProbe(scene);

        internal static int[] OrientSoleFaceForProbe(Core.OcclusionSceneEntry entry, int face,
            Bounds avatarBounds, float avatarHeight) =>
            Core.OccludedFaceRemover.OrientSoleFaceForProbe(entry, face, avatarBounds, avatarHeight);
    }

    internal static class HiddenObjectPruner
    {
        internal static void Run(GameObject root, AvatarReport report, bool preserveBlendShapes = true)
        {
            var coreReport = AvatarTransmuteOptimizationAdapter.ToCoreReport(report);
            Core.HiddenObjectPruner.Run(root, coreReport, preserveBlendShapes);
            AvatarTransmuteOptimizationAdapter.MergeFindings(coreReport, report);
        }
    }

    internal static class OrphanArmaturePruner
    {
        internal static List<Core.OrphanArmaturePruner.RemovedSkinCandidate> Capture(GameObject root) =>
            Core.OrphanArmaturePruner.Capture(root);

        internal static void Run(GameObject root, List<Core.OrphanArmaturePruner.RemovedSkinCandidate> originalSkins, AvatarReport report)
        {
            var coreReport = AvatarTransmuteOptimizationAdapter.ToCoreReport(report);
            Core.OrphanArmaturePruner.Run(root, originalSkins, coreReport);
            AvatarTransmuteOptimizationAdapter.MergeFindings(coreReport, report);
        }
    }

    internal static class AppearanceMeshReducer
    {
        internal static void Validate(AppearanceReductionSettings settings) =>
            Core.AppearanceMeshReducer.Validate(AvatarTransmuteOptimizationAdapter.ToCoreAppearance(settings));

        internal static bool Protected(GameObject avatar, Renderer renderer, MeshRule rule, OptimizationOptions options) =>
            Core.AppearanceMeshReducer.Protected(avatar, renderer,
                AvatarTransmuteOptimizationAdapter.ToCoreRule(rule),
                AvatarTransmuteOptimizationAdapter.ToCoreConfig(options));

        internal static float Importance(Renderer renderer) => Core.AppearanceMeshReducer.Importance(renderer);

        internal static bool FaceProtected(GameObject avatar, Renderer renderer) =>
            Core.AppearanceMeshReducer.FaceProtected(avatar, renderer);

        internal static int[] Allocate(long[] counts, bool[] protectedMeshes, float[] importance, int targetTriangles) =>
            Core.AppearanceMeshReducer.Allocate(counts, protectedMeshes, importance, targetTriangles);

        internal static Mesh Reduce(GameObject avatar, Renderer renderer, Mesh source, int targetTriangles,
            AppearanceReductionSettings settings, AvatarReport report,
            bool preserveBorders = true, bool[] vertexLocks = null)
        {
            var coreReport = AvatarTransmuteOptimizationAdapter.ToCoreReport(report);
            var res = Core.AppearanceMeshReducer.Reduce(avatar, renderer, source, targetTriangles,
                AvatarTransmuteOptimizationAdapter.ToCoreAppearance(settings), coreReport,
                preserveBorders, vertexLocks);
            AvatarTransmuteOptimizationAdapter.MergeFindings(coreReport, report);
            return res;
        }

        internal static Dictionary<Renderer, HashSet<int>> Analyze(GameObject root, OptimizationOptions options,
            Dictionary<Renderer, MeshRule> rules, AvatarReport report,
            Action<Vector3[], int[], HashSet<int>, HashSet<int>> preview,
            Dictionary<Renderer, HashSet<int>> protectedFaces,
            Core.OcclusionDiagnostics diagnostics = null,
            Dictionary<Renderer, HashSet<int>> keep = null)
        {
            var coreRules = rules?.ToDictionary(k => k.Key, k => AvatarTransmuteOptimizationAdapter.ToCoreRule(k.Value));
            var coreReport = AvatarTransmuteOptimizationAdapter.ToCoreReport(report);
            var res = Core.OccludedFaceRemover.Analyze(root, AvatarTransmuteOptimizationAdapter.ToCoreConfig(options),
                coreRules, coreReport, preview, protectedFaces, diagnostics, keep);
            AvatarTransmuteOptimizationAdapter.MergeFindings(coreReport, report);
            return res;
        }

        internal static Core.OcclusionScene CapturePose(GameObject root, OptimizationOptions options,
            Dictionary<Renderer, MeshRule> rules, AvatarReport report, Core.OcclusionDiagnostics diagnostics)
        {
            var coreRules = rules?.ToDictionary(k => k.Key, k => AvatarTransmuteOptimizationAdapter.ToCoreRule(k.Value));
            var coreReport = AvatarTransmuteOptimizationAdapter.ToCoreReport(report);
            var res = Core.OccludedFaceRemover.CapturePose(root, AvatarTransmuteOptimizationAdapter.ToCoreConfig(options),
                coreRules, coreReport, diagnostics);
            AvatarTransmuteOptimizationAdapter.MergeFindings(coreReport, report);
            return res;
        }

        internal static Dictionary<Renderer, HashSet<int>> CoveredFaces(Core.OcclusionScene scene,
            Dictionary<Renderer, HashSet<int>> candidates) =>
            Core.OccludedFaceRemover.CoveredFaces(scene, candidates);

        internal static Core.OcclusionVisibilityProbe BuildProbe(Core.OcclusionScene scene,
            Dictionary<Renderer, HashSet<int>> removals, AvatarReport report)
        {
            var coreReport = AvatarTransmuteOptimizationAdapter.ToCoreReport(report);
            var res = Core.OccludedFaceRemover.BuildProbe(scene, removals, coreReport);
            AvatarTransmuteOptimizationAdapter.MergeFindings(coreReport, report);
            return res;
        }

        internal static Core.OcclusionVisibilityProbe BuildGarmentProbe(Core.OcclusionScene scene) =>
            Core.OccludedFaceRemover.BuildGarmentProbe(scene);

        internal static int[] OrientSoleFaceForProbe(Core.OcclusionSceneEntry entry, int face,
            Bounds avatarBounds, float avatarHeight) =>
            Core.OccludedFaceRemover.OrientSoleFaceForProbe(entry, face, avatarBounds, avatarHeight);
    }
}
