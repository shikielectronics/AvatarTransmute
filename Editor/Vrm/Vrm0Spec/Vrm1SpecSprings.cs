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
    /// VRMC_springBone_limit stay as written by PhysBoneAdapter; the fit simulates those limits.
    /// </summary>
    internal static class Vrm1SpecSprings
    {
        internal const string LimitExtension = "VRMC_springBone_limit";
        internal const float QaRmse = 0.08f, QaEquilibriumDegrees = 3f, QaLimitDegrees = 5f;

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
            if (springBone == null || !UltraEnabled(options)) return request;
            string sdk = PhysBoneLiveCapture.SdkFingerprint();
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in Collect(nodes, springBone, out var pose))
            {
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
        internal static void Apply(JArray nodes, JObject springBone, VrmExportOptions options, AvatarReport report)
        {
            if (springBone == null) return;
            try
            {
                if (Enabled(options) && nodes != null) Fit(nodes, springBone, options, report);
            }
            finally
            {
                Strip(springBone);
            }
        }

        private static void Fit(JArray nodes, JObject springBone, VrmExportOptions options, AvatarReport report)
        {
            var entries = Collect(nodes, springBone, out var pose);
            bool ultra = UltraEnabled(options);
            string sdk = ultra ? PhysBoneLiveCapture.SdkFingerprint() : null;
            int liveChains = 0, liveMissing = 0, qa = 0;
            foreach (var entry in entries)
            {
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
                var solution = Vrm1SpecConverter.Solve(entry.chain, entry.source, entry.limits, reference: reference, locomotionSafe: options.springLocomotionSafeCenter);
                if (ultra) { if (misses == 0 && hits > 0) liveChains++; else liveMissing++; }
                Write(entry, solution.parameters, pose, StiffnessMultiplier(options));
                if (solution.locomotionGuarded)
                    report?.Add(Severity.Info, "VRM1_SPEC_LOCOMOTION_GUARD", entry.name,
                        "歩行・ジャンプ時のルート並進による貫通・捲れを防ぐため、center・係数・減衰・重力を安全側に補正しました。");
                if (Report(report, entry, solution)) qa++;
            }
            report?.Add(Severity.Info, "VRM1_SPEC_SUMMARY", "",
                $"VRM1揺れ物変換（{(ultra ? "Ultra" : "通常")}）: PhysBone由来 {entries.Count} チェーンの係数をJointごとに同定しました（QA警告 {qa} 件）。" +
                "係数は60fps基準です。PhysBoneの insideBounds / Stretch・Squish / Grab・Pose はVRM 1.0で再現できません。");
            if (ultra)
            {
                report?.Add(Severity.Info, "VRM1_ULTRA_SUMMARY", "",
                    $"Ultraモード: {liveChains} チェーンを実機PhysBoneの採取軌道で同定しました。");
                if (liveMissing > 0)
                    report?.Add(Severity.Warning, "VRM1_ULTRA_FALLBACK", "",
                        $"Ultraモード: {liveMissing} チェーンは実機採取結果がないため、通常モードの参照ソルバーで同定しました（同期書き出し・プレビュー・採取失敗時）。");
            }
        }

        /// <summary>The user's stiffness slider (advanced), applied on top of the fitted values; 1 = the fit as is.</summary>
        internal static float StiffnessMultiplier(VrmExportOptions options) =>
            options == null || float.IsNaN(options.stiffnessScale) ? 1f : Mathf.Clamp(options.stiffnessScale, 0f, 10f);

        private static void Write(Entry entry, Vrm1SpringParams p, SpringRestPose pose, float stiffnessMultiplier = 1f)
        {
            for (int i = 0; i < entry.chain.Count; i++)
            {
                var joint = (JObject)entry.joints[i];
                joint["stiffness"] = p.stiffness[i] * stiffnessMultiplier;
                joint["dragForce"] = p.drag[i];
                joint["gravityPower"] = p.gravityPower[i];
                joint["gravityDir"] = new JArray(p.gravityDir.x, p.gravityDir.y, p.gravityDir.z);
            }
            int center = -1;
            if (p.center == SimFrame.Parent) center = entry.parentNode;
            else if (p.center == SimFrame.AvatarRoot) center = Vrm0SpecSecondaryAnimation.TopAncestor(pose, entry.ids[0]);
            if (center < 0 || entry.ids.Contains(center)) entry.spring.Remove("center");
            else entry.spring["center"] = center;
        }

        private static bool Report(AvatarReport report, Entry entry, Vrm1SpecSolution s)
        {
            string metrics = string.Format(CultureInfo.InvariantCulture,
                "{0}; 軌道RMSE {1:0.0}%、平衡角誤差 {2:0.0}°、制限超過 {3:0.0}°（一律係数の損失 {4:0.####} → Jointごと {5:0.####}）。",
                s.parameters, s.trajectoryRmse * 100f, s.equilibriumErrorDegrees, s.maxLimitViolationDegrees, s.uniformLoss, s.loss);
            report?.Add(Severity.Info, "VRM1_SPEC_CHAIN_FIT", entry.name, "参照軌道との一致で同定: " + metrics);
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
