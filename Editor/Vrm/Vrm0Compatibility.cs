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

        /// <summary>A copy of the node list as <see cref="Build"/> will see it (VRM 0.x facing wrapper added).</summary>
        internal static JArray NodesWithFacingWrapper(GlbBuilder glb)
        {
            var nodes = (JArray)glb.Nodes.DeepClone();
            var scene = (JObject)((JArray)glb.Json["scenes"])[(int)glb.Json["scene"]];
            var oldRoots = scene["nodes"] as JArray ?? new JArray(0);
            nodes.Add(FacingWrapper(oldRoots));
            return nodes;
        }

        /// <summary>The root node that turns the model to VRM 0.x's -Z front; the springs are judged under it.</summary>
        internal static JObject FacingWrapper(JArray roots) => new JObject
        {
            ["name"] = "AvatarTransmute_VRM0_Root",
            ["rotation"] = new JArray(0, 1, 0, 0),
            ["children"] = (JArray)roots.DeepClone()
        };

        private static void AddVrm0FacingWrapper(GlbBuilder glb, AvatarReport report)
        {
            // Avatar Transmute内部はVRM1座標（Unity→X反転、+Z前方）。VRM0は-Z前方。
            // VRM1座標へY軸180度を加えると、全体としてUnity→Z反転と等価になる。
            var scene = (JObject)((JArray)glb.Json["scenes"])[(int)glb.Json["scene"]];
            var oldRoots = scene["nodes"] as JArray ?? new JArray(0);
            int wrapper = glb.Nodes.Count;
            glb.Nodes.Add(FacingWrapper(oldRoots));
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

        // VRM 0.x の揺れ物は Normal（仕様書方式）/ Ultra のみ。旧 Classic 方式は 2026-12-11 に削除した。
        internal static JObject SecondaryAnimation(GlbBuilder glb, JObject spring1, VrmExportOptions options, AvatarReport report)
        {
            if (spring1 == null) return new JObject { ["boneGroups"] = new JArray(), ["colliderGroups"] = new JArray() };
            return Vrm.Vrm0Spec.Vrm0SpecSecondaryAnimation.Build(glb, spring1, options, report);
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
                int outlineWidthMode = (int)floats["_OutlineWidthMode"];
                bool outlineMixed = (int)floats["_OutlineColorMode"] == 1;
                var keywords = new JObject
                {
                    ["_NORMALMAP"] = normalInfo?["index"] != null,
                    ["_ALPHATEST_ON"] = alpha == "MASK",
                    ["_ALPHABLEND_ON"] = blend,
                    ["_ALPHAPREMULTIPLY_ON"] = false,
                    // MToon 0.x draws outlines by keyword only, and importers do not derive it from the modes.
                    ["MTOON_OUTLINE_WIDTH_WORLD"] = outlineWidthMode == 1,
                    ["MTOON_OUTLINE_WIDTH_SCREEN"] = outlineWidthMode == 2,
                    ["MTOON_OUTLINE_COLOR_FIXED"] = outlineWidthMode != 0 && !outlineMixed,
                    ["MTOON_OUTLINE_COLOR_MIXED"] = outlineWidthMode != 0 && outlineMixed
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
