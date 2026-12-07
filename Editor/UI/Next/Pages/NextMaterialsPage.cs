using System;
using System.Globalization;
using System.Linq;
using SHIKI.UI;
using SHIKI.UI.Icons;
using UnityEngine;
using UnityEngine.UIElements;
using static AvatarTransmute.NextConversionUi;
using static AvatarTransmute.NextUi;

namespace AvatarTransmute
{
    internal static class NextMaterialsPage
    {
        internal static void Build(VisualElement root, AvatarTransmuteSession session, bool advanced, Action changed,
            bool indexOnly = false)
        {
            Heading(root, T("materials"), T("desc_materials"));
            var options = session.PageOptions;
            var renderers = indexOnly ? Array.Empty<Renderer>() : session.PageRenderers();
            var slots = indexOnly
                ? Array.Empty<IGrouping<Material, (Material Material, Renderer Renderer)>>()
                : renderers.SelectMany(r => r.sharedMaterials.Take(AvatarAnalyzer.MeshOf(r).subMeshCount)
                    .Where(m => m).Select(m => (Material: m, Renderer: r))).GroupBy(s => s.Material).ToArray();
            int subMeshes = indexOnly ? 0 : renderers.Sum(r => AvatarAnalyzer.MeshOf(r).subMeshCount);

            var convert = new ShikiAccordion(T("mat_convert"), T("mat_convert_desc"));
            root.Add(convert);
            var merge = new ShikiAccordion(T("mat_merge"), F("mat_input_summary", subMeshes, slots.Length));
            var listing = Surface();
            listing.Body.AddToClassList("at-next__data-body");
            var toolbar = Box("at-next__data-toolbar");
            listing.Body.Add(toolbar);
            var rows = new VisualElement();
            var preview = new VisualElement();
            string query = "";
            var expandedRows = new System.Collections.Generic.HashSet<int>();
            var rowEntries = new System.Collections.Generic.List<(int Id, string Name, string Shader, VisualElement Row, VisualElement Details)>();
            VisualElement emptyLabel = null;
            Search("mat_search", toolbar, search => { query = search; ApplyFilter(); });
            toolbar.Add(new VisualElement { style = { flexGrow = 1 } });
            toolbar.Add(new ShikiBadge(slots.Length.ToString(CultureInfo.InvariantCulture)));
            listing.Body.Add(TableRow("materials", true, Text(T("materials")), Text(T("mat_shader")),
                Text(T("mat_alpha")), Text(T("mat_brightness")), Text("")));
            listing.Body.Add(rows);

            var matcap = Toggle("next-export-matcap", options.exportMatcap, value =>
                Edit(o => o.exportMatcap = value, true));
            convert.Body.Add(Row("mat_mtoon", Toggle("next-force-mtoon", options.forceMToon, value =>
            {
                Edit(o => o.forceMToon = value, true);
                matcap.SetEnabled(value);
            }), "mat_mtoon_desc"));
            matcap.SetEnabled(options.forceMToon);
            convert.Body.Add(Row("mat_matcap", matcap, "mat_matcap_desc"));
            if (advanced)
            {
                var sizes = new[] { 256, 512, 1024, 2048, 4096, 8192, options.maxTextureSize }.Distinct().OrderBy(n => n).ToArray();
                var textureSize = new ShikiSelect(sizes.Select(n => n.ToString(CultureInfo.InvariantCulture)),
                    Array.IndexOf(sizes, options.maxTextureSize)) { name = "next-max-texture-size" };
                textureSize.RegisterValueChangedCallback(evt => Edit(o => o.maxTextureSize = sizes[evt.newValue], true));
                convert.Body.Add(Row("mat_texture_size", textureSize, advanced: true));
            }
            else
            {
                var more = Box("at-next__conversion-more");
                var chevron = new SvgIcon("chevron-down");
                chevron.AddToClassList("at-next__conversion-more-icon");
                more.Add(chevron);
                more.Add(Text(T("mat_more")));
                convert.Body.Add(more);
            }

            var mergePreview = Button("page_preview", () => session.Run(() =>
            {
                preview.Clear();
                var previewOptions = JsonUtility.FromJson<VrmExportOptions>(session.PreviewExportSettings());
                var atlas = MaterialAtlasOptimizer.Preview(session.Avatar, previewOptions);
                var shared = SharedMaterialRendererMerger.Preview(session.Avatar, renderers, previewOptions);
                var byRenderer = atlas.ToDictionary(item => item.rendererId);
                int predicted = renderers.Sum(renderer =>
                {
                    string id = AvatarIds.Of(session.Avatar.transform, renderer.transform);
                    if (byRenderer.TryGetValue(id, out var item)) return item.predictedSubMeshes;
                    var mesh = AvatarAnalyzer.MeshOf(renderer);
                    var materials = renderer.sharedMaterials;
                    return Enumerable.Range(0, mesh.subMeshCount).Where(sub => mesh.GetIndexCount(sub) > 0)
                        .Select(sub => sub < materials.Length ? materials[sub] : null).Distinct().Count();
                }) - shared.Sum(group => Math.Max(0, group.renderers.Count - 1));
                merge.Description = F("mat_atlas_summary", subMeshes, Math.Max(0, predicted), slots.Length);
                foreach (var renderer in atlas.Where(r => r.groups.Count > 0))
                    preview.Add(Cell(renderer.label, string.Join(" · ", renderer.groups.Select(g =>
                        g.name + " (" + string.Join(", ", g.materialNames) + ")"))));
                foreach (var group in shared)
                    preview.Add(Cell(group.materialName, string.Join(", ", group.renderers)));
                if (preview.childCount == 0) preview.Add(Text(T("mat_no_merge"), "at-next__conversion-note"));
            }));
            mergePreview.SetEnabled(session.Avatar != null);
            merge.HeaderActions.Add(mergePreview);
            merge.Body.Add(Row("mat_merge_equal", Toggle("next-merge-equivalent", options.mergeEquivalentMaterials,
                value => Edit(o => o.mergeEquivalentMaterials = value, false))));
            merge.Body.Add(Row("mat_atlas", Toggle("next-atlas-materials", options.atlasMaterials,
                value => Edit(o => o.atlasMaterials = value, false)), "mat_atlas_desc"));
            merge.Body.Add(preview);
            root.Add(merge);
            root.Add(listing);
            if (!indexOnly) RenderRows();

            void Edit(Action<VrmExportOptions> edit, bool updateRows)
            {
                session.EditPageSettings(T("materials"), edit);
                changed();
                preview.Clear();
                merge.Description = F("mat_input_summary", subMeshes, slots.Length);
                if (updateRows && !indexOnly) RenderRows();
            }

            void ApplyFilter()
            {
                int visibleCount = 0;
                for (int i = 0; i < rowEntries.Count; i++)
                {
                    var entry = rowEntries[i];
                    bool visible = Matches(query, entry.Name, entry.Shader);
                    entry.Row.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;
                    entry.Details.style.display = visible && expandedRows.Contains(entry.Id)
                        ? DisplayStyle.Flex : DisplayStyle.None;
                    if (visible) visibleCount++;
                }
                if (emptyLabel != null)
                    emptyLabel.style.display = visibleCount == 0 ? DisplayStyle.Flex : DisplayStyle.None;
            }

            void RenderRows()
            {
                rows.Clear();
                rowEntries.Clear();
                var findings = (session.Report ?? session.LastValidation)?.findings;
                var analysisOptions = JsonUtility.FromJson<VrmExportOptions>(session.PreviewExportSettings());
                // Describe what Inherit would do, even when the row currently has an explicit alpha rule.
                analysisOptions.materialRules = null;
                var writer = new MaterialWriter(null, analysisOptions, null, session.Avatar, beginTiming: false);
                foreach (var group in slots)
                {
                    var material = group.Key;
                    string shader = material.shader ? material.shader.name : T("page_missing");
                    var rule = session.PageMaterialRule(material);
                    var description = writer.DescribeForAtlas(material);
                    float rawCutoff = material.HasProperty("_Cutoff")
                        ? material.GetFloat("_Cutoff") : MaterialAlphaPolicy.DefaultCutoff;
                    if (description.alpha == "MASK" && MaterialAlphaPolicy.NeedsSoftTransparency(
                            material.shader ? material.shader.name : string.Empty, rawCutoff))
                        description.alpha = "BLEND";
                    string automatic = description.alpha == "MASK" ? F("mat_auto_cutout", description.cutoff)
                        : T(description.alpha == "BLEND" ? "mat_auto_blend" :
                            string.IsNullOrEmpty(description.alpha) ? "mat_auto" : "mat_auto_opaque");
                    var alpha = new ShikiSelect(new[] { automatic, T("mat_cutout"), T("mat_blend"), T("mat_opaque"), T("mat_source") },
                        (int)(rule?.alphaMode ?? MaterialAlphaMode.Inherit));
                    int materialId = material.GetInstanceID();
                    alpha.name = "next-material-alpha-" + materialId;
                    alpha.tooltip = T("mat_alpha");
                    alpha.RegisterValueChangedCallback(evt =>
                    {
                        session.EditPageMaterial(T("materials"), material, r => r.alphaMode = (MaterialAlphaMode)evt.newValue);
                        changed();
                        RenderRows();
                    });
                    var materialCell = Box("at-next__material-cell");
                    var thumb = Box("at-next__material-thumb");
                    NextMaterialSwatch.ApplyAsync(thumb, material);
                    materialCell.Add(thumb);
                    materialCell.Add(Cell(material.name, F("mat_slots", group.First().Renderer.name, group.Count())));
                    var notes = findings?.Where(f => f != null && f.path == material.name &&
                            (FindingPage(f.code) == NextPage.Materials || f.code?.Contains("MATCAP") == true))
                        .ToArray() ?? Array.Empty<Finding>();
                    bool matcapApprox = options.forceMToon && options.exportMatcap && LilToonBaker.IsLilToon(material) &&
                        MatcapWriter.HasAny(material) && !MatcapWriter.ExportsLilMatcap(material, options);
                    bool approximation = matcapApprox || notes.Any(f => f.severity != Severity.Info);
                    var status = new ShikiBadge(options.forceMToon
                        ? approximation ? T("page_approximation") : "MToon" : T("mat_standard"),
                        approximation ? ShikiBadgeVariant.Warning : options.forceMToon
                            ? ShikiBadgeVariant.Success : ShikiBadgeVariant.Neutral);
                    status.tooltip = string.Join("\n", new[] { options.forceMToon ? "MToon" : T("mat_standard"),
                        matcapApprox ? T("mat_matcap_desc") : null }.Concat(notes.Select(FindingTitle)).Where(s => s != null));
                    var details = new VisualElement();
                    details.style.display = expandedRows.Contains(materialId) ? DisplayStyle.Flex : DisplayStyle.None;
                    var brightness = new ShikiButton((rule?.baseBrightness ?? 1f).ToString("0.00", CultureInfo.CurrentCulture),
                        ShikiButtonVariant.Ghost, onClick: () =>
                        {
                            if (!expandedRows.Add(materialId)) expandedRows.Remove(materialId);
                            details.style.display = expandedRows.Contains(materialId) ? DisplayStyle.Flex : DisplayStyle.None;
                        });
                    brightness.name = "next-material-overrides-" + materialId;
                    brightness.tooltip = T("mat_overrides");
                    var rowElement = TableRow("materials", false, materialCell, Text(shader, "at-next__data-name"), alpha, brightness, status);
                    rows.Add(rowElement);
                    details.AddToClassList("at-next__material-overrides");
                    details.Add(Row("mat_brightness", Slider(0, 1, 0.01f, rule?.baseBrightness ?? 1f, v =>
                    {
                        brightness.text = v.ToString("0.00", CultureInfo.CurrentCulture);
                        EditRule(r => r.baseBrightness = v);
                    })));
                    if (rule?.alphaMode == MaterialAlphaMode.Cutout)
                        details.Add(Row("mat_cutoff", Slider(0, 1, 0.01f, MaterialAlphaPolicy.NormalizeCutoff(rule.cutoff),
                            v => EditRule(r => r.cutoff = v))));
                    if (rule != null && rule.alphaMode != MaterialAlphaMode.Inherit && rule.alphaMode != MaterialAlphaMode.Source)
                    {
                        details.Add(Row("mat_reset_alpha", Toggle(null, rule.resetColorAlpha, v => EditRule(r => r.resetColorAlpha = v))));
                        details.Add(Row("mat_double_sided", Toggle(null, rule.doubleSided, v => EditRule(r => r.doubleSided = v))));
                    }
                    if (matcapApprox) details.Add(Text(T("mat_matcap_desc"), "at-next__conversion-note"));
                    ShowNotes(details, notes);
                    rows.Add(details);
                    rowEntries.Add((materialId, material.name, shader, rowElement, details));

                    void EditRule(Action<MaterialConversionRule> edit)
                    {
                        session.EditPageMaterial(T("materials"), material, edit);
                        changed();
                        preview.Clear();
                        merge.Description = F("mat_input_summary", subMeshes, slots.Length);
                    }
                }
                emptyLabel = Text(T(session.Avatar ? "page_no_matches" : "page_choose_avatar"),
                    "at-next__data-empty");
                rows.Add(emptyLabel);
                ApplyFilter();
            }
        }
    }
}
