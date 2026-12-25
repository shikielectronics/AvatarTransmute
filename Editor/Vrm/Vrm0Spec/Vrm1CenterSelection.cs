using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace AvatarTransmute.Vrm.Vrm0Spec
{
    /// <summary>
    /// Final VRM 1.0 center / strength choice for one chain, scored against the original PhysBone.
    ///
    /// A VRM center removes 100 % of its node's motion, so a partial Immobile α has no center of its
    /// own. In the VRM 1.0 step with a World center a single bone whose head moves at a steady speed v across
    /// its rest direction, without gravity, limits or contact, settles at tan θ = d v / k, whatever the frame
    /// rate; PhysBone settles at an angle proportional to (1 − α) v. Other chains only follow this roughly:
    /// it starts and orders the search, and every candidate is simulated. Multiplying d / k by the same (1 − α) therefore expresses a partial Immobile. Only G / k,
    /// the limits and the colliders enter the static equilibrium, so scaling k and G by one factor
    /// keeps the rest pose whatever center is chosen.
    ///
    /// AllMotion scales every excitation by (1 − α), so one lag d / k serves moving and turning.
    /// World Immobile scales translation only and leaves a compromise between the two. It is found by
    /// a search over (lag, drag) started from both analytic lags; the joint-to-joint ratios of the
    /// v4.1 result are kept, and the v4.1 result itself stays when nothing safe is measurably better.
    ///
    /// Angle limits and extended colliders are extensions that some viewers ignore, so a setting must be
    /// safe with and without them; likeness is scored with them. The user's stiffness multiplier is a
    /// deliberate departure from the original: likeness is scored without it, safety on the product.
    /// </summary>
    internal static class Vrm1CenterSelection
    {
        /// <summary>
        /// A candidate may swing this much more than the original at the same frame rate. PhysBone
        /// steps per frame, so its lag halves from 60 to 120 fps while the VRM lag stays: a match at
        /// 60 fps exceeds the original at 120 fps by half its angle. A 10° cap would therefore stop
        /// every part that lags more than 20° at 60 fps.
        /// </summary>
        internal const float MaxSwingExcessDegrees = 20f;
        /// <summary>What a part that hardly moves in the original may move more. It grows with the original's own
        /// swing up to the full allowance, so a still charm does not start to dangle.</summary>
        internal const float StillSwingExcessDegrees = 5f, SwingExcessPerDegree = 1f;
        /// <summary>How much further than both the original and the v4.1 result a bone may turn between two frames
        /// of a continuous motion. A part that swings as wide as the original can still snap over in one frame.</summary>
        internal const float MaxFrameJumpExcessDegrees = 20f;
        internal const float MaxLimitExcessDegrees = SpringCenterSelection.MaxLimitExcessDegrees;
        internal const float MaxReturnExcessDegrees = SpringLocomotionGuard.FlowReturnMarginDegrees;
        internal const float RestWorseningMarginDegrees = SpringCenterSelection.RestWorseningMarginDegrees;
        internal const float KeepCurrentMarginDegrees = SpringCenterSelection.KeepCurrentMarginDegrees;
        /// <summary>Beyond a right angle a hanging or trailing part visibly turns over.</summary>
        internal const float OverturnDegrees = 90f;
        /// <summary>A teleport or a 100 ms frame is a single jump that no World center hides where the viewer
        /// ignores the limits, so there only the way back counts.</summary>
        internal const float MaxReturnDelaySeconds = 0.5f;
        /// <summary>Loss of likeness (fraction of the chain length) allowed on trajectories captured from a real PhysBone.</summary>
        internal const float MaxCapturedErrorIncrease = 0.02f;
        /// <summary>Settling noise that does not count as a violation (degrees, metres).</summary>
        internal const float SafeToleranceDegrees = 0.1f, PenetrationTolerance = 1e-5f;
        /// <summary>Compared motion by motion, a contact in passing differs by some hundredths of a millimetre with any
        /// change of strength; this much is invisible.</summary>
        internal const float MovingPenetrationTolerance = 2e-4f;
        /// <summary>A result whose mean error is below this already looks like the original: no search.</summary>
        internal const float CloseEnoughDegrees = 1f;
        /// <summary>Score per degree of the worst violation: leads the search back into the safe region.</summary>
        internal const float ViolationWeight = 10f;
        /// <summary>A bone without drag never settles.</summary>
        internal const float MinDrag = 0.05f, MaxDrag = 1f;
        /// <summary>Search steps in ln(d / k) and d (halved twice), and the cost bound.</summary>
        internal const float FirstLagStep = 0.7f, FirstDragStep = 0.25f;
        internal const int StepHalvings = 2, MaxEvaluations = 80;

        internal sealed class Candidate
        {
            public string label;
            public Vrm1SpringParams parameters;
            /// <summary>Mean error (degrees) and the same plus the weighted violation.</summary>
            public float score, penalized;
            public float rotationError, flowError, rotationSwingError, flowSwingError;
            public float rotationSwing, rotationReferenceSwing;
            public float maxSwingExcess, maxLimitExcess, violation;
            /// <summary>Largest teleport swing beyond the original where the limits are ignored (reported, not judged).</summary>
            public float unlimitedTeleportExcess;
            public float restDirectionError, restPenetration;
            public bool complete, safe;
            /// <summary>Turns over or does not come back where the limits are ignored; the present output may
            /// keep a milder excess, but not this.</summary>
            public bool dangerous;
            public string rejection;
            /// <summary>Largest excess beyond both the condition and the present output, over every condition except
            /// the plain swing where the limits are ignored. A setting that is not safe may replace an unsafe
            /// present one only without any: a milder overturn does not pay for a snap or a deeper contact.</summary>
            public float worsening;
            /// <summary>As written, with every extension; and in viewers that ignore the limits.</summary>
            public Outcome[] outcomes, unlimitedOutcomes;
            internal ViewerState[] viewers;
        }

        internal struct ViewerState
        {
            public float restDirectionError, restPenetration;
            public Vector3[] settled;
            public Outcome[] outcomes;
            /// <summary>Whether this viewer supports the angle limits.</summary>
            public bool limits;
            /// <summary>The motion on which the chain turns over or does not come back here although the original
            /// does; null when there is none.</summary>
            public string danger;
            private float dangerExcess;

            internal void NoteDanger(float excess, string reason)
            {
                if (excess <= Mathf.Max(SafeToleranceDegrees, dangerExcess)) return;
                dangerExcess = excess;
                danger = reason;
            }
        }

        /// <summary>What the chain can touch, as written to the file.</summary>
        internal sealed class Surroundings
        {
            public float[] hitRadius;
            public IList<SimCollider> colliders;
            /// <summary>The shapes a viewer without the extended colliders uses; null when they are the same.</summary>
            public IList<SimCollider> fallbackColliders;
            /// <summary>Rest position of the hips (null when the chain does not follow them) and the same
            /// colliders with those under the hips attached to the turning frame.</summary>
            public Vector3? hipsPivot;
            public IList<SimCollider> hipsColliders, hipsFallbackColliders;
        }

        internal struct Outcome
        {
            public float rms, swing, peak, end, limitExcess, penetration;
            public FrameJump jump;
            /// <summary>Angle from the setting's own settled pose in the last frame, and the last time (s) that angle
            /// was above the return margin: a rest pose that differs from the original is judged on its own.</summary>
            public float unreturned, away;
        }

        /// <summary>Largest change of any bone between two frames in world space (degrees). Near the point opposite
        /// to its rest direction a bone can spin while its direction hardly changes, so both are kept.</summary>
        internal struct FrameJump
        {
            public float direction, turn;
        }

        internal sealed class Result
        {
            internal const string InvalidInput = "invalidInput";
            /// <summary>The chosen setting, and the same with the user's multiplier: exactly what is written.</summary>
            public Vrm1SpringParams parameters, written;
            public Candidate current, chosen;
            public string reason;
            public float stiffnessMultiplier;
            public int evaluations;
            public readonly List<Candidate> candidates = new List<Candidate>();
            internal IReadOnlyList<Probe> probes;
            internal Func<int, float> referenceSwing, referenceEnd;

            /// <summary>The selection in the form shared with the VRM 0.x guard.</summary>
            internal SpringLocomotionGuard.GuardChainDiagnostic Diagnostic(string chain, int rootNode, string rootName, int colliderCount)
            {
                var d = new SpringLocomotionGuard.GuardChainDiagnostic
                {
                    chain = chain, rootNode = rootNode, rootName = rootName, colliderCount = colliderCount,
                    centerBefore = candidates.Count > 0 ? current.parameters.center : parameters.center, centerAfter = parameters.center,
                    selectedRejection = reason
                };
                d.switched = d.centerBefore != d.centerAfter;
                if (chosen == null) return d;
                d.selectedCandidate = chosen.label;
                d.selectedRotationError = chosen.rotationError;
                d.selectedFlowError = chosen.flowError;
                d.selectedCombinedError = chosen.score;
                d.selectedRotationSwing = chosen.rotationSwing;
                d.selectedRotationReferenceSwing = chosen.rotationReferenceSwing;
                d.selectedRestDirectionError = chosen.restDirectionError;
                d.restOriginalPenetration = current.restPenetration;
                d.restOutputPenetration = chosen.restPenetration;
                d.before = Flow(current);
                d.after = Flow(chosen);
                d.stillUnsafe = d.after.Unsafe || !chosen.safe;
                foreach (var c in candidates)
                    d.candidates.Add(new SpringLocomotionGuard.GuardCandidateDiagnostic
                    {
                        label = c.label, center = c.parameters.center,
                        stiffness = Mean(c.parameters.stiffness), writtenStiffness = stiffnessMultiplier * Mean(c.parameters.stiffness),
                        drag = Mean(c.parameters.drag), gravityPower = Mean(c.parameters.gravityPower),
                        rotationError = c.rotationError, flowError = c.flowError, combinedError = c.score,
                        rotationSwingError = c.rotationSwingError, flowSwingError = c.flowSwingError,
                        restDirectionError = c.restDirectionError, swingExcess = c.maxSwingExcess, limitExcess = c.maxLimitExcess,
                        rotationSwing = c.rotationSwing, rotationReferenceSwing = c.rotationReferenceSwing,
                        flowSafe = c.safe, accepted = c == chosen, rejection = c.rejection ?? (c.complete ? null : "score")
                    });
                return d;
            }

            private SpringLocomotionGuard.FlowResult Flow(Candidate c)
            {
                var flow = new SpringLocomotionGuard.FlowResult();
                for (int k = 0; k < probes.Count; k++)
                    if (probes[k].flow)
                        flow.Record(probes[k].kind, probes[k].fps, probes[k].spike, c.outcomes[k].swing, c.outcomes[k].end,
                            referenceSwing(k), referenceEnd(k));
                return flow;
            }

            private static float Mean(float[] values)
            {
                float sum = 0f;
                foreach (float v in values) sum += v;
                return sum / values.Length;
            }
        }

        // ---------- probes ----------

        internal sealed class Probe
        {
            public string name;
            public SpringLocomotionGuard.FlowMotionKind kind;
            public int fps;
            public bool flow, spike, hips;
            public SimMotion motion;
        }

        private sealed class Reference
        {
            public Vector3[] directions;
            public float swing, peak, end, unreturned, away;
            public FrameJump jump;
        }

        private const float FallSpeed = 6f;
        /// <summary>The fit caps k by the bone length, but what a World center must withstand is a speed: a chain
        /// whose head starts at v stays upright only while k is well above v, however short its bones are.</summary>
        internal const float WorldStiffnessCap = 4f * FallSpeed;
        private static Probe[] flowProbes;
        /// <summary>Walk, run, turn, jump + fall and teleport on the avatar root (forward +Z, yaw +) at every
        /// supported frame rate, and the sustained ones with one 100 ms frame. Shared by all chains:
        /// the motion does not depend on the chain.</summary>
        internal static Probe[] FlowProbes => flowProbes ?? (flowProbes = BuildFlowProbes());

        private static Probe[] BuildFlowProbes()
        {
            var list = new List<Probe>();
            // the most demanding conditions first, so a losing candidate is abandoned early
            foreach (int fps in new[] { 120, 30, 60, 90 })
            {
                Add(list, "teleport", SpringLocomotionGuard.FlowMotionKind.Teleport, fps, 1.4f, 0f, Teleport);
                Add(list, "run", SpringLocomotionGuard.FlowMotionKind.Run, fps, 2.3f, 0f, t => Forward(5f, t));
                Add(list, "turn", SpringLocomotionGuard.FlowMotionKind.Turn, fps, 1.8f, 0f, Turn);
                Add(list, "jumpFall", SpringLocomotionGuard.FlowMotionKind.Fall, fps, 2.5f, 0f, JumpFall);
                Add(list, "walk", SpringLocomotionGuard.FlowMotionKind.Run, fps, 2.3f, 0f, t => Forward(1.4f, t));
            }
            Add(list, "run", SpringLocomotionGuard.FlowMotionKind.Run, 60, 2.3f, 0.65f, t => Forward(5f, t));
            Add(list, "turn", SpringLocomotionGuard.FlowMotionKind.Turn, 60, 1.8f, 0.7f, Turn);
            Add(list, "jumpFall", SpringLocomotionGuard.FlowMotionKind.Fall, 60, 2.5f, 1.6f, JumpFall);
            return list.ToArray();
        }

        private static void Add(List<Probe> list, string name, SpringLocomotionGuard.FlowMotionKind kind, int fps, float duration,
            float spikeAt, Func<float, SimPose> pose)
        {
            float dt = 1f / fps;
            bool spike = spikeAt > 0f, pending = spike;
            var times = new List<float> { 0f };
            var deltas = new List<float> { dt };
            float late = 0f;
            for (float t = 0f; t < duration - 1e-4f;)
            {
                float step = dt;
                if (pending && t >= spikeAt - 1e-4f) { step = SpringLocomotionGuard.FlowSpikeDt; late = step - dt; pending = false; }
                t = times.Count / (float)fps + late;
                times.Add(t);
                deltas.Add(step);
            }
            var motion = SimMotion.Static(times.Count, Vector3.zero);
            motion.deltaTime = dt;
            motion.frameDeltaTimes = deltas.ToArray();
            for (int f = 0; f < times.Count; f++) motion.avatarRoot[f] = pose(times[f]);
            list.Add(new Probe
            {
                name = name + "@" + fps.ToString(CultureInfo.InvariantCulture) + (spike ? "+spike" : ""),
                kind = kind, fps = fps, spike = spike, flow = true, motion = motion
            });
        }

        private static float Smooth(float x) { x = Mathf.Clamp01(x); return x * x * (3f - 2f * x); }
        private static float SmoothIntegral(float x) { x = Mathf.Clamp01(x); return x * x * x - 0.5f * x * x * x * x; }

        /// <summary>Rest 0.2 s, accelerate 0.3 s, hold 0.9 s, stop in 0.3 s.</summary>
        private static SimPose Forward(float speed, float t)
        {
            const float rest = 0.2f, ramp = 0.3f, hold = 0.9f;
            float x = speed * ramp * SmoothIntegral((t - rest) / ramp)
                      + speed * Mathf.Max(0f, Mathf.Min(t, rest + ramp + hold) - rest - ramp);
            float u = Mathf.Clamp01((t - rest - ramp - hold) / ramp);
            x += speed * ramp * (u - SmoothIntegral(u));
            return new SimPose(new Vector3(0f, 0f, x), Quaternion.identity);
        }

        private static SimPose Turn(float t) =>
            new SimPose(Vector3.zero, Quaternion.AngleAxis(180f * Mathf.Clamp01(t - 0.2f), Vector3.up));

        /// <summary>A 1 s ballistic jump (gravity 9.8 m/s²), landing, then a 3 m drop at <see cref="FallSpeed"/>.</summary>
        private static SimPose JumpFall(float t)
        {
            float y = 0f;
            if (t >= 0.2f && t < 1.2f) y = 4.9f * (t - 0.2f) * (1.2f - t);
            else if (t >= 1.4f) y = -FallSpeed * Mathf.Min(0.5f, t - 1.4f);
            return new SimPose(new Vector3(0f, y, 0f), Quaternion.identity);
        }

        private static SimPose Teleport(float t) =>
            new SimPose(new Vector3(0f, 0f, t >= 0.2f - 1e-4f ? 3f : 0f), Quaternion.identity);

        /// <summary>±30° about the real hips at slow and fast frame rates: only judged, because the original's
        /// likeness on rotations is already scored about the chain's own parent.</summary>
        private static Probe[] HipsProbes(Vector3 pivot)
        {
            var list = new List<Probe>();
            foreach (int fps in new[] { 60, 120, 30 })
                foreach (int sign in new[] { 1, -1 })
                    list.Add(new Probe
                    {
                        name = "hips" + (sign > 0 ? "+" : "-") + "@" + fps.ToString(CultureInfo.InvariantCulture), fps = fps, hips = true,
                        motion = SpringFinalGuard.HipsMotion(pivot, sign * SpringFinalGuard.HipsDegrees, fps)
                    });
            return list.ToArray();
        }

        // ---------- evaluation ----------

        internal sealed class Context
        {
            private readonly SimChain chain;
            private readonly SpecChainSource source;
            private readonly float[] hitRadius;
            private readonly Viewer[] viewers;
            private readonly float multiplier;
            private readonly Func<Vrm1SpringParams, float> capturedError;
            private readonly float[] inverseGravityRoom;
            private readonly int n;
            private readonly float meanLength;
            private readonly Vector3[] rest, limitAxis;
            private readonly float[] limitCos, limitDegrees;
            private readonly SimMotion restMotion;
            private readonly Vector3[] restReference;
            private readonly Probe[] probes;
            private readonly Reference[] references;
            private readonly int flowCount, rotationCount, scoredCount;
            private Vector3[] scratch = new Vector3[0];
            private readonly Vector3[] lastDirections;
            private readonly Quaternion[] lastRotations;

            private sealed class Viewer
            {
                public bool limits;
                public IList<SimCollider> colliders, hipsColliders;
            }

            internal IReadOnlyList<Probe> Probes => probes;
            internal float ReferenceSwing(int probe) => references[probe].swing;
            internal float ReferenceEnd(int probe) => references[probe].end;

            /// <param name="capturedError">Trajectory error on real PhysBone captures, when there are any.</param>
            internal Context(SimChain chain, SpecChainSource source, Vrm1JointLimit[] limits, Surroundings around,
                float multiplier = 1f, Func<Vrm1SpringParams, float> capturedError = null)
            {
                this.chain = chain;
                this.source = source;
                this.multiplier = multiplier;
                this.capturedError = capturedError;
                around = around ?? new Surroundings();
                n = chain.Count;
                hitRadius = around.hitRadius ?? new float[n];
                var list = new List<Viewer> { new Viewer { limits = true, colliders = around.colliders, hipsColliders = around.hipsColliders } };
                bool limited = false;
                if (limits != null) foreach (var limit in limits) limited |= limit.type != Vrm1JointLimit.None;
                if (limited) list.Add(new Viewer { colliders = around.colliders, hipsColliders = around.hipsColliders });
                if (around.fallbackColliders != null)
                {
                    list.Add(new Viewer { colliders = around.fallbackColliders, hipsColliders = around.hipsFallbackColliders });
                    if (limited)
                        list.Add(new Viewer { limits = true, colliders = around.fallbackColliders, hipsColliders = around.hipsFallbackColliders });
                }
                viewers = list.ToArray();
                if (Vrm1SpecFit.HasGravity(source) &&
                    Vector3.Dot(Vrm1SpecFit.EffectiveRestDirection(chain), Vrm1SpecFit.GravityDirection(chain, source)) < -0.5f)
                {
                    inverseGravityRoom = new float[n];
                    for (int i = 0; i < n; i++) inverseGravityRoom[i] = Vrm1SpecFit.InverseGravityLengthFactor * chain.SegmentLength(i);
                }
                for (int i = 0; i < n; i++) meanLength += chain.SegmentLength(i) / n;
                rest = new Vector3[n];
                for (int i = 0; i < n; i++) rest[i] = (chain.Tail(i) - chain.joints[i]).normalized;
                lastDirections = new Vector3[n];
                lastRotations = new Quaternion[n];
                if (source.limitType != SpecLimitType.None)
                {
                    limitAxis = new Vector3[n];
                    limitDegrees = new float[n];
                    limitCos = new float[n];
                    for (int i = 0; i < n; i++)
                    {
                        var j = source.joints[i];
                        limitAxis[i] = PhysBoneReferenceSolver.LimitAxis(source, i, Quaternion.identity, rest[i]);
                        limitDegrees[i] = source.limitType == SpecLimitType.Polar ? Mathf.Max(j.maxAngleX, j.maxAngleZ) : j.maxAngleX;
                        limitCos[i] = Mathf.Cos(Mathf.Min(180f, limitDegrees[i]) * Mathf.Deg2Rad);
                    }
                }
                restMotion = SimMotion.Static(SpringCenterSelection.RestSettleFrames, chain.parentPosition);
                restReference = Directions(restMotion, PhysBoneReferenceSolver.Run(chain, source, restMotion), restMotion.FrameCount - 1);
                var rotations = SpringCenterSelection.RotationProbes(chain);
                rotationCount = rotations.Length;
                flowCount = FlowProbes.Length;
                scoredCount = rotationCount + flowCount;
                var hips = around.hipsPivot.HasValue ? HipsProbes(around.hipsPivot.Value) : new Probe[0];
                probes = new Probe[scoredCount + hips.Length];
                Array.Copy(hips, 0, probes, scoredCount, hips.Length);
                for (int k = 0; k < rotationCount; k++)
                    probes[k] = new Probe { name = "rotation" + k.ToString(CultureInfo.InvariantCulture), fps = 60, motion = rotations[k] };
                Array.Copy(FlowProbes, 0, probes, rotationCount, flowCount);
                references = new Reference[probes.Length];
                for (int k = 0; k < probes.Length; k++) references[k] = BuildReference(probes[k].motion);
            }

            private Vector3[] Directions(SimMotion motion, SimTrajectory t, int frame)
            {
                var result = new Vector3[n];
                Directions(motion.Parent(frame), t.tails[frame], result, 0);
                return result;
            }

            /// <summary>Segment directions in the animated parent's frame.</summary>
            private void Directions(SimPose parent, Vector3[] tails, Vector3[] into, int offset)
            {
                var inverse = Quaternion.Inverse(parent.rotation);
                var head = parent.TransformPoint(chain.joints[0]);
                for (int i = 0; i < n; i++)
                {
                    into[offset + i] = inverse * (tails[i] - head).normalized;
                    head = tails[i];
                }
            }

            private Reference BuildReference(SimMotion motion)
            {
                var t = PhysBoneReferenceSolver.Run(chain, source, motion);
                int frames = motion.FrameCount;
                var r = new Reference { directions = new Vector3[frames * n] };
                var rotations = new Quaternion[n];
                float direction = 1f, turn = 1f;
                for (int f = 0; f < frames; f++)
                {
                    var parent = motion.Parent(f);
                    Directions(parent, t.tails[f], r.directions, f * n);
                    // PhysBone turns a bone like VRM does: the shortest way from its rest direction
                    var rotation = parent.rotation;
                    for (int i = 0; i < n; i++)
                        rotations[i] = rotation = Quaternion.FromToRotation(rotation * rest[i], parent.rotation * r.directions[f * n + i]) * rotation;
                    Jump(f, parent.rotation, r.directions, f * n, rotations, ref direction, ref turn);
                }
                r.jump = JumpDegrees(direction, turn);
                Extremes(r.directions, frames, out r.swing, out r.peak, out r.end);
                r.away = Away(motion, r.directions, restReference, out r.unreturned);
                return r;
            }

            /// <summary>Keeps the smallest cosines between a frame and the one before it.</summary>
            private void Jump(int frame, Quaternion parent, Vector3[] directions, int offset, Quaternion[] rotations, ref float direction, ref float turn)
            {
                for (int i = 0; i < n; i++)
                {
                    var d = parent * directions[offset + i];
                    if (frame > 0)
                    {
                        direction = Mathf.Min(direction, Vector3.Dot(d, lastDirections[i]));
                        turn = Mathf.Min(turn, Mathf.Abs(Quaternion.Dot(rotations[i], lastRotations[i])));
                    }
                    lastDirections[i] = d;
                    lastRotations[i] = rotations[i];
                }
            }

            private static FrameJump JumpDegrees(float direction, float turn) =>
                new FrameJump { direction = Degrees(direction), turn = 2f * Degrees(turn) };

            /// <summary>swing = largest angle from the last frame, peak / end = angle from rest.</summary>
            private void Extremes(Vector3[] directions, int frames, out float swing, out float peak, out float end)
            {
                float swingDot = 1f, peakDot = 1f, endDot = 1f;
                int last = (frames - 1) * n;
                for (int f = 0; f < frames; f++)
                {
                    float frameDot = 1f;
                    for (int i = 0; i < n; i++)
                    {
                        var d = directions[f * n + i];
                        swingDot = Mathf.Min(swingDot, Vector3.Dot(d, directions[last + i]));
                        frameDot = Mathf.Min(frameDot, Vector3.Dot(d, rest[i]));
                    }
                    peakDot = Mathf.Min(peakDot, frameDot);
                    if (f == frames - 1) endDot = frameDot;
                }
                swing = Degrees(swingDot);
                peak = Degrees(peakDot);
                end = Degrees(endDot);
            }

            private float Away(SimMotion motion, Vector3[] directions, Vector3[] settled, out float unreturned)
            {
                float margin = Mathf.Cos(MaxReturnExcessDegrees * Mathf.Deg2Rad), time = 0f, away = 0f, dot = 1f;
                for (int f = 0; f < motion.FrameCount; f++)
                {
                    if (f > 0) time += motion.DeltaTimeAt(f);
                    dot = 1f;
                    for (int i = 0; i < n; i++) dot = Mathf.Min(dot, Vector3.Dot(directions[f * n + i], settled[i]));
                    if (dot < margin) away = time;
                }
                unreturned = Degrees(dot);
                return away;
            }

            private static float Degrees(float cos) => Mathf.Acos(Mathf.Clamp(cos, -1f, 1f)) * Mathf.Rad2Deg;

            private float Penetration(IList<SimCollider> colliders, SimMotion motion, int frame, Vector3[] tails)
            {
                float depth = 0f;
                for (int c = 0; c < colliders.Count; c++)
                {
                    var posed = colliders[c].At(motion.FramePose(colliders[c].frame, frame));
                    for (int i = 0; i < n; i++) depth = Mathf.Max(depth, posed.Depth(tails[i], hitRadius[i]));
                }
                return depth;
            }

            private Outcome Measure(Viewer viewer, int probe, Vrm1SpringParams p, Vector3[] settled)
            {
                var motion = probes[probe].motion;
                var reference = references[probe];
                var colliders = probes[probe].hips ? viewer.hipsColliders : viewer.colliders;
                if (colliders != null && colliders.Count == 0) colliders = null;
                p = Seen(viewer, p);
                int frames = motion.FrameCount;
                if (scratch.Length < frames * n) scratch = new Vector3[frames * n];
                var directions = scratch;
                var o = new Outcome();
                double squares = 0;
                float direction = 1f, turn = 1f;
                Vrm1SpringSimulator.ForEachFrame(chain, motion, p, colliders, null, hitRadius, (f, parent, tails, rotations) =>
                {
                    Directions(parent, tails, directions, f * n);
                    Jump(f, parent.rotation, directions, f * n, rotations, ref direction, ref turn);
                    for (int i = 0; i < n; i++)
                    {
                        float a = Degrees(Vector3.Dot(directions[f * n + i], reference.directions[f * n + i]));
                        squares += a * a;
                    }
                    if (limitAxis != null && viewer.limits)
                    {
                        var head = parent.TransformPoint(chain.joints[0]);
                        for (int i = 0; i < n; i++)
                        {
                            var axis = (i == 0 ? parent.rotation : rotations[i - 1]) * limitAxis[i];
                            float dot = Vector3.Dot(axis, (tails[i] - head).normalized);
                            if (dot < limitCos[i]) o.limitExcess = Mathf.Max(o.limitExcess, Degrees(dot) - limitDegrees[i]);
                            head = tails[i];
                        }
                    }
                    if (colliders != null) o.penetration = Mathf.Max(o.penetration, Penetration(colliders, motion, f, tails));
                });
                o.rms = (float)Math.Sqrt(squares / (frames * n));
                o.jump = JumpDegrees(direction, turn);
                Extremes(directions, frames, out o.swing, out o.peak, out o.end);
                o.away = Away(motion, directions, settled, out o.unreturned);
                return o;
            }

            private static Vrm1SpringParams Seen(Viewer viewer, Vrm1SpringParams p) => viewer.limits || p.limits == null ? p
                : new Vrm1SpringParams
                {
                    stiffness = p.stiffness, drag = p.drag, gravityPower = p.gravityPower, gravityDir = p.gravityDir,
                    center = p.center, limits = null
                };

            private ViewerState MeasureRest(Viewer viewer, Vrm1SpringParams p)
            {
                var state = new ViewerState { settled = new Vector3[n], outcomes = new Outcome[probes.Length], limits = viewer.limits };
                int last = restMotion.FrameCount - 1;
                var colliders = viewer.colliders != null && viewer.colliders.Count > 0 ? viewer.colliders : null;
                Vrm1SpringSimulator.ForEachFrame(chain, restMotion, Seen(viewer, p), colliders, null, hitRadius, (f, parent, tails, rotations) =>
                {
                    if (f != last) return;
                    Directions(parent, tails, state.settled, 0);
                    var head = parent.TransformPoint(chain.joints[0]);
                    for (int i = 0; i < n; i++)
                    {
                        state.restDirectionError = Mathf.Max(state.restDirectionError, Vector3.Angle(tails[i] - head, restReference[i]));
                        head = tails[i];
                    }
                    if (colliders != null) state.restPenetration = Penetration(colliders, restMotion, f, tails);
                });
                return state;
            }

            /// <summary>
            /// Scores one setting. <paramref name="baseline"/> (null for the baseline itself) sets what may
            /// not get worse: where the present output already violates a condition, that violation is the
            /// bound. The run stops as soon as the score cannot fall below <paramref name="bound"/>.
            /// </summary>
            internal Candidate Evaluate(Vrm1SpringParams p, string label, Candidate baseline, float bound = float.PositiveInfinity,
                bool safeOnly = false)
            {
                var c = new Candidate { label = label, parameters = p, viewers = new ViewerState[viewers.Length] };
                var written = Scaled(p, multiplier);
                if (!Finite(p))
                {
                    Violate(c, float.PositiveInfinity, "invalid");
                    c.penalized = bound;
                    return c;
                }
                for (int v = 0; v < viewers.Length; v++)
                {
                    var state = c.viewers[v] = MeasureRest(viewers[v], written);
                    if (v == 0) { c.restDirectionError = state.restDirectionError; c.restPenetration = state.restPenetration; }
                    if (baseline == null) continue;
                    Violate(c, state.restDirectionError - baseline.viewers[v].restDirectionError - RestWorseningMarginDegrees, "rest");
                    Violate(c, PenetrationDegrees(state.restPenetration - baseline.viewers[v].restPenetration), "restPenetration");
                }
                c.outcomes = c.viewers[0].outcomes;
                c.unlimitedOutcomes = c.viewers[viewers.Length > 1 ? 1 : 0].outcomes;
                if (baseline != null)
                {
                    CheckInverseGravity(c, written, Scaled(baseline.parameters, multiplier));
                    if (safeOnly && c.violation > SafeToleranceDegrees || ViolationWeight * c.violation >= bound) { c.penalized = bound; return c; }
                    if (capturedError != null)
                        Violate(c, (capturedError(written) - capturedError(Scaled(baseline.parameters, multiplier)) - MaxCapturedErrorIncrease) * Mathf.Rad2Deg, "captured");
                }
                float error = 0f;
                for (int k = 0; k < probes.Length; k++)
                {
                    var r = references[k];
                    for (int v = 0; v < viewers.Length; v++)
                    {
                        var o = c.viewers[v].outcomes[k] = Measure(viewers[v], k, written, c.viewers[v].settled);
                        if (float.IsNaN(o.rms) || float.IsInfinity(o.rms)) Violate(c, float.PositiveInfinity, "invalid " + probes[k].name);
                        if (viewers[v].limits) CheckLimited(c, v, k, o, baseline);
                        if (!viewers[v].limits || viewers.Length == 1) CheckUnlimited(c, v, k, o, baseline);
                        if (baseline == null) continue;
                        CheckJump(c, k, o.jump, baseline.viewers[v].outcomes[k].jump);
                        Violate(c, PenetrationDegrees(o.penetration - baseline.viewers[v].outcomes[k].penetration, MovingPenetrationTolerance), "penetration " + probes[k].name);
                    }
                    if (k < scoredCount) error += Score(c, k, multiplier == 1f ? c.outcomes[k] : Measure(viewers[0], k, p, c.viewers[0].settled));
                    if (baseline != null && (safeOnly && c.violation > SafeToleranceDegrees || error + ViolationWeight * c.violation >= bound))
                    {
                        c.penalized = bound;
                        c.score = error;
                        return c;
                    }
                }
                c.score = error;
                c.complete = true;
                c.safe = c.violation <= SafeToleranceDegrees;
                c.penalized = c.score + (c.safe ? 0f : ViolationWeight * c.violation);
                return c;
            }

            private float Score(Candidate c, int k, Outcome o)
            {
                var r = references[k];
                float difference = Mathf.Abs(o.swing - r.swing) + Mathf.Max(0f, SpringCenterSelection.StoppedRatioMin * r.swing - o.swing);
                bool flow = k >= rotationCount;
                if (flow) { c.flowError += o.rms / flowCount; c.flowSwingError += difference / flowCount; }
                else
                {
                    c.rotationError += o.rms / rotationCount;
                    c.rotationSwingError += difference / rotationCount;
                    c.rotationSwing = Mathf.Max(c.rotationSwing, o.swing);
                    c.rotationReferenceSwing = Mathf.Max(c.rotationReferenceSwing, r.swing);
                }
                return 0.5f / (flow ? flowCount : rotationCount) * (o.rms + difference);
            }

            /// <summary>What an output may swing beyond an original that swings this much.</summary>
            private static float SwingAllowance(float original) =>
                Mathf.Min(MaxSwingExcessDegrees, StillSwingExcessDegrees + SwingExcessPerDegree * original);

            /// <summary>A teleport and a late frame are jumps by themselves.</summary>
            private void CheckJump(Candidate c, int k, FrameJump o, FrameJump present)
            {
                if (IsTeleport(k) || probes[k].spike) return;
                CheckJump(c, o.direction, references[k].jump.direction, present.direction, "jump " + probes[k].name);
                CheckJump(c, o.turn, references[k].jump.turn, present.turn, "spin " + probes[k].name);
            }

            private static void CheckJump(Candidate c, float o, float original, float present, string reason)
            {
                Violate(c, o - Mathf.Max(original, present) - MaxFrameJumpExcessDegrees, reason);
                if (original <= OverturnDegrees) Violate(c, o - Mathf.Max(OverturnDegrees - SafeToleranceDegrees, present), reason);
            }

            private bool IsTeleport(int k) => probes[k].flow && probes[k].kind == SpringLocomotionGuard.FlowMotionKind.Teleport;

            /// <summary>Limits supported: the bound is the original or, if worse, the present output in the same viewer.</summary>
            private void CheckLimited(Candidate c, int v, int k, Outcome o, Candidate baseline)
            {
                var r = references[k];
                string name = (v == 0 ? "" : "fallback ") + probes[k].name;
                if (v == 0)
                {
                    c.maxSwingExcess = Mathf.Max(c.maxSwingExcess, o.swing - r.swing);
                    c.maxLimitExcess = Mathf.Max(c.maxLimitExcess, o.limitExcess);
                }
                ref var viewer = ref c.viewers[v];
                if (!IsTeleport(k) && !probes[k].spike)
                {
                    if (r.swing <= OverturnDegrees) viewer.NoteDanger(o.swing - OverturnDegrees, "overturn " + name);
                    if (r.peak <= OverturnDegrees) viewer.NoteDanger(o.peak - OverturnDegrees, "overturn " + name);
                }
                viewer.NoteDanger(o.unreturned - r.unreturned - MaxReturnExcessDegrees, "return " + name);
                if (baseline == null) return;
                var b = baseline.viewers[v].outcomes[k];
                Violate(c, o.swing - Mathf.Max(r.swing + SwingAllowance(r.swing), b.swing), "swing " + name);
                if (r.swing <= OverturnDegrees) Violate(c, o.swing - Mathf.Max(OverturnDegrees - SafeToleranceDegrees, b.swing), "overturn " + name);
                if (r.peak <= OverturnDegrees) Violate(c, o.peak - Mathf.Max(OverturnDegrees - SafeToleranceDegrees, b.peak), "overturn " + name);
                Violate(c, o.end - Mathf.Max(r.end + MaxReturnExcessDegrees, b.end), "return " + name);
                Violate(c, o.limitExcess - Mathf.Max(MaxLimitExcessDegrees, b.limitExcess), "limit " + name);
            }

            /// <summary>Limits ignored: absolute, so an unsafe present output does not excuse its replacement.</summary>
            private void CheckUnlimited(Candidate c, int v, int k, Outcome o, Candidate baseline)
            {
                var r = references[k];
                var b = baseline == null ? default : baseline.viewers[v].outcomes[k];
                string name = "unlimited " + probes[k].name;
                Endanger(c, v, o.unreturned - r.unreturned - MaxReturnExcessDegrees, o.unreturned - b.unreturned, "return " + name);
                // coming to rest on the far side counts as returned above, but not for a replacement that is not safe itself
                c.worsening = Mathf.Max(c.worsening, o.end - Mathf.Max(r.end + MaxReturnExcessDegrees, b.end));
                bool teleport = IsTeleport(k);
                if (teleport) c.unlimitedTeleportExcess = Mathf.Max(c.unlimitedTeleportExcess, o.swing - r.swing);
                if (teleport || probes[k].spike)
                {
                    if (teleport && o.away - r.away > MaxReturnDelaySeconds)
                        Endanger(c, v, MaxReturnExcessDegrees, o.away > b.away ? MaxReturnExcessDegrees : 0f, "late " + name);
                    return;
                }
                // below a right angle a wider swing may be the price of no longer turning over or staying away
                Violate(c, o.swing - r.swing - SwingAllowance(r.swing) + SafeToleranceDegrees, "swing " + name, 0f);
                if (r.swing <= OverturnDegrees) Endanger(c, v, o.swing - OverturnDegrees + SafeToleranceDegrees, o.swing - b.swing, "overturn " + name);
                if (r.peak <= OverturnDegrees) Endanger(c, v, o.peak - OverturnDegrees + SafeToleranceDegrees, o.peak - b.peak, "overturn " + name);
            }

            private static void Endanger(Candidate c, int v, float excess, float sincePresent, string reason)
            {
                c.dangerous |= !(excess <= SafeToleranceDegrees);
                c.viewers[v].NoteDanger(excess, reason);
                Violate(c, excess, reason, sincePresent);
            }

            /// <summary>Gravity that holds a chain up needs enough stiffness; scaling both widens the gap between them.
            /// Where the present output is already past the bound a candidate may stay there but not go further.</summary>
            private void CheckInverseGravity(Candidate c, Vrm1SpringParams p, Vrm1SpringParams present)
            {
                if (inverseGravityRoom == null) return;
                for (int i = 0; i < n; i++)
                {
                    float allowed = Mathf.Max(inverseGravityRoom[i], present.gravityPower[i] - present.stiffness[i]);
                    if (p.gravityPower[i] - p.stiffness[i] > allowed + 1e-4f) Violate(c, OverturnDegrees, "inverseGravity");
                }
            }

            /// <summary>Added depth as the angle the mean segment would have to give way. It has its own
            /// tolerance, so any depth beyond that is past the angular one as well.</summary>
            private float PenetrationDegrees(float added, float tolerance = PenetrationTolerance) => added <= tolerance
                ? 0f : 2f * SafeToleranceDegrees + Mathf.Atan2(added, meanLength) * Mathf.Rad2Deg;

            /// <param name="sincePresent">How much worse than the present output, where the bound does not include it.</param>
            private static void Violate(Candidate c, float excess, string reason, float sincePresent = float.PositiveInfinity)
            {
                if (float.IsNaN(excess)) excess = float.PositiveInfinity;
                c.worsening = Mathf.Max(c.worsening, Mathf.Min(excess, sincePresent));
                if (excess <= c.violation) return;
                c.violation = excess;
                c.rejection = reason + "+" + excess.ToString("0.#", CultureInfo.InvariantCulture);
            }
        }

        // ---------- search ----------

        private static Vrm1SpringParams WithCenter(Vrm1SpringParams p, SimFrame center) => new Vrm1SpringParams
        {
            stiffness = p.stiffness, drag = p.drag, gravityPower = p.gravityPower, gravityDir = p.gravityDir, center = center, limits = p.limits
        };

        internal static Vrm1SpringParams Scaled(Vrm1SpringParams p, float stiffnessMultiplier)
        {
            if (stiffnessMultiplier == 1f) return p;
            var stiffness = new float[p.stiffness.Length];
            for (int i = 0; i < stiffness.Length; i++) stiffness[i] = p.stiffness[i] * stiffnessMultiplier;
            return new Vrm1SpringParams
            {
                stiffness = stiffness, drag = p.drag, gravityPower = p.gravityPower, gravityDir = p.gravityDir, center = p.center, limits = p.limits
            };
        }

        private static bool Finite(Vector3 v) => Finite(v.x) && Finite(v.y) && Finite(v.z);
        private static bool Finite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);
        internal static bool Finite(Vrm1SpringParams p)
        {
            bool finite = Finite(p.gravityDir);
            for (int i = 0; i < p.stiffness.Length; i++) finite &= Finite(p.stiffness[i]) && Finite(p.drag[i]) && Finite(p.gravityPower[i]);
            return finite;
        }

        private static bool Finite(Quaternion q) => Finite(q.x) && Finite(q.y) && Finite(q.z) && Finite(q.w);

        /// <summary>Everything the fit and the selection read. A single broken number would pass every
        /// comparison or spoil the coefficients without a trace.</summary>
        internal static bool Finite(SimChain chain, SpecChainSource source, Vrm1JointLimit[] limits, Surroundings around)
        {
            bool finite = Finite(chain.parentPosition);
            for (int i = 0; i < chain.Count; i++)
            {
                var j = source.joints[i];
                finite &= Finite(chain.joints[i]) && Finite(chain.Tail(i)) && Finite(j.pull) && Finite(j.spring) && Finite(j.stiffness) &&
                          Finite(j.gravity) && Finite(j.gravityFalloff) && Finite(j.immobile) && Finite(j.radius) &&
                          Finite(j.maxAngleX) && Finite(j.maxAngleZ) && Finite(j.limitRotation) && Finite(source.jointRestRotation[i]);
            }
            if (limits != null)
                foreach (var limit in limits)
                    finite &= limit.type == Vrm1JointLimit.None || Finite(limit.angle1) && Finite(limit.angle2) && Finite(limit.restFrame);
            if (around == null) return finite;
            if (around.hitRadius != null) foreach (float radius in around.hitRadius) finite &= Finite(radius);
            if (around.hipsPivot.HasValue) finite &= Finite(around.hipsPivot.Value);
            return finite && Finite(around.colliders) && Finite(around.fallbackColliders) &&
                   Finite(around.hipsColliders) && Finite(around.hipsFallbackColliders);
        }

        private static bool Finite(IList<SimCollider> colliders)
        {
            bool finite = true;
            if (colliders != null) foreach (var c in colliders) finite &= Finite(c.point) && Finite(c.end) && Finite(c.radius);
            return finite;
        }

        /// <param name="stiffnessMultiplier">The user's slider; the result is judged and returned with it applied.</param>
        /// <param name="allowWorld">False when the user asked for a center that ignores locomotion.</param>
        /// <param name="capturedError">Ultra: error against the captured trajectories. It gets the values as written,
        /// for the candidate and for the present result alike, so the multiplier itself is not held against either.</param>
        /// <param name="canWrite">Whether the file can name a center for this chain (null: every one). One that it cannot
        /// name is left out of the file, which every viewer reads as World, so it is judged as World.</param>
        internal static Result Select(SimChain chain, SpecChainSource source, Vrm1SpringParams current, Surroundings around = null,
            float stiffnessMultiplier = 1f, bool allowWorld = true, Func<Vrm1SpringParams, float> capturedError = null,
            Predicate<SimFrame> canWrite = null)
        {
            if (canWrite != null && current.center != SimFrame.World && !canWrite(current.center)) current = WithCenter(current, SimFrame.World);
            var result = Choose(chain, source, current, around, stiffnessMultiplier, allowWorld || current.center == SimFrame.World,
                capturedError, canWrite);
            result.stiffnessMultiplier = stiffnessMultiplier;
            result.written = Scaled(result.parameters, stiffnessMultiplier);
            return result;
        }

        private static Result Choose(SimChain chain, SpecChainSource source, Vrm1SpringParams current, Surroundings around,
            float stiffnessMultiplier, bool allowWorld, Func<Vrm1SpringParams, float> capturedError, Predicate<SimFrame> canWrite)
        {
            var result = new Result { parameters = current };
            if (!Finite(chain, source, current.limits, around)) { result.reason = Result.InvalidInput; return result; }
            if (!Finite(current)) { result.reason = "invalid"; return result; }
            var context = new Context(chain, source, current.limits, around, stiffnessMultiplier, capturedError);
            result.probes = context.Probes;
            result.referenceSwing = context.ReferenceSwing;
            result.referenceEnd = context.ReferenceEnd;
            Candidate Run(Vrm1SpringParams p, string label, Candidate baseline, float bound, bool safeOnly = false)
            {
                var c = context.Evaluate(p, label, baseline, bound, safeOnly);
                result.candidates.Add(c);
                result.evaluations++;
                return c;
            }
            var before = Run(current, "current", null, float.PositiveInfinity);
            result.current = result.chosen = before;
            if (!before.dangerous && before.score <= CloseEnoughDegrees) { result.reason = "close"; return result; }
            var best = allowWorld ? Search(chain, source, current, before, result, Run) : null;
            // Leaving World (or the avatar root) hides motion but always returns: the way out when no strength does.
            Candidate mildest = null;
            if (before.dangerous && (best == null || !best.safe) && current.center != SimFrame.Parent)
                foreach (var center in new[] { SimFrame.AvatarRoot, SimFrame.Parent })
                {
                    if (center == current.center || canWrite != null && !canWrite(center)) continue;
                    best = Run(WithCenter(current, center), "center" + center, before, float.PositiveInfinity);
                    if (best.safe) break;
                    if (best.complete && best.worsening <= SafeToleranceDegrees &&
                        best.violation < (mildest ?? before).violation - SafeToleranceDegrees) mildest = best;
                }
            bool safe = best != null && best.safe;
            if (safe && (before.dangerous || best.score < before.score - KeepCurrentMarginDegrees))
            {
                result.chosen = best;
                result.reason = before.dangerous ? "safer" : "better";
            }
            else if (mildest != null)
            {
                // e.g. a multiplier of 0: without stiffness no setting keeps every condition. This one breaks none that the
                // present output keeps, except that it may swing wider (below a right angle) where the limits are ignored.
                result.chosen = mildest;
                result.reason = "lessUnsafe";
            }
            else if (result.reason == null) result.reason = safe ? "notBetter" : "unsafe";
            result.parameters = result.chosen.parameters;
            return result;
        }

        private delegate Candidate Runner(Vrm1SpringParams p, string label, Candidate baseline, float bound, bool safeOnly = false);

        /// <summary>The best World setting that keeps the rest pose, or null when the chain has no spring.</summary>
        private static Candidate Search(SimChain chain, SpecChainSource source, Vrm1SpringParams current, Candidate before,
            Result result, Runner Run)
        {
            int n = chain.Count;
            var lengths = new float[n];
            for (int i = 0; i < n; i++) lengths[i] = chain.SegmentLength(i);
            var weights = Vrm1SpecFit.MomentWeights(lengths);
            var analytic = Vrm1SpecFit.Analytic(chain, source, Vrm1SpecConverter.Profile, out float effectiveLength);
            Vrm1SpecFit.Limits(Vrm1SpecConverter.Profile, effectiveLength, out _, out float gravityCap, out _, out _);
            float mean = Vrm1SpecFit.Weighted(weights, i => current.stiffness[i]);
            float meanDrag = Vrm1SpecFit.Weighted(weights, i => current.drag[i]);
            if (mean <= 1e-4f || analytic.stiffness <= 1e-4f) { result.reason = "noSpring"; return null; }
            // one common factor for k and G keeps the static equilibrium; it ends at the first cap
            float maxFactor = float.PositiveInfinity;
            for (int i = 0; i < n; i++)
            {
                Vrm1SpecFit.Limits(Vrm1SpecConverter.Profile, lengths[i], out float cap, out _, out _, out _);
                if (current.stiffness[i] > 1e-6f) maxFactor = Mathf.Min(maxFactor, Mathf.Max(cap, WorldStiffnessCap) / current.stiffness[i]);
                if (current.gravityPower[i] > 1e-6f) maxFactor = Mathf.Min(maxFactor, gravityCap / current.gravityPower[i]);
            }
            float high = Mathf.Log(Mathf.Max(1f, maxFactor));
            float low = Mathf.Min(high, Mathf.Log(0.02f * analytic.stiffness / mean));

            Vrm1SpringParams At(float x, float d)
            {
                float m = Mathf.Exp(x);
                var p = new Vrm1SpringParams
                {
                    stiffness = new float[n], drag = new float[n], gravityPower = new float[n],
                    gravityDir = current.gravityDir, center = SimFrame.World, limits = current.limits
                };
                for (int i = 0; i < n; i++)
                {
                    p.stiffness[i] = current.stiffness[i] * m;
                    p.gravityPower[i] = current.gravityPower[i] * m;
                    p.drag[i] = d;
                }
                return p;
            }
            var visited = new HashSet<(int, int)>();
            Candidate best = null, bestSafe = null;
            float safeLag = 0f, safeDrag = 0f;
            // The first descent may cross unsafe points; the second starts from the best safe one and stays safe.
            bool safeOnly = false;
            float bestLag = 0f, bestDrag = 0f;
            // Searched along the steady lag d / k: the drag then moves the settling time alone.
            bool Try(float lag, float drag, string label)
            {
                drag = Mathf.Clamp(drag, MinDrag, MaxDrag);
                float x = Mathf.Clamp(Mathf.Log(drag) - lag, low, high);
                lag = Mathf.Log(drag) - x;
                if (result.evaluations > MaxEvaluations || !visited.Add((Mathf.RoundToInt(x * 50f), Mathf.RoundToInt(drag * 50f)))) return false;
                var c = Run(At(x, drag), label, before, best != null ? best.penalized : float.PositiveInfinity, safeOnly);
                if (c.complete && c.safe && (bestSafe == null || c.score < bestSafe.score)) { bestSafe = c; safeLag = lag; safeDrag = drag; }
                if (safeOnly && !(c.complete && c.safe) || best != null && c.penalized >= best.penalized) return false;
                best = c; bestLag = lag; bestDrag = drag;
                return true;
            }
            void Descend()
            {
                float stepLag = FirstLagStep, stepDrag = FirstDragStep;
                for (int halving = 0; halving <= StepHalvings; halving++, stepLag *= 0.5f, stepDrag *= 0.5f)
                    for (bool improved = true; improved;)
                    {
                        float lag = bestLag, drag = bestDrag;
                        improved = Try(lag - stepLag, drag, "search") | Try(lag + stepLag, drag, "search") |
                                   Try(lag, drag + stepDrag, "search") | Try(lag, drag - stepDrag, "search");
                    }
            }
            float rotationLag = Mathf.Log(analytic.drag * mean / analytic.stiffness);
            float moveLag = rotationLag + Mathf.Log(Mathf.Max(0.02f, 1f - Mathf.Clamp01(SpringLocomotionGuard.WeightedImmobile(chain, source))));
            // The limit-free angle of the fastest probe is flat once a chain has turned over, so nothing leads a
            // descent back from there: start on the side where tan θ = v d / k stays inside the allowance.
            float safest = Mathf.Log(Mathf.Tan(MaxSwingExcessDegrees * Mathf.Deg2Rad) / FallSpeed);
            foreach (float drag in new[] { 0.5f, 0.2f, 1f })
            {
                Try(safest, drag, "limitFree");
                Try(safest + FirstLagStep, drag, "limitFree");
            }
            if (current.center == SimFrame.World) Try(Mathf.Log(meanDrag), meanDrag, "currentStart");
            foreach (float drag in new[] { analytic.drag, 1f, 0.5f, 0.2f })
            {
                Try(moveLag, drag, "partial");
                Try(0.5f * (moveLag + rotationLag), drag, "middle");
                Try(rotationLag, drag, "analytic");
                Try(moveLag - FirstLagStep, drag, "stiff");
            }
            Descend();
            if (!best.safe && bestSafe != null)
            {
                best = bestSafe; bestLag = safeLag; bestDrag = safeDrag;
                safeOnly = true;
                Descend();
            }
            return best;
        }
    }
}
