using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEngine;

namespace AvatarTransmute.Vrm.Vrm0Spec
{
    /// <summary>
    /// SPR-STILL2: one candidate pipeline for VRM 0.x centers (enumerate candidates -> pass/fail ->
    /// minimum error). Every candidate is simulated on four rotation probes (waist/head 30 deg over
    /// 0.4 s and 0.2 s, 1 Hz +/-15 deg, 2 Hz +/-8 deg) and on the 16 locomotion flow probes with the
    /// final colliders. Error is the RMS angular difference from the PhysBone reference on both.
    /// A candidate is accepted only when the flow test passes, its largest swing is not 10 deg larger
    /// than the reference on any probe, and its largest angle-limit excess is at most 10 deg.
    /// </summary>
    internal static class SpringCenterSelection
    {
        internal const float Pulse30Degrees = 30f;
        internal const int Hips30RiseFrames = 24, Hips30FallStart = 48, Hips30Frames = 120;
        internal const int Turn30RiseFrames = 12, Turn30FallStart = 36, Turn30Frames = 120;
        internal const float Sway15Degrees = 15f; internal const int Sway15Frames = 180;
        internal const float Nod8Degrees = 8f; internal const int Nod8Frames = 120;

        /// <summary>Candidates swinging 10 deg more than the original, or exceeding the limit by 10 deg, are rejected.</summary>
        internal const float MaxSwingExcessDegrees = 10f, MaxLimitExcessDegrees = 10f;
        /// <summary>Combined error weights: rotation probes and locomotion probes count equally.</summary>
        internal const float RotationErrorWeight = 0.5f, FlowErrorWeight = 0.5f;
        /// <summary>Score also adds the average per-motion swing difference |candidate peak - reference peak|.</summary>
        internal const float SwingDifferenceWeight = 0.5f;
        /// <summary>At Immobile >= 0.95 an AllMotion particle is practically locked to its parent bone.</summary>
        internal const float AllMotionKeepParentImmobile = 0.95f;
        /// <summary>Static rest is simulated for 6 s at 60 Hz so gravity and colliders settle before the last frame.</summary>
        internal const int RestSettleFrames = 360;
        /// <summary>A candidate may not worsen |restOffset - restReference| by more than 1 deg from the current setting.</summary>
        internal const float RestWorseningMarginDegrees = 1f;
        /// <summary>Keep an accepted current result unless the score improves by at least 0.05 deg.</summary>
        internal const float KeepCurrentMarginDegrees = 0.05f;
        /// <summary>A stopped current swing (<0.5x a reference >= 2 deg) is replaced by a 0.5..2x accepted
        /// candidate whose score is within +0.25 deg of the current score.</summary>
        internal const float StoppedReferenceMinDegrees = 2f, StoppedRatioMin = 0.5f, StoppedRatioMax = 2f;
        internal const float StoppedRecoveryMarginDegrees = 0.25f;
        /// <summary>SPR-STILL3: picking a gravity strength for the static rest pose may not raise the
        /// rotation/flow selection score by more than this; if it must, the static rest pose wins and
        /// the conflict is reported.</summary>
        internal const float RestResponsivenessMarginDegrees = 0.5f;
        /// <summary>Rest directional differences below this are treated as ties.</summary>
        internal const float RestImprovementToleranceDegrees = 0.05f;
        /// <summary>When static rest decides the candidate, rest differences up to 1 deg are a tie
        /// and the best response score among them wins.</summary>
        internal const float RestPriorityTieWindowDegrees = RestWorseningMarginDegrees;
        /// <summary>Verification switch: use settled-pose swing in S_rot instead of rest-pose peak
        /// (tested false/true on 320 chains; false has the lower mean score with equal motion ratio).</summary>
        internal static bool UseSettledSwingForScore = false;
        /// <summary>Gravity is refitted only when the fitted gravity already misses the settled rest
        /// pose by more than the 1 deg static tolerance; smaller differences are not visible.</summary>
        internal const float RestGravityMinErrorDegrees = RestWorseningMarginDegrees;
        /// <summary>Static rest only overrides the score response margin when it improves the rest
        /// direction error by more than the same 1 deg tolerance.</summary>
        internal const float RestPriorityMinGainDegrees = RestWorseningMarginDegrees;
        /// <summary>Deterministic gravity fractions of the profile cap tried before the local refinement.</summary>
        internal static readonly float[] GravityRestFractions = { 0f, 0.1f, 0.3f, 0.6f, 1f };
        internal const int GravityRestRefineIterations = 12;
        internal const float GravityRestRefineTolerance = 0.01f;
        /// <summary>Verification hook: reproduces the SPR-STILL2 selection without rest/gravity candidates.</summary>
        internal static bool DisableRestGravityForComparison;
        /// <summary>Verification hook: reproduces the previous SPR-STILL3 selection before F1-F4.</summary>
        internal static bool PreviousStill3ForComparison;

        /// <summary>Deterministic coarse grid (fractions of the stiffness and drag range) and pattern refinement.</summary>
        internal static readonly float[] GridStiffnessFractions = { 0.08f, 0.85f };
        internal static readonly float[] GridDragFractions = { 0.15f, 0.9f };
        internal const int RefineRounds = 1;
        internal const float RefineStartStep = 0.7f, RefineStepDecay = 0.5f;

        internal sealed class Candidate
        {
            public string label;
            public Vrm0SpringParams parameters;
            public float rotationError, flowError, combinedError;
            public float rotationSwingError, rotationSettledSwingError, flowSwingError;
            public float restOffset, restReference, restDirectionError, restDirectionRms;
            public bool restGravityRefit, restPriorityConflict, hasSettledSwingMetrics, stiffnessBinarySearch;
            public float maxSwingExcess, maxLimitExcess;
            public float rotationPeakDegrees, rotationReferencePeakDegrees;
            public float rotationSwingDegrees, rotationReferenceSwingDegrees;
            public bool flowSafe, swingOk, limitOk, restOk, accepted, flowComplete = true, pruned;
            public string rejection;
            public SpringLocomotionGuard.FlowResult flow;
        }

        internal sealed class Result
        {
            public Vrm0SpringParams parameters;
            public string selected;
            public bool changedCenter, stillUnsafe, flowSafe, restConflict;
            public SpringLocomotionGuard.FlowResult before, after;
            public readonly List<Candidate> candidates = new List<Candidate>();
            public float rotationError, flowError, combinedError, restOffset, restReference;
            public float restDirectionError, rotationSwing, rotationReferenceSwing;
            public int stiffnessBinarySearches;
            public bool stiffnessBinarySearch;
            public string rejection;

            internal void Take(Candidate c, string label)
            {
                parameters = c.parameters;
                selected = label;
                flowSafe = c.flowSafe;
                rotationError = c.rotationError;
                flowError = c.flowError;
                combinedError = c.combinedError;
                restOffset = c.restOffset;
                restReference = c.restReference;
                restDirectionError = c.restDirectionError;
                rotationSwing = c.rotationSwingDegrees;
                rotationReferenceSwing = c.rotationReferenceSwingDegrees;
                stiffnessBinarySearch = c.stiffnessBinarySearch;
                rejection = c.rejection;
            }
        }

        internal static SpringLocomotionGuard.GuardCandidateDiagnostic ToDiagnostic(Candidate c) =>
            new SpringLocomotionGuard.GuardCandidateDiagnostic
            {
                label = c.label,
                center = c.parameters.center,
                stiffness = c.parameters.stiffness,
                drag = c.parameters.drag,
                gravityPower = c.parameters.gravityPower,
                rotationError = c.rotationError,
                flowError = c.flowError,
                combinedError = c.combinedError,
                rotationSwingError = c.rotationSwingError,
                rotationSettledSwingError = c.rotationSettledSwingError,
                flowSwingError = c.flowSwingError,
                restOffset = c.restOffset,
                restReference = c.restReference,
                restDirectionError = c.restDirectionError,
                restDirectionRms = c.restDirectionRms,
                restGravityRefit = c.restGravityRefit,
                restPriorityConflict = c.restPriorityConflict,
                stiffnessBinarySearch = c.stiffnessBinarySearch,
                swingExcess = c.maxSwingExcess,
                limitExcess = c.maxLimitExcess,
                rotationPeak = c.rotationPeakDegrees,
                rotationReferencePeak = c.rotationReferencePeakDegrees,
                rotationSwing = c.rotationSwingDegrees,
                rotationReferenceSwing = c.rotationReferenceSwingDegrees,
                flowSafe = c.flowSafe,
                accepted = c.accepted,
                rejection = c.rejection
            };

        internal static bool AllMotionSelectionApplies(SpecChainSource source, float immobile)
        {
            if (source == null || source.immobileWorld || source.joints == null || source.joints.Length == 0) return false;
            if (immobile >= AllMotionKeepParentImmobile) return false;
            if (immobile >= Vrm0SpecConverter.ParentCenterImmobile) return true;
            return immobile >= SpringLocomotionGuard.HighImmobileCenterMin &&
                   SpringLocomotionGuard.RequiresLocomotionSafeCenter(source, immobile, out _);
        }

        internal static Vrm0SpringParams WithCenter(Vrm0SpringParams p, SimFrame center)
        {
            p.center = center;
            return p;
        }

        private static float Smooth(float x)
        {
            x = Mathf.Clamp01(x);
            return x * x * (3f - 2f * x);
        }

        private static float AngleDeg(Vector3 a, Vector3 b) =>
            Mathf.Acos(Mathf.Clamp(Vector3.Dot(a, b), -1f, 1f)) * Mathf.Rad2Deg;

        /// <summary>Two deterministic axes perpendicular to the rest chord (root head -> last tail).
        /// A chain lying along one axis still gets swing about both of its perpendicular directions.</summary>
        internal static void RotationAxes(SimChain chain, out Vector3 axisA, out Vector3 axisB)
        {
            var chord = chain.Tail(chain.Count - 1) - chain.joints[0];
            var dir = chord.sqrMagnitude > 1e-12f ? chord.normalized : Vector3.down;
            Vector3 reference = Mathf.Abs(Vector3.Dot(dir, Vector3.right)) < 0.9f ? Vector3.right : Vector3.forward;
            axisA = reference - Vector3.Dot(reference, dir) * dir;
            if (axisA.sqrMagnitude < 1e-8f)
            {
                reference = Mathf.Abs(Vector3.Dot(dir, Vector3.forward)) < 0.9f ? Vector3.forward : Vector3.up;
                axisA = reference - Vector3.Dot(reference, dir) * dir;
            }
            if (axisA.sqrMagnitude < 1e-8f) axisA = Vector3.Cross(dir, Vector3.up);
            axisA.Normalize();
            axisB = Vector3.Cross(dir, axisA);
            if (axisB.sqrMagnitude < 1e-8f) axisB = Vector3.Cross(dir, Vector3.forward);
            axisB.Normalize();
        }

        private static SimMotion PulseMotion(Vector3 pivot, Vector3 axis, int riseFrames, int fallStart, int frames, float degrees)
        {
            var m = SimMotion.Static(frames, pivot);
            for (int f = 0; f < frames; f++)
            {
                float unit = Smooth(f / (float)riseFrames) - Smooth((f - fallStart) / (float)riseFrames);
                m.parentLocalRotation[f] = Quaternion.AngleAxis(degrees * unit, axis);
            }
            return m;
        }

        private static SimMotion SinusoidMotion(Vector3 pivot, Vector3 axis, int frames, float degrees, float hz)
        {
            var m = SimMotion.Static(frames, pivot);
            for (int f = 0; f < frames; f++)
                m.parentLocalRotation[f] = Quaternion.AngleAxis(degrees * Mathf.Sin(2f * Mathf.PI * hz * f / 60f), axis);
            return m;
        }

        /// <summary>Parent rotation probes (60 Hz) shared by the VRM 0.x and VRM 1.0 selections.</summary>
        internal static SimMotion[] RotationProbes(SimChain chain)
        {
            RotationAxes(chain, out var axisA, out var axisB);
            var pivot = chain.parentPosition;
            return new[]
            {
                PulseMotion(pivot, axisA, Hips30RiseFrames, Hips30FallStart, Hips30Frames, Pulse30Degrees),
                PulseMotion(pivot, axisB, Turn30RiseFrames, Turn30FallStart, Turn30Frames, Pulse30Degrees),
                SinusoidMotion(pivot, axisB, Sway15Frames, Sway15Degrees, 1f),
                SinusoidMotion(pivot, axisA, Nod8Frames, Nod8Degrees, 2f)
            };
        }

        private sealed class RotationRef
        {
            public SimMotion motion;
            public Vector3[][] rel;
            public float peak, swingPeak;
        }

        private sealed class FlowRef
        {
            public Vector3[][] rel;
            public float peak, end;
        }

        private sealed class FlowProbe
        {
            public SpringLocomotionGuard.FlowMotionKind kind;
            public int fps;
            public bool spike;
            public SimMotion motion;
            public int[] refIndex;
        }

        private static FlowProbe[] cachedProbes;

        private static FlowProbe[] FlowProbes()
        {
            if (cachedProbes != null) return cachedProbes;
            var list = new List<FlowProbe>();
            var kinds = new[]
            {
                SpringLocomotionGuard.FlowMotionKind.Run, SpringLocomotionGuard.FlowMotionKind.Fall,
                SpringLocomotionGuard.FlowMotionKind.Teleport, SpringLocomotionGuard.FlowMotionKind.Turn
            };
            var refFrames = new int[kinds.Length];
            for (int k = 0; k < kinds.Length; k++)
            {
                refFrames[k] = SpringLocomotionGuard.BuildFixedReferenceMotion(kinds[k]).FrameCount;
                list.Add(MakeProbe(kinds[k], 60, true, refFrames[k]));
            }
            foreach (int fps in SpringLocomotionGuard.FlowFrameRates)
                for (int k = 0; k < kinds.Length; k++)
                    list.Add(MakeProbe(kinds[k], fps, false, refFrames[k]));
            cachedProbes = list.ToArray();
            return cachedProbes;
        }

        private static FlowProbe MakeProbe(SpringLocomotionGuard.FlowMotionKind kind, int fps, bool spike, int refFrames)
        {
            var motion = SpringLocomotionGuard.BuildFlowMotion(kind, fps, spike);
            var index = new int[motion.FrameCount];
            float time = 0f;
            for (int f = 0; f < motion.FrameCount; f++)
            {
                if (f > 0) time += motion.DeltaTimeAt(f);
                index[f] = Mathf.Clamp(Mathf.RoundToInt(time * 60f), 0, refFrames - 1);
            }
            return new FlowProbe { kind = kind, fps = fps, spike = spike, motion = motion, refIndex = index };
        }

        private static Vector3[][] RelativeDirections(SimChain chain, SimMotion motion, SimTrajectory t)
        {
            int frames = motion.FrameCount;
            int n = chain.Count;
            var rel = new Vector3[frames][];
            for (int f = 0; f < frames; f++)
            {
                var parent = motion.Parent(f);
                var inverse = Quaternion.Inverse(parent.rotation);
                var head = parent.TransformPoint(chain.joints[0]);
                var row = new Vector3[n];
                for (int i = 0; i < n; i++)
                {
                    var dir = t.tails[f][i] - head;
                    row[i] = dir.sqrMagnitude > 1e-16f ? inverse * dir.normalized : Vector3.zero;
                    head = t.tails[f][i];
                }
                rel[f] = row;
            }
            return rel;
        }

        private static float PeakAndEnd(Vector3[] rest, Vector3[][] rel, out float end)
        {
            float peak = 0f;
            end = 0f;
            for (int f = 0; f < rel.Length; f++)
            {
                float frameMax = 0f;
                for (int i = 0; i < rest.Length; i++)
                    if (rel[f][i].sqrMagnitude > 0.25f)
                        frameMax = Mathf.Max(frameMax, AngleDeg(rest[i], rel[f][i]));
                peak = Mathf.Max(peak, frameMax);
                if (f == rel.Length - 1) end = frameMax;
            }
            return peak;
        }

        internal sealed class Context
        {
            public readonly SimChain chain;
            public readonly SpecChainSource source;
            public readonly IList<SimSphere> colliders;
            private readonly Vector3[] rest;
            private readonly RotationRef[] rotation;
            private readonly FlowRef[] flow;
            private readonly Vector3[] limitLocal;
            private readonly float[] limitMax;
            private readonly bool hasLimit;
            private readonly SimMotion restMotion;
            private readonly float restReference;
            private readonly Vector3[] referenceDirs;
            private readonly Vrm0SpringSimulator.FrameBuffers frameBuffers = new Vrm0SpringSimulator.FrameBuffers();

            internal sealed class RestState
            {
                public float offset;
                public float directionMax;
                public float directionRms;
                public Vector3[] dirs;
            }

            internal sealed class RestBreakdown
            {
                public float referenceOffset;
                public float finalOffset, finalDirection, finalDirectionRms;
                public float gravityZeroOffset, gravityZeroDirection;
                public float noColliderOffset, noColliderDirection;
                public float otherOffset, otherDirection;
                public float causeGravity, causeCollider, causeOther;
                public string cause;
            }

            private Context(SimChain chain, SpecChainSource source, IList<SimSphere> colliders)
            {
                this.chain = chain;
                this.source = source;
                this.colliders = colliders;
                int n = chain.Count;
                rest = new Vector3[n];
                for (int i = 0; i < n; i++)
                {
                    var c = chain.Tail(i) - chain.joints[i];
                    rest[i] = c.sqrMagnitude > 1e-16f ? c.normalized : Vector3.up;
                }
                restMotion = SimMotion.Static(RestSettleFrames, chain.parentPosition);
                referenceDirs = new Vector3[n];
                var restTrajectory = PhysBoneReferenceSolver.Run(chain, source, restMotion);
                restReference = RestDirections(chain, restMotion, restTrajectory, RestSettleFrames - 1, rest, referenceDirs);
                hasLimit = source != null && source.limitType != SpecLimitType.None && source.joints != null;
                if (hasLimit)
                {
                    limitLocal = new Vector3[n];
                    limitMax = new float[n];
                    for (int i = 0; i < n; i++)
                    {
                        var j = source.joints[Mathf.Min(i, source.joints.Length - 1)];
                        var restRot = source.jointRestRotation != null && i < source.jointRestRotation.Length ? source.jointRestRotation[i] : Quaternion.identity;
                        var q = restRot * j.limitRotation * Quaternion.Inverse(restRot);
                        limitLocal[i] = q * rest[i];
                        limitMax[i] = source.limitType == SpecLimitType.Polar ? Mathf.Max(j.maxAngleX, j.maxAngleZ) : j.maxAngleX;
                    }
                }
                var motions = RotationProbes(chain);
                rotation = new RotationRef[motions.Length];
                for (int k = 0; k < motions.Length; k++)
                {
                    var referenceTrajectory = PhysBoneReferenceSolver.Run(chain, source, motions[k]);
                    var referenceRel = RelativeDirections(chain, motions[k], referenceTrajectory);
                    float peak = PeakAndEnd(rest, referenceRel, out _);
                    float swingPeak = PeakAndEnd(referenceDirs, referenceRel, out _);
                    rotation[k] = new RotationRef { motion = motions[k], rel = referenceRel, peak = peak, swingPeak = swingPeak };
                }
                flow = new FlowRef[4];
                foreach (SpringLocomotionGuard.FlowMotionKind kind in new[]
                         { SpringLocomotionGuard.FlowMotionKind.Run, SpringLocomotionGuard.FlowMotionKind.Fall,
                           SpringLocomotionGuard.FlowMotionKind.Teleport, SpringLocomotionGuard.FlowMotionKind.Turn })
                {
                    var fixedMotion = SpringLocomotionGuard.BuildFixedReferenceMotion(kind);
                    var referenceTrajectory = PhysBoneReferenceSolver.Run(chain, source, fixedMotion);
                    var referenceRel = RelativeDirections(chain, fixedMotion, referenceTrajectory);
                    float peak = PeakAndEnd(rest, referenceRel, out float end);
                    flow[(int)kind] = new FlowRef { rel = referenceRel, peak = peak, end = end };
                }
            }

            internal static Context Create(SimChain chain, SpecChainSource source, IList<SimSphere> colliders) =>
                new Context(chain, source, colliders);

            private static float RestDirections(SimChain chain, SimMotion motion, SimTrajectory trajectory,
                int frame, Vector3[] rest, Vector3[] dirs)
            {
                var parent = motion.Parent(frame);
                var head = parent.TransformPoint(chain.joints[0]);
                float max = 0f;
                for (int i = 0; i < chain.Count; i++)
                {
                    var tail = trajectory.tails[frame][i];
                    var dir = tail - head;
                    if (dir.sqrMagnitude > 1e-16f)
                    {
                        var unit = dir.normalized;
                        if (dirs != null) dirs[i] = unit;
                        max = Mathf.Max(max, AngleDeg(rest[i], unit));
                    }
                    head = tail;
                }
                return max;
            }

            internal static bool GravityFitApplies(SpecChainSource source, Vrm0SpringParams p) =>
                p.gravityPower > 1e-5f || (source != null && source.joints != null && Vrm0SpecConverter.HasGravity(source));

            private RestState MeasureRest(Vrm0SpringParams p, IList<SimSphere> col, bool wantDirs = false)
            {
                int n = chain.Count;
                var state = new RestState { dirs = wantDirs ? new Vector3[n] : null };
                double squareSum = 0;
                int samples = 0;
                int last = RestSettleFrames - 1;
                Vrm0SpringSimulator.ForEachFrame(chain, restMotion, p, col, null, frameBuffers, (f, parent, tails) =>
                {
                    if (f != last) return;
                    var head = parent.TransformPoint(chain.joints[0]);
                    for (int i = 0; i < n; i++)
                    {
                        var tail = tails[i];
                        var dir = tail - head;
                        if (dir.sqrMagnitude > 1e-16f)
                        {
                            var unit = dir.normalized;
                            if (state.dirs != null) state.dirs[i] = unit;
                            state.offset = Mathf.Max(state.offset, AngleDeg(rest[i], unit));
                            var refDir = referenceDirs[i];
                            if (refDir.sqrMagnitude > 0.25f)
                            {
                                float a = AngleDeg(refDir, unit);
                                if (a > state.directionMax) state.directionMax = a;
                                squareSum += a * a;
                                samples++;
                            }
                        }
                        head = tail;
                    }
                });
                state.directionRms = samples > 0 ? (float)Math.Sqrt(squareSum / samples) : 0f;
                return state;
            }

            internal RestState MeasureRestWithColliders(Vrm0SpringParams p) => MeasureRest(p, colliders);

            internal RestBreakdown MeasureRestBreakdown(Vrm0SpringParams p)
            {
                var final = MeasureRest(p, colliders);
                var zero = p;
                zero.gravityPower = 0f;
                var g0 = MeasureRest(zero, colliders);
                var noCollider = MeasureRest(p, null);
                var other = MeasureRest(zero, null);
                var bd = new RestBreakdown
                {
                    referenceOffset = restReference,
                    finalOffset = final.offset, finalDirection = final.directionMax, finalDirectionRms = final.directionRms,
                    gravityZeroOffset = g0.offset, gravityZeroDirection = g0.directionMax,
                    noColliderOffset = noCollider.offset, noColliderDirection = noCollider.directionMax,
                    otherOffset = other.offset, otherDirection = other.directionMax,
                    causeGravity = final.directionMax - g0.directionMax,
                    causeCollider = final.directionMax - noCollider.directionMax,
                    causeOther = other.directionMax
                };
                if (final.directionMax <= RestWorseningMarginDegrees) bd.cause = "ok";
                else
                {
                    float g = Mathf.Abs(bd.causeGravity), c = Mathf.Abs(bd.causeCollider), o = Mathf.Abs(bd.causeOther);
                    if (g < 1f && c < 1f && o < 1f) bd.cause = "other";
                    else bd.cause = g >= c && g >= o ? "gravity" : c >= o ? "collider" : "other";
                }
                return bd;
            }

            internal bool TryFitRestGravity(Vrm0SpringParams p, float maxGravity, out Vrm0SpringParams fitted)
            {
                fitted = p;
                if (DisableRestGravityForComparison) return false;
                if (!GravityFitApplies(source, p)) return false;
                if (p.gravityPower > maxGravity + 1e-3f) return false;
                var raw = MeasureRest(p, colliders);
                if (raw.directionMax <= Mathf.Max(RestImprovementToleranceDegrees, RestGravityMinErrorDegrees)) return false;
                float cap = Mathf.Max(0f, maxGravity);
                var samples = new List<float> { 0f, Mathf.Max(0f, p.gravityPower) };
                foreach (float fraction in GravityRestFractions) samples.Add(cap * fraction);
                samples.Sort();
                var grid = new List<float>();
                foreach (float g in samples)
                    if (grid.Count == 0 || Mathf.Abs(grid[grid.Count - 1] - g) > 1e-5f) grid.Add(g);
                RestState Best(float g)
                {
                    var q = p;
                    q.gravityPower = g;
                    return MeasureRest(q, colliders);
                }
                bool BetterState(RestState a, RestState b)
                {
                    if (a.directionMax < b.directionMax - 1e-4f) return true;
                    if (a.directionMax > b.directionMax + 1e-4f) return false;
                    return a.directionRms < b.directionRms - 1e-4f;
                }
                float bestG = p.gravityPower;
                RestState best = raw;
                int bestIndex = -1;
                for (int i = 0; i < grid.Count; i++)
                {
                    var state = Best(grid[i]);
                    if (BetterState(state, best))
                    {
                        best = state;
                        bestG = grid[i];
                        bestIndex = i;
                    }
                }
                if (grid.Count >= 2)
                {
                    int idx = bestIndex >= 0 ? bestIndex : grid.IndexOf(grid.OrderBy(g => Mathf.Abs(g - bestG)).First());
                    float lo = idx > 0 ? grid[idx - 1] : grid[0];
                    float hi = idx + 1 < grid.Count ? grid[idx + 1] : grid[grid.Count - 1];
                    if (hi > lo + 1e-5f)
                    {
                        const float invPhi = 0.6180339887f;
                        float c = hi - invPhi * (hi - lo);
                        float d = lo + invPhi * (hi - lo);
                        var fc = Best(c);
                        var fd = Best(d);
                        for (int iter = 0; iter < GravityRestRefineIterations && hi - lo > GravityRestRefineTolerance; iter++)
                        {
                            if (BetterState(fc, fd))
                            {
                                hi = d; d = c; fd = fc;
                                c = hi - invPhi * (hi - lo);
                                fc = Best(c);
                            }
                            else
                            {
                                lo = c; c = d; fc = fd;
                                d = lo + invPhi * (hi - lo);
                                fd = Best(d);
                            }
                        }
                        foreach (var pair in new[] { (g: c, state: fc), (g: d, state: fd), (g: lo, state: Best(lo)), (g: hi, state: Best(hi)) })
                            if (BetterState(pair.state, best))
                            {
                                best = pair.state;
                                bestG = pair.g;
                            }
                    }
                }
                if (Mathf.Abs(bestG - p.gravityPower) <= 1e-4f) return false;
                if (raw.directionMax - best.directionMax <= RestImprovementToleranceDegrees) return false;
                fitted.gravityPower = bestG;
                return true;
            }

            internal Candidate Evaluate(Vrm0SpringParams p, string label, bool stopOnUnsafe = false,
                float scoreUpperBound = float.PositiveInfinity, float restLimit = float.PositiveInfinity,
                float restDirectionLimit = float.PositiveInfinity)
            {
                int n = chain.Count;
                var restState = MeasureRest(p, colliders, true);
                float restOffset = restState.offset;
                float restError = Mathf.Abs(restOffset - restReference);
                float directionLimit = restDirectionLimit;
                if (!DisableRestGravityForComparison && float.IsInfinity(directionLimit) &&
                    !float.IsInfinity(restLimit))
                    directionLimit = restLimit;
                bool restOk = DisableRestGravityForComparison
                    ? restError <= restLimit + 1e-4f
                    : PreviousStill3ForComparison
                        ? restError <= restLimit + 1e-4f && restState.directionMax <= directionLimit + 1e-4f
                        : restState.directionMax <= directionLimit + 1e-4f;
                if (!restOk)
                {
                    float excess = DisableRestGravityForComparison
                        ? restError - restLimit
                        : restState.directionMax - directionLimit;
                    return new Candidate
                    {
                        label = label, parameters = p,
                        restOffset = restOffset, restReference = restReference,
                        restDirectionError = restState.directionMax, restDirectionRms = restState.directionRms,
                        restOk = false, flowSafe = false, swingOk = false, limitOk = false, accepted = false,
                        flowComplete = false,
                        rejection = string.Format(CultureInfo.InvariantCulture, "rest+{0:0.#}", excess),
                        flow = new SpringLocomotionGuard.FlowResult()
                    };
                }
                var settledDirs = restState.dirs ?? rest;
                double rotationSquares = 0;
                long rotationSamples = 0;
                float maxSwingExcess = float.MinValue, maxLimit = 0f;
                float rotationPeak = 0f, rotationReferencePeak = 0f, rotationSwingSum = 0f;
                float rotationSwingPeak = 0f, rotationReferenceSwingPeak = 0f;
                float settledSwingSum = 0f;
                foreach (var r in rotation)
                {
                    float peak = 0f, swingPeak = 0f;
                    Vrm0SpringSimulator.ForEachFrame(chain, r.motion, p, colliders, null, frameBuffers, (f, parent, tails) =>
                    {
                        var inverse = Quaternion.Inverse(parent.rotation);
                        var head = parent.TransformPoint(chain.joints[0]);
                        float frameMax = 0f, frameSwing = 0f;
                        var referenceRow = r.rel[f];
                        for (int i = 0; i < n; i++)
                        {
                            var tail = tails[i];
                            var dir = tail - head;
                            if (dir.sqrMagnitude > 1e-16f)
                            {
                                var d = inverse * dir.normalized;
                                var referenceDir = referenceRow[i];
                                if (referenceDir.sqrMagnitude > 0.25f)
                                {
                                    float a = AngleDeg(d, referenceDir);
                                    rotationSquares += a * a;
                                    rotationSamples++;
                                }
                                frameMax = Mathf.Max(frameMax, AngleDeg(rest[i], d));
                                frameSwing = Mathf.Max(frameSwing, AngleDeg(settledDirs[i], d));
                                if (hasLimit)
                                {
                                    float over = AngleDeg(limitLocal[i], d) - limitMax[i];
                                    if (over > maxLimit) maxLimit = over;
                                }
                            }
                            head = tail;
                        }
                        if (frameMax > peak) peak = frameMax;
                        if (frameSwing > swingPeak) swingPeak = frameSwing;
                    });
                    rotationPeak = Mathf.Max(rotationPeak, peak);
                    rotationReferencePeak = Mathf.Max(rotationReferencePeak, r.peak);
                    rotationSwingPeak = Mathf.Max(rotationSwingPeak, swingPeak);
                    rotationReferenceSwingPeak = Mathf.Max(rotationReferenceSwingPeak, r.swingPeak);
                    maxSwingExcess = Mathf.Max(maxSwingExcess, peak - r.peak);
                    rotationSwingSum += Mathf.Abs(peak - r.peak);
                    settledSwingSum += Mathf.Abs(swingPeak - r.swingPeak);
                }
                float rotationError = rotationSamples > 0 ? (float)Math.Sqrt(rotationSquares / rotationSamples) : 0f;
                float rotationSwingError = rotation.Length > 0 ? rotationSwingSum / rotation.Length : 0f;
                float settledSwingError = rotation.Length > 0 ? settledSwingSum / rotation.Length : 0f;
                float scoreSwingError = UseSettledSwingForScore && !DisableRestGravityForComparison &&
                                        !PreviousStill3ForComparison ? settledSwingError : rotationSwingError;
                float rotationScore = RotationErrorWeight * rotationError + SwingDifferenceWeight * scoreSwingError;
                if (rotationScore >= scoreUpperBound - 1e-6f)
                    return new Candidate
                    {
                        label = label, parameters = p, rotationError = rotationError, rotationSwingError = rotationSwingError,
                        rotationSettledSwingError = settledSwingError, combinedError = rotationScore, rotationPeakDegrees = rotationPeak,
                        rotationReferencePeakDegrees = rotationReferencePeak,
                        rotationSwingDegrees = rotationSwingPeak, rotationReferenceSwingDegrees = rotationReferenceSwingPeak,
                        hasSettledSwingMetrics = !DisableRestGravityForComparison && !PreviousStill3ForComparison,
                        restOffset = restOffset, restReference = restReference,
                        restDirectionError = restState.directionMax, restDirectionRms = restState.directionRms,
                        pruned = true, flowComplete = false, rejection = "pruned", flow = new SpringLocomotionGuard.FlowResult()
                    };

                var flowResult = new SpringLocomotionGuard.FlowResult();
                double flowErrorSum = 0;
                float flowSwingSum = 0f;
                int flowConditions = 0;
                bool flowComplete = true;
                foreach (var probe in FlowProbes())
                {
                    var reference = flow[(int)probe.kind];
                    double conditionSquares = 0;
                    long conditionSamples = 0;
                    float peak = 0f, end = 0f;
                    int lastFrame = probe.motion.FrameCount - 1;
                    Vrm0SpringSimulator.ForEachFrame(chain, probe.motion, p, colliders, null, frameBuffers, (f, parent, tails) =>
                    {
                        var inverse = Quaternion.Inverse(parent.rotation);
                        var head = parent.TransformPoint(chain.joints[0]);
                        int ri = probe.refIndex[f];
                        float frameMax = 0f;
                        var referenceRow = reference.rel[ri];
                        for (int i = 0; i < n; i++)
                        {
                            var tail = tails[i];
                            var dir = tail - head;
                            if (dir.sqrMagnitude > 1e-16f)
                            {
                                var d = inverse * dir.normalized;
                                var referenceDir = referenceRow[i];
                                if (referenceDir.sqrMagnitude > 0.25f)
                                {
                                    float a = AngleDeg(d, referenceDir);
                                    conditionSquares += a * a;
                                    conditionSamples++;
                                }
                                frameMax = Mathf.Max(frameMax, AngleDeg(rest[i], d));
                                if (hasLimit)
                                {
                                    float over = AngleDeg(limitLocal[i], d) - limitMax[i];
                                    if (over > maxLimit) maxLimit = over;
                                }
                            }
                            head = tail;
                        }
                        if (frameMax > peak) peak = frameMax;
                        if (f == lastFrame) end = frameMax;
                    });
                    float conditionError = conditionSamples > 0 ? (float)Math.Sqrt(conditionSquares / conditionSamples) : 0f;
                    flowErrorSum += conditionError;
                    flowSwingSum += Mathf.Abs(peak - reference.peak);
                    flowConditions++;
                    flowResult.Record(probe.kind, probe.fps, probe.spike, peak, end, reference.peak, reference.end);
                    maxSwingExcess = Mathf.Max(maxSwingExcess, peak - reference.peak);
                    if (stopOnUnsafe && flowResult.Unsafe) { flowComplete = false; break; }
                    if (!float.IsInfinity(scoreUpperBound))
                    {
                        float lowerBound = rotationScore + FlowErrorWeight * (float)(flowErrorSum / 16.0) +
                                           SwingDifferenceWeight * (flowSwingSum / 16f);
                        if (lowerBound >= scoreUpperBound - 1e-6f)
                            return new Candidate
                            {
                                label = label, parameters = p, rotationError = rotationError,
                                rotationSwingError = rotationSwingError, rotationSettledSwingError = settledSwingError,
                                combinedError = lowerBound,
                                rotationPeakDegrees = rotationPeak, rotationReferencePeakDegrees = rotationReferencePeak,
                                rotationSwingDegrees = rotationSwingPeak, rotationReferenceSwingDegrees = rotationReferenceSwingPeak,
                                hasSettledSwingMetrics = !DisableRestGravityForComparison && !PreviousStill3ForComparison,
                                restOffset = restOffset, restReference = restReference,
                                restDirectionError = restState.directionMax, restDirectionRms = restState.directionRms,
                                pruned = true, flowComplete = false, rejection = "pruned-mid", flow = flowResult
                            };
                    }
                }
                float flowError = flowConditions > 0 ? (float)(flowErrorSum / flowConditions) : 0f;
                float flowSwingError = flowConditions > 0 ? flowSwingSum / flowConditions : 0f;
                if (maxSwingExcess == float.MinValue) maxSwingExcess = 0f;
                float combined = RotationErrorWeight * rotationError + FlowErrorWeight * flowError +
                                 SwingDifferenceWeight * (scoreSwingError + flowSwingError);
                bool flowSafe = !flowResult.Unsafe;
                bool swingOk = maxSwingExcess < MaxSwingExcessDegrees;
                bool limitOk = maxLimit <= MaxLimitExcessDegrees;
                bool accepted = flowSafe && flowComplete && swingOk && limitOk && restOk;
                string rejection = null;
                if (!accepted)
                {
                    var parts = new List<string>();
                    if (!flowSafe)
                    {
                        var failures = new List<string>();
                        foreach (var c in flowResult.conditions)
                            if (c.Unsafe) failures.Add(c.motion + ":" + c.FailureReason);
                        parts.Add("unsafe(" + string.Join(";", failures) + ")");
                    }
                    else if (!flowComplete) parts.Add("incomplete");
                    if (!swingOk) parts.Add(string.Format(CultureInfo.InvariantCulture, "swing+{0:0.#}", maxSwingExcess));
                    if (!limitOk) parts.Add(string.Format(CultureInfo.InvariantCulture, "limit+{0:0.#}", maxLimit));
                    if (!restOk)
                        parts.Add(string.Format(CultureInfo.InvariantCulture, "rest+{0:0.#}", restError - restLimit));
                    rejection = string.Join(",", parts);
                }
                return new Candidate
                {
                    label = label, parameters = p, rotationError = rotationError, flowError = flowError,
                    combinedError = combined, rotationSwingError = rotationSwingError,
                    rotationSettledSwingError = settledSwingError, flowSwingError = flowSwingError,
                    maxSwingExcess = maxSwingExcess, maxLimitExcess = maxLimit,
                    restOffset = restOffset, restReference = restReference,
                    restDirectionError = restState.directionMax, restDirectionRms = restState.directionRms,
                    rotationPeakDegrees = rotationPeak, rotationReferencePeakDegrees = rotationReferencePeak,
                    rotationSwingDegrees = rotationSwingPeak, rotationReferenceSwingDegrees = rotationReferenceSwingPeak,
                    hasSettledSwingMetrics = !DisableRestGravityForComparison && !PreviousStill3ForComparison,
                    flowSafe = flowSafe, swingOk = swingOk, limitOk = limitOk, restOk = restOk, accepted = accepted,
                    flowComplete = flowComplete, rejection = rejection, flow = flowResult
                };
            }
        }

        internal static Candidate Evaluate(SimChain chain, SpecChainSource source, Vrm0SpringParams p,
            IList<SimSphere> colliders = null)
        {
            return Context.Create(chain, source, colliders).Evaluate(p, "evaluate");
        }

        /// <summary>Rest-only probe for per-chain diagnostics: same reference and settled pose as the
        /// selection Context, without building the rotation and flow reference trajectories.</summary>
        internal sealed class RestProbe
        {
            private readonly SimChain chain;
            private readonly Vector3[] rest;
            private readonly SimMotion motion;
            private readonly Vector3[] referenceDirs;
            private readonly float referenceOffset;
            private readonly Vrm0SpringSimulator.FrameBuffers buffers = new Vrm0SpringSimulator.FrameBuffers();

            internal float ReferenceOffset => referenceOffset;

            internal RestProbe(SimChain chain, SpecChainSource source)
            {
                this.chain = chain;
                int n = chain.Count;
                rest = new Vector3[n];
                for (int i = 0; i < n; i++)
                {
                    var c = chain.Tail(i) - chain.joints[i];
                    rest[i] = c.sqrMagnitude > 1e-16f ? c.normalized : Vector3.up;
                }
                motion = SimMotion.Static(RestSettleFrames, chain.parentPosition);
                referenceDirs = new Vector3[n];
                var trajectory = PhysBoneReferenceSolver.Run(chain, source, motion);
                referenceOffset = Directions(trajectory, RestSettleFrames - 1, referenceDirs);
            }

            private float Directions(SimTrajectory trajectory, int frame, Vector3[] dirs)
            {
                var parent = motion.Parent(frame);
                var head = parent.TransformPoint(chain.joints[0]);
                float max = 0f;
                for (int i = 0; i < chain.Count; i++)
                {
                    var tail = trajectory.tails[frame][i];
                    var dir = tail - head;
                    if (dir.sqrMagnitude > 1e-16f)
                    {
                        var unit = dir.normalized;
                        if (dirs != null) dirs[i] = unit;
                        max = Mathf.Max(max, AngleDeg(rest[i], unit));
                    }
                    head = tail;
                }
                return max;
            }

            internal Context.RestState Measure(Vrm0SpringParams p, IList<SimSphere> colliders)
            {
                int n = chain.Count;
                var state = new Context.RestState();
                double squareSum = 0;
                int samples = 0;
                int last = RestSettleFrames - 1;
                Vrm0SpringSimulator.ForEachFrame(chain, motion, p, colliders, null, buffers, (f, parent, tails) =>
                {
                    if (f != last) return;
                    var head = parent.TransformPoint(chain.joints[0]);
                    for (int i = 0; i < n; i++)
                    {
                        var tail = tails[i];
                        var dir = tail - head;
                        if (dir.sqrMagnitude > 1e-16f)
                        {
                            var unit = dir.normalized;
                            state.offset = Mathf.Max(state.offset, AngleDeg(rest[i], unit));
                            var refDir = referenceDirs[i];
                            if (refDir.sqrMagnitude > 0.25f)
                            {
                                float a = AngleDeg(refDir, unit);
                                if (a > state.directionMax) state.directionMax = a;
                                squareSum += a * a;
                                samples++;
                            }
                        }
                        head = tail;
                    }
                });
                state.directionRms = samples > 0 ? (float)Math.Sqrt(squareSum / samples) : 0f;
                return state;
            }

            internal Context.RestBreakdown Breakdown(Vrm0SpringParams p, IList<SimSphere> colliders)
            {
                var final = Measure(p, colliders);
                var zero = p;
                zero.gravityPower = 0f;
                var g0 = Measure(zero, colliders);
                var noCollider = Measure(p, null);
                var other = Measure(zero, null);
                var bd = new Context.RestBreakdown
                {
                    referenceOffset = referenceOffset,
                    finalOffset = final.offset, finalDirection = final.directionMax, finalDirectionRms = final.directionRms,
                    gravityZeroOffset = g0.offset, gravityZeroDirection = g0.directionMax,
                    noColliderOffset = noCollider.offset, noColliderDirection = noCollider.directionMax,
                    otherOffset = other.offset, otherDirection = other.directionMax,
                    causeGravity = final.directionMax - g0.directionMax,
                    causeCollider = final.directionMax - noCollider.directionMax,
                    causeOther = other.directionMax
                };
                if (final.directionMax <= RestWorseningMarginDegrees) bd.cause = "ok";
                else
                {
                    float g = Mathf.Abs(bd.causeGravity), c = Mathf.Abs(bd.causeCollider), o = Mathf.Abs(bd.causeOther);
                    if (g < 1f && c < 1f && o < 1f) bd.cause = "other";
                    else bd.cause = g >= c && g >= o ? "gravity" : c >= o ? "collider" : "other";
                }
                return bd;
            }
        }

        internal static Context.RestBreakdown MeasureRestBreakdown(SimChain chain, SpecChainSource source,
            IList<SimSphere> colliders, Vrm0SpringParams p)
        {
            return new RestProbe(chain, source).Breakdown(p, colliders);
        }

        private sealed class SearchOutcome
        {
            public Candidate bestAccepted;
            public Candidate lowestRejected;
            public Candidate lowestRestRejected;
            public Candidate firstPruned;
            public int evaluated, unsafeCount, swingCount, limitCount, prunedCount;

            public Candidate DiagnosticCandidate(string label)
            {
                if (bestAccepted != null) return bestAccepted;
                if (lowestRejected == null && firstPruned == null) return null;
                if (lowestRejected == null)
                    return new Candidate
                    {
                        label = label, parameters = firstPruned.parameters, rotationError = firstPruned.rotationError,
                        flowError = firstPruned.flowError, combinedError = firstPruned.combinedError,
                        rotationSwingError = firstPruned.rotationSwingError, flowSwingError = firstPruned.flowSwingError,
                        restOffset = firstPruned.restOffset, restReference = firstPruned.restReference,
                        restDirectionError = firstPruned.restDirectionError, restDirectionRms = firstPruned.restDirectionRms,
                        maxSwingExcess = firstPruned.maxSwingExcess, maxLimitExcess = firstPruned.maxLimitExcess,
                        rotationPeakDegrees = firstPruned.rotationPeakDegrees,
                        rotationReferencePeakDegrees = firstPruned.rotationReferencePeakDegrees,
                        flowSafe = firstPruned.flowSafe, swingOk = firstPruned.swingOk, limitOk = firstPruned.limitOk,
                        accepted = false, rejection = string.Format(CultureInfo.InvariantCulture,
                            "no accepted combination ({0} tried: pruned {1})", evaluated, prunedCount),
                        flow = firstPruned.flow
                    };
                var c = lowestRejected;
                return new Candidate
                {
                    label = label, parameters = c.parameters, rotationError = c.rotationError, flowError = c.flowError,
                    combinedError = c.combinedError, restOffset = c.restOffset, restReference = c.restReference,
                    restDirectionError = c.restDirectionError, restDirectionRms = c.restDirectionRms,
                    maxSwingExcess = c.maxSwingExcess, maxLimitExcess = c.maxLimitExcess,
                    rotationPeakDegrees = c.rotationPeakDegrees, rotationReferencePeakDegrees = c.rotationReferencePeakDegrees,
                    flowSafe = c.flowSafe, swingOk = c.swingOk, limitOk = c.limitOk, accepted = c.accepted,
                    rejection = string.Format(CultureInfo.InvariantCulture,
                        "no accepted combination ({0} tried: unsafe {1}, swing {2}, limit {3}, pruned {4})",
                        evaluated, unsafeCount, swingCount, limitCount, prunedCount),
                    flow = c.flow
                };
            }
        }

        private static bool Better(Candidate a, Candidate b)
        {
            if (a == null) return false;
            if (b == null) return true;
            if (a.accepted != b.accepted) return a.accepted;
            return a.combinedError < b.combinedError - 1e-6f;
        }

        private static bool SameParameters(Vrm0SpringParams a, Vrm0SpringParams b) =>
            a.center == b.center && Mathf.Abs(a.stiffness - b.stiffness) < 1e-4f && Mathf.Abs(a.drag - b.drag) < 1e-4f &&
            Mathf.Abs(a.gravityPower - b.gravityPower) < 1e-4f;

        /// <summary>Minimum combined error among accepted candidates; an accepted current result wins ties
        /// and improvements smaller than <paramref name="marginDegrees"/>.</summary>
        private static void EffectiveSwing(Candidate c, out float peak, out float reference)
        {
            if (c.hasSettledSwingMetrics)
            {
                peak = c.rotationSwingDegrees;
                reference = c.rotationReferenceSwingDegrees;
            }
            else
            {
                peak = c.rotationPeakDegrees;
                reference = c.rotationReferencePeakDegrees;
            }
        }

        internal static Candidate Pick(IList<Candidate> candidates, Candidate current)
        {
            Candidate best = null;
            foreach (var c in candidates)
                if (c.accepted && !c.pruned && (best == null || c.combinedError < best.combinedError - 1e-6f)) best = c;
            if (best == null) return null;
            if (current != null && !current.pruned)
            {
                EffectiveSwing(current, out float currentPeak, out float refPeak);
                bool stopped = refPeak >= StoppedReferenceMinDegrees && currentPeak < StoppedRatioMin * refPeak;
                if (stopped)
                {
                    Candidate recovered = null;
                    foreach (var c in candidates)
                    {
                        if (!c.accepted || c.pruned) continue;
                        EffectiveSwing(c, out float candidatePeak, out float candidateRef);
                        if (candidateRef < StoppedReferenceMinDegrees) continue;
                        float ratio = candidatePeak / candidateRef;
                        if (ratio < StoppedRatioMin || ratio > StoppedRatioMax) continue;
                        if (c.combinedError > current.combinedError + StoppedRecoveryMarginDegrees + 1e-6f) continue;
                        if (recovered == null || c.combinedError < recovered.combinedError - 1e-6f) recovered = c;
                    }
                    if (recovered != null) return recovered;
                }
                if (current.accepted && (best == current || best.combinedError >= current.combinedError - KeepCurrentMarginDegrees))
                    return current;
            }
            return best;
        }

        internal static Candidate PickWithRest(IList<Candidate> candidates, Candidate current, out bool restConflict)
        {
            restConflict = false;
            var available = new List<Candidate>();
            foreach (var c in candidates)
                if (c != null && c.accepted && !c.pruned) available.Add(c);
            if (available.Count == 0) return null;
            return ChooseRestAware(available, current, ref restConflict);
        }

        internal static Candidate PickRestFromPool(IList<Candidate> pool, Candidate current, out bool restConflict)
        {
            restConflict = false;
            var available = new List<Candidate>();
            foreach (var c in pool)
                if (c != null && !c.pruned) available.Add(c);
            if (available.Count == 0) return null;
            return ChooseRestAware(available, current, ref restConflict);
        }

        private static Candidate ChooseRestAware(List<Candidate> available, Candidate current, ref bool restConflict)
        {
            Candidate bestScore = null;
            foreach (var c in available)
                if (bestScore == null || c.combinedError < bestScore.combinedError - 1e-6f) bestScore = c;
            var scoreSafe = new List<Candidate>();
            foreach (var c in available)
                if (c.combinedError <= bestScore.combinedError + RestResponsivenessMarginDegrees + 1e-6f) scoreSafe.Add(c);
            var safePick = PickRestSet(scoreSafe, current);
            float minRestAll = float.PositiveInfinity;
            foreach (var c in available) minRestAll = Mathf.Min(minRestAll, c.restDirectionError);
            if (safePick != null &&
                minRestAll < safePick.restDirectionError - Mathf.Max(RestImprovementToleranceDegrees, RestPriorityMinGainDegrees))
            {
                restConflict = true;
                return PickRestSet(available, current);
            }
            return safePick;
        }

        private static Candidate PickRestSet(List<Candidate> set, Candidate current)
        {
            if (set.Count == 0) return null;
            float minRest = float.PositiveInfinity;
            foreach (var c in set) minRest = Mathf.Min(minRest, c.restDirectionError);
            float tieWindow = PreviousStill3ForComparison ? RestImprovementToleranceDegrees : RestPriorityTieWindowDegrees;
            var near = new List<Candidate>();
            foreach (var c in set)
                if (c.restDirectionError <= minRest + tieWindow + 1e-6f) near.Add(c);
            Candidate best = null;
            foreach (var c in near)
                if (best == null || c.combinedError < best.combinedError - 1e-6f) best = c;
            if (best == null) return null;
            if (current != null && !current.pruned && near.Contains(current))
            {
                EffectiveSwing(current, out float currentPeak, out float refPeak);
                bool stopped = refPeak >= StoppedReferenceMinDegrees && currentPeak < StoppedRatioMin * refPeak;
                if (stopped)
                {
                    Candidate recovered = null;
                    foreach (var c in near)
                    {
                        EffectiveSwing(c, out float candidatePeak, out float candidateRef);
                        if (candidateRef < StoppedReferenceMinDegrees) continue;
                        float ratio = candidatePeak / candidateRef;
                        if (ratio < StoppedRatioMin || ratio > StoppedRatioMax) continue;
                        if (c.combinedError > current.combinedError + StoppedRecoveryMarginDegrees + 1e-6f) continue;
                        if (recovered == null || c.combinedError < recovered.combinedError - 1e-6f) recovered = c;
                    }
                    if (recovered != null) return recovered;
                }
                if (current.accepted && (best == current || best.combinedError >= current.combinedError - KeepCurrentMarginDegrees))
                    return current;
            }
            return best;
        }

        internal static float GravityCap(Vrm0SpecProfile profile, float effectiveLength, Vrm0SpringParams p, bool againstGravity)
        {
            Vrm0SpecConverter.Limits(profile, effectiveLength, out _, out float gMax, out _, out _);
            float cap = gMax;
            if (againstGravity)
                cap = Mathf.Min(cap, Mathf.Max(0f, p.stiffness + Vrm0SpecConverter.InverseGravityLengthFactor * effectiveLength));
            return Mathf.Max(0f, cap);
        }

        private static SearchOutcome SearchAtCenter(Context ctx, SimFrame center, Vrm0SpringParams baseParams,
            Vrm0SpecProfile profile, float effectiveLength, bool againstGravity, IList<Vrm0SpringParams> seeds, string label,
            float initialUpperBound = float.PositiveInfinity, float restLimit = float.PositiveInfinity,
            float restDirectionLimit = float.PositiveInfinity, int refineRounds = RefineRounds)
        {
            Vrm0SpecConverter.Limits(profile, effectiveLength, out float kMax, out _, out float dMin, out float dMax);
            float gravity = baseParams.gravityPower;
            float minK = againstGravity ? Mathf.Max(0f, gravity - Vrm0SpecConverter.InverseGravityLengthFactor * effectiveLength) : 0f;
            Vrm0SpringParams Make(float ku, float du)
            {
                float k = Mathf.Clamp(kMax * Mathf.Clamp01(ku), minK, kMax);
                return new Vrm0SpringParams
                {
                    stiffness = k,
                    drag = dMin + (dMax - dMin) * Mathf.Clamp01(du),
                    gravityPower = gravity, gravityDir = baseParams.gravityDir,
                    hitRadius = baseParams.hitRadius, center = center
                };
            }
            float Ku(Vrm0SpringParams p) => kMax > 1e-6f ? Mathf.Clamp(p.stiffness / kMax, 1e-4f, 1f - 1e-4f) : 1e-4f;
            float Du(Vrm0SpringParams p) => dMax - dMin > 1e-6f ? Mathf.Clamp((p.drag - dMin) / (dMax - dMin), 1e-4f, 1f - 1e-4f) : 1e-4f;

            var outcome = new SearchOutcome();
            var seen = new List<Vrm0SpringParams>();
            bool IsSeen(Vrm0SpringParams p)
            {
                foreach (var s in seen) if (SameParameters(s, p)) return true;
                seen.Add(p);
                return false;
            }
            void Consider(Candidate c)
            {
                outcome.evaluated++;
                if (c.pruned)
                {
                    outcome.prunedCount++;
                    if (outcome.firstPruned == null) outcome.firstPruned = c;
                    return;
                }
                if (c.accepted)
                {
                    if (outcome.bestAccepted == null || c.combinedError < outcome.bestAccepted.combinedError - 1e-6f)
                        outcome.bestAccepted = c;
                }
                else
                {
                    if (!c.flowSafe) outcome.unsafeCount++;
                    else if (!c.swingOk) outcome.swingCount++;
                    else if (!c.limitOk) outcome.limitCount++;
                    if (outcome.lowestRejected == null || c.combinedError < outcome.lowestRejected.combinedError)
                        outcome.lowestRejected = c;
                    if (outcome.lowestRestRejected == null ||
                        c.restDirectionError < outcome.lowestRestRejected.restDirectionError - 1e-6f ||
                        (Mathf.Abs(c.restDirectionError - outcome.lowestRestRejected.restDirectionError) <= 1e-6f &&
                         c.combinedError < outcome.lowestRestRejected.combinedError - 1e-6f))
                        outcome.lowestRestRejected = c;
                }
            }
            float Bound()
            {
                float bound = initialUpperBound;
                if (outcome.bestAccepted != null) bound = Mathf.Min(bound, outcome.bestAccepted.combinedError);
                return bound;
            }
            void EvaluatePoint(Vrm0SpringParams p)
            {
                if (IsSeen(p)) return;
                Consider(ctx.Evaluate(p, label, true, Bound(), restLimit, restDirectionLimit));
            }
            if (seeds != null)
                foreach (var seed in seeds)
                    EvaluatePoint(WithCenter(seed, center));
            foreach (float ku in GridStiffnessFractions)
                foreach (float du in GridDragFractions)
                    EvaluatePoint(Make(ku, du));
            if (outcome.bestAccepted == null && outcome.lowestRejected != null && !outcome.lowestRejected.flowComplete)
                outcome.lowestRejected = ctx.Evaluate(outcome.lowestRejected.parameters, label);
            Candidate Current() => outcome.bestAccepted ?? outcome.lowestRejected;
            Candidate anchor = Current();
            if (anchor != null && (outcome.bestAccepted == null || refineRounds > 1))
            {
                float z0 = Vrm0SpecConverter.Logit(Ku(anchor.parameters));
                float z1 = Vrm0SpecConverter.Logit(Du(anchor.parameters));
                float step = RefineStartStep;
                for (int round = 0; round < refineRounds; round++)
                {
                    for (int axis = 0; axis < 2; axis++)
                        for (int sign = -1; sign <= 1; sign += 2)
                        {
                            float nz0 = z0 + (axis == 0 ? sign * step : 0f);
                            float nz1 = z1 + (axis == 1 ? sign * step : 0f);
                            var p = Make(Vrm0SpecConverter.Sigmoid(nz0), Vrm0SpecConverter.Sigmoid(nz1));
                            EvaluatePoint(p);
                            var next = Current();
                            if (Better(next, anchor))
                            {
                                anchor = next;
                                z0 = nz0;
                                z1 = nz1;
                            }
                        }
                    step *= RefineStepDecay;
                }
            }
            return outcome;
        }

        /// <summary>SPR-STILL3 fix: after gravity changes, or for an unaccepted candidate, reselect
        /// stiffness/drag at the same center with the new gravity, then fit gravity again with the
        /// chosen stiffness. Never changes the center kind.</summary>
        private static List<Candidate> RefineCandidate(Context context, Candidate baseCandidate,
            Vrm0SpecProfile profile, float effectiveLength, bool againstGravity, float gravityCap,
            float fallbackRestLimit, float fallbackRestDirectionLimit, Vrm0SpringParams? knownFitted = null)
        {
            var results = new List<Candidate>();
            if (DisableRestGravityForComparison || PreviousStill3ForComparison || baseCandidate == null || baseCandidate.pruned)
                return results;
            if (baseCandidate.parameters.gravityPower > gravityCap + 1e-3f) return results;
            string label = baseCandidate.label;
            var p = baseCandidate.parameters;
            var fitted = p;
            bool gravityFit = false;
            if (knownFitted.HasValue)
            {
                fitted = knownFitted.Value;
                gravityFit = !SameParameters(p, fitted);
            }
            else if (Context.GravityFitApplies(context.source, p) &&
                     context.TryFitRestGravity(p, gravityCap, out fitted))
                gravityFit = !SameParameters(p, fitted);

            float directionLimit = float.IsInfinity(fallbackRestDirectionLimit)
                ? float.PositiveInfinity
                : Mathf.Max(fallbackRestDirectionLimit,
                    baseCandidate.accepted ? 0f : baseCandidate.restDirectionError);
            float scalarLimit = fallbackRestLimit;
            bool stopEarly = baseCandidate.accepted;
            bool needRefit = gravityFit || !baseCandidate.accepted;
            if (!needRefit) return results;
            var searchBase = gravityFit ? fitted : p;
            var seeds = new List<Vrm0SpringParams> { searchBase };
            var outcome = SearchAtCenter(context, searchBase.center, searchBase, profile, effectiveLength, againstGravity,
                seeds, label, float.PositiveInfinity, scalarLimit, directionLimit, RefineRounds);
            var refitCandidates = new List<Candidate>();
            void AddRefit(Candidate c)
            {
                if (c == null) return;
                if (refitCandidates.Any(x => SameParameters(x.parameters, c.parameters))) return;
                refitCandidates.Add(c);
            }
            if (baseCandidate.accepted)
                AddRefit(outcome.bestAccepted ?? outcome.lowestRestRejected ?? outcome.lowestRejected);
            else
            {
                AddRefit(outcome.bestAccepted);
                AddRefit(outcome.lowestRestRejected);
                AddRefit(outcome.lowestRejected);
            }
            foreach (var refitCandidate in refitCandidates)
            {
                var refit = refitCandidate;
                if (!refit.accepted && !refit.flowComplete && !refit.pruned)
                    refit = context.Evaluate(refit.parameters, label, false, float.PositiveInfinity,
                        scalarLimit, directionLimit);
                refit.label = label;
                if (gravityFit) refit.restGravityRefit = true;
                if (!SameParameters(refit.parameters, p) || gravityFit)
                {
                    if (results.Any(r => SameParameters(r.parameters, refit.parameters))) continue;
                    results.Add(refit);
                }
                if (Context.GravityFitApplies(context.source, refit.parameters) &&
                    context.TryFitRestGravity(refit.parameters, gravityCap, out var fittedAgain) &&
                    !SameParameters(fittedAgain, refit.parameters))
                {
                    var second = context.Evaluate(fittedAgain, label, stopEarly, float.PositiveInfinity,
                        scalarLimit, directionLimit);
                    if (!second.accepted && !second.flowComplete && !second.pruned)
                        second = context.Evaluate(fittedAgain, label, false, float.PositiveInfinity,
                            scalarLimit, directionLimit);
                    second.label = label;
                    second.restGravityRefit = true;
                    if (!results.Any(r => SameParameters(r.parameters, second.parameters))) results.Add(second);
                }
            }
            return results;
        }

        private static bool RejectedOnlyBySwingOrLimit(Candidate c) =>
            c != null && !c.accepted && !c.pruned && c.flowSafe && c.flowComplete && c.restOk &&
            (!c.swingOk || !c.limitOk);

        private static Candidate BinaryStiffnessSearch(Context context, Candidate chosen,
            float scalarLimit, float directionLimit, IList<Candidate> sink, out bool searched)
        {
            searched = false;
            if (DisableRestGravityForComparison || PreviousStill3ForComparison || chosen == null ||
                !chosen.accepted || chosen.pruned || !chosen.hasSettledSwingMetrics)
                return null;
            float referenceSwing = chosen.rotationReferenceSwingDegrees;
            if (referenceSwing < StoppedReferenceMinDegrees ||
                chosen.rotationSwingDegrees >= 0.5f * referenceSwing)
                return null;
            searched = true;
            var p = chosen.parameters;
            string label = chosen.label;
            Candidate soft = null;
            foreach (var c in sink)
            {
                if (c == null || c == chosen || c.accepted || c.pruned) continue;
                if (c.parameters.center != p.center || Mathf.Abs(c.parameters.gravityPower - p.gravityPower) > 1e-4f)
                    continue;
                if (c.parameters.stiffness >= p.stiffness - 1e-4f) continue;
                if (!RejectedOnlyBySwingOrLimit(c)) continue;
                if (soft == null || c.parameters.stiffness > soft.parameters.stiffness) soft = c;
            }
            if (soft == null)
            {
                float softK = Mathf.Max(0.01f, p.stiffness * 0.1f);
                foreach (float drag in new[] { p.drag, 1f })
                {
                    if (drag != p.drag && Mathf.Abs(drag - 1f) <= 1e-4f && Mathf.Abs(p.drag - 1f) <= 1e-4f) continue;
                    var probe = p;
                    probe.stiffness = softK;
                    probe.drag = Mathf.Clamp01(drag);
                    var candidate = sink.FirstOrDefault(c => SameParameters(c.parameters, probe));
                    if (candidate == null)
                    {
                        candidate = context.Evaluate(probe, label, true, float.PositiveInfinity, scalarLimit, directionLimit);
                        candidate.label = label;
                        sink.Add(candidate);
                    }
                    if (RejectedOnlyBySwingOrLimit(candidate))
                    {
                        soft = candidate;
                        break;
                    }
                }
            }
            if (soft == null) return null;
            float lowK = soft.parameters.stiffness;
            float highK = p.stiffness;
            if (lowK <= 1e-5f || lowK >= highK - 1e-4f) return null;
            float betterDrag = chosen.combinedError <= soft.combinedError ? p.drag : soft.parameters.drag;
            var drags = new List<float> { Mathf.Clamp01(betterDrag) };
            if (Mathf.Abs(betterDrag - 1f) > 1e-4f) drags.Add(1f);
            Candidate bestAccepted = null;
            for (int iter = 0; iter < 5; iter++)
            {
                float midK = Mathf.Sqrt(lowK * highK);
                bool anyAccepted = false;
                foreach (float drag in drags)
                {
                    var probe = p;
                    probe.stiffness = midK;
                    probe.drag = Mathf.Clamp01(drag);
                    var candidate = sink.FirstOrDefault(c => SameParameters(c.parameters, probe));
                    if (candidate == null)
                    {
                        candidate = context.Evaluate(probe, label, true, float.PositiveInfinity, scalarLimit, directionLimit);
                        candidate.label = label;
                        sink.Add(candidate);
                    }
                    if (candidate.accepted && !candidate.pruned)
                    {
                        anyAccepted = true;
                        float ratio = candidate.rotationSwingDegrees / Mathf.Max(referenceSwing, 1e-4f);
                        if (ratio >= 0.5f)
                        {
                            candidate.stiffnessBinarySearch = true;
                            if (bestAccepted == null || candidate.combinedError < bestAccepted.combinedError - 1e-6f)
                                bestAccepted = candidate;
                        }
                    }
                }
                if (anyAccepted) highK = midK; else lowK = midK;
            }
            return bestAccepted;
        }

        private static string RefitLabel(SimFrame center)
        {
            switch (center)
            {
                case SimFrame.Parent: return "parentRefit";
                case SimFrame.AvatarRoot: return "avatarRootRefit";
                default: return "worldRefit";
            }
        }

        private static string FitLabel(SimFrame center)
        {
            switch (center)
            {
                case SimFrame.Parent: return "parentFit";
                case SimFrame.AvatarRoot: return "avatarRootFit";
                default: return "worldFit";
            }
        }

        private static Result SelectCore(Context context, Vrm0SpringParams current, Vrm0SpringParams fallbackParams,
            string fallbackLabel, Vrm0SpringParams analytic,
            Vrm0SpecProfile profile, float effectiveLength, bool againstGravity, IList<SimFrame> centers,
            bool gridSearch, IDictionary<SimFrame, Vrm0SpringParams> fits, SpringLocomotionGuard.FlowResult beforeFlow,
            IList<Vrm0SpringParams> extraCandidates = null, bool deepenSearch = false)
        {
            var result = new Result { parameters = current, selected = "current", before = beforeFlow };
            var candidates = new List<Candidate>();
            float bestAcceptedScore = float.PositiveInfinity;
            Candidate Existing(Vrm0SpringParams p)
            {
                foreach (var existing in candidates) if (SameParameters(existing.parameters, p)) return existing;
                return null;
            }
            void AddUnique(Candidate c)
            {
                if (c == null) return;
                if (Existing(c.parameters) != null) return;
                candidates.Add(c);
                if (c.accepted && !c.pruned && c.combinedError < bestAcceptedScore) bestAcceptedScore = c.combinedError;
            }
            float gravityCap = GravityCap(profile, effectiveLength, current, againstGravity);

            void EvaluateIfNew(Vrm0SpringParams p, string label, float limit, float directionLimit)
            {
                if (Existing(p) != null) return;
                AddUnique(context.Evaluate(p, label, true, float.PositiveInfinity, limit, directionLimit));
            }
            string baselineLabel = fallbackLabel == "centerOnlyFallback" ? "centerOnly"
                : fallbackLabel == "currentFallback" ? "current" : fallbackLabel;
            var fallback = context.Evaluate(fallbackParams, baselineLabel, true);
            AddUnique(fallback);
            float restLimit = Mathf.Abs(fallback.restOffset - fallback.restReference) + RestWorseningMarginDegrees;
            float restDirectionLimit = DisableRestGravityForComparison
                ? float.PositiveInfinity
                : fallback.restDirectionError + RestWorseningMarginDegrees;
            fallback.restOk = true;
            if (centers.Contains(current.center)) EvaluateIfNew(current, "current", restLimit, restDirectionLimit);
            int refineRounds = deepenSearch ? 2 : RefineRounds;
            foreach (var center in centers)
            {
                var centered = WithCenter(current, center);
                if (center != current.center) EvaluateIfNew(centered, "centerOnly", restLimit, restDirectionLimit);
                var seeds = new List<Vrm0SpringParams>();
                if (fits != null && fits.TryGetValue(center, out var fitted)) seeds.Add(fitted);
                if (center == SimFrame.World && analytic.center == SimFrame.World) seeds.Add(analytic);
                seeds.RemoveAll(seed => Existing(WithCenter(seed, center)) != null);
                if (gridSearch)
                {
                    var outcome = SearchAtCenter(context, center, centered, profile, effectiveLength, againstGravity, seeds,
                        RefitLabel(center), bestAcceptedScore, restLimit, restDirectionLimit, refineRounds);
                    AddUnique(outcome.DiagnosticCandidate(RefitLabel(center)));
                }
                else if (fits != null && fits.TryGetValue(center, out var seed))
                {
                    EvaluateIfNew(WithCenter(seed, center), FitLabel(center), restLimit, restDirectionLimit);
                }
            }
            if (extraCandidates != null)
                foreach (var extra in extraCandidates) EvaluateIfNew(extra, "worldFitCenterOnly", restLimit, restDirectionLimit);
            if (PreviousStill3ForComparison)
            {
                var previousProvisional = Pick(candidates, fallback) ?? fallback;
                if (previousProvisional != null && !previousProvisional.pruned &&
                    Context.GravityFitApplies(context.source, previousProvisional.parameters) &&
                    context.TryFitRestGravity(previousProvisional.parameters, gravityCap, out var previousFitted) &&
                    Existing(previousFitted) == null)
                {
                    var gravityCandidate = context.Evaluate(previousFitted, previousProvisional.label, true,
                        float.PositiveInfinity, restLimit, restDirectionLimit);
                    gravityCandidate.restGravityRefit = true;
                    AddUnique(gravityCandidate);
                }
            }
            else if (!DisableRestGravityForComparison && current.gravityPower <= gravityCap + 1e-3f)
            {
                var provisional = Pick(candidates, fallback);
                bool substituteFound = provisional != null;
                if (provisional == null)
                {
                    bool ignored;
                    var flowPool = candidates.Where(c => c.flowSafe && c.restOk && !c.pruned).ToList();
                    if (flowPool.Count > 0)
                    {
                        provisional = PickRestFromPool(flowPool, fallback, out ignored);
                        substituteFound = provisional != null && !SameParameters(provisional.parameters, fallback.parameters);
                    }
                    else
                    {
                        var avatarPool = candidates.Where(c => !c.pruned && c.restOk &&
                            c.parameters.center == SimFrame.AvatarRoot).ToList();
                        if (avatarPool.Count > 0)
                        {
                            provisional = PickRestFromPool(avatarPool, fallback, out ignored);
                            substituteFound = provisional != null && !SameParameters(provisional.parameters, fallback.parameters);
                        }
                    }
                }
                provisional = provisional ?? fallback;
                foreach (var refined in RefineCandidate(context, provisional, profile, effectiveLength, againstGravity,
                             gravityCap, restLimit, restDirectionLimit))
                    AddUnique(refined);
                if (!substituteFound)
                {
                    var seenCenters = new HashSet<SimFrame> { provisional.parameters.center };
                    foreach (var center in centers)
                    {
                        if (!seenCenters.Add(center)) continue;
                        Candidate perCenter = null;
                        foreach (var c in candidates)
                            if (!c.pruned && c.parameters.center == center &&
                                (perCenter == null || c.combinedError < perCenter.combinedError - 1e-6f))
                                perCenter = c;
                        if (perCenter == null) continue;
                        foreach (var refined in RefineCandidate(context, perCenter, profile, effectiveLength,
                                     againstGravity, gravityCap, restLimit, restDirectionLimit))
                            AddUnique(refined);
                    }
                }
            }
            foreach (var c in candidates) result.candidates.Add(c);
            bool conflict = false;
            Candidate picked;
            string selectedLabel;
            if (DisableRestGravityForComparison)
            {
                picked = Pick(candidates, fallback);
                selectedLabel = picked != null ? picked.label : null;
                if (picked == null)
                {
                    Candidate flowBest = null;
                    foreach (var c in candidates)
                        if (c.flowSafe && c.restOk && !c.pruned &&
                            (flowBest == null || c.combinedError < flowBest.combinedError - 1e-6f)) flowBest = c;
                    if (flowBest != null) { picked = flowBest; selectedLabel = "flowSafeFallback"; }
                    else
                    {
                        Candidate avatarBest = null;
                        foreach (var c in candidates)
                            if (!c.pruned && c.restOk && c.parameters.center == SimFrame.AvatarRoot &&
                                (avatarBest == null || c.combinedError < avatarBest.combinedError - 1e-6f)) avatarBest = c;
                        if (avatarBest != null) { picked = avatarBest; selectedLabel = "avatarRootFallback"; }
                    }
                }
            }
            else
            {
                picked = PickWithRest(candidates, fallback, out conflict);
                selectedLabel = picked != null ? picked.label : null;
                if (picked == null)
                {
                    bool fallbackConflict = false;
                    var flowPool = candidates.Where(c => c.flowSafe && c.restOk && !c.pruned).ToList();
                    if (flowPool.Count > 0)
                    {
                        picked = PickRestFromPool(flowPool, fallback, out fallbackConflict);
                        selectedLabel = "flowSafeFallback";
                    }
                    else
                    {
                        var avatarPool = candidates.Where(c => !c.pruned && c.restOk && c.parameters.center == SimFrame.AvatarRoot).ToList();
                        if (avatarPool.Count > 0)
                        {
                            picked = PickRestFromPool(avatarPool, fallback, out fallbackConflict);
                            selectedLabel = "avatarRootFallback";
                        }
                    }
                    if (fallbackConflict && picked != null) picked.restPriorityConflict = true;
                }
            }
            if (conflict && picked != null) picked.restPriorityConflict = true;
            var chosen = picked ?? fallback;
            if (!chosen.flowComplete)
            {
                var complete = context.Evaluate(chosen.parameters, chosen.label, false, float.PositiveInfinity, restLimit, restDirectionLimit);
                complete.label = chosen.label;
                complete.restGravityRefit = chosen.restGravityRefit;
                complete.restPriorityConflict = chosen.restPriorityConflict;
                chosen = complete;
                for (int i = 0; i < result.candidates.Count; i++)
                    if (SameParameters(result.candidates[i].parameters, chosen.parameters)) result.candidates[i] = chosen;
            }
            result.Take(chosen, selectedLabel ?? fallbackLabel);
            result.restConflict = chosen.restPriorityConflict;
            result.changedCenter = result.parameters.center != current.center;
            result.after = chosen.flow;
            result.stillUnsafe = !result.flowSafe;
            if (!DisableRestGravityForComparison && !PreviousStill3ForComparison &&
                chosen.accepted && !chosen.pruned)
            {
                var binary = BinaryStiffnessSearch(context, chosen, restLimit, restDirectionLimit,
                    result.candidates, out bool searched);
                if (searched) result.stiffnessBinarySearches++;
                if (binary != null)
                {
                    result.Take(binary, selectedLabel ?? fallbackLabel);
                    result.restConflict = binary.restPriorityConflict;
                    result.after = binary.flow;
                    result.stillUnsafe = !result.flowSafe;
                }
            }
            return result;
        }

        internal static Result SelectGravityOnly(SimChain chain, SpecChainSource source, Vrm0SpringParams current,
            Vrm0SpringParams analytic, Vrm0SpecProfile profile, float effectiveLength, bool againstGravity,
            IList<SimSphere> colliders, SpringLocomotionGuard.FlowResult beforeFlow, string label)
        {
            if (chain == null || source == null || chain.Count == 0)
                return new Result { parameters = current, selected = label, flowSafe = true, before = beforeFlow };
            return SelectGravityOnly(Context.Create(chain, source, colliders), current, profile, effectiveLength,
                againstGravity, beforeFlow, label, null);
        }

        internal static Result SelectGravityOnly(Context context, Vrm0SpringParams current,
            Vrm0SpecProfile profile, float effectiveLength, bool againstGravity,
            SpringLocomotionGuard.FlowResult beforeFlow, string label, Vrm0SpringParams? knownFitted)
        {
            var result = new Result { parameters = current, selected = label, flowSafe = true, before = beforeFlow };
            if (context == null || context.chain == null || context.chain.Count == 0 || context.source == null) return result;
            var raw = context.Evaluate(current, label, true);
            if (!PreviousStill3ForComparison && !raw.accepted && !raw.flowComplete && !raw.pruned)
                raw = context.Evaluate(current, label, false);
            raw.label = label;
            var candidates = new List<Candidate> { raw };
            if (!DisableRestGravityForComparison)
            {
                float gravityCap = GravityCap(profile, effectiveLength, current, againstGravity);
                float scalarLimit = Mathf.Abs(raw.restOffset - raw.restReference) + RestWorseningMarginDegrees;
                float directionLimit = raw.restDirectionError + RestWorseningMarginDegrees;
                if (PreviousStill3ForComparison)
                {
                    if (raw.accepted && !raw.pruned)
                    {
                        Vrm0SpringParams previousFitted = current;
                        bool found = knownFitted.HasValue;
                        if (found) previousFitted = knownFitted.Value;
                        else found = Context.GravityFitApplies(context.source, current) &&
                                     context.TryFitRestGravity(current, gravityCap, out previousFitted);
                        if (found)
                        {
                            var gravityCandidate = context.Evaluate(previousFitted, label, true,
                                float.PositiveInfinity, scalarLimit, directionLimit);
                            gravityCandidate.label = label;
                            gravityCandidate.restGravityRefit = true;
                            candidates.Add(gravityCandidate);
                        }
                    }
                }
                else foreach (var refined in RefineCandidate(context, raw, profile, effectiveLength, againstGravity,
                             gravityCap, scalarLimit, directionLimit, knownFitted))
                {
                    if (candidates.Any(c => SameParameters(c.parameters, refined.parameters))) continue;
                    candidates.Add(refined);
                }
            }
            Candidate picked = null;
            if (PreviousStill3ForComparison)
            {
                picked = raw;
                if (raw.accepted && !raw.pruned)
                {
                    var gravityCandidate = candidates.FirstOrDefault(c => c.restGravityRefit);
                    if (gravityCandidate != null && gravityCandidate.accepted && !gravityCandidate.pruned)
                    {
                        picked = PickRestFromPool(new List<Candidate> { raw, gravityCandidate }, raw, out bool previousConflict);
                        if (picked == null) picked = raw;
                        else if (previousConflict) picked.restPriorityConflict = true;
                    }
                }
            }
            else if (!DisableRestGravityForComparison)
            {
                bool hasAccepted = candidates.Any(c => c.accepted && !c.pruned);
                if (hasAccepted)
                {
                    picked = PickWithRest(candidates, raw, out bool acceptedConflict);
                    if (picked != null && acceptedConflict) picked.restPriorityConflict = true;
                }
                else
                {
                    float rawSwing = raw.maxSwingExcess;
                    float rawLimit = raw.maxLimitExcess;
                    var eligible = new List<Candidate>();
                    foreach (var c in candidates)
                    {
                        if (c == raw || c.pruned) continue;
                        if (raw.flowSafe && !c.flowSafe) continue;
                        if (c.maxSwingExcess > rawSwing + RestResponsivenessMarginDegrees + 1e-4f) continue;
                        if (c.maxLimitExcess > rawLimit + RestResponsivenessMarginDegrees + 1e-4f) continue;
                        if (c.restDirectionError >= raw.restDirectionError - RestImprovementToleranceDegrees) continue;
                        eligible.Add(c);
                    }
                    if (eligible.Count > 0)
                    {
                        picked = PickRestFromPool(eligible, raw, out bool conflict);
                        if (picked != null && conflict) picked.restPriorityConflict = true;
                    }
                }
                if (picked == null) picked = raw;
            }
            else picked = raw;
            result.candidates.AddRange(candidates);
            result.Take(picked, label);
            result.restConflict = picked.restPriorityConflict;
            result.after = picked.flow;
            result.stillUnsafe = !result.flowSafe;
            if (!DisableRestGravityForComparison && !PreviousStill3ForComparison &&
                picked.accepted && !picked.pruned)
            {
                float scalarLimit = Mathf.Abs(raw.restOffset - raw.restReference) + RestWorseningMarginDegrees;
                float directionLimit = raw.restDirectionError + RestWorseningMarginDegrees;
                var binary = BinaryStiffnessSearch(context, picked, scalarLimit, directionLimit,
                    result.candidates, out bool searched);
                if (searched) result.stiffnessBinarySearches++;
                if (binary != null)
                {
                    result.Take(binary, label);
                    result.restConflict = binary.restPriorityConflict;
                    result.after = binary.flow;
                    result.stillUnsafe = !result.flowSafe;
                }
            }
            return result;
        }

        internal static Result SelectWorldFlow(SimChain chain, SpecChainSource source, Vrm0SpringParams current,
            Vrm0SpringParams analytic, Vrm0SpecProfile profile, float effectiveLength, bool againstGravity,
            IList<SimSphere> colliders, bool clusterOutput, IDictionary<SimFrame, Vrm0SpringParams> fits)
        {
            var result = new Result { parameters = current, selected = "unchanged", flowSafe = true };
            if (chain == null || source == null || chain.Count == 0 || current.center != SimFrame.World) return result;
            SpringLocomotionGuard.FlowResult before = null;
            if (!clusterOutput)
            {
                before = SpringLocomotionGuard.MeasureWorldCenterFlow(chain, source, current, colliders);
                if (!before.Unsafe)
                {
                    result.before = before;
                    result.selected = "worldUnchanged";
                    bool earlyCheck = !DisableRestGravityForComparison &&
                        (Context.GravityFitApplies(source, current) ||
                         (!PreviousStill3ForComparison && source.limitType != SpecLimitType.None));
                    if (earlyCheck)
                    {
                        var restContext = Context.Create(chain, source, colliders);
                        float cap = GravityCap(profile, effectiveLength, current, againstGravity);
                        if (restContext.TryFitRestGravity(current, cap, out var fittedGravity))
                            return SelectGravityOnly(restContext, current, profile, effectiveLength,
                                againstGravity, before, "worldUnchanged", fittedGravity);
                        if (!PreviousStill3ForComparison && source.limitType != SpecLimitType.None)
                            return SelectGravityOnly(restContext, current, profile, effectiveLength,
                                againstGravity, before, "worldUnchanged", null);
                    }
                    return result;
                }
            }
            var context = Context.Create(chain, source, colliders);
            float immobile = SpringLocomotionGuard.WeightedImmobile(chain, source);
            var centers = new List<SimFrame>();
            if (!clusterOutput) centers.Add(SimFrame.World);
            centers.Add(SimFrame.AvatarRoot);
            if (AllMotionSelectionApplies(source, immobile)) centers.Add(SimFrame.Parent);
            var legacy = WithCenter(current, SimFrame.AvatarRoot);
            return SelectCore(context, current, legacy, "centerOnlyFallback", analytic, profile, effectiveLength,
                againstGravity, centers, true, fits, before, null, !clusterOutput);
        }

        internal static Result SelectAllMotion(SimChain chain, SpecChainSource source, Vrm0SpringParams current,
            Vrm0SpringParams analytic, Vrm0SpecProfile profile, float effectiveLength, bool againstGravity,
            IList<SimSphere> colliders, bool clusterOutput, IDictionary<SimFrame, Vrm0SpringParams> fits)
        {
            if (chain == null || source == null || chain.Count == 0)
                return new Result { parameters = current, selected = "current", flowSafe = true };
            var context = Context.Create(chain, source, colliders);
            var centers = new List<SimFrame> { SimFrame.Parent, SimFrame.AvatarRoot };
            if (!clusterOutput && fits != null && fits.ContainsKey(SimFrame.World)) centers.Add(SimFrame.World);
            var extra = new List<Vrm0SpringParams>();
            if (fits != null && fits.TryGetValue(SimFrame.World, out var worldFit))
                extra.Add(WithCenter(worldFit, SimFrame.AvatarRoot));
            bool worldFallback = clusterOutput && current.center == SimFrame.World;
            var fallback = worldFallback ? WithCenter(current, SimFrame.AvatarRoot) : current;
            return SelectCore(context, current, fallback, worldFallback ? "centerOnlyFallback" : "currentFallback",
                analytic, profile, effectiveLength, againstGravity, centers, false, fits, null, extra);
        }
    }
}
