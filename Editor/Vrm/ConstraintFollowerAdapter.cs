using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;

namespace AvatarTransmute
{
    /// <summary>
    /// VRC/Unity ConstraintでHumanoid腕へ追従していた衣装用補助骨を、
    /// Constraintを持たないVRMでも動く親子関係へ変換する。
    /// Scene側のHierarchyやConstraint自体は変更しない。
    ///
    /// 重要: VRChat SDK 3.7以降ではアバター側Constraintの多くが
    /// VRC.SDK3.Dynamics.Constraint.Components.* であり、UnityEngine.Animationsだけを
    /// 見ると衣装骨を取りこぼす。このクラスはSDKへのコンパイル時依存を作らず、
    /// VRChat公式の公開API (TargetTransform / Sources / SourceTransform / Weight) を
    /// reflectionで読む。
    /// </summary>
    internal static class ConstraintFollowerAdapter
    {
        private const string UnityConstraintNamespace = "UnityEngine.Animations.";
        private const string VrcConstraintNamespace = "VRC.SDK3.Dynamics.Constraint.Components.";

        private sealed class ConstraintInfo
        {
            internal Component component;
            internal Transform target;
            internal List<Transform> sources = new List<Transform>();
            internal string typeName;
        }

        internal static Dictionary<Transform, Transform> Build(GameObject root, VrmExportOptions options, AvatarReport report)
        {
            var result = new Dictionary<Transform, Transform>();
            if (!root || options == null || !options.retargetConstraintFollowers) return result;
            var animator = root.GetComponent<Animator>();
            if (!animator || !animator.isHuman || !animator.avatar || !animator.avatar.isValid) return result;

            var usedSkinBones = UsedSkinBones(root);
            var infos = EnumerateConstraints(root).ToList();
            var mapped = new HashSet<Transform>();
            var humanoidBones = new HashSet<Transform>();
            for (int i = 0; i < (int)HumanBodyBones.LastBone; i++)
            {
                var bone = animator.GetBoneTransform((HumanBodyBones)i);
                if (bone) humanoidBones.Add(bone);
            }

            foreach (var info in infos)
            {
                var t = info.target;
                if (!t || t == root.transform || !t.IsChildOf(root.transform)) continue;
                // ConstraintのSource用マーカーまで無差別に親変更すると衣装ギミックを壊しうる。
                // 実際のスキニング骨、その祖先、または揺れ物の基準骨だけをVRM用階層へ変換する。
                bool skinRelevant = IsSkinRelevant(t, usedSkinBones);
                bool physicsRelevant = IsPhysicsRelevant(t);
                if (!skinRelevant && !physicsRelevant) continue;

                // ParentConstraintが「単一Source・実質100%追従」の場合は、VRM側ではSourceの子として
                // 現在姿勢の相対TRSを保持することで同じ追従を再現できる。コート裾などの
                // PhysBone起点を固定していたConstraintをここで救済する。
                if (TryResolveSafeParentConstraint(root.transform, info, out var parentSource, out var parentReason))
                {
                    if (parentSource.IsChildOf(t))
                    {
                        report?.Add(Severity.Warning, "CONSTRAINT_FOLLOW_CYCLE", AvatarIds.Label(root.transform, t),
                            "ParentConstraintの変換先が自身の子にあるため、循環を避けて変換を省略しました。");
                        continue;
                    }
                    mapped.Add(t);
                    if (t.parent != parentSource) result[t] = parentSource;
                    report?.Add(Severity.Info, "CONSTRAINT_PARENT_FOLLOW_RETARGETED", AvatarIds.Label(root.transform, t),
                        $"{ShortType(info.typeName)} をVRM骨階層へ変換: {t.name} → {parentSource.name} ({parentReason})。現在のワールド姿勢を相対TRSとして保持します。" );
                    continue;
                }

                if (!TryResolveArmTarget(animator, t, info.sources, out var target, out var reason) || !target || target == t)
                    continue;
                if (t.parent != target && reason == "対象骨名" && info.sources.Count > 0 &&
                    !info.sources.Any(s => s && (TryClosestHumanoidArm(animator, s, out _) || TryArmBoneByName(s.name, out _))) &&
                    ReadSingleSourceWeight(info.component) < 0.999f)
                    continue;
                if (target.IsChildOf(t))
                {
                    report?.Add(Severity.Warning, "CONSTRAINT_FOLLOW_CYCLE", AvatarIds.Label(root.transform, t),
                        "腕追従骨の変換先が自身の子にあるため、循環を避けてConstraint変換を省略しました。");
                    continue;
                }

                mapped.Add(t);
                // 既に対象Humanoidボーン直下なら階層の変更は不要。Constraint固有の補正は
                // VRMへ持ち込めないが、少なくとも親ボーンの動きには追従する。
                if (t.parent == target)
                {
                    report?.Add(Severity.Info, "CONSTRAINT_ARM_FOLLOW_ALREADY_PARENTED", AvatarIds.Label(root.transform, t),
                        $"{ShortType(info.typeName)} の対象骨 {t.name} は既に {target.name} 直下です。VRMではConstraintを省略し、既存の親子追従を使用します。" );
                    continue;
                }

                if (result.TryGetValue(t, out var existing) && existing != target)
                {
                    report?.Add(Severity.Warning, "CONSTRAINT_ARM_FOLLOW_CONFLICT", AvatarIds.Label(root.transform, t),
                        $"同じ衣装骨に複数の腕追従候補があります ({existing.name} / {target.name})。名前とSourceからより直接的な候補を使用します。" );
                    // 名前で明示的にUpper/Lower/Handを判定できる候補を優先する。
                    if (!TryArmBoneByName(t.name, out _)) continue;
                }

                result[t] = target;
                string src = info.sources.Count == 0 ? "Sourceなし" : "Source=" + string.Join(", ", info.sources.Where(x => x).Select(x => x.name));
                report?.Add(Severity.Info, "CONSTRAINT_ARM_FOLLOW_RETARGETED", AvatarIds.Label(root.transform, t),
                    $"{ShortType(info.typeName)} の腕追従をVRM骨階層へ変換: {t.name} → {target.name} ({reason}; {src})。現在のワールド姿勢を保った相対TRSで出力します。" );
            }

            // Silent failureを防ぐ。実際にスキニングへ使われている腕系Constraint骨が
            // 未変換のままなら、袖がT/Aポーズに残る可能性が高いので明示的に報告する。
            foreach (var info in infos)
            {
                var t = info.target;
                if (!t || !usedSkinBones.Contains(t) || mapped.Contains(t)) continue;
                if (!LooksLikeArmFollower(t.name, info.sources, animator)) continue;
                if (humanoidBones.Contains(t))
                {
                    report?.Add(Severity.Warning, "CONSTRAINT_HUMANOID_APPROXIMATION", AvatarIds.Label(root.transform, t),
                        "Humanoid本体の骨は既存階層で出力します。Constraint固有の回転補正は再現しないため肩・腕の姿勢を確認してください。衣装補助骨の未解決とは区別します。");
                    continue;
                }
                report?.Add(Severity.Error, "CONSTRAINT_WEIGHTED_ARM_UNRESOLVED", AvatarIds.Label(root.transform, t),
                    $"スキニングに使用中の腕追従骨 {t.name} ({ShortType(info.typeName)}) をHumanoid腕へ変換できませんでした。壊れた袖を出力しないため停止します。Source/Target設定を確認してください。" );
            }

            return result;
        }

        internal static void ReportSkinBindings(GameObject root, Dictionary<Transform, Transform> parentOverrides, AvatarReport report)
        {
            if (!root || parentOverrides == null || parentOverrides.Count == 0 || report == null) return;
            foreach (var skin in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (!skin || !skin.sharedMesh || !skin.enabled || !skin.gameObject.activeInHierarchy) continue;
                var used = UsedSkinBones(skin);
                var mapped = used.Where(b => b && parentOverrides.ContainsKey(b)).ToList();
                if (mapped.Count == 0) continue;
                report.Add(Severity.Info, "CONSTRAINT_SKIN_FOLLOW_VERIFIED", AvatarIds.Label(root.transform, skin.transform),
                    "このSkinnedMeshで使用中のConstraint腕骨をVRM階層へ変換しました: " +
                    string.Join(", ", mapped.Select(b => b.name + "→" + parentOverrides[b].name)) +
                    "。JOINTS/WEIGHTSとBindPoseは保持し、骨ノードの親だけを置換します。");
            }
        }

        /// <summary>Validate側で個々のConstraintがVRM階層変換対象かを判断する。</summary>
        internal static bool IsHandledArmConstraint(GameObject root, Component component, VrmExportOptions options,
            out Transform affected, out Transform humanoidTarget) =>
            IsHandledArmConstraint(root, component, options, null, out affected, out humanoidTarget);

        internal static bool IsHandledArmConstraint(GameObject root, Component component, VrmExportOptions options,
            HashSet<Transform> cachedUsedSkinBones, out Transform affected, out Transform humanoidTarget)
        {
            affected = null; humanoidTarget = null;
            if (!root || !component || options == null || !options.retargetConstraintFollowers || !IsConstraintComponent(component)) return false;
            var animator = root.GetComponent<Animator>();
            if (!animator || !animator.isHuman || !animator.avatar || !animator.avatar.isValid) return false;
            var info = Describe(component);
            affected = info.target;
            if (!affected || !affected.IsChildOf(root.transform)) return false;
            var usedSkinBones = cachedUsedSkinBones ?? UsedSkinBones(root);
            if (!IsSkinRelevant(affected, usedSkinBones) && !IsPhysicsRelevant(affected)) return false;
            if (TryResolveSafeParentConstraint(root.transform, info, out var parentSource, out _))
            {
                humanoidTarget = parentSource;
                return parentSource && parentSource != affected;
            }
            return TryResolveArmTarget(animator, affected, info.sources, out humanoidTarget, out _) && humanoidTarget && humanoidTarget != affected;
        }

        // 旧呼び出し互換。内部APIなのでBeta 12以降はcomponent版を使用する。
        internal static bool IsHandledArmConstraint(GameObject root, Transform t, VrmExportOptions options)
        {
            if (!t) return false;
            foreach (var c in t.GetComponents<Component>())
                if (IsHandledArmConstraint(root, c, options, out _, out _)) return true;
            return false;
        }

        internal static bool IsSupportedConstraintTypeName(string fullName)
        {
            if (string.IsNullOrEmpty(fullName)) return false;
            if (!fullName.EndsWith("Constraint", StringComparison.Ordinal)) return false;
            return fullName.StartsWith(UnityConstraintNamespace, StringComparison.Ordinal) ||
                   fullName.StartsWith(VrcConstraintNamespace, StringComparison.Ordinal);
        }

        private static bool IsConstraintComponent(Component c)
            => c && IsSupportedConstraintTypeName(c.GetType().FullName ?? "") &&
               ConstraintValidationPolicy.IsEffective(AvatarAnalyzer.IsEnabled(c),
                   ReadBoolMember(c, "IsActive", "constraintActive", true),
                   ReadFloatMember(c, "Weight", "weight", 1f));

        private static IEnumerable<ConstraintInfo> EnumerateConstraints(GameObject root)
        {
            foreach (var t in root.GetComponentsInChildren<Transform>(true))
                foreach (var c in t.GetComponents<Component>())
                    if (IsConstraintComponent(c))
                        yield return Describe(c);
        }

        private static ConstraintInfo Describe(Component c)
        {
            string fullName = c.GetType().FullName ?? c.GetType().Name;
            bool isVrc = fullName.StartsWith(VrcConstraintNamespace, StringComparison.Ordinal);
            var target = isVrc ? ReadTransformMember(c, "TargetTransform") : null;
            if (!target) target = c.transform;
            return new ConstraintInfo
            {
                component = c,
                target = target,
                sources = ReadSources(c),
                typeName = fullName
            };
        }

        private static List<Transform> ReadSources(Component c)
        {
            var result = new List<Transform>();
            if (c is UnityEngine.Animations.IConstraint constraint)
            {
                try
                {
                    for (int i = 0; i < constraint.sourceCount; i++)
                    {
                        var source = constraint.GetSource(i).sourceTransform;
                        if (source && !result.Contains(source)) result.Add(source);
                    }
                }
                catch { /* Preserve sources already read if a component changes during inspection. */ }
                return result;
            }

            object sources = ReadMember(c, "Sources");
            if (sources is IEnumerable enumerable)
            {
                foreach (var item in enumerable) AddSource(result, item);
            }
            else if (sources != null)
            {
                // VRCConstraintSourceKeyableListはSDK版によって列挙インターフェイスの実装が
                // 変わっても、公開APIとしてCountとindexerを持つためこちらでも読む。
                try
                {
                    var countObj = ReadMember(sources, "Count");
                    int count = countObj == null ? 0 : Convert.ToInt32(countObj);
                    var type = sources.GetType();
                    const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                    var itemProperty = type.GetProperties(flags)
                        .FirstOrDefault(x => x.GetIndexParameters().Length == 1 &&
                                             x.GetIndexParameters()[0].ParameterType == typeof(int));
                    for (int i = 0; i < count; i++)
                        if (itemProperty != null) AddSource(result, itemProperty.GetValue(sources, new object[] { i }));
                }
                catch { /* SDK差異はSource名フォールバックで吸収 */ }
            }

            // SDK constraint variants that lack IConstraint may expose their sources only
            // through GetSourceCount/GetSource(int), so retain the reflection fallback.
            if (result.Count == 0)
            {
                try
                {
                    var type = c.GetType();
                    var countMethod = type.GetMethod("GetSourceCount", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    var getMethod = type.GetMethod("GetSource", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    if (countMethod != null && getMethod != null)
                    {
                        int count = Convert.ToInt32(countMethod.Invoke(c, null));
                        for (int i = 0; i < count; i++)
                        {
                            var item = getMethod.Invoke(c, new object[] { i });
                            var source = ReadTransformMember(item, "sourceTransform") ?? ReadTransformMember(item, "SourceTransform");
                            if (source && !result.Contains(source)) result.Add(source);
                        }
                    }
                }
                catch { /* 診断補助なのでSDK差異では失敗させない */ }
            }
            return result;
        }


        private static void AddSource(List<Transform> result, object item)
        {
            if (item == null) return;
            var source = ReadTransformMember(item, "SourceTransform") ??
                         ReadTransformMember(item, "sourceTransform") ??
                         ReadTransformMember(item, "source");
            if (source && !result.Contains(source)) result.Add(source);
        }

        private static object ReadMember(object obj, string name)
        {
            if (obj == null) return null;
            var type = obj.GetType();
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            try
            {
                var p = type.GetProperty(name, flags);
                if (p != null && p.GetIndexParameters().Length == 0) return p.GetValue(obj, null);
                var f = type.GetField(name, flags);
                if (f != null) return f.GetValue(obj);
            }
            catch { }
            return null;
        }

        private static Transform ReadTransformMember(object obj, string name)
        {
            var value = ReadMember(obj, name);
            if (value is Transform t) return t;
            if (value is GameObject go) return go.transform;
            return null;
        }

        internal static HashSet<Transform> CollectUsedSkinBones(GameObject root) => UsedSkinBones(root);

        private static HashSet<Transform> UsedSkinBones(GameObject root)
        {
            var result = new HashSet<Transform>();
            foreach (var skin in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                AccumulateUsedSkinBones(skin, result);
            return result;
        }

        private static HashSet<Transform> UsedSkinBones(SkinnedMeshRenderer skin)
        {
            var result = new HashSet<Transform>();
            AccumulateUsedSkinBones(skin, result);
            return result;
        }

        private static void AccumulateUsedSkinBones(SkinnedMeshRenderer skin, HashSet<Transform> result)
        {
            if (!skin || !skin.sharedMesh || !skin.sharedMesh.isReadable) return;
            var bones = skin.bones;
            if (bones == null || bones.Length == 0) return;
            var used = new bool[bones.Length];
            var weights = skin.sharedMesh.boneWeights;
            for (int i = 0; i < weights.Length; i++)
            {
                var w = weights[i];
                if (w.weight0 > 0f && (uint)w.boneIndex0 < (uint)used.Length) used[w.boneIndex0] = true;
                if (w.weight1 > 0f && (uint)w.boneIndex1 < (uint)used.Length) used[w.boneIndex1] = true;
                if (w.weight2 > 0f && (uint)w.boneIndex2 < (uint)used.Length) used[w.boneIndex2] = true;
                if (w.weight3 > 0f && (uint)w.boneIndex3 < (uint)used.Length) used[w.boneIndex3] = true;
            }
            for (int i = 0; i < bones.Length; i++)
                if (used[i] && bones[i]) result.Add(bones[i]);
        }

        private static bool IsSkinRelevant(Transform t, HashSet<Transform> usedSkinBones)
        {
            if (!t || usedSkinBones == null || usedSkinBones.Count == 0) return false;
            if (usedSkinBones.Contains(t)) return true;
            return usedSkinBones.Any(b => b && b.IsChildOf(t));
        }

        private static bool IsPhysicsRelevant(Transform t)
        {
            if (!t) return false;
            foreach (var c in t.GetComponentsInChildren<Component>(true))
            {
                if (!c) continue;
                string full = c.GetType().FullName ?? "";
                if (c.GetType().Name == "VRCPhysBone" || full == PhysicsSource.PortableBone) return true;
            }
            return false;
        }

        private static bool TryResolveSafeParentConstraint(Transform avatarRoot, ConstraintInfo info,
            out Transform source, out string reason)
        {
            source = null; reason = null;
            if (info == null || !info.component || string.IsNullOrEmpty(info.typeName) ||
                !info.typeName.EndsWith("ParentConstraint", StringComparison.Ordinal) || info.sources.Count != 1) return false;
            source = info.sources[0];
            if (!source || !(source == avatarRoot || source.IsChildOf(avatarRoot))) return false;

            // FreezeToWorldや部分ウェイトは単純な親子関係では再現できないため安全側で除外する。
            if (ReadBoolMember(info.component, "FreezeToWorld", "freezeToWorld", false)) return false;
            if (!ReadBoolMember(info.component, "IsActive", "constraintActive", true)) return false;
            float weight = ReadFloatMember(info.component, "Weight", "weight", 1f);
            float sourceWeight = ReadSingleSourceWeight(info.component);
            if (weight < 0.999f || sourceWeight < 0.999f) return false;
            if (HasFrozenAxes(info.component)) return false;
            reason = $"単一Source / Weight {weight:F3} / SourceWeight {sourceWeight:F3}";
            return true;
        }

        private static float ReadSingleSourceWeight(Component c)
        {
            if (c is UnityEngine.Animations.IConstraint constraint)
            {
                try { return constraint.sourceCount > 0 ? constraint.GetSource(0).weight : 1f; }
                catch { return 1f; }
            }

            try
            {
                object sources = ReadMember(c, "Sources");
                object item = null;
                if (sources is IEnumerable enumerable)
                    foreach (var x in enumerable) { item = x; break; }
                if (item == null && sources != null)
                {
                    var type = sources.GetType();
                    const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                    var itemProperty = type.GetProperties(flags).FirstOrDefault(x => x.GetIndexParameters().Length == 1 && x.GetIndexParameters()[0].ParameterType == typeof(int));
                    if (itemProperty != null) item = itemProperty.GetValue(sources, new object[] { 0 });
                }
                if (item == null)
                {
                    var getMethod = c.GetType().GetMethod("GetSource", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    if (getMethod != null) item = getMethod.Invoke(c, new object[] { 0 });
                }
                if (item != null)
                {
                    object value = ReadMember(item, "Weight") ?? ReadMember(item, "weight");
                    if (value != null) return Convert.ToSingle(value);
                }
            }
            catch { }
            return 1f;
        }

        private static float ReadFloatMember(object obj, string publicName, string fallbackName, float fallback)
        {
            try
            {
                object value = ReadMember(obj, publicName) ?? ReadMember(obj, fallbackName);
                return value == null ? fallback : Convert.ToSingle(value);
            }
            catch { return fallback; }
        }

        private static bool ReadBoolMember(object obj, string publicName, string fallbackName, bool fallback)
        {
            try
            {
                object value = ReadMember(obj, publicName) ?? ReadMember(obj, fallbackName);
                return value == null ? fallback : Convert.ToBoolean(value);
            }
            catch { return fallback; }
        }

        private static bool HasFrozenAxes(Component c)
        {
            foreach (string name in new[] { "FreezePositionAxes", "freezePositionAxes", "FreezeRotationAxes", "freezeRotationAxes" })
            {
                object value = ReadMember(c, name);
                if (value == null) continue;
                try { if (Convert.ToInt32(value) != 0) return true; } catch { }
            }
            return false;
        }

        private static bool LooksLikeArmFollower(string name, List<Transform> sources, Animator animator)
        {
            if (TryArmBoneByName(name, out _)) return true;
            return sources.Any(s => s && TryClosestHumanoidArm(animator, s, out _));
        }

        private static bool TryResolveArmTarget(Animator animator, Transform affected, List<Transform> sources,
            out Transform target, out string reason)
        {
            target = null; reason = null;

            // 衣装側は CYCR_Upper_L / CYCR_Lower_R / *_Hand_* のように役割が明示されることが多い。
            // Sourceが手首の位置マーカーなどの場合でも誤ってHandへ寄せないよう、対象骨名を最優先する。
            if (TryArmBoneByName(affected.name, out var byName))
            {
                target = animator.GetBoneTransform(byName);
                if (target) { reason = "対象骨名"; return true; }
            }

            // 一般的な衣装ではConstraint SourceがHumanoid骨そのもの、またはその子のマーカー。
            foreach (var source in sources)
            {
                if (!source) continue;
                if (TryClosestHumanoidArm(animator, source, out var bone))
                {
                    target = animator.GetBoneTransform(bone);
                    if (target) { reason = "Constraint Source"; return true; }
                }
                if (TryArmBoneByName(source.name, out bone))
                {
                    target = animator.GetBoneTransform(bone);
                    if (target) { reason = "Source名"; return true; }
                }
            }
            return false;
        }

        internal static bool TryArmBoneByName(string rawName, out HumanBodyBones bone)
        {
            bone = HumanBodyBones.LastBone;
            string name = (rawName ?? "").ToLowerInvariant();
            if (!TrySide(name, out bool left)) return false;

            // Reject explicit non-arm body parts so generic tokens (e.g. twist/upper/lower)
            // never misclassify legs, torso, head, or skirt bones as arm followers.
            // Note: avoid short substrings like "ear" (matches "forearm"), "hip", or "toe".
            if (ContainsAny(name, "leg", "thigh", "calf", "shin", "knee", "foot", "ankle",
                    "pelvis", "chest", "spine", "neck", "head", "skirt", "tail", "hair",
                    "脚", "足", "太もも", "膝", "腰", "胸", "頭", "スカート", "髪"))
                return false;

            if (ContainsAny(name, "hand", "wrist", "手"))
                bone = left ? HumanBodyBones.LeftHand : HumanBodyBones.RightHand;
            else if (ContainsAny(name, "lowerarm", "lower_arm", "lower-arm", "arm_lower", "arm-lower",
                         "forearm", "fore_arm", "fore-arm", "elbow", "前腕"))
                bone = left ? HumanBodyBones.LeftLowerArm : HumanBodyBones.RightLowerArm;
            else if (ContainsAny(name, "upperarm", "upper_arm", "upper-arm", "arm_upper", "arm-upper", "上腕"))
                bone = left ? HumanBodyBones.LeftUpperArm : HumanBodyBones.RightUpperArm;
            else if (ContainsAny(name, "shoulder", "肩"))
                bone = left ? HumanBodyBones.LeftShoulder : HumanBodyBones.RightShoulder;
            else if (name.Contains("arm_b") || name.Contains("arm-b") || name.Contains("armbl") || name.Contains("armbr"))
                bone = left ? HumanBodyBones.LeftUpperArm : HumanBodyBones.RightUpperArm;
            else if (name.Contains("twist") && name.Contains("arm") && name.Contains("upper"))
                bone = left ? HumanBodyBones.LeftUpperArm : HumanBodyBones.RightUpperArm;
            else if (name.Contains("twist") && ((name.Contains("arm") && name.Contains("lower")) || name.Contains("fore")))
                bone = left ? HumanBodyBones.LeftLowerArm : HumanBodyBones.RightLowerArm;
            else
                return false;
            return true;
        }

        private static bool TryClosestHumanoidArm(Animator animator, Transform source, out HumanBodyBones bone)
        {
            bone = HumanBodyBones.LastBone;
            var candidates = new[]
            {
                HumanBodyBones.LeftShoulder, HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand,
                HumanBodyBones.RightShoulder, HumanBodyBones.RightUpperArm, HumanBodyBones.RightLowerArm, HumanBodyBones.RightHand
            };
            int best = int.MaxValue;
            foreach (var candidate in candidates)
            {
                var human = animator.GetBoneTransform(candidate);
                if (!human) continue;
                int distance = AncestorDistance(source, human);
                if (distance < best)
                {
                    best = distance;
                    bone = candidate;
                }
            }
            return bone != HumanBodyBones.LastBone;
        }

        private static int AncestorDistance(Transform child, Transform ancestor)
        {
            int d = 0;
            for (var t = child; t; t = t.parent, d++)
                if (t == ancestor) return d;
            return int.MaxValue;
        }

        private static bool ContainsAny(string value, params string[] parts) => parts.Any(value.Contains);

        // `_l` を単純な部分一致で探すと `CYCR_Lower_R` の `_lower` を Left と誤判定する。
        // GUID等を除いたうえで、左右を独立したトークン/語として判定する。
        internal static bool TrySide(string rawName, out bool left)
        {
            left = false;
            string n = (rawName ?? "").ToLowerInvariant();
            int guid = n.IndexOf('$');
            if (guid >= 0) n = n.Substring(0, guid);

            // 明示的な語を最優先。
            bool wordLeft = n.Contains("left") || n.Contains("左");
            bool wordRight = n.Contains("right") || n.Contains("右");
            if (wordLeft != wordRight) { left = wordLeft; return true; }

            // CYCR_arm_BL / CYCR_arm_BR 系。
            bool armBl = n.Contains("armbl") || n.Contains("arm_bl") || n.Contains("arm-bl");
            bool armBr = n.Contains("armbr") || n.Contains("arm_br") || n.Contains("arm-br");
            if (armBl != armBr) { left = armBl; return true; }

            char[] separators = { '_', '.', '-', ' ', '/', '\\', '(', ')', '[', ']', ':' };
            var tokens = n.Split(separators, StringSplitOptions.RemoveEmptyEntries);
            bool tokenLeft = tokens.Any(t => t == "l");
            bool tokenRight = tokens.Any(t => t == "r");
            if (tokenLeft != tokenRight) { left = tokenLeft; return true; }

            // 末尾記法のフォールバック。`lower` 自体では一致しない。
            if (n.EndsWith("_l") || n.EndsWith(".l") || n.EndsWith("-l")) { left = true; return true; }
            if (n.EndsWith("_r") || n.EndsWith(".r") || n.EndsWith("-r")) { left = false; return true; }
            return false;
        }

        private static string ShortType(string fullName)
        {
            if (string.IsNullOrEmpty(fullName)) return "Constraint";
            int i = fullName.LastIndexOf('.');
            return i >= 0 ? fullName.Substring(i + 1) : fullName;
        }

        internal static JObjectLikeTrs RelativeTrs(Transform t, Transform newParent)
        {
            var m = newParent.worldToLocalMatrix * t.localToWorldMatrix;
            var p = (Vector3)m.GetColumn(3);
            var x = (Vector3)m.GetColumn(0); var y = (Vector3)m.GetColumn(1); var z = (Vector3)m.GetColumn(2);
            var s = new Vector3(x.magnitude, y.magnitude, z.magnitude);
            if (s.x < 1e-8f || s.y < 1e-8f || s.z < 1e-8f)
                return new JObjectLikeTrs(p, Quaternion.Inverse(newParent.rotation) * t.rotation, Vector3.one);
            x /= s.x; y /= s.y; z /= s.z;
            if (Vector3.Dot(Vector3.Cross(x, y), z) < 0) { s.x = -s.x; x = -x; }
            var r = Quaternion.LookRotation(z, y);
            return new JObjectLikeTrs(p, r, s);
        }

        internal readonly struct JObjectLikeTrs
        {
            internal readonly Vector3 position, scale;
            internal readonly Quaternion rotation;
            internal JObjectLikeTrs(Vector3 p, Quaternion r, Vector3 s) { position = p; rotation = r; scale = s; }
        }
    }
}
