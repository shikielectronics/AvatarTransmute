using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using AvatarTransmute.ThirdParty.Newtonsoft.Json;
using AvatarTransmute.ThirdParty.Newtonsoft.Json.Linq;
#if UNITY_EDITOR
using UnityEditor;
using UnityEngine;
#endif

namespace AvatarTransmute.Vrm
{
    /// <summary>
    /// Repeat variability of one capture condition and segment (design §4 step 3): the 95th
    /// percentile of the sample-wise tangent-angle difference over all repeat pairs, divided by
    /// the condition peak (the same scale as the waveform E). Fewer than two repeats is unmeasured.
    /// </summary>
    internal sealed class PhysBoneCalibrationRepeatDiagnostic
    {
        internal const string MeasuredStatus = "measured";
        internal const string ExceedsCapStatus = "exceeds-cap";
        internal const string UnmeasuredStatus = "unmeasured";

        internal string ConditionId { get; }
        internal int SegmentIndex { get; }
        internal int RepeatCount { get; }
        internal double? Difference95Percent { get; }
        internal string Status { get; }

        internal PhysBoneCalibrationRepeatDiagnostic(string conditionId, int segmentIndex,
            int repeatCount, double? difference95Percent, string status)
        {
            ConditionId = conditionId ?? string.Empty;
            SegmentIndex = segmentIndex;
            RepeatCount = repeatCount;
            Difference95Percent = difference95Percent;
            Status = status ?? string.Empty;
        }
    }

    /// <summary>Holdout evaluation through a path separate from calibration: the table built
    /// from calibration data only is queried at the holdout key and compared with the holdout fit.</summary>
    internal sealed class PhysBoneCalibrationHoldoutEvaluation
    {
        internal string TableSource { get; }
        internal bool TableAdoptable { get; }
        internal double? PredictedA { get; }
        internal double? PredictedB { get; }
        internal double? HoldoutA { get; }
        internal double? HoldoutB { get; }
        internal double? AbsoluteErrorA { get; }
        internal double? AbsoluteErrorB { get; }
        internal string FailureReason { get; }

        internal PhysBoneCalibrationHoldoutEvaluation(string tableSource, bool tableAdoptable,
            double? predictedA, double? predictedB, double? holdoutA, double? holdoutB,
            string failureReason)
        {
            TableSource = tableSource ?? string.Empty;
            TableAdoptable = tableAdoptable;
            PredictedA = predictedA;
            PredictedB = predictedB;
            HoldoutA = holdoutA;
            HoldoutB = holdoutB;
            AbsoluteErrorA = predictedA.HasValue && holdoutA.HasValue
                ? Math.Abs(predictedA.Value - holdoutA.Value)
                : (double?)null;
            AbsoluteErrorB = predictedB.HasValue && holdoutB.HasValue
                ? Math.Abs(predictedB.Value - holdoutB.Value)
                : (double?)null;
            FailureReason = failureReason ?? string.Empty;
        }
    }

    /// <summary>
    /// Calibration / holdout roles (design "過適合の管理"): split by setting set, branch structure
    /// and input waveform, never by frames. Holdout cases are excluded from the table; holdout
    /// conditions are removed from calibration cases and evaluated separately.
    /// </summary>
    internal sealed class PhysBoneCalibrationSplit
    {
        internal const string CalibrationRole = "calibration";
        internal const string HoldoutRole = "holdout";
        internal const string DefaultRuleName = "stratified-v2";

        /// <summary>Branch-structure holdout: chain cases stay out of calibration.</summary>
        internal static readonly IReadOnlyList<string> DefaultHoldoutCaseIdTokens =
            new[] { "_chain_" };

        /// <summary>
        /// Input-waveform holdout stratified by input channel, axis and sign so both tangent axes
        /// and both signs remain balanced in calibration (prevents asymmetric-split anisotropy).
        /// </summary>
        internal static readonly IReadOnlyList<string> DefaultHoldoutConditionIds =
            new[]
            {
                "root_trans_x_negative",
                "root_trans_z_negative",
                "parent_rot_x_positive",
                "parent_rot_z_positive"
            };

        internal string RuleName { get; }
        internal IReadOnlyList<string> HoldoutCaseIds { get; }
        internal IReadOnlyList<string> HoldoutCaseIdTokens { get; }
        internal IReadOnlyList<string> HoldoutConditionIds { get; }

        internal PhysBoneCalibrationSplit(string ruleName, IEnumerable<string> holdoutCaseIds,
            IEnumerable<string> holdoutCaseIdTokens, IEnumerable<string> holdoutConditionIds)
        {
            RuleName = string.IsNullOrWhiteSpace(ruleName) ? "custom" : ruleName;
            HoldoutCaseIds = Clean(holdoutCaseIds);
            HoldoutCaseIdTokens = Clean(holdoutCaseIdTokens);
            HoldoutConditionIds = Clean(holdoutConditionIds);
        }

        internal static PhysBoneCalibrationSplit Default
        {
            get
            {
                return new PhysBoneCalibrationSplit(DefaultRuleName, Array.Empty<string>(),
                    DefaultHoldoutCaseIdTokens, DefaultHoldoutConditionIds);
            }
        }

        /// <summary>No holdout at all (explicit opt-out, recorded in the output).</summary>
        internal static PhysBoneCalibrationSplit None
        {
            get
            {
                return new PhysBoneCalibrationSplit("none", Array.Empty<string>(),
                    Array.Empty<string>(), Array.Empty<string>());
            }
        }

        /// <summary>Reads an optional index <c>calibrationSplit</c> object; otherwise the default rule.</summary>
        internal static PhysBoneCalibrationSplit FromIndex(JObject index)
        {
            if (!(index?["calibrationSplit"] is JObject split)) return Default;
            return new PhysBoneCalibrationSplit(
                split["rule"]?.Type == JTokenType.String ? (string)split["rule"] : "index",
                ReadStrings(split["holdoutCaseIds"]),
                ReadStrings(split["holdoutCaseIdContains"]),
                ReadStrings(split["holdoutConditionIds"]));
        }

        internal bool IsHoldoutCase(string caseId)
        {
            if (string.IsNullOrEmpty(caseId)) return false;
            return HoldoutCaseIds.Contains(caseId, StringComparer.Ordinal) ||
                   HoldoutCaseIdTokens.Any(token => caseId.IndexOf(token, StringComparison.Ordinal) >= 0);
        }

        internal bool IsHoldoutCondition(string conditionId)
        {
            return !string.IsNullOrEmpty(conditionId) &&
                   HoldoutConditionIds.Contains(conditionId, StringComparer.Ordinal);
        }

        internal static bool IsConditionSetAxisSymmetric(IEnumerable<string> conditionIds)
        {
            if (conditionIds == null) return false;
            var byChannel = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            foreach (string id in conditionIds.Where(item => !string.IsNullOrEmpty(item)))
            {
                string channel = id.StartsWith("root_trans_", StringComparison.Ordinal)
                    ? "root_trans"
                    : id.StartsWith("parent_rot_", StringComparison.Ordinal)
                        ? "parent_rot"
                        : null;
                if (channel == null) continue;
                string rest = id.Substring(channel.Length + 1);
                string axis = rest.StartsWith("x_", StringComparison.Ordinal) ? "x" :
                    rest.StartsWith("z_", StringComparison.Ordinal) ? "z" : null;
                if (axis == null) continue;
                if (!byChannel.TryGetValue(channel, out HashSet<string> axes))
                {
                    axes = new HashSet<string>(StringComparer.Ordinal);
                    byChannel[channel] = axes;
                }
                axes.Add(rest);
            }
            if (byChannel.Count == 0) return false;
            foreach (var pair in byChannel)
            {
                bool hasXPos = pair.Value.Contains("x_positive");
                bool hasXNeg = pair.Value.Contains("x_negative");
                bool hasZPos = pair.Value.Contains("z_positive");
                bool hasZNeg = pair.Value.Contains("z_negative");
                int xCount = (hasXPos ? 1 : 0) + (hasXNeg ? 1 : 0);
                int zCount = (hasZPos ? 1 : 0) + (hasZNeg ? 1 : 0);
                if (xCount != zCount || xCount == 0) return false;
            }
            return true;
        }

        internal JObject ToJson()
        {
            return new JObject
            {
                ["rule"] = RuleName,
                ["holdoutCaseIds"] = new JArray(HoldoutCaseIds.Select(item => new JValue(item))),
                ["holdoutCaseIdContains"] = new JArray(HoldoutCaseIdTokens.Select(item => new JValue(item))),
                ["holdoutConditionIds"] = new JArray(HoldoutConditionIds.Select(item => new JValue(item)))
            };
        }

        private static IReadOnlyList<string> Clean(IEnumerable<string> values)
        {
            return (values ?? Enumerable.Empty<string>())
                .Where(item => !string.IsNullOrWhiteSpace(item))
                .Distinct(StringComparer.Ordinal)
                .OrderBy(item => item, StringComparer.Ordinal)
                .ToArray();
        }

        private static IEnumerable<string> ReadStrings(JToken token)
        {
            if (!(token is JArray array)) return Array.Empty<string>();
            return array.Where(item => item.Type == JTokenType.String)
                .Select(item => (string)item).ToArray();
        }
    }

    internal sealed class PhysBoneCalibrationCaseDiagnostic
    {
        internal string CaseId { get; }
        internal string Role { get; }
        internal string IndexStatus { get; }
        internal string CaptureStatus { get; }
        internal string FileName { get; }
        internal PhysBoneSettingsKey? Key { get; }
        internal PhysBoneResponseIdentification.FitResult Fit { get; }
        internal PhysBoneResponseIdentification.FitResult HoldoutFit { get; }
        internal PhysBoneCalibrationHoldoutEvaluation HoldoutEvaluation { get; }
        internal int TrialCount { get; }
        internal IReadOnlyList<string> CalibrationTrialIds { get; }
        internal IReadOnlyList<string> HoldoutTrialIds { get; }
        internal IReadOnlyList<PhysBoneCalibrationRepeatDiagnostic> RepeatErrors { get; }
        internal bool IncludedInTable { get; }
        internal string RejectionReason { get; }

        internal PhysBoneCalibrationCaseDiagnostic(string caseId, string indexStatus,
            string captureStatus, string fileName, PhysBoneSettingsKey? key,
            PhysBoneResponseIdentification.FitResult fit, int trialCount,
            bool includedInTable, string rejectionReason)
            : this(caseId, PhysBoneCalibrationSplit.CalibrationRole, indexStatus, captureStatus,
                fileName, key, fit, null, null, trialCount, Array.Empty<string>(),
                Array.Empty<string>(), Array.Empty<PhysBoneCalibrationRepeatDiagnostic>(),
                includedInTable, rejectionReason)
        {
        }

        internal PhysBoneCalibrationCaseDiagnostic(string caseId, string role,
            string indexStatus, string captureStatus, string fileName,
            PhysBoneSettingsKey? key, PhysBoneResponseIdentification.FitResult fit,
            PhysBoneResponseIdentification.FitResult holdoutFit,
            PhysBoneCalibrationHoldoutEvaluation holdoutEvaluation, int trialCount,
            IReadOnlyList<string> calibrationTrialIds, IReadOnlyList<string> holdoutTrialIds,
            IReadOnlyList<PhysBoneCalibrationRepeatDiagnostic> repeatErrors,
            bool includedInTable, string rejectionReason)
        {
            CaseId = caseId ?? string.Empty;
            Role = role ?? PhysBoneCalibrationSplit.CalibrationRole;
            IndexStatus = indexStatus ?? string.Empty;
            CaptureStatus = captureStatus ?? string.Empty;
            FileName = fileName ?? string.Empty;
            Key = key;
            Fit = fit;
            HoldoutFit = holdoutFit;
            HoldoutEvaluation = holdoutEvaluation;
            TrialCount = trialCount;
            CalibrationTrialIds = calibrationTrialIds ?? Array.Empty<string>();
            HoldoutTrialIds = holdoutTrialIds ?? Array.Empty<string>();
            RepeatErrors = repeatErrors ?? Array.Empty<PhysBoneCalibrationRepeatDiagnostic>();
            IncludedInTable = includedInTable;
            RejectionReason = rejectionReason ?? string.Empty;
        }
    }

    internal sealed class PhysBoneCalibrationGroupDiagnostic
    {
        internal PhysBoneSettingsKey Key { get; }
        internal IReadOnlyList<string> CaseIds { get; }
        internal PhysBoneResponseIdentification.FitResult Fit { get; }
        internal bool IsAggregated { get; }
        internal string RejectionReason { get; }

        internal PhysBoneCalibrationGroupDiagnostic(PhysBoneSettingsKey key,
            IReadOnlyList<string> caseIds, PhysBoneResponseIdentification.FitResult fit,
            bool isAggregated, string rejectionReason)
        {
            Key = key;
            CaseIds = caseIds ?? Array.Empty<string>();
            Fit = fit;
            IsAggregated = isAggregated;
            RejectionReason = rejectionReason ?? string.Empty;
        }
    }

    internal sealed class PhysBoneCalibrationBuildResult
    {
        internal PhysBoneResponseTable Table { get; }
        internal string SdkPackageVersion { get; }
        internal IReadOnlyList<PhysBoneCalibrationCaseDiagnostic> Cases { get; }
        internal IReadOnlyList<PhysBoneCalibrationGroupDiagnostic> Groups { get; }
        internal int CompleteCaseCount { get; }
        internal PhysBoneCalibrationSplit Split { get; }

        internal PhysBoneCalibrationBuildResult(PhysBoneResponseTable table,
            string sdkPackageVersion, IReadOnlyList<PhysBoneCalibrationCaseDiagnostic> cases,
            IReadOnlyList<PhysBoneCalibrationGroupDiagnostic> groups, int completeCaseCount)
            : this(table, sdkPackageVersion, cases, groups, completeCaseCount, null)
        {
        }

        internal PhysBoneCalibrationBuildResult(PhysBoneResponseTable table,
            string sdkPackageVersion, IReadOnlyList<PhysBoneCalibrationCaseDiagnostic> cases,
            IReadOnlyList<PhysBoneCalibrationGroupDiagnostic> groups, int completeCaseCount,
            PhysBoneCalibrationSplit split)
        {
            Table = table;
            SdkPackageVersion = sdkPackageVersion ?? string.Empty;
            Cases = cases ?? Array.Empty<PhysBoneCalibrationCaseDiagnostic>();
            Groups = groups ?? Array.Empty<PhysBoneCalibrationGroupDiagnostic>();
            CompleteCaseCount = completeCaseCount;
            Split = split ?? PhysBoneCalibrationSplit.None;
        }

        internal string ToJson()
        {
            if (Table == null) throw new InvalidOperationException("The calibration table is missing.");
            JObject root = JObject.Parse(Table.ToJson());
            var caseArray = new JArray();
            foreach (PhysBoneCalibrationCaseDiagnostic item in Cases)
            {
                caseArray.Add(new JObject
                {
                    ["caseId"] = item.CaseId,
                    ["role"] = item.Role,
                    ["indexStatus"] = item.IndexStatus,
                    ["captureStatus"] = item.CaptureStatus,
                    ["fileName"] = item.FileName,
                    ["key"] = item.Key.HasValue ? item.Key.Value.ToString() : null,
                    ["identified"] = item.Fit != null && item.Fit.IsIdentified,
                    ["adopted"] = item.Fit != null && item.Fit.Adopted,
                    ["trialCount"] = item.TrialCount,
                    ["calibrationTrialIds"] = new JArray(item.CalibrationTrialIds.Select(id => new JValue(id))),
                    ["holdoutTrialIds"] = new JArray(item.HoldoutTrialIds.Select(id => new JValue(id))),
                    ["holdoutIdentified"] = item.HoldoutFit != null && item.HoldoutFit.IsIdentified,
                    ["holdoutAdopted"] = item.HoldoutFit != null && item.HoldoutFit.Adopted,
                    ["holdoutFitFailureReason"] = item.HoldoutFit == null ? string.Empty : item.HoldoutFit.FailureReason,
                    ["holdoutEvaluation"] = HoldoutToJson(item.HoldoutEvaluation),
                    ["repeatErrors"] = new JArray(item.RepeatErrors.Select(RepeatToJson)),
                    ["anisotropyDetected"] = item.Fit != null && item.Fit.AnisotropyDetected,
                    ["anisotropyKind"] = AnisotropyKindOf(item.Fit, Split),
                    ["axisDifferenceA"] = NullableToken(AxisDifference(item.Fit, true)),
                    ["axisDifferenceB"] = NullableToken(AxisDifference(item.Fit, false)),
                    ["includedInTable"] = item.IncludedInTable,
                    ["failureReason"] = item.RejectionReason,
                    ["fitFailureReason"] = item.Fit == null ? string.Empty : item.Fit.FailureReason
                });
            }

            var groupArray = new JArray();
            foreach (PhysBoneCalibrationGroupDiagnostic item in Groups)
            {
                groupArray.Add(new JObject
                {
                    ["key"] = item.Key.ToString(),
                    ["caseIds"] = new JArray(item.CaseIds.Select(id => new JValue(id))),
                    ["aggregated"] = item.IsAggregated,
                    ["identified"] = item.Fit != null && item.Fit.IsIdentified,
                    ["adopted"] = item.Fit != null && item.Fit.Adopted,
                    ["anisotropyDetected"] = item.Fit != null && item.Fit.AnisotropyDetected,
                    ["anisotropyKind"] = AnisotropyKindOf(item.Fit, Split),
                    ["axisDifferenceA"] = NullableToken(AxisDifference(item.Fit, true)),
                    ["axisDifferenceB"] = NullableToken(AxisDifference(item.Fit, false)),
                    ["failureReason"] = item.RejectionReason,
                    ["fitFailureReason"] = item.Fit == null ? string.Empty : item.Fit.FailureReason
                });
            }

            JObject split = Split.ToJson();
            string[] calibrationConditionIds = Cases
                .Where(item => item.Role == PhysBoneCalibrationSplit.CalibrationRole)
                .SelectMany(item => item.CalibrationTrialIds)
                .Select(ExtractConditionIdFromTrialId)
                .Where(id => !string.IsNullOrEmpty(id))
                .Distinct(StringComparer.Ordinal)
                .OrderBy(id => id, StringComparer.Ordinal)
                .ToArray();
            split["calibrationConditionIds"] = new JArray(calibrationConditionIds.Select(id => new JValue(id)));
            split["isAxisSymmetric"] = PhysBoneCalibrationSplit.IsConditionSetAxisSymmetric(
                calibrationConditionIds);
            split["calibrationCaseIds"] = new JArray(Cases
                .Where(item => item.Role == PhysBoneCalibrationSplit.CalibrationRole)
                .Select(item => new JValue(item.CaseId)));
            split["holdoutCaseIds"] = new JArray(Cases
                .Where(item => item.Role == PhysBoneCalibrationSplit.HoldoutRole)
                .Select(item => new JValue(item.CaseId)));
            split["excludedFromCalibrationTrialIds"] = new JArray(Cases
                .SelectMany(item => item.HoldoutTrialIds).Select(id => new JValue(id)));

            root["calibrationBuild"] = new JObject
            {
                ["schemaVersion"] = 2,
                ["captureSchemaVersion"] = "2.0",
                ["sdkPackageVersion"] = SdkPackageVersion,
                ["completeCaseCount"] = CompleteCaseCount,
                ["tableEntryCount"] = Table.Entries.Count,
                ["rejectedCaseCount"] = Cases.Count(item =>
                    item.Role == PhysBoneCalibrationSplit.CalibrationRole &&
                    (!item.IncludedInTable || item.Fit == null || !item.Fit.Adopted ||
                     !string.IsNullOrEmpty(item.RejectionReason))),
                ["holdoutCaseCount"] = Cases.Count(item => item.Role == PhysBoneCalibrationSplit.HoldoutRole),
                ["split"] = split,
                ["cases"] = caseArray,
                ["settingsGroups"] = groupArray
            };
            return root.ToString(Formatting.Indented);
        }

        private static JToken HoldoutToJson(PhysBoneCalibrationHoldoutEvaluation item)
        {
            if (item == null) return JValue.CreateNull();
            return new JObject
            {
                ["tableSource"] = item.TableSource,
                ["tableAdoptable"] = item.TableAdoptable,
                ["predictedA"] = NullableToken(item.PredictedA),
                ["predictedB"] = NullableToken(item.PredictedB),
                ["holdoutA"] = NullableToken(item.HoldoutA),
                ["holdoutB"] = NullableToken(item.HoldoutB),
                ["absoluteErrorA"] = NullableToken(item.AbsoluteErrorA),
                ["absoluteErrorB"] = NullableToken(item.AbsoluteErrorB),
                ["failureReason"] = item.FailureReason
            };
        }

        private static JToken RepeatToJson(PhysBoneCalibrationRepeatDiagnostic item)
        {
            return new JObject
            {
                ["conditionId"] = item.ConditionId,
                ["segmentIndex"] = item.SegmentIndex,
                ["repeatCount"] = item.RepeatCount,
                ["difference95Percent"] = NullableToken(item.Difference95Percent),
                ["status"] = item.Status
            };
        }

        private static JToken NullableToken(double? value)
        {
            return value.HasValue && !double.IsNaN(value.Value) && !double.IsInfinity(value.Value)
                ? new JValue(value.Value)
                : JValue.CreateNull();
        }

        private static string AnisotropyKindOf(PhysBoneResponseIdentification.FitResult fit,
            PhysBoneCalibrationSplit split)
        {
            if (fit == null || !fit.AnisotropyDetected) return "none";
            if (split != null && split.HoldoutConditionIds.Count == 2 &&
                split.HoldoutConditionIds.Contains("root_trans_z_negative", StringComparer.Ordinal) &&
                split.HoldoutConditionIds.Contains("parent_rot_z_negative", StringComparer.Ordinal))
                return "potentially-asymmetric-split";
            return "genuine-directional-dependence";
        }

        private static double? AxisDifference(PhysBoneResponseIdentification.FitResult fit, bool isA)
        {
            if (fit?.AxisXFit == null || fit.AxisYFit == null) return null;
            double? left = isA ? fit.AxisXFit.A : fit.AxisXFit.B;
            double? right = isA ? fit.AxisYFit.A : fit.AxisYFit.B;
            if (!left.HasValue || !right.HasValue) return null;
            return Math.Abs(left.Value - right.Value);
        }

        private static string ExtractConditionIdFromTrialId(string trialId)
        {
            if (string.IsNullOrEmpty(trialId)) return string.Empty;
            int slash = trialId.IndexOf('/');
            int secondSlash = slash >= 0 ? trialId.IndexOf('/', slash + 1) : -1;
            if (slash < 0 || secondSlash <= slash + 1) return string.Empty;
            string part = trialId.Substring(slash + 1, secondSlash - slash - 1);
            int marker = part.LastIndexOf("_r", StringComparison.Ordinal);
            if (marker > 0 && marker + 2 < part.Length && part.Substring(marker + 2).All(char.IsDigit))
                return part.Substring(0, marker);
            return part;
        }
    }

    internal static class PhysBoneCalibrationBuilder
    {
        internal const string IndexFileName = "physbone-response-index.json";
        internal const string TableFileName = "physbone-response-table.json";
        internal const double DefaultRestWindowSeconds = 0.5d;
        internal const double DefaultNoiseFloorRadians = 0.001d;
        internal const double RepeatPercentile = 0.95d;

        private sealed class CaseWork
        {
            internal string CaseId;
            internal string Role = PhysBoneCalibrationSplit.CalibrationRole;
            internal string IndexStatus;
            internal string CaptureStatus;
            internal string FileName;
            internal PhysBoneSettingsKey? Key;
            internal PhysBoneResponseIdentification.FitResult Fit;
            internal PhysBoneResponseIdentification.FitResult HoldoutFit;
            internal PhysBoneCalibrationHoldoutEvaluation HoldoutEvaluation;
            internal readonly List<PhysBoneResponseIdentification.Trial> Trials =
                new List<PhysBoneResponseIdentification.Trial>();
            internal readonly List<PhysBoneResponseIdentification.Trial> HoldoutTrials =
                new List<PhysBoneResponseIdentification.Trial>();
            internal readonly List<PhysBoneCalibrationRepeatDiagnostic> RepeatErrors =
                new List<PhysBoneCalibrationRepeatDiagnostic>();
            internal int TrialCount;
            internal bool IncludedInTable;
            internal string RejectionReason;
        }

        private sealed class SegmentTrialRecord
        {
            internal string ConditionId;
            internal int RepeatIndex;
            internal int SegmentIndex;
            internal double NoiseFloor;
            internal PhysBoneResponseIdentification.Trial Trial;
        }

        internal static PhysBoneCalibrationBuildResult Build(string indexJson,
            Func<string, string> readCaptureFile)
        {
            return Build(indexJson, readCaptureFile, null);
        }

        /// <param name="split">Calibration/holdout roles; null reads the index <c>calibrationSplit</c> or the default rule.</param>
        internal static PhysBoneCalibrationBuildResult Build(string indexJson,
            Func<string, string> readCaptureFile, PhysBoneCalibrationSplit split)
        {
            if (string.IsNullOrWhiteSpace(indexJson))
                throw new ArgumentException("A capture index document is required.", nameof(indexJson));
            if (readCaptureFile == null)
                throw new ArgumentNullException(nameof(readCaptureFile));

            JObject index = ParseObject(indexJson, "capture index");
            PhysBoneCalibrationSplit roles = split ?? PhysBoneCalibrationSplit.FromIndex(index);
            string captureSchemaVersion = ReadString(index["captureSchemaVersion"]);
            if (!string.Equals(captureSchemaVersion, "2.0", StringComparison.Ordinal))
                throw new FormatException("The capture index must reference schema 2.0 files.");
            string sdkVersion = ReadString(index["sdkPackageVersion"]);
            if (!(index["cases"] is JArray indexCases))
                throw new FormatException("The capture index has no cases array.");
            if (indexCases.Any(item => !(item is JObject)))
                throw new FormatException("Every capture index case must be an object.");

            var works = new List<CaseWork>();
            var seenCaseIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (JObject entry in indexCases.OfType<JObject>()
                         .OrderBy(item => ReadString(item["caseId"]), StringComparer.Ordinal))
            {
                var work = new CaseWork
                {
                    CaseId = ReadString(entry["caseId"]),
                    IndexStatus = ReadString(entry["status"]),
                    FileName = ReadString(entry["fileName"]),
                    RejectionReason = string.Empty
                };
                work.Role = roles.IsHoldoutCase(work.CaseId)
                    ? PhysBoneCalibrationSplit.HoldoutRole
                    : PhysBoneCalibrationSplit.CalibrationRole;
                works.Add(work);
                if (string.IsNullOrWhiteSpace(work.CaseId))
                {
                    work.RejectionReason = "The index case has no caseId.";
                    continue;
                }
                if (!seenCaseIds.Add(work.CaseId))
                {
                    work.RejectionReason = "The index contains a duplicate caseId.";
                    continue;
                }
                if (!string.Equals(work.IndexStatus, "complete", StringComparison.Ordinal))
                {
                    string failedReason = ReadString(entry["failureReason"]);
                    work.RejectionReason = string.Equals(work.IndexStatus, "failed",
                        StringComparison.Ordinal)
                        ? "NotSettled: " + (string.IsNullOrWhiteSpace(failedReason)
                            ? "The capture case did not settle."
                            : failedReason)
                        : "The index case status is not complete.";
                    continue;
                }

                try
                {
                    ValidateFileName(work.FileName);
                    BuildCompleteCase(work, sdkVersion, readCaptureFile(work.FileName), roles);
                }
                catch (Exception exception)
                {
                    work.RejectionReason = "Capture case rejected: " + exception.Message;
                    if (work.Key.HasValue && work.Fit == null &&
                        work.Role == PhysBoneCalibrationSplit.CalibrationRole)
                        work.Fit = RejectedFit(work.RejectionReason, work.Key.Value.TimeStepSeconds);
                }
            }

            // Only calibration-role cases enter the table; holdout cases never reach the groups.
            List<List<CaseWork>> grouped = GroupBySettings(works.Where(item => item.Key.HasValue &&
                item.Role == PhysBoneCalibrationSplit.CalibrationRole));
            var calibrationSamples = new List<PhysBoneCalibrationSample>();
            var groupDiagnostics = new List<PhysBoneCalibrationGroupDiagnostic>();
            foreach (List<CaseWork> group in grouped)
            {
                group.Sort((left, right) => string.CompareOrdinal(left.CaseId, right.CaseId));
                PhysBoneSettingsKey key = group[0].Key.Value;
                bool everyCaseAdopted = group.All(item => item.Fit != null && item.Fit.Adopted &&
                    string.IsNullOrEmpty(item.RejectionReason));
                PhysBoneResponseIdentification.FitResult groupFit;
                bool aggregated = group.Count > 1;

                if (everyCaseAdopted)
                {
                    var trials = group.SelectMany(item => item.Trials)
                        .OrderBy(item => item.TrialId, StringComparer.Ordinal).ToList();
                    groupFit = PhysBoneResponseIdentification.Identify(trials);
                    if (!groupFit.TimeStepSeconds.HasValue)
                        groupFit = RejectedFit("The combined settings group has no valid fitted time step.",
                            key.TimeStepSeconds);
                }
                else
                {
                    CaseWork rejected = group.First(item => item.Fit == null || !item.Fit.Adopted ||
                        !string.IsNullOrEmpty(item.RejectionReason));
                    groupFit = rejected.Fit ?? RejectedFit(
                        string.IsNullOrEmpty(rejected.RejectionReason)
                            ? "A case in the settings group was rejected."
                            : rejected.RejectionReason,
                        key.TimeStepSeconds);
                }

                string groupReason = groupFit.Adopted ? string.Empty :
                    (string.IsNullOrWhiteSpace(groupFit.FailureReason)
                        ? "The settings-group identification was not adopted."
                        : groupFit.FailureReason);
                IReadOnlyList<PhysBoneRepeatErrorRecord> groupRepeatErrors =
                    PhysBoneResponseTable.MergeRepeatErrorRecords(
                        group.SelectMany(item => item.RepeatErrors.Select(repeat =>
                            new PhysBoneRepeatErrorRecord(
                                repeat.ConditionId,
                                repeat.SegmentIndex,
                                repeat.RepeatCount,
                                repeat.Difference95Percent,
                                repeat.Status,
                                false,
                                new[] { item.CaseId },
                                new[] { key }))),
                        false);
                calibrationSamples.Add(new PhysBoneCalibrationSample(key, groupFit, groupRepeatErrors));
                foreach (CaseWork item in group)
                {
                    item.IncludedInTable = true;
                    if (string.IsNullOrEmpty(item.RejectionReason) && !groupFit.Adopted)
                        item.RejectionReason = "Settings-group fit rejected: " + groupReason;
                }
                groupDiagnostics.Add(new PhysBoneCalibrationGroupDiagnostic(key,
                    group.Select(item => item.CaseId).ToArray(), groupFit, aggregated, groupReason));
            }

            if (calibrationSamples.Count == 0)
                throw new InvalidDataException("No complete calibration-role capture case produced a table key.");

            PhysBoneResponseTable table = PhysBoneResponseModel.CreateTable(calibrationSamples);
            foreach (CaseWork work in works.Where(item => item.Key.HasValue && item.HoldoutFit != null))
                work.HoldoutEvaluation = EvaluateHoldout(table, work.Key.Value, work.HoldoutFit);

            var caseDiagnostics = works.Select(item => new PhysBoneCalibrationCaseDiagnostic(
                item.CaseId, item.Role, item.IndexStatus, item.CaptureStatus, item.FileName,
                item.Key, item.Fit, item.HoldoutFit, item.HoldoutEvaluation, item.TrialCount,
                item.Trials.Select(trial => trial.TrialId).ToArray(),
                item.HoldoutTrials.Select(trial => trial.TrialId).ToArray(),
                item.RepeatErrors.ToArray(), item.IncludedInTable, item.RejectionReason)).ToArray();
            return new PhysBoneCalibrationBuildResult(table, sdkVersion, caseDiagnostics,
                groupDiagnostics, works.Count(item => item.IndexStatus == "complete"), roles);
        }

        /// <summary>Separate holdout path: the calibration-only table is queried and compared.</summary>
        private static PhysBoneCalibrationHoldoutEvaluation EvaluateHoldout(
            PhysBoneResponseTable table, PhysBoneSettingsKey key,
            PhysBoneResponseIdentification.FitResult holdoutFit)
        {
            if (holdoutFit == null || !holdoutFit.IsIdentified || !holdoutFit.A.HasValue ||
                !holdoutFit.B.HasValue)
            {
                return new PhysBoneCalibrationHoldoutEvaluation(string.Empty, false, null, null,
                    holdoutFit?.A, holdoutFit?.B,
                    "The holdout trials were not identified: " +
                    (holdoutFit == null ? "no holdout fit." : holdoutFit.FailureReason));
            }
            PhysBoneResponseQuery query;
            try
            {
                query = table.Query(key);
            }
            catch (Exception exception) when (exception is ArgumentException ||
                                               exception is InvalidOperationException)
            {
                return new PhysBoneCalibrationHoldoutEvaluation(string.Empty, false, null, null,
                    holdoutFit.A, holdoutFit.B, "The table query failed: " + exception.Message);
            }
            if (query == null)
            {
                return new PhysBoneCalibrationHoldoutEvaluation(string.Empty, false, null, null,
                    holdoutFit.A, holdoutFit.B, "The table returned no query result.");
            }
            return new PhysBoneCalibrationHoldoutEvaluation(query.Source.ToString(),
                query.IsAdoptableByDefault, query.A, query.B, holdoutFit.A, holdoutFit.B,
                query.A.HasValue && query.B.HasValue ? string.Empty : query.FailureReason);
        }

        private static void BuildCompleteCase(CaseWork work, string indexSdkVersion,
            string captureJson, PhysBoneCalibrationSplit roles)
        {
            JObject root = ParseObject(captureJson, "capture case " + work.CaseId);
            PhysBoneResponseIdentification.CaptureDocumentData document =
                PhysBoneResponseIdentification.ReadCaptureDocument(root);
            work.CaptureStatus = document.Status;
            if (!string.Equals(document.SchemaVersion, "2.0", StringComparison.Ordinal))
                throw new FormatException("The capture file is not schema 2.0.");
            if (!string.Equals(document.Status, "complete", StringComparison.Ordinal))
                throw new FormatException("The capture file status is not complete.");

            string captureSdkVersion = document.SdkPackageVersion;
            if (!PhysBoneResponseMath.IsKnownSdkVersion(captureSdkVersion))
                throw new FormatException("The capture file SDK package version is missing, unknown, or unavailable.");
            if (!string.IsNullOrWhiteSpace(indexSdkVersion) &&
                !string.Equals(indexSdkVersion, captureSdkVersion, StringComparison.Ordinal))
                throw new FormatException("The capture SDK version does not match the index.");

            JObject[] matchingCases = ((root["cases"] as JArray) ?? new JArray())
                .OfType<JObject>()
                .Where(item => string.Equals(ReadString(item["caseId"]), work.CaseId,
                    StringComparison.Ordinal))
                .ToArray();
            if (matchingCases.Length != 1)
                throw new FormatException("The capture file must contain exactly one matching case definition.");
            JObject captureCase = matchingCases[0];
            if (!string.Equals(ReadString(captureCase["status"]), "complete", StringComparison.Ordinal))
                throw new FormatException("The case definition status is not complete.");

            PhysBoneSettingsKey key = ReadSettingsKey(captureCase, root, captureSdkVersion);
            work.Key = key;
            double restWindow = ReadPositive(root["restStableDurationSeconds"],
                DefaultRestWindowSeconds, "restStableDurationSeconds");
            double noiseFloor = ReadPositiveOrZero(root["restSettleThresholdRadians"],
                DefaultNoiseFloorRadians, "restSettleThresholdRadians");
            var records = new List<SegmentTrialRecord>();
            BuildIdentificationTrials(document, work.CaseId, restWindow, noiseFloor, records);
            work.TrialCount = records.Count;
            if (records.Count == 0)
                throw new FormatException("The complete capture has no usable segment trials.");
            work.RepeatErrors.AddRange(ComputeRepeatErrors(records));

            bool holdoutCase = work.Role == PhysBoneCalibrationSplit.HoldoutRole;
            foreach (SegmentTrialRecord record in records)
            {
                if (holdoutCase || roles.IsHoldoutCondition(record.ConditionId))
                    work.HoldoutTrials.Add(record.Trial);
                else
                    work.Trials.Add(record.Trial);
            }
            if (work.HoldoutTrials.Count > 0)
                work.HoldoutFit = PhysBoneResponseIdentification.Identify(work.HoldoutTrials);
            if (holdoutCase) return;
            if (work.Trials.Count == 0)
                throw new FormatException("Every trial of the case belongs to a holdout condition; no calibration trial remains.");

            work.Fit = PhysBoneResponseIdentification.Identify(work.Trials);
            if (!new PhysBoneCalibrationSample(key, work.Fit).TryValidateTimeStep(out string timeStepReason))
            {
                work.RejectionReason = "The case time step was rejected: " + timeStepReason;
                work.Fit = RejectedFit(work.RejectionReason, key.TimeStepSeconds);
            }
            else if (!work.Fit.Adopted)
            {
                work.RejectionReason = string.IsNullOrWhiteSpace(work.Fit.FailureReason)
                    ? "The case identification was not adopted."
                    : work.Fit.FailureReason;
            }
        }

        /// <summary>
        /// 95% repeat-difference bound per condition and segment (design §4 step 3). Repeats are
        /// aligned by sample index from the input start; the bound is divided by the peak of the
        /// repeat-mean waveform (at least three noise floors) so it is on the waveform-E scale.
        /// </summary>
        private static IEnumerable<PhysBoneCalibrationRepeatDiagnostic> ComputeRepeatErrors(
            IReadOnlyList<SegmentTrialRecord> records)
        {
            var result = new List<PhysBoneCalibrationRepeatDiagnostic>();
            foreach (IGrouping<string, SegmentTrialRecord> group in records
                         .GroupBy(item => item.ConditionId + "\u0001" +
                                          item.SegmentIndex.ToString(CultureInfo.InvariantCulture))
                         .OrderBy(item => item.Key, StringComparer.Ordinal))
            {
                SegmentTrialRecord[] repeats = group.OrderBy(item => item.RepeatIndex).ToArray();
                string conditionId = repeats[0].ConditionId;
                int segmentIndex = repeats[0].SegmentIndex;
                if (repeats.Length < 2)
                {
                    result.Add(new PhysBoneCalibrationRepeatDiagnostic(conditionId, segmentIndex,
                        repeats.Length, null, PhysBoneCalibrationRepeatDiagnostic.UnmeasuredStatus));
                    continue;
                }
                double? bound = RepeatDifferenceBound(repeats);
                string status = !bound.HasValue
                    ? PhysBoneCalibrationRepeatDiagnostic.UnmeasuredStatus
                    : bound.Value > SpringResponseFit.MaximumRepeatError
                        ? PhysBoneCalibrationRepeatDiagnostic.ExceedsCapStatus
                        : PhysBoneCalibrationRepeatDiagnostic.MeasuredStatus;
                result.Add(new PhysBoneCalibrationRepeatDiagnostic(conditionId, segmentIndex,
                    repeats.Length, bound, status));
            }
            return result;
        }

        internal static double? RepeatDifferenceBound(
            IReadOnlyList<IReadOnlyList<PhysBoneResponseIdentification.TangentSample>> repeats,
            double noiseFloorRadians)
        {
            if (repeats == null || repeats.Count < 2 || repeats.Any(item => item == null))
                return null;
            int count = repeats.Min(item => item.Count);
            if (count == 0) return null;
            var differences = new List<double>(count * repeats.Count * (repeats.Count - 1) / 2);
            double peak = 0d;
            for (int sample = 0; sample < count; sample++)
            {
                double meanX = 0d;
                double meanY = 0d;
                for (int repeat = 0; repeat < repeats.Count; repeat++)
                {
                    meanX += repeats[repeat][sample].X;
                    meanY += repeats[repeat][sample].Y;
                }
                meanX /= repeats.Count;
                meanY /= repeats.Count;
                peak = Math.Max(peak, Math.Sqrt(meanX * meanX + meanY * meanY));
                for (int left = 0; left < repeats.Count; left++)
                {
                    for (int right = left + 1; right < repeats.Count; right++)
                    {
                        double dx = repeats[left][sample].X - repeats[right][sample].X;
                        double dy = repeats[left][sample].Y - repeats[right][sample].Y;
                        differences.Add(Math.Sqrt(dx * dx + dy * dy));
                    }
                }
            }
            if (differences.Count == 0 || differences.Any(value => double.IsNaN(value) ||
                                                                  double.IsInfinity(value)))
                return null;
            differences.Sort();
            int rank = Math.Max(1, (int)Math.Ceiling(RepeatPercentile * differences.Count));
            double percentile = differences[rank - 1];
            double scale = Math.Max(peak, 3d * Math.Max(0d, noiseFloorRadians));
            if (!(scale > 0d)) return null;
            return percentile / scale;
        }

        private static double? RepeatDifferenceBound(IReadOnlyList<SegmentTrialRecord> repeats)
        {
            return RepeatDifferenceBound(repeats.Select(item => item.Trial.Samples).ToArray(),
                repeats.Max(item => item.NoiseFloor));
        }

        private static PhysBoneSettingsKey ReadSettingsKey(JObject captureCase,
            JObject root, string sdkVersion)
        {
            PhysBoneVersion version;
            string versionText = ReadString(captureCase["version"]);
            if (versionText == "Version_1_0" || versionText == "1.0")
                version = PhysBoneVersion.V1_0;
            else if (versionText == "Version_1_1" || versionText == "1.1")
                version = PhysBoneVersion.V1_1;
            else
                throw new FormatException("The case has an unsupported PhysBone version: " + versionText);

            PhysBoneIntegration integration;
            string integrationText = ReadString(captureCase["integrationType"]);
            if (integrationText == "Simplified") integration = PhysBoneIntegration.Simplified;
            else if (integrationText == "Advanced") integration = PhysBoneIntegration.Advanced;
            else throw new FormatException("The case has an unsupported integration type.");

            PhysBoneResponseImmobileType immobileType;
            string immobileText = ReadString(captureCase["immobileType"]);
            if (immobileText == "AllMotion") immobileType = PhysBoneResponseImmobileType.AllMotion;
            else if (immobileText == "World") immobileType = PhysBoneResponseImmobileType.World;
            else throw new FormatException("The case has an unsupported immobile type.");

            var key = new PhysBoneSettingsKey(sdkVersion, version, integration,
                ReadRequiredFinite(root["targetStepSeconds"], "targetStepSeconds"),
                ReadRequiredFinite(captureCase["pull"], "pull"),
                ReadRequiredFinite(captureCase["springOrMomentum"], "springOrMomentum"),
                ReadRequiredFinite(captureCase["stiffness"], "stiffness"),
                ReadRequiredFinite(captureCase["gravity"], "gravity"),
                ReadRequiredFinite(captureCase["gravityFalloff"], "gravityFalloff"),
                ReadRequiredFinite(captureCase["immobile"], "immobile"), immobileType);
            if (!key.IsValid) throw new FormatException("The case settings do not form a valid table key.");
            return key;
        }

        private static void BuildIdentificationTrials(
            PhysBoneResponseIdentification.CaptureDocumentData document, string caseId,
            double restWindow, double noiseFloor,
            List<SegmentTrialRecord> destination)
        {
            foreach (PhysBoneResponseIdentification.CaptureTrialData captureTrial in document.Trials)
            {
                PhysBoneResponseIdentification.CaptureSegmentSeries[] segments = captureTrial.Segments
                    .Where(item => string.Equals(item.CaseId, caseId, StringComparison.Ordinal))
                    .OrderBy(item => item.SegmentIndex)
                    .ToArray();
                if (segments.Length == 0)
                    throw new FormatException("Trial " + captureTrial.TrialId +
                                              " has no segments for its case ID.");

                string conditionId = ConditionIdOf(captureTrial);
                foreach (PhysBoneResponseIdentification.CaptureSegmentSeries segment in segments)
                {
                    PhysBoneResponseIdentification.TangentSeries tangent =
                        PhysBoneResponseIdentification.ToTangentAngles(segment.Poses, restWindow);
                    if (!tangent.IsValid)
                        throw new FormatException("Trial " + captureTrial.TrialId + "/segment-" +
                                                  segment.SegmentIndex + " is invalid: " +
                                                  tangent.FailureReason);
                    if (!tangent.RestDirectionStable)
                        throw new FormatException("Trial " + captureTrial.TrialId + "/segment-" +
                                                  segment.SegmentIndex + " has an unstable final rest direction (spread " +
                                                  tangent.RestAngularSpreadRadians.ToString("R",
                                                      CultureInfo.InvariantCulture) + " rad).");
                    double segmentNoise = Math.Max(noiseFloor, tangent.RestAngularSpreadRadians);
                    string trialId = caseId + "/" + captureTrial.TrialId + "/segment-" +
                                     segment.SegmentIndex.ToString(CultureInfo.InvariantCulture);
                    destination.Add(new SegmentTrialRecord
                    {
                        ConditionId = conditionId,
                        RepeatIndex = captureTrial.RepeatIndex,
                        SegmentIndex = segment.SegmentIndex,
                        NoiseFloor = segmentNoise,
                        Trial = new PhysBoneResponseIdentification.Trial(trialId,
                            tangent.Samples, captureTrial.InputEndTimeSeconds, segmentNoise)
                    });
                }
            }
        }

        /// <summary>The capture condition ID, or the trial ID without its <c>_rNN</c> repeat suffix.</summary>
        private static string ConditionIdOf(PhysBoneResponseIdentification.CaptureTrialData trial)
        {
            if (!string.IsNullOrWhiteSpace(trial.ConditionId)) return trial.ConditionId;
            string trialId = trial.TrialId ?? string.Empty;
            int marker = trialId.LastIndexOf("_r", StringComparison.Ordinal);
            if (marker > 0 && marker + 2 < trialId.Length &&
                trialId.Substring(marker + 2).All(char.IsDigit))
                return trialId.Substring(0, marker);
            return trialId;
        }

        private static List<List<CaseWork>> GroupBySettings(IEnumerable<CaseWork> source)
        {
            var groups = new List<List<CaseWork>>();
            foreach (CaseWork item in source.OrderBy(work => work.Key.Value)
                         .ThenBy(work => work.CaseId, StringComparer.Ordinal))
            {
                List<CaseWork> group = groups.FirstOrDefault(values =>
                    values[0].Key.Value.NearlyEquals(item.Key.Value,
                        PhysBoneSettingsKey.SettingRelativeTolerance));
                if (group == null)
                {
                    group = new List<CaseWork>();
                    groups.Add(group);
                }
                group.Add(item);
            }
            return groups;
        }

        private static PhysBoneResponseIdentification.FitResult RejectedFit(
            string reason, double timeStepSeconds)
        {
            string message = string.IsNullOrWhiteSpace(reason)
                ? "The capture case was rejected."
                : reason;
            var failedAxis = new PhysBoneResponseIdentification.AxisFit(false, message,
                null, null, null, null, null);
            return new PhysBoneResponseIdentification.FitResult(false, false, message,
                new[] { message }, null, null, timeStepSeconds, null, null, null, null,
                null, false, null, 0, null, false, null, failedAxis, failedAxis);
        }

        private static JObject ParseObject(string json, string label)
        {
            if (string.IsNullOrWhiteSpace(json))
                throw new FormatException("The " + label + " JSON is empty.");
            using (var textReader = new StringReader(json))
            using (var jsonReader = new JsonTextReader(textReader))
            {
                jsonReader.DateParseHandling = DateParseHandling.None;
                try
                {
                    return JObject.Load(jsonReader);
                }
                catch (JsonException exception)
                {
                    throw new FormatException("The " + label + " JSON is malformed: " +
                                              exception.Message, exception);
                }
            }
        }

        private static void ValidateFileName(string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName) || Path.IsPathRooted(fileName) ||
                fileName.IndexOf('/') >= 0 || fileName.IndexOf('\\') >= 0 ||
                !string.Equals(Path.GetFileName(fileName), fileName, StringComparison.Ordinal))
                throw new FormatException("The index capture fileName must be a plain file name.");
        }

        private static string ReadString(JToken token)
        {
            if (token == null || token.Type == JTokenType.Null) return string.Empty;
            return token.Type == JTokenType.String ? (string)token : token.ToString();
        }

        private static double ReadRequiredFinite(JToken token, string name)
        {
            if (token == null || (token.Type != JTokenType.Float && token.Type != JTokenType.Integer))
                throw new FormatException("The case is missing numeric " + name + ".");
            double value = token.Value<double>();
            if (double.IsNaN(value) || double.IsInfinity(value))
                throw new FormatException("The case value " + name + " is not finite.");
            return value;
        }

        private static double ReadPositive(JToken token, double fallback, string name)
        {
            if (token == null || token.Type == JTokenType.Null) return fallback;
            double value = ReadRequiredFinite(token, name);
            if (value <= 0d) throw new FormatException(name + " must be positive.");
            return value;
        }

        private static double ReadPositiveOrZero(JToken token, double fallback, string name)
        {
            if (token == null || token.Type == JTokenType.Null) return fallback;
            double value = ReadRequiredFinite(token, name);
            if (value < 0d) throw new FormatException(name + " must be non-negative.");
            return value;
        }

        internal static void Save(PhysBoneCalibrationBuildResult result, string outputPath)
        {
            if (result == null) throw new ArgumentNullException(nameof(result));
            if (!PhysBoneResponseOutputPaths.TryNormalize(outputPath,
                    out string normalizedPath, out string reason))
                throw new IOException("Calibration table output was rejected: " + reason);

            string directory = Path.GetDirectoryName(normalizedPath);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            string temporaryPath = normalizedPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temporaryPath, result.ToJson(), new UTF8Encoding(false));
                if (File.Exists(normalizedPath))
                    File.Replace(temporaryPath, normalizedPath, null);
                else
                    File.Move(temporaryPath, normalizedPath);
            }
            finally
            {
                if (File.Exists(temporaryPath))
                {
                    try { File.Delete(temporaryPath); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
        }
    }
}
