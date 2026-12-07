using System;
using UnityEditor;
using UnityEngine;

namespace AvatarTransmute
{
    internal sealed partial class AvatarTransmuteSession
    {
        private Action stagedValidationContinuation;

        private bool BeginStagedValidation(Action onValidated = null)
        {
            if (stagedValidation != null) return false;
            if (!Avatar) throw new InvalidOperationException(Localizer.Get("ui.window.choose_source_avatar"));
            LastValidation = null;
            ApplyPreviewOutputLimit();
            var operation = AvatarTransmuteApi.BeginValidateVrm(Avatar, ExportOptions);
            try
            {
                stagedValidation = operation;
                stagedValidationContinuation = onValidated;
                EditorApplication.update -= PollStagedValidation;
                EditorApplication.update += PollStagedValidation;
                SetOutputStatus(Localizer.Get("ui.window.validating"), Severity.Info);
                OutputProgress?.Invoke(operation.Stage, operation.Progress);
                return true;
            }
            catch
            {
                stagedValidation = null;
                stagedValidationContinuation = null;
                EditorApplication.update -= PollStagedValidation;
                operation.Dispose();
                throw;
            }
        }

        private void PollStagedValidation()
        {
            var operation = stagedValidation;
            if (operation == null)
            {
                EditorApplication.update -= PollStagedValidation;
                return;
            }
            try
            {
                if (!operation.Poll())
                {
                    OutputProgress?.Invoke(operation.Stage, operation.Progress);
                    return;
                }
                stagedValidation = null;
                EditorApplication.update -= PollStagedValidation;
                var continuation = stagedValidationContinuation;
                stagedValidationContinuation = null;
                RunOutput(() =>
                {
                    AvatarReport report = null;
                    try
                    {
                        if (operation.IsCanceled) throw new OperationCanceledException();
                        if (operation.IsFaulted)
                            throw operation.Error ?? new InvalidOperationException("VRM検証に失敗しました。");
                        report = operation.Result;
                        if (report == null)
                            throw new InvalidOperationException("VRM検証結果を生成できませんでした。");
                    }
                    finally { operation.Dispose(); }
                    if (!ApplyValidationReport(report)) return;
                    if (continuation == null) return;
                    continuation();
                });
                EmitAsyncExportProgress();
            }
            catch (Exception e) when (isUiExitException?.Invoke(e) != true)
            {
                stagedValidation = null;
                stagedValidationContinuation = null;
                EditorApplication.update -= PollStagedValidation;
                try { operation.Dispose(); }
                catch (Exception disposeError) { Debug.LogException(disposeError); }
                SupportDiagnostics.Failure(e, "editor/action");
                Debug.LogException(e);
                ShowActionError(e.Message);
            }
            finally
            {
                if (stagedValidation == null && asyncExport == null)
                {
                    OutputProgress?.Invoke(StagedOptimizeCompletedStage, 1f);
                    RepaintRequested?.Invoke();
                }
            }
        }
    }
}
