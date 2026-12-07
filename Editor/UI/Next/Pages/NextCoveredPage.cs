using System;
using SHIKI.UI;
using UnityEngine.UIElements;
using static AvatarTransmute.NextConversionUi;
using static AvatarTransmute.NextUi;

namespace AvatarTransmute
{
    internal static class NextCoveredPage
    {
        internal static void Build(VisualElement root, AvatarTransmuteSession session, bool advanced,
            Action changed, Action refresh, bool indexOnly = false)
        {
            var settings = NextOptimizationPreview.AttachPage(root, session, NextOptimizationPreviewMode.CoveredFaces,
                out var sharedPreview, indexOnly).Settings;
            var onChanged = changed;
            Action notifyChanged = () => { sharedPreview?.SettingsChanged(); onChanged?.Invoke(); };

            BuildSettings();

            void LocalRefresh()
            {
                if (indexOnly)
                {
                    refresh?.Invoke();
                    return;
                }
                settings.Clear();
                BuildSettings();
                settings.Query<VisualElement>(className: "at-next__advanced")
                    .ForEach(row => row.style.display = advanced ? DisplayStyle.Flex : DisplayStyle.None);
            }

            void BuildSettings()
            {
                var options = session.PageOptimization;
                Heading(settings, T("covered"), T("desc_covered"), T("safety_note"));

                var card = Surface();
                card.AddToClassList("at-next__form");
                card.Body.Add(Row("covered_delete", Toggle("next-covered-delete", options.removeCoveredFaces, on =>
                {
                    Edit(o => o.removeCoveredFaces = on);
                    LocalRefresh();
                })));
                if (options.removeCoveredFaces)
                {
                    var distance = Text(F("covered_distance_value", options.coverMaxDistance), "at-next__limit-value");
                    var slider = new ShikiSlider(0.001f, 0.1f, 0.001f, options.coverMaxDistance)
                    { name = "next-covered-distance" };
                    slider.AddToClassList("at-next__limit-slider");
                    slider.NumberField.style.display = DisplayStyle.None;
                    slider.RegisterValueChangedCallback(evt =>
                    {
                        distance.text = F("covered_distance_value", evt.newValue);
                        Edit(o => o.coverMaxDistance = evt.newValue);
                    });
                    var control = Box("at-next__limit");
                    control.Add(slider);
                    control.Add(distance);
                    card.Body.Add(Row("covered_distance", control, "covered_distance_desc"));

                    var rings = Text(options.coverBoundaryRings.ToString(), "at-next__limit-value");
                    var ringSlider = new ShikiSlider(0, 3, 1, options.coverBoundaryRings)
                    { name = "next-covered-rings" };
                    ringSlider.AddToClassList("at-next__limit-slider");
                    ringSlider.NumberField.style.display = DisplayStyle.None;
                    ringSlider.RegisterValueChangedCallback(evt =>
                    {
                        int next = UnityEngine.Mathf.RoundToInt(evt.newValue);
                        rings.text = next.ToString();
                        Edit(o => o.coverBoundaryRings = next);
                    });
                    var ringControl = Box("at-next__limit");
                    ringControl.Add(ringSlider);
                    ringControl.Add(rings);
                    card.Body.Add(Row("covered_rings", ringControl, "covered_rings_desc"));

                    card.Body.Add(Row("covered_morph", Toggle("next-covered-morph", options.coverProtectMorphVertices,
                        on => Edit(o => o.coverProtectMorphVertices = on)), "covered_morph_desc"));
                    card.Body.Add(Row("covered_poses", Toggle("next-covered-poses", options.checkCoveredFacesInPoses,
                        on => Edit(o => o.checkCoveredFacesInPoses = on)), "covered_poses_desc", advanced: true));
                    card.Body.Add(new ShikiAlert(ShikiAlertVariant.Warning, T("covered_body_warning"), null));
                }
                else
                    card.Body.Add(Text(T("covered_off_note"), "at-next__conversion-note"));
                settings.Add(card);

                var result = new ShikiCard(T("covered_result"));
                var analyze = Button("covered_analyze", () =>
                {
                    if (sharedPreview == null || !sharedPreview.RequestCoverAnalysisNow())
                        session.AnalyzeCoveredFaces();
                    notifyChanged();
                    LocalRefresh();
                });
                analyze.name = "next-covered-analyze";
                analyze.SetEnabled(session.Avatar != null && options.removeCoveredFaces && session.EligibilityKey == null);
                result.HeaderActions.Add(analyze);
                bool fresh = session.LastCoverReport != null &&
                    session.LastCoverSettingsKey == session.CoverPreviewKey;
                if (session.LastCoverReport == null)
                    result.Body.Add(Text(T("covered_no_analysis"), "at-next__data-empty"));
                else
                {
                    if (!fresh)
                        result.Body.Add(Text(T("page_stale"), "at-next__conversion-note"));
                    var stats = Box("at-next__stats");
                    stats.AddToClassList("at-next__stats--grid");
                    Stat(stats, "covered_deleted", fresh && session.LastCoverDeleted >= 0
                        ? session.LastCoverDeleted.ToString("N0") : "—");
                    Stat(stats, "covered_morph_protected", fresh && session.LastCoverProtected >= 0
                        ? session.LastCoverProtected.ToString("N0") : "—");
                    result.Body.Add(stats);
                    ShowNotes(result.Body, session.LastCoverReport.findings
                        .FindAll(finding => finding != null && finding.severity != Severity.Info).ToArray());
                }
                settings.Add(result);
            }

            if (!indexOnly)
            {
                void OnPreviewResultsChanged() => LocalRefresh();
                session.PreviewResultsChanged += OnPreviewResultsChanged;
                settings.RegisterCallback<UnityEngine.UIElements.DetachFromPanelEvent>(_ =>
                    session.PreviewResultsChanged -= OnPreviewResultsChanged);
            }
            void Edit(Action<OptimizationOptions> edit)
            {
                session.EditPageOptimization(T("covered"), edit);
                notifyChanged();
            }
        }
    }
}
