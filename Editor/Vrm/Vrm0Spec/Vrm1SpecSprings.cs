using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using AvatarTransmute.ThirdParty.Newtonsoft.Json.Linq;
using UnityEngine;

namespace AvatarTransmute.Vrm.Vrm0Spec
{
    /// <summary>
    /// VRM 1.0 counterpart of <see cref="Vrm0SpecSecondaryAnimation"/> for
    /// <see cref="Vrm1SpringConversionMode.Normal"/> and Ultra: rewrites the per-joint coefficients and
    /// the center of every PhysBone chain in the final VRMC_springBone JSON. Colliders, hit radii and
    /// VRMC_springBone_limit stay as written by PhysBoneAdapter; the fit simulates those limits, and
    /// <see cref="Vrm1CenterSelection"/> makes the final center / strength choice with the colliders.
    /// </summary>
    internal static class Vrm1SpecSprings
    {
        internal const string LimitExtension = "VRMC_springBone_limit";
        internal const float QaRmse = 0.08f, QaEquilibriumDegrees = 3f, QaLimitDegrees = 5f;

        /// <summary>One entry per chain of the last conversion, for the verification tools.</summary>
        internal static List<SpringLocomotionGuard.GuardChainDiagnostic> LastSelectionDiagnostics { get; private set; } =
            new List<SpringLocomotionGuard.GuardChainDiagnostic>();

        internal static bool Enabled(VrmExportOptions options) =>
            options != null && options.vrmVersion == VrmSpecVersion.Vrm1;

        internal static bool UltraEnabled(VrmExportOptions options) =>
            Enabled(options) && options.vrm1SpringConversionMode == Vrm1SpringConversionMode.Ultra;

        /// <summary>Whether PhysBoneAdapter must embed the PhysBone source for a spec-mode fit.</summary>
        internal static bool WritesSpecData(VrmExportOptions options) =>
            Vrm0SpecSecondaryAnimation.Enabled(options) || Enabled(options);

        private sealed class Entry
        {
            public JObject spring;
            public JArray joints;
            public int[] ids;
            public SimChain chain;
            public SpecChainSource source;
            public Vrm1JointLimit[] limits;
            public int parentNode;
            public string name;
            public LiveRigSpec Rig(SpringRestPose pose) =>
                Vrm0SpecSecondaryAnimation.RigSpec(spring, joints, 0, ids, chain, parentNode, pose);
        }

        private static List<Entry> Collect(JArray nodes, JObject springBone, out SpringRestPose pose)
        {
            pose = new SpringRestPose(nodes);
            var poseLocal = pose;
            Vector3 P(int node) => poseLocal.Matrix(node).MultiplyPoint3x4(Vector3.zero);
            var list = new List<Entry>();
            foreach (var spring in (springBone?["springs"] as JArray ?? new JArray()).OfType<JObject>())
            {
                var joints = spring["joints"] as JArray;
                if (joints == null || joints.Count < 2 || !(spring[Vrm0SpecSecondaryAnimation.SpringProperty] is JObject)) continue;
                var ids = joints.Select(j => (int?)j?["node"] ?? -1).ToArray();
                if (ids.Any(i => i < 0 || i >= nodes.Count)) continue;
                var points = ids.Select(P).ToList();
                bool degenerate = false;
                for (int i = 1; i < points.Count; i++) degenerate |= (points[i] - points[i - 1]).sqrMagnitude < 1e-10f;
                if (degenerate) continue;
                int parent = pose.Parent(ids[0]);
                var chain = SimChain.FromPoints(parent >= 0 ? P(parent) : points[0], points);
                var source = Vrm0SpecSecondaryAnimation.ReadSource(spring, joints, 0, ids, pose, out bool hasSpec);
                if (!hasSpec) continue;
                list.Add(new Entry
                {
                    spring = spring, joints = joints, ids = ids, chain = chain, source = source,
                    limits = Limits(joints, ids, pose), parentNode = parent, name = (string)spring["name"] ?? "Spring"
                });
            }
            return list;
        }

        /// <summary>VRMC_springBone_limit of each simulated joint as the runtime evaluates it.</summary>
        internal static Vrm1JointLimit[] Limits(JArray joints, int[] ids, SpringRestPose pose)
        {
            int n = ids.Length - 1;
            var result = new Vrm1JointLimit[n];
            for (int i = 0; i < n; i++)
            {
                var limit = joints[i]?["extensions"]?[LimitExtension]?["limit"] as JObject;
                if (limit == null) continue;
                JObject shape;
                var value = new Vrm1JointLimit();
                if ((shape = limit["cone"] as JObject) != null)
                { value.type = Vrm1JointLimit.Cone; value.angle1 = (float?)shape["angle"] ?? Mathf.PI; }
                else if ((shape = limit["hinge"] as JObject) != null)
                { value.type = Vrm1JointLimit.Hinge; value.angle1 = (float?)shape["angle"] ?? Mathf.PI; }
                else if ((shape = limit["spherical"] as JObject) != null)
                {
                    value.type = Vrm1JointLimit.Spherical;
                    value.angle1 = (float?)shape["pitch"] ?? Mathf.PI;
                    value.angle2 = (float?)shape["yaw"] ?? Mathf.PI * 0.5f;
                }
                else continue;
                var r = shape["rotation"] as JArray;
                var offset = r != null && r.Count == 4
                    ? new Quaternion((float)r[0], (float)r[1], (float)r[2], (float)r[3]).normalized
                    : Quaternion.identity;
                var matrix = pose.Matrix(ids[i]);
                var boneAxis = matrix.inverse.MultiplyPoint3x4(pose.Matrix(ids[i + 1]).MultiplyPoint3x4(Vector3.zero));
                boneAxis = Vector3.Scale(boneAxis, matrix.lossyScale);
                if (boneAxis.sqrMagnitude < 1e-12f) continue;
                value.restFrame = pose.Rotation(ids[i]) * Vrm1SpringLimitWriter.AxisRotation(boneAxis.normalized) * offset;
                result[i] = value;
            }
            return result;
        }

        /// <summary>Ultra mode: the captures the fit will ask for that the cache does not hold yet.</summary>
        internal static PhysBoneLiveCaptureRequest PlanLiveCapture(JArray nodes, JObject springBone, VrmExportOptions options)
        {
            var request = new PhysBoneLiveCaptureRequest();
            // broken shared data ends the export after this step: nothing to capture for it
            if (springBone == null || !UltraEnabled(options) || BrokenSharedData(nodes, springBone).Any()) return request;
            string sdk = PhysBoneLiveCapture.SdkFingerprint();
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in Collect(nodes, springBone, out var pose))
            {
                if (!IsFinite(entry, springBone, pose)) continue;
                var rig = entry.Rig(pose);
                if (rig == null) continue;
                foreach (var pair in Vrm1SpecFit.ReferenceMotions(entry.chain, entry.source))
                {
                    string key = PhysBoneLiveCapture.Key(rig, pair.Key, pair.Value, sdk);
                    if (!keys.Add(key) || PhysBoneLiveCache.TryGet(key, out _)) continue;
                    request.Jobs.Add(new LiveCaptureJob { key = key, kind = pair.Key, rig = rig, motion = pair.Value });
                }
            }
            return request;
        }

        /// <summary>Fits every PhysBone chain (Normal/Ultra) and always removes the private source data.</summary>
        /// <param name="humanoid">VRMC_vrm.humanoid; its hips are the pivot of the judged body rotations.</param>
        internal static void Apply(JArray nodes, JObject springBone, VrmExportOptions options, AvatarReport report, JToken humanoid = null)
        {
            if (springBone == null) return;
            try
            {
                if (Enabled(options) && nodes != null)
                {
                    RequireFiniteSharedData(nodes, springBone, report);
                    Fit(nodes, springBone, options, report, (int?)humanoid?["humanBones"]?["hips"]?["node"] ?? -1);
                }
            }
            finally
            {
                Strip(springBone);
            }
        }

        private static void Fit(JArray nodes, JObject springBone, VrmExportOptions options, AvatarReport report, int hipsNode)
        {
            var entries = Collect(nodes, springBone, out var pose);
            // before the fit: its coefficients would silently carry a broken number on
            foreach (var entry in entries.Where(e => !IsFinite(e, springBone, pose)).ToList())
            {
                Omit(springBone, entry, report);
                entries.Remove(entry);
            }
            bool ultra = UltraEnabled(options);
            string sdk = ultra ? PhysBoneLiveCapture.SdkFingerprint() : null;
            int liveChains = 0, liveMissing = 0, qa = 0;
            var solutions = new Vrm1SpecSolution[entries.Count];
            var captured = new bool[entries.Count];
            for (int e = 0; e < entries.Count; e++)
            {
                var entry = entries[e];
                Vrm1SpecFit.ReferenceProvider reference = null;
                int hits = 0, misses = 0;
                if (ultra)
                {
                    var rig = entry.Rig(pose);
                    var chain = entry.chain;
                    var source = entry.source;
                    reference = (kind, motion) =>
                    {
                        if (rig != null && PhysBoneLiveCache.TryGet(PhysBoneLiveCapture.Key(rig, kind, motion, sdk), out var captured) &&
                            captured.Frames == motion.FrameCount && captured.Joints == chain.Count)
                        { hits++; return captured; }
                        misses++;
                        return PhysBoneReferenceSolver.Run(chain, source, motion);
                    };
                }
                solutions[e] = Vrm1SpecConverter.Solve(entry.chain, entry.source, entry.limits, reference: reference, locomotionSafe: options.springLocomotionSafeCenter);
                // One missing motion makes the reference a mix of capture and model: then it does not judge the selection.
                captured[e] = misses == 0 && hits > 0;
                if (ultra) { if (captured[e]) liveChains++; else liveMissing++; }
            }
            var selections = SelectCenters(entries, solutions, captured, nodes, springBone, options, hipsNode);
            for (int e = 0; e < entries.Count; e++)
            {
                var entry = entries[e];
                var solution = solutions[e];
                if (selections[e].reason == Vrm1CenterSelection.Result.InvalidInput)
                {
                    Omit(springBone, entry, report);
                    continue;
                }
                var written = selections[e].written;
                if (!Vrm1CenterSelection.Finite(written))
                {
                    qa++;
                    report?.Add(Severity.Warning, "VRM1_SPEC_QA", entry.name, "係数を計算できなかったため、変換前の概算値を使用しました。");
                    continue;
                }
                Write(entry, written, pose);
                if (solution.locomotionGuarded && selections[e].chosen == selections[e].current)
                    report?.Add(Severity.Info, "VRM1_SPEC_LOCOMOTION_GUARD", entry.name,
                        "歩行・ジャンプ時のルート並進による貫通・捲れを防ぐため、center・係数・減衰・重力を安全側に補正しました。");
                string danger = DescribeDanger(selections[e].chosen);
                if (danger != null)
                    report?.Add(Severity.Warning, "VRM1_SPEC_UNSAFE", entry.name,
                        "この揺れ物は、動いたときに裏返る、または元の向きへ戻らないことがあります。より安全な値に置き換えられなかったため、最も穏やかな値または変換時の値を書き出しました" +
                        $"（{danger}）。硬さ倍率を1に近づけるか、元のPhysBoneのPull・重力・角度制限を見直してください。");
                solution.Measure(written);
                if (Report(report, entry, solution)) qa++;
            }
            report?.Add(Severity.Info, "VRM1_SPEC_SUMMARY", "",
                $"VRM1揺れ物変換（{(ultra ? "Ultra" : "通常")}）: PhysBone由来 {entries.Count} チェーンの係数をJointごとに同定しました（QA警告 {qa} 件）。" +
                "係数は60fps基準です。PhysBoneの insideBounds / Stretch・Squish / Grab・Pose はVRM 1.0で再現できません。");
            int matched = selections.Count(s => s.chosen != s.current && s.chosen.safe);
            if (matched > 0)
                report?.Add(Severity.Info, "VRM1_SPEC_MOTION_MATCH", "",
                    $"歩行・走行・旋回・瞬間移動での動きが元のPhysBoneに近づくように、{matched} / {entries.Count} チェーンの center・硬さ・減衰を選び直しました。" +
                    "代表的な動きの計算で、静止時の向き・貫通が悪化せず、角度制限（VRMC_springBone_limit）に非対応のアプリでも裏返らなかった値だけを使いました。" +
                    "すべての動きでの保証ではありません。裏返る・戻らない動きが残るチェーンは個別に警告します。");
            if (ultra)
            {
                report?.Add(Severity.Info, "VRM1_ULTRA_SUMMARY", "",
                    $"Ultraモード: {liveChains} チェーンを実機PhysBoneの採取軌道で同定しました。" +
                    "歩行・走行・旋回・瞬間移動は採取していないため、近似計算と比べて選び、採取軌道との一致が大きく悪化する値は使いません（硬さ倍率を掛けた値どうしで比べます）。");
                if (liveMissing > 0)
                    report?.Add(Severity.Warning, "VRM1_ULTRA_FALLBACK", "",
                        $"Ultraモード: {liveMissing} チェーンは実機採取結果がないか一部が欠けているため、欠けた動きを通常モードの参照ソルバーで補って同定しました（同期書き出し・プレビュー・採取失敗時）。これらは採取軌道との比較を行っていません。");
            }
        }

        private static bool HasBrokenNumber(JToken token) => token is JContainer container && container.Descendants().OfType<JValue>()
            .Any(v => v.Type == JTokenType.Float && (double.IsNaN((double)v) || double.IsInfinity((double)v)));

        /// <summary>Nodes and colliders that no file can hold. They belong to more than one chain, so leaving a chain
        /// out does not help.</summary>
        private static IEnumerable<(string name, string kind)> BrokenSharedData(JArray nodes, JObject springBone)
        {
            string Name(int node) => node >= 0 && node < nodes.Count ? (string)nodes[node]?["name"] ?? "node " + node : "?";
            for (int i = 0; i < nodes.Count; i++)
                if (HasBrokenNumber(nodes[i])) yield return (Name(i), "ボーン（オブジェクト）の位置・回転・拡大率");
            foreach (var collider in springBone["colliders"] as JArray ?? new JArray())
                if (HasBrokenNumber(collider)) yield return (Name((int?)collider["node"] ?? -1), "Colliderの位置・大きさ・向き");
        }

        private static void RequireFiniteSharedData(JArray nodes, JObject springBone, AvatarReport report)
        {
            var broken = BrokenSharedData(nodes, springBone).Select(b => (b.name,
                message: $"「{b.name}」の{b.kind}に数値として正しくない値（NaN・無限大）があるため、VRMを書き出せません。Unityでこのオブジェクトの値を直してください。")).ToList();
            foreach (var b in broken) report?.Add(Severity.Error, "VRM1_SPEC_INVALID_SHARED", b.name, b.message);
            if (broken.Count > 0) throw new InvalidOperationException(string.Join("\n", broken.Select(b => b.message)));
        }

        private static bool IsFinite(Entry entry, JObject springBone, SpringRestPose pose) =>
            Vrm1CenterSelection.Finite(entry.chain, entry.source, entry.limits, new Vrm1CenterSelection.Surroundings
            {
                hitRadius = entry.joints.Select(j => (float?)j?["hitRadius"] ?? 0f).ToArray(),
                colliders = SimColliders(entry.spring, entry.parentNode, springBone, pose, true, out _),
                fallbackColliders = SimColliders(entry.spring, entry.parentNode, springBone, pose, false, out _)
            });

        private static void Omit(JObject springBone, Entry entry, AvatarReport report)
        {
            entry.spring.Remove();
            report?.Add(Severity.Warning, "VRM1_SPEC_INVALID_INPUT", entry.name,
                "関節の位置・角度制限・当たり判定・PhysBoneの設定のいずれかに数値として正しくない値（NaN・無限大）があるため、この揺れ物を書き出しませんでした。元のボーンとPhysBone・Colliderの設定を確認してください。");
        }

        private static string DescribeDanger(Vrm1CenterSelection.Candidate chosen)
        {
            if (chosen == null) return null;
            int v = Array.FindIndex(chosen.viewers, x => x.danger != null);
            if (v < 0) return null;
            string danger = chosen.viewers[v].danger;
            string kind = danger.StartsWith("overturn", StringComparison.Ordinal) ? "90°を超えて裏返る" : "元の向きへ戻らない、または戻りが遅い";
            string viewer = v == 0 ? "すべてのアプリ"
                : chosen.viewers[v].limits ? "拡張Colliderに非対応のアプリ" : "角度制限や拡張Colliderに非対応のアプリ";
            return $"理由: {kind}、条件: {viewer}、動き: {danger.Substring(danger.LastIndexOf(' ') + 1)}";
        }

        private static Vrm1CenterSelection.Result[] SelectCenters(List<Entry> entries, Vrm1SpecSolution[] solutions, bool[] captured,
            JArray nodes, JObject springBone, VrmExportOptions options, int hipsNode)
        {
            // The hit radii and plane fallbacks are finalized after this step: select with what is written.
            var final = (JObject)springBone.DeepClone();
            StableSpringConversion.FinalizeVrm1SpringColliders(nodes, final, null);
            var finalSprings = (final["springs"] as JArray ?? new JArray()).OfType<JObject>().ToList();
            var springs = (springBone["springs"] as JArray ?? new JArray()).OfType<JObject>().ToList();
            var pose = new SpringRestPose(nodes);
            var around = new Vrm1CenterSelection.Surroundings[entries.Count];
            for (int e = 0; e < entries.Count; e++)
            {
                var entry = entries[e];
                var joints = (JArray)finalSprings[springs.IndexOf(entry.spring)]["joints"];
                var hitRadius = Enumerable.Range(0, entry.chain.Count).Select(i => (float?)joints[i]?["hitRadius"] ?? 0f).ToArray();
                around[e] = Around(entry.spring, entry.parentNode, final, pose, hitRadius, hipsNode);
            }
            var results = new Vrm1CenterSelection.Result[entries.Count];
            _ = Vrm1CenterSelection.FlowProbes;
            // Each chain only reads shared data and writes its own slot, so the order does not matter.
            System.Threading.Tasks.Parallel.For(0, entries.Count, e =>
            {
                var current = solutions[e].parameters;
                results[e] = Vrm1CenterSelection.Select(entries[e].chain, entries[e].source, current, around[e], StiffnessMultiplier(options),
                    !options.springLocomotionSafeCenter, captured[e] ? solutions[e].ReferenceError : (Func<Vrm1SpringParams, float>)null,
                    center => CenterNode(center, entries[e], pose) >= 0);
            });
            LastSelectionDiagnostics = entries.Select((entry, e) =>
                results[e].Diagnostic(entry.name, entry.ids[0], (string)nodes[entry.ids[0]]?["name"], around[e].colliders.Count)).ToList();
            return results;
        }

        /// <summary>What a chain touches, with and without the extended collider extension, for motions of its own
        /// parent and of the hips.</summary>
        internal static Vrm1CenterSelection.Surroundings Around(JObject spring, int parentNode, JObject springBone, SpringRestPose pose,
            float[] hitRadius, int hipsNode)
        {
            var root = spring["joints"]?[0]?["node"];
            bool followsHips = hipsNode >= 0 && root != null && (int)root != hipsNode && pose.IsAncestor(hipsNode, (int)root);
            var around = new Vrm1CenterSelection.Surroundings { hitRadius = hitRadius, colliders = SimColliders(spring, parentNode, springBone, pose, true, out bool extended) };
            if (extended) around.fallbackColliders = SimColliders(spring, parentNode, springBone, pose, false, out _);
            if (!followsHips) return around;
            around.hipsPivot = pose.Matrix(hipsNode).MultiplyPoint3x4(Vector3.zero);
            around.hipsColliders = SimColliders(spring, hipsNode, springBone, pose, true, out _);
            if (extended) around.hipsFallbackColliders = SimColliders(spring, hipsNode, springBone, pose, false, out _);
            return around;
        }

        /// <summary>The colliders of a chain in the written shapes. Those below <paramref name="turningNode"/> turn
        /// with it, every other one with the avatar.</summary>
        internal static List<SimCollider> SimColliders(JObject spring, int turningNode, JObject springBone, SpringRestPose pose,
            bool useExtension, out bool extended)
        {
            extended = false;
            var result = new List<SimCollider>();
            var colliders = springBone["colliders"] as JArray ?? new JArray();
            var groups = springBone["colliderGroups"] as JArray ?? new JArray();
            foreach (int g in (spring["colliderGroups"] as JArray ?? new JArray()).Values<int>())
            {
                if (g < 0 || g >= groups.Count) continue;
                foreach (int c in (groups[g]?["colliders"] as JArray ?? new JArray()).Values<int>())
                {
                    if (c < 0 || c >= colliders.Count) continue;
                    int node = (int?)colliders[c]?["node"] ?? -1;
                    if (node < 0) continue;
                    var extension = ExtendedSpringCollider.Shape(colliders[c]);
                    extended |= extension != null;
                    var shape = useExtension && extension != null ? extension : colliders[c]["shape"];
                    bool turns = turningNode >= 0 && (node == turningNode || pose.IsAncestor(turningNode, node));
                    if (TryRead(shape, pose.Matrix(node), turns ? SimFrame.Parent : SimFrame.AvatarRoot, out var collider))
                        result.Add(collider);
                }
            }
            return result;
        }

        /// <summary>Reads a glTF shape as UniVRM does: the node's scale applies to outer radii only.</summary>
        private static bool TryRead(JToken shape, Matrix4x4 matrix, SimFrame frame, out SimCollider collider)
        {
            collider = default;
            if (shape?["plane"] is JObject plane)
            {
                collider = new SimCollider(SimColliderShape.Plane, frame, matrix.MultiplyPoint3x4(SpringRestPose.Vector(plane["offset"], Vector3.zero)),
                    ExtendedSpringCollider.PlaneNormal(matrix, SpringRestPose.Vector(plane["normal"], Vector3.up)), 0f);
                return true;
            }
            var capsule = shape?["capsule"] as JObject;
            var body = capsule ?? shape?["sphere"] as JObject;
            if (body == null) return false;
            bool inside = (bool?)body["inside"] == true;
            var offset = SpringRestPose.Vector(body["offset"], Vector3.zero);
            collider = new SimCollider(capsule != null ? inside ? SimColliderShape.InsideCapsule : SimColliderShape.Capsule
                    : inside ? SimColliderShape.InsideSphere : SimColliderShape.Sphere,
                frame, matrix.MultiplyPoint3x4(offset), matrix.MultiplyPoint3x4(SpringRestPose.Vector(body["tail"], offset)),
                ((float?)body["radius"] ?? 0f) * (inside ? 1f : SpringRestPose.Scale(matrix)));
            return true;
        }

        /// <summary>The user's stiffness slider (advanced), applied on top of the fitted values and judged with them; 1 = the fit as is.</summary>
        internal static float StiffnessMultiplier(VrmExportOptions options) =>
            options == null || float.IsNaN(options.stiffnessScale) ? 1f : Mathf.Clamp(options.stiffnessScale, 0f, 10f);

        /// <summary>The node that the file names as the center, or -1 when it names none (World). A chain that starts at
        /// the top of the hierarchy has nothing above it.</summary>
        private static int CenterNode(SimFrame center, Entry entry, SpringRestPose pose)
        {
            int node = center == SimFrame.Parent ? entry.parentNode
                : center == SimFrame.AvatarRoot ? Vrm0SpecSecondaryAnimation.TopAncestor(pose, entry.ids[0]) : -1;
            return entry.ids.Contains(node) ? -1 : node;
        }

        private static void Write(Entry entry, Vrm1SpringParams p, SpringRestPose pose)
        {
            for (int i = 0; i < entry.chain.Count; i++)
            {
                var joint = (JObject)entry.joints[i];
                joint["stiffness"] = p.stiffness[i];
                joint["dragForce"] = p.drag[i];
                joint["gravityPower"] = p.gravityPower[i];
                joint["gravityDir"] = new JArray(p.gravityDir.x, p.gravityDir.y, p.gravityDir.z);
            }
            int center = CenterNode(p.center, entry, pose);
            if (center < 0) entry.spring.Remove("center");
            else entry.spring["center"] = center;
        }

        private static bool Report(AvatarReport report, Entry entry, Vrm1SpecSolution s)
        {
            string metrics = string.Format(CultureInfo.InvariantCulture,
                "{0}; 軌道RMSE {1:0.0}%、平衡角誤差 {2:0.0}°、制限超過 {3:0.0}°（一律係数の損失 {4:0.####} → 出力値 {5:0.####}）。",
                s.parameters, s.trajectoryRmse * 100f, s.equilibriumErrorDegrees, s.maxLimitViolationDegrees, s.uniformLoss, s.loss);
            report?.Add(Severity.Info, "VRM1_SPEC_CHAIN_FIT", entry.name, "出力した値と参照軌道の一致: " + metrics);
            bool warn = s.trajectoryRmse > QaRmse || s.equilibriumErrorDegrees > QaEquilibriumDegrees ||
                        s.maxLimitViolationDegrees > QaLimitDegrees;
            if (warn)
                report?.Add(Severity.Warning, "VRM1_SPEC_QA", entry.name,
                    "VRM 1.0の表現範囲では揺れを十分に再現できませんでした（目安: RMSE 8%・平衡角 3°・制限超過 5° 以下）。" + metrics);
            return warn;
        }

        internal static void Strip(JObject springBone)
        {
            foreach (var spring in (springBone?["springs"] as JArray ?? new JArray()).OfType<JObject>())
            {
                spring.Remove(Vrm0SpecSecondaryAnimation.SpringProperty);
                foreach (var joint in (spring["joints"] as JArray ?? new JArray()).OfType<JObject>())
                {
                    joint.Remove(Vrm0SpecSecondaryAnimation.JointProperty);
                    joint.Remove(SpringGravityPrebend.PendingFalloffProperty);
                }
            }
        }
    }
}
