using System;
using System.Linq;
using SHIKI.UI;
using UnityEngine;
using UnityEngine.UIElements;
using static AvatarTransmute.NextConversionUi;
using static AvatarTransmute.NextUi;
using SHIKI.AvatarOptimization;

namespace AvatarTransmute
{
    internal static class NextReducePage
    {
        internal const int TargetFallbackUpperBound = 1000000;

        internal static int TargetUpperBound(long totalTriangles) =>
            totalTriangles > 0
                ? (int)Math.Min(int.MaxValue, totalTriangles)
                : TargetFallbackUpperBound;

        internal static int ClampTarget(int value, long totalTriangles) =>
            Mathf.Clamp(value, 1, TargetUpperBound(totalTriangles));

        internal static void ApplyTarget(OptimizationOptions options, int mode, int value, long totalTriangles)
        {
            if (options == null) return;
            int target = ClampTarget(value, totalTriangles);
            if (mode >= 2)
            {
                options.decimateTargetTriangles = target;
                options.decimateAutoAdjust = true;
            }
            else options.targetTriangles = target;
        }

        internal static void Build(VisualElement root, AvatarTransmuteSession session, bool advanced,
            Action changed, Action generate, Action useCopy, Action refresh, bool indexOnly = false)
        {
            var settings = NextOptimizationPreview.AttachPage(root, session, NextOptimizationPreviewMode.Original,
                out var sharedPreview, indexOnly).Settings;
            var decimationPreview = !indexOnly && sharedPreview != null
                ? session.AttachDecimationPreview(sharedPreview)
                : null;
            var onChanged = changed;
            Action notifyChanged = () =>
            {
                sharedPreview?.SettingsChanged();
                decimationPreview?.RequestRefresh();
                onChanged?.Invoke();
            };
            decimationPreview?.RequestRefresh(debounce: false);

            BuildSettings();

            void LocalRefresh()
            {
                if (indexOnly)
                {
                    refresh?.Invoke();
                    return;
                }
                settings.Clear();
                BuildSettings();
                settings.Query<VisualElement>(className: "at-next__advanced")
                    .ForEach(row => row.style.display = advanced ? DisplayStyle.Flex : DisplayStyle.None);
            }

            void BuildSettings()
            {
                var options = session.PageOptimization;
                bool decimate = options.reducePolygons && options.decimatePolygons;
                bool performance = decimate && options.decimatePerformancePriority;
                bool appearance = options.reducePolygons && options.appearanceAwareReduction && !options.decimatePolygons;
                int mode = !options.reducePolygons ? 0 : appearance ? 1 : performance ? 3 : 2;
                bool ratioMode = mode == 2 && !options.decimateAutoAdjust;
                long totalTriangles = TotalTriangles(session);
                int targetUpperBound = TargetUpperBound(totalTriangles);
                int target = ClampTarget(mode >= 2
                    ? options.decimateTargetTriangles
                    : options.targetTriangles, totalTriangles);

                var head = Box("at-next__conversion-head");
                Heading(head, T("reduce"), T("desc_reduce"));
                bool blockedByOutfits = session.OptimizeCopyRequiresFinalize;
                var create = Button("reduce_create", generate, ShikiButtonVariant.Primary);
                create.name = "next-reduce-create";
                create.SetEnabled(session.Avatar != null && !blockedByOutfits);
                head.Add(create);
                settings.Add(head);
                if (blockedByOutfits)
                {
                    var guidance = NextMaFinalizeUi.BuildGuidance(session, "optimize_copy_ma_outfits_required", null,
                        "next-reduce-ma-finalize-guidance", null, refresh, "next-reduce-ma-finalize-button");
                    if (guidance != null) settings.Add(guidance);
                }

                var card = Surface();
                card.AddToClassList("at-next__form");
                card.AddToClassList("at-next__reduce-form");
                settings.Add(card);

                var method = new ShikiSegmented(
                    new[]
                    {
                        T("reduce_none"), T("reduce_appearance"), T("reduce_standard"), T("reduce_performance")
                    }, mode)
                { name = "next-reduce-method" };
                method.AddToClassList("at-next__reduce-method");
                method.style.flexGrow = 1;
                method.style.width = Length.Percent(100);
                method.RegisterValueChangedCallback(evt =>
                {
                    Edit(o =>
                    {
                        o.reducePolygons = evt.newValue != 0;
                        o.appearanceAwareReduction = evt.newValue == 1;
                        o.decimatePolygons = evt.newValue >= 2;
                        o.decimatePerformancePriority = evt.newValue == 3;
                        if (evt.newValue >= 2) o.decimateAutoAdjust = true;
                    });
                    if (evt.newValue == 0) session.SetSceneDecimatePreview(false);
                    LocalRefresh();
                });
                card.Body.Add(Row("reduce_method", method, "reduce_method_desc"));
                if (mode == 3)
                    card.Body.Add(Text(T("reduce_performance_desc"), "at-next__conversion-note"));

                var value = Text(target.ToString("N0"), "at-next__limit-value");
                int sliderMaximum = Mathf.Max(2, targetUpperBound);
                var slider = new ShikiSlider(1, sliderMaximum, 1f, target) { name = "next-reduce-target" };
                slider.AddToClassList("at-next__limit-slider");
                slider.NumberField.name = "next-reduce-target-number";
                var sliderControl = Box("at-next__limit");
                sliderControl.Add(slider);
                sliderControl.Add(value);
                bool targetEnabled = mode != 0 && !ratioMode;
                slider.SetEnabled(targetEnabled);
                sliderControl.SetEnabled(targetEnabled);
                sliderControl.EnableInClassList("at-next__limit--disabled", !targetEnabled);
                string targetHint = mode == 0 ? T("reduce_target_disabled_hint")
                    : mode == 1 ? T("reduce_target_desc")
                    : mode == 3 ? T("reduce_target_performance_desc")
                    : ratioMode ? T("reduce_ratio_mode_desc")
                    : T("reduce_target_standard_desc");
                slider.RangeControl.tooltip = targetHint;
                sliderControl.tooltip = targetHint;
                slider.RegisterValueChangedCallback(evt =>
                {
                    int next = Mathf.Clamp(Mathf.RoundToInt(evt.newValue), 1, targetUpperBound);
                    if (!Mathf.Approximately(evt.newValue, next))
                        slider.SetValueWithoutNotify(next);
                    value.text = next.ToString("N0");
                    Edit(o => ApplyTarget(o, mode, next, totalTriangles));
                });
                card.Body.Add(Row("reduce_target", sliderControl));

                var sceneSwitch = Toggle("next-reduce-scene", session.SceneDecimatePreviewActive, on =>
                {
                    session.SetSceneDecimatePreview(on);
                    notifyChanged();
                    LocalRefresh();
                });
                bool previewPossible = session.Avatar != null && mode != 0;
                sceneSwitch.SetEnabled(previewPossible);
                sceneSwitch.tooltip = previewPossible ? T("reduce_scene_desc") : T("reduce_scene_unavailable_reduction");
                card.Body.Add(Row("reduce_scene", sceneSwitch));
                if (session.SceneDecimatePreviewActive && !string.IsNullOrEmpty(session.SceneDecimatePreviewSummary))
                    card.Body.Add(Text(session.SceneDecimatePreviewSummary, "at-next__conversion-note"));

                if (session.Avatar != null && mode != 0 && !indexOnly)
                {
                    var estimate = new ShikiCard(T("reduce_estimate"));
                    var stats = Box("at-next__stats");
                    stats.AddToClassList("at-next__stats--grid");
                    Stat(stats, "reduce_now", TotalTriangles(session).ToString("N0"));
                    if (mode >= 2 && session.EligibilityKey == null)
                    {
                        // Calculate is read-only; it only estimates the surviving triangles.
                        bool distribute = performance || options.decimateAutoAdjust;
                        var plan = DecimateTargetPlanner.Calculate(session.Avatar, options, distribute);
                        Stat(stats, "reduce_estimated", plan.estimatedTriangles.ToString("N0"),
                            F("reduce_protected_note", plan.protectedIds.Count));
                    }
                    else if (mode == 1)
                        Stat(stats, "reduce_estimated",
                            ClampTarget(options.targetTriangles, totalTriangles).ToString("N0"),
                            T("reduce_estimated_note"));
                    estimate.Body.Add(stats);
                    settings.Add(estimate);
                }

                if (session.Avatar != null && !indexOnly && decimationPreview != null)
                    settings.Add(new NextDecimationPreviewCard(decimationPreview));

                var copy = session.LastCopy;
                if (copy != null && copy.avatar && copy.before != null && copy.after != null)
                {
                    var result = new ShikiCard(T("reduce_result"));
                    result.AddToClassList("at-next__previous");
                    var use = Button("reduce_use_copy", useCopy);
                    use.name = "next-reduce-use-copy";
                    result.HeaderActions.Add(use);
                    var stats = Box("at-next__stats");
                    stats.AddToClassList("at-next__stats--grid");
                    Stat(stats, "triangles", F("reduce_from_to", copy.before.triangles.ToString("N0"),
                        copy.after.triangles.ToString("N0")));
                    Stat(stats, "reduce_bones", F("reduce_from_to", copy.before.bones.ToString("N0"),
                        copy.after.bones.ToString("N0")));
                    Stat(stats, "reduce_textures", F("reduce_from_to",
                        Megabytes(copy.before.textureBytesEstimate), Megabytes(copy.after.textureBytesEstimate)));
                    Stat(stats, "renderer_count", F("reduce_from_to", copy.before.renderers.ToString("N0"),
                        copy.after.renderers.ToString("N0")));
                    result.Body.Add(stats);
                    settings.Add(result);
                }

                var cleanup = new ShikiCard(T("reduce_cleanup"), T("reduce_cleanup_desc"));
                cleanup.AddToClassList("at-next__advanced");
                var quality = new ShikiSelect(
                    new[] { T("reduce_quality_fast"), T("reduce_quality_balanced"), T("reduce_quality_high") },
                    (int)options.decimationQualityMode) { name = "next-reduce-quality" };
                quality.RegisterValueChangedCallback(evt =>
                    Edit(o => o.decimationQualityMode = (DecimationQualityMode)evt.newValue));
                quality.SetEnabled(mode != 0);
                cleanup.Body.Add(Row("reduce_quality", quality, "reduce_quality_desc", advanced: true));

                var ratioToggle = Toggle("next-reduce-ratio", ratioMode, on =>
                {
                    Edit(o => o.decimateAutoAdjust = !on);
                    LocalRefresh();
                });
                ratioToggle.SetEnabled(mode == 2);
                ratioToggle.tooltip = T("reduce_ratio_mode_desc");
                cleanup.Body.Add(Row("reduce_ratio_mode", ratioToggle, "reduce_ratio_mode_desc", advanced: true));

                int ratioPercent = Mathf.RoundToInt(Mathf.Clamp(options.decimateRatio, 0.05f, 1f) * 100f);
                var ratioValue = Text(ratioPercent + "%", "at-next__limit-value");
                var ratioSlider = new ShikiSlider(5, 100, 1, ratioPercent) { name = "next-reduce-ratio-value" };
                ratioSlider.AddToClassList("at-next__limit-slider");
                ratioSlider.NumberField.style.display = DisplayStyle.None;
                var ratioControl = Box("at-next__limit");
                ratioControl.Add(ratioSlider);
                ratioControl.Add(ratioValue);
                bool ratioEnabled = mode == 2 && ratioMode;
                ratioSlider.SetEnabled(ratioEnabled);
                ratioControl.SetEnabled(ratioEnabled);
                ratioControl.EnableInClassList("at-next__limit--disabled", !ratioEnabled);
                ratioControl.tooltip = T("reduce_ratio_mode_desc");
                ratioSlider.RegisterValueChangedCallback(evt =>
                {
                    int next = Mathf.RoundToInt(evt.newValue);
                    ratioValue.text = next + "%";
                    Edit(o => o.decimateRatio = Mathf.Clamp(next / 100f, 0.05f, 1f));
                });
                cleanup.Body.Add(Row("reduce_ratio_value", ratioControl, advanced: true));

                cleanup.Body.Add(Row("reduce_hidden_objects", Toggle("next-reduce-hidden", options.removeHiddenObjects,
                    on => Edit(o => o.removeHiddenObjects = on)), "reduce_hidden_objects_desc"));
                cleanup.Body.Add(Row("reduce_compact", Toggle("next-reduce-compact", options.compactMeshes,
                    on => Edit(o => o.compactMeshes = on))));
                cleanup.Body.Add(Row("reduce_blendshapes", Toggle("next-reduce-blendshapes",
                    options.preserveBlendShapesDuringOptimization, on => Edit(o => o.preserveBlendShapesDuringOptimization = on)),
                    "reduce_blendshapes_desc"));
                cleanup.Body.Add(Row("reduce_trim_bones", Toggle("next-reduce-trim", options.trimUnusedSkinBones,
                    on => Edit(o => o.trimUnusedSkinBones = on)), "reduce_trim_bones_desc"));
                var sizeOptions = new[] { 512, 1024, 2048, 4096 };
                if (!sizeOptions.Contains(options.maxTextureSize))
                    sizeOptions = sizeOptions.Append(options.maxTextureSize).OrderBy(n => n).ToArray();
                var sizeSelect = new ShikiSelect(sizeOptions.Select(n => n.ToString()),
                    Array.IndexOf(sizeOptions, options.maxTextureSize)) { name = "next-reduce-texture-size" };
                sizeSelect.RegisterValueChangedCallback(evt => Edit(o => o.maxTextureSize = sizeOptions[evt.newValue]));
                sizeSelect.SetEnabled(options.resizeTextures);
                var resize = Toggle("next-reduce-resize", options.resizeTextures, on =>
                {
                    Edit(o => o.resizeTextures = on);
                    sizeSelect.SetEnabled(on);
                });
                cleanup.Body.Add(Row("reduce_resize_textures", resize, advanced: true));
                cleanup.Body.Add(Row("mat_texture_size", sizeSelect, advanced: true));
                cleanup.Body.Add(Row("reduce_seams", Toggle("next-reduce-seams", options.decimatePreserveSeams,
                    on => Edit(o => o.decimatePreserveSeams = on)), advanced: true));
                cleanup.Body.Add(Row("reduce_seams_cluster", Toggle("next-reduce-seams-cluster", options.clusterPreserveSeams,
                    on => Edit(o => o.clusterPreserveSeams = on)), advanced: true));
                cleanup.Body.Add(Row("reduce_ndmf_pc", Toggle("next-reduce-ndmf-pc", options.ndmfPcPlatform,
                    on => Edit(o => o.ndmfPcPlatform = on)), "reduce_ndmf_pc_desc", advanced: true));
                cleanup.Body.Add(Row("reduce_folder", Field("next-reduce-folder", options.outputFolder,
                    v => Edit(o => o.outputFolder = v)), "reduce_folder_desc", advanced: true));
                settings.Add(cleanup);
            }

            void Edit(Action<OptimizationOptions> edit)
            {
                session.EditPageOptimization(T("reduce"), edit);
                notifyChanged();
            }
        }

        private static long TotalTriangles(AvatarTransmuteSession session)
        {
            long total = 0;
            foreach (var renderer in session.PageRenderers())
            {
                var mesh = AvatarAnalyzer.MeshOf(renderer);
                if (!mesh) continue;
                for (int i = 0; i < mesh.subMeshCount; i++)
                    if (mesh.GetTopology(i) == MeshTopology.Triangles) total += mesh.GetIndexCount(i) / 3;
            }
            return total;
        }
    }
}
