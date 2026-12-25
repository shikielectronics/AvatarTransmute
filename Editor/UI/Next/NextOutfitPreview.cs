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
        internal static string BuildKey(VrmExportOptions options, IEnumerable<VrcParameterOverride> overrides,
            string avatarOutfitState = null, IEnumerable<string> excludedObjectIds = null)
        {
            var builder = new StringBuilder(128);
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
            builder.Append("|ma:")
                .Append(options != null && options.autoBakeModularAvatar ? '1' : '0')
                .Append(options != null && options.ndmfPcPlatform ? '1' : '0')
                .Append('|').Append((int)(options?.optimizationMethod ?? AvatarOptimizationMethod.Legacy));
            if (options?.maOutfitSelections != null)
            {
                foreach (var setting in options.maOutfitSelections.Where(item => item != null)
                    .OrderBy(item => item.label ?? item.name ?? item.path, StringComparer.Ordinal)
                    .ThenBy(item => item.globalObjectId, StringComparer.Ordinal))
                {
                    builder.Append(';').Append(setting.globalObjectId).Append('\x1f')
                        .Append(setting.label ?? setting.name).Append('\x1f')
                        .Append(setting.path).Append('=').Append(setting.worn ? '1' : '0');
                }
            }
            builder.Append('|');
            if (options?.maOutfitPrefabs != null)
            {
                foreach (var prefab in options.maOutfitPrefabs.Where(item => item != null)
                    .OrderBy(item => item.guid ?? item.assetPath, StringComparer.Ordinal))
                {
                    builder.Append(prefab.guid).Append('\x1f').Append(prefab.instanceName)
                        .Append('=').Append(prefab.worn ? '1' : '0').Append(';');
                }
            }
            builder.Append("|fs:");
            if (options?.maOutfitFinalStates != null)
            {
                foreach (var state in options.maOutfitFinalStates.Where(item => item != null)
                    .OrderBy(item => item.label ?? item.path ?? "", StringComparer.Ordinal)
                    .ThenBy(item => item.name ?? "", StringComparer.Ordinal))
                {
                    builder.Append(state.path).Append('\x1f').Append(state.label).Append('\x1f')
                        .Append(state.name).Append('=').Append(state.worn ? '1' : '0').Append(';');
                }
            }
            builder.Append('|').Append(avatarOutfitState ?? "");
            builder.Append("|ex:");
            if (excludedObjectIds != null)
            {
                foreach (var id in excludedObjectIds.Where(item => !string.IsNullOrEmpty(item))
                    .Distinct(StringComparer.Ordinal).OrderBy(item => item, StringComparer.Ordinal))
                    builder.Append(id).Append(';');
            }
            return builder.ToString();
        }

        internal static string AvatarOutfitStateKey(GameObject avatar)
        {
            if (!avatar) return "";
            var builder = new StringBuilder(64);
            foreach (var outfit in ModularAvatarOutfits.Discover(avatar))
            {
                builder.Append(outfit.path).Append('\x1f').Append(outfit.displayName)
                    .Append('=').Append(outfit.defaultWorn ? '1' : '0').Append(';');
            }
            return builder.ToString();
        }

        internal static bool TryGetVisibleMeshBounds(Renderer renderer, out Bounds bounds)
        {
            bounds = default;
            if (!renderer || !renderer.enabled) return false;
            if (!(renderer is SkinnedMeshRenderer) && !(renderer is MeshRenderer)) return false;
            Mesh mesh = renderer is SkinnedMeshRenderer skin ? skin.sharedMesh : null;
            if (!mesh)
            {
                var filter = renderer.GetComponent<MeshFilter>();
                if (filter) mesh = filter.sharedMesh;
            }
            if (!mesh) return false;
            if (renderer is SkinnedMeshRenderer)
            {
                // SkinnedMeshRenderer.bounds follows localBounds, which many prefabs leave at the
                // default 2 m cube. Use the bind-pose mesh bounds so the avatar fills the preview.
                var local = mesh.bounds;
                if (local.size.sqrMagnitude <= 1e-12f) return false;
                var transform = renderer.transform;
                Vector3 min = Vector3.one * float.PositiveInfinity;
                Vector3 max = Vector3.one * float.NegativeInfinity;
                for (int i = 0; i < 8; i++)
                {
                    var corner = local.center + Vector3.Scale(local.extents,
                        new Vector3((i & 1) == 0 ? -1f : 1f, (i & 2) == 0 ? -1f : 1f, (i & 4) == 0 ? -1f : 1f));
                    var world = transform.TransformPoint(corner);
                    min = Vector3.Min(min, world);
                    max = Vector3.Max(max, world);
                }
                bounds = new Bounds((min + max) * 0.5f, max - min);
            }
            else
            {
                bounds = NextPreviewFraming.RendererBounds(renderer);
                if (bounds.size.sqrMagnitude <= 1e-12f)
                {
                    var local = mesh.bounds;
                    var size = Vector3.Scale(local.size, renderer.transform.lossyScale);
                    bounds = new Bounds(renderer.transform.TransformPoint(local.center),
                        new Vector3(Mathf.Abs(size.x), Mathf.Abs(size.y), Mathf.Abs(size.z)));
                }
            }
            return IsFinite(bounds.center.x) && IsFinite(bounds.center.y) && IsFinite(bounds.center.z) &&
                   IsFinite(bounds.size.x) && IsFinite(bounds.size.y) && IsFinite(bounds.size.z) &&
                   bounds.size.sqrMagnitude > 1e-12f;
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
            internal ModularAvatarBake.GeneratedAssets GeneratedAssets;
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
                // The NDMF temporary folder must outlive the preview copy that references its meshes.
                try { GeneratedAssets?.Delete(); }
                catch (Exception error) { Debug.LogException(error); }
                GeneratedAssets = null;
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
        private readonly List<string> pendingExcludedIds = new List<string>();
        private VrmExportOptions pendingOptions = new VrmExportOptions();
        private string appliedKey;
        private string pendingKey;
        private PreparedOutfitPreview adopted;
        private bool building;
        private bool disposed;
        private bool dirty = true;
        private bool hasView;
        private string messageKey;
        private bool finalizeNote;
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
            bool immediate = false, IReadOnlyList<string> excludedObjectIds = null)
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
                finalizeNote = false;
                ReleaseRendererResources();
                immediate = true;
            }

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
            pendingOptions = SnapshotOptions(options, pendingOverrides);
            pendingExcludedIds.Clear();
            if (excludedObjectIds != null)
                foreach (var id in excludedObjectIds)
                    if (!string.IsNullOrEmpty(id) && !pendingExcludedIds.Contains(id))
                        pendingExcludedIds.Add(id);

            string key = NextOutfitPreviewLogic.BuildKey(pendingOptions, pendingOverrides,
                NextOutfitPreviewLogic.AvatarOutfitStateKey(avatar), pendingExcludedIds);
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

        private static VrmExportOptions SnapshotOptions(VrmExportOptions options,
            List<VrcParameterOverride> overrides)
        {
            var snapshot = new VrmExportOptions
            {
                applyVrcInitialState = options != null && options.applyVrcInitialState,
                autoBakeModularAvatar = options == null || options.autoBakeModularAvatar,
                ndmfPcPlatform = options == null || options.ndmfPcPlatform,
                optimizationMethod = options?.optimizationMethod ?? AvatarOptimizationMethod.Legacy,
                parameterOverrides = new List<VrcParameterOverride>(overrides)
            };
            if (options?.maOutfitSelections != null)
            {
                foreach (var item in options.maOutfitSelections)
                {
                    if (item == null) continue;
                    snapshot.maOutfitSelections.Add(new ModularAvatarOutfitSetting
                    {
                        globalObjectId = item.globalObjectId,
                        path = item.path,
                        label = item.label,
                        name = item.name,
                        worn = item.worn
                    });
                }
            }
            if (options?.maOutfitPrefabs != null)
            {
                foreach (var item in options.maOutfitPrefabs)
                {
                    if (item == null) continue;
                    snapshot.maOutfitPrefabs.Add(new ModularAvatarOutfitPrefabSetting
                    {
                        guid = item.guid,
                        assetPath = item.assetPath,
                        instanceName = item.instanceName,
                        worn = item.worn
                    });
                }
            }
            if (options?.maOutfitFinalStates != null)
            {
                foreach (var item in options.maOutfitFinalStates)
                {
                    if (item == null) continue;
                    snapshot.maOutfitFinalStates.Add(new ModularAvatarOutfitFinalState
                    {
                        path = item.path,
                        label = item.label,
                        name = item.name,
                        worn = item.worn
                    });
                }
            }
            return snapshot;
        }

        // The outfit preview always shows the look after "Apply MA outfits", regardless of export options.
        private static bool RequiresNdmfBake(GameObject source, VrmExportOptions options) =>
            source && (ModularAvatarBake.HasComponents(source) || ModularAvatarOutfits.HasAnySetting(options)) &&
            AvatarOptimizationMethodAdapter.IsNdmfAvailable();

        private static bool ShowsFinalizeNote(GameObject source, VrmExportOptions options) =>
            source && NextMaFinalizeUi.NeedsFinalize(source, options) &&
            !NextMaFinalizeUi.WillAutoApply(source, options);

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
                finalizeNote = false;
                hasView = false;
                building = false;
                RefreshStatus();
                MarkDirty();
                return;
            }

            string requestedKey = pendingKey;
            if (requestedKey == null) requestedKey = appliedKey;
            var requestedSource = source;
            var requestedOptions = pendingOptions;
            var requestedExcluded = new List<string>(pendingExcludedIds);
            bool heavyBake = RequiresNdmfBake(requestedSource, requestedOptions);
            building = true;
            if (!hasView || heavyBake)
            {
                messageKey = heavyBake ? "outfits_preview_baking" : "optimization_preview_loading";
                status.tooltip = "";
                RefreshStatus();
                MarkDirty();
            }
            prepareRunner.Request(
                () =>
                {
                    PreviewBuildCount++;
                    return new BuildOutfitPreviewJob(requestedSource, requestedOptions, requestedExcluded);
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
                    AdoptPrepared(prepared, requestedKey, requestedOptions);
                },
                error =>
                {
                    if (disposed) return;
                    building = false;
                    pendingKey = null;
                    finalizeNote = false;
                    messageKey = "outfits_preview_unavailable";
                    status.tooltip = error?.GetBaseException().Message ?? "";
                    RefreshStatus();
                    MarkDirty();
                },
                delaySeconds);
        }

        private void AdoptPrepared(PreparedOutfitPreview prepared, string key, VrmExportOptions options)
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
            finalizeNote = ShowsFinalizeNote(source, options);
            status.tooltip = "";
            hasView = true;
            RefreshStatus();
            MarkDirty();
        }

        private sealed class BuildOutfitPreviewJob : NextIncrementalPreviewJob<PreparedOutfitPreview>
        {
            private readonly GameObject source;
            private readonly VrmExportOptions options;
            private readonly List<string> excludedObjectIds;
            private GameObject holder;
            private GameObject copy;
            private ModularAvatarBake.GeneratedAssets generatedAssets;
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

            internal BuildOutfitPreviewJob(GameObject source, VrmExportOptions options,
                List<string> excludedObjectIds)
            {
                this.source = source;
                this.options = options ?? new VrmExportOptions();
                this.excludedObjectIds = excludedObjectIds ?? new List<string>();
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
                            if (!NextOutfitPreviewLogic.TryGetVisibleMeshBounds(renderer, out var rendererBounds)) continue;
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
                var report = new AvatarReport();
                ModularAvatarOutfits.Application application = null;
                var baseRoot = source;
                if (RequiresNdmfBake(source, options))
                {
                    application = ModularAvatarOutfits.HasAnySetting(options)
                        ? new ModularAvatarOutfits.Application() : null;
                    baseRoot = ModularAvatarBake.Run(source, false, options.ndmfPcPlatform, null,
                        out generatedAssets, null, options, application);
                    if (!baseRoot)
                        throw new InvalidOperationException("NDMF bake did not return a preview copy.");
                    copy = baseRoot;
                }
                if (options.applyVrcInitialState)
                {
                    var prepared = VrcInitialState.PrepareWithOptions(baseRoot, true, report, options,
                        false, application != null ? application.applied : new List<ModularAvatarOutfits.AppliedState>());
                    if (prepared && !ReferenceEquals(prepared, baseRoot))
                    {
                        copy = prepared;
                        if (baseRoot != source) UnityEngine.Object.DestroyImmediate(baseRoot);
                    }
                }
                if (!copy) copy = UnityEngine.Object.Instantiate(source, holder.transform, false);
                if (!copy) throw new InvalidOperationException("The outfit preview clone could not be created.");
                copy.name = source.name;
                copy.hideFlags = HideFlags.HideAndDontSave;
                copy.transform.SetParent(holder.transform, true);
                copy.SetActive(false);
                foreach (var id in excludedObjectIds)
                {
                    var hidden = AvatarIds.Resolve(copy.transform, id);
                    if (hidden && hidden != copy.transform) hidden.gameObject.SetActive(false);
                }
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
                    GeneratedAssets = generatedAssets,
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
                generatedAssets = null; // ownership moved to PreparedOutfitPreview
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
                try { generatedAssets?.Delete(); }
                catch (Exception error) { Debug.LogException(error); }
                generatedAssets = null;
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
            string text = showMessage ? Localizer.Get("ui.next." + messageKey)
                : finalizeNote ? Localizer.Get("ui.next.outfits_preview_after_finalize") : string.Empty;
            bool showStatus = !string.IsNullOrEmpty(text);
            status.text = text;
            status.style.display = showStatus ? DisplayStyle.Flex : DisplayStyle.None;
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
