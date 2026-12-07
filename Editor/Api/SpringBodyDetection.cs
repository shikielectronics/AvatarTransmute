using System.Linq;
using UnityEngine;
namespace AvatarTransmute
{
    // 姿勢に基づく初期設定。衣装形状や全アニメーションの衝突保証ではない。
    internal static class SpringBodyDetection
    {
        internal static float SegmentDistance(Vector3 point, Vector3 start, Vector3 end)
        {
            var axis = end - start;
            float t = axis.sqrMagnitude > 1e-12f ? Mathf.Clamp01(Vector3.Dot(point - start, axis) / axis.sqrMagnitude) : 0;
            return Vector3.Distance(point, start + axis * t);
        }
        internal static void Infer(GameObject root, PhysicsSource source, ref bool legs, ref bool arms, out bool torso, AvatarReport report)
        {
            torso = false;
            var animator = root.GetComponent<Animator>();
            if (!animator || !animator.avatar || !animator.avatar.isHuman)
            {
                legs = arms = false;
                report.Add(Severity.Warning, "AUTO_BODY_UNRESOLVED", source.root.name, "Humanoidがないため身体の補助コライダーは自動生成しません。元のコライダー参照は保持します。");
                return;
            }
            var points = source.root.GetComponentsInChildren<Transform>(false)
                .Where(t => !source.ignored.Any(ignore => ignore && (t == ignore || t.IsChildOf(ignore))))
                .Select(t => root.transform.InverseTransformPoint(t.position)).ToArray();
            var legPairs = new[] {HumanBodyBones.LeftUpperLeg,HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftLowerLeg,HumanBodyBones.LeftFoot,
                HumanBodyBones.RightUpperLeg,HumanBodyBones.RightLowerLeg, HumanBodyBones.RightLowerLeg,HumanBodyBones.RightFoot};
            var armPairs = new[] {HumanBodyBones.LeftUpperArm,HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftLowerArm,HumanBodyBones.LeftHand,
                HumanBodyBones.RightUpperArm,HumanBodyBones.RightLowerArm, HumanBodyBones.RightLowerArm,HumanBodyBones.RightHand};
            float ld = Distance(legPairs), ad = Distance(armPairs), td = Distance(new[] {HumanBodyBones.Hips,HumanBodyBones.Chest});
            bool named = legs || arms;
            legs &= !float.IsInfinity(ld); arms &= !float.IsInfinity(ad);
            if (!named)
            {
                // 半径+8cm以内の最も近い身体部位を候補にする。名前で明示された衣装には追加推定しない。
                float l = ld / .15f, a = ad / .115f, t = td / .20f;
                if (Mathf.Min(l, Mathf.Min(a, t)) <= 1)
                { legs = l <= a && l <= t; arms = !legs && a <= t; torso = !legs && !arms; }
            }
            if (!legs && !arms && !torso)
                report.Add(Severity.Warning, "AUTO_BODY_UNRESOLVED", source.root.name, "補助コライダーの部位を確定できません。元の参照を保持します。必要なら脚・腕・胴体を手動設定してください。");
            float Distance(HumanBodyBones[] pairs)
            {
                float best = float.PositiveInfinity;
                for (int i = 0; i < pairs.Length; i += 2)
                {
                    var start = animator.GetBoneTransform(pairs[i]); var end = animator.GetBoneTransform(pairs[i+1]);
                    if (!start || !end || start == source.root || start.IsChildOf(source.root)) continue;
                    var from = root.transform.InverseTransformPoint(start.position); var to = root.transform.InverseTransformPoint(end.position);
                    foreach (var point in points) best = Mathf.Min(best, SegmentDistance(point, from, to));
                }
                return best;
            }
        }
    }
}
