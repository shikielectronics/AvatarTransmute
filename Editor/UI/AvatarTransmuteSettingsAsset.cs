using System;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace AvatarTransmute
{
    /// <summary>
    /// Avatar Transmute の設定を手動で受け渡すためのアセット。
    /// 相対Hierarchy IDを使うため、同じ構造のアバターへ設定を移せる。
    /// </summary>
    public sealed class AvatarTransmuteSettingsAsset : ScriptableObject
    {
        private const string CurrentFormatVersion = "1";
        [SerializeField] private string formatVersion = CurrentFormatVersion;
        [SerializeField] private string sourceAvatarName = "";
        [SerializeField] private string hierarchySignature = "";
        [SerializeField] private OptimizationOptions optimization = new OptimizationOptions();
        [SerializeField] private VrmExportOptions exportOptions = new VrmExportOptions();
        [SerializeField] private VrmAssignmentPanel assignmentPanel = new VrmAssignmentPanel();

        internal string SourceAvatarName => sourceAvatarName;
        internal string HierarchySignature => hierarchySignature;

        internal void Capture(GameObject avatar, OptimizationOptions sourceOptimization, VrmExportOptions sourceExport, VrmAssignmentPanel sourceAssignment = null)
        {
            formatVersion = CurrentFormatVersion;
            sourceAvatarName = avatar ? avatar.name : "";
            hierarchySignature = AvatarSettingsProfiles.HierarchySignature(avatar);
            AvatarSettingsProfiles.Clone(sourceOptimization, sourceExport, sourceAssignment ?? new VrmAssignmentPanel(),
                out optimization, out exportOptions, out assignmentPanel);
        }

        internal void CopyTo(out OptimizationOptions copiedOptimization, out VrmExportOptions copiedExport, out VrmAssignmentPanel copiedAssignment)
        {
            // Beta 1以前のアセットで未設定なら現行v1として扱う。将来の未知形式は無理に読み込まない。
            var version = string.IsNullOrWhiteSpace(formatVersion) ? CurrentFormatVersion : formatVersion;
            if (!string.Equals(version, CurrentFormatVersion, StringComparison.Ordinal))
                throw new InvalidOperationException(Localizer.Format("ui.state.unsupportedFormat", version, CurrentFormatVersion));
            AvatarSettingsProfiles.Clone(optimization, exportOptions, assignmentPanel ?? new VrmAssignmentPanel(),
                out copiedOptimization, out copiedExport, out copiedAssignment);
        }
    }

    internal static class AvatarSettingsProfiles
    {
        internal static void Clone(OptimizationOptions optimization, VrmExportOptions exportOptions,
            out OptimizationOptions copiedOptimization, out VrmExportOptions copiedExport)
        {
            Clone(optimization, exportOptions, new VrmAssignmentPanel(), out copiedOptimization, out copiedExport, out _);
        }

        internal static void Clone(OptimizationOptions optimization, VrmExportOptions exportOptions, VrmAssignmentPanel assignmentPanel,
            out OptimizationOptions copiedOptimization, out VrmExportOptions copiedExport, out VrmAssignmentPanel copiedAssignment)
        {
            copiedOptimization = new OptimizationOptions();
            copiedExport = new VrmExportOptions();
            copiedAssignment = new VrmAssignmentPanel();
            EditorUtility.CopySerializedManagedFieldsOnly(optimization ?? new OptimizationOptions(), copiedOptimization);
            EditorUtility.CopySerializedManagedFieldsOnly(exportOptions ?? new VrmExportOptions(), copiedExport);
            EditorUtility.CopySerializedManagedFieldsOnly(assignmentPanel ?? new VrmAssignmentPanel(), copiedAssignment);
            Normalize(copiedOptimization, copiedExport);
        }

        internal static string HierarchySignature(GameObject avatar)
        {
            if (!avatar) return "";
            var text = new StringBuilder(4096);
            foreach (var transform in avatar.GetComponentsInChildren<Transform>(true))
            {
                text.Append(AvatarIds.Of(avatar.transform, transform)).Append('|').Append(transform.name).Append('|');
                foreach (var component in transform.GetComponents<Component>().Where(c => c))
                    text.Append(component.GetType().FullName).Append(',');
                var renderer = transform.GetComponent<Renderer>();
                var mesh = renderer ? AvatarAnalyzer.MeshOf(renderer) : null;
                if (mesh)
                {
                    text.Append("mesh:").Append(mesh.subMeshCount).Append(':').Append(mesh.blendShapeCount).Append(':');
                    for (int i = 0; i < mesh.blendShapeCount; i++) text.Append(mesh.GetBlendShapeName(i)).Append(';');
                }
                text.Append('\n');
            }
            return Hash128.Compute(text.ToString()).ToString();
        }

        internal static void RemapMaterialRulesToAvatar(GameObject avatar, VrmExportOptions exportOptions)
        {
            if (!avatar || exportOptions == null || exportOptions.materialRules == null) return;
            var materials = avatar.GetComponentsInChildren<Renderer>(true)
                .Where(r => r.enabled && r.gameObject.activeInHierarchy)
                .SelectMany(r => r.sharedMaterials).Where(m => m).Distinct().ToArray();
            foreach (var rule in exportOptions.materialRules.Where(r => r != null))
            {
                if (rule.material && materials.Contains(rule.material)) continue;
                string wanted = NormalizeMaterialName(rule.material ? rule.material.name : "");
                if (string.IsNullOrEmpty(wanted)) continue;
                var exact = materials.Where(m => NormalizeMaterialName(m.name) == wanted).ToArray();
                if (exact.Length == 1) rule.material = exact[0];
            }
            exportOptions.materialRules.RemoveAll(r => r == null || !r.material);
        }

        private static string NormalizeMaterialName(string value)
        {
            value = (value ?? "").Trim();
            bool changed;
            do
            {
                changed = false;
                foreach (var suffix in new[] { "_Transmute" })
                {
                    if (!value.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) continue;
                    value = value.Substring(0, value.Length - suffix.Length);
                    changed = true;
                }
            } while (changed);
            return value;
        }

        internal static void ResetObjectReferences(OptimizationOptions optimization, VrmExportOptions exportOptions)
        {
            // Global choices are transferable; sibling-index references are not when a build changes hierarchy.
            optimization.meshRules.Clear();
            optimization.decimateRendererIds.Clear();
            optimization.decimateDisabledRendererIds.Clear();
            optimization.decimateLockedRendererIds.Clear();
            optimization.decimateAutoManagedRendererIds.Clear();
            optimization.excludedObjectIds.Clear();
            optimization.disabledPhysBoneIds.Clear();
            optimization.selectedBoneMergePaths?.Clear();
            exportOptions.expressions.Clear(); exportOptions.expressionMaterials.Clear();
            exportOptions.blendShapeBakeRules.Clear();
            exportOptions.springCollisions.Clear(); exportOptions.manualSprings.Clear();
            exportOptions.manualMaterialMergeGroups.Clear(); exportOptions.materialMergeAutoExclusions.Clear();
        }

        internal static void Normalize(OptimizationOptions optimization, VrmExportOptions exportOptions)
        {
            if (optimization == null || exportOptions == null) return;
            exportOptions.ApplyFixedMaterialLightingPolicy();
            ExpressionAssignmentStatus.NormalizeLists(exportOptions);
            if (optimization.appearance == null) optimization.appearance = new AppearanceReductionSettings();
            if (optimization.targetPlatform == TargetPlatform.Cluster || exportOptions.targetPlatform == TargetPlatform.Cluster) optimization.clusterVrmVersion = exportOptions.vrmVersion;
            if (optimization.meshRules == null) optimization.meshRules = new System.Collections.Generic.List<MeshRule>();
            if (optimization.decimateRendererIds == null) optimization.decimateRendererIds = new System.Collections.Generic.List<string>();
            if (optimization.decimateDisabledRendererIds == null) optimization.decimateDisabledRendererIds = new System.Collections.Generic.List<string>();
            if (optimization.decimateLockedRendererIds == null) optimization.decimateLockedRendererIds = new System.Collections.Generic.List<string>();
            if (optimization.decimateAutoManagedRendererIds == null) optimization.decimateAutoManagedRendererIds = new System.Collections.Generic.List<string>();
            if (optimization.decimateTargetTriangles < 1 || optimization.decimateTargetTriangles > 2000000)
                optimization.decimateTargetTriangles = 70000;
            if (optimization.excludedObjectIds == null) optimization.excludedObjectIds = new System.Collections.Generic.List<string>();
            if (optimization.disabledPhysBoneIds == null) optimization.disabledPhysBoneIds = new System.Collections.Generic.List<string>();
            if (optimization.boneRemainingRatio < 0.1f || optimization.boneRemainingRatio > 1f || float.IsNaN(optimization.boneRemainingRatio) || float.IsInfinity(optimization.boneRemainingRatio)) optimization.boneRemainingRatio = 0.75f;
            if (optimization.boneAutoMaxAverageWeight < 0.001f || optimization.boneAutoMaxAverageWeight > 0.5f || float.IsNaN(optimization.boneAutoMaxAverageWeight) || float.IsInfinity(optimization.boneAutoMaxAverageWeight)) optimization.boneAutoMaxAverageWeight = 0.12f;
            optimization.meshRules.RemoveAll(rule => rule == null);
            foreach (var rule in optimization.meshRules.Where(r => r != null))
            {
                // Beta 9以前のKeep/Reduce指定は個別上書きとして維持する。
                if (!rule.useCustomProtection && rule.clusterProtection != MeshProtection.Auto) rule.useCustomProtection = true;
                if (rule.coverFixedBlendShapes == null) rule.coverFixedBlendShapes = new System.Collections.Generic.List<string>();
                if (rule.removalBoxes == null) rule.removalBoxes = new System.Collections.Generic.List<RemovalBoxRule>();
                rule.removalBoxes.RemoveAll(box => box == null);
                if (rule.removeInsideBox && rule.removalBoxes.Count == 0)
                    rule.removalBoxes.Add(new RemovalBoxRule { name = "除去範囲 1", bounds = rule.localRemovalBox });
                if (rule.decimateRatio < 0.01f || rule.decimateRatio > 1f || float.IsNaN(rule.decimateRatio) || float.IsInfinity(rule.decimateRatio))
                    rule.decimateRatio = optimization.decimateRatio >= 0.01f && optimization.decimateRatio <= 1f ? optimization.decimateRatio : 0.7f;
            }

            if (exportOptions.expressionSettings == null) exportOptions.expressionSettings = new System.Collections.Generic.List<ExpressionSettings>();
            if (exportOptions.materialRules == null) exportOptions.materialRules = new System.Collections.Generic.List<MaterialConversionRule>();
            exportOptions.hairCutoff = MaterialAlphaPolicy.NormalizeCutoff(exportOptions.hairCutoff);
            foreach (var materialRule in exportOptions.materialRules.Where(r => r != null))
                materialRule.cutoff = MaterialAlphaPolicy.NormalizeCutoff(materialRule.cutoff);
            bool missingVrm0MergeSettings = exportOptions.vrm0SpringMergeMaxRootsPerGroup < 2 || exportOptions.vrm0SpringMergeMaxRootsPerGroup > 128;
            if (missingVrm0MergeSettings)
            {
                exportOptions.vrm0SpringMergeMaxRootsPerGroup = 32;
                exportOptions.vrm0SpringMergeMode = Vrm0SpringMergeMode.Balanced;
            }
            bool missingVrm1MergeSettings = exportOptions.vrm1SpringMergeMaxJointsPerSpring < 2 || exportOptions.vrm1SpringMergeMaxJointsPerSpring > 256;
            if (missingVrm1MergeSettings)
            {
                exportOptions.vrm1SpringMergeMaxJointsPerSpring = 64;
                exportOptions.vrm1SpringMergeMode = Vrm1SpringMergeMode.Balanced;
            }
            if (exportOptions.springCollisions == null) exportOptions.springCollisions = new System.Collections.Generic.List<SpringCollisionBinding>();
            if (exportOptions.manualSprings == null) exportOptions.manualSprings = new System.Collections.Generic.List<ManualSpringBinding>();
            if ((int)exportOptions.springConversionMode != 0) exportOptions.stiffnessScale = 2f;
            exportOptions.springConversionMode = SpringConversionMode.Stable;
            exportOptions.lilToonColorMode = LilToonColorMode.PreserveShadeColor;
            exportOptions.bakeLilToonColors = true;
            if (exportOptions.expressionMaterials == null) exportOptions.expressionMaterials = new System.Collections.Generic.List<ExpressionMaterialBinding>();
            if (exportOptions.expressions == null) exportOptions.expressions = new System.Collections.Generic.List<ExpressionBinding>();
            if (exportOptions.blendShapeBakeRules == null) exportOptions.blendShapeBakeRules = new System.Collections.Generic.List<BlendShapeBakeRule>();
            if (exportOptions.manualMaterialMergeGroups == null) exportOptions.manualMaterialMergeGroups = new System.Collections.Generic.List<ManualMaterialMergeGroup>();
            foreach (var group in exportOptions.manualMaterialMergeGroups.Where(g => g != null))
            {
                if (group.subMeshes == null) group.subMeshes = new System.Collections.Generic.List<int>();
                group.subMeshes = group.subMeshes.Where(i => i >= 0).Distinct().OrderBy(i => i).ToList();
                if (string.IsNullOrWhiteSpace(group.name)) group.name = "手動グループ";
            }
            if (exportOptions.materialMergeAutoExclusions == null) exportOptions.materialMergeAutoExclusions = new System.Collections.Generic.List<MaterialMergeAutoExclusion>();
            foreach (var exclusion in exportOptions.materialMergeAutoExclusions.Where(e => e != null))
            {
                if (exclusion.subMeshes == null) exclusion.subMeshes = new System.Collections.Generic.List<int>();
                exclusion.subMeshes = exclusion.subMeshes.Where(i => i >= 0).Distinct().OrderBy(i => i).ToList();
            }
            exportOptions.materialRules.RemoveAll(e => e == null);
            exportOptions.springCollisions.RemoveAll(e => e == null);
            exportOptions.manualSprings.RemoveAll(e => e == null);
            exportOptions.blendShapeBakeRules.RemoveAll(e => e == null);
            exportOptions.manualMaterialMergeGroups.RemoveAll(e => e == null);
            foreach (var binding in exportOptions.springCollisions)
                if (binding.colliderIds == null) binding.colliderIds = new System.Collections.Generic.List<string>();
            foreach (var binding in exportOptions.manualSprings)
                if (binding.colliderIds == null) binding.colliderIds = new System.Collections.Generic.List<string>();
            exportOptions.materialMergeAutoExclusions.RemoveAll(e => e == null || e.rendererId == null || e.subMeshes == null || e.subMeshes.Count == 0);
        }
    }
}
