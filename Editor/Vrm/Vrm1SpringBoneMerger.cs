using System;
using System.Collections.Generic;
using System.Linq;
using AvatarTransmute.ThirdParty.Newtonsoft.Json.Linq;

namespace AvatarTransmute
{
    /// <summary>
    /// VRM 1.0専用SpringChain統合。
    /// VRM 1.0は1 springに複数の独立Rootを持てないため、独立チェーンを無理に束ねず、
    /// 親子方向に連続する互換SpringChainだけを1本へstitchする。
    /// Jointごとの物理値は平均化せず、そのまま保持する。
    /// </summary>
    internal static class Vrm1SpringBoneMerger
    {
        internal sealed class Summary
        {
            public int inputSprings;
            public int outputSprings;
            public int stitchedSprings;
            public int duplicateSpringsRemoved;
            public int blockedByTopology;
            public int blockedBySpringSettings;
            public int blockedByJointLimit;
        }

        private sealed class Candidate
        {
            public int a;
            public int b;
            public int hopCount;
            public bool dropSyntheticTail;
            public bool exactOverlap;
            public int score;
        }

        internal static Summary Apply(JObject extension, JArray nodes, VrmExportOptions options, AvatarReport report)
        {
            if (extension == null) throw new ArgumentNullException(nameof(extension));
            if (options == null) throw new ArgumentNullException(nameof(options));
            var springs = extension["springs"] as JArray ?? new JArray();
            var summary = new Summary { inputSprings = springs.Count, outputSprings = springs.Count };
            if (springs.Count == 0) return summary;

            if (options.vrm1SpringMergeMode == Vrm1SpringMergeMode.Off)
            {
                StripPrivateMetadata(springs);
                report?.Add(Severity.Info, "VRM1_SPRING_MERGE_OFF", "",
                    $"VRM 1.0 SpringChain統合はOFFです。springs {springs.Count}件をそのまま出力します。");
                return summary;
            }

            var parents = BuildParents(nodes);
            RemoveExactDuplicates(springs, summary);
            int maxJoints = Math.Max(2, Math.Min(256, options.vrm1SpringMergeMaxJointsPerSpring));

            // 1回の統合ごとに候補を作り直す。前段の統合で末端/祖先関係が変わるため。
            while (true)
            {
                var candidates = BuildCandidates(springs, extension, nodes, parents, options.vrm1SpringMergeMode, maxJoints, summary);
                if (candidates.Count == 0) break;
                var best = candidates
                    .OrderBy(c => c.score)
                    .ThenBy(c => c.a)
                    .ThenBy(c => c.b)
                    .First();
                Stitch(springs, best, nodes);
                summary.stitchedSprings++;
            }

            StripPrivateMetadata(springs);
            var colliders = extension["colliders"] as JArray ?? new JArray();
            var groups = extension["colliderGroups"] as JArray ?? new JArray();
            if (groups.Count > 0) ClusterOutputPolicy.CompactColliders(springs, colliders, groups);
            summary.outputSprings = springs.Count;

            int reduced = summary.inputSprings - summary.outputSprings;
            report?.Add(reduced > 0 ? Severity.Info : Severity.Warning,
                reduced > 0 ? "VRM1_SPRING_MERGED" : "VRM1_SPRING_MERGE_NONE", "",
                reduced > 0
                    ? $"VRM 1.0 SpringChain統合: springs {summary.inputSprings} → {summary.outputSprings}（{reduced}削減）。Jointごとの物理値は平均化せず、祖先方向に連続する互換チェーンだけを結合しました。"
                    : $"VRM 1.0で安全に結合できる連続SpringChainはありませんでした（springs {summary.inputSprings}）。VRM 1.0は独立Rootや分岐を1 springへ束ねられないため、トポロジ不一致 {summary.blockedByTopology}件、Center/Collider差 {summary.blockedBySpringSettings}件、最大Joint数 {summary.blockedByJointLimit}件を分離しました。");
            return summary;
        }

        private static List<Candidate> BuildCandidates(JArray springs, JObject extension, JArray nodes,
            Dictionary<int, int> parents, Vrm1SpringMergeMode mode, int maxJoints, Summary summary)
        {
            var result = new List<Candidate>();
            for (int i = 0; i < springs.Count; i++)
            {
                var a = springs[i] as JObject;
                if (a == null) continue;
                var aj = a["joints"] as JArray ?? new JArray();
                if (aj.Count < 2) continue;
                for (int j = 0; j < springs.Count; j++)
                {
                    if (i == j) continue;
                    var b = springs[j] as JObject;
                    if (b == null) continue;
                    var bj = b["joints"] as JArray ?? new JArray();
                    if (bj.Count < 2) continue;

                    if (!SameSpringLevelSettings(a, b, extension))
                    {
                        summary.blockedBySpringSettings++;
                        continue;
                    }

                    int bHead = NodeOf(bj[0]);
                    int aLast = NodeOf(aj[aj.Count - 1]);
                    int aAnchor = aLast;
                    bool synthetic = IsSyntheticTail(aLast, nodes);
                    if (synthetic && aj.Count >= 2) aAnchor = NodeOf(aj[aj.Count - 2]);
                    bool overlap = aAnchor == bHead;
                    int hops = overlap ? 0 : AncestorDistance(aAnchor, bHead, parents);
                    if (hops < 0)
                    {
                        summary.blockedByTopology++;
                        continue;
                    }

                    if (!AllowedTopology(mode, synthetic, overlap, hops, aAnchor, springs, i, j, parents))
                    {
                        summary.blockedByTopology++;
                        continue;
                    }

                    int combined = aj.Count + bj.Count - (synthetic ? 1 : 0) - (overlap ? 1 : 0);
                    if (combined > maxJoints)
                    {
                        summary.blockedByJointLimit++;
                        continue;
                    }

                    // 結合後に同一Nodeが二重登録されないことを確認。
                    var nodesInA = aj.Cast<JObject>().Take(aj.Count - (synthetic ? 1 : 0)).Select(NodeOf).ToList();
                    var nodesInB = bj.Cast<JObject>().Skip(overlap ? 1 : 0).Select(NodeOf).ToList();
                    if (nodesInA.Concat(nodesInB).GroupBy(x => x).Any(g => g.Count() > 1))
                    {
                        summary.blockedByTopology++;
                        continue;
                    }

                    int score = (synthetic ? -1000 : 0) + (overlap ? -200 : 0) + hops * 20 + combined;
                    result.Add(new Candidate { a = i, b = j, hopCount = hops, dropSyntheticTail = synthetic, exactOverlap = overlap, score = score });
                }
            }
            return result;
        }

        private static bool AllowedTopology(Vrm1SpringMergeMode mode, bool synthetic, bool overlap, int hops,
            int anchor, JArray springs, int aIndex, int bIndex, Dictionary<int, int> parents)
        {
            if (mode == Vrm1SpringMergeMode.Conservative)
                return synthetic || overlap;

            int maxHops = mode == Vrm1SpringMergeMode.Balanced ? 2 : 8;
            if (hops > maxHops) return false;

            // 標準では分岐先を恣意的に1本だけ親チェーンへ取り込まない。
            if (mode == Vrm1SpringMergeMode.Balanced && !synthetic && !overlap)
            {
                int descendants = 0;
                for (int i = 0; i < springs.Count; i++)
                {
                    if (i == aIndex) continue;
                    var s = springs[i] as JObject;
                    var joints = s?["joints"] as JArray;
                    if (joints == null || joints.Count == 0) continue;
                    int head = NodeOf(joints[0]);
                    if (head == anchor || AncestorDistance(anchor, head, parents) >= 0)
                        descendants++;
                }
                if (descendants > 1) return false;
            }
            return true;
        }

        private static void Stitch(JArray springs, Candidate candidate, JArray nodes)
        {
            var a = (JObject)springs[candidate.a];
            var b = (JObject)springs[candidate.b];
            var aj = (JArray)a["joints"];
            var bj = (JArray)b["joints"];
            var merged = new JArray();
            int aCount = aj.Count - (candidate.dropSyntheticTail ? 1 : 0);
            // VRM 1.0 stores dynamics on each joint. Clone the full joint objects so merging
            // never averages stiffness, drag, gravity, or other per-joint runtime values.
            for (int i = 0; i < aCount; i++) merged.Add(aj[i].DeepClone());
            int startB = candidate.exactOverlap ? 1 : 0;
            if (candidate.exactOverlap && merged.Count > 0 && bj.Count > 0)
            {
                // A末端は元々Tailなので、その物理値は評価されていない。結合後はHeadになるため、
                // もともとHeadとして評価されていたB先頭のJoint設定で置き換えて挙動を保持する。
                merged[merged.Count - 1] = bj[0].DeepClone();
            }
            for (int i = startB; i < bj.Count; i++) merged.Add(bj[i].DeepClone());
            a["joints"] = merged;
            a["name"] = MergeName((string)a["name"], (string)b["name"]);
            // a/bは同じSpring-level設定なのでa側を保持。
            springs.RemoveAt(candidate.b);
        }

        private static string MergeName(string a, string b)
        {
            a = string.IsNullOrWhiteSpace(a) ? "Spring" : a;
            b = string.IsNullOrWhiteSpace(b) ? "Spring" : b;
            string value = a == b ? a : a + "+" + b;
            return value.Length <= 120 ? value : value.Substring(0, 117) + "...";
        }

        private static bool SameSpringLevelSettings(JObject a, JObject b, JObject extension)
        {
            if (((int?)a["center"] ?? -1) != ((int?)b["center"] ?? -1)) return false;
            return ColliderSignature(a, extension) == ColliderSignature(b, extension);
        }

        private static string ColliderSignature(JObject spring, JObject extension)
        {
            // Collider indices identify both the base shape and any nested extension.
            var groups = extension["colliderGroups"] as JArray ?? new JArray();
            var ids = new SortedSet<int>();
            foreach (int g in (spring["colliderGroups"] as JArray ?? new JArray()).Values<int>())
            {
                if (g < 0 || g >= groups.Count) continue;
                foreach (int c in (groups[g]?["colliders"] as JArray ?? new JArray()).Values<int>()) ids.Add(c);
            }
            return string.Join(",", ids);
        }

        private static void RemoveExactDuplicates(JArray springs, Summary summary)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = springs.Count - 1; i >= 0; i--)
            {
                var s = springs[i] as JObject;
                if (s == null) continue;
                var copy = (JObject)s.DeepClone();
                copy.Remove("name");
                RemovePrivateSpringMetadata(copy);
                string key = copy.ToString(AvatarTransmute.ThirdParty.Newtonsoft.Json.Formatting.None);
                if (seen.Add(key)) continue;
                springs.RemoveAt(i);
                summary.duplicateSpringsRemoved++;
            }
        }

        private static Dictionary<int, int> BuildParents(JArray nodes)
        {
            var result = new Dictionary<int, int>();
            if (nodes == null) return result;
            for (int i = 0; i < nodes.Count; i++)
                foreach (int child in (nodes[i]?["children"] as JArray ?? new JArray()).Values<int>())
                    if (!result.ContainsKey(child)) result[child] = i;
            return result;
        }

        private static int AncestorDistance(int ancestor, int node, Dictionary<int, int> parents)
        {
            if (ancestor == node) return 0;
            int hops = 0, guard = 0;
            while (parents.TryGetValue(node, out int parent) && guard++ < 4096)
            {
                hops++;
                if (parent == ancestor) return hops;
                if (parent == node) break;
                node = parent;
            }
            return -1;
        }

        private static bool IsSyntheticTail(int node, JArray nodes)
        {
            if (nodes == null || node < 0 || node >= nodes.Count) return false;
            string name = (string)nodes[node]?["name"] ?? "";
            return name.EndsWith("_TransmuteNestedEnd", StringComparison.Ordinal) ||
                   name.EndsWith("_TransmuteEnd", StringComparison.Ordinal);
        }

        private static int NodeOf(JToken joint) => (int?)joint?["node"] ?? -1;

        private static void StripPrivateMetadata(JArray springs)
        {
            foreach (var s in springs.OfType<JObject>()) RemovePrivateSpringMetadata(s);
        }

        private static void RemovePrivateSpringMetadata(JObject spring)
        {
            spring.Remove("transmuteManual");
            spring.Remove("transmuteProtected");
            spring.Remove("transmuteInfluence");
            spring.Remove("transmuteSourceIndex");
        }
    }
}
