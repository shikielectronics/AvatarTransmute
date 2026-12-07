using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEngine;

namespace AvatarTransmute
{
    internal static class NdmfReferenceGuard
    {
        internal static void Check(GameObject source, GameObject baked, IEnumerable<string> referenceIds, bool remapped = false)
        {
            if (!source || !baked) throw new ArgumentNullException();
            if (remapped)
            {
                // IDs already point into the baked copy (see Remap): only require that they still resolve.
                foreach (string id in (referenceIds ?? Enumerable.Empty<string>()).Distinct())
                    if (!AvatarIds.Resolve(baked.transform, id))
                        throw new InvalidOperationException("Modular Avatarの自動確定後に設定の参照先を特定できません（ID: " + (id ?? "未設定") +
                            "）。『NDMFコピーを作成』でコピーを作り、そのコピーで対象を選び直してください。");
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
                        "）。別の対象への誤適用を防ぐため停止しました。NDMFコピーを作成し、そのコピーで対象を選び直してください。");
            }
        }

        // When Modular Avatar is baked automatically, IDs recorded on the unbaked avatar are sibling-index
        // paths that MA can shift. Re-point each reference to the baked object with the same name path, or
        // the single object with the same name and renderer type. Ambiguous references are left untouched so
        // Check() still stops instead of applying a setting to the wrong object.
        // Prefix that can never resolve (AvatarIds parses integers), so Check() stops on it.
        private const string Unresolved = "unresolved:";
        private static bool IsUnresolved(string id) => id?.StartsWith(Unresolved, StringComparison.Ordinal) == true;

        internal static int Remap(GameObject source, GameObject baked, VrmExportOptions options, AvatarReport report)
        {
            if (!source || !baked || options == null) return 0;
            var byPath = new Dictionary<string, List<Transform>>(StringComparer.Ordinal);
            var byName = new Dictionary<string, List<Transform>>(StringComparer.Ordinal);
            foreach (var t in baked.GetComponentsInChildren<Transform>(true))
            {
                if (t == baked.transform) continue;
                Add(byPath, AvatarIds.Label(baked.transform, t), t);
                Add(byName, t.name, t);
            }
            int changed = 0;
            var cache = new Dictionary<string, string>(StringComparer.Ordinal);
            string Map(string id)
            {
                if (string.IsNullOrEmpty(id)) return id;
                if (cache.TryGetValue(id, out var known)) return known;
                string result = id;
                var before = AvatarIds.Resolve(source.transform, id);
                if (before)
                {
                    var type = before.GetComponent<Renderer>()?.GetType();
                    Transform after = null;
                    if (byPath.TryGetValue(AvatarIds.Label(source.transform, before), out var samePath) && samePath.Count == 1)
                        after = samePath[0];
                    else if (byName.TryGetValue(before.name, out var sameName))
                    {
                        var candidates = sameName.Where(t => t.GetComponent<Renderer>()?.GetType() == type).ToList();
                        if (candidates.Count == 1) after = candidates[0];
                    }
                    if (after && after.GetComponent<Renderer>()?.GetType() == type)
                    {
                        result = AvatarIds.Of(baked.transform, after);
                        if (result != id) changed++;
                    }
                    else result = Unresolved + id;
                }
                else result = Unresolved + id;
                cache[id] = result;
                return result;
            }
            // NDMF optimizers can move or rename a blendshape.
            var skins = baked.GetComponentsInChildren<SkinnedMeshRenderer>(true).Where(r => r && r.sharedMesh).ToArray();
            HashSet<string> sourceShapeNames = null;
            int moved = 0, renamed = 0, merged = 0, removed = 0, ambiguous = 0;

            bool RejectAmbiguous(string shape, string context, IEnumerable<(SkinnedMeshRenderer skin, string shape)> candidates,
                bool keepUnresolved)
            {
                if (keepUnresolved) return false;

                ambiguous++;
                report?.Add(Severity.Warning, "NDMF_BLENDSHAPE_AMBIGUOUS", shape,
                    $"{context}のBlendShape「{shape}」はNDMF処理後に候補を一意に特定できなかったため、割当を外しました。候補: " +
                    string.Join("、", candidates.Select(c => $"「{AvatarIds.Label(baked.transform, c.skin.transform)}" +
                        $"（ID: {AvatarIds.Of(baked.transform, c.skin.transform)}） / {c.shape}」")));
                return false;
            }

            bool FollowShape(string sourceId, ref string id, ref string shape, string context)
            {
                bool keepUnresolved = IsUnresolved(id);
                var skin = AvatarIds.Resolve(baked.transform, id)?.GetComponent<SkinnedMeshRenderer>();
                if (skin && skin.sharedMesh && skin.sharedMesh.GetBlendShapeIndex(shape) >= 0) return true;
                string originalShape = shape;
                var owners = skins.Where(r => r.sharedMesh.GetBlendShapeIndex(originalShape) >= 0).ToArray();
                if (owners.Length == 1)
                {
                    moved++;
                    id = AvatarIds.Of(baked.transform, owners[0].transform);
                    return true;
                }
                if (owners.Length > 1)
                    return RejectAmbiguous(originalShape, context, owners.Select(r => (r, originalShape)), keepUnresolved);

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
                        return RejectAmbiguous(originalShape, context, ambiguousCandidates, keepUnresolved);

                    if (keepUnresolved) return false;

                    removed++;
                    report?.Add(Severity.Warning, "NDMF_BLENDSHAPE_REMOVED", originalShape,
                        $"{context}のBlendShape「{originalShape}」はNDMF（AAOの自動最適化など）で削除されたため、割当を外しました。" +
                        "残す場合は、そのBlendShapeを最適化の対象から除外するか、Modular Avatarを先にベイクしてから割り当ててください。");
                    return false;
                }

                var preferred = candidates;
                if (preferred.Count > 1 && skin)
                {
                    var local = preferred.Where(c => c.skin == skin).ToList();
                    if (local.Count > 0) preferred = local;
                }
                if (preferred.Count > 1)
                    return RejectAmbiguous(originalShape, context, candidates, keepUnresolved);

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

            // Try to recover an unresolved ID only when it points to a source skinned mesh renderer.
            bool CanFollow(string sourceId, string id, string shape) =>
                !string.IsNullOrEmpty(shape) && id != null &&
                (!IsUnresolved(id) || AvatarIds.Resolve(source.transform, sourceId)?.GetComponent<SkinnedMeshRenderer>());

            if (options.expressions != null)
            {
                var groups = new Dictionary<(string preset, string rendererId, string shape),
                    (ExpressionBinding first, List<(string shape, float weight)> sources)>();
                options.expressions.RemoveAll(e =>
                {
                    if (e == null) return false;
                    string originalShape = e.blendShape;
                    string sourceId = e.rendererId;
                    e.rendererId = Map(sourceId);
                    if (!CanFollow(sourceId, e.rendererId, originalShape)) return false;
                    if (!FollowShape(sourceId, ref e.rendererId, ref e.blendShape, $"表情「{e.preset}」"))
                        return !IsUnresolved(e.rendererId);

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
                    e.rendererId = Map(sourceId);
                    if (!CanFollow(sourceId, e.rendererId, originalShape)) return false;
                    if (!FollowShape(sourceId, ref e.rendererId, ref e.blendShape, "ベイク設定"))
                        return !IsUnresolved(e.rendererId);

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
            foreach (var e in options.expressionMaterials ?? new List<ExpressionMaterialBinding>()) if (e != null) e.rendererId = Map(e.rendererId);
            foreach (var e in options.manualMaterialMergeGroups ?? new List<ManualMaterialMergeGroup>()) if (e != null) e.rendererId = Map(e.rendererId);
            foreach (var e in options.materialMergeAutoExclusions ?? new List<MaterialMergeAutoExclusion>()) if (e != null) e.rendererId = Map(e.rendererId);
            foreach (var e in options.manualSprings ?? new List<ManualSpringBinding>())
                if (e != null) { e.rootId = Map(e.rootId); if (e.colliderIds != null) e.colliderIds = e.colliderIds.Select(Map).ToList(); }
            foreach (var e in options.springCollisions ?? new List<SpringCollisionBinding>())
                if (e != null) { e.rootId = Map(e.rootId); if (e.colliderIds != null) e.colliderIds = e.colliderIds.Select(Map).ToList(); }
            int unresolved = ExportReferences(options).Where(IsUnresolved).Distinct().Count();
            report?.Add(unresolved > 0 || ambiguous > 0 ? Severity.Warning : Severity.Info, "NDMF_REFERENCES_REMAPPED", "",
                $"Modular Avatarの自動確定に合わせて設定の参照先を {changed} 件付け替えました（一意に特定できない参照 {unresolved} 件）。" +
                $"NDMFでBlendShapeが別Rendererへ移った割当 {moved} 件と、名前が変わった割当 {renamed} 件を追従しました。" +
                $"重複する割当 {merged} 件を統合し、候補を一意に特定できない割当 {ambiguous} 件と、削除されたBlendShapeの割当 {removed} 件を外しました。");
            return changed;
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
