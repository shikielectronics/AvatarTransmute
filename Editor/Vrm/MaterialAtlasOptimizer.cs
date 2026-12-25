using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using AvatarTransmute.ThirdParty.Newtonsoft.Json;
using AvatarTransmute.ThirdParty.Newtonsoft.Json.Linq;
using UnityEngine;

namespace AvatarTransmute
{
    internal sealed class MaterialAtlasBatch
    {
        internal string name;
        internal int materialId;
        internal bool ignoreVertexColor;
        internal readonly List<int> subMeshes = new List<int>();
        internal readonly Dictionary<Material, Rect> rects = new Dictionary<Material, Rect>();
        internal readonly Dictionary<Material, int> regions = new Dictionary<Material, int>();
        internal int atlasWidth, atlasHeight;
    }

    internal sealed class MaterialMergePreviewGroup
    {
        internal bool manual, relaxed;
        internal string name = "", alpha = "", note = "";
        internal readonly List<int> subMeshes = new List<int>();
        internal readonly List<string> materialNames = new List<string>();
    }

    internal sealed class MaterialMergePreviewRenderer
    {
        internal string rendererId = "", label = "";
        internal int inputSubMeshes, predictedSubMeshes;
        internal readonly List<MaterialMergePreviewGroup> groups = new List<MaterialMergePreviewGroup>();
        internal readonly List<string> rejected = new List<string>();
        internal readonly List<int> autoExcluded = new List<int>();
    }

    /// <summary>
    /// Packs the textures produced by the regular material writer into parallel atlases.
    /// Only the exported primitive's UVs and material are replaced.
    /// </summary>
    internal static class MaterialAtlasOptimizer
    {
        private const int Clamp = 33071, Mirror = 33648, Point = 9728;
        private const string MToon = "VRMC_materials_mtoon";
        private const string NoRoom = "画像を縮小せずに同じアトラスに配置できる互換材質がありません";
        private const string BlendOrdering = "半透明の描画順を保持";
        private const string NoCompatibleMaterial = "互換材質なし（材質係数・MatCap・テクスチャ設定を保持）";
        private static readonly Color32 White = new Color32(255, 255, 255, 255);
        private static readonly Color32 Black = new Color32(0, 0, 0, 255);
        private static readonly Dictionary<Material, ComparisonMaterialSnapshot> comparisonMaterialCache =
            new Dictionary<Material, ComparisonMaterialSnapshot>();
        private const long MaxComparisonMaterialCacheBytes = 32L * 1024 * 1024;
        private const int MaxComparisonMaterialCacheEntries = 128;
        private static long comparisonMaterialCacheBytes;

        private sealed class Slot
        {
            internal readonly string parent, name;
            internal readonly bool srgb;
            internal readonly Color32 neutral;

            internal Slot(string parent, string name, bool srgb, Color32 neutral)
            {
                this.parent = parent;
                this.name = name;
                this.srgb = srgb;
                this.neutral = neutral;
            }

            internal JObject In(JObject material) => parent == null ? material :
                parent == MToon ? (JObject)material["extensions"][MToon] : (JObject)material[parent];
        }

        private static readonly Slot[] Slots = {
            new Slot("pbrMetallicRoughness", "baseColorTexture", true, White),
            new Slot(MToon, "shadeMultiplyTexture", true, White),
            new Slot(MToon, "shadingShiftTexture", false, Black),
            new Slot(null, "normalTexture", false, new Color32(128, 128, 255, 255)),
            new Slot(null, "emissiveTexture", true, Black),
            new Slot(MToon, "rimMultiplyTexture", true, White),
            new Slot(MToon, "outlineWidthMultiplyTexture", false, White),
            new Slot(MToon, "uvAnimationMaskTexture", false, White)
        };

        private sealed class Image
        {
            internal byte[] glb;
            internal int offset, length, width, height, wrapS, wrapT, filter;
            private byte[] cachedPng;

            internal static Image Read(GlbBuilder builder, byte[] glb, int index)
            {
                var texture = builder.Json["textures"][index];
                var sampler = builder.Json["samplers"][(int)texture["sampler"]];
                var image = builder.Json["images"][(int)texture["source"]];
                var view = builder.Json["bufferViews"][(int)image["bufferView"]];
                // The GLB header and two chunk headers total 28 bytes.
                int offset = checked(28 + BitConverter.ToInt32(glb, 12) + (int)view["byteOffset"]);
                int length = (int)view["byteLength"];
                if (length < 24 || glb[offset] != 137 || glb[offset + 12] != 'I')
                    throw new InvalidOperationException("PNG の画像サイズを取得できません。");
                return new Image {
                    glb = glb, offset = offset, length = length,
                    width = ReadPngDimension(glb, offset + 16), height = ReadPngDimension(glb, offset + 20),
                    wrapS = (int)sampler["wrapS"], wrapT = (int)sampler["wrapT"], filter = (int)sampler["magFilter"]
                };
            }

            private static int ReadPngDimension(byte[] bytes, int start) =>
                bytes[start] << 24 | bytes[start + 1] << 16 | bytes[start + 2] << 8 | bytes[start + 3];

            internal byte[] Png()
            {
                if (cachedPng != null) return cachedPng;
                var png = new byte[length];
                Buffer.BlockCopy(glb, offset, png, 0, length);
                cachedPng = png;
                return png;
            }

            internal string Identity()
            {
                using var hash = SHA256.Create();
                return Convert.ToBase64String(hash.ComputeHash(glb, offset, length)) + $":{wrapS}:{wrapT}:{filter}";
            }
        }

        private sealed class Layer
        {
            internal Image image;
            internal JObject settings;
            internal string signature;

            internal bool Matches(Layer other) => image.filter == other.image.filter && signature == other.signature;
        }

        private sealed class Source
        {
            internal Material material;
            internal JObject json;
            internal string signature;
            internal readonly Dictionary<Slot, Layer> layers = new Dictionary<Slot, Layer>();
            internal List<Finding> findings;
            internal Image matcap;
            internal int width = 1, height = 1;
            internal bool ignoreVertexColor;
            internal bool resetAlpha, doubleSided;
            internal string alpha;
            internal float cutoff;
            internal string rejection;
        }

        private sealed class ComparisonMaterialSnapshot
        {
            internal GameObject root;
            internal VrmExportOptions options;
            internal JObject json;
            internal Image[] textures;
            internal List<Finding> findings;
        }

        private static void ClearComparisonMaterialCache()
        {
            comparisonMaterialCache.Clear();
            comparisonMaterialCacheBytes = 0;
        }

        internal static void ClearCache() => ClearComparisonMaterialCache();

        private static void CacheComparisonMaterial(Material material, GameObject root, VrmExportOptions options,
            AvatarReport report, JObject json, GlbBuilder builder, byte[] glb)
        {
            if (!MaterialTiming.IsActive || !material || json == null || glb == null ||
                comparisonMaterialCache.ContainsKey(material) ||
                comparisonMaterialCache.Count >= MaxComparisonMaterialCacheEntries ||
                glb.Length > MaxComparisonMaterialCacheBytes - comparisonMaterialCacheBytes)
                return;

            try
            {
                var textureArray = builder.Json["textures"] as JArray;
                int textureCount = textureArray?.Count ?? 0;
                var textures = new Image[textureCount];
                for (int i = 0; i < textureCount; i++)
                    textures[i] = Image.Read(builder, glb, i);

                comparisonMaterialCache.Add(material, new ComparisonMaterialSnapshot
                {
                    root = root,
                    options = options,
                    json = (JObject)json.DeepClone(),
                    textures = textures,
                findings = report?.findings?.ToList() ?? new List<Finding>()
                });
                comparisonMaterialCacheBytes += glb.Length;
                MaterialTiming.RegisterCleanup(ClearComparisonMaterialCache);
            }
            catch
            {
                // Snapshotting is an optimization only; the regular material writer
                // remains the fallback if any GLB image cannot be captured.
            }
        }

        internal static bool TryAddCachedMaterial(Material material, GameObject root, VrmExportOptions options,
            AvatarReport report, GlbBuilder destination, out int materialId)
        {
            materialId = -1;
            if (!MaterialTiming.IsActive || !material || destination == null ||
                !comparisonMaterialCache.TryGetValue(material, out var snapshot) ||
                !object.ReferenceEquals(snapshot.root, root) || !object.ReferenceEquals(snapshot.options, options))
                return false;

            using var timing = MaterialTiming.Measure("comparisonReuse");
            var result = (JObject)snapshot.json.DeepClone();
            var textureIndices = result.DescendantsAndSelf().OfType<JObject>()
                .Select(value => value["index"])
                .Where(value => value != null && value.Type == JTokenType.Integer)
                .ToArray();
            var originalIndices = new int[textureIndices.Length];
            for (int i = 0; i < textureIndices.Length; i++)
            {
                int index = originalIndices[i] = textureIndices[i].Value<int>();
                if (index < 0 || index >= snapshot.textures.Length)
                    return false;
            }

            var remapped = new int[snapshot.textures.Length];
            for (int i = 0; i < snapshot.textures.Length; i++)
            {
                var image = snapshot.textures[i];
                remapped[i] = destination.Texture(image.Png(), image.wrapS, image.wrapT, image.filter);
            }
            for (int i = 0; i < textureIndices.Length; i++)
                textureIndices[i].Replace(new JValue(remapped[originalIndices[i]]));

            if (report != null && snapshot.findings != null)
                report.findings.AddRange(snapshot.findings);

            bool animatedColor = ExpressionMaterialSupport.IsAnimated(root, options, material);
            if (options.mergeEquivalentMaterials && !animatedColor)
            {
                for (int i = 0; i < destination.Materials.Count; i++)
                {
                    if (!MaterialWriter.MaterialJsonEqualsIgnoringName(result, destination.Materials[i] as JObject))
                        continue;
                    SupportDiagnostics.SetStage("export/material-complete");
                    report?.Add(Severity.Info, "MATERIAL_EQUIVALENT_MERGED", material.name,
                        $"出力内容が同一のため既存Material {i}へ統合しました。");
                    materialId = i;
                    MaterialTiming.Count("comparisonMaterial");
                    return true;
                }
            }

            materialId = destination.Materials.Count;
            result["name"] = material.name + "__AT_" + materialId;
            destination.Materials.Add(result);
            SupportDiagnostics.SetStage("export/material-complete");
            MaterialTiming.Count("comparisonMaterial");
            return true;
        }

        private sealed class Entry
        {
            internal int subMesh;
            internal Source source;
        }

        private sealed class Tile
        {
            internal Entry[] entries;
            internal Source Source => entries[0].source;
            internal RectInt area;
        }

        private sealed class Sheet
        {
            private sealed class Shelf
            {
                internal int y, height, usedWidth;
                internal bool Fits(int w, int h, int max) => h <= height && usedWidth + w <= max;
            }

            internal readonly List<Tile> tiles = new List<Tile>();
            internal readonly Dictionary<Slot, Layer> layers = new Dictionary<Slot, Layer>();
            internal bool reuseShelves;
            internal int width, height;
            private readonly List<Shelf> shelves = new List<Shelf>();

            internal bool TryAdd(Tile tile, int max, int padding)
            {
                int w = tile.Source.width + padding * 2;
                int h = tile.Source.height + padding * 2;
                if (w > max || h > max) return false;

                if (tiles.Count > 0)
                {
                    var first = tiles[0].Source;
                    if (tile.Source.ignoreVertexColor != first.ignoreVertexColor ||
                        tile.Source.signature != first.signature) return false;
                    foreach (var pair in tile.Source.layers)
                        if (layers.TryGetValue(pair.Key, out var layer) && !pair.Value.Matches(layer))
                            return false;
                }

                var shelf = reuseShelves ? shelves.FirstOrDefault(candidate => candidate.Fits(w, h, max)) :
                    shelves.LastOrDefault();
                if (shelf == null || !shelf.Fits(w, h, max))
                {
                    if (height + h > max) return false;
                    shelf = new Shelf { y = height, height = h };
                    shelves.Add(shelf);
                    height += h;
                }

                tile.area = new RectInt(shelf.usedWidth + padding, shelf.y + padding, tile.Source.width, tile.Source.height);
                shelf.usedWidth += w;
                width = Math.Max(width, shelf.usedWidth);
                tiles.Add(tile);
                foreach (var pair in tile.Source.layers) layers[pair.Key] = pair.Value;
                return true;
            }
        }

        internal static List<MaterialAtlasBatch> Build(GameObject root, Renderer renderer, Mesh mesh,
            MaterialWriter writer, VrmExportOptions options, AvatarReport report)
        {
            var result = new List<MaterialAtlasBatch>();
            if (!options.atlasMaterials || !options.forceMToon || !mesh) return result;
            var destination = writer.Builder;
            if (destination == null)
            {
                report.Add(Severity.Warning, "MATERIAL_ATLAS_FAILED", AvatarIds.Label(root.transform, renderer.transform),
                    "アトラス化先の GLB を取得できないため、材質を個別に出力します。");
                return result;
            }
            Process(root, renderer, mesh, options, destination, report, result);
            return result;
        }

        internal static List<MaterialMergePreviewRenderer> Preview(GameObject root, VrmExportOptions options)
        {
            var result = new List<MaterialMergePreviewRenderer>();
            if (!root || options == null || !options.atlasMaterials || !options.forceMToon) return result;
            foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
            {
                if (!renderer || !renderer.enabled || !renderer.gameObject.activeInHierarchy) continue;
                var mesh = AvatarAnalyzer.MeshOf(renderer);
                if (mesh && mesh.subMeshCount > 1)
                    result.Add(Process(root, renderer, mesh, options, null, null, null));
            }
            return result;
        }

        private static MaterialMergePreviewRenderer Process(GameObject root, Renderer renderer, Mesh mesh,
            VrmExportOptions options, GlbBuilder destination, AvatarReport report, List<MaterialAtlasBatch> batches)
        {
            string rendererId = AvatarIds.Of(root.transform, renderer.transform);
            string label = AvatarIds.Label(root.transform, renderer.transform);
            var preview = new MaterialMergePreviewRenderer {
                rendererId = rendererId, label = label, inputSubMeshes = mesh.subMeshCount
            };
            var used = new HashSet<int>();
            var rejected = new Dictionary<int, string>();
            var manuallyExcluded = AutoExcluded(options, rendererId);
            var materials = renderer.sharedMaterials;
            var subMeshes = Enumerable.Range(0, mesh.subMeshCount).Where(sub => mesh.GetIndexCount(sub) > 0).ToArray();
            Material MaterialAt(int sub) => sub < materials.Length ? materials[sub] : null;
            int comparisonBakes = 0;
            int eligibleMaterials = 0;
            string ComparisonSummary() => $"比較ベイク {comparisonBakes}/{eligibleMaterials} 材質。";

            // The ordinary exporter already batches repeated slots that use the same material.
            var candidates = subMeshes.Where(sub => mesh.GetTopology(sub) == MeshTopology.Triangles).ToArray();
            if (candidates.Select(MaterialAt).Distinct().Count() > 1)
            {
                var entries = new List<Entry>();
                var eligible = new List<Entry>();
                var sources = new Dictionary<Material, Source>();
                var uv = mesh.uv;
                foreach (int sub in candidates)
                {
                    var material = MaterialAt(sub);
                    string reason = !material ? "材質が未設定" :
                        uv.Length != mesh.vertexCount ? "UV0がないためアトラス化不可" : null;
                    if (reason != null) { rejected[sub] = reason; continue; }
                    if (!sources.TryGetValue(material, out var source))
                    {
                        source = CheckSource(root, material, options);
                        sources.Add(material, source);
                    }
                    reason = source.rejection;
                    if (reason == null) eligible.Add(new Entry { subMesh = sub, source = source });
                    else rejected[sub] = reason;
                }

                int max = Mathf.Clamp(options.maxTextureSize, 32, 8192);
                int padding = max >= 1024 ? 8 : 4;
                var manuals = (options.manualMaterialMergeGroups ?? new List<ManualMaterialMergeGroup>())
                    .Where(group => group != null && group.enabled && group.rendererId == rendererId)
                    .Select(group => (group.name, wanted: new HashSet<int>(group.subMeshes ?? new List<int>())))
                    .ToArray();
                eligibleMaterials = eligible.Select(entry => entry.source).Distinct().Count();
                var comparable = new HashSet<Source>();
                IncludeComparable(eligible.Where(entry => !manuallyExcluded.Contains(entry.subMesh)));
                foreach (var manual in manuals)
                    IncludeComparable(eligible.Where(entry => manual.wanted.Contains(entry.subMesh)));

                foreach (var source in eligible.Select(entry => entry.source).Distinct().Where(comparable.Contains))
                {
                    comparisonBakes++;
                    if (destination != null)
                        MaterialTiming.MarkMaterialForDuplicateBake(source.material);
                    using (MaterialTiming.Measure("atlasCompare", destination != null))
                        BakeSource(root, source, options);
                }
                foreach (var entry in eligible)
                {
                    var source = entry.source;
                    int sub = entry.subMesh;
                    if (!comparable.Contains(source))
                    {
                        if (!manuallyExcluded.Contains(sub)) rejected[sub] = NoCompatibleMaterial;
                        continue;
                    }
                    string reason = source.rejection;
                    if (reason == null && source.layers.Count > 0 && !UvInsideUnit(mesh.GetTriangles(sub), uv))
                        reason = "UV0が0〜1外へ出るため個別保持";
                    if (reason == null) entries.Add(entry);
                    else rejected[sub] = reason;
                }

                void IncludeComparable(IEnumerable<Entry> candidatesInGroup)
                {
                    var groups = candidatesInGroup.Select(entry => entry.source).Distinct()
                        .GroupBy(ComparisonKey);
                    foreach (var group in groups)
                    {
                        var byShade = group.ToLookup(StaticShadeRange);
                        int wildcardCount = byShade[null].Count();
                        foreach (var shade in byShade)
                        {
                            // A fitted multi-band shade depends on texture pixels and can match any range.
                            int possiblePartners = shade.Key == null ? group.Count() : shade.Count() + wildcardCount;
                            if (possiblePartners >= 2) comparable.UnionWith(shade);
                        }
                    }
                }

                foreach (var manual in manuals)
                {
                    var wanted = manual.wanted;
                    var available = entries.Where(entry => wanted.Contains(entry.subMesh) && !used.Contains(entry.subMesh)).ToArray();
                    if (wanted.Any(sub => rejected.TryGetValue(sub, out var reason) && reason == BlendOrdering))
                        report?.Add(Severity.Warning, "MATERIAL_MANUAL_ALPHA_MIX_BLOCKED", label,
                            $"手動結合『{manual.name}』の半透明材質は描画順を保持するため個別に出力します。");
                    int before = used.Count;
                    Pack(available, manual.name, true);
                    if (used.Count == before)
                        report?.Add(Severity.Warning, "MATERIAL_MANUAL_GROUP_SKIPPED", label,
                            $"手動結合『{manual.name}』に同じアトラスへ配置できる互換材質が2個以上ありません。");
                }
                Pack(entries.Where(entry => !manuallyExcluded.Contains(entry.subMesh)), null, false);

                void Pack(IEnumerable<Entry> eligible, string name, bool manual)
                {
                    var tiles = eligible.Where(entry => !used.Contains(entry.subMesh))
                        .GroupBy(entry => entry.source)
                        .Select(group => new Tile { entries = group.ToArray() })
                        .OrderByDescending(tile => tile.Source.height).ThenByDescending(tile => tile.Source.width);
                    var sheets = new List<Sheet>();
                    foreach (var tile in tiles)
                    {
                        if (sheets.Any(sheet => sheet.TryAdd(tile, max, padding))) continue;
                        // Limit assist can fill gaps on earlier rows with the same
                        // compatibility checks and original exported resolutions.
                        var next = new Sheet { reuseShelves = options.atlasLimitAssist };
                        if (next.TryAdd(tile, max, padding)) sheets.Add(next);
                        else foreach (var entry in tile.entries) rejected[entry.subMesh] = NoRoom;
                    }
                    foreach (var sheet in sheets)
                    {
                        if (sheet.tiles.Count < 2 || sheet.layers.Count == 0) continue;
                        var entriesInSheet = sheet.tiles.SelectMany(tile => tile.entries).OrderBy(entry => entry.subMesh).ToArray();
                        var first = sheet.tiles[0].Source;
                        if (destination != null)
                        {
                            var batch = WriteBatch(destination, renderer, options, report, label, batches.Count,
                                sheet, entriesInSheet, padding, max, manual, name, ComparisonSummary());
                            if (batch == null)
                            {
                                foreach (var entry in entriesInSheet) rejected[entry.subMesh] = "アトラス画像の生成に失敗";
                                continue;
                            }
                            batches.Add(batch);
                        }

                        var toon = first.json["extensions"][MToon];
                        string alpha = (string)first.json["alphaMode"];
                        var group = new MaterialMergePreviewGroup {
                            manual = manual, name = manual ? name ?? "" : $"自動候補 {preview.groups.Count + 1}", alpha = alpha,
                            note = $"Alpha {alpha} / {((bool)first.json["doubleSided"] ? "両面" : "片面")} / " +
                                   $"Shift {(float)toon["shadingShiftFactor"]:F3} / Toony {(float)toon["shadingToonyFactor"]:F3}"
                        };
                        group.subMeshes.AddRange(entriesInSheet.Select(entry => entry.subMesh));
                        group.materialNames.AddRange(sheet.tiles.Select(tile => tile.Source.material.name).Distinct());
                        preview.groups.Add(group);
                        used.UnionWith(group.subMeshes);
                    }

                    if (manual) return;
                    foreach (var sheet in sheets)
                    {
                        var first = sheet.tiles[0].Source;
                        string reason = sheet.layers.Count == 0 ? "アトラス対象の画像がありません" :
                            sheets.Any(other => other != sheet && other.tiles.Any(tile => SameSettings(first, tile.Source))) ? NoRoom :
                            NoCompatibleMaterial;
                        foreach (var entry in sheet.tiles.SelectMany(tile => tile.entries))
                            if (!used.Contains(entry.subMesh) && !rejected.ContainsKey(entry.subMesh))
                                rejected[entry.subMesh] = reason;
                    }
                }
            }

            preview.autoExcluded.AddRange(manuallyExcluded.OrderBy(sub => sub));
            var remaining = subMeshes.Where(sub => !used.Contains(sub)).ToArray();
            foreach (int sub in remaining)
            {
                if (mesh.GetTopology(sub) != MeshTopology.Triangles) rejected[sub] = "Triangle以外のため個別保持";
                else if (manuallyExcluded.Contains(sub) && !rejected.ContainsKey(sub))
                    rejected[sub] = "プレビューで自動結合から除外";
                else if (!rejected.ContainsKey(sub)) rejected[sub] = "異なる材質を持つ結合相手がありません";
                var material = MaterialAt(sub);
                preview.rejected.Add($"sub {sub}: {(material ? material.name : "(Materialなし)")} / {rejected[sub]}");
            }
            preview.predictedSubMeshes = preview.groups.Count + remaining.Select(MaterialAt).Distinct().Count();
            if (remaining.Length > 0)
                report?.Add(Severity.Info, "MATERIAL_ATLAS_SKIPPED", label,
                    $"アトラス統合 {used.Count} subMesh、個別保持 {remaining.Length} subMesh: " +
                    string.Join(" / ", remaining.GroupBy(sub => rejected[sub]).OrderByDescending(group => group.Count())
                        .Select(group => $"{group.Key} {group.Count()}件")) + "。 " + ComparisonSummary());
            if (manuallyExcluded.Count > 0)
                report?.Add(Severity.Info, "MATERIAL_AUTO_MERGE_EXCLUDED", label,
                    "プレビューで個別保持を指定したため自動結合しないsubMesh: " +
                    string.Join(", ", manuallyExcluded.OrderBy(sub => sub)));
            return preview;
        }

        private static bool SameSettings(Source a, Source b) =>
            a.ignoreVertexColor == b.ignoreVertexColor && a.signature == b.signature &&
            a.layers.All(pair => !b.layers.TryGetValue(pair.Key, out var layer) || pair.Value.Matches(layer));

        private static HashSet<int> AutoExcluded(VrmExportOptions options, string rendererId)
        {
            var result = new HashSet<int>();
            foreach (var entry in options.materialMergeAutoExclusions ?? new List<MaterialMergeAutoExclusion>())
                if (entry != null && entry.rendererId == rendererId && entry.subMeshes != null)
                    result.UnionWith(entry.subMeshes.Where(i => i >= 0));
            return result;
        }

        private static Source CheckSource(GameObject root, Material material, VrmExportOptions options)
        {
            var source = new Source { material = material, ignoreVertexColor = LilToonBaker.IsLilToon(material) };
            var rule = options.materialRules?.FirstOrDefault(entry => entry != null && entry.material == material);
            if ((rule == null || rule.alphaMode == MaterialAlphaMode.Inherit) && options.autoHairCutout &&
                HairMaterialPolicy.Candidate(root, material))
                source.rejection = "髪の透明度を個別に判定";
            else if (options.expressionMaterials.Any(binding => binding != null &&
                ExpressionMaterialSupport.Resolve(root, binding) == material))
                source.rejection = "表情で色・透明度が変化する材質";
            else if (rule != null && rule.baseBrightness != 1)
                source.rejection = "明るさ個別調整を保持";
            else if (material.HasProperty("_MainTex") && material.GetTexture("_MainTex") &&
                !(material.GetTexture("_MainTex") is Texture2D))
                source.rejection = "MainTexがTexture2Dではない";
            else if (material.HasProperty("_MainTex") &&
                (!material.GetTextureScale("_MainTex").Equals(Vector2.one) ||
                 !material.GetTextureOffset("_MainTex").Equals(Vector2.zero)))
                source.rejection = "MainTexのTiling/Offsetが標準値ではない";
            else if (material.HasProperty("_Color"))
            {
                Color color = material.GetColor("_Color");
                if (color.r < 0 || color.g < 0 || color.b < 0 || color.r > 1 || color.g > 1 || color.b > 1)
                    source.rejection = "HDR/負の基本色";
            }
            if (source.rejection != null) return source;

            // Hair and expression materials were excluded above. The writer can
            // still promote MASK to BLEND after inspecting pixels, but never to OPAQUE.
            if (rule != null && !Enum.IsDefined(typeof(MaterialAlphaMode), rule.alphaMode))
            {
                source.rejection = "書き出し材質を取得できません: " + material.name + ": 透過方式が不正です。";
                return source;
            }
            string shader = LilShaderIdentity.NameOf(material);
            string inherited = MaterialAlphaPolicy.Resolve(shader, material.GetTag("RenderType", false, ""),
                (int)FloatOf(material, "_TransparentMode", 0));
            if (shader.IndexOf("MToon", StringComparison.OrdinalIgnoreCase) >= 0 && material.HasProperty("_AlphaMode"))
            {
                int mode = Mathf.RoundToInt(FloatOf(material, "_AlphaMode", 0));
                inherited = mode == 1 ? "MASK" : mode == 2 ? "BLEND" : "OPAQUE";
            }
            bool overrideAlpha = rule != null && rule.alphaMode != MaterialAlphaMode.Inherit &&
                rule.alphaMode != MaterialAlphaMode.Source;
            source.resetAlpha = overrideAlpha && rule.resetColorAlpha;
            source.alpha = overrideAlpha ? rule.alphaMode == MaterialAlphaMode.Cutout ? "MASK" :
                rule.alphaMode == MaterialAlphaMode.Transparent ? "BLEND" : "OPAQUE" : inherited;
            float rawCutoff = overrideAlpha && rule.alphaMode == MaterialAlphaMode.Cutout ? rule.cutoff :
                FloatOf(material, "_Cutoff", MaterialAlphaPolicy.DefaultCutoff);
            if (source.alpha == "BLEND" || (source.alpha == "MASK" && !overrideAlpha &&
                MaterialAlphaPolicy.NeedsSoftTransparency(shader, rawCutoff)))
            {
                source.rejection = BlendOrdering;
                return source;
            }
            source.cutoff = source.alpha == "MASK" ? MaterialAlphaPolicy.NormalizeCutoff(rawCutoff) : 0;
            source.doubleSided = (overrideAlpha && rule.doubleSided) ||
                (IsImportedMToon(source) && material.HasProperty("_DoubleSided") ?
                    FloatOf(material, "_DoubleSided", 0) > .5f : FloatOf(material, "_Cull", 2) == 0);
            return source;
        }

        // Use only values that must agree in the real exported material. Baked
        // colors, MatCap and texture slots still go through the full comparison.
        private static (bool ignoreVertexColor, string alpha, float cutoff, bool doubleSided,
            string outlineMode, float? outlineWidth, (float r, float g, float b, float a)? baseColor,
            bool lilEmission) ComparisonKey(Source source)
        {
            var material = source.material;
            string outlineMode = "none";
            float? outlineWidth = null;
            if (source.ignoreVertexColor && OutlineWriter.HasOutline(material))
            {
                outlineMode = FloatOf(material, "_OutlineFixWidth", 0) > .5f ? "screenCoordinates" : "worldCoordinates";
                outlineWidth = OutlineWriter.WidthFactor(FloatOf(material, "_OutlineWidth", 0));
            }
            else if (IsImportedMToon(source) && material.HasProperty("_OutlineWidthMode"))
            {
                int mode = Mathf.RoundToInt(FloatOf(material, "_OutlineWidthMode", 0));
                outlineMode = mode == 1 ? "worldCoordinates" : mode == 2 ? "screenCoordinates" : "none";
                outlineWidth = Mathf.Max(0, FloatOf(material, "_OutlineWidth", 0));
            }
            (float, float, float, float)? baseColor = null;
            if (!source.ignoreVertexColor)
            {
                Color color = (material.HasProperty("_Color") ? material.GetColor("_Color") : Color.white).linear;
                baseColor = (color.r, color.g, color.b, source.resetAlpha ? 1 : color.a);
            }
            return (source.ignoreVertexColor, source.alpha, source.cutoff, source.doubleSided,
                outlineMode, outlineWidth, baseColor, source.ignoreVertexColor && LilEmissionBaker.Active(material));
        }

        private static (float shift, float toony)? StaticShadeRange(Source source)
        {
            var material = source.material;
            if (source.ignoreVertexColor && FloatOf(material, "_UseShadow", 0) != 0)
            {
                // These are the same active-band checks used by LilShadowBands.Resolve.
                if ((material.HasProperty("_Shadow2ndColor") && !(material.GetColor("_Shadow2ndColor").a <= .001f)) ||
                    (material.HasProperty("_Shadow3rdColor") && !(material.GetColor("_Shadow3rdColor").a <= .001f)))
                    return null;
                var range = LilToonBaker.ShadowRange(Mathf.Clamp01(FloatOf(material, "_ShadowBorder", .5f)),
                    FloatOf(material, "_ShadowBlur", .1f));
                return (range.x, range.y);
            }
            return (Mathf.Clamp(FloatOf(material, material.HasProperty("_ShadingShiftFactor") ? "_ShadingShiftFactor" : "_ShadeShift", 0), -1, 1),
                Mathf.Clamp01(FloatOf(material, material.HasProperty("_ShadingToonyFactor") ? "_ShadingToonyFactor" : "_ShadeToony", .9f)));
        }

        private static bool IsImportedMToon(Source source) => !source.ignoreVertexColor && source.material.shader &&
            LilShaderIdentity.NameOf(source.material).IndexOf("MToon", StringComparison.OrdinalIgnoreCase) >= 0;

        private static float FloatOf(Material material, string property, float fallback) =>
            material.HasProperty(property) ? material.GetFloat(property) : fallback;

        private static void BakeSource(GameObject root, Source source, VrmExportOptions options)
        {
            var material = source.material;
            try
            {
                // A private builder captures the actual export without leaving unused textures
                // or materials in the destination if this candidate cannot be packed.
                using var scratch = new GlbBuilder();
                var sourceReport = new AvatarReport();
                var writer = new MaterialWriter(scratch, options, sourceReport, root, false);
                source.json = (JObject)scratch.Materials[writer.Add(material)];
                // Merging transparent primitives changes their independently sorted
                // draw calls even when the exported material state is identical.
                if ((string)source.json["alphaMode"] == "BLEND")
                {
                    try
                    {
                        byte[] blendGlb = scratch.Build();
                        CacheComparisonMaterial(material, root, options, sourceReport, source.json, scratch, blendGlb);
                    }
                    catch
                    {
                        // Keep the existing transparent-material rejection if an optional
                        // cache snapshot cannot be produced.
                    }
                    source.rejection = BlendOrdering;
                    return;
                }
                source.findings = sourceReport.findings;
                var factors = (JObject)source.json.DeepClone();
                factors.Remove("name");
                var toon = (JObject)factors["extensions"][MToon];
                if (new[] { "uvAnimationScrollXSpeedFactor", "uvAnimationScrollYSpeedFactor", "uvAnimationRotationSpeedFactor" }
                    .Any(key => ((double?)toon[key] ?? 0) != 0))
                {
                    source.rejection = "UVアニメーションがアトラス領域を越えるため個別保持";
                    return;
                }

                // VRM 0.x maps a shade-only material's shade texture to _MainTex as well.
                if (options.vrmVersion == VrmSpecVersion.Vrm0 && toon["shadeMultiplyTexture"] != null)
                {
                    var pbr = (JObject)factors["pbrMetallicRoughness"];
                    if (pbr["baseColorTexture"] == null)
                        pbr["baseColorTexture"] = toon["shadeMultiplyTexture"].DeepClone();
                }

                byte[] glb = scratch.Build();
                CacheComparisonMaterial(material, root, options, sourceReport, source.json, scratch, glb);
                var images = new Dictionary<int, Image>();
                Image GetImage(int index)
                {
                    if (!images.TryGetValue(index, out var image))
                    {
                        image = Image.Read(scratch, glb, index);
                        images.Add(index, image);
                    }
                    return image;
                }

                if (toon["matcapTexture"] is JObject matcap)
                {
                    source.matcap = GetImage((int)matcap["index"]);
                    matcap["index"] = source.matcap.Identity();
                }
                foreach (var slot in Slots)
                {
                    var parent = slot.In(factors);
                    if (!(parent[slot.name] is JObject info)) continue;
                    if (((int?)info["texCoord"] ?? 0) != 0 || info["extensions"] != null)
                    {
                        source.rejection = $"{slot.name} のUV変換を保持";
                        return;
                    }
                    var image = GetImage((int)info["index"]);
                    source.width = Math.Max(source.width, image.width);
                    source.height = Math.Max(source.height, image.height);
                    parent.Remove(slot.name);
                    info.Remove("index");
                    info.Remove("texCoord");
                    source.layers.Add(slot, new Layer {
                        image = image, settings = info, signature = info.ToString(Formatting.None)
                    });
                }

                if (factors.Descendants().OfType<JProperty>().Any(property =>
                    property.Name != "matcapTexture" && property.Name.EndsWith("Texture", StringComparison.Ordinal) &&
                    property.Value is JObject texture && texture["index"] != null))
                {
                    source.rejection = "アトラス未対応のテクスチャを保持";
                    return;
                }

                // Missing glTF emissive textures sample white. Keep constant, nonzero
                // emissive materials apart from textured ones so black fill is neutral.
                if (factors["emissiveFactor"] is JArray emissive &&
                    emissive.Any(channel => (double)channel != 0))
                    factors["__atlasTexturedEmission"] = source.json["emissiveTexture"] != null;

                // MaterialWriter emits fields in a fixed order. Compare round-trip
                // numbers exactly, including factors close to zero.
                source.signature = factors.ToString(Formatting.None);
            }
            catch (Exception error)
            {
                source.rejection = "書き出し材質を取得できません: " + error.Message;
            }
        }

        private static MaterialAtlasBatch WriteBatch(GlbBuilder destination, Renderer renderer, VrmExportOptions options,
            AvatarReport report, string label, int batchIndex, Sheet sheet, Entry[] entries, int padding, int max,
            bool manual, string manualName, string comparisonSummary)
        {
            using var timing = MaterialTiming.Measure("atlasWrite");
            var first = sheet.tiles[0].Source;
            int width = Math.Min(max, Mathf.NextPowerOfTwo(sheet.width));
            int height = Math.Min(max, Mathf.NextPowerOfTwo(sheet.height));
            string name = "TransmuteAtlas_" + renderer.name + "_" + batchIndex;
            try
            {
                var material = (JObject)first.json.DeepClone();
                material["name"] = name;
                // Finish encoding every layer before mutating the output builder.
                var pngs = new Dictionary<Slot, byte[]>();
                Color32 Neutral(Slot slot) => options.vrmVersion == VrmSpecVersion.Vrm0 &&
                    slot.name == "shadingShiftTexture" ? White : slot.neutral;
                foreach (var slot in sheet.layers.Keys)
                {
                    var same = pngs.Keys.FirstOrDefault(previous => previous.srgb == slot.srgb &&
                        Neutral(previous).Equals(Neutral(slot)) &&
                        sheet.tiles.All(tile => ReferenceEquals(GetLayerImage(tile, previous), GetLayerImage(tile, slot))));
                    pngs.Add(slot, same == null ? ComposeLayer(sheet.tiles, slot, width, height, padding, Neutral(slot)) : pngs[same]);
                }
                foreach (var pair in sheet.layers)
                {
                    var info = (JObject)pair.Value.settings.DeepClone();
                    info["index"] = destination.Texture(pngs[pair.Key], Clamp, Clamp, pair.Value.image.filter);
                    pair.Key.In(material)[pair.Key.name] = info;
                }
                if (first.matcap != null)
                {
                    var image = first.matcap;
                    material["extensions"][MToon]["matcapTexture"]["index"] =
                        destination.Texture(image.Png(), image.wrapS, image.wrapT, image.filter);
                }

                var batch = new MaterialAtlasBatch {
                    name = name, ignoreVertexColor = first.ignoreVertexColor, materialId = destination.Materials.Count,
                    atlasWidth = width, atlasHeight = height
                };
                for (int i = 0; i < sheet.tiles.Count; i++)
                {
                    var tile = sheet.tiles[i];
                    var area = tile.area;
                    // BuildAtlasPrimitive insets each edge by half a texel. Expand the
                    // stored rect to map UV 0..1 to the unpadded tile's true boundaries.
                    batch.rects[tile.Source.material] = Rect.MinMaxRect((area.xMin - .5f) / width,
                        (area.yMin - .5f) / height, (area.xMax + .5f) / width, (area.yMax + .5f) / height);
                    batch.regions[tile.Source.material] = i;
                }
                batch.subMeshes.AddRange(entries.Select(entry => entry.subMesh));
                destination.Materials.Add(material);
                foreach (var tile in sheet.tiles) report.findings.AddRange(tile.Source.findings);
                report.Add(Severity.Info,
                    manual ? "MATERIAL_ATLAS_MANUAL_MERGED" : "MATERIAL_ATLAS_MERGED", label,
                    (manual ? $"手動グループ『{manualName}』: " : "") +
                    $"Material {sheet.tiles.Count}個 / subMesh {batch.subMeshes.Count}個を1 Material・1 primitiveへ統合しました。" +
                    $" Atlas {width}x{height} / {string.Join(", ", sheet.layers.Keys.Select(slot => slot.name))}。 " +
                    comparisonSummary);
                return batch;
            }
            catch (Exception error)
            {
                report.Add(Severity.Warning, manual ? "MATERIAL_MANUAL_GROUP_FAILED" : "MATERIAL_ATLAS_FAILED", label,
                    (manual ? $"手動結合『{manualName}』" : "この材質グループの自動アトラス化") + "を省略しました: " + error.Message);
                return null;
            }
        }

        private static Image GetLayerImage(Tile tile, Slot slot) =>
            tile.Source.layers.TryGetValue(slot, out var layer) ? layer.image : null;

        private static byte[] ComposeLayer(List<Tile> tiles, Slot slot, int width, int height, int padding, Color32 neutral)
        {
            using var timing = MaterialTiming.Measure("atlasCompose");
            var output = new Color32[width * height];
            foreach (var tile in tiles)
            {
                var area = tile.area;
                Color32[] pixels = null;
                var image = GetLayerImage(tile, slot);
                if (image != null)
                {
                    if (!MaterialTiming.TryGetPixels(image.Png(), out pixels, out int decodedW, out int decodedH) ||
                        decodedW != image.width || decodedH != image.height)
                    {
                        var materialName = tile.Source.material ? tile.Source.material.name : "材質不明";
                        throw new InvalidOperationException($"{materialName}: {slot.name} のPNGを読み戻せません。");
                    }
                }
                int yStart = -padding;
                int yEnd = area.height + padding;
                int xStart = -padding;
                int xEnd = area.width + padding;
                bool srgb = slot.srgb;
                if (image != null)
                {
                    System.Threading.Tasks.Parallel.For(yStart, yEnd, y =>
                    {
                        int row = (area.y + y) * width + area.x;
                        for (int x = xStart; x < xEnd; x++)
                            output[row + x] = Sample(pixels, image, area, x, y, srgb);
                    });
                }
                else
                {
                    for (int y = yStart; y < yEnd; y++)
                    {
                        int row = (area.y + y) * width + area.x;
                        for (int x = xStart; x < xEnd; x++)
                            output[row + x] = neutral;
                    }
                }
            }
            var png = MaterialTiming.EncodeToPng(output, width, height, true);
            if (png == null || png.Length == 0) throw new InvalidOperationException("アトラス画像のPNG化に失敗しました。");
            return png;
        }

        private static Color32 Sample(Color32[] pixels, Image image, RectInt area, int x, int y, bool srgb)
        {
            if (area.width == image.width && area.height == image.height)
                return pixels[Wrap(y, image.height, image.wrapT) * image.width + Wrap(x, image.width, image.wrapS)];
            // Pad with the source sampler at tile resolution. Wrapping at atlas-tile
            // boundaries preserves filtering across Repeat/Mirror seams.
            float u = (Wrap(x, area.width, image.wrapS) + .5f) * image.width / area.width;
            float v = (Wrap(y, area.height, image.wrapT) + .5f) * image.height / area.height;
            if (image.filter == Point)
                return pixels[Wrap((int)v, image.height, image.wrapT) * image.width + Wrap((int)u, image.width, image.wrapS)];

            u -= .5f;
            v -= .5f;
            int left = (int)Math.Floor(u), bottom = (int)Math.Floor(v);
            float tx = u - left, ty = v - bottom;
            int x0 = Wrap(left, image.width, image.wrapS), x1 = Wrap(left + 1, image.width, image.wrapS);
            int y0 = Wrap(bottom, image.height, image.wrapT) * image.width;
            int y1 = Wrap(bottom + 1, image.height, image.wrapT) * image.width;
            Color32 a = pixels[y0 + x0], b = pixels[y0 + x1], c = pixels[y1 + x0], d = pixels[y1 + x1];
            float w00 = (1f - tx) * (1f - ty);
            float w10 = tx * (1f - ty);
            float w01 = (1f - tx) * ty;
            float w11 = tx * ty;
            byte alpha = FastPixelUtility.FloatToByte((a.a * w00 + b.a * w10 + c.a * w01 + d.a * w11) * (1f / 255f));
            if (srgb)
            {
                var lut = FastPixelUtility.SrgbByteToLinear;
                float r = lut[a.r] * w00 + lut[b.r] * w10 + lut[c.r] * w01 + lut[d.r] * w11;
                float g = lut[a.g] * w00 + lut[b.g] * w10 + lut[c.g] * w01 + lut[d.g] * w11;
                float bl = lut[a.b] * w00 + lut[b.b] * w10 + lut[c.b] * w01 + lut[d.b] * w11;
                return new Color32(
                    FastPixelUtility.LinearToSrgbByte(r),
                    FastPixelUtility.LinearToSrgbByte(g),
                    FastPixelUtility.LinearToSrgbByte(bl),
                    alpha);
            }
            return new Color32(
                FastPixelUtility.FloatToByte((a.r * w00 + b.r * w10 + c.r * w01 + d.r * w11) * (1f / 255f)),
                FastPixelUtility.FloatToByte((a.g * w00 + b.g * w10 + c.g * w01 + d.g * w11) * (1f / 255f)),
                FastPixelUtility.FloatToByte((a.b * w00 + b.b * w10 + c.b * w01 + d.b * w11) * (1f / 255f)),
                alpha);
        }

        private static int Wrap(int x, int size, int mode)
        {
            if (mode == Clamp) return Mathf.Clamp(x, 0, size - 1);
            int period = mode == Mirror ? size * 2 : size;
            int wrapped = (x % period + period) % period;
            return wrapped < size ? wrapped : period - wrapped - 1;
        }

        private static bool UvInsideUnit(int[] triangles, Vector2[] uv)
        {
            const float epsilon = 0.0001f;
            foreach (int index in triangles)
            {
                if (index < 0 || index >= uv.Length) return false;
                var p = uv[index];
                if (!Finite(p.x) || !Finite(p.y) || p.x < -epsilon || p.x > 1 + epsilon || p.y < -epsilon || p.y > 1 + epsilon)
                    return false;
            }
            return true;
        }

        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
    }
}
