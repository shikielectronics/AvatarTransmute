using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using VrmSpring = AvatarTransmute.Vrm;

namespace AvatarTransmute
{
    internal enum SpringPreviewColliderShape
    {
        Sphere,
        Capsule,
        Plane
    }

    internal struct ResolvedSpringCollider
    {
        internal SpringPreviewColliderShape Shape;
        internal bool Inside;
        internal bool Valid;
        internal Vector3 WorldOrigin;
        internal Vector3 WorldEnd;
        internal Vector3 WorldAxis;
        internal float AxisLengthSqr;
        internal Vector3 WorldNormal;
        internal float WorldRadius;

        internal bool TryResolve(Vector3 head, Vector3 tail, float hitRadius,
            bool projectHeadForExteriorCapsule, out Vector3 resolved)
        {
            resolved = tail;
            if (!Valid) return false;
            float margin = hitRadius > 0f ? hitRadius : 0f;
            if (Shape == SpringPreviewColliderShape.Plane)
            {
                float distance = Vector3.Dot(tail - WorldOrigin, WorldNormal);
                float target = Inside ? -margin : margin;
                if ((Inside && distance <= target) || (!Inside && distance >= target)) return false;
                resolved = tail + WorldNormal * (target - distance);
                return true;
            }

            Vector3 closest = WorldOrigin;
            if (Shape == SpringPreviewColliderShape.Capsule && AxisLengthSqr > 1e-10f)
            {
                Vector3 query = (!Inside && projectHeadForExteriorCapsule) ? head : tail;
                float t = Mathf.Clamp01(Vector3.Dot(query - WorldOrigin, WorldAxis) / AxisLengthSqr);
                closest = WorldOrigin + WorldAxis * t;
            }

            Vector3 delta = tail - closest;
            float distSqr = delta.sqrMagnitude;
            float targetDistance = Inside ? Mathf.Max(0f, WorldRadius - margin) : WorldRadius + margin;
            float targetSqr = targetDistance * targetDistance;
            if (Inside ? distSqr <= targetSqr : distSqr >= targetSqr) return false;

            float distanceToShape = Mathf.Sqrt(distSqr);
            Vector3 direction = distanceToShape > 1e-6f ? delta / distanceToShape : Vector3.up;
            resolved = closest + direction * targetDistance;
            return true;
        }
    }

    internal sealed class SpringPreviewCollider
    {
        internal SpringPreviewColliderShape Shape { get; }
        internal Transform Anchor { get; }
        internal Vector3 LocalOrigin { get; }
        internal Vector3 LocalEnd { get; }
        internal float LocalRadius { get; }
        internal bool Inside { get; }
        internal bool ScaleRadiusWithAnchor { get; }
        internal string Name { get; }

        internal SpringPreviewCollider(SpringPreviewColliderShape shape, Transform anchor,
            Vector3 localOrigin, Vector3 localEnd, float localRadius, bool inside,
            bool scaleRadiusWithAnchor, string name)
        {
            Shape = shape;
            Anchor = anchor;
            LocalOrigin = localOrigin;
            LocalEnd = localEnd;
            LocalRadius = Mathf.Max(0f, localRadius);
            Inside = inside;
            ScaleRadiusWithAnchor = scaleRadiusWithAnchor;
            Name = name;
        }

        internal static SpringPreviewCollider Sphere(Transform anchor, Vector3 offset, float radius,
            bool inside = false, bool scaleRadius = true, string name = null) =>
            new SpringPreviewCollider(SpringPreviewColliderShape.Sphere, anchor, offset, Vector3.zero,
                radius, inside, scaleRadius, name);

        internal static SpringPreviewCollider Capsule(Transform anchor, Vector3 start, Vector3 end,
            float radius, bool inside = false, bool scaleRadius = true, string name = null) =>
            new SpringPreviewCollider(SpringPreviewColliderShape.Capsule, anchor, start, end,
                radius, inside, scaleRadius, name);

        internal static SpringPreviewCollider Plane(Transform anchor, Vector3 offset, Vector3 normal,
            bool inside = false, string name = null) =>
            new SpringPreviewCollider(SpringPreviewColliderShape.Plane, anchor, offset, normal,
                0f, inside, false, name);

        internal ResolvedSpringCollider ResolveWorld()
        {
            if (!Anchor) return default;
            var result = new ResolvedSpringCollider
            {
                Shape = Shape,
                Inside = Inside,
                WorldOrigin = Anchor.TransformPoint(LocalOrigin)
            };
            if (Shape == SpringPreviewColliderShape.Plane)
            {
                // Match UniVRM 1.0 ExtendedSpringCollider.PlaneNormal (linear part including scale).
                Vector3 normal = Anchor.TransformVector(LocalEnd);
                if (normal.sqrMagnitude < 1e-10f) return default;
                result.WorldNormal = normal.normalized;
                result.Valid = true;
                return result;
            }

            float scale = ScaleRadiusWithAnchor ? MaxAbsScale(Anchor) : 1f;
            if (!SpringPreviewChain.IsFinite(scale) || scale <= 0f) scale = 1f;
            result.WorldRadius = LocalRadius * scale;
            if (Shape == SpringPreviewColliderShape.Capsule)
            {
                result.WorldEnd = Anchor.TransformPoint(LocalEnd);
                result.WorldAxis = result.WorldEnd - result.WorldOrigin;
                result.AxisLengthSqr = result.WorldAxis.sqrMagnitude;
            }
            result.Valid = true;
            return result;
        }

        internal bool TryResolve(Vector3 point, float hitRadius, out Vector3 resolved) =>
            ResolveWorld().TryResolve(point, point, hitRadius, false, out resolved);

        private static float MaxAbsScale(Transform transform)
        {
            var scale = transform.lossyScale;
            return Mathf.Max(Mathf.Abs(scale.x), Mathf.Max(Mathf.Abs(scale.y), Mathf.Abs(scale.z)));
        }
    }

    internal sealed class SpringPreviewJoint
    {
        internal readonly Transform Transform;
        internal readonly Transform ParentTransform;
        internal readonly Transform ChildTransform;
        internal readonly Quaternion InitialLocalRotation;
        internal readonly Vector3 InitialLocalPosition;
        internal readonly Vector3 LocalBoneAxis;
        internal readonly float BoneLength;
        internal readonly float InitialScalingFactor;
        internal readonly float UnscaledBoneLength;
        internal float Radius { get; set; }

        internal Vector3 CurrentTail;
        internal Vector3 PrevTail;
        internal Vector3 PendingImpulse;

        internal bool HasPerJointParams;
        internal float Stiffness;
        internal float DragForce;
        internal float GravityPower;
        internal Vector3 GravityDir = Vector3.down;
        internal VrmSpring.SpringPreviewLimitType LimitType;
        internal float LimitAngleRad;
        internal float LimitYawRad;
        internal Quaternion LocalLimitRotation = Quaternion.identity;
        internal Quaternion LimitLocalRotation = Quaternion.identity;

        internal SpringPreviewJoint(Transform transform, Transform childTransform, Vector3 localBoneAxis, float boneLength,
            float radius = 0.01f, Transform center = null)
        {
            Transform = transform;
            ParentTransform = transform ? transform.parent : null;
            ChildTransform = childTransform;
            InitialLocalRotation = transform.localRotation;
            InitialLocalPosition = transform.localPosition;
            LocalBoneAxis = localBoneAxis.sqrMagnitude > 1e-8f ? localBoneAxis.normalized : Vector3.down;
            BoneLength = Mathf.Max(boneLength, 1e-4f);
            float scale = transform ? MaxAbsScale(transform.lossyScale) : 1f;
            InitialScalingFactor = (float.IsNaN(scale) || float.IsInfinity(scale) || scale <= 1e-6f) ? 1f : scale;
            UnscaledBoneLength = BoneLength / InitialScalingFactor;
            Radius = Mathf.Max(0f, radius);
            ResetTailToCurrentWorldPose(center);
        }

        internal static float MaxAbsScale(Vector3 lossyScale) =>
            Mathf.Max(Mathf.Abs(lossyScale.x), Mathf.Max(Mathf.Abs(lossyScale.y), Mathf.Abs(lossyScale.z)));

        internal void ResetTailToCurrentWorldPose(Transform center = null)
        {
            if (!Transform)
            {
                CurrentTail = Vector3.zero;
                PrevTail = Vector3.zero;
                PendingImpulse = Vector3.zero;
                return;
            }

            Vector3 tail = ComputeWorldRestTail();
            if (center) tail = center.InverseTransformPoint(tail);
            CurrentTail = tail;
            PrevTail = tail;
            PendingImpulse = Vector3.zero;
        }

        internal Vector3 ComputeWorldRestDirection()
        {
            if (!Transform) return Vector3.down;
            Quaternion parentWorldRot = Transform.parent ? Transform.parent.rotation : Quaternion.identity;
            Quaternion restWorldRot = parentWorldRot * InitialLocalRotation;
            Vector3 dir = restWorldRot * LocalBoneAxis;
            return dir.sqrMagnitude > 1e-8f ? dir.normalized : Vector3.down;
        }

        internal Vector3 ComputeWorldRestTail()
        {
            if (!Transform) return Vector3.zero;
            return Transform.position + ComputeWorldRestDirection() * BoneLength;
        }
    }

    internal sealed class SpringPreviewChain
    {
        private const float MaxSubStepDt = 1f / 60f;
        private const int MaxSubSteps = 2;

        private readonly List<SpringPreviewJoint> joints;
        private readonly List<SpringPreviewCollider> colliders = new List<SpringPreviewCollider>();
        private readonly int[] sharedColliderIndices;
        private readonly bool projectHeadForExteriorCapsule;
        private ResolvedSpringCollider[] localResolvedColliders;
        private float hitRadius = 0.01f;

        internal string Name { get; }
        internal Transform Root { get; }
        internal Transform Center { get; }
        internal bool IsVrm0 { get; }
        internal float Stiffness { get; set; }
        internal float Drag { get; set; }
        internal float GravityPower { get; set; }
        internal IReadOnlyList<SpringPreviewJoint> Joints => joints;
        internal int JointCount => joints.Count;
        internal int ColliderCount => colliders.Count;
        internal IReadOnlyList<SpringPreviewCollider> Colliders => colliders;

        internal SpringPreviewChain(
            VrmSpring.SpringPreviewChainData data,
            IReadOnlyList<SpringPreviewCollider> chainColliders,
            bool isVrm0,
            int[] sharedColliderIndices = null)
        {
            Name = data != null && !string.IsNullOrEmpty(data.Name) ? data.Name : "SpringChain";
            Center = data != null ? data.Center : null;
            IsVrm0 = isVrm0;
            this.sharedColliderIndices = sharedColliderIndices;
            projectHeadForExteriorCapsule = !isVrm0;
            joints = new List<SpringPreviewJoint>();
            if (chainColliders != null)
            {
                for (int i = 0; i < chainColliders.Count; i++)
                    if (chainColliders[i] != null && chainColliders[i].Anchor)
                        colliders.Add(chainColliders[i]);
            }

            if (data == null || data.Joints == null || data.Joints.Count < 2)
            {
                Root = null;
                return;
            }

            for (int i = 0; i < data.Joints.Count - 1; i++)
            {
                var currData = data.Joints[i];
                var nextData = data.Joints[i + 1];
                if (currData == null || !currData.Transform || nextData == null) continue;
                Transform current = currData.Transform;
                Transform child = !nextData.IsSyntheticTail ? nextData.Transform : null;
                Vector3 tailWorld;
                if (child)
                {
                    tailWorld = child.position;
                }
                else
                {
                    Vector3 offset = IsFinite(nextData.TailLocalOffset) ? nextData.TailLocalOffset : Vector3.down * 0.07f;
                    tailWorld = current.TransformPoint(offset);
                }

                Vector3 worldDelta = tailWorld - current.position;
                float length = worldDelta.magnitude;
                Vector3 localAxis;
                if (length < 1e-4f || !IsFinite(worldDelta))
                {
                    localAxis = Vector3.down;
                    length = 0.07f;
                }
                else
                {
                    localAxis = Quaternion.Inverse(current.rotation) * (worldDelta / length);
                }

                float radius = Mathf.Max(0f, SanitizeFloat(currData.HitRadius, 0.01f, 0f, 2f));
                Quaternion localLimitRot = IsFinite(currData.LocalLimitRotation)
                    ? NormalizeQuaternion(currData.LocalLimitRotation)
                    : Quaternion.identity;
                Quaternion axisRot = AxisRotation(localAxis);
                var joint = new SpringPreviewJoint(current, child, localAxis, length, radius, Center)
                {
                    HasPerJointParams = true,
                    Stiffness = SanitizeFloat(currData.Stiffness, 1f, 0f, 1000f),
                    DragForce = SanitizeFloat(currData.DragForce, 0.4f, 0f, 1f),
                    GravityPower = SanitizeFloat(currData.GravityPower, 0f, -100f, 100f),
                    GravityDir = IsFinite(currData.GravityDir) && currData.GravityDir.sqrMagnitude > 1e-8f
                        ? currData.GravityDir.normalized : Vector3.down,
                    LimitType = currData.LimitType,
                    LimitAngleRad = SanitizeFloat(currData.LimitAngleRad, 0f, 0f, Mathf.PI),
                    LimitYawRad = SanitizeFloat(currData.LimitYawRad, 0f, 0f, Mathf.PI),
                    LocalLimitRotation = localLimitRot,
                    LimitLocalRotation = NormalizeQuaternion(axisRot * localLimitRot)
                };
                if (Root == null) Root = current;
                joints.Add(joint);
            }

            if (joints.Count > 0)
            {
                Stiffness = joints[0].Stiffness;
                Drag = joints[0].DragForce;
                GravityPower = joints[0].GravityPower;
                hitRadius = joints[0].Radius;
            }
        }

        internal SpringPreviewChain(
            string name,
            IReadOnlyList<Transform> boneChain,
            float stiffness = 0.6f,
            float drag = 0.4f,
            float gravityPower = 0.15f,
            Vector3 endpointLocalOffset = default,
            float radius = 0.01f)
        {
            Name = string.IsNullOrEmpty(name) ? "SpringChain" : name;
            Stiffness = SanitizeFloat(stiffness, 0.6f, 0f, 10f);
            Drag = SanitizeFloat(drag, 0.4f, 0f, 1f);
            GravityPower = SanitizeFloat(gravityPower, 0.15f, -4f, 4f);
            hitRadius = Mathf.Max(0f, SanitizeFloat(radius, 0.01f, 0f, 1f));
            joints = new List<SpringPreviewJoint>();

            if (boneChain == null || boneChain.Count == 0)
            {
                Root = null;
                return;
            }

            Root = boneChain[0];
            for (int i = 0; i < boneChain.Count; i++)
            {
                Transform current = boneChain[i];
                if (!current) continue;

                Transform child = i + 1 < boneChain.Count ? boneChain[i + 1] : null;
                Vector3 localAxis;
                float length;

                if (child)
                {
                    Vector3 worldDelta = child.position - current.position;
                    length = worldDelta.magnitude;
                    if (length < 1e-4f)
                    {
                        localAxis = Vector3.down;
                        length = 0.05f;
                    }
                    else
                    {
                        Vector3 worldDir = worldDelta / length;
                        localAxis = Quaternion.Inverse(current.rotation) * worldDir;
                    }
                }
                else
                {
                    // Leaf joint: only create a simulated segment if we have an explicit endpoint offset
                    // or if this is a single-bone chain that needs a synthetic tail.
                    if (endpointLocalOffset.sqrMagnitude > 1e-8f && IsFinite(endpointLocalOffset))
                    {
                        Vector3 worldEndpoint = current.TransformPoint(endpointLocalOffset);
                        Vector3 worldDelta = worldEndpoint - current.position;
                        length = worldDelta.magnitude;
                        if (length < 1e-4f) continue;
                        localAxis = Quaternion.Inverse(current.rotation) * (worldDelta / length);
                    }
                    else if (joints.Count == 0)
                    {
                        Vector3 worldDir = current.parent && (current.position - current.parent.position).sqrMagnitude > 1e-8f
                            ? (current.position - current.parent.position).normalized
                            : Vector3.down;
                        localAxis = Quaternion.Inverse(current.rotation) * worldDir;
                        length = 0.08f;
                    }
                    else
                    {
                        continue;
                    }
                }

                joints.Add(new SpringPreviewJoint(current, child, localAxis, length, hitRadius));
            }
        }

        internal void SetColliders(IEnumerable<SpringPreviewCollider> source)
        {
            colliders.Clear();
            if (source != null)
                foreach (var collider in source)
                    if (collider != null && collider.Anchor) colliders.Add(collider);
        }

        internal void SetHitRadius(float radius)
        {
            hitRadius = Mathf.Max(0f, SanitizeFloat(radius, hitRadius, 0f, 1f));
            for (int i = 0; i < joints.Count; i++) joints[i].Radius = hitRadius;
        }

        internal void ResetPose()
        {
            for (int i = 0; i < joints.Count; i++)
            {
                SpringPreviewJoint joint = joints[i];
                if (!joint.Transform) continue;
                joint.Transform.localRotation = joint.InitialLocalRotation;
                joint.Transform.localPosition = joint.InitialLocalPosition;
            }

            for (int i = 0; i < joints.Count; i++)
            {
                joints[i].ResetTailToCurrentWorldPose(Center);
            }
        }

        internal void ApplyImpulse(Vector3 impulse)
        {
            if (!IsFinite(impulse) || impulse.sqrMagnitude < 1e-12f) return;
            for (int i = 0; i < joints.Count; i++)
            {
                joints[i].PendingImpulse += impulse;
            }
        }

        internal float MaxTailDeltaSqr()
        {
            float max = 0f;
            for (int i = 0; i < joints.Count; i++)
            {
                var j = joints[i];
                if (j.PendingImpulse.sqrMagnitude > 1e-12f) return float.MaxValue;
                float sqr = (j.CurrentTail - j.PrevTail).sqrMagnitude;
                if (sqr > max) max = sqr;
            }
            return max;
        }

        internal void RefreshLocalColliders()
        {
            if (sharedColliderIndices != null) return;
            int count = colliders.Count;
            if (count == 0)
            {
                localResolvedColliders = null;
                return;
            }
            if (localResolvedColliders == null || localResolvedColliders.Length != count)
                localResolvedColliders = new ResolvedSpringCollider[count];
            for (int i = 0; i < count; i++)
                localResolvedColliders[i] = colliders[i] != null ? colliders[i].ResolveWorld() : default;
        }

        internal void Step(float dt, Vector3 externalWind, Vector3 gravity, float stiffnessScale = 1f,
            float gravityScale = 1f, ResolvedSpringCollider[] sharedResolved = null)
        {
            if (joints.Count == 0 || !IsFinite(dt) || dt <= 0f) return;

            if (sharedColliderIndices == null && colliders.Count > 0 && localResolvedColliders == null)
                RefreshLocalColliders();

            Vector3 safeWind = IsFinite(externalWind) ? externalWind : Vector3.zero;
            Vector3 safeGravity = IsFinite(gravity) ? gravity : Vector3.zero;
            float clampedDt = Mathf.Min(dt, MaxSubStepDt * MaxSubSteps);
            int subSteps = Mathf.Clamp(Mathf.CeilToInt(clampedDt / MaxSubStepDt), 1, MaxSubSteps);
            float subDt = clampedDt / subSteps;

            float safeStiffnessScale = SanitizeFloat(stiffnessScale, 1f, 0f, 10f);
            float safeGravityScale = SanitizeFloat(gravityScale, 1f, 0f, 10f);
            float effStiffness = Mathf.Max(0f, Stiffness * safeStiffnessScale);
            float effDrag = Mathf.Clamp01(Drag);
            float effGravityPower = GravityPower * safeGravityScale;
            Vector3 externalForce = safeWind + safeGravity * effGravityPower;

            for (int s = 0; s < subSteps; s++)
            {
                StepOnce(subDt, effStiffness, effDrag, externalForce, safeWind, safeStiffnessScale,
                    safeGravityScale, sharedResolved);
            }
        }

        private void StepOnce(float dt, float stiffness, float drag, Vector3 externalForce,
            Vector3 externalWind, float stiffnessScale, float gravityScale,
            ResolvedSpringCollider[] sharedResolved)
        {
            bool hasCenter = Center != null;
            Matrix4x4 centerToWorld = hasCenter ? Center.localToWorldMatrix : default;
            Matrix4x4 worldToCenter = hasCenter ? Center.worldToLocalMatrix : default;
            bool hasColliders = (sharedColliderIndices != null && sharedColliderIndices.Length > 0 && sharedResolved != null) ||
                                (localResolvedColliders != null && localResolvedColliders.Length > 0);

            for (int i = 0; i < joints.Count; i++)
            {
                SpringPreviewJoint joint = joints[i];
                Transform tr = joint.Transform;
                if (!tr) continue;

                Transform parent = joint.ParentTransform;
                Quaternion parentWorldRot = parent ? parent.rotation : Quaternion.identity;
                Quaternion restWorldRot = parentWorldRot * joint.InitialLocalRotation;
                Vector3 headPos = tr.position;
                Vector3 restDir = (restWorldRot * joint.LocalBoneAxis).normalized;
                if (restDir.sqrMagnitude < 1e-8f || !IsFinite(restDir)) restDir = Vector3.down;

                float scalingFactor = joint.HasPerJointParams
                    ? SpringPreviewJoint.MaxAbsScale(tr.lossyScale)
                    : 1f;
                if (!IsFinite(scalingFactor) || scalingFactor <= 1e-6f) scalingFactor = 1f;
                float boneLength = joint.HasPerJointParams
                    ? Mathf.Max(joint.UnscaledBoneLength * scalingFactor, 1e-5f)
                    : joint.BoneLength;
                // Match UniVRM SpringBoneCollision.cs:46,117,143,190 (joint.radius is not multiplied by scalingFactor).
                float effectiveHitRadius = joint.Radius;

                Vector3 currentTailWorld = hasCenter ? centerToWorld.MultiplyPoint3x4(joint.CurrentTail) : joint.CurrentTail;
                Vector3 prevTailWorld = hasCenter ? centerToWorld.MultiplyPoint3x4(joint.PrevTail) : joint.PrevTail;
                if (!IsFinite(currentTailWorld) || !IsFinite(prevTailWorld))
                {
                    Vector3 resetTail = headPos + restDir * boneLength;
                    currentTailWorld = resetTail;
                    prevTailWorld = resetTail;
                }

                float jointDrag = joint.HasPerJointParams ? Mathf.Clamp01(joint.DragForce) : drag;
                float inertiaFactor = 1f - jointDrag;
                Vector3 inertia = (currentTailWorld - prevTailWorld) * inertiaFactor;

                Vector3 stiffnessForce;
                Vector3 jointExternalForce;
                if (joint.HasPerJointParams)
                {
                    // Match SpringResponseModel.StepVrm1 / StepVrm0 (UniVRM UpdateFastSpringBoneJob & SpringBoneSystem):
                    //   external = (gravityDir * gravityPower + externalForce) * dt
                    //   nextTail = currentTail + (currentTail - prevTail) * (1 - dragForce)
                    //              + boneAxis * stiffness * dt * scalingFactor
                    //              + external * scalingFactor
                    float jointStiffness = Mathf.Max(0f, joint.Stiffness * stiffnessScale);
                    float jointGravity = joint.GravityPower * gravityScale;
                    stiffnessForce = restDir * (jointStiffness * dt * scalingFactor);
                    jointExternalForce = (joint.GravityDir * jointGravity + externalWind) * (dt * scalingFactor);
                }
                else
                {
                    stiffnessForce = restDir * (stiffness * boneLength * dt);
                    jointExternalForce = externalForce * dt;
                }

                Vector3 impulse = IsFinite(joint.PendingImpulse) ? joint.PendingImpulse : Vector3.zero;
                joint.PendingImpulse = Vector3.zero;

                Vector3 nextTail = currentTailWorld + inertia + stiffnessForce + jointExternalForce + impulse;
                Vector3 delta = nextTail - headPos;
                float deltaSqr = delta.sqrMagnitude;
                // Length constraint normalization matches SpringResponseModel:
                //   VRM 1.0: math.normalizesafe (lengthSquared > 1.17549435e-38)
                //   VRM 0.x: Vector3.normalized (length > 1e-5 => lengthSquared > 1e-10)
                float minNormSqr = (joint.HasPerJointParams && !IsVrm0) ? 1.17549435e-38f : 1e-10f;
                if (!IsFinite(delta) || deltaSqr <= minNormSqr)
                {
                    nextTail = headPos + restDir * boneLength;
                }
                else
                {
                    nextTail = headPos + (delta / Mathf.Sqrt(deltaSqr)) * boneLength;
                }

                bool hasAngleLimit = joint.HasPerJointParams && joint.LimitType != VrmSpring.SpringPreviewLimitType.None;
                // Match UniVRM UpdateFastSpringBoneJob.cs:97-119:
                // 1) Apply angle limit after length constraint,
                // 2) For each collider hit, re-apply angle limit (and only exterior Sphere/Capsule re-project to boneLength).
                if (hasAngleLimit)
                    nextTail = ApplyAngleLimit(headPos, nextTail, restWorldRot, joint, boneLength);

                if (hasColliders)
                    nextTail = ResolveCollisions(headPos, nextTail, effectiveHitRadius, restDir, boneLength,
                        sharedResolved, hasAngleLimit, restWorldRot, joint);

                joint.PrevTail = hasCenter ? worldToCenter.MultiplyPoint3x4(currentTailWorld) : currentTailWorld;
                joint.CurrentTail = hasCenter ? worldToCenter.MultiplyPoint3x4(nextTail) : nextTail;

                Vector3 newDir = (nextTail - headPos) / boneLength;
                if (!IsFinite(newDir) || newDir.sqrMagnitude < 1e-8f) newDir = restDir;
                else newDir.Normalize();

                Quaternion aimDelta = Quaternion.FromToRotation(restDir, newDir);
                Quaternion targetWorldRot = aimDelta * restWorldRot;
                Quaternion targetLocalRot = Quaternion.Inverse(parentWorldRot) * targetWorldRot;

                if (IsFinite(targetLocalRot))
                {
                    tr.localRotation = NormalizeQuaternion(targetLocalRot);
                }
            }
        }

        private static Quaternion AxisRotation(Vector3 boneAxis)
        {
            Vector3 to = boneAxis.sqrMagnitude > 1e-8f ? boneAxis.normalized : Vector3.down;
            float dotPlusOne = to.y + 1f;
            if (dotPlusOne < 1e-8f)
                return new Quaternion(1f, 0f, 0f, 0f);
            return NormalizeQuaternion(new Quaternion(to.z, 0f, -to.x, dotPlusOne));
        }

        private static Vector3 ApplyAngleLimit(Vector3 head, Vector3 tail, Quaternion restWorldRot,
            SpringPreviewJoint joint, float boneLength)
        {
            Vector3 dir = tail - head;
            float lenSqr = dir.sqrMagnitude;
            if (lenSqr <= 1.17549435e-38f || !IsFinite(dir)) return tail;
            dir /= Mathf.Sqrt(lenSqr);

            // Match UniVRM Anglelimit.cs / AnglelimitCone.cs / AnglelimitHinge.cs / AnglelimitSpherical.cs:
            // angleSpaceToWorld = parentRotation * localRotation * axisRotation(boneAxis) * localLimitRotation.
            Quaternion limitWorldRot = restWorldRot * joint.LimitLocalRotation;
            Vector3 tailDir = Quaternion.Inverse(limitWorldRot) * dir;
            if (!IsFinite(tailDir)) return tail;

            if (joint.LimitType == VrmSpring.SpringPreviewLimitType.Cone)
            {
                float cosAngle = Mathf.Cos(Mathf.Clamp(joint.LimitAngleRad, 0f, Mathf.PI));
                if (tailDir.y >= cosAngle)
                    return head + (limitWorldRot * tailDir) * boneLength;

                float denom = 1f - tailDir.y * tailDir.y;
                if (denom > 1e-10f)
                {
                    float ratio = Mathf.Sqrt(Mathf.Max(0f, (1f - cosAngle * cosAngle) / denom));
                    tailDir.x *= ratio;
                    tailDir.z *= ratio;
                    tailDir.y = cosAngle;
                }
                else
                {
                    tailDir = new Vector3(0f, cosAngle, Mathf.Sqrt(Mathf.Max(0f, 1f - cosAngle * cosAngle)));
                }
                return head + (limitWorldRot * tailDir) * boneLength;
            }

            if (joint.LimitType == VrmSpring.SpringPreviewLimitType.Hinge)
            {
                // UniVRM AnglelimitHinge.cs: zero X (swings in Y-Z plane), normalize, then clamp Y >= cos(limitAngle).
                tailDir.x = 0f;
                float yzSqr = tailDir.y * tailDir.y + tailDir.z * tailDir.z;
                tailDir = yzSqr > 1.17549435e-38f ? tailDir / Mathf.Sqrt(yzSqr) : Vector3.up;

                float cosAngle = Mathf.Cos(Mathf.Clamp(joint.LimitAngleRad, 0f, Mathf.PI));
                if (tailDir.y < cosAngle)
                {
                    float denom = 1f - tailDir.y * tailDir.y;
                    if (denom > 1e-10f)
                    {
                        float ratio = Mathf.Sqrt(Mathf.Max(0f, (1f - cosAngle * cosAngle) / denom));
                        tailDir.z *= ratio;
                        tailDir.y = cosAngle;
                    }
                    else
                    {
                        tailDir = new Vector3(0f, cosAngle, Mathf.Sqrt(Mathf.Max(0f, 1f - cosAngle * cosAngle)));
                    }
                }
                return head + (limitWorldRot * tailDir) * boneLength;
            }

            if (joint.LimitType == VrmSpring.SpringPreviewLimitType.Spherical)
            {
                // UniVRM AnglelimitSpherical.cs: phi = atan2(z, y) [pitch], theta = asin(x) [yaw].
                float limitPhi = Mathf.Clamp(joint.LimitAngleRad, 0f, Mathf.PI);
                float limitTheta = Mathf.Clamp(joint.LimitYawRad, 0f, Mathf.PI * 0.5f);
                float phi = Mathf.Atan2(tailDir.z, tailDir.y);
                float theta = Mathf.Asin(Mathf.Clamp(tailDir.x, -1f, 1f));
                if (Mathf.Abs(phi) > limitPhi)
                    phi = limitPhi * Mathf.Sign(phi);
                if (Mathf.Abs(theta) > limitTheta)
                    theta = limitTheta * Mathf.Sign(theta);
                float cosTheta = Mathf.Cos(theta);
                Vector3 clampedLocal = new Vector3(
                    Mathf.Sin(theta),
                    cosTheta * Mathf.Cos(phi),
                    cosTheta * Mathf.Sin(phi));
                return head + (limitWorldRot * clampedLocal) * boneLength;
            }

            return tail;
        }

        private Vector3 ResolveCollisions(Vector3 head, Vector3 tail, float radius, Vector3 fallbackDirection,
            float length, ResolvedSpringCollider[] sharedResolved, bool hasAngleLimit,
            Quaternion restWorldRot, SpringPreviewJoint joint)
        {
            if (!IsFinite(head) || !IsFinite(tail)) return tail;
            // Match UniVRM UpdateFastSpringBoneJob.cs & SpringBoneCollision.cs:
            // - Test joint tail (t = 1.0) sequentially against each collider.
            // - Exterior Sphere/Capsule re-projects onto boneLength; Plane & Inside colliders do not.
            // - Re-apply angle limit immediately after each hit.
            if (sharedColliderIndices != null && sharedResolved != null)
            {
                for (int i = 0; i < sharedColliderIndices.Length; i++)
                {
                    int idx = sharedColliderIndices[i];
                    if (idx < 0 || idx >= sharedResolved.Length) continue;
                    ref readonly var col = ref sharedResolved[idx];
                    if (!col.TryResolve(head, tail, radius, projectHeadForExteriorCapsule, out var pushed))
                        continue;
                    if (!col.Inside && col.Shape != SpringPreviewColliderShape.Plane)
                    {
                        Vector3 next = pushed - head;
                        if (next.sqrMagnitude < 1e-10f || !IsFinite(next)) next = fallbackDirection;
                        tail = head + next.normalized * length;
                    }
                    else
                    {
                        tail = pushed;
                    }
                    if (hasAngleLimit)
                        tail = ApplyAngleLimit(head, tail, restWorldRot, joint, length);
                }
                return tail;
            }

            if (localResolvedColliders == null || localResolvedColliders.Length == 0) return tail;
            for (int i = 0; i < localResolvedColliders.Length; i++)
            {
                ref readonly var col = ref localResolvedColliders[i];
                if (!col.TryResolve(head, tail, radius, projectHeadForExteriorCapsule, out var pushed))
                    continue;
                if (!col.Inside && col.Shape != SpringPreviewColliderShape.Plane)
                {
                    Vector3 next = pushed - head;
                    if (next.sqrMagnitude < 1e-10f || !IsFinite(next)) next = fallbackDirection;
                    tail = head + next.normalized * length;
                }
                else
                {
                    tail = pushed;
                }
                if (hasAngleLimit)
                    tail = ApplyAngleLimit(head, tail, restWorldRot, joint, length);
            }
            return tail;
        }

        internal static bool IsFinite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);

        internal static bool IsFinite(Vector3 v) => IsFinite(v.x) && IsFinite(v.y) && IsFinite(v.z);

        internal static bool IsFinite(Quaternion q) =>
            IsFinite(q.x) && IsFinite(q.y) && IsFinite(q.z) && IsFinite(q.w);

        private static float SanitizeFloat(float value, float fallback, float min, float max) =>
            IsFinite(value) ? Mathf.Clamp(value, min, max) : fallback;

        private static Quaternion NormalizeQuaternion(Quaternion q)
        {
            float mag = Mathf.Sqrt(q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w);
            if (mag < 1e-6f || !IsFinite(mag)) return Quaternion.identity;
            float inv = 1f / mag;
            return new Quaternion(q.x * inv, q.y * inv, q.z * inv, q.w * inv);
        }
    }

    internal sealed class SpringPreviewSimulator
    {
        private const string PortableBoneFullName = "nadena.dev.ndmf.multiplatform.components.PortableDynamicBone";

        private static readonly string[] HeuristicKeywords =
        {
            "hair", "bang", "pony", "twin", "ahoge", "kami", "maegami",
            "ribbon", "skirt", "coat", "cape", "tail", "ear", "kemono",
            "sleeve", "tie", "scarf", "frill", "cloth", "breast", "bust"
        };

        private readonly List<SpringPreviewChain> chains = new List<SpringPreviewChain>();
        private SpringPreviewCollider[] sharedColliders = Array.Empty<SpringPreviewCollider>();
        private ResolvedSpringCollider[] resolvedSharedColliders = Array.Empty<ResolvedSpringCollider>();

        internal GameObject PreviewRoot { get; private set; }
        internal IReadOnlyList<SpringPreviewChain> Chains => chains;
        internal int ChainCount => chains.Count;
        internal int TotalJointCount => chains.Sum(c => c.JointCount);
        internal bool IsConvertedModel { get; private set; }
        internal bool IsVrm0 { get; private set; }
        internal float StiffnessScale { get; set; } = 1f;
        internal float GravityScale { get; set; } = 1f;

        internal int LoadFromModel(GameObject previewRoot, VrmSpring.SpringPreviewModel model)
        {
            ResetPose();
            chains.Clear();
            sharedColliders = Array.Empty<SpringPreviewCollider>();
            resolvedSharedColliders = Array.Empty<ResolvedSpringCollider>();
            PreviewRoot = previewRoot;
            IsConvertedModel = model != null;
            IsVrm0 = model != null && model.IsVrm0;
            if (!previewRoot || model == null || model.Chains == null || model.Chains.Count == 0)
                return 0;

            int colliderCount = model.Colliders != null ? model.Colliders.Count : 0;
            sharedColliders = colliderCount > 0
                ? new SpringPreviewCollider[colliderCount]
                : Array.Empty<SpringPreviewCollider>();
            resolvedSharedColliders = colliderCount > 0
                ? new ResolvedSpringCollider[colliderCount]
                : Array.Empty<ResolvedSpringCollider>();

            for (int i = 0; i < colliderCount; i++)
            {
                var c = model.Colliders[i];
                if (c == null || !c.Node) continue;
                bool scaleRadius = !c.Inside;
                switch (c.Shape)
                {
                    case VrmSpring.SpringPreviewColliderShape.Capsule:
                        sharedColliders[i] = SpringPreviewCollider.Capsule(c.Node, c.Offset, c.Tail,
                            c.Radius, c.Inside, scaleRadius, c.Node.name);
                        break;
                    case VrmSpring.SpringPreviewColliderShape.Plane:
                        sharedColliders[i] = SpringPreviewCollider.Plane(c.Node, c.Offset, c.Normal,
                            c.Inside, c.Node.name);
                        break;
                    default:
                        sharedColliders[i] = SpringPreviewCollider.Sphere(c.Node, c.Offset, c.Radius,
                            c.Inside, scaleRadius, c.Node.name);
                        break;
                }
            }

            for (int c = 0; c < model.Chains.Count; c++)
            {
                var chainData = model.Chains[c];
                if (chainData == null || chainData.Joints == null || chainData.Joints.Count < 2) continue;
                var chainColliders = new List<SpringPreviewCollider>();
                var chainIndices = new List<int>();
                if (chainData.ColliderGroupIndices != null && model.ColliderGroups != null)
                {
                    for (int g = 0; g < chainData.ColliderGroupIndices.Length; g++)
                    {
                        int groupIdx = chainData.ColliderGroupIndices[g];
                        if (groupIdx < 0 || groupIdx >= model.ColliderGroups.Count) continue;
                        var group = model.ColliderGroups[groupIdx];
                        if (group == null || group.ColliderIndices == null) continue;
                        for (int ci = 0; ci < group.ColliderIndices.Length; ci++)
                        {
                            int colIdx = group.ColliderIndices[ci];
                            if (colIdx < 0 || colIdx >= sharedColliders.Length) continue;
                            var col = sharedColliders[colIdx];
                            if (col != null)
                            {
                                chainColliders.Add(col);
                                chainIndices.Add(colIdx);
                            }
                        }
                    }
                }
                int[] indexArray = chainIndices.Count > 0 ? chainIndices.ToArray() : Array.Empty<int>();
                var chain = new SpringPreviewChain(chainData, chainColliders, model.IsVrm0, indexArray);
                if (chain.JointCount > 0) chains.Add(chain);
            }
            RefreshColliders();
            return chains.Count;
        }

        internal int DiscoverChains(
            GameObject previewRoot,
            IEnumerable<Transform> explicitRoots = null,
            bool allowHeuristicFallback = true,
            bool includeDisabledComponents = false)
        {
            var job = BeginDiscovery(previewRoot, explicitRoots, allowHeuristicFallback, includeDisabledComponents);
            while (!job.IsComplete) job.Step(NextPreviewWorkBudget.Unlimited);
            return chains.Count;
        }

        internal DiscoveryJob BeginDiscovery(
            GameObject previewRoot,
            IEnumerable<Transform> explicitRoots = null,
            bool allowHeuristicFallback = true,
            bool includeDisabledComponents = false)
        {
            chains.Clear();
            PreviewRoot = previewRoot;
            return new DiscoveryJob(this, previewRoot, explicitRoots, allowHeuristicFallback,
                includeDisabledComponents);
        }

        // Collision targets are read from the same source metadata that VRM conversion uses:
        // explicit VRC/Portable PhysBone collider references plus the configured additional
        // body capsules. A generic mesh-bound collision is deliberately not used.
        internal int ConfigureColliders(GameObject root, VrmExportOptions options)
        {
            var job = BeginColliderConfiguration(root, options);
            while (!job.IsComplete) job.Step(NextPreviewWorkBudget.Unlimited);
            return job.Configured;
        }

        internal ColliderJob BeginColliderConfiguration(GameObject root, VrmExportOptions options,
            bool useRootRelativeActivation = false) =>
            new ColliderJob(this, root, options, useRootRelativeActivation);

        private int ConfigureChainColliders(SpringPreviewChain chain, Component[] physBones, Animator animator,
            GameObject root, VrmExportOptions options, bool useRootRelativeActivation)
        {
            if (chain == null || !chain.Root || root == null) return 0;
            var colliders = new List<SpringPreviewCollider>();
            Component source = null;
            Transform chosenRoot = null;
            for (int p = 0; p < physBones.Length; p++)
            {
                var candidateRoot = TryReadTransform(physBones[p], "rootTransform") ??
                    TryReadTransform(physBones[p], "m_root") ?? physBones[p].transform;
                if (!candidateRoot || !(chain.Root == candidateRoot || chain.Root.IsChildOf(candidateRoot))) continue;
                if (source == null || HierarchyDepth(candidateRoot) > HierarchyDepth(chosenRoot))
                {
                    source = physBones[p];
                    chosenRoot = candidateRoot;
                }
            }
            var seenColliders = new HashSet<Component>();
            if (source)
            {
                chain.SetHitRadius(TryReadFloatAny(source, 0.01f, "radius", "m_radius", "m_baseRadius"));
                foreach (var component in TryReadComponentList(source, "colliders", "m_colliders"))
                    if (component && seenColliders.Add(component))
                        AddColliderComponent(colliders, component, root.transform, useRootRelativeActivation);
            }

            var bindings = options?.springCollisions;
            SpringCollisionBinding binding = null;
            Transform chosenBindingRoot = null;
            if (bindings != null)
                foreach (var candidate in bindings)
                {
                    if (candidate == null || string.IsNullOrEmpty(candidate.rootId)) continue;
                    var bindingRoot = AvatarIds.Resolve(root.transform, candidate.rootId);
                    if (!bindingRoot || !(chain.Root == bindingRoot || chain.Root.IsChildOf(bindingRoot))) continue;
                    if (binding == null || HierarchyDepth(bindingRoot) > HierarchyDepth(chosenBindingRoot))
                    {
                        binding = candidate;
                        chosenBindingRoot = bindingRoot;
                    }
                }
            if (binding != null)
            {
                foreach (string id in binding.colliderIds ?? new List<string>())
                {
                    var node = AvatarIds.Resolve(root.transform, id);
                    if (!node) continue;
                    foreach (var component in node.GetComponents<Component>()
                        .Where(c => c && (c.GetType().Name == "VRCPhysBoneCollider" ||
                            c.GetType().FullName == PhysicsSource.PortableCollider)))
                        if (seenColliders.Add(component))
                            AddColliderComponent(colliders, component, root.transform, useRootRelativeActivation);
                }
                if (options != null && options.enableAdditionalBodyColliders)
                    AddBodyColliders(colliders, animator, binding);
            }

            chain.SetColliders(colliders);
            return colliders.Count;
        }

        internal sealed class DiscoveryJob
        {
            private enum Phase
            {
                Start,
                ExplicitRoots,
                CollectComponents,
                CollectReflected,
                AddReflectedChains,
                CollectHeuristicCandidates,
                AddHeuristicRoots,
                Done
            }

            private readonly SpringPreviewSimulator owner;
            private readonly GameObject root;
            private readonly List<Transform> explicitSource;
            private readonly bool allowHeuristicFallback;
            private readonly bool includeDisabledComponents;
            private Phase phase;
            private Transform[] allTransforms;
            private Component[] components;
            private List<Transform> explicitRoots;
            private HashSet<Transform> nestedStop;
            private HashSet<Transform> humanoidBones;
            private HashSet<Transform> claimedTransforms;
            private List<ReflectedPhysBoneInfo> reflected;
            private List<Transform> heuristicCandidates;
            private HashSet<Transform> heuristicCandidateSet;
            private HashSet<Transform> heuristicIgnored;
            private int explicitIndex;
            private int componentIndex;
            private int reflectedIndex;
            private int transformIndex;
            private int heuristicIndex;

            internal DiscoveryJob(SpringPreviewSimulator owner, GameObject root,
                IEnumerable<Transform> explicitRoots, bool allowHeuristicFallback,
                bool includeDisabledComponents)
            {
                this.owner = owner;
                this.root = root;
                explicitSource = explicitRoots != null ? explicitRoots.ToList() : new List<Transform>();
                this.allowHeuristicFallback = allowHeuristicFallback;
                this.includeDisabledComponents = includeDisabledComponents;
                if (!root) phase = Phase.Done;
            }

            internal bool IsComplete => phase == Phase.Done;

            internal float Progress
            {
                get
                {
                    if (IsComplete) return 1f;
                    switch (phase)
                    {
                        case Phase.ExplicitRoots:
                            return explicitRoots == null || explicitRoots.Count == 0 ? 0.1f :
                                0.1f * explicitIndex / explicitRoots.Count;
                        case Phase.CollectComponents:
                        case Phase.CollectReflected:
                            return 0.15f + ((components == null || components.Length == 0) ? 0f :
                                0.25f * componentIndex / components.Length);
                        case Phase.AddReflectedChains:
                            return 0.4f + (reflected == null || reflected.Count == 0 ? 0f :
                                0.3f * reflectedIndex / reflected.Count);
                        case Phase.CollectHeuristicCandidates:
                            return 0.7f + (allTransforms == null || allTransforms.Length == 0 ? 0f :
                                0.15f * transformIndex / allTransforms.Length);
                        case Phase.AddHeuristicRoots:
                            return 0.85f + (heuristicCandidates == null || heuristicCandidates.Count == 0 ? 0f :
                                0.14f * heuristicIndex / heuristicCandidates.Count);
                        default:
                            return 0f;
                    }
                }
            }

            internal void Step(NextPreviewWorkBudget budget)
            {
                if (IsComplete) return;
                if (!root)
                {
                    phase = Phase.Done;
                    return;
                }
                var rootTransform = root.transform;
                switch (phase)
                {
                    case Phase.Start:
                        humanoidBones = CollectHumanoidBones(root);
                        claimedTransforms = new HashSet<Transform>();
                        explicitRoots = explicitSource
                            .Where(t => t && IsInHierarchy(t, rootTransform) && t != rootTransform)
                            .Distinct()
                            .ToList();
                        nestedStop = new HashSet<Transform>(explicitRoots);
                        explicitIndex = 0;
                        phase = Phase.ExplicitRoots;
                        break;
                    case Phase.ExplicitRoots:
                        while (explicitIndex < explicitRoots.Count && budget.HasTime)
                        {
                            var start = explicitRoots[explicitIndex++];
                            var ignored = new HashSet<Transform>();
                            foreach (var other in nestedStop)
                                if (other != start && other.IsChildOf(start)) ignored.Add(other);
                            owner.AddChainsFromRoot(start, start.name, 0.6f, 0.4f, 0.15f, Vector3.zero,
                                ignored, claimedTransforms);
                        }
                        if (explicitIndex >= explicitRoots.Count)
                        {
                            components = root.GetComponentsInChildren<Component>(true);
                            componentIndex = 0;
                            reflected = new List<ReflectedPhysBoneInfo>();
                            phase = Phase.CollectComponents;
                        }
                        break;
                    case Phase.CollectComponents:
                        while (componentIndex < components.Length && budget.HasTime)
                        {
                            var info = ReadReflectedPhysBone(components[componentIndex++], rootTransform,
                                includeDisabledComponents);
                            if (info != null) reflected.Add(info);
                        }
                        if (componentIndex >= components.Length)
                        {
                            reflectedIndex = 0;
                            phase = Phase.CollectReflected;
                        }
                        break;
                    case Phase.CollectReflected:
                        while (reflectedIndex < reflected.Count && budget.HasTime)
                        {
                            var source = reflected[reflectedIndex++];
                            var ignored = new HashSet<Transform>(source.Ignored);
                            foreach (var other in reflected)
                                if (other.Root && other.Root != source.Root && other.Root.IsChildOf(source.Root))
                                    ignored.Add(other.Root);
                            owner.AddChainsFromRoot(source.Root, source.Name, source.Stiffness, source.Drag,
                                source.GravityPower, source.EndpointLocalOffset, ignored, claimedTransforms);
                        }
                        if (reflectedIndex >= reflected.Count)
                        {
                            if (owner.chains.Count == 0 && allowHeuristicFallback)
                            {
                                allTransforms = rootTransform.GetComponentsInChildren<Transform>(true);
                                transformIndex = 0;
                                heuristicCandidates = new List<Transform>();
                                phase = Phase.CollectHeuristicCandidates;
                            }
                            else phase = Phase.Done;
                        }
                        break;
                    case Phase.CollectHeuristicCandidates:
                        while (transformIndex < allTransforms.Length && budget.HasTime)
                        {
                            var t = allTransforms[transformIndex++];
                            if (!t || t == rootTransform || !IsActiveRelativeToRoot(t, rootTransform)) continue;
                            if (humanoidBones.Contains(t) || claimedTransforms.Contains(t)) continue;
                            if (t.childCount == 0) continue;
                            if (!MatchesHeuristicName(t.name)) continue;
                            if (ContainsAnyHumanoidBone(t, humanoidBones)) continue;
                            heuristicCandidates.Add(t);
                        }
                        if (transformIndex >= allTransforms.Length)
                        {
                            heuristicCandidateSet = new HashSet<Transform>(heuristicCandidates);
                            heuristicIgnored = new HashSet<Transform>();
                            heuristicIndex = 0;
                            phase = Phase.AddHeuristicRoots;
                        }
                        break;
                    case Phase.AddHeuristicRoots:
                        while (heuristicIndex < heuristicCandidates.Count && budget.HasTime)
                        {
                            var candidate = heuristicCandidates[heuristicIndex++];
                            bool hasCandidateAncestor = false;
                            for (var parent = candidate.parent; parent && parent != rootTransform; parent = parent.parent)
                            {
                                if (!heuristicCandidateSet.Contains(parent)) continue;
                                hasCandidateAncestor = true;
                                break;
                            }
                            if (hasCandidateAncestor) continue;
                            owner.AddChainsFromRoot(candidate, candidate.name, 0.6f, 0.4f, 0.15f,
                                Vector3.zero, heuristicIgnored, claimedTransforms);
                        }
                        if (heuristicIndex >= heuristicCandidates.Count) phase = Phase.Done;
                        break;
                }
            }
        }

        internal sealed class ColliderJob
        {
            private readonly SpringPreviewSimulator owner;
            private readonly GameObject root;
            private readonly VrmExportOptions options;
            private readonly bool useRootRelativeActivation;
            private Component[] physBones;
            private Animator animator;
            private int chainIndex;
            private int phase;
            private bool complete;

            internal ColliderJob(SpringPreviewSimulator owner, GameObject root, VrmExportOptions options,
                bool useRootRelativeActivation)
            {
                this.owner = owner;
                this.root = root;
                this.options = options;
                this.useRootRelativeActivation = useRootRelativeActivation;
            }

            internal bool IsComplete => complete;
            internal int Configured { get; private set; }

            internal void Step(NextPreviewWorkBudget budget)
            {
                if (complete) return;
                if (phase == 0)
                {
                    if (!root || owner.chains.Count == 0)
                    {
                        complete = true;
                        return;
                    }
                    physBones = root.GetComponentsInChildren<Component>(true)
                        .Where(component => component && IsPhysBoneComponent(component)).ToArray();
                    animator = FindHumanoidAnimator(root);
                    phase = 1;
                }
                if (phase == 1)
                {
                    while (chainIndex < owner.chains.Count && budget.HasTime)
                    {
                        Configured += owner.ConfigureChainColliders(owner.chains[chainIndex++], physBones,
                            animator, root, options, useRootRelativeActivation);
                    }
                    if (chainIndex >= owner.chains.Count)
                    {
                        Configured += owner.AddImportedVrmColliders(root, options);
                        complete = true;
                    }
                }
            }
        }

        private static bool IsPhysBoneComponent(Component component)
        {
            if (!component) return false;
            return string.Equals(component.GetType().Name, "VRCPhysBone", StringComparison.Ordinal) ||
                   string.Equals(component.GetType().FullName, PortableBoneFullName, StringComparison.Ordinal);
        }

        private static Animator FindHumanoidAnimator(GameObject root) =>
            root ? root.GetComponentsInChildren<Animator>(true)
                .FirstOrDefault(animator => animator && animator.isHuman && animator.avatar && animator.avatar.isValid) : null;

        private static void AddColliderComponent(List<SpringPreviewCollider> target, Component component,
            Transform root, bool useRootRelativeActivation)
        {
            if (target == null || !component ||
                (component is Behaviour behaviour && !behaviour.enabled) ||
                !IsColliderActive(component, root, useRootRelativeActivation)) return;
            var parsed = ReadPhysBoneCollider(component);
            if (parsed != null) target.Add(parsed);
        }

        private static bool IsColliderActive(Component component, Transform root, bool useRootRelativeActivation)
        {
            if (!component) return false;
            if (!useRootRelativeActivation || !root || !IsInHierarchy(component.transform, root))
                return component.gameObject.activeInHierarchy;
            return IsActiveRelativeToRoot(component.transform, root);
        }

        private static SpringPreviewCollider ReadPhysBoneCollider(Component component)
        {
            if (!component) return null;
            object shapeValue = Unwrap(TryReadMember(component, "shapeType") ?? TryReadMember(component, "m_shapeType"));
            int shape = shapeValue is Enum shapeEnum ? Convert.ToInt32(shapeEnum) :
                shapeValue == null ? 0 : Convert.ToInt32(shapeValue);
            var anchor = TryReadTransform(component, "rootTransform") ??
                TryReadTransform(component, "m_root") ?? component.transform;
            Vector3 offset = TryReadVector3Any(component, Vector3.zero, "position", "m_position");
            float radius = Mathf.Max(0f, TryReadFloatAny(component, 0f, "radius", "m_radius"));
            float height = Mathf.Max(0f, TryReadFloatAny(component, 0f, "height", "m_height"));
            bool inside = TryReadBoolAny(component, false, "insideBounds", "m_insideBounds");
            object rotationValue = Unwrap(TryReadMember(component, "rotation") ?? TryReadMember(component, "m_rotation"));
            Quaternion orientation = rotationValue is Quaternion q ? q :
                rotationValue is Vector3 euler ? Quaternion.Euler(euler) : Quaternion.identity;
            Vector3 axis = orientation * Vector3.up;
            string name = component.name;
            switch (shape)
            {
                case 1:
                    float half = Mathf.Max(0f, height * 0.5f - radius);
                    return SpringPreviewCollider.Capsule(anchor, offset - axis * half, offset + axis * half,
                        radius, inside, true, name);
                case 2:
                    return SpringPreviewCollider.Plane(anchor, offset, axis, inside, name);
                default:
                    return SpringPreviewCollider.Sphere(anchor, offset, radius, inside, true, name);
            }
        }

        private static void AddBodyColliders(List<SpringPreviewCollider> target, Animator animator,
            SpringCollisionBinding binding)
        {
            if (!animator || !animator.avatar || !animator.avatar.isValid || !animator.isHuman) return;
            if (binding.legs)
                foreach (var pair in new[] { new[] { HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg },
                    new[] { HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftFoot },
                    new[] { HumanBodyBones.RightUpperLeg, HumanBodyBones.RightLowerLeg },
                    new[] { HumanBodyBones.RightLowerLeg, HumanBodyBones.RightFoot } })
                    AddCapsule(pair, binding.legRadius);
            if (binding.arms)
                foreach (var pair in new[] { new[] { HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm },
                    new[] { HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand },
                    new[] { HumanBodyBones.RightUpperArm, HumanBodyBones.RightLowerArm },
                    new[] { HumanBodyBones.RightLowerArm, HumanBodyBones.RightHand } })
                    AddCapsule(pair, binding.armRadius);
            if (binding.torso)
                AddCapsule(new[] { HumanBodyBones.Hips, HumanBodyBones.Chest }, binding.torsoRadius);

            void AddCapsule(HumanBodyBones[] pair, float radius)
            {
                var start = animator.GetBoneTransform(pair[0]);
                var end = animator.GetBoneTransform(pair[1]);
                if (!start || !end) return;
                float scale = Mathf.Max(Mathf.Abs(start.lossyScale.x),
                    Mathf.Max(Mathf.Abs(start.lossyScale.y), Mathf.Abs(start.lossyScale.z)));
                if (!SpringPreviewChain.IsFinite(scale) || scale <= 0f) scale = 1f;
                target.Add(SpringPreviewCollider.Capsule(start, Vector3.zero,
                    start.InverseTransformPoint(end.position), Mathf.Max(0f, radius) / scale,
                    false, true, start.name + "_Body"));
            }
        }

        private int AddImportedVrmColliders(GameObject root, VrmExportOptions options)
        {
            if (!root || chains.Count == 0) return 0;
            int added = 0;
            // UniVRM 0.x: VRMSpringBone -> ColliderGroups -> sphere colliders.
            foreach (var spring in root.GetComponentsInChildren<Component>(true)
                .Where(component => component && component.GetType().FullName == "VRM.VRMSpringBone"))
            {
                var roots = TryReadTransformList(spring, "RootBones");
                if (roots.Count == 0) continue;
                var parsed = ReadVrm0ColliderGroups(spring);
                if (parsed.Count == 0) continue;
                for (int i = 0; i < chains.Count; i++)
                {
                    var chain = chains[i];
                    if (!chain.Root) continue;
                    if (!roots.Any(rootBone => rootBone &&
                        (chain.Root == rootBone || chain.Root.IsChildOf(rootBone)))) continue;
                    chain.SetColliders(chain.Colliders.ToArray().Concat(parsed));
                    added += parsed.Count;
                }
            }

            foreach (var instance in root.GetComponentsInChildren<Component>(true)
                .Where(component => component && component.GetType().FullName == "UniVRM10.Vrm10Instance"))
            {
                var springBone = TryReadMember(instance, "SpringBone");
                var springs = TryReadObjectList(springBone, "Springs");
                foreach (var spring in springs)
                {
                    var joints = TryReadObjectList(spring, "Joints").OfType<Component>().Where(c => c).ToArray();
                    if (joints.Length == 0) continue;
                    var first = joints[0].transform;
                    var parsed = ReadVrm1ColliderGroups(spring);
                    if (parsed.Count == 0) continue;
                    for (int i = 0; i < chains.Count; i++)
                    {
                        var chain = chains[i];
                        if (!chain.Root) continue;
                        if (!(chain.Root == first || chain.Root.IsChildOf(first) ||
                              first.IsChildOf(chain.Root))) continue;
                        chain.SetColliders(chain.Colliders.ToArray().Concat(parsed));
                        added += parsed.Count;
                    }
                }
            }
            return added;
        }

        private static List<SpringPreviewCollider> ReadVrm0ColliderGroups(Component spring)
        {
            var result = new List<SpringPreviewCollider>();
            foreach (var group in TryReadComponentList(spring, "ColliderGroups"))
            {
                if (!group) continue;
                foreach (var item in TryReadObjectList(group, "Colliders"))
                {
                    if (!(item is Component collider)) continue;
                    var offset = TryReadVector3Any(collider, Vector3.zero, "Offset", "m_Offset");
                    float radius = Mathf.Max(0f, TryReadFloatAny(collider, 0f, "Radius", "m_Radius"));
                    result.Add(SpringPreviewCollider.Sphere(group.transform, offset, radius, false, true,
                        collider.name));
                }
            }
            return result;
        }

        private static List<SpringPreviewCollider> ReadVrm1ColliderGroups(object spring)
        {
            var result = new List<SpringPreviewCollider>();
            foreach (var group in TryReadObjectList(spring, "ColliderGroups"))
            {
                if (!(group is Component groupComponent)) continue;
                foreach (var item in TryReadObjectList(groupComponent, "Colliders"))
                {
                    if (!(item is Component collider)) continue;
                    string type = Convert.ToString(Unwrap(TryReadMember(collider, "ColliderType"))) ?? "Sphere";
                    var offset = TryReadVector3Any(collider, Vector3.zero, "Offset", "m_Offset");
                    var tail = TryReadVector3Any(collider, Vector3.zero, "TailOrNormal", "m_TailOrNormal");
                    float radius = Mathf.Max(0f, TryReadFloatAny(collider, 0f, "Radius", "m_Radius"));
                    bool inside = type.EndsWith("Inside", StringComparison.Ordinal);
                    if (type.StartsWith("Capsule", StringComparison.Ordinal))
                        result.Add(SpringPreviewCollider.Capsule(collider.transform, offset, tail, radius,
                            inside, !inside, collider.name));
                    else if (type.StartsWith("Plane", StringComparison.Ordinal))
                        result.Add(SpringPreviewCollider.Plane(collider.transform, offset, tail, inside,
                            collider.name));
                    else
                        result.Add(SpringPreviewCollider.Sphere(collider.transform, offset, radius,
                            inside, !inside, collider.name));
                }
            }
            return result;
        }

        private static object TryReadMemberAny(object target, params string[] names)
        {
            foreach (string name in names)
            {
                var value = TryReadMember(target, name);
                if (value != null) return Unwrap(value);
            }
            return null;
        }

        private static object Unwrap(object value)
        {
            if (value == null) return null;
            var wrapped = TryReadMember(value, "m_value");
            return wrapped ?? value;
        }

        private static float TryReadFloatAny(Component target, float fallback, params string[] names)
        {
            object value = TryReadMemberAny(target, names);
            if (value is float f && SpringPreviewChain.IsFinite(f)) return f;
            if (value is double d && !double.IsNaN(d) && !double.IsInfinity(d)) return (float)d;
            if (value is int i) return i;
            return fallback;
        }

        private static Vector3 TryReadVector3Any(Component target, Vector3 fallback, params string[] names)
        {
            object value = TryReadMemberAny(target, names);
            return value is Vector3 vector && SpringPreviewChain.IsFinite(vector) ? vector : fallback;
        }

        private static bool TryReadBoolAny(Component target, bool fallback, params string[] names)
        {
            object value = TryReadMemberAny(target, names);
            return value == null ? fallback : Convert.ToBoolean(value);
        }

        private static List<Component> TryReadComponentList(Component target, params string[] names)
        {
            var result = new List<Component>();
            object value = TryReadMemberAny(target, names);
            if (value is IEnumerable enumerable)
                foreach (var item in enumerable)
                    if (item is Component component) result.Add(component);
            return result;
        }

        private static List<object> TryReadObjectList(object target, string name)
        {
            var result = new List<object>();
            object value = Unwrap(TryReadMember(target, name));
            if (value is IEnumerable enumerable)
                foreach (var item in enumerable)
                    if (item != null) result.Add(item);
            return result;
        }

        internal void RefreshColliders()
        {
            for (int i = 0; i < sharedColliders.Length; i++)
                resolvedSharedColliders[i] = sharedColliders[i] != null ? sharedColliders[i].ResolveWorld() : default;
            for (int i = 0; i < chains.Count; i++)
                chains[i].RefreshLocalColliders();
        }

        internal void Step(float dt) => Step(dt, Vector3.zero, Vector3.down, true);

        internal void Step(float dt, Vector3 externalWind, Vector3 gravity) =>
            Step(dt, externalWind, gravity, true);

        internal void Step(float dt, Vector3 externalWind, Vector3 gravity, bool refreshColliders)
        {
            if (chains.Count == 0 || !SpringPreviewChain.IsFinite(dt) || dt <= 0f) return;
            if (refreshColliders) RefreshColliders();
            for (int i = 0; i < chains.Count; i++)
            {
                chains[i].Step(dt, externalWind, gravity, StiffnessScale, GravityScale, resolvedSharedColliders);
            }
        }

        internal void ApplyImpulse(Vector3 impulse)
        {
            if (!SpringPreviewChain.IsFinite(impulse)) return;
            for (int i = 0; i < chains.Count; i++)
            {
                chains[i].ApplyImpulse(impulse);
            }
        }

        internal void ApplyShake(float strength = 0.12f, float phaseRadians = 0f)
        {
            float safeStrength = SpringPreviewChain.IsFinite(strength) ? Mathf.Clamp(strength, 0f, 2f) : 0.12f;
            float angle = SpringPreviewChain.IsFinite(phaseRadians) ? phaseRadians : 0f;
            var impulse = new Vector3(
                Mathf.Cos(angle) * safeStrength,
                safeStrength * 0.25f,
                Mathf.Sin(angle) * safeStrength * 0.6f);
            ApplyImpulse(impulse);
        }

        internal void ResetPose()
        {
            for (int i = 0; i < chains.Count; i++)
            {
                chains[i].ResetPose();
            }
        }

        internal void Clear()
        {
            chains.Clear();
            sharedColliders = Array.Empty<SpringPreviewCollider>();
            resolvedSharedColliders = Array.Empty<ResolvedSpringCollider>();
            PreviewRoot = null;
        }

        private void AddChainsFromRoot(
            Transform start,
            string baseName,
            float stiffness,
            float drag,
            float gravityPower,
            Vector3 endpointLocalOffset,
            HashSet<Transform> ignored,
            HashSet<Transform> claimedTransforms)
        {
            if (!start || !PreviewRoot || !IsInHierarchy(start, PreviewRoot.transform)) return;
            if (claimedTransforms.Contains(start)) return;

            var splitChains = new List<List<Transform>>();
            SplitLinearChains(start, new List<Transform>(), splitChains, ignored);

            for (int i = 0; i < splitChains.Count; i++)
            {
                var boneList = splitChains[i];
                if (boneList.Count == 0) continue;

                // Avoid simulating the same joint twice across overlapping chains.
                var filtered = new List<Transform>(boneList.Count);
                for (int j = 0; j < boneList.Count; j++)
                {
                    if (j == 0 || !claimedTransforms.Contains(boneList[j]))
                        filtered.Add(boneList[j]);
                }

                if (filtered.Count == 0) continue;

                string chainName = splitChains.Count == 1 ? baseName : $"{baseName}_{i + 1}";
                var chain = new SpringPreviewChain(chainName, filtered, stiffness, drag, gravityPower, endpointLocalOffset);
                if (chain.JointCount > 0)
                {
                    chains.Add(chain);
                    for (int j = 0; j < chain.JointCount; j++)
                        claimedTransforms.Add(chain.Joints[j].Transform);
                }
            }
        }

        private static void SplitLinearChains(
            Transform node,
            List<Transform> prefix,
            List<List<Transform>> output,
            HashSet<Transform> ignored)
        {
            if (!node || !node.gameObject.activeSelf || ignored.Contains(node)) return;

            var activeChildren = new List<Transform>();
            for (int i = 0; i < node.childCount; i++)
            {
                Transform child = node.GetChild(i);
                if (child && child.gameObject.activeSelf && !ignored.Contains(child))
                    activeChildren.Add(child);
            }

            var current = new List<Transform>(prefix) { node };
            if (activeChildren.Count == 0)
            {
                output.Add(current);
                return;
            }

            if (activeChildren.Count == 1)
            {
                SplitLinearChains(activeChildren[0], current, output, ignored);
                return;
            }

            // Branching node: keep any linear prefix ending at this node, then start each child as its own chain
            // so sibling branches never overwrite the shared hub's localRotation.
            if (prefix.Count > 0)
            {
                output.Add(current);
            }
            for (int i = 0; i < activeChildren.Count; i++)
            {
                SplitLinearChains(activeChildren[i], new List<Transform>(), output, ignored);
            }
        }

        private void DiscoverHeuristicChains(
            Transform rootTransform,
            HashSet<Transform> humanoidBones,
            HashSet<Transform> claimedTransforms)
        {
            var candidates = new List<Transform>();
            foreach (Transform t in rootTransform.GetComponentsInChildren<Transform>(true))
            {
                if (!t || t == rootTransform || !IsActiveRelativeToRoot(t, rootTransform)) continue;
                if (humanoidBones.Contains(t) || claimedTransforms.Contains(t)) continue;
                if (t.childCount == 0) continue;
                if (!MatchesHeuristicName(t.name)) continue;
                if (ContainsAnyHumanoidBone(t, humanoidBones)) continue;
                candidates.Add(t);
            }

            // Keep only top-most matching roots so child bones aren't duplicated as separate roots.
            var candidateSet = new HashSet<Transform>(candidates);
            var ignored = new HashSet<Transform>();
            foreach (Transform candidate in candidates)
            {
                bool hasCandidateAncestor = false;
                for (Transform p = candidate.parent; p && p != rootTransform; p = p.parent)
                {
                    if (candidateSet.Contains(p))
                    {
                        hasCandidateAncestor = true;
                        break;
                    }
                }
                if (hasCandidateAncestor) continue;

                AddChainsFromRoot(candidate, candidate.name, 0.6f, 0.4f, 0.15f, Vector3.zero, ignored, claimedTransforms);
            }
        }

        private sealed class ReflectedPhysBoneInfo
        {
            internal string Name;
            internal Transform Root;
            internal float Stiffness;
            internal float Drag;
            internal float GravityPower;
            internal Vector3 EndpointLocalOffset;
            internal List<Transform> Ignored = new List<Transform>();
        }

        private static List<ReflectedPhysBoneInfo> DiscoverReflectedPhysBones(
            GameObject previewRoot,
            bool includeDisabledComponents)
        {
            var result = new List<ReflectedPhysBoneInfo>();
            Transform rootTransform = previewRoot.transform;

            foreach (Component comp in previewRoot.GetComponentsInChildren<Component>(true))
            {
                var info = ReadReflectedPhysBone(comp, rootTransform, includeDisabledComponents);
                if (info != null) result.Add(info);
            }

            return result;
        }

        private static ReflectedPhysBoneInfo ReadReflectedPhysBone(Component comp, Transform rootTransform,
            bool includeDisabledComponents)
        {
            if (!comp) return null;
            if (!includeDisabledComponents && comp is Behaviour behaviour && !behaviour.enabled) return null;

            Type type = comp.GetType();
            bool isVrcPhysBone = string.Equals(type.Name, "VRCPhysBone", StringComparison.Ordinal);
            bool isPortable = string.Equals(type.FullName, PortableBoneFullName, StringComparison.Ordinal);
            if (!isVrcPhysBone && !isPortable) return null;

            Transform targetRoot = TryReadTransform(comp, isPortable ? "m_root" : "rootTransform");
            if (!targetRoot) targetRoot = comp.transform;
            if (!IsInHierarchy(targetRoot, rootTransform)) return null;

            float pull = TryReadFloat(comp, "pull", 0.2f);
            float spring = TryReadFloat(comp, "spring", 0.2f);
            float gravity = TryReadFloat(comp, "gravity", 0.1f);
            Vector3 endpoint = TryReadVector3(comp, "endpointPosition", Vector3.zero);
            List<Transform> ignored = TryReadTransformList(comp, isPortable ? "m_ignoreTransforms" : "ignoreTransforms");
            // VRChat's InitTransforms only compares children with ignoreTransforms; a root or
            // ancestor entry does not stop the root from being driven.
            ignored.RemoveAll(t => !t || t == targetRoot || targetRoot.IsChildOf(t));

            return new ReflectedPhysBoneInfo
            {
                Name = targetRoot.name,
                Root = targetRoot,
                Stiffness = Mathf.Clamp(pull * 2.5f, 0.08f, 3.0f),
                Drag = Mathf.Clamp(0.65f - spring * 0.5f, 0.1f, 0.85f),
                GravityPower = Mathf.Clamp(gravity, -2f, 2f),
                EndpointLocalOffset = endpoint,
                Ignored = ignored
            };
        }

        private static object TryReadMember(object target, string memberName)
        {
            if (target == null || string.IsNullOrEmpty(memberName)) return null;
            const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            Type type = target.GetType();

            FieldInfo field = type.GetField(memberName, Flags);
            if (field != null) return field.GetValue(target);

            PropertyInfo prop = type.GetProperty(memberName, Flags);
            if (prop != null && prop.CanRead && prop.GetIndexParameters().Length == 0)
                return prop.GetValue(target, null);

            return null;
        }

        private static Transform TryReadTransform(Component comp, string memberName)
        {
            object val = Unwrap(TryReadMember(comp, memberName));
            if (val is Transform t) return t;
            return null;
        }

        private static float TryReadFloat(Component comp, string memberName, float fallback)
        {
            object val = TryReadMember(comp, memberName);
            if (val is float f && SpringPreviewChain.IsFinite(f)) return f;
            if (val is double d && !double.IsNaN(d) && !double.IsInfinity(d)) return (float)d;
            return fallback;
        }

        private static Vector3 TryReadVector3(Component comp, string memberName, Vector3 fallback)
        {
            object val = TryReadMember(comp, memberName);
            if (val is Vector3 v && SpringPreviewChain.IsFinite(v)) return v;
            return fallback;
        }

        private static List<Transform> TryReadTransformList(Component comp, string memberName)
        {
            var list = new List<Transform>();
            object val = TryReadMember(comp, memberName);
            if (val != null && !(val is IEnumerable))
            {
                // PortableDynamicBone wraps fields in a struct with m_value.
                val = TryReadMember(val, "m_value");
            }
            if (val is IEnumerable enumerable)
            {
                foreach (object item in enumerable)
                {
                    if (item is Transform t && t) list.Add(t);
                }
            }
            return list;
        }

        private static HashSet<Transform> CollectHumanoidBones(GameObject root)
        {
            var set = new HashSet<Transform>();
            if (!root) return set;
            var animator = root.GetComponentsInChildren<Animator>(true)
                .FirstOrDefault(a => a && a.isHuman && a.avatar && a.avatar.isHuman);
            if (!animator) return set;
            for (int i = 0; i < (int)HumanBodyBones.LastBone; i++)
            {
                Transform bone = animator.GetBoneTransform((HumanBodyBones)i);
                if (bone) set.Add(bone);
            }
            return set;
        }

        private static bool ContainsAnyHumanoidBone(Transform node, HashSet<Transform> humanoidBones)
        {
            if (humanoidBones.Count == 0) return false;
            foreach (Transform bone in humanoidBones)
            {
                if (bone && (bone == node || bone.IsChildOf(node))) return true;
            }
            return false;
        }

        private static bool MatchesHeuristicName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            for (int i = 0; i < HeuristicKeywords.Length; i++)
            {
                if (name.IndexOf(HeuristicKeywords[i], StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }
            return false;
        }

        private static int HierarchyDepth(Transform target)
        {
            int depth = 0;
            for (var current = target; current; current = current.parent) depth++;
            return depth;
        }

        private static bool IsInHierarchy(Transform target, Transform root) =>
            target && root && (target == root || target.IsChildOf(root));

        private static bool IsActiveRelativeToRoot(Transform target, Transform root)
        {
            if (!target || !root) return false;
            for (Transform cur = target; cur; cur = cur.parent)
            {
                if (!cur.gameObject.activeSelf) return false;
                if (cur == root) return true;
            }
            return false;
        }
    }

    internal enum NextSpringPreviewSource
    {
        Original,
        UniVrm
    }

    internal sealed class NextSpringPreviewDecision
    {
        internal NextSpringPreviewSource Source { get; }
        internal string NoticeKey { get; }
        internal string LoaderLabel { get; }
        internal bool BundledWarning { get; }

        internal NextSpringPreviewDecision(NextSpringPreviewSource source, string noticeKey = null,
            string loaderLabel = null, bool bundledWarning = false)
        {
            Source = source;
            NoticeKey = noticeKey;
            LoaderLabel = loaderLabel;
            BundledWarning = bundledWarning;
        }
    }

    internal static class NextSpringPreviewModeSelector
    {
        internal static NextSpringPreviewDecision Select(PreviewVrmMethod requested,
            UniVrmAvailability availability, VrmSpecVersion version)
        {
            if (!PreviewVrmImplementation.IsImplemented(PreviewVrmMethod.UniVrm) ||
                requested == PreviewVrmMethod.Original || requested == PreviewVrmMethod.ThreeVrm)
                return new NextSpringPreviewDecision(NextSpringPreviewSource.Original);
            if (availability == null || !availability.UniVrmAvailable)
                return new NextSpringPreviewDecision(NextSpringPreviewSource.Original,
                    "preview_vrm_unavailable");
            bool versionAvailable = version == VrmSpecVersion.Vrm0
                ? availability.Vrm0Available
                : availability.Vrm1Available;
            if (!versionAvailable)
                return new NextSpringPreviewDecision(NextSpringPreviewSource.Original,
                    "preview_vrm_version_unavailable");
            var info = version == VrmSpecVersion.Vrm0
                ? availability.Vrm0Utility
                : availability.Vrm1Loader;
            return new NextSpringPreviewDecision(NextSpringPreviewSource.UniVrm, null,
                PreviewVrmLoader.Describe(info), PreviewVrmLoader.IsBundled(info));
        }
    }

    internal sealed class NextSpringMotionPreview : IDisposable
    {
        private sealed class PreparedSpringPreview : IDisposable
        {
            internal GameObject Source;
            internal GameObject Copy;
            internal PreviewRenderUtility Preview;
            internal SpringPreviewSimulator Simulator;
            internal Vector3 Focus, HomeFocus, Forward, Up;
            internal float DefaultDistance, MinDistance, MaxDistance;
            private bool disposed;

            public void Dispose()
            {
                if (disposed) return;
                disposed = true;
                if (Preview != null)
                {
                    try { Preview.Cleanup(); }
                    catch (Exception error) { Debug.LogException(error); }
                    Preview = null;
                }
                Simulator?.Clear();
                Simulator = null;
                if (Copy) UnityEngine.Object.DestroyImmediate(Copy);
                Copy = null;
            }
        }

        private IMGUIContainer view;
        private Label status;
        private Action repaintHost;
        private IVisualElementScheduledItem scheduledTick;
        private EventCallback<ContextClickEvent> contextClickHandler;
        private readonly NextIncrementalPreviewRunner<PreparedSpringPreview> prepareRunner =
            new NextIncrementalPreviewRunner<PreparedSpringPreview>(0.02, 0.0035);
        private SpringPreviewSimulator simulator = new SpringPreviewSimulator();
        private readonly HumanoidClipMotion presetClipMotion = new HumanoidClipMotion();
        private readonly HumanoidClipMotion projectClipMotion = new HumanoidClipMotion();
        private AnimationClip projectClip;
        private int lastPreviewPercent = -1;
        private SpringPreviewMotion motionPreset = SpringPreviewMotion.Rest;
        private string presetLoadError;
        private PreparedSpringPreview adopted;

        private PreviewRenderUtility preview;
        private GameObject sourceAvatar;
        private GameObject copy;
        private Texture renderedTexture;
        private Vector3 focus;
        private Vector3 up = Vector3.up;
        private Vector3 forward = Vector3.forward;
        private float yaw;
        private float pitch;
        private float distance = 2f;
        private float defaultDistance = 2f;
        private float minDistance = 0.1f;
        private float maxDistance = 12f;
        private float lastWidth = -1f;
        private float lastHeight = -1f;
        private double lastTickTime;
        private float shakeCounter;
        private bool dirty = true;
        private bool isPlaying;
        private bool disposed;
        private bool autoSleeping;
        private float calmElapsed;
        private Vector3 wind = Vector3.zero;
        private Vector3 homeFocus;
        private readonly NextPreviewPointerTracker pointer = new NextPreviewPointerTracker();
        private int pointerControlId;
        private const float AutoSleepThresholdSqr = 1e-9f;
        private const float AutoSleepDelaySeconds = 0.6f;
        private const float SpringFixedStep = 1f / 60f;
        private const double DependencyCheckDebounceSeconds = 0.25;

        private bool vrmMode;
        private bool directMode;
        private string directOptionsKey;
        private readonly List<Behaviour> directPhysBehaviours = new List<Behaviour>();
        private readonly List<UnityEngine.Object> directOwnedMeshes = new List<UnityEngine.Object>();
        private Vector3 directBasePosition;
        private bool cacheSubscribed;
        private bool usingSharedCache;
        private IPreviewVrmInstance vrmInstance;
        private GameObject vrmSource;
        private VrmExportOptions vrmOptions;
        private VrmSpecVersion vrmVersion;
        private NextSpringPreviewDecision vrmDecision;
        private string vrmRequestedKey;
        private int vrmOutputTarget;
        private PreviewVrmMethod vrmRequestedMethod;
        private double dependencyCheckDue;
        private string vrmStatus;
        private string legacyNotice;
        private Vector3 vrmBasePosition;
        private float vrmShakeRemaining;
        private float vrmShakeStrength;
        private float vrmWindRemaining;
        private Vector3 vrmWindDirection;
        private float vrmWindStrength;

        internal SpringPreviewSimulator Simulator => simulator;
        internal HumanoidClipMotion Motion => projectClipMotion.HasClip ? projectClipMotion : presetClipMotion;
        internal GameObject PreviewClone => copy;
        internal bool IsDisposed => disposed;
        internal bool IsAutoSleeping => autoSleeping;
        internal bool UsesVrmPreview => vrmInstance != null;
        internal bool UsesDirectConvertedPreview => directMode && copy != null;
        internal int DirectPreviewBuildCount { get; private set; }
        internal int DirectModelRebuildCount { get; private set; }
        internal int RenderCount { get; private set; }
        internal float CameraYaw => yaw;
        internal float CameraPitch => pitch;
        internal float CameraDistance => distance;
        internal Vector3 CameraFocus => focus;
        internal string MotionError => projectClipMotion.HasClip
            ? projectClipMotion.Error
            : !string.IsNullOrEmpty(presetLoadError) ? presetLoadError : presetClipMotion.Error;
        internal Vector3 Wind
        {
            get => wind;
            set
            {
                if (wind == value) return;
                wind = value;
                WakeSimulation();
            }
        }
        internal Vector3 Gravity { get; set; } = Vector3.down;

        internal SpringPreviewMotion MotionPreset
        {
            get => motionPreset;
            set
            {
                if (motionPreset == value) return;
                motionPreset = value;
                ApplyPresetClip(value);
                simulator.ResetPose();
                if (vrmInstance != null) vrmInstance.ResetSpringBones();
                WakeSimulation();
                dirty = true;
                if (vrmMode) UpdateVrmStatus();
                else if (directMode) UpdateDirectStatus();
                RequestRepaint();
            }
        }

        internal AnimationClip ProjectClip
        {
            get => projectClip;
            set
            {
                if (disposed || ReferenceEquals(projectClip, value)) return;
                projectClip = value;
                if (value != null && !projectClipMotion.SetClip(value))
                {
                    projectClip = null;
                    projectClipMotion.SetClip(null);
                }
                else if (value == null)
                {
                    projectClipMotion.SetClip(null);
                }
                if (projectClip != null)
                {
                    presetClipMotion.Reset();
                }
                else if (motionPreset == SpringPreviewMotion.Rest)
                {
                    presetClipMotion.RestoreRestPose();
                }
                if (vrmInstance != null) vrmInstance.ResetSpringBones();
                simulator.ResetPose();
                WakeSimulation();
                dirty = true;
                if (vrmMode) UpdateVrmStatus();
                else if (directMode) UpdateDirectStatus();
                RequestRepaint();
            }
        }

        private void WakeSimulation()
        {
            autoSleeping = false;
            calmElapsed = 0f;
            lastTickTime = EditorApplication.timeSinceStartup;
        }

        private void ApplyPresetClip(SpringPreviewMotion value)
        {
            presetLoadError = null;
            presetClipMotion.SetClip(null);
            if (value == SpringPreviewMotion.Rest)
            {
                if (!projectClipMotion.HasClip) presetClipMotion.RestoreRestPose();
                return;
            }
            AnimationClip clip = PreviewMotionCatalog.Load(value);
            if (clip == null)
            {
                presetLoadError = NextUi.T("phys_motion_missing");
                return;
            }
            if (!presetClipMotion.SetClip(clip))
                presetLoadError = presetClipMotion.Error;
        }

        internal bool IsPlaying
        {
            get => isPlaying;
            set
            {
                if (disposed || isPlaying == value) return;
                isPlaying = value;
                if (isPlaying)
                {
                    WakeSimulation();
                    EditorApplication.update -= OnEditorUpdate;
                    EditorApplication.update += OnEditorUpdate;
                    EnsureScheduledTick();
                }
                else
                {
                    EditorApplication.update -= OnEditorUpdate;
                    StopScheduledTick();
                }
            }
        }

        internal NextSpringMotionPreview(IMGUIContainer view, Label status = null, Action repaintHost = null)
        {
            AttachView(view, status, repaintHost);
            AssemblyReloadEvents.beforeAssemblyReload += Dispose;
            EditorApplication.quitting += Dispose;
            EditorApplication.update += PumpPreviewCache;
            EditorApplication.projectChanged += OnProjectChanged;
        }

        internal void Park()
        {
            if (disposed) return;
            IsPlaying = false;
            ReleasePointer();
            DetachView();
        }

        internal void Reattach(IMGUIContainer newView, Label newStatus, Action newRepaintHost = null)
        {
            if (disposed) return;
            DetachView();
            AttachView(newView, newStatus, newRepaintHost);
            lastWidth = -1f;
            lastHeight = -1f;
            dirty = true;
            if (vrmMode) UpdateVrmStatus();
            else if (directMode) UpdateDirectStatus();
            else UpdateLegacyStatus();
            if (isPlaying) EnsureScheduledTick();
            RequestRepaint();
        }

        private void AttachView(IMGUIContainer targetView, Label targetStatus, Action targetRepaintHost)
        {
            view = targetView;
            status = targetStatus;
            repaintHost = targetRepaintHost;
            if (view != null)
            {
                view.onGUIHandler = Draw;
                view.RegisterCallback<DetachFromPanelEvent>(OnDetached);
                view.RegisterCallback<AttachToPanelEvent>(OnAttached);
                view.RegisterCallback<WheelEvent>(OnWheel);
                contextClickHandler ??= evt =>
                {
                    evt.StopPropagation();
                    evt.PreventDefault();
                };
                view.RegisterCallback(contextClickHandler);
            }
        }

        private void DetachView()
        {
            StopScheduledTick();
            if (view != null)
            {
                view.onGUIHandler = null;
                view.UnregisterCallback<DetachFromPanelEvent>(OnDetached);
                view.UnregisterCallback<AttachToPanelEvent>(OnAttached);
                view.UnregisterCallback<WheelEvent>(OnWheel);
                if (contextClickHandler != null) view.UnregisterCallback(contextClickHandler);
            }
            view = null;
            status = null;
            repaintHost = null;
        }

        private void EnsureScheduledTick()
        {
            if (disposed || !isPlaying || view == null || view.panel == null) return;
            if (scheduledTick != null) return;
            scheduledTick = view.schedule.Execute(OnScheduledTick).Every(16);
        }

        private void StopScheduledTick()
        {
            scheduledTick?.Pause();
            scheduledTick = null;
        }

        private void OnScheduledTick()
        {
            OnEditorUpdate();
        }

        private void OnProjectChanged()
        {
            if (disposed || !vrmMode || !usingSharedCache) return;
            dependencyCheckDue = EditorApplication.timeSinceStartup + DependencyCheckDebounceSeconds;
        }

        /// <summary>
        /// Re-key the displayed preview when a dependency (FX clip, Expression Parameters,
        /// material, mesh, ...) was edited without touching the avatar. Called from the editor
        /// update pump after the project-changed debounce and directly by tests.
        /// </summary>
        internal void CheckDependencyChanges()
        {
            dependencyCheckDue = 0;
            if (disposed || !vrmMode || !usingSharedCache || !vrmSource || vrmOptions == null) return;
            string key = PreviewVrmExportBridge.BuildKeyFor(vrmSource, vrmOptions, vrmOutputTarget);
            if (string.Equals(key, vrmRequestedKey, StringComparison.Ordinal)) return;
            SyncPreview(vrmSource, vrmOptions, vrmOutputTarget, vrmRequestedMethod);
        }

        /// <summary>
        /// Direct staged GameObject preview driven by converted VRM SpringBone parameters
        /// (no VRM file export, no disk I/O, no UniVRM reload).
        /// </summary>
        internal void SyncDirectPreview(GameObject avatar, VrmExportOptions options, int outputTarget)
        {
            if (disposed) return;
            if (vrmMode) ExitVrmPreview(false);
            prepareRunner.Cancel();
            if (!avatar)
            {
                ReleasePreviewResources();
                SetStatus(string.Empty);
                return;
            }

            var version = PreviewVrmCache.VersionForTarget(outputTarget);
            var effectiveOptions = CloneOptions(options) ?? new VrmExportOptions();
            effectiveOptions.vrmVersion = version;
            string key = outputTarget.ToString(System.Globalization.CultureInfo.InvariantCulture) + "|" +
                JsonUtility.ToJson(effectiveOptions);

            // Fast path 1: returning to Physics tab with unchanged avatar and export options.
            if (directMode && ReferenceEquals(sourceAvatar, avatar) && copy && preview != null &&
                string.Equals(directOptionsKey, key, StringComparison.Ordinal))
            {
                UpdateDirectStatus();
                WakeSimulation();
                dirty = true;
                RequestRepaint();
                return;
            }

            // Fast path 2: same avatar, SpringBone/export options changed -> rebuild in-memory model only.
            if (directMode && ReferenceEquals(sourceAvatar, avatar) && copy && preview != null)
            {
                RebuildDirectSpringModel(effectiveOptions, key);
                return;
            }

            // Initial load for a new avatar: clone directly and build converted SpringBone model in memory.
            BuildDirectPreview(avatar, effectiveOptions, key);
        }

        private void BuildDirectPreview(GameObject avatar, VrmExportOptions effectiveOptions, string key)
        {
            ReleasePreviewResources();
            GameObject holder = null;
            GameObject stagedCopy = null;
            PreviewRenderUtility stagedPreview = null;
            try
            {
                holder = new GameObject("Avatar Transmute Direct Spring Preview")
                    { hideFlags = HideFlags.HideAndDontSave };
                holder.SetActive(false);
                stagedCopy = UnityEngine.Object.Instantiate(avatar, holder.transform, false);
                if (!stagedCopy)
                    throw new InvalidOperationException("The spring preview clone could not be created.");
                stagedCopy.name = "Avatar Transmute Direct Spring Preview Copy";
                stagedCopy.hideFlags = HideFlags.HideAndDontSave;
                // The spring model must see the same transforms as the export.
                AvatarRootScale.Apply(stagedCopy, directOwnedMeshes);

                // Record originally-enabled PhysBone/Collider behaviours and disable all Behaviours
                // while under the inactive holder so no avatar scripts Awake/OnEnable.
                directPhysBehaviours.Clear();
                foreach (var behaviour in stagedCopy.GetComponentsInChildren<Behaviour>(true))
                {
                    if (!behaviour) continue;
                    if (behaviour.enabled && IsDirectPhysicsBehaviour(behaviour))
                        directPhysBehaviours.Add(behaviour);
                    behaviour.enabled = false;
                }

                stagedCopy.SetActive(false);
                stagedCopy.transform.SetParent(null, true);
                // Preview clones live in their own preview scene. Keep them at the origin so
                // camera framing and the Humanoid body pose do not depend on where the source
                // avatar happens to sit in the scene (rotation is preserved).
                stagedCopy.transform.position = Vector3.zero;
                UnityEngine.Object.DestroyImmediate(holder);
                holder = null;

                stagedPreview = new PreviewRenderUtility();
                stagedPreview.AddSingleGO(stagedCopy);
                stagedCopy.SetActive(true);
                EnableSkinnedUpdateWhenOffscreen(stagedCopy);
                stagedPreview.cameraFieldOfView = 32f;
                stagedPreview.camera.nearClipPlane = 0.01f;
                stagedPreview.camera.farClipPlane = 200f;
                stagedPreview.camera.allowHDR = false;
                stagedPreview.camera.allowMSAA = false;
                stagedPreview.camera.useOcclusionCulling = false;
                NextPreviewLighting.Apply(stagedPreview);

                // Now that stagedCopy.activeInHierarchy is true, temporarily re-enable the
                // originally-active PhysBone/Collider components so SpringPreviewModelBuilder
                // (and AvatarAnalyzer.IsEnabled) sees every active source.
                VrmSpring.SpringPreviewModel model;
                for (int i = 0; i < directPhysBehaviours.Count; i++)
                    if (directPhysBehaviours[i]) directPhysBehaviours[i].enabled = true;
                try
                {
                    model = VrmSpring.SpringPreviewModelBuilder.Build(stagedCopy, effectiveOptions);
                }
                finally
                {
                    for (int i = 0; i < directPhysBehaviours.Count; i++)
                        if (directPhysBehaviours[i]) directPhysBehaviours[i].enabled = false;
                }
                DirectModelRebuildCount++;

                sourceAvatar = avatar;
                copy = stagedCopy;
                preview = stagedPreview;
                stagedCopy = null;
                stagedPreview = null;

                simulator = new SpringPreviewSimulator();
                simulator.LoadFromModel(copy, model);
                directMode = true;
                directOptionsKey = key;
                DirectPreviewBuildCount++;

                ComputeFraming();
                directBasePosition = copy.transform.position;
                presetClipMotion.Bind(copy);
                ApplyPresetClip(motionPreset);
                projectClipMotion.Bind(copy);
                projectClipMotion.SetClip(projectClip);
                UpdateDirectStatus();
                WakeSimulation();
                dirty = true;
                RequestRepaint();
            }
            catch (Exception error)
            {
                Debug.LogException(error);
                if (stagedPreview != null)
                {
                    try { stagedPreview.Cleanup(); }
                    catch (Exception) { }
                }
                if (stagedCopy) UnityEngine.Object.DestroyImmediate(stagedCopy);
                if (holder) UnityEngine.Object.DestroyImmediate(holder);
                ReleasePreviewResources();
                SetStatus(NextUi.T("optimization_preview_unavailable"));
            }
        }

        private void RebuildDirectSpringModel(VrmExportOptions effectiveOptions, string key)
        {
            if (!copy) return;
            try
            {
                float savedMotionTime = presetClipMotion.Time;
                simulator.ResetPose();
                presetClipMotion.Reset();
                projectClipMotion.Reset();
                copy.transform.position = directBasePosition;

                // Temporarily re-enable originally-active PhysBone/Collider components so
                // SpringPreviewModelBuilder reads the exact active sources.
                for (int i = 0; i < directPhysBehaviours.Count; i++)
                    if (directPhysBehaviours[i]) directPhysBehaviours[i].enabled = true;
                VrmSpring.SpringPreviewModel model;
                try
                {
                    model = VrmSpring.SpringPreviewModelBuilder.Build(copy, effectiveOptions);
                }
                finally
                {
                    for (int i = 0; i < directPhysBehaviours.Count; i++)
                        if (directPhysBehaviours[i]) directPhysBehaviours[i].enabled = false;
                }

                DirectModelRebuildCount++;
                simulator.LoadFromModel(copy, model);
                directOptionsKey = key;

                if (savedMotionTime > 0f && !projectClipMotion.HasClip &&
                    motionPreset != SpringPreviewMotion.Rest)
                    presetClipMotion.Step(savedMotionTime);
                UpdateDirectStatus();
                WakeSimulation();
                dirty = true;
                RequestRepaint();
            }
            catch (Exception error)
            {
                Debug.LogException(error);
            }
        }

        private void UpdateDirectStatus()
        {
            string versionLabel = simulator.IsVrm0 ? "VRM 0.x" : "VRM 1.0";
            string text = NextUi.F("phys_preview_direct_status", versionLabel, simulator.ChainCount);
            if (!string.IsNullOrEmpty(MotionError))
                text = text.Length == 0 ? MotionError : text + "\n" + MotionError;
            SetStatus(text);
        }

        private static bool IsDirectPhysicsBehaviour(Behaviour behaviour)
        {
            if (!behaviour) return false;
            if (behaviour is UnityEngine.Animations.IConstraint) return true;
            var type = behaviour.GetType();
            string name = type.Name;
            string fullName = type.FullName;
            return string.Equals(name, "VRCPhysBone", StringComparison.Ordinal) ||
                   string.Equals(name, "VRCPhysBoneCollider", StringComparison.Ordinal) ||
                   string.Equals(fullName, "nadena.dev.ndmf.multiplatform.components.PortableDynamicBone", StringComparison.Ordinal) ||
                   string.Equals(fullName, PhysicsSource.PortableCollider, StringComparison.Ordinal);
        }

        internal void SyncPreview(GameObject avatar, VrmExportOptions options, int outputTarget,
            PreviewVrmMethod requested)
        {
            if (disposed) return;
            vrmOutputTarget = outputTarget;
            vrmRequestedMethod = requested;
            dependencyCheckDue = 0;
            if (!avatar)
            {
                ExitVrmPreview(true);
                ReleasePreviewResources();
                SetStatus(string.Empty);
                return;
            }
            if (options == null)
            {
                ExitVrmPreview(true);
                legacyNotice = null;
                SetAvatarDeferred(avatar, null, null);
                return;
            }

            var availability = UniVrmAvailability.Detect();
            var version = PreviewVrmCache.VersionForTarget(outputTarget);
            var decision = NextSpringPreviewModeSelector.Select(requested, availability, version);
            if (decision.Source != NextSpringPreviewSource.UniVrm || !HasHumanoid(avatar))
            {
                ExitVrmPreview(true);
                bool humanoid = HasHumanoid(avatar);
                legacyNotice = humanoid && !string.IsNullOrEmpty(decision.NoticeKey)
                    ? NextUi.T(decision.NoticeKey)
                    : null;
                SetAvatarDeferred(avatar, null, options);
                return;
            }

            string fingerprint = PreviewVrmExportBridge.Fingerprint(avatar);
            string settingsJson = JsonUtility.ToJson(options);
            string key = PreviewVrmCache.BuildKey(fingerprint, settingsJson, outputTarget);
            if (vrmMode && string.Equals(key, vrmRequestedKey, StringComparison.Ordinal))
            {
                var current = PreviewVrmCache.Shared;
                if (vrmInstance != null) return;
                if (current.CurrentKey == key && current.HasFile)
                {
                    LoadVrmPreview(decision);
                    return;
                }
                if (current.HasPending || current.IsGenerating) return;
            }

            ExitVrmPreview(false);
            prepareRunner.Cancel();
            vrmMode = true;
            vrmSource = avatar;
            vrmOptions = CloneOptions(options);
            vrmVersion = version;
            vrmDecision = decision;
            vrmRequestedKey = key;
            vrmStatus = null;
            legacyNotice = null;
            usingSharedCache = true;
            PreviewVrmExportBridge.SetSource(avatar, options, outputTarget, key);
            EnsureCacheSubscription();
            ReleasePreviewResources();
            SetStatus(NextUi.T("optimization_preview_loading"));
            var cache = PreviewVrmCache.Shared;
            cache.RequestKey(key, outputTarget, fingerprint, settingsJson);
            if (cache.CurrentKey == key && cache.HasFile)
                LoadVrmPreview(decision);
        }

        private static VrmExportOptions CloneOptions(VrmExportOptions options) =>
            options == null
                ? null
                : JsonUtility.FromJson<VrmExportOptions>(JsonUtility.ToJson(options));

        private static bool HasHumanoid(GameObject avatar)
        {
            if (!avatar) return false;
            foreach (var animator in avatar.GetComponentsInChildren<Animator>(true))
                if (animator && animator.avatar && animator.avatar.isHuman) return true;
            return false;
        }

        private void EnsureCacheSubscription()
        {
            if (cacheSubscribed) return;
            cacheSubscribed = true;
            var cache = PreviewVrmCache.Shared;
            cache.Generated += OnVrmGenerated;
            cache.Invalidated += OnVrmInvalidated;
            cache.Failed += OnVrmFailed;
        }

        private void UnsubscribeCache()
        {
            if (!cacheSubscribed) return;
            cacheSubscribed = false;
            try
            {
                var cache = PreviewVrmCache.Shared;
                cache.Generated -= OnVrmGenerated;
                cache.Invalidated -= OnVrmInvalidated;
                cache.Failed -= OnVrmFailed;
            }
            catch (Exception)
            {
            }
        }

        private void PumpPreviewCache()
        {
            if (disposed || !vrmMode || !usingSharedCache) return;
            try
            {
                var cache = PreviewVrmCache.Shared;
                cache.Tick();
                if (dependencyCheckDue > 0 && EditorApplication.timeSinceStartup >= dependencyCheckDue)
                    CheckDependencyChanges();
                if (vrmInstance == null && cache.IsGenerating)
                {
                    int percent = Mathf.Clamp(Mathf.RoundToInt(cache.BuildProgress * 100f), 0, 100);
                    if (percent != lastPreviewPercent)
                    {
                        lastPreviewPercent = percent;
                        UpdateVrmStatus();
                    }
                }
            }
            catch (Exception exception)
            {
                Debug.LogWarning("Avatar Transmute: preview cache tick failed: " +
                    exception.GetBaseException().Message);
            }
        }

        private void OnVrmGenerated(string key)
        {
            lastPreviewPercent = -1;
            if (disposed || !vrmMode ||
                !string.Equals(key, vrmRequestedKey, StringComparison.Ordinal)) return;
            LoadVrmPreview(vrmDecision ?? NextSpringPreviewModeSelector.Select(
                PreviewVrmMethod.UniVrm, UniVrmAvailability.Detect(), vrmVersion));
        }

        private void OnVrmInvalidated(string key)
        {
            lastPreviewPercent = -1;
            if (disposed || !vrmMode) return;
            ReleaseVrmInstance();
            SetStatus(NextUi.T("optimization_preview_loading"));
            dirty = true;
            RequestRepaint();
        }

        private void OnVrmFailed(string key, Exception error)
        {
            if (disposed || !vrmMode ||
                !string.Equals(key, vrmRequestedKey, StringComparison.Ordinal)) return;
            ReleaseVrmInstance();
            vrmStatus = NextUi.F("preview_vrm_failed", ShortMessage(error));
            UpdateVrmStatus();
            dirty = true;
            RequestRepaint();
        }

        private void LoadVrmPreview(NextSpringPreviewDecision decision)
        {
            if (disposed || !vrmMode || !vrmSource) return;
            SetStatus(NextUi.T("optimization_preview_loading"));
            IPreviewVrmInstance instance;
            try
            {
                var loader = new PreviewVrmLoader(UniVrmAvailability.Detect());
                instance = loader.Load(PreviewVrmCache.Shared.FilePath, vrmVersion);
            }
            catch (Exception error)
            {
                var fallback = vrmSource;
                var fallbackOptions = vrmOptions;
                ExitVrmPreview(true);
                legacyNotice = NextUi.F("preview_vrm_load_failed", ShortMessage(error));
                if (fallback) SetAvatarDeferred(fallback, null, fallbackOptions);
                return;
            }

            ReleaseVrmInstance();
            if (disposed || !vrmMode)
            {
                instance.Dispose();
                return;
            }

            vrmInstance = instance;
            copy = instance.Root;
            preview = new PreviewRenderUtility();
            preview.AddSingleGO(copy);
            preview.cameraFieldOfView = 32f;
            preview.camera.nearClipPlane = 0.01f;
            preview.camera.farClipPlane = 200f;
            NextPreviewLighting.Apply(preview);
            ComputeFraming();
            vrmBasePosition = copy.transform.position;
            presetClipMotion.Bind(copy);
            ApplyPresetClip(motionPreset);
            projectClipMotion.Bind(copy);
            projectClipMotion.SetClip(projectClip);
            vrmStatus = NextUi.F("preview_vrm_using", decision.LoaderLabel ?? string.Empty);
            if (decision.BundledWarning)
                vrmStatus += "\n" + NextUi.F("preview_vrm_bundled_warning",
                    decision.LoaderLabel ?? string.Empty);
            UpdateVrmStatus();
            WakeSimulation();
            dirty = true;
            RequestRepaint();
        }

        private void UpdateVrmStatus()
        {
            if (!vrmMode) return;
            string text = vrmStatus ?? string.Empty;
            if (usingSharedCache && vrmInstance == null)
            {
                try
                {
                    var cache = PreviewVrmCache.Shared;
                    if (cache.IsGenerating)
                    {
                        string progress = NextUi.F("preview_vrm_building",
                            Mathf.Clamp(Mathf.RoundToInt(cache.BuildProgress * 100f), 0, 100));
                        text = text.Length == 0 ? progress : text + "\n" + progress;
                    }
                }
                catch (Exception)
                {
                }
            }
            if (!string.IsNullOrEmpty(MotionError))
                text = text.Length == 0 ? MotionError : text + "\n" + MotionError;
            SetStatus(text);
        }

        private void UpdateLegacyStatus()
        {
            string text = legacyNotice ?? string.Empty;
            if (!string.IsNullOrEmpty(MotionError))
                text = text.Length == 0 ? MotionError : text + "\n" + MotionError;
            SetStatus(text);
        }

        private static string ShortMessage(Exception error)
        {
            if (error == null) return string.Empty;
            string text = error.GetBaseException().Message ?? string.Empty;
            int newline = text.IndexOfAny(new[] { '\r', '\n' });
            if (newline >= 0) text = text.Substring(0, newline);
            if (text.Length > 240) text = text.Substring(0, 240) + "…";
            return text;
        }

        private void ReleaseVrmInstance()
        {
            if (vrmInstance == null) return;
            try { presetClipMotion.Unbind(); }
            catch (Exception error) { Debug.LogWarning(error.Message); }
            try { projectClipMotion.Unbind(); }
            catch (Exception error) { Debug.LogWarning(error.Message); }
            var instance = vrmInstance;
            vrmInstance = null;
            copy = null;
            renderedTexture = null;
            try { instance.Dispose(); }
            catch (Exception error)
            {
                Debug.LogWarning("Avatar Transmute: preview VRM dispose failed: " +
                    error.GetBaseException().Message);
            }
            if (preview != null)
            {
                try { preview.Cleanup(); }
                catch (Exception error)
                {
                    Debug.LogWarning("Avatar Transmute: preview cleanup failed: " +
                        error.GetBaseException().Message);
                }
                preview = null;
            }
        }

        private void ExitVrmPreview(bool clearCache)
        {
            if (!vrmMode && !usingSharedCache) return;
            UnsubscribeCache();
            dependencyCheckDue = 0;
            if (clearCache && usingSharedCache)
            {
                try { PreviewVrmCache.Shared.Clear(); }
                catch (Exception error) { Debug.LogWarning(error.Message); }
            }
            if (vrmSource != null) PreviewVrmExportBridge.ReleaseSource(vrmSource);
            usingSharedCache = false;
            ReleaseVrmInstance();
            vrmMode = false;
            vrmSource = null;
            vrmOptions = null;
            vrmRequestedKey = null;
            vrmStatus = null;
            vrmDecision = null;
            vrmShakeRemaining = 0f;
            vrmWindRemaining = 0f;
            lastPreviewPercent = -1;
        }

        internal bool SetAvatar(GameObject avatar, IEnumerable<Transform> explicitSpringRoots = null,
            VrmExportOptions options = null)
        {
            if (disposed) return false;
            if (vrmMode) ExitVrmPreview(true);
            legacyNotice = null;
            if (ReferenceEquals(sourceAvatar, avatar) && copy && preview != null &&
                !prepareRunner.IsRunning) return true;

            bool ready = SetAvatarDeferred(avatar, explicitSpringRoots, options);
            if (ready) return true;
            if (!prepareRunner.IsRunning) return false;
            if (prepareRunner.DriveToCompletion() && copy && preview != null) return true;
            prepareRunner.Cancel();
            ReleasePreviewResources();
            return false;
        }

        internal bool SetAvatarDeferred(GameObject avatar, IEnumerable<Transform> explicitSpringRoots = null,
            VrmExportOptions options = null)
        {
            if (disposed) return false;
            if (ReferenceEquals(sourceAvatar, avatar) && copy && preview != null &&
                !prepareRunner.IsRunning) return true;
            if (ReferenceEquals(sourceAvatar, avatar) && prepareRunner.IsRunning) return false;

            WakeSimulation();
            prepareRunner.Cancel();
            if (!avatar)
            {
                ReleasePreviewResources();
                SetStatus(string.Empty);
                return false;
            }
            if (!ReferenceEquals(sourceAvatar, avatar))
                ReleasePreviewResources();

            var roots = explicitSpringRoots == null
                ? null
                : explicitSpringRoots.Where(root => root).ToArray();
            VrmExportOptions capturedOptions = null;
            if (options != null)
                capturedOptions = JsonUtility.FromJson<VrmExportOptions>(JsonUtility.ToJson(options));
            SetStatus(NextUi.T("optimization_preview_loading"));
            prepareRunner.Request(() => new BuildSpringPreviewJob(avatar, roots, capturedOptions),
                prepared =>
                {
                    if (disposed || prepared == null || !ReferenceEquals(prepared.Source, avatar))
                    {
                        prepared?.Dispose();
                        return;
                    }
                    AdoptPrepared(prepared);
                },
                _ =>
                {
                    if (disposed) return;
                    ReleasePreviewResources();
                    SetStatus(NextUi.T("optimization_preview_unavailable"));
                });
            return false;
        }

        private void AdoptPrepared(PreparedSpringPreview prepared)
        {
            if (vrmMode)
            {
                prepared.Dispose();
                return;
            }
            ReleasePreviewResources();
            adopted = prepared;
            sourceAvatar = prepared.Source;
            copy = prepared.Copy;
            preview = prepared.Preview;
            simulator = prepared.Simulator;
            presetClipMotion.Bind(copy);
            ApplyPresetClip(motionPreset);
            projectClipMotion.Bind(copy);
            projectClipMotion.SetClip(projectClip);
            focus = prepared.Focus;
            homeFocus = prepared.HomeFocus;
            forward = prepared.Forward;
            up = prepared.Up;
            defaultDistance = prepared.DefaultDistance;
            minDistance = prepared.MinDistance;
            maxDistance = prepared.MaxDistance;
            distance = defaultDistance;
            yaw = 0f;
            pitch = 0f;
            UpdateLegacyStatus();
            WakeSimulation();
            dirty = true;
            RequestRepaint();
        }

        private sealed class BuildSpringPreviewJob : NextIncrementalPreviewJob<PreparedSpringPreview>
        {
            private readonly GameObject source;
            private readonly Transform[] roots;
            private readonly VrmExportOptions options;
            private GameObject holder;
            private GameObject copy;
            private PreviewRenderUtility preview;
            private SpringPreviewSimulator simulator;
            private SpringPreviewSimulator.DiscoveryJob discovery;
            private SpringPreviewSimulator.ColliderJob colliders;
            private Behaviour[] behaviours;
            private Renderer[] renderers;
            private PreparedSpringPreview result;
            private Bounds bounds;
            private bool foundBounds;
            private int behaviourIndex;
            private int rendererIndex;
            private int phase;
            private bool complete;

            internal BuildSpringPreviewJob(GameObject source, Transform[] roots, VrmExportOptions options)
            {
                this.source = source;
                this.roots = roots;
                this.options = options;
            }

            internal override bool IsComplete => complete;

            internal override float Progress
            {
                get
                {
                    if (complete) return 1f;
                    if (discovery != null && !discovery.IsComplete) return 0.1f + 0.45f * discovery.Progress;
                    if (colliders != null && !colliders.IsComplete) return 0.6f;
                    if (phase == 5 && behaviours != null && behaviours.Length > 0)
                        return 0.7f + 0.1f * Mathf.Clamp01(behaviourIndex / (float)behaviours.Length);
                    if (phase == 7 && renderers != null && renderers.Length > 0)
                        return 0.8f + 0.18f * Mathf.Clamp01(rendererIndex / (float)renderers.Length);
                    return 0.05f;
                }
            }

            internal override void Step(NextPreviewWorkBudget budget)
            {
                if (complete) return;
                switch (phase)
                {
                    case 0:
                        BeginClone();
                        break;
                    case 1:
                        discovery.Step(budget);
                        if (discovery.IsComplete) phase = 2;
                        break;
                    case 2:
                        colliders = simulator.BeginColliderConfiguration(copy, options,
                            useRootRelativeActivation: true);
                        phase = 3;
                        break;
                    case 3:
                        colliders.Step(budget);
                        if (colliders.IsComplete) phase = 4;
                        break;
                    case 4:
                        behaviours = copy.GetComponentsInChildren<Behaviour>(true);
                        behaviourIndex = 0;
                        phase = 5;
                        break;
                    case 5:
                        while (behaviourIndex < behaviours.Length && budget.HasTime)
                        {
                            var behaviour = behaviours[behaviourIndex++];
                            if (behaviour) behaviour.enabled = false;
                        }
                        if (behaviourIndex >= behaviours.Length)
                        {
                            renderers = copy.GetComponentsInChildren<Renderer>(true);
                            rendererIndex = 0;
                            phase = 6;
                        }
                        break;
                    case 6:
                        while (renderers != null && rendererIndex < renderers.Length && budget.HasTime)
                        {
                            var renderer = renderers[rendererIndex++];
                            if (!renderer || !renderer.enabled) continue;
                            var candidate = renderer.bounds;
                            if (!SpringPreviewChain.IsFinite(candidate.center) ||
                                !SpringPreviewChain.IsFinite(candidate.size)) continue;
                            if (!foundBounds)
                            {
                                bounds = candidate;
                                foundBounds = true;
                            }
                            else bounds.Encapsulate(candidate);
                        }
                        if (rendererIndex >= renderers.Length) phase = 7;
                        break;
                    default:
                        FinishClone();
                        break;
                }
            }

            private void BeginClone()
            {
                holder = new GameObject("Avatar Transmute Spring Preview")
                    { hideFlags = HideFlags.HideAndDontSave };
                holder.SetActive(false);
                copy = UnityEngine.Object.Instantiate(source, holder.transform, false);
                if (!copy) throw new InvalidOperationException("The spring preview clone could not be created.");
                copy.name = "Avatar Transmute Spring Preview Copy";
                copy.hideFlags = HideFlags.HideAndDontSave;
                simulator = new SpringPreviewSimulator();
                var remappedRoots = RemapRootsToClone(source.transform, copy.transform, roots);
                discovery = simulator.BeginDiscovery(copy, remappedRoots);
                phase = 1;
            }

            private void FinishClone()
            {
                copy.SetActive(false);
                copy.transform.SetParent(null, true);
                // Phase 6 collected world-space renderer bounds. Move the clone to the preview
                // origin and shift the bounds by the same delta so framing stays correct.
                Vector3 cloneOffset = -copy.transform.position;
                copy.transform.position = Vector3.zero;
                if (holder)
                {
                    UnityEngine.Object.DestroyImmediate(holder);
                    holder = null;
                }

                if (!foundBounds)
                    bounds = new Bounds(copy.transform.position + Vector3.up * 0.85f,
                        new Vector3(0.6f, 1.7f, 0.6f));
                else
                    bounds.center += cloneOffset;
                float height = Mathf.Max(bounds.size.y, 0.2f);
                float defaultDistance = height * 0.55f / Mathf.Tan(16f * Mathf.Deg2Rad) * 1.25f;
                float minDistance = Mathf.Max(height * 0.1f, 0.05f);

                preview = new PreviewRenderUtility();
                preview.AddSingleGO(copy);
                copy.SetActive(true);
                EnableSkinnedUpdateWhenOffscreen(copy);
                preview.cameraFieldOfView = 32f;
                preview.camera.nearClipPlane = 0.01f;
                preview.camera.farClipPlane = 200f;
                preview.camera.allowHDR = false;
                preview.camera.allowMSAA = false;
                preview.camera.useOcclusionCulling = false;
                NextPreviewLighting.Apply(preview);

                result = new PreparedSpringPreview
                {
                    Source = source,
                    Copy = copy,
                    Preview = preview,
                    Simulator = simulator,
                    Focus = bounds.center,
                    HomeFocus = bounds.center,
                    Forward = copy.transform.forward.sqrMagnitude > 0.001f
                        ? copy.transform.forward.normalized : Vector3.forward,
                    Up = copy.transform.up.sqrMagnitude > 0.001f
                        ? copy.transform.up.normalized : Vector3.up,
                    DefaultDistance = defaultDistance,
                    MinDistance = minDistance,
                    MaxDistance = Mathf.Max(defaultDistance * 6f, minDistance * 2f)
                };
                copy = null;
                preview = null;
                simulator = null;
                discovery = null;
                colliders = null;
                complete = true;
            }

            internal override PreparedSpringPreview TakeResult()
            {
                var value = result;
                result = null;
                return value;
            }

            public override void Dispose()
            {
                if (result != null)
                {
                    result.Dispose();
                    result = null;
                }
                if (preview != null)
                {
                    try { preview.Cleanup(); }
                    catch (Exception error) { Debug.LogException(error); }
                    preview = null;
                }
                simulator?.Clear();
                simulator = null;
                if (copy) UnityEngine.Object.DestroyImmediate(copy);
                copy = null;
                if (holder) UnityEngine.Object.DestroyImmediate(holder);
                holder = null;
            }
        }

        internal void StepPreview(float dt) => StepPreviewInternal(dt, true);

        private void StepPreviewInternal(float dt, bool requestRepaint)
        {
            if (disposed || !SpringPreviewChain.IsFinite(dt) || dt <= 0f) return;
            if (vrmInstance != null)
            {
                float clamped = Mathf.Min(dt, 0.05f);
                int steps = Mathf.Clamp(Mathf.CeilToInt(clamped / SpringFixedStep), 1, 2);
                float subDt = clamped / steps;
                if (projectClipMotion.HasClip) projectClipMotion.Step(clamped);
                else presetClipMotion.Step(clamped);
                ApplyVrmShake(clamped);
                for (int i = 0; i < steps; i++)
                    vrmInstance.StepSpringBones(subDt);
                dirty = true;
                if (requestRepaint) RequestRepaint();
                return;
            }
            if (!copy) return;
            // Advance motion, collider transforms, and spring simulation in strict 1:1 sync per
            // 60 Hz substep so pose jumps never inject multi-frame acceleration spikes into spring inertia.
            float clampedDt = Mathf.Min(dt, 1f / 30f);
            int subSteps = Mathf.Clamp(Mathf.CeilToInt(clampedDt / SpringFixedStep), 1, 2);
            float stepDt = clampedDt / subSteps;
            for (int i = 0; i < subSteps; i++)
            {
                if (projectClipMotion.HasClip) projectClipMotion.Step(stepDt);
                else presetClipMotion.Step(stepDt);
                simulator.RefreshColliders();
                simulator.Step(stepDt, Wind, Gravity, refreshColliders: false);
            }
            dirty = true;
            if (requestRepaint) RequestRepaint();
        }

        private void ApplyVrmShake(float dt)
        {
            if (!copy) return;
            Vector3 offset = Vector3.zero;
            if (vrmShakeRemaining > 0f)
            {
                vrmShakeRemaining = Mathf.Max(0f, vrmShakeRemaining - dt);
                float phase = (1f - vrmShakeRemaining / 0.35f) * Mathf.PI * 8f;
                offset += copy.transform.right * (Mathf.Sin(phase) * vrmShakeStrength *
                    (vrmShakeRemaining / 0.35f));
            }
            if (vrmWindRemaining > 0f)
            {
                vrmWindRemaining = Mathf.Max(0f, vrmWindRemaining - dt);
                offset += vrmWindDirection * (vrmWindStrength * (vrmWindRemaining / 1.2f));
            }
            copy.transform.position = vrmBasePosition + offset;
        }

        internal void TriggerShake(float strength = 0.14f)
        {
            if (disposed) return;
            WakeSimulation();
            if (vrmInstance != null)
            {
                vrmShakeRemaining = 0.35f;
                vrmShakeStrength = Mathf.Max(0f, strength);
                dirty = true;
                RequestRepaint();
                return;
            }
            if (!copy) return;
            shakeCounter += 1.15f;
            simulator.ApplyShake(strength, shakeCounter);
            dirty = true;
            RequestRepaint();
        }

        internal void TriggerWindGust(Vector3 gustImpulse)
        {
            if (disposed) return;
            WakeSimulation();
            if (vrmInstance != null)
            {
                float magnitude = gustImpulse.magnitude;
                if (magnitude <= 1e-5f) return;
                vrmWindDirection = gustImpulse / magnitude;
                vrmWindStrength = Mathf.Min(magnitude, 1f) * 0.6f;
                vrmWindRemaining = 1.2f;
                dirty = true;
                RequestRepaint();
                return;
            }
            if (!copy) return;
            simulator.ApplyImpulse(gustImpulse);
            dirty = true;
            RequestRepaint();
        }

        internal void ResetPose()
        {
            if (disposed) return;
            WakeSimulation();
            presetClipMotion.Reset();
            projectClipMotion.Reset();
            if (vrmInstance != null)
            {
                vrmInstance.ResetSpringBones();
                vrmShakeRemaining = 0f;
                vrmWindRemaining = 0f;
                if (copy) copy.transform.position = vrmBasePosition;
                dirty = true;
                RequestRepaint();
                return;
            }
            simulator.ResetPose();
            dirty = true;
            RequestRepaint();
        }

        internal void ResetCamera()
        {
            ReleasePointer();
            yaw = 0f;
            pitch = 0f;
            distance = defaultDistance;
            focus = homeFocus;
            dirty = true;
            RequestRepaint();
        }

        internal void ApplyOrbitDelta(Vector2 delta) =>
            NextPreviewNavigation.ApplyOrbit(ref yaw, ref pitch, delta, -65f, 65f);

        internal void ApplyPanDelta(Vector2 delta, float viewportHeight)
        {
            if (!copy) return;
            focus = NextPreviewNavigation.ApplyPan(focus, up, copy.transform.right, yaw, distance,
                viewportHeight, delta);
        }

        internal void ApplyZoomDelta(float wheelDeltaY)
        {
            distance = NextPreviewNavigation.ApplyZoom(distance, wheelDeltaY, minDistance, maxDistance);
            dirty = true;
            RequestRepaint();
        }

        private void ReleasePointer()
        {
            pointer.Cancel();
            if (pointerControlId != 0 && GUIUtility.hotControl == pointerControlId)
                GUIUtility.hotControl = 0;
            pointerControlId = 0;
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            IsPlaying = false;
            ReleasePointer();
            EditorApplication.update -= OnEditorUpdate;
            EditorApplication.update -= PumpPreviewCache;
            EditorApplication.projectChanged -= OnProjectChanged;
            AssemblyReloadEvents.beforeAssemblyReload -= Dispose;
            EditorApplication.quitting -= Dispose;

            DetachView();

            prepareRunner.Dispose();
            ExitVrmPreview(false);
            ReleasePreviewResources();
            presetClipMotion.Dispose();
            projectClipMotion.Dispose();
        }

        private void OnDetached(DetachFromPanelEvent evt) => Park();
        private void OnAttached(AttachToPanelEvent evt)
        {
            if (isPlaying) EnsureScheduledTick();
            RequestRepaint();
        }

        private void OnWheel(WheelEvent evt)
        {
            if (!copy) return;
            ApplyZoomDelta(evt.delta.y);
            evt.StopPropagation();
            evt.PreventDefault();
        }

        private void OnEditorUpdate() => TickSimulation(true);

        private void TickSimulation(bool allowRepaint)
        {
            if (disposed || !isPlaying || !copy) return;
            if (view != null && view.panel == null) return;
            if (autoSleeping) return;
            double now = EditorApplication.timeSinceStartup;
            float dt = (float)(now - lastTickTime);
            if (dt < 1f / 60f) return;
            lastTickTime = now;
            float clampedDt = Mathf.Min(dt, 0.05f);
            StepPreviewInternal(clampedDt, allowRepaint);

            if (!projectClipMotion.HasClip && !presetClipMotion.HasClip &&
                wind.sqrMagnitude < 1e-8f && vrmInstance == null)
            {
                float maxDeltaSqr = 0f;
                var chains = simulator.Chains;
                for (int i = 0; i < chains.Count; i++)
                {
                    float d = chains[i].MaxTailDeltaSqr();
                    if (d > maxDeltaSqr) maxDeltaSqr = d;
                }
                if (maxDeltaSqr <= AutoSleepThresholdSqr)
                {
                    calmElapsed += clampedDt;
                    if (calmElapsed >= AutoSleepDelaySeconds)
                        autoSleeping = true;
                }
                else
                {
                    calmElapsed = 0f;
                }
            }
            else
            {
                calmElapsed = 0f;
            }
        }

        private void ReleasePreviewResources()
        {
            ReleasePointer();
            if (vrmInstance != null) ReleaseVrmInstance();
            var prepared = adopted;
            adopted = null;
            if (prepared != null)
            {
                prepared.Dispose();
            }
            else
            {
                simulator.Clear();
                presetClipMotion.Unbind();
                if (preview != null)
                {
                    try { preview.Cleanup(); }
                    catch (Exception error) { Debug.LogException(error); }
                }
                if (copy) UnityEngine.Object.DestroyImmediate(copy);
            }
            presetClipMotion.Unbind();
            projectClipMotion.Unbind();
            preview = null;
            copy = null;
            renderedTexture = null;
            directMode = false;
            directOptionsKey = null;
            directPhysBehaviours.Clear();
            foreach (var mesh in directOwnedMeshes) if (mesh) UnityEngine.Object.DestroyImmediate(mesh);
            directOwnedMeshes.Clear();
            sourceAvatar = null;
            lastWidth = -1f;
            lastHeight = -1f;
            dirty = true;
        }

        private void ComputeFraming()
        {
            if (!copy) return;
            up = copy.transform.up.sqrMagnitude > 0.001f ? copy.transform.up.normalized : Vector3.up;
            forward = copy.transform.forward.sqrMagnitude > 0.001f ? copy.transform.forward.normalized : Vector3.forward;

            Bounds bounds = default;
            bool hasBounds = false;
            foreach (Renderer renderer in copy.GetComponentsInChildren<Renderer>(true))
            {
                if (!renderer || !renderer.enabled) continue;
                Bounds b = renderer.bounds;
                if (!SpringPreviewChain.IsFinite(b.center) || !SpringPreviewChain.IsFinite(b.size)) continue;
                if (!hasBounds) { bounds = b; hasBounds = true; }
                else bounds.Encapsulate(b);
            }

            if (!hasBounds) bounds = new Bounds(copy.transform.position + Vector3.up * 0.85f, new Vector3(0.6f, 1.7f, 0.6f));
            focus = bounds.center;
            homeFocus = focus;
            float height = Mathf.Max(bounds.size.y, 0.2f);
            defaultDistance = (height * 0.55f) / Mathf.Tan(16f * Mathf.Deg2Rad) * 1.25f;
            minDistance = Mathf.Max(height * 0.1f, 0.05f);
            maxDistance = Mathf.Max(defaultDistance * 6f, minDistance * 2f);
            distance = defaultDistance;
            yaw = 0f;
            pitch = 0f;
        }

        private void Draw()
        {
            if (disposed || view == null || !copy || preview == null) return;
            var rect = new Rect(0f, 0f, view.contentRect.width, view.contentRect.height);
            if (rect.width < 1f || rect.height < 1f) return;

            Event currentEvent = Event.current;
            int controlId = GUIUtility.GetControlID(FocusType.Passive);
            HandlePointerInput(rect, controlId, currentEvent);
            if (currentEvent.type != EventType.Repaint) return;

            if (isPlaying && !autoSleeping && (EditorApplication.timeSinceStartup - lastTickTime) >= SpringFixedStep)
                TickSimulation(false);

            if (Mathf.Abs(rect.width - lastWidth) > 1f || Mathf.Abs(rect.height - lastHeight) > 1f)
            {
                lastWidth = rect.width;
                lastHeight = rect.height;
                dirty = true;
            }

            Color background = view.resolvedStyle.backgroundColor;
            if (background.a < 0.01f) background = new Color(0.22f, 0.22f, 0.24f);
            EditorGUI.DrawRect(rect, background);
            if (dirty)
            {
                Render(rect, background);
                RenderCount++;
            }
            if (renderedTexture) GUI.DrawTexture(rect, renderedTexture, ScaleMode.StretchToFill, false);
        }

        private void HandlePointerInput(Rect rect, int controlId, Event currentEvent)
        {
            if (currentEvent.type == EventType.MouseDown && rect.Contains(currentEvent.mousePosition) &&
                (currentEvent.button == 0 || currentEvent.button == 1))
            {
                if (NextPreviewNavigation.IsResetClick(currentEvent.button, currentEvent.clickCount))
                {
                    ResetCamera();
                    currentEvent.Use();
                    return;
                }
                pointer.Press(currentEvent.mousePosition, currentEvent.button);
                pointerControlId = controlId;
                GUIUtility.hotControl = controlId;
                currentEvent.Use();
            }
            else if (currentEvent.type == EventType.MouseDrag && GUIUtility.hotControl == controlId && pointer.IsPressed)
            {
                pointer.Drag(currentEvent.delta);
                if (pointer.Button == 1) ApplyOrbitDelta(currentEvent.delta);
                else ApplyPanDelta(currentEvent.delta, rect.height);
                dirty = true;
                RequestRepaint();
                currentEvent.Use();
            }
            else if (currentEvent.type == EventType.MouseUp && GUIUtility.hotControl == controlId)
            {
                pointer.Release();
                pointerControlId = 0;
                GUIUtility.hotControl = 0;
                currentEvent.Use();
            }
            else if (currentEvent.type == EventType.ScrollWheel && rect.Contains(currentEvent.mousePosition))
            {
                currentEvent.Use();
            }
            else if (currentEvent.type == EventType.MouseLeaveWindow && GUIUtility.hotControl == controlId)
            {
                ReleasePointer();
            }
        }

        private void Render(Rect rect, Color background)
        {
            if (preview == null || !copy) return;
            try
            {
                preview.camera.clearFlags = CameraClearFlags.Color;
                preview.camera.backgroundColor = background;
                Quaternion yawRotation = Quaternion.AngleAxis(yaw, up);
                Vector3 right = yawRotation * copy.transform.right;
                Quaternion rotation = Quaternion.AngleAxis(pitch, right) * yawRotation;
                Vector3 direction = (rotation * forward).normalized;
                Vector3 cameraFocus = focus;
                preview.camera.transform.position = cameraFocus + direction * distance;
                preview.camera.transform.LookAt(cameraFocus, up);

                // Cap physical preview RT size so HiDPI / large windows stay responsive at 60 FPS.
                float ppp = Mathf.Max(1f, EditorGUIUtility.pixelsPerPoint);
                float maxLogical = 768f / ppp;
                float scale = Mathf.Min(1f, maxLogical / Mathf.Max(1f, Mathf.Max(rect.width, rect.height)));
                var renderRect = new Rect(0f, 0f,
                    Mathf.Max(1f, Mathf.Round(rect.width * scale)),
                    Mathf.Max(1f, Mathf.Round(rect.height * scale)));
                bool useSrp = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline != null;

                preview.BeginPreview(renderRect, GUIStyle.none);
                try { preview.Render(useSrp); }
                finally { renderedTexture = preview.EndPreview(); }
                dirty = false;
            }
            catch (Exception error)
            {
                Debug.LogException(error);
                ReleasePreviewResources();
            }
        }

        private void RequestRepaint()
        {
            if (disposed) return;
            if (view != null && view.panel != null)
            {
                view.MarkDirtyRepaint();
                repaintHost?.Invoke();
            }
        }

        private static void EnableSkinnedUpdateWhenOffscreen(GameObject root)
        {
            if (!root) return;
            foreach (var skin in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                if (skin) skin.updateWhenOffscreen = true;
        }

        private void SetStatus(string text)
        {
            if (status != null) status.text = text ?? string.Empty;
        }

        private static IEnumerable<Transform> RemapRootsToClone(
            Transform sourceRoot,
            Transform cloneRoot,
            IEnumerable<Transform> roots)
        {
            if (roots == null || !sourceRoot || !cloneRoot) return null;
            var remapped = new List<Transform>();
            foreach (Transform t in roots)
            {
                if (!t) continue;
                if (t == cloneRoot || t.IsChildOf(cloneRoot))
                {
                    remapped.Add(t);
                    continue;
                }
                if (t == sourceRoot || t.IsChildOf(sourceRoot))
                {
                    string path = GetRelativePath(sourceRoot, t);
                    Transform mapped = string.IsNullOrEmpty(path) ? cloneRoot : cloneRoot.Find(path);
                    if (mapped) remapped.Add(mapped);
                }
            }
            return remapped;
        }

        private static string GetRelativePath(Transform root, Transform target)
        {
            if (!root || !target || root == target) return string.Empty;
            var parts = new Stack<string>();
            for (Transform cur = target; cur && cur != root; cur = cur.parent)
                parts.Push(cur.name);
            return string.Join("/", parts);
        }
    }
}
