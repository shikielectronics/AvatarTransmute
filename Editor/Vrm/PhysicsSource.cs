using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AvatarTransmute
{
    internal enum PhysBoneImmobileType { AllMotion, World }
    internal enum PhysBoneLimitType { None, Angle, Hinge, Polar }
    internal enum ColliderOrigin { Explicit, Global, Manual, Auto }

    // SDK型への直接依存を避け、読み取り専用の中間表現にする。
    internal sealed class PhysicsSource
    {
        internal const string PortableBone = "nadena.dev.ndmf.multiplatform.components.PortableDynamicBone";
        internal const string PortableCollider = "nadena.dev.ndmf.multiplatform.components.PortableDynamicBoneCollider";
        internal Component component;
        internal Transform root;
        internal bool portable;
        internal bool advanced;
        internal bool version11;
        internal PhysBoneLimitType limitType;
        internal bool hasRotatedLimit;
        internal PhysBoneImmobileType? immobileType;
        internal float immobile;
        internal AnimationCurve immobileCurve;
        internal SerializedObject data;
        internal ManualSpringBinding manual;
        internal List<Transform> ignored = new List<Transform>();
        internal List<Component> colliders = new List<Component>();
        internal List<ColliderOrigin> colliderOrigins = new List<ColliderOrigin>();
        internal Vector3 endpoint;
        internal int multi;

        internal bool IsVrc => !portable && manual == null && data != null;

        internal void AddCollider(Component collider, ColliderOrigin origin)
        {
            colliders.Add(collider);
            colliderOrigins.Add(origin);
        }

        internal ColliderOrigin OriginAt(int index) =>
            index >= 0 && index < colliderOrigins.Count ? colliderOrigins[index] : ColliderOrigin.Explicit;

        internal bool AllowsGlobalCollision(Component collider)
        {
            if (collider == null) return false;
            if (manual != null) return ColliderAllowsGlobalCollision(collider);
            if (portable || data == null) return false;
            return PhysBoneAllowsGlobalCollision(data) && ColliderAllowsGlobalCollision(collider);
        }

        internal static bool AllowsGlobalCollision(SerializedObject physBone, Component collider)
        {
            if (physBone == null || collider == null) return false;
            return PhysBoneAllowsGlobalCollision(physBone) && ColliderAllowsGlobalCollision(collider);
        }

        internal float ImmobileAt(float fraction) => WithCurve(immobile, immobileCurve, fraction, "immobile");

        internal float GravityFalloffAt(float fraction) =>
            WithCurve(data.FindProperty("gravityFalloff")?.floatValue ?? 0,
                data.FindProperty("gravityFalloffCurve")?.animationCurveValue, fraction, "gravityFalloff");

        internal bool HasNonUnitImmobileCurve()
        {
            if (immobileCurve == null || immobileCurve.length == 0) return false;
            var keys = immobileCurve.keys;
            for (int i = 0; i < keys.Length; i++)
            {
                if (keys[i].value != 1f ||
                    (i > 0 && keys[i].inTangent != 0f) ||
                    (i < keys.Length - 1 && keys[i].outTangent != 0f))
                    return true;
            }
            return false;
        }

        internal static bool IsPortable(Component c) => c &&
            (c.GetType().FullName == PortableBone || c.GetType().FullName == PortableCollider);
        internal static SerializedProperty Required(SerializedObject so, string name)
        {
            var p = so.FindProperty(name);
            if (p == null) throw new InvalidOperationException($"非対応フィールド: {so.targetObject.GetType().FullName}.{name}");
            return p;
        }
        internal static List<PhysicsSource> Read(GameObject avatar, AvatarReport report)
        {
            var all = new List<PhysicsSource>();
            foreach (var c in avatar.GetComponentsInChildren<Component>(true))
            {
                if (!c || !AvatarAnalyzer.IsEnabled(c)) continue;
                bool portable = c.GetType().FullName == PortableBone;
                if (!portable && c.GetType().Name != "VRCPhysBone") continue;
                all.Add(ReadOne(c, portable, avatar.transform));
            }
            return Select(all, report);
        }
        internal static void AddManual(GameObject avatar, List<PhysicsSource> sources, VrmExportOptions options, AvatarReport report)
        {
            var humanoid = new HashSet<Transform>();
            var animator = avatar.GetComponent<Animator>();
            if (animator && animator.avatar && animator.avatar.isHuman)
                for (int i = 0; i < (int)HumanBodyBones.LastBone; i++)
                { var t = animator.GetBoneTransform((HumanBodyBones)i); if (t) humanoid.Add(t); }
            var roots = new HashSet<Transform>();
            foreach (var binding in options.manualSprings)
            {
                var t = AvatarIds.Resolve(avatar.transform, binding.rootId);
                if (!t || t == avatar.transform || !t.gameObject.activeInHierarchy)
                    throw new InvalidOperationException("手動揺れ物の起点が無効です。髪・スカート等の起点を指定してください。");
                if (humanoid.Any(b => b == t || b.IsChildOf(t)))
                    throw new InvalidOperationException("Humanoid本体を含むArmatureは手動揺れ物にできません: " + t.name);
                if (roots.Any(b => b == t || b.IsChildOf(t) || t.IsChildOf(b)))
                    throw new InvalidOperationException("手動揺れ物の起点が重複しています: " + t.name);
                roots.Add(t);
                foreach (float v in new[] { binding.radius, binding.pull, binding.spring, binding.gravity, binding.endpoint.sqrMagnitude })
                    if (float.IsNaN(v) || float.IsInfinity(v)) throw new InvalidOperationException("手動揺れ物に非有限値があります。");
                if (binding.radius < 0 || binding.pull < 0 || binding.pull > 1 || binding.spring < 0 || binding.spring > 1 || Mathf.Abs(binding.gravity) > 1)
                    throw new InvalidOperationException("手動揺れ物の半径・Pull/Spring/Gravityの範囲が不正です。");
                int replaced = sources.RemoveAll(existing => existing.root == t || existing.root.IsChildOf(t));
                var s = new PhysicsSource { component = t, root = t, manual = binding, endpoint = binding.endpoint, multi = 0 };
                foreach (string id in binding.colliderIds)
                {
                    var node = AvatarIds.Resolve(avatar.transform, id);
                    if (!node) throw new InvalidOperationException("手動コライダー参照が無効です。");
                    var cols = node.GetComponents<Component>().Where(c => c &&
                        (c.GetType().Name == "VRCPhysBoneCollider" || c.GetType().FullName == PortableCollider)).ToArray();
                    if (cols.Length == 0) throw new InvalidOperationException("指定先にVRC/Portableコライダーがありません: " + node.name);
                    foreach (var col in cols) s.AddCollider(col, ColliderOrigin.Manual);
                }
                sources.Add(s);
                report.Add(Severity.Info, "MANUAL_SPRING", t.name, $"指定した起点以下を手動揺れ物として出力します。既存設定{replaced}件を置き換えます。");
            }
        }
        internal static PhysicsSource ReadOne(Component c, bool portable, Transform avatarRoot)
        {
            var so = new SerializedObject(c);
            var s = new PhysicsSource { component = c, portable = portable, data = so };
            s.root = Required(so, portable ? "m_root" : "rootTransform").objectReferenceValue as Transform;
            if (!s.root) s.root = c.transform;
            if (!s.root.IsChildOf(avatarRoot) && s.root != avatarRoot)
                throw new InvalidOperationException("アバター外の揺れ物ルート: " + c.name);
            foreach (var field in portable
                ? new[] { "m_baseRadius.m_value", "m_radiusCurve.m_value", "m_templateName.m_value" }
                : new[] { "pull", "spring", "gravity", "radius" }) Required(so, field);
            var ignore = Required(so, portable ? "m_ignoreTransforms.m_value" : "ignoreTransforms");
            var cols = Required(so, portable ? "m_colliders.m_value" : "colliders");
            for (int i = 0; i < ignore.arraySize; i++)
            {
                if (!(ignore.GetArrayElementAtIndex(i).objectReferenceValue is Transform t)) continue;
                // VRChat's InitTransforms and NDMF's Portable traversal only test children against
                // ignoreTransforms; root and ancestor entries have no effect there.
                if (t == s.root || s.root.IsChildOf(t)) continue;
                s.ignored.Add(t);
            }
            for (int i = 0; i < cols.arraySize; i++)
                s.AddCollider(cols.GetArrayElementAtIndex(i).objectReferenceValue as Component,
                    ColliderOrigin.Explicit); // Preserve missing slots for per-source diagnostics.
            s.endpoint = portable ? Vector3.zero : Required(so, "endpointPosition").vector3Value;
            if (!portable)
            {
                s.version11 = EnumName(so.FindProperty("version")) == "Version_1_1";
                Enum.TryParse(EnumName(so.FindProperty("limitType")), out s.limitType);
                s.hasRotatedLimit = (so.FindProperty("limitRotation")?.vector3Value ?? Vector3.zero) != Vector3.zero ||
                    new[] { "limitRotationXCurve", "limitRotationYCurve", "limitRotationZCurve" }
                        .Any(field => HasNonzeroKeys(so.FindProperty(field)?.animationCurveValue));
                var immobileMode = so.FindProperty("immobileType");
                if (immobileMode != null && immobileMode.propertyType == SerializedPropertyType.Enum)
                {
                    int index = immobileMode.enumValueIndex;
                    var names = immobileMode.enumNames;
                    if (index >= 0 && index < names.Length &&
                        Enum.TryParse<PhysBoneImmobileType>(names[index], out var mode))
                        s.immobileType = mode;
                }
                s.immobile = so.FindProperty("immobile")?.floatValue ?? 0f;
                s.immobileCurve = so.FindProperty("immobileCurve")?.animationCurveValue;
                s.advanced = EnumName(so.FindProperty("integrationType")) == "Advanced";
            }
            // NDMF IgnoreMultiChild=trueでは分岐点を固定する近似を採用。
            s.multi = portable ? (Required(so, "m_ignoreMultiChild.m_value").boolValue ? 0 : 1)
                : so.FindProperty("multiChildType")?.enumValueIndex ?? 0;
            return s;
        }

        internal static string EnumName(SerializedProperty property)
        {
            if (property == null || property.propertyType != SerializedPropertyType.Enum) return null;
            int index = property.enumValueIndex;
            var names = property.enumNames;
            return index >= 0 && index < names.Length ? names[index] : null;
        }

        internal static Transform ColliderRoot(Component collider)
        {
            if (!collider) return null;
            bool portable = collider.GetType().FullName == PortableCollider;
            var so = new SerializedObject(collider);
            var property = so.FindProperty(portable ? "m_root" : "rootTransform");
            return property != null && property.objectReferenceValue is Transform root ? root : collider.transform;
        }

        // Mirrors VRCPhysBoneBase.IsCollisionAllowed for a collider on the same avatar.
        internal static bool PhysBoneAllowsGlobalCollision(SerializedObject data)
        {
            if (data == null) return false;
            string setting = EnumName(data.FindProperty("allowCollision"));
            if (setting == null) return true; // SDK default is True when the field is absent.
            if (setting == "False") return false;
            if (setting != "Other") return true;
            bool allowSelf = data.FindProperty("collisionFilter.allowSelf")?.boolValue ?? true;
            int contentTypes = data.FindProperty("collisionFilter.contentTypes")?.intValue ?? -1;
            return allowSelf && ContainsAvatar(contentTypes);
        }

        internal static string PhysBoneGlobalCollisionReason(SerializedObject data)
        {
            if (data == null) return "参照できるPhysBone設定がありません";
            string setting = EnumName(data.FindProperty("allowCollision"));
            if (setting == null) return null;
            if (setting == "False") return "Allow Collision=False";
            if (setting != "Other") return null;
            bool allowSelf = data.FindProperty("collisionFilter.allowSelf")?.boolValue ?? true;
            int contentTypes = data.FindProperty("collisionFilter.contentTypes")?.intValue ?? -1;
            if (!allowSelf) return "Allow Collision=Other で自分自身が許可されていません";
            if (!ContainsAvatar(contentTypes)) return "Allow Collision=Other でAvatarが対象外です";
            return null;
        }

        // VRChat supports Global Collision only on Sphere and Capsule colliders. Inside Bounds is
        // a modifier of those shapes rather than a separate shape type, so inside sphere/capsule
        // remains eligible; Plane stays explicit-only. This is shared by every automatic global
        // path (direct Global addition and automatic body collider assignment via
        // AllowsGlobalCollision) so the shape rule cannot diverge between them.
        internal static bool SupportsGlobalCollisionShape(Component collider)
        {
            if (!collider || collider.GetType().Name != "VRCPhysBoneCollider") return false;
            var shape = new SerializedObject(collider).FindProperty("shapeType");
            if (shape == null || shape.propertyType != SerializedPropertyType.Enum) return false;
            // VRCPhysBoneCollider shapeType: 0=Sphere, 1=Capsule, 2=Plane.
            return shape.enumValueIndex == 0 || shape.enumValueIndex == 1;
        }

        internal static bool ColliderAllowsGlobalCollision(Component collider)
        {
            if (!SupportsGlobalCollisionShape(collider)) return false;
            var so = new SerializedObject(collider);
            var settingProperty = so.FindProperty("globalCollision");
            string setting = EnumName(settingProperty);
            var version = so.FindProperty("_globalCollisionSerializationVersion");
            if (version != null && version.intValue < 1)
            {
                int oldFlags = so.FindProperty("globalCollisionFlags")?.intValue ?? 0;
                setting = oldFlags == -1 ? "True" : oldFlags == 0 ? "False" : "Other";
            }
            if (setting == null || setting == "False") return false;
            if (setting != "Other") return true;
            bool allowSelf = so.FindProperty("globalCollisionAllowSelf")?.boolValue ?? true;
            int flags = so.FindProperty("globalCollisionFlags")?.intValue ?? -1;
            return allowSelf && ContainsAvatar(flags);
        }

        private static bool ContainsAvatar(int flags) => flags == -1 || (flags & 1) != 0;

        internal static void AddGlobalColliders(GameObject avatar, List<PhysicsSource> sources, AvatarReport report)
        {
            if (avatar == null || sources == null || sources.Count == 0) return;
            var candidates = new List<Component>();
            foreach (var component in avatar.GetComponentsInChildren<Component>(true))
            {
                if (!component || !AvatarAnalyzer.IsEnabled(component)) continue;
                if (component.GetType().Name != "VRCPhysBoneCollider" &&
                    component.GetType().FullName != PortableCollider) continue;
                var root = ColliderRoot(component);
                if (!root || (root != avatar.transform && !root.IsChildOf(avatar.transform))) continue;
                candidates.Add(component);
            }
            if (candidates.Count == 0) return;

            int portableSources = 0;
            foreach (var source in sources)
            {
                if (source == null) continue;
                if (source.portable)
                {
                    portableSources++;
                    continue;
                }
                string label = source.root ? source.root.name : source.component ? source.component.name : "";
                string reason = source.manual == null ? PhysBoneGlobalCollisionReason(source.data) : null;
                if (reason != null)
                {
                    report?.Add(Severity.Info, "COLLIDER_GLOBAL_DISABLED", label,
                        $"{reason} のため、同一アバターのGlobal Colliderは自動追加しません。明示リストの参照は保持します。");
                    continue;
                }
                var added = new List<Component>();
                int filtered = 0;
                int shapeFiltered = 0;
                foreach (var collider in candidates)
                {
                    if (source.colliders.Contains(collider)) continue;
                    if (collider.GetType().Name != "VRCPhysBoneCollider") { filtered++; continue; }
                    if (!SupportsGlobalCollisionShape(collider)) { shapeFiltered++; continue; }
                    if (!ColliderAllowsGlobalCollision(collider)) { filtered++; continue; }
                    source.AddCollider(collider, ColliderOrigin.Global);
                    added.Add(collider);
                }
                if (added.Count > 0)
                    report?.Add(Severity.Info, "COLLIDER_GLOBAL_ADDED", label,
                        $"Allow CollisionとGlobal Collisionの両方が許可するGlobal Collider {added.Count}件を追加しました: " +
                        string.Join(", ", added.Select(c => c.name)) + "。" +
                        (shapeFiltered > 0 ? $"Global非対応の形状（Plane）{shapeFiltered}件は追加していません。" : ""));
                else if (filtered > 0 || shapeFiltered > 0)
                    report?.Add(Severity.Info, "COLLIDER_GLOBAL_FILTERED", label,
                        $"同一アバターのGlobal Collider候補{filtered + shapeFiltered}件は、Global非対応の形状（Plane）{shapeFiltered}件、" +
                        $"またはCollider側のGlobal Collision許可条件（False/Otherフィルター）{filtered}件のため除外しました。明示参照は保持します。");
            }
            if (portableSources > 0)
                report?.Add(Severity.Info, "COLLIDER_GLOBAL_DISABLED", "",
                    $"Portable揺れ物{portableSources}件はAllow Collision/Global Collision条件を保持しないため、明示リストのみを変換します。");
        }

        private static bool HasNonzeroKeys(AnimationCurve curve) => curve != null &&
            curve.keys.Any(key => key.value != 0 || key.inTangent != 0 || key.outTangent != 0);
        internal static List<PhysicsSource> Select(List<PhysicsSource> all, AvatarReport report)
        {
            var selected = new List<PhysicsSource>();
            foreach (var group in all.GroupBy(s => s.root))
            {
                var vrc = group.Where(s => !s.portable).ToArray();
                var portable = group.Where(s => s.portable).ToArray();
                // One solver per root. Prefer VRC over its Portable alias, then a component
                // attached directly to the controlled root. LINQ's stable ordering retains
                // hierarchy/component order for ties; do not average incompatible settings.
                var candidates = vrc.Length > 0 ? vrc : portable;
                var chosen = candidates.OrderByDescending(s => s.component.transform == s.root).First();
                if (candidates.Length > 1)
                {
                    string Describe(PhysicsSource s) => s.component.GetType().FullName + " @ " +
                        AnimationUtility.CalculateTransformPath(s.component.transform, null) +
                        " [component " + Array.IndexOf(s.component.GetComponents<Component>(), s.component) + "]";
                    report.Add(Severity.Warning, "PHYSBONE_DUPLICATE_RESOLVED", group.Key.name,
                        "同じ起点の揺れ物設定を自動選択しました。採用: " + Describe(chosen) +
                        " / 除外: " + string.Join("; ", candidates.Where(s => s != chosen).Select(Describe)) +
                        "。VRC優先・起点への直接配置優先・同順位はHierarchy/Component順です。採用した設定の力学値・除外ボーン・Collider参照を保持します。元コンポーネントは変更しません。異なる設定が重複している場合は揺れ方を確認してください。");
                }
                selected.Add(chosen);
                if (vrc.Length > 0 && portable.Length > 0)
                    report.Add(Severity.Info, "PORTABLE_PHYSICS_ALIAS", group.Key.name,
                        "同じルートのVRC設定を優先し、NDMF Portable側は二重出力しません。Portable側のOverrideは適用しません。");
                if (chosen.portable)
                    report.Add(Severity.Warning, "PORTABLE_PHYSICS_FALLBACK", group.Key.name,
                        "Portableのみの揺れ物です。半径・参照・除外を読み取り、力学値は出力設定のPortable値で近似します。TemplateNameから力学値の再現は行いません。");
            }
            return selected;
        }
        internal float Curve(string field, float fraction, VrmExportOptions options)
        {
            if (manual != null)
                return field == "radius" ? manual.radius : field == "pull" ? manual.pull : field == "spring" ? manual.spring : manual.gravity;
            if (portable && field != "radius")
                return field == "pull" ? options.portablePull : field == "spring" ? options.portableSpring : options.portableGravity;
            var valueProperty = data.FindProperty(portable ? "m_baseRadius.m_value" : field);
            // The SDK serializes Advanced Momentum as spring and its curve as springCurve.
            if (valueProperty == null && !portable && field == "stiffness") valueProperty = data.FindProperty("pull");
            if (valueProperty == null) throw new InvalidOperationException($"非対応フィールド: {component.GetType().FullName}.{field}");
            var value = valueProperty.floatValue;
            var curve = data.FindProperty(portable ? "m_radiusCurve.m_value" : field + "Curve")?.animationCurveValue;
            return WithCurve(value, curve, fraction, field);
        }

        internal float LimitAngleXAt(float fraction) => LimitAngleAt("maxAngleX", fraction);

        internal float LimitAngleZAt(float fraction) => LimitAngleAt("maxAngleZ", fraction);

        internal Quaternion LimitRotationAt(float fraction)
        {
            if (!IsVrc) return Quaternion.identity;
            Vector3 value = data.FindProperty("limitRotation")?.vector3Value ?? Vector3.zero;
            float x = WithCurve(value.x, data.FindProperty("limitRotationXCurve")?.animationCurveValue, fraction, "limitRotation.x");
            float y = WithCurve(value.y, data.FindProperty("limitRotationYCurve")?.animationCurveValue, fraction, "limitRotation.y");
            float z = WithCurve(value.z, data.FindProperty("limitRotationZCurve")?.animationCurveValue, fraction, "limitRotation.z");
            // PhysBone applies its limit rotation in the limit frame, in Z * Y * X order.
            return Quaternion.AngleAxis(z, Vector3.forward) *
                Quaternion.AngleAxis(y, Vector3.up) *
                Quaternion.AngleAxis(x, Vector3.right);
        }

        private float LimitAngleAt(string field, float fraction)
        {
            if (!IsVrc) return 0f;
            var property = data.FindProperty(field);
            float value = property?.floatValue ?? 0f;
            var curve = data.FindProperty(field + "Curve")?.animationCurveValue;
            return WithCurve(value, curve, fraction, field);
        }

        private float WithCurve(float value, AnimationCurve curve, float fraction, string field)
        {
            float result = value * (curve != null && curve.length > 0 ? curve.Evaluate(fraction) : 1f);
            if (float.IsNaN(result) || float.IsInfinity(result))
                throw new InvalidOperationException("揺れ物の値が非有限です: " + component.name + "/" + field);
            return result;
        }
        // 出力アバターの座標系で測る。シーン上の親やルートの回転・位置を混入させない。
        internal static float RadiusScale(Transform root, Transform t)
        {
            var m = root.worldToLocalMatrix * t.localToWorldMatrix;
            return Mathf.Max(m.MultiplyVector(Vector3.right).magnitude,
                m.MultiplyVector(Vector3.up).magnitude, m.MultiplyVector(Vector3.forward).magnitude);
        }
    }
}
