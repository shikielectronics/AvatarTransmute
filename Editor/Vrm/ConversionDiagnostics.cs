using System;
using System.Linq;
using AvatarTransmute.ThirdParty.Newtonsoft.Json.Linq;
using UnityEngine;
namespace AvatarTransmute
{
    internal static class ConversionDiagnostics
    {
        internal static void Physics(PhysicsSource source, AvatarReport report)
        {
            if (source.data == null || source.portable) return;
            if (source.advanced)
                report.Add(Severity.Info, "PHYSICS_ADVANCED_MAPPED", source.root.name,
                    "Advanced PhysBoneを検出しました。MomentumをVRMの慣性/dragへ、PullとStiffnessを復元力へ近似変換します。Simplified用Spring値は慣性変換に使用しません。");
            foreach (string name in new[] { "gravityFalloff", "immobile", "maxStretch", "maxSquish", "stretchMotion" })
            {
                var property=source.data.FindProperty(name);
                if (property != null && property.propertyType==UnityEditor.SerializedPropertyType.Float && Mathf.Abs(property.floatValue)>1e-6f)
                    report.Add(Severity.Warning,"PHYSICS_SETTING_NOT_REPRODUCED",source.root.name,
                        name+"="+property.floatValue.ToString("G5",System.Globalization.CultureInfo.InvariantCulture)+" は標準VRMへの変換で再現しません。静止姿勢や移動時の揺れを確認してください。");
            }
            foreach(string name in new[]{"limitType","integrationType"})
            {
                var property=source.data.FindProperty(name);
                if(property!=null && property.propertyType==UnityEditor.SerializedPropertyType.Enum && property.enumValueIndex>0)
                    report.Add(Severity.Warning,"PHYSICS_MODE_APPROXIMATION",source.root.name,
                        name+"="+property.enumDisplayNames[property.enumValueIndex]+" を使用しています。角度制限やAdvanced固有の力学は標準VRMへ同等変換できません。");
            }
        }
        internal static void ColliderAssignment(PhysicsSource source, AvatarReport report)
        {
            if (source == null || source.colliderOrigins.Count == 0) return;
            int explicitCount = 0, globalCount = 0, manualCount = 0, autoCount = 0, missingCount = 0;
            for (int i = 0; i < source.colliderOrigins.Count; i++)
            {
                switch (source.colliderOrigins[i])
                {
                    case ColliderOrigin.Explicit: explicitCount++; break;
                    case ColliderOrigin.Global: globalCount++; break;
                    case ColliderOrigin.Manual: manualCount++; break;
                    default: autoCount++; break;
                }
                if (i < source.colliders.Count && source.colliders[i] == null) missingCount++;
            }
            string label = source.root ? source.root.name : source.component ? source.component.name : "";
            report.Add(Severity.Info, "COLLIDER_ORIGIN_SUMMARY", label,
                $"衝突対象の出所: 明示{explicitCount}件 / 同一アバターGlobal{globalCount}件 / 手動追加{manualCount}件 / 自動追加{autoCount}件" +
                (missingCount > 0 ? $" / 欠損参照{missingCount}件" : "") +
                "。明示リストはAllow Collision=Falseでも保持し、Globalは両側の許可条件が一致し、形状がSphere/Capsuleの場合だけ追加します。");
        }
        internal static void RestCollisions(JObject json, AvatarReport report)
        {
            var physics=json["extensions"]?["VRMC_springBone"];
            if(physics==null)return;
            var pose = new SpringRestPose((JArray)json["nodes"]);
            var colliders=physics["colliders"] as JArray??new JArray();var groups=physics["colliderGroups"] as JArray??new JArray();
            var nodes=json["nodes"] as JArray;
            foreach(var token in colliders)
            {
                if(!(token is JObject collider))continue;
                if(!(ExtendedSpringCollider.Shape(collider)?["plane"] is JObject))continue;
                int colliderNode=(int?)collider["node"]??-1;
                if(colliderNode<0||nodes==null||colliderNode>=nodes.Count)continue;
                float retreat=ExtendedSpringCollider.PlaneFallbackRetreat(
                    pose.Matrix(colliderNode),pose.Rotation(colliderNode));
                if(!(retreat>ExtendedSpringCollider.PlaneFallbackRetreatWarning))continue;
                report.Add(Severity.Warning,"SPRING_PLANE_FALLBACK_SCALE_MISMATCH",
                    (string)nodes[colliderNode]["name"],
                    $"非一様スケールのため、UniVRMの版によって平面の代わりの球が平面から最大{retreat*1000f:F0} mm離れます。拡張形状に未対応の環境では、このCollider付近の衝突位置が版によって変わります。");
            }
            int total=0;
            foreach(var spring in physics["springs"] as JArray ?? new JArray())
            {
                var selected=(spring["colliderGroups"] as JArray??new JArray()).Values<int>()
                    .SelectMany(g=>((JArray)groups[g]["colliders"]).Values<int>()).Distinct().ToArray();
                var joints=(JArray)spring["joints"];int hits=0;float worst=0;
                for(int j=0;j<joints.Count-1;j++)
                {
                    var head=pose.Matrix((int)joints[j]["node"]).MultiplyPoint3x4(Vector3.zero);
                    var point=pose.Matrix((int)joints[j+1]["node"]).MultiplyPoint3x4(Vector3.zero);
                    float radius=(float?)joints[j]["hitRadius"]??0;
                    foreach(int c in selected)
                    {
                        var col=colliders[c];var matrix=pose.Matrix((int)col["node"]);
                        var rotation=pose.Rotation((int)col["node"]);
                        var extended=ExtendedSpringCollider.Shape(col);
                        var fallback=col["shape"];
                        float penetration=float.NegativeInfinity;
                        if(extended!=null)
                            penetration=Mathf.Max(penetration,ExtendedSpringCollider.RestPenetration(
                                extended, matrix, point, radius, head, rotation));
                        if(fallback!=null && !JToken.DeepEquals(fallback,extended))
                            penetration=Mathf.Max(penetration,ExtendedSpringCollider.RestPenetration(
                                fallback, matrix, point, radius, head, rotation));
                        if(penetration>StableSpringConversion.RestContactSafetyMargin){hits++;worst=Mathf.Max(worst,penetration);}
                    }
                }
                total+=hits;
                if(hits>0)report.Add(Severity.Warning,"REST_COLLISION_OVERLAP",(string)spring["name"],
                    $"基準姿勢でJoint末端とColliderの重なり{hits}件、最大{worst*1000:F1}mm相当。押し出しや跳ねの原因になります。起点・半径・配置を確認してください。");
            }
            report.Add(Severity.Info,"REST_COLLISION_CHECK","",$"初期姿勢の球・カプセル・平面との衝突を検査しました（{total}組）。メッシュの貫通・移動中の衝突・実行先の解法は実機で確認してください。");
        }
    }
}
