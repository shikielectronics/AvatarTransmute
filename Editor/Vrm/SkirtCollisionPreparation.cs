using System;
using System.Collections.Generic;
using System.Linq;
using AvatarTransmute.ThirdParty.Newtonsoft.Json.Linq;
using UnityEngine;
namespace AvatarTransmute
{
    internal static class SkirtCollisionPreparation
    {
        // Reuse explicitly assigned capsules. Do not invent collider radii or override collision-OFF.
        internal static HashSet<int> Apply(GameObject avatar, Dictionary<Transform,int> ids,
            JArray nodes, JArray springs, JArray colliders, JArray groups, AvatarReport report,
            VrmSpecVersion version = VrmSpecVersion.Vrm1)
        {
            var preserved = new HashSet<int>();
            var animator = avatar.GetComponent<Animator>();
            if (!animator || !animator.isHuman)
            {
                report.Add(Severity.Warning, "SKIRT_BODY_FIT_SKIPPED", avatar.name, "Humanoidがないため太ももコライダーの自動調整を省略しました。");
                return preserved;
            }
            var pose = new SpringRestPose(nodes);
            var remap = new Dictionary<int,int>();
            foreach (JObject spring in springs)
            {
                if (!SkirtCollisionPolicy.IsSkirt((string)spring["name"])) continue;
                var selected = (spring["colliderGroups"] as JArray ?? new JArray()).Values<int>()
                    .SelectMany(g => ((JArray)groups[g]["colliders"]).Values<int>()).Distinct().ToArray();
                var output = new JArray(); int found = 0;
                foreach (int index in selected)
                {
                    var c = (JObject)colliders[index]; int colliderNode = (int)c["node"];
                    if (ExtendedSpringCollider.Shape(c) != null) { output.Add(index); continue; }
                    var capsule = c["shape"]?["capsule"] as JObject;
                    int replacement = index;
                    foreach (var pair in new[] {
                        new[] { HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg },
                        new[] { HumanBodyBones.RightUpperLeg, HumanBodyBones.RightLowerLeg } })
                    {
                        var upper = animator.GetBoneTransform(pair[0]); var lower = animator.GetBoneTransform(pair[1]);
                        if (!upper || !lower || !ids.TryGetValue(upper,out int ui) || !ids.TryGetValue(lower,out int li)) continue;
                        if (!pose.IsAncestor(ui, colliderNode) || pose.IsAncestor(li,colliderNode)) continue;
                        found++;
                        if (remap.TryGetValue(index,out replacement)) break;
                        replacement = index;
                        if (capsule != null)
                        {
                            var matrix = pose.Matrix(colliderNode);
                            var from = SpringRestPose.Vector(capsule["offset"], Vector3.zero);
                            var tail = SpringRestPose.Vector(capsule["tail"], from);
                            var direction = tail-from; float length = direction.magnitude;
                            float radius = (float)capsule["radius"];
                            float outputScale = version == VrmSpecVersion.Vrm0
                                ? SpringRestPose.BasisScale(matrix)
                                : pose.Vrm1RuntimeScaleUpperBound(colliderNode);
                            var kneeWorld = pose.Matrix(li).MultiplyPoint3x4(Vector3.zero);
                            var hipWorld = pose.Matrix(ui).MultiplyPoint3x4(Vector3.zero);
                            var axisWorld = matrix.MultiplyVector(direction.normalized);
                            float axisScale = axisWorld.magnitude;
                            float legLength = Vector3.Distance(kneeWorld, hipWorld);
                            if (length > 1e-6f && axisScale > 1e-8f && radius > 0 &&
                                outputScale > 0 && !float.IsNaN(outputScale) && !float.IsInfinity(outputScale) &&
                                radius*outputScale < legLength*0.5f &&
                                Vector3.Dot(axisWorld/axisScale,(kneeWorld-hipWorld).normalized) > 0.9f)
                            {
                                // The capsule is drawn with radius * outputScale in model space.
                                // Stop the axis that far before the knee, then convert the length
                                // back to the collider-local axis so a non-uniform scale cannot
                                // extend the shape past the knee (audit S12 #3).
                                var fromWorld = matrix.MultiplyPoint3x4(from);
                                float kneeProjection = Vector3.Dot(kneeWorld-fromWorld, axisWorld/axisScale);
                                float next = (kneeProjection-radius*outputScale)/axisScale;
                                if (next > length+1e-5f)
                                {
                                    var clone = (JObject)c.DeepClone(); var point = from+direction.normalized*next;
                                    // Coordinates are already glTF-local; do not reflect them a second time.
                                    clone["shape"]["capsule"]["tail"] = new JArray(point.x,point.y,point.z);
                                    replacement=colliders.Count; colliders.Add(clone);
                                    report.Add(Severity.Info,"SKIRT_THIGH_CAPSULE_EXTENDED",(string)spring["name"],
                                        $"太ももの既存カプセルを膝手前まで延長しました。軸長 {length:F4} → {next:F4}（Colliderローカル単位）。半径とオフセットは保持します。");
                                }
                            }
                        }
                        remap[index]=replacement;
                        preserved.Add(replacement);
                        break;
                    }
                    if (!output.Values<int>().Contains(replacement)) output.Add(replacement);
                }
                // Reuse the avatar's existing Hips collider for skirt/garment hems.
                // Fit against joint centers before cloth radii, and reject severe rest overlap.
                var hips = animator.GetBoneTransform(HumanBodyBones.Hips);
                if (selected.Length > 0 && hips && ids.TryGetValue(hips, out int hipId))
                {
                    int waistCount = colliders.Count;
                    for (int wi = 0; wi < waistCount; wi++)
                    {
                        var waist = (JObject)colliders[wi];
                        if ((int)waist["node"] != hipId || preserved.Contains(wi) || ExtendedSpringCollider.Shape(waist) != null) continue;
                        var shape = waist["shape"]?["sphere"] ?? waist["shape"]?["capsule"];
                        if (shape == null) continue;
                        var wm = pose.Matrix(hipId);
                        float scale = version == VrmSpecVersion.Vrm0
                            ? SpringRestPose.BasisScale(wm)
                            : pose.Vrm1RuntimeScaleUpperBound(hipId);
                        float original = (float)shape["radius"] * scale;
                        if (original <= 0 || float.IsNaN(original) || float.IsInfinity(original)) continue;
                        // Use the same head-projected body distance as the VRM runtime. A
                        // tail-to-axis measurement underestimates the clearance of a capsule
                        // whose axis is offset from the joint head and needlessly drops the
                        // avatar's own waist collider (audit S12 #3).
                        var joints = (JArray)spring["joints"]; float nearest = float.PositiveInfinity;
                        for (int ji = 0; ji + 1 < joints.Count; ji++)
                        {
                            var head = pose.Matrix((int)joints[ji]["node"]).MultiplyPoint3x4(Vector3.zero);
                            var point = pose.Matrix((int)joints[ji+1]["node"]).MultiplyPoint3x4(Vector3.zero);
                            nearest = Mathf.Min(nearest, ExtendedSpringCollider.BodyDistance(shape, wm, point, head));
                        }
                        if (nearest > original + 0.03f) continue;
                        float allowed = Mathf.Min(original, nearest-0.001f);
                        if (allowed < original*0.8f)
                        {
                            report.Add(Severity.Warning,"SKIRT_WAIST_COLLIDER_SKIPPED",(string)spring["name"],
                                "腰Colliderの静止時の重なりが大きいため自動追加を省略しました。衣装の骨位置・ウェイト確認が必要です。");
                            continue;
                        }
                        var clone = (JObject)waist.DeepClone();
                        (clone["shape"]["sphere"] ?? clone["shape"]["capsule"])["radius"] = allowed / scale;
                        int ci = colliders.Count;
                        colliders.Add(clone);
                        preserved.Add(ci);
                        int assignedIndex = -1;
                        for (int oi = 0; oi < output.Count; oi++)
                            if ((int)output[oi] == wi) { assignedIndex = oi; break; }
                        if (assignedIndex >= 0) output[assignedIndex] = ci;
                        else output.Add(ci);
                        found++;
                        report.Add(Severity.Info,"SKIRT_WAIST_COLLIDER_ASSIGNED",(string)spring["name"],
                            $"腰Colliderを裾へ自動割当。半径 {original:F4} → {allowed:F4}m。静止姿勢の節中心に合わせた近似です。");
                    }
                }
                if (found == 0)
                {
                    report.Add(Severity.Warning,"SKIRT_THIGH_COLLIDER_MISSING",(string)spring["name"],
                        "割当済みの太ももコライダーがありません。身体補助コライダーまたは既存の脚コライダーを指定してください。半径は推測しません。");
                    continue;
                }
                spring["colliderGroups"]=new JArray(groups.Count);
                groups.Add(new JObject { ["name"]=(string)spring["name"]+"_BodyCoverage", ["colliders"]=output });
            }
            return preserved;
        }
    }
}
