using System.Linq;
using AvatarTransmute.ThirdParty.Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace AvatarTransmute
{
    // VRM 1.0 VRMC_vrm.lookAt をVRChatのEye Look設定から書き出す。
    // VRM 0.x firstPerson.lookAt* への変換は Vrm0Compatibility.FirstPerson が担当する。
    internal static class LookAtWriter
    {
        // VRM 1.0 LookAtRangeMap 既定値（inputMaxValue=90, outputScale=10）。
        // UniVRM 0.x glTF_VRM_DegreeMap の xRange=90 / yRange=10 と同じ既定値。
        internal const float DefaultInputMaxValue = 90f;
        internal const float DefaultBoneOutputScale = 10f;
        // VRM 1.0 offsetFromHeadBone 既定値 [0, 0.06, 0]。
        // UniVRM 0.x VRMFirstPerson.FirstPersonOffset の既定値と同じ。
        internal static readonly Vector3 DefaultOffset = new Vector3(0f, 0.06f, 0f);
        private const float MinConfiguredAngle = 0.01f;

        internal readonly struct GazeLimits
        {
            internal readonly float Up;
            internal readonly float Down;
            internal readonly float Inner;
            internal readonly float Outer;

            internal GazeLimits(float up, float down, float inner, float outer)
            {
                Up = up;
                Down = down;
                Inner = inner;
                Outer = outer;
            }

            internal static GazeLimits Default => new GazeLimits(
                DefaultBoneOutputScale, DefaultBoneOutputScale, DefaultBoneOutputScale, DefaultBoneOutputScale);

            internal float For(string preset, bool leftEye)
            {
                switch (preset)
                {
                    case "lookUp": return Up;
                    case "lookDown": return Down;
                    case "lookLeft": return leftEye ? Outer : Inner;
                    case "lookRight": return leftEye ? Inner : Outer;
                    default: return DefaultBoneOutputScale;
                }
            }
        }

        internal static GazeLimits ReadBoneGazeLimits(GameObject root) =>
            ReadBoneGazeLimits(FindDescriptor(root));

        internal static GazeLimits ReadBoneGazeLimits(Component vrcDescriptor)
        {
            if (!vrcDescriptor) return GazeLimits.Default;
            using (var data = new SerializedObject(vrcDescriptor))
            {
                var settings = data.FindProperty("customEyeLookSettings");
                if (data.FindProperty("enableEyeLook")?.boolValue != true || settings == null)
                    return GazeLimits.Default;
                var limits = ReadLimits(settings);
                return new GazeLimits(
                    limits.up ?? DefaultBoneOutputScale,
                    limits.down ?? DefaultBoneOutputScale,
                    limits.inner ?? DefaultBoneOutputScale,
                    limits.outer ?? DefaultBoneOutputScale);
            }
        }

        private static Component FindDescriptor(GameObject root) => root
            ? root.GetComponents<Component>()
                .FirstOrDefault(c => c && c.GetType().Name == "VRCAvatarDescriptor")
            : null;

        internal static JObject Write(GameObject root, Animator animator, VrmExportOptions options, AvatarReport report)
        {
            var head = animator ? animator.GetBoneTransform(HumanBodyBones.Head) : null;
            var leftEye = animator ? animator.GetBoneTransform(HumanBodyBones.LeftEye) : null;
            var rightEye = animator ? animator.GetBoneTransform(HumanBodyBones.RightEye) : null;
            bool hasLookExpressions = new[] { "lookUp", "lookDown", "lookLeft", "lookRight" }
                .All(preset => options.expressions.Any(e => e.preset == preset));
            return Build(head, leftEye, rightEye, hasLookExpressions, FindDescriptor(root), report);
        }

        internal static JObject Build(Transform head, Transform leftEye, Transform rightEye,
            bool hasLookExpressions, Component vrcDescriptor, AvatarReport report)
        {
            bool bone = leftEye && rightEye;
            if (!bone && !hasLookExpressions)
            {
                report.Add(Severity.Info, "LOOKAT_NOT_EXPORTED", "",
                    "HumanoidのLeftEye/RightEyeボーンがなく、lookUp/lookDown/lookLeft/lookRight表情の割当もないため、lookAtを出力しません。");
                return null;
            }
            bool expression = !bone;
            string type = expression ? "expression" : "bone";

            using (var data = vrcDescriptor ? new SerializedObject(vrcDescriptor) : null)
            {
                var settings = data?.FindProperty("customEyeLookSettings");
                bool eyeLookEnabled = data?.FindProperty("enableEyeLook")?.boolValue == true && settings != null;
                var limits = eyeLookEnabled ? ReadLimits(settings) : null;

                int defaulted = 0;
                var inner = RangeMap(limits?.inner, expression, ref defaulted);
                var outer = RangeMap(limits?.outer, expression, ref defaulted);
                var down = RangeMap(limits?.down, expression, ref defaulted);
                var up = RangeMap(limits?.up, expression, ref defaulted);
                var offset = Offset(head, leftEye, rightEye, settings, report);

                if (defaulted == 4)
                    report.Add(Severity.Info, "LOOKAT_DEFAULT_RANGES", "",
                        (eyeLookEnabled
                            ? "VRChatの目回転制限が未設定のため"
                            : "VRChatのEye Lookが無効または未設定のため") +
                        $"VRM既定のレンジマップを使用します（inputMaxValue={DefaultInputMaxValue}、outputScale={(expression ? 1f : DefaultBoneOutputScale)}）。");

                report.Add(Severity.Info, "LOOKAT_EXPORTED", "",
                    $"lookAt（type={type}）を出力します。Inner={inner["inputMaxValue"]}° / Outer={outer["inputMaxValue"]}° / " +
                    $"Down={down["inputMaxValue"]}° / Up={up["inputMaxValue"]}°。" +
                    (expression
                        ? "expression型のためoutputScaleは表情Weightの最大1へ正規化しました。inputMaxValueはVRChatの目回転制限角からの近似です。"
                        : "VRChatの目回転制限を1:1のレンジマップ（inputMaxValue=outputScale=制限角）へ近似変換しました。VRChatのEye Movementカーブによる入力ゲインは再現しません。"));

                return new JObject
                {
                    ["offsetFromHeadBone"] = new JArray(offset.x, offset.y, offset.z),
                    ["type"] = type,
                    ["rangeMapHorizontalInner"] = inner,
                    ["rangeMapHorizontalOuter"] = outer,
                    ["rangeMapVerticalDown"] = down,
                    ["rangeMapVerticalUp"] = up
                };
            }
        }

        private sealed class LimitAngles
        {
            internal float? up, down, inner, outer;
        }

        private static LimitAngles ReadLimits(SerializedProperty settings)
        {
            var straight = settings.FindPropertyRelative("eyesLookingStraight");
            var up = settings.FindPropertyRelative("eyesLookingUp");
            var down = settings.FindPropertyRelative("eyesLookingDown");
            var left = settings.FindPropertyRelative("eyesLookingLeft");
            var right = settings.FindPropertyRelative("eyesLookingRight");
            return new LimitAngles
            {
                up = Average(LimitAngle(straight, up, "left", Vector3.right),
                             LimitAngle(straight, up, "right", Vector3.right)),
                down = Average(LimitAngle(straight, down, "left", Vector3.right),
                               LimitAngle(straight, down, "right", Vector3.right)),
                // Innerは鼻側への注視。Unityでは左目(-X)の右向き(+Y yaw)と右目(+X)の左向き(-Y yaw)。
                // X反転後も左右の解剖学は変わらないため、大きさはそのままVRM 1.0へ渡せる。
                inner = Average(LimitAngle(straight, right, "left", Vector3.up),
                                LimitAngle(straight, left, "right", Vector3.up)),
                outer = Average(LimitAngle(straight, left, "left", Vector3.up),
                                LimitAngle(straight, right, "right", Vector3.up))
            };
        }

        private static float? LimitAngle(SerializedProperty straight, SerializedProperty state,
            string side, Vector3 axis)
        {
            if (state == null) return null;
            bool linked = state.FindPropertyRelative("linked")?.boolValue == true;
            string other = side == "left" ? "right" : "left";
            var limit = Rotation(state, side) ?? (linked ? Rotation(state, other) : null);
            if (limit == null) return null;
            var rest = Rotation(straight, side) ?? (linked ? Rotation(straight, other) : null)
                       ?? Quaternion.identity;
            // 制限は静止状態からのローカル回転差。目ボーンのローカル軸が頭部と概ね一致する前提で
            // Up/DownはX軸、Left/RightはY軸のTwist角を取り、絶対値をレンジマップの角度にする。
            float angle = Mathf.Abs(AngleAroundAxis(Quaternion.Inverse(rest) * limit.Value, axis));
            return angle >= MinConfiguredAngle ? (float?)angle : null;
        }

        private static Quaternion? Rotation(SerializedProperty state, string side)
        {
            var property = state?.FindPropertyRelative(side);
            if (property == null || property.propertyType != SerializedPropertyType.Quaternion) return null;
            var q = property.quaternionValue;
            if (float.IsNaN(q.x) || float.IsNaN(q.y) || float.IsNaN(q.z) || float.IsNaN(q.w) ||
                float.IsInfinity(q.x) || float.IsInfinity(q.y) || float.IsInfinity(q.z) || float.IsInfinity(q.w) ||
                (q.x == 0 && q.y == 0 && q.z == 0 && q.w == 0))
                return null;
            return q.normalized;
        }

        // Swing-Twist分解のTwist角（度）。axisは単位ベクトル。
        // Unity左手系: +Y yawは右向き、+X pitchは下向き。出力はX反転でVRM右手系へ移るが、
        // レンジマップは符号を持たない大きさなので変換の影響を受けない。
        internal static float AngleAroundAxis(Quaternion rotation, Vector3 axis)
        {
            float projection = rotation.x * axis.x + rotation.y * axis.y + rotation.z * axis.z;
            float angle = 2f * Mathf.Atan2(projection, rotation.w) * Mathf.Rad2Deg;
            if (angle > 180f) angle -= 360f;
            else if (angle < -180f) angle += 360f;
            return angle;
        }

        private static float? Average(float? a, float? b) =>
            a.HasValue && b.HasValue ? (a.Value + b.Value) * 0.5f : a ?? b;

        private static JObject RangeMap(float? inputDegrees, bool expression, ref int defaulted)
        {
            if (!inputDegrees.HasValue) defaulted++;
            float input = inputDegrees ?? DefaultInputMaxValue;
            // bone型: 制限角まで1:1で目を回す近似。expression型: 最大入力でWeight 1。
            float output = expression ? 1f : inputDegrees ?? DefaultBoneOutputScale;
            return new JObject { ["inputMaxValue"] = input, ["outputScale"] = output };
        }

        private static Vector3 Offset(Transform head, Transform leftEye, Transform rightEye,
            SerializedProperty settings, AvatarReport report)
        {
            var left = leftEye && rightEye
                ? leftEye
                : settings?.FindPropertyRelative("leftEye")?.objectReferenceValue as Transform;
            var right = leftEye && rightEye
                ? rightEye
                : settings?.FindPropertyRelative("rightEye")?.objectReferenceValue as Transform;
            if (head && left && right)
            {
                var local = head.InverseTransformPoint((left.position + right.position) * 0.5f);
                // 目はHeadから数十cm以内。1mを超える位置は割当ミスとみなし既定値へ戻す。
                if (local.sqrMagnitude <= 1f &&
                    !float.IsNaN(local.sqrMagnitude) && !float.IsInfinity(local.sqrMagnitude))
                    return new Vector3(-local.x, local.y, local.z);
            }
            report.Add(Severity.Info, "LOOKAT_OFFSET_APPROXIMATED", "",
                "目ボーンから視点位置を特定できないため、VRM 1.0既定のoffsetFromHeadBone (0, 0.06, 0)を近似値として使用します。");
            return DefaultOffset;
        }
    }
}
