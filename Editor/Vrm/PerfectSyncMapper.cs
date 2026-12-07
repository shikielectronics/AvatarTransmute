using System;
using System.Collections.Generic;
using System.Linq;
using AvatarTransmute.ThirdParty.Newtonsoft.Json.Linq;
using UnityEngine;

namespace AvatarTransmute
{
    /// <summary>
    /// Single morph-target binding targeting one of the 52 canonical ARKit blendshapes.
    /// </summary>
    internal sealed class PerfectSyncBinding
    {
        public string arkitName;
        public Renderer renderer;
        public string rendererPath;
        public int shapeIndex;
        public float weight = 1f;
        public bool isSynthesized;
        public string sourceShapeName;
    }

    /// <summary>
    /// Detection and mapping plan for ARKit 52 / Perfect Sync expressions.
    /// </summary>
    internal sealed class PerfectSyncPlan
    {
        public List<PerfectSyncBinding> Bindings = new List<PerfectSyncBinding>();
        public int ExactCount;
        public int SynthesizedCount;
        public int MinExactMatches;
        public bool MeetsThreshold;

        internal bool UsesShape(Renderer renderer, string shapeName)
        {
            if (!renderer || string.IsNullOrEmpty(shapeName) || Bindings == null) return false;
            for (int i = 0; i < Bindings.Count; i++)
            {
                var b = Bindings[i];
                if (b != null && b.renderer == renderer &&
                    string.Equals(b.sourceShapeName, shapeName, StringComparison.Ordinal))
                    return true;
            }
            return false;
        }
    }

    /// <summary>
    /// Detects, maps, and optionally synthesizes the 52 Apple ARKit Face Tracking blendshapes
    /// (Perfect Sync) for VRM 1.0 (<c>VRMC_vrm.expressions.custom</c>) and VRM 0.x
    /// (<c>VRM.blendShapeMaster.blendShapeGroups</c>).
    ///
    /// Naming convention:
    /// - Canonical ARKit names use camelCase (<c>eyeBlinkLeft</c> .. <c>tongueOut</c>), matching
    ///   Apple's <c>ARFaceAnchor.BlendShapeLocation</c> and VRM 1.0's camelCase preset convention.
    /// - Modern Perfect Sync receivers (VSeeFace, Warudo, VNyan, VMagicMirror, UniVRM) match
    ///   ARKit expression/clip names case-insensitively; <see cref="ToPascalCase"/> is provided
    ///   for callers that need legacy HanaTool/Waidayo PascalCase clip names (<c>EyeBlinkLeft</c>).
    /// - Both VRM 1.0 custom expression keys and VRM 0.x BlendShapeGroup names are checked
    ///   case-insensitively before insertion so existing preset or custom expressions are never overwritten.
    /// </summary>
    internal static class PerfectSyncMapper
    {
        internal const int DefaultMinExactMatches = 10;
        internal const string FindingExported = "PERFECT_SYNC_EXPORTED";
        internal const string FindingSkippedBelowThreshold = "PERFECT_SYNC_SKIPPED_BELOW_THRESHOLD";
        internal const string FindingEmptyCustomConflict = "PERFECT_SYNC_EMPTY_CUSTOM_CONFLICT";

        /// <summary>
        /// The 52 canonical Apple ARKit Face Tracking blendshape names in standard order.
        /// </summary>
        internal static readonly string[] CanonicalNames =
        {
            // Eyes (14)
            "eyeBlinkLeft",
            "eyeLookDownLeft",
            "eyeLookInLeft",
            "eyeLookOutLeft",
            "eyeLookUpLeft",
            "eyeSquintLeft",
            "eyeWideLeft",
            "eyeBlinkRight",
            "eyeLookDownRight",
            "eyeLookInRight",
            "eyeLookOutRight",
            "eyeLookUpRight",
            "eyeSquintRight",
            "eyeWideRight",

            // Jaw (4)
            "jawForward",
            "jawLeft",
            "jawRight",
            "jawOpen",

            // Mouth (23)
            "mouthClose",
            "mouthFunnel",
            "mouthPucker",
            "mouthLeft",
            "mouthRight",
            "mouthSmileLeft",
            "mouthSmileRight",
            "mouthFrownLeft",
            "mouthFrownRight",
            "mouthDimpleLeft",
            "mouthDimpleRight",
            "mouthStretchLeft",
            "mouthStretchRight",
            "mouthRollLower",
            "mouthRollUpper",
            "mouthShrugLower",
            "mouthShrugUpper",
            "mouthPressLeft",
            "mouthPressRight",
            "mouthLowerDownLeft",
            "mouthLowerDownRight",
            "mouthUpperUpLeft",
            "mouthUpperUpRight",

            // Brow (5)
            "browDownLeft",
            "browDownRight",
            "browInnerUp",
            "browOuterUpLeft",
            "browOuterUpRight",

            // Cheek (3)
            "cheekPuff",
            "cheekSquintLeft",
            "cheekSquintRight",

            // Nose (2)
            "noseSneerLeft",
            "noseSneerRight",

            // Tongue (1)
            "tongueOut"
        };

        /// <summary>
        /// Converts a canonical ARKit camelCase name (e.g. <c>eyeBlinkLeft</c>) to PascalCase
        /// (<c>EyeBlinkLeft</c>) for legacy VRM 0.x Perfect Sync tooling compatibility.
        /// </summary>
        internal static string ToPascalCase(string arkitName)
        {
            if (string.IsNullOrEmpty(arkitName)) return arkitName ?? "";
            return char.ToUpperInvariant(arkitName[0]) + arkitName.Substring(1);
        }

        private readonly struct SynthesisRule
        {
            internal readonly string ArkitName;
            internal readonly float Weight;
            internal readonly int Priority;

            internal SynthesisRule(string arkitName, float weight, int priority)
            {
                ArkitName = arkitName;
                Weight = weight;
                Priority = priority;
            }
        }

        private enum MatchTier
        {
            Exact = 0,
            Alias = 1,
            Synthesized = 2
        }

        private readonly struct CandidateMatch
        {
            internal readonly string ArkitName;
            internal readonly int ShapeIndex;
            internal readonly string SourceShapeName;
            internal readonly float Weight;
            internal readonly MatchTier Tier;
            internal readonly int Priority;

            internal CandidateMatch(string arkitName, int shapeIndex, string sourceShapeName,
                float weight, MatchTier tier, int priority)
            {
                ArkitName = arkitName;
                ShapeIndex = shapeIndex;
                SourceShapeName = sourceShapeName;
                Weight = weight;
                Tier = tier;
                Priority = priority;
            }
        }

        private static readonly char[] Separators = { '_', '-', '.', ' ', '/' };
        private static readonly string[] KnownPrefixes = { "arkit", "perfectsync", "ps" };

        private static readonly Dictionary<string, string> CanonicalByCompact;
        private static readonly Dictionary<string, string> AliasByCompact;
        private static readonly Dictionary<string, List<SynthesisRule>> SynthesisByCompact;

        static PerfectSyncMapper()
        {
            CanonicalByCompact = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string name in CanonicalNames)
                CanonicalByCompact[CompactAlnum(name)] = name;

            AliasByCompact = new Dictionary<string, string>(StringComparer.Ordinal);
            // SRanipal (HTC Vive Facial Tracker) & Unified Expressions (VRCFaceTracking) aliases.
            // Checked before token-reordering so directional names like Eye_Left_Right map accurately.
            AddAliases("eyeBlinkLeft",
                "Eye_Left_Blink", "EyeClosedLeft", "EyeCloseLeft", "EyesClosedLeft",
                "LeftEyeBlink", "LeftEyeClosed", "EyeLeftBlink", "EyeLeftClose");
            AddAliases("eyeBlinkRight",
                "Eye_Right_Blink", "EyeClosedRight", "EyeCloseRight", "EyesClosedRight",
                "RightEyeBlink", "RightEyeClosed", "EyeRightBlink", "EyeRightClose");
            AddAliases("eyeWideLeft",
                "Eye_Left_Wide", "LeftEyeWide", "EyeOpenLeft", "EyeLeftWide", "EyeLeftOpen");
            AddAliases("eyeWideRight",
                "Eye_Right_Wide", "RightEyeWide", "EyeOpenRight", "EyeRightWide", "EyeRightOpen");
            AddAliases("eyeSquintLeft",
                "Eye_Left_Squeeze", "EyeSqueezeLeft", "LeftEyeSquint", "LeftEyeSqueeze", "EyeLeftSquint");
            AddAliases("eyeSquintRight",
                "Eye_Right_Squeeze", "EyeSqueezeRight", "RightEyeSquint", "RightEyeSqueeze", "EyeRightSquint");
            AddAliases("eyeLookUpLeft",
                "Eye_Left_Up", "LeftEyeLookUp", "EyeLeftLookUp");
            AddAliases("eyeLookUpRight",
                "Eye_Right_Up", "RightEyeLookUp", "EyeRightLookUp");
            AddAliases("eyeLookDownLeft",
                "Eye_Left_Down", "LeftEyeLookDown", "EyeLeftLookDown");
            AddAliases("eyeLookDownRight",
                "Eye_Right_Down", "RightEyeLookDown", "EyeRightLookDown");
            // SRanipal horizontal gaze: left eye looking right is inward; left eye looking left is outward.
            AddAliases("eyeLookInLeft",
                "Eye_Left_Right", "LeftEyeLookIn", "EyeLeftLookIn", "EyeLookRightLeft");
            AddAliases("eyeLookOutLeft",
                "Eye_Left_Left", "LeftEyeLookOut", "EyeLeftLookOut", "EyeLookLeftLeft");
            AddAliases("eyeLookInRight",
                "Eye_Right_Left", "RightEyeLookIn", "EyeRightLookIn", "EyeLookLeftRight");
            AddAliases("eyeLookOutRight",
                "Eye_Right_Right", "RightEyeLookOut", "EyeRightLookOut", "EyeLookRightRight");

            AddAliases("jawOpen", "Jaw_Open");
            AddAliases("jawForward", "Jaw_Forward");
            AddAliases("jawLeft", "Jaw_Left");
            AddAliases("jawRight", "Jaw_Right");

            AddAliases("mouthClose", "Mouth_Ape_Shape", "MouthClosed", "Mouth_Close");
            AddAliases("mouthFunnel", "Mouth_O_Shape", "LipFunnel", "Lip_Funnel", "Mouth_Funnel");
            AddAliases("mouthPucker", "Mouth_Pout", "LipPucker", "Lip_Pucker", "Mouth_Pucker");
            AddAliases("mouthLeft", "Mouth_Upper_Left", "Mouth_Lower_Left", "Mouth_Left");
            AddAliases("mouthRight", "Mouth_Upper_Right", "Mouth_Lower_Right", "Mouth_Right");
            AddAliases("mouthSmileLeft", "Mouth_Smile_Left", "MouthCornerPullLeft", "Mouth_Corner_Pull_Left");
            AddAliases("mouthSmileRight", "Mouth_Smile_Right", "MouthCornerPullRight", "Mouth_Corner_Pull_Right");
            AddAliases("mouthFrownLeft", "Mouth_Sad_Left", "Mouth_Frown_Left", "MouthCornerDepressLeft");
            AddAliases("mouthFrownRight", "Mouth_Sad_Right", "Mouth_Frown_Right", "MouthCornerDepressRight");
            AddAliases("mouthDimpleLeft", "Mouth_Dimple_Left");
            AddAliases("mouthDimpleRight", "Mouth_Dimple_Right");
            AddAliases("mouthStretchLeft", "Mouth_Stretch_Left");
            AddAliases("mouthStretchRight", "Mouth_Stretch_Right");
            AddAliases("mouthRollLower", "Mouth_Lower_Inside", "LipSuckLower", "Lip_Suck_Lower", "Mouth_Roll_Lower");
            AddAliases("mouthRollUpper", "Mouth_Upper_Inside", "LipSuckUpper", "Lip_Suck_Upper", "Mouth_Roll_Upper");
            AddAliases("mouthShrugLower", "Mouth_Lower_Overturn", "MouthRaiserLower", "Mouth_Raiser_Lower", "Mouth_Shrug_Lower");
            AddAliases("mouthShrugUpper", "Mouth_Upper_Overturn", "MouthRaiserUpper", "Mouth_Raiser_Upper", "Mouth_Shrug_Upper");
            AddAliases("mouthPressLeft", "Mouth_Press_Left", "MouthPressL");
            AddAliases("mouthPressRight", "Mouth_Press_Right", "MouthPressR");
            AddAliases("mouthLowerDownLeft", "Mouth_Lower_DownLeft", "Mouth_Lower_Down_Left", "MouthLowerDownL");
            AddAliases("mouthLowerDownRight", "Mouth_Lower_DownRight", "Mouth_Lower_Down_Right", "MouthLowerDownR");
            AddAliases("mouthUpperUpLeft", "Mouth_Upper_UpLeft", "Mouth_Upper_Up_Left", "MouthUpperUpL");
            AddAliases("mouthUpperUpRight", "Mouth_Upper_UpRight", "Mouth_Upper_Up_Right", "MouthUpperUpR");

            AddAliases("browDownLeft", "Brow_Down_Left", "BrowLowererLeft", "Brow_Lowerer_Left", "BrowPinchLeft");
            AddAliases("browDownRight", "Brow_Down_Right", "BrowLowererRight", "Brow_Lowerer_Right", "BrowPinchRight");
            AddAliases("browInnerUp", "Brow_Inner_Up", "BrowInnerUpLeft", "BrowInnerUpRight");
            AddAliases("browOuterUpLeft", "Brow_Outer_Up_Left");
            AddAliases("browOuterUpRight", "Brow_Outer_Up_Right");

            AddAliases("cheekPuff", "Cheek_Puff");
            AddAliases("cheekSquintLeft", "Cheek_Squint_Left", "CheekSquintL");
            AddAliases("cheekSquintRight", "Cheek_Squint_Right", "CheekSquintR");

            AddAliases("noseSneerLeft", "Nose_Sneer_Left", "NoseSneerL");
            AddAliases("noseSneerRight", "Nose_Sneer_Right", "NoseSneerR");

            AddAliases("tongueOut", "Tongue_Out", "Tongue_LongStep1", "Tongue_LongStep2", "TongueOut1", "TongueOut2");

            // Tier 3: VRC / VRoid Fcl / MMD fallback synthesis mappings (explicitly marked isSynthesized = true).
            SynthesisByCompact = new Dictionary<string, List<SynthesisRule>>(StringComparer.Ordinal);
            AddSynthesis("eyeBlinkLeft", 1.0f, 0, "Fcl_EYE_Close_L", "blink_l", "blinkLeft", "wink_l", "winkLeft", "ウィンク左", "まばたき左", "左目閉じ");
            AddSynthesis("eyeBlinkRight", 1.0f, 0, "Fcl_EYE_Close_R", "blink_r", "blinkRight", "wink_r", "winkRight", "ウィンク右", "ウィンク2", "まばたき右", "右目閉じ");
            AddSynthesis("eyeWideLeft", 0.85f, 1, "Fcl_EYE_Surprised", "見開き", "びっくり");
            AddSynthesis("eyeWideRight", 0.85f, 1, "Fcl_EYE_Surprised", "見開き", "びっくり");

            AddSynthesis("jawOpen", 1.0f, 0, "vrc.v_aa", "Fcl_MTH_A", "mth_a", "あ");
            AddSynthesis("mouthFunnel", 1.0f, 0, "vrc.v_oh", "Fcl_MTH_O", "mth_o", "お");
            AddSynthesis("mouthPucker", 1.0f, 0, "vrc.v_ou", "Fcl_MTH_U", "mth_u", "う");
            AddSynthesis("mouthClose", 1.0f, 0, "Fcl_MTH_Close", "mth_close");
            AddSynthesis("mouthSmileLeft", 0.85f, 0, "Fcl_MTH_Joy", "Fcl_MTH_Fun", "にやり", "笑顔");
            AddSynthesis("mouthSmileRight", 0.85f, 0, "Fcl_MTH_Joy", "Fcl_MTH_Fun", "にやり", "笑顔");
            AddSynthesis("mouthSmileLeft", 0.65f, 1, "vrc.v_ih", "Fcl_MTH_I", "い");
            AddSynthesis("mouthSmileRight", 0.65f, 1, "vrc.v_ih", "Fcl_MTH_I", "い");
            AddSynthesis("mouthFrownLeft", 0.85f, 0, "Fcl_MTH_Sorrow", "Fcl_MTH_Angry", "悲しい", "怒り");
            AddSynthesis("mouthFrownRight", 0.85f, 0, "Fcl_MTH_Sorrow", "Fcl_MTH_Angry", "悲しい", "怒り");

            AddSynthesis("browDownLeft", 0.9f, 0, "Fcl_BRW_Angry", "brw_angry", "怒り眉");
            AddSynthesis("browDownRight", 0.9f, 0, "Fcl_BRW_Angry", "brw_angry", "怒り眉");
            AddSynthesis("browInnerUp", 0.9f, 0, "Fcl_BRW_Sorrow", "brw_sorrow", "困る", "困り眉");
            AddSynthesis("browOuterUpLeft", 0.9f, 0, "Fcl_BRW_Surprised", "brw_surprised", "上", "上げ眉");
            AddSynthesis("browOuterUpRight", 0.9f, 0, "Fcl_BRW_Surprised", "brw_surprised", "上", "上げ眉");

            AddSynthesis("tongueOut", 1.0f, 0, "舌出し", "べー", "tongue");
        }

        private static void AddAliases(string arkitName, params string[] aliases)
        {
            foreach (string alias in aliases)
            {
                string key = CompactAlnum(alias);
                if (!string.IsNullOrEmpty(key) && !AliasByCompact.ContainsKey(key))
                    AliasByCompact[key] = arkitName;
            }
        }

        private static void AddSynthesis(string arkitName, float weight, int priority, params string[] shapes)
        {
            foreach (string shape in shapes)
            {
                string key = CompactAlnum(shape);
                if (string.IsNullOrEmpty(key)) continue;
                if (!SynthesisByCompact.TryGetValue(key, out var list))
                    SynthesisByCompact[key] = list = new List<SynthesisRule>();
                list.Add(new SynthesisRule(arkitName, weight, priority));
            }
        }

        /// <summary>
        /// Scans active <see cref="SkinnedMeshRenderer"/> components under <paramref name="root"/>
        /// and builds a <see cref="PerfectSyncPlan"/> mapping source blendshapes to the 52 ARKit names.
        /// Non-destructive: does not modify any scene object or mesh.
        /// </summary>
        internal static PerfectSyncPlan Build(GameObject root, bool allowSynthesis, int minExactMatches = DefaultMinExactMatches)
        {
            var plan = new PerfectSyncPlan
            {
                MinExactMatches = Math.Max(0, minExactMatches)
            };
            if (!root) return plan;

            var skins = root.GetComponentsInChildren<SkinnedMeshRenderer>(true)
                .Where(s => s && s.enabled && s.gameObject.activeInHierarchy && s.sharedMesh && s.sharedMesh.blendShapeCount > 0)
                .ToArray();

            // Per (arkitName, renderer), keep the highest-priority match.
            var perArkitExact = new Dictionary<string, List<(SkinnedMeshRenderer skin, CandidateMatch match)>>(StringComparer.Ordinal);
            var perArkitSynth = new Dictionary<string, List<(SkinnedMeshRenderer skin, CandidateMatch match)>>(StringComparer.Ordinal);

            foreach (var skin in skins)
            {
                var mesh = skin.sharedMesh;
                var bestExactOnSkin = new Dictionary<string, CandidateMatch>(StringComparer.Ordinal);
                var bestSynthOnSkin = new Dictionary<string, CandidateMatch>(StringComparer.Ordinal);

                for (int i = 0; i < mesh.blendShapeCount; i++)
                {
                    string shapeName = mesh.GetBlendShapeName(i);
                    if (string.IsNullOrWhiteSpace(shapeName) || AutomaticAssignment.IsSeparator(shapeName))
                        continue;

                    if (TryMatchExactOrAlias(shapeName, out string arkitName, out MatchTier tier))
                    {
                        var candidate = new CandidateMatch(arkitName, i, shapeName, 1f, tier, 0);
                        if (!bestExactOnSkin.TryGetValue(arkitName, out var existing) || IsBetter(candidate, existing))
                            bestExactOnSkin[arkitName] = candidate;
                        continue;
                    }

                    if (allowSynthesis && TryMatchSynthesis(shapeName, out var rules))
                    {
                        foreach (var rule in rules)
                        {
                            var candidate = new CandidateMatch(rule.ArkitName, i, shapeName, rule.Weight, MatchTier.Synthesized, rule.Priority);
                            if (!bestSynthOnSkin.TryGetValue(rule.ArkitName, out var existing) || IsBetter(candidate, existing))
                                bestSynthOnSkin[rule.ArkitName] = candidate;
                        }
                    }
                }

                foreach (var kv in bestExactOnSkin)
                {
                    if (!perArkitExact.TryGetValue(kv.Key, out var list))
                        perArkitExact[kv.Key] = list = new List<(SkinnedMeshRenderer, CandidateMatch)>();
                    list.Add((skin, kv.Value));
                }

                if (allowSynthesis)
                {
                    foreach (var kv in bestSynthOnSkin)
                    {
                        if (!perArkitSynth.TryGetValue(kv.Key, out var list))
                            perArkitSynth[kv.Key] = list = new List<(SkinnedMeshRenderer, CandidateMatch)>();
                        list.Add((skin, kv.Value));
                    }
                }
            }

            foreach (string arkitName in CanonicalNames)
            {
                if (perArkitExact.TryGetValue(arkitName, out var exactList) && exactList.Count > 0)
                {
                    plan.ExactCount++;
                    foreach (var entry in exactList)
                    {
                        plan.Bindings.Add(new PerfectSyncBinding
                        {
                            arkitName = arkitName,
                            renderer = entry.skin,
                            rendererPath = AvatarIds.Label(root.transform, entry.skin.transform),
                            shapeIndex = entry.match.ShapeIndex,
                            weight = entry.match.Weight,
                            isSynthesized = false,
                            sourceShapeName = entry.match.SourceShapeName
                        });
                    }
                }
                else if (allowSynthesis && perArkitSynth.TryGetValue(arkitName, out var synthList) && synthList.Count > 0)
                {
                    plan.SynthesizedCount++;
                    foreach (var entry in synthList)
                    {
                        plan.Bindings.Add(new PerfectSyncBinding
                        {
                            arkitName = arkitName,
                            renderer = entry.skin,
                            rendererPath = AvatarIds.Label(root.transform, entry.skin.transform),
                            shapeIndex = entry.match.ShapeIndex,
                            weight = entry.match.Weight,
                            isSynthesized = true,
                            sourceShapeName = entry.match.SourceShapeName
                        });
                    }
                }
            }

            plan.MeetsThreshold = plan.Bindings.Count > 0 && plan.ExactCount >= plan.MinExactMatches;
            return plan;
        }

        internal static List<Finding> FindEmptyCustomConflicts(GameObject root, VrmExportOptions options,
            PerfectSyncPlan plan = null)
        {
            var findings = new List<Finding>();
            if (!root || options == null || !options.exportPerfectSync || options.expressionSettings == null)
                return findings;
            plan = plan ?? Build(root, options.perfectSyncAllowSynthesis);
            if (plan == null || !plan.MeetsThreshold || plan.Bindings == null || plan.Bindings.Count == 0)
                return findings;

            var psNames = new HashSet<string>(
                plan.Bindings.Where(b => b != null && !string.IsNullOrWhiteSpace(b.arkitName)).Select(b => b.arkitName),
                StringComparer.OrdinalIgnoreCase);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var setting in options.expressionSettings)
            {
                if (setting == null || string.IsNullOrWhiteSpace(setting.name)) continue;
                string name = setting.name;
                if (VrmExporter.Presets.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
                if (!psNames.Contains(name) || !seen.Add(name)) continue;
                bool hasMorph = options.expressions != null && options.expressions.Any(b =>
                    b != null && string.Equals(b.preset, name, StringComparison.OrdinalIgnoreCase));
                bool hasMaterial = options.expressionMaterials != null && options.expressionMaterials.Any(m =>
                    m != null && string.Equals(m.preset, name, StringComparison.OrdinalIgnoreCase));
                if (!hasMorph && !hasMaterial)
                {
                    findings.Add(new Finding(Severity.Warning, FindingEmptyCustomConflict, name,
                        Localizer.Format("expression.perfect_sync.empty_custom_conflict", name)));
                }
            }
            return findings;
        }

        /// <summary>
        /// Writes non-colliding Perfect Sync custom expressions into VRM 1.0 <c>vrm["expressions"]["custom"]</c>.
        /// Returns the number of custom expressions added.
        /// </summary>
        internal static int ApplyToVrm1(
            JObject vrm,
            Dictionary<Transform, int> nodeIds,
            Dictionary<Renderer, int> meshIndices,
            PerfectSyncPlan plan,
            AvatarReport report,
            Func<Renderer, int, int> shapeIndexRemapper = null)
        {
            if (vrm == null || nodeIds == null || plan == null) return 0;

            if (!plan.MeetsThreshold)
            {
                report?.Add(Severity.Info, FindingSkippedBelowThreshold, "",
                    $"ARKit一致数が閾値未満のためPerfect Sync出力を省略しました（一致 {plan.ExactCount} / 閾値 {plan.MinExactMatches}、合成候補 {plan.SynthesizedCount}）。");
                return 0;
            }

            var expressions = vrm["expressions"] as JObject;
            if (expressions == null)
            {
                expressions = new JObject { ["preset"] = new JObject(), ["custom"] = new JObject() };
                vrm["expressions"] = expressions;
            }
            var preset = expressions["preset"] as JObject;
            if (preset == null)
            {
                preset = new JObject();
                expressions["preset"] = preset;
            }
            var custom = expressions["custom"] as JObject;
            if (custom == null)
            {
                custom = new JObject();
                expressions["custom"] = custom;
            }

            var existingNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in preset.Properties()) existingNames.Add(p.Name);
            foreach (var p in custom.Properties()) existingNames.Add(p.Name);

            int addedExpressions = 0;
            int exactExported = 0;
            int synthesizedExported = 0;

            foreach (var group in GroupBindingsInCanonicalOrder(plan.Bindings))
            {
                string arkitName = group.Key;
                if (existingNames.Contains(arkitName)) continue;

                var morphBinds = new JArray();
                var seenTargets = new HashSet<(int node, int index)>();
                bool anySynthesized = false;

                foreach (var binding in group.Value)
                {
                    if (binding == null || !binding.renderer) continue;
                    if (meshIndices != null && !meshIndices.ContainsKey(binding.renderer)) continue;
                    if (!nodeIds.TryGetValue(binding.renderer.transform, out int nodeId)) continue;

                    int targetIndex = shapeIndexRemapper != null
                        ? shapeIndexRemapper(binding.renderer, binding.shapeIndex)
                        : binding.shapeIndex;
                    if (targetIndex < 0) continue;
                    if (!seenTargets.Add((nodeId, targetIndex))) continue;

                    double clampedWeight = Math.Max(0.0, Math.Min(1.0, binding.weight));
                    morphBinds.Add(new JObject
                    {
                        ["node"] = nodeId,
                        ["index"] = targetIndex,
                        ["weight"] = clampedWeight
                    });
                    if (binding.isSynthesized) anySynthesized = true;
                }

                if (morphBinds.Count == 0) continue;

                custom[arkitName] = VrmExporter.BuildExpressionJson(
                    morphBinds, null, new ExpressionSettings { name = arkitName });
                existingNames.Add(arkitName);
                addedExpressions++;
                if (anySynthesized) synthesizedExported++;
                else exactExported++;
            }

            if (addedExpressions > 0)
            {
                report?.Add(Severity.Info, FindingExported, "",
                    $"VRM 1.0 Perfect Sync表情を{addedExpressions}件出力しました（一致 {exactExported}、合成 {synthesizedExported} / ARKit 52）。");
            }

            return addedExpressions;
        }

        /// <summary>
        /// Appends non-colliding Perfect Sync BlendShapeGroups into VRM 0.x
        /// <c>vrm0["blendShapeMaster"]["blendShapeGroups"]</c> with <c>presetName: "unknown"</c>.
        /// Returns the number of BlendShapeGroups added.
        /// </summary>
        internal static int ApplyToVrm0(
            JObject vrm0,
            Dictionary<Renderer, int> meshIndices,
            PerfectSyncPlan plan,
            AvatarReport report,
            Func<Renderer, int, int> shapeIndexRemapper = null)
        {
            if (vrm0 == null || meshIndices == null || plan == null) return 0;

            if (!plan.MeetsThreshold)
            {
                report?.Add(Severity.Info, FindingSkippedBelowThreshold, "",
                    $"ARKit一致数が閾値未満のためPerfect Sync出力を省略しました（一致 {plan.ExactCount} / 閾値 {plan.MinExactMatches}、合成候補 {plan.SynthesizedCount}）。");
                return 0;
            }

            var master = vrm0["blendShapeMaster"] as JObject;
            if (master == null)
            {
                master = new JObject { ["blendShapeGroups"] = new JArray() };
                vrm0["blendShapeMaster"] = master;
            }
            var groups = master["blendShapeGroups"] as JArray;
            if (groups == null)
            {
                groups = new JArray();
                master["blendShapeGroups"] = groups;
            }

            var existingNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (JObject g in groups.OfType<JObject>())
            {
                string existing = (string)g["name"];
                if (!string.IsNullOrEmpty(existing)) existingNames.Add(existing);
            }

            int addedGroups = 0;
            int exactExported = 0;
            int synthesizedExported = 0;

            foreach (var group in GroupBindingsInCanonicalOrder(plan.Bindings))
            {
                string arkitName = group.Key;
                if (existingNames.Contains(arkitName)) continue;

                var binds = new JArray();
                var seenTargets = new HashSet<(int mesh, int index)>();
                bool anySynthesized = false;

                foreach (var binding in group.Value)
                {
                    if (binding == null || !binding.renderer) continue;
                    if (!meshIndices.TryGetValue(binding.renderer, out int meshIndex)) continue;

                    int targetIndex = shapeIndexRemapper != null
                        ? shapeIndexRemapper(binding.renderer, binding.shapeIndex)
                        : binding.shapeIndex;
                    if (targetIndex < 0) continue;
                    if (!seenTargets.Add((meshIndex, targetIndex))) continue;

                    double clampedWeight = Math.Max(0.0, Math.Min(100.0, binding.weight * 100.0));
                    binds.Add(new JObject
                    {
                        ["mesh"] = meshIndex,
                        ["index"] = targetIndex,
                        ["weight"] = clampedWeight
                    });
                    if (binding.isSynthesized) anySynthesized = true;
                }

                if (binds.Count == 0) continue;

                groups.Add(new JObject
                {
                    ["name"] = arkitName,
                    ["presetName"] = "unknown",
                    ["binds"] = binds,
                    ["materialValues"] = new JArray(),
                    ["isBinary"] = false
                });
                existingNames.Add(arkitName);
                addedGroups++;
                if (anySynthesized) synthesizedExported++;
                else exactExported++;
            }

            if (addedGroups > 0)
            {
                report?.Add(Severity.Info, FindingExported, "",
                    $"VRM 0.x Perfect Sync表情を{addedGroups}件出力しました（一致 {exactExported}、合成 {synthesizedExported} / ARKit 52）。");
            }

            return addedGroups;
        }

        private static List<KeyValuePair<string, List<PerfectSyncBinding>>> GroupBindingsInCanonicalOrder(
            List<PerfectSyncBinding> bindings)
        {
            var result = new List<KeyValuePair<string, List<PerfectSyncBinding>>>();
            if (bindings == null || bindings.Count == 0) return result;

            var byName = new Dictionary<string, List<PerfectSyncBinding>>(StringComparer.Ordinal);
            foreach (var b in bindings)
            {
                if (b == null || string.IsNullOrEmpty(b.arkitName)) continue;
                if (!byName.TryGetValue(b.arkitName, out var list))
                    byName[b.arkitName] = list = new List<PerfectSyncBinding>();
                list.Add(b);
            }

            foreach (string canonical in CanonicalNames)
            {
                if (byName.TryGetValue(canonical, out var list))
                {
                    result.Add(new KeyValuePair<string, List<PerfectSyncBinding>>(canonical, list));
                    byName.Remove(canonical);
                }
            }

            foreach (var remaining in byName)
                result.Add(remaining);

            return result;
        }

        private static bool IsBetter(CandidateMatch candidate, CandidateMatch existing)
        {
            if (candidate.Tier != existing.Tier) return candidate.Tier < existing.Tier;
            if (candidate.Priority != existing.Priority) return candidate.Priority < existing.Priority;
            return candidate.ShapeIndex < existing.ShapeIndex;
        }

        internal static bool TryMatchExactOrAlias(string shapeName, out string arkitName, out bool isAlias)
        {
            bool matched = TryMatchExactOrAlias(shapeName, out arkitName, out MatchTier tier);
            isAlias = matched && tier == MatchTier.Alias;
            return matched;
        }

        private static bool TryMatchExactOrAlias(string shapeName, out string arkitName, out MatchTier tier)
        {
            arkitName = null;
            tier = MatchTier.Exact;
            if (string.IsNullOrWhiteSpace(shapeName)) return false;

            string trimmed = StripKnownPrefix(shapeName.Trim());
            string compact = CompactAlnum(trimmed);
            if (string.IsNullOrEmpty(compact)) return false;

            // 1. Direct canonical match (case-insensitive, separator-insensitive).
            if (CanonicalByCompact.TryGetValue(compact, out arkitName))
            {
                tier = MatchTier.Exact;
                return true;
            }

            // 2. Explicit SRanipal / Unified Expressions alias match (before side-token reordering
            //    so directional names like Eye_Left_Right resolve accurately).
            if (AliasByCompact.TryGetValue(compact, out arkitName))
            {
                tier = MatchTier.Alias;
                return true;
            }

            // 3. Canonical ARKit name with side suffix/prefix variants (_L, _R, .L, .R, L_, R_, trailing L/R).
            string sideNormalized = NormalizeSideToCanonicalCompact(trimmed);
            if (!string.IsNullOrEmpty(sideNormalized))
            {
                if (CanonicalByCompact.TryGetValue(sideNormalized, out arkitName))
                {
                    tier = MatchTier.Exact;
                    return true;
                }
                if (AliasByCompact.TryGetValue(sideNormalized, out arkitName))
                {
                    tier = MatchTier.Alias;
                    return true;
                }
            }

            return false;
        }

        private static bool TryMatchSynthesis(string shapeName, out List<SynthesisRule> rules)
        {
            rules = null;
            if (string.IsNullOrWhiteSpace(shapeName)) return false;
            string compact = CompactAlnum(shapeName);
            if (string.IsNullOrEmpty(compact)) return false;
            return SynthesisByCompact.TryGetValue(compact, out rules) && rules.Count > 0;
        }

        private static string StripKnownPrefix(string value)
        {
            var tokens = value.Split(Separators, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length >= 2)
            {
                string first = tokens[0].ToLowerInvariant();
                for (int i = 0; i < KnownPrefixes.Length; i++)
                {
                    if (first == KnownPrefixes[i])
                    {
                        int prefixEnd = value.IndexOf(tokens[0], StringComparison.OrdinalIgnoreCase) + tokens[0].Length;
                        return value.Substring(prefixEnd).TrimStart(Separators);
                    }
                }
            }
            return value;
        }

        private static string NormalizeSideToCanonicalCompact(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";

            // Handle separated tokens: e.g. "eyeBlink_L", "L_eyeBlink", "Left_Eye_Blink", "Mouth_Smile_R".
            var tokens = value.Split(Separators, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length >= 2)
            {
                string last = tokens[tokens.Length - 1];
                if (TryParseSideToken(last, out string suffixSide))
                {
                    var stem = string.Concat(tokens.Take(tokens.Length - 1).Select(CompactAlnum));
                    return stem + suffixSide;
                }

                string first = tokens[0];
                if (TryParseSideToken(first, out string prefixSide))
                {
                    var stem = string.Concat(tokens.Skip(1).Select(CompactAlnum));
                    return stem + prefixSide;
                }
            }

            // Handle camelCase trailing single-letter side: e.g. "eyeBlinkL", "mouthSmileR".
            if (value.Length >= 4)
            {
                char lastChar = value[value.Length - 1];
                char prevChar = value[value.Length - 2];
                if ((lastChar == 'L' || lastChar == 'R') && char.IsLower(prevChar))
                {
                    string stem = CompactAlnum(value.Substring(0, value.Length - 1));
                    return stem + (lastChar == 'L' ? "left" : "right");
                }
            }

            return "";
        }

        private static bool TryParseSideToken(string token, out string normalizedSide)
        {
            normalizedSide = null;
            if (string.IsNullOrEmpty(token)) return false;
            string lower = token.ToLowerInvariant();
            if (lower == "l" || lower == "left") { normalizedSide = "left"; return true; }
            if (lower == "r" || lower == "right") { normalizedSide = "right"; return true; }
            return false;
        }

        private static string CompactAlnum(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            var chars = new char[value.Length];
            int count = 0;
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if (char.IsLetterOrDigit(c))
                    chars[count++] = char.ToLowerInvariant(c);
            }
            return new string(chars, 0, count);
        }
    }
}
