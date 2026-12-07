using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using AvatarTransmute.ThirdParty.Newtonsoft.Json;
using AvatarTransmute.ThirdParty.Newtonsoft.Json.Linq;

namespace AvatarTransmute.Vrm
{
    /// <summary>
    /// Scene-independent tools for converting captured segment poses to tangent angles and fitting
    /// the shared discrete model y[n+1] = A y[n] - B y[n-1].
    /// </summary>
    internal static class PhysBoneResponseIdentification
    {
        internal const double AcceptedResidualToPeak = 0.10d;
        internal const double AcceptedConditionNumber = 1000d;
        internal const double DefaultSettleBandRatio = 0.02d;
        internal const double RepeatedRootSigmaMultiplier = 3d;
        internal const double DiscriminantRelativeFloor = 1e-12d;
        private const double RankTolerance = 1e-12d;
        private const double UniformStepRelativeTolerance = 1e-3d;
        private const double AnisotropyAbsoluteTolerance = 0.03d;

        internal readonly struct Vector3d
        {
            internal readonly double X;
            internal readonly double Y;
            internal readonly double Z;

            internal Vector3d(double x, double y, double z)
            {
                X = x;
                Y = y;
                Z = z;
            }

            internal double Magnitude => Math.Sqrt(X * X + Y * Y + Z * Z);
            internal double SqrMagnitude => X * X + Y * Y + Z * Z;

            internal bool TryNormalized(out Vector3d normalized)
            {
                double magnitude = Magnitude;
                if (!Finite(magnitude) || magnitude <= 1e-15d)
                {
                    normalized = default;
                    return false;
                }

                normalized = this / magnitude;
                return true;
            }

            internal static double Dot(Vector3d left, Vector3d right) =>
                left.X * right.X + left.Y * right.Y + left.Z * right.Z;

            internal static Vector3d Cross(Vector3d left, Vector3d right) => new Vector3d(
                left.Y * right.Z - left.Z * right.Y,
                left.Z * right.X - left.X * right.Z,
                left.X * right.Y - left.Y * right.X);

            public static Vector3d operator +(Vector3d left, Vector3d right) =>
                new Vector3d(left.X + right.X, left.Y + right.Y, left.Z + right.Z);

            public static Vector3d operator -(Vector3d left, Vector3d right) =>
                new Vector3d(left.X - right.X, left.Y - right.Y, left.Z - right.Z);

            public static Vector3d operator *(Vector3d value, double scale) =>
                new Vector3d(value.X * scale, value.Y * scale, value.Z * scale);

            public static Vector3d operator /(Vector3d value, double scale) =>
                new Vector3d(value.X / scale, value.Y / scale, value.Z / scale);
        }

        internal readonly struct PoseSample
        {
            internal readonly double TimeSeconds;
            internal readonly Vector3d HeadPosition;
            internal readonly Vector3d TipPosition;

            internal PoseSample(double timeSeconds, Vector3d headPosition, Vector3d tipPosition)
            {
                TimeSeconds = timeSeconds;
                HeadPosition = headPosition;
                TipPosition = tipPosition;
            }
        }

        internal readonly struct TangentSample
        {
            internal readonly double TimeSeconds;
            internal readonly double X;
            internal readonly double Y;

            internal TangentSample(double timeSeconds, double x, double y)
            {
                TimeSeconds = timeSeconds;
                X = x;
                Y = y;
            }

            internal double Magnitude => Math.Sqrt(X * X + Y * Y);
        }

        internal sealed class TangentSeries
        {
            internal bool IsValid { get; private set; }
            internal string FailureReason { get; private set; }
            internal IReadOnlyList<TangentSample> Samples { get; private set; }
            internal Vector3d RestDirection { get; private set; }
            internal Vector3d BasisX { get; private set; }
            internal Vector3d BasisY { get; private set; }
            internal double RestAngularSpreadRadians { get; private set; }
            internal bool RestDirectionStable { get; private set; }

            internal TangentSeries(bool isValid, string failureReason, IReadOnlyList<TangentSample> samples,
                Vector3d restDirection, Vector3d basisX, Vector3d basisY, double restAngularSpreadRadians,
                bool restDirectionStable)
            {
                IsValid = isValid;
                FailureReason = failureReason;
                Samples = samples ?? Array.Empty<TangentSample>();
                RestDirection = restDirection;
                BasisX = basisX;
                BasisY = basisY;
                RestAngularSpreadRadians = restAngularSpreadRadians;
                RestDirectionStable = restDirectionStable;
            }
        }

        internal sealed class Trial
        {
            internal IReadOnlyList<TangentSample> Samples { get; private set; }
            internal double InputEndTimeSeconds { get; private set; }
            internal double NoiseFloorRadians { get; private set; }
            internal string TrialId { get; private set; }

            internal Trial(string trialId, IReadOnlyList<TangentSample> samples,
                double inputEndTimeSeconds, double noiseFloorRadians = 0d)
            {
                TrialId = trialId ?? string.Empty;
                Samples = samples ?? Array.Empty<TangentSample>();
                InputEndTimeSeconds = inputEndTimeSeconds;
                NoiseFloorRadians = noiseFloorRadians;
            }
        }

        /// <summary>One chain segment's head/tip poses from a captured trial.</summary>
        internal sealed class CaptureSegmentSeries
        {
            internal string CaseId { get; }
            internal int SegmentIndex { get; }
            internal IReadOnlyList<PoseSample> Poses { get; }

            internal CaptureSegmentSeries(string caseId, int segmentIndex, IReadOnlyList<PoseSample> poses)
            {
                CaseId = caseId ?? string.Empty;
                SegmentIndex = segmentIndex;
                Poses = poses ?? Array.Empty<PoseSample>();
            }
        }

        /// <summary>Trial metadata plus the pose series read from either capture schema.</summary>
        internal sealed class CaptureTrialData
        {
            internal string TrialId { get; }
            internal string ConditionId { get; }
            internal int RepeatIndex { get; }
            internal double InputEndTimeSeconds { get; }
            internal IReadOnlyList<double> TimeSeconds { get; }
            internal IReadOnlyList<double> DeltaTimeSeconds { get; }
            internal IReadOnlyList<CaptureSegmentSeries> Segments { get; }

            internal CaptureTrialData(string trialId, string conditionId, int repeatIndex,
                double inputEndTimeSeconds, IReadOnlyList<double> timeSeconds,
                IReadOnlyList<double> deltaTimeSeconds, IReadOnlyList<CaptureSegmentSeries> segments)
            {
                TrialId = trialId ?? string.Empty;
                ConditionId = conditionId ?? string.Empty;
                RepeatIndex = repeatIndex;
                InputEndTimeSeconds = inputEndTimeSeconds;
                TimeSeconds = timeSeconds ?? Array.Empty<double>();
                DeltaTimeSeconds = deltaTimeSeconds ?? Array.Empty<double>();
                Segments = segments ?? Array.Empty<CaptureSegmentSeries>();
            }
        }

        /// <summary>
        /// Capture document data shared by the schema-1.x and schema-2.0 readers so the
        /// identification side and tests read both formats through the same entry point.
        /// </summary>
        internal sealed class CaptureDocumentData
        {
            internal string SchemaVersion { get; }
            internal string Status { get; }
            internal string SdkPackageVersion { get; }
            internal string StartedUtc { get; }
            internal string FinishedUtc { get; }
            internal IReadOnlyList<string> CaseIds { get; }
            internal IReadOnlyList<CaptureTrialData> Trials { get; }

            internal CaptureDocumentData(string schemaVersion, string status, string sdkPackageVersion,
                string startedUtc, string finishedUtc, IReadOnlyList<string> caseIds,
                IReadOnlyList<CaptureTrialData> trials)
            {
                SchemaVersion = schemaVersion ?? string.Empty;
                Status = status ?? string.Empty;
                SdkPackageVersion = sdkPackageVersion ?? string.Empty;
                StartedUtc = startedUtc ?? string.Empty;
                FinishedUtc = finishedUtc ?? string.Empty;
                CaseIds = caseIds ?? Array.Empty<string>();
                Trials = trials ?? Array.Empty<CaptureTrialData>();
            }
        }

        /// <summary>Reads a PhysBone response capture JSON document of schema 1.0/1.1 or 2.0.</summary>
        internal static CaptureDocumentData ReadCaptureDocument(string json)
        {
            if (json == null) throw new ArgumentNullException(nameof(json));
            using (var textReader = new StringReader(json))
            using (var jsonReader = new JsonTextReader(textReader))
            {
                jsonReader.DateParseHandling = DateParseHandling.None;
                JObject root;
                try
                {
                    root = JObject.Load(jsonReader);
                }
                catch (JsonException error)
                {
                    throw new FormatException("The capture document is not valid JSON: " + error.Message, error);
                }
                return ReadCaptureDocument(root);
            }
        }

        internal static CaptureDocumentData ReadCaptureDocument(JObject root)
        {
            if (root == null) throw new ArgumentNullException(nameof(root));
            JToken schemaToken = root["schemaVersion"];
            double schema = ParseSchemaVersion(schemaToken);
            string schemaText = SchemaVersionText(schemaToken, schema);
            if (schema >= 2d && schema < 3d) return ReadCompactCaptureDocument(root, schemaText);
            if (schema >= 1d && schema < 2d) return ReadLegacyCaptureDocument(root, schemaText);
            throw new FormatException("Unsupported PhysBone response capture schemaVersion: " + schemaText);
        }

        private static double ParseSchemaVersion(JToken token)
        {
            if (token == null)
                throw new FormatException("The capture document has no schemaVersion.");
            if (token.Type == JTokenType.String)
            {
                if (double.TryParse((string)token, NumberStyles.Float, CultureInfo.InvariantCulture,
                        out double parsed))
                    return parsed;
            }
            else if (token.Type == JTokenType.Float || token.Type == JTokenType.Integer)
            {
                return token.Value<double>();
            }
            throw new FormatException("Invalid capture schemaVersion: " + token);
        }

        private static string SchemaVersionText(JToken token, double version)
        {
            if (token != null && token.Type == JTokenType.String) return (string)token;
            return version.ToString("0.0", CultureInfo.InvariantCulture);
        }

        private static CaptureDocumentData ReadLegacyCaptureDocument(JObject root, string schemaText)
        {
            var trials = new List<CaptureTrialData>();
            if (root["trials"] is JArray trialArray)
            {
                foreach (JToken trialToken in trialArray)
                {
                    if (!(trialToken is JObject trial)) continue;
                    var timeSeconds = new List<double>();
                    var deltaTimeSeconds = new List<double>();
                    var builders = new Dictionary<string, SegmentBuilder>(StringComparer.Ordinal);
                    var orderedBuilders = new List<SegmentBuilder>();
                    if (trial["samples"] is JArray samples)
                    {
                        foreach (JToken sampleToken in samples)
                        {
                            if (!(sampleToken is JObject sample)) continue;
                            double time = ReadDouble(sample["trialTimeSeconds"]);
                            timeSeconds.Add(time);
                            deltaTimeSeconds.Add(ReadDouble(sample["deltaTimeSeconds"]));
                            if (!(sample["segments"] is JArray segments)) continue;
                            foreach (JToken segmentToken in segments)
                            {
                                if (!(segmentToken is JObject segment)) continue;
                                string caseId = ReadString(segment["caseId"]);
                                int segmentIndex = ReadInteger(segment["segmentIndex"]);
                                SegmentBuilder builder = GetSegmentBuilder(builders, orderedBuilders,
                                    caseId, segmentIndex);
                                builder.Poses.Add(new PoseSample(time,
                                    ReadVector3(segment["headPosition"]),
                                    ReadVector3(segment["tipPosition"])));
                            }
                        }
                    }
                    trials.Add(new CaptureTrialData(
                        ReadString(trial["trialId"]),
                        ReadString(trial["conditionId"]),
                        ReadInteger(trial["repeatIndex"]),
                        ReadDouble(trial["inputEndTimeSeconds"]),
                        timeSeconds,
                        deltaTimeSeconds,
                        BuildSegmentSeries(orderedBuilders)));
                }
            }
            return new CaptureDocumentData(schemaText, ReadString(root["status"]),
                ReadString(root["sdkPackageVersion"]), ReadString(root["startedUtc"]),
                ReadString(root["finishedUtc"]), ReadCaseIds(root), trials);
        }

        private static CaptureDocumentData ReadCompactCaptureDocument(JObject root, string schemaText)
        {
            var trials = new List<CaptureTrialData>();
            if (root["trials"] is JArray trialArray)
            {
                foreach (JToken trialToken in trialArray)
                {
                    if (!(trialToken is JObject trial)) continue;
                    JObject samples = trial["samples"] as JObject;
                    double[] timeSeconds = samples != null
                        ? ReadDoubleArray(samples["timeSeconds"], "timeSeconds")
                        : Array.Empty<double>();
                    double[] deltaTimeSeconds = samples != null
                        ? ReadDoubleArray(samples["deltaTimeSeconds"], "deltaTimeSeconds")
                        : Array.Empty<double>();
                    if (timeSeconds == null) timeSeconds = Array.Empty<double>();
                    if (deltaTimeSeconds == null) deltaTimeSeconds = Array.Empty<double>();
                    if (timeSeconds.Length != deltaTimeSeconds.Length)
                        throw new FormatException("The capture samples deltaTimeSeconds array length (" +
                                                  deltaTimeSeconds.Length +
                                                  ") does not match the timeSeconds array length (" +
                                                  timeSeconds.Length + ").");

                    var segments = new List<CaptureSegmentSeries>();
                    if (samples?["segments"] is JArray segmentArray)
                    {
                        foreach (JToken segmentToken in segmentArray)
                        {
                            if (!(segmentToken is JObject segment)) continue;
                            string caseId = ReadString(segment["caseId"]);
                            int segmentIndex = ReadInteger(segment["segmentIndex"]);
                            double[] headPosition = ReadDoubleArray(segment["headPosition"], "headPosition");
                            double[] tipPosition = ReadDoubleArray(segment["tipPosition"], "tipPosition");
                            if (timeSeconds.Length == 0)
                            {
                                headPosition ??= Array.Empty<double>();
                                tipPosition ??= Array.Empty<double>();
                            }
                            if (headPosition == null || tipPosition == null)
                                throw new FormatException("Capture segment " + caseId + "/" + segmentIndex +
                                                          " has no headPosition or tipPosition array.");
                            if (headPosition.Length != timeSeconds.Length * 3 ||
                                tipPosition.Length != timeSeconds.Length * 3)
                                throw new FormatException("Capture segment " + caseId + "/" + segmentIndex +
                                                          " position arrays do not match the time array length.");
                            ValidateComponentArray(segment["headRotation"], timeSeconds.Length, 4,
                                "headRotation", caseId, segmentIndex);
                            ValidateComponentArray(segment["tipRotation"], timeSeconds.Length, 4,
                                "tipRotation", caseId, segmentIndex);

                            var poses = new PoseSample[timeSeconds.Length];
                            for (int i = 0; i < poses.Length; i++)
                            {
                                poses[i] = new PoseSample(timeSeconds[i],
                                    new Vector3d(headPosition[i * 3], headPosition[i * 3 + 1],
                                        headPosition[i * 3 + 2]),
                                    new Vector3d(tipPosition[i * 3], tipPosition[i * 3 + 1],
                                        tipPosition[i * 3 + 2]));
                            }
                            segments.Add(new CaptureSegmentSeries(caseId, segmentIndex, poses));
                        }
                    }

                    trials.Add(new CaptureTrialData(
                        ReadString(trial["trialId"]),
                        ReadString(trial["conditionId"]),
                        ReadInteger(trial["repeatIndex"]),
                        ReadDouble(trial["inputEndTimeSeconds"]),
                        timeSeconds,
                        deltaTimeSeconds,
                        segments));
                }
            }
            return new CaptureDocumentData(schemaText, ReadString(root["status"]),
                ReadString(root["sdkPackageVersion"]), ReadString(root["startedUtc"]),
                ReadString(root["finishedUtc"]), ReadCaseIds(root), trials);
        }

        private sealed class SegmentBuilder
        {
            internal string CaseId;
            internal int SegmentIndex;
            internal readonly List<PoseSample> Poses = new List<PoseSample>();
        }

        private static SegmentBuilder GetSegmentBuilder(Dictionary<string, SegmentBuilder> builders,
            List<SegmentBuilder> ordered, string caseId, int segmentIndex)
        {
            string key = (caseId ?? string.Empty) + "\u0001" + segmentIndex.ToString(CultureInfo.InvariantCulture);
            if (builders.TryGetValue(key, out SegmentBuilder builder)) return builder;
            builder = new SegmentBuilder { CaseId = caseId ?? string.Empty, SegmentIndex = segmentIndex };
            builders.Add(key, builder);
            ordered.Add(builder);
            return builder;
        }

        private static IReadOnlyList<CaptureSegmentSeries> BuildSegmentSeries(List<SegmentBuilder> builders)
        {
            var series = new CaptureSegmentSeries[builders.Count];
            for (int i = 0; i < builders.Count; i++)
                series[i] = new CaptureSegmentSeries(builders[i].CaseId, builders[i].SegmentIndex,
                    builders[i].Poses);
            return series;
        }

        private static IReadOnlyList<string> ReadCaseIds(JObject root)
        {
            var caseIds = new List<string>();
            if (root["cases"] is JArray cases)
            {
                foreach (JToken token in cases)
                {
                    if (!(token is JObject captureCase)) continue;
                    string caseId = ReadString(captureCase["caseId"]);
                    if (!string.IsNullOrEmpty(caseId) && !caseIds.Contains(caseId)) caseIds.Add(caseId);
                }
            }
            return caseIds;
        }

        private static double[] ReadDoubleArray(JToken token, string name)
        {
            if (token == null || token.Type == JTokenType.Null) return null;
            if (!(token is JArray array))
                throw new FormatException("The capture " + name + " value must be a numeric array.");
            var values = new double[array.Count];
            for (int i = 0; i < array.Count; i++) values[i] = ReadDouble(array[i]);
            return values;
        }

        private static void ValidateComponentArray(JToken token, int sampleCount, int components, string name,
            string caseId, int segmentIndex)
        {
            double[] values = ReadDoubleArray(token, name);
            if (values == null)
            {
                if (sampleCount == 0) return;
                throw new FormatException("Capture segment " + caseId + "/" + segmentIndex + " has no " + name +
                                          " array.");
            }
            if (values.Length != sampleCount * components)
                throw new FormatException("Capture segment " + caseId + "/" + segmentIndex + " " + name +
                                          " array does not match the time array length.");
        }

        private static Vector3d ReadVector3(JToken token)
        {
            if (!(token is JObject vector))
                return new Vector3d(double.NaN, double.NaN, double.NaN);
            return new Vector3d(ReadDouble(vector["x"]), ReadDouble(vector["y"]), ReadDouble(vector["z"]));
        }

        private static string ReadString(JToken token)
        {
            if (token == null || token.Type == JTokenType.Null) return string.Empty;
            if (token.Type == JTokenType.String) return (string)token;
            return token.ToString();
        }

        private static int ReadInteger(JToken token)
        {
            if (token == null || token.Type == JTokenType.Null) return 0;
            if (token.Type == JTokenType.Integer) return token.Value<int>();
            if (token.Type == JTokenType.Float) return (int)token.Value<double>();
            if (token.Type == JTokenType.String &&
                int.TryParse((string)token, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
                return parsed;
            return 0;
        }

        private static double ReadDouble(JToken token)
        {
            if (token == null || token.Type == JTokenType.Null) return double.NaN;
            if (token.Type == JTokenType.Float || token.Type == JTokenType.Integer) return token.Value<double>();
            if (token.Type == JTokenType.String)
            {
                string text = (string)token;
                if (string.Equals(text, "NaN", StringComparison.OrdinalIgnoreCase)) return double.NaN;
                if (string.Equals(text, "Infinity", StringComparison.OrdinalIgnoreCase)) return double.PositiveInfinity;
                if (string.Equals(text, "-Infinity", StringComparison.OrdinalIgnoreCase)) return double.NegativeInfinity;
                if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed))
                    return parsed;
            }
            return double.NaN;
        }

        internal enum PoleClassification
        {
            Indeterminate,
            Real,
            ComplexConjugate,
            RepeatedReal
        }

        internal readonly struct Pole
        {
            internal readonly double Real;
            internal readonly double Imaginary;
            internal readonly double Magnitude;
            internal readonly double AngleRadians;

            internal Pole(double real, double imaginary)
            {
                Real = real;
                Imaginary = imaginary;
                Magnitude = Math.Sqrt(real * real + imaginary * imaginary);
                AngleRadians = Math.Atan2(imaginary, real);
            }
        }

        internal readonly struct PolePair
        {
            internal readonly Pole First;
            internal readonly Pole Second;
            internal readonly PoleClassification Classification;
            internal readonly PoleClassification NumericClassification;
            internal readonly bool IsStable;
            internal readonly double Discriminant;
            internal readonly double DiscriminantStdDev;

            internal PolePair(Pole first, Pole second, PoleClassification classification,
                PoleClassification numericClassification, double discriminant, double discriminantStdDev)
            {
                First = first;
                Second = second;
                Classification = classification;
                NumericClassification = numericClassification;
                IsStable = first.Magnitude < 1d && second.Magnitude < 1d;
                Discriminant = discriminant;
                DiscriminantStdDev = discriminantStdDev;
            }
        }

        internal sealed class AxisFit
        {
            internal bool IsIdentified { get; private set; }
            internal string FailureReason { get; private set; }
            internal double? A { get; private set; }
            internal double? B { get; private set; }
            internal double? ConditionNumber { get; private set; }
            internal double? ResidualRms { get; private set; }
            internal double? ResidualToPeakRatio { get; private set; }

            internal AxisFit(bool isIdentified, string failureReason, double? a, double? b,
                double? conditionNumber, double? residualRms, double? residualToPeakRatio)
            {
                IsIdentified = isIdentified;
                FailureReason = failureReason;
                A = a;
                B = b;
                ConditionNumber = conditionNumber;
                ResidualRms = residualRms;
                ResidualToPeakRatio = residualToPeakRatio;
            }
        }

        internal sealed class FitResult
        {
            internal bool IsIdentified { get; private set; }
            internal bool Adopted { get; private set; }
            internal string FailureReason { get; private set; }
            internal IReadOnlyList<string> UncertaintyReasons { get; private set; }
            internal double? A { get; private set; }
            internal double? B { get; private set; }
            internal double? TimeStepSeconds { get; private set; }
            internal double? ConditionNumber { get; private set; }
            internal double? ResidualRms { get; private set; }
            internal double? PeakMagnitude { get; private set; }
            internal double? ResidualToPeakRatio { get; private set; }
            internal double? SettlingTimeSeconds { get; private set; }
            internal bool SettledWithinWindow { get; private set; }
            internal double? SettleBandRadians { get; private set; }
            internal int OvershootCount { get; private set; }
            internal double? PeakTimeSeconds { get; private set; }
            internal bool AnisotropyDetected { get; private set; }
            internal PolePair? Poles { get; private set; }
            internal AxisFit AxisXFit { get; private set; }
            internal AxisFit AxisYFit { get; private set; }

            internal FitResult(bool isIdentified, bool adopted, string failureReason,
                IReadOnlyList<string> uncertaintyReasons, double? a, double? b, double? timeStepSeconds,
                double? conditionNumber, double? residualRms, double? peakMagnitude,
                double? residualToPeakRatio, double? settlingTimeSeconds, bool settledWithinWindow,
                double? settleBandRadians, int overshootCount, double? peakTimeSeconds,
                bool anisotropyDetected, PolePair? poles, AxisFit axisXFit, AxisFit axisYFit)
            {
                IsIdentified = isIdentified;
                Adopted = adopted;
                FailureReason = failureReason;
                UncertaintyReasons = uncertaintyReasons ?? Array.Empty<string>();
                A = a;
                B = b;
                TimeStepSeconds = timeStepSeconds;
                ConditionNumber = conditionNumber;
                ResidualRms = residualRms;
                PeakMagnitude = peakMagnitude;
                ResidualToPeakRatio = residualToPeakRatio;
                SettlingTimeSeconds = settlingTimeSeconds;
                SettledWithinWindow = settledWithinWindow;
                SettleBandRadians = settleBandRadians;
                OvershootCount = overshootCount;
                PeakTimeSeconds = peakTimeSeconds;
                AnisotropyDetected = anisotropyDetected;
                Poles = poles;
                AxisXFit = axisXFit;
                AxisYFit = axisYFit;
            }

            internal double? PoleDiscriminant => Poles?.Discriminant;
            internal double? PoleDiscriminantStdDev => Poles?.DiscriminantStdDev;
        }

        private readonly struct RegressionRow
        {
            internal readonly double Current;
            internal readonly double Previous;
            internal readonly double Next;

            internal RegressionRow(double current, double previous, double next)
            {
                Current = current;
                Previous = previous;
                Next = next;
            }
        }

        private sealed class LeastSquaresResult
        {
            internal bool IsValid;
            internal string FailureReason;
            internal double A;
            internal double B;
            internal double ConditionNumber;
            internal double ResidualRms;
            internal double DiscriminantStdDev;
        }

        /// <summary>
        /// Converts head/tip positions into two signed tangent-angle components around the averaged
        /// direction in the final rest window. The fit stays in radians and is independent of Unity.
        /// </summary>
        internal static TangentSeries ToTangentAngles(IReadOnlyList<PoseSample> poses,
            double restWindowSeconds, double stableSpreadLimitRadians = 0.01d)
        {
            if (poses == null || poses.Count < 3)
                return InvalidTangent("At least three head/tip pose samples are required.");
            if (!Finite(restWindowSeconds) || restWindowSeconds <= 0d)
                return InvalidTangent("The final rest window must be a finite positive duration.");
            if (!Finite(stableSpreadLimitRadians) || stableSpreadLimitRadians < 0d)
                return InvalidTangent("The rest-direction spread limit must be finite and non-negative.");

            double previousTime = double.NegativeInfinity;
            for (int i = 0; i < poses.Count; i++)
            {
                PoseSample pose = poses[i];
                if (!Finite(pose.TimeSeconds) || pose.TimeSeconds <= previousTime ||
                    !Finite(pose.HeadPosition.X) || !Finite(pose.HeadPosition.Y) || !Finite(pose.HeadPosition.Z) ||
                    !Finite(pose.TipPosition.X) || !Finite(pose.TipPosition.Y) || !Finite(pose.TipPosition.Z))
                    return InvalidTangent("Pose timestamps must increase and all positions must be finite.");
                previousTime = pose.TimeSeconds;
            }

            double restStart = poses[poses.Count - 1].TimeSeconds - restWindowSeconds;
            var restDirections = new List<Vector3d>();
            for (int i = 0; i < poses.Count; i++)
            {
                if (poses[i].TimeSeconds < restStart) continue;
                Vector3d direction = poses[i].TipPosition - poses[i].HeadPosition;
                if (!direction.TryNormalized(out direction))
                    return InvalidTangent("A head-to-tip segment has zero or non-finite length in the rest window.");
                restDirections.Add(direction);
            }
            if (restDirections.Count < 2)
                return InvalidTangent("The final rest window contains fewer than two pose samples.");

            Vector3d restSum = default;
            for (int i = 0; i < restDirections.Count; i++) restSum += restDirections[i];
            if (!restSum.TryNormalized(out Vector3d restDirection))
                return InvalidTangent("The final rest directions cancel and do not define a reference direction.");

            double restSpread = 0d;
            for (int i = 0; i < restDirections.Count; i++)
            {
                double dot = Clamp(Vector3d.Dot(restDirection, restDirections[i]), -1d, 1d);
                restSpread = Math.Max(restSpread, Math.Acos(dot));
            }

            Vector3d seed = Math.Abs(restDirection.Y) < 0.9d
                ? new Vector3d(0d, 1d, 0d)
                : new Vector3d(1d, 0d, 0d);
            if (!Vector3d.Cross(restDirection, seed).TryNormalized(out Vector3d basisX))
                return InvalidTangent("Could not construct the first tangent axis from the rest direction.");
            Vector3d basisY = Vector3d.Cross(restDirection, basisX);

            var output = new TangentSample[poses.Count];
            for (int i = 0; i < poses.Count; i++)
            {
                Vector3d direction = poses[i].TipPosition - poses[i].HeadPosition;
                if (!direction.TryNormalized(out direction))
                    return InvalidTangent("A head-to-tip segment has zero or non-finite length.");

                double dot = Clamp(Vector3d.Dot(restDirection, direction), -1d, 1d);
                Vector3d tangent = direction - restDirection * dot;
                double tangentMagnitude = tangent.Magnitude;
                double angle = Math.Atan2(tangentMagnitude, dot);
                double x = 0d, y = 0d;
                if (tangentMagnitude > 1e-14d)
                {
                    Vector3d tangentDirection = tangent / tangentMagnitude;
                    x = angle * Vector3d.Dot(tangentDirection, basisX);
                    y = angle * Vector3d.Dot(tangentDirection, basisY);
                }
                else if (dot < 0d)
                {
                    // At the antipode the tangent direction is not unique; choose the first basis
                    // axis deterministically instead of reporting a zero angle.
                    x = Math.PI;
                }
                output[i] = new TangentSample(poses[i].TimeSeconds, x, y);
            }

            return new TangentSeries(true, string.Empty, output, restDirection, basisX, basisY,
                restSpread, restSpread <= stableSpreadLimitRadians);
        }

        internal static PolePair FindPoles(double a, double b) => FindPoles(a, b, 0d);

        internal static PolePair FindPoles(double a, double b, double discriminantStdDev)
        {
            if (!Finite(a) || !Finite(b))
                throw new ArgumentOutOfRangeException(nameof(a), "A and B must be finite real coefficients.");
            if (!Finite(discriminantStdDev) || discriminantStdDev < 0d)
                throw new ArgumentOutOfRangeException(nameof(discriminantStdDev),
                    "The discriminant standard deviation must be finite and non-negative.");

            double discriminant = a * a - 4d * b;
            double numericalFloor = DiscriminantRelativeFloor *
                                    Math.Max(1d, Math.Max(a * a, Math.Abs(4d * b)));
            double sigma = Math.Max(discriminantStdDev, numericalFloor);
            Pole first;
            Pole second;
            PoleClassification numericClassification;
            if (discriminant > 0d)
            {
                numericClassification = PoleClassification.Real;
                double root = Math.Sqrt(discriminant);
                double stableRoot = 0.5d * (a + (a >= 0d ? root : -root));
                double otherRoot = stableRoot != 0d ? b / stableRoot : (a - root) * 0.5d;
                first = new Pole(stableRoot, 0d);
                second = new Pole(otherRoot, 0d);
            }
            else if (discriminant < 0d)
            {
                numericClassification = PoleClassification.ComplexConjugate;
                double imaginary = Math.Sqrt(-discriminant) * 0.5d;
                first = new Pole(a * 0.5d, imaginary);
                second = new Pole(a * 0.5d, -imaginary);
            }
            else
            {
                numericClassification = PoleClassification.RepeatedReal;
                first = new Pole(a * 0.5d, 0d);
                second = first;
            }

            // Statistical uncertainty in the discriminant describes whether the root type is
            // distinguishable. It must not replace the coefficient-derived numerical poles used
            // for the independent unit-circle stability check.
            PoleClassification statisticalClassification =
                Math.Abs(discriminant) <= RepeatedRootSigmaMultiplier * sigma
                    ? PoleClassification.Indeterminate
                    : numericClassification;
            return new PolePair(first, second, statisticalClassification, numericClassification,
                discriminant, sigma);
        }

        /// <summary>
        /// Fits one A/B pair to all post-input samples, stacking both tangent axes and all trials.
        /// A two-column modified Gram-Schmidt QR factorisation with re-orthogonalisation is used;
        /// no external numerical package or Unity scene API is involved.
        /// </summary>
        internal static FitResult Identify(IReadOnlyList<Trial> trials)
        {
            if (trials == null || trials.Count == 0)
                return Failed("NoTrials", "At least one trial is required.");

            string timingFailure;
            double step;
            if (!TryValidateTiming(trials, out step, out timingFailure))
                return Failed("InvalidTimeSeries", timingFailure);

            var rows = new List<RegressionRow>();
            var rowsX = new List<RegressionRow>();
            var rowsY = new List<RegressionRow>();
            double peak = 0d;
            double peakTime = 0d;
            double noiseFloor = 0d;
            bool hasPeak = false;

            for (int trialIndex = 0; trialIndex < trials.Count; trialIndex++)
            {
                Trial trial = trials[trialIndex];
                noiseFloor = Math.Max(noiseFloor, trial.NoiseFloorRadians);
                IReadOnlyList<TangentSample> samples = trial.Samples;
                for (int i = 0; i < samples.Count; i++)
                {
                    TangentSample sample = samples[i];
                    if (sample.TimeSeconds < trial.InputEndTimeSeconds) continue;
                    double magnitude = sample.Magnitude;
                    if (magnitude > peak)
                    {
                        peak = magnitude;
                        peakTime = sample.TimeSeconds - trial.InputEndTimeSeconds;
                        hasPeak = true;
                    }
                }

                if (!Finite(trial.NoiseFloorRadians) || trial.NoiseFloorRadians < 0d)
                    return Failed("InvalidNoiseFloor", "Every trial noise floor must be finite and non-negative.", step);

                int firstPostInputIndex = 0;
                while (firstPostInputIndex < samples.Count &&
                       samples[firstPostInputIndex].TimeSeconds + 1e-12d < trial.InputEndTimeSeconds)
                    firstPostInputIndex++;

                int lastSignalX = -1;
                int lastSignalY = -1;
                for (int i = firstPostInputIndex; i < samples.Count; i++)
                {
                    if (Math.Abs(samples[i].X) > trial.NoiseFloorRadians) lastSignalX = i;
                    if (Math.Abs(samples[i].Y) > trial.NoiseFloorRadians) lastSignalY = i;
                }

                int firstRegressionCurrentIndex = Math.Max(1, firstPostInputIndex + 1);
                for (int i = firstRegressionCurrentIndex; i < lastSignalX; i++)
                {
                    var xRow = new RegressionRow(samples[i].X, -samples[i - 1].X, samples[i + 1].X);
                    rowsX.Add(xRow);
                    rows.Add(xRow);
                }
                for (int i = firstRegressionCurrentIndex; i < lastSignalY; i++)
                {
                    var yRow = new RegressionRow(samples[i].Y, -samples[i - 1].Y, samples[i + 1].Y);
                    rowsY.Add(yRow);
                    rows.Add(yRow);
                }
            }

            if (!hasPeak || !Finite(peak) || peak <= Math.Max(noiseFloor, 1e-12d))
                return Failed("ResponseBelowNoiseFloor", "The post-input response peak is at or below the measured noise floor.", step);
            if (rows.Count < 4)
                return Failed("InsufficientPostInputSamples", "Fewer than four post-input axis equations are available.", step);

            LeastSquaresResult common = SolveQr(rows);
            AxisFit axisXFit = ToAxisFit(SolveQr(rowsX), peakAxis: PeakForAxis(trials, 0));
            AxisFit axisYFit = ToAxisFit(SolveQr(rowsY), peakAxis: PeakForAxis(trials, 1));
            if (!common.IsValid)
                return new FitResult(false, false, common.FailureReason, new[] { common.FailureReason },
                    null, null, step, common.ConditionNumber, null, peak, null, null, false,
                    Math.Max(peak * DefaultSettleBandRatio, noiseFloor), 0, peakTime, false, null,
                    axisXFit, axisYFit);

            double residualRatio = peak > 0d ? common.ResidualRms / peak : double.PositiveInfinity;
            PolePair poles = FindPoles(common.A, common.B, common.DiscriminantStdDev);
            bool anisotropy = AxesDiffer(axisXFit, axisYFit);
            double settleBand = Math.Max(peak * DefaultSettleBandRatio, noiseFloor);
            bool settled = TryGetSettlingTime(trials, settleBand, out double settlingTime);
            int overshoots = CountOvershoots(trials, noiseFloor);

            var reasons = new List<string>();
            if (common.ConditionNumber > AcceptedConditionNumber)
                reasons.Add("The design-matrix condition number exceeds 1000.");
            if (!Finite(residualRatio) || residualRatio > AcceptedResidualToPeak)
                reasons.Add("Residual RMS exceeds 10% of the post-input peak.");
            if (!axisXFit.IsIdentified || !axisYFit.IsIdentified)
                reasons.Add("Both tangent axes must be independently identified before adopting the two-axis model.");
            if (anisotropy)
                reasons.Add("The two tangent axes produce materially different A/B coefficients.");
            if (poles.Classification == PoleClassification.Indeterminate)
                reasons.Add("The discriminant uncertainty includes zero; root type is statistically indeterminate.");
            if (!settled)
                reasons.Add("The response did not remain inside the 2% / noise-floor band through the end of the observation window; settling time is censored.");
            if (!poles.IsStable)
                reasons.Add("At least one fitted pole is not strictly inside the unit circle.");

            bool adopted = common.ConditionNumber <= AcceptedConditionNumber &&
                           Finite(residualRatio) && residualRatio <= AcceptedResidualToPeak &&
                           axisXFit.IsIdentified && axisYFit.IsIdentified && !anisotropy && poles.IsStable;
            return new FitResult(true, adopted, adopted ? string.Empty : string.Join(" ", reasons), reasons,
                common.A, common.B, step, common.ConditionNumber, common.ResidualRms, peak,
                residualRatio, settled ? (double?)settlingTime : null, settled, settleBand,
                overshoots, peakTime, anisotropy, poles, axisXFit, axisYFit);
        }

        private static TangentSeries InvalidTangent(string reason) =>
            new TangentSeries(false, reason, Array.Empty<TangentSample>(), default, default, default,
                double.NaN, false);

        private static FitResult Failed(string code, string message, double? step = null) =>
            new FitResult(false, false, code + ": " + message, new[] { message }, null, null, step,
                null, null, null, null, null, false, null, 0, null, false, null,
                FailedAxis(message), FailedAxis(message));

        private static AxisFit FailedAxis(string reason) =>
            new AxisFit(false, reason, null, null, null, null, null);

        private static bool TryValidateTiming(IReadOnlyList<Trial> trials, out double step, out string reason)
        {
            step = 0d;
            reason = string.Empty;
            int intervalCount = 0;
            for (int t = 0; t < trials.Count; t++)
            {
                Trial trial = trials[t];
                if (trial == null || trial.Samples == null || trial.Samples.Count < 3 ||
                    !Finite(trial.InputEndTimeSeconds) || !Finite(trial.NoiseFloorRadians) || trial.NoiseFloorRadians < 0d)
                {
                    reason = "Every trial needs at least three samples, a finite input end time, and a non-negative finite noise floor.";
                    return false;
                }
                double previous = double.NegativeInfinity;
                for (int i = 0; i < trial.Samples.Count; i++)
                {
                    TangentSample sample = trial.Samples[i];
                    if (!Finite(sample.TimeSeconds) || !Finite(sample.X) || !Finite(sample.Y) || sample.TimeSeconds <= previous)
                    {
                        reason = "Sample times must increase and tangent values must be finite.";
                        return false;
                    }
                    if (i > 0)
                    {
                        double interval = sample.TimeSeconds - previous;
                        if (step == 0d) step = interval;
                        double tolerance = Math.Max(1e-9d, Math.Abs(step) * UniformStepRelativeTolerance);
                        if (Math.Abs(interval - step) > tolerance)
                        {
                            reason = "A single discrete A/B fit requires uniform sample intervals across every trial.";
                            return false;
                        }
                        intervalCount++;
                    }
                    previous = sample.TimeSeconds;
                }
            }

            if (intervalCount == 0 || !Finite(step) || step <= 0d)
            {
                reason = "No positive finite sample interval was found.";
                return false;
            }
            return true;
        }

        private static LeastSquaresResult SolveQr(IReadOnlyList<RegressionRow> rows)
        {
            if (rows == null || rows.Count < 2)
                return InvalidLeastSquares("RankDeficient: fewer than two equations are available.");

            int count = rows.Count;
            var q1 = new double[count];
            var second = new double[count];
            var target = new double[count];
            double x1NormSquared = 0d;
            double x2NormSquared = 0d;
            for (int i = 0; i < count; i++)
            {
                q1[i] = rows[i].Current;
                second[i] = rows[i].Previous;
                target[i] = rows[i].Next;
                x1NormSquared += q1[i] * q1[i];
                x2NormSquared += second[i] * second[i];
            }

            double r11 = Math.Sqrt(x1NormSquared);
            double x2Norm = Math.Sqrt(x2NormSquared);
            if (!Finite(r11) || r11 <= 1e-15d || !Finite(x2Norm))
                return InvalidLeastSquares("RankDeficient: the current-sample column has no measurable energy.");

            for (int i = 0; i < count; i++) q1[i] /= r11;
            double r12 = Dot(q1, second);
            for (int i = 0; i < count; i++) second[i] -= r12 * q1[i];
            // One re-orthogonalisation pass keeps the rank decision reliable near the 1000 limit.
            double correction = Dot(q1, second);
            r12 += correction;
            for (int i = 0; i < count; i++) second[i] -= correction * q1[i];

            double r22 = Norm(second);
            double rankFloor = RankTolerance * Math.Max(count, 2) * Math.Max(r11, x2Norm);
            if (!Finite(r22) || r22 <= rankFloor)
                return InvalidLeastSquares("RankDeficient: the current and previous sample columns are linearly dependent.");

            var q2 = new double[count];
            for (int i = 0; i < count; i++) q2[i] = second[i] / r22;
            double q1Target = Dot(q1, target);
            double q2Target = Dot(q2, target);
            double b = q2Target / r22;
            double a = (q1Target - r12 * b) / r11;
            if (!Finite(a) || !Finite(b))
                return InvalidLeastSquares("NonFiniteSolution: QR produced non-finite A/B coefficients.");

            double residualSum = 0d;
            for (int i = 0; i < count; i++)
            {
                double residual = target[i] - (a * rows[i].Current + b * rows[i].Previous);
                residualSum += residual * residual;
            }
            double residualRms = Math.Sqrt(residualSum / count);
            double condition = ConditionNumberFromR(r11, r12, r22);
            if (!Finite(residualRms) || !Finite(condition))
                return InvalidLeastSquares("NonFiniteDiagnostic: QR residual or condition number is non-finite.");

            double residualVariance = count > 2 ? residualSum / (count - 2) : 0d;
            double inverse11 = (1d + (r12 / r22) * (r12 / r22)) / (r11 * r11);
            double inverse12 = -r12 / (r11 * r22 * r22);
            double inverse22 = 1d / (r22 * r22);
            double aStdDev = Math.Sqrt(Math.Max(0d, residualVariance * inverse11));
            double bStdDev = Math.Sqrt(Math.Max(0d, residualVariance * inverse22));
            double abCovariance = residualVariance * inverse12;
            double discriminantVariance = 4d * a * a * aStdDev * aStdDev +
                                          16d * bStdDev * bStdDev -
                                          16d * a * abCovariance;
            double discriminantStdDev = Finite(discriminantVariance) && discriminantVariance > 0d
                ? Math.Sqrt(discriminantVariance)
                : 0d;

            return new LeastSquaresResult
            {
                IsValid = true,
                A = a,
                B = b,
                ConditionNumber = condition,
                ResidualRms = residualRms,
                DiscriminantStdDev = discriminantStdDev
            };
        }

        private static LeastSquaresResult InvalidLeastSquares(string reason) => new LeastSquaresResult
        {
            IsValid = false,
            FailureReason = reason,
                ConditionNumber = double.PositiveInfinity,
                ResidualRms = double.PositiveInfinity,
                DiscriminantStdDev = 0d
            };

        private static double ConditionNumberFromR(double r11, double r12, double r22)
        {
            double m11 = r11 * r11;
            double m12 = r11 * r12;
            double m22 = r12 * r12 + r22 * r22;
            double trace = m11 + m22;
            double discriminant = Math.Sqrt(Math.Max(0d,
                (m11 - m22) * (m11 - m22) + 4d * m12 * m12));
            double largestEigenvalue = 0.5d * (trace + discriminant);
            double determinant = r11 * r11 * r22 * r22;
            double smallestEigenvalue = largestEigenvalue > 0d ? determinant / largestEigenvalue : 0d;
            if (smallestEigenvalue <= 0d) return double.PositiveInfinity;
            return Math.Sqrt(largestEigenvalue / smallestEigenvalue);
        }

        private static AxisFit ToAxisFit(LeastSquaresResult fit, double peakAxis)
        {
            if (!fit.IsValid) return FailedAxis(fit.FailureReason);
            double ratio = peakAxis > 0d ? fit.ResidualRms / peakAxis : double.PositiveInfinity;
            return new AxisFit(true, string.Empty, fit.A, fit.B, fit.ConditionNumber,
                fit.ResidualRms, Finite(ratio) ? (double?)ratio : null);
        }

        private static double PeakForAxis(IReadOnlyList<Trial> trials, int axis)
        {
            double peak = 0d;
            for (int t = 0; t < trials.Count; t++)
            {
                Trial trial = trials[t];
                for (int i = 0; i < trial.Samples.Count; i++)
                {
                    TangentSample sample = trial.Samples[i];
                    if (sample.TimeSeconds < trial.InputEndTimeSeconds) continue;
                    peak = Math.Max(peak, Math.Abs(axis == 0 ? sample.X : sample.Y));
                }
            }
            return peak;
        }

        private static bool AxesDiffer(AxisFit x, AxisFit y)
        {
            if (!x.IsIdentified || !y.IsIdentified || !x.A.HasValue || !x.B.HasValue || !y.A.HasValue || !y.B.HasValue)
                return false;
            double aScale = Math.Max(1d, Math.Max(Math.Abs(x.A.Value), Math.Abs(y.A.Value)));
            double bScale = Math.Max(1d, Math.Max(Math.Abs(x.B.Value), Math.Abs(y.B.Value)));
            return Math.Abs(x.A.Value - y.A.Value) > Math.Max(AnisotropyAbsoluteTolerance, 0.03d * aScale) ||
                   Math.Abs(x.B.Value - y.B.Value) > Math.Max(AnisotropyAbsoluteTolerance, 0.03d * bScale);
        }

        private static bool TryGetSettlingTime(IReadOnlyList<Trial> trials, double band, out double settlingTime)
        {
            settlingTime = 0d;
            for (int t = 0; t < trials.Count; t++)
            {
                Trial trial = trials[t];
                int start = 0;
                while (start < trial.Samples.Count && trial.Samples[start].TimeSeconds < trial.InputEndTimeSeconds) start++;
                bool found = false;
                for (int i = start; i < trial.Samples.Count; i++)
                {
                    bool within = true;
                    for (int j = i; j < trial.Samples.Count; j++)
                    {
                        if (trial.Samples[j].Magnitude > band)
                        {
                            within = false;
                            break;
                        }
                    }
                    if (!within) continue;
                    settlingTime = Math.Max(settlingTime,
                        Math.Max(0d, trial.Samples[i].TimeSeconds - trial.InputEndTimeSeconds));
                    found = true;
                    break;
                }
                if (!found) return false;
            }
            return true;
        }

        private static int CountOvershoots(IReadOnlyList<Trial> trials, double noiseFloor)
        {
            int count = 0;
            for (int t = 0; t < trials.Count; t++)
            {
                Trial trial = trials[t];
                TangentSample peakSample = default;
                double peak = 0d;
                for (int i = 0; i < trial.Samples.Count; i++)
                {
                    TangentSample sample = trial.Samples[i];
                    if (sample.TimeSeconds < trial.InputEndTimeSeconds) continue;
                    if (sample.Magnitude <= peak) continue;
                    peak = sample.Magnitude;
                    peakSample = sample;
                }
                if (peak <= noiseFloor || peak <= 0d) continue;

                double axisX = peakSample.X / peak;
                double axisY = peakSample.Y / peak;
                int previousSign = 0;
                for (int i = 0; i < trial.Samples.Count; i++)
                {
                    TangentSample sample = trial.Samples[i];
                    if (sample.TimeSeconds < trial.InputEndTimeSeconds) continue;
                    double projection = sample.X * axisX + sample.Y * axisY;
                    if (Math.Abs(projection) <= noiseFloor) continue;
                    int sign = projection > 0d ? 1 : -1;
                    if (previousSign != 0 && sign != previousSign) count++;
                    previousSign = sign;
                }
            }
            return count;
        }

        private static double Dot(IReadOnlyList<double> left, IReadOnlyList<double> right)
        {
            double total = 0d;
            for (int i = 0; i < left.Count; i++) total += left[i] * right[i];
            return total;
        }

        private static double Norm(IReadOnlyList<double> values)
        {
            double total = 0d;
            for (int i = 0; i < values.Count; i++) total += values[i] * values[i];
            return Math.Sqrt(total);
        }

        private static double Clamp(double value, double minimum, double maximum) =>
            Math.Max(minimum, Math.Min(maximum, value));

        private static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
    }
}
