using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AvatarTransmute
{
    [Serializable]
    internal sealed class AvatarTransmuteAvatarProfile
    {
        public string avatarGlobalObjectId = "";
        public string avatarName = "";
        public string hierarchySignature = "";
        public long savedUtcTicks;
        public OptimizationOptions optimization = new OptimizationOptions();
        public VrmExportOptions exportOptions = new VrmExportOptions();
        public VrmAssignmentPanel assignmentPanel = new VrmAssignmentPanel();
    }

    /// <summary>
    /// Avatar Transmute のウィンドウ設定を Project 単位で永続化する。
    /// 設定本体はアバター単位のプロフィールにも複製保存する。
    /// </summary>
    [FilePath("ProjectSettings/AvatarTransmuteWindowState.asset", FilePathAttribute.Location.ProjectFolder)]
    internal sealed class AvatarTransmuteWindowState : ScriptableSingleton<AvatarTransmuteWindowState>
    {
        private const int CurrentDataVersion = 24;

        [SerializeField] internal int dataVersion = CurrentDataVersion;
        [SerializeField] internal string avatarGlobalObjectId = "";
        [SerializeField] internal OptimizationOptions optimization = new OptimizationOptions();
        [SerializeField] internal VrmExportOptions exportOptions = new VrmExportOptions();
        [SerializeField] internal VrmAssignmentPanel assignmentPanel = new VrmAssignmentPanel();
        [SerializeField] internal List<AvatarTransmuteAvatarProfile> avatarProfiles = new List<AvatarTransmuteAvatarProfile>();

        // 表示/UI状態。処理結果やプレビュー線など再生成できる値は保存しない。
        [SerializeField] internal int tab;
        [SerializeField] internal Vector2 scroll;
        [SerializeField] internal string physicsSearch = "";
        [SerializeField] internal string meshSearch = "";
        [SerializeField] internal Vector2 decimateListScroll;
        [SerializeField] internal string decimateSearch = "";
        [SerializeField] internal bool showCoverPreview = true;
        [SerializeField] internal List<string> expandedFixedShapeIds = new List<string>();
        [SerializeField] internal List<string> expandedMeshIds = new List<string>();
        [SerializeField] internal bool showProfileTools;
        [SerializeField] internal bool showOptimizationBasic = true;
        [SerializeField] internal bool showOptimizationCovered = true;
        [SerializeField] internal bool showOptimizationBones = true;
        [SerializeField] internal bool showOptimizationMeshes = true;
        [SerializeField] internal bool showOptimizationPhysics;
        [SerializeField] internal bool showAdvancedReduction;
        [SerializeField] internal bool showOptimizationAdvanced;
        [SerializeField] internal bool showVrmQuick = true;
        [SerializeField] internal bool showVrmAdvanced;
        [SerializeField] internal bool showVrmPhysicsAdvanced;
        [SerializeField] internal bool showVrmBody = true;
        [SerializeField] internal bool showVrmMaterials;
        [SerializeField] internal bool showVrmManualMaterials;
        [SerializeField] internal bool showVrmMetadata;
        [SerializeField] internal bool showVrmExpressions;
        [SerializeField] internal bool showVrmPhysics;
        [SerializeField] internal bool showVrmOutput = true;
        // PreviewVrmMethod. -1 = Auto (UniVRM when available, otherwise Original).
        [SerializeField] internal int previewVrmMethod = -1;

        internal void EnsureInitialized()
        {
            if (optimization == null) optimization = new OptimizationOptions();
            if (exportOptions == null) exportOptions = new VrmExportOptions();
            AvatarSettingsProfiles.Normalize(optimization, exportOptions);
            if (assignmentPanel == null) assignmentPanel = new VrmAssignmentPanel();
            if (avatarProfiles == null) avatarProfiles = new List<AvatarTransmuteAvatarProfile>();
            foreach (var profile in avatarProfiles.Where(p => p != null))
            {
                if (profile.optimization == null) profile.optimization = new OptimizationOptions();
                if (profile.exportOptions == null) profile.exportOptions = new VrmExportOptions();
                if (profile.assignmentPanel == null) profile.assignmentPanel = new VrmAssignmentPanel();
                AvatarSettingsProfiles.Normalize(profile.optimization, profile.exportOptions);
            }
            if (expandedFixedShapeIds == null) expandedFixedShapeIds = new List<string>();
            if (expandedMeshIds == null) expandedMeshIds = new List<string>();
            if (physicsSearch == null) physicsSearch = "";
            if (meshSearch == null) meshSearch = "";
            Migrate();
        }

        internal void SetAvatar(GameObject value)
        {
            avatarGlobalObjectId = value ? GlobalObjectId.GetGlobalObjectIdSlow(value).ToString() : "";
        }

        internal void ResetActiveToDefaults()
        {
            optimization = new OptimizationOptions();
            exportOptions = new VrmExportOptions();
            assignmentPanel = new VrmAssignmentPanel();
            AvatarSettingsProfiles.Normalize(optimization, exportOptions);
        }

        internal void StoreAvatarProfile(GameObject avatar)
        {
            if (!avatar) return;
            EnsureInitialized();
            string globalId = GlobalObjectId.GetGlobalObjectIdSlow(avatar).ToString();
            var profile = avatarProfiles.LastOrDefault(p => p != null && p.avatarGlobalObjectId == globalId);
            if (profile == null)
            {
                profile = new AvatarTransmuteAvatarProfile { avatarGlobalObjectId = globalId };
                avatarProfiles.Add(profile);
            }
            profile.avatarName = avatar.name;
            profile.hierarchySignature = AvatarSettingsProfiles.HierarchySignature(avatar);
            profile.savedUtcTicks = DateTime.UtcNow.Ticks;
            AvatarSettingsProfiles.Clone(optimization, exportOptions, assignmentPanel,
                out profile.optimization, out profile.exportOptions, out profile.assignmentPanel);
            AvatarSettingsProfiles.Normalize(profile.optimization, profile.exportOptions);
        }

        internal bool LoadAvatarProfile(GameObject avatar)
        {
            if (!avatar) return false;
            EnsureInitialized();
            string globalId = GlobalObjectId.GetGlobalObjectIdSlow(avatar).ToString();
            string signature = AvatarSettingsProfiles.HierarchySignature(avatar);
            var profile = avatarProfiles.LastOrDefault(p => p != null && p.avatarGlobalObjectId == globalId);
            if (profile == null)
            {
                var compatible = avatarProfiles.Where(p => p != null && p.avatarName == avatar.name && p.hierarchySignature == signature).ToArray();
                if (compatible.Length == 1) profile = compatible[0];
            }
            if (profile == null) return false;
            AvatarSettingsProfiles.Clone(profile.optimization, profile.exportOptions, profile.assignmentPanel,
                out optimization, out exportOptions, out assignmentPanel);
            AvatarSettingsProfiles.Normalize(optimization, exportOptions);
            AvatarSettingsProfiles.RemapMaterialRulesToAvatar(avatar, exportOptions);
            return true;
        }

        internal void ApplySettingsAsset(AvatarTransmuteSettingsAsset asset)
        {
            if (!asset) throw new ArgumentNullException(nameof(asset));
            asset.CopyTo(out optimization, out exportOptions, out assignmentPanel);
            AvatarSettingsProfiles.Normalize(optimization, exportOptions);
        }

        internal void SaveNow()
        {
            EnsureInitialized();
            Save(true);
        }

        private void Migrate()
        {
            if (dataVersion <= 0) dataVersion = 1;
            if (dataVersion < 2)
            {
                exportOptions.bakeCurrentBlendShapes = true;
                dataVersion = 2;
            }
            if (dataVersion < 3)
            {
                // Beta既定値。既存プロジェクトも一度だけ新しい出力既定へ合わせる。
                ApplyBetaVrmDefaults(exportOptions);
                foreach (var profile in avatarProfiles.Where(p => p != null))
                    ApplyBetaVrmDefaults(profile.exportOptions);
                dataVersion = 3;
            }
            if (dataVersion < 4)
            {
                showProfileTools = false;
                showOptimizationBasic = showOptimizationCovered = showOptimizationMeshes = true;
                showVrmQuick = showVrmBody = showVrmOutput = true;
                showOptimizationPhysics = showVrmMaterials = showVrmMetadata = showVrmExpressions = showVrmPhysics = false;
                dataVersion = 4;
            }
            if (dataVersion < 5)
            {
                // Beta 2: Cutoffの壊れた旧保存値を安全な既定値へ戻す。
                AvatarSettingsProfiles.Normalize(optimization, exportOptions);
                foreach (var profile in avatarProfiles.Where(p => p != null))
                    AvatarSettingsProfiles.Normalize(profile.optimization, profile.exportOptions);
                dataVersion = 5;
            }
            if (dataVersion < 6)
            {
                // Beta 3: 既存プロフィールでも自動材質統合を既定ONへ移行する。
                exportOptions.mergeEquivalentMaterials = true;
                exportOptions.atlasMaterials = true;
                foreach (var profile in avatarProfiles.Where(p => p != null))
                {
                    profile.exportOptions.mergeEquivalentMaterials = true;
                    profile.exportOptions.atlasMaterials = true;
                }
                dataVersion = 6;
            }
            if (dataVersion < 7)
            {
                // Beta 6: 25 subMesh制限へ届きやすくする追加統合を既定ON。
                exportOptions.atlasLimitAssist = true;
                foreach (var profile in avatarProfiles.Where(p => p != null))
                    profile.exportOptions.atlasLimitAssist = true;
                dataVersion = 7;
            }
            if (dataVersion < 8)
            {
                // Beta 7: Opaque/Cutoutの正規化統合を既存プロフィールでも有効化。
                exportOptions.atlasLimitAssist = true;
                foreach (var profile in avatarProfiles.Where(p => p != null))
                    profile.exportOptions.atlasLimitAssist = true;
                dataVersion = 8;
            }
            if (dataVersion < 9)
            {
                // Beta 8: Constraintで腕へ追従していた衣装補助骨をVRM階層へ変換。
                exportOptions.retargetConstraintFollowers = true;
                exportOptions.atlasLimitAssist = false;
                foreach (var profile in avatarProfiles.Where(p => p != null))
                {
                    profile.exportOptions.retargetConstraintFollowers = true;
                    profile.exportOptions.atlasLimitAssist = false;
                }
                showVrmManualMaterials = false;
                dataVersion = 9;
            }
            if (dataVersion < 10)
            {
                // Beta 9: 自動結合プレビューと個別保持指定を追加。既存設定はそのまま自動結合を許可する。
                if (exportOptions.materialMergeAutoExclusions == null) exportOptions.materialMergeAutoExclusions = new List<MaterialMergeAutoExclusion>();
                foreach (var profile in avatarProfiles.Where(p => p != null))
                    if (profile.exportOptions.materialMergeAutoExclusions == null) profile.exportOptions.materialMergeAutoExclusions = new List<MaterialMergeAutoExclusion>();
                dataVersion = 10;
            }
            if (dataVersion < 11)
            {
                // Avatar Transmute Beta 10: 全体の形状削減判定を追加。従来の個別Keep/Reduceは上書き指定として維持する。
                optimization.defaultMeshProtection = MeshProtection.Auto;
                foreach (var rule in optimization.meshRules.Where(r => r != null && r.clusterProtection != MeshProtection.Auto)) rule.useCustomProtection = true;
                foreach (var profile in avatarProfiles.Where(p => p != null))
                {
                    profile.optimization.defaultMeshProtection = MeshProtection.Auto;
                    foreach (var rule in profile.optimization.meshRules.Where(r => r != null && r.clusterProtection != MeshProtection.Auto)) rule.useCustomProtection = true;
                }
                dataVersion = 11;
            }
            if (dataVersion < 13)
            {
                // Beta 13: VRC ParentConstraintを含む衣装追従骨変換へ拡張。旧フィールド名からの
                // 移行でも既定ONを保証し、Spring変換改善を既存プロフィールにも適用する。
                exportOptions.retargetConstraintFollowers = true;
                foreach (var profile in avatarProfiles.Where(p => p != null))
                    profile.exportOptions.retargetConstraintFollowers = true;
                dataVersion = 13;
            }
            if (dataVersion < 14)
            {
                // Beta 14: 起点別VRM重力の初期値を用意。OFFのままなので既存の挙動は変えない。
                foreach (var b in exportOptions.springCollisions ?? new List<SpringCollisionBinding>())
                    if (b != null && Mathf.Approximately(b.gravityOverride, 0f)) b.gravityOverride = 0.25f;
                foreach (var profile in avatarProfiles.Where(p => p != null))
                    foreach (var b in profile.exportOptions.springCollisions ?? new List<SpringCollisionBinding>())
                        if (b != null && Mathf.Approximately(b.gravityOverride, 0f)) b.gravityOverride = 0.25f;
                dataVersion = 14;
            }
            if (dataVersion < 15)
            {
                // Beta 15: 既存プロフィールの見た目を変えないよう、ボーン統合はKeepで追加する。
                ConfigureBoneDefaults(optimization);
                foreach (var profile in avatarProfiles.Where(p => p != null)) ConfigureBoneDefaults(profile.optimization);
                showOptimizationBones = true;
                dataVersion = 15;
            }
            if (dataVersion < 16)
            {
                // Beta 16: Bodyは既定で絶対保護、Autoは衣装・髪等だけに限定。
                ConfigureBoneSafetyDefaults(optimization);
                foreach (var profile in avatarProfiles.Where(p => p != null)) ConfigureBoneSafetyDefaults(profile.optimization);
                dataVersion = 16;
            }
            if (dataVersion < 17)
            {
                // Beta 17: 旧設定は従来互換のVRM 1.0として移行する。
                exportOptions.vrmVersion = VrmSpecVersion.Vrm1;
                optimization.clusterVrmVersion = VrmSpecVersion.Vrm1;
                foreach (var profile in avatarProfiles.Where(p => p != null))
                {
                    profile.exportOptions.vrmVersion = VrmSpecVersion.Vrm1;
                    profile.optimization.clusterVrmVersion = VrmSpecVersion.Vrm1;
                }
                dataVersion = 17;
            }
            if (dataVersion < 18)
            {
                // Beta 18.2: VRM0専用SpringBone統合を追加。VRM1出力には影響しない。
                ConfigureVrm0SpringMergeDefaults(exportOptions);
                foreach (var profile in avatarProfiles.Where(p => p != null)) ConfigureVrm0SpringMergeDefaults(profile.exportOptions);
                dataVersion = 18;
            }
            if (dataVersion < 19)
            {
                // Beta 18.3: VRM1にも仕様準拠の直列SpringChain統合を追加。
                ConfigureVrm1SpringMergeDefaults(exportOptions);
                foreach (var profile in avatarProfiles.Where(p => p != null)) ConfigureVrm1SpringMergeDefaults(profile.exportOptions);
                dataVersion = 19;
            }
            if (dataVersion < 20)
            {
                // 1.0.0 beta.9: 変形条件が一致する同一Material Rendererの出力統合を追加。
                exportOptions.mergeSharedMaterialRenderers = true;
                foreach (var profile in avatarProfiles.Where(p => p != null))
                    profile.exportOptions.mergeSharedMaterialRenderers = true;
                dataVersion = 20;
            }
            if (dataVersion < 21)
            {
                // Beta 21: 既存の軽量化プロフィールでもShape消失防止を既定ONにする。
                optimization.preserveBlendShapesDuringOptimization = true;
                foreach (var profile in avatarProfiles.Where(p => p != null && p.optimization != null))
                    profile.optimization.preserveBlendShapesDuringOptimization = true;
                dataVersion = 21;
            }
            if (dataVersion < 22)
            {
                // New option was absent in older serialized profiles; preserve the new ON default.
                exportOptions.exportMatcap = true;
                foreach (var profile in avatarProfiles.Where(p => p != null && p.exportOptions != null))
                    profile.exportOptions.exportMatcap = true;
                dataVersion = 22;
            }
            if (dataVersion < 23)
            {
                // Serialized profiles from beta.25 have no field for imported VRM round trips.
                exportOptions.preserveImportedVrmData = true;
                foreach (var profile in avatarProfiles.Where(p => p != null && p.exportOptions != null))
                    profile.exportOptions.preserveImportedVrmData = true;
                dataVersion = 23;
            }
            if (dataVersion < 24)
            {
                // Existing states predate the preview-method choice; keep the automatic default.
                previewVrmMethod = (int)PreviewVrmMethod.Auto;
                dataVersion = 24;
            }
            AvatarSettingsProfiles.Normalize(optimization, exportOptions);
            foreach (var profile in avatarProfiles.Where(p => p != null))
                AvatarSettingsProfiles.Normalize(profile.optimization, profile.exportOptions);
            if (dataVersion > CurrentDataVersion)
                Debug.LogWarning($"Avatar Transmute: 設定データ v{dataVersion} はこの版(v{CurrentDataVersion})より新しい形式です。既知の項目だけを使用します。");
        }

        private static void ConfigureBoneDefaults(OptimizationOptions value)
        {
            if (value == null) return;
            value.boneMergeMode = BoneMergeMode.Keep;
            value.boneRemainingRatio = 0.75f;
            value.boneAutoMaxAverageWeight = 0.12f;
            value.preserveHumanoidBones = true;
            value.autoBoneMergeOutfitOnly = true;
            value.allowUnsafeBodyBoneMerge = false;
            value.preservePhysicsBones = true;
            value.preserveConstraintBones = true;
            value.preserveAnimatedBones = true;
            value.preserveBranchingBones = true;
            value.removeMergedBoneTransforms = true;
        }

        private static void ConfigureBoneSafetyDefaults(OptimizationOptions value)
        {
            if (value == null) return;
            value.preserveHumanoidBones = true;
            value.autoBoneMergeOutfitOnly = true;
            value.allowUnsafeBodyBoneMerge = false;
            value.preservePhysicsBones = true;
            value.preserveConstraintBones = true;
            value.preserveAnimatedBones = true;
            value.preserveBranchingBones = true;
        }

        private static void ConfigureVrm0SpringMergeDefaults(VrmExportOptions value)
        {
            if (value == null) return;
            value.vrm0SpringMergeMode = Vrm0SpringMergeMode.Balanced;
            value.vrm0SpringMergeMaxRootsPerGroup = 32;
        }

        private static void ConfigureVrm1SpringMergeDefaults(VrmExportOptions value)
        {
            if (value == null) return;
            value.vrm1SpringMergeMode = Vrm1SpringMergeMode.Balanced;
            value.vrm1SpringMergeMaxJointsPerSpring = 64;
        }

        internal static void ApplyBetaVrmDefaults(VrmExportOptions value)
        {
            if (value == null) return;
            value.forceMToon = true;
            value.bakeLilToonColors = true;
            value.mergeEquivalentMaterials = true;
            value.mergeSharedMaterialRenderers = true;
            value.atlasMaterials = true;
            value.atlasLimitAssist = false;
            value.retargetConstraintFollowers = true;
            value.exportTangents = false;
            value.omitNormalMaps = false;
            value.maxOutputMegabytes = 100;
            value.convertPhysBones = true;
            value.springConversionMode = SpringConversionMode.Stable;
            value.vrm0SpringMergeMode = Vrm0SpringMergeMode.Balanced;
            value.vrm0SpringMergeMaxRootsPerGroup = 32;
            value.vrm1SpringMergeMode = Vrm1SpringMergeMode.Balanced;
            value.vrm1SpringMergeMaxJointsPerSpring = 64;
            value.enableAdditionalBodyColliders = false;
            value.removeUnusedBlendShapes = true;
            value.bakeCurrentBlendShapes = true;
            value.acceptApproximation = true;
            value.confirmCurrentPoseIsRestPose = true;
            value.autoHairCutout = true;
            value.hairCutoff = MaterialAlphaPolicy.DefaultCutoff;
        }
    }
}
