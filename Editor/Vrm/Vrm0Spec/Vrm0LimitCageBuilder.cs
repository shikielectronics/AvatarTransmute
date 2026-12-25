using System;
using System.Collections.Generic;
using UnityEngine;

namespace AvatarTransmute.Vrm.Vrm0Spec
{
    /// <summary>One chain's Limit Cage (theory v6.0): giant tip-tangent spheres on a private node, plus QA numbers.</summary>
    internal sealed class Vrm0LimitCage
    {
        /// <summary>Sphere centers in rest world (pose) space; they follow the chain's parent bone.</summary>
        public List<Vector3> centers = new List<Vector3>();
        public float radius;
        public int sectors;
        /// <summary>Per sector: PhysBone's rotation and large-translation reach, the limit angle, the chosen θ*.</summary>
        public float[] thetaRot, thetaTr, thetaLim, thetaStar;
        /// <summary>Angle between the rest chord and the PhysBone limit axis.</summary>
        public float restOffset;
        /// <summary>Largest Ch3b tip swing from rest: PhysBone, cage-free fit, final (CITL) fit with the cage.</summary>
        public float saturationReference, saturationNoCage, saturationCaged;
        /// <summary>False when the cage-free fit already stays within 1.15 θ_tr in every sector (v6.0 2.3).</summary>
        public bool required = true;
        /// <summary>Priority for the collider budget: how much the cage removes.</summary>
        public float Benefit => saturationNoCage - saturationReference;

        public List<SimSphere> SimSpheres()
        {
            var list = new List<SimSphere>();
            foreach (var c in centers) list.Add(new SimSphere(SimFrame.Parent, c, radius));
            return list;
        }

        internal static float Min(float[] v) { float m = float.MaxValue; foreach (float x in v) m = Mathf.Min(m, x); return v.Length > 0 ? m : 0f; }
        internal static float Max(float[] v) { float m = 0f; foreach (float x in v) m = Mathf.Max(m, x); return m; }
    }

    /// <summary>
    /// Theory v6.0 (owner's physbone_to_vrm0_theory_v6_complete.md, 2026-12-12), VRM 0.x only.
    /// Pillar 1: tip-tangent giant spheres (R_c = max(2, 10 L_chord)) around the rest chord, M = 8
    /// sectors (6 when θ* is uniform), each touching the cone exactly at the tip boundary point, plus
    /// the curved-chain safe shift. Pillar 2: the closed-form angle at which a sector direction leaves
    /// the eccentric Angle cone (bisection for Hinge/Polar). Pillar 3: per-sector reach of PhysBone
    /// under rotation (suite Ch2, Ch4) and large hips translation (Ch3b, ±X ±Y ±Z), combined into θ*
    /// (rotation-only / translation-led / minimax). Pillar 4 (Cage-in-the-Loop) is
    /// <see cref="Vrm0SpecConverter.Solve"/> with a cage; <see cref="SolveChain"/> runs the pipeline.
    /// PhysBoneReferenceSolver and the VRM 1.0 fit are not touched.
    /// </summary>
    internal static class Vrm0LimitCageBuilder
    {
        internal const int Sectors = 8, LightSectors = 6;
        internal const float MinRadius = 2f, RadiusPerChord = 10f, RestMargin = 0.002f, MinChord = 0.01f;
        internal const float MinTheta = 1.5f, MaxTheta = 85f;
        internal const float MaxLimitDegrees = 75f;
        internal const float RotationMargin = 2f, MinRotationOnlyTheta = 5f, UndrivenTranslation = 1.5f;
        internal const float MinimaxRotationFloor = 0.72f, MinimaxFloorDegrees = 2f;
        internal const float SkipTolerance = 1.15f, UniformTolerance = 0.10f, OutsideLimitFloor = 5f;
        internal const int LimitBisections = 10;
        /// <summary>Ch3b: 0.35 m in 15 frames (peak ≈ 2.8 m/s) along ±Z, ±X, ±Y.</summary>
        internal const float ProbeDistance = 0.35f;
        internal const int ProbeRestFrames = 42, ProbeMoveFrames = 15, ProbeObserveFrames = 45;
        /// <summary>
        /// Theory v6.0 5.3 expects 200–340 cage spheres on Linne; v5.1's 256 would drop chains, so the
        /// StandardVRM0 cage budget is 512 (the cluster export has no VRM 0.x collider limit).
        /// </summary>
        internal const int StandardBudget = 512;
        internal const string KindLargeTranslationPrefix = "ch3b";
        private static readonly Vector3[] ProbeDirections =
        {
            Vector3.forward, Vector3.back, Vector3.right, Vector3.left, Vector3.up, Vector3.down
        };

        /// <summary>Tests only: replaces the measured per-sector translation reach (NaN = measure).</summary>
        internal static float TranslationReachOverride = float.NaN;
        /// <summary>Tests only: never auto-skip the cage.</summary>
        internal static bool ForceCage;
        /// <summary>Dev comparison only (reset on domain reload): no cage, the cage-free v4.1-formula fit.</summary>
        internal static bool DisableForComparison;

        /// <summary>Whether the chain has a limit the cage should reproduce.</summary>
        internal static bool Applies(SpecChainSource source)
        {
            if (source == null || source.joints == null || source.joints.Length == 0) return false;
            if (source.limitType == SpecLimitType.None) return false;
            var j = source.joints[0];
            float max = source.limitType == SpecLimitType.Polar ? Mathf.Max(j.maxAngleX, j.maxAngleZ) : j.maxAngleX;
            return max < MaxLimitDegrees;
        }

        internal static int Budget(VrmExportOptions options) => StandardBudget;

        /// <summary>Ch3b: the parent (hips) moves 0.35 m in 15 frames along one of six directions, root fixed.</summary>
        internal static List<KeyValuePair<string, SimMotion>> LargeTranslationMotions(SimChain chain)
        {
            var list = new List<KeyValuePair<string, SimMotion>>();
            int frames = ProbeRestFrames + ProbeMoveFrames + ProbeObserveFrames;
            for (int d = 0; d < ProbeDirections.Length; d++)
            {
                var m = SimMotion.Static(frames, chain.parentPosition);
                m.parentLocalOffset = new Vector3[frames];
                for (int f = 0; f < frames; f++)
                {
                    float t = Mathf.Clamp01((f - ProbeRestFrames) / (float)ProbeMoveFrames);
                    m.parentLocalOffset[f] = ProbeDirections[d] * (ProbeDistance * 0.5f * (1f - Mathf.Cos(Mathf.PI * t)));
                }
                list.Add(new KeyValuePair<string, SimMotion>(KindLargeTranslationPrefix + d, m));
            }
            return list;
        }

        // ---------- pillar 1: geometry ----------

        /// <summary>Rest chord (root head → last tail) direction and length.</summary>
        internal static Vector3 RestAxis(SimChain chain, out float chord)
        {
            var v = chain.Tail(chain.Count - 1) - chain.joints[0];
            chord = Mathf.Max(v.magnitude, MinChord);
            return v.sqrMagnitude > 1e-12f ? v.normalized : Vector3.down;
        }

        internal static float RadiusFor(float chord) => Mathf.Max(MinRadius, RadiusPerChord * chord);

        /// <summary>Limit-cone axis of the root joint in rest space.</summary>
        internal static Vector3 LimitAxis(SimChain chain, SpecChainSource source)
        {
            var restDir = (chain.Tail(0) - chain.joints[0]).normalized;
            return PhysBoneReferenceSolver.LimitAxis(source, 0, Quaternion.identity, restDir).normalized;
        }

        /// <summary>e1 points away from the limit axis (−Z projection when they coincide).</summary>
        internal static void Basis(Vector3 axis, Vector3 limitAxis, out Vector3 e1, out Vector3 e2)
        {
            var away = -limitAxis;
            var proj = away - Vector3.Dot(away, axis) * axis;
            if (proj.sqrMagnitude < 1e-6f)
            {
                var fallback = Mathf.Abs(axis.z) < 0.9f ? Vector3.back : Vector3.right;
                proj = fallback - Vector3.Dot(fallback, axis) * axis;
            }
            e1 = proj.normalized;
            e2 = Vector3.Cross(axis, e1);
        }

        internal static Vector3 SectorDirection(Vector3 e1, Vector3 e2, int k, int sectors)
        {
            float phi = 2f * Mathf.PI * k / sectors;
            return Mathf.Cos(phi) * e1 + Mathf.Sin(phi) * e2;
        }

        /// <summary>
        /// Tip-tangent sphere centers (rest world space): sphere k touches the cone at
        /// P_b = L(cos θ a + sin θ e_k), and every rest tail keeps 2 mm clearance (property 3).
        /// </summary>
        internal static List<Vector3> TipTangentCenters(SimChain chain, Vector3 axis, Vector3 e1, Vector3 e2,
            IList<float> thetaDegrees, float hitRadius, out float radius)
        {
            RestAxis(chain, out float chord);
            radius = RadiusFor(chord);
            var origin = chain.joints[0];
            var centers = new List<Vector3>();
            int m = thetaDegrees.Count;
            for (int k = 0; k < m; k++)
            {
                var ek = SectorDirection(e1, e2, k, m);
                float th = Mathf.Clamp(thetaDegrees[k], MinTheta, MaxTheta) * Mathf.Deg2Rad;
                var n = -Mathf.Sin(th) * axis + Mathf.Cos(th) * ek;
                var pb = chord * (Mathf.Cos(th) * axis + Mathf.Sin(th) * ek);
                var c = origin + pb + (radius + hitRadius) * n;
                float min = float.MaxValue;
                for (int i = 0; i < chain.Count; i++) min = Mathf.Min(min, Vector3.Distance(chain.Tail(i), c));
                float req = radius + hitRadius + RestMargin;
                if (min < req) c += (req - min) * n;
                centers.Add(c);
            }
            return centers;
        }

        // ---------- pillar 2: eccentric limit cone ----------

        /// <summary>
        /// Angle limit: the θ at which u(θ) = cos θ a + sin θ e leaves the cone u·a_lim ≥ cos θ_lim.
        /// NaN when the rest axis itself is outside the cone.
        /// </summary>
        internal static float EccentricConeAngle(Vector3 axis, Vector3 ek, Vector3 limitAxis, float limitDegrees)
        {
            float A = Vector3.Dot(axis, limitAxis), B = Vector3.Dot(ek, limitAxis);
            float C = Mathf.Cos(Mathf.Clamp(limitDegrees, 0f, 180f) * Mathf.Deg2Rad);
            float R = Mathf.Sqrt(A * A + B * B);
            if (A < C - 1e-6f) return float.NaN;
            if (R <= Mathf.Abs(C)) return MaxTheta; // this great circle never reaches the boundary
            float alpha = Mathf.Atan2(B, A), delta = Mathf.Acos(Mathf.Clamp(C / R, -1f, 1f));
            float best = float.MaxValue;
            foreach (float raw in new[] { alpha + delta, alpha - delta })
            {
                float th = Mathf.Repeat(raw, 2f * Mathf.PI);
                if (th <= 1e-6f || th >= Mathf.PI) continue;
                // leaving the cone: d/dθ (u·a_lim) = −A sin θ + B cos θ ≤ 0
                if (-A * Mathf.Sin(th) + B * Mathf.Cos(th) <= 1e-6f) best = Mathf.Min(best, th);
            }
            return best == float.MaxValue ? MaxTheta : Mathf.Min(MaxTheta, best * Mathf.Rad2Deg);
        }

        /// <summary>Limit angle of a sector for any limit type (Hinge / Polar by 10 bisections on the PhysBone clamp).</summary>
        internal static float LimitAngle(SimChain chain, SpecChainSource source, Vector3 axis, Vector3 ek, Vector3 limitAxis)
        {
            var j = source.joints[0];
            if (source.limitType == SpecLimitType.Angle) return EccentricConeAngle(axis, ek, limitAxis, j.maxAngleX);
            var restDir = (chain.Tail(0) - chain.joints[0]).normalized;
            bool Clamped(float degrees)
            {
                var u = Mathf.Cos(degrees * Mathf.Deg2Rad) * axis + Mathf.Sin(degrees * Mathf.Deg2Rad) * ek;
                var limited = PhysBoneReferenceSolver.ApplyLimit(source, 0, Quaternion.identity, restDir, u);
                return Vector3.Angle(limited, u) > 0.05f;
            }
            if (Clamped(0f)) return float.NaN;
            if (!Clamped(90f)) return MaxTheta;
            float lo = 0f, hi = 90f;
            for (int i = 0; i < LimitBisections; i++)
            {
                float mid = 0.5f * (lo + hi);
                if (Clamped(mid)) hi = mid; else lo = mid;
            }
            return 0.5f * (lo + hi);
        }

        // ---------- pillar 3: reach and θ* ----------

        /// <summary>Root head → last tail direction in the parent frame.</summary>
        internal static Vector3 TipLocal(SimChain chain, SimMotion motion, SimTrajectory t, int frame)
        {
            var parent = motion.Parent(frame);
            return (Quaternion.Inverse(parent.rotation) * (t.tails[frame][chain.Count - 1] - parent.TransformPoint(chain.joints[0]))).normalized;
        }

        /// <summary>θ_dir: the largest reach toward each sector direction over frames [from, to).</summary>
        internal static void SectorReach(SimChain chain, SimMotion motion, SimTrajectory t, int from, int to,
            Vector3 axis, IList<Vector3> sectors, float[] into)
        {
            for (int f = Math.Max(0, from); f < Math.Min(to, t.Frames); f++)
            {
                var u = TipLocal(chain, motion, t, f);
                float ua = Vector3.Dot(u, axis);
                for (int k = 0; k < sectors.Count; k++)
                    into[k] = Mathf.Max(into[k], Mathf.Max(0f, Mathf.Atan2(Vector3.Dot(u, sectors[k]), ua) * Mathf.Rad2Deg));
            }
        }

        /// <summary>Largest tip swing from the rest chord over the Ch3b probes.</summary>
        internal static float Saturation(SimChain chain, List<KeyValuePair<string, SimMotion>> probes, Func<int, SimTrajectory> run)
        {
            var axis = RestAxis(chain, out _);
            float max = 0f;
            for (int d = 0; d < probes.Count; d++)
            {
                var t = run(d);
                for (int f = ProbeRestFrames; f < t.Frames; f++)
                    max = Mathf.Max(max, Vector3.Angle(axis, TipLocal(chain, probes[d].Value, t, f)));
            }
            return max;
        }

        /// <summary>θ* of one sector from its rotation reach, translation reach and limit (v6.0 2.3).</summary>
        internal static float OptimalTheta(float rot, float tr, float lim)
        {
            if (float.IsNaN(lim)) lim = Mathf.Max(OutsideLimitFloor, rot);
            float theta;
            if (tr < UndrivenTranslation) theta = Mathf.Min(lim, Mathf.Max(rot + RotationMargin, MinRotationOnlyTheta));
            else if (tr >= rot) theta = Mathf.Min(lim, tr);
            else theta = Mathf.Max(Mathf.Sqrt(rot * tr), MinimaxRotationFloor * rot, MinimaxFloorDegrees);
            return Mathf.Clamp(theta, MinTheta, MaxTheta);
        }

        /// <summary>
        /// Step 1 of v6.0 2.4: the anisotropic cage from the PhysBone references. Null when the chain has
        /// no tight limit; <c>required == false</c> when the cage-free fit already stays within
        /// 1.15 θ_tr in every sector (auto skip).
        /// </summary>
        internal static Vrm0LimitCage Build(SimChain chain, SpecChainSource source, Vrm0SpringParams cageFree,
            Vrm0SpecConverter.ReferenceProvider reference = null)
        {
            if (DisableForComparison || !Applies(source) || chain.Count == 0) return null;
            if (reference == null) reference = (kind, motion) => PhysBoneReferenceSolver.Run(chain, source, motion);
            var axis = RestAxis(chain, out _);
            var limitAxis = LimitAxis(chain, source);
            Basis(axis, limitAxis, out var e1, out var e2);

            SimMotion suite = null;
            foreach (var pair in Vrm0SpecConverter.ReferenceMotions(chain, source))
                if (pair.Key == Vrm0SpecConverter.KindSuiteFull) suite = pair.Value;
            var suiteRef = reference(Vrm0SpecConverter.KindSuiteFull, suite);
            int rest = Mathf.Max(Vrm0SpecConverter.RestChannelFrames,
                Vrm0SpecConverter.HasGravity(source) ? Vrm0SpecConverter.GravityRestFrames : Vrm0SpecConverter.RestChannelFrames);
            int c2 = rest, c3 = c2 + Vrm0SpecConverter.RootRotationFrames;
            int c4 = c3 + Vrm0SpecConverter.HipsTranslationFrames, c5 = c4 + Vrm0SpecConverter.ParentRotationFrames;
            var probes = LargeTranslationMotions(chain);
            var probeRefs = new SimTrajectory[probes.Count];
            for (int d = 0; d < probes.Count; d++) probeRefs[d] = reference(probes[d].Key, probes[d].Value);

            Vrm0LimitCage Measure(int m)
            {
                var dirs = new Vector3[m];
                for (int k = 0; k < m; k++) dirs[k] = SectorDirection(e1, e2, k, m);
                var cage = new Vrm0LimitCage
                {
                    sectors = m, thetaRot = new float[m], thetaTr = new float[m], thetaLim = new float[m], thetaStar = new float[m]
                };
                SectorReach(chain, suite, suiteRef, c2, c3, axis, dirs, cage.thetaRot);
                SectorReach(chain, suite, suiteRef, c4, c5, axis, dirs, cage.thetaRot);
                for (int d = 0; d < probes.Count; d++)
                    SectorReach(chain, probes[d].Value, probeRefs[d], ProbeRestFrames, probes[d].Value.FrameCount, axis, dirs, cage.thetaTr);
                for (int k = 0; k < m; k++)
                {
                    if (!float.IsNaN(TranslationReachOverride)) cage.thetaTr[k] = TranslationReachOverride;
                    cage.thetaLim[k] = LimitAngle(chain, source, axis, dirs[k], limitAxis);
                    // 2026-12-12: the limit is measured on the root joint only; a Hinge plane or the
                    // later joints let PhysBone itself reach further, so the cap is never tighter than
                    // what the reference reaches in this sector (Suzuya: a Hinge chain caged at 1.5°)
                    float reach = Mathf.Max(cage.thetaRot[k], cage.thetaTr[k]);
                    if (!float.IsNaN(cage.thetaLim[k])) cage.thetaLim[k] = Mathf.Max(cage.thetaLim[k], reach);
                    cage.thetaStar[k] = OptimalTheta(cage.thetaRot[k], cage.thetaTr[k], cage.thetaLim[k]);
                }
                return cage;
            }

            var result = Measure(Sectors);
            result.restOffset = Vector3.Angle(axis, limitAxis);
            result.saturationReference = Saturation(chain, probes, d => probeRefs[d]);
            // auto skip: the cage-free fit already stays within 1.15 θ_tr in every sector
            var dirs8 = new Vector3[Sectors];
            for (int k = 0; k < Sectors; k++) dirs8[k] = SectorDirection(e1, e2, k, Sectors);
            var free = new float[Sectors];
            var freeRuns = new SimTrajectory[probes.Count];
            for (int d = 0; d < probes.Count; d++)
            {
                freeRuns[d] = Vrm0SpringSimulator.Run(chain, probes[d].Value, cageFree);
                SectorReach(chain, probes[d].Value, freeRuns[d], ProbeRestFrames, probes[d].Value.FrameCount, axis, dirs8, free);
            }
            result.saturationNoCage = Saturation(chain, probes, d => freeRuns[d]);
            bool within = true;
            for (int k = 0; k < Sectors; k++) if (free[k] > SkipTolerance * result.thetaTr[k] + 1e-3f) within = false;
            if (within && !ForceCage) { result.required = false; return result; }

            // θ* uniform within 10 %: six spheres keep the corner ratio within 1.09
            float lo = Vrm0LimitCage.Min(result.thetaStar), hi = Vrm0LimitCage.Max(result.thetaStar);
            if (hi <= lo * (1f + UniformTolerance))
            {
                var light = Measure(LightSectors);
                light.restOffset = result.restOffset;
                light.saturationReference = result.saturationReference;
                light.saturationNoCage = result.saturationNoCage;
                result = light;
            }
            result.centers = TipTangentCenters(chain, axis, e1, e2, result.thetaStar, cageFree.hitRadius, out result.radius);
            return result;
        }

        /// <summary>
        /// The v6.0 chain pipeline: cage-free fit (the v4.1 formula), Step 1 cage, Step 2 Cage-in-the-Loop
        /// fit. <paramref name="cageFree"/> is the cage-free solution with the stiffness scale, used when
        /// the cage is skipped here or dropped later for the collider budget.
        /// </summary>
        internal static Vrm0SpecSolution SolveChain(SimChain chain, SpecChainSource source, Vrm0SpecProfile profile,
            Vrm0SpecConverter.ReferenceProvider reference, bool locomotionSafe, float stiffnessScale,
            out Vrm0LimitCage cage, out Vrm0SpecSolution cageFree)
        {
            Vrm0SpecSolution Guarded(Vrm0SpecSolution s)
            {
                if (s == null) return null;
                s.parameters = SpringLocomotionGuard.ApplyToVrm0(chain, source, s.parameters, profile, null, s.bistable, out _);
                return s;
            }

            var raw = Guarded(Vrm0SpecConverter.Solve(chain, source, profile, reference: reference, locomotionSafe: locomotionSafe));
            cageFree = Mathf.Abs(stiffnessScale - 1f) < 1e-6f ? raw
                : Guarded(Vrm0SpecConverter.Solve(chain, source, profile, reference: reference, locomotionSafe: locomotionSafe, stiffnessScale: stiffnessScale));
            cage = Build(chain, source, raw.parameters, reference);
            if (cage == null || !cage.required) return cageFree;
            var spheres = cage.SimSpheres();
            var solution = Guarded(Vrm0SpecConverter.Solve(chain, source, profile, reference: reference, locomotionSafe: locomotionSafe,
                stiffnessScale: stiffnessScale, cage: spheres, extraStarts: new[] { raw.parameters }));
            var p = solution.parameters;
            var probes = LargeTranslationMotions(chain);
            cage.saturationCaged = Saturation(chain, probes, d => Vrm0SpringSimulator.Run(chain, probes[d].Value, p, spheres));
            return solution;
        }

        /// <summary>Fits the coefficients again after the cage radius changed: the previous ones rely on
        /// the chain being stopped earlier.</summary>
        internal static Vrm0SpecSolution RefitChanged(SimChain chain, SpecChainSource source, Vrm0SpecProfile profile,
            Vrm0SpecConverter.ReferenceProvider reference, bool locomotionSafe, float stiffnessScale,
            Vrm0LimitCage cage, Vrm0SpringParams start)
        {
            var spheres = cage.SimSpheres();
            var solution = Vrm0SpecConverter.Solve(chain, source, profile, reference: reference, locomotionSafe: locomotionSafe,
                stiffnessScale: stiffnessScale, cage: spheres, extraStarts: new[] { start });
            var p = SpringLocomotionGuard.ApplyToVrm0(chain, source, solution.parameters, profile, null, solution.bistable, out _);
            p.hitRadius = Mathf.Min(p.hitRadius, start.hitRadius);
            solution.parameters = p;
            var probes = LargeTranslationMotions(chain);
            cage.saturationCaged = Saturation(chain, probes, d => Vrm0SpringSimulator.Run(chain, probes[d].Value, p, spheres));
            return solution;
        }
    }
}
