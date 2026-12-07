using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using AvatarTransmute.ThirdParty.Newtonsoft.Json;
using AvatarTransmute.ThirdParty.Newtonsoft.Json.Linq;
using UnityEngine;

namespace AvatarTransmute
{
    // Contains bone transforms and weights, but no vertex positions, faces or textures.
    internal static class SkinBindingDiagnostics
    {
        internal static void Capture(GameObject root, AvatarReport report,
            Dictionary<Transform, Transform> parentOverrides = null)
        {
            try
            {
                var nodes = root.GetComponentsInChildren<Transform>(true);
                var ids = nodes.Select((t, i) => new { t, i }).ToDictionary(x => x.t, x => x.i);
                int Id(Transform t) => t && ids.TryGetValue(t, out var id) ? id : -1;
                JArray Matrix(Matrix4x4 m) => new JArray(Enumerable.Range(0, 16).Select(i => (double)m[i]));
                var human = new Dictionary<Transform, string>();
                var animator = root.GetComponent<Animator>();
                if (animator && animator.avatar && animator.avatar.isValid && animator.isHuman)
                    foreach (HumanBodyBones b in Enum.GetValues(typeof(HumanBodyBones)))
                        if (b != HumanBodyBones.LastBone)
                        {
                            var t = animator.GetBoneTransform(b);
                            if (t) human[t] = b.ToString();
                        }
                Transform Parent(Transform t) => parentOverrides != null && parentOverrides.TryGetValue(t, out var p) ? p : t.parent;
                string Ancestor(Transform t)
                {
                    var seen = new HashSet<Transform>();
                    while (t && ids.ContainsKey(t) && seen.Add(t))
                    {
                        if (human.TryGetValue(t, out var label)) return label;
                        t = Parent(t);
                    }
                    return "";
                }
                var skins = new JArray();
                var data = new JObject {
                    ["schemaVersion"] = 1, ["toolVersion"] = SupportDiagnostics.Version,
                    ["stage"] = parentOverrides == null ? "analysis-input" : "export-input-with-parent-overrides",
                    ["namesIncluded"] = true, ["containsVertexPositionsOrTextures"] = false,
                    ["humanoidMappingAvailable"] = human.Count > 0,
                    ["matrixLayout"] = "column-major, Unity coordinates",
                    ["weightLayout"] = "vertices[v] is [boneIndex, weight, ...]; indices reference that renderer's source palette",
                    ["limitations"] = "Source skin data, not decoded final VRM. Export parent overrides are included when available. No geometry or animation payload.",
                    ["nodes"] = new JArray(nodes.Select(t => new JObject {
                        ["id"] = Id(t), ["name"] = t.name, ["path"] = AvatarIds.Label(root.transform, t),
                        ["pathId"] = AvatarIds.Of(root.transform, t), ["parent"] = Id(t.parent),
                        ["exportParent"] = Id(Parent(t)), ["nearestHumanoidAncestor"] = Ancestor(t),
                        ["humanoid"] = human.TryGetValue(t, out var label) ? label : "",
                        ["localMatrix"] = Matrix(Matrix4x4.TRS(t.localPosition, t.localRotation, t.localScale)),
                        ["avatarSpaceMatrix"] = Matrix(root.transform.worldToLocalMatrix * t.localToWorldMatrix)
                    })), ["renderers"] = skins
                };
                foreach (var skin in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                {
                    var item = new JObject { ["node"] = Id(skin.transform),
                        ["path"] = AvatarIds.Label(root.transform, skin.transform),
                        ["componentIndex"] = Array.IndexOf(skin.GetComponents<Component>(), skin),
                        ["enabled"] = skin.enabled, ["activeInHierarchy"] = skin.gameObject.activeInHierarchy,
                        ["rootBone"] = Id(skin.rootBone) };
                    skins.Add(item);
                    try
                    {
                        var bones = skin.bones; var mesh = skin.sharedMesh;
                        item["bones"] = new JArray(bones.Select((b, i) => new JObject {
                            ["paletteIndex"] = i, ["node"] = Id(b), ["name"] = b ? b.name : "",
                            ["referenceStatus"] = !b ? "null" : ids.ContainsKey(b) ? "internal" : "external",
                            ["nearestHumanoidAncestor"] = b ? Ancestor(b) : ""
                        }));
                        if (!mesh) { item["collectionError"] = "MissingMesh"; continue; }
                        item["vertexCount"] = mesh.vertexCount; item["readable"] = mesh.isReadable;
                        if (!mesh.isReadable) { item["collectionError"] = "MeshNotReadable"; continue; }
                        item["bindPoses"] = new JArray(mesh.bindposes.Select(Matrix));
                        var counts = new int[bones.Length]; var sums = new double[bones.Length];
                        var maxima = new float[bones.Length];
                        var seenStamp = new int[bones.Length];
                        int stamp = 0;
                        int invalid = 0, zero = 0, nonUnit = 0, cursor = 0, vertexRowCount = 0;
                        // Preserve all influences, including meshes with more than four per vertex.
                        // Unity owns these read-only arrays (Allocator.None); do not dispose them.
                        var perVertex = mesh.GetBonesPerVertex();
                        var weights = mesh.GetAllBoneWeights();
                        int vCount = perVertex.Length;
                        var offsets = new int[vCount];
                        int running = 0;
                        for (int vi = 0; vi < vCount; vi++)
                        {
                            offsets[vi] = running;
                            running += perVertex[vi];
                        }
                        int boneCount = bones.Length;
                        int chunks = vCount >= 4096 ? Math.Min(16, Environment.ProcessorCount) : 1;
                        string verticesJson;
                        if (chunks <= 1)
                        {
                            var vsb = new System.Text.StringBuilder(vCount * 28 + 16);
                            vsb.Append('[');
                            for (int vi = 0; vi < vCount; vi++)
                            {
                                if (vi > 0) vsb.Append(',');
                                byte count = perVertex[vi];
                                vsb.Append('[');
                                double total = 0;
                                stamp++;
                                for (int j = 0; j < count; j++)
                                {
                                    if (j > 0) vsb.Append(',');
                                    var w = weights[cursor++];
                                    vsb.Append(w.boneIndex);
                                    vsb.Append(',');
                                    bool finite = !float.IsNaN(w.weight) && !float.IsInfinity(w.weight);
                                    if (finite)
                                    {
                                        if (w.weight == 1f) vsb.Append("1.0");
                                        else if (w.weight == 0f) vsb.Append("0.0");
                                        else vsb.Append(w.weight.ToString("R", CultureInfo.InvariantCulture));
                                    }
                                    else
                                    {
                                        vsb.Append('"').Append(w.weight.ToString(CultureInfo.InvariantCulture)).Append('"');
                                    }
                                    if (!finite || w.weight < 0 || w.boneIndex < 0 || w.boneIndex >= boneCount) { invalid++; continue; }
                                    total += w.weight;
                                    if (w.weight <= 0) continue;
                                    sums[w.boneIndex] += w.weight;
                                    if (w.weight > maxima[w.boneIndex]) maxima[w.boneIndex] = w.weight;
                                    if (seenStamp[w.boneIndex] != stamp)
                                    {
                                        seenStamp[w.boneIndex] = stamp;
                                        counts[w.boneIndex]++;
                                    }
                                }
                                vsb.Append(']');
                                if (total <= 1e-7) zero++;
                                if (Math.Abs(total - 1) > 0.001) nonUnit++;
                                vertexRowCount++;
                            }
                            vsb.Append(']');
                            verticesJson = vsb.ToString();
                        }
                        else
                        {
                            var perVertArr = perVertex.ToArray();
                            var weightsArr = weights.ToArray();
                            var chunkStrings = new string[chunks];
                            var cCounts = new int[chunks][];
                            var cSums = new double[chunks][];
                            var cMaxima = new float[chunks][];
                            var cInvalid = new int[chunks];
                            var cZero = new int[chunks];
                            var cNonUnit = new int[chunks];
                            int chunkSize = (vCount + chunks - 1) / chunks;
                            System.Threading.Tasks.Parallel.For(0, chunks, c =>
                            {
                                int start = c * chunkSize;
                                int end = Math.Min(vCount, start + chunkSize);
                                var lCounts = new int[boneCount];
                                var lSums = new double[boneCount];
                                var lMaxima = new float[boneCount];
                                var lStamp = new int[boneCount];
                                int ls = 0, lInv = 0, lZero = 0, lNon = 0;
                                var sb = new System.Text.StringBuilder((end - start) * 28 + 8);
                                for (int vi = start; vi < end; vi++)
                                {
                                    if (vi > start) sb.Append(',');
                                    byte count = perVertArr[vi];
                                    int cur = offsets[vi];
                                    sb.Append('[');
                                    double total = 0;
                                    ls++;
                                    for (int j = 0; j < count; j++)
                                    {
                                        if (j > 0) sb.Append(',');
                                        var w = weightsArr[cur + j];
                                        sb.Append(w.boneIndex).Append(',');
                                        bool finite = !float.IsNaN(w.weight) && !float.IsInfinity(w.weight);
                                        if (finite)
                                        {
                                            if (w.weight == 1f) sb.Append("1.0");
                                            else if (w.weight == 0f) sb.Append("0.0");
                                            else sb.Append(w.weight.ToString("R", CultureInfo.InvariantCulture));
                                        }
                                        else
                                        {
                                            sb.Append('"').Append(w.weight.ToString(CultureInfo.InvariantCulture)).Append('"');
                                        }
                                        if (!finite || w.weight < 0 || w.boneIndex < 0 || w.boneIndex >= boneCount) { lInv++; continue; }
                                        total += w.weight;
                                        if (w.weight <= 0) continue;
                                        lSums[w.boneIndex] += w.weight;
                                        if (w.weight > lMaxima[w.boneIndex]) lMaxima[w.boneIndex] = w.weight;
                                        if (lStamp[w.boneIndex] != ls)
                                        {
                                            lStamp[w.boneIndex] = ls;
                                            lCounts[w.boneIndex]++;
                                        }
                                    }
                                    sb.Append(']');
                                    if (total <= 1e-7) lZero++;
                                    if (Math.Abs(total - 1) > 0.001) lNon++;
                                }
                                chunkStrings[c] = sb.ToString();
                                cCounts[c] = lCounts; cSums[c] = lSums; cMaxima[c] = lMaxima;
                                cInvalid[c] = lInv; cZero[c] = lZero; cNonUnit[c] = lNon;
                            });
                            int totalLen = 2;
                            for (int c = 0; c < chunks; c++) if (chunkStrings[c].Length > 0) totalLen += chunkStrings[c].Length + 1;
                            var merged = new System.Text.StringBuilder(totalLen);
                            merged.Append('[');
                            bool any = false;
                            for (int c = 0; c < chunks; c++)
                            {
                                if (chunkStrings[c].Length > 0)
                                {
                                    if (any) merged.Append(',');
                                    merged.Append(chunkStrings[c]);
                                    any = true;
                                }
                                invalid += cInvalid[c]; zero += cZero[c]; nonUnit += cNonUnit[c];
                                var lc = cCounts[c]; var ls = cSums[c]; var lm = cMaxima[c];
                                for (int b = 0; b < boneCount; b++)
                                {
                                    counts[b] += lc[b];
                                    sums[b] += ls[b];
                                    if (lm[b] > maxima[b]) maxima[b] = lm[b];
                                }
                            }
                            merged.Append(']');
                            verticesJson = merged.ToString();
                            vertexRowCount = vCount;
                        }
                        item["influenceCount"] = weights.Length;
                        item["vertices"] = new JRaw(verticesJson);
                        item["invalidInfluences"] = invalid; item["zeroWeightVertices"] = zero;
                        item["nonUnitWeightVertices"] = nonUnit;
                        item["weightVertexCountMatches"] = vertexRowCount == mesh.vertexCount;
                        item["boneUsage"] = new JArray(Enumerable.Range(0, bones.Length).Select(i => new JObject {
                            ["paletteIndex"] = i, ["vertexCount"] = counts[i], ["totalWeight"] = sums[i], ["maxWeight"] = maxima[i]
                        }));
                    }
                    catch (Exception e)
                    {
                        item["collectionError"] = e.GetType().Name;
                        report.Add(Severity.Warning, "SKIN_DIAGNOSTICS_PARTIAL", AvatarIds.Label(root.transform, skin.transform),
                            "骨・ウェイト診断の一部を取得できませんでした: " + e.GetType().Name);
                    }
                }
                report.skinBindingsJson = data.ToString(AvatarTransmute.ThirdParty.Newtonsoft.Json.Formatting.None);
            }
            catch (Exception e)
            {
                report.Add(Severity.Warning, "SKIN_DIAGNOSTICS_FAILED", "", "骨・ウェイト診断を取得できませんでした: " + e.GetType().Name);
            }
        }
    }
}
