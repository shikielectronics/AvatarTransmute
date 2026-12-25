using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace AvatarTransmute.Vrm.Vrm0Spec
{
    /// <summary>
    /// Shared walk / jump locomotion safety guard for the VRM 1.0 and VRM 0.x conversion paths
    /// (2026-12-18). All criteria are physical quantities and avatar-scale-normalised; no bone names
    /// are used.
    ///
    /// Root causes handled:
    /// 1. High World Immobile + narrow angle limits must follow the avatar root (or the kinematic
    ///    parent for AllMotion) so root translation inertia does not hit the chain.
    /// 2. Degenerate optimisation results (stiffness → 0, drag → 1, gravity → 0) leave particles in
    ///    world space and flip hanging chains upside down during jumps and walking.
    /// 3. Every final candidate is verified on limit-free (viewer-compatible) jump and walk probes,
    ///    then fixed by center switch, coefficient escalation and safe drag range.
    /// </summary>
    internal static class SpringLocomotionGuard
    {
        internal const float FrameRate = 60f;

        // ---------- standard probes (avatar-scale-normalised, 60 Hz) ----------
        internal const int JumpFrames = 120, JumpRestFrames = 30, JumpRiseFrames = 40, JumpLandFrames = 12, JumpSettleFrames = 38;
        internal const float JumpHeight = 0.65f, JumpSink = 0.14f;
        internal const int WalkFrames = 120, WalkRestFrames = 20, WalkMoveFrames = 60, WalkSettleFrames = 40;
        internal const float WalkSpeed = 1.8f, WalkBobAmplitude = 0.04f, WalkBobHz = 2f;

        // ---------- safety thresholds ----------
        internal const float NarrowCenterMaxDegrees = 28f;
        internal const float NarrowDragMaxDegrees = 30f;
        internal const float HighImmobileCenterMin = 0.65f;
        internal const float AllMotionParentImmobileMin = 0.70f;
        internal const float ParentSwitchImmobileMin = 0.50f;
        internal const float DownwardRestY = -0.35f;
        internal const float ParentPreferSwingDegrees = 60f;
        internal const float InversionFromDownDegrees = 85f;
        internal const float InversionSwingDegrees = 80f;
        internal const float ReferenceMultiple = 2f;
        internal const float NarrowSwingLimitMultiple = 1.8f;
        internal const float NarrowSwingFloorDegrees = 40f;

        // ---------- degenerate parameter guards ----------
        internal const float StiffnessFloorAnalyticFraction = 0.15f;
        /// <summary>0.35 × effectiveLength × 10 (e.g. a 0.09 m chain: 0.315).</summary>
        internal const float StiffnessFloorLengthFactor = 0.35f * 10f;
        internal const float LimitedDragFloor = 0.25f;
        internal const float GravitySourceMin = 0.02f;
        internal const float GravityCollapseFraction = 0.2f;
        internal const float GravityKeepFraction = 0.35f;

        // ---------- escalation ----------
        internal const float SafeDragMin = 0.35f, SafeDragMax = 0.85f;
        internal const int MaxEscalationSteps = 14;
        internal const float EscalationStiffnessFactor = 2f;
        internal const float EscalationGravityFactor = 1.5f;
        internal const float EscalationStiffnessStart = 0.05f;
        internal const float EscalationGravityStart = 0.1f;

        internal sealed class LocomotionProbes
        {
            public SimMotion jump;
            public SimMotion walk;
        }

        internal struct ProbeStats
        {
            /// <summary>Largest segment angle from its rest direction (world, degrees).</summary>
            public float maxSwingDegrees;
            /// <summary>Largest segment angle from world down -Y (degrees).</summary>
            public float maxFromDownDegrees;

            public static ProbeStats Combine(ProbeStats a, ProbeStats b) => new ProbeStats
            {
                maxSwingDegrees = Mathf.Max(a.maxSwingDegrees, b.maxSwingDegrees),
                maxFromDownDegrees = Mathf.Max(a.maxFromDownDegrees, b.maxFromDownDegrees)
            };
        }

        // ---------- centre rule ----------

        /// <summary>
        /// Small angle limit + high Immobile: force the locomotion-safe centre so root translation
        /// inertia cannot penetrate. World Immobile follows the avatar root; AllMotion follows the
        /// kinematic parent (still reacting to the parent bone's animation).
        /// </summary>
        internal static bool RequiresLocomotionSafeCenter(SpecChainSource source, float immobile, out SimFrame center)
        {
            center = SimFrame.World;
            if (source == null || source.limitType == SpecLimitType.None || source.joints == null) return false;
            if (Vrm0SpecConverter.NarrowConeDegrees(source) > NarrowCenterMaxDegrees) return false;
            if (immobile < HighImmobileCenterMin) return false;
            center = source.immobileWorld ? SimFrame.AvatarRoot : SimFrame.Parent;
            return true;
        }

        internal static bool RequiresLocomotionSafeCenter(SimChain chain, SpecChainSource source, out SimFrame center) =>
            RequiresLocomotionSafeCenter(source, WeightedImmobile(chain, source), out center);

        // ---------- probes ----------

        internal static LocomotionProbes CreateProbes(SimChain chain)
        {
            var pivot = chain != null ? chain.parentPosition : Vector3.zero;
            return new LocomotionProbes { jump = BuildJumpProbe(pivot), walk = BuildWalkProbe(pivot) };
        }

        /// <summary>Rest 30f → vertical parabolic rise 0.65 m (40f) + landing waist sink -0.14 m (12f) → settle (38f).</summary>
        internal static SimMotion BuildJumpProbe(Vector3 parentPivot)
        {
            var motion = SimMotion.Static(JumpFrames, parentPivot);
            motion.parentLocalOffset = new Vector3[JumpFrames];
            int riseEnd = JumpRestFrames + JumpRiseFrames;       // exclusive (30..69)
            int sinkEnd = riseEnd + JumpLandFrames;              // exclusive (70..81)
            for (int f = 0; f < JumpFrames; f++)
            {
                float y = 0f;
                if (f >= JumpRestFrames && f < riseEnd)
                {
                    float u = (f - JumpRestFrames) / (float)(JumpRiseFrames - 1);
                    y = JumpHeight * 4f * u * (1f - u);
                }
                motion.avatarRoot[f] = new SimPose(new Vector3(0f, y, 0f), Quaternion.identity);
                var offset = Vector3.zero;
                if (f >= riseEnd && f < sinkEnd)
                {
                    float u = (f - riseEnd + 1) / (float)JumpLandFrames;
                    float sink = 0.5f * (1f - Mathf.Cos(Mathf.PI * u));
                    offset = new Vector3(0f, -JumpSink * sink, 0f);
                }
                else if (f >= sinkEnd)
                {
                    float u = Mathf.Clamp01((f - sinkEnd + 1) / (float)JumpSettleFrames);
                    float sink = 0.5f * (1f + Mathf.Cos(Mathf.PI * u));
                    offset = new Vector3(0f, -JumpSink * sink, 0f);
                }
                motion.parentLocalOffset[f] = offset;
            }
            return motion;
        }

        /// <summary>Rest 20f → root forward 1.8 m/s (60f) + waist 2 Hz vertical ±0.04 m → settle (40f).</summary>
        internal static SimMotion BuildWalkProbe(Vector3 parentPivot)
        {
            var motion = SimMotion.Static(WalkFrames, parentPivot);
            motion.parentLocalOffset = new Vector3[WalkFrames];
            int moveEnd = WalkRestFrames + WalkMoveFrames; // exclusive (20..79)
            float travel = WalkSpeed * (WalkMoveFrames / FrameRate);
            for (int f = 0; f < WalkFrames; f++)
            {
                if (f >= WalkRestFrames && f < moveEnd)
                {
                    float t = (f - WalkRestFrames + 1) / (float)WalkMoveFrames;
                    motion.avatarRoot[f] = new SimPose(new Vector3(0f, 0f, travel * t), Quaternion.identity);
                    float bob = WalkBobAmplitude * Mathf.Sin(2f * Mathf.PI * WalkBobHz * t);
                    motion.parentLocalOffset[f] = new Vector3(0f, bob, 0f);
                }
                else if (f >= moveEnd)
                {
                    motion.avatarRoot[f] = new SimPose(new Vector3(0f, 0f, travel), Quaternion.identity);
                    motion.parentLocalOffset[f] = Vector3.zero;
                }
            }
            return motion;
        }

        internal static ProbeStats Measure(SimChain chain, SimMotion motion, SimTrajectory trajectory)
        {
            var stats = new ProbeStats();
            if (chain == null || chain.Count == 0 || trajectory == null) return stats;
            int n = chain.Count;
            var rest = new Vector3[n];
            for (int i = 0; i < n; i++)
            {
                var c = chain.Tail(i) - chain.joints[i];
                rest[i] = c.sqrMagnitude > 1e-12f ? c.normalized : Vector3.up;
            }
            for (int f = 0; f < trajectory.Frames; f++)
            {
                var head = motion.Parent(f).TransformPoint(chain.joints[0]);
                for (int i = 0; i < n; i++)
                {
                    var tail = trajectory.tails[f][i];
                    var dir = tail - head;
                    if (dir.sqrMagnitude > 1e-16f)
                    {
                        dir.Normalize();
                        stats.maxSwingDegrees = Mathf.Max(stats.maxSwingDegrees, Vector3.Angle(rest[i], dir));
                        stats.maxFromDownDegrees = Mathf.Max(stats.maxFromDownDegrees, Vector3.Angle(Vector3.down, dir));
                    }
                    head = tail;
                }
            }
            return stats;
        }

        internal static ProbeStats MeasureReference(SimChain chain, SpecChainSource source, LocomotionProbes probes)
        {
            var jump = Measure(chain, probes.jump, PhysBoneReferenceSolver.Run(chain, source, probes.jump));
            var walk = Measure(chain, probes.walk, PhysBoneReferenceSolver.Run(chain, source, probes.walk));
            return ProbeStats.Combine(jump, walk);
        }

        internal static ProbeStats MeasureProbesVrm1(SimChain chain, LocomotionProbes probes, Vrm1SpringParams p)
        {
            // Angle limits are a VRM 1.0 extension some viewers ignore: always check without them.
            var free = new Vrm1SpringParams
            {
                stiffness = p.stiffness, drag = p.drag, gravityPower = p.gravityPower,
                gravityDir = p.gravityDir, center = p.center, limits = null
            };
            var jump = Measure(chain, probes.jump, Vrm1SpringSimulator.Run(chain, probes.jump, free));
            var walk = Measure(chain, probes.walk, Vrm1SpringSimulator.Run(chain, probes.walk, free));
            return ProbeStats.Combine(jump, walk);
        }

        internal static ProbeStats MeasureProbesVrm0(SimChain chain, LocomotionProbes probes, Vrm0SpringParams p)
        {
            var jump = Measure(chain, probes.jump, Vrm0SpringSimulator.Run(chain, probes.jump, p));
            var walk = Measure(chain, probes.walk, Vrm0SpringSimulator.Run(chain, probes.walk, p));
            return ProbeStats.Combine(jump, walk);
        }

        internal static bool IsDownward(SimChain chain) => RestDirection(chain).y < DownwardRestY;

        private static Vector3 RestDirection(SimChain chain)
        {
            int n = chain != null ? chain.Count : 0;
            if (n == 0) return Vector3.zero;
            var lengths = new float[n];
            for (int i = 0; i < n; i++) lengths[i] = chain.SegmentLength(i);
            var w = MomentWeights(lengths);
            var r = Vector3.zero;
            for (int i = 0; i < n; i++)
            {
                var c = chain.Tail(i) - chain.joints[i];
                if (c.sqrMagnitude > 1e-12f) r += w[i] * c.normalized;
            }
            return r.sqrMagnitude > 1e-12f ? r.normalized : Vector3.zero;
        }

        // ---------- dangerous state ----------

        internal static bool IsDangerous(SpecChainSource source, bool downward, ProbeStats candidate, ProbeStats reference, out string reason)
        {
            reason = null;
            if (source == null) return false;
            float refSwing = reference.maxSwingDegrees;
            if (downward)
            {
                // Danger 1: hanging chain flipped upward (full flare).
                if (candidate.maxFromDownDegrees > InversionFromDownDegrees)
                {
                    reason = "inversion";
                    return true;
                }
                if (candidate.maxSwingDegrees > InversionSwingDegrees && candidate.maxSwingDegrees > ReferenceMultiple * refSwing)
                {
                    reason = "inversion-swing";
                    return true;
                }
            }
            float narrow = Vrm0SpecConverter.NarrowConeDegrees(source);
            if (source.limitType != SpecLimitType.None && narrow <= NarrowDragMaxDegrees)
            {
                // Danger 2: narrow-angle part swings far beyond its limit when limits are ignored.
                float threshold = Mathf.Max(narrow * NarrowSwingLimitMultiple, NarrowSwingFloorDegrees);
                if (candidate.maxSwingDegrees > threshold && candidate.maxSwingDegrees > ReferenceMultiple * refSwing)
                {
                    reason = "narrow-swing";
                    return true;
                }
            }
            return false;
        }

        // ---------- parameter guard ----------

        internal static bool GuardParameters(SimChain chain, SpecChainSource source, ref Vrm0SpringParams p,
            Vrm0SpringParams analytic, float effectiveLength, bool bistable)
        {
            if (chain == null || source == null || source.joints == null) return false;
            bool changed = false;
            float pull = WeightedJoint(chain, source, j => j.pull);
            float gravity = WeightedJoint(chain, source, j => j.gravity);
            bool downward = IsDownward(chain);
            bool gravityDown = gravity > GravitySourceMin;

            if (pull > 1e-4f && analytic.stiffness > 1e-6f &&
                p.stiffness < analytic.stiffness * StiffnessFloorAnalyticFraction &&
                p.stiffness < StiffnessFloorLengthFactor * effectiveLength)
            {
                float floor = Mathf.Min(analytic.stiffness,
                    Mathf.Max(analytic.stiffness * StiffnessFloorAnalyticFraction, StiffnessFloorLengthFactor * effectiveLength));
                if (p.stiffness < floor) { p.stiffness = floor; changed = true; }
            }
            if (NarrowForDrag(source) && p.drag < LimitedDragFloor)
            {
                p.drag = LimitedDragFloor;
                changed = true;
            }
            if (gravityDown && downward && !bistable && analytic.gravityPower > 1e-6f &&
                p.gravityPower < analytic.gravityPower * GravityCollapseFraction)
            {
                float floor = analytic.gravityPower * GravityKeepFraction;
                if (p.gravityPower < floor) { p.gravityPower = floor; changed = true; }
            }
            return changed;
        }

        internal static bool GuardParameters(SimChain chain, SpecChainSource source, ref Vrm1SpringParams p,
            Vrm0SpringParams analytic, float effectiveLength, bool bistable)
        {
            if (chain == null || source == null || source.joints == null ||
                p.stiffness == null || p.drag == null || p.gravityPower == null) return false;
            int n = Mathf.Min(chain.Count, Mathf.Min(p.stiffness.Length, Mathf.Min(p.drag.Length, p.gravityPower.Length)));
            if (n <= 0) return false;
            bool changed = false;
            float pull = WeightedJoint(chain, source, j => j.pull);
            float gravity = WeightedJoint(chain, source, j => j.gravity);
            bool downward = IsDownward(chain);
            bool gravityDown = gravity > GravitySourceMin;
            var weights = ChainWeights(chain);

            if (pull > 1e-4f && analytic.stiffness > 1e-6f)
            {
                float meanK = 0f, ws = 0f;
                for (int i = 0; i < n; i++) { meanK += weights[i] * p.stiffness[i]; ws += weights[i]; }
                meanK = ws > 1e-8f ? meanK / ws : 0f;
                if (meanK < analytic.stiffness * StiffnessFloorAnalyticFraction &&
                    meanK < StiffnessFloorLengthFactor * effectiveLength)
                {
                    float floor = Mathf.Min(analytic.stiffness,
                        Mathf.Max(analytic.stiffness * StiffnessFloorAnalyticFraction, StiffnessFloorLengthFactor * effectiveLength));
                    for (int i = 0; i < n; i++)
                        if (p.stiffness[i] < floor) { p.stiffness[i] = floor; changed = true; }
                }
            }
            if (NarrowForDrag(source))
            {
                for (int i = 0; i < n; i++)
                    if (p.drag[i] < LimitedDragFloor) { p.drag[i] = LimitedDragFloor; changed = true; }
            }
            if (gravityDown && downward && !bistable && analytic.gravityPower > 1e-6f)
            {
                float meanG = 0f, ws = 0f;
                for (int i = 0; i < n; i++) { meanG += weights[i] * p.gravityPower[i]; ws += weights[i]; }
                meanG = ws > 1e-8f ? meanG / ws : 0f;
                if (meanG < analytic.gravityPower * GravityCollapseFraction)
                {
                    float floor = analytic.gravityPower * GravityKeepFraction;
                    for (int i = 0; i < n; i++)
                        if (p.gravityPower[i] < floor) { p.gravityPower[i] = floor; changed = true; }
                }
            }
            return changed;
        }

        private static bool NarrowForDrag(SpecChainSource source) =>
            source.limitType != SpecLimitType.None &&
            Vrm0SpecConverter.NarrowConeDegrees(source) <= NarrowDragMaxDegrees;

        // ---------- public application hooks ----------

        internal static Vrm1SpringParams ApplyToVrm1(SimChain chain, SpecChainSource source, Vrm1SpringParams parameters,
            Vrm0SpringParams analytic, float effectiveLength, bool bistable,
            Func<SimFrame, Vrm1SpringParams> refit, out bool intervened)
        {
            intervened = false;
            if (chain == null || source == null || parameters == null || chain.Count == 0) return parameters;
            var p = Clone(parameters);
            var analyticCopy = analytic;
            if (GuardParameters(chain, source, ref p, analyticCopy, effectiveLength, bistable)) intervened = true;
            var probes = CreateProbes(chain);
            p = EnsureLocomotionStabilityVrm1(chain, source, p, probes, analyticCopy, effectiveLength, bistable, refit, out bool stabilityChanged);
            if (stabilityChanged) intervened = true;
            return p;
        }

        internal static Vrm0SpringParams ApplyToVrm0(SimChain chain, SpecChainSource source, Vrm0SpringParams parameters,
            Vrm0SpringParams analytic, float effectiveLength, Vrm0SpecProfile profile,
            bool bistable, Func<SimFrame, Vrm0SpringParams> refit, out bool intervened)
        {
            intervened = false;
            if (chain == null || source == null || source.joints == null || chain.Count == 0) return parameters;
            var p = parameters;
            if (GuardParameters(chain, source, ref p, analytic, effectiveLength, bistable)) intervened = true;
            var probes = CreateProbes(chain);
            p = EnsureLocomotionStabilityVrm0(chain, source, p, probes, analytic, effectiveLength, profile, bistable, refit, out bool stabilityChanged);
            if (stabilityChanged) intervened = true;
            return p;
        }

        /// <summary>Convenience overload used by the VRM 0.x writer when a pre-fitted solution is reused.</summary>
        internal static Vrm0SpringParams ApplyToVrm0(SimChain chain, SpecChainSource source, Vrm0SpringParams parameters,
            Vrm0SpecProfile profile, Func<SimFrame, Vrm0SpringParams> refit,
            bool bistable, out bool intervened)
        {
            var analytic = Vrm0SpecConverter.Analytic(chain, source, profile, out float effectiveLength);
            return ApplyToVrm0(chain, source, parameters, analytic, effectiveLength, profile, bistable, refit, out intervened);
        }

        // ---------- stability guard ----------

        private static Vrm1SpringParams EnsureLocomotionStabilityVrm1(SimChain chain, SpecChainSource source, Vrm1SpringParams input,
            LocomotionProbes probes, Vrm0SpringParams analytic, float effectiveLength, bool bistable,
            Func<SimFrame, Vrm1SpringParams> refit, out bool intervened)
        {
            intervened = false;
            var p = Clone(input);
            bool downward = IsDownward(chain);
            float immobile = WeightedImmobile(chain, source);
            var reference = MeasureReference(chain, source, probes);
            var stats = MeasureProbesVrm1(chain, probes, p);
            bool danger = IsDangerous(source, downward, stats, reference, out _);
            bool preferParent = !source.immobileWorld && immobile >= AllMotionParentImmobileMin &&
                                p.center == SimFrame.World &&
                                (stats.maxSwingDegrees > ParentPreferSwingDegrees ||
                                 (downward && stats.maxFromDownDegrees > InversionFromDownDegrees));
            if (!danger && !preferParent) return p;

            if (p.center == SimFrame.World && immobile >= ParentSwitchImmobileMin)
            {
                var target = source.immobileWorld ? SimFrame.AvatarRoot : SimFrame.Parent;
                var moved = refit != null ? refit(target) : WithCenter(p, target);
                if (moved != null)
                {
                    p = Clone(moved);
                    p.center = target;
                    GuardParameters(chain, source, ref p, analytic, effectiveLength, bistable);
                    intervened = true;
                    stats = MeasureProbesVrm1(chain, probes, p);
                    danger = IsDangerous(source, downward, stats, reference, out _);
                }
            }
            if (danger)
            {
                p = EscalateVrm1(chain, probes, source, p, analytic, effectiveLength, downward, reference, out bool changed);
                if (changed) intervened = true;
            }
            return p;
        }

        private static Vrm0SpringParams EnsureLocomotionStabilityVrm0(SimChain chain, SpecChainSource source, Vrm0SpringParams input,
            LocomotionProbes probes, Vrm0SpringParams analytic, float effectiveLength, Vrm0SpecProfile profile, bool bistable,
            Func<SimFrame, Vrm0SpringParams> refit, out bool intervened)
        {
            intervened = false;
            var p = input;
            bool downward = IsDownward(chain);
            float immobile = WeightedImmobile(chain, source);
            var reference = MeasureReference(chain, source, probes);
            var stats = MeasureProbesVrm0(chain, probes, p);
            bool danger = IsDangerous(source, downward, stats, reference, out _);
            bool preferParent = !source.immobileWorld && immobile >= AllMotionParentImmobileMin &&
                                p.center == SimFrame.World &&
                                (stats.maxSwingDegrees > ParentPreferSwingDegrees ||
                                 (downward && stats.maxFromDownDegrees > InversionFromDownDegrees));
            if (!danger && !preferParent) return p;

            if (p.center == SimFrame.World && immobile >= ParentSwitchImmobileMin)
            {
                var target = source.immobileWorld ? SimFrame.AvatarRoot : SimFrame.Parent;
                var moved = refit != null ? refit(target) : WithCenter(p, target);
                {
                    p = moved;
                    p.center = target;
                    GuardParameters(chain, source, ref p, analytic, effectiveLength, bistable);
                    intervened = true;
                    stats = MeasureProbesVrm0(chain, probes, p);
                    danger = IsDangerous(source, downward, stats, reference, out _);
                }
            }
            if (danger)
            {
                p = EscalateVrm0(chain, probes, source, p, analytic, effectiveLength, profile, downward, reference, out bool changed);
                if (changed) intervened = true;
            }
            return p;
        }

        private static Vrm1SpringParams EscalateVrm1(SimChain chain, LocomotionProbes probes, SpecChainSource source,
            Vrm1SpringParams input, Vrm0SpringParams analytic, float effectiveLength, bool downward, ProbeStats reference,
            out bool changed)
        {
            var p = Clone(input);
            changed = false;
            int n = chain.Count;
            for (int i = 0; i < n; i++)
            {
                float d = Mathf.Clamp(p.drag[i], SafeDragMin, SafeDragMax);
                if (Mathf.Abs(d - p.drag[i]) > 1e-6f) { p.drag[i] = d; changed = true; }
            }
            Vrm1SpecFit.Limits(Vrm1SpecConverter.Profile, effectiveLength, out _, out float gMax, out _, out _);
            for (int step = 0; step < MaxEscalationSteps; step++)
            {
                var stats = MeasureProbesVrm1(chain, probes, p);
                if (!IsDangerous(source, downward, stats, reference, out _)) break;
                for (int i = 0; i < n; i++)
                {
                    Vrm1SpecFit.Limits(Vrm1SpecConverter.Profile, chain.SegmentLength(i), out float kCap, out _, out _, out _);
                    float baseK = Mathf.Max(p.stiffness[i], Mathf.Max(analytic.stiffness * 0.25f, EscalationStiffnessStart));
                    float nextK = Mathf.Min(kCap, baseK * EscalationStiffnessFactor);
                    if (nextK > p.stiffness[i]) { p.stiffness[i] = nextK; changed = true; }
                    if (downward && p.gravityDir.y < -0.5f)
                    {
                        float gFloor = Mathf.Max(analytic.gravityPower * 0.5f, EscalationGravityStart);
                        float nextG = Mathf.Min(gMax, Mathf.Max(p.gravityPower[i] * EscalationGravityFactor, (step + 1) * gFloor));
                        if (nextG > p.gravityPower[i]) { p.gravityPower[i] = nextG; changed = true; }
                    }
                }
            }
            return p;
        }

        private static Vrm0SpringParams EscalateVrm0(SimChain chain, LocomotionProbes probes, SpecChainSource source,
            Vrm0SpringParams input, Vrm0SpringParams analytic, float effectiveLength, Vrm0SpecProfile profile,
            bool downward, ProbeStats reference, out bool changed)
        {
            var p = input;
            changed = false;
            float d = Mathf.Clamp(p.drag, SafeDragMin, SafeDragMax);
            if (Mathf.Abs(d - p.drag) > 1e-6f) { p.drag = d; changed = true; }
            Vrm0SpecConverter.Limits(profile, effectiveLength, out float kMax, out float gMax, out _, out _);
            for (int step = 0; step < MaxEscalationSteps; step++)
            {
                var stats = MeasureProbesVrm0(chain, probes, p);
                if (!IsDangerous(source, downward, stats, reference, out _)) break;
                float baseK = Mathf.Max(p.stiffness, Mathf.Max(analytic.stiffness * 0.25f, EscalationStiffnessStart));
                float nextK = Mathf.Min(kMax, Mathf.Max(p.stiffness, baseK * EscalationStiffnessFactor));
                if (nextK > p.stiffness) { p.stiffness = nextK; changed = true; }
                if (downward && p.gravityDir.y < -0.5f)
                {
                    float gFloor = Mathf.Max(analytic.gravityPower * 0.5f, EscalationGravityStart);
                    float nextG = Mathf.Min(gMax, Mathf.Max(p.gravityPower * EscalationGravityFactor, (step + 1) * gFloor));
                    if (nextG > p.gravityPower) { p.gravityPower = nextG; changed = true; }
                }
            }
            return p;
        }

        // ---------- world-centre locomotion flow guard (VRM 0.x final stage) ----------

        internal enum FlowMotionKind { Run, Fall, Teleport, Turn }

        /// <summary>Sprint, fall, teleport and yaw-turn probes (metres, seconds, degrees).</summary>
        internal const float FlowRunSpeed = 5f, FlowRunRest = 0.2f, FlowRunAccel = 0.3f, FlowRunCruise = 0.9f, FlowRunDecel = 0.3f;
        internal const float FlowStopSeconds = 0.6f;
        internal const float FlowFallSpeed = 6f, FlowFallSeconds = 0.5f;
        internal const float FlowTeleportDistance = 3f;
        internal const float FlowTurnSpeed = 180f, FlowTurnSeconds = 1f;
        internal const float FlowSpikeDt = 0.1f;
        internal static readonly int[] FlowFrameRates = { 30, 60, 120 };

        /// <summary>
        /// Failure 1: the chain swings at least 25° more than the original PhysBone and past 60°.
        /// 25° absorbs fit error; 60° is where a world-fixed chain visibly breaks during locomotion.
        /// </summary>
        internal const float FlowSwingMarginDegrees = 25f, FlowSwingFloorDegrees = 60f;
        /// <summary>
        /// Failure 2: 0.6 s after stopping, the chain still sits at least 20° further from its animated
        /// rest direction than the original PhysBone (it did not come back).
        /// </summary>
        internal const float FlowReturnMarginDegrees = 20f;

        internal sealed class FlowCondition
        {
            public FlowMotionKind kind;
            public int fps;
            public bool spike;
            public string motion;
            public float peakDegrees, endDegrees, referencePeakDegrees, referenceEndDegrees;
            public bool swingFailed, returnFailed;
            public bool Unsafe => swingFailed || returnFailed;
            public string FailureReason
            {
                get
                {
                    if (swingFailed && returnFailed) return "swing+return";
                    if (swingFailed) return "swing";
                    if (returnFailed) return "return";
                    return "pass";
                }
            }
        }

        internal sealed class FlowResult
        {
            public float peakDegrees, endDegrees, referencePeakDegrees, referenceEndDegrees;
            public bool swingFailed, returnFailed;
            public FlowCondition swingExample, returnExample;
            public readonly List<FlowCondition> conditions = new List<FlowCondition>();
            public string motion;
            private FlowCondition worstAny;
            public bool Unsafe => swingFailed || returnFailed;

            private static float SwingExcess(FlowCondition c) => c.peakDegrees - c.referencePeakDegrees;
            private static float ReturnExcess(FlowCondition c) => c.endDegrees - c.referenceEndDegrees;
            private static float Excess(FlowCondition c) => Mathf.Max(SwingExcess(c), ReturnExcess(c));

            public void Record(FlowMotionKind kind, int fps, bool spike,
                float peak, float end, float referencePeak, float referenceEnd)
            {
                var c = new FlowCondition
                {
                    kind = kind, fps = fps, spike = spike,
                    motion = kind + "@" + fps.ToString(CultureInfo.InvariantCulture) + (spike ? "+spike" : ""),
                    peakDegrees = peak, endDegrees = end, referencePeakDegrees = referencePeak, referenceEndDegrees = referenceEnd,
                    swingFailed = peak - referencePeak >= FlowSwingMarginDegrees && peak > FlowSwingFloorDegrees,
                    returnFailed = end - referenceEnd >= FlowReturnMarginDegrees
                };
                conditions.Add(c);
                if (worstAny == null || Excess(c) > Excess(worstAny)) worstAny = c;
                if (c.swingFailed)
                {
                    swingFailed = true;
                    if (swingExample == null || SwingExcess(c) > SwingExcess(swingExample)) swingExample = c;
                }
                if (c.returnFailed)
                {
                    returnFailed = true;
                    if (returnExample == null || ReturnExcess(c) > ReturnExcess(returnExample)) returnExample = c;
                }
                var representative = swingExample;
                if (returnExample != null && (representative == null || Excess(returnExample) > Excess(representative)))
                    representative = returnExample;
                if (representative == null) representative = worstAny;
                if (representative != null)
                {
                    motion = representative.motion;
                    peakDegrees = representative.peakDegrees;
                    endDegrees = representative.endDegrees;
                    referencePeakDegrees = representative.referencePeakDegrees;
                    referenceEndDegrees = representative.referenceEndDegrees;
                }
            }
        }

        internal sealed class GuardCandidateDiagnostic
        {
            public string label;
            public SimFrame center;
            public float stiffness, drag, gravityPower;
            /// <summary>With the user's multiplier, as judged and written (VRM 1.0 only).</summary>
            public float? writtenStiffness;
            public float rotationError, flowError, combinedError;
            public float rotationSwingError, rotationSettledSwingError, flowSwingError;
            public float restOffset, restReference, restDirectionError, restDirectionRms;
            public bool restGravityRefit, restPriorityConflict, stiffnessBinarySearch;
            public float swingExcess, limitExcess;
            public float rotationPeak, rotationReferencePeak, rotationSwing, rotationReferenceSwing;
            public bool flowSafe, accepted;
            public string rejection;
        }

        internal sealed class GuardColliderAdjustment
        {
            public int node, sphereIndex;
            public string chain;
            public float originalRadius, newRadius;
            public bool removed;
            public string reason;
            public float originalHitRadius, newHitRadius;
            public float limitLoosenDegrees;
        }
        internal sealed class GuardChainDiagnostic
        {
            public string chain;
            public int rootNode = -1;
            public string rootName;
            public int colliderCount;
            public SimFrame centerBefore;
            public SimFrame centerAfter;
            public int centerNode = -1;
            public int groupSize = 1;
            public bool switched, stillUnsafe, merged, mergeBlocked, restConflict, selectedStiffnessBinarySearch;
            public FlowResult before, after;
            public string selectedCandidate;
            public float selectedRotationError, selectedFlowError, selectedCombinedError;
            public float selectedRotationSwing, selectedRotationReferenceSwing;
            public float selectedRestOffset, selectedRestReference;
            public float selectedRestDirectionError, selectedRestDirectionRms;
            public float selectedRestGravityZeroOffset, selectedRestGravityZeroDirection;
            public float selectedRestNoColliderOffset, selectedRestNoColliderDirection;
            public float selectedRestOtherDirection;
            public float restCauseGravity, restCauseCollider, restCauseOther;
            public string restCause;
            public int colliderSpheresShrunk, colliderSpheresRemoved;
            public float restOriginalPenetration, restOutputPenetration, restVirtualLimitPenetration;
            public int virtualLimitSpheresAdjusted, virtualLimitSpheresRemoved;
            public float virtualLimitMaxLoosenDegrees;
            /// <summary>Final check on the written values: degrees outside the allowed range before and after.</summary>
            public float finalViolationBefore, finalViolationAfter;
            public string finalWorstMotion;
            public bool finalGuardChanged;
            public readonly List<GuardColliderAdjustment> colliderAdjustments = new List<GuardColliderAdjustment>();
            public string selectedRejection;
            public readonly List<GuardCandidateDiagnostic> candidates = new List<GuardCandidateDiagnostic>();
            public readonly List<SimSphere> simColliders = new List<SimSphere>();
        }

        private static float FlowSmooth(float x)
        {
            x = Mathf.Clamp01(x);
            return x * x * (3f - 2f * x);
        }

        private static float FlowIntegralSmooth(float x)
        {
            x = Mathf.Clamp01(x);
            return x * x * x - 0.5f * x * x * x * x;
        }

        private static float FlowRunDistance(float velocity, float t)
        {
            if (t <= FlowRunRest) return 0f;
            float tau = t - FlowRunRest;
            float accelDistance = velocity * FlowRunAccel * 0.5f;
            if (tau <= FlowRunAccel) return velocity * FlowRunAccel * FlowIntegralSmooth(tau / FlowRunAccel);
            tau -= FlowRunAccel;
            if (tau <= FlowRunCruise) return accelDistance + velocity * tau;
            tau -= FlowRunCruise;
            float cruiseDistance = accelDistance + velocity * FlowRunCruise;
            if (tau <= FlowRunDecel)
            {
                float x = Mathf.Clamp01(tau / FlowRunDecel);
                return cruiseDistance + velocity * FlowRunDecel * (x - FlowIntegralSmooth(x));
            }
            return cruiseDistance + velocity * FlowRunDecel * 0.5f;
        }

        private static float FlowStopTime(FlowMotionKind kind)
        {
            switch (kind)
            {
                case FlowMotionKind.Run: return FlowRunRest + FlowRunAccel + FlowRunCruise + FlowRunDecel;
                case FlowMotionKind.Fall: return FlowRunRest + FlowFallSeconds;
                case FlowMotionKind.Teleport: return FlowRunRest;
                default: return FlowRunRest + FlowTurnSeconds;
            }
        }

        private static float FlowDuration(FlowMotionKind kind) => FlowStopTime(kind) + FlowStopSeconds;

        private static float FlowSpikeTime(FlowMotionKind kind)
        {
            switch (kind)
            {
                case FlowMotionKind.Run: return 0.65f;
                case FlowMotionKind.Fall: return FlowRunRest + 0.25f;
                case FlowMotionKind.Teleport: return FlowRunRest;
                default: return FlowRunRest + 0.5f;
            }
        }

        /// <summary>Unity-space motion (forward +Z, yaw +) expressed in the exporter's glTF nodes,
        /// which UniVRM mirrors on Z when loaded (Unity = (x, y, -z)).</summary>
        private static SimPose FlowPose(FlowMotionKind kind, float t)
        {
            switch (kind)
            {
                case FlowMotionKind.Run:
                    return new SimPose(new Vector3(0f, 0f, -FlowRunDistance(FlowRunSpeed, t)), Quaternion.identity);
                case FlowMotionKind.Fall:
                {
                    float y = t <= FlowRunRest ? 0f : -FlowFallSpeed * Mathf.Min(t - FlowRunRest, FlowFallSeconds);
                    return new SimPose(new Vector3(0f, y, 0f), Quaternion.identity);
                }
                case FlowMotionKind.Teleport:
                    return new SimPose(new Vector3(0f, 0f, t >= FlowRunRest ? -FlowTeleportDistance : 0f), Quaternion.identity);
                default:
                {
                    float angle = t <= FlowRunRest ? 0f : Mathf.Min(FlowTurnSpeed * (t - FlowRunRest), FlowTurnSpeed * FlowTurnSeconds);
                    return new SimPose(Vector3.zero, Quaternion.AngleAxis(-angle, Vector3.up));
                }
            }
        }

        /// <summary>
        /// One flow probe sampled at fps; spike inserts a single 100 ms frame in the active phase.
        /// Frame dt is stored per frame because UniVRM only scales stiffness and gravity by dt.
        /// </summary>
        internal static SimMotion BuildFlowMotion(FlowMotionKind kind, int fps, bool spike)
        {
            float dt = 1f / Mathf.Max(1, fps);
            float duration = FlowDuration(kind);
            float spikeAt = FlowSpikeTime(kind);
            var times = new List<float>();
            var deltas = new List<float>();
            times.Add(0f);
            deltas.Add(dt);
            float t = 0f;
            bool spiked = false;
            for (int guard = 0; t < duration - 1e-5f && guard < 100000; guard++)
            {
                float step = dt;
                if (spike && !spiked && t + dt >= spikeAt - 1e-5f) { step = FlowSpikeDt; spiked = true; }
                t += step;
                times.Add(t);
                deltas.Add(step);
            }
            var motion = SimMotion.Static(times.Count, Vector3.zero);
            motion.deltaTime = dt;
            motion.frameDeltaTimes = deltas.ToArray();
            for (int f = 0; f < times.Count; f++) motion.avatarRoot[f] = FlowPose(kind, times[f]);
            return motion;
        }

        internal static void MeasureFlow(SimChain chain, SimMotion motion, SimTrajectory trajectory, out float peak, out float end)
        {
            int n = chain.Count;
            var rest = new Vector3[n];
            for (int i = 0; i < n; i++)
            {
                var c = chain.Tail(i) - chain.joints[i];
                rest[i] = c.sqrMagnitude > 1e-12f ? c.normalized : Vector3.up;
            }
            peak = 0f;
            end = 0f;
            for (int f = 0; f < trajectory.Frames; f++)
            {
                var parent = motion.Parent(f);
                var head = parent.TransformPoint(chain.joints[0]);
                float frameMax = 0f;
                for (int i = 0; i < n; i++)
                {
                    var tail = trajectory.tails[f][i];
                    var dir = tail - head;
                    if (dir.sqrMagnitude > 1e-16f)
                    {
                        dir.Normalize();
                        frameMax = Mathf.Max(frameMax, Vector3.Angle(parent.rotation * rest[i], dir));
                    }
                    head = tail;
                }
                peak = Mathf.Max(peak, frameMax);
                if (f == trajectory.Frames - 1) end = frameMax;
            }
        }

        /// <summary>
        /// Runs the four locomotion probes at every frame rate and with a 100 ms spike, against the
        /// original PhysBone on the same motion. Detects a World center that only stays still because
        /// the avatar never moves, and a chain that does not come back 0.6 s after stopping.
        /// </summary>
        // The reference coefficient table is calibrated per 60 Hz frame. Directly rescaling it to a
        // 100 ms frame changed the calibrated response (measured: a teleport reference peak fell
        // from 90.2 deg to 54.3 deg), so the reference is stepped on a fixed 60 Hz grid over the
        // continuous motion timeline and aligned to the candidate's total duration and event times.
        private const int ReferenceFineRate = 60;

        internal static SimMotion BuildFixedReferenceMotion(FlowMotionKind kind)
        {
            float duration = FlowDuration(kind);
            int steps = Mathf.RoundToInt(duration * ReferenceFineRate);
            var motion = SimMotion.Static(steps + 1, Vector3.zero);
            motion.deltaTime = 1f / ReferenceFineRate;
            for (int f = 0; f <= steps; f++)
                motion.avatarRoot[f] = FlowPose(kind, f / (float)ReferenceFineRate);
            return motion;
        }

        internal static FlowResult MeasureWorldCenterFlow(SimChain chain, SpecChainSource source, Vrm0SpringParams p,
            IList<SimSphere> colliders = null)
        {
            var result = new FlowResult();
            if (chain == null || chain.Count == 0 || source == null) return result;
            foreach (FlowMotionKind kind in new[] { FlowMotionKind.Run, FlowMotionKind.Fall, FlowMotionKind.Teleport, FlowMotionKind.Turn })
            {
                var referenceMotion = BuildFixedReferenceMotion(kind);
                MeasureFlow(chain, referenceMotion,
                    PhysBoneReferenceSolver.Run(chain, source, referenceMotion), out float refPeak, out float refEnd);
                foreach (int fps in FlowFrameRates)
                    EvaluateFlow(chain, source, p, colliders, kind, fps, false, refPeak, refEnd, result);
                EvaluateFlow(chain, source, p, colliders, kind, FrameRateInt, true, refPeak, refEnd, result);
            }
            return result;
        }

        private const int FrameRateInt = 60;

        private static void EvaluateFlow(SimChain chain, SpecChainSource source, Vrm0SpringParams p, IList<SimSphere> colliders,
            FlowMotionKind kind, int fps, bool spike, float refPeak, float refEnd, FlowResult result)
        {
            var motion = BuildFlowMotion(kind, fps, spike);
            var trajectory = Vrm0SpringSimulator.Run(chain, motion, p, colliders);
            MeasureFlow(chain, motion, trajectory, out float peak, out float end);
            result.Record(kind, fps, spike, peak, end, refPeak, refEnd);
        }

        internal static string DescribeFailures(FlowResult r)
        {
            var parts = new List<string>();
            if (r.swingExample != null)
                parts.Add(string.Format(CultureInfo.InvariantCulture,
                    "最大振れ {0:0.#}° / 元 {1:0.#}°（{2}）",
                    r.swingExample.peakDegrees, r.swingExample.referencePeakDegrees, r.swingExample.motion));
            if (r.returnExample != null)
                parts.Add(string.Format(CultureInfo.InvariantCulture,
                    "停止0.6秒後 {0:0.#}° / 元 {1:0.#}°（{2}）",
                    r.returnExample.endDegrees, r.returnExample.referenceEndDegrees, r.returnExample.motion));
            return string.Join("、", parts);
        }

        internal static string UnstableDetail(FlowResult after) => after == null ? null : string.Format(CultureInfo.InvariantCulture,
            "移動試験で揺れが残ります（{0}）。center をアバタールートにしても不合格です。", DescribeFailures(after));

        /// <summary>
        /// Final-stage VRM 0.x guard: a World-centered chain that fails the flow probes gets the
        /// avatar root as center without touching its coefficients. Cluster output never keeps a
        /// World-centered chain because cluster's runtime could not be verified on-device.
        /// Returns true when the center was switched; <paramref name="stillUnsafe"/> reports a chain
        /// that fails even with the avatar-root center.
        /// </summary>
        internal static bool GuardWorldCenterFlow(SimChain chain, SpecChainSource source, ref Vrm0SpringParams p,
            IList<SimSphere> colliders, bool clusterOutput, out bool stillUnsafe, out string detail)
        {
            return GuardWorldCenterFlow(chain, source, ref p, colliders, clusterOutput,
                out stillUnsafe, out detail, out _, out _);
        }

        internal static bool GuardWorldCenterFlow(SimChain chain, SpecChainSource source, ref Vrm0SpringParams p,
            IList<SimSphere> colliders, bool clusterOutput, out bool stillUnsafe, out string detail,
            out FlowResult before, out FlowResult after)
        {
            stillUnsafe = false;
            detail = null;
            before = null;
            after = null;
            if (p.center != SimFrame.World || chain == null || chain.Count == 0 || source == null) return false;
            if (!clusterOutput)
            {
                before = MeasureWorldCenterFlow(chain, source, p, colliders);
                if (!before.Unsafe) return false;
            }
            p.center = SimFrame.AvatarRoot;
            after = MeasureWorldCenterFlow(chain, source, p, colliders);
            if (after.Unsafe)
            {
                stillUnsafe = true;
                detail = UnstableDetail(after);
            }
            return true;
        }

        internal static bool IsFlowSafeAtFinalCenter(SimChain chain, SpecChainSource source, Vrm0SpringParams p,
            IList<SimSphere> colliders = null)
        {
            if (chain == null || source == null || chain.Count == 0) return true;
            if (p.center == SimFrame.Parent) return true;
            return !MeasureWorldCenterFlow(chain, source, p, colliders).Unsafe;
        }

        // ---------- helpers ----------

        private static Vrm1SpringParams Clone(Vrm1SpringParams p) => new Vrm1SpringParams
        {
            stiffness = p.stiffness != null ? (float[])p.stiffness.Clone() : null,
            drag = p.drag != null ? (float[])p.drag.Clone() : null,
            gravityPower = p.gravityPower != null ? (float[])p.gravityPower.Clone() : null,
            gravityDir = p.gravityDir,
            center = p.center,
            limits = p.limits
        };

        private static Vrm1SpringParams WithCenter(Vrm1SpringParams p, SimFrame center)
        {
            var copy = Clone(p);
            copy.center = center;
            return copy;
        }

        private static Vrm0SpringParams WithCenter(Vrm0SpringParams p, SimFrame center)
        {
            p.center = center;
            return p;
        }

        private static float[] ChainWeights(SimChain chain)
        {
            int n = chain.Count;
            var lengths = new float[n];
            for (int i = 0; i < n; i++) lengths[i] = chain.SegmentLength(i);
            return MomentWeights(lengths);
        }

        internal static float[] MomentWeights(IList<float> lengths)
        {
            int m = lengths.Count;
            var w = new float[m];
            float total = 0f;
            for (int i = 0; i < m; i++)
            {
                float s = 0f;
                for (int j = i; j < m; j++) s += lengths[j];
                w[i] = lengths[i] * s;
                total += w[i];
            }
            for (int i = 0; i < m; i++) w[i] = total > 1e-12f ? w[i] / total : 1f / Mathf.Max(1, m);
            return w;
        }

        internal static float WeightedImmobile(SimChain chain, SpecChainSource source)
        {
            if (chain == null || source == null || source.joints == null || chain.Count == 0) return 0f;
            return WeightedJoint(chain, source, j => j.immobile);
        }

        private static float WeightedJoint(SimChain chain, SpecChainSource source, Func<SpecJointParams, float> selector)
        {
            if (chain == null || source == null || source.joints == null || chain.Count == 0) return 0f;
            int n = Mathf.Min(chain.Count, source.joints.Length);
            var lengths = new float[n];
            for (int i = 0; i < n; i++) lengths[i] = chain.SegmentLength(i);
            var w = MomentWeights(lengths);
            float s = 0f;
            for (int i = 0; i < n; i++) s += w[i] * selector(source.joints[i]);
            return s;
        }
    }
}
