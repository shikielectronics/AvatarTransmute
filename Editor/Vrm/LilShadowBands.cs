using System;
using System.Collections.Generic;
using UnityEngine;

namespace AvatarTransmute
{
    // Fit the direct-light color ramp with a single shade endpoint and transition.
    internal static class LilShadowBands
    {
        private const int SampleCount = 64;

        private struct Band
        {
            internal Vector3 multiplier;   // shadow color relative to albedo (before ShadowStrength)
            internal float upper, lower;   // lighting-factor range [lower, upper] covered by the band
        }

        private readonly struct ResolveCacheKey : System.IEquatable<ResolveCacheKey>
        {
            private readonly Material material;
            private readonly bool linear;

            internal ResolveCacheKey(Material material, bool linear)
            {
                this.material = material;
                this.linear = linear;
            }

            public bool Equals(ResolveCacheKey other) =>
                object.ReferenceEquals(material, other.material) && linear == other.linear;

            public override bool Equals(object obj) => obj is ResolveCacheKey other && Equals(other);

            public override int GetHashCode()
            {
                unchecked { return ((material ? material.GetInstanceID() : 0) * 397) ^ (linear ? 1 : 0); }
            }
        }

        private readonly struct MeanTextureKey : System.IEquatable<MeanTextureKey>
        {
            private readonly Texture texture;
            private readonly int width, height, anisoLevel;
            private readonly bool linear;
            private readonly FilterMode filterMode;
            private readonly TextureWrapMode wrapU, wrapV;
            private readonly float mipMapBias;

            internal MeanTextureKey(Texture texture, bool linear)
            {
                this.texture = texture;
                width = texture.width;
                height = texture.height;
                anisoLevel = texture.anisoLevel;
                filterMode = texture.filterMode;
                wrapU = texture.wrapModeU;
                wrapV = texture.wrapModeV;
                mipMapBias = texture.mipMapBias;
                this.linear = linear;
            }

            public bool Equals(MeanTextureKey other) => object.ReferenceEquals(texture, other.texture) &&
                width == other.width && height == other.height && anisoLevel == other.anisoLevel &&
                filterMode == other.filterMode && wrapU == other.wrapU && wrapV == other.wrapV &&
                mipMapBias.Equals(other.mipMapBias) && linear == other.linear;

            public override bool Equals(object obj) => obj is MeanTextureKey other && Equals(other);

            public override int GetHashCode()
            {
                unchecked
                {
                    int hash = texture ? texture.GetInstanceID() : 0;
                    hash = hash * 397 ^ width;
                    hash = hash * 397 ^ height;
                    hash = hash * 397 ^ anisoLevel;
                    hash = hash * 397 ^ (int)filterMode;
                    hash = hash * 397 ^ (int)wrapU;
                    hash = hash * 397 ^ (int)wrapV;
                    hash = hash * 397 ^ mipMapBias.GetHashCode();
                    return hash * 397 ^ (linear ? 1 : 0);
                }
            }
        }

        private static readonly Dictionary<ResolveCacheKey, Result> resolveCache =
            new Dictionary<ResolveCacheKey, Result>();
        private static readonly Dictionary<MeanTextureKey, Color> meanTextureCache =
            new Dictionary<MeanTextureKey, Color>();

        private static void ClearResolveCache() => resolveCache.Clear();
        private static void ClearMeanTextureCache() => meanTextureCache.Clear();

        internal struct Result
        {
            internal Vector3 multiplier;   // color to tint the baked albedo with for the MToon shade
            internal float border, blur;   // fitted transition in lilToon coordinates
            internal int boundary;         // original shadow channel used for AO
            internal int inputBands;       // number of bands before the reduction (2..4)
            internal string description;   // human readable decision for the report
            internal double integratedError, previousIntegratedError;
        }

        internal static Result Resolve(Material m)
        {
            using var timing = MaterialTiming.Measure("shadowFit");
            bool linear = QualitySettings.activeColorSpace == ColorSpace.Linear;
            var cacheKey = new ResolveCacheKey(m, linear);
            if (MaterialTiming.IsActive && resolveCache.TryGetValue(cacheKey, out var cached))
            {
                MaterialTiming.Count("shadowFit");
                return cached;
            }

            var albedo = Albedo(m);
            float strength = Mathf.Clamp01(F(m, "_ShadowStrength", 1));
            var layers = new List<(Color color, float border, float blur)>
            {
                (C(m, "_ShadowColor", Color.white), F(m, "_ShadowBorder", 0.5f), F(m, "_ShadowBlur", 0.1f))
            };
            var originalIndices = new List<int> { 0 };
            foreach (var suffix in new[] { "2nd", "3rd" })
            {
                if (!m.HasProperty("_Shadow" + suffix + "Color")) continue;
                var c = m.GetColor("_Shadow" + suffix + "Color");
                if (c.a <= 0.001f) continue;
                layers.Add((c, F(m, "_Shadow" + suffix + "Border", 0.5f), F(m, "_Shadow" + suffix + "Blur", 0.1f)));
                originalIndices.Add(suffix == "2nd" ? 1 : 2);
            }
            var previous = ResolvePrevious(albedo, strength, layers);
            if (layers.Count == 1)
            {
                CacheResolved(cacheKey, previous);
                return previous;
            }

            var value = m.HasProperty("_MainTexHSVG") ? Mathf.Max(0, m.GetVector("_MainTexHSVG").z) : 1f;
            var main = MeanTexture(TextureOf(m, "_MainTex"), Color.white, linear);
            var lit = Rgb(main) * value;
            lit = Vector3.Scale(lit, Rgb(InWorkingSpace(C(m, "_Color", Color.white), linear)));
            var shadowTextures = new Color[layers.Count];
            for (int i = 0; i < layers.Count; i++)
            {
                int channel = originalIndices[i];
                string suffix = channel == 0 ? "" : channel == 1 ? "2nd" : "3rd";
                shadowTextures[i] = MeanTexture(TextureOf(m, "_Shadow" + suffix + "ColorTex"), Color.clear, linear);
            }

            // The existing shade bake uses the first shadow image as its RGB base when present.
            var bakeBase = TextureOf(m, "_ShadowColorTex") ? shadowTextures[0] : new Color(lit.x, lit.y, lit.z, main.a);
            float mask = MeanTexture(TextureOf(m, "_ShadowStrengthMask"), Color.white, linear).r;
            float sourceStrength = (linear ? strength : (float)Lin(strength)) * mask;
            float mainStrength = Mathf.Clamp01(F(m, "_ShadowMainStrength", 0));
            var result = Fit(lit, Rgb(bakeBase), sourceStrength, strength * mask * bakeBase.a,
                mainStrength, mainStrength * mask * main.a, layers, shadowTextures, linear, previous);
            result.boundary = originalIndices[result.boundary];
            CacheResolved(cacheKey, result);
            return result;
        }

        private static void CacheResolved(ResolveCacheKey key, Result result)
        {
            if (!MaterialTiming.IsActive) return;
            resolveCache[key] = result;
            MaterialTiming.RegisterCleanup(ClearResolveCache);
        }

        internal static Result Resolve(Color albedo, float strength,
            IList<(Color color, float border, float blur)> layers)
        {
            var previous = ResolvePrevious(albedo, strength, layers);
            if (layers.Count == 1) return previous;
            var lit = Rgb(albedo);
            return Fit(lit, lit, strength, strength, 0, 0, layers, new Color[layers.Count], false, previous);
        }

        private static Result ResolvePrevious(Color albedo, float strength,
            IList<(Color color, float border, float blur)> layers)
        {
            if (layers == null || layers.Count == 0) throw new ArgumentException("At least the 1st shadow is required.");
            // Bands from bright to dark. Lit band uses multiplier 1.
            var bands = new List<Band> { new Band { multiplier = Vector3.one, upper = 1, lower = Mathf.Clamp01(layers[0].border) } };
            var blurs = new List<float>();
            var borders = new List<float>();
            var boundaries = new List<int>();
            Vector3 current = Vector3.one;
            for (int i = 0; i < layers.Count; i++)
            {
                var c = layers[i].color;
                var rgb = new Vector3(c.r, c.g, c.b);
                // The 1st shadow replaces the lit color; later bands are mixed over the previous band by their alpha.
                current = i == 0 ? rgb : Vector3.Lerp(current, rgb, Mathf.Clamp01(c.a));
                float upper = Mathf.Clamp01(layers[i].border);
                float lower = i + 1 < layers.Count ? Mathf.Clamp01(Mathf.Min(layers[i + 1].border, upper)) : 0f;
                bands.Add(new Band { multiplier = current, upper = upper, lower = lower });
                borders.Add(upper); blurs.Add(layers[i].blur); boundaries.Add(i);
            }
            int input = bands.Count;
            var steps = new List<string>();
            while (bands.Count > 2)
            {
                // Visual cost of a merge = color difference x lighting range whose color changes. Merging into
                // the lit band recolors only the lower band; averaging two shade bands moves both toward the mean.
                int best = -1; double bestCost = double.MaxValue, bestDistance = 0;
                for (int i = 0; i + 1 < bands.Count; i++)
                {
                    double d = DeltaE(Shade(albedo, bands[i].multiplier, strength), Shade(albedo, bands[i + 1].multiplier, strength));
                    double wa = Math.Max(1e-4, bands[i].upper - bands[i].lower), wb = Math.Max(1e-4, bands[i + 1].upper - bands[i + 1].lower);
                    double cost = i == 0 ? d * wb : d * 2 * wa * wb / (wa + wb);
                    if (cost < bestCost) { bestCost = cost; bestDistance = d; best = i; }
                }
                var a = bands[best]; var b = bands[best + 1];
                Band merged;
                if (best == 0) merged = new Band { multiplier = a.multiplier, upper = a.upper, lower = b.lower };
                else
                {
                    // Weight by the lighting range each band covers so a thin band does not dominate.
                    float wa = Mathf.Max(1e-4f, a.upper - a.lower), wb = Mathf.Max(1e-4f, b.upper - b.lower);
                    merged = new Band { multiplier = (a.multiplier * wa + b.multiplier * wb) / (wa + wb), upper = a.upper, lower = b.lower };
                }
                steps.Add($"band{best}+band{best + 1} ΔE={bestDistance:F1}");
                bands[best] = merged; bands.RemoveAt(best + 1);
                borders.RemoveAt(best); blurs.RemoveAt(best); boundaries.RemoveAt(best);
            }
            return new Result
            {
                multiplier = bands[1].multiplier,
                border = borders[0],
                boundary = boundaries[0],
                blur = blurs[0],
                inputBands = input,
                description = input <= 2 ? "single shadow band" : string.Join(", ", steps)
            };
        }

        private static Result Fit(Vector3 lit, Vector3 bakeBase, float sourceStrength, float bakeStrength,
            float mainStrength, float bakeMainStrength, IList<(Color color, float border, float blur)> layers,
            Color[] shadowTextures, bool linear, Result previous)
        {
            var colors = new Vector3[layers.Count];
            var endpoints = new Vector3[layers.Count];
            var widths = new float[layers.Count];
            var ranges = new Vector2[layers.Count];
            float upper = 1;
            for (int i = 0; i < layers.Count; i++)
            {
                var layer = layers[i];
                var texture = shadowTextures[i];
                colors[i] = Vector3.Scale(Vector3.Lerp(lit, Rgb(texture), texture.a),
                    Rgb(InWorkingSpace(layer.color, linear)));
                endpoints[i] = i == 0 ? colors[i] : Vector3.Lerp(endpoints[i - 1], colors[i], layer.color.a);
                upper = Mathf.Min(upper, Mathf.Clamp01(layer.border));
                float lower = i + 1 < layers.Count ? Mathf.Min(upper, Mathf.Clamp01(layers[i + 1].border)) : 0;
                widths[i] = Mathf.Max(0.0001f, upper - lower);
                ranges[i] = LilToonBaker.ShadowRange(layer.border, layer.blur);
            }

            var sourceContrast = Vector3.Lerp(Vector3.one, lit, mainStrength);
            var bakeContrast = Vector3.Lerp(Vector3.one, lit, bakeMainStrength);
            var sourceLab = new Vector3[SampleCount];
            for (int i = 0; i < SampleCount; i++)
            {
                float dot = SampleDot(i);
                // lil_common_frag.hlsl: compose secondary colors before mixing shade with lit.
                var shade = colors[0];
                for (int j = 1; j < colors.Length; j++)
                    shade = Vector3.Lerp(shade, colors[j], (1 - LitWeight(dot, ranges[j])) * layers[j].color.a);
                shade = Vector3.Min(Vector3.Scale(shade, sourceContrast), lit);
                sourceLab[i] = WorkingLab(Vector3.Lerp(lit, shade, sourceStrength * (1 - LitWeight(dot, ranges[0]))), linear);
            }

            var litLab = WorkingLab(lit, linear);
            double Score(Vector3 shade, float border, float blur)
            {
                var range = LilToonBaker.ShadowRange(border, blur);
                var shadeLab = WorkingLab(shade, linear);
                double total = 0;
                for (int i = 0; i < SampleCount; i++)
                {
                    float t = LitWeight(SampleDot(i), range);
                    var lab = t <= 0 ? shadeLab : t >= 1 ? litLab : WorkingLab(Vector3.Lerp(shade, lit, t), linear);
                    total += Distance(lab, sourceLab[i]);
                }
                // Uniform dot(N,L) intervals have equal area on a sphere. Normalize by its total area.
                return total / SampleCount;
            }

            Vector3 BakedShade(Vector3 tint)
            {
                var shade = Vector3.Lerp(lit, Vector3.Scale(bakeBase, tint), bakeStrength);
                shade = Vector3.Scale(shade, bakeContrast);
                return new Vector3(Mathf.Clamp01(shade.x), Mathf.Clamp01(shade.y), Mathf.Clamp01(shade.z));
            }

            var oldTint = Rgb(InWorkingSpace(RgbColor(previous.multiplier), linear));
            double previousError = Score(BakedShade(oldTint), previous.border, previous.blur);
            var best = previous;
            best.description = "previous reduction (" + previous.description + ")";
            best.integratedError = previousError;
            bool choseFit = false;

            void TryCandidate(Vector3 endpoint, int boundary, string description, bool fitTransition)
            {
                // Convert the representative shade into a tint for the existing texture bake.
                var tint = new Vector3(TintRatio(endpoint.x, bakeBase.x), TintRatio(endpoint.y, bakeBase.y),
                    TintRatio(endpoint.z, bakeBase.z));
                var shade = BakedShade(tint);
                float bestBorder = Mathf.Clamp01(layers[boundary].border);
                float bestBlur = layers[boundary].blur;
                double error = Score(shade, bestBorder, bestBlur);

                void TryRange(float lo, float hi)
                {
                    if (lo < 0 || hi > 1 || lo > hi) return;
                    float border = (lo + hi) * 0.5f;
                    float blur = hi - lo;
                    double score = Score(shade, border, blur);
                    if (score >= error - 1e-7) return;
                    error = score;
                    bestBorder = border;
                    bestBlur = blur;
                }

                if (fitTransition)
                {
                    const int divisions = 16;
                    for (int lo = 0; lo <= divisions; lo++)
                        for (int hi = lo; hi <= divisions; hi++)
                            TryRange((float)lo / divisions, (float)hi / divisions);

                    // Refine each end independently around the best transition on the coarse grid.
                    for (float step = 0.5f / divisions; step >= 0.125f / divisions; step *= 0.5f)
                    {
                        float lo = Mathf.Clamp01(bestBorder - bestBlur * 0.5f);
                        float hi = Mathf.Clamp01(bestBorder + bestBlur * 0.5f);
                        for (int x = -2; x <= 2; x++)
                            for (int y = -2; y <= 2; y++)
                                TryRange(lo + x * step, hi + y * step);
                    }
                }

                if (error > best.integratedError || (choseFit && best.integratedError - error <= 1e-7)) return;
                choseFit = true;
                best.multiplier = Rgb(linear ? RgbColor(tint).gamma : RgbColor(tint));
                best.border = bestBorder;
                best.blur = bestBlur;
                best.boundary = boundary;
                best.description = description;
                best.integratedError = error;
            }

            for (int first = 0; first < layers.Count - 1; first++)
            {
                var sum = endpoints[first] * widths[first];
                float weight = widths[first];
                for (int last = first + 1; last < layers.Count; last++)
                {
                    sum += endpoints[last] * widths[last];
                    weight += widths[last];
                    TryCandidate(sum / weight, first, $"merge shade bands {first + 1}–{last + 1}", true);
                }
            }

            for (int i = 1; i < layers.Count; i++)
                TryCandidate(endpoints[i], i, $"merge earlier bands into lit, keep shade band {i + 1}", false);
            for (int i = 0; i < layers.Count; i++)
                TryCandidate(endpoints[i], i, $"keep shade band {i + 1}", true);

            best.previousIntegratedError = previousError;
            best.description += $"; integrated CIE76 ΔE {best.integratedError:F2} vs previous {previousError:F2}";
            if (choseFit) best.description += " (" + previous.description + ")";
            return best;
        }

        private static float SampleDot(int i) => 2f * (i + 0.5f) / SampleCount - 1f;

        // UniVRM MToon 1.0 uses linearstep(-1 + toony, 1 - toony, dotNL + shift).
        private static float LitWeight(float dot, Vector2 range)
        {
            float halfWidth = 1 - range.y;
            float shifted = dot + range.x;
            return halfWidth > 0 ? Mathf.Clamp01((shifted + halfWidth) / (2 * halfWidth)) : shifted >= 0 ? 1 : 0;
        }

        private static float TintRatio(float target, float basis) => basis > 1e-6f ? target / basis : 0;
        private static Vector3 Rgb(Color color) => new Vector3(color.r, color.g, color.b);
        private static Color RgbColor(Vector3 rgb) => new Color(rgb.x, rgb.y, rgb.z, 1);
        private static Color InWorkingSpace(Color color, bool linear) => linear ? color.linear : color;
        private static Texture TextureOf(Material m, string property) => m.HasProperty(property) ? m.GetTexture(property) : null;

        private static Color MeanTexture(Texture texture, Color fallback, bool linear)
        {
            if (!texture) return fallback;
            var cacheKey = new MeanTextureKey(texture, linear);
            if (MaterialTiming.IsActive && meanTextureCache.TryGetValue(cacheKey, out var cached))
            {
                MaterialTiming.Count("shadowMean");
                return cached;
            }
            const int sampleSize = 64;
            int width = Mathf.Min(texture.width, sampleSize), height = Mathf.Min(texture.height, sampleSize);
            var previous = RenderTexture.active;
            bool previousSrgb = GL.sRGBWrite;
            var target = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            Texture2D read = null;
            try
            {
                Color32[] pixels;
                using (MaterialTiming.Measure("texReadback"))
                {
                    GL.sRGBWrite = linear;
                    Graphics.Blit(texture, target);
                    RenderTexture.active = target;
                    read = new Texture2D(width, height, TextureFormat.RGBA32, false, false);
                    read.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                    pixels = read.GetPixels32();
                }
                Color sum = Color.clear;
                foreach (var pixel in pixels) sum += InWorkingSpace(pixel, linear);
                var mean = sum / pixels.Length;
                if (MaterialTiming.IsActive)
                {
                    meanTextureCache[cacheKey] = mean;
                    MaterialTiming.RegisterCleanup(ClearMeanTextureCache);
                }
                return mean;
            }
            finally
            {
                RenderTexture.active = previous;
                GL.sRGBWrite = previousSrgb;
                if (read) UnityEngine.Object.DestroyImmediate(read);
                RenderTexture.ReleaseTemporary(target);
            }
        }

        internal static Color Shade(Color albedo, Vector3 multiplier, float strength) => new Color(
            Mathf.Lerp(albedo.r, albedo.r * multiplier.x, strength),
            Mathf.Lerp(albedo.g, albedo.g * multiplier.y, strength),
            Mathf.Lerp(albedo.b, albedo.b * multiplier.z, strength), 1);

        // Representative albedo: main tint times the lilToon HSVG value multiplier. Texture detail is kept by
        // the shade bake itself; this value only drives the band comparison.
        private static Color Albedo(Material m)
        {
            var tint = C(m, "_Color", Color.white);
            float value = m.HasProperty("_MainTexHSVG") ? Mathf.Max(0, m.GetVector("_MainTexHSVG").z) : 1f;
            return new Color(Mathf.Clamp01(tint.r * value), Mathf.Clamp01(tint.g * value), Mathf.Clamp01(tint.b * value), 1);
        }

        // CIE76 on gamma-space (sRGB) colors as stored by Material.GetColor.
        internal static double DeltaE(Color a, Color b) => Distance(WorkingLab(Rgb(a), false), WorkingLab(Rgb(b), false));

        private static double Distance(Vector3 a, Vector3 b) => Math.Sqrt((a - b).sqrMagnitude);

        private static Vector3 WorkingLab(Vector3 c, bool linear)
        {
            double r = linear ? c.x : Lin(c.x), g = linear ? c.y : Lin(c.y), b = linear ? c.z : Lin(c.z);
            double x = (0.4124 * r + 0.3576 * g + 0.1805 * b) / 0.95047;
            double y = 0.2126 * r + 0.7152 * g + 0.0722 * b;
            double z = (0.0193 * r + 0.1192 * g + 0.9505 * b) / 1.08883;
            double fx = Fn(x), fy = Fn(y), fz = Fn(z);
            return new Vector3((float)(116 * fy - 16), (float)(500 * (fx - fy)), (float)(200 * (fy - fz)));
        }

        private static double Lin(double v) => v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
        private static double Fn(double t) => t > 216.0 / 24389.0 ? Math.Pow(t, 1.0 / 3.0) : (24389.0 / 27.0 * t + 16) / 116.0;
        private static float F(Material m, string p, float fallback) => m && m.HasProperty(p) ? m.GetFloat(p) : fallback;
        private static Color C(Material m, string p, Color fallback) => m && m.HasProperty(p) ? m.GetColor(p) : fallback;
    }
}
