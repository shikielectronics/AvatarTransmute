using System;
using System.Collections.Generic;
using System.Linq;
using AvatarTransmute;

namespace AvatarTransmute.Vrm
{
    /// <summary>Scene-independent VRM1 spring parameter and center search.</summary>
    internal static class SpringResponseFit
    {
        internal const double ReferenceStepSeconds = 1d / 60d;
        internal const double MinimumSegmentLengthMetres = 1e-6d;
        internal const double MinimumRestDisplacementMetres = 1e-4d;
        internal const double MaximumRepeatError = 0.02d;
        internal const int CoordinateSearchPasses = 6;
        internal const int CoordinateSearchSeedCount = 3;
        /// <summary>Design §4 step 2: VRM1 multi-segment root-to-tip coordinate updates (at most two sweeps).</summary>
        internal const int RootToTipCoordinateSweeps = 2;
        internal const double BoundaryWarningTolerance = 1e-9d;
        internal const double StaticAngleNormalizationRadians = 5d * Math.PI / 180d;
        internal const string PoleStepDirect = "direct-reference-step";
        internal const string PoleStepConverted = "converted-observed-step-to-reference-step";
        internal const string PoleStepNotExtrapolated = "not-extrapolated";

        private static readonly double[] GridFractions = { 0d, 1d / 16d, 1d / 4d, 1d / 2d, 1d };
        private static readonly double[] DragGrid = { 0d, 0.25d, 0.5d, 0.75d, 1d };
        private static readonly double[,] MultiSegmentTaperScales =
        {
            { 1.5d, 0.5d },
            { 2.0d, 0.35d },
            { 0.5d, 1.5d },
            { 0.35d, 2.0d }
        };

        internal enum InputChannel
        {
            RootTranslation,
            ParentRotation,
            Release
        }

        internal enum TargetSource
        {
            Uncalibrated,
            DirectMeasurement,
            InRangeInterpolation,
            Approximation
        }

        internal enum CenterKind
        {
            Existing,
            None,
            AvatarRoot,
            AttachmentParent,
            Hips,
            Ancestor,
            ExplicitAvatarRoot
        }

        internal readonly struct Frame
        {
            internal readonly double TimeSeconds;
            internal readonly SpringVec3 RootTranslation;
            internal readonly SpringQuat ParentRotation;
            internal readonly PhysBoneAngleVector SourceInput;
            internal readonly PhysBoneAngleVector GravityTangent;
            internal readonly SpringVec3 TargetNormalizedOffset;

            internal Frame(double timeSeconds, SpringVec3 rootTranslation,
                SpringQuat parentRotation, PhysBoneAngleVector sourceInput,
                PhysBoneAngleVector gravityTangent, SpringVec3 targetNormalizedOffset)
            {
                TimeSeconds = timeSeconds;
                RootTranslation = rootTranslation;
                ParentRotation = parentRotation;
                SourceInput = sourceInput;
                GravityTangent = gravityTangent;
                TargetNormalizedOffset = targetNormalizedOffset;
            }

            internal Frame WithTarget(SpringVec3 targetNormalizedOffset)
            {
                return new Frame(TimeSeconds, RootTranslation, ParentRotation, SourceInput,
                    GravityTangent, targetNormalizedOffset);
            }
        }

        internal sealed class Waveform
        {
            internal InputChannel Channel { get; }
            internal IReadOnlyList<Frame> Frames { get; }
            internal double InputEndTimeSeconds { get; }
            internal double NoiseFloorNormalized { get; }
            internal PhysBoneAngleVector InitialCurrent { get; }
            internal PhysBoneAngleVector InitialPrevious { get; }
            internal double? RepeatError95Percent { get; }
            internal IReadOnlyList<PhysBoneAngleVector> InitialSegmentCurrent { get; }
            internal IReadOnlyList<PhysBoneAngleVector> InitialSegmentPrevious { get; }

            internal Waveform(InputChannel channel, IReadOnlyList<Frame> frames,
                double inputEndTimeSeconds, double noiseFloorNormalized = 0d,
                PhysBoneAngleVector initialCurrent = default(PhysBoneAngleVector),
                PhysBoneAngleVector initialPrevious = default(PhysBoneAngleVector))
                : this(channel, frames, inputEndTimeSeconds, noiseFloorNormalized,
                    initialCurrent, initialPrevious, null, null, null)
            {
            }

            internal Waveform(InputChannel channel, IReadOnlyList<Frame> frames,
                double inputEndTimeSeconds, double noiseFloorNormalized,
                PhysBoneAngleVector initialCurrent, PhysBoneAngleVector initialPrevious,
                double? repeatError95Percent,
                IReadOnlyList<PhysBoneAngleVector> initialSegmentCurrent = null,
                IReadOnlyList<PhysBoneAngleVector> initialSegmentPrevious = null)
            {
                Channel = channel;
                Frames = frames == null ? Array.Empty<Frame>() : frames.ToArray();
                InputEndTimeSeconds = inputEndTimeSeconds;
                NoiseFloorNormalized = noiseFloorNormalized;
                InitialCurrent = initialCurrent;
                InitialPrevious = initialPrevious;
                RepeatError95Percent = repeatError95Percent;
                InitialSegmentCurrent = initialSegmentCurrent == null
                    ? Array.Empty<PhysBoneAngleVector>()
                    : initialSegmentCurrent.ToArray();
                InitialSegmentPrevious = initialSegmentPrevious == null
                    ? Array.Empty<PhysBoneAngleVector>()
                    : initialSegmentPrevious.ToArray();
            }
        }

        internal sealed class ChainShape
        {
            internal IReadOnlyList<double> SegmentLengthsMetres { get; }
            internal IReadOnlyList<SpringQuat> SegmentLocalRotations { get; }
            internal SpringVec3 LocalBoneAxis { get; }
            internal SpringVec3 LocalTangentX { get; }
            internal SpringVec3 LocalTangentY { get; }
            internal SpringVec3 ParentPivot { get; }
            internal SpringVec3 LeverArm { get; }
            internal SpringVec3 GravityDirection { get; }
            internal double ScalingFactor { get; }
            internal double HipsHeadLengthMetres { get; }
            internal double ChainLengthMetres { get; }
            internal double ReferenceLengthMetres { get; }

            internal ChainShape(IReadOnlyList<double> segmentLengthsMetres,
                SpringVec3 localBoneAxis, SpringVec3 parentPivot, SpringVec3 leverArm,
                SpringVec3 gravityDirection, double scalingFactor,
                double hipsHeadLengthMetres = 0d)
                : this(segmentLengthsMetres, localBoneAxis, parentPivot, leverArm,
                    gravityDirection, scalingFactor, hipsHeadLengthMetres, null)
            {
            }

            internal ChainShape(IReadOnlyList<double> segmentLengthsMetres,
                SpringVec3 localBoneAxis, SpringVec3 parentPivot, SpringVec3 leverArm,
                SpringVec3 gravityDirection, double scalingFactor,
                double hipsHeadLengthMetres, IReadOnlyList<SpringQuat> segmentLocalRotations)
            {
                SegmentLengthsMetres = segmentLengthsMetres == null
                    ? Array.Empty<double>()
                    : segmentLengthsMetres.ToArray();
                SegmentLocalRotations = segmentLocalRotations == null
                    ? Enumerable.Repeat(SpringQuat.Identity, SegmentLengthsMetres.Count).ToArray()
                    : segmentLocalRotations.ToArray();
                LocalBoneAxis = localBoneAxis;
                ParentPivot = parentPivot;
                LeverArm = leverArm;
                GravityDirection = gravityDirection;
                ScalingFactor = scalingFactor;
                HipsHeadLengthMetres = hipsHeadLengthMetres;

                double total = 0d;
                double minimum = double.PositiveInfinity;
                foreach (double length in SegmentLengthsMetres)
                {
                    total += length;
                    minimum = Math.Min(minimum, length);
                }
                ChainLengthMetres = total;
                ReferenceLengthMetres = minimum;

                SpringVec3 axis = localBoneAxis.NormalizedSafe();
                SpringVec3 seed = Math.Abs(axis.Y) < 0.9d
                    ? new SpringVec3(0d, 1d, 0d)
                    : new SpringVec3(1d, 0d, 0d);
                LocalTangentX = SpringVec3.Cross(axis, seed).NormalizedSafe();
                LocalTangentY = SpringVec3.Cross(axis, LocalTangentX).NormalizedSafe();
            }
        }

        internal readonly struct Coefficients
        {
            internal readonly double Stiffness;
            internal readonly double Drag;
            internal readonly double Gravity;

            internal Coefficients(double stiffness, double drag, double gravity)
            {
                Stiffness = stiffness;
                Drag = drag;
                Gravity = gravity;
            }
        }

        internal readonly struct CenterCandidate
        {
            internal readonly int NodeId;
            internal readonly CenterKind Kind;
            internal readonly bool HasCenter;
            internal readonly bool TransportsRootTranslation;
            internal readonly bool TransportsParentRotation;
            internal readonly bool IsFixedByExplicitSetting;
            internal readonly SpringVec3 OffsetFromParentPivot;
            internal readonly bool HasRestPosition;

            internal CenterCandidate(int nodeId, CenterKind kind, bool hasCenter,
                bool transportsRootTranslation, bool transportsParentRotation,
                bool isFixedByExplicitSetting = false, SpringVec3 offsetFromParentPivot = default(SpringVec3))
                : this(nodeId, kind, hasCenter, transportsRootTranslation,
                    transportsParentRotation, isFixedByExplicitSetting,
                    offsetFromParentPivot, true)
            {
            }

            internal CenterCandidate(int nodeId, CenterKind kind, bool hasCenter,
                bool transportsRootTranslation, bool transportsParentRotation,
                bool isFixedByExplicitSetting, SpringVec3 offsetFromParentPivot,
                bool hasRestPosition)
            {
                NodeId = nodeId;
                Kind = kind;
                HasCenter = hasCenter;
                TransportsRootTranslation = transportsRootTranslation;
                TransportsParentRotation = transportsParentRotation;
                IsFixedByExplicitSetting = isFixedByExplicitSetting;
                OffsetFromParentPivot = offsetFromParentPivot;
                HasRestPosition = !hasCenter || hasRestPosition;
            }
        }

        internal sealed class Target
        {
            internal string SdkVersion { get; }
            internal TargetSource Source { get; }
            internal IReadOnlyList<Waveform> Waveforms { get; }
            internal PhysBoneResponseQuery Query { get; }
            internal double? A { get; }
            internal double? B { get; }
            internal double? TimeStepSeconds { get; }
            internal double? TargetStaticAngleRadians { get; }
            internal double? ApproximationError { get; }
            internal string ApproximationCalibrationScope { get; }
            internal IReadOnlyList<string> CalibrationWarnings { get; }
            internal string PoleStepPolicy { get; }

            internal Target(string sdkVersion, TargetSource source,
                IReadOnlyList<Waveform> waveforms, PhysBoneResponseQuery query = null,
                double? a = null, double? b = null, double? timeStepSeconds = null,
                double? targetStaticAngleRadians = null)
                : this(sdkVersion, source, waveforms, query, a, b, timeStepSeconds,
                    targetStaticAngleRadians, null, null, null, "observed-step")
            {
            }

            internal Target(string sdkVersion, TargetSource source,
                IReadOnlyList<Waveform> waveforms, PhysBoneResponseQuery query,
                double? a, double? b, double? timeStepSeconds,
                double? targetStaticAngleRadians, double? approximationError,
                string approximationCalibrationScope, IReadOnlyList<string> calibrationWarnings,
                string poleStepPolicy)
            {
                SdkVersion = sdkVersion ?? string.Empty;
                Source = source;
                Waveforms = waveforms == null ? Array.Empty<Waveform>() : waveforms.ToArray();
                Query = query;
                A = a;
                B = b;
                TimeStepSeconds = timeStepSeconds;
                TargetStaticAngleRadians = targetStaticAngleRadians;
                ApproximationError = approximationError;
                ApproximationCalibrationScope = approximationCalibrationScope ?? string.Empty;
                CalibrationWarnings = calibrationWarnings == null
                    ? Array.Empty<string>()
                    : calibrationWarnings.ToArray();
                PoleStepPolicy = poleStepPolicy ?? string.Empty;
            }
        }

        internal sealed class FitRequest
        {
            internal Target Target { get; }
            internal ChainShape Shape { get; }
            internal Coefficients LegacyCoefficients { get; }
            internal IReadOnlyList<Coefficients> LegacySegmentCoefficients { get; }
            internal CenterCandidate LegacyCenter { get; }
            internal IReadOnlyList<CenterCandidate> Centers { get; }
            internal IReadOnlyList<RejectedCenter> RejectedCenters { get; }

            internal FitRequest(Target target, ChainShape shape, Coefficients legacyCoefficients,
                CenterCandidate legacyCenter, IReadOnlyList<CenterCandidate> centers,
                IReadOnlyList<RejectedCenter> rejectedCenters = null)
                : this(target, shape, RepeatCoefficients(legacyCoefficients,
                    shape == null ? 0 : shape.SegmentLengthsMetres.Count), legacyCenter,
                    centers, rejectedCenters)
            {
            }

            internal FitRequest(Target target, ChainShape shape,
                IReadOnlyList<Coefficients> legacySegmentCoefficients,
                CenterCandidate legacyCenter, IReadOnlyList<CenterCandidate> centers,
                IReadOnlyList<RejectedCenter> rejectedCenters = null)
            {
                Target = target;
                Shape = shape;
                LegacySegmentCoefficients = legacySegmentCoefficients == null
                    ? Array.Empty<Coefficients>()
                    : legacySegmentCoefficients.ToArray();
                LegacyCoefficients = LegacySegmentCoefficients.Count == 0
                    ? default(Coefficients)
                    : LegacySegmentCoefficients[0];
                LegacyCenter = legacyCenter;
                Centers = centers == null ? Array.Empty<CenterCandidate>() : centers.ToArray();
                RejectedCenters = rejectedCenters == null
                    ? Array.Empty<RejectedCenter>()
                    : rejectedCenters.ToArray();
            }

            private static IReadOnlyList<Coefficients> RepeatCoefficients(
                Coefficients coefficients, int count)
            {
                return Enumerable.Repeat(coefficients, count).ToArray();
            }
        }

        internal sealed class NodeHierarchy
        {
            internal IReadOnlyList<int> ParentIndices { get; }
            internal IReadOnlyList<bool> TransportsRootTranslation { get; }
            internal IReadOnlyList<bool> TransportsParentRotation { get; }
            internal IReadOnlyList<SpringVec3> RestPositionsFromParentPivot { get; }
            internal int FirstJointIndex { get; }
            internal int CurrentCenterIndex { get; }
            internal int AvatarRootIndex { get; }
            internal int AttachmentParentIndex { get; }
            internal int HipsIndex { get; }
            internal IReadOnlyList<int> OtherSpringJointIndices { get; }
            internal bool ExplicitSpringCenterAtAvatarRoot { get; }

            internal NodeHierarchy(IReadOnlyList<int> parentIndices,
                IReadOnlyList<bool> transportsRootTranslation,
                IReadOnlyList<bool> transportsParentRotation,
                int firstJointIndex, int currentCenterIndex, int avatarRootIndex,
                int attachmentParentIndex, int hipsIndex,
                IReadOnlyList<int> otherSpringJointIndices,
                bool explicitSpringCenterAtAvatarRoot)
                : this(parentIndices, transportsRootTranslation, transportsParentRotation,
                    firstJointIndex, currentCenterIndex, avatarRootIndex,
                    attachmentParentIndex, hipsIndex, otherSpringJointIndices,
                    explicitSpringCenterAtAvatarRoot, null)
            {
            }

            internal NodeHierarchy(IReadOnlyList<int> parentIndices,
                IReadOnlyList<bool> transportsRootTranslation,
                IReadOnlyList<bool> transportsParentRotation,
                int firstJointIndex, int currentCenterIndex, int avatarRootIndex,
                int attachmentParentIndex, int hipsIndex,
                IReadOnlyList<int> otherSpringJointIndices,
                bool explicitSpringCenterAtAvatarRoot,
                IReadOnlyList<SpringVec3> restPositionsFromParentPivot)
            {
                ParentIndices = parentIndices == null ? Array.Empty<int>() : parentIndices.ToArray();
                TransportsRootTranslation = transportsRootTranslation == null
                    ? Array.Empty<bool>()
                    : transportsRootTranslation.ToArray();
                TransportsParentRotation = transportsParentRotation == null
                    ? Array.Empty<bool>()
                    : transportsParentRotation.ToArray();
                RestPositionsFromParentPivot = restPositionsFromParentPivot == null
                    ? Array.Empty<SpringVec3>()
                    : restPositionsFromParentPivot.ToArray();
                FirstJointIndex = firstJointIndex;
                CurrentCenterIndex = currentCenterIndex;
                AvatarRootIndex = avatarRootIndex;
                AttachmentParentIndex = attachmentParentIndex;
                HipsIndex = hipsIndex;
                OtherSpringJointIndices = otherSpringJointIndices == null
                    ? Array.Empty<int>()
                    : otherSpringJointIndices.ToArray();
                ExplicitSpringCenterAtAvatarRoot = explicitSpringCenterAtAvatarRoot;
            }
        }

        internal sealed class RejectedCenter
        {
            internal int NodeId { get; }
            internal string Reason { get; }

            internal RejectedCenter(int nodeId, string reason)
            {
                NodeId = nodeId;
                Reason = reason ?? string.Empty;
            }
        }

        internal sealed class WaveformDiagnostic
        {
            internal int Index { get; }
            internal InputChannel Channel { get; }
            internal double Error { get; }
            internal double PeakTarget { get; }
            internal double PeakOutput { get; }
            internal SpringVec3 PeakTargetDirection { get; }
            internal SpringVec3 PeakOutputDirection { get; }
            internal double PeakTargetTimeSeconds { get; }
            internal double PeakOutputTimeSeconds { get; }
            internal double? PhaseLagSeconds { get; }
            internal double? TargetSettlingTimeSeconds { get; }
            internal double? OutputSettlingTimeSeconds { get; }
            internal double? RepeatError95Percent { get; }
            internal bool IsDetermined { get; }
            internal string Status { get; }

            internal WaveformDiagnostic(int index, InputChannel channel, double error,
                double peakTarget, double peakOutput, SpringVec3 peakTargetDirection,
                SpringVec3 peakOutputDirection, double peakTargetTimeSeconds,
                double peakOutputTimeSeconds, double? phaseLagSeconds,
                double? targetSettlingTimeSeconds, double? outputSettlingTimeSeconds,
                double? repeatError95Percent, bool isDetermined, string status)
            {
                Index = index;
                Channel = channel;
                Error = error;
                PeakTarget = peakTarget;
                PeakOutput = peakOutput;
                PeakTargetDirection = peakTargetDirection;
                PeakOutputDirection = peakOutputDirection;
                PeakTargetTimeSeconds = peakTargetTimeSeconds;
                PeakOutputTimeSeconds = peakOutputTimeSeconds;
                PhaseLagSeconds = phaseLagSeconds;
                TargetSettlingTimeSeconds = targetSettlingTimeSeconds;
                OutputSettlingTimeSeconds = outputSettlingTimeSeconds;
                RepeatError95Percent = repeatError95Percent;
                IsDetermined = isDetermined;
                Status = status ?? string.Empty;
            }
        }

        internal sealed class CandidateEnumeration
        {
            internal IReadOnlyList<CenterCandidate> Candidates { get; }
            internal IReadOnlyList<RejectedCenter> Rejected { get; }
            internal string FailureReason { get; }

            internal CandidateEnumeration(IReadOnlyList<CenterCandidate> candidates,
                IReadOnlyList<RejectedCenter> rejected, string failureReason = null)
            {
                Candidates = candidates ?? Array.Empty<CenterCandidate>();
                Rejected = rejected ?? Array.Empty<RejectedCenter>();
                FailureReason = failureReason ?? string.Empty;
            }
        }

        internal sealed class CandidateEvaluation
        {
            internal CenterCandidate Center { get; }
            internal Coefficients Coefficients { get; }
            internal IReadOnlyList<Coefficients> SegmentCoefficients { get; }
            internal bool IsValid { get; }
            internal bool IsStable { get; }
            internal bool IsEligible { get; }
            internal double RootTranslationMaximumE { get; }
            internal double RootTranslationMeanE { get; }
            internal double ParentRotationMaximumE { get; }
            internal double ParentRotationMeanE { get; }
            internal double ReleaseMaximumE { get; }
            internal double ReleaseMeanE { get; }
            internal double StaticAngleRadians { get; }
            internal double StaticAngleError { get; }
            /// <summary>Design §4 step 4 primary key: maximum of the root_trans / parent_rot E.</summary>
            internal double ObjectiveMaximumE { get; }
            /// <summary>Design §4 step 4 secondary key: mean of the root_trans / parent_rot E.</summary>
            internal double ObjectiveMeanE { get; }
            /// <summary>Design §4 step 4 tertiary key: unforced release E plus the static-angle error (5° normalized).</summary>
            internal double ReleaseObjective { get; }
            internal bool HasReleaseEvaluation { get; }
            internal IReadOnlyList<double> WaveformErrors { get; }
            internal IReadOnlyList<WaveformDiagnostic> WaveformDiagnostics { get; }
            internal IReadOnlyList<string> RejectionReasons { get; }
            internal IReadOnlyList<string> Diagnostics { get; }

            /// <summary>U4a-compatible single-coefficient constructor (no release waveform).</summary>
            internal CandidateEvaluation(CenterCandidate center, Coefficients coefficients,
                bool isValid, bool isStable, bool isEligible,
                double rootTranslationMaximumE, double rootTranslationMeanE,
                double parentRotationMaximumE, double parentRotationMeanE,
                double staticAngleRadians, double staticAngleError,
                IReadOnlyList<double> waveformErrors,
                IReadOnlyList<string> rejectionReasons, IReadOnlyList<string> diagnostics)
                : this(center, new[] { coefficients }, isValid, isStable, isEligible,
                    rootTranslationMaximumE, rootTranslationMeanE,
                    parentRotationMaximumE, parentRotationMeanE,
                    double.NaN, double.NaN, staticAngleRadians, staticAngleError,
                    waveformErrors, null, rejectionReasons, diagnostics)
            {
            }

            internal CandidateEvaluation(CenterCandidate center,
                IReadOnlyList<Coefficients> segmentCoefficients,
                bool isValid, bool isStable, bool isEligible,
                double rootTranslationMaximumE, double rootTranslationMeanE,
                double parentRotationMaximumE, double parentRotationMeanE,
                double releaseMaximumE, double releaseMeanE,
                double staticAngleRadians, double staticAngleError,
                IReadOnlyList<double> waveformErrors,
                IReadOnlyList<WaveformDiagnostic> waveformDiagnostics,
                IReadOnlyList<string> rejectionReasons, IReadOnlyList<string> diagnostics)
            {
                Center = center;
                SegmentCoefficients = segmentCoefficients ?? Array.Empty<Coefficients>();
                Coefficients = SegmentCoefficients.Count == 0
                    ? default(Coefficients)
                    : SegmentCoefficients[0];
                IsValid = isValid;
                IsStable = isStable;
                IsEligible = isEligible;
                RootTranslationMaximumE = rootTranslationMaximumE;
                RootTranslationMeanE = rootTranslationMeanE;
                ParentRotationMaximumE = parentRotationMaximumE;
                ParentRotationMeanE = parentRotationMeanE;
                ReleaseMaximumE = releaseMaximumE;
                ReleaseMeanE = releaseMeanE;
                StaticAngleRadians = staticAngleRadians;
                StaticAngleError = staticAngleError;
                ObjectiveMaximumE = Math.Max(rootTranslationMaximumE, parentRotationMaximumE);
                ObjectiveMeanE = (rootTranslationMeanE + parentRotationMeanE) / 2d;
                HasReleaseEvaluation = !double.IsNaN(releaseMaximumE);
                double staticTerm = double.IsNaN(staticAngleError) ? 0d : staticAngleError;
                ReleaseObjective = HasReleaseEvaluation
                    ? releaseMaximumE + staticTerm
                    : staticTerm;
                WaveformErrors = waveformErrors ?? Array.Empty<double>();
                WaveformDiagnostics = waveformDiagnostics ?? Array.Empty<WaveformDiagnostic>();
                RejectionReasons = rejectionReasons ?? Array.Empty<string>();
                Diagnostics = diagnostics ?? Array.Empty<string>();
            }
        }

        internal sealed class FitResult
        {
            internal bool UsedLegacy { get; }
            internal string FallbackReason { get; }
            internal CandidateEvaluation Legacy { get; }
            internal CandidateEvaluation Selected { get; }
            internal IReadOnlyList<CandidateEvaluation> Evaluations { get; }
            internal TargetSource Source { get; }
            internal PhysBoneResponseConfidence? PoleConfidence { get; }
            internal double? TargetA { get; }
            internal double? TargetB { get; }
            internal IReadOnlyList<RejectedCenter> RejectedCenters { get; }
            internal Target FitTarget { get; }
            /// <summary>Seed and pole-step decisions (observed dt, reference-step conversion or refusal).</summary>
            internal IReadOnlyList<string> SearchDiagnostics { get; }
            internal string PoleStepPolicy { get; }

            internal FitResult(bool usedLegacy, string fallbackReason,
                CandidateEvaluation legacy, CandidateEvaluation selected,
                IReadOnlyList<CandidateEvaluation> evaluations, Target target,
                IReadOnlyList<RejectedCenter> rejectedCenters = null,
                IReadOnlyList<string> searchDiagnostics = null, string poleStepPolicy = null)
            {
                SearchDiagnostics = searchDiagnostics == null
                    ? Array.Empty<string>()
                    : searchDiagnostics.ToArray();
                PoleStepPolicy = poleStepPolicy ?? string.Empty;
                UsedLegacy = usedLegacy;
                FallbackReason = fallbackReason ?? string.Empty;
                Legacy = legacy;
                Selected = selected;
                Evaluations = evaluations ?? Array.Empty<CandidateEvaluation>();
                FitTarget = target;
                Source = target == null ? TargetSource.Uncalibrated : target.Source;
                PoleConfidence = target?.Query == null
                    ? (PhysBoneResponseConfidence?)null
                    : target.Query.Confidence;
                TargetA = target?.A;
                TargetB = target?.B;
                RejectedCenters = rejectedCenters ?? Array.Empty<RejectedCenter>();
            }
        }

        private readonly struct WaveformError
        {
            internal readonly double E;
            internal readonly double PeakTarget;
            internal readonly double PeakOutput;
            internal readonly bool TargetMoves;
            internal readonly bool OutputSuppressed;
            internal readonly WaveformDiagnostic Diagnostic;

            internal WaveformError(double e, double peakTarget, double peakOutput,
                bool targetMoves, bool outputSuppressed, WaveformDiagnostic diagnostic)
            {
                E = e;
                PeakTarget = peakTarget;
                PeakOutput = peakOutput;
                TargetMoves = targetMoves;
                OutputSuppressed = outputSuppressed;
                Diagnostic = diagnostic;
            }
        }

        private readonly struct Coordinate
        {
            internal readonly double Q;
            internal readonly double Drag;
            internal readonly double Gamma;

            internal Coordinate(double q, double drag, double gamma)
            {
                Q = q;
                Drag = drag;
                Gamma = gamma;
            }
        }

        internal static CandidateEnumeration EnumerateCenterCandidates(NodeHierarchy hierarchy)
        {
            if (hierarchy == null)
                return new CandidateEnumeration(null, null, "The node hierarchy is missing.");

            int count = hierarchy.ParentIndices.Count;
            if (count == 0 || hierarchy.TransportsRootTranslation.Count != count ||
                hierarchy.TransportsParentRotation.Count != count ||
                !IsValidNode(hierarchy.FirstJointIndex, count))
            {
                return new CandidateEnumeration(null, null,
                    "The parent and transport arrays must describe the first joint.");
            }
            if (hierarchy.OtherSpringJointIndices.Any(nodeId => !IsValidNode(nodeId, count)))
                return new CandidateEnumeration(null, null,
                    "Another spring joint index is outside the node hierarchy.");

            for (int i = 0; i < count; i++)
            {
                int parent = hierarchy.ParentIndices[i];
                if (parent < -1 || parent >= count || parent == i)
                    return new CandidateEnumeration(null, null,
                        "The parent array contains an invalid node at index " + i + ".");
                var visited = new HashSet<int>();
                int current = i;
                while (current >= 0)
                {
                    if (!visited.Add(current))
                        return new CandidateEnumeration(null, null,
                            "The parent array contains a cycle at node " + current + ".");
                    current = hierarchy.ParentIndices[current];
                }
            }

            var candidates = new List<CenterCandidate>();
            var rejected = new List<RejectedCenter>();
            var seen = new HashSet<int>();
            if (hierarchy.ExplicitSpringCenterAtAvatarRoot)
            {
                TryAddCenter(hierarchy, hierarchy.AvatarRootIndex, CenterKind.ExplicitAvatarRoot,
                    true, candidates, rejected, seen);
            }
            else
            {
                if (hierarchy.CurrentCenterIndex >= 0)
                    TryAddCenter(hierarchy, hierarchy.CurrentCenterIndex, CenterKind.Existing,
                        false, candidates, rejected, seen);
                if (seen.Add(-1))
                    candidates.Add(new CenterCandidate(-1, CenterKind.None, false, false, false));
                TryAddCenter(hierarchy, hierarchy.AvatarRootIndex, CenterKind.AvatarRoot,
                    false, candidates, rejected, seen);
                TryAddCenter(hierarchy, hierarchy.AttachmentParentIndex, CenterKind.AttachmentParent,
                    false, candidates, rejected, seen);
                TryAddCenter(hierarchy, hierarchy.HipsIndex, CenterKind.Hips,
                    false, candidates, rejected, seen);

                int ancestor = hierarchy.ParentIndices[hierarchy.FirstJointIndex];
                while (ancestor >= 0)
                {
                    TryAddCenter(hierarchy, ancestor, CenterKind.Ancestor,
                        false, candidates, rejected, seen);
                    ancestor = hierarchy.ParentIndices[ancestor];
                }
            }

            return new CandidateEnumeration(candidates, rejected,
                candidates.Count == 0 ? "No legal center candidate remains." : string.Empty);
        }

        private static void TryAddCenter(NodeHierarchy hierarchy, int nodeId, CenterKind kind,
            bool explicitSetting, List<CenterCandidate> candidates,
            List<RejectedCenter> rejected, HashSet<int> seen)
        {
            int count = hierarchy.ParentIndices.Count;
            if (!IsValidNode(nodeId, count))
            {
                rejected.Add(new RejectedCenter(nodeId, "The center node is not in the hierarchy."));
                return;
            }
            if (!IsAncestorOrSelf(hierarchy, nodeId, hierarchy.FirstJointIndex))
            {
                rejected.Add(new RejectedCenter(nodeId,
                    "The center must be the first joint or one of its ancestors."));
                return;
            }
            if (nodeId == hierarchy.FirstJointIndex)
            {
                rejected.Add(new RejectedCenter(nodeId,
                    "The driving first joint is excluded from the initial center search."));
                return;
            }
            foreach (int otherJoint in hierarchy.OtherSpringJointIndices)
            {
                if (IsValidNode(otherJoint, count) && IsAncestorOrSelf(hierarchy, otherJoint, nodeId))
                {
                    rejected.Add(new RejectedCenter(nodeId,
                        "The center is driven by another spring joint or is its descendant."));
                    return;
                }
            }
            if (!seen.Add(nodeId)) return;

            bool hasRestPosition = hierarchy.RestPositionsFromParentPivot.Count == count &&
                                   hierarchy.RestPositionsFromParentPivot[nodeId].IsFinite;
            SpringVec3 restOffset = hasRestPosition
                ? hierarchy.RestPositionsFromParentPivot[nodeId]
                : SpringVec3.Zero;
            candidates.Add(new CenterCandidate(nodeId, kind, true,
                hierarchy.TransportsRootTranslation[nodeId],
                hierarchy.TransportsParentRotation[nodeId], explicitSetting,
                restOffset, hasRestPosition));
        }

        private static bool IsValidNode(int nodeId, int count)
        {
            return nodeId >= 0 && nodeId < count;
        }

        private static bool IsAncestorOrSelf(NodeHierarchy hierarchy, int ancestor, int node)
        {
            int current = node;
            while (current >= 0)
            {
                if (current == ancestor) return true;
                current = hierarchy.ParentIndices[current];
            }
            return false;
        }

        internal static Target CreateTargetFromQuery(string sdkVersion,
            PhysBoneResponseQuery query, IReadOnlyList<Waveform> driverWaveforms,
            ChainShape shape, double? targetStaticAngleRadians = null)
        {
            if (query == null || !query.IsAdoptableByDefault || !query.A.HasValue || !query.B.HasValue ||
                shape == null || !PhysBoneResponseMath.IsKnownSdkVersion(sdkVersion) ||
                !string.Equals(sdkVersion, query.Key.SdkVersion, StringComparison.Ordinal))
            {
                return new Target(sdkVersion, TargetSource.Uncalibrated, driverWaveforms, query,
                    query?.A, query?.B, query?.Key.TimeStepSeconds, targetStaticAngleRadians);
            }

            TargetSource source = query.IsDirectMeasurement
                ? TargetSource.DirectMeasurement
                : query.IsInRangeInterpolation
                    ? TargetSource.InRangeInterpolation
                    : TargetSource.Uncalibrated;
            if (source == TargetSource.Uncalibrated)
                return new Target(sdkVersion, source, driverWaveforms, query,
                    query.A, query.B, query.Key.TimeStepSeconds, targetStaticAngleRadians);

            IReadOnlyList<Waveform> waveforms = GenerateFromCoefficients(driverWaveforms,
                query.A.Value, query.B.Value, shape);
            return new Target(sdkVersion, source, waveforms, query,
                query.A, query.B, query.Key.TimeStepSeconds, targetStaticAngleRadians);
        }

        internal static Target CreateTargetFromApproximation(string sdkVersion,
            PhysBoneApproximationCalibrationResult calibration,
            PhysBoneSettingsKey? settingsKey, IReadOnlyList<Waveform> driverWaveforms,
            ChainShape shape, double? targetStaticAngleRadians = null)
        {
            if (calibration == null || !calibration.IsCalibrated || calibration.Model == null ||
                !settingsKey.HasValue || !settingsKey.Value.IsValid || shape == null)
            {
                string reason = calibration == null
                    ? "The approximation calibration result is missing."
                    : !settingsKey.HasValue || !settingsKey.Value.IsValid
                        ? "The approximation settings key is invalid or has an unknown SDK version."
                        : shape == null
                            ? "The approximation chain shape is missing."
                            : calibration.FailureReason;
                IReadOnlyList<string> warnings = AppendWarning(calibration?.Warnings, reason);
                return new Target(sdkVersion, TargetSource.Uncalibrated, driverWaveforms,
                    null, null, null, settingsKey?.TimeStepSeconds, targetStaticAngleRadians,
                    calibration?.MaximumFreeCoefficientError,
                    calibration?.Model?.CalibrationScope, warnings, "not-used");
            }

            if (!calibration.Model.TryValidateApplication(sdkVersion, settingsKey.Value,
                    out string scopeFailure))
            {
                return new Target(sdkVersion, TargetSource.Uncalibrated, driverWaveforms,
                    null, null, null, settingsKey.Value.TimeStepSeconds, targetStaticAngleRadians,
                    calibration.MaximumFreeCoefficientError, calibration.Model.CalibrationScope,
                    AppendWarning(calibration.Warnings, scopeFailure), "not-used");
            }

            try
            {
                PhysBoneFreeCoefficients free = calibration.Model.ComputeFreeCoefficients(settingsKey.Value);
                IReadOnlyList<Waveform> waveforms = GenerateFromApproximation(driverWaveforms,
                    calibration.Model, settingsKey.Value, shape);
                return new Target(sdkVersion, TargetSource.Approximation, waveforms,
                    null, free.A, free.B, calibration.Model.DeltaTime, targetStaticAngleRadians,
                    calibration.MaximumFreeCoefficientError, calibration.Model.CalibrationScope,
                    calibration.Warnings, "observed-step");
            }
            catch (Exception exception) when (exception is ArgumentException ||
                                               exception is ArithmeticException)
            {
                return new Target(sdkVersion, TargetSource.Uncalibrated, driverWaveforms,
                    null, null, null, settingsKey.Value.TimeStepSeconds, targetStaticAngleRadians,
                    calibration.MaximumFreeCoefficientError, calibration.Model.CalibrationScope,
                    AppendWarning(calibration.Warnings, exception.Message), "not-used");
            }
        }

        private static IReadOnlyList<string> AppendWarning(IReadOnlyList<string> warnings,
            string warning)
        {
            var result = warnings == null
                ? new List<string>()
                : warnings.Where(item => !string.IsNullOrWhiteSpace(item)).ToList();
            if (!string.IsNullOrWhiteSpace(warning) && !result.Contains(warning))
                result.Add(warning);
            return result;
        }

        private static IReadOnlyList<Waveform> GenerateFromCoefficients(
            IReadOnlyList<Waveform> driverWaveforms, double a, double b, ChainShape shape)
        {
            var result = new List<Waveform>();
            if (driverWaveforms == null) return result;
            foreach (Waveform driver in driverWaveforms)
            {
                if (driver == null) continue;
                var frames = new Frame[driver.Frames.Count];
                double currentX = driver.InitialCurrent.X;
                double currentY = driver.InitialCurrent.Y;
                double previousX = driver.InitialPrevious.X;
                double previousY = driver.InitialPrevious.Y;
                for (int i = 0; i < frames.Length; i++)
                {
                    frames[i] = driver.Frames[i].WithTarget(ToTangentOffset(
                        currentX, currentY, shape));
                    double nextX = a * currentX - b * previousX + driver.Frames[i].SourceInput.X;
                    double nextY = a * currentY - b * previousY + driver.Frames[i].SourceInput.Y;
                    previousX = currentX;
                    previousY = currentY;
                    currentX = nextX;
                    currentY = nextY;
                }
                result.Add(new Waveform(driver.Channel, frames, driver.InputEndTimeSeconds,
                    driver.NoiseFloorNormalized, driver.InitialCurrent, driver.InitialPrevious,
                    driver.RepeatError95Percent, driver.InitialSegmentCurrent,
                    driver.InitialSegmentPrevious));
            }
            return result;
        }

        private static IReadOnlyList<Waveform> GenerateFromApproximation(
            IReadOnlyList<Waveform> driverWaveforms, PhysBoneApproximationModel model,
            PhysBoneSettingsKey settingsKey, ChainShape shape)
        {
            var result = new List<Waveform>();
            if (driverWaveforms == null) return result;
            foreach (Waveform driver in driverWaveforms)
            {
                if (driver == null) continue;
                var frames = new Frame[driver.Frames.Count];
                var state = new PhysBoneAngleState(driver.InitialCurrent.X,
                    driver.InitialCurrent.Y, driver.InitialPrevious.X, driver.InitialPrevious.Y);
                for (int i = 0; i < frames.Length; i++)
                {
                    Frame frame = driver.Frames[i];
                    frames[i] = frame.WithTarget(ToTangentOffset(state.X, state.Y, shape));
                    state = model.Step(state, settingsKey, frame.GravityTangent, frame.SourceInput);
                }
                result.Add(new Waveform(driver.Channel, frames, driver.InputEndTimeSeconds,
                    driver.NoiseFloorNormalized, driver.InitialCurrent, driver.InitialPrevious,
                    driver.RepeatError95Percent, driver.InitialSegmentCurrent,
                    driver.InitialSegmentPrevious));
            }
            return result;
        }

        /// <summary>
        /// Full 3D perfect-follow residual of the chain tip for a root angle vector, in the
        /// attachment-parent frame and normalized by the chain length (design §4 step 3). The root
        /// joint swings from its rest axis u to e = u cos|θ| + t sin|θ| (joint-local basis, the same
        /// basis used for the VRM initial state); the rest chain is carried rigidly. For a straight
        /// chain this is exactly e − u = t sin|θ| + u (cos|θ| − 1), including the axial term.
        /// </summary>
        internal static SpringVec3 ToTangentOffset(double x, double y, ChainShape shape)
        {
            if (shape == null || !(shape.ChainLengthMetres > 0d)) return SpringVec3.Zero;
            SpringVec3 axis = shape.LocalBoneAxis.NormalizedSafe();
            SpringVec3 direction = DirectionFromAngles(new PhysBoneAngleVector(x, y), shape)
                .NormalizedSafe();
            SpringQuat firstLocal = shape.SegmentLocalRotations.Count > 0
                ? Normalize(shape.SegmentLocalRotations[0])
                : SpringQuat.Identity;
            SpringVec3 restTip = RestTipFromRootHead(shape, axis);
            SpringQuat swing = FromToRotation(axis, direction);
            SpringQuat parentFrameSwing = Normalize(SpringQuat.Multiply(
                SpringQuat.Multiply(firstLocal, swing), firstLocal.Inverse()));
            return (parentFrameSwing.Rotate(restTip) - restTip) * (1d / shape.ChainLengthMetres);
        }

        /// <summary>Rest chain tip relative to the first joint head, attachment-parent frame.</summary>
        private static SpringVec3 RestTipFromRootHead(ChainShape shape, SpringVec3 axis)
        {
            SpringQuat parentRotation = SpringQuat.Identity;
            SpringVec3 tip = SpringVec3.Zero;
            for (int segment = 0; segment < shape.SegmentLengthsMetres.Count; segment++)
            {
                SpringQuat localRotation = segment < shape.SegmentLocalRotations.Count
                    ? shape.SegmentLocalRotations[segment]
                    : SpringQuat.Identity;
                SpringQuat jointRotation = Normalize(SpringQuat.Multiply(parentRotation,
                    localRotation));
                tip += jointRotation.Rotate(axis) * shape.SegmentLengthsMetres[segment];
                parentRotation = jointRotation;
            }
            return tip;
        }

        /// <summary>
        /// Converts observed two-pole recursion coefficients to another update interval
        /// (design §3): only positive real roots or conjugate roots without folding are converted
        /// with p(h') = exp(log(p) h'/h). Negative or zero real roots, unknown steps and folded
        /// phases are not extrapolated.
        /// </summary>
        internal static bool TryConvertPoleCoefficients(double a, double b,
            double fromStepSeconds, double toStepSeconds,
            out double convertedA, out double convertedB, out string failureReason)
        {
            convertedA = double.NaN;
            convertedB = double.NaN;
            failureReason = string.Empty;
            if (!Finite(a) || !Finite(b) || !Finite(fromStepSeconds) || !Finite(toStepSeconds) ||
                fromStepSeconds <= 0d || toStepSeconds <= 0d)
            {
                failureReason = "The pole coefficients or time steps are unknown or non-finite.";
                return false;
            }
            double ratio = toStepSeconds / fromStepSeconds;
            double discriminant = a * a - 4d * b;
            if (discriminant >= 0d)
            {
                double root = Math.Sqrt(discriminant);
                double first = 0.5d * (a + root);
                double second = 0.5d * (a - root);
                if (first <= 0d || second <= 0d)
                {
                    failureReason = "A real pole is zero or negative; it is not extrapolated.";
                    return false;
                }
                double convertedFirst = Math.Exp(Math.Log(first) * ratio);
                double convertedSecond = Math.Exp(Math.Log(second) * ratio);
                convertedA = convertedFirst + convertedSecond;
                convertedB = convertedFirst * convertedSecond;
            }
            else
            {
                if (b <= 0d)
                {
                    failureReason = "The conjugate poles have a non-positive radius.";
                    return false;
                }
                double radius = Math.Sqrt(b);
                double phase = Math.Atan2(0.5d * Math.Sqrt(-discriminant), 0.5d * a);
                double convertedPhase = phase * ratio;
                if (phase >= Math.PI - 1e-9d || convertedPhase >= Math.PI - 1e-9d)
                {
                    failureReason = "The conjugate pole phase folds at one of the steps; it is not extrapolated.";
                    return false;
                }
                double convertedRadius = Math.Exp(Math.Log(radius) * ratio);
                convertedA = 2d * convertedRadius * Math.Cos(convertedPhase);
                convertedB = convertedRadius * convertedRadius;
            }
            if (!Finite(convertedA) || !Finite(convertedB))
            {
                failureReason = "The converted pole coefficients are non-finite.";
                return false;
            }
            return true;
        }

        internal static FitResult Fit(FitRequest request)
        {
            string inputFailure = ValidateRequest(request);
            if (!string.IsNullOrEmpty(inputFailure))
            {
                CandidateEvaluation unavailableLegacy = InvalidEvaluation(
                    request == null ? default(CenterCandidate) : request.LegacyCenter,
                    request == null ? Array.Empty<Coefficients>() : request.LegacySegmentCoefficients,
                    inputFailure);
                return new FitResult(true, inputFailure, unavailableLegacy,
                    unavailableLegacy, Array.Empty<CandidateEvaluation>(), request?.Target,
                    request?.RejectedCenters);
            }

            if (request.LegacyCenter.HasCenter && !request.LegacyCenter.HasRestPosition)
            {
                const string reason = "The Legacy center rest position is unknown; comparison is undetermined.";
                CandidateEvaluation unknownLegacy = InvalidEvaluation(request.LegacyCenter,
                    request.LegacySegmentCoefficients, reason);
                return new FitResult(true, reason, unknownLegacy, unknownLegacy,
                    Array.Empty<CandidateEvaluation>(), request.Target, request.RejectedCenters);
            }

            CandidateEvaluation legacy = Evaluate(request.Target.Waveforms, request.Shape,
                request.LegacySegmentCoefficients, request.LegacyCenter, null, false, 0d, 0d,
                request.Target.TargetStaticAngleRadians);
            if (!legacy.IsValid)
            {
                return new FitResult(true, "Legacy response could not be evaluated: " +
                    string.Join(" ", legacy.RejectionReasons), legacy, legacy,
                    new[] { legacy }, request.Target, request.RejectedCenters);
            }

            var rejectedCenters = request.RejectedCenters.ToList();
            foreach (CenterCandidate candidate in request.Centers.Where(item =>
                         item.HasCenter && !item.HasRestPosition))
            {
                rejectedCenters.Add(new RejectedCenter(candidate.NodeId,
                    "The center rest position is unknown; candidates with indistinguishable offsets are excluded."));
            }
            List<CenterCandidate> centers = request.Centers.Where(item =>
                !item.HasCenter || item.HasRestPosition).ToList();
            if (centers.Any(candidate => candidate.IsFixedByExplicitSetting))
                centers = centers.Where(candidate => candidate.IsFixedByExplicitSetting).ToList();
            if (centers.Count == 0)
            {
                return new FitResult(true, "No legal center candidate remains.", legacy, legacy,
                    new[] { legacy }, request.Target, rejectedCenters);
            }

            double qMaximum = 1d;
            double gammaMaximum = 1d;
            for (int segment = 0; segment < request.Shape.SegmentLengthsMetres.Count; segment++)
            {
                double length = request.Shape.SegmentLengthsMetres[segment];
                Coefficients coefficients = request.LegacySegmentCoefficients[segment];
                double q = ToCoordinate(coefficients.Stiffness, length,
                    request.Shape.ScalingFactor);
                double gamma = ToCoordinate(coefficients.Gravity, length,
                    request.Shape.ScalingFactor);
                if (!Finite(q) || !Finite(gamma))
                {
                    return new FitResult(true, "Legacy search coordinates are non-finite.",
                        legacy, legacy, new[] { legacy }, request.Target, rejectedCenters);
                }
                qMaximum = Math.Max(qMaximum, q);
                gammaMaximum = Math.Max(gammaMaximum, gamma);
            }

            string repeatFailure = ValidateRepeatErrors(request.Target.Waveforms);
            if (!string.IsNullOrEmpty(repeatFailure))
            {
                return new FitResult(true, repeatFailure, legacy, legacy,
                    new[] { legacy }, request.Target, rejectedCenters);
            }

            var evaluations = new List<CandidateEvaluation>();
            var searchDiagnostics = new List<string>();
            Coefficients[] poleSeed = BuildPoleSeed(request, qMaximum, gammaMaximum,
                searchDiagnostics, out string poleStepPolicy);
            Coefficients[] gravitySeed = BuildGravitySeed(request, qMaximum, gammaMaximum,
                searchDiagnostics);

            foreach (CenterCandidate center in centers.OrderBy(item => item.NodeId))
            {
                var centerEvaluations = new List<CandidateEvaluation>();
                for (int qIndex = 0; qIndex < GridFractions.Length; qIndex++)
                {
                    double q = qMaximum * GridFractions[qIndex];
                    for (int dragIndex = 0; dragIndex < DragGrid.Length; dragIndex++)
                    {
                        for (int gammaIndex = 0; gammaIndex < GridFractions.Length; gammaIndex++)
                        {
                            double gamma = gammaMaximum * GridFractions[gammaIndex];
                            var segmentCoefficients = new Coefficients[
                                request.Shape.SegmentLengthsMetres.Count];
                            var coordinate = new Coordinate(q, DragGrid[dragIndex], gamma);
                            for (int segment = 0; segment < segmentCoefficients.Length; segment++)
                            {
                                segmentCoefficients[segment] = FromCoordinate(coordinate,
                                    request.Shape.SegmentLengthsMetres[segment],
                                    request.Shape.ScalingFactor);
                            }
                            AddEvaluation(centerEvaluations, request, center,
                                segmentCoefficients, legacy, qMaximum, gammaMaximum);
                        }
                    }
                }

                AddEvaluation(centerEvaluations, request, center,
                    request.LegacySegmentCoefficients,
                    legacy, qMaximum, gammaMaximum);
                if (poleSeed != null)
                    AddEvaluation(centerEvaluations, request, center, poleSeed, legacy,
                        qMaximum, gammaMaximum);
                if (gravitySeed != null)
                    AddEvaluation(centerEvaluations, request, center, gravitySeed, legacy,
                        qMaximum, gammaMaximum);
                if (request.Shape.SegmentLengthsMetres.Count > 1)
                    AddMultiSegmentTaperSeeds(centerEvaluations, request, center, legacy,
                        qMaximum, gammaMaximum);

                List<CandidateEvaluation> seeds = centerEvaluations
                    .Where(item => item.IsEligible)
                    .OrderBy(item => item, CandidateEvaluationComparer.Instance)
                    .Take(CoordinateSearchSeedCount)
                    .ToList();
                foreach (CandidateEvaluation seed in seeds)
                    SearchSegmentCoordinates(centerEvaluations, request, center, seed, legacy,
                        qMaximum, gammaMaximum);

                evaluations.AddRange(centerEvaluations);
            }

            CandidateEvaluation best = evaluations.Where(item => item.IsEligible)
                .OrderBy(item => item, CandidateEvaluationComparer.Instance)
                .FirstOrDefault();
            if (best == null)
            {
                return new FitResult(true,
                    "No finite, stable candidate improves or matches Legacy within the calibrated error bound.",
                    legacy, legacy, evaluations, request.Target, rejectedCenters,
                    searchDiagnostics, poleStepPolicy);
            }

            bool withinRepeatError = IsWithinRepeatError(best, legacy,
                request.Target.Waveforms);
            if (withinRepeatError)
            {
                return new FitResult(true,
                    "Legacy is preferred because the candidate difference is within the repeat-error tolerance.",
                    legacy, legacy, evaluations, request.Target, rejectedCenters,
                    searchDiagnostics, poleStepPolicy);
            }

            return new FitResult(false, string.Empty, legacy, best, evaluations, request.Target,
                rejectedCenters, searchDiagnostics, poleStepPolicy);
        }

        private static string ValidateRepeatErrors(IReadOnlyList<Waveform> waveforms)
        {
            foreach (Waveform waveform in waveforms)
            {
                if (!waveform.RepeatError95Percent.HasValue)
                    return waveform.Channel + " repeat error is unmeasured; the comparison is undetermined and Legacy is retained.";
                if (waveform.RepeatError95Percent.Value > MaximumRepeatError)
                    return waveform.Channel + " repeat error exceeds the 0.02 cap; the comparison is undetermined and Legacy is retained.";
            }
            return string.Empty;
        }

        private static bool IsWithinRepeatError(CandidateEvaluation candidate,
            CandidateEvaluation legacy, IReadOnlyList<Waveform> waveforms)
        {
            if (candidate.WaveformErrors.Count != legacy.WaveformErrors.Count ||
                candidate.WaveformErrors.Count != waveforms.Count) return false;
            double maximumRepeatError = 0d;
            for (int index = 0; index < waveforms.Count; index++)
            {
                double tolerance = waveforms[index].RepeatError95Percent.Value;
                maximumRepeatError = Math.Max(maximumRepeatError, tolerance);
                if (Math.Abs(candidate.WaveformErrors[index] - legacy.WaveformErrors[index]) >
                    tolerance) return false;
            }
            return Math.Abs(candidate.StaticAngleError - legacy.StaticAngleError) <=
                   maximumRepeatError;
        }

        internal sealed class PostProcessComparisonResult
        {
            internal bool Acceptable { get; }
            internal string FailureDetail { get; }
            internal CandidateEvaluation LegacyEvaluation { get; }
            internal CandidateEvaluation CandidateEvaluation { get; }

            internal PostProcessComparisonResult(bool acceptable, string failureDetail,
                CandidateEvaluation legacyEvaluation, CandidateEvaluation candidateEvaluation)
            {
                Acceptable = acceptable;
                FailureDetail = failureDetail ?? string.Empty;
                LegacyEvaluation = legacyEvaluation;
                CandidateEvaluation = candidateEvaluation;
            }
        }

        /// <summary>
        /// Evaluates post-processed Legacy and post-processed Experimental candidates on their
        /// respective post-processed geometries using the same comparator as <see cref="Fit"/>.
        /// </summary>
        internal static PostProcessComparisonResult ComparePostProcessedCandidate(
            Target legacyTarget,
            ChainShape legacyShape,
            IReadOnlyList<Coefficients> legacyCoefficients,
            CenterCandidate legacyCenter,
            Target candidateTarget,
            ChainShape candidateShape,
            IReadOnlyList<Coefficients> candidateCoefficients,
            CenterCandidate candidateCenter)
        {
            if (legacyTarget == null || candidateTarget == null ||
                legacyShape == null || candidateShape == null)
            {
                return new PostProcessComparisonResult(false,
                    "Post-processed target or chain shape is missing.", null, null);
            }
            if (legacyTarget.Source == TargetSource.Uncalibrated ||
                candidateTarget.Source == TargetSource.Uncalibrated)
            {
                return new PostProcessComparisonResult(false,
                    "The post-processed target is uncalibrated.", null, null);
            }
            string legacyRepeatFailure = ValidateRepeatErrors(legacyTarget.Waveforms);
            if (!string.IsNullOrEmpty(legacyRepeatFailure))
                return new PostProcessComparisonResult(false, legacyRepeatFailure, null, null);
            string candidateRepeatFailure = ValidateRepeatErrors(candidateTarget.Waveforms);
            if (!string.IsNullOrEmpty(candidateRepeatFailure))
                return new PostProcessComparisonResult(false, candidateRepeatFailure, null, null);
            if (legacyTarget.Waveforms.Count != candidateTarget.Waveforms.Count)
            {
                return new PostProcessComparisonResult(false,
                    "Post-processed Legacy and Experimental waveform counts do not match.", null, null);
            }

            CandidateEvaluation legacyEval = Evaluate(legacyTarget.Waveforms, legacyShape,
                legacyCoefficients, legacyCenter, null, false, 1d, 1d,
                legacyTarget.TargetStaticAngleRadians);
            if (!legacyEval.IsValid)
            {
                return new PostProcessComparisonResult(false,
                    "Post-processed Legacy baseline could not be evaluated: " +
                    string.Join(" ", legacyEval.RejectionReasons), legacyEval, null);
            }

            CandidateEvaluation candidateEval = Evaluate(candidateTarget.Waveforms, candidateShape,
                candidateCoefficients, candidateCenter, legacyEval, true, 1d, 1d,
                candidateTarget.TargetStaticAngleRadians);
            if (!candidateEval.IsEligible)
            {
                string detail = candidateEval.RejectionReasons.Count > 0
                    ? string.Join(" ", candidateEval.RejectionReasons)
                    : "Final values are not strictly stable or regress beyond the repeat-error tolerance.";
                return new PostProcessComparisonResult(false, detail, legacyEval, candidateEval);
            }

            if (IsWithinRepeatError(candidateEval, legacyEval, candidateTarget.Waveforms))
            {
                return new PostProcessComparisonResult(false,
                    "The final values no longer improve Legacy beyond the repeat tolerance.",
                    legacyEval, candidateEval);
            }

            if (CandidateEvaluationComparer.Instance.Compare(candidateEval, legacyEval) >= 0)
            {
                return new PostProcessComparisonResult(false,
                    "The final values do not rank better than the post-processed Legacy baseline.",
                    legacyEval, candidateEval);
            }

            return new PostProcessComparisonResult(true, string.Empty, legacyEval, candidateEval);
        }

        private static string ValidateRequest(FitRequest request)
        {
            if (request == null) return "The spring response fit request is missing.";
            if (request.Target == null) return "The PhysBone response target is missing.";
            if (!PhysBoneResponseMath.IsKnownSdkVersion(request.Target.SdkVersion))
                return "The SDK version is unknown; Legacy is required.";
            if (request.Target.Query != null &&
                !string.Equals(request.Target.SdkVersion, request.Target.Query.Key.SdkVersion,
                    StringComparison.Ordinal))
                return "The response table SDK version does not match the target SDK version.";
            if (request.Target.Query != null && request.Target.TimeStepSeconds.HasValue &&
                !PhysBoneResponseMath.NearlyEqual(request.Target.Query.Key.TimeStepSeconds,
                    request.Target.TimeStepSeconds.Value, PhysBoneSettingsKey.TimeStepRelativeTolerance))
                return "The response table time step does not match the target time step.";
            if (request.Target.Source == TargetSource.Uncalibrated)
                return "The PhysBone response is uncalibrated; Legacy is required." +
                       (request.Target.Query == null || string.IsNullOrWhiteSpace(
                           request.Target.Query.FailureReason)
                           ? string.Empty
                           : " " + request.Target.Query.FailureReason);
            if (request.Target.Query != null && !request.Target.Query.IsAdoptableByDefault)
                return "The response table query is not adoptable: " + request.Target.Query.FailureReason;
            if (request.Target.Source != TargetSource.DirectMeasurement &&
                request.Target.Source != TargetSource.InRangeInterpolation &&
                request.Target.Source != TargetSource.Approximation)
                return "The PhysBone response source is unsupported; Legacy is required.";
            if (request.Target.Source == TargetSource.Approximation &&
                string.IsNullOrWhiteSpace(request.Target.ApproximationCalibrationScope))
                return "The approximation calibration scope is unknown; Legacy is required.";
            if (request.Target.A.HasValue != request.Target.B.HasValue ||
                (request.Target.A.HasValue && (!Finite(request.Target.A.Value) ||
                                               !Finite(request.Target.B.Value))))
                return "The target pole coefficients are incomplete or non-finite.";
            if (!request.Target.TimeStepSeconds.HasValue)
                return "The response time step is unknown; Legacy is required.";
            if (request.Shape == null) return "The chain shape is missing.";

            ChainShape shape = request.Shape;
            if (shape.SegmentLengthsMetres.Count == 0 ||
                !Finite(shape.ChainLengthMetres) || shape.ChainLengthMetres <= MinimumSegmentLengthMetres ||
                !Finite(shape.ReferenceLengthMetres) ||
                shape.ReferenceLengthMetres <= MinimumSegmentLengthMetres)
                return "The chain has no finite, usable segment length.";
            if (shape.SegmentLocalRotations.Count != shape.SegmentLengthsMetres.Count)
                return "Every chain segment must have one local rest rotation.";
            foreach (double length in shape.SegmentLengthsMetres)
            {
                if (!Finite(length) || length <= MinimumSegmentLengthMetres)
                    return "Every chain segment must be finite and longer than the minimum measurable length.";
            }
            if (!Finite(shape.ScalingFactor) || shape.ScalingFactor <= 0d ||
                !shape.LocalBoneAxis.IsFinite || shape.LocalBoneAxis.Length <= 1e-12d ||
                !shape.ParentPivot.IsFinite || !shape.LeverArm.IsFinite ||
                !shape.GravityDirection.IsFinite || shape.GravityDirection.Length <= 1e-12d)
                return "The chain axis, scale, gravity direction, pivot, and lever arm must be finite and usable.";
            if (request.LegacySegmentCoefficients.Count != shape.SegmentLengthsMetres.Count)
                return "Legacy must provide one coefficient set per chain segment.";
            foreach (SpringQuat localRotation in shape.SegmentLocalRotations)
            {
                if (!localRotation.IsFinite || QuaternionNormError(localRotation) > 1e-3d)
                    return "Segment local rest rotations must be finite normalized quaternions.";
            }
            foreach (Coefficients legacyCoefficients in request.LegacySegmentCoefficients)
            {
                if (!Finite(legacyCoefficients.Stiffness) || legacyCoefficients.Stiffness < 0d ||
                    !Finite(legacyCoefficients.Drag) || legacyCoefficients.Drag < 0d ||
                    legacyCoefficients.Drag > 1d || !Finite(legacyCoefficients.Gravity) ||
                    legacyCoefficients.Gravity < 0d)
                    return "Every Legacy segment coefficient must be finite and in range.";
            }
            if (!Finite(request.Target.TimeStepSeconds.Value) || request.Target.TimeStepSeconds.Value <= 0d)
                return "The target time step is invalid.";
            if (request.Target.TargetStaticAngleRadians.HasValue &&
                !Finite(request.Target.TargetStaticAngleRadians.Value))
                return "The target static angle is not finite.";

            bool hasRootTranslation = false;
            bool hasParentRotation = false;
            bool hasRelease = false;
            foreach (Waveform waveform in request.Target.Waveforms)
            {
                string reason = ValidateWaveform(waveform, request.Target.TimeStepSeconds);
                if (!string.IsNullOrEmpty(reason)) return reason;
                hasRootTranslation |= waveform.Channel == InputChannel.RootTranslation;
                hasParentRotation |= waveform.Channel == InputChannel.ParentRotation;
                hasRelease |= waveform.Channel == InputChannel.Release;
                if (waveform.InitialSegmentCurrent.Count != 0 &&
                    waveform.InitialSegmentCurrent.Count != shape.SegmentLengthsMetres.Count)
                    return "A waveform must provide initial current angles for every segment or none.";
                if (waveform.InitialSegmentPrevious.Count != 0 &&
                    waveform.InitialSegmentPrevious.Count != shape.SegmentLengthsMetres.Count)
                    return "A waveform must provide initial previous angles for every segment or none.";
                if (waveform.InitialSegmentCurrent.Count != waveform.InitialSegmentPrevious.Count)
                    return "Initial current and previous segment angle arrays must have matching lengths.";
                if (shape.SegmentLengthsMetres.Count > 1 &&
                    (waveform.InitialCurrent.Magnitude > 1e-12d ||
                     waveform.InitialPrevious.Magnitude > 1e-12d) &&
                    waveform.InitialSegmentCurrent.Count == 0)
                    return "A multi-segment waveform with a non-zero initial state needs per-segment angles.";
            }
            if (!hasRootTranslation || !hasParentRotation || !hasRelease)
                return "root_trans, parent_rot, and unforced release target waveforms are required.";
            if (request.Centers.Count == 0)
                return "At least one legal center candidate is required.";
            return string.Empty;
        }

        private static string ValidateWaveform(Waveform waveform, double? targetStep)
        {
            if (waveform == null || waveform.Frames.Count < 3)
                return "Every target waveform needs at least three samples.";
            if (!Finite(waveform.InputEndTimeSeconds) ||
                !Finite(waveform.NoiseFloorNormalized) || waveform.NoiseFloorNormalized < 0d ||
                !waveform.InitialCurrent.IsFinite || !waveform.InitialPrevious.IsFinite ||
                (waveform.RepeatError95Percent.HasValue &&
                 (!Finite(waveform.RepeatError95Percent.Value) ||
                  waveform.RepeatError95Percent.Value < 0d)) ||
                waveform.InitialSegmentCurrent.Any(item => !item.IsFinite) ||
                waveform.InitialSegmentPrevious.Any(item => !item.IsFinite))
                return "Waveform timing, noise, and initial states must be finite.";

            double previousTime = double.NegativeInfinity;
            for (int i = 0; i < waveform.Frames.Count; i++)
            {
                Frame frame = waveform.Frames[i];
                if (!Finite(frame.TimeSeconds) || frame.TimeSeconds <= previousTime ||
                    !frame.RootTranslation.IsFinite || !frame.ParentRotation.IsFinite ||
                    !frame.SourceInput.IsFinite || !frame.GravityTangent.IsFinite ||
                    !frame.TargetNormalizedOffset.IsFinite)
                    return "Waveform samples must be strictly timed and finite.";
                double norm = frame.ParentRotation.X * frame.ParentRotation.X +
                              frame.ParentRotation.Y * frame.ParentRotation.Y +
                              frame.ParentRotation.Z * frame.ParentRotation.Z +
                              frame.ParentRotation.W * frame.ParentRotation.W;
                if (norm < 1e-12d || Math.Abs(norm - 1d) > 1e-3d)
                    return "Parent rotations must be normalized quaternions.";
                if (waveform.Channel == InputChannel.Release &&
                    (frame.RootTranslation.Length > 1e-9d ||
                     Math.Abs(frame.ParentRotation.X) > 1e-9d ||
                     Math.Abs(frame.ParentRotation.Y) > 1e-9d ||
                     Math.Abs(frame.ParentRotation.Z) > 1e-9d ||
                     Math.Abs(frame.ParentRotation.W - 1d) > 1e-9d ||
                     frame.SourceInput.Magnitude > 1e-12d))
                    return "An unforced release waveform cannot contain root, parent, or source input.";
                if (i > 0 && targetStep.HasValue)
                {
                    double delta = frame.TimeSeconds - previousTime;
                    if (Math.Abs(delta - targetStep.Value) > targetStep.Value * 1e-3d)
                        return "Waveform interval does not match the calibrated time step.";
                }
                previousTime = frame.TimeSeconds;
            }
            if (waveform.InputEndTimeSeconds < waveform.Frames[0].TimeSeconds ||
                waveform.InputEndTimeSeconds > waveform.Frames[waveform.Frames.Count - 1].TimeSeconds)
                return "The waveform input end must lie inside its sample window.";
            return string.Empty;
        }

        private static void AddEvaluation(List<CandidateEvaluation> destination,
            FitRequest request, CenterCandidate center,
            IReadOnlyList<Coefficients> segmentCoefficients,
            CandidateEvaluation legacy, double qMaximum, double gammaMaximum)
        {
            CandidateEvaluation evaluation = Evaluate(request.Target.Waveforms,
                request.Shape, segmentCoefficients, center, legacy, true, qMaximum, gammaMaximum,
                request.Target.TargetStaticAngleRadians);
            destination.Add(evaluation);
        }

        private static Coefficients[] BuildPoleSeed(FitRequest request, double qMaximum,
            double gammaMaximum, List<string> diagnostics, out string poleStepPolicy)
        {
            poleStepPolicy = string.Empty;
            if (!request.Target.A.HasValue || !request.Target.B.HasValue)
            {
                diagnostics.Add("Pole seed: the target has no pole coefficients; grid and Legacy seeds only.");
                return null;
            }
            var seeds = new Coefficients[request.Shape.SegmentLengthsMetres.Count];
            for (int segment = 0; segment < seeds.Length; segment++)
            {
                if (!TryCreatePoleSeed(request.Target, request.Shape,
                        request.LegacySegmentCoefficients[segment], segment,
                        out seeds[segment], out string failure, out poleStepPolicy))
                {
                    diagnostics.Add("Pole seed rejected for segment " + segment + " (" +
                                    poleStepPolicy + "): " + failure);
                    return null;
                }
                Coordinate coordinate = ToCoordinate(seeds[segment],
                    request.Shape.SegmentLengthsMetres[segment], request.Shape.ScalingFactor);
                if (coordinate.Q > qMaximum || coordinate.Gamma > gammaMaximum)
                {
                    diagnostics.Add("Pole seed for segment " + segment +
                                    " lies outside the initial search box; it is not evaluated.");
                    return null;
                }
            }
            diagnostics.Add("Pole seed evaluated (" + poleStepPolicy + ").");
            return seeds;
        }

        internal static bool TryCreatePoleSeed(Target target, ChainShape shape,
            Coefficients legacyCoefficients, int segmentIndex,
            out Coefficients seed, out string failureReason)
        {
            return TryCreatePoleSeed(target, shape, legacyCoefficients, segmentIndex,
                out seed, out failureReason, out _);
        }

        /// <summary>
        /// Inverts the target poles at the 60 Hz reference step (design §3 "基準係数の初期化は 60 Hz").
        /// Poles observed at another step are converted only when <see cref="TryConvertPoleCoefficients"/>
        /// allows it; otherwise no seed is produced and the search / Legacy decides. The stiffness
        /// is recovered with the general equilibrium form a = L/(L+σh·dot(s·u+G·v, e)).
        /// </summary>
        internal static bool TryCreatePoleSeed(Target target, ChainShape shape,
            Coefficients legacyCoefficients, int segmentIndex,
            out Coefficients seed, out string failureReason, out string poleStepPolicy)
        {
            seed = default(Coefficients);
            failureReason = string.Empty;
            poleStepPolicy = PoleStepNotExtrapolated;
            if (target == null || shape == null || !target.A.HasValue || !target.B.HasValue ||
                !target.TimeStepSeconds.HasValue || segmentIndex < 0 ||
                segmentIndex >= shape.SegmentLengthsMetres.Count)
            {
                failureReason = "Target poles, observed time step, or segment data are missing.";
                return false;
            }

            double observedStep = target.TimeStepSeconds.Value;
            double a = target.A.Value;
            double b = target.B.Value;
            if (Finite(observedStep) && observedStep > 0d &&
                Math.Abs(observedStep - ReferenceStepSeconds) <= ReferenceStepSeconds * 1e-3d)
            {
                poleStepPolicy = PoleStepDirect;
            }
            else if (TryConvertPoleCoefficients(a, b, observedStep, ReferenceStepSeconds,
                         out double convertedA, out double convertedB, out string conversionFailure))
            {
                a = convertedA;
                b = convertedB;
                poleStepPolicy = PoleStepConverted;
            }
            else
            {
                failureReason = "Poles observed at dt=" +
                                observedStep.ToString("R", System.Globalization.CultureInfo.InvariantCulture) +
                                " s are not converted to the reference step: " + conversionFailure;
                return false;
            }

            double step = ReferenceStepSeconds;
            double length = shape.SegmentLengthsMetres[segmentIndex];
            if (!SpringResponseModel.TryLinearizeFromCoefficients(a, b,
                    length, shape.ScalingFactor, step,
                    out SpringLinearization inverse, out SpringResponseFailure failure))
            {
                failureReason = "Pole inversion failed at the reference step: " + failure + ".";
                return false;
            }

            SpringVec3 axis = shape.LocalBoneAxis.NormalizedSafe();
            SpringVec3 gravity = shape.GravityDirection.NormalizedSafe();
            SpringVec3 equilibrium;
            if (target.TargetStaticAngleRadians.HasValue)
            {
                if (!TryGetEquilibriumDirection(axis, gravity,
                        Math.Abs(target.TargetStaticAngleRadians.Value), out equilibrium))
                {
                    failureReason = "The measured static angle has no usable gravity tangent.";
                    return false;
                }
            }
            else
            {
                equilibrium = (axis * legacyCoefficients.Stiffness +
                               gravity * legacyCoefficients.Gravity).NormalizedSafe();
                if (equilibrium.Length <= 1e-12d) equilibrium = axis;
            }

            double stiffnessProjection = SpringVec3.Dot(axis, equilibrium);
            if (equilibrium.Length <= 1e-12d || stiffnessProjection <= 1e-12d)
            {
                failureReason = "Pole inversion is not identifiable around the equilibrium direction.";
                return false;
            }

            double gravityProjection = legacyCoefficients.Gravity *
                                      SpringVec3.Dot(gravity, equilibrium);
            double stiffness = (inverse.AxialForce - gravityProjection) / stiffnessProjection;
            if (!Finite(stiffness) || stiffness < 0d)
            {
                failureReason = "Pole inversion implies a negative or non-finite stiffness.";
                return false;
            }
            SpringVec3 force = axis * stiffness + gravity * legacyCoefficients.Gravity;
            double equilibriumProjection = SpringVec3.Dot(force, equilibrium);
            double projectedLength = length + shape.ScalingFactor * step * equilibriumProjection;
            if (!Finite(projectedLength) || projectedLength <= 0d)
            {
                failureReason = "The equilibrium force projects through the segment in the negative direction.";
                return false;
            }

            seed = new Coefficients(stiffness, inverse.Drag, legacyCoefficients.Gravity);
            return true;
        }

        private static Coefficients[] BuildGravitySeed(FitRequest request, double qMaximum,
            double gammaMaximum, List<string> diagnostics)
        {
            if (!request.Target.TargetStaticAngleRadians.HasValue) return null;
            double angle = Math.Abs(request.Target.TargetStaticAngleRadians.Value);
            if (angle >= Math.PI * 0.49d)
            {
                diagnostics.Add("Gravity seed: the static angle is too close to 90° to identify G from the angle alone.");
                return null;
            }

            ChainShape shape = request.Shape;
            SpringVec3 axis = shape.LocalBoneAxis.NormalizedSafe();
            SpringVec3 gravityDirection = shape.GravityDirection.NormalizedSafe();
            if (!TryGetEquilibriumDirection(axis, gravityDirection, angle,
                    out SpringVec3 equilibrium))
            {
                diagnostics.Add("Gravity seed: the gravity tangent is degenerate.");
                return null;
            }
            // P = I − e eᵀ; G = −s·dot(Pv, Pu)/|Pv|² (design §2 "静止角と重力").
            SpringVec3 projectedAxis = axis - equilibrium * SpringVec3.Dot(axis, equilibrium);
            SpringVec3 projectedGravity = gravityDirection -
                                          equilibrium * SpringVec3.Dot(gravityDirection, equilibrium);
            double denominator = projectedGravity.LengthSquared;
            if (denominator <= 1e-12d)
            {
                diagnostics.Add("Gravity seed: |Pv| is too small to identify G from the static angle.");
                return null;
            }

            var seeds = new Coefficients[shape.SegmentLengthsMetres.Count];
            for (int segment = 0; segment < seeds.Length; segment++)
            {
                Coefficients current = request.LegacySegmentCoefficients[segment];
                double gravity = Math.Max(0d, -current.Stiffness *
                    SpringVec3.Dot(projectedGravity, projectedAxis) / denominator);
                if (!Finite(gravity)) return null;
                seeds[segment] = new Coefficients(current.Stiffness, current.Drag, gravity);
                Coordinate coordinate = ToCoordinate(seeds[segment],
                    shape.SegmentLengthsMetres[segment], shape.ScalingFactor);
                if (coordinate.Q > qMaximum || coordinate.Gamma > gammaMaximum)
                {
                    diagnostics.Add("Gravity seed lies outside the initial search box; it is not evaluated.");
                    return null;
                }
            }
            diagnostics.Add("Gravity static-angle seed evaluated.");
            return seeds;
        }

        private static void AddMultiSegmentTaperSeeds(List<CandidateEvaluation> destination,
            FitRequest request, CenterCandidate center, CandidateEvaluation legacy,
            double qMaximum, double gammaMaximum)
        {
            int segmentCount = request.Shape.SegmentLengthsMetres.Count;
            if (segmentCount < 2) return;
            List<CandidateEvaluation> bases = destination
                .Where(item => item.IsEligible)
                .OrderBy(item => item, CandidateEvaluationComparer.Instance)
                .Take(2)
                .ToList();
            int profileCount = MultiSegmentTaperScales.GetLength(0);
            foreach (CandidateEvaluation basis in bases)
            {
                Coordinate[] baseCoordinates = ToCoordinates(basis.SegmentCoefficients, request.Shape);
                bool hasPositiveStiffness = false;
                for (int segment = 0; segment < segmentCount; segment++)
                {
                    if (baseCoordinates[segment].Q > 1e-12d)
                    {
                        hasPositiveStiffness = true;
                        break;
                    }
                }
                if (!hasPositiveStiffness) continue;

                for (int profile = 0; profile < profileCount; profile++)
                {
                    double rootScale = MultiSegmentTaperScales[profile, 0];
                    double tipScale = MultiSegmentTaperScales[profile, 1];
                    var tapered = new Coordinate[segmentCount];
                    for (int segment = 0; segment < segmentCount; segment++)
                    {
                        double t = (double)segment / (segmentCount - 1);
                        double scale = rootScale * (1d - t) + tipScale * t;
                        Coordinate source = baseCoordinates[segment];
                        tapered[segment] = new Coordinate(
                            Clamp(source.Q * scale, 0d, qMaximum),
                            source.Drag,
                            source.Gamma);
                    }
                    AddEvaluation(destination, request, center,
                        FromCoordinates(tapered, request.Shape), legacy, qMaximum, gammaMaximum);
                }
            }
        }

        private static void SearchSegmentCoordinates(List<CandidateEvaluation> destination,
            FitRequest request, CenterCandidate center, CandidateEvaluation seed,
            CandidateEvaluation legacy, double qMaximum, double gammaMaximum)
        {
            CandidateEvaluation best = seed;
            Coordinate[] baseCoordinates = ToCoordinates(best.SegmentCoefficients, request.Shape);
            double qWidth = qMaximum / 8d;
            double dragWidth = 1d / 8d;
            double gammaWidth = gammaMaximum / 8d;
            int shrinkCount = 0;
            int maxIterations = CoordinateSearchPasses * 3;
            for (int iteration = 0;
                 iteration < maxIterations && shrinkCount < CoordinateSearchPasses;
                 iteration++)
            {
                var working = (Coordinate[])baseCoordinates.Clone();
                CandidateEvaluation workingBest = best;
                bool improved = TryExploreAxes(destination, request, center, legacy,
                    qMaximum, gammaMaximum, working, qWidth, dragWidth, gammaWidth,
                    ref workingBest);
                if (!improved)
                {
                    improved = TryExploreCoupledPairs(destination, request, center, legacy,
                        qMaximum, gammaMaximum, working, qWidth, dragWidth, gammaWidth,
                        ref workingBest);
                }

                if (improved)
                {
                    var pattern = new Coordinate[working.Length];
                    for (int segment = 0; segment < working.Length; segment++)
                    {
                        pattern[segment] = new Coordinate(
                            Clamp(2d * working[segment].Q - baseCoordinates[segment].Q, 0d, qMaximum),
                            Clamp(2d * working[segment].Drag - baseCoordinates[segment].Drag, 0d, 1d),
                            Clamp(2d * working[segment].Gamma - baseCoordinates[segment].Gamma, 0d, gammaMaximum));
                    }
                    if (CoordinatesDiffer(pattern, working))
                    {
                        CandidateEvaluation patternEval = EvaluateCandidate(destination, request,
                            center, FromCoordinates(pattern, request.Shape), legacy,
                            qMaximum, gammaMaximum);
                        if (IsBetterEligible(patternEval, workingBest))
                        {
                            workingBest = patternEval;
                            working = pattern;
                        }
                    }
                    best = workingBest;
                    baseCoordinates = working;
                }
                else
                {
                    qWidth *= 0.5d;
                    dragWidth *= 0.5d;
                    gammaWidth *= 0.5d;
                    shrinkCount++;
                }
            }
        }

        private static bool TryExploreAxes(List<CandidateEvaluation> destination,
            FitRequest request, CenterCandidate center, CandidateEvaluation legacy,
            double qMaximum, double gammaMaximum, Coordinate[] working,
            double qWidth, double dragWidth, double gammaWidth,
            ref CandidateEvaluation best)
        {
            bool improved = false;
            for (int segment = 0; segment < working.Length; segment++)
            {
                if (TryStepAxis(destination, request, center, legacy, qMaximum, gammaMaximum,
                        working, segment, 0, qWidth, qMaximum, ref best))
                    improved = true;
                if (TryStepAxis(destination, request, center, legacy, qMaximum, gammaMaximum,
                        working, segment, 1, dragWidth, 1d, ref best))
                    improved = true;
                if (TryStepAxis(destination, request, center, legacy, qMaximum, gammaMaximum,
                        working, segment, 2, gammaWidth, gammaMaximum, ref best))
                    improved = true;
            }
            return improved;
        }

        private static bool TryStepAxis(List<CandidateEvaluation> destination,
            FitRequest request, CenterCandidate center, CandidateEvaluation legacy,
            double qMaximum, double gammaMaximum, Coordinate[] working, int segment,
            int axisIndex, double width, double maximum, ref CandidateEvaluation best)
        {
            Coordinate original = working[segment];
            double currentValue = axisIndex == 0
                ? original.Q
                : axisIndex == 1 ? original.Drag : original.Gamma;
            for (int sign = 1; sign >= -1; sign -= 2)
            {
                double nextValue = Clamp(currentValue + sign * width, 0d, maximum);
                if (Math.Abs(nextValue - currentValue) <= 1e-15d) continue;
                working[segment] = axisIndex == 0
                    ? new Coordinate(nextValue, original.Drag, original.Gamma)
                    : axisIndex == 1
                        ? new Coordinate(original.Q, nextValue, original.Gamma)
                        : new Coordinate(original.Q, original.Drag, nextValue);
                CandidateEvaluation evaluation = EvaluateCandidate(destination, request, center,
                    FromCoordinates(working, request.Shape), legacy, qMaximum, gammaMaximum);
                if (IsBetterEligible(evaluation, best))
                {
                    best = evaluation;
                    return true;
                }
                working[segment] = original;
            }
            return false;
        }

        private static bool TryExploreCoupledPairs(List<CandidateEvaluation> destination,
            FitRequest request, CenterCandidate center, CandidateEvaluation legacy,
            double qMaximum, double gammaMaximum, Coordinate[] working,
            double qWidth, double dragWidth, double gammaWidth,
            ref CandidateEvaluation best)
        {
            bool improved = false;
            bool probeGravityCoupling = request.Target.TargetStaticAngleRadians.HasValue;
            for (int segment = 0; segment < working.Length; segment++)
            {
                Coordinate original = working[segment];
                for (int sign = 1; sign >= -1; sign -= 2)
                {
                    double nextQ = Clamp(original.Q + sign * qWidth, 0d, qMaximum);
                    double nextDrag = Clamp(original.Drag + sign * dragWidth, 0d, 1d);
                    if (Math.Abs(nextQ - original.Q) <= 1e-15d ||
                        Math.Abs(nextDrag - original.Drag) <= 1e-15d)
                        continue;
                    working[segment] = new Coordinate(nextQ, nextDrag, original.Gamma);
                    CandidateEvaluation evaluation = EvaluateCandidate(destination, request, center,
                        FromCoordinates(working, request.Shape), legacy, qMaximum, gammaMaximum);
                    if (IsBetterEligible(evaluation, best))
                    {
                        best = evaluation;
                        improved = true;
                        break;
                    }
                    working[segment] = original;
                }

                original = working[segment];
                if (probeGravityCoupling || original.Gamma > 1e-12d)
                {
                    for (int sign = 1; sign >= -1; sign -= 2)
                    {
                        double nextQ = Clamp(original.Q + sign * qWidth, 0d, qMaximum);
                        double nextGamma = Clamp(original.Gamma + sign * gammaWidth, 0d, gammaMaximum);
                        if (Math.Abs(nextQ - original.Q) <= 1e-15d ||
                            Math.Abs(nextGamma - original.Gamma) <= 1e-15d)
                            continue;
                        working[segment] = new Coordinate(nextQ, original.Drag, nextGamma);
                        CandidateEvaluation evaluation = EvaluateCandidate(destination, request,
                            center, FromCoordinates(working, request.Shape), legacy,
                            qMaximum, gammaMaximum);
                        if (IsBetterEligible(evaluation, best))
                        {
                            best = evaluation;
                            improved = true;
                            break;
                        }
                        working[segment] = original;
                    }
                }
            }

            for (int segment = 0; segment < working.Length - 1; segment++)
            {
                Coordinate firstOriginal = working[segment];
                Coordinate secondOriginal = working[segment + 1];
                for (int sign = 1; sign >= -1; sign -= 2)
                {
                    double nextFirstQ = Clamp(firstOriginal.Q + sign * qWidth, 0d, qMaximum);
                    double nextSecondQ = Clamp(secondOriginal.Q - sign * qWidth, 0d, qMaximum);
                    if (Math.Abs(nextFirstQ - firstOriginal.Q) <= 1e-15d ||
                        Math.Abs(nextSecondQ - secondOriginal.Q) <= 1e-15d)
                        continue;
                    working[segment] = new Coordinate(nextFirstQ, firstOriginal.Drag,
                        firstOriginal.Gamma);
                    working[segment + 1] = new Coordinate(nextSecondQ, secondOriginal.Drag,
                        secondOriginal.Gamma);
                    CandidateEvaluation evaluation = EvaluateCandidate(destination, request, center,
                        FromCoordinates(working, request.Shape), legacy, qMaximum, gammaMaximum);
                    if (IsBetterEligible(evaluation, best))
                    {
                        best = evaluation;
                        improved = true;
                        break;
                    }
                    working[segment] = firstOriginal;
                    working[segment + 1] = secondOriginal;
                }
            }
            return improved;
        }

        private static CandidateEvaluation EvaluateCandidate(List<CandidateEvaluation> destination,
            FitRequest request, CenterCandidate center,
            IReadOnlyList<Coefficients> segmentCoefficients,
            CandidateEvaluation legacy, double qMaximum, double gammaMaximum)
        {
            CandidateEvaluation evaluation = Evaluate(request.Target.Waveforms,
                request.Shape, segmentCoefficients, center, legacy, true, qMaximum, gammaMaximum,
                request.Target.TargetStaticAngleRadians);
            destination.Add(evaluation);
            return evaluation;
        }

        private static bool IsBetterEligible(CandidateEvaluation candidate,
            CandidateEvaluation best)
        {
            return candidate.IsEligible &&
                   CandidateEvaluationComparer.Instance.Compare(candidate, best) < 0;
        }

        private static Coordinate[] ToCoordinates(IReadOnlyList<Coefficients> segmentCoefficients,
            ChainShape shape)
        {
            var result = new Coordinate[segmentCoefficients.Count];
            for (int segment = 0; segment < result.Length; segment++)
            {
                result[segment] = ToCoordinate(segmentCoefficients[segment],
                    shape.SegmentLengthsMetres[segment], shape.ScalingFactor);
            }
            return result;
        }

        private static Coefficients[] FromCoordinates(Coordinate[] coordinates, ChainShape shape)
        {
            var result = new Coefficients[coordinates.Length];
            for (int segment = 0; segment < result.Length; segment++)
            {
                result[segment] = FromCoordinate(coordinates[segment],
                    shape.SegmentLengthsMetres[segment], shape.ScalingFactor);
            }
            return result;
        }

        private static bool CoordinatesDiffer(Coordinate[] left, Coordinate[] right)
        {
            for (int segment = 0; segment < left.Length; segment++)
            {
                if (Math.Abs(left[segment].Q - right[segment].Q) > 1e-15d ||
                    Math.Abs(left[segment].Drag - right[segment].Drag) > 1e-15d ||
                    Math.Abs(left[segment].Gamma - right[segment].Gamma) > 1e-15d)
                    return true;
            }
            return false;
        }

        private static Coordinate ToCoordinate(Coefficients coefficients, double length,
            double scalingFactor)
        {
            return new Coordinate(
                ToCoordinate(coefficients.Stiffness, length, scalingFactor),
                coefficients.Drag,
                ToCoordinate(coefficients.Gravity, length, scalingFactor));
        }

        private static double ToCoordinate(double force, double referenceLength, double scalingFactor)
        {
            return force * scalingFactor * ReferenceStepSeconds / referenceLength;
        }

        private static Coefficients FromCoordinate(Coordinate coordinate,
            double referenceLength, double scalingFactor)
        {
            double conversion = referenceLength / (scalingFactor * ReferenceStepSeconds);
            return new Coefficients(coordinate.Q * conversion, coordinate.Drag,
                coordinate.Gamma * conversion);
        }

        private static double Clamp(double value, double minimum, double maximum)
        {
            return Math.Max(minimum, Math.Min(maximum, value));
        }

        private static CandidateEvaluation Evaluate(IReadOnlyList<Waveform> waveforms,
            ChainShape shape, IReadOnlyList<Coefficients> segmentCoefficients,
            CenterCandidate center,
            CandidateEvaluation legacy, bool requireStable, double qMaximum,
            double gammaMaximum, double? targetStaticAngleRadians = null)
        {
            var rejections = new List<string>();
            var diagnostics = new List<string>();
            if (shape == null || segmentCoefficients == null ||
                segmentCoefficients.Count != shape.SegmentLengthsMetres.Count)
            {
                return InvalidEvaluation(center, segmentCoefficients,
                    "One coefficient set per chain segment is required.");
            }
            for (int segment = 0; segment < segmentCoefficients.Count; segment++)
            {
                Coefficients coefficients = segmentCoefficients[segment];
                if (!Finite(coefficients.Stiffness) || coefficients.Stiffness < 0d ||
                    !Finite(coefficients.Drag) || coefficients.Drag < 0d || coefficients.Drag > 1d ||
                    !Finite(coefficients.Gravity) || coefficients.Gravity < 0d)
                {
                    return InvalidEvaluation(center, segmentCoefficients,
                        "Stiffness and gravity must be finite and non-negative; drag must be in [0, 1].");
                }
            }
            if (center.HasCenter && !center.HasRestPosition)
                return InvalidEvaluation(center, segmentCoefficients,
                    "The center rest position is unknown.");
            if (center.HasCenter && center.NodeId < 0)
                return InvalidEvaluation(center, segmentCoefficients, "A center candidate has no node ID.");
            if (!center.HasCenter && (center.TransportsRootTranslation || center.TransportsParentRotation))
                return InvalidEvaluation(center, segmentCoefficients,
                    "A centerless candidate cannot transport motion.");

            var rootErrors = new List<WaveformError>();
            var parentErrors = new List<WaveformError>();
            var releaseErrors = new List<WaveformError>();
            bool stable = true;
            var waveformErrors = new List<double>(waveforms.Count);
            var waveformDiagnostics = new List<WaveformDiagnostic>(waveforms.Count);
            for (int waveformIndex = 0; waveformIndex < waveforms.Count; waveformIndex++)
            {
                Waveform waveform = waveforms[waveformIndex];
                if (!TrySimulateNormalizedResponse(waveform, shape, segmentCoefficients, center,
                        requireStable, out SpringVec3[] output, out bool waveformStable,
                        out string simulationFailure))
                {
                    rejections.Add(simulationFailure);
                    return InvalidEvaluation(center, segmentCoefficients, simulationFailure);
                }
                stable &= waveformStable;
                if (!waveformStable)
                    diagnostics.Add(waveform.Channel + " linearization is not strictly stable.");

                WaveformError error = MeasureError(waveform, output,
                    shape.ChainLengthMetres, waveformIndex);
                if (!Finite(error.E))
                {
                    rejections.Add("The waveform error is non-finite.");
                    return InvalidEvaluation(center, segmentCoefficients, rejections[0]);
                }
                waveformErrors.Add(error.E);
                waveformDiagnostics.Add(error.Diagnostic);
                if (legacy != null)
                {
                    if (waveformIndex >= legacy.WaveformErrors.Count)
                    {
                        rejections.Add("The candidate and Legacy waveform sets do not match.");
                    }
                    else if (!waveform.RepeatError95Percent.HasValue ||
                             waveform.RepeatError95Percent.Value > MaximumRepeatError)
                    {
                        rejections.Add(waveform.Channel + " waveform " + waveformIndex +
                                       " has no admissible repeat-error measurement.");
                    }
                    else if (error.E > legacy.WaveformErrors[waveformIndex] +
                             waveform.RepeatError95Percent.Value)
                    {
                        rejections.Add(waveform.Channel + " waveform " + waveformIndex +
                                       " E exceeds its Legacy result beyond the repeat-error tolerance.");
                    }
                }
                if (error.OutputSuppressed && legacy != null)
                    rejections.Add(waveform.Channel + " target moves above the noise threshold but the candidate stays below it.");
                if (waveform.Channel == InputChannel.RootTranslation) rootErrors.Add(error);
                else if (waveform.Channel == InputChannel.ParentRotation) parentErrors.Add(error);
                else releaseErrors.Add(error);
            }

            double rootMaximum = MaximumError(rootErrors);
            double rootMean = MeanError(rootErrors);
            double parentMaximum = MaximumError(parentErrors);
            double parentMean = MeanError(parentErrors);
            double releaseMaximum = MaximumError(releaseErrors);
            double releaseMean = MeanError(releaseErrors);
            if (rootErrors.Count == 0 || parentErrors.Count == 0 || releaseErrors.Count == 0)
            {
                rejections.Add("root_trans, parent_rot, and release errors are required.");
            }

            for (int segment = 0; segment < segmentCoefficients.Count; segment++)
            {
                Coordinate coordinate = ToCoordinate(segmentCoefficients[segment],
                    shape.SegmentLengthsMetres[segment], shape.ScalingFactor);
                if (qMaximum > 0d && coordinate.Q >= qMaximum * (1d - BoundaryWarningTolerance))
                    diagnostics.Add("q is at the search upper bound for segment " + segment + ".");
                if (gammaMaximum > 0d &&
                    coordinate.Gamma >= gammaMaximum * (1d - BoundaryWarningTolerance))
                    diagnostics.Add("gamma is at the search upper bound for segment " + segment + ".");
            }

            double staticAngle = StaticAngleRadians(segmentCoefficients[0], shape);
            double staticError = targetStaticAngleRadians.HasValue
                ? Math.Abs(staticAngle - Math.Abs(targetStaticAngleRadians.Value)) / (5d * Math.PI / 180d)
                : 0d;
            if (targetStaticAngleRadians.HasValue &&
                (!Finite(staticAngle) || !Finite(staticError)))
                rejections.Add("The candidate static angle is not finite.");

            bool valid = rootErrors.Count > 0 && parentErrors.Count > 0 &&
                         releaseErrors.Count > 0 && rejections.Count == 0;
            bool eligible = valid && (!requireStable || stable);
            return new CandidateEvaluation(center, segmentCoefficients, valid, stable, eligible,
                rootMaximum, rootMean, parentMaximum, parentMean,
                releaseMaximum, releaseMean, staticAngle, staticError,
                waveformErrors, waveformDiagnostics, rejections, diagnostics);
        }

        private static CandidateEvaluation InvalidEvaluation(CenterCandidate center,
            IReadOnlyList<Coefficients> segmentCoefficients, string reason)
        {
            return new CandidateEvaluation(center, segmentCoefficients, false, false, false,
                double.PositiveInfinity, double.PositiveInfinity,
                double.PositiveInfinity, double.PositiveInfinity,
                double.PositiveInfinity, double.PositiveInfinity,
                double.NaN, double.PositiveInfinity, Array.Empty<double>(),
                Array.Empty<WaveformDiagnostic>(),
                new[] { reason }, Array.Empty<string>());
        }

        private static double MaximumError(IReadOnlyList<WaveformError> errors)
        {
            double maximum = 0d;
            foreach (WaveformError error in errors) maximum = Math.Max(maximum, error.E);
            return errors.Count == 0 ? double.PositiveInfinity : maximum;
        }

        private static double MeanError(IReadOnlyList<WaveformError> errors)
        {
            if (errors.Count == 0) return double.PositiveInfinity;
            double sum = 0d;
            foreach (WaveformError error in errors) sum += error.E;
            return sum / errors.Count;
        }

        private static WaveformError MeasureError(Waveform waveform,
            IReadOnlyList<SpringVec3> output, double chainLength, int waveformIndex)
        {
            double sumSquares = 0d;
            double peakTarget = 0d;
            double peakOutput = 0d;
            int targetPeakIndex = 0;
            int outputPeakIndex = 0;
            for (int i = 0; i < waveform.Frames.Count; i++)
            {
                SpringVec3 target = waveform.Frames[i].TargetNormalizedOffset;
                SpringVec3 difference = output[i] - target;
                sumSquares += difference.LengthSquared;
                double targetMagnitude = target.Length;
                double outputMagnitude = output[i].Length;
                if (targetMagnitude > peakTarget)
                {
                    peakTarget = targetMagnitude;
                    targetPeakIndex = i;
                }
                if (outputMagnitude > peakOutput)
                {
                    peakOutput = outputMagnitude;
                    outputPeakIndex = i;
                }
            }

            double epsilon = Math.Max(waveform.NoiseFloorNormalized * 3d,
                MinimumRestDisplacementMetres / chainLength);
            double scale = peakTarget > epsilon ? peakTarget : epsilon;
            double rms = Math.Sqrt(sumSquares / waveform.Frames.Count);
            double error = rms / scale + 0.5d * Math.Abs(peakOutput - peakTarget) / scale;
            bool targetMoves = peakTarget > epsilon;
            bool suppressed = targetMoves && peakOutput <= epsilon;
            SpringVec3 targetPeak = waveform.Frames[targetPeakIndex].TargetNormalizedOffset;
            SpringVec3 outputPeak = output[outputPeakIndex];
            double? phaseLag = outputPeakIndex == targetPeakIndex
                ? 0d
                : waveform.Frames[outputPeakIndex].TimeSeconds -
                  waveform.Frames[targetPeakIndex].TimeSeconds;
            double? repeatError = waveform.RepeatError95Percent;
            bool determined = repeatError.HasValue && repeatError.Value <= MaximumRepeatError;
            string status = !repeatError.HasValue
                ? "undetermined-repeat-error-unmeasured"
                : repeatError.Value > MaximumRepeatError
                    ? "undetermined-repeat-error-exceeds-cap"
                    : "measured";
            var diagnostic = new WaveformDiagnostic(waveformIndex, waveform.Channel, error,
                peakTarget, peakOutput, targetPeak.NormalizedSafe(), outputPeak.NormalizedSafe(),
                waveform.Frames[targetPeakIndex].TimeSeconds,
                waveform.Frames[outputPeakIndex].TimeSeconds, phaseLag,
                FindSettlingTime(waveform, waveform.Frames.Select(frame =>
                    frame.TargetNormalizedOffset).ToArray()),
                FindSettlingTime(waveform, output), repeatError, determined, status);
            return new WaveformError(error, peakTarget, peakOutput, targetMoves, suppressed,
                diagnostic);
        }

        private static double? FindSettlingTime(Waveform waveform,
            IReadOnlyList<SpringVec3> samples)
        {
            if (samples.Count == 0) return null;
            SpringVec3 final = samples[samples.Count - 1];
            double peak = samples.Max(item => item.Length);
            double band = Math.Max(peak * 0.02d, waveform.NoiseFloorNormalized * 3d);
            for (int index = 0; index < samples.Count; index++)
            {
                if (waveform.Frames[index].TimeSeconds < waveform.InputEndTimeSeconds) continue;
                bool remainsSettled = true;
                for (int check = index; check < samples.Count; check++)
                {
                    if ((samples[check] - final).Length > band)
                    {
                        remainsSettled = false;
                        break;
                    }
                }
                if (remainsSettled)
                    return waveform.Frames[index].TimeSeconds - waveform.InputEndTimeSeconds;
            }
            return null;
        }

        internal static bool TrySimulateNormalizedResponse(Waveform waveform,
            ChainShape shape, Coefficients coefficients, CenterCandidate center,
            bool requireStable, out SpringVec3[] response, out bool stable,
            out string failureReason)
        {
            IReadOnlyList<Coefficients> segmentCoefficients = Enumerable.Repeat(coefficients,
                shape == null ? 0 : shape.SegmentLengthsMetres.Count).ToArray();
            return TrySimulateNormalizedResponse(waveform, shape, segmentCoefficients,
                center, requireStable, out response, out stable, out failureReason);
        }

        internal static bool TrySimulateNormalizedResponse(Waveform waveform,
            ChainShape shape, IReadOnlyList<Coefficients> segmentCoefficients,
            CenterCandidate center, bool requireStable,
            out SpringVec3[] response, out bool stable, out string failureReason)
        {
            response = Array.Empty<SpringVec3>();
            stable = true;
            failureReason = string.Empty;
            if (waveform == null || shape == null || waveform.Frames.Count < 2)
            {
                failureReason = "A waveform with at least two samples and a chain shape is required.";
                return false;
            }

            SpringVec3 axis = shape.LocalBoneAxis.NormalizedSafe();
            SpringVec3 gravityDirection = shape.GravityDirection.NormalizedSafe();
            int segmentCount = shape.SegmentLengthsMetres.Count;
            if (axis.Length <= 1e-12d || gravityDirection.Length <= 1e-12d ||
                segmentCount == 0 || segmentCoefficients == null ||
                segmentCoefficients.Count != segmentCount ||
                shape.SegmentLocalRotations.Count != segmentCount)
            {
                failureReason = "The rest axis, gravity direction, or per-segment data is invalid.";
                return false;
            }

            PhysBoneAngleVector[] currentAngles = InitialAngles(waveform, segmentCount,
                true, out failureReason);
            if (currentAngles == null) return false;
            PhysBoneAngleVector[] previousAngles = InitialAngles(waveform, segmentCount,
                false, out failureReason);
            if (previousAngles == null) return false;

            Frame firstFrame = waveform.Frames[0];
            if (!TryBuildInitialTailChain(firstFrame, shape, axis, currentAngles,
                    out SpringVec3[] currentTails, out failureReason) ||
                !TryBuildInitialTailChain(firstFrame, shape, axis, previousAngles,
                    out SpringVec3[] previousTails, out failureReason))
                return false;

            var states = new SpringTailState[segmentCount];
            SpringQuat firstRotation = Normalize(firstFrame.ParentRotation);
            SpringAffineTransform? firstCenter = GetCenterTransform(
                firstFrame, shape, center, firstRotation);
            for (int segment = 0; segment < segmentCount; segment++)
            {
                SpringVec3 storedCurrent = firstCenter.HasValue
                    ? firstCenter.Value.InverseTransformPoint(currentTails[segment])
                    : currentTails[segment];
                SpringVec3 storedPrevious = firstCenter.HasValue
                    ? firstCenter.Value.InverseTransformPoint(previousTails[segment])
                    : previousTails[segment];
                states[segment] = new SpringTailState(storedCurrent, storedPrevious);
            }

            response = new SpringVec3[waveform.Frames.Count];
            SpringVec3 restTip = GetRestChainTip(firstFrame, shape, axis);
            response[0] = firstRotation.Inverse().Rotate(
                currentTails[segmentCount - 1] - restTip) * (1d / shape.ChainLengthMetres);
            for (int frameIndex = 1; frameIndex < waveform.Frames.Count; frameIndex++)
            {
                Frame frame = waveform.Frames[frameIndex];
                double deltaTime = frame.TimeSeconds - waveform.Frames[frameIndex - 1].TimeSeconds;
                if (!Finite(deltaTime) || deltaTime <= 0d)
                {
                    failureReason = "A waveform has a non-positive time interval.";
                    return false;
                }

                SpringQuat rootRotation = Normalize(frame.ParentRotation);
                SpringQuat inverseRootRotation = rootRotation.Inverse();
                SpringAffineTransform? currentCenter = GetCenterTransform(
                    frame, shape, center, rootRotation);
                SpringVec3 head = GetRootHeadPosition(frame, shape, rootRotation);
                SpringQuat parentRotation = rootRotation;
                SpringVec3 restHead = GetRootHeadPosition(frame, shape, rootRotation);
                SpringQuat restParentRotation = rootRotation;

                for (int segment = 0; segment < segmentCount; segment++)
                {
                    double length = shape.SegmentLengthsMetres[segment];
                    SpringQuat localRotation = shape.SegmentLocalRotations[segment];
                    SpringQuat jointRotation = Normalize(SpringQuat.Multiply(
                        parentRotation, localRotation));
                    SpringVec3 worldAxis = jointRotation.Rotate(axis).NormalizedSafe();
                    SpringQuat restJointRotation = Normalize(SpringQuat.Multiply(
                        restParentRotation, localRotation));
                    SpringVec3 restWorldAxis = restJointRotation.Rotate(axis).NormalizedSafe();
                    SpringVec3 expectedTail = restHead + restWorldAxis * length;

                    Coefficients coefficients = segmentCoefficients[segment];
                    if (!TryLinearizeAtEquilibrium(coefficients, worldAxis,
                            gravityDirection, length, shape.ScalingFactor, deltaTime,
                            out SpringLinearization linearization,
                            out SpringResponseFailure linearizationFailure))
                    {
                        failureReason = "The segment equilibrium linearization failed: " +
                                        linearizationFailure + ".";
                        return false;
                    }
                    if (!linearization.IsStable)
                    {
                        stable = false;
                        if (requireStable)
                        {
                            failureReason = "A segment's equilibrium linearization is not strictly stable.";
                            return false;
                        }
                    }

                    var parameters = new SpringStepParameters(head, parentRotation,
                        localRotation, axis, length, coefficients.Stiffness,
                        coefficients.Drag, gravityDirection, coefficients.Gravity,
                        SpringVec3.Zero, deltaTime, shape.ScalingFactor, currentCenter);
                    SpringTailState next = SpringResponseModel.StepVrm1(parameters, states[segment]);
                    SpringVec3 tailWorld = currentCenter.HasValue
                        ? currentCenter.Value.TransformPoint(next.Current)
                        : next.Current;
                    SpringVec3 projected = tailWorld - head;
                    if (!tailWorld.IsFinite || !projected.IsFinite ||
                        Math.Abs(projected.Length - length) > Math.Max(1e-10d, length * 1e-6d))
                    {
                        failureReason = "A spring step produced a non-finite or length-invalid tail.";
                        return false;
                    }
                    // No rest-axis sign check here: a gravity equilibrium may legitimately lie at or
                    // beyond 90° from the rest axis (design §2). The negative length projection is
                    // checked on the equilibrium linearization (L + σh·dot(q, e) > 0).

                    SpringQuat deltaRotation = FromToRotation(worldAxis, projected.NormalizedSafe());
                    parentRotation = Normalize(SpringQuat.Multiply(deltaRotation, jointRotation));
                    states[segment] = next;
                    head = tailWorld;
                    restHead = expectedTail;
                    restParentRotation = restJointRotation;
                }

                response[frameIndex] = inverseRootRotation.Rotate(head - restHead) *
                                       (1d / shape.ChainLengthMetres);
                if (!response[frameIndex].IsFinite)
                {
                    failureReason = "The normalized response is not finite.";
                    return false;
                }
            }
            return true;
        }

        private static PhysBoneAngleVector[] InitialAngles(Waveform waveform,
            int segmentCount, bool current, out string failureReason)
        {
            failureReason = string.Empty;
            IReadOnlyList<PhysBoneAngleVector> segmentAngles = current
                ? waveform.InitialSegmentCurrent
                : waveform.InitialSegmentPrevious;
            if (segmentAngles.Count == segmentCount) return segmentAngles.ToArray();
            if (segmentCount == 1)
                return new[] { current ? waveform.InitialCurrent : waveform.InitialPrevious };
            if (waveform.InitialCurrent.Magnitude > 1e-12d ||
                waveform.InitialPrevious.Magnitude > 1e-12d)
            {
                failureReason = "A multi-segment waveform needs explicit initial angles per segment.";
                return null;
            }
            return new PhysBoneAngleVector[segmentCount];
        }

        private static bool TryBuildInitialTailChain(Frame frame, ChainShape shape,
            SpringVec3 axis, IReadOnlyList<PhysBoneAngleVector> angles,
            out SpringVec3[] tails, out string failureReason)
        {
            tails = new SpringVec3[shape.SegmentLengthsMetres.Count];
            failureReason = string.Empty;
            SpringQuat parentRotation = Normalize(frame.ParentRotation);
            SpringVec3 head = GetRootHeadPosition(frame, shape, parentRotation);
            for (int segment = 0; segment < tails.Length; segment++)
            {
                SpringQuat jointRotation = Normalize(SpringQuat.Multiply(parentRotation,
                    shape.SegmentLocalRotations[segment]));
                SpringVec3 worldAxis = jointRotation.Rotate(axis).NormalizedSafe();
                SpringVec3 localDirection = DirectionFromAngles(angles[segment], shape);
                SpringVec3 worldDirection = jointRotation.Rotate(localDirection).NormalizedSafe();
                double length = shape.SegmentLengthsMetres[segment];
                if (worldAxis.Length <= 1e-12d || worldDirection.Length <= 1e-12d)
                {
                    failureReason = "The initial spring state contains a degenerate segment direction.";
                    return false;
                }

                tails[segment] = head + worldDirection * length;
                SpringQuat deltaRotation = FromToRotation(worldAxis, worldDirection);
                parentRotation = Normalize(SpringQuat.Multiply(deltaRotation, jointRotation));
                head = tails[segment];
            }
            return true;
        }

        private static SpringVec3 DirectionFromAngles(PhysBoneAngleVector angle,
            ChainShape shape)
        {
            double magnitude = angle.Magnitude;
            double scale = magnitude > 1e-12d ? Math.Sin(magnitude) / magnitude : 1d;
            return shape.LocalBoneAxis.NormalizedSafe() * Math.Cos(magnitude) +
                   shape.LocalTangentX * (angle.X * scale) +
                   shape.LocalTangentY * (angle.Y * scale);
        }

        private static SpringVec3 GetRootHeadPosition(Frame frame, ChainShape shape,
            SpringQuat rootRotation)
        {
            return frame.RootTranslation + shape.ParentPivot +
                   rootRotation.Rotate(shape.LeverArm);
        }

        private static SpringVec3 GetRestChainTip(Frame frame, ChainShape shape,
            SpringVec3 axis)
        {
            SpringQuat rootRotation = Normalize(frame.ParentRotation);
            SpringQuat parentRotation = rootRotation;
            SpringVec3 head = GetRootHeadPosition(frame, shape, rootRotation);
            for (int segment = 0; segment < shape.SegmentLengthsMetres.Count; segment++)
            {
                SpringQuat jointRotation = Normalize(SpringQuat.Multiply(parentRotation,
                    shape.SegmentLocalRotations[segment]));
                head += jointRotation.Rotate(axis) * shape.SegmentLengthsMetres[segment];
                parentRotation = jointRotation;
            }
            return head;
        }

        private static SpringAffineTransform? GetCenterTransform(Frame frame,
            ChainShape shape, CenterCandidate candidate, SpringQuat parentRotation)
        {
            if (!candidate.HasCenter) return null;
            SpringVec3 position = shape.ParentPivot + candidate.OffsetFromParentPivot;
            if (candidate.TransportsRootTranslation) position += frame.RootTranslation;
            if (candidate.TransportsParentRotation)
                position = shape.ParentPivot + parentRotation.Rotate(candidate.OffsetFromParentPivot) +
                           (candidate.TransportsRootTranslation ? frame.RootTranslation : SpringVec3.Zero);
            SpringQuat rotation = candidate.TransportsParentRotation
                ? parentRotation
                : SpringQuat.Identity;
            return new SpringAffineTransform(position, rotation, new SpringVec3(1d, 1d, 1d));
        }

        private static bool TryLinearizeAtEquilibrium(Coefficients coefficients,
            SpringVec3 worldAxis, SpringVec3 gravityDirection, double length,
            double scalingFactor, double deltaTime,
            out SpringLinearization linearization, out SpringResponseFailure failure)
        {
            SpringVec3 force = worldAxis * coefficients.Stiffness +
                               gravityDirection * coefficients.Gravity;
            SpringVec3 equilibrium = force.NormalizedSafe();
            if (equilibrium.Length <= 1e-12d)
            {
                return SpringResponseModel.TryLinearizeFromAxialForce(0d,
                    coefficients.Drag, length, scalingFactor, deltaTime,
                    out linearization, out failure);
            }

            double axialForce = SpringVec3.Dot(force, equilibrium);
            double projectedLength = length + scalingFactor * deltaTime * axialForce;
            if (!Finite(axialForce) || !Finite(projectedLength) || projectedLength <= 0d)
            {
                linearization = default(SpringLinearization);
                failure = SpringResponseFailure.NegativeAxialForce;
                return false;
            }
            return SpringResponseModel.TryLinearizeFromAxialForce(axialForce,
                coefficients.Drag, length, scalingFactor, deltaTime,
                out linearization, out failure);
        }

        private static SpringQuat FromToRotation(SpringVec3 from, SpringVec3 to)
        {
            SpringVec3 source = from.NormalizedSafe();
            SpringVec3 destination = to.NormalizedSafe();
            double dot = Clamp(SpringVec3.Dot(source, destination), -1d, 1d);
            SpringVec3 cross = SpringVec3.Cross(source, destination);
            if (dot > 0d && cross.LengthSquared <= 1e-300d) return SpringQuat.Identity;
            if (dot <= -1d + 1e-12d)
            {
                SpringVec3 seed = Math.Abs(source.X) < 0.9d
                    ? new SpringVec3(1d, 0d, 0d)
                    : new SpringVec3(0d, 1d, 0d);
                SpringVec3 turnAxis = SpringVec3.Cross(source, seed).NormalizedSafe();
                return new SpringQuat(turnAxis.X, turnAxis.Y, turnAxis.Z, 0d);
            }

            double scale = Math.Sqrt((1d + dot) * 2d);
            double inverse = 1d / scale;
            return Normalize(new SpringQuat(cross.X * inverse, cross.Y * inverse,
                cross.Z * inverse, scale * 0.5d));
        }

        private static double QuaternionNormError(SpringQuat rotation)
        {
            double normSquared = rotation.X * rotation.X + rotation.Y * rotation.Y +
                                 rotation.Z * rotation.Z + rotation.W * rotation.W;
            return Math.Abs(normSquared - 1d);
        }

        private static SpringQuat Normalize(SpringQuat rotation)
        {
            double lengthSquared = rotation.X * rotation.X + rotation.Y * rotation.Y +
                                   rotation.Z * rotation.Z + rotation.W * rotation.W;
            double inverseLength = 1d / Math.Sqrt(lengthSquared);
            return new SpringQuat(rotation.X * inverseLength, rotation.Y * inverseLength,
                rotation.Z * inverseLength, rotation.W * inverseLength);
        }

        private static double StaticAngleRadians(Coefficients coefficients, ChainShape shape)
        {
            SpringVec3 axis = shape.LocalBoneAxis.NormalizedSafe();
            SpringVec3 gravity = shape.GravityDirection.NormalizedSafe();
            SpringVec3 equilibrium = axis * coefficients.Stiffness + gravity * coefficients.Gravity;
            if (equilibrium.Length <= 1e-15d) return double.NaN;
            double cosine = Clamp(SpringVec3.Dot(axis, equilibrium.NormalizedSafe()), -1d, 1d);
            return Math.Acos(cosine);
        }

        private static bool TryGetEquilibriumDirection(SpringVec3 restAxis,
            SpringVec3 gravityDirection, double staticAngleRadians,
            out SpringVec3 equilibrium)
        {
            equilibrium = SpringVec3.Zero;
            if (!Finite(staticAngleRadians) || staticAngleRadians < 0d ||
                staticAngleRadians >= Math.PI) return false;
            SpringVec3 axis = restAxis.NormalizedSafe();
            SpringVec3 gravity = gravityDirection.NormalizedSafe();
            if (axis.Length <= 1e-12d || gravity.Length <= 1e-12d) return false;
            if (staticAngleRadians <= 1e-12d)
            {
                equilibrium = axis;
                return true;
            }

            SpringVec3 gravityTangent = gravity - axis * SpringVec3.Dot(gravity, axis);
            if (gravityTangent.Length <= 1e-12d) return false;
            equilibrium = axis * Math.Cos(staticAngleRadians) +
                          gravityTangent.NormalizedSafe() * Math.Sin(staticAngleRadians);
            equilibrium = equilibrium.NormalizedSafe();
            return equilibrium.Length > 1e-12d && equilibrium.IsFinite;
        }

        private static bool Finite(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }

        private sealed class CandidateEvaluationComparer : IComparer<CandidateEvaluation>
        {
            internal static readonly CandidateEvaluationComparer Instance =
                new CandidateEvaluationComparer();

            public int Compare(CandidateEvaluation left, CandidateEvaluation right)
            {
                if (ReferenceEquals(left, right)) return 0;
                if (left == null) return 1;
                if (right == null) return -1;
                int comparison = right.IsEligible.CompareTo(left.IsEligible);
                if (comparison != 0) return comparison;
                comparison = CompareFinite(left.ObjectiveMaximumE, right.ObjectiveMaximumE);
                if (comparison != 0) return comparison;
                comparison = CompareFinite(left.ObjectiveMeanE, right.ObjectiveMeanE);
                if (comparison != 0) return comparison;
                comparison = CompareFinite(left.ReleaseObjective, right.ReleaseObjective);
                if (comparison != 0) return comparison;
                comparison = CompareFinite(left.StaticAngleError, right.StaticAngleError);
                if (comparison != 0) return comparison;
                comparison = left.Center.NodeId.CompareTo(right.Center.NodeId);
                if (comparison != 0) return comparison;
                comparison = CompareFinite(left.Coefficients.Stiffness, right.Coefficients.Stiffness);
                if (comparison != 0) return comparison;
                comparison = CompareFinite(left.Coefficients.Drag, right.Coefficients.Drag);
                if (comparison != 0) return comparison;
                comparison = CompareFinite(left.Coefficients.Gravity, right.Coefficients.Gravity);
                if (comparison != 0) return comparison;
                int count = Math.Min(left.SegmentCoefficients.Count,
                    right.SegmentCoefficients.Count);
                for (int segment = 1; segment < count; segment++)
                {
                    Coefficients leftSegment = left.SegmentCoefficients[segment];
                    Coefficients rightSegment = right.SegmentCoefficients[segment];
                    comparison = CompareFinite(leftSegment.Stiffness, rightSegment.Stiffness);
                    if (comparison != 0) return comparison;
                    comparison = CompareFinite(leftSegment.Drag, rightSegment.Drag);
                    if (comparison != 0) return comparison;
                    comparison = CompareFinite(leftSegment.Gravity, rightSegment.Gravity);
                    if (comparison != 0) return comparison;
                }
                return left.SegmentCoefficients.Count.CompareTo(right.SegmentCoefficients.Count);
            }

            private static int CompareFinite(double left, double right)
            {
                if (double.IsNaN(left)) return double.IsNaN(right) ? 0 : 1;
                if (double.IsNaN(right)) return -1;
                return left.CompareTo(right);
            }
        }
    }
}
