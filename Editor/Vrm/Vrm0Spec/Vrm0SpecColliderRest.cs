using System;
using System.Collections.Generic;
using UnityEngine;
using AvatarTransmute.ThirdParty.Newtonsoft.Json.Linq;

namespace AvatarTransmute.Vrm.Vrm0Spec
{
    /// <summary>SPR-STILL3 fix (F5): per-chain rest-contact restriction of VRM 0.x sphere
    /// approximations. Tries lowering the chain hitRadius first, keeps shared spheres unless a
    /// chain needs more than 20% shrink or removal, and never makes the output rest penetration
    /// deeper than the original shape.</summary>
    internal static class Vrm0SpecColliderRest
    {
        internal sealed class Sample
        {
            public Vector3 point, head;
            public float jointRadius, originalPenetration;
            public bool tip;
        }

        internal sealed class UserRest
        {
            public int index;
            public SimChain chain;
            public SpecChainSource source;
            public int[] explicitJoints;
            public bool terminalTipVisible;
            public Vrm0SpringParams parameters;
            public string comment;
        }

        internal sealed class SphereOutput
        {
            public bool exists;
            public float radius;
        }

        internal sealed class Adjustment
        {
            public int sphereIndex;
            public float originalRadius, newRadius;
            public bool removed;
            public string reason;
            public float originalHitRadius, newHitRadius;
        }

        internal sealed class UserResult
        {
            public int index;
            public readonly List<int> kept = new List<int>();
            public float originalHitRadius, newHitRadius;
            public int shrunk, removed;
            public float originalPenetration, outputPenetration;
            public readonly List<Adjustment> adjustments = new List<Adjustment>();
        }

        private enum ActionKind { KeepOriginal, KeepShrunk, Exclude }

        private sealed class SphereInput
        {
            public Vector3 center;
            public float radius;
        }

        private static float Target(Sample s) =>
            s.originalPenetration > 0f ? s.originalPenetration : -Vrm0SpecSecondaryAnimation.RestColliderClearanceMargin;

        private static float RequiredRadius(List<Sample> samples, Vector3 center, float hitRadius)
        {
            float min = float.PositiveInfinity;
            foreach (var s in samples)
            {
                float dist = Vector3.Distance(s.point, center);
                float req = dist + Target(s) - hitRadius;
                if (req < min) min = req;
            }
            return min;
        }

        private static float MaxHitRadius(List<Sample> samples, Vector3 center, float sphereRadius)
        {
            float min = float.PositiveInfinity;
            foreach (var s in samples)
            {
                float dist = Vector3.Distance(s.point, center);
                float maxHit = dist + Target(s) - sphereRadius;
                if (maxHit < min) min = maxHit;
            }
            return min;
        }

        private static string Reason(List<Sample> samples, Vector3 center, float hitRadius, float sphereRadius)
        {
            bool any = false, tip = false, hit = false, approx = false;
            foreach (var s in samples)
            {
                float req = Vector3.Distance(s.point, center) + Target(s) - hitRadius;
                if (req >= sphereRadius - 1e-5f) continue;
                any = true;
                if (s.tip) tip = true;
                else if (hitRadius > s.jointRadius + 1e-4f) hit = true;
                else approx = true;
            }
            if (!any) return "sphereApproximation";
            if (tip) return "7cm_tip";
            if (hit) return "hitRadius";
            return approx ? "sphereApproximation" : "hitRadius";
        }

        private static List<Sample> BuildSamples(UserRest user, JToken originalShape, Matrix4x4 matrix,
            Quaternion rotation, JArray nodes)
        {
            var samples = new List<Sample>();
            if (user.chain == null || user.chain.Count == 0) return samples;
            int n = user.chain.Count;
            int sourceCount = user.source != null && user.source.joints != null ? user.source.joints.Length : 0;
            for (int i = 0; i < n; i++)
            {
                var point = user.chain.Tail(i);
                var head = user.chain.joints[i];
                float jointRadius = sourceCount > 0 ? user.source.joints[Mathf.Min(i, sourceCount - 1)].radius : 0f;
                float penetration = originalShape == null ? 0f :
                    ExtendedSpringCollider.RestPenetration(originalShape, matrix, point, jointRadius, head, rotation, true);
                samples.Add(new Sample
                {
                    point = point, head = head, jointRadius = jointRadius,
                    originalPenetration = penetration, tip = false
                });
            }
            if (user.terminalTipVisible && user.explicitJoints != null && user.explicitJoints.Length > 0)
            {
                int terminalNode = user.explicitJoints[user.explicitJoints.Length - 1];
                bool hasChildren = terminalNode >= 0 && terminalNode < nodes.Count &&
                                   nodes[terminalNode]["children"] is JArray children && children.Count > 0;
                if (!hasChildren)
                {
                    var leaf = user.chain.leafTail;
                    var parent = user.chain.joints[n - 1];
                    var tipPoint = SimChain.UniVrmImplicitTail(parent, leaf);
                    float jointRadius = sourceCount > 0 ? user.source.joints[Mathf.Min(n - 1, sourceCount - 1)].radius : 0f;
                    float penetration = originalShape == null ? 0f :
                        ExtendedSpringCollider.RestPenetration(originalShape, matrix, leaf, jointRadius, parent, rotation, true);
                    samples.Add(new Sample
                    {
                        point = tipPoint, head = leaf, jointRadius = jointRadius,
                        originalPenetration = penetration, tip = true
                    });
                }
            }
            return samples;
        }

        internal static List<SphereOutput> Apply(JArray nodes, SpringRestPose pose, int node, JObject collider,
            IList<Vector3> centers, IList<float> radii, List<UserRest> users, out List<UserResult> userResults)
        {
            userResults = new List<UserResult>();
            int count = centers.Count;
            var outputs = new List<SphereOutput>(count);
            for (int i = 0; i < count; i++) outputs.Add(new SphereOutput { exists = true, radius = radii[i] });
            if (count == 0 || users.Count == 0) return outputs;
            var extended = ExtendedSpringCollider.Shape(collider);
            var originalShape = extended ?? collider["shape"];
            var matrix = pose.Matrix(node);
            var rotation = pose.Rotation(node);
            var inputs = new List<SphereInput>(count);
            for (int i = 0; i < count; i++) inputs.Add(new SphereInput { center = centers[i], radius = radii[i] });
            var samplesByUser = new List<List<Sample>>();
            var plans = new List<ActionKind[]>();
            var hitLowered = new bool[users.Count];
            for (int ui = 0; ui < users.Count; ui++)
            {
                var user = users[ui];
                var samples = BuildSamples(user, originalShape, matrix, rotation, nodes);
                samplesByUser.Add(samples);
                var plan = new ActionKind[count];
                var result = new UserResult
                {
                    index = user.index, originalHitRadius = user.parameters.hitRadius,
                    newHitRadius = user.parameters.hitRadius
                };
                if (samples.Count == 0)
                {
                    for (int si = 0; si < count; si++) plan[si] = ActionKind.KeepOriginal;
                    plans.Add(plan);
                    userResults.Add(result);
                    continue;
                }
                float originalHit = user.parameters.hitRadius;
                float loweredHit = originalHit;
                var wouldRemove = new List<int>();
                for (int si = 0; si < count; si++)
                    if (RequiredRadius(samples, inputs[si].center, originalHit) <= Vrm0SpecSecondaryAnimation.RestColliderMinRadius)
                        wouldRemove.Add(si);
                if (wouldRemove.Count > 0)
                {
                    float allowedHit = float.PositiveInfinity;
                    foreach (int si in wouldRemove)
                        allowedHit = Mathf.Min(allowedHit, MaxHitRadius(samples, inputs[si].center, inputs[si].radius));
                    if (!float.IsInfinity(allowedHit))
                    {
                        loweredHit = Mathf.Clamp(allowedHit, 0f, originalHit);
                        if (loweredHit < originalHit - 1e-5f)
                        {
                            user.parameters.hitRadius = loweredHit;
                            result.newHitRadius = loweredHit;
                            hitLowered[ui] = true;
                        }
                    }
                }
                float currentHit = user.parameters.hitRadius;
                for (int si = 0; si < count; si++)
                {
                    float req = RequiredRadius(samples, inputs[si].center, currentHit);
                    float originalRadius = inputs[si].radius;
                    if (req >= originalRadius - 1e-5f) plan[si] = ActionKind.KeepOriginal;
                    else if (req <= Vrm0SpecSecondaryAnimation.RestColliderMinRadius ||
                             req < originalRadius * 0.8f - 1e-5f) plan[si] = ActionKind.Exclude;
                    else plan[si] = ActionKind.KeepShrunk;
                }
                plans.Add(plan);
                userResults.Add(result);
                result.originalPenetration = 0f;
                result.outputPenetration = 0f;
                foreach (var s in samples) result.originalPenetration = Mathf.Max(result.originalPenetration, Mathf.Max(0f, s.originalPenetration));
            }
            for (int si = 0; si < count; si++)
            {
                float newRadius = inputs[si].radius;
                bool anyKept = false;
                for (int ui = 0; ui < users.Count; ui++)
                {
                    var plan = plans[ui][si];
                    if (plan == ActionKind.Exclude) continue;
                    anyKept = true;
                    if (plan == ActionKind.KeepShrunk)
                    {
                        float req = RequiredRadius(samplesByUser[ui], inputs[si].center, users[ui].parameters.hitRadius);
                        if (req < newRadius) newRadius = Mathf.Max(req, 0f);
                    }
                }
                outputs[si].exists = anyKept;
                outputs[si].radius = anyKept ? newRadius : 0f;
            }
            for (int ui = 0; ui < users.Count; ui++)
            {
                var user = users[ui];
                var result = userResults[ui];
                var samples = samplesByUser[ui];
                var plan = plans[ui];
                float hitBefore = result.originalHitRadius;
                float hitAfter = user.parameters.hitRadius;
                for (int si = 0; si < count; si++)
                {
                    float originalRadius = inputs[si].radius;
                    bool removed = plan[si] == ActionKind.Exclude || !outputs[si].exists;
                    float finalRadius = removed ? 0f : outputs[si].radius;
                    float reqBeforeHit = RequiredRadius(samples, inputs[si].center, hitBefore);
                    bool hitAffected = hitLowered[ui] && reqBeforeHit <= Vrm0SpecSecondaryAnimation.RestColliderMinRadius &&
                                       plan[si] != ActionKind.Exclude;
                    if (!removed) result.kept.Add(si);
                    if (removed) result.removed++;
                    else if (finalRadius < originalRadius - 1e-5f) result.shrunk++;
                    if (removed || finalRadius < originalRadius - 1e-5f || hitAffected)
                    {
                        string reason = Reason(samples, inputs[si].center, hitBefore, originalRadius);
                        result.adjustments.Add(new Adjustment
                        {
                            sphereIndex = si, originalRadius = originalRadius,
                            newRadius = removed ? 0f : finalRadius, removed = removed, reason = reason,
                            originalHitRadius = hitBefore, newHitRadius = hitAfter
                        });
                    }
                    if (!removed)
                    {
                        foreach (var s in samples)
                        {
                            float depth = hitAfter + finalRadius - Vector3.Distance(s.point, inputs[si].center);
                            if (depth > result.outputPenetration) result.outputPenetration = depth;
                        }
                    }
                }
            }
            return outputs;
        }
    }
}
