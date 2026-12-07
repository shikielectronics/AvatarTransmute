using System;
using UnityEngine;

namespace AvatarTransmute
{
    // Fits the exported MToon1 base/shade response to the lilToon source under the
    // three reference illuminations used by the regression harness:
    //   dark   key 0.35 / ambient 0.18
    //   normal key 0.90 / ambient 0.45
    //   bright key 1.40 / ambient 0.74
    //
    // Unity's RenderSettings.ambientLight is authored in gamma space; the flat ambient
    // probe evaluates to its linear value. The VER-01 source images confirm this: the
    // dark/normal ratio of the source render is 0.3773, which is
    // 0.35 + Linear(0.18). Treating the ambient as linear (0.18) would give 0.53.
    //
    // The model follows the bundled shaders with one white directional main light and a
    // colorless flat ambient:
    //   lilToon (lil_common_frag.hlsl:1121-1134):
    //     light       = clamp(key + ambient, LightMin, LightMax)
    //     direct      = albedo * light
    //     indirect    = shade  * light
    //     indirect    = lerp(indirect, albedo, saturate(ambient * shadowEnvStrength))
    //     indirect    = min(indirect, direct)
    //     result      = min(lerp(indirect, direct, ramp), albedo * LightMax)
    //   MToon1 (vrmc_materials_mtoon_lighting_mtoon.hlsl:76-94):
    //     direct      = lerp(shade*b, albedo*a, ramp) * key
    //     GI          = albedo*a * lerp(SH(normal), SH(equalized), giEqualization)
    //     result      = clamp(direct + GI + albedo*e)
    // where a/b/e are the exported baseColorFactor / shadeColorFactor / emissive scales.
    // With a flat ambient, SH(normal) and the equalized SH are both the ambient scalar,
    // so the MToon GI term is albedo*a*ambient regardless of the viewer's default
    // giEqualizationFactor (0.9 in UniVRM).
    //
    // Not modeled (documented scope; see ModelScopeDescription and the LIGHT-01C report):
    //   colored or gradient ambient / SH (the fit assumes a colorless flat ambient),
    //   monochrome lighting and AsUnlit (the writer skips those materials),
    //   _ShadowBorderColor gradation, per-texel _ShadowBorderMask shifts, lightmaps,
    //   light volumes, additional lights, realtime shadow attenuation and tone mapping.
    // The writer also skips existing emission, expression color animation and
    // RimShade/Backlight approximations because their exported appearance is not
    // represented by the base/shade response alone.
    //
    // Since one material must serve all illuminations, the fit minimizes
    //   meanNormal + 0.5*meanDark + 0.8*meanBright
    // over a bounded grid and accepts a candidate only when it improves the modeled
    // normal and bright errors by a small margin without worsening the dark error.
    // A local refinement follows the coarse grid. All inputs and iteration orders are
    // fixed, so the result is deterministic.
    internal static class LightingFit
    {
        internal const int ConditionCount = 3;
        internal const int DarkIndex = 0, NormalIndex = 1, BrightIndex = 2;

        // Verification harness only (A/B comparisons). Not exposed in the UI. Turning
        // this off restores the legacy single-scale light-limit correction exactly.
        internal static bool ThreeConditionFitEnabled = true;

        internal readonly struct Condition
        {
            internal readonly float direct;
            internal readonly float ambient; // linear working-space ambient

            internal Condition(float direct, float gammaAmbient)
            {
                this.direct = direct;
                ambient = AmbientToLinear(gammaAmbient);
            }
        }

        internal static readonly Condition[] Conditions =
        {
            new Condition(0.35f, 0.18f),
            new Condition(0.90f, 0.45f),
            new Condition(1.40f, 0.74f)
        };

        // Application scope (F-003): the model is defined only for a white single
        // directional key light and a colorless flat ambient, where SH(normal) and the
        // equalized SH collapse to the same scalar. The writer does not inspect the
        // viewer's ambient color or SH direction; it applies the fit under this fixed
        // assumption and reports the limitation through this description. Colored or
        // directional ambient/SH, additional lights, lightmaps, realtime shadows and
        // tone mapping stay outside the model, so widening the scope requires a
        // shader-level A/B first.
        internal const string ModelScopeDescription =
            "適用範囲は白色の単一方向光と無色flat環境光（SHが一様）です。" +
            "色付き・方向依存の環境光やSH、追加ライト、ライトマップ、リアルタイム影、トーンマッピングはモデル外です。";

        internal sealed class Inputs
        {
            internal Color[] albedo = Array.Empty<Color>();
            internal Color[] shade = Array.Empty<Color>();
            internal float[] weights = Array.Empty<float>();
            internal Color shadeTint = Color.white;
            internal float lightLimit = 1f;
            internal float lightMinimum = 0.05f;
            internal float shadingShift;
            internal float shadingToony = 0.9f;
            // lilToon _ShadowEnvStrength: blends the shadow endpoint toward the albedo
            // by saturate(indirectLight * strength).
            internal float shadowEnvStrength;
            internal bool decoupleShade;
            internal float currentBaseScale = 0.8f;
            internal float currentShadeScale = 0.8f;
            internal float currentEmissive;
            internal float emissiveCap;
        }

        internal readonly struct Result
        {
            internal readonly float baseScale;
            internal readonly float shadeScale;
            internal readonly float emissive;
            internal readonly double[] before;
            internal readonly double[] after;
            internal readonly double[] beforeP95;
            internal readonly double[] afterP95;
            internal readonly bool changed;
            internal readonly int candidates;
            internal readonly string skipReason;

            internal Result(float baseScale, float shadeScale, float emissive,
                double[] before, double[] after, double[] beforeP95, double[] afterP95,
                bool changed, int candidates, string skipReason = null)
            {
                this.baseScale = baseScale;
                this.shadeScale = shadeScale;
                this.emissive = emissive;
                this.before = before;
                this.after = after;
                this.beforeP95 = beforeP95;
                this.afterP95 = afterP95;
                this.changed = changed;
                this.candidates = candidates;
                this.skipReason = skipReason;
            }

            internal string SkipReason => skipReason;
            internal double Before(int condition) => before[condition];
            internal double After(int condition) => after[condition];
        }

        private static readonly float[] Dots =
            { -0.9f, -0.6f, -0.3f, 0f, 0.3f, 0.6f, 0.9f };

        // The fixed policy's old fit sits at the 0.8 floor for LightMax <= 1; the new
        // search may move the base response a little in either direction. The margin
        // keeps the appearance change bounded even when the sampled atlas island is
        // not representative of the visible surface. Candidate selection and the final
        // output use the same bounds.
        internal const float BaseLowerMargin = 0.08f;
        internal const float BaseUpperMargin = 0.14f;
        internal const float BaseFloor = 0.42f;
        internal const float BaseCeiling = 0.96f;
        internal const float ShadeLowerMargin = 0.45f;
        internal const float ShadeUpperMargin = 0.10f;
        internal const float ShadeFloor = 0.10f;
        internal const float ShadeCeiling = 0.98f;

        private const double NormalMargin = 0.02;   // deltaE improvement required
        private const double DarkAllowance = 0.0;   // no modeled worsening
        private const double BrightMargin = 0.05;   // deltaE improvement required
        private const double P95Weight = 0.3;       // lambda for max(P95 deltaE) in the objective

        internal static float AmbientToLinear(float value) =>
            value <= 0.04045f ? value / 12.92f :
            Mathf.Pow((value + 0.055f) / 1.055f, 2.4f);

        internal static bool IsFinite(float value) =>
            !float.IsNaN(value) && !float.IsInfinity(value);

        internal static bool IsFinite(Color value) =>
            IsFinite(value.r) && IsFinite(value.g) && IsFinite(value.b) && IsFinite(value.a);

        internal static float RampWeight(float dot, float shift, float toony)
        {
            float half = 1f - toony;
            float shifted = dot + shift;
            if (half <= 1e-6f) return shifted >= 0 ? 1f : 0f;
            return Mathf.Clamp01((shifted + half) / (2f * half));
        }

        private static Color Multiply(Color a, Color b) =>
            new Color(a.r * b.r, a.g * b.g, a.b * b.b, a.a * b.a);

        private static Color Scale(Color c, float scale) =>
            new Color(c.r * scale, c.g * scale, c.b * scale, c.a);

        private static Color MinPerChannel(Color a, Color b) =>
            new Color(Mathf.Min(a.r, b.r), Mathf.Min(a.g, b.g), Mathf.Min(a.b, b.b), a.a);

        private static Color LerpPerChannel(Color a, Color b, float t) =>
            new Color(a.r + (b.r - a.r) * t, a.g + (b.g - a.g) * t, a.b + (b.b - a.b) * t,
                a.a + (b.a - a.a) * t);

        private static Color Clamp01(Color c) =>
            new Color(Mathf.Clamp01(c.r), Mathf.Clamp01(c.g), Mathf.Clamp01(c.b), 1f);

        private static Vector3 ToLab(Color c)
        {
            double x = (0.4124564 * c.r + 0.3575761 * c.g + 0.1804375 * c.b) / 0.95047;
            double y = 0.2126729 * c.r + 0.7151522 * c.g + 0.0721750 * c.b;
            double z = (0.0193339 * c.r + 0.1191920 * c.g + 0.9503041 * c.b) / 1.08883;
            double fx = LabCurve(x), fy = LabCurve(y), fz = LabCurve(z);
            return new Vector3((float)(116 * fy - 16), (float)(500 * (fx - fy)),
                (float)(200 * (fy - fz)));
        }

        private static double LabCurve(double value) =>
            value > 216.0 / 24389.0
                ? Math.Cbrt(value)
                : (24389.0 / 27.0 * value + 16.0) / 116.0;

        private static double DeltaE(Color a, Color b) =>
            Math.Sqrt((ToLab(a) - ToLab(b)).sqrMagnitude);

        // Input-boundary validation (F-005). Returns null when the inputs are usable;
        // otherwise a short reason that the material diagnostics surface.
        private static string ValidateInputs(Inputs inputs, int sampleCount)
        {
            if (sampleCount <= 0) return "no albedo samples";
            if (inputs.weights == null || inputs.weights.Length < sampleCount)
                return "sample weights are missing";
            bool pairedShade = inputs.shade != null && inputs.shade.Length > 0;
            if (pairedShade && inputs.shade.Length < sampleCount)
                return "shade sample count does not match albedo";
            for (int i = 0; i < sampleCount; i++)
            {
                if (!IsFinite(inputs.albedo[i])) return "non-finite albedo sample";
                if (!IsFinite(inputs.weights[i])) return "non-finite sample weight";
                if (pairedShade && !IsFinite(inputs.shade[i])) return "non-finite shade sample";
            }
            if (!pairedShade && !IsFinite(inputs.shadeTint)) return "non-finite shade tint";
            if (!IsFinite(inputs.shadingShift)) return "non-finite shading shift";
            if (!IsFinite(inputs.shadingToony)) return "non-finite shading toony";
            if (!IsFinite(inputs.shadowEnvStrength)) return "non-finite shadow environment strength";
            if (!IsFinite(inputs.lightMinimum)) return "non-finite LightMin";
            if (!IsFinite(inputs.lightLimit)) return "non-finite LightMax";
            if (inputs.lightMinimum < 0f) return "LightMin is negative";
            if (inputs.lightLimit < inputs.lightMinimum) return "LightMin is greater than LightMax";
            if (!IsFinite(inputs.currentBaseScale)) return "non-finite current base scale";
            if (!IsFinite(inputs.currentShadeScale)) return "non-finite current shade scale";
            if (!IsFinite(inputs.currentEmissive)) return "non-finite current emissive";
            if (!IsFinite(inputs.emissiveCap) || inputs.emissiveCap < 0f)
                return "non-finite emissive cap";
            return null;
        }

        private sealed class Model
        {
            private readonly Color[] albedo;
            private readonly Color[] shade;
            private readonly float[] weights;
            private readonly float[] ramps;
            private readonly Color[] target;
            private readonly Vector3[] targetLab;
            private readonly double weightSum;
            private readonly float lightMin, lightMax, shadowEnvStrength;
            private readonly double[] scratch;
            private readonly int samples, total;

            internal Model(Inputs source)
            {
                samples = source.albedo.Length;
                albedo = new Color[samples];
                shade = new Color[samples];
                weights = new float[samples];
                bool pairedShade = source.shade != null && source.shade.Length >= samples;
                for (int i = 0; i < samples; i++)
                {
                    albedo[i] = Clamp01(source.albedo[i]);
                    shade[i] = pairedShade
                        ? Clamp01(source.shade[i])
                        : Multiply(albedo[i], source.shadeTint);
                    weights[i] = Mathf.Max(0.0001f, source.weights[i]);
                    weightSum += weights[i];
                }
                // Each sample is visited once per dot; the mean must include that factor.
                weightSum *= Dots.Length;
                if (weightSum <= 0) weightSum = 1;
                ramps = new float[Dots.Length * samples];
                for (int d = 0; d < Dots.Length; d++)
                {
                    for (int s = 0; s < samples; s++)
                        ramps[d * samples + s] =
                            RampWeight(Dots[d], source.shadingShift, source.shadingToony);
                }
                lightMin = source.lightMinimum;
                lightMax = source.lightLimit;
                shadowEnvStrength = Mathf.Clamp01(source.shadowEnvStrength);
                total = Dots.Length * samples;
                scratch = new double[total];
                target = new Color[ConditionCount * total];
                targetLab = new Vector3[ConditionCount * total];
                for (int c = 0; c < ConditionCount; c++)
                {
                    var condition = Conditions[c];
                    float light = Mathf.Clamp(condition.direct + condition.ambient,
                        lightMin, lightMax);
                    // lilToon environment fill: _ShadowEnvStrength blends the shadow
                    // endpoint toward the unlit albedo by the indirect light amount.
                    float env = Mathf.Clamp01(condition.ambient * shadowEnvStrength);
                    for (int d = 0; d < Dots.Length; d++)
                    {
                        for (int s = 0; s < samples; s++)
                        {
                            float r = ramps[d * samples + s];
                            Color direct = Scale(albedo[s], light);
                            Color indirect = Scale(shade[s], light);
                            indirect = LerpPerChannel(indirect, albedo[s], env);
                            indirect = MinPerChannel(indirect, direct);
                            Color lit = LerpPerChannel(indirect, direct, r);
                            lit = MinPerChannel(lit, Scale(albedo[s], lightMax));
                            Color clamped = Clamp01(lit);
                            int index = Index(c, d, s);
                            target[index] = clamped;
                            targetLab[index] = ToLab(clamped);
                        }
                    }
                }
            }

            private int Index(int condition, int dot, int sample) =>
                (condition * Dots.Length + dot) * samples + sample;

            internal void Evaluate(float baseScale, float shadeScale, float emissive,
                double[] mean, double[] p95, bool collectP95)
            {
                for (int c = 0; c < ConditionCount; c++)
                {
                    var condition = Conditions[c];
                    double sum = 0;
                    int used = 0;
                    for (int d = 0; d < Dots.Length; d++)
                    {
                        for (int s = 0; s < samples; s++)
                        {
                            float r = ramps[d * samples + s];
                            Color b = albedo[s];
                            Color sh = shade[s];
                            Color litA = Scale(b, baseScale);
                            Color shadeA = Scale(sh, shadeScale);
                            Color output = new Color(
                                (shadeA.r + (litA.r - shadeA.r) * r) * condition.direct +
                                    litA.r * condition.ambient + b.r * emissive,
                                (shadeA.g + (litA.g - shadeA.g) * r) * condition.direct +
                                    litA.g * condition.ambient + b.g * emissive,
                                (shadeA.b + (litA.b - shadeA.b) * r) * condition.direct +
                                    litA.b * condition.ambient + b.b * emissive);
                            int index = Index(c, d, s);
                            double error = Math.Sqrt((ToLab(Clamp01(output)) - targetLab[index]).sqrMagnitude);
                            sum += error * weights[s];
                            if (collectP95) scratch[used] = error;
                            used++;
                        }
                    }
                    mean[c] = sum / weightSum;
                    if (!collectP95) { p95[c] = 0; continue; }
                    Array.Sort(scratch, 0, used);
                    int tail = Math.Max(0, Math.Min(used - 1,
                        (int)Math.Round((used - 1) * 0.95)));
                    p95[c] = used > 0 ? scratch[tail] : 0;
                }
            }
        }

        internal static Result Fit(Inputs inputs)
        {
            int sampleCount = inputs?.albedo?.Length ?? 0;
            string invalid = inputs == null
                ? "no inputs"
                : ValidateInputs(inputs, sampleCount);
            if (invalid != null) return NoChange(inputs, 0, invalid);

            var model = new Model(inputs);
            float curBase = Mathf.Clamp(inputs.currentBaseScale, BaseFloor, BaseCeiling);
            float curShade = inputs.decoupleShade
                ? Mathf.Clamp(inputs.currentShadeScale, ShadeFloor, ShadeCeiling)
                : curBase;
            float emissiveCap = inputs.emissiveCap > 0
                ? Mathf.Clamp(inputs.emissiveCap, 0f, MaterialWriter.LightMinimumEmissiveCap)
                : 0f;
            float curEmissive = Mathf.Clamp(inputs.currentEmissive, 0f, emissiveCap);

            var before = new double[ConditionCount];
            var beforeP95 = new double[ConditionCount];
            model.Evaluate(curBase, curShade, curEmissive, before, beforeP95, true);

            float aLow = Mathf.Max(BaseFloor, curBase - BaseLowerMargin);
            float aHigh = Mathf.Min(BaseCeiling, curBase + BaseUpperMargin);
            float bLow = Mathf.Max(ShadeFloor, curShade - ShadeLowerMargin);
            float bHigh = Mathf.Min(ShadeCeiling, curShade + ShadeUpperMargin);
            int candidates = 0;
            int aSteps = Mathf.FloorToInt((aHigh - aLow) / 0.03f + 1e-4f);
            int bSteps = inputs.decoupleShade
                ? Mathf.FloorToInt((bHigh - bLow) / 0.075f + 1e-4f) : 0;
            int eSteps = Mathf.FloorToInt(emissiveCap / 0.0125f + 1e-4f);

            var after = new double[ConditionCount];
            var afterP95 = new double[ConditionCount];
            float bestA = curBase, bestB = curShade, bestE = curEmissive;
            double bestScore = double.MaxValue;
            bool accepted = false;

            for (int ai = 0; ai <= aSteps; ai++)
            {
                float a = aLow + ai * 0.03f;
                int bCount = inputs.decoupleShade ? bSteps : 0;
                for (int bi = 0; bi <= bCount; bi++)
                {
                    float b = inputs.decoupleShade ? bLow + bi * 0.075f : a;
                    for (int ei = 0; ei <= eSteps; ei++)
                    {
                        float e = ei * 0.0125f;
                        candidates++;
                        model.Evaluate(a, b, e, after, afterP95, false);
                        if (!MeetsConstraints(after, before)) continue;
                        double score = BaseScore(after, a, b, e, curBase, curShade, curEmissive);
                        if (score >= bestScore) continue;
                        model.Evaluate(a, b, e, after, afterP95, true);
                        score += P95Weight * P95Penalty(afterP95, beforeP95);
                        if (score >= bestScore) continue;
                        bestScore = score;
                        bestA = a;
                        bestB = b;
                        bestE = e;
                        accepted = true;
                    }
                }
            }

            if (accepted)
            {
                // The refinement must stay inside the same coefficient bounds that the
                // coarse search presented to the acceptance test, so the emitted factors
                // cannot drift beyond the modeled range.
                float aLow2 = Mathf.Max(aLow, bestA - 0.03f);
                float aHigh2 = Mathf.Min(aHigh, bestA + 0.03f);
                float bLow2 = Mathf.Max(bLow, bestB - 0.06f);
                float bHigh2 = Mathf.Min(bHigh, bestB + 0.06f);
                int aSteps2 = Mathf.FloorToInt((aHigh2 - aLow2) / 0.01f + 1e-4f);
                int bSteps2 = inputs.decoupleShade
                    ? Mathf.FloorToInt((bHigh2 - bLow2) / 0.02f + 1e-4f) : 0;
                float eLow = Mathf.Max(0f, bestE - 0.02f);
                float eHigh = Mathf.Min(emissiveCap, bestE + 0.02f);
                int eSteps2 = Mathf.FloorToInt((eHigh - eLow) / 0.01f + 1e-4f);
                for (int ai = 0; ai <= aSteps2; ai++)
                {
                    float a = aLow2 + ai * 0.01f;
                    int bCount = inputs.decoupleShade ? bSteps2 : 0;
                    for (int bi = 0; bi <= bCount; bi++)
                    {
                        float b = inputs.decoupleShade ? bLow2 + bi * 0.02f : a;
                        for (int ei = 0; ei <= eSteps2; ei++)
                        {
                            float e = eLow + ei * 0.01f;
                            candidates++;
                            model.Evaluate(a, b, e, after, afterP95, false);
                            if (!MeetsConstraints(after, before)) continue;
                            double score = BaseScore(after, a, b, e, curBase, curShade, curEmissive);
                            if (score >= bestScore) continue;
                            model.Evaluate(a, b, e, after, afterP95, true);
                            score += P95Weight * P95Penalty(afterP95, beforeP95);
                            if (score >= bestScore) continue;
                            bestScore = score;
                            bestA = a;
                            bestB = b;
                            bestE = e;
                        }
                    }
                }
            }

            if (!accepted) return NoChange(inputs, candidates, null);

            // P95 is a soft objective term; the mean is the acceptance metric, so a
            // small worst-texel increase must not block an otherwise useful fit.
            model.Evaluate(bestA, bestB, bestE, after, afterP95, true);

            float finalA = Mathf.Clamp(bestA, aLow, aHigh);
            float finalB = inputs.decoupleShade
                ? Mathf.Clamp(bestB, bLow, bHigh)
                : finalA;
            float finalE = Mathf.Clamp(bestE, 0f, emissiveCap);
            bool changed = Math.Abs(finalA - curBase) > 1e-4f ||
                Math.Abs(finalB - curShade) > 1e-4f ||
                Math.Abs(finalE - curEmissive) > 1e-4f;
            return new Result(finalA, finalB, finalE, before, after, beforeP95, afterP95,
                changed, candidates);
        }

        private static double BaseScore(double[] after, float a, float b, float e,
            float currentA, float currentB, float currentE) =>
            after[NormalIndex] + 0.5 * after[DarkIndex] + 0.8 * after[BrightIndex] +
            0.001 * (Math.Abs(a - currentA) + Math.Abs(b - currentB) + Math.Abs(e - currentE));

        private static double P95Penalty(double[] afterP95, double[] beforeP95) =>
            Math.Max(0, Math.Max(afterP95[NormalIndex] - beforeP95[NormalIndex],
                Math.Max(afterP95[DarkIndex] - beforeP95[DarkIndex],
                    afterP95[BrightIndex] - beforeP95[BrightIndex])));

        private static bool MeetsConstraints(double[] after, double[] before) =>
            after[NormalIndex] <= before[NormalIndex] - NormalMargin &&
            after[DarkIndex] <= before[DarkIndex] + DarkAllowance &&
            after[BrightIndex] <= before[BrightIndex] - BrightMargin;

        private static Result NoChange(Inputs inputs, int candidates, string reason)
        {
            float curBase = BaseFloor;
            float curShade = BaseFloor;
            float curEmissive = 0f;
            float cap = 0f;
            var before = new double[ConditionCount];
            var beforeP95 = new double[ConditionCount];
            int sampleCount = inputs?.albedo?.Length ?? 0;
            if (inputs != null && IsFinite(inputs.currentBaseScale))
                curBase = Mathf.Clamp(inputs.currentBaseScale, BaseFloor, BaseCeiling);
            if (inputs != null && IsFinite(inputs.currentShadeScale))
                curShade = inputs.decoupleShade
                    ? Mathf.Clamp(inputs.currentShadeScale, ShadeFloor, ShadeCeiling)
                    : curBase;
            if (inputs != null && IsFinite(inputs.emissiveCap))
                cap = inputs.emissiveCap > 0
                    ? Mathf.Clamp(inputs.emissiveCap, 0f, MaterialWriter.LightMinimumEmissiveCap)
                    : 0f;
            if (inputs != null && IsFinite(inputs.currentEmissive))
                curEmissive = Mathf.Clamp(inputs.currentEmissive, 0f, cap);
            if (reason == null && inputs != null && sampleCount > 0 &&
                inputs.weights != null && inputs.weights.Length >= sampleCount)
            {
                var copy = new Inputs
                {
                    albedo = (Color[])inputs.albedo.Clone(),
                    shade = inputs.shade == null ? Array.Empty<Color>() : (Color[])inputs.shade.Clone(),
                    weights = (float[])inputs.weights.Clone(),
                    shadeTint = inputs.shadeTint,
                    lightLimit = inputs.lightLimit,
                    lightMinimum = inputs.lightMinimum,
                    shadingShift = inputs.shadingShift,
                    shadingToony = inputs.shadingToony,
                    shadowEnvStrength = inputs.shadowEnvStrength,
                    decoupleShade = inputs.decoupleShade,
                    currentBaseScale = curBase,
                    currentShadeScale = curShade,
                    currentEmissive = curEmissive,
                    emissiveCap = inputs.emissiveCap
                };
                new Model(copy).Evaluate(curBase, curShade, curEmissive, before, beforeP95, true);
            }
            return new Result(curBase, curShade, curEmissive, before, before, beforeP95,
                beforeP95, false, candidates, reason);
        }
    }
}
