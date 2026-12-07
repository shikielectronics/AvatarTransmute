using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AvatarTransmute
{
    public enum VrcToggleValueType
    {
        Bool = 0,
        Int = 1,
        Float = 2
    }

    [Serializable]
    public sealed class VrcToggleMenuChoice
    {
        public string label = "";
        public float value;
        public string controlType = "";
        public string menuPath = "";
    }

    [Serializable]
    public sealed class VrcToggleOption
    {
        public string parameterName = "";
        public string displayName = "";
        public VrcToggleValueType valueType = VrcToggleValueType.Bool;
        public float defaultValue;
        public bool isRadial;
        public string menuPath = "";
        public string source = "";
        public List<VrcToggleMenuChoice> menuChoices = new List<VrcToggleMenuChoice>();
    }

    [Serializable]
    public sealed class VrcParameterOverride
    {
        public string parameterName = "";
        public float value;
        public bool enabled = true;
    }

    /// <summary>
    /// One control of the VRChat Expression Menu tree, as read for UI display.
    /// Built by <see cref="VrcToggleCatalog.BuildMenuTree"/>; the root node has controlType "Menu".
    /// </summary>
    public sealed class VrcMenuNode
    {
        public string name = "";
        public Texture2D icon;
        public string controlType = "";
        public string parameterName = "";
        public float value;
        public List<string> subParameterNames = new List<string>();
        public List<string> labels = new List<string>();
        /// <summary>True when this SubMenu points back to a menu that is already open above it (cycle cut).</summary>
        public bool isCycleReference;
        public List<VrcMenuNode> children = new List<VrcMenuNode>();

        public bool IsSubMenu => controlType == "SubMenu";
    }

    /// <summary>
    /// Discovers VRChat EX Menu / Expression Parameters and Modular Avatar parameter/menu definitions
    /// via Unity SerializedObject reflection (zero hard dependency on VRChat SDK or Modular Avatar)
    /// and applies user-chosen EditMode parameter overrides for FX Animator evaluation.
    /// </summary>
    public static class VrcToggleCatalog
    {
        public const string FindingOverridesApplied = "VRC_TOGGLE_OVERRIDES_APPLIED";

        public const string SourceVrcExpressionParameters = "VRCExpressionParameters";
        public const string SourceVrcExpressionsMenu = "VRCExpressionsMenu";
        public const string SourceModularAvatarParameters = "ModularAvatarParameters";
        public const string SourceModularAvatarMenuItem = "ModularAvatarMenuItem";

        private const int MaxMenuDepth = 32;

        public static List<VrcToggleOption> Discover(GameObject avatar)
        {
            var results = new List<VrcToggleOption>();
            if (!avatar) return results;

            var byName = new Dictionary<string, VrcToggleOption>(StringComparer.Ordinal);
            var visitedMenus = new HashSet<UnityEngine.Object>();

            InspectVrcDescriptor(avatar, results, byName, visitedMenus);
            InspectModularAvatarParameters(avatar, results, byName);
            InspectModularAvatarMenuItems(avatar, results, byName, visitedMenus);

            return results;
        }

        /// <summary>
        /// Builds the real VRChat Expression Menu structure (VRCAvatarDescriptor.expressionsMenu) as a tree
        /// for UI display. Returns null when the avatar has no expressions menu or custom expressions are off.
        /// Cycles are cut at the SubMenu that closes them (isCycleReference) and depth is capped.
        /// </summary>
        public static VrcMenuNode BuildMenuTree(GameObject avatar)
        {
            if (!avatar) return null;

            var descriptor = avatar.GetComponents<Component>()
                .FirstOrDefault(c => c && c.GetType().Name == "VRCAvatarDescriptor");
            if (!descriptor) return null;

            using var data = new SerializedObject(descriptor);
            var customExpressions = data.FindProperty("customExpressions");
            if (customExpressions != null && !customExpressions.boolValue) return null;

            var rootMenu = data.FindProperty("expressionsMenu")?.objectReferenceValue;
            if (!rootMenu) return null;

            var root = new VrcMenuNode { name = rootMenu.name, controlType = "Menu" };
            BuildMenuChildren(rootMenu, new HashSet<UnityEngine.Object>(), 0, root.children);
            return root;
        }

        public static Dictionary<string, float> BuildOverrideMap(IEnumerable<VrcParameterOverride> overrides)
        {
            var map = new Dictionary<string, float>(StringComparer.Ordinal);
            if (overrides == null) return map;

            foreach (var item in overrides)
            {
                if (item == null || !item.enabled) continue;
                if (string.IsNullOrWhiteSpace(item.parameterName)) continue;
                if (!IsFinite(item.value)) continue;
                map[item.parameterName] = item.value;
            }

            return map;
        }

        public static int ApplyOverridesToAnimatorValues(
            Dictionary<string, float> parameterValues,
            IEnumerable<VrcParameterOverride> overrides,
            AvatarReport report,
            string targetPath = "")
        {
            if (parameterValues == null) return 0;

            var map = BuildOverrideMap(overrides);
            if (map.Count == 0) return 0;

            var details = new List<string>(map.Count);
            foreach (var pair in map.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                string afterText = FormatValue(pair.Value);
                if (parameterValues.TryGetValue(pair.Key, out float before) && IsFinite(before))
                {
                    string beforeText = FormatValue(before);
                    details.Add($"{pair.Key}: {beforeText}→{afterText}");
                }
                else
                {
                    details.Add($"{pair.Key}={afterText}");
                }

                parameterValues[pair.Key] = pair.Value;
            }

            report?.Add(
                Severity.Info,
                FindingOverridesApplied,
                targetPath ?? "",
                $"EXメニュー/パラメーターの上書きを {map.Count} 件適用しました: {string.Join(", ", details)}");

            return map.Count;
        }

        private static void InspectVrcDescriptor(
            GameObject avatar,
            List<VrcToggleOption> results,
            Dictionary<string, VrcToggleOption> byName,
            HashSet<UnityEngine.Object> visitedMenus)
        {
            var descriptor = avatar.GetComponents<Component>()
                .FirstOrDefault(c => c && c.GetType().Name == "VRCAvatarDescriptor");
            if (!descriptor) return;

            using var data = new SerializedObject(descriptor);
            var customExpressions = data.FindProperty("customExpressions");
            if (customExpressions != null && !customExpressions.boolValue) return;

            var paramsAsset = data.FindProperty("expressionParameters")?.objectReferenceValue;
            if (paramsAsset)
                InspectVrcExpressionParameters(paramsAsset, results, byName);

            var rootMenu = data.FindProperty("expressionsMenu")?.objectReferenceValue;
            if (rootMenu)
                TraverseVrcMenu(rootMenu, visitedMenus, "", 0, results, byName);
        }

        internal static void InspectVrcExpressionParameters(
            UnityEngine.Object paramsAsset,
            List<VrcToggleOption> results,
            Dictionary<string, VrcToggleOption> byName)
        {
            if (!paramsAsset) return;

            using var data = new SerializedObject(paramsAsset);
            var parameters = data.FindProperty("parameters");
            if (parameters == null || !parameters.isArray) return;

            for (int i = 0; i < parameters.arraySize; i++)
            {
                var element = parameters.GetArrayElementAtIndex(i);
                var name = element.FindPropertyRelative("name")?.stringValue;
                if (string.IsNullOrWhiteSpace(name)) continue;

                var valueType = ReadVrcValueType(element.FindPropertyRelative("valueType"));
                float defaultValue = 0f;
                TryReadNumeric(element.FindPropertyRelative("defaultValue"), out defaultValue);

                var option = GetOrCreateOption(
                    name,
                    SourceVrcExpressionParameters,
                    valueType,
                    defaultValue,
                    results,
                    byName);

                // ExpressionParameters is authoritative for type and default value.
                option.valueType = valueType;
                option.defaultValue = defaultValue;
            }
        }

        internal static void TraverseVrcMenu(
            UnityEngine.Object menuAsset,
            HashSet<UnityEngine.Object> visitedMenus,
            string parentPath,
            int depth,
            List<VrcToggleOption> results,
            Dictionary<string, VrcToggleOption> byName)
        {
            if (!menuAsset || depth > MaxMenuDepth) return;
            if (!visitedMenus.Add(menuAsset)) return;

            using var data = new SerializedObject(menuAsset);
            var controls = data.FindProperty("controls");
            if (controls == null || !controls.isArray) return;

            for (int i = 0; i < controls.arraySize; i++)
            {
                var control = controls.GetArrayElementAtIndex(i);
                InspectMenuControl(
                    control,
                    fallbackLabel: "",
                    parentPath,
                    SourceVrcExpressionsMenu,
                    hasExplicitDefault: false,
                    visitedMenus,
                    depth,
                    results,
                    byName);
            }
        }

        private static void BuildMenuChildren(
            UnityEngine.Object menuAsset,
            HashSet<UnityEngine.Object> ancestors,
            int depth,
            List<VrcMenuNode> destination)
        {
            if (!menuAsset || depth > MaxMenuDepth) return;

            using var data = new SerializedObject(menuAsset);
            var controls = data.FindProperty("controls");
            if (controls == null || !controls.isArray) return;

            ancestors.Add(menuAsset);
            try
            {
                for (int i = 0; i < controls.arraySize; i++)
                    destination.Add(BuildMenuNode(controls.GetArrayElementAtIndex(i), ancestors, depth));
            }
            finally
            {
                ancestors.Remove(menuAsset);
            }
        }

        private static VrcMenuNode BuildMenuNode(
            SerializedProperty control,
            HashSet<UnityEngine.Object> ancestors,
            int depth)
        {
            var node = new VrcMenuNode
            {
                name = control.FindPropertyRelative("name")?.stringValue ?? "",
                icon = control.FindPropertyRelative("icon")?.objectReferenceValue as Texture2D,
                controlType = ReadControlTypeName(control.FindPropertyRelative("type")),
                parameterName = control.FindPropertyRelative("parameter")?.FindPropertyRelative("name")?.stringValue ?? ""
            };
            if (!TryReadNumeric(control.FindPropertyRelative("value"), out float value)) value = 1f;
            node.value = value;

            var subParams = control.FindPropertyRelative("subParameters");
            if (subParams != null && subParams.isArray)
            {
                for (int i = 0; i < subParams.arraySize; i++)
                    node.subParameterNames.Add(subParams.GetArrayElementAtIndex(i)?.FindPropertyRelative("name")?.stringValue ?? "");
            }

            var labels = control.FindPropertyRelative("labels");
            if (labels != null && labels.isArray)
            {
                for (int i = 0; i < labels.arraySize; i++)
                    node.labels.Add(labels.GetArrayElementAtIndex(i)?.FindPropertyRelative("name")?.stringValue ?? "");
            }

            if (node.IsSubMenu)
            {
                var subMenu = control.FindPropertyRelative("subMenu")?.objectReferenceValue;
                if (subMenu)
                {
                    if (ancestors.Contains(subMenu)) node.isCycleReference = true;
                    else BuildMenuChildren(subMenu, ancestors, depth + 1, node.children);
                }
            }

            return node;
        }

        private static void InspectModularAvatarParameters(
            GameObject avatar,
            List<VrcToggleOption> results,
            Dictionary<string, VrcToggleOption> byName)
        {
            var components = avatar.GetComponentsInChildren<Component>(true);
            foreach (var component in components)
            {
                if (!component || component.GetType().Name != "ModularAvatarParameters") continue;

                using var data = new SerializedObject(component);
                var parameters = data.FindProperty("parameters");
                if (parameters == null || !parameters.isArray) continue;

                for (int i = 0; i < parameters.arraySize; i++)
                {
                    var element = parameters.GetArrayElementAtIndex(i);
                    bool isPrefix = element.FindPropertyRelative("isPrefix")?.boolValue == true;
                    bool isInternal = element.FindPropertyRelative("internalParameter")?.boolValue == true;
                    if (isPrefix || isInternal) continue;

                    var nameOrPrefix = element.FindPropertyRelative("nameOrPrefix")?.stringValue;
                    var remapTo = element.FindPropertyRelative("remapTo")?.stringValue;
                    var effectiveName = !string.IsNullOrWhiteSpace(remapTo) ? remapTo : nameOrPrefix;
                    if (string.IsNullOrWhiteSpace(effectiveName)) continue;

                    float defaultValue = 0f;
                    TryReadNumeric(element.FindPropertyRelative("defaultValue"), out defaultValue);
                    var valueType = ReadMaSyncType(element.FindPropertyRelative("syncType"), defaultValue);

                    GetOrCreateOption(
                        effectiveName,
                        SourceModularAvatarParameters,
                        valueType,
                        defaultValue,
                        results,
                        byName);
                }
            }
        }

        private static void InspectModularAvatarMenuItems(
            GameObject avatar,
            List<VrcToggleOption> results,
            Dictionary<string, VrcToggleOption> byName,
            HashSet<UnityEngine.Object> visitedMenus)
        {
            var components = avatar.GetComponentsInChildren<Component>(true);
            foreach (var component in components)
            {
                if (!component || component.GetType().Name != "ModularAvatarMenuItem") continue;

                using var data = new SerializedObject(component);
                var label = data.FindProperty("label")?.stringValue;
                if (string.IsNullOrWhiteSpace(label)) label = component.gameObject.name;

                bool isDefault = data.FindProperty("isDefault")?.boolValue == true;
                var control = data.FindProperty("Control");
                if (control == null) continue;

                string parentPath = BuildRelativeMenuParentPath(avatar.transform, component.transform);

                // Check whether SubMenu references a VRCExpressionsMenu asset (MenuSource == MenuAsset).
                var menuSourceProp = data.FindProperty("MenuSource");
                bool allowSubMenuAsset = menuSourceProp == null ||
                    ReadEnumName(menuSourceProp) == "MenuAsset" ||
                    menuSourceProp.intValue == 0;

                InspectMenuControl(
                    control,
                    fallbackLabel: label,
                    parentPath,
                    SourceModularAvatarMenuItem,
                    hasExplicitDefault: isDefault,
                    visitedMenus,
                    depth: 0,
                    results,
                    byName,
                    allowSubMenuAsset: allowSubMenuAsset);
            }
        }

        private static void InspectMenuControl(
            SerializedProperty control,
            string fallbackLabel,
            string parentPath,
            string source,
            bool hasExplicitDefault,
            HashSet<UnityEngine.Object> visitedMenus,
            int depth,
            List<VrcToggleOption> results,
            Dictionary<string, VrcToggleOption> byName,
            bool allowSubMenuAsset = true)
        {
            if (control == null) return;

            var controlName = control.FindPropertyRelative("name")?.stringValue;
            if (string.IsNullOrWhiteSpace(controlName)) controlName = fallbackLabel ?? "";

            var controlType = ReadControlTypeName(control.FindPropertyRelative("type"));
            var fullPath = string.IsNullOrEmpty(parentPath)
                ? controlName
                : (string.IsNullOrEmpty(controlName) ? parentPath : parentPath + "/" + controlName);

            var paramName = control.FindPropertyRelative("parameter")?.FindPropertyRelative("name")?.stringValue;
            float value = 1f;
            if (!TryReadNumeric(control.FindPropertyRelative("value"), out value))
                value = 1f;

            if (!string.IsNullOrWhiteSpace(paramName))
            {
                var inferredType = InferValueTypeFromControlValue(value);
                bool existed = byName.ContainsKey(paramName);
                var option = GetOrCreateOption(
                    paramName,
                    source,
                    inferredType,
                    hasExplicitDefault ? value : 0f,
                    results,
                    byName);

                if (existed && hasExplicitDefault && option.source == SourceModularAvatarMenuItem)
                    option.defaultValue = value;

                ApplyMenuLabel(option, controlName, fullPath);
                AddMenuChoiceIfNew(option, !string.IsNullOrWhiteSpace(controlName) ? controlName : paramName, value, controlType, fullPath);
            }

            if (controlType == "RadialPuppet" || controlType == "TwoAxisPuppet" || controlType == "FourAxisPuppet")
            {
                InspectPuppetSubParameters(control, controlName, controlType, fullPath, source, results, byName);
            }
            else if (controlType == "SubMenu" && allowSubMenuAsset)
            {
                var subMenu = control.FindPropertyRelative("subMenu")?.objectReferenceValue;
                if (subMenu)
                    TraverseVrcMenu(subMenu, visitedMenus, fullPath, depth + 1, results, byName);
            }
        }

        private static void InspectPuppetSubParameters(
            SerializedProperty control,
            string controlName,
            string controlType,
            string fullPath,
            string source,
            List<VrcToggleOption> results,
            Dictionary<string, VrcToggleOption> byName)
        {
            var subParams = control.FindPropertyRelative("subParameters");
            if (subParams == null || !subParams.isArray) return;

            var labels = control.FindPropertyRelative("labels");
            int maxSubParams = controlType == "RadialPuppet" ? 1 : (controlType == "TwoAxisPuppet" ? 2 : 4);
            int count = Math.Min(subParams.arraySize, maxSubParams);

            for (int i = 0; i < count; i++)
            {
                var subParamName = subParams.GetArrayElementAtIndex(i)?.FindPropertyRelative("name")?.stringValue;
                if (string.IsNullOrWhiteSpace(subParamName)) continue;

                var option = GetOrCreateOption(
                    subParamName,
                    source,
                    VrcToggleValueType.Float,
                    0f,
                    results,
                    byName);

                option.isRadial = true;
                if (option.source == source)
                    option.valueType = VrcToggleValueType.Float;

                string axisLabel = null;
                if (labels != null && labels.isArray && i < labels.arraySize)
                    axisLabel = labels.GetArrayElementAtIndex(i)?.FindPropertyRelative("name")?.stringValue;

                string display = BuildPuppetDisplayName(controlName, axisLabel);
                ApplyMenuLabel(option, display, fullPath);

                if (controlType == "RadialPuppet")
                {
                    AddMenuChoiceIfNew(option, display, 0f, controlType, fullPath);
                    AddMenuChoiceIfNew(option, display, 1f, controlType, fullPath);
                }
                else if (!string.IsNullOrWhiteSpace(axisLabel))
                {
                    AddMenuChoiceIfNew(option, axisLabel, 1f, controlType, fullPath);
                }
            }
        }

        private static VrcToggleOption GetOrCreateOption(
            string parameterName,
            string source,
            VrcToggleValueType valueType,
            float defaultValue,
            List<VrcToggleOption> results,
            Dictionary<string, VrcToggleOption> byName)
        {
            if (byName.TryGetValue(parameterName, out var existing))
                return existing;

            var option = new VrcToggleOption
            {
                parameterName = parameterName,
                displayName = parameterName,
                valueType = valueType,
                defaultValue = IsFinite(defaultValue) ? defaultValue : 0f,
                source = source
            };
            byName.Add(parameterName, option);
            results.Add(option);
            return option;
        }

        private static void ApplyMenuLabel(VrcToggleOption option, string label, string menuPath)
        {
            if (!string.IsNullOrWhiteSpace(label) &&
                (string.IsNullOrWhiteSpace(option.displayName) ||
                 string.Equals(option.displayName, option.parameterName, StringComparison.Ordinal)))
            {
                option.displayName = label;
            }

            if (string.IsNullOrEmpty(option.menuPath) && !string.IsNullOrEmpty(menuPath))
                option.menuPath = menuPath;
        }

        private static void AddMenuChoiceIfNew(
            VrcToggleOption option,
            string label,
            float value,
            string controlType,
            string menuPath)
        {
            if (!IsFinite(value)) return;
            foreach (var existing in option.menuChoices)
            {
                if (Mathf.Approximately(existing.value, value) &&
                    string.Equals(existing.label, label, StringComparison.Ordinal))
                {
                    return;
                }
            }

            option.menuChoices.Add(new VrcToggleMenuChoice
            {
                label = label ?? "",
                value = value,
                controlType = controlType ?? "",
                menuPath = menuPath ?? ""
            });
        }

        private static string BuildPuppetDisplayName(string controlName, string axisLabel)
        {
            if (string.IsNullOrWhiteSpace(controlName))
                return axisLabel ?? "";
            if (string.IsNullOrWhiteSpace(axisLabel))
                return controlName;
            return $"{controlName} ({axisLabel})";
        }

        private static string BuildRelativeMenuParentPath(Transform root, Transform node)
        {
            if (!root || !node || node == root) return "";
            var parts = new List<string>();
            for (var current = node.parent; current && current != root; current = current.parent)
                parts.Add(current.name);
            parts.Reverse();
            return string.Join("/", parts);
        }

        private static VrcToggleValueType ReadVrcValueType(SerializedProperty property)
        {
            string name = ReadEnumName(property);
            if (name == "Int") return VrcToggleValueType.Int;
            if (name == "Float") return VrcToggleValueType.Float;
            if (name == "Bool") return VrcToggleValueType.Bool;

            if (property != null && property.propertyType == SerializedPropertyType.Enum)
            {
                switch (property.intValue)
                {
                    case 0: return VrcToggleValueType.Int;
                    case 1: return VrcToggleValueType.Float;
                    case 2: return VrcToggleValueType.Bool;
                }
            }

            return VrcToggleValueType.Bool;
        }

        private static VrcToggleValueType ReadMaSyncType(SerializedProperty property, float defaultValue)
        {
            string name = ReadEnumName(property);
            if (name == "Int") return VrcToggleValueType.Int;
            if (name == "Float") return VrcToggleValueType.Float;
            if (name == "Bool") return VrcToggleValueType.Bool;
            return InferValueTypeFromControlValue(defaultValue);
        }

        private static string ReadControlTypeName(SerializedProperty property)
        {
            string name = ReadEnumName(property);
            if (!string.IsNullOrEmpty(name)) return name;
            if (property == null) return "Toggle";

            switch (property.intValue)
            {
                case 101: return "Button";
                case 102: return "Toggle";
                case 103: return "SubMenu";
                case 201: return "TwoAxisPuppet";
                case 202: return "FourAxisPuppet";
                case 203: return "RadialPuppet";
                default: return "Toggle";
            }
        }

        private static string ReadEnumName(SerializedProperty property)
        {
            if (property == null || property.propertyType != SerializedPropertyType.Enum) return null;
            var names = property.enumNames;
            if (names == null || property.enumValueIndex < 0 || property.enumValueIndex >= names.Length)
                return null;
            return names[property.enumValueIndex];
        }

        private static VrcToggleValueType InferValueTypeFromControlValue(float value)
        {
            if (!IsFinite(value)) return VrcToggleValueType.Bool;
            if (value < 0f || Mathf.Abs(value - Mathf.Round(value)) > 0.01f)
                return VrcToggleValueType.Float;
            if (value > 1f)
                return VrcToggleValueType.Int;
            return VrcToggleValueType.Bool;
        }

        private static bool TryReadNumeric(SerializedProperty property, out float value)
        {
            value = 0f;
            if (property == null) return false;
            switch (property.propertyType)
            {
                case SerializedPropertyType.Float:
                    value = property.floatValue;
                    break;
                case SerializedPropertyType.Integer:
                    value = property.intValue;
                    break;
                case SerializedPropertyType.Boolean:
                    value = property.boolValue ? 1f : 0f;
                    break;
                default:
                    return false;
            }

            return IsFinite(value);
        }

        private static bool IsFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

        private static string FormatValue(float value) => value.ToString("G6", CultureInfo.InvariantCulture);
    }
}
