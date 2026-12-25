using System.Collections.Generic;
using UnityEngine;

namespace AvatarTransmute.Vrm.Vrm0Spec
{
    /// <summary>
    /// SPR-STILL4: the last VRM 0.x check, run on the values that are written. The candidate selection
    /// rotates the chain's own parent and compares locomotion with a 60 Hz original, so it misses the
    /// translation a hips rotation gives to a distant chain root and the frame-rate dependence of
    /// PhysBone. Here the original and the output run the same hips rotations about the real hips
    /// position and the same walk / run / turn / jump / teleport at the same frame rate. A chain that
    /// passes keeps its values untouched; otherwise a stiffer or more damped setting is searched.
    /// </summary>
    internal sealed class SpringFinalGuard
    {
        internal const float OverturnDegrees = Vrm1CenterSelection.OverturnDegrees;
        internal const float MaxSwingExcessDegrees = Vrm1CenterSelection.MaxSwingExcessDegrees;
        internal const float MaxReturnExcessDegrees = Vrm1CenterSelection.MaxReturnExcessDegrees;
        /// <summary>Kept below the 90 deg line because runtimes differ from this simulation by rounding.</summary>
        internal const float OverturnMarginDegrees = 2f;
        /// <summary>Differences below this are not visible and do not start or stop a search.</summary>
        internal const float ToleranceDegrees = 1f;
        internal const float OverturnTradeDegrees = 10f;
        internal const float HipsDegrees = 30f;
        private const float HipsStart = 0.1f, HipsRamp = 0.4f, HipsHoldEnd = 0.9f, HipsDuration = 1.4f;
        internal static readonly int[] FrameRates = { 30, 60, 90, 120 };

        /// <summary>Contact with body spheres makes the response non-monotonic, so the range up to the
        /// profile maximum is stepped instead of bisected.</summary>
        private const float StiffnessRatio = 1.15f;
        private const float MinStiffnessFraction = 0.02f;
        private const int PassingStiffnessesPerDrag = 2;

        /// <summary>Verification hook: reproduces the output without the final check.</summary>
        internal static bool DisableForComparison;

        internal struct Metrics
        {
            public float peak, end, swing;
        }

        internal sealed class Outcome
        {
            public bool changed, stillUnsafe;
            public Vrm0SpringParams parameters;
            public SpringCenterSelection.Candidate candidate;
            public float violationBefore, violationAfter;
            public string worstMotion;
        }

        private sealed class Probe
        {
            public string name;
            public SimMotion motion;
            public bool hips;
            public Metrics reference;
            public bool hasReference;
        }

        private static List<(string name, SimMotion motion)> locomotion;

        private readonly SimChain chain;
        private readonly SpecChainSource source;
        private readonly IList<SimSphere> colliders, hipsColliders;
        private readonly List<Probe> rotationProbes = new List<Probe>(), locomotionProbes = new List<Probe>();
        private readonly Vector3[] rest;
        private readonly Vrm0SpringSimulator.FrameBuffers buffers = new Vrm0SpringSimulator.FrameBuffers();
        private SpringCenterSelection.Context context;

        /// <param name="hipsPivot">Rest position of the hips; null when the chain does not follow the hips.</param>
        /// <param name="hipsColliders">Same spheres as <paramref name="colliders"/>, with those under the
        /// hips attached to the rotating frame.</param>
        internal SpringFinalGuard(SimChain chain, SpecChainSource source, IList<SimSphere> colliders,
            Vector3? hipsPivot, IList<SimSphere> hipsColliders)
        {
            this.chain = chain;
            this.source = source;
            this.colliders = colliders;
            this.hipsColliders = hipsColliders ?? colliders;
            rest = new Vector3[chain.Count];
            for (int i = 0; i < rest.Length; i++)
            {
                var c = chain.Tail(i) - chain.joints[i];
                rest[i] = c.sqrMagnitude > 1e-16f ? c.normalized : Vector3.up;
            }
            if (hipsPivot.HasValue)
                foreach (int fps in FrameRates)
                    for (int sign = -1; sign <= 1; sign += 2)
                        rotationProbes.Add(new Probe
                        {
                            name = "hips" + (sign * 30) + "@" + fps, hips = true,
                            motion = HipsMotion(hipsPivot.Value, sign * HipsDegrees, fps)
                        });
            var rotations = SpringCenterSelection.RotationProbes(chain);
            for (int k = 0; k < rotations.Length; k++)
                rotationProbes.Add(new Probe { name = "parentRotation" + k, motion = rotations[k] });
            foreach (var entry in Locomotion()) locomotionProbes.Add(new Probe { name = entry.name, motion = entry.motion });
        }

        internal static SimMotion HipsMotion(Vector3 pivot, float degrees, int fps)
        {
            int frames = Mathf.CeilToInt(HipsDuration * fps - 1e-3f) + 1;
            var motion = SimMotion.Static(frames, pivot);
            motion.deltaTime = 1f / fps;
            for (int f = 0; f < frames; f++)
            {
                float t = f / (float)fps;
                float unit = Smooth((t - HipsStart) / HipsRamp) - Smooth((t - HipsHoldEnd) / HipsRamp);
                motion.parentLocalRotation[f] = Quaternion.AngleAxis(degrees * unit, Vector3.right);
            }
            return motion;
        }

        private static float Smooth(float x)
        {
            x = Mathf.Clamp01(x);
            return x * x * (3f - 2f * x);
        }

        /// <summary>The VRM 1.0 locomotion probes, mirrored on Z because UniVRM mirrors VRM 0.x nodes on Z.</summary>
        internal static List<(string name, SimMotion motion)> Locomotion()
        {
            if (locomotion != null) return locomotion;
            var list = new List<(string, SimMotion)>();
            foreach (var probe in Vrm1CenterSelection.FlowProbes)
            {
                var original = probe.motion;
                var motion = SimMotion.Static(original.FrameCount, Vector3.zero);
                motion.deltaTime = original.deltaTime;
                motion.frameDeltaTimes = original.frameDeltaTimes;
                for (int f = 0; f < original.FrameCount; f++)
                {
                    var p = original.avatarRoot[f].position;
                    var q = original.avatarRoot[f].rotation;
                    motion.avatarRoot[f] = new SimPose(new Vector3(p.x, p.y, -p.z), new Quaternion(-q.x, -q.y, q.z, q.w));
                }
                list.Add((probe.name, motion));
            }
            locomotion = list;
            return list;
        }

        private sealed class Accumulator
        {
            private readonly SimChain chain;
            private readonly Vector3[] rest;
            private readonly List<Vector3[]> directions = new List<Vector3[]>();

            internal Accumulator(SimChain chain, Vector3[] rest) { this.chain = chain; this.rest = rest; }

            internal void Add(SimPose parent, Vector3[] tails)
            {
                var inverse = Quaternion.Inverse(parent.rotation);
                var head = parent.TransformPoint(chain.joints[0]);
                var row = new Vector3[rest.Length];
                for (int i = 0; i < row.Length; i++)
                {
                    var d = tails[i] - head;
                    row[i] = d.sqrMagnitude > 1e-16f ? inverse * d.normalized : rest[i];
                    head = tails[i];
                }
                directions.Add(row);
            }

            internal Metrics Result()
            {
                var m = new Metrics();
                var settled = directions[directions.Count - 1];
                foreach (var row in directions)
                {
                    float frame = 0f;
                    for (int i = 0; i < row.Length; i++)
                    {
                        frame = Mathf.Max(frame, Vector3.Angle(rest[i], row[i]));
                        m.swing = Mathf.Max(m.swing, Vector3.Angle(settled[i], row[i]));
                    }
                    m.peak = Mathf.Max(m.peak, frame);
                    m.end = frame;
                }
                return m;
            }
        }

        private Metrics Reference(Probe probe)
        {
            if (probe.hasReference) return probe.reference;
            var trajectory = PhysBoneReferenceSolver.Run(chain, source, probe.motion);
            var accumulator = new Accumulator(chain, rest);
            for (int f = 0; f < trajectory.Frames; f++) accumulator.Add(probe.motion.Parent(f), trajectory.tails[f]);
            probe.reference = accumulator.Result();
            probe.hasReference = true;
            return probe.reference;
        }

        private Metrics Measure(Probe probe, Vrm0SpringParams p)
        {
            var accumulator = new Accumulator(chain, rest);
            Vrm0SpringSimulator.ForEachFrame(chain, probe.motion, p, probe.hips ? hipsColliders : colliders, null, buffers,
                (f, parent, tails) => accumulator.Add(parent, tails));
            return accumulator.Result();
        }

        /// <summary>Largest angle by which the output leaves the allowed range on one motion; an
        /// overturn the original does not have is also reported separately.</summary>
        internal static float Violation(Metrics output, Metrics reference, out bool overturn)
        {
            const float line = OverturnDegrees - OverturnMarginDegrees;
            overturn = reference.peak <= OverturnDegrees && output.peak > line + ToleranceDegrees ||
                       reference.swing <= OverturnDegrees && output.swing > line + ToleranceDegrees;
            float v = Mathf.Max(output.peak - reference.peak, output.swing - reference.swing) - MaxSwingExcessDegrees;
            v = Mathf.Max(v, output.end - reference.end - MaxReturnExcessDegrees);
            if (reference.peak <= OverturnDegrees) v = Mathf.Max(v, output.peak - line);
            if (reference.swing <= OverturnDegrees) v = Mathf.Max(v, output.swing - line);
            return Mathf.Max(0f, v);
        }

        /// <summary>A chain centered on the parent or the avatar root does not see locomotion.</summary>
        private IEnumerable<Probe> Probes(SimFrame center)
        {
            foreach (var probe in rotationProbes) yield return probe;
            if (center == SimFrame.World)
                foreach (var probe in locomotionProbes) yield return probe;
        }

        internal readonly struct Verdict
        {
            public readonly int overturns;
            public readonly float worst;
            public readonly string motion;
            public Verdict(int overturns, float worst, string motion)
            {
                this.overturns = overturns;
                this.worst = worst;
                this.motion = motion;
            }
            public bool Safe => overturns == 0 && worst <= ToleranceDegrees;
            public bool BetterThan(Verdict other) =>
                overturns != other.overturns ? overturns < other.overturns : worst < other.worst - ToleranceDegrees;
        }

        /// <param name="perProbe">Violations of the values being replaced; a candidate that is worse on
        /// any motion than both the limit and that value is stopped at once.</param>
        /// <param name="toBeat">Best setting so far; an overturning candidate that cannot beat it is stopped.</param>
        private Verdict Judge(Vrm0SpringParams p, Dictionary<Probe, float> perProbe, bool record, out bool worsened,
            float extraAllowance = 0f, Verdict? toBeat = null)
        {
            int overturns = 0;
            float worst = 0f;
            string motion = null;
            worsened = false;
            foreach (var probe in Probes(p.center))
            {
                float v = Violation(Measure(probe, p), Reference(probe), out bool overturn);
                if (overturn) overturns++;
                if (v > worst) { worst = v; motion = probe.name; }
                if (record) perProbe[probe] = v;
                else if (perProbe != null && v > ToleranceDegrees + Mathf.Max(extraAllowance, perProbe.TryGetValue(probe, out float before) ? before : 0f))
                {
                    worsened = true;
                    break;
                }
                if (toBeat.HasValue && overturns > 0 && !new Verdict(overturns, worst, null).BetterThan(toBeat.Value))
                {
                    worsened = true;
                    break;
                }
            }
            return new Verdict(overturns, worst, motion);
        }

        internal SpringCenterSelection.Context Context =>
            context ?? (context = SpringCenterSelection.Context.Create(chain, source, colliders));

        internal Outcome Apply(Vrm0SpringParams current, Vrm0SpecProfile profile, float effectiveLength, bool againstGravity)
        {
            var before = new Dictionary<Probe, float>();
            var verdict = Judge(current, before, true, out _);
            var outcome = new Outcome
            {
                parameters = current, violationBefore = verdict.worst, violationAfter = verdict.worst,
                worstMotion = verdict.motion, stillUnsafe = verdict.overturns > 0
            };
            if (verdict.Safe || DisableForComparison) return outcome;

            // the motions that fail now decide most candidates, so they run first
            rotationProbes.Sort((a, b) => Order(a, b, before));
            locomotionProbes.Sort((a, b) => Order(a, b, before));

            var currentState = Context.Evaluate(current, "finalGuardBefore");
            float restLimit = currentState.restDirectionError + SpringCenterSelection.RestWorseningMarginDegrees;
            float limitLimit = Mathf.Max(currentState.maxLimitExcess, SpringCenterSelection.MaxLimitExcessDegrees);
            Vrm0SpecConverter.Limits(profile, effectiveLength, out float kMax, out _, out _, out float dragMax);
            float gravityCap = SpringCenterSelection.GravityCap(profile, effectiveLength, current, againstGravity);
            float baseStiffness = Mathf.Max(current.stiffness, MinStiffnessFraction * kMax);
            var drags = new List<float> { current.drag };
            foreach (float d in new[] { 0.5f * (current.drag + dragMax), dragMax })
                if (d > drags[drags.Count - 1] + 0.02f) drags.Add(d);

            SpringCenterSelection.Candidate best = null;
            var bestVerdict = verdict;
            bool Consider(Vrm0SpringParams p, Verdict v, float extraAllowance)
            {
                if (best != null && bestVerdict.Safe && !v.Safe) return false;
                var c = Context.Evaluate(p, "finalGuard");
                if (c.restDirectionError > restLimit || c.maxLimitExcess > limitLimit + extraAllowance + 1e-3f) return false;
                bool replace = best == null
                    ? v.Safe || v.BetterThan(verdict)
                    : v.Safe != bestVerdict.Safe ? v.Safe
                    : v.Safe ? Preferred(c, best)
                    : v.BetterThan(bestVerdict);
                if (replace)
                {
                    best = c;
                    bestVerdict = v;
                }
                return v.overturns == 0 && v.worst <= ToleranceDegrees + extraAllowance;
            }
            void Search(SimFrame center, float extraAllowance)
            {
                foreach (float drag in drags)
                {
                    int passing = 0;
                    for (float k = Mathf.Min(baseStiffness, kMax); ; k = Mathf.Min(kMax, k * StiffnessRatio))
                    {
                        var p = SpringCenterSelection.WithCenter(current, center);
                        p.stiffness = k;
                        p.drag = drag;
                        bool anySafe = false;
                        foreach (var q in GravityVariants(p, gravityCap))
                        {
                            var v = Judge(q, before, false, out bool worsened, extraAllowance, bestVerdict);
                            if (worsened) continue;
                            anySafe |= Consider(q, v, extraAllowance);
                        }
                        if (anySafe && ++passing >= PassingStiffnessesPerDrag || k >= kMax) break;
                    }
                }
            }
            Search(current.center, 0f);
            // Leaving World removes all locomotion sway, so a small excess does not justify it.
            if (current.center == SimFrame.World && bestVerdict.overturns > 0) Search(SimFrame.AvatarRoot, 0f);
            // Overturning is the worst defect: if it cannot be removed otherwise, another motion may
            // exceed the original by a little more than the normal limit.
            // Less drag lets the chain slide off a body sphere instead of being carried by it.
            if (bestVerdict.overturns > 0)
            {
                foreach (float factor in new[] { 0.75f, 0.5f }) drags.Add(factor * current.drag);
                Search(current.center == SimFrame.World ? SimFrame.AvatarRoot : current.center, OverturnTradeDegrees);
            }
            if (best == null) return outcome;
            outcome.changed = true;
            outcome.parameters = best.parameters;
            outcome.candidate = best;
            outcome.violationAfter = bestVerdict.worst;
            outcome.stillUnsafe = bestVerdict.overturns > 0;
            if (!bestVerdict.Safe) outcome.worstMotion = bestVerdict.motion;
            return outcome;
        }

        private static int Order(Probe a, Probe b, Dictionary<Probe, float> violations)
        {
            violations.TryGetValue(a, out float va);
            violations.TryGetValue(b, out float vb);
            int byViolation = vb.CompareTo(va);
            return byViolation != 0 ? byViolation : string.CompareOrdinal(a.name, b.name);
        }

        /// <summary>A stiffer chain sags less, so the gravity that matched the rest pose is fitted again.</summary>
        private IEnumerable<Vrm0SpringParams> GravityVariants(Vrm0SpringParams p, float gravityCap)
        {
            yield return p;
            if (SpringCenterSelection.Context.GravityFitApplies(source, p) &&
                Context.TryFitRestGravity(p, gravityCap, out var fitted))
                yield return fitted;
        }

        /// <summary>Between two safe settings: keep a visible sway, then the smaller selection error.</summary>
        private static bool Preferred(SpringCenterSelection.Candidate a, SpringCenterSelection.Candidate b)
        {
            bool swayA = Sways(a), swayB = Sways(b);
            if (swayA != swayB) return swayA;
            return a.combinedError < b.combinedError - 1e-6f;
        }

        private static bool Sways(SpringCenterSelection.Candidate c)
        {
            if (c.rotationReferenceSwingDegrees < SpringCenterSelection.StoppedReferenceMinDegrees) return true;
            float ratio = c.rotationSwingDegrees / c.rotationReferenceSwingDegrees;
            return ratio >= SpringCenterSelection.StoppedRatioMin && ratio <= SpringCenterSelection.StoppedRatioMax;
        }

        /// <summary>A merged group writes the leader's values for every member. Returns the reason why
        /// this chain may not take them, or null.</summary>
        internal string MergeRejection(Vrm0SpringParams own, Vrm0SpringParams leader)
        {
            const float tolerance = 0.5f;
            var a = Context.Evaluate(own, "own");
            var b = Context.Evaluate(leader, "leader");
            if (b.restDirectionError > a.restDirectionError + tolerance) return "rest";
            if (b.maxLimitExcess > Mathf.Max(0f, a.maxLimitExcess) + tolerance) return "limit";
            if (a.flowSafe && !b.flowSafe) return "flow";
            // Motion by motion: totals would let a better jump pay for a hips turn that now overturns.
            foreach (var probe in Probes(leader.center))
            {
                float before = Violation(Measure(probe, own), Reference(probe), out bool overturnBefore);
                float after = Violation(Measure(probe, leader), Reference(probe), out bool overturnAfter);
                if (overturnAfter && !overturnBefore || after > before + tolerance) return "swing";
            }
            return null;
        }
    }
}
