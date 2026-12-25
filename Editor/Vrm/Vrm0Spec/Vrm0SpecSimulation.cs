using System;
using System.Collections.Generic;
using UnityEngine;

namespace AvatarTransmute.Vrm.Vrm0Spec
{
    /// <summary>Which kinematic frame a simulated quantity follows.</summary>
    internal enum SimFrame
    {
        /// <summary>World space (does not move).</summary>
        World = 0,
        /// <summary>The avatar root (moves with locomotion).</summary>
        AvatarRoot = 1,
        /// <summary>The kinematic parent bone of the chain root.</summary>
        Parent = 2
    }

    /// <summary>A rigid pose (position + rotation) without scale.</summary>
    internal struct SimPose
    {
        public Vector3 position;
        public Quaternion rotation;
        public SimPose(Vector3 position, Quaternion rotation) { this.position = position; this.rotation = rotation; }
        public static SimPose Identity => new SimPose(Vector3.zero, Quaternion.identity);
        public Vector3 TransformPoint(Vector3 local) => position + rotation * local;
        public Vector3 InverseTransformPoint(Vector3 world) => Quaternion.Inverse(rotation) * (world - position);
        public static SimPose operator *(SimPose a, SimPose b) =>
            new SimPose(a.position + a.rotation * b.position, a.rotation * b.rotation);
    }

    /// <summary>
    /// Kinematic input for one simulation run. Frame 0 is the rest pose: the avatar root and the
    /// parent rotation are identity there, so rest world positions can be used directly.
    /// </summary>
    internal sealed class SimMotion
    {
        public float deltaTime = 1f / 60f;
        /// <summary>Optional per-frame delta time (e.g. a single 100 ms frame hitch); null uses deltaTime.</summary>
        public float[] frameDeltaTimes;
        /// <summary>Avatar root pose per frame.</summary>
        public SimPose[] avatarRoot;
        /// <summary>Parent bone pose relative to its rest pose, expressed as a rotation about the
        /// parent pivot (parentPivot, avatar-root space) per frame.</summary>
        public Quaternion[] parentLocalRotation;
        /// <summary>Pivot of the parent bone in avatar-root space (rest).</summary>
        public Vector3 parentPivot;
        /// <summary>Optional translation of the parent bone in avatar-root space per frame (hips
        /// translation with the avatar root fixed). Null means none.</summary>
        public Vector3[] parentLocalOffset;

        public int FrameCount => avatarRoot?.Length ?? 0;

        public float DeltaTimeAt(int frame) =>
            frameDeltaTimes != null && frame >= 0 && frame < frameDeltaTimes.Length ? frameDeltaTimes[frame] : deltaTime;

        public SimPose Root(int frame) => avatarRoot[frame];

        public SimPose Parent(int frame)
        {
            var root = avatarRoot[frame];
            var local = parentLocalRotation != null ? parentLocalRotation[frame] : Quaternion.identity;
            // rotate about the pivot: p' = pivot + R (p - pivot)
            var offset = parentLocalOffset != null ? parentLocalOffset[frame] : Vector3.zero;
            var pose = new SimPose(offset + parentPivot - local * parentPivot, local);
            return root * pose;
        }

        public SimPose FramePose(SimFrame frame, int index)
        {
            switch (frame)
            {
                case SimFrame.AvatarRoot: return Root(index);
                case SimFrame.Parent: return Parent(index);
                default: return SimPose.Identity;
            }
        }

        public static SimMotion Static(int frames, Vector3 pivot)
        {
            var m = new SimMotion { avatarRoot = new SimPose[frames], parentLocalRotation = new Quaternion[frames], parentPivot = pivot };
            for (int i = 0; i < frames; i++) { m.avatarRoot[i] = SimPose.Identity; m.parentLocalRotation[i] = Quaternion.identity; }
            return m;
        }
    }

    /// <summary>A sphere collider attached to a kinematic frame (center given in rest world space).</summary>
    internal struct SimSphere
    {
        public SimFrame frame;
        public Vector3 restCenter;
        public float radius;
        public SimSphere(SimFrame frame, Vector3 restCenter, float radius) { this.frame = frame; this.restCenter = restCenter; this.radius = radius; }
    }

    /// <summary>
    /// Rest geometry of one linear chain in rest world space (after VRM0 normalisation every rest
    /// rotation is identity, so directions are world directions). Joint i rotates about
    /// <c>joints[i]</c>; its tail is <c>joints[i+1]</c>, or for the last joint the explicit
    /// <see cref="leafTail"/> (UniVRM's 7 cm rule when no child exists).
    /// </summary>
    internal sealed class SimChain
    {
        public Vector3[] joints;
        public Vector3 leafTail;
        /// <summary>Rest world position of the kinematic parent of joints[0].</summary>
        public Vector3 parentPosition;

        public int Count => joints?.Length ?? 0;

        public Vector3 Tail(int i) => i + 1 < joints.Length ? joints[i + 1] : leafTail;

        public float SegmentLength(int i) => Vector3.Distance(joints[i], Tail(i));

        public float TotalLength
        {
            get { float s = 0; for (int i = 0; i < Count; i++) s += SegmentLength(i); return s; }
        }

        /// <summary>UniVRM's implicit tail for a joint without children: 0.07 m along the parent→joint direction.</summary>
        public static Vector3 UniVrmImplicitTail(Vector3 parent, Vector3 joint)
        {
            var delta = joint - parent;
            if (delta.sqrMagnitude < 1e-12f) delta = Vector3.up;
            return joint + delta.normalized * 0.07f;
        }

        /// <summary>Builds a chain whose last point is the tail of the previous joint (VRM1 style).</summary>
        public static SimChain FromPoints(Vector3 parent, IList<Vector3> points)
        {
            if (points == null || points.Count < 2) throw new ArgumentException("a chain needs a head and a tail", nameof(points));
            var array = new Vector3[points.Count - 1];
            for (int i = 0; i < array.Length; i++) array[i] = points[i];
            return new SimChain { joints = array, parentPosition = parent, leafTail = points[points.Count - 1] };
        }
    }

    /// <summary>Recorded tail positions [frame][joint] in world space.</summary>
    internal sealed class SimTrajectory
    {
        public Vector3[][] tails;
        public int Frames => tails?.Length ?? 0;
        public int Joints => tails != null && tails.Length > 0 ? tails[0].Length : 0;
    }

    /// <summary>VRM 0.x VRMSpringBone parameters for one chain.</summary>
    internal struct Vrm0SpringParams
    {
        public float stiffness;
        public float drag;
        public float gravityPower;
        public Vector3 gravityDir;
        public float hitRadius;
        public SimFrame center;

        public override string ToString() =>
            $"k={stiffness:0.####} d={drag:0.####} G={gravityPower:0.####} r={hitRadius:0.####} center={center}";
    }

    /// <summary>
    /// Transform-free re-implementation of UniVRM 0.x <c>SpringBoneSystem.UpdateProcess</c> for a
    /// single linear chain: Verlet step, length normalisation, sphere push-out (each followed by
    /// re-normalisation), then the rotation update. Joints are processed parent first, so a
    /// child's head uses the parent's rotation updated in the same frame, exactly like UniVRM.
    /// </summary>
    internal static class Vrm0SpringSimulator
    {
        internal delegate void FrameVisitor(int frame, SimPose parentPose, Vector3[] tails);

        private static Quaternion FromToRotationFast(Vector3 fromUnit, Vector3 to, float toInvLength)
        {
            var from = fromUnit;
            var toUnit = to * toInvLength;
            float dot = Mathf.Clamp(Vector3.Dot(from, toUnit), -1f, 1f);
            if (dot >= 0.999999f) return Quaternion.identity;
            if (dot <= -0.999999f)
            {
                var ortho = Mathf.Abs(from.x) < 0.9f ? Vector3.right : Vector3.up;
                var axis = Vector3.Cross(from, ortho).normalized;
                return new Quaternion(axis.x, axis.y, axis.z, 0f);
            }
            var cross = Vector3.Cross(from, toUnit);
            return new Quaternion(cross.x, cross.y, cross.z, 1f + dot).normalized;
        }

        internal sealed class FrameBuffers
        {
            public Vector3[] axis, restOffset, current, previous, head, tails, colliderWorld;
            public float[] length;
            public Quaternion[] rotation;
        }

        /// <summary>SPR-STILL2 selection evaluator: the same update as <see cref="Run"/> without per-frame
        /// allocations; the visitor sees the scratch tail array (valid only during the call).</summary>
        internal static void ForEachFrame(SimChain chain, SimMotion motion, Vrm0SpringParams p,
            IList<SimSphere> colliders, IList<Vector3> initialTails, FrameVisitor visit)
        {
            ForEachFrame(chain, motion, p, colliders, initialTails, new FrameBuffers(), visit);
        }

        internal static void ForEachFrame(SimChain chain, SimMotion motion, Vrm0SpringParams p,
            IList<SimSphere> colliders, IList<Vector3> initialTails, FrameBuffers buffers, FrameVisitor visit)
        {
            if (chain == null || chain.Count == 0) throw new ArgumentException("empty chain", nameof(chain));
            int n = chain.Count;
            int frames = motion.FrameCount;
            int colliderCount = colliders != null ? colliders.Count : 0;
            if (buffers.axis == null || buffers.axis.Length < n)
            {
                buffers.axis = new Vector3[n]; buffers.restOffset = new Vector3[n];
                buffers.current = new Vector3[n]; buffers.previous = new Vector3[n];
                buffers.head = new Vector3[n]; buffers.tails = new Vector3[n];
                buffers.rotation = new Quaternion[n]; buffers.length = new float[n];
            }
            if (buffers.colliderWorld == null || buffers.colliderWorld.Length < colliderCount)
                buffers.colliderWorld = new Vector3[Mathf.Max(1, colliderCount)];
            var axis = buffers.axis;
            var length = buffers.length;
            var restOffset = buffers.restOffset;
            for (int i = 0; i < n; i++)
            {
                var c = chain.Tail(i) - chain.joints[i];
                length[i] = c.magnitude;
                axis[i] = length[i] > 1e-9f ? c / length[i] : Vector3.up;
                restOffset[i] = i > 0 ? chain.joints[i] - chain.joints[i - 1] : Vector3.zero;
            }
            var rotation = buffers.rotation;
            var current = buffers.current;
            var previous = buffers.previous;
            var startCenter = motion.FramePose(p.center, 0);
            for (int i = 0; i < n; i++)
            {
                rotation[i] = Quaternion.identity;
                current[i] = startCenter.InverseTransformPoint(initialTails != null ? initialTails[i] : chain.Tail(i));
                previous[i] = current[i];
            }
            var head = buffers.head;
            var tails = buffers.tails;
            var colliderWorld = buffers.colliderWorld;
            var gravity = p.gravityDir.sqrMagnitude > 1e-12f ? p.gravityDir.normalized : Vector3.down;
            for (int f = 0; f < frames; f++)
            {
                float dt = motion.DeltaTimeAt(f);
                var parentPose = motion.Parent(f);
                var centerPose = motion.FramePose(p.center, f);
                if (colliderCount > 0)
                    for (int c = 0; c < colliderCount; c++)
                        colliderWorld[c] = motion.FramePose(colliders[c].frame, f).TransformPoint(colliders[c].restCenter);
                for (int i = 0; i < n; i++)
                {
                    Quaternion parentRotation = i == 0 ? parentPose.rotation : rotation[i - 1];
                    head[i] = i == 0 ? parentPose.TransformPoint(chain.joints[0]) : head[i - 1] + rotation[i - 1] * restOffset[i];
                    Vector3 cur = centerPose.TransformPoint(current[i]);
                    Vector3 prev = centerPose.TransformPoint(previous[i]);
                    Vector3 next = cur + (cur - prev) * (1f - p.drag)
                                   + parentRotation * axis[i] * (p.stiffness * dt)
                                   + gravity * (p.gravityPower * dt);
                    next = head[i] + (next - head[i]).normalized * length[i];
                    if (colliderCount > 0)
                        for (int c = 0; c < colliderCount; c++)
                        {
                            float r = p.hitRadius + colliders[c].radius;
                            if ((next - colliderWorld[c]).sqrMagnitude <= r * r)
                            {
                                var normal = (next - colliderWorld[c]).normalized;
                                var pushed = colliderWorld[c] + normal * r;
                                next = head[i] + (pushed - head[i]).normalized * length[i];
                            }
                        }
                    previous[i] = centerPose.InverseTransformPoint(cur);
                    current[i] = centerPose.InverseTransformPoint(next);
                    float invLength = length[i] > 1e-9f ? 1f / length[i] : 0f;
                    rotation[i] = FromToRotationFast(parentRotation * axis[i], next - head[i], invLength) * parentRotation;
                }
                for (int i = 0; i < n; i++) tails[i] = head[i] + rotation[i] * (axis[i] * length[i]);
                visit(f, parentPose, tails);
            }
        }

        internal static SimTrajectory Run(SimChain chain, SimMotion motion, Vrm0SpringParams p,
            IList<SimSphere> colliders = null, IList<Vector3> initialTails = null)
        {
            if (chain == null || chain.Count == 0) throw new ArgumentException("empty chain", nameof(chain));
            int n = chain.Count;
            int frames = motion.FrameCount;
            var axis = new Vector3[n];
            var length = new float[n];
            var restOffset = new Vector3[n]; // head of joint i relative to head of joint i-1 (i>0)
            for (int i = 0; i < n; i++)
            {
                var c = chain.Tail(i) - chain.joints[i];
                length[i] = c.magnitude;
                axis[i] = length[i] > 1e-9f ? c / length[i] : Vector3.up;
                if (i > 0) restOffset[i] = chain.joints[i] - chain.joints[i - 1];
            }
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

            var trajectory = new SimTrajectory { tails = new Vector3[frames][] };
            var head = new Vector3[n];
            var colliderWorld = colliders != null ? new Vector3[colliders.Count] : null;
            var gravity = p.gravityDir.sqrMagnitude > 1e-12f ? p.gravityDir.normalized : Vector3.down;
            for (int f = 0; f < frames; f++)
            {
                float dt = motion.DeltaTimeAt(f);
                var parentPose = motion.Parent(f);
                var centerPose = motion.FramePose(p.center, f);
                if (colliders != null)
                    for (int c = 0; c < colliders.Count; c++)
                        colliderWorld[c] = motion.FramePose(colliders[c].frame, f).TransformPoint(colliders[c].restCenter);
                for (int i = 0; i < n; i++)
                {
                    Quaternion parentRotation = i == 0 ? parentPose.rotation : rotation[i - 1];
                    head[i] = i == 0 ? parentPose.TransformPoint(chain.joints[0]) : head[i - 1] + rotation[i - 1] * restOffset[i];
                    Vector3 cur = centerPose.TransformPoint(current[i]);
                    Vector3 prev = centerPose.TransformPoint(previous[i]);
                    Vector3 next = cur + (cur - prev) * (1f - p.drag)
                                   + parentRotation * axis[i] * (p.stiffness * dt)
                                   + gravity * (p.gravityPower * dt);
                    next = head[i] + (next - head[i]).normalized * length[i];
                    if (colliders != null)
                        for (int c = 0; c < colliders.Count; c++)
                        {
                            float r = p.hitRadius + colliders[c].radius;
                            if ((next - colliderWorld[c]).sqrMagnitude <= r * r)
                            {
                                var normal = (next - colliderWorld[c]).normalized;
                                var pushed = colliderWorld[c] + normal * r;
                                next = head[i] + (pushed - head[i]).normalized * length[i];
                            }
                        }
                    previous[i] = centerPose.InverseTransformPoint(cur);
                    current[i] = centerPose.InverseTransformPoint(next);
                    rotation[i] = Quaternion.FromToRotation(parentRotation * axis[i], next - head[i]) * parentRotation;
                }
                var record = new Vector3[n];
                for (int i = 0; i < n; i++) record[i] = head[i] + rotation[i] * (axis[i] * length[i]);
                trajectory.tails[f] = record;
            }
            return trajectory;
        }
    }
}
