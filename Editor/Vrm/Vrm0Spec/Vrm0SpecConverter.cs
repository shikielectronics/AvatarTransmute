using System;
using System.Collections.Generic;
using UnityEngine;

namespace AvatarTransmute.Vrm.Vrm0Spec
{
    /// <summary>Runtime compatibility profile (theory v2 3.1). Stiffness caps follow the bone length
    /// through the dimensionless stiffness α = kΔt/L, so short and long chains saturate alike.</summary>
    internal enum Vrm0SpecProfile { StrictVrm0 = 0, StandardVrm0 = 1, UnboundedVrm0 = 2 }

    /// <summary>Fitted VRM 0.x settings for one chain plus QA metrics (spec 6.1 SpringBoneSolutionIR).</summary>
    internal sealed class Vrm0SpecSolution
    {
        public Vrm0SpringParams parameters;
        public Vrm0SpringParams analytic;
        /// <summary>Normalised trajectory RMSE (fraction of chain length).</summary>
        public float trajectoryRmse;
        public float analyticTrajectoryRmse;
        public float equilibriumErrorDegrees;
        public float maxLimitViolationDegrees;
        public bool centerSearched;
        public float loss;
        public float analyticLoss;
        public int evaluations;
        /// <summary>True when <see cref="SpringLocomotionGuard"/> changed the fitted result.</summary>
        public bool locomotionGuarded;
        /// <summary>Bistability result of the reference probes (gravity guard must not touch these).</summary>
        public bool bistable;
        /// <summary>SPR-STILL2: fitted parameters per candidate center, effective length and gravity regime.</summary>
        public Dictionary<SimFrame, Vrm0SpringParams> fits;
        public Dictionary<SimFrame, float> centerLosses;
        public float effectiveLength;
        public bool fitGravity, againstGravity;
    }

    /// <summary>
    /// PhysBone → VRM 0.x conversion of one chain (spec phases 2 and 4): analytic initial solution,
    /// then trajectory matching of the VRM0 simulator against the PhysBone reference solver on the
    /// 180-frame canonical excitation suite, with a sigmoid-transformed Nelder–Mead search.
    /// </summary>
    internal static class Vrm0SpecConverter
    {
        internal const float ReferenceStep = 1f / 60f;
        internal const int EquilibriumFrame = RestChannelFrames - 1;
        /// <summary>Gravity chains rest 0.7 s (42 frames) before the excitation (theory v2 3.4-2).</summary>
        internal const int GravityRestFrames = 42;
        internal const float LambdaEquilibrium = 3f, LambdaJitter = 0.05f;
        /// <summary>Per-segment direction term (theory v2 3.4-3): keeps root phase and bend shape.</summary>
        internal const float LambdaDirection = 0.5f;
        /// <summary>Rest tilt given to both solvers when gravity points against an upright chain
        /// (θ0 &gt; 165°), so the unstable chain falls the same way in both (theory v2 3.4-1).</summary>
        internal const float InvertedTiltDegrees = 1f;
        /// <summary>Extra static hold after the suite: VRM 0.x has no gravity falloff, so a gravity
        /// that only shows within 30 frames can still tip an upright chain over later.</summary>
        internal const int StabilityFrames = 240;
        internal const float LambdaStability = 3f;
        internal const int HoldPulseFrames = 12;
        /// <summary>Hold disturbance = the small bistability probe (theory v3 1.2; v2's 20° pulse could
        /// knock a bistable chain into its second state).</summary>
        internal const float HoldPulseDegrees = 10f;
        /// <summary>Two-band suite weights (theory v3 1.2-3): everyday small motion dominates.</summary>
        internal const float BandLowWeight = 0.7f, BandHighWeight = 0.3f;
        internal const float ProbeSmallDegrees = 10f, ProbeLargeDegrees = 45f;
        internal const int ProbeRelaxFrames = 60;
        internal const float BistableGapDegrees = 30f, UprightToleranceDegrees = 15f;
        /// <summary>Inverse-gravity guard G ≤ k + 45 L_eff (theory v3 3.3): keeps (G − k)Δt below the bone
        /// length so a VRM 0.x bone cannot jump through its head in one frame.</summary>
        internal const float InverseGravityLengthFactor = 45f;

        /// <summary>k_max(L) = min(k_hard, 60 α_cap L_eff), G ≤ G_hard (theory v2 3.1).</summary>
        internal static void Limits(Vrm0SpecProfile profile, float effectiveLength, out float kMax, out float gMax, out float dMin, out float dMax)
        {
            float alphaCap, kHard;
            switch (profile)
            {
                case Vrm0SpecProfile.StandardVrm0: alphaCap = 4.5f; kHard = 24f; gMax = 12f; dMin = 0.02f; break;
                case Vrm0SpecProfile.UnboundedVrm0: alphaCap = 6f; kHard = 40f; gMax = 20f; dMin = 0.02f; break;
                default: alphaCap = 4f; kHard = 4f; gMax = 2f; dMin = 0.05f; break;
            }
            kMax = Mathf.Max(0.1f, Mathf.Min(kHard, 60f * alphaCap * Mathf.Max(1e-4f, effectiveLength)));
            dMax = 1f;
        }

        // ---------- Phase 2: weights and analytic solution ----------

        /// <summary>Moment weights w_i = L_i S_i / Σ L_m S_m (spec 3.2).</summary>
        internal static float[] MomentWeights(IList<float> lengths)
        {
            int m = lengths.Count;
            var w = new float[m];
            float total = 0f;
            for (int i = 0; i < m; i++)
            {
                float s = 0f;
                for (int j = i; j < m; j++) s += lengths[j];
                w[i] = lengths[i] * s;
                total += w[i];
            }
            for (int i = 0; i < m; i++) w[i] = total > 1e-12f ? w[i] / total : 1f / m;
            return w;
        }

        internal static float Weighted(float[] w, Func<int, float> value)
        {
            float s = 0f;
            for (int i = 0; i < w.Length; i++) s += w[i] * value(i);
            return s;
        }

        /// <summary>Initial solution: exact rotational equivalence for (k, d), spec 3.3 Step B for G.</summary>
        internal static Vrm0SpringParams Analytic(SimChain chain, SpecChainSource source, Vrm0SpecProfile profile,
            out float effectiveLength)
        {
            int m = chain.Count;
            var lengths = new float[m];
            for (int i = 0; i < m; i++) lengths[i] = chain.SegmentLength(i);
            var w = MomentWeights(lengths);
            effectiveLength = Weighted(w, i => lengths[i]);
            var j = source.joints;
            float pull = Weighted(w, i => j[i].pull), spring = Weighted(w, i => j[i].spring);
            float stiff = Weighted(w, i => j[i].stiffness), gravity = Weighted(w, i => j[i].gravity);
            float falloff = Weighted(w, i => j[i].gravityFalloff), immobile = Weighted(w, i => j[i].immobile);
            // Exact rotational equivalence (theory v3 2.1): with the head not translating, the reference
            // update θ' = A(θ + (1−d)(θ−θ₋)) + β θ (A = (1−β)(1−e), β = v1.0 keep pull, σ folded into d)
            // equals VRM 0.x θ' = (θ + (1−d_v)(θ−θ₋))/(1+α) for α = 1/(A+β) − 1, 1−d_v = A(1−d')/(A+β).
            float e = Weighted(w, i => { PhysBoneReferenceSolver.Coefficients(source, j[i], out float ee, out _, out _); return ee; });
            float dm = Weighted(w, i => { PhysBoneReferenceSolver.Coefficients(source, j[i], out _, out float dd, out _); return dd; });
            float blend = Weighted(w, i => { PhysBoneReferenceSolver.Coefficients(source, j[i], out _, out _, out float bb); return bb; });
            float dPrime = source.advanced && source.version11 ? 1f - (1f - blend) * (1f - dm) : dm;
            float keepPull = source.advanced && !source.version11 ? blend : 0f;
            float A = (1f - keepPull) * (1f - e);
            float alpha = 1f / Mathf.Max(1e-4f, A + keepPull) - 1f;
            float d = Mathf.Clamp(1f - A * (1f - dPrime) / Mathf.Max(1e-4f, A + keepPull), 0.02f, 1f);
            float k = 60f * alpha * effectiveLength;

            // Step B: gravity
            float gAbs = Mathf.Abs(gravity);
            float gEff = Mathf.Clamp(gAbs * (1f - 0.7f * Mathf.Clamp01(falloff)), 0f, 0.95f);
            float G;
            if (gAbs < 1e-5f) G = 0f;
            else if (source.version11)
            {
                if (pull <= 1e-4f) G = 0f;
                else
                {
                    var g = gravity >= 0 ? Vector3.down : Vector3.up;
                    var rEff = Vector3.zero;
                    for (int i = 0; i < m; i++) rEff += w[i] * (chain.Tail(i) - chain.joints[i]).normalized;
                    rEff = rEff.sqrMagnitude > 1e-12f ? rEff.normalized : g;
                    float theta0 = Mathf.Acos(Mathf.Clamp(Vector3.Dot(rEff, g), -1f, 1f));
                    float rho = theta0 > 0.05f && theta0 < Mathf.PI - 0.05f
                        ? Mathf.Sin(gEff * theta0) / Mathf.Max(1e-5f, Mathf.Sin((1f - gEff) * theta0))
                        : gEff / Mathf.Max(1e-5f, 1f - gEff);
                    G = k * Mathf.Min(rho, 4f);
                }
            }
            else G = 60f * (0.45f * gAbs * (1f - 0.7f * Mathf.Clamp01(falloff))) * effectiveLength;

            Limits(profile, effectiveLength, out float kMax, out float gMax, out float dMin, out float dMax);
            return new Vrm0SpringParams
            {
                stiffness = Mathf.Clamp(k, 0f, kMax),
                drag = Mathf.Clamp(d, dMin, dMax),
                gravityPower = Mathf.Clamp(G, 0f, gMax),
                gravityDir = gravity >= 0 ? Vector3.down : Vector3.up,
                hitRadius = HitRadius(w, source),
                center = SimFrame.World
            };
        }

        /// <summary>Smallest full-cone angle of a symmetric Angle/Polar limit; 180 when none.</summary>
        internal static float NarrowConeDegrees(SpecChainSource source)
        {
            if (source.limitType != SpecLimitType.Angle && source.limitType != SpecLimitType.Polar) return 180f;
            float min = 180f;
            foreach (var j in source.joints)
            {
                float a = source.limitType == SpecLimitType.Angle ? j.maxAngleX : Mathf.Min(j.maxAngleX, j.maxAngleZ);
                min = Mathf.Min(min, a);
            }
            return min;
        }

        /// <summary>r = 0.6 Σ w r + 0.4 max r (spec 3.2 note).</summary>
        internal static float HitRadius(float[] w, SpecChainSource source)
        {
            float max = 0f;
            foreach (var j in source.joints) max = Mathf.Max(max, j.radius);
            return Mathf.Max(0f, 0.6f * Weighted(w, i => source.joints[i].radius) + 0.4f * max);
        }

        // ---------- Phase 4: excitation, loss, search ----------

        /// <summary>Theory v4 4.2 channel lengths (frames, 60 Hz) and standard loss weights.</summary>
        internal const int RestChannelFrames = 36, RootRotationFrames = 60, HipsTranslationFrames = 48,
            ParentRotationFrames = 60, RootTranslationFrames = 60;
        /// <summary>Theory v4.1 5: symmetric pulses (+A then −A), each a 0.37 s raised cosine.</summary>
        internal const int RotationPulseFrames = 22, RotationPulseGap = 2;
        internal const float RootYawDegrees = 45f, ParentTiltDegrees = 25f;
        /// <summary>Theory v6.0 2.4 CITL weights (channels 1–4 and Ch3b sum to 1; Ch5 takes its share first).</summary>
        internal const float CitlWeightRest = 0.15f, CitlWeightRootRotation = 0.25f, CitlWeightHipsSmall = 0.15f,
            CitlWeightHipsLarge = 0.15f, CitlWeightParentRotation = 0.30f, CitlWeightRootTranslationMobile = 0.20f;
        internal const float WeightRest = 0.15f, WeightRootRotation = 0.25f, WeightHipsTranslation = 0.25f,
            WeightParentRotation = 0.25f, WeightRootTranslation = 0.10f, WeightRootTranslationMobile = 0.20f;
        /// <summary>Dev experiments only: replaces the root-translation channel weight when set.</summary>
        internal static float? RootTranslationWeightOverride;
        /// <summary>Theory v4.1 3.1: base weight of channel 5 when it is kept.</summary>
        internal const float WeightRootTranslationKept = 0.15f;
        /// <summary>
        /// Theory v4.1 4: angle-limit penalty. VRM 1.0 has real limits in its simulator, so 0 there.
        /// VRM 0.x: weight λ, applied only in channels 2–4 above (limit + dead zone). Both settable for
        /// the ablation (Step 2 compares λ ∈ {0, 0.3, 0.5} with a 5° dead zone).
        /// </summary>
        internal static float Vrm0LimitLambda = 0f, LimitDeadZoneDegrees = 5f;

        /// <summary>
        /// Theory v4.1 3.1: channel-5 (root translation) weight. A World center cannot reproduce World
        /// Immobile's translation damping, so World-Immobile chains with I ≥ 0.5 drop the channel
        /// (fitted on channels 1–4 only) and below 0.5 it fades with (1 − I)².
        /// </summary>
        internal static float RootTranslationWeight(bool immobileWorld, float immobile, SimFrame center)
        {
            if (RootTranslationWeightOverride.HasValue) return RootTranslationWeightOverride.Value;
            if (center != SimFrame.World || !immobileWorld) return WeightRootTranslationKept;
            float im = Mathf.Clamp01(immobile);
            if (im >= MobileImmobileThreshold) return 0f;
            return WeightRootTranslationKept * (1f - im) * (1f - im);
        }
        /// <summary>Below this weighted Immobile the root-translation channel gets the larger weight (v4 4.2 note).</summary>
        internal const float MobileImmobileThreshold = 0.5f;
        /// <summary>Extra center fits (added by SPR-STILL2) start from the first fitted center and use fewer iterations.</summary>
        internal const int ExtraCenterIterations = 4;

        /// <summary>
        /// Theory v4 4.2 five-channel suite on the avatar's real hierarchy offsets (the parent pivot is the
        /// chain parent's rest position in avatar-root space, so root rotation has the real lever arm):
        /// 1 rest (gravity settling), 2 avatar-root yaw pulses (+45°, −45°, v4.1) with the position fixed,
        /// 3 hips (parent) translation with the root fixed: 2 Hz 0.04 m bounce + a 0.08 m lateral pulse,
        /// 4 parent tilt pulses ±25° about the diagonal pitch/roll axis (v4.1), 5 root translation:
        /// a 0.8 m/s step and a two-tone shake. Channel 5's loss weight depends on the center (v4.1 3.1).
        /// <paramref name="smallMode"/> (bistable chains) scales every amplitude down so the reference
        /// never crosses its saddle. <paramref name="channelFrame"/> is the frame index within the
        /// current channel (time since its excitation started).
        /// </summary>
        internal static SimMotion CanonicalSuite(Vector3 parentPivot) =>
            CanonicalSuite(parentPivot, RestChannelFrames, Quaternion.identity, false, 0f, out _, out _);

        internal static SimMotion CanonicalSuite(Vector3 parentPivot, int restFrames, Quaternion restTilt, bool smallMode,
            float immobile, out float[] frameWeights, out int[] channelFrame)
        {
            restFrames = Mathf.Max(RestChannelFrames, restFrames);
            int c2 = restFrames, c3 = c2 + RootRotationFrames, c4 = c3 + HipsTranslationFrames,
                c5 = c4 + ParentRotationFrames, frames = c5 + RootTranslationFrames;
            var m = SimMotion.Static(frames, parentPivot);
            m.parentLocalOffset = new Vector3[frames];
            frameWeights = new float[frames];
            channelFrame = new int[frames];
            float scale = smallMode ? 0.3f : 1f;
            float yaw = RootYawDegrees * scale, tilt = ParentTiltDegrees * scale;
            float bounce = 0.04f * scale, lateral = 0.08f * scale;
            int second = RotationPulseFrames + RotationPulseGap;
            // diagonal pitch+roll axis so both bending planes are excited in one symmetric pair
            var tiltAxis = new Vector3(1f, 0f, 1f).normalized;
            float stepSpeed = smallMode ? 0.3f : 0.8f, shakeA = smallMode ? 0.03f : 0.06f, shakeB = smallMode ? 0.01f : 0.02f;
            float wRootTrans = RootTranslationWeightOverride ??
                               (immobile < MobileImmobileThreshold ? WeightRootTranslationMobile : WeightRootTranslation);
            var stepDir = new Vector3(1f, 0f, 1f).normalized;
            var shakeDir = new Vector3(1f, 0f, -1f).normalized;
            float Pulse(int f, int start, int length) =>
                f < start || f > start + length ? 0f : 0.5f * (1f - Mathf.Cos(2f * Mathf.PI * (f - start) / length));
            Vector3 offset = Vector3.zero;
            for (int f = 0; f < frames; f++)
            {
                m.parentLocalRotation[f] = restTilt;
                if (f < c2)
                {
                    frameWeights[f] = WeightRest / c2; channelFrame[f] = f;
                }
                else if (f < c3)
                {
                    int t = f - c2;
                    frameWeights[f] = WeightRootRotation / RootRotationFrames; channelFrame[f] = t;
                    float angle = yaw * (Pulse(t, 0, RotationPulseFrames) - Pulse(t, second, RotationPulseFrames));
                    m.avatarRoot[f] = new SimPose(Vector3.zero, Quaternion.AngleAxis(angle, Vector3.up));
                }
                else if (f < c4)
                {
                    int t = f - c3;
                    frameWeights[f] = WeightHipsTranslation / HipsTranslationFrames; channelFrame[f] = t;
                    // one 2 Hz bounce cycle (0.5 s, ends at zero) with the lateral pulse, then free settling
                    float bob = t <= 30 ? Mathf.Sin(2f * Mathf.PI * 2f * t / 60f) : 0f;
                    m.parentLocalOffset[f] = Vector3.up * (bounce * bob) + shakeDir * (lateral * Pulse(t, 0, 30));
                }
                else if (f < c5)
                {
                    int t = f - c4;
                    frameWeights[f] = WeightParentRotation / ParentRotationFrames; channelFrame[f] = t;
                    var rotation = Quaternion.AngleAxis(tilt * (Pulse(t, 0, RotationPulseFrames) - Pulse(t, second, RotationPulseFrames)), tiltAxis);
                    m.parentLocalRotation[f] = rotation * restTilt;
                }
                else
                {
                    int t = f - c5;
                    frameWeights[f] = wRootTrans / RootTranslationFrames; channelFrame[f] = t;
                    if (t < 15) offset += stepDir * (stepSpeed / 60f);
                    var shake = Vector3.zero;
                    if (t >= 25 && t < 55)
                    {
                        float tau = (t - 25) / 60f;
                        shake = shakeDir * (shakeA * Mathf.Sin(2f * Mathf.PI * 1.8f * tau) + shakeB * Mathf.Sin(2f * Mathf.PI * 3.5f * tau));
                    }
                    m.avatarRoot[f] = new SimPose(offset + shake, Quaternion.identity);
                }
            }
            return m;
        }

        /// <summary>
        /// Theory v4 3.2 center candidates. A VRM center removes both translation and rotation, while
        /// World Immobile removes only the root's translation (measured: rotation share 0), so World
        /// Immobile chains keep World unless the locomotion-safe option allows the avatar root.
        /// AllMotion removes the parent's full motion, matching a Parent center from Immobile 0.7.
        /// </summary>
        internal static List<SimFrame> CenterCandidates(SpecChainSource source, float immobile, bool allowCenter, bool locomotionSafe)
        {
            var centers = new List<SimFrame> { SimFrame.World };
            if (!allowCenter) return centers;
            if (source.immobileWorld)
            {
                if (locomotionSafe) centers.Add(SimFrame.AvatarRoot);
            }
            else if (immobile >= ParentCenterImmobile) centers.Add(SimFrame.Parent);
            return centers;
        }

        internal const float ParentCenterImmobile = 0.70f;

        /// <summary>Theory v4 4.4: chains with spring/momentum ≥ this get the decaying waveform + envelope loss.</summary>
        internal const float HighSpringThreshold = 0.75f;
        internal const float WaveformDecayFrames = 30f, LambdaEnvelope = 1f;

        internal sealed class Problem
        {
            public SimChain chain;
            public SpecChainSource source;
            public SimMotion motion;
            public SimTrajectory reference;
            public float[] weights;
            public float[] frameWeights;
            public float totalLength;
            public Vector3[] referenceEquilibrium;
            public SimMotion hold;
            public Vector3[] referenceHold;
            public int equilibriumFrame = EquilibriumFrame;
            public bool inverted;
            /// <summary>Theory v3 1.2 probe: settled angle from rest after a small and a large pulse.</summary>
            public float probeSmallDegrees, probeLargeDegrees;
            public bool bistable;
            /// <summary>Reference segment directions per frame (direction loss term).</summary>
            public Vector3[][] referenceDirections;
            /// <summary>Frame index within the current suite channel (theory v4 4.4 decay weight).</summary>
            public int[] channelFrame;
            /// <summary>spring/momentum ≥ 0.75: decaying waveform weight plus an envelope term.</summary>
            public bool highSpring;
            /// <summary>First frame of channels 2..5 (index 0 = channel 2).</summary>
            public int[] channelStart;
            /// <summary>Weighted Immobile and its type, for the channel-5 weight.</summary>
            public float immobile;
            public bool immobileWorld;
            /// <summary>Theory v6.0 2.4 Cage-in-the-Loop: the cage the candidate is simulated with.</summary>
            public IList<SimSphere> cage;
            /// <summary>Theory v6.0 2.3 Ch3b: large omnidirectional hips probes and their references.</summary>
            public List<KeyValuePair<string, SimMotion>> ch3b;
            public SimTrajectory[] ch3bReference;
            public bool Citl => cage != null;
        }

        /// <summary>Parent-local tilt that breaks the symmetry of an inverted (upright, gravity-down) chain.</summary>
        internal static Quaternion InvertedTilt(SimChain chain, SpecChainSource source)
        {
            if (!HasGravity(source)) return Quaternion.identity;
            var rEff = EffectiveRestDirection(chain);
            var g = GravityDirection(chain, source);
            if (rEff.sqrMagnitude < 1e-12f || Vector3.Angle(rEff, g) <= 165f) return Quaternion.identity;
            var axis = Vector3.Cross(rEff.normalized, Vector3.right);
            if (axis.sqrMagnitude < 1e-8f) axis = Vector3.Cross(rEff.normalized, Vector3.forward);
            // rotates the chain toward +X (a fixed, documented direction)
            return Quaternion.AngleAxis(InvertedTiltDegrees, axis.normalized);
        }

        internal static Vector3 EffectiveRestDirection(SimChain chain)
        {
            int n = chain.Count;
            var lengths = new float[n];
            for (int i = 0; i < n; i++) lengths[i] = chain.SegmentLength(i);
            var w = MomentWeights(lengths);
            var rEff = Vector3.zero;
            for (int i = 0; i < n; i++) rEff += w[i] * (chain.Tail(i) - chain.joints[i]).normalized;
            return rEff.sqrMagnitude > 1e-12f ? rEff.normalized : Vector3.zero;
        }

        internal static Vector3 GravityDirection(SimChain chain, SpecChainSource source)
        {
            int n = chain.Count;
            var lengths = new float[n];
            for (int i = 0; i < n; i++) lengths[i] = chain.SegmentLength(i);
            var w = MomentWeights(lengths);
            return Weighted(w, i => source.joints[i].gravity) >= 0 ? Vector3.down : Vector3.up;
        }

        /// <summary>Largest segment angle from its parent-rotated rest direction at the last frame.</summary>
        private static float SettledAngle(SimChain chain, SimMotion motion, SimTrajectory t)
        {
            int last = motion.FrameCount - 1;
            var dirs = Directions(chain, motion, t, last);
            var rotation = motion.Parent(last).rotation;
            float max = 0f;
            for (int i = 0; i < chain.Count; i++)
                max = Mathf.Max(max, Vector3.Angle(rotation * (chain.Tail(i) - chain.joints[i]).normalized, dirs[i]));
            return max;
        }

        private static SimMotion PulseThenRest(Vector3 pivot, Quaternion tilt, float degrees, int pulseFrames, int restFrames)
        {
            int frames = pulseFrames + restFrames;
            var m = SimMotion.Static(frames, pivot);
            for (int f = 0; f < frames; f++)
            {
                float angle = f <= pulseFrames ? degrees * 0.5f * (1f - Mathf.Cos(2f * Mathf.PI * f / pulseFrames)) : 0f;
                m.parentLocalRotation[f] = Quaternion.AngleAxis(angle, Vector3.right) * tilt;
            }
            return m;
        }

        /// <summary>Reference trajectory for one excitation; <c>kind</c> is one of the
        /// <see cref="ReferenceMotions"/> keys. Ultra mode answers from real PhysBone captures.</summary>
        internal delegate SimTrajectory ReferenceProvider(string kind, SimMotion motion);

        internal const string KindProbeSmall = "probeSmall", KindProbeLarge = "probeLarge",
            KindSuiteFull = "suiteFull", KindSuiteSmall = "suiteSmall", KindHold = "hold";

        /// <summary>Every excitation <see cref="Prepare"/> may ask for, in a fixed order (the small
        /// suite only exists when the bistability probe runs).</summary>
        internal static List<KeyValuePair<string, SimMotion>> ReferenceMotions(SimChain chain, SpecChainSource source)
        {
            bool gravity = HasGravity(source);
            int restFrames = gravity ? GravityRestFrames : RestChannelFrames;
            var tilt = InvertedTilt(chain, source);
            var list = new List<KeyValuePair<string, SimMotion>>();
            bool probe = gravity && Weighted(LengthWeights(chain), i => source.joints[i].gravityFalloff) > 1e-4f;
            if (probe)
            {
                list.Add(new KeyValuePair<string, SimMotion>(KindProbeSmall, PulseThenRest(chain.parentPosition, tilt, ProbeSmallDegrees, 12, ProbeRelaxFrames)));
                list.Add(new KeyValuePair<string, SimMotion>(KindProbeLarge, PulseThenRest(chain.parentPosition, tilt, ProbeLargeDegrees, 12, ProbeRelaxFrames)));
            }
            list.Add(new KeyValuePair<string, SimMotion>(KindSuiteFull, CanonicalSuite(chain.parentPosition, restFrames, tilt, false, 0f, out _, out _)));
            if (probe) list.Add(new KeyValuePair<string, SimMotion>(KindSuiteSmall, CanonicalSuite(chain.parentPosition, restFrames, tilt, true, 0f, out _, out _)));
            var hold = SimMotion.Static(StabilityFrames, chain.parentPosition);
            for (int f = 0; f < StabilityFrames; f++) hold.parentLocalRotation[f] = tilt;
            if (gravity)
            {
                // the small probe pulse before the hold: a VRM 0.x gravity that the chain only survives
                // while perfectly still must not pass (VRM 0.x has no falloff)
                for (int f = 0; f <= HoldPulseFrames; f++)
                {
                    float angle = HoldPulseDegrees * 0.5f * (1f - Mathf.Cos(2f * Mathf.PI * f / HoldPulseFrames));
                    hold.parentLocalRotation[f] = Quaternion.AngleAxis(angle, Vector3.right) * tilt;
                }
            }
            list.Add(new KeyValuePair<string, SimMotion>(KindHold, hold));
            return list;
        }

        private static float[] LengthWeights(SimChain chain)
        {
            var lengths = new float[chain.Count];
            for (int i = 0; i < chain.Count; i++) lengths[i] = chain.SegmentLength(i);
            return MomentWeights(lengths);
        }

        internal static Problem Prepare(SimChain chain, SpecChainSource source, ReferenceProvider reference = null)
        {
            if (reference == null) reference = (kind, motion) => PhysBoneReferenceSolver.Run(chain, source, motion);
            bool gravity = HasGravity(source);
            int restFrames = gravity ? GravityRestFrames : RestChannelFrames;
            var tilt = InvertedTilt(chain, source);
            var motions = new Dictionary<string, SimMotion>();
            foreach (var pair in ReferenceMotions(chain, source)) motions[pair.Key] = pair.Value;
            var problem = new Problem
            {
                chain = chain, source = source,
                weights = LengthWeights(chain), totalLength = Mathf.Max(1e-4f, chain.TotalLength),
                inverted = tilt != Quaternion.identity
            };
            // theory v3 1.2: bistability probe for chains with gravity and falloff
            if (motions.ContainsKey(KindProbeSmall))
            {
                var small = motions[KindProbeSmall];
                var large = motions[KindProbeLarge];
                problem.probeSmallDegrees = SettledAngle(chain, small, reference(KindProbeSmall, small));
                problem.probeLargeDegrees = SettledAngle(chain, large, reference(KindProbeLarge, large));
                problem.bistable = Mathf.Abs(problem.probeLargeDegrees - problem.probeSmallDegrees) > BistableGapDegrees;
            }
            string suiteKind = problem.bistable ? KindSuiteSmall : KindSuiteFull;
            float immobile = Weighted(problem.weights, i => source.joints[i].immobile);
            problem.motion = CanonicalSuite(chain.parentPosition, restFrames, tilt, problem.bistable, immobile,
                out problem.frameWeights, out problem.channelFrame);
            problem.highSpring = Weighted(problem.weights, i => source.joints[i].spring) >= HighSpringThreshold;
            int restLength = Mathf.Max(RestChannelFrames, restFrames);
            problem.channelStart = new[] { restLength, restLength + RootRotationFrames,
                restLength + RootRotationFrames + HipsTranslationFrames,
                restLength + RootRotationFrames + HipsTranslationFrames + ParentRotationFrames };
            problem.immobile = immobile;
            problem.immobileWorld = source.immobileWorld;
            problem.reference = reference(suiteKind, motions[suiteKind]);
            problem.equilibriumFrame = restFrames - 1;
            problem.referenceEquilibrium = SegmentDirections(problem, problem.reference, problem.equilibriumFrame);
            problem.referenceDirections = new Vector3[problem.motion.FrameCount][];
            for (int f = 0; f < problem.motion.FrameCount; f++) problem.referenceDirections[f] = SegmentDirections(problem, problem.reference, f);
            problem.hold = motions[KindHold];
            var hold = reference(KindHold, problem.hold);
            problem.referenceHold = Directions(chain, problem.hold, hold, StabilityFrames - 1);
            return problem;
        }

        private static Vector3[] SegmentDirections(Problem p, SimTrajectory t, int frame) =>
            Directions(p.chain, p.motion, t, frame);

        private static Vector3[] Directions(SimChain chain, SimMotion motion, SimTrajectory t, int frame)
        {
            int n = chain.Count;
            var dirs = new Vector3[n];
            var head = motion.Parent(frame).TransformPoint(chain.joints[0]);
            for (int i = 0; i < n; i++)
            {
                var tail = t.tails[frame][i];
                dirs[i] = (tail - head).normalized;
                head = tail;
            }
            return dirs;
        }

        /// <summary>Spec 5.3 loss and its QA metrics for one candidate.</summary>
        internal static float Loss(Problem p, Vrm0SpringParams candidate, out float rmse, out float eqDeg, out float limitDeg) =>
            LossWith(p, motion => Vrm0SpringSimulator.Run(p.chain, motion, candidate, p.cage), out rmse, out eqDeg, out limitDeg,
                candidate.center, p.Citl ? 0f : Vrm0LimitLambda);

        /// <summary>Spec 5.3 loss for any runtime simulator (VRM 0.x or VRM 1.0).</summary>
        internal static float LossWith(Problem p, Func<SimMotion, SimTrajectory> simulate, out float rmse, out float eqDeg, out float limitDeg,
            SimFrame center = SimFrame.World, float limitLambda = 0f)
        {
            var t = simulate(p.motion);
            int frames = t.Frames, n = p.chain.Count;
            // theory v4.1 3.1: channel-5 weight by center, channels 1–4 renormalised to the remainder
            int c5 = p.channelStart != null ? p.channelStart[3] : frames;
            float w5 = p.channelStart == null ? 0f : p.Citl
                ? (center == SimFrame.World && p.immobileWorld && p.immobile >= MobileImmobileThreshold ? 0f : CitlWeightRootTranslationMobile)
                : RootTranslationWeight(p.immobileWorld, p.immobile, center);
            // CITL frame weights of channels 1–4 already sum to 1 − Ch3b's share
            float suiteWeight14 = p.Citl ? 1f : WeightRest + WeightRootRotation + WeightHipsTranslation + WeightParentRotation;
            int c5Frames = Math.Max(1, frames - c5);
            float inv = 1f / p.totalLength;
            double traj = 0, jitter = 0, limit = 0, direction = 0;
            limitDeg = 0f;
            for (int f = 0; f < frames; f++)
            {
                var parentRotation = p.motion.Parent(f).rotation;
                var head = p.motion.Parent(f).TransformPoint(p.chain.joints[0]);
                for (int i = 0; i < n; i++)
                {
                    float fw = p.frameWeights == null ? 1f : p.channelStart == null ? p.frameWeights[f] * frames
                        : (f < c5 ? p.frameWeights[f] * (1f - w5) / suiteWeight14 : w5 / c5Frames) * frames;
                    var diff = (t.tails[f][i] - p.reference.tails[f][i]) * inv;
                    if (p.highSpring && p.channelFrame != null)
                    {
                        // theory v4 4.4: match the waveform early, the amplitude envelope later
                        float decay = Mathf.Exp(-p.channelFrame[f] / WaveformDecayFrames);
                        var rest = p.motion.Parent(f).TransformPoint(p.chain.Tail(i));
                        float env = ((t.tails[f][i] - rest).magnitude - (p.reference.tails[f][i] - rest).magnitude) * inv;
                        traj += fw * p.weights[i] * (decay * diff.sqrMagnitude + LambdaEnvelope * (1f - decay) * env * env);
                    }
                    else traj += fw * p.weights[i] * diff.sqrMagnitude;
                    var seg = t.tails[f][i] - head;
                    if (seg.sqrMagnitude > 1e-16f)
                        direction += fw * p.weights[i] * (1f - Vector3.Dot(seg.normalized, p.referenceDirections[f][i]));
                    if (f >= 2)
                    {
                        var acc = (t.tails[f][i] - 2f * t.tails[f - 1][i] + t.tails[f - 2][i]) * inv;
                        jitter += p.weights[i] * acc.sqrMagnitude;
                    }
                    if (p.source.limitType != SpecLimitType.None)
                    {
                        var restDir = (p.chain.Tail(i) - p.chain.joints[i]).normalized;
                        var axis = PhysBoneReferenceSolver.LimitAxis(p.source, i, parentRotation, restDir);
                        float max = p.source.limitType == SpecLimitType.Polar
                            ? Mathf.Max(p.source.joints[i].maxAngleX, p.source.joints[i].maxAngleZ)
                            : p.source.joints[i].maxAngleX;
                        float over = Vector3.Angle(axis, t.tails[f][i] - head) - max;
                        if (over > 0f) limitDeg = Mathf.Max(limitDeg, over);
                        // theory v4.1 4.2: dead-zone penalty in channels 2–4 only
                        float beyond = over - LimitDeadZoneDegrees;
                        bool penalised = p.channelStart == null || (f >= p.channelStart[0] && f < p.channelStart[3]);
                        if (beyond > 0f && penalised)
                            limit += p.weights[i] * (beyond * Mathf.Deg2Rad) * (beyond * Mathf.Deg2Rad);
                    }
                    head = t.tails[f][i];
                }
            }
            traj /= frames;
            if (p.Citl && p.ch3b != null)
            {
                // theory v6.0 2.4: Ch3b (large hips probes) simulated inside the cage
                double large = 0;
                int count = 0;
                for (int k = 0; k < p.ch3b.Count; k++)
                {
                    var probe = simulate(p.ch3b[k].Value);
                    var refT = p.ch3bReference[k];
                    for (int f = 0; f < probe.Frames; f++, count++)
                        for (int i = 0; i < n; i++)
                            large += p.weights[i] * ((probe.tails[f][i] - refT.tails[f][i]) * inv).sqrMagnitude;
                }
                traj += CitlWeightHipsLarge * (1f - w5) * large / Math.Max(1, count);
            }
            jitter /= Math.Max(1, frames - 2);
            limit /= frames;
            direction /= frames;
            var eq = SegmentDirections(p, t, p.equilibriumFrame);
            double eqLoss = 0;
            eqDeg = 0f;
            for (int i = 0; i < n; i++)
            {
                float a = Vector3.Angle(eq[i], p.referenceEquilibrium[i]);
                eqLoss += p.weights[i] * (a * Mathf.Deg2Rad) * (a * Mathf.Deg2Rad);
                eqDeg = Mathf.Max(eqDeg, a);
            }
            var held = Directions(p.chain, p.hold, simulate(p.hold), StabilityFrames - 1);
            double stability = 0;
            for (int i = 0; i < n; i++)
            {
                float a = Vector3.Angle(held[i], p.referenceHold[i]) * Mathf.Deg2Rad;
                stability += p.weights[i] * a * a;
            }
            rmse = (float)Math.Sqrt(traj);
            return (float)(traj + LambdaEquilibrium * eqLoss + limitLambda * limit + LambdaJitter * jitter +
                           LambdaStability * stability + LambdaDirection * direction);
        }

        internal static float Sigmoid(float z) => 1f / (1f + Mathf.Exp(-z));
        internal static float Logit(float u) { u = Mathf.Clamp(u, 1e-4f, 1f - 1e-4f); return Mathf.Log(u / (1f - u)); }

        /// <summary>
        /// SPR-STILL2 center candidates used by Solve (the public CenterCandidates helper stays as theory v4).
        /// AllMotion chains with high Immobile compare the parent bone and the avatar root; World is never
        /// a candidate there. Near Immobile 1.0 the parent bone stays alone.
        /// </summary>
        internal static List<SimFrame> SolveCenterCandidates(SpecChainSource source, float immobile, bool allowCenter, bool locomotionSafe)
        {
            if (!allowCenter) return CenterCandidates(source, immobile, allowCenter, locomotionSafe);
            bool forced = SpringLocomotionGuard.RequiresLocomotionSafeCenter(source, immobile, out var safeCenter);
            bool allMotion = source != null && !source.immobileWorld;
            if (allMotion && (forced || immobile >= ParentCenterImmobile))
            {
                if (immobile >= SpringCenterSelection.AllMotionKeepParentImmobile) return new List<SimFrame> { SimFrame.Parent };
                if (forced) return new List<SimFrame> { SimFrame.Parent, SimFrame.AvatarRoot };
                return new List<SimFrame> { SimFrame.World, SimFrame.Parent, SimFrame.AvatarRoot };
            }
            if (forced) return new List<SimFrame> { safeCenter };
            return CenterCandidates(source, immobile, allowCenter, locomotionSafe);
        }

        internal static Vrm0SpecSolution Solve(SimChain chain, SpecChainSource source, Vrm0SpecProfile profile,
            bool allowCenter = true, int maxIterations = 80, IList<SimFrame> forcedCenters = null,
            ReferenceProvider reference = null, bool locomotionSafe = false, float stiffnessScale = 1f,
            IList<SimSphere> cage = null, IList<Vrm0SpringParams> extraStarts = null)
        {
            var problem = Prepare(chain, source, reference);
            if (cage != null) PrepareCitl(problem, cage, reference);
            var analytic = Analytic(chain, source, profile, out float effectiveLength);
            Limits(profile, effectiveLength, out float kMax, out float gMax, out float dMin, out float dMax);
            bool fitGravity = analytic.gravityPower > 1e-5f || HasGravity(source);
            // theory v3 1.2-2: a bistable chain that stays upright after the small probe keeps its
            // everyday attractor only without VRM 0.x gravity (no falloff in VRM 0.x)
            if (fitGravity && problem.bistable && problem.probeSmallDegrees < UprightToleranceDegrees) fitGravity = false;
            // theory v3 3.3: a chain against gravity must keep (G − k) below 45 L_eff
            bool againstGravity = HasGravity(source) &&
                                  Vector3.Dot(EffectiveRestDirection(chain), GravityDirection(chain, source)) < -0.5f;
            float immobile = Weighted(problem.weights, i => source.joints[i].immobile);
            var centers = SolveCenterCandidates(source, immobile, allowCenter, locomotionSafe);
            if (forcedCenters != null) { centers.Clear(); centers.AddRange(forcedCenters); }

            int evaluations = 0;
            Vrm0SpringParams Decode(float[] z, SimFrame center) => new Vrm0SpringParams
            {
                stiffness = kMax * Sigmoid(z[0]),
                drag = dMin + (dMax - dMin) * Sigmoid(z[1]),
                gravityPower = !fitGravity ? 0f : againstGravity
                    ? Mathf.Min(gMax * Sigmoid(z[2]), kMax * Sigmoid(z[0]) + InverseGravityLengthFactor * effectiveLength)
                    : gMax * Sigmoid(z[2]),
                gravityDir = analytic.gravityDir,
                hitRadius = analytic.hitRadius,
                center = center
            };
            float Evaluate(float[] z, SimFrame center)
            {
                evaluations++;
                return Loss(problem, Decode(z, center), out _, out _, out _);
            }
            Vrm0SpringParams SearchAt(SimFrame center, out float loss, Vrm0SpringParams? warmStart = null, int? iterationLimit = null)
            {
                int dims = fitGravity ? 3 : 2;
                var start = new float[dims];
                if (warmStart.HasValue && warmStart.Value.stiffness > -1f)
                {
                    var w = warmStart.Value;
                    start[0] = Logit(Mathf.Clamp(w.stiffness / kMax, 1e-4f, 0.9999f));
                    start[1] = Logit(Mathf.Clamp((w.drag - dMin) / Mathf.Max(1e-4f, dMax - dMin), 1e-4f, 0.9999f));
                    if (fitGravity) start[2] = Logit(Mathf.Clamp(w.gravityPower / gMax, 1e-4f, 0.9999f));
                }
                else
                {
                    start[0] = Logit(analytic.stiffness / kMax);
                    start[1] = Logit((analytic.drag - dMin) / Mathf.Max(1e-4f, dMax - dMin));
                    if (fitGravity) start[2] = Logit(analytic.gravityPower / gMax);
                    // coarse pre-scan guards against a poor analytic start
                    float startLoss = Evaluate(start, center);
                    foreach (float ku in new[] { 0.02f, 0.08f, 0.25f, 0.6f })
                    foreach (float du in new[] { 0.05f, 0.2f, 0.45f, 0.8f })
                    {
                        var z = (float[])start.Clone();
                        z[0] = Logit(ku); z[1] = Logit(du);
                        float l = Evaluate(z, center);
                        if (l < startLoss) { startLoss = l; start = z; }
                    }
                }
                int iterations = iterationLimit.HasValue ? iterationLimit.Value : maxIterations;
                var result = NelderMead(z => Evaluate(z, center), start, iterations, 1e-4f);
                loss = Evaluate(result, center);
                return Decode(result, center);
            }
            Vrm0SpringParams WithScale(Vrm0SpringParams p)
            {
                // theory v5.0 5.2: the "揺れにくさ" slider scales the fitted stiffness (as in VRM 1.0)
                if (!float.IsNaN(stiffnessScale) && Mathf.Abs(stiffnessScale - 1f) > 1e-6f)
                    p.stiffness = Mathf.Clamp(p.stiffness * Mathf.Clamp(stiffnessScale, 0f, 10f), 0f, kMax);
                return p;
            }

            // the exact-equivalence start is itself a candidate only when World is an allowed center
            Vrm0SpringParams best = analytic;
            float bestLoss = float.MaxValue;
            bool hasBest = false;
            if (centers.Contains(SimFrame.World))
            {
                bestLoss = Loss(problem, analytic, out _, out _, out _);
                hasBest = true;
            }
            if (extraStarts != null)
                foreach (var s in extraStarts)
                {
                    if (!centers.Contains(s.center)) continue;
                    float l = Loss(problem, s, out _, out _, out _);
                    if (!hasBest || l < bestLoss) { bestLoss = l; best = s; hasBest = true; }
                }
            var byCenter = new Dictionary<SimFrame, Vrm0SpringParams>();
            var centerLosses = new Dictionary<SimFrame, float>();
            foreach (var center in centers)
            {
                Vrm0SpringParams? warm = null;
                int? iterationLimit = null;
                if (byCenter.Count > 0 && center == SimFrame.AvatarRoot && source != null && !source.immobileWorld)
                {
                    SimFrame warmCenter = centers[0];
                    float warmLoss = float.MaxValue;
                    foreach (var kv in centerLosses)
                        if (kv.Value < warmLoss) { warmLoss = kv.Value; warmCenter = kv.Key; }
                    warm = byCenter[warmCenter];
                    iterationLimit = Mathf.Min(maxIterations, ExtraCenterIterations);
                }
                var candidate = SearchAt(center, out float loss, warm, iterationLimit);
                byCenter[center] = WithScale(candidate);
                centerLosses[center] = loss;
                if (!hasBest || loss < bestLoss) { bestLoss = loss; best = candidate; hasBest = true; }
            }
            if (!hasBest) { best = analytic; bestLoss = 0f; }
            best = WithScale(best);
            Vrm0SpringParams Refit(SimFrame center)
            {
                if (!byCenter.TryGetValue(center, out var candidate))
                {
                    candidate = WithScale(SearchAt(center, out float loss));
                    byCenter[center] = candidate;
                    centerLosses[center] = loss;
                }
                return candidate;
            }
            best = SpringLocomotionGuard.ApplyToVrm0(chain, source, best, analytic, effectiveLength, profile,
                problem.bistable, Refit, out bool guarded);
            var solution = new Vrm0SpecSolution
            {
                parameters = best, analytic = analytic, centerSearched = centers.Count > 1, evaluations = evaluations,
                locomotionGuarded = guarded, bistable = problem.bistable,
                fits = byCenter, centerLosses = centerLosses, effectiveLength = effectiveLength,
                fitGravity = fitGravity, againstGravity = againstGravity
            };
            solution.loss = Loss(problem, best, out solution.trajectoryRmse, out solution.equilibriumErrorDegrees, out solution.maxLimitViolationDegrees);
            solution.analyticLoss = Loss(problem, analytic, out solution.analyticTrajectoryRmse, out _, out _);
            return solution;
        }

        /// <summary>
        /// Theory v6.0 2.4 Step 2: reweights the suite to the CITL channel weights (Ch1 .15, Ch2 .25,
        /// Ch3a .15, Ch4 .30; Ch3b .15 is its own term) and loads the Ch3b references.
        /// </summary>
        internal static void PrepareCitl(Problem problem, IList<SimSphere> cage, ReferenceProvider reference)
        {
            if (reference == null) reference = (kind, motion) => PhysBoneReferenceSolver.Run(problem.chain, problem.source, motion);
            problem.cage = cage;
            var s = problem.channelStart;
            int c2 = s[0], c3 = s[1], c4 = s[2], c5 = s[3];
            for (int f = 0; f < c5 && f < problem.frameWeights.Length; f++)
                problem.frameWeights[f] = f < c2 ? CitlWeightRest / c2
                    : f < c3 ? CitlWeightRootRotation / (c3 - c2)
                    : f < c4 ? CitlWeightHipsSmall / (c4 - c3)
                    : CitlWeightParentRotation / (c5 - c4);
            problem.ch3b = Vrm0LimitCageBuilder.LargeTranslationMotions(problem.chain);
            problem.ch3bReference = new SimTrajectory[problem.ch3b.Count];
            for (int k = 0; k < problem.ch3b.Count; k++)
                problem.ch3bReference[k] = reference(problem.ch3b[k].Key, problem.ch3b[k].Value);
        }

        internal static bool HasGravity(SpecChainSource source)
        {
            foreach (var j in source.joints) if (Mathf.Abs(j.gravity) > 1e-5f) return true;
            return false;
        }

        /// <summary>Plain Nelder–Mead on an unconstrained space.</summary>
        internal static float[] NelderMead(Func<float[], float> f, float[] start, int maxIterations, float relTol)
        {
            int n = start.Length;
            var simplex = new float[n + 1][];
            var values = new float[n + 1];
            simplex[0] = (float[])start.Clone();
            values[0] = f(simplex[0]);
            for (int i = 0; i < n; i++)
            {
                var p = (float[])start.Clone();
                p[i] += 0.8f;
                simplex[i + 1] = p;
                values[i + 1] = f(p);
            }
            for (int iter = 0; iter < maxIterations; iter++)
            {
                Array.Sort(values, simplex);
                float spread = Mathf.Abs(values[n] - values[0]);
                if (spread <= relTol * (Mathf.Abs(values[0]) + 1e-12f)) break;
                var centroid = new float[n];
                for (int i = 0; i < n; i++)
                for (int j = 0; j < n; j++) centroid[j] += simplex[i][j] / n;
                float[] Along(float c) { var q = new float[n]; for (int j = 0; j < n; j++) q[j] = centroid[j] + c * (simplex[n][j] - centroid[j]); return q; }
                var reflected = Along(-1f);
                float fr = f(reflected);
                if (fr < values[0])
                {
                    var expanded = Along(-2f);
                    float fe = f(expanded);
                    if (fe < fr) { simplex[n] = expanded; values[n] = fe; }
                    else { simplex[n] = reflected; values[n] = fr; }
                }
                else if (fr < values[n - 1]) { simplex[n] = reflected; values[n] = fr; }
                else
                {
                    var contracted = fr < values[n] ? Along(-0.5f) : Along(0.5f);
                    float fc = f(contracted);
                    if (fc < Mathf.Min(fr, values[n])) { simplex[n] = contracted; values[n] = fc; }
                    else
                    {
                        for (int i = 1; i <= n; i++)
                        {
                            for (int j = 0; j < n; j++) simplex[i][j] = simplex[0][j] + 0.5f * (simplex[i][j] - simplex[0][j]);
                            values[i] = f(simplex[i]);
                        }
                    }
                }
            }
            Array.Sort(values, simplex);
            return simplex[0];
        }

        // ---------- Phase 4: grouping ----------

        /// <summary>Spec 5.5 merge tolerances.</summary>
        internal static bool CanMerge(Vrm0SpringParams a, Vrm0SpringParams b)
        {
            if (a.center != b.center) return false;
            if (Vector3.Dot(a.gravityDir, b.gravityDir) < 0.999f) return false;
            if (Mathf.Abs(a.stiffness - b.stiffness) / Mathf.Max(Mathf.Max(a.stiffness, b.stiffness), 0.1f) > 0.08f) return false;
            if (Mathf.Abs(a.drag - b.drag) > 0.04f) return false;
            if (Mathf.Abs(a.gravityPower - b.gravityPower) / Mathf.Max(Mathf.Max(a.gravityPower, b.gravityPower), 0.1f) > 0.08f) return false;
            return Mathf.Abs(a.hitRadius - b.hitRadius) <= 0.005f;
        }
    }
}
