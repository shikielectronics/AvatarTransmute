using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using AvatarTransmute.ThirdParty.Newtonsoft.Json.Linq;
using UnityEngine;

namespace AvatarTransmute
{
    /// <summary>Inspect the written bytes, then ask a UniVRM runtime loader to import those bytes from memory.</summary>
    internal static class VrmRoundTripInspector
    {
        private const uint GlbMagic = 0x46546c67, JsonChunk = 0x4e4f534a;

        internal sealed class Data
        {
            internal readonly byte[] Bytes;
            internal readonly JObject Json;

            internal Data(byte[] bytes, JObject json)
            {
                Bytes = bytes;
                Json = json;
            }
        }

        internal sealed class PendingRuntimeLoad
        {
            internal readonly Task Task;
            internal readonly PropertyInfo ResultProperty;

            internal PendingRuntimeLoad(Task task, PropertyInfo resultProperty)
            {
                Task = task;
                ResultProperty = resultProperty;
            }
        }

        internal static JObject ReadJson(string file)
        {
            return ReadJson(File.ReadAllBytes(file));
        }

        internal static JObject ReadJson(byte[] bytes)
        {
            if (bytes == null) throw new ArgumentNullException(nameof(bytes));
            using (var stream = new MemoryStream(bytes, false))
            using (var reader = new BinaryReader(stream))
            {
                if (reader.ReadUInt32() != GlbMagic || reader.ReadUInt32() != 2)
                    throw new InvalidDataException("VRMのglTF 2.0ヘッダーが不正です。");
                uint length = reader.ReadUInt32();
                if (length != bytes.Length || length < 20)
                    throw new InvalidDataException("VRMファイル長がヘッダーと一致しません。");
                uint jsonSize = reader.ReadUInt32();
                if (reader.ReadUInt32() != JsonChunk || jsonSize > length - 20)
                    throw new InvalidDataException("VRMのJSONチャンクが不正です。");
                return JObject.Parse(System.Text.Encoding.UTF8.GetString(reader.ReadBytes(checked((int)jsonSize))).TrimEnd('\0', ' '));
            }
        }

        internal static Data ReadFile(string file)
        {
            var bytes = File.ReadAllBytes(file);
            return new Data(bytes, ReadJson(bytes));
        }

        internal static void AddInvalidGlb(AvatarReport report, string path, Exception exception)
        {
            report.Add(Severity.Error, "ROUNDTRIP_GLB_INVALID", path, exception.Message);
        }

        private static Type FindType(string fullName, string assemblyName = null)
        {
            var loaded = AppDomain.CurrentDomain.GetAssemblies()
                .Select(assembly => assembly.GetType(fullName, false)).FirstOrDefault(type => type != null);
            return loaded ?? (assemblyName == null ? null : Type.GetType(fullName + ", " + assemblyName, false));
        }

        private static MethodInfo FindByteLoader(string fullName, string assemblyName = null)
        {
            var type = FindType(fullName, assemblyName);
            if (type == null) return null;
            return type.GetMethods(BindingFlags.Public | BindingFlags.Static)
                .Where(method => method.Name == "LoadBytesAsync" && typeof(Task).IsAssignableFrom(method.ReturnType))
                .FirstOrDefault(method =>
                {
                    var parameters = method.GetParameters();
                    return parameters.Length >= 2 && parameters[0].ParameterType == typeof(string) &&
                        parameters[1].ParameterType == typeof(byte[]) && parameters.Skip(2).All(p => p.IsOptional || p.HasDefaultValue);
                });
        }

        // UniVRM 0.128.1 exposes the VRM 0.x loader and UniGLTF exposes the in-memory GLB loader.
        // Keep these optional package APIs behind reflection so the editor assembly has no hard dependency.
        internal static MethodInfo ResolveRuntimeLoader(VrmSpecVersion version, out bool vrmAware)
        {
            if (version == VrmSpecVersion.Vrm0)
            {
                var vrm0 = FindByteLoader("VRM.VrmUtility", "VRM");
                if (vrm0 != null) { vrmAware = true; return vrm0; }
            }
            else
            {
                foreach (var candidate in new[] { "UniVRM10.Vrm10", "UniVRM10.Vrm10Utility", "UniVRM10.Vrm10Importer" })
                {
                    var vrm1 = FindByteLoader(candidate, "UniVRM10");
                    if (vrm1 != null) { vrmAware = true; return vrm1; }
                }
            }
            vrmAware = false;
            return FindByteLoader("UniGLTF.GltfUtility", "UniGLTF");
        }

        private static Task InvokeRuntimeLoader(MethodInfo loader, string path, byte[] bytes, out PropertyInfo resultProperty)
        {
            var parameters = loader.GetParameters();
            var arguments = new object[parameters.Length];
            arguments[0] = path;
            arguments[1] = bytes;
            for (int i = 2; i < parameters.Length; i++)
            {
                var parameter = parameters[i];
                arguments[i] = parameter.HasDefaultValue && parameter.DefaultValue != DBNull.Value &&
                    parameter.DefaultValue != Missing.Value
                    ? parameter.DefaultValue
                    : parameter.ParameterType.IsValueType ? Activator.CreateInstance(parameter.ParameterType) : null;
            }
            var task = loader.Invoke(null, arguments) as Task;
            if (task == null) throw new InvalidOperationException("UniVRM Runtime loader が Task を返しませんでした。");
            resultProperty = task.GetType().GetProperty("Result");
            return task;
        }

        private static object LoadRuntimeInstance(MethodInfo loader, string path, byte[] bytes)
        {
            var task = InvokeRuntimeLoader(loader, path, bytes, out var resultProperty);
            task.GetAwaiter().GetResult();
            return resultProperty?.GetValue(task, null);
        }

        internal static PendingRuntimeLoad BeginRuntimeLoad(MethodInfo loader, string path, byte[] bytes)
        {
            var task = InvokeRuntimeLoader(loader, path, bytes, out var resultProperty);
            return new PendingRuntimeLoad(task, resultProperty);
        }

        internal static object CompleteRuntimeLoad(PendingRuntimeLoad pending)
        {
            if (pending == null) throw new ArgumentNullException(nameof(pending));
            if (!pending.Task.IsCompleted)
                throw new InvalidOperationException("UniVRM Runtime loader の Task がまだ完了していません。");
            pending.Task.GetAwaiter().GetResult();
            return pending.ResultProperty?.GetValue(pending.Task, null);
        }

        private static GameObject RuntimeRoot(object instance)
        {
            if (instance == null) return null;
            var type = instance.GetType();
            return (type.GetProperty("Root", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                ?.GetValue(instance, null) ?? type.GetField("Root", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                ?.GetValue(instance)) as GameObject;
        }

        internal sealed class Inspection
        {
            private readonly GameObject source;
            private readonly VrmExportOptions options;
            private readonly ExportResult result;
            private readonly byte[] bytes;
            private readonly JObject json;
            private Dictionary<string, int> extendedColliders;
            private MethodInfo runtimeLoader;
            private bool vrmAware;
            private object instance;
            private GameObject model;
            private int importedSkinCount;
            private bool released;

            internal Inspection(GameObject source, VrmExportOptions options, ExportResult result,
                byte[] bytes, JObject json)
            {
                this.source = source;
                this.options = options;
                this.result = result;
                this.bytes = bytes;
                this.json = json;
                extendedColliders = new Dictionary<string, int>();
            }

            private AvatarReport Report => result.report;

            internal void AppendStaticFindings()
            {
                var report = Report;
                var vrm = options.vrmVersion == VrmSpecVersion.Vrm0 ? json["extensions"]?["VRM"] : json["extensions"]?["VRMC_vrm"];
                if (vrm == null)
                    report.Add(Severity.Error, "ROUNDTRIP_EXTENSION_MISSING", "", "選択したVRM形式の拡張データが出力ファイルにありません。");
                var nodes = json["nodes"] as JArray;
                var skins = json["skins"] as JArray;
                var meshes = json["meshes"] as JArray;
                var materials = json["materials"] as JArray;
                report.Add(Severity.Info, "ROUNDTRIP_STRUCTURE", "",
                    $"出力ファイルを読み戻しました。nodes={nodes?.Count ?? 0}, skins={skins?.Count ?? 0}, meshes={meshes?.Count ?? 0}, materials={materials?.Count ?? 0}。" );
                if (source && nodes != null)
                {
                    int sourceNodeCount = source.GetComponentsInChildren<Transform>(true).Length;
                    if (sourceNodeCount > nodes.Count)
                        report.Add(Severity.Info, "ROUNDTRIP_NODE_REDUCTION", "",
                            $"元Hierarchy {sourceNodeCount} → 出力node {nodes.Count}。削減されたノードに付くスキン・揺れ参照を下の検査で確認してください。");
                }
                if (skins != null)
                    foreach (var skin in skins.OfType<JObject>())
                        foreach (var id in skin["joints"]?.Values<int>() ?? Enumerable.Empty<int>())
                            if (nodes == null || id < 0 || id >= nodes.Count)
                                report.Add(Severity.Error, "ROUNDTRIP_SKIN_JOINT", "", "出力Skinが存在しないnodeを参照しています: " + id);
                if (materials != null)
                    for (int i = 0; i < materials.Count; i++)
                    {
                        var m = materials[i];
                        var legacyMaterials = json["extensions"]?["VRM"]?["materialProperties"] as JArray;
                        var legacyMaterial = legacyMaterials != null && i < legacyMaterials.Count ? legacyMaterials[i] : null;
                        bool isMToon = m["extensions"]?["VRMC_materials_mtoon"] != null ||
                            options.vrmVersion == VrmSpecVersion.Vrm0 &&
                            (string)legacyMaterial?["shader"] == "VRM/MToon";
                        report.Add(Severity.Info, "ROUNDTRIP_MATERIAL", i.ToString(),
                            $"{m["name"]} / alpha={m["alphaMode"] ?? "OPAQUE"} / MToon={isMToon}");
                    }
                if (source && materials != null)
                {
                    var materialIndices = Enumerable.Range(0, materials.Count)
                        .ToLookup(i => (string)materials[i]?["name"]);
                    foreach (var m in source.GetComponentsInChildren<Renderer>(true).SelectMany(r => r.sharedMaterials)
                        .Where(m => m).Distinct())
                    {
                        string name = m.name;
                        var matches = materialIndices[name];
                        report.Add(Severity.Info, "ROUNDTRIP_SOURCE_MATERIAL", name,
                            $"元Shader={m.shader?.name} → 出力Material index={(matches.Any() ? string.Join(",", matches) : "名称変更・統合/アトラスの可能性あり")}。");
                    }
                }
                JToken expression = options.vrmVersion == VrmSpecVersion.Vrm0
                    ? (JToken)(vrm?["blendShapeMaster"]?["blendShapeGroups"] as JArray)
                    : vrm?["expressions"]?["preset"] as JObject;
                var springs = options.vrmVersion == VrmSpecVersion.Vrm0
                    ? vrm?["secondaryAnimation"]?["boneGroups"] as JArray
                    : json["extensions"]?["VRMC_springBone"]?["springs"] as JArray;
                var colliders = options.vrmVersion == VrmSpecVersion.Vrm0
                    ? vrm?["secondaryAnimation"]?["colliderGroups"] as JArray
                    : json["extensions"]?["VRMC_springBone"]?["colliders"] as JArray;
                report.Add(Severity.Info, "ROUNDTRIP_BINDINGS", "",
                    $"表情={(expression as JArray)?.Count ?? (expression as JObject)?.Count ?? 0} / spring={springs?.Count ?? 0} / collider={colliders?.Count ?? 0}。" );
                extendedColliders = (options.vrmVersion == VrmSpecVersion.Vrm1 ? colliders ?? new JArray() : new JArray())
                    .Select(ExtendedSpringCollider.Shape).Where(shape => shape != null)
                    .Select(shape => shape["plane"] != null ? "Plane" :
                        (bool?)shape["sphere"]?["inside"] == true ? "SphereInside" :
                        (bool?)shape["capsule"]?["inside"] == true ? "CapsuleInside" : null)
                    .Where(type => type != null).GroupBy(type => type).ToDictionary(group => group.Key, group => group.Count());
                if (extendedColliders.Count > 0)
                    report.Add(Severity.Info, "ROUNDTRIP_EXTENDED_COLLIDERS", "",
                        "VRM 1.0形式の拡張Colliderを読み戻しました。 " +
                        string.Join(", ", extendedColliders.Select(pair => pair.Key + "=" + pair.Value)));
                if (options.targetPlatform == TargetPlatform.Cluster && options.vrmVersion == VrmSpecVersion.Vrm1)
                {
                    if ((nodes?.Count ?? 0) > 1000) report.Add(Severity.Error, "ROUNDTRIP_CLUSTER_NODES", "", $"出力nodeが {nodes.Count}/1000 です。");
                    if ((materials?.Count ?? 0) > 25) report.Add(Severity.Error, "ROUNDTRIP_CLUSTER_MATERIALS", "", $"出力材質が {materials.Count}/25 です。");
                    int joints = springs?.Sum(s => (s?["joints"] as JArray)?.Count ?? 0) ?? 0;
                    if (joints > 200) report.Add(Severity.Error, "ROUNDTRIP_CLUSTER_SPRING_JOINTS", "", $"出力SpringJointが {joints}/200 です。");
                }
                if (springs != null)
                    for (int i = 0; i < springs.Count; i++)
                        report.Add(Severity.Info, "ROUNDTRIP_SPRING_MAP", "spring " + i,
                            options.vrmVersion == VrmSpecVersion.Vrm0
                                ? $"出力bone node: {string.Join(",", springs[i]?["bones"]?.Values<int>() ?? Enumerable.Empty<int>())} / collider groups: {string.Join(",", springs[i]?["colliderGroups"]?.Values<int>() ?? Enumerable.Empty<int>())}"
                                : $"出力joints: {string.Join(",", springs[i]?["joints"]?.Select(j => j?["node"]?.ToString()) ?? Enumerable.Empty<string>())} / collider groups: {string.Join(",", springs[i]?["colliderGroups"]?.Values<int>() ?? Enumerable.Empty<int>())}");
                if (options.targetPlatform == TargetPlatform.Cluster && options.vrmVersion == VrmSpecVersion.Vrm0 && springs?.Count > 0)
                    report.Add(Severity.Warning, "ROUNDTRIP_CLUSTER_SPRING", "",
                        "アップロードプレビューとワールド内では揺れが異なる場合があります。実機で揺れを確認し、動かないチェーンのRootと骨階層を診断してください。");
            }

            internal bool TryResolveRuntimeLoader()
            {
                runtimeLoader = VrmRoundTripInspector.ResolveRuntimeLoader(options.vrmVersion, out bool aware);
                vrmAware = aware;
                if (runtimeLoader != null) return true;
                Report.Add(Severity.Warning, "ROUNDTRIP_UNIVRM_UNAVAILABLE", "",
                    "VRMファイル構造は検査済みです。利用可能なUniVRM Runtime GLB loaderがないため、モデルの再読込検査は行えませんでした。");
                return false;
            }

            internal void LoadSynchronously()
            {
                instance = LoadRuntimeInstance(runtimeLoader, result.filePath, bytes);
            }

            internal PendingRuntimeLoad BeginRuntimeLoad()
            {
                return VrmRoundTripInspector.BeginRuntimeLoad(runtimeLoader, result.filePath, bytes);
            }

            internal void SetInstance(object value)
            {
                instance = value;
            }

            internal void AppendImportedFindings()
            {
                var report = Report;
                if (instance != null)
                {
                    var showMeshes = instance.GetType().GetMethod("ShowMeshes",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                    showMeshes?.Invoke(instance, null);
                }
                model = RuntimeRoot(instance);
                if (!model)
                {
                    throw new InvalidOperationException("UniVRM Runtime loader がRuntimeGltfInstance.Rootを返しませんでした。");
                }
                model.SetActive(true);
                VrmPrefabBuilder.ValidateImported(model);
                if (!vrmAware)
                    report.Add(Severity.Warning, "ROUNDTRIP_UNIVRM_VRM_FEATURES_PARTIAL", "",
                        "VRM固有のRuntime loaderが見つからず、UniGLTFでGLBモデルを読み戻しました。VRMメタデータ・表情・拡張Colliderは形式検査のみです。");
                if (extendedColliders.Count > 0)
                {
                    var importedColliders = model.GetComponentsInChildren<Component>(true)
                        .Where(c => c && c.GetType().Name == "VRM10SpringBoneCollider")
                        .Select(c =>
                        {
                            var type = c.GetType();
                            return (type.GetField("ColliderType")?.GetValue(c) ??
                                type.GetProperty("ColliderType")?.GetValue(c))?.ToString();
                        }).ToArray();
                    foreach (var pair in extendedColliders)
                    {
                        int actual = importedColliders.Count(type => type == pair.Key);
                        report.Add(actual == pair.Value ? Severity.Info : Severity.Warning,
                            "ROUNDTRIP_EXTENDED_COLLIDER_IMPORT", pair.Key,
                            $"拡張Collider再読込 {actual}/{pair.Value}件。拡張非対応のImporterでは基本形状を使用します。");
                    }
                }
                importedSkinCount = model.GetComponentsInChildren<SkinnedMeshRenderer>(true).Length;
                report.Add(Severity.Info, "ROUNDTRIP_UNIVRM_IMPORTED", "",
                    $"{(vrmAware ? "UniVRM" : "UniGLTF")} Runtime loaderで出力GLBを再読込しました。SkinnedMeshRenderer={importedSkinCount}。Missing Script、Shader、skin bone/bindpose参照を検査しました。");
            }

            internal void AppendImportedExpressionFindings()
            {
                var report = Report;
                var importedOptions = new VrmExportOptions { preserveImportedVrmData = true };
                var importedReport = new AvatarReport();
                ImportedVrmAdapter.Prepare(model, importedOptions, importedReport);
                int failedReferences = importedReport.findings.Count(f => f.severity == Severity.Error);
                report.Add(failedReferences > 0 ? Severity.Error : Severity.Info,
                    "ROUNDTRIP_UNIVRM_EXPRESSIONS", "",
                    $"再読込した表情Bind={importedOptions.expressions.Count}、材質表情={importedOptions.expressionMaterials.Count}、参照エラー={failedReferences}。" );
                foreach (var finding in importedReport.findings.Where(f => f.severity == Severity.Error))
                    report.Add(Severity.Error, "ROUNDTRIP_" + finding.code, finding.path, finding.message);
                if (importedSkinCount == 0 && source && source.GetComponentsInChildren<SkinnedMeshRenderer>(true).Length > 0)
                    report.Add(Severity.Error, "ROUNDTRIP_SKIN_LOST", "", "再読込後のSkinnedMeshRendererが0件です。");
            }

            internal void AddRuntimeFailure(Exception exception)
            {
                var cause = exception is TargetInvocationException invocation && invocation.InnerException != null
                    ? invocation.InnerException : exception;
                Report.Add(Severity.Warning, "ROUNDTRIP_UNIVRM_FAILED", "", "UniVRM再読込検査に失敗しました: " + cause.Message);
            }

            internal void Release()
            {
                if (released) return;
                released = true;
                if (instance != null)
                {
                    try { instance.GetType().GetMethod("Dispose", Type.EmptyTypes)?.Invoke(instance, null); }
                    catch (Exception ex)
                    {
                        Report.Add(Severity.Warning, "ROUNDTRIP_RUNTIME_DISPOSE_FAILED", "",
                            "RuntimeGltfInstance.Disposeに失敗しました: " + ex.Message);
                    }
                }
                if (model) UnityEngine.Object.DestroyImmediate(model);
                instance = null;
                model = null;
            }
        }

        internal static void Inspect(GameObject source, VrmExportOptions options, ExportResult result)
        {
            Data data;
            try
            {
                data = ReadFile(result.filePath);
            }
            catch (Exception ex)
            {
                AddInvalidGlb(result.report, result.filePath, ex);
                return;
            }
            var inspection = new Inspection(source, options, result, data.Bytes, data.Json);
            inspection.AppendStaticFindings();
            if (!inspection.TryResolveRuntimeLoader()) return;
            try
            {
                inspection.LoadSynchronously();
                inspection.AppendImportedFindings();
                inspection.AppendImportedExpressionFindings();
            }
            catch (Exception ex)
            {
                inspection.AddRuntimeFailure(ex);
            }
            finally
            {
                inspection.Release();
            }
        }
    }
}
