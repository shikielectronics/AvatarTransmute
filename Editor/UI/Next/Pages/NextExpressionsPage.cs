using System;
using System.Collections.Generic;
using System.Linq;
using SHIKI.UI;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using static AvatarTransmute.NextConversionUi;
using static AvatarTransmute.NextUi;

namespace AvatarTransmute
{
    internal sealed class NextExpressionsPage
    {
        private string selected = "happy";
        private NextExpressionPreview inlinePreview;
        private NextExpressions dataCache;
        private VrcCustomExpressionScan customScan;
        private GameObject customScanAvatar;
        private string customScanKey;
        private AnimationClip[] clipCatalogClips;
        private ExpressionClipChoice[] clipCatalogChoices;
        private NextIncrementalPreviewRunner<ExpressionClipChoice[]> clipCatalogRunner;
        private Action clipCatalogRefresh;
        private bool indexOnlyBuild;

        internal void DisposePreview()
        {
            inlinePreview?.Dispose();
            inlinePreview = null;
            dataCache = null;
            customScan = null;
            customScanAvatar = null;
            customScanKey = null;
            clipCatalogRefresh = null;
            clipCatalogRunner?.Dispose();
            clipCatalogRunner = null;
            clipCatalogClips = null;
            clipCatalogChoices = null;
        }

        internal void Build(VisualElement root, AvatarTransmuteSession session, bool advanced, Action changed, bool indexOnly = false)
        {
            DisposePreview();
            root.Clear();
            indexOnlyBuild = indexOnly;
            var head = Box("at-next__conversion-head");
            Heading(head, T("expressions"), T("desc_expressions"));
            var auto = new ShikiButton(T("exp_run_auto"));
            auto.SetEnabled(session.Avatar != null);
            head.Add(auto);
            root.Add(head);

            if (!session.Avatar)
            {
                var empty = Surface();
                empty.Body.Add(Text(T("page_choose_avatar"), "at-next__data-empty"));
                root.Add(empty);
                return;
            }

            bool bothEyeBones = AutomaticAssignment.HasBothEyeBones(session.Avatar);
            var pageOptions = session.PageOptions;
            var perfectSyncCard = Surface();
            Label psStatusLabel = null;
            VisualElement psConflictHost = null;
            void RefreshPerfectSyncStatus()
            {
                if (indexOnly) return;
                var effectiveOptions = JsonUtility.FromJson<VrmExportOptions>(session.PreviewExportSettings());
                effectiveOptions.ApplyFixedMaterialLightingPolicy();
                ExpressionAssignmentStatus.NormalizeLists(effectiveOptions);
                if (effectiveOptions.preserveImportedVrmData)
                    ImportedVrmAdapter.Prepare(session.Avatar, effectiveOptions, new AvatarReport());
                var psPlan = PerfectSyncMapper.Build(session.Avatar, effectiveOptions.perfectSyncAllowSynthesis);
                if (psStatusLabel != null)
                    psStatusLabel.text = F("exp_perfect_sync_status", psPlan.ExactCount, psPlan.SynthesizedCount);
                if (psConflictHost != null)
                {
                    psConflictHost.Clear();
                    foreach (var conflict in PerfectSyncMapper.FindEmptyCustomConflicts(session.Avatar, effectiveOptions, psPlan))
                    {
                        var note = Text(conflict.message, "at-next__conversion-note");
                        note.name = "next-perfect-sync-conflict-" + conflict.path;
                        psConflictHost.Add(note);
                    }
                }
            }
            var synthToggle = Toggle("next-perfect-sync-synth", pageOptions.perfectSyncAllowSynthesis, value =>
            {
                session.EditPageSettings(T("expressions"), o => o.perfectSyncAllowSynthesis = value);
                RefreshPerfectSyncStatus();
                changed();
            });
            var synthRow = Row("exp_perfect_sync_synth", synthToggle, "exp_perfect_sync_synth_desc", advanced: true);
            synthRow.SetEnabled(pageOptions.exportPerfectSync);
            var psToggle = Toggle("next-perfect-sync", pageOptions.exportPerfectSync, value =>
            {
                session.EditPageSettings(T("expressions"), o => o.exportPerfectSync = value);
                synthRow.SetEnabled(value);
                RefreshPerfectSyncStatus();
                changed();
            });
            perfectSyncCard.Body.Add(Row("exp_perfect_sync", psToggle, "exp_perfect_sync_desc"));
            if (advanced) perfectSyncCard.Body.Add(synthRow);
            if (!indexOnly)
            {
                psStatusLabel = Text("", "at-next__conversion-note");
                psConflictHost = new VisualElement();
                psConflictHost.name = "next-perfect-sync-conflicts";
                perfectSyncCard.Body.Add(psStatusLabel);
                perfectSyncCard.Body.Add(psConflictHost);
                RefreshPerfectSyncStatus();
            }
            root.Add(perfectSyncCard);

            var split = Box("at-next__expression-split");
            var list = Surface();
            list.AddToClassList("at-next__expression-list");
            list.Body.AddToClassList("at-next__data-body");
            var toolbar = Box("at-next__data-toolbar");
            list.Body.Add(toolbar);
            string query = "";
            var presetList = new ShikiScrollArea();
            presetList.AddToClassList("at-next__expression-presets");
            list.Body.Add(presetList);
            split.Add(list);

            var editor = new ShikiCard("");
            editor.AddToClassList("at-next__expression-editor");
            var titleGroup = editor.Header.Q(className: "shiki-card__title-group");
            var badge = new ShikiBadge("");
            titleGroup.Add(badge);
            // The header stays pinned while the body moves into a scroll area, so a long binding list
            // scrolls inside the card instead of stretching the row past the preview card.
            var editorScroll = new ShikiScrollArea();
            editorScroll.AddToClassList("at-next__expression-editor-scroll");
            editor.Body.RemoveFromHierarchy();
            editorScroll.Add(editor.Body);
            editor.Add(editorScroll);
            split.Add(editor);
            var preview = new ShikiCard(T("page_preview"));
            preview.AddToClassList("at-next__expression-preview");
            const int afterMode = 1;
            var mode = new ShikiSegmented(new[] { T("exp_preview_before"), T("exp_preview_after") }, afterMode);
            mode.AddToClassList("at-next__expression-preview-mode");
            preview.HeaderActions.Add(mode);
            var previewStage = Box("at-next__expression-preview-stage");
            var previewState = Text("", "at-next__expression-preview-state");
            var gazeState = Text("", "at-next__conversion-note");
            gazeState.style.display = DisplayStyle.None;
            var previewCanvas = new IMGUIContainer();
            previewCanvas.AddToClassList("at-next__expression-preview-canvas");
            previewStage.Add(previewCanvas);
            previewStage.Add(previewState);
            // Index-only builds never attach to a panel, so constructing the live preview (which
            // Instantiates an avatar clone and allocates a PreviewRenderUtility in Sync) would leak.
            if (!indexOnly)
            {
                inlinePreview = new NextExpressionPreview(previewCanvas, previewState);
                inlinePreview.SetAfter(mode.value == afterMode);
            }
            preview.Body.Add(previewStage);
            preview.Body.Add(Text(T("exp_preview_controls"), "at-next__conversion-note"));
            preview.Body.Add(gazeState);
            var strength = new ShikiSlider(0, 100, 1, 100) { name = "next-expression-preview-strength" };
            strength.RegisterValueChangedCallback(evt => inlinePreview?.SetStrength(Mathf.RoundToInt(evt.newValue)));
            var strengthRow = Row("exp_preview_strength", strength);
            strengthRow.AddToClassList("at-next__expression-preview-strength");
            preview.Body.Add(strengthRow);
            var previewButton = Button("exp_open_preview", () => session.OpenExpressionPreview(selected), ShikiButtonVariant.Ghost);
            previewButton.AddToClassList("at-next__expression-preview-link");
            preview.Body.Add(previewButton);
            mode.RegisterValueChangedCallback(evt => inlinePreview?.SetAfter(evt.newValue == afterMode));
            split.Add(preview);
            root.Add(split);
            // The preview card keeps its natural height (align-self: flex-start); the list and editor follow it.
            preview.RegisterCallback<GeometryChangedEvent>(evt =>
                SyncExpressionColumnHeights(evt.newRect.height, list, editor, IsCompactExpressionLayout(split)));
            var customHost = Box("at-next__custom-expressions");
            root.Add(customHost);
            var presetButtons = new System.Collections.Generic.Dictionary<string, (ShikiButton Button, VisualElement Dot, string Label, string Group)>(StringComparer.Ordinal);
            var groupHeaders = new Dictionary<string, VisualElement>(StringComparer.Ordinal);
            var renderedPresetOrder = new List<string>();
            VisualElement presetEmptyLabel = null;
            var presetSearch = Search("exp_search", toolbar, value => { query = value; ApplyPresetFilter(); });
            var createCustom = new ShikiIconButton(T("exp_create_custom"), "plus", CreateCustomExpression)
            {
                name = "next-expression-add"
            };
            toolbar.Add(createCustom);
            auto.clicked += () =>
            {
                session.AssignExpressionsAutomatically(T("expressions"));
                dataCache = null;
                inlinePreview?.ResetSourceSnapshots();
                changed();
                Render();
            };
            Render();

            void ApplyPresetFilter()
            {
                int visibleCount = 0;
                foreach (var pair in presetButtons)
                {
                    bool visible = Matches(query, pair.Key, pair.Value.Label);
                    pair.Value.Button.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;
                    if (visible) visibleCount++;
                }
                foreach (var pair in groupHeaders)
                {
                    bool visible = presetButtons.Any(item => string.Equals(item.Value.Group, pair.Key,
                        StringComparison.Ordinal) && item.Value.Button.style.display == DisplayStyle.Flex);
                    pair.Value.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;
                }
                if (presetEmptyLabel != null)
                    presetEmptyLabel.style.display = visibleCount == 0 ? DisplayStyle.Flex : DisplayStyle.None;
            }

            ExpressionPresetAvailabilityState PresetState(NextExpressionPreset item) =>
                ExpressionAssignmentStatus.Availability(item.Name, item.Assigned, item.Excluded,
                    item.Source == "exp_ambiguous", bothEyeBones);

            string FirstNote(NextExpressionPreset item) => item.Notes?
                .Where(note => note != null && note.severity != Severity.Info)
                .Select(note => note.message)
                .FirstOrDefault(message => !string.IsNullOrWhiteSpace(message));

            string StatusText(NextExpressionPreset item)
            {
                switch (PresetState(item))
                {
                    case ExpressionPresetAvailabilityState.Assigned: return T(item.Source);
                    case ExpressionPresetAvailabilityState.Ambiguous: return T("exp_ambiguous");
                    case ExpressionPresetAvailabilityState.BoneGaze: return T("exp_bone_gaze");
                    case ExpressionPresetAvailabilityState.DefaultPose: return T("preset_neutral");
                    case ExpressionPresetAvailabilityState.Excluded: return T("exp_excluded");
                    default: return T("exp_unassigned");
                }
            }

            string StatusTooltip(NextExpressionPreset item, bool hasClips)
            {
                var state = PresetState(item);
                string text = StatusText(item);
                string detail = FirstNote(item);
                if (state == ExpressionPresetAvailabilityState.Ambiguous)
                    return string.IsNullOrEmpty(detail) ? text : text + "\n" + detail;
                if (state != ExpressionPresetAvailabilityState.Missing) return text;
                string guidance = ExpressionAssignmentStatus.AvailabilityGuidance(item.Name, bothEyeBones, hasClips);
                return string.IsNullOrEmpty(detail)
                    ? text + "\n" + guidance
                    : text + "\n" + detail + "\n" + guidance;
            }

            void StyleDot(VisualElement dot, NextExpressionPreset item)
            {
                var state = PresetState(item);
                dot.EnableInClassList("at-next__expression-dot--assigned",
                    state == ExpressionPresetAvailabilityState.Assigned ||
                    state == ExpressionPresetAvailabilityState.BoneGaze ||
                    state == ExpressionPresetAvailabilityState.DefaultPose);
                dot.EnableInClassList("at-next__expression-dot--warning",
                    state == ExpressionPresetAvailabilityState.Ambiguous ||
                    state == ExpressionPresetAvailabilityState.Missing);
                dot.EnableInClassList("at-next__expression-dot--excluded",
                    state == ExpressionPresetAvailabilityState.Excluded);
            }

            void UpdatePresetIndicator(NextExpressionPreset item, bool hasClips)
            {
                if (item == null || !presetButtons.TryGetValue(item.Name, out var entry)) return;
                entry.Button.tooltip = StatusTooltip(item, hasClips);
                StyleDot(entry.Dot, item);
            }

            bool PresetListMatches(NextExpressionPreset[] items)
            {
                if (presetButtons.Count != items.Length ||
                    renderedPresetOrder.Count != items.Length) return false;
                for (int index = 0; index < items.Length; index++)
                {
                    var item = items[index];
                    if (!presetButtons.TryGetValue(item.Name, out var entry)) return false;
                    if (!string.Equals(entry.Label, PresetLabel(item.Name), StringComparison.Ordinal)) return false;
                    if (!string.Equals(entry.Group ?? "", item.Group ?? "", StringComparison.Ordinal))
                        return false;
                    if (!string.Equals(renderedPresetOrder[index], item.Name, StringComparison.Ordinal))
                        return false;
                }
                return true;
            }

            void RenderList(bool hasClips)
            {
                var items = dataCache.Presets
                    .OrderBy(p => string.IsNullOrEmpty(p.Group) ? 0 : 1)
                    .ThenBy(p => p.Group ?? "", StringComparer.OrdinalIgnoreCase)
                    .ThenBy(p => PresetOrder(p.Name))
                    .ThenBy(p => p.Name, StringComparer.Ordinal)
                    .ToArray();
                if (!PresetListMatches(items))
                {
                    presetButtons.Clear();
                    groupHeaders.Clear();
                    renderedPresetOrder.Clear();
                    presetEmptyLabel = null;
                    presetList.Clear();
                    string currentGroup = null;
                    foreach (var item in items)
                    {
                        if (!string.IsNullOrEmpty(item.Group) &&
                            !string.Equals(currentGroup, item.Group, StringComparison.Ordinal))
                        {
                            currentGroup = item.Group;
                            var header = Text(item.Group, "at-next__caption");
                            header.AddToClassList("at-next__expression-group");
                            header.pickingMode = PickingMode.Ignore;
                            groupHeaders[item.Group] = header;
                            presetList.Add(header);
                        }
                        string label = PresetLabel(item.Name);
                        string presetName = item.Name;
                        var button = new ShikiButton(label, ShikiButtonVariant.Ghost, onClick: () =>
                        {
                            selected = presetName;
                            Render();
                        });
                        button.AddToClassList("at-next__expression-preset");
                        if (item.Name == "blink") button.name = "next-expression-blink";
                        button.tooltip = StatusTooltip(item, hasClips);
                        var indicator = Box("at-next__expression-dot");
                        StyleDot(indicator, item);
                        indicator.pickingMode = PickingMode.Ignore;
                        button.Add(indicator);
                        if (!string.IsNullOrEmpty(item.SourceLabel))
                        {
                            var source = Text(item.SourceLabel, "at-next__expression-source");
                            source.pickingMode = PickingMode.Ignore;
                            button.Add(source);
                        }
                        presetList.Add(button);
                        presetButtons[item.Name] = (button, indicator, label, item.Group);
                        renderedPresetOrder.Add(item.Name);
                    }
                }
                if (presetEmptyLabel == null || !presetList.Contains(presetEmptyLabel))
                {
                    presetEmptyLabel = Text(T("page_no_matches"), "at-next__data-empty");
                    presetList.Add(presetEmptyLabel);
                }
                foreach (var item in items)
                {
                    if (!presetButtons.TryGetValue(item.Name, out var entry)) continue;
                    entry.Button.EnableInClassList("at-next__expression-preset--selected", selected == item.Name);
                    entry.Button.tooltip = StatusTooltip(item, hasClips);
                    StyleDot(entry.Dot, item);
                }
                ApplyPresetFilter();
            }

            VrcCustomExpressionScan CustomScan()
            {
                string key = session.PreviewExportSettings();
                if (customScan != null && customScanAvatar == session.Avatar && customScanKey == key)
                    return customScan;
                // The page options may have changed without a new options instance; drop any
                // scan cached for the export path so the list reflects the current settings.
                VrcCustomExpressionImporter.Invalidate(session.PageOptions);
                customScan = VrcCustomExpressionImporter.Analyze(session.Avatar, session.PageOptions);
                customScanAvatar = session.Avatar;
                customScanKey = key;
                return customScan;
            }

            void RenderCustomExpressions()
            {
                if (indexOnly) return;
                customHost.Clear();
                var card = Surface();
                card.Body.Add(Text(T("exp_custom_title"), "at-next__data-name"));
                card.Body.Add(Text(T("exp_custom_desc"), "at-next__conversion-note"));
                var scan = CustomScan();
                var candidates = scan.Candidates
                    .Where(candidate => candidate != null &&
                        !(candidate.IsFaceEmo && candidate.MappedPreset))
                    .ToList();
                if (candidates.Count == 0)
                    card.Body.Add(Text(T("exp_custom_empty"), "at-next__data-empty"));
                string currentGroup = null;
                foreach (var candidate in candidates)
                {
                    if (!string.IsNullOrEmpty(candidate.Group) &&
                        !string.Equals(currentGroup, candidate.Group, StringComparison.Ordinal))
                    {
                        currentGroup = candidate.Group;
                        var groupLabel = Text(candidate.Group, "at-next__caption");
                        groupLabel.AddToClassList("at-next__expression-group");
                        card.Body.Add(groupLabel);
                    }
                    bool manual = candidate.ExistingManual;
                    bool selected = manual || candidate.Enabled;
                    var line = Box("at-next__expression-binding");
                    var toggle = Toggle("next-custom-expression-" + candidate.Name, selected, value =>
                    {
                        session.EditPageSettings(T("expressions"), options =>
                        {
                            ExpressionAssignmentStatus.NormalizeLists(options);
                            options.excludedAutoExpressionPresets.RemoveAll(existing => existing == candidate.Name);
                            if (value)
                            {
                                VrcCustomExpressionImporter.RegisterCandidate(options, candidate);
                            }
                            else
                            {
                                options.excludedAutoExpressionPresets.Add(candidate.Name);
                                VrcCustomExpressionImporter.RemoveAutoBindings(options, candidate.Name);
                            }
                            VrcCustomExpressionImporter.Invalidate(options);
                        });
                        customScan = null;
                        dataCache = null;
                        changed();
                        Render();
                    });
                    toggle.SetEnabled(!manual);
                    toggle.tooltip = manual ? T("exp_custom_manual") : T("exp_custom_toggle");
                    line.Add(toggle);
                    var details = Cell(candidate.Label, F("exp_custom_name", candidate.Name));
                    details.tooltip = F("exp_custom_menu", candidate.MenuPath);
                    line.Add(details);
                    line.Add(Text(F("exp_custom_morphs", candidate.Bindings.Count), "at-next__conversion-note"));
                    if (!string.IsNullOrEmpty(candidate.SourceLabel))
                        line.Add(Text(candidate.SourceLabel, "at-next__expression-source"));
                    card.Body.Add(line);
                    card.Body.Add(Text(F("exp_custom_source_states",
                        string.IsNullOrEmpty(candidate.Source) ? candidate.ClipName : candidate.Source),
                        "at-next__conversion-note"));
                    if (candidate.Partial)
                        card.Body.Add(Text(T("exp_custom_partial"), "at-next__conversion-note"));
                    if (candidate.TimeVarying)
                        card.Body.Add(Text(T("exp_custom_time_varying"), "at-next__conversion-note"));
                    if (manual) card.Body.Add(Text(T("exp_custom_manual"), "at-next__conversion-note"));
                    else if (!candidate.Enabled)
                        card.Body.Add(Text(T("exp_custom_disabled"), "at-next__conversion-note"));
                }
                var diagnostics = scan.Findings.Where(finding =>
                    finding.code != null &&
                    finding.code.StartsWith("CUSTOM_EXPRESSION_", StringComparison.Ordinal) &&
                    finding.code != "CUSTOM_EXPRESSION_IMPORTED" &&
                    finding.code != "CUSTOM_EXPRESSION_SUMMARY" &&
                    finding.code != "CUSTOM_EXPRESSION_MANUAL_KEPT" &&
                    finding.code != "CUSTOM_EXPRESSION_DISABLED" &&
                    finding.code != "CUSTOM_EXPRESSION_NOT_EXPRESSION").ToArray();
                if (diagnostics.Length > 0)
                {
                    card.Body.Add(Text(T("exp_custom_diag_title"), "at-next__caption"));
                    foreach (var finding in diagnostics)
                    {
                        var note = Text(finding.message, "at-next__conversion-note");
                        note.tooltip = finding.path;
                        note.pickingMode = PickingMode.Position;
                        card.Body.Add(note);
                    }
                }
                customHost.Add(card);
            }

            void Render()
            {
                bothEyeBones = AutomaticAssignment.HasBothEyeBones(session.Avatar);
                RefreshPerfectSyncStatus();
                if (dataCache == null) dataCache = session.InspectExpressions();
                var data = dataCache;
                RenderCustomExpressions();
                clipCatalogRefresh = Render;
                bool hasClips = data.Clips != null && data.Clips.Length > 0;
                var preset = data.Presets.FirstOrDefault(p => p.Name == selected) ??
                    (data.Presets.Length > 0 ? data.Presets[0] : null);
                if (preset == null) return;
                selected = preset.Name;
                RenderList(hasClips);
                bool boneGaze = ExpressionAssignmentStatus.IsGazePreset(preset.Name) && bothEyeBones;
                inlinePreview?.Sync(session.Avatar, data.Options, data.Presets, preset);
                gazeState.style.display = boneGaze ? DisplayStyle.Flex : DisplayStyle.None;
                gazeState.text = boneGaze
                    ? GazeArrow(preset.Name) + " " + T("exp_bone_gaze") + " · " + PresetLabel(preset.Name)
                    : string.Empty;
                editor.Title = PresetLabel(selected);
                editor.HeaderActions.Clear();
                editor.Body.Clear();
                SetBadge(preset);
                var picker = new VisualElement();
                var add = Button("exp_add_shape", () =>
                {
                    if (picker.childCount > 0) picker.Clear();
                    else BuildShapePicker(picker, preset);
                }, ShikiButtonVariant.Ghost);
                editor.HeaderActions.Add(add);
                if (!IsStandardPreset(preset.Name))
                {
                    var deleteCustom = new ShikiIconButton(T("exp_delete_custom"), "x",
                        () => DeleteCustomExpression(preset), small: true)
                    {
                        name = "next-expression-delete"
                    };
                    editor.HeaderActions.Add(deleteCustom);
                    var nameField = new ShikiTextField(T("exp_custom_name_placeholder"))
                    {
                        name = "next-expression-custom-name"
                    };
                    nameField.SetValueWithoutNotify(preset.Name);
                    var nameError = Text("", "at-next__conversion-note");
                    nameError.name = "next-expression-custom-name-error";
                    nameError.style.display = DisplayStyle.None;
                    bool committing = false;
                    void CommitRename()
                    {
                        if (committing) return;
                        committing = true;
                        try
                        {
                            RenameCustomExpression(preset, nameField, nameError);
                        }
                        finally
                        {
                            committing = false;
                        }
                    }
                    nameField.RegisterCallback<FocusOutEvent>(_ => CommitRename());
                    nameField.Field.RegisterCallback<KeyDownEvent>(evt =>
                    {
                        if (evt.keyCode != KeyCode.Return && evt.keyCode != KeyCode.KeypadEnter) return;
                        evt.StopPropagation();
                        CommitRename();
                    });
                    editor.Body.Add(Row("exp_custom_name_label", nameField));
                    editor.Body.Add(nameError);
                }
                if (!string.IsNullOrEmpty(preset.Clip))
                    editor.Body.Add(Text(F("exp_clip_source", preset.Clip), "at-next__conversion-note"));
                editor.Body.Add(picker);
                for (int index = 0; index < preset.Shapes.Length; index++)
                {
                    int bindingIndex = index;
                    var binding = preset.Shapes[index];
                    var line = Box("at-next__expression-binding");
                    var details = Cell(binding.blendShape ?? T("page_missing"), session.RendererLabel(binding.rendererId));
                    var issue = ExpressionAssignmentStatus.ShapeIssue(session.Avatar, binding);
                    if (issue != null)
                    {
                        details.tooltip = issue;
                        details.pickingMode = PickingMode.Position;
                        details.Add(Text(T("exp_binding_issue"), "at-next__conversion-note"));
                    }
                    line.Add(details);
                    var weight = Slider(0, 100, 1, binding.weight * 100, value =>
                    {
                        EditPreset(preset, options =>
                        {
                            var target = options.expressions.Where(b => b.preset == preset.Name)
                                .ElementAtOrDefault(bindingIndex);
                            if (target != null) target.weight = value / 100;
                        });
                        binding.weight = value / 100;
                        changed();
                        inlinePreview?.UpdateBindings(preset);
                        SetBadge(preset);
                        UpdatePresetIndicator(preset, hasClips);
                    });
                    weight.tooltip = T("exp_weight");
                    line.Add(weight);
                    line.Add(new ShikiIconButton(T("exp_remove"), "x", () => EditBindings(preset, options =>
                        options.expressions.Remove(options.expressions.Where(b => b.preset == preset.Name).ElementAt(bindingIndex))),
                        small: true));
                    editor.Body.Add(line);
                }
                for (int index = 0; index < preset.Materials.Length; index++)
                {
                    int bindingIndex = index;
                    var binding = preset.Materials[index];
                    var material = ExpressionMaterialSupport.Resolve(session.Avatar, binding);
                    var line = Box("at-next__expression-binding");
                    line.Add(Cell(material ? material.name : T("page_missing"), session.RendererLabel(binding.rendererId)));
                    var swatch = Box("at-next__material-thumb");
                    swatch.style.backgroundColor = binding.color;
                    swatch.tooltip = binding.colorType;
                    line.Add(swatch);
                    line.Add(new ShikiIconButton(T("exp_remove"), "x", () => EditBindings(preset, options =>
                        options.expressionMaterials.Remove(options.expressionMaterials.Where(b => b.preset == preset.Name)
                            .ElementAt(bindingIndex))), small: true));
                    editor.Body.Add(line);
                }
                var presetState = PresetState(preset);
                bool presetBoneGaze = ExpressionAssignmentStatus.IsGazePreset(preset.Name) && bothEyeBones;
                if (presetBoneGaze && presetState != ExpressionPresetAvailabilityState.BoneGaze)
                    editor.Body.Add(Text(T("exp_bone_gaze"), "at-next__conversion-note"));
                else if (presetState == ExpressionPresetAvailabilityState.DefaultPose)
                    editor.Body.Add(Text(ExpressionAssignmentStatus.AvailabilityGuidance(preset.Name, bothEyeBones, hasClips),
                        "at-next__conversion-note"));
                else if (presetState == ExpressionPresetAvailabilityState.Missing &&
                    string.IsNullOrEmpty(FirstNote(preset)))
                    editor.Body.Add(Text(ExpressionAssignmentStatus.AvailabilityGuidance(preset.Name, bothEyeBones, hasClips),
                        "at-next__conversion-note"));
                if (!preset.Assigned || advanced)
                    ShowNotes(editor.Body, preset.Notes);
                if (advanced)
                {
                    AddOverride(preset, "exp_override_blink", "exp_override_blink_desc", s => s.overrideBlink, (s, v) => s.overrideBlink = v);
                    AddOverride(preset, "exp_override_look", null, s => s.overrideLookAt, (s, v) => s.overrideLookAt = v);
                    AddOverride(preset, "exp_override_mouth", null, s => s.overrideMouth, (s, v) => s.overrideMouth = v);
                    editor.Body.Add(Row("exp_binary", Toggle(null, preset.Settings?.isBinary ?? false, value =>
                        EditSettings(preset, s => s.isBinary = value)), advanced: true));
                }
                var tools = Box("at-next__expression-tools");
                if (!advanced) tools.style.display = DisplayStyle.None;
                editor.Body.Add(tools);
                AddClipPicker(tools, preset, data.Clips);
                tools.Add(Row("exp_exclude", Toggle("next-expression-exclude", preset.Excluded, value =>
                {
                    session.EditPageSettings(T("expressions"), o =>
                    {
                        ExpressionAssignmentStatus.NormalizeLists(o);
                        o.excludedAutoExpressionPresets.RemoveAll(p => p == preset.Name);
                        if (value) o.excludedAutoExpressionPresets.Add(preset.Name);
                    });
                    dataCache = null;
                    changed();
                    Render();
                })));
                if (!advanced)
                    editor.Body.Add(Button("exp_clip_tools", () => tools.style.display =
                        tools.style.display.value == DisplayStyle.None ? DisplayStyle.Flex : DisplayStyle.None,
                        ShikiButtonVariant.Ghost));
            }

            void SetBadge(NextExpressionPreset preset)
            {
                var state = PresetState(preset);
                badge.Text = StatusText(preset);
                badge.Variant = state == ExpressionPresetAvailabilityState.Excluded ? ShikiBadgeVariant.Neutral :
                    state == ExpressionPresetAvailabilityState.Missing ||
                    state == ExpressionPresetAvailabilityState.Ambiguous
                        ? ShikiBadgeVariant.Warning : ShikiBadgeVariant.Success;
            }

            void BuildShapePicker(VisualElement picker, NextExpressionPreset preset)
            {
                var results = new ShikiScrollArea();
                results.AddToClassList("at-next__expression-shapes");
                var matches = session.PageRenderers().OfType<SkinnedMeshRenderer>()
                    .SelectMany(r => Enumerable.Range(0, r.sharedMesh.blendShapeCount).Select(i =>
                        (id: AvatarIds.Of(session.Avatar.transform, r.transform), renderer: r.name,
                            shape: r.sharedMesh.GetBlendShapeName(i))))
                    .Where(c => !preset.Shapes.Any(b => b.rendererId == c.id && b.blendShape == c.shape))
                    .ToArray();
                var search = Search("exp_shape_search", picker, Filter);
                picker.Add(results);
                Filter("");
                search.Input.Field.Focus();

                void Filter(string value)
                {
                    results.Clear();
                    var filtered = matches.Where(c => Matches(value, c.shape, c.renderer)).ToArray();
                    foreach (var candidate in filtered.Take(50))
                    {
                        results.Add(new ShikiButton(candidate.shape + " · " + candidate.renderer,
                            ShikiButtonVariant.Ghost, onClick: () => EditBindings(preset, options =>
                            {
                                options.excludedAutoExpressionPresets.RemoveAll(p => p == preset.Name);
                                options.expressions.Add(new ExpressionBinding
                                    { preset = preset.Name, rendererId = candidate.id, blendShape = candidate.shape });
                            })));
                    }
                    if (filtered.Length == 0) results.Add(Text(T("page_no_matches"), "at-next__data-empty"));
                    else if (filtered.Length > 50)
                        results.Add(Text(F("exp_search_count", filtered.Length), "at-next__conversion-note"));
                }
            }

            void AddClipPicker(VisualElement parent, NextExpressionPreset preset, AnimationClip[] clips)
            {
                if (!ReferenceEquals(clipCatalogClips, clips))
                {
                    clipCatalogClips = clips;
                    clipCatalogChoices = null;
                }
                var choices = clipCatalogChoices;
                var results = new ShikiScrollArea();
                results.AddToClassList("at-next__expression-shapes");
                var selectedLabel = Text(T("exp_choose_clip"), "at-next__conversion-note");
                AnimationClip clip = null;
                float time = 0;
                var samples = new VisualElement();
                var buttons = new System.Collections.Generic.Dictionary<AnimationClip, ShikiButton>();
                var assign = Button("exp_assign_clip", () =>
                {
                    if (!clip) return;
                    session.AssignExpressionClip(T("expressions"), preset.Name, clip, time);
                    dataCache = null;
                    inlinePreview?.ResetSourceSnapshots();
                    changed();
                    Render();
                });
                assign.SetEnabled(false);
                parent.Add(Row("exp_clip", selectedLabel));
                Search("search", parent, Filter);
                parent.Add(results);
                parent.Add(samples);
                parent.Add(assign);
                if (choices != null) Filter(string.Empty);
                else if (!indexOnlyBuild)
                {
                    results.Add(Text(T("optimization_preview_loading"), "at-next__data-empty"));
                    EnsureClipCatalog(clips);
                }

                void Filter(string value)
                {
                    if (choices == null) return;
                    results.Clear();
                    buttons.Clear();
                    var filtered = ExpressionClipCatalog.Filter(choices, value, ExpressionClipCatalog.DefaultLimit, out int total);
                    foreach (var choice in filtered)
                    {
                        var button = new ShikiButton(choice.Label, ShikiButtonVariant.Ghost, onClick: () => Select(choice));
                        button.AddToClassList("at-next__expression-preset");
                        button.EnableInClassList("at-next__expression-preset--selected",
                            clip != null && ReferenceEquals(choice.Clip, clip));
                        results.Add(button);
                        buttons[choice.Clip] = button;
                    }
                    if (total == 0)
                    {
                        results.Add(Text(T("page_no_matches"), "at-next__data-empty"));
                        if (choices.Length == 0)
                            results.Add(Text(ExpressionAssignmentStatus.AvailabilityGuidance(
                                preset.Name, bothEyeBones, false), "at-next__conversion-note"));
                    }
                    else if (total > filtered.Length)
                        results.Add(Text(F("exp_search_count", total), "at-next__conversion-note"));
                }

                void Select(ExpressionClipChoice choice)
                {
                    clip = choice.Clip;
                    time = AutomaticAssignment.SampleTime(clip);
                    selectedLabel.text = choice.Label;
                    assign.SetEnabled(true);
                    samples.Clear();
                    if (clip.length > 0)
                        samples.Add(Row("exp_sample", Slider(0, clip.length, 0, time, value => time = value)));
                    foreach (var pair in buttons)
                        pair.Value.EnableInClassList("at-next__expression-preset--selected",
                            ReferenceEquals(pair.Key, clip));
                }
            }

            void EditPreset(NextExpressionPreset preset, Action<VrmExportOptions> edit)
            {
                session.EditPageSettings(T("expressions"), options =>
                {
                    ExpressionAssignmentStatus.NormalizeLists(options);
                    options.expressions.RemoveAll(b => b.preset == preset.Name);
                    options.expressions.AddRange(preset.Shapes.Select(b => new ExpressionBinding
                    {
                        preset = b.preset, rendererId = b.rendererId, blendShape = b.blendShape, weight = b.weight
                    }));
                    options.expressionMaterials.RemoveAll(b => b.preset == preset.Name);
                    options.expressionMaterials.AddRange(preset.Materials.Select(b => new ExpressionMaterialBinding
                    {
                        preset = b.preset, rendererId = b.rendererId, materialSlot = b.materialSlot,
                        colorType = b.colorType, color = b.color
                    }));
                    if (preset.Settings != null && !options.expressionSettings.Any(s => s.name == preset.Name))
                        options.expressionSettings.Add(new ExpressionSettings
                        {
                            name = preset.Name, isBinary = preset.Settings.isBinary,
                            overrideBlink = preset.Settings.overrideBlink,
                            overrideLookAt = preset.Settings.overrideLookAt,
                            overrideMouth = preset.Settings.overrideMouth
                        });
                    edit(options);
                    if ((preset.Imported || (!options.expressions.Any(b => b.preset == preset.Name) &&
                        !options.expressionMaterials.Any(b => b.preset == preset.Name))) &&
                        !ExpressionAssignmentStatus.AutoExcluded(options, preset.Name))
                        options.excludedAutoExpressionPresets.Add(preset.Name);
                    options.fxExpressionOrigins?.RemoveAll(x => x != null && x.preset == preset.Name);
                });
                session.Report?.findings?.RemoveAll(f => f != null &&
                    f.code == "EXPRESSION_ASSIGNED_FX" && f.path == preset.Name);
            }

            void EditBindings(NextExpressionPreset preset, Action<VrmExportOptions> edit)
            {
                EditPreset(preset, edit);
                dataCache = null;
                changed();
                Render();
            }

            void EditSettings(NextExpressionPreset preset, Action<ExpressionSettings> edit)
            {
                ExpressionSettings updated = null;
                session.EditPageSettings(T("expressions"), options =>
                {
                    ExpressionAssignmentStatus.NormalizeLists(options);
                    var settings = options.expressionSettings.Find(s => s.name == preset.Name);
                    if (settings == null)
                    {
                        var current = preset.Settings ?? new ExpressionSettings();
                        settings = new ExpressionSettings { name = preset.Name, isBinary = current.isBinary,
                            overrideBlink = current.overrideBlink, overrideLookAt = current.overrideLookAt,
                            overrideMouth = current.overrideMouth };
                        options.expressionSettings.Add(settings);
                    }
                    edit(settings);
                    updated = settings;
                });
                if (updated != null)
                    preset.Settings = new ExpressionSettings
                    {
                        name = updated.name, isBinary = updated.isBinary, overrideBlink = updated.overrideBlink,
                        overrideLookAt = updated.overrideLookAt, overrideMouth = updated.overrideMouth
                    };
                changed();
            }

            void AddOverride(NextExpressionPreset preset, string key, string description,
                Func<ExpressionSettings, ExpressionOverride> get, Action<ExpressionSettings, ExpressionOverride> set)
            {
                var values = new[] { ExpressionOverride.none, ExpressionOverride.block, ExpressionOverride.blend };
                var control = new ShikiSelect(new[] { T("exp_override_none"), T("exp_override_block"), T("exp_override_blend") },
                    Array.IndexOf(values, preset.Settings == null ? ExpressionOverride.none : get(preset.Settings)));
                control.RegisterValueChangedCallback(evt => EditSettings(preset, s => set(s, values[evt.newValue])));
                editor.Body.Add(Row(key, control, description, advanced: true));
            }

            bool IsReservedVrmPresetName(string candidate) =>
                VrmExporter.Presets.Any(p => string.Equals(p, candidate, StringComparison.OrdinalIgnoreCase)) ||
                Vrm0Compatibility.Vrm0Preset(candidate) != "unknown";

            bool IsDuplicateExpressionName(VrmExportOptions options, string candidate, string excludingExactName = null)
            {
                bool Conflicts(string existing) =>
                    !string.IsNullOrWhiteSpace(existing) &&
                    !string.Equals(existing, excludingExactName, StringComparison.Ordinal) &&
                    string.Equals(existing, candidate, StringComparison.OrdinalIgnoreCase);

                if (dataCache?.Presets != null && dataCache.Presets.Any(item => Conflicts(item?.Name)))
                    return true;
                if (options?.expressionSettings != null && options.expressionSettings.Any(s => Conflicts(s?.name)))
                    return true;
                if (options?.expressions != null && options.expressions.Any(b => Conflicts(b?.preset)))
                    return true;
                if (options?.expressionMaterials != null && options.expressionMaterials.Any(b => Conflicts(b?.preset)))
                    return true;
                return false;
            }

            bool IsActiveAutoExpressionName(VrmExportOptions options, string candidate, string excludingExactName = null)
            {
                if (indexOnly || !session.Avatar || string.IsNullOrWhiteSpace(candidate))
                    return false;
                var scan = CustomScan();
                if (scan?.Candidates != null)
                {
                    foreach (var c in scan.Candidates)
                    {
                        if (c == null || string.IsNullOrWhiteSpace(c.Name)) continue;
                        if (string.Equals(c.Name, excludingExactName, StringComparison.Ordinal)) continue;
                        if (ExpressionAssignmentStatus.AutoExcluded(options, c.Name)) continue;
                        if (string.Equals(c.Name, candidate, StringComparison.OrdinalIgnoreCase))
                            return true;
                    }
                }
                if (options != null && options.exportPerfectSync)
                {
                    var psPlan = PerfectSyncMapper.Build(session.Avatar, options.perfectSyncAllowSynthesis);
                    if (psPlan != null && psPlan.MeetsThreshold && psPlan.Bindings != null)
                    {
                        foreach (var b in psPlan.Bindings)
                        {
                            if (b == null || string.IsNullOrWhiteSpace(b.arkitName)) continue;
                            if (string.Equals(b.arkitName, excludingExactName, StringComparison.Ordinal)) continue;
                            if (string.Equals(b.arkitName, candidate, StringComparison.OrdinalIgnoreCase))
                                return true;
                        }
                    }
                }
                return false;
            }

            string ValidateCustomExpressionName(VrmExportOptions options, string candidate, string excludingExactName = null)
            {
                if (string.IsNullOrWhiteSpace(candidate))
                    return T("exp_custom_name_empty");
                if (IsReservedVrmPresetName(candidate))
                    return F("exp_custom_name_reserved_vrm", candidate);
                if (IsDuplicateExpressionName(options, candidate, excludingExactName))
                    return F("exp_custom_name_duplicate", candidate);
                if (IsActiveAutoExpressionName(options, candidate, excludingExactName))
                    return F("exp_custom_name_conflict_auto", candidate);
                return null;
            }

            string NextCustomExpressionName(VrmExportOptions options)
            {
                string baseName = T("exp_custom_default_name");
                if (string.IsNullOrWhiteSpace(baseName) || baseName == "ui.next.exp_custom_default_name")
                    baseName = "Custom";
                string candidate = baseName;
                int index = 2;
                while (ValidateCustomExpressionName(options, candidate) != null)
                {
                    candidate = baseName + " " + index.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    index++;
                }
                return candidate;
            }

            void CreateCustomExpression()
            {
                string createdName = null;
                session.EditPageSettings(T("expressions"), options =>
                {
                    ExpressionAssignmentStatus.NormalizeLists(options);
                    createdName = NextCustomExpressionName(options);
                    options.expressionSettings.Add(new ExpressionSettings { name = createdName });
                });
                if (string.IsNullOrEmpty(createdName)) return;
                selected = createdName;
                if (!Matches(query, createdName))
                {
                    query = string.Empty;
                    presetSearch.SetValueWithoutNotify(string.Empty);
                }
                customScan = null;
                dataCache = null;
                changed();
                Render();
            }

            void RenameCustomExpression(NextExpressionPreset preset, ShikiTextField nameField, Label nameError)
            {
                string trimmed = (nameField.value ?? string.Empty).Trim();
                if (trimmed == preset.Name)
                {
                    nameField.SetValueWithoutNotify(preset.Name);
                    if (nameError != null)
                    {
                        nameError.text = string.Empty;
                        nameError.style.display = DisplayStyle.None;
                    }
                    return;
                }
                string validationError = ValidateCustomExpressionName(session.PageOptions, trimmed, preset.Name);
                if (validationError != null)
                {
                    nameField.SetValueWithoutNotify(preset.Name);
                    if (nameError != null)
                    {
                        nameError.text = validationError;
                        nameError.style.display = DisplayStyle.Flex;
                    }
                    return;
                }
                bool isVrcCandidate = !indexOnly && CustomScan().Candidates.Any(c =>
                    c != null && string.Equals(c.Name, preset.Name, StringComparison.OrdinalIgnoreCase));
                bool hasAutoSource = preset.Imported || isVrcCandidate;
                string conflictReason = null;
                session.EditPageSettings(T("expressions"), options =>
                {
                    ExpressionAssignmentStatus.NormalizeLists(options);
                    conflictReason = ValidateCustomExpressionName(options, trimmed, preset.Name);
                    if (conflictReason != null)
                        return;
                    ApplyCustomExpressionRename(options, preset.Name, trimmed, hasAutoSource,
                        preset.Settings, preset.Shapes, preset.Materials);
                });
                if (conflictReason != null)
                {
                    nameField.SetValueWithoutNotify(preset.Name);
                    if (nameError != null)
                    {
                        nameError.text = conflictReason;
                        nameError.style.display = DisplayStyle.Flex;
                    }
                    return;
                }
                if (session.Report?.findings != null)
                {
                    bool hasNewOrigin = session.PageOptions?.fxExpressionOrigins?.Any(x => x != null && x.preset == trimmed) == true;
                    bool hasNewFinding = session.Report.findings.Any(f => f != null &&
                        f.code == "EXPRESSION_ASSIGNED_FX" && f.path == trimmed);
                    if (hasNewOrigin && !hasNewFinding)
                    {
                        var oldFinding = session.Report.findings.FirstOrDefault(f => f != null &&
                            f.code == "EXPRESSION_ASSIGNED_FX" && f.path == preset.Name);
                        if (oldFinding != null)
                            oldFinding.path = trimmed;
                    }
                    session.Report.findings.RemoveAll(f => f != null &&
                        f.code == "EXPRESSION_ASSIGNED_FX" && f.path == preset.Name);
                }
                selected = trimmed;
                if (!Matches(query, trimmed))
                {
                    query = string.Empty;
                    presetSearch.SetValueWithoutNotify(string.Empty);
                }
                customScan = null;
                dataCache = null;
                changed();
                Render();
            }

            void DeleteCustomExpression(NextExpressionPreset preset)
            {
                bool isVrcCandidate = !indexOnly && CustomScan().Candidates.Any(c =>
                    c != null && string.Equals(c.Name, preset.Name, StringComparison.OrdinalIgnoreCase));
                bool hasAutoSource = preset.Imported || isVrcCandidate;
                session.EditPageSettings(T("expressions"), options =>
                    ApplyCustomExpressionDelete(options, preset.Name, hasAutoSource));
                session.Report?.findings?.RemoveAll(f => f != null &&
                    f.code == "EXPRESSION_ASSIGNED_FX" && f.path == preset.Name);
                selected = "happy";
                customScan = null;
                dataCache = null;
                changed();
                Render();
            }
        }

        private void EnsureClipCatalog(AnimationClip[] clips)
        {
            if (ReferenceEquals(clipCatalogClips, clips) && clipCatalogChoices != null) return;
            if (clipCatalogRunner == null)
                clipCatalogRunner = new NextIncrementalPreviewRunner<ExpressionClipChoice[]>(0.02, 0.003);
            if (clipCatalogRunner.IsRunning && ReferenceEquals(clipCatalogClips, clips)) return;

            clipCatalogClips = clips;
            clipCatalogChoices = null;
            var captured = clips == null ? Array.Empty<AnimationClip>() : (AnimationClip[])clips.Clone();
            var requested = clips;
            clipCatalogRunner.Request(() => new ClipCatalogJob(captured), choices =>
            {
                if (!ReferenceEquals(clipCatalogClips, requested)) return;
                clipCatalogChoices = choices;
                clipCatalogRefresh?.Invoke();
            });
        }

        private sealed class ClipCatalogJob : NextIncrementalPreviewJob<ExpressionClipChoice[]>
        {
            private readonly AnimationClip[] clips;
            private readonly List<ExpressionClipChoice> entries = new List<ExpressionClipChoice>();
            private readonly HashSet<AnimationClip> seen = new HashSet<AnimationClip>();
            private int index;
            private bool complete;

            internal ClipCatalogJob(AnimationClip[] clips)
            {
                this.clips = clips ?? Array.Empty<AnimationClip>();
            }

            internal override bool IsComplete => complete;

            internal override float Progress => clips.Length == 0 ? 1f :
                Mathf.Clamp01(index / (float)clips.Length);

            internal override void Step(NextPreviewWorkBudget budget)
            {
                if (complete) return;
                while (index < clips.Length && budget.HasTime)
                {
                    var clip = clips[index++];
                    if (!clip || !seen.Add(clip)) continue;
                    string assetPath = AssetDatabase.GetAssetPath(clip) ?? string.Empty;
                    bool mainAsset = !string.IsNullOrEmpty(assetPath) &&
                        AssetDatabase.LoadMainAssetAtPath(assetPath) == clip;
                    string label = ExpressionClipCatalog.BaseLabel(assetPath, clip.name, mainAsset);
                    string stableId = ExpressionClipCatalog.StableId(clip, assetPath);
                    string fileName = string.Empty;
                    try { fileName = System.IO.Path.GetFileNameWithoutExtension(assetPath); }
                    catch (ArgumentException) { }
                    entries.Add(new ExpressionClipChoice
                    {
                        Clip = clip,
                        Label = label,
                        StableId = stableId,
                        SearchText = label + "\n" + (clip.name ?? string.Empty) + "\n" + fileName
                    });
                }

                if (index < clips.Length) return;
                var duplicates = new HashSet<string>(entries
                    .GroupBy(entry => entry.Label, StringComparer.Ordinal)
                    .Where(group => group.Count() > 1)
                    .Select(group => group.Key), StringComparer.Ordinal);
                foreach (var entry in entries)
                {
                    if (duplicates.Contains(entry.Label))
                        entry.Label = entry.Label + " (" + ExpressionClipCatalog.ShortIdentifier(entry.StableId) + ")";
                    entry.SearchText += "\n" + entry.Label;
                }
                complete = true;
            }

            internal override ExpressionClipChoice[] TakeResult() => entries.ToArray();
        }

        internal static void ApplyCustomExpressionRename(
            VrmExportOptions options,
            string oldName,
            string newName,
            bool hasAutoSource,
            ExpressionSettings fallbackSetting = null,
            ExpressionBinding[] shapes = null,
            ExpressionMaterialBinding[] materials = null)
        {
            if (options == null) throw new ArgumentNullException(nameof(options));
            if (string.IsNullOrEmpty(oldName) || string.IsNullOrEmpty(newName) ||
                string.Equals(oldName, newName, StringComparison.Ordinal))
                return;

            ExpressionAssignmentStatus.NormalizeLists(options);
            if (shapes != null && shapes.Length > 0 &&
                !options.expressions.Any(b => b.preset == oldName))
                options.expressions.AddRange(shapes.Select(b => new ExpressionBinding
                {
                    preset = b.preset, rendererId = b.rendererId, blendShape = b.blendShape, weight = b.weight
                }));
            if (materials != null && materials.Length > 0 &&
                !options.expressionMaterials.Any(b => b.preset == oldName))
                options.expressionMaterials.AddRange(materials.Select(b => new ExpressionMaterialBinding
                {
                    preset = b.preset, rendererId = b.rendererId, materialSlot = b.materialSlot,
                    colorType = b.colorType, color = b.color
                }));
            foreach (var binding in options.expressions)
                if (binding.preset == oldName) binding.preset = newName;
            foreach (var binding in options.expressionMaterials)
                if (binding.preset == oldName) binding.preset = newName;
            var resolvedFallback = fallbackSetting ?? VrcCustomExpressionImporter.SettingsFor(options, oldName);
            var setting = options.expressionSettings.Find(s => s.name == oldName);
            if (setting != null) setting.name = newName;
            else options.expressionSettings.Add(new ExpressionSettings
            {
                name = newName,
                isBinary = resolvedFallback?.isBinary ?? false,
                overrideBlink = resolvedFallback?.overrideBlink ?? ExpressionOverride.none,
                overrideLookAt = resolvedFallback?.overrideLookAt ?? ExpressionOverride.none,
                overrideMouth = resolvedFallback?.overrideMouth ?? ExpressionOverride.none
            });
            if (hasAutoSource && !options.excludedAutoExpressionPresets.Any(p => string.Equals(p, oldName, StringComparison.Ordinal)))
                options.excludedAutoExpressionPresets.Add(oldName);
            VrcCustomExpressionImporter.RemoveAutoBindings(options, oldName);
            VrcCustomExpressionImporter.Invalidate(options);

            bool hasNewOrigin = options.fxExpressionOrigins.Any(x => x != null && x.preset == newName);
            if (!hasNewOrigin)
            {
                var oldOrigin = options.fxExpressionOrigins.FirstOrDefault(x => x != null && x.preset == oldName);
                if (oldOrigin != null)
                    oldOrigin.preset = newName;
            }
            options.fxExpressionOrigins.RemoveAll(x => x != null && x.preset == oldName);
        }

        internal static void ApplyCustomExpressionDelete(VrmExportOptions options, string presetName, bool hasAutoSource)
        {
            if (options == null) throw new ArgumentNullException(nameof(options));
            if (string.IsNullOrEmpty(presetName)) return;

            ExpressionAssignmentStatus.NormalizeLists(options);
            options.expressionSettings.RemoveAll(s => s.name == presetName);
            options.expressions.RemoveAll(b => b.preset == presetName);
            options.expressionMaterials.RemoveAll(b => b.preset == presetName);
            options.excludedAutoExpressionPresets.RemoveAll(p => p == presetName);
            if (hasAutoSource)
                options.excludedAutoExpressionPresets.Add(presetName);
            VrcCustomExpressionImporter.RemoveAutoBindings(options, presetName);
            VrcCustomExpressionImporter.Invalidate(options);
            options.fxExpressionOrigins.RemoveAll(x => x != null && x.preset == presetName);
        }

        private static string GazeArrow(string preset)
        {
            switch (preset)
            {
                case "lookUp": return "↑";
                case "lookDown": return "↓";
                case "lookLeft": return "←";
                case "lookRight": return "→";
                default: return string.Empty;
            }
        }

        private static int PresetOrder(string preset)
        {
            // Put the basic blink next to the emotions, then retain the exporter's order.
            if (preset == "blink") return 5;
            int index = Array.IndexOf(VrmExporter.Presets, preset);
            return index < 0 ? int.MaxValue : index + (index >= 5 ? 1 : 0);
        }

        /// <summary>Lower bound for the synced column height so the columns never collapse.</summary>
        internal const float ExpressionColumnMinHeight = 320f;

        /// <summary>
        /// Sets the preset list and the editor card to the preview card's height (minimum applied).
        /// Compact and narrow layouts wrap or stack the columns, so the fixed heights are released there.
        /// The height is only written when it changes, which keeps the layout pass from looping.
        /// </summary>
        internal static void SyncExpressionColumnHeights(float previewHeight, VisualElement list,
            VisualElement editor, bool compact)
        {
            if (list == null || editor == null) return;
            if (compact)
            {
                ReleaseColumnHeight(list);
                ReleaseColumnHeight(editor);
                return;
            }
            float height = Mathf.Max(previewHeight, ExpressionColumnMinHeight);
            ApplyColumnHeight(list, height);
            ApplyColumnHeight(editor, height);
        }

        private static void ApplyColumnHeight(VisualElement element, float height)
        {
            StyleLength current = element.style.height;
            if (current.keyword == StyleKeyword.Undefined && current.value.unit == LengthUnit.Pixel &&
                Mathf.Approximately(current.value.value, height))
                return;
            element.style.height = new Length(height, LengthUnit.Pixel);
        }

        private static void ReleaseColumnHeight(VisualElement element)
        {
            if (element.style.height.keyword == StyleKeyword.Auto) return;
            element.style.height = StyleKeyword.Auto;
        }

        private static bool IsCompactExpressionLayout(VisualElement element)
        {
            for (VisualElement current = element; current != null; current = current.parent)
            {
                if (current.ClassListContains("at-next--narrow") ||
                    current.ClassListContains("at-next--compact") ||
                    current.ClassListContains("at-next--tiny"))
                    return true;
            }
            return false;
        }

        private static bool IsStandardPreset(string preset) =>
            Array.IndexOf(VrmExporter.Presets, preset) >= 0;

        private static string PresetLabel(string preset)
        {
            string translated = T("preset_" + preset);
            return translated == "ui.next.preset_" + preset ? preset : translated;
        }
    }
}
