using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AvatarTransmute
{
    internal sealed partial class AvatarTransmuteSession
    {
        private GameObject expressionAvatar;
        private string expressionKey;
        private NextExpressions expressions;
        private GameObject discoveredClipsAvatar;
        private AnimationClip[] discoveredClips;

        internal int ExpressionInspectionCount { get; private set; }

        internal void InvalidateExpressions()
        {
            expressions = null;
            discoveredClipsAvatar = null;
            discoveredClips = null;
        }

        private static string BuildExpressionCacheKey(VrmExportOptions options)
        {
            if (options == null) return string.Empty;
            var sb = new System.Text.StringBuilder(256);
            sb.Append((int)options.vrmVersion).Append('|')
              .Append(options.preserveImportedVrmData ? '1' : '0').Append('|');
            if (options.expressions != null)
            {
                for (int i = 0; i < options.expressions.Count; i++)
                {
                    var b = options.expressions[i];
                    if (b == null) continue;
                    sb.Append(b.preset).Append('\x1f').Append(b.rendererId).Append('\x1f')
                      .Append(b.blendShape).Append('\x1f')
                      .Append(b.weight.ToString("R", System.Globalization.CultureInfo.InvariantCulture)).Append(';');
                }
            }
            sb.Append('|');
            if (options.expressionMaterials != null)
            {
                for (int i = 0; i < options.expressionMaterials.Count; i++)
                {
                    var m = options.expressionMaterials[i];
                    if (m == null) continue;
                    sb.Append(m.preset).Append('\x1f').Append(m.rendererId).Append('\x1f')
                      .Append(m.materialSlot).Append('\x1f').Append(m.colorType).Append('\x1f')
                      .Append(m.color.r.ToString("R", System.Globalization.CultureInfo.InvariantCulture)).Append(',')
                      .Append(m.color.g.ToString("R", System.Globalization.CultureInfo.InvariantCulture)).Append(',')
                      .Append(m.color.b.ToString("R", System.Globalization.CultureInfo.InvariantCulture)).Append(',')
                      .Append(m.color.a.ToString("R", System.Globalization.CultureInfo.InvariantCulture)).Append(';');
                }
            }
            sb.Append('|');
            if (options.expressionSettings != null)
            {
                for (int i = 0; i < options.expressionSettings.Count; i++)
                {
                    var s = options.expressionSettings[i];
                    if (s == null) continue;
                    sb.Append(s.name).Append('\x1f').Append(s.isBinary ? '1' : '0')
                      .Append((int)s.overrideBlink).Append((int)s.overrideLookAt).Append((int)s.overrideMouth).Append(';');
                }
            }
            sb.Append('|');
            if (options.excludedAutoExpressionPresets != null)
            {
                for (int i = 0; i < options.excludedAutoExpressionPresets.Count; i++)
                    sb.Append(options.excludedAutoExpressionPresets[i]).Append(';');
            }
            sb.Append('|');
            if (options.fxExpressionOrigins != null)
            {
                for (int i = 0; i < options.fxExpressionOrigins.Count; i++)
                {
                    var origin = options.fxExpressionOrigins[i];
                    if (origin == null) continue;
                    sb.Append(origin.preset).Append('\x1f').Append(origin.clipName).Append(';');
                }
            }
            return sb.ToString();
        }

        internal NextExpressions InspectExpressions()
        {
            if (!Avatar) return new NextExpressions();
            string key = BuildExpressionCacheKey(ExportOptions);
            if (expressions != null && expressionAvatar == Avatar && expressionKey == key) return expressions;
            ExpressionInspectionCount++;

            var effective = JsonUtility.FromJson<VrmExportOptions>(PreviewExportSettings());
            effective.ApplyFixedMaterialLightingPolicy();
            ExpressionAssignmentStatus.NormalizeLists(effective);
            var manual = new HashSet<string>(effective.expressions.Select(b => b.preset)
                .Concat(effective.expressionMaterials.Select(b => b.preset)), StringComparer.Ordinal);
            var manualShapes = effective.expressions.ToArray();
            var manualMaterials = effective.expressionMaterials.ToArray();
            var report = new AvatarReport();
            // The assignment API reads the hierarchy and writes only to the supplied settings.
            // Preparing the export hierarchy here would create temporary scene objects.
            var imported = effective.preserveImportedVrmData
                ? ImportedVrmAdapter.ImportedExpressionNames(Avatar)
                : new HashSet<string>(StringComparer.Ordinal);
            if (effective.preserveImportedVrmData)
                ImportedVrmAdapter.Prepare(Avatar, effective, report);
            imported.UnionWith(effective.expressions.Except(manualShapes).Select(b => b.preset)
                .Concat(effective.expressionMaterials.Except(manualMaterials).Select(b => b.preset)));
            report.findings.AddRange(AutomaticAssignment.AssignExpressions(Avatar, effective).findings);
            var customScan = VrcCustomExpressionImporter.Analyze(Avatar, effective, register: true);
            report.findings.AddRange(customScan.Findings);
            var faceEmoCandidates = customScan.Candidates
                .Where(candidate => candidate != null && candidate.IsFaceEmo)
                .GroupBy(candidate => candidate.Name, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
            var settings = effective.expressionSettings;
            if (discoveredClips == null || !ReferenceEquals(discoveredClipsAvatar, Avatar))
            {
                discoveredClips = VrcExpressionImporter.Discover(Avatar);
                discoveredClipsAvatar = Avatar;
            }
            var clips = discoveredClips;
            bool boneGaze = AutomaticAssignment.TryGetBothEyeBones(Avatar, out _, out _);
            var faceEmoCustomNames = new HashSet<string>(faceEmoCandidates.Values
                .Where(candidate => candidate.IsFaceEmo && !candidate.MappedPreset)
                .Select(candidate => candidate.Name), StringComparer.Ordinal);
            var standardPresets = VrmExporter.Presets
                .Concat(settings.Select(s => s.name).Where(name => !faceEmoCustomNames.Contains(name)))
                .Where(p => !string.IsNullOrEmpty(p)).Distinct().Select(p =>
            {
                bool assigned = ExpressionAssignmentStatus.HasUsableAssignment(Avatar, effective, p);
                bool excluded = ExpressionAssignmentStatus.AutoExcluded(effective, p);
                bool usesEyeBones = boneGaze && ExpressionAssignmentStatus.IsGazePreset(p);
                var notes = report.findings.Where(f => f.path == p).ToArray();
                var fxOrigin = effective.fxExpressionOrigins?.FirstOrDefault(x => x != null && x.preset == p);
                var importedClip = assigned && fxOrigin != null && !string.IsNullOrEmpty(fxOrigin.clipName)
                    ? new Finding(Severity.Info, "EXPRESSION_ASSIGNED_FX", p, fxOrigin.clipName)
                    : null;
                var importedNotes = importedClip == null ? Enumerable.Empty<Finding>() :
                    Report?.findings?.Where(f => f != null && f.path == importedClip.message && f.path != p) ??
                    Enumerable.Empty<Finding>();
                faceEmoCandidates.TryGetValue(p, out var faceEmo);
                string source = !assigned ? "exp_unassigned" : importedClip != null ? "exp_fx" : manual.Contains(p) ? "exp_manual" :
                    notes.Any(f => f.code == "AUTO_EXPRESSION_AMBIGUOUS_CHOSEN" || f.code == "AUTO_AMBIGUOUS")
                        ? "exp_ambiguous" : "exp_auto";
                if (faceEmo != null && assigned && !manual.Contains(p) &&
                    (importedClip == null || faceEmo.MappedPreset))
                    source = "exp_faceemo";
                return new NextExpressionPreset
                {
                    Name = p, Assigned = assigned, Excluded = excluded, UsesEyeBones = usesEyeBones,
                    Imported = imported.Contains(p) || importedClip != null,
                    // AutomaticAssignment leaves neutral alone so the model can use its resting face.
                    Applicable = assigned || (!excluded && p != "neutral" && !usesEyeBones),
                    Source = source,
                    SourceLabel = faceEmo?.SourceLabel,
                    Clip = importedClip?.message,
                    Notes = notes.Concat(importedNotes).Where(f => f.severity != Severity.Info).ToArray(),
                    Shapes = effective.expressions.Where(b => b.preset == p).ToArray(),
                    Materials = effective.expressionMaterials.Where(b => b.preset == p).ToArray(),
                    Settings = settings.Find(s => s.name == p)
                };
            }).ToArray();
            var standardNames = new HashSet<string>(standardPresets.Select(preset => preset.Name),
                StringComparer.Ordinal);
            var faceEmoPresets = faceEmoCandidates.Values
                .Where(candidate => !string.IsNullOrEmpty(candidate.Name) &&
                    candidate.Name != "neutral" &&
                    !standardNames.Contains(candidate.Name) &&
                    Array.IndexOf(VrmExporter.Presets, candidate.Name) < 0)
                .Select(candidate => new NextExpressionPreset
                {
                    Name = candidate.Name,
                    Assigned = ExpressionAssignmentStatus.HasUsableAssignment(Avatar, effective, candidate.Name),
                    Applicable = !ExpressionAssignmentStatus.AutoExcluded(effective, candidate.Name),
                    Excluded = ExpressionAssignmentStatus.AutoExcluded(effective, candidate.Name),
                    Source = "exp_faceemo",
                    SourceLabel = candidate.SourceLabel,
                    Group = candidate.Group,
                    Shapes = effective.expressions.Where(binding => binding.preset == candidate.Name).ToArray(),
                    Materials = effective.expressionMaterials.Where(binding => binding.preset == candidate.Name).ToArray(),
                    Notes = report.findings.Where(f => f.path == candidate.Name &&
                        f.severity != Severity.Info).ToArray(),
                    Settings = VrcCustomExpressionImporter.SettingsFor(effective, candidate.Name)
                })
                .ToArray();
            var presets = standardPresets.Concat(faceEmoPresets).ToArray();
            expressionAvatar = Avatar;
            expressionKey = key;
            return expressions = new NextExpressions { Options = effective, Presets = presets, Clips = clips };
        }

        internal void EditExpression(string undoLabel, string preset, Action<VrmExportOptions> edit)
        {
            var effective = InspectExpressions().Presets.First(p => p.Name == preset);
            EditPageSettings(undoLabel, options =>
            {
                ExpressionAssignmentStatus.NormalizeLists(options);
                // Preserve every effective binding when changing an automatically populated preset.
                // Copy the cache entries so an undo or later edit cannot mutate the displayed snapshot.
                options.expressions.RemoveAll(b => b.preset == preset);
                options.expressions.AddRange(effective.Shapes.Select(b => new ExpressionBinding
                    { preset = b.preset, rendererId = b.rendererId, blendShape = b.blendShape, weight = b.weight }));
                options.expressionMaterials.RemoveAll(b => b.preset == preset);
                options.expressionMaterials.AddRange(effective.Materials.Select(b => new ExpressionMaterialBinding
                    { preset = b.preset, rendererId = b.rendererId, materialSlot = b.materialSlot, colorType = b.colorType, color = b.color }));
                if (effective.Settings != null && !options.expressionSettings.Any(s => s.name == preset))
                    options.expressionSettings.Add(new ExpressionSettings
                    {
                        name = preset, isBinary = effective.Settings.isBinary, overrideBlink = effective.Settings.overrideBlink,
                        overrideLookAt = effective.Settings.overrideLookAt, overrideMouth = effective.Settings.overrideMouth
                    });
                edit(options);
                if ((effective.Imported || (!options.expressions.Any(b => b.preset == preset) &&
                    !options.expressionMaterials.Any(b => b.preset == preset))) &&
                    !ExpressionAssignmentStatus.AutoExcluded(options, preset))
                    options.excludedAutoExpressionPresets.Add(preset);
                options.fxExpressionOrigins?.RemoveAll(x => x != null && x.preset == preset);
            });
            Report?.findings?.RemoveAll(f => f != null && f.code == "EXPRESSION_ASSIGNED_FX" && f.path == preset);
        }

        internal void AssignExpressionsAutomatically(string undoLabel)
        {
            if (!Avatar) return;
            Run(() => EditPageSettings(undoLabel, options =>
                SetReport(AutomaticAssignment.AssignExpressions(Avatar, options))));
        }

        internal void OpenExpressionPreview(string preset)
        {
            if (Avatar) Run(() => ExpressionFacePreview.Open(Avatar, InspectExpressions().Options, preset));
        }

        internal void AssignExpressionClip(string undoLabel, string preset, AnimationClip clip, float time) =>
            Run(() => EditPageSettings(undoLabel, options =>
            {
                var report = AvatarTransmuteApi.AssignVrcExpression(Avatar, clip, time, preset, options);
                SetReport(report);
                if (clip)
                {
                    options.fxExpressionOrigins ??= new List<FxExpressionOrigin>();
                    options.fxExpressionOrigins.RemoveAll(x => x != null && x.preset == preset);
                    if (report?.findings != null && report.findings.Any(f => f != null && f.code == "EXPRESSION_ASSIGNED_FX" && f.path == preset))
                        options.fxExpressionOrigins.Add(new FxExpressionOrigin { preset = preset, clipName = clip.name });
                }
            }));

        internal Renderer[] PageRenderers() => !Avatar ? Array.Empty<Renderer>() :
            Avatar.GetComponentsInChildren<Renderer>(true)
                .Where(r => r.enabled && r.gameObject.activeInHierarchy && AvatarAnalyzer.MeshOf(r)).ToArray();

        internal string RendererLabel(string id)
        {
            var node = Avatar ? AvatarIds.Resolve(Avatar.transform, id) : null;
            return node ? AvatarIds.Label(Avatar.transform, node) : NextUi.T("page_missing");
        }

        internal MaterialConversionRule PageMaterialRule(Material material) =>
            ExportOptions.materialRules?.FirstOrDefault(r => r != null && r.material == material);

        internal void EditPageMaterial(string undoLabel, Material material, Action<MaterialConversionRule> edit)
        {
            EditPageSettings(undoLabel, options =>
            {
                options.materialRules ??= new List<MaterialConversionRule>();
                var rule = PageMaterialRule(material);
                if (rule == null)
                {
                    rule = new MaterialConversionRule { material = material };
                    options.materialRules.Add(rule);
                }
                edit(rule);
            });
        }
    }

    internal sealed class NextExpressions
    {
        internal VrmExportOptions Options;
        internal NextExpressionPreset[] Presets = Array.Empty<NextExpressionPreset>();
        internal AnimationClip[] Clips = Array.Empty<AnimationClip>();
    }

    internal sealed class NextExpressionPreset
    {
        internal string Name, Source, Clip, Group, SourceLabel;
        internal bool Assigned, Applicable, Excluded, UsesEyeBones, Imported;
        internal ExpressionBinding[] Shapes;
        internal ExpressionMaterialBinding[] Materials;
        internal Finding[] Notes;
        internal ExpressionSettings Settings;
    }
}
