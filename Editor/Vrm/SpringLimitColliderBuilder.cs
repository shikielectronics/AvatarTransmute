using System;
using System.Collections.Generic;
using System.Linq;
using AvatarTransmute.ThirdParty.Newtonsoft.Json.Linq;
using UnityEngine;

namespace AvatarTransmute
{
    // Builds collider-based angle limit approximations:
    // 1. VRM 1.0 opt-in: VRMC_springBone_extended_collider (Inside Sphere / Plane) fallback for runtimes lacking VRMC_springBone_limit.
    // 2. VRM 0.x opt-in: Virtual Limit Cage (parent-local exterior tangent spheres) with rest-pose clearance check and collider budget.
    internal static class SpringLimitColliderBuilder
    {
        internal sealed class LimitSpec
        {
            internal PhysBoneLimitType type;
            internal float maxAngleXDeg;
            internal float maxAngleZDeg;
            internal Quaternion limitRotationUnity;
            internal int jointNode;
            internal int tailNode;
            internal float hitRadius;
        }

        internal static Dictionary<int, LimitSpec> CapturePendingSpecs(JArray springs, string pendingProperty)
        {
            var map = new Dictionary<int, LimitSpec>();
            if (springs == null) return map;
            foreach (JObject spring in springs.OfType<JObject>())
            {
                var joints = spring["joints"] as JArray;
                if (joints == null || joints.Count < 2) continue;
                var first = joints[0] as JObject;
                var second = joints[1] as JObject;
                var pending = first?[pendingProperty] as JObject;
                if (pending == null || !Enum.TryParse((string)pending["type"], out PhysBoneLimitType type) ||
                    type == PhysBoneLimitType.None)
                    continue;
                int jointNode = (int?)first["node"] ?? -1;
                int tailNode = (int?)second?["node"] ?? -1;
                if (jointNode < 0 || tailNode < 0) continue;
                var rot = pending["limitRotation"] as JArray;
                Quaternion q = rot != null && rot.Count == 4
                    ? new Quaternion((float)rot[0], (float)rot[1], (float)rot[2], (float)rot[3])
                    : Quaternion.identity;
                map[jointNode] = new LimitSpec
                {
                    type = type,
                    maxAngleXDeg = (float?)pending["maxAngleXDeg"] ?? 0f,
                    maxAngleZDeg = (float?)pending["maxAngleZDeg"] ?? 0f,
                    limitRotationUnity = q,
                    jointNode = jointNode,
                    tailNode = tailNode,
                    hitRadius = Mathf.Max(0f, (float?)first["hitRadius"] ?? 0f)
                };
            }
            return map;
        }

        internal static void ApplyVrm1ExtendedColliderFallback(JObject springBone, JArray nodes,
            Dictionary<int, LimitSpec> specs, AvatarReport report)
        {
            if (springBone == null || nodes == null || specs == null || specs.Count == 0) return;
            var springs = springBone["springs"] as JArray;
            if (springs == null || springs.Count == 0) return;
            var colliders = springBone["colliders"] as JArray ?? new JArray();
            var groups = springBone["colliderGroups"] as JArray ?? new JArray();

            var drivenJoints = new HashSet<int>();
            foreach (JObject s in springs.OfType<JObject>())
                foreach (JObject j in (s["joints"] as JArray ?? new JArray()).OfType<JObject>())
                    if (j["node"] != null) drivenJoints.Add((int)j["node"]);

            var rest = new SpringRestPose(nodes);
            int chainCount = 0;
            int colliderCount = 0;

            foreach (JObject spring in springs.OfType<JObject>())
            {
                var joints = spring["joints"] as JArray;
                if (joints == null || joints.Count != 2) continue;
                int jointNode = (int?)joints[0]?["node"] ?? -1;
                if (!specs.TryGetValue(jointNode, out var spec)) continue;

                int parent = rest.Parent(jointNode);
                if (parent < 0 || drivenJoints.Contains(parent)) continue;
                if (!TryComputeFrame(rest, spec, out Vector3 head, out Vector3 tail, out float length,
                    out Vector3 dModel, out Vector3 _, out Vector3 e2Model))
                    continue;

                Matrix4x4 parentMat = rest.Matrix(parent);
                Matrix4x4 parentInv = parentMat.inverse;
                float parentScale = rest.Vrm1RuntimeScaleUpperBound(parent);
                if (!IsFinite(parentScale) || parentScale <= 1e-6f) continue;

                var addedIndices = new List<int>();
                float thetaDeg = spec.type == PhysBoneLimitType.Polar
                    ? Mathf.Max(Mathf.Abs(spec.maxAngleXDeg), Mathf.Abs(spec.maxAngleZDeg))
                    : Mathf.Abs(spec.maxAngleXDeg);
                float thetaRad = Mathf.Clamp(thetaDeg, 1f, 170f) * Mathf.Deg2Rad;
                Vector3 centerModel = head + dModel * length;
                float radiusModel = 2f * length * Mathf.Sin(thetaRad * 0.5f) + spec.hitRadius;
                float tailDist = Vector3.Distance(tail, centerModel);
                if (tailDist > radiusModel - spec.hitRadius)
                    radiusModel = tailDist + spec.hitRadius + 0.0005f;

                addedIndices.Add(colliders.Count);
                // The VRM 1.0 runtime uses an inside-sphere radius as written; it does not
                // multiply by the node scale, so the design radius must not be divided here.
                colliders.Add(ExtendedSpringCollider.InsideSphereGltf(
                    parent, parentInv.MultiplyPoint3x4(centerModel), radiusModel));

                if (spec.type == PhysBoneLimitType.Hinge)
                {
                    // The runtime maps a local plane normal with the forward linear part, so
                    // the inverse linear transform is needed here. The old inverse-transpose
                    // produced a narrower plane under a non-uniform scale and pushed the joint
                    // at rest. The offset stays as the designed world offset converted to local.
                    Vector3 nLocal = ExtendedSpringCollider.PlaneLocalNormal(parentMat, e2Model);
                    if (IsFinite(nLocal) && nLocal.sqrMagnitude > 0.5f)
                    {
                        float halfGap = spec.hitRadius + 0.002f;
                        addedIndices.Add(colliders.Count);
                        colliders.Add(ExtendedSpringCollider.PlaneGltf(
                            parent, parentInv.MultiplyPoint3x4(head + e2Model * halfGap), -nLocal));
                        addedIndices.Add(colliders.Count);
                        colliders.Add(ExtendedSpringCollider.PlaneGltf(
                            parent, parentInv.MultiplyPoint3x4(head - e2Model * halfGap), nLocal));
                    }
                }

                int groupIndex = groups.Count;
                groups.Add(new JObject
                {
                    ["name"] = ((string)spring["name"] ?? "Spring") + "_LimitFallback",
                    ["colliders"] = new JArray(addedIndices)
                });
                var springGroups = spring["colliderGroups"] as JArray ?? new JArray();
                springGroups.Add(groupIndex);
                spring["colliderGroups"] = springGroups;
                chainCount++;
                colliderCount += addedIndices.Count;
            }

            if (chainCount > 0)
            {
                springBone["colliders"] = colliders;
                springBone["colliderGroups"] = groups;
                report?.Add(Severity.Info, "SPRING_LIMIT_EXTENDED_COLLIDER_EXPORTED", "",
                    $"VRMC_springBone_limit 非対応ランタイム向けに {chainCount} チェーンへ extended_collider ({colliderCount} 個) を併設しました。");
            }
        }

        private static bool TryComputeFrame(SpringRestPose pose, LimitSpec spec,
            out Vector3 head, out Vector3 tail, out float length,
            out Vector3 dModel, out Vector3 e1Model, out Vector3 e2Model)
        {
            head = tail = dModel = e1Model = e2Model = Vector3.zero;
            length = 0f;
            Matrix4x4 jointMat = pose.Matrix(spec.jointNode);
            head = jointMat.MultiplyPoint3x4(Vector3.zero);
            tail = pose.Matrix(spec.tailNode).MultiplyPoint3x4(Vector3.zero);
            length = Vector3.Distance(head, tail);
            if (!IsFinite(length) || length <= 1e-5f) return false;

            Vector3 boneAxis = jointMat.inverse.MultiplyPoint3x4(tail);
            boneAxis = Vector3.Scale(boneAxis, jointMat.lossyScale);
            if (!IsFinite(boneAxis) || boneAxis.sqrMagnitude < 1e-12f) return false;
            boneAxis.Normalize();

            Quaternion limitFrameLocal = Vrm1SpringLimitWriter.AxisRotation(boneAxis) *
                Vrm1SpringLimitWriter.BuildLimitRotation(spec.limitRotationUnity);
            dModel = jointMat.MultiplyVector(limitFrameLocal * Vector3.up).normalized;
            e1Model = jointMat.MultiplyVector(limitFrameLocal * Vector3.right).normalized;
            e2Model = jointMat.MultiplyVector(limitFrameLocal * Vector3.forward).normalized;
            return IsFinite(dModel) && IsFinite(e1Model) && IsFinite(e2Model) &&
                dModel.sqrMagnitude > 0.5f && e1Model.sqrMagnitude > 0.5f && e2Model.sqrMagnitude > 0.5f;
        }

        private static bool IsFinite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);
        private static bool IsFinite(Vector3 v) => IsFinite(v.x) && IsFinite(v.y) && IsFinite(v.z);
    }
}
