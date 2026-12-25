using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using SHIKI.UI;
using UnityEngine;
using UnityEngine.UIElements;
using static AvatarTransmute.NextConversionUi;
using static AvatarTransmute.NextUi;

namespace AvatarTransmute
{
    internal static class NextOutfitsPage
    {
        private static NextOutfitPreview livePreview;

        internal static void DisposePreview()
        {
            livePreview?.Dispose();
            livePreview = null;
        }

        internal static bool HasLivePreview => livePreview != null;

        internal static void Build(VisualElement root, AvatarTransmuteSession session, bool advanced, Action changed,
            bool indexOnly = false)
        {
            if (!indexOnly) DisposePreview();
            if (!session.Avatar)
            {
                var empty = Surface();
                empty.Body.Add(Text(T("page_choose_avatar"), "at-next__data-empty"));
                root.Add(empty);
                return;
            }

            var discovered = VrcToggleCatalog.Discover(session.Avatar);
            var menu = VrcToggleCatalog.BuildMenuTree(session.Avatar);
            var byName = new Dictionary<string, VrcToggleOption>(StringComparer.Ordinal);
            foreach (var option in discovered)
            {
                if (!string.IsNullOrWhiteSpace(option.parameterName)) byName[option.parameterName] = option;
            }

            // The EX menu card sits at the top of the left column, aligned with the preview pane beside it.
            root.AddToClassList("at-next__page--outfits");
            root.AddToClassList("at-next__page--optimization");
            var split = new VisualElement { name = "next-outfits-preview-layout" };
            split.AddToClassList("at-next__optimization-layout");
            split.AddToClassList("at-next__outfits-split");
            var column = new VisualElement { name = "next-outfits-settings-column" };
            column.AddToClassList("at-next__optimization-settings");
            column.AddToClassList("at-next__outfits-settings");
            column.style.flexDirection = FlexDirection.Column;
            var settings = Surface();
            settings.style.flexGrow = 1;
            settings.style.minHeight = 0;
            settings.Body.name = PaletteRowName("outfits");
            settings.Body.userData = "outfits";
            settings.Body.AddToClassList("at-next__palette-setting");
            settings.Body.AddToClassList("at-next__data-body");
            settings.Body.style.flexDirection = FlexDirection.Column;
            settings.Body.style.flexGrow = 1;
            settings.Body.style.minHeight = 0;

            var toolbar = Box("at-next__data-toolbar");
            toolbar.AddToClassList("at-next__exmenu-toolbar");
            if (discovered.Count > 0) toolbar.Add(new ShikiBadge(F("outfits_count", discovered.Count)));
            var clear = new ShikiButton(T("outfits_reset_all"), ShikiButtonVariant.Ghost)
            {
                name = "next-outfits-reset-all"
            };
            clear.AddToClassList("at-next__exmenu-reset-all");
            toolbar.Add(clear);
            settings.Body.Add(toolbar);

            // The body is the flex-sized area below the toolbar. Its viewport size drives the disc size, and
            // detail content that does not fit scrolls instead of growing the card.
            var body = new ScrollView(ScrollViewMode.Vertical) { name = "next-outfits-exmenu-body" };
            body.AddToClassList("at-next__exmenu-body");
            body.contentContainer.AddToClassList("at-next__exmenu-content");
            body.style.flexGrow = 1f;
            body.style.flexShrink = 1f;
            body.style.minHeight = 0f;
            var empty2 = Text(T("outfits_exmenu_empty"), "at-next__data-empty");
            empty2.name = "next-outfits-exmenu-empty";
            var unreached = new VisualElement { name = "next-outfits-unreached" };
            unreached.AddToClassList("at-next__exmenu-unreached");
            settings.Body.Add(body);
            settings.Body.Add(empty2);
            settings.Body.Add(unreached);

            var preview = new ShikiCard(T("outfits_preview_title")) { name = "next-outfits-preview-pane" };
            preview.AddToClassList("at-next__optimization-preview-pane");
            preview.AddToClassList("at-next__outfits-preview");
            preview.Body.AddToClassList("at-next__optimization-preview-body");
            var previewCanvas = new IMGUIContainer();
            previewCanvas.AddToClassList("at-next__optimization-preview-canvas");
            var previewStatus = Text("", "at-next__optimization-preview-status");
            preview.Body.Add(previewCanvas);
            preview.Body.Add(previewStatus);
            preview.Body.Add(Text(T("outfits_preview_controls"), "at-next__conversion-note"));
            column.Add(NextMaOutfitsCard.Build(session, changed,
                immediate => livePreview?.Sync(session.Avatar, session.PageOptions,
                    session.PageOptions.parameterOverrides, immediate,
                    session.PageOptimization.excludedObjectIds)));
            column.Add(settings);
            split.Add(column);
            split.Add(preview);
            root.Add(split);
            AttachPreviewPageLayout(root, split, column, preview);
            // The left card ends on the preview card's bottom edge (same approach as the expressions page).
            // Stacked layouts release the height so the card keeps its own size.
            preview.RegisterCallback<GeometryChangedEvent>(evt =>
                ApplyColumnHeight(column, ResolveColumnHeight(evt.newRect.height,
                    IsStackedOutfitsLayout(split, column))));

            NextExMenuView view = null;
            VisualElement detail = null;
            float measuredDetailHeight = float.NaN;

            VrcToggleOption LookupOption(string parameterName) =>
                !string.IsNullOrEmpty(parameterName) && byName.TryGetValue(parameterName, out var found) ? found : null;

            void EditOverride(Action<List<VrcParameterOverride>> edit, bool immediate)
            {
                session.EditPageSettings(T("outfits"), o =>
                {
                    o.parameterOverrides ??= new List<VrcParameterOverride>();
                    edit(o.parameterOverrides);
                });
                clear.SetEnabled(NextOutfitsSettings.HasAnyOverride(session.PageOptions.parameterOverrides));
                changed();
                livePreview?.Sync(session.Avatar, session.PageOptions, session.PageOptions.parameterOverrides,
                    immediate, session.PageOptimization.excludedObjectIds);
            }

            bool? ToggleState(VrcMenuNode node)
            {
                if (node.controlType != "Toggle" || !byName.TryGetValue(node.parameterName, out var option))
                    return null;
                float current = NextOutfitsSettings.ResolveValue(option, session.PageOptions.parameterOverrides);
                return NextOutfitsSettings.IsToggleOn(node, current);
            }

            bool IsReachable(VrcMenuNode node)
            {
                if (node.IsSubMenu || node.controlType == "Button") return true;
                var editable = new List<string>();
                NextExMenuDetail.CollectNodeEditableParameters(node, LookupOption, editable);
                return editable.Count > 0;
            }

            void RefreshAfterOverrideChange()
            {
                view?.Refresh();
                RebuildDetail();
                RenderUnreached();
                clear.SetEnabled(NextOutfitsSettings.HasAnyOverride(session.PageOptions.parameterOverrides));
            }

            void ActivateNode(VrcMenuNode node)
            {
                if (node.controlType == "Toggle" && byName.TryGetValue(node.parameterName, out var option))
                {
                    float target = NextOutfitsSettings.ToggleTarget(node, option, session.PageOptions.parameterOverrides);
                    EditOverride(list => NextOutfitsSettings.ApplyValue(list, option, target), immediate: true);
                    RefreshAfterOverrideChange();
                }
            }

            NextExMenuDetailContext CreateDetailContext() => new NextExMenuDetailContext
            {
                MenuRoot = menu,
                Lookup = LookupOption,
                Overrides = session.PageOptions.parameterOverrides,
                GetOverrides = () => session.PageOptions.parameterOverrides,
                Apply = (option, value) =>
                    EditOverride(list => NextOutfitsSettings.ApplyValue(list, option, value), immediate: false),
                ApplyPuppet = (option, controlType, value) =>
                    EditOverride(list => NextOutfitsSettings.ApplyPuppetValue(list, option, controlType, value),
                        immediate: false),
                TurnOff = option =>
                {
                    EditOverride(list => NextOutfitsSettings.TurnOff(list, option), immediate: true);
                    RefreshAfterOverrideChange();
                },
                Reset = option =>
                {
                    EditOverride(list => NextOutfitsSettings.Reset(list, option.parameterName), immediate: true);
                    RefreshAfterOverrideChange();
                },
                Open = node =>
                {
                    int index = view == null ? -1 : view.IndexOfCurrent(node);
                    if (index >= 0) view.Enter(index);
                }
            };

            // Sizes the disc from the body viewport: detail beside the disc when wide, below when narrow.
            void SyncMenuSize()
            {
                if (view == null) return;
                var viewport = body.contentViewport != null ? body.contentViewport.contentRect : body.contentRect;
                float width = !float.IsNaN(viewport.width) && viewport.width > 0f
                    ? viewport.width
                    : body.resolvedStyle.width;
                float height = !float.IsNaN(viewport.height) && viewport.height > 0f
                    ? viewport.height
                    : body.resolvedStyle.height;
                if (float.IsNaN(width) || width <= 0f) return;
                var layout = NextExMenuView.ComputeLayout(width, height, measuredDetailHeight);
                view.SetDiameter(layout.Diameter);
                body.contentContainer.EnableInClassList("at-next__exmenu-content--beside", layout.DetailBeside);
            }

            void RebuildDetail()
            {
                if (view == null) return;
                detail?.RemoveFromHierarchy();
                detail = null;
                measuredDetailHeight = float.NaN;
                detail = NextExMenuDetail.Build(view.SelectedNode, CreateDetailContext());
                detail.RegisterCallback<GeometryChangedEvent>(evt =>
                {
                    float nextHeight = evt.newRect.height;
                    if (float.IsNaN(nextHeight) || nextHeight <= 0f) return;
                    if (!float.IsNaN(measuredDetailHeight) && Mathf.Abs(measuredDetailHeight - nextHeight) < 0.5f)
                        return;
                    measuredDetailHeight = nextHeight;
                    SyncMenuSize();
                });
                body.contentContainer.Add(detail);
                SyncMenuSize();
            }

            body.RegisterCallback<GeometryChangedEvent>(_ => SyncMenuSize());
            body.contentViewport?.RegisterCallback<GeometryChangedEvent>(_ => SyncMenuSize());

            void RenderMenu()
            {
                body.contentContainer.Clear();
                view = null;
                detail = null;
                measuredDetailHeight = float.NaN;
                empty2.style.display = menu == null ? DisplayStyle.Flex : DisplayStyle.None;
                if (menu != null)
                {
                    view = new NextExMenuView(menu, session.Avatar.GetInstanceID(), ToggleState, IsReachable, ActivateNode);
                    view.StateChanged += RebuildDetail;
                    body.contentContainer.Add(view);
                    RebuildDetail();
                }
                RenderUnreached();
                clear.SetEnabled(NextOutfitsSettings.HasAnyOverride(session.PageOptions.parameterOverrides));
                SyncMenuSize();
            }

            // Overrides that no EX menu control can edit or reset stay visible here, so they can still be cleared.
            void RenderUnreached()
            {
                unreached.Clear();
                var reachable = new HashSet<string>(StringComparer.Ordinal);
                NextExMenuDetail.CollectEditableParameters(menu, LookupOption, reachable);
                var stale = (session.PageOptions.parameterOverrides ?? new List<VrcParameterOverride>())
                    .Where(o => o != null && o.enabled && !string.IsNullOrWhiteSpace(o.parameterName)
                        && IsFinite(o.value) && !reachable.Contains(o.parameterName))
                    .Select(o => o.parameterName)
                    .Distinct(StringComparer.Ordinal)
                    .ToList();
                unreached.style.display = stale.Count == 0 ? DisplayStyle.None : DisplayStyle.Flex;
                if (stale.Count == 0) return;

                var title = new Label(T("outfits_exmenu_unreached_title"));
                title.AddToClassList("at-next__exmenu-detail-title");
                var note = new Label(T("outfits_exmenu_unreached_note"));
                note.AddToClassList("at-next__conversion-note");
                unreached.Add(title);
                unreached.Add(note);
                foreach (var parameter in stale)
                {
                    string captured = parameter;
                    var row = new VisualElement();
                    row.AddToClassList("at-next__exmenu-unreached-row");
                    var label = new Label(parameter);
                    label.AddToClassList("at-next__exmenu-detail-value");
                    var reset = new ShikiButton(T("outfits_exmenu_detail_reset"), ShikiButtonVariant.Ghost)
                    {
                        name = "next-exmenu-unreached-reset-" + parameter
                    };
                    reset.clicked += () =>
                    {
                        EditOverride(list => NextOutfitsSettings.Reset(list, captured), immediate: true);
                        RefreshAfterOverrideChange();
                    };
                    row.Add(label);
                    row.Add(reset);
                    unreached.Add(row);
                }
            }

            clear.clicked += () =>
            {
                EditOverride(list => list.Clear(), immediate: true);
                RefreshAfterOverrideChange();
            };

            RenderMenu();
            if (!indexOnly)
            {
                livePreview = new NextOutfitPreview(previewCanvas, previewStatus);
                livePreview.Sync(session.Avatar, session.PageOptions, session.PageOptions.parameterOverrides,
                    immediate: true, session.PageOptimization.excludedObjectIds);
                previewCanvas.RegisterCallback<DetachFromPanelEvent>(_ => DisposePreview());
            }
        }

        /// <summary>Height for the left settings column so its bottom edge matches the preview card.
        /// Null (release) in stacked layouts or when the preview has no usable height.</summary>
        internal static float? ResolveColumnHeight(float previewHeight, bool stacked)
        {
            if (stacked || float.IsNaN(previewHeight) || previewHeight <= 0f) return null;
            return previewHeight;
        }

        /// <summary>Writes the height only when it changes, which keeps the layout pass from looping.</summary>
        internal static void ApplyColumnHeight(VisualElement column, float? height)
        {
            if (column == null) return;
            if (!height.HasValue)
            {
                if (column.style.height.keyword != StyleKeyword.Auto) column.style.height = StyleKeyword.Auto;
                return;
            }
            StyleLength current = column.style.height;
            if (current.keyword == StyleKeyword.Undefined && current.value.unit == LengthUnit.Pixel &&
                Mathf.Approximately(current.value.value, height.Value))
                return;
            column.style.height = new Length(height.Value, LengthUnit.Pixel);
        }

        /// <summary>True when the preview has been stacked under the settings column (the column spans the row).</summary>
        internal static bool IsStackedOutfitsLayout(VisualElement split, VisualElement column)
        {
            float splitWidth = split.resolvedStyle.width;
            float columnWidth = column.resolvedStyle.width;
            if (float.IsNaN(splitWidth) || float.IsNaN(columnWidth) || splitWidth <= 0f) return false;
            return columnWidth >= splitWidth - 1f;
        }

        private static bool IsFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
    }

    internal static class NextOutfitsSettings
    {
        internal static void Set(List<VrcParameterOverride> overrides, string parameterName, float value)
        {
            if (overrides == null || string.IsNullOrEmpty(parameterName) || !IsFinite(value)) return;
            var existing = overrides.Find(item => item != null &&
                string.Equals(item.parameterName, parameterName, StringComparison.Ordinal));
            if (existing == null)
            {
                overrides.Add(new VrcParameterOverride
                {
                    parameterName = parameterName,
                    value = value,
                    enabled = true
                });
                return;
            }
            existing.value = value;
            existing.enabled = true;
        }

        internal static void Reset(List<VrcParameterOverride> overrides, string parameterName)
        {
            if (overrides == null || string.IsNullOrEmpty(parameterName)) return;
            overrides.RemoveAll(item => item == null ||
                string.Equals(item.parameterName, parameterName, StringComparison.Ordinal));
        }

        /// <summary>Stores <paramref name="target"/>, or removes the override when it equals the parameter default.</summary>
        internal static void ApplyValue(List<VrcParameterOverride> overrides, VrcToggleOption option, float target)
        {
            if (option == null || overrides == null) return;
            if (Mathf.Abs(target - option.defaultValue) < 1e-4f) Reset(overrides, option.parameterName);
            else Set(overrides, option.parameterName, target);
        }

        /// <summary>Turns a parameter OFF by writing 0 (removing the override when the default is already 0).</summary>
        internal static void TurnOff(List<VrcParameterOverride> overrides, VrcToggleOption option) =>
            ApplyValue(overrides, option, 0f);

        /// <summary>Clamps <paramref name="value"/> to the VRChat range for <paramref name="controlType"/> and applies it.</summary>
        internal static float ApplyPuppetValue(List<VrcParameterOverride> overrides, VrcToggleOption option,
            string controlType, float value)
        {
            float clamped = NextExMenuView.ClampPuppetValue(controlType, value);
            ApplyValue(overrides, option, clamped);
            return clamped;
        }

        internal static bool HasOverride(IEnumerable<VrcParameterOverride> overrides, string parameterName) =>
            TryGetOverrideValue(overrides, parameterName, out _);

        internal static bool TryGetOverrideValue(IEnumerable<VrcParameterOverride> overrides, string parameterName,
            out float value)
        {
            value = 0f;
            if (overrides == null || string.IsNullOrEmpty(parameterName)) return false;
            bool found = false;
            foreach (var item in overrides)
            {
                if (item == null || !item.enabled || !IsFinite(item.value)) continue;
                if (!string.Equals(item.parameterName, parameterName, StringComparison.Ordinal)) continue;
                value = item.value;
                found = true;
            }
            return found;
        }

        /// <summary>A menu node is ON when its parameter currently equals the node's value.</summary>
        internal static bool IsToggleOn(VrcMenuNode node, float current) =>
            IsFinite(current) && Mathf.Abs(current - node.value) < 1e-4f;

        /// <summary>The value a toggle click should write: the node value when turning ON, otherwise 0
        /// (VRChat Expression Menu sets a Toggle's parameter to 0 when turned OFF).</summary>
        internal static float ToggleTarget(VrcMenuNode node, VrcToggleOption option,
            IEnumerable<VrcParameterOverride> overrides)
        {
            float current = ResolveValue(option, overrides);
            return IsToggleOn(node, current) ? 0f : node.value;
        }

        internal static bool HasAnyOverride(IEnumerable<VrcParameterOverride> overrides) =>
            overrides != null && overrides.Any(item => item != null && item.enabled &&
                !string.IsNullOrWhiteSpace(item.parameterName) && IsFinite(item.value));

        internal static float ResolveValue(VrcToggleOption option, IEnumerable<VrcParameterOverride> overrides)
        {
            float value = option?.defaultValue ?? 0f;
            if (overrides != null && option != null)
            {
                foreach (var item in overrides)
                {
                    if (item == null || !item.enabled || !IsFinite(item.value)) continue;
                    if (!string.Equals(item.parameterName, option.parameterName, StringComparison.Ordinal)) continue;
                    value = item.value;
                }
            }
            return IsFinite(value) ? value : 0f;
        }

        internal static void Range(VrcToggleOption option, float current, out float minimum, out float maximum,
            out float step)
        {
            if (option != null && option.valueType == VrcToggleValueType.Bool)
            {
                minimum = 0f;
                maximum = 1f;
                step = 1f;
                return;
            }
            if (option != null && option.valueType == VrcToggleValueType.Int)
            {
                minimum = 0f;
                maximum = 255f;
                foreach (var choice in option.menuChoices ?? Enumerable.Empty<VrcToggleMenuChoice>())
                {
                    if (!IsFinite(choice.value)) continue;
                    minimum = Mathf.Min(minimum, Mathf.Floor(choice.value));
                    maximum = Mathf.Max(maximum, Mathf.Ceil(choice.value));
                }
                minimum = Mathf.Min(minimum, Mathf.Floor(current));
                maximum = Mathf.Max(maximum, Mathf.Ceil(current));
                if (maximum <= minimum) maximum = minimum + 1f;
                step = 1f;
                return;
            }
            minimum = 0f;
            maximum = 1f;
            foreach (var choice in option?.menuChoices ?? Enumerable.Empty<VrcToggleMenuChoice>())
            {
                if (!IsFinite(choice.value)) continue;
                minimum = Mathf.Min(minimum, choice.value);
                maximum = Mathf.Max(maximum, choice.value);
            }
            if (IsFinite(current))
            {
                minimum = Mathf.Min(minimum, current);
                maximum = Mathf.Max(maximum, current);
            }
            if (maximum - minimum < 1e-4f) maximum = minimum + 1f;
            step = 0.01f;
        }

        internal static void SetControlValue(VisualElement control, VrcToggleOption option, float value)
        {
            if (control is ShikiSwitch toggle)
            {
                toggle.SetValueWithoutNotify(value >= 0.5f);
                return;
            }
            if (control is ShikiSlider slider)
            {
                slider.SetValueWithoutNotify(option != null && option.valueType == VrcToggleValueType.Int
                    ? Mathf.Round(value) : value);
            }
        }

        internal static List<NextOutfitGroup> Group(IEnumerable<VrcToggleOption> options)
        {
            var groups = new Dictionary<string, NextOutfitGroup>(StringComparer.Ordinal);
            foreach (var option in (options ?? Enumerable.Empty<VrcToggleOption>())
                .Where(item => item != null && !string.IsNullOrWhiteSpace(item.parameterName))
                .OrderBy(item => item.menuPath ?? string.Empty, StringComparer.Ordinal)
                .ThenBy(item => item.displayName ?? item.parameterName, StringComparer.Ordinal))
            {
                string path = ParentPath(option.menuPath);
                if (!groups.TryGetValue(path, out var group))
                {
                    group = new NextOutfitGroup { Path = path };
                    groups.Add(path, group);
                }
                group.Options.Add(option);
            }
            return groups.Values
                .OrderBy(group => group.Path.Length == 0 ? 0 : 1)
                .ThenBy(group => group.Path, StringComparer.Ordinal)
                .ToList();
        }

        internal static string TypeName(VrcToggleValueType type) => type switch
        {
            VrcToggleValueType.Int => "int",
            VrcToggleValueType.Float => "float",
            _ => "bool"
        };

        internal static string FormatValue(float value, VrcToggleValueType type)
        {
            if (!IsFinite(value)) return "0";
            if (type == VrcToggleValueType.Bool) return value >= 0.5f ? "ON" : "OFF";
            if (type == VrcToggleValueType.Int) return Mathf.RoundToInt(value).ToString(CultureInfo.InvariantCulture);
            return value.ToString("0.###", CultureInfo.InvariantCulture);
        }

        private static string ParentPath(string menuPath)
        {
            if (string.IsNullOrEmpty(menuPath)) return string.Empty;
            int slash = menuPath.LastIndexOf('/');
            return slash <= 0 ? string.Empty : menuPath.Substring(0, slash);
        }

        private static bool IsFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
    }

    internal sealed class NextOutfitGroup
    {
        internal string Path;
        internal readonly List<VrcToggleOption> Options = new List<VrcToggleOption>();
    }
}
