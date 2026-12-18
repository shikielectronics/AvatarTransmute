using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using SHIKI.AvatarOptimization;
using SHIKI.AvatarOptimization.Decimation;
using SHIKI.AvatarOptimization.UI;
using SHIKI.UI;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace AvatarTransmute
{
    /// <summary>
    /// Debounced, latest-wins decimation preview. The production Burst decimator is advanced
    /// across editor ticks; only the final capture/apply of Unity meshes happens on the main
    /// thread. The last valid result stays visible while a newer request is processed.
    /// </summary>
    internal sealed class NextDecimationPreviewController : IDisposable
    {
        internal sealed class Row
        {
            public string Id;
            public string Name;
            public long Before;
            public long After;
            public bool Changed;
        }

        private const double DebounceSeconds = 0.32;
        private readonly AvatarTransmuteSession session;
        private readonly NextOptimizationPreview preview;
        private readonly PreviewTaskScheduler scheduler;
        private readonly List<NextDecimationPreviewPlanItem> activeItems =
            new List<NextDecimationPreviewPlanItem>();
        private readonly List<DecimationEngine.StagedBatchOperation> retiringOperations =
            new List<DecimationEngine.StagedBatchOperation>();
        private readonly List<Row> rows = new List<Row>();
        private readonly List<Mesh> ownedMeshes = new List<Mesh>();
        private readonly Dictionary<string, Mesh> appliedMeshes =
            new Dictionary<string, Mesh>(StringComparer.Ordinal);
        private DecimationEngine.StagedBatchOperation operation;
        private string activeKey;
        private string requestedKey;
        private string appliedKey;
        private string error;
        private bool processing;
        private bool disposed;
        private bool updatingHooked;
        private float progress;
        private double lastNotify;
        private long totalBefore;
        private long totalAfter;
        private int includedCount;
        private int changedCount;

        internal NextDecimationPreviewController(AvatarTransmuteSession session, NextOptimizationPreview preview)
        {
            this.session = session ?? throw new ArgumentNullException(nameof(session));
            this.preview = preview ?? throw new ArgumentNullException(nameof(preview));
            scheduler = new PreviewTaskScheduler(DebounceSeconds);
            session.OptimizationChanged += OnOptimizationChanged;
            preview.Disposed += OnPreviewDisposed;
        }

        internal event Action Changed;

        internal bool IsProcessing => processing;
        internal string Error => error;
        internal float Progress => progress;
        internal long TotalBefore => totalBefore;
        internal long TotalAfter => totalAfter;
        internal int IncludedCount => includedCount;
        internal int ChangedCount => changedCount;
        internal IReadOnlyList<Row> Rows => rows;
        internal IReadOnlyDictionary<string, Mesh> CurrentMeshes => appliedMeshes;
        internal bool HasResult => appliedKey != null;

        internal void RequestRefresh(bool debounce = true)
        {
            if (disposed) return;
            if (!CanPreview())
            {
                CancelActive();
                error = null;
                ClearResult();
                processing = false;
                RaiseChanged();
                return;
            }

            string key = CurrentKey();
            if (string.Equals(key, requestedKey, StringComparison.Ordinal) &&
                (processing || operation != null)) return;
            requestedKey = key;
            CancelActive();
            error = null;
            processing = true;
            progress = 0f;
            if (debounce)
            {
                scheduler.Schedule(token => StartOperation(token, key));
            }
            else
            {
                StartOperation(CancellationToken.None, key);
            }
            EnsureUpdateHook();
            RaiseChanged();
        }

        private void OnOptimizationChanged() => RequestRefresh(debounce: true);

        private void OnPreviewDisposed() => Dispose();

        private bool CanPreview()
        {
            if (session == null || !session.Avatar) return false;
            var options = session.PageOptimization;
            return options != null && options.reducePolygons &&
                   (options.decimatePolygons || options.appearanceAwareReduction);
        }

        private string CurrentKey()
        {
            var avatar = session?.Avatar;
            return avatar ? avatar.GetInstanceID().ToString() + "|" + session.OptimizationSettingsKey() : null;
        }

        private bool IsKeyCurrent(string key) =>
            !disposed && preview != null && !preview.IsDisposed &&
            string.Equals(key, CurrentKey(), StringComparison.Ordinal);

        private void StartOperation(CancellationToken token, string key)
        {
            if (disposed || operation != null) return;
            if (!IsKeyCurrent(key))
            {
                processing = false;
                RaiseChanged();
                return;
            }

            try
            {
                var plan = NextDecimationPreviewPlan.Build(session.Avatar, session.PageOptimization,
                    session.PageMeshRule);
                activeItems.Clear();
                activeItems.AddRange(plan.Items);
                totalBefore = plan.TotalTriangles;
                totalAfter = plan.TotalTriangles;
                includedCount = plan.IncludedCount;
                changedCount = 0;
                progress = 0f;
                activeKey = key;
                if (plan.Requests.Count == 0)
                {
                    ApplyMeshes(new Dictionary<string, Mesh>(), plan.Items, key);
                    processing = false;
                    appliedKey = key;
                    RaiseChanged();
                    return;
                }

                operation = DecimationEngine.BeginStagedBatch(plan.Requests, token);
                EnsureUpdateHook();
                RaiseChanged();
            }
            catch (OperationCanceledException)
            {
                processing = false;
                RaiseChanged();
            }
            catch (Exception exception)
            {
                Fail(exception);
            }
        }

        private void EnsureUpdateHook()
        {
            if (updatingHooked || disposed) return;
            updatingHooked = true;
            EditorApplication.update += Poll;
        }

        private void Poll()
        {
            if (disposed) return;
            for (int i = retiringOperations.Count - 1; i >= 0; i--)
            {
                var retired = retiringOperations[i];
                try
                {
                    if (retired.Poll())
                    {
                        retired.Dispose();
                        retiringOperations.RemoveAt(i);
                    }
                }
                catch (Exception exception)
                {
                    Debug.LogException(exception);
                    retired.Dispose();
                    retiringOperations.RemoveAt(i);
                }
            }

            if (operation != null)
            {
                bool done;
                try { done = operation.PollBudgeted(); }
                catch (Exception exception)
                {
                    Fail(exception);
                    return;
                }
                progress = operation.Progress;
                if (done) CompleteOperation();
                else if (EditorApplication.timeSinceStartup - lastNotify > 0.08)
                {
                    lastNotify = EditorApplication.timeSinceStartup;
                    RaiseChanged();
                }
            }

            if (!disposed && operation == null && retiringOperations.Count == 0 && !processing)
            {
                updatingHooked = false;
                EditorApplication.update -= Poll;
            }
        }

        private void CompleteOperation()
        {
            var completed = operation;
            operation = null;
            if (completed == null) return;
            var transient = new List<Mesh>();
            try
            {
                if (completed.IsFaulted)
                {
                    Fail(completed.Error ?? new InvalidOperationException("The staged decimation failed."));
                    return;
                }
                if (completed.IsCanceled)
                {
                    processing = false;
                    RaiseChanged();
                    return;
                }

                var results = completed.TakeResults();
                for (int i = 0; i < results.Length; i++)
                    if (results[i].Mesh) transient.Add(results[i].Mesh);

                if (!IsKeyCurrent(activeKey))
                {
                    DestroyTransient(transient);
                    processing = false;
                    RaiseChanged();
                    return;
                }

                var meshes = new Dictionary<string, Mesh>(StringComparer.Ordinal);
                var appliedRows = new List<Row>();
                long after = totalBefore;
                int changed = 0;
                for (int i = 0; i < activeItems.Count && i < results.Length; i++)
                {
                    var item = activeItems[i];
                    var candidate = results[i].Mesh;
                    bool keepSource = !candidate;
                    if (!keepSource)
                    {
                        var options = session.PageOptimization;
                        bool performance = options.reducePolygons && options.decimatePolygons &&
                                           options.decimatePerformancePriority;
                        if (!DecimateMeshReducer.Compatible(item.Source, candidate, out _))
                            keepSource = true;
                        else if (options.preserveBlendShapesDuringOptimization &&
                                 item.Source.blendShapeCount > 0 &&
                                 !BlendShapePreservation.Maintained(item.Source, candidate, item.Target,
                                     out _, performance))
                            keepSource = true;
                    }

                    long candidateTriangles = keepSource ? item.Before : ClusterMeshReducer.Count(candidate);
                    if (keepSource)
                    {
                        if (candidate) UnityEngine.Object.DestroyImmediate(candidate);
                        transient.Remove(candidate);
                    }
                    else
                    {
                        candidate.name = item.Source.name + "_Decimate";
                        candidate.RecalculateBounds();
                        meshes[item.Id] = candidate;
                        transient.Remove(candidate);
                        after = AddCandidate(after, item.Before, candidateTriangles);
                        if (candidateTriangles < item.Before) changed++;
                    }
                    appliedRows.Add(new Row
                    {
                        Id = item.Id,
                        Name = item.Renderer ? item.Renderer.name : item.Id,
                        Before = item.Before,
                        After = candidateTriangles,
                        Changed = candidateTriangles < item.Before
                    });
                }
                DestroyTransient(transient);

                totalAfter = after;
                changedCount = changed;
                includedCount = activeItems.Count;
                try
                {
                    ApplyMeshes(meshes, appliedRows, activeKey);
                }
                catch
                {
                    ClearResult();
                    DestroyMeshes(meshes.Values);
                    throw;
                }
                appliedKey = activeKey;
                processing = false;
                progress = 1f;
                RaiseChanged();
            }
            catch (Exception exception)
            {
                DestroyTransient(transient);
                Fail(exception);
            }
            finally
            {
                completed.Dispose();
                activeItems.Clear();
                activeKey = null;
            }
        }

        private void ApplyMeshes(Dictionary<string, Mesh> meshes, List<NextDecimationPreviewPlanItem> items,
            string key)
        {
            var appliedRows = items.Select(item => new Row
            {
                Id = item.Id,
                Name = item.Renderer ? item.Renderer.name : item.Id,
                Before = item.Before,
                After = item.Before,
                Changed = false
            }).ToList();
            ApplyMeshes(meshes, appliedRows, key);
        }

        private void ApplyMeshes(Dictionary<string, Mesh> meshes, List<Row> appliedRows, string key)
        {
            if (disposed) return;
            if (preview != null && !preview.IsDisposed)
                preview.SetReducedMeshes(meshes);

            var previous = ownedMeshes.ToArray();
            ownedMeshes.Clear();
            ownedMeshes.AddRange(meshes.Values.Where(mesh => mesh));
            appliedMeshes.Clear();
            foreach (var pair in meshes)
                if (pair.Value) appliedMeshes[pair.Key] = pair.Value;
            foreach (var mesh in previous)
                if (mesh) UnityEngine.Object.DestroyImmediate(mesh);

            rows.Clear();
            rows.AddRange(appliedRows);
            if (meshes.Count == 0) changedCount = 0;
            appliedKey = key;
            if (preview != null && !preview.IsDisposed)
                preview.SetStatusText(StatusText);
            RaiseChanged();
        }

        private void Fail(Exception exception)
        {
            if (exception != null) Debug.LogException(exception);
            error = exception != null ? exception.Message : "unknown";
            processing = false;
            operation?.Dispose();
            operation = null;
            activeItems.Clear();
            activeKey = null;
            RaiseChanged();
        }

        private void CancelActive()
        {
            scheduler.Cancel();
            if (operation != null)
            {
                operation.Cancel();
                retiringOperations.Add(operation);
                operation = null;
            }
            activeItems.Clear();
            activeKey = null;
        }

        private void ClearResult()
        {
            appliedKey = null;
            var previous = ownedMeshes.ToArray();
            ownedMeshes.Clear();
            appliedMeshes.Clear();
            foreach (var mesh in previous)
                if (mesh) UnityEngine.Object.DestroyImmediate(mesh);
            rows.Clear();
            totalBefore = 0;
            totalAfter = 0;
            includedCount = 0;
            changedCount = 0;
            if (preview != null && !preview.IsDisposed)
            {
                preview.ClearReducedMeshes();
                preview.SetStatusText(StatusText);
            }
        }

        internal static long AddCandidate(long total, long before, long after) =>
            total + after - before;

        private static void DestroyTransient(List<Mesh> meshes)
        {
            foreach (var mesh in meshes)
                if (mesh) UnityEngine.Object.DestroyImmediate(mesh);
            meshes.Clear();
        }

        private static void DestroyMeshes(IEnumerable<Mesh> meshes)
        {
            foreach (var mesh in meshes)
                if (mesh) UnityEngine.Object.DestroyImmediate(mesh);
        }

        internal string StatusText
        {
            get
            {
                if (!string.IsNullOrEmpty(error))
                    return NextUi.F("reduce_preview_failed", error);
                if (!CanPreview())
                    return NextUi.T("reduce_preview_disabled");
                if (processing)
                    return NextUi.F("reduce_preview_processing", Mathf.RoundToInt(progress * 100f));
                if (appliedKey != null)
                    return NextUi.F("reduce_preview_counts", totalBefore, totalAfter) +
                        "\n" + NextUi.F("reduce_preview_renderers", changedCount, includedCount);
                return NextUi.T("reduce_preview_waiting");
            }
        }

        private void RaiseChanged()
        {
            if (disposed) return;
            Changed?.Invoke();
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            if (updatingHooked)
            {
                EditorApplication.update -= Poll;
                updatingHooked = false;
            }
            session.OptimizationChanged -= OnOptimizationChanged;
            preview.Disposed -= OnPreviewDisposed;
            session.ClearSceneDecimatePreview();
            scheduler.Dispose();
            CancelActive();
            foreach (var retired in retiringOperations) retired.Dispose();
            retiringOperations.Clear();
            ClearResult();
            Changed = null;
        }
    }
}
