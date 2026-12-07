using System;
using System.Linq;
using UnityEngine;

namespace AvatarTransmute
{
    internal enum ExpressionPresetAvailabilityState
    {
        Assigned,
        Ambiguous,
        BoneGaze,
        DefaultPose,
        Excluded,
        Missing
    }

    /// <summary>Inspect current assignments without modifying them or stopping valid clip imports.</summary>
    internal static class ExpressionAssignmentStatus
    {
        internal static readonly string[] Emotions = { "happy", "angry", "sad", "relaxed", "surprised" };

        internal static bool IsGazePreset(string preset) =>
            preset == "lookUp" || preset == "lookDown" || preset == "lookLeft" || preset == "lookRight";

        internal static bool IsDefaultPosePreset(string preset) =>
            string.Equals(preset, "neutral", StringComparison.Ordinal);

        internal static ExpressionPresetAvailabilityState Availability(string preset, bool assigned, bool excluded,
            bool ambiguous, bool bothEyeBones)
        {
            if (assigned) return ambiguous ? ExpressionPresetAvailabilityState.Ambiguous : ExpressionPresetAvailabilityState.Assigned;
            if (IsDefaultPosePreset(preset)) return ExpressionPresetAvailabilityState.DefaultPose;
            if (IsGazePreset(preset) && bothEyeBones) return ExpressionPresetAvailabilityState.BoneGaze;
            if (excluded) return ExpressionPresetAvailabilityState.Excluded;
            return ExpressionPresetAvailabilityState.Missing;
        }

        internal static bool Available(ExpressionPresetAvailabilityState state) =>
            state == ExpressionPresetAvailabilityState.Assigned ||
            state == ExpressionPresetAvailabilityState.Ambiguous ||
            state == ExpressionPresetAvailabilityState.BoneGaze ||
            state == ExpressionPresetAvailabilityState.DefaultPose;

        internal static string AvailabilityGuidance(string preset, bool bothEyeBones, bool hasClips)
        {
            if (IsDefaultPosePreset(preset))
                return "既定姿勢（neutral）をそのまま使用します。";
            if (IsGazePreset(preset))
                return bothEyeBones
                    ? "Humanoidの左右の目ボーンで視線を制御します。"
                    : "Humanoidの左右の目ボーンが無いためボーン視線を使用できません。検索から .anim クリップかBlendShapeを割り当ててください。";
            return hasClips
                ? "この表情に一致する .anim クリップがありません。下のクリップ検索から選ぶか、BlendShapeを追加してください。"
                : "表情用の .anim クリップがありません。Animator/FXのクリップを確認するか、BlendShapeを追加してください。";
        }

        internal static void NormalizeLists(VrmExportOptions options)
        {
            if (options == null) throw new ArgumentNullException(nameof(options));
            options.expressions = options.expressions ?? new System.Collections.Generic.List<ExpressionBinding>();
            options.expressionMaterials = options.expressionMaterials ?? new System.Collections.Generic.List<ExpressionMaterialBinding>();
            options.expressionSettings = options.expressionSettings ?? new System.Collections.Generic.List<ExpressionSettings>();
            options.excludedAutoExpressionPresets = options.excludedAutoExpressionPresets ?? new System.Collections.Generic.List<string>();
            options.fxExpressionOrigins = options.fxExpressionOrigins ?? new System.Collections.Generic.List<FxExpressionOrigin>();
            options.expressions.RemoveAll(e => e == null);
            options.expressionMaterials.RemoveAll(e => e == null);
            options.expressionSettings.RemoveAll(e => e == null);
            options.excludedAutoExpressionPresets.RemoveAll(string.IsNullOrWhiteSpace);
            options.fxExpressionOrigins.RemoveAll(x => x == null || string.IsNullOrWhiteSpace(x.preset));
        }

        internal static bool AutoExcluded(VrmExportOptions options, string preset) =>
            options?.excludedAutoExpressionPresets != null && options.excludedAutoExpressionPresets.Contains(preset);

        internal static string Label(string preset)
        {
            switch (preset)
            {
                case "happy": return "喜び (happy)";
                case "angry": return "怒り (angry)";
                case "sad": return "悲しみ (sad)";
                case "relaxed": return "楽しみ・リラックス (relaxed)";
                case "surprised": return "驚き (surprised)";
                default: return preset ?? "表情名なし";
            }
        }

        internal static string ShapeIssue(GameObject root, ExpressionBinding binding,
            AutomaticAssignment.ShapeCache shapeCache = null)
        {
            if (binding == null) return "割当データがありません。";
            var node = root ? AvatarIds.Resolve(root.transform, binding.rendererId) : null;
            var skin = node ? node.GetComponent<SkinnedMeshRenderer>() : null;
            if (!skin || !skin.sharedMesh) return "割当先のメッシュが見つかりません。アバターと割当先を確認してください。";
            if (string.IsNullOrEmpty(binding.blendShape) || skin.sharedMesh.GetBlendShapeIndex(binding.blendShape) < 0)
                return "BlendShape「" + (binding.blendShape ?? "名前なし") + "」がメッシュ「" + skin.name + "」にありません。検索から追加し直してください。";
            if (skin.sharedMesh.isReadable &&
                !(shapeCache ?? new AutomaticAssignment.ShapeCache()).Effective(skin.sharedMesh, binding.blendShape))
                return "BlendShape「" + binding.blendShape + "」は変形量が0のため、このシェイプでは表情が変化しません。";
            if (!skin.enabled || !skin.gameObject.activeInHierarchy)
                return "割当先「" + skin.name + "」が非表示のため出力対象外です。HierarchyとRendererを有効にしてください。";
            if (float.IsNaN(binding.weight) || float.IsInfinity(binding.weight) || binding.weight < 0 || binding.weight > 1)
                return "重みが不正です。0～1の範囲に調整してください。";
            if (binding.weight == 0) return "重みが0のため、このシェイプでは表情が変化しません。";
            return null;
        }

        internal static bool HasUsableAssignment(GameObject root, VrmExportOptions options, string preset,
            AutomaticAssignment.ShapeCache shapeCache = null)
        {
            if (!root || options == null) return false;
            var cache = shapeCache ?? new AutomaticAssignment.ShapeCache();
            if (options.expressions != null && options.expressions.Any(e => e != null && e.preset == preset && ShapeIssue(root, e, cache) == null)) return true;
            return options.expressionMaterials != null && options.expressionMaterials.Any(b =>
            {
                if (b == null || b.preset != preset) return false;
                var node = AvatarIds.Resolve(root.transform, b.rendererId);
                var renderer = node ? node.GetComponent<Renderer>() : null;
                var material = ExpressionMaterialSupport.Resolve(root, b);
                string property = b.colorType == "shadeColor" ? "_ShadeColor" : "_Color";
                return renderer && renderer.enabled && renderer.gameObject.activeInHierarchy &&
                    material && material.HasProperty(property) &&
                    new[] { b.color.r, b.color.g, b.color.b, b.color.a }.All(v => !float.IsNaN(v) && !float.IsInfinity(v) && v >= 0 && v <= 1) &&
                    !Approximately(material.GetColor(property), b.color);
            });
        }

        private static bool Approximately(Color a, Color b) =>
            Mathf.Abs(a.r - b.r) <= 1e-4f && Mathf.Abs(a.g - b.g) <= 1e-4f &&
            Mathf.Abs(a.b - b.b) <= 1e-4f && Mathf.Abs(a.a - b.a) <= 1e-4f;

        internal static string[] MissingEmotions(GameObject root, VrmExportOptions options,
            AutomaticAssignment.ShapeCache shapeCache = null)
        {
            var cache = shapeCache ?? new AutomaticAssignment.ShapeCache();
            return Emotions.Where(p => !AutoExcluded(options, p) && !HasUsableAssignment(root, options, p, cache)).ToArray();
        }

        internal static AvatarReport Inspect(GameObject root, VrmExportOptions options, string onlyPreset = null)
        {
            var report = new AvatarReport();
            if (!root || options == null) return report;
            var cache = new AutomaticAssignment.ShapeCache();
            foreach (string preset in MissingEmotions(root, options, cache).Where(p => onlyPreset == null || p == onlyPreset))
                report.Add(Severity.Warning, "EXPRESSION_PRESET_UNASSIGNED", preset,
                    Label(preset) + "に有効な割当がありません。この表情では顔が変化しません。クリップを指定するか、BlendShapeの検索から追加してください。省略する表情なら設定は不要です。");
            if (options.expressions != null)
                foreach (var binding in options.expressions.Where(e => e != null && (onlyPreset == null || e.preset == onlyPreset)))
                {
                    string issue = ShapeIssue(root, binding, cache);
                    if (issue != null) report.Add(Severity.Warning, "EXPRESSION_BINDING_UNAVAILABLE",
                        binding.preset + " / " + binding.blendShape, issue);
                }
            return report;
        }
    }
}
