using System;
using System.Collections.Generic;
using System.Linq;
using SHIKI.UI;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using static AvatarTransmute.NextConversionUi;
using static AvatarTransmute.NextUi;

namespace AvatarTransmute
{
    internal static class NextPhysicsPage
    {
        private static NextSpringMotionPreview livePreview;

        internal static void ParkPreview()
        {
            livePreview?.Park();
        }

        internal static void DisposePreview()
        {
            livePreview?.Dispose();
            livePreview = null;
        }

        internal static void Build(VisualElement root, AvatarTransmuteSession session, bool advanced, Action changed,
            bool indexOnly = false, Action repaintHost = null)
        {
            if (!indexOnly) ParkPreview();
            // Same page class as the Reduce reference: lifts the .at-next__page width cap for the two-column layout.
            root.AddToClassList("at-next__page--optimization");
            var layout = new VisualElement { name = "next-physics-preview-layout" };
            layout.AddToClassList("at-next__optimization-layout");
            var settings = new ScrollView(ScrollViewMode.Vertical) { name = "next-physics-settings" };
            settings.AddToClassList("at-next__optimization-settings");
            settings.contentContainer.AddToClassList("at-next__optimization-settings-content");
            settings.contentContainer.style.flexGrow = 1f;
            settings.contentContainer.style.width = Length.Percent(100f);
            var head = Box("at-next__conversion-head");
            Heading(head, T("physics"), T("desc_physics"));
            settings.Add(head);
            settings.Add(NextMaFinalizeUi.CreateSuccessBanner(session, "next-physics-ma-finalize-success"));
            var guidance = NextMaFinalizeUi.BuildGuidance(session, "ma_finalize_hint_physics",
                "ma_finalize_hint_physics_optional", "next-physics-ma-finalize", null, null,
                "next-physics-ma-finalize-button");
            if (guidance != null) settings.Add(guidance);
            var options = session.PageOptions;
            var settingsCard = Surface();
            settingsCard.AddToClassList("at-next__form");
            var settingsBody = settingsCard.Body;
            settings.Add(settingsCard);
            var version = options.vrmVersion;
            var limit = Row("phys_limit", description: version == VrmSpecVersion.Vrm0 ? "phys_limit_vrm0" : "phys_limit_vrm1");
            limit.name = NextConversionUi.PaletteRowName("phys_limit");
            var stiffness = Row("phys_stiffness", Slider(0, 3, 0.01f, options.stiffnessScale,
                value => Edit(o => o.stiffnessScale = value)), advanced: true);
            limit.SetEnabled(options.convertPhysBones);
            stiffness.SetEnabled(options.convertPhysBones);
            settingsBody.Add(limit);
            if (advanced) settingsBody.Add(stiffness);
            var nodeConstraintRow = Row("phys_node_constraints",
                Toggle("next-export-node-constraints", options.exportNodeConstraints,
                    value => Edit(o => o.exportNodeConstraints = value)),
                "phys_node_constraints_desc");
            nodeConstraintRow.SetEnabled(version == VrmSpecVersion.Vrm1);
            settingsBody.Add(nodeConstraintRow);

            ShikiCard previewCard = null;
            if (!indexOnly)
            {
                previewCard = new ShikiCard(T("phys_live_preview")) { name = "next-physics-preview-pane" };
                previewCard.AddToClassList("at-next__optimization-preview-pane");
                previewCard.Body.AddToClassList("at-next__optimization-preview-body");
                if (session.Avatar)
                {
                    var previewCanvas = new IMGUIContainer { name = "next-physics-preview-canvas" };
                    previewCanvas.AddToClassList("at-next__optimization-preview-canvas");
                    var previewNote = Text(T("phys_live_preview_note"), "at-next__description");
                    previewNote.name = "next-physics-preview-note";
                    var previewStatus = Text("", "at-next__optimization-preview-status");
                    previewCard.Body.Add(previewCanvas);
                    previewCard.Body.Add(previewNote);
                    previewCard.Body.Add(previewStatus);
                    bool reused = livePreview != null && !livePreview.IsDisposed;
                    if (reused)
                    {
                        livePreview.Reattach(previewCanvas, previewStatus, repaintHost);
                    }
                    else
                    {
                        livePreview = new NextSpringMotionPreview(previewCanvas, previewStatus, repaintHost);
                        livePreview.MotionPreset = SpringPreviewMotion.Walk;
                    }
                    livePreview.SyncDirectPreview(session.Avatar, session.PageOptions, session.OutputTarget);
                    livePreview.IsPlaying = true;

                    var motionModes = new[]
                    {
                        SpringPreviewMotion.Rest,
                        SpringPreviewMotion.Idle,
                        SpringPreviewMotion.Walk,
                        SpringPreviewMotion.Jog,
                        SpringPreviewMotion.Sprint,
                        SpringPreviewMotion.Jump,
                        SpringPreviewMotion.CrouchWalk,
                        SpringPreviewMotion.Dance,
                        SpringPreviewMotion.Roll,
                        SpringPreviewMotion.Punch,
                        SpringPreviewMotion.Sword
                    };
                    ObjectField clipField = null;
                    var clipWarning = Text("", "at-next__description");
                    clipWarning.name = "next-physics-preview-clip-warning";
                    clipWarning.style.display = DisplayStyle.None;
                    int initialMotionIndex = Array.IndexOf(motionModes, livePreview.MotionPreset);
                    if (initialMotionIndex < 0) initialMotionIndex = 1;
                    var motionSelect = new ShikiSelect(new[]
                    {
                        T("phys_motion_rest"),
                        T("phys_motion_idle"),
                        T("phys_motion_walk"),
                        T("phys_motion_jog"),
                        T("phys_motion_sprint"),
                        T("phys_motion_jump"),
                        T("phys_motion_crouch_walk"),
                        T("phys_motion_dance"),
                        T("phys_motion_roll"),
                        T("phys_motion_punch"),
                        T("phys_motion_sword")
                    }, initialMotionIndex) { name = "next-physics-motion-mode" };
                    motionSelect.RegisterValueChangedCallback(evt =>
                    {
                        if (evt.newValue >= 0 && evt.newValue < motionModes.Length)
                            ApplyMotionPreset(livePreview, clipField, clipWarning, motionModes[evt.newValue]);
                    });
                    previewCard.Body.Add(Row("phys_preview_motion", motionSelect));

                    clipField = new ObjectField { objectType = typeof(AnimationClip), allowSceneObjects = false };
                    clipField.name = "next-physics-preview-clip";
                    if (livePreview.ProjectClip != null) clipField.SetValueWithoutNotify(livePreview.ProjectClip);
                    clipField.RegisterValueChangedCallback(evt =>
                        ApplyClipSelection(livePreview, clipField, clipWarning, evt.newValue as AnimationClip));
                    previewCard.Body.Add(Row("phys_preview_clip", clipField, "phys_preview_clip_desc"));
                    previewCard.Body.Add(clipWarning);

                    var actions = Box("at-next__data-toolbar");
                    ShikiButton playPauseButton = null;
                    playPauseButton = Button("phys_preview_pause", () =>
                    {
                        if (livePreview == null) return;
                        livePreview.IsPlaying = !livePreview.IsPlaying;
                        if (playPauseButton != null)
                            playPauseButton.text = T(livePreview.IsPlaying ? "phys_preview_pause" : "phys_preview_play");
                    }, ShikiButtonVariant.Secondary);
                    playPauseButton.name = "next-physics-preview-play-pause";
                    actions.Add(playPauseButton);
                    actions.Add(Button("phys_preview_shake", () => livePreview?.TriggerShake(), ShikiButtonVariant.Secondary));
                    actions.Add(Button("phys_preview_wind", () => livePreview?.TriggerWindGust(new Vector3(0.18f, 0f, 0.08f)), ShikiButtonVariant.Secondary));
                    actions.Add(Button("phys_preview_reset", () => livePreview?.ResetPose(), ShikiButtonVariant.Ghost));
                    previewCard.Body.Add(actions);
                }
                else
                {
                    var emptyPreview = Text(T("page_choose_avatar"), "at-next__data-empty");
                    emptyPreview.name = "next-physics-preview-empty";
                    previewCard.Body.Add(emptyPreview);
                }
            }

            var table = Surface();
            table.Body.AddToClassList("at-next__data-body");
            var toolbar = Box("at-next__data-toolbar");
            var badges = Box("at-next__data-badges");
            var rows = new VisualElement();
            var rowEntries = new List<(string Name, string Path, string Colliders, VisualElement Row)>();
            VisualElement emptyLabel = null;
            string query = "";
            table.Body.Add(toolbar);
            table.Body.Add(TableRow("physics", true, Text(T("phys_chain")), Text(T("phys_joints")),
                Text(T("phys_colliders")), Text(T("phys_status"))));
            table.Body.Add(rows);
            settings.Add(table);

            layout.Add(settings);
            if (previewCard != null) layout.Add(previewCard);
            root.Add(layout);
            AttachPreviewPageLayout(root, layout, settings, previewCard);

            var analysis = new AvatarReport();
            var sources = new List<PhysicsSource>();
            if (session.Avatar && !indexOnly)
            {
                try
                {
                    sources = PhysicsSource.Read(session.Avatar, analysis);
                    PhysicsSource.AddManual(session.Avatar, sources, options, analysis);
                }
                catch (InvalidOperationException e)
                {
                    analysis.Add(Severity.Error, "PHYSICS_ANALYSIS_FAILED", "", e.Message);
                }
            }
            var sourceRows = sources.Select(source =>
            {
                var own = new AvatarReport();
                ConversionDiagnostics.Physics(source, own);
                string path = AvatarIds.Label(session.Avatar.transform, source.root);
                var analyzed = session.Report?.findings.Where(f => IsPhysicsFinding(f) &&
                    (f.path == path || f.path == source.root.name || f.path == source.component.name))
                    .ToArray() ?? Array.Empty<Finding>();
                var notes = own.findings.Where(f => version != VrmSpecVersion.Vrm1 ||
                        f.code != "PHYSICS_MODE_APPROXIMATION" || !f.message.StartsWith("limitType=", StringComparison.Ordinal))
                    .Concat(analyzed).Where(f => f.code != "PHYSBONE_APPROXIMATION").ToArray();
                bool fixedChain = analyzed.Any(f => f.code == "SPRING_CHAIN_FIXED");
                bool approximate = notes.Any(f => f.severity == Severity.Warning || f.severity == Severity.Error);
                var ignored = new HashSet<Transform>(source.ignored);
                foreach (var other in sources.Where(o => o != source && o.root != source.root && o.root.IsChildOf(source.root)))
                    ignored.Add(other.root);
                int joints = CountSourceJoints(source.root, ignored);
                string colliders = string.Join(", ", source.colliders.Where(c => c && AvatarAnalyzer.IsEnabled(c))
                    .GroupBy(c => c.name).Select(g => g.Count() == 1 ? g.Key : F("phys_collider_count", g.Key, g.Count())));
                return (source.root.name, path, joints, colliders, fixedChain, approximate, notes);
            }).ToArray();
            settingsBody.Insert(0, Row("phys_convert", Toggle("next-convert-physbones", options.convertPhysBones, value =>
            {
                Edit(o => o.convertPhysBones = value);
                stiffness.SetEnabled(value);
                limit.SetEnabled(value);
                RenderRows();
            })));
            Search("phys_search", toolbar, value => { query = value; ApplyFilter(); });
            toolbar.Add(badges);
            if (!indexOnly) RenderRows();

            void Edit(Action<VrmExportOptions> edit)
            {
                session.EditPageSettings(T("physics"), edit);
                changed();
                SyncLivePreview();
            }

            void SyncLivePreview()
            {
                if (livePreview == null || !session.Avatar) return;
                livePreview.SyncDirectPreview(session.Avatar, session.PageOptions, session.OutputTarget);
            }

            void ApplyFilter()
            {
                int visibleCount = 0;
                for (int i = 0; i < rowEntries.Count; i++)
                {
                    var entry = rowEntries[i];
                    bool visible = Matches(query, entry.Name, entry.Path, entry.Colliders);
                    entry.Row.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;
                    if (visible) visibleCount++;
                }
                if (emptyLabel != null)
                    emptyLabel.style.display = visibleCount == 0 ? DisplayStyle.Flex : DisplayStyle.None;
            }

            void RenderRows()
            {
                rows.Clear();
                rowEntries.Clear();
                badges.Clear();
                if (options.convertPhysBones)
                {
                    AddCount("phys_analyzed_count", sourceRows.Count(r => !r.fixedChain && !r.approximate), ShikiBadgeVariant.Success);
                    AddCount("phys_approx_count", sourceRows.Count(r => !r.fixedChain && r.approximate), ShikiBadgeVariant.Warning);
                }
                foreach (var item in sourceRows)
                {
                    var status = new ShikiBadge(T(!options.convertPhysBones ? "phys_disabled" :
                            item.fixedChain ? "phys_fixed" : item.approximate ? "page_approximation" : "phys_analyzed"),
                        !options.convertPhysBones || item.fixedChain ? ShikiBadgeVariant.Neutral :
                            item.approximate ? ShikiBadgeVariant.Warning : ShikiBadgeVariant.Success);
                    status.tooltip = string.Join("\n", item.notes.Select(FindingTitle));
                    var rowElement = TableRow("physics", false, Cell(item.name, item.path), Text(item.joints.ToString(), "at-next__joint-count"),
                        Text(string.IsNullOrEmpty(item.colliders) ? "—" : item.colliders, "at-next__data-name"), status);
                    rows.Add(rowElement);
                    rowEntries.Add((item.name, item.path, item.colliders, rowElement));
                }
                emptyLabel = Text(T(session.Avatar ? "page_no_matches" : "page_choose_avatar"),
                    "at-next__data-empty");
                rows.Add(emptyLabel);
                ShowNotes(rows, analysis.findings.Where(f => f.severity != Severity.Info).ToArray());
                ApplyFilter();
            }

            void AddCount(string key, int count, ShikiBadgeVariant variant)
            {
                if (count > 0) badges.Add(new ShikiBadge(F(key, count), variant));
            }
        }

        internal static void ApplyClipSelection(NextSpringMotionPreview preview, ObjectField clipField,
            Label clipWarning, AnimationClip clip)
        {
            if (clip != null && !HumanoidClipMotion.IsHumanoidClip(clip))
            {
                clipField?.SetValueWithoutNotify(null);
                if (preview != null) preview.ProjectClip = null;
                clipWarning.text = T("phys_preview_clip_humanoid");
                clipWarning.style.display = DisplayStyle.Flex;
                return;
            }
            clipWarning.style.display = DisplayStyle.None;
            if (preview != null) preview.ProjectClip = clip;
        }

        internal static void ApplyMotionPreset(NextSpringMotionPreview preview, ObjectField clipField,
            Label clipWarning, SpringPreviewMotion preset)
        {
            if (preview == null) return;
            preview.MotionPreset = preset;
            preview.ProjectClip = null;
            clipField?.SetValueWithoutNotify(null);
            clipWarning.style.display = DisplayStyle.None;
        }

        private static int CountSourceJoints(Transform joint, HashSet<Transform> ignored)
        {
            if (ignored.Contains(joint)) return 0;
            int count = 1;
            foreach (Transform child in joint) count += CountSourceJoints(child, ignored);
            return count;
        }
    }
}
