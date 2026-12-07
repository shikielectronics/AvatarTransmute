using SHIKI.AvatarOptimization.UI;
using UnityEditor;
using UnityEngine;

namespace AvatarTransmute
{
    /// <summary>
    /// Shared lighting for every PreviewRenderUtility in the Next UI.
    /// The values reproduce the LIGHT-01 "normal lighting" measurement condition so the
    /// preview colour and the colour-difference measurement use the same illumination.
    /// This type forwards to the shared <see cref="AvatarPreviewLighting"/> so the Avatar
    /// Dynamics Optimizer preview is illuminated identically.
    /// </summary>
    internal static class NextPreviewLighting
    {
        // Evidence for the normal-lighting condition:
        // - Editor/Verification/RegressionPreview.cs defines DefaultKeyIntensity = 0.9,
        //   DefaultAmbient = (0.45, 0.45, 0.45) and DefaultKeyRotation = Euler(35, -150, 0).
        // - Verification/AvatarTransmute-GeneralLighting/run-lighting-*.ps1 uses the defaults
        //   above for the normal condition and only adds -atLight for the other conditions:
        //   bright = 1.4, 0.74 and dark = 0.35, 0.18.
        // The measurement has no fill light; the second PreviewRenderUtility light is therefore
        // defined but left at zero so the preview matches the measured appearance.
        internal const float KeyIntensity = AvatarPreviewLighting.KeyIntensity;
        internal static readonly Color KeyColor = AvatarPreviewLighting.KeyColor;
        internal static readonly Quaternion KeyRotation = AvatarPreviewLighting.KeyRotation;
        internal const float FillIntensity = AvatarPreviewLighting.FillIntensity;
        internal static readonly Color FillColor = AvatarPreviewLighting.FillColor;
        internal static readonly Color AmbientColor = AvatarPreviewLighting.AmbientColor;

        internal static void Apply(PreviewRenderUtility preview) => AvatarPreviewLighting.Apply(preview);
    }
}
