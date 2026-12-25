using System;
using System.Collections.Generic;
using System.Linq;
using AvatarTransmute.ThirdParty.Newtonsoft.Json.Linq;
using UnityEngine;

namespace AvatarTransmute.Vrm
{
    public enum SpringPreviewColliderShape
    {
        Sphere,
        Capsule,
        Plane
    }

    public enum SpringPreviewLimitType
    {
        None,
        Cone,
        Hinge,
        Spherical
    }

    public sealed class SpringPreviewColliderData
    {
        public Transform Node;
        public SpringPreviewColliderShape Shape;
        public Vector3 Offset;
        public Vector3 Tail;
        public Vector3 Normal;
        public float Radius;
        public bool Inside;
    }

    public sealed class SpringPreviewColliderGroupData
    {
        public string Name;
        public int[] ColliderIndices = Array.Empty<int>();
    }

    public sealed class SpringPreviewJointData
    {
        public Transform Transform;
        public bool IsSyntheticTail;
        public Vector3 TailLocalOffset;
        public float Stiffness;
        public float DragForce;
        public float GravityPower;
        public Vector3 GravityDir = Vector3.down;
        public float HitRadius;
        public SpringPreviewLimitType LimitType;
        public float LimitAngleRad;
        public float LimitYawRad;
        public Quaternion LocalLimitRotation = Quaternion.identity;
    }

    public sealed class SpringPreviewChainData
    {
        public string Name;
        public Transform Center;
        public List<SpringPreviewJointData> Joints = new List<SpringPreviewJointData>();
        public int[] ColliderGroupIndices = Array.Empty<int>();
    }

    public sealed class SpringPreviewModel
    {
        public bool IsVrm0;
        public List<SpringPreviewChainData> Chains = new List<SpringPreviewChainData>();
        public List<SpringPreviewColliderGroupData> ColliderGroups = new List<SpringPreviewColliderGroupData>();
        public List<SpringPreviewColliderData> Colliders = new List<SpringPreviewColliderData>();
    }

    /// <summary>
    /// Fast, in-memory SpringBone conversion builder for direct staged GameObject preview.
    /// Executes the production VRM 1.0 / VRM 0.x SpringBone conversion pipeline on a lightweight
    /// node-only GlbBuilder with no mesh/material/texture export, no disk I/O, and no mutation of
    /// the caller's VrmExportOptions or stagedAvatarRoot.
    /// </summary>
    public static class SpringPreviewModelBuilder
    {
        private const float Vrm0LeafTailLength = 0.07f;

        public static SpringPreviewModel Build(GameObject stagedAvatarRoot, VrmExportOptions options,
            AvatarReport report = null)
        {
            var workingOptions = options != null
                ? JsonUtility.FromJson<VrmExportOptions>(JsonUtility.ToJson(options))
                : new VrmExportOptions();
            workingOptions.MigrateSpringConversionSchema();
            // Direct preview renders stagedAvatarRoot without rebuilding skin inverseBindMatrices,
            // so keep glb.Nodes at stagedAvatarRoot's exact rest pose for collider clearance checks.
            workingOptions.vrmSpringGravityFalloffPrebend = false;

            bool isVrm0 = workingOptions.vrmVersion == VrmSpecVersion.Vrm0;
            var model = new SpringPreviewModel { IsVrm0 = isVrm0 };
            if (!stagedAvatarRoot || !workingOptions.convertPhysBones)
                return model;

            report ??= new AvatarReport();

            var transforms = stagedAvatarRoot.GetComponentsInChildren<Transform>(true);
            var ids = new Dictionary<Transform, int>(transforms.Length);
            var nodeToTransform = new Dictionary<int, Transform>(transforms.Length);
            for (int i = 0; i < transforms.Length; i++)
            {
                ids[transforms[i]] = i;
                nodeToTransform[i] = transforms[i];
            }

            using var glb = new GlbBuilder();
            var parentOverrides = ConstraintFollowerAdapter.Build(stagedAvatarRoot, workingOptions, report);
            for (int i = 0; i < transforms.Length; i++)
                glb.Nodes.Add(VrmExporter.CreateNode(stagedAvatarRoot.transform, transforms[i], ids, parentOverrides));

            var vrmStub = BuildHumanoidStub(stagedAvatarRoot, ids);
            // Both conversions judge body rotations about the hips they read from here, as in the export.
            glb.Json["extensions"] = new JObject { ["VRMC_vrm"] = vrmStub };
            JObject springs = PhysBoneAdapter.Write(stagedAvatarRoot, ids, glb.Nodes, workingOptions, report);
            springs = ImportedVrmAdapter.MergeSprings(stagedAvatarRoot, ids, springs, workingOptions, report);

            if (springs == null)
                return model;

            // Normal/Ultra (both VRM versions) fit gravity against the unbent rest pose, exactly like the export.
            if (isVrm0)
            {
                // Walking forward is the other way round for the -Z front of the exported file.
                nodeToTransform[glb.Nodes.Count] = stagedAvatarRoot.transform;
                glb.Nodes.Add(Vrm0Compatibility.FacingWrapper(new JArray(0)));
                var secondaryAnimation = Vrm0Compatibility.SecondaryAnimation(glb, springs, workingOptions, report);
                PopulateFromVrm0(model, secondaryAnimation, glb.Nodes, nodeToTransform);
            }
            else
            {
                Vrm.Vrm0Spec.Vrm1SpecSprings.Apply(glb.Nodes, springs, workingOptions, report, vrmStub["humanoid"]);
                StableSpringConversion.FinalizeVrm1SpringColliders(glb.Nodes, springs, report);
                PopulateFromVrm1(model, springs, glb.Nodes, nodeToTransform);
            }

            return model;
        }

        private static JObject BuildHumanoidStub(GameObject root, Dictionary<Transform, int> ids)
        {
            var humanBones = new JObject();
            var animator = root.GetComponent<Animator>();
            if (animator && animator.isHuman && animator.avatar && animator.avatar.isValid)
            {
                for (int i = 0; i < (int)HumanBodyBones.LastBone; i++)
                {
                    var bone = (HumanBodyBones)i;
                    var t = animator.GetBoneTransform(bone);
                    if (t && ids.TryGetValue(t, out int nodeId))
                    {
                        string boneName = bone.ToString();
                        string vrmName = char.ToLowerInvariant(boneName[0]) + boneName.Substring(1);
                        humanBones[vrmName] = new JObject { ["node"] = nodeId };
                    }
                }
            }
            return new JObject { ["humanoid"] = new JObject { ["humanBones"] = humanBones } };
        }

        private static void PopulateFromVrm1(SpringPreviewModel model, JObject springBone,
            JArray nodes, Dictionary<int, Transform> nodeToTransform)
        {
            var rawColliders = springBone["colliders"] as JArray ?? new JArray();
            var colliderIndexMap = new Dictionary<int, int>(rawColliders.Count);

            for (int i = 0; i < rawColliders.Count; i++)
            {
                var c = rawColliders[i] as JObject;
                if (c == null) continue;
                int nodeId = (int?)c["node"] ?? -1;
                if (!nodeToTransform.TryGetValue(nodeId, out var nodeTransform) || !nodeTransform) continue;

                var shapeToken = ExtendedSpringCollider.Shape(c) ?? c["shape"];
                var colliderData = ParseVrm1Collider(nodeTransform, shapeToken);
                if (colliderData == null) continue;

                colliderIndexMap[i] = model.Colliders.Count;
                model.Colliders.Add(colliderData);
            }

            var rawGroups = springBone["colliderGroups"] as JArray ?? new JArray();
            var groupIndexMap = new Dictionary<int, int>(rawGroups.Count);
            for (int i = 0; i < rawGroups.Count; i++)
            {
                var g = rawGroups[i] as JObject;
                if (g == null) continue;
                var mapped = new List<int>();
                foreach (int ci in (g["colliders"] as JArray ?? new JArray()).Values<int>())
                {
                    if (colliderIndexMap.TryGetValue(ci, out int mappedIndex) && !mapped.Contains(mappedIndex))
                        mapped.Add(mappedIndex);
                }
                groupIndexMap[i] = model.ColliderGroups.Count;
                model.ColliderGroups.Add(new SpringPreviewColliderGroupData
                {
                    Name = (string)g["name"] ?? string.Empty,
                    ColliderIndices = mapped.ToArray()
                });
            }

            foreach (var spring in (springBone["springs"] as JArray ?? new JArray()).OfType<JObject>())
            {
                var rawJoints = spring["joints"] as JArray;
                if (rawJoints == null || rawJoints.Count < 2) continue;

                Transform center = null;
                if (spring["center"] != null && spring["center"].Type == JTokenType.Integer)
                {
                    int centerId = (int)spring["center"];
                    nodeToTransform.TryGetValue(centerId, out center);
                }

                var groupRefs = new List<int>();
                foreach (int gi in (spring["colliderGroups"] as JArray ?? new JArray()).Values<int>())
                {
                    if (groupIndexMap.TryGetValue(gi, out int mappedGroup) && !groupRefs.Contains(mappedGroup))
                        groupRefs.Add(mappedGroup);
                }

                var chain = new SpringPreviewChainData
                {
                    Name = (string)spring["name"] ?? "Spring",
                    Center = center,
                    ColliderGroupIndices = groupRefs.ToArray()
                };

                bool valid = true;
                for (int i = 0; i < rawJoints.Count; i++)
                {
                    var j = rawJoints[i] as JObject;
                    if (j == null) { valid = false; break; }
                    int nodeId = (int?)j["node"] ?? -1;
                    if (nodeId < 0 || nodeId >= nodes.Count) { valid = false; break; }

                    bool hasTransform = nodeToTransform.TryGetValue(nodeId, out var jointTransform) && jointTransform;
                    bool isLast = i == rawJoints.Count - 1;
                    if (!hasTransform && !isLast)
                    {
                        valid = false;
                        break;
                    }

                    Vector3 gravityDir = GltfArrayToUnityVector(j["gravityDir"] as JArray, Vector3.down);
                    if (gravityDir.sqrMagnitude > 1e-12f) gravityDir.Normalize();
                    else gravityDir = Vector3.down;

                    var jointData = new SpringPreviewJointData
                    {
                        Transform = hasTransform ? jointTransform : null,
                        IsSyntheticTail = !hasTransform,
                        TailLocalOffset = !hasTransform
                            ? GltfArrayToUnityVector(nodes[nodeId]?["translation"] as JArray, Vector3.zero)
                            : Vector3.zero,
                        Stiffness = Mathf.Max(0f, (float?)j["stiffness"] ?? 0f),
                        DragForce = Mathf.Clamp01((float?)j["dragForce"] ?? 0.5f),
                        GravityPower = Mathf.Max(0f, (float?)j["gravityPower"] ?? 0f),
                        GravityDir = gravityDir,
                        HitRadius = Mathf.Max(0f, (float?)j["hitRadius"] ?? 0f)
                    };

                    ReadVrm1JointLimit(j, jointData);
                    chain.Joints.Add(jointData);
                }

                if (valid && chain.Joints.Count >= 2)
                    model.Chains.Add(chain);
            }
        }

        private static SpringPreviewColliderData ParseVrm1Collider(Transform node, JToken shapeToken)
        {
            if (shapeToken == null) return null;

            if (shapeToken["plane"] is JObject plane)
            {
                Vector3 normal = GltfArrayToUnityVector(plane["normal"] as JArray, Vector3.up);
                normal = normal.sqrMagnitude > 1e-12f ? normal.normalized : Vector3.up;
                return new SpringPreviewColliderData
                {
                    Node = node,
                    Shape = SpringPreviewColliderShape.Plane,
                    Offset = GltfArrayToUnityVector(plane["offset"] as JArray, Vector3.zero),
                    Normal = normal,
                    Radius = 0f,
                    Inside = false
                };
            }

            if (shapeToken["capsule"] is JObject capsule)
            {
                Vector3 offset = GltfArrayToUnityVector(capsule["offset"] as JArray, Vector3.zero);
                Vector3 tail = GltfArrayToUnityVector(capsule["tail"] as JArray, offset);
                return new SpringPreviewColliderData
                {
                    Node = node,
                    Shape = SpringPreviewColliderShape.Capsule,
                    Offset = offset,
                    Tail = tail,
                    Radius = Mathf.Max(0f, (float?)capsule["radius"] ?? 0f),
                    Inside = (bool?)capsule["inside"] == true
                };
            }

            if (shapeToken["sphere"] is JObject sphere)
            {
                return new SpringPreviewColliderData
                {
                    Node = node,
                    Shape = SpringPreviewColliderShape.Sphere,
                    Offset = GltfArrayToUnityVector(sphere["offset"] as JArray, Vector3.zero),
                    Radius = Mathf.Max(0f, (float?)sphere["radius"] ?? 0f),
                    Inside = (bool?)sphere["inside"] == true
                };
            }

            return null;
        }

        private static void ReadVrm1JointLimit(JObject joint, SpringPreviewJointData target)
        {
            var limitObj = joint["extensions"]?[Vrm1SpringLimitWriter.ExtensionName]?["limit"] as JObject;
            if (limitObj == null) return;

            if (limitObj["cone"] is JObject cone)
            {
                target.LimitType = SpringPreviewLimitType.Cone;
                target.LimitAngleRad = Mathf.Max(0f, (float?)cone["angle"] ?? 0f);
                target.LocalLimitRotation = GltfArrayToUnityRotation(cone["rotation"] as JArray);
            }
            else if (limitObj["hinge"] is JObject hinge)
            {
                target.LimitType = SpringPreviewLimitType.Hinge;
                target.LimitAngleRad = Mathf.Max(0f, (float?)hinge["angle"] ?? 0f);
                target.LocalLimitRotation = GltfArrayToUnityRotation(hinge["rotation"] as JArray);
            }
            else if (limitObj["spherical"] is JObject spherical)
            {
                target.LimitType = SpringPreviewLimitType.Spherical;
                target.LimitAngleRad = Mathf.Max(0f, (float?)spherical["pitch"] ?? 0f);
                target.LimitYawRad = Mathf.Max(0f, (float?)spherical["yaw"] ?? 0f);
                target.LocalLimitRotation = GltfArrayToUnityRotation(spherical["rotation"] as JArray);
            }
        }

        private static void PopulateFromVrm0(SpringPreviewModel model, JObject secondaryAnimation,
            JArray nodes, Dictionary<int, Transform> nodeToTransform)
        {
            if (secondaryAnimation == null) return;

            var v0Groups = secondaryAnimation["colliderGroups"] as JArray ?? new JArray();
            var groupIndexMap = new Dictionary<int, int>(v0Groups.Count);
            for (int i = 0; i < v0Groups.Count; i++)
            {
                var g = v0Groups[i] as JObject;
                if (g == null) continue;
                int nodeId = (int?)g["node"] ?? -1;
                if (!nodeToTransform.TryGetValue(nodeId, out var nodeTransform) || !nodeTransform) continue;

                var indices = new List<int>();
                foreach (var sphere in (g["colliders"] as JArray ?? new JArray()).OfType<JObject>())
                {
                    Vector3 offset = GltfObjectToUnityVector(sphere["offset"] as JObject, Vector3.zero);
                    float radius = Mathf.Max(0f, (float?)sphere["radius"] ?? 0f);
                    indices.Add(model.Colliders.Count);
                    model.Colliders.Add(new SpringPreviewColliderData
                    {
                        Node = nodeTransform,
                        Shape = SpringPreviewColliderShape.Sphere,
                        Offset = offset,
                        Radius = radius,
                        Inside = false
                    });
                }

                groupIndexMap[i] = model.ColliderGroups.Count;
                model.ColliderGroups.Add(new SpringPreviewColliderGroupData
                {
                    Name = nodeTransform.name + "_Vrm0Colliders",
                    ColliderIndices = indices.ToArray()
                });
            }

            var parents = BuildParentArray(nodes);
            foreach (var group in (secondaryAnimation["boneGroups"] as JArray ?? new JArray()).OfType<JObject>())
            {
                string comment = (string)group["comment"] ?? "Spring";
                float stiffness = Mathf.Max(0f, (float?)group["stiffiness"] ?? 1f);
                float dragForce = Mathf.Clamp01((float?)group["dragForce"] ?? 0.5f);
                float gravityPower = Mathf.Max(0f, (float?)group["gravityPower"] ?? 0f);
                // Vrm0Compatibility.SecondaryAnimation already negated gravityDir.x into Unity world space.
                Vector3 gravityDir = UnityObjectToVector(group["gravityDir"] as JObject, Vector3.down);
                if (gravityDir.sqrMagnitude > 1e-12f) gravityDir.Normalize();
                else gravityDir = Vector3.down;
                float hitRadius = Mathf.Max(0f, (float?)group["hitRadius"] ?? 0f);

                Transform center = null;
                int centerId = (int?)group["center"] ?? -1;
                if (centerId >= 0) nodeToTransform.TryGetValue(centerId, out center);

                var groupRefs = new List<int>();
                foreach (int gi in (group["colliderGroups"] as JArray ?? new JArray()).Values<int>())
                {
                    if (groupIndexMap.TryGetValue(gi, out int mapped) && !groupRefs.Contains(mapped))
                        groupRefs.Add(mapped);
                }
                int[] colliderGroupIndices = groupRefs.ToArray();

                var visited = new HashSet<int>();
                var rootQueue = new Queue<int>();
                foreach (int rootId in (group["bones"] as JArray ?? new JArray()).Values<int>())
                {
                    if (rootId >= 0 && rootId < nodes.Count)
                        rootQueue.Enqueue(rootId);
                }

                while (rootQueue.Count > 0)
                {
                    int startNode = rootQueue.Dequeue();
                    if (!visited.Add(startNode)) continue;

                    var chain = new SpringPreviewChainData
                    {
                        Name = comment,
                        Center = center,
                        ColliderGroupIndices = colliderGroupIndices
                    };

                    int current = startNode;
                    while (current >= 0 && current < nodes.Count)
                    {
                        bool hasTransform = nodeToTransform.TryGetValue(current, out var jointTransform) && jointTransform;
                        var children = nodes[current]?["children"] as JArray;

                        if (!hasTransform)
                        {
                            chain.Joints.Add(new SpringPreviewJointData
                            {
                                Transform = null,
                                IsSyntheticTail = true,
                                TailLocalOffset = GltfArrayToUnityVector(nodes[current]?["translation"] as JArray, Vector3.zero),
                                Stiffness = stiffness,
                                DragForce = dragForce,
                                GravityPower = gravityPower,
                                GravityDir = gravityDir,
                                HitRadius = hitRadius
                            });
                            break;
                        }

                        chain.Joints.Add(new SpringPreviewJointData
                        {
                            Transform = jointTransform,
                            IsSyntheticTail = false,
                            Stiffness = stiffness,
                            DragForce = dragForce,
                            GravityPower = gravityPower,
                            GravityDir = gravityDir,
                            HitRadius = hitRadius
                        });

                        if (children == null || children.Count == 0)
                        {
                            // Match UniVRM VRM 0.x leaf virtual tail (0.07 m along parent->node).
                            Vector3 tailLocal = ComputeVrm0LeafTailLocalOffset(current, parents, nodeToTransform);
                            if (tailLocal.sqrMagnitude > 1e-10f)
                            {
                                chain.Joints.Add(new SpringPreviewJointData
                                {
                                    Transform = null,
                                    IsSyntheticTail = true,
                                    TailLocalOffset = tailLocal,
                                    Stiffness = stiffness,
                                    DragForce = dragForce,
                                    GravityPower = gravityPower,
                                    GravityDir = gravityDir,
                                    HitRadius = hitRadius
                                });
                            }
                            break;
                        }

                        // Additional branches become separate chains sharing the VRM 0.x group settings.
                        for (int ci = 1; ci < children.Count; ci++)
                        {
                            int branchChild = (int)children[ci];
                            if (branchChild >= 0 && branchChild < nodes.Count && !visited.Contains(branchChild))
                                rootQueue.Enqueue(branchChild);
                        }

                        int next = (int)children[0];
                        if (next < 0 || next >= nodes.Count || !visited.Add(next))
                            break;
                        current = next;
                    }

                    if (chain.Joints.Count >= 2)
                        model.Chains.Add(chain);
                }
            }
        }

        private static Vector3 ComputeVrm0LeafTailLocalOffset(int leafNode, int[] parents,
            Dictionary<int, Transform> nodeToTransform)
        {
            if (!nodeToTransform.TryGetValue(leafNode, out var leaf) || !leaf)
                return Vector3.zero;
            int parentId = leafNode >= 0 && leafNode < parents.Length ? parents[leafNode] : -1;
            if (parentId < 0 || !nodeToTransform.TryGetValue(parentId, out var parent) || !parent)
                return Vector3.zero;
            Vector3 worldDir = leaf.position - parent.position;
            if (worldDir.sqrMagnitude < 1e-12f)
                return Vector3.zero;
            Vector3 worldTail = leaf.position + worldDir.normalized * Vrm0LeafTailLength;
            return leaf.InverseTransformPoint(worldTail);
        }

        private static int[] BuildParentArray(JArray nodes)
        {
            var parents = new int[nodes.Count];
            for (int i = 0; i < parents.Length; i++) parents[i] = -1;
            for (int i = 0; i < nodes.Count; i++)
            {
                var children = nodes[i]?["children"] as JArray;
                if (children == null) continue;
                foreach (var token in children)
                {
                    if (token.Type != JTokenType.Integer) continue;
                    int child = (int)token;
                    if (child >= 0 && child < parents.Length && child != i)
                        parents[child] = i;
                }
            }
            return parents;
        }

        private static Vector3 GltfArrayToUnityVector(JArray array, Vector3 fallback)
        {
            if (array == null || array.Count < 3) return fallback;
            return new Vector3(-(float)array[0], (float)array[1], (float)array[2]);
        }

        private static Vector3 GltfObjectToUnityVector(JObject obj, Vector3 fallback)
        {
            if (obj == null) return fallback;
            return new Vector3(-((float?)obj["x"] ?? 0f), (float?)obj["y"] ?? 0f, (float?)obj["z"] ?? 0f);
        }

        private static Vector3 UnityObjectToVector(JObject obj, Vector3 fallback)
        {
            if (obj == null) return fallback;
            return new Vector3((float?)obj["x"] ?? 0f, (float?)obj["y"] ?? 0f, (float?)obj["z"] ?? 0f);
        }

        private static Quaternion GltfArrayToUnityRotation(JArray array)
        {
            if (array == null || array.Count < 4) return Quaternion.identity;
            var q = new Quaternion((float)array[0], -(float)array[1], -(float)array[2], (float)array[3]);
            float normSq = q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w;
            return normSq > 1e-12f ? q.normalized : Quaternion.identity;
        }
    }
}
