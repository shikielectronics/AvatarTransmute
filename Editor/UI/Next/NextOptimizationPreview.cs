using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UIElements;
using SHIKI.UI;
using SHIKI.AvatarOptimization;
using SHIKI.AvatarOptimization.UI;

namespace AvatarTransmute
{
    internal enum NextOptimizationPreviewMode
    {
        Original,
        CoveredFaces,
        Bones
    }

    internal enum NextOptimizationPreviewBoneColor
    {
        Kept,
        Merge,
        Protected
    }

    internal struct NextOptimizationPreviewBoneNode
    {
        internal int ParentIndex;
        internal int MergeTargetIndex;
        internal NextOptimizationPreviewBoneColor Color;
    }

    internal struct NextOptimizationPreviewBoneSegment
    {
        internal int FromIndex;
        internal int ToIndex;
        internal NextOptimizationPreviewBoneColor Color;
        internal bool IsMergeArrow;
    }

    internal static class NextOptimizationPreviewLogic
    {
        internal static int[] BuildHighlightTriangles(int[] flattenedTriangles, IEnumerable<int> faceIndices)
        {
            if (flattenedTriangles == null || faceIndices == null) return Array.Empty<int>();
            var selected = faceIndices as HashSet<int> ?? new HashSet<int>(faceIndices);
            if (selected.Count == 0) return Array.Empty<int>();
            var triangles = new List<int>(Math.Min(flattenedTriangles.Length, selected.Count * 3));
            for (int face = 0, offset = 0; offset + 2 < flattenedTriangles.Length; face++, offset += 3)
            {
                if (!selected.Contains(face)) continue;
                triangles.Add(flattenedTriangles[offset]);
                triangles.Add(flattenedTriangles[offset + 1]);
                triangles.Add(flattenedTriangles[offset + 2]);
            }
            return triangles.ToArray();
        }

        internal static NextOptimizationPreviewBoneSegment[] BuildBoneSegments(
            IReadOnlyList<NextOptimizationPreviewBoneNode> nodes)
        {
            if (nodes == null || nodes.Count == 0) return Array.Empty<NextOptimizationPreviewBoneSegment>();
            var segments = new List<NextOptimizationPreviewBoneSegment>(nodes.Count * 2);
            for (int i = 0; i < nodes.Count; i++)
            {
                var node = nodes[i];
                if (node.ParentIndex >= 0 && node.ParentIndex < nodes.Count)
                    segments.Add(new NextOptimizationPreviewBoneSegment
                    {
                        FromIndex = node.ParentIndex,
                        ToIndex = i,
                        Color = node.Color,
                        IsMergeArrow = false
                    });
                if (node.MergeTargetIndex >= 0 && node.MergeTargetIndex < nodes.Count)
                    segments.Add(new NextOptimizationPreviewBoneSegment
                    {
                        FromIndex = i,
                        ToIndex = node.MergeTargetIndex,
                        Color = NextOptimizationPreviewBoneColor.Merge,
                        IsMergeArrow = true
                    });
            }
            return segments.ToArray();
        }
    }

    internal sealed class NextOptimizationPreviewPage
    {
        internal VisualElement Settings;
        internal NextOptimizationPreview Preview;
    }

    internal sealed class NextOptimizationPreview : IDisposable
    {
        private static readonly HashSet<NextOptimizationPreview> ActivePreviews =
            new HashSet<NextOptimizationPreview>();

        private readonly VisualElement pane;
        private readonly AvatarTransmuteSession session;
        private readonly NextOptimizationPreviewMode mode;
        private readonly IMGUIContainer view;
        private readonly Label status;
        private readonly Label boneDetails;
        private readonly ShikiSwitch garmentToggle;
        private readonly ShikiSwitch protectedToggle;
        private readonly ShikiSwitch wireframeToggle;
        private readonly ShikiSegmented cameraViews;
        private readonly Dictionary<string, Renderer> renderersById =
            new Dictionary<string, Renderer>(StringComparer.Ordinal);
        private readonly Dictionary<string, Mesh> reducedMeshes =
            new Dictionary<string, Mesh>(StringComparer.Ordinal);
        private const double CoverAnalysisDebounceSeconds = 0.28;
        private const double BonePlanDebounceSeconds = 0.18;

        private readonly List<Mesh> ownedMeshes = new List<Mesh>();
        private readonly List<Material> ownedMaterials = new List<Material>();
        private readonly List<GameObject> overlayObjects = new List<GameObject>();
        private readonly List<GameObject> protectedOverlayObjects = new List<GameObject>();
        private readonly Vector3[] lineScratch = new Vector3[2];
        private Material sharedRemovedOverlayMaterial;
        private Material sharedProtectedOverlayMaterial;
        private string appliedFacePlanKey;
        private int coverRequestGeneration;
        private double coverAnalysisDeadline;
        private bool coverDebounceHooked;
        private int boneRequestGeneration;
        private double bonePlanDeadline;
        private bool boneDebounceHooked;
        private SHIKI.AvatarOptimization.OccludedFaceRemover.OccludedFacePreviewStage coverStage;
        private string coverStageKey;
        private bool coverStageHooked;
        private SHIKI.AvatarOptimization.BoneMergeOptimizer.PreviewStage boneStage;
        private string boneStageKey;
        private bool boneStageHooked;

        internal int BonePlanBuildCount { get; private set; }
        internal int CoverAnalysisRunCount { get; private set; }
        internal int OverlayBuildCount { get; private set; }
        internal AvatarPreviewBoneView BoneView => boneView;
        internal bool ShowAlwaysKeptBones => showAlwaysKeptBones;
        internal int BoneNodeCount => boneNodes.Length;
        private Renderer[] copyRenderers = Array.Empty<Renderer>();
        private bool[] originalRendererEnabled = Array.Empty<bool>();
        private bool[] coveringRenderer = Array.Empty<bool>();
        private Transform[] boneTransforms = Array.Empty<Transform>();
        private BoneMergePreviewEntry[] boneEntries = Array.Empty<BoneMergePreviewEntry>();
        private AvatarPreviewBoneNode[] boneNodes = Array.Empty<AvatarPreviewBoneNode>();
        private Dictionary<Transform, List<Transform>> foldedByTarget =
            new Dictionary<Transform, List<Transform>>();
        private BoneMergePreview bonePlan;
        private NextOptimizationPreviewBoneSegment[] boneSegments =
            Array.Empty<NextOptimizationPreviewBoneSegment>();
        private AvatarPreviewBoneView boneView = AvatarPreviewBoneView.Before;
        private bool showAlwaysKeptBones;
        private ShikiSwitch alwaysKeptBonesToggle;
        private ShikiSegmented boneViewSwitch;
        private Vector2[] projectedBones = Array.Empty<Vector2>();
        private bool[] projectedBoneVisible = Array.Empty<bool>();
        private PreviewRenderUtility preview;
        private GameObject sourceAvatar;
        private GameObject copy;
        private Texture renderedTexture;
        private Bounds bounds;
        private Vector3 focus;
        private Vector3 up = Vector3.up;
        private Vector3 forward = Vector3.forward;
        private float yaw;
        private float pitch;
        private float distance;
        private float defaultDistance = 2f;
        private float minDistance = 0.1f;
        private float maxDistance = 20f;
        private float avatarHeight = 1.7f;
        private float lastWidth = -1f;
        private float lastHeight = -1f;
        private bool dirty = true;
        private bool disposed;
        private bool showCoveringGarments = true;
        private bool showProtectedFaces = true;
        private bool wireframe;
        private string bonePlanSettingsKey;
        private int hoveredBone = -1;
        private int pinnedBone = -1;
        private string pendingCoverKey;
        private readonly NextPreviewPointerTracker pointer = new NextPreviewPointerTracker();
        private int pointerControlId;

        internal NextOptimizationPreview(VisualElement pane, AvatarTransmuteSession session,
            NextOptimizationPreviewMode mode, IMGUIContainer view, Label status, Label boneDetails,
            ShikiSwitch garmentToggle, ShikiSwitch protectedToggle, ShikiSwitch wireframeToggle,
            ShikiSegmented cameraViews, ShikiSegmented boneViewSwitch = null,
            ShikiSwitch alwaysKeptBonesToggle = null)
        {
            this.pane = pane;
            this.session = session;
            this.mode = mode;
            this.view = view;
            this.status = status;
            this.boneDetails = boneDetails;
            this.garmentToggle = garmentToggle;
            this.protectedToggle = protectedToggle;
            this.wireframeToggle = wireframeToggle;
            this.cameraViews = cameraViews;
            this.boneViewSwitch = boneViewSwitch;
            this.alwaysKeptBonesToggle = alwaysKeptBonesToggle;
            if (session != null)
            {
                boneView = session.BonePreviewView;
                showAlwaysKeptBones = session.ShowAlwaysKeptBones;
            }
            boneViewSwitch?.SetValueWithoutNotify(boneView == AvatarPreviewBoneView.After ? 1 : 0);
            alwaysKeptBonesToggle?.SetValueWithoutNotify(showAlwaysKeptBones);
            view.onGUIHandler = Draw;
            view.RegisterCallback<DetachFromPanelEvent>(OnDetached);
            view.RegisterCallback<AttachToPanelEvent>(OnAttached);
            pane.RegisterCallback<GeometryChangedEvent>(OnGeometryChanged);
            AssemblyReloadEvents.beforeAssemblyReload += Dispose;
            EditorApplication.quitting += Dispose;
            ActivePreviews.Add(this);
        }

        internal event Action Disposed;

        internal bool IsDisposed => disposed;

        internal static NextOptimizationPreviewPage AttachPage(VisualElement parent,
            AvatarTransmuteSession session, NextOptimizationPreviewMode mode,
            out NextOptimizationPreview preview, bool indexOnly = false)
        {
            parent.AddToClassList("at-next__page--optimization");
            var layout = new VisualElement { name = "next-optimization-preview-layout" };
            layout.AddToClassList("at-next__optimization-layout");
            var settings = new ScrollView(ScrollViewMode.Vertical) { name = "next-optimization-settings" };
            settings.AddToClassList("at-next__optimization-settings");
            settings.contentContainer.AddToClassList("at-next__optimization-settings-content");
            settings.contentContainer.style.flexGrow = 1f;
            settings.contentContainer.style.width = Length.Percent(100f);

            // Index-only builds scrape the settings rows for the command palette; they are thrown away
            // and never attach to a panel, so no live preview (avatar clone, PreviewRenderUtility or
            // ActivePreviews registration) may be created here. See audit A3-01.
            if (indexOnly)
            {
                layout.Add(settings);
                parent.Add(layout);
                preview = null;
                return new NextOptimizationPreviewPage { Settings = settings, Preview = null };
            }

            var pane = new ShikiCard(NextUi.T("optimization_preview_title"))
                { name = "next-optimization-preview-pane" };
            pane.AddToClassList("at-next__optimization-preview-pane");
            pane.Body.AddToClassList("at-next__optimization-preview-body");
            var toolbar = pane.HeaderActions;
            toolbar.name = "next-optimization-preview-toolbar";
            toolbar.AddToClassList("at-next__optimization-preview-toolbar");

            IMGUIContainer view = new IMGUIContainer { name = "next-optimization-preview-canvas" };
            view.AddToClassList("at-next__optimization-preview-canvas");
            pane.Body.Add(view);

            var status = new Label(NextUi.T("optimization_preview_loading"));
            status.AddToClassList("at-next__optimization-preview-status");
            pane.Body.Add(status);
            var boneDetails = new Label(string.Empty);
            boneDetails.AddToClassList("at-next__optimization-preview-bone-details");
            boneDetails.style.display = mode == NextOptimizationPreviewMode.Bones
                ? DisplayStyle.Flex : DisplayStyle.None;
            pane.Body.Add(boneDetails);

            ShikiSwitch AddToggle(string key)
            {
                var row = new VisualElement { name = "next-optimization-preview-option-" + key };
                row.AddToClassList("at-next__optimization-preview-option");
                var label = new Label(NextUi.T(key));
                label.AddToClassList("at-next__optimization-preview-option-label");
                row.Add(label);
                var toggle = new ShikiSwitch { name = "next-optimization-preview-" + key };
                toggle.AddToClassList("at-next__optimization-preview-switch");
                row.Add(toggle);
                pane.Body.Add(row);
                return toggle;
            }

            NextOptimizationPreview instance = null;
            var cameraViews = new ShikiSegmented(new[]
            {
                NextUi.T("optimization_preview_front"),
                NextUi.T("optimization_preview_side"),
                NextUi.T("optimization_preview_back")
            });
            cameraViews.name = "next-optimization-preview-views";
            cameraViews.AddToClassList("at-next__optimization-preview-views");
            toolbar.Add(cameraViews);
            var resetView = NextUi.Button("optimization_preview_reset", () =>
            {
                cameraViews.SetValueWithoutNotify(0);
                instance?.ResetView();
            }, ShikiButtonVariant.Ghost);
            resetView.AddToClassList("at-next__optimization-preview-reset");
            toolbar.Add(resetView);
            cameraViews.RegisterValueChangedCallback(evt => instance?.SetView(evt.newValue * 90f));

            ShikiSwitch garmentToggle = null;
            ShikiSwitch protectedToggle = null;
            if (mode == NextOptimizationPreviewMode.CoveredFaces)
            {
                garmentToggle = AddToggle("optimization_preview_show_garments");
                garmentToggle.SetValueWithoutNotify(true);
                garmentToggle.RegisterValueChangedCallback(evt => instance?.SetCoveringGarmentsVisible(evt.newValue));
                protectedToggle = AddToggle("optimization_preview_show_protected");
                protectedToggle.SetValueWithoutNotify(true);
                protectedToggle.RegisterValueChangedCallback(evt => instance?.SetProtectedFacesVisible(evt.newValue));
            }
            var wireframeToggle = AddToggle("optimization_preview_wireframe");
            wireframeToggle.RegisterValueChangedCallback(evt => instance?.SetWireframe(evt.newValue));

            ShikiSegmented boneViewSwitch = null;
            ShikiSwitch alwaysKeptBonesToggle = null;
            if (mode == NextOptimizationPreviewMode.Bones)
            {
                var viewRow = new VisualElement { name = "next-optimization-preview-bone-view-row" };
                viewRow.AddToClassList("at-next__optimization-preview-option");
                boneViewSwitch = new ShikiSegmented(new[]
                {
                    NextUi.T("optimization_preview_bone_before"),
                    NextUi.T("optimization_preview_bone_after")
                }) { name = "next-optimization-preview-bone-view" };
                boneViewSwitch.AddToClassList("at-next__optimization-preview-views");
                boneViewSwitch.RegisterValueChangedCallback(evt =>
                    instance?.SetBoneView(evt.newValue == 1
                        ? AvatarPreviewBoneView.After : AvatarPreviewBoneView.Before));
                viewRow.Add(boneViewSwitch);
                pane.Body.Add(viewRow);

                alwaysKeptBonesToggle = AddToggle("optimization_preview_bone_show_always");
                alwaysKeptBonesToggle.name = "next-optimization-preview-show-always-kept";
                alwaysKeptBonesToggle.SetValueWithoutNotify(false);
                alwaysKeptBonesToggle.RegisterValueChangedCallback(evt =>
                    instance?.SetAlwaysKeptBonesVisible(evt.newValue));

                var legend = new VisualElement { name = "next-optimization-bone-legend" };
                legend.AddToClassList("at-next__optimization-preview-legend");
                AddLegendLabel(legend, "optimization_preview_bone_kept");
                AddLegendLabel(legend, "optimization_preview_bone_merge");
                AddLegendLabel(legend, "optimization_preview_bone_protected");
                pane.Body.Add(legend);
            }

            layout.Add(settings);
            layout.Add(pane);
            parent.Add(layout);
            preview = instance = new NextOptimizationPreview(pane, session, mode, view, status,
                boneDetails, garmentToggle, protectedToggle, wireframeToggle, cameraViews,
                boneViewSwitch, alwaysKeptBonesToggle);
            view.RegisterCallback<WheelEvent>(evt =>
            {
                if (!instance.copy) return;
                instance.ApplyZoomDelta(evt.delta.y);
                evt.StopPropagation();
                evt.PreventDefault();
            });
            view.RegisterCallback<ContextClickEvent>(evt =>
            {
                evt.StopPropagation();
                evt.PreventDefault();
            });
            layout.RegisterCallback<GeometryChangedEvent>(evt =>
            {
                bool stack = evt.newRect.width < 820f;
                layout.style.flexDirection = stack ? FlexDirection.Column : FlexDirection.Row;
                settings.style.width = Length.Percent(stack ? 100f : 48f);
                settings.style.flexGrow = 0f;
                pane.style.marginLeft = new Length(stack ? 0f : 14f, LengthUnit.Pixel);
                pane.style.flexGrow = stack ? 0f : 1f;
                if (stack)
                {
                    settings.style.height = StyleKeyword.Auto;
                    pane.style.width = Length.Percent(100f);
                    pane.style.height = new Length(540f, LengthUnit.Pixel);
                    layout.style.height = StyleKeyword.Auto;
                }
                else
                {
                    var height = new Length(ResolveOptimizationPageHeight(parent), LengthUnit.Pixel);
                    settings.style.height = height;
                    pane.style.width = StyleKeyword.Auto;
                    pane.style.height = height;
                    layout.style.height = height;
                }
            });
            pane.userData = preview;
            return new NextOptimizationPreviewPage { Settings = settings, Preview = preview };
        }

        internal static float ResolveOptimizationPageHeight(VisualElement page) =>
            ResolvePreviewPageHeight(page);

        internal static float ResolvePreviewPageHeight(VisualElement page, float reserved = 64f)
        {
            VisualElement ancestor = page?.parent;
            while (ancestor != null && !(ancestor is ScrollView)) ancestor = ancestor.parent;
            float viewportHeight = ancestor != null ? ancestor.resolvedStyle.height : 0f;
            if (float.IsNaN(viewportHeight) || float.IsInfinity(viewportHeight) || viewportHeight <= 0f)
                viewportHeight = 600f;
            return Mathf.Clamp(viewportHeight - reserved, 360f, 680f);
        }

        internal static NextOptimizationPreview Find(VisualElement root) =>
            root?.Q<VisualElement>("next-optimization-preview-pane")?.userData as NextOptimizationPreview;

        private static void AddLegendLabel(VisualElement parent, string key)
        {
            var label = new Label(NextUi.T(key));
            label.AddToClassList("at-next__optimization-preview-legend-label");
            var color = key == "optimization_preview_bone_merge"
                ? NextOptimizationPreviewBoneColor.Merge
                : key == "optimization_preview_bone_protected"
                    ? NextOptimizationPreviewBoneColor.Protected
                    : NextOptimizationPreviewBoneColor.Kept;
            label.style.color = new StyleColor(BoneColor(color));
            parent.Add(label);
        }

        internal void SettingsChanged()
        {
            if (disposed) return;
            dirty = true;
            EnsureAvatarCopy();
            if (mode == NextOptimizationPreviewMode.Bones)
                ScheduleBonePlan();
            else if (mode == NextOptimizationPreviewMode.CoveredFaces)
                ScheduleCoverAnalysis(debounce: true);
            RequestRepaint();
        }

        internal void SetReducedMeshes(IReadOnlyDictionary<string, Mesh> meshes)
        {
            if (disposed || session == null || !session.Avatar) return;
            EnsureAvatarCopy();
            reducedMeshes.Clear();
            if (meshes != null)
            {
                foreach (var pair in meshes)
                {
                    if (string.IsNullOrEmpty(pair.Key) || !pair.Value) continue;
                    reducedMeshes[pair.Key] = pair.Value;
                }
            }
            ApplyReducedMeshes();
            dirty = true;
            RequestRepaint();
        }

        internal void ClearReducedMeshes() => SetReducedMeshes(null);

        internal void SetStatusText(string text)
        {
            if (disposed || status == null) return;
            status.text = text ?? string.Empty;
        }

        internal void SetReducedMesh(Renderer sourceRenderer, Mesh reducedMesh)
        {
            if (disposed || session == null || !session.Avatar || !sourceRenderer) return;
            EnsureAvatarCopy();
            if (!sourceAvatar ||
                (sourceRenderer.transform != sourceAvatar.transform &&
                 !sourceRenderer.transform.IsChildOf(sourceAvatar.transform))) return;
            string id = AvatarIds.Of(sourceAvatar.transform, sourceRenderer.transform);
            if (string.IsNullOrEmpty(id)) return;
            if (reducedMesh) reducedMeshes[id] = reducedMesh;
            else reducedMeshes.Remove(id);
            ApplyReducedMeshes();
            dirty = true;
            RequestRepaint();
        }

        internal void SetWireframe(bool enabled)
        {
            if (disposed) return;
            wireframe = enabled;
            if (wireframeToggle != null) wireframeToggle.SetValueWithoutNotify(enabled);
            dirty = true;
            RequestRepaint();
        }

        internal static void DisposeWithin(VisualElement root)
        {
            if (root == null) return;
            foreach (var instance in ActivePreviews.ToArray())
                if (instance.IsWithin(root)) instance.Dispose();
        }

        private bool IsWithin(VisualElement root)
        {
            for (var current = pane; current != null; current = current.parent)
                if (current == root) return true;
            return false;
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            AssemblyReloadEvents.beforeAssemblyReload -= Dispose;
            EditorApplication.quitting -= Dispose;
            EditorApplication.delayCall -= RunPendingCoverAnalysis;
            CancelDebouncedUpdates();
            ReleasePointer();
            if (view != null)
            {
                view.onGUIHandler = null;
                view.UnregisterCallback<DetachFromPanelEvent>(OnDetached);
                view.UnregisterCallback<AttachToPanelEvent>(OnAttached);
            }
            if (pane != null) pane.UnregisterCallback<GeometryChangedEvent>(OnGeometryChanged);
            ActivePreviews.Remove(this);
            ReleaseAvatarCopy();
            if (sharedRemovedOverlayMaterial) UnityEngine.Object.DestroyImmediate(sharedRemovedOverlayMaterial);
            sharedRemovedOverlayMaterial = null;
            if (sharedProtectedOverlayMaterial) UnityEngine.Object.DestroyImmediate(sharedProtectedOverlayMaterial);
            sharedProtectedOverlayMaterial = null;
            if (pane != null && ReferenceEquals(pane.userData, this)) pane.userData = null;
            if (boneDetails != null) boneDetails.text = string.Empty;
            Disposed?.Invoke();
            Disposed = null;
        }

        private void CancelDebouncedUpdates()
        {
            coverRequestGeneration++;
            boneRequestGeneration++;
            CancelCoverStage();
            CancelBoneStage();
            if (coverDebounceHooked)
            {
                EditorApplication.update -= PollDebouncedCoverAnalysis;
                coverDebounceHooked = false;
            }
            if (boneDebounceHooked)
            {
                EditorApplication.update -= PollDebouncedBonePlan;
                boneDebounceHooked = false;
            }
        }

        private void OnDetached(DetachFromPanelEvent evt) => Dispose();

        private void OnAttached(AttachToPanelEvent evt)
        {
            if (disposed) return;
            EnsureAvatarCopy();
            RequestRepaint();
        }

        private void OnGeometryChanged(GeometryChangedEvent evt)
        {
            if (Mathf.Abs(evt.newRect.width - evt.oldRect.width) > 1f ||
                Mathf.Abs(evt.newRect.height - evt.oldRect.height) > 1f)
            {
                dirty = true;
                RequestRepaint();
            }
        }

        private void EnsureAvatarCopy()
        {
            if (disposed || session == null) return;
            var current = session.Avatar;
            if (!current)
            {
                if (sourceAvatar || copy) ReleaseAvatarCopy();
                status.text = NextUi.T("optimization_preview_choose_avatar");
                dirty = true;
                return;
            }
            if (sourceAvatar == current && copy && preview != null) return;

            ReleaseAvatarCopy();
            sourceAvatar = current;
            try
            {
                var holder = new GameObject("Avatar Transmute Optimization Preview")
                { hideFlags = HideFlags.HideAndDontSave };
                try
                {
                    holder.SetActive(false);
                    copy = UnityEngine.Object.Instantiate(current, holder.transform, false);
                    if (!copy) throw new InvalidOperationException(NextUi.T("optimization_preview_unavailable"));
                    copy.name = "Avatar Transmute Optimization Preview Copy";
                    copy.hideFlags = HideFlags.HideAndDontSave;
                    foreach (var behaviour in copy.GetComponentsInChildren<Behaviour>(true))
                        if (behaviour) behaviour.enabled = false;
                    if (mode == NextOptimizationPreviewMode.CoveredFaces)
                    {
                        foreach (var id in session.PageOptimization.excludedObjectIds ?? new List<string>())
                        {
                            var excluded = AvatarIds.Resolve(copy.transform, id);
                            if (excluded && excluded != copy.transform) excluded.gameObject.SetActive(false);
                        }
                    }
                    copy.SetActive(false);
                    copy.transform.SetParent(null, true);
                }
                finally
                {
                    if (holder) UnityEngine.Object.DestroyImmediate(holder);
                }

                preview = new PreviewRenderUtility();
                preview.AddSingleGO(copy);
                copy.SetActive(true);
                preview.cameraFieldOfView = NextPreviewFraming.FieldOfView;
                preview.camera.nearClipPlane = 0.01f;
                preview.camera.farClipPlane = 1000f;
                NextPreviewLighting.Apply(preview);

                CacheRenderersAndBounds();
                ApplyReducedMeshes();
                dirty = true;
                status.text = NextUi.T("optimization_preview_controls");
                if (mode == NextOptimizationPreviewMode.Bones) StartBoneStage(true);
                if (mode == NextOptimizationPreviewMode.CoveredFaces) ScheduleCoverAnalysis();
            }
            catch (Exception error)
            {
                Debug.LogException(error);
                ReleaseAvatarCopy();
                status.text = NextUi.T("optimization_preview_unavailable");
            }
            RequestRepaint();
        }

        private void CacheRenderersAndBounds()
        {
            copyRenderers = copy.GetComponentsInChildren<Renderer>(true);
            originalRendererEnabled = new bool[copyRenderers.Length];
            coveringRenderer = new bool[copyRenderers.Length];
            renderersById.Clear();
            up = copy.transform.up.sqrMagnitude > 0.001f ? copy.transform.up.normalized : Vector3.up;
            forward = copy.transform.forward.sqrMagnitude > 0.001f ? copy.transform.forward.normalized : Vector3.forward;
            yaw = 0f;
            pitch = 0f;
            hoveredBone = pinnedBone = -1;
            for (int i = 0; i < copyRenderers.Length; i++)
            {
                var renderer = copyRenderers[i];
                if (!renderer) continue;
                originalRendererEnabled[i] = renderer.enabled;
                string id = AvatarIds.Of(copy.transform, renderer.transform);
                if (!string.IsNullOrEmpty(id))
                {
                    renderersById[id] = renderer;
                    var rule = session.PageMeshRule(id);
                    coveringRenderer[i] = OccludedFaceRemover.Role(renderer, rule) == OcclusionRole.Cover;
                }
            }
            UpdateCoveringVisibility();
            UpdateVisibleBounds(false);
        }

        private void UpdateVisibleBounds(bool preserveZoom)
        {
            bool haveBounds = false;
            for (int i = 0; i < copyRenderers.Length; i++)
            {
                var renderer = copyRenderers[i];
                if (!renderer || !renderer.enabled || !renderer.gameObject.activeInHierarchy) continue;
                if (!(renderer is SkinnedMeshRenderer) && !(renderer is MeshRenderer)) continue;
                if (!AvatarAnalyzer.MeshOf(renderer)) continue;
                var candidate = NextPreviewFraming.RendererBounds(renderer);
                if (!IsFiniteBounds(candidate) || candidate.size.sqrMagnitude <= 1e-12f) continue;
                if (!haveBounds) { bounds = candidate; haveBounds = true; }
                else bounds.Encapsulate(candidate);
            }
            if (!haveBounds) bounds = new Bounds(copy.transform.position, Vector3.one * 1.7f);
            focus = bounds.center;
            var extents = bounds.extents;
            avatarHeight = Mathf.Max(2f * (Mathf.Abs(up.x) * extents.x +
                Mathf.Abs(up.y) * extents.y + Mathf.Abs(up.z) * extents.z), 0.01f);
            UpdateFraming(GetPreviewRect(), preserveZoom);
        }

        private static bool IsFiniteBounds(Bounds value)
        {
            var center = value.center;
            var size = value.size;
            return IsFinite(center.x) && IsFinite(center.y) && IsFinite(center.z) &&
                   IsFinite(size.x) && IsFinite(size.y) && IsFinite(size.z);
        }

        private static bool IsFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

        private Rect GetPreviewRect()
        {
            return view == null ? new Rect(0f, 0f, 0f, 0f) :
                new Rect(0f, 0f, view.contentRect.width, view.contentRect.height);
        }

        private void UpdateFraming(Rect rect, bool preserveZoom)
        {
            if (preview == null) return;
            float zoomScale = preserveZoom && defaultDistance > 0.001f ? distance / defaultDistance : 1f;
            float aspect = rect.height > 1f ? rect.width / rect.height : 1f;
            preview.camera.aspect = Mathf.Max(aspect, 0.1f);
            defaultDistance = NextPreviewFraming.Distance(bounds, preview.camera.fieldOfView, aspect);
            minDistance = Mathf.Max(avatarHeight * 0.05f, 0.05f);
            maxDistance = Mathf.Max(defaultDistance * 8f, minDistance * 2f);
            distance = Mathf.Clamp(defaultDistance * zoomScale, minDistance, maxDistance);
        }

        private void ReleaseAvatarCopy()
        {
            ReleasePointer();
            EditorApplication.delayCall -= RunPendingCoverAnalysis;
            pendingCoverKey = null;
            CancelCoverStage();
            CancelBoneStage();
            ClearOverlays();
            boneTransforms = Array.Empty<Transform>();
            boneEntries = Array.Empty<BoneMergePreviewEntry>();
            boneNodes = Array.Empty<AvatarPreviewBoneNode>();
            foldedByTarget = new Dictionary<Transform, List<Transform>>();
            bonePlan = null;
            boneSegments = Array.Empty<NextOptimizationPreviewBoneSegment>();
            bonePlanSettingsKey = null;
            projectedBones = Array.Empty<Vector2>();
            projectedBoneVisible = Array.Empty<bool>();
            renderersById.Clear();
            copyRenderers = Array.Empty<Renderer>();
            originalRendererEnabled = Array.Empty<bool>();
            coveringRenderer = Array.Empty<bool>();
            reducedMeshes.Clear();
            if (preview != null)
            {
                try { preview.Cleanup(); }
                catch (Exception error) { Debug.LogException(error); }
                preview = null;
            }
            renderedTexture = null;
            if (copy) UnityEngine.Object.DestroyImmediate(copy);
            copy = null;
            sourceAvatar = null;
            dirty = true;
            lastWidth = lastHeight = -1f;
        }

        private void ApplyReducedMeshes()
        {
            if (copyRenderers.Length == 0 || !sourceAvatar) return;
            foreach (var pair in renderersById)
            {
                if (!pair.Value) continue;
                Mesh mesh = null;
                if (reducedMeshes.TryGetValue(pair.Key, out var reduced) && reduced)
                    mesh = reduced;
                else
                {
                    var sourceNode = AvatarIds.Resolve(sourceAvatar.transform, pair.Key);
                    var sourceRenderer = sourceNode ? sourceNode.GetComponent<Renderer>() : null;
                    mesh = sourceRenderer ? AvatarAnalyzer.MeshOf(sourceRenderer) : null;
                }
                if (!mesh) continue;
                if (pair.Value is SkinnedMeshRenderer skinned) skinned.sharedMesh = mesh;
                else if (pair.Value.GetComponent<MeshFilter>()) pair.Value.GetComponent<MeshFilter>().sharedMesh = mesh;
            }
        }

        private void ScheduleCoverAnalysis(bool debounce = false, bool force = false)
        {
            if (disposed || mode != NextOptimizationPreviewMode.CoveredFaces || !copy || !session.Avatar) return;
            if (!session.PageOptimization.removeCoveredFaces)
            {
                CancelCoverStage();
                EditorApplication.delayCall -= RunPendingCoverAnalysis;
                coverRequestGeneration++;
                if (coverDebounceHooked)
                {
                    EditorApplication.update -= PollDebouncedCoverAnalysis;
                    coverDebounceHooked = false;
                }
                pendingCoverKey = null;
                ClearOverlays();
                status.text = NextUi.T("optimization_preview_cover_disabled");
                dirty = true;
                RequestRepaint();
                return;
            }

            string key = session.CoverPreviewKey;
            if (!force && string.Equals(coverStageKey, key, StringComparison.Ordinal)) return;
            if (!force && string.Equals(session.LastCoverSettingsKey, key, StringComparison.Ordinal))
            {
                CancelCoverStage();
                coverRequestGeneration++;
                if (coverDebounceHooked)
                {
                    EditorApplication.update -= PollDebouncedCoverAnalysis;
                    coverDebounceHooked = false;
                }
                pendingCoverKey = null;
                ApplyCachedFacePlan();
                return;
            }
            if (!force && string.Equals(pendingCoverKey, key, StringComparison.Ordinal)) return;

            EditorApplication.delayCall -= RunPendingCoverAnalysis;
            if (!string.Equals(coverStageKey, key, StringComparison.Ordinal)) CancelCoverStage();
            pendingCoverKey = key;
            coverRequestGeneration++;
            // Keep the last valid overlay and counts visible while the next result is computed.
            status.text = NextUi.T("optimization_preview_analyzing");
            if (debounce)
            {
                coverAnalysisDeadline = EditorApplication.timeSinceStartup + CoverAnalysisDebounceSeconds;
                if (!coverDebounceHooked)
                {
                    coverDebounceHooked = true;
                    EditorApplication.update += PollDebouncedCoverAnalysis;
                }
            }
            else
            {
                if (coverDebounceHooked)
                {
                    EditorApplication.update -= PollDebouncedCoverAnalysis;
                    coverDebounceHooked = false;
                }
                EditorApplication.delayCall += RunPendingCoverAnalysis;
            }
            RequestRepaint();
        }

        internal bool RequestCoverAnalysisNow()
        {
            if (disposed || mode != NextOptimizationPreviewMode.CoveredFaces || !copy || !session.Avatar ||
                !session.PageOptimization.removeCoveredFaces) return false;
            CancelCoverStage();
            pendingCoverKey = null;
            coverRequestGeneration++;
            ScheduleCoverAnalysis(debounce: false, force: true);
            return true;
        }

        private void PollDebouncedCoverAnalysis()
        {
            if (disposed || !coverDebounceHooked)
            {
                EditorApplication.update -= PollDebouncedCoverAnalysis;
                coverDebounceHooked = false;
                return;
            }
            if (EditorApplication.timeSinceStartup < coverAnalysisDeadline) return;
            EditorApplication.update -= PollDebouncedCoverAnalysis;
            coverDebounceHooked = false;
            RunPendingCoverAnalysis();
        }

        private void RunPendingCoverAnalysis()
        {
            EditorApplication.delayCall -= RunPendingCoverAnalysis;
            if (disposed || string.IsNullOrEmpty(pendingCoverKey) || !session.Avatar || !copy) return;
            int generation = coverRequestGeneration;
            string key = pendingCoverKey;
            pendingCoverKey = null;
            if (!string.Equals(key, session.CoverPreviewKey, StringComparison.Ordinal))
            {
                ScheduleCoverAnalysis(debounce: true);
                return;
            }
            CancelCoverStage();
            try
            {
                coverStageKey = key;
                coverStage = SHIKI.AvatarOptimization.OccludedFaceRemover.OccludedFacePreviewStage.Begin(session.Avatar,
                    AvatarTransmuteOptimizationAdapter.ToCoreConfig(session.PageOptimization), collectDiagnostics: false);
                if (!coverStageHooked)
                {
                    coverStageHooked = true;
                    EditorApplication.update += PumpCoverAnalysis;
                }
                status.text = NextUi.T("optimization_preview_analyzing");
                dirty = true;
                RequestRepaint();
            }
            catch (OperationCanceledException)
            {
                CancelCoverStage();
                status.text = NextUi.T("optimization_preview_analysis_stopped");
                dirty = true;
                RequestRepaint();
            }
            catch (Exception error)
            {
                CancelCoverStage();
                Debug.LogException(error);
                status.text = NextUi.T("optimization_preview_analysis_failed");
                dirty = true;
                RequestRepaint();
            }
            if (coverStage != null && generation != coverRequestGeneration) CancelCoverStage();
        }

        private void PumpCoverAnalysis()
        {
            if (disposed)
            {
                CancelCoverStage();
                return;
            }
            if (coverStage == null)
            {
                CancelCoverStage();
                return;
            }
            string currentKey = session.CoverPreviewKey;
            if (!string.Equals(coverStageKey, currentKey, StringComparison.Ordinal))
            {
                CancelCoverStage();
                ScheduleCoverAnalysis(debounce: true);
                return;
            }
            bool complete;
            try
            {
                complete = coverStage.Advance(3.5);
            }
            catch (OperationCanceledException)
            {
                CancelCoverStage();
                status.text = NextUi.T("optimization_preview_analysis_stopped");
                dirty = true;
                RequestRepaint();
                return;
            }
            catch (Exception error)
            {
                Debug.LogException(error);
                CancelCoverStage();
                status.text = NextUi.T("optimization_preview_analysis_failed");
                dirty = true;
                RequestRepaint();
                return;
            }
            if (!complete)
            {
                status.text = NextUi.T("optimization_preview_analyzing");
                RequestRepaint();
                return;
            }

            var completed = coverStage;
            string completedKey = coverStageKey;
            coverStage = null;
            coverStageKey = null;
            if (coverStageHooked)
            {
                EditorApplication.update -= PumpCoverAnalysis;
                coverStageHooked = false;
            }
            try
            {
                PublishCoverResult(completed.Report, completed.FaceData, completedKey);
            }
            finally
            {
                completed.Dispose();
            }
            if (disposed || !string.Equals(completedKey, session.CoverPreviewKey, StringComparison.Ordinal)) return;
            ApplyCachedFacePlan();
            session.RaisePreviewResultsChanged();
        }

        private void PublishCoverResult(SHIKI.AvatarOptimization.OptimizationReport report,
            SHIKI.AvatarOptimization.OccludedFacePreviewData data, string key)
        {
            if (report == null || data == null) return;
            session.LastCoverReport = AvatarTransmuteOptimizationAdapter.ToAvatarReport(report);
            session.LastCoverDeleted = data.RemovedCount;
            session.LastCoverProtected = data.MorphProtectedCount;
            session.LastCoverProtectedFaceCount = data.ProtectedCount;
            session.LastCoverRemovedByRendererId.Clear();
            session.LastCoverProtectedByRendererId.Clear();
            foreach (var pair in data.RemovedByRendererId)
                session.LastCoverRemovedByRendererId[pair.Key] = new HashSet<int>(pair.Value);
            foreach (var pair in data.ProtectedByRendererId)
                session.LastCoverProtectedByRendererId[pair.Key] = new HashSet<int>(pair.Value);
            session.LastCoverSettingsKey = key;
        }

        private void CancelCoverStage()
        {
            if (coverStageHooked)
            {
                EditorApplication.update -= PumpCoverAnalysis;
                coverStageHooked = false;
            }
            coverStage?.Dispose();
            coverStage = null;
            coverStageKey = null;
        }
        private void ApplyCachedFacePlan()
        {
            if (disposed || !copy || session == null) return;
            ClearOverlays();
            OverlayBuildCount++;
            appliedFacePlanKey = session.LastCoverSettingsKey;
            for (int i = 0; i < copyRenderers.Length; i++)
            {
                var renderer = copyRenderers[i];
                if (!renderer) continue;
                string id = AvatarIds.Of(copy.transform, renderer.transform);
                if (string.IsNullOrEmpty(id)) continue;
                if (session.LastCoverRemovedByRendererId.TryGetValue(id, out var removed) && removed.Count > 0)
                    CreateFaceOverlay(renderer, removed, isProtected: false);
                if (session.LastCoverProtectedByRendererId.TryGetValue(id, out var protectedFaces) &&
                    protectedFaces.Count > 0)
                    CreateFaceOverlay(renderer, protectedFaces, isProtected: true);
            }
            UpdateCoveringVisibility();
            status.text = NextUi.F("optimization_preview_face_counts", session.LastCoverDeleted,
                session.LastCoverProtectedFaceCount);
            dirty = true;
            RequestRepaint();
        }

        private void CreateFaceOverlay(Renderer sourceRenderer, HashSet<int> faces, bool isProtected)
        {
            var sourceMesh = AvatarAnalyzer.MeshOf(sourceRenderer);
            if (!sourceMesh || faces == null || faces.Count == 0) return;
            var flatTriangles = new List<int>();
            for (int subMesh = 0; subMesh < sourceMesh.subMeshCount; subMesh++)
                flatTriangles.AddRange(sourceMesh.GetTriangles(subMesh));
            var indices = NextOptimizationPreviewLogic.BuildHighlightTriangles(flatTriangles.ToArray(), faces);
            if (indices.Length == 0) return;
            var material = GetSharedOverlayMaterial(isProtected);
            if (!material) return;

            var overlayMesh = UnityEngine.Object.Instantiate(sourceMesh);
            overlayMesh.name = "Avatar Transmute Face Highlight";
            overlayMesh.hideFlags = HideFlags.HideAndDontSave;
            overlayMesh.subMeshCount = 1;
            overlayMesh.SetTriangles(indices, 0, false);
            ownedMeshes.Add(overlayMesh);
            var overlayObject = new GameObject("Avatar Transmute Face Highlight")
            { hideFlags = HideFlags.HideAndDontSave };
            overlayObject.transform.SetParent(sourceRenderer.transform, false);
            overlayObjects.Add(overlayObject);
            if (isProtected)
            {
                protectedOverlayObjects.Add(overlayObject);
                overlayObject.SetActive(showProtectedFaces);
            }
            if (sourceRenderer is SkinnedMeshRenderer sourceSkin)
            {
                var overlaySkin = overlayObject.AddComponent<SkinnedMeshRenderer>();
                overlaySkin.sharedMesh = overlayMesh;
                overlaySkin.bones = sourceSkin.bones;
                overlaySkin.rootBone = sourceSkin.rootBone;
                overlaySkin.localBounds = sourceSkin.localBounds;
                overlaySkin.sharedMaterial = material;
                overlaySkin.updateWhenOffscreen = sourceSkin.updateWhenOffscreen;
                overlaySkin.shadowCastingMode = ShadowCastingMode.Off;
                overlaySkin.receiveShadows = false;
            }
            else
            {
                var filter = overlayObject.AddComponent<MeshFilter>();
                var renderer = overlayObject.AddComponent<MeshRenderer>();
                filter.sharedMesh = overlayMesh;
                renderer.sharedMaterial = material;
                renderer.shadowCastingMode = ShadowCastingMode.Off;
                renderer.receiveShadows = false;
            }
        }

        private Material GetSharedOverlayMaterial(bool isProtected)
        {
            if (isProtected)
            {
                if (!sharedProtectedOverlayMaterial)
                    sharedProtectedOverlayMaterial = CreateOverlayMaterial(new Color(0.1f, 0.82f, 1f, 0.58f));
                return sharedProtectedOverlayMaterial;
            }
            if (!sharedRemovedOverlayMaterial)
                sharedRemovedOverlayMaterial = CreateOverlayMaterial(new Color(1f, 0.1f, 0.08f, 0.52f));
            return sharedRemovedOverlayMaterial;
        }

        private Material CreateOverlayMaterial(Color color)
        {
            Shader shader = Shader.Find("Hidden/Internal-Colored");
            if (!shader) shader = Shader.Find("Unlit/Color");
            if (!shader) return null;
            var material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            material.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
            material.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
            material.SetInt("_Cull", (int)CullMode.Off);
            material.SetInt("_ZWrite", 0);
            material.SetInt("_ZTest", (int)CompareFunction.LessEqual);
            material.color = color;
            material.renderQueue = 3000;
            return material;
        }

        private void ClearOverlays()
        {
            appliedFacePlanKey = null;
            protectedOverlayObjects.Clear();
            foreach (var overlay in overlayObjects)
                if (overlay) UnityEngine.Object.DestroyImmediate(overlay);
            overlayObjects.Clear();
            foreach (var mesh in ownedMeshes)
                if (mesh) UnityEngine.Object.DestroyImmediate(mesh);
            ownedMeshes.Clear();
            foreach (var material in ownedMaterials)
                if (material) UnityEngine.Object.DestroyImmediate(material);
            ownedMaterials.Clear();
        }

        private void SetCoveringGarmentsVisible(bool visible)
        {
            showCoveringGarments = visible;
            if (garmentToggle != null) garmentToggle.SetValueWithoutNotify(visible);
            UpdateCoveringVisibility();
            UpdateVisibleBounds(true);
            dirty = true;
            RequestRepaint();
        }

        private void SetProtectedFacesVisible(bool visible)
        {
            showProtectedFaces = visible;
            if (protectedToggle != null) protectedToggle.SetValueWithoutNotify(visible);
            string currentKey = session.CoverPreviewKey;
            if (string.Equals(appliedFacePlanKey, currentKey, StringComparison.Ordinal))
            {
                for (int i = 0; i < protectedOverlayObjects.Count; i++)
                    if (protectedOverlayObjects[i]) protectedOverlayObjects[i].SetActive(visible);
                dirty = true;
                RequestRepaint();
                return;
            }
            if (string.Equals(session.LastCoverSettingsKey, currentKey, StringComparison.Ordinal))
                ApplyCachedFacePlan();
        }

        private void ScheduleBonePlan()
        {
            if (disposed || mode != NextOptimizationPreviewMode.Bones || !copy || session.PageOptimization == null) return;
            string key = BonePreviewKey();
            if (string.Equals(boneStageKey, key, StringComparison.Ordinal)) return;
            if (boneStage != null) CancelBoneStage();
            if (boneStage == null && string.Equals(bonePlanSettingsKey, session.OptimizationSettingsKey(), StringComparison.Ordinal)) return;
            boneRequestGeneration++;
            bonePlanDeadline = EditorApplication.timeSinceStartup + BonePlanDebounceSeconds;
            if (!boneDebounceHooked)
            {
                boneDebounceHooked = true;
                EditorApplication.update += PollDebouncedBonePlan;
            }
        }

        internal bool RequestBonePreviewNow()
        {
            if (disposed || mode != NextOptimizationPreviewMode.Bones || !copy || session.PageOptimization == null)
                return false;
            boneRequestGeneration++;
            CancelBoneStage();
            StartBoneStage(force: true);
            return true;
        }

        private void PollDebouncedBonePlan()
        {
            if (disposed || !boneDebounceHooked)
            {
                EditorApplication.update -= PollDebouncedBonePlan;
                boneDebounceHooked = false;
                return;
            }
            if (EditorApplication.timeSinceStartup < bonePlanDeadline) return;
            EditorApplication.update -= PollDebouncedBonePlan;
            boneDebounceHooked = false;
            StartBoneStage(force: false);
        }
        private void UpdateCoveringVisibility()
        {
            for (int i = 0; i < copyRenderers.Length; i++)
            {
                if (!copyRenderers[i]) continue;
                copyRenderers[i].enabled = originalRendererEnabled[i] &&
                    (showCoveringGarments || !coveringRenderer[i]);
            }
        }

        private string BonePreviewKey() =>
            (copy ? copy.GetInstanceID().ToString(System.Globalization.CultureInfo.InvariantCulture) : "0") +
            "|" + session.OptimizationSettingsKey();
        private void StartBoneStage(bool force)
        {
            if (disposed || mode != NextOptimizationPreviewMode.Bones || !copy || session.PageOptimization == null) return;
            string key = BonePreviewKey();
            if (!force && string.Equals(boneStageKey, key, StringComparison.Ordinal)) return;
            if (!force && boneStage == null && string.Equals(bonePlanSettingsKey, session.OptimizationSettingsKey(), StringComparison.Ordinal)) return;
            CancelBoneStage();
            try
            {
                boneStageKey = key;
                boneStage = new SHIKI.AvatarOptimization.BoneMergeOptimizer.PreviewStage(copy,
                    AvatarTransmuteOptimizationAdapter.ToCoreConfig(session.PageOptimization));
                if (!boneStageHooked)
                {
                    boneStageHooked = true;
                    EditorApplication.update += PumpBoneStage;
                }
                status.text = NextUi.T("optimization_preview_analyzing");
                dirty = true;
                RequestRepaint();
            }
            catch (OperationCanceledException)
            {
                CancelBoneStage();
                status.text = NextUi.T("optimization_preview_analysis_stopped");
                dirty = true;
                RequestRepaint();
            }
            catch (Exception error)
            {
                CancelBoneStage();
                Debug.LogException(error);
                status.text = NextUi.T("optimization_preview_bone_failed");
                dirty = true;
                RequestRepaint();
            }
        }

        private void PumpBoneStage()
        {
            if (disposed)
            {
                CancelBoneStage();
                return;
            }
            if (boneStage == null || !copy)
            {
                CancelBoneStage();
                return;
            }
            string currentKey = BonePreviewKey();
            if (!string.Equals(boneStageKey, currentKey, StringComparison.Ordinal))
            {
                CancelBoneStage();
                ScheduleBonePlan();
                return;
            }
            bool complete;
            try
            {
                complete = boneStage.Advance(4.0);
            }
            catch (OperationCanceledException)
            {
                CancelBoneStage();
                status.text = NextUi.T("optimization_preview_analysis_stopped");
                dirty = true;
                RequestRepaint();
                return;
            }
            catch (Exception error)
            {
                Debug.LogException(error);
                CancelBoneStage();
                status.text = NextUi.T("optimization_preview_bone_failed");
                dirty = true;
                RequestRepaint();
                return;
            }
            if (!complete)
            {
                status.text = NextUi.T("optimization_preview_analyzing");
                RequestRepaint();
                return;
            }

            var completed = boneStage;
            string completedKey = boneStageKey;
            boneStage = null;
            boneStageKey = null;
            if (boneStageHooked)
            {
                EditorApplication.update -= PumpBoneStage;
                boneStageHooked = false;
            }
            try
            {
                ApplyBonePlan(completed.Result, completedKey);
            }
            catch (Exception error)
            {
                Debug.LogException(error);
                boneEntries = Array.Empty<BoneMergePreviewEntry>();
                boneNodes = Array.Empty<AvatarPreviewBoneNode>();
                bonePlan = null;
                boneTransforms = Array.Empty<Transform>();
                boneSegments = Array.Empty<NextOptimizationPreviewBoneSegment>();
                status.text = NextUi.T("optimization_preview_bone_failed");
            }
            finally
            {
                completed.Dispose();
            }
            dirty = true;
            RequestRepaint();
            session.RaisePreviewResultsChanged();
        }

        internal void ApplyBonePlan(BoneMergePreview plan, string key)
        {
            if (plan == null) throw new InvalidOperationException("Bone preview returned no plan.");
            BonePlanBuildCount++;
            bonePlan = plan;
            boneEntries = plan.skeleton.ToArray();
            foldedByTarget = AvatarPreviewBoneModel.BuildFoldedTargets(plan);
            RebuildBoneOverlay();
            string settingsKey = session != null ? session.OptimizationSettingsKey() : key ?? string.Empty;
            bonePlanSettingsKey = settingsKey;
            if (session != null)
            {
                session.LastBonePreview = plan;
                session.LastBonePreviewKey = settingsKey;
            }
            UpdateBoneStatus();
            dirty = true;
            RequestRepaint();
        }

        private AvatarPreviewBoneSettings BoneSettings() =>
            new AvatarPreviewBoneSettings(session?.PageOptimization?.allowUnsafeBodyBoneMerge == true);

        private void RebuildBoneOverlay()
        {
            if (bonePlan == null)
            {
                boneNodes = Array.Empty<AvatarPreviewBoneNode>();
                boneTransforms = Array.Empty<Transform>();
            }
            else
            {
                boneNodes = AvatarPreviewBoneModel.BuildNodes(bonePlan, boneView, showAlwaysKeptBones,
                    BoneSettings(), out boneTransforms);
            }
            var segments = AvatarPreviewBoneOverlayLogic.BuildSegments(boneNodes);
            boneSegments = new NextOptimizationPreviewBoneSegment[segments.Length];
            for (int i = 0; i < segments.Length; i++)
            {
                var segment = segments[i];
                boneSegments[i] = new NextOptimizationPreviewBoneSegment
                {
                    FromIndex = segment.FromIndex,
                    ToIndex = segment.ToIndex,
                    Color = ToPreviewColor(segment.Color),
                    IsMergeArrow = segment.IsMergeArrow
                };
            }
            FilterBoneSegments();
            projectedBones = new Vector2[boneTransforms.Length];
            projectedBoneVisible = new bool[boneTransforms.Length];
            hoveredBone = pinnedBone = -1;
            UpdateBoneDetails(-1);
        }

        internal void SetBoneView(AvatarPreviewBoneView value)
        {
            if (disposed || boneView == value) return;
            boneView = value;
            if (session != null) session.BonePreviewView = value;
            boneViewSwitch?.SetValueWithoutNotify(value == AvatarPreviewBoneView.After ? 1 : 0);
            RebuildBoneOverlay();
            UpdateBoneStatus();
            dirty = true;
            RequestRepaint();
        }

        internal void SetAlwaysKeptBonesVisible(bool visible)
        {
            if (disposed || showAlwaysKeptBones == visible) return;
            showAlwaysKeptBones = visible;
            if (session != null) session.ShowAlwaysKeptBones = visible;
            alwaysKeptBonesToggle?.SetValueWithoutNotify(visible);
            RebuildBoneOverlay();
            dirty = true;
            RequestRepaint();
        }

        private void UpdateBoneStatus()
        {
            if (status == null || bonePlan == null) return;
            status.text = boneView == AvatarPreviewBoneView.After
                ? NextUi.F("optimization_preview_bone_after_counts", bonePlan.estimatedBones)
                : NextUi.F("optimization_preview_bone_counts", bonePlan.skinBones, bonePlan.estimatedBones);
        }

        private static NextOptimizationPreviewBoneColor ToPreviewColor(AvatarPreviewBoneColor color) =>
            color == AvatarPreviewBoneColor.Merge ? NextOptimizationPreviewBoneColor.Merge :
            color == AvatarPreviewBoneColor.Protected ? NextOptimizationPreviewBoneColor.Protected :
            NextOptimizationPreviewBoneColor.Kept;

        private void CancelBoneStage()
        {
            if (boneStageHooked)
            {
                EditorApplication.update -= PumpBoneStage;
                boneStageHooked = false;
            }
            boneStage?.Dispose();
            boneStage = null;
            boneStageKey = null;
        }
        private void FilterBoneSegments()
        {
            float minimumLength = Mathf.Max(0.001f, avatarHeight * 0.001f);
            float maximumLength = avatarHeight * 0.6f;
            var filtered = new List<NextOptimizationPreviewBoneSegment>(boneSegments.Length);
            for (int i = 0; i < boneSegments.Length; i++)
            {
                var segment = boneSegments[i];
                if (segment.FromIndex < 0 || segment.FromIndex >= boneTransforms.Length ||
                    segment.ToIndex < 0 || segment.ToIndex >= boneTransforms.Length) continue;
                var from = boneTransforms[segment.FromIndex];
                var to = boneTransforms[segment.ToIndex];
                if (!from || !to) continue;
                float length = Vector3.Distance(from.position, to.position);
                if (length < minimumLength || length > maximumLength) continue;
                filtered.Add(segment);
            }
            boneSegments = filtered.ToArray();
        }

        private void SetView(float newYaw)
        {
            yaw = newYaw;
            pitch = 0f;
            UpdateFraming(GetPreviewRect(), true);
            dirty = true;
            RequestRepaint();
        }

        private void ResetView()
        {
            ReleasePointer();
            yaw = 0f;
            pitch = 0f;
            focus = bounds.center;
            if (cameraViews != null) cameraViews.SetValueWithoutNotify(0);
            UpdateFraming(GetPreviewRect(), false);
            dirty = true;
            RequestRepaint();
        }

        private void RequestRepaint()
        {
            if (view != null && !disposed) view.MarkDirtyRepaint();
        }

        private void Draw()
        {
            if (disposed || view == null) return;
            EnsureAvatarCopy();
            var rect = new Rect(0f, 0f, view.contentRect.width, view.contentRect.height);
            if (rect.width < 1f || rect.height < 1f) return;
            var currentEvent = Event.current;
            int controlId = GUIUtility.GetControlID(FocusType.Passive);
            HandleCameraInput(rect, controlId, currentEvent);
            if (!copy || preview == null)
            {
                if (currentEvent.type == EventType.Repaint)
                {
                    var background = PreviewBackground();
                    EditorGUI.DrawRect(rect, background);
                    var message = session != null && session.Avatar
                        ? NextUi.T("optimization_preview_unavailable")
                        : NextUi.T("optimization_preview_choose_avatar");
                    GUI.Label(rect, message, EditorStyles.centeredGreyMiniLabel);
                }
                return;
            }
            if (currentEvent.type != EventType.Repaint) return;
            if (Mathf.Abs(rect.width - lastWidth) > 1f || Mathf.Abs(rect.height - lastHeight) > 1f)
            {
                lastWidth = rect.width;
                lastHeight = rect.height;
                UpdateFraming(rect, true);
                dirty = true;
            }
            var backgroundColor = PreviewBackground();
            EditorGUI.DrawRect(rect, backgroundColor);
            if (dirty) Render(rect, backgroundColor);
            if (renderedTexture) GUI.DrawTexture(rect, renderedTexture, ScaleMode.StretchToFill, false);
            if (mode == NextOptimizationPreviewMode.Bones) DrawBoneOverlay(rect);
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
                preview.camera.transform.position = focus + direction.normalized * distance;
                preview.camera.transform.LookAt(focus, up);
                preview.BeginPreview(rect, GUIStyle.none);
                bool oldWireframe = GL.wireframe;
                try
                {
                    GL.wireframe = wireframe;
                    preview.Render(true);
                }
                finally
                {
                    GL.wireframe = oldWireframe;
                    renderedTexture = preview.EndPreview();
                }
                dirty = false;
            }
            catch (Exception error)
            {
                Debug.LogException(error);
                status.text = NextUi.T("optimization_preview_unavailable");
                dirty = false;
            }
        }

        private void HandleCameraInput(Rect rect, int controlId, Event currentEvent)
        {
            if (!copy) return;
            if (currentEvent.type == EventType.MouseDown && rect.Contains(currentEvent.mousePosition))
            {
                if (NextPreviewNavigation.IsResetClick(currentEvent.button, currentEvent.clickCount))
                {
                    ResetView();
                    currentEvent.Use();
                    return;
                }
                if (currentEvent.button == 0 || currentEvent.button == 1 || currentEvent.button == 2)
                {
                    pointer.Press(currentEvent.mousePosition, currentEvent.button);
                    pointerControlId = controlId;
                    GUIUtility.hotControl = controlId;
                    currentEvent.Use();
                }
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
                dirty = true;
                RequestRepaint();
                currentEvent.Use();
            }
            else if (currentEvent.type == EventType.MouseUp && GUIUtility.hotControl == controlId)
            {
                int releasedButton = pointer.Button;
                bool clicked = pointer.Release();
                pointerControlId = 0;
                GUIUtility.hotControl = 0;
                if (clicked && releasedButton == 0 && mode == NextOptimizationPreviewMode.Bones)
                {
                    if (TryPickBone(currentEvent.mousePosition, out var boneIndex))
                    {
                        pinnedBone = boneIndex;
                        UpdateBoneDetails(boneIndex);
                    }
                    else if (pinnedBone >= 0)
                    {
                        pinnedBone = -1;
                        UpdateBoneDetails(hoveredBone);
                    }
                    RequestRepaint();
                }
                currentEvent.Use();
            }
            else if (currentEvent.type == EventType.ScrollWheel && rect.Contains(currentEvent.mousePosition))
            {
                // Zoom is handled by the UI Toolkit WheelEvent callback on `view` so outer ScrollView
                // cannot steal wheel events; consume here without double-zooming.
                currentEvent.Use();
            }
            else if (currentEvent.type == EventType.MouseLeaveWindow && GUIUtility.hotControl == controlId)
            {
                ReleasePointer();
            }
            else if (currentEvent.type == EventType.MouseMove && mode == NextOptimizationPreviewMode.Bones)
            {
                if (TryPickBone(currentEvent.mousePosition, out var boneIndex))
                {
                    if (hoveredBone != boneIndex)
                    {
                        hoveredBone = boneIndex;
                        UpdateBoneDetails(pinnedBone >= 0 ? pinnedBone : hoveredBone);
                        RequestRepaint();
                    }
                }
                else if (hoveredBone >= 0)
                {
                    hoveredBone = -1;
                    UpdateBoneDetails(pinnedBone);
                    RequestRepaint();
                }
            }
        }

        private void ReleasePointer()
        {
            pointer.Cancel();
            if (pointerControlId != 0 && GUIUtility.hotControl == pointerControlId)
                GUIUtility.hotControl = 0;
            pointerControlId = 0;
        }

        internal void ApplyOrbitDelta(Vector2 delta) =>
            NextPreviewNavigation.ApplyOrbit(ref yaw, ref pitch, delta);

        internal void ApplyPanDelta(Vector2 delta, float viewportHeight)
        {
            if (!copy) return;
            focus = NextPreviewNavigation.ApplyPan(focus, up, copy.transform.right, yaw, distance,
                viewportHeight, delta);
        }

        internal void ApplyZoomDelta(float wheelDeltaY)
        {
            distance = ApplyZoom(distance, wheelDeltaY, minDistance, maxDistance);
            dirty = true;
            RequestRepaint();
        }

        internal static float ApplyZoom(float currentDistance, float wheelDeltaY, float min, float max) =>
            NextPreviewNavigation.ApplyZoom(currentDistance, wheelDeltaY, min, max);

        private void DrawBoneOverlay(Rect rect)
        {
            if (boneTransforms.Length == 0 || preview == null) return;
            var camera = preview.camera;
            float pixelWidth = Mathf.Max(1f, camera.pixelWidth);
            float pixelHeight = Mathf.Max(1f, camera.pixelHeight);
            for (int i = 0; i < boneTransforms.Length; i++)
            {
                var bone = boneTransforms[i];
                if (!bone)
                {
                    projectedBoneVisible[i] = false;
                    continue;
                }
                var screen = camera.WorldToScreenPoint(bone.position);
                projectedBoneVisible[i] = screen.z > 0f;
                projectedBones[i] = new Vector2(rect.x + screen.x / pixelWidth * rect.width,
                    rect.y + rect.height - screen.y / pixelHeight * rect.height);
            }

            Handles.BeginGUI();
            for (int i = 0; i < boneSegments.Length; i++)
            {
                var segment = boneSegments[i];
                if (!projectedBoneVisible[segment.FromIndex] || !projectedBoneVisible[segment.ToIndex]) continue;
                Vector2 from = projectedBones[segment.FromIndex];
                Vector2 to = projectedBones[segment.ToIndex];
                Handles.color = BoneColor(segment.Color);
                lineScratch[0] = new Vector3(from.x, from.y, 0f);
                lineScratch[1] = new Vector3(to.x, to.y, 0f);
                Handles.DrawAAPolyLine(1.5f, lineScratch);
                if (segment.IsMergeArrow) DrawArrowHead(from, to);
            }
            for (int i = 0; i < projectedBones.Length; i++)
            {
                if (!projectedBoneVisible[i]) continue;
                var point = projectedBones[i];
                var color = BoneColor(ToPreviewColor(boneNodes[i].Color));
                Handles.color = color;
                Handles.DrawSolidDisc(new Vector3(point.x, point.y, 0f), Vector3.forward,
                    i == hoveredBone || i == pinnedBone ? 3.5f : 2.5f);
            }
            Handles.EndGUI();

            if (mode == NextOptimizationPreviewMode.Bones && hoveredBone >= 0 && pinnedBone < 0)
            {
                var point = projectedBones[hoveredBone];
                var labelRect = new Rect(Mathf.Clamp(point.x + 10f, rect.x, rect.xMax - 160f),
                    Mathf.Clamp(point.y - 24f, rect.y, rect.yMax - 42f), 154f, 38f);
                GUI.Label(labelRect, boneDetails.text, EditorStyles.helpBox);
            }
        }

        private void DrawArrowHead(Vector2 from, Vector2 to)
        {
            var direction = (to - from).normalized;
            if (direction.sqrMagnitude < 0.001f) return;
            var perpendicular = new Vector2(-direction.y, direction.x);
            var tip = to - direction * 3f;
            var left = tip - direction * 7f + perpendicular * 4f;
            var right = tip - direction * 7f - perpendicular * 4f;
            lineScratch[0] = new Vector3(tip.x, tip.y, 0f);
            lineScratch[1] = new Vector3(left.x, left.y, 0f);
            Handles.DrawAAPolyLine(1.5f, lineScratch);
            lineScratch[1] = new Vector3(right.x, right.y, 0f);
            Handles.DrawAAPolyLine(1.5f, lineScratch);
        }

        private bool TryPickBone(Vector2 point, out int index)
        {
            index = -1;
            float best = 9f * 9f;
            for (int i = 0; i < projectedBones.Length; i++)
            {
                if (!projectedBoneVisible[i]) continue;
                float squared = (projectedBones[i] - point).sqrMagnitude;
                if (squared < best) { best = squared; index = i; }
            }
            for (int i = 0; i < boneSegments.Length; i++)
            {
                var segment = boneSegments[i];
                if (!projectedBoneVisible[segment.FromIndex] || !projectedBoneVisible[segment.ToIndex]) continue;
                float squared = DistanceToSegmentSquared(point, projectedBones[segment.FromIndex], projectedBones[segment.ToIndex]);
                if (squared < best) { best = squared; index = segment.ToIndex; }
            }
            return index >= 0;
        }

        private static float DistanceToSegmentSquared(Vector2 point, Vector2 start, Vector2 end)
        {
            var delta = end - start;
            float lengthSquared = delta.sqrMagnitude;
            if (lengthSquared <= 0.0001f) return (point - start).sqrMagnitude;
            float t = Mathf.Clamp01(Vector2.Dot(point - start, delta) / lengthSquared);
            return (point - (start + delta * t)).sqrMagnitude;
        }

        private void UpdateBoneDetails(int index)
        {
            if (boneDetails == null) return;
            if (index < 0 || index >= boneNodes.Length)
            {
                boneDetails.text = NextUi.T("optimization_preview_bone_hint");
                return;
            }
            boneDetails.text = BoneReason(index);
        }

        private string BoneReason(int index)
        {
            int entryIndex = boneNodes[index].EntryIndex;
            if (entryIndex < 0 || entryIndex >= boneEntries.Length)
                return NextUi.T("optimization_preview_bone_hint");
            var entry = boneEntries[entryIndex];
            if (entry == null || !entry.bone)
                return NextUi.T("optimization_preview_bone_hint");
            if (boneView == AvatarPreviewBoneView.After && entry.bone &&
                foldedByTarget.TryGetValue(entry.bone, out var folded) && folded.Count > 0)
                return NextUi.F("optimization_preview_bone_folded", entry.bone.name,
                    SummarizeBones(folded));
            if (entry.state == BoneMergePreviewState.Merge)
                return NextUi.F("optimization_preview_bone_merge_reason", entry.bone.name,
                    entry.mergeTarget ? entry.mergeTarget.name : NextUi.T("optimization_preview_bone_unknown"));
            if (entry.state == BoneMergePreviewState.Protected)
                return NextUi.F("optimization_preview_bone_protected_reason", entry.bone.name);
            return NextUi.F("optimization_preview_bone_kept_reason", entry.bone.name);
        }

        private static string SummarizeBones(List<Transform> bones)
        {
            const int limit = 4;
            int count = 0;
            var names = new List<string>();
            for (int i = 0; i < bones.Count && count < limit; i++)
            {
                if (!bones[i]) continue;
                names.Add(bones[i].name);
                count++;
            }
            string text = string.Join(", ", names);
            if (bones.Count > count) text += " … +" + (bones.Count - count);
            return text;
        }

        private static Color BoneColor(NextOptimizationPreviewBoneColor state)
        {
            switch (state)
            {
                case NextOptimizationPreviewBoneColor.Merge: return new Color(1f, 0.68f, 0.2f, 0.96f);
                case NextOptimizationPreviewBoneColor.Protected: return new Color(0.48f, 0.64f, 0.76f, 0.96f);
                default: return EditorGUIUtility.isProSkin
                    ? new Color(0.78f, 0.81f, 0.86f, 0.82f)
                    : new Color(0.25f, 0.29f, 0.34f, 0.92f);
            }
        }

        private static Color PreviewBackground() => EditorGUIUtility.isProSkin
            ? new Color(0.11f, 0.12f, 0.14f, 1f)
            : new Color(0.86f, 0.88f, 0.9f, 1f);
    }
}
