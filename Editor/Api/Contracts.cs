using System;
using System.Collections.Generic;
using UnityEngine;
using DecimationQualityMode = SHIKI.AvatarOptimization.DecimationQualityMode;
using PhysBoneMergeMode = SHIKI.AvatarOptimization.PhysBoneMergeMode;

namespace AvatarTransmute
{
    public enum OcclusionRole { Auto, Inner, Cover, Exclude }
    public enum MeshProtection { Auto, Keep, Reduce }
    public enum BoneMergeMode { Keep = 0, Auto = 1, Reduce = 2 , SelectedToParent = 3 }
    public enum TargetPlatform { General, Cluster }
    public enum AvatarOptimizationMethod
    {
        Legacy = 0,
        StandaloneAdo = 1,
        Ndmf = 2,
        AvatarOptimizer = 3,
        Meshia = 4
    }
    internal static class AvatarOptimizationMethodMigration
    {
        internal const int CurrentVersion = 1;
    }
    // Vrm1=0にして、旧プロファイルで未保存でも従来のVRM 1.0を維持する。
    public enum VrmSpecVersion { Vrm1 = 0, Vrm0 = 1 }
    public enum LilToonColorMode { WhiteShadeBlackRim, PreserveShadeColor }
    public enum ExpressionOverride { none, block, blend }
    [Serializable]
    internal sealed class FxExpressionOrigin { public string preset = ""; public string clipName = ""; }
    [Serializable]
    public sealed class ExpressionSettings
    {
        public string name = "happy";
        public bool isBinary;
        public ExpressionOverride overrideBlink, overrideLookAt, overrideMouth;
    }
    public enum Severity
    {
        Info,
        Warning,
        Error
    }
    [Serializable]
    public sealed class Finding
    {
        public Severity severity;
        public string code, path, message;
        public Finding(Severity s, string c, string p, string m)
        {
            severity = s;
            code = c;
            path = p;
            message = m;
        }
    }
    [Serializable]
    public sealed class AvatarReport
    {
        public string avatarName;
        public string diagnosticsJson;
        public string skinBindingsJson;
        public int renderers, materials, materialSlots, vertices, bones, physBones, colliders;
        public long triangles, textureBytesEstimate;
        public List<Finding> findings = new List<Finding>();
        public bool HasErrors => findings.Exists(x => x.severity == Severity.Error);
        public void Add(Severity s, string code, string path, string message)
        {
            findings.Add(new Finding(s, code, path, message));
        }
    }
    // パスは名前ではなく siblingIndex の列。重複した GameObject 名も区別する。
    [Serializable]
    public sealed class RemovalBoxRule
    {
        public string name = "除去範囲";
        public bool enabled = true;
        public Bounds bounds = new Bounds(Vector3.zero, Vector3.one * 0.1f);
    }
    [Serializable]
    public sealed class MeshRule
    {
        public string rendererId;
        // falseならOptimizationOptions.defaultMeshProtectionを継承する。
        public bool useCustomProtection;
        public MeshProtection clusterProtection;
        public OcclusionRole occlusionRole;
        public bool coverUseCurrentMorphPose;
        public bool coverTightFit;
        public List<string> coverFixedBlendShapes = new List<string>();
        [Range(0.1f, 1f)]
        public float triangleRatio = 1;
        [Range(0.0001f, 0.05f)]
        public float maxEdgeLength = 0.005f;
        public bool useCustomDecimateRatio;
        [Range(0.01f, 1f)] public float decimateRatio = 0.7f;
        public bool useTargetTriangles;
        public int targetTriangles;
        public bool removeInsideBox;
        // 0.8.x互換。0.9.0で removalBoxes へ移行する。
        [HideInInspector] public Bounds localRemovalBox = new Bounds(Vector3.zero, Vector3.one * 0.1f);
        public List<RemovalBoxRule> removalBoxes = new List<RemovalBoxRule>();
        public bool protectBlendShapes = true;
    }
    [Serializable]
    public sealed class AppearanceReductionSettings
    {
        public float maxSurfaceError = 0.002f;
        public float maxDeformationError = 0.004f;
        public float maxUvError = 0.002f;
        public float maxNormalAngle = 15f;
        public int samplesPerMesh = 2048;
    }
    [Serializable]
    public sealed class OptimizationOptions : ISerializationCallbackReceiver
    {
        public bool ndmfPcPlatform = true;
        [SerializeField] private int optimizationMethodSchemaVersion = AvatarOptimizationMethodMigration.CurrentVersion;
        public AvatarOptimizationMethod optimizationMethod = AvatarOptimizationMethod.StandaloneAdo;
        public TargetPlatform targetPlatform;
        [Range(1000, 80000)] public int targetTriangles = 70000;
        [HideInInspector] public VrmSpecVersion clusterVrmVersion = VrmSpecVersion.Vrm1;
        public bool clusterPreserveSeams = true;
        public bool reducePolygons; // 隠れ面・箱内削除とは独立。既定は形状削減なし。
        public bool appearanceAwareReduction;
        public bool decimatePolygons; // reducePolygonsがONのとき、全体目標に代えて残存比率を使う。
        [Range(0.01f, 1f)] public float decimateRatio = 0.7f;
        public bool decimatePreserveSeams = true;
        // Meshia風の全体目標。既存の比率設定はAdjustを押すまで変更しない。
        public int decimateTargetTriangles = 70000;
        public bool decimateAutoAdjust;
        // パフォーマンス優先。コアの保護緩和フラグ4つをまとめて有効にする。
        public bool decimatePerformancePriority;
        public DecimationQualityMode decimationQualityMode = DecimationQualityMode.Fast;
        public List<string> decimateDisabledRendererIds = new List<string>();
        public List<string> decimateLockedRendererIds = new List<string>();
        // 自動割り振りで書いた比率と、既存の手動比率を区別する。
        public List<string> decimateAutoManagedRendererIds = new List<string>();
        // 個別設定がないRendererへ適用する形状削減判定。Autoは従来の安全側判定。
        public MeshProtection defaultMeshProtection = MeshProtection.Auto;
        public bool decimateSelectedOnly;
        public List<string> decimateRendererIds = new List<string>();
        public bool checkCoveredFacesInPoses;
        public AppearanceReductionSettings appearance = new AppearanceReductionSettings();
        public string outputFolder = "Assets/AvatarTransmuteGenerated";
        public int maxTextureSize = 2048;
        public bool resizeTextures = true;
        public bool optimizeTextures;
        public bool removeUnusedTextureProperties = true;
        public bool simplifySolidAndFlatTextures = true;
        public bool deduplicateTextures = true;
        public bool cropUnusedTextureUv = true;
        public float targetTextureMemoryMB;
        public bool optimizeMaterials;
        public bool mergeEquivalentMaterials = true;
        public bool atlasCompatibleMaterials = true;
        public int atlasMaxSize = 2048;
        public int atlasPadding = 4;
        public bool compactMeshes = true;
        public bool removeHiddenObjects = true;
        // 軽量化でBlendShapeのフレーム・変形が失われた候補は元Meshを保持する。
        public bool preserveBlendShapesDuringOptimization = true;
        public bool removeCoveredFaces;
        [Range(0.001f, 0.1f)] public float coverMaxDistance = 0.03f;
        [Range(0, 3)] public int coverBoundaryRings = 1;
        public bool coverProtectMorphVertices = true;
        public bool trimUnusedSkinBones = true;
        public bool optimizeBlendShapes;
        public bool freezeConstantBlendShapes = true;
        public bool removeZeroDeltaBlendShapes = true;
        public bool mergeEquivalentBlendShapes = true;
        public bool mergeSkinnedMeshes;
        public float smrMergeMaxBoundsVolumeRatio = 3f;
        public bool optimizePhysBones;
        public PhysBoneMergeMode physBoneMergeMode = PhysBoneMergeMode.LegacySingleGroup;
        public bool mergeCompatiblePhysBones = true;
        public bool replacePhysBoneEndBones = true;
        public bool deduplicatePhysBoneColliders = true;
        // SkinnedMeshのウェイトを残存ボーンへ移し、関節数を減らす。Humanoid/Physics/Constraint等は既定で保護。
        public BoneMergeMode boneMergeMode = BoneMergeMode.Keep;
        public List<string> selectedBoneMergePaths = new List<string>();
        [Range(0.1f, 1f)] public float boneRemainingRatio = 0.75f;
        [Range(0.001f, 0.5f)] public float boneAutoMaxAverageWeight = 0.12f;
        // 旧プロフィール/API互換。標準Humanoid骨は現在の統合処理で常時保護する。
        [HideInInspector] public bool preserveHumanoidBones = true;
        // Autoは髪・衣装・スカート等の非ボディRendererだけを対象にする。
        public bool autoBoneMergeOutfitOnly = true;
        // Body/Face等のスキンパレットは既定で絶対保護。ユーザーが警告を確認した時だけ解除する。
        public bool allowUnsafeBodyBoneMerge = false;
        public bool preservePhysicsBones = true;
        public bool preserveConstraintBones = true;
        public bool preserveAnimatedBones = true;
        public bool preserveBranchingBones = true;
        public bool removeMergedBoneTransforms = true;
        public bool conservativeReferenceProtection = true;
        public List<MeshRule> meshRules = new List<MeshRule>();
        // 明示されたオブジェクトだけを出力コピーで非表示にする。参照切れを防ぐため削除はしない。
        public List<string> excludedObjectIds = new List<string>();
        public List<string> disabledPhysBoneIds = new List<string>();
        public void OnBeforeSerialize() { }
        public void OnAfterDeserialize()
        {
            if (optimizationMethodSchemaVersion < AvatarOptimizationMethodMigration.CurrentVersion)
            {
                optimizationMethod = AvatarOptimizationMethod.Legacy;
                optimizationMethodSchemaVersion = AvatarOptimizationMethodMigration.CurrentVersion;
            }
            if (!Enum.IsDefined(typeof(AvatarOptimizationMethod), optimizationMethod))
                optimizationMethod = AvatarOptimizationMethod.Legacy;
        }
    }
    [Serializable]
    public sealed class ExpressionMaterialBinding
    {
        public string preset = "happy", rendererId;
        // color / shadeColor。既存プロファイルはcolorのまま読み込まれる。
        public string colorType = "color";
        public int materialSlot;
        public Color color = Color.white;
    }
    [Serializable]
    public sealed class ExpressionBinding
    {
        public string preset = "happy";
        public string rendererId;
        public string blendShape;
        [Range(0, 1)]
        public float weight = 1;
    }
    [Serializable]
    public sealed class ManualSpringBinding
    {
        public string rootId;
        public float radius = 0.01f, pull = 0.4f, spring = 0.5f, gravity = 0;
        public Vector3 endpoint = new Vector3(0, 0.05f, 0);
        public List<string> colliderIds = new List<string>();
    }
    [Serializable]
    public sealed class SpringCollisionBinding
    {
        public string rootId;
        public bool preserveJoints = true;
        public bool suppressGravity;
        // 元のVRC PhysBone値とは別に、この起点以下だけVRM SpringBoneの重力を指定する。
        public bool overrideGravity;
        public float gravityOverride = 0.25f;
        public bool legs, arms, torso;
        public float legRadius = 0.07f, armRadius = 0.035f, torsoRadius = 0.12f;
        public List<string> colliderIds = new List<string>();
    }
    [Serializable]
    public sealed class VrmPrefabResult
    {
        public GameObject prefab;
        public string prefabPath, vrmAssetPath;
        public AvatarReport report;
    }
    // 0を安定優先にし、旧設定にフィールドがなくても安全側へ移行する。
    public enum SpringConversionMode { Stable = 0 }
    public enum Vrm0SpringMergeMode { Off = 0, Conservative = 1, Balanced = 2, Aggressive = 3 }
    // VRM 0.x SpringBone変換方式。Normal = PhysBone→VRM0仕様書方式（参照ソルバーとの軌道一致で係数を同定）。
    // Ultra = Normal の参照軌道を、書き出し中にPlayモードで実機PhysBoneから採取する（UI書き出しのみ。採取不可時はNormalの参照ソルバー）。
    public enum Vrm0SpringConversionMode { Normal = 0, Ultra = 1 }
    // VRM 1.0 SpringBone変換方式。Normal = 参照ソルバーとの軌道一致でVRM 1.0ランタイム（Jointごとの係数・角度制限）の係数を同定。
    // Ultra = 参照軌道を書き出し中にPlayモードで実機PhysBoneから採取する。旧 Classic（値 0）は削除し、保存済みの 0 は Normal として読む。
    public enum Vrm1SpringConversionMode { Normal = 0, Ultra = 1 }
    public enum Vrm1SpringMergeMode { Off = 0, Conservative = 1, Balanced = 2, Aggressive = 3 }
    public enum MaterialAlphaMode { Inherit, Cutout, Transparent, Opaque, Source }
    [Serializable]
    public sealed class MaterialConversionRule
    {
        public Material material;
        [Range(0,1)] public float baseBrightness = 1;
        public MaterialAlphaMode alphaMode;
        [Range(0, 1)] public float cutoff = MaterialAlphaPolicy.DefaultCutoff;
        public bool resetColorAlpha = true;
        public bool doubleSided;
    }
    [Serializable]
    public sealed class BlendShapeBakeRule
    {
        public string rendererId = "", blendShape = "";
        public bool bake = true;
    }
    [Serializable]
    public sealed class ManualMaterialMergeGroup
    {
        public string rendererId = "";
        public string name = "手動グループ";
        public bool enabled = true;
        // BLENDとOPAQUE/MASKを同じMaterialへ統合すると全体が半透明になるため既定では禁止。
        public bool allowTransparentMix;
        public List<int> subMeshes = new List<int>();
    }
    [Serializable]
    public sealed class MaterialMergeAutoExclusion
    {
        public string rendererId = "";
        public List<int> subMeshes = new List<int>();
    }
    [Serializable]
    public sealed class VrmExportOptions : ISerializationCallbackReceiver
    {
        public const int MaxOutputMegabytesGeneral = 500;
        public const int CurrentSpringConversionSchemaVersion = 1;
        [NonSerialized] internal ImportedVrmAdapter.ImportedSpringTracking importedSpringTracking;
        [HideInInspector] public int springConversionSchemaVersion = CurrentSpringConversionSchemaVersion;
        public bool ndmfPcPlatform = true;
        [SerializeField] private int optimizationMethodSchemaVersion = AvatarOptimizationMethodMigration.CurrentVersion;
        public AvatarOptimizationMethod optimizationMethod = AvatarOptimizationMethod.StandaloneAdo;
        /// <summary>Modular Avatarを含むアバターを、検証・出力時に一時コピー上で自動的にNDMF確定します。</summary>
        public bool autoBakeModularAvatar = true;
        public VrmSpecVersion vrmVersion = VrmSpecVersion.Vrm1;
        public string title = "", author = "", version = "1.0";
        public string copyrightInformation = "", otherLicenseUrl = "";
        public string avatarPermission = "onlyAuthor";
        public string commercialUsage = "personalNonProfit";
        public string modification = "prohibited";
        public bool allowRedistribution, allowViolentUsage, allowSexualUsage;
        public bool allowPoliticalOrReligiousUsage, allowAntisocialOrHateUsage;
        public TargetPlatform targetPlatform;
        [HideInInspector] public LilToonColorMode lilToonColorMode = LilToonColorMode.PreserveShadeColor;
        [HideInInspector] public List<string> excludedAutoExpressionPresets = new List<string>();
        [HideInInspector] public List<ExpressionSettings> expressionSettings = new List<ExpressionSettings>();
        [HideInInspector] public bool autoHairCutout = true;
        [HideInInspector] public float hairCutoff = MaterialAlphaPolicy.DefaultCutoff;
        [HideInInspector] public List<MaterialConversionRule> materialRules = new List<MaterialConversionRule>();
        public bool forceMToon = true;
        public bool bakeLilToonColors = true;
        // 固定方式（「基本、完全再現」）。API・旧設定ファイル互換のためフィールドは残すが、
        // 値は書き出し時に ApplyFixedMaterialLightingPolicy() で上書きされる。UI からは編集しない。
        [HideInInspector] public bool compensateLilToonLightLimit = true;
        [HideInInspector] public bool approximateLilToonLightMinimum = true;
        [HideInInspector] public bool prioritizeLilToonBrightLighting;
        [HideInInspector] public bool prioritizeLilToonStandardLighting;

        internal bool UseLegacyLilToonLightLimitFit =>
            prioritizeLilToonBrightLighting || !prioritizeLilToonStandardLighting;

        internal void SetPrioritizeLilToonStandardLighting(bool value)
        {
            prioritizeLilToonStandardLighting = value;
            if (value) prioritizeLilToonBrightLighting = false;
        }

        internal void ApplyFixedMaterialLightingPolicy()
        {
            compensateLilToonLightLimit = true;
            prioritizeLilToonStandardLighting = false;
            prioritizeLilToonBrightLighting = false;
            approximateLilToonLightMinimum = true;
        }
        // View-dependent MatCap is exported as MToon MatCap rather than baked into the base color.
        public bool exportMatcap = true;
        // 同じ出力内容になる材質は1つにまとめる。
        public bool mergeEquivalentMaterials = true;
        // 同じMaterialを使い、変形条件も一致する複数Rendererを出力時に1 Meshへまとめる。
        public bool mergeSharedMaterialRenderers = true;
        // 互換性のある複数材質を画像アトラスへまとめ、subMeshを減らす。
        public bool atlasMaterials = true;
        // cluster等の厳しいsubMesh上限向け。透過・Cutoff・Cull等を安全側へ正規化して追加統合する。
        public bool atlasLimitAssist;
        // 自動結合で残った材質をユーザーがRenderer単位で追加結合できる。
        [HideInInspector] public List<ManualMaterialMergeGroup> manualMaterialMergeGroups = new List<ManualMaterialMergeGroup>();
        // 自動結合プレビューで「個別保持」を選んだsubMesh。手動グループ指定はこれより優先する。
        [HideInInspector] public List<MaterialMergeAutoExclusion> materialMergeAutoExclusions = new List<MaterialMergeAutoExclusion>();
        // VRC/MA衣装でConstraintにより腕へ追従していた補助骨をVRMの骨階層へ焼き替える。
        public bool retargetConstraintFollowers = true;
        public bool autoRetargetDetachedClothing = true;
        public bool autoSpringUnassignedHair = true;
        public bool reduceOutputNodes = true;
        // 初期版と同じく、既定では接線の計算を読み込み側へ任せる。
        public bool exportTangents;
        // 色テクスチャと頂点法線は保持し、凹凸用の法線マップだけ省略する。
        public bool omitNormalMaps;
        [Range(1, MaxOutputMegabytesGeneral)] public int maxOutputMegabytes = 100;
        public bool convertPhysBones = true;
        // UniVRMから読み込んだPrefabの表情・SpringBone・利用条件を再出力時に引き継ぐ。
        public bool preserveImportedVrmData = true;
        [HideInInspector] public SpringConversionMode springConversionMode;
        public bool springCenterAtAvatarRoot = false;
        // VRM 0.x専用。複数RootBonesを1つのVRMSpringBoneへ束ね、SpringBoneコンポーネント数を減らす。
        public Vrm0SpringMergeMode vrm0SpringMergeMode = Vrm0SpringMergeMode.Balanced;
        [Range(2, 128)] public int vrm0SpringMergeMaxRootsPerGroup = 32;
        // VRM 0.x専用。設計は Plans/SPRINGS.md。Ultra は揺れ物をより正確に変換する（書き出し中に Play モードへ入る）。
        public Vrm0SpringConversionMode vrm0SpringConversionMode = Vrm0SpringConversionMode.Normal;
        // VRM 1.0専用。Normal / Ultra は Plans/SPRINGS.md の VRM 1.0 節（既定は Normal）。
        public Vrm1SpringConversionMode vrm1SpringConversionMode = Vrm1SpringConversionMode.Normal;
        // Normal/Ultra: lets World-Immobile chains use the avatar root as center (no swing on locomotion,
        // but also none when the avatar turns in place). Off by default (theory v4 3.2).
        public bool springLocomotionSafeCenter;
        // VRM 1.0専用。仕様上独立Rootは1 springへ束ねられないため、祖先方向に連続するSpringChainだけをstitchする。
        public Vrm1SpringMergeMode vrm1SpringMergeMode = Vrm1SpringMergeMode.Balanced;
        [Range(2, 256)] public int vrm1SpringMergeMaxJointsPerSpring = 64;
        public bool preserveNecktieShape = true;
        public bool autoClothingBodyColliders = true;
        public bool enableAdditionalBodyColliders;
        [HideInInspector] public List<SpringCollisionBinding> springCollisions = new List<SpringCollisionBinding>();
        public bool removeUnusedBlendShapes = true;
        // 表情ではなく現在の体型として使われている非0 BlendShapeを、VRMのベース形状へ固定する。
        public bool bakeCurrentBlendShapes = true;
        // Serialize the opt-out so settings created before this option still enable it.
        [SerializeField] private bool disableVrcInitialState;
        public bool applyVrcInitialState
        {
            get => !disableVrcInitialState;
            set => disableVrcInitialState = !value;
        }
        [HideInInspector] public List<BlendShapeBakeRule> blendShapeBakeRules = new List<BlendShapeBakeRule>();
        [HideInInspector] public List<ManualSpringBinding> manualSprings = new List<ManualSpringBinding>();
        public bool acceptApproximation = true;
        public bool confirmCurrentPoseIsRestPose = true;
        public int maxTextureSize = 2048;
        public bool preserveSourceColliders = true;
        public bool autoFitSkirtCollisions = true;
        public bool softenShortAccessorySprings = true;
        public bool drapeLongFingerRibbons = true;
        public bool vrm0PreserveNestedRootMotion = true;
        // PhysBone calibration multiplier. Values scale stiffness linearly.
        public float stiffnessScale = 1f;
        // Serialize the opt-out so existing profiles enable lilToon RimLight approximation by default.
        [SerializeField] private bool disableLilToonRimLight;
        public bool exportLilToonRimLight
        {
            get => !disableLilToonRimLight;
            set => disableLilToonRimLight = !value;
        }
        // Serialize opt-outs so existing profiles keep post-export Prefab creation and RoundTrip inspection enabled by default.
        [SerializeField] private bool disableCreateVrm1Prefab;
        public bool createVrm1Prefab
        {
            get => !disableCreateVrm1Prefab;
            set => disableCreateVrm1Prefab = !value;
        }
        [SerializeField] private bool disableRoundTripInspection;
        public bool runRoundTripInspection
        {
            get => !disableRoundTripInspection;
            set => disableRoundTripInspection = !value;
        }
        // VRM 1.0専用（実験的）。反転加算MatCapトリックでlilToon RimShadeを近似する。
        public bool approximateLilToonRimShade;
        [Range(0f, 1f)] public float lilToonRimShadeStrength = 0.6f;
        // 実験的。上半球MatCap/ParametricRimでlilToon Backlightの輪郭ハイライトを弱く近似する（動的逆光ではない）。
        public bool approximateLilToonBacklight;
        // VRM 1.0互換フォールバック。VRMC_springBone_limit非対応ランタイム向けにextended_colliderのInside Sphere/Planeを併設する。
        public bool vrm1LimitColliderFallback;
        // PhysBone GravityFalloffを静止姿勢の鉛直成分に応じて減衰する。
        public bool vrmSpringGravityFalloffAngle;
        // 実験的。GravityFalloffの静止姿勢維持のためGLBノード回転をプリベンドしinverseBindMatricesを再計算する（元アセット非破壊）。
        public bool vrmSpringGravityFalloffPrebend;
        [Range(0, 1)] public float portablePull = 0.4f;
        [Range(0, 1)] public float portableSpring = 0.5f;
        [Range(-1, 1)] public float portableGravity = 0;
        [HideInInspector] public List<ExpressionMaterialBinding> expressionMaterials = new List<ExpressionMaterialBinding>();
        [HideInInspector] public List<ExpressionBinding> expressions = new List<ExpressionBinding>();
        [SerializeField, HideInInspector] internal List<FxExpressionOrigin> fxExpressionOrigins = new List<FxExpressionOrigin>();
        // ARKit 52 / Perfect Sync custom expressions (opt-in so default preset expression counts remain unchanged).
        public bool exportPerfectSync;
        public bool perfectSyncAllowSynthesis;
        // VRM 1.0 VRMC_node_constraint export (opt-in).
        public bool exportNodeConstraints;
        // EditMode VRChat EX Menu / Expression Parameter overrides applied during VrcInitialState evaluation.
        [HideInInspector] public List<VrcParameterOverride> parameterOverrides = new List<VrcParameterOverride>();
        // Modular Avatar outfit choices applied to the temporary NDMF/VrcInitialState copies only.
        [HideInInspector] public List<ModularAvatarOutfitSetting> maOutfitSelections = new List<ModularAvatarOutfitSetting>();
        [HideInInspector] public List<ModularAvatarOutfitPrefabSetting> maOutfitPrefabs = new List<ModularAvatarOutfitPrefabSetting>();
        [HideInInspector] public List<ModularAvatarOutfitFinalState> maOutfitFinalStates = new List<ModularAvatarOutfitFinalState>();

        internal void MigrateSpringConversionSchema()
        {
            if (springConversionSchemaVersion >= CurrentSpringConversionSchemaVersion) return;

            // Older saved profiles used exactly 2 as the calibrated default. New profiles
            // treat it as an explicit 2x multiplier, so translate only during migration.
            if (stiffnessScale == 2f) stiffnessScale = 1f;
            springConversionSchemaVersion = CurrentSpringConversionSchemaVersion;
        }
        public void OnBeforeSerialize() { }
        public void OnAfterDeserialize()
        {
            if (optimizationMethodSchemaVersion < AvatarOptimizationMethodMigration.CurrentVersion)
            {
                optimizationMethod = AvatarOptimizationMethod.Legacy;
                optimizationMethodSchemaVersion = AvatarOptimizationMethodMigration.CurrentVersion;
            }
            if (!Enum.IsDefined(typeof(AvatarOptimizationMethod), optimizationMethod))
                optimizationMethod = AvatarOptimizationMethod.Legacy;
        }
    }
    public sealed class OptimizationResult
    {
        public GameObject avatar;
        public string prefabPath, reportPath;
        public AvatarReport before, after;
        internal string generatedFolder;
        internal ModularAvatarOutfits.Application outfitApplication;
        internal NdmfTransformMap transformMap;
    }
    public sealed class ExportResult
    {
        public string filePath, reportPath;
        public long bytes;
        public int textureSizeUsed;
        public AvatarReport report;
    }
    /// <summary>VRM生成途中で失敗した場合も、その時点までの診断結果を呼び出し側へ返す例外。</summary>
    public sealed class AvatarTransmuteExportException : Exception
    {
        public AvatarReport report;
        public AvatarTransmuteExportException(string message, AvatarReport report, Exception innerException = null)
            : base(message, innerException)
        {
            this.report = report;
        }
    }
    // 他拡張との通知は任意購読。AvatarChronicle の名前空間を参照しない。
    public sealed class OperationEvent
    {
        public string operation, outputPath;
        public GameObject source, output;
        public AvatarReport report;
    }
    public interface IAvatarOptimizationPass
    {
        string Id { get; }
        // 複製済みアバターだけを受け取る。元アセットへの変更は禁止。
        void Execute(GameObject workingCopy, AvatarReport report);
    }
}
