using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace AvatarTransmute
{
    internal sealed class BlendShapeDeltas
    {
        internal Vector3[] positions, normals, tangents;
    }

    /// <summary>
    /// Unity's blend shape evaluation (as SkinnedMeshRenderer.BakeMesh shows it) and the single frame VRM
    /// can hold. Validation, preview and export all read blend shapes through this class.
    /// </summary>
    internal static class BlendShapeFrames
    {
        internal const float FullWeight = 100f;
        private const float FullWeightTolerance = 0.001f;
        // Unity draws nothing for a weight up to this size unless the first frame is negative.
        private const float IgnoredWeight = 0.0001f;
        // One pixel of a 1080-line view with a 60 degree field of view, seen from 1 m.
        internal const float VisibleErrorMeters = 0.001f;

        internal readonly struct LinearError
        {
            internal readonly float Meters, Weight;
            internal LinearError(float meters, float weight) { Meters = meters; Weight = weight; }
            internal bool Visible => Meters > VisibleErrorMeters;
            internal string Describe(string shape) => $"「{shape}」（重み {Weight:0.#} で最大 {Meters * 1000f:0.0} mm）";
        }

        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

        /// <summary>The VRM frame, D(100), exists. Unity itself draws infinity for a lone frame of weight 0.</summary>
        internal static bool CanExport(Mesh mesh, int shape)
        {
            if (!mesh || shape < 0 || shape >= mesh.blendShapeCount) return false;
            int count = mesh.GetBlendShapeFrameCount(shape);
            if (count < 1) return false;
            for (int frame = 0; frame < count; frame++)
                if (!Finite(mesh.GetBlendShapeFrameWeight(shape, frame))) return false;
            return Blend(mesh, shape, FullWeight).All(term => Finite(term.factor));
        }

        /// <summary>One frame: every weight is a multiple of the exported frame.</summary>
        internal static bool IsLinear(Mesh mesh, int shape) => mesh.GetBlendShapeFrameCount(shape) == 1;

        /// <summary>The shape at weight 100, which VRM plays back at 1.</summary>
        internal static BlendShapeDeltas AtFullWeight(Mesh mesh, int shape) =>
            IsLinear(mesh, shape) &&
            Mathf.Abs(mesh.GetBlendShapeFrameWeight(shape, 0) - FullWeight) <= FullWeightTolerance
                ? Read(mesh, shape, 0)
                : Combine(mesh, shape, Blend(mesh, shape, FullWeight));

        internal static BlendShapeDeltas At(Mesh mesh, int shape, float weight)
        {
            var terms = Blend(mesh, shape, weight);
            bool ignored = Mathf.Abs(weight) <= IgnoredWeight && mesh.GetBlendShapeFrameWeight(shape, 0) >= 0f;
            // A negative weight under a first frame of weight 0 is infinite in Unity; leave the mesh as it is.
            return Combine(mesh, shape, ignored || !terms.All(term => Finite(term.factor))
                ? Array.Empty<(int, float)>() : terms);
        }

        // Before the first frame Unity scales that frame; past the last one it scales the last frame and
        // drops the one before it instead of extrapolating both.
        private static (int frame, float factor)[] Blend(Mesh mesh, int shape, float weight)
        {
            int last = mesh.GetBlendShapeFrameCount(shape) - 1;
            float first = mesh.GetBlendShapeFrameWeight(shape, 0);
            if (last == 0 || weight < first) return new[] { (0, weight / first) };
            int upper = 1;
            while (upper < last && mesh.GetBlendShapeFrameWeight(shape, upper) < weight) upper++;
            float low = mesh.GetBlendShapeFrameWeight(shape, upper - 1);
            float t = (weight - low) / (mesh.GetBlendShapeFrameWeight(shape, upper) - low);
            if (t <= 0f) return new[] { (upper - 1, 1f) };
            return t >= 1f ? new[] { (upper, t) } : new[] { (upper - 1, 1f - t), (upper, t) };
        }

        private static BlendShapeDeltas Read(Mesh mesh, int shape, int frame)
        {
            var result = new BlendShapeDeltas
            {
                positions = new Vector3[mesh.vertexCount],
                normals = new Vector3[mesh.vertexCount],
                tangents = new Vector3[mesh.vertexCount]
            };
            mesh.GetBlendShapeFrameVertices(shape, frame, result.positions, result.normals, result.tangents);
            return result;
        }

        private static BlendShapeDeltas Combine(Mesh mesh, int shape, (int frame, float factor)[] terms)
        {
            BlendShapeDeltas result = null;
            foreach (var term in terms)
            {
                var frame = Read(mesh, shape, term.frame);
                Scale(frame.positions, term.factor);
                Scale(frame.normals, term.factor);
                Scale(frame.tangents, term.factor);
                if (result == null) { result = frame; continue; }
                Add(result, frame, 1f);
            }
            return result ?? new BlendShapeDeltas
            {
                positions = new Vector3[mesh.vertexCount],
                normals = new Vector3[mesh.vertexCount],
                tangents = new Vector3[mesh.vertexCount]
            };
        }

        private static void Scale(Vector3[] values, float factor)
        {
            if (factor == 1f) return;
            for (int i = 0; i < values.Length; i++) values[i] *= factor;
        }

        private static void Add(BlendShapeDeltas target, BlendShapeDeltas other, float factor)
        {
            for (int i = 0; i < target.positions.Length; i++)
            {
                target.positions[i] += other.positions[i] * factor;
                target.normals[i] += other.normals[i] * factor;
                target.tangents[i] += other.tangents[i] * factor;
            }
        }

        /// <summary>
        /// The frame to write. A shape whose current look is baked into the base mesh while it stays
        /// movable (<see cref="BlendShapeUsage.BakedAndKept"/>) starts from that look and still ends at D(100).
        /// </summary>
        internal static BlendShapeDeltas ForExport(Mesh mesh, int shape, float? bakedWeight)
        {
            var result = AtFullWeight(mesh, shape);
            if (bakedWeight.HasValue) Add(result, At(mesh, shape, bakedWeight.Value), -1f);
            return result;
        }

        /// <summary>
        /// Largest distance, in the avatar's space, between Unity's shape and VRM's straight line to D(100)
        /// over the weights 0 to <paramref name="expressionWeight"/> and at <paramref name="shownWeight"/>.
        /// Both paths are straight between frames, so the frames and the ends are the only candidates.
        /// </summary>
        internal static LinearError MeasureLinearError(GameObject root, Renderer renderer, Mesh mesh, int shape,
            float expressionWeight, float shownWeight)
        {
            if (IsLinear(mesh, shape)) return default;
            var weights = new List<float>();
            if (Mathf.Abs(shownWeight) > IgnoredWeight) weights.Add(shownWeight);
            if (expressionWeight > IgnoredWeight)
            {
                weights.Add(expressionWeight);
                if (mesh.GetBlendShapeFrameWeight(shape, 0) < 0f) weights.Add(0f);
                for (int frame = 0; frame < mesh.GetBlendShapeFrameCount(shape); frame++)
                {
                    float weight = mesh.GetBlendShapeFrameWeight(shape, frame);
                    if (weight >= 0f && weight < expressionWeight) weights.Add(weight);
                }
            }
            if (weights.Count == 0) return default;

            var full = AtFullWeight(mesh, shape).positions;
            var toAvatar = VertexMatrices(root, renderer, mesh);
            float largest = 0f, at = 0f;
            foreach (float weight in weights.Distinct())
            {
                var terms = Blend(mesh, shape, weight);
                if (!terms.All(term => Finite(term.factor))) continue;
                var actual = Combine(mesh, shape, terms).positions;
                for (int i = 0; i < full.Length; i++)
                {
                    var difference = actual[i] - full[i] * (weight / FullWeight);
                    if (difference == Vector3.zero) continue;
                    float distance = toAvatar(i, difference).magnitude;
                    if (distance <= largest) continue;
                    largest = distance;
                    at = weight;
                }
            }
            return new LinearError(largest, at);
        }

        private static Func<int, Vector3, Vector3> VertexMatrices(GameObject root, Renderer renderer, Mesh mesh)
        {
            var toRoot = root.transform.worldToLocalMatrix;
            var own = toRoot * renderer.transform.localToWorldMatrix;
            var bones = (renderer as SkinnedMeshRenderer)?.bones;
            var bindposes = mesh.bindposes;
            var weights = mesh.boneWeights;
            if (bones == null || bones.Length == 0 || bones.Length != bindposes.Length || weights.Length != mesh.vertexCount)
                return (_, delta) => own.MultiplyVector(delta);
            var matrices = new Matrix4x4[bones.Length];
            for (int i = 0; i < bones.Length; i++)
                matrices[i] = bones[i] ? toRoot * bones[i].localToWorldMatrix * bindposes[i] : own;
            return (vertex, delta) =>
            {
                var w = weights[vertex];
                Vector3 Term(int bone, float weight) => weight > 0f && bone >= 0 && bone < matrices.Length
                    ? matrices[bone].MultiplyVector(delta) * weight : Vector3.zero;
                return Term(w.boneIndex0, w.weight0) + Term(w.boneIndex1, w.weight1) +
                    Term(w.boneIndex2, w.weight2) + Term(w.boneIndex3, w.weight3);
            };
        }
    }
}
