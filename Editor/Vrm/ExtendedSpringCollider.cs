using AvatarTransmute.ThirdParty.Newtonsoft.Json.Linq;
using UnityEngine;

namespace AvatarTransmute
{
    internal static class ExtendedSpringCollider
    {
        internal const string Name = "VRMC_springBone_extended_collider";
        internal const float PlaneFallbackRadius = 10f;
        // A client without the extension sees the fallback sphere. If the two known VRM 1.0
        // runtime scale definitions differ (non-uniform scale), the sphere written for the
        // larger value retreats from the plane for the smaller one. Report a gap this large.
        internal const float PlaneFallbackRetreatWarning = 0.005f;

        internal static JObject Plane(int node, Vector3 offset, Vector3 normal)
        {
            normal = normal.normalized;
            var shape = new JObject { ["plane"] = new JObject {
                ["offset"] = VrmExporter.Vector(offset), ["normal"] = VrmExporter.Vector(normal) } };
            return Create(node, shape, Sphere(offset - normal * PlaneFallbackRadius, PlaneFallbackRadius));
        }

        internal static JObject PlaneGltf(int node, Vector3 gltfOffset, Vector3 gltfNormal)
        {
            gltfNormal = gltfNormal.normalized;
            var shape = new JObject { ["plane"] = new JObject {
                ["offset"] = VecGltf(gltfOffset), ["normal"] = VecGltf(gltfNormal) } };
            var fallbackOffset = gltfOffset - gltfNormal * PlaneFallbackRadius;
            var fallback = new JObject { ["sphere"] = new JObject {
                ["offset"] = VecGltf(fallbackOffset), ["radius"] = PlaneFallbackRadius } };
            return Create(node, shape, fallback);
        }

        internal static JObject InsideSphereGltf(int node, Vector3 gltfOffset, float radius)
        {
            var shape = new JObject { ["sphere"] = new JObject {
                ["offset"] = VecGltf(gltfOffset), ["radius"] = radius, ["inside"] = true } };
            var fallback = new JObject { ["sphere"] = new JObject {
                ["offset"] = new JArray(0f, -10000f, 0f), ["radius"] = 0f } };
            return Create(node, shape, fallback);
        }

        private static JArray VecGltf(Vector3 v) => new JArray(v.x, v.y, v.z);

        internal static JObject Inside(int node, JObject shape)
        {
            // The fallback approximates omission. An exterior collider at the original position would push joints out.
            var inside = (JObject)shape.DeepClone();
            (inside["sphere"] ?? inside["capsule"])["inside"] = true;
            return Create(node, inside, Sphere(Vector3.down * 10000f, 0));
        }

        private static JObject Sphere(Vector3 offset, float radius) => new JObject { ["sphere"] = new JObject {
            ["offset"] = VrmExporter.Vector(offset), ["radius"] = radius } };

        private static JObject Create(int node, JObject shape, JObject fallback) => new JObject {
            ["node"] = node, ["shape"] = fallback, ["extensions"] = new JObject {
                [Name] = new JObject { ["specVersion"] = "1.0", ["shape"] = shape } } };

        internal static JToken Shape(JToken collider) => collider["extensions"]?[Name]?["shape"];

        // Construct the fallback in model space so a small bone scale does not make it
        // ineffective and a non-uniform scale does not move it above the plane.
        // The matrix-only overload keeps the legacy inverse-transpose normal for callers that
        // predate the VRM1 runtime measurement; output paths use the runtime normal below.
        internal static JObject TangentSphere(JObject plane, Matrix4x4 matrix) =>
            TangentSphere(plane, matrix, SpringRestPose.Scale(matrix), false);

        // VRM 1.0 runtime: the plane normal is the linear-part transform of the local normal,
        // so the fallback sphere must be tangent to that plane, not the inverse-transpose one.
        // The radius is back-calculated with the larger of the two known runtime scales.
        internal static JObject TangentSphere(JObject plane, Matrix4x4 matrix, Quaternion hierarchyRotation) =>
            TangentSphere(plane, matrix, SpringRestPose.Vrm1RuntimeScaleUpperBound(matrix, hierarchyRotation), true);

        // The caller supplies the max-axis scale so VRM0 fitting can use its own runtime rule
        // (Transform.lossyScale). The plane normal matches the runtime plane used by the fit.
        internal static JObject TangentSphere(JObject plane, Matrix4x4 matrix, float scale) =>
            TangentSphere(plane, matrix, scale, true);

        private static JObject TangentSphere(JObject plane, Matrix4x4 matrix, float scale, bool runtimeNormal)
        {
            var localNormal = SpringRestPose.Vector(plane["normal"], Vector3.up);
            var offset = matrix.MultiplyPoint3x4(SpringRestPose.Vector(plane["offset"], Vector3.zero));
            var normal = runtimeNormal
                ? PlaneNormal(matrix, localNormal)
                : matrix.inverse.transpose.MultiplyVector(localNormal).normalized;
            if (normal.sqrMagnitude < 0.5f || scale <= 0 || float.IsNaN(scale) || float.IsInfinity(scale)) return null;
            var center = matrix.inverse.MultiplyPoint3x4(offset - normal * PlaneFallbackRadius);
            float radius = PlaneFallbackRadius / scale;
            if (float.IsNaN(center.sqrMagnitude) || float.IsInfinity(center.sqrMagnitude) || float.IsInfinity(radius)) return null;
            return new JObject { ["offset"] = new JArray(center.x, center.y, center.z),
                ["radius"] = radius };
        }

        // UniVRM's runtime collision normalizes the matrix-transformed normal directly
        // (MathHelper.MultiplyVector: linear part, including scale/shear). It does not use
        // the inverse transpose. Diagnostics and radius caps must measure the same plane.
        internal static Vector3 PlaneNormal(Matrix4x4 matrix, Vector3 localNormal) =>
            matrix.MultiplyVector(localNormal).normalized;

        // Inverse of PlaneNormal: the local normal whose matrix-transformed (linear part)
        // direction is the requested world design normal. The inverse transpose is wrong here
        // because the runtime transforms normals with the forward linear part.
        internal static Vector3 PlaneLocalNormal(Matrix4x4 matrix, Vector3 worldNormal) =>
            matrix.inverse.MultiplyVector(worldNormal).normalized;

        // Gap between the plane and the fallback sphere at a given runtime scale multiplier.
        // The exported local radius is PlaneFallbackRadius / upper, so the sphere radius the
        // runtime sees is that value times its own multiplier.
        internal static float PlaneFallbackGap(Matrix4x4 matrix, Quaternion hierarchyRotation,
            float runtimeScale)
        {
            float upper = SpringRestPose.Vrm1RuntimeScaleUpperBound(matrix, hierarchyRotation);
            if (float.IsNaN(upper) || float.IsInfinity(upper) || upper <= 1e-6f) return 0f;
            if (float.IsNaN(runtimeScale) || float.IsInfinity(runtimeScale) || runtimeScale <= 0f) return 0f;
            return Mathf.Max(0f, PlaneFallbackRadius * (1f - runtimeScale / upper));
        }

        // Largest retreat among the two VRM 1.0 runtime scale definitions (bundled UniVRM's
        // hierarchy-rotation scale and com.vrmc.gltf's lossy scale).
        internal static float PlaneFallbackRetreat(Matrix4x4 matrix, Quaternion hierarchyRotation) =>
            PlaneFallbackGap(matrix, hierarchyRotation,
                Mathf.Min(SpringRestPose.Scale(matrix, hierarchyRotation), SpringRestPose.BasisScale(matrix)));

        // Distance used by UniVRM SpringBoneCollision before comparing radii. Exterior capsules
        // project the joint head onto the capsule axis and measure from that point to the joint
        // tail (TryResolveCapsuleCollision); spheres and inside shapes measure to the shape.
        // Export fitting uses this helper so it cannot diverge from the runtime test again.
        internal static float BodyDistance(JToken body, Matrix4x4 matrix, Vector3 point,
            Vector3? headPoint = null)
        {
            var localOffset = SpringRestPose.Vector(body["offset"], Vector3.zero);
            var from = matrix.MultiplyPoint3x4(localOffset);
            var to = matrix.MultiplyPoint3x4(SpringRestPose.Vector(body["tail"], localOffset));
            bool capsule = body["tail"] != null;
            bool inside = (bool?)body["inside"] == true;
            if (!inside && capsule && headPoint.HasValue)
            {
                // TryResolveCapsuleCollision: Q = joint head - capsule start; the nearest axis
                // point is chosen from the head, then the sphere test uses the joint tail.
                var axis = to - from;
                float lengthSquared = axis.sqrMagnitude;
                float t = lengthSquared > 1e-12f
                    ? Mathf.Clamp01(Vector3.Dot(headPoint.Value - from, axis) / lengthSquared)
                    : 0f;
                return Vector3.Distance(point, from + axis * t);
            }
            return SpringBodyDetection.SegmentDistance(point, from, to);
        }

        // Mirrors UniVRM SpringBoneCollision.TryCollide for the shapes written by this exporter.
        // - Exterior sphere/capsule: collider radius * the runtime's max-axis scale.
        // - Exterior capsule: the joint head is projected onto the collider axis first.
        // - Interior sphere/capsule: the written radius is used as-is; the node scale is not applied.
        // - Plane: normal is the matrix-transformed local normal, not the inverse transpose.
        // VRM 1.0 runtimes disagree on the exterior multiplier, so non-invasive checks use the
        // larger of the two candidate values (never smaller, so neither runtime can surprise it).
        internal static float RestPenetration(JToken shape, Matrix4x4 matrix, Vector3 point, float hitRadius,
            Vector3? headPoint = null, Quaternion? hierarchyRotation = null, bool vrm0 = false)
        {
            if (shape["plane"] is JObject plane)
            {
                var offset = matrix.MultiplyPoint3x4(SpringRestPose.Vector(plane["offset"], Vector3.zero));
                var normal = PlaneNormal(matrix, SpringRestPose.Vector(plane["normal"], Vector3.up));
                return hitRadius - Vector3.Dot(normal, point - offset);
            }
            bool capsule = shape["capsule"] != null;
            var body = capsule ? shape["capsule"] : shape["sphere"];
            bool inside = (bool?)body["inside"] == true;
            float distance = BodyDistance(body, matrix, point, headPoint);
            // UniVRM's inside-sphere/inside-capsule branches compare the exported radius with the
            // joint radius directly, even when the collider node is scaled.
            float radius = inside
                ? (float)body["radius"]
                : (float)body["radius"] * (vrm0
                    ? SpringRestPose.BasisScale(matrix)
                    : hierarchyRotation.HasValue
                        ? SpringRestPose.Vrm1RuntimeScaleUpperBound(matrix, hierarchyRotation.Value)
                        : SpringRestPose.Scale(matrix));
            return hitRadius + (inside ? distance - radius : radius - distance);
        }
    }
}
