using System;

namespace AvatarTransmute
{
    /// <summary>
    /// One preview VRM build that is advanced in small slices from the editor main thread.
    /// The cache owns the file names and the job only produces bytes, so the production
    /// exporter can be connected without the cache taking a dependency on <c>Editor/Vrm/</c>.
    /// </summary>
    internal abstract class PreviewVrmBuildJob : IDisposable
    {
        /// <summary>0..1; may stay at 0 when the underlying build reports no fractions.</summary>
        internal abstract float Progress { get; }

        internal abstract byte[] Bytes { get; }
        internal abstract Exception Failure { get; }
        internal abstract bool IsComplete { get; }

        /// <summary>
        /// Advances the build for at most <paramref name="budgetSeconds"/> of main-thread time
        /// (at least one step is always taken) and returns true when the job is finished.
        /// Every step must run on the Unity editor main thread.
        /// </summary>
        internal abstract bool Step(double budgetSeconds);

        /// <summary>Requests cancellation. The owning cache calls <see cref="Dispose"/> next.</summary>
        internal abstract void Cancel();

        public abstract void Dispose();
    }
}
