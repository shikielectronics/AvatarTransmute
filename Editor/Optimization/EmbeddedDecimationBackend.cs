using System;
using UnityEngine;
using AvatarTransmute.ThirdParty.UnityMeshSimplifier;

namespace AvatarTransmute
{
    // Legacy fallback implementation. Product decimation does not call this backend;
    // the in-house Burst engine is the active fast and appearance path.
    internal static class EmbeddedDecimationBackend
    {
        internal static Mesh Simplify(Mesh source, float ratio, bool preserveSeams, bool evaluateAppearance,
            bool[] vertexLocks = null, int? targetTriangles = null)
        {
            if (!source) throw new ArgumentNullException(nameof(source));
            if (float.IsNaN(ratio) || float.IsInfinity(ratio) || ratio <= 0f || ratio >= 1f)
                throw new ArgumentOutOfRangeException(nameof(ratio));
            var options = SimplificationOptions.Default;
            options.PreserveBorderEdges = preserveSeams;
            options.PreserveUVSeamEdges = preserveSeams;
            options.PreserveUVFoldoverEdges = preserveSeams;
            // Exact-position links allow the QEM solver to reduce meshes whose UV or
            // material seams duplicate vertices; the seam protection remains active.
            options.EnableSmartLink = true;
            // The external appearance check samples the output, so its iterations
            // can omit the expensive per-edge curvature term. Unguarded mode keeps it.
            options.PreserveSurfaceCurvature = !evaluateAppearance;
            var simplifier = new MeshSimplifier { SimplificationOptions = options };
            simplifier.Initialize(source);
            if (vertexLocks != null) simplifier.SetVertexLocks(vertexLocks);
            if (targetTriangles.HasValue) simplifier.SimplifyMeshToTarget(targetTriangles.Value);
            else simplifier.SimplifyMesh(ratio);
            return simplifier.ToMesh();
        }
    }
}
