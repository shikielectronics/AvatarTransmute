using System;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AvatarTransmute
{
    internal static class BlendShapeBakePanel
    {
        internal static void Draw(GameObject root, VrmExportOptions options)
        {
            if (!root || options == null || !options.bakeCurrentBlendShapes) return;
            EditorGUILayout.Space();
            EditorGUILayout.LabelField(Localizer.Get("bake.title"), EditorStyles.boldLabel);
            EditorGUILayout.HelpBox(
                Localizer.Get("bake.description"),
                MessageType.Info);
            bool found = false;
            foreach (var skin in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                var mesh = skin.sharedMesh;
                if (!mesh) continue;
                string id = AvatarIds.Of(root.transform, skin.transform);
                string path = AvatarIds.Label(root.transform, skin.transform);
                foreach (int index in BlendShapeUsage.Active(skin))
                {
                    found = true;
                    string shape = mesh.GetBlendShapeName(index);
                    float weight = skin.GetBlendShapeWeight(index);
                    bool expression = BlendShapeUsage.IsExpression(root, skin, shape, options);
                    bool supported = BlendShapeUsage.CanBake(mesh, index);
                    var rule = options.blendShapeBakeRules.LastOrDefault(r => r != null && r.rendererId == id && r.blendShape == shape);
                    bool value = rule == null || rule.bake;
                    EditorGUILayout.BeginVertical(EditorStyles.helpBox);
                    EditorGUILayout.LabelField(path, EditorStyles.miniLabel);
                    using (new EditorGUI.DisabledScope(expression || !supported))
                    {
                        bool next = EditorGUILayout.ToggleLeft(string.Format(Localizer.Get("bake.shape"), shape, weight), value && !expression && supported);
                        if (!expression && supported && next != value) SetRule(options, id, shape, next);
                    }
                    if (expression) EditorGUILayout.LabelField(Localizer.Get("bake.expression"), EditorStyles.wordWrappedMiniLabel);
                    else if (!supported) EditorGUILayout.LabelField(Localizer.Get(BlendShapeFrames.CanExport(mesh, index) ? "bake.multi_frame" : "bake.unsupported"), EditorStyles.wordWrappedMiniLabel);
                    EditorGUILayout.EndVertical();
                }
            }
            if (!found) EditorGUILayout.HelpBox(Localizer.Get("bake.empty"), MessageType.None);
        }

        private static void SetRule(VrmExportOptions options, string rendererId, string shape, bool bake)
        {
            options.blendShapeBakeRules.RemoveAll(r => r != null && r.rendererId == rendererId && r.blendShape == shape);
            if (!bake) options.blendShapeBakeRules.Add(new BlendShapeBakeRule { rendererId = rendererId, blendShape = shape, bake = false });
        }
    }
}
