using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AvatarTransmute
{
    internal static class VrcExpressionImporter
    {
        internal static AnimationClip[] Discover(GameObject root)
        {
            if (!root) throw new ArgumentNullException(nameof(root));
            var clips = new HashSet<AnimationClip>();
            var controllers = new HashSet<RuntimeAnimatorController>();
            foreach (var animator in root.GetComponentsInChildren<Animator>(true))
                if (animator.runtimeAnimatorController) controllers.Add(animator.runtimeAnimatorController);
            foreach (var c in root.GetComponentsInChildren<Component>(true))
            {
                if (!c) continue;
                string componentName = c.GetType().Name;
                if (componentName == "ModularAvatarMergeAnimator")
                {
                    var animator = new SerializedObject(c).FindProperty("animator");
                    if (animator != null && animator.objectReferenceValue is RuntimeAnimatorController mergeController)
                        controllers.Add(mergeController);
                    continue;
                }
                if (componentName != "VRCAvatarDescriptor") continue;
                var it = new SerializedObject(c).GetIterator();
                while (it.Next(true))
                    if (it.propertyType == SerializedPropertyType.ObjectReference && it.objectReferenceValue is RuntimeAnimatorController controller)
                        controllers.Add(controller);
            }
            foreach (var controller in controllers)
                foreach (var clip in controller.animationClips)
                    if (clip && AnimationUtility.GetCurveBindings(clip).Any(b => IsShape(b) || (typeof(Renderer).IsAssignableFrom(b.type) && b.propertyName.StartsWith("material.",StringComparison.Ordinal)))) clips.Add(clip);
            return clips.OrderBy(c => c.name).ThenBy(c => AssetDatabase.GetAssetPath(c)).ToArray();
        }

        internal static ExpressionClipChoice[] DiscoverChoices(GameObject root) =>
            ExpressionClipCatalog.Describe(Discover(root));
        private static bool IsShape(EditorCurveBinding binding) =>
            binding.type == typeof(SkinnedMeshRenderer) && binding.propertyName.StartsWith("blendShape.", StringComparison.Ordinal);
        private static bool IsColor(EditorCurveBinding b) => typeof(Renderer).IsAssignableFrom(b.type) &&
            b.propertyName.StartsWith("material._Color.", StringComparison.Ordinal) &&
            b.propertyName.Length == "material._Color.".Length + 1 && "rgba".IndexOf(b.propertyName[b.propertyName.Length-1]) >= 0;
        internal static Transform ResolvePath(GameObject root, string path)
        {
            var current = root.transform;
            if (!string.IsNullOrEmpty(path)) foreach (var part in path.Split('/'))
            {
                var matches = current.Cast<Transform>().Where(t => t.name == part).ToArray();
                if (matches.Length != 1) return null;
                current = matches[0];
            }
            return current;
        }
        internal static AvatarReport Assign(GameObject root, AnimationClip clip, float time, string preset, VrmExportOptions options)
        {
            if (!root || !clip || options == null) throw new ArgumentNullException();
            if (string.IsNullOrWhiteSpace(preset) || float.IsNaN(time) || time < 0 || time > clip.length)
                throw new ArgumentException("VRM表情名またはサンプル時刻が不正です。");
            ExpressionAssignmentStatus.NormalizeLists(options);
            var report = new AvatarReport();
            var bindings = new List<ExpressionBinding>();
            var materials = new List<ExpressionMaterialBinding>();
            var shapeCache = new AutomaticAssignment.ShapeCache();
            int invalid = 0;
            int skipped = AnimationUtility.GetObjectReferenceCurveBindings(clip).Length;
            foreach (var binding in AnimationUtility.GetCurveBindings(clip))
            {
                if (IsColor(binding))
                {
                    var node = ResolvePath(root,binding.path);
                    var renderer = node ? node.GetComponent<Renderer>() : null;
                    var curve = AnimationUtility.GetEditorCurve(clip,binding);
                    float value = curve == null ? float.NaN : curve.Evaluate(time);
                    if (!renderer || !renderer.enabled || !node.gameObject.activeInHierarchy || float.IsNaN(value) || float.IsInfinity(value) || value < 0 || value > 1)
                    { invalid++; report.Add(Severity.Warning,"EXPRESSION_MATERIAL_SKIPPED",binding.path,"材質カーブの参照または値が不正です。他の割当を続行します。"); continue; }
                    for (int slot=0;slot<renderer.sharedMaterials.Length;slot++)
                    {
                        var m=renderer.sharedMaterials[slot];
                        if (!m || !m.HasProperty("_Color")) continue;
                        string id=AvatarIds.Of(root.transform,node);
                        var item=materials.Find(b=>b.rendererId==id && b.materialSlot==slot);
                        if (item==null) { item=new ExpressionMaterialBinding { preset=preset,rendererId=id,materialSlot=slot,color=m.GetColor("_Color") }; materials.Add(item); }
                        var c=item.color; int channel="rgba".IndexOf(binding.propertyName[binding.propertyName.Length-1]);
                        c[channel]=value; item.color=c;
                    }
                    continue;
                }
                if (!IsShape(binding)) { skipped++; continue; }
                try
                {
                string name = binding.propertyName.Substring("blendShape.".Length);
                var current = ResolvePath(root,binding.path);
                var skins = current ? current.GetComponents<SkinnedMeshRenderer>() : new SkinnedMeshRenderer[0];
                if (skins.Length != 1 || !skins[0].sharedMesh || skins[0].sharedMesh.GetBlendShapeIndex(name) < 0)
                {
                    var candidates=root.GetComponentsInChildren<SkinnedMeshRenderer>(true).Where(r=>r.enabled && r.gameObject.activeInHierarchy && r.sharedMesh && r.sharedMesh.GetBlendShapeIndex(name)>=0).ToArray();
                    if(candidates.Length!=1) throw new InvalidOperationException("表情のメッシュまたはBlendShapeが欠落・曖昧です: " + binding.path + "/" + name);
                    skins=candidates; current=skins[0].transform;
                    report.Add(Severity.Warning,"EXPRESSION_PATH_RECOVERED",binding.path,"同じBlendShapeを持つ唯一のメッシュへ再割当: "+AvatarIds.Label(root.transform,current));
                }
                if (!skins[0].enabled || !current.gameObject.activeInHierarchy)
                    throw new InvalidOperationException("非表示メッシュへの表情割当です: " + binding.path);
                var curve = AnimationUtility.GetEditorCurve(clip, binding);
                if (curve == null) throw new InvalidOperationException("表情カーブを読み取れません。");
                float value = curve.Evaluate(time);
                if (float.IsNaN(value) || value < 0 || value > 100)
                    throw new InvalidOperationException("VRM割当では0–100のBlendShape重みが必要です: " + name);
                if (value == 0) continue;
                if (skins[0].sharedMesh.isReadable && !shapeCache.Effective(skins[0].sharedMesh, name))
                    throw new InvalidOperationException("BlendShape「" + name + "」は変形量が0のため表情として使用できません。");
                bindings.Add(new ExpressionBinding { preset = preset, rendererId = AvatarIds.Of(root.transform, current), blendShape = name, weight = value / 100f });
                }
                catch (InvalidOperationException ex)
                {
                    invalid++;
                    report.Add(Severity.Warning, "EXPRESSION_BINDING_SKIPPED", binding.path + "/" + binding.propertyName, ex.Message + " この項目を除外し、他の項目を続行します。");
                }
            }
            if (skipped > 0) report.Add(Severity.Warning, "EXPRESSION_UNSUPPORTED_CURVES", clip.name,
                $"未対応のカーブが{skipped}本あります。レイヤー色・画像差替え・表示切替はVRM表情へ直接変換できません。チーク用メッシュのBlendShapeまたは基本色（_Color）で設定してください。");
            if (bindings.Count == 0 && materials.Count == 0)
            {
                report.Add(Severity.Warning, "EXPRESSION_ASSIGNMENT_UNCHANGED", clip.name,
                    $"有効な正の重みのBlendShapeが0件です（無効項目{invalid}件）。既存の{preset}割当を保持しました。");
                report.findings.AddRange(ExpressionAssignmentStatus.Inspect(root, options, preset).findings);
                return report;
            }
            // 読取に成功してから指定プリセットだけを置換する。
            options.excludedAutoExpressionPresets.RemoveAll(p => p == preset);
            options.expressions.RemoveAll(e => e.preset == preset);
            options.expressions.AddRange(bindings.GroupBy(b => new { b.rendererId,b.blendShape }).Select(g => g.OrderByDescending(b => b.weight).First()));
            options.expressionMaterials.RemoveAll(e=>e.preset==preset);
            options.expressionMaterials.AddRange(materials);
            if (!options.expressionSettings.Any(e => e.name == preset)) options.expressionSettings.Add(new ExpressionSettings { name = preset });
            report.Add(Severity.Info, "EXPRESSION_ASSIGNED", clip.name, $"{preset}へ{bindings.Count}シェイプ・{materials.Count}材質を時刻{time:F3}秒で割り当てました。");
            // Keep the existing finding contract while recording the assigned preset in a
            // structured field, so the Next UI does not have to parse localized Japanese text.
            report.Add(Severity.Info, "EXPRESSION_ASSIGNED_FX", preset, clip.name);
            if (skipped > 0) report.Add(Severity.Warning, "EXPRESSION_NON_MORPH", clip.name,
                $"基本色以外の材質・Transform・参照切替など{skipped}本のカーブは表情に変換しません。チークがレイヤー色・画像切替・非表示オブジェクトの場合は手動ベイクが必要です。Animatorの遷移・合成も再現しません。");
            report.findings.AddRange(ExpressionAssignmentStatus.Inspect(root, options, preset).findings);
            return report;
        }
    }
}
