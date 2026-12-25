using System;
using SHIKI.UI;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using static AvatarTransmute.NextUi;

namespace AvatarTransmute
{
    internal static class NextMaFinalizeUi
    {
        internal const string ButtonClass = "at-next__ma-finalize-button";
        internal const string ErrorClass = "at-next__ma-finalize-error";
        internal static Action<VisualElement, Action> FinalizeDispatcher;

        internal static bool HasModularAvatar(GameObject avatar, VrmExportOptions options)
        {
            if (ModularAvatarOutfits.HasAnySetting(options)) return true;
            if (!avatar) return false;
            if (ModularAvatarBake.HasModularAvatarComponents(avatar)) return true;
            return ModularAvatarOutfits.Discover(avatar).Count > 0;
        }

        internal static bool NeedsFinalize(GameObject avatar, VrmExportOptions options)
        {
            if (!HasModularAvatar(avatar, options)) return false;
            if (ModularAvatarOutfits.HasAnySetting(options)) return true;
            if (ModularAvatarBake.HasComponents(avatar)) return true;
            return ModularAvatarOutfits.Discover(avatar).Count > 0;
        }

        internal static bool WillAutoApply(GameObject avatar, VrmExportOptions options)
        {
            if (!NeedsFinalize(avatar, options)) return false;
            return AvatarOptimizationMethodAdapter.ShouldApplyExternalNdmf(
                options.optimizationMethod,
                HasModularAvatar(avatar, options),
                ModularAvatarBake.HasMeshiaComponents(avatar),
                ModularAvatarBake.HasAvatarOptimizerComponents(avatar),
                options.autoBakeModularAvatar);
        }

        internal static bool IsFinalizeFinding(string code) =>
            code == "BUILD_PROCESSOR" || code == "AUTO_PHYSICS_BAKE_REQUIRED" ||
            code == "OUTFIT_NDMF_REQUIRED" || code == "NDMF_BAKE_REQUIRED" ||
            code == "CUSTOM_EXPRESSION_MA_UNPROCESSED" ||
            code == "MESHIA_BUILD_PROCESSOR" || code == "AAO_BUILD_PROCESSOR";

        internal static bool IsShowingProgress(AvatarTransmuteSession session) =>
            session != null && (session.FinalizeCopyRunning || session.FinalizeCopyPending);

        internal static ShikiButton CreateButton(AvatarTransmuteSession session, Action runFinalize, Action onFinished,
            string name, ShikiButtonVariant variant = ShikiButtonVariant.Secondary,
            ShikiButtonSize size = ShikiButtonSize.Md)
        {
            ShikiButton button = null;
            button = new ShikiButton(T("ma_finalize_outfits"), variant, size, onClick: () =>
            {
                if (session == null || session.FinalizeCopyRunning || session.FinalizeCopyPending) return;
                if (!session.ReserveFinalizeCopy()) return;
                void Execute()
                {
                    if (!session.FinalizeCopyPending) return;
                    var target = session.FinalizeCopyTarget;
                    if (target == null || session.Avatar != target)
                    {
                        session.CancelFinalizeCopyReservation();
                        onFinished?.Invoke();
                        return;
                    }
                    session.ExecuteReservedFinalizeCopy(runFinalize, onFinished);
                }
                if (FinalizeDispatcher != null) FinalizeDispatcher(button, Execute);
                else if (button.panel != null) button.schedule.Execute(Execute).StartingIn(48);
                else EditorApplication.delayCall += Execute;
            });
            if (!string.IsNullOrEmpty(name)) button.name = name;
            button.AddToClassList(ButtonClass);

            void Sync()
            {
                bool running = IsShowingProgress(session);
                button.Loading = running;
                button.text = running ? T("ma_finalize_in_progress") : T("ma_finalize_outfits");
                button.SetEnabled(!running);
            }

            Sync();
            if (session == null) return button;
            session.FinalizeCopyStateChanged += Sync;
            button.RegisterCallback<DetachFromPanelEvent>(_ =>
            {
                session.FinalizeCopyStateChanged -= Sync;
                if (!session.FinalizeCopyRunning && session.FinalizeCopyPending)
                    session.CancelFinalizeCopyReservation();
            });
            return button;
        }

        internal static Label CreateFailureList(AvatarTransmuteSession session, string name)
        {
            var label = NextUi.Text("", ErrorClass);
            label.name = name;
            label.style.display = DisplayStyle.None;
            label.style.whiteSpace = WhiteSpace.Normal;
            void Sync()
            {
                var failures = session?.FinalizeCopyFailures;
                bool show = failures != null && failures.Count > 0;
                label.text = show ? string.Join("\n", failures) : "";
                label.style.display = show ? DisplayStyle.Flex : DisplayStyle.None;
            }
            Sync();
            if (session == null) return label;
            session.FinalizeCopyStateChanged += Sync;
            label.RegisterCallback<DetachFromPanelEvent>(_ => session.FinalizeCopyStateChanged -= Sync);
            return label;
        }

        internal static Label CreateReferenceIssueList(AvatarTransmuteSession session, string name)
        {
            var label = NextUi.Text("", "at-next__ma-outfit-warning");
            label.name = name;
            label.style.display = DisplayStyle.None;
            label.style.whiteSpace = WhiteSpace.Normal;
            void Sync()
            {
                var issues = session?.ReferenceRemapIssues;
                bool show = issues != null && issues.Count > 0;
                label.text = show ? string.Join("\n", issues) : "";
                label.style.display = show ? DisplayStyle.Flex : DisplayStyle.None;
            }
            Sync();
            if (session == null) return label;
            session.FinalizeCopyStateChanged += Sync;
            label.RegisterCallback<DetachFromPanelEvent>(_ => session.FinalizeCopyStateChanged -= Sync);
            return label;
        }

        internal static Label CreateErrorLabel(AvatarTransmuteSession session, string name)
        {
            var label = NextUi.Text("", ErrorClass);
            if (!string.IsNullOrEmpty(name)) label.name = name;
            label.style.display = DisplayStyle.None;

            void Sync()
            {
                string error = session?.FinalizeCopyError;
                bool show = !string.IsNullOrEmpty(error);
                label.text = show ? Localizer.Format("ui.next.ma_finalize_failed", error) : "";
                label.style.display = show ? DisplayStyle.Flex : DisplayStyle.None;
            }

            Sync();
            if (session == null) return label;
            session.FinalizeCopyStateChanged += Sync;
            label.RegisterCallback<DetachFromPanelEvent>(_ => session.FinalizeCopyStateChanged -= Sync);
            return label;
        }

        internal static ShikiAlert CreateSuccessBanner(AvatarTransmuteSession session,
            string name = "next-ma-finalize-success")
        {
            var alert = new ShikiAlert(ShikiAlertVariant.Success, T("ma_finalize_switched_title"), null)
            {
                name = name
            };
            alert.AddToClassList("at-next__ma-finalize-success");

            void Sync()
            {
                string notice = session?.FinalizeCopyNotice;
                bool show = !string.IsNullOrEmpty(notice);
                alert.Message = show ? notice : "";
                alert.style.display = show ? DisplayStyle.Flex : DisplayStyle.None;
            }

            Sync();
            if (session == null) return alert;
            session.FinalizeCopyStateChanged += Sync;
            alert.RegisterCallback<DetachFromPanelEvent>(_ => session.FinalizeCopyStateChanged -= Sync);
            return alert;
        }

        internal static VisualElement BuildGuidance(AvatarTransmuteSession session, string requiredKey,
            string optionalKey, string name, Action runFinalize, Action onFinished, string buttonName,
            ShikiButtonSize buttonSize = ShikiButtonSize.Sm)
        {
            if (session == null || !NeedsFinalize(session.Avatar, session.PageOptions)) return null;
            bool auto = WillAutoApply(session.Avatar, session.PageOptions);
            var button = CreateButton(session, runFinalize, onFinished, buttonName,
                auto ? ShikiButtonVariant.Secondary : ShikiButtonVariant.Primary, buttonSize);
            var alert = new ShikiAlert(auto ? ShikiAlertVariant.Info : ShikiAlertVariant.Warning,
                T(auto && !string.IsNullOrEmpty(optionalKey) ? optionalKey : requiredKey), null, button)
            {
                name = name
            };
            alert.AddToClassList("at-next__finalize-alert");
            var host = new VisualElement();
            host.AddToClassList("at-next__ma-finalize-notice");
            host.Add(alert);
            host.Add(CreateErrorLabel(session, name + "-error"));
            return host;
        }
    }
}
