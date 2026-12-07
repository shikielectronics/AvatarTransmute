using System;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AvatarTransmute
{
    [Serializable]
    internal sealed class VrmAssignmentPanel
    {
        [NonSerialized] private AnimationClip[] clips = new AnimationClip[0];
        [SerializeField] private string expressionSearch = "", shapeSearch = "", clipSearch = "";
        [SerializeField] private string selectedExpression = "happy";
        [SerializeField] private Vector2 shapeScroll;
        [SerializeField] private bool showShapes;
        [SerializeField] private int shapePage;
        internal void DrawExpressions(GameObject root, VrmExportOptions options, Action<AvatarReport> result)
        {
            if (!root) return;
            ExpressionAssignmentStatus.NormalizeLists(options);
            EditorGUILayout.Space();
            EditorGUILayout.LabelField(Localizer.Get("ui.panels.text001"), EditorStyles.boldLabel);
            if (GUILayout.Button(Localizer.Get("ui.panels.text002")))
                Do(() => Publish(AvatarTransmuteApi.AutoAssignExpressions(root, options), result));
            DrawAssignmentWarnings(root, options);
            expressionSearch=EditorGUILayout.TextField(Localizer.Get("ui.panels.text003"),expressionSearch);
            var names=VrmExporter.Presets.Concat(options.expressionSettings.Select(e=>e.name)).Distinct()
                .Where(n=>Contains(n,expressionSearch)||Contains(JapaneseExportSettings.Expression(n),expressionSearch)).ToArray();
            int current=Array.IndexOf(names,selectedExpression);
            if(names.Length>0)
            {
                int choice=GUILayout.SelectionGrid(current,names.Select(n=>JapaneseExportSettings.Expression(n)).ToArray(),3);
                if(choice>=0 && choice<names.Length) selectedExpression=names[choice];
            }
            else EditorGUILayout.LabelField(Localizer.Get("ui.panels.text004"));
            string selectedName=selectedExpression;
            EditorGUILayout.LabelField(Localizer.Get("ui.panels.text005")+JapaneseExportSettings.Expression(selectedName),EditorStyles.boldLabel);
            if(selectedName=="surprised" && options.vrmVersion==VrmSpecVersion.Vrm0)
                EditorGUILayout.HelpBox(Localizer.Get("ui.panels.text006"),MessageType.Info);
            bool excluded = ExpressionAssignmentStatus.AutoExcluded(options, selectedName);
            bool nextExcluded = EditorGUILayout.ToggleLeft(Localizer.Get("ui.panels.text007"), excluded);
            if (nextExcluded != excluded)
            {
                options.excludedAutoExpressionPresets.RemoveAll(p => p == selectedName);
                if (nextExcluded) options.excludedAutoExpressionPresets.Add(selectedName);
                GUI.changed = true;
            }
            if (nextExcluded) EditorGUILayout.HelpBox(Localizer.Get("ui.panels.text008"), MessageType.Info);
            DrawAllExpressions(root, options, result);
            int assignedCount = options.expressions.Count(e => e != null && e.preset == selectedName && ExpressionAssignmentStatus.ShapeIssue(root, e) == null);
            int materialCount = options.expressionMaterials.Count(e => e.preset == selectedName);
            EditorGUILayout.LabelField(Localizer.Format("ui.panels.format001", assignedCount, materialCount));
            if (!ExpressionAssignmentStatus.AutoExcluded(options, selectedName) && !ExpressionAssignmentStatus.HasUsableAssignment(root, options, selectedName))
            {
                EditorGUILayout.HelpBox(Localizer.Get("ui.panels.text009"), MessageType.Warning);
                showShapes = true;
            }
            // Reading these controls must not persist an ExpressionSettings entry just for viewing the
            // section (audit A3-05). Show the effective defaults and only materialize the entry when the
            // user actually changes one of the controls; the toggle/popup set GUI.changed themselves.
            var setting = options.expressionSettings.Find(e => e.name == selectedName);
            bool currentBinary = setting != null ? setting.isBinary : false;
            var currentBlink = setting != null ? setting.overrideBlink : ExpressionOverride.none;
            var currentLookAt = setting != null ? setting.overrideLookAt : ExpressionOverride.none;
            var currentMouth = setting != null ? setting.overrideMouth : ExpressionOverride.none;
            bool nextBinary = EditorGUILayout.ToggleLeft(Localizer.Get("ui.panels.text010"), currentBinary);
            var nextBlink = JapaneseExportSettings.Override(Localizer.Get("ui.panels.text011"), currentBlink);
            var nextLookAt = JapaneseExportSettings.Override(Localizer.Get("ui.panels.text012"), currentLookAt);
            var nextMouth = JapaneseExportSettings.Override(Localizer.Get("ui.panels.text013"), currentMouth);
            bool settingsEdited = nextBinary != currentBinary || nextBlink != currentBlink ||
                nextLookAt != currentLookAt || nextMouth != currentMouth;
            if (setting == null && settingsEdited)
            {
                setting = new ExpressionSettings { name = selectedName };
                options.expressionSettings.Add(setting);
            }
            if (setting != null && settingsEdited)
            {
                setting.isBinary = nextBinary;
                setting.overrideBlink = nextBlink;
                setting.overrideLookAt = nextLookAt;
                setting.overrideMouth = nextMouth;
            }
            if(GUILayout.Button(Localizer.Get("ui.panels.text014"))) Do(()=>ExpressionFacePreview.Open(root,options,selectedName));
            int remove=-1;
            for(int i=0;i<options.expressions.Count;i++)
            {
                var e=options.expressions[i]; if(e.preset!=selectedName) continue;
                EditorGUILayout.BeginVertical(EditorStyles.helpBox);
                EditorGUILayout.BeginHorizontal();
                EditorGUILayout.LabelField(e.blendShape ?? Localizer.Get("ui.panels.text015"),EditorStyles.wordWrappedLabel);
                if(GUILayout.Button(Localizer.Get("ui.panels.text016"),GUILayout.Width(48))) remove=i;
                EditorGUILayout.EndHorizontal();
                var t=AvatarIds.Resolve(root.transform,e.rendererId);
                EditorGUILayout.LabelField(t?AvatarIds.Label(root.transform,t):Localizer.Get("ui.panels.text017"),EditorStyles.wordWrappedMiniLabel);
                e.weight=EditorGUILayout.Slider(Localizer.Get("ui.panels.text018"),e.weight,0,1);
                string issue = ExpressionAssignmentStatus.ShapeIssue(root, e);
                if (issue != null) EditorGUILayout.HelpBox(issue, MessageType.Warning);
                EditorGUILayout.EndVertical();
            }
            if(remove>=0) options.expressions.RemoveAt(remove);
            int removeMaterial=-1;
            for(int i=0;i<options.expressionMaterials.Count;i++)
            {
                var b=options.expressionMaterials[i];if(b.preset!=selectedName) continue;
                var m=ExpressionMaterialSupport.Resolve(root,b);
                EditorGUILayout.BeginHorizontal();
                b.color=EditorGUILayout.ColorField(new GUIContent(m?m.name:Localizer.Get("ui.panels.text019")),b.color,true,true,false);
                if(GUILayout.Button(Localizer.Get("ui.panels.text016"),GUILayout.Width(48)))removeMaterial=i;
                EditorGUILayout.EndHorizontal();
            }
            if(removeMaterial>=0)options.expressionMaterials.RemoveAt(removeMaterial);
            showShapes=EditorGUILayout.Foldout(showShapes,Localizer.Get("ui.panels.text020"),true);
            if(showShapes)
            {
                string search = EditorGUILayout.TextField(Localizer.Get("ui.panels.text021"), shapeSearch);
                if (search != shapeSearch) { shapeSearch = search; shapePage = 0; }
                var matches = root.GetComponentsInChildren<SkinnedMeshRenderer>(true).Where(r => r.sharedMesh)
                    .SelectMany(r => Enumerable.Range(0, r.sharedMesh.blendShapeCount)
                        .Select(i => new { renderer = r, shape = r.sharedMesh.GetBlendShapeName(i) }))
                    .Where(x => Contains(x.shape, shapeSearch) || Contains(x.renderer.name, shapeSearch)).ToArray();
                const int pageSize = 50;
                int pages = Math.Max(1, (matches.Length + pageSize - 1) / pageSize);
                shapePage = Math.Max(0, Math.Min(shapePage, pages - 1));
                EditorGUILayout.BeginHorizontal();
                using (new EditorGUI.DisabledScope(shapePage == 0)) if (GUILayout.Button(Localizer.Get("ui.panels.text022"))) shapePage--;
                EditorGUILayout.LabelField(Localizer.Format("ui.panels.format002", matches.Length, shapePage + 1, pages));
                using (new EditorGUI.DisabledScope(shapePage >= pages - 1)) if (GUILayout.Button(Localizer.Get("ui.panels.text023"))) shapePage++;
                EditorGUILayout.EndHorizontal();
                shapeScroll=EditorGUILayout.BeginScrollView(shapeScroll,GUILayout.Height(230));
                foreach (var candidate in matches.Skip(shapePage * pageSize).Take(pageSize))
                {
                    var r = candidate.renderer; string shape = candidate.shape;
                    string id = AvatarIds.Of(root.transform, r.transform);
                    bool assigned = options.expressions.Any(e => e.preset == selectedName && e.rendererId == id && e.blendShape == shape);
                    bool active = r.enabled && r.gameObject.activeInHierarchy;
                    EditorGUILayout.BeginHorizontal();
                    GUILayout.Label(shape + " — " + r.name + (active ? "" : Localizer.Get("ui.panels.text024")), EditorStyles.wordWrappedMiniLabel);
                    using (new EditorGUI.DisabledScope(assigned || !active))
                        if (GUILayout.Button(assigned ? Localizer.Get("ui.panels.text025") : Localizer.Get("ui.panels.text026"), GUILayout.Width(52)))
                        {
                            options.expressions.Add(new ExpressionBinding { preset = selectedName, rendererId = id, blendShape = shape });
                            options.excludedAutoExpressionPresets.RemoveAll(p => p == selectedName);
                            GUI.changed = true;
                        }
                    EditorGUILayout.EndHorizontal();
                }
                EditorGUILayout.EndScrollView();
            }
            EditorGUILayout.HelpBox(Localizer.Get("ui.panels.text027"),MessageType.Info);
        }
        private void DrawAssignmentWarnings(GameObject root, VrmExportOptions options)
        {
            var missing = ExpressionAssignmentStatus.MissingEmotions(root, options);
            if (missing.Length > 0)
            {
                EditorGUILayout.HelpBox(Localizer.Get("ui.panels.text028") + string.Join(Localizer.Get("ui.panels.text029"), missing.Select(ExpressionAssignmentStatus.Label)) +
                    Localizer.Get("ui.panels.text030"), MessageType.Warning);
                for (int i = 0; i < missing.Length; i++)
                {
                    if (i % 3 == 0) EditorGUILayout.BeginHorizontal();
                    string preset = missing[i];
                    if (GUILayout.Button(JapaneseExportSettings.Expression(preset) + Localizer.Get("ui.panels.text031")))
                    { selectedExpression = preset; expressionSearch = ""; showShapes = true; }
                    if (i % 3 == 2 || i == missing.Length - 1) EditorGUILayout.EndHorizontal();
                }
            }
            var broken = options.expressions.Where(e => e != null && ExpressionAssignmentStatus.ShapeIssue(root, e) != null).ToArray();
            if (broken.Length > 0)
            {
                EditorGUILayout.HelpBox(Localizer.Format("ui.panels.format003", broken.Length), MessageType.Warning);
                foreach (var binding in broken.Take(6))
                    if (GUILayout.Button(JapaneseExportSettings.Expression(binding.preset) + " / " + binding.blendShape + Localizer.Get("ui.panels.text031")))
                    { selectedExpression = binding.preset; expressionSearch = ""; showShapes = true; }
                if (broken.Length > 6) EditorGUILayout.LabelField(Localizer.Format("ui.panels.format004", broken.Length - 6));
            }
        }

        internal static Finding[] ExpressionWarnings(AvatarReport report)
        {
            if (report == null) return new Finding[0];
            return report.findings.Where(f => f != null && f.severity != Severity.Info &&
                (f.code == "EXPRESSION_PRESET_UNASSIGNED" || f.code == "EXPRESSION_BINDING_UNAVAILABLE" ||
                 f.code == "EXPRESSION_BINDING_SKIPPED" || f.code == "EXPRESSION_MATERIAL_SKIPPED" ||
                 f.code == "EXPRESSION_ASSIGNMENT_UNCHANGED" || f.code == "EXPRESSION_UNSUPPORTED_CURVES" ||
                 f.code == "AUTO_AMBIGUOUS" || f.code == "AUTO_CLIP_SKIPPED" || f.code == "FACIAL_SHAPES_PRESERVED" ||
                 f.code == "BLINK_NOT_FOUND" || f.code == "EXPRESSION_INVALID" || f.code == "EXPRESSION_MATERIAL_INVALID"))
                .GroupBy(f => new { f.code, f.path, f.message }).Select(g => g.First())
                .OrderByDescending(f => f.code == "EXPRESSION_BINDING_SKIPPED" || f.code == "EXPRESSION_BINDING_UNAVAILABLE").ToArray();
        }

        internal static void NotifyExpressionWarnings(AvatarReport report)
        {
            var warnings = ExpressionWarnings(report);
            if (warnings.Length == 0) return;
            string details = string.Join("\n\n", warnings.Take(8).Select(f => f.path + "\n" + f.message));
            if (warnings.Length > 8) details += Localizer.Format("ui.panels.format005", warnings.Length - 8);
            EditorUtility.DisplayDialog(Localizer.Get("ui.panels.text032"),
                Localizer.Get("ui.panels.text033") + details, Localizer.Get("ui.panels.text034"));
        }

        private static void Publish(AvatarReport report, Action<AvatarReport> result)
        {
            // Dialogs are only shown for explicit operations, never on each GUI repaint.
            GUI.changed = true;
            result(report);
            NotifyExpressionWarnings(report);
        }
        private static bool Contains(string value,string query)=>string.IsNullOrEmpty(query)||(value??"").IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0;
        internal void DrawPhysics(GameObject root, VrmExportOptions options, Action<AvatarReport> result)
        {
            DrawCollisions(root, options, result);
            EditorGUILayout.Space(); EditorGUILayout.LabelField(Localizer.Get("ui.panels.text035"), EditorStyles.boldLabel);
            EditorGUILayout.HelpBox(Localizer.Get("ui.panels.text036"), MessageType.Info);
            if (GUILayout.Button(Localizer.Get("ui.panels.text037"))) options.manualSprings.Add(new ManualSpringBinding());
            int remove = -1;
            for (int i = 0; i < options.manualSprings.Count; i++)
            {
                var b = options.manualSprings[i];
                EditorGUILayout.BeginVertical(EditorStyles.helpBox);
                var current = AvatarIds.Resolve(root.transform, b.rootId);
                var next = (Transform)EditorGUILayout.ObjectField(Localizer.Get("ui.panels.text038"), current, typeof(Transform), true);
                if (next != current && next && next.IsChildOf(root.transform)) b.rootId = AvatarIds.Of(root.transform, next);
                b.radius = Mathf.Max(0, EditorGUILayout.FloatField(Localizer.Get("ui.panels.text039"), b.radius));
                b.pull = EditorGUILayout.Slider(Localizer.Get("ui.panels.text040"), b.pull, 0, 1);
                b.spring = EditorGUILayout.Slider(Localizer.Get("ui.panels.text041"), b.spring, 0, 1);
                b.gravity = EditorGUILayout.Slider(Localizer.Get("ui.panels.text042"), b.gravity, -1, 1);
                b.endpoint = EditorGUILayout.Vector3Field(Localizer.Get("ui.panels.text043"), b.endpoint);
                int deleteCollider = -1;
                for (int c = 0; c < b.colliderIds.Count; c++)
                {
                    EditorGUILayout.BeginHorizontal();
                    var old = AvatarIds.Resolve(root.transform, b.colliderIds[c]);
                    var selected = (Transform)EditorGUILayout.ObjectField(Localizer.Get("ui.panels.text044"), old, typeof(Transform), true);
                    if (selected && (selected == root.transform || selected.IsChildOf(root.transform))) b.colliderIds[c] = AvatarIds.Of(root.transform, selected);
                    if (GUILayout.Button("−", GUILayout.Width(25))) deleteCollider = c;
                    EditorGUILayout.EndHorizontal();
                }
                if (deleteCollider >= 0) b.colliderIds.RemoveAt(deleteCollider);
                if (GUILayout.Button(Localizer.Get("ui.panels.text045"))) b.colliderIds.Add(null);
                if (GUILayout.Button(Localizer.Get("ui.panels.text046"))) remove = i;
                EditorGUILayout.EndVertical();
            }
            if (remove >= 0) options.manualSprings.RemoveAt(remove);
        }
        private static void DrawCollisions(GameObject root, VrmExportOptions options, Action<AvatarReport> result)
        {
            EditorGUILayout.Space(); EditorGUILayout.LabelField(Localizer.Get("ui.panels.text047"), EditorStyles.boldLabel);
            if (GUILayout.Button(Localizer.Get("ui.panels.text048")))
                AvatarTransmuteApi.ApplyStableSpringPreset(options);
            EditorGUILayout.HelpBox(Localizer.Get("ui.panels.text049"), MessageType.Info);
            if (GUILayout.Button(Localizer.Get("ui.panels.text050")))
                Do(() => result(AvatarTransmuteApi.AutoAssignSpringRoots(root, options)));
            EditorGUILayout.HelpBox(Localizer.Get("ui.panels.text051"), MessageType.Info);
            if (GUILayout.Button(Localizer.Get("ui.panels.text052"))) options.springCollisions.Add(new SpringCollisionBinding());
            int remove = -1;
            for (int i = 0; i < options.springCollisions.Count; i++)
            {
                var b = options.springCollisions[i];
                EditorGUILayout.BeginVertical(EditorStyles.helpBox);
                var current = AvatarIds.Resolve(root.transform, b.rootId);
                var chosen = (Transform)EditorGUILayout.ObjectField(Localizer.Get("ui.panels.text053"), current, typeof(Transform), true);
                if (chosen != current) b.rootId = chosen && (chosen == root.transform || chosen.IsChildOf(root.transform)) ? AvatarIds.Of(root.transform, chosen) : null;
                if (current) GUILayout.Label(AvatarIds.Label(root.transform, current), EditorStyles.wordWrappedLabel);
                b.suppressGravity = EditorGUILayout.ToggleLeft(Localizer.Get("ui.panels.text054"), b.suppressGravity);
                if (!b.suppressGravity)
                {
                    b.overrideGravity = EditorGUILayout.ToggleLeft(Localizer.Get("ui.panels.text055"), b.overrideGravity);
                    if (b.overrideGravity)
                    {
                        b.gravityOverride = EditorGUILayout.Slider(Localizer.Get("ui.panels.text056"), b.gravityOverride, -2f, 2f);
                        EditorGUILayout.LabelField(Localizer.Get("ui.panels.text057"), EditorStyles.wordWrappedMiniLabel);
                    }
                }
                b.preserveJoints = EditorGUILayout.ToggleLeft(Localizer.Get("ui.panels.text058"), b.preserveJoints);
                b.legs = EditorGUILayout.ToggleLeft(Localizer.Get("ui.panels.text059"), b.legs);
                if (b.legs) b.legRadius = EditorGUILayout.FloatField(Localizer.Get("ui.panels.text060"), b.legRadius);
                b.arms = EditorGUILayout.ToggleLeft(Localizer.Get("ui.panels.text061"), b.arms);
                if (b.arms) b.armRadius = EditorGUILayout.FloatField(Localizer.Get("ui.panels.text062"), b.armRadius);
                b.torso = EditorGUILayout.ToggleLeft(Localizer.Get("ui.panels.text063"), b.torso);
                if (b.torso) b.torsoRadius = EditorGUILayout.FloatField(Localizer.Get("ui.panels.text064"), b.torsoRadius);
                int delete = -1;
                for (int j = 0; j < b.colliderIds.Count; j++)
                {
                    EditorGUILayout.BeginHorizontal();
                    var old = AvatarIds.Resolve(root.transform, b.colliderIds[j]);
                    var next = (Transform)EditorGUILayout.ObjectField(Localizer.Get("ui.panels.text065"), old, typeof(Transform), true);
                    if (next != old) b.colliderIds[j] = next && (next == root.transform || next.IsChildOf(root.transform)) ? AvatarIds.Of(root.transform, next) : null;
                    if (GUILayout.Button("−", GUILayout.Width(25))) delete = j;
                    EditorGUILayout.EndHorizontal();
                }
                if (delete >= 0) b.colliderIds.RemoveAt(delete);
                if (GUILayout.Button(Localizer.Get("ui.panels.text066"))) b.colliderIds.Add(null);
                if (GUILayout.Button(Localizer.Get("ui.panels.text067"))) remove = i;
                EditorGUILayout.EndVertical();
            }
            if (remove >= 0) options.springCollisions.RemoveAt(remove);
        }
        [Serializable] private sealed class ClipRow
        {
            public string name;
            public AnimationClip clip;
            public float time;
        }
        [SerializeField] private System.Collections.Generic.List<ClipRow> rows = new System.Collections.Generic.List<ClipRow>();
        [SerializeField] private string customName = "";
        private void DrawAllExpressions(GameObject root, VrmExportOptions options, Action<AvatarReport> result)
        {
            if(GUILayout.Button(Localizer.Get("ui.panels.text068")))Do(()=>clips=AvatarTransmuteApi.GetVrcExpressionClips(root));
            string name=selectedExpression;
            var row=rows.Find(r=>r.name==name);
            if(row==null){row=new ClipRow{name=name};rows.Add(row);}
            clipSearch=EditorGUILayout.TextField(Localizer.Get("ui.panels.text069"),clipSearch);
            var filtered=(clips??new AnimationClip[0]).Where(c=>c && Contains(c.name,clipSearch)).ToArray();
            if(filtered.Length>0)
            {
                int choice=EditorGUILayout.Popup(Localizer.Get("ui.panels.text070"),Array.IndexOf(filtered,row.clip)+1,
                    new[]{Localizer.Get("ui.panels.text071")}.Concat(filtered.Select(c=>c.name+" — "+AssetDatabase.GetAssetPath(c))).ToArray());
                if(choice>0 && row.clip!=filtered[choice-1]){row.clip=filtered[choice-1];row.time=AutomaticAssignment.SampleTime(row.clip);}
            }
            var clip=(AnimationClip)EditorGUILayout.ObjectField(Localizer.Get("ui.panels.text072"),row.clip,typeof(AnimationClip),false);
            if(clip!=row.clip){row.clip=clip;row.time=clip?AutomaticAssignment.SampleTime(clip):0;}
            row.time=EditorGUILayout.Slider(Localizer.Get("ui.panels.text073"),row.time,0,row.clip?row.clip.length:0);
            using(new EditorGUI.DisabledScope(!row.clip))
                if(GUILayout.Button(Localizer.Get("ui.panels.text074")))
                    Do(() => Publish(AvatarTransmuteApi.AssignVrcExpression(root,row.clip,row.time,name,options), result));
            if(GUILayout.Button(Localizer.Get("ui.panels.text075")))
            {
                options.expressions.RemoveAll(e=>e.preset==name); options.expressionMaterials.RemoveAll(e=>e.preset==name);
                if (!options.excludedAutoExpressionPresets.Contains(name)) options.excludedAutoExpressionPresets.Add(name);
                GUI.changed = true;
            }
            customName=EditorGUILayout.TextField(Localizer.Get("ui.panels.text076"),customName);
            if(GUILayout.Button(Localizer.Get("ui.panels.text077"))&&!string.IsNullOrWhiteSpace(customName))
            {
                string n=customName.Trim();
                if(!VrmExporter.Presets.Contains(n)&&!options.expressionSettings.Any(e=>e.name==n))options.expressionSettings.Add(new ExpressionSettings{name=n});
                selectedExpression=n;expressionSearch="";customName="";
            }
        }
        private static void Do(Action action)
        {
            try { action(); }
            catch (ExitGUIException) { throw; }
            catch (Exception e) { Debug.LogException(e); EditorUtility.DisplayDialog("Avatar Transmute", e.Message, "OK"); }
        }
    }
}
