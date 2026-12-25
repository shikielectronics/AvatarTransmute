using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Threading;
using UnityEditor;
using UnityEngine;
using Core = SHIKI.AvatarOptimization;

namespace AvatarTransmute
{
    internal static class AvatarOptimizationMethodAdapter
    {
        private const string AdoStandaloneBuilderType = "SHIKI.ADO.Editor.AdoStandaloneBuilder";
        private const string AdoProfileDataType = "SHIKI.ADO.AdoProfileData";
        private const string AdoOptimizerType = "SHIKI.ADO.AdoAvatarOptimizer";
        private const string AdoMarkerType = "SHIKI.ADO.AdoAppliedMarker";
        private const string NdmfProcessorType = "nadena.dev.ndmf.AvatarProcessor";
        private const string AaoAttributeType = "Anatawa12.AvatarOptimizer.AAOLocalizedAttribute";
        private const string MeshiaType = "Meshia.MeshSimplification.Ndmf.MeshiaMeshSimplifier";

        internal static AvatarOptimizationMethod Normalize(AvatarOptimizationMethod method) =>
            Enum.IsDefined(typeof(AvatarOptimizationMethod), method) ? method : AvatarOptimizationMethod.Legacy;

        internal static bool IsExternal(AvatarOptimizationMethod method)
        {
            method = Normalize(method);
            return method == AvatarOptimizationMethod.Ndmf ||
                   method == AvatarOptimizationMethod.AvatarOptimizer ||
                   method == AvatarOptimizationMethod.Meshia;
        }

        internal static bool IsStandaloneAdoAvailable() =>
            FindType(AdoStandaloneBuilderType) != null && FindType(AdoProfileDataType) != null;

        internal static bool IsStagedStandaloneAdoAvailable()
        {
            var begin = FindStandaloneAdoBeginMethod();
            return begin != null && StandaloneAdoStagedCopy.CanWrap(begin.ReturnType);
        }

        internal static bool IsNdmfAvailable() => FindType(NdmfProcessorType) != null;

        internal static bool IsAvatarOptimizerAvailable() => FindType(AaoAttributeType) != null;

        internal static bool IsMeshiaAvailable() => FindType(MeshiaType) != null;

        internal static List<AvatarOptimizationMethod> AvailableMethods()
        {
            var methods = new List<AvatarOptimizationMethod> { AvatarOptimizationMethod.Legacy };
            if (IsStandaloneAdoAvailable()) methods.Add(AvatarOptimizationMethod.StandaloneAdo);
            if (!IsNdmfAvailable()) return methods;
            methods.Add(AvatarOptimizationMethod.Ndmf);
            if (IsAvatarOptimizerAvailable()) methods.Add(AvatarOptimizationMethod.AvatarOptimizer);
            if (IsMeshiaAvailable()) methods.Add(AvatarOptimizationMethod.Meshia);
            return methods;
        }

        internal static string DisplayName(AvatarOptimizationMethod method) => method switch
        {
            AvatarOptimizationMethod.StandaloneAdo => "Standalone ADO",
            AvatarOptimizationMethod.Ndmf => "NDMF",
            AvatarOptimizationMethod.AvatarOptimizer => "AAO",
            AvatarOptimizationMethod.Meshia => "Meshia",
            _ => "Legacy"
        };

        internal static bool ShouldApplyExternalNdmf(AvatarOptimizationMethod method, bool hasModularAvatar,
            bool hasMeshia, bool hasAvatarOptimizer, bool bakeModularAvatar)
        {
            method = Normalize(method);
            switch (method)
            {
                case AvatarOptimizationMethod.StandaloneAdo:
                    return false;
                case AvatarOptimizationMethod.AvatarOptimizer:
                    return IsNdmfAvailable() && hasAvatarOptimizer &&
                           (!hasModularAvatar || bakeModularAvatar);
                case AvatarOptimizationMethod.Meshia:
                    return IsNdmfAvailable() && hasMeshia &&
                           (!hasModularAvatar || bakeModularAvatar);
                case AvatarOptimizationMethod.Ndmf:
                    return IsNdmfAvailable() && (hasModularAvatar ? bakeModularAvatar : hasMeshia || hasAvatarOptimizer);
                default:
                    return hasModularAvatar ? bakeModularAvatar : hasMeshia || hasAvatarOptimizer;
            }
        }

        internal static List<string> PendingExternalInputs(GameObject avatar)
        {
            var pending = new List<string>();
            if (!avatar) return pending;
            if (ModularAvatarBake.HasModularAvatarComponents(avatar)) pending.Add("Modular Avatar");
            if (ModularAvatarBake.HasMeshiaComponents(avatar)) pending.Add("Meshia");
            if (ModularAvatarBake.HasAvatarOptimizerComponents(avatar)) pending.Add("AAO");
            return pending;
        }

        internal static void SuppressAdoOnWorkingCopy(GameObject root)
        {
            if (!root) return;
            foreach (var component in root.GetComponentsInChildren<Component>(true))
            {
                if (!component) continue;
                string typeName = component.GetType().FullName;
                if (typeName == AdoOptimizerType || typeName == AdoMarkerType)
                    UnityEngine.Object.DestroyImmediate(component);
            }
        }

        internal static void AddMethodFindings(GameObject input, AvatarReport report, AvatarOptimizationMethod method,
            bool externalAlreadyApplied = false)
        {
            if (report == null) return;
            method = Normalize(method);
            if (method == AvatarOptimizationMethod.StandaloneAdo)
            {
                if (!IsStandaloneAdoAvailable())
                {
                    report.Add(Severity.Warning, "NDMF_ANALYSIS_FAILED", "",
                        "Standalone ADO が利用できないため、内蔵オプティマイザで続行しました。");
                    return;
                }
                var pending = PendingExternalInputs(input);
                if (pending.Count > 0)
                    report.Add(Severity.Warning, "NDMF_BAKE_REQUIRED", "",
                        "Standalone ADO は専用の軽量化コピー上でのみ実行されます。入力に未処理の " +
                        string.Join(" / ", pending) +
                        " 設定が残っています。MA衣装を反映した確定コピーを作成・選択してから検証または VRM 出力してください。");
                return;
            }
            if (!IsExternal(method)) return;
            if (!IsNdmfAvailable())
            {
                report.Add(Severity.Warning, "NDMF_ANALYSIS_FAILED", "",
                    "NDMF が利用できないため、選択した外部最適化方式をスキップしました。");
                return;
            }
            var pendingInputs = PendingExternalInputs(input);
            if (pendingInputs.Count > 0)
            {
                report.Add(Severity.Warning, "NDMF_BAKE_REQUIRED", "",
                    "選択した外部最適化方式では未処理の " + string.Join(" / ", pendingInputs) +
                    " 設定が残っています。MA衣装を反映した確定コピーを作成・選択してから検証または VRM 出力してください。");
                return;
            }
            if (!externalAlreadyApplied)
            {
                if (method == AvatarOptimizationMethod.AvatarOptimizer &&
                    !ModularAvatarBake.HasAvatarOptimizerComponents(input))
                    report.Add(Severity.Warning, "NDMF_BAKE_REQUIRED", "",
                        "AAO が選択されていますが、入力に AAO コンポーネントが見つかりません。");
                if (method == AvatarOptimizationMethod.Meshia &&
                    !ModularAvatarBake.HasMeshiaComponents(input))
                    report.Add(Severity.Warning, "NDMF_BAKE_REQUIRED", "",
                        "Meshia が選択されていますが、入力に Meshia コンポーネントが見つかりません。");
            }
        }

        internal static object CreateAdoProfile(OptimizationOptions source)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            var type = FindType(AdoProfileDataType);
            if (type == null)
                throw new InvalidOperationException("SHIKI ADO が見つかりません。パッケージの導入状態を確認してください。");
            var profile = Activator.CreateInstance(type);
            UpdateAdoProfile(profile, source);
            return profile;
        }

        // AdoProfileData は SHIKI.ADO.Runtime にあり AvatarTransmute.Editor から参照できないため、
        // 変換は既存どおりリフレクションで行う。
        internal static void UpdateAdoProfile(object profile, OptimizationOptions source)
        {
            if (profile == null) throw new ArgumentNullException(nameof(profile));
            if (source == null) throw new ArgumentNullException(nameof(source));
            SetField(profile, "removeHiddenObjects", source.removeHiddenObjects);
            SetField(profile, "removeCoveredFaces", source.removeCoveredFaces);
            SetField(profile, "checkCoveredFacesInPoses", source.checkCoveredFacesInPoses);
            SetField(profile, "coverMaxDistance", source.coverMaxDistance);
            SetField(profile, "coverBoundaryRings", source.coverBoundaryRings);
            SetField(profile, "coverProtectMorphVertices", source.coverProtectMorphVertices);
            SetField(profile, "reducePolygons", source.reducePolygons);
            SetField(profile, "decimatePolygons", source.decimatePolygons);
            SetField(profile, "appearanceAwareReduction", source.appearanceAwareReduction);
            SetField(profile, "targetTriangles", source.targetTriangles);
            SetField(profile, "decimateRatio", source.decimateRatio);
            SetField(profile, "decimateTargetTriangles", source.decimateTargetTriangles);
            SetField(profile, "decimateAutoAdjust", source.decimateAutoAdjust);
            SetField(profile, "decimatePerformancePriority", source.decimatePerformancePriority);
            SetField(profile, "decimatePreserveSeams", source.decimatePreserveSeams);
            SetField(profile, "decimationQualityMode", (int)source.decimationQualityMode);
            SetStringList(profile, "decimateDisabledRendererIds", source.decimateDisabledRendererIds);
            SetStringList(profile, "decimateLockedRendererIds", source.decimateLockedRendererIds);
            SetStringList(profile, "decimateAutoManagedRendererIds", source.decimateAutoManagedRendererIds);
            SetField(profile, "defaultMeshProtection", (int)source.defaultMeshProtection);
            SetField(profile, "decimateSelectedOnly", source.decimateSelectedOnly);
            SetStringList(profile, "decimateRendererIds", source.decimateRendererIds);
            SetAppearance(profile, source.appearance);
            SetField(profile, "compactMeshes", source.compactMeshes);
            SetField(profile, "preserveBlendShapesDuringOptimization", source.preserveBlendShapesDuringOptimization);
            SetField(profile, "trimUnusedSkinBones", source.trimUnusedSkinBones);
            SetField(profile, "optimizeBlendShapes", source.optimizeBlendShapes);
            SetField(profile, "freezeConstantBlendShapes", source.freezeConstantBlendShapes);
            SetField(profile, "removeZeroDeltaBlendShapes", source.removeZeroDeltaBlendShapes);
            SetField(profile, "mergeEquivalentBlendShapes", source.mergeEquivalentBlendShapes);
            SetField(profile, "mergeSkinnedMeshes", source.mergeSkinnedMeshes);
            SetField(profile, "smrMergeMaxBoundsVolumeRatio", source.smrMergeMaxBoundsVolumeRatio);
            SetField(profile, "optimizePhysBones", source.optimizePhysBones);
            SetField(profile, "mergeCompatiblePhysBones", source.mergeCompatiblePhysBones);
            SetField(profile, "physBoneMergeMode", (int)source.physBoneMergeMode);
            SetField(profile, "replacePhysBoneEndBones", source.replacePhysBoneEndBones);
            SetField(profile, "deduplicatePhysBoneColliders", source.deduplicatePhysBoneColliders);
            SetField(profile, "boneMergeMode", (int)source.boneMergeMode);
            SetStringList(profile, "selectedBoneMergePaths", source.selectedBoneMergePaths);
            SetField(profile, "boneRemainingRatio", source.boneRemainingRatio);
            SetField(profile, "boneAutoMaxAverageWeight", source.boneAutoMaxAverageWeight);
            SetField(profile, "preserveHumanoidBones", source.preserveHumanoidBones);
            SetField(profile, "autoBoneMergeOutfitOnly", source.autoBoneMergeOutfitOnly);
            SetField(profile, "allowUnsafeBodyBoneMerge", source.allowUnsafeBodyBoneMerge);
            SetField(profile, "preservePhysicsBones", source.preservePhysicsBones);
            SetField(profile, "preserveConstraintBones", source.preserveConstraintBones);
            SetField(profile, "preserveAnimatedBones", source.preserveAnimatedBones);
            SetField(profile, "preserveBranchingBones", source.preserveBranchingBones);
            SetField(profile, "removeMergedBoneTransforms", source.removeMergedBoneTransforms);
            SetField(profile, "conservativeReferenceProtection", source.conservativeReferenceProtection);
            SetField(profile, "resizeTextures", source.resizeTextures);
            SetField(profile, "maxTextureSize", source.maxTextureSize);
            SetField(profile, "optimizeTextures", source.optimizeTextures);
            SetField(profile, "removeUnusedTextureProperties", source.removeUnusedTextureProperties);
            SetField(profile, "simplifySolidAndFlatTextures", source.simplifySolidAndFlatTextures);
            SetField(profile, "deduplicateTextures", source.deduplicateTextures);
            SetField(profile, "cropUnusedTextureUv", source.cropUnusedTextureUv);
            SetField(profile, "targetTextureMemoryMB", source.targetTextureMemoryMB);
            SetField(profile, "optimizeMaterials", source.optimizeMaterials);
            SetField(profile, "mergeEquivalentMaterials", source.mergeEquivalentMaterials);
            SetField(profile, "atlasCompatibleMaterials", source.atlasCompatibleMaterials);
            SetField(profile, "atlasMaxSize", source.atlasMaxSize);
            SetField(profile, "atlasPadding", source.atlasPadding);
            SetField(profile, "clusterPreserveSeams", source.clusterPreserveSeams);
            SetMeshRules(profile, source.meshRules);
            SetStringList(profile, "excludedObjectIds", source.excludedObjectIds);
            SetStringList(profile, "disabledPhysBoneIds", source.disabledPhysBoneIds);
            SetField(profile, "outputFolder", string.IsNullOrWhiteSpace(source.outputFolder)
                ? "Assets/ADO_Generated" : source.outputFolder);
        }

        internal static void UpdateOptimizationOptions(OptimizationOptions target, object profile)
        {
            if (target == null || profile == null) return;
            target.removeHiddenObjects = ReadField(profile, "removeHiddenObjects", target.removeHiddenObjects);
            target.removeCoveredFaces = ReadField(profile, "removeCoveredFaces", target.removeCoveredFaces);
            target.checkCoveredFacesInPoses = ReadField(profile, "checkCoveredFacesInPoses", target.checkCoveredFacesInPoses);
            target.coverMaxDistance = ReadField(profile, "coverMaxDistance", target.coverMaxDistance);
            target.coverBoundaryRings = ReadField(profile, "coverBoundaryRings", target.coverBoundaryRings);
            target.coverProtectMorphVertices = ReadField(profile, "coverProtectMorphVertices", target.coverProtectMorphVertices);
            target.reducePolygons = ReadField(profile, "reducePolygons", target.reducePolygons);
            target.decimatePolygons = ReadField(profile, "decimatePolygons", target.decimatePolygons);
            target.appearanceAwareReduction = ReadField(profile, "appearanceAwareReduction", target.appearanceAwareReduction);
            target.targetTriangles = ReadField(profile, "targetTriangles", target.targetTriangles);
            target.decimateRatio = ReadField(profile, "decimateRatio", target.decimateRatio);
            target.decimateTargetTriangles = ReadField(profile, "decimateTargetTriangles", target.decimateTargetTriangles);
            target.decimateAutoAdjust = ReadField(profile, "decimateAutoAdjust", target.decimateAutoAdjust);
            target.decimatePerformancePriority = ReadField(profile, "decimatePerformancePriority",
                target.decimatePerformancePriority);
            target.decimatePreserveSeams = ReadField(profile, "decimatePreserveSeams", target.decimatePreserveSeams);
            target.decimationQualityMode = (SHIKI.AvatarOptimization.DecimationQualityMode)Clamp(
                ReadField(profile, "decimationQualityMode", (int)target.decimationQualityMode), 0, 2);
            target.decimateDisabledRendererIds = ReadStringList(profile, "decimateDisabledRendererIds",
                target.decimateDisabledRendererIds);
            target.decimateLockedRendererIds = ReadStringList(profile, "decimateLockedRendererIds",
                target.decimateLockedRendererIds);
            target.decimateAutoManagedRendererIds = ReadStringList(profile, "decimateAutoManagedRendererIds",
                target.decimateAutoManagedRendererIds);
            target.defaultMeshProtection = (MeshProtection)Clamp(
                ReadField(profile, "defaultMeshProtection", (int)target.defaultMeshProtection), 0, 2);
            target.decimateSelectedOnly = ReadField(profile, "decimateSelectedOnly", target.decimateSelectedOnly);
            target.decimateRendererIds = ReadStringList(profile, "decimateRendererIds", target.decimateRendererIds);
            target.appearance ??= new AppearanceReductionSettings();
            ReadAppearance(profile, target.appearance);
            target.compactMeshes = ReadField(profile, "compactMeshes", target.compactMeshes);
            target.preserveBlendShapesDuringOptimization = ReadField(profile, "preserveBlendShapesDuringOptimization",
                target.preserveBlendShapesDuringOptimization);
            target.trimUnusedSkinBones = ReadField(profile, "trimUnusedSkinBones", target.trimUnusedSkinBones);
            target.optimizeBlendShapes = ReadField(profile, "optimizeBlendShapes", target.optimizeBlendShapes);
            target.freezeConstantBlendShapes = ReadField(profile, "freezeConstantBlendShapes",
                target.freezeConstantBlendShapes);
            target.removeZeroDeltaBlendShapes = ReadField(profile, "removeZeroDeltaBlendShapes",
                target.removeZeroDeltaBlendShapes);
            target.mergeEquivalentBlendShapes = ReadField(profile, "mergeEquivalentBlendShapes",
                target.mergeEquivalentBlendShapes);
            target.mergeSkinnedMeshes = ReadField(profile, "mergeSkinnedMeshes", target.mergeSkinnedMeshes);
            target.smrMergeMaxBoundsVolumeRatio = ReadField(profile, "smrMergeMaxBoundsVolumeRatio",
                target.smrMergeMaxBoundsVolumeRatio);
            target.optimizePhysBones = ReadField(profile, "optimizePhysBones", target.optimizePhysBones);
            target.mergeCompatiblePhysBones = ReadField(profile, "mergeCompatiblePhysBones",
                target.mergeCompatiblePhysBones);
            target.physBoneMergeMode = (SHIKI.AvatarOptimization.PhysBoneMergeMode)Clamp(
                ReadField(profile, "physBoneMergeMode", (int)target.physBoneMergeMode), 0, 1);
            target.replacePhysBoneEndBones = ReadField(profile, "replacePhysBoneEndBones",
                target.replacePhysBoneEndBones);
            target.deduplicatePhysBoneColliders = ReadField(profile, "deduplicatePhysBoneColliders",
                target.deduplicatePhysBoneColliders);
            target.boneMergeMode = (BoneMergeMode)Clamp(ReadField(profile, "boneMergeMode",
                (int)target.boneMergeMode), 0, 3);
            target.selectedBoneMergePaths = ReadStringList(profile, "selectedBoneMergePaths",
                target.selectedBoneMergePaths);
            target.boneRemainingRatio = ReadField(profile, "boneRemainingRatio", target.boneRemainingRatio);
            target.boneAutoMaxAverageWeight = ReadField(profile, "boneAutoMaxAverageWeight",
                target.boneAutoMaxAverageWeight);
            target.preserveHumanoidBones = ReadField(profile, "preserveHumanoidBones", target.preserveHumanoidBones);
            target.autoBoneMergeOutfitOnly = ReadField(profile, "autoBoneMergeOutfitOnly",
                target.autoBoneMergeOutfitOnly);
            target.allowUnsafeBodyBoneMerge = ReadField(profile, "allowUnsafeBodyBoneMerge",
                target.allowUnsafeBodyBoneMerge);
            target.preservePhysicsBones = ReadField(profile, "preservePhysicsBones", target.preservePhysicsBones);
            target.preserveConstraintBones = ReadField(profile, "preserveConstraintBones",
                target.preserveConstraintBones);
            target.preserveAnimatedBones = ReadField(profile, "preserveAnimatedBones", target.preserveAnimatedBones);
            target.preserveBranchingBones = ReadField(profile, "preserveBranchingBones",
                target.preserveBranchingBones);
            target.removeMergedBoneTransforms = ReadField(profile, "removeMergedBoneTransforms",
                target.removeMergedBoneTransforms);
            target.conservativeReferenceProtection = ReadField(profile, "conservativeReferenceProtection",
                target.conservativeReferenceProtection);
            target.resizeTextures = ReadField(profile, "resizeTextures", target.resizeTextures);
            target.maxTextureSize = ReadField(profile, "maxTextureSize", target.maxTextureSize);
            target.optimizeTextures = ReadField(profile, "optimizeTextures", target.optimizeTextures);
            target.removeUnusedTextureProperties = ReadField(profile, "removeUnusedTextureProperties",
                target.removeUnusedTextureProperties);
            target.simplifySolidAndFlatTextures = ReadField(profile, "simplifySolidAndFlatTextures",
                target.simplifySolidAndFlatTextures);
            target.deduplicateTextures = ReadField(profile, "deduplicateTextures", target.deduplicateTextures);
            target.cropUnusedTextureUv = ReadField(profile, "cropUnusedTextureUv", target.cropUnusedTextureUv);
            target.targetTextureMemoryMB = ReadField(profile, "targetTextureMemoryMB", target.targetTextureMemoryMB);
            target.optimizeMaterials = ReadField(profile, "optimizeMaterials", target.optimizeMaterials);
            target.mergeEquivalentMaterials = ReadField(profile, "mergeEquivalentMaterials",
                target.mergeEquivalentMaterials);
            target.atlasCompatibleMaterials = ReadField(profile, "atlasCompatibleMaterials",
                target.atlasCompatibleMaterials);
            target.atlasMaxSize = ReadField(profile, "atlasMaxSize", target.atlasMaxSize);
            target.atlasPadding = ReadField(profile, "atlasPadding", target.atlasPadding);
            target.clusterPreserveSeams = ReadField(profile, "clusterPreserveSeams", target.clusterPreserveSeams);
            target.meshRules ??= new List<MeshRule>();
            ReadMeshRules(profile, target.meshRules);
            target.excludedObjectIds = ReadStringList(profile, "excludedObjectIds", target.excludedObjectIds);
            target.disabledPhysBoneIds = ReadStringList(profile, "disabledPhysBoneIds", target.disabledPhysBoneIds);
            var outputFolder = ReadField(profile, "outputFolder", target.outputFolder);
            if (!string.IsNullOrEmpty(outputFolder)) target.outputFolder = outputFolder;
        }

        private static int Clamp(int value, int min, int max) => value < min ? min : value > max ? max : value;

        private static void SetStringList(object target, string name, IEnumerable<string> values)
        {
            var field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.Public);
            if (field == null || field.FieldType != typeof(List<string>)) return;
            var list = new List<string>();
            if (values != null)
                foreach (var value in values)
                    if (value != null) list.Add(value);
            field.SetValue(target, list);
        }

        private static List<string> ReadStringList(object target, string name, List<string> fallback)
        {
            if (!(ReadField(target, name) is System.Collections.IEnumerable values)) return fallback;
            var list = new List<string>();
            foreach (var value in values)
                if (value is string text) list.Add(text);
            return list;
        }

        private static void SetAppearance(object profile, AppearanceReductionSettings settings)
        {
            var field = profile.GetType().GetField("appearance", BindingFlags.Instance | BindingFlags.Public);
            if (field == null || settings == null) return;
            var value = Activator.CreateInstance(field.FieldType);
            SetField(value, "maxSurfaceError", settings.maxSurfaceError);
            SetField(value, "maxDeformationError", settings.maxDeformationError);
            SetField(value, "maxUvError", settings.maxUvError);
            SetField(value, "maxNormalAngle", settings.maxNormalAngle);
            SetField(value, "samplesPerMesh", settings.samplesPerMesh);
            field.SetValue(profile, value);
        }

        private static void ReadAppearance(object profile, AppearanceReductionSettings target)
        {
            var source = ReadField(profile, "appearance");
            if (source == null) return;
            target.maxSurfaceError = ReadField(source, "maxSurfaceError", target.maxSurfaceError);
            target.maxDeformationError = ReadField(source, "maxDeformationError", target.maxDeformationError);
            target.maxUvError = ReadField(source, "maxUvError", target.maxUvError);
            target.maxNormalAngle = ReadField(source, "maxNormalAngle", target.maxNormalAngle);
            target.samplesPerMesh = ReadField(source, "samplesPerMesh", target.samplesPerMesh);
        }

        private static void SetMeshRules(object profile, List<MeshRule> rules)
        {
            var field = profile.GetType().GetField("meshRules", BindingFlags.Instance | BindingFlags.Public);
            if (field == null || !field.FieldType.IsGenericType) return;
            var elementType = field.FieldType.GetGenericArguments()[0];
            var list = (System.Collections.IList)Activator.CreateInstance(field.FieldType);
            if (rules != null)
                foreach (var rule in rules)
                {
                    if (rule == null) continue;
                    var item = Activator.CreateInstance(elementType);
                    SetField(item, "rendererId", rule.rendererId ?? "");
                    SetField(item, "useCustomProtection", rule.useCustomProtection);
                    SetField(item, "protection", (int)rule.clusterProtection);
                    SetField(item, "occlusionRole", (int)rule.occlusionRole);
                    SetField(item, "coverUseCurrentMorphPose", rule.coverUseCurrentMorphPose);
                    SetField(item, "coverTightFit", rule.coverTightFit);
                    SetStringList(item, "coverFixedBlendShapes", rule.coverFixedBlendShapes);
                    SetField(item, "triangleRatio", rule.triangleRatio);
                    SetField(item, "maxEdgeLength", rule.maxEdgeLength);
                    SetField(item, "useCustomDecimateRatio", rule.useCustomDecimateRatio);
                    SetField(item, "decimateRatio", rule.decimateRatio);
                    SetField(item, "useTargetTriangles", rule.useTargetTriangles);
                    SetField(item, "targetTriangles", rule.targetTriangles);
                    SetField(item, "removeInsideBox", rule.removeInsideBox);
                    SetField(item, "localRemovalBox", rule.localRemovalBox);
                    SetRemovalBoxes(item, rule.removalBoxes);
                    SetField(item, "protectBlendShapes", rule.protectBlendShapes);
                    list.Add(item);
                }
            field.SetValue(profile, list);
        }

        private static void ReadMeshRules(object profile, List<MeshRule> target)
        {
            if (!(ReadField(profile, "meshRules") is System.Collections.IEnumerable rules)) return;
            target.Clear();
            foreach (var item in rules)
            {
                if (item == null) continue;
                var rule = new MeshRule
                {
                    rendererId = ReadField(item, "rendererId", ""),
                    useCustomProtection = ReadField(item, "useCustomProtection", false),
                    clusterProtection = (MeshProtection)Clamp(ReadField(item, "protection", 0), 0, 2),
                    occlusionRole = (OcclusionRole)Clamp(ReadField(item, "occlusionRole", 0), 0, 3),
                    coverUseCurrentMorphPose = ReadField(item, "coverUseCurrentMorphPose", false),
                    coverTightFit = ReadField(item, "coverTightFit", false),
                    coverFixedBlendShapes = ReadStringList(item, "coverFixedBlendShapes", new List<string>()),
                    triangleRatio = ReadField(item, "triangleRatio", 1f),
                    maxEdgeLength = ReadField(item, "maxEdgeLength", 0.005f),
                    useCustomDecimateRatio = ReadField(item, "useCustomDecimateRatio", false),
                    decimateRatio = ReadField(item, "decimateRatio", 0.7f),
                    useTargetTriangles = ReadField(item, "useTargetTriangles", false),
                    targetTriangles = ReadField(item, "targetTriangles", 0),
                    removeInsideBox = ReadField(item, "removeInsideBox", false),
                    localRemovalBox = ReadField(item, "localRemovalBox", new Bounds(Vector3.zero, Vector3.one * 0.1f)),
                    protectBlendShapes = ReadField(item, "protectBlendShapes", true)
                };
                ReadRemovalBoxes(item, rule);
                target.Add(rule);
            }
        }

        private static void SetRemovalBoxes(object rule, IEnumerable<RemovalBoxRule> boxes)
        {
            var field = rule.GetType().GetField("removalBoxes", BindingFlags.Instance | BindingFlags.Public);
            if (field == null || !field.FieldType.IsGenericType) return;
            var elementType = field.FieldType.GetGenericArguments()[0];
            var list = (System.Collections.IList)Activator.CreateInstance(field.FieldType);
            if (boxes != null)
                foreach (var box in boxes)
                {
                    if (box == null) continue;
                    var item = Activator.CreateInstance(elementType);
                    SetField(item, "name", box.name ?? "");
                    SetField(item, "enabled", box.enabled);
                    SetField(item, "bounds", box.bounds);
                    list.Add(item);
                }
            field.SetValue(rule, list);
        }

        private static void ReadRemovalBoxes(object source, MeshRule rule)
        {
            if (!(ReadField(source, "removalBoxes") is System.Collections.IEnumerable boxes)) return;
            rule.removalBoxes = new List<RemovalBoxRule>();
            foreach (var box in boxes)
            {
                if (box == null) continue;
                rule.removalBoxes.Add(new RemovalBoxRule
                {
                    name = ReadField(box, "name", ""),
                    enabled = ReadField(box, "enabled", true),
                    bounds = ReadField(box, "bounds", new Bounds(Vector3.zero, Vector3.one * 0.1f))
                });
            }
        }

        internal static OptimizationResult RunStandaloneAdoCopy(GameObject source, OptimizationOptions options,
            CancellationToken cancellationToken)
        {
            if (!source) throw new ArgumentNullException(nameof(source));
            if (options == null) throw new ArgumentNullException(nameof(options));
            cancellationToken.ThrowIfCancellationRequested();
            var builder = FindType(AdoStandaloneBuilderType);
            var profileType = FindType(AdoProfileDataType);
            if (builder == null || profileType == null)
                throw new InvalidOperationException("SHIKI ADO が見つかりません。パッケージの導入状態を確認してください。");

            var build = builder.GetMethods(BindingFlags.Public | BindingFlags.Static)
                .FirstOrDefault(method => method.Name == "BuildCopy" && method.GetParameters().Length >= 3 &&
                    method.GetParameters()[0].ParameterType == typeof(GameObject) &&
                    method.GetParameters()[1].ParameterType == profileType);
            if (build == null)
                throw new InvalidOperationException("Standalone ADO のコピー作成 API が見つかりません。");

            var parameters = build.GetParameters();
            var arguments = new object[parameters.Length];
            arguments[0] = source;
            arguments[1] = CreateAdoProfile(options);
            if (arguments.Length > 4 && parameters[4].ParameterType == typeof(CancellationToken))
                arguments[4] = cancellationToken;
            var coreReport = Invoke(build, arguments);
            cancellationToken.ThrowIfCancellationRequested();

            var copy = arguments.Length > 2 ? arguments[2] as GameObject : null;
            var prefabPath = arguments.Length > 3 ? arguments[3] as string : null;
            if (!copy || string.IsNullOrEmpty(prefabPath))
                throw new InvalidOperationException("Standalone ADO が有効な軽量化コピーを返しませんでした。");

            var result = new OptimizationResult
            {
                avatar = copy,
                prefabPath = prefabPath,
                reportPath = System.IO.Path.GetDirectoryName(prefabPath)?.Replace('\\', '/') + "/ado_report.json",
                before = AvatarAnalyzer.Analyze(source)
            };
            result.after = coreReport is Core.OptimizationReport report
                ? AvatarTransmuteOptimizationAdapter.ToAvatarReport(report)
                : AvatarAnalyzer.Analyze(copy);
            return result;
        }

        internal static StandaloneAdoStagedCopy BeginStandaloneAdoCopy(GameObject source,
            OptimizationOptions options, CancellationToken cancellationToken)
        {
            if (!source) throw new ArgumentNullException(nameof(source));
            if (options == null) throw new ArgumentNullException(nameof(options));
            cancellationToken.ThrowIfCancellationRequested();
            var begin = FindStandaloneAdoBeginMethod();
            if (begin == null || !StandaloneAdoStagedCopy.CanWrap(begin.ReturnType)) return null;

            var parameters = begin.GetParameters();
            var arguments = new object[parameters.Length];
            arguments[0] = source;
            arguments[1] = CreateAdoProfile(options);
            arguments[2] = cancellationToken;
            for (int i = 3; i < arguments.Length; i++)
                arguments[i] = parameters[i].HasDefaultValue ? parameters[i].DefaultValue : Type.Missing;
            var operation = Invoke(begin, arguments);
            if (operation == null) return null;
            try { return new StandaloneAdoStagedCopy(operation); }
            catch
            {
                if (operation is IDisposable disposable) disposable.Dispose();
                throw;
            }
        }

        internal sealed class StandaloneAdoStagedCopy : IDisposable
        {
            private readonly object operation;
            private readonly MethodInfo poll, cancel;
            private readonly PropertyInfo progress, isCompleted, isCanceled, isFaulted, error,
                optimizedCopy, prefabPath, report;
            private readonly IDisposable disposable;
            private readonly Func<double> now;
            private const int MaxPollFailures = 600;
            private const double ForcedDisposeIntervalSeconds = 1.0;
            private bool disposeRequested;
            private bool abandonedWhileRunning;
            private bool updateHooked;
            private bool finalized;
            private bool pollExceptionLogged;
            private bool forcedCleanup;
            private bool forcedDisposeExceptionLogged;
            private double nextForcedDispose;
            private int pollFailures;

            internal StandaloneAdoStagedCopy(object operation, Func<double> timeProvider = null)
            {
                this.operation = operation;
                now = timeProvider ?? (() => EditorApplication.timeSinceStartup);
                if (!CanWrap(operation.GetType()))
                    throw new InvalidOperationException("Standalone ADO のステージ API に対応していません。");
                var type = operation.GetType();
                poll = type.GetMethod("Poll", Type.EmptyTypes);
                cancel = type.GetMethod("Cancel", Type.EmptyTypes);
                progress = type.GetProperty("Progress");
                isCompleted = type.GetProperty("IsCompleted");
                isCanceled = type.GetProperty("IsCanceled");
                isFaulted = type.GetProperty("IsFaulted");
                error = type.GetProperty("Error");
                optimizedCopy = type.GetProperty("OptimizedCopy");
                prefabPath = type.GetProperty("PrefabPath");
                report = type.GetProperty("Report");
                disposable = operation as IDisposable;
            }

            internal static bool CanWrap(Type type) =>
                type != null &&
                typeof(IDisposable).IsAssignableFrom(type) &&
                HasMethod(type, "Poll", typeof(bool)) &&
                HasMethod(type, "Cancel", typeof(void)) &&
                HasProperty(type, "Progress", typeof(float)) &&
                HasProperty(type, "IsCompleted", typeof(bool)) &&
                HasProperty(type, "IsCanceled", typeof(bool)) &&
                HasProperty(type, "IsFaulted", typeof(bool)) &&
                HasProperty(type, "Error", typeof(Exception)) &&
                HasProperty(type, "OptimizedCopy", typeof(GameObject)) &&
                HasProperty(type, "PrefabPath", typeof(string)) &&
                type.GetProperty("Report") != null;

            internal bool Poll() => (bool)InvokeInstance(poll);
            internal void Cancel() => InvokeInstance(cancel);
            internal float Progress => (float)Read(progress);
            internal bool IsCompleted => (bool)Read(isCompleted);
            internal bool IsCanceled => (bool)Read(isCanceled);
            internal bool IsFaulted => (bool)Read(isFaulted);
            internal Exception Error => Read(error) as Exception;
            internal GameObject OptimizedCopy => Read(optimizedCopy) as GameObject;
            internal string PrefabPath => Read(prefabPath) as string;
            internal object Report => Read(report);
            internal bool IsFinished => IsCompleted || IsCanceled || IsFaulted;

            public void Dispose()
            {
                if (finalized) return;
                if (!disposeRequested)
                {
                    disposeRequested = true;
                    abandonedWhileRunning = !IsFinished;
                    if (abandonedWhileRunning)
                    {
                        try { Cancel(); }
                        catch (Exception e) { Debug.LogException(e); }
                        // Tell the ADO operation to release its working copy when
                        // the running step ends; Dispose may return immediately.
                        try { disposable?.Dispose(); }
                        catch (Exception e) { Debug.LogException(e); }
                    }
                }
                if (IsFinished)
                {
                    FinalizeDisposal();
                    return;
                }
                if (!updateHooked)
                {
                    updateHooked = true;
                    EditorApplication.update -= Pump;
                    EditorApplication.update += Pump;
                }
                Pump();
            }

            // The staged ADO operation only finishes cleanup after one more Poll.
            // Keep polling without an external owner so abandoning a running
            // operation cannot leave its working copy or generated assets behind.
            // A failing Poll can be transient while the operation's Dispose is
            // still pending, so keep the update subscription until the operation
            // reaches a terminal state; only repeated failures force local cleanup.
            internal void Pump()
            {
                if (finalized) { Unhook(); return; }
                if (forcedCleanup)
                {
                    if (now() < nextForcedDispose) return;
                    nextForcedDispose = now() + ForcedDisposeIntervalSeconds;
                    try
                    {
                        disposable?.Dispose();
                        if (IsFinished) FinalizeDisposal(true);
                    }
                    catch (Exception e)
                    {
                        if (!forcedDisposeExceptionLogged)
                        {
                            forcedDisposeExceptionLogged = true;
                            Debug.LogException(e);
                        }
                    }
                    return;
                }
                try
                {
                    if (IsFinished) { FinalizeDisposal(); return; }
                    Poll();
                    if (IsFinished) { FinalizeDisposal(); return; }
                    pollFailures = 0;
                }
                catch (Exception e)
                {
                    pollFailures++;
                    if (!pollExceptionLogged)
                    {
                        pollExceptionLogged = true;
                        Debug.LogException(e);
                    }
                    if (pollFailures >= MaxPollFailures)
                    {
                        Debug.LogWarning("Standalone ADO のポーリングで例外が " + MaxPollFailures +
                            " 回連続したため、作業コピーと生成フォルダを強制的に破棄しました。");
                        forcedCleanup = true;
                        nextForcedDispose = now() + ForcedDisposeIntervalSeconds;
                        CleanupLocal(true);
                    }
                }
            }

            private void FinalizeDisposal(bool forceCleanup = false)
            {
                if (finalized) return;
                finalized = true;
                Unhook();
                CleanupLocal(forceCleanup);
            }

            private void CleanupLocal(bool forceCleanup)
            {
                try { disposable?.Dispose(); }
                catch (Exception e) { Debug.LogException(e); }
                if (!abandonedWhileRunning && !forceCleanup) return;
                try
                {
                    var copy = OptimizedCopy;
                    if (copy) UnityEngine.Object.DestroyImmediate(copy);
                }
                catch (Exception e) { Debug.LogException(e); }
                try
                {
                    string prefab = PrefabPath;
                    string folder = string.IsNullOrEmpty(prefab) ? null :
                        System.IO.Path.GetDirectoryName(prefab)?.Replace('\\', '/');
                    if (!string.IsNullOrEmpty(folder) && AssetDatabase.IsValidFolder(folder))
                        AssetDatabase.DeleteAsset(folder);
                }
                catch (Exception e) { Debug.LogException(e); }
            }

            private void Unhook()
            {
                if (!updateHooked) return;
                updateHooked = false;
                EditorApplication.update -= Pump;
            }

            private object InvokeInstance(MethodInfo method)
            {
                try { return method.Invoke(operation, null); }
                catch (TargetInvocationException e) when (e.InnerException != null)
                {
                    ExceptionDispatchInfo.Capture(e.InnerException).Throw();
                    throw;
                }
            }

            private object Read(PropertyInfo property)
            {
                try { return property.GetValue(operation, null); }
                catch (TargetInvocationException e) when (e.InnerException != null)
                {
                    ExceptionDispatchInfo.Capture(e.InnerException).Throw();
                    throw;
                }
            }
        }

        private static MethodInfo FindStandaloneAdoBeginMethod()
        {
            var builder = FindType(AdoStandaloneBuilderType);
            var profileType = FindType(AdoProfileDataType);
            if (builder == null || profileType == null) return null;
            return builder.GetMethods(BindingFlags.Public | BindingFlags.Static)
                .FirstOrDefault(method => method.Name == "BeginBuildCopy" &&
                    method.GetParameters().Length >= 3 &&
                    method.GetParameters()[0].ParameterType == typeof(GameObject) &&
                    method.GetParameters()[1].ParameterType == profileType &&
                    method.GetParameters()[2].ParameterType == typeof(CancellationToken));
        }

        private static bool HasMethod(Type type, string name, Type returnType)
        {
            var method = type.GetMethod(name, BindingFlags.Public | BindingFlags.Instance, null,
                Type.EmptyTypes, null);
            return method != null && method.ReturnType == returnType;
        }

        private static bool HasProperty(Type type, string name, Type propertyType)
        {
            var property = type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
            return property != null && property.PropertyType == propertyType;
        }

        private static void SetField(object target, string name, object value)
        {
            var field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.Public);
            if (field == null || value == null || !field.FieldType.IsInstanceOfType(value)) return;
            field.SetValue(target, value);
        }

        private static object ReadField(object target, string name)
        {
            return target?.GetType().GetField(name, BindingFlags.Instance | BindingFlags.Public)
                ?.GetValue(target);
        }

        private static T ReadField<T>(object target, string name, T fallback)
        {
            return ReadField(target, name) is T value ? value : fallback;
        }

        private static readonly Dictionary<string, Type> TypeCache =
            new Dictionary<string, Type>(StringComparer.Ordinal);

        private static Type FindType(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            if (TypeCache.TryGetValue(name, out var cached)) return cached;
            Type resolved = null;
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                resolved = assembly.GetType(name, false);
                if (resolved != null) break;
            }
            TypeCache[name] = resolved;
            return resolved;
        }

        private static object Invoke(MethodInfo method, object[] arguments)
        {
            try { return method.Invoke(null, arguments); }
            catch (TargetInvocationException e) when (e.InnerException != null)
            {
                ExceptionDispatchInfo.Capture(e.InnerException).Throw();
                throw;
            }
        }
    }
}
