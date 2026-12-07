using System;
namespace AvatarTransmute
{
    // Geometry-independent policy shared by export and regression checks.
    internal static class SkirtCollisionPolicy
    {
        internal static bool IsSkirt(string name) => !string.IsNullOrEmpty(name) &&
            (name.IndexOf("skirt", StringComparison.OrdinalIgnoreCase) >= 0 || name.Contains("スカート"));
        internal static float FitHitRadius(float original, float distance, float bodyRadius, float margin)
        {
            foreach (float value in new[] { original, distance, bodyRadius, margin })
                if (float.IsNaN(value) || float.IsInfinity(value) || value < 0)
                    throw new ArgumentOutOfRangeException(nameof(original), "衝突半径・距離は有限の非負値が必要です。");
            return Math.Min(original, Math.Max(0, distance - bodyRadius - margin));
        }
        internal static float ExtendedLength(float current, float kneeProjection, float radius)
            => Math.Max(current, kneeProjection - radius);
    }
}
