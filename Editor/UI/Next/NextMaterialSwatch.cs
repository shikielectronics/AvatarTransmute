using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace AvatarTransmute
{
    // The material list's color swatch. Reads the main texture through a temporary
    // RenderTexture blit so it works for non-readable textures and never touches
    // import settings. Results are cached per material instance.
    internal static class NextMaterialSwatch
    {
        private const int Samples = 8;
        private const int MaxReadsPerTick = 4;

        private struct Entry
        {
            internal Material Material;
            internal Color Color;
        }

        private struct PendingSwatch
        {
            internal VisualElement Target;
            internal Material Material;
        }

        private static readonly Dictionary<int, Entry> Cache = new Dictionary<int, Entry>();
        private static readonly Queue<PendingSwatch> Pending = new Queue<PendingSwatch>();
        private static bool draining;

        internal static bool TryGetCached(Material material, out Color color)
        {
            if (material && Cache.TryGetValue(material.GetInstanceID(), out var entry) && entry.Material == material)
            {
                color = entry.Color;
                return true;
            }
            color = default;
            return false;
        }

        internal static Color GetFastFallback(Material material)
        {
            if (!material) return new Color(0.5f, 0.5f, 0.5f);
            if (material.HasProperty("_Color"))
            {
                var c = material.GetColor("_Color");
                return new Color(c.r, c.g, c.b);
            }
            if (material.HasProperty("_BaseColor"))
            {
                var c = material.GetColor("_BaseColor");
                return new Color(c.r, c.g, c.b);
            }
            if (material.HasProperty("baseColor"))
            {
                var c = material.GetColor("baseColor");
                return new Color(c.r, c.g, c.b);
            }
            return new Color(0.5f, 0.5f, 0.5f);
        }

        internal static void ApplyAsync(VisualElement target, Material material)
        {
            if (target == null) return;
            if (!material)
            {
                target.style.backgroundColor = new Color(0.5f, 0.5f, 0.5f);
                return;
            }
            if (TryGetCached(material, out var cached))
            {
                target.style.backgroundColor = cached;
                return;
            }
            target.style.backgroundColor = GetFastFallback(material);
            if (!material.mainTexture)
            {
                Cache[material.GetInstanceID()] = new Entry { Material = material, Color = GetFastFallback(material) };
                return;
            }
            Pending.Enqueue(new PendingSwatch { Target = target, Material = material });
            if (!draining)
            {
                draining = true;
                EditorApplication.update += DrainPending;
            }
        }

        private static void DrainPending()
        {
            int processed = 0;
            while (Pending.Count > 0 && processed < MaxReadsPerTick)
            {
                var item = Pending.Dequeue();
                if (item.Target == null || item.Target.panel == null || !item.Material) continue;
                item.Target.style.backgroundColor = Get(item.Material);
                processed++;
            }
            if (Pending.Count == 0)
            {
                draining = false;
                EditorApplication.update -= DrainPending;
            }
        }

        internal static Color Get(Material material)
        {
            if (!material) return new Color(0.5f, 0.5f, 0.5f);
            int id = material.GetInstanceID();
            if (Cache.TryGetValue(id, out var entry) && entry.Material == material) return entry.Color;
            var result = Compute(material);
            if (Cache.Count > 1024) Cache.Clear();
            Cache[id] = new Entry { Material = material, Color = result };
            return result;
        }

        private static Color Compute(Material material)
        {
            var texture = material.mainTexture;
            if (texture)
            {
                RenderTexture target = null;
                Texture2D pixels = null;
                try
                {
                    target = RenderTexture.GetTemporary(Samples, Samples, 0,
                        RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                    Graphics.Blit(texture, target);
                    // linear: true so GetPixels32 returns the stored bytes without color-space conversion.
                    pixels = new Texture2D(Samples, Samples, TextureFormat.RGBA32, false, true);
                    var previous = RenderTexture.active;
                    try
                    {
                        RenderTexture.active = target;
                        pixels.ReadPixels(new Rect(0, 0, Samples, Samples), 0, 0);
                        pixels.Apply(false);
                    }
                    finally { RenderTexture.active = previous; }
                    var data = pixels.GetPixels32();
                    long r = 0, g = 0, b = 0;
                    foreach (var pixel in data) { r += pixel.r; g += pixel.g; b += pixel.b; }
                    int count = Math.Max(1, data.Length);
                    return new Color(r / 255f / count, g / 255f / count, b / 255f / count);
                }
                catch (Exception)
                {
                    // No graphics device (batch mode) or unsupported texture: fall back to the color property.
                }
                finally
                {
                    if (pixels) UnityEngine.Object.DestroyImmediate(pixels);
                    if (target) RenderTexture.ReleaseTemporary(target);
                }
            }
            foreach (var property in new[] { "_Color", "_BaseColor", "baseColor" })
                if (material.HasProperty(property))
                {
                    var color = material.GetColor(property);
                    return new Color(color.r, color.g, color.b);
                }
            return new Color(0.5f, 0.5f, 0.5f);
        }
    }
}
