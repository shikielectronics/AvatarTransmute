using System;
using System.Collections.Generic;
using System.Linq;
using AvatarTransmute.ThirdParty.Newtonsoft.Json.Linq;
using UnityEngine;
namespace AvatarTransmute
{
    internal static class SpringCollisionAssigner
    {
        internal static void ValidateBindings(GameObject avatar, List<PhysicsSource> sources, VrmExportOptions options)
        {
            foreach (var binding in options.springCollisions)
            {
                var t = AvatarIds.Resolve(avatar.transform, binding.rootId);
                if (!t || !sources.Any(s => s.root == t || s.root.IsChildOf(t)))
                    throw new InvalidOperationException("コライダー割当先に有効な揺れ物がありません。起点を確認してください。");
                foreach (float radius in new[] { binding.legRadius, binding.armRadius, binding.torsoRadius })
                    if (float.IsNaN(radius) || float.IsInfinity(radius) || radius <= 0)
                        throw new InvalidOperationException("補助コライダー半径は有限の正の値にしてください。");
                if (float.IsNaN(binding.gravityOverride) || float.IsInfinity(binding.gravityOverride) || Mathf.Abs(binding.gravityOverride) > 2f)
                    throw new InvalidOperationException("個別VRM重力は-2〜2の有限値にしてください。");
            }
        }
        internal static JArray Apply(GameObject avatar, PhysicsSource source, Dictionary<Transform, int> ids,
            JArray colliders, VrmExportOptions options, AvatarReport report, out bool protect)
        {
            protect = false; var added = new JArray();
            Dictionary<string, int> colliderIndexByJson = null;
            foreach (var binding in options.springCollisions)
            {
                var root = AvatarIds.Resolve(avatar.transform, binding.rootId);
                if (!root || !(source.root == root || source.root.IsChildOf(root))) continue;
                protect |= binding.preserveJoints;
                foreach (var id in binding.colliderIds)
                {
                    var node = AvatarIds.Resolve(avatar.transform, id);
                    if (!node) throw new InvalidOperationException("追加コライダーの参照が未設定または失われています。");
                    var found = node.GetComponents<Component>().Where(c => c && AvatarAnalyzer.IsEnabled(c) &&
                        (c.GetType().Name == "VRCPhysBoneCollider" || c.GetType().FullName == PhysicsSource.PortableCollider)).ToArray();
                    if (found.Length == 0) throw new InvalidOperationException(node.name + ": 有効なVRC/Portableコライダーがありません。");
                    foreach (var c in found) if (!source.colliders.Contains(c)) source.AddCollider(c, ColliderOrigin.Manual);
                }
                if (!options.enableAdditionalBodyColliders)
                {
                    if (binding.legs || binding.arms || binding.torso)
                        report.Add(Severity.Info, "SPRING_AUXILIARY_DISABLED", source.root.name,
                            "保存済みの身体補助コライダーはOFFです。元のVRC参照と明示した既存コライダー参照は保持します。");
                    continue;
                }
                var animator = avatar.GetComponent<Animator>();
                if ((binding.legs || binding.arms || binding.torso) && (!animator || !animator.avatar || !animator.avatar.isHuman))
                    throw new InvalidOperationException("身体の補助コライダーにはHumanoid Avatarが必要です。");
                if (binding.legs)
                    foreach (var pair in new[] { new[] { HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg }, new[] { HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftFoot },
                        new[] { HumanBodyBones.RightUpperLeg, HumanBodyBones.RightLowerLeg }, new[] { HumanBodyBones.RightLowerLeg, HumanBodyBones.RightFoot } }) Add(pair, binding.legRadius);
                if (binding.arms)
                    foreach (var pair in new[] { new[] { HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm }, new[] { HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand },
                        new[] { HumanBodyBones.RightUpperArm, HumanBodyBones.RightLowerArm }, new[] { HumanBodyBones.RightLowerArm, HumanBodyBones.RightHand } }) Add(pair, binding.armRadius);
                if (binding.torso) Add(new[] { HumanBodyBones.Hips, HumanBodyBones.Chest }, binding.torsoRadius);
                void Add(HumanBodyBones[] pair, float radius)
                {
                    var start = animator.GetBoneTransform(pair[0]); var end = animator.GetBoneTransform(pair[1]);
                    if (!start || !end) throw new InvalidOperationException("補助コライダーの身体ボーンがありません: " + pair[0] + "/" + pair[1]);
                    if (start == source.root || start.IsChildOf(source.root))
                        throw new InvalidOperationException("揺れ物自身の制御範囲に身体コライダーは割り当てられません: " + start.name);
                    var data = Capsule(avatar.transform, start, end, ids[start], radius);
                    colliderIndexByJson ??= new Dictionary<string, int>(StringComparer.Ordinal);
                    int index = PhysBoneAdapter.GetOrAddCollider(colliders, data, colliderIndexByJson);
                    if (!added.Any(x => (int)x == index)) added.Add(index);
                }
                report.Add(Severity.Info, "SPRING_COLLIDERS_ASSIGNED", source.root.name,
                    $"既存の揺れパラメータを保持し、追加参照{binding.colliderIds.Count}件・身体の補助コライダーを反映します。節保護={binding.preserveJoints}。");
            }
            return added;
        }
        internal static JObject Capsule(Transform avatar, Transform start, Transform end, int node, float radius)
        {
            var matrix = avatar.worldToLocalMatrix * start.localToWorldMatrix;
            float scale = Mathf.Max(((Vector3)matrix.GetColumn(0)).magnitude, Mathf.Max(((Vector3)matrix.GetColumn(1)).magnitude, ((Vector3)matrix.GetColumn(2)).magnitude));
            if (scale <= 0 || float.IsNaN(scale) || float.IsInfinity(scale)) throw new InvalidOperationException("身体コライダーのScaleが不正です。");
            return new JObject { ["node"] = node, ["shape"] = new JObject { ["capsule"] = new JObject {
                ["offset"] = VrmExporter.Vector(Vector3.zero), ["tail"] = VrmExporter.Vector(start.InverseTransformPoint(end.position)), ["radius"] = radius / scale } } };
        }
    }
}
