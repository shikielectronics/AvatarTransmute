using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
namespace AvatarTransmute
{
    internal static class MaterialConversionPanel
    {
        internal static void Draw(GameObject avatar, VrmExportOptions options)
        {
            EditorGUILayout.Space();
            EditorGUILayout.LabelField(Localizer.Get("ui.panels.text126"), EditorStyles.boldLabel);
            options.autoHairCutout = EditorGUILayout.ToggleLeft(Localizer.Get("ui.panels.text127"), options.autoHairCutout);
            options.hairCutoff = MaterialAlphaPolicy.NormalizeCutoff(options.hairCutoff);
            if (options.autoHairCutout) options.hairCutoff = EditorGUILayout.Slider(Localizer.Get("ui.panels.text128"), options.hairCutoff, 0, 1);
            EditorGUILayout.HelpBox(Localizer.Get("ui.panels.text129"), MessageType.Info);
            if (options.materialRules == null) options.materialRules = new List<MaterialConversionRule>();
            foreach (var mat in avatar.GetComponentsInChildren<Renderer>(true).Where(r => r.enabled && r.gameObject.activeInHierarchy)
                .SelectMany(r => r.sharedMaterials).Where(m => m).Distinct())
            {
                var rule = options.materialRules.FirstOrDefault(r => r != null && r.material == mat);
                if (rule != null) rule.cutoff = MaterialAlphaPolicy.NormalizeCutoff(rule.cutoff);
                bool automatic = options.autoHairCutout && HairMaterialPolicy.Candidate(avatar, mat);
                // The auto hair-cutout defaults are recomputed at export time from autoHairCutout +
                // HairMaterialPolicy.Candidate (see MaterialWriter/MaterialAtlasOptimizer). Materializing
                // them here only mutated the stored options on every redraw (audit A3-05), so an explicit
                // rule is added only when the user actually edits the row below.
                EditorGUILayout.BeginVertical(EditorStyles.helpBox);
                EditorGUILayout.LabelField(mat.name, EditorStyles.wordWrappedLabel);
                float oldBrightness=rule!=null?rule.baseBrightness:1;
                float brightness=EditorGUILayout.Slider(new GUIContent(Localizer.Get("ui.panels.text130"), Localizer.Get("ui.panels.text131")),oldBrightness,0,1);
                if(brightness!=oldBrightness){
                    if(rule==null){rule=new MaterialConversionRule { material=mat };options.materialRules.Add(rule);}
                    rule.baseBrightness=brightness;
                }
                int previous = rule == null ? 0 : (int)rule.alphaMode;
                int selected = EditorGUILayout.Popup(Localizer.Get("ui.panels.text132"), previous,
                    new[] { Localizer.Get("ui.panels.text133"), Localizer.Get("ui.panels.text134"), Localizer.Get("ui.panels.text135"), Localizer.Get("ui.panels.text136"), Localizer.Get("ui.panels.text137") });
                if (rule == null && selected != 0)
                {
                    rule = new MaterialConversionRule { material = mat }; options.materialRules.Add(rule);
                }
                if (rule != null) rule.alphaMode = (MaterialAlphaMode)selected;
                if (selected == 0) EditorGUILayout.LabelField(automatic ? Localizer.Get("ui.panels.text138") : Localizer.Get("ui.panels.text139"), EditorStyles.wordWrappedLabel);
                if (rule != null && selected > 0 && selected < 4)
                {
                    if (selected == 1) rule.cutoff = EditorGUILayout.Slider(Localizer.Get("ui.panels.text140"), rule.cutoff, 0, 1);
                    rule.resetColorAlpha = EditorGUILayout.ToggleLeft(Localizer.Get("ui.panels.text141"), rule.resetColorAlpha);
                    rule.doubleSided = EditorGUILayout.ToggleLeft(Localizer.Get("ui.panels.text142"), rule.doubleSided);
                }
                EditorGUILayout.EndVertical();
            }
        }
    }
}
