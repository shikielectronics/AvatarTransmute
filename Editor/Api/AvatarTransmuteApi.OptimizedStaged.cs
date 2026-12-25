using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using UnityEngine;

namespace AvatarTransmute
{
    public static partial class AvatarTransmuteApi
    {
        internal static bool CanBeginStagedOptimizedExport(OptimizationOptions optimization)
        {
            if (optimization == null) return false;
            return AvatarOptimizationMethodAdapter.Normalize(optimization.optimizationMethod) ==
                   AvatarOptimizationMethod.StandaloneAdo &&
                   AvatarOptimizationMethodAdapter.IsStandaloneAdoAvailable() &&
                   AvatarOptimizationMethodAdapter.IsStagedStandaloneAdoAvailable();
        }

        internal static ExportVrmOperation BeginExportVrmOptimizedWithProgress(GameObject avatar,
            VrmExportOptions options, OptimizationOptions optimization, string absolutePath,
            Func<string, bool, bool> reportProgress)
        {
            if (options == null) throw new ArgumentNullException(nameof(options));
            if (optimization == null) throw new ArgumentNullException(nameof(optimization));
            if (!avatar) throw new ArgumentNullException(nameof(avatar));
            if (!CanBeginStagedOptimizedExport(optimization)) return null;
            var optionsSnapshot = JsonUtility.FromJson<VrmExportOptions>(JsonUtility.ToJson(options));
            var optimizationSnapshot = JsonUtility.FromJson<OptimizationOptions>(JsonUtility.ToJson(optimization));
            var method = AvatarOptimizationMethodAdapter.Normalize(optimizationSnapshot.optimizationMethod);
            Enter();
            try
            {
                return new ExportVrmOperation(avatar, optionsSnapshot, absolutePath, method,
                    reportProgress, optimizationSnapshot);
            }
            catch
            {
                busy = false;
                throw;
            }
        }

        internal sealed partial class ExportVrmOperation
        {
            private readonly OptimizationOptions combinedOptimization;
            private AvatarOptimizationMethodAdapter.StandaloneAdoStagedCopy combinedAdo;
            private OptimizationResult combinedOptimized;
            private List<GameObject> combinedInputs;
            private List<string> combinedRepair;
            private AvatarReport combinedAppearance;
            private HashSet<string> combinedOutputFoldersBefore;

            private IEnumerator<VrmExportStep> Run() =>
                combinedOptimization != null ? RunCombined() : RunStandard();

            private IEnumerator<VrmExportStep> RunCombined()
            {
                PreparedNdmfInput prepared = null;
                try
                {
                    yield return VrmExportStep.Work;
                    ExportProgressContext.SetStage(progress, "export/prepare-ndmf");
                    var requestedMethod = AvatarOptimizationMethodAdapter.Normalize(
                        combinedOptimization.optimizationMethod);
                    var prepareMethod = requestedMethod == AvatarOptimizationMethod.StandaloneAdo
                        ? AvatarOptimizationMethod.Legacy : requestedMethod;
                    prepared = PrepareConditionalNdmf(avatar, combinedOptimization.ndmfPcPlatform,
                        options.autoBakeModularAvatar, options.materialRules, progress.CancellationToken,
                        prepareMethod, suppressAdoDuringNdmf: true, outfitOptions: options);
                    yield return VrmExportStep.Work;
                    var effectiveOptions = ForPreparedInput(avatar, prepared, options);
                    if (prepared.temporary)
                    {
                        NdmfReferenceGuard.Check(avatar, prepared.input,
                            NdmfReferenceGuard.ExportReferences(effectiveOptions), prepared.modularAvatar);
                        var optimizationIds = OptimizationReferenceIds(combinedOptimization);
                        if (optimizationIds.Any())
                            NdmfReferenceGuard.Check(avatar, prepared.input, optimizationIds);
                    }
                    yield return VrmExportStep.Work;

                    ExportProgressContext.SetStage(progress, "export/optimize");
                    progress.CancellationToken.ThrowIfCancellationRequested();
                    combinedOutputFoldersBefore = ExistingAssetFolderAncestors(
                        combinedOptimization.outputFolder);
                    combinedRepair = new List<string>();
                    combinedAppearance = new AvatarReport();
                    combinedInputs = new List<GameObject>();
                    var optimizationInput = PrepareCombinedOptimizationInput(prepared.input,
                        effectiveOptions, combinedRepair, combinedAppearance, combinedInputs,
                        prepared.outfitApplication?.applied);
                    yield return VrmExportStep.Work;

                    var optimize = RunCombinedOptimization(optimizationInput,
                        progress.CancellationToken);
                    try
                    {
                        while (optimize.MoveNext())
                            yield return optimize.Current;
                    }
                    finally { optimize.Dispose(); }

                    var inner = ExportPreparedInputStaged(avatar, prepared, effectiveOptions,
                        absolutePath, progress, method, null, null, state, combinedOptimized.avatar,
                        applyVrcInitialState: false, preAppliedAppearance: combinedAppearance,
                        preAppliedRepair: combinedRepair, optimizationResult: combinedOptimized);
                    try
                    {
                        while (inner.MoveNext())
                            yield return inner.Current;
                    }
                    finally { inner.Dispose(); }

                    result = state.Result;
                    if (result == null)
                        throw new InvalidOperationException("VRM出力結果を生成できませんでした。");
                }
                finally
                {
                    CleanupCombinedOptimization();
                    prepared?.Dispose();
                }
            }

            private IEnumerator<VrmExportStep> RunCombinedOptimization(GameObject input,
                CancellationToken cancellationToken)
            {
                var pending = AvatarOptimizationMethodAdapter.PendingExternalInputs(input);
                if (pending.Count > 0)
                    throw new InvalidOperationException(
                        "Standalone ADO は専用コピー上でのみ実行できます。未処理の " +
                        string.Join(" / ", pending) + " 設定が残っています。");
                var workingOptions = JsonUtility.FromJson<OptimizationOptions>(
                    JsonUtility.ToJson(combinedOptimization));
                var staged = AvatarOptimizationMethodAdapter.BeginStandaloneAdoCopy(input,
                    workingOptions, cancellationToken);
                if (staged == null)
                    throw new InvalidOperationException(
                        "Standalone ADO のステージ API を開始できませんでした。");
                combinedAdo = staged;
                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    bool finished = staged.Poll();
                    if (staged.IsCanceled) throw new OperationCanceledException();
                    if (staged.IsFaulted)
                        throw staged.Error ?? new InvalidOperationException(
                            "Standalone ADO のコピー作成に失敗しました。");
                    if (!finished)
                    {
                        yield return VrmExportStep.Progress(
                            Mathf.Clamp01(0.15f + staged.Progress * 0.35f));
                        continue;
                    }
                    break;
                }

                cancellationToken.ThrowIfCancellationRequested();
                var copy = staged.OptimizedCopy;
                var prefabPath = staged.PrefabPath;
                if (!copy || string.IsNullOrEmpty(prefabPath))
                    throw new InvalidOperationException(
                        "Standalone ADO が有効な軽量化コピーを返しませんでした。");
                var optimized = new OptimizationResult
                {
                    avatar = copy,
                    prefabPath = prefabPath,
                    reportPath = Path.GetDirectoryName(prefabPath)?.Replace('\\', '/') +
                                 "/ado_report.json",
                    before = AvatarAnalyzer.Analyze(input)
                };
                optimized.after = staged.Report is SHIKI.AvatarOptimization.OptimizationReport report
                    ? AvatarTransmuteOptimizationAdapter.ToAvatarReport(report)
                    : AvatarAnalyzer.Analyze(copy);
                optimized.generatedFolder =
                    Path.GetDirectoryName(prefabPath)?.Replace('\\', '/');
                combinedOptimized = optimized;
                FinalizeStandaloneAdoCopy(optimized, cancellationToken);
                yield return VrmExportStep.Progress(0.5f);
            }

            private void CleanupCombinedOptimization()
            {
                if (combinedOptimization == null) return;
                string folder = combinedOptimized?.generatedFolder;
                GameObject copy = combinedOptimized?.avatar;
                try
                {
                    if (combinedAdo != null)
                    {
                        if (string.IsNullOrEmpty(folder))
                        {
                            var prefabPath = combinedAdo.PrefabPath;
                            if (!string.IsNullOrEmpty(prefabPath))
                                folder = Path.GetDirectoryName(prefabPath)?.Replace('\\', '/');
                        }
                        if (!copy) copy = combinedAdo.OptimizedCopy;
                    }
                }
                catch (Exception e) { Debug.LogException(e); }
                try { combinedAdo?.Cancel(); }
                catch (Exception e) { Debug.LogException(e); }
                try { combinedAdo?.Dispose(); }
                catch (Exception e) { Debug.LogException(e); }
                combinedAdo = null;
                try
                {
                    if (copy) UnityEngine.Object.DestroyImmediate(copy);
                }
                catch (Exception e) { Debug.LogException(e); }
                combinedOptimized = null;
                try
                {
                    if (combinedInputs != null)
                    {
                        for (int i = combinedInputs.Count - 1; i >= 0; i--)
                            if (combinedInputs[i])
                                UnityEngine.Object.DestroyImmediate(combinedInputs[i]);
                        combinedInputs.Clear();
                    }
                }
                catch (Exception e) { Debug.LogException(e); }
                combinedInputs = null;
                try
                {
                    if (!string.IsNullOrEmpty(folder) &&
                        UnityEditor.AssetDatabase.IsValidFolder(folder))
                        UnityEditor.AssetDatabase.DeleteAsset(folder);
                    if (combinedOutputFoldersBefore != null)
                        DeleteNewEmptyAssetFolders(combinedOptimization.outputFolder,
                            combinedOutputFoldersBefore);
                }
                catch (Exception e) { Debug.LogException(e); }
                combinedOutputFoldersBefore = null;
                combinedRepair = null;
                combinedAppearance = null;
            }
        }
    }
}
