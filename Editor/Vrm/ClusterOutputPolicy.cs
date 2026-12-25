using System;
using System.Collections.Generic;
using System.Linq;
using AvatarTransmute.ThirdParty.Newtonsoft.Json.Linq;
using UnityEngine;
namespace AvatarTransmute
{
    internal static class ClusterOutputPolicy
    {
        // Source: cluster ヘルプ「カスタムアバター（VRM）の制限」（2026-12-07 参照）
        private static readonly string[] RequiredVrm1Bones =
        {
            "hips", "spine", "head",
            "leftUpperLeg", "leftLowerLeg", "leftFoot",
            "rightUpperLeg", "rightLowerLeg", "rightFoot",
            "leftUpperArm", "leftLowerArm", "leftHand",
            "rightUpperArm", "rightLowerArm", "rightHand"
        };
        private static readonly string[] RequiredVrm0ExtraBones = { "chest", "neck" };

        internal static int CountConstraints(GameObject root)
        {
            if (!root) return 0;
            return root.GetComponentsInChildren<Component>(true)
                .Count(c => c && NodeConstraintWriter.IsSupportedConstraintTypeName(c.GetType().FullName));
        }

        /// <summary>
        /// Estimates the exported texture pixels for the given per-side cap and reports the
        /// largest source side and the number of unique images. Textures above the cap are
        /// counted at the cap, matching the exporter's downscale.
        /// </summary>
        internal static long MeasureTexturePixels(GameObject root, int maxTextureSize,
            out int sourceMaxSide, out int imageCount)
        {
            sourceMaxSide = 0;
            imageCount = 0;
            if (!root) return 0;
            int cap = Math.Max(1, maxTextureSize);
            long total = 0;
            var materials = new HashSet<Material>();
            var textures = new HashSet<Texture>();
            foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
            {
                if (!renderer || !renderer.enabled || !renderer.gameObject.activeInHierarchy) continue;
                foreach (var material in renderer.sharedMaterials)
                {
                    if (!material || !materials.Add(material)) continue;
                    foreach (string property in material.GetTexturePropertyNames())
                    {
                        var texture = material.GetTexture(property);
                        if (!texture || texture.width <= 0 || texture.height <= 0 || !textures.Add(texture)) continue;
                        sourceMaxSide = Math.Max(sourceMaxSide, Math.Max(texture.width, texture.height));
                        total += (long)Math.Min(texture.width, cap) * Math.Min(texture.height, cap);
                        imageCount++;
                    }
                }
            }
            return total;
        }

        private static void ValidateRequiredBones(JObject json, VrmSpecVersion version, AvatarReport report)
        {
            var missing = new List<string>();
            if (version == VrmSpecVersion.Vrm0)
            {
                var humanBones = json["extensions"]?["VRM"]?["humanoid"]?["humanBones"] as JArray;
                // A missing humanoid section is reported by the exporter's general validation.
                if (humanBones == null) return;
                var present = new HashSet<string>(humanBones
                    .Select(bone => (string)bone?["bone"]).Where(bone => !string.IsNullOrEmpty(bone)));
                foreach (string bone in RequiredVrm1Bones)
                    if (!present.Contains(bone)) missing.Add(bone);
                foreach (string bone in RequiredVrm0ExtraBones)
                    if (!present.Contains(bone)) missing.Add(bone);
            }
            else
            {
                var humanBones = json["extensions"]?["VRMC_vrm"]?["humanoid"]?["humanBones"] as JObject;
                // A missing humanoid section is reported by the exporter's general validation.
                if (humanBones == null) return;
                foreach (string bone in RequiredVrm1Bones)
                    if (humanBones[bone] == null) missing.Add(bone);
            }
            if (missing.Count > 0)
                report.Add(Severity.Error, "CLUSTER_REQUIRED_BONE", "",
                    $"cluster {(version == VrmSpecVersion.Vrm0 ? "VRM 0.x" : "VRM 1.0")} の必須Humanoidボーンがありません: {string.Join(", ", missing)}");
        }

        internal static void ReduceSprings(JArray springs, JArray colliders, JArray groups, AvatarReport report, bool preserveContinuity = false)
        {
            int before = springs.Sum(s => ((JArray)s["joints"]).Count);
            if (before <= ClusterPreset.MaxSpringJoints)
            {
                foreach (JObject spring in springs) RemovePrivateSpringMetadata(spring);
                CompactColliders(springs, colliders, groups, true);
                report.Add(Severity.Info, "CLUSTER_SPRING_BUDGET", "", $"揺れ物Joint {before} → {before} / {ClusterPreset.MaxSpringJoints}");
                return;
            }

            var all = springs.Cast<JObject>().ToList();
            var protectedSprings = all.Where(s => (bool?)s["transmuteProtected"] == true).ToList();
            int protectedCount = protectedSprings.Sum(s => ((JArray)s["joints"]).Count);
            if (protectedCount > ClusterPreset.MaxSpringJoints)
                throw new InvalidOperationException($"衝突用に保護した揺れ物だけで{protectedCount} Joint / {ClusterPreset.MaxSpringJoints}です。保護対象を勝手に間引かず停止しました。保持する衣装や揺れ物の範囲を調整してください。");

            // 実際にSkinnedMeshへ与えるウェイト量を最優先にする。
            // これにより、細かな装飾チェーンを大量に2節ずつ残してコート/髪の主要チェーンを
            // 7→2へ潰す旧方式を避ける。
            var ranked = all.Except(protectedSprings)
                .OrderByDescending(s => (bool?)s["transmuteManual"] == true)
                .ThenByDescending(s => (double?)s["transmuteInfluence"] ?? 0d)
                .ThenByDescending(s => ((JArray)s["joints"]).Count)
                .ToList();

            int available = ClusterPreset.MaxSpringJoints - protectedCount;
            var keptRanked = new List<JObject>();
            var budgetBySpring = new Dictionary<JObject, int>();
            foreach (var spring in protectedSprings)
                budgetBySpring[spring] = ((JArray)spring["joints"]).Count;

            // 重要なチェーンには最低でも全長を表現できる品質床を確保する。
            // 予算不足なら低影響チェーン自体を省略し、残した主要衣装を鉄板化しない。
            foreach (var spring in ranked)
            {
                int count = ((JArray)spring["joints"]).Count;
                int minimum = MinimumJointBudget(count);
                if (minimum <= available)
                {
                    keptRanked.Add(spring);
                    budgetBySpring[spring] = minimum;
                    available -= minimum;
                }
                else
                {
                    double influence = (double?)spring["transmuteInfluence"] ?? 0d;
                    report.Add(Severity.Warning, "CLUSTER_SPRING_OMITTED", (string)spring["name"],
                        $"200 Joint上限のため低優先チェーンの揺れを省略しました（元{count}節 / Skin影響{influence:F2}）。骨とスキンは保持します。");
                }
            }

            // 残余予算は、重要度順に1節ずつフル解像度へ戻す。
            while (available > 0)
            {
                bool changed = false;
                foreach (var spring in keptRanked)
                {
                    int count = ((JArray)spring["joints"]).Count;
                    if (budgetBySpring[spring] >= count) continue;
                    budgetBySpring[spring]++;
                    available--;
                    changed = true;
                    if (available == 0) break;
                }
                if (!changed) break;
            }

            var keep = protectedSprings.Concat(keptRanked).ToList();
            springs.RemoveAll();
            foreach (var spring in keep)
            {
                var old = (JArray)spring["joints"];
                int budget = budgetBySpring[spring];
                if (budget < old.Count)
                {
                    var joints = SampleFullSpan(old, budget);
                    spring["joints"] = joints;
                    report.Add(Severity.Warning, "CLUSTER_SPRING_FULLSPAN_REDUCED", (string)spring["name"],
                        $"揺れの節 {old.Count} → {joints.Count}。根元と末端を必ず残し、全長から均等に節を選択しました。中間ノード自体とスキンは保持されます。");
                }
                RemovePrivateSpringMetadata(spring);
                springs.Add(spring);
            }

            CompactColliders(springs, colliders, groups, true);
            report.Add(Severity.Info, "CLUSTER_SPRING_BUDGET", "",
                $"揺れ物Joint {before} → {springs.Sum(s => ((JArray)s["joints"]).Count)} / {ClusterPreset.MaxSpringJoints}。Skin影響度を優先し、削減チェーンは根元〜末端の全長を保持しました。");
        }

        private static int MinimumJointBudget(int count)
        {
            if (count <= 2) return count;
            if (count <= 4) return 3;
            if (count <= 8) return 4;
            return 5;
        }

        private static JArray SampleFullSpan(JArray old, int budget)
        {
            if (budget >= old.Count) return (JArray)old.DeepClone();
            if (budget <= 1) return new JArray(old[0].DeepClone());
            var selected = new List<int>();
            for (int i = 0; i < budget; i++)
            {
                int index = (int)Math.Round((double)i * (old.Count - 1) / (budget - 1));
                int min = selected.Count == 0 ? 0 : selected[selected.Count - 1] + 1;
                int max = old.Count - (budget - i);
                index = Math.Max(min, Math.Min(max, index));
                selected.Add(index);
            }
            selected[selected.Count - 1] = old.Count - 1;
            return new JArray(selected.Select(i => old[i].DeepClone()));
        }

        private static void RemovePrivateSpringMetadata(JObject spring)
        {
            spring.Remove("transmuteManual");
            spring.Remove("transmuteProtected");
            spring.Remove("transmuteInfluence");
        }
        internal static void CompactColliders(JArray springs, JArray colliders, JArray groups, bool enforceClusterLimit = false)
        {
            // 使用しないグループ・コライダーを除去し、参照インデックスを付け替える。
            var referencedGroups = springs.SelectMany(s => (s["colliderGroups"] as JArray ?? new JArray()).Values<int>());
            // preserveSourceColliders means source components must survive even when VRC global-collision
            // semantics left them outside an individual PhysBone's explicit collider list. Keeping the
            // registry group also makes UniVRM rebuild the collider components on an imported prefab.
            var sourceGroups = Enumerable.Range(0, groups.Count).Where(g =>
                (groups[g]["colliders"] as JArray ?? new JArray()).Values<int>().Any(c =>
                    c >= 0 && c < colliders.Count && (bool?)colliders[c]["transmuteSourceCollider"] == true));
            var groupIds = referencedGroups.Concat(sourceGroups).Distinct().OrderBy(x => x).ToArray();
            var colliderIds = groupIds.SelectMany(g => ((JArray)groups[g]["colliders"]).Values<int>()).Distinct().OrderBy(x => x).ToArray();
            if (enforceClusterLimit && colliderIds.Length > ClusterPreset.MaxColliders)
                throw new InvalidOperationException("使用中のコライダーが500を超えています。衝突設定を勝手に省略せず停止しました。割当を整理してください。");
            var keptColliders = colliderIds;
            var cMap = keptColliders.Select((old, i) => new { old, i }).ToDictionary(x => x.old, x => x.i);
            var newGroups = new JArray(); var gMap = new Dictionary<int, int>();
            foreach (int g in groupIds)
            {
                var ids = ((JArray)groups[g]["colliders"]).Values<int>().Where(cMap.ContainsKey).Select(c => cMap[c]).ToArray();
                if (ids.Length == 0) continue;
                gMap[g] = newGroups.Count;
                newGroups.Add(new JObject { ["name"] = (string)groups[g]["name"], ["colliders"] = new JArray(ids) });
            }
            foreach (JObject s in springs)
            {
                var ids = (s["colliderGroups"] as JArray ?? new JArray()).Values<int>().Where(gMap.ContainsKey).Select(g => gMap[g]).ToArray();
                if (ids.Length == 0) s.Remove("colliderGroups"); else s["colliderGroups"] = new JArray(ids);
            }
            // The extended shape is part of the collider object. Keep it paired with
            // its base fallback while remapping the group's collider indices.
            var newColliders = keptColliders.Select(i => colliders[i].DeepClone()).ToArray();
            colliders.RemoveAll(); foreach (var c in newColliders) colliders.Add(c);
            groups.RemoveAll(); foreach (var g in newGroups) groups.Add(g.DeepClone());

        }
        internal static void PrepareNodes(GlbBuilder glb, AvatarReport report)
        {
            var keep = new HashSet<int> { 0 }; var parents = new Dictionary<int, int>();
            for (int i = 0; i < glb.Nodes.Count; i++)
            {
                if (glb.Nodes[i]["mesh"] != null) keep.Add(i);
                foreach (int child in (glb.Nodes[i]["children"] as JArray ?? new JArray()).Values<int>()) parents[child] = i;
            }
            foreach (var s in glb.Skins)
            {
                keep.UnionWith(((JArray)s["joints"]).Values<int>());
                if (s["skeleton"] != null) keep.Add((int)s["skeleton"]);
            }
            VisitNodeReferences(glb.Json["extensions"], p => keep.Add((int)p.Value));
            foreach (int id in keep.ToArray())
            {
                int n = id;
                while (parents.TryGetValue(n, out n)) { if (!keep.Add(n)) break; }
            }
            var ids = keep.OrderBy(x => x).ToArray();
            var map = ids.Select((old, i) => new { old, i }).ToDictionary(x => x.old, x => x.i);
            var nodes = ids.Select(i => (JObject)glb.Nodes[i].DeepClone()).ToArray();
            foreach (var n in nodes)
            {
                if (n["children"] == null) continue;
                var children = ((JArray)n["children"]).Values<int>().Where(map.ContainsKey).Select(i => map[i]).ToArray();
                if (children.Length == 0) n.Remove("children"); else n["children"] = new JArray(children);
            }
            VisitNodeReferences(glb.Json["extensions"], p => p.Value = map[(int)p.Value]);
            foreach (JObject s in glb.Skins)
            {
                s["joints"] = new JArray(((JArray)s["joints"]).Values<int>().Select(i => map[i]));
                if (s["skeleton"] != null) s["skeleton"] = map[(int)s["skeleton"]];
            }
            int before = glb.Nodes.Count;
            glb.Nodes.RemoveAll(); foreach (var n in nodes) glb.Nodes.Add(n);
            UniqueNames(glb.Nodes, glb.Json["extensions"]?["VRMC_vrm"]?["humanoid"]?["humanBones"]);
            report.Add(Severity.Info, "CLUSTER_NODES", "", $"参照されないノードを除去: {before} → {nodes.Length}。出力名の重複を解消しました。");
        }
        internal static void UniqueNames(JArray nodes,JToken humanBones) => OutputNodeNames.Apply(nodes,humanBones);
        private static void VisitNodeReferences(JToken token, Action<JProperty> action)
        {
            if (token is JObject obj)
                foreach (var p in obj.Properties().ToArray())
                {
                    if ((p.Name == "node" || p.Name == "center") && p.Value.Type == JTokenType.Integer) action(p);
                    else VisitNodeReferences(p.Value, action);
                }
            else if (token is JArray array) foreach (var child in array) VisitNodeReferences(child, action);
        }
        private static void CountMeshes(JObject json, out long triangles, out int primitives)
        {
            var meshes = json["meshes"] as JArray ?? new JArray();
            var accessors = (JArray)json["accessors"];
            triangles = 0; primitives = 0;
            // インスタンスの数も含めた描画三角形数を検査する。
            foreach (var node in (JArray)json["nodes"])
                if (node["mesh"] != null)
                    foreach (var primitive in (JArray)meshes[(int)node["mesh"]]["primitives"])
                    { primitives++; triangles += (long)accessors[(int)primitive["indices"]]["count"] / 3; }
        }

        internal static void ReportGeneralLimits(JObject json, long bytes, VrmSpecVersion version, AvatarReport report)
        {
            if (version != VrmSpecVersion.Vrm1) return;
            CountMeshes(json, out long triangles, out int primitives);
            var nodes = (JArray)json["nodes"];
            var physics = json["extensions"]?["VRMC_springBone"];
            var exceeded = new List<string>();
            AddGeneralLimit(exceeded, "ui.next.cluster_limit_polygon", triangles, ClusterPreset.MaxTrianglesVrm1);
            AddGeneralLimit(exceeded, "ui.next.cluster_limit_submesh", primitives, ClusterPreset.MaxSubMeshesVrm1);
            AddGeneralLimit(exceeded, "ui.next.cluster_limit_material", ((JArray)json["materials"]).Count,
                ClusterPreset.MaxMaterialsVrm1);
            AddGeneralLimit(exceeded, "ui.next.cluster_limit_node", nodes.Count, ClusterPreset.MaxNodesVrm1);
            AddGeneralLimit(exceeded, "ui.next.cluster_limit_springbone",
                (physics?["springs"] as JArray ?? new JArray()).Sum(s => ((JArray)s["joints"]).Count),
                ClusterPreset.MaxSpringJointsVrm1);
            AddGeneralLimit(exceeded, "ui.next.cluster_limit_collider",
                (physics?["colliders"] as JArray ?? new JArray()).Count, ClusterPreset.MaxCollidersVrm1);
            AddGeneralLimit(exceeded, "ui.next.cluster_limit_constraint",
                nodes.Count(n => n["extensions"]?["VRMC_node_constraint"] != null), ClusterPreset.MaxConstraintsVrm1);
            if (bytes >= 0)
                AddGeneralLimit(exceeded, "ui.next.cluster_limit_bytes", bytes, ClusterPreset.MaxBytes);
            if (exceeded.Count == 0) return;
            report.Add(Severity.Info, "CLUSTER_GENERAL_LIMIT", "",
                Localizer.Format("ui.next.cluster_general_limit_message",
                    string.Join(Localizer.Get("ui.next.cluster_limit_separator"), exceeded)));
        }

        private static void AddGeneralLimit(List<string> exceeded, string labelKey, long value, long max)
        {
            if (value <= max) return;
            exceeded.Add(Localizer.Format("ui.next.cluster_limit_item", Localizer.Get(labelKey), value, max));
        }

        internal static void Validate(JObject json, long bytes, AvatarReport report, VrmSpecVersion version)
        {
            CountMeshes(json, out long triangles, out int primitives);
            if (version == VrmSpecVersion.Vrm0)
            {
                // clusterはVRM 0.xに対して25 material/subMesh・200 SpringJoint等の公開hard limitを設けていない。
                // 代わりにアプリ表示時にメッシュ/Material/Textureを自動リダクションする。
                WarnDisplay("polygon", triangles, ClusterPreset.DisplayMaxTrianglesVrm0Highest, report,
                    "最高品質80,000面を超えるとcluster側でメッシュ削減され、形状や関節部が変化する可能性があります。");
                WarnDisplay("material", ((JArray)json["materials"]).Count, ClusterPreset.DisplayMaxMaterialsVrm0Highest, report,
                    "VRM 0.xの表示仕様はMaterial 100以下です。cluster側の自動統合を前提にします。");
                report.Add(Severity.Info, "CLUSTER_VRM0_AUTO_REDUCTION", "",
                    "VRM 0.xはcluster側でメッシュ削減・Material統合・Textureリサイズが行われます。輪郭線は三角形数がその品質の目安以下の場合だけ有効で、中/低品質ではSpringBoneが無効になります。ConstraintはVRM 0.x仕様上サポートされません。");
                if (bytes >= 0) Limit("bytes", bytes, ClusterPreset.MaxBytes, report);
            }
            else
            {
                Limit("polygon", triangles, ClusterPreset.MaxTrianglesVrm1, report);
                Limit("subMesh", primitives, ClusterPreset.MaxSubMeshesVrm1, report);
                Limit("material", ((JArray)json["materials"]).Count, ClusterPreset.MaxMaterialsVrm1, report);
                Limit("node", ((JArray)json["nodes"]).Count, ClusterPreset.MaxNodesVrm1, report);
                var physics = json["extensions"]?["VRMC_springBone"];
                Limit("springBone", (physics?["springs"] as JArray ?? new JArray()).Sum(s => ((JArray)s["joints"]).Count), ClusterPreset.MaxSpringJointsVrm1, report);
                Limit("collider", (physics?["colliders"] as JArray ?? new JArray()).Count, ClusterPreset.MaxCollidersVrm1, report);
                Limit("constraint", ((JArray)json["nodes"]).Count(n => n["extensions"]?["VRMC_node_constraint"] != null), ClusterPreset.MaxConstraintsVrm1, report);
                if (bytes >= 0) Limit("bytes", bytes, ClusterPreset.MaxBytes, report);
            }
            ValidateRequiredBones(json, version, report);
            if (report.HasErrors) throw new InvalidOperationException(string.Join("\n", report.findings.Where(f => f.severity == Severity.Error).Select(f => f.message)));
        }
        private static void WarnDisplay(string label, long value, long max, AvatarReport report, string message) =>
            report.Add(value > max ? Severity.Warning : Severity.Info, "CLUSTER_VRM0_DISPLAY_" + label.ToUpperInvariant(), "",
                $"cluster VRM 0.x {label}: {value:N0} / 表示目安 {max:N0}" + (value > max ? "。" + message : ""));
        private static void Limit(string label, long value, long max, AvatarReport report) => report.Add(value > max ? Severity.Error : Severity.Info,
            "CLUSTER_" + label.ToUpperInvariant(), "", $"cluster {label}: {value:N0} / {max:N0}" + (value > max ? "。上限超過のためclusterへはアップロードできません。" : ""));
    }
}
