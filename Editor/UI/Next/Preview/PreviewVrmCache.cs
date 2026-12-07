using System;
using System.Globalization;
using System.IO;
using System.Threading;
using UnityEditor;
using UnityEngine;

namespace AvatarTransmute
{
    /// <summary>
    /// Description of one preview VRM build. The cache owns the file paths; the injected
    /// builder or build job only produces bytes so the production exporter can be connected
    /// without giving the cache a dependency on <c>Editor/Vrm/</c>.
    /// </summary>
    internal sealed class PreviewVrmBuildRequest
    {
        internal string Key { get; }
        internal string AvatarFingerprint { get; }
        internal string ExportSettingsJson { get; }
        internal int OutputTarget { get; }
        internal VrmSpecVersion VrmVersion { get; }
        internal string FilePath { get; }
        internal string TemporaryFilePath { get; }

        internal PreviewVrmBuildRequest(string key, string avatarFingerprint, string exportSettingsJson,
            int outputTarget, VrmSpecVersion vrmVersion, string filePath, string temporaryFilePath)
        {
            Key = key;
            AvatarFingerprint = avatarFingerprint;
            ExportSettingsJson = exportSettingsJson;
            OutputTarget = outputTarget;
            VrmVersion = vrmVersion;
            FilePath = filePath;
            TemporaryFilePath = temporaryFilePath;
        }
    }

    /// <summary>
    /// Keeps the single preview VRM used internally by the tool. The cache only ever touches
    /// <c>preview.vrm</c> and <c>preview.vrm.tmp</c> directly inside one fixed folder; it never
    /// enumerates the folder, deletes sibling files or removes folders. A key change deletes the
    /// previous preview and notifies loaders immediately, then a debounced rebuild produces the
    /// new file.
    /// <para>
    /// Windows treats <c>Preview.VRM</c> and <c>preview.vrm</c> as the same file, so an
    /// upper-case remnant written by an older build is overwritten by the fixed lowercase name
    /// rather than becoming a second preview. On case-sensitive systems the two names are
    /// distinct, but the cache never enumerates or cleans by name pattern, so a remnant is
    /// simply left alone.
    /// </para>
    /// <para>
    /// This type is for the Unity editor main thread only. <see cref="CaptureMainThread"/> is
    /// invoked by <c>InitializeOnLoad</c>; the constructor and every entry point verify the
    /// calling thread.
    /// </para>
    /// </summary>
    internal sealed class PreviewVrmCache : IDisposable
    {
        internal const string FileName = "preview.vrm";
        internal const string TemporaryFileName = "preview.vrm.tmp";
        internal const double DefaultDebounceSeconds = 0.5;
        internal const double JobSliceSeconds = 0.015;
        internal delegate byte[] BuildVrmCallback(PreviewVrmBuildRequest request);
        internal delegate PreviewVrmBuildJob BuildVrmJobFactory(PreviewVrmBuildRequest request);

        private static readonly object SharedGate = new object();
        private static PreviewVrmCache shared;
        private static BuildVrmCallback sharedBuilder;
        private static BuildVrmJobFactory sharedJobFactory;
        private static int mainThreadId;

        private readonly string folder;
        private readonly BuildVrmCallback build;
        private readonly BuildVrmJobFactory jobFactory;
        private readonly Func<double> clock;
        private readonly double debounceSeconds;
        private string currentKey;
        private string pendingKey;
        private string pendingFingerprint;
        private string pendingSettings;
        private int pendingTarget;
        private double pendingDue;
        private int generation;
        private bool generating;
        private bool disposed;
        private PreviewVrmBuildJob job;
        private int jobGeneration;
        private bool steppingJob;
        private float buildProgress;

        /// <summary>
        /// Validates the folder and records this instance. Production code must use
        /// <see cref="Shared"/>; this constructor is internal only so tests can point the cache
        /// at an isolated folder under the project Temp directory.
        /// </summary>
        private PreviewVrmCache(string folder, BuildVrmCallback build, BuildVrmJobFactory jobFactory,
            Func<double> clock, double debounceSeconds)
        {
            RequireMainThread();
            if (string.IsNullOrWhiteSpace(folder))
                throw new ArgumentException("A preview folder is required.", nameof(folder));
            string normalized;
            try { normalized = NormalizePath(folder); }
            catch (Exception error)
            {
                throw new ArgumentException("The preview folder path is invalid.", nameof(folder), error);
            }
            if (!IsUnderTemp(normalized))
                throw new ArgumentException(
                    "The preview folder must be under the project Temp folder: " + normalized, nameof(folder));
            try { RequireSafeFolder(normalized); }
            catch (Exception error)
            {
                throw new ArgumentException(
                    "The preview folder path contains a reparse point: " + normalized, nameof(folder), error);
            }

            this.folder = normalized;
            this.build = build;
            this.jobFactory = jobFactory;
            if (this.build == null && this.jobFactory == null)
                throw new ArgumentNullException(nameof(build));
            this.clock = clock ?? (() => EditorApplication.timeSinceStartup);
            this.debounceSeconds = Math.Max(0d, debounceSeconds);
        }

        /// <summary>
        /// The single product instance for <see cref="DefaultFolder"/>. The preview UI attaches
        /// its exporter with <see cref="SetSharedBuilder"/>; until then a build fails with a
        /// clear error instead of silently doing nothing.
        /// </summary>
        internal static PreviewVrmCache Shared
        {
            get
            {
                RequireMainThread();
                lock (SharedGate)
                {
                    if (shared == null || shared.disposed)
                        shared = new PreviewVrmCache(DefaultFolder, BuildForShared, BuildJobForShared,
                            null, DefaultDebounceSeconds);
                    return shared;
                }
            }
        }

        /// <summary>
        /// Test-only entry point. The folder must still be a strict descendant of the project
        /// Temp folder, and the instance only ever touches the same two fixed file names there.
        /// </summary>
        internal static PreviewVrmCache CreateForTests(string testFolder, BuildVrmCallback build,
            Func<double> clock = null, double debounceSeconds = DefaultDebounceSeconds,
            BuildVrmJobFactory jobFactory = null) =>
            new PreviewVrmCache(testFolder, build, jobFactory, clock, debounceSeconds);

        internal static void SetSharedBuilder(BuildVrmCallback build)
        {
            RequireMainThread();
            lock (SharedGate) sharedBuilder = build ?? throw new ArgumentNullException(nameof(build));
        }

        internal static void SetSharedJobFactory(BuildVrmJobFactory factory)
        {
            RequireMainThread();
            lock (SharedGate) sharedJobFactory = factory;
        }

        private static byte[] BuildForShared(PreviewVrmBuildRequest request)
        {
            BuildVrmCallback builder;
            lock (SharedGate) builder = sharedBuilder;
            if (builder == null)
                throw new InvalidOperationException(
                    "No preview VRM builder is connected; call PreviewVrmCache.SetSharedBuilder first.");
            return builder(request);
        }

        private static PreviewVrmBuildJob BuildJobForShared(PreviewVrmBuildRequest request)
        {
            BuildVrmJobFactory factory;
            lock (SharedGate) factory = sharedJobFactory;
            return factory?.Invoke(request);
        }

        /// <summary>Project root and Temp root, as seen by the running editor.</summary>
        internal static string ProjectRoot => Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
        internal static string TempRoot => Path.GetFullPath(Path.Combine(ProjectRoot, "Temp"));

        /// <summary><c>&lt;Project&gt;/Temp/AvatarTransmute/Preview</c>; Unity removes Temp on quit.</summary>
        internal static string DefaultFolder => Path.GetFullPath(Path.Combine(
            TempRoot, "AvatarTransmute", "Preview"));

        private static string NormalizePath(string path) =>
            Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        /// <summary>
        /// True only for a strict descendant of <see cref="TempRoot"/>. The comparison is
        /// ordinal so a case-sensitive file system cannot alias a sibling <c>temp</c> folder
        /// into the real <c>Temp</c> tree; on Windows both spellings are the same directory.
        /// </summary>
        internal static bool IsUnderTemp(string candidate)
        {
            if (string.IsNullOrWhiteSpace(candidate)) return false;
            string full;
            try { full = NormalizePath(candidate); }
            catch (Exception) { return false; }
            return full.StartsWith(PrefixOf(TempRoot), StringComparison.Ordinal);
        }

        private static string PrefixOf(string path) =>
            NormalizePath(path) + Path.DirectorySeparatorChar;

        /// <summary>
        /// Verifies, immediately before a file operation, that the fixed folder is inside Temp
        /// and that neither it nor any component between Temp and it is a junction or symbolic
        /// link. Missing components are fine; they are created later as plain directories.
        /// </summary>
        private static void RequireSafeFolder(string fullFolder)
        {
            if (!IsUnderTemp(fullFolder))
                throw new IOException(
                    "Refusing to use a preview folder outside the project Temp folder: '" + fullFolder + "'.");

            string temp = NormalizePath(TempRoot);
            string full = NormalizePath(fullFolder);
            string tempPrefix = temp + Path.DirectorySeparatorChar;
            if (!full.StartsWith(tempPrefix, StringComparison.Ordinal))
                throw new IOException(
                    "Refusing to use a preview folder outside the project Temp folder: '" + full + "'.");

            RequirePlainPath(temp);
            string remainder = full.Substring(tempPrefix.Length);
            char[] separators = { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar };
            string current = temp;
            foreach (string segment in remainder.Split(separators, StringSplitOptions.RemoveEmptyEntries))
            {
                current = Path.Combine(current, segment);
                RequirePlainPath(current);
            }
        }

        /// <summary>Rejects an existing path that is a reparse point (or cannot be inspected).</summary>
        private static void RequirePlainPath(string path)
        {
            FileAttributes attributes;
            try { attributes = File.GetAttributes(path); }
            catch (FileNotFoundException) { return; }
            catch (DirectoryNotFoundException) { return; }
            catch (Exception error)
            {
                throw new IOException("Could not inspect the preview path '" + path + "': " +
                    error.Message, error);
            }
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("The preview path contains a reparse point and is refused: '" +
                    path + "'.");
        }

        /// <summary>Rejects a target file that is a reparse point or a directory.</summary>
        private static void RequirePlainFile(string path)
        {
            FileAttributes attributes;
            try { attributes = File.GetAttributes(path); }
            catch (FileNotFoundException) { return; }
            catch (DirectoryNotFoundException) { return; }
            catch (Exception error)
            {
                throw new IOException("Could not inspect the preview file '" + path + "': " +
                    error.Message, error);
            }
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Refusing to touch a reparse point: '" + path + "'.");
            if ((attributes & FileAttributes.Directory) != 0)
                throw new IOException("The preview file path is a directory: '" + path + "'.");
        }

        internal string Folder => folder;
        internal string FilePath => Path.Combine(folder, FileName);
        internal string TemporaryFilePath => Path.Combine(folder, TemporaryFileName);
        internal string CurrentKey => currentKey;
        internal string PendingKey => pendingKey;
        internal bool HasFile => File.Exists(FilePath);
        internal bool HasPending => pendingKey != null;
        internal bool IsGenerating => generating || job != null;
        internal float BuildProgress => buildProgress;
        internal string LastError { get; private set; }

        /// <summary>Raised when a key change removed the loaded file; discard loaded instances.</summary>
        internal event Action<string> Invalidated;
        internal event Action<string> Generated;
        internal event Action<string, Exception> Failed;

        /// <summary>
        /// Test seam for observing the file-state boundaries of the replacement. Stages are
        /// "before-temporary-write" and "before-move"; production leaves it null.
        /// </summary>
        internal static Action<string> WriteStageObserver;

        /// <summary>The cache key: avatar fingerprint, export settings JSON and output target/version.</summary>
        internal static string BuildKey(string avatarFingerprint, string exportSettingsJson, int outputTarget) =>
            (avatarFingerprint ?? string.Empty) + "\n" + (exportSettingsJson ?? string.Empty) + "\n" +
            outputTarget.ToString(CultureInfo.InvariantCulture);

        /// <summary>
        /// 0 = general VRM 1.0, 1 = general VRM 0.x, 2 = cluster VRM 1.0, 3 = cluster VRM 0.x.
        /// The cluster target keeps the selected VRM version instead of forcing VRM 1.0.
        /// </summary>
        internal static VrmSpecVersion VersionForTarget(int outputTarget) =>
            outputTarget == 1 || outputTarget == 3 ? VrmSpecVersion.Vrm0 : VrmSpecVersion.Vrm1;

        /// <summary>Records the editor main thread; called on load and by test setup.</summary>
        [InitializeOnLoadMethod]
        internal static void CaptureMainThread()
        {
            mainThreadId = Thread.CurrentThread.ManagedThreadId;
        }

        private static void RequireMainThread()
        {
            int expected = mainThreadId;
            if (expected == 0)
            {
                // InitializeOnLoad has not run yet in this host. Pin the first caller so the
                // type still refuses every other thread for the rest of the process.
                expected = Thread.CurrentThread.ManagedThreadId;
                mainThreadId = expected;
            }
            if (Thread.CurrentThread.ManagedThreadId != expected)
                throw new InvalidOperationException(
                    "PreviewVrmCache may only be used from the Unity editor main thread.");
        }

        private void ThrowIfDisposed()
        {
            if (disposed) throw new ObjectDisposedException(nameof(PreviewVrmCache));
        }

        /// <summary>
        /// Schedules a build for avatar fingerprint + export settings JSON + output version.
        /// If the key changes, the old file is deleted now and <see cref="Invalidated"/> fires
        /// before the debounce starts.
        /// </summary>
        internal void Request(string avatarFingerprint, string exportSettingsJson, int outputTarget) =>
            RequestKey(BuildKey(avatarFingerprint, exportSettingsJson, outputTarget), outputTarget,
                avatarFingerprint, exportSettingsJson);

        /// <summary>Schedules a precomputed key; used by tests and by callers that cache the key.</summary>
        internal void RequestKey(string key, int outputTarget, string avatarFingerprint = null,
            string exportSettingsJson = null)
        {
            RequireMainThread();
            ThrowIfDisposed();
            if (string.IsNullOrEmpty(key))
            {
                Clear();
                return;
            }

            if (key == currentKey && HasFile)
            {
                pendingKey = null;
                return;
            }
            if (key == pendingKey)
            {
                pendingFingerprint = avatarFingerprint;
                pendingSettings = exportSettingsJson;
                pendingTarget = outputTarget;
                return;
            }

            bool hadLoadedFile = currentKey != null;
            string oldKey = currentKey;

            // The key changed, so the old preview and any in-flight build are obsolete from
            // this point on. Bumping the generation makes a build callback that is already
            // running discard its bytes without touching the files of the newer generation.
            generation++;
            currentKey = null;
            pendingKey = null;
            CancelJob();

            Exception failure = TryDeletePreviewFiles();
            if (failure != null)
            {
                // The previous preview could not be removed. Do not schedule a build that
                // would silently add a second file.
                LastError = failure.Message;
                if (hadLoadedFile) RaiseInvalidated(oldKey);
                RaiseFailed(key, failure);
                return;
            }

            pendingKey = key;
            pendingFingerprint = avatarFingerprint;
            pendingSettings = exportSettingsJson;
            pendingTarget = outputTarget;
            pendingDue = clock() + debounceSeconds;
            if (hadLoadedFile) RaiseInvalidated(oldKey);
        }

        /// <summary>Forces the pending build to run now (tests and immediate regeneration).</summary>
        internal bool Flush()
        {
            RequireMainThread();
            ThrowIfDisposed();
            if (pendingKey != null) pendingDue = clock();
            if (job != null)
            {
                while (job != null) StepJob(double.MaxValue);
            }
            else
            {
                GeneratePending();
            }
            return currentKey != null && HasFile;
        }

        /// <summary>Debounce clock; call from EditorApplication.update in production.</summary>
        internal void Tick()
        {
            RequireMainThread();
            if (disposed) return;
            if (job != null)
            {
                StepJob(JobSliceSeconds);
                return;
            }
            if (pendingKey == null || generating) return;
            if (clock() < pendingDue) return;
            GeneratePending();
        }

        /// <summary>
        /// Deletes the two fixed preview files and notifies loaders without scheduling a
        /// rebuild. A build that is already running is made stale by the generation bump.
        /// </summary>
        internal void Clear()
        {
            RequireMainThread();
            if (disposed) return;

            bool hadLoadedFile = currentKey != null;
            string oldKey = currentKey;
            generation++;
            currentKey = null;
            pendingKey = null;
            CancelJob();

            Exception failure = TryDeletePreviewFiles();
            LastError = failure?.Message;
            if (failure != null)
                Debug.LogWarning("Avatar Transmute: " + failure.Message);
            if (hadLoadedFile) RaiseInvalidated(oldKey);
        }

        private void GeneratePending()
        {
            RequireMainThread();
            if (disposed || pendingKey == null || generating) return;

            string key = pendingKey;
            int target = pendingTarget;
            var request = new PreviewVrmBuildRequest(key, pendingFingerprint, pendingSettings, target,
                VersionForTarget(target), FilePath, TemporaryFilePath);
            int buildGeneration = generation;

            if (jobFactory != null)
            {
                PreviewVrmBuildJob created = null;
                Exception createFailure = null;
                try
                {
                    created = jobFactory(request);
                }
                catch (Exception error)
                {
                    createFailure = error;
                }
                if (createFailure != null)
                {
                    CompleteBuild(buildGeneration, key, null, createFailure);
                    return;
                }
                if (created != null)
                {
                    job = created;
                    jobGeneration = buildGeneration;
                    generating = true;
                    buildProgress = 0f;
                    StepJob(JobSliceSeconds);
                    return;
                }
                // No job factory is connected (only the synchronous builder is); fall through.
            }

            byte[] bytes = null;
            Exception failure = null;
            generating = true;
            try
            {
                if (build == null)
                    throw new InvalidOperationException(
                        "No preview VRM builder or build job is connected.");
                bytes = build(request);
            }
            catch (Exception error)
            {
                failure = error;
            }
            finally
            {
                generating = false;
            }
            CompleteBuild(buildGeneration, key, bytes, failure);
        }

        private void StepJob(double budgetSeconds)
        {
            RequireMainThread();
            if (job == null || steppingJob) return;
            if (disposed || generation != jobGeneration || pendingKey == null)
            {
                CancelJob();
                return;
            }

            var active = job;
            bool complete = false;
            Exception failure = null;
            steppingJob = true;
            try
            {
                complete = active.Step(budgetSeconds);
                buildProgress = Mathf.Clamp01(active.Progress);
            }
            catch (Exception error)
            {
                failure = error;
                complete = true;
            }
            finally
            {
                steppingJob = false;
            }

            if (!complete || ReferenceEquals(job, null) || !ReferenceEquals(job, active)) return;

            string key = pendingKey;
            int buildGeneration = jobGeneration;
            job = null;
            generating = false;
            buildProgress = 0f;
            byte[] bytes = null;
            Exception jobFailure = failure;
            try
            {
                if (jobFailure == null) jobFailure = active.Failure;
                if (jobFailure == null) bytes = active.Bytes;
            }
            catch (Exception error)
            {
                jobFailure = error;
            }
            try { active.Dispose(); }
            catch (Exception error)
            {
                Debug.LogWarning("Avatar Transmute: preview build job cleanup failed: " +
                    error.GetBaseException().Message);
            }
            CompleteBuild(buildGeneration, key, bytes, jobFailure);
        }

        private void CompleteBuild(int buildGeneration, string key, byte[] bytes, Exception failure)
        {
            // Clear, a key change or Dispose may have run inside the callback. Those results
            // belong to a newer generation: never write, delete or publish this one.
            if (!IsCurrent(buildGeneration, key)) return;

            if (failure == null && (bytes == null || bytes.Length == 0))
                failure = new InvalidDataException("The preview VRM builder returned no bytes.");

            if (failure != null)
            {
                LastError = failure.Message;
                DeleteTemporaryBestEffort();
                if (IsCurrent(buildGeneration, key)) pendingKey = null;
                RaiseFailed(key, failure);
                return;
            }

            try
            {
                WritePreview(bytes);
            }
            catch (Exception error)
            {
                LastError = error.Message;
                DeleteTemporaryBestEffort();
                if (IsCurrent(buildGeneration, key)) pendingKey = null;
                RaiseFailed(key, error);
                return;
            }

            if (!IsCurrent(buildGeneration, key)) return;

            currentKey = key;
            pendingKey = null;
            LastError = null;
            RaiseGenerated(key);
        }

        private void CancelJob()
        {
            var active = job;
            job = null;
            generating = false;
            buildProgress = 0f;
            if (active == null) return;
            try { active.Cancel(); }
            catch (Exception error)
            {
                Debug.LogWarning("Avatar Transmute: preview build cancellation failed: " +
                    error.GetBaseException().Message);
            }
            try { active.Dispose(); }
            catch (Exception error)
            {
                Debug.LogWarning("Avatar Transmute: preview build job cleanup failed: " +
                    error.GetBaseException().Message);
            }
        }

        /// <summary>Still the newest requested generation for this cache?</summary>
        private bool IsCurrent(int buildGeneration, string key) =>
            !disposed && generation == buildGeneration && pendingKey == key;

        /// <summary>
        /// Writes the temporary file and replaces the preview. Every write and delete is
        /// preceded by the folder/file safety checks. A failure leaves only the two fixed
        /// names subject to cleanup; sibling files are never touched.
        /// </summary>
        private void WritePreview(byte[] bytes)
        {
            RequireSafeFolder(folder);
            Directory.CreateDirectory(folder);
            RequireSafeFolder(folder);

            string temporary = TemporaryFilePath;
            RequirePlainFile(temporary);
            RequirePlainFile(FilePath);

            // Only start the temporary file once the fixed name is gone. The two fixed names
            // must never exist together, including while the replacement is being written.
            // A failure here leaves no new temporary file for CompleteBuild to clean up.
            if (File.Exists(FilePath)) File.Delete(FilePath);
            if (File.Exists(FilePath))
                throw new IOException("固定のプレビューファイルを削除できませんでした: " + FilePath);
            if (File.Exists(temporary)) File.Delete(temporary);

            RequireSafeFolder(folder);
            WriteStageObserver?.Invoke("before-temporary-write");
            File.WriteAllBytes(temporary, bytes);

            RequireSafeFolder(folder);
            RequirePlainFile(temporary);
            WriteStageObserver?.Invoke("before-move");
            File.Move(temporary, FilePath);
        }

        private void DeleteTemporaryBestEffort()
        {
            Exception failure = TryDeletePreviewFile(folder, TemporaryFilePath);
            if (failure != null)
                Debug.LogWarning("Avatar Transmute: " + failure.Message);
        }

        /// <summary>Deletes <c>preview.vrm.tmp</c> then <c>preview.vrm</c>; never other files.</summary>
        private Exception TryDeletePreviewFiles() => TryDeletePreviewFiles(folder);

        private static Exception TryDeletePreviewFiles(string targetFolder)
        {
            try { RequireSafeFolder(targetFolder); }
            catch (Exception error) { return error; }

            Exception first = TryDeletePreviewFile(targetFolder, Path.Combine(targetFolder, TemporaryFileName));
            Exception second = TryDeletePreviewFile(targetFolder, Path.Combine(targetFolder, FileName));
            return first ?? second;
        }

        private static Exception TryDeletePreviewFile(string targetFolder, string path)
        {
            try
            {
                RequireSafeFolder(targetFolder);
                RequirePlainFile(path);
                if (File.Exists(path)) File.Delete(path);
                return null;
            }
            catch (Exception error) { return error; }
        }

        public void Dispose()
        {
            RequireMainThread();
            if (disposed) return;

            bool hadLoadedFile = currentKey != null;
            string oldKey = currentKey;
            disposed = true;
            generation++;
            currentKey = null;
            pendingKey = null;
            CancelJob();

            Exception failure = TryDeletePreviewFiles();
            if (failure != null)
            {
                LastError = failure.Message;
                Debug.LogWarning("Avatar Transmute: preview cache cleanup failed: " + failure.Message);
            }

            // Notify last: a subscriber may create a successor and generate into the same fixed
            // folder, and this disposed instance must not delete that file afterwards.
            if (hadLoadedFile) RaiseInvalidated(oldKey);
        }

        private void RaiseInvalidated(string oldKey)
        {
            try { Invalidated?.Invoke(oldKey ?? string.Empty); }
            catch (Exception error)
            {
                Debug.LogWarning("Avatar Transmute: preview invalidation subscriber failed: " +
                    error.Message);
            }
        }

        private void RaiseGenerated(string key)
        {
            try { Generated?.Invoke(key); }
            catch (Exception error)
            {
                Debug.LogWarning("Avatar Transmute: preview generated subscriber failed: " +
                    error.Message);
            }
        }

        private void RaiseFailed(string key, Exception failure)
        {
            try { Failed?.Invoke(key, failure); }
            catch (Exception error)
            {
                Debug.LogWarning("Avatar Transmute: preview failure subscriber failed: " +
                    error.Message);
            }
        }

        // A domain reload drops the Shared instance, so remove any leftovers of the fixed
        // names. Only these two files are removed; the folder itself and other files stay.
        [InitializeOnLoadMethod]
        private static void CleanupOnEditorLoad()
        {
            CaptureMainThread();
            try
            {
                Exception failure = TryDeletePreviewFiles(DefaultFolder);
                if (failure != null)
                    Debug.LogWarning("Avatar Transmute: could not clean the preview VRM files: " +
                        failure.Message);
            }
            catch (Exception error)
            {
                Debug.LogWarning("Avatar Transmute: could not clean the preview VRM files: " +
                    error.Message);
            }
        }
    }
}
