using System;
using System.Collections.Generic;
using System.Linq;
using AvatarTransmute.ThirdParty.Newtonsoft.Json.Linq;
using UnityEngine;

namespace AvatarTransmute
{
    // MToon has one additive, view-dependent MatCap and one UV0 rim mask.
    // Encode compatible lilToon layers into that MatCap; never paint a view-dependent
    // highlight onto the base texture or silently reinterpret non-additive modes.
    internal static class MatcapWriter
    {
        private sealed class Layer
        {
            internal Texture image, mask;
            internal string label, maskProperty;
            internal Color tint;
            internal float blend, lighting, shadowMask, mainStrength;
            internal Color linearTint;
            internal Color albedoTint = Color.white;
            internal float gain, rimLightingMix;
        }

        private readonly struct LayerInputKey : IEquatable<LayerInputKey>
        {
            private readonly Texture image;
            private readonly int width, height, anisoLevel;
            private readonly FilterMode filterMode;
            private readonly TextureWrapMode wrapU, wrapV;
            private readonly float mipMapBias;
            private readonly Color linearTint;
            private readonly Color albedoTint;
            private readonly float blend, gain;

            internal LayerInputKey(Layer layer)
            {
                image = layer.image;
                width = image ? image.width : 0;
                height = image ? image.height : 0;
                anisoLevel = image ? image.anisoLevel : 0;
                filterMode = image ? image.filterMode : FilterMode.Point;
                wrapU = image ? image.wrapModeU : TextureWrapMode.Clamp;
                wrapV = image ? image.wrapModeV : TextureWrapMode.Clamp;
                mipMapBias = image ? image.mipMapBias : 0;
                linearTint = layer.linearTint;
                albedoTint = layer.albedoTint;
                blend = layer.blend;
                gain = layer.gain;
            }

            internal bool IsFinite => image && Finite(mipMapBias) && Finite(linearTint.r) &&
                Finite(linearTint.g) && Finite(linearTint.b) && Finite(linearTint.a) &&
                Finite(albedoTint.r) && Finite(albedoTint.g) && Finite(albedoTint.b) &&
                Finite(blend) && Finite(gain);

            public bool Equals(LayerInputKey other) => object.ReferenceEquals(image, other.image) &&
                width == other.width && height == other.height && anisoLevel == other.anisoLevel &&
                filterMode == other.filterMode && wrapU == other.wrapU && wrapV == other.wrapV &&
                mipMapBias.Equals(other.mipMapBias) && Equal(linearTint, other.linearTint) &&
                Equal(albedoTint, other.albedoTint) &&
                blend.Equals(other.blend) && gain.Equals(other.gain);

            public override bool Equals(object obj) => obj is LayerInputKey other && Equals(other);

            public override int GetHashCode()
            {
                unchecked
                {
                    int hash = image ? image.GetInstanceID() : 0;
                    hash = hash * 397 ^ width;
                    hash = hash * 397 ^ height;
                    hash = hash * 397 ^ anisoLevel;
                    hash = hash * 397 ^ (int)filterMode;
                    hash = hash * 397 ^ (int)wrapU;
                    hash = hash * 397 ^ (int)wrapV;
                    hash = hash * 397 ^ mipMapBias.GetHashCode();
                    hash = hash * 397 ^ linearTint.GetHashCode();
                    hash = hash * 397 ^ albedoTint.GetHashCode();
                    hash = hash * 397 ^ blend.GetHashCode();
                    return hash * 397 ^ gain.GetHashCode();
                }
            }
        }

        private readonly struct ComposeCacheKey : IEquatable<ComposeCacheKey>
        {
            private readonly LayerInputKey[] layers;
            private readonly int maxSize;
            private readonly ColorSpace colorSpace;
            private readonly bool bakeGainIntoLdr;
            internal readonly bool valid;

            internal ComposeCacheKey(List<Layer> source, int maxSize, bool bakeGainIntoLdr)
            {
                this.maxSize = maxSize;
                colorSpace = QualitySettings.activeColorSpace;
                this.bakeGainIntoLdr = bakeGainIntoLdr;
                layers = new LayerInputKey[source.Count];
                valid = source.Count > 0;
                for (int i = 0; i < source.Count; i++)
                {
                    layers[i] = new LayerInputKey(source[i]);
                    if (!layers[i].IsFinite) valid = false;
                }
            }

            public bool Equals(ComposeCacheKey other)
            {
                if (maxSize != other.maxSize || colorSpace != other.colorSpace ||
                    bakeGainIntoLdr != other.bakeGainIntoLdr || layers == null || other.layers == null ||
                    layers.Length != other.layers.Length)
                    return false;
                for (int i = 0; i < layers.Length; i++)
                    if (!layers[i].Equals(other.layers[i])) return false;
                return true;
            }

            public override bool Equals(object obj) => obj is ComposeCacheKey other && Equals(other);

            public override int GetHashCode()
            {
                unchecked
                {
                    int hash = maxSize;
                    hash = hash * 397 ^ (int)colorSpace;
                    hash = hash * 397 ^ (bakeGainIntoLdr ? 1 : 0);
                    if (layers != null)
                        for (int i = 0; i < layers.Length; i++) hash = hash * 397 ^ layers[i].GetHashCode();
                    return hash;
                }
            }
        }

        private readonly struct ComposedMatcap
        {
            internal readonly byte[] png;
            internal readonly int width, height;
            internal readonly float intensity, peak;

            internal ComposedMatcap(byte[] png, int width, int height, float intensity, float peak)
            {
                this.png = png;
                this.width = width;
                this.height = height;
                this.intensity = intensity;
                this.peak = peak;
            }
        }

        private static readonly Dictionary<ComposeCacheKey, ComposedMatcap> composedCache =
            new Dictionary<ComposeCacheKey, ComposedMatcap>();
        private const long MaxComposedPngBytes = 32L * 1024 * 1024;
        private const long MaxComposedPngEntryBytes = 8L * 1024 * 1024;
        private const int MaxComposedCacheEntries = 128;
        private static long composedPngBytes;

        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

        private static bool Equal(Color a, Color b) => a.r.Equals(b.r) && a.g.Equals(b.g) &&
            a.b.Equals(b.b) && a.a.Equals(b.a);

        private static void ClearComposedCache()
        {
            composedCache.Clear();
            composedPngBytes = 0;
        }

        private static void CacheComposition(ComposeCacheKey key, byte[] png, int width, int height,
            float intensity, float peak)
        {
            if (!MaterialTiming.IsActive || !key.valid || png == null ||
                png.Length > MaxComposedPngEntryBytes || composedPngBytes + png.Length > MaxComposedPngBytes ||
                composedCache.Count >= MaxComposedCacheEntries || composedCache.ContainsKey(key))
                return;
            byte[] stored = MaterialTiming.IsDeferredPng(png) ? png : (byte[])png.Clone();
            composedCache.Add(key, new ComposedMatcap(stored, width, height, intensity, peak));
            composedPngBytes += png.Length;
            MaterialTiming.RegisterCleanup(ClearComposedCache);
        }

        internal static bool HasAny(Material material)
        {
            if (!material) return false;
            if (LilToonBaker.IsLilToon(material))
                return Enabled(material, "_UseMatCap") || Enabled(material, "_UseMatCap2nd");
            bool native = material.HasProperty("_MatcapTex") && material.GetTexture("_MatcapTex") &&
                (!material.HasProperty("_MatcapColor") ||
                 material.GetColor("_MatcapColor").maxColorComponent > 0.0001f);
            return native || (material.HasProperty("_SphereAdd") && material.GetTexture("_SphereAdd"));
        }

        // Side-effect free eligibility check; layer selection is shared with Write.
        internal static bool ExportsLilMatcap(Material m, VrmExportOptions options)
        {
            if (!options.exportMatcap || !options.forceMToon || !LilToonBaker.IsLilToon(m)) return false;
            var layers = new List<Layer>();
            AddLilLayer(m, null, "", layers);
            AddLilLayer(m, null, "2nd", layers);
            return CanExportLayers(layers, options.vrmVersion);
        }

        private static bool CanExportLayers(List<Layer> layers, VrmSpecVersion version)
        {
            return layers.Count > 0 && (version != VrmSpecVersion.Vrm0 || !layers[0].mask);
        }

        internal static void Write(Material source, GlbBuilder glb, VrmExportOptions options,
            AvatarReport report, JObject mtoon, byte[] albedoPng = null,
            bool includeFirst = true, bool includeSecond = true)
        {
            using var timing = MaterialTiming.Measure("matcap");
            if (!HasAny(source)) return;
            if (!options.exportMatcap)
            {
                report.Add(Severity.Info, "MATCAP_DISABLED", source.name, "設定によりMatCapを出力しませんでした。");
                return;
            }
            if (!options.forceMToon)
            {
                report.Add(Severity.Warning, "MATCAP_REQUIRES_MTOON", source.name,
                    "MatCapにはMToonが必要です。MToonへ変換をONにしてください。");
                return;
            }

            var layers = new List<Layer>();
            if (LilToonBaker.IsLilToon(source))
            {
                if (includeFirst) AddLilLayer(source, report, "", layers);
                if (includeSecond) AddLilLayer(source, report, "2nd", layers);
            }
            else
            {
                string property = source.HasProperty("_MatcapTex") && source.GetTexture("_MatcapTex") &&
                    (!source.HasProperty("_MatcapColor") || source.GetColor("_MatcapColor").maxColorComponent > 0.0001f)
                    ? "_MatcapTex" : "_SphereAdd";
                var image = source.GetTexture(property);
                if (image && !(image is Texture2D))
                    report.Add(Severity.Warning, "MATCAP_TEXTURE_UNSUPPORTED", source.name,
                        property + " はTexture2Dではないため出力を省略しました。");
                else if (image)
                    layers.Add(new Layer { image = image, label = property,
                        tint = property == "_MatcapTex" && source.HasProperty("_MatcapColor")
                            ? source.GetColor("_MatcapColor") : Color.white, blend = 1 });
            }
            if (layers.Count == 0) return;
            bool lil = LilToonBaker.IsLilToon(source);
            bool vrm0 = options.vrmVersion == VrmSpecVersion.Vrm0;
            float lightMax = FloatOf(source, "_LightMaxLimit", 1);
            Color mainTint = lil && source.HasProperty("_Color") ? source.GetColor("_Color").linear : Color.white;
            foreach (var layer in layers)
            {
                (layer.gain, layer.rimLightingMix) = LightingFactors(layer.lighting, lightMax, options.vrmVersion);
                layer.linearTint = ApplyMainTint(layer.tint.linear, mainTint, layer.mainStrength);
            }

            // Two independent UV masks cannot be expressed by MToon's single rimMultiplyTexture.
            if (layers.Count > 1 && !SameMask(source, layers[0], layers[1]))
            {
                report.Add(Severity.Warning, "MATCAP_SECOND_MASK_UNSUPPORTED", source.name,
                    "第1・第2MatCapのマスクが異なるため、第1MatCapのみ出力しました。第2レイヤーは元材質で事前に合成してください。");
                layers.RemoveAt(1);
            }
            if (layers.Count > 1 && layers[0].rimLightingMix != layers[1].rimLightingMix)
            {
                report.Add(Severity.Warning, "MATCAP_SECOND_LIGHTING_UNSUPPORTED", source.name,
                    "第1・第2MatCapの照明係数が異なるため、第1MatCapのみ出力しました。");
                layers.RemoveAt(1);
            }
            if (!CanExportLayers(layers, options.vrmVersion))
            {
                report.Add(Severity.Warning, "VRM0_MATCAP_MASK_UNSUPPORTED", source.name,
                    "VRM 0.xの_SphereAddはUVマスクを参照しません。MatCapが全面へ広がるのを避けるため動的MatCapを省略しました。黒い主色の場合だけ代表色を静的に補います。");
                return;
            }

            // lilToon multiplies the Add MatCap by the per-pixel albedo (_MatCapMainStrength)
            // and attenuates it by the toon shadow term (_MatCapShadowMask). MToon has no
            // shadow term, so VRM1 carries the albedo in rimMultiplyTexture (which scales
            // only rim+matcap; parametric rim stays black) and VRM0, whose _SphereAdd is
            // unlit and unmasked, folds a representative albedo and shadow factor into the
            // sphere image. Materials without MainStrength keep the baseline output exactly.
            bool wantsAlbedo = lil && albedoPng != null && layers.Exists(layer => layer.mainStrength > 0.0001f);
            byte[] albedoMaskPng = null;
            bool albedoMasked = false;
            {
                if (wantsAlbedo)
                {
                    if (!MaterialTiming.TryGetPixels(albedoPng, out var albedoPixels, out int albedoW, out int albedoH))
                        throw new InvalidOperationException("MatCap用のアルベド画像を読み戻せません。");
                    if (vrm0)
                    {
                        Color mean = MeanLinearAlbedo(albedoPixels);
                        foreach (var layer in layers)
                        {
                            float shadow = ShadowScale(layer.shadowMask);
                            var tint = AlbedoTint(mean, layer.mainStrength);
                            layer.albedoTint = new Color(tint.r * shadow, tint.g * shadow, tint.b * shadow, 1);
                            // The representative albedo already contains the main tint.
                            layer.linearTint = layer.tint.linear;
                        }
                        report.Add(Severity.Info, "LILTOON_MATCAP_ALBEDO_SCALE", source.name,
                            $"VRM 0.xの_SphereAddはUVマスクも照明も持たないため、MainStrength={layers[0].mainStrength:F2} の主色乗算を代表アルベド " +
                            $"({mean.r:F3}, {mean.g:F3}, {mean.b:F3}) (linear) で、ShadowMask={layers[0].shadowMask:F2} の影減衰を代表係数 " +
                            $"{EstimatedShadowMix:F2} でMatCap画像へ折り込みました。画素ごとの模様と影の境界は近似です。");
                    }
                    else if (!layers.Exists(layer => layer.mask))
                    {
                        var strengths = layers.ConvertAll(layer => layer.mainStrength);
                        float shadow = 1f;
                        foreach (var layer in layers)
                            shadow *= ShadowScale(layer.shadowMask);
                        var maskPixels = AlbedoMaskPixels(albedoPixels, strengths, shadow);
                        albedoMaskPng = MaterialTiming.EncodeToPng(maskPixels, albedoW, albedoH, false);
                        albedoMasked = true;
                        foreach (var layer in layers)
                            layer.linearTint = layer.tint.linear;
                        report.Add(Severity.Info, "LILTOON_MATCAP_ALBEDO_MASK", source.name,
                            $"MainStrength={layers[0].mainStrength:F2} の主色乗算をrimMultiplyTextureへ画素ごとにベイクし、ShadowMask={layers[0].shadowMask:F2} の影減衰を代表係数 " +
                            $"{EstimatedShadowMix:F2} で近似しました。MToonのMatCapはUVマスクで主色を掛けますが、影の境界は再現しません。");
                    }
                }
                var cacheKey = new ComposeCacheKey(layers, options.maxTextureSize, lil && vrm0);
                byte[] png = null;
                int width = 0, height = 0;
                float intensity = 0, peak = 0;
                bool cached = false;
                if (MaterialTiming.IsActive && cacheKey.valid)
                {
                    using (MaterialTiming.Measure("matcapCompose"))
                    {
                        if (composedCache.TryGetValue(cacheKey, out var composition))
                        {
                            png = MaterialTiming.IsDeferredPng(composition.png)
                                ? composition.png
                                : (byte[])composition.png.Clone();
                            width = composition.width;
                            height = composition.height;
                            intensity = composition.intensity;
                            peak = composition.peak;
                            MaterialTiming.Count("matcapComposeCache");
                            cached = true;
                        }
                    }
                }
                if (!cached)
                {
                    var decoded = new DecodedLayerPixels[layers.Count];
                    for (int j = 0; j < layers.Count; j++)
                    {
                        var px = TextureEncoder.ReadPixels(layers[j].image, options.maxTextureSize, false, out int dw, out int dh);
                        decoded[j] = new DecodedLayerPixels { pixels = px, width = dw, height = dh };
                        if (dw > width) width = dw;
                        if (dh > height) height = dh;
                    }
                    width = Mathf.Min(options.maxTextureSize, width);
                    height = Mathf.Min(options.maxTextureSize, height);
                    // Keep a 1:1 image when possible; each layer is sampled using its own source UV.
                    using (MaterialTiming.Measure("matcapCompose"))
                        png = Compose(decoded, layers, width, height, lil && vrm0, out intensity, out peak);
                    CacheComposition(cacheKey, png, width, height, intensity, peak);
                }
                int index = glb.Texture(png, 33071, 33071, 9729);
                mtoon["matcapTexture"] = new JObject { ["index"] = index };
                mtoon["matcapFactor"] = new JArray(intensity, intensity, intensity);
                mtoon["rimLightingMixFactor"] = layers[0].rimLightingMix;
                var mask = layers[0].mask;
                if (albedoMaskPng != null)
                {
                    var mainTexture = source.HasProperty("_MainTex") ? source.GetTexture("_MainTex") : null;
                    int maskIndex = glb.Texture(albedoMaskPng,
                        Wrap(mainTexture ? mainTexture.wrapModeU : TextureWrapMode.Clamp),
                        Wrap(mainTexture ? mainTexture.wrapModeV : TextureWrapMode.Clamp), 9729);
                    var maskInfo = new JObject { ["index"] = maskIndex };
                    ApplyMaskUv(maskInfo, source, "_MainTex");
                    mtoon["rimMultiplyTexture"] = maskInfo;
                }
                else if (mask)
                {
                    // lilToon multiplies Add per RGB channel; UniVRM reads this slot as sRGB.
                    byte[] maskPng = TextureEncoder.Png(mask, options.maxTextureSize, false);
                    int maskIndex = glb.Texture(maskPng, Wrap(mask.wrapModeU), Wrap(mask.wrapModeV), 9729);
                    var maskInfo = new JObject { ["index"] = maskIndex };
                    ApplyMaskUv(maskInfo, source, layers[0].maskProperty);
                    mtoon["rimMultiplyTexture"] = maskInfo;
                }
                report.Add(Severity.Info, "MATCAP_EXPORTED", source.name,
                    string.Join(" + ", layers.Select(x => x.label)) +
                    $" → MToon MatCap {width}x{height}; 強度 {intensity:F3}; UVマスク {(mask || albedoMasked ? "あり" : "なし")}。視線方向に追従します。");
                if (lil)
                {
                    foreach (var layer in layers)
                        report.Add(Severity.Info, "LILTOON_MATCAP_GAIN", source.name,
                            FormattableString.Invariant(
                                $"{layer.label}: Blend={layer.blend:F3}, EnableLighting={layer.lighting:F3}, LightMaxLimit={lightMax:F3}, ReferenceLightGain={layer.gain:F3}, MainStrength={layer.mainStrength:F3}, LinearTint=({layer.linearTint.r:F3}, {layer.linearTint.g:F3}, {layer.linearTint.b:F3}), ShadowMask={layer.shadowMask:F3}, RimLightingMix={layer.rimLightingMix:F0}, BlendMask={(mask || albedoMasked ? "RGB rimMultiplyTexture" : "none")}. ") +
                            "View mapping is approximated by MToon. " +
                            (albedoMasked ? "MainStrength is baked per pixel into rimMultiplyTexture. " :
                                layer.mainStrength > 0 && !vrm0 ? "MainStrength uses the uniform main tint; textured albedo variation is omitted. " : "") +
                            (layer.albedoTint != Color.white ? $"MeanAlbedoScale=({layer.albedoTint.r:F3}, {layer.albedoTint.g:F3}, {layer.albedoTint.b:F3}). " : "") +
                            (layer.shadowMask > 0 ? (wantsAlbedo ? "ShadowMask uses a representative attenuation; per-pixel shadow boundaries are omitted. " : "Per-pixel lilToon shadow masking is omitted. ") : "") +
                            (layer.lighting > 0 && layer.lighting < 1 && !vrm0 ? "Partial lilToon lighting uses MToon's lit mode. " : ""));
                }
                if (peak > 1.001f && vrm0)
                    report.Add(Severity.Warning, "VRM0_MATCAP_HDR_APPROXIMATION", source.name,
                        "VRM 0.xの_SphereAddはMatCap強度を持たないため、HDRの強さは近似になります。");
                if (vrm0 && layers.Any(layer => layer.lighting > 0))
                    report.Add(Severity.Warning, "VRM0_MATCAP_LIGHTING_APPROXIMATION", source.name,
                        "VRM 0.xの_SphereAddはMatCap独立の照明係数を持たないため、光への反応は近似になります。");
            }
        }

        private static void AddLilLayer(Material source, AvatarReport report, string suffix, List<Layer> layers)
        {
            string enabled = suffix.Length == 0 ? "_UseMatCap" : "_UseMatCap2nd";
            if (!Enabled(source, enabled)) return;
            string prefix = "_MatCap" + suffix;
            int mode = source.HasProperty(prefix + "BlendMode")
                ? Mathf.RoundToInt(source.GetFloat(prefix + "BlendMode")) : 1;
            if (mode != 1)
            {
                report?.Add(Severity.Warning, "MATCAP_BLEND_UNSUPPORTED", source.name,
                    prefix + " の合成モード " + mode + " はMToonの加算MatCapと異なるため、このレイヤーは省略しました。");
                return;
            }
            var image = source.HasProperty(prefix + "Tex") ? source.GetTexture(prefix + "Tex") : null;
            if (!image)
            {
                report?.Add(Severity.Warning, "MATCAP_TEXTURE_MISSING", source.name,
                    prefix + "Tex が設定されていないためMatCapを出力できません。");
                return;
            }
            if (!(image is Texture2D))
            {
                report?.Add(Severity.Warning, "MATCAP_TEXTURE_UNSUPPORTED", source.name,
                    prefix + "Tex はTexture2Dではないため省略しました。");
                return;
            }
            float blend = Mathf.Clamp01(FloatOf(source, prefix + "Blend", 1));
            var tint = source.HasProperty(prefix + "Color") ? source.GetColor(prefix + "Color") : Color.white;
            if (blend * tint.a < 0.0001f) return;
            string maskProperty = prefix + "BlendMask";
            var mask = source.HasProperty(maskProperty) ? source.GetTexture(maskProperty) : null;
            if (mask && !(mask is Texture2D))
            {
                report?.Add(Severity.Warning, "MATCAP_MASK_UNSUPPORTED", source.name,
                    maskProperty + " はTexture2Dではないため、このMatCapレイヤーを省略しました。");
                return;
            }
            if (source.HasProperty(prefix + "TexUVMode") && source.GetFloat(prefix + "TexUVMode") != 0)
                report?.Add(Severity.Warning, "MATCAP_UV_MODE_APPROXIMATION", source.name,
                    prefix + "Tex の特殊UVモードはMToonの視線方向UVに近似されます。");
            layers.Add(new Layer { image = image, mask = mask, maskProperty = maskProperty,
                label = prefix + "Tex", tint = tint, blend = blend,
                lighting = Mathf.Clamp01(FloatOf(source, prefix + "EnableLighting", 0)),
                shadowMask = Mathf.Clamp01(FloatOf(source, prefix + "ShadowMask", 0)),
                mainStrength = Mathf.Clamp01(FloatOf(source, prefix + "MainStrength", 0)) });
        }

        private static bool SameMask(Material source, Layer a, Layer b) =>
            a.mask == b.mask && (!a.mask ||
                (source.GetTextureScale(a.maskProperty) == source.GetTextureScale(b.maskProperty) &&
                 source.GetTextureOffset(a.maskProperty) == source.GetTextureOffset(b.maskProperty)));

        internal static (float gain, float rimLightingMix) LightingFactors(
            float lighting, float lightMax, VrmSpecVersion version)
        {
            // Fit lilToon's lerp(1, min(light, limit), lighting) at unit white light.
            // MToon has no material-specific dynamic light clamp.
            float gain = Mathf.Lerp(1, Mathf.Clamp01(lightMax), lighting);
            return (gain, version == VrmSpecVersion.Vrm1 && lighting > 0 ? 1 : 0);
        }

        internal static Color ApplyMainTint(Color matcap, Color main, float strength) =>
            new Color(matcap.r * Mathf.Lerp(1, main.r, strength),
                matcap.g * Mathf.Lerp(1, main.g, strength),
                matcap.b * Mathf.Lerp(1, main.b, strength), matcap.a);

        // lilToon attenuates the Add MatCap by fd.shadowmix, the toon shadow ramp (0..1)
        // multiplied by the static AO mask. MToon has no equivalent term and VRM0's
        // _SphereAdd is unlit, so a single representative value is the best uniform
        // approximation. Lit hair under a front key light sits near 0.7-0.8 (ramp x AO)
        // and shadowed hair near 0.2; 0.7 keeps lit strands accurate while pulling the
        // unlit sphere toward the shadowed average instead of full strength.
        internal const float EstimatedShadowMix = 0.7f;

        internal static float ShadowScale(float shadowMask) => Mathf.Lerp(1f, EstimatedShadowMix, shadowMask);

        internal static Color MeanLinearAlbedo(Color32[] pixels)
        {
            if (pixels == null || pixels.Length == 0) return Color.white;
            var lut = FastPixelUtility.SrgbByteToLinear;
            double r = 0, g = 0, b = 0, weight = 0;
            int chunks = pixels.Length >= 65536 ? Math.Min(16, Environment.ProcessorCount) : 1;
            if (chunks <= 1)
            {
                for (int i = 0; i < pixels.Length; i++)
                {
                    var pixel = pixels[i];
                    float a = pixel.a * (1f / 255f);
                    r += lut[pixel.r] * a; g += lut[pixel.g] * a; b += lut[pixel.b] * a;
                    weight += a;
                }
            }
            else
            {
                var rR = new double[chunks]; var rG = new double[chunks];
                var rB = new double[chunks]; var rW = new double[chunks];
                int chunkSize = (pixels.Length + chunks - 1) / chunks;
                System.Threading.Tasks.Parallel.For(0, chunks, c =>
                {
                    int start = c * chunkSize;
                    int end = Math.Min(pixels.Length, start + chunkSize);
                    double lr = 0, lg = 0, lb = 0, lw = 0;
                    for (int i = start; i < end; i++)
                    {
                        var pixel = pixels[i];
                        float a = pixel.a * (1f / 255f);
                        lr += lut[pixel.r] * a; lg += lut[pixel.g] * a; lb += lut[pixel.b] * a;
                        lw += a;
                    }
                    rR[c] = lr; rG[c] = lg; rB[c] = lb; rW[c] = lw;
                });
                for (int c = 0; c < chunks; c++) { r += rR[c]; g += rG[c]; b += rB[c]; weight += rW[c]; }
            }
            if (weight <= 1e-6) return Color.white;
            return new Color((float)(r / weight), (float)(g / weight), (float)(b / weight), 1);
        }

        internal static Color AlbedoTint(Color mean, float strength) =>
            new Color(Mathf.Lerp(1, mean.r, strength), Mathf.Lerp(1, mean.g, strength),
                Mathf.Lerp(1, mean.b, strength), 1);

        // Per-pixel main-color multiply for MToon's rimMultiplyTexture, stored sRGB.
        // shadowScale folds the representative _MatCapShadowMask attenuation into the mask.
        internal static Color32[] AlbedoMaskPixels(Color32[] albedo, IList<float> strengths, float shadowScale = 1f)
        {
            var result = new Color32[albedo.Length];
            int count = strengths.Count;
            System.Threading.Tasks.Parallel.For(0, albedo.Length, i =>
            {
                Color32 c = albedo[i];
                float lr = FastPixelUtility.SrgbByteToLinear[c.r];
                float lg = FastPixelUtility.SrgbByteToLinear[c.g];
                float lb = FastPixelUtility.SrgbByteToLinear[c.b];
                float r = 1f, g = 1f, b = 1f;
                for (int s = 0; s < count; s++)
                {
                    float strength = strengths[s];
                    r *= Mathf.Lerp(1f, lr, strength);
                    g *= Mathf.Lerp(1f, lg, strength);
                    b *= Mathf.Lerp(1f, lb, strength);
                }
                result[i] = new Color32(
                    FastPixelUtility.LinearToSrgbByte(r * shadowScale),
                    FastPixelUtility.LinearToSrgbByte(g * shadowScale),
                    FastPixelUtility.LinearToSrgbByte(b * shadowScale),
                    255);
            });
            return result;
        }

        private struct DecodedLayerPixels
        {
            internal Color32[] pixels;
            internal int width;
            internal int height;
        }

        private static byte[] Compose(DecodedLayerPixels[] images, List<Layer> layers, int width, int height,
            bool bakeGainIntoLdr, out float intensity, out float peak)
        {
            var values = new Color[width * height];
            float maximum = 0f;
            object maxLock = new object();
            float invW = 1f / width, invH = 1f / height;
            System.Threading.Tasks.Parallel.For(0, height,
                () => 0f,
                (y, _, localMax) =>
                {
                    float v = (y + 0.5f) * invH;
                    int rowOffset = y * width;
                    for (int x = 0; x < width; x++)
                    {
                        float u = (x + 0.5f) * invW;
                        int i = rowOffset + x;
                        Color sum = Color.black;
                        for (int j = 0; j < images.Length; j++)
                        {
                            var img = images[j];
                            Color sample = (img.width == width && img.height == height)
                                ? FastPixelUtility.ToLinear(img.pixels[i])
                                : FastPixelUtility.SampleBilinearLinear(img.pixels, img.width, img.height,
                                    TextureWrapMode.Clamp, TextureWrapMode.Clamp, u, v);
                            var layer = layers[j];
                            Color tint = layer.linearTint;
                            float weight = Mathf.Clamp01(sample.a) * Mathf.Clamp01(tint.a) * layer.blend * layer.gain;
                            sum.r += sample.r * tint.r * weight * layer.albedoTint.r;
                            sum.g += sample.g * tint.g * weight * layer.albedoTint.g;
                            sum.b += sample.b * tint.b * weight * layer.albedoTint.b;
                        }
                        values[i] = sum;
                        if (sum.r > localMax) localMax = sum.r;
                        if (sum.g > localMax) localMax = sum.g;
                        if (sum.b > localMax) localMax = sum.b;
                    }
                    return localMax;
                },
                localMax => { lock (maxLock) { if (localMax > maximum) maximum = localMax; } });

            peak = maximum;
            // _SphereAdd only receives the image. Preserve sub-white values and clip HDR.
            intensity = bakeGainIntoLdr ? 1 : Mathf.Max(1, maximum);
            float invIntensity = 1f / intensity;
            var pixels = new Color32[values.Length];
            System.Threading.Tasks.Parallel.For(0, values.Length, i =>
            {
                var c = values[i];
                pixels[i] = new Color32(
                    FastPixelUtility.LinearToSrgbByte(c.r * invIntensity),
                    FastPixelUtility.LinearToSrgbByte(c.g * invIntensity),
                    FastPixelUtility.LinearToSrgbByte(c.b * invIntensity),
                    255);
            });
            return MaterialTiming.EncodeToPng(pixels, width, height, false);
        }

        private static void ApplyMaskUv(JObject info, Material material, string property)
        {
            var scale = material.GetTextureScale(property);
            var offset = material.GetTextureOffset(property);
            if (scale == Vector2.one && offset == Vector2.zero) return;
            info["extensions"] = new JObject { ["KHR_texture_transform"] = new JObject {
                ["offset"] = new JArray(offset.x, 1 - scale.y - offset.y),
                ["scale"] = new JArray(scale.x, scale.y) } };
        }

        private static byte Byte(float value) => (byte)Mathf.RoundToInt(Mathf.Clamp01(value) * 255);
        private static float FloatOf(Material material, string property, float fallback) =>
            material.HasProperty(property) ? material.GetFloat(property) : fallback;
        private static bool Enabled(Material m, string property) => m.HasProperty(property) && m.GetFloat(property) != 0;
        private static int Wrap(TextureWrapMode mode) => mode == TextureWrapMode.Clamp ? 33071 :
            mode == TextureWrapMode.Mirror ? 33648 : 10497;
    }
}
