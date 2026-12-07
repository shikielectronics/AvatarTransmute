using System;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

namespace AvatarTransmute
{
    internal sealed partial class AvatarTransmuteSession
    {
        private ComparisonOperation comparison;

        private bool HasOutputSubscriber => OutputProgress != null;

        private void NotifyStagedOutputCompleted()
        {
            OutputProgress?.Invoke(StagedOptimizeCompletedStage, 1f);
            RepaintRequested?.Invoke();
        }

        internal bool ComparisonActive => comparison != null;

        internal void CancelComparison()
        {
            comparison?.Cancel();
        }

        private void StartComparison(string path)
        {
            var previous = comparison;
            comparison = null;
            previous?.Cancel();
            var operation = new ComparisonOperation(this, Avatar, ExportOptions, path);
            comparison = operation;
            try
            {
                operation.Start();
            }
            catch
            {
                if (ReferenceEquals(comparison, operation)) comparison = null;
                throw;
            }
            OutputProgress?.Invoke("compare", null);
            RepaintRequested?.Invoke();
        }

        private sealed class ComparisonOperation
        {
            private enum Stage
            {
                Analyze,
                WaitForRead,
                StaticFindings,
                StartLoader,
                WaitForLoader,
                ImportedFindings,
                ImportedExpressions,
                Release,
                Publish,
                Done
            }

            private readonly AvatarTransmuteSession session;
            private readonly GameObject source;
            private readonly VrmExportOptions options;
            private readonly ExportResult result;
            private readonly bool hadOutputListener;
            private Task<VrmRoundTripInspector.Data> readTask;
            private VrmRoundTripInspector.Data data;
            private VrmRoundTripInspector.Inspection inspection;
            private VrmRoundTripInspector.PendingRuntimeLoad pending;
            private Stage stage = Stage.Analyze;
            private bool canceled;
            private bool finished;
            private bool pumping;

            internal ComparisonOperation(AvatarTransmuteSession session, GameObject source,
                VrmExportOptions options, string path)
            {
                this.session = session;
                this.source = source;
                this.options = options;
                result = new ExportResult { filePath = path, report = new AvatarReport() };
                hadOutputListener = session.HasOutputSubscriber;
            }

            internal void Start()
            {
                EditorApplication.update += Pump;
                AssemblyReloadEvents.beforeAssemblyReload += OnEditorExit;
                EditorApplication.quitting += OnEditorExit;
                try
                {
                    string filePath = result.filePath;
                    readTask = Task.Run(() => VrmRoundTripInspector.ReadFile(filePath));
                }
                catch
                {
                    EditorApplication.update -= Pump;
                    AssemblyReloadEvents.beforeAssemblyReload -= OnEditorExit;
                    EditorApplication.quitting -= OnEditorExit;
                    throw;
                }
            }

            internal void Cancel()
            {
                if (canceled || finished) return;
                canceled = true;
                if (inspection == null || pending == null)
                {
                    if (inspection != null)
                    {
                        try { inspection.Release(); }
                        catch (Exception e) { Debug.LogException(e); }
                        inspection = null;
                    }
                    Finish();
                }
            }

            private void OnEditorExit()
            {
                Cancel();
            }

            private void Pump()
            {
                if (finished || pumping) return;
                pumping = true;
                try
                {
                    if (!canceled && ShouldCancel())
                    {
                        Cancel();
                        if (finished) return;
                    }
                    if (canceled)
                    {
                        PumpCanceled();
                        return;
                    }
                    PumpActive();
                }
                catch (Exception e)
                {
                    CleanupAfterFailure();
                    try { session.RunOutput(() => { throw e; }); }
                    finally { Finish(); }
                }
                finally
                {
                    pumping = false;
                }
            }

            private bool ShouldCancel()
            {
                if (!source || !ReferenceEquals(session.Avatar, source)) return true;
                return hadOutputListener && !session.HasOutputSubscriber;
            }

            private void PumpCanceled()
            {
                if (pending != null)
                {
                    if (!pending.Task.IsCompleted) return;
                    try { inspection?.SetInstance(VrmRoundTripInspector.CompleteRuntimeLoad(pending)); }
                    catch (Exception e) { Debug.LogException(e); }
                    pending = null;
                }
                if (inspection != null)
                {
                    try { inspection.Release(); }
                    catch (Exception e) { Debug.LogException(e); }
                    inspection = null;
                }
                Finish();
            }

            private void PumpActive()
            {
                switch (stage)
                {
                    case Stage.Analyze:
                        result.report = AvatarAnalyzer.Analyze(source);
                        stage = Stage.WaitForRead;
                        break;
                    case Stage.WaitForRead:
                        if (readTask == null || !readTask.IsCompleted) return;
                        try
                        {
                            data = readTask.GetAwaiter().GetResult();
                        }
                        catch (Exception e)
                        {
                            VrmRoundTripInspector.AddInvalidGlb(result.report, result.filePath, e);
                            data = null;
                            stage = Stage.Publish;
                            return;
                        }
                        inspection = new VrmRoundTripInspector.Inspection(source, options, result, data.Bytes, data.Json);
                        data = null;
                        stage = Stage.StaticFindings;
                        break;
                    case Stage.StaticFindings:
                        inspection.AppendStaticFindings();
                        stage = Stage.StartLoader;
                        break;
                    case Stage.StartLoader:
                        if (!inspection.TryResolveRuntimeLoader())
                        {
                            stage = Stage.Publish;
                            return;
                        }
                        try
                        {
                            pending = inspection.BeginRuntimeLoad();
                        }
                        catch (Exception e)
                        {
                            inspection.AddRuntimeFailure(e);
                            stage = Stage.Release;
                            return;
                        }
                        stage = Stage.WaitForLoader;
                        break;
                    case Stage.WaitForLoader:
                        if (pending == null || !pending.Task.IsCompleted) return;
                        try
                        {
                            inspection.SetInstance(VrmRoundTripInspector.CompleteRuntimeLoad(pending));
                        }
                        catch (Exception e)
                        {
                            inspection.AddRuntimeFailure(e);
                            stage = Stage.Release;
                            return;
                        }
                        stage = Stage.ImportedFindings;
                        break;
                    case Stage.ImportedFindings:
                        try
                        {
                            inspection.AppendImportedFindings();
                        }
                        catch (Exception e)
                        {
                            inspection.AddRuntimeFailure(e);
                            stage = Stage.Release;
                            return;
                        }
                        stage = Stage.ImportedExpressions;
                        break;
                    case Stage.ImportedExpressions:
                        try
                        {
                            inspection.AppendImportedExpressionFindings();
                        }
                        catch (Exception e)
                        {
                            inspection.AddRuntimeFailure(e);
                            stage = Stage.Release;
                            return;
                        }
                        stage = Stage.Release;
                        break;
                    case Stage.Release:
                        var loaded = inspection;
                        inspection = null;
                        pending = null;
                        loaded?.Release();
                        stage = Stage.Publish;
                        break;
                    case Stage.Publish:
                        session.Report = result.report;
                        VrmVerificationWindow.Open(source, options, result);
                        stage = Stage.Done;
                        break;
                    case Stage.Done:
                        Finish();
                        break;
                }
            }

            private void CleanupAfterFailure()
            {
                pending = null;
                if (inspection == null) return;
                try { inspection.Release(); }
                catch (Exception e) { Debug.LogException(e); }
                inspection = null;
            }

            private void Finish()
            {
                if (finished) return;
                finished = true;
                EditorApplication.update -= Pump;
                AssemblyReloadEvents.beforeAssemblyReload -= OnEditorExit;
                EditorApplication.quitting -= OnEditorExit;
                if (!ReferenceEquals(session.comparison, this)) return;
                session.comparison = null;
                session.NotifyStagedOutputCompleted();
            }
        }
    }
}
