using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using AvatarTransmute.ThirdParty.Newtonsoft.Json;
using AvatarTransmute.ThirdParty.Newtonsoft.Json.Linq;
using UnityEngine;

namespace AvatarTransmute.Vrm
{
    /// <summary>
    /// SPR-STIFF unit 4 (second half): connects <see cref="SpringResponseFit"/> to the VRM 1.0
    /// spring output. Legacy mode never reaches this class. Compare records a comparison only;
    /// Experimental applies a fitted candidate per chain and restores the Legacy values whenever a
    /// gate or the post-processing re-check fails. Node names are reported but never used to select
    /// or fit anything.
    /// </summary>
    internal static class SpringResponseFitBridge
    {
        // Design §4: smooth pulses of 0.2 s at the 60 Hz reference step, then an observation window.
        internal const int PulseFrames = 12;
        internal const int ObservationFrames = 90;
        internal const double RootPulseHipsHeadRatio = 0.1d;
        internal const double ParentPulseRadians = 10d * Math.PI / 180d;
        internal const double ReleaseAngleRadians = 0.1d;
        internal const double SegmentScaleRelativeTolerance = 1e-3d;
        internal const string SidecarExtension = ".spring-fit.json";

        // Temporarily disabled until measured SDK input targets (F-002) and end-to-end
        // post-process re-evaluation (F-006) are in place.
        internal static bool ExperimentalAdoptionEnabled = false;
        internal const string ExperimentalDisabledReasonCode = "experimentalDisabled";

        /// <summary>
        /// Inputs the exporter resolves from the environment. Tests replace them; production uses
        /// the installed SDK package version, the configured table and no repeat-error measurement
        /// (the current calibration table carries none, so the fit keeps Legacy as undetermined).
        /// </summary>
        internal sealed class FitInputs
        {
            internal string SdkVersion;
            internal Func<PhysBoneSettingsKey, PhysBoneResponseQuery> QueryOverride;
            internal double? RepeatError95Percent;
        }

        internal sealed class Session
        {
            internal SpringResponseFitMode Mode;
            internal string SdkVersion = "unknown";
            internal string TablePath = string.Empty;
            internal string TableFailureCode;
            internal string TableFailureDetail = string.Empty;
            internal bool RepeatErrorMeasured;
            internal double? RepeatErrorOverride;
            internal bool FindingsAdded;
            internal readonly List<ChainRecord> Records = new List<ChainRecord>();

            internal bool HasApplied => Records.Any(record => record.IsCurrentlyApplied);

            internal string ToJson() => Serialize(this);
        }

        internal sealed class LegacyJoint
        {
            internal JObject Joint;
            internal JToken StiffnessToken;
            internal JToken DragToken;
            internal JToken GravityPowerToken;
            internal JToken GravityDirectionToken;
            internal SpringResponseFit.Coefficients Coefficients;
            internal Vector3 GravityDirection;
        }

        internal sealed class ChainRecord
        {
            internal int ChainId;
            internal JObject Spring;
            internal string SpringName = string.Empty;
            internal string Label = string.Empty;
            internal int FirstNodeId = -1;
            internal string FirstNodeName = string.Empty;
            internal int[] JointNodes = Array.Empty<int>();
            internal string SourceKind = "Spring";
            internal PhysicsSource Source;
            internal bool HasLimitOrColliders;
            internal string FallbackCode;
            internal string FallbackDetail = string.Empty;
            internal string Status = "Legacy";
            internal PhysBoneSettingsKey? SettingsKey;
            internal PhysBoneResponseQuery Query;
            internal double? HipsHeadLength;
            internal int AttachmentNodeId = -1;
            internal SpringVec3 RootAxisLocal = new SpringVec3(0d, 0d, 1d);
            internal Vector3 GravityDirectionWorld = Vector3.down;
            internal bool LegacyCenterPresent;
            internal JToken LegacyCenterToken;
            internal int LegacyCenterNodeId = -1;
            internal SpringResponseFit.CenterCandidate LegacyCenter =
                new SpringResponseFit.CenterCandidate(-1, SpringResponseFit.CenterKind.None, false, false, false);
            internal IReadOnlyList<SpringResponseFit.CenterCandidate> Centers =
                Array.Empty<SpringResponseFit.CenterCandidate>();
            internal IReadOnlyList<SpringResponseFit.RejectedCenter> RejectedCenters =
                Array.Empty<SpringResponseFit.RejectedCenter>();
            internal readonly List<LegacyJoint> LegacyJoints = new List<LegacyJoint>();
            internal SpringResponseFit.Coefficients[] LegacySegmentCoefficients =
                Array.Empty<SpringResponseFit.Coefficients>();
            internal SpringResponseFit.ChainShape Shape;
            internal SpringResponseFit.FitResult Fit;
            internal SpringResponseFit.CandidateEvaluation Best;
            internal SpringResponseFit.CandidateEvaluation Applied;
            internal JObject FinalRecheck;
            internal bool IsCurrentlyApplied;
            internal bool WasReverted;
            internal bool Rechecked;
            internal bool RestoredFromSnapshot;
        }

        internal sealed class PostProcessSnapshot
        {
            internal JArray Nodes;
            internal readonly Dictionary<int, float[]> InverseBindMatrices = new Dictionary<int, float[]>();
            internal readonly List<KeyValuePair<JObject, JToken>> PendingFalloffs =
                new List<KeyValuePair<JObject, JToken>>();
        }

        private sealed class Context
        {
            internal GameObject Root;
            internal Dictionary<Transform, int> Ids;
            internal Dictionary<int, Transform> Transforms;
            internal JArray Nodes;
            internal JObject[] Springs;
            internal List<PhysicsSource> Sources;
            internal string SourceFailure;
            internal Func<PhysBoneSettingsKey, PhysBoneResponseQuery> Query;
            internal Session Session;
            internal VrmExportOptions Options;
            internal FitInputs Inputs;
            internal bool Apply;
        }

        private sealed class Geometry
        {
            internal SpringResponseFit.ChainShape Shape;
            internal SpringVec3 RootAxisLocal;
            internal Vector3 Pivot;
            internal Quaternion InverseParent;
            internal SpringRestPose Pose;
        }

        // ------------------------------------------------------------------ exporter entry points

        /// <summary>
        /// Runs the gravity prebend post-process with the fit connected. Only called by the
        /// exporter for VRM 1.0 when the mode is not Legacy.
        /// </summary>
        internal static Session ConvertSprings(GlbBuilder glb, JObject vrm, GameObject root,
            Dictionary<Transform, int> ids, JObject springs, VrmExportOptions options,
            AvatarReport report)
        {
            if (glb == null || options == null || options.vrmVersion != VrmSpecVersion.Vrm1 ||
                options.springResponseFitMode == SpringResponseFitMode.Legacy)
                return null;
            bool experimental = ExperimentalAdoptionEnabled &&
                options.springResponseFitMode == SpringResponseFitMode.Experimental;
            Session session = experimental
                ? Prepare(root, ids, glb.Nodes, springs, options, report, true)
                : null;
            if (springs != null)
            {
                if (session != null && session.HasApplied && options.vrmSpringGravityFalloffPrebend)
                    ApplyPrebendWithRollback(glb, vrm, springs, options, report, session);
                else
                    SpringGravityPrebend.Apply(glb, vrm, springs, options, report);
            }
            // Compare (and disabled Experimental) evaluates the final Legacy output, so it runs after the rest-pose post-process.
            if (!experimental) session = Prepare(root, ids, glb.Nodes, springs, options, report, false);
            FinalizeAfterPostProcessing(session, glb.Nodes, report);
            return session;
        }

        internal static Session Prepare(GameObject root, Dictionary<Transform, int> ids,
            JArray nodes, JObject springExtension, VrmExportOptions options,
            AvatarReport report, bool allowExperimentalApply)
        {
            return Prepare(root, ids, nodes, springExtension, options, report,
                allowExperimentalApply, null);
        }

        internal static Session Prepare(GameObject root, Dictionary<Transform, int> ids,
            JArray nodes, JObject springExtension, VrmExportOptions options,
            AvatarReport report, bool allowExperimentalApply, FitInputs inputs)
        {
            if (options == null || options.springResponseFitMode == SpringResponseFitMode.Legacy ||
                options.vrmVersion != VrmSpecVersion.Vrm1)
                return null;

            inputs = inputs ?? new FitInputs();
            var session = new Session
            {
                Mode = options.springResponseFitMode,
                SdkVersion = inputs.SdkVersion ?? ReadSdkPackageVersion(),
                RepeatErrorMeasured = inputs.RepeatError95Percent.HasValue,
                RepeatErrorOverride = inputs.RepeatError95Percent
            };
            Func<PhysBoneSettingsKey, PhysBoneResponseQuery> query = inputs.QueryOverride;
            if (query == null)
            {
                PhysBoneResponseTable table = LoadTable(options.springResponseTablePath,
                    out string failureCode, out string failureDetail, out string normalizedPath);
                session.TablePath = normalizedPath ?? string.Empty;
                session.TableFailureCode = failureCode;
                session.TableFailureDetail = failureDetail ?? string.Empty;
                if (table != null) query = table.Query;
            }

            var context = new Context
            {
                Root = root,
                Ids = ids ?? new Dictionary<Transform, int>(),
                Transforms = new Dictionary<int, Transform>(),
                Nodes = nodes ?? new JArray(),
                Query = query,
                Session = session,
                Options = options,
                Inputs = inputs,
                Apply = ExperimentalAdoptionEnabled && allowExperimentalApply &&
                    session.Mode == SpringResponseFitMode.Experimental,
                Sources = new List<PhysicsSource>()
            };
            foreach (var pair in context.Ids)
                if (pair.Key && !context.Transforms.ContainsKey(pair.Value))
                    context.Transforms.Add(pair.Value, pair.Key);
            if (root)
            {
                try
                {
                    var sourceReport = new AvatarReport();
                    context.Sources = PhysicsSource.Read(root, sourceReport);
                    PhysicsSource.AddManual(root, context.Sources, options, sourceReport);
                }
                catch (Exception exception)
                {
                    context.SourceFailure = exception.Message;
                    context.Sources = new List<PhysicsSource>();
                }
            }

            context.Springs = (springExtension?["springs"] as JArray)?.OfType<JObject>().ToArray() ??
                              Array.Empty<JObject>();
            int nextChainId = 0;
            if (!options.convertPhysBones)
            {
                var disabled = new ChainRecord { ChainId = nextChainId++, SourceKind = "PhysBoneConversionDisabled" };
                SetFallback(disabled, "conversionDisabled", "PhysBone conversion is disabled.");
                session.Records.Add(disabled);
            }

            foreach (JObject spring in context.Springs)
            {
                var record = new ChainRecord { ChainId = nextChainId++, Spring = spring };
                session.Records.Add(record);
                try
                {
                    PrepareChain(record, context);
                }
                catch (Exception exception)
                {
                    if (record.IsCurrentlyApplied) RestoreLegacy(record);
                    record.Applied = null;
                    ForceFallback(record, "fitFailed", exception.GetType().Name + ": " + exception.Message);
                }
            }

            AddFixedRecords(session, report, ref nextChainId);
            AddDynamicBoneRecords(session, root, context.Ids, ref nextChainId);
            return session;
        }

        // ------------------------------------------------------------------ table and environment

        internal static PhysBoneResponseTable LoadTable(string configuredPath,
            out string failureCode, out string failureDetail, out string normalizedPath)
        {
            failureCode = null;
            failureDetail = string.Empty;
            normalizedPath = string.Empty;
            if (string.IsNullOrWhiteSpace(configuredPath))
            {
                failureCode = "tableMissing";
                failureDetail = "springResponseTablePath is empty.";
                return null;
            }

            string path = configuredPath.Trim();
            try
            {
                if (!Path.IsPathRooted(path))
                {
                    string projectRoot = Directory.GetParent(Application.dataPath)?.FullName;
                    if (string.IsNullOrWhiteSpace(projectRoot))
                    {
                        failureCode = "tablePathRejected";
                        failureDetail = "The Unity project root is unavailable for a relative table path.";
                        return null;
                    }
                    path = Path.Combine(projectRoot, path);
                }
            }
            catch (ArgumentException exception)
            {
                failureCode = "tablePathRejected";
                failureDetail = exception.Message;
                return null;
            }

            if (!PhysBoneResponseOutputPaths.TryNormalize(path, out string normalized, out string reason))
            {
                failureCode = "tablePathRejected";
                failureDetail = reason ?? string.Empty;
                return null;
            }
            normalizedPath = normalized;
            if (!File.Exists(normalized))
            {
                failureCode = "tableReadFailed";
                failureDetail = "The calibration table file does not exist.";
                return null;
            }
            if (!PhysBoneResponseModel.TryLoadTable(normalized, out PhysBoneResponseTable table,
                    out PhysBoneResponseFailure failure, out string loadReason))
            {
                failureCode = "tableReadFailed";
                failureDetail = failure + ": " + (loadReason ?? string.Empty);
                return null;
            }
            return table;
        }

        internal static string ReadSdkPackageVersion()
        {
            string projectRoot;
            try { projectRoot = Directory.GetParent(Application.dataPath)?.FullName; }
            catch (Exception) { return "unknown"; }
            if (string.IsNullOrWhiteSpace(projectRoot)) return "unknown";

            // Same order as the calibration capture (PhysBoneResponseCapture.ReadSdkMetadata).
            foreach (string packageName in new[] { "com.vrchat.base", "com.vrchat.avatars" })
            {
                string packagePath = Path.Combine(projectRoot, "Packages", packageName, "package.json");
                try
                {
                    if (!File.Exists(packagePath)) continue;
                    JToken version = JObject.Parse(File.ReadAllText(packagePath))["version"];
                    if (version != null && version.Type == JTokenType.String &&
                        !string.IsNullOrWhiteSpace((string)version))
                        return ((string)version).Trim();
                }
                catch (Exception)
                {
                    // Try the other VRChat SDK package before reporting unknown.
                }
            }
            return "unknown";
        }

        // ------------------------------------------------------------------ per-chain preparation

        private static void PrepareChain(ChainRecord record, Context context)
        {
            JArray joints = record.Spring["joints"] as JArray ?? new JArray();
            record.SpringName = (string)record.Spring["name"] ?? string.Empty;
            record.Label = record.SpringName;
            ReadLegacyValues(record, joints);
            record.JointNodes = joints.OfType<JObject>().Select(joint => ReadInt(joint["node"])).ToArray();
            record.FirstNodeId = record.JointNodes.Length > 0 ? record.JointNodes[0] : -1;
            record.FirstNodeName = NodeName(context.Nodes, record.FirstNodeId);
            record.HasLimitOrColliders = ((record.Spring["colliderGroups"] as JArray)?.Count ?? 0) > 0;

            if (record.FirstNodeId < 0 || record.FirstNodeId >= context.Nodes.Count)
            {
                SetFallback(record, "topology", "The output spring has no valid first joint.");
                return;
            }
            if (!string.IsNullOrEmpty(context.SourceFailure))
            {
                SetFallback(record, "sourceMissing", context.SourceFailure);
                return;
            }
            if (!context.Transforms.TryGetValue(record.FirstNodeId, out Transform first) || !first)
            {
                SetFallback(record, "virtualEndpoint", "The first joint is a generated node without a source transform.");
                return;
            }

            PhysicsSource source = ResolveSource(context.Sources, first);
            if (source == null)
            {
                SetFallback(record, "nonPhysBone",
                    "No physics source controls this output chain (imported, automatic or generated spring).");
                return;
            }
            record.Source = source;
            record.SourceKind = source.IsVrc ? "PhysBone"
                : source.manual != null ? "ManualSpring"
                : source.portable ? "PortableDynamicBone"
                : "Other";
            if (source.IsVrc && source.limitType != PhysBoneLimitType.None) record.HasLimitOrColliders = true;
            if (!source.IsVrc)
            {
                SetFallback(record, "nonPhysBone", "The controlling source is not a VRC PhysBone.");
                return;
            }
            if (source.root != first)
            {
                SetFallback(record, "branching",
                    "The output chain starts below the PhysBone root (a split branch).");
                return;
            }
            if (HasGravityPolicy(context, source))
            {
                SetFallback(record, "gravityOverridden",
                    "A per-root gravity suppression or override applies to this chain.");
                return;
            }
            if (!PhysBoneResponseMath.IsKnownSdkVersion(context.Session.SdkVersion))
            {
                SetFallback(record, "sdkUnavailable", "The installed VRChat SDK version is unknown.");
                return;
            }
            if (context.Query == null)
            {
                SetFallback(record, context.Session.TableFailureCode ?? "tableReadFailed",
                    context.Session.TableFailureDetail);
                return;
            }
            if (!TryCreateSettingsKey(source, record.JointNodes.Length, context.Options,
                    context.Session.SdkVersion, out PhysBoneSettingsKey key,
                    out string keyFailureCode, out string keyFailureDetail))
            {
                SetFallback(record, keyFailureCode, keyFailureDetail);
                return;
            }
            record.SettingsKey = key;
            record.Query = context.Query(key);

            if (!TryPrepareGeometry(record, context, source, out string geometryCode,
                    out string geometryDetail))
            {
                SetFallback(record, geometryCode, geometryDetail);
                return;
            }
            if (record.Query == null || record.Query.Source == PhysBoneResponseSource.Uncalibrated)
            {
                SetFallback(record, QueryFallbackCode(record.Query?.Failure ?? PhysBoneResponseFailure.NoCalibrationData),
                    record.Query == null
                        ? "The calibration table returned no query result."
                        : record.Query.Failure + ": " + record.Query.FailureReason);
                return;
            }
            if (context.Apply)
            {
                // Cheap gates first: the fit is the expensive part of the export.
                if (!IsAdoptableQuery(record.Query))
                {
                    SetFallback(record, "lowConfidence",
                        "The calibrated query is not a direct measurement or in-range interpolation with Medium or higher confidence, stable poles and no anisotropy.");
                    return;
                }
                if (record.HasLimitOrColliders)
                {
                    SetFallback(record, "limitCollision",
                        "The response model does not simulate this chain's limit or collider constraints.");
                    return;
                }
            }

            RunFit(record, context);
            record.Best = BestCandidate(record.Fit);
            if (!context.Session.RepeatErrorMeasured)
            {
                SetFallback(record, "repeatUnmeasured",
                    "No repeat-error measurement is available; the comparison is undetermined. " +
                    record.Fit.FallbackReason);
                return;
            }
            if (record.Fit.UsedLegacy)
            {
                bool anyEligible = record.Fit.Evaluations.Any(item => item != null && item.IsEligible &&
                    !ReferenceEquals(item, record.Fit.Legacy));
                SetFallback(record, anyEligible ? "noImprovement" : "fitFailed", record.Fit.FallbackReason);
                return;
            }
            if (!context.Apply) return;

            SpringResponseFit.CandidateEvaluation selected = record.Fit.Selected;
            SpringResponseFit.CandidateEvaluation legacy = record.Fit.Legacy;
            if (selected == null || legacy == null ||
                !IsFitCandidateAcceptable(record.Query, selected.IsStable, selected.IsEligible,
                    legacy.RootTranslationMaximumE, legacy.ParentRotationMaximumE, MeanE(legacy),
                    selected.RootTranslationMaximumE, selected.ParentRotationMaximumE, MeanE(selected)))
            {
                SetFallback(record, "noImprovement",
                    "The selected candidate does not improve root_trans/parent_rot E over Legacy beyond the repeat tolerance.");
                return;
            }
            if (!ApplyCandidate(record, selected.SegmentCoefficients, selected.Center))
                return;
            record.Applied = selected;
        }

        private static PhysicsSource ResolveSource(List<PhysicsSource> sources, Transform first)
        {
            if (sources == null || !first) return null;
            for (Transform current = first; current; current = current.parent)
            {
                PhysicsSource owner = sources.FirstOrDefault(source => source != null &&
                    source.root == current);
                if (owner == null) continue;
                // A transform excluded by the owner (or anything between) is not controlled by it.
                for (Transform step = first; step && step != current; step = step.parent)
                    if (owner.ignored.Contains(step)) return null;
                return owner;
            }
            return null;
        }

        private static bool HasGravityPolicy(Context context, PhysicsSource source)
        {
            if (!context.Root || context.Options.springCollisions == null) return false;
            foreach (SpringCollisionBinding binding in context.Options.springCollisions)
            {
                if (binding == null || !(binding.suppressGravity || binding.overrideGravity)) continue;
                Transform target = AvatarIds.Resolve(context.Root.transform, binding.rootId);
                if (target && (source.root == target || source.root.IsChildOf(target))) return true;
            }
            return false;
        }

        internal static string QueryFallbackCode(PhysBoneResponseFailure failure)
        {
            switch (failure)
            {
                case PhysBoneResponseFailure.SdkVersionMismatch: return "sdkMismatch";
                case PhysBoneResponseFailure.PhysBoneVersionMismatch: return "versionUncalibrated";
                case PhysBoneResponseFailure.IntegrationMismatch: return "integrationUncalibrated";
                case PhysBoneResponseFailure.ImmobileTypeMismatch: return "immobileUncalibrated";
                case PhysBoneResponseFailure.TimeStepMismatch: return "timeStepUncalibrated";
                case PhysBoneResponseFailure.OutsideCalibratedRange: return "settingsOutOfRange";
                case PhysBoneResponseFailure.InvalidSettings: return "settingsOutOfRange";
                case PhysBoneResponseFailure.MeasurementRejected: return "measurementRejected";
                default: return "queryUncalibrated";
            }
        }

        private static bool TryCreateSettingsKey(PhysicsSource source, int jointCount,
            VrmExportOptions options, string sdkVersion, out PhysBoneSettingsKey key,
            out string failureCode, out string failureDetail)
        {
            key = default(PhysBoneSettingsKey);
            failureCode = null;
            failureDetail = string.Empty;
            if (jointCount < 2)
            {
                failureCode = "topology";
                failureDetail = "The output chain has fewer than two joints.";
                return false;
            }
            if (source.immobileType == null)
            {
                failureCode = "immobileMissing";
                failureDetail = "The PhysBone Immobile Type could not be read.";
                return false;
            }
            if (source.advanced && source.data.FindProperty("stiffness") == null)
            {
                failureCode = "settingsOutOfRange";
                failureDetail = "The Advanced PhysBone stiffness field is unavailable.";
                return false;
            }

            var curveFields = new List<string> { "pull", "spring", "gravity", "gravityFalloff", "immobile" };
            if (source.advanced) curveFields.Add("stiffness");
            foreach (string field in curveFields)
            {
                AnimationCurve curve = source.data.FindProperty(field + "Curve")?.animationCurveValue;
                if (!CurveIsConstant(curve))
                {
                    failureCode = "curvesVary";
                    failureDetail = "The PhysBone " + field + " curve is not constant along the chain.";
                    return false;
                }
            }

            float pull, spring, stiffness, gravity, falloff, immobile;
            try
            {
                pull = source.Curve("pull", 0f, options);
                spring = source.Curve("spring", 0f, options);
                stiffness = source.advanced ? source.Curve("stiffness", 0f, options) : 0f;
                gravity = source.Curve("gravity", 0f, options);
                falloff = source.GravityFalloffAt(0f);
                immobile = source.ImmobileAt(0f);
            }
            catch (Exception exception)
            {
                failureCode = "settingsOutOfRange";
                failureDetail = exception.Message;
                return false;
            }
            if (!InRange(pull, 0f, 1f) || !InRange(spring, 0f, 1f) || !InRange(stiffness, 0f, 1f) ||
                !InRange(gravity, -1f, 1f) || !InRange(falloff, 0f, 1f) || !InRange(immobile, 0f, 1f))
            {
                failureCode = "settingsOutOfRange";
                failureDetail = "One or more PhysBone values are outside the supported ranges.";
                return false;
            }

            key = new PhysBoneSettingsKey(sdkVersion,
                source.version11 ? PhysBoneVersion.V1_1 : PhysBoneVersion.V1_0,
                source.advanced ? PhysBoneIntegration.Advanced : PhysBoneIntegration.Simplified,
                SpringResponseFit.ReferenceStepSeconds, pull, spring, stiffness, gravity, falloff,
                immobile, source.immobileType.Value == PhysBoneImmobileType.World
                    ? PhysBoneResponseImmobileType.World
                    : PhysBoneResponseImmobileType.AllMotion);
            if (!key.IsValid)
            {
                failureCode = "settingsOutOfRange";
                failureDetail = "The PhysBone settings key is invalid.";
                return false;
            }
            return true;
        }

        internal static bool CurveIsConstant(AnimationCurve curve)
        {
            if (curve == null || curve.length == 0) return true;
            float value = curve.keys[0].value;
            if (!IsFinite(value)) return false;
            foreach (Keyframe keyframe in curve.keys)
            {
                if (!IsFinite(keyframe.value) || Mathf.Abs(keyframe.value - value) > 1e-5f) return false;
            }
            for (int i = 0; i <= 10; i++)
            {
                float sample = curve.Evaluate(i / 10f);
                if (!IsFinite(sample) || Mathf.Abs(sample - value) > 1e-5f) return false;
            }
            return true;
        }

        private static void ReadLegacyValues(ChainRecord record, JArray joints)
        {
            record.LegacyCenterPresent = record.Spring["center"] != null;
            record.LegacyCenterToken = record.Spring["center"]?.DeepClone();
            record.LegacyCenterNodeId = record.LegacyCenterPresent ? ReadInt(record.Spring["center"]) : -1;
            record.LegacyJoints.Clear();
            foreach (JObject joint in joints.OfType<JObject>())
            {
                Vector3 direction = ReadVector(joint["gravityDir"], Vector3.down);
                if (direction.sqrMagnitude < 1e-12f) direction = Vector3.down;
                record.LegacyJoints.Add(new LegacyJoint
                {
                    Joint = joint,
                    StiffnessToken = joint["stiffness"]?.DeepClone(),
                    DragToken = joint["dragForce"]?.DeepClone(),
                    GravityPowerToken = joint["gravityPower"]?.DeepClone(),
                    GravityDirectionToken = joint["gravityDir"]?.DeepClone(),
                    Coefficients = new SpringResponseFit.Coefficients(
                        ReadNumber(joint["stiffness"], double.NaN),
                        ReadNumber(joint["dragForce"], double.NaN),
                        ReadNumber(joint["gravityPower"], 0d)),
                    GravityDirection = direction.normalized
                });
            }
        }

        /// <summary>Creates a record from an output spring so tests can exercise apply/restore.</summary>
        internal static ChainRecord CreateRecord(int chainId, JObject spring)
        {
            var record = new ChainRecord { ChainId = chainId, Spring = spring };
            JArray joints = spring?["joints"] as JArray ?? new JArray();
            if (spring != null)
            {
                record.SpringName = (string)spring["name"] ?? string.Empty;
                record.Label = record.SpringName;
                ReadLegacyValues(record, joints);
            }
            record.JointNodes = joints.OfType<JObject>().Select(joint => ReadInt(joint["node"])).ToArray();
            record.FirstNodeId = record.JointNodes.Length > 0 ? record.JointNodes[0] : -1;
            return record;
        }

        // ------------------------------------------------------------------ geometry (§5)

        private static bool TryPrepareGeometry(ChainRecord record, Context context,
            PhysicsSource source, out string failureCode, out string failureDetail)
        {
            failureCode = "topology";
            failureDetail = string.Empty;
            JArray nodes = context.Nodes;
            int[] jointNodes = record.JointNodes;
            if (jointNodes.Length < 2)
            {
                failureDetail = "The output chain has fewer than two joints.";
                return false;
            }
            if (jointNodes.Any(node => node < 0 || node >= nodes.Count))
            {
                failureDetail = "A spring joint references a node outside the output hierarchy.";
                return false;
            }
            if (jointNodes.Any(node => !context.Transforms.ContainsKey(node)))
            {
                failureCode = "virtualEndpoint";
                failureDetail = "The output chain contains a generated or virtual endpoint.";
                return false;
            }
            var sourceRoots = new HashSet<int>();
            foreach (PhysicsSource other in context.Sources)
                if (other != null && other != source && other.root &&
                    context.Ids.TryGetValue(other.root, out int otherRoot))
                    sourceRoots.Add(otherRoot);
            if (jointNodes.Skip(1).Any(sourceRoots.Contains))
            {
                failureCode = "multipleSources";
                failureDetail = "One output chain contains more than one physics source root.";
                return false;
            }
            var nestedRoots = new HashSet<Transform>(context.Sources
                .Where(other => other != null && other != source && other.root &&
                                other.root.IsChildOf(source.root))
                .Select(other => other.root));
            if (HasBranching(source.root, source.ignored, nestedRoots))
            {
                failureCode = "branching";
                failureDetail = "The PhysBone-controlled transform hierarchy branches.";
                return false;
            }
            if (!context.Root || !context.Ids.TryGetValue(context.Root.transform, out int avatarNode) ||
                avatarNode < 0 || avatarNode >= nodes.Count)
            {
                failureDetail = "The avatar root is not present in the output node map.";
                return false;
            }

            var parents = Enumerable.Repeat(-1, nodes.Count).ToArray();
            for (int parent = 0; parent < nodes.Count; parent++)
            {
                foreach (JToken token in nodes[parent]?["children"] as JArray ?? new JArray())
                {
                    int child = ReadInt(token);
                    if (child < 0 || child >= nodes.Count || child == parent ||
                        (parents[child] >= 0 && parents[child] != parent))
                    {
                        failureDetail = "The output hierarchy contains an invalid or multiply-parented node.";
                        return false;
                    }
                    parents[child] = parent;
                }
            }
            for (int i = 0; i + 1 < jointNodes.Length; i++)
            {
                if (parents[jointNodes[i + 1]] != jointNodes[i])
                {
                    failureDetail = "Adjacent output joints are not direct parent-child nodes.";
                    return false;
                }
            }

            Transform attachment = source.root.parent;
            record.AttachmentNodeId = attachment && context.Ids.TryGetValue(attachment, out int attachmentNode)
                ? attachmentNode
                : avatarNode;
            record.GravityDirectionWorld = record.LegacyJoints.Count > 0
                ? record.LegacyJoints[0].GravityDirection
                : Vector3.down;
            var pose = new SpringRestPose(nodes);
            record.HipsHeadLength = HipsHeadLength(context, pose);

            if (!TryBuildGeometry(record, nodes, pose, out Geometry geometry, out failureCode,
                    out failureDetail))
                return false;
            record.Shape = geometry.Shape;
            record.RootAxisLocal = geometry.RootAxisLocal;

            int segmentCount = jointNodes.Length - 1;
            record.LegacySegmentCoefficients = new SpringResponseFit.Coefficients[segmentCount];
            for (int segment = 0; segment < segmentCount; segment++)
            {
                SpringResponseFit.Coefficients legacy = record.LegacyJoints[segment].Coefficients;
                if (!IsFinite(legacy.Stiffness) || legacy.Stiffness < 0d || !IsFinite(legacy.Drag) ||
                    legacy.Drag < 0d || legacy.Drag > 1d || !IsFinite(legacy.Gravity) || legacy.Gravity < 0d)
                {
                    failureCode = "fitFailed";
                    failureDetail = "A Legacy joint coefficient is missing or outside the VRM range.";
                    return false;
                }
                record.LegacySegmentCoefficients[segment] = legacy;
            }

            var transportsRoot = new bool[nodes.Count];
            var transportsParent = new bool[nodes.Count];
            var restPositions = new SpringVec3[nodes.Count];
            for (int node = 0; node < nodes.Count; node++)
            {
                transportsRoot[node] = pose.IsAncestor(avatarNode, node);
                transportsParent[node] = pose.IsAncestor(record.AttachmentNodeId, node);
                restPositions[node] = ToSpringVec(geometry.InverseParent *
                    (pose.Matrix(node).MultiplyPoint3x4(Vector3.zero) - geometry.Pivot));
            }
            int hipsNode = HumanoidNode(context, HumanBodyBones.Hips);
            int[] otherJointNodes = context.Springs.Where(spring => !ReferenceEquals(spring, record.Spring))
                .SelectMany(spring => (spring["joints"] as JArray ?? new JArray()).OfType<JObject>()
                    .Select(joint => ReadInt(joint["node"])))
                .Where(node => node >= 0 && node < nodes.Count).Distinct().ToArray();
            var hierarchy = new SpringResponseFit.NodeHierarchy(parents, transportsRoot,
                transportsParent, record.FirstNodeId, record.LegacyCenterNodeId, avatarNode,
                record.AttachmentNodeId, hipsNode, otherJointNodes,
                context.Options.springCenterAtAvatarRoot, restPositions);
            SpringResponseFit.CandidateEnumeration enumeration =
                SpringResponseFit.EnumerateCenterCandidates(hierarchy);
            if (!string.IsNullOrEmpty(enumeration.FailureReason) || enumeration.Candidates.Count == 0)
            {
                failureCode = "topology";
                failureDetail = string.IsNullOrEmpty(enumeration.FailureReason)
                    ? "No legal center candidate remains."
                    : enumeration.FailureReason;
                return false;
            }
            record.Centers = enumeration.Candidates;
            record.RejectedCenters = enumeration.Rejected;

            bool foundLegacy = false;
            foreach (SpringResponseFit.CenterCandidate candidate in enumeration.Candidates)
            {
                if ((candidate.HasCenter && candidate.NodeId == record.LegacyCenterNodeId) ||
                    (!candidate.HasCenter && record.LegacyCenterNodeId < 0))
                {
                    record.LegacyCenter = candidate;
                    foundLegacy = true;
                    break;
                }
            }
            if (!foundLegacy)
            {
                if (record.LegacyCenterNodeId < 0)
                {
                    record.LegacyCenter = new SpringResponseFit.CenterCandidate(-1,
                        SpringResponseFit.CenterKind.None, false, false, false);
                }
                else if (record.LegacyCenterNodeId < nodes.Count)
                {
                    int center = record.LegacyCenterNodeId;
                    record.LegacyCenter = new SpringResponseFit.CenterCandidate(center,
                        context.Options.springCenterAtAvatarRoot
                            ? SpringResponseFit.CenterKind.ExplicitAvatarRoot
                            : SpringResponseFit.CenterKind.Existing,
                        true, transportsRoot[center], transportsParent[center],
                        context.Options.springCenterAtAvatarRoot, restPositions[center]);
                }
                else
                {
                    failureCode = "topology";
                    failureDetail = "The Legacy center node is outside the output hierarchy.";
                    return false;
                }
            }
            failureCode = null;
            failureDetail = string.Empty;
            return true;
        }

        /// <summary>
        /// Builds the chain shape in the attachment parent's rest frame (the response model treats
        /// the parent rest rotation as identity), using the given node hierarchy. Called at fit time
        /// and again on the final post-processed hierarchy.
        /// </summary>
        private static bool TryBuildGeometry(ChainRecord record, JArray nodes, SpringRestPose pose,
            out Geometry geometry, out string failureCode, out string failureDetail)
        {
            geometry = null;
            failureCode = "topology";
            failureDetail = string.Empty;
            int[] jointNodes = record.JointNodes;
            if (nodes == null || jointNodes.Length < 2 || record.AttachmentNodeId < 0 ||
                record.AttachmentNodeId >= nodes.Count || jointNodes.Any(node => node < 0 || node >= nodes.Count))
            {
                failureDetail = "The node hierarchy needed for the chain shape is unavailable.";
                return false;
            }

            Vector3 pivot = pose.Matrix(record.AttachmentNodeId).MultiplyPoint3x4(Vector3.zero);
            Quaternion inverseParent = Quaternion.Inverse(pose.Rotation(record.AttachmentNodeId));
            int segmentCount = jointNodes.Length - 1;
            var lengths = new double[segmentCount];
            var directions = new Vector3[segmentCount];
            float referenceScale = pose.Vrm1RuntimeScaleUpperBound(jointNodes[0]);
            if (!IsFinite(referenceScale) || referenceScale <= 0f)
            {
                failureCode = "scale";
                failureDetail = "The effective VRM 1.0 runtime scale of the first joint is invalid.";
                return false;
            }
            for (int segment = 0; segment < segmentCount; segment++)
            {
                Vector3 head = pose.Matrix(jointNodes[segment]).MultiplyPoint3x4(Vector3.zero);
                Vector3 tail = pose.Matrix(jointNodes[segment + 1]).MultiplyPoint3x4(Vector3.zero);
                Vector3 delta = tail - head;
                double length = delta.magnitude;
                if (!IsFinite(length) || length <= SpringResponseFit.MinimumSegmentLengthMetres)
                {
                    failureCode = "segmentLength";
                    failureDetail = "Segment " + segment + " is near zero length or non-finite.";
                    return false;
                }
                float scale = pose.Vrm1RuntimeScaleUpperBound(jointNodes[segment]);
                if (!IsFinite(scale) || scale <= 0f ||
                    Math.Abs(scale - referenceScale) > SegmentScaleRelativeTolerance * referenceScale)
                {
                    failureCode = "scale";
                    failureDetail = "The effective runtime scale is invalid or differs along the chain.";
                    return false;
                }
                Vector3 local = inverseParent * (delta / (float)length);
                if (!IsFinite(local.x) || !IsFinite(local.y) || !IsFinite(local.z) ||
                    local.sqrMagnitude < 1e-12f)
                {
                    failureDetail = "Segment " + segment + " has an invalid rest axis.";
                    return false;
                }
                lengths[segment] = length;
                directions[segment] = local.normalized;
            }

            // R_s * axis = d_s with R_0 = identity; ChainShape composes R_s = R_{s-1} * L_s.
            var localRotations = new SpringQuat[segmentCount];
            localRotations[0] = SpringQuat.Identity;
            Quaternion previous = Quaternion.identity;
            for (int segment = 1; segment < segmentCount; segment++)
            {
                Quaternion absolute = Quaternion.FromToRotation(directions[segment - 1], directions[segment]) * previous;
                absolute.Normalize();
                Quaternion relative = Quaternion.Inverse(previous) * absolute;
                relative.Normalize();
                localRotations[segment] = new SpringQuat(relative.x, relative.y, relative.z, relative.w);
                previous = absolute;
            }

            Vector3 firstHead = pose.Matrix(jointNodes[0]).MultiplyPoint3x4(Vector3.zero);
            Vector3 gravity = record.GravityDirectionWorld.sqrMagnitude > 1e-12f
                ? record.GravityDirectionWorld.normalized
                : Vector3.down;
            Vector3 rootAxis = inverseParent * new Vector3(1f, 0f, 1f).normalized;
            geometry = new Geometry
            {
                Shape = new SpringResponseFit.ChainShape(lengths, ToSpringVec(directions[0]),
                    SpringVec3.Zero, ToSpringVec(inverseParent * (firstHead - pivot)),
                    ToSpringVec(inverseParent * gravity), referenceScale,
                    record.HipsHeadLength ?? 0d, localRotations),
                RootAxisLocal = ToSpringVec(rootAxis.normalized),
                Pivot = pivot,
                InverseParent = inverseParent,
                Pose = pose
            };
            failureCode = null;
            return true;
        }

        private static double? HipsHeadLength(Context context, SpringRestPose pose)
        {
            int hips = HumanoidNode(context, HumanBodyBones.Hips);
            int head = HumanoidNode(context, HumanBodyBones.Head);
            if (hips < 0 || head < 0) return null;
            double distance = Vector3.Distance(pose.Matrix(hips).MultiplyPoint3x4(Vector3.zero),
                pose.Matrix(head).MultiplyPoint3x4(Vector3.zero));
            return IsFinite(distance) && distance > SpringResponseFit.MinimumSegmentLengthMetres
                ? distance
                : (double?)null;
        }

        private static int HumanoidNode(Context context, HumanBodyBones bone)
        {
            if (!context.Root) return -1;
            Animator animator = context.Root.GetComponent<Animator>();
            if (!animator || !animator.avatar || !animator.avatar.isHuman) return -1;
            Transform transform = animator.GetBoneTransform(bone);
            return transform && context.Ids.TryGetValue(transform, out int node) &&
                   node >= 0 && node < context.Nodes.Count
                ? node
                : -1;
        }

        private static bool HasBranching(Transform root, IEnumerable<Transform> ignored,
            ISet<Transform> nestedRoots)
        {
            var excluded = new HashSet<Transform>(ignored ?? Enumerable.Empty<Transform>());
            var pending = new Stack<Transform>();
            var visited = new HashSet<Transform>();
            pending.Push(root);
            while (pending.Count > 0)
            {
                Transform current = pending.Pop();
                if (!current || !visited.Add(current)) continue;
                var children = new List<Transform>();
                foreach (Transform child in current)
                {
                    if (!child || excluded.Contains(child) || nestedRoots.Contains(child)) continue;
                    children.Add(child);
                }
                if (children.Count > 1) return true;
                foreach (Transform child in children) pending.Push(child);
            }
            return false;
        }

        // ------------------------------------------------------------------ fit (§4)

        private static void RunFit(ChainRecord record, Context context)
        {
            double momentum = record.Query.B ?? 0d;
            SpringResponseFit.Waveform[] drivers = BuildDrivers(record.Shape, record.RootAxisLocal,
                record.HipsHeadLength, momentum, record.Query, context.Inputs.RepeatError95Percent);
            if (drivers.Any(driver => driver.RepeatError95Percent.HasValue))
                context.Session.RepeatErrorMeasured = true;
            SpringResponseFit.Target target = SpringResponseFit.CreateTargetFromQuery(
                context.Session.SdkVersion, record.Query, drivers, record.Shape);
            record.Fit = SpringResponseFit.Fit(new SpringResponseFit.FitRequest(target,
                record.Shape, record.LegacySegmentCoefficients, record.LegacyCenter,
                record.Centers, record.RejectedCenters));
        }

        internal static double? ResolveRepeatErrorForWaveform(
            PhysBoneResponseQuery query,
            SpringResponseFit.InputChannel channel,
            int sign,
            double? overrideRepeatError)
        {
            if (overrideRepeatError.HasValue) return overrideRepeatError;
            if (query == null || query.RepeatErrors == null || query.RepeatErrors.Count == 0)
                return null;

            string[] prefixes;
            if (channel == SpringResponseFit.InputChannel.RootTranslation)
                prefixes = new[] { "root_trans_" };
            else if (channel == SpringResponseFit.InputChannel.ParentRotation)
                prefixes = new[] { "parent_rot_" };
            else
                prefixes = new[] { "release_", "free_release_" };

            PhysBoneRepeatErrorRecord[] channelRecords = query.RepeatErrors
                .Where(item => item != null && prefixes.Any(prefix =>
                    item.ConditionId.StartsWith(prefix, StringComparison.Ordinal)))
                .ToArray();
            if (channelRecords.Length == 0) return null;

            string signSuffix = sign >= 0 ? "_positive" : "_negative";
            PhysBoneRepeatErrorRecord[] signRecords = channelRecords
                .Where(item => item.ConditionId.EndsWith(signSuffix, StringComparison.Ordinal))
                .ToArray();
            PhysBoneRepeatErrorRecord[] selected = signRecords.Length > 0
                ? signRecords
                : channelRecords;

            double maxBound = 0d;
            foreach (PhysBoneRepeatErrorRecord item in selected)
            {
                if (!item.HasMeasuredBound) return null;
                maxBound = Math.Max(maxBound, item.Difference95Percent.Value);
            }
            return maxBound;
        }

        internal static SpringResponseFit.Waveform[] BuildDrivers(SpringResponseFit.ChainShape shape,
            SpringVec3 rootAxisLocal, double? hipsHeadLength, double momentumB,
            PhysBoneResponseQuery query, double? overrideRepeatError)
        {
            double? rootPos = ResolveRepeatErrorForWaveform(query,
                SpringResponseFit.InputChannel.RootTranslation, 1, overrideRepeatError);
            double? rootNeg = ResolveRepeatErrorForWaveform(query,
                SpringResponseFit.InputChannel.RootTranslation, -1, overrideRepeatError);
            double? parentPos = ResolveRepeatErrorForWaveform(query,
                SpringResponseFit.InputChannel.ParentRotation, 1, overrideRepeatError);
            double? parentNeg = ResolveRepeatErrorForWaveform(query,
                SpringResponseFit.InputChannel.ParentRotation, -1, overrideRepeatError);
            double? releasePos = ResolveRepeatErrorForWaveform(query,
                SpringResponseFit.InputChannel.Release, 1, overrideRepeatError);
            double? releaseNeg = ResolveRepeatErrorForWaveform(query,
                SpringResponseFit.InputChannel.Release, -1, overrideRepeatError);
            return BuildDrivers(shape, rootAxisLocal, hipsHeadLength, momentumB,
                new[] { rootPos, rootNeg, parentPos, parentNeg, releasePos, releaseNeg });
        }

        internal static SpringResponseFit.Waveform[] BuildDrivers(SpringResponseFit.ChainShape shape,
            SpringVec3 rootAxisLocal, double? hipsHeadLength, double momentumB,
            double? repeatError95Percent)
        {
            return BuildDrivers(shape, rootAxisLocal, hipsHeadLength, momentumB,
                new[]
                {
                    repeatError95Percent, repeatError95Percent,
                    repeatError95Percent, repeatError95Percent,
                    repeatError95Percent, repeatError95Percent
                });
        }

        private static SpringResponseFit.Waveform[] BuildDrivers(SpringResponseFit.ChainShape shape,
            SpringVec3 rootAxisLocal, double? hipsHeadLength, double momentumB,
            IReadOnlyList<double?> perWaveformRepeatErrors)
        {
            if (shape == null) throw new ArgumentNullException(nameof(shape));
            int count = PulseFrames + ObservationFrames + 1;
            double step = SpringResponseFit.ReferenceStepSeconds;
            double chainLength = shape.ChainLengthMetres;
            double rootDistance = RootPulseHipsHeadRatio *
                (hipsHeadLength.HasValue && hipsHeadLength.Value > 0d ? hipsHeadLength.Value : chainLength);
            SpringVec3 axis = shape.LocalBoneAxis.NormalizedSafe();
            SpringVec3 tangentX = shape.LocalTangentX;
            SpringVec3 tangentY = shape.LocalTangentY;
            SpringVec3 translationAxis = rootAxisLocal.NormalizedSafe();
            if (translationAxis.Length <= 1e-12d) translationAxis = tangentX;
            SpringVec3 rotationAxis = (tangentX + tangentY).NormalizedSafe();
            SpringVec3 rotationTangent = SpringVec3.Cross(rotationAxis, axis);
            double b = IsFinite(momentumB) ? momentumB : 0d;
            double inputEnd = PulseFrames * step;
            int segmentCount = Math.Max(1, shape.SegmentLengthsMetres.Count);
            var result = new List<SpringResponseFit.Waveform>(6);

            foreach (int sign in new[] { 1, -1 })
            {
                var heads = new SpringVec3[count];
                for (int i = 0; i < count; i++) heads[i] = translationAxis * (sign * rootDistance * Pulse(i));
                var frames = new SpringResponseFit.Frame[count];
                for (int i = 0; i < count; i++)
                {
                    SpringVec3 input = KinematicInput(heads, i, b) * (-1d / chainLength);
                    frames[i] = new SpringResponseFit.Frame(i * step, heads[i], SpringQuat.Identity,
                        new PhysBoneAngleVector(SpringVec3.Dot(input, tangentX), SpringVec3.Dot(input, tangentY)),
                        default(PhysBoneAngleVector), SpringVec3.Zero);
                }
                result.Add(new SpringResponseFit.Waveform(SpringResponseFit.InputChannel.RootTranslation,
                    frames, inputEnd, 0d, default(PhysBoneAngleVector), default(PhysBoneAngleVector),
                    perWaveformRepeatErrors[result.Count]));
            }

            foreach (int sign in new[] { 1, -1 })
            {
                var angles = new double[count];
                var heads = new SpringVec3[count];
                var rotations = new SpringQuat[count];
                for (int i = 0; i < count; i++)
                {
                    angles[i] = sign * ParentPulseRadians * Pulse(i);
                    double half = angles[i] / 2d;
                    double sin = Math.Sin(half);
                    rotations[i] = new SpringQuat(rotationAxis.X * sin, rotationAxis.Y * sin,
                        rotationAxis.Z * sin, Math.Cos(half));
                    heads[i] = rotations[i].Rotate(shape.LeverArm);
                }
                var frames = new SpringResponseFit.Frame[count];
                for (int i = 0; i < count; i++)
                {
                    SpringVec3 input = KinematicInput(heads, i, b) * (-1d / chainLength) -
                                       rotationTangent * KinematicInput(angles, i, b);
                    frames[i] = new SpringResponseFit.Frame(i * step, SpringVec3.Zero, rotations[i],
                        new PhysBoneAngleVector(SpringVec3.Dot(input, tangentX), SpringVec3.Dot(input, tangentY)),
                        default(PhysBoneAngleVector), SpringVec3.Zero);
                }
                result.Add(new SpringResponseFit.Waveform(SpringResponseFit.InputChannel.ParentRotation,
                    frames, inputEnd, 0d, default(PhysBoneAngleVector), default(PhysBoneAngleVector),
                    perWaveformRepeatErrors[result.Count]));
            }

            double component = ReleaseAngleRadians / Math.Sqrt(2d);
            foreach (int sign in new[] { 1, -1 })
            {
                var initial = new PhysBoneAngleVector(sign * component, sign * component);
                var segmentInitial = new PhysBoneAngleVector[segmentCount];
                segmentInitial[0] = initial;
                var frames = new SpringResponseFit.Frame[count];
                for (int i = 0; i < count; i++)
                    frames[i] = new SpringResponseFit.Frame(i * step, SpringVec3.Zero, SpringQuat.Identity,
                        default(PhysBoneAngleVector), default(PhysBoneAngleVector), SpringVec3.Zero);
                result.Add(new SpringResponseFit.Waveform(SpringResponseFit.InputChannel.Release,
                    frames, 0d, 0d, initial, initial, perWaveformRepeatErrors[result.Count],
                    segmentInitial, segmentInitial));
            }
            return result.ToArray();
        }

        private static double Pulse(int frame) =>
            frame <= PulseFrames ? Math.Sin(Math.PI * frame / PulseFrames) : 0d;

        private static SpringVec3 KinematicInput(SpringVec3[] values, int index, double b)
        {
            SpringVec3 current = values[index];
            SpringVec3 next = index + 1 < values.Length ? values[index + 1] : current;
            SpringVec3 previous = index > 0 ? values[index - 1] : current;
            return (next - current) - (current - previous) * b;
        }

        private static double KinematicInput(double[] values, int index, double b)
        {
            double current = values[index];
            double next = index + 1 < values.Length ? values[index + 1] : current;
            double previous = index > 0 ? values[index - 1] : current;
            return (next - current) - b * (current - previous);
        }

        private static SpringResponseFit.CandidateEvaluation BestCandidate(SpringResponseFit.FitResult fit)
        {
            if (fit == null) return null;
            if (!fit.UsedLegacy && fit.Selected != null) return fit.Selected;
            return fit.Evaluations.Where(item => item != null && item.IsValid)
                .OrderBy(item => item.IsEligible ? 0 : 1)
                .ThenBy(item => item.ObjectiveMaximumE)
                .ThenBy(item => item.ObjectiveMeanE)
                .ThenBy(item => item.Center.NodeId)
                .FirstOrDefault() ?? fit.Legacy;
        }

        internal static bool IsAdoptableQuery(PhysBoneResponseQuery query)
        {
            return query != null && query.IsAdoptableByDefault &&
                   (query.IsDirectMeasurement || query.IsInRangeInterpolation) &&
                   (int)query.Confidence >= (int)PhysBoneResponseConfidence.Medium &&
                   !query.AnisotropyDetected && query.Poles.HasValue && query.Poles.Value.IsStable;
        }

        internal static bool IsFitCandidateAcceptable(PhysBoneResponseQuery query,
            bool stable, bool eligible, double legacyRootMaximumE,
            double legacyParentMaximumE, double legacyMeanE, double candidateRootMaximumE,
            double candidateParentMaximumE, double candidateMeanE)
        {
            return IsAdoptableQuery(query) && stable && eligible &&
                   IsFinalRecheckAcceptable(legacyRootMaximumE, legacyParentMaximumE,
                       legacyMeanE, candidateRootMaximumE, candidateParentMaximumE,
                       candidateMeanE, stable);
        }

        internal static bool IsFinalRecheckAcceptable(double legacyRootMaximumE,
            double legacyParentMaximumE, double legacyMeanE, double finalRootMaximumE,
            double finalParentMaximumE, double finalMeanE, bool stable)
        {
            if (!stable || !AllFinite(legacyRootMaximumE, legacyParentMaximumE, legacyMeanE,
                    finalRootMaximumE, finalParentMaximumE, finalMeanE)) return false;
            double tolerance = SpringResponseFit.MaximumRepeatError;
            bool noWorse = finalRootMaximumE <= legacyRootMaximumE + tolerance &&
                           finalParentMaximumE <= legacyParentMaximumE + tolerance &&
                           finalMeanE <= legacyMeanE + tolerance;
            bool improved = Math.Max(finalRootMaximumE, finalParentMaximumE) <
                            Math.Max(legacyRootMaximumE, legacyParentMaximumE) - tolerance ||
                            finalMeanE < legacyMeanE - tolerance;
            return noWorse && improved;
        }

        private static double MeanE(SpringResponseFit.CandidateEvaluation evaluation) =>
            (evaluation.RootTranslationMeanE + evaluation.ParentRotationMeanE) / 2d;

        // ------------------------------------------------------------------ apply / restore

        /// <summary>
        /// Writes per-segment coefficients and the center into the output spring. The tail joint
        /// (no segment) and the Legacy gravity directions stay untouched.
        /// </summary>
        internal static bool ApplyCandidate(ChainRecord record,
            IReadOnlyList<SpringResponseFit.Coefficients> segmentCoefficients,
            SpringResponseFit.CenterCandidate center)
        {
            int segmentCount = Math.Max(0, record.LegacyJoints.Count - 1);
            if (segmentCoefficients == null || segmentCount == 0 || segmentCoefficients.Count != segmentCount)
            {
                SetFallback(record, "fitFailed", "The selected coefficient set does not match the output segments.");
                return false;
            }
            var values = new float[segmentCount, 3];
            for (int segment = 0; segment < segmentCount; segment++)
            {
                SpringResponseFit.Coefficients coefficients = segmentCoefficients[segment];
                if (!TryFloat(coefficients.Stiffness, out values[segment, 0]) || values[segment, 0] < 0f ||
                    !TryFloat(coefficients.Drag, out values[segment, 1]) || values[segment, 1] < 0f ||
                    values[segment, 1] > 1f ||
                    !TryFloat(coefficients.Gravity, out values[segment, 2]) || values[segment, 2] < 0f)
                {
                    SetFallback(record, "fitFailed", "A selected coefficient cannot be represented in the VRM joint fields.");
                    return false;
                }
            }
            if (center.HasCenter && center.NodeId < 0)
            {
                SetFallback(record, "fitFailed", "The selected center has no node index.");
                return false;
            }

            if (center.HasCenter) record.Spring["center"] = center.NodeId;
            else record.Spring.Remove("center");
            for (int segment = 0; segment < segmentCount; segment++)
            {
                JObject joint = record.LegacyJoints[segment].Joint;
                joint["stiffness"] = values[segment, 0];
                joint["dragForce"] = values[segment, 1];
                joint["gravityPower"] = values[segment, 2];
            }
            record.IsCurrentlyApplied = true;
            record.Status = "PendingPostProcess";
            record.FallbackCode = null;
            record.FallbackDetail = string.Empty;
            return true;
        }

        internal static void RestoreLegacy(ChainRecord record)
        {
            foreach (LegacyJoint original in record.LegacyJoints)
            {
                RestoreProperty(original.Joint, "stiffness", original.StiffnessToken);
                RestoreProperty(original.Joint, "dragForce", original.DragToken);
                RestoreProperty(original.Joint, "gravityPower", original.GravityPowerToken);
                RestoreProperty(original.Joint, "gravityDir", original.GravityDirectionToken);
            }
            if (record.Spring != null)
            {
                if (record.LegacyCenterPresent) record.Spring["center"] = record.LegacyCenterToken?.DeepClone();
                else record.Spring.Remove("center");
            }
            record.IsCurrentlyApplied = false;
        }

        private static void RestoreProperty(JObject target, string name, JToken value)
        {
            if (target == null) return;
            if (value == null) target.Remove(name);
            else target[name] = value.DeepClone();
        }

        private static void RevertRecord(ChainRecord record, string code, string detail)
        {
            RestoreLegacy(record);
            record.WasReverted = true;
            record.Status = "RevertedLegacy";
            record.FallbackCode = string.IsNullOrEmpty(code) ? "postProcess" : code;
            record.FallbackDetail = detail ?? string.Empty;
        }

        // ------------------------------------------------------------------ post-processing (§4 step 4)

        internal static PostProcessSnapshot CapturePostProcessSnapshot(GlbBuilder glb, JObject springExtension)
        {
            if (glb == null) return null;
            var snapshot = new PostProcessSnapshot { Nodes = (JArray)glb.Nodes.DeepClone() };
            foreach (JObject skin in glb.Skins.OfType<JObject>())
            {
                if (!(skin["inverseBindMatrices"] is JValue accessor) || accessor.Type != JTokenType.Integer)
                    continue;
                int index = (int)accessor;
                if (!snapshot.InverseBindMatrices.ContainsKey(index))
                    snapshot.InverseBindMatrices[index] = glb.ReadValues(index, 16);
            }
            foreach (JObject spring in (springExtension?["springs"] as JArray)?.OfType<JObject>() ??
                                      Enumerable.Empty<JObject>())
            foreach (JObject joint in (spring["joints"] as JArray ?? new JArray()).OfType<JObject>())
            {
                JToken pending = joint[SpringGravityPrebend.PendingFalloffProperty];
                if (pending != null)
                    snapshot.PendingFalloffs.Add(new KeyValuePair<JObject, JToken>(joint, pending.DeepClone()));
            }
            return snapshot;
        }

        internal static void RestorePostProcessSnapshot(GlbBuilder glb, PostProcessSnapshot snapshot)
        {
            if (glb == null || snapshot == null) return;
            glb.Nodes.Clear();
            foreach (JToken node in snapshot.Nodes) glb.Nodes.Add(node.DeepClone());
            foreach (var pair in snapshot.InverseBindMatrices) glb.ReplaceFloats(pair.Key, pair.Value);
            foreach (var pending in snapshot.PendingFalloffs)
                if (pending.Key != null)
                    pending.Key[SpringGravityPrebend.PendingFalloffProperty] = pending.Value.DeepClone();
        }

        /// <summary>
        /// Applies the gravity prebend once with the experimental values on a trial report. If any
        /// chain fails the post-process re-check, its Legacy values are restored and the prebend is
        /// replayed from the pre-prebend snapshot, so reverted chains get the Legacy rest pose and
        /// inverse bind matrices again.
        /// </summary>
        private static void ApplyPrebendWithRollback(GlbBuilder glb, JObject vrm, JObject springs,
            VrmExportOptions options, AvatarReport report, Session session)
        {
            PostProcessSnapshot snapshot;
            try
            {
                snapshot = CapturePostProcessSnapshot(glb, springs);
            }
            catch (Exception exception)
            {
                foreach (ChainRecord record in session.Records.Where(item => item.IsCurrentlyApplied))
                {
                    RevertRecord(record, "postProcess", "The pre-prebend snapshot failed: " + exception.Message);
                    record.Rechecked = true;
                }
                SpringGravityPrebend.Apply(glb, vrm, springs, options, report);
                return;
            }

            JArray legacyPostNodes = null;
            JObject legacyPostSprings = null;
            try
            {
                legacyPostSprings = BuildLegacySpringsCopy(springs, session);
                SpringGravityPrebend.Apply(glb, vrm, legacyPostSprings, options, new AvatarReport());
                legacyPostNodes = (JArray)glb.Nodes.DeepClone();
            }
            catch (Exception)
            {
                legacyPostNodes = null;
                legacyPostSprings = null;
            }
            finally
            {
                RestorePostProcessSnapshot(glb, snapshot);
            }

            var trial = new AvatarReport();
            SpringGravityPrebend.Apply(glb, vrm, springs, options, trial);
            if (!RecheckApplied(session, glb.Nodes, legacyPostNodes, legacyPostSprings))
            {
                report.findings.AddRange(trial.findings);
                return;
            }
            RestorePostProcessSnapshot(glb, snapshot);
            SpringGravityPrebend.Apply(glb, vrm, springs, options, report);
            foreach (ChainRecord record in session.Records.Where(item => item.WasReverted))
                record.RestoredFromSnapshot = true;
        }

        private static JObject BuildLegacySpringsCopy(JObject springs, Session session)
        {
            var legacySprings = (JObject)springs.DeepClone();
            var originalArray = springs["springs"] as JArray;
            var legacyArray = legacySprings["springs"] as JArray;
            if (originalArray == null || legacyArray == null) return legacySprings;

            foreach (ChainRecord record in session.Records.Where(item => item.IsCurrentlyApplied))
            {
                int index = originalArray.IndexOf(record.Spring);
                if (index < 0 || index >= legacyArray.Count) continue;
                if (!(legacyArray[index] is JObject legacySpring)) continue;
                RestoreProperty(legacySpring, "center", record.LegacyCenterToken);
                var joints = legacySpring["joints"] as JArray;
                if (joints == null) continue;
                for (int segment = 0; segment < record.LegacyJoints.Count && segment < joints.Count; segment++)
                {
                    if (!(joints[segment] is JObject jointObj)) continue;
                    LegacyJoint legacyJoint = record.LegacyJoints[segment];
                    RestoreProperty(jointObj, "stiffness", legacyJoint.StiffnessToken);
                    RestoreProperty(jointObj, "dragForce", legacyJoint.DragToken);
                    RestoreProperty(jointObj, "gravityPower", legacyJoint.GravityPowerToken);
                    RestoreProperty(jointObj, "gravityDir", legacyJoint.GravityDirectionToken);
                }
            }
            return legacySprings;
        }

        /// <summary>Re-checks every applied chain on the final hierarchy; returns true if any reverted.</summary>
        internal static bool RecheckApplied(Session session, JArray nodes)
        {
            return RecheckApplied(session, nodes, null, null);
        }

        internal static bool RecheckApplied(Session session, JArray nodes, JArray legacyPostNodes,
            JObject legacyPostSprings)
        {
            if (session == null) return false;
            bool revertedAny = false;
            foreach (ChainRecord record in session.Records)
            {
                if (!record.IsCurrentlyApplied || record.Rechecked) continue;
                record.Rechecked = true;
                try
                {
                    bool acceptable = TryRecheckAppliedCandidate(record, nodes, legacyPostNodes,
                        legacyPostSprings, session, out JObject recheck, out string failureDetail);
                    record.FinalRecheck = recheck;
                    if (acceptable)
                    {
                        record.Status = "Applied";
                        continue;
                    }
                    RevertRecord(record, "postProcess", failureDetail);
                }
                catch (Exception exception)
                {
                    RevertRecord(record, "postProcess", exception.GetType().Name + ": " + exception.Message);
                }
                revertedAny = true;
            }
            return revertedAny;
        }

        internal static bool FinalizeAfterPostProcessing(Session session, JArray nodes, AvatarReport report)
        {
            if (session == null) return false;
            bool reverted = RecheckApplied(session, nodes);
            foreach (ChainRecord record in session.Records)
            {
                if (record.IsCurrentlyApplied || record.WasReverted) continue;
                if (string.IsNullOrEmpty(record.FallbackCode))
                {
                    if (session.Mode == SpringResponseFitMode.Experimental && !ExperimentalAdoptionEnabled)
                    {
                        SetFallback(record, ExperimentalDisabledReasonCode,
                            "Experimental spring response adoption is temporarily disabled until measured SDK input targets (F-002) and end-to-end post-process re-evaluation (F-006) are complete.");
                    }
                    else
                    {
                        record.Status = session.Mode == SpringResponseFitMode.Compare ? "Compared" : "Legacy";
                    }
                }
            }
            if (!session.FindingsAdded)
            {
                session.FindingsAdded = true;
                AddFindings(session, report);
            }
            return reverted;
        }

        private static bool TryRecheckAppliedCandidate(ChainRecord record, JArray nodes,
            JArray legacyPostNodes, JObject legacyPostSprings, Session session,
            out JObject result, out string failureDetail)
        {
            result = new JObject { ["acceptable"] = false };
            failureDetail = string.Empty;
            if (record.Applied == null || record.Fit?.Legacy == null || record.Query == null)
            {
                failureDetail = "The applied candidate, its Legacy baseline or the calibrated query is unavailable.";
                result["failure"] = failureDetail;
                return false;
            }
            var pose = new SpringRestPose(nodes ?? new JArray());
            if (!TryBuildGeometry(record, nodes, pose, out Geometry geometry, out _, out string shapeFailure))
            {
                failureDetail = "Final chain shape: " + shapeFailure;
                result["failure"] = failureDetail;
                return false;
            }
            SpringResponseFit.CenterCandidate center = record.Applied.Center;
            if (center.HasCenter)
            {
                if (center.NodeId < 0 || center.NodeId >= nodes.Count)
                {
                    failureDetail = "The applied center is outside the final hierarchy.";
                    result["failure"] = failureDetail;
                    return false;
                }
                SpringVec3 offset = ToSpringVec(geometry.InverseParent *
                    (pose.Matrix(center.NodeId).MultiplyPoint3x4(Vector3.zero) - geometry.Pivot));
                center = new SpringResponseFit.CenterCandidate(center.NodeId, center.Kind, true,
                    center.TransportsRootTranslation, center.TransportsParentRotation,
                    center.IsFixedByExplicitSetting, offset);
            }
            int segmentCount = record.LegacyJoints.Count - 1;
            var current = new SpringResponseFit.Coefficients[segmentCount];
            for (int segment = 0; segment < segmentCount; segment++)
            {
                if (!TryReadCoefficients(record.LegacyJoints[segment].Joint, out current[segment]))
                {
                    failureDetail = "A final joint coefficient is missing or outside the VRM range.";
                    result["failure"] = failureDetail;
                    return false;
                }
            }

            JArray effectiveLegacyNodes = legacyPostNodes ?? nodes;
            var legacyPose = new SpringRestPose(effectiveLegacyNodes ?? new JArray());
            Geometry legacyGeometry = geometry;
            if (legacyPostNodes != null &&
                !TryBuildGeometry(record, effectiveLegacyNodes, legacyPose, out legacyGeometry, out _,
                    out string legacyShapeFailure))
            {
                failureDetail = "Final Legacy chain shape: " + legacyShapeFailure;
                result["failure"] = failureDetail;
                return false;
            }

            SpringResponseFit.CenterCandidate legacyCenter = record.LegacyCenter;
            if (legacyCenter.HasCenter)
            {
                if (legacyCenter.NodeId < 0 || legacyCenter.NodeId >= effectiveLegacyNodes.Count)
                {
                    failureDetail = "The Legacy center is outside the final hierarchy.";
                    result["failure"] = failureDetail;
                    return false;
                }
                SpringVec3 legacyOffset = ToSpringVec(legacyGeometry.InverseParent *
                    (legacyPose.Matrix(legacyCenter.NodeId).MultiplyPoint3x4(Vector3.zero) -
                     legacyGeometry.Pivot));
                legacyCenter = new SpringResponseFit.CenterCandidate(legacyCenter.NodeId,
                    legacyCenter.Kind, true, legacyCenter.TransportsRootTranslation,
                    legacyCenter.TransportsParentRotation, legacyCenter.IsFixedByExplicitSetting,
                    legacyOffset);
            }

            SpringResponseFit.Coefficients[] legacyCurrent = record.LegacySegmentCoefficients;
            if (legacyPostSprings != null &&
                TryFindMatchingSpring(legacyPostSprings, record, out JObject legacySpringObj))
            {
                var legacyJoints = legacySpringObj["joints"] as JArray;
                if (legacyJoints != null && legacyJoints.Count > segmentCount)
                {
                    var readLegacy = new SpringResponseFit.Coefficients[segmentCount];
                    bool allValid = true;
                    for (int segment = 0; segment < segmentCount; segment++)
                    {
                        if (!TryReadCoefficients(legacyJoints[segment] as JObject, out readLegacy[segment]))
                        {
                            allValid = false;
                            break;
                        }
                    }
                    if (allValid) legacyCurrent = readLegacy;
                }
            }

            SpringResponseFit.Waveform[] candidateDrivers = BuildDrivers(geometry.Shape,
                geometry.RootAxisLocal, record.HipsHeadLength, record.Query.B ?? 0d,
                record.Query, session.RepeatErrorOverride);
            SpringResponseFit.Target candidateTarget = SpringResponseFit.CreateTargetFromQuery(
                session.SdkVersion, record.Query, candidateDrivers, geometry.Shape);

            SpringResponseFit.Waveform[] legacyDrivers = BuildDrivers(legacyGeometry.Shape,
                legacyGeometry.RootAxisLocal, record.HipsHeadLength, record.Query.B ?? 0d,
                record.Query, session.RepeatErrorOverride);
            SpringResponseFit.Target legacyTarget = SpringResponseFit.CreateTargetFromQuery(
                session.SdkVersion, record.Query, legacyDrivers, legacyGeometry.Shape);

            SpringResponseFit.PostProcessComparisonResult comparison =
                SpringResponseFit.ComparePostProcessedCandidate(
                    legacyTarget, legacyGeometry.Shape, legacyCurrent, legacyCenter,
                    candidateTarget, geometry.Shape, current, center);

            if (comparison.CandidateEvaluation != null)
            {
                var finalErrors = new JArray();
                foreach (double err in comparison.CandidateEvaluation.WaveformErrors)
                    finalErrors.Add(FiniteToken(err));
                result["finalWaveformErrors"] = finalErrors;
                result["finalRootTransMaximumE"] =
                    FiniteToken(comparison.CandidateEvaluation.RootTranslationMaximumE);
                result["finalParentRotMaximumE"] =
                    FiniteToken(comparison.CandidateEvaluation.ParentRotationMaximumE);
                result["finalMeanE"] = FiniteToken(MeanE(comparison.CandidateEvaluation));
            }
            if (comparison.LegacyEvaluation != null)
            {
                var legacyErrors = new JArray();
                foreach (double err in comparison.LegacyEvaluation.WaveformErrors)
                    legacyErrors.Add(FiniteToken(err));
                result["legacyPostWaveformErrors"] = legacyErrors;
            }
            var thresholds = new JArray();
            if (comparison.LegacyEvaluation != null)
            {
                for (int i = 0; i < candidateTarget.Waveforms.Count &&
                                i < comparison.LegacyEvaluation.WaveformErrors.Count; i++)
                {
                    double? tol = candidateTarget.Waveforms[i].RepeatError95Percent;
                    thresholds.Add(tol.HasValue
                        ? FiniteToken(comparison.LegacyEvaluation.WaveformErrors[i] + tol.Value)
                        : JValue.CreateNull());
                }
            }
            result["thresholds"] = thresholds;
            result["centerNodeId"] = center.HasCenter
                ? (JToken)new JValue(center.NodeId)
                : JValue.CreateNull();
            result["usedPostProcessedLegacy"] = legacyPostNodes != null;
            result["acceptable"] = comparison.Acceptable;
            if (!comparison.Acceptable)
            {
                failureDetail = comparison.FailureDetail;
                result["failure"] = failureDetail;
            }
            return comparison.Acceptable;
        }

        private static bool TryFindMatchingSpring(JObject springsRoot, ChainRecord record,
            out JObject springObject)
        {
            springObject = null;
            if (!(springsRoot?["springs"] is JArray array)) return false;
            foreach (JObject candidate in array.OfType<JObject>())
            {
                var joints = candidate["joints"] as JArray;
                if (joints == null || joints.Count != record.JointNodes.Length) continue;
                bool match = true;
                for (int i = 0; i < record.JointNodes.Length; i++)
                {
                    int nodeId = (int?)joints[i]?["node"] ?? -1;
                    if (nodeId != record.JointNodes[i])
                    {
                        match = false;
                        break;
                    }
                }
                if (match)
                {
                    springObject = candidate;
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// E = RMS(y_VRM − y_PB)/S + 0.5·|peak_VRM − peak_PB|/S (design §4 step 3). SpringResponseFit
        /// keeps its own evaluator private, so the final re-check repeats the formula here.
        /// </summary>
        internal static double MeasureE(SpringResponseFit.Waveform waveform,
            IReadOnlyList<SpringVec3> output, double chainLength)
        {
            if (waveform == null || output == null || output.Count != waveform.Frames.Count ||
                output.Count == 0 || !IsFinite(chainLength) || chainLength <= 0d)
                return double.PositiveInfinity;
            double sumSquares = 0d;
            double peakTarget = 0d;
            double peakOutput = 0d;
            for (int i = 0; i < output.Count; i++)
            {
                SpringVec3 target = waveform.Frames[i].TargetNormalizedOffset;
                SpringVec3 difference = output[i] - target;
                if (!difference.IsFinite || !target.IsFinite) return double.PositiveInfinity;
                sumSquares += difference.LengthSquared;
                peakTarget = Math.Max(peakTarget, target.Length);
                peakOutput = Math.Max(peakOutput, output[i].Length);
            }
            double epsilon = Math.Max(waveform.NoiseFloorNormalized * 3d,
                SpringResponseFit.MinimumRestDisplacementMetres / chainLength);
            double scale = peakTarget > epsilon ? peakTarget : epsilon;
            double rms = Math.Sqrt(sumSquares / output.Count);
            return rms / scale + 0.5d * Math.Abs(peakOutput - peakTarget) / scale;
        }

        private static bool TryReadCoefficients(JObject joint, out SpringResponseFit.Coefficients coefficients)
        {
            coefficients = default(SpringResponseFit.Coefficients);
            double stiffness = ReadNumber(joint?["stiffness"], double.NaN);
            double drag = ReadNumber(joint?["dragForce"], double.NaN);
            double gravity = ReadNumber(joint?["gravityPower"], 0d);
            if (!AllFinite(stiffness, drag, gravity) || stiffness < 0d || gravity < 0d || drag < 0d || drag > 1d)
                return false;
            coefficients = new SpringResponseFit.Coefficients(stiffness, drag, gravity);
            return true;
        }

        // ------------------------------------------------------------------ extra Legacy records

        private static void AddFixedRecords(Session session, AvatarReport report, ref int nextChainId)
        {
            foreach (Finding finding in report?.findings ?? new List<Finding>())
            {
                if (finding == null || finding.code != "SPRING_CHAIN_FIXED") continue;
                var record = new ChainRecord
                {
                    ChainId = nextChainId++,
                    SourceKind = "FixedPhysBoneChain",
                    Label = finding.path ?? string.Empty
                };
                SetFallback(record, "fixed", "The existing Legacy fixed-chain policy omitted this chain.");
                session.Records.Add(record);
            }
        }

        private static void AddDynamicBoneRecords(Session session, GameObject root,
            Dictionary<Transform, int> ids, ref int nextChainId)
        {
            if (!root) return;
            foreach (Component component in root.GetComponentsInChildren<Component>(true))
            {
                if (!component || !string.Equals(component.GetType().Name, "DynamicBone",
                        StringComparison.Ordinal))
                    continue;
                var record = new ChainRecord
                {
                    ChainId = nextChainId++,
                    FirstNodeId = ids != null && ids.TryGetValue(component.transform, out int id) ? id : -1,
                    SourceKind = "DynamicBone",
                    Label = AvatarIds.Label(root.transform, component.transform)
                };
                SetFallback(record, "dynamicBone", "A Dynamic Bone component is not a calibrated VRC PhysBone source.");
                session.Records.Add(record);
            }
        }

        private static void SetFallback(ChainRecord record, string code, string detail)
        {
            if (!string.IsNullOrEmpty(record.FallbackCode)) return;
            ForceFallback(record, code, detail);
        }

        private static void ForceFallback(ChainRecord record, string code, string detail)
        {
            record.FallbackCode = string.IsNullOrEmpty(code) ? "fitFailed" : code;
            record.FallbackDetail = detail ?? string.Empty;
            record.Status = "Legacy";
        }

        // ------------------------------------------------------------------ report and sidecar

        private static void AddFindings(Session session, AvatarReport report)
        {
            if (report == null) return;
            if (session.Mode == SpringResponseFitMode.Experimental && !ExperimentalAdoptionEnabled)
            {
                report.Add(Severity.Info, "SPRING_RESPONSE_FIT_EXPERIMENTAL_DISABLED", string.Empty,
                    Localizer.Format("message.SPRING_RESPONSE_FIT_EXPERIMENTAL_DISABLED",
                        ExperimentalDisabledReasonCode,
                        Localizer.Get("springFit.reason." + ExperimentalDisabledReasonCode)));
            }
            foreach (ChainRecord record in session.Records)
            {
                SpringResponseFit.Coefficients legacy = record.LegacySegmentCoefficients.Length > 0
                    ? record.LegacySegmentCoefficients[0]
                    : record.LegacyJoints.Count > 0
                        ? record.LegacyJoints[0].Coefficients
                        : new SpringResponseFit.Coefficients(double.NaN, double.NaN, double.NaN);
                SpringResponseFit.CandidateEvaluation best = record.Best;
                SpringResponseFit.CandidateEvaluation legacyEvaluation = record.Fit?.Legacy;
                string reason = string.IsNullOrEmpty(record.FallbackCode)
                    ? Localizer.Get("springFit.reason.none")
                    : Localizer.Get("springFit.reason." + record.FallbackCode);
                string decision;
                if (session.Mode == SpringResponseFitMode.Compare)
                    decision = string.IsNullOrEmpty(record.FallbackCode)
                        ? Localizer.Get("springFit.decision.compare")
                        : Localizer.Format("springFit.decision.compareFallback", reason);
                else if (record.IsCurrentlyApplied)
                    decision = Localizer.Get("springFit.decision.applied");
                else if (record.WasReverted)
                    decision = Localizer.Format("springFit.decision.revertedReason", reason);
                else
                    decision = Localizer.Format("springFit.decision.experimentalLegacy", reason);
                string lookup = Localizer.Get("springFit.lookup." +
                    (record.Query == null ? "NotQueried" : record.Query.Source.ToString()));
                string legacyCenter = record.LegacyCenterPresent
                    ? Localizer.Format("springFit.center.node", record.LegacyCenterNodeId)
                    : Localizer.Get("springFit.center.none");
                string bestCenter = best == null
                    ? "n/a"
                    : best.Center.HasCenter
                        ? Localizer.Format("springFit.center.node", best.Center.NodeId)
                        : Localizer.Get("springFit.center.none");
                Vector3 gravityDirection = record.GravityDirectionWorld;
                string message = Localizer.Format("message.SPRING_RESPONSE_FIT_CHAIN",
                    FormatNumber(legacy.Stiffness), FormatNumber(legacy.Drag),
                    FormatGravity(legacy.Gravity, gravityDirection), legacyCenter,
                    best == null ? "n/a" : FormatNumber(best.Coefficients.Stiffness),
                    best == null ? "n/a" : FormatNumber(best.Coefficients.Drag),
                    best == null ? "n/a" : FormatGravity(best.Coefficients.Gravity, gravityDirection),
                    bestCenter,
                    FormatNumber(legacyEvaluation?.RootTranslationMaximumE),
                    FormatNumber(best?.RootTranslationMaximumE),
                    FormatNumber(legacyEvaluation?.ParentRotationMaximumE),
                    FormatNumber(best?.ParentRotationMaximumE), lookup, decision);
                string path = !string.IsNullOrEmpty(record.Label)
                    ? record.Label
                    : "chain:" + record.ChainId.ToString(CultureInfo.InvariantCulture);
                report.Add(Severity.Info, "SPRING_RESPONSE_FIT", path, message);
            }
        }

        private static string Serialize(Session session)
        {
            var chains = new JArray();
            foreach (ChainRecord record in session.Records)
                chains.Add(ChainToJson(record, session.SdkVersion));
            return new JObject
            {
                ["schemaVersion"] = 1,
                ["mode"] = session.Mode.ToString(),
                ["sdkVersion"] = session.SdkVersion,
                ["timeStepSeconds"] = SpringResponseFit.ReferenceStepSeconds,
                ["tableFile"] = string.IsNullOrEmpty(session.TablePath)
                    ? JValue.CreateNull()
                    : new JValue(Path.GetFileName(session.TablePath)),
                ["tableFailureCode"] = session.TableFailureCode ?? string.Empty,
                ["repeatErrorMeasured"] = session.RepeatErrorMeasured,
                ["hasExperimentalChanges"] = session.HasApplied,
                ["experimentalAdoptionEnabled"] = ExperimentalAdoptionEnabled,
                ["experimentalDisabledReasonCode"] = !ExperimentalAdoptionEnabled &&
                    session.Mode == SpringResponseFitMode.Experimental
                    ? (JToken)new JValue(ExperimentalDisabledReasonCode)
                    : JValue.CreateNull(),
                ["experimentalDisabledReason"] = !ExperimentalAdoptionEnabled &&
                    session.Mode == SpringResponseFitMode.Experimental
                    ? (JToken)new JValue(Localizer.Get("springFit.reason." + ExperimentalDisabledReasonCode))
                    : JValue.CreateNull(),
                ["inputs"] = new JObject
                {
                    ["pulseFrames"] = PulseFrames,
                    ["observationFrames"] = ObservationFrames,
                    ["rootPulseHipsHeadRatio"] = RootPulseHipsHeadRatio,
                    ["parentPulseDegrees"] = ParentPulseRadians * 180d / Math.PI,
                    ["releaseAngleRadians"] = ReleaseAngleRadians,
                    ["sourceInputModel"] = "inertial-tail estimate from the identified (a, b) recurrence; unverified against an SDK capture"
                },
                ["nodeIndexSpace"] = "exportTime* fields use the node indices before output node reduction; final* fields are read from the written VRMC_springBone.",
                ["chains"] = chains
            }.ToString(Formatting.Indented);
        }

        private static JObject ChainToJson(ChainRecord record, string sdkVersion)
        {
            var legacyCoefficients = new JArray();
            for (int i = 0; i < record.LegacyJoints.Count; i++)
                legacyCoefficients.Add(CoefficientsJson(i, record.LegacyJoints[i].Coefficients));
            var legacy = new JObject
            {
                ["centerNodeId"] = record.LegacyCenterPresent
                    ? (JToken)new JValue(record.LegacyCenterNodeId)
                    : JValue.CreateNull(),
                ["coefficientsByJoint"] = legacyCoefficients
            };
            if (record.Fit?.Legacy != null) AddEvaluationMetrics(legacy, record.Fit.Legacy);

            JObject best = null;
            if (record.Best != null)
            {
                var coefficients = new JArray();
                for (int i = 0; i < record.Best.SegmentCoefficients.Count; i++)
                    coefficients.Add(CoefficientsJson(i, record.Best.SegmentCoefficients[i]));
                best = new JObject
                {
                    ["centerNodeId"] = record.Best.Center.HasCenter
                        ? (JToken)new JValue(record.Best.Center.NodeId)
                        : JValue.CreateNull(),
                    ["centerKind"] = record.Best.Center.Kind.ToString(),
                    ["coefficientsBySegment"] = coefficients,
                    ["stable"] = record.Best.IsStable,
                    ["eligible"] = record.Best.IsEligible
                };
                AddEvaluationMetrics(best, record.Best);
            }

            JObject fit = null;
            if (record.Fit != null)
            {
                fit = SpringResponseFitReport.Create(record.ChainId, record.Fit, sdkVersion).ToJson();
                if (fit["evaluations"] is JArray evaluations)
                {
                    fit["evaluationCount"] = evaluations.Count;
                    fit.Remove("evaluations");
                }
            }

            JToken settingsKey = JValue.CreateNull();
            if (record.SettingsKey.HasValue)
            {
                PhysBoneSettingsKey key = record.SettingsKey.Value;
                settingsKey = new JObject
                {
                    ["sdkVersion"] = key.SdkVersion,
                    ["version"] = key.Version.ToString(),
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

            JToken segments = JValue.CreateNull();
            if (record.Shape != null)
            {
                double chainLength = record.Shape.ChainLengthMetres;
                segments = new JObject
                {
                    ["chainLengthMetres"] = FiniteToken(chainLength),
                    ["segmentLengthsMetres"] = new JArray(record.Shape.SegmentLengthsMetres.Select(FiniteToken)),
                    ["segmentLengthRatios"] = new JArray(record.Shape.SegmentLengthsMetres
                        .Select(length => FiniteToken(length / chainLength))),
                    ["leverArmMetres"] = FiniteToken(record.Shape.LeverArm.Length),
                    ["leverArmRatio"] = FiniteToken(record.Shape.LeverArm.Length / chainLength),
                    ["scalingFactor"] = FiniteToken(record.Shape.ScalingFactor),
                    ["hipsHeadLengthMetres"] = record.HipsHeadLength.HasValue
                        ? FiniteToken(record.HipsHeadLength.Value)
                        : JValue.CreateNull(),
                    ["chainToHipsHeadRatio"] = record.HipsHeadLength.HasValue
                        ? FiniteToken(chainLength / record.HipsHeadLength.Value)
                        : JValue.CreateNull(),
                    ["attachmentNodeId"] = record.AttachmentNodeId
                };
            }

            int finalFirst = -1;
            JToken finalCenter = JValue.CreateNull();
            if (record.Spring != null)
            {
                finalFirst = ReadInt((record.Spring["joints"] as JArray)?.FirstOrDefault()?["node"]);
                if (record.Spring["center"] != null) finalCenter = record.Spring["center"].DeepClone();
            }

            return new JObject
            {
                ["chainId"] = record.ChainId,
                ["springName"] = record.SpringName,
                ["label"] = record.Label,
                ["exportTimeFirstNodeId"] = record.FirstNodeId >= 0
                    ? (JToken)new JValue(record.FirstNodeId)
                    : JValue.CreateNull(),
                ["firstNodeName"] = record.FirstNodeName,
                ["finalFirstNodeId"] = finalFirst >= 0 ? (JToken)new JValue(finalFirst) : JValue.CreateNull(),
                ["finalCenterNodeId"] = finalCenter,
                ["sourceKind"] = record.SourceKind,
                ["hasLimitOrColliders"] = record.HasLimitOrColliders,
                ["settingsKey"] = settingsKey,
                ["tableLookup"] = record.Query == null ? "NotQueried" : record.Query.Source.ToString(),
                ["lookupFailure"] = record.Query == null || record.Query.Failure == PhysBoneResponseFailure.None
                    ? string.Empty
                    : record.Query.Failure + ": " + record.Query.FailureReason,
                ["confidence"] = record.Query == null ? "NotQueried" : record.Query.Confidence.ToString(),
                ["targetA"] = record.Query?.A.HasValue == true ? FiniteToken(record.Query.A.Value) : JValue.CreateNull(),
                ["targetB"] = record.Query?.B.HasValue == true ? FiniteToken(record.Query.B.Value) : JValue.CreateNull(),
                ["geometry"] = segments,
                ["legacy"] = legacy,
                ["bestCandidate"] = best,
                ["fit"] = fit,
                ["experimentalStatus"] = record.Status,
                ["applied"] = record.IsCurrentlyApplied,
                ["reverted"] = record.WasReverted,
                ["restoredFromSnapshot"] = record.RestoredFromSnapshot,
                ["fallbackReasonCode"] = record.FallbackCode ?? string.Empty,
                ["fallbackDetail"] = record.FallbackDetail ?? string.Empty,
                ["postProcessRecheck"] = record.FinalRecheck
            };
        }

        private static JObject CoefficientsJson(int index, SpringResponseFit.Coefficients coefficients)
        {
            return new JObject
            {
                ["index"] = index,
                ["stiffness"] = FiniteToken(coefficients.Stiffness),
                ["drag"] = FiniteToken(coefficients.Drag),
                ["gravity"] = FiniteToken(coefficients.Gravity)
            };
        }

        private static void AddEvaluationMetrics(JObject target, SpringResponseFit.CandidateEvaluation evaluation)
        {
            target["valid"] = evaluation.IsValid;
            target["rootTransMaximumE"] = FiniteToken(evaluation.RootTranslationMaximumE);
            target["rootTransMeanE"] = FiniteToken(evaluation.RootTranslationMeanE);
            target["parentRotMaximumE"] = FiniteToken(evaluation.ParentRotationMaximumE);
            target["parentRotMeanE"] = FiniteToken(evaluation.ParentRotationMeanE);
            target["releaseMaximumE"] = FiniteToken(evaluation.ReleaseMaximumE);
            target["objectiveMaximumE"] = FiniteToken(evaluation.ObjectiveMaximumE);
            target["objectiveMeanE"] = FiniteToken(evaluation.ObjectiveMeanE);
            target["waveformErrors"] = new JArray(evaluation.WaveformErrors.Select(FiniteToken));
            target["rejectionReasons"] = new JArray(evaluation.RejectionReasons);
        }

        // ------------------------------------------------------------------ helpers

        private static string FormatNumber(double? value) =>
            value.HasValue && IsFinite(value.Value)
                ? value.Value.ToString("G5", CultureInfo.InvariantCulture)
                : "n/a";

        // Signed like the PhysBone gravity: positive pulls along -Y (down) in the output frame.
        private static string FormatGravity(double value, Vector3 direction)
        {
            if (!IsFinite(value)) return "n/a";
            double sign = direction.y > 0f ? -1d : 1d;
            return (value * sign).ToString("G5", CultureInfo.InvariantCulture);
        }

        private static JToken FiniteToken(double value) =>
            double.IsNaN(value) || double.IsInfinity(value) ? JValue.CreateNull() : new JValue(value);

        private static string NodeName(JArray nodes, int index) =>
            nodes != null && index >= 0 && index < nodes.Count
                ? (string)nodes[index]?["name"] ?? string.Empty
                : string.Empty;

        private static int ReadInt(JToken token)
        {
            if (token == null || token.Type != JTokenType.Integer) return -1;
            long value = token.Value<long>();
            return value < 0 || value > int.MaxValue ? -1 : (int)value;
        }

        private static double ReadNumber(JToken token, double fallback)
        {
            if (token == null || (token.Type != JTokenType.Float && token.Type != JTokenType.Integer))
                return fallback;
            double value = token.Value<double>();
            return IsFinite(value) ? value : fallback;
        }

        private static Vector3 ReadVector(JToken token, Vector3 fallback)
        {
            if (!(token is JArray values) || values.Count < 3) return fallback;
            double x = ReadNumber(values[0], double.NaN);
            double y = ReadNumber(values[1], double.NaN);
            double z = ReadNumber(values[2], double.NaN);
            return AllFinite(x, y, z) ? new Vector3((float)x, (float)y, (float)z) : fallback;
        }

        private static SpringVec3 ToSpringVec(Vector3 value) => new SpringVec3(value.x, value.y, value.z);

        private static bool TryFloat(double value, out float result)
        {
            result = 0f;
            if (!IsFinite(value) || value > float.MaxValue || value < -float.MaxValue) return false;
            result = (float)value;
            return IsFinite(result);
        }

        private static bool InRange(float value, float minimum, float maximum) =>
            IsFinite(value) && value >= minimum && value <= maximum;

        private static bool IsFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

        private static bool IsFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);

        private static bool AllFinite(params double[] values) => values.All(IsFinite);
    }
}
