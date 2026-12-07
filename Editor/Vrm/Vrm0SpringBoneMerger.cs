using System;
using System.Collections.Generic;
using System.Linq;
using AvatarTransmute.ThirdParty.Newtonsoft.Json.Linq;

namespace AvatarTransmute
{
    /// <summary>
    /// VRM 0.x専用。複数のsecondaryAnimation.boneGroupsを、VRM 0.xが持つ
    /// 「1 SpringBone = 複数RootBones」の形へまとめる。
    /// TransformやSkin Boneは削除せず、SpringBoneコンポーネント数だけを減らす。
    /// </summary>
    internal static class Vrm0SpringBoneMerger
    {
        internal sealed class Summary
        {
            public int inputGroups;
            public int outputGroups;
            public int mergedRootCount;
            public int mergeClusters;
            public int blockedByColliderOrCenter;
            public int blockedByPhysics;
        }

        private sealed class Entry
        {
            public JObject source;
            public string comment;
            public int center;
            public int[] colliders;
            public int[] roots;
            public double stiffness;
            public double gravityPower;
            public double drag;
            public double radius;
            public Vec3 gravityDir;
            public double weight;
        }

        private sealed class Cluster
        {
            public readonly List<Entry> entries = new List<Entry>();
            public string hardKey;
        }

        private readonly struct Vec3
        {
            internal readonly double x, y, z;
            internal Vec3(double x, double y, double z) { this.x = x; this.y = y; this.z = z; }
            internal double Length => Math.Sqrt(x * x + y * y + z * z);
            internal Vec3 Normalized
            {
                get
                {
                    var len = Length;
                    return len <= 1e-12 ? new Vec3(0, -1, 0) : new Vec3(x / len, y / len, z / len);
                }
            }
            public static Vec3 operator +(Vec3 a, Vec3 b) => new Vec3(a.x + b.x, a.y + b.y, a.z + b.z);
            public static Vec3 operator *(Vec3 a, double b) => new Vec3(a.x * b, a.y * b, a.z * b);
        }

        internal static Summary Apply(JObject secondaryAnimation, VrmExportOptions options, AvatarReport report)
            => Apply(secondaryAnimation, null, options, report);

        internal static Summary Apply(JObject secondaryAnimation, JArray nodes, VrmExportOptions options, AvatarReport report)
        {
            if (secondaryAnimation == null) throw new ArgumentNullException(nameof(secondaryAnimation));
            if (options == null) throw new ArgumentNullException(nameof(options));
            var groups = secondaryAnimation["boneGroups"] as JArray ?? new JArray();
            var summary = new Summary { inputGroups = groups.Count, outputGroups = groups.Count };
            if (groups.Count == 0)
                return summary;

            if (options.vrm0SpringMergeMode == Vrm0SpringMergeMode.Off)
            {
                StripPrivateMetadata(groups);
                report?.Add(Severity.Info, "VRM0_SPRING_MERGE_OFF", "",
                    $"VRM 0.x SpringBone統合はOFFです。boneGroups {groups.Count}件をそのまま出力します。");
                return summary;
            }

            double threshold = Threshold(options.vrm0SpringMergeMode);
            int maxRoots = Math.Max(2, Math.Min(128, options.vrm0SpringMergeMaxRootsPerGroup));
            var entries = groups.Cast<JObject>().Select(Parse).Where(x => x.roots.Length > 0).ToList();
            var clusters = new List<Cluster>();
            var parents = BuildParents(nodes);

            // 重要度の高い（元Joint数が多い）チェーンを先に核にする。
            // 完全連結方式で、cluster内の「全Entry」と閾値以内の候補だけを追加する。
            // A≈B, B≈C でも AとCが遠い場合は同一化しないため、連鎖的な物理値崩れを避ける。
            foreach (var entry in entries
                .OrderByDescending(x => x.weight)
                .ThenBy(x => x.comment, StringComparer.Ordinal))
            {
                Cluster best = null;
                double bestDistance = double.MaxValue;
                bool sawHardCompatible = false;
                foreach (var cluster in clusters)
                {
                    if (cluster.hardKey != HardKey(entry)) continue;
                    if (HasHierarchyOverlap(entry, cluster.entries, parents)) continue;
                    sawHardCompatible = true;
                    int rootCount = cluster.entries.Sum(x => x.roots.Length) + entry.roots.Length;
                    if (rootCount > maxRoots) continue;
                    double maxDistance = cluster.entries.Max(x => Distance(entry, x));
                    if (maxDistance <= threshold && maxDistance < bestDistance)
                    {
                        best = cluster;
                        bestDistance = maxDistance;
                    }
                }
                if (best == null)
                {
                    if (sawHardCompatible) summary.blockedByPhysics++;
                    else if (clusters.Count > 0) summary.blockedByColliderOrCenter++;
                    best = new Cluster { hardKey = HardKey(entry) };
                    clusters.Add(best);
                }
                best.entries.Add(entry);
            }

            var output = new JArray();
            int serial = 1;
            foreach (var cluster in clusters)
            {
                var merged = Merge(cluster.entries, serial++);
                output.Add(merged);
                if (cluster.entries.Count > 1)
                {
                    summary.mergeClusters++;
                    summary.mergedRootCount += cluster.entries.Sum(x => x.roots.Length);
                }
            }
            secondaryAnimation["boneGroups"] = output;
            summary.outputGroups = output.Count;

            int reduced = summary.inputGroups - summary.outputGroups;
            report?.Add(reduced > 0 ? Severity.Info : Severity.Warning,
                reduced > 0 ? "VRM0_SPRING_MERGED" : "VRM0_SPRING_MERGE_NONE", "",
                reduced > 0
                    ? $"VRM 0.x専用SpringBone統合: boneGroups {summary.inputGroups} → {summary.outputGroups}（{reduced}削減）。Transform/SkinnedMeshボーンは削除せず、互換性のあるRootBonesだけを同じSpringBoneへ束ねました。"
                    : $"VRM 0.x専用SpringBone統合候補はありませんでした（boneGroups {summary.inputGroups}）。Center/Collider/親子Rootの安全条件と物理特性距離で判定しています。物理差または最大Root数で分離 {summary.blockedByPhysics}件、Center/Collider差で分離 {summary.blockedByColliderOrCenter}件。");
            return summary;
        }

        private static double Threshold(Vrm0SpringMergeMode mode)
        {
            switch (mode)
            {
                case Vrm0SpringMergeMode.Conservative: return 0.055;
                case Vrm0SpringMergeMode.Balanced: return 0.145;
                case Vrm0SpringMergeMode.Aggressive: return 0.30;
                default: return -1;
            }
        }

        private static Entry Parse(JObject g)
        {
            var dir = g["gravityDir"] as JObject;
            var colliders = (g["colliderGroups"] as JArray ?? new JArray()).Values<int>().Distinct().OrderBy(x => x).ToArray();
            var roots = (g["bones"] as JArray ?? new JArray()).Values<int>().Distinct().ToArray();
            double joints = Math.Max(1, (double?)g["transmuteJointCount"] ?? roots.Length);
            double influence = Math.Max(0, (double?)g["transmuteInfluence"] ?? 0);
            return new Entry
            {
                source = g,
                comment = (string)g["comment"] ?? "Spring",
                center = (int?)g["center"] ?? -1,
                colliders = colliders,
                roots = roots,
                stiffness = Math.Max(0, (double?)g["stiffiness"] ?? 1),
                gravityPower = Math.Max(0, (double?)g["gravityPower"] ?? 0),
                drag = Clamp01((double?)g["dragForce"] ?? 0.5),
                radius = Math.Max(0, (double?)g["hitRadius"] ?? 0),
                gravityDir = new Vec3((double?)dir?["x"] ?? 0, (double?)dir?["y"] ?? -1, (double?)dir?["z"] ?? 0).Normalized,
                // Skin影響値は桁差が大きいのでlogで弱く効かせ、Joint数を主重みにする。
                weight = joints * (1.0 + Math.Min(2.0, Math.Log10(1.0 + influence)))
            };
        }

        // Collider groups already contain the VRM0 representations, including
        // distinct tangent spheres for converted planes.
        private static string HardKey(Entry e) => e.center + "|" + string.Join(",", e.colliders);

        private static Dictionary<int, int> BuildParents(JArray nodes)
        {
            var parents = new Dictionary<int, int>();
            if (nodes == null) return parents;
            for (int i = 0; i < nodes.Count; i++)
                foreach (int child in (nodes[i]?["children"] as JArray ?? new JArray()).Values<int>())
                    if (!parents.ContainsKey(child)) parents[child] = i;
            return parents;
        }

        private static bool HasHierarchyOverlap(Entry candidate, List<Entry> existing, Dictionary<int, int> parents)
        {
            foreach (int a in candidate.roots)
                foreach (int b in existing.SelectMany(x => x.roots))
                    if (a == b || IsAncestor(a, b, parents) || IsAncestor(b, a, parents)) return true;
            return false;
        }

        private static bool IsAncestor(int ancestor, int node, Dictionary<int, int> parents)
        {
            int guard = 0;
            while (parents != null && parents.TryGetValue(node, out int parent) && guard++ < 4096)
            {
                if (parent == ancestor) return true;
                if (parent == node) break;
                node = parent;
            }
            return false;
        }

        // Avatar Transmute独自の正規化物理距離。
        // VRM0では1 boneGroup内の全RootBonesが同一設定を共有するため、差が大きい組は統合しない。
        private static double Distance(Entry a, Entry b)
        {
            double stiffness = Relative(a.stiffness, b.stiffness, 0.5);
            double gravity = Relative(a.gravityPower, b.gravityPower, 0.05);
            double drag = Math.Abs(a.drag - b.drag);
            double radius = Relative(a.radius, b.radius, 0.005);
            double direction = (a.gravityPower < 1e-5 && b.gravityPower < 1e-5)
                ? 0
                : GravityAngle01(a.gravityDir, b.gravityDir);
            return stiffness * 0.28 + gravity * 0.22 + drag * 0.24 + radius * 0.16 + direction * 0.10;
        }

        private static double Relative(double a, double b, double floor)
        {
            double scale = Math.Max(floor, Math.Max(Math.Abs(a), Math.Abs(b)));
            return Math.Min(1.0, Math.Abs(a - b) / scale);
        }

        private static double GravityAngle01(Vec3 a, Vec3 b)
        {
            a = a.Normalized; b = b.Normalized;
            double dot = Math.Max(-1, Math.Min(1, a.x * b.x + a.y * b.y + a.z * b.z));
            // 90度差で最大扱い。逆方向を同じSpringBoneへまとめない。
            return Math.Min(1.0, Math.Acos(dot) / (Math.PI * 0.5));
        }

        private static JObject Merge(List<Entry> entries, int serial)
        {
            if (entries.Count == 1)
            {
                var one = (JObject)entries[0].source.DeepClone();
                RemovePrivate(one);
                return one;
            }

            double total = entries.Sum(x => Math.Max(1e-6, x.weight));
            double Weighted(Func<Entry, double> select) => entries.Sum(x => select(x) * Math.Max(1e-6, x.weight)) / total;
            var dirSum = new Vec3(0, 0, 0);
            foreach (var e in entries)
                dirSum += e.gravityDir * (Math.Max(1e-6, e.weight) * Math.Max(0.001, e.gravityPower));
            var dir = dirSum.Normalized;
            var roots = entries.SelectMany(x => x.roots).Distinct().ToArray();
            string[] names = entries.Select(x => x.comment).Where(x => !string.IsNullOrEmpty(x)).Distinct().Take(3).ToArray();
            string comment = $"AvatarTransmute Merge {serial} x{roots.Length}";
            if (names.Length > 0) comment += ": " + string.Join(" | ", names);

            var first = entries[0];
            var merged = new JObject
            {
                ["comment"] = comment,
                ["stiffiness"] = Math.Max(0, Weighted(x => x.stiffness)),
                ["gravityPower"] = Math.Max(0, Weighted(x => x.gravityPower)),
                ["gravityDir"] = new JObject { ["x"] = dir.x, ["y"] = dir.y, ["z"] = dir.z },
                ["dragForce"] = Clamp01(Weighted(x => x.drag)),
                ["hitRadius"] = Math.Max(0, Weighted(x => x.radius)),
                ["bones"] = new JArray(roots),
                ["colliderGroups"] = new JArray(first.colliders)
            };
            // UniVRM's absent int field defaults to node 0. Explicit -1 means no center.
            merged["center"] = first.center;
            return merged;
        }

        private static double Clamp01(double v) => Math.Max(0, Math.Min(1, v));

        private static void StripPrivateMetadata(JArray groups)
        {
            foreach (JObject g in groups) RemovePrivate(g);
        }

        private static void RemovePrivate(JObject g)
        {
            if (g["center"] == null) g["center"] = -1;
            g.Remove("transmuteJointCount");
            g.Remove("transmuteInfluence");
            g.Remove("transmuteExplicitJoints");
            g.Remove("transmuteSafeSubtree");
            g.Remove("transmuteJointData");
        }
    }
}
