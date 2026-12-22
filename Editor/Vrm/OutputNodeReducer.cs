using System;
using System.Collections.Generic;
using System.Linq;
using AvatarTransmute.ThirdParty.Newtonsoft.Json.Linq;

namespace AvatarTransmute
{
    internal static class OutputNodeReducer
    {
        internal static void Apply(GlbBuilder glb, AvatarReport report) => Apply(glb, report, out _);

        internal static void Apply(GlbBuilder glb, AvatarReport report, out int[] oldToNew)
        {
            var nodes = glb.Nodes;
            int before = nodes.Count;
            oldToNew = new int[before];
            for (int i = 0; i < before; i++) oldToNew[i] = i;
            // Unknown node extensions may hold indices or depend on hierarchy semantics.
            if (nodes.Any(n => n["extensions"] != null) ||
                (glb.Json["extensions"] as JObject)?.Properties().Any(p => p.Name != "VRMC_vrm" && p.Name != "VRMC_springBone") == true)
            {
                report.Add(Severity.Warning, "NODE_REDUCTION_SKIPPED", "", "未対応の拡張を保護するためノード削減を省略しました。");
                return;
            }
            var parents = new Dictionary<int, int>();
            var essential = new HashSet<int>();
            var scenes = glb.Json["scenes"] as JArray ?? new JArray();
            foreach (var scene in scenes)
                essential.UnionWith((scene["nodes"] as JArray ?? new JArray()).Values<int>());
            for (int i = 0; i < before; i++)
            {
                if (nodes[i]["mesh"] != null || nodes[i]["camera"] != null || nodes[i]["skin"] != null) essential.Add(i);
                foreach (int c in (nodes[i]["children"] as JArray ?? new JArray()).Values<int>())
                {
                    if (c < 0 || c >= before || parents.ContainsKey(c)) throw new InvalidOperationException("不正なノード階層です。");
                    parents[c] = i;
                }
            }
            foreach (var skin in glb.Skins)
            {
                essential.UnionWith(((JArray)skin["joints"]).Values<int>());
                if (skin["skeleton"] != null) essential.Add((int)skin["skeleton"]);
            }
            References(glb.Json["extensions"], p => essential.Add((int)p.Value));
            References(glb.Json["animations"], p => essential.Add((int)p.Value));
            // VRM0 derives tails and branches from children: preserve the complete spring subtree.
            var springs = glb.Json["extensions"]?["VRMC_springBone"]?["springs"] as JArray ?? new JArray();
            var pending = new Stack<int>(springs.SelectMany(s => (s["joints"] as JArray ?? new JArray()).Select(j => (int)j["node"])));
            var visited = new HashSet<int>();
            while (pending.Count > 0)
            {
                int i = pending.Pop();
                if (i < 0 || i >= before) throw new InvalidOperationException("揺れもののノード参照が不正です。");
                if (!visited.Add(i)) continue;
                essential.Add(i);
                foreach (int c in (nodes[i]["children"] as JArray ?? new JArray()).Values<int>()) pending.Push(c);
            }
            var keep = new HashSet<int>(essential);
            foreach (int id in essential)
            {
                if (id < 0 || id >= before) throw new InvalidOperationException("ノード参照が範囲外です。");
                var chain = new HashSet<int>(); int n = id;
                while (parents.TryGetValue(n, out n))
                {
                    if (!chain.Add(n)) throw new InvalidOperationException("ノード階層に循環があります。");
                    keep.Add(n);
                }
            }
            int unused = before - keep.Count;
            int helpers = keep.RemoveWhere(i => !essential.Contains(i) && Identity((JObject)nodes[i]));
            var ids = keep.OrderBy(i => i).ToArray();
            var map = ids.Select((id, index) => new { id, index }).ToDictionary(x => x.id, x => x.index);
            for (int i = 0; i < before; i++)
                oldToNew[i] = map.TryGetValue(i, out int newIndex) ? newIndex : -1;
            var newNodes = ids.Select(i => (JObject)nodes[i].DeepClone()).ToArray();
            foreach (var n in newNodes) n.Remove("children");
            foreach (int id in ids)
            {
                var children = new JArray();
                var stack = new Stack<int>((nodes[id]["children"] as JArray ?? new JArray()).Values<int>().Reverse());
                while (stack.Count > 0)
                {
                    int child = stack.Pop();
                    if (keep.Contains(child)) children.Add(map[child]);
                    else
                    {
                        foreach (int c in (nodes[child]["children"] as JArray ?? new JArray()).Values<int>().Reverse()) stack.Push(c);
                    }
                }
                if (children.Count > 0) newNodes[map[id]]["children"] = children;
            }
            References(glb.Json["extensions"], p => p.Value = map[(int)p.Value]);
            References(glb.Json["animations"], p => p.Value = map[(int)p.Value]);
            foreach (JObject skin in glb.Skins)
            {
                skin["joints"] = new JArray(((JArray)skin["joints"]).Values<int>().Select(i => map[i]));
                if (skin["skeleton"] != null) skin["skeleton"] = map[(int)skin["skeleton"]];
            }
            foreach (var scene in scenes)
                if (scene["nodes"] is JArray roots) scene["nodes"] = new JArray(roots.Values<int>().Select(i => map[i]));
            nodes.RemoveAll(); foreach (var n in newNodes) nodes.Add(n);
            report.Add(Severity.Info, "OUTPUT_NODE_REDUCTION", "", $"ノード {before} → {nodes.Count}（未使用 {unused} / 変換を持たない中間ノード {helpers} を削除）。Skin・Humanoid・表情・揺れもの・Colliderの参照を保持しました。");
            if (nodes.Count > 1000)
                report.Add(Severity.Warning, "OUTPUT_NODE_REDUCTION_REMAINS", "", $"安全な削減後も {nodes.Count} ノードです。1,000ノード制限のある出力先では、不要な衣装の除外やボーン統合の追加調整が必要です。使用中の骨は自動で間引きません。");
        }
        private static bool Identity(JObject n)
        {
            if (n.Properties().Any(p => !new[] { "name", "children", "translation", "rotation", "scale", "matrix" }.Contains(p.Name))) return false;
            bool Equal(string key, params double[] expected)
            {
                if (n[key] == null) return true;
                var a = n[key] as JArray;
                return a != null && a.Count == expected.Length && a.Select((v, i) => (double)v == expected[i]).All(x => x);
            }
            return Equal("translation", 0, 0, 0) && (Equal("rotation", 0, 0, 0, 1) || Equal("rotation", 0, 0, 0, -1)) &&
                Equal("scale", 1, 1, 1) && Equal("matrix", 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1);
        }
        private static void References(JToken token, Action<JProperty> action)
        {
            if (token is JObject obj)
                foreach (var p in obj.Properties().ToArray())
                    if ((p.Name == "node" || p.Name == "center") && p.Value.Type == JTokenType.Integer) action(p);
                    else References(p.Value, action);
            else if (token is JArray array) foreach (var child in array) References(child, action);
        }
    }
}
