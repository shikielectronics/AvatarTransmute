using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
namespace AvatarTransmute
{
    internal static class VrmPrefabBuilder
    {
        internal static Type InstanceType => AppDomain.CurrentDomain.GetAssemblies()
            .Select(a => a.GetType("UniVRM10.Vrm10Instance", false)).FirstOrDefault(t => t != null);
        internal static string ValidateFolder(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("出力先を指定してください。");
            path = path.Replace('\\','/').TrimEnd('/');
            if (path != "Assets" && !path.StartsWith("Assets/", StringComparison.Ordinal))
                throw new ArgumentException("Prefab出力先はAssets内にしてください。");
            if (path.Split('/').Any(s => s == "." || s == ".." || s.Length == 0 || s.IndexOfAny(new[] {':','*','?','\"','<','>','|'}) >= 0))
                throw new ArgumentException("出力先に無効なパス要素があります。");
            return path;
        }
        private static void EnsureFolder(string path)
        {
            if (AssetDatabase.IsValidFolder(path)) return;
            var parent = path.Substring(0,path.LastIndexOf('/'));
            EnsureFolder(parent);
            string guid = AssetDatabase.CreateFolder(parent,path.Substring(path.LastIndexOf('/')+1));
            if (string.IsNullOrEmpty(guid)) throw new IOException("フォルダーを作成できません: " + path);
        }
        internal static void ValidateImported(GameObject instance)
        {
            foreach(var t in instance.GetComponentsInChildren<Transform>(true))
                if(GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(t.gameObject)>0)
                    throw new InvalidOperationException("生成モデルにMissing Scriptがあります: "+t.name);
            var root = instance.transform;
            foreach(var skin in instance.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                var mesh = skin.sharedMesh;
                var bones = mesh ? skin.bones : null;
                if(!mesh || bones.Length!=mesh.bindposes.Length || bones.Any(b=>!b || (b!=root && !b.IsChildOf(root))))
                    throw new InvalidOperationException("生成モデルのスキン参照が不正です: "+skin.name);
            }
            foreach(var renderer in instance.GetComponentsInChildren<Renderer>(true))
                foreach(var material in renderer.sharedMaterials)
                    if(!material || !material.shader || material.shader.name=="Hidden/InternalErrorShader")
                        throw new InvalidOperationException("生成モデルのマテリアル/Shaderが失われています: "+renderer.name);
        }
        // Import the exact exported bytes; never run conversion a second time.
        internal static string CreateForExport(ExportResult exported)
        {
            if (InstanceType == null) throw new InvalidOperationException("UniVRM 1.0対応パッケージが必要です。VRMファイルの出力は完了しています。");
            var type = InstanceType;
            string full = Path.GetFullPath(exported.filePath).Replace('\\', '/');
            string assets = Path.GetFullPath(Application.dataPath).Replace('\\', '/').TrimEnd('/') + "/";
            string vrmPath;
            string createdFolder = null; // folder created only for this prefab; removed again on failure
            if (full.StartsWith(assets, StringComparison.Ordinal))
                vrmPath = "Assets/" + full.Substring(assets.Length);
            else
            {
                const string parent = "Assets/AvatarTransmuteVRM";
                EnsureFolder(parent);
                string name = Path.GetFileNameWithoutExtension(full);
                string destination = AssetDatabase.GenerateUniqueAssetPath(parent + "/" + name);
                EnsureFolder(destination);
                createdFolder = destination;
                vrmPath = destination + "/" + name + ".vrm";
                File.Copy(full, Path.GetFullPath(vrmPath), false);
            }
            string folder = Path.GetDirectoryName(vrmPath).Replace('\\', '/');
            string target = folder + "/" + Path.GetFileNameWithoutExtension(vrmPath) + ".prefab";
            if (File.Exists(target)) throw new IOException("既存のPrefabを保護するため生成を停止しました: " + target);
            GameObject instance = null;
            bool created = false;
            try
            {
                AssetDatabase.ImportAsset(vrmPath,ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
                var imported = AssetDatabase.LoadAssetAtPath<GameObject>(vrmPath);
                if (!imported || !imported.GetComponent(type))
                    throw new InvalidOperationException("VRM 1.0のインポートに失敗しました（.vrmのインポーター: " +
                        (AssetImporter.GetAtPath(vrmPath)?.GetType().FullName ?? "なし") +
                        "）。VRM 0.x用とVRM 1.0用のUniVRMが同じ拡張子を取り合っている場合などに発生します。UniVRMのVRM 1.0インポーターとConsoleのエラーを確認してください。");
                var serialized = new SerializedObject(imported.GetComponent(type));
                if (serialized.FindProperty("Vrm")?.objectReferenceValue == null)
                    throw new InvalidOperationException("インポート結果のVRM設定アセット参照がありません。UniVRMの対応バージョンを確認してください。");
                instance = PrefabUtility.InstantiatePrefab(imported) as GameObject;
                if (!instance) throw new InvalidOperationException("インポート済みVRMを複製できません。");
                if (PrefabUtility.IsPartOfPrefabInstance(instance))
                    PrefabUtility.UnpackPrefabInstance(instance,PrefabUnpackMode.Completely,InteractionMode.AutomatedAction);
                instance.name = Path.GetFileNameWithoutExtension(vrmPath);
                var animator = instance.GetComponent<Animator>();
                if (!animator || !animator.avatar || !animator.avatar.isHuman)
                    throw new InvalidOperationException("インポート結果にHumanoid Avatarがありません。");
                ValidateImported(instance);
                string prefabPath = folder + "/" + Path.GetFileNameWithoutExtension(vrmPath) + ".prefab";
                var prefab = PrefabUtility.SaveAsPrefabAsset(instance,prefabPath,out bool success);
                if (!success || !prefab || !prefab.GetComponent(type)) throw new IOException("VRMコンポーネント付きPrefabの保存に失敗しました。");
                ValidateImported(prefab);
                AssetDatabase.SaveAssets();
                exported.report.Add(Severity.Info,"VRM_PREFAB_CREATED",prefabPath,"VRM 1.0を再インポートし、コンポーネント付きPrefabを保存しました。同じフォルダーのVRMと関連アセットも保持してください。");
                created = true;
                return prefabPath;
            }
            finally
            {
                if (instance) UnityEngine.Object.DestroyImmediate(instance);
                // Do not leave a half-imported VRM copy and its extracted assets in the project on failure.
                if (!created && createdFolder != null && AssetDatabase.IsValidFolder(createdFolder))
                {
                    if (AssetDatabase.DeleteAsset(createdFolder))
                        exported.report.Add(Severity.Info, "VRM_PREFAB_ROLLBACK", createdFolder, "Prefab生成に失敗したため、このために作成したフォルダーを削除しました。出力済みの.vrmファイルは保持しています。");
                    else
                        exported.report.Add(Severity.Warning, "VRM_PREFAB_ROLLBACK_FAILED", createdFolder, "Prefab生成に失敗し、作成したフォルダーを削除できませんでした。手動で削除してください。");
                }
            }
        }
        internal static VrmPrefabResult Build(GameObject source, VrmExportOptions options, string outputFolder,
            IList<ModularAvatarOutfits.AppliedState> appliedOutfits = null)
        {
            if (!source || options == null) throw new ArgumentNullException();
            if (options.vrmVersion != VrmSpecVersion.Vrm1) throw new InvalidOperationException("コンポーネント付きPrefab生成は現在VRM 1.0のみ対応です。VRM 0.xは.vrmファイルとして出力してください。");
            var type = InstanceType;
            if (type == null) throw new InvalidOperationException("UniVRMのVRM 1.0対応パッケージを導入してください。VRM 0.xのみではPrefab生成に対応しません。");
            outputFolder = ValidateFolder(outputFolder);
            EnsureFolder(outputFolder);
            var folder = outputFolder + "/VRM_" + Guid.NewGuid().ToString("N");
            string guid = AssetDatabase.CreateFolder(outputFolder,Path.GetFileName(folder));
            if (string.IsNullOrEmpty(guid)) throw new IOException("出力フォルダーを作成できません。");
            GameObject instance = null;
            try
            {
                var vrmPath = folder + "/Avatar.vrm";
                var exported = VrmExporter.Export(source,options,Path.GetFullPath(vrmPath),appliedOutfits);
                AssetDatabase.ImportAsset(vrmPath,ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
                var imported = AssetDatabase.LoadAssetAtPath<GameObject>(vrmPath);
                if (!imported || !imported.GetComponent(type))
                    throw new InvalidOperationException("VRM 1.0のインポートに失敗しました。UniVRMのVRM 1.0インポーターとConsoleのエラーを確認してください。");
                var serialized = new SerializedObject(imported.GetComponent(type));
                if (serialized.FindProperty("Vrm")?.objectReferenceValue == null)
                    throw new InvalidOperationException("インポート結果のVRM設定アセット参照がありません。UniVRMの対応バージョンを確認してください。");
                instance = PrefabUtility.InstantiatePrefab(imported) as GameObject;
                if (!instance) throw new InvalidOperationException("インポート済みVRMを複製できません。");
                if (PrefabUtility.IsPartOfPrefabInstance(instance))
                    PrefabUtility.UnpackPrefabInstance(instance,PrefabUnpackMode.Completely,InteractionMode.AutomatedAction);
                instance.name = source.name + "_VRM";
                var animator = instance.GetComponent<Animator>();
                if (!animator || !animator.avatar || !animator.avatar.isHuman)
                    throw new InvalidOperationException("インポート結果にHumanoid Avatarがありません。");
                ValidateImported(instance);
                string prefabPath = folder + "/Avatar_VRM.prefab";
                var prefab = PrefabUtility.SaveAsPrefabAsset(instance,prefabPath,out bool success);
                if (!success || !prefab || !prefab.GetComponent(type)) throw new IOException("VRMコンポーネント付きPrefabの保存に失敗しました。");
                ValidateImported(prefab);
                AssetDatabase.SaveAssets();
                exported.report.Add(Severity.Info,"VRM_PREFAB_CREATED",prefabPath,"VRM 1.0を再インポートし、コンポーネント付きPrefabを保存しました。同じフォルダーのVRMと関連アセットも保持してください。");
                return new VrmPrefabResult { prefab=prefab,prefabPath=prefabPath,vrmAssetPath=vrmPath,report=exported.report };
            }
            catch
            {
                if (instance) { UnityEngine.Object.DestroyImmediate(instance); instance=null; }
                AssetDatabase.DeleteAsset(folder);
                throw;
            }
            finally { if (instance) UnityEngine.Object.DestroyImmediate(instance); }
        }
    }
}
