using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using AvatarTransmute.ThirdParty.Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
namespace AvatarTransmute
{
    internal sealed class SupportRequestWindow : EditorWindow
    {
        [Serializable] private sealed class Draft { public string title="",steps="",expected="",actual=""; }
        [SerializeField] private GameObject avatar;
        [SerializeField] private VrmExportOptions export;
        [SerializeField] private OptimizationOptions optimization;
        [SerializeField] private AvatarReport report;
        [SerializeField] private Draft draft=new Draft();
        private bool includeNames;
        private string snapshot,body;
        private Vector2 scroll;
        internal static void Open(GameObject root,VrmExportOptions options,OptimizationOptions optimize,AvatarReport report)
        {
            var window=GetWindow<SupportRequestWindow>(Localizer.Get("ui.panels.text106"));window.avatar=root;
            window.export=options;window.optimization=optimize;window.report=report;window.snapshot=null;window.Show();
        }
        private void OnEnable()
        {
            var text=SessionState.GetString("AvatarTransmute.SupportDraft","");
            if(!string.IsNullOrEmpty(text))try{draft=JsonUtility.FromJson<Draft>(text)??new Draft();}catch{draft=new Draft();}
            minSize=new Vector2(460,500);
        }
        private void OnDisable(){SessionState.SetString("AvatarTransmute.SupportDraft",JsonUtility.ToJson(draft));}
        private void OnGUI()
        {
            scroll=EditorGUILayout.BeginScrollView(scroll);
            EditorGUILayout.HelpBox(Localizer.Get("ui.panels.text107"),MessageType.Info);
            EditorGUI.BeginChangeCheck();
            var selected=(GameObject)EditorGUILayout.ObjectField(Localizer.Get("ui.panels.text108"),avatar,typeof(GameObject),true);
            if(selected!=avatar){avatar=selected;export=null;optimization=null;report=null;}
            if(export==null)EditorGUILayout.HelpBox(Localizer.Get("ui.panels.text109"),MessageType.Info);
            draft.title=EditorGUILayout.TextField(Localizer.Get("ui.panels.text110"),draft.title);
            EditorGUILayout.LabelField(Localizer.Get("ui.panels.text111"));draft.steps=EditorGUILayout.TextArea(draft.steps,GUILayout.MinHeight(55));
            EditorGUILayout.LabelField(Localizer.Get("ui.panels.text112"));draft.expected=EditorGUILayout.TextArea(draft.expected,GUILayout.MinHeight(40));
            EditorGUILayout.LabelField(Localizer.Get("ui.panels.text113"));draft.actual=EditorGUILayout.TextArea(draft.actual,GUILayout.MinHeight(55));
            includeNames=EditorGUILayout.ToggleLeft(Localizer.Get("ui.panels.text114"),includeNames);
            if(EditorGUI.EndChangeCheck()){snapshot=null;body=null;}
            EditorGUILayout.HelpBox(Localizer.Get("ui.panels.text115"),MessageType.Info);
            if(GUILayout.Button(Localizer.Get("ui.panels.text116")))Run(Build);
            if(snapshot!=null)
            {
                EditorGUILayout.LabelField(Localizer.Format("ui.panels.format007", Encoding.UTF8.GetByteCount(snapshot)));
                EditorGUILayout.TextArea(snapshot.Length>60000?snapshot.Substring(0,60000)+Localizer.Get("ui.panels.text117"):snapshot,GUILayout.Height(180));
                if(GUILayout.Button(Localizer.Get("ui.panels.text118")))Run(()=>Save(false));
                if(GUILayout.Button(Localizer.Get("ui.panels.text119")))Run(()=>Save(true));
                if(GUILayout.Button(Localizer.Get("ui.panels.text120")))EditorGUIUtility.systemCopyBuffer=body;
            }
            if(GUILayout.Button(Localizer.Get("ui.panels.text121")))Application.OpenURL("https://github.com/shikielectronics/AvatarTransmute/issues/new");
            EditorGUILayout.LabelField(Localizer.Get("ui.panels.text122"),EditorStyles.wordWrappedLabel);
            EditorGUILayout.EndScrollView();
        }
        private void Build()
        {
            var data=SupportDiagnostics.Build(avatar,export,optimization,report,includeNames);
            string id=Guid.NewGuid().ToString("N");data["requestId"]=id;
            data["request"]=new JObject{["title"]=draft.title,["steps"]=draft.steps,["expected"]=draft.expected,["actual"]=draft.actual};
            snapshot=data.ToString(AvatarTransmute.ThirdParty.Newtonsoft.Json.Formatting.Indented);
            body=Localizer.Format("ui.panels.format008", draft.title, id, SupportDiagnostics.Version, Application.unityVersion, draft.steps, draft.expected, draft.actual);
        }
        private void Save(bool zip)
        {
            if(snapshot==null)throw new InvalidOperationException(Localizer.Get("ui.panels.text123"));
            string path=EditorUtility.SaveFilePanel(Localizer.Get("ui.panels.text124"),"","AvatarTransmuteSupport_"+DateTime.Now.ToString("yyyyMMdd_HHmmss"),zip?"zip":"json");
            if(string.IsNullOrEmpty(path))return;
            // SaveFilePanel already confirms overwrite at the OS level; CreateNew would then throw an
            // IOException and the user could never overwrite an existing report (audit A3-04).
            using(var file=new FileStream(path,FileMode.Create,FileAccess.Write))
            {
                if(zip)
                {
                    using(var archive=new ZipArchive(file,ZipArchiveMode.Create))
                    {
                        Write(archive,"diagnostics.json",snapshot);Write(archive,"issue.md",body);
                    }
                }
                else {var bytes=new UTF8Encoding(false).GetBytes(snapshot);file.Write(bytes,0,bytes.Length);}
            }
            EditorUtility.RevealInFinder(path);
        }
        private static void Write(ZipArchive archive,string name,string text)
        {using(var writer=new StreamWriter(archive.CreateEntry(name).Open(),new UTF8Encoding(false)))writer.Write(text);}
        private static void Run(Action action)
        {try{action();}catch(Exception e){SupportDiagnostics.Failure(e,"support/report");EditorUtility.DisplayDialog(Localizer.Get("ui.panels.text125"),e.Message,"OK");}}
    }
}
