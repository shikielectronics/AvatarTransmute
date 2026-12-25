using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using Object = UnityEngine.Object;

namespace AvatarTransmute
{
    internal enum ExpressionParameterKind
    {
        Bool,
        Int,
        Float,
        Trigger
    }

    internal sealed class ExpressionMenuAssignment
    {
        internal string Parameter = "";
        internal float Value;

        internal ExpressionMenuAssignment()
        {
        }

        internal ExpressionMenuAssignment(string parameter, float value)
        {
            Parameter = parameter;
            Value = value;
        }
    }

    internal sealed class ExpressionShapeChange
    {
        internal string RendererId = "";
        internal string RendererPath = "";
        internal string Shape = "";
        internal float BaselineWeight;
        internal float SampledWeight;
    }

    internal sealed class ExpressionPose
    {
        internal bool Settled;
        internal bool TimeVarying;
        internal string TimeVaryingDetail = "";
        internal string Source = "";
        internal readonly Dictionary<string, float> Weights =
            new Dictionary<string, float>(StringComparer.Ordinal);
        internal readonly HashSet<string> ExportableRenderers =
            new HashSet<string>(StringComparer.Ordinal);
        internal readonly List<string> UnsupportedCurveMessages = new List<string>();
        internal ExpressionSceneState State;
    }

    internal sealed class ExpressionPoseDiff
    {
        internal readonly List<ExpressionShapeChange> Shapes = new List<ExpressionShapeChange>();
        internal readonly List<string> Unsupported = new List<string>();
        internal readonly List<string> NonShape = new List<string>();
        internal int ActiveChangeCount;
        internal int EnabledChangeCount;
        internal int MaterialChangeCount;
        internal int TransformChangeCount;
        internal bool TimeVarying;
        internal bool Settled = true;
        internal string Source = "";

        internal bool HasSceneChange => ActiveChangeCount > 0 || EnabledChangeCount > 0 ||
            MaterialChangeCount > 0 || TransformChangeCount > 0;

        internal bool HasAnyChange => Shapes.Count > 0 || Unsupported.Count > 0 ||
            NonShape.Count > 0 || HasSceneChange;

        internal string DescribeChanges()
        {
            var parts = new List<string>(5);
            if (ActiveChangeCount > 0)
                parts.Add(Localizer.Format("expression.custom.change_active", ActiveChangeCount));
            if (EnabledChangeCount > 0)
                parts.Add(Localizer.Format("expression.custom.change_enabled", EnabledChangeCount));
            if (MaterialChangeCount > 0)
                parts.Add(Localizer.Format("expression.custom.change_material", MaterialChangeCount));
            if (TransformChangeCount > 0)
                parts.Add(Localizer.Format("expression.custom.change_transform", TransformChangeCount));
            int shapeChanges = Shapes.Count + Unsupported.Count;
            if (shapeChanges > 0)
                parts.Add(Localizer.Format("expression.custom.change_shapes", shapeChanges));
            int otherChanges = NonShape.Count - ActiveChangeCount - EnabledChangeCount -
                MaterialChangeCount - TransformChangeCount;
            if (otherChanges > 0)
                parts.Add(Localizer.Format("expression.custom.change_other", otherChanges));
            return string.Join(" / ", parts);
        }
    }

    internal sealed class ExpressionTransformState
    {
        internal Vector3 Position;
        internal Quaternion Rotation;
        internal Vector3 Scale;
    }

    internal sealed class ExpressionSceneState
    {
        internal readonly List<float[]> Weights = new List<float[]>();
        internal readonly List<bool> Active = new List<bool>();
        internal readonly List<bool> Enabled = new List<bool>();
        internal readonly List<Material[]> Materials = new List<Material[]>();
        internal readonly List<ExpressionTransformState> Transforms = new List<ExpressionTransformState>();
    }

    /// <summary>
    /// Steps the merged VRChat FX Animator on a throwaway copy of the export avatar so
    /// transitions, exit time, layer composition and Write Defaults are evaluated by
    /// Unity instead of being approximated. The source avatar and assets are never modified.
    /// </summary>
    internal sealed class ExpressionAnimatorSampler : IDisposable
    {
        private const float StepSeconds = 1f / 60f;
        private const float MaxSeconds = 6f;
        private const int MinimumFrames = 3;
        private const int StableFrames = 3;
        private const int TimeVaryingFrames = 30;
        private const float ObservationMarginSeconds = 2f * StepSeconds;
        private const float WeightEpsilon = 0.001f;
        private const float DiffEpsilon = 0.01f;
        private const float TransformEpsilon = 0.0001f;

        private readonly GameObject host;
        private readonly GameObject clone;
        private readonly Animator animator;
        private readonly List<Object> ownedObjects = new List<Object>();
        private readonly string[] layerNames;
        private readonly List<SkinnedMeshRenderer> skins = new List<SkinnedMeshRenderer>();
        private readonly List<string> skinPaths = new List<string>();
        private readonly List<string> rendererIds = new List<string>();
        private readonly List<string[]> shapeNames = new List<string[]>();
        private readonly List<Renderer> renderers = new List<Renderer>();
        private readonly List<GameObject> objects = new List<GameObject>();
        private readonly List<Transform> transforms = new List<Transform>();
        private readonly Dictionary<string, ExpressionParameterKind> controllerKinds;
        private readonly Dictionary<string, ExpressionParameterKind> fallbackKinds;
        private readonly Dictionary<string, float> defaults;
        private readonly Dictionary<AnimationClip, List<string>> curveMessageCache =
            new Dictionary<AnimationClip, List<string>>();
        private readonly float[] weightBufferA;
        private readonly float[] weightBufferB;
        private ExpressionPose baseline;

        internal static Action<RuntimeAnimatorController> SamplingControllerCreatedHook;

        internal ExpressionPose Baseline => baseline;

        private ExpressionAnimatorSampler(GameObject host, GameObject clone, Animator animator,
            RuntimeAnimatorController runtime, AnimatorController controller,
            List<Object> ownedObjects,
            IReadOnlyDictionary<string, ExpressionParameterKind> controllerKinds,
            IReadOnlyDictionary<string, ExpressionParameterKind> fallbackKinds,
            IReadOnlyDictionary<string, float> defaults)
        {
            this.controllerKinds = controllerKinds == null
                ? new Dictionary<string, ExpressionParameterKind>(StringComparer.Ordinal)
                : new Dictionary<string, ExpressionParameterKind>(controllerKinds, StringComparer.Ordinal);
            this.fallbackKinds = fallbackKinds == null
                ? new Dictionary<string, ExpressionParameterKind>(StringComparer.Ordinal)
                : new Dictionary<string, ExpressionParameterKind>(fallbackKinds, StringComparer.Ordinal);
            this.defaults = defaults == null
                ? new Dictionary<string, float>(StringComparer.Ordinal)
                : new Dictionary<string, float>(defaults, StringComparer.Ordinal);

            this.host = host;
            this.clone = clone;
            this.animator = animator;
            if (ownedObjects != null) this.ownedObjects.AddRange(ownedObjects);
            animator.runtimeAnimatorController = runtime;
            animator.applyRootMotion = false;
            animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            animator.updateMode = AnimatorUpdateMode.Normal;
            animator.logWarnings = false;
            animator.fireEvents = false;
            animator.enabled = true;
            animator.speed = 1f;
            clone.SetActive(true);
            host.SetActive(true);

            layerNames = controller.layers.Select(layer => layer.name ?? "").ToArray();

            int totalBlendShapes = 0;
            foreach (var skin in clone.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (!skin || !skin.sharedMesh) continue;
                var mesh = skin.sharedMesh;
                var names = new string[mesh.blendShapeCount];
                for (int i = 0; i < names.Length; i++) names[i] = mesh.GetBlendShapeName(i);
                skins.Add(skin);
                skinPaths.Add(AnimationUtility.CalculateTransformPath(skin.transform, clone.transform));
                rendererIds.Add(AvatarIds.Of(clone.transform, skin.transform));
                shapeNames.Add(names);
                totalBlendShapes += names.Length;
            }
            weightBufferA = new float[totalBlendShapes];
            weightBufferB = new float[totalBlendShapes];
            renderers.AddRange(clone.GetComponentsInChildren<Renderer>(true).Where(renderer => renderer != null));
            objects.AddRange(clone.GetComponentsInChildren<Transform>(true).Select(transform => transform.gameObject));
            transforms.AddRange(clone.GetComponentsInChildren<Transform>(true));
        }

        internal static ExpressionAnimatorSampler Create(GameObject source, RuntimeAnimatorController runtime,
            IReadOnlyDictionary<string, ExpressionParameterKind> controllerKinds,
            IReadOnlyDictionary<string, ExpressionParameterKind> fallbackKinds,
            IReadOnlyDictionary<string, float> defaults, out string failure)
        {
            failure = null;
            if (!source)
            {
                failure = Localizer.Get("expression.sample.no_avatar");
                return null;
            }
            if (!runtime)
            {
                failure = Localizer.Get("expression.sample.no_controller");
                return null;
            }
            if (!Unwrap(runtime, out var controller))
            {
                failure = Localizer.Get("expression.sample.unsupported_controller");
                return null;
            }
            if (controller.layers == null || controller.layers.Length == 0)
            {
                failure = Localizer.Get("expression.sample.no_layers");
                return null;
            }

            GameObject host = null;
            GameObject clone = null;
            var ownedObjects = new List<Object>();
            ExpressionAnimatorSampler sampler = null;
            try
            {
                host = new GameObject("AvatarTransmute Expression Sampling");
                host.hideFlags = HideFlags.HideAndDontSave;
                host.SetActive(false);
                clone = Object.Instantiate(source, host.transform, false);
                clone.name = source.name;
                AvatarRootScale.RestoreForSampling(source, clone);
                clone.hideFlags = HideFlags.HideAndDontSave;
                var animator = clone.GetComponent<Animator>();
                if (!animator) animator = clone.AddComponent<Animator>();
                StripBehaviours(clone, animator);
                var isolatedRuntime = CloneControllerWithoutBehaviours(runtime, controller, ownedObjects);
                SamplingControllerCreatedHook?.Invoke(isolatedRuntime);
                sampler = new ExpressionAnimatorSampler(host, clone, animator, isolatedRuntime, controller,
                    ownedObjects, controllerKinds, fallbackKinds, defaults);
                sampler.Initialize(out failure);
                if (failure != null)
                {
                    sampler.Dispose();
                    return null;
                }
                return sampler;
            }
            catch (Exception exception)
            {
                if (sampler != null)
                {
                    sampler.Dispose();
                }
                else
                {
                    DestroyOwnedObjects(ownedObjects);
                    if (clone) Object.DestroyImmediate(clone);
                    if (host) Object.DestroyImmediate(host);
                }
                failure = exception.Message;
                return null;
            }
        }

        private static void StripBehaviours(GameObject copy, Animator keep)
        {
            foreach (var behaviour in copy.GetComponentsInChildren<Behaviour>(true))
            {
                if (!behaviour || behaviour == keep) continue;
                behaviour.enabled = false;
                Object.DestroyImmediate(behaviour);
            }
        }

        /// <summary>
        /// Creates an in-memory copy of <paramref name="runtime"/> with all
        /// StateMachineBehaviours omitted so EditMode sampling never executes user code
        /// or mutates shared assets.
        /// </summary>
        private static RuntimeAnimatorController CloneControllerWithoutBehaviours(
            RuntimeAnimatorController runtime, AnimatorController sourceController, List<Object> ownedObjects)
        {
            var clonedController = new AnimatorController
            {
                name = (sourceController.name ?? "FX") + " (Sampling Copy)",
                hideFlags = HideFlags.HideAndDontSave
            };
            ownedObjects.Add(clonedController);

            var parameters = sourceController.parameters;
            if (parameters != null && parameters.Length > 0)
            {
                var clonedParameters = new AnimatorControllerParameter[parameters.Length];
                for (int i = 0; i < parameters.Length; i++)
                {
                    var parameter = parameters[i];
                    clonedParameters[i] = new AnimatorControllerParameter
                    {
                        name = parameter.name,
                        type = parameter.type,
                        defaultBool = parameter.defaultBool,
                        defaultInt = parameter.defaultInt,
                        defaultFloat = parameter.defaultFloat
                    };
                }
                clonedController.parameters = clonedParameters;
            }

            var machineMap = new Dictionary<AnimatorStateMachine, AnimatorStateMachine>();
            var stateMap = new Dictionary<AnimatorState, AnimatorState>();
            var sourceLayers = sourceController.layers ?? Array.Empty<AnimatorControllerLayer>();
            var clonedLayers = new AnimatorControllerLayer[sourceLayers.Length];

            for (int i = 0; i < sourceLayers.Length; i++)
            {
                var sourceLayer = sourceLayers[i];
                AnimatorStateMachine clonedMachine = null;
                if (sourceLayer.syncedLayerIndex < 0 && sourceLayer.stateMachine)
                    clonedMachine = CloneStateMachineHierarchy(sourceLayer.stateMachine, machineMap, stateMap, ownedObjects);

                clonedLayers[i] = new AnimatorControllerLayer
                {
                    name = sourceLayer.name,
                    defaultWeight = sourceLayer.defaultWeight,
                    blendingMode = sourceLayer.blendingMode,
                    avatarMask = sourceLayer.avatarMask,
                    iKPass = sourceLayer.iKPass,
                    syncedLayerIndex = sourceLayer.syncedLayerIndex,
                    syncedLayerAffectsTiming = sourceLayer.syncedLayerAffectsTiming,
                    stateMachine = clonedMachine
                };
            }

            for (int i = 0; i < sourceLayers.Length; i++)
            {
                if (sourceLayers[i].syncedLayerIndex < 0) continue;
                foreach (var pair in stateMap)
                {
                    var effectiveMotion = sourceController.GetStateEffectiveMotion(pair.Key, i);
                    if (effectiveMotion != pair.Key.motion)
                        clonedLayers[i].SetOverrideMotion(pair.Value, effectiveMotion);
                }
            }

            clonedController.layers = clonedLayers;

            foreach (var pair in machineMap)
                CloneStateMachineTransitions(pair.Key, pair.Value, machineMap, stateMap, ownedObjects);

            if (runtime == sourceController)
                return clonedController;

            var overrideChain = new List<AnimatorOverrideController>();
            var current = runtime;
            int hops = 0;
            while (current is AnimatorOverrideController replacement && hops++ < 16)
            {
                overrideChain.Add(replacement);
                current = replacement.runtimeAnimatorController;
            }
            if (overrideChain.Count == 0)
                return clonedController;

            var clonedOverride = new AnimatorOverrideController(clonedController)
            {
                name = (runtime.name ?? "FX") + " (Sampling Override Copy)",
                hideFlags = HideFlags.HideAndDontSave
            };
            ownedObjects.Add(clonedOverride);
            var overrides = new List<KeyValuePair<AnimationClip, AnimationClip>>();
            for (int i = overrideChain.Count - 1; i >= 0; i--)
            {
                overrides.Clear();
                overrideChain[i].GetOverrides(overrides);
                foreach (var pair in overrides)
                {
                    if (pair.Key && pair.Value)
                        clonedOverride[pair.Key] = pair.Value;
                }
            }
            return clonedOverride;
        }

        private static AnimatorStateMachine CloneStateMachineHierarchy(
            AnimatorStateMachine source,
            Dictionary<AnimatorStateMachine, AnimatorStateMachine> machineMap,
            Dictionary<AnimatorState, AnimatorState> stateMap,
            List<Object> ownedObjects)
        {
            if (machineMap.TryGetValue(source, out var existing))
                return existing;

            var cloned = new AnimatorStateMachine
            {
                name = source.name,
                hideFlags = HideFlags.HideAndDontSave,
                anyStatePosition = source.anyStatePosition,
                entryPosition = source.entryPosition,
                exitPosition = source.exitPosition,
                parentStateMachinePosition = source.parentStateMachinePosition
            };
            ownedObjects.Add(cloned);
            machineMap[source] = cloned;

            var sourceChildStates = source.states;
            if (sourceChildStates != null && sourceChildStates.Length > 0)
            {
                var clonedChildStates = new List<ChildAnimatorState>(sourceChildStates.Length);
                foreach (var childState in sourceChildStates)
                {
                    var sourceState = childState.state;
                    if (!sourceState) continue;
                    var clonedState = new AnimatorState
                    {
                        name = sourceState.name,
                        hideFlags = HideFlags.HideAndDontSave,
                        motion = sourceState.motion,
                        speed = sourceState.speed,
                        speedParameter = sourceState.speedParameter,
                        speedParameterActive = sourceState.speedParameterActive,
                        cycleOffset = sourceState.cycleOffset,
                        cycleOffsetParameter = sourceState.cycleOffsetParameter,
                        cycleOffsetParameterActive = sourceState.cycleOffsetParameterActive,
                        mirror = sourceState.mirror,
                        mirrorParameter = sourceState.mirrorParameter,
                        mirrorParameterActive = sourceState.mirrorParameterActive,
                        timeParameter = sourceState.timeParameter,
                        timeParameterActive = sourceState.timeParameterActive,
                        writeDefaultValues = sourceState.writeDefaultValues,
                        tag = sourceState.tag,
                        iKOnFeet = sourceState.iKOnFeet
                    };
                    ownedObjects.Add(clonedState);
                    stateMap[sourceState] = clonedState;
                    clonedChildStates.Add(new ChildAnimatorState
                    {
                        state = clonedState,
                        position = childState.position
                    });
                }
                if (clonedChildStates.Count > 0)
                    cloned.states = clonedChildStates.ToArray();
            }

            if (source.defaultState && stateMap.TryGetValue(source.defaultState, out var defaultState))
                cloned.defaultState = defaultState;

            var sourceChildMachines = source.stateMachines;
            if (sourceChildMachines != null && sourceChildMachines.Length > 0)
            {
                var clonedChildMachines = new List<ChildAnimatorStateMachine>(sourceChildMachines.Length);
                foreach (var childMachine in sourceChildMachines)
                {
                    if (!childMachine.stateMachine) continue;
                    var clonedChild = CloneStateMachineHierarchy(childMachine.stateMachine, machineMap, stateMap, ownedObjects);
                    clonedChildMachines.Add(new ChildAnimatorStateMachine
                    {
                        stateMachine = clonedChild,
                        position = childMachine.position
                    });
                }
                if (clonedChildMachines.Count > 0)
                    cloned.stateMachines = clonedChildMachines.ToArray();
            }

            return cloned;
        }

        private static void CloneStateMachineTransitions(
            AnimatorStateMachine source,
            AnimatorStateMachine target,
            Dictionary<AnimatorStateMachine, AnimatorStateMachine> machineMap,
            Dictionary<AnimatorState, AnimatorState> stateMap,
            List<Object> ownedObjects)
        {
            foreach (var childState in source.states)
            {
                var sourceState = childState.state;
                if (!sourceState || !stateMap.TryGetValue(sourceState, out var targetState)) continue;
                var srcTransitions = sourceState.transitions;
                if (srcTransitions == null || srcTransitions.Length == 0) continue;
                var dstTransitions = new List<AnimatorStateTransition>(srcTransitions.Length);
                foreach (var src in srcTransitions)
                {
                    if (!src) continue;
                    var dst = CreateStateTransition(src, machineMap, stateMap, ownedObjects, allowExit: true);
                    if (dst) dstTransitions.Add(dst);
                }
                if (dstTransitions.Count > 0)
                    targetState.transitions = dstTransitions.ToArray();
            }

            var srcAnyStateTransitions = source.anyStateTransitions;
            if (srcAnyStateTransitions != null && srcAnyStateTransitions.Length > 0)
            {
                var dstAnyStateTransitions = new List<AnimatorStateTransition>(srcAnyStateTransitions.Length);
                foreach (var src in srcAnyStateTransitions)
                {
                    if (!src) continue;
                    var dst = CreateStateTransition(src, machineMap, stateMap, ownedObjects, allowExit: false);
                    if (dst) dstAnyStateTransitions.Add(dst);
                }
                if (dstAnyStateTransitions.Count > 0)
                    target.anyStateTransitions = dstAnyStateTransitions.ToArray();
            }

            var srcEntryTransitions = source.entryTransitions;
            if (srcEntryTransitions != null && srcEntryTransitions.Length > 0)
            {
                var dstEntryTransitions = new List<AnimatorTransition>(srcEntryTransitions.Length);
                foreach (var src in srcEntryTransitions)
                {
                    if (!src) continue;
                    var dst = CreateTransition(src, machineMap, stateMap, ownedObjects, allowExit: false);
                    if (dst) dstEntryTransitions.Add(dst);
                }
                if (dstEntryTransitions.Count > 0)
                    target.entryTransitions = dstEntryTransitions.ToArray();
            }

            foreach (var childMachine in source.stateMachines)
            {
                if (!childMachine.stateMachine || !machineMap.TryGetValue(childMachine.stateMachine, out var targetChild))
                    continue;
                var srcMachineTransitions = source.GetStateMachineTransitions(childMachine.stateMachine);
                if (srcMachineTransitions == null || srcMachineTransitions.Length == 0) continue;
                var dstMachineTransitions = new List<AnimatorTransition>(srcMachineTransitions.Length);
                foreach (var src in srcMachineTransitions)
                {
                    if (!src) continue;
                    var dst = CreateTransition(src, machineMap, stateMap, ownedObjects, allowExit: true);
                    if (dst) dstMachineTransitions.Add(dst);
                }
                if (dstMachineTransitions.Count > 0)
                    target.SetStateMachineTransitions(targetChild, dstMachineTransitions.ToArray());
            }
        }

        private static AnimatorStateTransition CreateStateTransition(
            AnimatorStateTransition src,
            Dictionary<AnimatorStateMachine, AnimatorStateMachine> machineMap,
            Dictionary<AnimatorState, AnimatorState> stateMap,
            List<Object> ownedObjects,
            bool allowExit)
        {
            AnimatorState destState = null;
            AnimatorStateMachine destMachine = null;
            bool isExit = allowExit && src.isExit;
            if (!isExit)
            {
                if (src.destinationState && stateMap.TryGetValue(src.destinationState, out var mappedState))
                    destState = mappedState;
                else if (src.destinationStateMachine && machineMap.TryGetValue(src.destinationStateMachine, out var mappedMachine))
                    destMachine = mappedMachine;
                else
                    return null;
            }

            var dst = new AnimatorStateTransition
            {
                hideFlags = HideFlags.HideAndDontSave,
                isExit = isExit,
                destinationState = destState,
                destinationStateMachine = destMachine,
                hasExitTime = src.hasExitTime,
                exitTime = src.exitTime,
                hasFixedDuration = src.hasFixedDuration,
                duration = src.duration,
                offset = src.offset,
                interruptionSource = src.interruptionSource,
                orderedInterruption = src.orderedInterruption,
                canTransitionToSelf = src.canTransitionToSelf,
                mute = src.mute,
                solo = src.solo,
                conditions = CloneConditions(src.conditions)
            };
            ownedObjects.Add(dst);
            return dst;
        }

        private static AnimatorTransition CreateTransition(
            AnimatorTransition src,
            Dictionary<AnimatorStateMachine, AnimatorStateMachine> machineMap,
            Dictionary<AnimatorState, AnimatorState> stateMap,
            List<Object> ownedObjects,
            bool allowExit)
        {
            AnimatorState destState = null;
            AnimatorStateMachine destMachine = null;
            bool isExit = allowExit && src.isExit;
            if (!isExit)
            {
                if (src.destinationState && stateMap.TryGetValue(src.destinationState, out var mappedState))
                    destState = mappedState;
                else if (src.destinationStateMachine && machineMap.TryGetValue(src.destinationStateMachine, out var mappedMachine))
                    destMachine = mappedMachine;
                else
                    return null;
            }

            var dst = new AnimatorTransition
            {
                hideFlags = HideFlags.HideAndDontSave,
                isExit = isExit,
                destinationState = destState,
                destinationStateMachine = destMachine,
                mute = src.mute,
                solo = src.solo,
                conditions = CloneConditions(src.conditions)
            };
            ownedObjects.Add(dst);
            return dst;
        }

        private static AnimatorCondition[] CloneConditions(AnimatorCondition[] source)
        {
            if (source == null || source.Length == 0)
                return Array.Empty<AnimatorCondition>();
            var copy = new AnimatorCondition[source.Length];
            for (int i = 0; i < source.Length; i++)
            {
                copy[i] = new AnimatorCondition
                {
                    mode = source[i].mode,
                    threshold = source[i].threshold,
                    parameter = source[i].parameter
                };
            }
            return copy;
        }

        private static void DestroyOwnedObjects(List<Object> objectsToDestroy)
        {
            for (int i = objectsToDestroy.Count - 1; i >= 0; i--)
            {
                var obj = objectsToDestroy[i];
                if (obj) Object.DestroyImmediate(obj);
            }
            objectsToDestroy.Clear();
        }

        private void Initialize(out string failure)
        {
            failure = null;
            try
            {
                baseline = Sample(null, out failure);
                if (baseline == null && string.IsNullOrEmpty(failure))
                    failure = Localizer.Get("expression.sample.baseline_failed");
                else if (baseline != null && !baseline.Settled && string.IsNullOrEmpty(failure))
                    failure = Localizer.Get("expression.sample.baseline_unsettled");
            }
            catch (Exception exception)
            {
                failure = exception.Message;
            }
        }

        internal ExpressionPose Sample(IEnumerable<ExpressionMenuAssignment> assignments, out string failure)
        {
            failure = null;
            try
            {
                if (baseline != null && baseline.State != null) Restore(baseline.State);
                animator.Rebind();
                ApplyDefaults();
                if (assignments != null)
                {
                    foreach (var assignment in assignments)
                    {
                        if (assignment == null || string.IsNullOrWhiteSpace(assignment.Parameter)) continue;
                        Apply(assignment.Parameter, assignment.Value);
                    }
                }
                return Step(assignments != null, out failure);
            }
            catch (Exception exception)
            {
                failure = exception.Message;
                return null;
            }
        }

        private void ApplyDefaults()
        {
            foreach (var pair in defaults)
            {
                if (string.IsNullOrWhiteSpace(pair.Key)) continue;
                if (Kind(pair.Key) == ExpressionParameterKind.Trigger)
                {
                    animator.ResetTrigger(pair.Key);
                    continue;
                }
                Apply(pair.Key, pair.Value);
            }
        }

        private void Apply(string parameter, float value)
        {
            if (string.IsNullOrWhiteSpace(parameter) || float.IsNaN(value) || float.IsInfinity(value)) return;
            switch (Kind(parameter))
            {
                case ExpressionParameterKind.Bool:
                    animator.SetBool(parameter, value >= 0.5f);
                    break;
                case ExpressionParameterKind.Int:
                    animator.SetInteger(parameter, Mathf.RoundToInt(value));
                    break;
                case ExpressionParameterKind.Trigger:
                    animator.SetTrigger(parameter);
                    break;
                default:
                    animator.SetFloat(parameter, value);
                    break;
            }
        }

        private ExpressionParameterKind Kind(string parameter)
        {
            if (controllerKinds.TryGetValue(parameter, out var kind)) return kind;
            if (fallbackKinds.TryGetValue(parameter, out kind)) return kind;
            return ExpressionParameterKind.Float;
        }

        private ExpressionPose Step(bool observeClipLength, out string failure)
        {
            return observeClipLength ? StepObserved(out failure) : StepStable(out failure);
        }

        private ExpressionPose StepObserved(out string failure)
        {
            failure = null;
            int maxFrames = Mathf.CeilToInt(MaxSeconds / StepSeconds);
            float[] current = weightBufferA;
            float[] previous = weightBufferB;
            int previousLength = -1;
            int frames = 0;
            bool transitionsEnded = false;
            bool previousFrameSettled = false;
            bool timeVarying = false;
            bool allLayersObserved = false;
            int layerCount = animator.layerCount;
            var observedHashes = new int[layerCount];
            var observedSeconds = new float[layerCount];
            var observing = new bool[layerCount];

            for (; frames < maxFrames; frames++)
            {
                animator.Update(StepSeconds);
                int currentLength = CaptureWeightVector(current);
                bool anyTransition = false;
                bool observed = true;
                for (int layer = 0; layer < layerCount; layer++)
                {
                    if (animator.GetLayerWeight(layer) <= 0.0001f)
                    {
                        observing[layer] = false;
                        continue;
                    }
                    if (animator.IsInTransition(layer))
                    {
                        anyTransition = true;
                        observing[layer] = false;
                        continue;
                    }
                    var state = animator.GetCurrentAnimatorStateInfo(layer);
                    if (!observing[layer] || observedHashes[layer] != state.fullPathHash)
                    {
                        observing[layer] = true;
                        observedHashes[layer] = state.fullPathHash;
                        observedSeconds[layer] = 0f;
                    }
                    float required = RequiredObservationSeconds(state);
                    if (observedSeconds[layer] + 0.0001f < required)
                    {
                        observedSeconds[layer] += StepSeconds;
                        observed = false;
                    }
                }

                transitionsEnded = !anyTransition;
                bool changed = previousLength >= 0 && !VectorsEqual(previous, previousLength, current, currentLength, WeightEpsilon);
                if (transitionsEnded && previousFrameSettled && changed) timeVarying = true;
                previousFrameSettled = transitionsEnded;
                allLayersObserved = transitionsEnded && observed;
                if (allLayersObserved && frames >= MinimumFrames) break;
                var swap = previous;
                previous = current;
                current = swap;
                previousLength = currentLength;
            }

            bool settled = transitionsEnded && !AnyInTransition() && allLayersObserved;
            if (!settled)
            {
                string seconds = (frames / 60f).ToString("0.0");
                failure = transitionsEnded && !AnyInTransition()
                    ? Localizer.Format("expression.sample.observation_incomplete", seconds)
                    : Localizer.Format("expression.sample.unsettled", seconds);
            }
            return BuildPose(settled, timeVarying, frames);
        }

        private ExpressionPose StepStable(out string failure)
        {
            failure = null;
            int maxFrames = Mathf.CeilToInt(MaxSeconds / StepSeconds);
            float[] current = weightBufferA;
            float[] previous = weightBufferB;
            int previousLength = -1;
            int stable = 0;
            int framesAfterTransitions = 0;
            bool transitionsEnded = false;
            bool timeVarying = false;
            int frames = 0;
            for (; frames < maxFrames; frames++)
            {
                animator.Update(StepSeconds);
                int currentLength = CaptureWeightVector(current);
                bool inTransition = AnyInTransition();
                if (!inTransition) transitionsEnded = true;
                bool changed = previousLength < 0 || !VectorsEqual(previous, previousLength, current, currentLength, WeightEpsilon);
                if (transitionsEnded && !changed)
                {
                    stable++;
                    if (stable >= StableFrames && frames >= MinimumFrames) break;
                }
                else
                {
                    stable = 0;
                }
                if (transitionsEnded)
                {
                    framesAfterTransitions++;
                    if (framesAfterTransitions >= TimeVaryingFrames && changed)
                    {
                        timeVarying = true;
                        break;
                    }
                }
                var swap = previous;
                previous = current;
                current = swap;
                previousLength = currentLength;
            }

            bool settled = transitionsEnded && !AnyInTransition();
            if (!settled)
                failure = Localizer.Format("expression.sample.unsettled", (frames / 60f).ToString("0.0"));
            return BuildPose(settled, timeVarying, frames);
        }

        private ExpressionPose BuildPose(bool settled, bool timeVarying, int frames)
        {
            var pose = new ExpressionPose
            {
                Settled = settled,
                TimeVarying = timeVarying,
                TimeVaryingDetail = timeVarying
                    ? Localizer.Format("expression.sample.time_varying", (frames / 60f).ToString("0.0"))
                    : "",
                Source = DescribeSource(),
                State = CaptureSceneState()
            };
            CapturePoseData(pose);
            return pose;
        }

        private float RequiredObservationSeconds(AnimatorStateInfo state)
        {
            float length = state.length;
            if (float.IsNaN(length) || float.IsInfinity(length) || length <= 0f) return 0f;
            float speed = Mathf.Abs(animator.speed * state.speed * state.speedMultiplier);
            if (float.IsNaN(speed) || float.IsInfinity(speed) || speed < 0.0001f) speed = 1f;
            return length / speed + ObservationMarginSeconds;
        }

        private bool AnyInTransition()
        {
            for (int layer = 0; layer < animator.layerCount; layer++)
                if (animator.GetLayerWeight(layer) > 0.0001f && animator.IsInTransition(layer)) return true;
            return false;
        }

        private int CaptureWeightVector(float[] destination)
        {
            int offset = 0;
            for (int skin = 0; skin < skins.Count; skin++)
            {
                var mesh = skins[skin].sharedMesh;
                int count = Mathf.Min(shapeNames[skin].Length, mesh ? mesh.blendShapeCount : 0);
                for (int shape = 0; shape < count; shape++)
                    destination[offset++] = skins[skin].GetBlendShapeWeight(shape);
            }
            return offset;
        }

        private static bool VectorsEqual(float[] a, int lengthA, float[] b, int lengthB, float epsilon)
        {
            if (a == null || b == null || lengthA != lengthB) return false;
            for (int i = 0; i < lengthA; i++)
                if (Mathf.Abs(a[i] - b[i]) > epsilon) return false;
            return true;
        }

        private void CapturePoseData(ExpressionPose pose)
        {
            pose.Weights.Clear();
            pose.ExportableRenderers.Clear();
            for (int skin = 0; skin < skins.Count; skin++)
            {
                var renderer = skins[skin];
                var names = shapeNames[skin];
                int count = Mathf.Min(names.Length, renderer.sharedMesh ? renderer.sharedMesh.blendShapeCount : 0);
                for (int shape = 0; shape < count; shape++)
                    pose.Weights[Key(rendererIds[skin], names[shape])] = renderer.GetBlendShapeWeight(shape);
                if (renderer.enabled && renderer.gameObject.activeInHierarchy)
                    pose.ExportableRenderers.Add(rendererIds[skin]);
            }
            pose.UnsupportedCurveMessages.Clear();
            pose.UnsupportedCurveMessages.AddRange(DescribeUnsupportedCurves());
        }

        internal ExpressionPoseDiff Compare(ExpressionPose item)
        {
            var diff = new ExpressionPoseDiff
            {
                TimeVarying = item.TimeVarying,
                Settled = item.Settled,
                Source = item.Source
            };
            if (item.State == null) return diff;

            for (int skin = 0; skin < skins.Count; skin++)
            {
                string path = skinPaths[skin];
                string rendererId = rendererIds[skin];
                bool exportable = baseline.ExportableRenderers.Contains(rendererId);
                var names = shapeNames[skin];
                for (int shape = 0; shape < names.Length; shape++)
                {
                    string key = Key(rendererId, names[shape]);
                    if (!baseline.Weights.TryGetValue(key, out float before) ||
                        !item.Weights.TryGetValue(key, out float after)) continue;
                    if (Mathf.Abs(after - before) <= DiffEpsilon) continue;
                    if (!exportable)
                    {
                        diff.Unsupported.Add(Localizer.Format("expression.sample.hidden_renderer_change",
                            path, names[shape]));
                        continue;
                    }
                    if (after < before)
                    {
                        diff.Unsupported.Add(Localizer.Format("expression.sample.negative_delta", path,
                            names[shape], before.ToString("0.##"), after.ToString("0.##")));
                        continue;
                    }
                    diff.Shapes.Add(new ExpressionShapeChange
                    {
                        RendererId = rendererId,
                        RendererPath = path,
                        Shape = names[shape],
                        BaselineWeight = before,
                        SampledWeight = after
                    });
                }
            }

            CompareActive(diff, item.State);
            CompareEnabled(diff, item.State);
            CompareMaterials(diff, item.State);
            CompareTransforms(diff, item.State);
            var baselineMessages = new HashSet<string>(baseline.UnsupportedCurveMessages, StringComparer.Ordinal);
            foreach (string message in item.UnsupportedCurveMessages)
                if (baselineMessages.Add(message)) diff.NonShape.Add(message);
            return diff;
        }

        private void CompareActive(ExpressionPoseDiff diff, ExpressionSceneState current)
        {
            var before = baseline.State;
            if (before == null || before.Active.Count != current.Active.Count) return;
            for (int i = 0; i < objects.Count; i++)
            {
                if (before.Active[i] == current.Active[i]) continue;
                diff.ActiveChangeCount++;
                diff.NonShape.Add(Localizer.Format("expression.sample.active_change",
                    PathOf(objects[i].transform), before.Active[i], current.Active[i]));
            }
        }

        private void CompareEnabled(ExpressionPoseDiff diff, ExpressionSceneState current)
        {
            var before = baseline.State;
            if (before == null || before.Enabled.Count != current.Enabled.Count) return;
            for (int i = 0; i < renderers.Count; i++)
            {
                if (before.Enabled[i] == current.Enabled[i]) continue;
                diff.EnabledChangeCount++;
                diff.NonShape.Add(Localizer.Format("expression.sample.enabled_change",
                    PathOf(renderers[i].transform), before.Enabled[i], current.Enabled[i]));
            }
        }

        private void CompareMaterials(ExpressionPoseDiff diff, ExpressionSceneState current)
        {
            var before = baseline.State;
            if (before == null || before.Materials.Count != current.Materials.Count) return;
            for (int i = 0; i < renderers.Count; i++)
            {
                var a = before.Materials[i];
                var b = current.Materials[i];
                int count = Math.Min(a?.Length ?? 0, b?.Length ?? 0);
                for (int slot = 0; slot < count; slot++)
                {
                    if (a[slot] == b[slot]) continue;
                    diff.MaterialChangeCount++;
                    diff.NonShape.Add(Localizer.Format("expression.sample.material_change",
                        PathOf(renderers[i].transform), slot,
                        a[slot] ? a[slot].name : "none", b[slot] ? b[slot].name : "none"));
                }
            }
        }

        private void CompareTransforms(ExpressionPoseDiff diff, ExpressionSceneState current)
        {
            var before = baseline.State;
            if (before == null || before.Transforms.Count != current.Transforms.Count) return;
            for (int i = 0; i < transforms.Count; i++)
            {
                var a = before.Transforms[i];
                var b = current.Transforms[i];
                bool position = (a.Position - b.Position).sqrMagnitude > TransformEpsilon * TransformEpsilon;
                bool rotation = Quaternion.Angle(a.Rotation, b.Rotation) > 0.01f;
                bool scale = (a.Scale - b.Scale).sqrMagnitude > TransformEpsilon * TransformEpsilon;
                if (!position && !rotation && !scale) continue;
                diff.TransformChangeCount++;
                diff.NonShape.Add(Localizer.Format("expression.sample.transform_change",
                    PathOf(transforms[i])));
            }
        }

        private string PathOf(Transform transform) =>
            transform ? AnimationUtility.CalculateTransformPath(transform, clone.transform) : "";

        private ExpressionSceneState CaptureSceneState()
        {
            var state = new ExpressionSceneState();
            for (int skin = 0; skin < skins.Count; skin++)
            {
                var mesh = skins[skin].sharedMesh;
                var weights = new float[shapeNames[skin].Length];
                int count = Mathf.Min(weights.Length, mesh ? mesh.blendShapeCount : 0);
                for (int shape = 0; shape < count; shape++)
                    weights[shape] = skins[skin].GetBlendShapeWeight(shape);
                state.Weights.Add(weights);
            }
            foreach (var gameObject in objects)
                state.Active.Add(gameObject.activeSelf);
            foreach (var renderer in renderers)
                state.Enabled.Add(renderer.enabled);
            foreach (var renderer in renderers)
                state.Materials.Add(renderer.sharedMaterials);
            foreach (var transform in transforms)
                state.Transforms.Add(new ExpressionTransformState
                {
                    Position = transform.localPosition,
                    Rotation = transform.localRotation,
                    Scale = transform.localScale
                });
            return state;
        }

        private void Restore(ExpressionSceneState state)
        {
            if (state == null || state.Weights.Count != skins.Count) return;
            for (int skin = 0; skin < skins.Count; skin++)
            {
                var weights = state.Weights[skin];
                var mesh = skins[skin].sharedMesh;
                int count = Mathf.Min(weights.Length, mesh ? mesh.blendShapeCount : 0);
                for (int shape = 0; shape < count; shape++)
                    skins[skin].SetBlendShapeWeight(shape, weights[shape]);
            }
            for (int i = 0; i < objects.Count; i++)
                if (objects[i] && objects[i].activeSelf != state.Active[i])
                    objects[i].SetActive(state.Active[i]);
            for (int i = 0; i < renderers.Count; i++)
                if (renderers[i] && renderers[i].enabled != state.Enabled[i])
                    renderers[i].enabled = state.Enabled[i];
            for (int i = 0; i < renderers.Count; i++)
                if (renderers[i])
                {
                    var materials = state.Materials[i];
                    if (materials == null) continue;
                    renderers[i].sharedMaterials = materials;
                }
            for (int i = 0; i < transforms.Count; i++)
            {
                var transform = transforms[i];
                if (!transform) continue;
                var value = state.Transforms[i];
                transform.localPosition = value.Position;
                transform.localRotation = value.Rotation;
                transform.localScale = value.Scale;
            }
        }

        private string DescribeSource()
        {
            var parts = new List<string>();
            for (int layer = 0; layer < animator.layerCount; layer++)
            {
                if (animator.GetLayerWeight(layer) <= 0.0001f) continue;
                string layerName = layer < layerNames.Length ? layerNames[layer] : layer.ToString();
                foreach (var clip in animator.GetCurrentAnimatorClipInfo(layer))
                    if (clip.clip && clip.weight > 0.001f)
                        parts.Add(layerName + ":" + clip.clip.name);
                foreach (var clip in animator.GetNextAnimatorClipInfo(layer))
                    if (clip.clip && clip.weight > 0.001f)
                        parts.Add(layerName + ":" + clip.clip.name);
            }
            return string.Join(" / ", parts.Distinct(StringComparer.Ordinal));
        }

        private IEnumerable<string> DescribeUnsupportedCurves()
        {
            var messages = new List<string>();
            var clips = new HashSet<AnimationClip>();
            for (int layer = 0; layer < animator.layerCount; layer++)
            {
                if (animator.GetLayerWeight(layer) <= 0.0001f) continue;
                foreach (var clip in animator.GetCurrentAnimatorClipInfo(layer))
                    if (clip.clip && clip.weight > 0.001f) clips.Add(clip.clip);
                foreach (var clip in animator.GetNextAnimatorClipInfo(layer))
                    if (clip.clip && clip.weight > 0.001f) clips.Add(clip.clip);
            }
            foreach (var clip in clips)
            {
                if (!curveMessageCache.TryGetValue(clip, out var clipMessages))
                {
                    clipMessages = InspectClip(clip);
                    curveMessageCache[clip] = clipMessages;
                }
                messages.AddRange(clipMessages);
            }
            return messages.Distinct(StringComparer.Ordinal);
        }

        private List<string> InspectClip(AnimationClip clip)
        {
            var messages = new List<string>();
            try
            {
                foreach (var binding in AnimationUtility.GetCurveBindings(clip))
                {
                    if (!SupportedCurve(binding))
                    {
                        messages.Add(UnsupportedMessage(clip, binding));
                        continue;
                    }
                    if (!Resolves(binding))
                        messages.Add(UnresolvedMessage(clip, binding));
                }
                foreach (var binding in AnimationUtility.GetObjectReferenceCurveBindings(clip))
                {
                    if (!SupportedObjectReference(binding))
                    {
                        messages.Add(UnsupportedMessage(clip, binding));
                        continue;
                    }
                    messages.Add(Localizer.Format("expression.sample.material_swap", clip.name,
                        string.IsNullOrEmpty(binding.path)
                            ? binding.propertyName
                            : binding.path + "/" + binding.propertyName));
                    if (!Resolves(binding))
                        messages.Add(UnresolvedMessage(clip, binding));
                }
            }
            catch (Exception exception)
            {
                messages.Add(Localizer.Format("expression.sample.clip_inspection_failed", clip.name,
                    exception.Message));
            }
            return messages;
        }

        private static string UnsupportedMessage(AnimationClip clip, EditorCurveBinding binding) =>
            Localizer.Format("expression.sample.unsupported_property", clip.name,
                string.IsNullOrEmpty(binding.path)
                    ? binding.propertyName
                    : binding.path + "/" + binding.propertyName);

        private static string UnresolvedMessage(AnimationClip clip, EditorCurveBinding binding) =>
            Localizer.Format("expression.sample.unresolved_binding", clip.name,
                string.IsNullOrEmpty(binding.path)
                    ? binding.propertyName
                    : binding.path + "/" + binding.propertyName);

        private bool Resolves(EditorCurveBinding binding)
        {
            Transform node = string.IsNullOrEmpty(binding.path)
                ? clone.transform
                : clone.transform.Find(binding.path);
            if (!node) return false;
            if (binding.type == typeof(GameObject) && binding.propertyName == "m_IsActive") return true;
            if (binding.type == typeof(SkinnedMeshRenderer) &&
                binding.propertyName.StartsWith("blendShape.", StringComparison.Ordinal))
            {
                string shape = binding.propertyName.Substring("blendShape.".Length);
                return node.GetComponents<SkinnedMeshRenderer>().Any(skin =>
                    skin && skin.sharedMesh && skin.sharedMesh.GetBlendShapeIndex(shape) >= 0);
            }
            if (typeof(Renderer).IsAssignableFrom(binding.type))
            {
                if (binding.propertyName.StartsWith("m_Materials.Array.data[", StringComparison.Ordinal))
                {
                    int start = "m_Materials.Array.data[".Length;
                    int end = binding.propertyName.IndexOf(']', start);
                    if (end < 0 || !int.TryParse(binding.propertyName.Substring(start, end - start),
                            out int slot)) return false;
                    var renderer = node.GetComponent(binding.type) as Renderer;
                    return renderer && slot >= 0 && slot < renderer.sharedMaterials.Length;
                }
                return node.GetComponents(binding.type).Length > 0;
            }
            if (typeof(Transform).IsAssignableFrom(binding.type)) return true;
            return true;
        }

        private static bool SupportedCurve(EditorCurveBinding binding)
        {
            if (binding.type == typeof(GameObject) && binding.propertyName == "m_IsActive") return true;
            if (typeof(Renderer).IsAssignableFrom(binding.type) && binding.propertyName == "m_Enabled") return true;
            if (binding.type == typeof(SkinnedMeshRenderer) &&
                binding.propertyName.StartsWith("blendShape.", StringComparison.Ordinal)) return true;
            if (binding.type != null && typeof(MonoBehaviour).IsAssignableFrom(binding.type) &&
                binding.type.Name.IndexOf("AnimatorTrackingControl", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
            if (typeof(Transform).IsAssignableFrom(binding.type) &&
                (binding.propertyName.StartsWith("m_LocalPosition", StringComparison.Ordinal) ||
                 binding.propertyName.StartsWith("m_LocalRotation", StringComparison.Ordinal) ||
                 binding.propertyName.StartsWith("m_LocalScale", StringComparison.Ordinal))) return true;
            return false;
        }

        private static bool SupportedObjectReference(EditorCurveBinding binding) =>
            typeof(Renderer).IsAssignableFrom(binding.type) &&
            binding.propertyName.StartsWith("m_Materials.Array.data[", StringComparison.Ordinal);

        private static string Key(string path, string shape) => path + "\n" + shape;

        internal static bool Unwrap(RuntimeAnimatorController runtime, out AnimatorController controller)
        {
            controller = null;
            int hops = 0;
            while (runtime is AnimatorOverrideController replacement && hops++ < 16)
                runtime = replacement.runtimeAnimatorController;
            controller = runtime as AnimatorController;
            return controller != null;
        }

        public void Dispose()
        {
            if (animator) animator.runtimeAnimatorController = null;
            if (clone) Object.DestroyImmediate(clone);
            if (host) Object.DestroyImmediate(host);
            DestroyOwnedObjects(ownedObjects);
        }
    }
}
