using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
namespace AvatarTransmute
{
    internal sealed class ExpressionFacePreview : EditorWindow
    {
        private GameObject source, copy;
        private VrmExportOptions options;
        private string expression;
        private PreviewRenderUtility preview;
        private readonly List<Material> ownedMaterials=new List<Material>();
        private readonly Dictionary<SkinnedMeshRenderer,float[]> baseline=new Dictionary<SkinnedMeshRenderer,float[]>();
        private readonly Dictionary<Material,Dictionary<string,Color>> colors=new Dictionary<Material,Dictionary<string,Color>>();
        private Vector3 focus, forward;
        private Transform gazeHead, leftEye, rightEye;
        private Quaternion leftEyeBaseline, rightEyeBaseline;
        private LookAtWriter.GazeLimits gazeLimits = LookAtWriter.GazeLimits.Default;
        private float amount=1, distance=.65f, yaw;
        private bool contactSheet;
        private Vector2 contactScroll;
        private readonly Dictionary<string, RenderTexture> cachedFrames = new Dictionary<string, RenderTexture>(StringComparer.Ordinal);
        private string cachedRenderKey;
        internal int RenderCallCount { get; private set; }
        internal static void Open(GameObject root,VrmExportOptions options,string expression)
            => OpenPreview(root, options, expression, false);
        internal static void OpenContactSheet(GameObject root,VrmExportOptions options)
            => OpenPreview(root, options, "happy", true);
        private static void OpenPreview(GameObject root,VrmExportOptions options,string expression,bool all)
        {
            var window=GetWindow<ExpressionFacePreview>(Localizer.Get("ui.panels.text097"));
            window.Release();window.source=root;window.options=options;window.expression=expression;window.contactSheet=all;
            window.minSize=new Vector2(340,420);
            try{window.Build();window.Show();window.Repaint();}
            catch{window.Release();throw;}
        }
        private void Build()
        {
            // Instantiate under an inactive parent so copied scripts cannot start running.
            var holder=new GameObject("AvatarTransmute Preview Inactive"){hideFlags=HideFlags.HideAndDontSave};
            holder.SetActive(false);
            try
            {
                gazeLimits=LookAtWriter.ReadBoneGazeLimits(source);
                copy=Instantiate(source,holder.transform,false);
                copy.hideFlags=HideFlags.HideAndDontSave;
                var animator=copy.GetComponent<Animator>();
                var head=animator && animator.avatar && animator.isHuman?animator.GetBoneTransform(HumanBodyBones.Head):null;
                var headPosition=head?head.position:copy.transform.position+Vector3.up*1.5f;
                focus=headPosition+copy.transform.up*.06f;
                forward=copy.transform.forward;
                if (ExpressionGazePose.TryBind(copy, out gazeHead, out leftEye, out rightEye))
                {
                    leftEyeBaseline = leftEye.rotation;
                    rightEyeBaseline = rightEye.rotation;
                }
                foreach(var behaviour in copy.GetComponentsInChildren<Behaviour>(true))DestroyImmediate(behaviour);
                var copies = new Dictionary<Material, Material>();
                foreach(var renderer in copy.GetComponentsInChildren<Renderer>(true))
                {
                    var mats=renderer.sharedMaterials;
                    for(int i=0;i<mats.Length;i++)if(mats[i])
                    {
                        var original = mats[i];
                        if (!copies.TryGetValue(original, out var materialCopy))
                        {
                            materialCopy = new Material(original){hideFlags=HideFlags.HideAndDontSave};
                            copies.Add(original, materialCopy); ownedMaterials.Add(materialCopy);
                            var materialColors = new Dictionary<string,Color>();
                            if(materialCopy.HasProperty("_Color")) materialColors["_Color"]=materialCopy.GetColor("_Color");
                            if(materialCopy.HasProperty("_ShadeColor")) materialColors["_ShadeColor"]=materialCopy.GetColor("_ShadeColor");
                            colors[materialCopy]=materialColors;
                        }
                        mats[i]=materialCopy;
                    }
                    renderer.sharedMaterials=mats;
                    if(renderer is SkinnedMeshRenderer skin && skin.sharedMesh)
                    { skin.updateWhenOffscreen=true;baseline[skin]=Enumerable.Range(0,skin.sharedMesh.blendShapeCount).Select(skin.GetBlendShapeWeight).ToArray(); }
                }
                copy.SetActive(false);copy.transform.SetParent(null,true);
                preview=new PreviewRenderUtility();preview.AddSingleGO(copy);copy.SetActive(true);
                preview.cameraFieldOfView=30;
                preview.camera.nearClipPlane=.01f;preview.camera.farClipPlane=100;
                NextPreviewLighting.Apply(preview);
            }
            finally{DestroyImmediate(holder);}
        }
        private void OnGUI()
        {
            if(!source || !copy || options==null || preview==null)
            {EditorGUILayout.HelpBox(Localizer.Get("ui.panels.text098"),MessageType.Info);return;}
            EditorGUI.BeginChangeCheck();
            contactSheet=EditorGUILayout.ToggleLeft(Localizer.Get("ui.panels.text099"),contactSheet);
            EditorGUILayout.LabelField(contactSheet ? Localizer.Get("ui.panels.text100") : JapaneseExportSettings.Expression(expression),EditorStyles.boldLabel);
            amount=EditorGUILayout.Slider(Localizer.Get("ui.panels.text101"),amount,0,1);
            distance=EditorGUILayout.Slider(Localizer.Get("ui.panels.text102"),distance,.2f,2f);
            yaw=EditorGUILayout.Slider(Localizer.Get("ui.panels.text103"),yaw,-90,90);
            if (EditorGUI.EndChangeCheck()) Repaint();
            EditorGUILayout.LabelField(Localizer.Get("ui.panels.text104"),EditorStyles.wordWrappedMiniLabel);
            if (contactSheet)
            {
                var names=(options.expressions ?? new List<ExpressionBinding>()).Select(x=>x.preset)
                    .Concat((options.expressionMaterials ?? new List<ExpressionMaterialBinding>()).Select(x=>x.preset))
                    .Distinct().Take(24).ToArray();
                if (names.Length==0) EditorGUILayout.HelpBox(Localizer.Get("ui.panels.text105"),MessageType.Info);
                contactScroll=EditorGUILayout.BeginScrollView(contactScroll);
                for(int i=0;i<names.Length;i+=2)
                {
                    EditorGUILayout.BeginHorizontal();
                    for(int j=i;j<Math.Min(i+2,names.Length);j++)
                    {
                        EditorGUILayout.BeginVertical();
                        EditorGUILayout.LabelField(JapaneseExportSettings.Expression(names[j]));
                        var cell=GUILayoutUtility.GetRect(150,155,GUILayout.ExpandWidth(true));
                        if(Event.current.type==EventType.Repaint)RenderExpression(cell,names[j]);
                        EditorGUILayout.EndVertical();
                    }
                    EditorGUILayout.EndHorizontal();
                }
                EditorGUILayout.EndScrollView();
                return;
            }
            Rect rect=GUILayoutUtility.GetRect(100,100,GUILayout.ExpandWidth(true),GUILayout.ExpandHeight(true));
            if(Event.current.type!=EventType.Repaint)return;
            RenderExpression(rect,expression);
        }
        private void RenderExpression(Rect rect,string selected)
        {
            int width = Mathf.Clamp(Mathf.RoundToInt(rect.width), 32, 1024);
            int height = Mathf.Clamp(Mathf.RoundToInt(rect.height), 32, 1024);
            string renderKey = string.Format(System.Globalization.CultureInfo.InvariantCulture,
                "{0:F3}|{1:F3}|{2:F2}|{3}x{4}|{5}", amount, distance, yaw, width, height, contactSheet ? 1 : 0);
            if (!string.Equals(cachedRenderKey, renderKey, StringComparison.Ordinal))
            {
                ClearCachedFrames();
                cachedRenderKey = renderKey;
            }

            if (cachedFrames.TryGetValue(selected, out var cached) && cached != null && cached.IsCreated() &&
                cached.width == width && cached.height == height)
            {
                GUI.DrawTexture(rect, cached, ScaleMode.StretchToFill, false);
                return;
            }

            foreach(var pair in baseline)
                for(int i=0;i<pair.Value.Length;i++)pair.Key.SetBlendShapeWeight(i,pair.Value[i]);
            foreach(var pair in colors)
                foreach(var color in pair.Value)pair.Key.SetColor(color.Key,color.Value);
            ExpressionGazePose.Restore(leftEye, rightEye, leftEyeBaseline, rightEyeBaseline);
            foreach(var b in options.expressions.Where(e=>e.preset==selected))
            {
                var t=AvatarIds.Resolve(copy.transform,b.rendererId);var r=t?t.GetComponent<SkinnedMeshRenderer>():null;
                if(!r || !r.sharedMesh)continue;
                int index=r.sharedMesh.GetBlendShapeIndex(b.blendShape);
                if(index>=0)r.SetBlendShapeWeight(index,Mathf.Lerp(baseline[r][index],b.weight*100,amount));
            }
            foreach(var b in options.expressionMaterials.Where(e=>e.preset==selected))
            {
                var m=ExpressionMaterialSupport.Resolve(copy,b);
                string property = string.Equals(b.colorType,"shadeColor",StringComparison.Ordinal) ? "_ShadeColor" : "_Color";
                if(m && m.HasProperty(property) && colors.TryGetValue(m,out var materialColors) &&
                   materialColors.TryGetValue(property,out var start))
                    m.SetColor(property,Color.Lerp(start,b.color,amount));
            }
            if (ExpressionGazePose.IsGazePreset(selected) && (leftEye || rightEye))
                ExpressionGazePose.Apply(gazeHead, leftEye, rightEye, selected, Mathf.RoundToInt(amount*100f),
                    leftEyeBaseline, rightEyeBaseline, gazeLimits);
            preview.BeginPreview(rect,GUIStyle.none);
            preview.camera.transform.position=focus+Quaternion.AngleAxis(yaw,Vector3.up)*forward*distance;
            preview.camera.transform.LookAt(focus);
            preview.camera.clearFlags=CameraClearFlags.Color;preview.camera.backgroundColor=new Color(.22f,.22f,.24f);
            preview.Render(true);
            RenderCallCount++;
            var rendered = preview.EndPreview();
            if (rendered != null)
            {
                var rt = new RenderTexture(width, height, 0, RenderTextureFormat.ARGB32)
                {
                    hideFlags = HideFlags.HideAndDontSave
                };
                rt.Create();
                Graphics.Blit(rendered, rt);
                if (cached != null) { cached.Release(); DestroyImmediate(cached); }
                cachedFrames[selected] = rt;
                GUI.DrawTexture(rect, rt, ScaleMode.StretchToFill, false);
            }
        }
        private void ClearCachedFrames()
        {
            foreach (var rt in cachedFrames.Values)
            {
                if (rt != null)
                {
                    rt.Release();
                    DestroyImmediate(rt);
                }
            }
            cachedFrames.Clear();
            cachedRenderKey = null;
        }
        private void OnDisable(){Release();}
        private void Release()
        {
            ClearCachedFrames();
            if(preview!=null){preview.Cleanup();preview=null;copy=null;}
            else if(copy){DestroyImmediate(copy);copy=null;}
            foreach(var m in ownedMaterials)if(m)DestroyImmediate(m);
            ownedMaterials.Clear();baseline.Clear();colors.Clear();
            gazeHead=null;leftEye=rightEye=null;leftEyeBaseline=rightEyeBaseline=Quaternion.identity;
            gazeLimits=LookAtWriter.GazeLimits.Default;
        }
    }
}
