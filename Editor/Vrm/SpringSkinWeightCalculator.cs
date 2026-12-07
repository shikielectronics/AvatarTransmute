using System;
using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;

namespace AvatarTransmute.Vrm
{
    /// <summary>
    /// Computes bind-pose triangle-area skin weights per bone and per spring chain,
    /// separating shared root weights and rigid MeshRenderer areas.
    /// Used by both the SPR-STIFF settings inventory and export coverage reporting.
    /// </summary>
    internal static class SpringSkinWeightCalculator
    {
        internal sealed class AvatarAreaData
        {
            internal readonly Dictionary<Transform, double> BoneSkinAreas = new Dictionary<Transform, double>();
            internal readonly List<RigidMeshEntry> RigidMeshes = new List<RigidMeshEntry>();
            internal double TotalSkinnedMeshArea;
        }

        internal readonly struct RigidMeshEntry
        {
            internal readonly Transform Transform;
            internal readonly double Area;

            internal RigidMeshEntry(Transform transform, double area)
            {
                Transform = transform;
                Area = area;
            }
        }

        internal sealed class ChainAreaResult
        {
            internal double ExclusiveSkinArea;
            internal double SharedRootSkinArea;
            internal double RigidArea;
            internal double NormalizedVisibleWeight;
        }

        internal sealed class AvatarChainWeightsResult
        {
            internal string WeightBasis = "equalWeightFallback";
            internal double TotalExclusiveChainSkinArea;
            internal double TotalSharedRootSkinArea;
            internal double TotalRigidArea;
            internal double TotalSharedRootRigidArea;
            internal readonly List<ChainAreaResult> Chains = new List<ChainAreaResult>();
        }

        /// <summary>
        /// Collects bind-pose skin area per bone and rigid MeshRenderer area under <paramref name="avatarRoot"/>.
        /// </summary>
        internal static AvatarAreaData CollectAvatarAreaData(GameObject avatarRoot)
        {
            var data = new AvatarAreaData();
            if (avatarRoot == null) return data;

            foreach (var smr in avatarRoot.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (smr == null || !smr.enabled || !smr.gameObject.activeInHierarchy) continue;
                Mesh mesh = smr.sharedMesh;
                Transform[] bones = smr.bones;
                if (mesh == null || bones == null || bones.Length == 0) continue;

                AccumulateSkinnedMeshArea(mesh, bones, data.BoneSkinAreas, out double meshArea);
                data.TotalSkinnedMeshArea += meshArea;
            }

            foreach (var mr in avatarRoot.GetComponentsInChildren<MeshRenderer>(true))
            {
                if (mr == null || !mr.enabled || !mr.gameObject.activeInHierarchy) continue;
                var mf = mr.GetComponent<MeshFilter>();
                if (mf == null || mf.sharedMesh == null) continue;

                double area = ComputeMeshTriangleArea(mf.sharedMesh);
                if (area > 0d)
                {
                    data.RigidMeshes.Add(new RigidMeshEntry(mr.transform, area));
                }
            }

            return data;
        }

        /// <summary>
        /// Computes per-chain skin area weights, shared root weights, rigid accessory areas,
        /// and avatar-normalized visible contribution weights.
        /// </summary>
        internal static AvatarChainWeightsResult ComputeChainWeights(
            GameObject avatarRoot,
            IReadOnlyList<IReadOnlyList<Transform>> chainBones,
            IReadOnlyList<Transform> explicitSharedRoots = null)
        {
            AvatarAreaData areaData = CollectAvatarAreaData(avatarRoot);
            return ComputeChainWeights(areaData, chainBones, explicitSharedRoots);
        }

        /// <summary>
        /// Computes per-chain weights from pre-collected <see cref="AvatarAreaData"/>.
        /// </summary>
        internal static AvatarChainWeightsResult ComputeChainWeights(
            AvatarAreaData areaData,
            IReadOnlyList<IReadOnlyList<Transform>> chainBones,
            IReadOnlyList<Transform> explicitSharedRoots = null)
        {
            var result = new AvatarChainWeightsResult();
            if (chainBones == null || chainBones.Count == 0)
            {
                return result;
            }

            areaData ??= new AvatarAreaData();

            // Count how many chains reference each bone so shared roots/bones are never double-counted.
            var boneRefCount = new Dictionary<Transform, int>();
            var uniqueBonesPerChain = new List<HashSet<Transform>>(chainBones.Count);
            for (int c = 0; c < chainBones.Count; c++)
            {
                var set = new HashSet<Transform>();
                IReadOnlyList<Transform> bones = chainBones[c];
                if (bones != null)
                {
                    for (int i = 0; i < bones.Count; i++)
                    {
                        Transform b = bones[i];
                        if (b != null && set.Add(b))
                        {
                            boneRefCount.TryGetValue(b, out int count);
                            boneRefCount[b] = count + 1;
                        }
                    }
                }
                uniqueBonesPerChain.Add(set);
            }

            var sharedRootSet = new HashSet<Transform>();
            foreach (var kv in boneRefCount)
            {
                if (kv.Value > 1)
                {
                    sharedRootSet.Add(kv.Key);
                }
            }

            // Explicit shared roots (e.g. branching root excluded from sub-chains in Ignore/First mode)
            // are tracked separately without duplicating into chain exclusive weights.
            if (explicitSharedRoots != null)
            {
                for (int i = 0; i < explicitSharedRoots.Count; i++)
                {
                    Transform sr = explicitSharedRoots[i];
                    if (sr != null)
                    {
                        sharedRootSet.Add(sr);
                    }
                }
            }

            foreach (Transform sr in sharedRootSet)
            {
                if (areaData.BoneSkinAreas.TryGetValue(sr, out double area))
                {
                    result.TotalSharedRootSkinArea += area;
                }
            }

            // Map each bone in any chain to its chain index (exclusive bones only) for rigid mesh attribution.
            var exclusiveBoneToChain = new Dictionary<Transform, int>();
            for (int c = 0; c < uniqueBonesPerChain.Count; c++)
            {
                var chainResult = new ChainAreaResult();
                foreach (Transform b in uniqueBonesPerChain[c])
                {
                    double boneArea = areaData.BoneSkinAreas.TryGetValue(b, out double a) ? a : 0d;
                    if (sharedRootSet.Contains(b))
                    {
                        chainResult.SharedRootSkinArea += boneArea;
                    }
                    else
                    {
                        chainResult.ExclusiveSkinArea += boneArea;
                        exclusiveBoneToChain[b] = c;
                    }
                }

                result.TotalExclusiveChainSkinArea += chainResult.ExclusiveSkinArea;
                result.Chains.Add(chainResult);
            }

            // Attribute rigid MeshRenderers under skinless driven bones to their nearest ancestor chain bone.
            foreach (RigidMeshEntry rigid in areaData.RigidMeshes)
            {
                Transform cursor = rigid.Transform;
                while (cursor != null)
                {
                    if (exclusiveBoneToChain.TryGetValue(cursor, out int chainIdx))
                    {
                        bool hasSkin = areaData.BoneSkinAreas.TryGetValue(cursor, out double skinArea) && skinArea > 0d;
                        if (!hasSkin)
                        {
                            result.Chains[chainIdx].RigidArea += rigid.Area;
                            result.TotalRigidArea += rigid.Area;
                        }
                        break;
                    }

                    if (sharedRootSet.Contains(cursor))
                    {
                        // Under a shared root; record separately without attributing to any single branch.
                        bool hasSkin = areaData.BoneSkinAreas.TryGetValue(cursor, out double skinArea) && skinArea > 0d;
                        if (!hasSkin)
                        {
                            result.TotalSharedRootRigidArea += rigid.Area;
                            result.TotalRigidArea += rigid.Area;
                        }
                        break;
                    }

                    cursor = cursor.parent;
                }
            }

            // Normalize across chains within the avatar; fallback to equal weights if skin area total is 0.
            if (result.TotalExclusiveChainSkinArea > 0d)
            {
                result.WeightBasis = "skinArea";
                for (int c = 0; c < result.Chains.Count; c++)
                {
                    result.Chains[c].NormalizedVisibleWeight =
                        result.Chains[c].ExclusiveSkinArea / result.TotalExclusiveChainSkinArea;
                }
            }
            else
            {
                result.WeightBasis = "equalWeightFallback";
                double equalWeight = 1d / result.Chains.Count;
                for (int c = 0; c < result.Chains.Count; c++)
                {
                    result.Chains[c].NormalizedVisibleWeight = equalWeight;
                }
            }

            return result;
        }

        internal static double ComputeMeshTriangleArea(Mesh mesh)
        {
            if (mesh == null) return 0d;
            Vector3[] vertices = mesh.vertices;
            if (vertices == null || vertices.Length == 0) return 0d;

            int subMeshCount = mesh.subMeshCount;
            double totalArea = 0d;
            for (int sm = 0; sm < subMeshCount; sm++)
            {
                int[] triangles = mesh.GetTriangles(sm);
                if (triangles == null) continue;
                for (int i = 0; i + 2 < triangles.Length; i += 3)
                {
                    int i0 = triangles[i];
                    int i1 = triangles[i + 1];
                    int i2 = triangles[i + 2];
                    if ((uint)i0 >= (uint)vertices.Length ||
                        (uint)i1 >= (uint)vertices.Length ||
                        (uint)i2 >= (uint)vertices.Length)
                    {
                        continue;
                    }

                    double triArea = TriangleArea(vertices[i0], vertices[i1], vertices[i2]);
                    if (triArea > 0d) totalArea += triArea;
                }
            }

            return totalArea;
        }

        private static void AccumulateSkinnedMeshArea(
            Mesh mesh,
            Transform[] bones,
            Dictionary<Transform, double> boneSkinAreas,
            out double totalMeshArea)
        {
            totalMeshArea = 0d;
            Vector3[] vertices = mesh.vertices;
            if (vertices == null || vertices.Length == 0) return;

            var vertexAreas = new double[vertices.Length];
            int subMeshCount = mesh.subMeshCount;
            for (int sm = 0; sm < subMeshCount; sm++)
            {
                int[] triangles = mesh.GetTriangles(sm);
                if (triangles == null) continue;
                for (int i = 0; i + 2 < triangles.Length; i += 3)
                {
                    int i0 = triangles[i];
                    int i1 = triangles[i + 1];
                    int i2 = triangles[i + 2];
                    if ((uint)i0 >= (uint)vertices.Length ||
                        (uint)i1 >= (uint)vertices.Length ||
                        (uint)i2 >= (uint)vertices.Length)
                    {
                        continue;
                    }

                    double triArea = TriangleArea(vertices[i0], vertices[i1], vertices[i2]);
                    if (triArea <= 0d) continue;

                    totalMeshArea += triArea;
                    double share = triArea / 3d;
                    vertexAreas[i0] += share;
                    vertexAreas[i1] += share;
                    vertexAreas[i2] += share;
                }
            }

            if (totalMeshArea <= 0d) return;

            NativeArray<byte> bonesPerVertex = mesh.GetBonesPerVertex();
            NativeArray<BoneWeight1> allWeights = mesh.GetAllBoneWeights();
            if (bonesPerVertex.IsCreated && bonesPerVertex.Length == vertices.Length && allWeights.IsCreated)
            {
                int offset = 0;
                for (int v = 0; v < vertices.Length; v++)
                {
                    int count = bonesPerVertex[v];
                    double vArea = vertexAreas[v];
                    if (vArea <= 0d || count <= 0)
                    {
                        offset += count;
                        continue;
                    }

                    double weightSum = 0d;
                    for (int k = 0; k < count && offset + k < allWeights.Length; k++)
                    {
                        BoneWeight1 bw = allWeights[offset + k];
                        if (bw.weight > 0f && !float.IsNaN(bw.weight) && !float.IsInfinity(bw.weight) &&
                            (uint)bw.boneIndex < (uint)bones.Length && bones[bw.boneIndex] != null)
                        {
                            weightSum += bw.weight;
                        }
                    }

                    if (weightSum > 0d)
                    {
                        for (int k = 0; k < count && offset + k < allWeights.Length; k++)
                        {
                            BoneWeight1 bw = allWeights[offset + k];
                            if (bw.weight > 0f && !float.IsNaN(bw.weight) && !float.IsInfinity(bw.weight) &&
                                (uint)bw.boneIndex < (uint)bones.Length && bones[bw.boneIndex] != null)
                            {
                                Transform bone = bones[bw.boneIndex];
                                boneSkinAreas.TryGetValue(bone, out double current);
                                boneSkinAreas[bone] = current + vArea * (bw.weight / weightSum);
                            }
                        }
                    }

                    offset += count;
                }
                return;
            }

            // Fallback to legacy 4-bone weights if GetBonesPerVertex/GetAllBoneWeights are unavailable.
            BoneWeight[] legacyWeights = mesh.boneWeights;
            if (legacyWeights == null || legacyWeights.Length != vertices.Length) return;

            for (int v = 0; v < vertices.Length; v++)
            {
                double vArea = vertexAreas[v];
                if (vArea <= 0d) continue;

                BoneWeight bw = legacyWeights[v];
                double sum = 0d;
                if (IsValidWeight(bw.boneIndex0, bw.weight0, bones)) sum += bw.weight0;
                if (IsValidWeight(bw.boneIndex1, bw.weight1, bones)) sum += bw.weight1;
                if (IsValidWeight(bw.boneIndex2, bw.weight2, bones)) sum += bw.weight2;
                if (IsValidWeight(bw.boneIndex3, bw.weight3, bones)) sum += bw.weight3;
                if (sum <= 0d) continue;

                AddLegacyBoneArea(bw.boneIndex0, bw.weight0, sum, vArea, bones, boneSkinAreas);
                AddLegacyBoneArea(bw.boneIndex1, bw.weight1, sum, vArea, bones, boneSkinAreas);
                AddLegacyBoneArea(bw.boneIndex2, bw.weight2, sum, vArea, bones, boneSkinAreas);
                AddLegacyBoneArea(bw.boneIndex3, bw.weight3, sum, vArea, bones, boneSkinAreas);
            }
        }

        private static bool IsValidWeight(int boneIndex, float weight, Transform[] bones)
        {
            return weight > 0f && !float.IsNaN(weight) && !float.IsInfinity(weight) &&
                   (uint)boneIndex < (uint)bones.Length && bones[boneIndex] != null;
        }

        private static void AddLegacyBoneArea(
            int boneIndex,
            float weight,
            double weightSum,
            double vertexArea,
            Transform[] bones,
            Dictionary<Transform, double> boneSkinAreas)
        {
            if (!IsValidWeight(boneIndex, weight, bones)) return;
            Transform bone = bones[boneIndex];
            boneSkinAreas.TryGetValue(bone, out double current);
            boneSkinAreas[bone] = current + vertexArea * (weight / weightSum);
        }

        private static double TriangleArea(Vector3 p0, Vector3 p1, Vector3 p2)
        {
            double ax = (double)p1.x - p0.x;
            double ay = (double)p1.y - p0.y;
            double az = (double)p1.z - p0.z;
            double bx = (double)p2.x - p0.x;
            double by = (double)p2.y - p0.y;
            double bz = (double)p2.z - p0.z;

            double cx = ay * bz - az * by;
            double cy = az * bx - ax * bz;
            double cz = ax * by - ay * bx;
            double mag = Math.Sqrt(cx * cx + cy * cy + cz * cz);
            if (double.IsNaN(mag) || double.IsInfinity(mag)) return 0d;
            return 0.5d * mag;
        }
    }
}
