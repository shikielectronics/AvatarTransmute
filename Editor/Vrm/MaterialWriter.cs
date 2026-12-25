using System;
using System.Collections.Generic;
using System.Linq;
using AvatarTransmute.ThirdParty.Newtonsoft.Json.Linq;
using UnityEngine;

namespace AvatarTransmute
{
    internal sealed class MaterialAtlasDescriptor
    {
        internal Material material;
        internal string alpha;
        internal float cutoff;
        internal bool resetAlpha, bakeLilToon, doubleSided, ignoreVertexColor, usesTexture, activeNormal;
        internal float shadingShift, shadingToony, normalScale = 1f;
        internal Color sourceColor;
        internal string groupKey, relaxedGroupKey, rejectionReason;
        internal bool Eligible => string.IsNullOrEmpty(rejectionReason);
    }

    internal sealed class MaterialWriter
    {
        private readonly GameObject avatar;
        private readonly GlbBuilder glb;
        private readonly VrmExportOptions options;
        private readonly AvatarReport report;
        private readonly Dictionary<Material, int> materialIds = new Dictionary<Material, int>();
        private readonly Dictionary<string, int> textureIds = new Dictionary<string, int>();
        private int fallback = -1;
        private Dictionary<Material, int> mtoonRenderQueueOffsets;
        private HashSet<Material> mtoonRenderQueueCompressed;
        private Dictionary<Material, List<Vector2>> uvSamplesCache;
        private Dictionary<Material, MaterialRenderingState> mtoonFinalRenderingStates;
        private Dictionary<Material, MaterialRenderingState> mtoonProvisionalRenderingStates;
        private List<Material> mtoonOutputMaterials;
        private HashSet<string> mtoonQueueDiagnostics;
        private readonly HashSet<Material> mtoonBackPassDepthReported = new HashSet<Material>();
        private bool mtoonRenderQueuePlanBuilt;
        internal GlbBuilder Builder => glb;

        private readonly struct MaterialRenderingState
        {
            internal readonly string alphaMode;
            internal readonly bool transparentWithZWrite;

            internal MaterialRenderingState(string alphaMode, bool transparentWithZWrite)
            {
                this.alphaMode = alphaMode;
                this.transparentWithZWrite = transparentWithZWrite;
            }
        }

        private readonly struct MaterialAlphaResolution
        {
            internal readonly string inherited;
            internal readonly bool custom;
            internal readonly bool resetAlpha;
            internal readonly bool animatedColor;
            internal readonly bool softAlphaDemotedFromMask;
            internal readonly bool sourceSoftBlend;
            internal readonly string alpha;
            internal readonly float rawCutoff;
            internal readonly float cutoff;

            internal MaterialAlphaResolution(string inherited, bool custom, bool resetAlpha,
                bool animatedColor, bool softAlphaDemotedFromMask, bool sourceSoftBlend,
                string alpha, float rawCutoff, float cutoff)
            {
                this.inherited = inherited;
                this.custom = custom;
                this.resetAlpha = resetAlpha;
                this.animatedColor = animatedColor;
                this.softAlphaDemotedFromMask = softAlphaDemotedFromMask;
                this.sourceSoftBlend = sourceSoftBlend;
                this.alpha = alpha;
                this.rawCutoff = rawCutoff;
                this.cutoff = cutoff;
            }
        }

        private readonly struct LightLimitCacheKey : System.IEquatable<LightLimitCacheKey>
        {
            private readonly Color albedo;
            private readonly float limit;
            private readonly bool prioritizeBrightLighting;

            internal LightLimitCacheKey(Color albedo, float limit, bool prioritizeBrightLighting)
            {
                this.albedo = albedo;
                this.limit = limit;
                this.prioritizeBrightLighting = prioritizeBrightLighting;
            }

            public bool Equals(LightLimitCacheKey other) =>
                albedo.r.Equals(other.albedo.r) && albedo.g.Equals(other.albedo.g) &&
                albedo.b.Equals(other.albedo.b) && albedo.a.Equals(other.albedo.a) && limit.Equals(other.limit) &&
                prioritizeBrightLighting == other.prioritizeBrightLighting;

            public override bool Equals(object obj) => obj is LightLimitCacheKey other && Equals(other);

            public override int GetHashCode()
            {
                unchecked
                {
                    int hash = albedo.r.GetHashCode();
                    hash = hash * 397 ^ albedo.g.GetHashCode();
                    hash = hash * 397 ^ albedo.b.GetHashCode();
                    hash = hash * 397 ^ albedo.a.GetHashCode();
                    hash = hash * 397 ^ limit.GetHashCode();
                    return hash * 397 ^ prioritizeBrightLighting.GetHashCode();
                }
            }
        }

        internal readonly struct LightLimitFit
        {
            internal readonly float scale;
            internal readonly double beforeError;
            internal readonly double afterError;

            internal LightLimitFit(float scale, double beforeError, double afterError)
            {
                this.scale = scale;
                this.beforeError = beforeError;
                this.afterError = afterError;
            }

            internal bool Compensates => scale < 1f;
            internal double Improvement => beforeError > 0 ? 1 - afterError / beforeError : 0;
        }

        internal readonly struct LightMinimumApproximation
        {
            internal readonly float emissive;
            internal readonly float baseScale;

            internal LightMinimumApproximation(float emissive, float baseScale)
            {
                this.emissive = emissive;
                this.baseScale = baseScale;
            }

            internal bool Applies => emissive > 0f;
        }

        private static readonly Dictionary<LightLimitCacheKey, LightLimitFit> lightLimitCache =
            new Dictionary<LightLimitCacheKey, LightLimitFit>();

        private static void ClearLightLimitCache() => lightLimitCache.Clear();

        internal enum MToonVersion { None, Vrm0, Vrm1 }

        internal static MToonVersion IdentifyMToonVersion(string shaderName,
            bool hasLegacyProperties, bool hasModernProperties)
        {
            if (string.IsNullOrEmpty(shaderName)) return MToonVersion.None;
            if (shaderName.IndexOf("VRM10/MToon10", StringComparison.OrdinalIgnoreCase) >= 0)
                return hasModernProperties ? MToonVersion.Vrm1 : MToonVersion.None;
            if (shaderName.IndexOf("VRM/MToon", StringComparison.OrdinalIgnoreCase) >= 0)
                return hasLegacyProperties ? MToonVersion.Vrm0 : MToonVersion.None;
            return MToonVersion.None;
        }

        private static MToonVersion ImportedMToonVersion(Material material)
        {
            if (!material || !material.shader) return MToonVersion.None;
            bool hasLegacyProperties = material.HasProperty("_ShadeShift") &&
                material.HasProperty("_ShadeToony");
            bool hasModernProperties = material.HasProperty("_ShadingShiftFactor") &&
                material.HasProperty("_ShadingToonyFactor");
            return IdentifyMToonVersion(LilShaderIdentity.NameOf(material), hasLegacyProperties, hasModernProperties);
        }

        internal static float ConvertMToon0OutlineWidth(float width, int mode)
        {
            float scale = mode == 1 ? 0.01f : mode == 2 ? 0.005f : 1f;
            return Mathf.Max(0f, width) * scale;
        }

        internal static float ConvertOutlineWidth(float width, int mode, MToonVersion version) =>
            version == MToonVersion.Vrm0 ? ConvertMToon0OutlineWidth(width, mode) : Mathf.Max(0f, width);

        // VRM 0.x MToon uses shadeShift as the minimum light threshold and
        // shadeToony to interpolate the maximum threshold toward shadeShift.
        // VRM 1.0 exposes the range center and margin instead, so a direct copy
        // moves the shadow boundary. These formulas match UniVRM's
        // MToon10Migrator.GetShadingRange0X / MigrateToShadingToony /
        // MigrateToShadingShift:
        // https://github.com/vrm-c/UniVRM/blob/f3479190c330ec6ecd2b40be919285aa93a53aff/Assets/VRMShaders/VRM10/MToon10/Runtime/MToon10Migrator.cs
        // Clamp-only mapping for VRM 1.0 inputs.
        internal static Vector2 ConvertShadingFactors(float shift, float toony) =>
            new Vector2(Mathf.Clamp(shift, -1f, 1f), Mathf.Clamp01(toony));

        internal static Vector2 ConvertShadingFactors(float shift, float toony, MToonVersion version) =>
            version == MToonVersion.Vrm0 ? ConvertMToon0ShadingFactors(shift, toony) :
                ConvertShadingFactors(shift, toony);

        internal static Vector2 ConvertMToon0ShadingFactors(float shadingShift, float shadingToony)
        {
            float rangeMin = shadingShift;
            float rangeMax = Mathf.Lerp(1f, shadingShift, shadingToony);
            float toony = Mathf.Clamp((2f - (rangeMax - rangeMin)) * 0.5f, 0f, 1f);
            float shift = Mathf.Clamp(-(rangeMax + rangeMin) * 0.5f, -1f, 1f);
            return new Vector2(shift, toony);
        }

        // VRMC_materials_mtoon 1.0 stores these factors as [0, 1] colors even
        // when the source shader exposes an HDR property.
        internal static JArray MToonColorFactor(Color color, ref bool clamped, bool clamp = true)
        {
            if (!clamp) return new JArray(color.r, color.g, color.b);
            float r = MToonColorChannel(color.r), g = MToonColorChannel(color.g),
                b = MToonColorChannel(color.b);
            if (r != color.r || g != color.g || b != color.b) clamped = true;
            return new JArray(r, g, b);
        }

        private static float MToonColorChannel(float value)
        {
            if (float.IsNaN(value) || value <= 0f) return 0f;
            return value >= 1f ? 1f : value;
        }

        internal static void ClampMToonColorFactors(JObject toon, ref bool clamped)
        {
            if (toon == null) return;
            foreach (string key in new[] { "shadeColorFactor", "parametricRimColorFactor",
                "outlineColorFactor", "matcapFactor" })
            {
                if (!(toon[key] is JArray color)) continue;
                for (int i = 0; i < color.Count; i++)
                {
                    if (!(color[i] is JValue value)) continue;
                    float channel;
                    try { channel = Convert.ToSingle(value.Value); }
                    catch (Exception) { continue; }
                    float bounded = MToonColorChannel(channel);
                    if (bounded == channel) continue;
                    color[i] = bounded;
                    clamped = true;
                }
            }
        }

        internal static string TextureProperty(Material material, string preferred, string fallback) =>
            material && material.HasProperty(preferred) ? preferred : fallback;

        internal static bool ShouldForceHairBlend(bool custom, bool autoHairCutout,
            bool hairCandidate, bool automatic, bool animated, string inherited) =>
            !custom && autoHairCutout && hairCandidate && !automatic && !animated && inherited != "OPAQUE";

        // lilToon exposes the pass depth state as a material toggle named _ZWrite and samples it
        // directly in the forward pass (Packages/jp.lilxyzw.liltoon/CustomShaderResources/BRP/
        // Default.lilblock:34 "ZWrite [_ZWrite]"). Transparent TwoPass additionally writes depth
        // from its back-face pre-pass through _PreZWrite before the forward pass
        // (same folder, DefaultTwoSide.lilblock:34 and :83; the pass list is
        // Shader/lts_twotrans.shader:674-675). Gem is the only rendering mode that forces
        // _ZWrite=0, while the others default to 1 (Editor/lilMaterialUtils.cs:267-276), and
        // lilToon maps MToon0 mode 3 (transparent with ZWrite) to _ZWrite=1
        // (Editor/lilInspector/lilMaterialConvertUtility.cs:200-211).
        internal static bool SourceWritesTransparentDepth(Material material)
        {
            if (!material || !material.HasProperty("_ZWrite")) return false;
            if (material.GetFloat("_ZWrite") > 0.5f) return true;
            if (!material.HasProperty("_PreZWrite") || material.GetFloat("_PreZWrite") <= 0.5f)
                return false;
            // _TransparentMode == 2 is lilToon's Transparent rendering mode, not TwoPass.
            // Only the TwoPass shader family has the back-face pre-pass that writes depth.
            return material.shader &&
                LilShaderIdentity.NameOf(material).IndexOf("TwoPass", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        internal static bool SourceWritesDepthOnlyOnBackPass(Material material) =>
            material && material.HasProperty("_ZWrite") && material.GetFloat("_ZWrite") <= 0.5f &&
            material.HasProperty("_PreZWrite") && material.GetFloat("_PreZWrite") > 0.5f &&
            material.shader &&
            LilShaderIdentity.NameOf(material).IndexOf("TwoPass", StringComparison.OrdinalIgnoreCase) >= 0;

        // VRM 1.0 gives each transparent group ten ordered slots:
        // BLEND with transparentWithZWrite=true uses 0..+9 and false uses -9..0
        // (specification/VRMC_materials_mtoon-1.0 Rendering > Render Queue).
        // Keep the source order, anchored at the lowest queue for ZWrite and at the highest
        // queue for non-ZWrite, and compress excess levels proportionally so relative order
        // survives instead of collapsing the overflow into one slot.
        internal static int CompressTransparentRenderQueueOffset(int rank, int count,
            bool transparentWithZWrite)
        {
            if (count <= 1 || rank < 0) return 0;
            if (rank >= count) rank = count - 1;
            if (count <= 10)
                return transparentWithZWrite ? rank : rank - (count - 1);
            int fromTop = transparentWithZWrite ? rank : count - 1 - rank;
            int level = Mathf.Clamp(Mathf.RoundToInt(fromTop * 9f / (count - 1)), 0, 9);
            return transparentWithZWrite ? level : -level;
        }

        internal static bool MToonQueueNeedsCompression(int count) => count > 10;

        private static int EffectiveRenderQueue(Material material) =>
            material.renderQueue >= 0 ? material.renderQueue :
            material.shader ? material.shader.renderQueue : 0;

        private static string SourceAlphaMode(Material material, MaterialConversionRule rule)
        {
            string inherited = MaterialAlphaPolicy.Resolve(LilShaderIdentity.NameOf(material),
                material.GetTag("RenderType", false, ""),
                (int)FloatOf(material, "_TransparentMode", 0));
            if (!LilToonBaker.IsLilToon(material) &&
                ImportedMToonVersion(material) != MToonVersion.None &&
                material.HasProperty("_AlphaMode"))
            {
                int mode = Mathf.RoundToInt(FloatOf(material, "_AlphaMode", 0));
                inherited = mode == 1 ? "MASK" : mode == 2 ? "BLEND" : "OPAQUE";
            }
            if (rule == null || rule.alphaMode == MaterialAlphaMode.Inherit) return inherited;
            switch (rule.alphaMode)
            {
                case MaterialAlphaMode.Cutout: return "MASK";
                case MaterialAlphaMode.Transparent: return "BLEND";
                case MaterialAlphaMode.Opaque: return "OPAQUE";
                default: return inherited;
            }
        }

        private MaterialAlphaResolution ResolveAlphaResolution(Material material,
            MaterialConversionRule rule, string inherited, bool automatic, bool animatedColor,
            ExtendedShaderData extendedData, bool reportFindings)
        {
            bool custom = rule != null && rule.alphaMode != MaterialAlphaMode.Inherit;
            bool resetAlpha = custom && rule.alphaMode != MaterialAlphaMode.Source && rule.resetColorAlpha;
            string alpha = custom
                ? (rule.alphaMode == MaterialAlphaMode.Cutout ? "MASK" :
                   rule.alphaMode == MaterialAlphaMode.Transparent ? "BLEND" :
                   rule.alphaMode == MaterialAlphaMode.Source ? inherited : "OPAQUE")
                : automatic ? "MASK" : inherited;
            float rawCutoff = automatic ? options.hairCutoff
                : custom && rule.alphaMode == MaterialAlphaMode.Cutout ? rule.cutoff
                : extendedData != null ? extendedData.alphaCutoff
                : FloatOf(material, "_Cutoff", MaterialAlphaPolicy.DefaultCutoff);
            float cutoff = MaterialAlphaPolicy.NormalizeCutoff(rawCutoff);
            bool softAlphaDemotedFromMask = false;
            if ((!custom || rule.alphaMode == MaterialAlphaMode.Source) && !automatic &&
                alpha == "MASK" && MaterialAlphaPolicy.NeedsSoftTransparency(
                    LilShaderIdentity.NameOf(material), rawCutoff))
            {
                alpha = "BLEND";
                softAlphaDemotedFromMask = true;
                if (reportFindings)
                    report.Add(Severity.Info, "LILTOON_SOFT_ALPHA_RESTORED", material.name,
                        "lilToon Transparent が TransparentCutout タグとほぼ0のCutoffを返しました。" +
                        "閾値0では透明画素まで描画されるため、元の半透明描画を維持します。明示的なCutout指定と髪の自動Cutoutには適用しません。");
            }
            if (alpha == "MASK" && !Mathf.Approximately(rawCutoff, cutoff) && reportFindings)
                report.Add(Severity.Warning, "MATERIAL_CUTOFF_REPAIRED", material.name,
                    $"カットオフ値 {rawCutoff} はVRMの0〜1範囲外だったため、既定値 {MaterialAlphaPolicy.DefaultCutoff:F1} に補正しました。");
            bool sourceSoftBlend = alpha == "BLEND";
            if (animatedColor)
            {
                resetAlpha = false;
                if (ColorOf(material, "_Color", Color.white).a < 1 ||
                    options.expressionMaterials.Any(b => b != null && b.colorType != "shadeColor" &&
                        ExpressionMaterialSupport.Resolve(avatar, b) == material && b.color.a < 1))
                    alpha = "BLEND";
            }
            return new MaterialAlphaResolution(inherited, custom, resetAlpha, animatedColor,
                softAlphaDemotedFromMask, sourceSoftBlend, alpha, rawCutoff, cutoff);
        }

        private static MaterialRenderingState FinalizeRenderingState(Material material,
            MaterialAlphaResolution resolution, Color32[] bakedPixels,
            out float cutoff, out bool maskRestored, out bool blendRescued,
            out byte maxAlpha, out int zCovered, out int zSemi)
        {
            string alpha = resolution.alpha;
            cutoff = resolution.cutoff;
            maskRestored = false;
            blendRescued = false;
            maxAlpha = 0;
            zCovered = zSemi = 0;
            bool inspectMask = alpha == "MASK" && !resolution.custom && bakedPixels != null;
            bool checkZWriteBinaryMask = resolution.softAlphaDemotedFromMask &&
                !resolution.animatedColor && bakedPixels != null &&
                FloatOf(material, "_ZWrite", 0) > 0.5f && material.renderQueue < 2900;
            if (checkZWriteBinaryMask && MaterialAlphaPolicy.BinaryAlphaSuitable(
                bakedPixels, out zCovered, out zSemi))
            {
                alpha = "MASK";
                cutoff = MaterialAlphaPolicy.DefaultCutoff;
                maskRestored = true;
            }
            if (inspectMask && MaterialAlphaPolicy.MaskHidesEverything(
                bakedPixels, cutoff, out maxAlpha))
            {
                alpha = "BLEND";
                blendRescued = true;
            }
            bool transparentWithZWrite = alpha == "BLEND" && resolution.sourceSoftBlend &&
                SourceWritesTransparentDepth(material);
            return new MaterialRenderingState(alpha, transparentWithZWrite);
        }

        // One final state per material drives both the queue ranking and the JSON fields.
        // Add() stores the state after the baked-pixel rescues; provisional states let the
        // plan see materials that have not been written yet. If a rescue changes a state,
        // the plan is rebuilt and already-emitted material JSON is patched, so the ranking
        // can never disagree with the output.
        // VRM 1.0 writes these fields directly. VRM 0.x carries the same two fields in the
        // same intermediate VRMC_materials_mtoon object; Vrm0Compatibility.MaterialProperties
        // reads them into MToon0 _BlendMode/_ZWrite/renderQueue and StripVrm1MaterialExtensions
        // removes the extension before the final VRM0 JSON is written.
        private void EnsureMToonRenderQueuePlan()
        {
            if (mtoonRenderQueuePlanBuilt) return;
            mtoonRenderQueuePlanBuilt = true;
            mtoonRenderQueueOffsets = new Dictionary<Material, int>();
            mtoonRenderQueueCompressed = new HashSet<Material>();
            mtoonQueueDiagnostics = new HashSet<string>();
            mtoonFinalRenderingStates ??= new Dictionary<Material, MaterialRenderingState>();
            mtoonProvisionalRenderingStates = new Dictionary<Material, MaterialRenderingState>();
            if (!options.forceMToon) return;
            mtoonOutputMaterials = CollectOutputMaterials();
            foreach (var material in mtoonOutputMaterials)
            {
                if (mtoonFinalRenderingStates.ContainsKey(material)) continue;
                mtoonProvisionalRenderingStates[material] = ResolveProvisionalRenderingState(material);
            }
            RebuildMToonRenderQueuePlan();
        }

        private List<Material> CollectOutputMaterials()
        {
            var result = new List<Material>();
            if (!avatar) return result;
            var seen = new HashSet<Material>();
            foreach (var renderer in avatar.GetComponentsInChildren<Renderer>(true))
            {
                if (!renderer || !renderer.enabled || !renderer.gameObject.activeInHierarchy) continue;
                var mesh = AvatarAnalyzer.MeshOf(renderer);
                if (!mesh) continue;
                var slots = renderer.sharedMaterials;
                int subMeshCount = mesh.subMeshCount;
                for (int sub = 0; sub < subMeshCount; sub++)
                {
                    // VrmExporter skips empty submeshes and never reads a slot beyond
                    // sharedMaterials.Length; ranking must use the same primitive set.
                    if (mesh.GetIndexCount(sub) == 0) continue;
                    var material = sub < slots.Length ? slots[sub] : null;
                    if (!material || !seen.Add(material)) continue;
                    result.Add(material);
                }
            }
            return result;
        }

        private MaterialRenderingState ResolveProvisionalRenderingState(Material material)
        {
            var rule = options.materialRules?.FirstOrDefault(x => x != null && x.material == material);
            bool animatedColor = ExpressionMaterialSupport.IsAnimated(avatar, options, material);
            string inherited = SourceAlphaMode(material, rule);
            var resolution = ResolveAlphaResolution(material, rule, inherited, false,
                animatedColor, null, false);
            return FinalizeRenderingState(material, resolution, null,
                out _, out _, out _, out _, out _, out _);
        }

        private void RegisterFinalRenderingState(Material material, MaterialRenderingState state)
        {
            if (!options.forceMToon) return;
            mtoonFinalRenderingStates ??= new Dictionary<Material, MaterialRenderingState>();
            var previous = GetRenderingState(material);
            bool included = mtoonOutputMaterials == null || mtoonOutputMaterials.Contains(material);
            mtoonFinalRenderingStates[material] = state;
            mtoonProvisionalRenderingStates?.Remove(material);
            if (!mtoonRenderQueuePlanBuilt) return;
            bool changed = !previous.HasValue ||
                previous.Value.alphaMode != state.alphaMode ||
                previous.Value.transparentWithZWrite != state.transparentWithZWrite ||
                !included;
            if (!included && state.alphaMode == "BLEND")
            {
                mtoonOutputMaterials ??= new List<Material>();
                mtoonOutputMaterials.Add(material);
            }
            if (changed) RebuildMToonRenderQueuePlan();
        }

        private void RegisterCachedRenderingState(Material material, JObject json)
        {
            if (json == null) return;
            string alpha = (string)json["alphaMode"];
            if (alpha == null) return;
            bool zWrite = false;
            if (json["extensions"]?["VRMC_materials_mtoon"] is JObject toon &&
                toon["transparentWithZWrite"] != null)
                zWrite = (bool)toon["transparentWithZWrite"];
            RegisterFinalRenderingState(material, new MaterialRenderingState(alpha, zWrite));
        }

        private MaterialRenderingState? GetRenderingState(Material material)
        {
            if (mtoonFinalRenderingStates != null &&
                mtoonFinalRenderingStates.TryGetValue(material, out var finalState))
                return finalState;
            if (mtoonProvisionalRenderingStates != null &&
                mtoonProvisionalRenderingStates.TryGetValue(material, out var provisional))
                return provisional;
            return null;
        }

        private void RebuildMToonRenderQueuePlan()
        {
            mtoonRenderQueueOffsets.Clear();
            mtoonRenderQueueCompressed.Clear();
            var entries = new List<(Material material, int queue, bool zWrite)>();
            var seen = new HashSet<Material>();
            if (mtoonOutputMaterials != null)
                foreach (var material in mtoonOutputMaterials)
                {
                    if (!material || !seen.Add(material)) continue;
                    var state = GetRenderingState(material);
                    if (!state.HasValue || state.Value.alphaMode != "BLEND") continue;
                    entries.Add((material, EffectiveRenderQueue(material),
                        state.Value.transparentWithZWrite));
                }
            if (mtoonFinalRenderingStates != null)
                foreach (var pair in mtoonFinalRenderingStates)
                {
                    if (pair.Value.alphaMode != "BLEND" || !seen.Add(pair.Key)) continue;
                    entries.Add((pair.Key, EffectiveRenderQueue(pair.Key),
                        pair.Value.transparentWithZWrite));
                }
            var zWriteQueues = entries.Where(x => x.zWrite).Select(x => x.queue)
                .Distinct().OrderBy(x => x).ToList();
            var blendQueues = entries.Where(x => !x.zWrite).Select(x => x.queue)
                .Distinct().OrderBy(x => x).ToList();
            foreach (var entry in entries)
            {
                var queues = entry.zWrite ? zWriteQueues : blendQueues;
                int rank = queues.IndexOf(entry.queue);
                if (rank < 0) rank = 0;
                mtoonRenderQueueOffsets[entry.material] = CompressTransparentRenderQueueOffset(
                    rank, queues.Count, entry.zWrite);
                if (MToonQueueNeedsCompression(queues.Count))
                    mtoonRenderQueueCompressed.Add(entry.material);
            }
            AddMToonQueueDiagnostics(entries, zWriteQueues, blendQueues);
            PatchEmittedRenderQueueFields();
        }

        private void AddMToonQueueDiagnostics(
            List<(Material material, int queue, bool zWrite)> entries,
            List<int> zWriteQueues, List<int> blendQueues)
        {
            if (report == null) return;
            foreach (var group in new[] { zWriteQueues, blendQueues })
            {
                if (!MToonQueueNeedsCompression(group.Count)) continue;
                foreach (var entry in entries.Where(x => x.zWrite == (group == zWriteQueues)))
                    AddMToonQueueDiagnostic(entry.material, "MTOON_RENDER_QUEUE_COMPRESSED",
                        Severity.Warning,
                        $"半透明の元QueueがMToonの10段を超えるため、相対順を保ったまま詰めて " +
                        $"renderQueueOffsetNumber={mtoonRenderQueueOffsets[entry.material]} を出力しました。" +
                        "重なった半透明の前後関係を確認してください。");
                var byOffset = entries.Where(x => x.zWrite == (group == zWriteQueues))
                    .GroupBy(x => mtoonRenderQueueOffsets[x.material]);
                foreach (var offsetGroup in byOffset)
                {
                    var queues = offsetGroup.Select(x => x.queue).Distinct().OrderBy(x => x).ToArray();
                    if (queues.Length <= 1) continue;
                    foreach (var entry in offsetGroup)
                        AddMToonQueueDiagnostic(entry.material, "MTOON_RENDER_QUEUE_COLLAPSED",
                            Severity.Warning,
                            $"10段への圧縮で元Queue {string.Join(", ", queues)} が同じ " +
                            $"renderQueueOffsetNumber={offsetGroup.Key} になりました。これらの材質間の前後関係は保持されません。");
                }
            }
            if (zWriteQueues.Count == 0 || blendQueues.Count == 0) return;
            int minBlend = blendQueues[0];
            int maxZWrite = zWriteQueues[zWriteQueues.Count - 1];
            if (minBlend >= maxZWrite) return;
            foreach (var entry in entries)
            {
                bool involved = entry.zWrite ? entry.queue > minBlend : entry.queue < maxZWrite;
                if (!involved) continue;
                AddMToonQueueDiagnostic(entry.material, "MTOON_RENDER_QUEUE_GROUP_REORDERED",
                    Severity.Info,
                    $"元Queue順ではZWriteなし材質（Queue {minBlend}）がZWriteあり材質（Queue {maxZWrite}）より先ですが、" +
                    "UniVRMはtransparentWithZWrite群を常に先に描画します。ZWrite群との前後関係が元と逆になります。");
            }
        }

        private void AddMToonQueueDiagnostic(Material material, string code, Severity severity,
            string message)
        {
            if (!material) return;
            string key = code + "|" + material.GetInstanceID();
            if (mtoonQueueDiagnostics == null) mtoonQueueDiagnostics = new HashSet<string>();
            if (!mtoonQueueDiagnostics.Add(key)) return;
            report.Add(severity, code, material.name, message);
        }

        private void PatchEmittedRenderQueueFields()
        {
            if (!options.forceMToon) return;
            foreach (var pair in materialIds)
            {
                int id = pair.Value;
                if (id < 0 || id >= glb.Materials.Count) continue;
                if (!(glb.Materials[id] is JObject materialJson)) continue;
                var state = GetRenderingState(pair.Key);
                if (!state.HasValue) continue;
                int offset = 0;
                if (mtoonRenderQueueOffsets != null)
                    mtoonRenderQueueOffsets.TryGetValue(pair.Key, out offset);
                ApplyMToonRenderingFields(materialJson, state.Value, offset);
            }
        }

        private void ApplyMToonRenderingFields(JObject result, MaterialRenderingState state,
            int renderQueueOffset)
        {
            if (!(result["extensions"]?["VRMC_materials_mtoon"] is JObject toon)) return;
            if (state.alphaMode == "BLEND")
            {
                toon["transparentWithZWrite"] = state.transparentWithZWrite;
                toon["renderQueueOffsetNumber"] = renderQueueOffset;
            }
            else
            {
                toon.Remove("transparentWithZWrite");
                toon.Remove("renderQueueOffsetNumber");
            }
        }

        // VRM 0.x MToon has _LightColorAttenuation in its standard property range [0, 1].
        // lilToon's _MonochromeLighting greys the light with the RGB average, while MToon0
        // uses the maximum channel, so this is a bounded approximation, never an identity.
        // Only lilToon VRM0 exports use it; imported MToon and other shaders keep their
        // own values, and VRM 1.0 receives no VRM0-only transport data.
        internal static bool TryGetVrm0LightColorAttenuation(Material material, bool lil,
            VrmSpecVersion version, out float attenuation)
        {
            attenuation = 0f;
            if (!lil || version != VrmSpecVersion.Vrm0 || !material ||
                !material.HasProperty("_MonochromeLighting"))
                return false;
            float value = material.GetFloat("_MonochromeLighting");
            if (float.IsNaN(value) || float.IsInfinity(value)) return false;
            value = Mathf.Clamp01(value);
            if (value <= 0f) return false;
            attenuation = value;
            return true;
        }

        private static Vector2 ImportedMToonShading(Material material, MToonVersion version)
        {
            if (version == MToonVersion.Vrm0)
                return ConvertShadingFactors(FloatOf(material, "_ShadeShift", 0f),
                    FloatOf(material, "_ShadeToony", 0.9f), MToonVersion.Vrm0);
            if (version == MToonVersion.Vrm1)
                return ConvertShadingFactors(FloatOf(material, "_ShadingShiftFactor", 0f),
                    FloatOf(material, "_ShadingToonyFactor", 0.9f));
            bool modernShift = material.HasProperty("_ShadingShiftFactor");
            bool legacyShift = !modernShift && material.HasProperty("_ShadeShift");
            return ConvertShadingFactors(FloatOf(material,
                    modernShift ? "_ShadingShiftFactor" : "_ShadeShift", 0f),
                FloatOf(material,
                    material.HasProperty("_ShadingToonyFactor") ? "_ShadingToonyFactor" : "_ShadeToony", 0.9f),
                legacyShift ? MToonVersion.Vrm0 : MToonVersion.Vrm1);
        }

        private const bool EffectiveBakeLilToonColors = true;
        private const LilToonColorMode EffectiveLilToonColorMode = LilToonColorMode.PreserveShadeColor;

        public MaterialWriter(GlbBuilder b, VrmExportOptions o, AvatarReport r, GameObject root = null,
            bool beginTiming = true)
        {
            if (beginTiming) MaterialTiming.BeginExport();
            avatar = root;
            glb = b;
            options = o;
            report = r;
            OutlineFaces = new OutlineFaceSplitter(b, o, r);
        }
        internal OutlineFaceSplitter OutlineFaces { get; }
        internal IEnumerable<int> OutputIds(Material material)
        {
            int id = Add(material);
            yield return id;
            foreach (var copy in OutlineFaces.Copies)
                if (copy.Key == id) yield return copy.Value;
        }
        internal MaterialAtlasDescriptor DescribeForAtlas(Material material)
        {
            var d = new MaterialAtlasDescriptor { material = material, cutoff = MaterialAlphaPolicy.DefaultCutoff, sourceColor = Color.white };
            if (!material) { d.rejectionReason = "材質が未設定"; return d; }
            var rule = options.materialRules?.FirstOrDefault(x => x != null && x.material == material);
            bool custom = rule != null && rule.alphaMode != MaterialAlphaMode.Inherit;
            bool automatic = !custom && options.autoHairCutout && HairMaterialPolicy.Candidate(avatar, material);
            // The automatic decision requires the baked alpha histogram; do not group
            // these materials before the individual export has evaluated it.
            if (automatic) { d.rejectionReason = "髪の透明度を個別に判定"; return d; }
            d.resetAlpha = automatic || (custom && rule.alphaMode != MaterialAlphaMode.Source && rule.resetColorAlpha);
            string tag = material.GetTag("RenderType", false, "");
            string inherited = MaterialAlphaPolicy.Resolve(LilShaderIdentity.NameOf(material), tag,
                (int)FloatOf(material, "_TransparentMode", 0));
            bool mtoonMaterial = ImportedMToonVersion(material) != MToonVersion.None;
            if (mtoonMaterial && material.HasProperty("_AlphaMode"))
                inherited = Mathf.RoundToInt(FloatOf(material, "_AlphaMode", 0)) == 1 ? "MASK" :
                    Mathf.RoundToInt(FloatOf(material, "_AlphaMode", 0)) == 2 ? "BLEND" : "OPAQUE";
            d.alpha = custom ? (rule.alphaMode == MaterialAlphaMode.Cutout ? "MASK" : rule.alphaMode == MaterialAlphaMode.Transparent ? "BLEND" : rule.alphaMode == MaterialAlphaMode.Source ? inherited : "OPAQUE") : automatic ? "MASK" : inherited;
            float rawCutoff = automatic ? options.hairCutoff : custom && rule.alphaMode == MaterialAlphaMode.Cutout
                ? rule.cutoff : FloatOf(material, "_Cutoff", MaterialAlphaPolicy.DefaultCutoff);
            d.cutoff = MaterialAlphaPolicy.NormalizeCutoff(rawCutoff);
            d.doubleSided = (custom && rule.alphaMode != MaterialAlphaMode.Source && rule.doubleSided) ||
                (mtoonMaterial && material.HasProperty("_DoubleSided") ? FloatOf(material, "_DoubleSided", 0) > .5f : FloatOf(material, "_Cull", 2) == 0);
            bool lil = LilToonBaker.IsLilToon(material);
            bool importedMToon = !lil && mtoonMaterial;
            d.ignoreVertexColor = lil;
            d.bakeLilToon = EffectiveBakeLilToonColors && lil;
            var shading = ImportedMToonShading(material, ImportedMToonVersion(material));
            d.shadingShift = shading.x;
            d.shadingToony = shading.y;
            d.sourceColor = material.HasProperty("_Color") ? material.GetColor("_Color") : Color.white;
            if (d.resetAlpha) d.sourceColor.a = 1;
            d.usesTexture = material.HasProperty("_MainTex") && material.GetTexture("_MainTex");
            d.activeNormal = !options.omitNormalMaps && ActiveNormalMap(material, lil);
            d.normalScale = d.activeNormal ? FloatOf(material, "_BumpScale", 1) : 1f;

            if (ExpressionMaterialSupport.IsAnimated(avatar, options, material)) { d.rejectionReason="表情で色・透明度が変化する材質"; return d; }
            if(rule!=null && rule.baseBrightness!=1){d.rejectionReason="明るさ個別調整を保持";return d;}
            if (lil && OutlineWriter.HasOutline(material)) d.rejectionReason = "Outline materials are kept separate to preserve their width mask";
            else if (importedMToon) d.rejectionReason = "既存MToonの影と設定を保持";
            else if (!lil && (ExtendedShaderReader.DetectFamily(material) == ExtendedShaderFamily.Poiyomi ||
                              ExtendedShaderReader.DetectFamily(material) == ExtendedShaderFamily.Uts))
                d.rejectionReason = "専用シェーダーリーダーの影・リム・輪郭を保持";
            else if (!options.forceMToon) d.rejectionReason = "MToon変換OFF";
            else if (lil && !EffectiveBakeLilToonColors) d.rejectionReason = "lilToon色ベイクOFF";
            else if (lil && EffectiveLilToonColorMode != LilToonColorMode.WhiteShadeBlackRim) d.rejectionReason = "影色個別テクスチャを使用する変換モード";
            else if (material.HasProperty("_MainTex") && material.GetTexture("_MainTex") && !(material.GetTexture("_MainTex") is Texture2D)) d.rejectionReason = "MainTexがTexture2Dではない";
            else if (material.HasProperty("_MainTex") && (material.GetTextureScale("_MainTex") != Vector2.one || material.GetTextureOffset("_MainTex") != Vector2.zero)) d.rejectionReason = "MainTexのTiling/Offsetが標準値ではない";
            else if (ActiveEmission(material, lil)) d.rejectionReason = "Emission使用材質は安全優先で個別保持";
            else if (options.exportMatcap && MatcapWriter.HasAny(material)) d.rejectionReason = "MatCap使用材質は視線追従を保持するため個別出力";
            else if (LilRimApproximation.HasExportableRimLight(material, options) ||
                     LilRimApproximation.HasExportableRimShade(material, options) ||
                     LilRimApproximation.HasExportableBacklight(material, options)) d.rejectionReason = "リム・バックライト再現材質は個別出力";
            else if (d.sourceColor.r < 0 || d.sourceColor.g < 0 || d.sourceColor.b < 0 || d.sourceColor.r > 1 || d.sourceColor.g > 1 || d.sourceColor.b > 1) d.rejectionReason = "HDR/負の基本色";

            d.groupKey = d.alpha + ":" + Mathf.RoundToInt(d.cutoff * 10000) + ":" + (d.doubleSided ? "2" : "1") + ":" +
                (d.ignoreVertexColor ? "I" : "C") + ":" + Mathf.RoundToInt(d.shadingShift * 10000) + ":" + Mathf.RoundToInt(d.shadingToony * 10000);
            // 上限優先ではTransparentだけを分離し、Opaque/Cutoutは共通MASKへ正規化できる。
            // Cutoff差はアトラス画像のalphaを0/1へ焼き直して吸収し、Cull差は両面側へ寄せる。
            string alphaFamily = d.alpha == "BLEND" ? "BLEND" : "SOLID_MASK";
            d.relaxedGroupKey = alphaFamily + ":" + (d.ignoreVertexColor ? "I" : "C");
            return d;
        }

        private static bool ActiveNormalMap(Material m, bool lil) => m.HasProperty("_BumpMap") && m.GetTexture("_BumpMap") && (!lil || FloatOf(m, "_UseBumpMap", 0) != 0);
        private static bool ActiveEmission(Material m, bool lil)
        {
            if (lil) return LilEmissionBaker.Active(m);
            var map = m.HasProperty("_EmissionMap") ? m.GetTexture("_EmissionMap") : null;
            var c = ColorOf(m, "_EmissionColor", Color.black);
            return map || Mathf.Max(c.r, Mathf.Max(c.g, c.b)) > 0.0001f;
        }
        private bool HairMaskDecision(Material material, string inherited)
        {
            if (inherited == "OPAQUE")
            {
                report.Add(Severity.Info, "HAIR_ALPHA_DECISION", material.name, "source=OPAQUE; MASK=false; histogram=not applicable");
                return false;
            }
            if (LilToonBaker.IsLilToon(material))
                MaterialTiming.MarkMaterialForDuplicateBake(material);
            Color32[] pixels;
            if (LilToonBaker.IsLilToon(material))
            {
                var bytes = LilToonBaker.Png(material, options.maxTextureSize, null, false, inherited, null, false);
                if (!MaterialTiming.TryGetPixels(bytes, out pixels, out _, out _))
                    throw new InvalidOperationException("髪のAlpha画像を読み戻せません: " + material.name);
            }
            else if (material.mainTexture)
            {
                var raw = TextureEncoder.ReadPixels(material.mainTexture, options.maxTextureSize, false, out _, out _);
                float a = Mathf.Clamp01(ColorOf(material, "_Color", Color.white).a);
                if (a < 0.9999f)
                {
                    pixels = (Color32[])raw.Clone();
                    for (int i = 0; i < pixels.Length; i++) pixels[i].a = (byte)Mathf.RoundToInt(pixels[i].a * a);
                }
                else pixels = raw;
            }
            else pixels = new[] { (Color32)ColorOf(material, "_Color", Color.white) };
            bool suitable = MaterialAlphaPolicy.HairMaskSuitable(inherited, pixels, out int covered, out int semi);
            report.Add(Severity.Info, "HAIR_ALPHA_DECISION", material.name,
                $"source={inherited}; covered={covered}; semi={semi}; semiFraction={(covered == 0 ? 0 : (float)semi / covered):F4}; MASK={suitable}");
            return suitable;
        }

        public int Add(Material material)
        {
            if (!material)
            {
                if (fallback < 0)
                {
                    fallback = glb.Materials.Count;
                    glb.Materials.Add(new JObject { ["name"] = "Unassigned",
                                                    ["pbrMetallicRoughness"] =
                                                        new JObject { ["metallicFactor"] = 0,
                                                                      ["roughnessFactor"] = 1 } });
                }
                if (options.forceMToon)
                    glb.Materials[fallback]["extensions"] = new JObject { ["VRMC_materials_mtoon"] = new JObject {
                        ["specVersion"] = "1.0", ["shadeColorFactor"] = new JArray(1, 1, 1), ["parametricRimColorFactor"] = new JArray(0, 0, 0) } };
                return fallback;
            }
            if (materialIds.TryGetValue(material, out var id))
                return id;
            SupportDiagnostics.SetStage("export/material-" + glb.Materials.Count);
            if (MaterialAtlasOptimizer.TryAddCachedMaterial(material, avatar, options, report, glb, out var cachedId))
            {
                materialIds[material] = cachedId;
                if (cachedId >= 0 && cachedId < glb.Materials.Count)
                    RegisterCachedRenderingState(material, glb.Materials[cachedId] as JObject);
                if (mtoonRenderQueuePlanBuilt || cachedId >= 0 && cachedId < glb.Materials.Count &&
                    string.Equals((string)glb.Materials[cachedId]["alphaMode"], "BLEND",
                        StringComparison.Ordinal))
                    EnsureMToonRenderQueuePlan();
                return cachedId;
            }
            var rule = options.materialRules?.FirstOrDefault(x => x != null && x.material == material);
            if (rule != null && !System.Enum.IsDefined(typeof(MaterialAlphaMode), rule.alphaMode))
                throw new System.InvalidOperationException(material.name + ": 透過方式が不正です。");
            bool custom = rule != null && rule.alphaMode != MaterialAlphaMode.Inherit;
            bool lil = LilToonBaker.IsLilToon(material);
            var importedMtoonVersion = lil ? MToonVersion.None : ImportedMToonVersion(material);
            bool importedMToon = importedMtoonVersion != MToonVersion.None;
            ExtendedShaderData extendedData = !lil && !importedMToon &&
                ExtendedShaderReader.TryRead(material, out var readExtended)
                ? readExtended
                : null;
            bool animatedColor = ExpressionMaterialSupport.IsAnimated(avatar, options, material);
            bool automatic = !custom && options.autoHairCutout && HairMaterialPolicy.Candidate(avatar, material);
            string tag = material.GetTag("RenderType", false, "");
            string inherited = extendedData != null
                ? extendedData.alphaMode
                : MaterialAlphaPolicy.Resolve(LilShaderIdentity.NameOf(material), tag,
                    (int)FloatOf(material, "_TransparentMode", 0));
            if (importedMToon && material.HasProperty("_AlphaMode"))
                inherited = Mathf.RoundToInt(FloatOf(material, "_AlphaMode", 0)) == 1 ? "MASK" :
                    Mathf.RoundToInt(FloatOf(material, "_AlphaMode", 0)) == 2 ? "BLEND" : "OPAQUE";
            if (automatic) { using (MaterialTiming.Measure("hairMask")) automatic = !animatedColor && HairMaskDecision(material, inherited); }
            var alphaResolution = ResolveAlphaResolution(material, rule, inherited, automatic,
                animatedColor, extendedData, true);
            if (ShouldForceHairBlend(custom, options.autoHairCutout,
                    HairMaterialPolicy.Candidate(avatar, material), automatic, animatedColor, inherited))
                alphaResolution = new MaterialAlphaResolution(alphaResolution.inherited, custom,
                    alphaResolution.resetAlpha, animatedColor, alphaResolution.softAlphaDemotedFromMask,
                    true, "BLEND", alphaResolution.rawCutoff, alphaResolution.cutoff);
            bool resetAlpha = alphaResolution.resetAlpha;
            string alpha = alphaResolution.alpha;
            float cutoff = alphaResolution.cutoff;
            // The source material used soft alpha (including the lilToon TransparentCutout
            // repair above). Depth writing is only transported for that case; an opaque
            // material whose alpha became animated should not start hiding other layers.
            bool bake = EffectiveBakeLilToonColors && lil;
            if (importedMToon)
                report.Add(Severity.Info, "MATERIAL_IMPORTED_MTOON", material.name,
                    "UniVRM MToonの材質値を読み取り、テクスチャを再ベイクせず出力します。");
            else if (lil)
            {
                report.Add(Severity.Info, "MATERIAL_LILTOON_CONVERTED", material.name,
                    "lilToonの色と影をベイクしてVRM用マテリアルへ変換します。");
                var own = LilShaderIdentity.ChangedOwnProperties(material);
                if (own.Count > 0)
                    report.Add(Severity.Warning, "LILTOON_DERIVATIVE_FEATURES", material.name,
                        "lilToonを拡張したシェーダーの独自機能は再現していません。標準のlilToonの設定だけを変換しました（使われている独自の設定: " +
                        string.Join(", ", own.Take(5)) + (own.Count > 5 ? $" ほか{own.Count - 5}件" : "") + "）。");
            }
            else if (extendedData != null)
            {
                string approxNote = extendedData.approximations != null && extendedData.approximations.Count > 0
                    ? " (" + string.Join("; ", extendedData.approximations) + ")"
                    : "";
                report.Add(Severity.Info, ExtendedShaderReader.GetFindingCode(extendedData.family), material.name,
                    $"{extendedData.familyLabel} 専用リーダーで材質値をVRM用マテリアルへ変換しました{approxNote}。");
            }
            else
                report.Add(Severity.Info, "MATERIAL_OTHER_CONVERTED", material.name,
                    "元シェーダーの対応する標準値をVRM用マテリアルへ変換します。特殊なシェーダー効果は確認してください。");
            var color = bake && !animatedColor ? Color.white
                : extendedData != null ? extendedData.baseColor
                : ColorOf(material, "_Color", Color.white).linear;
            // Validate the public rule before the exported factors are initialized. The
            // Range attribute does not constrain code-assigned values, so a NaN must not
            // survive into baseColorFactor when the lighting fit is skipped (F-009).
            float brightness = rule != null
                ? NormalizeBaseBrightness(rule.baseBrightness)
                : 1f;
            if (rule != null && !LightingFit.IsFinite(rule.baseBrightness))
                report.Add(Severity.Warning, "LILTOON_LIGHTING_BRIGHTNESS_INVALID", material.name,
                    "材質の明るさ設定（baseBrightness）が有限値ではないため、1.0として扱いました。");
            color = ApplyBaseBrightness(color, brightness);
            if (resetAlpha) color.a = 1;
            var pbr =
                new JObject { ["baseColorFactor"] = new JArray(color.r, color.g, color.b, color.a),
                              ["metallicFactor"] = 0, ["roughnessFactor"] = 1 };
            JObject main;
            byte[] bakedMain = null;
            byte[] bakedShade = null;
            byte[] rimShadeMultiplyPng = null;
            byte[] rimShadeMatcapPng = null;
            bool rimShadeApplied = false;
            byte[] emissionPng = null;float emissionStrength = 1;
            Color[] surfaceFactors = null;int surfaceWidth = 0,surfaceHeight = 0;
            LightLimitFit? lightLimitFit = null;
            LightMinimumApproximation? lightMinimumFit = null;
            LightingFit.Result? lightingFit = null;
            LilShadowBands.Result? shadowBands = null;
            float lightLimit = float.PositiveInfinity;
            float lightMin = FloatOf(material, "_LightMinLimit", 0.05f);
            bool prioritizeBrightLighting = false;
            bool matcapExportable = lil && options.forceMToon && options.exportMatcap &&
                MatcapWriter.ExportsLilMatcap(material, options);
            bool firstMatcapStatic = false, secondMatcapStatic = false;
            MaterialRenderingState finalRendering = default;
            bool hasFinalRendering = false;
            Color32[] bakedPixelsForFallback = null;
            int bakedPixelsWidth = 0, bakedPixelsHeight = 0;
            // lilToon's MatCap/Rim/Emission MainStrength use fd.albedo, which is saved
            // before Reflection applies the metallic diffuse attenuation. Keep the
            // pre-attenuation albedo for MatCap evaluation and MatcapWriter.Write.
            byte[] matcapAlbedoPng = null;
            Color32[] matcapAlbedoPixels = null;
            int matcapAlbedoWidth = 0, matcapAlbedoHeight = 0;
            bool metallicAttenuated = false;
            LilShadowBands.Result ShadowBands()
            {
                if (!shadowBands.HasValue) shadowBands = LilShadowBands.Resolve(material);
                return shadowBands.Value;
            }
            if (bake)
            {
                var mainTexture = material.GetTexture("_MainTex");
                bakedMain = ExpressionMaterialSupport.BakeBase(material, animatedColor,
                    options.maxTextureSize, report, resetAlpha, alpha, cutoff, false);
                matcapAlbedoPng = bakedMain;
                bool hasBakedPixels = false;
                if (bakedMain != null)
                {
                    // A thrown decoder failure is treated the same as a false result so
                    // the report can identify the material instead of aborting the export.
                    try
                    {
                        hasBakedPixels = MaterialTiming.TryGetPixels(bakedMain,
                            out bakedPixelsForFallback, out bakedPixelsWidth,
                            out bakedPixelsHeight);
                    }
                    catch (Exception)
                    {
                        bakedPixelsForFallback = null;
                        bakedPixelsWidth = 0;
                        bakedPixelsHeight = 0;
                    }
                }
                if (hasBakedPixels)
                {
                    matcapAlbedoPixels = bakedPixelsForFallback;
                    matcapAlbedoWidth = bakedPixelsWidth;
                    matcapAlbedoHeight = bakedPixelsHeight;
                    if (lil && FloatOf(material, "_UseReflection", 0) != 0 &&
                        FloatOf(material, "_Metallic", 0) > 0f)
                    {
                        // Keep the cached decoded pixels immutable; attenuation edits its own copy.
                        bakedPixelsForFallback = (Color32[])bakedPixelsForFallback.Clone();
                        int metallicChanged = LilToonBaker.ApplyMetallicDiffuseAttenuation(
                            bakedPixelsForFallback, bakedPixelsWidth, bakedPixelsHeight,
                            material, options.maxTextureSize);
                        if (metallicChanged > 0)
                        {
                            metallicAttenuated = true;
                            bakedMain = MaterialTiming.EncodeToPng(bakedPixelsForFallback,
                                bakedPixelsWidth, bakedPixelsHeight, false);
                            var metallicMap = material.HasProperty("_MetallicGlossMap")
                                ? material.GetTexture("_MetallicGlossMap") : null;
                            string glossNote = metallicMap is Texture2D
                                ? $"MetallicGlossMap={metallicMap.name} で画素ごとに乗算。"
                                : metallicMap ? "MetallicGlossMapがTexture2Dではないため一様係数で近似。"
                                : "MetallicGlossMapなし（一様係数）。";
                            report.Add(Severity.Info, "LILTOON_METALLIC_DIFFUSE_ATTENUATED", material.name,
                                $"Reflection有効時のMetallic={FloatOf(material, "_Metallic", 0):F3} により" +
                                $"基本色を (1 - Metallic) 倍へ減衰しました。{glossNote} 変更画素 {metallicChanged}。");
                        }
                    }
                }
                finalRendering = FinalizeRenderingState(material, alphaResolution,
                    hasBakedPixels ? bakedPixelsForFallback : null,
                    out float finalCutoff, out bool maskRestored, out bool blendRescued,
                    out byte maxAlpha, out int zCovered, out int zSemi);
                hasFinalRendering = true;
                if (maskRestored)
                    report.Add(Severity.Info, "LILTOON_ZWRITE_CUTOUT_RESTORED", material.name,
                        $"lilToon Transparent (_ZWrite=1, Queue={material.renderQueue}) の有効画素のうち半透明が {zSemi}/{zCovered} ({(zCovered > 0 ? 100f * zSemi / zCovered : 0f):F1}%) とほぼ二値のため、深度バッファ描画を保つよう MASK (Cutoff {finalCutoff:F1}) へ復元しました。");
                if (blendRescued)
                    report.Add(Severity.Warning, "MASK_WOULD_HIDE_MATERIAL", material.name,
                        $"Cutoff {cutoff:F3} 以上の画素がなく（最大Alpha {maxAlpha}/255）、MASKでは全面が不可視になるためBLENDで出力します。");
                alpha = finalRendering.alphaMode;
                cutoff = finalCutoff;
                lightLimit = FloatOf(material, "_LightMaxLimit", float.PositiveInfinity);
                prioritizeBrightLighting = lil && options.UseLegacyLilToonLightLimitFit;
                bool fitLightLimit = ShouldCompensateLightLimit(options, lil, lightLimit,
                    FloatOf(material, "_AsUnlit", 0), bakedMain != null);
                if (fitLightLimit && hasBakedPixels)
                    lightLimitFit = FitLightLimit(
                        SampleLinearAlbedo(bakedPixelsForFallback, bakedPixelsWidth, bakedPixelsHeight,
                            color, alpha == "OPAQUE"), lightLimit, prioritizeBrightLighting);
                else if (fitLightLimit && bakedMain != null)
                    report.Add(Severity.Warning, "LILTOON_LIGHTING_FIT_BASE_DECODE_FAILED",
                        material.name,
                        "ベイク済み基本色PNGを読み取れなかったため、LightMax補正と3条件照明フィットを省略しました。");

                if (hasBakedPixels && lil &&
                    (MatcapWriter.HasAny(material) || FloatOf(material, "_UseReflection", 0) != 0))
                {
                    // Clone before in-place fallback mutations so cached decoded pixels
                    // or background deferred PNG encoders never observe mutated data.
                    bakedPixelsForFallback = (Color32[])bakedPixelsForFallback.Clone();
                    var evaluation = LilToonBaker.EvaluateLilMatcapLayers(material,
                        options.maxTextureSize, options.vrmVersion,
                        matcapAlbedoPixels ?? bakedPixelsForFallback,
                        matcapAlbedoPixels != null ? matcapAlbedoWidth : bakedPixelsWidth,
                        matcapAlbedoPixels != null ? matcapAlbedoHeight : bakedPixelsHeight);
                    Color32[] fallbackAlbedo = metallicAttenuated ? matcapAlbedoPixels : null;
                    if (matcapExportable)
                    {
                        var weakSelection = new LilToonBaker.SpecialColorFallbackSelection
                        {
                            matcap1 = evaluation.firstWeak && evaluation.firstStaticCapable,
                            matcap2 = evaluation.secondWeak && evaluation.secondStaticCapable,
                            reflection = false,
                            requireFullCoverage = true,
                            reportUnresolved = false
                        };
                        if (weakSelection.matcap1 || weakSelection.matcap2)
                        {
                            var weakResult = LilToonBaker.ApplySpecialColorFallback(
                                bakedPixelsForFallback, bakedPixelsWidth, bakedPixelsHeight,
                                material, options.maxTextureSize, report, weakSelection, fallbackAlbedo);
                            firstMatcapStatic = weakSelection.matcap1 && weakResult.matcap1Applied;
                            secondMatcapStatic = weakSelection.matcap2 && weakResult.matcap2Applied;
                            if (weakResult.changedTotal > 0)
                                bakedMain = MaterialTiming.EncodeToPng(bakedPixelsForFallback,
                                    bakedPixelsWidth, bakedPixelsHeight, false);
                        }
                        if (FloatOf(material, "_UseReflection", 0) != 0)
                        {
                            var reflectionSelection = new LilToonBaker.SpecialColorFallbackSelection
                            {
                                matcap1 = false, matcap2 = false, reflection = true,
                                requireFullCoverage = false,
                                // A metallic-attenuated black diffuse is intentional, not an unresolved base.
                                reportUnresolved = !metallicAttenuated
                            };
                            var reflectionResult = LilToonBaker.ApplySpecialColorFallback(
                                bakedPixelsForFallback, bakedPixelsWidth, bakedPixelsHeight,
                                material, options.maxTextureSize, report, reflectionSelection, fallbackAlbedo);
                            if (reflectionResult.changedTotal > 0)
                                bakedMain = MaterialTiming.EncodeToPng(bakedPixelsForFallback,
                                    bakedPixelsWidth, bakedPixelsHeight, false);
                        }
                    }
                    else
                    {
                        var darkBaseSelection = new LilToonBaker.SpecialColorFallbackSelection
                        {
                            matcap1 = true, matcap2 = true, reflection = true,
                            requireFullCoverage = false,
                            averageOnMinorBlack = options.vrmVersion == VrmSpecVersion.Vrm0
                        };
                        var darkBaseResult = LilToonBaker.ApplySpecialColorFallback(
                            bakedPixelsForFallback, bakedPixelsWidth, bakedPixelsHeight,
                            material, options.maxTextureSize, report, darkBaseSelection, fallbackAlbedo);
                        if (darkBaseResult.changedTotal > 0)
                            bakedMain = MaterialTiming.EncodeToPng(bakedPixelsForFallback,
                                bakedPixelsWidth, bakedPixelsHeight, false);
                    }
                }

                if(LilEmissionBaker.Active(material))
                    emissionPng=LilEmissionBaker.Bake(material,options.maxTextureSize,report,out emissionStrength,bakedMain,
                        (f,w,h)=>{surfaceFactors=f;surfaceWidth=w;surfaceHeight=h;});
                var adjustedMain = LilEmissionBaker.AdjustSurface(bakedMain,material,surfaceFactors,surfaceWidth,surfaceHeight);
                if (!ReferenceEquals(adjustedMain, bakedMain))
                {
                    // The lighting fit must sample the texture that is actually exported.
                    // AdjustSurface re-encodes the surface factors into a new PNG, so the
                    // pixels captured before the call are stale.
                    bool decodedAdjusted = false;
                    try
                    {
                        decodedAdjusted = MaterialTiming.TryGetPixels(adjustedMain,
                            out var adjustedPixels, out int adjustedWidth,
                            out int adjustedHeight);
                        if (decodedAdjusted)
                        {
                            bakedPixelsForFallback = adjustedPixels;
                            bakedPixelsWidth = adjustedWidth;
                            bakedPixelsHeight = adjustedHeight;
                        }
                    }
                    catch (Exception)
                    {
                        decodedAdjusted = false;
                    }
                    if (!decodedAdjusted)
                    {
                        bakedPixelsForFallback = null;
                        bakedPixelsWidth = 0;
                        bakedPixelsHeight = 0;
                    }
                }
                bakedMain = adjustedMain;
                if (FloatOf(material, "_UseShadow", 0) != 0)
                    bakedShade = LilEmissionBaker.AdjustSurface(ExpressionMaterialSupport.BakeShade(material, animatedColor, bakedMain, options.maxTextureSize),material,surfaceFactors,surfaceWidth,surfaceHeight);
                if (options.forceMToon && options.vrmVersion == VrmSpecVersion.Vrm1 &&
                    options.approximateLilToonRimShade && options.exportMatcap && !animatedColor &&
                    LilRimApproximation.HasExportableRimShade(material, options))
                {
                    if (MatcapWriter.ExportsLilMatcap(material, options))
                        report.Add(Severity.Warning, "LILTOON_RIMSHADE_CONFLICT", material.name,
                            "既存の MatCap と競合するため、lilToon RimShade の近似を省略しました。");
                    else if (LilRimApproximation.TryApplyRimShadeInverted(material, bakedMain, bakedShade,
                        options.maxTextureSize, options.lilToonRimShadeStrength,
                        out var darkMain, out var darkShade, out rimShadeMultiplyPng, out rimShadeMatcapPng))
                    {
                        bakedMain = darkMain;
                        bakedShade = darkShade;
                        rimShadeApplied = true;
                    }
                }
                int bakedId = glb.Texture(bakedMain,
                    mainTexture ? Wrap(mainTexture.wrapModeU) : 10497,
                    mainTexture ? Wrap(mainTexture.wrapModeV) : 10497, 9729);
                main = new JObject { ["index"] = bakedId };
                ApplyUv(main, material, "_MainTex");
                report.Add(Severity.Info, "LILTOON_COLORS_BAKED", material.name,
                    "メイン色・第2/第3レイヤーを合成したPNGを埋め込みました。");
            }
            else main = extendedData != null && !string.IsNullOrEmpty(extendedData.baseTextureProperty)
                ? TextureInfo(material, extendedData.baseTextureProperty, false)
                : TextureInfo(material, material.HasProperty("_MainTex") ? "_MainTex" : "_BaseMap", false);
            if (!hasFinalRendering)
            {
                finalRendering = FinalizeRenderingState(material, alphaResolution, null,
                    out cutoff, out _, out _, out _, out _, out _);
                alpha = finalRendering.alphaMode;
                hasFinalRendering = true;
            }
            RegisterFinalRenderingState(material, finalRendering);
            if (alpha == "BLEND" && finalRendering.transparentWithZWrite &&
                SourceWritesDepthOnlyOnBackPass(material) && mtoonBackPassDepthReported.Add(material))
                report.Add(Severity.Info, "LILTOON_TWOPASS_DEPTH_APPROXIMATED", material.name,
                    "lilToon TwoPassの背面パスだけが深度を書き込む材質です。MToonは半透明材質全体の" +
                    "transparentWithZWriteとして近似するため、背面以外の深度も書き込みます。前後関係を確認してください。");
            if (main != null)
                pbr["baseColorTexture"] = main;
            if (lightLimitFit is LightLimitFit minimumLimitFit)
            {
                bool existingEmission = lil && LilEmissionBaker.Active(material);
                bool rimApproximation = lil &&
                    (rimShadeApplied ||
                     LilRimApproximation.HasExportableRimShade(material, options) ||
                     LilRimApproximation.HasExportableBacklight(material, options));
                bool unsupportedUv = main == null || !HasIdentityUv(main);
                bool canApproximate = ShouldApproximateLightMinimum(options, lil, bakedMain != null,
                    alpha, lightMin, FloatOf(material, "_AsUnlit", 0f),
                    FloatOf(material, "_MonochromeLighting", 0f), existingEmission, animatedColor,
                    rimApproximation, unsupportedUv);
                if (canApproximate)
                    lightMinimumFit = FitLightMinimum(lightMin, minimumLimitFit.scale);
                if (ShouldRunMultiLighting(prioritizeBrightLighting, bakedMain != null,
                    bakedPixelsForFallback != null))
                {
                    lightingFit = FitMultiLighting(material, color, alpha, cutoff,
                        bakedPixelsForFallback, bakedPixelsWidth, bakedPixelsHeight,
                        bakedShade, ShadowBands(), lightLimit, minimumLimitFit.scale,
                        lightMin, canApproximate, existingEmission, animatedColor,
                        rimApproximation);
                }
                else if (prioritizeBrightLighting && LightingFit.ThreeConditionFitEnabled &&
                    bakedMain != null && bakedPixelsForFallback == null)
                {
                    report.Add(Severity.Warning,
                        "LILTOON_LIGHTING_FIT_BASE_DECODE_FAILED", material.name,
                        "最終出力の基本色PNGを読み取れないため、3条件照明フィットを省略しました。");
                }
            }
            report.Add(Severity.Info, "EXPORT_MATERIAL_ALPHA", material.name,
                $"Shader {material.shader?.name} / RenderType {tag} → {alpha} / 色Alpha {ColorOf(material, "_Color", Color.white).a:F3} / Cutoff {cutoff:F3} / 色ベイク {bake} / 毛の自動判定 {automatic} / 明示指定 {custom} / 色Alphaリセット {resetAlpha}");
            var result = new JObject { ["name"] = material.name, ["pbrMetallicRoughness"] = pbr,
                                       ["alphaMode"] = alpha,
                                       ["doubleSided"] = (custom && rule.alphaMode != MaterialAlphaMode.Source && rule.doubleSided) ||
                                           (importedMToon && material.HasProperty("_DoubleSided") ? FloatOf(material, "_DoubleSided", 0) > .5f
                                           : extendedData != null ? extendedData.doubleSided : FloatOf(material, "_Cull", 2) == 0) };
            if (alpha == "MASK")
                result["alphaCutoff"] = cutoff;
            if (lil)
            {
                float lightMax = FloatOf(material, "_LightMaxLimit", 1f);
                float asUnlit = FloatOf(material, "_AsUnlit", 0f);
                float monochrome = FloatOf(material, "_MonochromeLighting", 0f);
                report.Add(Severity.Info, "LILTOON_LIGHTING_SOURCE", material.name,
                    $"LightMin={lightMin}, LightMax={lightMax}, AsUnlit={asUnlit}, Monochrome={monochrome}, 出力基本色倍率={brightness}。" +
                    "lilToon固有のMatCap・反射はMToonと同一にはなりません。" +
                    (options.vrmVersion == VrmSpecVersion.Vrm1
                        ? "VRM 1.0 MToonには照明色・照度下限・AsUnlitの等価フィールドがないため、" +
                          (prioritizeBrightLighting
                              ? "白飛び抑制（既定）のためLightMax<=1かつAsUnlit=0の材質を、暗所・通常・強照明の3条件で基本色・影色・必要なら小さな発光を同時にフィットします。既存発光・表情色アニメーション・RimShade/Backlight・Monochrome・UVごとの影境界マスクがある材質は旧補正へ戻し、理由を診断します。"
                              : "通常照明優先のためLightMax<1かつAsUnlit=0の場合のみ基本色・影色で補正します。") +
                          "LightMinは既存発光がなく、表情・RimShade/Backlight・UV変換のない安全な材質だけ標準発光で小さく近似します。"
                        : "VRM 0.x MToonには照明上限・照度下限・AsUnlitの等価フィールドがなく、Monochromeのみ_LightColorAttenuationへ近似します。これらの項目を補うための発光変更は行いません。"));
                // VRM 1.0 MToon has no light-color, lower-limit or unlit fields. Keep the
                // exported base/shade/emission values intact rather than inventing a tint.
                bool minimumApproximated = lightingFit is LightingFit.Result fitted
                    ? fitted.emissive > 0f
                    : lightMinimumFit is LightMinimumApproximation minimum && minimum.Applies;
                if (options.vrmVersion == VrmSpecVersion.Vrm1 &&
                    (Mathf.Abs(lightMin - 0.05f) > 0.0001f || monochrome > 0.0001f || asUnlit > 0.0001f))
                    report.Add(Severity.Info, "LILTOON_VRM1_LIGHTING_UNREPRESENTED", material.name,
                        $"VRM 1.0 MToonには照明色・照度下限・AsUnlitの等価フィールドがありません。" +
                        $"LightMin={lightMin:F3}（既定0.05）, Monochrome={monochrome:F3}, AsUnlit={asUnlit:F3}。" +
                        (minimumApproximated
                            ? "LightMinは安全条件を満たすため標準発光で小さく近似します。Monochrome・AsUnlit・照明色は近似しません。"
                            : "LightMinは候補条件を満たす場合だけ標準発光で小さく近似します。Monochrome・AsUnlit・照明色は近似しません。"));
                if (options.compensateLilToonLightLimit)
                {
                    if (options.vrmVersion == VrmSpecVersion.Vrm0)
                        report.Add(Severity.Info, "LILTOON_LIGHTING_SCOPE", material.name,
                            "VRM 0.x はMToon0互換変換へ合流するため、MToon10（VRM 1.0）を前提とした暗所・通常・強照明の3条件照明フィットは適用しません。" +
                            "既存のLightMax・Monochrome互換変換のみを使います。" +
                            LightingFit.ModelScopeDescription);
                    else if (prioritizeBrightLighting && lightMax > 1f)
                        report.Add(Severity.Info, "LILTOON_LIGHTING_SCOPE", material.name,
                            $"LightMax={lightMax:F3} (>1) は白飛び抑制の3条件照明フィット対象外です。" +
                            "この材質は既存の照明補正を通さず、元の基本色・影色を維持します。" +
                            LightingFit.ModelScopeDescription);
                }
            }
            if (lil)
            {
                bool rimLightHandled = false;
                bool backlightHandled = false;
                // Rim/Backlight/RimShade handling runs after MToon block is populated below; defer unsupported report until then.
            }
            if (lil && (FloatOf(material, "_UseMatCap", 0) != 0 || FloatOf(material, "_UseMatCap2nd", 0) != 0))
                report.Add(Severity.Info, "LILTOON_MATCAP_SOURCE", material.name,
                    $"MatCap1(use={FloatOf(material,"_UseMatCap",0)}, blend={FloatOf(material,"_MatCapBlend",0)}, mode={FloatOf(material,"_MatCapBlendMode",0)}) / " +
                    $"MatCap2(use={FloatOf(material,"_UseMatCap2nd",0)}, blend={FloatOf(material,"_MatCap2ndBlend",0)}, mode={FloatOf(material,"_MatCap2ndBlendMode",0)})。主色が黒一色の場合だけ代表色フォールバックを適用します。");
            if (lil && FloatOf(material, "_UseReflection", 0) != 0)
                report.Add(Severity.Info, "LILTOON_REFLECTION_SOURCE", material.name,
                    $"Reflection(use=1, smoothness={FloatOf(material,"_Smoothness",0)}, metallic={FloatOf(material,"_Metallic",0)}, mode={FloatOf(material,"_ReflectionBlendMode",1)})。黒い主色と色付き反射だけで着色する装飾は代表色へ固定します。");
            var normalPlan = LilNormalBlend.ResolvePlan(options.omitNormalMaps,
                FloatOf(material, "_UseBumpMap", 0) != 0,
                material.HasProperty("_BumpMap") && material.GetTexture("_BumpMap"),
                lil && material.HasProperty("_UseBump2ndMap") && FloatOf(material, "_UseBump2ndMap", 0) != 0,
                lil && material.HasProperty("_Bump2ndMap") && material.GetTexture("_Bump2ndMap"),
                lil ? LilNormalBlend.SecondMapUvMode(material) : 0);
            float normalScale = FloatOf(material, "_BumpScale", 1);
            JObject normal;
            using (MaterialTiming.Measure("normalMap"))
            if (normalPlan == LilNormalMapPlan.BakeCombined || normalPlan == LilNormalMapPlan.BakeSecondOnly)
            {
                if (LilNormalBlend.TryBake(material, options.maxTextureSize, out var bakedNormal, out var reason))
                {
                    normal = TextureInfo(bakedNormal);
                    normalScale = 1;
                    report.Add(Severity.Info, "LILTOON_BUMP2ND_BAKED", material.name,
                        $"main={bakedNormal.mainWidth}x{bakedNormal.mainHeight} scale={bakedNormal.mainScale:F3}; " +
                        $"second={bakedNormal.secondWidth}x{bakedNormal.secondHeight} scale={bakedNormal.secondScale:F3}; " +
                        $"output={bakedNormal.width}x{bakedNormal.height}; scaleMask={bakedNormal.scaleMaskName ?? "none"}.");
                }
                else
                {
                    report.Add(Severity.Warning, "LILTOON_BUMP2ND_SKIPPED", material.name, reason);
                    normal = LegacyNormalTextureInfo(material, lil);
                }
            }
            else
            {
                if (normalPlan == LilNormalMapPlan.SkipNonUv0)
                    report.Add(Severity.Warning, "LILTOON_BUMP2ND_SKIPPED", material.name,
                        "The second normal map uses a UV set other than UV0.");
                normal = normalPlan == LilNormalMapPlan.Omitted ? null : LegacyNormalTextureInfo(material, lil);
            }
            if (options.omitNormalMaps &&
                ((material.HasProperty("_BumpMap") && material.GetTexture("_BumpMap")) ||
                 (material.HasProperty("_Bump2ndMap") && material.GetTexture("_Bump2ndMap"))))
                report.Add(Severity.Info, "NORMAL_MAP_OMITTED", material.name,
                    "表示互換性の設定により法線マップだけを省略しました。基本色・透明度・頂点法線は保持します。");
            if (!lil && !options.omitNormalMaps && extendedData != null && normal == null &&
                !string.IsNullOrEmpty(extendedData.normalTextureProperty))
            {
                normal = TextureInfo(material, extendedData.normalTextureProperty, true);
                normalScale = extendedData.normalScale;
            }
            if (normal != null)
            {
                normal["scale"] = normalScale;
                result["normalTexture"] = normal;
            }
            float strength;
            var extensions = new JObject();
            if (lil && LilEmissionBaker.Active(material))
            {
                if(emissionPng==null)emissionPng = LilEmissionBaker.Bake(material, options.maxTextureSize, report, out emissionStrength);
                strength=emissionStrength;
                result["emissiveFactor"] = new JArray(1,1,1);
                result["emissiveTexture"] = new JObject { ["index"] = glb.Texture(emissionPng,10497,10497,9729) };
            }
            else if (!lil && extendedData != null && extendedData.hasEmission)
            {
                var emission = extendedData.emissionColor;
                strength = Mathf.Max(1, Mathf.Max(emission.r, Mathf.Max(emission.g, emission.b)));
                result["emissiveFactor"] = new JArray(emission.r / strength, emission.g / strength, emission.b / strength);
                var em = !string.IsNullOrEmpty(extendedData.emissionTextureProperty)
                    ? TextureInfo(material, extendedData.emissionTextureProperty, false)
                    : null;
                if (em != null) result["emissiveTexture"] = em;
            }
            else
            {
                var emission = !lil ? ColorOf(material,"_EmissionColor",Color.black) : Color.black;
                strength = Mathf.Max(1, Mathf.Max(emission.r,Mathf.Max(emission.g,emission.b)));
                result["emissiveFactor"] = new JArray(emission.r/strength,emission.g/strength,emission.b/strength);
                var em = !lil ? TextureInfo(material,"_EmissionMap",false) : null;
                if(em!=null) result["emissiveTexture"]=em;
            }
            if(strength>1) extensions["KHR_materials_emissive_strength"]=new JObject { ["emissiveStrength"]=strength };
            if (options.forceMToon)
            {
                bool mtoonColorClamped = false;
                bool enforceMToonColorRange = options.vrmVersion == VrmSpecVersion.Vrm1;
                // Both versions emit the transparent rendering plan into the intermediate
                // VRMC_materials_mtoon object. VRM 1.0 keeps it in the final file; VRM 0.x
                // converts it to MToon0 mode/queue in Vrm0Compatibility and then strips it.
                bool emitTransparentRendering = alpha == "BLEND";
                bool transparentWithZWrite = finalRendering.transparentWithZWrite;
                int renderQueueOffset = 0;
                if (emitTransparentRendering || mtoonRenderQueuePlanBuilt)
                    EnsureMToonRenderQueuePlan();
                if (emitTransparentRendering && mtoonRenderQueueOffsets != null &&
                    mtoonRenderQueueOffsets.TryGetValue(material, out int plannedOffset))
                    renderQueueOffset = plannedOffset;
                var shading = ImportedMToonShading(material, importedMtoonVersion);
                var toon =
                    new JObject { ["specVersion"] = "1.0",
                                  ["shadeColorFactor"] = new JArray(brightness, brightness, brightness),
                                  ["parametricRimColorFactor"] = new JArray(0, 0, 0),
                                  ["shadingShiftFactor"] = shading.x,
                                  ["shadingToonyFactor"] = shading.y,
                                  ["outlineWidthMode"] = "none" };
                if (emitTransparentRendering)
                {
                    // MToon1 definition: transparentWithZWrite only applies to BLEND and
                    // renderQueueOffsetNumber only works for BLEND. Emit both explicitly so
                    // the intent survives viewers that default the fields, and so the VRM0
                    // converter can map the same group and relative order into MToon0.
                    toon["transparentWithZWrite"] = transparentWithZWrite;
                    toon["renderQueueOffsetNumber"] = renderQueueOffset;
                }
                if (main != null) toon["shadeMultiplyTexture"] = main.DeepClone();
                if (importedMToon)
                {
                    var shadeColor = ColorOf(material, material.HasProperty("_ShadeColorFactor") ? "_ShadeColorFactor" : "_ShadeColor", Color.white).linear;
                    toon["shadeColorFactor"] = MToonColorFactor(shadeColor, ref mtoonColorClamped, enforceMToonColorRange);
                    var shadeTexture = TextureInfo(material, material.HasProperty("_ShadeMultiplyTexture") ? "_ShadeMultiplyTexture" :
                        material.HasProperty("_ShadeTex") ? "_ShadeTex" : "_ShadeTexture", false);
                    if (shadeTexture != null) toon["shadeMultiplyTexture"] = shadeTexture;
                    if (material.HasProperty("_RimColor"))
                    {
                        var rim = material.GetColor("_RimColor").linear;
                        toon["parametricRimColorFactor"] = MToonColorFactor(rim, ref mtoonColorClamped, enforceMToonColorRange);
                    }
                    if (material.HasProperty("_RimFresnelPower")) toon["parametricRimFresnelPowerFactor"] = Mathf.Max(.0001f, FloatOf(material, "_RimFresnelPower", 5));
                    if (material.HasProperty("_RimLift")) toon["parametricRimLiftFactor"] = FloatOf(material, "_RimLift", 0);
                    if (material.HasProperty("_RimLightingMix")) toon["rimLightingMixFactor"] = Mathf.Clamp01(FloatOf(material, "_RimLightingMix", 1));
                    var rimTex = TextureInfo(material,
                        TextureProperty(material, "_RimTex", "_RimTexture"), false);
                    if (rimTex != null) toon["rimMultiplyTexture"] = rimTex;
                    if (material.HasProperty("_OutlineWidthMode"))
                    {
                        int mode = Mathf.RoundToInt(FloatOf(material, "_OutlineWidthMode", 0));
                        toon["outlineWidthMode"] = mode == 1 ? "worldCoordinates" : mode == 2 ? "screenCoordinates" : "none";
                        string widthProperty = importedMtoonVersion == MToonVersion.Vrm1 &&
                            material.HasProperty("_OutlineWidthFactor") ? "_OutlineWidthFactor" : "_OutlineWidth";
                        toon["outlineWidthFactor"] = ConvertOutlineWidth(
                            FloatOf(material, widthProperty, 0), mode, importedMtoonVersion);
                        var outline = ColorOf(material, "_OutlineColor", Color.black).linear;
                        toon["outlineColorFactor"] = MToonColorFactor(outline, ref mtoonColorClamped, enforceMToonColorRange);
                        // MToon 0.x ignores the lighting mix in the fixed color mode.
                        bool fixedColor = importedMtoonVersion == MToonVersion.Vrm0 &&
                            Mathf.RoundToInt(FloatOf(material, "_OutlineColorMode", 1)) == 0;
                        toon["outlineLightingMixFactor"] = fixedColor ? 0f : Mathf.Clamp01(FloatOf(material, "_OutlineLightingMix", 1));
                        var outlineTex = TextureInfo(material,
                            TextureProperty(material, "_OutlineWidthTex", "_OutlineWidthTexture"), false);
                        if (outlineTex != null) toon["outlineWidthMultiplyTexture"] = outlineTex;
                    }
                    report.Add(Severity.Info, "IMPORTED_MTOON_SHADE", material.name,
                        "元MToonの影・リム・輪郭設定を読み取りました。仕様上の差分や特殊なライティングは出力先で確認してください。");
                }
                else if (extendedData != null)
                {
                    if (extendedData.hasShade)
                    {
                        var sc = extendedData.shadeColor;
                        toon["shadeColorFactor"] = MToonColorFactor(
                            new Color(sc.r * brightness, sc.g * brightness, sc.b * brightness),
                            ref mtoonColorClamped, enforceMToonColorRange);
                        if (!string.IsNullOrEmpty(extendedData.shadeTextureProperty))
                        {
                            var st = TextureInfo(material, extendedData.shadeTextureProperty, false);
                            if (st != null) toon["shadeMultiplyTexture"] = st;
                        }
                        toon["shadingShiftFactor"] = extendedData.shadingShiftFactor;
                        toon["shadingToonyFactor"] = extendedData.shadingToonyFactor;
                    }
                    if (extendedData.hasRim)
                    {
                        var rc = extendedData.rimColor;
                        toon["parametricRimColorFactor"] = MToonColorFactor(rc, ref mtoonColorClamped, enforceMToonColorRange);
                        toon["parametricRimFresnelPowerFactor"] = Mathf.Max(0.0001f, extendedData.rimFresnelPower);
                        toon["parametricRimLiftFactor"] = extendedData.rimLift;
                    }
                    if (extendedData.hasOutline && extendedData.outlineWidthMode != "none" && extendedData.outlineWidthFactor > 0f)
                    {
                        toon["outlineWidthMode"] = extendedData.outlineWidthMode;
                        toon["outlineWidthFactor"] = extendedData.outlineWidthFactor;
                        var oc = extendedData.outlineColor;
                        toon["outlineColorFactor"] = MToonColorFactor(oc, ref mtoonColorClamped, enforceMToonColorRange);
                    }
                }
                if (firstMatcapStatic || secondMatcapStatic)
                {
                    string layers = firstMatcapStatic && secondMatcapStatic ? "第1・第2" :
                        firstMatcapStatic ? "第1" : "第2";
                    // Only the layers whose static complement covered every contributing
                    // pixel are removed from the dynamic pass. A failed complement stays
                    // dynamic, so the ornament never silently disappears.
                    report.Add(Severity.Warning, "LILTOON_MATCAP_WEAK_SUPPRESSED", material.name,
                        $"出力MatCap {layers}レイヤーの実効寄与がほぼ0で、基本色への静的補完が全寄与画素で成立したため、" +
                        "そのレイヤーの動的出力を省略しました。残りのレイヤーは従来どおり出力します。" +
                        "黒い装飾が黒く残る場合はMatCapマスク・色・合成モードを確認してください。");
                }
                MatcapWriter.Write(material, glb, options, report, toon,
                    animatedColor ? null : matcapAlbedoPng, !firstMatcapStatic, !secondMatcapStatic);
                bool matcapExported = toon["matcapTexture"] != null;
                if (rimShadeApplied && rimShadeMatcapPng != null && rimShadeMultiplyPng != null)
                {
                    int mcIndex = glb.Texture(rimShadeMatcapPng, 33071, 33071, 9729);
                    int rmIndex = glb.Texture(rimShadeMultiplyPng,
                        material.mainTexture ? Wrap(material.mainTexture.wrapModeU) : 10497,
                        material.mainTexture ? Wrap(material.mainTexture.wrapModeV) : 10497, 9729);
                    toon["matcapTexture"] = new JObject { ["index"] = mcIndex };
                    toon["matcapFactor"] = new JArray(1, 1, 1);
                    var rmInfo = new JObject { ["index"] = rmIndex };
                    ApplyUv(rmInfo, material, "_MainTex");
                    toon["rimMultiplyTexture"] = rmInfo;
                    toon["rimLightingMixFactor"] = 1f;
                    matcapExported = true;
                    report.Add(Severity.Warning, "LILTOON_RIMSHADE_APPROXIMATED", material.name,
                        $"VRM 1.0 反転加算 MatCap トリックで lilToon RimShade を近似しました（強度 {options.lilToonRimShadeStrength:F2}）。完全暗所ではわずかに浮く場合があります。");
                }
                bool rimLightHandled = false;
                bool backlightHandled = false;
                if (lil)
                {
                    using (MaterialTiming.Measure("rim"))
                        LilRimApproximation.WriteRimAndBacklight(material, glb, options, report, toon,
                            animatedColor ? null : bakedMain, matcapExported, rimShadeApplied,
                            out rimLightHandled, out backlightHandled);
                    ReportLilToonUnsupportedRimEffects(material, rimLightHandled, rimShadeApplied, backlightHandled);
                }
                if (lil)
                {
                    using (MaterialTiming.Measure("outline"))
                        OutlineWriter.Write(material, glb, options, report, toon,
                            AvatarRootScale.AppliedScale(avatar) ?? 1f);
                    if (bakedMain == null) throw new System.InvalidOperationException("lilToonの影色再現にはBake Lil Toon ColorsをONにしてください。");
                    if (FloatOf(material, "_UseShadow", 0) != 0)
                    {
                        report.Add(Severity.Info, "LILTOON_SHADE_BASE_PRESERVED", material.name,
                            "影画像が未設定の場合はベイク済み基本色を使用し、色と模様を保持します。コントラスト設定時のみ基本色を追加乗算します。");
                        int shadeId = glb.Texture(bakedShade ?? LilEmissionBaker.AdjustSurface(ExpressionMaterialSupport.BakeShade(material, animatedColor, bakedMain, options.maxTextureSize),material,surfaceFactors,surfaceWidth,surfaceHeight),
                            material.mainTexture ? Wrap(material.mainTexture.wrapModeU) : 10497,
                            material.mainTexture ? Wrap(material.mainTexture.wrapModeV) : 10497, 9729);
                        var shade = new JObject { ["index"] = shadeId }; ApplyUv(shade, material, "_MainTex");
                        toon["shadeMultiplyTexture"] = shade;
                        var bands = ShadowBands();
                        var range = LilToonBaker.ShadowRange(bands.border, bands.blur);
                        toon["shadingShiftFactor"] = range.x; toon["shadingToonyFactor"] = range.y;
                        var aoTexture = material.HasProperty("_ShadowBorderMask") ? material.GetTexture("_ShadowBorderMask") : null;
                        if (aoTexture)
                        {
                            int channel = bands.boundary;
                            var ao = material.HasProperty("_ShadowAOShift") ? material.GetVector("_ShadowAOShift") : new Vector4(1, 0, 1, 0);
                            var ao2 = material.HasProperty("_ShadowAOShift2") ? material.GetVector("_ShadowAOShift2") : new Vector4(1, 0, 0, 0);
                            float multiplier = channel == 0 ? ao.x : channel == 1 ? ao.z : ao2.x;
                            float offset = channel == 0 ? ao.y : channel == 1 ? ao.w : ao2.y;
                            bool postAo = FloatOf(material, "_ShadowPostAO", 0) != 0;
                            bool vrm0 = options.vrmVersion == VrmSpecVersion.Vrm0;
                            var aoPng = LilToonBaker.ShadowAoPng(aoTexture, options.maxTextureSize, channel,
                                multiplier, offset, bands.border, bands.blur, postAo, vrm0, out float minShift, out float maxShift);
                            // lilToon uses the transformed main UV and its linear-repeat sampler, not mask ST.
                            var aoInfo = new JObject { ["index"] = glb.Texture(aoPng, 10497, 10497, 9729) };
                            ApplyUv(aoInfo, material, "_MainTex");
                            if (!vrm0) aoInfo["scale"] = -2f;
                            toon["shadingShiftTexture"] = aoInfo;
                            report.Add(Severity.Warning, "LILTOON_SHADOW_AO_EXPORTED", material.name,
                                $"channel={"RGB"[channel]}; shift=[{minShift:F3}, {maxShift:F3}]; scale={(vrm0 ? "grade=1" : "-2")}; " +
                                (postAo ? "PostAO is approximated: MToon cannot multiply the toon result." :
                                    vrm0 ? "VRM0 grade matches pre-AO light multiplication; shadow attenuation and blur may differ." :
                                    "VRM1 matches the border crossing; blur and saturation are approximated."));
                        }
                        if (bands.inputBands > 2)
                            report.Add(Severity.Info, "LILTOON_SHADOW_BANDS_MERGED", material.name,
                                $"lilToonの影{bands.inputBands - 1}段をMToonの1段へ統合しました（{bands.description}）。" +
                                $"採用した影色倍率 ({bands.multiplier.x:F3}, {bands.multiplier.y:F3}, {bands.multiplier.z:F3})、境界 {bands.border:F3}、ぼかし {bands.blur:F3}。");
                    }
                    report.Add(Severity.Warning, "LILTOON_SHADE_APPROXIMATION", material.name,
                        "第1影色・影の強さ/マスク・メイン色の強さをShade画像へ合成し、影の境界/ぼかしをMToon 1.0へ近似変換しました。" +
                        ((lightingFit is LightingFit.Result multiLightingStatus && multiLightingStatus.changed) ||
                         (lightLimitFit is LightLimitFit lightFit && lightFit.Compensates) ||
                         (lightMinimumFit is LightMinimumApproximation lightMinimum && lightMinimum.Applies)
                            ? "リムは黒です。"
                            : "Shade係数は白、リムは黒です。") +
                        "第2/第3影はMToonの1段へ色差の小さい段から統合します（LILTOON_SHADOW_BANDS_MERGED）。影境界マスクは採用した影段について近似し、反射・特殊照明は再現しません。");
                }
                if (animatedColor) toon["shadeColorFactor"] = MToonColorFactor(color, ref mtoonColorClamped, enforceMToonColorRange);
                var minimumValue = lightMinimumFit.GetValueOrDefault();
                bool minimumApplied = lightMinimumFit.HasValue && minimumValue.Applies;
                if (lightingFit is LightingFit.Result multiLighting && multiLighting.changed)
                {
                    if (ApplyMultiLightingFit(pbr, toon, main, result, color, brightness, multiLighting))
                    {
                        string mode = multiLighting.emissive > 0f
                            ? "暗所・通常・強照明の3条件同時フィット（LightMinの小さな標準発光を含む）"
                            : "暗所・通常・強照明の3条件同時フィット";
                        report.Add(Severity.Info, "LILTOON_LIGHT_LIMIT_COMPENSATED", material.name,
                            $"LightMax={lightLimit:F3} に対し{mode}を適用しました。" +
                            $"基本色 k={multiLighting.baseScale:F3}、影色 k={multiLighting.shadeScale:F3}、" +
                            $"発光 e={multiLighting.emissive:F3}。" +
                            $"解析モデルの平均ΔE（暗所/通常/強照明）: " +
                            $"{multiLighting.Before(LightingFit.DarkIndex):F2}→{multiLighting.After(LightingFit.DarkIndex):F2} / " +
                            $"{multiLighting.Before(LightingFit.NormalIndex):F2}→{multiLighting.After(LightingFit.NormalIndex):F2} / " +
                            $"{multiLighting.Before(LightingFit.BrightIndex):F2}→{multiLighting.After(LightingFit.BrightIndex):F2}。" +
                            "LightMinは既存発光がなく表情・RimShade/Backlight・UV変換のない安全な材質だけ小さく近似します。" +
                            LightingFit.ModelScopeDescription +
                            "lilToonの_ShadowEnvStrengthとMToonのGI・shading shift/toony・明るさクランプをモデル化します。" +
                            "限界: Monochrome/AsUnlit、_ShadowBorderColorのグラデーション、UVごとの影境界マスク、リアルタイム影、トーンマッピングは再現しません。解析モデルはMToonとlilToonの近似です。");
                        if (multiLighting.emissive > 0f)
                            report.Add(Severity.Info, "LILTOON_LIGHT_MINIMUM_APPROXIMATED", material.name,
                                $"LightMin={lightMin:F3} を e={multiLighting.emissive:F3} の標準emissiveTexture" +
                                "（基本色と同じテクスチャ・UV）で近似しました。暗所と通常照明の解析誤差を減らす範囲に限定しています。" +
                                "既存MatCap・RimLight近似・輪郭は維持し、既存発光・表情変化・RimShade/Backlight近似・UV変換のある材質は対象外です。");
                    }
                }
                else if (lightLimitFit is LightLimitFit fit && fit.Compensates && !minimumApplied)
                {
                    float scale = fit.scale;
                    pbr["baseColorFactor"] = new JArray(color.r * scale, color.g * scale, color.b * scale, color.a);
                    var shadeFactor = (JArray)toon["shadeColorFactor"];
                    for (int channel = 0; channel < 3; channel++)
                        shadeFactor[channel] = (float)shadeFactor[channel] * scale;
                    string mode = prioritizeBrightLighting
                        ? "白飛び抑制モード（既定・旧近似: 対象LightMax<=1、入力照度グリッドは1.8までで1.0上限なし、床0.8、改善率閾値なし）"
                        : "通常照明優先モード（標準照度0.8〜1.0、改善率1%以上のみ採用）";
                    report.Add(Severity.Info, "LILTOON_LIGHT_LIMIT_COMPENSATED", material.name,
                        $"LightMax={lightLimit:F3} に対する基本色と影色のRGB係数を k={scale:F3} へ下げて近似しました。{mode}。" +
                        (prioritizeBrightLighting
                            ? $"旧照度グリッド（1.0超を含む）の前後比較でモデル誤差は {fit.Improvement * 100:F1}% 減少します。"
                            : $"標準照度範囲（モデル0.8〜1.0）の前後比較でモデル誤差は {fit.Improvement * 100:F1}% 減少します。") +
                        "限界: 実シーンの照明色・照度下限・AsUnlit・発光・トーンマッピングは再現せず、白飛びや暗部の見え方を完全には一致させられません。");
                }
                else if (minimumApplied)
                {
                    var legacyFit = lightLimitFit.GetValueOrDefault();
                    if (ApplyLightMinimumApproximation(pbr, toon, main, result, color, brightness, minimumValue))
                        report.Add(Severity.Info, "LILTOON_LIGHT_MINIMUM_APPROXIMATED", material.name,
                            $"LightMax={lightLimit:F3} の白飛び抑制 k={legacyFit.scale:F3} に対し、LightMin={lightMin:F3} を " +
                            $"e={minimumValue.emissive:F3} の標準emissiveTexture（基本色と同じテクスチャ・UV）で近似し、" +
                            $"基本色と影色を k={minimumValue.baseScale:F3} へ下げました。光量1.0では旧kと同一応答、1.0超では明るくなりません。" +
                            "既存MatCap・RimLight近似・輪郭は維持し、既存発光・表情変化・RimShade/Backlight近似・UV変換のある材質は対象外です。輪郭は同じ基本色応答を使うため、k低減と発光で光量1.0の応答を相殺します。" +
                            "アトラスではbaseColorとemissiveを別レイヤーとして同領域へ合成します。" +
                            "限界: 影色や発光の加法性・照明色・トーンマッピングは完全には一致しません。");
                }
                if (enforceMToonColorRange)
                    ClampMToonColorFactors(toon, ref mtoonColorClamped);
                if (mtoonColorClamped)
                    report.Add(Severity.Info, "MTOON_COLOR_CLAMPED", material.name,
                        "MToon 1.0の色係数は0〜1の範囲にクランプしました。HDRリム色などの1を超える明るさは保持されません。");
                extensions["VRMC_materials_mtoon"] = toon;
            }
            else
            {
                pbr["metallicFactor"] = Mathf.Clamp01(FloatOf(material, "_Metallic", 0));
                pbr["roughnessFactor"] = 1 - Mathf.Clamp01(FloatOf(material, "_Glossiness", 0));
            }
            // Carry the bounded lilToon monochrome approximation to the VRM0 material
            // builder. It is part of the material JSON before equivalence merging and atlas
            // signatures, so materials with different values keep separate identities.
            if (TryGetVrm0LightColorAttenuation(material, lil, options.vrmVersion,
                out float lightColorAttenuation))
                extensions[Vrm0Compatibility.MaterialTransportExtension] = new JObject
                {
                    [Vrm0Compatibility.LightColorAttenuationProperty] = lightColorAttenuation
                };
            if (extensions.HasValues)
                result["extensions"] = extensions;
            // A material animated by an expression must keep its own identity: merging it would
            // make the expression affect unrelated surfaces. Other materials can still deduplicate.
            if (options.mergeEquivalentMaterials && !animatedColor)
            {
                for (int i = 0; i < glb.Materials.Count; i++)
                {
                    if (MaterialJsonEqualsIgnoringName(result, glb.Materials[i] as JObject))
                    {
                        SupportDiagnostics.SetStage("export/material-complete");
                        materialIds[material] = i;
                        report.Add(Severity.Info, "MATERIAL_EQUIVALENT_MERGED", material.name, $"出力内容が同一のため既存Material {i}へ統合しました。");
                        return i;
                    }
                }
            }
            id = glb.Materials.Count;
            result["name"] = material.name + "__AT_" + id;
            glb.Materials.Add(result);
            SupportDiagnostics.SetStage("export/material-complete");
            materialIds[material] = id;
            return id;
        }
        private void ReportLilToonUnsupportedRimEffects(Material material,
            bool rimLightHandled = false, bool rimShadeHandled = false, bool backlightHandled = false)
        {
            if (!backlightHandled && FloatOf(material, "_UseBacklight", 0f) > 0.5f &&
                HasVisibleAdditiveColor(ColorOf(material, "_BacklightColor", Color.clear)))
                report.Add(Severity.Info, "LILTOON_BACKLIGHT_NOT_EXPORTED", material.name,
                    "lilToon Backlight は光源方向に依存し、MToonに同等の機能がないため寄与を出力しません。");

            var rimShade = ColorOf(material, "_RimShadeColor", Color.white);
            if (!rimShadeHandled && FloatOf(material, "_UseRimShade", 0f) > 0.5f && HasVisibleRimShade(rimShade))
                report.Add(Severity.Info, "LILTOON_RIMSHADE_NOT_EXPORTED", material.name,
                    "lilToon RimShade は視線角に応じて基本色を暗くしますが、MToonに同等の機能がないため寄与を出力しません。");
            if (!rimLightHandled && ShouldReportRimNotExported(
                FloatOf(material, "_UseRim", 0f) > 0.5f,
                ColorOf(material, "_RimColor", Color.clear)))
                report.Add(Severity.Info, "LILTOON_RIM_NOT_EXPORTED", material.name,
                    "lilToonのリムライトはMToonでの再現が元の見た目と一致しないため出力していません。");
        }

        private static bool HasVisibleAdditiveColor(Color color) =>
            color.a > 0.0001f &&
            (Mathf.Abs(color.r) > 0.0001f || Mathf.Abs(color.g) > 0.0001f || Mathf.Abs(color.b) > 0.0001f);

        internal static bool ShouldReportRimNotExported(bool enabled, Color color) =>
            enabled && HasVisibleAdditiveColor(color);

        private static bool HasVisibleRimShade(Color color) =>
            color.a > 0.0001f &&
            (Mathf.Abs(color.r - 1f) > 0.0001f || Mathf.Abs(color.g - 1f) > 0.0001f ||
             Mathf.Abs(color.b - 1f) > 0.0001f);

        private JObject TextureInfo(Material m, string property, bool normal)
        {
            if (!m.HasProperty(property))
                return null;
            var texture = m.GetTexture(property);
            if (!texture)
                return null;
            string key = texture.GetInstanceID() + ":" + normal;
            if (!textureIds.TryGetValue(key, out var id))
            {
                id = glb.Texture(TextureEncoder.Png(texture, options.maxTextureSize, normal),
                                 Wrap(texture.wrapModeU), Wrap(texture.wrapModeV),
                                 texture.filterMode == FilterMode.Point ? 9728 : 9729);
                textureIds[key] = id;
            }
            var result = new JObject { ["index"] = id };
            ApplyUv(result, m, property);
            return result;
        }
        private JObject LegacyNormalTextureInfo(Material material, bool lil)
        {
            if (options.omitNormalMaps || (lil && FloatOf(material, "_UseBumpMap", 0) == 0))
                return null;
            return TextureInfo(material, "_BumpMap", true);
        }
        private JObject TextureInfo(LilNormalBakeResult baked)
        {
            if (baked == null || baked.png == null || baked.png.Length == 0) return null;
            int id = glb.Texture(baked.png, Wrap(baked.wrapU), Wrap(baked.wrapV),
                baked.filterMode == FilterMode.Point ? 9728 : 9729);
            var result = new JObject { ["index"] = id };
            ApplyUv(result, baked.uvScale, baked.uvOffset);
            return result;
        }
        private static Color SampleLinearAlbedo(Texture2D baked, Color factor, bool opaque)
        {
            // Sample the centers of up to 8 x 8 cells in the baked sRGB image, weighting by alpha when used.
            int columns = Math.Min(8, baked.width);
            int rows = Math.Min(8, baked.height);
            var sum = new Color(0, 0, 0, 0);
            float totalWeight = 0;
            for (int y = 0; y < rows; y++)
            for (int x = 0; x < columns; x++)
            {
                Color sample = baked.GetPixel((2 * x + 1) * baked.width / (2 * columns),
                    (2 * y + 1) * baked.height / (2 * rows));
                float weight = opaque ? 1 : sample.a;
                sum += sample.linear * weight;
                totalWeight += weight;
            }
            return totalWeight > 0 ? sum * (1 / totalWeight) * factor : Color.black;
        }

        private static Color SampleLinearAlbedo(Color32[] pixels, int width, int height, Color factor, bool opaque)
        {
            if (pixels == null || width <= 0 || height <= 0) return Color.black;
            int columns = Math.Min(8, width), rows = Math.Min(8, height);
            var sum = new Color(0, 0, 0, 0);
            float totalWeight = 0;
            for (int y = 0; y < rows; y++)
            {
                int py = (2 * y + 1) * height / (2 * rows);
                int rowOffset = py * width;
                for (int x = 0; x < columns; x++)
                {
                    int px = (2 * x + 1) * width / (2 * columns);
                    Color32 c = pixels[rowOffset + px];
                    float a = c.a / 255f;
                    float weight = opaque ? 1f : a;
                    sum.r += FastPixelUtility.SrgbByteToLinear[c.r] * weight;
                    sum.g += FastPixelUtility.SrgbByteToLinear[c.g] * weight;
                    sum.b += FastPixelUtility.SrgbByteToLinear[c.b] * weight;
                    sum.a += a * weight;
                    totalWeight += weight;
                }
            }
            return totalWeight > 0 ? sum * (1 / totalWeight) * factor : Color.black;
        }

        // Samples the baked albedo at up to 256 mesh UV positions so the lighting fit
        // sees the colours the renderer actually samples. Atlas padding and unused
        // texture regions are otherwise capable of dominating the whole-texture mean
        // (for example a hair atlas whose white background is never referenced).
        private void EnsureUvSamples()
        {
            if (uvSamplesCache != null) return;
            uvSamplesCache = new Dictionary<Material, List<Vector2>>();
            if (!avatar) return;
            foreach (var renderer in avatar.GetComponentsInChildren<Renderer>(true))
            {
                if (!renderer || !renderer.enabled || !renderer.gameObject.activeInHierarchy) continue;
                var mesh = AvatarAnalyzer.MeshOf(renderer);
                if (!mesh || !mesh.isReadable || mesh.uv == null || mesh.uv.Length == 0) continue;
                var uvs = mesh.uv;
                var slots = renderer.sharedMaterials;
                int subMeshCount = Math.Min(mesh.subMeshCount, slots.Length);
                for (int sub = 0; sub < subMeshCount; sub++)
                {
                    var material = slots[sub];
                    if (!material || mesh.GetIndexCount(sub) == 0) continue;
                    if (!uvSamplesCache.TryGetValue(material, out var list))
                    {
                        list = new List<Vector2>(128);
                        uvSamplesCache[material] = list;
                    }
                    if (list.Count >= 256) continue;
                    int[] indices;
                    try { indices = mesh.GetIndices(sub); }
                    catch (InvalidOperationException) { continue; }
                    int stride = Math.Max(1, indices.Length / 64);
                    for (int i = 0; i < indices.Length && list.Count < 256; i += stride)
                    {
                        int vertex = indices[i];
                        if ((uint)vertex < (uint)uvs.Length) list.Add(uvs[vertex]);
                    }
                }
            }
        }

        private static float WrapCoord(float coord, TextureWrapMode mode)
        {
            if (mode == TextureWrapMode.Clamp)
                return coord < 0f ? 0f : coord > 1f ? 1f : coord;
            if (mode == TextureWrapMode.Mirror)
            {
                float t = coord - 2f * (float)Math.Floor(coord * 0.5f);
                return t > 1f ? 2f - t : t;
            }
            return coord - (float)Math.Floor(coord);
        }

        private static int WrapIndex(int value, int size, TextureWrapMode mode)
        {
            if (size <= 1) return 0;
            if (mode == TextureWrapMode.Clamp)
                return value < 0 ? 0 : value >= size ? size - 1 : value;
            if (mode == TextureWrapMode.Mirror)
            {
                int period = size * 2;
                int m = value % period;
                if (m < 0) m += period;
                return m >= size ? period - 1 - m : m;
            }
            int wrapped = value % size;
            return wrapped < 0 ? wrapped + size : wrapped;
        }

        private static int FloorToInt(float value)
        {
            int i = (int)value;
            return value < i ? i - 1 : i;
        }

        // Samples a baked texture with the same UV transform, linear sampler and wrap
        // mode that the exported material uses. Baked main/shade textures are always
        // exported with KHR_texture_transform from _MainTex and linear filtering, and
        // their PNG bytes are sRGB; interpolate after decoding each texel to linear.
        internal static Color SampleLinearPixel(Color32[] pixels, int width, int height,
            Vector2 scale, Vector2 offset, TextureWrapMode wrapU, TextureWrapMode wrapV,
            Vector2 uv, Color factor, out float alpha)
        {
            float u = uv.x * scale.x + offset.x;
            float v = uv.y * scale.y + offset.y;
            float fx = WrapCoord(u, wrapU) * width - 0.5f;
            float fy = WrapCoord(v, wrapV) * height - 0.5f;
            int x0 = FloorToInt(fx), y0 = FloorToInt(fy);
            float tx = fx - x0, ty = fy - y0;
            int ix0 = WrapIndex(x0, width, wrapU), ix1 = WrapIndex(x0 + 1, width, wrapU);
            int iy0 = WrapIndex(y0, height, wrapV), iy1 = WrapIndex(y0 + 1, height, wrapV);
            Color32 c00 = pixels[iy0 * width + ix0];
            Color32 c10 = pixels[iy0 * width + ix1];
            Color32 c01 = pixels[iy1 * width + ix0];
            Color32 c11 = pixels[iy1 * width + ix1];
            float w00 = (1f - tx) * (1f - ty);
            float w10 = tx * (1f - ty);
            float w01 = (1f - tx) * ty;
            float w11 = tx * ty;
            alpha = (c00.a * w00 + c10.a * w10 + c01.a * w01 + c11.a * w11) / 255f;
            return new Color(
                (FastPixelUtility.SrgbByteToLinear[c00.r] * w00 +
                 FastPixelUtility.SrgbByteToLinear[c10.r] * w10 +
                 FastPixelUtility.SrgbByteToLinear[c01.r] * w01 +
                 FastPixelUtility.SrgbByteToLinear[c11.r] * w11) * factor.r,
                (FastPixelUtility.SrgbByteToLinear[c00.g] * w00 +
                 FastPixelUtility.SrgbByteToLinear[c10.g] * w10 +
                 FastPixelUtility.SrgbByteToLinear[c01.g] * w01 +
                 FastPixelUtility.SrgbByteToLinear[c11.g] * w11) * factor.g,
                (FastPixelUtility.SrgbByteToLinear[c00.b] * w00 +
                 FastPixelUtility.SrgbByteToLinear[c10.b] * w10 +
                 FastPixelUtility.SrgbByteToLinear[c01.b] * w01 +
                 FastPixelUtility.SrgbByteToLinear[c11.b] * w11) * factor.b,
                alpha);
        }

        // Mirrors the exported alpha test: MASK discards alpha below alphaCutoff,
        // BLEND weights by alpha and OPAQUE keeps every texel.
        internal static bool IsFitSampleVisible(string alphaMode, float alpha, float cutoff)
        {
            if (alphaMode == "OPAQUE") return true;
            if (alphaMode == "MASK") return alpha >= Mathf.Clamp01(cutoff);
            return alpha > 0.001f;
        }

        // Samples the baked main and shade textures at the same mesh UV positions. The
        // paired shade values matter: a material-wide tint hides per-pixel shadow masks
        // and can make a bright-light correction look safe while it over-brightens the
        // dark texels. UV scale/offset, wrap mode and the final alpha mode are taken from
        // the exported material so the fit evaluates the pixels that are actually drawn.
        private void SampleAlbedoForFit(Material material, Color32[] pixels, int width, int height,
            Color32[] shadePixels, int shadeWidth, int shadeHeight,
            Color factor, string alphaMode, float cutoff, List<Color> colors,
            List<Color> shades, List<float> weights)
        {
            var candidates = new List<Color>(256);
            var candidateShades = new List<Color>(256);
            var candidateWeights = new List<float>(256);
            bool hasShade = shadePixels != null && shadeWidth > 0 && shadeHeight > 0;
            var mainTexture = material.HasProperty("_MainTex")
                ? material.GetTexture("_MainTex") : null;
            TextureWrapMode wrapU = mainTexture ? mainTexture.wrapModeU : TextureWrapMode.Repeat;
            TextureWrapMode wrapV = mainTexture ? mainTexture.wrapModeV : TextureWrapMode.Repeat;
            Vector2 scale = material.HasProperty("_MainTex")
                ? material.GetTextureScale("_MainTex") : Vector2.one;
            Vector2 offset = material.HasProperty("_MainTex")
                ? material.GetTextureOffset("_MainTex") : Vector2.zero;
            bool opaque = alphaMode == "OPAQUE";
            EnsureUvSamples();
            if (uvSamplesCache != null && uvSamplesCache.TryGetValue(material, out var uvs) &&
                uvs.Count > 0)
            {
                foreach (var uv in uvs)
                {
                    Color color = SampleLinearPixel(pixels, width, height, scale, offset,
                        wrapU, wrapV, uv, factor, out float alpha);
                    if (!IsFitSampleVisible(alphaMode, alpha, cutoff)) continue;
                    candidates.Add(color);
                    if (hasShade)
                        candidateShades.Add(SampleLinearPixel(shadePixels, shadeWidth, shadeHeight,
                            scale, offset, wrapU, wrapV, uv, factor, out _));
                    candidateWeights.Add(opaque || alphaMode == "MASK" ? 1f : alpha);
                }
            }
            if (candidates.Count == 0)
            {
                int columns = Math.Min(8, width), rows = Math.Min(8, height);
                for (int y = 0; y < rows; y++)
                for (int x = 0; x < columns; x++)
                {
                    var uv = new Vector2((2 * x + 1) / (2f * columns), (2 * y + 1) / (2f * rows));
                    Color color = SampleLinearPixel(pixels, width, height, scale, offset,
                        wrapU, wrapV, uv, factor, out float alpha);
                    if (!IsFitSampleVisible(alphaMode, alpha, cutoff)) continue;
                    candidates.Add(color);
                    if (hasShade)
                        candidateShades.Add(SampleLinearPixel(shadePixels, shadeWidth, shadeHeight,
                            scale, offset, wrapU, wrapV, uv, factor, out _));
                    candidateWeights.Add(opaque || alphaMode == "MASK" ? 1f : alpha);
                }
            }
            SelectQuantiles(candidates, candidateShades, candidateWeights, colors, shades, weights);
        }

        private static float FitLuminance(Color color) =>
            0.2126f * color.r + 0.7152f * color.g + 0.0722f * color.b;

        // Keeps up to eight luminance quantiles plus the weighted mean. The fit uses a
        // fixed dot grid per sample, so keeping the sample count small bounds the cost
        // while still representing highlights, mid tones and shadows of the texture.
        // BLEND candidates carry alpha weights: quantile boundaries follow cumulative
        // weight instead of sample count, and a representative that absorbs several
        // quantile bins keeps the matching weight. Thin transparent texels therefore
        // contribute in proportion to their visible area (F-008). OPAQUE/MASK and
        // uniformly weighted BLEND keep the previous index-based picks.
        internal static void SelectQuantiles(List<Color> candidates, List<Color> candidateShades,
            List<float> candidateWeights, List<Color> colors, List<Color> shades, List<float> weights)
        {
            int count = Math.Min(candidates.Count, candidateWeights.Count);
            if (count == 0) return;
            bool paired = candidateShades != null && candidateShades.Count >= count;
            if (count <= 7)
            {
                for (int i = 0; i < count; i++)
                {
                    colors.Add(candidates[i]);
                    if (paired) shades.Add(candidateShades[i]);
                    weights.Add(candidateWeights[i]);
                }
                return;
            }
            var order = new int[count];
            for (int i = 0; i < count; i++) order[i] = i;
            Array.Sort(order, (a, b) =>
            {
                int result = FitLuminance(candidates[a]).CompareTo(FitLuminance(candidates[b]));
                return result != 0 ? result : a.CompareTo(b);
            });
            double sumWeight = 0;
            float firstWeight = Mathf.Max(0f, candidateWeights[0]);
            bool uniformWeight = true;
            var mean = new Color(0, 0, 0, 0);
            var meanShade = new Color(0, 0, 0, 0);
            for (int i = 0; i < count; i++)
            {
                float weight = Mathf.Max(0f, candidateWeights[i]);
                mean += candidates[i] * weight;
                if (paired) meanShade += candidateShades[i] * weight;
                sumWeight += weight;
                if (Mathf.Abs(weight - firstWeight) >
                    1e-6f * Mathf.Max(1f, Mathf.Abs(firstWeight)))
                    uniformWeight = false;
            }
            if (sumWeight > 0)
            {
                colors.Add(mean * (1f / (float)sumWeight));
                if (paired) shades.Add(meanShade * (1f / (float)sumWeight));
                weights.Add(1f);
            }
            const int picks = 6;
            if (uniformWeight || sumWeight <= 0)
            {
                for (int i = 0; i < picks; i++)
                {
                    int index = Mathf.Clamp(Mathf.RoundToInt((count - 1) * (i + 0.5f) / picks),
                        0, count - 1);
                    colors.Add(candidates[order[index]]);
                    if (paired) shades.Add(candidateShades[order[index]]);
                    weights.Add(1f);
                }
                return;
            }
            var cumulative = new double[count];
            double running = 0;
            for (int i = 0; i < count; i++)
            {
                running += Mathf.Max(0f, candidateWeights[order[i]]);
                cumulative[i] = running;
            }
            var multiplicity = new int[count];
            for (int i = 0; i < picks; i++)
            {
                double target = running * (i + 0.5) / picks;
                int index = 0;
                while (index < count - 1 && cumulative[index] < target) index++;
                multiplicity[index]++;
            }
            for (int i = 0; i < count; i++)
            {
                int repeat = multiplicity[i];
                if (repeat == 0) continue;
                int pick = order[i];
                colors.Add(candidates[pick]);
                if (paired) shades.Add(candidateShades[pick]);
                weights.Add(repeat);
            }
        }

        // Verification-only gate: turning LightingFit.ThreeConditionFitEnabled off makes
        // the writer take the legacy single-scale path for every material (A/B harness).
        internal static bool ShouldRunMultiLighting(bool prioritizeBrightLighting,
            bool hasBakedMain, bool hasPixels) =>
            prioritizeBrightLighting && LightingFit.ThreeConditionFitEnabled &&
            hasBakedMain && hasPixels;

        // Returns null when the 3-condition fit may run, otherwise the reason to keep the
        // legacy correction. Unsupported materials and unreadable textures fall back with
        // a diagnostic instead of fitting against data that differs from the output.
        internal static string ResolveLightingFitSkipReason(bool enabled, bool hasBasePixels,
            bool shadowEnabled, bool shadeDecoded, bool existingEmission, bool animatedColor,
            bool rimApproximation, bool monochrome, bool nonIdentityShadowShift)
        {
            if (!enabled) return "3条件照明フィットは検証用スイッチで無効化されています。";
            if (!hasBasePixels) return "ベイク済み基本色テクスチャを読み取れませんでした。";
            if (shadowEnabled && !shadeDecoded)
                return "ベイク済み影テクスチャを読み取れませんでした。";
            if (existingEmission)
                return "既存の発光があり、基本色・影色だけの照明フィットでは再現できません。";
            if (animatedColor)
                return "表情の色アニメーションがあり、書き出し時の係数が実行時に上書きされます。";
            if (rimApproximation)
                return "RimShade/Backlight近似が書き出しの影表現を変更するため、モデル化できません。";
            if (monochrome)
                return "Monochrome照明は白黒の照明応答になり、モデルと一致しません。";
            if (nonIdentityShadowShift)
                return "影境界マスク（shadingShiftTexture）を持つため、1つの影シフトでは再現できません。";
            return null;
        }

        private static bool HasNonIdentityShadowShift(Material material, LilShadowBands.Result bands)
        {
            if (FloatOf(material, "_UseShadow", 0) == 0) return false;
            if (!material.HasProperty("_ShadowBorderMask")) return false;
            var mask = material.GetTexture("_ShadowBorderMask");
            if (mask == null) return false;
            // Any material-assigned border mask exports a per-texel shadingShiftTexture.
            if (!ReferenceEquals(mask, Texture2D.whiteTexture)) return true;
            // The default white mask still produces a shift when _ShadowAOShift is not
            // the identity. Reuse the exporter's own mask/shift mapping.
            int channel = bands.boundary;
            var ao = material.HasProperty("_ShadowAOShift")
                ? material.GetVector("_ShadowAOShift") : new Vector4(1, 0, 1, 0);
            var ao2 = material.HasProperty("_ShadowAOShift2")
                ? material.GetVector("_ShadowAOShift2") : new Vector4(1, 0, 0, 0);
            float multiplier = channel == 0 ? ao.x : channel == 1 ? ao.z : ao2.x;
            float offset = channel == 0 ? ao.y : channel == 1 ? ao.w : ao2.y;
            bool postAo = FloatOf(material, "_ShadowPostAO", 0) != 0;
            float whiteMask = LilToonBaker.ShadowAoMask(1f, multiplier, offset);
            float whiteShift = LilToonBaker.ShadowAoShift(whiteMask, bands.border, bands.blur,
                postAo);
            return Mathf.Abs(whiteShift) > 1e-4f;
        }

        private LightingFit.Result? FitMultiLighting(Material material, Color color, string alpha,
            float cutoff, Color32[] pixels, int width, int height, byte[] shadePng,
            LilShadowBands.Result bands, float lightLimit, float legacyScale, float lightMinimum,
            bool canApproximate, bool existingEmission, bool animatedColor, bool rimApproximation)
        {
            using var timing = MaterialTiming.Measure("lightFit");
            if (!LightingFit.ThreeConditionFitEnabled) return null;
            if (pixels == null || width <= 0 || height <= 0) return null;
            if (!LightingFit.IsFinite(color))
            {
                report.Add(Severity.Warning, "LILTOON_LIGHTING_FIT_SKIPPED", material.name,
                    "基本色係数が有限値でないため、3条件照明フィットを省略しました。");
                return null;
            }
            bool shadowEnabled = FloatOf(material, "_UseShadow", 0) != 0;
            int shadeWidth = 0, shadeHeight = 0;
            Color32[] shadePixels = null;
            bool shadeDecoded = !shadowEnabled;
            if (shadowEnabled && shadePng != null && shadePng.Length > 0)
            {
                try
                {
                    shadeDecoded = MaterialTiming.TryGetPixels(shadePng,
                        out shadePixels, out shadeWidth, out shadeHeight);
                }
                catch (Exception)
                {
                    shadePixels = null;
                    shadeWidth = 0;
                    shadeHeight = 0;
                    shadeDecoded = false;
                }
            }
            bool monochrome = FloatOf(material, "_MonochromeLighting", 0f) > 0.0001f;
            bool nonIdentityShadowShift = HasNonIdentityShadowShift(material, bands);
            string skip = ResolveLightingFitSkipReason(true, true, shadowEnabled, shadeDecoded,
                existingEmission, animatedColor, rimApproximation, monochrome,
                nonIdentityShadowShift);
            if (skip != null)
            {
                string code = shadowEnabled && !shadeDecoded
                    ? "LILTOON_LIGHTING_FIT_SHADE_DECODE_FAILED"
                    : "LILTOON_LIGHTING_FIT_SKIPPED";
                report.Add(Severity.Warning, code, material.name,
                    skip + " 旧来のLightMax補正へ戻します。");
                return null;
            }
            var colors = new List<Color>(10);
            var shades = new List<Color>(10);
            var weights = new List<float>(10);
            SampleAlbedoForFit(material, pixels, width, height, shadePixels, shadeWidth, shadeHeight,
                color, alpha, cutoff, colors, shades, weights);
            if (colors.Count == 0)
            {
                report.Add(Severity.Warning, "LILTOON_LIGHTING_FIT_SKIPPED", material.name,
                    "書き出し条件で可視のUVサンプルが得られなかったため、3条件照明フィットを省略しました。");
                return null;
            }
            var range = LilToonBaker.ShadowRange(bands.border, bands.blur);
            bool decoupleShade = shadowEnabled;
            Color tint = decoupleShade
                ? new Color(bands.multiplier.x, bands.multiplier.y, bands.multiplier.z).linear
                : Color.white;
            float emissiveCap = 0f;
            if (canApproximate && LightingFit.IsFinite(lightMinimum))
                emissiveCap = Mathf.Clamp(lightMinimum, 0f, LightMinimumEmissiveCap);
            var current = FitLightMinimum(lightMinimum, legacyScale);
            var input = new LightingFit.Inputs
            {
                albedo = colors.ToArray(),
                shade = shades.Count == colors.Count ? shades.ToArray() : Array.Empty<Color>(),
                weights = weights.ToArray(),
                shadeTint = tint,
                lightLimit = lightLimit,
                lightMinimum = lightMinimum,
                shadingShift = range.x,
                shadingToony = range.y,
                shadowEnvStrength = FloatOf(material, "_ShadowEnvStrength", 0f),
                decoupleShade = decoupleShade,
                currentBaseScale = canApproximate ? current.baseScale : legacyScale,
                currentShadeScale = canApproximate ? current.baseScale : legacyScale,
                currentEmissive = canApproximate ? current.emissive : 0f,
                emissiveCap = emissiveCap
            };
            var result = LightingFit.Fit(input);
            if (result.SkipReason != null)
            {
                report.Add(Severity.Warning, "LILTOON_LIGHTING_FIT_SKIPPED", material.name,
                    "入力検証により3条件照明フィットを省略しました: " + result.SkipReason +
                    " 旧来のLightMax補正へ戻します。");
                return null;
            }
            return result.changed ? result : (LightingFit.Result?)null;
        }

        internal static bool ApplyMultiLightingFit(JObject pbr, JObject toon, JObject main,
            JObject result, Color color, float colorMultiplier, LightingFit.Result fit)
        {
            // The emitted JSON must stay finite even if a future caller constructs a
            // Result by hand (F-005).
            if (!LightingFit.IsFinite(color) || !LightingFit.IsFinite(fit.baseScale) ||
                !LightingFit.IsFinite(fit.shadeScale) || !LightingFit.IsFinite(fit.emissive))
                return false;
            if (fit.emissive > 0f && (main == null || !HasIdentityUv(main))) return false;
            pbr["baseColorFactor"] = new JArray(color.r * fit.baseScale,
                color.g * fit.baseScale, color.b * fit.baseScale, color.a);
            if (toon?["shadeColorFactor"] is JArray shade)
                for (int channel = 0; channel < 3; channel++)
                    shade[channel] = (float)shade[channel] * fit.shadeScale;
            if (fit.emissive <= 0f) return true;
            if (result["extensions"] is JObject extensions)
                extensions.Remove("KHR_materials_emissive_strength");
            float emissive = fit.emissive * colorMultiplier;
            result["emissiveFactor"] = new JArray(emissive, emissive, emissive);
            result["emissiveTexture"] = main.DeepClone();
            return true;
        }

        internal const float LegacyLightLimitCeiling = 1.8f;
        internal const float LightMinimumEmissiveCap = 0.05f;
        internal const float LightMinimumBaseScaleFloor = 0.75f;

        internal static bool ShouldApproximateLightMinimum(VrmExportOptions options, bool lil,
            bool hasBakedMain, string alpha, float lightMinimum, float asUnlit, float monochrome,
            bool existingEmission, bool animatedColor, bool rimApproximation, bool unsupportedUv)
        {
            return options != null && options.approximateLilToonLightMinimum &&
                lil && hasBakedMain && options.vrmVersion == VrmSpecVersion.Vrm1 &&
                options.forceMToon && options.compensateLilToonLightLimit &&
                options.UseLegacyLilToonLightLimitFit &&
                (alpha == "OPAQUE" || alpha == "MASK") &&
                !float.IsNaN(lightMinimum) && !float.IsInfinity(lightMinimum) && lightMinimum > 0f &&
                asUnlit <= 0.0001f && monochrome <= 0.0001f &&
                !existingEmission && !animatedColor && !rimApproximation && !unsupportedUv;
        }

        internal static LightMinimumApproximation FitLightMinimum(float lightMinimum, float lightLimitScale)
        {
            float emissive = float.IsNaN(lightMinimum) || float.IsInfinity(lightMinimum)
                ? 0f
                : Mathf.Clamp(lightMinimum, 0f, LightMinimumEmissiveCap);
            float scale = Mathf.Clamp(lightLimitScale - emissive,
                LightMinimumBaseScaleFloor, Mathf.Max(LightMinimumBaseScaleFloor, lightLimitScale));
            return new LightMinimumApproximation(emissive, scale);
        }

        // A public MaterialConversionRule can bypass the inspector Range. Normalize a
        // non-finite baseBrightness to the default before the exported baseColorFactor is
        // initialized, so skipped fits cannot leave NaN/Infinity in the output (F-009).
        // Finite values keep the historical 0..1 clamp.
        internal static float NormalizeBaseBrightness(float value) =>
            LightingFit.IsFinite(value) ? Mathf.Clamp01(value) : 1f;

        internal static Color ApplyBaseBrightness(Color color, float brightness)
        {
            float scale = NormalizeBaseBrightness(brightness);
            return new Color(color.r * scale, color.g * scale, color.b * scale, color.a);
        }

        internal static bool HasIdentityUv(JObject texture)
        {
            if (texture == null) return false;
            if (texture["extensions"] != null) return false;
            return (int?)texture["texCoord"] == null || (int)texture["texCoord"] == 0;
        }

        internal static bool ApplyLightMinimumApproximation(JObject pbr, JObject toon, JObject main,
            JObject result, Color color, float colorMultiplier, LightMinimumApproximation fit)
        {
            if (!fit.Applies || pbr == null || result == null || !HasIdentityUv(main)) return false;
            float scale = fit.baseScale;
            pbr["baseColorFactor"] = new JArray(color.r * scale, color.g * scale, color.b * scale, color.a);
            if (toon?["shadeColorFactor"] is JArray shade)
                for (int channel = 0; channel < 3; channel++)
                    shade[channel] = (float)shade[channel] * scale;
            if (result["extensions"] is JObject extensions)
                extensions.Remove("KHR_materials_emissive_strength");
            float emissive = fit.emissive * colorMultiplier;
            result["emissiveFactor"] = new JArray(emissive, emissive, emissive);
            result["emissiveTexture"] = main.DeepClone();
            return true;
        }

        internal static bool ShouldCompensateLightLimit(VrmExportOptions options, bool lil, float lightLimit,
            float asUnlit, bool hasBakedMain)
        {
            if (!lil || !hasBakedMain || options == null || options.vrmVersion != VrmSpecVersion.Vrm1 ||
                !options.forceMToon || !options.compensateLilToonLightLimit || asUnlit != 0)
                return false;
            return options.UseLegacyLilToonLightLimitFit ? lightLimit <= 1f : lightLimit < 1f;
        }

        internal static LightLimitFit FitLightLimit(Color linearAlbedo, float lightLimit,
            bool prioritizeBrightLighting = false)
        {
            using var timing = MaterialTiming.Measure("lightLimit");
            // VRM 1.0 MToon has no light limit. The default (white-clipping suppression)
            // fit includes the HDR light grid, so it also reduces the default LightMax = 1
            // material. The standard-lighting option covers only the normal exposure range:
            // illumination above 1.0 is tone-mapped by the viewer, prioritizing normally lit
            // appearance over blown-highlight suppression. The 4 x 4 grid gives equal weight
            // to direct/ambient pairs; RGB is fitted in linear light by minimizing mean
            // squared CIE76 (D65). Search resolution 0.001, scale floor 0.8.
            const int steps = 4;
            const float standardLightCeiling = 1f;
            float lightCeiling = prioritizeBrightLighting ? LegacyLightLimitCeiling : standardLightCeiling;
            if (float.IsNaN(lightLimit) || lightLimit >= lightCeiling)
                return new LightLimitFit(1f, 0, 0);
            lightLimit = Mathf.Max(0, lightLimit);
            var cacheKey = new LightLimitCacheKey(linearAlbedo, lightLimit, prioritizeBrightLighting);
            if (MaterialTiming.IsActive && lightLimitCache.TryGetValue(cacheKey, out var cached))
            {
                MaterialTiming.Count("lightLimit");
                return cached;
            }

            var xyz = new Vector3(
                (0.4124f * linearAlbedo.r + 0.3576f * linearAlbedo.g + 0.1805f * linearAlbedo.b) / 0.95047f,
                 0.2126f * linearAlbedo.r + 0.7152f * linearAlbedo.g + 0.0722f * linearAlbedo.b,
                (0.0193f * linearAlbedo.r + 0.1192f * linearAlbedo.g + 0.9505f * linearAlbedo.b) / 1.08883f);
            var lights = new float[steps * steps];
            var targets = new Vector3[lights.Length];
            for (int direct = 0; direct < steps; direct++)
            for (int ambient = 0; ambient < steps; ambient++)
            {
                int i = direct * steps + ambient;
                float light = Mathf.Lerp(0.6f, 1.2f, direct / (steps - 1f)) +
                    Mathf.Lerp(0.2f, 0.6f, ambient / (steps - 1f));
                lights[i] = prioritizeBrightLighting ? light : Mathf.Min(light, standardLightCeiling);
                targets[i] = ToLab(xyz * Mathf.Min(lights[i], lightLimit));
            }

            double beforeError = LightLimitError(lights, targets, xyz, 1f);
            float bestScale = 1f;
            double bestError = beforeError;
            // Descend so a tie retains the scale closest to 1 (including black albedo).
            for (int milliscale = 1000; milliscale >= 800; milliscale--)
            {
                float scale = milliscale / 1000f;
                double error = LightLimitError(lights, targets, xyz, scale);
                if (error < bestError)
                {
                    bestError = error;
                    bestScale = scale;
                }
            }
            if (!prioritizeBrightLighting)
            {
                // Accept a correction only when the before/after comparison shows a real
                // gain. This keeps near-default limits at no change instead of applying a
                // full 20% attenuation for a negligible modeled improvement. The legacy
                // bright-lighting path keeps its unconditional bounded best scale.
                const float minimumAcceptedScale = 0.999f;
                const double minimumRelativeImprovement = 0.01;
                if (bestScale >= minimumAcceptedScale || beforeError <= 0 ||
                    bestError > beforeError * (1 - minimumRelativeImprovement))
                {
                    bestScale = 1f;
                    bestError = beforeError;
                }
            }
            var result = new LightLimitFit(bestScale, beforeError, bestError);
            if (MaterialTiming.IsActive)
            {
                lightLimitCache[cacheKey] = result;
                MaterialTiming.RegisterCleanup(ClearLightLimitCache);
            }
            return result;
        }

        internal static float ComputeLightLimitScale(Color linearAlbedo, float lightLimit,
            bool prioritizeBrightLighting = false) =>
            FitLightLimit(linearAlbedo, lightLimit, prioritizeBrightLighting).scale;

        private static double LightLimitError(float[] lights, Vector3[] targets, Vector3 xyz, float scale)
        {
            double error = 0;
            for (int i = 0; i < lights.Length; i++)
                error += (ToLab(xyz * (lights[i] * scale)) - targets[i]).sqrMagnitude;
            return error;
        }

        private static Vector3 ToLab(Vector3 normalizedXyz)
        {
            double x = LabCurve(normalizedXyz.x), y = LabCurve(normalizedXyz.y), z = LabCurve(normalizedXyz.z);
            return new Vector3((float)(116 * y - 16), (float)(500 * (x - y)), (float)(200 * (y - z)));
        }

        private static double LabCurve(double value) => value > 216.0 / 24389.0
            ? Math.Pow(value, 1.0 / 3.0)
            : (24389.0 / 27.0 * value + 16) / 116.0;

        internal static bool MaterialJsonEqualsIgnoringName(JObject a, JObject b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null) return false;
            int countA = 0;
            foreach (var prop in a.Properties())
            {
                if (prop.Name == "name") continue;
                countA++;
                if (!b.TryGetValue(prop.Name, out var otherVal) || !JToken.DeepEquals(prop.Value, otherVal))
                    return false;
            }
            int countB = 0;
            foreach (var prop in b.Properties())
                if (prop.Name != "name") countB++;
            return countA == countB;
        }

        private static void ApplyUv(JObject result, Material m, string property)
        {
            var scale = m.GetTextureScale(property);
            var offset = m.GetTextureOffset(property);
            ApplyUv(result, scale, offset);
        }
        private static void ApplyUv(JObject result, Vector2 scale, Vector2 offset)
        {
            if (scale != Vector2.one || offset != Vector2.zero)
                result["extensions"] =
                    new JObject { ["KHR_texture_transform"] =
                                      new JObject { ["offset"] = new JArray(offset.x,
                                                                            1 - scale.y - offset.y),
                                                    ["scale"] = new JArray(scale.x, scale.y) } };
        }
        private static int Wrap(TextureWrapMode w) => w == TextureWrapMode.Clamp    ? 33071
                                                      : w == TextureWrapMode.Mirror ? 33648
                                                                                    : 10497;
        private static float FloatOf(Material m, string p,
                                     float d) => m.HasProperty(p) ? m.GetFloat(p) : d;
        private static Color ColorOf(Material m, string p,
                                     Color d) => m.HasProperty(p) ? m.GetColor(p) : d;
    }
}
