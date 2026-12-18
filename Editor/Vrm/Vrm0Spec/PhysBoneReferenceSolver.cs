using System;
using System.Collections.Generic;
using UnityEngine;

namespace AvatarTransmute.Vrm.Vrm0Spec
{
    internal enum SpecLimitType { None = 0, Angle = 1, Hinge = 2, Polar = 3 }

    /// <summary>Per-joint PhysBone parameters after curve evaluation (spec section 3.2).</summary>
    internal struct SpecJointParams
    {
        public float pull, spring, stiffness, gravity, gravityFalloff, immobile, radius;
        public float maxAngleX, maxAngleZ;
        /// <summary>Limit rotation in the joint's local (rest) frame, already in the simulation's coordinate system.</summary>
        public Quaternion limitRotation;
    }

    /// <summary>PhysBone settings of one chain (spec 6.1 PhysBoneChainIR, transform-free).</summary>
    internal sealed class SpecChainSource
    {
        public bool version11;
        public bool advanced;
        public bool immobileWorld;
        public SpecLimitType limitType;
        /// <summary>One entry per simulated joint (same length as the chain's joint count).</summary>
        public SpecJointParams[] joints;
        /// <summary>Rest world rotation of each joint (simulation space); used for limit axes.</summary>
        public Quaternion[] jointRestRotation;
    }

    /// <summary>
    /// Deterministic 60 Hz stand-in for VRChat PhysBone (spec 5.1 method B). PhysBone itself is
    /// closed source, so this is a Verlet chain whose per-frame elasticity and damping come from a
    /// table identified against real captures (Verification/SPR-STIFF/capture, SDK 3.10.6, synthetic
    /// rig, raised-cosine parent-rotation and root-translation pulses; gravity from the x3 tilted
    /// captures in Verification/SPR-VRM0SPEC/capture3). Exactly upright chains under strong gravity
    /// are a saddle whose real outcome depends on tiny perturbations and remain a weak spot. It is a calibrated approximation, not
    /// PhysBone.
    /// </summary>
    internal static class PhysBoneReferenceSolver
    {
        // Identified per-frame (elastic, damping, blend) triples for the Model B+C structure
        // (Verification/SPR-VRM0SPEC/abl_all_A_B_BC_BCD.jsonl). With the hierarchical target and the
        // keep-direction term the values no longer depend on segment count or Immobile, so only the
        // pull, spring/momentum and stiffness axes remain. Each axis is a one-dimensional sweep around
        // the base point; the model sums the deltas (interactions are not captured).
        private struct Axis
        {
            public float[] x; public float[] e; public float[] d; public float[] b;
            public Axis(float[] x, float[] e, float[] d, float[] b) { this.x = x; this.e = e; this.d = d; this.b = b; }
        }

        private sealed class Table
        {
            public float baseE, baseD, baseB;
            public Axis pull, spring, stiffness;
        }

        private static readonly float[] Sweep = { 0f, 0.5f, 1f };

        // Simplified (identical in v1.0 and v1.1). spring = 1 was not captured: elastic is held and
        // damping extrapolated linearly (clamped at 0).
        private static readonly Table Simplified = new Table
        {
            baseE = 0.258f, baseD = 0.349f, baseB = 0f,
            pull = new Axis(Sweep, new[] { 0f, 0.258f, 0.575f }, new[] { 0.567f, 0.349f, 0f }, new[] { 0f, 0f, 0f }),
            spring = new Axis(Sweep, new[] { 0.5f, 0.258f, 0.258f }, new[] { 1f, 0.349f, 0f }, new[] { 0f, 0f, 0f }),
            stiffness = new Axis(Sweep, new[] { 0.258f, 0.258f, 0.258f }, new[] { 0.349f, 0.349f, 0.349f }, new[] { 0f, 0f, 0f })
        };

        // Advanced v1.0: blend = pull toward the previous world direction after the rest pull.
        private static readonly Table AdvancedV10 = new Table
        {
            baseE = 0.492f, baseD = 0.492f, baseB = 0.333f,
            pull = new Axis(Sweep, new[] { 0f, 0.492f, 1f }, new[] { 0.518f, 0.492f, 0.968f }, new[] { 0.333f, 0.333f, 0.221f }),
            spring = new Axis(Sweep, new[] { 0.475f, 0.492f, 0.5f }, new[] { 0.916f, 0.492f, 0.008f }, new[] { 0.312f, 0.333f, 0.333f }),
            stiffness = new Axis(Sweep, new[] { 0.508f, 0.492f, 0.475f }, new[] { 0.516f, 0.492f, 0.467f }, new[] { 0f, 0.333f, 0.488f })
        };

        // Advanced v1.1: blend = σ, the share of the keep-direction velocity in the prediction.
        private static readonly Table AdvancedV11 = new Table
        {
            baseE = 0.25f, baseD = 0.484f, baseB = 0.645f,
            pull = new Axis(Sweep, new[] { 0f, 0.25f, 0.6f }, new[] { 0.433f, 0.484f, 0f }, new[] { 0.467f, 0.645f, 1f }),
            spring = new Axis(Sweep, new[] { 0.225f, 0.25f, 0.25f }, new[] { 0.742f, 0.484f, 0.024f }, new[] { 0.6f, 0.645f, 0.645f }),
            stiffness = new Axis(Sweep, new[] { 0.508f, 0.25f, 0f }, new[] { 0.516f, 0.484f, 0f }, new[] { 0f, 0.645f, 0.933f })
        };

        /// <summary>
        /// v1.0 gravity force per frame, relative to the joint's elasticity: the static pose is
        /// rest + 2 g_eff ĝ (x3 captures: tilts 45–135°, g 0.25–1, both integrations).
        /// </summary>
        private const float GravityForceV10Value = 2f;

        private static float Sample(float[] xs, float[] ys, float x)
        {
            if (x <= xs[0]) return ys[0];
            for (int i = 1; i < xs.Length; i++)
                if (x <= xs[i])
                {
                    float t = (x - xs[i - 1]) / Mathf.Max(1e-6f, xs[i] - xs[i - 1]);
                    return Mathf.Lerp(ys[i - 1], ys[i], t);
                }
            return ys[ys.Length - 1];
        }

        /// <summary>Per-frame elasticity, damping and keep-direction blend for one joint.</summary>
        internal static void Coefficients(SpecChainSource source, in SpecJointParams p,
            out float elastic, out float damping, out float blend)
        {
            var t = !source.advanced ? Simplified : source.version11 ? AdvancedV11 : AdvancedV10;
            float e = t.baseE, d = t.baseD, b = t.baseB;
            void Add(Axis axis, float x)
            {
                e += Sample(axis.x, axis.e, x) - t.baseE;
                d += Sample(axis.x, axis.d, x) - t.baseD;
                b += Sample(axis.x, axis.b, x) - t.baseB;
            }
            Add(t.pull, Mathf.Clamp01(p.pull));
            Add(t.spring, Mathf.Clamp01(p.spring));
            if (source.advanced) Add(t.stiffness, Mathf.Clamp01(p.stiffness));
            // pull = 0 means no restoring force at all, whatever the other axes say.
            if (p.pull <= 1e-4f) e = 0f;
            elastic = Mathf.Clamp01(e);
            damping = Mathf.Clamp01(d);
            blend = source.advanced ? Mathf.Clamp01(b) : 0f;
        }

        /// <summary>v1.0 force-type gravity: per-frame displacement in bone lengths, × elasticity × g_eff.</summary>
        internal const float GravityForceV10 = GravityForceV10Value;

        /// <summary>
        /// Share of the avatar root's ROTATION that World Immobile carries (theory v4 2.1). 0 = the
        /// root's translation only, 1 = its full rigid motion (theory v3 and earlier). Measured 0 on SDK
        /// 3.10.6 (Verification/SPR-V4/immobile_probe.json: every World case is best fitted at 0).
        /// </summary>
        internal static float WorldImmobileRotationShare = 0f;

        internal static SimTrajectory Run(SimChain chain, SpecChainSource source, SimMotion motion,
            IList<Vector3> initialTails = null)
        {
            int n = chain.Count;
            int frames = motion.FrameCount;
            var length = new float[n];
            var restDir = new Vector3[n];
            var elastic = new float[n];
            var damping = new float[n];
            var blend = new float[n];
            for (int i = 0; i < n; i++)
            {
                var c = chain.Tail(i) - chain.joints[i];
                length[i] = c.magnitude;
                restDir[i] = length[i] > 1e-9f ? c / length[i] : Vector3.up;
                Coefficients(source, source.joints[i], out elastic[i], out damping[i], out blend[i]);
            }
            var immobileFrame = source.immobileWorld ? SimFrame.AvatarRoot : SimFrame.Parent;
            // particles: 0 = chain root head (kinematic), i+1 = tail of joint i
            var pos = new Vector3[n + 1];
            var prev = new Vector3[n + 1];
            pos[0] = chain.joints[0];
            for (int i = 0; i < n; i++) pos[i + 1] = initialTails != null ? initialTails[i] : chain.Tail(i);
            Array.Copy(pos, prev, n + 1);
            // simulated rotation (delta from rest) of each joint; index 0 = kinematic parent
            var rot = new Quaternion[n + 1];
            var previousDir = new Vector3[n];
            for (int i = 0; i < n; i++)
            {
                var d0 = pos[i + 1] - pos[i];
                previousDir[i] = d0.sqrMagnitude > 1e-16f ? d0.normalized : restDir[i];
            }
            // v1.1 Simplified restores by rotation (slerp) once the bone is more than 90° from its
            // target: the captures fall from upright in ~4 frames, which a positional pull cannot.
            bool slerpFar = source.version11 && !source.advanced;
            var next = new Vector3[n + 1];
            var trajectory = new SimTrajectory { tails = new Vector3[frames][] };
            var down = Vector3.down;
            bool keepBlend = source.advanced && source.version11;
            bool keepPull = source.advanced && !source.version11;
            for (int f = 0; f < frames; f++)
            {
                var parent = motion.Parent(f);
                if (f > 0)
                {
                    var now = motion.FramePose(immobileFrame, f);
                    var before = motion.FramePose(immobileFrame, f - 1);
                    // World: the root's translation, plus a share of its rotation about its new position
                    var turn = Quaternion.Slerp(Quaternion.identity,
                        now.rotation * Quaternion.Inverse(before.rotation), WorldImmobileRotationShare);
                    Vector3 Carry(Vector3 x) => source.immobileWorld
                        ? now.position + turn * (x + (now.position - before.position) - now.position)
                        : now.TransformPoint(before.InverseTransformPoint(x));
                    for (int i = 1; i <= n; i++)
                    {
                        float im = Mathf.Clamp01(source.joints[i - 1].immobile);
                        if (im <= 0f) continue;
                        pos[i] += im * (Carry(pos[i]) - pos[i]);
                        prev[i] += im * (Carry(prev[i]) - prev[i]);
                    }
                }
                next[0] = parent.TransformPoint(chain.joints[0]);
                rot[0] = parent.rotation;
                for (int i = 1; i <= n; i++)
                {
                    int j = i - 1;
                    var jp = source.joints[j];
                    float L = length[j];
                    var head = next[i - 1];
                    // Model B: rest target from the parent joint's simulated rotation
                    var rest = rot[i - 1] * restDir[j];
                    var velocity = (1f - damping[j]) * (pos[i] - prev[i]);
                    // Model C: keep-orientation target = previous world direction at the new head
                    var keep = head + L * previousDir[j];
                    var x = keepBlend
                        ? pos[i] + (1f - blend[j]) * velocity + blend[j] * (keep - pos[i])
                        : pos[i] + velocity;
                    var target = rest;
                    var gravityStep = Vector3.zero;
                    if (Mathf.Abs(jp.gravity) > 1e-5f && jp.pull > 1e-4f)
                    {
                        var g = jp.gravity >= 0 ? down : -down;
                        // falloff compares the previous direction with the ANIMATED rest pose
                        float geff = EffectiveGravity(parent.rotation * restDir[j], previousDir[j], jp);
                        // Model D: v1.1 bends the target toward gravity, v1.0 adds a force
                        if (source.version11) target = BendTowardGravity(rest, x - head, g, Mathf.Min(1f, geff));
                        else gravityStep = GravityForceV10 * elastic[j] * geff * L * g;
                    }
                    var toward = x - head;
                    if (slerpFar && toward.sqrMagnitude > 1e-16f && Vector3.Dot(toward, target) < 0f)
                        x = head + L * Vector3.Slerp(toward.normalized, target, elastic[j]) + gravityStep;
                    else
                        x += elastic[j] * (head + L * target - x) + gravityStep;
                    if (keepPull) x += blend[j] * (keep - x);
                    var dir = x - head;
                    if (dir.sqrMagnitude < 1e-16f) dir = target;
                    dir.Normalize();
                    if (source.limitType != SpecLimitType.None)
                        dir = ApplyLimit(source, j, rot[i - 1], restDir[j], dir);
                    next[i] = head + dir * L;
                    rot[i] = Quaternion.FromToRotation(rest, dir) * rot[i - 1];
                }
                for (int i = 0; i < n; i++) previousDir[i] = (next[i + 1] - next[i]).normalized;
                Array.Copy(pos, prev, n + 1);
                Array.Copy(next, pos, n + 1);
                var record = new Vector3[n];
                for (int i = 0; i < n; i++) record[i] = pos[i + 1];
                trajectory.tails[f] = record;
            }
            return trajectory;
        }

        /// <summary>
        /// g_eff = |g| (1 − f c), c = cos(previous direction, animated rest direction) in [−1, 1]
        /// (x3 static captures: matches the settled angles of every tilted chain to ~0.1°).
        /// </summary>
        internal static float EffectiveGravity(Vector3 animatedRestDir, Vector3 previousDir, in SpecJointParams p)
        {
            float c = previousDir.sqrMagnitude > 1e-16f ? Mathf.Clamp(Vector3.Dot(previousDir.normalized, animatedRestDir), -1f, 1f) : 1f;
            return Mathf.Max(0f, Mathf.Abs(p.gravity) * (1f - Mathf.Clamp01(p.gravityFalloff) * c));
        }

        /// <summary>
        /// v1.1 gravity target: rest rotated toward gravity to the direction of
        /// normalize((1 − w) rest + w ĝ), i.e. by atan2(w sinΦ, 1 − w + w cosΦ). When rest is
        /// antiparallel to gravity the axis comes from the current direction; if that is antiparallel
        /// too the chain stays in its unstable balance (as PhysBone does at the rest gate).
        /// </summary>
        internal static Vector3 BendTowardGravity(Vector3 restDir, Vector3 currentDir, Vector3 g, float weight)
        {
            float phi = Mathf.Acos(Mathf.Clamp(Vector3.Dot(restDir, g), -1f, 1f));
            if (phi < 1e-5f || weight <= 0f) return restDir;
            float w = Mathf.Clamp01(weight);
            float angle = Mathf.Atan2(w * Mathf.Sin(phi), 1f - w + w * Mathf.Cos(phi));
            var axis = Vector3.Cross(restDir, g);
            if (axis.sqrMagnitude < 1e-8f)
            {
                axis = Vector3.Cross(restDir, currentDir);
                if (axis.sqrMagnitude < 1e-12f) return restDir;
            }
            return Quaternion.AngleAxis(angle * Mathf.Rad2Deg, axis.normalized) * restDir;
        }

        /// <summary>Limit axis of joint i in world space at the current parent rotation.</summary>
        internal static Vector3 LimitAxis(SpecChainSource source, int i, Quaternion parentRotation, Vector3 restDir)
        {
            var restRot = source.jointRestRotation != null && i < source.jointRestRotation.Length ? source.jointRestRotation[i] : Quaternion.identity;
            var q = restRot * source.joints[i].limitRotation * Quaternion.Inverse(restRot);
            return parentRotation * (q * restDir);
        }

        internal static Vector3 ApplyLimit(SpecChainSource source, int i, Quaternion parentRotation, Vector3 restDir, Vector3 dir)
        {
            var jp = source.joints[i];
            var axis = LimitAxis(source, i, parentRotation, restDir);
            var restRot = source.jointRestRotation != null && i < source.jointRestRotation.Length ? source.jointRestRotation[i] : Quaternion.identity;
            var frame = parentRotation * restRot * jp.limitRotation;
            switch (source.limitType)
            {
                case SpecLimitType.Angle:
                    return ClampCone(axis, dir, jp.maxAngleX);
                case SpecLimitType.Hinge:
                {
                    // hinge: rotation only about the joint's local X axis, within maxAngleX
                    var hingeNormal = (frame * Vector3.right).normalized;
                    var planar = dir - Vector3.Dot(dir, hingeNormal) * hingeNormal;
                    if (planar.sqrMagnitude < 1e-12f) planar = axis;
                    return ClampCone(axis, planar.normalized, jp.maxAngleX);
                }
                case SpecLimitType.Polar:
                {
                    // elliptical cone: pitch about local X (maxAngleX), yaw about local Z (maxAngleZ)
                    var xAxis = (frame * Vector3.right).normalized;
                    var zAxis = (frame * Vector3.forward).normalized;
                    float pitch = Mathf.Atan2(Vector3.Dot(dir, zAxis), Vector3.Dot(dir, axis)) * Mathf.Rad2Deg;
                    float yaw = Mathf.Atan2(Vector3.Dot(dir, xAxis), Vector3.Dot(dir, axis)) * Mathf.Rad2Deg;
                    float px = Mathf.Max(1e-3f, jp.maxAngleX), pz = Mathf.Max(1e-3f, jp.maxAngleZ);
                    float r = Mathf.Sqrt((pitch / px) * (pitch / px) + (yaw / pz) * (yaw / pz));
                    if (r <= 1f) return dir;
                    pitch /= r; yaw /= r;
                    var limited = axis + Mathf.Tan(pitch * Mathf.Deg2Rad) * zAxis + Mathf.Tan(yaw * Mathf.Deg2Rad) * xAxis;
                    return limited.normalized;
                }
                default: return dir;
            }
        }

        internal static Vector3 ClampCone(Vector3 axis, Vector3 dir, float maxDegrees)
        {
            float angle = Vector3.Angle(axis, dir);
            if (angle <= maxDegrees) return dir;
            var rot = Vector3.Cross(axis, dir);
            if (rot.sqrMagnitude < 1e-12f) return axis;
            return Quaternion.AngleAxis(Mathf.Max(0f, maxDegrees), rot.normalized) * axis;
        }
    }
}
