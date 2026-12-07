using System;
using SHIKI.UI;
using UnityEngine.UIElements;
using static AvatarTransmute.NextUi;

namespace AvatarTransmute
{
    internal static class NextConversionUi
    {
        internal static ShikiCard Surface()
        {
            var card = new ShikiCard(null);
            card.Header.style.display = DisplayStyle.None;
            card.AddToClassList("at-next__conversion-card");
            return card;
        }

        internal static ShikiFormRow Row(string key, VisualElement control = null, string description = null,
            bool advanced = false)
        {
            var row = new ShikiFormRow(T(key), description == null ? null : T(description),
                advanced ? T("advanced") : null, control);
            if (control != null)
            {
                row.name = PaletteRowName(key);
                row.userData = key;
                row.AddToClassList("at-next__palette-setting");
            }
            if (advanced) row.AddToClassList("at-next__advanced");
            return row;
        }

        /// <summary>Width below which a settings + preview page stacks instead of sitting side by side.</summary>
        internal const float PreviewPageStackWidth = 820f;

        /// <summary>
        /// Attaches the Reduce-page layout (the reference) to a settings column and a preview pane:
        /// side by side from 820px, stacked below. Before the first layout pass the desktop layout is applied,
        /// so the height is set immediately; the GeometryChangedEvent then keeps it in step with the window.
        /// </summary>
        internal static void AttachPreviewPageLayout(VisualElement page, VisualElement layout,
            VisualElement settings, VisualElement pane)
        {
            ApplyPreviewPageLayout(page, layout, settings, pane, PreviewPageStackWidth);
            layout.RegisterCallback<GeometryChangedEvent>(evt =>
                ApplyPreviewPageLayout(page, layout, settings, pane, evt.newRect.width));
        }

        internal static void ApplyPreviewPageLayout(VisualElement page, VisualElement layout,
            VisualElement settings, VisualElement pane, float width)
        {
            bool stack = width < PreviewPageStackWidth;
            layout.style.flexDirection = stack ? FlexDirection.Column : FlexDirection.Row;
            settings.style.width = Length.Percent(stack ? 100f : 48f);
            settings.style.flexGrow = 0f;
            if (pane == null) return;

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
                var height = new Length(NextOptimizationPreview.ResolveOptimizationPageHeight(page), LengthUnit.Pixel);
                settings.style.height = height;
                pane.style.width = StyleKeyword.Auto;
                pane.style.height = height;
                layout.style.height = height;
            }
        }

        internal static string PaletteRowName(string key) => "next-palette-row-" + key;

        internal static ShikiSwitch Toggle(string name, bool value, Action<bool> edit)
        {
            var control = new ShikiSwitch { name = name };
            control.AddToClassList("at-next__conversion-switch");
            control.SetValueWithoutNotify(value);
            control.RegisterValueChangedCallback(evt => edit(evt.newValue));
            return control;
        }

        internal static ShikiTextField Field(string name, string value, Action<string> edit, string placeholder = null)
        {
            var field = new ShikiTextField(placeholder) { name = name };
            field.SetValueWithoutNotify(value);
            field.RegisterValueChangedCallback(evt => edit(evt.newValue));
            return field;
        }

        internal static ShikiSlider Slider(float min, float max, float step, float value, Action<float> edit)
        {
            var slider = new ShikiSlider(min, max, step, value);
            slider.RegisterValueChangedCallback(evt => edit(evt.newValue));
            return slider;
        }

        internal static bool Matches(string query, params string[] values) => string.IsNullOrWhiteSpace(query) ||
            Array.Exists(values, value => value?.IndexOf(query.Trim(), StringComparison.OrdinalIgnoreCase) >= 0);

        internal static ShikiSearchField Search(string key, VisualElement parent, Action<string> filter)
        {
            var search = new ShikiSearchField(T(key), T("page_clear_search"));
            search.AddToClassList("at-next__conversion-search");
            search.RegisterValueChangedCallback(evt => filter(evt.newValue));
            parent.Add(search);
            return search;
        }

        internal static VisualElement TableRow(string kind, bool header, params VisualElement[] cells)
        {
            var row = Box("at-next__data-row");
            row.AddToClassList("at-next__data-row--" + kind);
            if (header) row.AddToClassList("at-next__data-row--header");
            for (int i = 0; i < cells.Length; i++)
            {
                var slot = Box("at-next__data-cell");
                slot.AddToClassList("at-next__data-cell--" + i);
                slot.Add(cells[i]);
                row.Add(slot);
            }
            return row;
        }

        internal static VisualElement Cell(string name, string detail)
        {
            var cell = Box("at-next__data-label");
            cell.Add(Text(name, "at-next__data-name"));
            if (!string.IsNullOrEmpty(detail)) cell.Add(Text(detail, "at-next__data-detail"));
            return cell;
        }

        internal static void ShowNotes(VisualElement parent, Finding[] findings)
        {
            foreach (var finding in findings)
            {
                var note = Text(FindingTitle(finding), "at-next__conversion-note");
                note.tooltip = finding.message;
                note.pickingMode = PickingMode.Position;
                parent.Add(note);
            }
        }
    }
}
