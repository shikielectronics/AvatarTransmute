using System;
using UnityEngine;

namespace AvatarTransmute
{
    /// <summary>
    /// Thread-safe, zero-P/Invoke pixel sampling and sRGB/Linear conversion helpers
    /// for CPU texture composition passes (matching Unity's GetPixelBilinear and sRGB curves).
    /// </summary>
    internal static class FastPixelUtility
    {
        internal static readonly float[] SrgbByteToLinear = new float[256];

        static FastPixelUtility()
        {
            for (int i = 0; i < 256; i++)
                SrgbByteToLinear[i] = SrgbToLinearExact(i / 255f);
        }

        internal static float SrgbToLinearExact(float srgb)
        {
            if (srgb <= 0f) return 0f;
            if (srgb >= 1f) return 1f;
            return srgb <= 0.04045f
                ? srgb / 12.92f
                : (float)Math.Pow((srgb + 0.055) / 1.055, 2.4);
        }

        internal static float LinearToSrgb(float linear)
        {
            if (linear <= 0f) return 0f;
            if (linear >= 1f) return 1f;
            return linear <= 0.0031308f
                ? linear * 12.92f
                : 1.055f * (float)Math.Pow(linear, 1.0 / 2.4) - 0.055f;
        }

        internal static byte LinearToSrgbByte(float linear)
        {
            float srgb = LinearToSrgb(linear);
            int b = (int)(srgb * 255f + 0.5f);
            return b <= 0 ? (byte)0 : b >= 255 ? (byte)255 : (byte)b;
        }

        internal static byte FloatToByte(float value)
        {
            if (value <= 0f) return 0;
            if (value >= 1f) return 255;
            return (byte)(value * 255f + 0.5f);
        }

        internal static Color ToLinear(Color32 c) =>
            new Color(SrgbByteToLinear[c.r], SrgbByteToLinear[c.g], SrgbByteToLinear[c.b], c.a * (1f / 255f));

        internal static bool WorkingColorSpaceIsLinear =>
            QualitySettings.activeColorSpace == ColorSpace.Linear;

        // Convert an sRGB-encoded byte to the project's working color space.
        // Gamma projects multiply authored colors directly, so only linear projects
        // should decode the sRGB transfer curve.
        internal static float ByteToWorkingLinear(byte value) =>
            WorkingColorSpaceIsLinear ? SrgbByteToLinear[value] : value * (1f / 255f);

        internal static Color ToWorkingLinear(Color32 c) =>
            new Color(ByteToWorkingLinear(c.r), ByteToWorkingLinear(c.g),
                ByteToWorkingLinear(c.b), c.a * (1f / 255f));

        internal static byte WorkingLinearToByte(float value) =>
            WorkingColorSpaceIsLinear ? LinearToSrgbByte(value) : FloatToByte(value);

        // Convert a working-color-space value back to an sRGB-encoded byte. Alpha is
        // supplied separately because it is a linear coefficient and is never encoded.
        internal static Color32 FromWorkingLinear(Color working, byte alpha) =>
            new Color32(WorkingLinearToByte(working.r), WorkingLinearToByte(working.g),
                WorkingLinearToByte(working.b), alpha);

        // Matches the GPU sampler used by lilToon: linearize each texel first, then
        // interpolate in the working color space. Point sampling stays nearest-neighbor.
        internal static Color SampleTextureLinear(Color32[] pixels, int width, int height,
            TextureWrapMode wrapU, TextureWrapMode wrapV, FilterMode filter, float u, float v)
        {
            if (pixels == null || pixels.Length == 0 || width <= 0 || height <= 0)
                return Color.clear;

            if (filter == FilterMode.Point)
            {
                int x = WrapIndex(FloorToInt(WrapCoord(u, wrapU) * width), width, wrapU);
                int y = WrapIndex(FloorToInt(WrapCoord(v, wrapV) * height), height, wrapV);
                return ToWorkingLinear(pixels[y * width + x]);
            }

            float fx = WrapCoord(u, wrapU) * width - 0.5f;
            float fy = WrapCoord(v, wrapV) * height - 0.5f;
            int x0 = FloorToInt(fx);
            int y0 = FloorToInt(fy);
            float tx = fx - x0;
            float ty = fy - y0;

            int ix0 = WrapIndex(x0, width, wrapU);
            int ix1 = WrapIndex(x0 + 1, width, wrapU);
            int iy0 = WrapIndex(y0, height, wrapV);
            int iy1 = WrapIndex(y0 + 1, height, wrapV);

            Color c00 = ToWorkingLinear(pixels[iy0 * width + ix0]);
            Color c10 = ToWorkingLinear(pixels[iy0 * width + ix1]);
            Color c01 = ToWorkingLinear(pixels[iy1 * width + ix0]);
            Color c11 = ToWorkingLinear(pixels[iy1 * width + ix1]);

            var lower = Color.LerpUnclamped(c00, c10, tx);
            var upper = Color.LerpUnclamped(c01, c11, tx);
            return Color.LerpUnclamped(lower, upper, ty);
        }

        internal static Color SampleBilinear(Color32[] pixels, int width, int height,
            TextureWrapMode wrapU, TextureWrapMode wrapV, float u, float v)
        {
            if (pixels == null || pixels.Length == 0 || width <= 0 || height <= 0)
                return Color.clear;

            float fx = WrapCoord(u, wrapU) * width - 0.5f;
            float fy = WrapCoord(v, wrapV) * height - 0.5f;
            int x0 = FloorToInt(fx);
            int y0 = FloorToInt(fy);
            float tx = fx - x0;
            float ty = fy - y0;

            int ix0 = WrapIndex(x0, width, wrapU);
            int ix1 = WrapIndex(x0 + 1, width, wrapU);
            int iy0 = WrapIndex(y0, height, wrapV);
            int iy1 = WrapIndex(y0 + 1, height, wrapV);

            Color32 c00 = pixels[iy0 * width + ix0];
            Color32 c10 = pixels[iy0 * width + ix1];
            Color32 c01 = pixels[iy1 * width + ix0];
            Color32 c11 = pixels[iy1 * width + ix1];

            float w00 = (1f - tx) * (1f - ty) * (1f / 255f);
            float w10 = tx * (1f - ty) * (1f / 255f);
            float w01 = (1f - tx) * ty * (1f / 255f);
            float w11 = tx * ty * (1f / 255f);

            return new Color(
                c00.r * w00 + c10.r * w10 + c01.r * w01 + c11.r * w11,
                c00.g * w00 + c10.g * w10 + c01.g * w01 + c11.g * w11,
                c00.b * w00 + c10.b * w10 + c01.b * w01 + c11.b * w11,
                c00.a * w00 + c10.a * w10 + c01.a * w01 + c11.a * w11);
        }

        internal static Color SampleBilinearLinear(Color32[] pixels, int width, int height,
            TextureWrapMode wrapU, TextureWrapMode wrapV, float u, float v)
        {
            Color srgb = SampleBilinear(pixels, width, height, wrapU, wrapV, u, v);
            return new Color(
                SrgbToLinearExact(srgb.r),
                SrgbToLinearExact(srgb.g),
                SrgbToLinearExact(srgb.b),
                srgb.a);
        }

        internal static Color SampleBilinearFloat(Color[] pixels, int width, int height,
            TextureWrapMode wrapU, TextureWrapMode wrapV, float u, float v)
        {
            if (pixels == null || pixels.Length == 0 || width <= 0 || height <= 0)
                return Color.white;

            float fx = WrapCoord(u, wrapU) * width - 0.5f;
            float fy = WrapCoord(v, wrapV) * height - 0.5f;
            int x0 = FloorToInt(fx);
            int y0 = FloorToInt(fy);
            float tx = fx - x0;
            float ty = fy - y0;

            int ix0 = WrapIndex(x0, width, wrapU);
            int ix1 = WrapIndex(x0 + 1, width, wrapU);
            int iy0 = WrapIndex(y0, height, wrapV);
            int iy1 = WrapIndex(y0 + 1, height, wrapV);

            Color c00 = pixels[iy0 * width + ix0];
            Color c10 = pixels[iy0 * width + ix1];
            Color c01 = pixels[iy1 * width + ix0];
            Color c11 = pixels[iy1 * width + ix1];

            float w00 = (1f - tx) * (1f - ty);
            float w10 = tx * (1f - ty);
            float w01 = (1f - tx) * ty;
            float w11 = tx * ty;

            return new Color(
                c00.r * w00 + c10.r * w10 + c01.r * w01 + c11.r * w11,
                c00.g * w00 + c10.g * w10 + c01.g * w01 + c11.g * w11,
                c00.b * w00 + c10.b * w10 + c01.b * w01 + c11.b * w11,
                c00.a * w00 + c10.a * w10 + c01.a * w01 + c11.a * w11);
        }

        private static float WrapCoord(float coord, TextureWrapMode mode)
        {
            if (mode == TextureWrapMode.Clamp)
                return coord < 0f ? 0f : coord > 1f ? 1f : coord;
            if (mode == TextureWrapMode.Mirror)
            {
                float t = coord - 2f * (float)Math.Floor(coord * 0.5f);
                return t > 1f ? 2f - t : t;
            }
            return coord - (float)Math.Floor(coord);
        }

        private static int WrapIndex(int index, int size, TextureWrapMode mode)
        {
            if (size <= 1) return 0;
            if (mode == TextureWrapMode.Clamp)
                return index < 0 ? 0 : index >= size ? size - 1 : index;
            if (mode == TextureWrapMode.Mirror)
            {
                int period = size * 2;
                int m = index % period;
                if (m < 0) m += period;
                return m >= size ? period - 1 - m : m;
            }
            int r = index % size;
            return r < 0 ? r + size : r;
        }

        private static int FloorToInt(float v)
        {
            int i = (int)v;
            return v < i ? i - 1 : i;
        }
    }
}
