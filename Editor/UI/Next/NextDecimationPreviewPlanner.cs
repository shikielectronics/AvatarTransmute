using System;
using System.Collections.Generic;
using System.Linq;
using SHIKI.AvatarOptimization;
using SHIKI.AvatarOptimization.Decimation;
using UnityEngine;

namespace AvatarTransmute
{
    internal sealed class NextDecimationPreviewPlanItem
    {
        internal Renderer Renderer;
        internal string Id;
        internal Mesh Source;
        internal long Before;
        internal int Target;
    }

    internal sealed class NextDecimationPreviewPlan
    {
        internal readonly List<DecimationBatchRequest> Requests = new List<DecimationBatchRequest>();
        internal readonly List<NextDecimationPreviewPlanItem> Items = new List<NextDecimationPreviewPlanItem>();
        internal long TotalTriangles;
        internal int IncludedCount;

        internal static NextDecimationPreviewPlan Build(GameObject avatar, OptimizationOptions options,
            Func<string, MeshRule> ruleLookup)
        {
            var plan = new NextDecimationPreviewPlan();
            if (!avatar || options == null || !options.reducePolygons) return plan;
            bool appearance = options.appearanceAwareReduction && !options.decimatePolygons;
            bool fast = options.decimatePolygons;
            if (!appearance && !fast) return plan;

            var excluded = new HashSet<Transform>();
            foreach (var id in options.excludedObjectIds ?? new List<string>())
            {
                var transform = AvatarIds.Resolve(avatar.transform, id);
                if (transform && transform != avatar.transform) excluded.Add(transform);
            }

            var visible = new List<Renderer>();
            var visibleCounts = new List<long>();
            foreach (var renderer in avatar.GetComponentsInChildren<Renderer>(true))
            {
                if (!renderer || !renderer.enabled || !ActiveUnder(renderer.transform, avatar.transform)) continue;
                var mesh = AvatarAnalyzer.MeshOf(renderer);
                if (!mesh) continue;
                visible.Add(renderer);
                visibleCounts.Add(ClusterMeshReducer.Count(mesh));
            }
            plan.TotalTriangles = visibleCounts.Sum();

            var active = new List<Renderer>();
            var counts = new List<long>();
            for (int index = 0; index < visible.Count; index++)
            {
                var renderer = visible[index];
                if (IsExcluded(renderer.transform, excluded)) continue;
                active.Add(renderer);
                counts.Add(visibleCounts[index]);
            }

            int[] appearanceTargets = null;
            if (appearance)
            {
                var protectedMeshes = active.Select(renderer =>
                {
                    string id = AvatarIds.Of(avatar.transform, renderer.transform);
                    return AppearanceMeshReducer.Protected(avatar, renderer, ruleLookup?.Invoke(id), options);
                }).ToArray();
                appearanceTargets = AppearanceMeshReducer.Allocate(counts.ToArray(), protectedMeshes,
                    active.Select(AppearanceMeshReducer.Importance).ToArray(),
                    Mathf.Clamp(options.targetTriangles, 1000,
                        ClusterPreset.DisplayTriangleLimit(options.clusterVrmVersion)));
            }

            SHIKI.AvatarOptimization.DecimateTargetPlanner.Plan targetPlan = null;
            if (fast && options.decimateAutoAdjust)
            {
                try { targetPlan = DecimateTargetPlanner.Calculate(avatar, options, true); }
                catch (Exception exception) { Debug.LogException(exception); }
            }

            for (int index = 0; index < active.Count; index++)
            {
                var renderer = active[index];
                var source = AvatarAnalyzer.MeshOf(renderer);
                string id = AvatarIds.Of(avatar.transform, renderer.transform);
                if (string.IsNullOrEmpty(id)) continue;
                long before = counts[index];
                var rule = ruleLookup?.Invoke(id);
                if (DecimateMeshReducer.UnsupportedReason(source, renderer) != null) continue;
                if (appearance && renderer.transform.localToWorldMatrix.determinant <= 0f) continue;

                int target;
                if (appearance)
                {
                    target = appearanceTargets[index];
                }
                else
                {
                    bool selected = DecimateMeshReducer.Selected(options, id);
                    if (!selected) continue;
                    bool explicitlySelected = options.decimateSelectedOnly && selected;
                    if (DecimateMeshReducer.Protected(avatar, renderer, rule, explicitlySelected, options)) continue;
                    if (targetPlan != null)
                    {
                        if (!targetPlan.targets.TryGetValue(id, out target)) continue;
                    }
                    else if (rule != null && rule.useTargetTriangles)
                    {
                        target = Mathf.Clamp(rule.targetTriangles, 1, int.MaxValue);
                    }
                    else
                    {
                        float ratio = rule != null && rule.useCustomDecimateRatio
                            ? rule.decimateRatio : options.decimateRatio;
                        if (ratio >= 0.9999f) continue;
                        target = SHIKI.AvatarOptimization.DecimateMeshReducer.Target(before, ratio);
                    }
                }

                target = (int)Math.Max(1, Math.Min(before, target));
                if (target >= before) continue;
                var vertexLocks = ReductionRegionProtection.BuildVertexLocks(avatar, renderer, source);
                var decOptions = appearance
                    ? new DecimationOptions { VertexLocks = vertexLocks, EnableSmartLink = true }
                    : DecimateMeshReducer.BatchOptions(options, vertexLocks);
                plan.Items.Add(new NextDecimationPreviewPlanItem
                {
                    Renderer = renderer,
                    Id = id,
                    Source = source,
                    Before = before,
                    Target = target
                });
                plan.Requests.Add(new DecimationBatchRequest(source, renderer as SkinnedMeshRenderer,
                    target, decOptions));
                plan.IncludedCount++;
            }
            return plan;
        }

        private static bool IsExcluded(Transform node, HashSet<Transform> excluded)
        {
            for (var current = node; current != null; current = current.parent)
                if (excluded.Contains(current)) return true;
            return false;
        }

        private static bool ActiveUnder(Transform node, Transform root)
        {
            for (var current = node; current != null; current = current.parent)
            {
                if (!current.gameObject.activeSelf) return false;
                if (current == root) return true;
            }
            return false;
        }
    }
}
