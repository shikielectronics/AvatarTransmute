using System;
using System.Linq;
using UnityEngine;
using AvatarTransmute.ThirdParty.UnityMeshSimplifier;
using SHIKI.AvatarOptimization;
namespace AvatarTransmute
{
    internal static class ClusterMeshReducer
    {
        internal static long Count(Mesh mesh)
        {
            long count = 0;
            for (int i = 0; i < mesh.subMeshCount; i++) count += (long)mesh.GetIndexCount(i) / 3;
            return count;
        }
        // Shapeの多い顔メッシュへ多く配分する。指定値は要求値で、達成後の実数も必ず検証する。
        internal static int[] Allocate(long[] counts, bool[] expressions, int target)
        {
            if (counts.Sum() <= target) return counts.Select(x => checked((int)x)).ToArray();
            long protectedCount = counts.Where((n, i) => expressions[i]).Sum();
            long reducible = counts.Where((n, i) => !expressions[i]).Sum();
            long remaining = Math.Max(0, target - protectedCount);
            // 保護メッシュは予算不足でも削らない。最終検査で超過を知らせる。
            return counts.Select((n, i) => expressions[i] ? checked((int)n) :
                Math.Max(n == 0 ? 0 : 1, (int)Math.Floor(n * Math.Min(1, reducible == 0 ? 1 : (double)remaining / reducible)))).ToArray();
        }
        internal static bool IsProtected(Renderer renderer, MeshRule rule, OptimizationOptions options = null)
        {
            var protection = MeshProtectionPolicy.Resolve(options, rule);
            if (protection == MeshProtection.Keep) return true;
            if (protection == MeshProtection.Reduce) return false;
            return AvatarAnalyzer.MeshOf(renderer).blendShapeCount > 0;
        }
        internal static Mesh Reduce(Mesh source, int target, bool preserveSeams, AvatarReport report, Renderer renderer = null)
        {
            if (Count(source) <= target) return source;
            string rendererName = renderer ? renderer.name : source.name;
            if (!source.isReadable)
            {
                report.Add(Severity.Warning, "CLUSTER_UNREADABLE", rendererName,
                    "The mesh is not readable; cluster reduction was skipped for this renderer.");
                return source;
            }
            if (source.GetBonesPerVertex().Any(x => x > 4))
            {
                report.Add(Severity.Warning, "CLUSTER_UNSUPPORTED_WEIGHTS", rendererName,
                    "A vertex has more than four bone weights; cluster reduction was skipped for this renderer.");
                return source;
            }
            if (renderer is SkinnedMeshRenderer skin)
            {
                var bones = skin.bones;
                if (bones == null || bones.Length != source.bindposes.Length || bones.Any(b => !b))
                {
                    report.Add(Severity.Warning, "CLUSTER_INVALID_BONES", rendererName,
                        "Skin bones contain null references or do not match the bind pose palette; cluster reduction was skipped for this renderer.");
                    return source;
                }
            }
            Mesh best = null;
            try
            {
                // 常に入力から再計算して累積した変形を避ける。
                float quality = Mathf.Clamp01((float)target / Count(source));
                for (int attempt = 0; attempt < 5; attempt++)
                {
                    var config = SimplificationOptions.Default;
                    config.PreserveBorderEdges = preserveSeams;
                    config.PreserveUVSeamEdges = preserveSeams;
                    config.PreserveUVFoldoverEdges = preserveSeams;
                    var reducer = new MeshSimplifier { SimplificationOptions = config };
                    reducer.Initialize(source); reducer.SimplifyMesh(quality);
                    var candidate = reducer.ToMesh();
                    long count = Count(candidate);
                    string reason;
                    bool compatible = DecimateMeshReducer.Compatible(source, candidate, out reason);
                    if (count > 0 && count < Count(source) && compatible && (best == null || count < Count(best)))
                    { if (best) UnityEngine.Object.DestroyImmediate(best); best = candidate; }
                    else UnityEngine.Object.DestroyImmediate(candidate);
                    if (best && Count(best) <= target) break;
                    if (best) break; // Keep an accepted partial result; do not force stronger reduction.
                    report.Add(Severity.Warning, "CLUSTER_CANDIDATE_REJECTED", source.name,
                        $"候補{count}面、指定{target}面。" + (count >= Count(source) ? "辺収縮で削減できません。" : reason));
                    if (count >= Count(source)) break;
                    quality = (quality + 1f) * 0.5f;
                }
                if (!best)
                {
                    report.Add(Severity.Warning, "CLUSTER_MESH_KEPT", source.name, "属性と面を保持できる削減結果がなく、元メッシュを保持しました。");
                    return source;
                }
                best.name = source.name + "_Cluster";
                best.RecalculateBounds();
                if (source.blendShapeCount != best.blendShapeCount)
                    throw new InvalidOperationException("BlendShapeの数が変化したため停止しました。");
                report.Add(Severity.Warning, "CLUSTER_MESH_REDUCED", source.name,
                    $"三角形 {Count(source)} → {Count(best)}（配分{target}）。UV・スキン・表情を含めて再構成しました。顔・関節・表情の見た目を確認してください。");
                var output = best; best = null; return output;
            }
            finally { if (best) UnityEngine.Object.DestroyImmediate(best); }
        }
    }
}
