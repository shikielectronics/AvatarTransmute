using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace AvatarTransmute
{
    internal static class ExpressionDiagnostics
    {
        internal static void CustomExpressions(GameObject root, VrmExportOptions options, AvatarReport report,
            IEnumerable<VrcMenuExpressionEntry> menuEntries = null,
            IEnumerable<RuntimeAnimatorController> controllers = null)
        {
            if (report == null) return;
            var scan = VrcCustomExpressionImporter.Analyze(root, options, false, menuEntries, controllers);
            foreach (var finding in scan.Findings)
            {
                if (!report.findings.Any(existing => existing.code == finding.code &&
                        existing.path == finding.path && existing.message == finding.message))
                    report.findings.Add(finding);
            }
            int imported = scan.Candidates.Count(candidate => candidate.Enabled &&
                !candidate.MappedPreset);
            int disabled = scan.Candidates.Count(candidate => !candidate.Enabled &&
                !candidate.ExistingManual && !candidate.MappedPreset);
            int unsupported = scan.Findings.Count(finding =>
                finding.code == "CUSTOM_EXPRESSION_UNSUPPORTED" ||
                finding.code == "CUSTOM_EXPRESSION_UNRESOLVED" ||
                finding.code == "CUSTOM_EXPRESSION_UNSETTLED" ||
                finding.code == "CUSTOM_EXPRESSION_SCAN_FAILED" ||
                finding.code == "CUSTOM_EXPRESSION_ANIMATOR_UNAVAILABLE" ||
                finding.code == "CUSTOM_EXPRESSION_NO_CONTROLLER");
            report.Add(Severity.Info, "CUSTOM_EXPRESSION_SUMMARY", root ? root.name : "",
                Localizer.Format("expression.custom.summary", imported, disabled, unsupported));
        }
    }
}
