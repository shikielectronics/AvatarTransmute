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
        private const string Applied = "VRC_INITIAL_STATE_APPLIED";
        private const string Unresolved = "VRC_INITIAL_STATE_UNRESOLVED";
        private const int MaxHops = 64;

        internal static GameObject Prepare(GameObject input, bool enabled, AvatarReport report) =>
            Prepare(input, enabled, report, null, false);

        internal static GameObject Prepare(GameObject input, bool enabled, AvatarReport report,
            IEnumerable<VrcParameterOverride> parameterOverrides) =>
            Prepare(input, enabled, report, parameterOverrides, false);

        internal static GameObject PrepareWithOptions(GameObject input, bool enabled, AvatarReport report,
            VrmExportOptions options, bool isolateForPreview = false,
            IList<ModularAvatarOutfits.AppliedState> appliedOutfits = null) =>
            Prepare(input, enabled, report, options?.parameterOverrides, isolateForPreview, appliedOutfits, options);

        /// <summary>
        /// Prepares the VRC initial-state copy. The overload with <paramref name="isolateForPreview"/>
        /// is for the preview route only: the copy must not become part of a user scene save while a
        /// build spans several editor updates. Production callers keep the existing behaviour.
        /// </summary>
        internal static GameObject Prepare(GameObject input, bool enabled, AvatarReport report,
            IEnumerable<VrcParameterOverride> parameterOverrides, bool isolateForPreview,
            IList<ModularAvatarOutfits.AppliedState> appliedOutfits = null, VrmExportOptions outfitOptions = null)
        {
            if (!enabled || !input) return input;
            var descriptor = input.GetComponents<Component>().FirstOrDefault(c => c && c.GetType().Name == "VRCAvatarDescriptor");
            if (!descriptor) return input;
            using var data = new SerializedObject(descriptor);
            var layers = data.FindProperty("baseAnimationLayers");
            if (layers == null || !layers.isArray)
            {
                report.Add(Severity.Warning, Unresolved, input.name, "VRChatのPlayable Layer設定を読み取れません。");
                return input;
            }
            RuntimeAnimatorController runtime = null;
            bool customFx = false;
            for (int i = 0; i < layers.arraySize; i++)
            {
                var layer = layers.GetArrayElementAtIndex(i);
                var type = layer.FindPropertyRelative("type");
                if (type == null || type.enumValueIndex < 0 || type.enumValueIndex >= type.enumNames.Length ||
                    type.enumNames[type.enumValueIndex] != "FX") continue;
                var defaultLayer = layer.FindPropertyRelative("isDefault");
                var controllerProperty = layer.FindPropertyRelative("animatorController");
                // Older descriptor versions may not serialize isDefault. With no controller,
                // that is the built-in FX layer and there is no custom state graph to resolve.
                customFx = defaultLayer != null ? !defaultLayer.boolValue :
                    controllerProperty != null && controllerProperty.objectReferenceValue;
                if (customFx)
                    runtime = controllerProperty?.objectReferenceValue as RuntimeAnimatorController;
                break;
            }
            if (!runtime)
            {
                if (customFx) report.Add(Severity.Warning, Unresolved, input.name, "カスタムFXコントローラーが設定されていません。");
                return input;
            }
            var overrides = new List<Dictionary<AnimationClip, AnimationClip>>();
            while (runtime is AnimatorOverrideController replacement)
            {
                var clips = new List<KeyValuePair<AnimationClip, AnimationClip>>();
                replacement.GetOverrides(clips);
                overrides.Insert(0, clips.Where(pair => pair.Key && pair.Value).ToDictionary(pair => pair.Key, pair => pair.Value));
                runtime = replacement.runtimeAnimatorController;
                if (overrides.Count >= MaxHops) break;
            }
            if (!(runtime is AnimatorController controller))
            {
                report.Add(Severity.Warning, Unresolved, input.name, "FXコントローラーのステートを読み取れません。");
                return input;
            }
            var defaults = ReadDefaults(controller, data);
            if (parameterOverrides != null)
                VrcToggleCatalog.ApplyOverridesToAnimatorValues(defaults, parameterOverrides, report, input.name);
            report.Add(Severity.Info, "VRC_INITIAL_STATE_BUILTINS", input.name, "ローカルのデスクトップ・Humanoid、直立・接地を仮定: IsLocal=1, Grounded=1, Upright=1, VRMode=0, TrackingType=3。Expression Parametersの明示値を優先します。");
            var copy = UnityEngine.Object.Instantiate(input, input.transform.parent, false);
            try
            {
                copy.name = input.name;
                var displaySnapshot = ModularAvatarOutfits.CapturePreFxDisplay(copy, outfitOptions, appliedOutfits, input);
                Apply(copy, controller, defaults, overrides, report);
                ApplyOutfitPriority(copy, report, displaySnapshot);
                if (isolateForPreview) MarkNotSaved(copy);
                return copy;
            }
            catch { UnityEngine.Object.DestroyImmediate(copy); throw; }
        }

        // An explicit MA outfit choice outranks the EX menu's sampled initial visibility.
        private static void ApplyOutfitPriority(GameObject copy, AvatarReport report,
            ModularAvatarOutfits.PreFxDisplaySnapshot displaySnapshot)
        {
            if (!copy) return;
            ModularAvatarOutfits.ApplyDisplayAfterFx(copy, report, displaySnapshot);
        }

        /// <summary>
        /// Marks the whole copy hierarchy as non-serialisable so saving the source scene during a
        /// multi-frame preview cannot persist the copy. The owner still destroys it explicitly.
        /// </summary>
        internal static void MarkNotSaved(GameObject root)
        {
            foreach (var transform in root.GetComponentsInChildren<Transform>(true))
            {
                var gameObject = transform.gameObject;
                gameObject.hideFlags |= HideFlags.DontSave;
                foreach (var component in gameObject.GetComponents<Component>())
                    if (component) component.hideFlags |= HideFlags.DontSave;
            }
        }

        private static Dictionary<string, float> ReadDefaults(AnimatorController controller, SerializedObject descriptor)
        {
            var values = new Dictionary<string, float>(StringComparer.Ordinal);
            foreach (var parameter in controller.parameters)
            {
                switch (parameter.type)
                {
                    case AnimatorControllerParameterType.Bool: values[parameter.name] = parameter.defaultBool ? 1 : 0; break;
                    case AnimatorControllerParameterType.Int: values[parameter.name] = parameter.defaultInt; break;
                    case AnimatorControllerParameterType.Float: values[parameter.name] = parameter.defaultFloat; break;
                    case AnimatorControllerParameterType.Trigger: values[parameter.name] = 0; break;
                }
            }
            foreach (var builtin in DesktopBuiltins()) values[builtin.Key] = builtin.Value;
            if (descriptor.FindProperty("customExpressions")?.boolValue == false) return values;
            var asset = descriptor.FindProperty("expressionParameters")?.objectReferenceValue;
            if (!asset) return values;
            using var data = new SerializedObject(asset);
            var parameters = data.FindProperty("parameters");
            if (parameters == null || !parameters.isArray) return values;
            for (int i = 0; i < parameters.arraySize; i++)
            {
                var parameter = parameters.GetArrayElementAtIndex(i);
                var name = parameter.FindPropertyRelative("name")?.stringValue;
                var value = parameter.FindPropertyRelative("defaultValue");
                if (!string.IsNullOrEmpty(name) && TryReadNumeric(value, out float defaultValue))
                    values[name] = defaultValue;
            }
            return values;
        }

        private static bool TryReadNumeric(SerializedProperty property, out float value)
        {
            value = 0;
            if (property == null) return false;
            switch (property.propertyType)
            {
                case SerializedPropertyType.Float:
                    value = property.floatValue;
                    break;
                case SerializedPropertyType.Integer:
                    value = property.intValue;
                    break;
                case SerializedPropertyType.Boolean:
                    value = property.boolValue ? 1 : 0;
                    break;
                default:
                    return false;
            }
            return IsFinite(value);
        }

        internal static Dictionary<string, float> DesktopBuiltins() => new Dictionary<string, float>(StringComparer.Ordinal)
        {
            ["IsLocal"] = 1, ["Grounded"] = 1, ["Upright"] = 1, ["VRMode"] = 0, ["TrackingType"] = 3
        };

        internal static bool ValidTransition(AnimatorTransitionBase transition) =>
            !(transition is AnimatorStateTransition stateTransition) ||
            stateTransition.hasExitTime || stateTransition.conditions.Length != 0;

        internal static bool ConditionMatches(AnimatorConditionMode mode, float value, float threshold)
        {
            switch (mode)
            {
                case AnimatorConditionMode.If: return value != 0;
                case AnimatorConditionMode.IfNot: return value == 0;
                case AnimatorConditionMode.Equals: return value == threshold;
                case AnimatorConditionMode.NotEqual: return value != threshold;
                case AnimatorConditionMode.Greater: return value > threshold;
                case AnimatorConditionMode.Less: return value < threshold;
                default: return false;
            }
        }

        private static bool IsFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

        private sealed class StateGraph
        {
            private readonly AnimatorStateMachine root;
            private readonly Dictionary<string, float> defaults;
            private readonly Action<string> warn;
            private readonly Dictionary<AnimatorState, AnimatorStateMachine> owners = new Dictionary<AnimatorState, AnimatorStateMachine>();
            private readonly Dictionary<AnimatorStateMachine, AnimatorStateMachine> parents = new Dictionary<AnimatorStateMachine, AnimatorStateMachine>();
            private readonly HashSet<AnimatorStateMachine> inspected = new HashSet<AnimatorStateMachine>();

            internal StateGraph(AnimatorStateMachine root, Dictionary<string, float> defaults, Action<string> warn)
            {
                this.root = root;
                this.defaults = defaults;
                this.warn = warn;
                Index(root, null);
            }

            private void Index(AnimatorStateMachine machine, AnimatorStateMachine parent)
            {
                if (!machine || parents.ContainsKey(machine)) return;
                parents.Add(machine, parent);
                foreach (var item in machine.states) if (item.state) owners[item.state] = machine;
                foreach (var child in machine.stateMachines) Index(child.stateMachine, machine);
            }

            private void Inspect(AnimatorStateMachine machine)
            {
                for (var current = machine; current && inspected.Add(current); current = parents[current])
                    if (current.behaviours.Length > 0)
                        warn($"ステートマシン「{current.name}」のBehaviourによる初期化は評価対象外です。");
            }

            private T First<T>(T[] transitions, Func<T, bool> eligible,
                bool allowUnconditionalStateTransition = false) where T : AnimatorTransitionBase
            {
                bool IsValid(T candidate) => ValidTransition(candidate) ||
                    allowUnconditionalStateTransition && candidate is AnimatorStateTransition stateTransition &&
                    !stateTransition.hasExitTime && stateTransition.conditions.Length == 0;
                bool solo = transitions.Any(t => t && t.solo && !t.mute && IsValid(t));
                foreach (var transition in transitions)
                {
                    if (!transition || transition.mute || (solo && !transition.solo) ||
                        !IsValid(transition)) continue;
                    bool matches = true;
                    foreach (var condition in transition.conditions)
                    {
                        if (!defaults.TryGetValue(condition.parameter, out float value) || !IsFinite(value))
                        {
                            warn($"遷移条件「{condition.parameter}」の初期値がありません。");
                            matches = false;
                        }
                        else if (!ConditionMatches(condition.mode, value, condition.threshold)) matches = false;
                    }
                    if (matches && eligible(transition)) return transition;
                }
                return null;
            }

            private AnimatorState Route(AnimatorStateMachine machine, AnimatorTransitionBase transition, bool entering)
            {
                for (int hop = 0; machine && hop < MaxHops; hop++)
                {
                    if (entering)
                    {
                        Inspect(machine);
                        transition = First(machine.entryTransitions, _ => true);
                        if (!transition) return machine.defaultState;
                    }
                    if (!transition) return null;
                    if (transition.isExit)
                    {
                        var parent = parents[machine];
                        if (!parent) { machine = root; entering = true; continue; }
                        transition = First(parent.GetStateMachineTransitions(machine), _ => true);
                        machine = parent;
                        entering = false;
                        continue;
                    }
                    if (transition.destinationState) return transition.destinationState;
                    machine = transition.destinationStateMachine;
                    entering = true;
                }
                warn("ステートマシンの遷移先を確定できません。");
                return null;
            }

            private (AnimatorStateMachine owner, AnimatorStateTransition transition) FirstAnyStateTransition(
                AnimatorState state, Func<AnimatorState, Motion> motion)
            {
                if (!state || !owners.TryGetValue(state, out var machine)) return (null, null);
                for (var current = machine; current; current = parents[current])
                {
                    var transition = First(current.anyStateTransitions, candidate =>
                        (candidate.canTransitionToSelf || candidate.destinationState != state) &&
                        CanExit(candidate, state, motion), allowUnconditionalStateTransition: true);
                    if (transition) return (current, transition);
                }
                return (null, null);
            }

            internal AnimatorState Resolve(Func<AnimatorState, Motion> motion, out bool settled)
            {
                settled = false;
                var state = Route(root, null, true);
                if (!state) { warn("初期ステートがありません。"); return null; }
                var visited = new HashSet<string>(StringComparer.Ordinal);
                string previous = null;
                for (int hop = 0; hop < MaxHops; hop++)
                {
                    if (!owners.TryGetValue(state, out var machine)) break;
                    Inspect(machine);
                    ApplyDrivers(state);
                    string signature = state.GetInstanceID() + ":" + string.Join(";", defaults.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key + "=" + p.Value.ToString("R", System.Globalization.CultureInfo.InvariantCulture)));
                    // Re-entering the same state with the same parameters (self transition, or Exit -> Entry
                    // back into it) changes nothing that is shown: that is a steady state, not a cycle.
                    if (signature == previous) { settled = true; return state; }
                    previous = signature;
                    if (!visited.Add(signature)) break;
                    var anyState = FirstAnyStateTransition(state, motion);
                    var transition = anyState.transition;
                    var transitionOwner = anyState.owner;
                    if (!transition)
                    {
                        transition = First(state.transitions, t => CanExit(t, state, motion));
                        transitionOwner = machine;
                    }
                    if (!transition) { settled = true; return state; }
                    var next = Route(transitionOwner, transition, false);
                    if (!next) break;
                    state = next;
                }
                warn($"ステート「{state.name}」で初期遷移を打ち切りました。循環、遷移先の欠落、または上限到達です。");
                return state;
            }

            private void ApplyDrivers(AnimatorState state)
            {
                foreach (var behaviour in state.behaviours)
                {
                    if (!behaviour) continue;
                    if (behaviour.GetType().Name != "VRCAvatarParameterDriver")
                    {
                        warn($"ステート「{state.name}」のBehaviourによる初期化は評価対象外です。");
                        continue;
                    }
                    using var data = new SerializedObject(behaviour);
                    var parameters = data.FindProperty("parameters");
                    if (parameters == null || !parameters.isArray)
                    {
                        warn($"ステート「{state.name}」のParameter Driverを読み取れません。");
                        continue;
                    }
                    for (int i = 0; i < parameters.arraySize; i++)
                    {
                        var item = parameters.GetArrayElementAtIndex(i);
                        var type = item.FindPropertyRelative("type");
                        var name = item.FindPropertyRelative("name")?.stringValue;
                        var value = item.FindPropertyRelative("value");
                        if (type == null || type.enumValueIndex < 0 || type.enumValueIndex >= type.enumNames.Length ||
                            type.enumNames[type.enumValueIndex] != "Set" || string.IsNullOrEmpty(name) || value == null || !IsFinite(value.floatValue))
                        {
                            warn($"ステート「{state.name}」のSet以外または不正なParameter Driver操作は評価対象外です。");
                            continue;
                        }
                        defaults[name] = value.floatValue;
                    }
                }
            }

            private bool CanExit(AnimatorStateTransition transition, AnimatorState state, Func<AnimatorState, Motion> motion)
            {
                if (!transition.hasExitTime || transition.exitTime <= 0) return true;
                float speed = state.speed;
                if (state.speedParameterActive && defaults.TryGetValue(state.speedParameter, out float multiplier))
                    speed *= multiplier;
                if (state.timeParameterActive || speed <= 0)
                {
                    warn($"ステート「{state.name}」の終了時刻を初期値から判定できません。");
                    return false;
                }
                var clip = motion(state);
                if (!clip)
                {
                    warn($"ステート「{state.name}」にMotionがないため、終了時刻付き遷移を評価できません。");
                    return false;
                }
                return transition.exitTime <= 1 || clip.isLooping;
            }
        }
    }
}
