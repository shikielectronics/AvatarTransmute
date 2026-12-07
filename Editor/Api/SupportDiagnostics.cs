using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using AvatarTransmute.ThirdParty.Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace AvatarTransmute
{
    // No geometry, images, animation curves, credentials or whole Editor.log are collected.
    [InitializeOnLoad]
    internal static class SupportDiagnostics
    {
        internal const string Version = AvatarTransmuteApi.PackageVersion;
        private static readonly object Gate = new object();
        private static readonly Queue<JObject> Events = new Queue<JObject>();
        private static JObject output;
        private static JObject outputSettings;
        private static string outputUtc;
        private static int outputRoot;
        private static string operationId = Guid.NewGuid().ToString("N"), stage = "未実行";
        static SupportDiagnostics()
        {
            Application.logMessageReceivedThreaded += (message, stack, type) =>
            {
                if (type != LogType.Error && type != LogType.Exception && type != LogType.Assert) return;
                if (!(message ?? "").Contains("AvatarTransmute") && !(stack ?? "").Contains("AvatarTransmute") &&
                    !(message ?? "").Contains("com.zukki.avatartransmute")) return;
                Record(type.ToString(), message, stack);
            };
        }
        private static string Short(string value, int max = 12000) => value == null ? "" : value.Length > max ? value.Substring(0,max)+" [truncated]" : value;
        private static void Record(string type, string message, string stack)
        {
            lock (Gate)
            {
                Events.Enqueue(new JObject { ["utc"] = DateTime.UtcNow.ToString("o"), ["operationId"]=operationId, ["stage"] = stage,
                    ["type"] = type, ["message"] = Short(message), ["stack"] = Short(stack) });
                while (Events.Count > 80) Events.Dequeue();
            }
        }
        internal static void Failure(Exception e, string at) { SetStage(at); Record(e.GetType().FullName,e.Message,e.ToString()); }
        internal static Action<string> Progress;
        private static readonly System.Diagnostics.Stopwatch StageClock = System.Diagnostics.Stopwatch.StartNew();
        internal static void SetStage(string value) => SetStage(value, Progress);
        internal static void SetStage(string value, Action<string> progress)
        {
            string message;
            lock (Gate)
            {
                string next = value ?? "";
                message = "[AvatarTransmute " + Version + "] " + DateTime.UtcNow.ToString("o") +
                    " END " + stage + " (" + StageClock.Elapsed.TotalSeconds.ToString("F2", System.Globalization.CultureInfo.InvariantCulture) +
                    "s); BEGIN " + next;
                stage = next;
                StageClock.Restart();
            }
            // Written before expensive work, so the last BEGIN identifies an unfinished stage.
            UnityEngine.Debug.LogFormat(LogType.Log, LogOption.NoStacktrace, null, "{0}", message);
            progress?.Invoke(value ?? "");
        }
        internal static void Begin(GameObject root)
        {
            Begin(root, null);
        }
        internal static void Begin(GameObject root, ExportProgressContext progress)
        {
            output = null; outputSettings=null; outputUtc=null; outputRoot = root ? root.GetInstanceID() : 0;
            operationId = Guid.NewGuid().ToString("N");
            if (progress != null) progress.SetStage("export/validate");
            else SetStage("export/validate");
        }
        internal static void CaptureOutput(GameObject root, JObject gltf, VrmExportOptions options)
        {
            CaptureOutput(root, gltf, options, null);
        }
        internal static void CaptureOutput(GameObject root, JObject gltf, VrmExportOptions options,
            ExportProgressContext progress)
        {
            try
            {
                outputRoot=root.GetInstanceID(); output=SupportReportData.OutputStructure(gltf);
                outputSettings=JObject.Parse(JsonUtility.ToJson(options)); outputUtc=DateTime.UtcNow.ToString("o");
            }
            catch(Exception e)
            {
                output=null;outputSettings=null;outputUtc=null;
                Record("DiagnosticCollectionFailure",e.Message,e.StackTrace);
            }
            if (progress != null) progress.SetStage("export/verify");
            else SetStage("export/verify");
        }
        internal static void Attach(GameObject root,VrmExportOptions options,AvatarReport report)
        {
            try { report.diagnosticsJson=Build(root,options,null,report,false,false).ToString(AvatarTransmute.ThirdParty.Newtonsoft.Json.Formatting.None); }
            catch(Exception e) { report.Add(Severity.Warning,"SUPPORT_SNAPSHOT_FAILED","",e.GetType().Name+": 診断情報の一部を取得できませんでした。"); }
        }
        private static (string name, string version)[] cachedPackages;
        private static JArray RegisteredPackagesJson()
        {
            if (cachedPackages == null)
            {
                var pkgs = UnityEditor.PackageManager.PackageInfo.GetAllRegisteredPackages();
                cachedPackages = new (string, string)[pkgs.Length];
                for (int i = 0; i < pkgs.Length; i++) cachedPackages[i] = (pkgs[i].name, pkgs[i].version);
            }
            var arr = new JArray();
            for (int i = 0; i < cachedPackages.Length; i++)
                arr.Add(new JObject { ["name"] = cachedPackages[i].name, ["version"] = cachedPackages[i].version });
            return arr;
        }
        internal static JObject Build(GameObject root,VrmExportOptions options,OptimizationOptions optimization,AvatarReport report,bool includeNames,bool includeSkinBindings = true)
        {
            var result=new JObject { ["schemaVersion"]=1,["toolVersion"]=Version,["apiVersion"]=AvatarTransmuteApi.ApiVersion,
                ["utc"]=DateTime.UtcNow.ToString("o"),["operationId"]=operationId,["stage"]=stage,
                ["containsMeshOrTexturePayload"]=false,["namesIncluded"]=includeNames,
                ["limitations"]="頂点・画像・クリップ本体を含みません。形状依存の再現には追加情報が必要な場合があります。例外履歴は現在のUnityセッションの直近80件です。" };
            var aliases=new Dictionary<string,string>(StringComparer.Ordinal);
            var errors=new JArray();result["collectionWarnings"]=errors;
            string Alias(string name,string category)
            {
                if(string.IsNullOrEmpty(name))return "";
                if(!aliases.TryGetValue(name,out var value)){value=category+"_"+aliases.Count;aliases[name]=value;}
                return includeNames?name:value;
            }
            void Part(string name,Func<JToken> read)
            { try{result[name]=read();}catch(Exception e){errors.Add(name+": "+e.GetType().Name+" "+e.Message);} }
            if(includeSkinBindings)
            {
                string skinJson = report != null ? report.skinBindingsJson : null;
                if (string.IsNullOrEmpty(skinJson) && root)
                {
                    var captureReport = new AvatarReport();
                    SkinBindingDiagnostics.Capture(root, captureReport);
                    skinJson = captureReport.skinBindingsJson;
                }
                if (!string.IsNullOrEmpty(skinJson))
                {
                    Part("skinBindings",()=>JObject.Parse(skinJson));
                    result["skinBindingNamesIncluded"] = includeNames;
                }
            }
            Part("environment",()=>new JObject { ["unity"]=Application.unityVersion,["os"]=SystemInfo.operatingSystem,
                ["graphicsAPI"]=SystemInfo.graphicsDeviceType.ToString(),["gpu"]=SystemInfo.graphicsDeviceName,
                ["graphicsMemoryMB"]=SystemInfo.graphicsMemorySize,["memoryMB"]=SystemInfo.systemMemorySize,
                ["colorSpace"]=QualitySettings.activeColorSpace.ToString(),["buildTarget"]=EditorUserBuildSettings.activeBuildTarget.ToString(),
                ["packages"]=RegisteredPackagesJson() });
            if(options!=null)
            {
                Part("exportSettings",()=>JObject.Parse(JsonUtility.ToJson(options)));
                Part("expressionAssignmentSummary",()=>new JArray(VrmExporter.Presets
                    .Concat(options.expressionSettings.Select(e=>e.name)).Distinct().Select(p=>new JObject {
                        ["preset"]=p,
                        ["blendShapeBindings"]=options.expressions.Count(e=>e.preset==p),
                        ["positiveBlendShapeBindings"]=options.expressions.Count(e=>e.preset==p && e.weight>0),
                        ["materialBindings"]=options.expressionMaterials.Count(e=>e.preset==p)
                    })));
            }
            if(optimization!=null)Part("optimizationSettings",()=>JObject.Parse(JsonUtility.ToJson(optimization)));
            if(report!=null)Part("findings",()=>new JArray(report.findings.Select(f=>new JObject{["severity"]=f.severity.ToString(),["code"]=f.code,["path"]=f.path,["message"]=f.message})));
            if(report!=null)result["summary"]=new JObject{["triangles"]=report.triangles,["vertices"]=report.vertices,
                ["renderers"]=report.renderers,["materials"]=report.materials,["materialSlots"]=report.materialSlots,
                ["bones"]=report.bones,["physBones"]=report.physBones,["colliders"]=report.colliders,["textureBytesEstimate"]=report.textureBytesEstimate};
            if(root)
            {
                var all=root.GetComponentsInChildren<Transform>(true);
                var ids=all.Select((t,i)=>new{t,i}).ToDictionary(x=>x.t,x=>x.i);
                int Id(Transform t)=>t && ids.TryGetValue(t,out int id)?id:-1;
                foreach(var t in all)Alias(t.name,"node");
                Part("hierarchy",()=>new JArray(all.Take(10000).Select(t=>new JObject{["id"]=Id(t),["pathId"]=AvatarIds.Of(root.transform,t),["parent"]=Id(t.parent),["name"]=Alias(t.name,"node"),
                    ["activeSelf"]=t.gameObject.activeSelf,["activeInHierarchy"]=t.gameObject.activeInHierarchy,
                    ["position"]=Vec(t.localPosition),["rotation"]=new JArray(t.localRotation.x,t.localRotation.y,t.localRotation.z,t.localRotation.w),
                    ["scale"]=Vec(t.localScale),["worldScale"]=Vec(t.lossyScale),
                    ["components"]=new JArray(t.GetComponents<Component>().Select(c=>c?c.GetType().FullName:"MissingScript"))})));
                if(all.Length>10000)errors.Add("hierarchy truncated at 10000 nodes");
                Part("humanoid",()=>{
                    var a=root.GetComponent<Animator>(); var map=new JObject();
                    if(a && a.avatar && a.isHuman)foreach(HumanBodyBones b in Enum.GetValues(typeof(HumanBodyBones)))
                        if(b!=HumanBodyBones.LastBone)map[b.ToString()]=Id(a.GetBoneTransform(b));
                    return map;
                });
                var skins=new JArray();result["renderers"]=skins;
                foreach(var r in root.GetComponentsInChildren<Renderer>(true))try
                {
                    var mesh=AvatarAnalyzer.MeshOf(r);var item=new JObject{["node"]=Id(r.transform),["componentIndex"]=Array.IndexOf(r.GetComponents<Component>(),r),["enabled"]=r.enabled,["type"]=r.GetType().Name};skins.Add(item);
                    if(mesh)
                    {
                        item["vertices"]=mesh.vertexCount;item["subMeshes"]=mesh.subMeshCount;item["readable"]=mesh.isReadable;
                        item["indexCounts"]=new JArray(Enumerable.Range(0,mesh.subMeshCount).Select(i=>(long)mesh.GetIndexCount(i)));
                        item["blendShapes"]=new JArray(Enumerable.Range(0,mesh.blendShapeCount).Select(i=>new JObject{["index"]=i,["name"]=Alias(mesh.GetBlendShapeName(i),"shape"),["frames"]=mesh.GetBlendShapeFrameCount(i)}));
                        if(mesh.isReadable)
                        {
                            var poses=mesh.bindposes;
                            item["bindPoseDeterminants"]=new JArray(poses.Select(m=>(double)m.determinant));
                            item["bindPoseMatricesColumnMajor"]=new JArray(poses.Select(m=>new JArray(Enumerable.Range(0,16).Select(i=>(double)m[i]))));
                        }
                    }
                    if(r is SkinnedMeshRenderer s)
                    {
                        item["rootBone"]=Id(s.rootBone);item["bones"]=new JArray(s.bones.Select(Id));
                        if(mesh)item["currentWeights"]=new JArray(Enumerable.Range(0,mesh.blendShapeCount).Select(s.GetBlendShapeWeight));
                    }
                    item["materials"]=new JArray(r.sharedMaterials.Select(m=>{
                        if(!m)return JValue.CreateNull();Alias(m.name,"material");
                        var v=new JObject{["name"]=Alias(m.name,"material"),["instanceID"]=m.GetInstanceID(),["shader"]=m.shader?m.shader.name:"missing",["queue"]=m.renderQueue};
                        foreach(string key in new[]{"_Cull","_Cutoff","_ZWrite","_TransparentMode","_UseShadow","_ShadowBorder","_ShadowBlur","_UseEmission","_UseEmission2nd","_UseMain2ndTex","_UseMain3rdTex","_Main2ndTexBlendMode","_Main3rdTexBlendMode","_AlphaMaskMode"})if(m.HasProperty(key))v[key]=m.GetFloat(key);
                        foreach(string key in new[]{"_Color","_Color2nd","_Color3rd","_ShadowColor","_EmissionColor","_Emission2ndColor"})if(m.HasProperty(key)){var c=m.GetColor(key);v[key]=new JArray(c.r,c.g,c.b,c.a);}
                        var textures=new JObject();foreach(string key in m.GetTexturePropertyNames()){var tex=m.GetTexture(key);if(tex){Alias(tex.name,"texture");textures[key]=new JObject{["width"]=tex.width,["height"]=tex.height,["type"]=tex.GetType().Name};}}v["textures"]=textures;
                        return (JToken)v;
                    }));
                }catch(Exception e){errors.Add("renderer "+Id(r.transform)+": "+e.GetType().Name);}
                var physics=new JArray();result["physicsComponents"]=physics;
                foreach(var c in root.GetComponentsInChildren<Component>(true).Where(c=>c && (c.GetType().Name.Contains("PhysBone")||c.GetType().Name.Contains("SpringBone")||c.GetType().Name.Contains("Collider")||c.GetType().Name.Contains("Constraint"))))try
                {
                    var v=new JObject{["node"]=Id(c.transform),["componentIndex"]=Array.IndexOf(c.GetComponents<Component>(),c),["type"]=c.GetType().FullName};var fields=new JObject();v["fields"]=fields;physics.Add(v);
                    var iterator=new SerializedObject(c).GetIterator();int count=0;
                    while(iterator.Next(true))
                    {
                        if(++count>512){v["truncated"]=true;break;}
                        switch(iterator.propertyType)
                        {
                            case SerializedPropertyType.Float:fields[iterator.propertyPath]=iterator.floatValue;break;
                            case SerializedPropertyType.Integer:case SerializedPropertyType.Enum:fields[iterator.propertyPath]=iterator.intValue;break;
                            case SerializedPropertyType.Boolean:fields[iterator.propertyPath]=iterator.boolValue;break;
                            case SerializedPropertyType.Vector3:fields[iterator.propertyPath]=Vec(iterator.vector3Value);break;
                            case SerializedPropertyType.AnimationCurve:
                                var curve=iterator.animationCurveValue;
                                if(curve!=null)fields[iterator.propertyPath]=new JObject{["keyCount"]=curve.length,["samples"]=new JArray(curve.Evaluate(0),curve.Evaluate(.25f),curve.Evaluate(.5f),curve.Evaluate(.75f),curve.Evaluate(1))};break;
                            case SerializedPropertyType.ObjectReference:
                                var value=iterator.objectReferenceValue;
                                var transform=value is Component co?co.transform:value is GameObject go?go.transform:null;
                                fields[iterator.propertyPath]=new JObject{["node"]=Id(transform),["componentIndex"]=value is Component component?Array.IndexOf(component.GetComponents<Component>(),component):-1,["type"]=value?value.GetType().FullName:"null"};break;
                        }
                    }
                }catch(Exception e){errors.Add("component "+c.GetType().Name+": "+e.GetType().Name);}
            }
            if(root && output!=null && outputRoot==root.GetInstanceID())
            {
                result["lastGeneratedStructure"]=output.DeepClone();
                result["lastGeneratedUtc"]=outputUtc;
                result["lastGeneratedExportSettings"]=outputSettings?.DeepClone();
                foreach(var name in ((JObject)result["lastGeneratedStructure"]).Descendants().OfType<JProperty>().Where(p=>p.Name=="name"))
                    Alias((string)name.Value,"output");
            }
            lock(Gate)result["recentToolErrors"]=new JArray(Events.Select(e=>e.DeepClone()));
            // Sanitize every string, including exception stack paths, before display and disk write.
            var aliasTrie = !includeNames ? AliasTrie.Build(aliases) : null;
            SanitizeToken(result, includeNames, aliases, aliasTrie);
            return result;
        }
        private static void SanitizeToken(JToken token, bool includeNames, Dictionary<string, string> aliases, AliasTrie aliasTrie)
        {
            if (token is JObject obj)
            {
                foreach (var prop in obj.Properties())
                {
                    if (OmittedProperties.Contains(prop.Name))
                    {
                        prop.Value = "[omitted]";
                        continue;
                    }
                    var child = prop.Value;
                    if (child is JValue jv)
                    {
                        if (jv.Type == JTokenType.String)
                            SanitizeStringValue(jv, prop.Name, includeNames, aliases, aliasTrie);
                    }
                    else if (child is JArray arr)
                    {
                        if (arr.Count > 0 && (arr[0].Type == JTokenType.Float || arr[0].Type == JTokenType.Integer))
                            continue;
                        SanitizeToken(arr, includeNames, aliases, aliasTrie);
                    }
                    else if (child is JObject)
                    {
                        SanitizeToken(child, includeNames, aliases, aliasTrie);
                    }
                }
            }
            else if (token is JArray arr)
            {
                for (int i = 0; i < arr.Count; i++)
                {
                    var item = arr[i];
                    if (item is JValue jv)
                    {
                        if (jv.Type == JTokenType.String)
                            SanitizeStringValue(jv, null, includeNames, aliases, aliasTrie);
                    }
                    else if (item is JArray nested)
                    {
                        if (nested.Count > 0 && (nested[0].Type == JTokenType.Float || nested[0].Type == JTokenType.Integer))
                            continue;
                        SanitizeToken(nested, includeNames, aliases, aliasTrie);
                    }
                    else if (item is JObject)
                    {
                        SanitizeToken(item, includeNames, aliases, aliasTrie);
                    }
                }
            }
        }
        private static void SanitizeStringValue(JValue value, string propertyName, bool includeNames, Dictionary<string, string> aliases, AliasTrie aliasTrie)
        {
            string text = (string)value;
            if ((propertyName == "preset" || propertyName == "presetName") &&
                (VrmExporter.Presets.Contains(text) || StandardPresetAliases.Contains(text))) return;
            string updated = SupportReportData.RedactPaths(text);
            if (!includeNames)
            {
                if (aliases.TryGetValue(updated, out var alias)) updated = alias;
                else if (aliasTrie != null) updated = aliasTrie.Replace(updated);
            }
            if (!ReferenceEquals(updated, text)) value.Value = updated;
        }
        private static readonly HashSet<string> OmittedProperties = new HashSet<string>(StringComparer.Ordinal)
        {
            "author","title","copyrightInformation","otherLicenseUrl","filePath","prefabPath","reportPath","outputDirectory"
        };
        private static readonly HashSet<string> StandardPresetAliases = new HashSet<string>(StringComparer.Ordinal)
        {
            "a","i","u","e","o","joy","sorrow","fun","unknown","blink_l","blink_r"
        };
        private sealed class AliasTrie
        {
            private sealed class Node
            {
                internal Dictionary<char, Node> children;
                internal string replacement;
            }
            private readonly Dictionary<char, Node> root = new Dictionary<char, Node>();
            internal static AliasTrie Build(Dictionary<string, string> aliases)
            {
                AliasTrie trie = null;
                foreach (var kv in aliases)
                {
                    if (kv.Key == null || kv.Key.Length < 3) continue;
                    trie ??= new AliasTrie();
                    trie.Insert(kv.Key, kv.Value);
                }
                return trie;
            }
            private void Insert(string key, string replacement)
            {
                if (!root.TryGetValue(key[0], out var node))
                    root[key[0]] = node = new Node();
                for (int i = 1; i < key.Length; i++)
                {
                    char c = key[i];
                    node.children ??= new Dictionary<char, Node>();
                    if (!node.children.TryGetValue(c, out var next))
                        node.children[c] = next = new Node();
                    node = next;
                }
                node.replacement = replacement;
            }
            internal string Replace(string text)
            {
                if (string.IsNullOrEmpty(text) || text.Length < 3) return text;
                System.Text.StringBuilder sb = null;
                int lastEmit = 0;
                int len = text.Length;
                for (int i = 0; i < len; )
                {
                    if (root.TryGetValue(text[i], out var node))
                    {
                        int bestLen = 0;
                        string bestRep = null;
                        int j = i + 1;
                        while (j < len && node.children != null && node.children.TryGetValue(text[j], out var next))
                        {
                            node = next;
                            j++;
                            if (node.replacement != null)
                            {
                                bestLen = j - i;
                                bestRep = node.replacement;
                            }
                        }
                        if (bestLen > 0)
                        {
                            sb ??= new System.Text.StringBuilder(len);
                            if (i > lastEmit) sb.Append(text, lastEmit, i - lastEmit);
                            sb.Append(bestRep);
                            i += bestLen;
                            lastEmit = i;
                            continue;
                        }
                    }
                    i++;
                }
                if (sb == null) return text;
                if (lastEmit < len) sb.Append(text, lastEmit, len - lastEmit);
                return sb.ToString();
            }
        }
        private static JArray Vec(Vector3 v)=>new JArray(v.x,v.y,v.z);
    }

    // Per-call progress used by the Next window. The static observer remains available for
    // existing harness/legacy consumers, while cancellation state belongs to one export.
    internal sealed class ExportProgressContext
    {
        private readonly Func<string, bool, bool> report;
        private readonly CancellationTokenSource cancellation = new CancellationTokenSource();
        private bool cancellationRequested;
        private bool cancellable = true;
        private bool observerFailed;

        internal ExportProgressContext(Func<string, bool, bool> report) => this.report = report;

        internal CancellationToken CancellationToken => cancellation.Token;

        internal void Cancel()
        {
            cancellationRequested = true;
            if (!cancellation.IsCancellationRequested) cancellation.Cancel();
        }

        internal void SetStage(string stage)
        {
            if (report == null)
            {
                SupportDiagnostics.SetStage(stage);
                if (stage == "export/write") cancellable = false;
                return;
            }

            SupportDiagnostics.SetStage(stage, _ =>
            {
                if (cancellable)
                {
                    if (TryReport(stage, true)) Cancel();
                }
                else TryReport(stage, false);
            });

            if (cancellable && cancellationRequested)
                throw new OperationCanceledException("VRM出力を保存前にキャンセルしました。");

            // This is emitted after the existence checks and directly before CreateNew.
            // Once it returns, writes and post-write checks are deliberately non-cancellable.
            if (stage == "export/write" && cancellable)
            {
                cancellable = false;
                TryReport(stage, false);
            }
        }

        private bool TryReport(string stage, bool canCancel)
        {
            if (observerFailed || report == null) return false;
            try { return report(stage, canCancel); }
            catch (Exception exception)
            {
                // UI progress is advisory. A reporter failure must not turn a committed file
                // into an apparent failed export or interrupt cleanup before the write boundary.
                observerFailed = true;
                cancellable = false;
                UnityEngine.Debug.LogException(exception);
                return false;
            }
        }

        internal static void SetStage(ExportProgressContext context, string stage)
        {
            if (context != null) context.SetStage(stage);
            else SupportDiagnostics.SetStage(stage);
        }
    }
}
