using System;
using System.Collections.Generic;
using System.Linq;
using AvatarTransmute.ThirdParty.Newtonsoft.Json.Linq;

namespace AvatarTransmute
{
    /// <summary>
    /// VRM 1.0 の明示 Joint 列を VRM 0.x の RootBones 方式へ変換する。
    ///
    /// VRM 0.x は RootBone 以下を再帰的に Spring 対象へするため、VRC PhysBone/VRM1 の
    /// Ignore や入れ子 Spring を完全には表現できない。Beta 18.4 では「明示 Joint 集合と
    /// subtree が完全一致しなければ Spring 自体を捨てる」実装だったため、衣装・補助 Transform
    /// が子にある一般的なアバターで boneGroups が 0 になることがあった。
    ///
    /// Beta 18.4.2 では次の優先順位に変更する。
    ///  1. 入れ子 Spring の二重駆動だけは避ける（深い Spring を優先し、親側を必要なら切り下げる）。
    ///  2. Ignore/補助 Transform など「VRM0では表現不能な追加子孫」は警告付きで Root subtree に含める。
    ///  3. 2 Joint 以上ある有効 Spring を、追加子孫があるという理由だけでは削除しない。
    ///
    /// これにより VRM0 の制約内で「揺れ物が全部消える」ことを防ぎつつ、二重 Spring は防止する。
    /// </summary>
    internal static class Vrm0SpringTopologyConverter
    {
        internal sealed class SkippedSpring
        {
            public int sourceRoot;
            public int[] joints;
        }

        internal sealed class ShiftedSpring
        {
            public int sourceRoot;
            public int[] joints;
            public int shiftedRoot;
            public int[] droppedJoints;
        }

        internal sealed class Result
        {
            public int inputSprings;
            public int outputSprings;
            public int shiftedRoots;
            public int skippedOverlap;
            public int approximatedSubtrees;
            // Structured records of legitimate VRM0 exclusions so the final import check can
            // exempt only the matching Spring / node records instead of the whole report.
            public readonly List<SkippedSpring> skippedSprings = new List<SkippedSpring>();
            public readonly List<ShiftedSpring> shiftedSprings = new List<ShiftedSpring>();
        }

        private sealed class Work
        {
            public bool nestedParent;
            public int order;
            public JObject source;
            public int[] explicitJoints;
            public HashSet<int> explicitSet;
            public List<Choice> choices = new List<Choice>();
            public double influence;
            public string comment;
        }

        private sealed class Choice
        {
            public int startIndex;
            public int root;
            public HashSet<int> subtree;
            public int extraCount;
            public int depth;
        }

        internal static Result Apply(JArray boneGroups, JArray nodes, AvatarReport report, bool preserveNestedRoots = true)
        {
            if (boneGroups == null) throw new ArgumentNullException(nameof(boneGroups));
            if (nodes == null) throw new ArgumentNullException(nameof(nodes));

            var result = new Result { inputSprings = boneGroups.Count };
            var children = BuildChildren(nodes);
            var parents = BuildParents(nodes);
            var work = new List<Work>();

            int order = 0;
            foreach (JObject group in boneGroups.Cast<JObject>())
            {
                var explicitJoints = (group["transmuteExplicitJoints"] as JArray ?? new JArray())
                    .Values<int>().Where(i => i >= 0 && i < nodes.Count).Distinct().ToArray();
                if (explicitJoints.Length < 2)
                {
                    report?.Add(Severity.Warning, "VRM0_SPRING_TOO_SHORT", (string)group["comment"] ?? "",
                        "VRM 0.x SpringBoneへ変換できるJointが2個未満のため、このSpringだけを省略しました。");
                    order++;
                    continue;
                }

                var w = new Work
                {
                    nestedParent = preserveNestedRoots && ((string)nodes[explicitJoints[explicitJoints.Length - 1]]["name"] ?? "")
                        .EndsWith("_TransmuteNestedEnd", StringComparison.Ordinal),
                    order = order++,
                    source = group,
                    explicitJoints = explicitJoints,
                    explicitSet = new HashSet<int>(explicitJoints),
                    influence = Math.Max(0, (double?)group["transmuteInfluence"] ?? 0d),
                    comment = (string)group["comment"] ?? "Spring"
                };

                // 最後の Joint は VRM1 の tail として使われるため Root 候補にはしない。
                // Root を切り下げても最低2 Jointは残す。
                for (int i = 0; i < explicitJoints.Length - 1; i++)
                {
                    int candidate = explicitJoints[i];
                    var subtree = DescendantsInclusive(candidate, children, nodes.Count);
                    w.choices.Add(new Choice
                    {
                        startIndex = i,
                        root = candidate,
                        subtree = subtree,
                        extraCount = subtree.Count(n => !w.explicitSet.Contains(n)),
                        depth = Depth(candidate, parents)
                    });
                }
                work.Add(w);
            }

            // 仮想Tail付きの親は浅いRootを優先し、根元の駆動を保持する。
            // それ以外の入れ子 Spring は従来どおり深いRootを優先する。
            // 同じ深さなら Joint数・Skin影響が大きいものを優先する。
            var usedNodes = new HashSet<int>();
            var accepted = new List<Tuple<Work, Choice, JObject>>();
            foreach (var w in work
                .OrderByDescending(x => x.nestedParent)
                .ThenBy(x => x.nestedParent && x.choices.Count > 0 ? x.choices[0].depth : 0)
                .ThenByDescending(x => x.choices.Count == 0 ? -1 : x.choices[0].depth)
                .ThenByDescending(x => x.explicitJoints.Length)
                .ThenByDescending(x => x.influence)
                .ThenBy(x => x.order))
            {
                Choice chosen = null;
                // まず元Rootから試す。すでに確保した別Springと重なる場合だけRootを切り下げる。
                foreach (var choice in w.choices.OrderBy(x => x.startIndex))
                {
                    if (!choice.subtree.Any(usedNodes.Contains))
                    {
                        chosen = choice;
                        break;
                    }
                }

                if (chosen == null)
                {
                    result.skippedOverlap++;
                    int sourceRoot = (int?)w.source["bones"]?[0] ?? w.explicitJoints[0];
                    result.skippedSprings.Add(new SkippedSpring
                    {
                        sourceRoot = sourceRoot,
                        joints = (int[])w.explicitJoints.Clone()
                    });
                    report?.Add(Severity.Warning, "VRM0_SPRING_OVERLAP_SKIPPED", w.comment,
                        "VRM0の再帰対象が採用済みSpringと重なります。この独立設定を省略しました。仮想Tailを持つ親チェーンは根元の動きを優先し、配下を親側の係数で近似します。独立した係数・衝突設定は保持できません。");
                    continue;
                }

                if (w.nestedParent)
                    report?.Add(Severity.Warning, "VRM0_NESTED_PARENT_PRESERVED", w.comment,
                        "袖等の根元の揺れを残すため仮想Tailを持つ親Springを優先しました。配下も再帰的に駆動しますが、入れ子の別係数・別コライダーは同等再現できません。");
                var clone = (JObject)w.source.DeepClone();
                clone["bones"] = new JArray(chosen.root);
                clone["transmuteSafeSubtree"] = new JArray(chosen.subtree.OrderBy(x => x));
                clone["transmuteJointCount"] = w.explicitJoints.Length - chosen.startIndex;
                RecalculatePhysicsForRetainedJoints(clone, chosen.startIndex);

                if (chosen.startIndex > 0)
                {
                    result.shiftedRoots++;
                    result.shiftedSprings.Add(new ShiftedSpring
                    {
                        sourceRoot = w.explicitJoints[0],
                        joints = (int[])w.explicitJoints.Clone(),
                        shiftedRoot = chosen.root,
                        droppedJoints = w.explicitJoints.Take(chosen.startIndex).ToArray()
                    });
                    report?.Add(Severity.Warning, "VRM0_SPRING_ROOT_SHIFTED", w.comment,
                        $"別Springとの二重駆動を避けるため、VRM 0.x Spring rootを node {w.explicitJoints[0]} → {chosen.root} へ切り下げました。根元側 {chosen.startIndex} Joint はこのSpringの対象外になります。");
                }

                if (chosen.extraCount > 0)
                {
                    result.approximatedSubtrees++;
                    report?.Add(Severity.Warning, "VRM0_SPRING_EXTRA_DESCENDANTS_INCLUDED", w.comment,
                        $"VRM 0.xはRoot以下を再帰的に揺らす仕様のため、明示Joint以外の子孫Transform {chosen.extraCount}個も同じSpringBoneへ含まれます。VRC PhysBoneのIgnore/枝分かれを完全再現できないための近似です。");
                }

                foreach (int node in chosen.subtree) usedNodes.Add(node);
                accepted.Add(Tuple.Create(w, chosen, clone));
            }

            boneGroups.Clear();
            foreach (var item in accepted.OrderBy(x => x.Item1.order))
                boneGroups.Add(item.Item3);
            result.outputSprings = boneGroups.Count;

            report?.Add(result.outputSprings > 0 || result.inputSprings == 0 ? Severity.Info : Severity.Error,
                result.outputSprings > 0 || result.inputSprings == 0 ? "VRM0_SPRING_TOPOLOGY_CONVERTED" : "VRM0_SPRING_TOPOLOGY_EMPTY", "",
                $"VRM 0.x Spring topology変換: {result.inputSprings} → {result.outputSprings}。root切下げ {result.shiftedRoots}件、入れ子重複で省略 {result.skippedOverlap}件、VRM0仕様上の追加子孫を含む近似 {result.approximatedSubtrees}件。"
            );
            return result;
        }

        private static void RecalculatePhysicsForRetainedJoints(JObject group, int startIndex)
        {
            var data = group["transmuteJointData"] as JArray;
            if (data == null || data.Count <= startIndex) return;
            var retained = data.Cast<JObject>().Take(Math.Max(0, data.Count - 1)).Skip(startIndex).ToArray();
            if (retained.Length == 0) return;

            double Avg(string key, double fallback)
            {
                var values = retained.Where(j => j[key] != null).Select(j => (double)j[key]).ToArray();
                return values.Length == 0 ? fallback : values.Average();
            }

            group["stiffiness"] = Math.Max(0, Avg("stiffness", (double?)group["stiffiness"] ?? 1));
            group["gravityPower"] = Math.Max(0, Avg("gravityPower", (double?)group["gravityPower"] ?? 0));
            group["dragForce"] = Math.Max(0, Math.Min(1, Avg("dragForce", (double?)group["dragForce"] ?? 0.5)));
            group["hitRadius"] = Math.Max(0, Avg("hitRadius", (double?)group["hitRadius"] ?? 0));
            SpringGravityAverage.Apply(group, retained);
        }

        private static Dictionary<int, List<int>> BuildChildren(JArray nodes)
        {
            var map = new Dictionary<int, List<int>>();
            for (int i = 0; i < nodes.Count; i++)
                map[i] = (nodes[i]?["children"] as JArray ?? new JArray()).Values<int>()
                    .Where(x => x >= 0 && x < nodes.Count).Distinct().ToList();
            return map;
        }

        private static Dictionary<int, int> BuildParents(JArray nodes)
        {
            var result = new Dictionary<int, int>();
            for (int i = 0; i < nodes.Count; i++)
                foreach (int child in (nodes[i]?["children"] as JArray ?? new JArray()).Values<int>())
                    if (child >= 0 && child < nodes.Count && !result.ContainsKey(child)) result[child] = i;
            return result;
        }

        private static int Depth(int node, Dictionary<int, int> parents)
        {
            int depth = 0, guard = 0;
            while (parents.TryGetValue(node, out int parent) && guard++ < 4096)
            {
                depth++;
                if (parent == node) break;
                node = parent;
            }
            return depth;
        }

        private static HashSet<int> DescendantsInclusive(int root, Dictionary<int, List<int>> children, int nodeCount)
        {
            var result = new HashSet<int>();
            var stack = new Stack<int>();
            stack.Push(root);
            int guard = 0;
            while (stack.Count > 0 && guard++ < Math.Max(4096, nodeCount * 4))
            {
                int n = stack.Pop();
                if (n < 0 || n >= nodeCount || !result.Add(n)) continue;
                if (!children.TryGetValue(n, out var list)) continue;
                foreach (int c in list) stack.Push(c);
            }
            return result;
        }
    }
}
