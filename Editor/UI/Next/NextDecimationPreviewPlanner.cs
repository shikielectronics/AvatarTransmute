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
            bool performance = fast && options.decimatePerformancePriority && options.reducePolygons;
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
                var protectedMeshes = new bool[active.Count];
                var fixedTargets = new int[active.Count];
                long fixedFull = 0;
                long fixedTargetTotal = 0;
                for (int i = 0; i < active.Count; i++)
                {
                    var renderer = active[i];
                    string id = AvatarIds.Of(avatar.transform, renderer.transform);
                    var rule = string.IsNullOrEmpty(id) ? null : ruleLookup?.Invoke(id);
                    protectedMeshes[i] = AppearanceMeshReducer.Protected(avatar, renderer, rule, options);
                    fixedTargets[i] = -1;
                    if (protectedMeshes[i] || rule == null || !rule.useTargetTriangles) continue;
                    var source = AvatarAnalyzer.MeshOf(renderer);
                    if (!source || counts[i] <= 1 ||
                        DecimateMeshReducer.UnsupportedReason(source, renderer) != null ||
                        renderer.transform.localToWorldMatrix.determinant <= 0f) continue;
                    int pinned = (int)Math.Max(1L, Math.Min(counts[i], (long)rule.targetTriangles));
                    fixedTargets[i] = pinned;
                    fixedFull += counts[i];
                    fixedTargetTotal += pinned;
                    // Fixed rows keep their explicit target instead of joining the free share.
                    protectedMeshes[i] = true;
                }

                int requested = NextReducePage.ClampTarget(options.targetTriangles, plan.TotalTriangles);
                long adjusted = Math.Max(1L, requested + (fixedFull - fixedTargetTotal));
                appearanceTargets = AppearanceMeshReducer.Allocate(counts.ToArray(), protectedMeshes,
                    active.Select(AppearanceMeshReducer.Importance).ToArray(),
                    (int)Math.Min(int.MaxValue, adjusted));
                for (int i = 0; i < appearanceTargets.Length; i++)
                    if (fixedTargets[i] >= 0) appearanceTargets[i] = fixedTargets[i];
            }

            SHIKI.AvatarOptimization.DecimateTargetPlanner.Plan targetPlan = null;
            if (fast && (options.decimateAutoAdjust || performance))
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
                var vertexLocks = performance ? null :
                    ReductionRegionProtection.BuildVertexLocks(avatar, renderer, source);
                var vertexImportance = performance
                    ? ReductionRegionProtection.BuildVertexImportance(avatar, renderer, source)
                    : null;
                var decOptions = appearance
                    ? new DecimationOptions { VertexLocks = vertexLocks, EnableSmartLink = true }
                    : new DecimationOptions
                    {
                        EnableSmartLink = true,
                        SeamSafeCollapse = options.decimatePreserveSeams,
                        LockBoundaryVertices = false,
                        QualityMode = options.decimationQualityMode,
                        VertexLocks = vertexLocks,
                        VertexImportanceWeights = vertexImportance,
                        AllowAdaptiveRelaxation = performance
                    };
                if (!appearance && !options.decimatePreserveSeams)
                {
                    decOptions.BoundaryPenalty = 0f;
                    decOptions.BoundaryPlaneWeight = 0f;
                }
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
