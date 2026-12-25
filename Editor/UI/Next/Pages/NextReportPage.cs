using System;
using System.Collections.Generic;
using System.Linq;
using SHIKI.UI;
using UnityEngine.UIElements;
using static AvatarTransmute.NextUi;

namespace AvatarTransmute
{
    internal sealed class NextReportPage
    {
        private const int PageSize = 50;
        private readonly HashSet<Severity> visible = new HashSet<Severity> { Severity.Error, Severity.Warning };
        private string search = string.Empty;
        private int pageIndex;

        internal void Build(VisualElement root, AvatarTransmuteSession session, Action<NextPage> navigate,
            Action<NextPage> openAdvancedPage)
        {
            Heading(root, T("report"), T("desc_report"));
            root.Add(NextMaFinalizeUi.CreateSuccessBanner(session));
            var card = new ShikiCard(string.Empty);
            card.Header.style.display = DisplayStyle.None;
            card.AddToClassList("at-next__report");
            var toolbar = Box("at-next__toolbar");
            card.Body.Add(toolbar);
            var field = new ShikiSearchField(T("search"), T("clear_search"));
            field.AddToClassList("at-next__search");
            field.SetValueWithoutNotify(search);
            toolbar.Add(field);
            var filters = Box("at-next__filters");
            toolbar.Add(filters);
            var save = Button("save_json", session.SavePreviewReport, ShikiButtonVariant.Ghost);
            save.AddToClassList("at-next__save-json");
            save.SetEnabled(session.Report != null);
            toolbar.Add(save);
            card.Body.Add(NextMaFinalizeUi.CreateErrorLabel(session, "next-report-finalize-error"));
            var list = Box("at-next__findings");
            card.Body.Add(list);
            var findings = session.Report?.findings.Where(f => f != null).OrderByDescending(f => f.severity).ToArray()
                ?? Array.Empty<Finding>();
            AddFilter(Severity.Error, "error_count");
            AddFilter(Severity.Warning, "warning_count");
            AddFilter(Severity.Info, "info_count");
            field.RegisterValueChangedCallback(evt =>
            {
                search = evt.newValue ?? string.Empty;
                pageIndex = 0;
                Render();
            });
            Render();
            root.Add(card);

            void AddFilter(Severity severity, string key)
            {
                var filter = new Button { text = F(key, Count(session.Report, severity)) };
                filter.AddToClassList("at-next__filter");
                filter.EnableInClassList("at-next__filter--active", visible.Contains(severity));
                filter.clicked += () =>
                {
                    if (!visible.Add(severity)) visible.Remove(severity);
                    filter.EnableInClassList("at-next__filter--active", visible.Contains(severity));
                    pageIndex = 0;
                    Render();
                };
                filters.Add(filter);
            }

            void Render()
            {
                list.Clear();
                // The cluster target advisory must stay readable even while info findings are filtered out.
                foreach (var pinned in findings.Where(f => f != null && f.code == "CLUSTER_GENERAL_LIMIT"))
                {
                    list.Add(new ShikiAlert(ShikiAlertVariant.Info, FindingTitle(pinned), pinned.message,
                        Button("go_to_setting", () => navigate(NextPage.Export)))
                    {
                        name = "next-report-cluster-general-limit",
                        tooltip = pinned.message
                    });
                }
                var filtered = findings.Where(f => visible.Contains(f.severity) && f.code != "CLUSTER_GENERAL_LIMIT" &&
                    (Matches(f.code) || Matches(f.path) || Matches(f.message) ||
                     Matches(FindingTitle(f)))).ToArray();
                pageIndex = Math.Min(pageIndex, Math.Max(0, (filtered.Length - 1) / PageSize));
                if (filtered.Length == 0)
                {
                    list.Add(Text(T(session.Report == null ? "report_empty" : "no_findings"), "at-next__description"));
                    return;
                }
                bool hasModularAvatar = NextMaFinalizeUi.HasModularAvatar(session.Avatar, session.PageOptions);
                bool autoApplies = NextMaFinalizeUi.WillAutoApply(session.Avatar, session.PageOptions);
                int rowIndex = 0;
                foreach (var finding in filtered.Skip(pageIndex * PageSize).Take(PageSize))
                {
                    var destination = FindingPage(finding.code);
                    var variant = finding.severity == Severity.Error ? ShikiAlertVariant.Danger
                        : finding.severity == Severity.Warning ? ShikiAlertVariant.Warning : ShikiAlertVariant.Info;
                    var code = string.IsNullOrWhiteSpace(finding.path) ? finding.code : finding.code + " · " + finding.path;
                    var gotoAction = destination.HasValue ? Button("go_to_setting", () =>
                    {
                        if (IsHumanoidFinding(finding.code)) openAdvancedPage(NextPage.Export);
                        else if (finding.code == "NDMF_BAKE_REQUIRED") openAdvancedPage(NextPage.Overview);
                        else if (finding.code == "REST_POSE" || finding.code == "APPROXIMATION" ||
                            finding.code == "TEXTURE_SIZE") openAdvancedPage(NextPage.Export);
                        else navigate(destination.Value);
                    }) : null;
                    bool showFinalize = hasModularAvatar && NextMaFinalizeUi.IsFinalizeFinding(finding.code);
                    VisualElement action = null;
                    if (gotoAction != null || showFinalize)
                    {
                        var actions = Box("at-next__report-actions");
                        if (gotoAction != null) actions.Add(gotoAction);
                        if (showFinalize)
                        {
                            actions.Add(NextMaFinalizeUi.CreateButton(session, null, null,
                                "next-report-finalize-" + rowIndex, ShikiButtonVariant.Secondary, ShikiButtonSize.Sm));
                        }
                        action = actions;
                    }
                    bool maGuidance = hasModularAvatar && IsMaFinalizeFinding(finding.code);
                    string title = maGuidance
                        ? T(autoApplies ? "ma_finalize_optional_short" : "ma_finalize_required")
                        : FindingTitle(finding);
                    var alert = new ShikiAlert(variant, title, code, action) { tooltip = finding.message };
                    if (action != null && showFinalize) alert.AddToClassList("at-next__finalize-alert");
                    list.Add(alert);
                    rowIndex++;
                }
                if (filtered.Length <= PageSize) return;
                var pager = Box("at-next__pager");
                var previous = Button("previous", () => { pageIndex--; Render(); });
                var next = Button("next", () => { pageIndex++; Render(); });
                previous.SetEnabled(pageIndex > 0);
                next.SetEnabled((pageIndex + 1) * PageSize < filtered.Length);
                pager.Add(previous);
                pager.Add(Text(F("page_count", pageIndex + 1, (filtered.Length + PageSize - 1) / PageSize)));
                pager.Add(next);
                list.Add(pager);
            }

            bool Matches(string value) => search.Length == 0 ||
                value?.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool IsMaFinalizeFinding(string code) =>
            code == "BUILD_PROCESSOR" || code == "AUTO_PHYSICS_BAKE_REQUIRED" ||
            code == "OUTFIT_NDMF_REQUIRED" || code == "NDMF_BAKE_REQUIRED" ||
            code == "CUSTOM_EXPRESSION_MA_UNPROCESSED";
    }
}

