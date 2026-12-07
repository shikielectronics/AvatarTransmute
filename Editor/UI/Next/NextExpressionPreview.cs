using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace AvatarTransmute
{
    internal readonly struct NextExpressionPreviewBindingKey : IEquatable<NextExpressionPreviewBindingKey>
    {
        internal readonly string RendererId;
        internal readonly string BlendShape;

        internal NextExpressionPreviewBindingKey(string rendererId, string blendShape)
        {
            RendererId = rendererId;
            BlendShape = blendShape;
        }

        public bool Equals(NextExpressionPreviewBindingKey other) =>
            string.Equals(RendererId, other.RendererId, StringComparison.Ordinal) &&
            string.Equals(BlendShape, other.BlendShape, StringComparison.Ordinal);

        public override bool Equals(object obj) => obj is NextExpressionPreviewBindingKey other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                return ((RendererId == null ? 0 : StringComparer.Ordinal.GetHashCode(RendererId)) * 397) ^
                       (BlendShape == null ? 0 : StringComparer.Ordinal.GetHashCode(BlendShape));
            }
        }
    }

    internal static class ExpressionGazePose
    {
        internal static bool TryBind(GameObject root, out Transform head, out Transform leftEye, out Transform rightEye)
        {
            head = null;
            if (!AutomaticAssignment.TryGetBothEyeBones(root, out leftEye, out rightEye))
            {
                leftEye = rightEye = null;
                return false;
            }
            var animator = root.GetComponentsInChildren<Animator>(true)
                .FirstOrDefault(candidate => candidate && candidate.isHuman && candidate.avatar && candidate.avatar.isValid && candidate.avatar.isHuman);
            head = animator ? animator.GetBoneTransform(HumanBodyBones.Head) : null;
            if (!head) head = leftEye.parent ? leftEye.parent : root.transform;
            return true;
        }

        internal static bool IsGazePreset(string preset) =>
            ExpressionAssignmentStatus.IsGazePreset(preset);

        internal static Quaternion Rotation(Transform head, string preset, int strengthPercent) =>
            Rotation(head, preset, strengthPercent, LookAtWriter.GazeLimits.Default);

        internal static Quaternion Rotation(Transform head, string preset, int strengthPercent,
            LookAtWriter.GazeLimits limits)
        {
            if (!IsGazePreset(preset)) return Quaternion.identity;
            float angle = limits.For(preset, true) * Mathf.Clamp(strengthPercent, 0, 100) / 100f;
            return DirectionalRotation(head, preset, angle);
        }

        private static Quaternion DirectionalRotation(Transform head, string preset, float angle)
        {
            Vector3 right = head ? head.right : Vector3.right;
            Vector3 up = head ? head.up : Vector3.up;
            if (right.sqrMagnitude < 1e-8f) right = Vector3.right;
            if (up.sqrMagnitude < 1e-8f) up = Vector3.up;
            switch (preset)
            {
                case "lookUp": return Quaternion.AngleAxis(-angle, right.normalized);
                case "lookDown": return Quaternion.AngleAxis(angle, right.normalized);
                case "lookLeft": return Quaternion.AngleAxis(-angle, up.normalized);
                case "lookRight": return Quaternion.AngleAxis(angle, up.normalized);
                default: return Quaternion.identity;
            }
        }

        internal static void Apply(Transform head, Transform leftEye, Transform rightEye, string preset,
            int strengthPercent, Quaternion leftBaseline, Quaternion rightBaseline) =>
            Apply(head, leftEye, rightEye, preset, strengthPercent, leftBaseline, rightBaseline,
                LookAtWriter.GazeLimits.Default);

        internal static void Apply(Transform head, Transform leftEye, Transform rightEye, string preset,
            int strengthPercent, Quaternion leftBaseline, Quaternion rightBaseline, LookAtWriter.GazeLimits limits)
        {
            if (!IsGazePreset(preset))
            {
                Restore(leftEye, rightEye, leftBaseline, rightBaseline);
                return;
            }
            float strength = Mathf.Clamp(strengthPercent, 0, 100) / 100f;
            if (leftEye) leftEye.rotation = DirectionalRotation(head, preset,
                limits.For(preset, true) * strength) * leftBaseline;
            if (rightEye) rightEye.rotation = DirectionalRotation(head, preset,
                limits.For(preset, false) * strength) * rightBaseline;
        }

        internal static void Restore(Transform leftEye, Transform rightEye, Quaternion leftBaseline,
            Quaternion rightBaseline)
        {
            if (leftEye) leftEye.rotation = leftBaseline;
            if (rightEye) rightEye.rotation = rightBaseline;
        }
    }

    internal static class NextExpressionPreviewLogic
    {
        internal static Dictionary<NextExpressionPreviewBindingKey, float> MapBindings(
            IEnumerable<ExpressionBinding> bindings, string preset)
        {
            var result = new Dictionary<NextExpressionPreviewBindingKey, float>();
            if (bindings == null) return result;

            foreach (var binding in bindings)
            {
                if (binding == null || !string.Equals(binding.preset, preset, StringComparison.Ordinal)) continue;
                var key = new NextExpressionPreviewBindingKey(binding.rendererId, binding.blendShape);

                // UniVRM keeps the first morph target binding when an expression contains duplicates.
                if (!result.ContainsKey(key)) result.Add(key, binding.weight);
            }

            return result;
        }

        internal static float ScaleWeight(float baselineWeight, float bindingWeight, int strengthPercent)
        {
            float strength = Mathf.Clamp(strengthPercent, 0, 100) / 100f;
            return baselineWeight + (bindingWeight * 100f - baselineWeight) * strength;
        }

        internal static Color ScaleColor(Color baseline, Color target, int strengthPercent)
        {
            float strength = Mathf.Clamp(strengthPercent, 0, 100) / 100f;
            return Color.Lerp(baseline, target, strength);
        }
    }

    internal sealed class NextExpressionPreviewCleanup : IDisposable
    {
        private readonly List<Action> actions = new List<Action>();
        private bool disposed;

        internal bool IsDisposed => disposed;

        internal void Add(Action action)
        {
            if (action == null) return;
            if (disposed)
            {
                action();
                return;
            }
            actions.Add(action);
        }

        internal void Reset()
        {
            if (disposed) return;
            RunAll();
        }

        public void Dispose()
        {
            if (disposed) return;
            RunAll();
            disposed = true;
        }

        private void RunAll()
        {
            Exception firstError = null;
            for (int i = actions.Count - 1; i >= 0; i--)
            {
                try { actions[i]?.Invoke(); }
                catch (Exception error) { if (firstError == null) firstError = error; }
            }
            actions.Clear();
            if (firstError != null) throw firstError;
        }
    }

    internal sealed class NextExpressionPreview : IDisposable
    {
        private sealed class SourceState
        {
            internal Dictionary<NextExpressionPreviewBindingKey, float> Shapes;
            internal ExpressionMaterialBinding[] Materials;
        }

        private sealed class ShapeTarget
        {
            internal SkinnedMeshRenderer Renderer;
            internal int Index;
        }

        private readonly struct MaterialTargetKey : IEquatable<MaterialTargetKey>
        {
            internal readonly Material Material;
            internal readonly string Type;
            internal string PropertyName => Type == "shadeColor" ? "_ShadeColor" : "_Color";

            internal MaterialTargetKey(Material material, string type)
            {
                Material = material;
                Type = type;
            }

            public bool Equals(MaterialTargetKey other) => ReferenceEquals(Material, other.Material) &&
                string.Equals(Type, other.Type, StringComparison.Ordinal);

            public override bool Equals(object obj) => obj is MaterialTargetKey other && Equals(other);

            public override int GetHashCode()
            {
                unchecked
                {
                    return ((Material ? Material.GetInstanceID() : 0) * 397) ^
                           (Type == null ? 0 : StringComparer.Ordinal.GetHashCode(Type));
                }
            }
        }

        private sealed class PreparedExpressionPreview : IDisposable
        {
            internal GameObject Source;
            internal GameObject Copy;
            internal PreviewRenderUtility Preview;
            internal readonly List<Material> OwnedMaterials = new List<Material>();
            internal Transform Head, LeftEye, RightEye;
            internal Quaternion LeftEyeBaseline, RightEyeBaseline;
            internal LookAtWriter.GazeLimits GazeLimits;
            internal Vector3 Focus, HomeFocus, Forward, Up;
            internal float DefaultDistance, MinDistance, MaxDistance;
            private bool disposed;

            public void Dispose()
            {
                if (disposed) return;
                disposed = true;
                if (Preview != null)
                {
                    try { Preview.Cleanup(); }
                    catch (Exception error) { Debug.LogException(error); }
                    Preview = null;
                }
                foreach (var material in OwnedMaterials)
                    if (material) UnityEngine.Object.DestroyImmediate(material);
                OwnedMaterials.Clear();
                if (Copy) UnityEngine.Object.DestroyImmediate(Copy);
                Copy = null;
            }
        }

        private readonly IMGUIContainer view;
        private readonly Label status;
        private readonly NextExpressionPreviewCleanup cleanup = new NextExpressionPreviewCleanup();
        private readonly NextIncrementalPreviewRunner<PreparedExpressionPreview> prepareRunner =
            new NextIncrementalPreviewRunner<PreparedExpressionPreview>(0.02, 0.0035);
        private readonly Dictionary<string, SourceState> sourceStates = new Dictionary<string, SourceState>(StringComparer.Ordinal);
        private readonly Dictionary<NextExpressionPreviewBindingKey, ShapeTarget> shapeTargets =
            new Dictionary<NextExpressionPreviewBindingKey, ShapeTarget>();
        private readonly Dictionary<NextExpressionPreviewBindingKey, float> baselineWeights =
            new Dictionary<NextExpressionPreviewBindingKey, float>();
        private readonly HashSet<NextExpressionPreviewBindingKey> activeShapeKeys =
            new HashSet<NextExpressionPreviewBindingKey>();
        private readonly Dictionary<MaterialTargetKey, Color> baselineColors = new Dictionary<MaterialTargetKey, Color>();
        private readonly HashSet<MaterialTargetKey> activeMaterials = new HashSet<MaterialTargetKey>();
        private readonly List<KeyValuePair<MaterialTargetKey, Color>> cachedMaterialTargets =
            new List<KeyValuePair<MaterialTargetKey, Color>>();
        private bool materialTargetsDirty = true;

        internal int PreviewBuildCount { get; private set; }
        internal bool ShowsAfter => showAfter;

        private GameObject source;
        private GameObject copy;
        private VrmExportOptions options;
        private PreviewRenderUtility preview;
        private Texture renderedTexture;
        private IVisualElementScheduledItem pendingRepaint;
        private Dictionary<NextExpressionPreviewBindingKey, float> afterShapes =
            new Dictionary<NextExpressionPreviewBindingKey, float>();
        private ExpressionMaterialBinding[] afterMaterials = Array.Empty<ExpressionMaterialBinding>();
        private string selectedPreset;
        private string messageKey;
        private bool showAfter = true;
        private Transform headBone, leftEyeBone, rightEyeBone;
        private Quaternion leftEyeBaseline, rightEyeBaseline;
        private LookAtWriter.GazeLimits gazeLimits = LookAtWriter.GazeLimits.Default;
        private bool gazeApplied;
        private bool dirty = true;
        private bool disposed;
        private int strength = 100;
        private float yaw;
        private float pitch;
        private float distance;
        private float defaultDistance;
        private float minDistance;
        private float maxDistance;
        private float lastWidth = -1;
        private float lastHeight = -1;
        private Color lastBackground;
        private bool hasBackground;
        private Vector3 focus;
        private Vector3 homeFocus;
        private Vector3 forward;
        private Vector3 up;
        private readonly NextPreviewPointerTracker pointer = new NextPreviewPointerTracker();
        private int pointerControlId;

        internal NextExpressionPreview(IMGUIContainer view, Label status)
        {
            this.view = view;
            this.status = status;
            view.onGUIHandler = Draw;
            view.RegisterCallback<DetachFromPanelEvent>(OnDetached);
            view.RegisterCallback<AttachToPanelEvent>(OnAttached);
            view.RegisterCallback<WheelEvent>(evt =>
            {
                if (!copy) return;
                ApplyZoomDelta(evt.delta.y);
                evt.StopPropagation();
                evt.PreventDefault();
            });
            view.RegisterCallback<ContextClickEvent>(evt =>
            {
                evt.StopPropagation();
                evt.PreventDefault();
            });
            AssemblyReloadEvents.beforeAssemblyReload += Dispose;
            EditorApplication.quitting += Dispose;
        }

        internal void Sync(GameObject avatar, VrmExportOptions exportOptions,
            IReadOnlyList<NextExpressionPreset> presets, NextExpressionPreset selected)
        {
            if (disposed) return;
            if (!ReferenceEquals(source, avatar))
            {
                Reset();
                source = avatar;
            }

            options = exportOptions;
            CacheSourceStates(presets);
            selectedPreset = selected?.Name;
            afterShapes = selected == null
                ? new Dictionary<NextExpressionPreviewBindingKey, float>()
                : NextExpressionPreviewLogic.MapBindings(selected.Shapes, selected.Name);
            afterMaterials = CopyMaterials(selected?.Materials);
            bool hasBindings = afterShapes.Count > 0 || afterMaterials.Length > 0;
            bool neutral = ExpressionAssignmentStatus.IsDefaultPosePreset(selected?.Name);
            bool gaze = ExpressionAssignmentStatus.IsGazePreset(selected?.Name) &&
                AutomaticAssignment.HasBothEyeBones(avatar);

            if (!avatar)
            {
                messageKey = "exp_preview_no_head";
                ReleaseRendererResources();
            }
            else if (!hasBindings && !neutral && !gaze)
            {
                // Keep the cloned avatar and PreviewRenderUtility warm so switching between
                // unassigned and assigned presets does not synchronously re-instantiate the avatar.
                messageKey = "exp_preview_empty";
            }
            else if (EnsurePreview())
            {
                messageKey = null;
            }

            materialTargetsDirty = true;
            RefreshStatus();
            dirty = true;
            RequestRepaint();
        }

        internal void UpdateBindings(NextExpressionPreset preset)
        {
            if (disposed || preset == null || !string.Equals(preset.Name, selectedPreset, StringComparison.Ordinal)) return;
            afterShapes = NextExpressionPreviewLogic.MapBindings(preset.Shapes, preset.Name);
            afterMaterials = CopyMaterials(preset.Materials);
            bool hasBindings = afterShapes.Count > 0 || afterMaterials.Length > 0;
            bool neutral = ExpressionAssignmentStatus.IsDefaultPosePreset(preset.Name);
            bool gaze = ExpressionAssignmentStatus.IsGazePreset(preset.Name) &&
                AutomaticAssignment.HasBothEyeBones(source);
            if (!hasBindings && !neutral && !gaze)
            {
                messageKey = "exp_preview_empty";
            }
            else if (EnsurePreview())
            {
                messageKey = null;
            }
            materialTargetsDirty = true;
            RefreshStatus();
            dirty = true;
            RequestRepaint();
        }

        internal void ResetSourceSnapshots()
        {
            sourceStates.Clear();
            materialTargetsDirty = true;
        }

        internal void SetAfter(bool value)
        {
            if (showAfter == value) return;
            showAfter = value;
            materialTargetsDirty = true;
            MarkDirty();
        }

        internal void SetStrength(int value)
        {
            value = Mathf.Clamp(value, 0, 100);
            if (strength == value) return;
            strength = value;
            MarkDirty();
        }

        internal void Reset()
        {
            prepareRunner.Cancel();
            ReleaseRendererResources();
            sourceStates.Clear();
            source = null;
            selectedPreset = null;
            options = null;
            headBone = null;
            leftEyeBone = rightEyeBone = null;
            gazeApplied = false;
            gazeLimits = LookAtWriter.GazeLimits.Default;
            afterShapes.Clear();
            afterMaterials = Array.Empty<ExpressionMaterialBinding>();
            messageKey = null;
            RefreshStatus();
            dirty = true;
        }

        public void Dispose()
        {
            if (disposed) return;
            Reset();
            disposed = true;
            view.UnregisterCallback<DetachFromPanelEvent>(OnDetached);
            view.UnregisterCallback<AttachToPanelEvent>(OnAttached);
            AssemblyReloadEvents.beforeAssemblyReload -= Dispose;
            EditorApplication.quitting -= Dispose;
            prepareRunner.Dispose();
            cleanup.Dispose();
        }

        private void OnDetached(DetachFromPanelEvent evt) => Dispose();
        private void OnAttached(AttachToPanelEvent evt) => RequestRepaint();

        private void RefreshStatus()
        {
            bool showMessage = !string.IsNullOrEmpty(messageKey);
            status.text = showMessage ? Localizer.Get("ui.next." + messageKey) : string.Empty;
            status.style.display = showMessage ? DisplayStyle.Flex : DisplayStyle.None;
            view.style.opacity = showMessage ? 0f : 1f;
            view.pickingMode = showMessage ? PickingMode.Ignore : PickingMode.Position;
        }

        private void CacheSourceStates(IReadOnlyList<NextExpressionPreset> presets)
        {
            if (presets == null) return;
            foreach (var preset in presets)
            {
                if (preset == null || string.IsNullOrEmpty(preset.Name) || sourceStates.ContainsKey(preset.Name)) continue;
                sourceStates.Add(preset.Name, new SourceState
                {
                    Shapes = NextExpressionPreviewLogic.MapBindings(preset.Shapes, preset.Name),
                    Materials = CopyMaterials(preset.Materials)
                });
            }
        }

        private static ExpressionMaterialBinding[] CopyMaterials(IEnumerable<ExpressionMaterialBinding> bindings) =>
            (bindings ?? Enumerable.Empty<ExpressionMaterialBinding>()).Where(binding => binding != null)
                .Select(binding => new ExpressionMaterialBinding
                {
                    preset = binding.preset,
                    rendererId = binding.rendererId,
                    materialSlot = binding.materialSlot,
                    colorType = binding.colorType,
                    color = binding.color
                }).ToArray();

        private bool EnsurePreview()
        {
            if (preview != null && copy) return true;
            if (!source)
            {
                messageKey = "exp_preview_no_head";
                return false;
            }

            var sourceAnimator = source.GetComponentsInChildren<Animator>(true)
                .FirstOrDefault(candidate => candidate && candidate.isHuman && candidate.avatar && candidate.avatar.isHuman);
            if (!sourceAnimator || !sourceAnimator.GetBoneTransform(HumanBodyBones.Head))
            {
                messageKey = "exp_preview_no_head";
                return false;
            }

            if (prepareRunner.IsRunning)
            {
                messageKey = "optimization_preview_loading";
                return false;
            }

            PreviewBuildCount++;
            materialTargetsDirty = true;
            messageKey = "optimization_preview_loading";
            var requestedSource = source;
            prepareRunner.Request(() => new BuildPreviewJob(requestedSource),
                prepared =>
                {
                    if (disposed || prepared == null || !ReferenceEquals(source, requestedSource))
                    {
                        prepared?.Dispose();
                        return;
                    }
                    AdoptPrepared(prepared);
                },
                _ =>
                {
                    if (disposed) return;
                    messageKey = "exp_preview_unavailable";
                    RefreshStatus();
                });
            return false;
        }

        private void AdoptPrepared(PreparedExpressionPreview prepared)
        {
            ReleaseRendererResources();
            cleanup.Add(() => prepared.Dispose());
            preview = prepared.Preview;
            copy = prepared.Copy;
            headBone = prepared.Head;
            leftEyeBone = prepared.LeftEye;
            rightEyeBone = prepared.RightEye;
            leftEyeBaseline = prepared.LeftEyeBaseline;
            rightEyeBaseline = prepared.RightEyeBaseline;
            gazeLimits = prepared.GazeLimits;
            focus = prepared.Focus;
            homeFocus = prepared.HomeFocus;
            forward = prepared.Forward;
            up = prepared.Up;
            defaultDistance = prepared.DefaultDistance;
            minDistance = prepared.MinDistance;
            maxDistance = prepared.MaxDistance;
            distance = defaultDistance;
            yaw = 0f;
            pitch = 0f;
            gazeApplied = false;
            messageKey = null;
            materialTargetsDirty = true;
            dirty = true;
            RefreshStatus();
            RequestRepaint();
        }

        private sealed class BuildPreviewJob : NextIncrementalPreviewJob<PreparedExpressionPreview>
        {
            private readonly GameObject source;
            private GameObject holder;
            private GameObject copy;
            private PreviewRenderUtility preview;
            private PreparedExpressionPreview result;
            private readonly List<Material> ownedMaterials = new List<Material>();
            private readonly Dictionary<Material, Material> materialCopies = new Dictionary<Material, Material>();
            private Behaviour[] behaviours;
            private Renderer[] renderers;
            private int behaviourIndex;
            private int rendererIndex;
            private int phase;
            private bool complete;

            internal BuildPreviewJob(GameObject source)
            {
                this.source = source;
            }

            internal override bool IsComplete => complete;

            internal override float Progress
            {
                get
                {
                    if (complete) return 1f;
                    if (phase <= 3 && behaviours != null && behaviours.Length > 0)
                        return 0.15f + 0.2f * Mathf.Clamp01(behaviourIndex / (float)behaviours.Length);
                    if (phase >= 4 && renderers != null && renderers.Length > 0)
                        return 0.35f + 0.55f * Mathf.Clamp01(rendererIndex / (float)renderers.Length);
                    return 0.1f;
                }
            }

            internal override void Step(NextPreviewWorkBudget budget)
            {
                if (complete) return;
                switch (phase)
                {
                    case 0:
                        BeginClone();
                        break;
                    case 1:
                        MeasureFace();
                        break;
                    case 2:
                        behaviours = copy ? copy.GetComponentsInChildren<Behaviour>(true) : null;
                        behaviourIndex = 0;
                        phase = 3;
                        break;
                    case 3:
                        while (behaviours != null && behaviourIndex < behaviours.Length && budget.HasTime)
                        {
                            var behaviour = behaviours[behaviourIndex++];
                            if (behaviour) UnityEngine.Object.DestroyImmediate(behaviour);
                        }
                        if (behaviours == null || behaviourIndex >= behaviours.Length)
                        {
                            renderers = copy ? copy.GetComponentsInChildren<Renderer>(true) : null;
                            rendererIndex = 0;
                            phase = 4;
                        }
                        break;
                    case 4:
                        while (renderers != null && rendererIndex < renderers.Length && budget.HasTime)
                        {
                            CopyRendererMaterials(renderers[rendererIndex++]);
                        }
                        if (renderers == null || rendererIndex >= renderers.Length)
                            phase = 5;
                        break;
                    default:
                        FinishClone();
                        break;
                }
            }

            private void BeginClone()
            {
                holder = new GameObject("Avatar Transmute Expression Preview")
                    { hideFlags = HideFlags.HideAndDontSave };
                holder.SetActive(false);
                copy = UnityEngine.Object.Instantiate(source, holder.transform, false);
                if (!copy) throw new InvalidOperationException("The expression preview clone could not be created.");
                copy.name = source.name;
                copy.hideFlags = HideFlags.HideAndDontSave;
                phase = 1;
            }

            private void MeasureFace()
            {
                var animator = copy.GetComponentsInChildren<Animator>(true)
                    .FirstOrDefault(candidate => candidate && candidate.isHuman && candidate.avatar && candidate.avatar.isHuman);
                var head = animator ? animator.GetBoneTransform(HumanBodyBones.Head) : null;
                if (!head) throw new InvalidOperationException("The expression preview avatar has no humanoid head.");
                var leftEye = animator.GetBoneTransform(HumanBodyBones.LeftEye);
                var rightEye = animator.GetBoneTransform(HumanBodyBones.RightEye);
                var neck = animator.GetBoneTransform(HumanBodyBones.Neck);
                float eyeSpan = leftEye && rightEye ? Vector3.Distance(leftEye.position, rightEye.position) : 0f;
                float scaleFaceHeight = Mathf.Abs(copy.transform.lossyScale.y) * 0.12f;
                float torsoFaceHeight = neck ? Vector3.Distance(head.position, neck.position) * 1.8f : scaleFaceHeight;
                float faceHeight = eyeSpan > 0.001f ? eyeSpan * 2.8f :
                    Mathf.Max(Mathf.Max(torsoFaceHeight, scaleFaceHeight), 0.04f);
                var up = head.up.sqrMagnitude > 0.001f ? head.up.normalized : copy.transform.up;
                Vector3 eyeCenter = leftEye && rightEye ? (leftEye.position + rightEye.position) * 0.5f :
                    leftEye ? leftEye.position : rightEye ? rightEye.position : Vector3.zero;
                var focus = eyeCenter.sqrMagnitude > 0.000001f
                    ? eyeCenter - up * faceHeight * 0.12f
                    : head.position + up * faceHeight * 0.38f;
                float defaultDistance = faceHeight * 0.5f / Mathf.Tan(15f * Mathf.Deg2Rad) * 1.3f;
                float minDistance = Mathf.Max(faceHeight * 0.2f, 0.01f);
                float maxDistance = Mathf.Max(defaultDistance * 6f, minDistance * 2f);

                result = new PreparedExpressionPreview
                {
                    Source = source,
                    Copy = copy,
                    Head = head,
                    LeftEye = leftEye,
                    RightEye = rightEye,
                    LeftEyeBaseline = leftEye ? leftEye.rotation : Quaternion.identity,
                    RightEyeBaseline = rightEye ? rightEye.rotation : Quaternion.identity,
                    GazeLimits = LookAtWriter.ReadBoneGazeLimits(source),
                    Focus = focus,
                    HomeFocus = focus,
                    Forward = copy.transform.forward.sqrMagnitude > 0.001f
                        ? copy.transform.forward.normalized : Vector3.forward,
                    Up = up,
                    DefaultDistance = defaultDistance,
                    MinDistance = minDistance,
                    MaxDistance = maxDistance
                };
                phase = 2;
            }

            private void CopyRendererMaterials(Renderer renderer)
            {
                if (!renderer) return;
                var materials = renderer.sharedMaterials;
                for (int i = 0; i < materials.Length; i++)
                {
                    var original = materials[i];
                    if (!original) continue;
                    if (!materialCopies.TryGetValue(original, out var materialCopy))
                    {
                        materialCopy = new Material(original) { hideFlags = HideFlags.HideAndDontSave };
                        materialCopies.Add(original, materialCopy);
                        ownedMaterials.Add(materialCopy);
                    }
                    materials[i] = materialCopy;
                }
                renderer.sharedMaterials = materials;
            }

            private void FinishClone()
            {
                copy.SetActive(false);
                if (holder)
                {
                    copy.transform.SetParent(null, true);
                    UnityEngine.Object.DestroyImmediate(holder);
                    holder = null;
                }

                preview = new PreviewRenderUtility();
                preview.AddSingleGO(copy);
                copy.SetActive(true);
                preview.cameraFieldOfView = 30f;
                preview.camera.nearClipPlane = 0.01f;
                preview.camera.farClipPlane = 100f;
                NextPreviewLighting.Apply(preview);
                result.Preview = preview;
                result.OwnedMaterials.AddRange(ownedMaterials);
                ownedMaterials.Clear();
                materialCopies.Clear();
                copy = null;
                preview = null;
                complete = true;
            }

            internal override PreparedExpressionPreview TakeResult()
            {
                var value = result;
                result = null;
                return value;
            }

            public override void Dispose()
            {
                if (result != null)
                {
                    result.Dispose();
                    result = null;
                }
                if (preview != null)
                {
                    try { preview.Cleanup(); }
                    catch (Exception error) { Debug.LogException(error); }
                    preview = null;
                }
                foreach (var material in ownedMaterials)
                    if (material) UnityEngine.Object.DestroyImmediate(material);
                ownedMaterials.Clear();
                materialCopies.Clear();
                if (copy) UnityEngine.Object.DestroyImmediate(copy);
                copy = null;
                if (holder) UnityEngine.Object.DestroyImmediate(holder);
                holder = null;
            }
        }

        private void ReleaseRendererResources()
        {
            ReleasePointer();
            pendingRepaint?.Pause();
            pendingRepaint = null;
            try { cleanup.Reset(); }
            catch (Exception error) { Debug.LogException(error); }
            preview = null;
            copy = null;
            renderedTexture = null;
            headBone = null;
            leftEyeBone = rightEyeBone = null;
            gazeApplied = false;
            shapeTargets.Clear();
            baselineWeights.Clear();
            activeShapeKeys.Clear();
            baselineColors.Clear();
            activeMaterials.Clear();
            lastWidth = -1;
            lastHeight = -1;
            hasBackground = false;
            dirty = true;
        }

        private void MarkDirty()
        {
            dirty = true;
            RequestRepaint();
        }

        private void RequestRepaint()
        {
            if (disposed || view == null || view.panel == null || pendingRepaint != null) return;
            pendingRepaint = view.schedule.Execute(() =>
            {
                pendingRepaint = null;
                if (!disposed) view.MarkDirtyRepaint();
            }).StartingIn(16);
        }

        private void Draw()
        {
            if (disposed || view == null) return;
            var rect = new Rect(0, 0, view.contentRect.width, view.contentRect.height);
            if (rect.width < 1f || rect.height < 1f) return;
            var currentEvent = Event.current;
            int controlId = GUIUtility.GetControlID(FocusType.Passive);

            if (!string.IsNullOrEmpty(messageKey) || !source || !copy || preview == null)
            {
                return;
            }

            HandlePointerInput(rect, controlId, currentEvent);
            if (currentEvent.type != EventType.Repaint) return;

            if (Mathf.Abs(rect.width - lastWidth) > 1f || Mathf.Abs(rect.height - lastHeight) > 1f)
            {
                lastWidth = rect.width;
                lastHeight = rect.height;
                dirty = true;
            }

            var background = view.resolvedStyle.backgroundColor;
            if (background.a < 0.01f) background = new Color(0.22f, 0.22f, 0.24f);
            if (!hasBackground || background != lastBackground)
            {
                lastBackground = background;
                hasBackground = true;
                dirty = true;
            }
            EditorGUI.DrawRect(rect, background);
            if (dirty) Render(rect, background);
            if (renderedTexture) GUI.DrawTexture(rect, renderedTexture, ScaleMode.StretchToFill, false);
        }

        private void HandlePointerInput(Rect rect, int controlId, Event currentEvent)
        {
            if (currentEvent.type == EventType.MouseDown && rect.Contains(currentEvent.mousePosition) &&
                (currentEvent.button == 0 || currentEvent.button == 1))
            {
                if (NextPreviewNavigation.IsResetClick(currentEvent.button, currentEvent.clickCount))
                {
                    ResetView();
                    currentEvent.Use();
                    return;
                }
                pointer.Press(currentEvent.mousePosition, currentEvent.button);
                pointerControlId = controlId;
                GUIUtility.hotControl = controlId;
                currentEvent.Use();
            }
            else if (currentEvent.type == EventType.ContextClick && rect.Contains(currentEvent.mousePosition))
            {
                currentEvent.Use();
            }
            else if (currentEvent.type == EventType.MouseDrag && GUIUtility.hotControl == controlId && pointer.IsPressed)
            {
                pointer.Drag(currentEvent.delta);
                if (pointer.Button == 1) ApplyOrbitDelta(currentEvent.delta);
                else ApplyPanDelta(currentEvent.delta, rect.height);
                MarkDirty();
                currentEvent.Use();
            }
            else if (currentEvent.type == EventType.MouseUp && GUIUtility.hotControl == controlId)
            {
                pointer.Release();
                pointerControlId = 0;
                GUIUtility.hotControl = 0;
                currentEvent.Use();
            }
            else if (currentEvent.type == EventType.ScrollWheel && rect.Contains(currentEvent.mousePosition))
            {
                // Zoom is handled by UI Toolkit WheelEvent on `view` so outer ScrollView cannot steal it.
                currentEvent.Use();
            }
            else if (currentEvent.type == EventType.MouseLeaveWindow && GUIUtility.hotControl == controlId)
            {
                ReleasePointer();
            }
        }

        private void ResetView()
        {
            ReleasePointer();
            yaw = 0;
            pitch = 0;
            distance = defaultDistance;
            focus = homeFocus;
            MarkDirty();
        }

        private void ReleasePointer()
        {
            pointer.Cancel();
            if (pointerControlId != 0 && GUIUtility.hotControl == pointerControlId)
                GUIUtility.hotControl = 0;
            pointerControlId = 0;
        }

        internal void ApplyOrbitDelta(Vector2 delta) =>
            NextPreviewNavigation.ApplyOrbit(ref yaw, ref pitch, delta, -65f, 65f);

        internal void ApplyPanDelta(Vector2 delta, float viewportHeight)
        {
            if (!copy) return;
            focus = NextPreviewNavigation.ApplyPan(focus, up, copy.transform.right, yaw, distance,
                viewportHeight, delta);
        }

        internal void ApplyZoomDelta(float wheelDeltaY)
        {
            distance = NextPreviewNavigation.ApplyZoom(distance, wheelDeltaY, minDistance, maxDistance);
            MarkDirty();
        }

        private void Render(Rect rect, Color background)
        {
            if (preview == null || !copy) return;
            try
            {
                ApplyCurrentBindings();
                preview.camera.clearFlags = CameraClearFlags.Color;
                preview.camera.backgroundColor = background;
                var yawRotation = Quaternion.AngleAxis(yaw, up);
                var right = yawRotation * copy.transform.right;
                var rotation = Quaternion.AngleAxis(pitch, right) * yawRotation;
                var direction = rotation * forward;
                preview.camera.transform.position = focus + direction.normalized * distance;
                preview.camera.transform.LookAt(focus, up);

                preview.BeginPreview(rect, GUIStyle.none);
                try { preview.Render(true); }
                finally { renderedTexture = preview.EndPreview(); }
                dirty = false;
            }
            catch (Exception error)
            {
                Debug.LogException(error);
                messageKey = "exp_preview_unavailable";
                ReleaseRendererResources();
                RefreshStatus();
            }
        }

        private void ApplyCurrentBindings()
        {
            if (gazeApplied || leftEyeBone || rightEyeBone)
            {
                ExpressionGazePose.Restore(leftEyeBone, rightEyeBone, leftEyeBaseline, rightEyeBaseline);
                gazeApplied = false;
            }

            foreach (var key in activeShapeKeys)
                if (shapeTargets.TryGetValue(key, out var target) && target.Renderer && baselineWeights.TryGetValue(key, out var original))
                    target.Renderer.SetBlendShapeWeight(target.Index, original);
            activeShapeKeys.Clear();

            foreach (var key in activeMaterials)
                if (key.Material && baselineColors.TryGetValue(key, out var original))
                    key.Material.SetColor(key.PropertyName, original);
            activeMaterials.Clear();

            SourceState sourceState = null;
            if (!showAfter && selectedPreset != null) sourceStates.TryGetValue(selectedPreset, out sourceState);
            var shapeWeights = showAfter ? afterShapes : sourceState?.Shapes;
            if (shapeWeights != null) foreach (var pair in shapeWeights)
            {
                var target = ResolveShape(pair.Key);
                if (target == null || !target.Renderer) continue;
                if (!baselineWeights.TryGetValue(pair.Key, out var original))
                {
                    original = target.Renderer.GetBlendShapeWeight(target.Index);
                    baselineWeights[pair.Key] = original;
                }
                target.Renderer.SetBlendShapeWeight(target.Index,
                    NextExpressionPreviewLogic.ScaleWeight(original, pair.Value, strength));
                activeShapeKeys.Add(pair.Key);
            }

            var materials = showAfter ? afterMaterials : sourceState?.Materials;
            if (materials == null || materials.Length == 0)
            {
                cachedMaterialTargets.Clear();
                materialTargetsDirty = false;
            }
            else
            {
                if (materialTargetsDirty)
                {
                    cachedMaterialTargets.Clear();
                    if (showAfter)
                    {
                        foreach (var pair in BuildExportMaterialTargets(materials, selectedPreset))
                            cachedMaterialTargets.Add(pair);
                    }
                    else
                    {
                        foreach (var binding in materials)
                        {
                            var material = ExpressionMaterialSupport.Resolve(copy, binding);
                            if (!material) continue;
                            var type = binding.colorType == "shadeColor" ? "shadeColor" : "color";
                            cachedMaterialTargets.Add(new KeyValuePair<MaterialTargetKey, Color>(
                                new MaterialTargetKey(material, type), binding.color));
                        }
                    }
                    materialTargetsDirty = false;
                }

                for (int i = 0; i < cachedMaterialTargets.Count; i++)
                    ApplyMaterialTarget(cachedMaterialTargets[i].Key, cachedMaterialTargets[i].Value);
            }

            if (showAfter && headBone && (leftEyeBone || rightEyeBone) &&
                ExpressionGazePose.IsGazePreset(selectedPreset))
            {
                ExpressionGazePose.Apply(headBone, leftEyeBone, rightEyeBone, selectedPreset, strength,
                    leftEyeBaseline, rightEyeBaseline, gazeLimits);
                gazeApplied = true;
            }
        }

        private IEnumerable<KeyValuePair<MaterialTargetKey, Color>> BuildExportMaterialTargets(
            IEnumerable<ExpressionMaterialBinding> bindings, string preset)
        {
            var targets = new Dictionary<MaterialTargetKey, Color>();
            if (bindings == null) return targets;

            foreach (var binding in bindings)
            {
                if (binding == null || !string.Equals(binding.preset, preset, StringComparison.Ordinal)) continue;
                var material = ExpressionMaterialSupport.Resolve(copy, binding);
                if (!material) continue;
                var type = binding.colorType == "shadeColor" ? "shadeColor" : "color";
                var key = new MaterialTargetKey(material, type);
                if (targets.ContainsKey(key)) continue;

                var color = binding.color.linear;
                var sourceMaterial = ExpressionMaterialSupport.Resolve(source, binding);
                var rule = options?.materialRules?.FirstOrDefault(candidate => candidate != null && candidate.material == sourceMaterial);
                var brightness = rule?.baseBrightness ?? 1f;
                color.r *= brightness;
                color.g *= brightness;
                color.b *= brightness;
                targets.Add(key, color);
            }

            if (options != null && options.forceMToon)
            {
                foreach (var pair in targets.ToArray())
                {
                    if (pair.Key.Type != "color") continue;
                    var shadeKey = new MaterialTargetKey(pair.Key.Material, "shadeColor");
                    if (!targets.ContainsKey(shadeKey))
                        targets.Add(shadeKey, new Color(pair.Value.r, pair.Value.g, pair.Value.b, 1f));
                }
            }

            return targets;
        }

        private void ApplyMaterialTarget(MaterialTargetKey key, Color target)
        {
            var material = key.Material;
            var property = key.PropertyName;
            if (!material || !material.HasProperty(property)) return;
            if (!baselineColors.TryGetValue(key, out var original))
            {
                original = material.GetColor(property);
                baselineColors.Add(key, original);
            }
            material.SetColor(property, NextExpressionPreviewLogic.ScaleColor(original, target, strength));
            activeMaterials.Add(key);
        }

        private ShapeTarget ResolveShape(NextExpressionPreviewBindingKey key)
        {
            if (shapeTargets.TryGetValue(key, out var cached)) return cached;
            var node = copy ? AvatarIds.Resolve(copy.transform, key.RendererId) : null;
            var renderer = node ? node.GetComponent<SkinnedMeshRenderer>() : null;
            int index = renderer && renderer.sharedMesh ? renderer.sharedMesh.GetBlendShapeIndex(key.BlendShape) : -1;
            if (!renderer || index < 0) return null;
            var target = new ShapeTarget { Renderer = renderer, Index = index };
            shapeTargets.Add(key, target);
            return target;
        }
    }
}
