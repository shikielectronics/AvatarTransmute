using System;
using System.Collections.Generic;
using UnityEngine;
namespace AvatarTransmute
{
    public static class ClusterPreset
    {
        // Source: cluster ヘルプ「カスタムアバター（VRM）の制限」
        // https://help.cluster.mu/ （参照日: 2026-12-07）
        // VRM 1.0 values are hard upload limits (the upload is refused above them).
        // VRM 0.x values are app-display thresholds; cluster itself reduces meshes,
        // merges materials and resizes textures according to the selected quality.
        public const int MaxTrianglesVrm1 = 72000, MaxSpringJointsVrm1 = 200, MaxCollidersVrm1 = 500;
        public const int MaxMaterialsVrm1 = 25, MaxSubMeshesVrm1 = 25, MaxNodesVrm1 = 1000, MaxConstraintsVrm1 = 50;
        public const int MaxTextureSideVrm1 = 8192;
        public const int TriangleTargetVrm1 = 70000;
        // VRM 0.x display thresholds (not public hard upload limits).
        public const int DisplayMaxTrianglesVrm0Highest = 80000, DisplayMaxMaterialsVrm0Highest = 100;
        public const int TriangleTargetVrm0 = 78000;
        // cluster resizes textures only when the total texture pixels exceed 12,000,000.
        public const int MaxTexturePixels = 12000000;
        public const int DefaultMaxTextureSide = 2048;
        public const int MinTextureSide = 32;
        public const long MaxBytes = 100000000;

        // Existing internal callers use the VRM 1.0 hard-limit aliases.
        internal const int MaxTriangles = MaxTrianglesVrm1, MaxSpringJoints = MaxSpringJointsVrm1,
            MaxColliders = MaxCollidersVrm1, MaxMaterials = MaxMaterialsVrm1,
            MaxSubMeshes = MaxSubMeshesVrm1, MaxNodes = MaxNodesVrm1;

        public static int RecommendedTriangleTarget(VrmSpecVersion version) =>
            version == VrmSpecVersion.Vrm0 ? TriangleTargetVrm0 : TriangleTargetVrm1;
        public static int DisplayTriangleLimit(VrmSpecVersion version) =>
            version == VrmSpecVersion.Vrm0 ? DisplayMaxTrianglesVrm0Highest : MaxTrianglesVrm1;

        /// <summary>
        /// Largest power-of-two texture side that keeps the worst case of
        /// <paramref name="textureCount"/> square textures at or below <see cref="MaxTexturePixels"/>.
        /// Unknown counts fall back to <see cref="DefaultMaxTextureSide"/>.
        /// </summary>
        public static int TextureBudgetSide(int textureCount)
        {
            if (textureCount <= 0) return DefaultMaxTextureSide;
            int side = (int)Math.Floor(Math.Sqrt((double)MaxTexturePixels / textureCount));
            int budget = MinTextureSide;
            while (budget * 2 <= side && budget < MaxTextureSideVrm1) budget *= 2;
            return Math.Min(MaxTextureSideVrm1, Math.Max(MinTextureSide, budget));
        }

        /// <summary>Counts the unique textures referenced by active renderer materials.</summary>
        public static int CountUniqueTextures(GameObject avatar)
        {
            if (!avatar) return 0;
            var materials = new HashSet<Material>();
            var textures = new HashSet<Texture>();
            foreach (var renderer in avatar.GetComponentsInChildren<Renderer>(true))
            {
                if (!renderer || !renderer.enabled || !renderer.gameObject.activeInHierarchy) continue;
                foreach (var material in renderer.sharedMaterials)
                {
                    if (!material || !materials.Add(material)) continue;
                    foreach (string property in material.GetTexturePropertyNames())
                    {
                        var texture = material.GetTexture(property);
                        if (texture && texture.width > 0 && texture.height > 0) textures.Add(texture);
                    }
                }
            }
            return textures.Count;
        }

        public static void Apply(OptimizationOptions optimization, VrmExportOptions export) =>
            Apply(optimization, export, textureCount: 0);

        public static void Apply(OptimizationOptions optimization, VrmExportOptions export, VrmSpecVersion version)
        {
            if (export == null) throw new ArgumentNullException(nameof(export));
            export.vrmVersion = version;
            Apply(optimization, export);
        }

        public static void Apply(OptimizationOptions optimization, VrmExportOptions export,
            VrmSpecVersion version, int textureCount)
        {
            if (export == null) throw new ArgumentNullException(nameof(export));
            export.vrmVersion = version;
            Apply(optimization, export, textureCount);
        }

        public static void Apply(OptimizationOptions optimization, VrmExportOptions export, int textureCount)
        {
            if (optimization == null || export == null) throw new ArgumentNullException();
            bool vrm0 = export.vrmVersion == VrmSpecVersion.Vrm0;
            optimization.targetPlatform = export.targetPlatform = TargetPlatform.Cluster;
            optimization.clusterVrmVersion = export.vrmVersion;
            optimization.targetTriangles = RecommendedTriangleTarget(export.vrmVersion);
            optimization.reducePolygons = false;
            optimization.compactMeshes = optimization.removeHiddenObjects = optimization.trimUnusedSkinBones = true;
            int textureSide = TextureBudgetSide(textureCount);
            optimization.resizeTextures = true; optimization.maxTextureSize = textureSide;
            export.maxTextureSize = textureSide; export.maxOutputMegabytes = 100;
            export.forceMToon = export.bakeLilToonColors = true;
            export.mergeEquivalentMaterials = true;
            export.mergeSharedMaterialRenderers = true;
            // VRM 1.0 needs atlas/material reduction for the 25 subMesh/material limit.
            // VRM 0.x allows 100 materials, so atlas packing is not forced there.
            export.atlasMaterials = !vrm0;
            export.atlasLimitAssist = false;
            export.retargetConstraintFollowers = true;
            // 色モード、権利情報、表情、手動揺れ物、利用者による確認は上書きしない。
        }
    }
}
