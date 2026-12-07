using System;
using System.Diagnostics;
using SHIKI.AvatarOptimization.UI;
using UnityEditor;
using UnityEngine;

namespace AvatarTransmute
{
    // The navigation, framing and pointer helpers below are thin forwarders to the shared
    // SHIKI.AvatarOptimization.UI implementation so the Avatar Transmute preview and the
    // Avatar Dynamics Optimizer preview can never drift apart. Type names, namespaces and member
    // signatures are unchanged for the existing callers.
    internal sealed class NextPreviewPointerTracker
    {
        internal const float ClickMovementThreshold = AvatarPreviewPointerTracker.ClickMovementThreshold;

        private readonly AvatarPreviewPointerTracker impl = new AvatarPreviewPointerTracker();

        internal bool IsPressed => impl.IsPressed;
        internal int Button => impl.Button;
        internal Vector2 PressPosition => impl.PressPosition;
        internal bool IsDragging => impl.IsDragging;

        internal void Press(Vector2 position, int mouseButton) => impl.Press(position, mouseButton);
        internal bool Drag(Vector2 delta) => impl.Drag(delta);
        internal bool Release() => impl.Release();
        internal void Cancel() => impl.Cancel();
    }

    internal static class NextPreviewNavigation
    {
        internal const float OrbitDegreesPerPixel = AvatarPreviewNavigation.OrbitDegreesPerPixel;
        internal const float ZoomExponent = AvatarPreviewNavigation.ZoomExponent;
        internal const float DefaultMinPitch = AvatarPreviewNavigation.DefaultMinPitch;
        internal const float DefaultMaxPitch = AvatarPreviewNavigation.DefaultMaxPitch;

        internal static bool IsResetClick(int button, int clickCount) =>
            AvatarPreviewNavigation.IsResetClick(button, clickCount);

        internal static float ApplyZoom(float currentDistance, float wheelDeltaY, float min, float max) =>
            AvatarPreviewNavigation.ApplyZoom(currentDistance, wheelDeltaY, min, max);

        internal static void ApplyOrbit(ref float yaw, ref float pitch, Vector2 delta,
            float minPitch = DefaultMinPitch, float maxPitch = DefaultMaxPitch) =>
            AvatarPreviewNavigation.ApplyOrbit(ref yaw, ref pitch, delta, minPitch, maxPitch);

        internal static Vector3 ApplyPan(Vector3 focus, Vector3 up, Vector3 rightAxis, float yaw,
            float distance, float viewportHeight, Vector2 delta) =>
            AvatarPreviewNavigation.ApplyPan(focus, up, rightAxis, yaw, distance, viewportHeight, delta);
    }

    internal static class NextPreviewFraming
    {
        internal const float FieldOfView = AvatarPreviewFraming.FieldOfView;
        internal const float DistanceScale = AvatarPreviewFraming.DistanceScale;

        internal static float Distance(Bounds bounds, float fieldOfView = FieldOfView, float aspect = 1f) =>
            AvatarPreviewFraming.Distance(bounds, fieldOfView, aspect);

        internal static Bounds RendererBounds(Renderer renderer) =>
            AvatarPreviewFraming.RendererBounds(renderer);
    }

    /// <summary>
    /// A wall-clock slice handed to one incremental preview step. A step may perform one
    /// atomic Unity call, then must return once the slice is exhausted.
    /// </summary>
    internal readonly struct NextPreviewWorkBudget
    {
        private readonly long deadline;
        private readonly bool unlimited;

        private NextPreviewWorkBudget(long deadline, bool unlimited)
        {
            this.deadline = deadline;
            this.unlimited = unlimited;
        }

        internal static NextPreviewWorkBudget Start(double seconds)
        {
            if (seconds <= 0d) return new NextPreviewWorkBudget(0L, false);
            long ticks = Math.Max(1L, (long)(Stopwatch.Frequency * seconds));
            return new NextPreviewWorkBudget(Stopwatch.GetTimestamp() + ticks, false);
        }

        internal static NextPreviewWorkBudget Unlimited => new NextPreviewWorkBudget(0L, true);

        internal bool HasTime =>
            unlimited || Stopwatch.GetTimestamp() < deadline;
    }

    /// <summary>
    /// One latest-wins preview preparation. Resources created by the job remain owned by the
    /// job until <see cref="TakeResult"/> transfers them to the preview.
    /// </summary>
    internal abstract class NextIncrementalPreviewJob<T> : IDisposable
    {
        internal abstract bool IsComplete { get; }
        internal virtual float Progress => IsComplete ? 1f : 0f;
        internal abstract void Step(NextPreviewWorkBudget budget);
        internal abstract T TakeResult();
        public virtual void Dispose() { }
    }

    /// <summary>
    /// Drives one incremental preview job at a time on the Unity main thread. Starting a new
    /// request disposes the previous job before its first step, so a stale avatar, clone or
    /// material copy can never be adopted after the request it belonged to was replaced.
    /// </summary>
    internal sealed class NextIncrementalPreviewRunner<T> : IDisposable
    {
        private readonly double delaySeconds;
        private readonly double frameBudgetSeconds;
        private Func<NextIncrementalPreviewJob<T>> factory;
        private Action<T> completed;
        private Action<Exception> failed;
        private NextIncrementalPreviewJob<T> current;
        private double startTime;
        private bool hooked;
        private bool disposed;
        private int generation;

        internal NextIncrementalPreviewRunner(double delaySeconds = 0.05, double frameBudgetSeconds = 0.0035)
        {
            this.delaySeconds = Math.Max(0d, delaySeconds);
            this.frameBudgetSeconds = Math.Max(0.0001, frameBudgetSeconds);
        }

        internal int Generation => generation;
        internal bool IsRunning => factory != null || current != null;
        internal float Progress => current == null ? 0f : current.Progress;

        internal int Request(Func<NextIncrementalPreviewJob<T>> create, Action<T> onCompleted,
            Action<Exception> onFailed = null, double? delayOverride = null)
        {
            if (disposed) return generation;
            Cancel();
            generation++;
            factory = create;
            completed = onCompleted;
            failed = onFailed;
            startTime = EditorApplication.timeSinceStartup + (delayOverride ?? delaySeconds);
            if (!hooked)
            {
                hooked = true;
                EditorApplication.update += Tick;
            }
            return generation;
        }

        internal void Cancel()
        {
            factory = null;
            completed = null;
            failed = null;
            var job = current;
            current = null;
            DisposeJob(job);
            Unhook();
        }

        /// <summary>Test seam: runs one scheduler slice without waiting for the editor tick.</summary>
        internal void PollNow(double budgetSeconds = -1d)
        {
            if (disposed || !IsRunning) return;
            if (factory != null) startTime = 0d;
            Tick(budgetSeconds);
        }

        /// <summary>Test seam and synchronous API bridge. Returns false when the job timed out.</summary>
        internal bool DriveToCompletion(double timeoutSeconds = 15d)
        {
            if (disposed) return false;
            if (!IsRunning) return true;
            if (factory != null) startTime = 0d;
            var watch = Stopwatch.StartNew();
            while (IsRunning && watch.Elapsed.TotalSeconds < Math.Max(0.01, timeoutSeconds))
                Tick(frameBudgetSeconds);
            return !IsRunning;
        }

        private void Tick()
        {
            if (disposed)
            {
                Cancel();
                return;
            }
            if (!IsRunning) return;
            if (EditorApplication.timeSinceStartup < startTime) return;
            Tick(frameBudgetSeconds);
        }

        private void Tick(double budgetSeconds)
        {
            if (disposed) return;
            if (factory != null)
            {
                var create = factory;
                factory = null;
                try
                {
                    current = create != null ? create() : null;
                }
                catch (Exception error)
                {
                    Fail(error);
                    return;
                }
                if (current == null)
                {
                    Complete(default(T));
                    return;
                }
            }

            var job = current;
            if (job == null)
            {
                Unhook();
                return;
            }

            var budget = budgetSeconds < 0d
                ? NextPreviewWorkBudget.Start(frameBudgetSeconds)
                : NextPreviewWorkBudget.Start(budgetSeconds);
            try
            {
                do
                {
                    job.Step(budget);
                }
                while (!job.IsComplete && budget.HasTime);
            }
            catch (Exception error)
            {
                Fail(error);
                return;
            }

            if (!job.IsComplete) return;
            T result;
            try
            {
                result = job.TakeResult();
            }
            catch (Exception error)
            {
                Fail(error);
                return;
            }
            Complete(result);
        }

        private void Complete(T result)
        {
            var job = current;
            current = null;
            var callback = completed;
            completed = null;
            factory = null;
            failed = null;
            DisposeJob(job);
            Unhook();
            if (disposed) return;
            try
            {
                callback?.Invoke(result);
            }
            catch (Exception error)
            {
                UnityEngine.Debug.LogException(error);
            }
        }

        private void Fail(Exception error)
        {
            var job = current;
            current = null;
            var callback = failed;
            completed = null;
            failed = null;
            factory = null;
            DisposeJob(job);
            Unhook();
            if (error != null) UnityEngine.Debug.LogException(error);
            if (disposed) return;
            try
            {
                callback?.Invoke(error);
            }
            catch (Exception callbackError)
            {
                UnityEngine.Debug.LogException(callbackError);
            }
        }

        private static void DisposeJob(NextIncrementalPreviewJob<T> job)
        {
            if (job == null) return;
            try { job.Dispose(); }
            catch (Exception error) { UnityEngine.Debug.LogException(error); }
        }

        private void Unhook()
        {
            if (!hooked) return;
            hooked = false;
            EditorApplication.update -= Tick;
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            Cancel();
        }
    }
}
