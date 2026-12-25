using System;
using System.Collections.Generic;
using System.Linq;
using AvatarTransmute.ThirdParty.Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace AvatarTransmute
{
    internal static class PhysBoneAdapter
    {
        private static readonly string[] FingerBoneTokens = { "Thumb", "Index", "Middle", "Ring", "Little" };

        internal static int GetOrAddCollider(JArray colliders, JObject data, Dictionary<string, int> indexByJson)
        {
            if (indexByJson.Count < colliders.Count)
            {
                for (int i = indexByJson.Count; i < colliders.Count; i++)
                {
                    string existingKey = colliders[i].ToString(AvatarTransmute.ThirdParty.Newtonsoft.Json.Formatting.None);
                    if (!indexByJson.ContainsKey(existingKey)) indexByJson[existingKey] = i;
                }
            }
            string key = data.ToString(AvatarTransmute.ThirdParty.Newtonsoft.Json.Formatting.None);
            if (indexByJson.TryGetValue(key, out int existing)) return existing;
            int index = colliders.Count;
            colliders.Add(data);
            indexByJson[key] = index;
            return index;
        }

        public static JObject Write(GameObject root, Dictionary<Transform, int> ids, JArray nodes,
                                    VrmExportOptions options, AvatarReport report)
        {
            var springs = new JArray();
            var springSources = new Dictionary<JObject, (PhysicsSource Source, int? AttachmentNode)>();
            var colliders = new JArray();
            var colliderIndexByJson = new Dictionary<string, int>(StringComparer.Ordinal);
            var groups = new JArray();
            var colliderMap = new Dictionary<Component, int>();
            var sourceColliderAnchors = new Dictionary<int, Transform>();
            var sourceColliderComponents = new Dictionary<int, Component>();
            var used = new HashSet<Transform>();
            var fixedRoots = new List<Transform>();
            int unfixedChains = 0;
            bool omittedNoTail = false;
            var sourceRest = new SpringRestPose(nodes);
            // Chain lengths below are measured in output node space, so the Hips->Head rule
            // length must use the same space. A scaled outer parent then scales both equally.
            float hipsHeadDistance = HipsHeadDistance(root, ids, sourceRest);
            var skinInfluence = BuildSkinInfluence(root);
            var phys = PhysicsSource.Read(root, report);
            PhysicsSource.AddManual(root, phys, options, report);
            if (options.autoSpringUnassignedHair)
                AddUnassignedHair(root, phys, skinInfluence, report);
            PhysicsSource.AddGlobalColliders(root, phys, report);
            SpringCollisionAssigner.ValidateBindings(root, phys, options);
            if (options.preserveSourceColliders)
                PreserveSourceColliders(root, ids, colliders, colliderIndexByJson, groups, colliderMap, sourceColliderAnchors,
                    sourceColliderComponents, report);
            var gravityPolicies = options.springCollisions
                .Where(b => b.suppressGravity || b.overrideGravity)
                .Select(b => new { binding = b, root = AvatarIds.Resolve(root.transform, b.rootId) })
                .Where(x => x.root)
                .Select(x => (x.binding, x.root, depth: HierarchyDepth(x.root, root.transform)))
                .OrderByDescending(x => x.depth)
                .ToArray();
            var sourceDiagnostics = new AvatarReport();
            foreach (var source in phys)
            {
                var component = source.component;
                var start = source.root;
                var gravityPolicy = gravityPolicies
                    .FirstOrDefault(x => start == x.root || start.IsChildOf(x.root));
                bool suppressGravity = gravityPolicy.binding != null && gravityPolicy.binding.suppressGravity;
                bool overrideGravity = gravityPolicy.binding != null && !suppressGravity && gravityPolicy.binding.overrideGravity;
                float gravityOverride = overrideGravity ? gravityPolicy.binding.gravityOverride : 0f;
                if (suppressGravity)
                    report.Add(Severity.Info, "SPRING_GRAVITY_SUPPRESSED", AvatarIds.Label(root.transform, start),
                        "この起点の重力だけを0にしました。半径カーブ・硬さ・減衰・除外ボーン・コライダーは保持します。");
                else if (overrideGravity)
                    report.Add(Severity.Info, "SPRING_GRAVITY_OVERRIDDEN", AvatarIds.Label(root.transform, start),
                        $"この起点以下のVRM重力を {gravityOverride:F3} に上書きします（＋は下方向、−は上方向）。元の半径・硬さ・減衰・コライダーは保持します。");
                var groupIndices = new JArray();
                var thisColliders = SpringCollisionAssigner.Apply(root, source, ids, colliders, options, report, out bool protectJoints);
                var thisOrigins = new Dictionary<int, ColliderOrigin>();
                foreach (var token in thisColliders) thisOrigins[(int)token] = ColliderOrigin.Auto;
                ConversionDiagnostics.Physics(source, sourceDiagnostics);
                ConversionDiagnostics.ColliderAssignment(source, sourceDiagnostics);
                // Immobile diagnostics depend on the final center. Keep the other source diagnostics.
                bool writesVrm1Limits = options.vrmVersion == VrmSpecVersion.Vrm1 && source.IsVrc &&
                    source.limitType != PhysBoneLimitType.None;
                report.findings.AddRange(sourceDiagnostics.findings.Where(finding =>
                    (finding.code != "PHYSICS_SETTING_NOT_REPRODUCED" ||
                     !finding.message.StartsWith("immobile=", StringComparison.Ordinal)) &&
                    (!writesVrm1Limits || finding.code != "PHYSICS_MODE_APPROXIMATION" ||
                     !finding.message.StartsWith("limitType=", StringComparison.Ordinal))));
                sourceDiagnostics.findings.Clear();
                if (!ids.ContainsKey(start))
                    throw new InvalidOperationException("揺れ物のルートが出力ノードにありません。");
                var parent = start.parent;
                int? attachmentNode = parent && ids.TryGetValue(parent, out int node) ? node : (int?)null;
                var ignored = new HashSet<Transform>(source.ignored);
                foreach (var other in phys.Where(s => s != source))
                    if (other.root != start && other.root.IsChildOf(start)) ignored.Add(other.root);
                int multi = source.multi;
                float radiusScale = PhysicsSource.RadiusScale(root.transform, start);
                if (float.IsNaN(radiusScale) || float.IsInfinity(radiusScale) || radiusScale <= 0)
                    throw new InvalidOperationException("揺れ物のScaleが不正です: " + start.name);
                if (Mathf.Abs(radiusScale - 1) > 0.00001f)
                    report.Add(Severity.Info, "PHYSICS_RADIUS_SCALED", start.name,
                        $"ルートのモデル空間倍率{radiusScale:G5}を接触半径に反映しました。TransformのScaleは保持します。");
                var chains = new List<List<Transform>>();
                Split(start, new List<Transform>(), chains, ignored, multi);
                if (chains.Count == 0)
                {
                    unfixedChains++;
                    report.Add(Severity.Error, "PHYSICS_SOURCE_NO_CHAINS", AvatarIds.Label(root.transform, start),
                        $"元PhysBone {component.name} からチェーンを作れません。root active={start.gameObject.activeInHierarchy}, ignored={ignored.Contains(start)}。揺れものを欠落させたまま出力しません。");
                    continue;
                }
                report.Add(Severity.Info, "PHYSICS_SOURCE_CHAIN_COUNT", AvatarIds.Label(root.transform, start),
                    $"元PhysBone {component.name}: チェーン{chains.Count}本、節{chains.Sum(c => c.Count)}個。最終Spring名と照合してください。");
                for (int slot = 0; slot < source.colliders.Count; slot++)
                {
                    var col = source.colliders[slot];
                    var origin = source.OriginAt(slot);
                    if (!col || !AvatarAnalyzer.IsEnabled(col))
                    {
                        report.Add(Severity.Warning, "SOURCE_COLLIDER_UNAVAILABLE", start.name,
                            !col ? "元PhysBoneのCollider参照にNone/Missingがあります。" : "元Colliderが無効です: " + col.name);
                        continue;
                    }
                    if (!colliderMap.TryGetValue(col, out int index))
                    {
                        JObject data;
                        try { data = Collider(col, ids, root.transform, report); }
                        catch (Exception exception)
                        {
                            report.Add(Severity.Warning, "SOURCE_COLLIDER_SKIPPED", start.name,
                                $"不正なCollider {col.name} をスキップしました: {exception.Message}");
                            continue;
                        }
                        if (data == null)
                        {
                            report.Add(Severity.Warning,"SOURCE_COLLIDER_UNSUPPORTED",start.name,
                                "元Colliderの形状をVRMへ移植できません: " + col.name);
                            continue;
                        }
                        if (options.preserveSourceColliders) data["transmuteSourceCollider"] = true;
                        index = GetOrAddCollider(colliders, data, colliderIndexByJson);
                        colliderMap[col] = index;
                        if (options.preserveSourceColliders && !sourceColliderAnchors.ContainsKey(index))
                            sourceColliderAnchors[index] = ColliderAnchor(col);
                    }
                    if (!thisColliders.Any(x => (int)x == index))
                        thisColliders.Add(index);
                    if (!thisOrigins.TryGetValue(index, out var existingOrigin) ||
                        OriginPriority(origin) > OriginPriority(existingOrigin))
                        thisOrigins[index] = origin;
                }
                report.Add(Severity.Info,"SOURCE_COLLIDER_BINDINGS",start.name,
                    $"参照候補{source.colliders.Count}件（明示+Global+手動） → 変換直後の割当{thisColliders.Count}件。出所: " +
                    string.Join(" / ", thisColliders.Values<int>().GroupBy(i =>
                            thisOrigins.TryGetValue(i, out var o) ? o : ColliderOrigin.Auto)
                        .OrderByDescending(g => OriginPriority(g.Key))
                        .Select(g => $"{g.Key} {g.Count()}件")) + "。");
                if (thisOrigins.Values.Count(o => o == ColliderOrigin.Auto) > 0)
                    report.Add(Severity.Info, "COLLIDER_AUTO_ASSIGNED", start.name,
                        $"自動生成した身体コライダー{thisOrigins.Values.Count(o => o == ColliderOrigin.Auto)}件を割り当てました。元の明示・Global参照とは出所を分けて記録します。");
                // Keep the origin per collider, not per node. A node can carry several colliders
                // with different shapes/origins, and collapsing them by node would make an
                // explicit reference keep the global/auto collider on the same node. The key is
                // the collider's node plus its serialized shape, so it survives index reuse and
                // ClusterOutputPolicy's index remapping without tracking array positions.
                var originMap = new JObject();
                foreach (int index in thisColliders.Values<int>())
                {
                    var colliderOrigin = thisOrigins.TryGetValue(index, out var o) ? o : ColliderOrigin.Auto;
                    originMap[StableSpringConversion.ColliderOriginKey((JObject)colliders[index])] =
                        colliderOrigin.ToString();
                }
                if (thisColliders.Count > 0)
                {
                    groupIndices.Add(groups.Count);
                    groups.Add(
                        new JObject { ["name"] = component.name, ["colliders"] = thisColliders });
                }
                var endpoint = source.endpoint;
                foreach (var chain in chains)
                {
                    if (chain.Count == 0)
                        continue;
                    var last = chain[chain.Count - 1];
                    Vector3 syntheticTail = Vector3.zero;
                    Transform nested = null;
                    if (endpoint.sqrMagnitude > 1e-12f && (last.childCount == 0 || chain.Count == 1))
                        syntheticTail = endpoint;
                    else if (chain.Count == 1)
                    {
                        nested = FindNearestNestedRoot(source, phys, last);
                        if (nested) syntheticTail = last.InverseTransformPoint(nested.position);
                    }
                    bool hasSyntheticTail = syntheticTail.sqrMagnitude > 1e-12f;
                    int activeJoints = ActiveJoints(chain.Count, hasSyntheticTail);
                    var restPoints = new Vector3[activeJoints + 1];
                    for (int i = 0; i < chain.Count; i++)
                        restPoints[i] = sourceRest.Matrix(ids[chain[i]]).MultiplyPoint3x4(Vector3.zero);
                    if (hasSyntheticTail)
                    {
                        var gltfTail = new Vector3(-syntheticTail.x, syntheticTail.y, syntheticTail.z);
                        restPoints[activeJoints] = sourceRest.Matrix(ids[last]).MultiplyPoint3x4(gltfTail);
                    }
                    float collisionRadiusScale = options.vrmVersion == VrmSpecVersion.Vrm1
                        ? CollisionHitRadiusScale(source.IsVrc, source.limitType, activeJoints)
                        : 1f;
                    // Keep explicitly bound or potentially contacting chains eligible for collision export.
                    // VRM0 limits are classified later from their exported rest axes, including rotation offsets.
                    string fixedReason = thisColliders.Count == 0 && !protectJoints && !overrideGravity
                        ? StableSpringConversion.FixedReason(source, activeJoints, chain.Count, IsStraight(restPoints),
                            options, options.vrmVersion != VrmSpecVersion.Vrm0 || source.limitType == PhysBoneLimitType.None)
                        : null;
                    if (fixedReason != null)
                    {
                        fixedRoots.Add(chain[0]);
                        report.Add(Severity.Info, "SPRING_CHAIN_FIXED", AvatarIds.Label(root.transform, chain[0]),
                            $"固定判定の根拠は {fixedReason} です。このチェーンのSpringを出力から除外します。");
                        continue;
                    }
                    unfixedChains++;
                    if (chain.Any(t => used.Contains(t)))
                        throw new InvalidOperationException(
                            "PhysBoneの制御ボーンが重複しています: " + component.name);
                    // Expanded hit radii must not create a new rest-pose overlap. Regular
                    // sphere/capsule colliders are fitted later; extended shapes pass through,
                    // so cap every joint against every collider the chain references.
                    float[] collisionHitRadii = collisionRadiusScale > 1f
                        ? CollisionHitRadii(source, chain, activeJoints, restPoints, colliders,
                            thisColliders, sourceRest, radiusScale, collisionRadiusScale, options)
                        : null;
                    var joints = new JArray();
                    float length = 0;
                    float chainLength = 0;
                    for (int i = 0; i < activeJoints; i++)
                        chainLength += Vector3.Distance(restPoints[i], restPoints[i + 1]);
                    for (int i = 0; i < chain.Count; i++)
                    {
                        var t = chain[i];
                        used.Add(t);
                        float fraction = StableSpringConversion.JointFraction(i, chain.Count);
                        if (i < activeJoints) length = Vector3.Distance(restPoints[i], restPoints[i + 1]);
                        Vector3? restDir = i < activeJoints ? (Vector3?)(restPoints[i + 1] - restPoints[i]) : null;
                        StableSpringConversion.Parameters(source, fraction, length, attachmentNode.HasValue, options,
                            restDir, chainLength, hipsHeadDistance,
                            out float stiffness, out float drag, out float gravity);
                        if (suppressGravity) gravity = 0;
                        else if (overrideGravity) gravity = gravityOverride;
                        float originalHitRadius = Mathf.Max(0, source.Curve("radius", fraction, options)) * radiusScale;
                        float hitRadius = collisionHitRadii != null
                            ? collisionHitRadii[i]
                            : originalHitRadius * collisionRadiusScale;
                        var joint = new JObject { ["node"] = ids[t],
                                                  ["hitRadius"] = hitRadius,
                                                  ["stiffness"] = stiffness,
                                                  ["dragForce"] = drag,
                                                  ["gravityPower"] = Mathf.Abs(gravity),
                                                  ["gravityDir"] =
                                                      new JArray(0, gravity < 0 ? 1 : -1, 0) };
                        if (collisionHitRadii != null && originalHitRadius > 0f &&
                            hitRadius > originalHitRadius + 1e-7f)
                        {
                            // Keep the final pass able to identify expansions after chain merging.
                            joint[StableSpringConversion.OriginalHitRadiusProperty] = originalHitRadius;
                            joint[StableSpringConversion.ExpandedHitRadiusProperty] = collisionRadiusScale;
                        }
                        if (options.vrmSpringGravityFalloffPrebend && source.IsVrc && i < activeJoints)
                            joint[SpringGravityPrebend.PendingFalloffProperty] = source.GravityFalloffAt(fraction);
                        // VRM 0.x reads the limit from the Normal/Ultra joint data instead.
                        if (source.IsVrc && source.limitType != PhysBoneLimitType.None &&
                            options.vrmVersion == VrmSpecVersion.Vrm1)
                            joint[Vrm1SpringLimitWriter.PendingProperty] = CreatePendingLimit(source, fraction);
                        if (Vrm.Vrm0Spec.Vrm1SpecSprings.WritesSpecData(options) && source.IsVrc)
                            joint[Vrm.Vrm0Spec.Vrm0SpecSecondaryAnimation.JointProperty] =
                                Vrm.Vrm0Spec.Vrm0SpecSecondaryAnimation.JointData(source, fraction, originalHitRadius, options);
                        joints.Add(joint);
                    }
                    if (hasSyntheticTail)
                    {
                        AppendSyntheticEndpoint(nodes, ids[last],
                            last.name + (nested ? "_TransmuteNestedEnd" : "_TransmuteEnd"), syntheticTail, joints);
                        if (nested)
                            report.Add(Severity.Info, "SPRING_NESTED_ENDPOINT_SYNTHESIZED", component.name,
                                $"入れ子PhysBone {nested.name} の起点位置を仮想Tailとして追加し、単独Jointだった親チェーン {last.name} の揺れを保持します。");
                    }
                    if (joints.Count < 2)
                    {
                        omittedNoTail = true;
                        report.Add(Severity.Warning, "SPRING_NO_TAIL", component.name,
                                   "末端がない単独ボーンを省略しました。");
                        continue;
                    }
                    var spring = new JObject { ["name"] = component.name + "_" + springs.Count,
                                               ["joints"] = joints,
                                               ["transmuteAutoClothDisabled"] = source.manual != null,
                                               ["transmuteDrapeDisabled"] = source.manual != null || suppressGravity || overrideGravity };
                    if (Vrm.Vrm0Spec.Vrm1SpecSprings.WritesSpecData(options) && source.IsVrc)
                        spring[Vrm.Vrm0Spec.Vrm0SpecSecondaryAnimation.SpringProperty] =
                            Vrm.Vrm0Spec.Vrm0SpecSecondaryAnimation.SpringData(source);
                    if (options.vrmVersion == VrmSpecVersion.Vrm0)
                    {
                        double terminalWeight = 0;
                        skinInfluence.TryGetValue(last, out terminalWeight);
                        spring["transmuteTerminalTipVisible"] = !hasSyntheticTail && terminalWeight > 1e-6;
                    }
                    if (options.targetPlatform == TargetPlatform.Cluster)
                    {
                        spring["transmuteManual"] = source.manual != null;
                        spring["transmuteProtected"] = protectJoints;
                        spring["transmuteInfluence"] = ChainInfluence(chain, skinInfluence);
                    }
                    if (groupIndices.Count > 0)
                    {
                        spring["colliderGroups"] = groupIndices.DeepClone();
                        spring["transmuteColliderOrigins"] = originMap.DeepClone();
                    }
                    springs.Add(spring);
                    springSources.Add(spring, (source, attachmentNode));
                }
                string limitMessage = options.vrmVersion == VrmSpecVersion.Vrm1
                    ? "VRM 1.0の角度制限はVRMC_springBone_limitで出力しますが、未対応アプリでは適用されません。VRM 0.xの角度制限、"
                    : "角度制限・";
                report.Add(Severity.Warning, "PHYSBONE_APPROXIMATION", component.name,
                           (source.advanced ? "Pull/Momentum/Stiffness/" : "Pull/Spring/") +
                               "Gravityを近似変換しました。" + limitMessage +
                               "掴み・伸縮・ワールドや他アバターのGlobal衝突は移植しません（同一アバター内で許可されたGlobal Colliderは追加します）。カーブは各チェーンの節番号で評価します。");
                if (multi == 2)
                    report.Add(Severity.Warning, "MULTICHILD_AVERAGE", component.name,
                               "Averageは根の平均運動を再現できないため、分岐点を固定する形に近似" +
                               "しました。");
            }
            if (options.autoClothingBodyColliders && sourceColliderAnchors.Count > 0)
                AssignSourceBodyColliders(root, ids, springs, colliders, groups, sourceColliderAnchors,
                    sourceColliderComponents, springSources, report);
            if (options.targetPlatform == TargetPlatform.Cluster && options.vrmVersion == VrmSpecVersion.Vrm1) ClusterOutputPolicy.ReduceSprings(springs, colliders, groups, report, true);
            SpringRestPose postBuildRest = null;
            if (options.softenShortAccessorySprings)
            {
                postBuildRest ??= new SpringRestPose(nodes);
                AccessorySpringResponse.Apply(springs, (a, b) =>
                    (postBuildRest.Matrix(a).MultiplyPoint3x4(Vector3.zero) - postBuildRest.Matrix(b).MultiplyPoint3x4(Vector3.zero)).magnitude, report);
            }
            if (options.drapeLongFingerRibbons)
            {
                postBuildRest ??= new SpringRestPose(nodes);
                var animator = root.GetComponent<Animator>();
                var fingers = new List<Transform>();
                if (animator && animator.isHuman)
                    for (int bone = 0; bone < (int)HumanBodyBones.LastBone; bone++)
                    {
                        var humanBone = (HumanBodyBones)bone;
                        string boneName = humanBone.ToString();
                        if (!FingerBoneTokens.Any(boneName.Contains)) continue;
                        var finger = animator.GetBoneTransform(humanBone);
                        if (finger) fingers.Add(finger);
                    }
                var transforms = ids.ToDictionary(pair => pair.Value, pair => pair.Key);
                AccessorySpringResponse.ApplyRibbonDrape(springs, (a, b) =>
                    (postBuildRest.Matrix(a).MultiplyPoint3x4(Vector3.zero) - postBuildRest.Matrix(b).MultiplyPoint3x4(Vector3.zero)).magnitude,
                    node => transforms.TryGetValue(node, out var transform) && fingers.Any(finger => transform == finger || transform.IsChildOf(finger)), report);
            }
            if(options.preserveNecktieShape)
                NecktieSpringPolicy.Apply(springs,report);
            foreach (JObject spring in springs) spring.Remove("transmuteDrapeDisabled");
            if (springs.Count > 0)
                {
                    var clothingColliders=options.autoClothingBodyColliders
                        ? ClothingCollisionPreparation.Apply(root,ids,nodes,springs,colliders,groups,report,options.vrmVersion) : new HashSet<int>();
                    var skirtColliders = options.autoFitSkirtCollisions
                        ? SkirtCollisionPreparation.Apply(root, ids, nodes, springs, colliders, groups, report, options.vrmVersion) : null;
                    if(skirtColliders!=null)clothingColliders.UnionWith(skirtColliders);
                    StableSpringConversion.Finish(nodes, springs, colliders, groups, ids[root.transform], report, clothingColliders,
                        springSources, options.springCenterAtAvatarRoot, options.vrmVersion, hipsHeadDistance);
            }
            foreach (JObject spring in springs) spring.Remove("transmuteAutoClothDisabled");
            foreach (JObject spring in springs)
            {
                var finalGroups = spring["colliderGroups"] as JArray ?? new JArray();
                int finalCount = finalGroups.Values<int>().SelectMany(g => ((JArray)groups[g]["colliders"]).Values<int>()).Distinct().Count();
                string finalName=(string)spring["name"]??"";
                report.Add(Severity.Info,"FINAL_SPRING_COLLIDER_BINDINGS",finalName,
                    $"最終Spring衝突割当 {finalCount}件（VRM0グループ変換前）。");
                string normalized=finalName.ToLowerInvariant();
                bool lowerClothing=SkirtCollisionPolicy.IsSkirt(normalized) || ContainsAny(normalized,
                    "pants","trouser","shorts","stocking","sock","shoe","boot","ankle","legwear","garter",
                    "裾","ズボン","靴下","靴","足飾り");
                if(lowerClothing && finalCount==0)
                    report.Add(Severity.Warning,"LOWER_CLOTHING_COLLIDER_MISSING",finalName,
                        "脚・足元の衣装Springに有効なColliderを割り当てられませんでした。『衣装の不足Collider補完』を有効にし、元アバターのHumanoid脚ボーンとVRC/Portable Colliderを確認してください。出力は継続します。");
            }
            report?.Add(Severity.Info, "SPRING_OUTPUT_SUMMARY", "",
                $"揺れもの変換: Physics source {phys.Count}件 → Spring chain {springs.Count}件 / Collider {colliders.Count}件 / ColliderGroup {groups.Count}件。");
            if (options.vrmVersion == VrmSpecVersion.Vrm0 && fixedRoots.Count > 0 && springs.Count > 0)
            {
                postBuildRest ??= new SpringRestPose(nodes);
                foreach (var fixedRoot in fixedRoots)
                    if (springs.Any(spring => postBuildRest.IsAncestor((int)spring["joints"][0]["node"], ids[fixedRoot])))
                        report.Add(Severity.Warning, "SPRING_FIXED_NESTED_VRM0", AvatarIds.Label(root.transform, fixedRoot),
                            "VRM 0.xは親Springの配下を再帰的に制御するため、この固定チェーンが親と同じ設定で揺れる場合があります。");
            }
            if (omittedNoTail && HasAdoAppliedMarker(root))
                report.Add(Severity.Warning, "SPRING_NO_TAIL_ADO_MARKER", root.name,
                    "SHIKI.ADO.AdoAppliedMarker が付いたアバターで末端のない PhysBone を省略しました。" +
                    "旧版の Avatar Dynamics Optimizer で末端骨が失われた可能性があります。最適化前のアバターから適用し直してください。");
            if (springs.Count == 0)
            {
                if (options.vrmVersion == VrmSpecVersion.Vrm0 && phys.Count > 0 &&
                    (fixedRoots.Count == 0 || unfixedChains > 0))
                    throw new InvalidOperationException(
                        $"VRM 0.xへ変換可能なSpring chainが0件です（Physics source {phys.Count}件）。揺れもの無しのVRMを誤って出力しないため停止しました。SPRING_NO_TAIL等のレポートを確認してください。");
                if (colliders.Count == 0) return null;
            }
            var result = new JObject { ["specVersion"] = "1.0" };
            if (springs.Count > 0) result["springs"] = springs;
            if (colliders.Count > 0)
                result["colliders"] = colliders;
            if (groups.Count > 0)
                result["colliderGroups"] = groups;
            if (options.vrmVersion == VrmSpecVersion.Vrm1)
            {
                Vrm1SpringBoneMerger.Apply(result, nodes, options, report);
                var vrm1FallbackSpecs = options.vrm1LimitColliderFallback
                    ? SpringLimitColliderBuilder.CapturePendingSpecs(springs, Vrm1SpringLimitWriter.PendingProperty)
                    : null;
                Vrm1SpringLimitWriter.Apply(result, nodes, report, options.vrmVersion);
                if (vrm1FallbackSpecs != null)
                    SpringLimitColliderBuilder.ApplyVrm1ExtendedColliderFallback(result, nodes, vrm1FallbackSpecs, report);
            }
            // Keep the private preservation marker through every compaction pass, then remove it
            // before serializing the public VRM extension.
            foreach (JObject collider in colliders) collider.Remove("transmuteSourceCollider");
            // Keep the original-radius markers until the final export stage. VRM 1.0's rest pose
            // still changes after this call (SpringGravityPrebend) and its fallback spheres are
            // written later, so VrmExporter runs the last check against that final data. VRM 0.x
            // keeps them until Vrm0Compatibility captures the group-average radius.
            StableSpringConversion.FinalizeRestrictedHitRadii(result, nodes, report, keepMarkers: true,
                version: options.vrmVersion, checkPlaneFallbacks: options.vrmVersion != VrmSpecVersion.Vrm1);
            return result;
        }

        private static bool HasAdoAppliedMarker(GameObject root) =>
            root && root.GetComponentsInChildren<Component>(true)
                .Any(c => c && c.GetType().FullName == "SHIKI.ADO.AdoAppliedMarker");

        private static float HipsHeadDistance(GameObject root, Dictionary<Transform, int> ids,
            SpringRestPose pose)
        {
            var animator = root.GetComponent<Animator>();
            if (!animator || !animator.avatar || !animator.avatar.isHuman) return 0f;
            var hips = animator.GetBoneTransform(HumanBodyBones.Hips);
            var head = animator.GetBoneTransform(HumanBodyBones.Head);
            return HipsHeadDistance(hips, head, ids, pose);
        }

        internal static float HipsHeadDistance(Transform hips, Transform head,
            Dictionary<Transform, int> ids, SpringRestPose pose)
        {
            if (!hips || !head || !ids.TryGetValue(hips, out int hipsNode) ||
                !ids.TryGetValue(head, out int headNode)) return 0f;
            var hipsPosition = pose.Matrix(hipsNode).MultiplyPoint3x4(Vector3.zero);
            var headPosition = pose.Matrix(headNode).MultiplyPoint3x4(Vector3.zero);
            return Vector3.Distance(hipsPosition, headPosition);
        }

        private enum BodyRegion { None, Torso, LeftArm, RightArm, LeftLeg, RightLeg }

        private static void PreserveSourceColliders(GameObject avatar, Dictionary<Transform, int> ids,
            JArray colliders, Dictionary<string, int> colliderIndexByJson, JArray groups, Dictionary<Component, int> colliderMap,
            Dictionary<int, Transform> anchors, Dictionary<int, Component> components, AvatarReport report)
        {
            var kept = new JArray(); int supported = 0, unsupported = 0;
            foreach (var component in avatar.GetComponentsInChildren<Component>(true))
            {
                if (!component || !AvatarAnalyzer.IsEnabled(component)) continue;
                if (component.GetType().Name != "VRCPhysBoneCollider" &&
                    component.GetType().FullName != PhysicsSource.PortableCollider) continue;
                JObject data;
                try { data = Collider(component, ids, avatar.transform, report); }
                catch (InvalidOperationException exception)
                {
                    unsupported++;
                    report.Add(Severity.Warning, "SOURCE_COLLIDER_REGISTRY_SKIPPED", component.name,
                        "未参照Colliderを保持できません: " + exception.Message);
                    continue;
                }
                if (data == null) { unsupported++; continue; }
                data["transmuteSourceCollider"] = true;
                int index = GetOrAddCollider(colliders, data, colliderIndexByJson);
                colliderMap[component] = index;
                if (!anchors.ContainsKey(index)) anchors[index] = ColliderAnchor(component);
                components[index] = component;
                if (!kept.Values<int>().Contains(index)) kept.Add(index);
                string shape = (ExtendedSpringCollider.Shape(data) as JObject ?? (JObject)data["shape"]).Properties().First().Name;
                report.Add(Severity.Info, "SOURCE_COLLIDER_PRESERVED", component.name,
                    $"出力Collider {index}: {shape} / 基準 {AvatarIds.Label(avatar.transform, anchors[index])}。Spring未参照でもPrefab再読込用に保持します。");
                supported++;
            }
            if (kept.Count > 0)
                groups.Add(new JObject { ["name"] = "AvatarTransmute_SourceColliders", ["colliders"] = kept });
            report.Add(Severity.Info, "SOURCE_COLLIDER_REGISTRY", avatar.name,
                $"有効なVRC/Portable Collider {supported}件を参照有無に関係なく保持しました（出力形状 {kept.Count}件、非対応 {unsupported}件）。");
        }

        private static Transform ColliderAnchor(Component component)
        {
            var so = new SerializedObject(component);
            bool portable = component.GetType().FullName == PhysicsSource.PortableCollider;
            var property = so.FindProperty(portable ? "m_root" : "rootTransform");
            return property != null && property.objectReferenceValue is Transform root ? root : component.transform;
        }

        private static void AssignSourceBodyColliders(GameObject avatar, Dictionary<Transform, int> ids,
            JArray springs, JArray colliders, JArray groups, Dictionary<int, Transform> anchors,
            Dictionary<int, Component> components,
            IReadOnlyDictionary<JObject, (PhysicsSource Source, int? AttachmentNode)> springSources,
            AvatarReport report)
        {
            var animator = avatar.GetComponent<Animator>();
            if (!animator || !animator.avatar || !animator.avatar.isHuman) return;
            var hips = animator.GetBoneTransform(HumanBodyBones.Hips);
            var bones = new Dictionary<BodyRegion, Transform[]>
            {
                [BodyRegion.LeftArm] = Bones(animator, HumanBodyBones.LeftShoulder, HumanBodyBones.LeftUpperArm,
                    HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand),
                [BodyRegion.RightArm] = Bones(animator, HumanBodyBones.RightShoulder, HumanBodyBones.RightUpperArm,
                    HumanBodyBones.RightLowerArm, HumanBodyBones.RightHand),
                [BodyRegion.LeftLeg] = Bones(animator, HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg,
                    HumanBodyBones.LeftFoot, HumanBodyBones.LeftToes),
                [BodyRegion.RightLeg] = Bones(animator, HumanBodyBones.RightUpperLeg, HumanBodyBones.RightLowerLeg,
                    HumanBodyBones.RightFoot, HumanBodyBones.RightToes),
                [BodyRegion.Torso] = Bones(animator, HumanBodyBones.Hips, HumanBodyBones.Spine,
                    HumanBodyBones.Chest, HumanBodyBones.UpperChest)
            };
            var regions = anchors.ToDictionary(x => x.Key, x => RegionOf(x.Value, bones));
            var transforms = ids.ToDictionary(x => x.Value, x => x.Key);
            foreach (JObject spring in springs)
            {
                if ((bool?)spring["transmuteAutoClothDisabled"] == true) continue;
                string name = ((string)spring["name"] ?? "").ToLowerInvariant();
                bool lower = SkirtCollisionPolicy.IsSkirt(name) || ContainsAny(name,
                    "pleat", "tassel", "petticoat", "hem", "pants", "trouser", "shorts",
                    "stocking", "sock", "shoe", "boot", "ankle", "legwear", "garter",
                    "裾", "ズボン", "靴下", "靴", "足飾り");
                bool clothing = lower || ContainsAny(name, "sleeve", "shirt", "jacket", "coat", "cuff", "streamer", "bowknot", "袖", "上着");
                if (!clothing || name.Contains("hair")) continue;
                var joints = spring["joints"] as JArray;
                if (joints == null || joints.Count < 2 || !transforms.TryGetValue((int)joints[0]["node"], out var springRoot)) continue;
                var wanted = new HashSet<BodyRegion>();
                if (lower)
                {
                    wanted.Add(BodyRegion.LeftLeg); wanted.Add(BodyRegion.RightLeg);
                }
                else
                {
                    wanted.Add(NearestUpperRegion(springRoot.position, bones));
                }
                var selected = (spring["colliderGroups"] as JArray ?? new JArray()).Values<int>()
                    .Where(g => g >= 0 && g < groups.Count)
                    .SelectMany(g => (groups[g]["colliders"] as JArray ?? new JArray()).Values<int>())
                    .Distinct().ToList();
                int before = selected.Count;
                int skipped = 0;
                springSources.TryGetValue(spring, out var origin);
                var source = origin.Source;
                foreach (var pair in anchors)
                {
                    if (ExtendedSpringCollider.Shape(colliders[pair.Key]) != null) continue;
                    if (pair.Value == springRoot || pair.Value.IsChildOf(springRoot)) continue;
                    bool waist = lower && hips && pair.Value == hips;
                    if (!(waist || wanted.Contains(regions[pair.Key])) || selected.Contains(pair.Key)) continue;
                    var component = components.TryGetValue(pair.Key, out var value) ? value : null;
                    if (source != null && !source.portable && source.manual == null &&
                        (component == null || !source.AllowsGlobalCollision(component)))
                    {
                        skipped++;
                        continue;
                    }
                    selected.Add(pair.Key);
                }
                if (selected.Count == before)
                {
                    if (skipped > 0)
                        report.Add(Severity.Info, "SOURCE_BODY_COLLIDERS_AUTO_SKIPPED", (string)spring["name"],
                            $"身体部位に一致する元Collider {skipped}件は、PhysBoneのAllow Collision/ColliderのGlobal Collision許可条件により自動追加しませんでした。明示・Global参照は保持します。");
                    continue;
                }
                spring["colliderGroups"] = new JArray(groups.Count);
                groups.Add(new JObject { ["name"] = (string)spring["name"] + "_SourceBody", ["colliders"] = new JArray(selected) });
                report.Add(Severity.Info, "SOURCE_BODY_COLLIDERS_AUTO_ASSIGNED", (string)spring["name"],
                    $"元VRC Colliderを身体部位から {selected.Count - before}件追加しました（{string.Join(",", wanted)}）。出所はautoとして記録します。{(skipped > 0 ? $"{skipped}件は許可条件により除外。" : "")}");
            }
        }

        private static Transform[] Bones(Animator animator, params HumanBodyBones[] names) =>
            names.Select(animator.GetBoneTransform).Where(x => x).Distinct().ToArray();

        private static BodyRegion RegionOf(Transform anchor, Dictionary<BodyRegion, Transform[]> bones)
        {
            foreach (var region in new[] { BodyRegion.LeftArm, BodyRegion.RightArm, BodyRegion.LeftLeg, BodyRegion.RightLeg })
                if (bones[region].Any(b => anchor == b || anchor.IsChildOf(b))) return region;
            if (bones[BodyRegion.Torso].Any(b => anchor == b || anchor.IsChildOf(b))) return BodyRegion.Torso;
            return BodyRegion.None;
        }

        private static BodyRegion NearestUpperRegion(Vector3 point, Dictionary<BodyRegion, Transform[]> bones)
        {
            BodyRegion best = BodyRegion.Torso; float distance = float.PositiveInfinity;
            foreach (var region in new[] { BodyRegion.LeftArm, BodyRegion.RightArm, BodyRegion.Torso })
            {
                var list = bones[region];
                for (int i = 0; i < list.Length; i++)
                {
                    float d = Vector3.Distance(point, list[i].position);
                    if (i + 1 < list.Length)
                        d = Mathf.Min(d, SpringBodyDetection.SegmentDistance(point, list[i].position, list[i + 1].position));
                    if (d < distance) { distance = d; best = region; }
                }
            }
            return best;
        }

        private static bool ContainsAny(string value, params string[] tokens) => tokens.Any(value.Contains);
        private static void AppendSyntheticEndpoint(JArray nodes, int parentId, string name, Vector3 translation, JArray joints)
        {
            int index = nodes.Count;
            nodes.Add(new JObject { ["name"] = name, ["translation"] = VrmExporter.Vector(translation) });
            var parent = (JObject)nodes[parentId];
            if (parent["children"] == null) parent["children"] = new JArray();
            ((JArray)parent["children"]).Add(index);
            joints.Add(new JObject { ["node"] = index });
        }

        private static bool IsStraight(Vector3[] points)
        {
            float length = 0;
            for (int i = 1; i < points.Length; i++) length += Vector3.Distance(points[i - 1], points[i]);
            return length > 0 && Vector3.Distance(points[0], points[points.Length - 1]) >= length * 0.999999f;
        }

        private static Transform FindNearestNestedRoot(PhysicsSource source, List<PhysicsSource> all, Transform last)
        {
            Transform best = null;
            int bestDepth = int.MaxValue;
            foreach (var other in all)
            {
                if (other == source || !other.root || other.root == last || !other.root.IsChildOf(last)) continue;
                int depth = 0;
                for (var t = other.root; t && t != last; t = t.parent) depth++;
                if (depth < bestDepth) { best = other.root; bestDepth = depth; }
            }
            return best;
        }

        private static void AddUnassignedHair(GameObject root, List<PhysicsSource> sources,
            Dictionary<Transform, double> influence, AvatarReport report)
        {
            var animator = root.GetComponent<Animator>();
            var head = animator && animator.isHuman ? animator.GetBoneTransform(HumanBodyBones.Head) : null;
            if (!head) return;
            int added = 0;
            // Top-level hair strands directly under the head; do not change explicit source/manual springs.
            foreach (Transform strand in head)
            {
                if (!strand.gameObject.activeInHierarchy || strand.childCount == 0 ||
                    !strand.name.ToLowerInvariant().Contains("hair")) continue;
                if (sources.Any(s => s.root == strand || strand.IsChildOf(s.root) || s.root.IsChildOf(strand))) continue;
                double weighted = strand.GetComponentsInChildren<Transform>(true).Sum(t =>
                    influence.TryGetValue(t, out double value) ? value : 0);
                if (weighted < 20) continue;
                var binding = new ManualSpringBinding {
                    rootId = AvatarIds.Of(root.transform, strand),
                    pull = 0.5f, spring = 0.35f, gravity = 0.04f,
                    radius = 0.005f, endpoint = new Vector3(0, 0.025f, 0)
                };
                sources.Add(new PhysicsSource { component = strand, root = strand,
                    manual = binding, endpoint = binding.endpoint, multi = 0 });
                added++;
                report.Add(Severity.Warning, "UNASSIGNED_HAIR_SPRING_CREATED", AvatarIds.Label(root.transform, strand),
                    $"元の髪ボーンに揺れもの設定がなく、Skin影響 {weighted:F1} のため出力専用Springを追加しました。重力・硬さは近似値です。");
            }
            if (added > 0)
                report.Add(Severity.Info, "UNASSIGNED_HAIR_SPRING_SUMMARY", "", $"髪の揺れもの起点 {added} 件を補完しました。");
        }

        internal static Dictionary<Transform, double> BuildSkinInfluence(GameObject root)
        {
            var result = new Dictionary<Transform, double>();
            foreach (var skin in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (!skin || !skin.sharedMesh) continue;
                var bones = skin.bones;
                if (bones == null || bones.Length == 0) continue;
                try
                {
                    var boneSums = new double[bones.Length];
                    var weights = skin.sharedMesh.boneWeights;
                    for (int i = 0; i < weights.Length; i++)
                    {
                        var w = weights[i];
                        if (w.weight0 > 0f && (uint)w.boneIndex0 < (uint)boneSums.Length) boneSums[w.boneIndex0] += w.weight0;
                        if (w.weight1 > 0f && (uint)w.boneIndex1 < (uint)boneSums.Length) boneSums[w.boneIndex1] += w.weight1;
                        if (w.weight2 > 0f && (uint)w.boneIndex2 < (uint)boneSums.Length) boneSums[w.boneIndex2] += w.weight2;
                        if (w.weight3 > 0f && (uint)w.boneIndex3 < (uint)boneSums.Length) boneSums[w.boneIndex3] += w.weight3;
                    }
                    for (int i = 0; i < bones.Length; i++)
                    {
                        if (boneSums[i] <= 0d || !bones[i]) continue;
                        result.TryGetValue(bones[i], out double total);
                        result[bones[i]] = total + boneSums[i];
                    }
                }
                catch { /* 解析不能なMeshは順位付け0として扱い、出力本体の検証に任せる */ }
            }
            return result;
        }

        private static int HierarchyDepth(Transform t, Transform root)
        {
            int depth = 0;
            while (t && t != root) { depth++; t = t.parent; }
            return depth;
        }

        private static void AddInfluence(Dictionary<Transform, double> result, Transform[] bones, int index, float weight)
        {
            if (weight <= 0f || bones == null || index < 0 || index >= bones.Length || !bones[index]) return;
            result.TryGetValue(bones[index], out double total);
            result[bones[index]] = total + weight;
        }

        private static double ChainInfluence(List<Transform> chain, Dictionary<Transform, double> influence)
        {
            double total = chain.Sum(t => influence.TryGetValue(t, out var weight) ? weight : 0d);
            if (chain.Count == 1)
            {
                var root = chain[0];
                // 入れ子PhysBoneの親rootは自身にウェイトが無くても、配下の衣装全体を動かす。
                // 200 Joint予算で親側だけ落とされないよう、配下Skinの影響も優先度へ含める。
                total = Math.Max(total, influence.Where(x => x.Key && (x.Key == root || x.Key.IsChildOf(root))).Sum(x => x.Value));
            }
            return total;
        }

        private static void Split(Transform t, List<Transform> current,
                                  List<List<Transform>> output, HashSet<Transform> ignored,
                                  int multi)
        {
            if (ignored.Contains(t))
                return;
            var children = new List<Transform>();
            foreach (Transform child in t)
                // 有効なPhysBoneの参照する骨は、骨GameObjectが非表示でもSkinnedMeshの
                // スキニング対象になり得る。表示状態で枝を落とすと尻尾などが無言で消える。
                if (!ignored.Contains(child))
                    children.Add(child);
            if (children.Count > 1 && multi != 1)
            {
                // 分岐点は親チェーンの末端にのみ含める。複数チェーンで重複させない。
                if (current.Count > 0)
                {
                    current.Add(t);
                    output.Add(current);
                }
                foreach (var child in children)
                    Split(child, new List<Transform>(), output, ignored, multi);
                return;
            }
            current.Add(t);
            if (children.Count == 0)
            {
                output.Add(current);
                return;
            }
            Split(children[0], current, output, ignored, multi);
            for (int i = 1; i < children.Count; i++)
                Split(children[i], new List<Transform>(), output, ignored, multi);
        }
        private static int OriginPriority(ColliderOrigin origin) => origin switch
        {
            ColliderOrigin.Explicit => 3,
            ColliderOrigin.Manual => 2,
            ColliderOrigin.Global => 1,
            _ => 0
        };

        internal static JObject Collider(Component c, Dictionary<Transform, int> ids, Transform avatar,
                                        AvatarReport report)
        {
            var so = new SerializedObject(c);
            bool portable = c.GetType().FullName == PhysicsSource.PortableCollider;
            if (!portable && c.GetType().Name != "VRCPhysBoneCollider")
                throw new InvalidOperationException("非対応の揺れ物Collider: " + c.GetType().FullName);
            Func<string, string, SerializedProperty> get = (vrc, ndmf) =>
                PhysicsSource.Required(so, portable ? ndmf : vrc);
            int shapeType = get("shapeType", "m_colliderType").enumValueIndex;
            bool inside = get("insideBounds", "m_insideBounds").boolValue;
            if (shapeType < 0 || shapeType > 2)
            {
                report.Add(Severity.Warning, "COLLIDER_UNSUPPORTED", c.name,
                    "未知のCollider形状を省略します。");
                return null;
            }
            var rootProperty = so.FindProperty(portable ? "m_root" : "rootTransform");
            var t = rootProperty != null ? rootProperty.objectReferenceValue as Transform : null;
            if (!t)
                t = c.transform;
            if (!ids.TryGetValue(t, out int id))
                throw new InvalidOperationException("アバター外のコライダ参照です。");
            var position = get("position", "m_positionOffset").vector3Value;
            if (shapeType == 2)
            {
                if (float.IsNaN(position.sqrMagnitude) || float.IsInfinity(position.sqrMagnitude))
                    throw new InvalidOperationException("平面Colliderの位置が非有限です: " + c.name);
                var normal = Rotation() * Vector3.up;
                if (inside) normal = -normal;
                return ExtendedSpringCollider.Plane(id, position, normal);
            }
            float radius = Mathf.Max(0, get("radius", "m_radius").floatValue);
            if (float.IsNaN(radius) || float.IsInfinity(radius) ||
                float.IsNaN(position.sqrMagnitude) || float.IsInfinity(position.sqrMagnitude))
                throw new InvalidOperationException("Colliderの半径・位置が非有限です: " + c.name);
            float insideScale = 1f;
            if (inside)
            {
                // Static model-space correction at export time. UniVRM's inside test transforms
                // the endpoints through the node matrix but compares the stored radius without a
                // runtime scale, so bake the export-time model-space scale into the radius here.
                // This does not track a parent/model scale (or rotation change) applied after the
                // VRM is imported: endpoints follow it while this written radius stays fixed.
                // The uniform-scale test and the non-uniform+rotation expected-error test pin
                // that limitation (COL-01 audit F-005).
                insideScale = PhysicsSource.RadiusScale(avatar, t);
                if (float.IsNaN(insideScale) || float.IsInfinity(insideScale) || insideScale <= 0)
                    throw new InvalidOperationException("ColliderのScaleが不正です: " + c.name);
                if (Mathf.Abs(insideScale - 1f) > 0.00001f)
                    report.Add(Severity.Info, "COLLIDER_INSIDE_RADIUS_SCALED", c.name,
                        $"Inside Colliderのノード倍率{insideScale:G5}を半径に反映しました（{radius:G5} → {radius * insideScale:G5}）。UniVRMのInside判定は半径にスケールを掛けないためです。この補正は書き出し時のモデル空間倍率に対する静的補正で、再読込後に親を拡縮しても半径は追従しません。");
            }
            float writtenRadius = radius * insideScale;
            var shape = new JObject();
            if (shapeType == 0)
                shape["sphere"] =
                    new JObject { ["offset"] = VrmExporter.Vector(position), ["radius"] = writtenRadius };
            else
            {
                float height = get("height", "m_height").floatValue;
                if (float.IsNaN(height) || float.IsInfinity(height))
                    throw new InvalidOperationException("Colliderの高さが不正です: " + c.name);
                float half = Mathf.Max(0, height * 0.5f - radius);
                // UniVRM evaluates 0/0 for an inside capsule whose endpoints coincide, which
                // makes the containment test ineffective. A zero (or numerically collapsed)
                // axis is equivalent to an inside sphere at the same center/radius.
                float degenerateHalfAxis = Mathf.Max(1e-7f, radius * 1e-6f);
                if (inside && half <= degenerateHalfAxis)
                {
                    report.Add(Severity.Info, "COLLIDER_INSIDE_CAPSULE_DEGENERATE", c.name,
                        $"Inside Capsuleの軸長がゼロです（height={height:G5}, radius={radius:G5}）。同じ中心・半径のInside Sphereとして出力しました。");
                    shape["sphere"] =
                        new JObject { ["offset"] = VrmExporter.Vector(position), ["radius"] = writtenRadius };
                }
                else
                {
                    var axis = Rotation() * Vector3.up * half;
                    shape["capsule"] = new JObject { ["offset"] = VrmExporter.Vector(position - axis),
                                                     ["tail"] = VrmExporter.Vector(position + axis),
                                                     ["radius"] = writtenRadius };
                }
            }
            return inside ? ExtendedSpringCollider.Inside(id, shape) : new JObject { ["node"] = id, ["shape"] = shape };

            Quaternion Rotation()
            {
                var rotationProperty = get("rotation", "m_rotationOffset");
                Quaternion rotation;
                if (rotationProperty.propertyType == SerializedPropertyType.Quaternion) rotation = rotationProperty.quaternionValue;
                else if (rotationProperty.propertyType == SerializedPropertyType.Vector3) rotation = Quaternion.Euler(rotationProperty.vector3Value);
                else throw new InvalidOperationException("Colliderの回転型が非対応です: " + c.name);
                float norm = rotation.x * rotation.x + rotation.y * rotation.y + rotation.z * rotation.z + rotation.w * rotation.w;
                if (float.IsNaN(norm) || float.IsInfinity(norm) || norm < 1e-12f)
                    throw new InvalidOperationException("Colliderの回転が不正です: " + c.name);
                return rotation.normalized;
            }
        }

        // Walk capture 2026-12-04: a long, unlimited chain keeps its tip higher in
        // PhysBone than in a fixed-length VRM chain because the source collision response carries
        // more of the swing. A larger hit radius recovers the measured tail tip lift (mean tip
        // delta 7.36 cm -> 5.23 cm) without changing the collider geometry.
        internal const float LongUnlimitedChainHitRadiusScale = 1.4f;

        internal static float CollisionHitRadiusScale(bool isVrc, PhysBoneLimitType limitType, int activeJoints) =>
            isVrc && limitType == PhysBoneLimitType.None && activeJoints >= 6
                ? LongUnlimitedChainHitRadiusScale
                : 1f;

        // The final bone of a chain is its tail and has no segment, so only count it as a
        // joint when a synthetic tail turns it into a moving segment.
        internal static int ActiveJoints(int chainCount, bool hasSyntheticTail) =>
            chainCount - (hasSyntheticTail ? 0 : 1);

        private static float[] CollisionHitRadii(PhysicsSource source, List<Transform> chain, int activeJoints,
            Vector3[] restPoints, JArray colliders, JArray selected, SpringRestPose pose, float radiusScale,
            float expansionScale, VrmExportOptions options)
        {
            var radii = new float[chain.Count];
            for (int i = 0; i < chain.Count; i++)
            {
                float fraction = StableSpringConversion.JointFraction(i, chain.Count);
                float original = Mathf.Max(0, source.Curve("radius", fraction, options)) * radiusScale;
                float radius = original * expansionScale;
                if (i < activeJoints)
                    foreach (var token in selected)
                    {
                        var collider = (JObject)colliders[(int)token];
                        var shape = ExtendedSpringCollider.Shape(collider) ?? collider["shape"];
                        int colliderNode = (int)collider["node"];
                        radius = Mathf.Min(radius, StableSpringConversion.RestLimitedHitRadius(
                            original, expansionScale, shape, pose.Matrix(colliderNode),
                            restPoints[i + 1], restPoints[i], pose.Rotation(colliderNode), options.vrmVersion));
                    }
                radii[i] = radius;
            }
            return radii;
        }

        internal static JObject CreatePendingLimit(PhysicsSource source, float fraction)
        {
            if (source == null || source.limitType == PhysBoneLimitType.None) return null;

            // VRC PhysBone's serialized maxAngle fields and sampled curves are degrees.
            // Keep the transient value in degrees; the VRM1 writer converts only while
            // constructing VRMC_springBone_limit, whose angle fields are radians.
            float maxAngleXDegrees = source.LimitAngleXAt(fraction);
            float maxAngleZDegrees = source.LimitAngleZAt(fraction);
            Quaternion limitRotationUnity = source.LimitRotationAt(fraction);
            return Vrm1SpringLimitWriter.Pending(source.limitType, maxAngleXDegrees,
                maxAngleZDegrees, limitRotationUnity);
        }
    }

    internal static class Vrm1SpringLimitWriter
    {
        internal const string ExtensionName = "VRMC_springBone_limit";
        internal const string PendingProperty = "transmuteSpringLimit";

        internal static JObject Pending(PhysBoneLimitType type, float maxAngleXDegrees, float maxAngleZDegrees,
            Quaternion limitRotation)
        {
            // Transient limits are degree-valued for both exporters. Only BuildLimitExtension
            // converts these values to radians when it writes VRMC_springBone_limit.
            return new JObject
            {
                ["type"] = type.ToString(),
                ["maxAngleXDeg"] = maxAngleXDegrees,
                ["maxAngleZDeg"] = maxAngleZDegrees,
                ["limitRotation"] = new JArray(limitRotation.x, limitRotation.y, limitRotation.z, limitRotation.w)
            };
        }

        internal static void Apply(JObject springBone, JArray nodes, AvatarReport report, VrmSpecVersion version)
        {
            var springs = springBone?["springs"] as JArray;
            if (springs == null) return;
            if (version != VrmSpecVersion.Vrm1 || nodes == null)
            {
                StripPending(springs);
                return;
            }

            int coneCount = 0, hingeCount = 0, sphericalCount = 0;
            int polarCount = 0, clampedYawCount = 0, omittedCount = 0;
            var rest = new SpringRestPose(nodes);
            foreach (var spring in springs.OfType<JObject>())
            {
                var joints = spring["joints"] as JArray;
                if (joints == null) continue;
                for (int i = 0; i < joints.Count; i++)
                {
                    var joint = joints[i] as JObject;
                    if (joint == null) continue;
                    var pending = joint[PendingProperty] as JObject;
                    joint.Remove(PendingProperty);
                    if (pending == null || i == joints.Count - 1) continue;

                    if (!Enum.TryParse((string)pending["type"], out PhysBoneLimitType type) ||
                        type == PhysBoneLimitType.None)
                    {
                        omittedCount++;
                        continue;
                    }

                    int node = (int?)joint["node"] ?? -1;
                    int nextNode = (int?)joints[i + 1]?["node"] ?? -1;
                    if (node < 0 || node >= nodes.Count || nextNode < 0 || nextNode >= nodes.Count)
                    {
                        omittedCount++;
                        continue;
                    }

                    Matrix4x4 jointMatrix = rest.Matrix(node);
                    Vector3 nextPosition = rest.Matrix(nextNode).MultiplyPoint3x4(Vector3.zero);
                    Vector3 boneAxis = jointMatrix.inverse.MultiplyPoint3x4(nextPosition);
                    // UniVRM's FastSpringBoneBuffer derives boneAxis from the tail's local position
                    // multiplied by its parent joint's lossy scale, so reproduce that exported rest-pose direction.
                    boneAxis = Vector3.Scale(boneAxis, jointMatrix.lossyScale);
                    if (!IsFinite(boneAxis) || boneAxis.sqrMagnitude < 1e-12f)
                    {
                        omittedCount++;
                        continue;
                    }
                    boneAxis.Normalize();

                    var rotationValues = pending["limitRotation"] as JArray;
                    Quaternion limitRotation = rotationValues != null && rotationValues.Count == 4
                        ? new Quaternion((float)rotationValues[0], (float)rotationValues[1],
                            (float)rotationValues[2], (float)rotationValues[3])
                        : Quaternion.identity;
                    float maxAngleXDegrees = (float?)pending["maxAngleXDeg"] ?? 0f;
                    float maxAngleZDegrees = (float?)pending["maxAngleZDeg"] ?? 0f;
                    JObject limit = BuildLimitExtension(type, maxAngleXDegrees,
                        maxAngleZDegrees, limitRotation, boneAxis,
                        out bool polarApproximation, out bool yawClamped);
                    if (limit == null)
                    {
                        omittedCount++;
                        continue;
                    }

                    var jointExtensions = joint["extensions"] as JObject ?? new JObject();
                    jointExtensions[ExtensionName] = limit;
                    joint["extensions"] = jointExtensions;
                    if (type == PhysBoneLimitType.Angle) coneCount++;
                    else if (type == PhysBoneLimitType.Hinge) hingeCount++;
                    else if (type == PhysBoneLimitType.Polar) sphericalCount++;
                    if (polarApproximation) polarCount++;
                    if (yawClamped) clampedYawCount++;
                }
            }

            int written = coneCount + hingeCount + sphericalCount;
            if (written > 0)
                report?.Add(Severity.Info, "SPRING_LIMIT_EXPORTED", "",
                    $"VRMC_springBone_limitを書き出しました: cone {coneCount} joints、hinge {hingeCount} joints、spherical {sphericalCount} joints。角度制限はこの拡張に対応したアプリのみ適用します。");
            if (polarCount > 0 || omittedCount > 0)
                report?.Add(Severity.Warning, "SPRING_LIMIT_APPROXIMATED", "",
                    $"Polar PhysBone {polarCount} jointsをVRM sphericalへ近似しました（許容範囲の形が異なります）。Yawが90度を超えた{clampedYawCount} jointsは90度に制限しました。Rest方向を算出できず出力を省略した制限は{omittedCount}件です。");
        }

        internal static JObject BuildLimitExtension(PhysBoneLimitType type, float maxAngleXDegrees,
            float maxAngleZDegrees, Quaternion limitRotationUnity, Vector3 boneAxisGltf,
            out bool polarApproximation, out bool yawClamped)
        {
            polarApproximation = false;
            yawClamped = false;
            if (type == PhysBoneLimitType.None) return null;
            if (!IsFinite(maxAngleXDegrees) || !IsFinite(maxAngleZDegrees) || !IsFinite(boneAxisGltf) ||
                boneAxisGltf.sqrMagnitude < 1e-12f)
                throw new ArgumentException("Spring limit input must be finite and have a rest direction.");

            float angleXRad = Mathf.Abs(maxAngleXDegrees) * Mathf.Deg2Rad;
            angleXRad = Mathf.Clamp(angleXRad, 0f, Mathf.PI);
            var limit = new JObject();
            string shapeName;
            JObject shape;
            if (type == PhysBoneLimitType.Angle)
            {
                shapeName = "cone";
                shape = new JObject { ["angle"] = angleXRad };
            }
            else if (type == PhysBoneLimitType.Hinge)
            {
                shapeName = "hinge";
                shape = new JObject { ["angle"] = angleXRad };
            }
            else if (type == PhysBoneLimitType.Polar)
            {
                polarApproximation = true;
                float yawDegrees = Mathf.Abs(maxAngleZDegrees);
                yawClamped = yawDegrees > 90f;
                float yawRad = Mathf.Min(yawDegrees, 90f) * Mathf.Deg2Rad;
                shapeName = "spherical";
                shape = new JObject
                {
                    ["pitch"] = angleXRad,
                    ["yaw"] = yawRad
                };
            }
            else
            {
                return null;
            }

            Quaternion offset = BuildLimitRotation(limitRotationUnity);
            if (offset.x * offset.x + offset.y * offset.y + offset.z * offset.z > 1e-12f)
                shape["rotation"] = new JArray(offset.x, offset.y, offset.z, offset.w);
            limit[shapeName] = shape;
            return new JObject { ["specVersion"] = "1.0", ["limit"] = limit };
        }

        // UniVRM composes axisRotation before limit.rotation, so this stays in limit space.
        internal static Quaternion BuildLimitRotation(Quaternion limitRotationUnity)
            => VrmExporter.ConvertRotation(limitRotationUnity).normalized;

        internal static Quaternion AxisRotation(Vector3 boneAxis)
        {
            Vector3 to = boneAxis.normalized;
            float dotPlusOne = to.y + 1f;
            if (dotPlusOne < 1e-8f)
                return new Quaternion(1f, 0f, 0f, 0f);
            return new Quaternion(to.z, 0f, -to.x, dotPlusOne).normalized;
        }

        private static void StripPending(JArray springs)
        {
            foreach (var spring in springs.OfType<JObject>())
                foreach (var joint in spring["joints"]?.OfType<JObject>() ?? Enumerable.Empty<JObject>())
                    joint.Remove(PendingProperty);
        }

        private static bool IsFinite(Vector3 value) =>
            IsFinite(value.x) && IsFinite(value.y) && IsFinite(value.z);

        private static bool IsFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
    }
}
