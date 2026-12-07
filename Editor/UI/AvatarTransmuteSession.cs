using System;
using System.IO;
using System.Linq;
using System.Threading;
using UnityEditor;
using UnityEngine;

namespace AvatarTransmute
{
    internal sealed partial class AvatarTransmuteSession
    {
        internal const string StagedOptimizeCompletedStage = "__avatar_transmute_staged_optimize_complete";
        private readonly Func<Exception, bool> isUiExitException;
        private readonly bool inlineOutput;
        private bool settingsSaveQueued;
        private double settingsSaveDeadline;
        private AvatarTransmuteApi.OptimizeCopyOperation stagedOptimizedCopy;
        private AvatarTransmuteApi.ExportVrmOperation asyncExport;
        private AvatarTransmuteApi.ValidateVrmOperation stagedValidation;
        private System.Diagnostics.Stopwatch asyncExportTimer;

        internal AvatarTransmuteWindowState State { get; }
        internal GameObject Avatar { get; private set; }
        internal AvatarReport Report { get; private set; }
        internal OptimizationResult LastCopy { get; private set; }
        internal string OutputStatus { get; private set; }
        internal Severity OutputStatusSeverity { get; private set; } = Severity.Info;
        private OptimizationOptions Optimization => State.optimization;
        private VrmExportOptions ExportOptions => State.exportOptions;
        internal VrmExportOptions PageOptions => ExportOptions;

        internal void EditPageSettings(string undoLabel, Action<VrmExportOptions> edit)
        {
            Undo.RecordObject(State, undoLabel);
            edit(ExportOptions);
            EditorUtility.SetDirty(State);
            InvalidatePreviewValidation();
            QueueSettingsSave();
            RaiseRepaintRequested();
        }

        internal void RaiseRepaintRequested() => RepaintRequested?.Invoke();

        internal event Action AvatarChanging;
        internal event Action AvatarChanged;
        internal event Action BeforeSettingsSave;
        internal event Action RepaintRequested;
        internal event Action<UnityEngine.Object> PingRequested;
        internal event Action<string, float?> OutputProgress;
        internal event Action<ExportResult, TimeSpan> ExportCompleted;

        internal AvatarTransmuteSession(AvatarTransmuteWindowState state, Func<Exception, bool> isUiExitException = null,
            bool inlineOutput = false)
        {
            State = state;
            this.isUiExitException = isUiExitException;
            this.inlineOutput = inlineOutput;
        }

        internal void Initialize()
        {
            State.EnsureInitialized();
            RestoreAvatar();
        }

        internal void RestoreAvatar()
        {
            Avatar = null;
            if (string.IsNullOrEmpty(State.avatarGlobalObjectId)) return;
            if (!GlobalObjectId.TryParse(State.avatarGlobalObjectId, out var id)) return;
            Avatar = GlobalObjectId.GlobalObjectIdentifierToObjectSlow(id) as GameObject;
        }

        internal void QueueSettingsSave()
        {
            settingsSaveQueued = true;
            settingsSaveDeadline = EditorApplication.timeSinceStartup + 0.5;
            EditorApplication.update -= SavePendingSettings;
            EditorApplication.update += SavePendingSettings;
        }

        private void SavePendingSettings()
        {
            if (!settingsSaveQueued || EditorApplication.timeSinceStartup < settingsSaveDeadline) return;
            PersistSettings();
        }

        internal void PersistSettings()
        {
            CancelPendingSettingsSave();
            BeforeSettingsSave?.Invoke();
            if (Avatar) State.StoreAvatarProfile(Avatar);
            State.SaveNow();
        }

        internal void CancelPendingSettingsSave()
        {
            settingsSaveQueued = false;
            EditorApplication.update -= SavePendingSettings;
        }

        internal void ChangeAvatar(GameObject next, bool inheritCurrentSettings = false)
        {
            var previousAvatar = Avatar;
            if (StagedOptimizedCopyActive) CancelStagedOptimizedCopy();
            AvatarChanging?.Invoke();
            OutputStatus = null;
            if (Avatar) State.StoreAvatarProfile(Avatar);
            OptimizationOptions inheritedOptimization = null;
            VrmExportOptions inheritedExport = null;
            VrmAssignmentPanel inheritedAssignment = null;
            if (inheritCurrentSettings)
                AvatarSettingsProfiles.Clone(Optimization, ExportOptions, State.assignmentPanel,
                    out inheritedOptimization, out inheritedExport, out inheritedAssignment);

            Avatar = next;
            State.SetAvatar(next);
            Report = null;
            LastCopy = null;
            LastValidation = null;
            OutputPath = null;
            ClearOptimizationPageState();
            if (next)
            {
                if (!State.LoadAvatarProfile(next))
                {
                    if (inheritCurrentSettings)
                    {
                        if (previousAvatar)
                            try
                            {
                                var referenceIds = NdmfReferenceGuard.ExportReferences(inheritedExport)
                                    .Concat(inheritedOptimization.meshRules.Select(rule => rule.rendererId))
                                    .Concat(inheritedOptimization.decimateRendererIds)
                                    .Concat(inheritedOptimization.decimateDisabledRendererIds)
                                    .Concat(inheritedOptimization.decimateLockedRendererIds)
                                    .Concat(inheritedOptimization.excludedObjectIds)
                                    .Concat(inheritedOptimization.disabledPhysBoneIds);
                                NdmfReferenceGuard.Check(previousAvatar, next, referenceIds);
                            }
                            catch (InvalidOperationException)
                            {
                                AvatarSettingsProfiles.ResetObjectReferences(inheritedOptimization, inheritedExport);
                                inheritedAssignment = new VrmAssignmentPanel();
                                ShowCopyReferenceWarning();
                            }
                        State.optimization = inheritedOptimization ?? new OptimizationOptions();
                        State.exportOptions = inheritedExport ?? new VrmExportOptions();
                        AvatarSettingsProfiles.Normalize(State.optimization, State.exportOptions);
                        AvatarSettingsProfiles.RemapMaterialRulesToAvatar(next, State.exportOptions);
                        State.assignmentPanel = inheritedAssignment ?? new VrmAssignmentPanel();
                    }
                    else State.ResetActiveToDefaults();
                    State.StoreAvatarProfile(next);
                }
            }
            else State.ResetActiveToDefaults();
            AvatarChanged?.Invoke();
            State.SaveNow();
        }

        internal void SetReport(AvatarReport report) => Report = report;

        internal void Analyze() => Run(() => Report = AvatarTransmuteApi.Analyze(Avatar, ExportOptions));

        internal void BakeModularAvatarCopy()
        {
            Run(() =>
            {
                var copy = AvatarTransmuteApi.BakeModularAvatarCopy(Avatar, ExportOptions.ndmfPcPlatform);
                ChangeAvatar(copy, true);
                Selection.activeGameObject = copy;
                Report = AvatarTransmuteApi.Analyze(copy, ExportOptions);
            });
        }

        internal bool StagedOptimizedCopyActive => stagedOptimizedCopy != null || asyncExport != null ||
                                                   stagedValidation != null || comparison != null;

        internal void GenerateOptimizedCopy()
        {
            if (stagedOptimizedCopy != null) return;
            try
            {
                var staged = AvatarTransmuteApi.BeginOptimizeCopy(Avatar, Optimization, CancellationToken.None);
                if (staged != null)
                {
                    stagedOptimizedCopy = staged;
                    EditorApplication.update -= PollStagedOptimizedCopy;
                    EditorApplication.update += PollStagedOptimizedCopy;
                    OutputProgress?.Invoke(staged.Stage, staged.Progress);
                    return;
                }
            }
            catch (Exception e) when (isUiExitException?.Invoke(e) != true)
            {
                SupportDiagnostics.Failure(e, "editor/action");
                Debug.LogException(e);
                ShowActionError(e.Message);
                return;
            }
            Run(() =>
            {
                LastCopy = AvatarTransmuteApi.OptimizeCopy(Avatar, Optimization);
                Report = LastCopy.after;
                Selection.activeGameObject = LastCopy.avatar;
            });
        }

        internal void CancelStagedOptimizedCopy()
        {
            stagedOptimizedCopy?.Cancel();
            asyncExport?.Cancel();
            stagedValidation?.Cancel();
            stagedValidationContinuation = null;
            CancelComparison();
        }

        private void PollStagedOptimizedCopy()
        {
            var operation = stagedOptimizedCopy;
            if (operation == null)
            {
                EditorApplication.update -= PollStagedOptimizedCopy;
                return;
            }
            try
            {
                if (!operation.Poll())
                {
                    OutputProgress?.Invoke(operation.Stage, operation.Progress);
                    return;
                }
                stagedOptimizedCopy = null;
                EditorApplication.update -= PollStagedOptimizedCopy;
                RunOutput(() =>
                {
                    try
                    {
                        if (operation.IsCanceled) throw new OperationCanceledException();
                        if (operation.IsFaulted)
                            throw operation.Error ?? new InvalidOperationException(
                                "Standalone ADO のコピー作成に失敗しました。");
                        var result = operation.Result;
                        if (result == null || !result.avatar)
                            throw new InvalidOperationException(
                                "Standalone ADO が有効な軽量化コピーを返しませんでした。");
                        LastCopy = result;
                        Report = result.after;
                        Selection.activeGameObject = result.avatar;
                    }
                    finally { operation.Dispose(); }
                });
            }
            catch (Exception e) when (isUiExitException?.Invoke(e) != true)
            {
                stagedOptimizedCopy = null;
                EditorApplication.update -= PollStagedOptimizedCopy;
                try { operation.Dispose(); }
                catch (Exception disposeError) { Debug.LogException(disposeError); }
                SupportDiagnostics.Failure(e, "editor/action");
                Debug.LogException(e);
                ShowActionError(e.Message);
            }
            finally
            {
                if (stagedOptimizedCopy == null)
                {
                    OutputProgress?.Invoke(StagedOptimizeCompletedStage, 1f);
                    RepaintRequested?.Invoke();
                }
            }
        }

        internal void SelectOptimizedCopy() => ChangeAvatar(LastCopy.avatar, true);

        internal AvatarTransmuteSettingsAsset ExportProfile()
        {
            string path = ChooseProfileExportPath();
            if (string.IsNullOrEmpty(path)) return null;
            var asset = AssetDatabase.LoadAssetAtPath<AvatarTransmuteSettingsAsset>(path);
            if (!asset)
            {
                asset = ScriptableObject.CreateInstance<AvatarTransmuteSettingsAsset>();
                asset.Capture(Avatar, Optimization, ExportOptions, State.assignmentPanel);
                AssetDatabase.CreateAsset(asset, path);
            }
            else
            {
                Undo.RecordObject(asset, "Update Avatar Transmute Settings");
                asset.Capture(Avatar, Optimization, ExportOptions, State.assignmentPanel);
                EditorUtility.SetDirty(asset);
            }
            AssetDatabase.SaveAssets();
            return asset;
        }

        internal void ImportProfile(AvatarTransmuteSettingsAsset asset)
        {
            if (!asset || !Avatar) return;
            string current = AvatarSettingsProfiles.HierarchySignature(Avatar);
            if (!string.IsNullOrEmpty(asset.HierarchySignature) && asset.HierarchySignature != current &&
                !ConfirmProfileImport(asset)) return;
            State.ApplySettingsAsset(asset);
            AvatarSettingsProfiles.RemapMaterialRulesToAvatar(Avatar, State.exportOptions);
            State.StoreAvatarProfile(Avatar);
            Report = null;
        }

        internal void ResetProfile()
        {
            if (!ConfirmProfileReset()) return;
            State.ResetActiveToDefaults();
            State.StoreAvatarProfile(Avatar);
            Report = null;
        }

        internal void DetectVrc()
        {
            Run(() =>
            {
                Report = AvatarTransmuteApi.AutoAssignVrc(Avatar, ExportOptions);
                PersistSettings();
                ShowExpressionWarnings();
            });
        }

        internal void SuggestVisemes() =>
            Run(() => Report = AvatarTransmuteApi.AutoAssignVisemesAndBlink(Avatar, ExportOptions));

        internal bool ValidateOutput()
        {
            if (inlineOutput)
            {
                bool started = false;
                RunOutput(() => started = BeginStagedValidation());
                return started;
            }
            bool valid = false;
            RunOutput(() => valid = ValidateForOutput());
            return valid;
        }

        internal void CompareWithExistingVrm(string path = null)
        {
            RunOutput(() =>
            {
                if (!Avatar) throw new InvalidOperationException(Localizer.Get("ui.window.choose_source_avatar"));
                string existing = path ?? ChooseExistingVrmPath();
                if (string.IsNullOrEmpty(existing)) return;
                StartComparison(existing);
            });
        }

        internal void GenerateVrmPrefab()
        {
            RunOutput(() =>
            {
                if (!ValidateForOutput()) return;
                SetOutputStatus(Localizer.Get("ui.window.generating_prefab"), Severity.Info);
                var built = AvatarTransmuteApi.CreateVrmPrefab(Avatar, ExportOptions);
                Report = built.report;
                SetOutputStatus(Localizer.Get("ui.window.prefab_done") + built.prefabPath, Severity.Info);
                Selection.activeObject = built.prefab;
                PingRequested?.Invoke(built.prefab);
                ShowPrefabResult(built.prefabPath);
            });
        }

        internal ExportResult ExportVrm()
        {
            ExportResult result = null;
            RunOutput(() =>
            {
                if (inlineOutput)
                {
                    var validatedAvatar = Avatar;
                    if (!BeginStagedValidation(() => ContinueInlineExport(validatedAvatar))) return;
                    return;
                }
                if (!ValidateForOutput()) return;
                SetOutputStatus(Localizer.Get("ui.window.choose_destination"), Severity.Info);
                string path = inlineOutput ? ChoosePreviewExportPath() : ChooseNewVrmPath();
                if (string.IsNullOrEmpty(path))
                {
                    SetOutputStatus(Localizer.Get("ui.window.destination_cancelled"), Severity.Info);
                    return;
                }
                string chosenFolder = Path.GetDirectoryName(path);
                Directory.CreateDirectory(chosenFolder);
                SetOutputStatus(Localizer.Get("ui.window.exporting_vrm"), Severity.Info);
                ShowExportProgress(Localizer.Get("ui.window.convert_progress"), "prepare");
                var previousProgress = SupportDiagnostics.Progress;
                var timer = System.Diagnostics.Stopwatch.StartNew();
                try
                {
                    if (inlineOutput)
                        result = AvatarTransmuteApi.ExportVrmWithProgress(Avatar, ExportOptions, path,
                            ReportExportProgress);
                    else
                    {
                        SupportDiagnostics.Progress = stage => ShowExportProgress(
                            Localizer.Format("ui.window.export_progress_status", stage), stage);
                        result = AvatarTransmuteApi.ExportVrm(Avatar, ExportOptions, path);
                    }
                }
                finally
                {
                    if (!inlineOutput) SupportDiagnostics.Progress = previousProgress;
                    ClearProgress();
                }
                Report = result.report;
                timer.Stop();
                ClearProgress();
                int expressionWarningCount = VrmAssignmentPanel.ExpressionWarnings(Report).Length;
                int outputWarningCount = Report.findings.Count(f => f.severity == Severity.Warning);
                SetOutputStatus((Report.HasErrors ? Localizer.Get("ui.window.status_saved_with_errors") : Localizer.Get("ui.window.status_export_complete")) + result.filePath +
                    (expressionWarningCount > 0 ? Localizer.Format("ui.window.status_expression_warnings", expressionWarningCount) : ""),
                    Report.HasErrors ? Severity.Error : outputWarningCount > 0 ? Severity.Warning : Severity.Info);
                if (!inlineOutput)
                {
                    ShowExportResult(result, expressionWarningCount, outputWarningCount);
                    try { VrmVerificationWindow.Open(Avatar, ExportOptions, result); }
                    catch (Exception ex) { Report.Add(Severity.Warning, "ROUNDTRIP_WINDOW_FAILED", result.filePath, ex.Message); }
                }
                ExportCompleted?.Invoke(result, timer.Elapsed);
            });
            EmitAsyncExportProgress();
            return result;
        }

        private void ContinueInlineExport(GameObject validatedAvatar)
        {
            if (!Avatar || !ReferenceEquals(Avatar, validatedAvatar)) return;
            SetOutputStatus(Localizer.Get("ui.window.choose_destination"), Severity.Info);
            string path = ChoosePreviewExportPath();
            if (string.IsNullOrEmpty(path))
            {
                SetOutputStatus(Localizer.Get("ui.window.destination_cancelled"), Severity.Info);
                return;
            }
            if (!Avatar || !ReferenceEquals(Avatar, validatedAvatar)) return;
            string chosenFolder = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(chosenFolder)) Directory.CreateDirectory(chosenFolder);
            SetOutputStatus(Localizer.Get("ui.window.exporting_vrm"), Severity.Info);
            ShowExportProgress(Localizer.Get("ui.window.convert_progress"), "prepare");
            StartAsyncExport(path);
        }

        private void EmitAsyncExportProgress()
        {
            if (asyncExport == null) return;
            try { OutputProgress?.Invoke(asyncExport.Stage, asyncExport.Progress); }
            catch (Exception e) { Debug.LogException(e); }
        }

        private void StartAsyncExport(string path) =>
            StartAsyncExport(AvatarTransmuteApi.BeginExportVrmWithProgress(
                Avatar, ExportOptions, path, ReportExportProgress));

        private void StartAsyncExport(AvatarTransmuteApi.ExportVrmOperation operation)
        {
            try
            {
                asyncExport = operation;
                asyncExportTimer = System.Diagnostics.Stopwatch.StartNew();
                EditorApplication.update -= PollAsyncExport;
                EditorApplication.update += PollAsyncExport;
                try { OutputProgress?.Invoke(operation.Stage, operation.Progress); }
                catch (Exception progressError) { Debug.LogException(progressError); }
            }
            catch
            {
                asyncExport = null;
                asyncExportTimer = null;
                EditorApplication.update -= PollAsyncExport;
                try { operation.Dispose(); }
                catch (Exception disposeError) { Debug.LogException(disposeError); }
                throw;
            }
        }

        private void PollAsyncExport()
        {
            var operation = asyncExport;
            if (operation == null)
            {
                EditorApplication.update -= PollAsyncExport;
                return;
            }
            try
            {
                if (!operation.Poll())
                {
                    try { OutputProgress?.Invoke(operation.Stage, operation.Progress); }
                    catch (Exception progressError) { Debug.LogException(progressError); }
                    return;
                }
                asyncExport = null;
                EditorApplication.update -= PollAsyncExport;
                var timer = asyncExportTimer;
                asyncExportTimer = null;
                try
                {
                    if (operation.IsCanceled)
                    {
                        SetOutputStatus(Localizer.Get("ui.window.conversion_cancelled"), Severity.Info);
                        return;
                    }
                    if (operation.IsFaulted)
                    {
                        HandleAsyncExportFailure(operation.Error ?? new InvalidOperationException(
                            "VRM出力に失敗しました。"));
                        return;
                    }
                    var completed = operation.Result;
                    if (completed == null)
                        throw new InvalidOperationException("VRM出力結果を生成できませんでした。");
                    CompleteAsyncExport(completed, timer);
                }
                finally
                {
                    operation.Dispose();
                    NotifyStagedOutputCompleted();
                }
            }
            catch (Exception e) when (isUiExitException?.Invoke(e) != true)
            {
                asyncExport = null;
                EditorApplication.update -= PollAsyncExport;
                asyncExportTimer = null;
                try { operation.Dispose(); }
                catch (Exception disposeError) { Debug.LogException(disposeError); }
                HandleAsyncExportFailure(e);
                NotifyStagedOutputCompleted();
            }
        }

        private void CompleteAsyncExport(ExportResult result, System.Diagnostics.Stopwatch timer)
        {
            Report = result.report;
            timer?.Stop();
            ClearProgress();
            int expressionWarningCount = VrmAssignmentPanel.ExpressionWarnings(Report).Length;
            int outputWarningCount = Report.findings.Count(f => f.severity == Severity.Warning);
            SetOutputStatus((Report.HasErrors
                    ? Localizer.Get("ui.window.status_saved_with_errors")
                    : Localizer.Get("ui.window.status_export_complete")) + result.filePath +
                (expressionWarningCount > 0
                    ? Localizer.Format("ui.window.status_expression_warnings", expressionWarningCount)
                    : ""),
                Report.HasErrors ? Severity.Error
                    : outputWarningCount > 0 ? Severity.Warning : Severity.Info);
            if (!inlineOutput)
            {
                ShowExportResult(result, expressionWarningCount, outputWarningCount);
                try { VrmVerificationWindow.Open(Avatar, ExportOptions, result); }
                catch (Exception ex)
                {
                    Report.Add(Severity.Warning, "ROUNDTRIP_WINDOW_FAILED", result.filePath, ex.Message);
                }
            }
            ExportCompleted?.Invoke(result, timer?.Elapsed ?? TimeSpan.Zero);
        }

        private void HandleAsyncExportFailure(Exception e)
        {
            ClearProgress();
            string stage = OutputStatus ?? Localizer.Get("ui.window.output_operation");
            SupportDiagnostics.Failure(e, stage);
            string message = stage + Localizer.Get("ui.window.operation_failed") + e.Message;
            SetOutputStatus(message, Severity.Error);
            if (e is AvatarTransmuteExportException exportException && exportException.report != null)
                Report = exportException.report;
            if (Report == null) Report = new AvatarReport();
            Report.Add(Severity.Error, "OUTPUT_EXCEPTION", "", message);
            Debug.LogException(e);
            ShowOutputError(message);
        }

        private string ChooseNewVrmPath()
        {
            string directory = "", suggested = Avatar.name + "_Transmute";
            while (true)
            {
                string selected = ChooseVrmSavePath(directory, suggested);
                if (string.IsNullOrEmpty(selected)) return null;
                string name = Path.GetFileNameWithoutExtension(selected);
                directory = Path.GetDirectoryName(selected);
                string path = Path.Combine(directory, name, name + ".vrm");
                if (!File.Exists(path) && !File.Exists(path + ".report.json")) return path;
                if (!ConfirmAnotherOutputName(path)) return null;
                suggested = name + "_new";
            }
        }

        private void SetOutputStatus(string message, Severity severity)
        {
            OutputStatus = message;
            OutputStatusSeverity = severity;
            RepaintRequested?.Invoke();
        }

        private bool ValidateForOutput()
        {
            SetOutputStatus(Localizer.Get("ui.window.validating"), Severity.Info);
            if (inlineOutput)
            {
                LastValidation = null;
                ApplyPreviewOutputLimit();
                if (AvatarTransmuteApi.TryGetCachedValidation(Avatar, ExportOptions, out var cached))
                    return ApplyValidationReport(cached);
            }
            ShowValidationProgress();
            AvatarReport report;
            try { report = AvatarTransmuteApi.ValidateVrm(Avatar, ExportOptions); }
            finally { ClearProgress(); }
            return ApplyValidationReport(report);
        }

        private bool ApplyValidationReport(AvatarReport report)
        {
            Report = report;
            if (inlineOutput) LastValidation = Report;
            var errors = Report.findings.Where(f => f.severity == Severity.Error).ToArray();
            if (errors.Length == 0)
            {
                int expressionWarnings = VrmAssignmentPanel.ExpressionWarnings(Report).Length;
                SetOutputStatus(expressionWarnings > 0
                    ? Localizer.Format("ui.window.validation_expression_warnings", expressionWarnings)
                    : Localizer.Get("ui.window.validation_passed"),
                    expressionWarnings > 0 ? Severity.Warning : Severity.Info);
                PersistSettings();
                if (!inlineOutput) ShowExpressionWarnings();
                return true;
            }
            string details = string.Join("\n\n", errors.Take(8).Select(f => f.code + " / " + f.path + "\n" +
                Localizer.Finding(f.code, f.message) + (Localizer.Finding(f.code, f.message) != f.message ? "\n" + f.message : "")));
            string message = Localizer.Format("ui.window.validation_error_count", errors.Length) + details;
            if (errors.Length > 8) message += Localizer.Format("ui.window.validation_more_errors", errors.Length - 8);
            SetOutputStatus(message, Severity.Error);
            if (!inlineOutput) ShowValidationFailure(message);
            return false;
        }

        private void RunOutput(Action action)
        {
            try { action(); }
            catch (Exception e) when (isUiExitException?.Invoke(e) == true) { throw; }
            catch (OperationCanceledException)
            {
                SetOutputStatus(Localizer.Get("ui.window.conversion_cancelled"), Severity.Info);
            }
            catch (Exception e)
            {
                ClearProgress();
                string stage = OutputStatus ?? Localizer.Get("ui.window.output_operation");
                SupportDiagnostics.Failure(e, stage);
                string message = stage + Localizer.Get("ui.window.operation_failed") + e.Message;
                SetOutputStatus(message, Severity.Error);
                if (e is AvatarTransmuteExportException exportException && exportException.report != null)
                    Report = exportException.report;
                if (Report == null) Report = new AvatarReport();
                Report.Add(Severity.Error, "OUTPUT_EXCEPTION", "", message);
                Debug.LogException(e);
                ShowOutputError(message);
            }
            finally
            {
                ClearProgress();
                RepaintRequested?.Invoke();
            }
        }

        internal void Run(Action action)
        {
            try { action(); }
            catch (Exception e) when (isUiExitException?.Invoke(e) != true)
            {
                SupportDiagnostics.Failure(e, "editor/action");
                Debug.LogException(e);
                ShowActionError(e.Message);
            }
        }

        private string ChooseProfileExportPath() =>
            EditorUtility.SaveFilePanelInProject(Localizer.Get("ui.window.export_profile_title"),
                Avatar.name + "_AvatarTransmuteSettings", "asset", Localizer.Get("ui.window.save_assets"));

        private bool ConfirmProfileImport(AvatarTransmuteSettingsAsset asset) =>
            EditorUtility.DisplayDialog(Localizer.Get("ui.window.hierarchy_differs"),
                Localizer.Format("ui.window.profile_structure_mismatch", asset.SourceAvatarName, Avatar.name),
                Localizer.Get("ui.window.load"), Localizer.Get("ui.window.cancel"));

        private static bool ConfirmProfileReset() =>
            EditorUtility.DisplayDialog("Avatar Transmute", Localizer.Get("ui.window.reset_confirm"),
                Localizer.Get("ui.window.initialize"), Localizer.Get("ui.window.cancel"));

        private static void ShowCopyReferenceWarning() =>
            EditorUtility.DisplayDialog(Localizer.Get("ui.window.copy_title"), Localizer.Get("ui.window.copy_body"), "OK");

        private static string ChooseExistingVrmPath() =>
            EditorUtility.OpenFilePanel(Localizer.Get("ui.window.choose_vrm"), "", "vrm");

        private static string ChooseVrmSavePath(string directory, string suggested) =>
            EditorUtility.SaveFilePanel(Localizer.Get("ui.window.save_new_name"), directory, suggested, "vrm");

        private static bool ConfirmAnotherOutputName(string path) =>
            EditorUtility.DisplayDialog(Localizer.Get("ui.window.output_exists"), path + Localizer.Get("ui.window.output_exists_help"),
                Localizer.Get("ui.window.choose_another_name"), Localizer.Get("ui.window.cancel"));

        private void ShowValidationProgress()
        {
            if (inlineOutput) OutputProgress?.Invoke("validate", null);
            else EditorUtility.DisplayProgressBar(Localizer.Get("ui.window.validation_progress_title"),
                Localizer.Get("ui.window.validation_progress"), .1f);
        }

        private void ShowExportProgress(string message, string stage)
        {
            if (inlineOutput) OutputProgress?.Invoke(stage, null);
            else EditorUtility.DisplayProgressBar(Localizer.Get("ui.window.export_progress_title"), message, .5f);
        }

        private bool ReportExportProgress(string stage, bool canCancel)
        {
            OutputProgress?.Invoke(stage, null);
            string message = Localizer.Format("ui.window.export_progress_status", NextUi.StageText(stage));
            string title = Localizer.Get("ui.window.export_progress_title");
            if (canCancel) return EditorUtility.DisplayCancelableProgressBar(title, message, .5f);
            EditorUtility.DisplayProgressBar(title, message, .5f);
            return false;
        }

        private void ClearProgress()
        {
            if (inlineOutput) OutputProgress?.Invoke(null, null);
            EditorUtility.ClearProgressBar();
        }

        private void ShowExpressionWarnings() => VrmAssignmentPanel.NotifyExpressionWarnings(Report);

        private static void ShowValidationFailure(string message) =>
            EditorUtility.DisplayDialog(Localizer.Get("ui.window.export_stopped"), message, "OK");

        private static void ShowPrefabResult(string path) =>
            EditorUtility.DisplayDialog(Localizer.Get("ui.window.prefab_title"), path + Localizer.Get("ui.window.keep_related"), "OK");

        private void ShowExportResult(ExportResult result, int expressionWarningCount, int outputWarningCount) =>
            EditorUtility.DisplayDialog(Localizer.Get("ui.window.output_dialog_title"),
                Localizer.Format("ui.window.output_dialog_details", result.bytes / 1000000f, ExportOptions.maxOutputMegabytes,
                    result.textureSizeUsed, result.filePath, expressionWarningCount,
                    Report.findings.Count(f => f.severity == Severity.Error), outputWarningCount), "OK");

        private static void ShowOutputError(string message) =>
            EditorUtility.DisplayDialog(Localizer.Get("ui.window.output_error"), message, "OK");

        private static void ShowActionError(string message) =>
            EditorUtility.DisplayDialog("Avatar Transmute", message, "OK");
    }
}
