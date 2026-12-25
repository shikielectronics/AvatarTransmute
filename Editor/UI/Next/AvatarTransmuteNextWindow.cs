using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SHIKI.UI;
using SHIKI.UI.Icons;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using static AvatarTransmute.NextUi;

namespace AvatarTransmute
{
    internal sealed class AvatarTransmuteNextWindow : EditorWindow
    {
        internal const string ModePreference = "AvatarTransmute.Next.Advanced";
        private const string MenuPath = "Tools/SHIKI Avatar Tools/Avatar Transmute";
        private static readonly string[] Languages = SHIKI.UI.ShikiLanguage.Settings;
        private static readonly string[] LanguageNames = SHIKI.UI.ShikiLanguage.Names;
        private static readonly string[] LanguageCodes = SHIKI.UI.ShikiLanguage.Codes;

        private AvatarTransmuteSession session;
        private ShikiAppShell shell;
        private ShikiStatusBar status;
        private ShikiButton validateButton, exportButton;
        private Button paletteButton;
        private VisualElement paletteScrim;
        private VisualElement palettePlaceholder;
        private TextField paletteSearch;
        private ScrollView paletteResults;
        private readonly Dictionary<string, NextPaletteEntryDefinition> discoveredPaletteSettings =
            new Dictionary<string, NextPaletteEntryDefinition>(StringComparer.Ordinal);
        private readonly NextPaletteSelectionModel paletteSelection = new NextPaletteSelectionModel();
        private List<NextPaletteEntry> filteredPaletteEntries = new List<NextPaletteEntry>();
        private readonly List<Button> paletteEntryButtons = new List<Button>();
        private NextIncrementalPreviewRunner<List<NextPaletteEntryDefinition>> paletteRunner;
        private string paletteRunnerKey;
        private bool paletteOpen;
        private ShikiSegmented targetSegment;
        private ShikiButton clusterTarget;
        private ShikiIconButton languageButton;
        private Label languageCode;
        private NextAvatarSnapshot snapshot;
        private NextReportPage reportPage;
        private readonly NextExpressionsPage expressionsPage = new NextExpressionsPage();
        private NextPage page;
        private bool isAdvanced, sidebarCollapsed, working;
        private bool initialized;
        private string progressStage;
        private float? progressFraction;
        private IVisualElementScheduledItem pendingValidation;
        private IVisualElementScheduledItem pendingHierarchyRefresh;
        private int observedHierarchySignature;
        private string paletteIndexCacheKey;
        internal int HierarchyRefreshCount { get; private set; }
        internal int PaletteIndexBuildCount { get; private set; }
        private string observedLanguage;
        private int observedLanguageIndex;
        private string observedExportSettings;
        private string observedAvatarSelection;
        private ExportResult lastOutput;
        private TimeSpan lastDuration;

        [MenuItem(MenuPath)]
        private static void OpenPreview() => GetWindow<AvatarTransmuteNextWindow>().Show();

        private void OnEnable()
        {
            minSize = new Vector2(520, 320);
            titleContent = new GUIContent(T("window"));
            Undo.undoRedoPerformed += OnUndoRedo;
        }

        public void CreateGUI()
        {
            if (session == null)
            {
                var current = new AvatarTransmuteSession(AvatarTransmuteWindowState.instance, inlineOutput: true);
                current.Initialize();
                current.RestorePreviewAvatar();
                BindSession(current);
                initialized = true;
            }
            isAdvanced = EditorPrefs.GetBool(ModePreference);
            observedExportSettings = session.PreviewSettingsKey();
            observedAvatarSelection = session.SelectedAvatarId;
            snapshot = session.InspectPreviewAvatar();
            Build();
            if (initialized && session.LastValidation == null) QueueValidation();
        }

        internal void BindSession(AvatarTransmuteSession value)
        {
            UnsubscribeSession();
            session = value;
            session.OutputProgress += OnOutputProgress;
            session.ExportCompleted += OnExportCompleted;
            session.OptimizationChanged += OnOptimizationChanged;
            session.PreviewSnapshotUpdated += OnPreviewSnapshotUpdated;
            session.FinalizeCopyStateChanged += OnFinalizeCopyStateChanged;
        }

        private void UnsubscribeSession()
        {
            if (session == null) return;
            session.OutputProgress -= OnOutputProgress;
            session.ExportCompleted -= OnExportCompleted;
            session.OptimizationChanged -= OnOptimizationChanged;
            session.PreviewSnapshotUpdated -= OnPreviewSnapshotUpdated;
            session.FinalizeCopyStateChanged -= OnFinalizeCopyStateChanged;
        }

        private void OnFinalizeCopyStateChanged()
        {
            if (session == null || shell == null || session.FinalizeCopyRunning) return;
            if (!string.IsNullOrEmpty(session.FinalizeCopyError))
            {
                RefreshPage();
                ShowFinalizeToast(ShikiToastVariant.Error, session.FinalizeCopyError);
                return;
            }
            if (string.IsNullOrEmpty(session.FinalizeCopyNotice)) return;
            lastOutput = null;
            RefreshAvatar();
            ShowFinalizeToast(ShikiToastVariant.Success, session.FinalizeCopyNotice);
        }

        private void ShowFinalizeToast(ShikiToastVariant variant, string message)
        {
            if (shell == null) return;
            var title = variant == ShikiToastVariant.Success
                ? T("ma_finalize_switched_title")
                : T("ma_finalize_failed_title");
            shell.Toasts.Show(new ShikiToast(variant, title, message));
        }

        private void OnPreviewSnapshotUpdated()
        {
            if (session == null || shell == null || working) return;
            snapshot = session.InspectPreviewAvatar();
            UpdateAvatarChip();
            RefreshIndicators();
            UpdateStatus();
            if (page == NextPage.Overview) RefreshPage();
        }

        private void OnOptimizationChanged() => session?.RefreshSceneDecimateSoon();

        private void OnDisable()
        {
            Undo.undoRedoPerformed -= OnUndoRedo;
            expressionsPage.DisposePreview();
            NextPhysicsPage.DisposePreview();
            NextOutfitsPage.DisposePreview();
            NextOptimizationPreview.DisposeWithin(rootVisualElement);
            pendingValidation?.Pause();
            pendingHierarchyRefresh?.Pause();
            paletteRunner?.Dispose();
            paletteRunner = null;
            paletteRunnerKey = null;
            session?.ClearOptimizationPageState();
            session?.CancelFinalizeCopyReservation();
            UnsubscribeSession();
            if (initialized && session != null) session.FlushPreviewSettings();
            session?.DisposePreviewWork();
            session = null;
            shell = null;
            initialized = false;
        }

        private void OnFocus()
        {
            if (!initialized || shell == null || working) return;
            Localizer.RefreshSetting();
            if (observedLanguage != Localizer.Setting || observedLanguageIndex != Localizer.LanguageIndex)
            {
                sidebarCollapsed = shell.Sidebar.UserCollapsed;
                Build();
            }
            bool avatarChanged = observedAvatarSelection != session.SelectedAvatarId;
            bool settingsChanged = observedExportSettings != session.PreviewSettingsKey();
            if (!avatarChanged && !settingsChanged) return;
            if (avatarChanged)
            {
                session.RestorePreviewAvatar();
                lastOutput = null;
            }
            RefreshAvatar();
        }

        private void OnLostFocus()
        {
            if (initialized) session?.FlushPreviewSettings();
        }

        private void OnHierarchyChange()
        {
            if (shell == null || working) return;
            var previous = session.Avatar;
            session.RestorePreviewAvatar();
            bool avatarChanged = !ReferenceEquals(session.Avatar, previous);
            int nextSignature = ComputeAvatarHierarchySignature(session.Avatar);
            if (!avatarChanged && nextSignature == observedHierarchySignature) return;
            observedHierarchySignature = nextSignature;
            if (avatarChanged) lastOutput = null;

            pendingHierarchyRefresh?.Pause();
            pendingHierarchyRefresh = shell.schedule.Execute(ApplyHierarchyChange).StartingIn(200);
        }

        private void ApplyHierarchyChange()
        {
            if (shell == null || working || session == null) return;
            HierarchyRefreshCount++;
            paletteIndexCacheKey = null;
            session.InvalidateExpressions();
            // The conversion pipeline can create temporary hierarchy objects.
            // Refresh live counts without retriggering that pipeline from a hierarchy notification.
            snapshot = session.InspectPreviewAvatar(forceGeometryRefresh: true);
            UpdateAvatarChip();
            UpdateTargetControls();
            RefreshPage();
        }

        private static int ComputeAvatarHierarchySignature(GameObject avatar)
        {
            if (!avatar) return 0;
            unchecked
            {
                int hash = avatar.GetInstanceID() * 397;
                hash = (hash * 31) ^ (avatar.activeInHierarchy ? 1 : 0);
                var transforms = avatar.GetComponentsInChildren<Transform>(true);
                hash = (hash * 31) ^ transforms.Length;
                var renderers = avatar.GetComponentsInChildren<Renderer>(true);
                hash = (hash * 31) ^ renderers.Length;
                for (int i = 0; i < renderers.Length; i++)
                {
                    var r = renderers[i];
                    if (!r) continue;
                    hash = (hash * 31) ^ r.GetInstanceID();
                    hash = (hash * 31) ^ (r.enabled && r.gameObject.activeInHierarchy ? 1 : 0);
                }
                return hash;
            }
        }

        private void RefreshAvatar()
        {
            session.InvalidatePreviewValidation();
            observedExportSettings = session.PreviewSettingsKey();
            observedAvatarSelection = session.SelectedAvatarId;
            snapshot = session.InspectPreviewAvatar();
            UpdateAvatarChip();
            RefreshPage();
            QueueValidation();
        }

        private void Build()
        {
            pendingValidation?.Pause();
            pendingHierarchyRefresh?.Pause();
            paletteRunner?.Cancel();
            paletteRunnerKey = null;
            paletteIndexCacheKey = null;
            observedHierarchySignature = ComputeAvatarHierarchySignature(session?.Avatar);
            observedLanguage = Localizer.Setting;
            observedLanguageIndex = Localizer.LanguageIndex;
            titleContent = new GUIContent(T("window"));
            var root = rootVisualElement;
            NextOptimizationPreview.DisposeWithin(root);
            expressionsPage.DisposePreview();
            NextPhysicsPage.DisposePreview();
            NextOutfitsPage.DisposePreview();
            root.Clear();
            // CreateGUI and language changes both rebuild the shell with the resolved locale.
            ShikiPanel.Attach(root, Languages[observedLanguageIndex + 1]);
            root.style.flexGrow = 1;
            var style = AssetDatabase.LoadAssetAtPath<StyleSheet>(Path.Combine(PackageFolder, "Editor/UI/Next/AvatarTransmuteNext.uss").Replace('\\', '/'));
            if (style != null && !root.styleSheets.Contains(style)) root.styleSheets.Add(style);

            var sidebar = new ShikiSidebar(T("sidebar_toggle"), T("collapse")) { Collapsed = sidebarCollapsed };
            shell = new ShikiAppShell(T("product"), PackageVersion, sidebar);
            shell.AddToClassList("at-next");
            shell.RegisterCallback<GeometryChangedEvent>(evt =>
            {
                shell.EnableInClassList("at-next--narrow", evt.newRect.width < 880);
                shell.EnableInClassList("at-next--compact", evt.newRect.width < 800);
                shell.EnableInClassList("at-next--tiny", evt.newRect.width < 620);
            });
            root.Add(shell);
            BuildHeader();
            BuildSidebar();

            status = new ShikiStatusBar(T("cancel"));
            var paletteShortcut = Text(PaletteShortcut("K"), "at-next__palette-shortcut");
            paletteShortcut.name = "next-palette-shortcut-hint";
            status.Actions.Add(paletteShortcut);
            validateButton = Button("validate", () => RunValidation(), ShikiButtonVariant.Secondary);
            exportButton = new ShikiButton(T("export_vrm"), ShikiButtonVariant.Primary, ShikiButtonSize.Lg,
                new SvgIcon("upload"), ExportVrm);
            status.Actions.Add(validateButton);
            status.Actions.Add(exportButton);
            shell.StatusBarSlot.Add(status);
            // Quiet living backdrop behind the page content (below the scroll area, never over the sidebar).
            shell.MainContent.parent.Insert(0, new ShikiAmbientBackground { name = "next-ambient-background", Intensity = 0.8f });
            RefreshPage();
            BuildPalette();
        }

        private ShikiAvatarChip avatarChip;
        private void BuildHeader()
        {
            avatarChip = new ShikiAvatarChip(OpenAvatarPicker) { name = "next-avatar-chip" };
            avatarChip.AddToClassList("at-next__avatar");
            avatarChip.RegisterCallback<DragUpdatedEvent>(evt =>
            {
                if (!DraggedAvatar()) return;
                DragAndDrop.visualMode = DragAndDropVisualMode.Copy;
                evt.StopPropagation();
            });
            avatarChip.RegisterCallback<DragPerformEvent>(evt =>
            {
                var avatar = DraggedAvatar();
                if (!avatar) return;
                DragAndDrop.AcceptDrag();
                SetAvatar(avatar);
                evt.StopPropagation();
            });
            UpdateAvatarChip();
            shell.HeaderCenter.Add(avatarChip);

            targetSegment = new ShikiSegmented(new[] { T("vrm1"), T("vrm0") },
                session.OutputVersion == VrmSpecVersion.Vrm0 ? 1 : 0);
            targetSegment.name = "next-output-target";
            targetSegment.RegisterValueChangedCallback(evt => ChangeOutputVersion(evt.newValue));
            int optionIndex = 0;
            foreach (var option in targetSegment.Children())
            {
                int index = optionIndex++;
                option.RegisterCallback<ClickEvent>(_ => ChangeOutputVersion(index));
            }
            shell.HeaderRight.Add(targetSegment);

            clusterTarget = new ShikiButton(T("cluster"), ShikiButtonVariant.Secondary)
                { name = "next-output-cluster" };
            clusterTarget.AddToClassList("at-next__target-cluster");
            clusterTarget.tooltip = T("cluster_target_tooltip");
            clusterTarget.clicked += ToggleCluster;
            shell.HeaderRight.Add(clusterTarget);
            UpdateTargetControls();

            var mode = new ShikiSegmented(new[] { T("simple"), T("advanced") }, isAdvanced ? 1 : 0);
            mode.name = "next-mode";
            mode.RegisterValueChangedCallback(evt => SetAdvanced(evt.newValue == 1));
            shell.HeaderRight.Add(mode);

            paletteButton = new ShikiIconButton(T("palette_open"), "search", OpenPalette)
                { name = "next-palette" };
            shell.HeaderRight.Add(paletteButton);

            int languageIndex = Mathf.Clamp(Array.IndexOf(Languages, Localizer.Setting), 0, Languages.Length - 1);
            var language = Box("at-next__language");
            language.name = "next-language";
            language.tooltip = F("language", LanguageNames[languageIndex]);
            languageButton = new ShikiIconButton(T("language"), "globe", OpenLanguageMenu)
                { name = "next-language-menu" };
            languageButton.tooltip = F("language", LanguageNames[languageIndex]);
            language.Add(languageButton);
            languageCode = Text(LanguageCodes[languageIndex], "at-next__language-code");
            languageCode.tooltip = LanguageNames[languageIndex];
            languageCode.pickingMode = PickingMode.Position;
            languageCode.RegisterCallback<ClickEvent>(_ => OpenLanguageMenu());
            language.Add(languageCode);
            shell.HeaderRight.Add(language);
            var theme = new ShikiIconButton(T("theme"), "sun", CycleTheme);
            theme.name = "next-theme";
            shell.HeaderRight.Add(theme);
            var help = new ShikiIconButton(T("help"), "help");
            help.clicked += () => OpenHelpMenu(help);
            shell.HeaderRight.Add(help);
        }

        private void BuildPalette()
        {
            paletteOpen = false;
            rootVisualElement.UnregisterCallback<KeyDownEvent>(OnWindowKeyDown, TrickleDown.TrickleDown);
            rootVisualElement.RegisterCallback<KeyDownEvent>(OnWindowKeyDown, TrickleDown.TrickleDown);

            paletteScrim = new VisualElement { name = "next-palette-scrim" };
            paletteScrim.AddToClassList("at-next__palette-scrim");
            paletteScrim.style.display = DisplayStyle.None;
            paletteScrim.RegisterCallback<KeyDownEvent>(OnPaletteKeyDown, TrickleDown.TrickleDown);
            paletteScrim.RegisterCallback<ClickEvent>(evt =>
            {
                if (evt.target == paletteScrim) ClosePalette();
            });

            var panel = new VisualElement { name = "next-palette-panel" };
            panel.AddToClassList("at-next__palette-panel");
            paletteScrim.Add(panel);

            var searchRow = Box("at-next__palette-search");
            searchRow.Add(new SvgIcon("search") { Size = 16f, pickingMode = PickingMode.Ignore });
            var inputWrap = Box("at-next__palette-input-wrap");
            paletteSearch = new TextField { name = "next-palette-search" };
            paletteSearch.AddToClassList("at-next__palette-input");
            palettePlaceholder = new Label(T("palette_placeholder")) { pickingMode = PickingMode.Ignore };
            palettePlaceholder.AddToClassList("at-next__palette-placeholder");
            inputWrap.Add(paletteSearch);
            inputWrap.Add(palettePlaceholder);
            searchRow.Add(inputWrap);
            panel.Add(searchRow);

            paletteResults = new ScrollView { name = "next-palette-results" };
            paletteResults.AddToClassList("at-next__palette-results");
            panel.Add(paletteResults);
            paletteSearch.RegisterValueChangedCallback(evt =>
            {
                palettePlaceholder.style.display = string.IsNullOrEmpty(evt.newValue)
                    ? DisplayStyle.Flex : DisplayStyle.None;
                RefreshPaletteResults();
            });
            rootVisualElement.Add(paletteScrim);
        }

        private void OpenPalette()
        {
            if (paletteScrim == null) return;
            RequestPaletteIndex();
            paletteOpen = true;
            paletteSearch.SetValueWithoutNotify(string.Empty);
            palettePlaceholder.style.display = DisplayStyle.Flex;
            RefreshPaletteResults();
            paletteScrim.style.display = DisplayStyle.Flex;
            paletteSearch.Focus();
        }

        private void ClosePalette(bool restoreFocus = true)
        {
            if (!paletteOpen) return;
            paletteOpen = false;
            if (paletteScrim != null) paletteScrim.style.display = DisplayStyle.None;
            if (restoreFocus && paletteButton != null) paletteButton.Focus();
        }

        private void RefreshPaletteResults()
        {
            if (paletteResults == null) return;
            paletteResults.Clear();
            paletteEntryButtons.Clear();

            var definitions = new List<NextPaletteEntryDefinition>
            {
                new NextPaletteEntryDefinition("action:export", NextPaletteEntryKind.Action,
                    PaletteTranslations("export_vrm"), icon: "upload", shortcut: PaletteShortcut("E"),
                    invoke: ExportVrm),
                new NextPaletteEntryDefinition("action:validate", NextPaletteEntryKind.Action,
                    PaletteTranslations("validate"), icon: "check-circle", invoke: RunValidation)
            };
            if (session.Avatar)
            {
                definitions.Add(PaletteSetting("mat_matcap", NextPage.Materials,
                    NextConversionUi.PaletteRowName("mat_matcap"), "palette"));
                definitions.Add(PaletteSetting("palette_blink_label", NextPage.Expressions,
                    "next-expression-blink", "smile"));
                definitions.Add(PaletteSetting("outfits", NextPage.Outfits,
                    NextConversionUi.PaletteRowName("outfits"), "shirt"));
            }
            definitions.Add(PaletteSetting("phys_limit", NextPage.Physics,
                NextConversionUi.PaletteRowName("phys_limit"), "wind"));

            foreach (var setting in discoveredPaletteSettings.Values)
                definitions.Add(setting);

            var allEntries = NextPaletteEntryBuilder.Build(definitions);
            filteredPaletteEntries = NextPaletteEntryBuilder.Filter(allEntries, paletteSearch.value);
            paletteSelection.Reset(filteredPaletteEntries.Count);
            if (filteredPaletteEntries.Count == 0)
            {
                var empty = Text(T("palette_no_results"), "at-next__palette-empty");
                paletteResults.Add(empty);
                return;
            }

            NextPaletteEntryKind? lastKind = null;
            for (int i = 0; i < filteredPaletteEntries.Count; i++)
            {
                var entry = filteredPaletteEntries[i];
                if (!lastKind.HasValue || lastKind.Value != entry.Kind)
                {
                    var group = Text(T(entry.Kind == NextPaletteEntryKind.Action
                        ? "palette_actions" : "palette_settings"), "at-next__palette-group");
                    paletteResults.Add(group);
                    lastKind = entry.Kind;
                }

                var item = new Button(() => ActivatePaletteEntry(entry));
                item.name = "next-palette-entry-" + entry.Id.Replace(':', '-');
                item.AddToClassList("at-next__palette-item");
                bool enabled = entry.Id != "action:export" ||
                    (exportButton != null && exportButton.enabledInHierarchy);
                item.SetEnabled(enabled);
                item.EnableInClassList("at-next__palette-item--disabled", !enabled);
                var iconColumn = new VisualElement { pickingMode = PickingMode.Ignore };
                iconColumn.AddToClassList("at-next__palette-item-icon-column");
                var icon = new SvgIcon(entry.Icon) { Size = 16f, pickingMode = PickingMode.Ignore };
                icon.AddToClassList("at-next__palette-item-icon");
                iconColumn.Add(icon);
                item.Add(iconColumn);
                var label = new Label(entry.TitleAt(Localizer.LanguageIndex))
                    { pickingMode = PickingMode.Ignore };
                label.AddToClassList("at-next__palette-item-label");
                item.Add(label);
                if (!string.IsNullOrEmpty(entry.Shortcut))
                {
                    var shortcut = new Label(entry.Shortcut) { pickingMode = PickingMode.Ignore };
                    shortcut.AddToClassList("at-next__palette-key");
                    item.Add(shortcut);
                }
                paletteResults.Add(item);
                paletteEntryButtons.Add(item);
            }
            UpdatePaletteSelection();
        }

        private void UpdatePaletteSelection()
        {
            for (int i = 0; i < paletteEntryButtons.Count; i++)
                paletteEntryButtons[i].EnableInClassList("at-next__palette-item--selected",
                    i == paletteSelection.SelectedIndex);
            if (paletteSelection.SelectedIndex >= 0 && paletteSelection.SelectedIndex < paletteEntryButtons.Count)
                paletteResults.ScrollTo(paletteEntryButtons[paletteSelection.SelectedIndex]);
        }

        private void OnPaletteKeyDown(KeyDownEvent evt)
        {
            if (!paletteOpen) return;
            if (evt.keyCode == KeyCode.Escape)
            {
                ClosePalette();
                evt.StopImmediatePropagation();
            }
            else if (evt.keyCode == KeyCode.UpArrow)
            {
                paletteSelection.Move(-1);
                UpdatePaletteSelection();
                evt.StopImmediatePropagation();
            }
            else if (evt.keyCode == KeyCode.DownArrow)
            {
                paletteSelection.Move(1);
                UpdatePaletteSelection();
                evt.StopImmediatePropagation();
            }
            else if (evt.keyCode == KeyCode.Return || evt.keyCode == KeyCode.KeypadEnter)
            {
                int index = paletteSelection.SelectedIndex;
                if (index >= 0 && index < filteredPaletteEntries.Count)
                    ActivatePaletteEntry(filteredPaletteEntries[index]);
                evt.StopImmediatePropagation();
            }
        }

        private void OnWindowKeyDown(KeyDownEvent evt)
        {
            if (!evt.ctrlKey && !evt.commandKey) return;
            if (evt.keyCode == KeyCode.K)
            {
                if (paletteOpen) ClosePalette();
                else OpenPalette();
                evt.StopImmediatePropagation();
            }
            else if (!paletteOpen && evt.keyCode == KeyCode.E && !IsInsideTextField(evt.target) &&
                     exportButton != null && exportButton.enabledInHierarchy)
            {
                ExportVrm();
                evt.StopImmediatePropagation();
            }
        }

        private static bool IsInsideTextField(object eventTarget)
        {
            var element = eventTarget as VisualElement;
            while (element != null)
            {
                if (element is TextField) return true;
                element = element.parent;
            }
            return false;
        }

        private void ActivatePaletteEntry(NextPaletteEntry entry)
        {
            if (entry.Kind == NextPaletteEntryKind.Setting && entry.Page.HasValue)
            {
                ClosePalette(false);
                NavigateToPaletteSetting(entry.Page.Value, entry.TargetName, entry.RequiresAdvanced);
                return;
            }

            ClosePalette();
            entry.Invoke?.Invoke();
        }

        private void ExportVrm()
        {
            if (exportButton == null || !exportButton.enabledInHierarchy) return;
            StartOutput(() => session.ExportVrm(), "prepare");
        }

        private void NavigateToPaletteSetting(NextPage targetPage, string targetName, bool requiresAdvanced)
        {
            if (requiresAdvanced && !isAdvanced) SetAdvanced(true);
            Navigate(targetPage);
            var target = shell.MainContent.Q<VisualElement>(targetName);
            if (target == null)
            {
                if (paletteButton != null) paletteButton.Focus();
                return;
            }

            var highlight = target;
            while (highlight.parent != null && !highlight.ClassListContains("shiki-form-row") &&
                   !highlight.ClassListContains("at-next__expression-preset"))
                highlight = highlight.parent;
            highlight.AddToClassList("at-next__palette-highlight");
            shell.MainContent.ScrollTo(highlight);

            var focusTarget = FirstFocusable(target);
            if (focusTarget != null) focusTarget.Focus();
            else if (paletteButton != null) paletteButton.Focus();
        }

        private static VisualElement FirstFocusable(VisualElement element)
        {
            if (element == null) return null;
            if (element.focusable && element.enabledInHierarchy) return element;
            foreach (var child in element.Children())
            {
                var found = FirstFocusable(child);
                if (found != null) return found;
            }
            return null;
        }

        private void RememberPaletteSettings(VisualElement pageContent, NextPage currentPage)
        {
            var settings = NextPaletteSettingsIndexer.CollectFromPage(pageContent, currentPage,
                (targetPage, key, targetName, requiresAdvanced) => PaletteSetting(key, targetPage,
                    targetName, PaletteIcon(targetPage), requiresAdvanced));
            foreach (var setting in settings)
            {
                if (discoveredPaletteSettings.ContainsKey(setting.Id)) continue;
                discoveredPaletteSettings.Add(setting.Id, setting);
            }
        }

        private void IndexAllPaletteSettings()
        {
            RequestPaletteIndex();
            paletteRunner?.DriveToCompletion();
        }

        private void RequestPaletteIndex()
        {
            string cacheKey = (session.Avatar ? session.Avatar.GetInstanceID() : 0) + "|" + Localizer.LanguageIndex;
            if (discoveredPaletteSettings.Count > 0 && string.Equals(paletteIndexCacheKey, cacheKey, StringComparison.Ordinal))
                return;
            if (paletteRunner == null)
                paletteRunner = new NextIncrementalPreviewRunner<List<NextPaletteEntryDefinition>>(0d, 0.0035);
            if (paletteRunner.IsRunning && string.Equals(paletteRunnerKey, cacheKey, StringComparison.Ordinal))
                return;

            PaletteIndexBuildCount++;
            paletteRunnerKey = cacheKey;
            paletteRunner.Request(() => new PaletteIndexJob(this), settings =>
            {
                if (!string.Equals(paletteRunnerKey, cacheKey, StringComparison.Ordinal)) return;
                discoveredPaletteSettings.Clear();
                foreach (var setting in settings)
                {
                    if (setting == null || discoveredPaletteSettings.ContainsKey(setting.Id)) continue;
                    discoveredPaletteSettings.Add(setting.Id, setting);
                }
                paletteIndexCacheKey = cacheKey;
                if (paletteOpen) RefreshPaletteResults();
            });
        }

        private sealed class PaletteIndexJob : NextIncrementalPreviewJob<List<NextPaletteEntryDefinition>>
        {
            private static readonly NextPage[] Pages =
            {
                NextPage.Materials, NextPage.Expressions, NextPage.Outfits, NextPage.Physics,
                NextPage.Meta, NextPage.Reduce, NextPage.Covered, NextPage.Bones,
                NextPage.Structure, NextPage.Meshes, NextPage.Export
            };

            private readonly AvatarTransmuteNextWindow owner;
            private readonly List<NextPaletteEntryDefinition> settings =
                new List<NextPaletteEntryDefinition>();
            private int index;
            private bool complete;

            internal PaletteIndexJob(AvatarTransmuteNextWindow owner)
            {
                this.owner = owner;
            }

            internal override bool IsComplete => complete;
            internal override float Progress => Pages.Length == 0 ? 1f :
                Mathf.Clamp01(index / (float)Pages.Length);

            internal override void Step(NextPreviewWorkBudget budget)
            {
                if (complete) return;
                while (index < Pages.Length && budget.HasTime)
                {
                    var page = Pages[index++];
                    var content = new VisualElement();
                    owner.BuildPaletteSettingsPage(page, content);
                    settings.AddRange(NextPaletteSettingsIndexer.CollectFromPage(content, page,
                        (targetPage, key, targetName, requiresAdvanced) => PaletteSetting(key, targetPage,
                            targetName, PaletteIcon(targetPage), requiresAdvanced)));
                }
                if (index >= Pages.Length) complete = true;
            }

            internal override List<NextPaletteEntryDefinition> TakeResult() => settings;
        }

        private void BuildPaletteSettingsPage(NextPage targetPage, VisualElement content)
        {
            switch (targetPage)
            {
                case NextPage.Materials:
                    NextMaterialsPage.Build(content, session, true, OnPageSettingsChanged, indexOnly: true);
                    break;
                case NextPage.Expressions:
                    new NextExpressionsPage().Build(content, session, true, OnPageSettingsChanged, indexOnly: true);
                    break;
                case NextPage.Physics:
                    NextPhysicsPage.Build(content, session, true, OnPageSettingsChanged, indexOnly: true);
                    break;
                case NextPage.Meta:
                    NextMetaPage.Build(content, session, true, OnPageSettingsChanged);
                    break;
                case NextPage.Outfits:
                    NextOutfitsPage.Build(content, session, true, OnPageSettingsChanged, indexOnly: true);
                    break;
                case NextPage.Reduce:
                    NextReducePage.Build(content, session, true, OnOptimizationSettingsChanged,
                        () => StartOutput(() => session.GenerateOptimizedCopy(), "prepare"), UseOptimizedCopy,
                        () => { }, indexOnly: true);
                    break;
                case NextPage.Covered:
                    NextCoveredPage.Build(content, session, true, OnOptimizationSettingsChanged, () => { },
                        indexOnly: true);
                    break;
                case NextPage.Bones:
                    NextBonesPage.Build(content, session, true, OnOptimizationSettingsChanged, () => { },
                        indexOnly: true);
                    break;
                case NextPage.Structure:
                    NextStructurePage.Build(content, session, true, OnOptimizationSettingsChanged,
                        indexOnly: true);
                    break;
                case NextPage.Meshes:
                    NextMeshesPage.Build(content, session, true, OnOptimizationSettingsChanged, indexOnly: true);
                    break;
                case NextPage.Export:
                    NextExportPage.Build(content, session, lastOutput, lastDuration, ChangeOutputLimit,
                        ChooseDestination, Compare, indexOnly: true);
                    break;
            }
        }

        private static NextPaletteEntryDefinition PaletteSetting(string labelKey, NextPage targetPage,
            string targetName, string icon, bool requiresAdvanced = false)
        {
            return new NextPaletteEntryDefinition(PaletteSettingId(labelKey, targetPage),
                NextPaletteEntryKind.Setting, PaletteTranslations(labelKey),
                PaletteTranslations(PageKey(targetPage)), icon: icon, page: targetPage, targetName: targetName,
                requiresAdvanced: requiresAdvanced);
        }

        private static string PaletteSettingId(string key, NextPage targetPage) =>
            "setting:" + PageKey(targetPage) + ":" + key;

        private static string PaletteIcon(NextPage targetPage) => targetPage switch
        {
            NextPage.Materials => "palette",
            NextPage.Expressions => "smile",
            NextPage.Physics => "wind",
            NextPage.Meta => "id-card",
            NextPage.Outfits => "shirt",
            NextPage.Reduce => "triangle",
            NextPage.Covered => "eye-off",
            NextPage.Bones => "bone",
            NextPage.Structure => "layers",
            NextPage.Meshes => "box",
            NextPage.Export => "upload",
            _ => "list"
        };

        private static string[] PaletteTranslations(string key)
        {
            string localizedKey = key.StartsWith("ui.next.", StringComparison.Ordinal)
                ? key : "ui.next." + key;
            var translations = Localizer.GetTranslations(localizedKey);
            if (translations != null)
                return (string[])translations.Clone();
            string fallback = Localizer.Get(localizedKey);
            return new[] { fallback, fallback, fallback, fallback, fallback };
        }

        private static string PaletteShortcut(string key) =>
            Application.platform == RuntimePlatform.OSXEditor ? "⌘" + key : "Ctrl+" + key;

        private void UpdateAvatarChip()
        {
            var name = session.Avatar ? session.Avatar.name : T("choose_avatar");
            var details = session.Avatar
                ? F("chip_info", T(snapshot.Humanoid ? "humanoid" : "non_humanoid"),
                    snapshot.Renderers, snapshot.Materials)
                : string.Empty;
            avatarChip.SetContent(name, details, session.Avatar ? name + " · " + details : T("avatar_picker"));
        }

        private static GameObject DraggedAvatar() => DragAndDrop.objectReferences.Length == 1
            ? DragAndDrop.objectReferences[0] as GameObject : null;

        private void OpenAvatarPicker()
        {
            var dialog = new ShikiDialog(T("choose_avatar"), T("close"));
            var field = new ObjectField(T("avatar_field")) { objectType = typeof(GameObject), allowSceneObjects = true };
            field.SetValueWithoutNotify(session.Avatar);
            dialog.Body.Add(field);
            dialog.Body.Add(Text(T("avatar_picker"), "at-next__description"));
            dialog.Footer.Add(Button("apply", () =>
            {
                dialog.Close();
                SetAvatar(field.value as GameObject);
            }, ShikiButtonVariant.Primary));
            dialog.Show(shell, avatarChip);
        }

        private void SetAvatar(GameObject avatar)
        {
            if (session.Avatar == avatar) return;
            session.ChangeAvatar(avatar);
            discoveredPaletteSettings.Clear();
            observedExportSettings = session.PreviewSettingsKey();
            observedAvatarSelection = session.SelectedAvatarId;
            lastOutput = null;
            snapshot = session.InspectPreviewAvatar();
            sidebarCollapsed = shell.Sidebar.UserCollapsed;
            Build();
            QueueValidation();
        }

        private void BuildSidebar()
        {
            var sidebar = shell.Sidebar;
            var prep = sidebar.AddGroup(T("group_prepare"));
            var convert = sidebar.AddGroup(T("group_convert"));
            var optimize = sidebar.AddGroup(T("group_optimize"));
            var output = sidebar.AddGroup(T("group_output"));
            Add(prep, NextPage.Overview, "home");
            Add(convert, NextPage.Materials, "palette");
            Add(convert, NextPage.Expressions, "smile");
            Add(convert, NextPage.Outfits, "shirt");
            Add(convert, NextPage.Physics, "wind");
            Add(convert, NextPage.Meta, "id-card");
            Add(optimize, NextPage.Reduce, "triangle");
            Add(optimize, NextPage.Covered, "eye-off");
            Add(optimize, NextPage.Bones, "bone");
            Add(optimize, NextPage.Structure, "layers");
            Add(optimize, NextPage.Meshes, "box");
            Add(output, NextPage.Export, "upload");
            Add(output, NextPage.Report, "list");
            var settings = sidebar.AddGroup(T("group_settings"));
            Add(settings, NextPage.Settings, "settings");
            if (page != NextPage.Help) sidebar.Select(page.ToString());
            sidebar.ItemActivated += id => Navigate((NextPage)Enum.Parse(typeof(NextPage), id));

            void Add(VisualElement group, NextPage target, string icon) =>
                sidebar.AddItem(group, target.ToString(), PageTitle(target), icon);
        }

        internal void Navigate(NextPage target)
        {
            page = target;
            if (page != NextPage.Help) shell.Sidebar.Select(page.ToString());
            shell.MainContent.scrollOffset = Vector2.zero;
            RefreshPage();
        }

        internal void SetAdvanced(bool value)
        {
            isAdvanced = value;
            EditorPrefs.SetBool(ModePreference, value);
            if (page == NextPage.Materials || page == NextPage.Expressions || page == NextPage.Physics || page == NextPage.Meta)
                RefreshPage();
            else ApplyMode();
        }

        private void ApplyMode() => shell.MainContent.Query<VisualElement>(className: "at-next__advanced")
            .ForEach(row => row.style.display = isAdvanced ? DisplayStyle.Flex : DisplayStyle.None);

        private void ChangeOutputVersion(int index)
        {
            var version = index == 1 ? VrmSpecVersion.Vrm0 : VrmSpecVersion.Vrm1;
            if (session.OutputVersion != version)
            {
                session.SetOutputVersion(version);
                UpdateTargetControls();
                RefreshAvatar();
                return;
            }
            UpdateTargetControls();
        }

        private void ToggleCluster()
        {
            session.SetCluster(!session.IsCluster);
            UpdateTargetControls();
            RefreshAvatar();
        }

        private void UpdateTargetControls()
        {
            if (targetSegment != null)
            {
                int selected = session.OutputVersion == VrmSpecVersion.Vrm0 ? 1 : 0;
                targetSegment.SetValueWithoutNotify(selected);
                int index = 0;
                foreach (var option in targetSegment.Children())
                    option.EnableInClassList("shiki-segmented__option--checked", index++ == selected);
            }
            clusterTarget?.EnableInClassList("at-next__target-cluster--selected", session.IsCluster);
        }

        private void OpenLanguageMenu()
        {
            if (languageButton == null) return;
            int selected = Mathf.Clamp(Array.IndexOf(Languages, Localizer.Setting), 0, Languages.Length - 1);
            var menu = new GenericMenu();
            for (int i = 0; i < Languages.Length; i++)
            {
                int index = i;
                string label = LanguageNames[i] + " (" + LanguageCodes[i] + ")";
                menu.AddItem(new GUIContent(label), i == selected, () => SelectLanguage(index));
            }
            menu.DropDown(languageButton.worldBound);
        }

        internal void SelectLanguage(int index)
        {
            if (index < 0 || index >= Languages.Length) return;
            Localizer.Setting = Languages[index];
            sidebarCollapsed = shell.Sidebar.UserCollapsed;
            Build();
            languageButton?.Focus();
        }

        internal static string LanguageCode(int index) =>
            index >= 0 && index < LanguageCodes.Length ? LanguageCodes[index] : LanguageCodes[0];

        private static void CycleTheme() => ShikiSettings.Theme = ShikiSettings.Theme switch
        {
            ShikiTheme.Auto => ShikiTheme.Dark,
            ShikiTheme.Dark => ShikiTheme.Light,
            _ => ShikiTheme.Auto
        };

        private void OpenHelpMenu(VisualElement opener)
        {
            var menu = new GenericMenu();
            menu.AddItem(new GUIContent(T("readme")), false, () =>
                EditorUtility.OpenWithDefaultApp(ReadmePath));
            menu.AddItem(new GUIContent(T("help_content")), false, () => Navigate(NextPage.Help));
            menu.AddItem(new GUIContent(T("support")), false, session.OpenPreviewSupport);
            menu.AddSeparator("");
            if (session.Avatar)
            {
                menu.AddItem(new GUIContent(T("export_profile")), false, ExportSettingsProfile);
                menu.AddItem(new GUIContent(T("import_profile")), false, ImportSettingsProfile);
                menu.AddItem(new GUIContent(T("reset_profile")), false, ResetSettingsProfile);
            }
            else
            {
                menu.AddDisabledItem(new GUIContent(T("export_profile")));
                menu.AddDisabledItem(new GUIContent(T("import_profile")));
                menu.AddDisabledItem(new GUIContent(T("reset_profile")));
            }
            menu.DropDown(opener.worldBound);
        }

        private void ExportSettingsProfile()
        {
            session.ExportProfile();
            session.PersistSettings();
        }

        private void ImportSettingsProfile()
        {
            string absolutePath = EditorUtility.OpenFilePanel(T("import_profile"), Application.dataPath, "asset");
            if (string.IsNullOrEmpty(absolutePath)) return;
            string assetPath = FileUtil.GetProjectRelativePath(absolutePath);
            var asset = string.IsNullOrEmpty(assetPath) ? null : AssetDatabase.LoadAssetAtPath<AvatarTransmuteSettingsAsset>(assetPath);
            if (!asset)
            {
                EditorUtility.DisplayDialog(T("import_profile"), T("profile_asset_invalid"), "OK");
                return;
            }
            session.ImportProfile(asset);
            session.PersistSettings();
            RefreshAvatar();
        }

        private void ResetSettingsProfile()
        {
            session.ResetProfile();
            session.PersistSettings();
            RefreshAvatar();
        }

        private void OpenAdvancedPage(NextPage target)
        {
            SetAdvanced(true);
            Navigate(target);
        }

        private void EnableNdmfBake()
        {
            session.EditPageSettings(T("ndmf"), options => options.autoBakeModularAvatar = true);
            OpenAdvancedPage(NextPage.Export);
        }

        private void CreateFinalCopy()
        {
            if (!session.Avatar || session.FinalizeCopyRunning) return;
            session.BakeModularAvatarCopy();
        }

        private void RefreshPage()
        {
            var body = shell.MainContent.contentContainer;
            NextOptimizationPreview.DisposeWithin(body);
            expressionsPage.DisposePreview();
            NextPhysicsPage.ParkPreview();
            NextOutfitsPage.DisposePreview();
            body.Clear();
            var content = new VisualElement();
            content.AddToClassList("at-next__page");
            body.Add(content);
            switch (page)
            {
                case NextPage.Overview:
                    NextOverviewPage.Build(content, session, snapshot, lastOutput, RunValidation, Navigate,
                        OpenAvatarPicker, () => OpenAdvancedPage(NextPage.Export), EnableNdmfBake, CreateFinalCopy);
                    break;
                case NextPage.Materials:
                    NextMaterialsPage.Build(content, session, isAdvanced, OnPageSettingsChanged);
                    break;
                case NextPage.Expressions:
                    expressionsPage.Build(content, session, isAdvanced, OnPageSettingsChanged);
                    break;
                case NextPage.Physics:
                    NextPhysicsPage.Build(content, session, isAdvanced, OnPageSettingsChanged, repaintHost: Repaint);
                    break;
                case NextPage.Meta:
                    NextMetaPage.Build(content, session, isAdvanced, OnPageSettingsChanged);
                    break;
                case NextPage.Outfits:
                    NextOutfitsPage.Build(content, session, isAdvanced, OnPageSettingsChanged);
                    break;
                case NextPage.Reduce:
                    NextReducePage.Build(content, session, isAdvanced, OnOptimizationSettingsChanged,
                        () => StartOutput(() => session.GenerateOptimizedCopy(), "prepare"), UseOptimizedCopy,
                        () => RefreshPage());
                    break;
                case NextPage.Covered:
                    NextCoveredPage.Build(content, session, isAdvanced, OnOptimizationSettingsChanged,
                        () => RefreshPage());
                    break;
                case NextPage.Bones:
                    NextBonesPage.Build(content, session, isAdvanced, OnOptimizationSettingsChanged,
                        () => RefreshPage());
                    break;
                case NextPage.Structure:
                    NextStructurePage.Build(content, session, isAdvanced, OnOptimizationSettingsChanged);
                    break;
                case NextPage.Meshes:
                    NextMeshesPage.Build(content, session, isAdvanced, OnOptimizationSettingsChanged);
                    break;
                case NextPage.Export:
                    NextExportPage.Build(content, session, lastOutput, lastDuration, ChangeOutputLimit,
                        ChooseDestination, Compare);
                    break;
                case NextPage.Report:
                    reportPage ??= new NextReportPage();
                    reportPage.Build(content, session, Navigate, OpenAdvancedPage);
                    break;
                case NextPage.Help:
                    Heading(content, T("help_content"), Localizer.Format("ui.window.external_api_help",
                        "Editor", "AvatarTransmute.Editor", "Completed", "AvatarChronicle"));
                    var help = new ShikiCard(T("api"));
                    help.Body.Add(Text("AvatarTransmuteApi.Analyze(root);\nAvatarTransmuteApi.OptimizeCopy(root, options);\n" +
                        "AvatarTransmuteApi.ValidateVrm(root, options);\nAvatarTransmuteApi.ExportVrm(root, options, path);\n" +
                        "AvatarTransmuteApi.Completed += OnCompleted;", "at-next__description"));
                    content.Add(help);
                    break;
                case NextPage.Settings:
                    NextSettingsPage.Build(content, session, RefreshPage);
                    break;
                default:
                    Heading(content, PageTitle(page), T("desc_" + PageKey(page)));
                    content.Add(new ShikiCard(T("deferred")));
                    break;
            }
            RememberPaletteSettings(content, page);
            ApplyMode();
            RefreshIndicators();
            UpdateStatus();
        }

        private void ChangeOutputLimit(int limit)
        {
            session.SetOutputLimit(limit);
            // Keep the focus guard aligned with the combined export and optimization settings key.
            observedExportSettings = session.PreviewSettingsKey();
            RefreshIndicators();
            UpdateStatus();
        }

        private void OnPageSettingsChanged()
        {
            pendingValidation?.Pause();
            observedExportSettings = session.PreviewSettingsKey();
            snapshot = session.InspectPreviewAvatar();
            RefreshIndicators();
            UpdateStatus();
        }

        private void OnOptimizationSettingsChanged()
        {
            pendingValidation?.Pause();
            observedExportSettings = session.PreviewSettingsKey();
            RefreshIndicators();
            UpdateStatus();
        }

        // Selecting the optimized copy rebinds the session to it, like SetAvatar does for a new choice.
        private void UseOptimizedCopy()
        {
            if (session.LastCopy == null || !session.LastCopy.avatar) return;
            session.SelectOptimizedCopy();
            observedExportSettings = session.PreviewSettingsKey();
            observedAvatarSelection = session.SelectedAvatarId;
            lastOutput = null;
            snapshot = session.InspectPreviewAvatar();
            sidebarCollapsed = shell.Sidebar.UserCollapsed;
            Build();
            QueueValidation();
        }

        private void OnUndoRedo()
        {
            if (shell == null || working || observedExportSettings == session.PreviewSettingsKey()) return;
            session.InvalidatePreviewValidation();
            session.QueueSettingsSave();
            session.RefreshSceneDecimateSoon();
            session.RaiseRepaintRequested();
            OnPageSettingsChanged();
            RefreshPage();
        }

        private void ChooseDestination()
        {
            session.ChoosePreviewDestination();
            RefreshPage();
        }

        private void Compare(string path) =>
            StartOutput(() => session.CompareWithExistingVrm(path), "compare");

        private void RefreshIndicators()
        {
            bool eligible = session.EligibilityKey == null;
            var report = eligible ? session.LastValidation : null;
            var errors = Count(session.Report, Severity.Error);
            var expressions = eligible && snapshot.ExpressionsMeasured
                ? NextOverviewPage.ExpressionStatus(snapshot, report) : (ShikiStatus?)null;
            var meta = eligible ? NextOverviewPage.MetaStatus(snapshot, report) : (ShikiStatus?)null;
            var materials = ValidatedPageStatus(NextPage.Materials, report?.materials > 0);
            var physics = ValidatedPageStatus(NextPage.Physics,
                snapshot.ConvertSprings && (report?.physBones > 0 || report?.colliders > 0));

            ShikiStatus? overview = null;
            if (eligible)
            {
                var checks = new List<ShikiStatus>
                {
                    NextOverviewPage.BodyStatus(snapshot, report),
                    snapshot.PendingNdmf ? NextOverviewPage.NdmfStatus(snapshot, report) : ShikiStatus.Ok,
                    Count(report, Severity.Error) > 0 ? ShikiStatus.Error
                        : Count(report, Severity.Warning) > 0 ? ShikiStatus.Warning : ShikiStatus.Ok
                };
                if (meta.HasValue) checks.Add(meta.Value);
                if (expressions.HasValue) checks.Add(expressions.Value);
                overview = checks.Contains(ShikiStatus.Error) ? ShikiStatus.Error
                    : checks.Contains(ShikiStatus.Warning) ? ShikiStatus.Warning : ShikiStatus.Ok;
            }

            var sidebar = shell.Sidebar;
            sidebar.SetItemIndicator(NextPage.Overview.ToString(), overview);
            sidebar.SetItemIndicator(NextPage.Materials.ToString(), materials);
            sidebar.SetItemIndicator(NextPage.Expressions.ToString(), expressions);
            sidebar.SetItemIndicator(NextPage.Physics.ToString(), physics);
            sidebar.SetItemIndicator(NextPage.Meta.ToString(), meta);
            sidebar.SetItemIndicator(NextPage.Report.ToString(), errors > 0 ? ShikiStatus.Error : null,
                errors > 0 ? errors : (int?)null);

            ShikiStatus? ValidatedPageStatus(NextPage page, bool hasMeasuredData)
            {
                if (report == null) return null;
                var findings = report.findings.Where(f => f != null && FindingPage(f.code) == page);
                if (findings.Any(f => f.severity == Severity.Error)) return ShikiStatus.Error;
                // Validation always emits this general advisory. Keep it in the report and footer.
                if (findings.Any(f => f.severity == Severity.Warning && f.code != "MATERIAL_APPROXIMATION"))
                    return ShikiStatus.Warning;
                return hasMeasuredData || findings.Any(f => f.severity == Severity.Info)
                    ? ShikiStatus.Ok : (ShikiStatus?)null;
            }
        }

        private void UpdateStatus()
        {
            var eligibility = session.EligibilityKey;
            var validation = session.LastValidation;
            var report = session.Report ?? validation;
            int errors = Count(report, Severity.Error);
            int warnings = Count(report, Severity.Warning);
            int blockers = Count(validation, Severity.Error);
            if (report == null && eligibility == null)
            {
                var checks = new List<ShikiStatus>
                {
                    NextOverviewPage.BodyStatus(snapshot, null),
                    NextOverviewPage.MetaStatus(snapshot, null),
                    snapshot.PendingNdmf ? NextOverviewPage.NdmfStatus(snapshot, null) : ShikiStatus.Ok
                };
                if (snapshot.ExpressionsMeasured)
                    checks.Add(NextOverviewPage.ExpressionStatus(snapshot, null));
                blockers = errors = checks.Count(check => check == ShikiStatus.Error);
                warnings = checks.Count(check => check == ShikiStatus.Warning);
            }
            var issuePage = session.Report == null ? NextPage.Overview : NextPage.Report;
            status.Issues.Clear();
            status.Issues.style.display = errors > 0 || warnings > 0 ? DisplayStyle.Flex : DisplayStyle.None;
            if (errors > 0) status.AddIssueBadge(F("error_count", errors), ShikiStatus.Error, () => Navigate(issuePage));
            if (warnings > 0) status.AddIssueBadge(F("warning_count", warnings), ShikiStatus.Warning, () => Navigate(issuePage));

            validateButton.SetEnabled(!working && eligibility == null);
            exportButton.SetEnabled(!working && eligibility == null);
            // The beam marks the one primary action; it is removed while exporting or when the button is disabled.
            exportButton.Beam = !working && eligibility == null;
            if (paletteOpen) RefreshPaletteResults();
            avatarChip.SetEnabled(!working);
            shell.HeaderRight.SetEnabled(!working);
            shell.MainContent.SetEnabled(!working);
            if (working)
            {
                RenderProgress();
                return;
            }
            string message = eligibility != null ? Localizer.Get(eligibility)
                : blockers > 0 ? F("blockers", blockers)
                : validation != null ? T("ready")
                : T("unvalidated");
            status.SetStatus(blockers > 0 ? ShikiStatus.Error
                : eligibility != null || validation == null ? ShikiStatus.Warning : ShikiStatus.Ok, message);
        }

        private void QueueValidation()
        {
            pendingValidation?.Pause();
            if (session.EligibilityKey != null || working) return;
            pendingValidation = shell.schedule.Execute(() => RunValidation()).StartingIn(120);
        }

        private void RunValidation() => StartOutput(() => session.ValidateOutput(), "validate");

        private void StartOutput(Action action, string initialStage)
        {
            if (working || session.EligibilityKey != null) return;
            pendingValidation?.Pause();
            working = true;
            progressStage = initialStage;
            progressFraction = null;
            UpdateStatus();
            // Give UI Toolkit a frame to display the footer before the synchronous pipeline starts.
            shell.schedule.Execute(() =>
            {
                bool staged = false;
                try
                {
                    action();
                    staged = session.StagedOptimizedCopyActive;
                }
                finally
                {
                    observedExportSettings = session.PreviewSettingsKey();
                    if (!staged)
                    {
                        working = false;
                        progressStage = null;
                        RefreshPage();
                    }
                }
            }).StartingIn(32);
        }

        private void OnOutputProgress(string stage, float? fraction)
        {
            if (!working) return;
            if (stage == AvatarTransmuteSession.StagedOptimizeCompletedStage)
            {
                observedExportSettings = session.PreviewSettingsKey();
                working = false;
                progressStage = null;
                progressFraction = null;
                RefreshPage();
                return;
            }
            if (string.IsNullOrEmpty(stage)) return;
            progressStage = stage;
            progressFraction = fraction;
            RenderProgress();
            Repaint();
        }

        private void RenderProgress()
        {
            status.SetStatus(ShikiStatus.Working, string.Empty);
            Action cancel = session != null && session.StagedOptimizedCopyActive
                ? (Action)session.CancelStagedOptimizedCopy
                : null;
            status.SetProgress(progressFraction, StageText(progressStage), cancel);
        }

        private void OnExportCompleted(ExportResult result, TimeSpan duration)
        {
            lastOutput = result;
            lastDuration = duration;
            if (result.report.HasErrors) return;
            var toast = new ShikiToast(ShikiToastVariant.Success, T("exported"),
                F("toast_detail", Path.GetFileName(result.filePath), Megabytes(result.bytes),
                    Seconds(duration), Count(result.report, Severity.Warning)));
            toast.AddAction(T("open_compare"), () => Compare(result.filePath));
            toast.AddAction(T("show_folder"), () => EditorUtility.RevealInFinder(Path.GetDirectoryName(result.filePath)));
            shell.Toasts.Show(toast);
        }
    }
}

