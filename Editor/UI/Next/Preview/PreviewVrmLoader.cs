using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace AvatarTransmute
{
    /// <summary>
    /// Loads an exported preview VRM through the installed UniVRM without a compile-time
    /// dependency. The exported file stays the single source of truth for the preview.
    /// </summary>
    internal sealed class PreviewVrmLoader : IPreviewVrmRuntime
    {
        internal const string RootNamePrefix = "Avatar Transmute Preview VRM";
        private const string OwnershipKeyPrefix = "AvatarTransmute.PreviewVrm.";
        private const string OwnershipDomainKeyPrefix = "AvatarTransmute.PreviewVrmDomain.";
        private const string OwnershipSessionKeyPrefix = "AvatarTransmute.PreviewVrmSession.";
        /// <summary>
        /// Legacy test compatibility seam used only by <see cref="LoadWithTaskFactory"/> when an
        /// existing test installs a predicate. Production load paths leave this null and never
        /// scan scenes to guess ownership.
        /// </summary>
        internal static Func<GameObject, bool> UniVrmRootOverrideForTests;
        private const BindingFlags InstanceAll =
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private const BindingFlags StaticPublic = BindingFlags.Static | BindingFlags.Public;
        private const string RuntimeGltfInstanceTypeName = "UniGLTF.RuntimeGltfInstance";

        internal static string CurrentDomainToken { get; private set; } = Guid.NewGuid().ToString("N");

        internal static void RotateDomainTokenForTests()
        {
            CurrentDomainToken = Guid.NewGuid().ToString("N");
        }

        internal PreviewVrmLoader(UniVrmAvailability availability)
        {
            Availability = availability ?? UniVrmAvailability.Detect();
        }

        public UniVrmAvailability Availability { get; }

        public Task<IPreviewVrmInstance> LoadAsync(string path, VrmSpecVersion version,
            CancellationToken cancellationToken) =>
            Task.FromResult(Load(path, version, cancellationToken));

        internal IPreviewVrmInstance Load(string path, VrmSpecVersion version) =>
            Load(path, version, CancellationToken.None);

        internal IPreviewVrmInstance Load(string path, VrmSpecVersion version,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(path))
                throw new ArgumentException("A preview VRM path is required.", nameof(path));
            cancellationToken.ThrowIfCancellationRequested();

            var info = ResolveTypeInfo(Availability, version);
            if (info == null)
                throw new InvalidOperationException(UnavailableMessage(version));
            var loaderType = ResolveRuntimeType(info);
            byte[] bytes = File.ReadAllBytes(path);
            cancellationToken.ThrowIfCancellationRequested();

            if (TryResolveImporterBinding(loaderType, version, out var binding))
            {
                var session = new PreviewVrmLoadSession();
                return LoadWithSession(path, version, cancellationToken, session,
                    activeSession => StartImporterLoad(binding, path, bytes, activeSession),
                    binding.ResolveResultComponent,
                    binding.MethodLabel);
            }

            // Fallback for UniVRM builds whose importer types cannot be resolved by reflection.
            // Never scans scenes or modifies unrelated objects; only accepts synchronous completion
            // with a returned Component. If pending or failing without a result, aborts with an
            // explicit warning/UI message and disposes any late Component when it arrives.
            var method = FindBytesLoader(loaderType, version);
            var fallbackSession = new PreviewVrmLoadSession(isStaticFallback: true);
            return LoadWithSession(path, version, cancellationToken, fallbackSession,
                _ => InvokeStaticLoader(method, loaderType, path, bytes, cancellationToken),
                resultResolver: null,
                methodLabel: method.ToString(),
                isStaticFallback: true);
        }

        internal IPreviewVrmInstance LoadWithTaskFactory(string path, VrmSpecVersion version,
            CancellationToken cancellationToken, Func<Task> taskFactory, string methodLabel = null)
        {
            if (taskFactory == null) throw new ArgumentNullException(nameof(taskFactory));
            var session = new PreviewVrmLoadSession();
            return LoadWithSession(path, version, cancellationToken, session, activeSession =>
            {
                Task task = taskFactory();
                if (UniVrmRootOverrideForTests != null)
                    CaptureTestOverrideRoots(activeSession);
                return task;
            }, resultResolver: null, methodLabel: methodLabel);
        }

        internal IPreviewVrmInstance LoadWithSession(
            string path,
            VrmSpecVersion version,
            CancellationToken cancellationToken,
            PreviewVrmLoadSession session,
            Func<PreviewVrmLoadSession, Task> taskFactory,
            Func<object, Component> resultResolver = null,
            string methodLabel = null,
            bool isStaticFallback = false)
        {
            if (session == null) throw new ArgumentNullException(nameof(session));
            if (taskFactory == null) throw new ArgumentNullException(nameof(taskFactory));
            bool fallback = isStaticFallback || session.IsStaticFallback;
            if (fallback) session.MarkStaticFallback();
            Task task = null;
            GameObject initializedRoot = null;
            bool recordedAnyResult = false;
            bool fallbackWarningLogged = false;
            try
            {
                task = taskFactory(session);
                if (task == null)
                {
                    if (fallback)
                    {
                        Debug.LogWarning(FallbackNoResultLogMessage(methodLabel));
                        fallbackWarningLogged = true;
                        throw new InvalidOperationException(FallbackNoResultUiMessage(methodLabel));
                    }
                    throw new InvalidOperationException("UniVRM did not return a Task: " +
                        (methodLabel ?? "LoadAsync"));
                }
                if (!task.IsCompleted)
                {
                    // Mark only roots explicitly recorded by this session before returning/throwing,
                    // so a domain reload cannot orphan them and unrelated scene objects are untouched.
                    session.MarkPendingAndOwnKnownRoots("Pending");
                    if (fallback)
                    {
                        Debug.LogWarning(FallbackPendingLogMessage(methodLabel));
                        fallbackWarningLogged = true;
                    }
                    PreviewVrmPendingLoads.Track(task, version, cancellationToken,
                        lateResult => DisposeLateComponent(
                            ResolveResultComponent(lateResult, resultResolver) ??
                            (lateResult as Component)),
                        session);
                    if (fallback)
                        throw new InvalidOperationException(FallbackPendingUiMessage(methodLabel));
                    throw new InvalidOperationException(
                        "UniVRM did not complete synchronously with ImmediateCaller: " +
                        (methodLabel ?? "LoadAsync"));
                }
                task.GetAwaiter().GetResult();

                // Record and mark ownership of synchronously returned Components BEFORE checking
                // cancellationToken, so cancellation observed immediately after synchronous success
                // still disposes the created root and resources in the catch block.
                object rawResult = task.GetType().GetProperty("Result")?.GetValue(task, null);
                if (rawResult is Component rawComponent && rawComponent)
                {
                    session.RecordRoot(rawComponent.gameObject);
                    ApplyOwnedMetadata(rawComponent.gameObject, session.SessionId, "Loaded");
                    recordedAnyResult = true;
                }

                var result = ResolveResultComponent(rawResult, resultResolver);
                if (result != null && result.gameObject)
                {
                    session.RecordRoot(result.gameObject);
                    ApplyOwnedMetadata(result.gameObject, session.SessionId, "Loaded");
                    recordedAnyResult = true;
                }

                cancellationToken.ThrowIfCancellationRequested();

                if (result == null)
                {
                    if (fallback)
                    {
                        Debug.LogWarning(FallbackNoResultLogMessage(methodLabel));
                        fallbackWarningLogged = true;
                        throw new InvalidOperationException(FallbackNoResultUiMessage(methodLabel));
                    }
                    throw new InvalidOperationException("UniVRM returned no runtime component: " +
                        (methodLabel ?? "LoadAsync"));
                }

                // Ownership of imported assets has transferred to RuntimeGltfInstance; release the
                // importer and GltfData now (mirroring `using` in UniVRM's loaders).
                session.DisposeImporterResources();

                initializedRoot = result.gameObject;
                var loaded = InitializeLoaded(result, version, path, session.SessionId);
                session.CompleteWithoutDisposing(initializedRoot);
                return loaded;
            }
            catch (Exception exception)
            {
                if (task == null || task.IsCompleted)
                    session.DisposeAll(initializedRoot);
                if (fallback && !fallbackWarningLogged && !recordedAnyResult &&
                    !session.HasExplicitRootsProvider)
                {
                    Debug.LogWarning(FallbackFailureLogMessage(methodLabel, exception));
                    throw new InvalidOperationException(
                        FallbackFailureUiMessage(methodLabel, exception.GetBaseException().Message));
                }
                throw;
            }
        }

        internal static string FallbackPendingLogMessage(string methodLabel) =>
            "Avatar Transmute: fallback UniVRM static loader (" +
            (string.IsNullOrEmpty(methodLabel) ? "LoadBytesAsync" : methodLabel) +
            ") did not complete synchronously; preview was aborted. Any late returned Component will be disposed, " +
            "but without an explicit importer hook, partial scene objects created without a result cannot be guaranteed to be recovered.";

        internal static string FallbackPendingUiMessage(string methodLabel) =>
            "この UniVRM 版は直接バインド非対応のフォールバック経路（" +
            (string.IsNullOrEmpty(methodLabel) ? "LoadBytesAsync" : methodLabel) +
            "）で同期完了しなかったためプレビューを中止しました。結果が後から届いた場合は自動破棄されますが、結果を返さない生成物の回収は保証できません。";

        internal static string FallbackNoResultLogMessage(string methodLabel) =>
            "Avatar Transmute: fallback UniVRM static loader (" +
            (string.IsNullOrEmpty(methodLabel) ? "LoadBytesAsync" : methodLabel) +
            ") ended without returning a Component; because this UniVRM build has no explicit importer hook, " +
            "partial scene objects created before termination cannot be guaranteed to be recovered.";

        internal static string FallbackNoResultUiMessage(string methodLabel) =>
            "この UniVRM 版は直接バインド非対応のフォールバック経路（" +
            (string.IsNullOrEmpty(methodLabel) ? "LoadBytesAsync" : methodLabel) +
            "）で結果を返さず終了したためプレビューを中止しました。明示参照がないため、失敗前に生成された一時オブジェクトの回収は保証できません。";

        internal static string FallbackFailureLogMessage(string methodLabel, Exception exception) =>
            "Avatar Transmute: fallback UniVRM static loader (" +
            (string.IsNullOrEmpty(methodLabel) ? "LoadBytesAsync" : methodLabel) +
            ") failed without returning a Component (" +
            (exception?.GetBaseException().Message ?? "unknown error") +
            "); because this UniVRM build has no explicit importer hook, partial scene objects created before failure cannot be guaranteed to be recovered.";

        internal static string FallbackFailureUiMessage(string methodLabel, string reason) =>
            "この UniVRM 版のフォールバック経路（" +
            (string.IsNullOrEmpty(methodLabel) ? "LoadBytesAsync" : methodLabel) +
            "）が失敗しました（" +
            (string.IsNullOrEmpty(reason) ? "不明なエラー" : reason) +
            "）。明示参照がないため、失敗前に生成された一時オブジェクトの回収は保証できません。";

        /// <summary>
        /// Completes a load whose root UniVRM has already produced. Ownership is recorded at this
        /// generation point, before any check that can throw: a name prefix plus HideAndDontSave
        /// makes the root visible to the startup sweep, and the SessionState record proves it is
        /// ours rather than a user object that happens to share the prefix. Everything that
        /// follows generation is covered by one disposal path, so a failed hand-off never leaves
        /// an owned root waiting for the next domain reload.
        /// </summary>
        internal IPreviewVrmInstance InitializeLoaded(Component result, VrmSpecVersion version,
            string path, string sessionId = null)
        {
            if (result == null)
                throw new InvalidOperationException("UniVRM returned no runtime component.");

            var root = result.gameObject;
            try
            {
                root.name = RootNamePrefix + " " +
                    (version == VrmSpecVersion.Vrm0 ? "VRM0" : "VRM1") + " " +
                    Path.GetFileNameWithoutExtension(path ?? string.Empty);
                SetHideAndDontSaveRecursive(root);
                MarkOwned(root, sessionId);
                bool vrm10 = result.GetType().FullName == "UniVRM10.Vrm10Instance";
                if (version == VrmSpecVersion.Vrm1 && !vrm10)
                    throw new InvalidOperationException(
                        "The loaded file is not VRM 1.0: " + result.GetType().FullName);
                if (version == VrmSpecVersion.Vrm0 && vrm10)
                    throw new InvalidOperationException(
                        "The loaded file is not VRM 0.x: " + result.GetType().FullName);

                var showMeshes = result.GetType().GetMethod("ShowMeshes", InstanceAll);
                if (showMeshes != null)
                {
                    showMeshes.Invoke(result, null);
                }
                else
                {
                    var gltfInstance = FindRuntimeGltfInstance(root);
                    gltfInstance?.GetType().GetMethod("ShowMeshes", InstanceAll)
                        ?.Invoke(gltfInstance, null);
                }

                string springError;
                var stepper = SpringStepper.Create(result, version, root, out springError);
                if (stepper == null)
                    throw new InvalidOperationException(
                        "UniVRM の揺れ物ランタイムを初期化できませんでした: " + springError);

                return new LoadedPreviewVrm(root, result, stepper, version,
                    CaptureResourcesSafe(root));
            }
            catch
            {
                // Ownership was already recorded above. Release it here instead of relying on
                // a later startup sweep, which may only run after a reload of a new domain.
                DisposeLoaded(root, result, CaptureResourcesSafe(root), version);
                throw;
            }
        }

        internal static UniVrmTypeInfo ResolveTypeInfo(UniVrmAvailability availability,
            VrmSpecVersion version) =>
            version == VrmSpecVersion.Vrm0
                ? availability?.Vrm0Utility
                : availability?.Vrm1Loader;

        internal static string UnavailableMessage(VrmSpecVersion version) =>
            version == VrmSpecVersion.Vrm0
                ? "VRM 0.x を読み込める UniVRM (VRM.VrmUtility) が見つかりません。"
                : "VRM 1.0 を読み込める UniVRM (UniVRM10.Vrm10) が見つかりません。";

        internal static string Describe(UniVrmTypeInfo info)
        {
            if (info == null) return string.Empty;
            string text = info.AssemblyName;
            if (!string.IsNullOrEmpty(info.DisplayVersion)) text += " " + info.DisplayVersion;
            if (!string.IsNullOrEmpty(info.PackageName) && !string.IsNullOrEmpty(info.PackageVersion))
                text += " · " + info.PackageName + " " + info.PackageVersion;
            return text;
        }

        internal static bool IsBundled(UniVrmTypeInfo info) => info != null && !info.FromVrmcPackage;

        private static Type ResolveRuntimeType(UniVrmTypeInfo info)
        {
            var assemblies = AppDomain.CurrentDomain.GetAssemblies();
            var own = assemblies.FirstOrDefault(assembly =>
                string.Equals(assembly.GetName().Name, info.AssemblyName, StringComparison.Ordinal));
            var type = own?.GetType(info.TypeName, false);
            if (type != null) return type;
            foreach (var assembly in assemblies)
            {
                try
                {
                    type = assembly.GetType(info.TypeName, false);
                    if (type != null) return type;
                }
                catch (Exception)
                {
                }
            }
            throw new InvalidOperationException("UniVRM の型が見つかりません: " + info.TypeName);
        }

        internal static bool TryResolveImporterBinding(UniVrmAvailability availability,
            VrmSpecVersion version, out UniVrmImporterBinding binding)
        {
            binding = null;
            var info = ResolveTypeInfo(availability, version);
            if (info == null) return false;
            Type loaderType;
            try { loaderType = ResolveRuntimeType(info); }
            catch (Exception) { return false; }
            return TryResolveImporterBinding(loaderType, version, out binding);
        }

        internal static bool TryResolveImporterBinding(Type loaderType, VrmSpecVersion version,
            out UniVrmImporterBinding binding)
        {
            binding = null;
            if (loaderType == null) return false;

            var loaderAssembly = loaderType.Assembly;
            string importerTypeName = version == VrmSpecVersion.Vrm0
                ? "VRM.VRMImporterContext"
                : "UniVRM10.Vrm10Importer";
            string vrmDataTypeName = version == VrmSpecVersion.Vrm0
                ? "VRM.VRMData"
                : "UniVRM10.Vrm10Data";

            var importerType = loaderAssembly.GetType(importerTypeName, false);
            if (importerType == null) return false;

            Type importerContextType = FindBaseType(importerType, "UniGLTF.ImporterContext");
            if (importerContextType == null) return false;
            var uniGltfAssembly = importerContextType.Assembly;

            var importerCtor = FindImporterConstructor(importerType, vrmDataTypeName);
            if (importerCtor == null) return false;

            var vrmDataType = importerCtor.GetParameters()[0].ParameterType;

            Type vrm10InstanceType = null;
            if (version == VrmSpecVersion.Vrm1)
            {
                vrm10InstanceType = FindVrm10InstanceType(loaderType, importerType);
                if (vrm10InstanceType == null) return false;
            }

            ConstructorInfo vrm0DataCtor = null;
            MethodInfo vrm10DataParse = null;
            Type gltfDataType;
            if (version == VrmSpecVersion.Vrm0)
            {
                vrm0DataCtor = FindSingleParamConstructorByFullName(vrmDataType, "UniGLTF.GltfData");
                if (vrm0DataCtor == null) return false;
                gltfDataType = vrm0DataCtor.GetParameters()[0].ParameterType;
            }
            else
            {
                vrm10DataParse = FindStaticMethodBySingleParamFullName(
                    vrmDataType, "Parse", "UniGLTF.GltfData", vrmDataType);
                if (vrm10DataParse == null) return false;
                gltfDataType = vrm10DataParse.GetParameters()[0].ParameterType;
            }

            var contextGltfDataType = FindGltfDataTypeOnImporterContext(importerContextType);
            if (contextGltfDataType != null && contextGltfDataType != gltfDataType)
                return false;

            if (!TryFindGlbLowLevelParser(gltfDataType, uniGltfAssembly,
                out var parserType, out var parserCtor, out var parserParseMethod))
                return false;

            var loadAsyncMethod = FindImporterLoadAsync(importerType);
            if (loadAsyncMethod == null) return false;
            var awaitCallerType = loadAsyncMethod.GetParameters()[0].ParameterType;

            var immediateCallerType = FindImmediateCallerOrNull(awaitCallerType, uniGltfAssembly);
            if (immediateCallerType == null || immediateCallerType.GetConstructor(Type.EmptyTypes) == null)
                return false;

            var rootField = importerContextType.GetField("Root", InstanceAll);
            if (rootField == null || rootField.FieldType != typeof(GameObject)) return false;

            var nodesField = importerContextType.GetField("Nodes", InstanceAll);
            if (nodesField != null && !typeof(IEnumerable).IsAssignableFrom(nodesField.FieldType))
                nodesField = null;

            var settingsType = FindParameterTypeByFullName(importerCtor, "UniGLTF.ImporterContextSettings")
                ?? FindConstructorParameterTypeByFullName(importerContextType, "UniGLTF.ImporterContextSettings")
                ?? uniGltfAssembly.GetType("UniGLTF.ImporterContextSettings", false);
            var settingsCtor = FindSettingsConstructor(settingsType);

            Type springRuntimeType = null;
            if (version == VrmSpecVersion.Vrm1)
            {
                var springParam = importerCtor.GetParameters()
                    .FirstOrDefault(p => string.Equals(p.ParameterType.FullName,
                        "UniVRM10.IVrm10SpringBoneRuntime", StringComparison.Ordinal));
                if (springParam != null)
                {
                    springRuntimeType = FindSpringRuntimeOrNull(springParam.ParameterType, loaderType);
                    if (springRuntimeType == null ||
                        springRuntimeType.GetConstructor(Type.EmptyTypes) == null)
                        return false;
                }
            }

            binding = new UniVrmImporterBinding(
                version, loaderType, importerType, importerContextType,
                parserType, parserCtor, parserParseMethod,
                gltfDataType, vrmDataType, vrm0DataCtor, vrm10DataParse, vrm10InstanceType,
                settingsType, settingsCtor, importerCtor, loadAsyncMethod,
                awaitCallerType, immediateCallerType, springRuntimeType, rootField, nodesField);
            return true;
        }

        private static Task StartImporterLoad(UniVrmImporterBinding binding, string path,
            byte[] bytes, PreviewVrmLoadSession session)
        {
            string parseName = string.IsNullOrWhiteSpace(path) ? Guid.NewGuid().ToString("N") : path;
            object parser = InvokeConstructor(binding.ParserConstructor, new object[] { parseName, bytes });
            object gltfData = InvokeMethod(binding.ParserParseMethod, parser, null);
            if (gltfData == null)
                throw new InvalidOperationException("UniGLTF.GlbLowLevelParser.Parse returned null.");
            session.AddDisposable(gltfData as IDisposable);

            object vrmData;
            if (binding.Version == VrmSpecVersion.Vrm0)
            {
                vrmData = InvokeConstructor(binding.Vrm0DataConstructor, new[] { gltfData });
            }
            else
            {
                vrmData = InvokeMethod(binding.Vrm10DataParseMethod, null, new[] { gltfData });
                if (vrmData == null)
                    throw new InvalidOperationException("The loaded file is not VRM 1.0.");
            }

            object[] importerArgs = BuildImporterArguments(binding, vrmData);
            object importer = InvokeConstructor(binding.ImporterConstructor, importerArgs);
            session.AddDisposable(importer as IDisposable);
            session.SetImporterRootsProvider(() =>
                ExtractImporterRoots(importer, binding.RootField, binding.NodesField));

            object immediateCaller = Activator.CreateInstance(binding.ImmediateCallerType);
            Func<string, IDisposable> measureTime = session.OnImporterStage;
            return InvokeMethod(binding.LoadAsyncMethod, importer,
                new[] { immediateCaller, (object)measureTime }) as Task;
        }

        private static Task InvokeStaticLoader(MethodInfo method, Type loaderType, string path,
            byte[] bytes, CancellationToken cancellationToken) =>
            InvokeMethod(method, null, BuildLoaderArguments(method, loaderType, path, bytes,
                cancellationToken)) as Task;

        private static object InvokeConstructor(ConstructorInfo ctor, object[] args)
        {
            try { return ctor.Invoke(args); }
            catch (TargetInvocationException exception) when (exception.InnerException != null)
            {
                ExceptionDispatchInfo.Capture(exception.InnerException).Throw();
                throw;
            }
        }

        private static object InvokeMethod(MethodInfo method, object target, object[] args)
        {
            try { return method.Invoke(target, args); }
            catch (TargetInvocationException exception) when (exception.InnerException != null)
            {
                ExceptionDispatchInfo.Capture(exception.InnerException).Throw();
                throw;
            }
        }

        private static Type FindBaseType(Type type, string fullName)
        {
            for (var current = type; current != null; current = current.BaseType)
            {
                if (string.Equals(current.FullName, fullName, StringComparison.Ordinal))
                    return current;
            }
            return null;
        }

        private static MethodInfo FindImporterLoadAsync(Type importerType)
        {
            foreach (var method in importerType.GetMethods(BindingFlags.Instance | BindingFlags.Public))
            {
                if (method.Name != "LoadAsync" || !typeof(Task).IsAssignableFrom(method.ReturnType))
                    continue;
                var parameters = method.GetParameters();
                if (parameters.Length == 2 &&
                    string.Equals(parameters[0].ParameterType.FullName, "UniGLTF.IAwaitCaller",
                        StringComparison.Ordinal) &&
                    parameters[1].ParameterType == typeof(Func<string, IDisposable>))
                    return method;
            }
            return null;
        }

        private static Type FindVrm10InstanceType(Type loaderType, Type importerType)
        {
            if (loaderType != null)
            {
                foreach (var method in loaderType.GetMethods(StaticPublic))
                {
                    var returnType = method.ReturnType;
                    if (returnType == null || !returnType.IsGenericType ||
                        returnType.GetGenericTypeDefinition() != typeof(Task<>))
                        continue;
                    var resultType = returnType.GetGenericArguments()[0];
                    if (string.Equals(resultType.FullName, "UniVRM10.Vrm10Instance",
                        StringComparison.Ordinal))
                        return resultType;
                }
            }
            return importerType?.Assembly.GetType("UniVRM10.Vrm10Instance", false)
                ?? loaderType?.Assembly.GetType("UniVRM10.Vrm10Instance", false);
        }

        private static ConstructorInfo FindSingleParamConstructorByFullName(Type type,
            string paramFullName)
        {
            if (type == null) return null;
            foreach (var ctor in type.GetConstructors(BindingFlags.Instance | BindingFlags.Public))
            {
                var parameters = ctor.GetParameters();
                if (parameters.Length == 1 &&
                    string.Equals(parameters[0].ParameterType.FullName, paramFullName,
                        StringComparison.Ordinal))
                    return ctor;
            }
            return null;
        }

        private static MethodInfo FindStaticMethodBySingleParamFullName(Type type, string methodName,
            string paramFullName, Type expectedReturnAssignableTo)
        {
            if (type == null) return null;
            foreach (var method in type.GetMethods(StaticPublic))
            {
                if (method.Name != methodName) continue;
                var parameters = method.GetParameters();
                if (parameters.Length == 1 &&
                    string.Equals(parameters[0].ParameterType.FullName, paramFullName,
                        StringComparison.Ordinal) &&
                    (expectedReturnAssignableTo == null ||
                        expectedReturnAssignableTo.IsAssignableFrom(method.ReturnType)))
                    return method;
            }
            return null;
        }

        private static Type FindGltfDataTypeOnImporterContext(Type importerContextType)
        {
            if (importerContextType == null) return null;
            var dataProp = importerContextType.GetProperty("Data", InstanceAll);
            if (dataProp != null && string.Equals(dataProp.PropertyType.FullName, "UniGLTF.GltfData",
                StringComparison.Ordinal))
                return dataProp.PropertyType;
            return FindConstructorParameterTypeByFullName(importerContextType, "UniGLTF.GltfData");
        }

        private static Type FindParameterTypeByFullName(MethodBase method, string typeFullName)
        {
            if (method == null) return null;
            foreach (var parameter in method.GetParameters())
            {
                if (string.Equals(parameter.ParameterType.FullName, typeFullName,
                    StringComparison.Ordinal))
                    return parameter.ParameterType;
            }
            return null;
        }

        private static Type FindConstructorParameterTypeByFullName(Type type, string typeFullName)
        {
            if (type == null) return null;
            foreach (var ctor in type.GetConstructors(BindingFlags.Instance | BindingFlags.Public))
            {
                var match = FindParameterTypeByFullName(ctor, typeFullName);
                if (match != null) return match;
            }
            return null;
        }

        private static bool TryFindGlbLowLevelParser(Type gltfDataType, Assembly uniGltfAssembly,
            out Type parserType, out ConstructorInfo parserCtor, out MethodInfo parserParseMethod)
        {
            parserType = null;
            parserCtor = null;
            parserParseMethod = null;
            if (gltfDataType == null) return false;

            if (TryMatchGlbLowLevelParser(gltfDataType.Assembly, gltfDataType,
                out parserType, out parserCtor, out parserParseMethod))
                return true;
            if (uniGltfAssembly != null && uniGltfAssembly != gltfDataType.Assembly &&
                TryMatchGlbLowLevelParser(uniGltfAssembly, gltfDataType,
                    out parserType, out parserCtor, out parserParseMethod))
                return true;
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (assembly == gltfDataType.Assembly || assembly == uniGltfAssembly)
                    continue;
                if (TryMatchGlbLowLevelParser(assembly, gltfDataType,
                    out parserType, out parserCtor, out parserParseMethod))
                    return true;
            }
            return false;
        }

        private static bool TryMatchGlbLowLevelParser(Assembly assembly, Type gltfDataType,
            out Type parserType, out ConstructorInfo parserCtor, out MethodInfo parserParseMethod)
        {
            parserType = null;
            parserCtor = null;
            parserParseMethod = null;
            if (assembly == null) return false;
            try
            {
                var candidate = assembly.GetType("UniGLTF.GlbLowLevelParser", false);
                if (candidate == null) return false;
                var ctor = candidate.GetConstructor(new[] { typeof(string), typeof(byte[]) });
                var parse = candidate.GetMethod("Parse", BindingFlags.Instance | BindingFlags.Public,
                    null, Type.EmptyTypes, null);
                if (ctor == null || parse == null || !gltfDataType.IsAssignableFrom(parse.ReturnType))
                    return false;
                parserType = candidate;
                parserCtor = ctor;
                parserParseMethod = parse;
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static ConstructorInfo FindSettingsConstructor(Type settingsType)
        {
            if (settingsType == null) return null;
            foreach (var ctor in settingsType.GetConstructors(BindingFlags.Instance | BindingFlags.Public))
            {
                var parameters = ctor.GetParameters();
                if (parameters.Length < 1 || parameters[0].ParameterType != typeof(bool)) continue;
                bool ok = true;
                for (int i = 1; i < parameters.Length; i++)
                {
                    if (!parameters[i].HasDefaultValue && !parameters[i].ParameterType.IsValueType)
                    {
                        ok = false;
                        break;
                    }
                }
                if (ok) return ctor;
            }
            return null;
        }

        private static ConstructorInfo FindImporterConstructor(Type importerType,
            string vrmDataTypeFullName)
        {
            foreach (var ctor in importerType.GetConstructors(BindingFlags.Instance | BindingFlags.Public))
            {
                var parameters = ctor.GetParameters();
                if (parameters.Length < 1 ||
                    !string.Equals(parameters[0].ParameterType.FullName, vrmDataTypeFullName,
                        StringComparison.Ordinal))
                    continue;
                bool ok = true;
                for (int i = 1; i < parameters.Length; i++)
                {
                    var p = parameters[i];
                    if (p.HasDefaultValue) continue;
                    if ((p.Name == "useControlRig" || p.Name == "isAssetImport") &&
                        p.ParameterType == typeof(bool))
                        continue;
                    if (string.Equals(p.ParameterType.FullName, "UniVRM10.IVrm10SpringBoneRuntime",
                            StringComparison.Ordinal) ||
                        string.Equals(p.ParameterType.FullName, "UniGLTF.ImporterContextSettings",
                            StringComparison.Ordinal))
                        continue;
                    ok = false;
                    break;
                }
                if (ok) return ctor;
            }
            return null;
        }

        private static object[] BuildImporterArguments(UniVrmImporterBinding binding, object vrmData)
        {
            var parameters = binding.ImporterConstructor.GetParameters();
            var arguments = new object[parameters.Length];
            for (int i = 0; i < parameters.Length; i++)
            {
                var parameter = parameters[i];
                var type = parameter.ParameterType;
                if (i == 0 && type == binding.VrmDataType)
                    arguments[i] = vrmData;
                else if (binding.SettingsType != null && type == binding.SettingsType &&
                    binding.Version == VrmSpecVersion.Vrm0 && binding.SettingsConstructor != null)
                    arguments[i] = CreateImporterSettings(binding.SettingsConstructor, loadAnimation: false);
                else if (parameter.Name == "useControlRig" && type == typeof(bool))
                    arguments[i] = false;
                else if (parameter.Name == "isAssetImport" && type == typeof(bool))
                    arguments[i] = false;
                else if (string.Equals(type.FullName, "UniVRM10.IVrm10SpringBoneRuntime",
                    StringComparison.Ordinal) && binding.SpringRuntimeType != null)
                    arguments[i] = Activator.CreateInstance(binding.SpringRuntimeType);
                else
                    arguments[i] = ResolveDefaultParameterValue(parameter);
            }
            return arguments;
        }

        private static object CreateImporterSettings(ConstructorInfo ctor, bool loadAnimation)
        {
            var parameters = ctor.GetParameters();
            var arguments = new object[parameters.Length];
            for (int i = 0; i < parameters.Length; i++)
            {
                var parameter = parameters[i];
                if (i == 0 && parameter.ParameterType == typeof(bool))
                    arguments[i] = loadAnimation;
                else
                    arguments[i] = ResolveDefaultParameterValue(parameter);
            }
            return InvokeConstructor(ctor, arguments);
        }

        private static object ResolveDefaultParameterValue(ParameterInfo parameter)
        {
            var type = parameter.ParameterType;
            if (parameter.HasDefaultValue && parameter.DefaultValue != DBNull.Value &&
                parameter.DefaultValue != Missing.Value)
            {
                object value = parameter.DefaultValue;
                if (type.IsEnum && value != null && value.GetType() != type)
                    return Enum.ToObject(type, value);
                return value;
            }
            return type.IsValueType ? Activator.CreateInstance(type) : null;
        }

        private static IEnumerable<GameObject> ExtractImporterRoots(object importer,
            FieldInfo rootField, FieldInfo nodesField)
        {
            if (importer == null) yield break;
            GameObject root = null;
            if (rootField != null)
            {
                try { root = rootField.GetValue(importer) as GameObject; }
                catch (Exception) { }
            }
            if (root) yield return root;

            if (nodesField == null) yield break;
            IEnumerable nodes = null;
            try { nodes = nodesField.GetValue(importer) as IEnumerable; }
            catch (Exception) { }
            if (nodes == null) yield break;
            foreach (var item in nodes)
            {
                var transform = item as Transform;
                if (!transform) continue;
                if (transform.parent == null && transform.gameObject)
                    yield return transform.gameObject;
            }
        }

        private static Component ResolveResultComponent(object rawResult,
            Func<object, Component> resolver)
        {
            if (rawResult == null) return null;
            return resolver != null ? resolver(rawResult) : rawResult as Component;
        }

        private static Component FindRuntimeGltfInstance(GameObject root)
        {
            if (!root) return null;
            return root.GetComponentsInChildren<Component>(true)
                .FirstOrDefault(candidate => candidate &&
                    string.Equals(candidate.GetType().FullName, RuntimeGltfInstanceTypeName,
                        StringComparison.Ordinal));
        }

        private static MethodInfo FindBytesLoader(Type loader, VrmSpecVersion version)
        {
            bool bytesFirst = version == VrmSpecVersion.Vrm1;
            foreach (var method in loader.GetMethods(StaticPublic))
            {
                if (method.Name != "LoadBytesAsync" ||
                    !typeof(Task).IsAssignableFrom(method.ReturnType)) continue;
                var parameters = method.GetParameters();
                if (bytesFirst)
                {
                    if (parameters.Length >= 1 && parameters[0].ParameterType == typeof(byte[]))
                        return method;
                }
                else if (parameters.Length >= 2 && parameters[0].ParameterType == typeof(string) &&
                    parameters[1].ParameterType == typeof(byte[]))
                    return method;
            }
            throw new MissingMethodException(loader.FullName, "LoadBytesAsync");
        }

        private static object[] BuildLoaderArguments(MethodInfo method, Type loaderType, string path,
            byte[] bytes, CancellationToken cancellationToken)
        {
            var parameters = method.GetParameters();
            var arguments = new object[parameters.Length];
            for (int i = 0; i < parameters.Length; i++)
            {
                var parameter = parameters[i];
                var type = parameter.ParameterType;
                if (type == typeof(byte[])) arguments[i] = bytes;
                else if (type == typeof(string)) arguments[i] = path;
                else if (type == typeof(CancellationToken)) arguments[i] = cancellationToken;
                else if (type.Name == "IAwaitCaller")
                    arguments[i] = Activator.CreateInstance(FindImmediateCaller(type));
                else if (type.Name == "IVrm10SpringBoneRuntime")
                    arguments[i] = Activator.CreateInstance(FindSpringRuntime(type, loaderType));
                else if (parameter.Name == "canLoadVrm0X") arguments[i] = false;
                else if (parameter.Name == "showMeshes") arguments[i] = true;
                else if (parameter.Name == "loadAnimation") arguments[i] = false;
                else if (type.Name == "ControlRigGenerationOption")
                    arguments[i] = Enum.Parse(type, "None");
                else arguments[i] = ResolveDefaultParameterValue(parameter);
            }
            return arguments;
        }

        private static Type FindImmediateCallerOrNull(Type awaitCallerType,
            Assembly importerContextAssembly = null)
        {
            if (awaitCallerType == null) return null;
            if (TryGetAssignableParameterlessType(awaitCallerType.Assembly,
                "UniGLTF.ImmediateCaller", awaitCallerType, out var type))
                return type;
            if (importerContextAssembly != null &&
                importerContextAssembly != awaitCallerType.Assembly &&
                TryGetAssignableParameterlessType(importerContextAssembly,
                    "UniGLTF.ImmediateCaller", awaitCallerType, out type))
                return type;
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (assembly == awaitCallerType.Assembly || assembly == importerContextAssembly)
                    continue;
                if (TryGetAssignableParameterlessType(assembly, "UniGLTF.ImmediateCaller",
                    awaitCallerType, out type))
                    return type;
            }
            return null;
        }

        private static Type FindImmediateCaller(Type awaitCallerType)
        {
            var type = FindImmediateCallerOrNull(awaitCallerType);
            if (type != null) return type;
            throw new InvalidOperationException("UniGLTF.ImmediateCaller for " +
                (awaitCallerType?.Assembly.GetName().Name ?? "(null)") + " was not found.");
        }

        private static Type FindSpringRuntimeOrNull(Type interfaceType, Type loaderType)
        {
            if (interfaceType == null) return null;
            var loaderAssembly = loaderType?.Assembly;
            if (TryGetAssignableParameterlessType(interfaceType.Assembly,
                "UniVRM10.Vrm10FastSpringboneRuntimeStandalone", interfaceType, out var type))
                return type;
            if (loaderAssembly != null && loaderAssembly != interfaceType.Assembly &&
                TryGetAssignableParameterlessType(loaderAssembly,
                    "UniVRM10.Vrm10FastSpringboneRuntimeStandalone", interfaceType, out type))
                return type;
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (assembly == interfaceType.Assembly || assembly == loaderAssembly)
                    continue;
                if (TryGetAssignableParameterlessType(assembly,
                    "UniVRM10.Vrm10FastSpringboneRuntimeStandalone", interfaceType, out type))
                    return type;
            }
            return null;
        }

        private static bool TryGetAssignableParameterlessType(Assembly assembly,
            string typeFullName, Type assignableTo, out Type result)
        {
            result = null;
            if (assembly == null || assignableTo == null) return false;
            try
            {
                var candidate = assembly.GetType(typeFullName, false);
                if (candidate != null && assignableTo.IsAssignableFrom(candidate) &&
                    candidate.GetConstructor(Type.EmptyTypes) != null)
                {
                    result = candidate;
                    return true;
                }
            }
            catch (Exception)
            {
            }
            return false;
        }

        private static Type FindSpringRuntime(Type interfaceType, Type loaderType)
        {
            var type = FindSpringRuntimeOrNull(interfaceType, loaderType);
            if (type != null) return type;
            throw new InvalidOperationException(
                "UniVRM10.Vrm10FastSpringboneRuntimeStandalone was not found for " +
                interfaceType.Assembly.GetName().Name + ".");
        }

        internal static Object[] CaptureResources(GameObject root)
        {
            if (!root) return Array.Empty<Object>();
            var objects = new List<Object>();
            var seen = new HashSet<Object>();
            var component = root.GetComponentsInChildren<Component>(true)
                .FirstOrDefault(candidate => candidate &&
                    candidate.GetType().FullName == "UniGLTF.RuntimeGltfInstance");
            if (component != null)
            {
                var property = component.GetType().GetProperty("RuntimeResources", InstanceAll);
                var entries = property?.GetValue(component, null) as IEnumerable;
                if (entries != null)
                {
                    foreach (var entry in entries)
                    {
                        if (entry == null) continue;
                        var type = entry.GetType();
                        var value = type.GetProperty("Item2", InstanceAll)?.GetValue(entry, null) ??
                            type.GetField("Item2", InstanceAll)?.GetValue(entry);
                        AddInMemoryResource(value as Object, seen, objects);
                    }
                }
            }
            CollectHierarchyInMemoryResources(root, seen, objects);
            return objects.ToArray();
        }

        private static void CollectHierarchyInMemoryResources(GameObject root,
            HashSet<Object> seen, List<Object> objects)
        {
            foreach (var filter in root.GetComponentsInChildren<MeshFilter>(true))
            {
                if (filter) AddInMemoryResource(filter.sharedMesh, seen, objects);
            }
            foreach (var skinned in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (skinned) AddInMemoryResource(skinned.sharedMesh, seen, objects);
            }
            foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
            {
                if (!renderer) continue;
                var materials = renderer.sharedMaterials;
                if (materials == null) continue;
                foreach (var material in materials)
                {
                    if (!material) continue;
                    AddInMemoryResource(material, seen, objects);
                    string[] textureNames = material.GetTexturePropertyNames();
                    if (textureNames != null)
                    {
                        foreach (var propName in textureNames)
                        {
                            if (string.IsNullOrEmpty(propName)) continue;
                            AddInMemoryResource(material.GetTexture(propName), seen, objects);
                        }
                    }
                    if (material.HasProperty("_MainTex"))
                        AddInMemoryResource(material.mainTexture, seen, objects);
                }
            }
        }

        private static void AddInMemoryResource(Object item, HashSet<Object> seen,
            List<Object> objects)
        {
            if (!item || EditorUtility.IsPersistent(item)) return;
            if (!string.IsNullOrEmpty(AssetDatabase.GetAssetPath(item))) return;
            if (seen.Add(item)) objects.Add(item);
        }

        /// <summary>
        /// P0 disposal order for edit mode: runtime first, then the captured Unity resources,
        /// then the root, and finally unused asset unloading. Every step is isolated so one
        /// failing step cannot skip the rest.
        /// </summary>
        private static void DisposeTree(GameObject root, Component instance, Object[] resources)
        {
            bool disposedRuntime = false;
            if (instance != null)
            {
                var dispose = instance.GetType().GetMethod("DisposeRuntime", InstanceAll);
                if (dispose != null)
                {
                    disposedRuntime = true;
                    try { dispose.Invoke(instance, null); }
                    catch (Exception exception)
                    {
                        Debug.LogWarning("Avatar Transmute: DisposeRuntime failed: " +
                            exception.GetBaseException().Message);
                    }
                }
            }
            if (!disposedRuntime && root)
                DisposeRuntimeComponentsSafe(root);
            if (resources != null)
            {
                foreach (var resource in resources)
                {
                    if (!resource || EditorUtility.IsPersistent(resource)) continue;
                    try { Object.DestroyImmediate(resource); }
                    catch (Exception exception)
                    {
                        Debug.LogWarning("Avatar Transmute: preview resource cleanup failed: " +
                            exception.GetBaseException().Message);
                    }
                }
            }
            if (root)
            {
                try { UnmarkOwned(root.GetInstanceID()); }
                catch (Exception) { }
                try
                {
                    SetHideAndDontSaveRecursive(root);
                    Object.DestroyImmediate(root);
                }
                catch (Exception exception)
                {
                    Debug.LogWarning("Avatar Transmute: preview root cleanup failed: " +
                        exception.GetBaseException().Message);
                }
            }
            if (!Application.isPlaying)
                ScheduleUnusedAssetUnload();
        }

        private static bool unusedAssetUnloadScheduled;

        private static void ScheduleUnusedAssetUnload()
        {
            if (unusedAssetUnloadScheduled) return;
            unusedAssetUnloadScheduled = true;
            EditorApplication.delayCall += () =>
            {
                unusedAssetUnloadScheduled = false;
                if (Application.isPlaying) return;
                try { Resources.UnloadUnusedAssets(); }
                catch (Exception exception)
                {
                    Debug.LogWarning("Avatar Transmute: preview asset unload failed: " +
                        exception.GetBaseException().Message);
                }
            };
        }

        private static void DisposeLoaded(GameObject root, Component instance, Object[] resources,
            VrmSpecVersion version) => DisposeTree(root, instance, resources);

        /// <summary>
        /// Registers a preview root as owned by this tool. SessionState records the instanceID,
        /// domain token, and sessionId across domain reloads without attaching an Editor
        /// MonoBehaviour or saving anything into scenes or assets, so startup cleanup can prove
        /// ownership strictly together with the name prefix and HideAndDontSave flags.
        /// </summary>
        internal static void MarkOwned(GameObject root, string sessionId = null)
        {
            if (!root) return;
            int instanceId = root.GetInstanceID();
            string resolvedSessionId = string.IsNullOrEmpty(sessionId)
                ? PreviewVrmPendingLoads.NewSessionId()
                : sessionId;
            SessionState.SetBool(OwnershipKeyFor(instanceId), true);
            SessionState.SetString(OwnershipDomainKeyFor(instanceId), CurrentDomainToken);
            SessionState.SetString(OwnershipSessionKeyFor(instanceId), resolvedSessionId);
        }

        /// <summary>
        /// Marks a root produced by a load that finished after its caller gave up. Startup
        /// cleanup recognises the name prefix, HideAndDontSave flag, and SessionState record
        /// just like a normal preview root, so a reload during the hand-off cannot orphan it.
        /// </summary>
        internal static void MarkLateRoot(Component result, string sessionId = null)
        {
            if (result == null) return;
            var root = result.gameObject;
            if (!root) return;
            if (!root.name.StartsWith(RootNamePrefix, StringComparison.Ordinal))
                root.name = RootNamePrefix + " Late " + root.name;
            SetHideAndDontSaveRecursive(root);
            MarkOwned(root, sessionId);
        }

        internal static void UnmarkOwned(int instanceId)
        {
            SessionState.EraseBool(OwnershipKeyFor(instanceId));
            SessionState.EraseString(OwnershipDomainKeyFor(instanceId));
            SessionState.EraseString(OwnershipSessionKeyFor(instanceId));
        }

        internal static bool IsOwnedForTests(GameObject root) => IsOwned(root);

        /// <summary>Test seam: ownership records survive a domain reload, unlike the root itself.</summary>
        internal static bool IsOwnedForTests(int instanceId) =>
            SessionState.GetBool(OwnershipKeyFor(instanceId), false);

        internal static string GetOwnedSessionIdForTests(GameObject root) =>
            root && IsOwned(root) ? GetOwnedSessionId(root.GetInstanceID()) : string.Empty;

        private static string OwnershipKeyFor(int instanceId) =>
            OwnershipKeyPrefix + instanceId.ToString();

        private static string OwnershipDomainKeyFor(int instanceId) =>
            OwnershipDomainKeyPrefix + instanceId.ToString();

        private static string OwnershipSessionKeyFor(int instanceId) =>
            OwnershipSessionKeyPrefix + instanceId.ToString();

        private static string GetOwnedSessionId(int instanceId) =>
            SessionState.GetString(OwnershipSessionKeyFor(instanceId), string.Empty);

        private static bool IsOwned(GameObject root)
        {
            if (!root) return false;
            int instanceId = root.GetInstanceID();
            return (root.hideFlags & HideFlags.HideAndDontSave) == HideFlags.HideAndDontSave &&
                root.name.StartsWith(RootNamePrefix, StringComparison.Ordinal) &&
                SessionState.GetBool(OwnershipKeyFor(instanceId), false) &&
                !string.IsNullOrEmpty(GetOwnedSessionId(instanceId));
        }

        private static bool IsOrphanedFromPreviousDomain(GameObject root)
        {
            if (!IsOwned(root)) return false;
            string domain = SessionState.GetString(OwnershipDomainKeyFor(root.GetInstanceID()),
                string.Empty);
            return !string.Equals(domain, CurrentDomainToken, StringComparison.Ordinal);
        }

        /// <summary>Test seam for the common disposal routine.</summary>
        internal static void DisposeForTests(GameObject root, Component instance,
            Object[] resources) => DisposeTree(root, instance, resources);

        [InitializeOnLoadMethod]
        private static void InitializeCleanupHooks()
        {
            AssemblyReloadEvents.afterAssemblyReload -= CleanupOrphanedRoots;
            AssemblyReloadEvents.afterAssemblyReload += CleanupOrphanedRoots;
            CleanupOrphanedRoots();
        }

        /// <summary>
        /// Cleans up preview roots that belong to a previous domain (survived a domain reload).
        /// Never touches active previews in the current domain or any unowned scene object.
        /// </summary>
        internal static void CleanupOrphanedRoots() => CleanupRoots(orphanedOnly: true);

        /// <summary>
        /// Cleans up all owned preview roots regardless of domain token. Used by explicit test
        /// seams and full sweeps.
        /// </summary>
        internal static void CleanupLeftoverRoots() => CleanupRoots(orphanedOnly: false);

        private static void CleanupRoots(bool orphanedOnly)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) return;
            var roots = Resources.FindObjectsOfTypeAll<GameObject>()
                .Where(root => root && !EditorUtility.IsPersistent(root) &&
                    IsOwned(root) && (!orphanedOnly || IsOrphanedFromPreviousDomain(root)))
                .ToArray();
            if (roots.Length == 0) return;
            foreach (var root in roots)
            {
                if (!root) continue;
                var runtime = root.GetComponentsInChildren<Component>(true)
                    .FirstOrDefault(candidate => candidate &&
                        candidate.GetType().GetMethod("DisposeRuntime", InstanceAll) != null);
                DisposeTree(root, runtime, CaptureResourcesSafe(root));
            }
        }

        internal static void ApplyOwnedMetadata(GameObject root, string sessionId, string tag)
        {
            if (!root) return;
            if (!root.name.StartsWith(RootNamePrefix, StringComparison.Ordinal))
                root.name = RootNamePrefix + " " + (string.IsNullOrEmpty(tag) ? "Pending" : tag) +
                    " " + root.name;
            SetHideAndDontSaveRecursive(root);
            MarkOwned(root, sessionId);
        }

        internal static void DisposeRuntimeComponentsSafe(GameObject root)
        {
            if (!root) return;
            foreach (var candidate in root.GetComponentsInChildren<Component>(true))
            {
                if (!candidate) continue;
                var dispose = candidate.GetType().GetMethod("DisposeRuntime", InstanceAll);
                if (dispose == null) continue;
                try { dispose.Invoke(candidate, null); }
                catch (Exception exception)
                {
                    Debug.LogWarning("Avatar Transmute: DisposeRuntime failed: " +
                        exception.GetBaseException().Message);
                }
            }
        }

        internal static void DisposeTrackedRoot(GameObject root)
        {
            if (!root) return;
            var runtime = root.GetComponentsInChildren<Component>(true)
                .FirstOrDefault(candidate => candidate &&
                    candidate.GetType().GetMethod("DisposeRuntime", InstanceAll) != null);
            DisposeTree(root, runtime, CaptureResourcesSafe(root));
        }

        private static void CaptureTestOverrideRoots(PreviewVrmLoadSession session)
        {
            var predicate = UniVrmRootOverrideForTests;
            if (predicate == null || session == null) return;
            var activeScene = SceneManager.GetActiveScene();
            if (!activeScene.IsValid() || !activeScene.isLoaded) return;
            var roots = activeScene.GetRootGameObjects();
            for (int i = 0; i < roots.Length; i++)
            {
                var root = roots[i];
                if (!root || IsOwned(root)) continue;
                if (predicate(root)) session.RecordRoot(root);
            }
        }

        internal static void DisposeOwnedRootsForSession(string sessionId,
            GameObject excludeRoot = null)
        {
            if (string.IsNullOrEmpty(sessionId)) return;
            var toDispose = Resources.FindObjectsOfTypeAll<GameObject>()
                .Where(root => root && root != excludeRoot && !EditorUtility.IsPersistent(root) &&
                    IsOwned(root) &&
                    string.Equals(GetOwnedSessionId(root.GetInstanceID()), sessionId,
                        StringComparison.Ordinal))
                .ToArray();
            foreach (var root in toDispose)
            {
                if (!root) continue;
                DisposeTrackedRoot(root);
            }
        }

        private static void SetHideAndDontSaveRecursive(GameObject root)
        {
            if (!root) return;
            foreach (var transform in root.GetComponentsInChildren<Transform>(true))
            {
                if (transform && transform.gameObject)
                    transform.gameObject.hideFlags |= HideFlags.HideAndDontSave;
            }
        }

        /// <summary>Disposes a component that finished loading after its caller gave up.</summary>
        internal static void DisposeLateComponent(Component result)
        {
            if (result == null) return;
            var root = result.gameObject;
            DisposeTree(root, result, root ? CaptureResourcesSafe(root) : Array.Empty<Object>());
        }

        private static Object[] CaptureResourcesSafe(GameObject root)
        {
            try { return CaptureResources(root); }
            catch (Exception exception)
            {
                Debug.LogWarning("Avatar Transmute: could not enumerate preview resources: " +
                    exception.GetBaseException().Message);
                return Array.Empty<Object>();
            }
        }

        private sealed class LoadedPreviewVrm : IPreviewVrmInstance
        {
            private GameObject root;
            private Component component;
            private readonly SpringStepper stepper;
            private Object[] resources;
            private bool disposed;

            internal LoadedPreviewVrm(GameObject root, Component component, SpringStepper stepper,
                VrmSpecVersion version, Object[] resources)
            {
                this.root = root;
                this.component = component;
                this.stepper = stepper;
                Version = version;
                this.resources = resources;
            }

            public GameObject Root => root;
            public Animator Humanoid => root ? root.GetComponentInChildren<Animator>(true) : null;
            public VrmSpecVersion Version { get; }

            public void StepSpringBones(float deltaTime) => stepper?.Step(deltaTime);
            public void ResetSpringBones() => stepper?.Reset();

            public void ApplyExpression(string preset, float weight)
            {
                if (disposed || component == null || string.IsNullOrEmpty(preset)) return;
                try
                {
                    if (Version == VrmSpecVersion.Vrm0) ApplyVrm0Expression(preset, weight);
                    else ApplyVrm1Expression(preset, weight);
                }
                catch (Exception exception)
                {
                    Debug.LogWarning("Avatar Transmute: preview expression failed: " +
                        exception.GetBaseException().Message);
                }
            }

            private void ApplyVrm1Expression(string preset, float weight)
            {
                var runtime = component.GetType().GetProperty("Runtime", InstanceAll)
                    ?.GetValue(component, null);
                var expression = runtime?.GetType().GetProperty("Expression", InstanceAll)
                    ?.GetValue(runtime, null);
                if (expression == null) return;
                var setWeight = expression.GetType().GetMethods(InstanceAll)
                    .FirstOrDefault(method => method.Name == "SetWeight" &&
                        method.GetParameters().Length == 2);
                if (setWeight == null) return;
                var keyType = setWeight.GetParameters()[0].ParameterType;
                var presetType = keyType.Assembly.GetType("UniVRM10.ExpressionPreset", false);
                if (presetType == null) return;
                var create = keyType.GetMethods(StaticPublic)
                    .FirstOrDefault(method => method.Name == "CreateFromPreset" &&
                        method.GetParameters().Length == 1 &&
                        method.GetParameters()[0].ParameterType == presetType);
                if (create == null) return;
                var key = create.Invoke(null, new[] { Enum.Parse(presetType, preset, true) });
                setWeight.Invoke(expression, new[] { key, (object)weight });
                runtime.GetType().GetMethod("Process", Type.EmptyTypes)?.Invoke(runtime, null);
            }

            private void ApplyVrm0Expression(string preset, float weight)
            {
                var proxies = root.GetComponentsInChildren<Component>(true)
                    .Where(candidate => candidate &&
                        candidate.GetType().FullName == "VRM.VRMBlendShapeProxy")
                    .ToArray();
                foreach (var proxy in proxies)
                {
                    var keyType = proxy.GetType().Assembly.GetType("VRM.BlendShapeKey", false);
                    var presetType = proxy.GetType().Assembly.GetType("VRM.BlendShapePreset", false);
                    if (keyType == null || presetType == null) continue;
                    var create = keyType.GetMethods(StaticPublic)
                        .FirstOrDefault(method => method.Name == "CreateFromPreset" &&
                            method.GetParameters().Length == 1 &&
                            method.GetParameters()[0].ParameterType == presetType);
                    var setValue = proxy.GetType().GetMethods(InstanceAll)
                        .FirstOrDefault(method => method.Name == "ImmediatelySetValue" &&
                            method.GetParameters().Length == 2);
                    if (create == null || setValue == null) continue;
                    var key = create.Invoke(null, new[] { Enum.Parse(presetType, preset, true) });
                    setValue.Invoke(proxy, new[] { key, (object)weight });
                    proxy.GetType().GetMethod("Apply", Type.EmptyTypes)?.Invoke(proxy, null);
                }
            }

            public void Dispose()
            {
                if (disposed) return;
                disposed = true;
                var captured = resources;
                resources = null;
                var instance = component;
                var target = root;
                component = null;
                root = null;
                DisposeLoaded(target, instance, captured, Version);
            }
        }
        internal sealed class UniVrmImporterBinding
        {
            internal UniVrmImporterBinding(
                VrmSpecVersion version,
                Type loaderType,
                Type importerType,
                Type importerContextType,
                Type parserType,
                ConstructorInfo parserConstructor,
                MethodInfo parserParseMethod,
                Type gltfDataType,
                Type vrmDataType,
                ConstructorInfo vrm0DataConstructor,
                MethodInfo vrm10DataParseMethod,
                Type vrm10InstanceType,
                Type settingsType,
                ConstructorInfo settingsConstructor,
                ConstructorInfo importerConstructor,
                MethodInfo loadAsyncMethod,
                Type awaitCallerType,
                Type immediateCallerType,
                Type springRuntimeType,
                FieldInfo rootField,
                FieldInfo nodesField)
            {
                Version = version;
                LoaderType = loaderType;
                ImporterType = importerType;
                ImporterContextType = importerContextType;
                ParserType = parserType;
                ParserConstructor = parserConstructor;
                ParserParseMethod = parserParseMethod;
                GltfDataType = gltfDataType;
                VrmDataType = vrmDataType;
                Vrm0DataConstructor = vrm0DataConstructor;
                Vrm10DataParseMethod = vrm10DataParseMethod;
                Vrm10InstanceType = vrm10InstanceType;
                SettingsType = settingsType;
                SettingsConstructor = settingsConstructor;
                ImporterConstructor = importerConstructor;
                LoadAsyncMethod = loadAsyncMethod;
                AwaitCallerType = awaitCallerType;
                ImmediateCallerType = immediateCallerType;
                SpringRuntimeType = springRuntimeType;
                RootField = rootField;
                NodesField = nodesField;
            }

            internal VrmSpecVersion Version { get; }
            internal Type LoaderType { get; }
            internal Type ImporterType { get; }
            internal Type ImporterContextType { get; }
            internal Type ParserType { get; }
            internal ConstructorInfo ParserConstructor { get; }
            internal MethodInfo ParserParseMethod { get; }
            internal Type GltfDataType { get; }
            internal Type VrmDataType { get; }
            internal ConstructorInfo Vrm0DataConstructor { get; }
            internal MethodInfo Vrm10DataParseMethod { get; }
            internal Type Vrm10InstanceType { get; }
            internal Type SettingsType { get; }
            internal ConstructorInfo SettingsConstructor { get; }
            internal ConstructorInfo ImporterConstructor { get; }
            internal MethodInfo LoadAsyncMethod { get; }
            internal Type AwaitCallerType { get; }
            internal Type ImmediateCallerType { get; }
            internal Type SpringRuntimeType { get; }
            internal FieldInfo RootField { get; }
            internal FieldInfo NodesField { get; }
            internal string MethodLabel => ImporterType.FullName + ".LoadAsync";

            internal Component ResolveResultComponent(object rawResult)
            {
                var component = rawResult as Component;
                if (!component) return null;
                if (Version == VrmSpecVersion.Vrm0) return component;
                if (Vrm10InstanceType.IsInstanceOfType(component)) return component;
                return component.gameObject
                    ? component.gameObject.GetComponent(Vrm10InstanceType)
                    : null;
            }
        }
    }

    /// <summary>
    /// Owns the explicit GameObject roots and disposable importer resources produced by a single
    /// preview load attempt. Ownership is recorded directly from the importer or hierarchy hook,
    /// never inferred by diffing scene roots.
    /// </summary>
    internal sealed class PreviewVrmLoadSession
    {
        private readonly object gate = new object();
        private readonly List<GameObject> trackedRoots = new List<GameObject>();
        private readonly HashSet<int> trackedInstanceIds = new HashSet<int>();
        private readonly List<IDisposable> disposables = new List<IDisposable>();
        private Func<IEnumerable<GameObject>> importerRootsProvider;
        private bool isStaticFallback;
        private bool isPending;
        private bool disposed;

        internal PreviewVrmLoadSession(
            string sessionId = null,
            Func<IEnumerable<GameObject>> importerRootsProvider = null,
            bool isStaticFallback = false,
            params IDisposable[] ownedDisposables)
        {
            SessionId = string.IsNullOrEmpty(sessionId)
                ? PreviewVrmPendingLoads.NewSessionId()
                : sessionId;
            this.importerRootsProvider = importerRootsProvider;
            this.isStaticFallback = isStaticFallback;
            if (ownedDisposables != null)
            {
                for (int i = 0; i < ownedDisposables.Length; i++)
                {
                    if (ownedDisposables[i] != null) disposables.Add(ownedDisposables[i]);
                }
            }
        }

        internal string SessionId { get; }
        internal bool IsStaticFallback { get { lock (gate) return isStaticFallback; } }
        internal bool HasExplicitRootsProvider { get { lock (gate) return importerRootsProvider != null; } }
        internal bool IsPending { get { lock (gate) return isPending; } }
        internal bool IsDisposed { get { lock (gate) return disposed; } }

        internal void MarkStaticFallback()
        {
            lock (gate) isStaticFallback = true;
        }

        internal void SetImporterRootsProvider(Func<IEnumerable<GameObject>> provider)
        {
            lock (gate) importerRootsProvider = provider;
        }

        internal void AddDisposable(IDisposable disposable)
        {
            if (disposable == null) return;
            lock (gate)
            {
                if (!disposables.Contains(disposable))
                    disposables.Add(disposable);
            }
        }

        /// <summary>
        /// Records a GameObject explicitly created by this load session. Once the session has
        /// transitioned to pending, newly generated roots are immediately marked owned so a
        /// domain reload can recover them without touching any unrelated object.
        /// </summary>
        internal void RecordRoot(GameObject root)
        {
            if (!root) return;
            bool markNow;
            lock (gate)
            {
                if (!trackedRoots.Contains(root))
                    trackedRoots.Add(root);
                trackedInstanceIds.Add(root.GetInstanceID());
                markNow = isPending && !disposed;
            }
            if (markNow && root.transform.parent == null)
                PreviewVrmLoader.ApplyOwnedMetadata(root, SessionId, "Pending");
        }

        internal void CaptureImporterRoots()
        {
            Func<IEnumerable<GameObject>> provider;
            lock (gate) provider = importerRootsProvider;
            if (provider == null) return;
            IEnumerable<GameObject> roots;
            try { roots = provider(); }
            catch (Exception) { return; }
            if (roots == null) return;
            foreach (var root in roots)
            {
                if (root) RecordRoot(root);
            }
        }

        /// <summary>
        /// Hook passed to <c>UniGLTF.ImporterContext.LoadAsync(IAwaitCaller, Func&lt;string, IDisposable&gt;)</c>.
        /// Captures the importer's <c>Root</c> and unparented <c>Nodes</c> as each stage runs.
        /// </summary>
        internal IDisposable OnImporterStage(string stageName)
        {
            CaptureImporterRoots();
            return new StageScope(this);
        }

        internal void MarkPendingAndOwnKnownRoots(string tag = "Pending")
        {
            lock (gate) isPending = true;
            MarkAllKnownRootsOwned(tag);
        }

        internal void MarkAllKnownRootsOwned(string tag)
        {
            CaptureImporterRoots();
            List<GameObject> snapshot;
            lock (gate) snapshot = new List<GameObject>(trackedRoots);
            for (int i = 0; i < snapshot.Count; i++)
            {
                var root = snapshot[i];
                if (!root) continue;
                if (root.transform.parent != null)
                {
                    PreviewVrmLoader.UnmarkOwned(root.GetInstanceID());
                    continue;
                }
                PreviewVrmLoader.ApplyOwnedMetadata(root, SessionId, tag);
            }
        }

        internal void DisposeImporterResources()
        {
            List<IDisposable> toDispose;
            lock (gate)
            {
                toDispose = new List<IDisposable>(disposables);
                disposables.Clear();
            }
            // LIFO disposal mirrors nested `using` blocks (ImporterContext before GltfData).
            for (int i = toDispose.Count - 1; i >= 0; i--)
            {
                try { toDispose[i].Dispose(); }
                catch (Exception exception)
                {
                    Debug.LogWarning("Avatar Transmute: importer resource disposal failed: " +
                        exception.GetBaseException().Message);
                }
            }
        }

        /// <summary>
        /// Called after synchronous hand-off to <see cref="IPreviewVrmInstance"/> succeeds:
        /// releases the session's references to the handed-off root without destroying it,
        /// while cleaning up any stray unparented roots or remaining importer disposables.
        /// </summary>
        internal void CompleteWithoutDisposing(GameObject handedOffRoot)
        {
            DisposeImporterResources();
            List<GameObject> leftovers;
            lock (gate)
            {
                disposed = true;
                leftovers = new List<GameObject>(trackedRoots);
                trackedRoots.Clear();
                trackedInstanceIds.Clear();
                importerRootsProvider = null;
            }
            for (int i = 0; i < leftovers.Count; i++)
            {
                var root = leftovers[i];
                if (!root || root == handedOffRoot || root.transform.parent != null) continue;
                PreviewVrmLoader.DisposeTrackedRoot(root);
            }
        }

        /// <summary>
        /// Disposes every root explicitly recorded by this session (except an optional already
        /// handled root) together with any remaining importer and GltfData resources.
        /// </summary>
        internal void DisposeAll(GameObject excludeRoot = null)
        {
            CaptureImporterRoots();

            List<GameObject> rootsToDispose;
            List<int> idsToUnmark;
            lock (gate)
            {
                disposed = true;
                rootsToDispose = new List<GameObject>(trackedRoots);
                trackedRoots.Clear();
                idsToUnmark = new List<int>(trackedInstanceIds);
                trackedInstanceIds.Clear();
                importerRootsProvider = null;
            }

            // Free any VRM runtime buffers (for example Vrm10Instance spring runtimes) before
            // tearing down the importer and hierarchy.
            for (int i = 0; i < rootsToDispose.Count; i++)
            {
                var root = rootsToDispose[i];
                if (!root || root == excludeRoot) continue;
                PreviewVrmLoader.DisposeRuntimeComponentsSafe(root);
            }

            DisposeImporterResources();

            // Destroy top-level roots first, then any remaining tracked objects.
            for (int pass = 0; pass < 2; pass++)
            {
                for (int i = 0; i < rootsToDispose.Count; i++)
                {
                    var root = rootsToDispose[i];
                    if (!root || root == excludeRoot) continue;
                    if (pass == 0 && root.transform.parent != null) continue;
                    PreviewVrmLoader.DisposeTrackedRoot(root);
                }
            }

            int excludedId = excludeRoot ? excludeRoot.GetInstanceID() : 0;
            for (int i = 0; i < idsToUnmark.Count; i++)
            {
                if (excludeRoot && idsToUnmark[i] == excludedId) continue;
                PreviewVrmLoader.UnmarkOwned(idsToUnmark[i]);
            }
            PreviewVrmLoader.DisposeOwnedRootsForSession(SessionId, excludeRoot);
        }

        private sealed class StageScope : IDisposable
        {
            private readonly PreviewVrmLoadSession session;
            internal StageScope(PreviewVrmLoadSession session) => this.session = session;
            public void Dispose() => session.CaptureImporterRoots();
        }
    }
}
