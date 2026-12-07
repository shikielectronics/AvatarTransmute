using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

namespace AvatarTransmute
{
    /// <summary>
    /// Tracks UniVRM load tasks that did not finish synchronously. A preview caller cannot use
    /// such a result, but the task may still create a root and imported resources later, so the
    /// late result is collected on the Unity main thread and handed to a cleanup callback.
    /// </summary>
    internal static class PreviewVrmPendingLoads
    {
        private const string PendingAtReloadKey = "AvatarTransmute.Preview.PendingLoadsAtReload";

        // A real domain reload wipes the static state below, but the persisted flag tells the new
        // domain to keep sweeping for a short time: the one-shot [InitializeOnLoadMethod] sweep
        // can run before a late root is marked by the task that produced it.
        private const double PostReloadSweepSeconds = 4.0;
        private const double PostReloadSweepInterval = 0.25;

        private sealed class Entry
        {
            internal Task Task;
            internal VrmSpecVersion Version;
            internal CancellationToken Token;
            internal Action<object> Handler;
            internal string SessionId;
            internal PreviewVrmLoadSession Session;
        }

        internal static string NewSessionId() => Guid.NewGuid().ToString("N");

        private static readonly object Gate = new object();
        private static readonly List<Entry> Pending = new List<Entry>();
        private static bool updateHooked;
        private static bool postReloadWatch;
        private static double postReloadEnd;
        private static double postReloadNextSweep;

        internal static int PendingCount
        {
            get { lock (Gate) return Pending.Count; }
        }

        /// <summary>
        /// Survives a domain reload and tells startup cleanup that a late load may have produced
        /// an object which was never handed to a handler.
        /// </summary>
        internal static bool PendingAtReload => SessionState.GetBool(PendingAtReloadKey, false);

        internal static void Track(Task task, VrmSpecVersion version, CancellationToken token,
            Action<object> handler, PreviewVrmLoadSession session = null)
        {
            if (task == null || handler == null) return;
            var entry = new Entry
            {
                Task = task,
                Version = version,
                Token = token,
                Handler = handler,
                SessionId = session != null ? session.SessionId : NewSessionId(),
                Session = session
            };
            if (task.IsCompleted)
            {
                Handle(entry);
                return;
            }
            lock (Gate) Pending.Add(entry);
            SessionState.SetBool(PendingAtReloadKey, true);
            Hook();
        }

        [InitializeOnLoadMethod]
        private static void Initialize()
        {
            AssemblyReloadEvents.beforeAssemblyReload -= OnBeforeAssemblyReload;
            AssemblyReloadEvents.beforeAssemblyReload += OnBeforeAssemblyReload;
        }

        /// <summary>
        /// Collects everything that finished before the reload. Entries that are still running must
        /// stay tracked: dropping them here is what let a root created after the boundary keep no
        /// ownership record at all. A real reload discards this static list anyway, so the new
        /// domain relies on the persisted flag and the bounded sweep below instead.
        /// </summary>
        private static void OnBeforeAssemblyReload()
        {
            FlushCompleted();
            MarkPendingSessionRoots();
        }

        private static void MarkPendingSessionRoots()
        {
            List<Entry> snapshot = null;
            lock (Gate)
            {
                if (Pending.Count > 0) snapshot = new List<Entry>(Pending);
            }
            if (snapshot == null) return;
            for (int i = 0; i < snapshot.Count; i++)
            {
                snapshot[i].Session?.MarkAllKnownRootsOwned("PendingReload");
            }
        }

        /// <summary>Test seam for the reload boundary; no Unity reload is required.</summary>
        internal static void SimulateBeforeAssemblyReloadForTests() => OnBeforeAssemblyReload();

        /// <summary>
        /// Simulates a full domain reload: runs before-reload flushing and claiming, discards all
        /// in-memory static pending entries (without clearing SessionState), rotates the domain
        /// token, and runs the new-domain orphaned root cleanup.
        /// </summary>
        internal static void SimulateDomainReloadForTests()
        {
            OnBeforeAssemblyReload();
            lock (Gate)
            {
                Pending.Clear();
                Unhook();
            }
            PreviewVrmLoader.RotateDomainTokenForTests();
            PreviewVrmLoader.CleanupOrphanedRoots();
            BeginPostReloadWatch();
        }

        /// <summary>
        /// New-domain follow-up to the one-shot startup sweep. Roots produced by a load that was
        /// still running at the boundary can be marked after CleanupLeftoverRoots has already run,
        /// so keep recognising them for a short window through EditorApplication.update.
        /// </summary>
        [InitializeOnLoadMethod]
        private static void BeginPostReloadWatch()
        {
            if (!PendingAtReload) return;
            double now = EditorApplication.timeSinceStartup;
            postReloadEnd = now + PostReloadSweepSeconds;
            postReloadNextSweep = now;
            if (postReloadWatch) return;
            postReloadWatch = true;
            EditorApplication.update -= PostReloadTick;
            EditorApplication.update += PostReloadTick;
        }

        private static void PostReloadTick()
        {
            double now = EditorApplication.timeSinceStartup;
            if (Application.isPlaying || EditorApplication.isPlayingOrWillChangePlaymode ||
                now > postReloadEnd)
            {
                postReloadWatch = false;
                EditorApplication.update -= PostReloadTick;
                if (now > postReloadEnd) SessionState.EraseBool(PendingAtReloadKey);
                return;
            }
            if (now < postReloadNextSweep) return;
            postReloadNextSweep = now + PostReloadSweepInterval;
            PreviewVrmLoader.CleanupOrphanedRoots();
        }

        /// <summary>Test seam for the post-reload ownership sweep.</summary>
        internal static void SweepOwnedRootsForTests() => PreviewVrmLoader.CleanupLeftoverRoots();

        private static void Hook()
        {
            if (updateHooked) return;
            updateHooked = true;
            EditorApplication.update -= Tick;
            EditorApplication.update += Tick;
        }

        private static void Unhook()
        {
            if (!updateHooked) return;
            updateHooked = false;
            EditorApplication.update -= Tick;
        }

        private static void Tick()
        {
            if (!Application.isPlaying) FlushCompleted();
        }

        /// <summary>Collects every completed task. Must be called on the editor main thread.</summary>
        internal static void FlushCompleted()
        {
            List<Entry> completed = null;
            lock (Gate)
            {
                for (int i = Pending.Count - 1; i >= 0; i--)
                {
                    if (!Pending[i].Task.IsCompleted) continue;
                    completed = completed ?? new List<Entry>();
                    completed.Add(Pending[i]);
                    Pending.RemoveAt(i);
                }
                if (Pending.Count == 0)
                {
                    Unhook();
                    SessionState.EraseBool(PendingAtReloadKey);
                }
            }
            if (completed == null) return;
            for (int i = completed.Count - 1; i >= 0; i--) Handle(completed[i]);
        }

        private static void Handle(Entry entry)
        {
            if (entry.Token.IsCancellationRequested)
            {
                // The task may have completed anyway; still release whatever it produced.
            }
            if (entry.Task.IsCanceled)
            {
                WarnIfFallbackEndedWithoutResult(entry);
                DisposeEntrySession(entry);
                return;
            }
            if (entry.Task.IsFaulted)
            {
                var error = entry.Task.Exception?.GetBaseException();
                Debug.LogWarning("Avatar Transmute: asynchronous preview " + entry.Version +
                    " load failed after the caller gave up: " +
                    (error?.Message ?? "unknown error"));
                WarnIfFallbackEndedWithoutResult(entry);
                DisposeEntrySession(entry);
                return;
            }

            object result = null;
            try
            {
                result = entry.Task.GetType().GetProperty("Result")?.GetValue(entry.Task, null);
            }
            catch (Exception exception)
            {
                Debug.LogWarning("Avatar Transmute: could not read the late preview load result: " +
                    exception.GetBaseException().Message);
                WarnIfFallbackEndedWithoutResult(entry);
                DisposeEntrySession(entry);
                return;
            }
            if (result == null)
            {
                WarnIfFallbackEndedWithoutResult(entry);
                DisposeEntrySession(entry);
                return;
            }

            var component = result as Component;
            GameObject handledRoot = component ? component.gameObject : null;
            if (handledRoot) entry.Session?.RecordRoot(handledRoot);

            // Mark before handing the object on: if a reload interrupts this call, startup
            // cleanup can still recognise the root through the normal ownership check.
            PreviewVrmLoader.MarkLateRoot(component, entry.SessionId);
            try
            {
                entry.Handler(result);
            }
            catch (Exception exception)
            {
                Debug.LogWarning("Avatar Transmute: late preview cleanup failed: " +
                    exception.GetBaseException().Message);
            }
            finally
            {
                entry.Session?.DisposeAll(handledRoot);
            }
        }

        private static void WarnIfFallbackEndedWithoutResult(Entry entry)
        {
            if (entry?.Session != null && entry.Session.IsStaticFallback &&
                !entry.Session.HasExplicitRootsProvider)
            {
                Debug.LogWarning(PreviewVrmLoader.FallbackNoResultLogMessage(entry.Version.ToString()));
            }
        }

        private static void DisposeEntrySession(Entry entry)
        {
            if (entry.Session != null)
                entry.Session.DisposeAll();
            else
                PreviewVrmLoader.DisposeOwnedRootsForSession(entry.SessionId);
        }
    }
}
