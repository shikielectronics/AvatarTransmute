using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using Object = UnityEngine.Object;

namespace AvatarTransmute
{
    /// <summary>
    /// Connects <see cref="PreviewVrmCache"/> to the production export route. The bytes are
    /// produced with <see cref="VrmExporter.ExportStaged"/> and the write step is never run, so
    /// the only files the preview owns remain preview.vrm and preview.vrm.tmp.
    /// <para>
    /// The staged exporter yields one step at a time; the cache drives this job across editor
    /// update calls, so a long export no longer monopolises the main thread in one frame.
    /// </para>
    /// </summary>
    internal static class PreviewVrmExportBridge
    {
        private static GameObject source;
        private static VrmExportOptions sourceOptions;
        private static string sourceKey;

        private static readonly object TimingGate = new object();
        private static double lastGlbBuildMilliseconds;
        private static double lastStepMilliseconds;
        private static int lastGlbBuildThreadId;
        private static int workerBuildCount;

        /// <summary>
        /// Diagnostic snapshot of the last GLB build and step. Tests and progress reporting read
        /// these instead of guessing from the wall clock; no Unity API is involved.
        /// </summary>
        internal static void ReadTimings(out double glbBuildMs, out double stepMs,
            out int glbBuildThreadId, out int builds)
        {
            lock (TimingGate)
            {
                glbBuildMs = lastGlbBuildMilliseconds;
                stepMs = lastStepMilliseconds;
                glbBuildThreadId = lastGlbBuildThreadId;
                builds = workerBuildCount;
            }
        }

        internal static void Install()
        {
            PreviewVrmCache.SetSharedBuilder(Build);
            PreviewVrmCache.SetSharedJobFactory(BuildJob);
            EditorApplication.update -= Tick;
            EditorApplication.update += Tick;
            EditorApplication.quitting -= Shutdown;
            EditorApplication.quitting += Shutdown;
        }

        [InitializeOnLoadMethod]
        private static void InitializeOnLoad()
        {
            Install();
        }

        internal static void SetSource(GameObject avatar, VrmExportOptions options, int outputTarget,
            string precomputedKey = null)
        {
            Install();
            source = avatar;
            sourceOptions = options == null
                ? null
                : JsonUtility.FromJson<VrmExportOptions>(JsonUtility.ToJson(options));
            sourceKey = options == null
                ? null
                : (!string.IsNullOrEmpty(precomputedKey)
                    ? precomputedKey
                    : BuildKeyFor(avatar, sourceOptions, outputTarget));
        }

        internal static void ReleaseSource(GameObject expected)
        {
            if (expected != null && !ReferenceEquals(source, expected)) return;
            source = null;
            sourceOptions = null;
            sourceKey = null;
        }

        internal static string BuildKeyFor(GameObject avatar, VrmExportOptions options,
            int outputTarget)
        {
            if (!avatar || options == null) return null;
            return PreviewVrmCache.BuildKey(Fingerprint(avatar), JsonUtility.ToJson(options),
                outputTarget);
        }

        internal static string Fingerprint(GameObject avatar)
        {
            if (!avatar) return string.Empty;
            var builder = new StringBuilder(1024);
            builder.Append(avatar.GetInstanceID()).Append('|')
                .Append((int)QualitySettings.activeColorSpace).Append('|');
            var transforms = avatar.GetComponentsInChildren<Transform>(true)
                .OrderBy(transform => transform.GetInstanceID()).ToArray();
            builder.Append(transforms.Length).Append('|');
            for (int i = 0; i < transforms.Length; i++)
            {
                var transform = transforms[i];
                builder.Append(transform.GetInstanceID()).Append(':')
                    .Append(transform.gameObject.activeSelf ? '1' : '0').Append(':')
                    .Append(transform.localPosition.x.GetHashCode()).Append(',')
                    .Append(transform.localPosition.y.GetHashCode()).Append(',')
                    .Append(transform.localPosition.z.GetHashCode()).Append(',')
                    .Append(transform.localRotation.x.GetHashCode()).Append(',')
                    .Append(transform.localRotation.y.GetHashCode()).Append(',')
                    .Append(transform.localRotation.z.GetHashCode()).Append(',')
                    .Append(transform.localRotation.w.GetHashCode()).Append(',')
                    .Append(transform.localScale.x.GetHashCode()).Append(',')
                    .Append(transform.localScale.y.GetHashCode()).Append(',')
                    .Append(transform.localScale.z.GetHashCode()).Append(';');
                var components = transform.GetComponents<Component>();
                builder.Append(components.Length).Append('[');
                for (int c = 0; c < components.Length; c++)
                {
                    var component = components[c];
                    if (!component)
                    {
                        builder.Append("0,");
                        continue;
                    }
                    builder.Append(component.GetInstanceID()).Append(':')
                        .Append(component.GetType().FullName).Append('{');
                    AppendSerializedContent(builder, component);
                    builder.Append('}');
                    if (component is Renderer renderer)
                    {
                        builder.Append(renderer.enabled ? 'E' : 'D');
                        var mesh = AvatarAnalyzer.MeshOf(renderer);
                        if (mesh)
                        {
                            builder.Append('M').Append(mesh.GetInstanceID()).Append(':')
                                .Append(mesh.vertexCount).Append(':')
                                .Append(mesh.subMeshCount).Append(':')
                                .Append(Vector(mesh.bounds.center)).Append(':')
                                .Append(Vector(mesh.bounds.size));
                        }
                        var materials = renderer.sharedMaterials;
                        for (int m = 0; m < materials.Length; m++)
                        {
                            var material = materials[m];
                            builder.Append('T').Append(material ? material.GetInstanceID() : 0);
                        }
                        if (renderer is SkinnedMeshRenderer skinned && mesh)
                        {
                            int count = mesh.blendShapeCount;
                            for (int b = 0; b < count; b++)
                            {
                                float weight = skinned.GetBlendShapeWeight(b);
                                if (weight != 0f)
                                    builder.Append('B').Append(b).Append('=')
                                        .Append(weight.GetHashCode());
                            }
                        }
                    }
                    builder.Append(',');
                }
                builder.Append("];");
            }
            AppendDependencyFingerprint(builder, avatar);
            using (var sha = SHA256.Create())
                return Convert.ToBase64String(
                    sha.ComputeHash(Encoding.UTF8.GetBytes(builder.ToString())));
        }

        /// <summary>
        /// Hashes the contents of assets the export reads indirectly (FX controller, animation
        /// clips, expression parameters/menus). Editing only one of those must invalidate the
        /// cached preview even when no avatar component changed.
        /// </summary>
        private static void AppendDependencyFingerprint(StringBuilder builder, GameObject avatar)
        {
            var seen = new HashSet<Object>();
            var assets = new List<Object>();
            foreach (var component in avatar.GetComponentsInChildren<Component>(true))
            {
                if (!component) continue;
                CollectDependencies(component, seen, assets, 0);
            }
            assets.Sort(CompareDependency);
            builder.Append("dependencies:").Append(assets.Count).Append('|');
            for (int i = 0; i < assets.Count; i++)
                AppendAssetFingerprint(builder, assets[i]);
        }

        private static int CompareDependency(Object left, Object right)
        {
            int compare = string.CompareOrdinal(AssetPath(left), AssetPath(right));
            if (compare != 0) return compare;
            compare = string.CompareOrdinal(left.GetType().FullName, right.GetType().FullName);
            if (compare != 0) return compare;
            compare = string.CompareOrdinal(left.name, right.name);
            return compare != 0 ? compare : left.GetInstanceID().CompareTo(right.GetInstanceID());
        }

        private static string AssetPath(Object value) =>
            value ? AssetDatabase.GetAssetPath(value) ?? string.Empty : string.Empty;

        private static string AssetDependencyHash(string path)
        {
            if (string.IsNullOrEmpty(path)) return string.Empty;
            try { return AssetDatabase.GetAssetDependencyHash(path).ToString(); }
            catch (Exception) { return string.Empty; }
        }

        private static void CollectDependencies(Object value, HashSet<Object> seen,
            List<Object> assets, int depth)
        {
            if (!value || depth > 8 || !seen.Add(value)) return;
            if (IsContentObject(value)) assets.Add(value);

            if (value is AnimatorOverrideController replacement)
            {
                var overrides = new List<KeyValuePair<AnimationClip, AnimationClip>>();
                replacement.GetOverrides(overrides);
                foreach (var pair in overrides)
                {
                    if (pair.Key) CollectDependencies(pair.Key, seen, assets, depth + 1);
                    if (pair.Value) CollectDependencies(pair.Value, seen, assets, depth + 1);
                }
            }
            else if (value is AnimatorController controller)
            {
                var layers = controller.layers;
                for (int i = 0; i < layers.Length; i++)
                {
                    CollectStateMachine(layers[i].stateMachine, seen, assets, depth + 1);
                    int synced = layers[i].syncedLayerIndex;
                    if (synced >= 0 && synced < layers.Length && synced != i)
                        CollectStateMachine(layers[synced].stateMachine, seen, assets, depth + 1);
                }
            }
            else if (value is AnimatorStateMachine machine)
            {
                CollectStateMachine(machine, seen, assets, depth + 1);
            }
            else if (value is AnimatorState state2)
            {
                if (state2.motion) CollectDependencies(state2.motion, seen, assets, depth + 1);
            }
            else if (value is BlendTree tree)
            {
                foreach (var child in tree.children)
                    if (child.motion) CollectDependencies(child.motion, seen, assets, depth + 1);
            }

            SerializedObject serialized;
            try { serialized = new SerializedObject(value); }
            catch (Exception) { return; }
            try
            {
                using (serialized)
                {
                    var property = serialized.GetIterator();
                    while (property.Next(true))
                    {
                        if (property.propertyType != SerializedPropertyType.ObjectReference) continue;
                        var referenced = property.objectReferenceValue;
                        if (!referenced || referenced is GameObject || referenced is Component)
                            continue;
                        if (referenced is Avatar) continue;
                        CollectDependencies(referenced, seen, assets, depth + 1);
                    }
                }
            }
            catch (Exception)
            {
            }
        }

        private static void CollectStateMachine(AnimatorStateMachine machine,
            HashSet<Object> seen, List<Object> assets, int depth)
        {
            if (!machine || depth > 12) return;
            foreach (var child in machine.states)
                if (child.state && child.state.motion)
                    CollectDependencies(child.state.motion, seen, assets, depth + 1);
            foreach (var child in machine.stateMachines)
                CollectStateMachine(child.stateMachine, seen, assets, depth + 1);
        }

        private static bool IsContentObject(Object value)
        {
            if (!value || value is GameObject || value is Component || value is Avatar ||
                value is Mesh) return false;
            if (value is ScriptableObject || value is AnimationClip ||
                value is RuntimeAnimatorController || value is AvatarMask ||
                value is Material || value is Texture ||
                value is AnimatorStateMachine || value is AnimatorState ||
                value is AnimatorStateTransition || value is BlendTree) return true;
            return !string.IsNullOrEmpty(AssetPath(value));
        }

        private static void AppendAssetFingerprint(StringBuilder builder, Object asset)
        {
            builder.Append("asset:").Append(AssetPath(asset)).Append('|')
                .Append(asset.GetType().FullName).Append('|')
                .Append(asset.name).Append('|')
                .Append(asset.GetInstanceID()).Append('|')
                .Append(AssetDependencyHash(AssetPath(asset))).Append('|');
            if (asset is AnimationClip clip)
            {
                AppendClipContent(builder, clip);
                return;
            }
            AppendSerializedContent(builder, asset);
        }

        private static void AppendClipContent(StringBuilder builder, AnimationClip clip)
        {
            builder.Append("length=")
                .Append(clip.length.ToString("R", CultureInfo.InvariantCulture))
                .Append("|legacy=").Append(clip.legacy ? '1' : '0').Append('|');
            var floatBindings = AnimationUtility.GetCurveBindings(clip)
                .OrderBy(binding => binding.path, StringComparer.Ordinal)
                .ThenBy(binding => binding.type?.FullName ?? string.Empty, StringComparer.Ordinal)
                .ThenBy(binding => binding.propertyName, StringComparer.Ordinal);
            foreach (var binding in floatBindings)
            {
                builder.Append(binding.path).Append('>')
                    .Append(binding.type?.FullName ?? string.Empty).Append('>')
                    .Append(binding.propertyName).Append('=');
                var curve = AnimationUtility.GetEditorCurve(clip, binding);
                if (curve == null)
                {
                    builder.Append("null;");
                    continue;
                }
                foreach (var key in curve.keys)
                    builder.Append(key.time.ToString("R", CultureInfo.InvariantCulture)).Append(',')
                        .Append(key.value.ToString("R", CultureInfo.InvariantCulture)).Append(',')
                        .Append(key.inTangent.ToString("R", CultureInfo.InvariantCulture)).Append(',')
                        .Append(key.outTangent.ToString("R", CultureInfo.InvariantCulture)).Append(',')
                        .Append(key.inWeight.ToString("R", CultureInfo.InvariantCulture)).Append(',')
                        .Append(key.outWeight.ToString("R", CultureInfo.InvariantCulture)).Append(',')
                        .Append((int)key.weightedMode).Append(';');
            }
            var objectBindings = AnimationUtility.GetObjectReferenceCurveBindings(clip)
                .OrderBy(binding => binding.path, StringComparer.Ordinal)
                .ThenBy(binding => binding.type?.FullName ?? string.Empty, StringComparer.Ordinal)
                .ThenBy(binding => binding.propertyName, StringComparer.Ordinal);
            foreach (var binding in objectBindings)
            {
                builder.Append(binding.path).Append('>')
                    .Append(binding.type?.FullName ?? string.Empty).Append('>')
                    .Append(binding.propertyName).Append('=');
                var curve = AnimationUtility.GetObjectReferenceCurve(clip, binding);
                if (curve == null)
                {
                    builder.Append("null;");
                    continue;
                }
                foreach (var key in curve)
                    builder.Append(key.time.ToString("R", CultureInfo.InvariantCulture)).Append(',')
                        .Append(key.value ? key.value.GetInstanceID().ToString() : "0").Append(',')
                        .Append(key.value ? AssetPath(key.value) : string.Empty).Append(';');
            }
        }

        private static void AppendSerializedContent(StringBuilder builder, Object asset)
        {
            SerializedObject serialized;
            try { serialized = new SerializedObject(asset); }
            catch (Exception)
            {
                builder.Append("unserializable;");
                return;
            }
            try
            {
                using (serialized)
                {
                    var property = serialized.GetIterator();
                    while (property.Next(true))
                    {
                        if (property.propertyPath == "m_LocalEulerAnglesHint") continue;
                        builder.Append(property.propertyPath).Append('=');
                        AppendPropertyValue(builder, property);
                        builder.Append(';');
                    }
                }
            }
            catch (Exception)
            {
                builder.Append("unreadable;");
            }
        }

        private static void AppendPropertyValue(StringBuilder builder, SerializedProperty property)
        {
            switch (property.propertyType)
            {
                case SerializedPropertyType.Integer:
                case SerializedPropertyType.LayerMask:
                case SerializedPropertyType.ArraySize:
                case SerializedPropertyType.Character:
                    builder.Append(property.longValue);
                    break;
                case SerializedPropertyType.Boolean:
                    builder.Append(property.boolValue ? '1' : '0');
                    break;
                case SerializedPropertyType.Float:
                    builder.Append(property.doubleValue.ToString("R", CultureInfo.InvariantCulture));
                    break;
                case SerializedPropertyType.String:
                    builder.Append(property.stringValue);
                    break;
                case SerializedPropertyType.Enum:
                    builder.Append(property.intValue);
                    break;
                case SerializedPropertyType.Vector2:
                    var vector2Value = property.vector2Value;
                    builder.Append(vector2Value.x.ToString("R", CultureInfo.InvariantCulture)).Append(',')
                        .Append(vector2Value.y.ToString("R", CultureInfo.InvariantCulture));
                    break;
                case SerializedPropertyType.Vector3:
                    builder.Append(Vector(property.vector3Value));
                    break;
                case SerializedPropertyType.Vector4:
                    var vector4 = property.vector4Value;
                    builder.Append(vector4.x.ToString("R", CultureInfo.InvariantCulture)).Append(',')
                        .Append(vector4.y.ToString("R", CultureInfo.InvariantCulture)).Append(',')
                        .Append(vector4.z.ToString("R", CultureInfo.InvariantCulture)).Append(',')
                        .Append(vector4.w.ToString("R", CultureInfo.InvariantCulture));
                    break;
                case SerializedPropertyType.Quaternion:
                    var rotation = property.quaternionValue;
                    builder.Append(rotation.x.ToString("R", CultureInfo.InvariantCulture)).Append(',')
                        .Append(rotation.y.ToString("R", CultureInfo.InvariantCulture)).Append(',')
                        .Append(rotation.z.ToString("R", CultureInfo.InvariantCulture)).Append(',')
                        .Append(rotation.w.ToString("R", CultureInfo.InvariantCulture));
                    break;
                case SerializedPropertyType.Color:
                    var color = property.colorValue;
                    builder.Append(color.r.ToString("R", CultureInfo.InvariantCulture)).Append(',')
                        .Append(color.g.ToString("R", CultureInfo.InvariantCulture)).Append(',')
                        .Append(color.b.ToString("R", CultureInfo.InvariantCulture)).Append(',')
                        .Append(color.a.ToString("R", CultureInfo.InvariantCulture));
                    break;
                case SerializedPropertyType.Rect:
                    var rect = property.rectValue;
                    builder.Append(rect.x.ToString("R", CultureInfo.InvariantCulture)).Append(',')
                        .Append(rect.y.ToString("R", CultureInfo.InvariantCulture)).Append(',')
                        .Append(rect.width.ToString("R", CultureInfo.InvariantCulture)).Append(',')
                        .Append(rect.height.ToString("R", CultureInfo.InvariantCulture));
                    break;
                case SerializedPropertyType.Bounds:
                    var bounds = property.boundsValue;
                    builder.Append(Vector(bounds.center)).Append(',').Append(Vector(bounds.size));
                    break;
                case SerializedPropertyType.Vector2Int:
                    var vector2 = property.vector2IntValue;
                    builder.Append(vector2.x).Append(',').Append(vector2.y);
                    break;
                case SerializedPropertyType.Vector3Int:
                    var vector3 = property.vector3IntValue;
                    builder.Append(vector3.x).Append(',').Append(vector3.y).Append(',')
                        .Append(vector3.z);
                    break;
                case SerializedPropertyType.AnimationCurve:
                    var curve = property.animationCurveValue;
                    if (curve == null)
                    {
                        builder.Append("null");
                        break;
                    }
                    foreach (var key in curve.keys)
                        builder.Append(key.time.ToString("R", CultureInfo.InvariantCulture)).Append(',')
                            .Append(key.value.ToString("R", CultureInfo.InvariantCulture)).Append(',')
                            .Append(key.inTangent.ToString("R", CultureInfo.InvariantCulture)).Append(',')
                            .Append(key.outTangent.ToString("R", CultureInfo.InvariantCulture)).Append(';');
                    break;
                case SerializedPropertyType.ObjectReference:
                    var value = property.objectReferenceValue;
                    builder.Append(value ? value.GetInstanceID().ToString() : "0")
                        .Append('@').Append(AssetPath(value));
                    break;
            }
        }

        private static string Vector(Vector3 value) =>
            value.x.ToString("R", CultureInfo.InvariantCulture) + "," +
            value.y.ToString("R", CultureInfo.InvariantCulture) + "," +
            value.z.ToString("R", CultureInfo.InvariantCulture);

        internal static VrmExportOptions CloneOptionsWithPreviewMeta(GameObject avatar,
            VrmExportOptions exportOptions, VrmSpecVersion version)
        {
            var options = JsonUtility.FromJson<VrmExportOptions>(JsonUtility.ToJson(exportOptions));
            options.vrmVersion = version;
            if (string.IsNullOrWhiteSpace(options.title))
                options.title = "Preview";
            if (string.IsNullOrWhiteSpace(options.author))
                options.author = "Preview";
            if (string.IsNullOrWhiteSpace(options.version))
                options.version = "1.0";
            if (options.avatarPermission != "onlyAuthor" &&
                options.avatarPermission != "onlySeparatelyLicensedPerson" &&
                options.avatarPermission != "everyone")
                options.avatarPermission = "onlyAuthor";
            if (options.commercialUsage != "personalNonProfit" &&
                options.commercialUsage != "personalProfit" &&
                options.commercialUsage != "corporation")
                options.commercialUsage = "personalNonProfit";
            if (options.modification != "prohibited" &&
                options.modification != "allowModification" &&
                options.modification != "allowModificationRedistribution")
                options.modification = "prohibited";
            return options;
        }

        internal static byte[] BuildBytesForTests(GameObject avatar, VrmExportOptions options,
            VrmSpecVersion version, string absolutePath) =>
            BuildBytes(avatar, options, version, absolutePath);

        internal static PreviewVrmBuildJob CreateJobForTests(GameObject avatar,
            VrmExportOptions options, VrmSpecVersion version, string absolutePath) =>
            new StagedPreviewBuildJob(avatar, options, version, absolutePath, true);

        private static byte[] Build(PreviewVrmBuildRequest request)
        {
            var avatar = source;
            var options = sourceOptions;
            if (!avatar || options == null)
                throw new InvalidOperationException(
                    "プレビュー用のアバターが設定されていません。");
            if (!string.Equals(sourceKey, request.Key, StringComparison.Ordinal))
                throw new InvalidOperationException("プレビュー要求が更新されています。");
            return BuildBytes(avatar, options, request.VrmVersion, request.FilePath);
        }

        private static PreviewVrmBuildJob BuildJob(PreviewVrmBuildRequest request)
        {
            var avatar = source;
            var options = sourceOptions;
            if (!avatar || options == null)
                throw new InvalidOperationException(
                    "プレビュー用のアバターが設定されていません。");
            if (!string.Equals(sourceKey, request.Key, StringComparison.Ordinal))
                throw new InvalidOperationException("プレビュー要求が更新されています。");
            return new StagedPreviewBuildJob(avatar, options, request.VrmVersion, request.FilePath, false);
        }

        private static byte[] BuildBytes(GameObject avatar, VrmExportOptions exportOptions,
            VrmSpecVersion version, string absolutePath)
        {
            var job = new StagedPreviewBuildJob(avatar, exportOptions, version, absolutePath, true);
            try
            {
                while (!job.Step(double.MaxValue)) { }
                if (job.Failure != null)
                    ExceptionDispatchInfo.Capture(job.Failure).Throw();
                var bytes = job.Bytes;
                if (bytes == null || bytes.Length == 0)
                    throw new InvalidDataException("プレビュー用 VRM を生成できませんでした。");
                return bytes;
            }
            finally
            {
                job.Dispose();
            }
        }

        private static void Tick()
        {
            try
            {
                PreviewVrmCache.Shared.Tick();
            }
            catch (Exception exception)
            {
                Debug.LogWarning("Avatar Transmute: preview cache tick failed: " +
                    exception.GetBaseException().Message);
            }
        }

        private static void Shutdown()
        {
            ReleaseSource(null);
            try { PreviewVrmCache.Shared.Clear(); }
            catch (Exception) { }
        }

        /// <summary>
        /// Runs the production staged export one step at a time. The GLB build request is
        /// consumed exactly like <see cref="VrmExporter.RunSynchronously"/> does, but the write
        /// step is never executed and the iterator is stopped when the bytes are complete.
        /// </summary>
        private sealed class StagedPreviewBuildJob : PreviewVrmBuildJob
        {
            private readonly GameObject avatar;
            private readonly AvatarReport appearance = new AvatarReport();
            private readonly VrmExportStagedState state = new VrmExportStagedState();
            private readonly string absolutePath;
            private VrmExportOptions options;
            private AvatarTransmuteApi.PreparedNdmfInput preparedNdmf;
            private GameObject prepared;
            private IEnumerator<VrmExportStep> iterator;
            private bool initialized;
            private byte[] bytes;
            private Exception failure;
            private float progress;
            private bool complete;
            private bool canceled;
            private bool disposed;
            private VrmExportGlbRequest pendingGlb;
            private Task<GlbBuildResult> glbTask;
            private CancellationTokenSource glbCancellation;

            internal StagedPreviewBuildJob(GameObject avatar, VrmExportOptions exportOptions,
                VrmSpecVersion version, string absolutePath, bool requireNoExistingFile)
            {
                this.avatar = avatar ? avatar : throw new ArgumentNullException(nameof(avatar));
                if (exportOptions == null)
                    throw new ArgumentNullException(nameof(exportOptions));
                if (!Path.IsPathRooted(absolutePath) ||
                    !absolutePath.EndsWith(".vrm", StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException("絶対パスの.vrmファイルを指定してください。",
                        nameof(absolutePath));
                if (requireNoExistingFile && File.Exists(absolutePath))
                    throw new IOException("既存ファイルを上書きしません: " + absolutePath);
                this.absolutePath = absolutePath;
                options = CloneOptionsWithPreviewMeta(avatar, exportOptions, version);
                // Keep the cheap non-NDMF path synchronous (existing preview contract); defer NDMF
                // baking to Step so it can be driven slice by slice by the preview cache.
                if (!NeedsNdmfPreparation(avatar, options)) Initialize();
            }

            private static bool NeedsNdmfPreparation(GameObject avatar, VrmExportOptions options) =>
                avatar && AvatarTransmuteApi.AppliesExternalNdmf(avatar, options);

            private void Initialize()
            {
                initialized = true;
                var requested = options;
                preparedNdmf = AvatarTransmuteApi.PrepareConditionalNdmf(avatar, requested.ndmfPcPlatform,
                    requested.autoBakeModularAvatar, requested.materialRules,
                    default(CancellationToken), requested.optimizationMethod, false, requested);
                options = AvatarTransmuteApi.ForPreparedInput(avatar, preparedNdmf, requested);
                if (preparedNdmf.temporary)
                    NdmfReferenceGuard.Check(avatar, preparedNdmf.input,
                        NdmfReferenceGuard.ExportReferences(options), preparedNdmf.modularAvatar);
                var input = preparedNdmf.input;
                prepared = VrcInitialState.PrepareWithOptions(input, options.applyVrcInitialState, appearance,
                    options, true, preparedNdmf.outfitApplication?.applied);
                var root = prepared ?? input;
                iterator = VrmExporter.ExportStaged(root, options, absolutePath, appearance,
                    null, null, null, state, false);
            }

            internal override float Progress => Mathf.Clamp01(progress);
            internal override byte[] Bytes => bytes;
            internal override Exception Failure => failure;
            internal override bool IsComplete => complete || disposed;

            internal override bool Step(double budgetSeconds)
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                try { return StepCore(budgetSeconds); }
                finally { RecordStep(watch.Elapsed.TotalMilliseconds); }
            }

            private bool StepCore(double budgetSeconds)
            {
                if (complete || disposed) return true;
                if (canceled) { FailCanceled(); return true; }
                if (!initialized)
                {
                    try { Initialize(); }
                    catch (Exception exception)
                    {
                        failure = exception;
                        complete = true;
                        return true;
                    }
                }
                if (canceled) { FailCanceled(); return true; }
                // A GLB build started in an earlier slice owns the iterator's current step.
                // Do not call MoveNext until its result has been assigned.
                if (pendingGlb != null) return PollGlb();

                var watch = System.Diagnostics.Stopwatch.StartNew();
                bool first = true;
                while (first || watch.Elapsed.TotalSeconds < budgetSeconds)
                {
                    first = false;
                    if (canceled) { FailCanceled(); return true; }

                    bool moved;
                    try
                    {
                        moved = iterator.MoveNext();
                    }
                    catch (Exception exception)
                    {
                        failure = exception;
                        complete = true;
                        return true;
                    }

                    if (!moved)
                    {
                        complete = true;
                        if (state.BuildCompleted && state.Bytes != null)
                        {
                            bytes = state.Bytes;
                            progress = 1f;
                        }
                        else
                        {
                            failure = new InvalidDataException(
                                "プレビュー用 VRM を生成できませんでした。");
                        }
                        return true;
                    }

                    var step = iterator.Current;
                    if (step?.Fraction.HasValue == true) progress = Mathf.Max(progress, step.Fraction.Value);

                    if (step?.Payload is VrmExportGlbRequest glb)
                    {
                        // GlbBuildSnapshot.Build is pure managed data work (JObject, byte[],
                        // Task<byte[]> only; no Unity API). Offload it so cancellation and input
                        // can be handled between slices instead of blocking a whole frame.
                        StartGlb(glb);
                        return PollGlb();
                    }

                    if (step?.Payload is VrmExportWriteRequest)
                    {
                        // Never execute the production write step; the cache owns the file.
                        bytes = state.Bytes;
                        progress = 1f;
                        complete = true;
                        return true;
                    }

                    if (state.BuildCompleted && state.Bytes != null)
                    {
                        bytes = state.Bytes;
                        progress = 1f;
                        complete = true;
                        return true;
                    }
                }
                return false;
            }

            private void StartGlb(VrmExportGlbRequest glb)
            {
                pendingGlb = glb;
                glbCancellation = new CancellationTokenSource();
                var token = glbCancellation.Token;
                var snapshot = glb.Snapshot;
                var started = System.Diagnostics.Stopwatch.StartNew();
                glbTask = Task.Run(() =>
                {
                    try { return snapshot.Build(token); }
                    finally { RecordGlbBuild(started.Elapsed.TotalMilliseconds); }
                }, token);
            }

            private bool PollGlb()
            {
                if (glbTask == null) return false;
                if (canceled) { FailCanceled(); return true; }
                if (!glbTask.IsCompleted) return false;
                try
                {
                    pendingGlb.Result = glbTask.GetAwaiter().GetResult();
                }
                catch (OperationCanceledException) when (glbCancellation != null &&
                    glbCancellation.IsCancellationRequested)
                {
                    FailCanceled();
                    return true;
                }
                catch (Exception exception)
                {
                    failure = exception;
                    complete = true;
                    return true;
                }
                finally
                {
                    CancelGlb();
                }
                progress = Mathf.Max(progress, 0.9f);
                return false;
            }

            private void FailCanceled()
            {
                CancelGlb();
                complete = true;
                failure = new OperationCanceledException("プレビュー生成をキャンセルしました。");
            }

            private void CancelGlb()
            {
                var source = glbCancellation;
                glbCancellation = null;
                glbTask = null;
                pendingGlb = null;
                if (source == null) return;
                try { source.Cancel(); }
                catch (ObjectDisposedException) { }
                try { source.Dispose(); }
                catch (ObjectDisposedException) { }
            }

            private static void RecordStep(double milliseconds)
            {
                lock (TimingGate) lastStepMilliseconds = milliseconds;
            }

            private static void RecordGlbBuild(double milliseconds)
            {
                lock (TimingGate)
                {
                    lastGlbBuildMilliseconds = milliseconds;
                    lastGlbBuildThreadId = Thread.CurrentThread.ManagedThreadId;
                    workerBuildCount++;
                }
            }

            internal override void Cancel()
            {
                canceled = true;
                CancelGlb();
            }

            public override void Dispose()
            {
                if (disposed) return;
                disposed = true;
                CancelGlb();
                var target = iterator;
                iterator = null;
                if (target != null)
                {
                    try { target.Dispose(); }
                    catch (Exception exception)
                    {
                        Debug.LogWarning("Avatar Transmute: preview export cleanup failed: " +
                            exception.GetBaseException().Message);
                    }
                }
                var copy = prepared;
                prepared = null;
                if (copy && !ReferenceEquals(copy, avatar))
                {
                    try { Object.DestroyImmediate(copy); }
                    catch (Exception exception)
                    {
                        Debug.LogWarning("Avatar Transmute: preview input cleanup failed: " +
                            exception.GetBaseException().Message);
                    }
                }
                var pendingNdmf = preparedNdmf;
                preparedNdmf = null;
                if (pendingNdmf != null)
                {
                    try { pendingNdmf.Dispose(); }
                    catch (Exception exception)
                    {
                        Debug.LogWarning("Avatar Transmute: preview NDMF cleanup failed: " +
                            exception.GetBaseException().Message);
                    }
                }
            }
        }
    }
}
