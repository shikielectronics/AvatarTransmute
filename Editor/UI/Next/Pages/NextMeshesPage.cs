using System;
using System.Collections.Generic;
using System.Linq;
using SHIKI.UI;
using UnityEngine;
using UnityEngine.UIElements;
using static AvatarTransmute.NextConversionUi;
using static AvatarTransmute.NextUi;
using SHIKI.AvatarOptimization;

namespace AvatarTransmute
{
    internal static class NextMeshesPage
    {
        internal readonly struct MeshRowInfo
        {
            internal readonly Renderer Renderer;
            internal readonly MeshRule Rule;
            internal readonly string Id;
            internal readonly string Name;
            internal readonly string Path;
            internal readonly long Triangles;
            internal readonly bool Hidden;
            internal readonly bool AutoManaged;
            internal readonly bool Individual;
            internal readonly float EffectiveRatio;
            internal readonly int TargetTriangles;

            internal MeshRowInfo(Renderer renderer, MeshRule rule, string id, string name, string path,
                long triangles, bool hidden, bool autoManaged, bool individual, float effectiveRatio,
                int targetTriangles)
            {
                Renderer = renderer;
                Rule = rule;
                Id = id;
                Name = name;
                Path = path;
                Triangles = triangles;
                Hidden = hidden;
                AutoManaged = autoManaged;
                Individual = individual;
                EffectiveRatio = effectiveRatio;
                TargetTriangles = targetTriangles;
            }
        }

        internal static MeshRowInfo[] DescribeRows(GameObject avatar, OptimizationOptions options)
        {
            if (!avatar || options == null) return Array.Empty<MeshRowInfo>();
            var renderers = avatar.GetComponentsInChildren<Renderer>(true)
                .Where(renderer => renderer && renderer.enabled && renderer.gameObject.activeInHierarchy &&
                    AvatarAnalyzer.MeshOf(renderer))
                .ToArray();
            if (renderers.Length == 0) return Array.Empty<MeshRowInfo>();
            var result = new MeshRowInfo[renderers.Length];
            for (int i = 0; i < renderers.Length; i++)
            {
                var renderer = renderers[i];
                string id = AvatarIds.Of(avatar.transform, renderer.transform);
                result[i] = DescribeRow(options, renderer, id, renderer.name,
                    AvatarIds.Label(avatar.transform, renderer.transform),
                    ClusterMeshReducer.Count(AvatarAnalyzer.MeshOf(renderer)));
            }
            return result;
        }

        private static MeshRowInfo DescribeRow(OptimizationOptions options, Renderer renderer, string id,
            string name, string path, long triangles)
        {
            var rule = FindRule(options, id);
            bool autoManaged = IsAutoManaged(options, id);
            bool individual = rule != null &&
                (rule.useTargetTriangles || (rule.useCustomDecimateRatio && !autoManaged));
            float ratio = ResolveRatio(options, rule, triangles);
            bool hidden = options.excludedObjectIds != null && options.excludedObjectIds.Contains(id);
            return new MeshRowInfo(renderer, rule, id, name, path, triangles, hidden, autoManaged, individual,
                ratio, ResolveTargetTriangles(options, rule, triangles));
        }

        internal static float GlobalRatio(OptimizationOptions options) =>
            ClampRatio(options?.decimateRatio ?? 0.7f);

        internal static float EffectiveRatio(OptimizationOptions options, MeshRule rule) =>
            rule != null && rule.useCustomDecimateRatio
                ? ClampRatio(rule.decimateRatio)
                : GlobalRatio(options);

        internal static int TargetTriangles(long triangles, float ratio)
        {
            if (triangles <= 0) return 0;
            ratio = ClampRatio(ratio);
            long target = (long)Math.Ceiling(triangles * (double)ratio);
            return (int)Math.Min(int.MaxValue, Math.Max(1L, target));
        }

        internal static int ResolveTargetTriangles(OptimizationOptions options, MeshRule rule, long triangles)
        {
            if (triangles <= 0) return 0;
            if (rule != null && rule.useTargetTriangles)
                return (int)Math.Min(triangles, Math.Max(1, rule.targetTriangles));
            return TargetTriangles(triangles, EffectiveRatio(options, rule));
        }

        internal static float ResolveRatio(OptimizationOptions options, MeshRule rule, long triangles)
        {
            if (rule != null && rule.useTargetTriangles)
            {
                if (triangles <= 0) return GlobalRatio(options);
                int target = (int)Math.Min(triangles, Math.Max(1, rule.targetTriangles));
                return Mathf.Clamp((float)target / triangles, 0.01f, 1f);
            }
            return EffectiveRatio(options, rule);
        }

        internal static string Percent(float ratio)
        {
            ratio = float.IsNaN(ratio) || float.IsInfinity(ratio) ? 0.7f : Mathf.Clamp01(ratio);
            return Mathf.RoundToInt(ratio * 100f).ToString() + "%";
        }

        private static float ClampRatio(float ratio) =>
            float.IsNaN(ratio) || float.IsInfinity(ratio) ? 0.7f : Mathf.Clamp(ratio, 0.01f, 1f);

        internal static MeshRule FindRule(OptimizationOptions options, string id)
        {
            if (options?.meshRules == null || id == null) return null;
            return options.meshRules.Find(rule => rule != null && rule.rendererId == id);
        }

        internal static bool IsAutoManaged(OptimizationOptions options, string id) =>
            options?.decimateAutoManagedRendererIds?.Contains(id) == true;

        internal static MeshRule FindOrCreateRule(OptimizationOptions options, string id)
        {
            if (options == null || id == null) return null;
            var rule = FindRule(options, id);
            if (rule != null) return rule;
            options.meshRules ??= new List<MeshRule>();
            rule = new MeshRule { rendererId = id, decimateRatio = GlobalRatio(options) };
            options.meshRules.Add(rule);
            return rule;
        }

        internal static void SetIndividualRatio(OptimizationOptions options, string id, float ratio)
        {
            var rule = FindOrCreateRule(options, id);
            if (rule == null) return;
            rule.useCustomDecimateRatio = true;
            rule.decimateRatio = ClampRatio(ratio);
            rule.useTargetTriangles = false;
            options.decimateAutoManagedRendererIds?.Remove(id);
            options.decimateLockedRendererIds ??= new List<string>();
            if (!options.decimateLockedRendererIds.Contains(id))
                options.decimateLockedRendererIds.Add(id);
        }

        internal static int ClampMeshTarget(long triangles, int target)
        {
            int maximum = triangles > 0
                ? (int)Math.Min(int.MaxValue, Math.Max(1L, triangles))
                : int.MaxValue;
            return Mathf.Clamp(target, 1, maximum);
        }

        internal static void SetIndividualTarget(OptimizationOptions options, string id, long triangles, int target)
        {
            var rule = FindOrCreateRule(options, id);
            if (rule == null) return;
            rule.useTargetTriangles = true;
            rule.targetTriangles = ClampMeshTarget(triangles, target);
            rule.useCustomDecimateRatio = false;
            options.decimateAutoManagedRendererIds?.Remove(id);
            options.decimateLockedRendererIds?.Remove(id);
        }

        internal static void ResetRatio(OptimizationOptions options, string id)
        {
            if (options == null) return;
            var rule = FindRule(options, id);
            if (rule != null)
            {
                rule.useCustomDecimateRatio = false;
                rule.useTargetTriangles = false;
                rule.decimateRatio = GlobalRatio(options);
            }
            options.decimateAutoManagedRendererIds?.Remove(id);
            options.decimateLockedRendererIds?.Remove(id);
        }

        internal static string RatioStateLabel(OptimizationOptions options, string id, MeshRule rule)
        {
            if (IsAutoManaged(options, id)) return T("meshes_protect_auto");
            if (rule != null && (rule.useCustomDecimateRatio || rule.useTargetTriangles))
                return T("meshes_individual");
            return T("meshes_protect_inherit");
        }

        internal static int ProtectionIndex(MeshRule rule) =>
            rule != null && rule.useCustomProtection ? Mathf.Clamp((int)rule.clusterProtection + 1, 1, 3) : 0;

        internal static string[] ProtectionChoices() => new[]
        {
            T("meshes_protect_inherit"), T("meshes_protect_auto"), T("meshes_protect_keep"), T("meshes_protect_reduce")
        };

        internal static string ProtectionName(MeshProtection protection) => protection switch
        {
            MeshProtection.Keep => T("meshes_protect_keep"),
            MeshProtection.Reduce => T("meshes_protect_reduce"),
            _ => T("meshes_protect_auto")
        };

        internal static string ProtectionTooltip(OptimizationOptions options, MeshRule rule)
        {
            var choices = ProtectionChoices();
            int index = ProtectionIndex(rule);
            string text = choices[Mathf.Clamp(index, 0, choices.Length - 1)];
            if (index == 0)
                text += " · " + ProtectionName(MeshProtectionPolicy.Resolve(options, rule));
            return text;
        }

        internal static int OcclusionIndex(MeshRule rule) =>
            Mathf.Clamp((int)(rule?.occlusionRole ?? OcclusionRole.Auto), 0, 3);

        internal static string[] OcclusionChoices() => new[]
        {
            T("meshes_role_auto"), T("meshes_role_inner"), T("meshes_role_cover"), T("meshes_role_exclude")
        };

        internal static string GlobalLine(OptimizationOptions options)
        {
            string text = T("meshes_ratio_value") + " " + Percent(GlobalRatio(options));
            if (options != null && options.decimatePolygons)
                text += " · " + T("reduce_target") + " " + options.decimateTargetTriangles.ToString("N0");
            else if (options != null && options.reducePolygons && options.appearanceAwareReduction)
                text += " · " + T("reduce_target") + " " + options.targetTriangles.ToString("N0");
            return text;
        }

        private static void SetSelectTooltip(ShikiSelect select, string[] choices, int index)
        {
            if (select == null) return;
            select.tooltip = index >= 0 && index < choices.Length ? choices[index] : string.Empty;
        }

        private static void StyleMeshColumns(VisualElement row)
        {
            var cells = row.Children().ToArray();
            SetGrow(0, 30f);
            SetGrow(1, 22f);
            SetGrow(2, 20f);
            SetGrow(3, 28f);
            if (cells.Length > 3)
            {
                cells[3].style.flexDirection = FlexDirection.Column;
                cells[3].style.alignItems = Align.FlexStart;
            }

            void SetGrow(int index, float grow)
            {
                if (index < cells.Length) cells[index].style.flexGrow = grow;
            }
        }

        internal static void Build(VisualElement root, AvatarTransmuteSession session, bool advanced,
            Action changed, bool indexOnly = false)
        {
            root = NextOptimizationPreview.AttachPage(root, session, NextOptimizationPreviewMode.Original,
                out var sharedPreview, indexOnly).Settings;
            var onChanged = changed;
            changed = () => { sharedPreview?.SettingsChanged(); onChanged?.Invoke(); };
            var options = session.PageOptimization;
            Heading(root, T("meshes"), T("desc_meshes"), T("safety_note"));
            root.Add(NextMaFinalizeUi.CreateSuccessBanner(session, "next-meshes-ma-finalize-success"));
            var guidance = NextMaFinalizeUi.BuildGuidance(session, "ma_finalize_hint_meshes",
                "ma_finalize_hint_meshes_optional", "next-meshes-ma-finalize", null, null,
                "next-meshes-ma-finalize-button");
            if (guidance != null) root.Add(guidance);

            var listing = Surface();
            listing.Body.AddToClassList("at-next__data-body");
            var toolbar = Box("at-next__data-toolbar");
            var badges = Box("at-next__data-badges");
            var rows = new VisualElement();
            var expanded = new HashSet<string>();
            var rowEntries = new List<(string Id, string Name, string Path, VisualElement Row, VisualElement Details)>();
            VisualElement emptyLabel = null;
            string query = "";
            listing.Body.Add(toolbar);
            Search("meshes_search", toolbar, value => { query = value; ApplyFilter(); });
            toolbar.Add(badges);
            listing.Body.Add(Text(GlobalLine(options), "at-next__conversion-note"));
            var header = TableRow("meshes", true, Text(T("meshes_column_mesh")), Text(T("meshes_column_protect")),
                Text(T("meshes_column_hide")), Text(T("meshes_column_ratio")));
            StyleMeshColumns(header);
            listing.Body.Add(header);
            listing.Body.Add(rows);
            root.Add(listing);

            var cachedRenderers = indexOnly
                ? Array.Empty<(Renderer Renderer, string Id, string Name, string Path, long Triangles)>()
                : session.PageRenderers().Select(renderer =>
                {
                    var mesh = AvatarAnalyzer.MeshOf(renderer);
                    string id = AvatarIds.Of(session.Avatar.transform, renderer.transform);
                    return (Renderer: renderer, Id: id, Name: renderer.name, Path: session.RendererLabel(id),
                        Triangles: ClusterMeshReducer.Count(mesh));
                }).ToArray();
            if (!indexOnly) RenderRows();

            void ApplyFilter()
            {
                int visibleCount = 0;
                for (int i = 0; i < rowEntries.Count; i++)
                {
                    var entry = rowEntries[i];
                    bool visible = Matches(query, entry.Name, entry.Path);
                    entry.Row.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;
                    entry.Details.style.display = visible && expanded.Contains(entry.Id)
                        ? DisplayStyle.Flex : DisplayStyle.None;
                    if (visible) visibleCount++;
                }
                if (emptyLabel != null)
                    emptyLabel.style.display = visibleCount == 0 ? DisplayStyle.Flex : DisplayStyle.None;
            }

            void Edit(Action<OptimizationOptions> edit)
            {
                session.EditPageOptimization(T("meshes"), edit);
                changed();
            }

            void EditRule(string id, Action<MeshRule, OptimizationOptions> edit) => Edit(o =>
            {
                var rule = FindOrCreateRule(o, id);
                if (rule != null) edit(rule, o);
            });

            void RenderRows()
            {
                rows.Clear();
                rowEntries.Clear();
                badges.Clear();
                if (options.meshRules != null && options.meshRules.Count > 0)
                    badges.Add(new ShikiBadge(F("meshes_rule_count", options.meshRules.Count(r => r != null))));
                if (options.excludedObjectIds != null && options.excludedObjectIds.Count > 0)
                    badges.Add(new ShikiBadge(F("meshes_hidden_count", options.excludedObjectIds.Count),
                        ShikiBadgeVariant.Danger));

                ShikiSwitch MakeSwitch(string name, bool value)
                {
                    var control = new ShikiSwitch { name = name };
                    control.AddToClassList("at-next__conversion-switch");
                    control.SetValueWithoutNotify(value);
                    return control;
                }

                foreach (var item in cachedRenderers)
                {
                    string id = item.Id;
                    long triangles = item.Triangles;
                    var info = DescribeRow(options, item.Renderer, id, item.Name, item.Path, triangles);

                    var materialCell = Box("at-next__material-cell");
                    var meshCell = Cell(info.Name, F("meshes_triangles", info.Triangles));
                    meshCell.tooltip = info.Path;
                    materialCell.Add(meshCell);
                    materialCell.tooltip = info.Path;

                    var protectionSummary = Text(
                        ProtectionName(MeshProtectionPolicy.Resolve(options, info.Rule)), "at-next__data-detail");
                    protectionSummary.tooltip = ProtectionTooltip(options, info.Rule);
                    protectionSummary.pickingMode = PickingMode.Position;

                    var occlusionSummary = Text(OcclusionChoices()[OcclusionIndex(info.Rule)],
                        "at-next__data-detail");
                    occlusionSummary.tooltip = occlusionSummary.text;
                    occlusionSummary.pickingMode = PickingMode.Position;

                    var protectionChoices = ProtectionChoices();
                    var protection = new ShikiSelect(protectionChoices, ProtectionIndex(info.Rule))
                    { name = "next-mesh-protect-" + id };
                    protection.style.width = Length.Percent(100f);
                    SetSelectTooltip(protection, protectionChoices, protection.value);
                    protection.tooltip = ProtectionTooltip(options, info.Rule);

                    var occlusionChoices = OcclusionChoices();
                    var occlusion = new ShikiSelect(occlusionChoices, OcclusionIndex(info.Rule))
                    { name = "next-mesh-role-" + id };
                    occlusion.style.width = Length.Percent(100f);
                    SetSelectTooltip(occlusion, occlusionChoices, occlusion.value);

                    var details = new VisualElement();
                    details.AddToClassList("at-next__material-overrides");

                    var status = new VisualElement();
                    status.style.flexDirection = FlexDirection.Row;
                    status.style.flexWrap = Wrap.Wrap;
                    status.style.alignItems = Align.Center;

                    var ratioButton = new ShikiButton(string.Empty, ShikiButtonVariant.Ghost)
                    { name = "next-mesh-expand-" + id };
                    var targetCell = Box("at-next__mesh-target-cell");
                    targetCell.style.flexDirection = FlexDirection.Column;
                    targetCell.style.alignItems = Align.FlexStart;
                    targetCell.Add(ratioButton);
                    targetCell.Add(status);

                    var targetRow = new VisualElement { name = "next-mesh-target-row-" + id };
                    targetRow.style.flexDirection = FlexDirection.Row;
                    targetRow.style.flexWrap = Wrap.Wrap;
                    targetRow.style.alignItems = Align.Center;
                    targetRow.style.paddingLeft = new Length(16f, LengthUnit.Pixel);
                    targetRow.style.paddingRight = new Length(16f, LengthUnit.Pixel);
                    targetRow.style.paddingBottom = new Length(6f, LengthUnit.Pixel);

                    var targetModeChoices = new[] { T("meshes_ratio"), T("meshes_target_triangles") };
                    var targetModeSelect = new ShikiSelect(targetModeChoices,
                        info.Rule != null && info.Rule.useTargetTriangles ? 1 : 0)
                    { name = "next-mesh-target-mode-" + id };
                    targetModeSelect.style.minWidth = new Length(128f, LengthUnit.Pixel);
                    targetModeSelect.style.marginRight = new Length(8f, LengthUnit.Pixel);
                    targetModeSelect.tooltip = T("meshes_ratio") + " / " + T("meshes_target_triangles");
                    targetRow.Add(targetModeSelect);

                    var ratioLabel = Text(T("meshes_ratio_value"), "at-next__caption");
                    ratioLabel.style.minWidth = new Length(84f, LengthUnit.Pixel);
                    ratioLabel.style.marginRight = new Length(8f, LengthUnit.Pixel);
                    targetRow.Add(ratioLabel);

                    var ratioSlider = new ShikiSlider(0.01f, 1f, 0.01f, info.EffectiveRatio)
                    { name = "next-mesh-ratio-" + id };
                    ratioSlider.NumberField.style.display = DisplayStyle.None;
                    ratioSlider.style.flexGrow = 1f;
                    ratioSlider.style.minWidth = new Length(100f, LengthUnit.Pixel);
                    ratioSlider.style.marginRight = new Length(8f, LengthUnit.Pixel);
                    ratioSlider.tooltip = T("meshes_ratio_value");
                    targetRow.Add(ratioSlider);

                    var targetField = new IntegerField
                    {
                        name = "next-mesh-target-count-" + id,
                        isDelayed = true,
                        value = info.TargetTriangles
                    };
                    targetField.style.flexGrow = 1f;
                    targetField.style.minWidth = new Length(100f, LengthUnit.Pixel);
                    targetField.style.marginRight = new Length(8f, LengthUnit.Pixel);
                    targetField.tooltip = T("meshes_target_triangles");
                    targetRow.Add(targetField);

                    var targetValue = Text(string.Empty, "at-next__data-detail");
                    targetValue.name = "next-mesh-target-" + id;
                    targetValue.style.minWidth = new Length(124f, LengthUnit.Pixel);
                    targetValue.style.unityTextAlign = TextAnchor.MiddleRight;
                    targetRow.Add(targetValue);

                    var resetButton = new ShikiButton(T("export_ex_toggles_reset"), ShikiButtonVariant.Ghost)
                    { name = "next-mesh-reset-" + id };
                    resetButton.tooltip = T("meshes_override_ratio") + " · " + T("meshes_protect_inherit");
                    resetButton.style.marginLeft = new Length(8f, LengthUnit.Pixel);
                    targetRow.Add(resetButton);

                    var overrideToggle = MakeSwitch("next-mesh-override-" + id, info.Individual);
                    overrideToggle.tooltip = T("meshes_override_ratio");
                    var include = MakeSwitch("next-mesh-include-" + id, DecimateMeshReducer.Selected(options, id));
                    var hideCopy = MakeSwitch("next-mesh-hide-" + id, info.Hidden);
                    var tightFit = MakeSwitch("next-mesh-tight-" + id, info.Rule?.coverTightFit ?? false);
                    var morphPose = MakeSwitch("next-mesh-morph-pose-" + id,
                        info.Rule?.coverUseCurrentMorphPose ?? false);

                    void RefreshStatus()
                    {
                        var rule = session.PageMeshRule(id);
                        status.Clear();
                        if (options.excludedObjectIds != null && options.excludedObjectIds.Contains(id))
                            status.Add(new ShikiBadge(T("meshes_badge_hidden"), ShikiBadgeVariant.Danger));
                        if (rule != null && rule.useCustomProtection && rule.clusterProtection == MeshProtection.Keep)
                            status.Add(new ShikiBadge(T("meshes_protect_keep"), ShikiBadgeVariant.Success));
                    }

                    void RefreshProtectionSummary()
                    {
                        var rule = session.PageMeshRule(id);
                        protectionSummary.text = ProtectionName(MeshProtectionPolicy.Resolve(options, rule));
                        protectionSummary.tooltip = ProtectionTooltip(options, rule);
                    }

                    void RefreshOcclusionSummary()
                    {
                        occlusionSummary.text = OcclusionChoices()[OcclusionIndex(session.PageMeshRule(id))];
                        occlusionSummary.tooltip = occlusionSummary.text;
                    }

                    void RefreshRatioLabel()
                    {
                        var rule = session.PageMeshRule(id);
                        int target = ResolveTargetTriangles(options, rule, triangles);
                        float ratio = ResolveRatio(options, rule, triangles);
                        string state = RatioStateLabel(options, id, rule);
                        bool inherited = !IsAutoManaged(options, id) &&
                            (rule == null || (!rule.useCustomDecimateRatio && !rule.useTargetTriangles));
                        ratioButton.text = Percent(ratio) + (inherited ? string.Empty : " · " + state);
                        ratioButton.tooltip = T("meshes_column_ratio") + " · " + state + " · " + T("advanced");
                        targetValue.text = F("meshes_triangles", target) + " · " + Percent(ratio);
                        ratioSlider.SetValueWithoutNotify(ratio);
                    }

                    void RefreshRatioControls()
                    {
                        var rule = session.PageMeshRule(id);
                        bool autoManaged = IsAutoManaged(options, id);
                        bool hasOverride = rule != null &&
                            (rule.useCustomDecimateRatio || rule.useTargetTriangles);
                        bool targetMode = rule != null && rule.useTargetTriangles;
                        overrideToggle.SetValueWithoutNotify(hasOverride && !autoManaged);
                        resetButton.style.display = hasOverride ? DisplayStyle.Flex : DisplayStyle.None;
                        targetModeSelect.SetValueWithoutNotify(targetMode ? 1 : 0);
                        ratioLabel.style.display = targetMode ? DisplayStyle.None : DisplayStyle.Flex;
                        ratioSlider.style.display = targetMode ? DisplayStyle.None : DisplayStyle.Flex;
                        targetField.style.display = targetMode ? DisplayStyle.Flex : DisplayStyle.None;
                        targetField.SetValueWithoutNotify(ResolveTargetTriangles(options, rule, triangles));
                        RefreshRatioLabel();
                        RefreshStatus();
                    }

                    RefreshRatioControls();

                    protection.RegisterValueChangedCallback(evt =>
                    {
                        EditRule(id, (rule, o) =>
                        {
                            rule.useCustomProtection = evt.newValue != 0;
                            if (evt.newValue != 0) rule.clusterProtection = (MeshProtection)(evt.newValue - 1);
                        });
                        SetSelectTooltip(protection, protectionChoices, evt.newValue);
                        protection.tooltip = ProtectionTooltip(options, session.PageMeshRule(id));
                        RefreshProtectionSummary();
                        RefreshStatus();
                    });
                    occlusion.RegisterValueChangedCallback(evt =>
                    {
                        EditRule(id, (rule, o) => rule.occlusionRole = (OcclusionRole)evt.newValue);
                        SetSelectTooltip(occlusion, occlusionChoices, evt.newValue);
                        RefreshOcclusionSummary();
                        RefreshStatus();
                    });
                    ratioSlider.RegisterValueChangedCallback(evt =>
                    {
                        Edit(o => SetIndividualRatio(o, id, evt.newValue));
                        RefreshRatioControls();
                    });
                    targetModeSelect.RegisterValueChangedCallback(evt =>
                    {
                        var rule = session.PageMeshRule(id);
                        if (evt.newValue == 1)
                        {
                            int target = rule != null && rule.useTargetTriangles
                                ? rule.targetTriangles
                                : ResolveTargetTriangles(options, rule, triangles);
                            Edit(o => SetIndividualTarget(o, id, triangles, target));
                        }
                        else
                        {
                            float ratio = ResolveRatio(options, rule, triangles);
                            Edit(o => SetIndividualRatio(o, id, ratio));
                        }
                        RenderRows();
                    });
                    targetField.RegisterValueChangedCallback(evt =>
                    {
                        int next = ClampMeshTarget(triangles, evt.newValue);
                        if (next != evt.newValue) targetField.SetValueWithoutNotify(next);
                        Edit(o => SetIndividualTarget(o, id, triangles, next));
                        RefreshRatioControls();
                    });
                    ratioButton.clicked += () =>
                    {
                        if (!expanded.Add(id)) expanded.Remove(id);
                        details.style.display = expanded.Contains(id) ? DisplayStyle.Flex : DisplayStyle.None;
                    };
                    resetButton.clicked += () =>
                    {
                        Edit(o => ResetRatio(o, id));
                        RefreshRatioControls();
                    };
                    overrideToggle.RegisterValueChangedCallback(evt =>
                    {
                        if (evt.newValue)
                        {
                            float ratio = EffectiveRatio(options, session.PageMeshRule(id));
                            Edit(o => SetIndividualRatio(o, id, ratio));
                        }
                        else Edit(o => ResetRatio(o, id));
                        RefreshRatioControls();
                    });
                    include.RegisterValueChangedCallback(evt =>
                    {
                        Edit(o =>
                        {
                            o.decimateRendererIds ??= new List<string>();
                            o.decimateDisabledRendererIds ??= new List<string>();
                            if (o.decimateSelectedOnly)
                            {
                                o.decimateDisabledRendererIds.Remove(id);
                                if (evt.newValue) { if (!o.decimateRendererIds.Contains(id)) o.decimateRendererIds.Add(id); }
                                else o.decimateRendererIds.Remove(id);
                            }
                            else
                            {
                                if (evt.newValue) o.decimateDisabledRendererIds.Remove(id);
                                else if (!o.decimateDisabledRendererIds.Contains(id)) o.decimateDisabledRendererIds.Add(id);
                            }
                        });
                    });
                    hideCopy.RegisterValueChangedCallback(evt =>
                    {
                        Edit(o =>
                        {
                            o.excludedObjectIds ??= new List<string>();
                            if (evt.newValue) { if (!o.excludedObjectIds.Contains(id)) o.excludedObjectIds.Add(id); }
                            else o.excludedObjectIds.Remove(id);
                        });
                        RefreshStatus();
                    });
                    tightFit.RegisterValueChangedCallback(evt =>
                        EditRule(id, (rule, o) => rule.coverTightFit = evt.newValue));
                    morphPose.RegisterValueChangedCallback(evt =>
                        EditRule(id, (rule, o) => rule.coverUseCurrentMorphPose = evt.newValue));

                    var rowElement = TableRow("meshes", false, materialCell, protectionSummary, occlusionSummary,
                        targetCell);
                    StyleMeshColumns(rowElement);

                    details.style.display = expanded.Contains(id) ? DisplayStyle.Flex : DisplayStyle.None;
                    details.Add(Row("meshes_include", include, "meshes_include_desc"));
                    details.Add(Row("meshes_column_protect", protection));
                    details.Add(Row("meshes_column_hide", occlusion));
                    details.Add(Row("meshes_override_ratio", overrideToggle));
                    details.Add(Row("meshes_hide_copy", hideCopy, "meshes_hide_copy_desc"));
                    details.Add(Row("meshes_tight", tightFit, "meshes_tight_desc"));
                    details.Add(Row("meshes_morph_pose", morphPose, "meshes_morph_pose_desc"));
                    var boxEnabled = Toggle("next-remove-inside-box-" + id, info.Rule?.removeInsideBox == true,
                        on => EditRule(id, (rule, o) => rule.removeInsideBox = on));
                    details.Add(Row("meshes_remove_inside_box", boxEnabled, "meshes_remove_inside_box_desc", advanced: true));
                    var removalBoxes = info.Rule?.removalBoxes;
                    if (removalBoxes != null)
                    {
                        for (int boxIndex = 0; boxIndex < removalBoxes.Count; boxIndex++)
                        {
                            int capturedIndex = boxIndex;
                            var box = removalBoxes[capturedIndex];
                            if (box == null) continue;
                            var boxCard = new ShikiCard(string.IsNullOrWhiteSpace(box.name)
                                ? T("meshes_box") : box.name);
                            boxCard.AddToClassList("at-next__box-rule");
                            var enabled = Toggle("next-mesh-box-enabled-" + id + "-" + capturedIndex, box.enabled,
                                on => EditRule(id, (rule, o) => rule.removalBoxes[capturedIndex].enabled = on));
                            boxCard.Body.Add(Row("meshes_box_enabled", enabled));
                            var center = new Vector3Field(T("meshes_box_center")) { value = box.bounds.center };
                            center.RegisterValueChangedCallback(evt => EditRule(id,
                                (rule, o) => rule.removalBoxes[capturedIndex].bounds.center = evt.newValue));
                            boxCard.Body.Add(center);
                            var size = new Vector3Field(T("meshes_box_size")) { value = box.bounds.size };
                            size.RegisterValueChangedCallback(evt => EditRule(id, (rule, o) =>
                            {
                                var bounds = rule.removalBoxes[capturedIndex].bounds;
                                bounds.size = new Vector3(Mathf.Max(0.001f, evt.newValue.x),
                                    Mathf.Max(0.001f, evt.newValue.y), Mathf.Max(0.001f, evt.newValue.z));
                                rule.removalBoxes[capturedIndex].bounds = bounds;
                            }));
                            boxCard.Body.Add(size);
                            var removeBox = Button("meshes_box_remove", () =>
                            {
                                EditRule(id, (rule, o) => rule.removalBoxes.RemoveAt(capturedIndex));
                                RenderRows();
                            }, ShikiButtonVariant.Ghost);
                            boxCard.Body.Add(removeBox);
                            details.Add(boxCard);
                        }
                    }
                    var addBox = Button("meshes_box_add", () =>
                    {
                        EditRule(id, (rule, o) =>
                        {
                            rule.removalBoxes ??= new List<RemovalBoxRule>();
                            rule.removalBoxes.Add(new RemovalBoxRule());
                        });
                        RenderRows();
                    }, ShikiButtonVariant.Ghost);
                    details.Add(addBox);
                    var remove = Button("meshes_rule_remove", () =>
                    {
                        var current = session.PageMeshRule(id);
                        if (current == null) return;
                        Edit(o => o.meshRules?.Remove(current));
                        RenderRows();
                    }, ShikiButtonVariant.Ghost);
                    remove.name = "next-mesh-remove-" + id;
                    details.Add(remove);

                    var rowGroup = new VisualElement();
                    rowGroup.style.flexDirection = FlexDirection.Column;
                    rowGroup.Add(rowElement);
                    rowGroup.Add(targetRow);
                    rowGroup.Add(details);
                    rows.Add(rowGroup);
                    rowEntries.Add((id, info.Name, info.Path, rowGroup, details));
                }
                emptyLabel = Text(T(session.Avatar ? "page_no_matches" : "page_choose_avatar"),
                    "at-next__data-empty");
                rows.Add(emptyLabel);
                ApplyFilter();
            }
        }
    }
}
