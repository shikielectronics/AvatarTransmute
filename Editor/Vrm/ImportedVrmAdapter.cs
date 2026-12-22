using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using AvatarTransmute.ThirdParty.Newtonsoft.Json.Linq;
using UnityEngine;

namespace AvatarTransmute
{
    // UniVRM is optional for the VPM package. Read its serialized public members at editor time
    // without requiring a compile-time reference to either UniVRM 0 or UniVRM 1 assemblies.
    internal static class ImportedVrmAdapter
    {
        private const BindingFlags Members = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        internal static Action<JObject> TestAfterMergeHook;

        internal sealed class ImportedSpringTracking
        {
            internal sealed class SpringRecord
            {
                internal string name;
                internal List<int> nodeIds = new List<int>();
            }
            internal readonly List<SpringRecord> AddedSprings = new List<SpringRecord>();
            internal int[] nodeMap;
            internal JArray finalNodes;
            internal AvatarReport report;
            internal Vrm0SpringTopologyConverter.Result vrm0Topology;
        }
        private static object Get(object target, string name)
        {
            if (target == null) return null;
            var type = target.GetType();
            return type.GetField(name, Members)?.GetValue(target) ?? type.GetProperty(name, Members)?.GetValue(target, null);
        }
        private static string Str(object value) => value?.ToString() ?? "";
        private static float Number(object value, float fallback = 0) => value == null ? fallback : Convert.ToSingle(value);
        private static bool Bool(object value) => value != null && Convert.ToBoolean(value);
        private static IEnumerable<object> Items(object value) => (value as IEnumerable)?.Cast<object>() ?? Enumerable.Empty<object>();
        private static Component Component(GameObject root, string fullName) => root.GetComponents<Component>().FirstOrDefault(c => c && c.GetType().FullName == fullName);
        internal static bool IsImported(GameObject root) => root && (Component(root, "VRM.VRMBlendShapeProxy") || Component(root, "VRM.VRMMeta") || Component(root, "UniVRM10.Vrm10Instance"));

        internal static HashSet<string> ImportedExpressionNames(GameObject root)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            if (!root) return names;
            var proxy = Component(root, "VRM.VRMBlendShapeProxy");
            if (proxy)
            {
                var avatar = Get(proxy, "BlendShapeAvatar");
                foreach (var clip in Items(Get(avatar, "Clips")))
                {
                    if (clip == null) continue;
                    string preset = Preset0(clip);
                    if (!string.IsNullOrWhiteSpace(preset)) names.Add(preset);
                }
            }
            var instance = Component(root, "UniVRM10.Vrm10Instance");
            if (instance)
            {
                var expressions = Get(Get(instance, "Vrm"), "Expression");
                if (expressions != null)
                {
                    foreach (string preset in VrmExporter.Presets)
                    {
                        string field = char.ToUpperInvariant(preset[0]) + preset.Substring(1);
                        if (Get(expressions, field) != null) names.Add(preset);
                    }
                    foreach (var clip in Items(Get(expressions, "CustomClips")))
                    {
                        if (clip == null) continue;
                        string name = Str(Get(clip, "name"));
                        if (!string.IsNullOrWhiteSpace(name)) names.Add(name);
                    }
                }
            }
            return names;
        }
        private static string Preset0(object clip)
        {
            string name = Str(Get(clip, "Preset")).ToLowerInvariant();
            switch (name)
            {
                case "unknown": return Str(Get(clip, "BlendShapeName"));
                case "joy": return "happy";
                case "sorrow": return "sad";
                case "fun": return "relaxed";
                case "a": return "aa";
                case "i": return "ih";
                case "u": return "ou";
                case "e": return "ee";
                case "o": return "oh";
                case "blink_l": return "blinkLeft";
                case "blink_r": return "blinkRight";
                case "lookup": return "lookUp";
                case "lookdown": return "lookDown";
                case "lookleft": return "lookLeft";
                case "lookright": return "lookRight";
                default: return name;
            }
        }
        private static void AddClip(GameObject root, Transform clipRoot, object clip, string preset,
            bool vrm0, VrmExportOptions options, AvatarReport report)
        {
            if (string.IsNullOrWhiteSpace(preset))
            {
                report.Add(Severity.Error, "IMPORTED_EXPRESSION_NAME", "", "元VRMの表情名が空です。UniVRMで修正してください。");
                return;
            }
            if (ExpressionAssignmentStatus.AutoExcluded(options, preset)) return;
            // Explicit user bindings for this expression take precedence over imported assignments.
            bool explicitPreset = options.expressions.Any(e => e != null && e.preset == preset);
            if (!explicitPreset)
            {
                foreach (var binding in Items(Get(clip, vrm0 ? "Values" : "MorphTargetBindings")))
                {
                    string path = Str(Get(binding, "RelativePath"));
                    var t = string.IsNullOrEmpty(path) ? clipRoot : clipRoot.Find(path);
                    var renderer = t ? t.GetComponent<SkinnedMeshRenderer>() : null;
                    int index = (int)Number(Get(binding, "Index"), -1);
                    if (!renderer || !renderer.sharedMesh || index < 0 || index >= renderer.sharedMesh.blendShapeCount ||
                        !renderer.enabled || !renderer.gameObject.activeInHierarchy || !t.IsChildOf(root.transform))
                    {
                        report.Add(Severity.Error, "IMPORTED_EXPRESSION_REFERENCE", preset,
                            $"元VRMの表情 {path}[{index}] の参照先が見つかりません。Prefabのメッシュ・BlendShapeを確認してください。");
                        continue;
                    }
                    string shape = renderer.sharedMesh.GetBlendShapeName(index);
                    string id = AvatarIds.Of(root.transform, t);
                    float weight = Number(Get(binding, "Weight")) * (vrm0 ? 0.01f : 1f);
                    if (weight < 0 || weight > 1 || float.IsNaN(weight))
                    {
                        report.Add(Severity.Error, "IMPORTED_EXPRESSION_WEIGHT", preset, "元VRMのBlendShape重みが0～1の範囲外です。");
                        continue;
                    }
                    var old = options.expressions.FirstOrDefault(e => e.preset == preset && e.rendererId == id && e.blendShape == shape);
                    if (old == null) options.expressions.Add(new ExpressionBinding { preset = preset, rendererId = id, blendShape = shape, weight = weight });
                    else old.weight = weight;
                }
            }
            if (!options.expressionSettings.Any(x => x.name == preset))
            {
                var settings = new ExpressionSettings { name = preset, isBinary = Bool(Get(clip, vrm0 ? "IsBinary" : "IsBinary")) };
                if (!vrm0)
                {
                    foreach (var property in new[] { "OverrideBlink", "OverrideLookAt", "OverrideMouth" })
                    {
                        string value = Str(Get(clip, property));
                        if (Enum.TryParse(value, true, out ExpressionOverride parsed))
                        {
                            if (property == "OverrideBlink") settings.overrideBlink = parsed;
                            else if (property == "OverrideLookAt") settings.overrideLookAt = parsed;
                            else settings.overrideMouth = parsed;
                        }
                    }
                }
                options.expressionSettings.Add(settings);
            }
            if (vrm0)
            {
                foreach (var material in Items(Get(clip, "MaterialValues")))
                {
                    string property = Str(Get(material, "ValueName"));
                    if (property != "_Color" && property != "_ShadeColor")
                        report.Add(Severity.Warning, "IMPORTED_EXPRESSION_MATERIAL_UNSUPPORTED", preset,
                            $"元VRMの材質表情 {property} は現在の材質表情形式に対応していません。");
                    else AddMaterial(root, preset, Str(Get(material, "MaterialName")),
                        Get(material, "TargetValue"), property == "_ShadeColor" ? "shadeColor" : "color", options, report);
                }
            }
            else
            {
                foreach (var material in Items(Get(clip, "MaterialColorBindings")))
                {
                    string type = Str(Get(material, "BindType"));
                    if (type.Equals("color", StringComparison.OrdinalIgnoreCase) || type.Equals("shadeColor", StringComparison.OrdinalIgnoreCase))
                        AddMaterial(root, preset, Str(Get(material, "MaterialName")),
                            Get(material, "TargetValue"), type.Equals("shadeColor", StringComparison.OrdinalIgnoreCase) ? "shadeColor" : "color", options, report);
                    else report.Add(Severity.Warning, "IMPORTED_EXPRESSION_MATERIAL_UNSUPPORTED", preset,
                        $"元VRMの材質表情 {type} は現在の材質表情形式に対応していません。");
                }
                if (Items(Get(clip, "MaterialUVBindings")).Any())
                    report.Add(Severity.Warning, "IMPORTED_EXPRESSION_UV_UNSUPPORTED", preset,
                        "元VRMの表情によるUV移動は再出力できません。必要ならUniVRMから再出力してください。");
            }
        }
        private static void AddMaterial(GameObject root, string preset, string name, object color, string colorType,
            VrmExportOptions options, AvatarReport report)
        {
            // Current expression API can only represent base-color changes, not shade-color or UV changes.
            if (!(color is Vector4 target)) return;
            var slots = root.GetComponentsInChildren<Renderer>(true)
                .Where(r => r.enabled && r.gameObject.activeInHierarchy)
                .SelectMany(r => r.sharedMaterials.Select((m, i) => new { r, m, i }))
                .Where(s => s.m && s.m.name == name).ToArray();
            if (slots.Length == 0)
            {
                report.Add(Severity.Error, "IMPORTED_EXPRESSION_MATERIAL_MISSING", preset, "材質表情の参照先がありません: " + name);
                return;
            }
            foreach (var slot in slots)
            {
                string id = AvatarIds.Of(root.transform, slot.r.transform);
                if (!options.expressionMaterials.Any(b => b.preset == preset && b.rendererId == id && b.materialSlot == slot.i && b.colorType == colorType))
                    options.expressionMaterials.Add(new ExpressionMaterialBinding { preset = preset,
                        rendererId = id, materialSlot = slot.i, colorType = colorType,
                        color = new Color(target.x, target.y, target.z, target.w) });
            }
        }
        internal static void Prepare(GameObject root, VrmExportOptions options, AvatarReport report)
        {
            if (!options.preserveImportedVrmData || !IsImported(root)) return;
            options.expressions = options.expressions ?? new List<ExpressionBinding>();
            options.expressionSettings = options.expressionSettings ?? new List<ExpressionSettings>();
            options.expressionMaterials = options.expressionMaterials ?? new List<ExpressionMaterialBinding>();
            // Imported clips contain morph targets that should never be removed or baked as a base pose.
            options.removeUnusedBlendShapes = false;
            options.bakeCurrentBlendShapes = false;
            options.autoSpringUnassignedHair = false;
            options.vrm0SpringMergeMode = Vrm0SpringMergeMode.Off;
            options.vrm1SpringMergeMode = Vrm1SpringMergeMode.Off;
            var proxy = Component(root, "VRM.VRMBlendShapeProxy");
            var instance = Component(root, "UniVRM10.Vrm10Instance");
            if (proxy)
            {
                var avatar = Get(proxy, "BlendShapeAvatar");
                if (avatar == null)
                    report.Add(Severity.Error, "IMPORTED_VRM0_CLIPS_MISSING", "", "VRMBlendShapeProxyのBlendShapeAvatarがありません。");
                else foreach (var clip in Items(Get(avatar, "Clips")))
                    if (clip != null) AddClip(root, proxy.transform, clip, Preset0(clip), true, options, report);
            }
            if (instance)
            {
                var vrm = Get(instance, "Vrm");
                var expressions = Get(vrm, "Expression");
                if (vrm == null || expressions == null)
                    report.Add(Severity.Error, "IMPORTED_VRM1_CLIPS_MISSING", "", "Vrm10Instanceの表情Assetがありません。");
                else
                {
                    foreach (string preset in VrmExporter.Presets)
                    {
                        string field = char.ToUpperInvariant(preset[0]) + preset.Substring(1);
                        var clip = Get(expressions, field);
                        if (clip != null) AddClip(root, root.transform, clip, preset, false, options, report);
                    }
                    foreach (var clip in Items(Get(expressions, "CustomClips")))
                        if (clip != null) AddClip(root, root.transform, clip, Str(Get(clip, "name")), false, options, report);
                }
            }
            var meta0 = Get(Component(root, "VRM.VRMMeta"), "Meta");
            var meta1 = Get(Get(instance, "Vrm"), "Meta");
            if (meta0 != null)
            {
                if (string.IsNullOrWhiteSpace(options.title)) options.title = Str(Get(meta0, "Title"));
                if (string.IsNullOrWhiteSpace(options.author)) options.author = Str(Get(meta0, "Author"));
                if (options.version == "1.0") options.version = Str(Get(meta0, "Version"));
                string license = Str(Get(meta0, "LicenseType"));
                if (license.Equals("Other", StringComparison.OrdinalIgnoreCase))
                {
                    string url = Str(Get(meta0, "OtherLicenseUrl"));
                    if (string.IsNullOrEmpty(url)) report.Add(Severity.Error, "IMPORTED_LICENSE_URL_MISSING", "", "元VRMのOtherライセンスURLがありません。");
                    else options.otherLicenseUrl = url;
                }
                options.avatarPermission = Str(Get(meta0, "AllowedUser")) == "Everyone" ? "everyone" : "onlyAuthor";
                options.allowViolentUsage = Str(Get(meta0, "ViolentUssage")) == "Allow";
                options.allowSexualUsage = Str(Get(meta0, "SexualUssage")) == "Allow";
                options.commercialUsage = Str(Get(meta0, "CommercialUssage")) == "Allow" ? "corporation" : "personalNonProfit";
                if (!license.Equals("Redistribution_Prohibited", StringComparison.OrdinalIgnoreCase))
                    report.Add(Severity.Warning, "IMPORTED_VRM0_LICENSE_REVIEW", "", "元VRM 0.xの配布ライセンス: " + license + "。変換先の利用条件を再確認してください。");
            }
            if (meta1 != null)
            {
                if (string.IsNullOrWhiteSpace(options.title)) options.title = Str(Get(meta1, "Name"));
                if (string.IsNullOrWhiteSpace(options.author)) options.author = Str(Items(Get(meta1, "Authors")).FirstOrDefault());
                if (options.version == "1.0") options.version = Str(Get(meta1, "Version"));
                options.copyrightInformation = Str(Get(meta1, "CopyrightInformation"));
                options.avatarPermission = Str(Get(meta1, "AvatarPermission"));
                options.commercialUsage = Str(Get(meta1, "CommercialUsage"));
                options.modification = Str(Get(meta1, "Modification"));
                options.allowRedistribution = Bool(Get(meta1, "Redistribution"));
                options.allowViolentUsage = Bool(Get(meta1, "ViolentUsage"));
                options.allowSexualUsage = Bool(Get(meta1, "SexualUsage"));
                options.allowPoliticalOrReligiousUsage = Bool(Get(meta1, "PoliticalOrReligiousUsage"));
                options.allowAntisocialOrHateUsage = Bool(Get(meta1, "AntisocialOrHateUsage"));
                options.otherLicenseUrl = Str(Get(meta1, "OtherLicenseUrl"));
            }
            report.Add(Severity.Info, "IMPORTED_VRM_PREFAB", root.name,
                "UniVRMのPrefabから表情・利用条件・SpringBoneを再取得します。未使用BlendShapeの削除と現在の表情のBakeは停止します。");
            report.Add(Severity.Warning, "IMPORTED_VRM_VIEW_SETTINGS", root.name,
                "元VRMのLookAt・FirstPersonの個別設定と特殊なマテリアル表情はまだ完全に引き継げません。再出力後にUnityと利用先で確認してください。");
        }
        internal static void PreserveVrm1Metadata(JObject dest, object meta1)
        {
            if (dest == null || meta1 == null) return;
            var authors = Items(Get(meta1, "Authors")).OfType<string>()
                .Where(author => !string.IsNullOrWhiteSpace(author)).ToArray();
            if (authors.Length > 0) dest["authors"] = new JArray(authors);
            string contactInformation = Str(Get(meta1, "ContactInformation"));
            if (!string.IsNullOrWhiteSpace(contactInformation))
                dest["contactInformation"] = contactInformation;
            else
                dest.Property("contactInformation")?.Remove();
            // VRMC_vrm meta.references requires minItems 1, so omit the optional
            // property instead of writing an empty array.
            var references = Items(Get(meta1, "References")).OfType<string>()
                .Where(reference => !string.IsNullOrWhiteSpace(reference)).ToArray();
            if (references.Length > 0) dest["references"] = new JArray(references);
            else dest.Property("references")?.Remove();
            string thirdPartyLicenses = Str(Get(meta1, "ThirdPartyLicenses"));
            if (!string.IsNullOrWhiteSpace(thirdPartyLicenses))
                dest["thirdPartyLicenses"] = thirdPartyLicenses;
            else
                dest.Property("thirdPartyLicenses")?.Remove();
            string creditNotation = Str(Get(meta1, "CreditNotation")).Trim().ToLowerInvariant();
            if (creditNotation == "required" || creditNotation == "unnecessary")
                dest["creditNotation"] = creditNotation;
            else
                dest.Property("creditNotation")?.Remove();
        }

        internal static void PreserveMetadata(GameObject root, JObject json, VrmExportOptions options, AvatarReport report)
        {
            if (!options.preserveImportedVrmData || !IsImported(root)) return;
            var meta0 = Get(Component(root, "VRM.VRMMeta"), "Meta");
            var meta1 = Get(Get(Component(root, "UniVRM10.Vrm10Instance"), "Vrm"), "Meta");
            if (options.vrmVersion == VrmSpecVersion.Vrm0 && meta0 != null)
            {
                var dest = json["extensions"]?["VRM"]?["meta"] as JObject;
                if (dest != null)
                    foreach (var pair in new[] { new[] { "LicenseType", "licenseName" },
                        new[] { "OtherLicenseUrl", "otherLicenseUrl" }, new[] { "OtherPermissionUrl", "otherPermissionUrl" },
                        new[] { "ContactInformation", "contactInformation" }, new[] { "Reference", "reference" } })
                        dest[pair[1]] = Str(Get(meta0, pair[0]));
            }
            if (options.vrmVersion == VrmSpecVersion.Vrm1 && meta1 != null)
            {
                var dest = json["extensions"]?["VRMC_vrm"]?["meta"] as JObject;
                PreserveVrm1Metadata(dest, meta1);
            }
        }
        private static JArray EnsureArray(JObject parent, string name)
        {
            if (parent[name] is JArray existing) return existing;
            var array = new JArray();
            parent[name] = array;
            return array;
        }
        private static JArray Vec(Vector3 value) => VrmExporter.Vector(value);
        private static Vector3 Direction(object value, Vector3 fallback) => value is Vector3 v ? v : fallback;
        private static JObject Joint(Transform t, Dictionary<Transform, int> ids, float stiffness,
            float gravity, Vector3 gravityDirection, float drag, float radius)
        {
            if (!t || !ids.TryGetValue(t, out int node)) throw new InvalidOperationException("VRM SpringBoneのJointが出力Hierarchy外です。");
            return new JObject { ["node"] = node, ["hitRadius"] = Math.Max(0, radius),
                ["stiffness"] = Math.Max(0, stiffness), ["gravityPower"] = Math.Max(0, gravity),
                ["gravityDir"] = Vec(gravityDirection), ["dragForce"] = Mathf.Clamp01(drag) };
        }
        private static void Chains(Transform current, List<Transform> prefix, List<List<Transform>> output)
        {
            var chain = new List<Transform>(prefix) { current };
            if (current.childCount == 0) { output.Add(chain); return; }
            foreach (Transform child in current) Chains(child, chain, output);
        }
        internal static JObject MergeSprings(GameObject root, Dictionary<Transform, int> ids, JObject generated,
            VrmExportOptions options, AvatarReport report)
        {
            if (options != null) options.importedSpringTracking = null;
            if (!options.preserveImportedVrmData || !options.convertPhysBones || !IsImported(root)) return generated;
            var tracking = new ImportedSpringTracking { report = report };
            options.importedSpringTracking = tracking;
            var output = generated ?? new JObject { ["specVersion"] = "1.0" };
            var springs = EnsureArray(output, "springs");
            var colliders = EnsureArray(output, "colliders");
            var groups = EnsureArray(output, "colliderGroups");
            int start = springs.Count;
            int planned = 0, excluded = 0, duplicateExclusions = 0, noTailExclusions = 0, added = 0;
            var source0 = root.GetComponentsInChildren<Component>(true)
                .Where(c => c && c.GetType().FullName == "VRM.VRMSpringBone").ToArray();
            var source1 = Component(root, "UniVRM10.Vrm10Instance");
            // The imported representation is authoritative when an old VRC component happens to remain.
            var existingRoots = new HashSet<int>(springs.Cast<JObject>()
                .Select(s => (int?)s["joints"]?.First?["node"]).Where(n => n.HasValue).Select(n => n.Value));
            if (source0.Length > 0)
            {
                var colliderCache = new Dictionary<object, int>();
                var importedJoints = new HashSet<int>();
                foreach (var component in source0)
                {
                    var sourceRoots = Items(Get(component, "RootBones")).ToArray();
                    // UniVRM 0.x adds an empty spring to VRMs without springs; treat it as no spring.
                    if (sourceRoots.Length == 0) continue;
                    var references = new JArray();
                    foreach (var group in Items(Get(component, "ColliderGroups")))
                    {
                        if (!(group is Component colliderGroup) || !colliderGroup)
                            throw new InvalidOperationException("元VRM 0.xのCollider Group参照が失われました。");
                        if (!colliderCache.TryGetValue(group, out int groupIndex))
                        {
                            var indices = new JArray();
                            foreach (var sphere in Items(Get(group, "Colliders")))
                            {
                                if (!ids.TryGetValue(colliderGroup.transform, out int node))
                                    throw new InvalidOperationException("元VRMのCollider GroupがHierarchy外です。");
                                var offset = Direction(Get(sphere, "Offset"), Vector3.zero);
                                float radius = Number(Get(sphere, "Radius"));
                                indices.Add(colliders.Count);
                                colliders.Add(new JObject { ["node"] = node, ["shape"] = new JObject { ["sphere"] =
                                    new JObject { ["offset"] = Vec(offset), ["radius"] = Math.Max(0, radius) } } });
                            }
                            groupIndex = groups.Count;
                            groups.Add(new JObject { ["name"] = colliderGroup.name, ["colliders"] = indices });
                            colliderCache[group] = groupIndex;
                        }
                        references.Add(groupIndex);
                    }
                    foreach (var rootBone in sourceRoots)
                    {
                        if (!(rootBone is Transform t) || !t)
                            throw new InvalidOperationException("元VRM 0.xのSpring Root参照が失われました。");
                        if (!ids.TryGetValue(t, out int rootNode)) throw new InvalidOperationException("元VRMのSpring RootがHierarchy外です。");
                        var chains = new List<List<Transform>>(); Chains(t, new List<Transform>(), chains);
                        int candidateCount = options.vrmVersion == VrmSpecVersion.Vrm0 ? 1 : chains.Count;
                        planned += candidateCount;
                        if (existingRoots.Contains(rootNode))
                        {
                            report.Add(Severity.Warning, "IMPORTED_SPRING_DUPLICATE", t.name, "VRC由来のSpringが同じRootにあるため、元VRMのSpringを重複追加しません。");
                            excluded += candidateCount;
                            duplicateExclusions += candidateCount;
                            continue;
                        }
                        if (options.vrmVersion == VrmSpecVersion.Vrm0 && chains.Count > 1)
                            report.Add(Severity.Info, "IMPORTED_VRM0_BRANCH", t.name,
                                "VRM 0.xではRoot以下の枝を再帰的に駆動するため、共通Rootを1件として再構築します。");
                        foreach (var chain in chains)
                        {
                            if (options.vrmVersion == VrmSpecVersion.Vrm0 && chain != chains[0]) continue;
                            // VRM 1.0では1 Jointを複数のSpringへ登録できない。枝の分岐点を再使用しない。
                            var unique = options.vrmVersion == VrmSpecVersion.Vrm1
                                ? chain.Where(b => !importedJoints.Contains(ids[b])).ToList() : chain;
                            var joints = new JArray();
                            foreach (var bone in unique)
                                joints.Add(Joint(bone, ids, Number(Get(component, "m_stiffnessForce"), 1),
                                    Number(Get(component, "m_gravityPower")), Direction(Get(component, "m_gravityDir"), Vector3.down),
                                    Number(Get(component, "m_dragForce"), 0.4f), Number(Get(component, "m_hitRadius"), 0.02f)));
                            if (joints.Count < 2)
                            {
                                report.Add(Severity.Warning, "IMPORTED_SPRING_NO_TAIL", t.name, "独立したJointが2個未満の枝はVRM Springとして再現できません。");
                                excluded++;
                                noTailExclusions++;
                                continue;
                            }
                            if (options.vrmVersion == VrmSpecVersion.Vrm1)
                                foreach (var bone in unique) importedJoints.Add(ids[bone]);
                            var spring = new JObject { ["name"] = Str(Get(component, "m_comment")),
                                ["joints"] = joints, ["colliderGroups"] = (JArray)references.DeepClone() };
                            if (Get(component, "m_center") is Transform center && center && ids.TryGetValue(center, out int centerId)) spring["center"] = centerId;
                            springs.Add(spring);
                            added++;
                            var record = new ImportedSpringTracking.SpringRecord { name = Str(Get(component, "m_comment")) };
                            foreach (var bone in unique) record.nodeIds.Add(ids[bone]);
                            tracking.AddedSprings.Add(record);
                        }
                    }
                }
            }
            if (source1)
            {
                var springBone = Get(source1, "SpringBone");
                var cache = new Dictionary<object, int>();
                foreach (var springSource in Items(Get(springBone, "Springs")))
                {
                    var sourceJoints = Items(Get(springSource, "Joints")).ToList();
                    if (sourceJoints.Count == 0) continue;
                    planned++;
                    var joints = new JArray();
                    foreach (var entry in sourceJoints)
                    {
                        if (!(entry is Component joint) || !joint) throw new InvalidOperationException("元VRM1のSpring Joint参照が失われました。");
                        joints.Add(Joint(joint.transform, ids, Number(Get(entry, "m_stiffnessForce"), 1),
                            Number(Get(entry, "m_gravityPower")), Direction(Get(entry, "m_gravityDir"), Vector3.down),
                            Number(Get(entry, "m_dragForce"), 0.4f), Number(Get(entry, "m_jointRadius"), 0.02f)));
                    }
                    if (joints.Count < 2)
                    {
                        report.Add(Severity.Warning, "IMPORTED_SPRING_NO_TAIL", Str(Get(springSource, "Name")),
                            "独立したJointが2個未満の枝はVRM Springとして再現できません。");
                        excluded++;
                        noTailExclusions++;
                        continue;
                    }
                    int rootNode = (int)joints[0]["node"];
                    if (existingRoots.Contains(rootNode))
                    {
                        report.Add(Severity.Warning, "IMPORTED_SPRING_DUPLICATE", Str(Get(springSource, "Name")),
                            "VRC由来のSpringが同じRootにあるため、元VRMのSpringを重複追加しません。");
                        excluded++;
                        duplicateExclusions++;
                        continue;
                    }
                    var refs = new JArray();
                    foreach (var group in Items(Get(springSource, "ColliderGroups")))
                    {
                        if (!(group is Component cg) || !cg) throw new InvalidOperationException("元VRM1のCollider Group参照が失われました。");
                        if (!cache.TryGetValue(group, out int groupIndex))
                        {
                            var indices = new JArray();
                            foreach (var item in Items(Get(group, "Colliders")))
                            {
                                if (!(item is Component collider) || !collider || !ids.TryGetValue(collider.transform, out int node))
                                    throw new InvalidOperationException("元VRM1のCollider参照が失われました。");
                                string type = Str(Get(item, "ColliderType"));
                                var offset = Direction(Get(item, "Offset"), Vector3.zero);
                                float radius = Number(Get(item, "Radius"));
                                JObject data;
                                if (type == "Plane")
                                {
                                    var normal = Direction(Get(item, "Normal"), Vector3.up);
                                    if (normal.sqrMagnitude < 1e-10f) throw new InvalidOperationException("元VRM1の平面Colliderに有効な法線がありません。");
                                    data = ExtendedSpringCollider.Plane(node, offset, normal);
                                }
                                else
                                {
                                    JObject shape;
                                    if (type == "Sphere" || type == "SphereInside")
                                        shape = new JObject { ["sphere"] = new JObject { ["offset"] = Vec(offset), ["radius"] = radius } };
                                    else if (type == "Capsule" || type == "CapsuleInside")
                                        shape = new JObject { ["capsule"] = new JObject { ["offset"] = Vec(offset),
                                    ["tail"] = Vec(Direction(Get(item, "Tail"), Vector3.zero)), ["radius"] = radius } };
                                    else throw new InvalidOperationException("元VRM1の" + type + " Colliderは現在の再出力形式に対応していません。");
                                    data = type.EndsWith("Inside", StringComparison.Ordinal)
                                        ? ExtendedSpringCollider.Inside(node, shape) : new JObject { ["node"] = node, ["shape"] = shape };
                                }
                                indices.Add(colliders.Count); colliders.Add(data);
                            }
                            groupIndex = groups.Count;
                            groups.Add(new JObject { ["name"] = Str(Get(group, "Name")), ["colliders"] = indices });
                            cache[group] = groupIndex;
                        }
                        refs.Add(groupIndex);
                    }
                    var spring = new JObject { ["name"] = Str(Get(springSource, "Name")), ["joints"] = joints, ["colliderGroups"] = refs };
                    if (Get(springSource, "Center") is Transform center && center && ids.TryGetValue(center, out int centerId)) spring["center"] = centerId;
                    springs.Add(spring);
                    added++;
                    var record = new ImportedSpringTracking.SpringRecord { name = Str(Get(springSource, "Name")) };
                    foreach (JObject joint in joints.OfType<JObject>())
                        record.nodeIds.Add((int)joint["node"]);
                    tracking.AddedSprings.Add(record);
                }
            }
            TestAfterMergeHook?.Invoke(output);
            var outputSprings = output["springs"] as JArray ?? new JArray();
            var outputColliders = output["colliders"] as JArray ?? new JArray();
            var outputGroups = output["colliderGroups"] as JArray ?? new JArray();
            int actualAdded = Math.Max(0, outputSprings.Count - start);
            if (actualAdded != added || added != planned - excluded)
            {
                report.Add(Severity.Warning, "IMPORTED_SPRING_COUNT_MISMATCH", root.name,
                    $"取り込みSpringの件数が一致しません（予定 {planned}件、意図的な除外 {excluded}件（重複 {duplicateExclusions}件・末端なし {noTailExclusions}件）、追加 {added}件、最終出力 {actualAdded}件）。");
            }
            report.Add(Severity.Info, "IMPORTED_SPRING_COUNT", root.name,
                $"取り込みSpring: 予定 {planned}件 / 意図的な除外 {excluded}件（重複 {duplicateExclusions}件・末端なし {noTailExclusions}件）/ 追加 {added}件。最終出力に追加したSpring {actualAdded}件、Collider {outputColliders.Count}件、Group {outputGroups.Count}件を出力します。");
            return outputSprings.Count > 0 ? output : generated;
        }

        internal static bool HasImportedSprings(GameObject root)
        {
            if (!root || !IsImported(root)) return false;
            foreach (var component in root.GetComponentsInChildren<Component>(true))
            {
                if (!component || component.GetType().FullName != "VRM.VRMSpringBone") continue;
                if (Items(Get(component, "RootBones")).Any()) return true;
            }
            var source1 = Component(root, "UniVRM10.Vrm10Instance");
            if (!source1) return false;
            var springBone = Get(source1, "SpringBone");
            if (springBone == null) return false;
            foreach (var spring in Items(Get(springBone, "Springs")))
                if (Items(Get(spring, "Joints")).Count() >= 2) return true;
            return false;
        }

        private static bool HasExportableImportedChain(GameObject root)
        {
            foreach (var component in root.GetComponentsInChildren<Component>(true))
            {
                if (!component || component.GetType().FullName != "VRM.VRMSpringBone") continue;
                foreach (var value in Items(Get(component, "RootBones")))
                    if (value is Transform rootBone && rootBone && rootBone.childCount > 0) return true;
            }
            var source1 = Component(root, "UniVRM10.Vrm10Instance");
            if (!source1) return false;
            var springBone = Get(source1, "SpringBone");
            if (springBone == null) return false;
            foreach (var spring in Items(Get(springBone, "Springs")))
                if (Items(Get(spring, "Joints")).Count(j => j is Component c && c) >= 2) return true;
            return false;
        }

        internal static void EnsureImportedSpringsExported(GameObject root, JObject json,
            VrmSpecVersion version, VrmExportOptions options)
        {
            if (options == null || !options.preserveImportedVrmData || !options.convertPhysBones) return;
            if (!HasImportedSprings(root)) return;
            JArray final = version == VrmSpecVersion.Vrm0
                ? json?["extensions"]?["VRM"]?["secondaryAnimation"]?["boneGroups"] as JArray
                : json?["extensions"]?["VRMC_springBone"]?["springs"] as JArray;
            if (final != null && final.Count > 0)
            {
                VerifyImportedSpringTracking(root, json, version, options);
                return;
            }
            // Single-bone springs only produce IMPORTED_SPRING_NO_TAIL warnings and stay exportable.
            if (!HasExportableImportedChain(root)) return;
            throw new InvalidOperationException(
                "UniVRM Prefabから取り込んだSpringBoneを出力できませんでした（最終Springが0件）。" +
                "揺れ物なしのVRMを誤って出力しないため停止しました。IMPORTED_SPRING_COUNT等のレポートを確認してください。");
        }

        private static void VerifyImportedSpringTracking(GameObject root, JObject json,
            VrmSpecVersion version, VrmExportOptions options)
        {
            var tracking = options.importedSpringTracking;
            if (tracking == null || tracking.AddedSprings.Count == 0) return;
            var report = tracking.report;
            if (report == null) return;

            var finalNodes = tracking.finalNodes ?? json?["nodes"] as JArray;
            var children = BuildChildren(finalNodes);
            var driven = new HashSet<int>();
            if (version == VrmSpecVersion.Vrm1)
            {
                var springs = json?["extensions"]?["VRMC_springBone"]?["springs"] as JArray ?? new JArray();
                foreach (JObject spring in springs.OfType<JObject>())
                {
                    if (!(spring["joints"] is JArray joints)) continue;
                    foreach (JObject joint in joints.OfType<JObject>())
                        if (joint["node"] != null && joint["node"].Type == JTokenType.Integer)
                            driven.Add((int)joint["node"]);
                }
            }
            else
            {
                var boneGroups = json?["extensions"]?["VRM"]?["secondaryAnimation"]?["boneGroups"] as JArray
                                 ?? new JArray();
                foreach (JObject group in boneGroups.OfType<JObject>())
                {
                    if (!(group["bones"] is JArray bones)) continue;
                    foreach (var bone in bones)
                        if (bone.Type == JTokenType.Integer)
                            AddSubtree((int)bone, children, driven);
                }
            }

            var topology = version == VrmSpecVersion.Vrm0 ? tracking.vrm0Topology : null;
            int missing = 0;
            int recorded = 0;
            var affected = new List<string>();
            foreach (var record in tracking.AddedSprings)
            {
                var finalIds = new List<int>(record.nodeIds.Count);
                foreach (int originalId in record.nodeIds)
                {
                    recorded++;
                    int finalId = originalId;
                    if (tracking.nodeMap != null)
                        finalId = originalId >= 0 && originalId < tracking.nodeMap.Length
                            ? tracking.nodeMap[originalId] : -1;
                    finalIds.Add(finalId);
                }
                if (topology != null && MatchesJoints(topology.skippedSprings, finalIds))
                    continue;
                var shifted = topology != null ? FindShifted(topology.shiftedSprings, finalIds) : null;
                var missingNodes = new List<int>();
                foreach (int finalId in finalIds)
                {
                    if (finalId >= 0 && driven.Contains(finalId)) continue;
                    if (shifted != null && finalId >= 0 && Array.IndexOf(shifted.droppedJoints, finalId) >= 0)
                        continue;
                    missingNodes.Add(finalId);
                }
                if (missingNodes.Count == 0) continue;
                missing += missingNodes.Count;
                if (!string.IsNullOrEmpty(record.name)) affected.Add(record.name);
            }
            if (missing == 0) return;
            report.Add(Severity.Warning, "IMPORTED_SPRING_COUNT_MISMATCH", root ? root.name : "",
                $"最終出力で取り込みSpringの駆動nodeが失われました（記録Spring {tracking.AddedSprings.Count}件、" +
                $"記録node {recorded}件、消失 {missing}件、該当: {string.Join(", ", affected.Distinct().Take(5))}）。");
        }

        private static bool MatchesJoints(List<Vrm0SpringTopologyConverter.SkippedSpring> skipped, List<int> finalIds)
        {
            foreach (var item in skipped)
                if (item != null && SameJoints(item.joints, finalIds)) return true;
            return false;
        }

        private static Vrm0SpringTopologyConverter.ShiftedSpring FindShifted(
            List<Vrm0SpringTopologyConverter.ShiftedSpring> shifted, List<int> finalIds)
        {
            foreach (var item in shifted)
                if (item != null && SameJoints(item.joints, finalIds)) return item;
            return null;
        }

        private static bool SameJoints(int[] joints, List<int> finalIds)
        {
            if (joints == null || finalIds == null || joints.Length != finalIds.Count) return false;
            for (int i = 0; i < joints.Length; i++)
                if (joints[i] != finalIds[i]) return false;
            return true;
        }

        private static Dictionary<int, List<int>> BuildChildren(JArray nodes)
        {
            var children = new Dictionary<int, List<int>>();
            if (nodes == null) return children;
            for (int i = 0; i < nodes.Count; i++)
            {
                if (!(nodes[i] is JObject node) || !(node["children"] is JArray list)) continue;
                var values = new List<int>();
                foreach (var child in list)
                    if (child.Type == JTokenType.Integer) values.Add((int)child);
                if (values.Count > 0) children[i] = values;
            }
            return children;
        }

        private static void AddSubtree(int root, Dictionary<int, List<int>> children, HashSet<int> driven)
        {
            var stack = new Stack<int>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                int node = stack.Pop();
                if (!driven.Add(node)) continue;
                if (children.TryGetValue(node, out var list))
                    foreach (int child in list) stack.Push(child);
            }
        }
    }
}
