using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace AvatarTransmute
{
    internal static class BlendShapeUsage
    {
        internal const float ActiveWeightEpsilon = 0.0001f;

        internal static List<int> Active(Renderer renderer)
        {
            var mesh = AvatarAnalyzer.MeshOf(renderer);
            var skin = renderer as SkinnedMeshRenderer;
            if (!mesh || !skin) return new List<int>();
            return Enumerable.Range(0, mesh.blendShapeCount)
                .Where(i => Mathf.Abs(skin.GetBlendShapeWeight(i)) > ActiveWeightEpsilon)
                .ToList();
        }

        internal static bool IsExpression(GameObject root, Renderer renderer, string shape, VrmExportOptions options)
        {
            if (!root || !renderer || options == null) return false;
            var id = AvatarIds.Of(root.transform, renderer.transform);
            return options.expressions != null && options.expressions.Any(e => e != null && e.rendererId == id && e.blendShape == shape);
        }

        /// <summary>How far expressions move the shape, as a Unity weight; 0 when none uses it.</summary>
        internal static float LargestExpressionWeight(GameObject root, Renderer renderer, string shape,
            VrmExportOptions options, PerfectSyncPlan perfectSyncPlan)
        {
            if (perfectSyncPlan != null && perfectSyncPlan.MeetsThreshold && perfectSyncPlan.UsesShape(renderer, shape))
                return BlendShapeFrames.FullWeight;
            var id = AvatarIds.Of(root.transform, renderer.transform);
            return (options?.expressions ?? new List<ExpressionBinding>())
                .Where(e => e != null && e.rendererId == id && e.blendShape == shape)
                .Select(e => Mathf.Clamp01(e.weight) * BlendShapeFrames.FullWeight).DefaultIfEmpty(0f).Max();
        }

        internal static bool CanBake(Mesh mesh, int index)
        {
            if (!mesh || index < 0 || index >= mesh.blendShapeCount || mesh.GetBlendShapeFrameCount(index) != 1) return false;
            float frameWeight = mesh.GetBlendShapeFrameWeight(index, 0);
            return !float.IsNaN(frameWeight) && !float.IsInfinity(frameWeight) && Mathf.Abs(frameWeight) > 0.000001f;
        }

        /// <summary>Shapes whose current weight becomes part of the base mesh and which are then dropped.</summary>
        internal static List<int> Baked(GameObject root, Renderer renderer, VrmExportOptions options,
            PerfectSyncPlan perfectSyncPlan = null)
        {
            var mesh = AvatarAnalyzer.MeshOf(renderer);
            return CurrentLook(root, renderer, options, perfectSyncPlan).Where(i => CanBake(mesh, i)).ToList();
        }

        /// <summary>
        /// Multi-frame shapes are kept as blend shapes. Their current look cannot be reached on VRM's
        /// straight line, so it is baked into the base mesh and the kept shape continues from there.
        /// </summary>
        internal static List<int> BakedAndKept(GameObject root, Renderer renderer, VrmExportOptions options,
            PerfectSyncPlan perfectSyncPlan = null)
        {
            var mesh = AvatarAnalyzer.MeshOf(renderer);
            return CurrentLook(root, renderer, options, perfectSyncPlan)
                .Where(i => !CanBake(mesh, i) && BlendShapeFrames.CanExport(mesh, i)).ToList();
        }

        private static List<int> CurrentLook(GameObject root, Renderer renderer, VrmExportOptions options,
            PerfectSyncPlan perfectSyncPlan)
        {
            VrcCustomExpressionImporter.EnsureRegistered(root, options);
            var mesh = AvatarAnalyzer.MeshOf(renderer);
            var skin = renderer as SkinnedMeshRenderer;
            if (!mesh || !skin || options == null || !options.bakeCurrentBlendShapes) return new List<int>();
            var id = AvatarIds.Of(root.transform, renderer.transform);
            var expressionNames = new HashSet<string>((options.expressions ?? new List<ExpressionBinding>())
                .Where(e => e != null && e.rendererId == id).Select(e => e.blendShape));
            if (options.exportPerfectSync && perfectSyncPlan == null)
                perfectSyncPlan = PerfectSyncMapper.Build(root, options.perfectSyncAllowSynthesis);
            var rules = options.blendShapeBakeRules ?? new List<BlendShapeBakeRule>();
            var result = new List<int>();
            foreach (int i in Active(renderer))
            {
                string name = mesh.GetBlendShapeName(i);
                if (expressionNames.Contains(name) ||
                    (perfectSyncPlan != null && perfectSyncPlan.MeetsThreshold && perfectSyncPlan.UsesShape(renderer, name))) continue;
                var rule = rules.LastOrDefault(r => r != null && r.rendererId == id && r.blendShape == name);
                if (rule == null || rule.bake) result.Add(i);
            }
            return result;
        }

        internal static List<int> Retained(GameObject root, Renderer renderer, VrmExportOptions options,
            PerfectSyncPlan perfectSyncPlan = null)
        {
            VrcCustomExpressionImporter.EnsureRegistered(root, options);
            var mesh = AvatarAnalyzer.MeshOf(renderer);
            if (!mesh) return new List<int>();
            if (options != null && options.exportPerfectSync && perfectSyncPlan == null)
                perfectSyncPlan = PerfectSyncMapper.Build(root, options.perfectSyncAllowSynthesis);
            var baked = new HashSet<int>(Baked(root, renderer, options, perfectSyncPlan));
            if (options == null || !options.removeUnusedBlendShapes)
                return Enumerable.Range(0, mesh.blendShapeCount).Where(i => !baked.Contains(i)).ToList();
            var id = AvatarIds.Of(root.transform, renderer.transform);
            var named = new HashSet<string>((options.expressions ?? new List<ExpressionBinding>())
                .Where(e => e != null && e.rendererId == id).Select(e => e.blendShape));
            var active = new HashSet<int>(Active(renderer));
            bool usePerfectSync = perfectSyncPlan != null && perfectSyncPlan.MeetsThreshold;
            return Enumerable.Range(0, mesh.blendShapeCount).Where(i => !baked.Contains(i) &&
                (named.Contains(mesh.GetBlendShapeName(i)) || active.Contains(i) ||
                 (usePerfectSync && perfectSyncPlan.UsesShape(renderer, mesh.GetBlendShapeName(i))))).ToList();
        }

        internal static List<int> Removed(GameObject root, Renderer renderer, VrmExportOptions options,
            PerfectSyncPlan perfectSyncPlan = null)
        {
            if (!root || !renderer || options == null) return new List<int>();
            var mesh = AvatarAnalyzer.MeshOf(renderer);
            if (!mesh) return new List<int>();
            if (options.exportPerfectSync && perfectSyncPlan == null)
                perfectSyncPlan = PerfectSyncMapper.Build(root, options.perfectSyncAllowSynthesis);
            var excluded = new HashSet<int>(Retained(root, renderer, options, perfectSyncPlan));
            excluded.UnionWith(Baked(root, renderer, options, perfectSyncPlan));
            return Enumerable.Range(0, mesh.blendShapeCount).Where(i => !excluded.Contains(i)).ToList();
        }

        internal static string FormatNames(IEnumerable<string> names, int max = 30)
        {
            var allNames = (names ?? Enumerable.Empty<string>()).ToList();
            int limit = max > 0 ? max : 0;
            var visibleNames = allNames.Take(limit).ToList();
            int remaining = allNames.Count - visibleNames.Count;
            var result = string.Join(", ", visibleNames);
            if (remaining > 0)
            {
                if (result.Length > 0) result += " ";
                result += $"ほか{remaining}件";
            }
            return result;
        }

        internal static int Remap(GameObject root, SkinnedMeshRenderer skin, string name, VrmExportOptions options,
            PerfectSyncPlan perfectSyncPlan = null) =>
            Retained(root, skin, options, perfectSyncPlan).IndexOf(skin.sharedMesh.GetBlendShapeIndex(name));
    }
}
