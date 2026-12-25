using System;
using System.Collections.Generic;
using UnityEngine;

namespace AvatarTransmute.Vrm.Vrm0Spec
{
    /// <summary>VRMC_springBone_limit shape of one joint, in the simulation (glTF) space.</summary>
    internal struct Vrm1JointLimit
    {
        public const int None = 0, Cone = 1, Hinge = 2, Spherical = 3;
        public int type;
        /// <summary>Cone/hinge angle, or the spherical pitch (radians).</summary>
        public float angle1;
        /// <summary>Spherical yaw (radians).</summary>
        public float angle2;
        /// <summary>Limit space → world at rest: rest rotation × axisRotation(boneAxis) × limit rotation.</summary>
        public Quaternion restFrame;
    }

    /// <summary>VRM 1.0 SpringBone settings of one chain: every joint has its own coefficients.</summary>
    internal sealed class Vrm1SpringParams
    {
        public float[] stiffness, drag, gravityPower;
        public Vector3 gravityDir = Vector3.down;
        public SimFrame center;
        public Vrm1JointLimit[] limits;

        public override string ToString()
        {
            string Range(float[] v) => v == null || v.Length == 0 ? "-" :
                v.Length == 1 ? v[0].ToString("0.###") : $"{v[0]:0.###}→{v[v.Length - 1]:0.###}";
            return $"k={Range(stiffness)} d={Range(drag)} G={Range(gravityPower)} center={center}";
        }
    }

    internal enum SimColliderShape { Sphere, Capsule, InsideSphere, InsideCapsule, Plane }

    /// <summary>A VRM 1.0 collider in rest world space, in the shape the runtime resolves.</summary>
    internal readonly struct SimCollider
    {
        public readonly SimColliderShape shape;
        public readonly SimFrame frame;
        /// <summary>Center, capsule start or plane point.</summary>
        public readonly Vector3 point;
        /// <summary>Capsule end; unit normal of a plane.</summary>
        public readonly Vector3 end;
        public readonly float radius;

        public SimCollider(SimColliderShape shape, SimFrame frame, Vector3 point, Vector3 end, float radius)
        {
            this.shape = shape;
            this.frame = frame;
            this.point = point;
            this.end = end;
            this.radius = radius;
        }

        public static SimCollider Sphere(SimFrame frame, Vector3 center, float radius) =>
            new SimCollider(SimColliderShape.Sphere, frame, center, center, radius);

        /// <summary>The same collider moved by its frame.</summary>
        public SimCollider At(SimPose pose) => new SimCollider(shape, frame, pose.TransformPoint(point),
            shape == SimColliderShape.Plane ? pose.rotation * end : shape == SimColliderShape.Sphere ? point : pose.TransformPoint(end), radius);

        private static Vector3 Nearest(Vector3 a, Vector3 b, Vector3 p)
        {
            var axis = b - a;
            float squared = axis.sqrMagnitude;
            return squared > 0f ? a + axis * Mathf.Clamp01(Vector3.Dot(p - a, axis) / squared) : a;
        }

        /// <summary>UniVRM's response of a posed collider: an outer shape pushes to its surface and keeps the
        /// bone length, an inner shape or a plane only moves the tail. Returns false without contact.</summary>
        public bool Resolve(Vector3 head, float length, float hitRadius, ref Vector3 tail)
        {
            switch (shape)
            {
                case SimColliderShape.Sphere:
                case SimColliderShape.Capsule:
                {
                    // the runtime projects the joint's head, not its tail, on the capsule axis
                    var center = shape == SimColliderShape.Sphere ? point : Nearest(point, end, head);
                    float r = hitRadius + radius;
                    if (!((tail - center).sqrMagnitude <= r * r)) return false;
                    var normal = (tail - center).normalized;
                    var pushed = center + normal * r;
                    tail = head + (pushed - head).normalized * length;
                    return true;
                }
                case SimColliderShape.Plane:
                {
                    float distance = Vector3.Dot(tail - point, end) - hitRadius;
                    if (!(distance < 0f)) return false;
                    tail -= end * distance;
                    return true;
                }
                default:
                {
                    var delta = tail - (shape == SimColliderShape.InsideSphere ? point : Nearest(point, end, tail));
                    float distance = radius - hitRadius - delta.magnitude;
                    if (!(distance < 0f)) return false;
                    tail += delta.normalized * distance;
                    return true;
                }
            }
        }

        /// <summary>Depth of a sphere of <paramref name="hitRadius"/> at <paramref name="p"/> in the true shape.</summary>
        public float Depth(Vector3 p, float hitRadius)
        {
            switch (shape)
            {
                case SimColliderShape.Plane: return hitRadius - Vector3.Dot(p - point, end);
                case SimColliderShape.Sphere: return hitRadius + radius - Vector3.Distance(p, point);
                case SimColliderShape.Capsule: return hitRadius + radius - Vector3.Distance(p, Nearest(point, end, p));
                case SimColliderShape.InsideSphere: return hitRadius - radius + Vector3.Distance(p, point);
                default: return hitRadius - radius + Vector3.Distance(p, Nearest(point, end, p));
            }
        }
    }

    /// <summary>
    /// Transform-free re-implementation of UniVRM 1.0 <c>UpdateFastSpringBoneJob</c> for one linear
    /// chain: the VRM 0.x Verlet step with per-joint coefficients, then VRMC_springBone_limit after the
    /// length normalisation and after every collider push-out.
    /// </summary>
    internal static class Vrm1SpringSimulator
    {
        /// <summary>Called once per frame; the arrays are scratch buffers valid only during the call.
        /// <c>rotations[i]</c> is joint i's simulated world rotation relative to its rest rotation.</summary>
        internal delegate void FrameVisitor(int frame, SimPose parentPose, Vector3[] tails, Quaternion[] rotations);

        internal static SimTrajectory Run(SimChain chain, SimMotion motion, Vrm1SpringParams p,
            IList<SimCollider> colliders = null, IList<Vector3> initialTails = null, IList<float> hitRadius = null)
        {
            var trajectory = new SimTrajectory { tails = new Vector3[motion.FrameCount][] };
            ForEachFrame(chain, motion, p, colliders, initialTails, hitRadius,
                (f, parentPose, tails, rotations) => trajectory.tails[f] = (Vector3[])tails.Clone());
            return trajectory;
        }

        internal static void ForEachFrame(SimChain chain, SimMotion motion, Vrm1SpringParams p,
            IList<SimCollider> colliders, IList<Vector3> initialTails, IList<float> hitRadius, FrameVisitor visit)
        {
            if (chain == null || chain.Count == 0) throw new ArgumentException("empty chain", nameof(chain));
            int n = chain.Count;
            int frames = motion.FrameCount;
            var axis = new Vector3[n];
            var length = new float[n];
            var restOffset = new Vector3[n];
            for (int i = 0; i < n; i++)
            {
                var c = chain.Tail(i) - chain.joints[i];
                length[i] = c.magnitude;
                axis[i] = length[i] > 1e-9f ? c / length[i] : Vector3.up;
                if (i > 0) restOffset[i] = chain.joints[i] - chain.joints[i - 1];
            }
            // Positions live in world space for a World center: its pose is the identity.
            bool moving = p.center != SimFrame.World;
            var rotation = new Quaternion[n];
            var current = new Vector3[n];
            var previous = new Vector3[n];
            var startCenter = motion.FramePose(p.center, 0);
            for (int i = 0; i < n; i++)
            {
                rotation[i] = Quaternion.identity;
                current[i] = startCenter.InverseTransformPoint(initialTails != null ? initialTails[i] : chain.Tail(i));
                previous[i] = current[i];
            }
            var head = new Vector3[n];
            var tails = new Vector3[n];
            int colliderCount = colliders != null ? colliders.Count : 0;
            var colliderWorld = new SimCollider[colliderCount];
            var gravity = p.gravityDir.sqrMagnitude > 1e-12f ? p.gravityDir.normalized : Vector3.down;
            for (int f = 0; f < frames; f++)
            {
                float dt = motion.DeltaTimeAt(f);
                var parentPose = motion.Parent(f);
                var centerPose = SimPose.Identity;
                var centerInverse = Quaternion.identity;
                if (moving)
                {
                    centerPose = motion.FramePose(p.center, f);
                    centerInverse = Quaternion.Inverse(centerPose.rotation);
                }
                for (int c = 0; c < colliderCount; c++)
                    colliderWorld[c] = colliders[c].At(motion.FramePose(colliders[c].frame, f));
                for (int i = 0; i < n; i++)
                {
                    Quaternion parentRotation = i == 0 ? parentPose.rotation : rotation[i - 1];
                    head[i] = i == 0 ? parentPose.TransformPoint(chain.joints[0]) : head[i - 1] + rotation[i - 1] * restOffset[i];
                    Vector3 cur = moving ? centerPose.TransformPoint(current[i]) : current[i];
                    Vector3 prev = moving ? centerPose.TransformPoint(previous[i]) : previous[i];
                    var restDirection = parentRotation * axis[i];
                    Vector3 next = cur + (cur - prev) * (1f - p.drag[i])
                                   + restDirection * (p.stiffness[i] * dt)
                                   + gravity * (p.gravityPower[i] * dt);
                    next = head[i] + (next - head[i]).normalized * length[i];
                    var limit = p.limits != null && i < p.limits.Length ? p.limits[i] : default;
                    next = ApplyLimit(limit, parentRotation, head[i], next, length[i]);
                    if (colliderCount > 0)
                    {
                        float own = hitRadius != null && i < hitRadius.Count ? hitRadius[i] : 0f;
                        for (int c = 0; c < colliderCount; c++)
                            if (colliderWorld[c].Resolve(head[i], length[i], own, ref next))
                                next = ApplyLimit(limit, parentRotation, head[i], next, length[i]);
                    }
                    previous[i] = moving ? centerInverse * (cur - centerPose.position) : cur;
                    current[i] = moving ? centerInverse * (next - centerPose.position) : next;
                    rotation[i] = Quaternion.FromToRotation(restDirection, next - head[i]) * parentRotation;
                }
                for (int i = 0; i < n; i++) tails[i] = head[i] + rotation[i] * (axis[i] * length[i]);
                visit(f, parentPose, tails, rotation);
            }
        }

        /// <summary>UniGLTF.SpringBoneJobs.Anglelimit.Apply with the parent delta rotation of the simulation.</summary>
        internal static Vector3 ApplyLimit(Vrm1JointLimit limit, Quaternion parentDelta, Vector3 head, Vector3 next, float length)
        {
            if (limit.type == Vrm1JointLimit.None) return next;
            var toWorld = parentDelta * limit.restFrame;
            var dir = Quaternion.Inverse(toWorld) * (next - head).normalized;
            switch (limit.type)
            {
                case Vrm1JointLimit.Cone: dir = Cone(dir, limit.angle1); break;
                case Vrm1JointLimit.Hinge: dir = Hinge(dir, limit.angle1); break;
                case Vrm1JointLimit.Spherical: dir = Spherical(dir, limit.angle1, limit.angle2); break;
            }
            return head + toWorld * dir * length;
        }

        private static Vector3 Cone(Vector3 d, float angle)
        {
            float cos = Mathf.Cos(angle);
            if (d.y >= cos) return d;
            float ratio = Mathf.Sqrt((1f - cos * cos) / Mathf.Max(1e-12f, 1f - d.y * d.y));
            return new Vector3(d.x * ratio, cos, d.z * ratio);
        }

        private static Vector3 Hinge(Vector3 d, float angle)
        {
            d.x = 0f;
            d = d.sqrMagnitude > 1e-12f ? d.normalized : Vector3.zero;
            float cos = Mathf.Cos(angle);
            if (d.y < cos)
            {
                float ratio = Mathf.Sqrt((1f - cos * cos) / Mathf.Max(1e-12f, 1f - d.y * d.y));
                d.z *= ratio;
                d.y = cos;
            }
            return d;
        }

        private static Vector3 Spherical(Vector3 d, float pitch, float yaw)
        {
            float phi = Mathf.Atan2(d.z, d.y);
            float theta = Mathf.Asin(Mathf.Clamp(d.x, -1f, 1f));
            if (Mathf.Abs(phi) > pitch) phi = pitch * Mathf.Sign(phi);
            if (Mathf.Abs(theta) > yaw) theta = yaw * Mathf.Sign(theta);
            float ct = Mathf.Cos(theta);
            return new Vector3(Mathf.Sin(theta), ct * Mathf.Cos(phi), ct * Mathf.Sin(phi));
        }
    }

    /// <summary>Fitted VRM 1.0 settings for one chain plus QA metrics.</summary>
    internal sealed class Vrm1SpecSolution
    {
        public Vrm1SpringParams parameters;
        public float trajectoryRmse, equilibriumErrorDegrees, maxLimitViolationDegrees, loss;
        /// <summary>Loss of the best chain-uniform candidate (what VRM 0.x can express).</summary>
        public float uniformLoss;
        public int evaluations;
        /// <summary>True when <see cref="SpringLocomotionGuard"/> changed the fitted result.</summary>
        public bool locomotionGuarded;
        /// <summary>The fitted excitations with their reference (captured ones in Ultra).</summary>
        internal Vrm1SpecFit.Problem problem;

        /// <summary>The QA metrics of other settings for the same chain, e.g. the ones finally written.</summary>
        internal void Measure(Vrm1SpringParams p)
        {
            loss = Vrm1SpecFit.LossWith(problem, m => Vrm1SpringSimulator.Run(problem.chain, m, p),
                out trajectoryRmse, out equilibriumErrorDegrees, out maxLimitViolationDegrees, p.center);
            parameters = p;
        }

        /// <summary>Trajectory error with the same channel weights for every center, so that centers compare.</summary>
        internal float ReferenceError(Vrm1SpringParams p)
        {
            Vrm1SpecFit.LossWith(problem, m => Vrm1SpringSimulator.Run(problem.chain, m, p), out float rmse, out _, out _, SimFrame.Parent);
            return rmse;
        }
    }

    /// <summary>
    /// PhysBone → VRM 1.0 conversion of one chain. Same problem as <see cref="Vrm1SpecFit"/> (frozen copy of the VRM 0.x fit at theory v4.1)
    /// (reference suite, probes, hold and loss), simulated with the VRM 1.0 runtime and its angle
    /// limits. Stage 1 fits chain-uniform (k, d, G) per center candidate; stage 2 adds a root→tip
    /// gradient for each coefficient, which VRM 1.0's per-joint values can express.
    /// </summary>
    internal static class Vrm1SpecConverter
    {
        internal const Vrm0SpecProfile Profile = Vrm0SpecProfile.StandardVrm0;
        internal const float MaxGradient = 3f;

        internal static Vrm1SpecSolution Solve(SimChain chain, SpecChainSource source, Vrm1JointLimit[] limits,
            bool allowCenter = true, int maxIterations = 80, Vrm1SpecFit.ReferenceProvider reference = null,
            IList<SimFrame> forcedCenters = null, bool locomotionSafe = false)
        {
            var problem = Vrm1SpecFit.Prepare(chain, source, reference);
            var analytic = Vrm1SpecFit.Analytic(chain, source, Profile, out float effectiveLength);
            Vrm1SpecFit.Limits(Profile, effectiveLength, out float kMax, out float gMax, out float dMin, out float dMax);
            int n = chain.Count;
            var kCap = new float[n];
            var lengths = new float[n];
            var position = new float[n];
            for (int i = 0; i < n; i++)
            {
                lengths[i] = chain.SegmentLength(i);
                Vrm1SpecFit.Limits(Profile, lengths[i], out kCap[i], out _, out _, out _);
                position[i] = n > 1 ? (float)i / (n - 1) - 0.5f : 0f;
            }
            bool hasGravity = Vrm1SpecFit.HasGravity(source);
            bool fitGravity = analytic.gravityPower > 1e-5f || hasGravity;
            if (fitGravity && problem.bistable && problem.probeSmallDegrees < Vrm1SpecFit.UprightToleranceDegrees) fitGravity = false;
            bool againstGravity = hasGravity &&
                                  Vector3.Dot(Vrm1SpecFit.EffectiveRestDirection(chain), Vrm1SpecFit.GravityDirection(chain, source)) < -0.5f;
            float immobile = Vrm1SpecFit.Weighted(problem.weights, i => source.joints[i].immobile);
            var centers = Vrm1SpecFit.CenterCandidates(source, immobile, allowCenter, locomotionSafe);
            if (SpringLocomotionGuard.RequiresLocomotionSafeCenter(source, immobile, out var safeCenter))
                centers = new List<SimFrame> { safeCenter };
            if (forcedCenters != null) { centers.Clear(); centers.AddRange(forcedCenters); }

            int evaluations = 0;
            // z = [k, d, G?, γk, γd, γG?]; missing gradients are zero.
            Vrm1SpringParams Decode(float[] z, SimFrame center)
            {
                int g = fitGravity ? 3 : 2;
                float k = kMax * Vrm1SpecFit.Sigmoid(z[0]);
                float d = dMin + (dMax - dMin) * Vrm1SpecFit.Sigmoid(z[1]);
                float G = fitGravity ? gMax * Vrm1SpecFit.Sigmoid(z[2]) : 0f;
                float gk = z.Length > g ? MaxGradient * (float)Math.Tanh(z[g]) : 0f;
                float gd = z.Length > g + 1 ? (float)Math.Tanh(z[g + 1]) : 0f;
                float gg = fitGravity && z.Length > g + 2 ? MaxGradient * (float)Math.Tanh(z[g + 2]) : 0f;
                var p = new Vrm1SpringParams
                {
                    stiffness = new float[n], drag = new float[n], gravityPower = new float[n],
                    gravityDir = analytic.gravityDir, center = center, limits = limits
                };
                for (int i = 0; i < n; i++)
                {
                    p.stiffness[i] = Mathf.Clamp(k * Mathf.Exp(gk * position[i]), 0f, kCap[i]);
                    p.drag[i] = Mathf.Clamp(d + gd * position[i], dMin, dMax);
                    float gi = Mathf.Clamp(G * Mathf.Exp(gg * position[i]), 0f, gMax);
                    if (againstGravity) gi = Mathf.Min(gi, p.stiffness[i] + Vrm1SpecFit.InverseGravityLengthFactor * lengths[i]);
                    p.gravityPower[i] = gi;
                }
                return p;
            }
            float Evaluate(float[] z, SimFrame center)
            {
                evaluations++;
                var p = Decode(z, center);
                return Vrm1SpecFit.LossWith(problem, m => Vrm1SpringSimulator.Run(chain, m, p), out _, out _, out _, center);
            }

            int dims = fitGravity ? 3 : 2;
            var analyticZ = new float[dims];
            analyticZ[0] = Vrm1SpecFit.Logit(analytic.stiffness / kMax);
            analyticZ[1] = Vrm1SpecFit.Logit((analytic.drag - dMin) / Mathf.Max(1e-4f, dMax - dMin));
            if (fitGravity) analyticZ[2] = Vrm1SpecFit.Logit(analytic.gravityPower / gMax);
            float[] bestZ = analyticZ;
            var bestCenter = SimFrame.World;
            float bestLoss = Evaluate(analyticZ, SimFrame.World);
            var byCenterZ = new Dictionary<SimFrame, float[]>();
            foreach (var center in centers)
            {
                var start = (float[])analyticZ.Clone();
                float startLoss = Evaluate(start, center);
                foreach (float ku in new[] { 0.02f, 0.08f, 0.25f, 0.6f })
                foreach (float du in new[] { 0.05f, 0.2f, 0.45f, 0.8f })
                {
                    var z = (float[])analyticZ.Clone();
                    z[0] = Vrm1SpecFit.Logit(ku); z[1] = Vrm1SpecFit.Logit(du);
                    float l = Evaluate(z, center);
                    if (l < startLoss) { startLoss = l; start = z; }
                }
                var result = Vrm1SpecFit.NelderMead(z => Evaluate(z, center), start, maxIterations, 1e-4f);
                byCenterZ[center] = (float[])result.Clone();
                float loss = Evaluate(result, center);
                if (loss < bestLoss) { bestLoss = loss; bestZ = result; bestCenter = center; }
            }
            float uniformLoss = bestLoss;
            if (n > 1)
            {
                int full = dims + (fitGravity ? 3 : 2);
                var start = new float[full];
                Array.Copy(bestZ, start, dims);
                var center = bestCenter;
                var result = Vrm1SpecFit.NelderMead(z => Evaluate(z, center), start, maxIterations, 1e-4f);
                float loss = Evaluate(result, center);
                if (loss < bestLoss) { bestLoss = loss; bestZ = result; }
            }
            Vrm1SpringParams Refit(SimFrame center)
            {
                if (!byCenterZ.TryGetValue(center, out var uniform))
                {
                    var start = (float[])analyticZ.Clone();
                    float startLoss = Evaluate(start, center);
                    foreach (float ku in new[] { 0.02f, 0.08f, 0.25f, 0.6f })
                    foreach (float du in new[] { 0.05f, 0.2f, 0.45f, 0.8f })
                    {
                        var z = (float[])analyticZ.Clone();
                        z[0] = Vrm1SpecFit.Logit(ku); z[1] = Vrm1SpecFit.Logit(du);
                        float l = Evaluate(z, center);
                        if (l < startLoss) { startLoss = l; start = z; }
                    }
                    uniform = Vrm1SpecFit.NelderMead(z => Evaluate(z, center), start, maxIterations, 1e-4f);
                }
                if (n > 1)
                {
                    int full = dims + (fitGravity ? 3 : 2);
                    var gradientStart = new float[full];
                    Array.Copy(uniform, gradientStart, dims);
                    uniform = Vrm1SpecFit.NelderMead(z => Evaluate(z, center), gradientStart, maxIterations, 1e-4f);
                }
                return Decode(uniform, center);
            }
            var best = Decode(bestZ, bestCenter);
            best = SpringLocomotionGuard.ApplyToVrm1(chain, source, best, analytic, effectiveLength, problem.bistable, Refit, out bool guarded);
            var solution = new Vrm1SpecSolution
            {
                problem = problem, uniformLoss = uniformLoss, evaluations = evaluations, locomotionGuarded = guarded
            };
            solution.Measure(best);
            return solution;
        }
    }
}
