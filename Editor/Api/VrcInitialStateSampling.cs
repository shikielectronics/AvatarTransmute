using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace AvatarTransmute
{
    internal static partial class VrcInitialState
    {
        private const string BlendShapePrefix = "blendShape.";
        private const string MaterialPrefix = "m_Materials.Array.data[";

        private enum CurveKind { Active, Enabled, BlendShape, Material }

        private struct Sample
        {
            internal CurveKind kind;
            internal float value;
            internal float coverage;
            internal float dominance;
            internal UnityEngine.Object reference;
        }

        internal static void Apply(GameObject copy, AnimatorController controller,
            IReadOnlyDictionary<string, float> defaults, List<Dictionary<AnimationClip, AnimationClip>> overrides, AvatarReport report)
        {
            var values = defaults.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
            defaults = values;
            var layers = controller.layers;
            AnimationClip Override(AnimationClip clip)
            {
                foreach (var map in overrides)
                    if (map.TryGetValue(clip, out var replacement)) clip = replacement;
                return clip;
            }
            for (int i = 0; i < layers.Length; i++)
            {
                var layer = layers[i];
                float weight = i == 0 ? 1 : layer.defaultWeight; // Unity's base layer has a fixed weight of 1.
                var warnings = new HashSet<string>(StringComparer.Ordinal);
                void Warn(string message)
                {
                    if (warnings.Add(message)) report.Add(Severity.Warning, Unresolved, layer.name, message);
                }
                if (weight <= 0)
                {
                    report.Add(Severity.Info, "VRC_INITIAL_STATE_LAYER_SKIPPED", layer.name, "FXレイヤーの初期ウェイトが0です。");
                    continue;
                }
                if (layer.blendingMode == AnimatorLayerBlendingMode.Additive)
                {
                    Warn("加算FXレイヤーの初期状態は評価対象外です。");
                    continue;
                }
                int source = i;
                for (int hop = 0; layers[source].syncedLayerIndex >= 0 && hop < layers.Length; hop++)
                {
                    source = layers[source].syncedLayerIndex;
                    if (source >= layers.Length) break;
                }
                if (source >= layers.Length || layers[source].syncedLayerIndex >= 0 || !layers[source].stateMachine)
                {
                    Warn("FXレイヤーのステートマシンを読み取れません。");
                    continue;
                }
                Motion EffectiveMotion(AnimatorState state) => controller.GetStateEffectiveMotion(state, i);
                Motion TimingMotion(AnimatorState state)
                {
                    var motion = EffectiveMotion(state);
                    return motion is AnimationClip clip ? Override(clip) : motion;
                }
                var stateGraph = new StateGraph(layers[source].stateMachine, values, Warn);
                var selected = stateGraph.Resolve(TimingMotion, out bool settled);
                if (!selected) continue;
                float? time = null;
                if (selected.timeParameterActive)
                {
                    if (defaults.TryGetValue(selected.timeParameter, out float value) && IsFinite(value)) time = value;
                    else Warn($"時刻パラメーター「{selected.timeParameter}」の初期値がありません。");
                }
                float speed = selected.speed;
                if (selected.speedParameterActive)
                {
                    if (defaults.TryGetValue(selected.speedParameter, out float multiplier) && IsFinite(multiplier)) speed *= multiplier;
                    else Warn($"速度パラメーター「{selected.speedParameter}」の初期値がありません。");
                }
                var samples = SampleMotion(EffectiveMotion(selected), time, settled ? speed : 0, defaults, Override, Warn, 0);
                foreach (var item in samples)
                {
                    var binding = item.Key;
                    var mask = layer.avatarMask;
                    bool masked = false;
                    if (mask)
                        for (int path = 0; path < mask.transformCount; path++)
                            if (mask.GetTransformPath(path) == binding.path && !mask.GetTransformActive(path)) masked = true;
                    if (masked) continue;
                    var node = VrcExpressionImporter.ResolvePath(copy, binding.path);
                    if (!node || !ApplySample(node, binding, item.Value, weight, out var change))
                        Warn($"「{binding.path} / {binding.propertyName}」の対象または値を解決できません。");
                    else if (change != null)
                        report.Add(Severity.Info, Applied, AvatarIds.Label(copy.transform, node),
                            $"FX「{layer.name} / {selected.name}」 {binding.propertyName}: {change}");
                }
            }
        }

        private static Dictionary<EditorCurveBinding, Sample> SampleMotion(Motion motion, float? time, float speed,
            IReadOnlyDictionary<string, float> defaults, Func<AnimationClip, AnimationClip> replace, Action<string> warn, int depth)
        {
            if (motion is AnimationClip clip) return SampleClip(replace(clip), time, speed, warn);
            var samples = new Dictionary<EditorCurveBinding, Sample>();
            if (!(motion is BlendTree tree)) return samples;
            if (depth >= MaxHops) { warn("Blend Treeの評価上限に達しました。"); return samples; }
            var children = tree.children.Where(c => c.motion).ToArray();
            if (children.Length == 0) return samples;
            var weights = BlendWeights(tree, children, defaults);
            if (weights == null)
            {
                warn($"Blend Tree「{tree.name}」の初期ウェイトを確定できないため、最初のMotionを使用します。");
                return SampleMotion(children[0].motion, time, speed * children[0].timeScale, defaults, replace, warn, depth + 1);
            }
            float weightSum = weights.Sum();
            if (weightSum <= 0) return samples;
            float denominator = weightSum;
            if (tree.blendType == BlendTreeType.Direct)
            {
                using var data = new SerializedObject(tree);
                denominator = data.FindProperty("m_NormalizedBlendValues")?.boolValue == true
                    ? Mathf.Max(1, weightSum) : 1;
            }
            for (int i = 0; i < children.Length; i++)
            {
                if (weights[i] <= 0) continue;
                var child = children[i];
                foreach (var item in SampleMotion(child.motion, time, speed * child.timeScale, defaults, replace, warn, depth + 1))
                {
                    var value = item.Value;
                    bool exists = samples.TryGetValue(item.Key, out var previous);
                    float childWeight = weights[i] / denominator;
                    value.coverage *= childWeight;
                    value.dominance *= childWeight;
                    float total = previous.coverage + value.coverage;
                    if (value.kind == CurveKind.BlendShape)
                    {
                        if (total <= 0) continue;
                        value.value = (previous.value * previous.coverage + value.value * value.coverage) / total;
                    }
                    else if (exists && previous.dominance >= value.dominance) value = previous;
                    value.coverage = total;
                    samples[item.Key] = value;
                }
            }
            return samples;
        }

        private static float[] BlendWeights(BlendTree tree, ChildMotion[] children, IReadOnlyDictionary<string, float> defaults)
        {
            var weights = new float[children.Length];
            bool Read(string parameter, out float value) =>
                defaults.TryGetValue(parameter, out value) && IsFinite(value);
            if (tree.blendType == BlendTreeType.Direct)
            {
                for (int i = 0; i < children.Length; i++)
                {
                    if (!Read(children[i].directBlendParameter, out float value)) return null;
                    weights[i] = Mathf.Max(0, value);
                }
                return weights;
            }
            if (!Read(tree.blendParameter, out float x)) return null;
            if (tree.blendType == BlendTreeType.Simple1D)
            {
                var order = Enumerable.Range(0, children.Length).OrderBy(i => children[i].threshold).ToArray();
                if (x <= children[order[0]].threshold) { weights[order[0]] = 1; return weights; }
                for (int i = 1; i < order.Length; i++)
                {
                    int a = order[i - 1], b = order[i];
                    if (x > children[b].threshold) continue;
                    weights[b] = Mathf.InverseLerp(children[a].threshold, children[b].threshold, x);
                    weights[a] = 1 - weights[b];
                    return weights;
                }
                weights[order[order.Length - 1]] = 1;
                return weights;
            }
            if (!Read(tree.blendParameterY, out float y)) return null;
            var point = new Vector2(x, y);
            if (tree.blendType == BlendTreeType.SimpleDirectional2D)
                return DirectionalWeights(children, point, weights);
            if (tree.blendType != BlendTreeType.FreeformCartesian2D && tree.blendType != BlendTreeType.FreeformDirectional2D)
                return null;
            bool polar = tree.blendType == BlendTreeType.FreeformDirectional2D;
            for (int i = 0; i < children.Length; i++)
            {
                var a = children[i].position;
                weights[i] = 1;
                for (int j = 0; j < children.Length; j++)
                {
                    if (j == i) continue;
                    var b = children[j].position;
                    var delta = b - a;
                    var sample = point - a;
                    if (polar)
                    {
                        float scale = (a.magnitude + b.magnitude) * 0.5f;
                        if (scale == 0) return null;
                        var reference = a.sqrMagnitude > 0 ? a : b;
                        delta = new Vector2((b.magnitude - a.magnitude) / scale,
                            a.sqrMagnitude > 0 && b.sqrMagnitude > 0 ? 2 * Vector2.SignedAngle(a, b) * Mathf.Deg2Rad : 0);
                        sample = new Vector2((point.magnitude - a.magnitude) / scale,
                            point.sqrMagnitude > 0 ? 2 * Vector2.SignedAngle(reference, point) * Mathf.Deg2Rad : 0);
                    }
                    if (delta.sqrMagnitude < 1e-10f) return null;
                    weights[i] = Mathf.Min(weights[i], Mathf.Clamp01(1 - Vector2.Dot(delta, sample) / delta.sqrMagnitude));
                }
            }
            return weights.Any(w => w > 0) ? weights : null;
        }

        private static float[] DirectionalWeights(ChildMotion[] children, Vector2 point, float[] weights)
        {
            if (children.Length == 1) { weights[0] = 1; return weights; }
            int center = Array.FindIndex(children, c => c.position.sqrMagnitude == 0);
            var directions = Enumerable.Range(0, children.Length).Where(i => children[i].position.sqrMagnitude > 0)
                .OrderBy(i => Mathf.Atan2(children[i].position.y, children[i].position.x)).ToArray();
            if (children.Length - directions.Length > 1) return null;
            if (point.sqrMagnitude == 0 || directions.Length == 0)
            {
                if (center < 0) return null;
                weights[center] = 1;
                return weights;
            }
            if (directions.Length == 1)
            {
                int i = directions[0];
                var direction = children[i].position;
                weights[i] = Mathf.Clamp01(Vector2.Dot(direction, point) / direction.sqrMagnitude);
                if (center >= 0) weights[center] = 1 - weights[i];
                return weights;
            }
            for (int i = 0; i < directions.Length; i++)
            {
                int a = directions[i], b = directions[(i + 1) % directions.Length];
                var left = children[a].position;
                var right = children[b].position;
                float area = Cross(left, right);
                if (area <= 1e-6f) continue;
                float wa = Cross(point, right) / area, wb = Cross(left, point) / area;
                if (wa < -1e-6f || wb < -1e-6f) continue;
                wa = Mathf.Max(0, wa); wb = Mathf.Max(0, wb);
                float sum = wa + wb;
                weights[a] = wa / Mathf.Max(1, sum);
                weights[b] = wb / Mathf.Max(1, sum);
                if (center >= 0) weights[center] = Mathf.Max(0, 1 - sum);
                return weights;
            }
            return null;

            float Cross(Vector2 a, Vector2 b) => a.x * b.y - a.y * b.x;
        }

        private static Dictionary<EditorCurveBinding, Sample> SampleClip(AnimationClip clip, float? normalizedTime, float speed, Action<string> warn)
        {
            var samples = new Dictionary<EditorCurveBinding, Sample>();
            float phase = normalizedTime ?? (speed > 0 && !clip.isLooping ? 1 : 0);
            float time = clip.length * (clip.isLooping ? Mathf.Repeat(phase, 1) : Mathf.Clamp01(phase));
            foreach (var binding in AnimationUtility.GetCurveBindings(clip))
            {
                CurveKind kind;
                if (binding.type == typeof(GameObject) && binding.propertyName == "m_IsActive") kind = CurveKind.Active;
                else if (typeof(Renderer).IsAssignableFrom(binding.type) && binding.propertyName == "m_Enabled") kind = CurveKind.Enabled;
                else if (binding.type == typeof(SkinnedMeshRenderer) && binding.propertyName.StartsWith(BlendShapePrefix, StringComparison.Ordinal))
                    kind = CurveKind.BlendShape;
                else { Unsupported(binding); continue; }
                var curve = AnimationUtility.GetEditorCurve(clip, binding);
                if (curve != null) samples[binding] = new Sample { kind = kind, value = curve.Evaluate(time), coverage = 1, dominance = 1 };
            }
            foreach (var binding in AnimationUtility.GetObjectReferenceCurveBindings(clip))
            {
                if (!typeof(Renderer).IsAssignableFrom(binding.type) ||
                    !binding.propertyName.StartsWith(MaterialPrefix, StringComparison.Ordinal)) { Unsupported(binding); continue; }
                var keys = AnimationUtility.GetObjectReferenceCurve(clip, binding);
                if (keys == null || keys.Length == 0) continue;
                var key = keys[0];
                foreach (var next in keys)
                {
                    if (next.time > time) break;
                    key = next;
                }
                samples[binding] = new Sample { kind = CurveKind.Material, reference = key.value, coverage = 1, dominance = 1 };
            }
            return samples;

            void Unsupported(EditorCurveBinding binding) =>
                warn($"Clip「{clip.name}」の未対応カーブ「{binding.path} / {binding.propertyName}」を維持します。");
        }

        private static bool ApplySample(Transform node, EditorCurveBinding binding, Sample sample, float weight, out string change)
        {
            change = null;
            if (!IsFinite(sample.value)) return false;
            float influence = Mathf.Clamp01(sample.coverage * weight);
            if (sample.kind == CurveKind.Active)
            {
                bool active = sample.value >= 0.5f;
                if (influence >= 0.5f && node.gameObject.activeSelf != active)
                {
                    change = $"{node.gameObject.activeSelf} → {active}";
                    node.gameObject.SetActive(active);
                }
                return true;
            }
            var matches = node.GetComponents(binding.type);
            if (matches.Length != 1 || !(matches[0] is Renderer renderer)) return false;
            if (sample.kind == CurveKind.Enabled)
            {
                bool enabled = sample.value >= 0.5f;
                if (influence >= 0.5f && renderer.enabled != enabled)
                {
                    change = $"{renderer.enabled} → {enabled}";
                    renderer.enabled = enabled;
                }
            }
            else if (sample.kind == CurveKind.BlendShape)
            {
                var skin = (SkinnedMeshRenderer)renderer;
                int index = skin.sharedMesh ? skin.sharedMesh.GetBlendShapeIndex(binding.propertyName.Substring(BlendShapePrefix.Length)) : -1;
                if (index < 0) return false;
                float before = skin.GetBlendShapeWeight(index);
                float after = Mathf.Lerp(before, sample.value * Mathf.Max(1, sample.coverage), influence);
                if (!IsFinite(after)) return false;
                if (before != after)
                {
                    change = $"{before:G6} → {after:G6}";
                    skin.SetBlendShapeWeight(index, after);
                }
            }
            else
            {
                var name = binding.propertyName;
                if (!name.EndsWith("]", StringComparison.Ordinal) ||
                    !int.TryParse(name.Substring(MaterialPrefix.Length, name.Length - MaterialPrefix.Length - 1), out int slot) ||
                    (sample.reference && !(sample.reference is Material))) return false;
                var materials = renderer.sharedMaterials;
                if (slot < 0 || slot >= materials.Length) return false;
                var material = sample.reference as Material;
                if (influence >= 0.5f && materials[slot] != material)
                {
                    change = $"{(materials[slot] ? materials[slot].name : "なし")} → {(material ? material.name : "なし")}";
                    materials[slot] = material;
                    renderer.sharedMaterials = materials;
                }
            }
            return true;
        }
    }
}
