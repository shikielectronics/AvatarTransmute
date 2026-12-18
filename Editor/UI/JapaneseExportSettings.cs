using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace AvatarTransmute
{
    internal static class JapaneseExportSettings
    {
        private static readonly Dictionary<string, string> Labels = new Dictionary<string, string> {
            {"title","ui.state.text00"},{"author","ui.state.text01"},{"version","ui.state.text02"},{"copyrightInformation","ui.state.text03"},{"otherLicenseUrl","ui.state.text04"},
            {"avatarPermission","ui.state.text05"},{"commercialUsage","ui.state.text06"},{"modification","ui.state.text07"},
            {"allowRedistribution","ui.state.text08"},{"allowViolentUsage","ui.state.text09"},{"allowSexualUsage","ui.state.text10"},
            {"allowPoliticalOrReligiousUsage","ui.state.text11"},{"allowAntisocialOrHateUsage","ui.state.text12"},
            {"ndmfPcPlatform","ui.state.text13"},{"autoBakeModularAvatar","ui.state.autoBakeMa"},{"vrmVersion","ui.state.text14"},{"targetPlatform","ui.state.text15"},{"forceMToon","ui.state.text16"},{"bakeLilToonColors","ui.state.text17"},{"exportMatcap","ui.state.text18"},
            {"mergeEquivalentMaterials","ui.state.text19"},{"mergeSharedMaterialRenderers","ui.state.text20"},{"atlasMaterials","ui.state.text21"},{"atlasLimitAssist","ui.state.text22"},{"retargetConstraintFollowers","ui.state.text23"},
            {"vrm0PreserveNestedRootMotion","ui.state.text24"},{"drapeLongFingerRibbons","ui.state.text25"},{"preserveSourceColliders","ui.state.text26"},{"autoFitSkirtCollisions","ui.state.text27"},{"softenShortAccessorySprings","ui.state.text28"},{"vrm0SpringMergeMode","ui.state.text29"},{"vrm0SpringMergeMaxRootsPerGroup","ui.state.text30"},{"vrm1SpringMergeMode","ui.state.text31"},{"vrm1SpringMergeMaxJointsPerSpring","ui.state.text32"},{"enableAdditionalBodyColliders","ui.state.text33"},
            {"exportTangents","ui.state.text34"},{"omitNormalMaps","ui.state.text35"},
            {"maxOutputMegabytes","ui.state.text36"},{"convertPhysBones","ui.state.text37"},{"removeUnusedBlendShapes","ui.state.text38"},
            {"bakeCurrentBlendShapes","ui.state.text39"},
            {"acceptApproximation","ui.state.text40"},{"confirmCurrentPoseIsRestPose","ui.state.text41"},
            {"maxTextureSize","ui.state.text42"},{"stiffnessScale","ui.state.text43"},
            {"portablePull","ui.state.text44"},{"portableSpring","ui.state.text45"},{"portableGravity","ui.state.text46"},
            {"springCenterAtAvatarRoot","ui.state.springCenterAtAvatarRoot"}
        };
        private static readonly string[] PresetLabels = {"ui.state.text47","ui.state.text48","ui.state.text49","ui.state.text50","ui.state.text51","ui.state.text52","ui.state.text53","ui.state.text54","ui.state.text55","ui.state.text56","ui.state.text57","ui.state.text58","ui.state.text59","ui.state.text60","ui.state.text61","ui.state.text62","ui.state.text63","ui.state.text64"};
        internal static string Expression(string name) { int i = Array.IndexOf(VrmExporter.Presets, name); return i < 0 ? name : Localizer.Get(PresetLabels[i]); }
        internal static ExpressionOverride Override(string label, ExpressionOverride value) => (ExpressionOverride)EditorGUILayout.Popup(label, (int)value, new[]{Localizer.Get("ui.state.text65"),Localizer.Get("ui.state.text66"),Localizer.Get("ui.state.text67")});

        internal static void Draw(SerializedObject owner, string rootPropertyName = "exportOptions")
        {
            if (owner == null) throw new ArgumentNullException(nameof(owner));
            owner.Update();
            var root = Root(owner, rootPropertyName);
            if (root == null) return;
            var it = root.Copy(); var end = root.GetEndProperty(); bool enter = true;
            while (it.NextVisible(enter) && !SerializedProperty.EqualContents(it, end))
            {
                enter = false;
                if (it.depth == root.depth + 1) DrawProperty(root, it.name);
            }
            owner.ApplyModifiedProperties();
        }

        internal static void DrawFields(SerializedObject owner, string rootPropertyName, params string[] propertyNames)
        {
            if (owner == null) throw new ArgumentNullException(nameof(owner));
            owner.Update();
            var root = Root(owner, rootPropertyName);
            if (root == null) return;
            foreach (var name in propertyNames) DrawProperty(root, name);
            owner.ApplyModifiedProperties();
        }

        private static SerializedProperty Root(SerializedObject owner, string rootPropertyName)
        {
            var root = owner.FindProperty(rootPropertyName);
            if (root != null) return root;
            EditorGUILayout.HelpBox(Localizer.Format("ui.state.missingRoot", rootPropertyName), MessageType.Error);
            Debug.LogError($"Avatar Transmute: SerializedProperty '{rootPropertyName}' was not found on {owner.targetObject}.");
            return null;
        }

        private static void DrawProperty(SerializedProperty root, string name)
        {
            // 照明は「完全再現」の 1 方式に固定したため、旧設定フィールドは表示しない。
            if (name == "compensateLilToonLightLimit" || name == "prioritizeLilToonStandardLighting" ||
                name == "approximateLilToonLightMinimum") return;
            var it = root.FindPropertyRelative(name);
            if (it == null) return;
            string label = Labels.TryGetValue(name, out var translated) ? Localizer.Get(translated) : ObjectNames.NicifyVariableName(name);
            if (name == "ndmfPcPlatform")
                label = Localizer.Get("ndmfPcPlatform");
            if (name == "disableVrcInitialState")
            {
                label = Localizer.Get("applyVrcInitialState");
                it.boolValue = !EditorGUILayout.ToggleLeft(label, !it.boolValue);
                return;
            }
            if (name == "avatarPermission") Choice(it, label, new[]{"onlyAuthor","onlySeparatelyLicensedPerson","everyone"}, new[]{Localizer.Get("ui.state.text68"),Localizer.Get("ui.state.text69"),Localizer.Get("ui.state.text70")});
            else if (name == "commercialUsage") Choice(it, label, new[]{"personalNonProfit","personalProfit","corporation"}, new[]{Localizer.Get("ui.state.text71"),Localizer.Get("ui.state.text72"),Localizer.Get("ui.state.text73")});
            else if (name == "modification") Choice(it, label, new[]{"prohibited","allowModification","allowModificationRedistribution"}, new[]{Localizer.Get("ui.state.text74"),Localizer.Get("ui.state.text75"),Localizer.Get("ui.state.text76")});
            else if (name == "vrmVersion") it.enumValueIndex = EditorGUILayout.Popup(label, it.enumValueIndex, new[]{"VRM 1.0","VRM 0.x"});
            else if (name == "targetPlatform") it.enumValueIndex = EditorGUILayout.Popup(label, it.enumValueIndex, new[]{Localizer.Get("ui.state.text77"),"cluster"});
            else if (name == "vrm0SpringMergeMode" || name == "vrm1SpringMergeMode") it.enumValueIndex = EditorGUILayout.Popup(label, it.enumValueIndex, new[]{"OFF",Localizer.Get("ui.state.text78"),Localizer.Get("ui.state.text79"),Localizer.Get("ui.state.text80")});
            else if (name == "vrm1SpringConversionMode")
            {
                EditorGUILayout.LabelField(Localizer.Get("ui.state.vrm1SpringConversionMode"), EditorStyles.wordWrappedLabel);
                it.enumValueIndex = EditorGUILayout.Popup(it.enumValueIndex, new[]{Localizer.Get("ui.state.vrm0SpringNormal"),Localizer.Get("ui.state.vrm0SpringUltra")});
            }
            else if (name == "vrm0SpringConversionMode")
            {
                EditorGUILayout.LabelField(Localizer.Get("ui.state.vrm0SpringConversionMode"), EditorStyles.wordWrappedLabel);
                it.enumValueIndex = EditorGUILayout.Popup(it.enumValueIndex, new[]{Localizer.Get("ui.state.vrm0SpringNormal"),Localizer.Get("ui.state.vrm0SpringUltra")});
            }
            else if (name == "springCenterAtAvatarRoot" && it.propertyType == SerializedPropertyType.Boolean)
                it.boolValue = EditorGUILayout.ToggleLeft(new GUIContent(label, Localizer.Get("ui.state.springCenterAtAvatarRootTip")), it.boolValue);
            else if (it.propertyType == SerializedPropertyType.Boolean) it.boolValue = EditorGUILayout.ToggleLeft(label, it.boolValue);
            else
            {
                EditorGUILayout.LabelField(label, EditorStyles.wordWrappedLabel);
                EditorGUILayout.PropertyField(it, GUIContent.none, false);
            }
        }

        private static void Choice(SerializedProperty property, string label, string[] values, string[] labels)
        {
            int old = Array.IndexOf(values, property.stringValue);
            EditorGUILayout.LabelField(label, EditorStyles.wordWrappedLabel);
            int selected = EditorGUILayout.Popup(Mathf.Max(0, old), labels);
            if (selected >= 0 && selected < values.Length) property.stringValue = values[selected];
        }
    }
}
