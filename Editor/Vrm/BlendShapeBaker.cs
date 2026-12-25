using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace AvatarTransmute
{
    internal sealed class BlendShapeBakedGeometry
    {
        internal Vector3[] positions, normals;
        internal Vector4[] tangents;
    }

    internal static class BlendShapeBaker
    {
        private static bool IsFinite(Vector3 value) =>
            !float.IsNaN(value.x) && !float.IsInfinity(value.x) &&
            !float.IsNaN(value.y) && !float.IsInfinity(value.y) &&
            !float.IsNaN(value.z) && !float.IsInfinity(value.z);

        private static bool IsUsableDirection(Vector3 value)
        {
            if (!IsFinite(value)) return false;
            float squaredMagnitude = value.sqrMagnitude;
            return !float.IsNaN(squaredMagnitude) && !float.IsInfinity(squaredMagnitude) && squaredMagnitude > 1e-12f;
        }

        private static Vector3 TangentFallback(Vector3 original, Vector3 normal)
        {
            if (IsUsableDirection(original))
                return original.normalized;
            if (IsUsableDirection(normal))
            {
                normal.Normalize();
                Vector3 axis = Mathf.Abs(Vector3.Dot(normal, Vector3.up)) < 0.999f
                    ? Vector3.up : Vector3.right;
                var perpendicular = Vector3.Cross(axis, normal);
                if (perpendicular.sqrMagnitude > 1e-12f) return perpendicular.normalized;
            }
            return Vector3.right;
        }

        /// <summary>Adds the shapes at their current weights to the base mesh.</summary>
        internal static BlendShapeBakedGeometry Bake(SkinnedMeshRenderer skin, Mesh mesh, IEnumerable<int> shapeIndices)
        {
            if (!skin || !mesh) throw new ArgumentNullException();
            var positions = mesh.vertices.ToArray();
            var normals = mesh.normals.ToArray();
            var tangents = mesh.tangents.ToArray();
            var normalDelta = normals.Length == mesh.vertexCount ? new Vector3[mesh.vertexCount] : null;
            var tangentDelta = tangents.Length == mesh.vertexCount ? new Vector3[mesh.vertexCount] : null;

            foreach (int shape in shapeIndices ?? Enumerable.Empty<int>())
            {
                if (!BlendShapeFrames.CanExport(mesh, shape)) continue;
                var delta = BlendShapeFrames.At(mesh, shape, skin.GetBlendShapeWeight(shape));
                for (int i = 0; i < mesh.vertexCount; i++)
                {
                    positions[i] += delta.positions[i];
                    if (normalDelta != null) normalDelta[i] += delta.normals[i];
                    if (tangentDelta != null) tangentDelta[i] += delta.tangents[i];
                }
            }

            if (normalDelta != null)
                for (int i = 0; i < normals.Length; i++)
                {
                    var n = normals[i] + normalDelta[i];
                    if (n.sqrMagnitude > 1e-12f) normals[i] = n.normalized;
                }
            if (tangentDelta != null)
                for (int i = 0; i < tangents.Length; i++)
                {
                    var xyz = new Vector3(tangents[i].x, tangents[i].y, tangents[i].z) + tangentDelta[i];
                    if (!IsUsableDirection(xyz))
                        xyz = TangentFallback(new Vector3(tangents[i].x, tangents[i].y, tangents[i].z),
                            normals.Length == mesh.vertexCount ? normals[i] : Vector3.zero);
                    else xyz.Normalize();
                    float w = tangents[i].w;
                    w = float.IsNaN(w) || float.IsInfinity(w) || Mathf.Abs(w) <= 1e-12f
                        ? 1f : w < 0 ? -1f : 1f;
                    tangents[i] = new Vector4(xyz.x, xyz.y, xyz.z, w);
                }
            return new BlendShapeBakedGeometry { positions = positions, normals = normals, tangents = tangents };
        }
    }
}
