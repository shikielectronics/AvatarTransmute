using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace AvatarTransmute
{
    // Selection is persisted in VrmExportOptions. The source avatar is never modified;
    // outfits are applied only to the temporary copy that NDMF and VrcInitialState consume.
    [Serializable]
    public sealed class ModularAvatarOutfitSetting
    {
        public string globalObjectId = "";
        // Sibling-index path (AvatarIds) relative to the avatar root.
        public string path = "";
        public string label = "";
        public string name = "";
        public bool worn;
        public int meshCount;
        public int springCount;
        public bool isAccessory;
        public string composition = "";
    }

    [Serializable]
    public sealed class ModularAvatarOutfitPrefabSetting
    {
        public string guid = "";
        public string assetPath = "";
        public string instanceName = "";
        public bool worn = true;
    }

    [Serializable]
    public sealed class ModularAvatarOutfitFinalState
    {
        public string path = "";
        public string label = "";
        public string name = "";
        public bool worn;
    }

    internal sealed class ModularAvatarOutfitInfo
    {
        internal GameObject root;
        internal string globalObjectId = "";
        internal string path = "";
        internal string label = "";
        internal string displayName = "";
        internal bool defaultWorn;
        internal bool isAccessory;
        internal int meshCount;
        internal int springCount;
        internal bool boneMismatch;
        internal bool selectable = true;
        internal string unsafeReason = "";
        internal string composition = "";
    }

    internal static class ModularAvatarOutfits
    {
        internal const string MergeArmatureType = "ModularAvatarMergeArmature";
        internal const string OutfitRootType = "ModularAvatarOutfitRoot";
        internal const string BoneProxyType = "ModularAvatarBoneProxy";
        private const string SetupOutfitType = "nadena.dev.modular_avatar.core.editor.SetupOutfit";
        private const string SetupOutfitErrorWindowType = "nadena.dev.modular_avatar.core.editor.ESOErrorWindow";

        internal sealed class AppliedState
        {
            internal string path = "";
            internal string label = "";
            internal string name = "";
            internal bool worn;
            internal Transform targetRef;
            internal Type rendererType;
            internal Transform bakedTarget;
            internal SettingResult result;
        }

        internal sealed class SettingResult
        {
            internal bool isPrefab;
            internal string globalObjectId = "";
            internal string path = "";
            internal string label = "";
            internal string name = "";
            internal string guid = "";
            internal string assetPath = "";
            internal bool applied;
            internal string reason = "";
        }

        internal sealed class Application
        {
            internal readonly List<AppliedState> applied = new List<AppliedState>();
            internal readonly List<SettingResult> results = new List<SettingResult>();
            internal readonly AvatarReport report = new AvatarReport();
        }

        private static bool? modularAvatarInstalledOverride;
        internal static void SetModularAvatarInstalledForTests(bool? installed) => modularAvatarInstalledOverride = installed;
        internal static Func<ModularAvatarOutfitSetting, GameObject> GlobalObjectResolverForTests;
        internal static bool IsModularAvatarInstalled => modularAvatarInstalledOverride ??
            FindType("nadena.dev.modular_avatar.core.ModularAvatarMergeArmature") != null;

        internal static bool HasAnySetting(VrmExportOptions options) =>
            options != null &&
            ((options.maOutfitSelections != null && options.maOutfitSelections.Any(s => s != null)) ||
             (options.maOutfitPrefabs != null && options.maOutfitPrefabs.Any(p => p != null)));

        internal static bool HasExplicitSelection(VrmExportOptions options, ModularAvatarOutfitInfo outfit)
        {
            if (options?.maOutfitSelections == null || outfit == null) return false;
            return FindSetting(options.maOutfitSelections, outfit) != null;
        }

        internal static bool ResolveWorn(VrmExportOptions options, ModularAvatarOutfitInfo outfit)
        {
            var setting = FindSetting(options?.maOutfitSelections, outfit);
            return setting != null ? setting.worn : outfit != null && outfit.defaultWorn;
        }

        private static bool SameIdentity(ModularAvatarOutfitSetting item, ModularAvatarOutfitInfo outfit)
        {
            if (item == null || outfit == null) return false;
            bool itemHasId = !string.IsNullOrEmpty(item.globalObjectId);
            bool outfitHasId = !string.IsNullOrEmpty(outfit.globalObjectId);
            if (itemHasId && outfitHasId) return item.globalObjectId == outfit.globalObjectId;
            if (itemHasId || outfitHasId) return false;
            // Legacy settings without a GlobalObjectId may only match the exact same label and shape.
            if (string.IsNullOrEmpty(item.label) || item.label != outfit.label) return false;
            if (!string.IsNullOrEmpty(item.name) && item.name != outfit.displayName) return false;
            if (!string.IsNullOrEmpty(item.composition) && item.composition != outfit.composition) return false;
            return true;
        }

        private static ModularAvatarOutfitSetting FindSetting(List<ModularAvatarOutfitSetting> selections,
            ModularAvatarOutfitInfo outfit)
        {
            if (selections == null || outfit == null) return null;
            foreach (var item in selections)
                if (SameIdentity(item, outfit)) return item;
            return null;
        }

        internal static void SetSelection(VrmExportOptions options, ModularAvatarOutfitInfo outfit, bool worn)
        {
            if (options == null || outfit == null) return;
            options.maOutfitSelections ??= new List<ModularAvatarOutfitSetting>();
            var setting = FindSetting(options.maOutfitSelections, outfit);
            if (setting == null)
            {
                setting = new ModularAvatarOutfitSetting();
                options.maOutfitSelections.Add(setting);
            }
            setting.globalObjectId = outfit.globalObjectId ?? "";
            setting.path = outfit.path ?? "";
            setting.label = outfit.label ?? "";
            setting.name = outfit.displayName ?? "";
            setting.worn = worn;
            setting.meshCount = outfit.meshCount;
            setting.springCount = outfit.springCount;
            setting.isAccessory = outfit.isAccessory;
            setting.composition = outfit.composition ?? "";
        }

        internal static void SetPrefabWorn(VrmExportOptions options, ModularAvatarOutfitPrefabSetting prefab, bool worn)
        {
            if (prefab != null) prefab.worn = worn;
        }

        internal static void RemovePrefab(VrmExportOptions options, ModularAvatarOutfitPrefabSetting prefab)
        {
            if (options?.maOutfitPrefabs != null && prefab != null) options.maOutfitPrefabs.Remove(prefab);
        }

        internal static void RemoveSelection(VrmExportOptions options, ModularAvatarOutfitSetting setting)
        {
            if (options?.maOutfitSelections != null && setting != null) options.maOutfitSelections.Remove(setting);
        }

        internal static bool TryAddPrefab(VrmExportOptions options, GameObject asset, out string errorKey,
            out ModularAvatarOutfitPrefabSetting added)
        {
            errorKey = null;
            added = null;
            if (options == null || !asset) { errorKey = "ma_outfits_prefab_invalid"; return false; }
            if (EditorUtility.IsPersistent(asset) == false || asset.scene.IsValid())
            {
                errorKey = "ma_outfits_prefab_not_asset";
                return false;
            }
            string assetPath = AssetDatabase.GetAssetPath(asset);
            if (string.IsNullOrEmpty(assetPath) ||
                PrefabUtility.GetPrefabAssetType(asset) == PrefabAssetType.NotAPrefab ||
                !assetPath.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase))
            {
                errorKey = "ma_outfits_prefab_invalid";
                return false;
            }
            string guid = AssetDatabase.AssetPathToGUID(assetPath);
            if (string.IsNullOrEmpty(guid)) { errorKey = "ma_outfits_prefab_invalid"; return false; }
            options.maOutfitPrefabs ??= new List<ModularAvatarOutfitPrefabSetting>();
            foreach (var existing in options.maOutfitPrefabs)
            {
                if (existing == null) continue;
                if (existing.guid == guid || (!string.IsNullOrEmpty(existing.assetPath) && existing.assetPath == assetPath))
                {
                    added = existing;
                    return true;
                }
            }
            added = new ModularAvatarOutfitPrefabSetting
            {
                guid = guid,
                assetPath = assetPath,
                instanceName = asset.name,
                worn = true
            };
            options.maOutfitPrefabs.Add(added);
            return true;
        }

        internal static int CountMeshes(GameObject root)
        {
            if (!root) return 0;
            int count = 0;
            foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
                if (renderer) count++;
            return count;
        }

        internal static int CountSprings(GameObject root)
        {
            if (!root) return 0;
            int count = 0;
            foreach (var component in root.GetComponentsInChildren<Component>(true))
                if (component && component.GetType().Name == "VRCPhysBone") count++;
            return count;
        }

        internal static GameObject LoadPrefabAsset(ModularAvatarOutfitPrefabSetting setting)
        {
            if (setting == null) return null;
            string path = "";
            if (!string.IsNullOrEmpty(setting.guid)) path = AssetDatabase.GUIDToAssetPath(setting.guid);
            if (string.IsNullOrEmpty(path) && !string.IsNullOrEmpty(setting.assetPath)) path = setting.assetPath;
            if (string.IsNullOrEmpty(path)) return null;
            return AssetDatabase.LoadAssetAtPath<GameObject>(path);
        }

        internal static List<ModularAvatarOutfitInfo> Discover(GameObject avatar)
        {
            var results = new List<ModularAvatarOutfitInfo>();
            if (!avatar) return results;
            var root = avatar.transform;
            var candidates = new Dictionary<Transform, bool>(); // root -> isAccessory
            var unsafeUnits = new Dictionary<Transform, string>();
            var components = avatar.GetComponentsInChildren<Component>(true);

            var allOutfitRoots = new HashSet<Transform>();
            foreach (var component in components)
            {
                if (!component) continue;
                if (HasNamedType(component, OutfitRootType)) allOutfitRoots.Add(component.transform);
            }
            // A nested OutfitRoot belongs to the outer outfit; never report both.
            var outfitRoots = new HashSet<Transform>();
            foreach (var transform in allOutfitRoots)
            {
                if (transform == root || !transform.IsChildOf(root)) continue;
                bool nested = false;
                for (var current = transform.parent; current && current != root; current = current.parent)
                {
                    if (allOutfitRoots.Contains(current)) { nested = true; break; }
                }
                if (!nested) outfitRoots.Add(transform);
            }

            var mergeAnchors = new List<Transform>();
            foreach (var component in components)
            {
                if (!component || !HasNamedType(component, MergeArmatureType)) continue;
                if (component.transform == root || !component.transform.IsChildOf(root)) continue;
                mergeAnchors.Add(component.transform);
            }

            var boneAnchors = new List<Transform>();
            foreach (var component in components)
            {
                if (!component || !HasNamedType(component, BoneProxyType)) continue;
                var transform = component.transform;
                if (transform == root || !transform.IsChildOf(root)) continue;
                bool partOfOutfit = false;
                for (var current = transform; current && current != root; current = current.parent)
                {
                    if (allOutfitRoots.Contains(current) || HasNamedChild(current, MergeArmatureType))
                    {
                        partOfOutfit = true;
                        break;
                    }
                }
                if (partOfOutfit) continue;
                boneAnchors.Add(transform);
            }

            var anchors = new List<Transform>();
            anchors.AddRange(outfitRoots);
            anchors.AddRange(mergeAnchors);
            anchors.AddRange(boneAnchors);
            var forbidden = HumanoidBoneAncestors(root);

            foreach (var outfitRoot in outfitRoots)
            {
                if (ValidateBoundary(outfitRoot, root, outfitRoots, mergeAnchors, forbidden, out string reason))
                    candidates[outfitRoot] = false;
                else
                    unsafeUnits[outfitRoot] = reason;
            }

            foreach (var anchor in mergeAnchors)
            {
                if (IsInsideAnyOutfitRoot(anchor, outfitRoots)) continue;
                if (HasAncestorMergeAnchor(anchor, mergeAnchors)) continue;
                if (TryPrefabBoundary(anchor, root, outfitRoots, mergeAnchors, forbidden, false, out var boundary, out string reason))
                {
                    if (boundary) candidates[boundary] = false;
                    else if (!string.IsNullOrEmpty(reason)) unsafeUnits[anchor] = reason;
                    continue;
                }
                var unit = FindUnit(anchor, root, outfitRoots, anchors, mergeAnchors, forbidden,
                    out string unsafeReason, out bool unsafeUnit);
                if (unit && !unsafeUnit) candidates[unit] = false;
                else if (!string.IsNullOrEmpty(unsafeReason)) unsafeUnits[unit ? unit : anchor] = unsafeReason;
            }
            foreach (var anchor in boneAnchors)
            {
                if (IsInsideAnyOutfitRoot(anchor, outfitRoots)) continue;
                if (TryPrefabBoundary(anchor, root, outfitRoots, mergeAnchors, forbidden, true, out var boundary, out string reason))
                {
                    if (boundary && !candidates.ContainsKey(boundary)) candidates[boundary] = true;
                    else if (!string.IsNullOrEmpty(reason)) unsafeUnits[anchor] = reason;
                    continue;
                }
                var unit = FindUnit(anchor, root, outfitRoots, anchors, mergeAnchors, forbidden,
                    out string unsafeReason, out bool unsafeUnit);
                if (unit && !unsafeUnit && !candidates.ContainsKey(unit)) candidates[unit] = true;
                else if (!string.IsNullOrEmpty(unsafeReason)) unsafeUnits[unit ? unit : anchor] = unsafeReason;
            }

            foreach (var pair in candidates)
            {
                var unit = pair.Key;
                var info = BuildInfo(unit, root, pair.Value && !HasNamedComponentInTree(unit, MergeArmatureType) &&
                                  !HasNamedComponentInTree(unit, OutfitRootType));
                results.Add(info);
            }
            foreach (var pair in unsafeUnits)
            {
                var unit = pair.Key;
                var info = BuildInfo(unit, root, false);
                info.selectable = false;
                info.unsafeReason = pair.Value;
                results.Add(info);
            }
            results.Sort((a, b) => string.CompareOrdinal(HierarchyKey(a.root.transform), HierarchyKey(b.root.transform)));
            return results;
        }

        private static ModularAvatarOutfitInfo BuildInfo(Transform unit, Transform root, bool isAccessory)
        {
            var info = new ModularAvatarOutfitInfo
            {
                root = unit.gameObject,
                displayName = unit.name,
                isAccessory = isAccessory,
                defaultWorn = unit.gameObject.activeInHierarchy,
                path = AvatarIds.Of(root, unit),
                label = AnimationUtility.CalculateTransformPath(unit, root),
                globalObjectId = GlobalIdOf(unit.gameObject)
            };
            info.meshCount = CountMeshes(unit.gameObject);
            info.springCount = CountSprings(unit.gameObject);
            info.boneMismatch = BoneMismatch(unit, root);
            info.composition = Composition(unit, info.meshCount, info.springCount, info.isAccessory);
            return info;
        }

        private static string Composition(Transform unit, int meshCount, int springCount, bool isAccessory)
        {
            var counts = new SortedDictionary<string, int>(StringComparer.Ordinal);
            foreach (var component in unit.GetComponentsInChildren<Component>(true))
            {
                if (!component) continue;
                var type = component.GetType().FullName ?? component.GetType().Name;
                counts.TryGetValue(type, out int count);
                counts[type] = count + 1;
            }
            var builder = new StringBuilder();
            builder.Append(isAccessory ? '1' : '0').Append('|').Append(meshCount).Append('|').Append(springCount);
            foreach (var pair in counts) builder.Append('|').Append(pair.Key).Append(':').Append(pair.Value);
            return builder.ToString();
        }

        private static bool IsInsideAnyOutfitRoot(Transform transform, HashSet<Transform> outfitRoots)
        {
            for (var current = transform; current; current = current.parent)
                if (outfitRoots.Contains(current)) return true;
            return false;
        }

        private static bool HasAncestorMergeAnchor(Transform transform, List<Transform> mergeAnchors)
        {
            for (var current = transform.parent; current; current = current.parent)
                if (mergeAnchors.Contains(current)) return true;
            return false;
        }

        private static Transform NearestPrefabRoot(Transform transform)
        {
            if (!transform) return null;
            var root = PrefabUtility.GetNearestPrefabInstanceRoot(transform.gameObject);
            return root ? root.transform : null;
        }

        private static int CountIndependentOutfitGroups(Transform container, HashSet<Transform> outfitRoots,
            List<Transform> mergeAnchors, bool containerOwnsMerges)
        {
            var groups = new HashSet<Transform>();
            foreach (var outfitRoot in outfitRoots)
            {
                if (!outfitRoot || outfitRoot == container || !outfitRoot.IsChildOf(container)) continue;
                bool nested = false;
                for (var current = outfitRoot.parent; current && current != container; current = current.parent)
                    if (outfitRoots.Contains(current)) { nested = true; break; }
                if (!nested) groups.Add(outfitRoot);
            }
            foreach (var anchor in mergeAnchors)
            {
                if (!anchor || !anchor.IsChildOf(container) && anchor != container) continue;
                if (anchor == container)
                {
                    if (containerOwnsMerges) groups.Add(container);
                    continue;
                }
                if (IsInsideAnyOutfitRoot(anchor, outfitRoots)) continue;
                bool nestedMerge = false;
                for (var current = anchor.parent; current && current != container; current = current.parent)
                    if (mergeAnchors.Contains(current)) { nestedMerge = true; break; }
                if (nestedMerge) continue;
                Transform key = anchor;
                var nearestPrefab = NearestPrefabRoot(anchor);
                if (nearestPrefab && nearestPrefab != container && nearestPrefab.IsChildOf(container))
                    key = nearestPrefab;
                else if (containerOwnsMerges)
                    key = container;
                groups.Add(key);
            }
            return groups.Count;
        }

        // Returns true when a prefab instance boundary exists and was evaluated (boundary set when valid,
        // reason set when rejected). Returns false when the anchor is not inside a nested prefab instance.
        private static bool TryPrefabBoundary(Transform anchor, Transform avatarRoot, HashSet<Transform> outfitRoots,
            List<Transform> mergeAnchors, HashSet<Transform> forbidden, bool isAccessoryAnchor,
            out Transform boundary, out string reason)
        {
            boundary = null;
            reason = "";
            var instanceRoot = NearestPrefabRoot(anchor);
            if (!instanceRoot) return false;
            boundary = instanceRoot;
            if (!boundary || boundary == avatarRoot || !boundary.IsChildOf(avatarRoot))
            {
                boundary = null;
                return false;
            }
            if (!ValidateBoundary(boundary, avatarRoot, outfitRoots, mergeAnchors, forbidden, out reason))
            {
                boundary = null;
                return true;
            }
            if (isAccessoryAnchor && !HasNamedComponentInTree(boundary, MergeArmatureType)) return true;
            return true;
        }

        private enum SkinOwnership { Unknown, Own, Foreign }

        private static SkinOwnership ClassifySkin(SkinnedMeshRenderer skin, Transform scope)
        {
            if (!skin) return SkinOwnership.Unknown;
            bool hasBone = false;
            bool own = false;
            void Check(Transform bone)
            {
                if (!bone) return;
                hasBone = true;
                if (scope && (bone == scope || bone.IsChildOf(scope))) own = true;
            }
            if (skin.bones != null)
                foreach (var bone in skin.bones) Check(bone);
            Check(skin.rootBone);
            if (!hasBone) return SkinOwnership.Unknown;
            return own ? SkinOwnership.Own : SkinOwnership.Foreign;
        }

        private static bool ValidateBoundary(Transform boundary, Transform avatarRoot, HashSet<Transform> outfitRoots,
            List<Transform> mergeAnchors, HashSet<Transform> forbidden, out string reason)
        {
            reason = "";
            if (!boundary || boundary == avatarRoot || !boundary.IsChildOf(avatarRoot))
            {
                reason = "衣装の範囲がアバターの外にあります。";
                return false;
            }
            if (CountIndependentOutfitGroups(boundary, outfitRoots, mergeAnchors, true) > 1)
            {
                reason = "複数の独立した衣装を含むため、単位にできません。";
                return false;
            }
            foreach (var transform in boundary.GetComponentsInChildren<Transform>(true))
            {
                if (forbidden.Contains(transform))
                {
                    reason = "Humanoid の骨または祖先を衣装の範囲に含んでいます。";
                    return false;
                }
            }
            foreach (var skin in boundary.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (ClassifySkin(skin, boundary) != SkinOwnership.Foreign) continue;
                reason = "範囲の外の素体の骨だけを参照する SkinnedMeshRenderer を含んでいます。";
                return false;
            }
            return true;
        }

        private static bool ValidateAnchorScope(Transform start, Transform avatarRoot, HashSet<Transform> outfitRoots,
            List<Transform> mergeAnchors, HashSet<Transform> forbidden, out string reason)
        {
            reason = "";
            if (!start || start == avatarRoot || !start.IsChildOf(avatarRoot)) return false;
            if (forbidden.Contains(start))
            {
                reason = "Humanoid の骨または祖先を衣装の範囲に含んでいます。";
                return false;
            }
            foreach (var transform in start.GetComponentsInChildren<Transform>(true))
            {
                if (forbidden.Contains(transform))
                {
                    reason = "Humanoid の骨または祖先を衣装の範囲に含んでいます。";
                    return false;
                }
            }
            foreach (var outfitRoot in outfitRoots)
            {
                if (!outfitRoot || outfitRoot == start) continue;
                if (outfitRoot.IsChildOf(start))
                {
                    reason = "複数の独立した衣装を含むため、単位にできません。";
                    return false;
                }
            }
            foreach (var skin in start.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (ClassifySkin(skin, start) != SkinOwnership.Foreign) continue;
                reason = "範囲の外の素体の骨だけを参照する SkinnedMeshRenderer を含んでいます。";
                return false;
            }
            return true;
        }

        // A renderer outside the growing branch belongs to the outfit only when its bones
        // descend from the original merge armature (or bone-proxy target) being expanded.
        private static bool ReferencesBoneUnder(SkinnedMeshRenderer skin, Transform scope)
        {
            if (!skin || !scope) return false;
            if (skin.bones != null)
                foreach (var bone in skin.bones)
                    if (bone && (bone == scope || bone.IsChildOf(scope))) return true;
            var rootBone = skin.rootBone;
            return rootBone && (rootBone == scope || rootBone.IsChildOf(scope));
        }

        private static Transform FindUnit(Transform start, Transform avatarRoot, HashSet<Transform> outfitRoots,
            List<Transform> anchors, List<Transform> mergeAnchors, HashSet<Transform> forbidden,
            out string unsafeReason, out bool unsafeUnit)
        {
            unsafeReason = "";
            unsafeUnit = false;
            if (!start || start == avatarRoot || !start.IsChildOf(avatarRoot)) return null;
            if (forbidden.Contains(start)) return null;
            if (!ValidateAnchorScope(start, avatarRoot, outfitRoots, mergeAnchors, forbidden, out unsafeReason))
            {
                unsafeUnit = true;
                return start;
            }

            var unit = start;
            bool ambiguous = false;
            while (unit.parent && unit.parent != avatarRoot)
            {
                var parent = unit.parent;
                if (!CanUseAsUnit(parent, unit, avatarRoot, anchors, forbidden, start,
                        out bool parentAmbiguous, out string parentReason))
                {
                    if (parentAmbiguous && !ambiguous)
                    {
                        ambiguous = true;
                        unsafeReason = parentReason;
                    }
                    break;
                }
                unit = parent;
            }
            if (!ambiguous)
            {
                foreach (var skin in avatarRoot.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                {
                    if (!skin || !ReferencesBoneUnder(skin, start)) continue;
                    if (skin.transform == unit || skin.transform.IsChildOf(unit)) continue;
                    ambiguous = true;
                    unsafeReason = "衣装に属するメッシュが選択範囲の外にあります。";
                    break;
                }
            }
            if (ambiguous)
            {
                unsafeUnit = true;
                return unit;
            }
            unsafeReason = "";
            return unit;
        }

        private static bool CanUseAsUnit(Transform candidate, Transform branchChild, Transform avatarRoot,
            List<Transform> anchors, HashSet<Transform> forbidden, Transform boneScope,
            out bool ambiguous, out string reason)
        {
            ambiguous = false;
            reason = "";
            if (!candidate || candidate == avatarRoot) return false;
            if (forbidden.Contains(candidate)) return false;
            if (candidate.GetComponent<Renderer>() != null) return false;
            foreach (var transform in candidate.GetComponentsInChildren<Transform>(true))
            {
                if (transform == branchChild || transform.IsChildOf(branchChild)) continue;
                if (forbidden.Contains(transform)) return false;
            }
            foreach (var anchor in anchors)
            {
                if (!anchor || anchor == candidate || anchor == branchChild) continue;
                if (!anchor.IsChildOf(candidate)) continue;
                var branch = anchor;
                while (branch.parent && branch.parent != candidate) branch = branch.parent;
                if (branch != branchChild) return false;
            }
            bool blocked = false;
            foreach (var renderer in candidate.GetComponentsInChildren<Renderer>(true))
            {
                if (!renderer || renderer.transform == branchChild || renderer.transform.IsChildOf(branchChild)) continue;
                if (renderer is SkinnedMeshRenderer skinned && ReferencesBoneUnder(skinned, boneScope)) continue;
                blocked = true;
                if (!(renderer is SkinnedMeshRenderer))
                {
                    ambiguous = true;
                    reason = "衣装に属するか判定できない Renderer を含む親には単位を広げられません。";
                }
            }
            return !blocked;
        }

        private static HashSet<Transform> HumanoidBoneAncestors(Transform root)
        {
            var result = new HashSet<Transform>();
            if (!root) return result;
            foreach (var animator in root.GetComponentsInChildren<Animator>(true))
            {
                if (!animator || !animator.isHuman || !animator.avatar || !animator.avatar.isValid ||
                    !animator.avatar.isHuman) continue;
                for (int i = 0; i < (int)HumanBodyBones.LastBone; i++)
                {
                    var bone = animator.GetBoneTransform((HumanBodyBones)i);
                    if (!bone) continue;
                    for (var current = bone; current; current = current.parent)
                    {
                        if (current != root && !current.IsChildOf(root)) break;
                        result.Add(current);
                        if (current == root) break;
                    }
                }
            }
            return result;
        }

        private static bool HasNamedChild(Transform transform, string typeName)
        {
            foreach (var component in transform.GetComponents<Component>())
                if (component && HasNamedType(component, typeName)) return true;
            return false;
        }

        private static bool HasNamedComponentInTree(Transform root, string typeName)
        {
            foreach (var component in root.GetComponentsInChildren<Component>(true))
                if (component && HasNamedType(component, typeName)) return true;
            return false;
        }

        internal static bool HasNamedType(Component component, string typeName)
        {
            if (!component) return false;
            for (var type = component.GetType(); type != null && type != typeof(object); type = type.BaseType)
                if (type.Name == typeName) return true;
            return false;
        }

        internal static bool BoneMismatch(Transform outfitRoot, Transform avatarRoot)
        {
            if (!outfitRoot || !avatarRoot) return false;
            foreach (var component in outfitRoot.GetComponentsInChildren<Component>(true))
            {
                if (!component || !HasNamedType(component, MergeArmatureType)) continue;
                if (!TryReadMergeTarget(component, out var target)) continue;
                if (!target || !target.transform.IsChildOf(avatarRoot)) return true;
            }
            return false;
        }

        private static bool TryReadMergeTarget(Component component, out GameObject target)
        {
            target = null;
            if (!component) return false;
            try
            {
                var property = component.GetType().GetProperty("mergeTargetObject",
                    BindingFlags.Instance | BindingFlags.Public);
                if (property != null)
                {
                    target = property.GetValue(component) as GameObject;
                    return true;
                }
                var field = component.GetType().GetField("mergeTarget",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (field == null) return false;
                var reference = field.GetValue(component);
                var get = reference?.GetType().GetMethod("Get",
                    BindingFlags.Instance | BindingFlags.Public);
                if (get == null) return false;
                target = get.Invoke(reference, new object[] { component }) as GameObject;
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        internal static string GlobalIdOf(UnityEngine.Object target)
        {
            if (!target) return "";
            try { return GlobalObjectId.GetGlobalObjectIdSlow(target).ToString(); }
            catch (Exception) { return ""; }
        }

        private static string HierarchyKey(Transform transform)
        {
            var parts = new List<string>();
            for (var current = transform; current; current = current.parent)
                parts.Add(current.GetSiblingIndex().ToString("D5"));
            parts.Reverse();
            return string.Join("/", parts);
        }

        internal static bool TryResolveInAvatar(GameObject avatar, ModularAvatarOutfitSetting setting,
            out Transform root, out bool moved, out bool foundByGlobalId)
        {
            root = null;
            moved = false;
            foundByGlobalId = false;
            if (!avatar || setting == null) return false;
            GameObject targetObject = null;
            if (!string.IsNullOrEmpty(setting.globalObjectId))
            {
                if (GlobalObjectResolverForTests != null)
                    targetObject = GlobalObjectResolverForTests(setting);
                else if (GlobalObjectId.TryParse(setting.globalObjectId, out var globalId))
                    targetObject = GlobalObjectId.GlobalObjectIdentifierToObjectSlow(globalId) as GameObject;
            }
            if (targetObject && targetObject != avatar && targetObject.transform.IsChildOf(avatar.transform))
            {
                var current = Discover(avatar).FirstOrDefault(info => info != null && info.root == targetObject);
                if (current == null) return false;
                root = targetObject.transform;
                foundByGlobalId = true;
                moved = (!string.IsNullOrEmpty(setting.path) &&
                         setting.path != AvatarIds.Of(avatar.transform, root)) ||
                        (!string.IsNullOrEmpty(setting.label) &&
                         setting.label != AnimationUtility.CalculateTransformPath(root, avatar.transform));
                return true;
            }
            if (targetObject && targetObject != avatar) return false;
            // A lost GlobalObjectId may only fall back to one uniquely matching discovered outfit with
            // the same hierarchy label and composition. Sibling index paths are never trusted alone.
            if (string.IsNullOrEmpty(setting.label)) return false;
            var matches = new List<ModularAvatarOutfitInfo>();
            foreach (var info in Discover(avatar))
            {
                if (info == null || !info.selectable || info.root == avatar) continue;
                if (info.label != setting.label) continue;
                if (!string.IsNullOrEmpty(setting.name) && info.displayName != setting.name) continue;
                if (!string.IsNullOrEmpty(setting.composition) && info.composition != setting.composition) continue;
                if (setting.meshCount > 0 && info.meshCount != setting.meshCount) continue;
                if (setting.springCount > 0 && info.springCount != setting.springCount) continue;
                if (setting.isAccessory != info.isAccessory) continue;
                matches.Add(info);
            }
            if (matches.Count != 1) return false;
            root = matches[0].root.transform;
            moved = (!string.IsNullOrEmpty(setting.path) &&
                     setting.path != AvatarIds.Of(avatar.transform, root)) ||
                    (!string.IsNullOrEmpty(setting.label) &&
                     setting.label != AnimationUtility.CalculateTransformPath(root, avatar.transform));
            return true;
        }

        internal static string UnsafeReasonFor(GameObject avatar, Transform target)
        {
            if (!avatar || !target) return "";
            foreach (var info in Discover(avatar))
                if (info != null && info.root && info.root.transform == target && !info.selectable)
                    return info.unsafeReason ?? "";
            return "";
        }

        private static bool MatchesIdentity(Transform avatarRoot, Transform candidate, string label, string name)
        {
            if (!string.IsNullOrEmpty(label) &&
                AnimationUtility.CalculateTransformPath(candidate, avatarRoot) != label) return false;
            if (!string.IsNullOrEmpty(name) && candidate.name != name) return false;
            return true;
        }

        internal static Transform ResolveSamePositionInCopy(GameObject copy, GameObject source, Transform sourceTarget)
        {
            if (!copy || !source || !sourceTarget) return null;
            if (sourceTarget == source.transform) return copy.transform;
            if (!sourceTarget.IsChildOf(source.transform)) return null;
            string label = AnimationUtility.CalculateTransformPath(sourceTarget, source.transform);
            string path = AvatarIds.Of(source.transform, sourceTarget);
            var candidate = AvatarIds.Resolve(copy.transform, path);
            if (candidate && candidate != copy.transform &&
                AnimationUtility.CalculateTransformPath(candidate, copy.transform) == label &&
                candidate.name == sourceTarget.name)
                return candidate;
            var byLabel = ResolveLabel(copy.transform, label);
            if (byLabel && byLabel.name == sourceTarget.name) return byLabel;
            return null;
        }

        private static Transform ResolveLabel(Transform avatarRoot, string label)
        {
            var current = avatarRoot;
            foreach (var part in label.Split('/'))
            {
                if (string.IsNullOrEmpty(part)) return null;
                Transform next = null;
                for (int i = 0; i < current.childCount; i++)
                {
                    var child = current.GetChild(i);
                    if (child.name != part) continue;
                    if (next) { next = null; break; }
                    next = child;
                }
                if (!next) return null;
                current = next;
            }
            return current == avatarRoot ? null : current;
        }

        internal static void ValidateSettings(GameObject avatar, VrmExportOptions options, AvatarReport report)
        {
            if (!avatar || options == null || report == null) return;
            if (options.maOutfitSelections != null)
            {
                foreach (var setting in options.maOutfitSelections)
                {
                    if (setting == null) continue;
                    if (!TryResolveInAvatar(avatar, setting, out var root, out bool moved, out _))
                    {
                        report.Add(Severity.Warning, "OUTFIT_NOT_FOUND", setting.label ?? setting.name ?? "",
                            $"指定された MA 衣装「{DisplayName(setting)}」がこのアバターに見つかりません（削除または別アバターの可能性があります）。");
                        continue;
                    }
                    string unsafeReason = UnsafeReasonFor(avatar, root);
                    if (!string.IsNullOrEmpty(unsafeReason))
                    {
                        report.Add(Severity.Warning, "OUTFIT_UNSAFE_UNIT", setting.label ?? root.name,
                            $"MA 衣装「{DisplayName(setting)}」は安全な着脱範囲を決められません: {unsafeReason}");
                        continue;
                    }
                    if (moved)
                    {
                        string currentLabel = AnimationUtility.CalculateTransformPath(root, avatar.transform);
                        report.Add(Severity.Info, "OUTFIT_MOVED", currentLabel,
                            $"指定された MA 衣装「{DisplayName(setting)}」は移動していますが、現在の位置（{currentLabel}）で見つかりました。");
                    }
                    if (BoneMismatch(root, avatar.transform))
                    {
                        report.Add(Severity.Warning, "OUTFIT_BONE_MISMATCH", setting.label ?? root.name,
                            $"MA 衣装「{root.name}」の骨格がこのアバターと合いません（MergeArmature の対象を解決できません）。");
                    }
                }
            }
            if (options.maOutfitPrefabs != null)
            {
                foreach (var prefab in options.maOutfitPrefabs)
                {
                    if (prefab == null) continue;
                    var asset = LoadPrefabAsset(prefab);
                    if (!asset || PrefabUtility.GetPrefabAssetType(asset) == PrefabAssetType.NotAPrefab)
                    {
                        report.Add(Severity.Warning, "OUTFIT_PREFAB_MISSING", prefab.assetPath ?? prefab.guid ?? "",
                            $"追加した MA 衣装 Prefab「{prefab.instanceName}」が見つかりません（アセットが削除または移動された可能性があります）。");
                    }
                }
            }
        }

        private static string DisplayName(ModularAvatarOutfitSetting setting) =>
            !string.IsNullOrEmpty(setting.name) ? setting.name :
            !string.IsNullOrEmpty(setting.label) ? setting.label : setting.path;

        // Apply worn/unworn choices before NDMF. Hidden siblings on the path stay hidden.
        internal static void ApplyOutfitDisplayStates(GameObject root, IList<(Transform target, bool worn)> choices)
        {
            if (!root || choices == null || choices.Count == 0) return;
            var all = root.GetComponentsInChildren<Transform>(true);
            var wasActiveInHierarchy = new Dictionary<Transform, bool>(all.Length);
            var rendererVisibleBefore = new Dictionary<Renderer, bool>();
            foreach (var transform in all)
            {
                if (!transform) continue;
                wasActiveInHierarchy[transform] = transform.gameObject.activeInHierarchy;
                foreach (var renderer in transform.GetComponents<Renderer>())
                    if (renderer) rendererVisibleBefore[renderer] = renderer.enabled && transform.gameObject.activeInHierarchy;
            }
            foreach (var choice in choices)
                if (choice.target && !choice.worn && choice.target.gameObject.activeSelf)
                    choice.target.gameObject.SetActive(false);
            var enabledAncestors = new List<Transform>();
            foreach (var choice in choices)
            {
                if (!choice.target || !choice.worn) continue;
                for (var current = choice.target; current && current != root.transform.parent; current = current.parent)
                {
                    if (!current.gameObject.activeSelf)
                    {
                        current.gameObject.SetActive(true);
                        if (current != choice.target)
                        {
                            enabledAncestors.Add(current);
                            foreach (var renderer in current.GetComponents<Renderer>())
                                if (renderer && (!rendererVisibleBefore.TryGetValue(renderer, out bool visible) || !visible))
                                    renderer.enabled = false;
                        }
                    }
                    if (current == root.transform) break;
                }
            }
            HideNewlyVisibleUnspecified(enabledAncestors, AllowedTransforms(root, choices),
                wasActiveInHierarchy, root.transform);
        }

        private static HashSet<Transform> AllowedTransforms(GameObject root, IList<(Transform target, bool worn)> choices)
        {
            var allowed = new HashSet<Transform>();
            foreach (var choice in choices)
            {
                if (!choice.target || !choice.worn) continue;
                for (var current = choice.target; current && current != root.transform.parent; current = current.parent)
                {
                    allowed.Add(current);
                    if (current == root.transform) break;
                }
                foreach (var descendant in choice.target.GetComponentsInChildren<Transform>(true))
                    if (descendant) allowed.Add(descendant);
            }
            return allowed;
        }

        private static void HideNewlyVisibleUnspecified(IList<Transform> enabledAncestors,
            HashSet<Transform> allowed, Dictionary<Transform, bool> activeInHierarchyBefore, Transform root)
        {
            if (enabledAncestors == null || enabledAncestors.Count == 0) return;
            var visited = new HashSet<Transform>();
            foreach (var ancestor in enabledAncestors)
            {
                if (!ancestor || !visited.Add(ancestor)) continue;
                var descendants = ancestor.GetComponentsInChildren<Transform>(true)
                    .Where(t => t && t != ancestor && t != root)
                    .OrderBy(Depth).ToArray();
                foreach (var transform in descendants)
                {
                    if (!transform || allowed.Contains(transform)) continue;
                    if (!transform.gameObject.activeSelf) continue;
                    bool wasVisible = activeInHierarchyBefore.TryGetValue(transform, out bool was) && was;
                    if (!wasVisible && transform.gameObject.activeInHierarchy)
                        transform.gameObject.SetActive(false);
                }
            }
        }

        private static int Depth(Transform transform)
        {
            int depth = 0;
            for (var current = transform; current; current = current.parent) depth++;
            return depth;
        }

        internal sealed class PreFxRendererState
        {
            internal Renderer renderer;
            internal bool enabled;
            internal bool activeInHierarchy;
        }

        internal sealed class PreFxUnitState
        {
            internal string name = "";
            internal Transform target;
            internal bool worn;
            internal bool rootActiveSelfBefore;
            internal bool userChanged;
            internal readonly List<PreFxRendererState> outfitRenderers = new List<PreFxRendererState>();
        }

        internal sealed class PreFxDisplaySnapshot
        {
            internal readonly List<PreFxUnitState> units = new List<PreFxUnitState>();
        }

        internal static List<ModularAvatarOutfitFinalState> CaptureFinalStates(GameObject copy,
            IEnumerable<AppliedState> applied)
        {
            var states = new List<ModularAvatarOutfitFinalState>();
            if (!copy || applied == null) return states;
            var seen = new HashSet<Transform>();
            foreach (var state in applied)
            {
                if (state == null || (state.result != null && !state.result.applied)) continue;
                var target = state.bakedTarget;
                if (!target || !(target == copy.transform || target.IsChildOf(copy.transform)))
                    target = ResolveInCopyByLocation(copy.transform, state.path, state.label, state.name);
                if (!target) continue;
                if (!seen.Add(target)) continue;
                states.Add(new ModularAvatarOutfitFinalState
                {
                    path = AvatarIds.Of(copy.transform, target),
                    label = AnimationUtility.CalculateTransformPath(target, copy.transform),
                    name = target.name,
                    worn = state.worn
                });
            }
            return states;
        }

        internal static Transform ResolveInCopyByLocation(Transform avatarRoot, string path, string label, string name)
        {
            if (!avatarRoot) return null;
            if (!string.IsNullOrEmpty(path))
            {
                var byPath = AvatarIds.Resolve(avatarRoot, path);
                if (byPath && byPath != avatarRoot && MatchesIdentity(avatarRoot, byPath, label, name)) return byPath;
            }
            if (!string.IsNullOrEmpty(label))
            {
                var byLabel = ResolveLabel(avatarRoot, label);
                if (byLabel && (string.IsNullOrEmpty(name) || byLabel.name == name)) return byLabel;
            }
            return null;
        }

        private static List<(Transform target, string name, bool worn)> ResolveDisplayChoices(GameObject copy,
            GameObject source, VrmExportOptions options, IList<AppliedState> appliedOutfits)
        {
            var choices = new List<(Transform, string, bool)>();
            if (!copy) return choices;
            var indexByTarget = new Dictionary<Transform, int>();
            void Put(Transform target, string name, bool worn)
            {
                if (!target) return;
                string displayName = !string.IsNullOrEmpty(name) ? name : target.name;
                if (indexByTarget.TryGetValue(target, out int index))
                    choices[index] = (target, displayName, worn);
                else
                {
                    indexByTarget[target] = choices.Count;
                    choices.Add((target, displayName, worn));
                }
            }
            if (options?.maOutfitFinalStates != null)
            {
                foreach (var state in options.maOutfitFinalStates)
                {
                    if (state == null) continue;
                    var target = ResolveInCopyByLocation(copy.transform, state.path, state.label, state.name);
                    if (target) Put(target, state.name, state.worn);
                }
            }
            if (appliedOutfits == null)
            {
                // Only routes without a prepared NDMF application (e.g. AutoAssign APIs) reach here;
                // a choice must still match a currently discovered candidate of the source avatar.
                if (source && options?.maOutfitSelections != null)
                {
                    foreach (var setting in options.maOutfitSelections)
                    {
                        if (setting == null) continue;
                        if (!TryResolveInAvatar(source, setting, out var sourceRoot, out _, out _)) continue;
                        if (!string.IsNullOrEmpty(UnsafeReasonFor(source, sourceRoot))) continue;
                        var target = ResolveSamePositionInCopy(copy, source, sourceRoot);
                        if (target) Put(target, target.name, setting.worn);
                    }
                }
            }
            else
            {
                foreach (var state in appliedOutfits)
                {
                    if (state == null || state.result == null || !state.result.applied) continue;
                    var target = state.targetRef &&
                                 (state.targetRef == copy.transform || state.targetRef.IsChildOf(copy.transform))
                        ? state.targetRef
                        : ResolveInCopyByLocation(copy.transform, state.path, state.label, state.name);
                    if (target) Put(target, state.name, state.worn);
                }
            }
            return choices;
        }

        internal static PreFxDisplaySnapshot CapturePreFxDisplay(GameObject copy, VrmExportOptions options,
            IList<AppliedState> appliedOutfits, GameObject source = null)
        {
            if (!copy) return null;
            var choices = ResolveDisplayChoices(copy, source, options, appliedOutfits);
            if (choices.Count == 0) return null;
            var snapshot = new PreFxDisplaySnapshot();
            foreach (var choice in choices)
            {
                var target = choice.target;
                if (!target) continue;
                var unit = new PreFxUnitState
                {
                    name = choice.name ?? target.name,
                    target = target,
                    worn = choice.worn,
                    rootActiveSelfBefore = target.gameObject.activeSelf
                };
                unit.userChanged = unit.rootActiveSelfBefore != unit.worn;
                foreach (var renderer in target.GetComponentsInChildren<Renderer>(true))
                {
                    if (!renderer) continue;
                    unit.outfitRenderers.Add(new PreFxRendererState
                    {
                        renderer = renderer,
                        enabled = renderer.enabled,
                        activeInHierarchy = renderer.gameObject.activeInHierarchy
                    });
                }
                snapshot.units.Add(unit);
            }
            return snapshot.units.Count > 0 ? snapshot : null;
        }

        internal static void ApplyDisplayAfterFx(GameObject copy, AvatarReport report, PreFxDisplaySnapshot snapshot)
        {
            if (!copy || snapshot == null) return;
            var postFxActiveInHierarchy = new Dictionary<Transform, bool>();
            var postFxRendererVisible = new Dictionary<Renderer, bool>();
            foreach (var transform in copy.GetComponentsInChildren<Transform>(true))
            {
                if (!transform) continue;
                postFxActiveInHierarchy[transform] = transform.gameObject.activeInHierarchy;
                foreach (var renderer in transform.GetComponents<Renderer>())
                    if (renderer)
                        postFxRendererVisible[renderer] = renderer.enabled && transform.gameObject.activeInHierarchy;
            }
            var desired = new Dictionary<Transform, bool>();
            var choices = new List<(Transform target, bool worn)>();
            foreach (var unit in snapshot.units)
            {
                if (unit?.target == null) continue;
                bool worn = unit.userChanged ? unit.rootActiveSelfBefore : unit.worn;
                desired[unit.target] = worn;
                choices.Add((unit.target, worn));
            }
            var changed = new Dictionary<Transform, bool>();
            foreach (var unit in snapshot.units)
                if (unit?.target != null) changed[unit.target] = false;

            foreach (var unit in snapshot.units)
            {
                if (unit?.target == null || desired[unit.target]) continue;
                if (unit.target.gameObject.activeSelf)
                {
                    unit.target.gameObject.SetActive(false);
                    changed[unit.target] = true;
                }
            }
            var enabledAncestors = new List<Transform>();
            foreach (var unit in snapshot.units)
            {
                if (unit?.target == null || !desired[unit.target]) continue;
                for (var current = unit.target; current && current != copy.transform.parent; current = current.parent)
                {
                    if (!current.gameObject.activeSelf)
                    {
                        current.gameObject.SetActive(true);
                        changed[unit.target] = true;
                        if (current != unit.target)
                        {
                            enabledAncestors.Add(current);
                            foreach (var renderer in current.GetComponents<Renderer>())
                                if (renderer && (!postFxRendererVisible.TryGetValue(renderer, out bool visible) || !visible))
                                    renderer.enabled = false;
                        }
                    }
                    if (current == copy.transform) break;
                }
            }
            HideNewlyVisibleUnspecified(enabledAncestors, AllowedTransforms(copy, choices),
                postFxActiveInHierarchy, copy.transform);
            foreach (var unit in snapshot.units)
            {
                if (unit?.target == null) continue;
                bool unitChanged = changed[unit.target];
                if (desired[unit.target])
                {
                    bool visible = unit.outfitRenderers.Any(state => state.renderer &&
                        state.renderer.enabled && state.renderer.gameObject.activeInHierarchy);
                    if (!visible)
                    {
                        bool restored = false;
                        foreach (var state in unit.outfitRenderers)
                        {
                            if (!state.renderer || !state.enabled || !state.activeInHierarchy) continue;
                            state.renderer.enabled = true;
                            for (var current = state.renderer.transform; current && current != unit.target.parent;
                                 current = current.parent)
                            {
                                if (!current.gameObject.activeSelf) current.gameObject.SetActive(true);
                                if (current == unit.target) break;
                            }
                            restored = true;
                        }
                        if (restored)
                        {
                            unitChanged = true;
                            report?.Add(Severity.Info, "OUTFIT_DISPLAY_RESTORED", unit.name,
                                $"衣装「{unit.name}」は FX 適用後に見えるメッシュが無かったため、FX の前に見えていた衣装のメッシュを復元しました。");
                        }
                    }
                }
                if (unitChanged)
                    report?.Add(Severity.Info, "OUTFIT_PRIORITY_APPLIED", unit.name,
                        $"衣装「{unit.name}」の表示は MA 衣装の指定を優先し、FX の初期状態による表示の変更を上書きしました。");
            }
        }

        private sealed class PendingOutfitState
        {
            internal Transform target;
            internal bool worn;
            internal SettingResult result;
            internal bool moved;
            internal string movedName = "";
            internal bool checkBoneMismatch;
            internal string boneMismatchName = "";
        }

        internal static void ApplyToNdmfCopy(GameObject input, VrmExportOptions options, GameObject source,
            Application application)
        {
            if (!input || options == null) return;
            var report = application?.report;
            int wornCount = 0, hiddenCount = 0;
            var pending = new List<PendingOutfitState>();

            if (options.maOutfitSelections != null)
            {
                foreach (var setting in options.maOutfitSelections)
                {
                    if (setting == null) continue;
                    var result = new SettingResult
                    {
                        isPrefab = false,
                        globalObjectId = setting.globalObjectId ?? "",
                        path = setting.path ?? "",
                        label = setting.label ?? "",
                        name = setting.name ?? ""
                    };
                    application?.results.Add(result);
                    bool moved = false;
                    Transform target = null;
                    if (source)
                    {
                        if (TryResolveInAvatar(source, setting, out var sourceRoot, out moved, out _))
                        {
                            string unsafeReason = UnsafeReasonFor(source, sourceRoot);
                            if (!string.IsNullOrEmpty(unsafeReason))
                            {
                                report?.Add(Severity.Warning, "OUTFIT_UNSAFE_UNIT", setting.label ?? sourceRoot.name,
                                    $"MA 衣装「{DisplayName(setting)}」は安全な着脱範囲を決められないため適用しませんでした: {unsafeReason}");
                                result.reason = unsafeReason;
                                continue;
                            }
                            target = ResolveSamePositionInCopy(input, source, sourceRoot);
                        }
                    }
                    else
                    {
                        target = ResolveInCopyByLocation(input.transform, setting.path, setting.label, setting.name);
                    }
                    if (!target)
                    {
                        string reason = $"指定された MA 衣装「{DisplayName(setting)}」がこのアバターに見つからないため、着用状態を適用できませんでした。";
                        report?.Add(Severity.Warning, "OUTFIT_NOT_FOUND", setting.label ?? setting.name ?? "", reason);
                        result.reason = reason;
                        continue;
                    }
                    pending.Add(new PendingOutfitState
                    {
                        target = target,
                        worn = setting.worn,
                        result = result,
                        moved = moved,
                        movedName = DisplayName(setting),
                        checkBoneMismatch = true,
                        boneMismatchName = target.name
                    });
                }
            }

            if (options.maOutfitPrefabs != null)
            {
                foreach (var prefab in options.maOutfitPrefabs)
                {
                    if (prefab == null) continue;
                    var result = new SettingResult
                    {
                        isPrefab = true,
                        guid = prefab.guid ?? "",
                        assetPath = prefab.assetPath ?? "",
                        name = prefab.instanceName ?? ""
                    };
                    application?.results.Add(result);
                    var asset = LoadPrefabAsset(prefab);
                    if (!asset || PrefabUtility.GetPrefabAssetType(asset) == PrefabAssetType.NotAPrefab)
                    {
                        string reason = $"追加した MA 衣装 Prefab「{prefab.instanceName}」が見つかりません（アセットが削除または移動された可能性があります）。";
                        report?.Add(Severity.Warning, "OUTFIT_PREFAB_MISSING", prefab.assetPath ?? prefab.guid ?? "", reason);
                        result.reason = reason;
                        continue;
                    }
                    string baseName = !string.IsNullOrEmpty(prefab.instanceName) ? prefab.instanceName : asset.name;
                    string instanceName = UniqueChildName(input.transform, baseName);
                    var instance = UnityEngine.Object.Instantiate(asset, input.transform, false);
                    instance.name = instanceName;
                    bool configured = HasNamedComponentInTree(instance.transform, MergeArmatureType) ||
                                      HasNamedComponentInTree(instance.transform, OutfitRootType);
                    if (!configured)
                    {
                        if (!TrySetupOutfit(instance, out string setupError))
                        {
                            UnityEngine.Object.DestroyImmediate(instance);
                            string reason = $"追加した衣装「{baseName}」を MA 衣装として設定できませんでした: {setupError}";
                            report?.Add(Severity.Warning, "OUTFIT_SETUP_FAILED", baseName, reason);
                            result.reason = reason;
                            continue;
                        }
                        report?.Add(Severity.Info, "OUTFIT_PREFAB_SETUP", instanceName,
                            $"追加した衣装「{baseName}」に Modular Avatar の Setup Outfit を一時コピー上で適用しました。");
                    }
                    if (BoneMismatch(instance.transform, input.transform))
                    {
                        UnityEngine.Object.DestroyImmediate(instance);
                        string reason = $"追加した衣装「{baseName}」はこのアバターと骨格が合わないため着用しませんでした（MergeArmature の対象を解決できません）。";
                        report?.Add(Severity.Warning, "OUTFIT_BONE_MISMATCH", baseName, reason);
                        result.reason = reason;
                        continue;
                    }
                    pending.Add(new PendingOutfitState
                    {
                        target = instance.transform,
                        worn = prefab.worn,
                        result = result
                    });
                }
            }

            var choices = pending.Select(item => (item.target, item.worn)).ToList();
            ApplyOutfitDisplayStates(input, choices);
            foreach (var item in pending)
            {
                item.result.applied = true;
                if (item.worn) wornCount++; else hiddenCount++;
                if (item.moved)
                {
                    string currentLabel = AnimationUtility.CalculateTransformPath(item.target, input.transform);
                    report?.Add(Severity.Info, "OUTFIT_MOVED", currentLabel,
                        $"指定された MA 衣装「{item.movedName}」は移動していますが、現在の位置（{currentLabel}）で見つかりました。");
                }
                if (item.checkBoneMismatch && BoneMismatch(item.target, input.transform))
                {
                    report?.Add(Severity.Warning, "OUTFIT_BONE_MISMATCH", item.boneMismatchName,
                        $"MA 衣装「{item.boneMismatchName}」の骨格がこのアバターと合いません（MergeArmature の対象を解決できません）。");
                }
                var state = new AppliedState
                {
                    path = AvatarIds.Of(input.transform, item.target),
                    label = AnimationUtility.CalculateTransformPath(item.target, input.transform),
                    name = item.target.name,
                    worn = item.worn,
                    targetRef = item.target,
                    rendererType = NdmfTransformMap.RendererTypeOf(item.target),
                    result = item.result
                };
                application?.applied.Add(state);
            }

            if (wornCount + hiddenCount > 0)
            {
                report?.Add(Severity.Info, "OUTFIT_APPLIED", "",
                    $"MA 衣装の指定を一時コピーへ適用しました（着用 {wornCount} 件 / 非表示 {hiddenCount} 件）。");
            }
        }

        private static string UniqueChildName(Transform root, string baseName)
        {
            if (string.IsNullOrEmpty(baseName)) baseName = "Outfit";
            string candidate = baseName;
            int index = 1;
            while (root.Find(candidate) != null)
            {
                index++;
                candidate = baseName + " (" + index + ")";
            }
            return candidate;
        }

        internal static bool TrySetupOutfit(GameObject instance, out string error)
        {
            error = "";
            var setupType = FindType(SetupOutfitType);
            if (setupType == null)
            {
                error = "Modular Avatar の Setup Outfit API が見つかりません。";
                return false;
            }
            var method = setupType.GetMethod("SetupOutfitUI", BindingFlags.Public | BindingFlags.Static,
                null, new[] { typeof(GameObject) }, null);
            if (method == null)
            {
                error = "SetupOutfit.SetupOutfitUI が見つかりません。";
                return false;
            }
            var errorWindowType = FindType(SetupOutfitErrorWindowType);
            var suppressField = errorWindowType?.GetField("Suppress",
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            object previousSuppress = suppressField?.GetValue(null);
            try
            {
                if (suppressField != null && suppressField.FieldType == typeof(bool)) suppressField.SetValue(null, true);
                // Clear stale messages so a failure can be attributed to this call.
                setupType.GetField("errorHeader", BindingFlags.Static | BindingFlags.NonPublic)?.SetValue(null, "");
                setupType.GetField("errorMessageGroups", BindingFlags.Static | BindingFlags.NonPublic)?.SetValue(null, null);
                try
                {
                    method.Invoke(null, new object[] { instance });
                }
                catch (TargetInvocationException e) when (e.InnerException != null)
                {
                    error = e.InnerException.Message;
                    return false;
                }
                catch (Exception e)
                {
                    error = e.Message;
                    return false;
                }
                if (HasNamedComponentInTree(instance.transform, MergeArmatureType) ||
                    HasNamedComponentInTree(instance.transform, OutfitRootType))
                    return true;
                string header = setupType.GetField("errorHeader", BindingFlags.Static | BindingFlags.NonPublic)
                    ?.GetValue(null) as string;
                var groups = setupType.GetField("errorMessageGroups", BindingFlags.Static | BindingFlags.NonPublic)
                    ?.GetValue(null) as string[];
                var message = new StringBuilder();
                if (!string.IsNullOrWhiteSpace(header)) message.Append(header);
                if (groups != null)
                    foreach (var group in groups)
                        if (!string.IsNullOrWhiteSpace(group))
                            message.Append(message.Length > 0 ? " / " : "").Append(group);
                error = message.Length > 0 ? message.ToString() : "Setup Outfit が MA コンポーネントを追加しませんでした。";
                return false;
            }
            finally
            {
                if (suppressField != null && suppressField.FieldType == typeof(bool))
                    suppressField.SetValue(null, previousSuppress is bool value && value);
            }
        }

        private static Transform ResolveAppliedTarget(AppliedState state, GameObject baked, NdmfTransformMap transformMap)
        {
            if (state == null || !baked) return null;
            if (state.targetRef && (state.targetRef == baked.transform || state.targetRef.IsChildOf(baked.transform)))
                return state.targetRef;
            if (transformMap != null && state.targetRef)
            {
                var resolved = transformMap.ResolveFromSource(state.targetRef, baked);
                if (resolved) return resolved;
            }
            var byRules = NdmfTransformMap.ResolveByRules(baked, state.path, state.label, state.rendererType);
            if (byRules) return byRules;
            return ResolveInCopyByLocation(baked.transform, state.path, state.label, state.name);
        }

        internal static void RemapApplied(Application application, GameObject baked, NdmfTransformMap transformMap = null)
        {
            if (application == null || !baked) return;
            foreach (var state in application.applied)
            {
                var target = ResolveAppliedTarget(state, baked, transformMap);
                state.bakedTarget = target;
                if (!target) continue;
                state.path = AvatarIds.Of(baked.transform, target);
                state.label = AnimationUtility.CalculateTransformPath(target, baked.transform);
                state.name = target.name;
            }
        }

        internal static void VerifyApplied(Application application, GameObject baked, NdmfTransformMap transformMap = null)
        {
            if (application == null || !baked) return;
            foreach (var state in application.applied)
            {
                if (state == null) continue;
                var result = state.result;
                if (result == null) continue;
                var target = state.bakedTarget ? state.bakedTarget : ResolveAppliedTarget(state, baked, transformMap);
                if (target)
                {
                    state.bakedTarget = target;
                    continue;
                }
                if (!state.worn) continue;
                string label = !string.IsNullOrEmpty(state.label) ? state.label : state.name ?? "";
                string message = $"着用した衣装「{(string.IsNullOrEmpty(state.name) ? label : state.name)}」のルートはNDMF処理後のコピーに見つかりません。最適化で統合された可能性があります。見た目を確認してください。";
                result.reason = message;
                application.report?.Add(Severity.Info, "OUTFIT_FINALIZE_VERIFY", label, message);
            }
        }

        private static Type FindType(string name) => AppDomain.CurrentDomain.GetAssemblies()
            .Select(assembly => assembly.GetType(name, false)).FirstOrDefault(type => type != null);
    }
}
