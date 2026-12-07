namespace AvatarTransmute
{
    internal static class ConstraintValidationPolicy
    {
        internal static bool IsEffective(bool enabled, bool active, float weight)
        {
            // Unknown/non-finite weights are NOT assumed harmless.
            return enabled && active && weight != 0f;
        }
    }
}
