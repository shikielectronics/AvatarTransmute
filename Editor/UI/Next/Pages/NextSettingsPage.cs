using System;
using SHIKI.UI;
using UnityEngine.UIElements;
using static AvatarTransmute.NextUi;

namespace AvatarTransmute
{
    /// <summary>
    /// Sidebar settings at the bottom of the Next UI: display options.
    /// </summary>
    internal static class NextSettingsPage
    {
        internal static void Build(VisualElement content, AvatarTransmuteSession session, Action onChanged)
        {
            Heading(content, T("settings"), T("settings_desc"));
            BuildMotionCard(content);
        }

        private static void BuildMotionCard(VisualElement content)
        {
            var card = new ShikiCard(T("settings_motion"), T("settings_motion_desc")) { name = "next-settings-motion" };
            var row = new ShikiFormRow(T("settings_reduce_motion"), T("settings_reduce_motion_desc"));
            var toggle = new ShikiSwitch { name = "next-reduce-motion" };
            toggle.SetValueWithoutNotify(ShikiSettings.ReduceMotion);
            toggle.RegisterValueChangedCallback(change => ShikiSettings.ReduceMotion = change.newValue);
            // Keep the switch in step when the setting changes elsewhere (for example the gallery).
            Action<bool> follow = value => toggle.SetValueWithoutNotify(value);
            toggle.RegisterCallback<AttachToPanelEvent>(_ =>
            {
                ShikiSettings.ReduceMotionChanged -= follow;
                ShikiSettings.ReduceMotionChanged += follow;
                toggle.SetValueWithoutNotify(ShikiSettings.ReduceMotion);
            });
            toggle.RegisterCallback<DetachFromPanelEvent>(_ => ShikiSettings.ReduceMotionChanged -= follow);
            row.Control = toggle;
            card.Body.Add(row);
            content.Add(card);
        }
    }
}
