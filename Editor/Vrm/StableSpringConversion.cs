using System;
using System.Linq;
using System.Collections.Generic;
using AvatarTransmute.ThirdParty.Newtonsoft.Json;
using AvatarTransmute.ThirdParty.Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace AvatarTransmute
{
    // VRM 0.x向けの参考係数をそのまま1.0へ適用せず、静止姿勢と移動安定性を優先する独自近似。
    internal static class StableSpringConversion
    {
        // A VRM center removes both translation and rotation from Verlet velocity. World
        // Immobile damps position only, so use the center only when translation is effectively
        // locked; below this cutoff its binary behavior erased the measured root_trans response.
        internal static float? WorldCenterImmobileThresholdOverride { get; set; }
        internal static float? AttachmentCenterImmobileThresholdOverride { get; set; }
        internal static float WorldCenterImmobileThreshold => WorldCenterImmobileThresholdOverride ?? 0.9999f;
        internal static float AttachmentCenterImmobileThreshold => AttachmentCenterImmobileThresholdOverride ?? 1f;
        internal const double CalibrationStepSeconds = 1d / 60d;
        internal const float Vrm0PlaneSagTolerance = 0.005f;
        // Shared with REST_COLLISION_OVERLAP: a radius increase may not consume this margin.
        internal const float RestContactSafetyMargin = 0.0001f;
        // WALK-02c walk-capture calibration:
        // World Immobile on a long, low-spring chain needs the same residual stiffness fit as
        // other Immobile modes. Fitted on 2 avatars and 1 walk clip; root-motion play is unverified.
        internal const float WorldImmobileBoostMinImmobile = 0.65f;
        internal const float WorldImmobileBoostMaxSpring = 0.40f;
        internal const float WorldImmobileCenterMinImmobile = 0.50f;
        internal const float WorldImmobileCenterMaxImmobile = 0.65f;
        internal const float WorldImmobileMinChainLength = 0.30f;
        internal const string ExpandedHitRadiusProperty = "transmuteExpandedHitRadius";
        internal const string OriginalHitRadiusProperty = "transmuteOriginalHitRadius";
        private const int Vrm0PlaneSphereLimit = 16;
        private const float Vrm0PlanePreferredRadius = 0.5f;
        private const float Vrm0PlaneRestClearance = RestContactSafetyMargin;
        private const float Vrm0PlaneStepTolerance = 0.000001f;
        private const float Vrm0PlaneStepSeconds = 1f / 60f;

        internal static bool IsSafeVrm0Plane(SpringRestPose pose, JArray nodes, JObject group, int colliderNode, JObject sphere)
        {
            var matrix = pose.Matrix(colliderNode);
            var offset = sphere["offset"];
            var center = matrix.MultiplyPoint3x4(new Vector3((float)offset["x"], (float)offset["y"], (float)offset["z"]));
            float radius = (float)sphere["radius"] * SpringRestPose.BasisScale(matrix);
            return TryGetVrm0PlaneChain(pose, nodes, group, colliderNode, out var points, out _, out _) &&
                IsClear(points, center, radius);
        }

        internal readonly struct Vrm0PlaneJoint
        {
            internal readonly int Node;
            internal readonly int Parent;
            internal readonly Vector3 Head;
            internal readonly Vector3 Tail;

            internal Vrm0PlaneJoint(int node, int parent, Vector3 head, Vector3 tail)
            {
                Node = node;
                Parent = parent;
                Head = head;
                Tail = tail;
            }
        }

        internal static bool TryGetVrm0PlaneChain(SpringRestPose pose, JArray nodes, JObject group, int colliderNode,
            out List<(Vector3 Point, float HitRadius)> points, out List<(Vector3 Root, float Reach)> patches,
            out List<Vrm0PlaneJoint> joints)
        {
            points = new List<(Vector3, float)>();
            patches = new List<(Vector3, float)>();
            joints = new List<Vrm0PlaneJoint>();
            float hitRadius = (float?)group["hitRadius"] ?? 0;
            var pending = new Stack<(int Node, Vector3 Position, float Length, float ParentReachHitRadius)>();
            foreach (int root in ((JArray)group["bones"]).Values<int>())
            {
                var rootPosition = pose.Matrix(root).MultiplyPoint3x4(Vector3.zero);
                float reach = 0;
                pending.Push((root, rootPosition, 0, 0));
                while (pending.Count > 0)
                {
                    var (node, position, length, parentReachHitRadius) = pending.Pop();
                    if (node == colliderNode) return false; // A moving collider cannot bound its own spring.
                    // VRM0 normalization leaves hitRadius as written and bakes the bone scales to one.
                    points.Add((position, hitRadius));
                    float scale = SpringRestPose.BasisScale(pose.Matrix(node));
                    // Preserve the B2 grid sizing while checking clearance in the normalized rest pose.
                    float reachHitRadius = hitRadius * Mathf.Max(1, scale);
                    reach = Mathf.Max(reach, length + Mathf.Max(reachHitRadius, parentReachHitRadius));
                    int parentNode = pose.Parent(node);
                    if (nodes[node]["children"] is JArray children && children.Count > 0)
                    {
                        // UniVRM uses the first child as the tail and updates the hierarchy in child order.
                        var tail = pose.Matrix((int)children[0]).MultiplyPoint3x4(Vector3.zero);
                        joints.Add(new Vrm0PlaneJoint(node, parentNode, position, tail));
                        for (int i = children.Count - 1; i >= 0; i--)
                        {
                            int child = (int)children[i];
                            var childPosition = pose.Matrix(child).MultiplyPoint3x4(Vector3.zero);
                            pending.Push((child, childPosition, length + Vector3.Distance(position, childPosition), reachHitRadius));
                        }
                    }
                    else if (parentNode >= 0)
                    {
                        var parent = pose.Matrix(parentNode).MultiplyPoint3x4(Vector3.zero);
                        var direction = (position - parent).normalized;
                        var tail = position + direction * 0.07f;
                        points.Add((tail, hitRadius));
                        joints.Add(new Vrm0PlaneJoint(node, parentNode, position, tail));
                        var reachTail = direction * (0.07f * scale);
                        reach = Mathf.Max(reach, length + reachTail.magnitude + reachHitRadius);
                    }
                }
                patches.Add((rootPosition, reach));
            }
            return patches.Count > 0;
        }

        internal sealed class Vrm0PlaneRest
        {
            internal readonly Vector3 Origin;
            internal readonly Vector3 Normal;
            internal readonly List<(Vector3 Point, float HitRadius)> ClearPoints = new List<(Vector3, float)>();
            internal readonly List<float> PenetrationDepths = new List<float>();
            private readonly Matrix4x4 matrix;
            private readonly JObject shape;

            internal Vrm0PlaneRest(Matrix4x4 matrix, JObject plane, List<(Vector3 Point, float HitRadius)> points)
            {
                this.matrix = matrix;
                shape = new JObject { ["plane"] = plane };
                Origin = matrix.MultiplyPoint3x4(SpringRestPose.Vector(plane["offset"], Vector3.zero));
                Normal = ExtendedSpringCollider.PlaneNormal(matrix,
                    SpringRestPose.Vector(plane["normal"], Vector3.up));
                foreach (var point in points)
                {
                    float depth = -SignedDistance(point.Point);
                    if (depth > 0) PenetrationDepths.Add(depth);
                    else ClearPoints.Add(point);
                }
            }

            // Reuse the single UniVRM-compatible plane distance used by diagnostics and caps.
            internal float SignedDistance(Vector3 point) =>
                -ExtendedSpringCollider.RestPenetration(shape, matrix, point, 0f);
        }

        internal static bool TryFitVrm0Plane(Matrix4x4 matrix, Vrm0PlaneRest rest,
            List<(Vector3 Root, float Reach)> patches,
            out JArray spheres, out float radius, out float sag, out bool limited, out int discarded)
        {
            spheres = new JArray();
            radius = sag = 0;
            limited = false;
            discarded = 0;
            var inverse = matrix.inverse;
            var origin = rest.Origin;
            var normal = rest.Normal;
            float scale = SpringRestPose.BasisScale(matrix);
            if (!(normal.sqrMagnitude >= 0.5f && scale > 0 && scale < float.PositiveInfinity)) return false;

            var u = Vector3.Cross(normal, Mathf.Abs(normal.y) < 0.9f ? Vector3.up : Vector3.right).normalized;
            var v = Vector3.Cross(normal, u);
            var disks = patches.Select(patch => (
                X: Vector3.Dot(patch.Root - origin, u), Y: Vector3.Dot(patch.Root - origin, v), patch.Reach)).ToArray();
            float minX = disks.Min(disk => disk.X - disk.Reach);
            float minY = disks.Min(disk => disk.Y - disk.Reach);
            float width = disks.Max(disk => disk.X + disk.Reach) - minX;
            float height = disks.Max(disk => disk.Y + disk.Reach) - minY;
            if (!(width >= 0 && height >= 0 && width < float.PositiveInfinity && height < float.PositiveInfinity))
                return false;

            // A square cell is furthest from its sphere at a corner, s / sqrt(2) from the tangent point.
            double tolerance = Vrm0PlaneSagTolerance;
            double spacing = Math.Sqrt(2 * tolerance * (2 * Vrm0PlanePreferredRadius - tolerance));
            double columnsNeeded = Math.Max(1, Math.Ceiling(width / spacing));
            double rowsNeeded = Math.Max(1, Math.Ceiling(height / spacing));
            limited = columnsNeeded * rowsNeeded > Vrm0PlaneSphereLimit;
            // On large patches, leave fewer colliders for each runtime joint to test and increase their radius.
            int columns = (int)(limited ? Math.Min(columnsNeeded, 3) : columnsNeeded);
            int rows = (int)(limited ? Math.Min(rowsNeeded, 3) : rowsNeeded);
            double halfWidth = 0.5 * width / columns;
            double halfHeight = 0.5 * height / rows;
            double cornerSquared = halfWidth * halfWidth + halfHeight * halfHeight;
            radius = (float)Math.Max(Vrm0PlanePreferredRadius, (cornerSquared + tolerance * tolerance) / (2 * tolerance));
            float localRadius = radius / scale;
            if (float.IsInfinity(radius) || !(localRadius > 0 && localRadius < float.PositiveInfinity)) return false;
            float exportedRadius = localRadius * scale;
            sag = (float)(cornerSquared / (radius + Math.Sqrt(radius * (double)radius - cornerSquared)));
            // Preserve the plane surface when some springs rely on it to resolve initial penetration.
            float retreatBudget = PlaneRetreatBudget(rest, sag);

            for (int row = 0; row < rows; row++)
            for (int column = 0; column < columns; column++)
            {
                double x = minX + (2 * column + 1) * halfWidth;
                double y = minY + (2 * row + 1) * halfHeight;
                if (!disks.Any(disk =>
                {
                    double dx = Math.Max(0, Math.Abs(disk.X - x) - halfWidth);
                    double dy = Math.Max(0, Math.Abs(disk.Y - y) - halfHeight);
                    return dx * dx + dy * dy <= (double)disk.Reach * disk.Reach;
                })) continue;

                var contact = origin + u * (float)x + v * (float)y;
                float retreat = PlaneRestRetreat(rest.ClearPoints, contact, normal, radius);
                var offset = inverse.MultiplyPoint3x4(contact - normal * (radius + retreat));
                if (!IsClearVrm0PlaneOffset(rest.ClearPoints, matrix, offset, exportedRadius))
                {
                    // Leave room for float error in the normal shift and the local-space round trip.
                    retreat += Mathf.Max(Vrm0PlaneRestClearance, radius * 0.000001f);
                    offset = inverse.MultiplyPoint3x4(contact - normal * (radius + retreat));
                }
                if (retreat > retreatBudget || !IsClearVrm0PlaneOffset(rest.ClearPoints, matrix, offset, exportedRadius))
                {
                    discarded++;
                    continue;
                }
                spheres.Add(Vrm0PlaneSphere(offset, localRadius));
            }
            return spheres.Count > 0;
        }

        internal static bool TryFitVrm0PlaneFallback(Matrix4x4 matrix, JObject plane, Vrm0PlaneRest rest,
            out JObject sphere, out float radius)
        {
            sphere = null;
            radius = 0;
            var tangent = ExtendedSpringCollider.TangentSphere(plane, matrix, SpringRestPose.BasisScale(matrix));
            if (tangent == null) return false;

            var offset = SpringRestPose.Vector(tangent["offset"], Vector3.zero);
            var center = matrix.MultiplyPoint3x4(offset);
            float localRadius = (float)tangent["radius"];
            radius = localRadius * SpringRestPose.BasisScale(matrix);
            if (!IsClear(rest.ClearPoints, center, radius))
            {
                var inverse = matrix.inverse;
                float retreat;
                if (rest.PenetrationDepths.Count == 0)
                {
                    // Preserve the conservative fallback fit for planes with no initial penetration.
                    float clearance = rest.ClearPoints.Min(point =>
                        Vector3.Dot(point.Point - center, rest.Normal) - point.HitRadius);
                    retreat = radius - clearance + Vrm0PlaneRestClearance;
                }
                else
                {
                    retreat = PlaneRestRetreat(rest.ClearPoints, center + rest.Normal * radius, rest.Normal, radius);
                }
                offset = inverse.MultiplyPoint3x4(center - rest.Normal * retreat);
                if (!IsClearVrm0PlaneOffset(rest.ClearPoints, matrix, offset, radius))
                {
                    retreat += Mathf.Max(Vrm0PlaneRestClearance, Mathf.Max(radius, center.magnitude) * 0.000001f);
                    offset = inverse.MultiplyPoint3x4(center - rest.Normal * retreat);
                    if (!IsClearVrm0PlaneOffset(rest.ClearPoints, matrix, offset, radius)) return false;
                }
                if (retreat > PlaneRetreatBudget(rest, 0)) return false;
            }
            sphere = Vrm0PlaneSphere(offset, localRadius);
            return true;
        }

        private static float PlaneRetreatBudget(Vrm0PlaneRest rest, float sag) => rest.PenetrationDepths.Count > 0
            ? Mathf.Max(0, Vrm0PlaneSagTolerance - sag) + Vrm0PlaneStepTolerance
            : float.PositiveInfinity;

        internal static void VerifyVrm0PlaneStep(Matrix4x4 matrix, Vrm0PlaneRest rest,
            List<(JObject Group, List<Vrm0PlaneJoint> Joints)> chains, JArray spheres, float sag,
            ref int discarded, out float maxRetreat, out int remainingTails, out float maxRemainingDepth)
        {
            var inverse = matrix.inverse;
            float scale = SpringRestPose.BasisScale(matrix);
            var adjusted = new HashSet<JToken>();
            while (true)
            {
                var worldSpheres = spheres.Cast<JObject>().Select(sphere =>
                {
                    var offset = sphere["offset"];
                    var local = new Vector3((float)offset["x"], (float)offset["y"], (float)offset["z"]);
                    return (Center: matrix.MultiplyPoint3x4(local), Radius: (float)sphere["radius"] * scale);
                }).ToArray();
                if (TryVrm0PlaneStep(rest, chains, worldSpheres, out var collision,
                    out remainingTails, out maxRemainingDepth))
                {
                    maxRetreat = worldSpheres.Length == 0 ? 0 : Mathf.Max(0, worldSpheres.Max(sphere =>
                        -rest.SignedDistance(sphere.Center) - sphere.Radius));
                    return;
                }

                var sphereToken = spheres[collision.Sphere];
                var (center, radius) = worldSpheres[collision.Sphere];
                // Give the offending sphere one chance to clear the projected tail within the sag budget.
                // Restart from rest because changing this sphere also changes downstream joint transforms.
                float shift = PlaneRestRetreat(
                    new List<(Vector3, float)> { (collision.Tail, collision.HitRadius) },
                    center + rest.Normal * radius, rest.Normal, radius, Vrm0PlaneStepTolerance);
                var offset = inverse.MultiplyPoint3x4(center - rest.Normal * shift);
                if (shift > 0 && adjusted.Add(sphereToken) &&
                    -rest.SignedDistance(matrix.MultiplyPoint3x4(offset)) - radius <= PlaneRetreatBudget(rest, sag) &&
                    IsClearVrm0PlaneOffset(rest.ClearPoints, matrix, offset, radius))
                {
                    sphereToken["offset"] = Vrm0PlaneOffset(offset);
                    continue;
                }
                spheres.RemoveAt(collision.Sphere);
                discarded++;
            }
        }

        private static bool TryVrm0PlaneStep(Vrm0PlaneRest rest, List<(JObject Group, List<Vrm0PlaneJoint> Joints)> chains,
            (Vector3 Center, float Radius)[] spheres, out (int Sphere, Vector3 Tail, float HitRadius) collision,
            out int remainingTails, out float maxRemainingDepth)
        {
            collision = default;
            remainingTails = 0;
            maxRemainingDepth = 0;
            foreach (var (group, joints) in chains)
            {
                float hitRadius = (float)group["hitRadius"];
                float stiffness = (float)group["stiffiness"];
                var dir = group["gravityDir"];
                // UniVRM reads VRM0 gravity as a Unity vector and reflects glTF node positions on Z.
                var gravity = new Vector3((float)dir["x"], (float)dir["y"], -(float)dir["z"]) * (float)group["gravityPower"];
                var moved = new Dictionary<int, (Vector3 RestHead, Vector3 Head, Quaternion Rotation)>();
                foreach (var joint in joints)
                {
                    var head = joint.Head;
                    var rotation = Quaternion.identity;
                    if (moved.TryGetValue(joint.Parent, out var parent))
                    {
                        rotation = parent.Rotation;
                        head = parent.Head + rotation * (head - parent.RestHead);
                    }
                    var restDirection = joint.Tail - joint.Head;
                    float length = restDirection.magnitude;
                    var direction = rotation * restDirection.normalized;
                    // PrevTail == CurrentTail at startup. No center motion or external force is applied.
                    var verlet = joint.Tail + direction * stiffness * Vrm0PlaneStepSeconds + gravity * Vrm0PlaneStepSeconds;
                    var nextTail = head + (verlet - head).normalized * length;
                    bool startedClear = rest.SignedDistance(joint.Tail) >= 0;
                    for (int i = 0; i < spheres.Length; i++)
                    {
                        var (center, radius) = spheres[i];
                        var delta = nextTail - center;
                        float combinedRadius = radius + hitRadius;
                        if (delta.sqrMagnitude > combinedRadius * combinedRadius) continue;
                        var pushed = center + delta.normalized * combinedRadius;
                        var projected = head + (pushed - head).normalized * length;
                        if (startedClear && (projected - nextTail).sqrMagnitude >
                            Vrm0PlaneStepTolerance * Vrm0PlaneStepTolerance)
                        {
                            collision = (i, nextTail, hitRadius);
                            return false;
                        }
                        nextTail = projected;
                    }
                    moved[joint.Node] = (joint.Head, head,
                        Quaternion.FromToRotation(direction, nextTail - head) * rotation);
                    float depth = -rest.SignedDistance(nextTail);
                    if (startedClear || depth <= Vrm0PlaneStepTolerance) continue;
                    remainingTails++;
                    maxRemainingDepth = Mathf.Max(maxRemainingDepth, depth);
                }
            }
            return true;
        }

        private static JObject Vrm0PlaneSphere(Vector3 offset, float localRadius) => new JObject
        {
            ["offset"] = Vrm0PlaneOffset(offset),
            ["radius"] = localRadius
        };

        private static JObject Vrm0PlaneOffset(Vector3 offset) =>
            new JObject { ["x"] = offset.x, ["y"] = offset.y, ["z"] = offset.z };

        private static bool IsClearVrm0PlaneOffset(List<(Vector3 Point, float HitRadius)> points,
            Matrix4x4 matrix, Vector3 offset, float radius) =>
            !float.IsNaN(offset.sqrMagnitude) && !float.IsInfinity(offset.sqrMagnitude) &&
            IsClear(points, matrix.MultiplyPoint3x4(offset), radius);

        private static bool IsClear(List<(Vector3 Point, float HitRadius)> points, Vector3 center, float radius) =>
            points.All(point => Vector3.Distance(point.Point, center) >= radius + point.HitRadius - Vrm0PlaneRestClearance);

        private static float PlaneRestRetreat(List<(Vector3 Point, float HitRadius)> points,
            Vector3 contact, Vector3 normal, float radius, float tolerance = Vrm0PlaneRestClearance)
        {
            var center = contact - normal * radius;
            if (points.All(point => Vector3.Distance(point.Point, center) >= radius + point.HitRadius - tolerance)) return 0;
            // Each rest point forbids an interval of retreats along the sphere's normal line.
            var blocked = new List<(double Start, double End)>();
            foreach (var (point, hitRadius) in points)
            {
                var delta = point - contact;
                float axial = Vector3.Dot(delta, normal);
                double collisionRadius = (double)radius + hitRadius + Vrm0PlaneRestClearance;
                double chordSquared = collisionRadius * collisionRadius - (delta - normal * axial).sqrMagnitude;
                if (chordSquared <= 0) continue;
                double halfChord = Math.Sqrt(chordSquared);
                double midpoint = -(double)radius - axial;
                if (midpoint + halfChord > 0) blocked.Add((midpoint - halfChord, midpoint + halfChord));
            }
            double retreat = 0;
            foreach (var interval in blocked.OrderBy(interval => interval.Start))
            {
                if (interval.Start > retreat) break;
                retreat = Math.Max(retreat, interval.End);
            }
            return (float)retreat;
        }

        internal static float GravityFalloffAngleFactor(Vector3 restDirection, Vector3 gravityDirection, float falloff)
        {
            falloff = Mathf.Clamp01(falloff);
            if (restDirection.sqrMagnitude < 1e-12f || gravityDirection.sqrMagnitude < 1e-12f)
                return 1f - falloff;
            float vertical = Mathf.Abs(Vector3.Dot(restDirection.normalized, gravityDirection.normalized));
            return Mathf.Clamp01(1f - falloff * vertical);
        }

        // Cap a hit-radius expansion so it cannot create a rest-pose overlap that the existing
        // REST_COLLISION_OVERLAP check would flag. Uses the same penetration measurement and
        // safety margin as that check; an already overlapping joint keeps its original radius.
        internal static float RestLimitedHitRadius(float originalRadius, float expansionScale,
            JToken shape, Matrix4x4 matrix, Vector3 point, Vector3? headPoint = null,
            Quaternion? hierarchyRotation = null, VrmSpecVersion version = VrmSpecVersion.Vrm1)
        {
            float expanded = originalRadius * Mathf.Max(0f, expansionScale);
            if (originalRadius <= 0f || expansionScale <= 1f) return expanded;
            float clearance = -ExtendedSpringCollider.RestPenetration(shape, matrix, point, originalRadius,
                headPoint, hierarchyRotation, version == VrmSpecVersion.Vrm0);
            float allowed = originalRadius + Mathf.Max(0f, clearance - RestContactSafetyMargin);
            return Mathf.Min(expanded, allowed);
        }

        internal static void Parameters(PhysicsSource source, float fraction, float length, bool hasAttachment,
            VrmExportOptions options,
            out float stiffness, out float drag, out float gravity)
        {
            Parameters(source, fraction, length, hasAttachment, options, null, 0f, 0f,
                out stiffness, out drag, out gravity);
        }

        // Final pass over the completed SpringBone graph. Chain stitching can turn a tail
        // joint (never collision-tested by UniVRM) into an interior joint while keeping the
        // 1.4x radius written before the merge. Re-check every marked expansion against the
        // colliders of the spring it finally belongs to, using the same UniVRM formula.
        internal sealed class RestHitRadiusResult
        {
            internal int ExpandedJoints;
            internal int RemainingOverlaps;
            internal float MaxPenetration;
        }

        internal static RestHitRadiusResult FinalizeRestrictedHitRadii(JObject springBone, JArray nodes,
            AvatarReport report, bool keepMarkers = false, VrmSpecVersion version = VrmSpecVersion.Vrm1,
            bool checkPlaneFallbacks = true)
        {
            var result = new RestHitRadiusResult();
            var springs = springBone?["springs"] as JArray;
            if (springs == null) return result;
            var colliders = springBone["colliders"] as JArray ?? new JArray();
            var groups = springBone["colliderGroups"] as JArray ?? new JArray();
            var pose = new SpringRestPose(nodes);
            foreach (JObject spring in springs.OfType<JObject>())
            {
                var joints = spring["joints"] as JArray;
                if (joints == null) continue;
                var selected = (spring["colliderGroups"] as JArray ?? new JArray()).Values<int>()
                    .Where(g => g >= 0 && g < groups.Count)
                    .SelectMany(g => (groups[g]["colliders"] as JArray ?? new JArray()).Values<int>())
                    .Where(c => c >= 0 && c < colliders.Count).Distinct().ToArray();
                for (int i = 0; i + 1 < joints.Count; i++)
                {
                    var joint = joints[i] as JObject;
                    if (joint?[OriginalHitRadiusProperty] == null) continue;
                    float original = (float)joint[OriginalHitRadiusProperty];
                    float expansion = (float?)joint[ExpandedHitRadiusProperty] ?? 1f;
                    float current = (float?)joint["hitRadius"] ?? 0f;
                    if (original <= 0f || expansion <= 1f || current <= original + 1e-7f) continue;
                    result.ExpandedJoints++;
                    int node = (int?)joint["node"] ?? -1;
                    int nextNode = (int?)joints[i + 1]?["node"] ?? -1;
                    if (node < 0 || node >= nodes.Count || nextNode < 0 || nextNode >= nodes.Count) continue;
                    var head = pose.Matrix(node).MultiplyPoint3x4(Vector3.zero);
                    var point = pose.Matrix(nextNode).MultiplyPoint3x4(Vector3.zero);
                    float penetration = MaxRestPenetration(original, selected, colliders, pose, head, point, version,
                        checkPlaneFallbacks);
                    if (!float.IsNegativeInfinity(penetration))
                    {
                        float allowed = original + Mathf.Max(0f, -penetration - RestContactSafetyMargin);
                        if (allowed < current - 1e-7f)
                        {
                            current = Mathf.Min(current, allowed);
                            joint["hitRadius"] = current;
                        }
                        float finalPenetration = MaxRestPenetration(current, selected, colliders, pose, head, point,
                            version, checkPlaneFallbacks);
                        result.MaxPenetration = Mathf.Max(result.MaxPenetration, finalPenetration);
                        if (finalPenetration > RestContactSafetyMargin) result.RemainingOverlaps++;
                    }
                }
                if (!keepMarkers) RemoveHitRadiusMarkers(joints);
            }
            return result;
        }

        // Both the final extension shape and the fallback written for players without
        // VRMC_springBone_extended_collider must be clear.
        private static float MaxRestPenetration(float hitRadius, int[] selected, JArray colliders,
            SpringRestPose pose, Vector3 head, Vector3 point, VrmSpecVersion version,
            bool checkPlaneFallbacks = true)
        {
            float worst = float.NegativeInfinity;
            bool vrm0 = version == VrmSpecVersion.Vrm0;
            foreach (int index in selected)
            {
                var collider = colliders[index] as JObject;
                if (collider == null) continue;
                int colliderNode = (int?)collider["node"] ?? -1;
                if (colliderNode < 0) continue;
                var matrix = pose.Matrix(colliderNode);
                var extended = ExtendedSpringCollider.Shape(collider);
                var fallback = collider["shape"];
                var rotation = vrm0 ? (Quaternion?)null : pose.Rotation(colliderNode);
                if (extended != null)
                    worst = Mathf.Max(worst, ExtendedSpringCollider.RestPenetration(extended,
                        matrix, point, hitRadius, head, rotation, vrm0));
                // Before the final stage a plane's shape.sphere is a provisional 10 m local
                // sphere. It is not the sphere the runtime will use, so an intermediate
                // restriction must ignore it. The final stage regenerates the sphere from the
                // plane and runs this check again with checkPlaneFallbacks = true.
                bool provisionalPlaneFallback = !checkPlaneFallbacks && extended?["plane"] != null;
                if (fallback != null && !provisionalPlaneFallback && !JToken.DeepEquals(fallback, extended))
                    worst = Mathf.Max(worst, ExtendedSpringCollider.RestPenetration(fallback,
                        matrix, point, hitRadius, head, rotation, vrm0));
            }
            return worst;
        }

        // Final VRM 1.0 spring stage. The rest pose can still move after PhysBoneAdapter (the
        // gravity prebend rotates joints), and the plane fallback spheres are written last. Run
        // the expanded-radius check against this final pose and the final collider set so an
        // expansion cannot create a rest overlap in the exported data.
        internal static void FinalizeVrm1SpringColliders(JArray nodes, JObject springBone, AvatarReport report)
        {
            if (springBone == null) return;
            var pose = new SpringRestPose(nodes);
            foreach (var collider in springBone["colliders"] as JArray ?? new JArray())
                if (ExtendedSpringCollider.Shape(collider)?["plane"] is JObject plane)
                {
                    int colliderNode = (int)collider["node"];
                    var fallback = ExtendedSpringCollider.TangentSphere(plane, pose.Matrix(colliderNode),
                        pose.Rotation(colliderNode));
                    if (fallback != null) collider["shape"]["sphere"] = fallback;
                    else report?.Add(Severity.Warning, "VRM1_PLANE_FALLBACK_LOCAL",
                        (string)nodes[(int)collider["node"]]["name"],
                        "平面Colliderの接球をモデル空間で計算できないため、ローカル空間の接球を使用します。");
                }
            var result = FinalizeRestrictedHitRadii(springBone, nodes, report);
            report?.Add(Severity.Info, "SPRING_FINAL_REST_CLEARANCE", "",
                $"プリベンド後・代替球生成後の最終姿勢で拡大対象Joint {result.ExpandedJoints}件を再検査: " +
                $"最大侵入 {result.MaxPenetration * 1000f:F4} mm、安全マージン超過 {result.RemainingOverlaps}件。");
        }

        internal sealed class Vrm0HitRadiusCapture
        {
            internal sealed class Joint
            {
                internal int Node;
                internal int NextNode;
                internal float Original;
                internal float Current;
                internal bool Expanded;
            }

            internal sealed class Root
            {
                internal double OriginalGroup;
                internal double Weight;
                internal bool Expanded;
                internal List<Joint> Joints = new List<Joint>();
            }

            internal readonly Dictionary<int, Root> roots = new Dictionary<int, Root>();
        }

        // VRM 0.x averages the joint radii into one group value, so the per-joint markers
        // must be captured before Vrm0SpringBoneMerger removes transmuteJointData. The final
        // group value is checked after plane fitting has produced the last collider spheres.
        internal static Vrm0HitRadiusCapture CaptureVrm0HitRadii(JArray boneGroups)
        {
            var capture = new Vrm0HitRadiusCapture();
            if (boneGroups == null) return capture;
            foreach (JObject group in boneGroups.OfType<JObject>())
            {
                var joints = group["transmuteJointData"] as JArray;
                var roots = (group["bones"] as JArray ?? new JArray()).Values<int>().Distinct().ToArray();
                if (joints == null || roots.Length == 0) continue;
                var all = new List<Vrm0HitRadiusCapture.Joint>();
                for (int i = 0; i + 1 < joints.Count; i++)
                {
                    var joint = joints[i] as JObject;
                    var next = joints[i + 1] as JObject;
                    if (joint == null || next == null) continue;
                    int nextNode = (int?)next["node"] ?? -1;
                    if (nextNode < 0) continue;
                    bool marked = joint[OriginalHitRadiusProperty] != null;
                    float original = marked ? (float)joint[OriginalHitRadiusProperty]
                        : (float?)joint["hitRadius"] ?? 0f;
                    float current = (float?)joint["hitRadius"] ?? 0f;
                    bool isExpanded = marked && current > original + 1e-7f;
                    all.Add(new Vrm0HitRadiusCapture.Joint
                    {
                        Node = (int?)joint["node"] ?? -1,
                        NextNode = nextNode,
                        Original = original,
                        Current = current,
                        Expanded = isExpanded
                    });
                }
                if (all.Count == 0) continue;
                double jointCount = Math.Max(1, (double?)group["transmuteJointCount"] ?? roots.Length);
                double influence = Math.Max(0, (double?)group["transmuteInfluence"] ?? 0d);
                double weight = jointCount * (1d + Math.Min(2d, Math.Log10(1d + influence)));
                foreach (int root in roots)
                {
                    // Vrm0SpringTopologyConverter may shift the root and recompute the group
                    // radius from the retained joints only. Mirror that slice for the original.
                    int start = all.FindIndex(joint => joint.Node == root);
                    if (start < 0) start = 0;
                    var retained = all.Skip(start).ToArray();
                    if (retained.Length == 0) continue;
                    capture.roots[root] = new Vrm0HitRadiusCapture.Root
                    {
                        OriginalGroup = retained.Average(joint => joint.Original),
                        Weight = weight / roots.Length,
                        Expanded = retained.Any(joint => joint.Expanded),
                        Joints = new List<Vrm0HitRadiusCapture.Joint>(retained)
                    };
                }
            }
            return capture;
        }

        internal static void FinalizeVrm0HitRadii(JObject secondaryAnimation, SpringRestPose pose,
            Vrm0HitRadiusCapture capture, AvatarReport report)
        {
            if (secondaryAnimation == null || capture == null || capture.roots.Count == 0) return;
            var boneGroups = secondaryAnimation["boneGroups"] as JArray;
            var colliderGroups = secondaryAnimation["colliderGroups"] as JArray;
            if (boneGroups == null || colliderGroups == null) return;
            // When no expansion happened the group radii are the ordinary VRM0 averages and the
            // current output must stay byte-for-byte equivalent. Once any expansion exists, every
            // final group whose shared radius exceeds its own original is eligible: merging then
            // splitting can give a non-expanded root an expansion-derived shared radius.
            bool anyExpanded = capture.roots.Values.Any(entry => entry.Expanded);
            if (!anyExpanded) return;
            foreach (JObject group in boneGroups.OfType<JObject>())
            {
                var roots = (group["bones"] as JArray ?? new JArray()).Values<int>()
                    .Where(capture.roots.ContainsKey).Distinct().ToArray();
                if (roots.Length == 0) continue;
                var entries = roots.Select(root => capture.roots[root]).ToArray();
                double weight = entries.Sum(entry => entry.Weight);
                if (!(weight > 0)) continue;
                double original = entries.Sum(entry => entry.OriginalGroup * entry.Weight) / weight;
                double current = Math.Max(0, (double?)group["hitRadius"] ?? 0);
                if (!(current > original + 1e-7)) continue;
                double allowed = double.MaxValue;
                foreach (int reference in (group["colliderGroups"] as JArray ?? new JArray()).Values<int>())
                {
                    if (reference < 0 || reference >= colliderGroups.Count) continue;
                    var colliderGroup = colliderGroups[reference] as JObject;
                    int node = (int?)colliderGroup?["node"] ?? -1;
                    if (node < 0) continue;
                    var matrix = pose.Matrix(node);
                    float scale = SpringRestPose.BasisScale(matrix);
                    foreach (JObject sphere in (colliderGroup["colliders"] as JArray ?? new JArray())
                                 .OfType<JObject>())
                    {
                        var offset = sphere["offset"] as JObject;
                        if (offset == null) continue;
                        var local = new Vector3((float?)offset["x"] ?? 0f, (float?)offset["y"] ?? 0f,
                            (float?)offset["z"] ?? 0f);
                        var center = matrix.MultiplyPoint3x4(local);
                        float radius = ((float?)sphere["radius"] ?? 0f) * scale;
                        foreach (var entry in entries)
                        foreach (var joint in entry.Joints)
                        {
                            var point = pose.Matrix(joint.NextNode).MultiplyPoint3x4(Vector3.zero);
                            double clearance = Vector3.Distance(point, center) - radius -
                                RestContactSafetyMargin;
                            if (clearance < allowed) allowed = clearance;
                        }
                    }
                }
                if (allowed == double.MaxValue) continue;
                double target = Math.Max(original, Math.Min(current, allowed));
                if (target < current - 1e-7)
                    group["hitRadius"] = Math.Max(0, target);
            }
        }

        internal static void RemoveHitRadiusMarkers(JArray joints)
        {
            foreach (JObject joint in joints?.OfType<JObject>() ?? Enumerable.Empty<JObject>())
            {
                joint.Remove(OriginalHitRadiusProperty);
                joint.Remove(ExpandedHitRadiusProperty);
            }
        }

        internal static void Parameters(PhysicsSource source, float fraction, float length, bool hasAttachment,
            VrmExportOptions options, Vector3? restDirection, float chainLength, float hipsHeadDistance,
            out float stiffness, out float drag, out float gravity)
        {
            options.MigrateSpringConversionSchema();
            float pull = Mathf.Clamp01(source.Curve("pull", fraction, options));
            float motion = Mathf.Clamp01(source.Curve("spring", fraction, options));
            float sourceGravity = Mathf.Clamp(source.Curve("gravity", fraction, options), -1f, 1f);
            if (!source.IsVrc)
            {
                // Keep the existing output semantics of manual/Portable controls.
                // Preserve the historical manual/Portable baseline while keeping the user
                // multiplier linear: 1 means the old 2x baseline, 2 means 2x that baseline.
                stiffness = Mathf.Max(0.05f, pull * 2f * Mathf.Max(0.01f, options.stiffnessScale));
                drag = Mathf.Clamp(1f - motion, 0.10f, 0.95f);
                gravity = sourceGravity;
                return;
            }

            float advancedStiffness = source.advanced ? source.Curve("stiffness", fraction, options) : 0;
            // World Immobile only attenuates translation. A VRM scalar stiffness would also
            // attenuate rotation, so leave that axis out of the stiffness fit; the high center
            // threshold handles only nearly locked translation. WALK-02c exception: a long,
            // low-spring World chain loses most of the source damping without any center, so
            // apply the fitted Immobile stiffness multiplier for that measured subset only.
            float rootSpring = source.Curve("spring", 0f, options);
            bool worldStiffnessFit = WorldImmobileStiffnessApplies(source.immobileType, source.immobile,
                rootSpring, chainLength, hipsHeadDistance);
            float residual = source.immobileType == PhysBoneImmobileType.World && !worldStiffnessFit
                ? 0f
                : ResidualImmobile(source.immobileType, source.immobile, source.ImmobileAt(fraction),
                    options.springCenterAtAvatarRoot, hasAttachment);
            float falloff = source.GravityFalloffAt(fraction);
            if (options.vrmSpringGravityFalloffAngle && restDirection.HasValue)
            {
                var gravityDir = new Vector3(0f, sourceGravity < 0f ? 1f : -1f, 0f);
                falloff = 1f - GravityFalloffAngleFactor(restDirection.Value, gravityDir, falloff);
            }
            (stiffness, drag, gravity) = CalibratedParameters(length, pull, motion, advancedStiffness, source.advanced,
                source.version11, residual, sourceGravity, falloff, options.stiffnessScale);
            // GravityFalloff=1 erases the static gravity term, but PhysBone restores gravity as
            // the chain swings away from vertical. VRM gravity is constant, so replace the
            // missing dynamic restoring force with a stiffer, better damped response.
            // Measured on twin/ribbon chains (gravity 0.5, falloff 1) with a walk capture
            // 2026-12-04: stiffness x2.5 and drag 0.80 matched the source tip travel.
            var falloffCompensation = FalloffResponseCompensation(sourceGravity, falloff);
            stiffness *= falloffCompensation.Stiffness;
            drag = Mathf.Clamp(drag + falloffCompensation.Drag, 0.05f, 0.95f);
            if (source.limitType == PhysBoneLimitType.Hinge)
            {
                // VRM hinge stiffness pulls toward the local rest direction, while a wide,
                // gravity-free PhysBone hinge lets the panel swing freely and the source travel
                // is dominated by pull. Narrow hinges (clothing, hair) keep their response, and
                // hinged props with gravity keep the gravity-driven fit.
                float hingeAngle = Mathf.Abs(source.LimitAngleXAt(fraction));
                if (AppliesHingeRelief(sourceGravity, hingeAngle))
                {
                    float relief = HingeRelief(hingeAngle);
                    stiffness *= Mathf.Lerp(1f, HingeStiffnessFactor, relief);
                    drag = Mathf.Lerp(drag, HingeDrag, relief);
                }
            }
        }

        // Walk-capture calibration 2026-12-04: gravity 0.5 + falloff 1
        // needs stiffness x2.5 and drag 0.80 to match the source twin and apron-ribbon travel.
        internal const float DroppedGravityStiffnessGain = 3f;
        internal const float DroppedGravityDragGain = 0.574f;
        internal const float HingeReliefAngleDegrees = 70f;
        internal const float HingeReliefMinAngleDegrees = 30f;
        internal const float HingeStiffnessFactor = 0.1f;
        internal const float HingeDrag = 0.1f;

        internal static float DroppedGravity(float gravity, float falloff) =>
            Mathf.Abs(Mathf.Clamp(gravity, -1f, 1f)) *
            (1f - Mathf.Pow(1f - Mathf.Clamp01(falloff), 0.8540f));

        internal static (float Stiffness, float Drag) FalloffResponseCompensation(float gravity, float falloff)
        {
            float dropped = DroppedGravity(gravity, falloff);
            return (1f + DroppedGravityStiffnessGain * dropped, DroppedGravityDragGain * dropped);
        }

        internal static float HingeRelief(float maxAngleDegrees) =>
            Mathf.Clamp01(Mathf.Abs(maxAngleDegrees) / HingeReliefAngleDegrees);

        internal static bool AppliesHingeRelief(float gravity, float maxAngleDegrees) =>
            Mathf.Abs(gravity) <= 1e-6f && Mathf.Abs(maxAngleDegrees) >= HingeReliefMinAngleDegrees;

        internal static float ResidualImmobile(PhysBoneImmobileType? type, float rootValue, float jointValue,
            bool forceAvatarCenter, bool hasAttachment)
        {
            jointValue = Mathf.Clamp01(jointValue);
            if (type == PhysBoneImmobileType.World)
            {
                // An avatar center already removes root motion for World immobility.
                if (forceAvatarCenter || rootValue >= WorldCenterImmobileThreshold) return 0f;
                return jointValue;
            }
            if (!forceAvatarCenter && type == PhysBoneImmobileType.AllMotion && hasAttachment &&
                rootValue >= AttachmentCenterImmobileThreshold)
                return 1f - jointValue;
            return jointValue;
        }

        // WALK-02c rule A (VRM 0.x and 1.0): World Immobile on a long chain with low spring
        // receives the existing Immobile stiffness multiplier. Fitted with a tail chain and
        // a twin chain in walk-capture runs (2 avatars, 1 clip;
        // walking with real root motion is not verified).
        internal static bool WorldImmobileStiffnessApplies(PhysBoneImmobileType? type, float immobile,
            float spring, float chainLength, float hipsHeadDistance)
        {
            if (type != PhysBoneImmobileType.World) return false;
            if (!(immobile >= WorldImmobileBoostMinImmobile)) return false;
            if (!(spring <= WorldImmobileBoostMaxSpring)) return false;
            return chainLength >= WorldImmobileMinLength(hipsHeadDistance);
        }

        // WALK-02c rule B (VRM 0.x only): a mid-strength World chain uses the PhysBone root's
        // parent as the VRM center. A VRM0 tail chain is the fitted case; the capture is in-place,
        // so avatar-root translation under real root motion remains unverified.
        internal static bool WorldImmobileCenterApplies(PhysBoneImmobileType? type, float immobile,
            float chainLength, float hipsHeadDistance)
        {
            if (type != PhysBoneImmobileType.World) return false;
            if (!(immobile >= WorldImmobileCenterMinImmobile) ||
                !(immobile < WorldImmobileCenterMaxImmobile)) return false;
            return chainLength >= WorldImmobileMinLength(hipsHeadDistance);
        }

        internal static float WorldImmobileMinLength(float hipsHeadDistance) =>
            Mathf.Max(WorldImmobileMinChainLength,
                hipsHeadDistance > 0f && !float.IsNaN(hipsHeadDistance) && !float.IsInfinity(hipsHeadDistance)
                    ? hipsHeadDistance : 0f);

        internal static (float Stiffness, float Drag, float Gravity) CalibratedParameters(
            float length, float pull, float motion, float advancedStiffness, bool advanced, bool version11,
            float immobileResidual, float gravity, float falloff, float stiffnessScale)
        {
            // UniVRM adds stiffnessForce*dt as a world-space displacement, then projects the
            // tail back to its rest length. The angular rate is therefore converted to the
            // runtime's m/s coefficient with L*rate; multiply by dt only in the simulator.
            // Baseline angular/gravity coefficients and the Simplified curve: Tools~/SpringFit.
            // Its training predicate is calibration/sweep only; hold-out sets are score-only.
            float angular = 0.8704f + 86f * Mathf.Pow(Mathf.Clamp01(pull), 1.6f);
            if (advanced) angular = 1.7038f * angular + 23.6653f * Mathf.Clamp01(advancedStiffness);
            angular *= ImmobileStiffnessMultiplier(immobileResidual);
            float normalizedMotion = Mathf.Clamp01(motion);
            float drag = Mathf.Clamp(0.2700f + 0.2952f * Mathf.Pow(1f - normalizedMotion, 0.4764f), 0.05f, 0.99f);
            float multiplier = Mathf.Max(0.01f, stiffnessScale);
            length = Mathf.Max(0, length);
            float gravityPerMeter = Mathf.Clamp(gravity, -1f, 1f) * (version11 ? 26.2084f : 52f) *
                Mathf.Pow(1f - Mathf.Clamp01(falloff), 0.8540f);
            return (length * angular * multiplier, drag, length * gravityPerMeter);
        }

        internal static float ImmobileStiffnessMultiplier(float residual)
        {
            // Preserve the fitted mid-range odds curve, but cap its high end at the checked-in
            // linear calibration envelope. The prior unbounded odds extrapolation reached ~18x
            // at 0.95 Immobile and made measured rotational phases nearly static.
            residual = Mathf.Clamp01(residual);
            float immobileOdds = residual / Mathf.Max(0.05f, 1f - residual);
            float oddsFit = 1f + 1.25f * Mathf.Pow(immobileOdds, 0.88f);
            float calibratedEnvelope = 1f + 3.9224f * residual;
            return Mathf.Min(oddsFit, calibratedEnvelope);
        }

        internal const float FixedPeakDegrees = 2f;

        internal static string FixedReason(PhysicsSource source, int activeJoints, int chainJoints, bool straight,
            VrmExportOptions options, bool includeCenteredLimit = true)
        {
            if (!source.IsVrc || activeJoints <= 0) return null;
            bool allMotionFixed = source.immobileType == PhysBoneImmobileType.AllMotion;
            bool centeredLimit = includeCenteredLimit && straight && source.limitType != PhysBoneLimitType.None &&
                !source.hasRotatedLimit;
            float sum = 0;
            for (int i = 0; i < activeJoints; i++)
            {
                float fraction = JointFraction(i, chainJoints);
                allMotionFixed &= source.ImmobileAt(fraction) >= 1f && source.Curve("gravity", fraction, options) == 0;
                if (centeredLimit)
                {
                    float x = Mathf.Abs(source.Curve("maxAngleX", fraction, options));
                    float z = source.limitType == PhysBoneLimitType.Polar
                        ? Mathf.Abs(source.Curve("maxAngleZ", fraction, options)) : 0;
                    sum += x + z;
                }
            }
            if (allMotionFixed) return "全可動節で All Motion の Immobile が 1、重力が 0";
            if (IsWithinFixedLimit(centeredLimit, sum))
                return $"\"{source.limitType}\" の各節の許容角合計 {sum:F3}°（2 姿勢間の上限 {2 * sum:F3}°）";
            return null;
        }

        internal static bool IsWithinFixedLimit(bool centeredLimit, float sum) =>
            centeredLimit && sum >= 0 && 2f * sum <= FixedPeakDegrees;

        internal static float JointFraction(int index, int jointCount) =>
            jointCount <= 1 ? 0 : (float)index / (jointCount - 1);

        internal static (int? Center, string Reason) SelectCenter(PhysicsSource source, int? attachmentNode,
            int avatarNode, bool springCenterAtAvatarRoot, VrmSpecVersion version = VrmSpecVersion.Vrm1,
            float chainLength = 0f, float hipsHeadDistance = 0f)
        {
            if (springCenterAtAvatarRoot)
                return (avatarNode, "出力設定で従来のアバタールート固定を指定しました。");
            if (source?.immobileType == null)
                return (avatarNode, "参照できるPhysBoneのImmobile Typeがないため、従来の基準点を使用します。");

            bool world = source.immobileType == PhysBoneImmobileType.World;
            float threshold = world ? WorldCenterImmobileThreshold : AttachmentCenterImmobileThreshold;
            int? candidate = world ? avatarNode : attachmentNode;
            string setting = $"Immobile Type={(world ? "World" : "All Motion")}, Immobile={source.immobile:G5}";
            if (source.immobile == 0f)
                return (null, setting + " のため、ワールド空間で全身の移動や回転に反応します。");

            if (float.IsNaN(source.immobile) || float.IsInfinity(source.immobile))
                return (null, setting + " が非有限値のため、ワールド空間を使用します。");
            // WALK-02c rule B is VRM 0.x only: VRM 1.0's center also removed rotation and
            // over-damped the measured tail and apron chains.
            if (version == VrmSpecVersion.Vrm0 &&
                WorldImmobileCenterApplies(source.immobileType, source.immobile, chainLength, hipsHeadDistance))
            {
                if (!attachmentNode.HasValue)
                    return (null, $"{setting} の長いWorldチェーンですが、PhysBoneルートの親が出力ノードにないため、ワールド空間を使用します。");
                return (attachmentNode,
                    $"{setting} の長いWorldチェーン（VRM 0.x）のため、PhysBoneルートの親を基準点に選択しました。");
            }
            if (source.immobile < threshold)
                return (null, $"{setting} が閾値 {threshold:F2} 未満のため、ワールド空間を使用します。");
            if (!candidate.HasValue)
                return (null, $"{setting} に対応するPhysBoneルートの親が出力ノードにないため、ワールド空間を使用します。");

            string reference = world ? "アバタールート" : "PhysBoneルートの親";
            return (candidate, $"{setting} が閾値 {threshold:F2} 以上のため、{reference}を選択しました。");
        }

        // Stable per-collider identity for the temporary origin metadata. Array indices change
        // when ClusterOutputPolicy remaps/compacts colliders, and node IDs alone are ambiguous
        // when one node owns several colliders. The node plus the serialized collider shape stays
        // the same through index reuse and DeepClone-based compaction.
        internal static string ColliderOriginKey(JObject collider)
        {
            var canonical = (JObject)collider.DeepClone();
            canonical.Remove("node");
            canonical.Remove("transmuteSourceCollider");
            return ((int?)collider["node"] ?? -1).ToString() + "|" +
                canonical.ToString(Formatting.None);
        }

        internal static void Finish(JArray nodes, JArray springs, JArray colliders, JArray groups,
            int avatarNode, AvatarReport report, HashSet<int> skirtBodyColliders = null,
            IReadOnlyDictionary<JObject, (PhysicsSource Source, int? AttachmentNode)> springSources = null,
            bool springCenterAtAvatarRoot = false, VrmSpecVersion version = VrmSpecVersion.Vrm1,
            float hipsHeadDistance = 0f)
        {
            var pose = new SpringRestPose(nodes);
            bool avatarNodeDriven = springs.Any(s =>
            {
                var joints = (JArray)s["joints"];
                return joints.Take(joints.Count - 1).Any(j => (int)j["node"] == avatarNode);
            });
            foreach (JObject spring in springs)
            {
                var joints = (JArray)spring["joints"];
                (PhysicsSource Source, int? AttachmentNode) origin = default;
                springSources?.TryGetValue(spring, out origin);
                var source = origin.Source;
                float chainLength = 0f;
                for (int i = 0; i + 1 < joints.Count; i++)
                    chainLength += Vector3.Distance(
                        pose.Matrix((int)joints[i]["node"]).MultiplyPoint3x4(Vector3.zero),
                        pose.Matrix((int)joints[i + 1]["node"]).MultiplyPoint3x4(Vector3.zero));
                var (center, reason) = SelectCenter(source, origin.AttachmentNode, avatarNode,
                    springCenterAtAvatarRoot, version, chainLength, hipsHeadDistance);
                if (center is int candidate)
                {
                    bool moved = (candidate == avatarNode && avatarNodeDriven) ||
                        joints.Take(joints.Count - 1).Any(j => pose.IsAncestor((int)j["node"], candidate));
                    if (moved || !pose.IsAncestor(candidate, (int)joints[0]["node"]))
                    {
                        center = null;
                        reason += moved
                            ? $" 候補ノード {candidate} が揺れ物の制御で動くため、ワールド空間に切り替えました。"
                            : $" 候補ノード {candidate} がチェーン起点の祖先にないため、ワールド空間に切り替えました。";
                    }
                }
                spring.Remove("center");
                if (center is int centerNode) spring["center"] = centerNode;
                string label = center is int node ? $"{(string)nodes[node]["name"]}（ノード {node}）" : "未指定（ワールド空間）";
                report.Add(Severity.Info, "SPRING_CENTER_SELECTED", (string)spring["name"], $"基準点は{label}です。{reason}");
                // A VRM center follows rotation as well as translation. World Immobile damps only translation.
                if (source != null && source.immobile != 0f &&
                    (source.immobileType != PhysBoneImmobileType.AllMotion || source.immobile != 1f ||
                     !center.HasValue || center != origin.AttachmentNode || source.HasNonUnitImmobileCurve()))
                {
                    report.Add(Severity.Warning, "SPRING_IMMOBILE_APPROXIMATION", (string)spring["name"],
                        $"Immobile={source.immobile:G5} の効果に、VRMの基準点だけでは表現できない成分があります。残る差は後続の P-004 で近似します。");
                }
                var selected = (spring["colliderGroups"] as JArray ?? new JArray()).Values<int>()
                    .SelectMany(g => ((JArray)groups[g]["colliders"]).Values<int>()).Distinct().ToArray();
                var colliderOrigins = spring["transmuteColliderOrigins"] as JObject;
                var kept = new JArray();
                foreach (int index in selected)
                {
                    var collider = (JObject)colliders[index];
                    int colliderNode = (int)collider["node"];
                    bool retainedSelfCollider = false;
                    // 自分が動かす骨のコライダーとの循環した衝突を作らない。
                    bool self = joints.Take(joints.Count - 1).Any(j => pose.IsAncestor((int)j["node"], colliderNode));
                    if (self)
                    {
                        // The origin is recorded per collider, so another collider that shares
                        // this node but came from Global/Manual/Auto is still skipped.
                        string originName = (string)colliderOrigins?[ColliderOriginKey(collider)] ?? "auto";
                        bool explicitReference = originName == ColliderOrigin.Explicit.ToString();
                        if (!explicitReference)
                        {
                            report.Add(Severity.Warning, "SPRING_SELF_COLLIDER_SKIPPED", (string)spring["name"],
                                $"自分の制御範囲にあるCollider {index}（出所 {originName}）の参照を、このチェーンから除外しました。元PhysBoneの明示リストにない自動・Global・手動追加の参照です。");
                            continue;
                        }
                        report.Add(Severity.Warning, "SPRING_SELF_COLLIDER_RETAINED", (string)spring["name"],
                            $"自分の制御範囲にあるCollider {index} は元PhysBoneの明示参照のため保持しました。自己衝突で揺れが不安定になる場合は元のCollidersリストを確認してください。");
                        retainedSelfCollider = true;
                    }
                    // Extended shapes have their own sidedness. Fitting the base sphere would
                    // measure or modify only the fallback used by clients without the extension.
                    if (ExtendedSpringCollider.Shape(collider) != null)
                    {
                        kept.Add(index);
                        continue;
                    }
                    var shape = collider["shape"]["sphere"] ?? collider["shape"]["capsule"];
                    var matrix = pose.Matrix(colliderNode);
                    var from = matrix.MultiplyPoint3x4(SpringRestPose.Vector(shape["offset"], Vector3.zero));
                    var to = matrix.MultiplyPoint3x4(SpringRestPose.Vector(shape["tail"], SpringRestPose.Vector(shape["offset"], Vector3.zero)));
                    float scale = version == VrmSpecVersion.Vrm0
                        ? SpringRestPose.BasisScale(matrix)
                        : pose.Vrm1RuntimeScaleUpperBound(colliderNode);
                    if (scale <= 0 || float.IsNaN(scale) || float.IsInfinity(scale))
                        throw new InvalidOperationException("衝突検査でColliderのScaleが不正です。");
                    float original = (float)shape["radius"] * scale;
                    bool preserveBody = (bool?)collider["transmuteSourceCollider"] == true ||
                        (skirtBodyColliders != null && skirtBodyColliders.Contains(index));
                    if (preserveBody)
                    {
                        int changed = 0, embedded = 0;
                        for (int i = 0; i < joints.Count - 1; i++)
                        {
                            var head = pose.Matrix((int)joints[i]["node"]).MultiplyPoint3x4(Vector3.zero);
                            var point = pose.Matrix((int)joints[i + 1]["node"]).MultiplyPoint3x4(Vector3.zero);
                            float distance = version == VrmSpecVersion.Vrm0
                                ? SpringBodyDetection.SegmentDistance(point, from, to)
                                : ExtendedSpringCollider.BodyDistance(shape, matrix, point, head);
                            float before = (float?)joints[i]["hitRadius"] ?? 0;
                            float after = SkirtCollisionPolicy.FitHitRadius(before, distance, original, 0.001f);
                            if (after < before) { joints[i]["hitRadius"] = after; changed++; }
                            if (distance < original) embedded++;
                        }
                        kept.Add(index);
                        if (changed > 0) report.Add(Severity.Info,"SPRING_SOURCE_HIT_RADIUS_FITTED",(string)spring["name"],
                            $"身体Collider {index}の半径を保持し、布側のHit Radiusを{changed}節で縮小しました。");
                        if (embedded > 0) report.Add(Severity.Warning,"SPRING_SOURCE_REST_OVERLAP",(string)spring["name"],
                            $"{embedded}節の中心が身体Collider内にあります。布側半径を0にしても初期押し出しが残ります。自動処理だけでは静止形状を保証できません。");
                        continue;
                    }
                    if (retainedSelfCollider)
                    {
                        kept.Add(index);
                        continue;
                    }
                    float allowed = original;
                    for (int i = 0; i < joints.Count - 1; i++)
                    {
                        var head = pose.Matrix((int)joints[i]["node"]).MultiplyPoint3x4(Vector3.zero);
                        var point = pose.Matrix((int)joints[i + 1]["node"]).MultiplyPoint3x4(Vector3.zero);
                        float hitRadius = (float?)joints[i]["hitRadius"] ?? 0;
                        float distance = version == VrmSpecVersion.Vrm0
                            ? SpringBodyDetection.SegmentDistance(point, from, to)
                            : ExtendedSpringCollider.BodyDistance(shape, matrix, point, head);
                        float clearance = distance - hitRadius;
                        if (clearance < original) allowed = Mathf.Min(allowed, clearance - 0.001f);
                    }
                    if (allowed >= original)
                    {
                        kept.Add(index);
                        continue;
                    }
                    if (allowed <= 0)
                    {
                        report.Add(Severity.Warning, "SPRING_REST_COLLIDER_SKIPPED", (string)spring["name"],
                            $"Collider {index}: 半径を縮めても基準姿勢の重なりを解消できず、このチェーンの参照だけ除外しました。移動時の貫通確認が必要です。");
                        continue;
                    }
                    var fitted = (JObject)collider.DeepClone();
                    (fitted["shape"]["sphere"] ?? fitted["shape"]["capsule"])["radius"] = allowed / scale;
                    int fittedId = -1;
                    for (int i = 0; i < colliders.Count; i++) if (JToken.DeepEquals(colliders[i], fitted)) { fittedId = i; break; }
                    if (fittedId < 0) { fittedId = colliders.Count; colliders.Add(fitted); }
                    kept.Add(fittedId);
                    report.Add(Severity.Warning, "SPRING_REST_COLLIDER_FITTED", (string)spring["name"],
                        $"Collider {index}: このチェーン用の半径を {original:F4} → {allowed:F4} に縮小。元コンポーネント・他チェーンは保持します。移動時の貫通確認が必要です。");
                }
                if (kept.Count == 0) spring.Remove("colliderGroups");
                else
                {
                    spring["colliderGroups"] = new JArray(groups.Count);
                    groups.Add(new JObject { ["name"] = (string)spring["name"], ["colliders"] = kept });
                }
                spring.Remove("transmuteColliderOrigins");
            }
            ClusterOutputPolicy.CompactColliders(springs, colliders, groups);
            report.Add(Severity.Info, "SPRING_STABLE_CONVERSION", "",
                "PhysBoneの復元力は節長、Pull、Advanced Stiffness、Immobileの近似残差から算出します。" +
                "減衰はSimplifiedのSpringまたはAdvancedのMomentumから、重力はPhysBoneの版・重力値・Falloffから独立に算出します。" +
                "Falloffは静止時を基準とする一定値で近似します。VRM 0.xは復元力と減衰を先端応答に合わせてグループ共通値に縮約します。" +
                "硬さ倍率1と旧既定値2は較正値を使用します。角度制限、Immobileの連続的な変化、動作中の重力変化、衝突時の軌跡には差が残ります。");
        }
    }

    internal sealed class SpringRestPose
    {
        private readonly JArray nodes;
        private readonly int[] parents;
        private readonly int[] matrixStates;
        private readonly Matrix4x4?[] matrices;
        private readonly int[] rotationStates;
        private readonly Quaternion?[] rotations;
        internal SpringRestPose(JArray nodes)
        {
            this.nodes = nodes;
            parents = Enumerable.Repeat(-1, nodes.Count).ToArray();
            matrixStates = new int[nodes.Count];
            matrices = new Matrix4x4?[nodes.Count];
            rotationStates = new int[nodes.Count];
            rotations = new Quaternion?[nodes.Count];
            for (int i = 0; i < nodes.Count; i++)
                foreach (int child in nodes[i]["children"] as JArray ?? new JArray()) parents[child] = i;
        }
        internal bool IsAncestor(int ancestor, int node)
        {
            while (node >= 0) { if (node == ancestor) return true; node = parents[node]; }
            return false;
        }
        internal int Parent(int node) => parents[node];
        internal static Vector3 Vector(JToken token, Vector3 fallback) => token is JArray a
            ? new Vector3((float)a[0], (float)a[1], (float)a[2]) : fallback;

        // UniVRM (UpdateFastSpringBoneJob.maxColliderScale -> BlittableTransform.lossyScale)
        // removes the hierarchy rotation (the product of local rotations) from the world
        // matrix and reads the diagonal entries. It does not estimate the rotation from the
        // matrix, so a non-uniform parent scale combined with a rotated child can produce a
        // different value than Matrix4x4.lossyScale or m.rotation. The final checks must use
        // exactly the runtime value or they can miss an overlap.
        internal static float Scale(Matrix4x4 m, Quaternion hierarchyRotation)
        {
            var trs = Matrix4x4.TRS(m.GetColumn(3), hierarchyRotation, Vector3.one);
            var local = trs.inverse * m;
            return Mathf.Max(Mathf.Abs(local.m00), Mathf.Max(Mathf.Abs(local.m11), Mathf.Abs(local.m22)));
        }

        // Legacy entry point for callers that only hold a matrix. Export paths must use the
        // pose overload so the rotation comes from the node hierarchy.
        internal static float Scale(Matrix4x4 m) => Scale(m, m.rotation);

        // VRM 1.0 runtimes use different effective collider scales: the bundled/upstream
        // UniVRM removes the hierarchy rotation (Scale above), while com.vrmc.gltf 0.128.1
        // uses Matrix4x4.lossyScale (the basis-vector lengths, BasisScale below). Fits, final
        // checks and diagnostics use the larger value so neither runtime can see a penetration
        // that the exporter measured as a clearance. A world design radius is divided by the
        // same value so the exported local radius keeps at least that clearance on both.
        internal static float Vrm1RuntimeScaleUpperBound(Matrix4x4 m, Quaternion hierarchyRotation) =>
            Mathf.Max(Scale(m, hierarchyRotation), BasisScale(m));

        // VRM 0.x VRMSpringBone scales a collider radius by the maximum component of
        // Transform.lossyScale. Unity computes Matrix4x4.lossyScale from the basis-vector
        // lengths, and Vrm0BoneNormalizer bakes radii with the same value, so plane fitting
        // and normalization must both use this definition.
        internal static float BasisScale(Matrix4x4 m) => Mathf.Max(
            m.MultiplyVector(Vector3.right).magnitude,
            Mathf.Max(m.MultiplyVector(Vector3.up).magnitude, m.MultiplyVector(Vector3.forward).magnitude));

        internal float Scale(int node) => Scale(Matrix(node), Rotation(node));

        internal float Vrm1RuntimeScaleUpperBound(int node) =>
            Vrm1RuntimeScaleUpperBound(Matrix(node), Rotation(node));

        // World rotation as the Transform hierarchy stores it: the product of local
        // rotations, matching BlittableTransform.rotation. Nodes imported from a glTF
        // matrix have their local rotation extracted the same way Unity's importer does.
        internal Quaternion Rotation(int i)
        {
            if (rotations[i].HasValue) return rotations[i].Value;
            if (rotationStates[i] == 1) throw new InvalidOperationException("Cyclic bones.");
            rotationStates[i] = 1;
            Quaternion local;
            if (nodes[i]["matrix"] is JArray) local = LocalMatrix(i).rotation;
            else
            {
                var r = nodes[i]["rotation"] as JArray;
                local = r == null ? Quaternion.identity
                    : new Quaternion((float)r[0], (float)r[1], (float)r[2], (float)r[3]);
            }
            var result = parents[i] >= 0 ? Rotation(parents[i]) * local : local;
            rotations[i] = result;
            rotationStates[i] = 2;
            return result;
        }

        private Matrix4x4 LocalMatrix(int i)
        {
            var r = nodes[i]["rotation"] as JArray;
            var rotation = r == null ? Quaternion.identity : new Quaternion((float)r[0], (float)r[1], (float)r[2], (float)r[3]);
            var m = Matrix4x4.TRS(Vector(nodes[i]["translation"], Vector3.zero), rotation, Vector(nodes[i]["scale"], Vector3.one));
            if (nodes[i]["matrix"] is JArray elements) for (int k = 0; k < 16; k++) m[k] = (float)elements[k];
            return m;
        }

        internal Matrix4x4 Matrix(int i)
        {
            if (matrices[i].HasValue) return matrices[i].Value;
            if (matrixStates[i] == 1) throw new InvalidOperationException("Cyclic bones.");
            matrixStates[i] = 1;
            var m = LocalMatrix(i);
            if (parents[i] >= 0) m = Matrix(parents[i]) * m;
            matrices[i] = m;
            matrixStates[i] = 2;
            return m;
        }
    }
}
