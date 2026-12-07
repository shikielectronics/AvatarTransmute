using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AvatarTransmute.ThirdParty.Newtonsoft.Json.Linq;
using Mathf = UnityEngine.Mathf;
using Matrix4x4 = UnityEngine.Matrix4x4;
using Quaternion = UnityEngine.Quaternion;
using Vector3 = UnityEngine.Vector3;

namespace AvatarTransmute
{
    // Avatar Transmuteの内部VRM 1.0表現を、VRM 0.xの単一VRM拡張へ変換する。
    // 元SceneやUnity Assetは変更しない。
    internal static class Vrm0Compatibility
    {
        // Temporary material extension used only between MaterialWriter and the VRM0
        // conversion. StripVrm1MaterialExtensions removes it before the final JSON.
        internal const string MaterialTransportExtension = "AvatarTransmute.Vrm0Material";
        internal const string LightColorAttenuationProperty = "lightColorAttenuation";

        internal readonly struct CalibratedGravityProfile
        {
            internal readonly double Power;
            internal readonly double X;
            internal readonly double Y;
            internal readonly double Z;

            internal CalibratedGravityProfile(double power, double x, double y, double z)
            {
                Power = Math.Max(0, power);
                double length = Math.Sqrt(x * x + y * y + z * z);
                if (length > 1e-12)
                {
                    X = x / length;
                    Y = y / length;
                    Z = z / length;
                }
                else
                {
                    X = 0;
                    Y = -1;
                    Z = 0;
                }
            }

            internal static CalibratedGravityProfile FromGroup(JObject group)
            {
                var direction = group["gravityDir"] as JObject;
                return new CalibratedGravityProfile(
                    (double?)group["gravityPower"] ?? 0,
                    (double?)direction?["x"] ?? 0,
                    (double?)direction?["y"] ?? -1,
                    (double?)direction?["z"] ?? 0);
            }

            internal void Apply(JObject group)
            {
                group["gravityPower"] = Power;
                group["gravityDir"] = new JObject { ["x"] = X, ["y"] = Y, ["z"] = Z };
            }
        }

        // Five degrees keeps only very tight source envelopes at rest, with margin over
        // the existing two-degree near-static source response threshold.
        internal const float FixedVrm0Degrees = 5f;
        // Tools~/SpringFit uses a 60-degree yaw phase for its normalized tip response.
        internal const float Vrm0LimitStepInputDegrees = 60f;
        // Keep the serialized coefficient finite and well beyond the calibrated profiles.
        private const double Vrm0LimitMaxStiffness = 1000d;
        internal const double Vrm0LimitMaxStiffnessMultiplier = 10.0d;
        private const double Vrm0LimitMaxDragIncrease = 0.15d;
        private const double Vrm0LimitCompensatedDragCap = 0.65d;
        private const double Vrm0LimitMaxDrag = 1d;
        private const int Vrm0LimitResponseSamples = 120;
        private const double Vrm0LimitCompensationThreshold = 1.10d;

        internal static JObject Build(GlbBuilder glb, JObject vrm1, JObject spring1, VrmExportOptions options, AvatarReport report,
            PerfectSyncPlan perfectSyncPlan = null, Dictionary<UnityEngine.Renderer, int> meshIndices = null,
            Func<UnityEngine.Renderer, int, int> shapeIndexRemapper = null)
        {
            if (glb == null || vrm1 == null) throw new ArgumentNullException();
            AddVrm0FacingWrapper(glb, report);

            var result = new JObject
            {
                ["exporterVersion"] = "AvatarTransmute-" + AvatarTransmuteApi.PackageVersion,
                ["specVersion"] = "0.0",
                ["meta"] = Meta(vrm1["meta"] as JObject, options, report),
                ["humanoid"] = Humanoid(vrm1["humanoid"] as JObject),
                ["firstPerson"] = FirstPerson(glb, vrm1),
                ["blendShapeMaster"] = BlendShapes(glb, vrm1, report),
                ["secondaryAnimation"] = SecondaryAnimation(glb, spring1, options, report),
                ["materialProperties"] = MaterialProperties(glb.Materials, report)
            };
            if (options != null && options.exportPerfectSync && perfectSyncPlan != null && meshIndices != null)
                PerfectSyncMapper.ApplyToVrm0(result, meshIndices, perfectSyncPlan, report, shapeIndexRemapper);
            StripVrm1MaterialExtensions(glb.Materials);
            report.Add(Severity.Info, "VRM0_COMPATIBILITY_EXPORT", "",
                "VRM 0.x extensions.VRMへ変換しました。Humanoid・表情・MToon・SpringBoneを0.x構造へ書き換え、モデル前方を-Zへ変換しました。");
            return result;
        }

        private static void AddVrm0FacingWrapper(GlbBuilder glb, AvatarReport report)
        {
            // Avatar Transmute内部はVRM1座標（Unity→X反転、+Z前方）。VRM0は-Z前方。
            // VRM1座標へY軸180度を加えると、全体としてUnity→Z反転と等価になる。
            var scene = (JObject)((JArray)glb.Json["scenes"])[(int)glb.Json["scene"]];
            var oldRoots = scene["nodes"] as JArray ?? new JArray(0);
            int wrapper = glb.Nodes.Count;
            glb.Nodes.Add(new JObject
            {
                ["name"] = "AvatarTransmute_VRM0_Root",
                ["rotation"] = new JArray(0, 1, 0, 0),
                ["children"] = (JArray)oldRoots.DeepClone()
            });
            scene["nodes"] = new JArray(wrapper);
            report.Add(Severity.Info, "VRM0_FORWARD_CONVERTED", "", "VRM 0.x規約の-Z前方向へ座標系を変換しました。");
        }

        private static JObject Meta(JObject meta1, VrmExportOptions o, AvatarReport report)
        {
            string permitted = o.avatarPermission == "everyone" ? "Everyone" :
                o.avatarPermission == "onlySeparatelyLicensedPerson" ? "ExplicitlyLicensedPerson" : "OnlyAuthor";
            // VRM0 cannot distinguish individual-profit permission from corporate permission.
            // Never widen the author's permissions during a format downgrade.
            string commercial = o.commercialUsage == "corporation" ? "Allow" : "Disallow";
            if (o.commercialUsage == "personalProfit" || o.allowRedistribution || o.modification != "prohibited")
                report?.Add(Severity.Warning, "VRM0_LICENSE_DOWNGRADE", "",
                    "VRM0では個人営利・法人利用・改変・再配布の条件を同じ粒度で表現できません。個人営利のみは商用不可へ制限し、再配布は追加ライセンスURLがなければ禁止として出力します。出力メタ情報と利用条件を確認してください。");
            return new JObject
            {
                ["title"] = o.title ?? "",
                ["version"] = o.version ?? "",
                ["author"] = o.author ?? "",
                ["contactInformation"] = "",
                ["reference"] = "",
                ["allowedUserName"] = permitted,
                ["violentUssageName"] = o.allowViolentUsage ? "Allow" : "Disallow",
                ["sexualUssageName"] = o.allowSexualUsage ? "Allow" : "Disallow",
                ["commercialUssageName"] = commercial,
                ["otherPermissionUrl"] = "",
                ["licenseName"] = string.IsNullOrWhiteSpace(o.otherLicenseUrl) ? "Redistribution_Prohibited" : "Other",
                ["otherLicenseUrl"] = o.otherLicenseUrl ?? ""
            };
        }

        private static JObject Humanoid(JObject humanoid1)
        {
            var humanBones = new JArray();
            var source = humanoid1?["humanBones"] as JObject ?? new JObject();
            foreach (var p in source.Properties())
                humanBones.Add(new JObject
                {
                    ["bone"] = Vrm0BoneName(p.Name),
                    ["node"] = (int)p.Value["node"],
                    ["useDefaultValues"] = true
                });
            return new JObject
            {
                ["humanBones"] = humanBones,
                ["armStretch"] = 0.05,
                ["legStretch"] = 0.05,
                ["upperArmTwist"] = 0.5,
                ["lowerArmTwist"] = 0.5,
                ["upperLegTwist"] = 0.5,
                ["lowerLegTwist"] = 0.5,
                ["feetSpacing"] = 0,
                ["hasTranslationDoF"] = false
            };
        }

        private static string Vrm0BoneName(string name)
        {
            if (name == "leftThumbMetacarpal") return "leftThumbProximal";
            if (name == "leftThumbProximal") return "leftThumbIntermediate";
            if (name == "rightThumbMetacarpal") return "rightThumbProximal";
            if (name == "rightThumbProximal") return "rightThumbIntermediate";
            return name;
        }

        internal static JObject FirstPerson(GlbBuilder glb, JObject vrm1)
        {
            int head = -1;
            var h = vrm1?["humanoid"]?["humanBones"]?["head"]?["node"];
            if (h != null && h.Type == JTokenType.Integer) head = (int)h;
            var annotations = new JArray();
            foreach (JObject node in glb.Nodes)
                if (node["mesh"] != null)
                    annotations.Add(new JObject { ["mesh"] = (int)node["mesh"], ["firstPersonFlag"] = "Auto" });
            var lookAtOffset = vrm1?["lookAt"]?["offsetFromHeadBone"] as JArray;
            // VRM 1.0 stores the Unity head-local point u with X reversed:
            // vrm1 = (-ux, uy, uz). Vrm0BoneNormalizer reflects Z before and after applying
            // the node world matrix (see Vrm0BoneNormalizer.cs:17-18); with the exported
            // VRM0 Y-180 facing transform, the net mapping is (x, y, z) -> (-x, y, -z).
            // Therefore pass (vrm1.x, vrm1.y, -vrm1.z) so normalization recovers u.
            var firstPersonOffset = lookAtOffset != null && lookAtOffset.Count >= 3
                ? Vec((double)lookAtOffset[0], (double)lookAtOffset[1], -(double)lookAtOffset[2])
                : Vec(0, 0.06, 0);
            var result = new JObject
            {
                ["firstPersonBone"] = Math.Max(0, head),
                ["firstPersonBoneOffset"] = firstPersonOffset,
                ["meshAnnotations"] = annotations,
                ["lookAtTypeName"] = (string)vrm1?["lookAt"]?["type"] == "expression" ? "BlendShape" : "Bone"
            };
            foreach (string k in new[] { "lookAtHorizontalInner", "lookAtHorizontalOuter", "lookAtVerticalDown", "lookAtVerticalUp" })
                {
                string mapName = "rangeMap" + k.Substring("lookAt".Length);
                var map = vrm1?["lookAt"]?[mapName];
                // UniVRM serializes each key as time,value,inTangent,outTangent.
                result[k] = new JObject { ["curve"] = new JArray(0, 0, 1, 1, 1, 1, 1, 1),
                    ["xRange"] = (double?)map?["inputMaxValue"] ?? 90,
                    ["yRange"] = (double?)map?["outputScale"] ?? 10 };
            }
            return result;
        }

        internal static bool IsReservedCustomExpressionName(string name) =>
            !string.IsNullOrWhiteSpace(name) &&
            !VrmExporter.Presets.Contains(name) &&
            (Vrm0Preset(name) != "unknown" || string.Equals(name, "surprised", StringComparison.OrdinalIgnoreCase));

        internal static Dictionary<string, string> ResolveCustomExpressionAliases(
            IEnumerable<string> presetNames,
            IEnumerable<string> customNames)
        {
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (presetNames != null)
            {
                foreach (string p in presetNames)
                {
                    if (string.IsNullOrWhiteSpace(p)) continue;
                    used.Add(p == "surprised" ? "Surprised" : p);
                }
            }
            var customList = new List<string>();
            var seenCustom = new HashSet<string>(StringComparer.Ordinal);
            if (customNames != null)
            {
                foreach (string c in customNames)
                {
                    if (string.IsNullOrWhiteSpace(c) || !seenCustom.Add(c)) continue;
                    customList.Add(c);
                    if (!IsReservedCustomExpressionName(c))
                        used.Add(c);
                }
            }

            var aliases = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string name in customList)
            {
                if (!IsReservedCustomExpressionName(name))
                {
                    aliases[name] = name;
                    continue;
                }
                int suffix = 2;
                string candidate;
                do
                {
                    candidate = name + "_" + suffix.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    suffix++;
                }
                while (used.Contains(candidate) || IsReservedCustomExpressionName(candidate));
                used.Add(candidate);
                aliases[name] = candidate;
            }
            return aliases;
        }

        internal static void AddAliasWarning(AvatarReport report, string oldName, string newName)
        {
            if (report == null || string.IsNullOrEmpty(oldName) || string.IsNullOrEmpty(newName) ||
                string.Equals(oldName, newName, StringComparison.Ordinal))
                return;
            string message = Localizer.Format("expression.custom.vrm0_renamed", oldName, newName);
            if (!report.findings.Any(f => f != null &&
                    f.code == "CUSTOM_EXPRESSION_VRM0_RENAMED" &&
                    f.path == oldName &&
                    f.message == message))
            {
                report.Add(Severity.Warning, "CUSTOM_EXPRESSION_VRM0_RENAMED", oldName, message);
            }
        }

        private static JObject BlendShapes(GlbBuilder glb, JObject vrm1, AvatarReport report)
        {
            var groups = new JArray();
            var expressions = vrm1?["expressions"] as JObject;
            if (expressions != null)
            {
                var presetNames = (expressions["preset"] as JObject)?.Properties().Select(p => p.Name);
                var customNames = (expressions["custom"] as JObject)?.Properties().Select(p => p.Name);
                var customAliases = ResolveCustomExpressionAliases(presetNames, customNames);
                foreach (var set in expressions.Properties())
                    if (set.Value is JObject dictionary)
                        foreach (var e in dictionary.Properties())
                        {
                            var binds = new JArray();
                            foreach (JObject b in e.Value["morphTargetBinds"] as JArray ?? new JArray())
                            {
                                int node = (int)b["node"];
                                if (node < 0 || node >= glb.Nodes.Count || glb.Nodes[node]["mesh"] == null) continue;
                                binds.Add(new JObject
                                {
                                    ["mesh"] = (int)glb.Nodes[node]["mesh"],
                                    ["index"] = (int)b["index"],
                                    ["weight"] = Math.Max(0, Math.Min(100, (double)b["weight"] * 100.0))
                                });
                            }
                            string outputName = set.Name == "preset"
                                ? (e.Name == "surprised" ? "Surprised" : e.Name)
                                : (customAliases.TryGetValue(e.Name, out var aliased) ? aliased : e.Name);
                            if (set.Name == "custom" && !string.Equals(outputName, e.Name, StringComparison.Ordinal))
                                AddAliasWarning(report, e.Name, outputName);
                            groups.Add(new JObject
                            {
                                // cluster recognizes the VRM0 custom clip by its display name.
                                // The VRM0 preset enum has no Surprised value, so keep Unknown.
                                ["name"] = outputName,
                                ["presetName"] = set.Name == "preset" ? Vrm0Preset(e.Name) : "unknown",
                                ["binds"] = binds,
                                ["materialValues"] = MaterialExpressionValues(glb, e.Value),
                                ["isBinary"] = (bool?)e.Value["isBinary"] ?? false
                            });
                        }
            }
            return new JObject { ["blendShapeGroups"] = groups };
        }

        private static JArray MaterialExpressionValues(GlbBuilder glb, JToken expression)
        {
            var values = new JArray();
            foreach (JObject b in expression["materialColorBinds"] as JArray ?? new JArray())
            {
                int id = (int)b["material"];
                if (id < 0 || id >= glb.Materials.Count) continue;
                string type = (string)b["type"];
                if (type != "color" && type != "shadeColor") continue;
                var c = (JArray)b["targetValue"];
                values.Add(new JObject { ["materialName"] = (string)glb.Materials[id]["name"],
                    ["propertyName"] = type == "color" ? "_Color" : "_ShadeColor",
                    ["targetValue"] = GammaColor4(c, 1) });
            }
            return values;
        }

        internal static string Vrm0Preset(string name)
        {
            switch ((name ?? "").ToLowerInvariant())
            {
                case "happy": case "joy": return "joy";
                case "angry": return "angry";
                case "sad": case "sorrow": return "sorrow";
                case "relaxed": case "fun": return "fun";
                case "aa": case "a": return "a";
                case "ih": case "i": return "i";
                case "ou": case "u": return "u";
                case "ee": case "e": return "e";
                case "oh": case "o": return "o";
                case "blink": return "blink";
                case "blinkleft": case "blink_l": return "blink_l";
                case "blinkright": case "blink_r": return "blink_r";
                case "lookup": return "lookup";
                case "lookdown": return "lookdown";
                case "lookleft": return "lookleft";
                case "lookright": return "lookright";
                case "neutral": return "neutral";
                default: return "unknown";
            }
        }

        internal static JObject SecondaryAnimation(GlbBuilder glb, JObject spring1, VrmExportOptions options, AvatarReport report)
        {
            var result = new JObject { ["boneGroups"] = new JArray(), ["colliderGroups"] = new JArray() };
            if (spring1 == null) return result;
            var v1Colliders = spring1["colliders"] as JArray ?? new JArray();
            var v1Groups = spring1["colliderGroups"] as JArray ?? new JArray();
            var v0Groups = (JArray)result["colliderGroups"];
            var colliderToGroup = new Dictionary<int, int>();
            var planeGroups = new Dictionary<int, JObject>();
            var pose = new SpringRestPose(glb.Nodes);
            for (int i = 0; i < v1Colliders.Count; i++)
            {
                var c = (JObject)v1Colliders[i];
                int node = (int)c["node"];
                var spheres = new JArray();
                var extended = ExtendedSpringCollider.Shape(c);
                var plane = extended?["plane"] as JObject;
                if (extended != null && plane == null &&
                    (bool?)((extended["sphere"] ?? extended["capsule"])?["inside"]) == true)
                {
                    report?.Add(Severity.Warning, "VRM0_INSIDE_COLLIDER_SKIPPED", node.ToString(),
                        "VRM 0.xでは内向きSphere/Capsuleを表現できないため、このColliderを省略しました。");
                    continue;
                }
                var sphere = plane == null ? (extended ?? c["shape"])?["sphere"] as JObject : null;
                if (sphere != null)
                    spheres.Add(new JObject { ["offset"] = VecFromArray(sphere["offset"] as JArray), ["radius"] = (double)sphere["radius"] });
                var capsule = (extended ?? c["shape"])?["capsule"] as JObject;
                if (capsule != null)
                {
                    var start = VecFromArray(capsule["offset"] as JArray);
                    var end = VecFromArray(capsule["tail"] as JArray);
                    double radius = (double)capsule["radius"];
                    double dx = (double)end["x"] - (double)start["x"];
                    double dy = (double)end["y"] - (double)start["y"];
                    double dz = (double)end["z"] - (double)start["z"];
                    double length = Math.Sqrt(dx * dx + dy * dy + dz * dz);
                    int segments = radius > 0 ? (int)Math.Min(63, Math.Max(1, Math.Ceiling(length / radius))) : 1;
                    for (int step = 0; step <= segments; step++)
                    {
                        double t = (double)step / segments;
                        spheres.Add(new JObject { ["offset"] = Vec((double)start["x"] + dx * t,
                            (double)start["y"] + dy * t, (double)start["z"] + dz * t), ["radius"] = radius });
                    }
                    report?.Add(Severity.Warning, "VRM0_CAPSULE_APPROXIMATION", "",
                        $"Capsule Colliderを半径を膨らませずSphere {segments + 1}個で近似しました。完全一致ではありません。" +
                        (radius > 0 && length / segments > radius ? "球数上限に達しているため隙間が残る場合があります。" : ""));
                }
                if (spheres.Count == 0 && plane == null) continue;
                if (plane != null) planeGroups.Add(v0Groups.Count, plane);
                colliderToGroup[i] = v0Groups.Count;
                v0Groups.Add(new JObject { ["node"] = node, ["colliders"] = spheres });
            }

            var boneGroups = (JArray)result["boneGroups"];
            foreach (JObject spring in spring1["springs"] as JArray ?? new JArray())
            {
                var joints = spring["joints"] as JArray ?? new JArray();
                if (joints.Count == 0) continue;
                double Avg(string key, double fallback)
                {
                    var values = joints.Cast<JObject>().Take(Math.Max(0, joints.Count - 1)).Where(j => j[key] != null).Select(j => (double)j[key]).ToArray();
                    return values.Length == 0 ? fallback : values.Average();
                }
                var first = (JObject)joints[0];
                var dir = first["gravityDir"] as JArray ?? new JArray(0, -1, 0);
                var refs = new HashSet<int>();
                foreach (int group in (spring["colliderGroups"] as JArray ?? new JArray()).Values<int>())
                    if (group >= 0 && group < v1Groups.Count)
                        foreach (int collider in (v1Groups[group]["colliders"] as JArray ?? new JArray()).Values<int>())
                            if (colliderToGroup.TryGetValue(collider, out int mapped)) refs.Add(mapped);
                boneGroups.Add(new JObject
                {
                    ["comment"] = (string)spring["name"] ?? "Spring",
                    ["stiffiness"] = Avg("stiffness", 1),
                    ["gravityPower"] = Avg("gravityPower", 0),
                    ["gravityDir"] = VecFromArray(dir),
                    ["dragForce"] = Math.Max(0, Math.Min(1, Avg("dragForce", 0.5))),
                    ["center"] = (int?)spring["center"] ?? -1, // UniVRM uses -1 for world-space springs.
                    ["hitRadius"] = Math.Max(0, Avg("hitRadius", 0)),
                    ["bones"] = new JArray((int)first["node"]),
                    ["colliderGroups"] = new JArray(refs.OrderBy(x => x)),
                    // VRM0統合専用の一時メタデータ。最終JSONからはVrm0SpringBoneMergerが除去する。
                    ["transmuteJointCount"] = joints.Count,
                    ["transmuteInfluence"] = (double?)spring["transmuteInfluence"] ?? 0d,
                    ["transmuteExplicitJoints"] = new JArray(joints.Cast<JObject>().Select(j => (int)j["node"])),
                    ["transmuteJointData"] = joints.DeepClone()
                });
                if ((bool?)spring["transmuteCalibrated"] == true)
                    ((JObject)boneGroups[boneGroups.Count - 1])["transmuteCalibrated"] = true;
                SpringGravityAverage.Apply((JObject)boneGroups[boneGroups.Count - 1], joints.Cast<JObject>().Take(Math.Max(0, joints.Count - 1)));
            }
            int sourceSpringCount = (spring1?["springs"] as JArray ?? new JArray()).Count;
            // Snapshot the pre-conversion roots before topology/merge mutate boneGroups in place,
            // so the final invariant can detect a spring that any stage silently dropped.
            var sourceRoots = boneGroups.OfType<JObject>()
                .Select(group => (int?)group["bones"]?[0])
                .Where(root => root.HasValue).Select(root => root.Value).Distinct().ToArray();
            var topologyResult = Vrm0SpringTopologyConverter.Apply(boneGroups, glb.Nodes, report,
                options.vrm0PreserveNestedRootMotion);
            var limitBoundsByRoot = ApplyVrm0LimitBounds(boneGroups, glb.Nodes, pose, report,
                out var fixedLimitRoots, out int fixedLimitChainCount);
            var calibratedProfiles = FitRetainedGroups(boneGroups, pose, out var calibratedGravityProfiles);
            ReportFixedVrm0LimitDecisions(boneGroups, glb.Nodes, pose, fixedLimitRoots,
                calibratedProfiles, report);
            ReportUncalibratedVrm0LimitDecisions(boneGroups, glb.Nodes, pose, limitBoundsByRoot,
                calibratedProfiles, report);
            var vrm0CageSpecs = options.vrm0VirtualLimitCage
                ? SpringLimitColliderBuilder.CaptureVrm0Specs(boneGroups)
                : null;
            // Vrm0SpringBoneMerger removes transmuteJointData, so capture the expanded
            // per-joint radii before it runs; the group-level limit is applied after plane fitting.
            var vrm0HitRadii = StableSpringConversion.CaptureVrm0HitRadii(boneGroups);
            Vrm0SpringBoneMerger.Apply(result, glb.Nodes, options, report);
            result["boneGroups"] = FitAndSplitCalibratedGroups((JArray)result["boneGroups"], calibratedProfiles,
                calibratedGravityProfiles, report);
            RemoveFixedVrm0Roots(result, fixedLimitRoots);
            ReportNestedFixedVrm0Roots(result, fixedLimitRoots, pose, report);
            SeparateMixedVrm0Groups(result, limitBoundsByRoot);
            var cagedRoots = options.vrm0VirtualLimitCage
                ? SpringLimitColliderBuilder.ApplyVrm0VirtualLimitCage(result, glb.Nodes, pose,
                    vrm0CageSpecs, limitBoundsByRoot, options.vrm0VirtualLimitCageMaxColliders, report)
                : new HashSet<int>();
            foreach (JObject group in (JArray)result["boneGroups"])
            {
                var roots = ((JArray)group["bones"]).Values<int>().Where(r => !cagedRoots.Contains(r)).ToArray();
                ApplyVrm0LimitCompensation(group, roots, limitBoundsByRoot, calibratedProfiles, report);
            }
            // gravityDir is world-space Unity data in VRM0, unlike VRM1's glTF vector.
            // Do this AFTER topology/merge have averaged the VRM1 values.
            foreach (JObject group in result["boneGroups"] as JArray ?? new JArray())
                if (group["gravityDir"] is JObject gravity)
                    gravity["x"] = -((double?)gravity["x"] ?? 0);
            FitVrm0Planes((JArray)result["boneGroups"], v0Groups, glb.Nodes, pose, planeGroups, report);
            StableSpringConversion.FinalizeVrm0HitRadii(result, pose, vrm0HitRadii, report);
            int finalBoneGroupCount = (result["boneGroups"] as JArray ?? new JArray()).Count;
            ReportLostVrm0SpringRoots(sourceRoots, result, pose, report, fixedLimitRoots,
                topologyResult.skippedOverlapRoots);
            report?.Add(Severity.Info, "VRM0_SPRING_FINAL_COUNT", "",
                Localizer.Format("report.VRM0_SPRING_FINAL_COUNT", sourceSpringCount, finalBoneGroupCount,
                    v0Groups.Count, fixedLimitRoots.Count, topologyResult.skippedOverlap));
            if (sourceSpringCount > 0 && finalBoneGroupCount == 0 && fixedLimitChainCount < sourceSpringCount)
                throw new InvalidDataException("VRM 0.x SpringBone変換後のboneGroupsが0件です。壊れたVRMを出力しないため停止しました。出力レポートのVRM0_SPRING_*警告を確認してください。");
            return result;
        }

        internal static void SeparateMixedVrm0Groups(JObject result, Dictionary<int, float> limitBoundsByRoot)
        {
            if (limitBoundsByRoot == null || limitBoundsByRoot.Count == 0) return;
            var groups = result["boneGroups"] as JArray ?? new JArray();
            var separated = new JArray();
            foreach (JObject group in groups.OfType<JObject>())
            {
                var roots = (group["bones"] as JArray ?? new JArray()).Values<int>().ToArray();
                bool hasLimited = roots.Any(limitBoundsByRoot.ContainsKey);
                if (!hasLimited || roots.Length <= 1)
                {
                    separated.Add(group.DeepClone());
                    continue;
                }

                // A merged VRM0 group has one stiffness/drag pair for every root. If roots
                // have different bounds, fitting that pair to the tightest limit can freeze
                // otherwise movable chains. Give every constrained root its own group before
                // compensation; also isolate any unconstrained roots from those settings.
                foreach (int root in roots)
                {
                    var clone = (JObject)group.DeepClone();
                    clone["bones"] = new JArray(root);
                    separated.Add(clone);
                }
            }
            result["boneGroups"] = separated;
        }

        internal static Dictionary<int, float> ApplyVrm0LimitBounds(JArray boneGroups, JArray nodes,
            SpringRestPose pose, AvatarReport report, out HashSet<int> fixedRoots, out int fixedChainCount)
        {
            fixedChainCount = 0;
            fixedRoots = new HashSet<int>();
            var boundsByRoot = new Dictionary<int, float>();
            for (int i = 0; i < boneGroups.Count; i++)
            {
                var group = boneGroups[i] as JObject;
                if (group == null || !TryGetVrm0ChainLimitBoundDegrees(group, nodes, pose,
                    out float boundDegrees))
                    continue;
                var roots = group["bones"] as JArray;
                if (roots == null || roots.Count == 0) continue;
                int root = (int)roots[0];
                if (boundDegrees <= FixedVrm0Degrees)
                {
                    fixedRoots.Add(root);
                    fixedChainCount++;
                }
                else
                {
                    boundsByRoot[root] = boundDegrees;
                }
            }
            return boundsByRoot;
        }

        internal static void ReportFixedVrm0LimitDecisions(JArray boneGroups, JArray nodes,
            SpringRestPose pose, HashSet<int> fixedRoots,
            Dictionary<int, (double Length, double Stiffness, double Drag)[]> calibratedProfiles,
            AvatarReport report)
        {
            if (boneGroups == null || fixedRoots == null || fixedRoots.Count == 0) return;
            foreach (int root in fixedRoots)
            {
                var group = boneGroups.OfType<JObject>().FirstOrDefault(candidate =>
                    (candidate["bones"] as JArray)?.Values<int>().Contains(root) == true);
                if (group == null || !TryGetVrm0ChainLimitBoundDegrees(group, nodes, pose,
                    out float boundDegrees))
                    continue;

                (double Length, double Stiffness, double Drag)[] profile = null;
                if (calibratedProfiles == null || !calibratedProfiles.TryGetValue(root, out profile))
                    TryGetVrm0ChainModelProfile(group, nodes, pose, root, out profile);
                string peakText = TryGetVrm0ModeledPeakDegrees(group, profile,
                    out double uncompensatedPeakDegrees)
                    ? $"{uncompensatedPeakDegrees:F1} deg" : "unavailable";
                report?.Add(Severity.Info, "SPRING_CHAIN_FIXED", root.ToString(),
                    $"VRM0 bound {boundDegrees:F1} deg, uncompensated modeled peak {peakText}, " +
                    "decision fixed; VRM0 has no angle limit and the source bound is at most " +
                    $"{FixedVrm0Degrees:F1} deg");
            }
        }

        internal static void ReportUncalibratedVrm0LimitDecisions(JArray boneGroups, JArray nodes,
            SpringRestPose pose, Dictionary<int, float> boundsByRoot,
            Dictionary<int, (double Length, double Stiffness, double Drag)[]> calibratedProfiles,
            AvatarReport report)
        {
            if (boneGroups == null || boundsByRoot == null || boundsByRoot.Count == 0) return;
            foreach (JObject group in boneGroups.OfType<JObject>())
            {
                foreach (int root in (group["bones"] as JArray ?? new JArray()).Values<int>())
                {
                    if (!boundsByRoot.TryGetValue(root, out float boundDegrees) ||
                        calibratedProfiles != null && calibratedProfiles.ContainsKey(root))
                        continue;

                    if (!TryGetVrm0ChainModelProfile(group, nodes, pose, root, out var profile) ||
                        !TryGetVrm0ModeledPeakDegrees(group, profile, out double uncompensatedPeakDegrees))
                    {
                        report?.Add(Severity.Info, "SPRING_LIMIT_APPROXIMATED_VRM0", root.ToString(),
                            $"VRM0 bound {boundDegrees:F1} deg, uncompensated modeled peak unavailable, " +
                            "decision unchanged; no calibrated response profile was available");
                        continue;
                    }

                    report?.Add(Severity.Info, "SPRING_LIMIT_APPROXIMATED_VRM0", root.ToString(),
                        $"VRM0 bound {boundDegrees:F1} deg, uncompensated modeled peak " +
                        $"{uncompensatedPeakDegrees:F1} deg, decision unchanged, " +
                        $"modeled peak after {uncompensatedPeakDegrees:F1} deg; no calibrated response profile was available");
                }
            }
        }

        private static bool TryGetVrm0ChainModelProfile(JObject group, JArray nodes,
            SpringRestPose pose, int root,
            out (double Length, double Stiffness, double Drag)[] profile)
        {
            profile = Array.Empty<(double Length, double Stiffness, double Drag)>();
            var explicitJoints = group?["transmuteExplicitJoints"] as JArray;
            var jointData = group?["transmuteJointData"] as JArray;
            if (explicitJoints == null || jointData == null || nodes == null || pose == null) return false;

            int start = -1;
            int count = Math.Min(explicitJoints.Count, jointData.Count);
            for (int i = 0; i < count; i++)
                if ((int)explicitJoints[i] == root)
                {
                    start = i;
                    break;
                }
            if (start < 0 || start + 1 >= count) return false;

            var segments = new List<(double Length, double Stiffness, double Drag)>();
            for (int i = start; i + 1 < count; i++)
            {
                var joint = jointData[i] as JObject;
                var next = jointData[i + 1] as JObject;
                int node = (int?)joint?["node"] ?? -1;
                int nextNode = (int?)next?["node"] ?? -1;
                if (joint == null || next == null || node < 0 || node >= nodes.Count ||
                    nextNode < 0 || nextNode >= nodes.Count)
                    return false;

                Vector3 head = pose.Matrix(node).MultiplyPoint3x4(Vector3.zero);
                Vector3 tail = pose.Matrix(nextNode).MultiplyPoint3x4(Vector3.zero);
                double length = Vector3.Distance(head, tail);
                double stiffness = (double?)joint["stiffness"] ?? 1d;
                double drag = (double?)joint["dragForce"] ?? 0.5d;
                if (double.IsNaN(length) || double.IsInfinity(length) || length <= 1e-6d ||
                    double.IsNaN(stiffness) || double.IsInfinity(stiffness) ||
                    double.IsNaN(drag) || double.IsInfinity(drag))
                    return false;
                segments.Add((length, stiffness, drag));
            }
            if (segments.Count == 0) return false;
            profile = segments.ToArray();
            return true;
        }

        private static bool TryGetVrm0ModeledPeakDegrees(JObject group,
            (double Length, double Stiffness, double Drag)[] profile,
            out double peakDegrees)
        {
            peakDegrees = 0d;
            if (profile == null || profile.Length == 0) return false;
            double stiffness = (double?)group?["stiffiness"] ?? 1d;
            double drag = (double?)group?["dragForce"] ?? 0.5d;
            if (double.IsNaN(stiffness) || double.IsInfinity(stiffness) ||
                double.IsNaN(drag) || double.IsInfinity(drag))
                return false;
            peakDegrees = TipDeflectionDegrees(profile, stiffness, drag).PeakDegrees;
            return !double.IsNaN(peakDegrees) && !double.IsInfinity(peakDegrees);
        }

        internal static void RemoveFixedVrm0Roots(JObject secondaryAnimation, HashSet<int> fixedRoots)
        {
            if (secondaryAnimation == null || fixedRoots == null || fixedRoots.Count == 0) return;
            var groups = secondaryAnimation["boneGroups"] as JArray;
            if (groups == null) return;
            for (int i = groups.Count - 1; i >= 0; i--)
            {
                var group = groups[i] as JObject;
                var roots = (group?["bones"] as JArray ?? new JArray()).Values<int>()
                    .Where(root => !fixedRoots.Contains(root)).ToArray();
                if (roots.Length == 0)
                    groups.RemoveAt(i);
                else if (roots.Length != (group["bones"] as JArray).Count)
                    group["bones"] = new JArray(roots);
            }
        }

        internal static void ReportLostVrm0SpringRoots(IEnumerable<int> sourceRoots,
            JObject secondaryAnimation, SpringRestPose pose, AvatarReport report,
            HashSet<int> fixedRoots = null, HashSet<int> overlapSkippedRoots = null)
        {
            if (sourceRoots == null || secondaryAnimation == null || pose == null) return;
            var outputRoots = (secondaryAnimation["boneGroups"] as JArray ?? new JArray())
                .OfType<JObject>()
                .SelectMany(group => (group["bones"] as JArray ?? new JArray()).Values<int>())
                .Distinct().ToArray();
            foreach (int root in sourceRoots.Distinct())
            {
                if (outputRoots.Contains(root) || outputRoots.Any(candidate => pose.IsAncestor(candidate, root)))
                    continue;
                if (fixedRoots != null && fixedRoots.Contains(root)) continue;
                if (overlapSkippedRoots != null && overlapSkippedRoots.Contains(root)) continue;
                report?.Add(Severity.Warning, "VRM0_SPRING_ROOT_LOST", root.ToString(),
                    "VRM 0.x変換中にSpringのrootが出力boneGroupsへ引き継がれませんでした。祖先Springの再帰対象にも含まれないため、この揺れ物は静止します。");
            }
        }

        private static void ReportNestedFixedVrm0Roots(JObject secondaryAnimation, HashSet<int> fixedRoots,
            SpringRestPose pose, AvatarReport report)
        {
            if (secondaryAnimation == null || fixedRoots == null || fixedRoots.Count == 0) return;
            var activeRoots = (secondaryAnimation["boneGroups"] as JArray ?? new JArray())
                .OfType<JObject>()
                .SelectMany(group => (group["bones"] as JArray ?? new JArray()).Values<int>())
                .ToArray();
            foreach (int fixedRoot in fixedRoots)
                if (activeRoots.Any(activeRoot => pose.IsAncestor(activeRoot, fixedRoot)))
                    report?.Add(Severity.Warning, "SPRING_FIXED_NESTED_VRM0", fixedRoot.ToString(),
                        "VRM 0.x recursively simulates descendants from a surviving spring root; this fixed chain may still move.");
        }

        internal static bool TryGetVrm0ChainLimitBoundDegrees(JObject group, JArray nodes,
            SpringRestPose pose, out float boundDegrees)
        {
            boundDegrees = 0;
            var roots = group?["bones"] as JArray;
            var explicitJoints = group?["transmuteExplicitJoints"] as JArray;
            var jointData = group?["transmuteJointData"] as JArray;
            if (roots == null || roots.Count == 0 || explicitJoints == null || jointData == null)
                return false;

            int root = (int)roots[0];
            int start = -1;
            int count = Math.Min(explicitJoints.Count, jointData.Count);
            for (int i = 0; i < count; i++)
                if ((int)explicitJoints[i] == root)
                {
                    start = i;
                    break;
                }
            if (start < 0 || start + 1 >= count) return false;

            var jointBounds = new List<(float BoundDegrees, double SegmentLength)>();
            double totalLength = 0;
            for (int i = start; i + 1 < count; i++)
            {
                var joint = jointData[i] as JObject;
                var next = jointData[i + 1] as JObject;
                var pending = joint?[Vrm1SpringLimitWriter.Vrm0PendingProperty] as JObject;
                if (joint == null || next == null || pending == null ||
                    !Enum.TryParse((string)pending["type"], out PhysBoneLimitType type) ||
                    type == PhysBoneLimitType.None)
                    return false;

                int node = (int?)joint["node"] ?? -1;
                int nextNode = (int?)next["node"] ?? -1;
                if (node < 0 || node >= nodes.Count || nextNode < 0 || nextNode >= nodes.Count)
                    return false;

                Matrix4x4 jointMatrix = pose.Matrix(node);
                Vector3 jointPosition = jointMatrix.MultiplyPoint3x4(Vector3.zero);
                Vector3 nextPosition = pose.Matrix(nextNode).MultiplyPoint3x4(Vector3.zero);
                Vector3 boneAxis = jointMatrix.inverse.MultiplyPoint3x4(nextPosition);
                boneAxis = Vector3.Scale(boneAxis, jointMatrix.lossyScale);
                if (!IsFinite(boneAxis) || boneAxis.sqrMagnitude < 1e-12f)
                    return false;
                boneAxis.Normalize();
                double segmentLength = Vector3.Distance(jointPosition, nextPosition);
                if (double.IsNaN(segmentLength) || double.IsInfinity(segmentLength) || segmentLength <= 1e-6d)
                    return false;

                var rotationValues = pending["limitRotation"] as JArray;
                Quaternion limitRotation = rotationValues != null && rotationValues.Count == 4
                    ? new Quaternion((float)rotationValues[0], (float)rotationValues[1],
                        (float)rotationValues[2], (float)rotationValues[3])
                    : Quaternion.identity;
                if (!TryGetVrm0LimitJointBoundDegrees(type,
                    (float?)pending["maxAngleXDeg"] ?? 0f, (float?)pending["maxAngleZDeg"] ?? 0f,
                    limitRotation, boneAxis, out float jointBound))
                    return false;

                jointBounds.Add((jointBound, segmentLength));
                totalLength += segmentLength;
            }
            if (jointBounds.Count == 0 || totalLength <= 1e-6d ||
                double.IsNaN(totalLength) || double.IsInfinity(totalLength)) return false;

            // The modeled response is the angle of the whole root-to-tip chain. A small
            // rotation at joint i moves the tip by at most theta_i * downstreamLength_i
            // (radians); dividing by total chain length gives the tip-angle bound. In
            // degrees this is sum(bound_i * downstreamLength_i / totalLength), so each
            // per-joint limit and the modeled peak are both whole-chain tip angles.
            double downstreamLength = totalLength;
            double accumulatedTipDegrees = 0d;
            foreach (var joint in jointBounds)
            {
                accumulatedTipDegrees += joint.BoundDegrees * (downstreamLength / totalLength);
                downstreamLength = Math.Max(0d, downstreamLength - joint.SegmentLength);
            }
            if (double.IsNaN(accumulatedTipDegrees) || double.IsInfinity(accumulatedTipDegrees)) return false;
            boundDegrees = (float)Math.Min(180d, accumulatedTipDegrees);
            return true;
        }

        internal static bool TryGetVrm0LimitJointBoundDegrees(PhysBoneLimitType type,
            float maxAngleXDegrees, float maxAngleZDegrees, Quaternion limitRotationUnity,
            Vector3 boneAxisGltf, out float boundDegrees)
        {
            boundDegrees = 0;
            if (!IsFinite(maxAngleXDegrees) || !IsFinite(maxAngleZDegrees) || !IsFinite(boneAxisGltf) ||
                boneAxisGltf.sqrMagnitude < 1e-12f || !IsFinite(limitRotationUnity))
                return false;

            float widestAngleDegrees;
            if (type == PhysBoneLimitType.Angle || type == PhysBoneLimitType.Hinge)
                widestAngleDegrees = Mathf.Abs(maxAngleXDegrees);
            else if (type == PhysBoneLimitType.Polar)
                widestAngleDegrees = Mathf.Abs(maxAngleXDegrees) + Mathf.Abs(maxAngleZDegrees);
            else
                return false;

            Vector3 restDirection = boneAxisGltf.normalized;
            Quaternion limitFrame = Vrm1SpringLimitWriter.AxisRotation(restDirection) *
                Vrm1SpringLimitWriter.BuildLimitRotation(limitRotationUnity);
            Vector3 limitAxis = (limitFrame * Vector3.up).normalized;
            float restAxisOffsetDegrees = Vector3.Angle(restDirection, limitAxis);
            boundDegrees = Mathf.Min(180f,
                restAxisOffsetDegrees + Mathf.Min(180f, widestAngleDegrees));
            return IsFinite(boundDegrees);
        }

        internal static void ApplyVrm0LimitCompensation(JObject group, int[] roots,
            Dictionary<int, float> boundsByRoot,
            Dictionary<int, (double Length, double Stiffness, double Drag)[]> profiles,
            AvatarReport report)
        {
            var constrained = new List<(int Root, double Bound,
                (double Length, double Stiffness, double Drag)[] Profile)>();
            foreach (int root in roots ?? Array.Empty<int>())
                if (boundsByRoot != null && boundsByRoot.TryGetValue(root, out float bound) &&
                    bound > 0f && IsFinite(bound) &&
                    profiles != null && profiles.TryGetValue(root, out var profile) && profile.Length > 0)
                    constrained.Add((root, bound, profile));
            if (constrained.Count == 0) return;

            double currentStiffness = (double?)group["stiffiness"] ?? 1d;
            if (double.IsNaN(currentStiffness) || double.IsInfinity(currentStiffness)) currentStiffness = 1d;
            double startStiffness = Math.Max(0d, Math.Min(Vrm0LimitMaxStiffness, currentStiffness));
            double effectiveMaxStiffness = Math.Min(Vrm0LimitMaxStiffness,
                Math.Max(startStiffness * Vrm0LimitMaxStiffnessMultiplier, startStiffness));
            double currentDrag = (double?)group["dragForce"] ?? 0.5d;
            if (double.IsNaN(currentDrag) || double.IsInfinity(currentDrag)) currentDrag = 0.5d;
            currentDrag = Math.Max(0d, Math.Min(1d, currentDrag));

            double chosenStiffness = currentStiffness;
            double chosenDrag = currentDrag;
            var beforeResponses = constrained.Select(chain =>
                (chain.Root, chain.Bound, Response: TipDeflectionDegrees(chain.Profile, currentStiffness, currentDrag)))
                .ToArray();
            bool needsCompensation = beforeResponses.Any(item =>
                item.Response.PeakDegrees > item.Bound * Vrm0LimitCompensationThreshold + 1e-4d);
            bool compensationApplied = false;
            if (needsCompensation)
            {
                chosenStiffness = startStiffness;
                double MaximumPeakRatio(double stiffness, double drag)
                {
                    double ratio = 0d;
                    foreach (var chain in constrained)
                    {
                        var response = TipDeflectionDegrees(chain.Profile, stiffness, drag);
                        ratio = Math.Max(ratio, response.PeakDegrees / chain.Bound);
                    }
                    return ratio;
                }

                if (TryFindStiffnessClosestToBound(startStiffness, effectiveMaxStiffness,
                    stiffness => MaximumPeakRatio(stiffness, currentDrag), out double fittedStiffness))
                {
                    chosenStiffness = fittedStiffness;
                    compensationApplied = true;
                }
                else
                {
                    double higherDrag = Math.Min(Vrm0LimitCompensatedDragCap,
                        Math.Max(currentDrag, currentDrag + Vrm0LimitMaxDragIncrease));
                    if (higherDrag > currentDrag && TryFindStiffnessClosestToBound(startStiffness,
                        effectiveMaxStiffness,
                        stiffness => MaximumPeakRatio(stiffness, higherDrag), out fittedStiffness))
                    {
                        chosenDrag = higherDrag;
                        chosenStiffness = fittedStiffness;
                        compensationApplied = true;
                    }
                    else
                    {
                        chosenStiffness = effectiveMaxStiffness;
                        chosenDrag = higherDrag;
                        compensationApplied = chosenStiffness != currentStiffness || chosenDrag != currentDrag;
                    }
                }
            }

            if (chosenStiffness != currentStiffness) group["stiffiness"] = chosenStiffness;
            if (chosenDrag != currentDrag) group["dragForce"] = chosenDrag;
            string decision = chosenStiffness != currentStiffness || chosenDrag != currentDrag
                ? "compensated" : "unchanged";
            foreach (var before in beforeResponses)
            {
                var chain = constrained.First(item => item.Root == before.Root);
                var response = TipDeflectionDegrees(chain.Profile, chosenStiffness, chosenDrag);
                string fitStatus = !needsCompensation
                    ? "; no compensation applied because the modeled peak is within 10% of the source bound"
                    : response.PeakDegrees > chain.Bound + 1e-4d
                        ? "; stiffness cap reached and the modeled peak still exceeds the source bound"
                        : compensationApplied ? "; compensated toward the source tip bound"
                        : "; stiffness cap selected to fit another chain; this chain is within the source bound";
                report?.Add(Severity.Info, "SPRING_LIMIT_APPROXIMATED_VRM0", before.Root.ToString(),
                    $"VRM0 bound {chain.Bound:F1} deg, uncompensated modeled peak " +
                    $"{before.Response.PeakDegrees:F1} deg, decision {decision}; " +
                    $"stiffness {chosenStiffness:F3}, " +
                    $"drag {chosenDrag:F3}, modeled peak before {before.Response.PeakDegrees:F1} deg, " +
                    $"after {response.PeakDegrees:F1} deg (steady {response.SteadyDegrees:F1} deg){fitStatus}");
            }
        }

        private static bool TryFindStiffnessClosestToBound(double low, double high,
            Func<double, double> maximumPeakRatio, out double chosenStiffness)
        {
            const int searchSamples = 64;
            const double targetRatio = 1d;
            chosenStiffness = low;
            double bestStiffness = low;
            if (double.IsNaN(low) || double.IsInfinity(low) || double.IsNaN(high) ||
                double.IsInfinity(high) || high <= low || maximumPeakRatio == null)
                return false;

            var samples = new (double Stiffness, double PeakRatio)[searchSamples + 1];
            bool foundBelowBound = false;
            double bestPeakRatio = double.NegativeInfinity;
            void Consider(double stiffness, double ratio)
            {
                if (double.IsNaN(ratio) || double.IsInfinity(ratio) || ratio > targetRatio) return;
                if (foundBelowBound && ratio <= bestPeakRatio) return;
                foundBelowBound = true;
                bestPeakRatio = ratio;
                bestStiffness = stiffness;
            }

            double Evaluate(double stiffness)
            {
                double ratio = maximumPeakRatio(stiffness);
                return double.IsNaN(ratio) ? double.PositiveInfinity : ratio;
            }

            for (int i = 0; i <= searchSamples; i++)
            {
                double fraction = (double)i / searchSamples;
                double stiffness = low > 0d
                    ? low * Math.Pow(high / low, fraction)
                    : low + (high - low) * fraction;
                double ratio = Evaluate(stiffness);
                samples[i] = (stiffness, ratio);
                Consider(stiffness, ratio);
            }

            // Refine every sampled crossing from above the bound to at or below it.
            // Selecting the closest modeled peak from below targets the bound directly;
            // the cap is returned only when the sampled search finds no fitting stiffness.
            for (int i = 1; i < samples.Length; i++)
            {
                var previous = samples[i - 1];
                var current = samples[i];
                if (previous.PeakRatio <= targetRatio || current.PeakRatio > targetRatio) continue;
                double lower = previous.Stiffness;
                double upper = current.Stiffness;
                for (int iteration = 0; iteration < 32; iteration++)
                {
                    double middle = (lower + upper) * 0.5d;
                    if (Evaluate(middle) > targetRatio) lower = middle;
                    else upper = middle;
                }
                Consider(upper, Evaluate(upper));
            }
            if (foundBelowBound) chosenStiffness = bestStiffness;
            return foundBelowBound;
        }

        internal static (double PeakDegrees, double SteadyDegrees) TipDeflectionDegrees(
            (double Length, double Stiffness, double Drag)[] profile, double stiffness, double drag)
        {
            // Match the harness's 120-frame observation window so the final sample is
            // also checked as the steady-state estimate for the normalized step model.
            // The whole-chain tip angle is atan(|1 - tipResponse / totalRestLength| *
            // tan(stepInput)); both this modeled peak and TryGetVrm0ChainLimitBoundDegrees
            // therefore compare full-chain tip deflection in degrees.
            double[] response = TipResponse(profile, stiffness, drag, Vrm0LimitResponseSamples);
            double inputSlope = Math.Tan(Vrm0LimitStepInputDegrees * Math.PI / 180d);
            double ToDegrees(double normalizedResponse)
            {
                double deflectionSlope = Math.Abs(1d - normalizedResponse) * inputSlope;
                double degrees = Math.Atan(deflectionSlope) * 180d / Math.PI;
                return double.IsNaN(degrees) || double.IsInfinity(degrees)
                    ? double.PositiveInfinity : degrees;
            }
            double peak = response.Length == 0 ? 0 : response.Max(ToDegrees);
            double steady = response.Length == 0 ? 0 : ToDegrees(response[response.Length - 1]);
            return (peak, steady);
        }

        private const int TipSamples = 36;
        private const double TipStepSeconds = StableSpringConversion.CalibrationStepSeconds;

        private static Dictionary<int, (double Length, double Stiffness, double Drag)[]> FitRetainedGroups(
            JArray groups, SpringRestPose pose, out Dictionary<int, CalibratedGravityProfile> gravityProfiles)
        {
            var profiles = new Dictionary<int, (double Length, double Stiffness, double Drag)[]>();
            gravityProfiles = new Dictionary<int, CalibratedGravityProfile>();
            foreach (JObject group in groups)
            {
                if ((bool?)group["transmuteCalibrated"] != true) continue;
                group.Remove("transmuteCalibrated");
                int root = (int)group["bones"][0];
                gravityProfiles[root] = CalibratedGravityProfile.FromGroup(group);
                var joints = ((JArray)group["transmuteJointData"]).Cast<JObject>()
                    .SkipWhile(joint => (int)joint["node"] != root).ToArray();
                var profile = new List<(double Length, double Stiffness, double Drag)>();
                for (int i = 0; i + 1 < joints.Length; i++)
                {
                    var head = pose.Matrix((int)joints[i]["node"]).MultiplyPoint3x4(Vector3.zero);
                    var tail = pose.Matrix((int)joints[i + 1]["node"]).MultiplyPoint3x4(Vector3.zero);
                    double length = Vector3.Distance(head, tail);
                    if (length > 1e-6)
                        profile.Add((length, (double?)joints[i]["stiffness"] ?? 1d, (double?)joints[i]["dragForce"] ?? .5d));
                }
                if (profile.Count == 0) continue;
                profiles.Add(root, profile.ToArray());
                FitTipResponse(group, new[] { profiles[root] });
            }
            return profiles;
        }

        // The merger weights absolute drag lightly, so chains with distinct Pull/Momentum can
        // share one VRM0 group; a single stiffness/drag pair then reproduces none of them (rig
        // cases 007/008/029-031 exported a frozen drag 0.465 across Momentum 0.1-0.9). Fit each
        // merged calibrated group, but split it into per-chain groups when the calibrated spread
        // is too large for one pair, restoring each chain's own parameters. Identical chains
        // (the common multi-strand hair case) have zero spread and stay merged.
        internal static JArray FitAndSplitCalibratedGroups(JArray boneGroups,
            Dictionary<int, (double Length, double Stiffness, double Drag)[]> calibratedProfiles,
            AvatarReport report)
        {
            return FitAndSplitCalibratedGroups(boneGroups, calibratedProfiles, null, report);
        }

        internal static JArray FitAndSplitCalibratedGroups(JArray boneGroups,
            Dictionary<int, (double Length, double Stiffness, double Drag)[]> calibratedProfiles,
            IReadOnlyDictionary<int, CalibratedGravityProfile> calibratedGravityProfiles,
            AvatarReport report)
        {
            var fitted = new JArray();
            int splitCount = 0;
            foreach (JObject group in boneGroups)
            {
                var roots = ((JArray)group["bones"]).Values<int>().ToArray();
                if (roots.Length > 1 && roots.All(calibratedProfiles.ContainsKey))
                {
                    var profiles = roots.Select(root => calibratedProfiles[root]).ToArray();
                    bool stiffnessOrDragSpread = CalibratedSpreadExceedsTolerance(profiles);
                    bool gravitySpread = calibratedGravityProfiles != null &&
                        roots.All(calibratedGravityProfiles.ContainsKey) &&
                        CalibratedGravitySpreadExceedsTolerance(roots.Select(root => calibratedGravityProfiles[root]));
                    if (stiffnessOrDragSpread || gravitySpread)
                    {
                        for (int i = 0; i < roots.Length; i++)
                        {
                            var split = (JObject)group.DeepClone();
                            split["bones"] = new JArray(roots[i]);
                            FitTipResponse(split, new[] { profiles[i] });
                            if (calibratedGravityProfiles != null &&
                                calibratedGravityProfiles.TryGetValue(roots[i], out var gravity))
                                gravity.Apply(split);
                            fitted.Add(split);
                        }
                        splitCount++;
                        continue;
                    }
                    FitTipResponse(group, profiles);
                }
                fitted.Add(group);
            }
            if (splitCount > 0)
                report?.Add(Severity.Info, "SPRING_VRM0_CALIBRATION_SPLIT", "",
                    $"VRM 0.x統合グループのうち校正済み応答または重力ベクトルの差が大きい {splitCount} 件をチェーン別のグループへ分離し、各チェーンのPull/Momentum/Stiffness/Gravityを反映しました。");
            return fitted;
        }

        internal static bool CalibratedGravitySpreadExceedsTolerance(
            IEnumerable<CalibratedGravityProfile> profiles)
        {
            var vectors = profiles.Select(profile =>
                (X: profile.Power * profile.X, Y: profile.Power * profile.Y, Z: profile.Power * profile.Z)).ToArray();
            if (vectors.Length < 2) return false;

            double Magnitude((double X, double Y, double Z) vector) =>
                Math.Sqrt(vector.X * vector.X + vector.Y * vector.Y + vector.Z * vector.Z);
            double maximumMagnitude = vectors.Max(Magnitude);
            double tolerance = Math.Max(CalibratedGravityAbsoluteSpreadTolerance,
                maximumMagnitude * CalibratedGravityRelativeSpreadTolerance);
            for (int i = 0; i < vectors.Length; i++)
            for (int j = i + 1; j < vectors.Length; j++)
            {
                double x = vectors[i].X - vectors[j].X;
                double y = vectors[i].Y - vectors[j].Y;
                double z = vectors[i].Z - vectors[j].Z;
                if (Math.Sqrt(x * x + y * y + z * z) > tolerance) return true;
            }
            return false;
        }

        // A VRM0 boneGroup shares one stiffness/drag pair across all roots. The agreement
        // band allows ~30% peak deviation; the step model shows a 0.18 drag spread moves the
        // tip peak ~16% and a 0.27 relative stiffness spread moves the measured ratio ~17%
        // (rig cases 029-031 and 049/050). Keep the compromise well inside that by splitting
        // when the calibrated spread exceeds these tolerances.
        private const double CalibratedDragSpreadTolerance = 0.10;
        private const double CalibratedStiffnessSpreadTolerance = 0.15;
        private const double CalibratedGravityAbsoluteSpreadTolerance = 0.05;
        private const double CalibratedGravityRelativeSpreadTolerance = 0.15;

        internal static bool CalibratedSpreadExceedsTolerance(
            (double Length, double Stiffness, double Drag)[][] profiles)
        {
            double minStiffness = double.MaxValue, maxStiffness = 0;
            double minDrag = double.MaxValue, maxDrag = 0;
            foreach (var profile in profiles)
                foreach (var joint in profile)
                {
                    minStiffness = Math.Min(minStiffness, joint.Stiffness);
                    maxStiffness = Math.Max(maxStiffness, joint.Stiffness);
                    minDrag = Math.Min(minDrag, joint.Drag);
                    maxDrag = Math.Max(maxDrag, joint.Drag);
                }
            double stiffnessSpread = maxStiffness > 1e-9
                ? (maxStiffness - minStiffness) / maxStiffness
                : 0;
            return maxDrag - minDrag > CalibratedDragSpreadTolerance ||
                stiffnessSpread > CalibratedStiffnessSpreadTolerance;
        }

        internal static void FitTipResponse(JObject group, (double Length, double Stiffness, double Drag)[][] profiles)
        {
            var joints = profiles.SelectMany(profile => profile).ToArray();
            double minStiffness = joints.Min(joint => joint.Stiffness), maxStiffness = joints.Max(joint => joint.Stiffness);
            double minDrag = joints.Min(joint => joint.Drag), maxDrag = joints.Max(joint => joint.Drag);
            if (minStiffness == maxStiffness && minDrag == maxDrag)
            {
                group["stiffiness"] = minStiffness;
                group["dragForce"] = minDrag;
                return;
            }
            var targets = profiles.Select(profile => TipResponse(profile)).ToArray();
            double Cost(double stiffness, double drag)
            {
                double error = 0;
                for (int i = 0; i < profiles.Length; i++)
                {
                    var response = TipResponse(profiles[i], stiffness, drag);
                    double peak = 0;
                    for (int frame = 0; frame < TipSamples; frame++)
                    {
                        double delta = response[frame] - targets[i][frame];
                        peak = Math.Max(peak, Math.Abs(delta));
                        error += delta * delta;
                    }
                    error += 6 * peak * peak;
                }
                return error;
            }
            double bestStiffness = (minStiffness + maxStiffness) * .5, bestDrag = (minDrag + maxDrag) * .5;
            double stiffnessStep = (maxStiffness - minStiffness) * .5, dragStep = (maxDrag - minDrag) * .5;
            double best = Cost(bestStiffness, bestDrag);
            for (int pass = 0; pass < 5; pass++)
            {
                double originStiffness = bestStiffness, originDrag = bestDrag;
                for (int x = -1; x <= 1; x++)
                for (int y = -1; y <= 1; y++)
                {
                    if (x == 0 && y == 0) continue;
                    double stiffness = Math.Max(minStiffness, Math.Min(maxStiffness, originStiffness + x * stiffnessStep));
                    double drag = Math.Max(minDrag, Math.Min(maxDrag, originDrag + y * dragStep));
                    double error = Cost(stiffness, drag);
                    if (error >= best) continue;
                    best = error;
                    bestStiffness = stiffness;
                    bestDrag = drag;
                }
                stiffnessStep *= .5;
                dragStep *= .5;
            }
            group["stiffiness"] = bestStiffness;
            group["dragForce"] = bestDrag;
        }

        private static double[] TipResponse((double Length, double Stiffness, double Drag)[] profile,
            double? groupStiffness = null, double? groupDrag = null, int sampleCount = TipSamples)
        {
            // Small-angle projection of the UniVRM step for a straight chain. The
            // tip target records the effect of every upstream joint, including arm length.
            double length = profile.Sum(joint => joint.Length);
            var current = new double[profile.Length];
            var previous = new double[profile.Length];
            var response = new double[sampleCount];
            for (int frame = 0; frame < response.Length; frame++)
            {
                double head = 0, axis = 1;
                for (int i = 0; i < profile.Length; i++)
                {
                    var joint = profile[i];
                    double force = (groupStiffness ?? joint.Stiffness) * TipStepSeconds;
                    double drag = groupDrag ?? joint.Drag;
                    double candidate = current[i] + (current[i] - previous[i]) * (1 - drag) + force * axis;
                    axis = (candidate - head) / (joint.Length + force);
                    head += joint.Length * axis;
                    previous[i] = current[i];
                    current[i] = head;
                }
                response[frame] = head / length;
            }
            return response;
        }

        private static void FitVrm0Planes(JArray boneGroups, JArray colliderGroups, JArray nodes, SpringRestPose pose,
            Dictionary<int, JObject> planeGroups, AvatarReport report)
        {
            var rejected = new HashSet<int>();
            // The merger compares group indices. Fit each original plane once against all surviving users.
            var users = (from boneGroup in boneGroups.Cast<JObject>()
                         from reference in (JArray)boneGroup["colliderGroups"]
                         where planeGroups.ContainsKey((int)reference)
                         select (Group: boneGroup, Reference: reference)).ToLookup(user => (int)user.Reference);
            foreach (int index in planeGroups.Keys.OrderBy(i => i))
            {
                int node = (int)colliderGroups[index]["node"];
                var points = new List<(Vector3 Point, float HitRadius)>();
                var patches = new List<(Vector3 Root, float Reach)>();
                var chains = new List<(JObject Group, List<StableSpringConversion.Vrm0PlaneJoint> Joints)>();
                var references = new List<JToken>();
                foreach (var (group, reference) in users[index])
                {
                    if (!StableSpringConversion.TryGetVrm0PlaneChain(pose, nodes, group, node,
                        out var chainPoints, out var chainPatches, out var chainJoints))
                    {
                        reference.Remove();
                        report?.Add(Severity.Warning, "VRM0_PLANE_COLLIDER_SKIPPED", (string)group["comment"],
                            $"平面Collider {index} がSpringの揺れ範囲に含まれるか、有効な揺れ範囲がないため、このSpringへの参照を省略しました。");
                        continue;
                    }
                    points.AddRange(chainPoints);
                    patches.AddRange(chainPatches);
                    chains.Add((group, chainJoints));
                    references.Add(reference);
                }
                if (references.Count == 0)
                {
                    rejected.Add(index);
                    continue;
                }
                var matrix = pose.Matrix(node);
                var plane = planeGroups[index];
                var rest = new StableSpringConversion.Vrm0PlaneRest(matrix, plane, points);
                string initialDepths = $"平面 {index} の初期貫通点（ジョイント・末端）は {rest.PenetrationDepths.Count} 点" +
                    (rest.PenetrationDepths.Count > 0
                        ? $"、深さは {string.Join(" / ", rest.PenetrationDepths.Select(depth => $"{depth * 1000:F2}"))} mm。" : "。");
                string StepResult(int count, float depth) =>
                    $" 60 Hz の初回ステップ後、初期貫通が残る衝突判定末端は {count} 点（最大 {depth * 1000:F2} mm）。";

                float retreat = 0;
                int remainingTails = 0;
                float maxRemainingDepth = 0;
                if (StableSpringConversion.TryFitVrm0Plane(matrix, rest, patches,
                    out var spheres, out float radius, out float sag, out bool limited, out int discarded))
                    StableSpringConversion.VerifyVrm0PlaneStep(matrix, rest, chains, spheres, sag,
                        ref discarded, out retreat, out remainingTails, out maxRemainingDepth);
                if (spheres.Count == 0)
                {
                    if (StableSpringConversion.TryFitVrm0PlaneFallback(matrix, plane, rest,
                        out var fallback, out radius))
                    {
                        spheres.Add(fallback);
                        StableSpringConversion.VerifyVrm0PlaneStep(matrix, rest, chains, spheres, 0,
                            ref discarded, out retreat, out remainingTails, out maxRemainingDepth);
                        if (spheres.Count > 0)
                        {
                            colliderGroups[index]["colliders"] = spheres;
                            report?.Add(Severity.Warning, "VRM0_PLANE_COLLIDER_APPROXIMATED", node.ToString(),
                                $"格子近似を使えないため、平面Colliderを半径 {radius:F4} m の接球1個で近似しました。静止姿勢を避ける後退量は {retreat * 1000:F2} mm です。" +
                                initialDepths + StepResult(remainingTails, maxRemainingDepth));
                            continue;
                        }
                    }
                    foreach (var reference in references) reference.Remove();
                    rejected.Add(index);
                    report?.Add(Severity.Warning, "VRM0_PLANE_COLLIDER_SKIPPED", node.ToString(),
                        "平面Colliderの変換行列または揺れ範囲が不正か、初期貫通のない末端を押さずに球を配置できなかったため、近似を省略しました。" +
                        initialDepths);
                    continue;
                }
                colliderGroups[index]["colliders"] = spheres;
                var severity = discarded > 0 || limited || remainingTails > 0 ||
                    sag + retreat > StableSpringConversion.Vrm0PlaneSagTolerance + 0.000001f
                    ? Severity.Warning : Severity.Info;
                report?.Add(severity, "VRM0_PLANE_COLLIDER_APPROXIMATED", node.ToString(),
                    $"平面Colliderを球{spheres.Count}個（モデル空間での半径 {radius:F4} m）で近似しました。曲率による最大沈み込みは {sag * 1000:F2} mm、静止姿勢を避ける最大後退量は {retreat * 1000:F2} mm。" +
                    (discarded > 0
                        ? $"サグの予算内で初期貫通のない点を保護できなかった球 {discarded} 個を除外したため、格子の一部をカバーできません。"
                        : $"両者の合計の上限は {(sag + retreat) * 1000:F2} mm です。") +
                    (limited ? "揺れ範囲が広いため、球数を抑え、半径を拡大しました。" : "") +
                    initialDepths + StepResult(remainingTails, maxRemainingDepth));
            }

            foreach (JObject group in boneGroups)
            {
                if (((JArray)group["colliderGroups"]).Count == 0)
                    report?.Add(Severity.Warning, "SPRING_NO_COLLIDERS", (string)group["comment"],
                        "最終VRM 0.x Springに有効な衝突対象がありません。元の参照と自動割当・静止姿勢の警告を確認してください。");
            }
            if (rejected.Count == 0) return;
            var remap = new Dictionary<int, int>();
            int next = 0;
            for (int i = 0; i < colliderGroups.Count; i++)
                if (!rejected.Contains(i)) remap[i] = next++;
            foreach (JObject group in boneGroups)
                group["colliderGroups"] = new JArray(((JArray)group["colliderGroups"]).Values<int>().Select(i => remap[i]));
            foreach (int index in rejected.OrderByDescending(i => i)) colliderGroups.RemoveAt(index);
        }

        // UniVRM 0.x MToon render queue requirements
        // (Packages/com.vrmc.univrm/MToon/Runtime/Utils.cs:74-113 GetRenderQueueRequirement).
        // Transparent: default 3000, range [2951, 3000].
        // TransparentWithZWrite: default 2501, range [2501, 2550].
        private const int Vrm0TransparentQueueDefault = 3000;
        private const int Vrm0TransparentQueueMin = 2951;
        private const int Vrm0TransparentWithZWriteQueueDefault = 2501;
        private const int Vrm0TransparentWithZWriteQueueMax = 2550;

        internal static JArray MaterialProperties(JArray materials, AvatarReport report)
        {
            var result = new JArray();
            foreach (JObject m in materials)
            {
                string alpha = (string)m["alphaMode"] ?? "OPAQUE";
                var pbr = m["pbrMetallicRoughness"] as JObject ?? new JObject();
                var mtoon = m["extensions"]?["VRMC_materials_mtoon"] as JObject;
                float lightColorAttenuation = 0f;
                bool carriedLightColorAttenuation = false;
                if (m["extensions"]?[MaterialTransportExtension] is JObject transport &&
                    transport[LightColorAttenuationProperty] is JValue carried &&
                    (carried.Type == JTokenType.Float || carried.Type == JTokenType.Integer))
                {
                    double raw = (double)carried;
                    if (!double.IsNaN(raw) && !double.IsInfinity(raw))
                    {
                        lightColorAttenuation = Mathf.Clamp01((float)raw);
                        carriedLightColorAttenuation = true;
                    }
                }
                var baseColor = pbr["baseColorFactor"] as JArray ?? new JArray(1, 1, 1, 1);
                var shade = mtoon?["shadeColorFactor"] as JArray ?? new JArray(1, 1, 1);
                var emission = (JArray)(m["emissiveFactor"] as JArray ?? new JArray(0, 0, 0)).DeepClone();
                double emissionStrength=(double?)m["extensions"]?["KHR_materials_emissive_strength"]?["emissiveStrength"] ?? 1;
                for(int channel=0;channel<3;channel++) emission[channel]=(double)emission[channel]*emissionStrength;
                var mainInfo = pbr["baseColorTexture"] as JObject ?? mtoon?["shadeMultiplyTexture"] as JObject;
                var shadeInfo = mtoon?["shadeMultiplyTexture"] as JObject ?? mainInfo;
                var normalInfo = m["normalTexture"] as JObject;
                var emissionInfo = m["emissiveTexture"] as JObject;
                var matcapInfo = mtoon?["matcapTexture"] as JObject;
                var rimInfo = mtoon?["rimMultiplyTexture"] as JObject;
                var outlineInfo = mtoon?["outlineWidthMultiplyTexture"] as JObject;

                // Inverse of UniVRM MToon10Migrator: preserve the light/shade transition range.
                double shift1 = (double?)mtoon?["shadingShiftFactor"] ?? 0;
                double toony1 = Math.Max(0, Math.Min(1, (double?)mtoon?["shadingToonyFactor"] ?? 0.9));
                double rangeMin = -shift1 - (1 - toony1);
                double rangeMax = -shift1 + (1 - toony1);
                double shift0 = Math.Max(-1, Math.Min(1, rangeMin));
                double toony0 = shift0 >= 1 - 1e-8 ? 1 : Math.Max(0, Math.Min(1, (1 - rangeMax) / (1 - shift0)));
                // The migrator round-trips through floats, so a legal VRM0 range can
                // land a few ulps outside [-1, 1]. Do not warn for that noise.
                const double rangeEpsilon = 1e-5;
                if (rangeMin < -1 - rangeEpsilon || rangeMax > 1 + rangeEpsilon)
                    report?.Add(Severity.Warning, "VRM0_SHADING_RANGE_APPROXIMATION", (string)m["name"] ?? "",
                        "MToon1の陰影範囲をMToon0の表現範囲へ制限しました。陰影の境界を確認してください。");
                if (carriedLightColorAttenuation && lightColorAttenuation > 0f)
                    report?.Add(Severity.Info, "VRM0_LIGHT_COLOR_ATTENUATION_APPROXIMATED", (string)m["name"] ?? "",
                        $"lilToonの_MonochromeLightingをVRM 0.xの_LightColorAttenuation={lightColorAttenuation:F3}へ近似しました。" +
                        "lilToonはRGB平均、MToon0は最大チャンネルで照明色を無彩色化するため同一ではありません。" +
                        "照明・影・発光の見え方は出力先で確認してください。");
                // MAT-03: carry the VRM 1.0 depth-write group and its relative draw order
                // into MToon0. TransparentWithZWrite (mode 3) occupies 2501-2550 and
                // Transparent (mode 2) occupies 2951-3000 in UniVRM 0.x, so both ranges
                // keep UniVRM's ZWrite-first order while offset preserves the source order.
                bool blend = alpha == "BLEND";
                bool transparentWithZWrite = false;
                int blendMode = blend ? 2 : alpha == "MASK" ? 1 : 0;
                int renderQueue = alpha == "MASK" ? 2450 : 2000;
                if (blend)
                {
                    if (mtoon != null)
                    {
                        transparentWithZWrite =
                            ReadVrm1TransparentWithZWrite(mtoon, report, (string)m["name"] ?? "");
                        long queueOffset =
                            ReadVrm1RenderQueueOffset(mtoon, report, (string)m["name"] ?? "");
                        if (transparentWithZWrite)
                        {
                            blendMode = 3;
                            renderQueue = ClampVrm0RenderQueue(
                                Vrm0TransparentWithZWriteQueueDefault, queueOffset,
                                Vrm0TransparentWithZWriteQueueDefault, Vrm0TransparentWithZWriteQueueMax,
                                report, (string)m["name"] ?? "");
                        }
                        else
                        {
                            renderQueue = ClampVrm0RenderQueue(
                                Vrm0TransparentQueueDefault, queueOffset,
                                Vrm0TransparentQueueMin, Vrm0TransparentQueueDefault,
                                report, (string)m["name"] ?? "");
                        }
                    }
                    else
                    {
                        renderQueue = Vrm0TransparentQueueDefault;
                    }
                }
                else if (mtoon != null &&
                    (mtoon["transparentWithZWrite"] != null || mtoon["renderQueueOffsetNumber"] != null))
                {
                    report?.Add(Severity.Info, "VRM0_TRANSPARENT_RENDERING_IGNORED", (string)m["name"] ?? "",
                        "VRMC_materials_mtoonのtransparentWithZWrite/renderQueueOffsetNumberはBLEND専用のため、" +
                        $"alphaMode={alpha} では無視しました。");
                }
                var floats = new JObject
                {
                    ["_MToonVersion"] = 39,
                    ["_Cutoff"] = (double?)m["alphaCutoff"] ?? 0.5,
                    ["_CullMode"] = ((bool?)m["doubleSided"] ?? false) ? 0 : 2,
                    ["_BlendMode"] = blendMode,
                    ["_SrcBlend"] = blend ? 5 : 1,
                    ["_DstBlend"] = blend ? 10 : 0,
                    ["_ZWrite"] = blend && !transparentWithZWrite ? 0 : 1,
                    ["_AlphaToMask"] = 0,
                    ["_ShadeShift"] = shift0,
                    ["_ShadeToony"] = toony0,
                    ["_OutlineWidthMode"] = 0,
                    ["_OutlineColorMode"] = 0,
                    ["_OutlineCullMode"] = 1,
                    ["_BumpScale"] = (double?)normalInfo?["scale"] ?? 1,
                    ["_ReceiveShadowRate"] = 1, ["_ShadingGradeRate"] = 1,
                    ["_LightColorAttenuation"] = lightColorAttenuation, ["_IndirectLightIntensity"] = 0.1,
                    ["_RimLightingMix"] = 0, ["_RimFresnelPower"] = 1, ["_RimLift"] = 0,
                    ["_OutlineWidth"] = 0, ["_OutlineScaledMaxDistance"] = 1, ["_OutlineLightingMix"] = 1,
                    ["_UvAnimScrollX"] = 0, ["_UvAnimScrollY"] = 0, ["_UvAnimRotation"] = 0, ["_DebugMode"] = 0
                };
                var vectors = new JObject
                {
                    // glTF factorはlinear。VRM0 materialPropertiesはUnity Material値として復元されるためgammaへ戻す。
                    ["_Color"] = GammaColor4(baseColor),
                    ["_ShadeColor"] = GammaColor4(shade, 1),
                    ["_EmissionColor"] = new JArray((double)emission[0], (double)emission[1], (double)emission[2], 1),
                    ["_RimColor"] = new JArray(0, 0, 0, 1),
                    ["_OutlineColor"] = new JArray(0, 0, 0, 1),
                    ["_MainTex"] = TextureTransformVector(mainInfo),
                    ["_ShadeTexture"] = TextureTransformVector(shadeInfo),
                    ["_BumpMap"] = TextureTransformVector(normalInfo),
                    ["_EmissionMap"] = TextureTransformVector(emissionInfo)
                };
                if (mtoon != null)
                {
                    floats["_RimLightingMix"] = (double?)mtoon["rimLightingMixFactor"] ?? 1;
                    floats["_RimFresnelPower"] = (double?)mtoon["parametricRimFresnelPowerFactor"] ?? 5;
                    floats["_RimLift"] = (double?)mtoon["parametricRimLiftFactor"] ?? 0;
                    vectors["_RimColor"] = GammaColor4(mtoon["parametricRimColorFactor"] as JArray ?? new JArray(0, 0, 0), 1);
                    string outlineMode = (string)mtoon["outlineWidthMode"] ?? "none";
                    floats["_OutlineWidthMode"] = outlineMode == "worldCoordinates" ? 1 : outlineMode == "screenCoordinates" ? 2 : 0;
                    // MToon 0's vertex shader multiplies _OutlineWidth by 0.01.
                    floats["_OutlineWidth"] = ((double?)mtoon["outlineWidthFactor"] ?? 0) * (outlineMode == "screenCoordinates" ? 200.0 : 100.0);
                    floats["_OutlineColorMode"] = 1;
                    floats["_OutlineLightingMix"] = (double?)mtoon["outlineLightingMixFactor"] ?? 1;
                    vectors["_OutlineColor"] = GammaColor4(mtoon["outlineColorFactor"] as JArray ?? new JArray(0, 0, 0), 1);
                    if (rimInfo != null) vectors["_RimTexture"] = TextureTransformVector(rimInfo);
                    if (outlineInfo != null) vectors["_OutlineWidthTexture"] = TextureTransformVector(outlineInfo);
                }
                if (matcapInfo != null)
                {
                    floats["_RimLightingMix"] = (double?)mtoon?["rimLightingMixFactor"] ?? 0;
                    vectors["_SphereAdd"] = TextureTransformVector(matcapInfo);
                    double intensity = (double?)mtoon?["matcapFactor"]?[0] ?? 1;
                    if (intensity > 1.001)
                        report?.Add(Severity.Warning, "VRM0_MATCAP_HDR_APPROXIMATION", (string)m["name"] ?? "",
                            "VRM 0.xの_SphereAddには強度係数がないため、HDR MatCapの強さは再現できません。");
                }
                var textures = new JObject();
                PutTexture(textures, "_MainTex", mainInfo?["index"]);
                PutTexture(textures, "_ShadeTexture", shadeInfo?["index"]);
                // In VRM0 exports MaterialWriter places the baked grade in this temporary texture slot.
                PutTexture(textures, "_ShadingGradeTexture", mtoon?["shadingShiftTexture"]?["index"]);
                PutTexture(textures, "_BumpMap", normalInfo?["index"]);
                PutTexture(textures, "_EmissionMap", emissionInfo?["index"]);
                PutTexture(textures, "_SphereAdd", matcapInfo?["index"]);
                PutTexture(textures, "_RimTexture", rimInfo?["index"]);
                PutTexture(textures, "_OutlineWidthTexture", outlineInfo?["index"]);
                report?.Add(Severity.Info, "VRM0_MATERIAL_MAPPING", (string)m["name"] ?? "",
                    $"MainTex={textures["_MainTex"]}, ShadeTexture={textures["_ShadeTexture"]}, " +
                    $"UV(offsetX,offsetY,scaleX,scaleY)={vectors["_MainTex"].ToString(AvatarTransmute.ThirdParty.Newtonsoft.Json.Formatting.None)}, " +
                    $"Alpha={alpha}, BlendMode={blendMode}, ZWrite={(blend && !transparentWithZWrite ? 0 : 1)}, Queue={renderQueue}");
                var tags = new JObject { ["RenderType"] = blend ? "Transparent" : alpha == "MASK" ? "TransparentCutout" : "Opaque" };
                var keywords = new JObject
                {
                    ["_NORMALMAP"] = normalInfo?["index"] != null,
                    ["_ALPHATEST_ON"] = alpha == "MASK",
                    ["_ALPHABLEND_ON"] = blend,
                    ["_ALPHAPREMULTIPLY_ON"] = false
                };
                result.Add(new JObject
                {
                    ["name"] = (string)m["name"] ?? "Material",
                    ["shader"] = "VRM/MToon",
                    ["renderQueue"] = renderQueue,
                    ["floatProperties"] = floats,
                    ["vectorProperties"] = vectors,
                    ["textureProperties"] = textures,
                    ["keywordMap"] = keywords,
                    ["tagMap"] = tags
                });
            }
            return result;
        }

        private static bool ReadVrm1TransparentWithZWrite(JObject mtoon, AvatarReport report,
            string materialName)
        {
            JToken token = mtoon?["transparentWithZWrite"];
            if (token == null || token.Type == JTokenType.Null) return false;
            if (token.Type == JTokenType.Boolean) return (bool)token;
            report?.Add(Severity.Warning, "VRM0_TRANSPARENT_RENDERING_INVALID", materialName,
                "VRMC_materials_mtoon.transparentWithZWrite がboolではないためfalseとして扱いました。");
            return false;
        }

        private static long ReadVrm1RenderQueueOffset(JObject mtoon, AvatarReport report,
            string materialName)
        {
            JToken token = mtoon?["renderQueueOffsetNumber"];
            if (token == null || token.Type == JTokenType.Null) return 0;
            if (token.Type == JTokenType.Integer || token.Type == JTokenType.Float)
            {
                double raw;
                try
                {
                    raw = (double)token;
                }
                catch (OverflowException)
                {
                    raw = double.NaN;
                }
                // The MToon0 queue itself is around 3000, so a larger magnitude is not a
                // usable offset and would only make the clamp diagnostic misleading.
                if (!double.IsNaN(raw) && !double.IsInfinity(raw) && Math.Floor(raw) == raw &&
                    raw >= -1000000 && raw <= 1000000)
                    return (long)raw;
            }
            report?.Add(Severity.Warning, "VRM0_TRANSPARENT_RENDERING_INVALID", materialName,
                "VRMC_materials_mtoon.renderQueueOffsetNumber が整数ではないため0として扱いました。");
            return 0;
        }

        private static int ClampVrm0RenderQueue(int baseQueue, long offset, int min, int max,
            AvatarReport report, string materialName)
        {
            long wanted = (long)baseQueue + offset;
            int clamped = wanted < min ? min : wanted > max ? max : (int)wanted;
            if (clamped != wanted)
                report?.Add(Severity.Warning, "VRM0_RENDER_QUEUE_CLAMPED", materialName,
                    $"VRM 0.x MToonの描画順範囲 [{min}, {max}] を超えるため、" +
                    $"renderQueue={wanted} を {clamped} に制限しました。" +
                    "他の半透明材質との前後関係が変わる可能性があります。");
            return clamped;
        }

        internal static void StripVrm1MaterialExtensions(JArray materials)
        {
            foreach (JObject m in materials)
            {
                if (m["extensions"] is JObject ex)
                {
                    ex.Remove("VRMC_materials_mtoon");
                    ex.Remove(MaterialTransportExtension);
                    if (ex.Count == 0) m.Remove("extensions");
                }
            }
        }

        private static void PutTexture(JObject dst, string name, JToken index)
        {
            if (index != null && index.Type == JTokenType.Integer) dst[name] = (int)index;
        }

        private static JArray TextureTransformVector(JObject textureInfo)
        {
            var transform = textureInfo?["extensions"]?["KHR_texture_transform"] as JObject;
            var scale = transform?["scale"] as JArray;
            var offset = transform?["offset"] as JArray;
            double sx = (double?)scale?.ElementAtOrDefault(0) ?? 1;
            double sy = (double?)scale?.ElementAtOrDefault(1) ?? 1;
            double ox = (double?)offset?.ElementAtOrDefault(0) ?? 0;
            double gltfOy = (double?)offset?.ElementAtOrDefault(1) ?? 0;
            // MaterialWriter.ApplyUv は Unity offset.y -> 1-scale.y-offset.y へ変換しているので逆変換する。
            double oy = transform == null ? 0 : 1 - sy - gltfOy;
            // VRM0/UniVRM の texture transform は [offset.x, offset.y, scale.x, scale.y]。
            // Beta 18.4.1 までは [scale.x, scale.y, offset.x, offset.y] を書いており、
            // 既定値 [1,1,0,0] が「offset=(1,1), scale=(0,0)」として解釈され、
            // テクスチャが1点サンプリングの単色になっていた。
            return new JArray(ox, oy, sx, sy);
        }

        private static double LinearToGamma(double v)
        {
            v = Math.Max(0, v);
            return v <= 0.0031308 ? v * 12.92 : 1.055 * Math.Pow(v, 1.0 / 2.4) - 0.055;
        }

        private static JArray GammaColor4(JArray a, double alpha = 1) => new JArray(
            LinearToGamma((double?)a?.ElementAtOrDefault(0) ?? 1),
            LinearToGamma((double?)a?.ElementAtOrDefault(1) ?? 1),
            LinearToGamma((double?)a?.ElementAtOrDefault(2) ?? 1),
            a != null && a.Count > 3 ? (double)a[3] : alpha);

        private static bool IsFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        private static bool IsFinite(Vector3 value) => IsFinite(value.x) && IsFinite(value.y) && IsFinite(value.z);
        private static bool IsFinite(Quaternion value) =>
            IsFinite(value.x) && IsFinite(value.y) && IsFinite(value.z) && IsFinite(value.w);

        private static JObject Vec(double x, double y, double z) => new JObject { ["x"] = x, ["y"] = y, ["z"] = z };
        private static JObject VecFromArray(JArray a) => Vec((double?)a?.ElementAtOrDefault(0) ?? 0, (double?)a?.ElementAtOrDefault(1) ?? 0, (double?)a?.ElementAtOrDefault(2) ?? 0);
    }
}
