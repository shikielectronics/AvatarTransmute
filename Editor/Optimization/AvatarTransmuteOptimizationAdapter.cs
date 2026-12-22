using System;
using System.Linq;
using SHIKI.AvatarOptimization;
using SHIKI.AvatarOptimization.Pipeline.Passes;

namespace AvatarTransmute
{
    internal static class AvatarTransmuteOptimizationAdapter
    {
        private const string PhysicsScanSkippedCode = "PHYSICS_RETENTION_SCAN_SKIPPED";

        internal static OptimizationConfig ToCoreConfig(OptimizationOptions source)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            var config = new OptimizationConfig
            {
                reducePolygons = source.reducePolygons,
                decimatePolygons = source.decimatePolygons,
                appearanceAwareReduction = source.appearanceAwareReduction,
                decimateRatio = source.decimateRatio,
                decimatePreserveSeams = source.decimatePreserveSeams,
                decimateTargetTriangles = source.decimateTargetTriangles,
                appearanceTargetTriangles = source.targetTriangles,
                appearanceMaxTriangles = ClusterPreset.DisplayTriangleLimit(source.clusterVrmVersion),
                decimateAutoAdjust = source.decimateAutoAdjust,
                decimationQualityMode = source.decimationQualityMode,
                decimateDisabledRendererIds = source.decimateDisabledRendererIds?.ToList() ?? new System.Collections.Generic.List<string>(),
                decimateLockedRendererIds = source.decimateLockedRendererIds?.ToList() ?? new System.Collections.Generic.List<string>(),
                decimateAutoManagedRendererIds = source.decimateAutoManagedRendererIds?.ToList() ?? new System.Collections.Generic.List<string>(),
                defaultMeshProtection = (SHIKI.AvatarOptimization.MeshProtection)(int)source.defaultMeshProtection,
                decimateSelectedOnly = source.decimateSelectedOnly,
                decimateRendererIds = source.decimateRendererIds?.ToList() ?? new System.Collections.Generic.List<string>(),
                removeHiddenObjects = source.removeHiddenObjects,
                removeCoveredFaces = source.removeCoveredFaces,
                checkCoveredFacesInPoses = source.checkCoveredFacesInPoses,
                coverMaxDistance = source.coverMaxDistance,
                coverBoundaryRings = source.coverBoundaryRings,
                coverProtectMorphVertices = source.coverProtectMorphVertices,
                compactMeshes = source.compactMeshes,
                preserveBlendShapesDuringOptimization = source.preserveBlendShapesDuringOptimization,
                trimUnusedSkinBones = source.trimUnusedSkinBones,
                optimizeBlendShapes = source.optimizeBlendShapes,
                freezeConstantBlendShapes = source.freezeConstantBlendShapes,
                removeZeroDeltaBlendShapes = source.removeZeroDeltaBlendShapes,
                mergeEquivalentBlendShapes = source.mergeEquivalentBlendShapes,
                mergeSkinnedMeshes = source.mergeSkinnedMeshes,
                smrMergeMaxBoundsVolumeRatio = source.smrMergeMaxBoundsVolumeRatio,
                optimizePhysBones = source.optimizePhysBones,
                mergeCompatiblePhysBones = source.mergeCompatiblePhysBones,
                physBoneMergeMode = source.physBoneMergeMode,
                replacePhysBoneEndBones = source.replacePhysBoneEndBones,
                deduplicatePhysBoneColliders = source.deduplicatePhysBoneColliders,
                boneMergeMode = (SHIKI.AvatarOptimization.BoneMergeMode)(int)source.boneMergeMode,
                selectedBoneMergePaths = source.selectedBoneMergePaths?.ToList() ?? new System.Collections.Generic.List<string>(),
                boneRemainingRatio = source.boneRemainingRatio,
                boneAutoMaxAverageWeight = source.boneAutoMaxAverageWeight,
                preserveHumanoidBones = source.preserveHumanoidBones,
                autoBoneMergeOutfitOnly = source.autoBoneMergeOutfitOnly,
                allowUnsafeBodyBoneMerge = source.allowUnsafeBodyBoneMerge,
                preservePhysicsBones = source.preservePhysicsBones,
                preserveConstraintBones = source.preserveConstraintBones,
                preserveAnimatedBones = source.preserveAnimatedBones,
                preserveBranchingBones = source.preserveBranchingBones,
                removeMergedBoneTransforms = source.removeMergedBoneTransforms,
                resizeTextures = source.resizeTextures,
                maxTextureSize = source.maxTextureSize,
                optimizeTextures = source.optimizeTextures,
                removeUnusedTextureProperties = source.removeUnusedTextureProperties,
                simplifySolidAndFlatTextures = source.simplifySolidAndFlatTextures,
                deduplicateTextures = source.deduplicateTextures,
                cropUnusedTextureUv = source.cropUnusedTextureUv,
                targetTextureMemoryMB = source.targetTextureMemoryMB,
                optimizeMaterials = source.optimizeMaterials,
                mergeEquivalentMaterials = source.mergeEquivalentMaterials,
                atlasCompatibleMaterials = source.atlasCompatibleMaterials,
                atlasMaxSize = source.atlasMaxSize,
                atlasPadding = source.atlasPadding,
                conservativeReferenceProtection = source.conservativeReferenceProtection,
                appearance = ToCoreAppearance(source.appearance),
                excludedObjectIds = source.excludedObjectIds?.ToList() ?? new System.Collections.Generic.List<string>(),
                disabledPhysBoneIds = source.disabledPhysBoneIds?.ToList() ?? new System.Collections.Generic.List<string>(),
                outputFolder = source.outputFolder,
                meshRules = source.meshRules?.Select(ToCoreRule).Where(r => r != null).ToList() ?? new System.Collections.Generic.List<SHIKI.AvatarOptimization.MeshOptimizationRule>()
            };
            if (source.decimatePerformancePriority)
                MeshDecimationRules.SetPerformancePriority(config, true);
            if (source.decimatePerformancePriority && source.reducePolygons && source.decimatePolygons)
                config.decimateAutoAdjust = true;
            return config;
        }

        internal static SHIKI.AvatarOptimization.MeshOptimizationRule ToCoreRule(MeshRule rule)
        {
            if (rule == null) return null;
            return new SHIKI.AvatarOptimization.MeshOptimizationRule
            {
                rendererId = rule.rendererId,
                useCustomProtection = rule.useCustomProtection,
                protection = (SHIKI.AvatarOptimization.MeshProtection)(int)rule.clusterProtection,
                occlusionRole = (SHIKI.AvatarOptimization.OcclusionRole)(int)rule.occlusionRole,
                coverUseCurrentMorphPose = rule.coverUseCurrentMorphPose,
                coverTightFit = rule.coverTightFit,
                coverFixedBlendShapes = rule.coverFixedBlendShapes?.ToList() ?? new System.Collections.Generic.List<string>(),
                triangleRatio = rule.triangleRatio,
                maxEdgeLength = rule.maxEdgeLength,
                useCustomDecimateRatio = rule.useCustomDecimateRatio,
                decimateRatio = rule.decimateRatio,
                useTargetTriangles = rule.useTargetTriangles,
                targetTriangles = rule.targetTriangles,
                removeInsideBox = rule.removeInsideBox,
                localRemovalBox = rule.localRemovalBox,
                removalBoxes = rule.removalBoxes?.Select(b => new SHIKI.AvatarOptimization.RemovalBoxRule
                {
                    name = b.name,
                    enabled = b.enabled,
                    bounds = b.bounds
                }).ToList() ?? new System.Collections.Generic.List<SHIKI.AvatarOptimization.RemovalBoxRule>(),
                protectBlendShapes = rule.protectBlendShapes
            };
        }

        internal static SHIKI.AvatarOptimization.AppearanceReductionConfig ToCoreAppearance(AppearanceReductionSettings s)
        {
            if (s == null) return new SHIKI.AvatarOptimization.AppearanceReductionConfig();
            return new SHIKI.AvatarOptimization.AppearanceReductionConfig
            {
                maxSurfaceError = s.maxSurfaceError,
                maxDeformationError = s.maxDeformationError,
                maxUvError = s.maxUvError,
                maxNormalAngle = s.maxNormalAngle,
                samplesPerMesh = s.samplesPerMesh
            };
        }

        internal static SHIKI.AvatarOptimization.OptimizationReport ToCoreReport(AvatarReport report)
        {
            return new SHIKI.AvatarOptimization.OptimizationReport { avatarName = report?.avatarName ?? "" };
        }

        internal static void MergeFindings(SHIKI.AvatarOptimization.OptimizationReport from, AvatarReport to)
        {
            if (from?.findings == null || to == null) return;
            foreach (var f in from.findings)
            {
                if (f == null) continue;
                if (f.code == PhysicsScanSkippedCode &&
                    to.findings.Exists(existing => existing != null && existing.code == f.code))
                    continue;
                to.Add((Severity)(int)f.severity, f.code, f.path, f.message);
            }
        }

        internal static AvatarReport ToAvatarReport(OptimizationReport coreReport)
        {
            var report = new AvatarReport { avatarName = coreReport?.avatarName ?? "" };
            if (coreReport?.after != null)
            {
                report.renderers = coreReport.after.renderers;
                report.materials = coreReport.after.materials;
                report.materialSlots = coreReport.after.materialSlots;
                report.vertices = coreReport.after.vertices;
                report.triangles = coreReport.after.triangles;
                report.bones = coreReport.after.bones;
                report.physBones = coreReport.after.physBones;
                report.colliders = coreReport.after.colliders;
                report.textureBytesEstimate = coreReport.after.textureBytesEstimate;
            }
            if (coreReport?.findings != null)
            {
                foreach (var f in coreReport.findings)
                {
                    if (f == null) continue;
                    report.Add((Severity)(int)f.severity, f.code, f.path, f.message);
                }
            }
            return report;
        }
    }
}
