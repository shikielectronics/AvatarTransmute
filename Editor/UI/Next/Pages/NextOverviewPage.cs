using System;
using System.Linq;
using SHIKI.UI;
using SHIKI.UI.Icons;
using UnityEngine;
using UnityEngine.UIElements;
using static AvatarTransmute.NextUi;

namespace AvatarTransmute
{
    internal static class NextOverviewPage
    {
        internal static void Build(VisualElement root, AvatarTransmuteSession session, NextAvatarSnapshot avatar,
            ExportResult lastOutput, Action validate, Action<NextPage> navigate, Action chooseAvatar, Action openHumanoid,
            Action openNdmf, Action createFinalCopy)
        {
            string eligibility = session.EligibilityKey;
            var report = session.LastValidation;
            var steps = Box("at-next__steps");
            bool exported = lastOutput != null && !lastOutput.report.HasErrors;
            int current = eligibility != null ? 1 : exported ? 3 : 2;
            steps.Add(Step(1, "choose_avatar", current, chooseAvatar));
            steps.Add(Step(2, "review", current, null));
            var exportStep = Step(3, "export_step", current, () => navigate(NextPage.Export));
            exportStep.AddToClassList("at-next__step--last");
            steps.Add(exportStep);
            root.Add(steps);
            Heading(root, T("overview_title"), T("overview_desc"), T("overview_desc_safety"));
            root.Add(NextMaFinalizeUi.CreateSuccessBanner(session));
            root.Add(NextMaFinalizeUi.CreateFailureList(session, "next-overview-finalize-failures"));
            root.Add(NextMaFinalizeUi.CreateReferenceIssueList(session, "next-overview-finalize-reference-issues"));

            if (eligibility != null)
            {
                var eligibilityAlert = new ShikiAlert(session.Avatar ? ShikiAlertVariant.Warning : ShikiAlertVariant.Info,
                    Localizer.Get(eligibility), null, Button("choose_avatar", chooseAvatar)) { name = "next-eligibility" };
                // Guide for "no avatar selected" only; the page is rebuilt on selection, which drops the beam.
                if (!session.Avatar)
                {
                    var guideBeam = ShikiBorderBeam.Toggle(eligibilityAlert, true, ShikiBeamPreset.Card);
                    guideBeam.FollowHostBorder = true;
                }
                root.Add(eligibilityAlert);
                return;
            }

            var choices = new[] { T("optimization_method_ado"), T("optimization_method_other") };
            var currentMethod = AvatarOptimizationMethodAdapter.Normalize(session.PageOptimization.optimizationMethod);
            int methodIndex = currentMethod == AvatarOptimizationMethod.StandaloneAdo ? 0 : 1;
            var methodCard = new ShikiCard(T("group_optimize"), T("safety_note"));
            methodCard.AddToClassList("at-next__method");
            var methodSelect = new ShikiSelect(choices, methodIndex)
            {
                name = "next-optimization-method"
            };
            ShikiAlert standaloneAlert = null;
            methodSelect.RegisterValueChangedCallback(evt =>
            {
                if (evt.newValue < 0 || evt.newValue > 1) return;
                var selected = evt.newValue == 0
                    ? AvatarOptimizationMethod.StandaloneAdo
                    : currentMethod == AvatarOptimizationMethod.StandaloneAdo
                        ? AvatarOptimizationMethod.Legacy
                        : currentMethod;
                currentMethod = selected;
                session.EditPageOptimization(T("group_optimize"), o => o.optimizationMethod = selected);
                session.EditPageSettings(T("group_optimize"), o => o.optimizationMethod = selected);
                session.InvalidatePreviewValidation();
                if (standaloneAlert != null)
                    standaloneAlert.style.display = selected == AvatarOptimizationMethod.StandaloneAdo && avatar.PendingNdmf
                        ? DisplayStyle.Flex : DisplayStyle.None;
            });
            methodCard.Body.Add(methodSelect);
            methodCard.Body.Add(Text(T("optimization_method_other_note"), "at-next__conversion-note"));
            root.Add(methodCard);
            bool hasModularAvatar = NextMaFinalizeUi.HasModularAvatar(session.Avatar, session.PageOptions);
            if (avatar.PendingNdmf)
            {
                var alertActions = Box("at-next__alert-actions");
                ShikiButton createFinalCopyButton;
                if (hasModularAvatar)
                {
                    createFinalCopyButton = NextMaFinalizeUi.CreateButton(session, createFinalCopy, null,
                        "next-create-final-copy", ShikiButtonVariant.Primary);
                }
                else
                {
                    createFinalCopyButton = new ShikiButton(T("create_final_copy"), ShikiButtonVariant.Primary,
                        onClick: createFinalCopy) { name = "next-create-final-copy" };
                }
                alertActions.Add(createFinalCopyButton);
                var chooseCopyButton = Button("choose_avatar", chooseAvatar);
                chooseCopyButton.AddToClassList("at-next__alert-action--offset");
                alertActions.Add(chooseCopyButton);
                standaloneAlert = new ShikiAlert(ShikiAlertVariant.Warning,
                    Localizer.Get("ui.window.preview_requires_final_copy"), null,
                    alertActions) { name = "next-standalone-copy-required" };
                standaloneAlert.AddToClassList("at-next__finalize-alert");
                standaloneAlert.style.display = currentMethod == AvatarOptimizationMethod.StandaloneAdo
                    ? DisplayStyle.Flex : DisplayStyle.None;
                root.Add(standaloneAlert);
                root.Add(NextMaFinalizeUi.CreateErrorLabel(session, "next-standalone-copy-required-error"));
            }

            var columns = Box("at-next__overview-grid");
            var checks = new ShikiCard(T("preflight"));
            checks.AddToClassList("at-next__checks");
            checks.HeaderActions.Add(Button("recheck", validate, ShikiButtonVariant.Ghost, "play"));

            var bodyFindings = report?.findings.Where(f => f != null && IsHumanoidFinding(f.code)).ToArray();
            var bodyStatus = BodyStatus(avatar, report);
            string bodyDetail = !avatar.Humanoid ? T("humanoid_missing")
                : avatar.RearFacingFoot ? T("lower_back")
                : avatar.FeetMeasured ? T("lower_forward") : T("lower_unknown");
            if (bodyFindings?.Length > 0)
                bodyDetail = FindingTitle(bodyFindings[0]);
            var bodyRow = CheckRow(bodyStatus,
                F("humanoid_count", avatar.HumanoidBones, (int)HumanBodyBones.LastBone), bodyDetail, "details", openHumanoid,
                showAction: bodyStatus != ShikiStatus.Ok);
            bodyRow.AddToClassList("at-next__check--first");
            checks.Body.Add(bodyRow);

            if (avatar.HasModularAvatar || avatar.PendingNdmf)
            {
                var ndmfStatus = NdmfStatus(avatar, report);
                bool failed = ndmfStatus == ShikiStatus.Error;
                VisualElement ndmfFinalize = null;
                if (avatar.PendingNdmf && hasModularAvatar)
                {
                    ndmfFinalize = NextMaFinalizeUi.CreateButton(session, createFinalCopy, null,
                        "next-overview-ndmf-finalize", ShikiButtonVariant.Secondary, ShikiButtonSize.Sm);
                }
                checks.Body.Add(CheckRow(ndmfStatus,
                    T(avatar.HasModularAvatar ? "modular_avatar" : "ndmf"),
                    T(failed ? "ndmf_failed" : avatar.AutoNdmf ? "ndmf_auto" : "ndmf_manual"),
                    "details", failed ? (Action)(() => navigate(NextPage.Report)) : openNdmf,
                    showAction: failed || !avatar.AutoNdmf, extraAction: ndmfFinalize));
            }

            if (!avatar.ExpressionsMeasured)
            {
                checks.Body.Add(CheckRow(ShikiStatus.Warning, T("optimization_preview_loading"),
                    T("desc_expressions"), "fix", () => navigate(NextPage.Expressions), showAction: true));
            }
            else
            {
                bool partial = avatar.AssignedPresets < avatar.TotalPresets;
                var expressionStatus = ExpressionStatus(avatar, report);
                checks.Body.Add(CheckRow(expressionStatus,
                    F("expression_count", avatar.AssignedPresets, avatar.TotalPresets),
                    T(partial ? "expression_partial" : "expression_complete"), "fix",
                    () => navigate(NextPage.Expressions), showAction: expressionStatus != ShikiStatus.Ok));
            }

            if (report != null && (report.physBones > 0 || report.findings.Exists(f => f != null && IsPhysicsFinding(f))))
            {
                var springFindings = report.findings.Where(f => f != null && IsPhysicsFinding(f)).ToArray();
                int approximated = report.findings.Count(f => f != null && f.code == "SPRING_IMMOBILE_APPROXIMATION");
                var firstError = springFindings.FirstOrDefault(f => f.severity == Severity.Error);
                var firstNote = firstError ?? springFindings.FirstOrDefault(f => f.severity == Severity.Warning);
                string springDetail = firstError != null ? FindingTitle(firstError)
                    : approximated > 0 ? F("spring_approx_chains", approximated)
                    : firstNote != null ? FindingTitle(firstNote)
                    : T(avatar.ConvertSprings ? "spring_checked" : "spring_disabled");
                checks.Body.Add(CheckRow(FindingsStatus(report, NextPage.Physics),
                    F(avatar.ConvertSprings ? "spring_convert_count" : "spring_count", report.physBones),
                    springDetail, "details",
                    () => navigate(NextPage.Physics), showAction: approximated > 0 || firstNote != null));
            }

            bool missing = avatar.NeedsAuthor || avatar.NeedsTitle;
            var metaStatus = MetaStatus(avatar, report);
            string metaTitle = avatar.NeedsAuthor ? T("author_missing") : avatar.NeedsTitle ? T("title_missing") : T("meta");
            if (avatar.NeedsAuthor && avatar.NeedsTitle) metaTitle = T("meta_missing");
            var metaFinding = report?.findings.FirstOrDefault(f => f != null && f.severity == Severity.Error &&
                FindingPage(f.code) == NextPage.Meta);
            string metaDetail = missing ? T("meta_required") : metaFinding != null
                ? FindingTitle(metaFinding) : T("meta_checked");
            checks.Body.Add(CheckRow(metaStatus, metaTitle, metaDetail, missing ? "enter" : "details",
                () => navigate(NextPage.Meta), showAction: metaStatus != ShikiStatus.Ok));

            var estimate = new ShikiCard(T("estimate"));
            estimate.AddToClassList("at-next__estimate");
            estimate.HeaderActions.Add(new ShikiBadge(VersionName(session.OutputVersion)));
            var stats = Box("at-next__stats");
            stats.AddToClassList("at-next__stats--grid");
            // The values are measured on the active source mesh renderers.
            bool vrm0 = session.OutputVersion == VrmSpecVersion.Vrm0;
            string triangleLimit = !session.IsCluster ? T("unlimited")
                : vrm0 ? F("display_limit_suffix", ClusterPreset.DisplayMaxTrianglesVrm0Highest)
                    : F("limit_suffix", ClusterPreset.MaxTrianglesVrm1);
            string materialLimit = !session.IsCluster ? null
                : vrm0 ? F("display_limit_suffix", ClusterPreset.DisplayMaxMaterialsVrm0Highest)
                    : F("limit_suffix", ClusterPreset.MaxMaterialsVrm1);
            string subMeshLimit = session.IsCluster && !vrm0
                ? F("limit_suffix", ClusterPreset.MaxSubMeshesVrm1) : null;
            Stat(stats, "triangles", avatar.Triangles.ToString("N0"), triangleLimit);
            Stat(stats, "material_count", avatar.Materials.ToString("N0"), materialLimit);
            Stat(stats, "submesh_count", avatar.SubMeshes.ToString("N0"), subMeshLimit);
            Stat(stats, "renderer_count", avatar.Renderers.ToString("N0"));
            estimate.Body.Add(stats);
            if (avatar.HasLilToon) estimate.Body.Add(new ShikiAlert(ShikiAlertVariant.Info,
                T(avatar.ForceMToon ? "liltoon_alert" : "liltoon_unlit"), null));
            columns.Add(checks);
            columns.Add(estimate);
            root.Add(columns);
        }

        internal static ShikiStatus BodyStatus(NextAvatarSnapshot avatar, AvatarReport report) =>
            !avatar.Humanoid || report?.findings.Any(f => f != null && IsHumanoidFinding(f.code) &&
                f.severity == Severity.Error) == true ? ShikiStatus.Error
                : avatar.RearFacingFoot || !avatar.FeetMeasured ? ShikiStatus.Warning : ShikiStatus.Ok;

        internal static ShikiStatus NdmfStatus(NextAvatarSnapshot avatar, AvatarReport report) =>
            FindingsStatus(report, NextPage.Overview, !avatar.AutoNdmf);

        internal static ShikiStatus ExpressionStatus(NextAvatarSnapshot avatar, AvatarReport report) =>
            FindingsStatus(report, NextPage.Expressions, avatar.AssignedPresets < avatar.TotalPresets);

        internal static ShikiStatus MetaStatus(NextAvatarSnapshot avatar, AvatarReport report) =>
            avatar.NeedsAuthor || avatar.NeedsTitle ? ShikiStatus.Error : FindingsStatus(report, NextPage.Meta);

        private static Button Step(int number, string key, int current, Action onClick)
        {
            var step = new Button(onClick);
            step.AddToClassList("at-next__step");
            step.focusable = onClick != null;
            step.EnableInClassList("at-next__step--current", number == current);
            step.EnableInClassList("at-next__step--done", number < current);
            var badge = Box("at-next__step-number");
            if (number < current) badge.Add(new SvgIcon("check") { Size = 12f });
            else badge.Add(Text(number.ToString(), "at-next__step-digit"));
            step.Add(badge);
            step.Add(Text(T(key), "at-next__step-label"));
            // Only the current step carries the beam, so exactly one is visible at a time.
            if (number == current)
            {
                var beam = ShikiBorderBeam.Toggle(step, true, ShikiBeamPreset.Card);
                beam.Size = 120f;
            }
            return step;
        }

        private static VisualElement CheckRow(ShikiStatus status, string title, string detail, string actionKey,
            Action onClick, bool showAction, VisualElement extraAction = null)
        {
            var row = Box("at-next__check");
            var badge = Box("at-next__check-icon");
            badge.AddToClassList("at-next__check-icon--" + status.ToString().ToLowerInvariant());
            badge.Add(new SvgIcon(status == ShikiStatus.Error ? "x"
                : status == ShikiStatus.Warning ? "alert-triangle" : "check") { Size = 13f });
            row.Add(badge);
            var text = showAction ? new VisualElement() : new Button(onClick);
            text.AddToClassList("at-next__check-text");
            if (!showAction) text.AddToClassList("at-next__check-button");
            text.Add(Text(title));
            text.Add(Text(detail, "at-next__caption"));
            row.Add(text);
            if (showAction || extraAction != null)
            {
                var actions = Box("at-next__check-actions");
                if (showAction)
                {
                    var action = Button(actionKey, onClick);
                    action.AddToClassList("at-next__check-action");
                    actions.Add(action);
                }
                if (extraAction != null)
                {
                    extraAction.AddToClassList("at-next__check-action");
                    actions.Add(extraAction);
                }
                row.Add(actions);
            }
            return row;
        }
    }
}

