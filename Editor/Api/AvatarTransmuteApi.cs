using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using SHIKI.AvatarOptimization;

namespace AvatarTransmute
{
    /// <summary>Editor専用・メインスレッド専用の公開入口。UIなしで利用できます。</summary>
    public static partial class AvatarTransmuteApi
    {
        public const string ApiVersion = "3.2";
        /// <summary>package.json の version と一致させる表示用バージョン。</summary>
        public const string PackageVersion = "2.0.0-beta.3";
        internal sealed class PreparedNdmfInput : IDisposable
        {
            internal GameObject source, input, temporary;
            internal ModularAvatarBake.GeneratedAssets generatedAssets;
            internal List<ModularAvatarBake.MaterialRuleSlotSnapshot> materialRuleSnapshots;
            internal AvatarReport sourceReport, bakedReport, remapReport;
            internal bool meshia, aao, modularAvatar, outfits, pcForced, pcOption;
            internal ModularAvatarOutfits.Application outfitApplication;
            internal NdmfTransformMap transformMap;
            internal AvatarOptimizationMethod method;
            public void Dispose()
            {
                try
                {
                    if (temporary && temporary.scene.IsValid() && !UnityEditor.EditorUtility.IsPersistent(temporary))
                        UnityEngine.Object.DestroyImmediate(temporary);
                }
                finally
                {
                    temporary = null;
                    generatedAssets?.Delete();
                    generatedAssets = null;
                    materialRuleSnapshots = null;
                    outfitApplication = null;
                }
            }
        }

        internal static bool AppliesExternalNdmf(GameObject avatar, VrmExportOptions options)
        {
            var method = AvatarOptimizationMethodAdapter.Normalize(
                options?.optimizationMethod ?? AvatarOptimizationMethod.Legacy);
            bool hasModularAvatar = (avatar && ModularAvatarBake.HasModularAvatarComponents(avatar)) ||
                                    ModularAvatarOutfits.HasAnySetting(options);
            bool hasMeshia = avatar && ModularAvatarBake.HasMeshiaComponents(avatar);
            bool hasAao = avatar && ModularAvatarBake.HasAvatarOptimizerComponents(avatar);
            return AvatarOptimizationMethodAdapter.ShouldApplyExternalNdmf(method, hasModularAvatar, hasMeshia, hasAao,
                options == null || options.autoBakeModularAvatar);
        }

        // Meshia/AAO, and MA when autoBakeModularAvatar is set, are applied to a temporary copy before
        // export. MA renames merged objects on every bake, so user references into MA-generated objects
        // are verified by NdmfReferenceGuard and reported instead of silently missing.
        internal static PreparedNdmfInput PrepareConditionalNdmf(GameObject avatar, bool pcPlatform = true,
            bool bakeModularAvatar = false, IEnumerable<MaterialConversionRule> materialRules = null,
            CancellationToken cancellationToken = default(CancellationToken),
            AvatarOptimizationMethod method = AvatarOptimizationMethod.Legacy,
            bool suppressAdoDuringNdmf = false, VrmExportOptions outfitOptions = null)
        {
            var prepared = new PreparedNdmfInput
            {
                source = avatar, input = avatar, pcOption = pcPlatform,
                method = AvatarOptimizationMethodAdapter.Normalize(method)
            };
            prepared.meshia = ModularAvatarBake.HasMeshiaComponents(avatar);
            prepared.aao = ModularAvatarBake.HasAvatarOptimizerComponents(avatar);
            prepared.modularAvatar = ModularAvatarBake.HasModularAvatarComponents(avatar);
            bool hasOutfits = ModularAvatarOutfits.HasAnySetting(outfitOptions);
            prepared.outfits = hasOutfits;
            if (hasOutfits) prepared.outfitApplication = new ModularAvatarOutfits.Application();
            if (!AvatarOptimizationMethodAdapter.ShouldApplyExternalNdmf(prepared.method,
                    prepared.modularAvatar || hasOutfits, prepared.meshia, prepared.aao, bakeModularAvatar))
            {
                if (hasOutfits)
                {
                    ModularAvatarOutfits.ValidateSettings(avatar, outfitOptions, prepared.outfitApplication.report);
                    prepared.outfitApplication.report.Add(Severity.Warning, "OUTFIT_NDMF_REQUIRED", "",
                        !bakeModularAvatar
                            ? "MA衣装を反映してください。確定コピーを作成するか、自動反映（autoBakeModularAvatar）を有効にしてください。"
                            : "選択中の最適化方式では MA衣装を反映できないため、衣装の指定は適用されません。確定コピーを作成するか、最適化方式を変更してください。");
                }
                return prepared;
            }
            prepared.sourceReport = AvatarAnalyzer.Analyze(avatar);
            prepared.materialRuleSnapshots = ModularAvatarBake.CaptureMaterialRuleSlots(avatar, materialRules);
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                Action<GameObject> prepareInput = AvatarOptimizationMethodAdapter.IsExternal(prepared.method) ||
                    suppressAdoDuringNdmf
                    ? AvatarOptimizationMethodAdapter.SuppressAdoOnWorkingCopy
                    : null;
                prepared.input = prepared.temporary = ModularAvatarBake.Run(avatar, false, pcPlatform,
                    forced => prepared.pcForced = forced, out prepared.generatedAssets, prepareInput,
                    outfitOptions, prepared.outfitApplication, out prepared.transformMap);
                cancellationToken.ThrowIfCancellationRequested();
                prepared.bakedReport = AvatarAnalyzer.Analyze(prepared.input);
                return prepared;
            }
            catch { prepared.Dispose(); throw; }
        }

        // Repoint material rules by bake provenance. MA also needs an options copy for ID remapping.
        internal static VrmExportOptions ForPreparedInput(GameObject avatar, PreparedNdmfInput prepared, VrmExportOptions options)
        {
            if (options == null || prepared == null || !prepared.temporary) return options;
            var configuredRules = options.materialRules?.Where(rule => rule != null && rule.material).ToArray()
                ?? Array.Empty<MaterialConversionRule>();
            List<Material> missingMaterialReferences = configuredRules.Length == 0
                ? new List<Material>()
                : MissingMaterialRuleReferences(avatar, prepared.input, configuredRules);
            if (!prepared.modularAvatar && !prepared.outfits && missingMaterialReferences.Count == 0) return options;

            prepared.remapReport = new AvatarReport();
            var copy = JsonUtility.FromJson<VrmExportOptions>(JsonUtility.ToJson(options));
            var unresolved = ModularAvatarBake.RemapMaterialRules(avatar, prepared.input, copy.materialRules,
                prepared.materialRuleSnapshots, prepared.remapReport);
            if (prepared.modularAvatar || prepared.outfits)
                NdmfReferenceGuard.Remap(avatar, prepared.input, copy, prepared.remapReport, null,
                    prepared.transformMap);
            // The export can still fail later; keep the remap summary visible in the Console/log.
            foreach (var f in prepared.remapReport.findings) Debug.Log($"[Avatar Transmute] {f.code}: {f.message}");
            return prepared.modularAvatar || prepared.outfits || unresolved.Count < missingMaterialReferences.Count ? copy : options;
        }

        internal static List<Material> MissingMaterialRuleReferences(GameObject source, GameObject effectiveInput,
            IEnumerable<MaterialConversionRule> rules)
        {
            var missing = new List<Material>();
            if (!source || !effectiveInput || rules == null) return missing;

            var sourceMaterialIds = MaterialIdsInRendererSlots(source);
            var effectiveMaterialIds = MaterialIdsInRendererSlots(effectiveInput);
            var reported = new HashSet<int>();
            foreach (var rule in rules)
            {
                var material = rule?.material;
                if (!material) continue;
                int instanceId = material.GetInstanceID();
                if (reported.Add(instanceId) && sourceMaterialIds.Contains(instanceId) &&
                    !effectiveMaterialIds.Contains(instanceId))
                    missing.Add(material);
            }
            return missing;
        }

        private static HashSet<int> MaterialIdsInRendererSlots(GameObject root)
        {
            var ids = new HashSet<int>();
            foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
            {
                if (!renderer) continue;
                foreach (var material in renderer.sharedMaterials)
                    if (material) ids.Add(material.GetInstanceID());
            }
            return ids;
        }

        private static void AddNdmfResult(AvatarReport report, PreparedNdmfInput prepared,
            string operation)
        {
            if (report == null || prepared == null) return;
            if (prepared.outfitApplication?.report?.findings != null)
                report.findings.AddRange(prepared.outfitApplication.report.findings);
            if (prepared.temporary == null) return;
            AddPlatformResult(report, prepared.pcOption, prepared.pcForced);
            if (prepared.remapReport != null) report.findings.AddRange(prepared.remapReport.findings);
            report.Add(Severity.Info, "OPTIONAL_NDMF_APPLIED", "",
                $"{(prepared.modularAvatar ? "Modular Avatar " : "")}{(prepared.outfits ? "MA衣装 " : "")}{(prepared.meshia ? "Meshia " : "")}{(prepared.aao ? "AAO" : "")}を一時コピー上でNDMF確定してから{operation}しました（元アバターは変更しません）。" +
                $"三角形 {prepared.sourceReport.triangles:N0} → {prepared.bakedReport.triangles:N0}。" +
                "Avatar Transmute側の追加軽量化は、この確定済みMeshを入力にします。");
        }
        internal static void AddPlatformResult(AvatarReport report, bool enabled, bool forced)
        {
            if (forced) report.Add(Severity.Info, "NDMF_PC_PLATFORM_FORCED", "", "NDMF input uses VQT PC target.");
            if (!enabled && (UnityEditor.EditorUserBuildSettings.activeBuildTarget == UnityEditor.BuildTarget.Android ||
                             UnityEditor.EditorUserBuildSettings.activeBuildTarget == UnityEditor.BuildTarget.iOS))
                report.Add(Severity.Warning, "NDMF_MOBILE_TARGET_ACTIVE", "", "NDMF is running with a mobile active build target; Quest conversion may affect materials.");
        }
        private static string[] MissingRendererIds(GameObject input, IEnumerable<string> ids)
        {
            var present = new HashSet<string>(input.GetComponentsInChildren<Renderer>(true)
                .Select(r => AvatarIds.Of(input.transform, r.transform)));
            return (ids ?? Enumerable.Empty<string>()).Where(id => !present.Contains(id))
                .Distinct().ToArray();
        }
        /// <summary>アセット本体を含まない問い合わせ診断JSON。Editorのメインスレッドで呼び出します。</summary>
        public static string CreateSupportReport(GameObject avatar, VrmExportOptions export = null,
            OptimizationOptions optimization = null, AvatarReport report = null, bool includeNames = false) =>
            SupportDiagnostics.Build(avatar, export, optimization, report, includeNames).ToString(AvatarTransmute.ThirdParty.Newtonsoft.Json.Formatting.Indented);
        /// <summary>Unity内の比率指定デシメートを有効化。比率は削除率ではなく残す率。</summary>
        public static void ApplyDecimatePreset(OptimizationOptions options, float remainingRatio = 0.7f)
        {
            if (options == null) throw new ArgumentNullException(nameof(options));
            DecimateMeshReducer.ValidateRatio(remainingRatio);
            options.reducePolygons = options.decimatePolygons = true;
            options.decimateRatio = remainingRatio;
            options.decimatePreserveSeams = true;
        }
        /// <summary>安全保護を有効にしたボーン統合を設定。ratioは残すスキンボーン比率。</summary>
        public static void ApplyBoneMergePreset(OptimizationOptions options, float remainingRatio = 0.75f, bool aggressive = false)
        {
            if (options == null) throw new ArgumentNullException(nameof(options));
            if (float.IsNaN(remainingRatio) || float.IsInfinity(remainingRatio) || remainingRatio < 0.1f || remainingRatio > 1f) throw new ArgumentOutOfRangeException(nameof(remainingRatio));
            options.boneMergeMode = aggressive ? BoneMergeMode.Reduce : BoneMergeMode.Auto;
            options.boneRemainingRatio = remainingRatio;
            options.preserveHumanoidBones = options.preservePhysicsBones = options.preserveConstraintBones = options.preserveAnimatedBones = options.preserveBranchingBones = true;
            options.autoBoneMergeOutfitOnly = true;
            options.allowUnsafeBodyBoneMerge = false;
            options.removeMergedBoneTransforms = true;
        }

        public static void ApplyAppearanceReductionPreset(OptimizationOptions options)
        {
            if (options == null) throw new ArgumentNullException(nameof(options));
            options.reducePolygons = options.appearanceAwareReduction = true;
            options.decimatePolygons = false;
            options.removeCoveredFaces = options.checkCoveredFacesInPoses = true;
            options.clusterPreserveSeams = true;
            options.resizeTextures = false;
            options.appearance = new AppearanceReductionSettings();
        }
        public static void ApplyClusterPreset(OptimizationOptions optimization, VrmExportOptions export) => ClusterPreset.Apply(optimization, export);
        public static void ApplyClusterPreset(OptimizationOptions optimization, VrmExportOptions export, VrmSpecVersion version)
        {
            if (export == null) throw new ArgumentNullException(nameof(export));
            export.vrmVersion = version;
            ClusterPreset.Apply(optimization, export);
        }
        public static void ApplyClusterPreset(OptimizationOptions optimization, VrmExportOptions export,
            VrmSpecVersion version, int textureCount)
        {
            if (export == null) throw new ArgumentNullException(nameof(export));
            export.vrmVersion = version;
            ClusterPreset.Apply(optimization, export, textureCount);
        }
        public static void ApplyStableSpringPreset(VrmExportOptions options)
        {
            if (options == null) throw new ArgumentNullException(nameof(options));
            if ((int)options.springConversionMode != 0) options.stiffnessScale = 2f;
            options.springConversionMode = SpringConversionMode.Stable;
            options.enableAdditionalBodyColliders = false;
        }
        /// <summary>VRM 0.x専用。互換性のある複数RootBonesを1つのVRMSpringBoneへまとめる。</summary>
        public static void ApplyVrm0SpringMergePreset(VrmExportOptions options,
            Vrm0SpringMergeMode mode = Vrm0SpringMergeMode.Balanced, int maxRootsPerGroup = 32)
        {
            if (options == null) throw new ArgumentNullException(nameof(options));
            if (maxRootsPerGroup < 2 || maxRootsPerGroup > 128) throw new ArgumentOutOfRangeException(nameof(maxRootsPerGroup));
            options.vrm0SpringMergeMode = mode;
            options.vrm0SpringMergeMaxRootsPerGroup = maxRootsPerGroup;
        }
        /// <summary>VRM 1.0専用。祖先方向に連続する互換SpringChainを1本へstitchする。</summary>
        public static void ApplyVrm1SpringMergePreset(VrmExportOptions options,
            Vrm1SpringMergeMode mode = Vrm1SpringMergeMode.Balanced, int maxJointsPerSpring = 64)
        {
            if (options == null) throw new ArgumentNullException(nameof(options));
            if (maxJointsPerSpring < 2 || maxJointsPerSpring > 256) throw new ArgumentOutOfRangeException(nameof(maxJointsPerSpring));
            options.vrm1SpringMergeMode = mode;
            options.vrm1SpringMergeMaxJointsPerSpring = maxJointsPerSpring;
        }
        public static AvatarReport AutoAssignSpringRoots(GameObject avatar, VrmExportOptions options)
        {
            Enter();
            try { return AutomaticAssignment.AssignSpringRoots(avatar, options); }
            finally { busy = false; }
        }
        public static bool CanCreateVrmPrefab => VrmPrefabBuilder.InstanceType != null;
        public static VrmPrefabResult CreateVrmPrefab(GameObject avatar, VrmExportOptions options, string outputFolder = "Assets/AvatarTransmuteVRM")
        {
            Enter();
            try {
                using (var prepared = PrepareConditionalNdmf(avatar, options?.ndmfPcPlatform ?? true,
                           options?.autoBakeModularAvatar ?? true, options?.materialRules,
                           method: options?.optimizationMethod ?? AvatarOptimizationMethod.Legacy,
                           outfitOptions: options))
                {
                options = ForPreparedInput(avatar, prepared, options);
                if (prepared.temporary) NdmfReferenceGuard.Check(avatar, prepared.input, NdmfReferenceGuard.ExportReferences(options), prepared.modularAvatar);
                var result = BuildVrmPrefabWithScaleRepair(prepared.input,
                    input => VrmPrefabBuilder.Build(input, options, outputFolder, prepared.outfitApplication?.applied));
                AddNdmfResult(result.report, prepared, "VRM 1.0 Prefabを生成");
                AvatarOptimizationMethodAdapter.AddMethodFindings(prepared.input, result.report,
                    options?.optimizationMethod ?? AvatarOptimizationMethod.Legacy,
                    externalAlreadyApplied: prepared.temporary != null);
                Notify(new OperationEvent {operation="create-vrm-prefab",source=avatar,output=result.prefab,outputPath=result.prefabPath,report=result.report});
                return result;
                }
            } finally { busy=false; }
        }

        internal static VrmPrefabResult BuildVrmPrefabWithScaleRepair(
            GameObject input, Func<GameObject, VrmPrefabResult> build)
        {
            if (!input) throw new ArgumentNullException(nameof(input));
            if (build == null) throw new ArgumentNullException(nameof(build));
            var repaired = new List<string>();
            var repairedInput = NonFiniteScaleRepair.Prepare(input, repaired);
            try
            {
                repairedInput = PreserveScaleRepairInputName(input, repairedInput);
                var result = build(repairedInput);
                NonFiniteScaleRepair.Report(result.report, repaired);
                return result;
            }
            finally
            {
                if (repairedInput != input) UnityEngine.Object.DestroyImmediate(repairedInput);
            }
        }

        internal static GameObject PreserveScaleRepairInputName(GameObject input, GameObject repairedInput)
        {
            if (input && repairedInput && repairedInput != input)
                repairedInput.name = input.name;
            return repairedInput;
        }
        /// <summary>VRCの5母音・まばたきを検出。既存割当は保持します。</summary>
        public static AvatarReport AutoAssignVisemesAndBlink(GameObject avatar, VrmExportOptions options) =>
            WithInitialAppearance(avatar, options, input => AutomaticAssignment.AssignVisemesAndBlink(input, options));
        /// <summary>揺れ物処理とは独立して口形・まばたき・感情表情を検出します。既存割当を保持します。</summary>
        public static AvatarReport AutoAssignExpressions(GameObject avatar, VrmExportOptions options) =>
            WithInitialAppearance(avatar, options, input => AutomaticAssignment.AssignExpressions(input, options));
        public static AvatarReport AutoAssignVrc(GameObject avatar, VrmExportOptions options) =>
            WithInitialAppearance(avatar, options, input => AutomaticAssignment.Run(input, options));

        private static AvatarReport WithInitialAppearance(GameObject avatar, VrmExportOptions options, Func<GameObject, AvatarReport> run,
            IList<ModularAvatarOutfits.AppliedState> appliedOutfits = null)
        {
            var appearance = new AvatarReport();
            var applied = appliedOutfits ?? (AppliesExternalNdmf(avatar, options)
                ? null : Array.Empty<ModularAvatarOutfits.AppliedState>());
            var input = VrcInitialState.PrepareWithOptions(avatar, options?.applyVrcInitialState ?? true, appearance, options,
                false, applied);
            try
            {
                var report = run(input);
                report.findings.AddRange(appearance.findings);
                return report;
            }
            finally { if (input != avatar) UnityEngine.Object.DestroyImmediate(input); }
        }
        public static string[] GetVrmExpressionPresets() => (string[])VrmExporter.Presets.Clone();
        public static event Action<OperationEvent> Completed;
        private static readonly List<IAvatarOptimizationPass> Passes =
            new List<IAvatarOptimizationPass>();
        private static bool busy;
        internal static Action<GameObject> BeforeAnalyzeBakedCopyForTests;
        public static AvatarReport Analyze(GameObject avatar) => Analyze(avatar, null);
        public static AvatarReport Analyze(GameObject avatar, VrmExportOptions options)
        {
            var method = options == null ? AvatarOptimizationMethod.Legacy
                : AvatarOptimizationMethodAdapter.Normalize(options.optimizationMethod);
            bool hasOutfits = ModularAvatarOutfits.HasAnySetting(options);
            if (method == AvatarOptimizationMethod.StandaloneAdo)
            {
                var report = WithInitialAppearance(avatar, options, AvatarAnalyzer.Analyze);
                if (hasOutfits)
                {
                    var findings = new AvatarReport();
                    ModularAvatarOutfits.ValidateSettings(avatar, options, findings);
                    findings.Add(Severity.Warning, "OUTFIT_NDMF_REQUIRED", "",
                        "選択中の最適化方式では MA衣装を反映できないため、衣装の指定は解析に反映されません。");
                    report.findings.AddRange(findings.findings);
                }
                return report;
            }
            if (!ModularAvatarBake.HasComponents(avatar) && !hasOutfits)
                return WithInitialAppearance(avatar, options, AvatarAnalyzer.Analyze);
            if (!AppliesExternalNdmf(avatar, options))
            {
                var report = WithInitialAppearance(avatar, options, AvatarAnalyzer.Analyze);
                if (hasOutfits)
                {
                    var findings = new AvatarReport();
                    ModularAvatarOutfits.ValidateSettings(avatar, options, findings);
                    findings.Add(Severity.Warning, "OUTFIT_NDMF_REQUIRED", "",
                        options != null && !options.autoBakeModularAvatar
                            ? "MA衣装を反映してください。確定コピーを作成するか、自動反映（autoBakeModularAvatar）を有効にしてください。"
                            : "選択中の最適化方式では MA衣装を反映できないため、衣装の指定は解析に反映されません。");
                    report.findings.AddRange(findings.findings);
                }
                return report;
            }
            var sourceReport = AvatarAnalyzer.Analyze(avatar);
            GameObject baked = null;
            ModularAvatarBake.GeneratedAssets generatedAssets = null;
            var outfitApplication = hasOutfits ? new ModularAvatarOutfits.Application() : null;
            try
            {
                bool hasMeshia = ModularAvatarBake.HasMeshiaComponents(avatar);
                bool hasAao = ModularAvatarBake.HasAvatarOptimizerComponents(avatar);
                bool hasModularAvatar = ModularAvatarBake.HasModularAvatarComponents(avatar);
                bool forced = false;
                Action<GameObject> prepareInput = options != null &&
                    AvatarOptimizationMethodAdapter.Normalize(options.optimizationMethod) != AvatarOptimizationMethod.Legacy
                    ? AvatarOptimizationMethodAdapter.SuppressAdoOnWorkingCopy : null;
                baked = ModularAvatarBake.Run(avatar, false, options?.ndmfPcPlatform ?? true,
                    value => forced = value, out generatedAssets, prepareInput, options, outfitApplication);
                var report = WithInitialAppearance(baked, options, AvatarAnalyzer.Analyze, outfitApplication?.applied);
                report.avatarName = avatar.name;
                if (outfitApplication?.report?.findings != null) report.findings.AddRange(outfitApplication.report.findings);
                AddPlatformResult(report, options?.ndmfPcPlatform ?? true, forced);
                report.Add(Severity.Info, "NDMF_ANALYSIS_APPLIED", "",
                    $"解析用の一時コピーへNDMF処理を適用しました（MA={(hasModularAvatar ? "あり" : "なし")} / " +
                    $"Meshia={(hasMeshia ? "あり" : "なし")} / AAO={(hasAao ? "あり" : "なし")}）。三角形 {sourceReport.triangles:N0} → {report.triangles:N0}。" +
                    "元のHierarchyとAssetは変更していません。");
                return report;
            }
            catch (Exception e)
            {
                if (outfitApplication?.report?.findings != null) sourceReport.findings.AddRange(outfitApplication.report.findings);
                sourceReport.Add(Severity.Error, "NDMF_ANALYSIS_FAILED", "",
                    "NDMF処理後の状態を解析できませんでした: " + e.Message);
                return sourceReport;
            }
            finally
            {
                try
                {
                    if (baked && baked.scene.IsValid() && !UnityEditor.EditorUtility.IsPersistent(baked))
                        UnityEngine.Object.DestroyImmediate(baked);
                }
                finally
                {
                    // Analyze returns only report data; it does not retain references into the
                    // NDMF output folder. Delete only the uniquely allocated folder recorded by
                    // this Run invocation, after destroying the temporary hierarchy.
                    generatedAssets?.Delete();
                }
            }
        }
        public static AvatarReport AnalyzeCoveredFaces(GameObject avatar, OptimizationOptions options)
        {
            Enter();
            try { return OccludedFaceRemover.Preview(avatar, options); }
            finally { busy = false; }
        }
        public static void RegisterPass(IAvatarOptimizationPass pass)
        {
            if (pass == null || string.IsNullOrWhiteSpace(pass.Id))
                throw new ArgumentException("Pass needs an Id.");
            if (Passes.Exists(p => p.Id == pass.Id))
                throw new ArgumentException("Duplicate pass Id.");
            Passes.Add(pass);
        }
        public static void UnregisterPass(string id) => Passes.RemoveAll(p => p.Id == id);
        public static OptimizationResult OptimizeCopy(GameObject avatar,
                                                      OptimizationOptions options)
        {
            return OptimizeCopy(avatar, options, CancellationToken.None);
        }

        public static OptimizationResult OptimizeCopy(GameObject avatar,
            OptimizationOptions options, VrmExportOptions exportOptions)
        {
            return OptimizeCopy(avatar, options, exportOptions, CancellationToken.None);
        }

        /// <summary>最適化コピーを生成します。CancellationTokenは各最適化Pass境界で確認されます。</summary>
        public static OptimizationResult OptimizeCopy(GameObject avatar,
            OptimizationOptions options, CancellationToken cancellationToken) =>
            OptimizeCopy(avatar, options, null, cancellationToken);

        public static OptimizationResult OptimizeCopy(GameObject avatar,
            OptimizationOptions options, VrmExportOptions exportOptions, CancellationToken cancellationToken)
        {
            if (options == null) throw new ArgumentNullException(nameof(options));
            Enter();
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var requestedMethod = AvatarOptimizationMethodAdapter.Normalize(options.optimizationMethod);
                if (requestedMethod == AvatarOptimizationMethod.StandaloneAdo &&
                    AvatarOptimizationMethodAdapter.IsStandaloneAdoAvailable())
                {
                    if (string.IsNullOrEmpty(options.outputFolder) ||
                        !options.outputFolder.StartsWith("Assets/", StringComparison.Ordinal) ||
                        options.outputFolder.Contains(".."))
                        throw new ArgumentException("出力先はAssets/以下のフォルダーを指定してください。");
                    var pending = AvatarOptimizationMethodAdapter.PendingExternalInputs(avatar);
                    if (pending.Count > 0)
                        throw new InvalidOperationException(
                            "Standalone ADO は専用コピー上でのみ実行できます。入力に未処理の " +
                            string.Join(" / ", pending) + " 設定があります。処理済みコピーを作成・選択してください。");
                    if (ModularAvatarOutfits.HasAnySetting(exportOptions))
                        throw new InvalidOperationException(
                            "Standalone ADO の軽量化コピーでは MA 衣装の指定を適用できません。先に「MA衣装を反映」で確定コピーを作成するか、NDMF方式で軽量化してください。");
                    var adoResult = OptimizeCopyWithStandaloneAdo(avatar, options, cancellationToken);
                    Notify(new OperationEvent { operation = "optimize", source = avatar,
                                                output = adoResult.avatar, outputPath = adoResult.prefabPath,
                                                report = adoResult.after });
                    return adoResult;
                }
                var effectiveMethod = requestedMethod == AvatarOptimizationMethod.StandaloneAdo
                    ? AvatarOptimizationMethod.Legacy : requestedMethod;
                // The optimized copy is a persistent result, so MA stays an explicit bake here.
                bool bakeOutfits = exportOptions != null && exportOptions.autoBakeModularAvatar;
                using (var prepared = PrepareConditionalNdmf(avatar, options?.ndmfPcPlatform ?? true, bakeOutfits,
                           cancellationToken: cancellationToken, method: effectiveMethod,
                           outfitOptions: exportOptions))
                {
                cancellationToken.ThrowIfCancellationRequested();
                if (ModularAvatarBake.HasModularAvatarComponents(prepared.input))
                    throw new InvalidOperationException("未処理のModular Avatar設定があります。先に「MA衣装を反映」で確定コピーを作成してください。");
                if (AvatarOptimizationMethodAdapter.IsExternal(effectiveMethod))
                {
                    var pending = AvatarOptimizationMethodAdapter.PendingExternalInputs(prepared.input);
                    if (pending.Count > 0)
                        throw new InvalidOperationException(
                            "選択した外部最適化方式では未処理の " + string.Join(" / ", pending) +
                            " 設定を処理できません。方式を確認するか、処理済みコピーを選択してください。");
                }
                if (prepared.temporary != null && options.decimateSelectedOnly && options.reducePolygons &&
                    options.decimatePolygons && MissingRendererIds(prepared.input, options.decimateRendererIds).Length > 0)
                    throw new InvalidOperationException("NDMF処理で選択中のRenderer IDが変化しました。MA衣装を反映した確定コピーを作成して対象メッシュを選び直してください。");
                if (prepared.temporary)
                {
                    var ids = (options.meshRules ?? new List<MeshRule>()).Where(rule => rule != null).Select(rule => rule.rendererId)
                        .Concat(options.decimateRendererIds ?? new List<string>())
                        .Concat(options.decimateDisabledRendererIds ?? new List<string>())
                        .Concat(options.decimateLockedRendererIds ?? new List<string>())
                        .Concat(options.excludedObjectIds ?? new List<string>())
                        .Concat(options.disabledPhysBoneIds ?? new List<string>());
                    NdmfReferenceGuard.Check(avatar, prepared.input, ids);
                }
                var workingOptions = options;
                var outputFoldersBefore = ExistingAssetFolderAncestors(workingOptions.outputFolder);
                OptimizationResult result;
                try
                {
                    result = Optimizer.Run(prepared.input, workingOptions,
                        OptimizationPassesForMethod(effectiveMethod, cancellationToken),
                        prepared.generatedAssets,
                        cancellationToken: cancellationToken);
                }
                catch
                {
                    DeleteNewEmptyAssetFolders(workingOptions.outputFolder, outputFoldersBefore);
                    throw;
                }
                AddNdmfResult(result.after, prepared, "追加軽量化");
                if (prepared.outfitApplication != null && result.avatar)
                    result.outfitApplication = prepared.outfitApplication;
                if (result.avatar)
                    result.transformMap = NdmfTransformMap.Capture(avatar, result.avatar);
                if (requestedMethod == AvatarOptimizationMethod.StandaloneAdo)
                    result.after.Add(Severity.Warning, "NDMF_ANALYSIS_FAILED", "",
                        "Standalone ADO が利用できないため、内蔵オプティマイザでコピーを作成しました。");
                if (prepared.temporary != null)
                {
                    var missingRules = MissingRendererIds(prepared.input,
                        (workingOptions.meshRules?.Where(r => r != null).Select(r => r.rendererId) ?? Enumerable.Empty<string>())
                            .Concat((IEnumerable<string>)options.decimateDisabledRendererIds ?? Enumerable.Empty<string>())
                            .Concat((IEnumerable<string>)options.decimateLockedRendererIds ?? Enumerable.Empty<string>()));
                    if (missingRules.Length > 0)
                        result.after.Add(Severity.Warning, "NDMF_MESH_RULES_CHANGED", "",
                            $"NDMF後に{missingRules.Length}件の個別メッシュ設定の参照先が変わりました。確定コピーで対象と設定を確認してください。");
                }
                Notify(new OperationEvent { operation = "optimize", source = avatar,
                                            output = result.avatar, outputPath = result.prefabPath,
                                            report = result.after });
                return result;
                }
            }
            finally
            {
                busy = false;
            }
        }

        internal static OptimizeCopyOperation BeginOptimizeCopy(GameObject avatar,
            OptimizationOptions options, CancellationToken cancellationToken) =>
            BeginOptimizeCopy(avatar, options, null, cancellationToken);

        internal static OptimizeCopyOperation BeginOptimizeCopy(GameObject avatar,
            OptimizationOptions options, VrmExportOptions exportOptions, CancellationToken cancellationToken)
        {
            if (options == null) throw new ArgumentNullException(nameof(options));
            if (!avatar) throw new ArgumentNullException(nameof(avatar));
            cancellationToken.ThrowIfCancellationRequested();
            if (ModularAvatarOutfits.HasAnySetting(exportOptions) &&
                RequiresOutfitFinalizeForOptimizeCopy(avatar, options, exportOptions))
                throw new InvalidOperationException(
                    "MA衣装を反映してください。軽量化コピーを作る前に「MA衣装を反映」で確定コピーを作成してください。");
            var requestedMethod = AvatarOptimizationMethodAdapter.Normalize(options.optimizationMethod);
            if (requestedMethod != AvatarOptimizationMethod.StandaloneAdo ||
                !AvatarOptimizationMethodAdapter.IsStandaloneAdoAvailable() ||
                !AvatarOptimizationMethodAdapter.IsStagedStandaloneAdoAvailable())
                return null;
            if (string.IsNullOrEmpty(options.outputFolder) ||
                !options.outputFolder.StartsWith("Assets/", StringComparison.Ordinal) ||
                options.outputFolder.Contains(".."))
                throw new ArgumentException("出力先はAssets/以下のフォルダーを指定してください。");
            var pending = AvatarOptimizationMethodAdapter.PendingExternalInputs(avatar);
            if (pending.Count > 0)
                throw new InvalidOperationException(
                    "Standalone ADO は専用コピー上でのみ実行できます。入力に未処理の " +
                    string.Join(" / ", pending) + " 設定があります。処理済みコピーを作成・選択してください。");

            var outputFoldersBefore = ExistingAssetFolderAncestors(options.outputFolder);
            var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            try { Enter(); }
            catch
            {
                cancellation.Dispose();
                throw;
            }
            AvatarOptimizationMethodAdapter.StandaloneAdoStagedCopy staged = null;
            try
            {
                staged = AvatarOptimizationMethodAdapter.BeginStandaloneAdoCopy(avatar, options,
                    cancellation.Token);
                if (staged == null)
                {
                    cancellation.Dispose();
                    busy = false;
                    return null;
                }
                return new OptimizeCopyOperation(avatar, options.outputFolder, outputFoldersBefore,
                    cancellation, staged);
            }
            catch
            {
                try { staged?.Dispose(); }
                catch (Exception disposeError) { Debug.LogException(disposeError); }
                DeleteNewEmptyAssetFolders(options.outputFolder, outputFoldersBefore);
                cancellation.Dispose();
                busy = false;
                throw;
            }
        }

        internal sealed class OptimizeCopyOperation : IDisposable
        {
            private readonly GameObject source;
            private readonly string outputFolder;
            private readonly HashSet<string> outputFoldersBefore;
            private readonly CancellationTokenSource cancellation;
            private readonly AvatarOptimizationMethodAdapter.StandaloneAdoStagedCopy staged;
            private OptimizationResult result;
            private bool cancelRequested;
            private bool busyReleased;
            private bool disposed;

            internal OptimizeCopyOperation(GameObject source, string outputFolder,
                HashSet<string> outputFoldersBefore, CancellationTokenSource cancellation,
                AvatarOptimizationMethodAdapter.StandaloneAdoStagedCopy staged)
            {
                this.source = source;
                this.outputFolder = outputFolder;
                this.outputFoldersBefore = outputFoldersBefore;
                this.cancellation = cancellation;
                this.staged = staged;
            }

            internal bool IsFinished { get; private set; }
            internal bool IsCompleted { get; private set; }
            internal bool IsCanceled { get; private set; }
            internal bool IsFaulted { get; private set; }
            internal Exception Error { get; private set; }
            internal OptimizationResult Result => result;
            internal float Progress => IsFinished ? 1f : staged.Progress;
            internal string Stage => IsFinished ? "export/complete" : "export/optimize";

            internal void Cancel()
            {
                if (IsFinished || cancelRequested) return;
                cancelRequested = true;
                try { cancellation.Cancel(); }
                catch (ObjectDisposedException) { }
                try { staged.Cancel(); }
                catch (Exception e) { Debug.LogException(e); }
            }

            internal bool Poll()
            {
                if (IsFinished) return true;
                try
                {
                    if (cancelRequested || cancellation.IsCancellationRequested) staged.Cancel();
                    bool finished = staged.Poll();
                    if (staged.IsCanceled) { Canceled(); return true; }
                    if (staged.IsFaulted) { Failed(staged.Error); return true; }
                    if (cancelRequested || cancellation.IsCancellationRequested)
                    {
                        if (staged.IsFinished || finished)
                        {
                            Canceled();
                            return true;
                        }
                        staged.Cancel();
                        return false;
                    }
                    if (!finished) return false;
                    Complete();
                    return true;
                }
                catch (OperationCanceledException) { Canceled(); return true; }
                catch (Exception e) { Failed(e); return true; }
            }

            private void Complete()
            {
                cancellation.Token.ThrowIfCancellationRequested();
                var copy = staged.OptimizedCopy;
                var prefabPath = staged.PrefabPath;
                if (!copy || string.IsNullOrEmpty(prefabPath))
                    throw new InvalidOperationException(
                        "Standalone ADO が有効な軽量化コピーを返しませんでした。");
                result = new OptimizationResult
                {
                    avatar = copy,
                    prefabPath = prefabPath,
                    reportPath = System.IO.Path.GetDirectoryName(prefabPath)?.Replace('\\', '/') +
                                 "/ado_report.json",
                    before = AvatarAnalyzer.Analyze(source)
                };
                result.after = staged.Report is SHIKI.AvatarOptimization.OptimizationReport report
                    ? AvatarTransmuteOptimizationAdapter.ToAvatarReport(report)
                    : AvatarAnalyzer.Analyze(copy);
                result.transformMap = NdmfTransformMap.Capture(source, copy);
                FinalizeStandaloneAdoCopy(result, cancellation.Token);
                Notify(new OperationEvent
                {
                    operation = "optimize", source = source, output = result.avatar,
                    outputPath = result.prefabPath, report = result.after
                });
                IsCompleted = true;
                IsFinished = true;
                ReleaseBusy();
                TryDisposeStaged();
            }

            private void Canceled()
            {
                IsCanceled = true;
                IsFinished = true;
                ReleaseBusy();
                Cleanup();
            }

            private void Failed(Exception error)
            {
                Error = error ?? new InvalidOperationException(
                    "Standalone ADO のコピー作成に失敗しました。");
                IsFaulted = true;
                IsFinished = true;
                ReleaseBusy();
                Cleanup();
            }

            private void Cleanup()
            {
                string prefabPath = result?.prefabPath;
                GameObject copy = result?.avatar;
                if (string.IsNullOrEmpty(prefabPath) || !copy)
                {
                    try
                    {
                        if (string.IsNullOrEmpty(prefabPath)) prefabPath = staged.PrefabPath;
                        if (!copy) copy = staged.OptimizedCopy;
                    }
                    catch (Exception e) { Debug.LogException(e); }
                }
                TryDisposeStaged();
                try
                {
                    CleanupStandaloneAdoFailure(result, outputFolder, outputFoldersBefore, prefabPath, copy);
                }
                catch (Exception e) { Debug.LogException(e); }
                result = null;
            }

            private void TryDisposeStaged()
            {
                try { staged.Dispose(); }
                catch (Exception e) { Debug.LogException(e); }
            }

            private void ReleaseBusy()
            {
                if (busyReleased) return;
                busyReleased = true;
                busy = false;
            }

            public void Dispose()
            {
                if (disposed) return;
                if (!IsFinished)
                {
                    Cancel();
                    for (int i = 0; i < 8 && !IsFinished; i++) Poll();
                    if (!IsFinished) Canceled();
                }
                disposed = true;
                TryDisposeStaged();
                cancellation.Dispose();
            }
        }

        private static OptimizationResult OptimizeCopyWithStandaloneAdo(GameObject avatar,
            OptimizationOptions options, CancellationToken cancellationToken)
        {
            var outputFoldersBefore = ExistingAssetFolderAncestors(options.outputFolder);
            OptimizationResult result = null;
            try
            {
                result = AvatarOptimizationMethodAdapter.RunStandaloneAdoCopy(avatar, options, cancellationToken);
                return FinalizeStandaloneAdoCopy(result, cancellationToken);
            }
            catch
            {
                CleanupStandaloneAdoFailure(result, options.outputFolder, outputFoldersBefore);
                throw;
            }
        }

        private static OptimizationResult FinalizeStandaloneAdoCopy(OptimizationResult result,
            CancellationToken cancellationToken)
        {
            var passReport = new AvatarReport();
            foreach (var pass in CancellationAwarePasses(Passes, cancellationToken))
                pass.Execute(result.avatar, passReport);
            cancellationToken.ThrowIfCancellationRequested();
            var after = AvatarAnalyzer.Analyze(result.avatar);
            if (result.after?.findings != null) after.findings.AddRange(result.after.findings);
            after.findings.AddRange(passReport.findings);
            result.after = after;
            UnityEditor.PrefabUtility.SaveAsPrefabAsset(result.avatar, result.prefabPath);
            UnityEditor.Undo.RegisterCreatedObjectUndo(result.avatar, "Avatar Transmute: Standalone ADO copy");
            return result;
        }

        private static void CleanupStandaloneAdoFailure(OptimizationResult result, string outputFolder,
            HashSet<string> outputFoldersBefore, string prefabPath = null, GameObject avatar = null)
        {
            if (result?.avatar) UnityEngine.Object.DestroyImmediate(result.avatar);
            else if (avatar) UnityEngine.Object.DestroyImmediate(avatar);
            string outputPrefabPath = string.IsNullOrEmpty(result?.prefabPath)
                ? prefabPath : result.prefabPath;
            if (!string.IsNullOrEmpty(outputPrefabPath))
            {
                string folder = System.IO.Path.GetDirectoryName(outputPrefabPath)?.Replace('\\', '/');
                if (!string.IsNullOrEmpty(folder) && UnityEditor.AssetDatabase.IsValidFolder(folder))
                    UnityEditor.AssetDatabase.DeleteAsset(folder);
            }
            DeleteNewEmptyAssetFolders(outputFolder, outputFoldersBefore);
        }

        private sealed class StripAdoComponentsPass : IAvatarOptimizationPass
        {
            public string Id => "__avatar_transmute_strip_ado";
            public void Execute(GameObject workingCopy, AvatarReport report) =>
                AvatarOptimizationMethodAdapter.SuppressAdoOnWorkingCopy(workingCopy);
        }

        private static IAvatarOptimizationPass[] OptimizationPassesForMethod(AvatarOptimizationMethod method,
            CancellationToken cancellationToken)
        {
            var passes = new List<IAvatarOptimizationPass>(Passes);
            if (AvatarOptimizationMethodAdapter.IsExternal(method))
                passes.Add(new StripAdoComponentsPass());
            return CancellationAwarePasses(passes, cancellationToken);
        }

        private sealed class CancellationCheckpointPass : IAvatarOptimizationPass
        {
            private readonly IAvatarOptimizationPass wrapped;
            private readonly CancellationToken cancellationToken;
            public string Id => wrapped?.Id ?? "__avatar_transmute_cancellation_checkpoint";

            internal CancellationCheckpointPass(IAvatarOptimizationPass wrapped, CancellationToken cancellationToken)
            {
                this.wrapped = wrapped;
                this.cancellationToken = cancellationToken;
            }

            public void Execute(GameObject workingCopy, AvatarReport report)
            {
                cancellationToken.ThrowIfCancellationRequested();
                wrapped?.Execute(workingCopy, report);
                cancellationToken.ThrowIfCancellationRequested();
            }
        }

        private static IAvatarOptimizationPass[] CancellationAwarePasses(
            IEnumerable<IAvatarOptimizationPass> passes, CancellationToken cancellationToken)
        {
            var result = new List<IAvatarOptimizationPass>();
            foreach (var pass in passes ?? Enumerable.Empty<IAvatarOptimizationPass>())
                result.Add(new CancellationCheckpointPass(pass, cancellationToken));
            result.Add(new CancellationCheckpointPass(null, cancellationToken));
            return result.ToArray();
        }
        private sealed class ValidationCacheEntry
        {
            internal string fingerprint;
            internal AvatarReport rawReport;
            internal AvatarReport finalReport;
            internal VrmExportOptions normalizedOptions;
        }
        private static ValidationCacheEntry lastValidation;

        internal static void ClearValidationCache() => lastValidation = null;

        internal static bool TryGetCachedValidation(GameObject avatar, VrmExportOptions options,
            out AvatarReport report)
        {
            report = null;
            var cached = lastValidation;
            if (cached?.finalReport == null || !avatar || options == null) return false;
            string fingerprint = ComputeValidationFingerprint(avatar, options);
            if (fingerprint == null || !string.Equals(fingerprint, cached.fingerprint,
                    StringComparison.Ordinal)) return false;
            report = JsonUtility.FromJson<AvatarReport>(JsonUtility.ToJson(cached.finalReport));
            return report != null;
        }

        private static string ComputeValidationFingerprint(GameObject avatar, VrmExportOptions options)
        {
            if (!avatar || options == null) return null;
            var sb = new System.Text.StringBuilder(1024);
            sb.Append(avatar.GetInstanceID()).Append('|')
              .Append((int)QualitySettings.activeColorSpace).Append('|')
              .Append(JsonUtility.ToJson(options)).Append('|');
            var transforms = avatar.GetComponentsInChildren<Transform>(true);
            sb.Append(transforms.Length).Append('|');
            for (int i = 0; i < transforms.Length; i++)
            {
                var t = transforms[i];
                sb.Append(t.GetInstanceID()).Append(':')
                  .Append(UnityEditor.EditorUtility.GetDirtyCount(t)).Append(':')
                  .Append(t.gameObject.activeSelf ? '1' : '0').Append(':')
                  .Append(t.localPosition.x.GetHashCode()).Append(',')
                  .Append(t.localPosition.y.GetHashCode()).Append(',')
                  .Append(t.localPosition.z.GetHashCode()).Append(',')
                  .Append(t.localRotation.x.GetHashCode()).Append(',')
                  .Append(t.localRotation.y.GetHashCode()).Append(',')
                  .Append(t.localRotation.z.GetHashCode()).Append(',')
                  .Append(t.localRotation.w.GetHashCode()).Append(',')
                  .Append(t.localScale.x.GetHashCode()).Append(',')
                  .Append(t.localScale.y.GetHashCode()).Append(',')
                  .Append(t.localScale.z.GetHashCode()).Append(';');
                var comps = t.GetComponents<Component>();
                sb.Append(comps.Length).Append('[');
                for (int c = 0; c < comps.Length; c++)
                {
                    var comp = comps[c];
                    if (!comp) { sb.Append("0,"); continue; }
                    sb.Append(comp.GetInstanceID()).Append(':')
                      .Append(UnityEditor.EditorUtility.GetDirtyCount(comp));
                    if (comp is Renderer r)
                    {
                        sb.Append(r.enabled ? 'E' : 'D');
                        var mesh = AvatarAnalyzer.MeshOf(r);
                        if (mesh) sb.Append('M').Append(mesh.GetInstanceID()).Append(':').Append(UnityEditor.EditorUtility.GetDirtyCount(mesh));
                        var mats = r.sharedMaterials;
                        for (int m = 0; m < mats.Length; m++)
                        {
                            var mat = mats[m];
                            sb.Append('T').Append(mat ? mat.GetInstanceID() : 0).Append(':').Append(mat ? UnityEditor.EditorUtility.GetDirtyCount(mat) : 0);
                        }
                        if (r is SkinnedMeshRenderer smr && mesh)
                        {
                            int bsc = mesh.blendShapeCount;
                            for (int b = 0; b < bsc; b++)
                            {
                                float w = smr.GetBlendShapeWeight(b);
                                if (w != 0f) sb.Append('B').Append(b).Append('=').Append(w.GetHashCode());
                            }
                        }
                    }
                    sb.Append(',');
                }
                sb.Append("];");
            }
            using (var sha = System.Security.Cryptography.SHA256.Create())
                return Convert.ToBase64String(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(sb.ToString())));
        }

        internal static ValidateVrmOperation BeginValidateVrm(GameObject avatar, VrmExportOptions options)
        {
            if (options == null) throw new ArgumentNullException(nameof(options));
            var method = AvatarOptimizationMethodAdapter.Normalize(options.optimizationMethod);
            var snapshot = JsonUtility.FromJson<VrmExportOptions>(JsonUtility.ToJson(options));
            return new ValidateVrmOperation(avatar, options, snapshot, method);
        }

        internal sealed class ValidateVrmOperation : IDisposable
        {
            private readonly GameObject avatar;
            private readonly VrmExportOptions rawOptions;
            private readonly VrmExportOptions options;
            private readonly AvatarOptimizationMethod method;
            private readonly IEnumerator<int> steps;
            private PreparedNdmfInput prepared;
            private List<string> repaired;
            private GameObject repairedInput;
            private GameObject resolvedInput;
            private AvatarReport result;
            private float? progressFraction;
            private string stage = "validate";
            private bool cancelRequested;
            private bool disposed;

            internal ValidateVrmOperation(GameObject avatar, VrmExportOptions rawOptions,
                VrmExportOptions options, AvatarOptimizationMethod method)
            {
                this.avatar = avatar;
                this.rawOptions = rawOptions;
                this.options = options;
                this.method = method;
                steps = Run();
            }

            internal bool IsFinished { get; private set; }
            internal bool IsCompleted { get; private set; }
            internal bool IsCanceled { get; private set; }
            internal bool IsFaulted { get; private set; }
            internal Exception Error { get; private set; }
            internal AvatarReport Result => result;
            internal float? Progress => IsFinished ? 1f : progressFraction;
            internal string Stage => stage;

            internal AvatarReport RunSynchronously()
            {
                while (!Poll()) { }
                if (IsFaulted)
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(Error).Throw();
                if (IsCanceled)
                    throw new OperationCanceledException("VRM検証をキャンセルしました。");
                return result;
            }

            internal void Cancel()
            {
                if (IsFinished || cancelRequested) return;
                cancelRequested = true;
            }

            internal bool Poll()
            {
                if (IsFinished) return true;
                if (cancelRequested) { Canceled(); return true; }
                try
                {
                    long deadline = System.Diagnostics.Stopwatch.GetTimestamp() +
                                    (long)(System.Diagnostics.Stopwatch.Frequency * 0.004);
                    while (true)
                    {
                        if (cancelRequested) { Canceled(); return true; }
                        bool moved = steps.MoveNext();
                        if (cancelRequested) { Canceled(); return true; }
                        if (!moved) { Completed(); return true; }
                        if (System.Diagnostics.Stopwatch.GetTimestamp() >= deadline) return false;
                    }
                }
                catch (OperationCanceledException) { Canceled(); return true; }
                catch (Exception e) { Failed(e); return true; }
            }

            private IEnumerator<int> Run()
            {
                yield return 0;
                prepared = PrepareConditionalNdmf(avatar, options.ndmfPcPlatform,
                    options.autoBakeModularAvatar, options.materialRules, method: method,
                    outfitOptions: options);
                var effectiveOptions = ForPreparedInput(avatar, prepared, options);
                if (prepared.temporary)
                    NdmfReferenceGuard.Check(avatar, prepared.input,
                        NdmfReferenceGuard.ExportReferences(effectiveOptions), prepared.modularAvatar);
                repaired = new List<string>();
                repairedInput = NonFiniteScaleRepair.Prepare(prepared.input, repaired);
                repairedInput = PreserveScaleRepairInputName(prepared.input, repairedInput);
                var validatedOptions = JsonUtility.FromJson<VrmExportOptions>(JsonUtility.ToJson(effectiveOptions));
                var appearance = new AvatarReport();
                resolvedInput = VrcInitialState.PrepareWithOptions(repairedInput, validatedOptions.applyVrcInitialState,
                    appearance, validatedOptions, false, prepared.outfitApplication?.applied);
                AvatarReport rawReport = null;
                var validation = VrmExporter.ValidateStaged(resolvedInput ?? repairedInput, validatedOptions)
                    .GetEnumerator();
                try
                {
                    while (true)
                    {
                        if (!validation.MoveNext()) break;
                        var progress = validation.Current;
                        progressFraction = progress.fraction;
                        if (progress.isComplete) rawReport = progress.report;
                        yield return 0;
                    }
                }
                finally { validation.Dispose(); }
                if (rawReport == null)
                    throw new InvalidOperationException("VRM validation did not produce a report.");
                rawReport.findings.AddRange(appearance.findings);
                ValidationCacheEntry updatedCache = null;
                if (!prepared.temporary && !rawReport.HasErrors)
                {
                    string fingerprint = ComputeValidationFingerprint(avatar, rawOptions);
                    if (fingerprint != null)
                        updatedCache = new ValidationCacheEntry
                        {
                            fingerprint = fingerprint,
                            rawReport = JsonUtility.FromJson<AvatarReport>(JsonUtility.ToJson(rawReport)),
                            normalizedOptions = JsonUtility.FromJson<VrmExportOptions>(
                                JsonUtility.ToJson(validatedOptions))
                        };
                }
                else lastValidation = null;
                NonFiniteScaleRepair.Report(rawReport, repaired);
                AddNdmfResult(rawReport, prepared, "VRM出力を検証");
                AvatarOptimizationMethodAdapter.AddMethodFindings(prepared.input, rawReport, method,
                    externalAlreadyApplied: prepared.temporary != null);
                if (updatedCache != null)
                {
                    updatedCache.finalReport = JsonUtility.FromJson<AvatarReport>(JsonUtility.ToJson(rawReport));
                    lastValidation = updatedCache;
                }
                progressFraction = 1f;
                result = rawReport;
            }

            private void Completed()
            {
                IsCompleted = true;
                IsFinished = true;
                Cleanup();
            }

            private void Canceled()
            {
                IsCanceled = true;
                IsFinished = true;
                Cleanup();
            }

            private void Failed(Exception error)
            {
                Error = error ?? new InvalidOperationException("VRM検証に失敗しました。");
                IsFaulted = true;
                IsFinished = true;
                Cleanup();
            }

            private void Cleanup()
            {
                try { steps.Dispose(); }
                catch (Exception e) { Debug.LogException(e); }
                try
                {
                    if (resolvedInput && resolvedInput != repairedInput)
                        UnityEngine.Object.DestroyImmediate(resolvedInput);
                }
                catch (Exception e) { Debug.LogException(e); }
                resolvedInput = null;
                try
                {
                    if (repairedInput && repairedInput != prepared?.input)
                        UnityEngine.Object.DestroyImmediate(repairedInput);
                }
                catch (Exception e) { Debug.LogException(e); }
                repairedInput = null;
                try { prepared?.Dispose(); }
                catch (Exception e) { Debug.LogException(e); }
                prepared = null;
            }

            public void Dispose()
            {
                if (disposed) return;
                disposed = true;
                if (IsFinished) return;
                Cancel();
                IsCanceled = true;
                IsFinished = true;
                Cleanup();
            }
        }

        public static AvatarReport ValidateVrm(GameObject avatar, VrmExportOptions options)
        {
            var operation = BeginValidateVrm(avatar, options);
            try { return operation.RunSynchronously(); }
            finally { operation.Dispose(); }
        }
        public static ExportResult ExportVrm(GameObject avatar, VrmExportOptions options,
                                             string absolutePath)
        {
            return ExportVrmCore(avatar, options, absolutePath, null);
        }

        // Internal UI route. Public API callers retain the unchanged overload and no implicit
        // progress UI or cancellation behavior.
        internal static ExportResult ExportVrmWithProgress(GameObject avatar, VrmExportOptions options,
            string absolutePath, Func<string, bool, bool> reportProgress)
        {
            return ExportVrmCore(avatar, options, absolutePath,
                new ExportProgressContext(reportProgress));
        }

        private static ExportResult ExportVrmCore(GameObject avatar, VrmExportOptions options,
            string absolutePath, ExportProgressContext progress)
        {
            if (options == null) throw new ArgumentNullException(nameof(options));
            var rawOptions = options;
            var method = AvatarOptimizationMethodAdapter.Normalize(options.optimizationMethod);
            Enter();
            try
            {
                ExportProgressContext.SetStage(progress, "export/prepare-ndmf");
                using (var prepared = PrepareConditionalNdmf(avatar, options?.ndmfPcPlatform ?? true,
                           options?.autoBakeModularAvatar ?? true, options?.materialRules, method: method,
                           outfitOptions: options))
                {
                    options = ForPreparedInput(avatar, prepared, options);
                    if (prepared.temporary) NdmfReferenceGuard.Check(avatar, prepared.input, NdmfReferenceGuard.ExportReferences(options), prepared.modularAvatar);
                    AvatarReport prevalidatedReport = null;
                    VrmExportOptions prevalidatedOptions = null;
                    if (!prepared.temporary && lastValidation != null)
                    {
                        string fp = ComputeValidationFingerprint(avatar, rawOptions);
                        if (fp != null && string.Equals(fp, lastValidation.fingerprint, StringComparison.Ordinal))
                        {
                            prevalidatedReport = lastValidation.rawReport;
                            prevalidatedOptions = lastValidation.normalizedOptions;
                        }
                    }
                    return ExportPreparedInput(avatar, prepared, options, absolutePath, progress,
                        method, prevalidatedReport, prevalidatedOptions);
                }
            }
            finally
            {
                CompleteExportResources();
            }
        }

        internal static ExportVrmOperation BeginExportVrmWithProgress(GameObject avatar,
            VrmExportOptions options, string absolutePath, Func<string, bool, bool> reportProgress)
        {
            if (options == null) throw new ArgumentNullException(nameof(options));
            if (!avatar) throw new ArgumentNullException(nameof(avatar));
            var snapshot = JsonUtility.FromJson<VrmExportOptions>(JsonUtility.ToJson(options));
            var method = AvatarOptimizationMethodAdapter.Normalize(snapshot.optimizationMethod);
            Enter();
            try
            {
                return new ExportVrmOperation(avatar, snapshot, absolutePath, method, reportProgress);
            }
            catch
            {
                busy = false;
                throw;
            }
        }

        internal sealed partial class ExportVrmOperation : IDisposable
        {
            private readonly GameObject avatar;
            private readonly VrmExportOptions options;
            private readonly string absolutePath;
            private readonly AvatarOptimizationMethod method;
            private readonly ExportProgressContext progress;
            private readonly IEnumerator<VrmExportStep> steps;
            private readonly VrmExportStagedState state;
            private Task<GlbBuildResult> pendingBuild;
            private VrmExportGlbRequest pendingGlb;
            private Task pendingWrite;
            private VrmExportWriteRequest pendingWriteRequest;
            private Vrm.Vrm0Spec.PhysBoneLiveCaptureRequest pendingLiveCapture;
            private ExportResult result;
            private string stage = "export/prepare-ndmf";
            private float? progressFraction;
            private bool cancelRequested;
            private bool outputCommitted;
            private bool busyReleased;
            private bool disposed;

            internal ExportVrmOperation(GameObject avatar, VrmExportOptions options, string absolutePath,
                AvatarOptimizationMethod method, Func<string, bool, bool> reportProgress,
                OptimizationOptions combinedOptimization = null)
            {
                this.avatar = avatar;
                this.options = options;
                this.absolutePath = absolutePath;
                this.method = method;
                this.combinedOptimization = combinedOptimization;
                state = new VrmExportStagedState();
                progress = new ExportProgressContext((value, canCancel) =>
                {
                    stage = value;
                    return reportProgress != null && reportProgress(value, canCancel);
                });
                steps = Run();
            }

            internal bool IsFinished { get; private set; }
            internal bool IsCompleted { get; private set; }
            internal bool IsCanceled { get; private set; }
            internal bool IsFaulted { get; private set; }
            internal Exception Error { get; private set; }
            internal ExportResult Result => result;
            internal string Stage => stage ?? "export/prepare-ndmf";
            internal float? Progress => progressFraction;

            private IEnumerator<VrmExportStep> RunStandard()
            {
                PreparedNdmfInput prepared = null;
                try
                {
                    yield return VrmExportStep.Work;
                    ExportProgressContext.SetStage(progress, "export/prepare-ndmf");
                    prepared = PrepareConditionalNdmf(avatar, options.ndmfPcPlatform,
                        options.autoBakeModularAvatar, options.materialRules,
                        progress.CancellationToken, method, outfitOptions: options);
                    yield return VrmExportStep.Work;
                    var effectiveOptions = ForPreparedInput(avatar, prepared, options);
                    if (prepared.temporary)
                        NdmfReferenceGuard.Check(avatar, prepared.input,
                            NdmfReferenceGuard.ExportReferences(effectiveOptions),
                            prepared.modularAvatar);
                    yield return VrmExportStep.Work;
                    AvatarReport prevalidatedReport = null;
                    VrmExportOptions prevalidatedOptions = null;
                    if (!prepared.temporary && lastValidation != null)
                    {
                        string fp = ComputeValidationFingerprint(avatar, options);
                        if (fp != null && string.Equals(fp, lastValidation.fingerprint,
                                StringComparison.Ordinal))
                        {
                            prevalidatedReport = lastValidation.rawReport;
                            prevalidatedOptions = lastValidation.normalizedOptions;
                        }
                    }
                    var inner = ExportPreparedInputStaged(avatar, prepared, effectiveOptions,
                        absolutePath, progress, method, prevalidatedReport, prevalidatedOptions,
                        state);
                    try
                    {
                        while (inner.MoveNext())
                            yield return inner.Current;
                    }
                    finally { inner.Dispose(); }
                    result = state.Result;
                    if (result == null)
                        throw new InvalidOperationException("VRM出力結果を生成できませんでした。");
                }
                finally
                {
                    prepared?.Dispose();
                }
            }

            internal void Cancel()
            {
                if (IsFinished || cancelRequested) return;
                cancelRequested = true;
                try { progress.Cancel(); }
                catch (ObjectDisposedException) { }
            }

            internal bool Poll()
            {
                if (IsFinished) return true;
                try
                {
                    long deadline = System.Diagnostics.Stopwatch.GetTimestamp() +
                                    (long)(System.Diagnostics.Stopwatch.Frequency * 0.008);
                    while (true)
                    {
                        if (pendingLiveCapture != null)
                        {
                            // Ultra: wait for the Play Mode capture (it reverts the scene itself)
                            if (progress.CancellationToken.IsCancellationRequested) pendingLiveCapture.Abort();
                            if (!pendingLiveCapture.IsDone) return false;
                            pendingLiveCapture = null;
                            continue;
                        }
                        if (!outputCommitted && progress.CancellationToken.IsCancellationRequested)
                            progress.CancellationToken.ThrowIfCancellationRequested();
                        if (pendingBuild != null)
                        {
                            if (!pendingBuild.IsCompleted) return false;
                            var built = pendingBuild.GetAwaiter().GetResult();
                            pendingBuild = null;
                            if (pendingGlb == null)
                                throw new InvalidOperationException(
                                    "GLBビルド要求の対応が失われました。");
                            pendingGlb.Result = built;
                            pendingGlb = null;
                            continue;
                        }
                        if (pendingWrite != null)
                        {
                            if (!pendingWrite.IsCompleted) return false;
                            pendingWrite.GetAwaiter().GetResult();
                            pendingWrite = null;
                            var write = pendingWriteRequest;
                            pendingWriteRequest = null;
                            if (write == null)
                                throw new InvalidOperationException(
                                    "ファイル書き込み要求の対応が失われました。");
                            VrmExportFileWriter.Commit(write);
                            outputCommitted = write.Committed;
                            continue;
                        }
                        if (!steps.MoveNext())
                        {
                            Complete();
                            return true;
                        }
                        var step = steps.Current;
                        progressFraction = step?.Fraction;
                        if (step?.Payload is VrmExportGlbRequest glb)
                        {
                            pendingGlb = glb;
                            var token = progress.CancellationToken;
                            pendingBuild = Task.Run(() => glb.Snapshot.Build(token), token);
                            continue;
                        }
                        if (step?.Payload is VrmExportWriteRequest writeRequest)
                        {
                            pendingWriteRequest = writeRequest;
                            var token = writeRequest.CancellationToken;
                            pendingWrite = Task.Run(
                                () => VrmExportFileWriter.WriteTemporary(writeRequest), token);
                            continue;
                        }
                        if (step?.Payload is Vrm.Vrm0Spec.PhysBoneLiveCaptureRequest liveCapture)
                        {
                            if (liveCapture.TryStart() && !liveCapture.IsDone) pendingLiveCapture = liveCapture;
                            return false;
                        }
                        if (System.Diagnostics.Stopwatch.GetTimestamp() >= deadline) return false;
                    }
                }
                catch (OperationCanceledException) { Canceled(); return true; }
                catch (Exception e) { Failed(e); return true; }
            }

            private void Complete()
            {
                result = state.Result;
                if (result == null)
                    throw new InvalidOperationException("VRM出力結果を生成できませんでした。");
                IsCompleted = true;
                IsFinished = true;
                try { steps.Dispose(); }
                catch (Exception e) { Debug.LogException(e); }
                ReleaseBusy();
                try { CompleteExportResources(); }
                catch (Exception e) { Debug.LogException(e); }
            }

            private void Canceled()
            {
                IsCanceled = true;
                IsFinished = true;
                CleanupPending();
                try { steps.Dispose(); }
                catch (Exception e) { Debug.LogException(e); }
                ReleaseBusy();
                try { CompleteExportResources(); }
                catch (Exception e) { Debug.LogException(e); }
            }

            private void Failed(Exception error)
            {
                if (error != null && state.BuildStarted && !state.BuildCompleted &&
                    !(error is AvatarTransmuteExportException) &&
                    !(error is OperationCanceledException))
                {
                    try
                    {
                        error = VrmExporter.DecorateBuildFailure(avatar,
                            state.Options ?? options, state, error);
                    }
                    catch (Exception decorateError) { Debug.LogException(decorateError); }
                }
                Error = error ?? new InvalidOperationException(
                    "VRM出力に失敗しました。");
                IsFaulted = true;
                IsFinished = true;
                CleanupPending();
                try { steps.Dispose(); }
                catch (Exception e) { Debug.LogException(e); }
                ReleaseBusy();
                try { CompleteExportResources(); }
                catch (Exception e) { Debug.LogException(e); }
            }

            private void CleanupPending()
            {
                var writeRequest = pendingWriteRequest;
                var writeTask = pendingWrite;
                pendingWrite = null;
                pendingWriteRequest = null;
                pendingGlb = null;
                pendingBuild = null;
                result = null;
                if (writeRequest != null)
                {
                    if (writeTask == null || writeTask.IsCompleted)
                        VrmExportFileWriter.DeleteTemporary(writeRequest);
                    else
                        writeTask.ContinueWith(
                            _ => VrmExportFileWriter.DeleteTemporary(writeRequest),
                            TaskScheduler.Default);
                }
            }

            private void ReleaseBusy()
            {
                if (busyReleased) return;
                busyReleased = true;
                busy = false;
            }

            public void Dispose()
            {
                if (disposed) return;
                disposed = true;
                if (!IsFinished)
                {
                    Cancel();
                    IsCanceled = true;
                    IsFinished = true;
                    CleanupPending();
                    try { steps.Dispose(); }
                    catch (Exception e) { Debug.LogException(e); }
                    ReleaseBusy();
                    try { CompleteExportResources(); }
                    catch (Exception e) { Debug.LogException(e); }
                }
            }
        }

        /// <summary>
        /// Combined one-shot flow for the UI: the configured optimization backend runs on the
        /// temporary NDMF-prepared input, then that copy is exported directly. No persistent
        /// Scene copy or optimization artifacts are left behind.
        /// </summary>
        internal static ExportResult ExportVrmOptimizedWithProgress(GameObject avatar, VrmExportOptions options,
            OptimizationOptions optimization, string absolutePath, Func<string, bool, bool> reportProgress)
        {
            if (options == null) throw new ArgumentNullException(nameof(options));
            if (optimization == null) throw new ArgumentNullException(nameof(optimization));
            var progress = new ExportProgressContext(reportProgress);
            var outputFoldersBefore = ExistingAssetFolderAncestors(optimization.outputFolder);
            var method = AvatarOptimizationMethodAdapter.Normalize(optimization.optimizationMethod);
            var prepareMethod = method == AvatarOptimizationMethod.StandaloneAdo
                ? AvatarOptimizationMethod.Legacy : method;
            var suppressAdoDuringNdmf = method == AvatarOptimizationMethod.StandaloneAdo;
            OptimizationResult optimized = null;
            var optimizationInputs = new List<GameObject>();
            var repairedBeforeOptimization = new List<string>();
            var appearanceBeforeOptimization = new AvatarReport();
            Enter();
            try
            {
                ExportProgressContext.SetStage(progress, "export/prepare-ndmf");
                using (var prepared = PrepareConditionalNdmf(avatar, optimization.ndmfPcPlatform,
                           options.autoBakeModularAvatar, options.materialRules, progress.CancellationToken,
                           prepareMethod, suppressAdoDuringNdmf, outfitOptions: options))
                {
                    options = ForPreparedInput(avatar, prepared, options);
                    if (prepared.temporary)
                    {
                        NdmfReferenceGuard.Check(avatar, prepared.input, NdmfReferenceGuard.ExportReferences(options),
                            prepared.modularAvatar);
                        var optimizationIds = OptimizationReferenceIds(optimization);
                        if (optimizationIds.Any())
                            NdmfReferenceGuard.Check(avatar, prepared.input, optimizationIds);
                    }
                    ExportProgressContext.SetStage(progress, "export/optimize");
                    progress.CancellationToken.ThrowIfCancellationRequested();
                    var optimizationInput = PrepareCombinedOptimizationInput(prepared.input, options,
                        repairedBeforeOptimization, appearanceBeforeOptimization, optimizationInputs,
                        prepared.outfitApplication?.applied);
                    optimized = RunOptimizationForExport(optimizationInput, optimization, method,
                        progress.CancellationToken);
                    return ExportPreparedInput(avatar, prepared, options, absolutePath, progress,
                        method, null, null, optimized.avatar, applyVrcInitialState: false,
                        preAppliedAppearance: appearanceBeforeOptimization,
                        preAppliedRepair: repairedBeforeOptimization, optimizationResult: optimized);
                }
            }
            finally
            {
                try
                {
                    if (optimized?.avatar) UnityEngine.Object.DestroyImmediate(optimized.avatar);
                }
                finally
                {
                    try
                    {
                        for (int i = optimizationInputs.Count - 1; i >= 0; i--)
                            if (optimizationInputs[i]) UnityEngine.Object.DestroyImmediate(optimizationInputs[i]);
                        optimizationInputs.Clear();
                    }
                    finally
                    {
                        try
                        {
                            string folder = optimized?.generatedFolder;
                            if (!string.IsNullOrEmpty(folder)) UnityEditor.AssetDatabase.DeleteAsset(folder);
                            DeleteNewEmptyAssetFolders(optimization.outputFolder, outputFoldersBefore);
                        }
                        finally
                        {
                            CompleteExportResources();
                        }
                    }
                }
            }
        }

        private static GameObject PrepareCombinedOptimizationInput(GameObject source, VrmExportOptions options,
            List<string> repaired, AvatarReport appearance, List<GameObject> transientInputs,
            IList<ModularAvatarOutfits.AppliedState> appliedOutfits = null)
        {
            var input = source;
            var repairedInput = NonFiniteScaleRepair.Prepare(input, repaired);
            if (repairedInput != input)
            {
                repairedInput = PreserveScaleRepairInputName(input, repairedInput);
                transientInputs.Add(repairedInput);
                input = repairedInput;
            }
            var resolved = VrcInitialState.PrepareWithOptions(input, options?.applyVrcInitialState ?? true,
                appearance, options, false, appliedOutfits);
            if (resolved != input)
            {
                transientInputs.Add(resolved);
                input = resolved;
            }
            if (input == source)
            {
                var clone = UnityEngine.Object.Instantiate(source, source.transform.parent, false);
                clone.name = source.name;
                transientInputs.Add(clone);
                input = clone;
            }
            return input;
        }

        private static IEnumerable<string> OptimizationReferenceIds(OptimizationOptions options)
        {
            if (options == null) return Enumerable.Empty<string>();
            return (options.meshRules ?? new List<MeshRule>())
                .Where(rule => rule != null).Select(rule => rule.rendererId)
                .Concat(options.decimateRendererIds ?? new List<string>())
                .Concat(options.decimateDisabledRendererIds ?? new List<string>())
                .Concat(options.decimateLockedRendererIds ?? new List<string>())
                .Concat(options.excludedObjectIds ?? new List<string>())
                .Concat(options.disabledPhysBoneIds ?? new List<string>())
                .Where(id => !string.IsNullOrEmpty(id))
                .Distinct();
        }

        private static OptimizationResult RunOptimizationForExport(GameObject input,
            OptimizationOptions options, AvatarOptimizationMethod requestedMethod,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var method = AvatarOptimizationMethodAdapter.Normalize(requestedMethod);
            var workingOptions = JsonUtility.FromJson<OptimizationOptions>(JsonUtility.ToJson(options));
            if (method == AvatarOptimizationMethod.StandaloneAdo &&
                AvatarOptimizationMethodAdapter.IsStandaloneAdoAvailable())
            {
                var pending = AvatarOptimizationMethodAdapter.PendingExternalInputs(input);
                if (pending.Count > 0)
                    throw new InvalidOperationException(
                        "Standalone ADO は専用コピー上でのみ実行できます。未処理の " +
                        string.Join(" / ", pending) + " 設定が残っています。");
                var result = OptimizeCopyWithStandaloneAdo(input, workingOptions, cancellationToken);
                result.generatedFolder = System.IO.Path.GetDirectoryName(result.prefabPath)?.Replace('\\', '/');
                return result;
            }
            var effectiveMethod = method == AvatarOptimizationMethod.StandaloneAdo
                ? AvatarOptimizationMethod.Legacy : method;
            var fallback = Optimizer.Run(input, workingOptions,
                OptimizationPassesForMethod(effectiveMethod, cancellationToken), null,
                cancellationToken, persistResult: false);
            if (method == AvatarOptimizationMethod.StandaloneAdo)
                fallback.after.Add(Severity.Warning, "NDMF_ANALYSIS_FAILED", "",
                    "Standalone ADO が利用できないため、内蔵オプティマイザで軽量化しました。");
            return fallback;
        }

        private static ExportResult ExportPreparedInput(GameObject avatar, PreparedNdmfInput prepared,
            VrmExportOptions options, string absolutePath, ExportProgressContext progress,
            AvatarOptimizationMethod method, AvatarReport prevalidatedReport,
            VrmExportOptions prevalidatedOptions, GameObject inputOverride = null,
            bool applyVrcInitialState = true, AvatarReport preAppliedAppearance = null,
            List<string> preAppliedRepair = null, OptimizationResult optimizationResult = null)
        {
            var state = new VrmExportStagedState();
            var iterator = ExportPreparedInputStaged(avatar, prepared, options, absolutePath, progress,
                method, prevalidatedReport, prevalidatedOptions, state, inputOverride,
                applyVrcInitialState, preAppliedAppearance, preAppliedRepair, optimizationResult);
            VrmExporter.RunSynchronously(iterator, progress);
            if (state.Result == null)
                throw new InvalidOperationException("VRM出力結果を生成できませんでした。");
            return state.Result;
        }

        private static IEnumerator<VrmExportStep> ExportPreparedInputStaged(GameObject avatar,
            PreparedNdmfInput prepared, VrmExportOptions options, string absolutePath,
            ExportProgressContext progress, AvatarOptimizationMethod method,
            AvatarReport prevalidatedReport, VrmExportOptions prevalidatedOptions,
            VrmExportStagedState state, GameObject inputOverride = null,
            bool applyVrcInitialState = true, AvatarReport preAppliedAppearance = null,
            List<string> preAppliedRepair = null, OptimizationResult optimizationResult = null)
        {
            var sourceInput = inputOverride ?? prepared.input;
            var repaired = new List<string>();
            GameObject input = null;
            GameObject resolved = null;
            try
            {
                input = NonFiniteScaleRepair.Prepare(sourceInput, repaired);
                input = PreserveScaleRepairInputName(sourceInput, input);
                yield return VrmExportStep.Work;
                var appearance = preAppliedAppearance ?? new AvatarReport();
                if (preAppliedRepair != null && preAppliedRepair.Count > 0)
                    NonFiniteScaleRepair.Report(appearance, preAppliedRepair);
                if (applyVrcInitialState)
                    resolved = VrcInitialState.PrepareWithOptions(input, options.applyVrcInitialState, appearance, options,
                        false, prepared.outfitApplication?.applied);
                yield return VrmExportStep.Work;
                var exportedRoot = resolved ?? input;
                var inner = VrmExporter.ExportStaged(exportedRoot, options, absolutePath, appearance,
                    progress, prevalidatedReport, prevalidatedOptions, state);
                try
                {
                    while (inner.MoveNext())
                        yield return inner.Current;
                }
                finally { inner.Dispose(); }
                var result = state.Result;
                if (result == null)
                    throw new InvalidOperationException("VRM出力結果を生成できませんでした。");
                int findingsBeforePost = result.report.findings.Count;
                if (optimizationResult != null)
                {
                    if (optimizationResult.after?.findings != null)
                        result.report.findings.AddRange(optimizationResult.after.findings);
                    result.report.Add(Severity.Info, "OPTIMIZED_EXPORT", "",
                        Localizer.Format("ui.next.optimized_export_summary",
                            optimizationResult.before?.triangles ?? 0, optimizationResult.after?.triangles ?? 0));
                }
                NonFiniteScaleRepair.Report(result.report, repaired);
                AddNdmfResult(result.report, prepared, options.vrmVersion == VrmSpecVersion.Vrm0
                    ? "VRM 0.xへ出力" : "VRM 1.0へ出力");
                AvatarOptimizationMethodAdapter.AddMethodFindings(prepared.input, result.report, method,
                    externalAlreadyApplied: prepared.temporary != null);
                if (options.vrmVersion == VrmSpecVersion.Vrm1 && options.createVrm1Prefab)
                {
                    try { ExportProgressContext.SetStage(progress, "export/prefab"); VrmPrefabBuilder.CreateForExport(result); }
                    catch (Exception ex)
                    {
                        result.report.Add(Severity.Warning, "VRM_PREFAB_NOT_CREATED", result.filePath,
                            "VRMは保存済みですがPrefabを生成できませんでした: " + ex.Message);
                    }
                    yield return VrmExportStep.Work;
                }
                if (options.runRoundTripInspection)
                {
                    try { ExportProgressContext.SetStage(progress, "export/roundtrip"); VrmRoundTripInspector.Inspect(exportedRoot, options, result); }
                    catch (Exception ex)
                    {
                        result.report.Add(Severity.Warning, "ROUNDTRIP_INSPECTION_INCOMPLETE", result.filePath,
                            "VRMは保存済みですが、再読込検査を完了できませんでした: " + ex.Message);
                    }
                    yield return VrmExportStep.Work;
                }
                if (!string.IsNullOrEmpty(result.reportPath) && result.report.findings.Count != findingsBeforePost)
                    try { System.IO.File.WriteAllText(result.reportPath, AvatarTransmute.ThirdParty.Newtonsoft.Json.JsonConvert.SerializeObject(result.report, AvatarTransmute.ThirdParty.Newtonsoft.Json.Formatting.Indented)); }
                    catch (Exception ex)
                    {
                        result.report.Add(Severity.Warning, "REPORT_UPDATE_FAILED", result.reportPath,
                            "VRMは保存済みですが、追加の検査結果をレポートへ追記できませんでした: " + ex.Message + " 結果欄からJSONを別名保存してください。");
                    }

                ExportProgressContext.SetStage(progress, "export/complete");
                Notify(new OperationEvent { operation = "export-vrm", source = avatar,
                                            outputPath = result.filePath, report = result.report });
            }
            finally
            {
                if (resolved && resolved != input) UnityEngine.Object.DestroyImmediate(resolved);
                if (input != null && input != sourceInput) UnityEngine.Object.DestroyImmediate(input);
            }
        }

        private static void CompleteExportResources()
        {
            // Material export caches retain managed image data and can otherwise survive
            // exceptional/cancelled paths that bypass the exporter's normal completion.
            try { MaterialTiming.CompleteExport(); }
            finally
            {
                try { MaterialAtlasOptimizer.ClearCache(); }
                finally { busy = false; }
            }
        }
        internal static bool RequiresOutfitFinalizeForOptimizeCopy(GameObject avatar,
            OptimizationOptions optimization, VrmExportOptions exportOptions)
        {
            if (!ModularAvatarOutfits.HasAnySetting(exportOptions)) return false;
            var method = AvatarOptimizationMethodAdapter.Normalize(
                optimization?.optimizationMethod ?? AvatarOptimizationMethod.Legacy);
            if (method == AvatarOptimizationMethod.StandaloneAdo) return true;
            bool hasModularAvatar = avatar && ModularAvatarBake.HasModularAvatarComponents(avatar);
            bool hasMeshia = avatar && ModularAvatarBake.HasMeshiaComponents(avatar);
            bool hasAao = avatar && ModularAvatarBake.HasAvatarOptimizerComponents(avatar);
            bool bake = exportOptions != null && exportOptions.autoBakeModularAvatar;
            bool applies = AvatarOptimizationMethodAdapter.ShouldApplyExternalNdmf(method,
                hasModularAvatar || ModularAvatarOutfits.HasAnySetting(exportOptions), hasMeshia, hasAao, bake);
            return !applies || !AvatarOptimizationMethodAdapter.IsNdmfAvailable();
        }

        /// <summary>MA/Meshia/AAOの公式NDMF手動ベイクを実行し、処理済みのシーンコピーを返します。</summary>
        public static GameObject BakeModularAvatarCopy(GameObject avatar) => BakeModularAvatarCopy(avatar, true);
        public static GameObject BakeModularAvatarCopy(GameObject avatar, bool ndmfPcPlatform) =>
            BakeModularAvatarCopy(avatar, ndmfPcPlatform, null);
        public static GameObject BakeModularAvatarCopy(GameObject avatar, bool ndmfPcPlatform,
            VrmExportOptions outfitOptions) =>
            BakeModularAvatarCopyTracked(avatar, ndmfPcPlatform, outfitOptions, out _, out _, out _);

        internal static GameObject BakeModularAvatarCopyTracked(GameObject avatar, bool ndmfPcPlatform,
            VrmExportOptions outfitOptions, out ModularAvatarBake.GeneratedAssets generatedAssets,
            out ModularAvatarOutfits.Application outfitApplication) =>
            BakeModularAvatarCopyTracked(avatar, ndmfPcPlatform, outfitOptions, out generatedAssets,
                out outfitApplication, out _);

        internal static GameObject BakeModularAvatarCopyTracked(GameObject avatar, bool ndmfPcPlatform,
            VrmExportOptions outfitOptions, out ModularAvatarBake.GeneratedAssets generatedAssets,
            out ModularAvatarOutfits.Application outfitApplication, out NdmfTransformMap transformMap)
        {
            generatedAssets = null;
            outfitApplication = new ModularAvatarOutfits.Application();
            transformMap = null;
            GameObject copy = null;
            Enter();
            try
            {
                bool forced = false;
                copy = ModularAvatarBake.Run(avatar, true, ndmfPcPlatform, value => forced = value,
                    out generatedAssets, null, outfitOptions, outfitApplication, out transformMap);
                BeforeAnalyzeBakedCopyForTests?.Invoke(copy);
                var bakeReport = AvatarAnalyzer.Analyze(copy);
                if (outfitApplication?.report?.findings != null)
                    bakeReport.findings.AddRange(outfitApplication.report.findings);
                AddPlatformResult(bakeReport, ndmfPcPlatform, forced);
                Notify(new OperationEvent { operation = "bake-modular-avatar", source = avatar,
                    output = copy, report = bakeReport });
                return copy;
            }
            catch
            {
                try
                {
                    if (copy && copy != avatar && copy.scene.IsValid() && !UnityEditor.EditorUtility.IsPersistent(copy))
                        UnityEngine.Object.DestroyImmediate(copy);
                }
                catch (Exception) { }
                try { generatedAssets?.Delete(); }
                catch (Exception) { }
                generatedAssets = null;
                transformMap = null;
                throw;
            }
            finally { busy = false; }
        }
        public static bool HasModularAvatar(GameObject avatar) => ModularAvatarBake.HasModularAvatarComponents(avatar);
        /// <summary>Meshia Mesh Simplificationの未処理コンポーネントがあるか確認します。</summary>
        public static bool HasMeshiaMeshSimplification(GameObject avatar) => ModularAvatarBake.HasMeshiaComponents(avatar);
        /// <summary>AAOの未処理コンポーネントがあるか確認します。</summary>
        public static bool HasAvatarOptimizer(GameObject avatar) => ModularAvatarBake.HasAvatarOptimizerComponents(avatar);
        /// <summary>MA、MeshiaまたはAAOにNDMF処理が必要か確認します。</summary>
        public static bool HasPendingNdmfBuild(GameObject avatar) => ModularAvatarBake.HasComponents(avatar);

        public static UnityEngine.AnimationClip[] GetVrcExpressionClips(GameObject avatar) => VrcExpressionImporter.Discover(avatar);
        public static AvatarReport AssignVrcExpression(GameObject avatar, UnityEngine.AnimationClip clip,
            float time, string preset, VrmExportOptions options) => VrcExpressionImporter.Assign(avatar, clip, time, preset, options);

        private static void Enter()
        {
            if (UnityEditor.EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Edit Modeで実行してください。");
            if (busy)
                throw new InvalidOperationException("Avatar Transmute is already running.");
            busy = true;
        }

        private static HashSet<string> ExistingAssetFolderAncestors(string folder)
        {
            var existing = new HashSet<string>(StringComparer.Ordinal);
            if (string.IsNullOrWhiteSpace(folder)) return existing;
            string normalized = folder.Replace('\\', '/').TrimEnd('/');
            if (!normalized.StartsWith("Assets/", StringComparison.Ordinal) || normalized.Contains("..")) return existing;
            var parts = normalized.Split('/');
            string path = parts[0];
            for (int i = 1; i < parts.Length; i++)
            {
                path += "/" + parts[i];
                if (UnityEditor.AssetDatabase.IsValidFolder(path)) existing.Add(path);
            }
            return existing;
        }

        private static void DeleteNewEmptyAssetFolders(string folder, HashSet<string> existing)
        {
            if (string.IsNullOrWhiteSpace(folder)) return;
            string normalized = folder.Replace('\\', '/').TrimEnd('/');
            if (!normalized.StartsWith("Assets/", StringComparison.Ordinal) || normalized.Contains("..")) return;
            var parts = normalized.Split('/');
            var candidates = new List<string>();
            string path = parts[0];
            for (int i = 1; i < parts.Length; i++)
            {
                path += "/" + parts[i];
                candidates.Add(path);
            }
            for (int i = candidates.Count - 1; i >= 0; i--)
            {
                path = candidates[i];
                if (existing != null && existing.Contains(path) || !UnityEditor.AssetDatabase.IsValidFolder(path)) continue;
                if (UnityEditor.AssetDatabase.GetSubFolders(path).Length != 0) continue;
                string diskPath = System.IO.Path.Combine(UnityEngine.Application.dataPath,
                    path.Substring("Assets/".Length).Replace('/', System.IO.Path.DirectorySeparatorChar));
                if (System.IO.Directory.Exists(diskPath) && System.IO.Directory.GetFileSystemEntries(diskPath).Length != 0)
                    continue;
                UnityEditor.AssetDatabase.DeleteAsset(path);
            }
        }

        private static void Notify(OperationEvent data)
        {
            if (Completed == null)
                return;
            foreach (Action<OperationEvent> handler in Completed.GetInvocationList())
                try
                {
                    handler(data);
                }
                catch (Exception e)
                {
                    Debug.LogException(e);
                }
        }
    }
}
