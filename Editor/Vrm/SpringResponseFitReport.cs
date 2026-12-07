using System;
using System.Collections.Generic;
using System.Linq;
using AvatarTransmute.ThirdParty.Newtonsoft.Json.Linq;

namespace AvatarTransmute.Vrm
{
    /// <summary>Structured comparison output for one fitted spring chain.</summary>
    internal sealed class SpringResponseFitReport
    {
        internal int ChainId { get; }
        internal string SdkVersion { get; }
        internal string LookupType { get; }
        internal string PoleConfidence { get; }
        internal string FallbackReason { get; }
        internal bool UsedLegacy { get; }
        internal double? TargetA { get; }
        internal double? TargetB { get; }
        internal SpringResponseFit.CandidateEvaluation Legacy { get; }
        internal SpringResponseFit.CandidateEvaluation Selected { get; }
        internal IReadOnlyList<SpringResponseFit.RejectedCenter> RejectedCenters { get; }
        internal IReadOnlyList<SpringResponseFit.CandidateEvaluation> Evaluations { get; }
        internal IReadOnlyList<SpringResponseFit.CandidateEvaluation> CenterCandidates { get; }
        internal double? TargetTimeStepSeconds { get; private set; }
        internal double? TargetStaticAngleRadians { get; private set; }
        internal string PoleStepPolicy { get; private set; } = string.Empty;
        internal IReadOnlyList<string> SearchDiagnostics { get; private set; } = Array.Empty<string>();
        internal double? ApproximationError { get; private set; }
        internal string ApproximationCalibrationScope { get; private set; } = string.Empty;
        internal IReadOnlyList<string> CalibrationWarnings { get; private set; } = Array.Empty<string>();
        internal IReadOnlyList<SpringResponseFit.Waveform> TargetWaveforms { get; private set; } =
            Array.Empty<SpringResponseFit.Waveform>();

        private SpringResponseFitReport(int chainId, string sdkVersion, string lookupType,
            string poleConfidence, string fallbackReason, bool usedLegacy,
            double? targetA, double? targetB,
            SpringResponseFit.CandidateEvaluation legacy,
            SpringResponseFit.CandidateEvaluation selected,
            IReadOnlyList<SpringResponseFit.RejectedCenter> rejectedCenters,
            IReadOnlyList<SpringResponseFit.CandidateEvaluation> evaluations,
            IReadOnlyList<SpringResponseFit.CandidateEvaluation> centerCandidates)
        {
            ChainId = chainId;
            SdkVersion = sdkVersion ?? string.Empty;
            LookupType = lookupType ?? string.Empty;
            PoleConfidence = poleConfidence ?? string.Empty;
            FallbackReason = fallbackReason ?? string.Empty;
            UsedLegacy = usedLegacy;
            TargetA = targetA;
            TargetB = targetB;
            Legacy = legacy;
            Selected = selected;
            RejectedCenters = rejectedCenters ?? Array.Empty<SpringResponseFit.RejectedCenter>();
            Evaluations = evaluations ?? Array.Empty<SpringResponseFit.CandidateEvaluation>();
            CenterCandidates = centerCandidates ?? Array.Empty<SpringResponseFit.CandidateEvaluation>();
        }

        internal static SpringResponseFitReport Create(int chainId,
            SpringResponseFit.FitResult result, string sdkVersion)
        {
            if (result == null) throw new ArgumentNullException(nameof(result));
            var bestPerCenter = result.Evaluations
                .GroupBy(item => item.Center.NodeId)
                .Select(group => group.OrderBy(item => item.IsEligible ? 0 : 1)
                    .ThenBy(item => item.ObjectiveMaximumE)
                    .ThenBy(item => item.ObjectiveMeanE)
                    .ThenBy(item => item.ReleaseObjective)
                    .ThenBy(item => item.Coefficients.Stiffness)
                    .First())
                .OrderBy(item => item.Center.NodeId)
                .ToArray();
            var report = new SpringResponseFitReport(chainId, sdkVersion,
                result.Source.ToString(), result.PoleConfidence?.ToString(),
                result.FallbackReason, result.UsedLegacy, result.TargetA, result.TargetB,
                result.Legacy, result.Selected, result.RejectedCenters, result.Evaluations,
                bestPerCenter);
            SpringResponseFit.Target target = result.FitTarget;
            report.TargetTimeStepSeconds = target?.TimeStepSeconds;
            report.TargetStaticAngleRadians = target?.TargetStaticAngleRadians;
            report.PoleStepPolicy = result.PoleStepPolicy;
            report.SearchDiagnostics = result.SearchDiagnostics;
            report.ApproximationError = target?.ApproximationError;
            report.ApproximationCalibrationScope = target?.ApproximationCalibrationScope ?? string.Empty;
            report.CalibrationWarnings = target?.CalibrationWarnings ?? Array.Empty<string>();
            report.TargetWaveforms = target?.Waveforms ?? Array.Empty<SpringResponseFit.Waveform>();
            return report;
        }

        internal JObject ToJson()
        {
            var candidates = new JArray();
            foreach (SpringResponseFit.CandidateEvaluation candidate in CenterCandidates)
                candidates.Add(EvaluationToJson(candidate));
            var evaluations = new JArray();
            foreach (SpringResponseFit.CandidateEvaluation candidate in Evaluations)
                evaluations.Add(EvaluationToJson(candidate));
            var rejectedCenters = new JArray();
            foreach (SpringResponseFit.RejectedCenter center in RejectedCenters)
            {
                rejectedCenters.Add(new JObject
                {
                    ["nodeId"] = center.NodeId,
                    ["reason"] = center.Reason
                });
            }

            return new JObject
            {
                ["chainId"] = ChainId,
                ["sdkVersion"] = SdkVersion,
                ["tableLookup"] = LookupType,
                ["poleConfidence"] = PoleConfidence,
                ["fallbackReason"] = FallbackReason,
                ["usedLegacy"] = UsedLegacy,
                ["targetA"] = NullableToken(TargetA),
                ["targetB"] = NullableToken(TargetB),
                ["legacy"] = EvaluationToJson(Legacy),
                ["selected"] = EvaluationToJson(Selected),
                ["centerCandidates"] = candidates,
                ["rejectedCenters"] = rejectedCenters,
                ["evaluations"] = evaluations,
                ["targetTimeStepSeconds"] = NullableToken(TargetTimeStepSeconds),
                ["targetStaticAngleRadians"] = NullableToken(TargetStaticAngleRadians),
                ["poleStepPolicy"] = PoleStepPolicy,
                ["searchDiagnostics"] = new JArray(SearchDiagnostics.Select(item => new JValue(item))),
                ["approximationError"] = NullableToken(ApproximationError),
                ["approximationCalibrationScope"] = ApproximationCalibrationScope,
                ["calibrationWarnings"] = new JArray(CalibrationWarnings.Select(item => new JValue(item))),
                ["targetWaveforms"] = TargetWaveformsToJson(TargetWaveforms)
            };
        }

        private static JArray TargetWaveformsToJson(
            IReadOnlyList<SpringResponseFit.Waveform> waveforms)
        {
            var result = new JArray();
            for (int index = 0; index < waveforms.Count; index++)
            {
                SpringResponseFit.Waveform waveform = waveforms[index];
                double? repeat = waveform.RepeatError95Percent;
                result.Add(new JObject
                {
                    ["index"] = index,
                    ["channel"] = waveform.Channel.ToString(),
                    ["sampleCount"] = waveform.Frames.Count,
                    ["inputEndTimeSeconds"] = FiniteToken(waveform.InputEndTimeSeconds),
                    ["noiseFloorNormalized"] = FiniteToken(waveform.NoiseFloorNormalized),
                    ["repeatError95Percent"] = NullableToken(repeat),
                    ["repeatErrorStatus"] = !repeat.HasValue
                        ? "unmeasured"
                        : repeat.Value > SpringResponseFit.MaximumRepeatError
                            ? "exceeds-cap"
                            : "measured",
                    ["initialCurrent"] = new JArray(waveform.InitialCurrent.X, waveform.InitialCurrent.Y),
                    ["initialPrevious"] = new JArray(waveform.InitialPrevious.X, waveform.InitialPrevious.Y),
                    ["hasSegmentInitialState"] = waveform.InitialSegmentCurrent.Count > 0
                });
            }
            return result;
        }

        private static JObject EvaluationToJson(SpringResponseFit.CandidateEvaluation item)
        {
            if (item == null) return null;
            return new JObject
            {
                ["centerNodeId"] = item.Center.NodeId,
                ["centerKind"] = item.Center.Kind.ToString(),
                ["hasCenter"] = item.Center.HasCenter,
                ["transportsRootTranslation"] = item.Center.TransportsRootTranslation,
                ["transportsParentRotation"] = item.Center.TransportsParentRotation,
                ["fixedByExplicitSetting"] = item.Center.IsFixedByExplicitSetting,
                ["centerHasRestPosition"] = item.Center.HasRestPosition,
                ["centerOffsetFromParentPivot"] = VectorToken(item.Center.OffsetFromParentPivot),
                ["stiffness"] = item.Coefficients.Stiffness,
                ["drag"] = item.Coefficients.Drag,
                ["gravity"] = item.Coefficients.Gravity,
                ["segmentCoefficients"] = new JArray(item.SegmentCoefficients.Select(coefficients =>
                    (JToken)new JObject
                    {
                        ["stiffness"] = FiniteToken(coefficients.Stiffness),
                        ["drag"] = FiniteToken(coefficients.Drag),
                        ["gravity"] = FiniteToken(coefficients.Gravity)
                    })),
                ["staticAngleRadians"] = FiniteToken(item.StaticAngleRadians),
                ["staticAngleError"] = FiniteToken(item.StaticAngleError),
                ["objectiveMaximumE"] = FiniteToken(item.ObjectiveMaximumE),
                ["objectiveMeanE"] = FiniteToken(item.ObjectiveMeanE),
                ["releaseMaximumE"] = FiniteToken(item.ReleaseMaximumE),
                ["releaseMeanE"] = FiniteToken(item.ReleaseMeanE),
                ["releaseObjective"] = FiniteToken(item.ReleaseObjective),
                ["rootTransMaximumE"] = FiniteToken(item.RootTranslationMaximumE),
                ["rootTransMeanE"] = FiniteToken(item.RootTranslationMeanE),
                ["parentRotMaximumE"] = FiniteToken(item.ParentRotationMaximumE),
                ["parentRotMeanE"] = FiniteToken(item.ParentRotationMeanE),
                ["waveformErrors"] = new JArray(item.WaveformErrors.Select(FiniteToken)),
                ["waveformDiagnostics"] = new JArray(item.WaveformDiagnostics.Select(DiagnosticToJson)),
                ["valid"] = item.IsValid,
                ["stable"] = item.IsStable,
                ["eligible"] = item.IsEligible,
                ["rejectionReasons"] = new JArray(item.RejectionReasons.Select(reason => new JValue(reason))),
                ["diagnostics"] = new JArray(item.Diagnostics.Select(reason => new JValue(reason)))
            };
        }

        private static JToken DiagnosticToJson(SpringResponseFit.WaveformDiagnostic diagnostic)
        {
            if (diagnostic == null) return JValue.CreateNull();
            return new JObject
            {
                ["index"] = diagnostic.Index,
                ["channel"] = diagnostic.Channel.ToString(),
                ["e"] = FiniteToken(diagnostic.Error),
                ["peakTarget"] = FiniteToken(diagnostic.PeakTarget),
                ["peakOutput"] = FiniteToken(diagnostic.PeakOutput),
                ["peakTargetDirection"] = VectorToken(diagnostic.PeakTargetDirection),
                ["peakOutputDirection"] = VectorToken(diagnostic.PeakOutputDirection),
                ["peakTargetTimeSeconds"] = FiniteToken(diagnostic.PeakTargetTimeSeconds),
                ["peakOutputTimeSeconds"] = FiniteToken(diagnostic.PeakOutputTimeSeconds),
                ["phaseLagSeconds"] = NullableToken(diagnostic.PhaseLagSeconds),
                ["targetSettlingTimeSeconds"] = NullableToken(diagnostic.TargetSettlingTimeSeconds),
                ["outputSettlingTimeSeconds"] = NullableToken(diagnostic.OutputSettlingTimeSeconds),
                ["repeatError95Percent"] = NullableToken(diagnostic.RepeatError95Percent),
                ["determined"] = diagnostic.IsDetermined,
                ["status"] = diagnostic.Status
            };
        }

        private static JToken VectorToken(SpringVec3 value)
        {
            return value.IsFinite
                ? new JArray(value.X, value.Y, value.Z)
                : (JToken)JValue.CreateNull();
        }

        private static JToken FiniteToken(double value)
        {
            return double.IsNaN(value) || double.IsInfinity(value)
                ? JValue.CreateNull()
                : new JValue(value);
        }

        private static JToken NullableToken(double? value)
        {
            return value.HasValue ? FiniteToken(value.Value) : JValue.CreateNull();
        }
    }
}
