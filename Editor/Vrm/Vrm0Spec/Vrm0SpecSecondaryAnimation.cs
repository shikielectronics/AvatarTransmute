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
        internal const string JointProperty = "transmuteVrm0Spec";
        internal const string SpringProperty = "transmuteVrm0SpecChain";
        internal const string CageNodePrefix = "__VRM0_Cage_";
        internal const float CapsuleEta = 0.08f;
        internal const int CapsuleMaxSpheres = 8;
        internal const float PlaneRadius = 5f;
        internal const int SphereBudget = 128;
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
                    data = data, start = start, explicitJoints = explicitJoints, spring = spring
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
            var result = new JObject { ["boneGroups"] = new JArray(), ["colliderGroups"] = new JArray() };
            if (spring1 == null) return result;
            var v1Colliders = spring1["colliders"] as JArray ?? new JArray();
            var v1Groups = spring1["colliderGroups"] as JArray ?? new JArray();
            var springs = spring1["springs"] as JArray ?? new JArray();
            var fits = CollectChains(glb.Nodes, spring1, options, report, out int sourceCount, out var pose);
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
                    Vrm0SpecConverter.ReferenceProvider reference = null;
                    if (ultra)
                    {
                        var rig = RigSpec(fit, pose);
                        int hits = 0, misses = 0;
                        var chain = fit.chain;
                        var source = fit.source;
                        reference = (kind, motion) =>
                        {
                            if (rig != null && PhysBoneLiveCache.TryGet(PhysBoneLiveCapture.Key(rig, kind, motion, sdk), out var captured) &&
                                captured.Frames == motion.FrameCount && captured.Joints == chain.Count)
                            { hits++; return captured; }
                            misses++;
                            return PhysBoneReferenceSolver.Run(chain, source, motion);
                        };
                        fit.solution = Vrm0LimitCageBuilder.SolveChain(fit.chain, fit.source, Profile, reference,
                            options.springLocomotionSafeCenter, StiffnessScale(options), out fit.cage, out fit.cageFree);
                        if (misses == 0 && hits > 0) liveChains++; else liveMissing++;
                    }
                    else
                    {
                        fit.solution = Vrm0LimitCageBuilder.SolveChain(fit.chain, fit.source, Profile, null,
                            options.springLocomotionSafeCenter, StiffnessScale(options), out fit.cage, out fit.cageFree);
                    }
                }
            }
            // theory v6.0: cages within the collider budget, largest benefit first; the others fall back
            // to their cage-free (v4.1-formula) solution
            int budget = Vrm0LimitCageBuilder.Budget(options), cageSpheres = 0, cageSkipped = 0;
            foreach (var fit in fits.Where(f => f.cage != null && f.cage.required).OrderByDescending(f => f.cage.Benefit).ToList())
            {
                if (pose.Parent(fit.root) >= 0 && cageSpheres + fit.cage.centers.Count <= budget) { cageSpheres += fit.cage.centers.Count; continue; }
                fit.cage = null;
                if (fit.cageFree != null)
                {
                    fit.solution = fit.cageFree;
                    // Never fall back to an unguarded cage-free fit (walk / jump safety must survive a dropped cage).
                    fit.solution.parameters = SpringLocomotionGuard.ApplyToVrm0(fit.chain, fit.source, fit.solution.parameters,
                        Profile, null, fit.cageFree.bistable, out _);
                }
                cageSkipped++;
            }
            foreach (var fit in fits)
            {
                var center = fit.solution.parameters.center;
                if (center == SimFrame.Parent) fit.center = fit.parentNode;
                else if (center == SimFrame.AvatarRoot) fit.center = TopAncestor(pose, fit.root);
                if (fit.center == fit.root) fit.center = -1;
                if (fit.hasSpec) ReportFit(report, fit);
            }
            if (ultra)
            {
                report?.Add(Severity.Info, "VRM0_ULTRA_SUMMARY", "",
                    $"Ultraモード: {liveChains} チェーンを実機PhysBoneの採取軌道で同定しました。");
                if (liveMissing > 0)
                    report?.Add(Severity.Warning, "VRM0_ULTRA_FALLBACK", "",
                        $"Ultraモード: {liveMissing} チェーンは実機採取結果がないため、通常モードの参照ソルバーで同定しました（同期書き出し・プレビュー・採取失敗時）。");
            }

            // 3. colliders (spec 4.1), keyed by node and by the exact set of chains using them
            var v0Groups = (JArray)result["colliderGroups"];
            var groupByKey = new Dictionary<string, int>();
            int sphereCount = 0;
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
                string key = node.ToString(CultureInfo.InvariantCulture) + "|" +
                             string.Join(",", users.Select(u => u.root).OrderBy(x => x));
                if (!groupByKey.TryGetValue(key, out int index))
                {
                    index = v0Groups.Count;
                    groupByKey[key] = index;
                    v0Groups.Add(new JObject { ["node"] = node, ["colliders"] = new JArray() });
                    foreach (var u in users) u.colliderGroups.Add(index);
                }
                foreach (var sphere in spheres) ((JArray)v0Groups[index]["colliders"]).Add(sphere);
                sphereCount += spheres.Count;
            }

            // 4a. Limit Cage (theory v6.0): tip-tangent giant spheres on a private node under the parent
            int cageChains = 0;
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
                var m = pose.Matrix(parentNode);
                float scale = Mathf.Max(1e-6f, SpringRestPose.BasisScale(m));
                var inverse = m.inverse;
                var cage = fit.cage;
                var spheres = new JArray(cage.centers.Select(c => Sphere(inverse.MultiplyPoint3x4(c), cage.radius / scale)));
                // theory v6.0 2.1 property 4: one private identity node per cage, one collider group per node
                int cageNode = glb.Nodes.Count;
                glb.Nodes.Add(new JObject { ["name"] = CageNodePrefix + fit.comment });
                var parentJson = (JObject)glb.Nodes[parentNode];
                if (!(parentJson["children"] is JArray children)) parentJson["children"] = children = new JArray();
                children.Add(cageNode);
                fit.colliderGroups.Add(v0Groups.Count);
                v0Groups.Add(new JObject { ["node"] = cageNode, ["colliders"] = spheres });
                sphereCount += spheres.Count;
                cageChains++;
                report?.Add(Severity.Info, "VRM0_LIMIT_CAGE", fit.comment, string.Format(CultureInfo.InvariantCulture,
                    "角度制限を方位別の巨大球ケージ（{0} 球、半径 {1:0.##} m、このチェーン専用ノード）で再現し、ケージ込みで揺れを同定しました: 方位ごとの開き角 {2}°、大振幅並進の最大振れ角 PhysBone {3:0.#}° / ケージなし {4:0.#}° → ケージあり {5:0.#}°、静止時の制限軸からの傾き {6:0.#}°。",
                    spheres.Count, cage.radius, string.Join("/", cage.thetaStar.Select(t => t.ToString("0.#", CultureInfo.InvariantCulture))),
                    cage.saturationReference, cage.saturationNoCage, cage.saturationCaged, cage.restOffset));
            }
            if (cageChains + cageSkipped > 0)
                report?.Add(cageSkipped > 0 ? Severity.Warning : Severity.Info, "VRM0_LIMIT_CAGE_SUMMARY", "",
                    $"角度制限ケージ: {cageChains} チェーン（球 {cageSpheres} 個、上限 {budget} 個）" +
                    (cageSkipped > 0 ? $"。上限を超えた {cageSkipped} チェーンはケージなしで書き出しました（大きく動かしたとき PhysBone より大きく揺れます）。" : "。"));

            // 4b. virtual limit spheres (spec 4.2-A) for chains without a cage, one private group per chain
            foreach (var fit in fits)
            {
                if (fit.cage != null) continue;
                var spheres = VirtualLimitSpheres(fit, pose);
                if (spheres == null || spheres.Count == 0) continue;
                int parentNode = pose.Parent(fit.root);
                if (parentNode < 0) continue;
                fit.colliderGroups.Add(v0Groups.Count);
                v0Groups.Add(new JObject { ["node"] = parentNode, ["colliders"] = new JArray(spheres) });
                sphereCount += spheres.Count;
                report?.Add(Severity.Info, "VRM0_SPEC_VIRTUAL_LIMIT", fit.comment,
                    $"角度制限の片側ストッパーとして専用の仮想Sphere {spheres.Count}個を親ボーンに追加しました（このチェーン専用）。");
            }
            if (sphereCount > SphereBudget)
                report?.Add(Severity.Warning, "VRM0_SPEC_COLLIDER_BUDGET", "",
                    $"コライダー球の総数が {sphereCount} 個です（目安 {SphereBudget} 個以下）。重い環境ではSpring処理負荷が増えます。");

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
                        { target = i; break; }
                    }
                if (target >= 0) merged[target].roots.Add(fit.root);
                else merged.Add((fit, new List<int> { fit.root }));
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
            report?.Add(Severity.Info, "VRM0_SPEC_SUMMARY", "",
                $"VRM0揺れ物変換: Spring {sourceCount} → チェーン {fits.Count} → boneGroups {boneGroups.Count}、colliderGroups {v0Groups.Count}（球 {sphereCount}）。" +
                "係数は60fps基準で同定しています。PhysBoneの insideBounds / Stretch・Squish / Grab・Pose はVRM 0.xで再現できません。" +
                (fallbackCount > 0 ? $" PhysBone以外の由来 {fallbackCount} 件は元の係数の平均をそのまま使いました。" : ""));
            if (sourceCount > 0 && boneGroups.Count == 0)
                throw new InvalidOperationException("VRM 0.x SpringBone変換後のboneGroupsが0件です。");
            return result;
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

        private static JObject Sphere(Vector3 localOffset, float localRadius) => new JObject
        {
            ["offset"] = new JObject { ["x"] = localOffset.x, ["y"] = localOffset.y, ["z"] = localOffset.z },
            ["radius"] = localRadius
        };

        private static Vector3 Vec(JToken token) => token is JArray a && a.Count >= 3
            ? new Vector3((float)a[0], (float)a[1], (float)a[2]) : Vector3.zero;

        /// <summary>Sphere count for a capsule with cylinder length h and radius r (spec 4.1-2).</summary>
        internal static int CapsuleSphereCount(float cylinder, float radius, float eta = CapsuleEta, int maxSpheres = CapsuleMaxSpheres)
        {
            if (cylinder <= 1e-4f || radius <= 1e-6f) return 1;
            float spacing = 2f * radius * Mathf.Sqrt(2f * eta - eta * eta);
            return Mathf.Clamp(Mathf.CeilToInt(cylinder / spacing) + 1, 2, maxSpheres);
        }

        private static List<JObject> ColliderSpheres(JObject collider, int node, List<ChainFit> users,
            SpringRestPose pose, AvatarReport report)
        {
            var list = new List<JObject>();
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
                list.Add(Sphere(m.inverse.MultiplyPoint3x4(centerWorld), PlaneRadius / scale));
                return list;
            }
            var shape = extended ?? collider["shape"] as JObject;
            var sphere = shape?["sphere"] as JObject;
            if (sphere != null)
            {
                list.Add(Sphere(Vec(sphere["offset"]), (float?)sphere["radius"] ?? 0f));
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
                    list.Add(Sphere(count == 1 ? (a + b) * 0.5f : Vector3.Lerp(a, b, (float)j / (count - 1)), r));
            }
            return list;
        }

        /// <summary>
        /// Spec 4.2-A: one-sided stopper spheres for Hinge, offset Angle (≥ 10°) and asymmetric or
        /// offset Polar limits, placed so the root bone's tail touches them at the limit.
        /// </summary>
        private static List<JObject> VirtualLimitSpheres(ChainFit fit, SpringRestPose pose)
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
            var centers = new List<Vector3>();
            var frame = (source.jointRestRotation.Length > 0 ? source.jointRestRotation[0] : Quaternion.identity) * jp.limitRotation;
            void Stopper(Vector3 forbidDir, float limitDegrees)
            {
                // forbidDir ⟂ axis; boundary direction on that side, then push out along forbidDir
                var boundary = (Quaternion.AngleAxis(limitDegrees, Vector3.Cross(axis, forbidDir).normalized) * axis).normalized;
                var normal = (forbidDir - Vector3.Dot(forbidDir, boundary) * boundary).normalized;
                centers.Add(head + length * boundary + (rv + hit) * normal);
            }
            switch (source.limitType)
            {
                case SpecLimitType.Hinge:
                {
                    var n = (frame * Vector3.right).normalized;
                    centers.Add(fit.chain.Tail(0) + (rv + hit) * n);
                    centers.Add(fit.chain.Tail(0) - (rv + hit) * n);
                    break;
                }
                case SpecLimitType.Angle:
                    if (offset >= 10f && jp.maxAngleX < 180f)
                    {
                        // the cone leans away from rest; the stopper sits on the opposite side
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
                        // the tighter axis gets a stopper on both sides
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
            if (centers.Count == 0) return null;
            int parentNode = pose.Parent(fit.root);
            var m = pose.Matrix(parentNode);
            float scale = Mathf.Max(1e-6f, SpringRestPose.BasisScale(m));
            var inverse = m.inverse;
            return centers.Where(c => !float.IsNaN(c.x) && !float.IsNaN(c.y) && !float.IsNaN(c.z))
                .Select(c => Sphere(inverse.MultiplyPoint3x4(c), rv / scale)).ToList();
        }
    }
}
