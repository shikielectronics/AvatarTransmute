using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AvatarTransmute
{
    internal sealed class NdmfTransformMap
    {
        private readonly GameObject sourceRoot;
        private readonly Dictionary<Transform, Transform> copyBySource = new Dictionary<Transform, Transform>();

        private NdmfTransformMap(GameObject source)
        {
            sourceRoot = source;
        }

        internal static NdmfTransformMap Capture(GameObject source, GameObject copy)
        {
            var map = new NdmfTransformMap(source);
            if (!source || !copy) return map;
            var copyByPath = new Dictionary<string, Transform>(StringComparer.Ordinal);
            foreach (var transform in copy.GetComponentsInChildren<Transform>(true))
            {
                if (!transform) continue;
                copyByPath[AvatarIds.Of(copy.transform, transform)] = transform;
            }
            foreach (var transform in source.GetComponentsInChildren<Transform>(true))
            {
                if (!transform) continue;
                string path = AvatarIds.Of(source.transform, transform);
                if (copyByPath.TryGetValue(path, out var copyTransform) && copyTransform &&
                    copyTransform.name == transform.name)
                    map.copyBySource[transform] = copyTransform;
            }
            return map;
        }

        internal Transform ResolveFromSource(Transform sourceTransform, GameObject baked)
        {
            if (!sourceTransform || !baked) return null;
            if (sourceTransform == baked.transform || sourceTransform.IsChildOf(baked.transform))
                return sourceTransform;
            if (copyBySource.TryGetValue(sourceTransform, out var copyRef) && copyRef &&
                (copyRef == baked.transform || copyRef.IsChildOf(baked.transform)))
                return copyRef;
            if (!sourceRoot || !(sourceTransform == sourceRoot.transform || sourceTransform.IsChildOf(sourceRoot.transform)))
                return null;
            return ResolveByRules(baked, AvatarIds.Of(sourceRoot.transform, sourceTransform),
                AnimationUtility.CalculateTransformPath(sourceTransform, sourceRoot.transform),
                RendererTypeOf(sourceTransform));
        }

        internal static Transform ResolveByRules(GameObject baked, string path, string label, Type rendererType)
        {
            if (!baked) return null;
            var root = baked.transform;
            if (!string.IsNullOrEmpty(path))
            {
                var samePath = AvatarIds.Resolve(root, path);
                if (samePath && samePath != root &&
                    (string.IsNullOrEmpty(label) ||
                     AnimationUtility.CalculateTransformPath(samePath, root) == label) &&
                    RendererTypeOf(samePath) == rendererType)
                    return samePath;
            }
            if (string.IsNullOrEmpty(label)) return null;
            Transform found = null;
            int count = 0;
            foreach (var transform in baked.GetComponentsInChildren<Transform>(true))
            {
                if (!transform || transform == root) continue;
                if (AnimationUtility.CalculateTransformPath(transform, root) != label) continue;
                count++;
                found = transform;
            }
            if (count == 1 && RendererTypeOf(found) == rendererType) return found;
            return null;
        }

        internal static Type RendererTypeOf(Transform transform) =>
            transform ? transform.GetComponent<Renderer>()?.GetType() : null;
    }

    internal static class NdmfReferenceGuard
    {
        internal static void Check(GameObject source, GameObject baked, IEnumerable<string> referenceIds, bool remapped = false)
        {
            if (!source || !baked) throw new ArgumentNullException();
            if (remapped)
            {
                foreach (string id in (referenceIds ?? Enumerable.Empty<string>()).Distinct())
                    if (!AvatarIds.Resolve(baked.transform, id))
                        throw new InvalidOperationException("Modular Avatarの自動確定後に設定の参照先を特定できません（ID: " + (id ?? "未設定") +
                            "）。MA衣装を反映して確定コピーを作成し、そのコピーで対象を選び直してください。");
                return;
            }
            foreach (string id in (referenceIds ?? Enumerable.Empty<string>()).Distinct())
            {
                var before = AvatarIds.Resolve(source.transform, id);
                var after = AvatarIds.Resolve(baked.transform, id);
                var beforeRenderer = before ? before.GetComponent<Renderer>() : null;
                var afterRenderer = after ? after.GetComponent<Renderer>() : null;
                if (!before || !after ||
                    !string.Equals(AvatarIds.Label(source.transform, before), AvatarIds.Label(baked.transform, after), StringComparison.Ordinal) ||
                    (beforeRenderer ? beforeRenderer.GetType() : null) != (afterRenderer ? afterRenderer.GetType() : null))
                    throw new InvalidOperationException("NDMF処理で設定の参照先が変化しました（ID: " + (id ?? "未設定") +
                        " / 元: " + (before ? AvatarIds.Label(source.transform, before) : "参照なし") +
                        "）。別の対象への誤適用を防ぐため停止しました。MA衣装を反映した確定コピーを作成し、そのコピーで対象を選び直してください。");
            }
        }

        private const string Unresolved = "unresolved:";
        private static bool IsUnresolved(string id) =>
            id != null && id.StartsWith(Unresolved, StringComparison.Ordinal);

        private static bool HasOutfitSetting(VrmExportOptions options) =>
            options != null &&
            ((options.maOutfitSelections != null && options.maOutfitSelections.Any(s => s != null)) ||
             (options.maOutfitPrefabs != null && options.maOutfitPrefabs.Any(p => p != null)) ||
             (options.maOutfitFinalStates != null && options.maOutfitFinalStates.Any(s => s != null)));

        internal static int Remap(GameObject source, GameObject baked, VrmExportOptions options, AvatarReport report) =>
            Remap(source, baked, options, report, null, null);

        internal static int Remap(GameObject source, GameObject baked, VrmExportOptions options, AvatarReport report,
            Action<string, string, string> onDropped) =>
            Remap(source, baked, options, report, onDropped, null);

        internal static int Remap(GameObject source, GameObject baked, VrmExportOptions options, AvatarReport report,
            Action<string, string, string> onDropped, NdmfTransformMap transformMap)
        {
            return RemapCore(source, baked, options, report, onDropped, transformMap,
                strict: false, outfitSettings: HasOutfitSetting(options));
        }

        internal static int RemapStrict(GameObject source, GameObject baked, VrmExportOptions options,
            AvatarReport report, Action<string, string, string> onDropped, NdmfTransformMap transformMap)
        {
            return RemapCore(source, baked, options, report, onDropped, transformMap,
                strict: true, outfitSettings: true);
        }

        private static Transform ResolveUniqueNameAndType(GameObject source, GameObject baked, Transform before)
        {
            var type = NdmfTransformMap.RendererTypeOf(before);
            int sourceCount = 0;
            foreach (var t in source.GetComponentsInChildren<Transform>(true))
            {
                if (!t) continue;
                if (t.name == before.name && NdmfTransformMap.RendererTypeOf(t) == type) sourceCount++;
            }
            if (sourceCount != 1) return null;
            Transform found = null;
            int bakedCount = 0;
            foreach (var t in baked.GetComponentsInChildren<Transform>(true))
            {
                if (!t) continue;
                if (t.name != before.name || NdmfTransformMap.RendererTypeOf(t) != type) continue;
                bakedCount++;
                if (t != baked.transform) found = t;
            }
            return bakedCount == 1 ? found : null;
        }

        private static int RemapCore(GameObject source, GameObject baked, VrmExportOptions options,
            AvatarReport report, Action<string, string, string> onDropped, NdmfTransformMap transformMap,
            bool strict, bool outfitSettings)
        {
            if (!source || !baked || options == null) return 0;
            bool publicRules = !strict && !outfitSettings;
            bool requireUniqueSource = strict || outfitSettings;
            int changed = 0;
            var byPath = new Dictionary<string, List<Transform>>(StringComparer.Ordinal);
            var byName = new Dictionary<string, List<Transform>>(StringComparer.Ordinal);
            if (publicRules)
            {
                foreach (var t in baked.GetComponentsInChildren<Transform>(true))
                {
                    if (!t || t == baked.transform) continue;
                    Add(byPath, AvatarIds.Label(baked.transform, t), t);
                    Add(byName, t.name, t);
                }
            }
            var cache = new Dictionary<string, string>(StringComparer.Ordinal);
            string Map(string id)
            {
                if (string.IsNullOrEmpty(id)) return id;
                if (cache.TryGetValue(id, out var known)) return known;
                string result;
                var before = AvatarIds.Resolve(source.transform, id);
                if (!before)
                {
                    result = strict ? null : Unresolved + id;
                    cache[id] = result;
                    return result;
                }
                Transform after;
                if (publicRules)
                {
                    var type = before.GetComponent<Renderer>()?.GetType();
                    after = null;
                    if (byPath.TryGetValue(AvatarIds.Label(source.transform, before), out var samePath) &&
                        samePath.Count == 1)
                        after = samePath[0];
                    else if (byName.TryGetValue(before.name, out var sameName))
                    {
                        var candidates = sameName.Where(t => t.GetComponent<Renderer>()?.GetType() == type).ToList();
                        if (candidates.Count == 1) after = candidates[0];
                    }
                    if (after && after.GetComponent<Renderer>()?.GetType() != type) after = null;
                }
                else
                {
                    after = transformMap != null
                        ? transformMap.ResolveFromSource(before, baked)
                        : NdmfTransformMap.ResolveByRules(baked, AvatarIds.Of(source.transform, before),
                            AvatarIds.Label(source.transform, before), NdmfTransformMap.RendererTypeOf(before));
                    if (!after) after = ResolveUniqueNameAndType(source, baked, before);
                }
                if (after && after != baked.transform)
                {
                    result = AvatarIds.Of(baked.transform, after);
                    if (result != id) changed++;
                }
                else
                {
                    result = strict ? null : Unresolved + id;
                }
                cache[id] = result;
                return result;
            }
            // NDMF optimizers can move or rename a blendshape.
            var skins = baked.GetComponentsInChildren<SkinnedMeshRenderer>(true).Where(r => r && r.sharedMesh).ToArray();
            HashSet<string> sourceShapeNames = null;
            int moved = 0, renamed = 0, merged = 0, removed = 0, ambiguous = 0, dropped = 0;

            bool SourceShapeUnique(string shape)
            {
                int count = 0;
                foreach (var skin in source.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                {
                    if (!skin || !skin.sharedMesh || skin.sharedMesh.GetBlendShapeIndex(shape) < 0) continue;
                    if (++count > 1) return false;
                }
                return count == 1;
            }

            bool RejectAmbiguous(string shape, string context, IEnumerable<(SkinnedMeshRenderer skin, string shape)> candidates,
                bool keepUnresolved, out string reason)
            {
                if (!keepUnresolved)
                {
                    ambiguous++;
                    report?.Add(Severity.Warning, "NDMF_BLENDSHAPE_AMBIGUOUS", shape,
                        $"{context}のBlendShape「{shape}」はNDMF処理後に候補を一意に特定できなかったため、割当を外しました。候補: " +
                        string.Join("、", candidates.Select(c => $"「{AvatarIds.Label(baked.transform, c.skin.transform)}" +
                            $"（ID: {AvatarIds.Of(baked.transform, c.skin.transform)}） / {c.shape}」")));
                }
                reason = "NDMF後にBlendShapeの割当先を一意に特定できません。";
                return false;
            }

            bool FollowShape(string sourceId, ref string id, ref string shape, string context, out string dropReason,
                bool strictFollow, bool requireUniqueSource)
            {
                dropReason = "";
                var skin = !string.IsNullOrEmpty(id) && !IsUnresolved(id)
                    ? AvatarIds.Resolve(baked.transform, id)?.GetComponent<SkinnedMeshRenderer>()
                    : null;
                if (skin && skin.sharedMesh && skin.sharedMesh.GetBlendShapeIndex(shape) >= 0) return true;
                string originalShape = shape;
                var owners = skins.Where(r => r.sharedMesh.GetBlendShapeIndex(originalShape) >= 0).ToArray();
                if (owners.Length == 1)
                {
                    if (requireUniqueSource && !SourceShapeUnique(originalShape))
                        return RejectAmbiguous(originalShape, context,
                            owners.Select(r => (r, originalShape)), false, out dropReason);
                    moved++;
                    id = AvatarIds.Of(baked.transform, owners[0].transform);
                    return true;
                }
                if (owners.Length > 1)
                    return RejectAmbiguous(originalShape, context, owners.Select(r => (r, originalShape)),
                        !strictFollow && IsUnresolved(id), out dropReason);

                var candidates = new List<(SkinnedMeshRenderer skin, string shape)>();
                var ambiguousCandidates = new List<(SkinnedMeshRenderer skin, string shape)>();
                string member = "_" + originalShape + "_";
                foreach (var candidate in skins)
                {
                    var mesh = candidate.sharedMesh;
                    for (int i = 0; i < mesh.blendShapeCount; i++)
                    {
                        string name = mesh.GetBlendShapeName(i);
                        string members = GetAaoMergedMembers(name, member);
                        if (members == null) continue;

                        // The baked copy does not expose AAO's renderer merge mapping.
                        sourceShapeNames ??= CollectShapeNames(source.transform);
                        var match = MatchAaoMember(members, originalShape, sourceShapeNames);
                        if (match == AaoMemberMatch.Exact) candidates.Add((candidate, name));
                        if (match == AaoMemberMatch.Ambiguous) ambiguousCandidates.Add((candidate, name));
                    }
                }

                if (candidates.Count == 0)
                {
                    if (ambiguousCandidates.Count > 0)
                        return RejectAmbiguous(originalShape, context, ambiguousCandidates,
                            !strictFollow && IsUnresolved(id), out dropReason);

                    if (!strictFollow && IsUnresolved(id)) return false;

                    removed++;
                    report?.Add(Severity.Warning, "NDMF_BLENDSHAPE_REMOVED", originalShape,
                        $"{context}のBlendShape「{originalShape}」はNDMF（AAOの自動最適化など）で削除されたため、割当を外しました。" +
                        "残す場合は、そのBlendShapeを最適化の対象から除外するか、MA衣装を反映してから割り当ててください。");
                    dropReason = "NDMF後にBlendShapeの割当先を一意に特定できません。";
                    return false;
                }

                var preferred = candidates;
                if (preferred.Count > 1 && skin)
                {
                    var local = preferred.Where(c => c.skin == skin).ToList();
                    if (local.Count > 0) preferred = local;
                }
                if (preferred.Count > 1)
                    return RejectAmbiguous(originalShape, context, candidates,
                        !strictFollow && IsUnresolved(id), out dropReason);
                if (requireUniqueSource && !SourceShapeUnique(originalShape))
                    return RejectAmbiguous(originalShape, context,
                        candidates.Select(c => (c.skin, c.shape)), false, out dropReason);

                var target = preferred[0];
                id = AvatarIds.Of(baked.transform, target.skin.transform);
                shape = target.shape;
                renamed++;
                if (report != null)
                {
                    var sourceRenderer = AvatarIds.Resolve(source.transform, sourceId);
                    string sourcePath = RendererLabel(source.transform, sourceRenderer);
                    string targetPath = RendererLabel(baked.transform, target.skin.transform);
                    report.Add(Severity.Info, "NDMF_BLENDSHAPE_FOLLOWED", originalShape,
                        $"{context}のBlendShape割当を追従しました。「{sourcePath} / {originalShape}」→「{targetPath} / {shape}」。" +
                        "同じBlendShapeに統合された他のメンバーがある場合は、一緒に動きます。");
                }
                return true;
            }

            if (options.expressions != null)
            {
                var groups = new Dictionary<(string preset, string rendererId, string shape),
                    (ExpressionBinding first, List<(string shape, float weight)> sources)>();
                options.expressions.RemoveAll(e =>
                {
                    if (e == null) return false;
                    string originalShape = e.blendShape;
                    string sourceId = e.rendererId;
                    string mapped = Map(sourceId);
                    if (strict)
                    {
                        e.rendererId = mapped;
                        if (!FollowShape(sourceId, ref e.rendererId, ref e.blendShape, $"表情「{e.preset}」",
                                out string reason, true, true) || e.rendererId == null)
                        {
                            dropped++;
                            onDropped?.Invoke($"表情「{e.preset} / {originalShape}」", sourceId,
                                string.IsNullOrEmpty(reason)
                                    ? "NDMF後のコピーで参照先のRendererを特定できません。"
                                    : reason);
                            return true;
                        }
                    }
                    else
                    {
                        e.rendererId = mapped;
                        bool canFollow = !string.IsNullOrEmpty(originalShape) && e.rendererId != null &&
                            (!IsUnresolved(e.rendererId) ||
                             AvatarIds.Resolve(source.transform, sourceId)?.GetComponent<SkinnedMeshRenderer>());
                        if (!canFollow) return false;
                        if (!FollowShape(sourceId, ref e.rendererId, ref e.blendShape, $"表情「{e.preset}」",
                                out _, false, requireUniqueSource))
                            return !IsUnresolved(e.rendererId);
                    }

                    var key = (e.preset, e.rendererId, e.blendShape);
                    bool duplicate = groups.TryGetValue(key, out var group);
                    if (!duplicate) groups.Add(key, group = (e, new List<(string, float)>()));
                    group.sources.Add((originalShape, e.weight));
                    if (duplicate) merged++;
                    return duplicate;
                });

                foreach (var (first, sources) in groups.Values)
                {
                    if (!sources.Any(s => !s.weight.Equals(first.weight))) continue;
                    first.weight = sources.Max(s => s.weight);
                    report?.Add(Severity.Warning, "NDMF_BLENDSHAPE_MERGED", first.blendShape,
                        $"表情「{first.preset}」の割当をBlendShape「{first.blendShape}」に統合し、最大ウェイト {first.weight} を採用しました。" +
                        "統合元: " + string.Join("、", sources.Select(s => $"「{s.shape}」={s.weight}")));
                }
            }
            if (options.blendShapeBakeRules != null)
            {
                var rules = new Dictionary<(string rendererId, string shape), (string sourceShape, bool bake)>();
                options.blendShapeBakeRules.RemoveAll(e =>
                {
                    if (e == null) return false;
                    string originalShape = e.blendShape;
                    string sourceId = e.rendererId;
                    string mapped = Map(sourceId);
                    if (strict)
                    {
                        e.rendererId = mapped;
                        if (!FollowShape(sourceId, ref e.rendererId, ref e.blendShape, "ベイク設定",
                                out string reason, true, true) || e.rendererId == null)
                        {
                            dropped++;
                            onDropped?.Invoke($"ベイク設定「{originalShape}」", sourceId,
                                string.IsNullOrEmpty(reason)
                                    ? "NDMF後のコピーで参照先のRendererを特定できません。"
                                    : reason);
                            return true;
                        }
                    }
                    else
                    {
                        e.rendererId = mapped;
                        bool canFollow = !string.IsNullOrEmpty(originalShape) && e.rendererId != null &&
                            (!IsUnresolved(e.rendererId) ||
                             AvatarIds.Resolve(source.transform, sourceId)?.GetComponent<SkinnedMeshRenderer>());
                        if (!canFollow) return false;
                        if (!FollowShape(sourceId, ref e.rendererId, ref e.blendShape, "ベイク設定",
                                out _, false, requireUniqueSource))
                            return !IsUnresolved(e.rendererId);
                    }

                    var key = (e.rendererId, e.blendShape);
                    if (!rules.TryGetValue(key, out var first))
                    {
                        rules.Add(key, (originalShape, e.bake));
                        return false;
                    }
                    merged++;
                    if (first.bake != e.bake)
                        report?.Add(Severity.Warning, "NDMF_BLENDSHAPE_MERGED", e.blendShape,
                            $"BlendShape「{e.blendShape}」のベイク設定を統合しました。" +
                            $"設定値が異なるため、先頭の「{first.sourceShape}」（{(first.bake ? "ベイクする" : "ベイクしない")}）を採用し、" +
                            $"「{originalShape}」（{(e.bake ? "ベイクする" : "ベイクしない")}）の設定を外しました。");
                    return true;
                });
            }
            if (options.expressionMaterials != null)
            {
                if (strict)
                {
                    options.expressionMaterials.RemoveAll(e =>
                    {
                        if (e == null) return false;
                        string mapped = Map(e.rendererId);
                        if (mapped != null) { e.rendererId = mapped; return false; }
                        dropped++;
                        onDropped?.Invoke($"表情マテリアル「{e.preset}」", e.rendererId,
                            "NDMF後のコピーで参照先のRendererを特定できません。");
                        return true;
                    });
                }
                else
                {
                    foreach (var e in options.expressionMaterials)
                        if (e != null) e.rendererId = Map(e.rendererId);
                }
            }
            if (options.manualMaterialMergeGroups != null)
            {
                if (strict)
                {
                    options.manualMaterialMergeGroups.RemoveAll(e =>
                    {
                        if (e == null) return false;
                        string mapped = Map(e.rendererId);
                        if (mapped != null) { e.rendererId = mapped; return false; }
                        dropped++;
                        onDropped?.Invoke($"手動マテリアル統合「{e.name}」", e.rendererId,
                            "NDMF後のコピーで参照先のRendererを特定できません。");
                        return true;
                    });
                }
                else
                {
                    foreach (var e in options.manualMaterialMergeGroups)
                        if (e != null) e.rendererId = Map(e.rendererId);
                }
            }
            if (options.materialMergeAutoExclusions != null)
            {
                if (strict)
                {
                    options.materialMergeAutoExclusions.RemoveAll(e =>
                    {
                        if (e == null) return false;
                        string mapped = Map(e.rendererId);
                        if (mapped != null) { e.rendererId = mapped; return false; }
                        dropped++;
                        onDropped?.Invoke("自動材質統合の除外", e.rendererId,
                            "NDMF後のコピーで参照先のRendererを特定できません。");
                        return true;
                    });
                }
                else
                {
                    foreach (var e in options.materialMergeAutoExclusions)
                        if (e != null) e.rendererId = Map(e.rendererId);
                }
            }
            if (options.manualSprings != null)
            {
                if (strict)
                {
                    for (int i = 0; i < options.manualSprings.Count; i++)
                    {
                        var binding = options.manualSprings[i];
                        if (binding == null) { options.manualSprings.RemoveAt(i--); continue; }
                        string mappedRoot = Map(binding.rootId);
                        if (mappedRoot == null)
                        {
                            dropped++;
                            onDropped?.Invoke("手動揺れ物設定", binding.rootId,
                                "NDMF後のコピーで揺れ物のルートを特定できません。");
                            options.manualSprings.RemoveAt(i--);
                            continue;
                        }
                        binding.rootId = mappedRoot;
                        if (binding.colliderIds != null)
                        {
                            for (int j = 0; j < binding.colliderIds.Count; j++)
                            {
                                string mappedCollider = Map(binding.colliderIds[j]);
                                if (mappedCollider != null) { binding.colliderIds[j] = mappedCollider; continue; }
                                dropped++;
                                onDropped?.Invoke("手動揺れ物のコライダー", binding.colliderIds[j],
                                    "NDMF後のコピーでコライダーを特定できません。");
                                binding.colliderIds.RemoveAt(j--);
                            }
                        }
                    }
                }
                else
                {
                    foreach (var e in options.manualSprings)
                        if (e != null)
                        {
                            e.rootId = Map(e.rootId);
                            if (e.colliderIds != null) e.colliderIds = e.colliderIds.Select(Map).ToList();
                        }
                }
            }
            if (options.springCollisions != null)
            {
                if (strict)
                {
                    for (int i = 0; i < options.springCollisions.Count; i++)
                    {
                        var binding = options.springCollisions[i];
                        if (binding == null) { options.springCollisions.RemoveAt(i--); continue; }
                        string mappedRoot = Map(binding.rootId);
                        if (mappedRoot == null)
                        {
                            dropped++;
                            onDropped?.Invoke("揺れ物の衝突設定", binding.rootId,
                                "NDMF後のコピーで揺れ物のルートを特定できません。");
                            options.springCollisions.RemoveAt(i--);
                            continue;
                        }
                        binding.rootId = mappedRoot;
                        if (binding.colliderIds != null)
                        {
                            for (int j = 0; j < binding.colliderIds.Count; j++)
                            {
                                string mappedCollider = Map(binding.colliderIds[j]);
                                if (mappedCollider != null) { binding.colliderIds[j] = mappedCollider; continue; }
                                dropped++;
                                onDropped?.Invoke("揺れ物の衝突コライダー", binding.colliderIds[j],
                                    "NDMF後のコピーでコライダーを特定できません。");
                                binding.colliderIds.RemoveAt(j--);
                            }
                        }
                    }
                }
                else
                {
                    foreach (var e in options.springCollisions)
                        if (e != null)
                        {
                            e.rootId = Map(e.rootId);
                            if (e.colliderIds != null) e.colliderIds = e.colliderIds.Select(Map).ToList();
                        }
                }
            }
            if (strict)
            {
                report?.Add(dropped > 0 || ambiguous > 0 ? Severity.Warning : Severity.Info, "NDMF_REFERENCES_REMAPPED", "",
                    $"Modular Avatarの自動確定に合わせて設定の参照先を {changed} 件付け替えました。" +
                    $"NDMFでBlendShapeが別Rendererへ移った割当 {moved} 件と、名前が変わった割当 {renamed} 件を追従しました。" +
                    $"重複する割当 {merged} 件を統合し、特定できず外した参照 {dropped} 件、候補を一意に特定できない割当 {ambiguous} 件、" +
                    $"削除されたBlendShapeの割当 {removed} 件を外しました。");
            }
            else
            {
                int unresolved = ExportReferences(options).Where(IsUnresolved).Distinct().Count();
                report?.Add(unresolved > 0 || ambiguous > 0 ? Severity.Warning : Severity.Info, "NDMF_REFERENCES_REMAPPED", "",
                    $"Modular Avatarの自動確定に合わせて設定の参照先を {changed} 件付け替えました（一意に特定できない参照 {unresolved} 件）。" +
                    $"NDMFでBlendShapeが別Rendererへ移った割当 {moved} 件と、名前が変わった割当 {renamed} 件を追従しました。" +
                    $"重複する割当 {merged} 件を統合し、候補を一意に特定できない割当 {ambiguous} 件と、削除されたBlendShapeの割当 {removed} 件を外しました。");
            }
            return changed;
        }

        internal static List<string> RemapObjectReferences(GameObject source, GameObject baked,
            OptimizationOptions optimization, VrmExportOptions exportOptions, AvatarReport report,
            NdmfTransformMap transformMap = null)
        {
            var issues = new List<string>();
            if (!source || !baked) return issues;

            string DescribeTarget(string id)
            {
                if (string.IsNullOrEmpty(id)) return "(未設定)";
                var transform = AvatarIds.Resolve(source.transform, id);
                return transform ? AvatarIds.Label(source.transform, transform) : id;
            }
            void AddIssue(string context, string originalId, string reason)
            {
                string message = $"{context}「{DescribeTarget(originalId)}」を外しました: {reason}";
                issues.Add(message);
                if (report != null)
                {
                    string path = DescribeTarget(originalId);
                    report.Add(Severity.Warning, "NDMF_REFERENCE_REMOVED", path, message);
                }
            }

            if (exportOptions != null)
            {
                RemapStrict(source, baked, exportOptions, report, (context, originalId, reason) =>
                    AddIssue(context, originalId, reason), transformMap);

                if (exportOptions.maOutfitFinalStates != null)
                {
                    for (int i = 0; i < exportOptions.maOutfitFinalStates.Count; i++)
                    {
                        var state = exportOptions.maOutfitFinalStates[i];
                        if (state == null) { exportOptions.maOutfitFinalStates.RemoveAt(i--); continue; }
                        var resolved = ModularAvatarOutfits.ResolveInCopyByLocation(baked.transform, state.path, state.label, state.name);
                        if (!resolved)
                        {
                            AddIssue("確定済み衣装の表示状態", !string.IsNullOrEmpty(state.label) ? state.label : state.name,
                                "NDMF後のコピーで衣装の範囲を特定できません。");
                            exportOptions.maOutfitFinalStates.RemoveAt(i--);
                            continue;
                        }
                        state.path = AvatarIds.Of(baked.transform, resolved);
                        state.label = AnimationUtility.CalculateTransformPath(resolved, baked.transform);
                        state.name = resolved.name;
                    }
                }
            }

            if (optimization != null)
            {
                var byLabel = new Dictionary<string, List<Transform>>(StringComparer.Ordinal);
                foreach (var transform in baked.GetComponentsInChildren<Transform>(true))
                {
                    if (!transform || transform == baked.transform) continue;
                    Add(byLabel, AvatarIds.Label(baked.transform, transform), transform);
                }
                var cache = new Dictionary<string, (string mapped, string reason)>(StringComparer.Ordinal);
                (string mapped, string reason) MapOptimizationId(string id)
                {
                    if (string.IsNullOrEmpty(id)) return (id, "");
                    if (cache.TryGetValue(id, out var known)) return known;
                    var before = AvatarIds.Resolve(source.transform, id);
                    if (!before || before == source.transform)
                    {
                        var missing = ((string)null, "元アバターで参照先を解決できません。");
                        cache[id] = missing;
                        return missing;
                    }
                    Transform after = transformMap != null
                        ? transformMap.ResolveFromSource(before, baked)
                        : NdmfTransformMap.ResolveByRules(baked, AvatarIds.Of(source.transform, before),
                            AvatarIds.Label(source.transform, before), NdmfTransformMap.RendererTypeOf(before));
                    if (!after || after == baked.transform)
                    {
                        var unresolved = ((string)null, "NDMF後のコピーで参照先を一意に特定できません。");
                        cache[id] = unresolved;
                        return unresolved;
                    }
                    var mapped = (AvatarIds.Of(baked.transform, after), "");
                    cache[id] = mapped;
                    return mapped;
                }
                void MapList(List<string> ids, string context)
                {
                    if (ids == null) return;
                    var seen = new HashSet<string>(StringComparer.Ordinal);
                    for (int i = 0; i < ids.Count; i++)
                    {
                        string original = ids[i];
                        var (mapped, reason) = MapOptimizationId(original);
                        if (mapped == null)
                        {
                            AddIssue(context, original, reason);
                            ids.RemoveAt(i--);
                            continue;
                        }
                        if (!seen.Add(mapped))
                        {
                            ids.RemoveAt(i--);
                            continue;
                        }
                        ids[i] = mapped;
                    }
                }
                if (optimization.meshRules != null)
                {
                    for (int i = 0; i < optimization.meshRules.Count; i++)
                    {
                        var rule = optimization.meshRules[i];
                        if (rule == null) { optimization.meshRules.RemoveAt(i--); continue; }
                        var (mapped, reason) = MapOptimizationId(rule.rendererId);
                        if (mapped == null)
                        {
                            AddIssue("メッシュ個別設定", rule.rendererId, reason);
                            optimization.meshRules.RemoveAt(i--);
                            continue;
                        }
                        rule.rendererId = mapped;
                    }
                }
                MapList(optimization.decimateRendererIds, "削減対象メッシュ");
                MapList(optimization.decimateDisabledRendererIds, "削減対象外メッシュ");
                MapList(optimization.decimateLockedRendererIds, "削減ロックメッシュ");
                MapList(optimization.decimateAutoManagedRendererIds, "自動削減対象メッシュ");
                MapList(optimization.excludedObjectIds, "非表示にしたオブジェクト");
                MapList(optimization.disabledPhysBoneIds, "無効化した揺れ物");
                if (optimization.selectedBoneMergePaths != null)
                {
                    for (int i = 0; i < optimization.selectedBoneMergePaths.Count; i++)
                    {
                        string path = optimization.selectedBoneMergePaths[i];
                        if (!string.IsNullOrEmpty(path) && byLabel.TryGetValue(path, out var found) && found.Count == 1)
                            continue;
                        AddIssue("ボーン統合の指定", path,
                            "NDMF後に同じ階層のボーンを一意に特定できません。");
                        optimization.selectedBoneMergePaths.RemoveAt(i--);
                    }
                }
            }
            return issues;
        }

        private static string GetAaoMergedMembers(string name, string member)
        {
            // AAO Editor/Processors/TraceAndOptimize/AutoMergeBlendShape.cs:77-108 joins group names
            // with underscores and appends a zero-based counter local to the renderer.
            const string prefix = "AAO_Merged_";
            if (!name.StartsWith(prefix, StringComparison.Ordinal)) return null;
            int suffixSeparator = name.LastIndexOf('_');
            if (suffixSeparator <= prefix.Length || suffixSeparator == name.Length - 1) return null;

            string suffix = name.Substring(suffixSeparator + 1);
            if (suffix.Length > 1 && suffix[0] == '0') return null;
            if (!int.TryParse(suffix, NumberStyles.None, CultureInfo.InvariantCulture, out _)) return null;

            // A delimited occurrence is a candidate, since underscores can also be part of a source name.
            int membersStart = prefix.Length - 1;
            return name.IndexOf(member, membersStart, suffixSeparator - membersStart + 1, StringComparison.Ordinal) >= 0
                ? name.Substring(prefix.Length, suffixSeparator - prefix.Length)
                : null;
        }

        private static string RendererLabel(Transform root, Transform renderer) =>
            renderer == root ? renderer.name : AvatarIds.Label(root, renderer);

        private static HashSet<string> CollectShapeNames(Transform sourceRoot)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var skin in sourceRoot.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                var mesh = skin.sharedMesh;
                if (!mesh) continue;
                for (int i = 0; i < mesh.blendShapeCount; i++) names.Add(mesh.GetBlendShapeName(i));
            }
            return names;
        }

        private enum AaoMemberMatch
        {
            None,
            Exact,
            Ambiguous
        }

        private static AaoMemberMatch MatchAaoMember(string members, string shape, HashSet<string> sourceNames)
        {
            // AAO joins unescaped names with "_". Track all segmentations into known names to
            // distinguish a complete member from part of a longer name or a match across names.
            var withoutShape = new bool[members.Length + 1];
            var withShape = new bool[members.Length + 1];
            withoutShape[0] = true;
            for (int start = 0; start < members.Length; start++)
            {
                if (!withoutShape[start] && !withShape[start]) continue;
                for (int end = start + 1; end <= members.Length; end++)
                {
                    if (end < members.Length && (members[end] != '_' || end == members.Length - 1)) continue;
                    string name = members.Substring(start, end - start);
                    if (!sourceNames.Contains(name)) continue;
                    int next = end == members.Length ? end : end + 1;
                    if (name == shape) withShape[next] = true;
                    else
                    {
                        withoutShape[next] |= withoutShape[start];
                        withShape[next] |= withShape[start];
                    }
                }
            }
            if (!withShape[members.Length]) return AaoMemberMatch.None;
            return withoutShape[members.Length] ? AaoMemberMatch.Ambiguous : AaoMemberMatch.Exact;
        }

        private static void Add(Dictionary<string, List<Transform>> map, string key, Transform t)
        {
            if (key == null) return;
            if (!map.TryGetValue(key, out var list)) map[key] = list = new List<Transform>();
            list.Add(t);
        }

        internal static IEnumerable<string> ExportReferences(VrmExportOptions options)
        {
            if (options == null) throw new ArgumentNullException(nameof(options));
            return (options.expressions ?? new List<ExpressionBinding>()).Where(e => e != null).Select(e => e.rendererId)
                .Concat((options.expressionMaterials ?? new List<ExpressionMaterialBinding>()).Where(e => e != null).Select(e => e.rendererId))
                .Concat((options.blendShapeBakeRules ?? new List<BlendShapeBakeRule>()).Where(e => e != null).Select(e => e.rendererId))
                .Concat((options.manualMaterialMergeGroups ?? new List<ManualMaterialMergeGroup>()).Where(e => e != null).Select(e => e.rendererId))
                .Concat((options.materialMergeAutoExclusions ?? new List<MaterialMergeAutoExclusion>()).Where(e => e != null).Select(e => e.rendererId))
                .Concat((options.manualSprings ?? new List<ManualSpringBinding>()).Where(e => e != null).SelectMany(e => new[] { e.rootId }.Concat(e.colliderIds ?? new List<string>())))
                .Concat((options.springCollisions ?? new List<SpringCollisionBinding>()).Where(e => e != null).SelectMany(e => new[] { e.rootId }.Concat(e.colliderIds ?? new List<string>())));
        }
    }
}
