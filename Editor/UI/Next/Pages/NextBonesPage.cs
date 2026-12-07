using System;
using SHIKI.UI;
using UnityEngine.UIElements;
using static AvatarTransmute.NextConversionUi;
using static AvatarTransmute.NextUi;

namespace AvatarTransmute
{
    internal static class NextBonesPage
    {
        internal static void Build(VisualElement root, AvatarTransmuteSession session, bool advanced,
            Action changed, Action refresh, bool indexOnly = false)
        {
            var settings = NextOptimizationPreview.AttachPage(root, session, NextOptimizationPreviewMode.Bones,
                out var sharedPreview, indexOnly).Settings;
            var onChanged = changed;
            Action notifyChanged = () => { sharedPreview?.SettingsChanged(); onChanged?.Invoke(); };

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
                Heading(settings, T("bones"), T("desc_bones"), T("safety_note"));

                var card = Surface();
                card.AddToClassList("at-next__form");
                var modeSelect = new ShikiSelect(
                    new[] { T("bones_keep"), T("bones_auto"), T("bones_reduce"), T("bones_selected") },
                    (int)options.boneMergeMode) { name = "next-bone-mode" };
                modeSelect.RegisterValueChangedCallback(evt =>
                {
                    Edit(o => o.boneMergeMode = (BoneMergeMode)evt.newValue);
                    LocalRefresh();
                });
                card.Body.Add(Row("bones_mode", modeSelect, "bones_mode_desc"));
                if (options.boneMergeMode == BoneMergeMode.Keep)
                    card.Body.Add(Text(T("bones_keep_hint"), "at-next__conversion-note"));
                else
                {
                    var ratio = Text(UnityEngine.Mathf.RoundToInt(options.boneRemainingRatio * 100) + "%",
                        "at-next__limit-value");
                    var ratioSlider = new ShikiSlider(0.1f, 1f, 0.05f, options.boneRemainingRatio)
                    { name = "next-bone-ratio" };
                    ratioSlider.AddToClassList("at-next__limit-slider");
                    ratioSlider.NumberField.style.display = DisplayStyle.None;
                    ratioSlider.RegisterValueChangedCallback(evt =>
                    {
                        ratio.text = UnityEngine.Mathf.RoundToInt(evt.newValue * 100) + "%";
                        Edit(o => o.boneRemainingRatio = evt.newValue);
                    });
                    var ratioControl = Box("at-next__limit");
                    ratioControl.Add(ratioSlider);
                    ratioControl.Add(ratio);
                    card.Body.Add(Row("bones_ratio", ratioControl, "bones_ratio_desc"));
                    if (options.boneMergeMode == BoneMergeMode.Auto)
                    {
                        var weight = Text(options.boneAutoMaxAverageWeight.ToString("0.###"), "at-next__limit-value");
                        var weightSlider = new ShikiSlider(0.01f, 0.3f, 0.01f, options.boneAutoMaxAverageWeight)
                        { name = "next-bone-weight" };
                        weightSlider.AddToClassList("at-next__limit-slider");
                        weightSlider.NumberField.style.display = DisplayStyle.None;
                        weightSlider.RegisterValueChangedCallback(evt =>
                        {
                            weight.text = evt.newValue.ToString("0.###");
                            Edit(o => o.boneAutoMaxAverageWeight = evt.newValue);
                        });
                        var weightControl = Box("at-next__limit");
                        weightControl.Add(weightSlider);
                        weightControl.Add(weight);
                        card.Body.Add(Row("bones_weight", weightControl, "bones_weight_desc"));
                    }
                }
                settings.Add(card);

                if (options.boneMergeMode == BoneMergeMode.SelectedToParent)
                {
                    var picked = new ShikiCard(T("bones_selected"), T("bones_selected_desc"));
                    var add = Button("bones_add_selected", () =>
                    {
                        session.AddSelectedBonePaths();
                        notifyChanged();
                        LocalRefresh();
                    });
                    add.SetEnabled(session.Avatar != null);
                    picked.Body.Add(add);
                    var paths = options.selectedBoneMergePaths;
                    if (paths == null || paths.Count == 0)
                        picked.Body.Add(Text(T("bones_none_selected"), "at-next__data-empty"));
                    else
                        foreach (var path in paths.ToArray())
                        {
                            var line = Box("at-next__bone-path");
                            line.Add(Cell(path, null));
                            var remove = Button("bones_remove_path", () =>
                            {
                                Edit(o => o.selectedBoneMergePaths?.Remove(path));
                                LocalRefresh();
                            }, ShikiButtonVariant.Ghost, "x");
                            remove.name = "next-bone-remove-" + path.GetHashCode().ToString("x8");
                            line.Add(remove);
                            picked.Body.Add(line);
                        }
                    settings.Add(picked);
                }

                var targets = new ShikiCard(T("bones_targets"));
                targets.AddToClassList("at-next__conversion-card");
                targets.Body.Add(Row("bones_outfit", Toggle("next-bones-outfit", options.autoBoneMergeOutfitOnly,
                    on => Edit(o => o.autoBoneMergeOutfitOnly = on)), "bones_outfit_desc"));
                if (!options.autoBoneMergeOutfitOnly)
                    targets.Body.Add(new ShikiAlert(ShikiAlertVariant.Warning, T("bones_outfit_warning"), null));
                var unsafeToggle = Toggle("next-bones-unsafe", options.allowUnsafeBodyBoneMerge, on =>
                {
                    Edit(o => o.allowUnsafeBodyBoneMerge = on);
                    LocalRefresh();
                });
                targets.Body.Add(Row("bones_unsafe", unsafeToggle, "bones_unsafe_desc"));
                if (options.allowUnsafeBodyBoneMerge)
                    targets.Body.Add(new ShikiAlert(ShikiAlertVariant.Danger, T("bones_unsafe_warning"), null));
                settings.Add(targets);

                var safety = new ShikiCard(T("bones_safety"));
                safety.Body.Add(Row("bones_protect_humanoid", description: "bones_protect_humanoid_note"));
                safety.Body.Add(Row("bones_protect_physics", Toggle("next-bones-physics", options.preservePhysicsBones,
                    on => Edit(o => o.preservePhysicsBones = on))));
                safety.Body.Add(Row("bones_protect_constraints", Toggle("next-bones-constraints", options.preserveConstraintBones,
                    on => Edit(o => o.preserveConstraintBones = on))));
                safety.Body.Add(Row("bones_protect_animated", Toggle("next-bones-animated", options.preserveAnimatedBones,
                    on => Edit(o => o.preserveAnimatedBones = on))));
                safety.Body.Add(Row("bones_protect_branches", Toggle("next-bones-branches", options.preserveBranchingBones,
                    on => Edit(o => o.preserveBranchingBones = on))));
                safety.Body.Add(Row("bones_remove_transforms", Toggle("next-bones-remove", options.removeMergedBoneTransforms,
                    on => Edit(o => o.removeMergedBoneTransforms = on)), "bones_remove_transforms_desc"));
                settings.Add(safety);

                var preview = new ShikiCard(T("bones_preview_title"));
                var run = Button("bones_preview", () =>
                {
                    if (sharedPreview == null || !sharedPreview.RequestBonePreviewNow())
                        session.RefreshBonePreview();
                    notifyChanged();
                    LocalRefresh();
                });
                run.name = "next-bones-preview";
                run.SetEnabled(session.Avatar != null && session.EligibilityKey == null &&
                    options.boneMergeMode != BoneMergeMode.Keep);
                var clear = Button("bones_preview_clear", () =>
                {
                    session.ClearBonePreview();
                    LocalRefresh();
                }, ShikiButtonVariant.Ghost);
                clear.SetEnabled(session.LastBonePreview != null);
                preview.HeaderActions.Add(run);
                preview.HeaderActions.Add(clear);
                var bonePreview = session.LastBonePreview;
                if (bonePreview == null)
                    preview.Body.Add(Text(T("bones_preview_empty"), "at-next__data-empty"));
                else
                {
                    if (session.LastBonePreviewKey != session.OptimizationSettingsKey())
                        preview.Body.Add(Text(T("page_stale"), "at-next__conversion-note"));
                    var stats = Box("at-next__stats");
                    stats.AddToClassList("at-next__stats--grid");
                    Stat(stats, "bones_preview_bones", F("reduce_from_to", bonePreview.skinBones.ToString("N0"),
                        bonePreview.estimatedBones.ToString("N0")));
                    Stat(stats, "bones_preview_plan", F("bones_preview_counts", bonePreview.safeCandidates,
                        bonePreview.plannedMerges));
                    preview.Body.Add(stats);
                    foreach (var line in bonePreview.merges)
                        preview.Body.Add(Text("• " + line, "at-next__conversion-note"));
                    foreach (var note in bonePreview.notes)
                        preview.Body.Add(Text(note, "at-next__conversion-note"));
                }
                settings.Add(preview);
            }

            if (!indexOnly)
            {
                void OnPreviewResultsChanged() => LocalRefresh();
                session.PreviewResultsChanged += OnPreviewResultsChanged;
                settings.RegisterCallback<UnityEngine.UIElements.DetachFromPanelEvent>(_ =>
                    session.PreviewResultsChanged -= OnPreviewResultsChanged);
            }
            void Edit(Action<OptimizationOptions> edit)
            {
                session.EditPageOptimization(T("bones"), edit);
                notifyChanged();
            }
        }
    }
}
