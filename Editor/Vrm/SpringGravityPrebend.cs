using System;
using System.Collections.Generic;
using System.Linq;
using AvatarTransmute.ThirdParty.Newtonsoft.Json.Linq;
using UnityEngine;

namespace AvatarTransmute
{
    // Experimental, non-destructive GLB rest-pose pre-bend for PhysBone GravityFalloff:
    // lifts spring joint rest rotations slightly against gravity and recalculates skin
    // inverseBindMatrices so the rest-pose mesh silhouette is preserved.
    internal static class SpringGravityPrebend
    {
        internal const string PendingFalloffProperty = "transmuteGravityFalloff";
        internal const float MaxPrebendDegrees = 25f;

        internal static float ComputePrebendRadians(float gravityPower, float stiffness, float falloff,
            Vector3 restDirection, Vector3 gravityDirection)
        {
            if (stiffness <= 1e-5f || gravityPower <= 1e-5f || gravityPower >= stiffness * 0.85f ||
                falloff < 0.3f || restDirection.sqrMagnitude < 1e-12f || gravityDirection.sqrMagnitude < 1e-12f)
                return 0f;

            float sinAlpha = Vector3.Cross(restDirection.normalized, gravityDirection.normalized).magnitude;
            float sinTheta = Mathf.Clamp01((gravityPower / stiffness) * sinAlpha * Mathf.Clamp01(falloff));
            return Mathf.Min(MaxPrebendDegrees * Mathf.Deg2Rad, Mathf.Asin(sinTheta));
        }

        internal static int Apply(GlbBuilder glb, JObject vrm1, JObject springsExtension,
            VrmExportOptions options, AvatarReport report)
        {
            var springs = springsExtension?["springs"] as JArray;
            if (springs == null) return 0;

            var falloffs = new Dictionary<JObject, float>();
            foreach (JObject spring in springs.OfType<JObject>())
            {
                foreach (JObject joint in (spring["joints"] as JArray ?? new JArray()).OfType<JObject>())
                {
                    if (joint[PendingFalloffProperty] != null)
                    {
                        falloffs[joint] = (float)joint[PendingFalloffProperty];
                        joint.Remove(PendingFalloffProperty);
                    }
                }
            }

            if (options == null || !options.vrmSpringGravityFalloffPrebend || glb == null || falloffs.Count == 0)
                return 0;

            var forbidden = BuildForbiddenNodes(glb, vrm1);
            var oldPose = new SpringRestPose(glb.Nodes);
            var oldWorld = new Matrix4x4[glb.Nodes.Count];
            for (int i = 0; i < glb.Nodes.Count; i++) oldWorld[i] = oldPose.Matrix(i);

            var bentNodes = new HashSet<int>();
            var updatedLocalRotations = new Dictionary<int, Quaternion>();
            int bentCount = 0;

            Quaternion CurrentWorldRotation(int idx)
            {
                if (idx < 0) return Quaternion.identity;
                int parentIdx = oldPose.Parent(idx);
                Quaternion local;
                if (!updatedLocalRotations.TryGetValue(idx, out local))
                {
                    local = parentIdx >= 0
                        ? Quaternion.Inverse(oldPose.Rotation(parentIdx)) * oldPose.Rotation(idx)
                        : oldPose.Rotation(idx);
                }
                return parentIdx >= 0 ? CurrentWorldRotation(parentIdx) * local : local;
            }

            foreach (JObject spring in springs.OfType<JObject>())
            {
                var joints = spring["joints"] as JArray;
                if (joints == null || joints.Count < 2) continue;
                for (int i = 0; i < joints.Count - 1; i++)
                {
                    var joint = joints[i] as JObject;
                    var next = joints[i + 1] as JObject;
                    if (joint == null || next == null || !falloffs.TryGetValue(joint, out float falloff))
                        continue;

                    int node = (int?)joint["node"] ?? -1;
                    int nextNode = (int?)next["node"] ?? -1;
                    if (node < 0 || node >= glb.Nodes.Count || nextNode < 0 || nextNode >= glb.Nodes.Count)
                        continue;
                    if (forbidden.Contains(node) || !bentNodes.Add(node)) continue;

                    Vector3 head = oldWorld[node].MultiplyPoint3x4(Vector3.zero);
                    Vector3 tail = oldWorld[nextNode].MultiplyPoint3x4(Vector3.zero);
                    Vector3 restDirModel = tail - head;
                    if (restDirModel.sqrMagnitude < 1e-10f) continue;

                    var gArr = joint["gravityDir"] as JArray;
                    Vector3 gravityDirModel = gArr != null && gArr.Count >= 3
                        ? new Vector3((float)gArr[0], (float)gArr[1], (float)gArr[2])
                        : Vector3.down;
                    float gravityPower = (float?)joint["gravityPower"] ?? 0f;
                    float stiffness = (float?)joint["stiffness"] ?? 0f;

                    float thetaRad = ComputePrebendRadians(gravityPower, stiffness, falloff, restDirModel, gravityDirModel);
                    if (thetaRad < 0.5f * Mathf.Deg2Rad) continue;

                    Vector3 axisModel = Vector3.Cross(gravityDirModel, restDirModel);
                    if (axisModel.sqrMagnitude < 1e-10f) continue;
                    axisModel.Normalize();

                    // Express the target world orientation relative to the parent's *current*
                    // (already prebent) world rotation so child joints do not cumulatively
                    // double-bend on top of their parent's prebend, and use SpringRestPose's
                    // hierarchy rotation instead of Matrix4x4.rotation (safe under shear/scale).
                    Quaternion deltaWorld = Quaternion.AngleAxis(thetaRad * Mathf.Rad2Deg, axisModel);
                    int parent = oldPose.Parent(node);
                    Quaternion currentParentRot = CurrentWorldRotation(parent);
                    Quaternion targetWorldRot = deltaWorld * oldPose.Rotation(node);
                    Quaternion newLocalRot = Quaternion.Inverse(currentParentRot) * targetWorldRot;
                    newLocalRot.Normalize();

                    updatedLocalRotations[node] = newLocalRot;
                    glb.Nodes[node]["rotation"] = new JArray(newLocalRot.x, newLocalRot.y, newLocalRot.z, newLocalRot.w);
                    bentCount++;
                }
            }

            if (bentCount > 0)
            {
                var newPose = new SpringRestPose(glb.Nodes);
                var newWorld = new Matrix4x4[glb.Nodes.Count];
                for (int i = 0; i < glb.Nodes.Count; i++) newWorld[i] = newPose.Matrix(i);

                foreach (JObject skin in glb.Skins.OfType<JObject>())
                {
                    if (skin["inverseBindMatrices"] == null || !(skin["joints"] is JArray skinJoints)) continue;
                    int ibmAccessor = (int)skin["inverseBindMatrices"];
                    float[] oldIbm = glb.ReadValues(ibmAccessor, 16);
                    var newIbm = new float[oldIbm.Length];
                    for (int k = 0; k < skinJoints.Count; k++)
                    {
                        int jNode = (int)skinJoints[k];
                        Matrix4x4 oldM = ReadMatrix(oldIbm, k);
                        Matrix4x4 newM = newWorld[jNode].inverse * oldWorld[jNode] * oldM;
                        WriteMatrix(newIbm, k, newM);
                    }
                    glb.ReplaceFloats(ibmAccessor, newIbm);
                }

                report?.Add(Severity.Warning, "SPRING_GRAVITY_FALLOFF_PREBEND", "",
                    $"GravityFalloff 再現のため {bentCount} ジョイントの静止回転を反重力方向へプリベンド（最大 {MaxPrebendDegrees:F0}°）し、inverseBindMatrices を再計算しました。SpringBone 無効ビューアでは持ち上がった静止姿勢で表示されます。");
            }

            return bentCount;
        }

        private static HashSet<int> BuildForbiddenNodes(GlbBuilder glb, JObject vrm1)
        {
            var forbidden = new HashSet<int>();
            var scenes = glb.Json["scenes"] as JArray ?? new JArray();
            foreach (JObject scene in scenes.OfType<JObject>())
                foreach (int r in (scene["nodes"] as JArray ?? new JArray()).Values<int>())
                    forbidden.Add(r);

            var pose = new SpringRestPose(glb.Nodes);
            var humanBones = vrm1?["humanoid"]?["humanBones"] as JObject;
            if (humanBones != null)
            {
                foreach (var prop in humanBones.Properties())
                {
                    int node = (int?)prop.Value?["node"] ?? -1;
                    while (node >= 0 && forbidden.Add(node))
                        node = pose.Parent(node);
                }
            }

            for (int i = 0; i < glb.Nodes.Count; i++)
                if (glb.Nodes[i]["mesh"] != null && glb.Nodes[i]["skin"] == null)
                    forbidden.Add(i);

            return forbidden;
        }

        private static Matrix4x4 ReadMatrix(float[] values, int index)
        {
            var m = new Matrix4x4();
            int offset = index * 16;
            for (int c = 0; c < 4; c++)
                for (int r = 0; r < 4; r++)
                    m[r, c] = values[offset + c * 4 + r];
            return m;
        }

        private static void WriteMatrix(float[] values, int index, Matrix4x4 m)
        {
            int offset = index * 16;
            for (int c = 0; c < 4; c++)
                for (int r = 0; r < 4; r++)
                    values[offset + c * 4 + r] = m[r, c];
        }
    }
}
