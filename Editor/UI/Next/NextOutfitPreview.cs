using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace AvatarTransmute
{
    internal static class NextOutfitPreviewLogic
    {
        internal static string BuildKey(VrmExportOptions options, IEnumerable<VrcParameterOverride> overrides)
        {
            var builder = new StringBuilder(96);
            builder.Append(options != null && options.applyVrcInitialState ? '1' : '0');
            if (overrides != null)
            {
                foreach (var item in overrides
                    .Where(candidate => candidate != null && !string.IsNullOrWhiteSpace(candidate.parameterName) &&
                        IsFinite(candidate.value))
                    .OrderBy(candidate => candidate.parameterName, StringComparer.Ordinal))
                {
                    builder.Append('|').Append(item.parameterName).Append('=')
                        .Append(item.value.ToString("R", CultureInfo.InvariantCulture))
                        .Append(item.enabled ? '1' : '0');
                }
            }
            return builder.ToString();
        }

        private static bool IsFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
    }

    internal sealed class NextOutfitPreview : IDisposable
    {
        private const double RebuildDelaySeconds = 0.12;

        private enum DragMode
        {
            None,
            Pan,
            Orbit
        }

        private sealed class PreparedOutfitPreview : IDisposable
        {
            internal GameObject Copy;
            internal PreviewRenderUtility Preview;
            internal Vector3 Focus, Forward, Up;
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
                if (Copy) UnityEngine.Object.DestroyImmediate(Copy);
                Copy = null;
            }
        }

        private readonly IMGUIContainer view;
        private readonly Label status;
        private readonly NextIncrementalPreviewRunner<PreparedOutfitPreview> prepareRunner =
            new NextIncrementalPreviewRunner<PreparedOutfitPreview>(RebuildDelaySeconds, 0.0035);
        private GameObject source;
        private GameObject copy;
        private PreviewRenderUtility preview;
        private Texture renderedTexture;
        private IVisualElementScheduledItem pendingRepaint;
        private readonly List<VrcParameterOverride> pendingOverrides = new List<VrcParameterOverride>();
        private bool pendingApplyInitialState = true;
        private string appliedKey;
        private string pendingKey;
        private PreparedOutfitPreview adopted;
        private bool building;
        private bool disposed;
        private bool dirty = true;
        private bool hasView;
        private string messageKey;
        private DragMode dragMode;
        private float yaw;
        private float pitch;
        private float distance = 1f;
        private float defaultDistance = 1f;
        private float minDistance = 0.01f;
        private float maxDistance = 100f;
        private Vector3 focus;
        private Vector3 forward = Vector3.forward;
        private Vector3 up = Vector3.up;
        private Vector3 pan;
        private float lastWidth = -1f;
        private float lastHeight = -1f;
        private Color lastBackground;
        private bool hasBackground;

        internal int PreviewBuildCount { get; private set; }
        internal bool IsPending => building ||
            pendingKey != null && !string.Equals(pendingKey, appliedKey, StringComparison.Ordinal);
        internal GameObject Clone => copy;

        internal NextOutfitPreview(IMGUIContainer view, Label status)
        {
            this.view = view;
            this.status = status;
            view.onGUIHandler = Draw;
            view.RegisterCallback<DetachFromPanelEvent>(OnDetached);
            view.RegisterCallback<AttachToPanelEvent>(OnAttached);
            view.RegisterCallback<WheelEvent>(evt =>
            {
                if (!copy) return;
                distance = NextPreviewNavigation.ApplyZoom(distance, evt.delta.y, minDistance, maxDistance);
                MarkDirty();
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

        internal void Sync(GameObject avatar, VrmExportOptions options, IReadOnlyList<VrcParameterOverride> overrides,
            bool immediate = false)
        {
            if (disposed) return;
            bool avatarChanged = !ReferenceEquals(source, avatar);
            if (avatarChanged)
            {
                prepareRunner.Cancel();
                source = avatar;
                hasView = false;
                appliedKey = null;
                pendingKey = null;
                building = false;
                ReleaseRendererResources();
                immediate = true;
            }

            pendingApplyInitialState = options != null && options.applyVrcInitialState;
            pendingOverrides.Clear();
            if (overrides != null)
            {
                foreach (var item in overrides)
                {
                    if (item == null) continue;
                    pendingOverrides.Add(new VrcParameterOverride
                    {
                        parameterName = item.parameterName,
                        value = item.value,
                        enabled = item.enabled
                    });
                }
            }

            string key = NextOutfitPreviewLogic.BuildKey(options, pendingOverrides);
            if (!avatarChanged && copy && string.Equals(key, appliedKey, StringComparison.Ordinal))
            {
                pendingKey = null;
                CancelScheduledRebuild();
                RefreshStatus();
                return;
            }

            pendingKey = key;
            if (immediate)
            {
                Rebuild();
                return;
            }
            ScheduleRebuild();
        }

        internal void FlushPending() => FlushPendingWork();

        internal bool FlushPendingWork(double timeoutSeconds = 30d)
        {
            if (disposed) return false;
            if (!prepareRunner.IsRunning && IsPending) RequestRebuild(0d);
            if (!prepareRunner.IsRunning) return copy != null && preview != null;
            prepareRunner.DriveToCompletion(timeoutSeconds);
            return copy != null && preview != null;
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            CancelScheduledRebuild();
            pendingRepaint?.Pause();
            pendingRepaint = null;
            ReleaseRendererResources();
            prepareRunner.Dispose();
            view.UnregisterCallback<DetachFromPanelEvent>(OnDetached);
            view.UnregisterCallback<AttachToPanelEvent>(OnAttached);
            AssemblyReloadEvents.beforeAssemblyReload -= Dispose;
            EditorApplication.quitting -= Dispose;
        }

        private void OnDetached(DetachFromPanelEvent evt) => Dispose();
        private void OnAttached(AttachToPanelEvent evt) => MarkDirty();

        private void ScheduleRebuild() => RequestRebuild(RebuildDelaySeconds);

        private void CancelScheduledRebuild()
        {
            prepareRunner.Cancel();
            building = false;
        }

        private void Rebuild() => RequestRebuild(0d);

        private void RequestRebuild(double delaySeconds)
        {
            if (disposed) return;
            prepareRunner.Cancel();
            if (!source)
            {
                ReleaseRendererResources();
                appliedKey = pendingKey;
                pendingKey = null;
                messageKey = "outfits_preview_choose_avatar";
                hasView = false;
                building = false;
                RefreshStatus();
                MarkDirty();
                return;
            }

            string requestedKey = pendingKey;
            if (requestedKey == null) requestedKey = appliedKey;
            var requestedSource = source;
            bool applyInitialState = pendingApplyInitialState;
            var overrides = new List<VrcParameterOverride>(pendingOverrides);
            building = true;
            if (!hasView)
            {
                messageKey = "optimization_preview_loading";
                RefreshStatus();
                MarkDirty();
            }
            prepareRunner.Request(
                () =>
                {
                    PreviewBuildCount++;
                    return new BuildOutfitPreviewJob(requestedSource, applyInitialState, overrides);
                },
                prepared =>
                {
                    if (disposed || prepared == null || !ReferenceEquals(source, requestedSource) ||
                        !string.Equals(pendingKey, requestedKey, StringComparison.Ordinal))
                    {
                        prepared?.Dispose();
                        if (string.Equals(pendingKey, requestedKey, StringComparison.Ordinal)) building = false;
                        return;
                    }
                    AdoptPrepared(prepared, requestedKey);
                },
                _ =>
                {
                    if (disposed) return;
                    building = false;
                    pendingKey = null;
                    messageKey = "outfits_preview_unavailable";
                    RefreshStatus();
                    MarkDirty();
                },
                delaySeconds);
        }

        private void AdoptPrepared(PreparedOutfitPreview prepared, string key)
        {
            float previousYaw = yaw;
            float previousPitch = pitch;
            float previousDistance = distance;
            Vector3 previousPan = pan;
            bool keepView = hasView;
            ReleaseRendererResources();
            adopted = prepared;
            copy = prepared.Copy;
            preview = prepared.Preview;
            focus = prepared.Focus;
            forward = prepared.Forward;
            up = prepared.Up;
            defaultDistance = prepared.DefaultDistance;
            minDistance = prepared.MinDistance;
            maxDistance = prepared.MaxDistance;
            if (keepView)
            {
                yaw = previousYaw;
                pitch = previousPitch;
                pan = previousPan;
                distance = Mathf.Clamp(previousDistance, minDistance, maxDistance);
            }
            else
            {
                yaw = 0f;
                pitch = 0f;
                pan = Vector3.zero;
                distance = defaultDistance;
            }
            appliedKey = key;
            pendingKey = null;
            building = false;
            messageKey = null;
            hasView = true;
            RefreshStatus();
            MarkDirty();
        }

        private sealed class BuildOutfitPreviewJob : NextIncrementalPreviewJob<PreparedOutfitPreview>
        {
            private readonly GameObject source;
            private readonly bool applyInitialState;
            private readonly List<VrcParameterOverride> overrides;
            private GameObject holder;
            private GameObject copy;
            private PreviewRenderUtility preview;
            private PreparedOutfitPreview result;
            private Behaviour[] behaviours;
            private Renderer[] renderers;
            private int behaviourIndex;
            private int rendererIndex;
            private int phase;
            private bool foundBounds;
            private Bounds bounds;
            private bool complete;

            internal BuildOutfitPreviewJob(GameObject source, bool applyInitialState,
                List<VrcParameterOverride> overrides)
            {
                this.source = source;
                this.applyInitialState = applyInitialState;
                this.overrides = overrides ?? new List<VrcParameterOverride>();
            }

            internal override bool IsComplete => complete;

            internal override float Progress
            {
                get
                {
                    if (complete) return 1f;
                    if (phase == 2 && behaviours != null && behaviours.Length > 0)
                        return 0.2f + 0.25f * Mathf.Clamp01(behaviourIndex / (float)behaviours.Length);
                    if (phase == 4 && renderers != null && renderers.Length > 0)
                        return 0.45f + 0.5f * Mathf.Clamp01(rendererIndex / (float)renderers.Length);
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
                        behaviours = copy ? copy.GetComponentsInChildren<Behaviour>(true) : null;
                        behaviourIndex = 0;
                        phase = 2;
                        break;
                    case 2:
                        while (behaviours != null && behaviourIndex < behaviours.Length && budget.HasTime)
                        {
                            var behaviour = behaviours[behaviourIndex++];
                            if (behaviour) UnityEngine.Object.DestroyImmediate(behaviour);
                        }
                        if (behaviours == null || behaviourIndex >= behaviours.Length)
                        {
                            renderers = copy ? copy.GetComponentsInChildren<Renderer>(true) : null;
                            rendererIndex = 0;
                            phase = 3;
                        }
                        break;
                    case 3:
                        while (renderers != null && rendererIndex < renderers.Length && budget.HasTime)
                        {
                            var renderer = renderers[rendererIndex++];
                            if (!renderer || !renderer.enabled || !IsActiveUnderCopy(renderer.transform)) continue;
                            var rendererBounds = NextPreviewFraming.RendererBounds(renderer);
                            if (rendererBounds.size.sqrMagnitude <= 1e-12f) continue;
                            if (!foundBounds)
                            {
                                bounds = rendererBounds;
                                foundBounds = true;
                            }
                            else bounds.Encapsulate(rendererBounds);
                        }
                        if (renderers == null || rendererIndex >= renderers.Length)
                        {
                            if (!foundBounds)
                                throw new InvalidOperationException("The outfit preview has no visible renderer bounds.");
                            phase = 4;
                        }
                        break;
                    default:
                        FinishClone();
                        break;
                }
            }

            private bool IsActiveUnderCopy(Transform node)
            {
                var root = copy.transform;
                for (var current = node; current != null; current = current.parent)
                {
                    if (current == root) return true;
                    if (!current.gameObject.activeSelf) return false;
                }
                return false;
            }

            private void BeginClone()
            {
                holder = new GameObject("Avatar Transmute Outfit Preview")
                    { hideFlags = HideFlags.HideAndDontSave };
                holder.SetActive(false);
                if (applyInitialState)
                {
                    var report = new AvatarReport();
                    var prepared = VrcInitialState.Prepare(source, true, report, overrides);
                    if (prepared && !ReferenceEquals(prepared, source)) copy = prepared;
                }
                if (!copy) copy = UnityEngine.Object.Instantiate(source, holder.transform, false);
                if (!copy) throw new InvalidOperationException("The outfit preview clone could not be created.");
                copy.name = source.name;
                copy.hideFlags = HideFlags.HideAndDontSave;
                copy.transform.SetParent(holder.transform, true);
                copy.SetActive(false);
                phase = 1;
            }

            private void FinishClone()
            {
                copy.transform.SetParent(null, true);
                if (holder)
                {
                    UnityEngine.Object.DestroyImmediate(holder);
                    holder = null;
                }

                float radius = Mathf.Max(bounds.extents.magnitude, 0.01f);
                preview = new PreviewRenderUtility();
                preview.AddSingleGO(copy);
                copy.SetActive(true);
                preview.cameraFieldOfView = NextPreviewFraming.FieldOfView;
                preview.camera.nearClipPlane = Mathf.Max(radius * 0.01f, 0.01f);
                preview.camera.farClipPlane = Mathf.Max(radius * 40f, 10f);
                NextPreviewLighting.Apply(preview);

                float defaultDistance = NextPreviewFraming.Distance(bounds, preview.cameraFieldOfView);
                result = new PreparedOutfitPreview
                {
                    Copy = copy,
                    Preview = preview,
                    Focus = bounds.center,
                    Forward = copy.transform.forward.sqrMagnitude > 1e-8f
                        ? copy.transform.forward.normalized : Vector3.forward,
                    Up = copy.transform.up.sqrMagnitude > 1e-8f
                        ? copy.transform.up.normalized : Vector3.up,
                    DefaultDistance = defaultDistance,
                    MinDistance = Mathf.Max(radius * 0.25f, 0.01f),
                    MaxDistance = Mathf.Max(defaultDistance * 6f, Mathf.Max(radius * 0.25f, 0.01f) * 2f)
                };
                copy = null;
                preview = null;
                complete = true;
            }

            internal override PreparedOutfitPreview TakeResult()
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
                if (copy) UnityEngine.Object.DestroyImmediate(copy);
                copy = null;
                if (holder) UnityEngine.Object.DestroyImmediate(holder);
                holder = null;
            }
        }

        private void ReleaseRendererResources()
        {
            var prepared = adopted;
            adopted = null;
            if (prepared != null) prepared.Dispose();
            else
            {
                if (preview != null)
                {
                    try { preview.Cleanup(); }
                    catch (Exception error) { Debug.LogException(error); }
                }
                if (copy) UnityEngine.Object.DestroyImmediate(copy);
            }
            preview = null;
            copy = null;
            renderedTexture = null;
            lastWidth = -1f;
            lastHeight = -1f;
            hasBackground = false;
            dirty = true;
        }

        private void RefreshStatus()
        {
            bool showMessage = !string.IsNullOrEmpty(messageKey);
            status.text = showMessage ? Localizer.Get("ui.next." + messageKey) : string.Empty;
            status.style.display = showMessage ? DisplayStyle.Flex : DisplayStyle.None;
            view.style.opacity = showMessage ? 0f : 1f;
            view.pickingMode = showMessage ? PickingMode.Ignore : PickingMode.Position;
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
            var rect = new Rect(0f, 0f, view.contentRect.width, view.contentRect.height);
            if (rect.width < 1f || rect.height < 1f) return;
            var currentEvent = Event.current;
            int controlId = GUIUtility.GetControlID(FocusType.Passive);

            if (!string.IsNullOrEmpty(messageKey) || !source || !copy || preview == null) return;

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
                    yaw = 0f;
                    pitch = 0f;
                    pan = Vector3.zero;
                    distance = defaultDistance;
                    dragMode = DragMode.None;
                    MarkDirty();
                }
                else
                {
                    GUIUtility.hotControl = controlId;
                    dragMode = currentEvent.button == 0 ? DragMode.Pan : DragMode.Orbit;
                }
                currentEvent.Use();
            }
            else if (currentEvent.type == EventType.ContextClick && rect.Contains(currentEvent.mousePosition))
            {
                currentEvent.Use();
            }
            else if (currentEvent.type == EventType.MouseDrag && GUIUtility.hotControl == controlId)
            {
                if (dragMode == DragMode.Orbit)
                {
                    NextPreviewNavigation.ApplyOrbit(ref yaw, ref pitch, currentEvent.delta);
                }
                else if (dragMode == DragMode.Pan)
                {
                    pan = NextPreviewNavigation.ApplyPan(focus + pan, up, copy.transform.right, yaw,
                        distance, rect.height, currentEvent.delta) - focus;
                }
                MarkDirty();
                currentEvent.Use();
            }
            else if (currentEvent.type == EventType.MouseUp && GUIUtility.hotControl == controlId)
            {
                GUIUtility.hotControl = 0;
                dragMode = DragMode.None;
                currentEvent.Use();
            }
            else if (currentEvent.type == EventType.ScrollWheel && rect.Contains(currentEvent.mousePosition))
            {
                currentEvent.Use();
            }
        }

        private void Render(Rect rect, Color background)
        {
            if (preview == null || !copy) return;
            try
            {
                preview.camera.clearFlags = CameraClearFlags.Color;
                preview.camera.backgroundColor = background;
                var yawRotation = Quaternion.AngleAxis(yaw, up);
                var right = yawRotation * copy.transform.right;
                var rotation = Quaternion.AngleAxis(pitch, right) * yawRotation;
                var direction = rotation * forward;
                var target = focus + pan;
                preview.camera.transform.position = target + direction.normalized * distance;
                preview.camera.transform.LookAt(target, up);

                preview.BeginPreview(rect, GUIStyle.none);
                try { preview.Render(true); }
                finally { renderedTexture = preview.EndPreview(); }
                dirty = false;
            }
            catch (Exception error)
            {
                Debug.LogException(error);
                messageKey = "outfits_preview_unavailable";
                ReleaseRendererResources();
                RefreshStatus();
            }
        }
    }
}
