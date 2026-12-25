using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace AvatarTransmute
{
    // Reflectionは任意依存にするため。公式のpublic APIだけを呼び、MA処理を再実装しない。
    internal static class ModularAvatarBake
    {
        internal const string GeneratedAssetsRoot = "Assets/ZZZ_GeneratedAssets";
        private const string CloneSuffix = "(Clone)";
        // NDMF AssetSaver.FilterAssetName, applied to the name of NDMF's own clone.
        private static readonly Regex WindowsReservedFileNames = new Regex(
            "(CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])([.].*)?", RegexOptions.IgnoreCase);
        private static readonly Regex WindowsReservedFileCharacters = new Regex(
            "[<>:\"/\\\\|?*\\x00-\\x1f]", RegexOptions.IgnoreCase);
        private static readonly Regex StripLeadingTrailingWhitespace = new Regex(
            "^[\\s]*((?=\\S).*\\S)[\\s]*$");

        internal sealed class GeneratedAssets
        {
            private readonly string path, suffix;
            private readonly bool generatedRootWasPresent;
            private readonly string originalGeneratedRootGuid;
            private string generatedRootGuid;
            private string guid;
            internal string FolderPath => path;
            internal bool HasRecordedGuid => !string.IsNullOrEmpty(guid);

            internal GeneratedAssets(string path, string suffix)
            {
                this.path = path;
                this.suffix = suffix;
                generatedRootWasPresent = AssetDatabase.IsValidFolder(GeneratedAssetsRoot);
                originalGeneratedRootGuid = generatedRootWasPresent
                    ? AssetDatabase.AssetPathToGUID(GeneratedAssetsRoot, AssetPathToGUIDOptions.OnlyExistingAssets)
                    : null;
            }

            internal void CaptureFolderGuid()
            {
                if (AssetDatabase.IsValidFolder(path))
                    guid = AssetDatabase.AssetPathToGUID(path, AssetPathToGUIDOptions.OnlyExistingAssets);
                if (!generatedRootWasPresent && AssetDatabase.IsValidFolder(GeneratedAssetsRoot))
                    generatedRootGuid = AssetDatabase.AssetPathToGUID(GeneratedAssetsRoot, AssetPathToGUIDOptions.OnlyExistingAssets);
            }

            internal bool OwnsAssetPath(string assetPath)
            {
                if (string.IsNullOrEmpty(assetPath)) return false;
                string ownedFolder = path.Replace('\\', '/').TrimEnd('/');
                string candidate = assetPath.Replace('\\', '/');
                if (!candidate.StartsWith(ownedFolder + "/", StringComparison.Ordinal)) return false;
                return OwnsCurrentFolder();
            }

            private bool OwnsCurrentFolder()
            {
                return !string.IsNullOrEmpty(guid) &&
                       string.Equals(Path.GetDirectoryName(path)?.Replace('\\', '/'), GeneratedAssetsRoot, StringComparison.Ordinal) &&
                       Path.GetFileName(path).EndsWith(suffix + CloneSuffix, StringComparison.Ordinal) &&
                       AssetDatabase.IsValidFolder(path) &&
                       AssetDatabase.AssetPathToGUID(path, AssetPathToGUIDOptions.OnlyExistingAssets) == guid;
            }

            internal void Delete()
            {
                try
                {
                    if (OwnsCurrentFolder())
                    {
                        var referencedAsset = FindSceneReference(path, null);
                        if (referencedAsset != null)
                        {
                            Debug.LogWarning($"読み込み中のシーンが参照しているため、一時NDMF生成フォルダーを保持しました。参照先: {referencedAsset}");
                            return;
                        }

                        if (AssetDatabase.AssetPathToGUID(path, AssetPathToGUIDOptions.OnlyExistingAssets) == guid &&
                            !AssetDatabase.DeleteAsset(path))
                        {
                            Debug.LogWarning($"一時NDMF生成フォルダーを削除できませんでした。対象: {path}");
                            return;
                        }
                    }

                    DeleteGeneratedAssetsRootIfOwnedAndEmpty();
                }
                catch (Exception e)
                {
                    Debug.LogWarning($"一時NDMF生成フォルダーを削除できませんでした。対象: {path}\n{e}");
                }
            }

            private void DeleteGeneratedAssetsRootIfOwnedAndEmpty()
            {
                if (generatedRootWasPresent || !AssetDatabase.IsValidFolder(GeneratedAssetsRoot)) return;
                string rootGuid = AssetDatabase.AssetPathToGUID(GeneratedAssetsRoot, AssetPathToGUIDOptions.OnlyExistingAssets);
                if (string.IsNullOrEmpty(generatedRootGuid) || rootGuid != generatedRootGuid ||
                    !string.IsNullOrEmpty(originalGeneratedRootGuid)) return;
                string diskPath = Path.Combine(Application.dataPath, GeneratedAssetsRoot.Substring("Assets/".Length));
                if (Directory.Exists(diskPath) && Directory.GetFileSystemEntries(diskPath).Length != 0) return;
                if (!AssetDatabase.DeleteAsset(GeneratedAssetsRoot))
                    Debug.LogWarning($"空の一時NDMF生成ルートを削除できませんでした。対象: {GeneratedAssetsRoot}");
            }
        }

        internal sealed class MaterialRuleSlotSnapshot
        {
            internal Material material;
            internal string rendererId;
            internal string rendererType;
            internal int slotIndex;
            internal string materialName;
        }

        private static readonly HashSet<string> MeshiaBuildTypes = new HashSet<string>(StringComparer.Ordinal)
        {
            "Meshia.MeshSimplification.Ndmf.MeshiaMeshSimplifier",
            "Meshia.MeshSimplification.Ndmf.MeshiaCascadingAvatarMeshSimplifier"
        };

        private sealed class MeshContract
        {
            internal string key;
            internal int vertexCount, subMeshCount;
            internal bool normals, tangents, uv0, skinned;
            internal string[] blendShapes;
            internal Dictionary<string, float> blendShapeWeights;
        }

        private static bool IsModularAvatar(Component component) => component &&
            (component.GetType().Namespace ?? "").StartsWith("nadena.dev.modular_avatar", StringComparison.Ordinal);

        private static bool IsMeshia(Component component) => component &&
            MeshiaBuildTypes.Contains(component.GetType().FullName ?? "");

        // AAO runtime components share this namespace. Only installed components in the
        // avatar, rather than the presence of the AAO package, trigger the NDMF pass.
        private static bool IsAvatarOptimizer(Component component) => component &&
            ((component.GetType().Namespace ?? "") == "Anatawa12.AvatarOptimizer" ||
             (component.GetType().Namespace ?? "").StartsWith("Anatawa12.AvatarOptimizer.", StringComparison.Ordinal));

        internal static bool HasModularAvatarComponents(GameObject root) => root &&
            root.GetComponentsInChildren<Component>(true).Any(IsModularAvatar);

        internal static bool HasMeshiaComponents(GameObject root) => root &&
            root.GetComponentsInChildren<Component>(true).Any(IsMeshia);

        internal static bool HasAvatarOptimizerComponents(GameObject root) => root &&
            root.GetComponentsInChildren<Component>(true).Any(IsAvatarOptimizer);

        // NDMFの最終MeshはPreview表示だけではsharedMeshへ確定しない。MAだけでなくMeshiaもベイク対象にする。
        internal static bool HasComponents(GameObject root) => root &&
            root.GetComponentsInChildren<Component>(true).Any(c =>
                IsModularAvatar(c) || IsMeshia(c) || IsAvatarOptimizer(c));

        internal static List<MaterialRuleSlotSnapshot> CaptureMaterialRuleSlots(GameObject root,
            IEnumerable<MaterialConversionRule> rules)
        {
            var snapshots = new List<MaterialRuleSlotSnapshot>();
            if (!root || rules == null) return snapshots;
            var materials = new HashSet<Material>(rules.Where(rule => rule != null && rule.material)
                .Select(rule => rule.material));
            if (materials.Count == 0) return snapshots;

            foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
            {
                if (!renderer) continue;
                var slots = renderer.sharedMaterials;
                for (int slot = 0; slot < slots.Length; slot++)
                {
                    var material = slots[slot];
                    if (!material || !materials.Contains(material)) continue;
                    snapshots.Add(new MaterialRuleSlotSnapshot
                    {
                        material = material,
                        rendererId = AvatarIds.Of(root.transform, renderer.transform),
                        rendererType = renderer.GetType().FullName,
                        slotIndex = slot,
                        materialName = material.name
                    });
                }
            }
            return snapshots;
        }

        internal static List<Material> RemapMaterialRules(GameObject source, GameObject baked,
            IList<MaterialConversionRule> rules, IList<MaterialRuleSlotSnapshot> snapshots, AvatarReport report)
        {
            var unresolved = new List<Material>();
            if (!source || !baked || rules == null || snapshots == null) return unresolved;

            var sourceIds = new HashSet<int>(MaterialIdsInRendererSlots(source));
            var bakedIds = new HashSet<int>(MaterialIdsInRendererSlots(baked));
            var rulesByMaterial = rules.Where(rule => rule != null && rule.material)
                .GroupBy(rule => rule.material).ToDictionary(group => group.Key, group => group.ToArray());
            foreach (var pair in rulesByMaterial)
            {
                var original = pair.Key;
                int id = original.GetInstanceID();
                if (!sourceIds.Contains(id) || bakedIds.Contains(id)) continue;

                var provenance = snapshots.Where(snapshot => snapshot != null && snapshot.material == original).ToArray();
                var replacement = FindMaterialReplacement(baked, provenance);
                if (!replacement)
                {
                    unresolved.Add(original);
                    report?.Add(Severity.Warning, "NDMF_MATERIAL_RULE_REFERENCE_MISSING", original.name,
                        $"元RendererのsharedMaterialsに存在した材質ルール「{original.name}」のMaterial参照がNDMF後の入力で見つからず、一意な複製先も特定できません。NDMFでの置換・複製・削除の可能性があり、このルールが効かないおそれがあります。変換結果と材質ルールを確認してください。");
                    continue;
                }

                foreach (var rule in pair.Value) rule.material = replacement;
                string slots = string.Join("、", provenance.Select(snapshot =>
                    $"{snapshot.rendererId}[{snapshot.slotIndex}]").Distinct());
                report?.Add(Severity.Info, "NDMF_MATERIAL_RULE_REMAPPED", original.name,
                    $"材質ルール「{original.name}」をNDMF後のMaterial「{replacement.name}」へ付け替えました。元スロット: {slots}。");
            }
            return unresolved;
        }

        private static Material FindMaterialReplacement(GameObject baked, MaterialRuleSlotSnapshot[] provenance)
        {
            if (!baked || provenance == null || provenance.Length == 0) return null;
            var renderers = baked.GetComponentsInChildren<Renderer>(true).Where(renderer => renderer)
                .GroupBy(renderer => AvatarIds.Of(baked.transform, renderer.transform) + "|" + renderer.GetType().FullName,
                    StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);
            var exact = new HashSet<Material>();
            foreach (var snapshot in provenance)
            {
                string key = snapshot.rendererId + "|" + snapshot.rendererType;
                if (!renderers.TryGetValue(key, out var matching)) continue;
                foreach (var renderer in matching)
                {
                    var slots = renderer.sharedMaterials;
                    if (snapshot.slotIndex >= 0 && snapshot.slotIndex < slots.Length && slots[snapshot.slotIndex])
                        exact.Add(slots[snapshot.slotIndex]);
                }
            }
            if (exact.Count == 1) return exact.First();

            var names = new HashSet<string>(provenance.Select(snapshot => NormalizeMaterialName(snapshot.materialName))
                .Where(name => !string.IsNullOrEmpty(name)), StringComparer.OrdinalIgnoreCase);
            if (names.Count == 0) return null;
            var candidates = baked.GetComponentsInChildren<Renderer>(true).Where(renderer => renderer)
                .SelectMany(renderer => renderer.sharedMaterials)
                .Where(material => material && names.Contains(NormalizeMaterialName(material.name)))
                .Distinct().ToArray();
            return candidates.Length == 1 ? candidates[0] : null;
        }

        private static string NormalizeMaterialName(string name)
        {
            string value = (name ?? string.Empty).Trim();
            foreach (var suffix in new[] { "(Clone)", "(Instance)" })
                if (value.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                {
                    value = value.Substring(0, value.Length - suffix.Length).TrimEnd();
                    break;
                }
            return value;
        }

        private static IEnumerable<int> MaterialIdsInRendererSlots(GameObject root)
        {
            foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
                if (renderer)
                    foreach (var material in renderer.sharedMaterials)
                        if (material) yield return material.GetInstanceID();
        }

        private static Type FindType(string name) => AppDomain.CurrentDomain.GetAssemblies()
            .Select(a => a.GetType(name, false)).FirstOrDefault(t => t != null);

        internal static Action<GameObject> AfterOutfitRemapForTests;

        internal static GameObject Run(GameObject source, bool registerUndo = true, bool ndmfPcPlatform = true,
            Action<bool> platformApplied = null, Action<GameObject> prepareInput = null,
            VrmExportOptions outfitOptions = null, ModularAvatarOutfits.Application outfitApplication = null) =>
            Run(source, registerUndo, ndmfPcPlatform, platformApplied, out _, prepareInput, outfitOptions, outfitApplication);

        internal static GameObject Run(GameObject source, bool registerUndo, bool ndmfPcPlatform,
            Action<bool> platformApplied, out GeneratedAssets generatedAssets, Action<GameObject> prepareInput = null,
            VrmExportOptions outfitOptions = null, ModularAvatarOutfits.Application outfitApplication = null) =>
            Run(source, registerUndo, ndmfPcPlatform, platformApplied, out generatedAssets, prepareInput,
                outfitOptions, outfitApplication, out _);

        internal static GameObject Run(GameObject source, bool registerUndo, bool ndmfPcPlatform,
            Action<bool> platformApplied, out GeneratedAssets generatedAssets, Action<GameObject> prepareInput,
            VrmExportOptions outfitOptions, ModularAvatarOutfits.Application outfitApplication,
            out NdmfTransformMap transformMap)
        {
            generatedAssets = null;
            transformMap = null;
            if (!source || !source.scene.IsValid() || EditorUtility.IsPersistent(source))
                throw new ArgumentException("Hierarchy上のアバタールートを指定してください。");
            if (!source.activeInHierarchy)
                throw new InvalidOperationException("元アバターをHierarchyで有効にしてください。");
            if (!source.GetComponents<Component>().Any(c => c && c.GetType().FullName ==
                    "VRC.SDK3.Avatars.Components.VRCAvatarDescriptor"))
                throw new InvalidOperationException("VRCAvatarDescriptorのあるルートを指定してください。");
            bool hasModularAvatar = HasModularAvatarComponents(source);
            bool hasMeshia = HasMeshiaComponents(source);
            bool hasAvatarOptimizer = HasAvatarOptimizerComponents(source);
            bool hasOutfits = ModularAvatarOutfits.HasAnySetting(outfitOptions);
            if (!hasModularAvatar && !hasMeshia && !hasAvatarOptimizer && !hasOutfits)
                throw new InvalidOperationException("未処理のMA/Meshia/AAO設定がありません。処理済みコピーはそのまま出力してください。");
            // AAO can merge/remove renderers and blendshapes; its final output takes precedence.
            var meshContracts = hasMeshia && !hasModularAvatar && !hasAvatarOptimizer ? CaptureMeshContracts(source) : null;
            var processor = FindType("nadena.dev.ndmf.AvatarProcessor");
            if (processor == null)
                throw new InvalidOperationException("NDMFが見つかりません。MA/Meshia/AAOとNDMFの導入・コンパイル状態を確認してください。");

            var manual = processor.GetMethods(BindingFlags.Public | BindingFlags.Static)
                .FirstOrDefault(m => m.Name == "ManualProcessAvatar" && m.ReturnType == typeof(GameObject)
                    && m.GetParameters().Length == 2 && m.GetParameters()[0].ParameterType == typeof(GameObject));
            GameObject ndmfInput = UnityEngine.Object.Instantiate(source, source.transform.parent);
            transformMap = NdmfTransformMap.Capture(source, ndmfInput);
            GeneratedAssets bakeAssets = null;
            GameObject result = null;
            bool succeeded = false;
            try
            {
                ndmfInput.name = source.name;
                RemoveEmptyPipelineManagers(ndmfInput);
                prepareInput?.Invoke(ndmfInput);
                if (hasOutfits)
                {
                    outfitApplication ??= new ModularAvatarOutfits.Application();
                    ModularAvatarOutfits.ApplyToNdmfCopy(ndmfInput, outfitOptions, source, outfitApplication);
                }
                bool forced = ndmfPcPlatform && ForceVqtPc(ndmfInput);
                platformApplied?.Invoke(forced);
                MethodInfo method;
                object[] arguments;
                if (manual != null)
                {
                    var registry = FindType("nadena.dev.ndmf.platform.PlatformRegistry");
                    var resolve = registry?.GetMethod("GetPrimaryPlatformForAvatar", BindingFlags.Public | BindingFlags.Static,
                        null, new[] { typeof(GameObject) }, null);
                    var platform = resolve?.Invoke(null, new object[] { ndmfInput });
                    if (platform == null || !manual.GetParameters()[1].ParameterType.IsInstanceOfType(platform))
                        throw new InvalidOperationException("NDMFのアバター用プラットフォームを取得できません。MAの公式Manual bakeで処理したコピーを使用してください。");
                    method = manual;
                    arguments = new[] { (object)ndmfInput, platform };
                }
                else
                {
                    // プラットフォームAPI導入前のNDMF互換。in-placeのProcessAvatarへは代替しない。
                    method = processor.GetMethod("ProcessAvatarUI", BindingFlags.Public | BindingFlags.Static,
                        null, new[] { typeof(GameObject) }, null);
                    if (method == null || method.ReturnType != typeof(GameObject))
                        throw new InvalidOperationException("対応するNDMF手動ベイクAPIがありません。MAの公式Manual bakeで処理したコピーを使用してください。");
                    arguments = new object[] { ndmfInput };
                }
                result = InvokeCopy(source, () =>
                {
                    bakeAssets = AssignUnusedGeneratedPath(ndmfInput, source.name);
                    try
                    {
                        var processed = (GameObject)Invoke(method, arguments);
                        if (processed == ndmfInput) throw new InvalidOperationException("NDMF returned its temporary input instead of a copy.");
                        return processed;
                    }
                    finally { bakeAssets.CaptureFolderGuid(); }
                }, registerUndo, meshContracts);
                if (hasOutfits && outfitApplication != null)
                {
                    ModularAvatarOutfits.RemapApplied(outfitApplication, result, transformMap);
                    AfterOutfitRemapForTests?.Invoke(result);
                    ModularAvatarOutfits.VerifyApplied(outfitApplication, result, transformMap);
                }
                succeeded = true;
                generatedAssets = bakeAssets;
                return result;
            }
            finally
            {
                if (ndmfInput) UnityEngine.Object.DestroyImmediate(ndmfInput);
                if (!succeeded)
                {
                    if (result && result != source && result.scene.IsValid() && !EditorUtility.IsPersistent(result))
                        UnityEngine.Object.DestroyImmediate(result);
                    bakeAssets?.Delete();
                }
            }
        }

        // Modular Avatar 1.20.x SyncParameterSequence treats an empty PipelineManager.blueprintId as
        // present and tries to write the Library/AvatarParameterInfo folder itself, logging an
        // UnauthorizedAccessException that aborts the bake. The temporary copy does not need the upload
        // component, so drop it when the blueprint id is empty.
        internal static void RemoveEmptyPipelineManagers(GameObject input)
        {
            var empty = new List<Component>();
            foreach (var component in input.GetComponentsInChildren<Component>(true))
            {
                if (!component || component.GetType().Name != "PipelineManager") continue;
                using var serialized = new SerializedObject(component);
                var blueprint = serialized.FindProperty("blueprintId");
                if (blueprint != null && blueprint.propertyType == SerializedPropertyType.String &&
                    string.IsNullOrEmpty(blueprint.stringValue))
                    empty.Add(component);
            }
            foreach (var component in empty)
                if (component) UnityEngine.Object.DestroyImmediate(component);
        }

        private static GeneratedAssets AssignUnusedGeneratedPath(GameObject ndmfInput, string sourceName)
        {
            var sanitizedName = WindowsReservedFileCharacters.Replace(sourceName, "_").Trim();
            if (sanitizedName.Length == 0) sanitizedName = "avatar";

            for (int attempt = 0; attempt < 32; attempt++)
            {
                var suffix = "__AT_" + Guid.NewGuid().ToString("N").Substring(0, 8);
                ndmfInput.name = sanitizedName + suffix;

                // ManualProcessAvatar overrides TemporaryAssetRoot and appends (Clone) via Instantiate.
                var folderName = WindowsReservedFileCharacters.Replace(ndmfInput.name + CloneSuffix, "_");
                if (WindowsReservedFileNames.IsMatch(folderName)) folderName = "_" + folderName;
                var match = StripLeadingTrailingWhitespace.Match(folderName);
                folderName = match.Success ? match.Groups[1].Value : "avatar";
                if (!folderName.EndsWith(suffix + CloneSuffix, StringComparison.Ordinal))
                    throw new InvalidOperationException("NDMFの一時生成フォルダー名を安全に確定できないため、ベイクを中止しました。");

                var path = GeneratedAssetsRoot + "/" + folderName;
                var diskPath = Path.Combine(Application.dataPath, path.Substring("Assets/".Length));
                if (!AssetDatabase.IsValidFolder(path) &&
                    string.IsNullOrEmpty(AssetDatabase.AssetPathToGUID(path, AssetPathToGUIDOptions.OnlyExistingAssets)) &&
                    !Directory.Exists(diskPath) && !File.Exists(diskPath) && !File.Exists(diskPath + ".meta"))
                    return new GeneratedAssets(path, suffix);

                var referencedAsset = FindSceneReference(path, ndmfInput.transform);
                if (referencedAsset != null)
                    throw new InvalidOperationException($"読み込み中のシーンがNDMF生成先のアセットを参照しているため、ベイクを中止しました。参照先: {referencedAsset}");
            }

            throw new InvalidOperationException("未使用のNDMF生成フォルダー名を確保できないため、ベイクを中止しました。");
        }

        internal static string FindSceneReference(string folder, Transform excludedRoot)
        {
            var referencedAssets = new HashSet<UnityEngine.Object>();
            var visitedManagedReferences = new HashSet<long>();
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                if (!scene.isLoaded) continue;
                foreach (var root in scene.GetRootGameObjects())
                foreach (var component in root.GetComponentsInChildren<Component>(true))
                {
                    if (!component || (excludedRoot && component.transform.IsChildOf(excludedRoot))) continue;
                    using var serialized = new SerializedObject(component);
                    using var property = serialized.GetIterator();
                    visitedManagedReferences.Clear();
                    bool enterChildren = true;
                    while (property.Next(enterChildren))
                    {
                        var type = property.propertyType;
                        enterChildren = type == SerializedPropertyType.Generic ||
                                        type == SerializedPropertyType.ExposedReference ||
                                        (type == SerializedPropertyType.ManagedReference &&
                                         visitedManagedReferences.Add(property.managedReferenceId));
                        if (type != SerializedPropertyType.ObjectReference) continue;
                        var asset = property.objectReferenceValue;
                        if (asset && EditorUtility.IsPersistent(asset)) referencedAssets.Add(asset);
                    }
                }
            }

            if (referencedAssets.Count == 0) return null;
            var prefix = folder + "/";
            foreach (var asset in referencedAssets.Concat(EditorUtility.CollectDependencies(referencedAssets.ToArray())))
            {
                var path = AssetDatabase.GetAssetPath(asset);
                if (string.Equals(path, folder, StringComparison.OrdinalIgnoreCase) ||
                    (path != null && path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
                    return path;
            }
            return null;
        }

        internal static bool ForceVqtPc(GameObject root)
        {
            var type = FindType("KRT.VRCQuestTools.Components.PlatformTargetSettings");
            if (type == null) return false;
            var field = type.GetField("buildTarget", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (field == null || !field.FieldType.IsEnum) throw new InvalidOperationException("VQT PlatformTargetSettings.buildTarget is unavailable.");
            var pc = Enum.Parse(field.FieldType, "PC");
            var component = root.GetComponent(type) ?? root.AddComponent(type);
            field.SetValue(component, pc);
            return true;
        }

        private static object Invoke(MethodInfo method, object[] arguments)
        {
            try { return method.Invoke(null, arguments); }
            catch (TargetInvocationException e) when (e.InnerException != null)
            {
                ExceptionDispatchInfo.Capture(e.InnerException).Throw();
                throw;
            }
        }

        // NDMFがエラーをログだけに出して返る場合も、成功コピーとして採用しない。
        private static GameObject InvokeCopy(GameObject source, Func<GameObject> bake,
            bool registerUndo = true, List<MeshContract> meshContracts = null)
        {
            var errors = new List<string>();
            Application.LogCallback capture = (message, trace, type) =>
            {
                if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert)
                    errors.Add(message);
            };
            GameObject result = null;
            var previousSelection = Selection.objects;
            Application.logMessageReceived += capture;
            try
            {
                result = bake();
                if (!result || result == source || !result.scene.IsValid() || EditorUtility.IsPersistent(result))
                    throw new InvalidOperationException("NDMFが有効な処理済みコピーを返しませんでした。");
                if (errors.Count > 0)
                    throw new InvalidOperationException("MA/NDMFベイク中にエラーが発生しました。Consoleを確認してください。\n" + string.Join("\n", errors.Take(5)));
                if (HasComponents(result))
                    throw new InvalidOperationException("MA/Meshia/AAOのビルド設定がコピーに残っています。NDMF処理が完了していないため出力を停止しました。");
                ValidateFinalMeshes(result);
                if (meshContracts != null)
                    ValidateMeshiaResult(result, meshContracts);
                result.name = source.name + "_NDMF_Baked";
                if (registerUndo)
                    Undo.RegisterCreatedObjectUndo(result, "Avatar Transmute: NDMF bake");
                return result;
            }
            catch
            {
                if (result && result != source && result.scene.IsValid() && !EditorUtility.IsPersistent(result))
                    UnityEngine.Object.DestroyImmediate(result);
                throw;
            }
            finally
            {
                Application.logMessageReceived -= capture;
                Selection.objects = previousSelection;
            }
        }

        private static List<MeshContract> CaptureMeshContracts(GameObject root)
        {
            var contracts = new List<MeshContract>();
            foreach (var renderer in GetMeshiaTargetRenderers(root))
            {
                var mesh = AvatarAnalyzer.MeshOf(renderer);
                if (!mesh) continue;
                var shapes = Enumerable.Range(0, mesh.blendShapeCount)
                    .Select(mesh.GetBlendShapeName).ToArray();
                var weights = new Dictionary<string, float>(StringComparer.Ordinal);
                if (renderer is SkinnedMeshRenderer skin)
                    for (int i = 0; i < shapes.Length; i++)
                        weights[shapes[i]] = skin.GetBlendShapeWeight(i);
                contracts.Add(new MeshContract
                {
                    key = RendererKey(root.transform, renderer),
                    vertexCount = mesh.vertexCount, subMeshCount = mesh.subMeshCount,
                    normals = mesh.isReadable && mesh.normals.Length == mesh.vertexCount,
                    tangents = mesh.isReadable && mesh.tangents.Length == mesh.vertexCount,
                    uv0 = mesh.isReadable && mesh.uv.Length == mesh.vertexCount,
                    skinned = renderer is SkinnedMeshRenderer,
                    blendShapes = shapes, blendShapeWeights = weights
                });
            }
            return contracts;
        }

        // Meshiaは任意依存なのでpublic field/internal methodをReflectionで読み、対象Rendererだけを追跡する。
        private static IEnumerable<Renderer> GetMeshiaTargetRenderers(GameObject root)
        {
            var targets = new HashSet<Renderer>();
            foreach (var component in root.GetComponentsInChildren<Component>(true).Where(IsMeshia))
            {
                if (component is Behaviour behaviour && !behaviour.enabled)
                    continue;
                var type = component.GetType();
                if (type.Name == "MeshiaMeshSimplifier")
                {
                    var renderer = component.GetComponent<Renderer>();
                    if (renderer) targets.Add(renderer);
                    continue;
                }
                var entries = type.GetField("Entries", BindingFlags.Instance | BindingFlags.Public)
                    ?.GetValue(component) as System.Collections.IEnumerable;
                if (entries == null) continue;
                foreach (var entry in entries)
                {
                    if (entry == null) continue;
                    var entryType = entry.GetType();
                    var enabled = entryType.GetField("Enabled", BindingFlags.Instance | BindingFlags.Public);
                    if (enabled != null && enabled.FieldType == typeof(bool) && !(bool)enabled.GetValue(entry))
                        continue;
                    var resolve = entryType.GetMethod("GetTargetRenderer",
                        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    try
                    {
                        if (resolve?.Invoke(entry, new object[] { component }) is Renderer renderer && renderer)
                            targets.Add(renderer);
                    }
                    catch (TargetInvocationException)
                    {
                        // NDMFのResolvingフェーズで参照が補完される版では、
                        // 事前契約を作れなくても最終Meshの一般検証を続行する。
                    }
                }
            }
            return targets;
        }

        private static void ValidateMeshiaResult(GameObject result, List<MeshContract> contracts)
        {
            var renderers = result.GetComponentsInChildren<Renderer>(true)
                .ToDictionary(r => RendererKey(result.transform, r), r => r, StringComparer.Ordinal);
            foreach (var contract in contracts)
            {
                if (!renderers.TryGetValue(contract.key, out var renderer))
                    continue; // 後段のAAO等が結合・削除した場合は、その最終結果を優先する。
                var mesh = AvatarAnalyzer.MeshOf(renderer);
                if (!mesh)
                    throw new InvalidOperationException("Meshia処理後のMeshがありません: " + contract.key);
                if (!mesh.isReadable)
                    throw new InvalidOperationException("Meshia処理後のMeshがRead/Write不可です: " + contract.key);
                if (contract.vertexCount > 0 && mesh.vertexCount == 0)
                    throw new InvalidOperationException("Meshia処理でMeshが空になりました: " + contract.key);
                if (contract.normals && mesh.normals.Length != mesh.vertexCount)
                    throw new InvalidOperationException("Meshia処理後の頂点法線が不足しています: " + contract.key);
                if (contract.tangents && mesh.tangents.Length != mesh.vertexCount)
                    throw new InvalidOperationException("Meshia処理後の接線が不足しています: " + contract.key);
                if (contract.uv0 && mesh.uv.Length != mesh.vertexCount)
                    throw new InvalidOperationException("Meshia処理後のUV0が不足しています: " + contract.key);
                var outputShapes = Enumerable.Range(0, mesh.blendShapeCount)
                    .Select(mesh.GetBlendShapeName).ToArray();
                var outputShapeSet = new HashSet<string>(outputShapes, StringComparer.Ordinal);
                var missingShapes = contract.blendShapes
                    .Where(name => !outputShapeSet.Contains(name))
                    .Take(3)
                    .ToArray();
                if (missingShapes.Length > 0)
                    throw new InvalidOperationException("Meshia処理後にBlendShapeが失われました: " +
                        contract.key + " / " + string.Join(", ", missingShapes));
                if (contract.skinned)
                {
                    var skin = renderer as SkinnedMeshRenderer;
                    if (!skin || skin.bones.Length != mesh.bindposes.Length)
                        throw new InvalidOperationException("Meshia処理後のSkin/BindPose数が一致しません: " + contract.key);
                    // Meshiaの実装は順序も保持するが、将来版で順序が変わっても現在値を名前で復元する。
                    for (int i = 0; i < outputShapes.Length; i++)
                        if (contract.blendShapeWeights.TryGetValue(outputShapes[i], out var weight))
                            skin.SetBlendShapeWeight(i, weight);
                }
            }
        }

        private static void ValidateFinalMeshes(GameObject result)
        {
            // Meshia/AAO may replace or merge renderers; validate the final meshes,
            // not only the objects that were present before the NDMF pass.
            foreach (var renderer in result.GetComponentsInChildren<Renderer>(true))
            {
                var mesh = AvatarAnalyzer.MeshOf(renderer);
                if (!mesh) continue;
                if (!mesh.isReadable)
                    throw new InvalidOperationException("NDMF処理後のMeshがRead/Write不可です: " +
                        AvatarIds.Label(result.transform, renderer.transform));
                if (renderer is SkinnedMeshRenderer skin && skin.bones.Length != mesh.bindposes.Length)
                    throw new InvalidOperationException("NDMF処理後のSkin/BindPose数が一致しません: " +
                        AvatarIds.Label(result.transform, renderer.transform));
            }
        }

        private static string RendererKey(Transform root, Renderer renderer)
        {
            var siblings = renderer.GetComponents<Renderer>();
            return AvatarIds.Of(root, renderer.transform) + "|" + renderer.GetType().FullName + "|" +
                   Array.IndexOf(siblings, renderer);
        }
    }
}
