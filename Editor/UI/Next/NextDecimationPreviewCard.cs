using System;
using SHIKI.UI;
using UnityEngine.UIElements;

namespace AvatarTransmute
{
    /// <summary>Live result card for the decimation preview. Rows keep renderer names untranslated.</summary>
    internal sealed class NextDecimationPreviewCard : ShikiCard
    {
        private readonly NextDecimationPreviewController controller;
        private readonly Label status;
        private readonly Label summary;
        private readonly Label renderers;
        private readonly ScrollView rows;
        private readonly Action onChanged;

        internal NextDecimationPreviewCard(NextDecimationPreviewController controller)
            : base(NextUi.T("reduce_preview_actual_title"), NextUi.T("reduce_preview_actual_desc"))
        {
            this.controller = controller;
            AddToClassList("at-next__previous");
            status = new Label();
            status.AddToClassList("at-next__conversion-note");
            Body.Add(status);
            summary = new Label();
            summary.AddToClassList("at-next__limit-value");
            Body.Add(summary);
            renderers = new Label();
            renderers.AddToClassList("at-next__conversion-note");
            Body.Add(renderers);
            rows = new ScrollView();
            rows.style.maxHeight = 220f;
            Body.Add(rows);
            onChanged = Refresh;
            controller.Changed += onChanged;
            RegisterCallback<DetachFromPanelEvent>(_ => controller.Changed -= onChanged);
            Refresh();
        }

        private void Refresh()
        {
            if (controller == null) return;
            status.text = controller.StatusText;
            if (controller.HasResult)
            {
                summary.text = NextUi.F("reduce_preview_counts",
                    controller.TotalBefore, controller.TotalAfter);
                renderers.text = NextUi.F("reduce_preview_renderers",
                    controller.ChangedCount, controller.IncludedCount);
            }
            else
            {
                summary.text = string.Empty;
                renderers.text = string.Empty;
            }

            rows.Clear();
            foreach (var row in controller.Rows)
            {
                var label = new Label(NextUi.F("reduce_preview_row", row.Name, row.Before, row.After));
                label.AddToClassList("at-next__conversion-note");
                rows.Add(label);
            }
            rows.style.display = controller.Rows.Count > 0 ? DisplayStyle.Flex : DisplayStyle.None;
        }
    }
}
