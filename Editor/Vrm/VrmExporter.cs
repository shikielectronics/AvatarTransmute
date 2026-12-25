using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using AvatarTransmute.ThirdParty.Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using AvatarTransmute.Vrm;

namespace AvatarTransmute
{
    internal enum VrmExportStepKind
    {
        Work,
        BuildGlb,
        WriteFiles
    }

    internal sealed class VrmExportStep
    {
        internal static readonly VrmExportStep Work = new VrmExportStep(VrmExportStepKind.Work);
        internal readonly VrmExportStepKind Kind;
        internal readonly object Payload;
        internal readonly float? Fraction;

        internal VrmExportStep(VrmExportStepKind kind, object payload = null, float? fraction = null)
        {
            Kind = kind;
            Payload = payload;
            Fraction = fraction;
        }

        internal static VrmExportStep Progress(float fraction) =>
            new VrmExportStep(VrmExportStepKind.Work, null, fraction);
    }

    internal sealed class VrmExportGlbRequest
    {
        internal GlbBuildSnapshot Snapshot;
        internal GlbBuildResult Result;
        internal byte[] Bytes => Result?.Bytes;
    }

    internal sealed class VrmExportWriteRequest
    {
        internal string AbsolutePath;
        internal string ReportPath;
        internal byte[] VrmBytes;
        internal byte[] ReportBytes;
        internal CancellationToken CancellationToken;
        internal string OutputTempPath;
        internal string ReportTempPath;
        internal bool Committed;
    }

    internal sealed class VrmExportStagedState
    {
        internal VrmExportOptions Options;
        internal AvatarReport Report;
        internal AvatarReport FinalBuild;
        internal byte[] Bytes;
        internal int UsedSize;
        internal ExportResult Result;
        internal bool BuildStarted;
        internal bool BuildCompleted;
    }

    internal static class VrmExportFileWriter
    {
        internal static void WriteSynchronously(VrmExportWriteRequest request)
        {
            WriteTemporary(request);
            Commit(request);
        }

        internal static void WriteTemporary(VrmExportWriteRequest request)
        {
            request.OutputTempPath = TempPath(request.AbsolutePath);
            request.ReportTempPath = TempPath(request.ReportPath);
            try
            {
                using (var file = new FileStream(request.OutputTempPath, FileMode.CreateNew,
                           FileAccess.Write, FileShare.None))
                    file.Write(request.VrmBytes, 0, request.VrmBytes.Length);
                request.CancellationToken.ThrowIfCancellationRequested();
                using (var file = new FileStream(request.ReportTempPath, FileMode.CreateNew,
                           FileAccess.Write, FileShare.None))
                    file.Write(request.ReportBytes, 0, request.ReportBytes.Length);
                request.CancellationToken.ThrowIfCancellationRequested();
            }
            catch
            {
                DeleteQuietly(request.OutputTempPath);
                DeleteQuietly(request.ReportTempPath);
                request.OutputTempPath = null;
                request.ReportTempPath = null;
                throw;
            }
        }

        internal static void Commit(VrmExportWriteRequest request)
        {
            bool outputMoved = false;
            bool reportMoved = false;
            try
            {
                request.CancellationToken.ThrowIfCancellationRequested();
                if (File.Exists(request.AbsolutePath))
                    throw new IOException("既存ファイルを上書きしません。新しい名前を指定してください。");
                if (File.Exists(request.ReportPath))
                    throw new IOException("既存レポートを上書きしません: " + request.ReportPath);
                File.Move(request.OutputTempPath, request.AbsolutePath);
                outputMoved = true;
                request.OutputTempPath = null;
                request.CancellationToken.ThrowIfCancellationRequested();
                File.Move(request.ReportTempPath, request.ReportPath);
                reportMoved = true;
                request.ReportTempPath = null;
                request.Committed = true;
            }
            catch
            {
                DeleteQuietly(request.OutputTempPath);
                DeleteQuietly(request.ReportTempPath);
                if (outputMoved) DeleteQuietly(request.AbsolutePath);
                if (reportMoved) DeleteQuietly(request.ReportPath);
                request.OutputTempPath = null;
                request.ReportTempPath = null;
                throw;
            }
        }

        internal static void DeleteTemporary(VrmExportWriteRequest request)
        {
            if (request == null) return;
            DeleteQuietly(request.OutputTempPath);
            DeleteQuietly(request.ReportTempPath);
            request.OutputTempPath = null;
            request.ReportTempPath = null;
        }

        private static string TempPath(string path) =>
            path + ".tmp-" + Guid.NewGuid().ToString("N");

        private static void DeleteQuietly(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            try { if (File.Exists(path)) File.Delete(path); }
            catch (Exception) { }
        }
    }

    internal static class VrmExporter
    {
        private static readonly HumanBodyBones[] Required = {
            HumanBodyBones.Hips,          HumanBodyBones.Spine,         HumanBodyBones.Head,
            HumanBodyBones.LeftUpperLeg,  HumanBodyBones.LeftLowerLeg,  HumanBodyBones.LeftFoot,
            HumanBodyBones.RightUpperLeg, HumanBodyBones.RightLowerLeg, HumanBodyBones.RightFoot,
            HumanBodyBones.LeftUpperArm,  HumanBodyBones.LeftLowerArm,  HumanBodyBones.LeftHand,
            HumanBodyBones.RightUpperArm, HumanBodyBones.RightLowerArm, HumanBodyBones.RightHand
        };
        internal static readonly string[] Presets = {
            "happy",      "angry",  "sad",      "relaxed",  "surprised", "aa",
            "ih",         "ou",     "ee",       "oh",       "blink",     "blinkLeft",
            "blinkRight", "lookUp", "lookDown", "lookLeft", "lookRight", "neutral"
        };
        internal static JObject BuildExpressionJson(
            JArray morphTargetBinds, JArray materialColorBinds, ExpressionSettings setting)
        {
            setting = setting ?? new ExpressionSettings();
            var expression = new JObject
            {
                ["isBinary"] = setting.isBinary,
                ["overrideBlink"] = setting.overrideBlink.ToString(),
                ["overrideLookAt"] = setting.overrideLookAt.ToString(),
                ["overrideMouth"] = setting.overrideMouth.ToString()
            };
            if (morphTargetBinds != null && morphTargetBinds.Count > 0)
                expression["morphTargetBinds"] = morphTargetBinds;
            if (materialColorBinds != null && materialColorBinds.Count > 0)
                expression["materialColorBinds"] = materialColorBinds;
            return expression;
        }
        // Unity左手系からVRM右手系へX軸を反転。前方+Zを維持。
        internal static JArray Vector(Vector3 v) => new JArray(-v.x, v.y, v.z);
        internal static Quaternion ConvertRotation(Quaternion rotation) =>
            new Quaternion(rotation.x, -rotation.y, -rotation.z, rotation.w);
        // UniGLTF ReverseX(Vector4) preserves w and is its own inverse.
        internal static Vector4 ExportTangent(Vector4 tangent) => new Vector4(-tangent.x, tangent.y, tangent.z, tangent.w);
        private static float[] Vectors(Vector3[] values)
        {
            var result = new float[values.Length * 3];
            for (int i = 0; i < values.Length; i++)
            {
                var v = values[i];
                int o = i * 3;
                result[o] = -v.x;
                result[o + 1] = v.y;
                result[o + 2] = v.z;
            }
            return result;
        }

        internal static string OutputLimitError(VrmExportOptions options)
        {
            if (options.targetPlatform == TargetPlatform.Cluster)
                return options.maxOutputMegabytes < 1 || options.maxOutputMegabytes > 100
                    ? "cluster向けの出力上限は1–100 MB（1 MB=1,000,000 bytes）です。"
                    : null;

            return options.maxOutputMegabytes < 1 ||
                   options.maxOutputMegabytes > VrmExportOptions.MaxOutputMegabytesGeneral
                ? $"出力上限は1–{VrmExportOptions.MaxOutputMegabytesGeneral} MB（1 MB=1,000,000 bytes）です。"
                : null;
        }

        internal readonly struct VrmValidationProgress
        {
            internal readonly float fraction;
            internal readonly AvatarReport report;
            internal VrmValidationProgress(float fraction, AvatarReport report = null)
            {
                this.fraction = fraction;
                this.report = report;
            }
            internal bool isComplete => report != null;
        }

        public static AvatarReport Validate(GameObject root, VrmExportOptions options)
        {
            if (!root || options == null)
                throw new ArgumentNullException();
            var workingOptions = JsonUtility.FromJson<VrmExportOptions>(JsonUtility.ToJson(options));
            AvatarReport report = null;
            foreach (var progress in ValidateStaged(root, workingOptions))
                if (progress.report != null) report = progress.report;
            if (report == null)
                throw new InvalidOperationException("VRM validation did not produce a report.");
            return report;
        }

        internal static IEnumerable<VrmValidationProgress> ValidateStaged(GameObject root, VrmExportOptions options)
        {
            if (!root || options == null)
                throw new ArgumentNullException();
            var owned = new List<UnityEngine.Object>();
            var normalized = AvatarRootScale.Prepare(root, owned);
            try
            {
                foreach (var progress in ValidateNormalizedStaged(normalized, options))
                    yield return progress;
            }
            finally { AvatarRootScale.Release(normalized, root, owned); }
        }

        private static IEnumerable<VrmValidationProgress> ValidateNormalizedStaged(GameObject root, VrmExportOptions options)
        {
            ExpressionAssignmentStatus.NormalizeLists(options);
            options.ApplyFixedMaterialLightingPolicy();
            bool migrateLegacySpringMode = (int)options.springConversionMode != 0 &&
                options.springConversionSchemaVersion < VrmExportOptions.CurrentSpringConversionSchemaVersion;
            options.MigrateSpringConversionSchema();
            if (migrateLegacySpringMode) options.stiffnessScale = 2f;
            options.springConversionMode = SpringConversionMode.Stable;
            options.lilToonColorMode = LilToonColorMode.PreserveShadeColor;
            options.bakeLilToonColors = true;
            if(options.expressionMaterials == null) options.expressionMaterials = new List<ExpressionMaterialBinding>();
            var r = AvatarAnalyzer.Analyze(root);
            ImportedVrmAdapter.Prepare(root, options, r);
            yield return new VrmValidationProgress(0.04f);
            // 明示設定を優先しつつ、既知の顔BlendShapeだけを空きpresetへ補完する。
            // BlendShape削除・検証より前に実施し、採用した候補を出力へ残す。
            r.findings.AddRange(AutomaticAssignment.AssignExpressions(root, options).findings);
            yield return new VrmValidationProgress(0.08f);
            if (options.targetPlatform == TargetPlatform.Cluster)
            {
                long texturePixels = ClusterOutputPolicy.MeasureTexturePixels(root, options.maxTextureSize,
                    out int textureMaxSide, out _);
                if (options.vrmVersion == VrmSpecVersion.Vrm1)
                {
                    if (r.triangles > ClusterPreset.MaxTrianglesVrm1)
                        r.Add(Severity.Error, "CLUSTER_POLYGON_LIMIT", "", $"{r.triangles:N0} / 72,000。VRM 1.0はこの上限を超えるとclusterへアップロードできません。");
                    if (!options.forceMToon) r.Add(Severity.Error, "CLUSTER_MTOON", "", "cluster VRM 1.0プリセットではMToon変換を有効にしてください。");
                    if (textureMaxSide > ClusterPreset.MaxTextureSideVrm1)
                        r.Add(Severity.Warning, "CLUSTER_TEXTURE_SIZE", "", $"元テクスチャの最大辺 {textureMaxSide:N0}px がcluster VRM 1.0の上限 {ClusterPreset.MaxTextureSideVrm1:N0}px を超えるため、出力時に {options.maxTextureSize:N0}px 以下へ縮小します。");
                    if (texturePixels > ClusterPreset.MaxTexturePixels)
                        r.Add(Severity.Warning, "CLUSTER_TEXTURE_PIXELS", "", $"出力予定のテクスチャ総画素は約 {texturePixels:N0} / {ClusterPreset.MaxTexturePixels:N0}。最高品質でもcluster側の再圧縮・縮小が入る可能性があります。");
                }
                else
                {
                    if (r.triangles > ClusterPreset.DisplayMaxTrianglesVrm0Highest)
                        r.Add(Severity.Warning, "CLUSTER_VRM0_DISPLAY_POLYGON", "", $"{r.triangles:N0} / 80,000。VRM 0.xの公開upload hard limitではありませんが、最高品質表示の目安を超えるためcluster側の自動削減で形状が変化する可能性があります。");
                    if (r.materials > ClusterPreset.DisplayMaxMaterialsVrm0Highest)
                        r.Add(Severity.Warning, "CLUSTER_VRM0_DISPLAY_MATERIAL", "", $"{r.materials:N0} / 100。VRM 0.xの表示目安を超えるためcluster側の自動統合が入り、見た目が変化する可能性があります。");
                    if (texturePixels > ClusterPreset.MaxTexturePixels)
                        r.Add(Severity.Warning, "CLUSTER_VRM0_TEXTURE_PIXELS", "", $"出力予定のテクスチャ総画素は約 {texturePixels:N0} / {ClusterPreset.MaxTexturePixels:N0}。最高品質でもcluster側の再圧縮・縮小が入る可能性があります。");
                    int constraints = ClusterOutputPolicy.CountConstraints(root);
                    if (constraints > 0)
                        r.Add(Severity.Warning, "CLUSTER_VRM0_CONSTRAINT_UNSUPPORTED", "", $"{constraints:N0}件のConstraintはVRM 0.xで再現されず、出力時に破棄されます。追従が必要な装飾はボーン階層かSpringBoneで再現してください。");
                    r.Add(Severity.Info, "CLUSTER_VRM0_AUTO_REDUCTION", "", "VRM 0.xはcluster側でメッシュ削減・Material統合・Textureリサイズが行われます。輪郭線は三角形数がその品質の目安以下の場合だけ有効で、中/低品質ではSpringBoneが無効になります。");
                    r.Add(Severity.Warning, "CLUSTER_VRM0_EXPORTER_COMPATIBILITY", "", "clusterはVRM 0.xについてUniVRM v0.61.1を推奨しています。本出力はVRM 0.x仕様へ直接書き出す互換実装のため、cluster実アップロードで外観・SpringBoneを確認してください。");
                }
            }
            if (ModularAvatarBake.HasComponents(root))
                r.Add(Severity.Error, "NDMF_BAKE_REQUIRED", "",
                    "未処理のMA/Meshia/AAO設定があります。MA衣装を反映してください（確定コピーを作成）。Meshia/AAOのみの場合は公開API/UIからの検証・出力時に自動適用されます。");
            if (string.IsNullOrWhiteSpace(options.title) ||
                string.IsNullOrWhiteSpace(options.author))
                r.Add(Severity.Error, "META_REQUIRED", "", "モデル名と作者名を入力してください。");
            if (!new[] { "onlyAuthor", "onlySeparatelyLicensedPerson", "everyone" }.Contains(
                    options.avatarPermission) ||
                !new[] { "personalNonProfit", "personalProfit", "corporation" }.Contains(
                    options.commercialUsage) ||
                !new[] { "prohibited", "allowModification", "allowModificationRedistribution" }
                     .Contains(options.modification))
                r.Add(Severity.Error, "META_ENUM", "", "メタデータの選択値が不正です。");
            foreach (float value in new[] { options.portablePull, options.portableSpring,
                options.portableGravity, options.stiffnessScale })
                if (float.IsNaN(value) || float.IsInfinity(value))
                    r.Add(Severity.Error, "PHYSICS_VALUE", "", "揺れ物の出力設定が非有限です。");
            if (options.portablePull < 0 || options.portablePull > 1 || options.portableSpring < 0 ||
                options.portableSpring > 1 || Mathf.Abs(options.portableGravity) > 1)
                r.Add(Severity.Error, "PORTABLE_VALUE", "", "PortableのPull/Springは0–1、Gravityは-1–1で指定してください。");
            var outputLimitError = OutputLimitError(options);
            if (outputLimitError != null)
                r.Add(Severity.Error, "OUTPUT_SIZE_LIMIT", "", outputLimitError);
            if (options.bakeLilToonColors)
            {
                var bakeMaterials = root.GetComponentsInChildren<Renderer>(true)
                    .Where(x => x.enabled && x.gameObject.activeInHierarchy)
                    .SelectMany(x => x.sharedMaterials).Where(x => x).Distinct().ToArray();
                for (int mi = 0; mi < bakeMaterials.Length; mi++)
                {
                    var material = bakeMaterials[mi];
                    try { LilToonBaker.Validate(material); }
                    catch (Exception e) { r.Add(Severity.Error, "LILTOON_BAKE", material.name, e.Message); }
                    yield return new VrmValidationProgress(
                        0.08f + 0.04f * ((mi + 1f) / Mathf.Max(1, bakeMaterials.Length)));
                }
            }
            if (options.maxTextureSize < 32 || options.maxTextureSize > 8192)
                r.Add(Severity.Error, "TEXTURE_SIZE", "",
                      "画像サイズは32–8192を指定してください。");
            if (options.vrmVersion == VrmSpecVersion.Vrm0)
            {
                r.Add(Severity.Info, "VRM0_TPOSE_NOTE", "", "VRM 0.x規約ではT-Pose・-Z前方が前提です。出力側で前方は変換しますが、基準姿勢はT-Poseで確認してください。");
                if (options.atlasMaterials)
                    r.Add(Severity.Info, "VRM0_ATLAS_ENABLED", "",
                        "VRM 0.xでも安全条件に通った材質はUVと画像を焼き直してアトラス結合します。特殊UV・発光・材質表情などは個別保持します。");
            }
            if (!options.confirmCurrentPoseIsRestPose)
                r.Add(Severity.Error, "REST_POSE", "",
                      "アニメーションを停止し、現在の姿勢が出力用の基準姿勢であることを確認してく" +
                      "ださ" +
                          "い。");
            if (!options.acceptApproximation)
                r.Add(Severity.Error, "APPROXIMATION", "",
                      "マテリアル・揺れ物・ギミックの変換範囲を確認してください。");
            string rootScaleProblem = AvatarRootScale.Problem(root.transform.localScale);
            if (rootScaleProblem != null)
                r.Add(Severity.Error, "ROOT_SCALE", "", rootScaleProblem);
            var appliedRootScale = AvatarRootScale.AppliedScale(root);
            if (appliedRootScale.HasValue)
                r.Add(Severity.Info, "ROOT_SCALE_APPLIED", "",
                    $"アバターのルートの Scale {appliedRootScale.Value:G6} を反映し、VRChat で見える大きさのまま書き出します。元のアバターは変更しません。");
            var animator = root.GetComponent<Animator>();
            if (!animator || !animator.avatar || !animator.avatar.isValid ||
                !animator.avatar.isHuman)
                r.Add(Severity.Error, "HUMANOID", "",
                      "ルートに有効なHumanoid Animatorが必要です。");
            else
            {
                var assigned = new HashSet<Transform>();
                foreach (var bone in Required)
                    if (!animator.GetBoneTransform(bone))
                        r.Add(Severity.Error, "BONE_REQUIRED", bone.ToString(),
                              "必須ボーンがありません。");
                if (options.vrmVersion == VrmSpecVersion.Vrm0)
                    foreach (var bone in new[] { HumanBodyBones.Chest, HumanBodyBones.Neck })
                        if (!animator.GetBoneTransform(bone))
                            r.Add(Severity.Error, "VRM0_BONE_REQUIRED", bone.ToString(), "VRM 0.xではVRM 1.0と異なりChestとNeckが必須です。");
                foreach (HumanBodyBones bone in Enum.GetValues(typeof(HumanBodyBones)))
                {
                    if (bone == HumanBodyBones.LastBone)
                        continue;
                    var t = animator.GetBoneTransform(bone);
                    if (!t)
                        continue;
                    if (!t.IsChildOf(root.transform) && t != root.transform)
                        r.Add(Severity.Error, "EXTERNAL_BONE", t.name,
                              "Humanoidボーンがルート外です。");
                    if (!assigned.Add(t))
                        r.Add(Severity.Error, "DUPLICATE_HUMANOID", t.name,
                              "同じTransformに複数のHumanoid割当があります。");
                }
            }
            yield return new VrmValidationProgress(0.14f);
            PerfectSyncPlan validationPerfectSyncPlan = options.exportPerfectSync
                ? PerfectSyncMapper.Build(root, options.perfectSyncAllowSynthesis)
                : null;
            var renderers = root.GetComponentsInChildren<Renderer>(true);
            for (int rendererIndex = 0; rendererIndex < renderers.Length; rendererIndex++)
            {
                var renderer = renderers[rendererIndex];
                float rendererProgress = 0.16f + 0.56f *
                    ((rendererIndex + 1f) / Mathf.Max(1, renderers.Length));
                if (!renderer.enabled || !renderer.gameObject.activeInHierarchy)
                {
                    yield return new VrmValidationProgress(rendererProgress);
                    continue;
                }
                string path = AvatarIds.Label(root.transform, renderer.transform);
                var mesh = AvatarAnalyzer.MeshOf(renderer);
                if (!mesh)
                {
                    r.Add(Severity.Warning, "RENDERER_OMITTED", path,
                          "MeshRenderer/SkinnedMeshRenderer以外の描画は出力しません。");
                    yield return new VrmValidationProgress(rendererProgress);
                    continue;
                }
                if (renderer.GetComponents<Renderer>().Length > 1)
                    r.Add(Severity.Error, "MULTIPLE_RENDERERS", path,
                          "同じオブジェクトに複数のRendererがあります。分離してください。");
                if (!mesh.isReadable)
                {
                    r.Add(Severity.Error, "READABLE_REQUIRED", path,
                          "Mesh Import SettingsのRead/Writeを有効にしてください。");
                    continue;
                }
                if (renderer.sharedMaterials.Length > mesh.subMeshCount)
                    r.Add(Severity.Warning, "EXTRA_MATERIAL_SLOTS", path,
                          "subMesh数を超える追加マテリアルパスは出力しません。");
                if (mesh.vertexCount == 0)
                    r.Add(Severity.Error, "EMPTY_MESH", path, "空のメッシュです。");
                for (int s = 0; s < mesh.subMeshCount; s++)
                    if (mesh.GetTopology(s) != MeshTopology.Triangles)
                        r.Add(Severity.Error, "TOPOLOGY", path,
                              "三角形以外のトポロジーは出力できません。");
                var normals = mesh.normals;
                if (normals.Length != mesh.vertexCount)
                    r.Add(Severity.Error, "NORMALS", path,
                          "頂点法線がありません。インポート設定で計算してください。");
                for (int ni = 0; ni < normals.Length; ni++)
                {
                    float sq = normals[ni].sqrMagnitude;
                    if (float.IsNaN(sq) || float.IsInfinity(sq) || sq < 1e-12f)
                    {
                        r.Add(Severity.Error, "NORMAL_VALUES", path, "ゼロまたは非有限の頂点法線があります。メッシュの法線を修正してください。");
                        break;
                    }
                }
                if (options.exportTangents)
                {
                    var tangents = mesh.tangents;
                    for (int ti = 0; ti < tangents.Length; ti++)
                    {
                        var t = tangents[ti];
                        float sq4 = t.sqrMagnitude;
                        float sq3 = t.x * t.x + t.y * t.y + t.z * t.z;
                        if (float.IsNaN(sq4) || float.IsInfinity(sq4) || sq3 < 1e-12f || Mathf.Abs(Mathf.Abs(t.w) - 1f) > 0.0001f)
                        {
                            r.Add(Severity.Error, "TANGENT_VALUES", path, "接線にゼロ・非有限値、または不正な向き成分があります。メッシュの接線を再計算してください。");
                            break;
                        }
                    }
                }
                var counts = mesh.GetBonesPerVertex();
                // Mesh所有メモリのためDisposeは不要。
                for (int ci = 0; ci < counts.Length; ci++)
                {
                    if (counts[ci] > 4)
                    {
                        r.Add(Severity.Error, "WEIGHTS_OVER_FOUR", path,
                              "1頂点5本以上のウェイトは本版の出力対象外です。");
                        break;
                    }
                }
                ReportBlendShapeFrames(root, renderer, mesh, path, options, validationPerfectSyncPlan, r);
                if (renderer is SkinnedMeshRenderer skin)
                {
                    int boneCount = skin.bones.Length;
                    var weights = mesh.boneWeights;
                    bool bindingShapeValid = boneCount > 0 && boneCount == mesh.bindposes.Length &&
                                             weights.Length == mesh.vertexCount;
                    if (!bindingShapeValid)
                        r.Add(Severity.Error, "SKIN_BINDINGS", path,
                              "スキン・BindPose・ウェイトの数が一致しません。");
                    bool invalidWeights = false;
                    for (int wi = 0; wi < weights.Length; wi++)
                    {
                        var w = weights[wi];
                        float w0 = w.weight0, w1 = w.weight1, w2 = w.weight2, w3 = w.weight3;
                        float sum = w0 + w1 + w2 + w3;
                        if (sum < 0.00001f ||
                            w0 < 0f || float.IsNaN(w0) || float.IsInfinity(w0) ||
                            w1 < 0f || float.IsNaN(w1) || float.IsInfinity(w1) ||
                            w2 < 0f || float.IsNaN(w2) || float.IsInfinity(w2) ||
                            w3 < 0f || float.IsNaN(w3) || float.IsInfinity(w3) ||
                            (w0 > 0f && (w.boneIndex0 < 0 || w.boneIndex0 >= boneCount)) ||
                            (w1 > 0f && (w.boneIndex1 < 0 || w.boneIndex1 >= boneCount)) ||
                            (w2 > 0f && (w.boneIndex2 < 0 || w.boneIndex2 >= boneCount)) ||
                            (w3 > 0f && (w.boneIndex3 < 0 || w.boneIndex3 >= boneCount)))
                        {
                            invalidWeights = true;
                            r.Add(Severity.Error, "INVALID_WEIGHT", path,
                                  "不正な頂点ウェイトがあります。");
                            break;
                        }
                    }
                    // Beta 18: paletteにNull/外部Transformが存在するだけでは失敗にしない。
                    // 実際の頂点ウェイト使用状況まで確認し、未使用slotは出力時に除去する。
                    // 使用中の外部boneは同名・同一姿勢の内部boneが一意な場合だけ安全にRetargetする。
                    if (bindingShapeValid && !invalidWeights)
                        SkinBindingRepair.Prepare(root, skin, mesh, r, true);
                }
            }
            try
            {
                // Run the same follower analysis before export so unresolved weighted arm constraints
                // stop in validation instead of surfacing only during BuildBytes.
                ConstraintFollowerAdapter.Build(root, options, r);
            }
            catch (Exception e)
            {
                r.Add(Severity.Error, "CONSTRAINT_VALIDATION", root.name,
                    "Constraint検証を完了できません: " + e.Message);
            }
            if (!options.convertPhysBones && options.springCollisions.Count > 0)
                r.Add(Severity.Error, "SPRING_COLLISION_DISABLED", "", "コライダー割当を使うにはConvert Phys BonesをONにしてください。");
            if (options.convertPhysBones)
            {
                try
                {
                    var ts = root.GetComponentsInChildren<Transform>(true);
                    var map = ts.Select((t, i) => new { t, i }).ToDictionary(x => x.t, x => x.i);
                    var nodes = new JArray(ts.Select(t => CreateNode(root.transform, t, map)));
                    PhysBoneAdapter.Write(root, map, nodes, options, r);
                    ImportedVrmAdapter.MergeSprings(root, map, null, options, r);
                }
                catch (Exception e)
                {
                    r.Add(Severity.Error, "PHYSBONE_SCHEMA", "", e.Message);
                }
            }
            if (r.renderers == 0)
                r.Add(Severity.Error, "NO_MESH", "", "有効なメッシュがありません。");
            var cachedUsedSkinBones = options.retargetConstraintFollowers
                ? ConstraintFollowerAdapter.CollectUsedSkinBones(root)
                : null;
            foreach (var t in root.GetComponentsInChildren<Transform>(true))
            {
                if (t.localScale.x <= 0 || t.localScale.y <= 0 || t.localScale.z <= 0)
                    r.Add(Severity.Error, "NEGATIVE_SCALE", t.name,
                          "負またはゼロのScaleは対象外です。");
                if (float.IsNaN(t.localScale.sqrMagnitude) || float.IsInfinity(t.localScale.sqrMagnitude))
                    r.Add(Severity.Error, "NONFINITE_SCALE", t.name, "Scaleが非有限です。");
                if (options.convertPhysBones &&
                    (Mathf.Abs(t.localScale.x - t.localScale.y) > 0.00001f ||
                     Mathf.Abs(t.localScale.y - t.localScale.z) > 0.00001f))
                    r.Add(Severity.Warning, "PHYSICS_NONUNIFORM_SCALE", t.name,
                        "非一様Scaleを保持して出力します。接触半径は最大軸倍率による球の近似で、揺れ方は再インポート後に確認してください。");
                foreach (var c in t.GetComponents<Component>())
                {
                    if (!c)
                        continue;
                    string name = c.GetType().FullName ?? "";
                    if (options.convertPhysBones && PhysicsSource.IsPortable(c)) continue;
                    if (name.Contains("Constraint"))
                    {
                        if (ConstraintFollowerAdapter.IsHandledArmConstraint(root, c, options, cachedUsedSkinBones, out var affected, out var humanTarget))
                            r.Add(Severity.Info, "CONSTRAINT_ARM_FOLLOW_WILL_RETARGET",
                                affected ? AvatarIds.Label(root.transform, affected) : t.name,
                                name + " は腕追従用としてVRM骨階層へ変換します" +
                                (humanTarget ? " → " + humanTarget.name : "") + ". Scene側のHierarchyは変更しません。");
                        else
                            r.Add(Severity.Warning, "COMPONENT_NOT_EXPORTED", t.name,
                                name + " はVRMに直接移植しません。必要な姿勢は事前にベイクしてください。");
                    }
                    else if (name.Contains("Contact") || name.Contains("DynamicBone"))
                        r.Add(Severity.Warning, "COMPONENT_NOT_EXPORTED", t.name,
                              name + " はVRMに移植しません。必要な姿勢は事前にベイクしてください。");
                }
            }
            if (options.expressionSettings.Any(e => e == null || string.IsNullOrWhiteSpace(e.name)) ||
                options.expressionSettings.GroupBy(e => e == null ? null : e.name).Any(g => g.Count() > 1))
                r.Add(Severity.Error, "EXPRESSION_SETTINGS", "", "表情設定の名前が空欄または重複しています。");
            if (options.exportPerfectSync)
                r.findings.AddRange(PerfectSyncMapper.FindEmptyCustomConflicts(root, options, validationPerfectSyncPlan));
            if (options.vrmVersion == VrmSpecVersion.Vrm0)
            {
                var vrcScan = VrcCustomExpressionImporter.Analyze(root, options, false);
                var exportedNames = options.expressions.Select(e => e?.preset)
                    .Concat(options.expressionMaterials.Select(e => e?.preset))
                    .Concat(options.expressionSettings.Select(e => e?.name))
                    .Concat(vrcScan.Candidates.Where(c => c != null && c.Enabled).Select(c => c.Name))
                    .Where(n => !string.IsNullOrWhiteSpace(n))
                    .Distinct(StringComparer.Ordinal)
                    .ToArray();
                var customAliases = Vrm0Compatibility.ResolveCustomExpressionAliases(
                    exportedNames.Where(n => Presets.Contains(n)),
                    exportedNames.Where(n => !Presets.Contains(n)));
                var vrm0Identifiers = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (string exprName in exportedNames)
                {
                    bool isStandardPreset = Presets.Contains(exprName);
                    string outputName = isStandardPreset
                        ? exprName
                        : (customAliases.TryGetValue(exprName, out var aliased) ? aliased : exprName);
                    if (!isStandardPreset && !string.Equals(outputName, exprName, StringComparison.Ordinal))
                        Vrm0Compatibility.AddAliasWarning(r, exprName, outputName);
                    string identifier = isStandardPreset
                        ? (exprName == "surprised" ? "SURPRISED" : Vrm0Compatibility.Vrm0Preset(exprName).ToUpperInvariant())
                        : outputName.ToUpperInvariant();
                    if (vrm0Identifiers.TryGetValue(identifier, out string first))
                    {
                        r.Add(Severity.Error, "EXPRESSION_VRM0_IDENTIFIER_CONFLICT", exprName,
                            $"表情「{first}」と「{exprName}」の VRM0 識別子（{identifier}）が重複しています。");
                    }
                    else
                    {
                        vrm0Identifiers[identifier] = exprName;
                    }
                }
            }
            if (options.expressions.GroupBy(e => new { e.preset, e.rendererId, e.blendShape }).Any(g => g.Count() > 1))
                r.Add(Severity.Error, "EXPRESSION_DUPLICATE", "", "同じVRM表情内で同じShapeが重複しています。割当を1件にまとめてください。");
            foreach (var e in options.expressions)
            {
                var t = AvatarIds.Resolve(root.transform, e.rendererId);
                var skin = t ? t.GetComponent<SkinnedMeshRenderer>() : null;
                string reason = string.IsNullOrWhiteSpace(e.preset) ? "表情名が空欄です"
                    : !skin || !skin.sharedMesh ? $"割当先のSkinnedMeshRendererが見つかりません（{e.rendererId}）"
                    : !skin.enabled || !skin.gameObject.activeInHierarchy ? $"割当先 {skin.name} が無効または非表示です"
                    : skin.sharedMesh.GetBlendShapeIndex(e.blendShape) < 0 ? $"{skin.name} にBlendShape「{e.blendShape}」がありません"
                    : float.IsNaN(e.weight) || e.weight < 0 || e.weight > 1 ? $"重み {e.weight} が0〜1の範囲外です"
                    : null;
                if (reason != null)
                    r.Add(Severity.Error, "EXPRESSION_INVALID", e.blendShape,
                          $"表情「{e.preset}」の割当を確認してください: {reason}。");
            }
            foreach (var b in options.expressionMaterials)
            {
                var m = b == null ? null : ExpressionMaterialSupport.Resolve(root, b);
                var t = b == null ? null : AvatarIds.Resolve(root.transform, b.rendererId);
                var renderer = t ? t.GetComponent<Renderer>() : null;
                if (!m || !renderer.enabled || !renderer.gameObject.activeInHierarchy || string.IsNullOrWhiteSpace(b.preset) ||
                    new[] { b.color.r,b.color.g,b.color.b,b.color.a }.Any(v => float.IsNaN(v) || float.IsInfinity(v) || v < 0 || v > 1))
                    r.Add(Severity.Error, "EXPRESSION_MATERIAL_INVALID", b?.preset, "材質表情の参照・色・透明度（0〜1）を確認してください。");
            }
            foreach (var g in options.expressionMaterials.Where(b => b != null).GroupBy(b => new { b.preset, b.colorType, material = ExpressionMaterialSupport.Resolve(root,b) }))
                if (g.Select(b => b.color).Distinct().Count() > 1)
                    r.Add(Severity.Error, "EXPRESSION_MATERIAL_CONFLICT", g.Key.preset, "共有材質に異なる表情色が指定されています。材質を分けるか色を揃えてください。");
            r.Add(Severity.Warning, "MATERIAL_APPROXIMATION", "",
                  "基本色・主画像・法線・発光・影色（最大3段を2段へ統合）・影境界マスク・加算MatCap・アウトラインを変換します。" +
                  "反射・屈折・ディゾルブ・非加算MatCapの一部・特殊照明（照明上限など）は再現しません。");
            r.Add(Severity.Info, "CURRENT_APPEARANCE", "", options.applyVrcInitialState
                  ? "VRChatのFX初期状態を反映したコピーから有効なRendererとBlendShape重みを取得します。実行中のメニュー操作や衣装切替はVRMへ移植しません。"
                  : "現在のHierarchyから有効なRendererとBlendShape重みを取得します。FX初期状態の反映はOFFです。");
            foreach(var renderer in root.GetComponentsInChildren<Renderer>(true))
            {
                var sourceMesh=AvatarAnalyzer.MeshOf(renderer);
                bool included=renderer.enabled && renderer.gameObject.activeInHierarchy && sourceMesh;
                string path=AvatarIds.Label(root.transform,renderer.transform);
                string reason=!sourceMesh?"Meshなし":!renderer.enabled?"Renderer無効":!renderer.gameObject.activeInHierarchy?"自身または親が非表示":"出力対象";
                r.Add(included?Severity.Info:Severity.Warning,included?"EXPORT_RENDERER_READY":"EXPORT_RENDERER_SKIPPED",path,
                    reason+" / Mesh="+(sourceMesh?sourceMesh.name:"なし")+"。初期状態の処理後に表示されるRendererを出力します。");
                if(included && sourceMesh.isReadable)
                {
                    var colors=sourceMesh.colors;
                    if(colors.Length>0)r.Add(Severity.Info,"SOURCE_VERTEX_COLOR",path,$"頂点色{colors.Length}個 / alpha範囲{colors.Min(c=>c.a):F4}〜{colors.Max(c=>c.a):F4}。lilToon材質では基本色へ乗算しません。");
                }
            }
            yield return new VrmValidationProgress(1f, r);
        }

        // VRM plays a blend shape on a straight line, so say where a shape that is used leaves it visibly.
        private static void ReportBlendShapeFrames(GameObject root, Renderer renderer, Mesh mesh, string path,
            VrmExportOptions options, PerfectSyncPlan perfectSyncPlan, AvatarReport report)
        {
            var retained = BlendShapeUsage.Retained(root, renderer, options, perfectSyncPlan);
            var unreadable = retained.Where(s => !BlendShapeFrames.CanExport(mesh, s)).ToList();
            if (unreadable.Count > 0)
                report.Add(Severity.Error, "MULTIFRAME_MORPH", path,
                    "BlendShape のフレーム重みが不正で、重み 100 の形を計算できません: " +
                    BlendShapeUsage.FormatNames(unreadable.Select(mesh.GetBlendShapeName)) +
                    "。元のモデルでフレーム重みを 100 にするか、この BlendShape を使わないでください。");
            var curved = retained.Where(s => !BlendShapeFrames.IsLinear(mesh, s)).Except(unreadable).ToList();
            if (curved.Count == 0) return;
            var baked = new HashSet<int>(BlendShapeUsage.BakedAndKept(root, renderer, options, perfectSyncPlan));
            var skin = renderer as SkinnedMeshRenderer;
            var visible = new List<string>();
            foreach (int s in curved)
            {
                var error = BlendShapeFrames.MeasureLinearError(root, renderer, mesh, s,
                    BlendShapeUsage.LargestExpressionWeight(root, renderer, mesh.GetBlendShapeName(s), options, perfectSyncPlan),
                    baked.Contains(s) || !skin ? 0f : skin.GetBlendShapeWeight(s));
                if (error.Visible) visible.Add(error.Describe(mesh.GetBlendShapeName(s)));
            }
            if (visible.Count > 0)
                report.Add(Severity.Warning, "MULTIFRAME_MORPH", path,
                    "複数フレームの BlendShape は、VRM では重み 0 から 100 まで真っすぐ動きます。重み 100 の形は同じですが、途中の形が元とずれます: " +
                    BlendShapeUsage.FormatNames(visible) + "。表情を途中の強さで使うときは見た目を確認してください。");
        }

        public static ExportResult Export(GameObject root, VrmExportOptions options, string absolutePath,
            IList<ModularAvatarOutfits.AppliedState> appliedOutfits = null)
        {
            var appearance = new AvatarReport();
            var applied = appliedOutfits ?? (AvatarTransmuteApi.AppliesExternalNdmf(root, options)
                ? null : Array.Empty<ModularAvatarOutfits.AppliedState>());
            var copy = VrcInitialState.PrepareWithOptions(root, options.applyVrcInitialState, appearance, options,
                false, applied);
            try { return Export(copy, options, absolutePath, appearance); }
            finally { if (copy != root) UnityEngine.Object.DestroyImmediate(copy); }
        }

        internal static ExportResult Export(GameObject root, VrmExportOptions options,
                                          string absolutePath, AvatarReport appearance)
        {
            return Export(root, options, absolutePath, appearance, null);
        }

        internal static ExportResult Export(GameObject root, VrmExportOptions options,
                                          string absolutePath, AvatarReport appearance,
                                          ExportProgressContext progress,
                                          AvatarReport prevalidatedReport = null,
                                          VrmExportOptions prevalidatedOptions = null)
        {
            var state = new VrmExportStagedState();
            var iterator = ExportStaged(root, options, absolutePath, appearance, progress,
                prevalidatedReport, prevalidatedOptions, state);
            try
            {
                RunSynchronously(iterator, progress);
                return state.Result;
            }
            catch (OperationCanceledException) { throw; }
            catch (AvatarTransmuteExportException) { throw; }
            catch (Exception e)
            {
                if (!state.BuildStarted || state.BuildCompleted) throw;
                throw DecorateBuildFailure(root, options, state, e);
            }
        }

        internal static void RunSynchronously(IEnumerator<VrmExportStep> iterator,
            ExportProgressContext progress)
        {
            try
            {
                while (true)
                {
                    if (progress != null) progress.CancellationToken.ThrowIfCancellationRequested();
                    if (!iterator.MoveNext()) return;
                    var step = iterator.Current;
                    if (step?.Payload is VrmExportGlbRequest glb)
                        glb.Result = glb.Snapshot.Build(
                            progress != null ? progress.CancellationToken : CancellationToken.None);
                    else if (step?.Payload is VrmExportWriteRequest write)
                        VrmExportFileWriter.WriteSynchronously(write);
                }
            }
            finally { iterator.Dispose(); }
        }

        internal static AvatarTransmuteExportException DecorateBuildFailure(GameObject root,
            VrmExportOptions options, VrmExportStagedState state, Exception e)
        {
            SupportDiagnostics.Failure(e, "export/build");
            var report = state.Report ?? new AvatarReport();
            if (state.FinalBuild != null)
            {
                report.findings.AddRange(state.FinalBuild.findings);
                report.skinBindingsJson = state.FinalBuild.skinBindingsJson ?? report.skinBindingsJson;
            }
            SupportDiagnostics.Attach(root, options, report);
            return new AvatarTransmuteExportException(e.Message, report, e);
        }

        // Use the same validation steps for both output paths.
        internal static IEnumerator<VrmExportStep> ExportStaged(GameObject root, VrmExportOptions options,
            string absolutePath, AvatarReport appearance, ExportProgressContext progress,
            AvatarReport prevalidatedReport, VrmExportOptions prevalidatedOptions,
            VrmExportStagedState state)
        {
            return ExportStaged(root, options, absolutePath, appearance, progress,
                prevalidatedReport, prevalidatedOptions, state, true);
        }

        internal static IEnumerator<VrmExportStep> ExportStaged(GameObject root, VrmExportOptions options,
            string absolutePath, AvatarReport appearance, ExportProgressContext progress,
            AvatarReport prevalidatedReport, VrmExportOptions prevalidatedOptions,
            VrmExportStagedState state, bool writeOutputFiles)
        {
            var owned = new List<UnityEngine.Object>();
            var normalized = AvatarRootScale.Prepare(root, owned);
            try
            {
                using (var steps = ExportNormalizedStaged(normalized, options, absolutePath, appearance, progress,
                           prevalidatedReport, prevalidatedOptions, state, writeOutputFiles))
                    while (steps.MoveNext()) yield return steps.Current;
            }
            finally { AvatarRootScale.Release(normalized, root, owned); }
        }

        private static IEnumerator<VrmExportStep> ExportNormalizedStaged(GameObject root, VrmExportOptions options,
            string absolutePath, AvatarReport appearance, ExportProgressContext progress,
            AvatarReport prevalidatedReport, VrmExportOptions prevalidatedOptions,
            VrmExportStagedState state, bool writeOutputFiles)
        {
            SupportDiagnostics.Begin(root, progress);
            state.Options = options;
            yield return VrmExportStep.Work;
            VrmExportOptions workingOptions;
            AvatarReport report;
            if (prevalidatedReport != null && !prevalidatedReport.HasErrors && prevalidatedOptions != null)
            {
                workingOptions = JsonUtility.FromJson<VrmExportOptions>(JsonUtility.ToJson(prevalidatedOptions));
                report = JsonUtility.FromJson<AvatarReport>(JsonUtility.ToJson(prevalidatedReport));
            }
            else
            {
                workingOptions = JsonUtility.FromJson<VrmExportOptions>(JsonUtility.ToJson(options));
                AvatarReport validated = null;
                foreach (var validationStep in ValidateStaged(root, workingOptions))
                {
                    if (validationStep.report != null) validated = validationStep.report;
                    yield return VrmExportStep.Progress(validationStep.fraction);
                }
                if (validated == null)
                    throw new InvalidOperationException("VRM validation did not produce a report.");
                report = validated;
            }
            state.Report = report;
            report.findings.AddRange(appearance.findings);
            if (report.HasErrors)
            {
                SupportDiagnostics.Attach(root, options, report);
                throw new AvatarTransmuteExportException(
                    string.Join("\n", report.findings.Where(x => x.severity == Severity.Error)
                                          .Select(x => x.code + ": " + x.message)), report);
            }
            if (writeOutputFiles)
            {
                if (!Path.IsPathRooted(absolutePath) ||
                    !absolutePath.EndsWith(".vrm", StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException("絶対パスの.vrmファイルを指定してください。");
                if (File.Exists(absolutePath))
                    throw new IOException(
                        "既存ファイルを上書きしません。新しい名前を指定してください。");
            }
            long maxBytes = (long)options.maxOutputMegabytes * 1000000;
            if (options.maxTextureSize < 32 || maxBytes <= 0)
                throw new ArgumentOutOfRangeException();
            state.BuildStarted = true;
            int usedSize = options.maxTextureSize;
            byte[] bytes = null;
            AvatarReport finalBuild = null;
            while (true)
            {
                ExportProgressContext.SetStage(progress, "export/build-texture-limit-" + usedSize);
                workingOptions.maxTextureSize = usedSize;
                finalBuild = new AvatarReport();
                state.FinalBuild = finalBuild;
                var request = new VrmExportGlbRequest();
                var build = BuildBytesStaged(root, workingOptions, finalBuild, progress, request);
                try
                {
                    while (build.MoveNext())
                        yield return build.Current;
                }
                finally { build.Dispose(); }
                bytes = request.Bytes;
                if (bytes == null)
                    throw new InvalidDataException("GLBバッファを生成できませんでした。");
                if (bytes.LongLength <= maxBytes) break;
                if (usedSize <= 32)
                    throw new InvalidOperationException($"VRMサイズが上限を超えています: {bytes.LongLength:N0} bytes / 上限{maxBytes:N0} bytes。画像を32pxまで縮小しても収まりません。メッシュ・BlendShape等を減らしてください。ファイルは保存していません。");
                int nextSize = Math.Max(32, usedSize / 2);
                Debug.Log($"[AvatarTransmute] ExportSizeBudget retry: {bytes.LongLength:N0} bytes > limit {maxBytes:N0} bytes; reducing maxTextureSize {usedSize} -> {nextSize}");
                usedSize = nextSize;
                yield return VrmExportStep.Work;
            }
            state.BuildCompleted = true;
            state.Bytes = bytes;
            state.UsedSize = usedSize;
            report.findings.AddRange(finalBuild.findings);
            report.skinBindingsJson = finalBuild.skinBindingsJson ?? report.skinBindingsJson;
            if (options.targetPlatform == TargetPlatform.Cluster && bytes.LongLength > ClusterPreset.MaxBytes)
                throw new AvatarTransmuteExportException("clusterの100MB上限を超えています。", report);
            if (options.targetPlatform != TargetPlatform.Cluster && bytes.LongLength > 100_000_000)
                report.Add(Severity.Warning, "OUTPUT_OVER_100MB", "",
                    $"出力サイズが{bytes.LongLength / 1000000f:F1} MBで100 MBを超えています。多くのVRM対応アプリやサービスでは読み込みが遅くなるか、受け付けられないことがあります。メッシュ・BlendShape・テクスチャの削減を検討してください。");
            report.Add(Severity.Info, "OUTPUT_SIZE", "",
                $"実サイズ{bytes.LongLength:N0} bytes、テクスチャ上限{usedSize}pxで出力します。");
            if (usedSize < options.maxTextureSize)
                report.Add(Severity.Warning, "TEXTURES_DOWNSIZED", "",
                    $"容量制限のため画像上限を{options.maxTextureSize}pxから{usedSize}pxへ縮小しました。見た目を確認してください。");
            // 完全生成後に新規作成。途中失敗したファイルを残さない。
            SupportDiagnostics.Attach(root, workingOptions, report);
            if (!writeOutputFiles)
                yield break;
            string reportPath = absolutePath + ".report.json";
            if (File.Exists(reportPath)) throw new IOException("既存レポートを上書きしません: " + reportPath);
            ExportProgressContext.SetStage(progress, "export/write");
            var write = new VrmExportWriteRequest
            {
                AbsolutePath = absolutePath,
                ReportPath = reportPath,
                VrmBytes = bytes,
                ReportBytes = Encoding.UTF8.GetBytes(JsonUtility.ToJson(report, true)),
                CancellationToken = progress != null ? progress.CancellationToken : CancellationToken.None
            };
            yield return new VrmExportStep(VrmExportStepKind.WriteFiles, write);
            if (!write.Committed)
                throw new OperationCanceledException("VRM出力を保存前にキャンセルしました。");
            state.Result = new ExportResult
            {
                filePath = absolutePath, reportPath = reportPath, bytes = bytes.LongLength,
                textureSizeUsed = usedSize, report = report
            };
        }
        // 診断と書き出しで同じ座標を使う。名前だけの仮ノードでは衝突を判定できない。
        internal static JObject CreateNode(Transform root, Transform t, Dictionary<Transform, int> ids,
            Dictionary<Transform, Transform> parentOverrides = null)
        {
            Vector3 position, scale; Quaternion rotation;
            if (t == root)
            {
                position = Vector3.zero; rotation = Quaternion.identity; scale = t.localScale;
            }
            else if (parentOverrides != null && parentOverrides.TryGetValue(t, out var newParent) && newParent)
            {
                var trs = ConstraintFollowerAdapter.RelativeTrs(t, newParent);
                position = trs.position; rotation = trs.rotation; scale = trs.scale;
            }
            else
            {
                position = t.localPosition; rotation = t.localRotation; scale = t.localScale;
            }
            Quaternion gltfRotation = ConvertRotation(rotation);
            var node = new JObject {
                ["name"] = t.name,
                ["translation"] = Vector(position),
                ["rotation"] = new JArray(gltfRotation.x, gltfRotation.y, gltfRotation.z, gltfRotation.w),
                ["scale"] = new JArray(scale.x, scale.y, scale.z)
            };
            IEnumerable<Transform> children = t.Cast<Transform>();
            if (parentOverrides != null && parentOverrides.Count > 0)
            {
                children = children.Where(c => !parentOverrides.ContainsKey(c))
                    .Concat(parentOverrides.Where(x => x.Value == t).Select(x => x.Key));
            }
            var childIds = children.Where(c => c && ids.ContainsKey(c)).Select(c => ids[c]).Distinct().ToArray();
            if (childIds.Length > 0) node["children"] = new JArray(childIds);
            return node;
        }
        private static IEnumerator<VrmExportStep> BuildBytesStaged(GameObject root, VrmExportOptions options,
            AvatarReport report, ExportProgressContext progress, VrmExportGlbRequest request)
        {
            try
            {
            using (var glb = new GlbBuilder())
            {
                var transforms = root.GetComponentsInChildren<Transform>(true);
                var ids = new Dictionary<Transform, int>();
                for (int i = 0; i < transforms.Length; i++)
                {
                    ids.Add(transforms[i], i);
                    if ((i & 63) == 0) yield return VrmExportStep.Work;
                }
                ExportProgressContext.SetStage(progress, "export/constraint-followers");
                var parentOverrides = ConstraintFollowerAdapter.Build(root, options, report);
                ExportProgressContext.SetStage(progress, "export/skin-diagnostics");
                SkinBindingDiagnostics.Capture(root, report, parentOverrides);
                if (report.HasErrors)
                    throw new InvalidDataException(string.Join("\n", report.findings
                        .Where(x => x.severity == Severity.Error)
                        .Select(x => x.code + ": " + x.message)));
                ConstraintFollowerAdapter.ReportSkinBindings(root, parentOverrides, report);
                for (int i = 0; i < transforms.Length; i++)
                {
                    glb.Nodes.Add(CreateNode(root.transform, transforms[i], ids, parentOverrides));
                    if ((i & 63) == 0) yield return VrmExportStep.Work;
                }
                ExportProgressContext.SetStage(progress, "export/materials-and-meshes");
                var materials = new MaterialWriter(glb, options, report, root);
                MaterialTiming.DeferPngEncoding = true;
                var outputRenderers = root.GetComponentsInChildren<Renderer>(true)
                    .Where(renderer => renderer.enabled && renderer.gameObject.activeInHierarchy && AvatarAnalyzer.MeshOf(renderer))
                    .ToArray();
                PerfectSyncPlan perfectSyncPlan = options.exportPerfectSync
                    ? PerfectSyncMapper.Build(root, options.perfectSyncAllowSynthesis)
                    : null;
                ExportProgressContext.SetStage(progress, "export/merge-renderers");
                var mergedRenderers = SharedMaterialRendererMerger.Write(
                    glb, root, outputRenderers, ids, materials, options, report);
                yield return VrmExportStep.Work;
                foreach (var renderer in outputRenderers)
                    if (!mergedRenderers.Contains(renderer))
                    {
                        ExportProgressContext.SetStage(progress, "export/mesh-" + Array.IndexOf(outputRenderers, renderer));
                        WriteMesh(glb, root, renderer, ids, materials, options, report, perfectSyncPlan);
                        ExportProgressContext.SetStage(progress, "export/mesh-complete");
                        yield return VrmExportStep.Work;
                    }
                materials.OutlineFaces.Finish();
                var meshIndices = new Dictionary<Renderer, int>();
                foreach (var renderer in outputRenderers)
                {
                    if (ids.TryGetValue(renderer.transform, out int nodeId) &&
                        glb.Nodes[nodeId]?["mesh"] is JValue meshVal && meshVal.Type == JTokenType.Integer)
                        meshIndices[renderer] = (int)meshVal;
                }
                int sourceSubMeshes = outputRenderers.Sum(renderer => {
                    var source = AvatarAnalyzer.MeshOf(renderer);
                    return Enumerable.Range(0, source.subMeshCount).Count(sub => source.GetIndexCount(sub) > 0);
                });
                int outputPrimitives = glb.Meshes.Cast<JObject>()
                    .Sum(mesh => (mesh["primitives"] as JArray)?.Count ?? 0);
                int minimumLightMaterials = report.findings
                    .Where(f => f != null && f.code == "LILTOON_LIGHT_MINIMUM_APPROXIMATED")
                    .Select(f => f.path)
                    .Distinct()
                    .Count();
                report.Add(Severity.Info, "MATERIAL_OUTPUT_SUMMARY", "",
                    $"材質統合結果: 入力Renderer {outputRenderers.Length:N0} / subMesh {sourceSubMeshes:N0} → " +
                    $"出力Mesh {glb.Meshes.Count:N0} / Primitive {outputPrimitives:N0} / Material {glb.Materials.Count:N0}。" +
                    $" LightMin発光近似 {minimumLightMaterials:N0} 材質。");
                var human = new JObject();
                var animator = root.GetComponent<Animator>();
                foreach (HumanBodyBones bone in Enum.GetValues(typeof(HumanBodyBones)))
                {
                    if (bone == HumanBodyBones.LastBone)
                        continue;
                    var t = animator.GetBoneTransform(bone);
                    if (t)
                        human[BoneName(bone)] = new JObject { ["node"] = ids[t] };
                }
                var meta =
                    new JObject { ["name"] = options.title,
                                  ["version"] = options.version,
                                  ["authors"] = new JArray(options.author),
                                  ["licenseUrl"] = "https://vrm.dev/licenses/1.0/",
                                  ["copyrightInformation"] = options.copyrightInformation,
                                  ["avatarPermission"] = options.avatarPermission,
                                  ["commercialUsage"] = options.commercialUsage,
                                  ["modification"] = options.modification,
                                  ["allowRedistribution"] = options.allowRedistribution,
                                  ["allowExcessivelyViolentUsage"] = options.allowViolentUsage,
                                  ["allowExcessivelySexualUsage"] = options.allowSexualUsage,
                                  ["allowPoliticalOrReligiousUsage"] =
                                      options.allowPoliticalOrReligiousUsage,
                                  ["allowAntisocialOrHateUsage"] =
                                      options.allowAntisocialOrHateUsage };
                if (!string.IsNullOrWhiteSpace(options.otherLicenseUrl))
                    meta["otherLicenseUrl"] = options.otherLicenseUrl;
                var vrm = new JObject { ["specVersion"] = "1.0", ["meta"] = meta,
                                        ["humanoid"] = new JObject { ["humanBones"] = human } };
                ExportProgressContext.SetStage(progress, "export/expressions");
                VrcCustomExpressionImporter.EnsureRegistered(root, options);
                ExpressionDiagnostics.CustomExpressions(root, options, report);
                var retainedShapeMaps = new Dictionary<Renderer, Dictionary<int, int>>();
                int RemapRetainedShapeIndex(Renderer r, int srcIdx)
                {
                    if (!r || srcIdx < 0) return -1;
                    if (!retainedShapeMaps.TryGetValue(r, out var map))
                    {
                        var retained = BlendShapeUsage.Retained(root, r, options, perfectSyncPlan);
                        map = new Dictionary<int, int>(retained.Count);
                        for (int i = 0; i < retained.Count; i++) map[retained[i]] = i;
                        retainedShapeMaps[r] = map;
                    }
                    return map.TryGetValue(srcIdx, out int mapped) ? mapped : -1;
                }
                var preset = new JObject(); var custom = new JObject();
                foreach (string name in options.expressions.Select(e => e.preset).Concat(options.expressionMaterials.Select(e => e.preset)).Concat(options.expressionSettings.Select(e => e.name)).Distinct())
                {
                    var binds = new JArray();
                    foreach (var e in options.expressions.Where(e => e.preset == name))
                    {
                        var t = AvatarIds.Resolve(root.transform, e.rendererId);
                        var skin = t.GetComponent<SkinnedMeshRenderer>();
                        var mesh = skin.sharedMesh;
                        binds.Add(new JObject { ["node"] = ids[t],
                                                ["index"] = RemapRetainedShapeIndex(skin, mesh.GetBlendShapeIndex(e.blendShape)),
                                                ["weight"] = e.weight });
                    }
                    var setting = options.expressionSettings.Find(e => e.name == name) ??
                        VrcCustomExpressionImporter.SettingsFor(options, name) ??
                        new ExpressionSettings { name = name };
                    var materialBinds = ExpressionMaterialSupport.Build(root, options, name, materials);
                    (Presets.Contains(name) ? preset : custom)[name] =
                        BuildExpressionJson(binds, materialBinds, setting);
                    yield return VrmExportStep.Work;
                }
                if (preset.HasValues || custom.HasValues)
                    vrm["expressions"] = new JObject { ["preset"] = preset, ["custom"] = custom };
                Func<Renderer, int, int> perfectSyncRemapper = null;
                if (perfectSyncPlan != null)
                {
                    perfectSyncRemapper = RemapRetainedShapeIndex;
                    if (options.vrmVersion == VrmSpecVersion.Vrm1)
                        PerfectSyncMapper.ApplyToVrm1(vrm, ids, meshIndices, perfectSyncPlan, report, perfectSyncRemapper);
                }
                yield return VrmExportStep.Work;
                var annotations = new JArray();
                foreach (JObject node in glb.Nodes)
                    if (node["mesh"] != null)
                        annotations.Add(
                            new JObject { ["node"] = glb.Nodes.IndexOf(node), ["type"] = "auto" });
                vrm["firstPerson"] = new JObject { ["meshAnnotations"] = annotations };
                ExportProgressContext.SetStage(progress, "export/lookat");
                var lookAt = LookAtWriter.Write(root, animator, options, report);
                if (lookAt != null) vrm["lookAt"] = lookAt;
                yield return VrmExportStep.Work;
                var extensions = new JObject { ["VRMC_vrm"] = vrm };
                JObject springs = null;
                if (options.convertPhysBones)
                {
                    ExportProgressContext.SetStage(progress, "export/springs-and-colliders");
                    springs = PhysBoneAdapter.Write(root, ids, glb.Nodes, options, report);
                    springs = ImportedVrmAdapter.MergeSprings(root, ids, springs, options, report);
                    // Normal/Ultra (both VRM versions) fit gravity against the unbent rest pose.
                    if (springs != null) extensions["VRMC_springBone"] = springs;
                    yield return VrmExportStep.Work;
                }
                if (options.vrmVersion == VrmSpecVersion.Vrm1 && options.exportNodeConstraints)
                {
                    ExportProgressContext.SetStage(progress, "export/node-constraints");
                    NodeConstraintWriter.Write(root, glb.Nodes, ids, report);
                    yield return VrmExportStep.Work;
                }
                glb.Json["extensions"] = extensions;
                // Node圧縮ではVRM1の明示node参照を使って安全にremapし、その後VRM0へ変換する。
                ExportProgressContext.SetStage(progress, "export/node-reduction");
                int[] nodeMap = null;
                if (options.reduceOutputNodes) OutputNodeReducer.Apply(glb, report, out nodeMap);
                if (options.importedSpringTracking != null)
                {
                    options.importedSpringTracking.nodeMap = nodeMap;
                    options.importedSpringTracking.finalNodes = glb.Nodes;
                }
                // Also sanitize names for general VRM export; node-index bindings are unchanged.
                ClusterOutputPolicy.UniqueNames(glb.Nodes, glb.Json["extensions"]?["VRMC_vrm"]?["humanoid"]?["humanBones"]);
                report.Add(Severity.Info,"OUTPUT_UNIQUE_NODE_NAMES","","Humanoid名を優先してノード名の重複を解消しました。骨・ウェイト・ノード参照は保持します。");
                yield return VrmExportStep.Work;
                bool ultra0 = options.vrmVersion == VrmSpecVersion.Vrm0 && Vrm.Vrm0Spec.Vrm0SpecSecondaryAnimation.UltraEnabled(options);
                bool ultra1 = Vrm.Vrm0Spec.Vrm1SpecSprings.UltraEnabled(options);
                if (springs != null && (ultra0 || ultra1))
                {
                    // Ultra: a staged (UI) driver plays the missing captures in Play Mode before the
                    // springs are fitted; a synchronous driver skips this step.
                    ExportProgressContext.SetStage(progress, "export/physbone-live-capture");
                    var liveCapture = ultra0
                        ? Vrm.Vrm0Spec.Vrm0SpecSecondaryAnimation.PlanLiveCapture(Vrm0Compatibility.NodesWithFacingWrapper(glb), springs, options)
                        : Vrm.Vrm0Spec.Vrm1SpecSprings.PlanLiveCapture(glb.Nodes, springs, options);
                    string prefix = ultra0 ? "VRM0" : "VRM1";
                    if (liveCapture.Jobs.Count > 0)
                    {
                        yield return new VrmExportStep(VrmExportStepKind.Work, liveCapture);
                        if (liveCapture.FailureReason != null)
                            report.Add(Severity.Warning, prefix + "_ULTRA_CAPTURE_FAILED", "",
                                "Ultraモードの実機PhysBone採取に失敗しました: " + liveCapture.FailureReason);
                        else if (liveCapture.IsDone)
                            report.Add(Severity.Info, prefix + "_ULTRA_CAPTURED", "",
                                $"Ultraモード: 実機PhysBoneで {liveCapture.Captured}/{liveCapture.Jobs.Count} 本の参照軌道を採取しました。");
                    }
                }
                ExportProgressContext.SetStage(progress, "export/version-conversion");
                if (options.vrmVersion == VrmSpecVersion.Vrm0)
                    glb.Json["extensions"] = new JObject { ["VRM"] = Vrm0Compatibility.Build(glb, vrm, springs, options, report, perfectSyncPlan, meshIndices, perfectSyncRemapper) };
                else if (springs != null)
                {
                    // Normal/Ultra rewrite the PhysBone chains' coefficients; always strips the private source data.
                    Vrm.Vrm0Spec.Vrm1SpecSprings.Apply(glb.Nodes, springs, options, report,
                        glb.Json["extensions"]?["VRMC_vrm"]?["humanoid"]);
                    // GravityFalloff prebend and the plane fallback spheres change the final rest
                    // pose/collider set after PhysBoneAdapter. Re-check expanded radii here.
                    StableSpringConversion.FinalizeVrm1SpringColliders(glb.Nodes, springs, report);
                    foreach (var spring in springs["springs"] as JArray ?? new JArray())
                        if (!(spring["colliderGroups"] is JArray references) || references.Count == 0)
                            report.Add(Severity.Warning, "SPRING_NO_COLLIDERS", (string)spring["name"],
                                "最終VRM 1.0 Springに有効な衝突対象がありません。元の参照と自動割当・静止姿勢の警告を確認してください。");
                }
                yield return VrmExportStep.Work;
                ImportedVrmAdapter.PreserveMetadata(root, glb.Json, options, report);

                // 最終JSONに実在する拡張だけを宣言する。
                // VRM 1.0 の VRMC_vrm / VRMC_springBone は glTF root.extensions の直下にあるため、
                // ネスト探索だけでは拾えない。VRM 1.0 に限って root extension 名を明示的に収集する。
                // VRM 0.x 側の宣言ロジックは従来のまま変更しない。
                glb.Json["extensionsUsed"] = BuildExtensionsUsed(glb.Json, glb.Materials, options.vrmVersion, glb.Nodes);
                yield return VrmExportStep.Work;
                ExportProgressContext.SetStage(progress, "export/bone-normalization");
                if (options.vrmVersion == VrmSpecVersion.Vrm0) Vrm0BoneNormalizer.Apply(glb, report);
                ImportedVrmAdapter.EnsureImportedSpringsExported(root, glb.Json, options.vrmVersion, options);
                yield return VrmExportStep.Work;
                ExportProgressContext.SetStage(progress, "export/output-diagnostics");
                SupportDiagnostics.CaptureOutput(root,glb.Json,options,progress);
                yield return VrmExportStep.Work;
                ExportProgressContext.SetStage(progress, "export/glb-buffer");
                request.Snapshot = glb.CreateSnapshot();
                yield return new VrmExportStep(VrmExportStepKind.BuildGlb, request);
                var built = request.Result;
                if (built == null || built.Bytes == null)
                    throw new InvalidDataException("GLBバッファを生成できませんでした。");
                var bytes = built.Bytes;
                ExportProgressContext.SetStage(progress, "export/verify-buffer");
                VrmOutputVerifier.Validate(built.Json, bytes, options.vrmVersion);
                if (options.vrmVersion == VrmSpecVersion.Vrm1) ConversionDiagnostics.RestCollisions(built.Json, report);
                report.Add(Severity.Info, "OUTPUT_REFERENCES_VALID", "",
                    $"{(options.vrmVersion == VrmSpecVersion.Vrm0 ? "VRM 0.x" : "VRM 1.0")}のGLBバッファ・メッシュ・ボーン・表情・揺れ物・画像参照の整合性検査に合格しました。外観・動作の保証ではありません。");
                if (options.targetPlatform == TargetPlatform.Cluster)
                    ClusterOutputPolicy.Validate(built.Json, -1, report, options.vrmVersion);
                else
                    ClusterOutputPolicy.ReportGeneralLimits(built.Json, bytes.LongLength, options.vrmVersion, report);
            }
            }
            finally
            {
                MaterialTiming.CompleteExport();
            }
        }
        internal static JArray BuildExtensionsUsed(JObject json, JArray materials, VrmSpecVersion version,
            JArray nodes = null)
        {
            var used = new HashSet<string> { version == VrmSpecVersion.Vrm0 ? "VRM" : "VRMC_vrm" };

            // VRM 1.0 root.extensions は { VRMC_vrm, VRMC_springBone, ... } そのもの。
            // CollectExtensions は各オブジェクト内の "extensions" プロパティを探索するため、
            // root.extensions の値だけを渡すと直下の拡張名を検出できない。
            // ここでは VRM 1.0 のときだけ直下名を登録し、VRM 0.x の挙動は変えない。
            if (version == VrmSpecVersion.Vrm1 && json?["extensions"] is JObject rootExtensions)
                foreach (var extension in rootExtensions.Properties())
                    used.Add(extension.Name);

            CollectExtensions(json?["extensions"], used);
            // GlbBuilder puts the nodes into the JSON only when it writes the file.
            CollectExtensions(nodes ?? json?["nodes"], used);
            CollectExtensions(materials, used);
            return new JArray(used.OrderBy(x => x));
        }

        private static void CollectExtensions(JToken token, HashSet<string> result)
        {
            if (token is JObject obj)
                foreach (var property in obj.Properties())
                {
                    if (property.Name == "extensions" && property.Value is JObject ex)
                        foreach (var p in ex.Properties())
                            result.Add(p.Name);
                    CollectExtensions(property.Value, result);
                }
            else if (token is JArray array)
                foreach (var child in array)
                    CollectExtensions(child, result);
        }
        internal static string BoneName(HumanBodyBones bone)
        {
            string name = bone.ToString();
            if (name.Contains("ThumbProximal"))
                name = name.Replace("ThumbProximal", "ThumbMetacarpal");
            else if (name.Contains("ThumbIntermediate"))
                name = name.Replace("ThumbIntermediate", "ThumbProximal");
            return char.ToLowerInvariant(name[0]) + name.Substring(1);
        }
        private static void WriteMesh(GlbBuilder glb, GameObject root, Renderer renderer,
                                      Dictionary<Transform, int> nodes, MaterialWriter materials, VrmExportOptions options, AvatarReport report,
                                      PerfectSyncPlan perfectSyncPlan = null)
        {
            var mesh = AvatarAnalyzer.MeshOf(renderer);
            SkinBindingRepairResult skinBinding = null;
            if (renderer is SkinnedMeshRenderer skinRenderer)
            {
                skinBinding = SkinBindingRepair.Prepare(root, skinRenderer, mesh);
                if (!skinBinding.valid)
                    throw new InvalidDataException("スキンボーン参照を安全に修復できません: " + AvatarIds.Label(root.transform, renderer.transform));
                if (options.autoRetargetDetachedClothing)
                    SkinBindingRepair.RetargetDetachedClothing(root, skinRenderer, skinBinding, report);
                if (options.vrmVersion == VrmSpecVersion.Vrm1)
                    SkinBindingRepair.OrderByOutputNode(skinBinding, nodes);
            }
            var bakedShapes = BlendShapeUsage.Baked(root, renderer, options, perfectSyncPlan);
            var bakedAndKept = BlendShapeUsage.BakedAndKept(root, renderer, options, perfectSyncPlan);
            var currentLook = bakedShapes.Concat(bakedAndKept).OrderBy(i => i).ToList();
            float? BakedWeight(int shape) => bakedAndKept.Contains(shape)
                ? ((SkinnedMeshRenderer)renderer).GetBlendShapeWeight(shape) : (float?)null;
            var bakedGeometry = renderer is SkinnedMeshRenderer bakedSkin && currentLook.Count > 0
                ? BlendShapeBaker.Bake(bakedSkin, mesh, currentLook)
                : new BlendShapeBakedGeometry { positions = mesh.vertices, normals = mesh.normals, tangents = mesh.tangents };
            if (currentLook.Count > 0)
                report.Add(Severity.Info, "CURRENT_BLENDSHAPES_BAKED", renderer.name,
                    "現在Weightが0以外の体型BlendShapeをベース形状へ焼き込みました: " +
                    string.Join(", ", currentLook.Select(i => mesh.GetBlendShapeName(i) + "=" + ((SkinnedMeshRenderer)renderer).GetBlendShapeWeight(i).ToString("F1") + "%")));
            var normalizedNormals = new Vector3[bakedGeometry.normals.Length];
            for (int i = 0; i < normalizedNormals.Length; i++)
                normalizedNormals[i] = bakedGeometry.normals[i].normalized;
            var attributes =
                new JObject { ["POSITION"] = glb.Floats(Vectors(bakedGeometry.positions), 3, "VEC3", true),
                              ["NORMAL"] = glb.Floats(Vectors(normalizedNormals), 3, "VEC3") };
            var uv = mesh.uv;
            if (uv.Length == mesh.vertexCount)
            {
                var uvData = new float[uv.Length * 2];
                for (int i = 0; i < uv.Length; i++)
                {
                    uvData[i * 2] = uv[i].x;
                    uvData[i * 2 + 1] = 1 - uv[i].y;
                }
                attributes["TEXCOORD_0"] = glb.Floats(uvData, 2, "VEC2");
            }
            if (options.exportTangents && bakedGeometry.tangents.Length == mesh.vertexCount)
            {
                var tanData = new float[bakedGeometry.tangents.Length * 4];
                for (int i = 0; i < bakedGeometry.tangents.Length; i++)
                {
                    var v = ExportTangent(bakedGeometry.tangents[i]);
                    int o = i * 4;
                    tanData[o] = v.x; tanData[o + 1] = v.y; tanData[o + 2] = v.z; tanData[o + 3] = v.w;
                }
                attributes["TANGENT"] = glb.Floats(tanData, 4, "VEC4");
            }
            if (!options.exportTangents && mesh.tangents.Length == mesh.vertexCount)
                report.Add(Severity.Info, "TANGENTS_OMITTED", renderer.name,
                    "接線出力を省略し、読み込み側の接線計算を利用します。頂点法線と色は保持します。");
            var colors = mesh.colors;
            if (colors.Length == mesh.vertexCount)
            {
                var colData = new float[colors.Length * 4];
                for (int i = 0; i < colors.Length; i++)
                {
                    var c = colors[i];
                    int o = i * 4;
                    colData[o] = c.r; colData[o + 1] = c.g; colData[o + 2] = c.b; colData[o + 3] = c.a;
                }
                attributes["COLOR_0"] = glb.Floats(colData, 4, "VEC4");
            }
            if (renderer is SkinnedMeshRenderer skin)
            {
                var weights = skinBinding.weights;
                var joints = new int[weights.Length * 4];
                var values = new float[weights.Length * 4];
                for (int i = 0; i < weights.Length; i++)
                {
                    var w = weights[i];
                    float total = w.weight0 + w.weight1 + w.weight2 + w.weight3;
                    int o = i * 4;
                    joints[o] = w.weight0 > 0 ? w.boneIndex0 : 0;
                    joints[o + 1] = w.weight1 > 0 ? w.boneIndex1 : 0;
                    joints[o + 2] = w.weight2 > 0 ? w.boneIndex2 : 0;
                    joints[o + 3] = w.weight3 > 0 ? w.boneIndex3 : 0;
                    values[o] = w.weight0 / total;
                    values[o + 1] = w.weight1 / total;
                    values[o + 2] = w.weight2 / total;
                    values[o + 3] = w.weight3 / total;
                }
                attributes["JOINTS_0"] = glb.Indices(joints, true);
                attributes["WEIGHTS_0"] = glb.Floats(values, 4, "VEC4");
                var reflection = Matrix4x4.Scale(new Vector3(-1, 1, 1));
                var bind = new float[skinBinding.bindposes.Length * 16];
                int bi = 0;
                foreach (var matrix in skinBinding.bindposes)
                {
                    var m = reflection * matrix * reflection;
                    for (int c = 0; c < 4; c++)
                        for (int r = 0; r < 4; r++)
                            bind[bi++] = m[r, c];
                }
                int skinIndex = glb.Skins.Count;
                glb.Skins.Add(
                    new JObject { ["inverseBindMatrices"] = glb.Floats(bind, 16, "MAT4"),
                                  ["joints"] = new JArray(skinBinding.bones.Select(b => nodes[b])) });
                ((JObject)glb.Nodes[nodes[renderer.transform]])["skin"] = skinIndex;
            }
            var targets = new JArray();
            var names = new JArray();
            var morphWeights = new JArray();
            var retainedShapes = BlendShapeUsage.Retained(root, renderer, options, perfectSyncPlan);
            int unusedRemoved = mesh.blendShapeCount - retainedShapes.Count - bakedShapes.Count;
            if (unusedRemoved > 0)
            {
                var keptOrBaked = new HashSet<int>(retainedShapes);
                keptOrBaked.UnionWith(bakedShapes);
                var removedNames = Enumerable.Range(0, mesh.blendShapeCount)
                    .Where(i => !keptOrBaked.Contains(i))
                    .Select(i => mesh.GetBlendShapeName(i));
                report.Add(Severity.Info, "UNUSED_BLENDSHAPES_REMOVED", renderer.name,
                    $"VRM出力から未使用BlendShape {unusedRemoved}件を削除し、{retainedShapes.Count}件をBlendShapeとして保持します。削除: " +
                    BlendShapeUsage.FormatNames(removedNames));
            }
            foreach (int s in retainedShapes)
            {
                var delta = BlendShapeFrames.ForExport(mesh, s, BakedWeight(s));
                var target = new JObject { ["POSITION"] = glb.Floats(Vectors(delta.positions), 3, "VEC3", true),
                                          ["NORMAL"] = glb.Floats(Vectors(delta.normals), 3, "VEC3") };
                if (attributes["TANGENT"] != null)
                    target["TANGENT"] = glb.Floats(Vectors(delta.tangents), 3, "VEC3");
                targets.Add(target);
                names.Add(mesh.GetBlendShapeName(s));
                morphWeights.Add(
                    renderer is SkinnedMeshRenderer sk && !BakedWeight(s).HasValue ? sk.GetBlendShapeWeight(s) / 100f : 0);
            }
            var primitives = new JArray();
            var mats = renderer.sharedMaterials;
            var atlasBatches = MaterialAtlasOptimizer.Build(root, renderer, mesh, materials, options, report);
            var atlasSubMeshes = new HashSet<int>(atlasBatches.SelectMany(x => x.subMeshes));
            foreach (var atlasBatch in atlasBatches)
                primitives.Add(BuildAtlasPrimitive(glb, renderer, mesh, bakedGeometry, retainedShapes, BakedWeight, atlasBatch, options, report, skinBinding, materials.OutlineFaces));

            var batches = new Dictionary<(int material, bool ignoreColor), (List<int> triangles, List<bool> deletedOutline)>();
            for (int sub = 0; sub < mesh.subMeshCount; sub++)
            {
                if (atlasSubMeshes.Contains(sub)) continue;
                var triangles = mesh.GetTriangles(sub);
                if (triangles.Length == 0) continue;
                var sourceMaterial=sub<mats.Length?mats[sub]:null;
                int materialId = materials.Add(sourceMaterial);
                var batchKey = (materialId, LilToonBaker.IsLilToon(sourceMaterial));
                report.Add(Severity.Info,"EXPORT_SUBMESH",AvatarIds.Label(root.transform,renderer.transform),
                    $"subMesh {sub}: {triangles.Length/3:N0}面 / 材質 {sourceMaterial?.name} / Shader {sourceMaterial?.shader?.name} / RenderType {sourceMaterial?.GetTag("RenderType",false,"")} / Cull {(sourceMaterial && sourceMaterial.HasProperty("_Cull") ? sourceMaterial.GetFloat("_Cull").ToString() : "既定")}");
                if (!batches.TryGetValue(batchKey, out var faces)) batches[batchKey] = faces = (new List<int>(), new List<bool>());
                faces.triangles.AddRange(triangles);
                faces.deletedOutline.AddRange(materials.OutlineFaces.DeletedFaces(materialId, sourceMaterial, mesh, triangles));
            }
            foreach (var batch in batches.OrderBy(x => x.Key.material).ThenBy(x => x.Key.ignoreColor))
            {
                var triangles = batch.Value.triangles.ToArray();
                var deletedOutline = batch.Value.deletedOutline.ToArray();
                for (int i = 0; i < triangles.Length; i += 3)
                {
                    int tmp = triangles[i + 1];
                    triangles[i + 1] = triangles[i + 2];
                    triangles[i + 2] = tmp;
                }
                var primitive =
                    new JObject { ["attributes"] = MeshAttributePolicy.ForMaterial(attributes,batch.Key.ignoreColor),
                                  ["indices"] = materials.OutlineFaces.Indices(triangles, deletedOutline),
                                  ["material"] = batch.Key.material,
                                  ["mode"] = 4 };
                if (targets.Count > 0)
                    primitive["targets"] = targets.DeepClone();
                if(batch.Key.ignoreColor && attributes["COLOR_0"]!=null)
                    report.Add(Severity.Info,"LILTOON_VERTEX_COLOR_IGNORED",renderer.name,"lilToonが基本色に使わない頂点色を、この材質のCOLOR_0から除外しました。元メッシュの頂点色は保持します。");
                primitives.Add(primitive);
                materials.OutlineFaces.Register(primitive, triangles, deletedOutline);
            }
            if (primitives.Count == 0)
                throw new InvalidDataException("出力する面がありません: " + mesh.name);
            var data = new JObject { ["name"] = mesh.name, ["primitives"] = primitives };
            if (targets.Count > 0)
            {
                data["extras"] = new JObject { ["targetNames"] = names };
                data["weights"] = morphWeights;
            }
            ((JObject)glb.Nodes[nodes[renderer.transform]])["mesh"] = glb.Meshes.Count;
            glb.Meshes.Add(data);
            report.Add(Severity.Info,"EXPORT_RENDERER_WRITTEN",AvatarIds.Label(root.transform,renderer.transform),
                $"VRMへ格納しました。Mesh={mesh.name} / 頂点{mesh.vertexCount:N0} / Primitive{primitives.Count} / Skin={renderer is SkinnedMeshRenderer}。表示・透明・座標の確認は再インポートで行ってください。");
        }

        private static JObject BuildAtlasPrimitive(GlbBuilder glb, Renderer renderer, Mesh mesh,
            BlendShapeBakedGeometry bakedGeometry, List<int> retainedShapes, Func<int, float?> bakedWeight, MaterialAtlasBatch batch,
            VrmExportOptions options, AvatarReport report, SkinBindingRepairResult skinBinding, OutlineFaceSplitter outlineFaces)
        {
            var sourceUv = mesh.uv;
            if (sourceUv.Length != mesh.vertexCount) throw new InvalidDataException("アトラス結合にはUV0が必要です: " + mesh.name);
            var mats = renderer.sharedMaterials;
            var sourceIndices = new List<int>();
            var remappedUv = new List<Vector2>();
            var indices = new List<int>();
            var deletedOutline = new List<bool>();
            var map = new Dictionary<(int vertex, int region), int>();
            foreach (int sub in batch.subMeshes)
            {
                if (sub < 0 || sub >= mesh.subMeshCount) continue;
                var material = sub < mats.Length ? mats[sub] : null;
                if (!material || !batch.rects.TryGetValue(material, out var rect) || !batch.regions.TryGetValue(material, out int region))
                    throw new InvalidDataException("アトラス領域の対応がありません: " + renderer.name + " / subMesh " + sub);
                var triangles = mesh.GetTriangles(sub);
                deletedOutline.AddRange(outlineFaces.DeletedFaces(batch.materialId, material, mesh, triangles));
                foreach (int sourceIndex in triangles)
                {
                    var key = (sourceIndex, region);
                    if (!map.TryGetValue(key, out int local))
                    {
                        local = sourceIndices.Count;
                        map[key] = local;
                        sourceIndices.Add(sourceIndex);
                        var uv = sourceUv[sourceIndex];
                        float halfU = batch.atlasWidth > 0 ? .5f / batch.atlasWidth : 0f;
                        float halfV = batch.atlasHeight > 0 ? .5f / batch.atlasHeight : 0f;
                        float minU = rect.x + halfU, maxU = rect.xMax - halfU;
                        float minV = rect.y + halfV, maxV = rect.yMax - halfV;
                        remappedUv.Add(new Vector2(Mathf.Lerp(minU, maxU, Mathf.Clamp01(uv.x)),
                                                   Mathf.Lerp(minV, maxV, Mathf.Clamp01(uv.y))));
                    }
                    indices.Add(local);
                }
            }
            if (indices.Count == 0 || sourceIndices.Count == 0) throw new InvalidDataException("アトラス結合後の面がありません: " + renderer.name);
            for (int i = 0; i < indices.Count; i += 3)
            {
                int tmp = indices[i + 1]; indices[i + 1] = indices[i + 2]; indices[i + 2] = tmp;
            }
            var attributes = new JObject {
                ["POSITION"] = glb.Floats(Vectors(sourceIndices.Select(i => bakedGeometry.positions[i]).ToArray()), 3, "VEC3", true),
                ["NORMAL"] = glb.Floats(Vectors(sourceIndices.Select(i => bakedGeometry.normals[i].normalized).ToArray()), 3, "VEC3"),
                ["TEXCOORD_0"] = glb.Floats(remappedUv.SelectMany(x => new[] { x.x, 1 - x.y }).ToArray(), 2, "VEC2")
            };
            if (options.exportTangents && bakedGeometry.tangents.Length == mesh.vertexCount)
                attributes["TANGENT"] = glb.Floats(sourceIndices.SelectMany(i => {
                    var v = ExportTangent(bakedGeometry.tangents[i]);
                    return new[] { v.x, v.y, v.z, v.w };
                }).ToArray(), 4, "VEC4");
            var colors = mesh.colors;
            if (!batch.ignoreVertexColor && colors.Length == mesh.vertexCount)
                attributes["COLOR_0"] = glb.Floats(sourceIndices.SelectMany(i => new[] { colors[i].r, colors[i].g, colors[i].b, colors[i].a }).ToArray(), 4, "VEC4");
            if (renderer is SkinnedMeshRenderer)
            {
                var weights = skinBinding.weights;
                var joints = new List<int>(); var values = new List<float>();
                foreach (int sourceIndex in sourceIndices)
                {
                    var w = weights[sourceIndex];
                    var ws = new[] { w.weight0, w.weight1, w.weight2, w.weight3 };
                    var ix = new[] { w.boneIndex0, w.boneIndex1, w.boneIndex2, w.boneIndex3 };
                    float total = ws.Sum();
                    for (int i = 0; i < 4; i++) { joints.Add(ws[i] > 0 ? ix[i] : 0); values.Add(ws[i] / total); }
                }
                attributes["JOINTS_0"] = glb.Indices(joints.ToArray(), true);
                attributes["WEIGHTS_0"] = glb.Floats(values.ToArray(), 4, "VEC4");
            }
            var primitive = new JObject { ["attributes"] = attributes, ["indices"] = outlineFaces.Indices(indices.ToArray(), deletedOutline.ToArray()),
                ["material"] = batch.materialId, ["mode"] = 4 };
            if (retainedShapes.Count > 0)
            {
                var targets = new JArray();
                foreach (int shape in retainedShapes)
                {
                    var delta = BlendShapeFrames.ForExport(mesh, shape, bakedWeight(shape));
                    Vector3[] v = delta.positions, n = delta.normals, tangents = delta.tangents;
                    var target = new JObject {
                        ["POSITION"] = glb.Floats(Vectors(sourceIndices.Select(i => v[i]).ToArray()), 3, "VEC3", true),
                        ["NORMAL"] = glb.Floats(Vectors(sourceIndices.Select(i => n[i]).ToArray()), 3, "VEC3")
                    };
                    if (attributes["TANGENT"] != null)
                        target["TANGENT"] = glb.Floats(Vectors(sourceIndices.Select(i => tangents[i]).ToArray()), 3, "VEC3");
                    targets.Add(target);
                }
                primitive["targets"] = targets;
            }
            outlineFaces.Register(primitive, indices.ToArray(), deletedOutline.ToArray());
            report.Add(Severity.Info, "EXPORT_ATLAS_PRIMITIVE", renderer.name,
                $"アトラス結合primitive: subMesh {batch.subMeshes.Count}個 → 1 / 頂点参照 {sourceIndices.Count:N0}。材質境界ではUVを安全に分離するため必要な頂点だけ複製しています。");
            return primitive;
        }
    }
}
