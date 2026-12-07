using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using AvatarTransmute.ThirdParty.Newtonsoft.Json;
using AvatarTransmute.ThirdParty.Newtonsoft.Json.Linq;

namespace AvatarTransmute.Vrm
{
    internal enum PhysBoneVersion
    {
        V1_0 = 0,
        V1_1 = 1
    }

    internal enum PhysBoneIntegration
    {
        Simplified = 0,
        Advanced = 1
    }

    internal enum PhysBoneResponseImmobileType
    {
        AllMotion = 0,
        World = 1
    }

    internal enum PhysBoneResponseConfidence
    {
        Rejected = 0,
        Low = 1,
        Medium = 2,
        High = 3
    }

    internal enum PhysBoneResponseSource
    {
        Uncalibrated = 0,
        DirectMeasurement = 1,
        InRangeInterpolation = 2
    }

    internal enum PhysBoneResponseFailure
    {
        None = 0,
        InvalidSettings,
        InvalidCalibrationSample,
        InvalidMeasurement,
        DuplicateMeasurement,
        NoCalibrationData,
        SdkVersionMismatch,
        PhysBoneVersionMismatch,
        IntegrationMismatch,
        ImmobileTypeMismatch,
        TimeStepMismatch,
        OutsideCalibratedRange,
        MissingCalibrationPoint,
        MeasurementRejected,
        UnstableCalibration,
        NoUsableCalibrationSamples,
        CalibrationSeriesMismatch,
        RankDeficientApproximationCalibration,
        InconsistentApproximationCalibration,
        InvalidTableJson,
        UnsupportedTableSchema,
        FileReadFailed,
        FileWriteFailed
    }

    internal sealed class PhysBoneResponseModelException : Exception
    {
        internal PhysBoneResponseFailure Failure { get; }

        internal PhysBoneResponseModelException(PhysBoneResponseFailure failure, string message)
            : base(message)
        {
            Failure = failure;
        }

        internal PhysBoneResponseModelException(PhysBoneResponseFailure failure, string message,
            Exception inner)
            : base(message, inner)
        {
            Failure = failure;
        }
    }

    internal static class PhysBoneResponseMath
    {
        internal const double DefaultRelativeTolerance = 1e-9d;

        internal static bool IsFinite(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }

        internal static bool IsKnownSdkVersion(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return false;
            string normalized = value.Trim();
            return !string.Equals(normalized, "unknown", StringComparison.OrdinalIgnoreCase) &&
                   !string.Equals(normalized, "unavailable", StringComparison.OrdinalIgnoreCase) &&
                   !string.Equals(normalized, "not available", StringComparison.OrdinalIgnoreCase) &&
                   !string.Equals(normalized, "n/a", StringComparison.OrdinalIgnoreCase);
        }

        internal static double Clamp(double value, double minimum, double maximum)
        {
            return Math.Max(minimum, Math.Min(maximum, value));
        }

        internal static bool NearlyEqual(double left, double right, double relativeTolerance)
        {
            if (!IsFinite(left) || !IsFinite(right)) return false;
            double scale = Math.Max(1d, Math.Max(Math.Abs(left), Math.Abs(right)));
            return Math.Abs(left - right) <= Math.Max(0d, relativeTolerance) * scale;
        }

        internal static double NormalizeZero(double value)
        {
            return value == 0d ? 0d : value;
        }
    }

    internal readonly struct PhysBoneSettingsKey : IEquatable<PhysBoneSettingsKey>,
        IComparable<PhysBoneSettingsKey>
    {
        internal const double TimeStepRelativeTolerance = 1e-6d;
        internal const double SettingRelativeTolerance = 1e-9d;

        internal readonly string SdkVersion;
        internal readonly PhysBoneVersion Version;
        internal readonly PhysBoneIntegration Integration;
        internal readonly double TimeStepSeconds;
        internal readonly double Pull;
        internal readonly double SpringOrMomentum;
        internal readonly double Stiffness;
        internal readonly double Gravity;
        internal readonly double GravityFalloff;
        internal readonly double Immobile;
        internal readonly PhysBoneResponseImmobileType ImmobileType;

        internal PhysBoneSettingsKey(
            string sdkVersion,
            PhysBoneVersion version,
            PhysBoneIntegration integration,
            double timeStepSeconds,
            double pull,
            double springOrMomentum,
            double stiffness,
            double gravity,
            double gravityFalloff,
            double immobile,
            PhysBoneResponseImmobileType immobileType)
        {
            SdkVersion = sdkVersion ?? string.Empty;
            Version = version;
            Integration = integration;
            TimeStepSeconds = PhysBoneResponseMath.NormalizeZero(timeStepSeconds);
            Pull = PhysBoneResponseMath.NormalizeZero(pull);
            SpringOrMomentum = PhysBoneResponseMath.NormalizeZero(springOrMomentum);
            Stiffness = PhysBoneResponseMath.NormalizeZero(stiffness);
            Gravity = PhysBoneResponseMath.NormalizeZero(gravity);
            GravityFalloff = PhysBoneResponseMath.NormalizeZero(gravityFalloff);
            Immobile = PhysBoneResponseMath.NormalizeZero(immobile);
            ImmobileType = immobileType;
        }

        internal bool IsValid
        {
            get
            {
                if (!PhysBoneResponseMath.IsKnownSdkVersion(SdkVersion)) return false;
                if (!PhysBoneResponseMath.IsFinite(TimeStepSeconds) || TimeStepSeconds <= 0d)
                    return false;
                if (!PhysBoneResponseMath.IsFinite(Pull) || Pull < 0d) return false;
                if (!PhysBoneResponseMath.IsFinite(SpringOrMomentum) || SpringOrMomentum < 0d)
                    return false;
                if (!PhysBoneResponseMath.IsFinite(Stiffness) || Stiffness < 0d) return false;
                if (!PhysBoneResponseMath.IsFinite(Gravity)) return false;
                if (!PhysBoneResponseMath.IsFinite(GravityFalloff) ||
                    GravityFalloff < 0d || GravityFalloff > 1d) return false;
                if (!PhysBoneResponseMath.IsFinite(Immobile) || Immobile < 0d) return false;
                return true;
            }
        }

        internal bool MatchesScope(PhysBoneSettingsKey other)
        {
            return string.Equals(SdkVersion, other.SdkVersion, StringComparison.Ordinal) &&
                   Version == other.Version &&
                   Integration == other.Integration &&
                   ImmobileType == other.ImmobileType &&
                   PhysBoneResponseMath.NearlyEqual(TimeStepSeconds, other.TimeStepSeconds,
                       TimeStepRelativeTolerance);
        }

        internal bool NearlyEquals(PhysBoneSettingsKey other, double relativeTolerance)
        {
            return MatchesScope(other) &&
                   PhysBoneResponseMath.NearlyEqual(Pull, other.Pull, relativeTolerance) &&
                   PhysBoneResponseMath.NearlyEqual(SpringOrMomentum, other.SpringOrMomentum,
                       relativeTolerance) &&
                   PhysBoneResponseMath.NearlyEqual(Stiffness, other.Stiffness, relativeTolerance) &&
                   PhysBoneResponseMath.NearlyEqual(Gravity, other.Gravity, relativeTolerance) &&
                   PhysBoneResponseMath.NearlyEqual(GravityFalloff, other.GravityFalloff,
                       relativeTolerance) &&
                   PhysBoneResponseMath.NearlyEqual(Immobile, other.Immobile, relativeTolerance);
        }

        internal double GetNumericSetting(int dimension)
        {
            switch (dimension)
            {
                case 0: return Pull;
                case 1: return SpringOrMomentum;
                case 2: return Stiffness;
                case 3: return Gravity;
                case 4: return GravityFalloff;
                case 5: return Immobile;
                default:
                    throw new ArgumentOutOfRangeException(nameof(dimension));
            }
        }

        public bool Equals(PhysBoneSettingsKey other)
        {
            return string.Equals(SdkVersion, other.SdkVersion, StringComparison.Ordinal) &&
                   Version == other.Version &&
                   Integration == other.Integration &&
                   TimeStepSeconds.Equals(other.TimeStepSeconds) &&
                   Pull.Equals(other.Pull) &&
                   SpringOrMomentum.Equals(other.SpringOrMomentum) &&
                   Stiffness.Equals(other.Stiffness) &&
                   Gravity.Equals(other.Gravity) &&
                   GravityFalloff.Equals(other.GravityFalloff) &&
                   Immobile.Equals(other.Immobile) &&
                   ImmobileType == other.ImmobileType;
        }

        public override bool Equals(object obj)
        {
            return obj is PhysBoneSettingsKey other && Equals(other);
        }

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = StringComparer.Ordinal.GetHashCode(SdkVersion ?? string.Empty);
                hash = (hash * 397) ^ (int)Version;
                hash = (hash * 397) ^ (int)Integration;
                hash = (hash * 397) ^ TimeStepSeconds.GetHashCode();
                hash = (hash * 397) ^ Pull.GetHashCode();
                hash = (hash * 397) ^ SpringOrMomentum.GetHashCode();
                hash = (hash * 397) ^ Stiffness.GetHashCode();
                hash = (hash * 397) ^ Gravity.GetHashCode();
                hash = (hash * 397) ^ GravityFalloff.GetHashCode();
                hash = (hash * 397) ^ Immobile.GetHashCode();
                hash = (hash * 397) ^ (int)ImmobileType;
                return hash;
            }
        }

        public int CompareTo(PhysBoneSettingsKey other)
        {
            int comparison = string.CompareOrdinal(SdkVersion, other.SdkVersion);
            if (comparison != 0) return comparison;
            comparison = Version.CompareTo(other.Version);
            if (comparison != 0) return comparison;
            comparison = Integration.CompareTo(other.Integration);
            if (comparison != 0) return comparison;
            comparison = ImmobileType.CompareTo(other.ImmobileType);
            if (comparison != 0) return comparison;
            comparison = TimeStepSeconds.CompareTo(other.TimeStepSeconds);
            if (comparison != 0) return comparison;
            comparison = Pull.CompareTo(other.Pull);
            if (comparison != 0) return comparison;
            comparison = SpringOrMomentum.CompareTo(other.SpringOrMomentum);
            if (comparison != 0) return comparison;
            comparison = Stiffness.CompareTo(other.Stiffness);
            if (comparison != 0) return comparison;
            comparison = Gravity.CompareTo(other.Gravity);
            if (comparison != 0) return comparison;
            comparison = GravityFalloff.CompareTo(other.GravityFalloff);
            if (comparison != 0) return comparison;
            return Immobile.CompareTo(other.Immobile);
        }

        public override string ToString()
        {
            return string.Format(
                CultureInfo.InvariantCulture,
                "sdk={0};version={1};integration={2};immobileType={3};h={4:R};pull={5:R};spring={6:R};stiffness={7:R};gravity={8:R};falloff={9:R};immobile={10:R}",
                SdkVersion,
                PhysBoneResponseModel.VersionToken(Version),
                Integration,
                ImmobileType,
                TimeStepSeconds,
                Pull,
                SpringOrMomentum,
                Stiffness,
                Gravity,
                GravityFalloff,
                Immobile);
        }
    }

    internal sealed class PhysBoneCalibrationSample
    {
        internal PhysBoneSettingsKey Key { get; }
        internal PhysBoneResponseIdentification.FitResult Fit { get; }
        internal IReadOnlyList<PhysBoneRepeatErrorRecord> RepeatErrors { get; }

        internal PhysBoneCalibrationSample(PhysBoneSettingsKey key,
            PhysBoneResponseIdentification.FitResult fit)
            : this(key, fit, null)
        {
        }

        internal PhysBoneCalibrationSample(PhysBoneSettingsKey key,
            PhysBoneResponseIdentification.FitResult fit,
            IReadOnlyList<PhysBoneRepeatErrorRecord> repeatErrors)
        {
            if (!key.IsValid)
            {
                throw new PhysBoneResponseModelException(PhysBoneResponseFailure.InvalidCalibrationSample,
                    "The calibration key is invalid: " + key);
            }
            if (fit == null)
            {
                throw new PhysBoneResponseModelException(PhysBoneResponseFailure.InvalidCalibrationSample,
                    "The calibration sample has no identification result.");
            }

            Key = key;
            Fit = fit;
            RepeatErrors = repeatErrors ?? Array.Empty<PhysBoneRepeatErrorRecord>();
        }

        internal bool TryValidateTimeStep(out string reason)
        {
            reason = string.Empty;
            double? fitTimeStep = Fit?.TimeStepSeconds;
            if (!fitTimeStep.HasValue || !PhysBoneResponseMath.IsFinite(fitTimeStep.Value) ||
                fitTimeStep.Value <= 0d)
            {
                reason = "The identification result has no finite positive time step.";
                return false;
            }
            if (!PhysBoneResponseMath.NearlyEqual(Key.TimeStepSeconds, fitTimeStep.Value,
                    PhysBoneSettingsKey.TimeStepRelativeTolerance))
            {
                reason = "The identification time step " +
                         fitTimeStep.Value.ToString("R", CultureInfo.InvariantCulture) +
                         " s does not match the settings key time step " +
                         Key.TimeStepSeconds.ToString("R", CultureInfo.InvariantCulture) + " s.";
                return false;
            }
            return true;
        }
    }

    internal sealed class PhysBoneRepeatErrorRecord
    {
        internal const string MeasuredStatus = "measured";
        internal const string ExceedsCapStatus = "exceeds-cap";
        internal const string UnmeasuredStatus = "unmeasured";

        internal string ConditionId { get; }
        internal int SegmentIndex { get; }
        internal int RepeatCount { get; }
        internal double? Difference95Percent { get; }
        internal string Status { get; }
        internal bool IsInterpolated { get; }
        internal IReadOnlyList<string> SourceCaseIds { get; }
        internal IReadOnlyList<PhysBoneSettingsKey> SourceKeys { get; }

        internal bool HasMeasuredBound
        {
            get
            {
                return Difference95Percent.HasValue &&
                       PhysBoneResponseMath.IsFinite(Difference95Percent.Value) &&
                       Difference95Percent.Value >= 0d &&
                       !string.Equals(Status, UnmeasuredStatus, StringComparison.Ordinal);
            }
        }

        internal PhysBoneRepeatErrorRecord(
            string conditionId,
            int segmentIndex,
            int repeatCount,
            double? difference95Percent,
            string status,
            bool isInterpolated,
            IReadOnlyList<string> sourceCaseIds,
            IReadOnlyList<PhysBoneSettingsKey> sourceKeys)
        {
            ConditionId = conditionId ?? string.Empty;
            SegmentIndex = segmentIndex;
            RepeatCount = repeatCount;
            Difference95Percent = difference95Percent.HasValue &&
                                  PhysBoneResponseMath.IsFinite(difference95Percent.Value)
                ? difference95Percent
                : null;
            Status = string.IsNullOrWhiteSpace(status) ? UnmeasuredStatus : status;
            IsInterpolated = isInterpolated;
            SourceCaseIds = (sourceCaseIds ?? Array.Empty<string>())
                .Where(item => !string.IsNullOrWhiteSpace(item))
                .Distinct(StringComparer.Ordinal)
                .OrderBy(item => item, StringComparer.Ordinal)
                .ToArray();
            SourceKeys = (sourceKeys ?? Array.Empty<PhysBoneSettingsKey>())
                .Distinct()
                .OrderBy(item => item)
                .ToArray();
        }
    }

    internal sealed class PhysBoneResponseEntry
    {
        internal PhysBoneSettingsKey Key { get; }
        internal bool IsIdentified { get; }
        internal bool IsAdopted { get; }
        internal double? A { get; }
        internal double? B { get; }
        internal PhysBoneResponseIdentification.PolePair? Poles { get; }
        internal PhysBoneResponseConfidence Confidence { get; }
        internal double? ResidualRms { get; }
        internal double? ResidualToPeakRatio { get; }
        internal double? ConditionNumber { get; }
        internal double? PeakMagnitude { get; }
        internal double? SettlingTimeSeconds { get; }
        internal bool SettledWithinWindow { get; }
        internal bool AnisotropyDetected { get; }
        internal string FailureReason { get; }
        internal IReadOnlyList<PhysBoneRepeatErrorRecord> RepeatErrors { get; }

        internal bool IsUsable
        {
            get
            {
                return IsIdentified &&
                       IsAdopted &&
                       A.HasValue &&
                       B.HasValue &&
                       Poles.HasValue &&
                       Poles.Value.IsStable &&
                       !AnisotropyDetected;
            }
        }

        internal PhysBoneResponseEntry(
            PhysBoneSettingsKey key,
            bool isIdentified,
            bool isAdopted,
            double? a,
            double? b,
            PhysBoneResponseIdentification.PolePair? poles,
            PhysBoneResponseConfidence confidence,
            double? residualRms,
            double? residualToPeakRatio,
            double? conditionNumber,
            double? peakMagnitude,
            double? settlingTimeSeconds,
            bool settledWithinWindow,
            bool anisotropyDetected,
            string failureReason)
            : this(key, isIdentified, isAdopted, a, b, poles, confidence, residualRms,
                residualToPeakRatio, conditionNumber, peakMagnitude, settlingTimeSeconds,
                settledWithinWindow, anisotropyDetected, failureReason, null)
        {
        }

        internal PhysBoneResponseEntry(
            PhysBoneSettingsKey key,
            bool isIdentified,
            bool isAdopted,
            double? a,
            double? b,
            PhysBoneResponseIdentification.PolePair? poles,
            PhysBoneResponseConfidence confidence,
            double? residualRms,
            double? residualToPeakRatio,
            double? conditionNumber,
            double? peakMagnitude,
            double? settlingTimeSeconds,
            bool settledWithinWindow,
            bool anisotropyDetected,
            string failureReason,
            IReadOnlyList<PhysBoneRepeatErrorRecord> repeatErrors)
        {
            Key = key;
            IsIdentified = isIdentified;
            IsAdopted = isAdopted;
            A = a;
            B = b;
            Poles = poles;
            Confidence = confidence;
            ResidualRms = residualRms;
            ResidualToPeakRatio = residualToPeakRatio;
            ConditionNumber = conditionNumber;
            PeakMagnitude = peakMagnitude;
            SettlingTimeSeconds = settlingTimeSeconds;
            SettledWithinWindow = settledWithinWindow;
            AnisotropyDetected = anisotropyDetected;
            FailureReason = failureReason ?? string.Empty;
            RepeatErrors = repeatErrors ?? Array.Empty<PhysBoneRepeatErrorRecord>();
        }

        internal PhysBoneResponseEntry WithRepeatErrors(
            IReadOnlyList<PhysBoneRepeatErrorRecord> repeatErrors)
        {
            return new PhysBoneResponseEntry(Key, IsIdentified, IsAdopted, A, B, Poles, Confidence,
                ResidualRms, ResidualToPeakRatio, ConditionNumber, PeakMagnitude,
                SettlingTimeSeconds, SettledWithinWindow, AnisotropyDetected, FailureReason,
                repeatErrors);
        }

        internal static PhysBoneResponseEntry FromFit(PhysBoneSettingsKey key,
            PhysBoneResponseIdentification.FitResult fit)
        {
            return FromFit(key, fit, null);
        }

        internal static PhysBoneResponseEntry FromFit(PhysBoneSettingsKey key,
            PhysBoneResponseIdentification.FitResult fit,
            IReadOnlyList<PhysBoneRepeatErrorRecord> repeatErrors)
        {
            if (!key.IsValid)
            {
                throw new PhysBoneResponseModelException(PhysBoneResponseFailure.InvalidMeasurement,
                    "The measurement key is invalid: " + key);
            }
            if (fit == null)
            {
                throw new PhysBoneResponseModelException(PhysBoneResponseFailure.InvalidMeasurement,
                    "The measurement has no identification result.");
            }

            double? a = FiniteOrNull(fit.A);
            double? b = FiniteOrNull(fit.B);
            PhysBoneResponseIdentification.PolePair? poles = fit.Poles;
            if (!poles.HasValue && a.HasValue && b.HasValue)
                poles = PhysBoneResponseIdentification.FindPoles(a.Value, b.Value);

            bool usable = fit.IsIdentified &&
                          fit.Adopted &&
                          a.HasValue &&
                          b.HasValue &&
                          poles.HasValue &&
                          poles.Value.IsStable &&
                          !fit.AnisotropyDetected;
            PhysBoneResponseConfidence confidence = usable
                ? ConfidenceFor(fit.ResidualToPeakRatio, fit.ConditionNumber)
                : PhysBoneResponseConfidence.Rejected;

            return new PhysBoneResponseEntry(
                key,
                fit.IsIdentified,
                fit.Adopted,
                a,
                b,
                poles,
                confidence,
                FiniteOrNull(fit.ResidualRms),
                FiniteOrNull(fit.ResidualToPeakRatio),
                FiniteOrNull(fit.ConditionNumber),
                FiniteOrNull(fit.PeakMagnitude),
                FiniteOrNull(fit.SettlingTimeSeconds),
                fit.SettledWithinWindow,
                fit.AnisotropyDetected,
                fit.FailureReason,
                repeatErrors);
        }

        private static PhysBoneResponseConfidence ConfidenceFor(double? residualToPeakRatio,
            double? conditionNumber)
        {
            if (!residualToPeakRatio.HasValue || !conditionNumber.HasValue)
                return PhysBoneResponseConfidence.Low;
            if (residualToPeakRatio.Value <= PhysBoneResponseModel.HighConfidenceResidualToPeak &&
                conditionNumber.Value <= PhysBoneResponseModel.HighConfidenceConditionNumber)
                return PhysBoneResponseConfidence.High;
            if (residualToPeakRatio.Value <= PhysBoneResponseModel.MediumConfidenceResidualToPeak &&
                conditionNumber.Value <= PhysBoneResponseModel.MediumConfidenceConditionNumber)
                return PhysBoneResponseConfidence.Medium;
            return PhysBoneResponseConfidence.Low;
        }

        private static double? FiniteOrNull(double? value)
        {
            if (!value.HasValue || !PhysBoneResponseMath.IsFinite(value.Value)) return null;
            return value;
        }
    }

    internal readonly struct PhysBoneSettingRange
    {
        internal readonly double Minimum;
        internal readonly double Maximum;

        internal PhysBoneSettingRange(double minimum, double maximum)
        {
            Minimum = minimum;
            Maximum = maximum;
        }

        internal static PhysBoneSettingRange Empty
        {
            get { return new PhysBoneSettingRange(double.NaN, double.NaN); }
        }

        internal bool IsEmpty
        {
            get
            {
                return !PhysBoneResponseMath.IsFinite(Minimum) ||
                       !PhysBoneResponseMath.IsFinite(Maximum);
            }
        }

        internal bool Contains(double value, double relativeTolerance)
        {
            if (IsEmpty) return false;
            double tolerance = Math.Max(0d, relativeTolerance) *
                               Math.Max(1d, Math.Max(Math.Abs(Minimum), Math.Abs(Maximum)));
            return value >= Minimum - tolerance && value <= Maximum + tolerance;
        }

        internal static PhysBoneSettingRange FromValues(IEnumerable<double> values)
        {
            bool hasValue = false;
            double minimum = 0d;
            double maximum = 0d;
            foreach (double value in values)
            {
                if (!PhysBoneResponseMath.IsFinite(value)) continue;
                if (!hasValue)
                {
                    minimum = value;
                    maximum = value;
                    hasValue = true;
                }
                else
                {
                    minimum = Math.Min(minimum, value);
                    maximum = Math.Max(maximum, value);
                }
            }
            return hasValue ? new PhysBoneSettingRange(minimum, maximum) : Empty;
        }
    }

    internal sealed class PhysBoneApplicability
    {
        internal string SdkVersion { get; }
        internal PhysBoneVersion Version { get; }
        internal PhysBoneIntegration Integration { get; }
        internal double TimeStepSeconds { get; }
        internal PhysBoneResponseImmobileType ImmobileType { get; }
        internal int UsableEntryCount { get; }
        internal int RejectedEntryCount { get; }
        internal PhysBoneSettingRange Pull { get; }
        internal PhysBoneSettingRange SpringOrMomentum { get; }
        internal PhysBoneSettingRange Stiffness { get; }
        internal PhysBoneSettingRange Gravity { get; }
        internal PhysBoneSettingRange GravityFalloff { get; }
        internal PhysBoneSettingRange Immobile { get; }

        internal bool IsEmpty
        {
            get { return UsableEntryCount == 0; }
        }

        internal PhysBoneApplicability(
            string sdkVersion,
            PhysBoneVersion version,
            PhysBoneIntegration integration,
            double timeStepSeconds,
            PhysBoneResponseImmobileType immobileType,
            IEnumerable<PhysBoneResponseEntry> entries)
        {
            var all = new List<PhysBoneResponseEntry>(entries ?? Array.Empty<PhysBoneResponseEntry>());
            var usable = all.Where(entry => entry.IsUsable).ToList();
            SdkVersion = sdkVersion ?? string.Empty;
            Version = version;
            Integration = integration;
            TimeStepSeconds = timeStepSeconds;
            ImmobileType = immobileType;
            UsableEntryCount = usable.Count;
            RejectedEntryCount = all.Count - usable.Count;
            Pull = PhysBoneSettingRange.FromValues(usable.Select(entry => entry.Key.Pull));
            SpringOrMomentum = PhysBoneSettingRange.FromValues(
                usable.Select(entry => entry.Key.SpringOrMomentum));
            Stiffness = PhysBoneSettingRange.FromValues(usable.Select(entry => entry.Key.Stiffness));
            Gravity = PhysBoneSettingRange.FromValues(usable.Select(entry => entry.Key.Gravity));
            GravityFalloff = PhysBoneSettingRange.FromValues(
                usable.Select(entry => entry.Key.GravityFalloff));
            Immobile = PhysBoneSettingRange.FromValues(usable.Select(entry => entry.Key.Immobile));
        }

        internal int CompareTo(PhysBoneApplicability other)
        {
            int comparison = string.CompareOrdinal(SdkVersion, other.SdkVersion);
            if (comparison != 0) return comparison;
            comparison = Version.CompareTo(other.Version);
            if (comparison != 0) return comparison;
            comparison = Integration.CompareTo(other.Integration);
            if (comparison != 0) return comparison;
            comparison = ImmobileType.CompareTo(other.ImmobileType);
            if (comparison != 0) return comparison;
            return TimeStepSeconds.CompareTo(other.TimeStepSeconds);
        }
    }

    internal sealed class PhysBoneResponseQuery
    {
        internal PhysBoneSettingsKey Key { get; }
        internal PhysBoneResponseSource Source { get; }
        internal PhysBoneResponseFailure Failure { get; }
        internal string FailureReason { get; }

        internal bool IsCalibrated
        {
            get { return Source != PhysBoneResponseSource.Uncalibrated; }
        }

        internal bool IsDirectMeasurement
        {
            get { return Source == PhysBoneResponseSource.DirectMeasurement; }
        }

        internal bool IsInRangeInterpolation
        {
            get { return Source == PhysBoneResponseSource.InRangeInterpolation; }
        }

        internal bool IsAdoptableByDefault
        {
            get { return IsCalibrated; }
        }

        internal double? A { get; }
        internal double? B { get; }
        internal PhysBoneResponseIdentification.PolePair? Poles { get; }
        internal PhysBoneResponseConfidence Confidence { get; }
        internal double? ResidualRms { get; }
        internal double? ResidualToPeakRatio { get; }
        internal double? ConditionNumber { get; }
        internal double? PeakMagnitude { get; }
        internal double? SettlingTimeSeconds { get; }
        internal bool SettledWithinWindow { get; }
        internal bool AnisotropyDetected { get; }
        internal IReadOnlyList<PhysBoneSettingsKey> Sources { get; }
        internal int InterpolatedDimensionCount { get; }
        internal IReadOnlyList<PhysBoneRepeatErrorRecord> RepeatErrors { get; }

        private PhysBoneResponseQuery(
            PhysBoneSettingsKey key,
            PhysBoneResponseSource source,
            PhysBoneResponseFailure failure,
            string failureReason,
            double? a,
            double? b,
            PhysBoneResponseIdentification.PolePair? poles,
            PhysBoneResponseConfidence confidence,
            double? residualRms,
            double? residualToPeakRatio,
            double? conditionNumber,
            double? peakMagnitude,
            double? settlingTimeSeconds,
            bool settledWithinWindow,
            bool anisotropyDetected,
            IReadOnlyList<PhysBoneSettingsKey> sources,
            int interpolatedDimensionCount,
            IReadOnlyList<PhysBoneRepeatErrorRecord> repeatErrors)
        {
            Key = key;
            Source = source;
            Failure = failure;
            FailureReason = failureReason ?? string.Empty;
            A = a;
            B = b;
            Poles = poles;
            Confidence = confidence;
            ResidualRms = residualRms;
            ResidualToPeakRatio = residualToPeakRatio;
            ConditionNumber = conditionNumber;
            PeakMagnitude = peakMagnitude;
            SettlingTimeSeconds = settlingTimeSeconds;
            SettledWithinWindow = settledWithinWindow;
            AnisotropyDetected = anisotropyDetected;
            Sources = sources ?? Array.Empty<PhysBoneSettingsKey>();
            InterpolatedDimensionCount = interpolatedDimensionCount;
            RepeatErrors = repeatErrors ?? Array.Empty<PhysBoneRepeatErrorRecord>();
        }

        internal static PhysBoneResponseQuery Uncalibrated(PhysBoneSettingsKey key,
            PhysBoneResponseFailure failure, string reason)
        {
            return new PhysBoneResponseQuery(key, PhysBoneResponseSource.Uncalibrated, failure, reason,
                null, null, null, PhysBoneResponseConfidence.Rejected, null, null, null, null, null,
                false, false, Array.Empty<PhysBoneSettingsKey>(), 0,
                Array.Empty<PhysBoneRepeatErrorRecord>());
        }

        internal static PhysBoneResponseQuery FromEntry(PhysBoneSettingsKey key,
            PhysBoneResponseEntry entry)
        {
            return new PhysBoneResponseQuery(key, PhysBoneResponseSource.DirectMeasurement,
                PhysBoneResponseFailure.None, string.Empty, entry.A, entry.B, entry.Poles,
                entry.Confidence, entry.ResidualRms, entry.ResidualToPeakRatio,
                entry.ConditionNumber, entry.PeakMagnitude, entry.SettlingTimeSeconds,
                entry.SettledWithinWindow, entry.AnisotropyDetected, new[] { entry.Key }, 0,
                entry.RepeatErrors);
        }

        internal static PhysBoneResponseQuery Interpolated(
            PhysBoneSettingsKey key,
            double a,
            double b,
            PhysBoneResponseIdentification.PolePair poles,
            PhysBoneResponseConfidence confidence,
            double? residualRms,
            double? residualToPeakRatio,
            double? conditionNumber,
            double? peakMagnitude,
            double? settlingTimeSeconds,
            bool settledWithinWindow,
            bool anisotropyDetected,
            IReadOnlyList<PhysBoneSettingsKey> sources,
            int interpolatedDimensionCount)
        {
            return Interpolated(key, a, b, poles, confidence, residualRms, residualToPeakRatio,
                conditionNumber, peakMagnitude, settlingTimeSeconds, settledWithinWindow,
                anisotropyDetected, sources, interpolatedDimensionCount, null);
        }

        internal static PhysBoneResponseQuery Interpolated(
            PhysBoneSettingsKey key,
            double a,
            double b,
            PhysBoneResponseIdentification.PolePair poles,
            PhysBoneResponseConfidence confidence,
            double? residualRms,
            double? residualToPeakRatio,
            double? conditionNumber,
            double? peakMagnitude,
            double? settlingTimeSeconds,
            bool settledWithinWindow,
            bool anisotropyDetected,
            IReadOnlyList<PhysBoneSettingsKey> sources,
            int interpolatedDimensionCount,
            IReadOnlyList<PhysBoneRepeatErrorRecord> repeatErrors)
        {
            return new PhysBoneResponseQuery(key, PhysBoneResponseSource.InRangeInterpolation,
                PhysBoneResponseFailure.None, string.Empty, a, b, poles, confidence, residualRms,
                residualToPeakRatio, conditionNumber, peakMagnitude, settlingTimeSeconds,
                settledWithinWindow, anisotropyDetected, sources, interpolatedDimensionCount,
                repeatErrors);
        }
    }

    internal sealed class PhysBoneResponseTable
    {
        private const int NumericDimensionCount = 6;
        private readonly List<PhysBoneResponseEntry> entries;

        internal IReadOnlyList<PhysBoneResponseEntry> Entries
        {
            get { return entries; }
        }

        private PhysBoneResponseTable(List<PhysBoneResponseEntry> values)
        {
            entries = values;
        }

        internal static PhysBoneResponseTable Create(IEnumerable<PhysBoneCalibrationSample> samples)
        {
            if (samples == null)
            {
                throw new PhysBoneResponseModelException(
                    PhysBoneResponseFailure.InvalidCalibrationSample,
                    "A calibration sample sequence is required.");
            }

            var values = new List<PhysBoneResponseEntry>();
            foreach (PhysBoneCalibrationSample sample in samples)
            {
                if (sample == null)
                {
                    throw new PhysBoneResponseModelException(
                        PhysBoneResponseFailure.InvalidCalibrationSample,
                        "A calibration sample is null.");
                }
                if (!sample.TryValidateTimeStep(out string timeStepReason))
                {
                    throw new PhysBoneResponseModelException(
                        PhysBoneResponseFailure.InvalidCalibrationSample,
                        "A calibration sample has an invalid time step: " + timeStepReason +
                        " Key: " + sample.Key);
                }

                PhysBoneResponseEntry entry = PhysBoneResponseEntry.FromFit(sample.Key, sample.Fit,
                    sample.RepeatErrors);
                foreach (PhysBoneResponseEntry existing in values)
                {
                    if (existing.Key.NearlyEquals(entry.Key,
                            PhysBoneSettingsKey.SettingRelativeTolerance))
                    {
                        throw new PhysBoneResponseModelException(
                            PhysBoneResponseFailure.DuplicateMeasurement,
                            "Two measurements share the same key: " + entry.Key);
                    }
                }
                values.Add(entry);
            }

            if (values.Count == 0)
            {
                throw new PhysBoneResponseModelException(PhysBoneResponseFailure.NoCalibrationData,
                    "The calibration table contains no measurements.");
            }

            values.Sort((left, right) => left.Key.CompareTo(right.Key));
            return new PhysBoneResponseTable(values);
        }

        internal static bool TryCreate(IEnumerable<PhysBoneCalibrationSample> samples,
            out PhysBoneResponseTable table,
            out PhysBoneResponseFailure failure,
            out string reason)
        {
            table = null;
            try
            {
                table = Create(samples);
                failure = PhysBoneResponseFailure.None;
                reason = string.Empty;
                return true;
            }
            catch (PhysBoneResponseModelException exception)
            {
                failure = exception.Failure;
                reason = exception.Message;
                return false;
            }
        }

        internal PhysBoneApplicability GetApplicability(PhysBoneSettingsKey key)
        {
            var matching = entries.Where(entry => entry.Key.MatchesScope(key)).ToList();
            return new PhysBoneApplicability(key.SdkVersion, key.Version, key.Integration,
                key.TimeStepSeconds, key.ImmobileType, matching);
        }

        internal IReadOnlyList<PhysBoneApplicability> GetApplicabilityGroups()
        {
            var groups = new List<PhysBoneApplicability>();
            foreach (var group in entries.GroupBy(entry => new
                     {
                         entry.Key.SdkVersion,
                         entry.Key.Version,
                         entry.Key.Integration,
                         entry.Key.TimeStepSeconds,
                         entry.Key.ImmobileType
                     }))
            {
                groups.Add(new PhysBoneApplicability(group.Key.SdkVersion, group.Key.Version,
                    group.Key.Integration, group.Key.TimeStepSeconds, group.Key.ImmobileType,
                    group));
            }
            groups.Sort((left, right) => left.CompareTo(right));
            return groups;
        }

        internal PhysBoneResponseQuery Query(PhysBoneSettingsKey key)
        {
            if (!key.IsValid)
            {
                return PhysBoneResponseQuery.Uncalibrated(key,
                    PhysBoneResponseFailure.InvalidSettings,
                    "The query key is invalid: " + key);
            }

            PhysBoneResponseFailure scopeFailure = FindScopeFailure(key);
            if (scopeFailure != PhysBoneResponseFailure.None)
            {
                return PhysBoneResponseQuery.Uncalibrated(key, scopeFailure,
                    "The table has no measurements for the query scope: " + key);
            }

            var matching = entries.Where(entry => entry.Key.MatchesScope(key)).ToList();
            if (matching.Count == 0)
            {
                return PhysBoneResponseQuery.Uncalibrated(key,
                    PhysBoneResponseFailure.NoCalibrationData,
                    "The table has no measurements for the query scope: " + key);
            }

            PhysBoneResponseEntry exact = matching.FirstOrDefault(entry =>
                entry.Key.NearlyEquals(key, PhysBoneSettingsKey.SettingRelativeTolerance));
            if (exact != null)
            {
                if (!exact.IsUsable)
                {
                    return PhysBoneResponseQuery.Uncalibrated(key,
                        PhysBoneResponseFailure.MeasurementRejected,
                        "The exact measurement was not adopted: " + exact.FailureReason);
                }
                return PhysBoneResponseQuery.FromEntry(key, exact);
            }

            var usable = matching.Where(entry => entry.IsUsable).ToList();
            if (usable.Count == 0)
            {
                return PhysBoneResponseQuery.Uncalibrated(key,
                    PhysBoneResponseFailure.MeasurementRejected,
                    "Every measurement for the query scope was rejected.");
            }

            var axes = new List<GridAxis>(NumericDimensionCount);
            for (int dimension = 0; dimension < NumericDimensionCount; dimension++)
            {
                double query = key.GetNumericSetting(dimension);
                var distinct = new List<double>();
                foreach (PhysBoneResponseEntry entry in matching)
                {
                    double value = entry.Key.GetNumericSetting(dimension);
                    if (distinct.Any(existing => PhysBoneResponseMath.NearlyEqual(existing, value,
                            PhysBoneSettingsKey.SettingRelativeTolerance))) continue;
                    distinct.Add(value);
                }
                distinct.Sort();
                GridAxis axis;
                if (!TryCreateAxis(dimension, distinct, query, out axis))
                {
                    return PhysBoneResponseQuery.Uncalibrated(key,
                        PhysBoneResponseFailure.OutsideCalibratedRange,
                        "The query value is outside the calibrated range for setting dimension " +
                        dimension + ": " + query.ToString("R", CultureInfo.InvariantCulture));
                }
                axes.Add(axis);
            }

            var corners = new List<InterpolationCorner>();
            PhysBoneResponseFailure cornerFailure;
            string cornerReason;
            if (!CollectCorners(key, matching, usable, axes, 0, new double[axes.Count], corners,
                    out cornerFailure, out cornerReason))
            {
                return PhysBoneResponseQuery.Uncalibrated(key, cornerFailure, cornerReason);
            }

            double a = 0d;
            double b = 0d;
            double weightSum = 0d;
            var sources = new List<PhysBoneSettingsKey>(corners.Count);
            var confidence = PhysBoneResponseConfidence.High;
            double? residualRms = null;
            double? residualToPeakRatio = null;
            double? conditionNumber = null;
            double? peakMagnitude = null;
            double? settlingTimeSeconds = null;
            bool settledWithinWindow = true;
            bool anisotropyDetected = false;

            foreach (InterpolationCorner corner in corners)
            {
                PhysBoneResponseEntry entry = corner.Entry;
                a += entry.A.Value * corner.Weight;
                b += entry.B.Value * corner.Weight;
                weightSum += corner.Weight;
                sources.Add(entry.Key);
                if ((int)entry.Confidence < (int)confidence) confidence = entry.Confidence;
                residualRms = MaxNullable(residualRms, entry.ResidualRms);
                residualToPeakRatio = MaxNullable(residualToPeakRatio, entry.ResidualToPeakRatio);
                conditionNumber = MaxNullable(conditionNumber, entry.ConditionNumber);
                peakMagnitude = MaxNullable(peakMagnitude, entry.PeakMagnitude);
                settlingTimeSeconds = MaxNullable(settlingTimeSeconds, entry.SettlingTimeSeconds);
                settledWithinWindow &= entry.SettledWithinWindow;
                anisotropyDetected |= entry.AnisotropyDetected;
            }

            if (!PhysBoneResponseMath.NearlyEqual(weightSum, 1d, 1e-9d))
            {
                return PhysBoneResponseQuery.Uncalibrated(key,
                    PhysBoneResponseFailure.MissingCalibrationPoint,
                    "The interpolation weights do not sum to one.");
            }

            PhysBoneResponseIdentification.PolePair poles =
                PhysBoneResponseIdentification.FindPoles(a, b);
            if (!poles.IsStable)
            {
                return PhysBoneResponseQuery.Uncalibrated(key,
                    PhysBoneResponseFailure.UnstableCalibration,
                    "The interpolated response is not inside the unit circle.");
            }

            sources.Sort((left, right) => left.CompareTo(right));
            int interpolatedDimensionCount = axes.Count(axis => axis.Interpolated);
            IReadOnlyList<PhysBoneRepeatErrorRecord> repeatErrors = InterpolateRepeatErrors(corners);
            return PhysBoneResponseQuery.Interpolated(key, a, b, poles, confidence, residualRms,
                residualToPeakRatio, conditionNumber, peakMagnitude, settlingTimeSeconds,
                settledWithinWindow, anisotropyDetected, sources, interpolatedDimensionCount,
                repeatErrors);
        }

        private PhysBoneResponseFailure FindScopeFailure(PhysBoneSettingsKey key)
        {
            if (!entries.Any(entry => string.Equals(entry.Key.SdkVersion, key.SdkVersion,
                    StringComparison.Ordinal)))
                return PhysBoneResponseFailure.SdkVersionMismatch;
            if (!entries.Any(entry =>
                    string.Equals(entry.Key.SdkVersion, key.SdkVersion, StringComparison.Ordinal) &&
                    entry.Key.Version == key.Version))
                return PhysBoneResponseFailure.PhysBoneVersionMismatch;
            if (!entries.Any(entry =>
                    string.Equals(entry.Key.SdkVersion, key.SdkVersion, StringComparison.Ordinal) &&
                    entry.Key.Version == key.Version &&
                    entry.Key.Integration == key.Integration))
                return PhysBoneResponseFailure.IntegrationMismatch;
            if (!entries.Any(entry =>
                    string.Equals(entry.Key.SdkVersion, key.SdkVersion, StringComparison.Ordinal) &&
                    entry.Key.Version == key.Version &&
                    entry.Key.Integration == key.Integration &&
                    entry.Key.ImmobileType == key.ImmobileType))
                return PhysBoneResponseFailure.ImmobileTypeMismatch;
            if (!entries.Any(entry =>
                    string.Equals(entry.Key.SdkVersion, key.SdkVersion, StringComparison.Ordinal) &&
                    entry.Key.Version == key.Version &&
                    entry.Key.Integration == key.Integration &&
                    entry.Key.ImmobileType == key.ImmobileType &&
                    PhysBoneResponseMath.NearlyEqual(entry.Key.TimeStepSeconds,
                        key.TimeStepSeconds, PhysBoneSettingsKey.TimeStepRelativeTolerance)))
                return PhysBoneResponseFailure.TimeStepMismatch;
            return PhysBoneResponseFailure.None;
        }

        private static bool TryCreateAxis(int dimension, List<double> distinct, double query,
            out GridAxis axis)
        {
            foreach (double value in distinct)
            {
                if (PhysBoneResponseMath.NearlyEqual(value, query,
                        PhysBoneSettingsKey.SettingRelativeTolerance))
                {
                    axis = new GridAxis(dimension, value, value, query, false);
                    return true;
                }
            }

            double lower = double.NaN;
            double upper = double.NaN;
            foreach (double value in distinct)
            {
                if (value < query) lower = value;
                else
                {
                    upper = value;
                    break;
                }
            }

            if (!PhysBoneResponseMath.IsFinite(lower) || !PhysBoneResponseMath.IsFinite(upper))
            {
                axis = default;
                return false;
            }

            axis = new GridAxis(dimension, lower, upper, query, true);
            return true;
        }

        private static bool CollectCorners(
            PhysBoneSettingsKey queryKey,
            List<PhysBoneResponseEntry> matching,
            List<PhysBoneResponseEntry> usable,
            List<GridAxis> axes,
            int index,
            double[] values,
            List<InterpolationCorner> corners,
            out PhysBoneResponseFailure failure,
            out string reason)
        {
            failure = PhysBoneResponseFailure.None;
            reason = string.Empty;
            if (index == axes.Count)
            {
                PhysBoneResponseEntry match = usable.FirstOrDefault(entry =>
                    entry.Key.MatchesScope(queryKey) && EntryMatchesValues(entry.Key, values));
                if (match == null)
                {
                    PhysBoneResponseEntry rejected = matching.FirstOrDefault(entry =>
                        !entry.IsUsable && entry.Key.MatchesScope(queryKey) &&
                        EntryMatchesValues(entry.Key, values));
                    if (rejected != null)
                    {
                        failure = PhysBoneResponseFailure.MeasurementRejected;
                        reason = "A required calibration corner was measured but rejected: " +
                                 rejected.FailureReason;
                    }
                    else
                    {
                        failure = PhysBoneResponseFailure.MissingCalibrationPoint;
                        reason = "The calibration grid is missing a required corner.";
                    }
                    return false;
                }

                double weight = CornerWeight(axes, values);
                corners.Add(new InterpolationCorner(match, weight));
                return true;
            }

            GridAxis axis = axes[index];
            if (!axis.Interpolated)
            {
                values[index] = axis.Low;
                return CollectCorners(queryKey, matching, usable, axes, index + 1, values,
                    corners, out failure, out reason);
            }

            values[index] = axis.Low;
            if (!CollectCorners(queryKey, matching, usable, axes, index + 1, values, corners,
                    out failure, out reason))
                return false;
            values[index] = axis.High;
            return CollectCorners(queryKey, matching, usable, axes, index + 1, values, corners,
                out failure, out reason);
        }

        private static bool EntryMatchesValues(PhysBoneSettingsKey key, double[] values)
        {
            for (int dimension = 0; dimension < values.Length; dimension++)
            {
                if (!PhysBoneResponseMath.NearlyEqual(key.GetNumericSetting(dimension),
                        values[dimension], PhysBoneSettingsKey.SettingRelativeTolerance))
                    return false;
            }
            return true;
        }

        private static double CornerWeight(List<GridAxis> axes, double[] values)
        {
            double weight = 1d;
            for (int dimension = 0; dimension < axes.Count; dimension++)
            {
                GridAxis axis = axes[dimension];
                if (!axis.Interpolated) continue;
                double span = axis.High - axis.Low;
                if (span <= 0d) continue;
                double fraction = (axis.Query - axis.Low) / span;
                bool atLow = PhysBoneResponseMath.NearlyEqual(values[dimension], axis.Low,
                    PhysBoneSettingsKey.SettingRelativeTolerance);
                weight *= atLow ? 1d - fraction : fraction;
            }
            return weight;
        }

        private static double? MaxNullable(double? current, double? value)
        {
            if (!value.HasValue) return current;
            if (!current.HasValue) return value;
            return Math.Max(current.Value, value.Value);
        }

        internal static IReadOnlyList<PhysBoneRepeatErrorRecord> MergeRepeatErrorRecords(
            IEnumerable<PhysBoneRepeatErrorRecord> records, bool isInterpolated)
        {
            if (records == null) return Array.Empty<PhysBoneRepeatErrorRecord>();
            var grouped = records
                .Where(item => item != null && !string.IsNullOrEmpty(item.ConditionId))
                .GroupBy(item => item.ConditionId + "\u0001" +
                                 item.SegmentIndex.ToString(CultureInfo.InvariantCulture),
                    StringComparer.Ordinal)
                .OrderBy(group => group.Key, StringComparer.Ordinal);

            var merged = new List<PhysBoneRepeatErrorRecord>();
            foreach (IGrouping<string, PhysBoneRepeatErrorRecord> group in grouped)
            {
                PhysBoneRepeatErrorRecord[] items = group.ToArray();
                string conditionId = items[0].ConditionId;
                int segmentIndex = items[0].SegmentIndex;
                int minRepeats = items.Min(item => item.RepeatCount);
                bool anyUnmeasured = items.Any(item => !item.HasMeasuredBound);
                double? conservativeBound = anyUnmeasured
                    ? (double?)null
                    : items.Max(item => item.Difference95Percent.Value);
                string status = anyUnmeasured
                    ? PhysBoneRepeatErrorRecord.UnmeasuredStatus
                    : items.Any(item => string.Equals(item.Status,
                        PhysBoneRepeatErrorRecord.ExceedsCapStatus, StringComparison.Ordinal))
                        ? PhysBoneRepeatErrorRecord.ExceedsCapStatus
                        : PhysBoneRepeatErrorRecord.MeasuredStatus;
                string[] caseIds = items
                    .SelectMany(item => item.SourceCaseIds)
                    .Where(id => !string.IsNullOrEmpty(id))
                    .Distinct(StringComparer.Ordinal)
                    .OrderBy(id => id, StringComparer.Ordinal)
                    .ToArray();
                PhysBoneSettingsKey[] keys = items.SelectMany(item => item.SourceKeys).ToArray();
                merged.Add(new PhysBoneRepeatErrorRecord(conditionId, segmentIndex, minRepeats,
                    conservativeBound, status, isInterpolated || items.Any(item => item.IsInterpolated),
                    caseIds, keys));
            }
            return merged;
        }

        private static IReadOnlyList<PhysBoneRepeatErrorRecord> InterpolateRepeatErrors(
            List<InterpolationCorner> corners)
        {
            if (corners == null || corners.Count == 0)
                return Array.Empty<PhysBoneRepeatErrorRecord>();

            var cornerKeys = corners.Select(corner => corner.Entry.Key).Distinct().ToArray();
            var allConditionSegments = corners
                .SelectMany(corner => corner.Entry.RepeatErrors)
                .Where(item => item != null && !string.IsNullOrEmpty(item.ConditionId))
                .Select(item => new { item.ConditionId, item.SegmentIndex })
                .Distinct()
                .OrderBy(item => item.ConditionId, StringComparer.Ordinal)
                .ThenBy(item => item.SegmentIndex)
                .ToArray();
            if (allConditionSegments.Length == 0)
                return Array.Empty<PhysBoneRepeatErrorRecord>();

            var result = new List<PhysBoneRepeatErrorRecord>(allConditionSegments.Length);
            foreach (var target in allConditionSegments)
            {
                var matched = new List<PhysBoneRepeatErrorRecord>(corners.Count);
                bool missingInAnyCorner = false;
                foreach (InterpolationCorner corner in corners)
                {
                    PhysBoneRepeatErrorRecord record = corner.Entry.RepeatErrors.FirstOrDefault(
                        item => item != null &&
                                string.Equals(item.ConditionId, target.ConditionId, StringComparison.Ordinal) &&
                                item.SegmentIndex == target.SegmentIndex);
                    if (record == null)
                    {
                        missingInAnyCorner = true;
                        continue;
                    }
                    matched.Add(record);
                }

                string[] caseIds = matched
                    .SelectMany(item => item.SourceCaseIds)
                    .Where(id => !string.IsNullOrEmpty(id))
                    .Distinct(StringComparer.Ordinal)
                    .OrderBy(id => id, StringComparer.Ordinal)
                    .ToArray();
                if (missingInAnyCorner || matched.Any(item => !item.HasMeasuredBound))
                {
                    int minRepeats = matched.Count > 0 ? matched.Min(item => item.RepeatCount) : 0;
                    result.Add(new PhysBoneRepeatErrorRecord(target.ConditionId, target.SegmentIndex,
                        minRepeats, null, PhysBoneRepeatErrorRecord.UnmeasuredStatus, true,
                        caseIds, cornerKeys));
                }
                else
                {
                    int minRepeats = matched.Min(item => item.RepeatCount);
                    double conservativeBound = matched.Max(item => item.Difference95Percent.Value);
                    string status = matched.Any(item => string.Equals(item.Status,
                        PhysBoneRepeatErrorRecord.ExceedsCapStatus, StringComparison.Ordinal))
                        ? PhysBoneRepeatErrorRecord.ExceedsCapStatus
                        : PhysBoneRepeatErrorRecord.MeasuredStatus;
                    result.Add(new PhysBoneRepeatErrorRecord(target.ConditionId, target.SegmentIndex,
                        minRepeats, conservativeBound, status, true, caseIds, cornerKeys));
                }
            }
            return result;
        }

        private static void AttachCalibrationRepeatErrors(JObject root, List<PhysBoneResponseEntry> values)
        {
            if (!(root?["calibrationBuild"] is JObject calibrationBuild) ||
                !(calibrationBuild["cases"] is JArray casesArray))
                return;

            var byEntryIndex = new Dictionary<int, List<PhysBoneRepeatErrorRecord>>();
            foreach (JObject caseObj in casesArray.OfType<JObject>())
            {
                string role = caseObj["role"]?.Type == JTokenType.String
                    ? (string)caseObj["role"]
                    : string.Empty;
                bool includedInTable = caseObj["includedInTable"]?.Type == JTokenType.Boolean &&
                                       (bool)caseObj["includedInTable"];
                if (!includedInTable ||
                    string.Equals(role, "holdout", StringComparison.Ordinal))
                    continue;
                if (!(caseObj["repeatErrors"] is JArray repeatArray) || repeatArray.Count == 0)
                    continue;

                PhysBoneSettingsKey caseKey;
                JToken keyToken = caseObj["key"];
                if (keyToken is JObject keyObject)
                {
                    caseKey = ParseKey(keyObject);
                }
                else if (keyToken?.Type == JTokenType.String &&
                         TryParseKeyString((string)keyToken, out PhysBoneSettingsKey parsedKey))
                {
                    caseKey = parsedKey;
                }
                else
                {
                    continue;
                }

                int entryIndex = values.FindIndex(entry =>
                    entry.Key.NearlyEquals(caseKey, PhysBoneSettingsKey.SettingRelativeTolerance));
                if (entryIndex < 0) continue;

                string caseId = caseObj["caseId"]?.Type == JTokenType.String
                    ? (string)caseObj["caseId"]
                    : string.Empty;
                PhysBoneSettingsKey entryKey = values[entryIndex].Key;
                if (!byEntryIndex.TryGetValue(entryIndex, out List<PhysBoneRepeatErrorRecord> list))
                {
                    list = new List<PhysBoneRepeatErrorRecord>();
                    byEntryIndex[entryIndex] = list;
                }

                foreach (JObject repeatObj in repeatArray.OfType<JObject>())
                {
                    string conditionId = repeatObj["conditionId"]?.Type == JTokenType.String
                        ? (string)repeatObj["conditionId"]
                        : string.Empty;
                    if (string.IsNullOrEmpty(conditionId)) continue;
                    int segmentIndex = repeatObj["segmentIndex"]?.Type == JTokenType.Integer
                        ? repeatObj["segmentIndex"].Value<int>()
                        : 0;
                    int repeatCount = repeatObj["repeatCount"]?.Type == JTokenType.Integer
                        ? repeatObj["repeatCount"].Value<int>()
                        : 0;
                    double? diff95 = OptionalDouble(repeatObj, "difference95Percent");
                    string status = repeatObj["status"]?.Type == JTokenType.String
                        ? (string)repeatObj["status"]
                        : PhysBoneRepeatErrorRecord.UnmeasuredStatus;
                    list.Add(new PhysBoneRepeatErrorRecord(conditionId, segmentIndex, repeatCount,
                        diff95, status, false,
                        string.IsNullOrEmpty(caseId) ? Array.Empty<string>() : new[] { caseId },
                        new[] { entryKey }));
                }
            }

            foreach (var pair in byEntryIndex)
            {
                values[pair.Key] = values[pair.Key].WithRepeatErrors(
                    MergeRepeatErrorRecords(pair.Value, false));
            }
        }

        private static bool TryParseKeyString(string text, out PhysBoneSettingsKey key)
        {
            key = default;
            if (string.IsNullOrWhiteSpace(text)) return false;
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string part in text.Split(';'))
            {
                int eq = part.IndexOf('=');
                if (eq <= 0) continue;
                string name = part.Substring(0, eq).Trim();
                string value = part.Substring(eq + 1).Trim();
                map[name] = value;
            }
            if (!map.TryGetValue("sdk", out string sdk) ||
                !map.TryGetValue("version", out string versionText) ||
                !map.TryGetValue("integration", out string integrationText) ||
                !map.TryGetValue("immobileType", out string immobileTypeText) ||
                !map.TryGetValue("h", out string hText) ||
                !map.TryGetValue("pull", out string pullText) ||
                !map.TryGetValue("spring", out string springText) ||
                !map.TryGetValue("stiffness", out string stiffnessText) ||
                !map.TryGetValue("gravity", out string gravityText) ||
                !map.TryGetValue("falloff", out string falloffText) ||
                !map.TryGetValue("immobile", out string immobileText))
                return false;

            if (!double.TryParse(hText, NumberStyles.Float, CultureInfo.InvariantCulture, out double h) ||
                !double.TryParse(pullText, NumberStyles.Float, CultureInfo.InvariantCulture, out double pull) ||
                !double.TryParse(springText, NumberStyles.Float, CultureInfo.InvariantCulture, out double spring) ||
                !double.TryParse(stiffnessText, NumberStyles.Float, CultureInfo.InvariantCulture, out double stiffness) ||
                !double.TryParse(gravityText, NumberStyles.Float, CultureInfo.InvariantCulture, out double gravity) ||
                !double.TryParse(falloffText, NumberStyles.Float, CultureInfo.InvariantCulture, out double falloff) ||
                !double.TryParse(immobileText, NumberStyles.Float, CultureInfo.InvariantCulture, out double immobile))
                return false;

            try
            {
                key = new PhysBoneSettingsKey(
                    sdk,
                    ParseVersion(versionText),
                    ParseIntegration(integrationText),
                    h,
                    pull,
                    spring,
                    stiffness,
                    gravity,
                    falloff,
                    immobile,
                    ParseImmobileType(immobileTypeText));
                return key.IsValid;
            }
            catch (PhysBoneResponseModelException)
            {
                return false;
            }
        }

        internal string ToJson()
        {
            var root = new JObject();
            root["schemaVersion"] = PhysBoneResponseModel.TableSchemaVersion;
            var entriesArray = new JArray();
            foreach (PhysBoneResponseEntry entry in entries) entriesArray.Add(EntryToJson(entry));
            root["entries"] = entriesArray;
            var applicabilityArray = new JArray();
            foreach (PhysBoneApplicability applicability in GetApplicabilityGroups())
                applicabilityArray.Add(ApplicabilityToJson(applicability));
            root["applicability"] = applicabilityArray;
            return root.ToString(Formatting.Indented);
        }

        internal void Save(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                throw new PhysBoneResponseModelException(PhysBoneResponseFailure.FileWriteFailed,
                    "A response table path is required.");
            }

            try
            {
                string fullPath = NormalizeOutputPath(path);
                string directory = Path.GetDirectoryName(fullPath);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
                string temporaryPath = fullPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    File.WriteAllText(temporaryPath, ToJson(), new UTF8Encoding(false));
                    if (File.Exists(fullPath))
                        File.Replace(temporaryPath, fullPath, null);
                    else
                        File.Move(temporaryPath, fullPath);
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
            catch (Exception exception) when (
                exception is IOException ||
                exception is UnauthorizedAccessException ||
                exception is ArgumentException ||
                exception is NotSupportedException ||
                exception is System.Security.SecurityException)
            {
                throw new PhysBoneResponseModelException(PhysBoneResponseFailure.FileWriteFailed,
                    "Could not write the response table: " + exception.Message, exception);
            }
        }

        private static string NormalizeOutputPath(string path)
        {
            if (!PhysBoneResponseOutputPaths.TryNormalize(path, out string normalizedPath, out string reason))
            {
                throw new PhysBoneResponseModelException(PhysBoneResponseFailure.FileWriteFailed,
                    "Response table output was rejected: " + reason);
            }
            return normalizedPath;
        }

        internal static PhysBoneResponseTable Load(string path)
        {
            string json;
            try
            {
                json = File.ReadAllText(path);
            }
            catch (Exception exception) when (
                exception is IOException ||
                exception is UnauthorizedAccessException ||
                exception is ArgumentException ||
                exception is NotSupportedException ||
                exception is System.Security.SecurityException)
            {
                throw new PhysBoneResponseModelException(PhysBoneResponseFailure.FileReadFailed,
                    "Could not read the response table: " + exception.Message, exception);
            }
            return FromJson(json);
        }

        internal static bool TryLoad(string path, out PhysBoneResponseTable table,
            out PhysBoneResponseFailure failure, out string reason)
        {
            table = null;
            try
            {
                table = Load(path);
                failure = PhysBoneResponseFailure.None;
                reason = string.Empty;
                return true;
            }
            catch (PhysBoneResponseModelException exception)
            {
                failure = exception.Failure;
                reason = exception.Message;
                return false;
            }
        }

        internal static PhysBoneResponseTable FromJson(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                throw InvalidJson("The response table JSON is empty.");
            }

            JObject root;
            try
            {
                root = JObject.Parse(json);
            }
            catch (JsonException exception)
            {
                throw InvalidJson("The response table JSON is malformed: " + exception.Message,
                    exception);
            }
            if (root == null)
                throw InvalidJson("The response table JSON has no root object.");

            JToken schemaToken = root["schemaVersion"];
            if (schemaToken == null || schemaToken.Type != JTokenType.Integer)
                throw InvalidJson("The response table has no integer schemaVersion.");
            int schemaVersion = schemaToken.Value<int>();
            if (schemaVersion != PhysBoneResponseModel.TableSchemaVersion)
            {
                throw new PhysBoneResponseModelException(
                    PhysBoneResponseFailure.UnsupportedTableSchema,
                    "Unsupported response table schemaVersion: " + schemaVersion);
            }

            JToken entriesToken = root["entries"];
            var entriesArray = entriesToken as JArray;
            if (entriesArray == null || entriesArray.Count == 0)
                throw InvalidJson("The response table has no entries.");

            var values = new List<PhysBoneResponseEntry>(entriesArray.Count);
            foreach (JToken entryToken in entriesArray)
            {
                var entryObject = entryToken as JObject;
                if (entryObject == null)
                    throw InvalidJson("A response table entry is not an object.");

                PhysBoneSettingsKey key = ParseKey(entryObject["key"]);
                PhysBoneResponseEntry entry = ParseEntry(key, entryObject["measurement"]);
                foreach (PhysBoneResponseEntry existing in values)
                {
                    if (existing.Key.NearlyEquals(entry.Key,
                            PhysBoneSettingsKey.SettingRelativeTolerance))
                    {
                        throw new PhysBoneResponseModelException(
                            PhysBoneResponseFailure.DuplicateMeasurement,
                            "Two response table entries share the same key: " + entry.Key);
                    }
                }
                values.Add(entry);
            }

            values.Sort((left, right) => left.Key.CompareTo(right.Key));
            AttachCalibrationRepeatErrors(root, values);
            return new PhysBoneResponseTable(values);
        }

        private static JObject KeyToJson(PhysBoneSettingsKey key)
        {
            return new JObject
            {
                ["sdkVersion"] = key.SdkVersion,
                ["physBoneVersion"] = PhysBoneResponseModel.VersionToken(key.Version),
                ["integration"] = key.Integration.ToString(),
                ["timeStepSeconds"] = key.TimeStepSeconds,
                ["pull"] = key.Pull,
                ["springOrMomentum"] = key.SpringOrMomentum,
                ["stiffness"] = key.Stiffness,
                ["gravity"] = key.Gravity,
                ["gravityFalloff"] = key.GravityFalloff,
                ["immobile"] = key.Immobile,
                ["immobileType"] = key.ImmobileType.ToString()
            };
        }

        private static JObject EntryToJson(PhysBoneResponseEntry entry)
        {
            var measurement = new JObject
            {
                ["identified"] = entry.IsIdentified,
                ["adopted"] = entry.IsAdopted,
                ["a"] = NullableDouble(entry.A),
                ["b"] = NullableDouble(entry.B),
                ["confidence"] = entry.Confidence.ToString(),
                ["residualRms"] = NullableDouble(entry.ResidualRms),
                ["residualToPeakRatio"] = NullableDouble(entry.ResidualToPeakRatio),
                ["conditionNumber"] = NullableDouble(entry.ConditionNumber),
                ["peakMagnitude"] = NullableDouble(entry.PeakMagnitude),
                ["settlingTimeSeconds"] = NullableDouble(entry.SettlingTimeSeconds),
                ["settledWithinWindow"] = entry.SettledWithinWindow,
                ["anisotropyDetected"] = entry.AnisotropyDetected,
                ["failureReason"] = entry.FailureReason
            };

            if (entry.Poles.HasValue)
            {
                PhysBoneResponseIdentification.PolePair poles = entry.Poles.Value;
                measurement["poles"] = new JObject
                {
                    ["first"] = PoleToJson(poles.First),
                    ["second"] = PoleToJson(poles.Second),
                    ["classification"] = poles.Classification.ToString(),
                    ["numericClassification"] = poles.NumericClassification.ToString(),
                    ["discriminant"] = poles.Discriminant,
                    ["discriminantStdDev"] = poles.DiscriminantStdDev,
                    ["isStable"] = poles.IsStable
                };
            }
            else
            {
                measurement["poles"] = JValue.CreateNull();
            }

            return new JObject
            {
                ["key"] = KeyToJson(entry.Key),
                ["measurement"] = measurement
            };
        }

        private static JObject PoleToJson(PhysBoneResponseIdentification.Pole pole)
        {
            return new JObject
            {
                ["real"] = pole.Real,
                ["imaginary"] = pole.Imaginary
            };
        }

        private static JToken ApplicabilityToJson(PhysBoneApplicability applicability)
        {
            return new JObject
            {
                ["sdkVersion"] = applicability.SdkVersion,
                ["physBoneVersion"] = PhysBoneResponseModel.VersionToken(applicability.Version),
                ["integration"] = applicability.Integration.ToString(),
                ["timeStepSeconds"] = applicability.TimeStepSeconds,
                ["immobileType"] = applicability.ImmobileType.ToString(),
                ["usableEntryCount"] = applicability.UsableEntryCount,
                ["rejectedEntryCount"] = applicability.RejectedEntryCount,
                ["pull"] = RangeToJson(applicability.Pull),
                ["springOrMomentum"] = RangeToJson(applicability.SpringOrMomentum),
                ["stiffness"] = RangeToJson(applicability.Stiffness),
                ["gravity"] = RangeToJson(applicability.Gravity),
                ["gravityFalloff"] = RangeToJson(applicability.GravityFalloff),
                ["immobile"] = RangeToJson(applicability.Immobile)
            };
        }

        private static JToken RangeToJson(PhysBoneSettingRange range)
        {
            if (range.IsEmpty) return JValue.CreateNull();
            return new JObject
            {
                ["minimum"] = range.Minimum,
                ["maximum"] = range.Maximum
            };
        }

        private static JToken NullableDouble(double? value)
        {
            return value.HasValue ? new JValue(value.Value) : JValue.CreateNull();
        }

        private static PhysBoneSettingsKey ParseKey(JToken token)
        {
            var keyObject = token as JObject;
            if (keyObject == null) throw InvalidJson("A response table entry has no key object.");

            string sdkVersion = RequiredString(keyObject, "sdkVersion");
            PhysBoneVersion version = ParseVersion(RequiredString(keyObject, "physBoneVersion"));
            PhysBoneIntegration integration =
                ParseIntegration(RequiredString(keyObject, "integration"));
            PhysBoneResponseImmobileType immobileType =
                ParseImmobileType(RequiredString(keyObject, "immobileType"));
            var key = new PhysBoneSettingsKey(
                sdkVersion,
                version,
                integration,
                RequiredDouble(keyObject, "timeStepSeconds"),
                RequiredDouble(keyObject, "pull"),
                RequiredDouble(keyObject, "springOrMomentum"),
                RequiredDouble(keyObject, "stiffness"),
                RequiredDouble(keyObject, "gravity"),
                RequiredDouble(keyObject, "gravityFalloff"),
                RequiredDouble(keyObject, "immobile"),
                immobileType);
            if (!key.IsValid) throw InvalidJson("A response table key is invalid: " + key);
            return key;
        }

        private static PhysBoneResponseEntry ParseEntry(PhysBoneSettingsKey key, JToken token)
        {
            var measurement = token as JObject;
            if (measurement == null)
                throw InvalidJson("A response table entry has no measurement object.");

            bool identified = RequiredBool(measurement, "identified");
            bool adopted = RequiredBool(measurement, "adopted");
            double? a = OptionalDouble(measurement, "a");
            double? b = OptionalDouble(measurement, "b");
            PhysBoneResponseIdentification.PolePair? poles = ParsePoles(measurement["poles"]);
            if (!poles.HasValue && a.HasValue && b.HasValue)
                poles = PhysBoneResponseIdentification.FindPoles(a.Value, b.Value);
            PhysBoneResponseConfidence confidence =
                ParseConfidence(RequiredString(measurement, "confidence"));
            double? residualRms = OptionalDouble(measurement, "residualRms");
            double? residualToPeakRatio = OptionalDouble(measurement, "residualToPeakRatio");
            double? conditionNumber = OptionalDouble(measurement, "conditionNumber");
            double? peakMagnitude = OptionalDouble(measurement, "peakMagnitude");
            double? settlingTimeSeconds = OptionalDouble(measurement, "settlingTimeSeconds");
            bool settledWithinWindow = RequiredBool(measurement, "settledWithinWindow");
            bool anisotropyDetected = RequiredBool(measurement, "anisotropyDetected");
            string failureReason = OptionalString(measurement, "failureReason");

            var entry = new PhysBoneResponseEntry(key, identified, adopted, a, b, poles, confidence,
                residualRms, residualToPeakRatio, conditionNumber, peakMagnitude,
                settlingTimeSeconds, settledWithinWindow, anisotropyDetected, failureReason);

            if (entry.IsUsable && entry.Confidence == PhysBoneResponseConfidence.Rejected)
                throw InvalidJson("A usable response table entry has rejected confidence.");
            if (!entry.IsUsable && entry.Confidence != PhysBoneResponseConfidence.Rejected)
                throw InvalidJson("A rejected response table entry has non-rejected confidence.");
            if (adopted && (!identified || !a.HasValue || !b.HasValue || !poles.HasValue ||
                            anisotropyDetected))
            {
                throw InvalidJson("An adopted response table entry is missing A, B, poles, or " +
                                  "contains an anisotropy flag.");
            }
            return entry;
        }

        private static PhysBoneResponseIdentification.PolePair? ParsePoles(JToken token)
        {
            if (token == null || token.Type == JTokenType.Null) return null;
            var polesObject = token as JObject;
            if (polesObject == null) throw InvalidJson("The poles field is not an object.");

            PhysBoneResponseIdentification.Pole first = ParsePole(polesObject["first"]);
            PhysBoneResponseIdentification.Pole second = ParsePole(polesObject["second"]);
            PhysBoneResponseIdentification.PoleClassification classification =
                ParsePoleClassification(RequiredString(polesObject, "classification"));
            PhysBoneResponseIdentification.PoleClassification numericClassification =
                ParsePoleClassification(RequiredString(polesObject, "numericClassification"));
            double discriminant = RequiredDouble(polesObject, "discriminant");
            double discriminantStdDev = RequiredDouble(polesObject, "discriminantStdDev");
            bool savedStable = RequiredBool(polesObject, "isStable");

            var pair = new PhysBoneResponseIdentification.PolePair(first, second, classification,
                numericClassification, discriminant, discriminantStdDev);
            if (pair.IsStable != savedStable)
                throw InvalidJson("The pole stability flag does not match the stored poles.");
            return pair;
        }

        private static PhysBoneResponseIdentification.Pole ParsePole(JToken token)
        {
            var poleObject = token as JObject;
            if (poleObject == null) throw InvalidJson("A pole field is not an object.");
            return new PhysBoneResponseIdentification.Pole(
                RequiredDouble(poleObject, "real"),
                RequiredDouble(poleObject, "imaginary"));
        }

        private static string RequiredString(JObject owner, string name)
        {
            JToken token = owner[name];
            if (token == null || token.Type != JTokenType.String)
                throw InvalidJson("The field '" + name + "' must be a string.");
            string value = token.Value<string>();
            if (string.IsNullOrEmpty(value))
                throw InvalidJson("The field '" + name + "' must not be empty.");
            return value;
        }

        private static string OptionalString(JObject owner, string name)
        {
            JToken token = owner[name];
            if (token == null || token.Type == JTokenType.Null) return string.Empty;
            if (token.Type != JTokenType.String)
                throw InvalidJson("The field '" + name + "' must be a string or null.");
            return token.Value<string>() ?? string.Empty;
        }

        private static double RequiredDouble(JObject owner, string name)
        {
            JToken token = owner[name];
            if (token == null ||
                (token.Type != JTokenType.Float && token.Type != JTokenType.Integer))
                throw InvalidJson("The field '" + name + "' must be a number.");
            double value = token.Value<double>();
            if (!PhysBoneResponseMath.IsFinite(value))
                throw InvalidJson("The field '" + name + "' must be finite.");
            return value;
        }

        private static double? OptionalDouble(JObject owner, string name)
        {
            JToken token = owner[name];
            if (token == null || token.Type == JTokenType.Null) return null;
            if (token.Type != JTokenType.Float && token.Type != JTokenType.Integer)
                throw InvalidJson("The field '" + name + "' must be a number or null.");
            double value = token.Value<double>();
            if (!PhysBoneResponseMath.IsFinite(value))
                throw InvalidJson("The field '" + name + "' must be finite.");
            return value;
        }

        private static bool RequiredBool(JObject owner, string name)
        {
            JToken token = owner[name];
            if (token == null || token.Type != JTokenType.Boolean)
                throw InvalidJson("The field '" + name + "' must be a boolean.");
            return token.Value<bool>();
        }

        private static PhysBoneVersion ParseVersion(string token)
        {
            if (string.Equals(token, "1.0", StringComparison.Ordinal))
                return PhysBoneVersion.V1_0;
            if (string.Equals(token, "1.1", StringComparison.Ordinal))
                return PhysBoneVersion.V1_1;
            throw InvalidJson("Unknown PhysBone version token: " + token);
        }

        private static PhysBoneIntegration ParseIntegration(string token)
        {
            if (string.Equals(token, "Simplified", StringComparison.Ordinal))
                return PhysBoneIntegration.Simplified;
            if (string.Equals(token, "Advanced", StringComparison.Ordinal))
                return PhysBoneIntegration.Advanced;
            throw InvalidJson("Unknown integration token: " + token);
        }

        private static PhysBoneResponseImmobileType ParseImmobileType(string token)
        {
            if (string.Equals(token, "AllMotion", StringComparison.Ordinal))
                return PhysBoneResponseImmobileType.AllMotion;
            if (string.Equals(token, "World", StringComparison.Ordinal))
                return PhysBoneResponseImmobileType.World;
            throw InvalidJson("Unknown immobile type token: " + token);
        }

        private static PhysBoneResponseConfidence ParseConfidence(string token)
        {
            if (string.Equals(token, "High", StringComparison.Ordinal))
                return PhysBoneResponseConfidence.High;
            if (string.Equals(token, "Medium", StringComparison.Ordinal))
                return PhysBoneResponseConfidence.Medium;
            if (string.Equals(token, "Low", StringComparison.Ordinal))
                return PhysBoneResponseConfidence.Low;
            if (string.Equals(token, "Rejected", StringComparison.Ordinal))
                return PhysBoneResponseConfidence.Rejected;
            throw InvalidJson("Unknown confidence token: " + token);
        }

        private static PhysBoneResponseIdentification.PoleClassification ParsePoleClassification(
            string token)
        {
            if (!Enum.TryParse(token, false,
                    out PhysBoneResponseIdentification.PoleClassification value) ||
                !Enum.IsDefined(typeof(PhysBoneResponseIdentification.PoleClassification), value))
                throw InvalidJson("Unknown pole classification token: " + token);
            return value;
        }

        private static PhysBoneResponseModelException InvalidJson(string message)
        {
            return new PhysBoneResponseModelException(PhysBoneResponseFailure.InvalidTableJson,
                message);
        }

        private static PhysBoneResponseModelException InvalidJson(string message, Exception inner)
        {
            return new PhysBoneResponseModelException(PhysBoneResponseFailure.InvalidTableJson,
                message, inner);
        }

        private readonly struct GridAxis
        {
            internal readonly int Dimension;
            internal readonly double Low;
            internal readonly double High;
            internal readonly double Query;
            internal readonly bool Interpolated;

            internal GridAxis(int dimension, double low, double high, double query,
                bool interpolated)
            {
                Dimension = dimension;
                Low = low;
                High = high;
                Query = query;
                Interpolated = interpolated;
            }
        }

        private readonly struct InterpolationCorner
        {
            internal readonly PhysBoneResponseEntry Entry;
            internal readonly double Weight;

            internal InterpolationCorner(PhysBoneResponseEntry entry, double weight)
            {
                Entry = entry;
                Weight = weight;
            }
        }
    }

    internal readonly struct PhysBoneAngleVector
    {
        internal readonly double X;
        internal readonly double Y;

        internal PhysBoneAngleVector(double x, double y)
        {
            X = x;
            Y = y;
        }

        internal static PhysBoneAngleVector Zero
        {
            get { return new PhysBoneAngleVector(0d, 0d); }
        }

        internal double Magnitude
        {
            get { return Math.Sqrt(X * X + Y * Y); }
        }

        internal bool IsFinite
        {
            get
            {
                return PhysBoneResponseMath.IsFinite(X) && PhysBoneResponseMath.IsFinite(Y);
            }
        }

        public static PhysBoneAngleVector operator +(PhysBoneAngleVector left,
            PhysBoneAngleVector right)
        {
            return new PhysBoneAngleVector(left.X + right.X, left.Y + right.Y);
        }

        public static PhysBoneAngleVector operator -(PhysBoneAngleVector left,
            PhysBoneAngleVector right)
        {
            return new PhysBoneAngleVector(left.X - right.X, left.Y - right.Y);
        }

        public static PhysBoneAngleVector operator *(PhysBoneAngleVector value, double scale)
        {
            return new PhysBoneAngleVector(value.X * scale, value.Y * scale);
        }
    }

    internal readonly struct PhysBoneAngleState
    {
        internal readonly double X;
        internal readonly double Y;
        internal readonly double PreviousX;
        internal readonly double PreviousY;

        internal PhysBoneAngleState(double x, double y, double previousX, double previousY)
        {
            X = x;
            Y = y;
            PreviousX = previousX;
            PreviousY = previousY;
        }

        internal static PhysBoneAngleState AtRest(double x, double y)
        {
            return new PhysBoneAngleState(x, y, x, y);
        }

        internal bool IsFinite
        {
            get
            {
                return PhysBoneResponseMath.IsFinite(X) &&
                       PhysBoneResponseMath.IsFinite(Y) &&
                       PhysBoneResponseMath.IsFinite(PreviousX) &&
                       PhysBoneResponseMath.IsFinite(PreviousY);
            }
        }

        internal PhysBoneAngleState Next(double x, double y)
        {
            return new PhysBoneAngleState(x, y, X, Y);
        }
    }

    internal readonly struct PhysBoneFreeCoefficients
    {
        internal readonly double K;
        internal readonly double Beta;
        internal readonly double Eta;
        internal readonly double A;
        internal readonly double B;

        internal PhysBoneFreeCoefficients(double k, double beta, double eta, double a, double b)
        {
            K = k;
            Beta = beta;
            Eta = eta;
            A = a;
            B = b;
        }
    }

    internal sealed class PhysBoneApproximationCalibrationResult
    {
        internal bool IsCalibrated { get; }
        internal PhysBoneApproximationModel Model { get; }
        internal PhysBoneResponseFailure Failure { get; }
        internal string FailureReason { get; }
        internal int UsedSampleCount { get; }
        internal int IgnoredSampleCount { get; }
        internal double MaximumFreeCoefficientError { get; }
        internal List<string> Warnings { get; }

        private PhysBoneApproximationCalibrationResult(
            bool isCalibrated,
            PhysBoneApproximationModel model,
            PhysBoneResponseFailure failure,
            string failureReason,
            int usedSampleCount,
            int ignoredSampleCount,
            double maximumFreeCoefficientError,
            List<string> warnings)
        {
            IsCalibrated = isCalibrated;
            Model = model;
            Failure = failure;
            FailureReason = failureReason ?? string.Empty;
            UsedSampleCount = usedSampleCount;
            IgnoredSampleCount = ignoredSampleCount;
            MaximumFreeCoefficientError = maximumFreeCoefficientError;
            Warnings = warnings ?? new List<string>();
        }

        internal static PhysBoneApproximationCalibrationResult Failed(
            PhysBoneResponseFailure failure, string reason)
        {
            return new PhysBoneApproximationCalibrationResult(false, null, failure, reason, 0, 0,
                0d, new List<string>());
        }

        internal static PhysBoneApproximationCalibrationResult Succeeded(
            PhysBoneApproximationModel model,
            IReadOnlyList<PhysBoneCalibrationSample> samples,
            int ignoredSampleCount,
            List<string> warnings)
        {
            double maximumError = 0d;
            foreach (PhysBoneCalibrationSample sample in samples)
            {
                PhysBoneFreeCoefficients predicted = model.ComputeFreeCoefficients(sample.Key);
                maximumError = Math.Max(maximumError,
                    Math.Abs(predicted.A - sample.Fit.A.Value));
                maximumError = Math.Max(maximumError,
                    Math.Abs(predicted.B - sample.Fit.B.Value));
            }

            return new PhysBoneApproximationCalibrationResult(true, model,
                PhysBoneResponseFailure.None, string.Empty, samples.Count, ignoredSampleCount,
                maximumError, warnings);
        }
    }

    internal sealed class PhysBoneApproximationModel
    {
        internal const double ParameterTolerance = 1e-9d;

        internal PhysBoneVersion Version { get; }
        internal PhysBoneIntegration Integration { get; }
        internal double KPull { get; }
        internal double BSpring { get; }
        internal double BMomentum { get; }
        internal double KStiff { get; }
        internal double CKeep { get; }
        internal double KGravity { get; }
        internal double CGravity { get; }
        internal double DeltaTime { get; }
        internal string CalibrationSdkVersion { get; }
        internal PhysBoneSettingRange CalibrationPullRange { get; }
        internal PhysBoneSettingRange CalibrationSpringRange { get; }
        internal PhysBoneSettingRange CalibrationStiffnessRange { get; }
        internal PhysBoneSettingRange CalibrationGravityRange { get; }
        internal PhysBoneSettingRange CalibrationGravityFalloffRange { get; }
        internal PhysBoneSettingRange CalibrationImmobileRange { get; }
        internal PhysBoneResponseImmobileType CalibrationImmobileType { get; }
        internal bool GravityCalibrated { get; }
        internal bool HasCalibrationScope
        {
            get
            {
                return PhysBoneResponseMath.IsKnownSdkVersion(CalibrationSdkVersion) &&
                       !CalibrationPullRange.IsEmpty && !CalibrationSpringRange.IsEmpty &&
                       !CalibrationStiffnessRange.IsEmpty && !CalibrationGravityRange.IsEmpty &&
                       !CalibrationGravityFalloffRange.IsEmpty && !CalibrationImmobileRange.IsEmpty;
            }
        }
        internal string CalibrationScope
        {
            get
            {
                return string.Format(CultureInfo.InvariantCulture,
                    "sdk={0};version={1};integration={2};h={3:R};pull=[{4:R},{5:R}];spring=[{6:R},{7:R}];stiffness=[{8:R},{9:R}];gravity=[{10:R},{11:R}];falloff=[{12:R},{13:R}];immobile=[{14:R},{15:R}];immobileType={16};gravityCalibrated={17}",
                    CalibrationSdkVersion, PhysBoneResponseModel.VersionToken(Version), Integration,
                    DeltaTime, CalibrationPullRange.Minimum, CalibrationPullRange.Maximum,
                    CalibrationSpringRange.Minimum, CalibrationSpringRange.Maximum,
                    CalibrationStiffnessRange.Minimum, CalibrationStiffnessRange.Maximum,
                    CalibrationGravityRange.Minimum, CalibrationGravityRange.Maximum,
                    CalibrationGravityFalloffRange.Minimum, CalibrationGravityFalloffRange.Maximum,
                    CalibrationImmobileRange.Minimum, CalibrationImmobileRange.Maximum,
                    CalibrationImmobileType, GravityCalibrated);
            }
        }

        internal PhysBoneApproximationModel(
            PhysBoneVersion version,
            PhysBoneIntegration integration,
            double kPull,
            double bSpring,
            double bMomentum,
            double kStiff,
            double cKeep,
            double kGravity,
            double cGravity,
            double deltaTime)
            : this(version, integration, kPull, bSpring, bMomentum, kStiff, cKeep,
                kGravity, cGravity, deltaTime, string.Empty,
                PhysBoneSettingRange.Empty, PhysBoneSettingRange.Empty,
                PhysBoneSettingRange.Empty, PhysBoneSettingRange.Empty,
                PhysBoneSettingRange.Empty, PhysBoneSettingRange.Empty,
                PhysBoneResponseImmobileType.AllMotion, false)
        {
        }

        internal PhysBoneApproximationModel(
            PhysBoneVersion version,
            PhysBoneIntegration integration,
            double kPull,
            double bSpring,
            double bMomentum,
            double kStiff,
            double cKeep,
            double kGravity,
            double cGravity,
            double deltaTime,
            string calibrationSdkVersion,
            PhysBoneSettingRange calibrationPullRange,
            PhysBoneSettingRange calibrationSpringRange,
            PhysBoneSettingRange calibrationStiffnessRange,
            PhysBoneSettingRange calibrationGravityRange,
            PhysBoneSettingRange calibrationGravityFalloffRange,
            PhysBoneSettingRange calibrationImmobileRange,
            PhysBoneResponseImmobileType calibrationImmobileType,
            bool gravityCalibrated)
        {
            if (!PhysBoneResponseMath.IsFinite(deltaTime) || deltaTime <= 0d)
                throw new ArgumentOutOfRangeException(nameof(deltaTime));
            if (!NonNegativeFinite(kPull)) throw new ArgumentOutOfRangeException(nameof(kPull));
            if (!NonNegativeFinite(bSpring))
                throw new ArgumentOutOfRangeException(nameof(bSpring));
            if (!NonNegativeFinite(bMomentum))
                throw new ArgumentOutOfRangeException(nameof(bMomentum));
            if (!NonNegativeFinite(kStiff)) throw new ArgumentOutOfRangeException(nameof(kStiff));
            if (!PhysBoneResponseMath.IsFinite(cKeep) || cKeep < 0d || cKeep > 1d)
                throw new ArgumentOutOfRangeException(nameof(cKeep));
            if (!NonNegativeFinite(kGravity))
                throw new ArgumentOutOfRangeException(nameof(kGravity));
            if (!NonNegativeFinite(cGravity))
                throw new ArgumentOutOfRangeException(nameof(cGravity));

            Version = version;
            Integration = integration;
            KPull = kPull;
            BSpring = bSpring;
            BMomentum = bMomentum;
            KStiff = kStiff;
            CKeep = cKeep;
            KGravity = kGravity;
            CGravity = cGravity;
            DeltaTime = deltaTime;
            CalibrationSdkVersion = calibrationSdkVersion ?? string.Empty;
            CalibrationPullRange = calibrationPullRange;
            CalibrationSpringRange = calibrationSpringRange;
            CalibrationStiffnessRange = calibrationStiffnessRange;
            CalibrationGravityRange = calibrationGravityRange;
            CalibrationGravityFalloffRange = calibrationGravityFalloffRange;
            CalibrationImmobileRange = calibrationImmobileRange;
            CalibrationImmobileType = calibrationImmobileType;
            GravityCalibrated = gravityCalibrated;
        }

        internal PhysBoneApproximationModel WithGravity(double kGravity, double cGravity)
        {
            return new PhysBoneApproximationModel(Version, Integration, KPull, BSpring, BMomentum,
                KStiff, CKeep, kGravity, cGravity, DeltaTime, CalibrationSdkVersion,
                CalibrationPullRange, CalibrationSpringRange, CalibrationStiffnessRange,
                CalibrationGravityRange, CalibrationGravityFalloffRange,
                CalibrationImmobileRange, CalibrationImmobileType, false);
        }

        internal bool TryValidateApplication(string sdkVersion, PhysBoneSettingsKey key,
            out string reason)
        {
            reason = string.Empty;
            if (!HasCalibrationScope)
            {
                reason = "The approximation model has no calibration scope.";
                return false;
            }
            if (!PhysBoneResponseMath.IsKnownSdkVersion(sdkVersion) ||
                !PhysBoneResponseMath.IsKnownSdkVersion(key.SdkVersion))
            {
                reason = "The approximation SDK version is unknown or unavailable.";
                return false;
            }
            if (!string.Equals(sdkVersion, CalibrationSdkVersion, StringComparison.Ordinal) ||
                !string.Equals(key.SdkVersion, CalibrationSdkVersion, StringComparison.Ordinal))
            {
                reason = "The approximation calibration SDK version does not match the query.";
                return false;
            }
            if (!key.IsValid || key.Version != Version || key.Integration != Integration ||
                key.ImmobileType != CalibrationImmobileType ||
                !PhysBoneResponseMath.NearlyEqual(key.TimeStepSeconds, DeltaTime,
                    PhysBoneSettingsKey.TimeStepRelativeTolerance))
            {
                reason = "The approximation PhysBone version, integration, immobile type, or time step is outside its calibration scope.";
                return false;
            }
            if (!CalibrationPullRange.Contains(key.Pull, ParameterTolerance) ||
                !CalibrationSpringRange.Contains(key.SpringOrMomentum, ParameterTolerance) ||
                !CalibrationStiffnessRange.Contains(key.Stiffness, ParameterTolerance) ||
                !CalibrationGravityFalloffRange.Contains(key.GravityFalloff, ParameterTolerance) ||
                !CalibrationImmobileRange.Contains(key.Immobile, ParameterTolerance))
            {
                reason = "The query settings are outside the calibrated approximation range.";
                return false;
            }
            if (!CalibrationGravityRange.Contains(key.Gravity, ParameterTolerance) ||
                (!GravityCalibrated && Math.Abs(key.Gravity) > ParameterTolerance))
            {
                reason = "Non-zero gravity cannot use an approximation without gravity calibration.";
                return false;
            }
            return true;
        }

        internal PhysBoneFreeCoefficients ComputeFreeCoefficients(PhysBoneSettingsKey key)
        {
            ValidateKey(key);
            double k = KPull * key.Pull;
            double beta;
            double eta = 0d;

            if (Integration == PhysBoneIntegration.Simplified)
            {
                beta = BSpring * key.SpringOrMomentum;
            }
            else
            {
                beta = BMomentum * key.SpringOrMomentum;
                if (Version == PhysBoneVersion.V1_0)
                {
                    k += KStiff * key.Stiffness;
                }
                else
                {
                    eta = PhysBoneResponseMath.Clamp(CKeep * key.Stiffness, 0d, 1d);
                }
            }

            double a = 1d + (1d - eta) * (beta - DeltaTime * DeltaTime * k);
            double b = (1d - eta) * beta;
            return new PhysBoneFreeCoefficients(k, beta, eta, a, b);
        }

        internal PhysBoneAngleState Step(
            in PhysBoneAngleState state,
            in PhysBoneSettingsKey key,
            in PhysBoneAngleVector gravityTangent,
            in PhysBoneAngleVector input)
        {
            PhysBoneFreeCoefficients coefficients = ComputeFreeCoefficients(key);
            if (!state.IsFinite)
                throw new ArgumentOutOfRangeException(nameof(state));
            if (!gravityTangent.IsFinite || !input.IsFinite)
                throw new ArgumentOutOfRangeException(nameof(input));
            if (gravityTangent.Magnitude > 1d + 1e-9d)
                throw new ArgumentOutOfRangeException(nameof(gravityTangent),
                    "The gravity tangent must be the projection of a unit vector.");

            double thetaMagnitude = Math.Sqrt(state.X * state.X + state.Y * state.Y);
            double falloff = PhysBoneResponseMath.Clamp(key.GravityFalloff, 0d, 1d);
            double factor = 1d - falloff * Math.Max(0d, Math.Cos(thetaMagnitude));
            double gravity = key.Gravity;
            double responseX;
            double responseY;

            if (Version == PhysBoneVersion.V1_0)
            {
                responseX = -coefficients.K * state.X +
                             KGravity * gravity * factor * gravityTangent.X;
                responseY = -coefficients.K * state.Y +
                             KGravity * gravity * factor * gravityTangent.Y;
            }
            else
            {
                double targetX = CGravity * gravity * factor * gravityTangent.X;
                double targetY = CGravity * gravity * factor * gravityTangent.Y;
                responseX = -coefficients.K * (state.X - targetX);
                responseY = -coefficients.K * (state.Y - targetY);
            }

            double trialX = state.X +
                            coefficients.Beta * (state.X - state.PreviousX) +
                            DeltaTime * DeltaTime * responseX +
                            input.X;
            double trialY = state.Y +
                            coefficients.Beta * (state.Y - state.PreviousY) +
                            DeltaTime * DeltaTime * responseY +
                            input.Y;
            double nextX = (1d - coefficients.Eta) * trialX + coefficients.Eta * state.X;
            double nextY = (1d - coefficients.Eta) * trialY + coefficients.Eta * state.Y;
            return state.Next(nextX, nextY);
        }

        private static bool NonNegativeFinite(double value)
        {
            return PhysBoneResponseMath.IsFinite(value) && value >= 0d;
        }

        private void ValidateKey(PhysBoneSettingsKey key)
        {
            if (!key.IsValid) throw new ArgumentException("The settings key is invalid.", nameof(key));
            if (key.Version != Version)
                throw new ArgumentException("The settings key uses a different PhysBone version.",
                    nameof(key));
            if (key.Integration != Integration)
                throw new ArgumentException("The settings key uses a different integration mode.",
                    nameof(key));
            if (!PhysBoneResponseMath.NearlyEqual(key.TimeStepSeconds, DeltaTime,
                    PhysBoneSettingsKey.TimeStepRelativeTolerance))
                throw new ArgumentException("The settings key uses a different time step.",
                    nameof(key));
        }

        internal static PhysBoneApproximationCalibrationResult Calibrate(
            IReadOnlyList<PhysBoneCalibrationSample> samples)
        {
            if (samples == null || samples.Count == 0)
            {
                return PhysBoneApproximationCalibrationResult.Failed(
                    PhysBoneResponseFailure.NoUsableCalibrationSamples,
                    "At least one calibration sample is required.");
            }

            var warnings = new List<string>();
            var used = new List<PhysBoneCalibrationSample>();
            PhysBoneSettingsKey series = default;
            bool hasSeries = false;
            int ignored = 0;
            bool gravityIgnored = false;

            for (int index = 0; index < samples.Count; index++)
            {
                PhysBoneCalibrationSample sample = samples[index];
                if (sample == null)
                {
                    ignored++;
                    continue;
                }
                if (!sample.Key.IsValid)
                {
                    return PhysBoneApproximationCalibrationResult.Failed(
                        PhysBoneResponseFailure.InvalidCalibrationSample,
                        "A calibration key is invalid.");
                }
                if (!sample.TryValidateTimeStep(out string timeStepReason))
                {
                    return PhysBoneApproximationCalibrationResult.Failed(
                        PhysBoneResponseFailure.InvalidCalibrationSample,
                        "A calibration sample has an invalid time step: " + timeStepReason);
                }

                PhysBoneResponseEntry entry =
                    PhysBoneResponseEntry.FromFit(sample.Key, sample.Fit);
                if (!entry.IsUsable)
                {
                    ignored++;
                    continue;
                }
                if (Math.Abs(sample.Key.Gravity) > ParameterTolerance)
                {
                    ignored++;
                    gravityIgnored = true;
                    continue;
                }
                if (!hasSeries)
                {
                    series = sample.Key;
                    hasSeries = true;
                }
                else if (!SameSeries(series, sample.Key))
                {
                    return PhysBoneApproximationCalibrationResult.Failed(
                        PhysBoneResponseFailure.CalibrationSeriesMismatch,
                        "Calibration samples mix SDK versions, PhysBone versions, " +
                        "integrations, or time steps.");
                }
                used.Add(sample);
            }

            if (ignored > 0)
            {
                warnings.Add(ignored.ToString(CultureInfo.InvariantCulture) +
                             " sample(s) were ignored because they were not adopted or had " +
                             "non-zero gravity.");
            }
            if (gravityIgnored)
            {
                warnings.Add("Gravity samples were excluded because free release fits do not " +
                             "identify gravity gains.");
            }
            if (used.Count == 0)
            {
                return PhysBoneApproximationCalibrationResult.Failed(
                    PhysBoneResponseFailure.NoUsableCalibrationSamples,
                    "No adopted, gravity-free calibration sample remains.");
            }

            PhysBoneApproximationCalibrationResult result;
            if (series.Version == PhysBoneVersion.V1_0)
            {
                result = series.Integration == PhysBoneIntegration.Simplified
                    ? CalibrateSimplified(series, used, warnings, ignored)
                    : CalibrateAdvanced10(series, used, warnings, ignored);
            }
            else
            {
                result = series.Integration == PhysBoneIntegration.Simplified
                    ? CalibrateSimplified(series, used, warnings, ignored)
                    : CalibrateAdvanced11(series, used, warnings, ignored);
            }

            if (!result.IsCalibrated) return result;
            result.Warnings.Add(
                "Gravity gains default to zero; static-angle calibration is required.");
            return result;
        }

        private static PhysBoneApproximationCalibrationResult CalibrateSimplified(
            PhysBoneSettingsKey series,
            List<PhysBoneCalibrationSample> samples,
            List<string> warnings,
            int ignored)
        {
            double stepSquared = series.TimeStepSeconds * series.TimeStepSeconds;
            var pulls = new List<double>(samples.Count);
            var settings = new List<double>(samples.Count);
            var ks = new List<double>(samples.Count);
            var betas = new List<double>(samples.Count);
            foreach (PhysBoneCalibrationSample sample in samples)
            {
                double a = sample.Fit.A.Value;
                double b = sample.Fit.B.Value;
                pulls.Add(sample.Key.Pull);
                settings.Add(sample.Key.SpringOrMomentum);
                ks.Add((1d + b - a) / stepSquared);
                betas.Add(b);
            }

            double kPull;
            if (!TryFitThroughOrigin(pulls, ks, out kPull))
            {
                return PhysBoneApproximationCalibrationResult.Failed(
                    PhysBoneResponseFailure.RankDeficientApproximationCalibration,
                    "A positive pull sample is required to calibrate kPull.");
            }
            if (kPull < -ParameterTolerance)
            {
                return PhysBoneApproximationCalibrationResult.Failed(
                    PhysBoneResponseFailure.InconsistentApproximationCalibration,
                    "The measured pull response implies a negative kPull.");
            }
            kPull = Math.Max(0d, kPull);

            double betaSlope;
            if (!TryFitThroughOrigin(settings, betas, out betaSlope))
            {
                return PhysBoneApproximationCalibrationResult.Failed(
                    PhysBoneResponseFailure.RankDeficientApproximationCalibration,
                    "A positive spring or momentum sample is required to calibrate beta.");
            }
            if (betaSlope < -ParameterTolerance)
            {
                return PhysBoneApproximationCalibrationResult.Failed(
                    PhysBoneResponseFailure.InconsistentApproximationCalibration,
                    "The measured response implies a negative spring or momentum coefficient.");
            }
            betaSlope = Math.Max(0d, betaSlope);

            PhysBoneApproximationModel model = CreateScopedModel(series, samples,
                kPull, betaSlope, 0d, 0d, 0d, 0d, 0d);
            return PhysBoneApproximationCalibrationResult.Succeeded(model, samples, ignored,
                warnings);
        }

        private static PhysBoneApproximationCalibrationResult CalibrateAdvanced10(
            PhysBoneSettingsKey series,
            List<PhysBoneCalibrationSample> samples,
            List<string> warnings,
            int ignored)
        {
            double stepSquared = series.TimeStepSeconds * series.TimeStepSeconds;
            var pulls = new List<double>(samples.Count);
            var stiffnesses = new List<double>(samples.Count);
            var momentums = new List<double>(samples.Count);
            var ks = new List<double>(samples.Count);
            var betas = new List<double>(samples.Count);
            foreach (PhysBoneCalibrationSample sample in samples)
            {
                double a = sample.Fit.A.Value;
                double b = sample.Fit.B.Value;
                pulls.Add(sample.Key.Pull);
                stiffnesses.Add(sample.Key.Stiffness);
                momentums.Add(sample.Key.SpringOrMomentum);
                ks.Add((1d + b - a) / stepSquared);
                betas.Add(b);
            }

            double pullEnergy;
            if (!TryEnergy(pulls, out pullEnergy) || pullEnergy <= 1e-24d)
            {
                return PhysBoneApproximationCalibrationResult.Failed(
                    PhysBoneResponseFailure.RankDeficientApproximationCalibration,
                    "A positive pull sample is required to calibrate kPull.");
            }
            double stiffnessEnergy;
            if (!TryEnergy(stiffnesses, out stiffnessEnergy))
            {
                return PhysBoneApproximationCalibrationResult.Failed(
                    PhysBoneResponseFailure.InvalidCalibrationSample,
                    "A stiffness value is non-finite.");
            }

            double kPull;
            double kStiff;
            if (stiffnessEnergy > 1e-24d)
            {
                if (!TrySolveTwoParameter(pulls, stiffnesses, ks, out kPull, out kStiff))
                {
                    return PhysBoneApproximationCalibrationResult.Failed(
                        PhysBoneResponseFailure.RankDeficientApproximationCalibration,
                        "The pull and stiffness samples are collinear; kPull and kStiff " +
                        "cannot be separated.");
                }
            }
            else
            {
                if (!TryFitThroughOrigin(pulls, ks, out kPull))
                {
                    return PhysBoneApproximationCalibrationResult.Failed(
                        PhysBoneResponseFailure.RankDeficientApproximationCalibration,
                        "A positive pull sample is required to calibrate kPull.");
                }
                kStiff = 0d;
                warnings.Add("No stiffness variation was present; kStiff was fixed at zero.");
            }

            if (kPull < -ParameterTolerance || kStiff < -ParameterTolerance)
            {
                return PhysBoneApproximationCalibrationResult.Failed(
                    PhysBoneResponseFailure.InconsistentApproximationCalibration,
                    "The measured response implies a negative pull or stiffness coefficient.");
            }
            kPull = Math.Max(0d, kPull);
            kStiff = Math.Max(0d, kStiff);

            double momentumSlope;
            if (!TryFitThroughOrigin(momentums, betas, out momentumSlope))
            {
                return PhysBoneApproximationCalibrationResult.Failed(
                    PhysBoneResponseFailure.RankDeficientApproximationCalibration,
                    "A positive momentum sample is required to calibrate bMomentum.");
            }
            if (momentumSlope < -ParameterTolerance)
            {
                return PhysBoneApproximationCalibrationResult.Failed(
                    PhysBoneResponseFailure.InconsistentApproximationCalibration,
                    "The measured response implies a negative momentum coefficient.");
            }
            momentumSlope = Math.Max(0d, momentumSlope);

            PhysBoneApproximationModel model = CreateScopedModel(series, samples,
                kPull, 0d, momentumSlope, kStiff, 0d, 0d, 0d);
            return PhysBoneApproximationCalibrationResult.Succeeded(model, samples, ignored,
                warnings);
        }

        private static PhysBoneApproximationCalibrationResult CalibrateAdvanced11(
            PhysBoneSettingsKey series,
            List<PhysBoneCalibrationSample> samples,
            List<string> warnings,
            int ignored)
        {
            double stepSquared = series.TimeStepSeconds * series.TimeStepSeconds;
            var pulls = new List<double>(samples.Count);
            var stiffnesses = new List<double>(samples.Count);
            var momentums = new List<double>(samples.Count);
            var dTerms = new List<double>(samples.Count);
            var betas = new List<double>(samples.Count);
            var pullStiffnessProducts = new List<double>(samples.Count);

            foreach (PhysBoneCalibrationSample sample in samples)
            {
                double a = sample.Fit.A.Value;
                double b = sample.Fit.B.Value;
                pulls.Add(sample.Key.Pull);
                stiffnesses.Add(sample.Key.Stiffness);
                momentums.Add(sample.Key.SpringOrMomentum);
                dTerms.Add((1d + b - a) / stepSquared);
                betas.Add(b);
                pullStiffnessProducts.Add(sample.Key.Pull * sample.Key.Stiffness);
            }

            double pullEnergy;
            if (!TryEnergy(pulls, out pullEnergy) || pullEnergy <= 1e-24d)
            {
                return PhysBoneApproximationCalibrationResult.Failed(
                    PhysBoneResponseFailure.RankDeficientApproximationCalibration,
                    "A positive pull sample is required to calibrate kPull.");
            }

            double productEnergy;
            if (!TryEnergy(pullStiffnessProducts, out productEnergy))
            {
                return PhysBoneApproximationCalibrationResult.Failed(
                    PhysBoneResponseFailure.InvalidCalibrationSample,
                    "A pull or stiffness value is non-finite.");
            }

            double kPull;
            double cKeep;
            if (productEnergy > 1e-24d)
            {
                double gamma;
                if (!TrySolveTwoParameter(pulls, pullStiffnessProducts, dTerms,
                        out kPull, out gamma))
                {
                    return PhysBoneApproximationCalibrationResult.Failed(
                        PhysBoneResponseFailure.RankDeficientApproximationCalibration,
                        "The pull and stiffness samples are collinear; kPull and cKeep " +
                        "cannot be separated.");
                }
                if (kPull <= ParameterTolerance)
                {
                    return PhysBoneApproximationCalibrationResult.Failed(
                        PhysBoneResponseFailure.InconsistentApproximationCalibration,
                        "The pull response is zero; the 1.1 keep branch is unidentifiable.");
                }
                cKeep = -gamma / kPull;
            }
            else
            {
                if (!TryFitThroughOrigin(pulls, dTerms, out kPull))
                {
                    return PhysBoneApproximationCalibrationResult.Failed(
                        PhysBoneResponseFailure.RankDeficientApproximationCalibration,
                        "A positive pull sample is required to calibrate kPull.");
                }
                cKeep = 0d;
                warnings.Add("No stiffness variation was present; cKeep was fixed at zero.");
            }

            if (kPull < -ParameterTolerance)
            {
                return PhysBoneApproximationCalibrationResult.Failed(
                    PhysBoneResponseFailure.InconsistentApproximationCalibration,
                    "The measured response implies a negative kPull.");
            }
            kPull = Math.Max(0d, kPull);
            if (cKeep < -ParameterTolerance || cKeep > 1d + ParameterTolerance)
            {
                return PhysBoneApproximationCalibrationResult.Failed(
                    PhysBoneResponseFailure.InconsistentApproximationCalibration,
                    "The measured stiffness response implies a keep fraction outside [0, 1].");
            }
            cKeep = PhysBoneResponseMath.Clamp(cKeep, 0d, 1d);

            var effectiveMomentum = new List<double>(samples.Count);
            for (int index = 0; index < samples.Count; index++)
            {
                double keepMultiplier = 1d - cKeep * stiffnesses[index];
                if (keepMultiplier < -ParameterTolerance ||
                    keepMultiplier > 1d + ParameterTolerance)
                {
                    return PhysBoneApproximationCalibrationResult.Failed(
                        PhysBoneResponseFailure.InconsistentApproximationCalibration,
                        "The calibrated keep fraction produces an invalid per-sample " +
                        "keep multiplier.");
                }
                effectiveMomentum.Add(Math.Max(0d, keepMultiplier) * momentums[index]);
            }

            double momentumSlope;
            if (!TryFitThroughOrigin(effectiveMomentum, betas, out momentumSlope))
            {
                return PhysBoneApproximationCalibrationResult.Failed(
                    PhysBoneResponseFailure.RankDeficientApproximationCalibration,
                    "A positive momentum sample with a non-zero keep multiplier is required " +
                    "to calibrate bMomentum.");
            }
            if (momentumSlope < -ParameterTolerance)
            {
                return PhysBoneApproximationCalibrationResult.Failed(
                    PhysBoneResponseFailure.InconsistentApproximationCalibration,
                    "The measured response implies a negative momentum coefficient.");
            }
            momentumSlope = Math.Max(0d, momentumSlope);

            PhysBoneApproximationModel model = CreateScopedModel(series, samples,
                kPull, 0d, momentumSlope, 0d, cKeep, 0d, 0d);
            return PhysBoneApproximationCalibrationResult.Succeeded(model, samples, ignored,
                warnings);
        }

        private static PhysBoneApproximationModel CreateScopedModel(
            PhysBoneSettingsKey series, IReadOnlyList<PhysBoneCalibrationSample> samples,
            double kPull, double bSpring, double bMomentum, double kStiff, double cKeep,
            double kGravity, double cGravity)
        {
            return new PhysBoneApproximationModel(series.Version, series.Integration,
                kPull, bSpring, bMomentum, kStiff, cKeep, kGravity, cGravity,
                series.TimeStepSeconds, series.SdkVersion,
                PhysBoneSettingRange.FromValues(samples.Select(item => item.Key.Pull)),
                PhysBoneSettingRange.FromValues(samples.Select(item =>
                    item.Key.SpringOrMomentum)),
                PhysBoneSettingRange.FromValues(samples.Select(item => item.Key.Stiffness)),
                PhysBoneSettingRange.FromValues(samples.Select(item => item.Key.Gravity)),
                PhysBoneSettingRange.FromValues(samples.Select(item =>
                    item.Key.GravityFalloff)),
                PhysBoneSettingRange.FromValues(samples.Select(item => item.Key.Immobile)),
                series.ImmobileType, false);
        }

        private static bool SameSeries(PhysBoneSettingsKey left, PhysBoneSettingsKey right)
        {
            return string.Equals(left.SdkVersion, right.SdkVersion, StringComparison.Ordinal) &&
                   left.Version == right.Version &&
                   left.Integration == right.Integration &&
                   left.ImmobileType == right.ImmobileType &&
                   PhysBoneResponseMath.NearlyEqual(left.TimeStepSeconds,
                        right.TimeStepSeconds, PhysBoneSettingsKey.TimeStepRelativeTolerance);
        }

        private static bool TryFitThroughOrigin(IReadOnlyList<double> inputs,
            IReadOnlyList<double> outputs, out double slope)
        {
            slope = 0d;
            double numerator = 0d;
            double denominator = 0d;
            for (int index = 0; index < inputs.Count; index++)
            {
                if (!PhysBoneResponseMath.IsFinite(inputs[index]) ||
                    !PhysBoneResponseMath.IsFinite(outputs[index]))
                    return false;
                numerator += inputs[index] * outputs[index];
                denominator += inputs[index] * inputs[index];
            }
            if (!PhysBoneResponseMath.IsFinite(denominator) || denominator <= 1e-24d)
                return false;
            slope = numerator / denominator;
            return PhysBoneResponseMath.IsFinite(slope);
        }

        private static bool TrySolveTwoParameter(IReadOnlyList<double> firstInputs,
            IReadOnlyList<double> secondInputs, IReadOnlyList<double> outputs,
            out double firstCoefficient, out double secondCoefficient)
        {
            firstCoefficient = 0d;
            secondCoefficient = 0d;
            double s11 = 0d;
            double s12 = 0d;
            double s22 = 0d;
            double t1 = 0d;
            double t2 = 0d;
            for (int index = 0; index < firstInputs.Count; index++)
            {
                double first = firstInputs[index];
                double second = secondInputs[index];
                double output = outputs[index];
                if (!PhysBoneResponseMath.IsFinite(first) ||
                    !PhysBoneResponseMath.IsFinite(second) ||
                    !PhysBoneResponseMath.IsFinite(output))
                    return false;
                s11 += first * first;
                s12 += first * second;
                s22 += second * second;
                t1 += first * output;
                t2 += second * output;
            }

            double scale = s11 * s22;
            if (!PhysBoneResponseMath.IsFinite(scale) || scale <= 1e-24d) return false;
            double determinant = s11 * s22 - s12 * s12;
            if (Math.Abs(determinant) <= 1e-12d * scale) return false;
            firstCoefficient = (t1 * s22 - t2 * s12) / determinant;
            secondCoefficient = (s11 * t2 - s12 * t1) / determinant;
            return PhysBoneResponseMath.IsFinite(firstCoefficient) &&
                   PhysBoneResponseMath.IsFinite(secondCoefficient);
        }

        private static bool TryEnergy(IReadOnlyList<double> values, out double energy)
        {
            energy = 0d;
            for (int index = 0; index < values.Count; index++)
            {
                if (!PhysBoneResponseMath.IsFinite(values[index])) return false;
                energy += values[index] * values[index];
            }
            return PhysBoneResponseMath.IsFinite(energy);
        }
    }

    internal static class PhysBoneResponseModel
    {
        internal const int TableSchemaVersion = 1;
        internal const double HighConfidenceResidualToPeak = 0.02d;
        internal const double HighConfidenceConditionNumber = 100d;
        internal const double MediumConfidenceResidualToPeak = 0.05d;
        internal const double MediumConfidenceConditionNumber = 300d;

        internal static string VersionToken(PhysBoneVersion version)
        {
            return version == PhysBoneVersion.V1_0 ? "1.0" : "1.1";
        }

        internal static PhysBoneResponseTable CreateTable(
            IEnumerable<PhysBoneCalibrationSample> samples)
        {
            return PhysBoneResponseTable.Create(samples);
        }

        internal static bool TryCreateTable(IEnumerable<PhysBoneCalibrationSample> samples,
            out PhysBoneResponseTable table,
            out PhysBoneResponseFailure failure,
            out string reason)
        {
            return PhysBoneResponseTable.TryCreate(samples, out table, out failure, out reason);
        }

        internal static PhysBoneResponseTable LoadTable(string path)
        {
            return PhysBoneResponseTable.Load(path);
        }

        internal static bool TryLoadTable(string path,
            out PhysBoneResponseTable table,
            out PhysBoneResponseFailure failure,
            out string reason)
        {
            return PhysBoneResponseTable.TryLoad(path, out table, out failure, out reason);
        }

        internal static PhysBoneApproximationCalibrationResult CalibrateApproximation(
            IReadOnlyList<PhysBoneCalibrationSample> samples)
        {
            return PhysBoneApproximationModel.Calibrate(samples);
        }
    }

    /// <summary>
    /// Shared path normalization policy for the response table reader/writer and sidecar reports.
    /// Windows device namespace paths (\\?\ and \\.\) are refused; normal local paths on any drive
    /// are allowed.
    /// </summary>
    internal static class PhysBoneResponseOutputPaths
    {
        private const string DeviceNamespace = @"\\?\";
        private const string LegacyDeviceNamespace = @"\\.\";

        internal static bool TryNormalize(string path, out string normalizedPath, out string reason)
        {
            normalizedPath = null;
            if (string.IsNullOrWhiteSpace(path))
            {
                reason = "an output path is required";
                return false;
            }
            if (path.StartsWith(DeviceNamespace, StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith(LegacyDeviceNamespace, StringComparison.OrdinalIgnoreCase))
            {
                reason = "Windows device namespace output paths are not allowed";
                return false;
            }

            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(path);
            }
            catch (Exception error) when (error is ArgumentException || error is NotSupportedException ||
                                          error is PathTooLongException || error is System.Security.SecurityException)
            {
                reason = "the output path is invalid: " + error.Message;
                return false;
            }

            normalizedPath = fullPath;
            reason = null;
            return true;
        }
    }
}
