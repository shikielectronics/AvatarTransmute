using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using AvatarTransmute.ThirdParty.Newtonsoft.Json.Linq;
using UnityEngine;

namespace AvatarTransmute.Vrm.Vrm0Spec
{
    /// <summary>
    /// VRM 0.x secondaryAnimation builder for <see cref="Vrm0SpringConversionMode.Normal"/> and Ultra
    /// (Plans/SPRINGS.md). Offsets are written in pre-normalisation glTF node-local space;
    /// Vrm0BoneNormalizer bakes them afterwards, exactly as for the classic path.
    /// </summary>
    internal static class Vrm0SpecSecondaryAnimation
    {
        internal static List<SpringLocomotionGuard.GuardChainDiagnostic> LastFlowDiagnostics { get; private set; } =
            new List<SpringLocomotionGuard.GuardChainDiagnostic>();
        internal const string JointProperty = "transmuteVrm0Spec";
        internal const string SpringProperty = "transmuteVrm0SpecChain";
        internal const string CageNodePrefix = "__VRM0_Cage_";
        internal const string CenterReferenceNodePrefix = "__VRM0_CenterRef_";
        internal const float CapsuleEta = 0.08f;
        internal const int CapsuleMaxSpheres = 8;
        internal const float PlaneRadius = 5f;
        internal const int SphereBudget = 128;
        internal const float RestColliderClearanceMargin = 0.001f, RestColliderMinRadius = 1e-4f;
        internal const float QaRmse = 0.08f, QaEquilibriumDegrees = 3f, QaLimitDegrees = 5f;
        // The classic path already writes raw values above the UniVRM inspector ranges (stiffness up
        // to ~16), so the spec's ExtendedVRM0 profile matches existing output targets.
        internal const Vrm0SpecProfile Profile = Vrm0SpecProfile.StandardVrm0;

        internal static bool Enabled(VrmExportOptions options) =>
            options != null && options.vrmVersion == VrmSpecVersion.Vrm0;

        internal static bool UltraEnabled(VrmExportOptions options) =>
            Enabled(options) && options.vrm0SpringConversionMode == Vrm0SpringConversionMode.Ultra;

        // ---------- data written by PhysBoneAdapter ----------

        internal static JObject JointData(PhysicsSource source, float fraction, float worldRadius, VrmExportOptions options)
        {
            var limit = source.limitType != PhysBoneLimitType.None ? source.LimitRotationAt(fraction) : Quaternion.identity;
            return new JObject
            {
                ["pull"] = source.Curve("pull", fraction, options),
                ["spring"] = source.Curve("spring", fraction, options),
                ["stiffness"] = source.advanced ? source.Curve("stiffness", fraction, options) : 0f,
                ["gravity"] = source.Curve("gravity", fraction, options),
                ["gravityFalloff"] = source.GravityFalloffAt(fraction),
                ["immobile"] = source.immobileType.HasValue ? source.ImmobileAt(fraction) : 0f,
                ["radius"] = worldRadius,
                ["maxAngleX"] = source.limitType != PhysBoneLimitType.None ? source.LimitAngleXAt(fraction) : 180f,
                ["maxAngleZ"] = source.limitType != PhysBoneLimitType.None ? source.LimitAngleZAt(fraction) : 180f,
                // Unity-space quaternion; converted to glTF space when read.
                ["limitRotation"] = new JArray(limit.x, limit.y, limit.z, limit.w),
                // Unity-space PhysBone limitRotation Euler angles (Ultra capture rig).
                ["limitEuler"] = LimitEuler(source, fraction)
            };
        }

        private static JArray LimitEuler(PhysicsSource source, float fraction)
        {
            if (!source.IsVrc || source.data == null) return new JArray(0f, 0f, 0f);
            var value = source.data.FindProperty("limitRotation")?.vector3Value ?? Vector3.zero;
            float Axis(float v, string curve)
            {
                var c = source.data.FindProperty(curve)?.animationCurveValue;
                return v * (c != null && c.length > 0 ? c.Evaluate(fraction) : 1f);
            }
            return new JArray(Axis(value.x, "limitRotationXCurve"), Axis(value.y, "limitRotationYCurve"), Axis(value.z, "limitRotationZCurve"));
        }

        internal static JObject SpringData(PhysicsSource source) => new JObject
        {
            ["version11"] = source.version11,
            ["advanced"] = source.advanced,
            ["immobileWorld"] = source.immobileType.HasValue && source.immobileType.Value.ToString() == "World",
            ["immobileType"] = source.immobileType.HasValue ? source.immobileType.Value.ToString() : "AllMotion",
            ["limitType"] = source.limitType.ToString()
        };

        // ---------- builder ----------

        private sealed class ChainFit
        {
            public JObject group;
            public int root;
            public int springIndex;
            public SimChain chain;
            public SpecChainSource source;
            public Vrm0SpecSolution solution;
            public List<int> colliderGroups = new List<int>();
            public int center = -1;
            public string comment;
            public bool hasSpec;
            public int parentNode;
            public JArray data;
            public int start;
            public int[] explicitJoints;
            public JObject spring;
            public Vrm0LimitCage cage;
            /// <summary>Theory v6.0: the cage-free solution, used when the cage is dropped for the budget.</summary>
            public Vrm0SpecSolution cageFree;
            public Vrm0SpecConverter.ReferenceProvider reference;
            public List<SimSphere> simColliders = new List<SimSphere>();
            /// <summary>The same spheres; those under the hips turn with the hips.</summary>
            public List<SimSphere> hipsColliders = new List<SimSphere>();
            public SpringFinalGuard finalGuard;
            public SpringLocomotionGuard.GuardChainDiagnostic diagnostic;
            public bool mergeBlocked;
            public bool terminalTipVisible;
            public int colliderSpheresShrunk, colliderSpheresRemoved;
            public float restOriginalPenetration, restOutputPenetration;
            public float bodyRestOutputPenetration, virtualLimitRestOutputPenetration;
            public int virtualLimitSpheresAdjusted, virtualLimitSpheresRemoved;
            public float virtualLimitMaxLoosenDegrees;
            public readonly List<SimSphere> virtualLimitColliders = new List<SimSphere>();
            public readonly List<SpringLocomotionGuard.GuardColliderAdjustment> colliderAdjustments =
                new List<SpringLocomotionGuard.GuardColliderAdjustment>();
        }

        /// <summary>Steps 1–2 without fitting: one entry per surviving chain.</summary>
        private static List<ChainFit> CollectChains(JArray nodes, JObject spring1, VrmExportOptions options,
            AvatarReport report, out int sourceCount, out SpringRestPose pose)
        {
            pose = new SpringRestPose(nodes);
            var poseLocal = pose;
            Vector3 P(int node) => poseLocal.Matrix(node).MultiplyPoint3x4(Vector3.zero);
            var springs = spring1["springs"] as JArray ?? new JArray();

            // 1. one pre-topology group per spring
            var preGroups = new JArray();
            for (int s = 0; s < springs.Count; s++)
            {
                var spring = springs[s] as JObject;
                var joints = spring?["joints"] as JArray;
                if (joints == null || joints.Count < 2) continue;
                preGroups.Add(new JObject
                {
                    ["comment"] = (string)spring["name"] ?? "Spring",
                    ["bones"] = new JArray((int)joints[0]["node"]),
                    ["transmuteJointCount"] = joints.Count,
                    ["transmuteInfluence"] = (double?)spring["transmuteInfluence"] ?? 0d,
                    ["transmuteExplicitJoints"] = new JArray(joints.Cast<JObject>().Select(j => (int)j["node"])),
                    ["transmuteJointData"] = joints.DeepClone(),
                    ["transmuteSpringIndex"] = s
                });
            }
            sourceCount = preGroups.Count;
            var topology = Vrm0SpringTopologyConverter.Apply(preGroups, nodes, report, options.vrm0PreserveNestedRootMotion);
            if (options.importedSpringTracking != null) options.importedSpringTracking.vrm0Topology = topology;

            // 2. chain geometry and PhysBone source of every surviving chain
            var fits = new List<ChainFit>();
            foreach (JObject group in preGroups)
            {
                int root = (int)group["bones"][0];
                int springIndex = (int)group["transmuteSpringIndex"];
                var spring = (JObject)springs[springIndex];
                var explicitJoints = ((JArray)group["transmuteExplicitJoints"]).Values<int>().ToArray();
                var data = (JArray)group["transmuteJointData"];
                int start = Array.IndexOf(explicitJoints, root);
                if (start < 0 || explicitJoints.Length - start < 2) continue;
                var points = new List<Vector3>();
                for (int i = start; i < explicitJoints.Length; i++) points.Add(P(explicitJoints[i]));
                int parentNode = pose.Parent(root);
                var chain = SimChain.FromPoints(parentNode >= 0 ? P(parentNode) : points[0], points);
                var source = ReadSource(spring, data, start, explicitJoints, pose, out bool hasSpec);
                if (!hasSpec) source = FallbackSource(data, start, chain.Count);
                fits.Add(new ChainFit
                {
                    group = group, root = root, springIndex = springIndex, chain = chain, source = source,
                    comment = (string)group["comment"], hasSpec = hasSpec, parentNode = parentNode,
                    data = data, start = start, explicitJoints = explicitJoints, spring = spring,
                    terminalTipVisible = (bool?)spring["transmuteTerminalTipVisible"] ?? false
                });
            }
            return fits;
        }

        /// <summary>Capture rig of one chain for Ultra mode (null when the chain has no PhysBone data).</summary>
        private static LiveRigSpec RigSpec(ChainFit fit, SpringRestPose pose) =>
            fit.hasSpec ? RigSpec(fit.spring, fit.data, fit.start, fit.explicitJoints, fit.chain, fit.parentNode, pose) : null;

        /// <summary>Capture rig of one chain (shared by the VRM 0.x and VRM 1.0 builders).</summary>
        internal static LiveRigSpec RigSpec(JObject spring, JArray data, int start, int[] explicitJoints,
            SimChain chain, int parentNode, SpringRestPose pose)
        {
            var chainData = spring[SpringProperty] as JObject;
            if (chainData == null) return null;
            int count = explicitJoints.Length - start; // n joints + tip
            var rig = new LiveRigSpec
            {
                chain = chain,
                parentRestRotation = parentNode >= 0 ? pose.Rotation(parentNode) : Quaternion.identity,
                restRotations = new Quaternion[count],
                values = new LiveJointValues[count],
                version = (bool?)chainData?["version11"] ?? true ? "Version_1_1" : "Version_1_0",
                integration = (bool?)chainData?["advanced"] ?? false ? "Advanced" : "Simplified",
                immobileType = (string)chainData?["immobileType"] ?? ((bool?)chainData?["immobileWorld"] ?? false ? "World" : "AllMotion"),
                limitType = (string)chainData?["limitType"] ?? "None"
            };
            for (int i = 0; i < count; i++)
            {
                int index = start + i;
                rig.restRotations[i] = pose.Rotation(explicitJoints[index]);
                var jd = (data[Math.Min(index, data.Count - 1)]?[JointProperty] as JObject) ??
                         (data[Math.Max(0, Math.Min(index, data.Count - 1) - 1)]?[JointProperty] as JObject);
                if (jd == null) return null;
                var euler = jd["limitEuler"] as JArray;
                rig.values[i] = new LiveJointValues
                {
                    pull = (float?)jd["pull"] ?? 0.2f,
                    spring = (float?)jd["spring"] ?? 0.2f,
                    stiffness = (float?)jd["stiffness"] ?? 0f,
                    gravity = (float?)jd["gravity"] ?? 0f,
                    gravityFalloff = (float?)jd["gravityFalloff"] ?? 0f,
                    immobile = (float?)jd["immobile"] ?? 0f,
                    maxAngleX = (float?)jd["maxAngleX"] ?? 180f,
                    maxAngleZ = (float?)jd["maxAngleZ"] ?? 180f,
                    limitEuler = euler != null && euler.Count == 3 ? new Vector3((float)euler[0], (float)euler[1], (float)euler[2]) : Vector3.zero
                };
            }
            return rig;
        }

        /// <summary>
        /// Ultra mode: the real-PhysBone captures that the build will ask for and the cache does not
        /// hold yet. <paramref name="nodes"/> must be the final VRM 0.x node list (facing wrapper included).
        /// </summary>
        internal static PhysBoneLiveCaptureRequest PlanLiveCapture(JArray nodes, JObject spring1, VrmExportOptions options)
        {
            var request = new PhysBoneLiveCaptureRequest();
            if (spring1 == null || !UltraEnabled(options)) return request;
            string sdk = PhysBoneLiveCapture.SdkFingerprint();
            var fits = CollectChains(nodes, spring1, options, null, out _, out var pose);
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var fit in fits)
            {
                var rig = RigSpec(fit, pose);
                if (rig == null) continue;
                var motions = Vrm0SpecConverter.ReferenceMotions(fit.chain, fit.source);
                if (Vrm0LimitCageBuilder.Applies(fit.source)) motions.AddRange(Vrm0LimitCageBuilder.LargeTranslationMotions(fit.chain));
                foreach (var pair in motions)
                {
                    string key = PhysBoneLiveCapture.Key(rig, pair.Key, pair.Value, sdk);
                    if (!keys.Add(key) || PhysBoneLiveCache.TryGet(key, out _)) continue;
                    request.Jobs.Add(new LiveCaptureJob { key = key, kind = pair.Key, rig = rig, motion = pair.Value });
                }
            }
            return request;
        }

        internal static JObject Build(GlbBuilder glb, JObject spring1, VrmExportOptions options, AvatarReport report)
        {
            LastFlowDiagnostics = new List<SpringLocomotionGuard.GuardChainDiagnostic>();
            var result = new JObject { ["boneGroups"] = new JArray(), ["colliderGroups"] = new JArray() };
            if (spring1 == null) return result;
            var v1Colliders = spring1["colliders"] as JArray ?? new JArray();
            var v1Groups = spring1["colliderGroups"] as JArray ?? new JArray();
            var springs = spring1["springs"] as JArray ?? new JArray();
            var fits = CollectChains(glb.Nodes, spring1, options, report, out int sourceCount, out var pose);
            int posedNodes = glb.Nodes.Count;
            bool ultra = UltraEnabled(options);
            string sdk = ultra ? PhysBoneLiveCapture.SdkFingerprint() : null;
            int fallbackCount = 0, liveChains = 0, liveMissing = 0;
            foreach (var fit in fits)
            {
                if (!fit.hasSpec)
                {
                    fallbackCount++;
                    fit.solution = FallbackSolution(fit.data, fit.start);
                }
                else
                {
                    var chain = fit.chain;
                    var source = fit.source;
                    var solverCache = new Dictionary<string, SimTrajectory>(StringComparer.Ordinal);
                    Vrm0SpecConverter.ReferenceProvider reference = (kind, motion) =>
                    {
                        if (solverCache.TryGetValue(kind, out var cached)) return cached;
                        var trajectory = PhysBoneReferenceSolver.Run(chain, source, motion);
                        solverCache[kind] = trajectory;
                        return trajectory;
                    };
                    if (ultra)
                    {
                        var rig = RigSpec(fit, pose);
                        int hits = 0, misses = 0;
                        var liveReference = reference;
                        reference = (kind, motion) =>
                        {
                            if (rig != null && PhysBoneLiveCache.TryGet(PhysBoneLiveCapture.Key(rig, kind, motion, sdk), out var captured) &&
                                captured.Frames == motion.FrameCount && captured.Joints == chain.Count)
                            { hits++; return captured; }
                            misses++;
                            return liveReference(kind, motion);
                        };
                        fit.reference = reference;
                        fit.solution = Vrm0LimitCageBuilder.SolveChain(fit.chain, fit.source, Profile, reference,
                            options.springLocomotionSafeCenter, StiffnessScale(options), out fit.cage, out fit.cageFree);
                        if (misses == 0 && hits > 0) liveChains++; else liveMissing++;
                    }
                    else
                    {
                        fit.reference = reference;
                        fit.solution = Vrm0LimitCageBuilder.SolveChain(fit.chain, fit.source, Profile, reference,
                            options.springLocomotionSafeCenter, StiffnessScale(options), out fit.cage, out fit.cageFree);
                    }
                }
            }
            // 3. colliders (spec 4.1), keyed by node and by the exact set of chains using them
            var v0Groups = (JArray)result["colliderGroups"];
            var groupByKey = new Dictionary<string, int>();
            var groupSimSpheres = new List<List<SimSphere>>();
            int sphereCount = 0;
            int restColliderShrunkTotal = 0, restColliderRemovedTotal = 0, restColliderClearedCount = 0;
            for (int c = 0; c < v1Colliders.Count; c++)
            {
                var users = new List<ChainFit>();
                foreach (var fit in fits)
                    foreach (int g in ((JArray)springs[fit.springIndex]["colliderGroups"] ?? new JArray()).Values<int>())
                        if (g >= 0 && g < v1Groups.Count && ((JArray)v1Groups[g]["colliders"] ?? new JArray()).Values<int>().Contains(c))
                        { users.Add(fit); break; }
                if (users.Count == 0) continue;
                var collider = (JObject)v1Colliders[c];
                int node = (int)collider["node"];
                var spheres = ColliderSpheres(collider, node, users, pose, report);
                if (spheres.Count == 0) continue;
                var restUsers = new List<Vrm0SpecColliderRest.UserRest>();
                for (int ui = 0; ui < users.Count; ui++)
                {
                    var u = users[ui];
                    restUsers.Add(new Vrm0SpecColliderRest.UserRest
                    {
                        index = ui, chain = u.chain, source = u.source, explicitJoints = u.explicitJoints,
                        terminalTipVisible = u.terminalTipVisible,
                        parameters = u.solution != null ? u.solution.parameters : default(Vrm0SpringParams),
                        comment = u.comment
                    });
                }
                var sphereCenters = spheres.Select(s => s.worldCenter).ToList();
                var sphereRadii = spheres.Select(s => s.worldRadius).ToList();
                var outputs = Vrm0SpecColliderRest.Apply(glb.Nodes, pose, node, collider,
                    sphereCenters, sphereRadii, restUsers, out var restResults);
                int shrunkSpheres = 0, removedSpheres = 0;
                foreach (var restResult in restResults)
                {
                    var fit = users[restResult.index];
                    var parameters = restUsers[restResult.index].parameters;
                    if (fit.solution != null) fit.solution.parameters = parameters;
                    fit.colliderSpheresShrunk += restResult.shrunk;
                    fit.colliderSpheresRemoved += restResult.removed;
                    shrunkSpheres += restResult.shrunk;
                    removedSpheres += restResult.removed;
                    fit.restOriginalPenetration = Mathf.Max(fit.restOriginalPenetration, restResult.originalPenetration);
                    fit.restOutputPenetration = Mathf.Max(fit.restOutputPenetration, restResult.outputPenetration);
                    foreach (var adj in restResult.adjustments)
                        fit.colliderAdjustments.Add(new SpringLocomotionGuard.GuardColliderAdjustment
                        {
                            node = node, sphereIndex = adj.sphereIndex, chain = fit.comment,
                            originalRadius = adj.originalRadius, newRadius = adj.newRadius,
                            removed = adj.removed, reason = adj.reason,
                            originalHitRadius = adj.originalHitRadius, newHitRadius = adj.newHitRadius
                        });
                }
                if (shrunkSpheres > 0 || removedSpheres > 0)
                {
                    restColliderShrunkTotal += shrunkSpheres;
                    restColliderRemovedTotal += removedSpheres;
                    restColliderClearedCount++;
                }
                var groupsByKept = new Dictionary<string, List<Vrm0SpecColliderRest.UserResult>>();
                foreach (var restResult in restResults)
                {
                    if (restResult.kept.Count == 0) continue;
                    string signature = string.Join(",", restResult.kept);
                    if (!groupsByKept.TryGetValue(signature, out var list))
                        groupsByKept[signature] = list = new List<Vrm0SpecColliderRest.UserResult>();
                    list.Add(restResult);
                }
                float nodeScale = Mathf.Max(1e-6f, SpringRestPose.BasisScale(pose.Matrix(node)));
                foreach (var pair in groupsByKept)
                {
                    var groupResults = pair.Value;
                    var groupUsers = groupResults.Select(r => users[r.index]).ToList();
                    string key = node.ToString(CultureInfo.InvariantCulture) + "|" + pair.Key + "|" +
                                 string.Join(",", groupUsers.Select(u => u.root).OrderBy(x => x));
                    if (!groupByKey.TryGetValue(key, out int index))
                    {
                        index = v0Groups.Count;
                        groupByKey[key] = index;
                        v0Groups.Add(new JObject { ["node"] = node, ["colliders"] = new JArray() });
                        groupSimSpheres.Add(new List<SimSphere>());
                        foreach (var u in groupUsers) u.colliderGroups.Add(index);
                    }
                    foreach (int si in groupResults[0].kept)
                    {
                        if (!outputs[si].exists) continue;
                        float radius = outputs[si].radius;
                        if (radius <= RestColliderMinRadius) continue;
                        var json = (JObject)spheres[si].json.DeepClone();
                        json["radius"] = radius / nodeScale;
                        ((JArray)v0Groups[index]["colliders"]).Add(json);
                        groupSimSpheres[index].Add(new SimSphere(SimFrame.AvatarRoot, spheres[si].worldCenter, radius));
                        sphereCount++;
                    }
                }
            }

            if (restColliderClearedCount > 0)
                report?.Add(Severity.Info, "VRM0_REST_COLLIDER_CLEARED", "",
                    string.Format(CultureInfo.InvariantCulture,
                        "静止時に鎖を押すコライダー球を縮小 {0} / 除去 {1} しました（{2} 個のコライダーを調整）。",
                        restColliderShrunkTotal, restColliderRemovedTotal, restColliderClearedCount));
            foreach (var fit in fits) fit.bodyRestOutputPenetration = fit.restOutputPenetration;
            // 4a. Limit Cage (theory v6.0): tip-tangent giant spheres on a private node under the parent
            // Largest benefit first within the collider budget; a cage that has to go gives its spheres
            // back, so the budget is only spent on cages that are written.
            int budget = Vrm0LimitCageBuilder.Budget(options), cageSpheres = 0, cageSkipped = 0;
            int cageChains = 0, cageRestRemovedCount = 0;
            foreach (var fit in fits.Where(f => f.cage != null && !f.cage.required).ToList())
            {
                report?.Add(Severity.Info, "VRM0_LIMIT_CAGE_NOT_NEEDED", fit.comment, string.Format(CultureInfo.InvariantCulture,
                    "角度制限ケージは付けませんでした: ケージなしでも大振幅並進の振れが全方位で PhysBone の 1.15 倍以内です（最大振れ角 PhysBone {0:0.#}° / VRM {1:0.#}°、静止時の制限軸からの傾き {2:0.#}°）。",
                    fit.cage.saturationReference, fit.cage.saturationNoCage, fit.cage.restOffset));
                fit.cage = null;
            }
            foreach (var fit in fits.Where(f => f.cage != null).OrderByDescending(f => f.cage.Benefit).ToList())
            {
                int parentNode = pose.Parent(fit.root);
                if (parentNode < 0 || cageSpheres + fit.cage.centers.Count > budget)
                {
                    DropCage(fit);
                    cageSkipped++;
                    continue;
                }
                var m = pose.Matrix(parentNode);
                float scale = Mathf.Max(1e-6f, SpringRestPose.BasisScale(m));
                var inverse = m.inverse;
                var cage = fit.cage;
                var cageSim = cage.SimSpheres();
                if (RestOutputPenetration(fit, cageSim, glb.Nodes) > 0.001f)
                {
                    float hit = fit.solution != null ? fit.solution.parameters.hitRadius : 0f;
                    var points = new List<Vector3>();
                    RestOutputPoints(fit, glb.Nodes, points);
                    float allowed = cage.radius;
                    foreach (var c in cage.centers)
                        foreach (var point in points)
                            allowed = Mathf.Min(allowed, Vector3.Distance(point, c) - hit - 0.001f);
                    if (allowed <= RestColliderMinRadius)
                    {
                        DropCage(fit);
                        cageRestRemovedCount++;
                        continue;
                    }
                    if (allowed < cage.radius - 1e-4f)
                    {
                        float original = cage.radius;
                        cage.radius = allowed;
                        fit.solution = Vrm0LimitCageBuilder.RefitChanged(fit.chain, fit.source, Profile, fit.reference,
                            options.springLocomotionSafeCenter, StiffnessScale(options), cage, fit.solution.parameters);
                        cageSim = cage.SimSpheres();
                        for (int ci = 0; ci < cageSim.Count; ci++)
                            fit.colliderAdjustments.Add(new SpringLocomotionGuard.GuardColliderAdjustment
                            {
                                node = parentNode, sphereIndex = ci, chain = fit.comment,
                                originalRadius = original, newRadius = allowed, removed = false, reason = "cage",
                                originalHitRadius = hit, newHitRadius = hit
                            });
                    }
                }
                var spheres = new JArray(cage.centers.Select(c => Sphere(inverse.MultiplyPoint3x4(c), cage.radius / scale)));
                // theory v6.0 2.1 property 4: one private identity node per cage, one collider group per node
                int cageNode = glb.Nodes.Count;
                glb.Nodes.Add(new JObject { ["name"] = CageNodePrefix + fit.comment });
                var parentJson = (JObject)glb.Nodes[parentNode];
                if (!(parentJson["children"] is JArray children)) parentJson["children"] = children = new JArray();
                children.Add(cageNode);
                fit.colliderGroups.Add(v0Groups.Count);
                v0Groups.Add(new JObject { ["node"] = cageNode, ["colliders"] = spheres });
                groupSimSpheres.Add(cage.SimSpheres());
                sphereCount += spheres.Count;
                cageSpheres += spheres.Count;
                cageChains++;
                report?.Add(Severity.Info, "VRM0_LIMIT_CAGE", fit.comment, string.Format(CultureInfo.InvariantCulture,
                    "角度制限を方位別の巨大球ケージ（{0} 球、半径 {1:0.##} m、このチェーン専用ノード）で再現し、ケージ込みで揺れを同定しました: 方位ごとの開き角 {2}°、大振幅並進の最大振れ角 PhysBone {3:0.#}° / ケージなし {4:0.#}° → ケージあり {5:0.#}°、静止時の制限軸からの傾き {6:0.#}°。",
                    spheres.Count, cage.radius, string.Join("/", cage.thetaStar.Select(t => t.ToString("0.#", CultureInfo.InvariantCulture))),
                    cage.saturationReference, cage.saturationNoCage, cage.saturationCaged, cage.restOffset));
            }
            if (cageRestRemovedCount > 0)
                report?.Add(Severity.Warning, "VRM0_LIMIT_CAGE_REST_REMOVED", "",
                    string.Format(CultureInfo.InvariantCulture,
                        "静止時に鎖へめり込む角度制限ケージを {0} チェーン分外しました。", cageRestRemovedCount));
            if (cageChains + cageSkipped > 0)
                report?.Add(cageSkipped > 0 ? Severity.Warning : Severity.Info, "VRM0_LIMIT_CAGE_SUMMARY", "",
                    $"角度制限ケージ: {cageChains} チェーン（球 {cageSpheres} 個、上限 {budget} 個）" +
                    (cageSkipped > 0 ? $"。上限を超えた {cageSkipped} チェーンはケージなしで書き出しました（大きく動かしたとき PhysBone より大きく揺れます）。" : "。"));

            // 4b. virtual limit spheres (spec 4.2-A) for chains without a cage, one private group per chain
            int virtualLimitRemovedTotal = 0, virtualLimitUnavailableCount = 0;
            foreach (var fit in fits)
            {
                if (fit.cage != null) continue;
                int parentNode = pose.Parent(fit.root);
                if (parentNode < 0) continue;
                int beforeAdjust = fit.colliderAdjustments.Count;
                var spheres = VirtualLimitSpheres(fit, pose, glb.Nodes);
                virtualLimitRemovedTotal += fit.virtualLimitSpheresRemoved;
                if (spheres == null || spheres.Count == 0)
                {
                    virtualLimitUnavailableCount++;
                    continue;
                }
                fit.colliderGroups.Add(v0Groups.Count);
                v0Groups.Add(new JObject { ["node"] = parentNode, ["colliders"] = new JArray(spheres.Select(x => x.json)) });
                var simList = new List<SimSphere>();
                foreach (var sphere in spheres)
                {
                    var sim = new SimSphere(SimFrame.Parent, sphere.worldCenter, sphere.worldRadius);
                    simList.Add(sim);
                    fit.virtualLimitColliders.Add(sim);
                }
                groupSimSpheres.Add(simList);
                sphereCount += spheres.Count;
                report?.Add(Severity.Info, "VRM0_SPEC_VIRTUAL_LIMIT", fit.comment, string.Format(CultureInfo.InvariantCulture,
                    "角度制限の片側ストッパーとして専用の仮想Sphere {0}個を親ボーンに追加しました（このチェーン専用; 静止時クリア調整 {1} 個、最大緩和 {2:0.#}°）。",
                    spheres.Count, fit.colliderAdjustments.Count - beforeAdjust, fit.virtualLimitMaxLoosenDegrees));
            }
            if (virtualLimitRemovedTotal > 0)
                report?.Add(Severity.Warning, "VRM0_VIRTUAL_LIMIT_REMOVED", "",
                    string.Format(CultureInfo.InvariantCulture,
                        "静止時に全節から1mm以上離せず、角度制限の補助コライダーを {0} 個置きませんでした（角度制限が元より緩くなります）。",
                        virtualLimitRemovedTotal));
            if (virtualLimitUnavailableCount > 0)
                report?.Add(Severity.Warning, "VRM0_VIRTUAL_LIMIT_UNAVAILABLE", "",
                    string.Format(CultureInfo.InvariantCulture,
                        "角度制限の補助コライダーを配置できない鎖が {0} 本ありました。", virtualLimitUnavailableCount));
            if (sphereCount > SphereBudget)
                report?.Add(Severity.Warning, "VRM0_SPEC_COLLIDER_BUDGET", "",
                    $"コライダー球の総数が {sphereCount} 個です（目安 {SphereBudget} 個以下）。重い環境ではSpring処理負荷が増えます。");

            int hipsNode = HipsNode(glb);
            foreach (var fit in fits)
            {
                fit.colliderGroups.Sort();
                fit.simColliders.Clear();
                foreach (int g in fit.colliderGroups)
                {
                    if (g < 0 || g >= groupSimSpheres.Count) continue;
                    fit.simColliders.AddRange(groupSimSpheres[g]);
                    // cage nodes are added after the pose was read and are Parent spheres already
                    int colliderNode = (int)v0Groups[g]["node"];
                    bool turns = hipsNode >= 0 && colliderNode < posedNodes && pose.IsAncestor(hipsNode, colliderNode);
                    foreach (var sphere in groupSimSpheres[g])
                        fit.hipsColliders.Add(turns ? new SimSphere(SimFrame.Parent, sphere.restCenter, sphere.radius) : sphere);
                }
                fit.virtualLimitRestOutputPenetration = RestOutputPenetration(fit, fit.virtualLimitColliders, glb.Nodes);
                fit.restOutputPenetration = RestOutputPenetration(fit, fit.simColliders, glb.Nodes);
            }

            bool clusterOutput = options.targetPlatform == TargetPlatform.Cluster;
            int flowSwitched = 0;
            int centerReferenceNode = -1;
            var centerReferenceChains = new List<string>();
            var fixedCenterChains = new List<string>();
            var diagnostics = new List<SpringLocomotionGuard.GuardChainDiagnostic>();
            foreach (var fit in fits)
            {
                var centerBefore = fit.solution != null ? fit.solution.parameters.center : SimFrame.World;
                var diag = new SpringLocomotionGuard.GuardChainDiagnostic
                {
                    chain = fit.comment, rootNode = fit.root,
                    rootName = fit.root >= 0 && fit.root < glb.Nodes.Count ? (string)glb.Nodes[fit.root]["name"] : null,
                    colliderCount = fit.simColliders.Count,
                    centerBefore = centerBefore, centerAfter = centerBefore,
                    selectedCandidate = "unchanged",
                    colliderSpheresShrunk = fit.colliderSpheresShrunk,
                    colliderSpheresRemoved = fit.colliderSpheresRemoved,
                    restOriginalPenetration = fit.restOriginalPenetration,
                    restOutputPenetration = fit.restOutputPenetration,
                    restVirtualLimitPenetration = fit.virtualLimitRestOutputPenetration,
                    virtualLimitSpheresAdjusted = fit.virtualLimitSpheresAdjusted,
                    virtualLimitSpheresRemoved = fit.virtualLimitSpheresRemoved,
                    virtualLimitMaxLoosenDegrees = fit.virtualLimitMaxLoosenDegrees
                };
                diag.colliderAdjustments.AddRange(fit.colliderAdjustments);
                diag.simColliders.AddRange(fit.simColliders);
                fit.diagnostic = diag;
                diagnostics.Add(diag);
            }
            foreach (var fit in fits)
            {
                if (fit.solution == null) continue;
                var p = fit.solution.parameters;
                if (p.center == SimFrame.World)
                {
                    if (!fit.hasSpec)
                    {
                        bool switched = SpringLocomotionGuard.GuardWorldCenterFlow(fit.chain, fit.source, ref p, fit.simColliders, clusterOutput,
                            out bool stillUnsafe, out string detail, out var before, out var after);
                        fit.solution.parameters = p;
                        fit.diagnostic.switched = switched;
                        fit.diagnostic.before = before;
                        fit.diagnostic.after = after;
                        fit.diagnostic.centerAfter = switched ? p.center : SimFrame.World;
                        fit.diagnostic.stillUnsafe = stillUnsafe;
                        fit.diagnostic.selectedCandidate = switched ? "legacyCenterOnly" : (before != null && !before.Unsafe ? "worldUnchanged" : "legacyClusterCenterOnly");
                        if (switched) flowSwitched++;
                        if (stillUnsafe)
                            report?.Add(Severity.Warning, "VRM0_LOCOMOTION_UNSTABLE", fit.comment, detail);
                        continue;
                    }
                    bool allMotionSelection = !fit.source.immobileWorld &&
                        SpringCenterSelection.AllMotionSelectionApplies(fit.source, SpringLocomotionGuard.WeightedImmobile(fit.chain, fit.source));
                    var selection = allMotionSelection
                        ? SpringCenterSelection.SelectAllMotion(fit.chain, fit.source, p, fit.solution.analytic,
                            Profile, fit.solution.effectiveLength, fit.solution.againstGravity, fit.simColliders, clusterOutput, fit.solution.fits)
                        : SpringCenterSelection.SelectWorldFlow(fit.chain, fit.source, p, fit.solution.analytic,
                            Profile, fit.solution.effectiveLength, fit.solution.againstGravity, fit.simColliders, clusterOutput,
                            fit.solution.fits);
                    fit.solution.parameters = selection.parameters;
                    fit.diagnostic.switched = selection.changedCenter;
                    fit.diagnostic.before = selection.before;
                    fit.diagnostic.after = selection.after;
                    fit.diagnostic.centerAfter = selection.parameters.center;
                    fit.diagnostic.stillUnsafe = selection.stillUnsafe;
                    ApplySelectionDiagnostic(fit.diagnostic, selection);
                    if (selection.changedCenter) flowSwitched++;
                    if (selection.stillUnsafe)
                        report?.Add(Severity.Warning, "VRM0_LOCOMOTION_UNSTABLE", fit.comment,
                            SpringLocomotionGuard.UnstableDetail(selection.after));
                }
                else if (fit.hasSpec)
                {
                    float immobile = SpringLocomotionGuard.WeightedImmobile(fit.chain, fit.source);
                    SpringCenterSelection.Result selection;
                    if (!fit.source.immobileWorld && SpringCenterSelection.AllMotionSelectionApplies(fit.source, immobile))
                        selection = SpringCenterSelection.SelectAllMotion(fit.chain, fit.source, p, fit.solution.analytic,
                            Profile, fit.solution.effectiveLength, fit.solution.againstGravity, fit.simColliders, clusterOutput, fit.solution.fits);
                    else
                        selection = SpringCenterSelection.SelectGravityOnly(fit.chain, fit.source, p, fit.solution.analytic,
                            Profile, fit.solution.effectiveLength, fit.solution.againstGravity, fit.simColliders, null, "unchanged");
                    fit.solution.parameters = selection.parameters;
                    fit.diagnostic.switched = selection.changedCenter;
                    fit.diagnostic.before = selection.before;
                    fit.diagnostic.after = selection.after;
                    fit.diagnostic.centerAfter = selection.parameters.center;
                    fit.diagnostic.stillUnsafe = selection.stillUnsafe;
                    ApplySelectionDiagnostic(fit.diagnostic, selection);
                    if (selection.changedCenter) flowSwitched++;
                    if (selection.stillUnsafe)
                        report?.Add(Severity.Warning, "VRM0_LOCOMOTION_UNSTABLE", fit.comment,
                            SpringLocomotionGuard.UnstableDetail(selection.after));
                }
            }
            foreach (var fit in fits)
            {
                if (fit.solution == null || !fit.hasSpec) continue;
                bool followsHips = hipsNode >= 0 && pose.IsAncestor(hipsNode, fit.root) && fit.root != hipsNode;
                fit.finalGuard = new SpringFinalGuard(fit.chain, fit.source, fit.simColliders,
                    followsHips ? pose.Matrix(hipsNode).MultiplyPoint3x4(Vector3.zero) : (Vector3?)null, fit.hipsColliders);
            }
            // Every chain is independent; the results are written back in order below.
            var finals = new SpringFinalGuard.Outcome[fits.Count];
            System.Threading.Tasks.Parallel.For(0, fits.Count, i =>
            {
                var fit = fits[i];
                if (fit.finalGuard != null)
                    finals[i] = fit.finalGuard.Apply(fit.solution.parameters, Profile, fit.solution.effectiveLength,
                        fit.solution.againstGravity);
            });
            for (int i = 0; i < finals.Length; i++)
            {
                var fit = fits[i];
                var final = finals[i];
                if (final == null) continue;
                fit.diagnostic.finalViolationBefore = final.violationBefore;
                fit.diagnostic.finalViolationAfter = final.violationAfter;
                fit.diagnostic.finalWorstMotion = final.worstMotion;
                if (final.changed)
                {
                    bool switched = final.parameters.center != fit.solution.parameters.center;
                    fit.solution.parameters = final.parameters;
                    fit.diagnostic.finalGuardChanged = true;
                    fit.diagnostic.switched |= switched;
                    fit.diagnostic.centerAfter = final.parameters.center;
                    fit.diagnostic.selectedRotationError = final.candidate.rotationError;
                    fit.diagnostic.selectedFlowError = final.candidate.flowError;
                    fit.diagnostic.selectedCombinedError = final.candidate.combinedError;
                    fit.diagnostic.selectedRotationSwing = final.candidate.rotationSwingDegrees;
                    fit.diagnostic.selectedRotationReferenceSwing = final.candidate.rotationReferenceSwingDegrees;
                    fit.diagnostic.selectedRejection = final.candidate.rejection;
                    fit.diagnostic.candidates.Add(SpringCenterSelection.ToDiagnostic(final.candidate));
                    if (switched) flowSwitched++;
                }
                if (final.stillUnsafe)
                {
                    fit.diagnostic.stillUnsafe = true;
                    report?.Add(Severity.Warning, "VRM0_LOCOMOTION_UNSTABLE", fit.comment, string.Format(CultureInfo.InvariantCulture,
                        "元の揺れ物は 90° を超えない動き（{0}）で、変換後だけが 90° を超えて振れます（許容との差 {1:0.#}°）。",
                        final.worstMotion, final.violationAfter));
                }
            }
            int restPriorityCount = 0;
            foreach (var fit in fits)
            {
                if (fit.solution == null || !fit.hasSpec || fit.source == null || fit.chain == null) continue;
                var breakdown = SpringCenterSelection.MeasureRestBreakdown(fit.chain, fit.source, fit.simColliders,
                    fit.solution.parameters);
                var diag = fit.diagnostic;
                diag.selectedRestOffset = breakdown.finalOffset;
                diag.selectedRestReference = breakdown.referenceOffset;
                diag.selectedRestDirectionError = breakdown.finalDirection;
                diag.selectedRestDirectionRms = breakdown.finalDirectionRms;
                diag.selectedRestGravityZeroOffset = breakdown.gravityZeroOffset;
                diag.selectedRestGravityZeroDirection = breakdown.gravityZeroDirection;
                diag.selectedRestNoColliderOffset = breakdown.noColliderOffset;
                diag.selectedRestNoColliderDirection = breakdown.noColliderDirection;
                diag.selectedRestOtherDirection = breakdown.otherDirection;
                diag.restCauseGravity = breakdown.causeGravity;
                diag.restCauseCollider = breakdown.causeCollider;
                diag.restCauseOther = breakdown.causeOther;
                diag.restCause = breakdown.cause;
                if (breakdown.cause == "collider" && fit.virtualLimitRestOutputPenetration > 0.001f &&
                    fit.virtualLimitRestOutputPenetration >= fit.bodyRestOutputPenetration - 1e-4f)
                    diag.restCause = "virtualLimit";
                diag.restOutputPenetration = fit.restOutputPenetration;
                diag.restVirtualLimitPenetration = fit.virtualLimitRestOutputPenetration;
                if (diag.restConflict) restPriorityCount++;
            }
            if (restPriorityCount > 0)
                report?.Add(Severity.Info, "VRM0_STATIC_REST_PRIORITY", "",
                    string.Format(CultureInfo.InvariantCulture,
                        "静止姿勢を優先して重力を調整しました（{0} 本の鎖で回転・移動の点数が 0.5° を超えて悪化）。",
                        restPriorityCount));
            if (flowSwitched > 0)
                report?.Add(Severity.Info, "VRM0_WORLD_CENTER_SWITCHED", "",
                    "移動時に崩れるのを防ぐため、移動だけで起きる揺れを抑えました。" +
                    $"（{flowSwitched} 本の鎖の center をアバタールートに切り替えました。）");
            if (ultra)
            {
                report?.Add(Severity.Info, "VRM0_ULTRA_SUMMARY", "",
                    $"Ultraモード: {liveChains} チェーンを実機PhysBoneの採取軌道で同定しました。");
                if (liveMissing > 0)
                    report?.Add(Severity.Warning, "VRM0_ULTRA_FALLBACK", "",
                        $"Ultraモード: {liveMissing} チェーンは実機採取結果がないため、通常モードの参照ソルバーで同定しました（同期書き出し・プレビュー・採取失敗時）。");
            }
            foreach (var fit in fits)
            {
                var center = fit.solution.parameters.center;
                if (center == SimFrame.Parent) fit.center = fit.parentNode;
                else if (center == SimFrame.AvatarRoot)
                {
                    int top = TopAncestor(pose, fit.root);
                    if (top != fit.root) fit.center = top;
                    else
                    {
                        fit.center = EnsureCenterReferenceNode(glb, ref centerReferenceNode);
                        centerReferenceChains.Add(fit.comment);
                    }
                }
                else fit.center = -1;
                if (fit.center == fit.root)
                {
                    fit.center = EnsureCenterReferenceNode(glb, ref centerReferenceNode);
                    centerReferenceChains.Add(fit.comment);
                }
                fit.diagnostic.centerNode = fit.center;
                if (fit.hasSpec) ReportFit(report, fit);
            }

            // 5. bone groups + tolerance merge (spec 5.5)
            var boneGroups = (JArray)result["boneGroups"];
            var merged = new List<(ChainFit first, List<int> roots)>();
            bool merge = options.vrm0SpringMergeMode != Vrm0SpringMergeMode.Off;
            int maxRoots = Math.Max(1, options.vrm0SpringMergeMaxRootsPerGroup);
            foreach (var fit in fits)
            {
                fit.colliderGroups.Sort();
                int target = -1;
                if (merge)
                    for (int i = 0; i < merged.Count; i++)
                    {
                        var other = merged[i].first;
                        if (merged[i].roots.Count < maxRoots && other.center == fit.center &&
                            other.colliderGroups.SequenceEqual(fit.colliderGroups) &&
                            Vrm0SpecConverter.CanMerge(other.solution.parameters, fit.solution.parameters))
                        {
                            if (!CanTakeLeaderValues(fit, other.solution.parameters, glb.Nodes))
                            {
                                fit.mergeBlocked = true;
                                fit.diagnostic.mergeBlocked = true;
                                continue;
                            }
                            target = i; break;
                        }
                    }
                if (target >= 0) merged[target].roots.Add(fit.root);
                else merged.Add((fit, new List<int> { fit.root }));
            }
            foreach (var (first, roots) in merged)
            {
                foreach (var fit in fits)
                    if (roots.Contains(fit.root))
                    {
                        fit.diagnostic.groupSize = roots.Count;
                        fit.diagnostic.merged = roots.Count > 1;
                    }
            }
            foreach (var (first, roots) in merged)
            {
                var p = first.solution.parameters;
                boneGroups.Add(new JObject
                {
                    ["comment"] = first.comment,
                    ["stiffiness"] = p.stiffness, // VRM 0.x key spelling (spec 6.3-1)
                    ["gravityPower"] = p.gravityPower,
                    // VRM0 gravityDir is Unity world space; the vertical axis is unchanged by the X mirror.
                    ["gravityDir"] = new JObject { ["x"] = -p.gravityDir.x, ["y"] = p.gravityDir.y, ["z"] = p.gravityDir.z },
                    ["dragForce"] = p.drag,
                    ["center"] = first.center,
                    ["hitRadius"] = p.hitRadius,
                    ["bones"] = new JArray(roots),
                    ["colliderGroups"] = new JArray(first.colliderGroups)
                });
            }
            if (clusterOutput)
            {
                foreach (JObject group in boneGroups.OfType<JObject>())
                {
                    if ((int?)group["center"] != -1) continue;
                    var roots = ((JArray)group["bones"]).Values<int>().ToArray();
                    int chosen = -1;
                    foreach (int root in roots)
                    {
                        int top = TopAncestor(pose, root);
                        if (top != root) { chosen = top; break; }
                    }
                    if (chosen < 0)
                    {
                        chosen = EnsureCenterReferenceNode(glb, ref centerReferenceNode);
                        centerReferenceChains.Add((string)group["comment"]);
                    }
                    else fixedCenterChains.Add((string)group["comment"]);
                    group["center"] = chosen;
                    foreach (var fit in fits)
                        if (roots.Contains(fit.root)) fit.diagnostic.centerNode = chosen;
                }
            }
            if (centerReferenceChains.Count > 0 || fixedCenterChains.Count > 0)
                report?.Add(centerReferenceChains.Count > 0 ? Severity.Warning : Severity.Info, "VRM0_CENTER_REFERENCE_NODE", "",
                    "アバタールートに追従する基準ボーンがない鎖に専用の基準ノードを追加しました" +
                    (centerReferenceChains.Count > 0 ? $"（{centerReferenceChains.Count} 本）" : "") +
                    (fixedCenterChains.Count > 0 ? $"、基準ボーンを補った鎖 {fixedCenterChains.Count} 本" : "") + "。");
            LastFlowDiagnostics = diagnostics;
            report?.Add(Severity.Info, "VRM0_SPEC_SUMMARY", "",
                $"VRM0揺れ物変換: Spring {sourceCount} → チェーン {fits.Count} → boneGroups {boneGroups.Count}、colliderGroups {v0Groups.Count}（球 {sphereCount}）。" +
                "係数は60fps基準で同定しています。PhysBoneの insideBounds / Stretch・Squish / Grab・Pose はVRM 0.xで再現できません。" +
                (fallbackCount > 0 ? $" PhysBone以外の由来 {fallbackCount} 件は元の係数の平均をそのまま使いました。" : ""));
            if (sourceCount > 0 && boneGroups.Count == 0)
                throw new InvalidOperationException("VRM 0.x SpringBone変換後のboneGroupsが0件です。");
            return result;
        }

        /// <summary>Both the budget and the rest-pose check remove a cage through here: coefficients
        /// fitted against the cage rely on it to stop the chain.</summary>
        private static void DropCage(ChainFit fit)
        {
            fit.cage = null;
            if (fit.cageFree == null) return;
            // the body colliders were cleared with the current hit radius
            float hitRadius = fit.solution != null ? fit.solution.parameters.hitRadius : float.PositiveInfinity;
            fit.solution = fit.cageFree;
            // Never fall back to an unguarded cage-free fit (walk / jump safety must survive a dropped cage).
            fit.solution.parameters = SpringLocomotionGuard.ApplyToVrm0(fit.chain, fit.source, fit.solution.parameters,
                Profile, null, fit.cageFree.bistable, out _);
            fit.solution.parameters.hitRadius = Mathf.Min(fit.solution.parameters.hitRadius, hitRadius);
        }

        /// <summary>-1 when the caller has no humanoid (some tests).</summary>
        private static int HipsNode(GlbBuilder glb) =>
            (int?)glb.Json?["extensions"]?["VRMC_vrm"]?["humanoid"]?["humanBones"]?["hips"]?["node"] ?? -1;

        private static bool CanTakeLeaderValues(ChainFit fit, Vrm0SpringParams leader, JArray nodes)
        {
            var own = fit.solution.parameters;
            if (SameParameters(leader, own)) return true;
            if (!fit.hasSpec)
                return SpringLocomotionGuard.IsFlowSafeAtFinalCenter(fit.chain, fit.source, leader, fit.simColliders);
            const float penetrationTolerance = 0.0005f;
            fit.solution.parameters = leader;
            float penetration = RestOutputPenetration(fit, fit.simColliders, nodes);
            fit.solution.parameters = own;
            if (penetration > Mathf.Max(0f, fit.restOutputPenetration) + penetrationTolerance) return false;
            return fit.finalGuard.MergeRejection(own, leader) == null;
        }

        private static void ApplySelectionDiagnostic(SpringLocomotionGuard.GuardChainDiagnostic diag, SpringCenterSelection.Result selection)
        {
            diag.selectedCandidate = selection.selected;
            diag.selectedRotationError = selection.rotationError;
            diag.selectedFlowError = selection.flowError;
            diag.selectedCombinedError = selection.combinedError;
            diag.selectedRestOffset = selection.restOffset;
            diag.selectedRestReference = selection.restReference;
            diag.selectedRestDirectionError = selection.restDirectionError;
            diag.selectedRotationSwing = selection.rotationSwing;
            diag.selectedRotationReferenceSwing = selection.rotationReferenceSwing;
            diag.selectedStiffnessBinarySearch = selection.stiffnessBinarySearch;
            diag.restConflict = selection.restConflict;
            diag.selectedRejection = selection.rejection;
            diag.candidates.Clear();
            foreach (var c in selection.candidates) diag.candidates.Add(SpringCenterSelection.ToDiagnostic(c));
        }

        internal static float StiffnessScale(VrmExportOptions options) =>
            options == null || float.IsNaN(options.stiffnessScale) ? 1f : Mathf.Clamp(options.stiffnessScale, 0f, 10f);

        internal static int TopAncestor(SpringRestPose pose, int node)
        {
            int current = node;
            for (int guard = 0; guard < 4096; guard++)
            {
                int parent = pose.Parent(current);
                if (parent < 0) return current;
                current = parent;
            }
            return current;
        }

        internal static SpecChainSource ReadSource(JObject spring, JArray data, int start, int[] explicitJoints,
            SpringRestPose pose, out bool hasSpec)
        {
            var chainData = spring[SpringProperty] as JObject;
            int n = explicitJoints.Length - start - 1;
            hasSpec = chainData != null;
            if (!hasSpec) return null;
            Enum.TryParse((string)chainData["limitType"], out SpecLimitType limitType);
            var source = new SpecChainSource
            {
                version11 = (bool?)chainData["version11"] ?? true,
                advanced = (bool?)chainData["advanced"] ?? false,
                immobileWorld = (bool?)chainData["immobileWorld"] ?? false,
                limitType = limitType,
                joints = new SpecJointParams[n],
                jointRestRotation = new Quaternion[n]
            };
            for (int i = 0; i < n; i++)
            {
                var jd = data[start + i]?[JointProperty] as JObject;
                if (jd == null) { hasSpec = false; return null; }
                var q = jd["limitRotation"] as JArray;
                var unity = q != null && q.Count == 4
                    ? new Quaternion((float)q[0], (float)q[1], (float)q[2], (float)q[3])
                    : Quaternion.identity;
                source.joints[i] = new SpecJointParams
                {
                    pull = (float?)jd["pull"] ?? 0.2f,
                    spring = (float?)jd["spring"] ?? 0.2f,
                    stiffness = (float?)jd["stiffness"] ?? 0f,
                    gravity = (float?)jd["gravity"] ?? 0f,
                    gravityFalloff = (float?)jd["gravityFalloff"] ?? 0f,
                    immobile = (float?)jd["immobile"] ?? 0f,
                    radius = (float?)jd["radius"] ?? 0f,
                    maxAngleX = (float?)jd["maxAngleX"] ?? 180f,
                    maxAngleZ = (float?)jd["maxAngleZ"] ?? 180f,
                    limitRotation = VrmExporter.ConvertRotation(unity)
                };
                source.jointRestRotation[i] = pose.Rotation(explicitJoints[start + i]);
            }
            return source;
        }

        private static SpecChainSource FallbackSource(JArray data, int start, int n)
        {
            var source = new SpecChainSource { version11 = true, joints = new SpecJointParams[n], jointRestRotation = new Quaternion[n] };
            for (int i = 0; i < n; i++)
            {
                source.joints[i] = new SpecJointParams { radius = (float?)data[start + i]?["hitRadius"] ?? 0f, limitRotation = Quaternion.identity };
                source.jointRestRotation[i] = Quaternion.identity;
            }
            return source;
        }

        /// <summary>Non-PhysBone springs (imported VRM, portable, manual): average the existing values.</summary>
        private static Vrm0SpecSolution FallbackSolution(JArray data, int start)
        {
            var retained = data.Cast<JObject>().Skip(start).Take(Math.Max(1, data.Count - 1 - start)).ToArray();
            float Avg(string key, float fallback)
            {
                var values = retained.Where(j => j[key] != null).Select(j => (float)j[key]).ToArray();
                return values.Length == 0 ? fallback : values.Average();
            }
            var dir = retained.Length > 0 ? retained[0]["gravityDir"] as JArray : null;
            var gravityDir = dir != null && dir.Count == 3 ? new Vector3((float)dir[0], (float)dir[1], (float)dir[2]) : Vector3.down;
            var p = new Vrm0SpringParams
            {
                stiffness = Mathf.Max(0f, Avg("stiffness", 1f)),
                drag = Mathf.Clamp01(Avg("dragForce", 0.5f)),
                gravityPower = Mathf.Max(0f, Avg("gravityPower", 0f)),
                gravityDir = gravityDir,
                hitRadius = Mathf.Max(0f, Avg("hitRadius", 0f)),
                center = SimFrame.World
            };
            return new Vrm0SpecSolution { parameters = p, analytic = p };
        }

        private static void ReportFit(AvatarReport report, ChainFit fit)
        {
            var s = fit.solution;
            var p = s.parameters;
            string metrics = string.Format(CultureInfo.InvariantCulture,
                "stiffiness={0:0.###} drag={1:0.###} gravity={2:0.###} hitRadius={3:0.####} center={4}; 軌道RMSE {5:0.0}%（解析初期解 {6:0.0}%）、平衡角誤差 {7:0.0}°、制限超過 {8:0.0}°。",
                p.stiffness, p.drag, p.gravityPower, p.hitRadius, p.center, s.trajectoryRmse * 100f,
                s.analyticTrajectoryRmse * 100f, s.equilibriumErrorDegrees, s.maxLimitViolationDegrees);
            report?.Add(Severity.Info, "VRM0_SPEC_CHAIN_FIT", fit.comment, "参照ソルバーとの軌道一致で同定: " + metrics);
            if (s.trajectoryRmse > QaRmse || s.equilibriumErrorDegrees > QaEquilibriumDegrees ||
                s.maxLimitViolationDegrees > QaLimitDegrees)
                report?.Add(Severity.Warning, "VRM0_SPEC_QA", fit.comment,
                    "VRM 0.xの表現範囲では揺れを十分に再現できませんでした（目安: RMSE 8%・平衡角 3°・制限超過 5° 以下）。" + metrics);
        }

        // ---------- colliders ----------

        private static int EnsureCenterReferenceNode(GlbBuilder glb, ref int cached)
        {
            if (cached >= 0) return cached;
            int index = glb.Nodes.Count;
            glb.Nodes.Add(new JObject
            {
                ["name"] = CenterReferenceNodePrefix + "AvatarRoot",
                ["translation"] = new JArray(0, 0, 0),
                ["rotation"] = new JArray(0, 0, 0, 1),
                ["scale"] = new JArray(1, 1, 1)
            });
            var scenes = glb.Json == null ? null : glb.Json["scenes"] as JArray;
            if (scenes != null)
            {
                int sceneIndex = (int?)glb.Json["scene"] ?? 0;
                if (sceneIndex >= 0 && sceneIndex < scenes.Count && scenes[sceneIndex] is JObject scene)
                {
                    if (!(scene["nodes"] is JArray roots)) scene["nodes"] = roots = new JArray();
                    roots.Add(index);
                }
            }
            cached = index;
            return index;
        }

        private static bool SameParameters(Vrm0SpringParams a, Vrm0SpringParams b) =>
            a.center == b.center && a.stiffness == b.stiffness && a.drag == b.drag &&
            a.gravityPower == b.gravityPower && a.gravityDir == b.gravityDir && a.hitRadius == b.hitRadius;

        private readonly struct BuiltSphere
        {
            public readonly JObject json;
            public readonly Vector3 worldCenter;
            public readonly float worldRadius;
            public BuiltSphere(JObject json, Vector3 worldCenter, float worldRadius)
            {
                this.json = json; this.worldCenter = worldCenter; this.worldRadius = worldRadius;
            }
        }

        private static JObject Sphere(Vector3 localOffset, float localRadius) => new JObject
        {
            ["offset"] = new JObject { ["x"] = localOffset.x, ["y"] = localOffset.y, ["z"] = localOffset.z },
            ["radius"] = localRadius
        };

        private static Vector3 Vec(JToken token)
        {
            if (token == null) return Vector3.zero;
            if (token is JArray a && a.Count >= 3) return new Vector3((float)a[0], (float)a[1], (float)a[2]);
            if (token is JObject o && o["x"] != null && o["y"] != null && o["z"] != null)
                return new Vector3((float)o["x"], (float)o["y"], (float)o["z"]);
            throw new InvalidOperationException("Unsupported vector JSON: " + token.Type);
        }

        /// <summary>Sphere count for a capsule with cylinder length h and radius r (spec 4.1-2).</summary>
        internal static int CapsuleSphereCount(float cylinder, float radius, float eta = CapsuleEta, int maxSpheres = CapsuleMaxSpheres)
        {
            if (cylinder <= 1e-4f || radius <= 1e-6f) return 1;
            float spacing = 2f * radius * Mathf.Sqrt(2f * eta - eta * eta);
            return Mathf.Clamp(Mathf.CeilToInt(cylinder / spacing) + 1, 2, maxSpheres);
        }

        private static List<BuiltSphere> ColliderSpheres(JObject collider, int node, List<ChainFit> users,
            SpringRestPose pose, AvatarReport report)
        {
            var list = new List<BuiltSphere>();
            var extended = ExtendedSpringCollider.Shape(collider);
            var plane = extended?["plane"] as JObject;
            if (extended != null && plane == null &&
                (bool?)((extended["sphere"] ?? extended["capsule"])?["inside"]) == true)
            {
                report?.Add(Severity.Warning, "VRM0_INSIDE_COLLIDER_SKIPPED", node.ToString(CultureInfo.InvariantCulture),
                    "VRM 0.xでは内向きSphere/Capsuleを表現できないため、このColliderを省略しました。");
                return list;
            }
            var m = pose.Matrix(node);
            if (plane != null)
            {
                // spec 4.1-3: giant sphere tangent to the plane under the users' rest centroid
                var p0 = m.MultiplyPoint3x4(Vec(plane["offset"]));
                var n = m.MultiplyVector(Vec(plane["normal"])).normalized;
                if (n.sqrMagnitude < 1e-12f) return list;
                var centroid = Vector3.zero;
                int count = 0;
                foreach (var u in users)
                    for (int i = 0; i < u.chain.Count; i++) { centroid += u.chain.Tail(i); count++; }
                centroid = count > 0 ? centroid / count : p0;
                var projected = centroid - Vector3.Dot(centroid - p0, n) * n;
                var centerWorld = projected - PlaneRadius * n;
                float scale = Mathf.Max(1e-6f, SpringRestPose.BasisScale(m));
                list.Add(new BuiltSphere(Sphere(m.inverse.MultiplyPoint3x4(centerWorld), PlaneRadius / scale),
                    centerWorld, PlaneRadius));
                return list;
            }
            float nodeScale = Mathf.Max(1e-6f, SpringRestPose.BasisScale(m));
            var shape = extended ?? collider["shape"] as JObject;
            var sphere = shape?["sphere"] as JObject;
            if (sphere != null)
            {
                var local = Vec(sphere["offset"]);
                float radius = (float?)sphere["radius"] ?? 0f;
                list.Add(new BuiltSphere(Sphere(local, radius), m.MultiplyPoint3x4(local), radius * nodeScale));
                return list;
            }
            var capsule = shape?["capsule"] as JObject;
            if (capsule != null)
            {
                var a = Vec(capsule["offset"]);
                var b = Vec(capsule["tail"]);
                float r = (float?)capsule["radius"] ?? 0f;
                int count = CapsuleSphereCount(Vector3.Distance(a, b), r);
                for (int j = 0; j < count; j++)
                {
                    var local = count == 1 ? (a + b) * 0.5f : Vector3.Lerp(a, b, (float)j / (count - 1));
                    list.Add(new BuiltSphere(Sphere(local, r), m.MultiplyPoint3x4(local), r * nodeScale));
                }
            }
            return list;
        }

        internal const float VirtualLimitJointMargin = 0.001f;
        internal const float VirtualLimitMaxStepDegrees = 18f;

        private sealed class VirtualStopper
        {
            public Vector3 boundaryPoint, normal, axis, forbidDir;
            public float baseLimitDegrees;
            public bool canLoosen;
        }

        private static VirtualStopper MakeVirtualStopper(Vector3 axis, Vector3 forbidDir, float limitDegrees,
            Vector3 head, float length)
        {
            var boundary = (Quaternion.AngleAxis(limitDegrees, Vector3.Cross(axis, forbidDir).normalized) * axis).normalized;
            var normal = (forbidDir - Vector3.Dot(forbidDir, boundary) * boundary).normalized;
            return new VirtualStopper
            {
                boundaryPoint = head + length * boundary, normal = normal, axis = axis, forbidDir = forbidDir,
                baseLimitDegrees = limitDegrees, canLoosen = true
            };
        }

        private static void RestOutputPoints(ChainFit fit, JArray nodes, List<Vector3> points)
        {
            if (fit.chain == null) return;
            for (int i = 0; i < fit.chain.Count; i++) points.Add(fit.chain.Tail(i));
            if (fit.terminalTipVisible && fit.explicitJoints != null && fit.explicitJoints.Length > 0 &&
                fit.chain.Count > 0)
            {
                int terminalNode = fit.explicitJoints[fit.explicitJoints.Length - 1];
                bool hasChildren = terminalNode >= 0 && terminalNode < nodes.Count &&
                                   nodes[terminalNode]["children"] is JArray children && children.Count > 0;
                if (!hasChildren)
                    points.Add(SimChain.UniVrmImplicitTail(fit.chain.joints[fit.chain.Count - 1], fit.chain.leafTail));
            }
        }

        private static float RestOutputPenetration(ChainFit fit, IList<SimSphere> spheres, JArray nodes)
        {
            if (spheres == null || spheres.Count == 0 || fit.chain == null) return 0f;
            float hit = fit.solution != null ? fit.solution.parameters.hitRadius : 0f;
            var points = new List<Vector3>();
            RestOutputPoints(fit, nodes, points);
            float max = 0f;
            foreach (var point in points)
                foreach (var sphere in spheres)
                    max = Mathf.Max(max, hit + sphere.radius - Vector3.Distance(point, sphere.restCenter));
            return max;
        }

        private static float MaxVirtualEffectiveRadius(ChainFit fit, Vector3 boundaryPoint, Vector3 normal,
            JArray nodes, out float maxA)
        {
            maxA = float.PositiveInfinity;
            var points = new List<(Vector3 point, float margin)>();
            for (int i = 0; i < fit.chain.Count; i++)
                points.Add((fit.chain.Tail(i), i == 0 ? 0f : VirtualLimitJointMargin));
            if (fit.terminalTipVisible && fit.explicitJoints != null && fit.explicitJoints.Length > 0 && fit.chain.Count > 0)
            {
                int terminalNode = fit.explicitJoints[fit.explicitJoints.Length - 1];
                bool hasChildren = terminalNode >= 0 && terminalNode < nodes.Count &&
                                   nodes[terminalNode]["children"] is JArray children && children.Count > 0;
                if (!hasChildren)
                    points.Add((SimChain.UniVrmImplicitTail(fit.chain.joints[fit.chain.Count - 1], fit.chain.leafTail),
                        VirtualLimitJointMargin));
            }
            foreach (var entry in points)
            {
                var q = entry.point - boundaryPoint;
                float q2 = q.sqrMagnitude;
                float qn = Vector3.Dot(q, normal);
                float m = entry.margin;
                float denom = 2f * (qn + m);
                if (denom <= 1e-7f) continue;
                float limit = (q2 - m * m) / denom;
                if (limit < maxA) maxA = limit;
            }
            return maxA;
        }

        /// <summary>
        /// Spec 4.2-A: one-sided stopper spheres for Hinge, offset Angle (≥ 10°) and asymmetric or
        /// offset Polar limits, placed so the root bone's tail touches them at the limit. Every chain
        /// tail is kept at least 1 mm clear at rest by shrinking the sphere toward the same boundary
        /// point (keeping the limit angle) or, up to 10 deg looser, before removing it.
        /// </summary>
        private static List<BuiltSphere> VirtualLimitSpheres(ChainFit fit, SpringRestPose pose, JArray nodes)
        {
            var source = fit.source;
            if (source == null || source.limitType == SpecLimitType.None || fit.chain.Count == 0) return null;
            var jp = source.joints[0];
            var head = fit.chain.joints[0];
            float length = fit.chain.SegmentLength(0);
            if (length < 1e-5f) return null;
            var rest = (fit.chain.Tail(0) - head) / length;
            var axis = PhysBoneReferenceSolver.LimitAxis(source, 0, Quaternion.identity, rest);
            float offset = Vector3.Angle(rest, axis);
            float hit = fit.solution.parameters.hitRadius;
            float rv = Mathf.Max(0.08f, 1.5f * length);
            var stoppers = new List<VirtualStopper>();
            var frame = (source.jointRestRotation.Length > 0 ? source.jointRestRotation[0] : Quaternion.identity) * jp.limitRotation;
            void Stopper(Vector3 forbidDir, float limitDegrees) =>
                stoppers.Add(MakeVirtualStopper(axis, forbidDir, limitDegrees, head, length));
            switch (source.limitType)
            {
                case SpecLimitType.Hinge:
                {
                    var n = (frame * Vector3.right).normalized;
                    stoppers.Add(new VirtualStopper
                    {
                        boundaryPoint = fit.chain.Tail(0), normal = n, baseLimitDegrees = jp.maxAngleX, canLoosen = false
                    });
                    stoppers.Add(new VirtualStopper
                    {
                        boundaryPoint = fit.chain.Tail(0), normal = -n, baseLimitDegrees = jp.maxAngleX, canLoosen = false
                    });
                    break;
                }
                case SpecLimitType.Angle:
                    if (offset >= 10f && jp.maxAngleX < 180f)
                    {
                        var lean = (axis - Vector3.Dot(axis, rest) * rest).normalized;
                        var forbid = -(lean - Vector3.Dot(lean, axis) * axis).normalized;
                        Stopper(forbid, jp.maxAngleX);
                    }
                    break;
                case SpecLimitType.Polar:
                {
                    bool asymmetric = Mathf.Abs(jp.maxAngleX - jp.maxAngleZ) >= 15f;
                    if (offset >= 10f)
                    {
                        var lean = (axis - Vector3.Dot(axis, rest) * rest).normalized;
                        var forbid = -(lean - Vector3.Dot(lean, axis) * axis).normalized;
                        Stopper(forbid, Mathf.Min(jp.maxAngleX, jp.maxAngleZ));
                    }
                    else if (asymmetric)
                    {
                        bool pitchTighter = jp.maxAngleX < jp.maxAngleZ;
                        var dir = (frame * (pitchTighter ? Vector3.forward : Vector3.right)).normalized;
                        dir = (dir - Vector3.Dot(dir, axis) * axis).normalized;
                        float limitDegrees = Mathf.Min(jp.maxAngleX, jp.maxAngleZ);
                        Stopper(dir, limitDegrees);
                        Stopper(-dir, limitDegrees);
                    }
                    break;
                }
            }
            if (stoppers.Count == 0) return null;
            int parentNode = pose.Parent(fit.root);
            var m = pose.Matrix(parentNode);
            float scale = Mathf.Max(1e-6f, SpringRestPose.BasisScale(m));
            var inverse = m.inverse;
            float minEffective = length * Mathf.Tan(VirtualLimitMaxStepDegrees * 0.5f * Mathf.Deg2Rad);
            var result = new List<BuiltSphere>();
            for (int sphereIndex = 0; sphereIndex < stoppers.Count; sphereIndex++)
            {
                var stopper = stoppers[sphereIndex];
                var chosen = stopper;
                float chosenRadius = -1f, loosen = 0f;
                int maxDelta = stopper.canLoosen ? 10 : 0;
                for (int delta = 0; delta <= maxDelta; delta++)
                {
                    var test = delta == 0 ? stopper : MakeVirtualStopper(stopper.axis, stopper.forbidDir,
                        stopper.baseLimitDegrees + delta, head, length);
                    float aMax = MaxVirtualEffectiveRadius(fit, test.boundaryPoint, test.normal, nodes, out _);
                    float radius = Mathf.Min(rv, aMax - hit);
                    if (radius > RestColliderMinRadius && hit + radius >= minEffective - 1e-5f)
                    {
                        chosen = test;
                        chosenRadius = radius;
                        loosen = delta;
                        break;
                    }
                }
                if (chosenRadius <= RestColliderMinRadius ||
                    float.IsNaN(chosen.boundaryPoint.x) || float.IsNaN(chosen.boundaryPoint.y) ||
                    float.IsNaN(chosen.boundaryPoint.z))
                {
                    fit.virtualLimitSpheresRemoved++;
                    fit.colliderAdjustments.Add(new SpringLocomotionGuard.GuardColliderAdjustment
                    {
                        node = parentNode, sphereIndex = sphereIndex, chain = fit.comment, originalRadius = rv,
                        newRadius = 0f, removed = true, reason = "virtualLimit",
                        originalHitRadius = hit, newHitRadius = hit, limitLoosenDegrees = 0f
                    });
                    continue;
                }
                var center = chosen.boundaryPoint + (hit + chosenRadius) * chosen.normal;
                if (chosenRadius < rv - 1e-5f || loosen > 0f)
                {
                    fit.virtualLimitSpheresAdjusted++;
                    fit.virtualLimitMaxLoosenDegrees = Mathf.Max(fit.virtualLimitMaxLoosenDegrees, loosen);
                    fit.colliderAdjustments.Add(new SpringLocomotionGuard.GuardColliderAdjustment
                    {
                        node = parentNode, sphereIndex = sphereIndex, chain = fit.comment, originalRadius = rv,
                        newRadius = chosenRadius, removed = false, reason = "virtualLimit",
                        originalHitRadius = hit, newHitRadius = hit, limitLoosenDegrees = loosen
                    });
                }
                result.Add(new BuiltSphere(Sphere(inverse.MultiplyPoint3x4(center), chosenRadius / scale),
                    center, chosenRadius));
            }
            return result;
        }
    }
}
