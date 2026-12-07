using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using UnityEditor;
using UnityEngine;
using SHIKI.AvatarOptimization;

namespace AvatarTransmute
{
    internal static class Optimizer
    {
        public static OptimizationResult Run(GameObject source, OptimizationOptions options,
                                             IAvatarOptimizationPass[] passes,
                                             ModularAvatarBake.GeneratedAssets generatedAssets = null,
                                             CancellationToken cancellationToken = default(CancellationToken),
                                             bool persistResult = true)
        {
            if (!source || options == null)
                throw new ArgumentNullException();
            cancellationToken.ThrowIfCancellationRequested();
            if (options.removeHiddenObjects && !source.activeInHierarchy)
                throw new InvalidOperationException("非表示削除を使う場合は、元アバターのルートと親を有効にしてください。ルートごと非表示の状態では全体を非表示と判定するため停止しました。");
            if (string.IsNullOrEmpty(options.outputFolder) || !options.outputFolder.StartsWith("Assets/", StringComparison.Ordinal) ||
                options.outputFolder.Contains(".."))
                throw new ArgumentException("出力先はAssets/内のフォルダーを指定してください。");
            if (options.maxTextureSize < 32 || options.maxTextureSize > 8192 ||
                !Mathf.IsPowerOfTwo(options.maxTextureSize))
                throw new ArgumentException("Texture size: 32–8192, power of two");
            if (options.reducePolygons && options.appearanceAwareReduction) AppearanceMeshReducer.Validate(options.appearance);
            if (options.reducePolygons && options.decimatePolygons) DecimateMeshReducer.ValidateRatio(options.decimateRatio);
            if (options.boneMergeMode != BoneMergeMode.Keep) BoneMergeOptimizer.Validate(options);
            // Auto target allocation writes transient per-mesh rules, so do not mutate
            // the caller's saved profile while preparing the post-prune target plan.
            if (options.reducePolygons && options.decimatePolygons && options.decimateAutoAdjust)
                options = JsonUtility.FromJson<OptimizationOptions>(JsonUtility.ToJson(options));
            var before = AvatarAnalyzer.Analyze(source);
            if (before.HasErrors)
                throw new InvalidOperationException(
                    "Missing Scriptを修復してから実行してください。");
            string folder = options.outputFolder.TrimEnd('/') + "/" +
                            DateTime.Now.ToString("yyyyMMdd_HHmmss") + "_" +
                            Guid.NewGuid().ToString("N").Substring(0, 8);
            GameObject copy = null;
            var notes = new AvatarReport();
            try
            {
                EnsureAssetFolder(folder);
                copy = UnityEngine.Object.Instantiate(source);
                copy.name = source.name + "_Transmute";
                // Instantiateはシーンオブジェクト参照を複製内へ再接続する。
                foreach (var id in options.excludedObjectIds)
                {
                    var t = AvatarIds.Resolve(copy.transform, id);
                    if (!t || t == copy.transform)
                        throw new ArgumentException("除外対象が無効です: " + id);
                    t.gameObject.SetActive(false);
                }
                foreach (var id in options.disabledPhysBoneIds)
                {
                    var t = AvatarIds.Resolve(copy.transform, id);
                    if (!t)
                        throw new ArgumentException("PhysBone IDが無効です: " + id);
                    foreach (var b in t.GetComponents<Behaviour>())
                        if (b && (b.GetType().Name == "VRCPhysBone" || b.GetType().FullName == PhysicsSource.PortableBone))
                            b.enabled = false;
                }
                // 削除によってsiblingIndexが変わる前に個別ルールをRenderer参照へ解決する。
                var rendererRules = copy.GetComponentsInChildren<Renderer>(true).ToDictionary(
                    r => r, r => options.meshRules.Find(x => x.rendererId == AvatarIds.Of(copy.transform, r.transform)));
                var originalRendererIds = rendererRules.Keys.ToDictionary(
                    renderer => renderer, renderer => AvatarIds.Of(copy.transform, renderer.transform));
                // siblingIndexが変わる前に、選択IDを複製側のRenderer参照へ変換する。
                var decimateSelection = new HashSet<Renderer>(rendererRules.Keys.Where(r =>
                    DecimateMeshReducer.Selected(options, AvatarIds.Of(copy.transform, r.transform))));
                Func<Renderer, MeshRule, bool> decimateProtected = (r, rule) => DecimateMeshReducer.Protected(copy, r, rule,
                    options.decimateSelectedOnly && decimateSelection.Contains(r), options);
                var originalSkins = options.removeHiddenObjects ? OrphanArmaturePruner.Capture(copy) : null;
                if (options.removeHiddenObjects)
                    HiddenObjectPruner.Run(copy, notes, options.preserveBlendShapesDuringOptimization);
                var cuts = options.removeCoveredFaces ? PoseCheckedOcclusion.Analyze(copy, options, rendererRules, notes) : new Dictionary<Renderer, HashSet<int>>();
                var active = copy.GetComponentsInChildren<Renderer>(true).Where(r => r.enabled && r.gameObject.activeInHierarchy && AvatarAnalyzer.MeshOf(r)).ToArray();
                SHIKI.AvatarOptimization.DecimateTargetPlanner.Plan decimatePlan = null;
                if (options.reducePolygons && options.decimatePolygons && options.decimateAutoAdjust)
                    decimatePlan = ApplyDecimatePlanAfterFaceAnalysis(copy, options, notes,
                        rendererRules, decimateSelection, originalRendererIds, cuts, cancellationToken);
                var plannedDecimateTargets = new Dictionary<Renderer, int>();
                if (decimatePlan != null)
                    foreach (var renderer in rendererRules.Keys)
                    {
                        if (!renderer) continue;
                        string plannedId = AvatarIds.Of(copy.transform, renderer.transform);
                        if (decimatePlan.targets.TryGetValue(plannedId, out int absoluteTarget))
                            plannedDecimateTargets[renderer] = absoluteTarget;
                    }
                if (options.reducePolygons && options.decimatePolygons && options.decimateSelectedOnly &&
                    !active.Any(r => decimateSelection.Contains(r) && !decimateProtected(r, rendererRules[r])))
                    notes.Add(Severity.Warning, "DECIMATE_NO_SELECTION", "", "削減できる選択メッシュがありません。指定なし・保護対象のみ・非表示の場合、デシメートは実行しません。");
                var targets = new Dictionary<Renderer,int>();
                if (options.reducePolygons && !options.decimatePolygons && (options.appearanceAwareReduction || options.targetPlatform == TargetPlatform.Cluster))
                {
                    var counts = active.Select(r => Math.Max(0, ClusterMeshReducer.Count(AvatarAnalyzer.MeshOf(r)) - (cuts.TryGetValue(r, out var removed) ? removed.Count : 0))).ToArray();
                    var protectedMeshes = active.Select(r => options.appearanceAwareReduction
                        ? AppearanceMeshReducer.Protected(copy, r, rendererRules[r], options) : ClusterMeshReducer.IsProtected(r, rendererRules[r], options)).ToArray();
                    var allocation = options.appearanceAwareReduction
                        ? AppearanceMeshReducer.Allocate(counts, protectedMeshes, active.Select(AppearanceMeshReducer.Importance).ToArray(), Mathf.Clamp(options.targetTriangles, 1000, ClusterPreset.DisplayTriangleLimit(options.clusterVrmVersion)))
                        : ClusterMeshReducer.Allocate(counts, protectedMeshes, Mathf.Clamp(options.targetTriangles, 1000, ClusterPreset.DisplayTriangleLimit(options.clusterVrmVersion)));
                    targets = active.Select((r, i) => new { r, target = allocation[i] }).ToDictionary(x => x.r, x => x.target);
                }
                if(!options.reducePolygons)notes.Add(Severity.Info,"POLYGON_REDUCTION_DISABLED","","通常の形状削減は省略します。隠れ面・箱内削除と未参照頂点整理は適用します。");
                else if (!options.decimatePolygons && !options.appearanceAwareReduction && options.targetPlatform != TargetPlatform.Cluster)
                    notes.Add(Severity.Warning, "POLYGON_MODE_INACTIVE", "",
                        "面数指定の旧方式はcluster対象でのみ動きます。一般VRMではデシメートまたは外観優先を選んでください。");
                var materials = new Dictionary<Material, Material>();
                var textures = new Dictionary<Texture, Texture>();
                int number = 0;
                foreach (var renderer in copy.GetComponentsInChildren<Renderer>(true))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var mesh = AvatarAnalyzer.MeshOf(renderer);
                    if (mesh)
                    {
                        var id = AvatarIds.Of(copy.transform, renderer.transform);
                        var rule = rendererRules[renderer];
                        if (options.reducePolygons && (options.decimatePolygons ? decimateProtected(renderer, rule) : options.appearanceAwareReduction ? AppearanceMeshReducer.Protected(copy, renderer, rule, options) : (MeshProtectionPolicy.Resolve(options, rule) == MeshProtection.Keep || options.targetPlatform == TargetPlatform.Cluster && ClusterMeshReducer.IsProtected(renderer, rule, options))))
                        {
                            if (rule != null) { rule = JsonUtility.FromJson<MeshRule>(JsonUtility.ToJson(rule)); rule.triangleRatio = 1; }
                            notes.Add(Severity.Info, "CLUSTER_MESH_PROTECTED", renderer.name, "保護対象のため自動ポリゴン削減を省略します。箱内削除と、別途保護判定した隠れ面削除は適用されます。");
                        }
                        if((!options.reducePolygons || options.appearanceAwareReduction || options.decimatePolygons) && rule!=null)
                        {
                            rule=JsonUtility.FromJson<MeshRule>(JsonUtility.ToJson(rule));rule.triangleRatio=1;
                        }
                        // 全RendererのMeshを独立させる。元のsharedMeshは変更しない。
                        Mesh edited = null, preReductionBaseline = null;
                        bool editedIsUntouchedDirectClone = false;
                        try
                        {
                            cuts.TryGetValue(renderer, out var hiddenFaces);
                            bool keepHiddenShape = options.preserveBlendShapesDuringOptimization &&
                                mesh.blendShapeCount > 0 && (!renderer.enabled || !renderer.gameObject.activeInHierarchy) &&
                                (rule == null || !rule.removeInsideBox);
                            Vector3[] posed = null;
                            if (rule != null && rule.removeInsideBox && renderer is SkinnedMeshRenderer boxSkin &&
                                renderer.enabled && renderer.gameObject.activeInHierarchy)
                            {
                                var pose = new Mesh();
                                try { boxSkin.BakeMesh(pose); posed = pose.vertices; }
                                catch (Exception e) { notes.Add(Severity.Warning, "BOX_POSE_FALLBACK", renderer.name,
                                    "現在ポーズを取得できず基準姿勢で箱判定します: " + e.Message); }
                                finally { UnityEngine.Object.DestroyImmediate(pose); }
                            }
                            bool separateBox = rule != null && rule.removeInsideBox && rule.triangleRatio < .999f;
                            if (separateBox && !keepHiddenShape)
                            {
                                var boxRule = JsonUtility.FromJson<MeshRule>(JsonUtility.ToJson(rule));
                                boxRule.triangleRatio = 1;
                                edited = MeshReducer.Process(mesh, boxRule, notes, hiddenFaces, posed, renderer);
                                preReductionBaseline = UnityEngine.Object.Instantiate(edited);
                                var reduceRule = JsonUtility.FromJson<MeshRule>(JsonUtility.ToJson(rule));
                                reduceRule.removeInsideBox = false;
                                var reduced = MeshReducer.Process(edited, reduceRule, notes, renderer: renderer);
                                UnityEngine.Object.DestroyImmediate(edited); edited = reduced;
                            }
                            else
                            {
                                bool processMesh = !keepHiddenShape &&
                                    (options.compactMeshes || rule != null || (hiddenFaces != null && hiddenFaces.Count > 0));
                                if (processMesh)
                                    edited = MeshReducer.Process(mesh, rule, notes, hiddenFaces, posed, renderer);
                                else
                                {
                                    edited = UnityEngine.Object.Instantiate(mesh);
                                    editedIsUntouchedDirectClone = true;
                                }
                            }
                            if (!preReductionBaseline && !keepHiddenShape && hiddenFaces != null && hiddenFaces.Count > 0)
                            {
                                MeshRule baselineRule = rule != null
                                    ? JsonUtility.FromJson<MeshRule>(JsonUtility.ToJson(rule)) : null;
                                if (baselineRule != null) baselineRule.triangleRatio = 1f;
                                Mesh cutBaseline = MeshReducer.Process(mesh, baselineRule, new AvatarReport(),
                                    hiddenFaces, posed, renderer);
                                if (cutBaseline && ClusterMeshReducer.Count(cutBaseline) < ClusterMeshReducer.Count(mesh))
                                    preReductionBaseline = cutBaseline;
                                else if (cutBaseline)
                                    UnityEngine.Object.DestroyImmediate(cutBaseline);
                            }
                            if (edited.vertexCount == 0)
                            {
                                UnityEngine.Object.DestroyImmediate(edited); edited = null;
                                if (preReductionBaseline) { UnityEngine.Object.DestroyImmediate(preReductionBaseline); preReductionBaseline = null; }
                                UnityEngine.Object.DestroyImmediate(renderer);
                                notes.Add(Severity.Info, "MESH_RENDERER_REMOVED", id,
                                    "除去箱または隠れ面判定で全ての面が消えたため、コピーのRendererのみ削除しました。元Hierarchyは変更していません。");
                                continue;
                            }
                            if (!preReductionBaseline && rule != null && rule.removeInsideBox &&
                                Enumerable.Range(0, edited.subMeshCount).Sum(s => (long)edited.GetIndexCount(s)) <
                                Enumerable.Range(0, mesh.subMeshCount).Sum(s => (long)mesh.GetIndexCount(s)))
                            {
                                preReductionBaseline = UnityEngine.Object.Instantiate(edited);
                                editedIsUntouchedDirectClone = false;
                            }
                            if (options.reducePolygons && options.decimatePolygons && decimateSelection.Contains(renderer) && renderer.enabled && renderer.gameObject.activeInHierarchy &&
                                !decimateProtected(renderer, rule))
                            {
                                if (AppearanceMeshReducer.FaceProtected(copy, renderer))
                                    notes.Add(Severity.Warning, "DECIMATE_FACE_OVERRIDE", renderer.name,
                                        "顔・表情の自動保護を明示選択により解除しました。体メッシュの誤判定でも表示します。生成コピーの表情・輪郭を確認してください。");
                                int? plannedTarget = null;
                                if (plannedDecimateTargets.TryGetValue(renderer, out int absoluteTarget))
                                    plannedTarget = absoluteTarget;
                                editedIsUntouchedDirectClone = false;
                                var reduced = DecimateMeshReducer.Reduce(copy, renderer, edited, options, rule, notes,
                                    plannedTarget, cancellationToken);
                                if (reduced != edited) { UnityEngine.Object.DestroyImmediate(edited); edited = reduced; }
                            }
                            else if (options.reducePolygons && options.decimatePolygons)
                            {
                                notes.Add(Severity.Info, "DECIMATE_EXCLUDED", renderer.name,
                                    $"選択対象={decimateSelection.Contains(renderer)}, 表示中={renderer.enabled && renderer.gameObject.activeInHierarchy}, 保護={decimateProtected(renderer, rule)}。個別の保護設定は全体設定より優先されます。");
                            }
                            else if (options.reducePolygons && !options.decimatePolygons && targets.TryGetValue(renderer, out int target))
                            {
                                editedIsUntouchedDirectClone = false;
                                var reduced = options.appearanceAwareReduction
                                    ? AppearanceMeshReducer.Reduce(copy, renderer, edited, target, options.appearance, notes)
                                    : ClusterMeshReducer.Reduce(edited, target, options.clusterPreserveSeams, notes, renderer);
                                if (reduced != edited) { UnityEngine.Object.DestroyImmediate(edited); edited = reduced; }
                            }
                            int blendShapeTarget = -1;
                            if (plannedDecimateTargets.TryGetValue(renderer, out int decimateShapeTarget))
                                blendShapeTarget = decimateShapeTarget;
                            else if (targets.TryGetValue(renderer, out int reductionShapeTarget))
                                blendShapeTarget = reductionShapeTarget;
                            bool skipBlendShapeCheck = editedIsUntouchedDirectClone && !preReductionBaseline;
                            if (options.preserveBlendShapesDuringOptimization && mesh.blendShapeCount > 0 &&
                                !skipBlendShapeCheck &&
                                !BlendShapePreservation.Maintained(BlendShapeFallbackSource(mesh, preReductionBaseline),
                                    edited, blendShapeTarget, out var shapeReason))
                            {
                                UnityEngine.Object.DestroyImmediate(edited);
                                edited = CreateBlendShapeFallback(mesh, preReductionBaseline);
                                notes.Add(Severity.Warning, "BLENDSHAPE_PRESERVED", renderer.name,
                                    shapeReason + (preReductionBaseline
                                        ? " 除去箱の結果を保持し、追加の形状削減だけを取り消しました。"
                                        : " 元のMeshをコピーして保持しました。このメッシュの面削減は適用されません。"));
                            }
                            if (options.trimUnusedSkinBones && renderer is SkinnedMeshRenderer skin)
                                TrimSkinPalette(skin, edited, notes);
                            if (preReductionBaseline) { UnityEngine.Object.DestroyImmediate(preReductionBaseline); preReductionBaseline = null; }
                        }
                        catch (OperationCanceledException)
                        {
                            if (edited) UnityEngine.Object.DestroyImmediate(edited);
                            if (preReductionBaseline) UnityEngine.Object.DestroyImmediate(preReductionBaseline);
                            throw;
                        }
                        catch (Exception e)
                        {
                            if (edited) UnityEngine.Object.DestroyImmediate(edited);
                            if (preReductionBaseline) UnityEngine.Object.DestroyImmediate(preReductionBaseline);
                            throw new InvalidOperationException(
                                $"軽量化対象: {AvatarIds.Label(copy.transform, renderer.transform)}\nRenderer ID: {id}\nMesh: {mesh.name}\n{e.Message}", e);
                        }
                        AssetDatabase.CreateAsset(edited,
                                                  folder + "/mesh_" + (number++) + ".asset");
                        AvatarAnalyzer.SetMesh(renderer, edited);
                    }
                    var mats = renderer.sharedMaterials;
                    for (int i = 0; i < mats.Length; i++)
                    {
                        var original = mats[i];
                        if (!original)
                            continue;
                        if (!materials.TryGetValue(original, out var material))
                        {
                            material = UnityEngine.Object.Instantiate(original);
                            material.name = original.name + "_Transmute";
                            try
                            {
                                foreach (var property in material.GetTexturePropertyNames())
                                {
                                    var tex = material.GetTexture(property);
                                    if (!tex)
                                        continue;
                                    if (!textures.TryGetValue(tex, out var clone))
                                    {
                                        clone = CopyTexture(tex, folder, number++, options, notes, generatedAssets);
                                        textures.Add(tex, clone);
                                    }
                                    material.SetTexture(property, clone);
                                }
                                string materialPath = folder + "/material_" + number++ + ".mat";
                                AssetDatabase.CreateAsset(material, materialPath);
                                if (!UnityEditor.EditorUtility.IsPersistent(material) ||
                                    !string.Equals(AssetDatabase.GetAssetPath(material), materialPath, StringComparison.Ordinal))
                                    throw new IOException("Optimized material was not saved to its output asset path: " + materialPath);
                            }
                            catch
                            {
                                if (material && !UnityEditor.EditorUtility.IsPersistent(material))
                                    UnityEngine.Object.DestroyImmediate(material);
                                throw;
                            }
                            materials.Add(original, material);
                        }
                        mats[i] = material;
                    }
                    renderer.sharedMaterials = mats;
                }
                if (options.boneMergeMode != BoneMergeMode.Keep)
                {
                    BoneMergeOptimizer.Run(copy, options, notes);
                    AssetDatabase.SaveAssets();
                }
                // Animatorや独自ScriptableObjectは共有。登録Passはこれらを変更してはいけない。
                foreach (var pass in passes)
                    pass.Execute(copy, notes);
                if (options.removeHiddenObjects)
                    OrphanArmaturePruner.Run(copy, originalSkins, notes);
                var after = AvatarAnalyzer.Analyze(copy);
                after.findings.AddRange(notes.findings);
                if (options.targetPlatform == TargetPlatform.Cluster && after.triangles > ClusterPreset.DisplayTriangleLimit(options.clusterVrmVersion))
                {
                    if (options.clusterVrmVersion == VrmSpecVersion.Vrm0)
                        after.Add(Severity.Warning, "CLUSTER_VRM0_DISPLAY_POLYGON", "", $"{after.triangles:N0} / 80,000。VRM 0.xの公開upload hard limitではありませんが、cluster側の最高品質表示目安を超えるため自動リダクションで形状が変化する可能性があります。");
                    else
                        after.Add(Severity.Warning, "CLUSTER_POLYGON_LIMIT", "", $"{after.triangles:N0} / 72,000。cluster VRM 1.0のupload hard limitを超えています。追加の軽量化が必要です。");
                }
                after.Add(
                    Severity.Warning, "ANIMATION_ASSETS_SHARED", "",
                    "Animatorによるマテリアル差替え・再表示は追跡しません。固定衣装用コピーとし" +
                        "て確認してください。");
                string prefab = null, report = null;
                if (persistResult)
                {
                    prefab = folder + "/Avatar.prefab";
                    PrefabUtility.SaveAsPrefabAsset(copy, prefab);
                    report = folder + "/report.json";
                    File.WriteAllText(report, UnityEngine.JsonUtility.ToJson(after, true));
                    AssetDatabase.ImportAsset(report, ImportAssetOptions.ForceSynchronousImport);
                    Undo.RegisterCreatedObjectUndo(copy, "Avatar Transmute copy");
                }
                return new OptimizationResult { avatar = copy, prefabPath = prefab,
                                                reportPath = report, before = before,
                                                after = after, generatedFolder = folder };
            }
            catch (OperationCanceledException e)
            {
                CleanupAndRethrowCancellation(e, folder, copy);
                throw;
            }
            catch
            {
                if (copy)
                    UnityEngine.Object.DestroyImmediate(copy);
                // この実行で作った専用フォルダーだけをロールバックする。
                AssetDatabase.DeleteAsset(folder);
                throw;
            }
        }
        internal static void CleanupAndRethrowCancellation(OperationCanceledException cancellation,
            string folder, GameObject copy)
        {
            if (cancellation == null) throw new ArgumentNullException(nameof(cancellation));
            if (copy) UnityEngine.Object.DestroyImmediate(copy);
            AssetDatabase.DeleteAsset(folder);
            ExceptionDispatchInfo.Capture(cancellation).Throw();
        }

        internal static Mesh BlendShapeFallbackSource(Mesh source, Mesh preReductionBaseline) =>
            preReductionBaseline ? preReductionBaseline : source;

        internal static Mesh CreateBlendShapeFallback(Mesh source, Mesh preReductionBaseline)
        {
            Mesh baseline = BlendShapeFallbackSource(source, preReductionBaseline);
            if (!baseline) throw new ArgumentNullException(nameof(source));
            return UnityEngine.Object.Instantiate(baseline);
        }

        // Temporarily swap readable renderer meshes to the post-occlusion face set while
        // the planner measures each renderer's remaining triangle budget.
        private static SHIKI.AvatarOptimization.DecimateTargetPlanner.Plan ApplyDecimatePlanAfterFaceAnalysis(GameObject avatar,
            OptimizationOptions options, AvatarReport report, Dictionary<Renderer, MeshRule> rendererRules,
            HashSet<Renderer> decimateSelection, Dictionary<Renderer, string> originalRendererIds,
            Dictionary<Renderer, HashSet<int>> cuts, CancellationToken cancellationToken)
        {
            RemapDecimationIdsAfterPruning(avatar, options, rendererRules, decimateSelection, originalRendererIds);

            var originals = new Dictionary<Renderer, Mesh>();
            var scratchMeshes = new List<Mesh>();
            try
            {
                foreach (var pair in cuts)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    Renderer renderer = pair.Key;
                    HashSet<int> hiddenFaces = pair.Value;
                    if (!renderer || hiddenFaces == null || hiddenFaces.Count == 0) continue;
                    Mesh sourceMesh = AvatarAnalyzer.MeshOf(renderer);
                    if (!sourceMesh || !sourceMesh.isReadable) continue;

                    Mesh budgetMesh = MeshReducer.Process(sourceMesh, null, new AvatarReport(),
                        hiddenFaces, renderer: renderer);
                    if (!budgetMesh) continue;
                    budgetMesh.name = sourceMesh.name + "_Budget";
                    originals[renderer] = sourceMesh;
                    scratchMeshes.Add(budgetMesh);
                    AvatarAnalyzer.SetMesh(renderer, budgetMesh);
                }
                cancellationToken.ThrowIfCancellationRequested();
                return DecimateTargetPlanner.Apply(avatar, options, report);
            }
            finally
            {
                foreach (var pair in originals)
                    if (pair.Key) AvatarAnalyzer.SetMesh(pair.Key, pair.Value);
                foreach (Mesh scratch in scratchMeshes)
                    if (scratch) UnityEngine.Object.DestroyImmediate(scratch);
            }
        }

        private static void RemapDecimationIdsAfterPruning(GameObject avatar, OptimizationOptions options,
            Dictionary<Renderer, MeshRule> rendererRules, HashSet<Renderer> decimateSelection,
            Dictionary<Renderer, string> originalRendererIds)
        {
            options.decimateRendererIds = decimateSelection.Where(renderer => renderer)
                .Select(renderer => AvatarIds.Of(avatar.transform, renderer.transform)).Distinct().ToList();
            options.decimateDisabledRendererIds = RemapRendererIds(avatar,
                options.decimateDisabledRendererIds, originalRendererIds);
            options.decimateLockedRendererIds = RemapRendererIds(avatar,
                options.decimateLockedRendererIds, originalRendererIds);
            options.decimateAutoManagedRendererIds = RemapRendererIds(avatar,
                options.decimateAutoManagedRendererIds, originalRendererIds);

            var liveRules = new HashSet<MeshRule>();
            foreach (var pair in rendererRules)
            {
                Renderer renderer = pair.Key;
                MeshRule rule = pair.Value;
                if (!renderer || rule == null) continue;
                rule.rendererId = AvatarIds.Of(avatar.transform, renderer.transform);
                liveRules.Add(rule);
            }
            if (options.meshRules != null)
                options.meshRules.RemoveAll(rule => rule == null || !liveRules.Contains(rule));
        }

        private static List<string> RemapRendererIds(GameObject avatar, List<string> ids,
            Dictionary<Renderer, string> originalRendererIds)
        {
            if (ids == null) return null;
            var requested = new HashSet<string>(ids);
            return originalRendererIds
                .Where(pair => pair.Key && requested.Contains(pair.Value))
                .Select(pair => AvatarIds.Of(avatar.transform, pair.Key.transform))
                .Distinct().ToList();
        }

        // Creates the output tree through AssetDatabase so every folder is registered immediately.
        // A full AssetDatabase.Refresh is unnecessary and dominated the small-run cost.
        private static void EnsureAssetFolder(string folder)
        {
            string normalized = folder.Replace('\\', '/').TrimEnd('/');
            if (!normalized.StartsWith("Assets/", StringComparison.Ordinal))
                throw new ArgumentException("The output folder must be inside Assets.", nameof(folder));

            string[] segments = normalized.Split('/');
            string parent = segments[0];
            for (int index = 1; index < segments.Length; index++)
            {
                string path = parent + "/" + segments[index];
                if (!AssetDatabase.IsValidFolder(path))
                {
                    string guid = AssetDatabase.CreateFolder(parent, segments[index]);
                    if (string.IsNullOrEmpty(guid))
                        throw new IOException("Could not create output folder: " + path);
                }
                parent = path;
            }
        }

        internal static void TrimSkinPalette(SkinnedMeshRenderer skin, Mesh mesh,
                                            AvatarReport report)
        {
            if (!mesh.isReadable)
            {
                report.Add(Severity.Warning, "PALETTE_UNREADABLE", skin.name,
                           "Read/Writeが無効なためボーンパレット削減を省略しました。");
                return;
            }
            var counts = mesh.GetBonesPerVertex();
            // GetBonesPerVertexはMesh所有メモリ。呼び出し側で解放しない。
            if (counts.Any(x => x > 4))
            {
                report.Add(Severity.Warning, "PALETTE_WEIGHTS", skin.name,
                           "5ウェイト以上のためパレット削減を省略しました。");
                return;
            }
            var weights = mesh.boneWeights;
            var bones = skin.bones;
            var bind = mesh.bindposes;
            if (weights.Length == 0)
                return;
            if (bones == null || bones.Length != bind.Length || bones.Any(b => !b))
            {
                report.Add(Severity.Warning, "PALETTE_INVALID_BONES", skin.name,
                           "Skin bones contain null references or do not match the bind pose palette; palette trimming was skipped.");
                return;
            }
            var used = new SortedSet<int>();
            foreach (var w in weights)
            {
                if (w.weight0 > 0)
                    used.Add(w.boneIndex0);
                if (w.weight1 > 0)
                    used.Add(w.boneIndex1);
                if (w.weight2 > 0)
                    used.Add(w.boneIndex2);
                if (w.weight3 > 0)
                    used.Add(w.boneIndex3);
            }
            if (used.Count == 0)
                return;
            if (used.Any(i => i < 0 || i >= bones.Length))
            {
                report.Add(Severity.Warning, "PALETTE_INVALID_INDICES", skin.name,
                           "Skin weights reference a missing bone; palette trimming was skipped.");
                return;
            }
            var map = used.Select((old, index) => new { old, index })
                          .ToDictionary(x => x.old, x => x.index);
            for (int i = 0; i < weights.Length; i++)
            {
                var w = weights[i];
                w.boneIndex0 = w.weight0 > 0 ? map[w.boneIndex0] : 0;
                w.boneIndex1 = w.weight1 > 0 ? map[w.boneIndex1] : 0;
                w.boneIndex2 = w.weight2 > 0 ? map[w.boneIndex2] : 0;
                w.boneIndex3 = w.weight3 > 0 ? map[w.boneIndex3] : 0;
                weights[i] = w;
            }
            mesh.boneWeights = weights;
            mesh.bindposes = used.Select(i => bind[i]).ToArray();
            skin.bones = used.Select(i => bones[i]).ToArray();
            report.Add(
                Severity.Info, "SKIN_PALETTE", skin.name,
                $"スキン参照 {bones.Length} → {used.Count}。骨のTransform自体は維持します。");
        }
        private static Texture CopyTexture(Texture texture, string folder, int n,
                                           OptimizationOptions options, AvatarReport report,
                                           ModularAvatarBake.GeneratedAssets generatedAssets)
        {
            string path = AssetDatabase.GetAssetPath(texture);
            var importer = AssetImporter.GetAtPath(path) as TextureImporter;
            if (importer != null && texture is Texture2D && !string.IsNullOrEmpty(path) &&
                File.Exists(path))
            {
                string dest = folder + "/texture_" + n + Path.GetExtension(path);
                if (!AssetDatabase.CopyAsset(path, dest))
                    throw new IOException("Texture copy failed: " + path);
                var target = (TextureImporter)AssetImporter.GetAtPath(dest);
                bool importerChanged = false;
                if (options.resizeTextures)
                {
                    int maxTextureSize = Math.Min(target.maxTextureSize,
                                                     Mathf.NextPowerOfTwo(options.maxTextureSize));
                    if (target.maxTextureSize != maxTextureSize)
                    {
                        target.maxTextureSize = maxTextureSize;
                        importerChanged = true;
                    }
                    foreach (var platform in new[] { "Standalone", "Android", "iPhone", "WebGL" })
                    {
                        var setting = target.GetPlatformTextureSettings(platform);
                        if (setting.overridden && setting.maxTextureSize > target.maxTextureSize)
                        {
                            setting.maxTextureSize =
                                Math.Min(setting.maxTextureSize, target.maxTextureSize);
                            target.SetPlatformTextureSettings(setting);
                            importerChanged = true;
                        }
                    }
                }
                // A freshly copied texture is already imported; reimporting it with unchanged
                // settings only costs time. Reimport solely when a setting actually changed.
                if (importerChanged) target.SaveAndReimport();
                return AssetDatabase.LoadAssetAtPath<Texture>(dest);
            }

            if (generatedAssets != null && generatedAssets.OwnsAssetPath(path))
            {
                if (!(texture is Texture2D sourceTexture))
                    throw new InvalidOperationException(
                        $"NDMFの一時Texture「{texture.name}」({texture.GetType().Name})は軽量化出力へ安全に複製できません。生成元を確認してから再実行してください。");

                string dest = folder + "/texture_" + n + ".asset";
                var clone = UnityEngine.Object.Instantiate(sourceTexture);
                clone.name = sourceTexture.name + "_Transmute";
                clone.hideFlags = HideFlags.None;
                try
                {
                    AssetDatabase.CreateAsset(clone, dest);
                    var persisted = AssetDatabase.LoadAssetAtPath<Texture2D>(dest);
                    if (!persisted || !UnityEditor.EditorUtility.IsPersistent(persisted) ||
                        !string.Equals(AssetDatabase.GetAssetPath(persisted), dest, StringComparison.Ordinal))
                        throw new IOException("NDMF Texture2D was not saved as an independent output asset: " + dest);
                    if (options.resizeTextures)
                        report.Add(Severity.Warning, "TEXTURE_RESIZE_UNAVAILABLE", sourceTexture.name,
                            "NDMF生成Texture2Dを軽量化出力へ独立保存しました。通常のTextureImporterを持たないため、このTextureの解像度変更は適用していません。");
                    return persisted;
                }
                catch
                {
                    if (AssetDatabase.LoadAssetAtPath<Texture2D>(dest))
                        AssetDatabase.DeleteAsset(dest);
                    else if (clone && !UnityEditor.EditorUtility.IsPersistent(clone))
                        UnityEngine.Object.DestroyImmediate(clone);
                    throw;
                }
            }

            report.Add(
                Severity.Warning, "TEXTURE_SHARED", texture.name,
                "通常の画像アセットでないため解像度変更を省略し、元テクスチャを参照します。");
            return texture;
        }
    }
}
