using System;
using System.Linq;
using SHIKI.UI;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using static AvatarTransmute.NextConversionUi;
using static AvatarTransmute.NextUi;

namespace AvatarTransmute
{
    internal static class NextStructurePage
    {
        internal static void Build(VisualElement root, AvatarTransmuteSession session, bool advanced,
            Action changed, bool indexOnly = false)
        {
            var settings = NextOptimizationPreview.AttachPage(root, session, NextOptimizationPreviewMode.Original,
                out var sharedPreview, indexOnly).Settings;
            var onChanged = changed;
            Action notifyChanged = () => { sharedPreview?.SettingsChanged(); onChanged?.Invoke(); };

            BuildSettings();

            void LocalRefresh()
            {
                if (indexOnly) return;
                settings.Clear();
                BuildSettings();
                // The page can be built in simple mode and switched to advanced afterwards. Rebuilt
                // rows must follow the window's current mode, not the one captured at build time.
                bool showAdvanced = EditorPrefs.GetBool(AvatarTransmuteNextWindow.ModePreference);
                settings.Query<VisualElement>(className: "at-next__advanced")
                    .ForEach(row => row.style.display = showAdvanced ? DisplayStyle.Flex : DisplayStyle.None);
            }

            void BuildSettings()
            {
                var options = session.PageOptimization;
                Heading(settings, T("structure"), T("desc_structure"), T("safety_note"));

                var blendShape = new ShikiCard(T("structure_blendshape"));
                blendShape.Body.Add(Row("structure_optimize_blendshapes",
                    Toggle("next-structure-blendshapes", options.optimizeBlendShapes, on =>
                    {
                        Edit(o => o.optimizeBlendShapes = on);
                        LocalRefresh();
                    }), "structure_optimize_blendshapes_desc"));
                AddSub(blendShape.Body, "structure_freeze_constant", "next-structure-freeze",
                    options.freezeConstantBlendShapes,
                    on => Edit(o => o.freezeConstantBlendShapes = on),
                    "structure_freeze_constant_desc", options.optimizeBlendShapes);
                AddSub(blendShape.Body, "structure_remove_zero_delta", "next-structure-zero-delta",
                    options.removeZeroDeltaBlendShapes,
                    on => Edit(o => o.removeZeroDeltaBlendShapes = on),
                    "structure_remove_zero_delta_desc", options.optimizeBlendShapes);
                AddSub(blendShape.Body, "structure_merge_equivalent_shapes", "next-structure-merge-shapes",
                    options.mergeEquivalentBlendShapes,
                    on => Edit(o => o.mergeEquivalentBlendShapes = on),
                    "structure_merge_equivalent_shapes_desc", options.optimizeBlendShapes);
                settings.Add(blendShape);

                var skinned = new ShikiCard(T("structure_skinned_mesh"));
                skinned.Body.Add(Row("structure_merge_skinned_meshes",
                    Toggle("next-structure-merge-skinned", options.mergeSkinnedMeshes, on =>
                    {
                        Edit(o => o.mergeSkinnedMeshes = on);
                        LocalRefresh();
                    }), "structure_merge_skinned_meshes_desc"));
                var ratioText = Text(F("structure_ratio_value", options.smrMergeMaxBoundsVolumeRatio),
                    "at-next__limit-value");
                var ratioSlider = new ShikiSlider(1f, 10f, 0.5f,
                    Mathf.Clamp(options.smrMergeMaxBoundsVolumeRatio, 1f, 10f))
                { name = "next-structure-smr-ratio" };
                ratioSlider.AddToClassList("at-next__limit-slider");
                ratioSlider.NumberField.style.display = DisplayStyle.None;
                ratioSlider.RegisterValueChangedCallback(evt =>
                {
                    ratioText.text = F("structure_ratio_value", evt.newValue);
                    Edit(o => o.smrMergeMaxBoundsVolumeRatio = evt.newValue);
                });
                var ratioControl = Box("at-next__limit");
                ratioControl.Add(ratioSlider);
                ratioControl.Add(ratioText);
                var ratioRow = Row("structure_smr_ratio", ratioControl, "structure_smr_ratio_desc", advanced: true);
                ratioRow.SetEnabled(options.mergeSkinnedMeshes);
                skinned.Body.Add(ratioRow);
                settings.Add(skinned);

                var physBone = new ShikiCard(T("structure_physbone"));
                physBone.Body.Add(Row("structure_optimize_physbones",
                    Toggle("next-structure-physbones", options.optimizePhysBones, on =>
                    {
                        Edit(o => o.optimizePhysBones = on);
                        LocalRefresh();
                    }), "structure_optimize_physbones_desc"));
                var mergeMode = new ShikiSelect(
                    new[] { T("structure_physbone_merge_legacy"), T("structure_physbone_merge_all") },
                    Mathf.Clamp((int)options.physBoneMergeMode, 0, 1))
                { name = "next-structure-physbone-mode" };
                mergeMode.RegisterValueChangedCallback(evt =>
                    Edit(o => o.physBoneMergeMode = (SHIKI.AvatarOptimization.PhysBoneMergeMode)evt.newValue));
                var mergeModeRow = Row("structure_physbone_merge_mode", mergeMode,
                    "structure_physbone_merge_mode_desc", advanced: true);
                mergeModeRow.SetEnabled(options.optimizePhysBones);
                physBone.Body.Add(mergeModeRow);
                AddSub(physBone.Body, "structure_merge_compatible_physbones", "next-structure-merge-compatible",
                    options.mergeCompatiblePhysBones,
                    on => Edit(o => o.mergeCompatiblePhysBones = on),
                    "structure_merge_compatible_physbones_desc", options.optimizePhysBones);
                AddSub(physBone.Body, "structure_replace_end_bones", "next-structure-replace-end-bones",
                    options.replacePhysBoneEndBones,
                    on => Edit(o => o.replacePhysBoneEndBones = on),
                    "structure_replace_end_bones_desc", options.optimizePhysBones);
                AddSub(physBone.Body, "structure_merge_colliders", "next-structure-merge-colliders",
                    options.deduplicatePhysBoneColliders,
                    on => Edit(o => o.deduplicatePhysBoneColliders = on),
                    "structure_merge_colliders_desc", options.optimizePhysBones);
                settings.Add(physBone);

                var textures = new ShikiCard(T("structure_textures"));
                textures.Body.Add(Row("structure_optimize_textures",
                    Toggle("next-structure-textures", options.optimizeTextures, on =>
                    {
                        Edit(o => o.optimizeTextures = on);
                        LocalRefresh();
                    }), "structure_optimize_textures_desc"));
                AddSub(textures.Body, "structure_remove_unused_textures", "next-structure-remove-unused-textures",
                    options.removeUnusedTextureProperties,
                    on => Edit(o => o.removeUnusedTextureProperties = on),
                    "structure_remove_unused_textures_desc", options.optimizeTextures);
                AddSub(textures.Body, "structure_simplify_flat_textures", "next-structure-simplify-flat",
                    options.simplifySolidAndFlatTextures,
                    on => Edit(o => o.simplifySolidAndFlatTextures = on),
                    "structure_simplify_flat_textures_desc", options.optimizeTextures);
                AddSub(textures.Body, "structure_share_textures", "next-structure-share-textures",
                    options.deduplicateTextures,
                    on => Edit(o => o.deduplicateTextures = on),
                    "structure_share_textures_desc", options.optimizeTextures);
                AddSub(textures.Body, "structure_crop_unused_uv", "next-structure-crop-uv",
                    options.cropUnusedTextureUv,
                    on => Edit(o => o.cropUnusedTextureUv = on),
                    "structure_crop_unused_uv_desc", options.optimizeTextures);
                float memory = Mathf.Clamp(options.targetTextureMemoryMB, 0f, 300f);
                var memoryValue = Text(MemoryLabel(memory), "at-next__limit-value");
                var memorySlider = new ShikiSlider(0f, 300f, 1f, memory)
                { name = "next-structure-texture-memory" };
                memorySlider.AddToClassList("at-next__limit-slider");
                memorySlider.NumberField.style.display = DisplayStyle.None;
                memorySlider.RegisterValueChangedCallback(evt =>
                {
                    memoryValue.text = MemoryLabel(evt.newValue);
                    Edit(o => o.targetTextureMemoryMB = Mathf.Round(evt.newValue));
                });
                var memoryControl = Box("at-next__limit");
                memoryControl.Add(memorySlider);
                memoryControl.Add(memoryValue);
                var memoryRow = Row("structure_texture_memory", memoryControl,
                    "structure_texture_memory_desc", advanced: true);
                memoryRow.SetEnabled(options.optimizeTextures);
                textures.Body.Add(memoryRow);
                settings.Add(textures);

                var materials = new ShikiCard(T("structure_materials"));
                materials.Body.Add(Row("structure_optimize_materials",
                    Toggle("next-structure-materials", options.optimizeMaterials, on =>
                    {
                        Edit(o => o.optimizeMaterials = on);
                        LocalRefresh();
                    }), "structure_optimize_materials_desc"));
                AddSub(materials.Body, "structure_merge_equivalent_materials", "next-structure-merge-materials",
                    options.mergeEquivalentMaterials,
                    on => Edit(o => o.mergeEquivalentMaterials = on),
                    "structure_merge_equivalent_materials_desc", options.optimizeMaterials);
                var atlas = Toggle("next-structure-atlas", options.atlasCompatibleMaterials, on =>
                {
                    Edit(o => o.atlasCompatibleMaterials = on);
                    LocalRefresh();
                });
                var atlasRow = Row("structure_atlas_compatible_materials", atlas,
                    "structure_atlas_compatible_materials_desc", advanced: true);
                atlasRow.SetEnabled(options.optimizeMaterials);
                materials.Body.Add(atlasRow);
                var sizes = new[] { 512, 1024, 2048, 4096 };
                if (!sizes.Contains(options.atlasMaxSize))
                    sizes = sizes.Append(options.atlasMaxSize).OrderBy(n => n).ToArray();
                var size = new ShikiSelect(sizes.Select(n => n.ToString()),
                    Array.IndexOf(sizes, options.atlasMaxSize)) { name = "next-structure-atlas-size" };
                size.RegisterValueChangedCallback(evt => Edit(o => o.atlasMaxSize = sizes[evt.newValue]));
                var sizeRow = Row("structure_atlas_max_size", size, "structure_atlas_max_size_desc", advanced: true);
                sizeRow.SetEnabled(options.optimizeMaterials && options.atlasCompatibleMaterials);
                materials.Body.Add(sizeRow);
                int padding = Mathf.Clamp(options.atlasPadding, 0, 16);
                var paddingValue = Text(F("structure_padding_value", padding), "at-next__limit-value");
                var paddingSlider = new ShikiSlider(0f, 16f, 1f, padding)
                { name = "next-structure-atlas-padding" };
                paddingSlider.AddToClassList("at-next__limit-slider");
                paddingSlider.NumberField.style.display = DisplayStyle.None;
                paddingSlider.RegisterValueChangedCallback(evt =>
                {
                    int next = Mathf.RoundToInt(evt.newValue);
                    paddingValue.text = F("structure_padding_value", next);
                    Edit(o => o.atlasPadding = next);
                });
                var paddingControl = Box("at-next__limit");
                paddingControl.Add(paddingSlider);
                paddingControl.Add(paddingValue);
                var paddingRow = Row("structure_atlas_padding", paddingControl,
                    "structure_atlas_padding_desc", advanced: true);
                paddingRow.SetEnabled(options.optimizeMaterials && options.atlasCompatibleMaterials);
                materials.Body.Add(paddingRow);
                settings.Add(materials);

                var protection = new ShikiCard(T("structure_protection"));
                protection.AddToClassList("at-next__advanced");
                protection.Body.Add(Row("structure_conservative_protection",
                    Toggle("next-structure-conservative", options.conservativeReferenceProtection,
                        on => Edit(o => o.conservativeReferenceProtection = on)),
                    "structure_conservative_protection_desc", advanced: true));
                settings.Add(protection);
            }

            void AddSub(VisualElement body, string labelKey, string name, bool value, Action<bool> edit,
                string description, bool enabled)
            {
                var row = Row(labelKey, Toggle(name, value, edit), description, advanced: true);
                row.SetEnabled(enabled);
                body.Add(row);
            }

            string MemoryLabel(float value) => value <= 0f
                ? T("structure_texture_memory_none")
                : F("structure_mb_value", Mathf.RoundToInt(value));

            void Edit(Action<OptimizationOptions> edit)
            {
                session.EditPageOptimization(T("structure"), edit);
                notifyChanged();
            }
        }
    }
}
