using System;
using System.Linq;
using SHIKI.UI;
using UnityEngine;
using UnityEngine.UIElements;
using static AvatarTransmute.NextConversionUi;
using static AvatarTransmute.NextUi;

namespace AvatarTransmute
{
    internal static class NextExportPage
    {
        internal static void Build(VisualElement root, AvatarTransmuteSession session, ExportResult lastOutput,
            TimeSpan duration, Action<int> setLimit, Action chooseDestination, Action<string> compare,
            bool indexOnly = false)
        {
            Heading(root, T("export"), T("desc_export"));
            root.Add(NextMaFinalizeUi.CreateSuccessBanner(session, "next-export-ma-finalize-success"));
            var guidance = NextMaFinalizeUi.BuildGuidance(session, "ma_finalize_hint_export",
                "ma_finalize_hint_export_optional", "next-export-ma-finalize", null, null,
                "next-export-ma-finalize-button");
            if (guidance != null) root.Add(guidance);
            var options = new ShikiCard(string.Empty);
            options.Header.style.display = DisplayStyle.None;
            options.AddToClassList("at-next__form");
            var path = new ShikiTextField(T("destination_prompt"));
            path.Field.isReadOnly = true;
            path.SetValueWithoutNotify(session.OutputPath ?? string.Empty);
            var pathControl = Box("at-next__path");
            pathControl.Add(path);
            var browse = Button("browse", chooseDestination);
            browse.SetEnabled(session.EligibilityKey == null);
            pathControl.Add(browse);
            var destination = new ShikiFormRow(T("destination"), control: pathControl);
            destination.name = NextConversionUi.PaletteRowName("destination");
            destination.userData = "destination";
            destination.AddToClassList("at-next__palette-setting");
            options.Body.Add(destination);

            bool cluster = session.IsCluster;
            int maximum = VrmExportOptions.MaxOutputMegabytesGeneral;
            int current = cluster ? 100 : Mathf.Clamp(session.OutputLimit, 1, maximum);
            var limit = new ShikiSlider(1, maximum, 1, current) { name = "next-output-limit" };
            limit.AddToClassList("at-next__limit-slider");
            limit.RangeControl.tooltip = T("limit");
            limit.NumberField.style.display = DisplayStyle.None;
            var value = Text(F("mb_integer", current), "at-next__limit-value");
            var limitControl = Box("at-next__limit");
            limitControl.Add(limit);
            limitControl.Add(value);
            limit.Disabled = cluster;
            var limitRow = new ShikiFormRow(T("limit"), T("limit_desc"), control: limitControl);
            limitRow.ErrorLabel.AddToClassList("at-next__limit-warning");
            void ShowLimitWarning(int mb) => limitRow.ErrorMessage = mb > 100 ? T("limit_warning") : null;
            ShowLimitWarning(current);
            limit.RegisterValueChangedCallback(evt =>
            {
                int next = Mathf.RoundToInt(evt.newValue);
                value.text = F("mb_integer", next);
                ShowLimitWarning(next);
                setLimit(next);
            });
            limitRow.name = NextConversionUi.PaletteRowName("limit");
            limitRow.userData = "limit";
            limitRow.AddToClassList("at-next__palette-setting");
            options.Body.Add(limitRow);
            if (cluster)
                options.Body.Add(new ShikiAlert(ShikiAlertVariant.Info,
                    T(session.OutputVersion == VrmSpecVersion.Vrm0 ? "cluster_limit_vrm0" : "cluster_limit_vrm1"),
                    null));

            var exportOpts = session.PageOptions;
            var prefabRow = Row("export_create_prefab",
                Toggle("next-export-create-prefab", exportOpts.createVrm1Prefab, value =>
                    session.EditPageSettings(T("export"), o => o.createVrm1Prefab = value)),
                "export_create_prefab_desc");
            prefabRow.SetEnabled(session.OutputVersion == VrmSpecVersion.Vrm1);
            options.Body.Add(prefabRow);
            options.Body.Add(Row("export_roundtrip",
                Toggle("next-export-roundtrip", exportOpts.runRoundTripInspection, value =>
                    session.EditPageSettings(T("export"), o => o.runRoundTripInspection = value)),
                "export_roundtrip_desc"));

            root.Add(options);

            var output = new ShikiCard(T("previous_output"));
            output.AddToClassList("at-next__previous");
            var reload = Button(lastOutput == null ? "choose_vrm_compare" : "reload_compare",
                () => compare(lastOutput?.filePath));
            reload.SetEnabled(session.EligibilityKey == null);
            output.HeaderActions.Add(reload);
            if (lastOutput == null)
                output.Body.Add(Text(T("no_previous_output"), "at-next__description"));
            else
            {
                var badge = new ShikiBadge(T(lastOutput.report.HasErrors ? "saved_errors" : "success"),
                    lastOutput.report.HasErrors ? ShikiBadgeVariant.Danger : ShikiBadgeVariant.Success);
                badge.AddToClassList("at-next__output-badge");
                output.Header.Insert(1, badge);
                var stats = Box("at-next__stats");
                Stat(stats, "file_size", Megabytes(lastOutput.bytes));
                Stat(stats, "duration", Seconds(duration));
                Stat(stats, "warnings", Count(lastOutput.report, Severity.Warning).ToString());
                Stat(stats, "errors", Count(lastOutput.report, Severity.Error).ToString());
                stats[stats.childCount - 1].AddToClassList("at-next__stat--last");
                output.Body.Add(stats);
                foreach (var finding in lastOutput.report.findings.Where(f => f != null && f.code == "CLUSTER_GENERAL_LIMIT"))
                    output.Body.Add(new ShikiAlert(ShikiAlertVariant.Info, FindingTitle(finding), finding.message)
                    {
                        name = "next-export-cluster-general-limit",
                        tooltip = finding.message
                    });
            }
            root.Add(output);
        }
    }
}

