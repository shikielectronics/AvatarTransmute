using System;
using System.Linq;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
namespace AvatarTransmute
{
    internal static class AutomaticAssignment
    {
        internal static bool IsSeparator(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            int first = 0, last = name.Length - 1;
            while (first < name.Length && (char.IsPunctuation(name[first]) || char.IsSymbol(name[first]))) first++;
            while (last >= 0 && (char.IsPunctuation(name[last]) || char.IsSymbol(name[last]))) last--;
            return first > 0 && last < name.Length - 1 && first <= last && name.Substring(first, last - first + 1).All(char.IsLetterOrDigit);
        }
        internal static float DeltaCentroidX(Vector3[] vertices, Vector3[] deltas)
        {
            if (vertices == null || deltas == null || vertices.Length != deltas.Length) return 0;
            double sum = 0, weight = 0;
            for (int i = 0; i < vertices.Length; i++) { double w = deltas[i].magnitude; sum += vertices[i].x * w; weight += w; }
            return weight > 0 ? (float)(sum / weight) : 0;
        }
        internal static bool OppositeSides(float a, float b) => Math.Abs(a) >= 1e-6f && Math.Abs(b) >= 1e-6f && Math.Sign(a) != Math.Sign(b);
        internal sealed class ShapeCache
        {
            private readonly Dictionary<Mesh, Dictionary<int, (bool effective, float x, bool hasDeltas)>> cache = new Dictionary<Mesh, Dictionary<int, (bool, float, bool)>>();
            private readonly Dictionary<SkinnedMeshRenderer, Dictionary<int, float>> rootSpaceXCache = new Dictionary<SkinnedMeshRenderer, Dictionary<int, float>>();
            private readonly Dictionary<Mesh, Vector3[]> verticesCache = new Dictionary<Mesh, Vector3[]>();
            private Vector3[] deltaBuffer;
            private Vector3[] normalBuffer;
            private Vector3[] tangentBuffer;

            private Vector3[] GetVertices(Mesh mesh)
            {
                if (!verticesCache.TryGetValue(mesh, out var vertices))
                    verticesCache[mesh] = vertices = mesh.vertices;
                return vertices;
            }

            private void EnsureBuffers(int vertexCount)
            {
                if (deltaBuffer == null || deltaBuffer.Length != vertexCount)
                {
                    deltaBuffer = new Vector3[vertexCount];
                    normalBuffer = new Vector3[vertexCount];
                    tangentBuffer = new Vector3[vertexCount];
                }
            }

            internal (bool effective, float x, bool hasDeltas) Get(Mesh mesh, int index)
            {
                if (!mesh || !mesh.isReadable || index < 0 || index >= mesh.blendShapeCount) return (false, 0, false);
                if (!cache.TryGetValue(mesh, out var entries)) cache[mesh] = entries = new Dictionary<int, (bool, float, bool)>();
                if (entries.TryGetValue(index, out var result)) return result;
                try
                {
                    var vertices = GetVertices(mesh);
                    int vertexCount = mesh.vertexCount;
                    if (vertices.Length != vertexCount) return (false, 0, false);
                    EnsureBuffers(vertexCount);
                    double weightedX = 0, total = 0; float max = 0;
                    int frameCount = mesh.GetBlendShapeFrameCount(index);
                    for (int frame = 0; frame < frameCount; frame++)
                    {
                        mesh.GetBlendShapeFrameVertices(index, frame, deltaBuffer, normalBuffer, tangentBuffer);
                        for (int i = 0; i < vertexCount; i++) { float w = deltaBuffer[i].magnitude; max = Mathf.Max(max, w); weightedX += vertices[i].x * w; total += w; }
                    }
                    result = (max >= 1e-6f && !IsSeparator(mesh.GetBlendShapeName(index)), total > 0 ? (float)(weightedX / total) : 0, max >= 1e-6f);
                    entries[index] = result; return result;
                }
                catch
                {
                    return (false, 0, false);
                }
            }
            internal bool Effective(Mesh mesh, string name) => Get(mesh, mesh ? mesh.GetBlendShapeIndex(name) : -1).effective;
            internal float RootSpaceCentroidX(SkinnedMeshRenderer skin, int index, GameObject root)
            {
                if (!skin || !skin.sharedMesh || !root || !Get(skin.sharedMesh, index).effective) return 0;
                if (!rootSpaceXCache.TryGetValue(skin, out var entries))
                    rootSpaceXCache[skin] = entries = new Dictionary<int, float>();
                if (entries.TryGetValue(index, out float cached)) return cached;

                var mesh = skin.sharedMesh;
                try
                {
                    var vertices = GetVertices(mesh);
                    int vertexCount = mesh.vertexCount;
                    if (vertices.Length != vertexCount) return 0;
                    EnsureBuffers(vertexCount);
                    Matrix4x4 skinToRoot = root.transform.worldToLocalMatrix * skin.transform.localToWorldMatrix;
                    double weightedX = 0, total = 0;
                    int frameCount = mesh.GetBlendShapeFrameCount(index);
                    for (int frame = 0; frame < frameCount; frame++)
                    {
                        mesh.GetBlendShapeFrameVertices(index, frame, deltaBuffer, normalBuffer, tangentBuffer);
                        for (int i = 0; i < vertexCount; i++)
                        {
                            Vector3 rootPosition = skinToRoot.MultiplyPoint3x4(vertices[i]);
                            Vector3 rootDelta = skinToRoot.MultiplyVector(deltaBuffer[i]);
                            double weight = rootDelta.magnitude;
                            weightedX += rootPosition.x * weight;
                            total += weight;
                        }
                    }
                    float result = total > 0 ? (float)(weightedX / total) : 0;
                    entries[index] = result;
                    return result;
                }
                catch
                {
                    return 0;
                }
            }
        }
        private sealed class BlinkShapeCandidate
        {
            internal SkinnedMeshRenderer skin;
            internal string shape;
            internal int index;
            internal string family;
            internal bool bothEyes;
            internal bool sideShape;
            internal float side;
        }
        private sealed class CompleteBlinkFamily
        {
            internal string key;
            internal BlinkShapeCandidate bothEyes, left, right;
        }
        private static bool TryBlinkFamily(string shape, out string family, out bool hasSideMarker)
        {
            if (TryParseFacialPart(shape, out var facialPart) && facialPart.channel == "eye" &&
                GetAliasIndex("blink", "eye " + facialPart.name) >= 0)
            {
                family = "vroideye" + Normalize(facialPart.name);
                hasSideMarker = !string.IsNullOrEmpty(facialPart.side);
                return true;
            }
            string normalized = Normalize(shape);
            hasSideMarker = false;
            family = normalized;
            foreach (string marker in new[] { "left", "right", "\u5de6", "\u53f3", "l", "r" })
            {
                if (normalized.Length <= marker.Length || !normalized.EndsWith(marker, StringComparison.Ordinal)) continue;
                family = normalized.Substring(0, normalized.Length - marker.Length);
                hasSideMarker = true;
                break;
            }
            if (family == Normalize("\u30a6\u30a3\u30f3\u30af") || family == "wink")
                family = Normalize("\u307e\u3070\u305f\u304d");
            return family.Length > 0;
        }
        private static bool IsWinkShape(string shape)
        {
            string normalized = Normalize(shape);
            return normalized == "wink" || normalized.StartsWith("wink", StringComparison.Ordinal) ||
                normalized.StartsWith(Normalize("\u30a6\u30a3\u30f3\u30af"), StringComparison.Ordinal);
        }
        private static bool IsJapaneseBlinkShape(string shape) => Normalize(shape) == Normalize("\u307e\u3070\u305f\u304d");
        private static float BlinkSide(SkinnedMeshRenderer skin, int index, GameObject root, ShapeCache shapeCache)
        {
            if (!skin || !skin.sharedMesh || !root) return 0;
            return shapeCache.RootSpaceCentroidX(skin, index, root);
        }
        private static bool BlinkSideNameMatches(string shape, float side)
        {
            if (TryParseFacialPart(shape, out var part) && !string.IsNullOrEmpty(part.side))
                return side < 0
                    ? part.side == "l" || part.side == "left"
                    : part.side == "r" || part.side == "right";
            if (Matches("blinkLeft", shape)) return side < 0;
            if (Matches("blinkRight", shape)) return side > 0;
            return true;
        }
        private static string BlinkFamilyLabel(string shape)
        {
            string normalized = Normalize(shape);
            foreach (string marker in new[] { "left", "right", "\u5de6", "\u53f3", "l", "r" })
            {
                if (normalized.Length <= marker.Length || !normalized.EndsWith(marker, StringComparison.Ordinal)) continue;
                int remove = marker.Length;
                while (remove < shape.Length && (shape[shape.Length - remove - 1] == '_' || shape[shape.Length - remove - 1] == '-' || shape[shape.Length - remove - 1] == '.' || shape[shape.Length - remove - 1] == ' ')) remove++;
                shape = shape.Substring(0, shape.Length - remove);
                break;
            }
            if (Normalize(shape) == Normalize("\u30a6\u30a3\u30f3\u30af") || Normalize(shape) == "wink")
                return "\u307e\u3070\u305f\u304d";
            return shape;
        }
        // 既存割当・Descriptorを先に使い、複数候補だけをアニメーション実績と形状差分で比較する。
        internal static readonly Dictionary<string, string[]> Aliases = new Dictionary<string, string[]> {
            {"happy", new[]{"happy","joy","smile","笑顔","喜"}}, {"angry",new[]{"angry","anger","怒り","怒"}},
            {"sad",new[]{"sad","sorrow","悲しい","悲しみ","哀"}}, {"relaxed",new[]{"relaxed","fun","relax","楽"}},
            {"surprised",new[]{"surprised","surprise","surprize","surprisedface","びっくり","ビックリ","驚き","驚"}}, {"aa",new[]{"aa","vrcvaa","あ"}},
            {"ih",new[]{"ih","vrcvih","い"}}, {"ou",new[]{"ou","vrcvou","う"}}, {"ee",new[]{"ee","vrcve","え"}},
            {"oh",new[]{"oh","vrcvoh","お"}}, {"blink",new[]{"blink","eyesclosed","eye_close","まばたき","目閉じ"}},
            {"blinkLeft",new[]{"blinkleft","blinkl","winkleft","wink l","eye close left","eye close l","左まばたき","まばたき左","ウィンク左","左目閉じ"}},
            {"blinkRight",new[]{"blinkright","blinkr","winkright","wink r","eye close right","eye close r","右まばたき","まばたき右","ウィンク右","右目閉じ"}},
            {"lookUp",new[]{"lookup","上を見る"}}, {"lookDown",new[]{"lookdown","下を見る"}},
            {"lookLeft",new[]{"lookleft","左を見る"}}, {"lookRight",new[]{"lookright","右を見る"}}
        };
        static AutomaticAssignment()
        {
            AppendAliases("aa", "mth a");
            AppendAliases("ih", "mth i");
            AppendAliases("ou", "mth u");
            AppendAliases("ee", "mth e");
            AppendAliases("oh", "mth o");
            AppendAliases("blink", "eye close", "fcl eye close");
            AppendAliases("blinkLeft", "eye close l", "fcl eye close l");
            AppendAliases("blinkRight", "eye close r", "fcl eye close r");
            AppendAliases("happy", "笑い", "にこり", "微笑み");
            AppendAliases("sad", "困る", "悲しむ");
            AppendAliases("relaxed", "なごみ", "和み");
            AppendAliases("surprised", "驚き", "びっくり");
        }
        private static void AppendAliases(string preset, params string[] aliases)
        {
            var values = Aliases[preset].ToList();
            foreach (string alias in aliases)
                if (!values.Contains(alias, StringComparer.Ordinal)) values.Add(alias);
            Aliases[preset] = values.ToArray();
        }
        private static string Normalize(string value)
        {
            string result = new string((value ?? "").ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
            foreach (string prefix in new[] { "expression", "facial", "face", "anim", "表情" })
                if (result.StartsWith(prefix, StringComparison.Ordinal)) { result = result.Substring(prefix.Length); break; }
            return result;
        }
        internal static bool Matches(string preset, string name) => Aliases.TryGetValue(preset, out var aliases) && aliases.Any(a => Normalize(a) == Normalize(name));
        // VRoid系の Fcl_EYE_Joy / Fcl_MTH_Joy / Fcl_BRW_Joy はひとつの表情を構成する。
        // 任意の末尾一致は衣装BlendShapeまで誤検出するため、既知の顔名前空間だけ認める。
        private static string FacialChannel(string shape)
        {
            var tokens = (shape ?? "").Split(new[] {'_', '-', '.', ' ', '/'}, StringSplitOptions.RemoveEmptyEntries);
            int start = tokens.Length > 0 && tokens[0].Equals("fcl", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
            if (tokens.Length <= start + 1) return null;
            string part = tokens[start].ToLowerInvariant();
            if (part == "mouth") part = "mth";
            if (part == "brow") part = "brw";
            return new[] {"all", "eye", "mth", "brw"}.Contains(part) ? part : null;
        }
        internal static bool FacialPart(string preset, string shape)
        {
            return TryParseFacialPart(shape, out var part) && GetFacialAliasIndex(preset, part) >= 0;
        }
        private static int GetFacialAliasIndex(string preset, FacialPartInfo part)
        {
            if (part == null) return -1;
            if (part.channel == "eye" && Normalize(part.name) == "close")
            {
                if (part.side == "l" || part.side == "left") return GetAliasIndex(preset, "eye close l");
                if (part.side == "r" || part.side == "right") return GetAliasIndex(preset, "eye close r");
            }
            int channelAlias = GetAliasIndex(preset, part.channel + " " + part.name);
            return channelAlias >= 0 ? channelAlias : GetAliasIndex(preset, part.name);
        }
        private static bool IsExplicitFacialName(string shape)
        {
            return TryParseFacialPart(shape, out var part) &&
                Aliases.Keys.Any(preset => GetFacialAliasIndex(preset, part) >= 0);
        }
        private static bool SafeComposite<T>(IEnumerable<T> candidates, Func<T, string> shape)
        {
            var names = candidates.Select(shape).Distinct().ToArray();
            if (names.Length == 1) return true;
            // 同じ部位に複数の完成形・派生形がある場合は合成しない。
            return names.All(n => FacialChannel(n) != null) &&
                names.GroupBy(FacialChannel).All(g => g.Count() == 1);
        }
        private static T[] PreferCombined<T>(T[] candidates, Func<T, string> shape)
        {
            // ALLは目・口・眉を含む完成形。部分Shapeと重ねると二重に変形する。
            var combined = candidates.Where(c => FacialChannel(shape(c)) == "all").ToArray();
            return combined.Length > 0 ? combined : candidates;
        }
        private sealed class FacialPartInfo
        {
            internal string channel;
            internal string name;
            internal string side;
            internal int suffixNumber;
            internal bool isFclAll;
        }
        private sealed class FacialCandidate
        {
            internal SkinnedMeshRenderer skin;
            internal string shape;
            internal string channel;
            internal string canonicalName;
            internal string side;
            internal int aliasOrder;
            internal int suffixNumber;
            internal bool isFclAll;
            // 1 = HEAD(2ac121c) の候補（マーカーあり／既存割当あり）、0 = 条件付き追加したマーカー無し Renderer。
            internal int headPriority;
        }
        private static readonly string[] VisemeNames = { "sil", "pp", "ff", "th", "dd", "kk", "ch", "ss", "nn", "rr", "aa", "ih", "ou", "ee", "oh" };
        private static readonly char[] FacialSeparators = { '_', '-', '.', ' ', '/' };

        private static bool TryParseFacialPart(string shape, out FacialPartInfo part)
        {
            part = null;
            if (string.IsNullOrWhiteSpace(shape)) return false;
            string source = shape.Trim();
            string side = null;
            int suffixNumber = 0;
            bool changed;
            do
            {
                changed = false;
                if (TryRemoveSideSuffix(source, out var withoutSide, out var removedSide))
                {
                    source = withoutSide;
                    side = removedSide;
                    changed = true;
                    continue;
                }
                string trimmed = source.TrimEnd(FacialSeparators);
                if (!string.Equals(trimmed, source, StringComparison.Ordinal))
                {
                    source = trimmed;
                    changed = true;
                    continue;
                }
                int digitStart = source.Length;
                while (digitStart > 0 && char.IsDigit(source[digitStart - 1])) digitStart--;
                if (digitStart < source.Length)
                {
                    if (int.TryParse(source.Substring(digitStart), out var parsed)) suffixNumber = parsed;
                    source = source.Substring(0, digitStart);
                    changed = true;
                }
            } while (changed);

            source = source.TrimEnd(FacialSeparators);
            if (string.IsNullOrEmpty(source)) return false;
            var tokens = source.Split(FacialSeparators, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length == 0) return false;

            string channel = null;
            string name = null;
            bool isFclAll = false;
            if (tokens[0].Equals("fcl", StringComparison.OrdinalIgnoreCase))
            {
                if (tokens.Length < 3) return false;
                if (tokens[1].Equals("all", StringComparison.OrdinalIgnoreCase))
                {
                    channel = "all";
                    isFclAll = true;
                    name = string.Join("_", tokens.Skip(2));
                }
                else if (TryNormalizeChannel(tokens[1], out channel))
                    name = string.Join("_", tokens.Skip(2));
            }
            else if (TryNormalizeChannel(tokens[0], out channel))
                name = string.Join("_", tokens.Skip(1));
            else
            {
                foreach (string suffixChannel in new[] { "eye", "brow", "mouth", "mth", "brw" })
                {
                    if (!source.EndsWith(suffixChannel, StringComparison.OrdinalIgnoreCase) || source.Length <= suffixChannel.Length) continue;
                    channel = suffixChannel == "mouth" ? "mth" : suffixChannel == "brow" ? "brw" : suffixChannel;
                    name = source.Substring(0, source.Length - suffixChannel.Length).TrimEnd(FacialSeparators);
                    break;
                }
            }

            if (string.IsNullOrWhiteSpace(channel) || string.IsNullOrWhiteSpace(name)) return false;
            part = new FacialPartInfo { channel = channel, name = name, side = side, suffixNumber = suffixNumber, isFclAll = isFclAll };
            return true;
        }
        private static bool TryNormalizeChannel(string channel, out string normalized)
        {
            normalized = channel.ToLowerInvariant();
            if (normalized == "mouth") normalized = "mth";
            else if (normalized == "brow") normalized = "brw";
            return normalized == "eye" || normalized == "mth" || normalized == "brw";
        }
        private static bool TryRemoveSideSuffix(string value, out string remainder, out string side)
        {
            remainder = value;
            side = null;
            foreach (string word in new[] { "Left", "Right" })
            {
                if (!value.EndsWith(word, StringComparison.OrdinalIgnoreCase) || value.Length <= word.Length) continue;
                remainder = value.Substring(0, value.Length - word.Length).TrimEnd(FacialSeparators);
                side = word.ToLowerInvariant();
                return true;
            }
            if (value.Length > 2 && (value[value.Length - 1] == 'L' || value[value.Length - 1] == 'l' || value[value.Length - 1] == 'R' || value[value.Length - 1] == 'r') &&
                (value[value.Length - 2] == '_' || value[value.Length - 2] == '.' || value[value.Length - 2] == '-'))
            {
                side = char.ToLowerInvariant(value[value.Length - 1]).ToString();
                remainder = value.Substring(0, value.Length - 2).TrimEnd(FacialSeparators);
                return true;
            }
            return false;
        }
        private static int GetAliasIndex(string preset, string name)
        {
            if (!Aliases.TryGetValue(preset, out var aliases)) return -1;
            string normalized = Normalize(name);
            for (int i = 0; i < aliases.Length; i++)
                if (Normalize(aliases[i]) == normalized) return i;
            return -1;
        }
        private static bool IsFacePreset(string preset) => Aliases.ContainsKey(preset);
        private static bool IsVisemeShape(string shape)
        {
            if (VisemeNames.Any(preset => Matches(preset, shape))) return true;
            string normalized = Normalize(shape);
            return VisemeNames.Any(name => normalized == name || normalized == "vrcv" + name);
        }
        private static bool IsBlinkShape(string shape)
        {
            if (TryParseFacialPart(shape, out var part) && part.channel == "eye" &&
                GetFacialAliasIndex("blink", part) >= 0)
                return true;
            if (Matches("blink", shape)) return true;
            string normalized = Normalize(shape);
            return normalized.StartsWith("blink", StringComparison.Ordinal) || normalized.EndsWith("blink", StringComparison.Ordinal) ||
                normalized.Contains("eyeblink") || normalized.Contains("eyeclose");
        }
        private static bool IsMarkerShape(string shape)
        {
            return IsVisemeShape(shape) || IsBlinkShape(shape) || IsExplicitFacialName(shape);
        }
        private static bool HasFaceMarker(Mesh mesh)
        {
            if (!mesh) return false;
            for (int i = 0; i < mesh.blendShapeCount; i++)
                if (IsMarkerShape(mesh.GetBlendShapeName(i))) return true;
            return false;
        }
        internal delegate void BlendShapeFrameReader(Mesh mesh, int shape, int frame,
            Vector3[] delta, Vector3[] normals, Vector3[] tangents);
        internal static readonly BlendShapeFrameReader NativeFrameReader =
            (mesh, shape, frame, delta, normals, tangents) =>
                mesh.GetBlendShapeFrameVertices(shape, frame, delta, normals, tangents);

        internal static bool TryGetBlendShapeDeltas(Mesh mesh, int shapeIndex,
            BlendShapeFrameReader reader, out Vector3[][] frames)
        {
            frames = null;
            if (!mesh || shapeIndex < 0 || shapeIndex >= mesh.blendShapeCount) return false;
            try
            {
                var count = mesh.GetBlendShapeFrameCount(shapeIndex);
                var result = new Vector3[Math.Max(1, count)][];
                for (int frame = 0; frame < result.Length; frame++)
                {
                    var deltas = new Vector3[mesh.vertexCount];
                    var normals = new Vector3[mesh.vertexCount];
                    var tangents = new Vector3[mesh.vertexCount];
                    if (frame < count)
                        (reader ?? NativeFrameReader)(mesh, shapeIndex, frame, deltas, normals, tangents);
                    result[frame] = deltas;
                }
                frames = result;
                return true;
            }
            catch
            {
                return false;
            }
        }

        internal sealed class FaceRegion
        {
            internal Bounds Bounds;
            internal Transform Space;
            internal bool Contains(Vector3 worldPoint)
            {
                return Space && Bounds.Contains(Space.InverseTransformPoint(worldPoint));
            }
        }
        internal sealed class FaceAnalysis
        {
            internal FaceRegion Region;
            internal bool HasFaceMarkers;
            internal HashSet<Transform> StrictHeadBones;
            // HEAD(2ac121c) が候補にしていた Renderer（顔マーカーあり／既存割当あり）。
            // これらは常に HEAD と同じ扱いとし、条件付き追加はこの集合外の Renderer にだけ適用する。
            internal HashSet<SkinnedMeshRenderer> HeadRendererSet;
            internal readonly HashSet<SkinnedMeshRenderer> DeltaFailed = new HashSet<SkinnedMeshRenderer>();
            internal BlendShapeFrameReader Reader = NativeFrameReader;
            private readonly Dictionary<Mesh, Vector3[]> verticesCache = new Dictionary<Mesh, Vector3[]>();
            private readonly Dictionary<Mesh, BoneWeight[]> boneWeightsCache = new Dictionary<Mesh, BoneWeight[]>();
            private Vector3[] scratchDelta;
            private Vector3[] scratchNormals;
            private Vector3[] scratchTangents;

            internal bool TryGetVertices(Mesh mesh, out Vector3[] vertices)
            {
                if (verticesCache.TryGetValue(mesh, out vertices)) return vertices != null;
                try
                {
                    vertices = mesh.vertices;
                    verticesCache[mesh] = vertices;
                    return vertices != null;
                }
                catch
                {
                    verticesCache[mesh] = null;
                    vertices = null;
                    return false;
                }
            }

            internal BoneWeight[] GetBoneWeights(Mesh mesh)
            {
                if (!boneWeightsCache.TryGetValue(mesh, out var weights))
                    boneWeightsCache[mesh] = weights = mesh.boneWeights;
                return weights;
            }

            internal bool TryReadShapeFrames(Mesh mesh, int shapeIndex, Action<Vector3[], int> onFrame, out int frameCount)
            {
                frameCount = 0;
                if (!mesh || shapeIndex < 0 || shapeIndex >= mesh.blendShapeCount) return false;
                try
                {
                    int count = mesh.GetBlendShapeFrameCount(shapeIndex);
                    int vertexCount = mesh.vertexCount;
                    if (scratchDelta == null || scratchDelta.Length != vertexCount)
                    {
                        scratchDelta = new Vector3[vertexCount];
                        scratchNormals = new Vector3[vertexCount];
                        scratchTangents = new Vector3[vertexCount];
                    }
                    int iterations = Math.Max(1, count);
                    var reader = Reader ?? NativeFrameReader;
                    for (int frame = 0; frame < iterations; frame++)
                    {
                        if (frame < count)
                            reader(mesh, shapeIndex, frame, scratchDelta, scratchNormals, scratchTangents);
                        else
                            Array.Clear(scratchDelta, 0, vertexCount);
                        onFrame(scratchDelta, vertexCount);
                    }
                    frameCount = iterations;
                    return true;
                }
                catch
                {
                    return false;
                }
            }
        }

        private static Transform FindHead(GameObject root)
        {
            if (!root) return null;
            foreach (var animator in root.GetComponentsInChildren<Animator>(true))
            {
                if (!animator || !animator.isHuman || !animator.avatar ||
                    !animator.avatar.isValid || !animator.avatar.isHuman) continue;
                var head = animator.GetBoneTransform(HumanBodyBones.Head);
                if (head) return head;
            }
            return root.GetComponentsInChildren<Transform>(true)
                .FirstOrDefault(t => IsHeadBoneName(t.name));
        }
        private static bool IsHeadBoneName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            return name.Split(FacialSeparators, StringSplitOptions.RemoveEmptyEntries)
                .Any(part => part.Equals("head", StringComparison.OrdinalIgnoreCase) ||
                             part == "\u982d" || part == "\u5934" || part == "\u3042\u305f\u307e");
        }
        // Head に加えて Humanoid の左右 Eye と Jaw を「頭部」ボーンとして合算するのは意図的な設計。
        // 顎にウェイトされた分割口メッシュは正当な顔の一部であり、Head 単独のウェイトで判定すると
        // こうしたメッシュを候補から落としてしまうため、監督判断で合算を維持する。
        // 顔と見なすには合算ウェイトが厳密な過半（> 0.5）であることを要し、ちょうど 50% は採用しない。
        private static HashSet<Transform> FindStrictHeadBones(GameObject root, Transform head)
        {
            var bones = new HashSet<Transform>();
            if (head) bones.Add(head);
            foreach (var animator in root.GetComponentsInChildren<Animator>(true))
            {
                if (!animator || !animator.isHuman || !animator.avatar ||
                    !animator.avatar.isValid || !animator.avatar.isHuman) continue;
                foreach (var bone in new[] { HumanBodyBones.Head, HumanBodyBones.LeftEye,
                                              HumanBodyBones.RightEye, HumanBodyBones.Jaw })
                {
                    var transform = animator.GetBoneTransform(bone);
                    if (transform) bones.Add(transform);
                }
                break;
            }
            return bones.Count > 0 ? bones : null;
        }
        private static FaceRegion TryBuildFaceRegion(Transform space,
            IEnumerable<SkinnedMeshRenderer> faceSkins, FaceAnalysis analysis)
        {
            bool has = false;
            var bounds = new Bounds();
            foreach (var skin in faceSkins ?? Enumerable.Empty<SkinnedMeshRenderer>())
            {
                var mesh = skin ? skin.sharedMesh : null;
                if (!mesh || !mesh.isReadable) continue;
                Matrix4x4 skinToSpace = space.worldToLocalMatrix * skin.transform.localToWorldMatrix;
                for (int i = 0; i < mesh.blendShapeCount; i++)
                {
                    if (!IsMarkerShape(mesh.GetBlendShapeName(i))) continue;
                    if (!analysis.TryGetVertices(mesh, out var vertices))
                    {
                        analysis.DeltaFailed.Add(skin);
                        continue;
                    }
                    if (!analysis.TryReadShapeFrames(mesh, i, (deltas, len) =>
                    {
                        int limit = Math.Min(vertices.Length, len);
                        for (int v = 0; v < limit; v++)
                        {
                            if (deltas[v].sqrMagnitude <= 1e-12f) continue;
                            var baseLocal = skinToSpace.MultiplyPoint3x4(vertices[v]);
                            var morphedLocal = skinToSpace.MultiplyPoint3x4(vertices[v] + deltas[v]);
                            if (!has) { bounds = new Bounds(baseLocal, Vector3.zero); has = true; }
                            else bounds.Encapsulate(baseLocal);
                            bounds.Encapsulate(morphedLocal);
                        }
                    }, out _))
                    {
                        analysis.DeltaFailed.Add(skin);
                        continue;
                    }
                }
            }
            if (!has) return null;
            var size = bounds.size;
            size = new Vector3(Mathf.Max(size.x, 0.02f), Mathf.Max(size.y, 0.02f), Mathf.Max(size.z, 0.02f)) * 1.6f;
            bounds.size = size;
            return new FaceRegion { Bounds = bounds, Space = space };
        }
        internal static FaceAnalysis BuildFaceAnalysis(GameObject root,
            IEnumerable<SkinnedMeshRenderer> faceSkins, BlendShapeFrameReader reader,
            IEnumerable<SkinnedMeshRenderer> assigned = null)
        {
            var analysis = new FaceAnalysis();
            if (reader != null) analysis.Reader = reader;
            var skins = (faceSkins ?? Enumerable.Empty<SkinnedMeshRenderer>()).ToArray();
            analysis.HasFaceMarkers = skins.Any(s => s && HasFaceMarker(s.sharedMesh));
            var assignedSet = assigned == null ? null : new HashSet<SkinnedMeshRenderer>(assigned);
            analysis.HeadRendererSet = new HashSet<SkinnedMeshRenderer>(
                skins.Where(s => s && (assignedSet != null && assignedSet.Contains(s) || HasFaceMarker(s.sharedMesh))));
            var head = FindHead(root);
            analysis.StrictHeadBones = FindStrictHeadBones(root, head);
            var space = head ? head : (root ? root.transform : null);
            if (space) analysis.Region = TryBuildFaceRegion(space, skins, analysis);
            return analysis;
        }
        private static bool HasHeadSkinWeight(SkinnedMeshRenderer skin, HashSet<Transform> headBones,
            int shapeIndex, FaceAnalysis analysis)
        {
            var mesh = skin ? skin.sharedMesh : null;
            if (!mesh || !mesh.isReadable || headBones == null || headBones.Count == 0) return false;
            var bones = skin.bones;
            var boneWeights = analysis.GetBoneWeights(mesh);
            if (bones == null || bones.Length == 0 || boneWeights == null || boneWeights.Length != mesh.vertexCount) return false;
            var relevant = new bool[mesh.vertexCount];
            if (!analysis.TryReadShapeFrames(mesh, shapeIndex, (delta, len) =>
            {
                bool hasDelta = false;
                int limit = Math.Min(len, relevant.Length);
                for (int v = 0; v < limit; v++)
                    if (delta[v].sqrMagnitude > 1e-12f) { relevant[v] = true; hasDelta = true; }
                if (!hasDelta)
                    for (int v = 0; v < relevant.Length; v++) relevant[v] = true;
            }, out _))
            {
                analysis.DeltaFailed.Add(skin);
                return false;
            }

            double headWeight = 0, totalWeight = 0;
            for (int v = 0; v < relevant.Length; v++)
            {
                if (!relevant[v]) continue;
                var weights = boneWeights[v];
                AddBoneWeight(weights.boneIndex0, weights.weight0);
                AddBoneWeight(weights.boneIndex1, weights.weight1);
                AddBoneWeight(weights.boneIndex2, weights.weight2);
                AddBoneWeight(weights.boneIndex3, weights.weight3);
            }
            // 厳密な過半のみを顔と見なす（HEAD の >= 0.5 は 50% 境界を通していた回帰）。
            return totalWeight > 1e-6 && headWeight / totalWeight > 0.5;

            void AddBoneWeight(int boneIndex, float weight)
            {
                if (weight <= 0 || boneIndex < 0 || boneIndex >= bones.Length) return;
                totalWeight += weight;
                if (headBones.Contains(bones[boneIndex])) headWeight += weight;
            }
        }
        private static bool IsMostlyInsideFaceRegion(SkinnedMeshRenderer skin, int shapeIndex,
            FaceRegion region, FaceAnalysis analysis)
        {
            var mesh = skin.sharedMesh;
            if (!analysis.TryGetVertices(mesh, out var vertices))
            {
                analysis.DeltaFailed.Add(skin);
                return false;
            }
            if (!region.Space) return false;
            Matrix4x4 skinToSpace = region.Space.worldToLocalMatrix * skin.transform.localToWorldMatrix;
            bool allInside = true;
            if (!analysis.TryReadShapeFrames(mesh, shapeIndex, (deltas, len) =>
            {
                if (!allInside) return;
                int inside = 0, total = 0;
                int limit = Math.Min(len, vertices.Length);
                for (int v = 0; v < limit; v++)
                {
                    if (deltas[v].sqrMagnitude <= 1e-12f) continue;
                    total++;
                    if (region.Bounds.Contains(skinToSpace.MultiplyPoint3x4(vertices[v] + deltas[v]))) inside++;
                }
                if (total == 0 || inside * 2 <= total) allInside = false;
            }, out int frameCount))
            {
                analysis.DeltaFailed.Add(skin);
                return false;
            }
            return frameCount > 0 && allInside;
        }
        internal static bool IsFaceShape(SkinnedMeshRenderer skin, int shapeIndex, FaceAnalysis analysis)
        {
            var mesh = skin ? skin.sharedMesh : null;
            if (!mesh || shapeIndex < 0 || shapeIndex >= mesh.blendShapeCount) return true;
            if (IsMarkerShape(mesh.GetBlendShapeName(shapeIndex))) return true;
            if (analysis == null) return HasFaceMarker(mesh);
            // マーカーが皆無なら HEAD と完全に同じ挙動（全 Renderer を候補にする）。
            if (!analysis.HasFaceMarkers) return true;
            // HEAD で候補だった Renderer（マーカーあり／既存割当あり）は常に HEAD と同じ扱い。
            // 瞬きだけから作った領域で、マーカー付きメッシュの正当な口の Smile を落とさないため。
            if (analysis.HeadRendererSet != null && analysis.HeadRendererSet.Contains(skin)) return true;
            // 以下が「マーカー無し Renderer の条件付き追加」。領域と Head ウェイトの両方を満たす場合だけ採用。
            if (analysis.DeltaFailed.Contains(skin)) return false;
            if (analysis.Region == null) return false;
            if (!IsMostlyInsideFaceRegion(skin, shapeIndex, analysis.Region, analysis)) return false;
            return analysis.StrictHeadBones != null &&
                HasHeadSkinWeight(skin, analysis.StrictHeadBones, shapeIndex, analysis);
        }
        private static SkinnedMeshRenderer[] FindFaceRenderers(GameObject root, VrmExportOptions options,
            out HashSet<SkinnedMeshRenderer> assigned)
        {
            if (!root)
            {
                assigned = new HashSet<SkinnedMeshRenderer>();
                return Array.Empty<SkinnedMeshRenderer>();
            }
            assigned = new HashSet<SkinnedMeshRenderer>();
            foreach (var binding in options?.expressions ?? new List<ExpressionBinding>())
            {
                if (binding == null || !IsFacePreset(binding.preset)) continue;
                var node = AvatarIds.Resolve(root.transform, binding.rendererId);
                var skin = node ? node.GetComponent<SkinnedMeshRenderer>() : null;
                if (skin) assigned.Add(skin);
            }
            var renderers = root.GetComponentsInChildren<SkinnedMeshRenderer>(true)
                .Where(s => s && s.enabled && s.gameObject.activeInHierarchy && s.sharedMesh)
                .ToArray();
            if (!renderers.Any(s => HasFaceMarker(s.sharedMesh))) return renderers;
            // A face marker ranks a renderer, it does not exclude the others:
            // split expression meshes may have their only matching shape on a
            // renderer without a marker. Markers/assignments are evaluated first
            // so the single-face-mesh behavior keeps preferring them.
            var assignedSet = assigned;
            return renderers.OrderByDescending(s => assignedSet.Contains(s) || HasFaceMarker(s.sharedMesh)).ToArray();
        }
        private static bool TryCreateFacialCandidate(string preset, SkinnedMeshRenderer skin, string shape, out FacialCandidate candidate)
        {
            candidate = null;
            if (TryParseFacialPart(shape, out var part))
            {
                if (part.channel == "all" && !part.isFclAll) return false;
                int aliasOrder = GetFacialAliasIndex(preset, part);
                if (aliasOrder < 0) return false;
                candidate = new FacialCandidate
                {
                    skin = skin, shape = shape, channel = part.channel, canonicalName = Normalize(part.name), side = part.side,
                    aliasOrder = aliasOrder, suffixNumber = part.suffixNumber, isFclAll = part.isFclAll
                };
                return true;
            }
            int fullFaceAlias = GetAliasIndex(preset, shape);
            if (fullFaceAlias < 0) return false;
            candidate = new FacialCandidate { skin = skin, shape = shape, aliasOrder = fullFaceAlias, suffixNumber = 0 };
            return true;
        }
        private static FacialCandidate[] FindFacialCandidates(string preset, IEnumerable<SkinnedMeshRenderer> faceRenderers,
            FaceAnalysis analysis, ShapeCache shapeCache)
        {
            var candidates = new List<FacialCandidate>();
            foreach (var skin in faceRenderers ?? Enumerable.Empty<SkinnedMeshRenderer>())
            {
                if (!skin || !skin.sharedMesh) continue;
                // マーカー皆無のときは HEAD と同じ候補選択を行うため、優先度を付けない。
                int headPriority = 0;
                if (analysis != null && analysis.HasFaceMarkers && analysis.HeadRendererSet != null)
                    headPriority = analysis.HeadRendererSet.Contains(skin) ? 1 : 0;
                for (int i = 0; i < skin.sharedMesh.blendShapeCount; i++)
                {
                    string shape = skin.sharedMesh.GetBlendShapeName(i);
                    if (!shapeCache.Effective(skin.sharedMesh, shape) || !TryCreateFacialCandidate(preset, skin, shape, out var candidate)) continue;
                    if (!IsFaceShape(skin, i, analysis)) continue;
                    candidate.headPriority = headPriority;
                    candidates.Add(candidate);
                }
            }
            return candidates.ToArray();
        }
        private static FacialCandidate[] SelectFacialCandidates(FacialCandidate[] candidates, out string[] rejectedNames)
        {
            var selected = new List<FacialCandidate>();
            candidates = candidates ?? Array.Empty<FacialCandidate>();
            var allCandidates = candidates;
            // HEAD の候補（マーカーあり／既存割当あり）が1件でもあれば、条件付き追加した
            // マーカー無し Renderer で HEAD の選択を上書きしない。HEAD の候補同士は同優先度。
            int topPriority = candidates.Length == 0 ? 0 : candidates.Max(c => c.headPriority);
            if (topPriority > 0)
                candidates = candidates.Where(c => c.headPriority == topPriority).ToArray();
            var fullFace = candidates.Where(c => c.channel == null).ToArray();
            if (fullFace.Length > 0)
            {
                // A full-face morph is one expression. If auxiliary renderers repeat the same
                // shape name, bind it once instead of driving the duplicate on every renderer.
                var fullFaceWinner = SelectCandidateGroup(fullFace, c => "full|" + c.shape);
                selected.Add(fullFaceWinner[0]);
            }
            else
            {
                var allFace = candidates.Where(c => c.isFclAll).ToArray();
                if (allFace.Length > 0)
                    selected.AddRange(SelectCandidateGroup(allFace, c => "all|" + c.shape));
                else
                {
                    foreach (string channel in new[] { "brw", "eye", "mth" })
                    {
                        var channelCandidates = candidates.Where(c => c.channel == channel).ToArray();
                        if (channelCandidates.Length == 0) continue;
                        selected.AddRange(SelectCandidateGroup(channelCandidates, c =>
                            channel + "|" + c.aliasOrder + "|" + c.suffixNumber + "|" + c.canonicalName + "|" + (string.IsNullOrEmpty(c.side) ? "single" : "sided")));
                    }
                }
            }
            var chosen = new HashSet<FacialCandidate>(selected);
            rejectedNames = allCandidates.Where(c => !chosen.Contains(c)).Select(c => c.shape).Distinct().ToArray();
            return selected.ToArray();
        }
        private static FacialCandidate[] SelectCandidateGroup(FacialCandidate[] candidates, Func<FacialCandidate, string> key)
        {
            var winner = candidates.GroupBy(c => key(c) + "|" + c.headPriority).Select(g => new
            {
                items = g.ToArray(),
                headPriority = g.Max(c => c.headPriority),
                aliasOrder = g.Min(c => c.aliasOrder),
                suffixNumber = g.Min(c => c.suffixNumber),
                name = g.Select(c => c.shape).OrderBy(n => n, StringComparer.Ordinal).First(),
                key = g.Key
            }).OrderByDescending(g => g.headPriority).ThenBy(g => g.aliasOrder).ThenBy(g => g.suffixNumber).ThenBy(g => g.name, StringComparer.Ordinal).ThenBy(g => g.key, StringComparer.Ordinal).First();
            return winner.items;
        }
        private static void ReportFacialAmbiguity(AvatarReport report, string preset, FacialCandidate[] chosen, string[] rejected)
        {
            if (rejected == null || rejected.Length == 0) return;
            string chosenNames = string.Join(", ", chosen.Select(c => c.shape).Distinct());
            report.Add(Severity.Info, "AUTO_EXPRESSION_AMBIGUOUS_CHOSEN", preset,
                "Chosen: " + chosenNames + "; rejected: " + string.Join(", ", rejected));
        }
        private static void ReportUnmarkedRenderer(AvatarReport report, string preset, SkinnedMeshRenderer skin, string shape)
        {
            if (report == null || !skin || HasFaceMarker(skin.sharedMesh)) return;
            report.Add(Severity.Warning, "AUTO_EXPRESSION_UNMARKED_RENDERER", preset,
                skin.name + " / " + shape + " は顔マーカーのないRendererのBlendShapeです。表情タブで割当を確認してください。");
        }

        private static void AssignFacialFallback(GameObject root, VrmExportOptions options, AvatarReport report)
        {
            if (!root || options == null || report == null) return;
            var shapeCache = new ShapeCache();
            // HEAD(2ac121c) と同じく、最終フォールバックの時点で割当済み Renderer を取り直す。
            // 直前のクリップ割当で追加された Renderer を候補に含めるため、クリップ割当前の
            // スナップショット（faceSkins / FaceAnalysis.HeadRendererSet）を使い回さない。
            var faceSkins = FindFaceRenderers(root, options, out var assignedRenderers);
            var analysis = BuildFaceAnalysis(root, faceSkins, NativeFrameReader, assignedRenderers);
            foreach (string preset in VrmExporter.Presets.Where(p => p != "neutral" && p != "blinkLeft" && p != "blinkRight" && !p.StartsWith("look", StringComparison.Ordinal)))
            {
                if (ExpressionAssignmentStatus.AutoExcluded(options, preset)) continue;
                if (options.expressions.Any(e => e.preset == preset) || options.expressionMaterials.Any(e => e.preset == preset)) continue;
                var allCandidates = FindFacialCandidates(preset, faceSkins, analysis, shapeCache);
                var candidates = SelectFacialCandidates(allCandidates, out var rejected);
                if (candidates.Length == 0) continue;
                foreach (var c in candidates)
                {
                    options.expressions.Add(new ExpressionBinding { preset=preset, rendererId=AvatarIds.Of(root.transform,c.skin.transform), blendShape=c.shape });
                    ReportUnmarkedRenderer(report, preset, c.skin, c.shape);
                }
                ReportFacialAmbiguity(report, preset, candidates, rejected);
                report.Add(Severity.Info, "AUTO_FACIAL_FALLBACK", preset,
                    $"顔BlendShape {candidates.Length}件を補完: " + string.Join(" / ", candidates.Take(8).Select(c => c.skin.name + ":" + c.shape)));
            }
            var missing = ExpressionAssignmentStatus.MissingEmotions(root, options);
            if (missing.Length > 0)
            {
                var faceCandidates = faceSkins.OrderByDescending(s => s.sharedMesh.blendShapeCount).Take(2).ToArray();
                report.Add(Severity.Warning, "FACIAL_PRESETS_UNRESOLVED", root.name,
                    "未割当の感情表情: " + string.Join(", ", missing) + "。表情タブでクリップまたはBlendShapeを指定してください。候補: " +
                    string.Join(" / ", faceCandidates.Select(s => s.name + " (" + s.sharedMesh.blendShapeCount + "): " +
                        string.Join(", ", Enumerable.Range(0, Mathf.Min(24, s.sharedMesh.blendShapeCount))
                            .Select(i => s.sharedMesh.GetBlendShapeName(i))))));
                if (options.removeUnusedBlendShapes && faceCandidates.Any())
                {
                    options.removeUnusedBlendShapes = false;
                    report.Add(Severity.Warning, "FACIAL_SHAPES_PRESERVED", root.name,
                        "感情表情が未割当で多数の候補があるため、今回の出力では未使用BlendShape削除を停止しました。手動割当または自動検出後に再度有効にできます。");
                }
            }
        }
        private static bool UsesBlendShapes(SerializedProperty property) => property == null ||
            (property.propertyType == SerializedPropertyType.Enum && property.enumValueIndex >= 0 && property.enumValueIndex < property.enumNames.Length &&
             property.enumNames[property.enumValueIndex].IndexOf("blend", StringComparison.OrdinalIgnoreCase) >= 0);
        internal static float SampleTime(AnimationClip clip)
        {
            var curves = AnimationUtility.GetCurveBindings(clip).Where(b => (b.type == typeof(SkinnedMeshRenderer) && b.propertyName.StartsWith("blendShape.", StringComparison.Ordinal)) || (typeof(Renderer).IsAssignableFrom(b.type) && b.propertyName.StartsWith("material._Color.", StringComparison.Ordinal)))
                .Select(b => new { curve = AnimationUtility.GetEditorCurve(clip, b), shape = b.propertyName.StartsWith("blendShape.", StringComparison.Ordinal) })
                .Where(c => c.curve != null).ToArray();
            var times = curves.SelectMany(c => c.curve.keys.Select(k => k.time)).Concat(new[] {0f, clip.length}).Where(t => t >= 0 && t <= clip.length).Distinct();
            float best = 0; double score = -1;
            foreach (float time in times)
            {
                // A blue/dark cheek can lower RGB: maximizing brightness would select neutral.
                double candidate = curves.Sum(c => c.shape ? (double)Mathf.Max(0, c.curve.Evaluate(time)) / 100.0
                    : Mathf.Abs(c.curve.Evaluate(time) - c.curve.Evaluate(0)));
                if (candidate > score) { score = candidate; best = time; }
            }
            return best;
        }
        internal static bool HasBothEyeBones(GameObject root) =>
            TryGetBothEyeBones(root, out _, out _);

        internal static bool TryGetBothEyeBones(GameObject root, out Transform leftEye, out Transform rightEye)
        {
            leftEye = rightEye = null;
            if (!root) return false;
            foreach (var animator in root.GetComponentsInChildren<Animator>(true))
            {
                if (!animator || !animator.isHuman || !animator.avatar || !animator.avatar.isValid || !animator.avatar.isHuman)
                    continue;
                var left = animator.GetBoneTransform(HumanBodyBones.LeftEye);
                var right = animator.GetBoneTransform(HumanBodyBones.RightEye);
                if (!left || !right || left == right) continue;
                if (left.transform != root.transform && !left.transform.IsChildOf(root.transform)) continue;
                if (right.transform != root.transform && !right.transform.IsChildOf(root.transform)) continue;
                leftEye = left;
                rightEye = right;
                return true;
            }
            return false;
        }

        internal static AvatarReport AssignSpringRoots(GameObject root, VrmExportOptions options)
        {
            if (!root || options == null) throw new ArgumentNullException();
            if (ModularAvatarBake.HasModularAvatarComponents(root)) throw new InvalidOperationException("MA衣装を反映してください（先に確定コピーを作成してください）。Meshia/AAOの設定はVRM出力時に自動適用されます。");
            var next = JsonUtility.FromJson<VrmExportOptions>(JsonUtility.ToJson(options));
            var report = new AvatarReport { avatarName = root.name };
            int count = AssignSprings(root, next, report);
            options.springCollisions = next.springCollisions;
            options.convertPhysBones = next.convertPhysBones;
            report.Add(Severity.Info, "AUTO_ROOTS_ASSIGNED", root.name, $"起点{count}件を検出。元の揺れパラメータ・手動設定を保持してコライダーを割り当てました。");
            return report;
        }
        private static int AssignSprings(GameObject root, VrmExportOptions next, AvatarReport report)
        {
            var sources = PhysicsSource.Read(root, report); PhysicsSource.AddManual(root, sources, next, report);
            foreach (var source in sources)
            {
                string id = AvatarIds.Of(root.transform, source.root);
                var binding = next.springCollisions.Find(b => b.rootId == id);
                if (binding == null && next.springCollisions.Any(b => {
                    var parent = AvatarIds.Resolve(root.transform, b.rootId);
                    return parent && source.root.IsChildOf(parent);
                })) {
                    report.Add(Severity.Info, "AUTO_ROOT_PARENT_PRESERVED", source.root.name, "既存の親起点の衝突設定を保持しました。");
                    continue;
                }
                if (binding == null)
                {
                    string path = AvatarIds.Label(root.transform, source.root).ToLowerInvariant();
                    bool legs = new[] { "skirt", "pleat", "pants", "trouser", "shorts", "stocking",
                        "sock", "shoe", "boot", "ankle", "garter", "スカート", "ズボン", "靴下", "靴" }
                        .Any(path.Contains);
                    bool arms = path.Contains("sleeve") || path.Contains("袖");
                    // 近い身体を衝突対象と推測しない。衣装名は節保護にだけ用いる。
                    binding = new SpringCollisionBinding { rootId = id, preserveJoints = legs || arms };
                    next.springCollisions.Add(binding);
                }
                foreach (var col in source.colliders.Where(c => c && AvatarAnalyzer.IsEnabled(c)))
                {
                    if (col.transform != root.transform && !col.transform.IsChildOf(root.transform)) continue;
                    // 同一オブジェクトに複数Colliderがある場合は、元のComponent単位の参照をそのまま出力処理へ任せる。
                    if (col.GetComponents<Component>().Count(c => c && (c.GetType().Name == "VRCPhysBoneCollider" || c.GetType().FullName == PhysicsSource.PortableCollider)) > 1)
                    {
                        report.Add(Severity.Info, "AUTO_COLLIDER_COMPONENT_REFERENCE", col.name, "同一オブジェクトの複数コライダーは、元の揺れ物のコンポーネント単位の参照を保持します。");
                        continue;
                    }
                    string cid = AvatarIds.Of(root.transform, col.transform);
                    if (!binding.colliderIds.Contains(cid)) binding.colliderIds.Add(cid);
                }
                report.Add(Severity.Info, "AUTO_PHYSICS", source.root.name, $"揺れ物を検出し、既存コライダー参照{source.colliders.Count}件を割り当てました。");
            }
            if (sources.Count > 0) next.convertPhysBones = true;
            else report.Add(Severity.Warning, "AUTO_ROOT_NONE", root.name, "有効なVRC/Portable揺れ物がありません。MAベイク後のアバターとコンポーネントの有効状態を確認してください。");
            return sources.Count;
        }
        internal static AvatarReport AssignVisemesAndBlink(GameObject root, VrmExportOptions options)
        {
            return AssignVisemesAndBlink(root, options, null);
        }
        private static AvatarReport AssignVisemesAndBlink(GameObject root, VrmExportOptions options, AnimationClip[] expressionClips)
        {
            if (!root || options == null) throw new ArgumentNullException();
            ExpressionAssignmentStatus.NormalizeLists(options);
            var report = new AvatarReport();
            var shapeCache = new ShapeCache();
            var rejected = new List<string>();
            SkinnedMeshRenderer descriptorBlinkSkin = null;
            int descriptorBlinkIndex = -1;
            var descriptor = root.GetComponents<Component>().FirstOrDefault(c => c && c.GetType().Name == "VRCAvatarDescriptor");
            if (descriptor)
            {
                var so = new SerializedObject(descriptor);
                var skin = so.FindProperty("VisemeSkinnedMesh")?.objectReferenceValue as SkinnedMeshRenderer;
                var shapes = so.FindProperty("VisemeBlendShapes");
                // VRChat VisemeBlendShapes order: sil,PP,FF,TH,DD,kk,CH,SS,nn,RR,aa(10),E(11),ih(12),oh(13),ou(14).
                // VRM ih = い = VRC "ih"(12), VRM ee = え = VRC "E"(11).
                var names = new[] {"aa","ih","ou","ee","oh"}; var indices = new[] {10,12,14,11,13};
                if (UsesBlendShapes(so.FindProperty("lipSync")) && skin && shapes != null && shapes.isArray && shapes.arraySize >= 15)
                    for (int i = 0; i < names.Length; i++) AddDetected(names[i], skin, shapes.GetArrayElementAtIndex(indices[i]).stringValue, "descriptor viseme");
                var eyelids = so.FindProperty("customEyeLookSettings.eyelidsSkinnedMesh")?.objectReferenceValue as SkinnedMeshRenderer;
                var eyelidShapes = so.FindProperty("customEyeLookSettings.eyelidsBlendshapes");
                var eyelidType = so.FindProperty("customEyeLookSettings.eyelidType");
                if ((so.FindProperty("enableEyeLook") == null || so.FindProperty("enableEyeLook").boolValue) && eyelidType != null && UsesBlendShapes(eyelidType) && eyelids && eyelids.sharedMesh && eyelidShapes != null && eyelidShapes.isArray && eyelidShapes.arraySize > 0)
                {
                    var presets = new[] { "blink", "lookUp", "lookDown" };
                    for (int i = 0; i < presets.Length && i < eyelidShapes.arraySize; i++)
                    {
                        int index = eyelidShapes.GetArrayElementAtIndex(i).intValue;
                        if (index >= 0 && index < eyelids.sharedMesh.blendShapeCount)
                        {
                            if (presets[i] == "blink")
                            {
                                descriptorBlinkSkin = eyelids;
                                descriptorBlinkIndex = index;
                                if (!shapeCache.Get(eyelids.sharedMesh, index).effective)
                                    AddDetected(presets[i], eyelids, eyelids.sharedMesh.GetBlendShapeName(index), "descriptor eyelid");
                            }
                            else AddDetected(presets[i], eyelids, eyelids.sharedMesh.GetBlendShapeName(index), "descriptor eyelid");
                        }
                    }
                }
            }
            ResolveBlinkFamily(root, options, shapeCache, descriptorBlinkSkin, descriptorBlinkIndex, report, expressionClips,
                (name, skin, shape, family) => AddDetected(name, skin, shape, "blink family", family));
            foreach(var preset in new[] { "blink", "blinkLeft", "blinkRight" })
            {
                if(ExpressionAssignmentStatus.AutoExcluded(options, preset)) continue;
                if(options.expressions.Any(e=>e.preset==preset)) continue;
                if (report.findings.Any(f => f.code == "AUTO_EXPRESSION_UNRESOLVED" && f.path == preset)) continue;
                var candidates=root.GetComponentsInChildren<SkinnedMeshRenderer>(true)
                    .Where(r=>r.enabled && r.gameObject.activeInHierarchy && r.sharedMesh)
                    .SelectMany(r=>Enumerable.Range(0,r.sharedMesh.blendShapeCount).Select(i=>new {skin=r,index=i,shape=r.sharedMesh.GetBlendShapeName(i)}))
                    .Where(x=>Matches(preset,x.shape) && shapeCache.Effective(x.skin.sharedMesh,x.shape))
                    .Where(x=>preset=="blink" || (preset=="blinkLeft" ? BlinkSide(x.skin,x.index,root,shapeCache)<-1e-6f : BlinkSide(x.skin,x.index,root,shapeCache)>1e-6f)).ToArray();
                if(candidates.Length==1) AddDetected(preset,candidates[0].skin,candidates[0].shape);
            }
            foreach (string side in new[] { "blinkLeft", "blinkRight" })
            {
                string other = side == "blinkLeft" ? "blinkRight" : "blinkLeft";
                if (ExpressionAssignmentStatus.AutoExcluded(options, side) || options.expressions.Any(e => e.preset == side)) continue;
                if (report.findings.Any(f => f.code == "AUTO_EXPRESSION_UNRESOLVED" && f.path == side)) continue;
                var opposite = options.expressions.Where(e => e.preset == other).ToArray();
                if (opposite.Length != 1) continue;
                var target = AvatarIds.Resolve(root.transform, opposite[0].rendererId);
                var skin = target ? target.GetComponent<SkinnedMeshRenderer>() : null;
                if (!skin || !skin.sharedMesh) continue;
                float otherX = BlinkSide(skin, skin.sharedMesh.GetBlendShapeIndex(opposite[0].blendShape), root, shapeCache);
                var candidates = Enumerable.Range(0, skin.sharedMesh.blendShapeCount)
                    .Where(i => { string n = Normalize(skin.sharedMesh.GetBlendShapeName(i)); return n == "ウィンク" || n == "wink" || n == "blink"; })
                    .Where(i => shapeCache.Get(skin.sharedMesh, i).effective && OppositeSides(otherX, BlinkSide(skin, i, root, shapeCache))).ToArray();
                if (candidates.Length == 1) AddDetected(side, skin, skin.sharedMesh.GetBlendShapeName(candidates[0]), "geometric wink pair");
            }
            foreach (var item in rejected)
            {
                int split = item.IndexOf('|'); string preset = item.Substring(0, split);
                var replacement = options.expressions.FirstOrDefault(e => e.preset == preset);
                report.Add(Severity.Warning, "EXPRESSION_SHAPE_NO_EFFECT", preset, item.Substring(split + 1) +
                    (replacement == null ? " → unassigned; clip fallback may still be attempted." : " → " + replacement.blendShape));
            }
            if(!ExpressionAssignmentStatus.AutoExcluded(options, "blink") && !options.expressions.Any(e=>e.preset=="blink")) report.Add(Severity.Warning,"BLINK_NOT_FOUND","","まばたきを特定できません。表情タブで手動指定してください。");
            return report;
            void AddDetected(string name, SkinnedMeshRenderer skin, string shape, string source = "alias", string family = null)
            {
                if (!skin || !skin.sharedMesh || !skin.enabled || !skin.gameObject.activeInHierarchy ||
                    (skin.transform != root.transform && !skin.transform.IsChildOf(root.transform)) || skin.sharedMesh.GetBlendShapeIndex(shape)<0) return;
                if(ExpressionAssignmentStatus.AutoExcluded(options, name) || options.expressions.Any(e=>e.preset==name)) return;
                if (!shapeCache.Effective(skin.sharedMesh, shape)) { rejected.Add(name + "|" + source + ": " + skin.name + " / " + shape); return; }
                options.expressions.Add(new ExpressionBinding { preset=name,rendererId=AvatarIds.Of(root.transform,skin.transform),blendShape=shape });
                report.Add(Severity.Info,"AUTO_EXPRESSION",name,skin.name+" / "+shape+(string.IsNullOrEmpty(family)?"":" (family "+family+")"));
            }
        }
        private static string CompleteFamilyShape(CompleteBlinkFamily family, string preset)
        {
            if (family == null) return null;
            if (preset == "blink") return family.bothEyes?.shape;
            return preset == "blinkLeft" ? family.left?.shape : family.right?.shape;
        }
        private static int PositiveBlendShapeCurveCount(GameObject root, CompleteBlinkFamily family, AnimationClip[] clips)
        {
            var targets = new HashSet<string>(StringComparer.Ordinal);
            foreach (var candidate in new[] { family.bothEyes, family.left, family.right })
            {
                string path = AnimationUtility.CalculateTransformPath(candidate.skin.transform, root.transform);
                targets.Add(path + "\n" + candidate.shape);
            }
            int count = 0;
            foreach (var clip in clips ?? Array.Empty<AnimationClip>())
            {
                if (!clip) continue;
                foreach (var binding in AnimationUtility.GetCurveBindings(clip))
                {
                    const string prefix = "blendShape.";
                    if (binding.type != typeof(SkinnedMeshRenderer) || string.IsNullOrEmpty(binding.propertyName) ||
                        !binding.propertyName.StartsWith(prefix, StringComparison.Ordinal) ||
                        !targets.Contains(binding.path + "\n" + binding.propertyName.Substring(prefix.Length))) continue;
                    var curve = AnimationUtility.GetEditorCurve(clip, binding);
                    if (curve != null && curve.keys.Any(key => key.value > 0f)) count++;
                }
            }
            return count;
        }
        private static bool TryGetNormalizedFrameDeltas(BlinkShapeCandidate candidate, out Vector3[] result)
        {
            result = null;
            var mesh = candidate?.skin ? candidate.skin.sharedMesh : null;
            if (!mesh) return false;
            int frameCount = mesh.GetBlendShapeFrameCount(candidate.index);
            if (frameCount <= 0) return false;
            int frameIndex = 0;
            float frameWeight = mesh.GetBlendShapeFrameWeight(candidate.index, 0);
            for (int i = 1; i < frameCount; i++)
            {
                float weight = mesh.GetBlendShapeFrameWeight(candidate.index, i);
                if (weight > frameWeight) { frameWeight = weight; frameIndex = i; }
            }
            if (frameWeight <= 1e-6f || float.IsNaN(frameWeight) || float.IsInfinity(frameWeight)) return false;
            var deltas = new Vector3[mesh.vertexCount];
            mesh.GetBlendShapeFrameVertices(candidate.index, frameIndex, deltas,
                new Vector3[mesh.vertexCount], new Vector3[mesh.vertexCount]);
            float scale = 100f / frameWeight;
            for (int i = 0; i < deltas.Length; i++) deltas[i] *= scale;
            result = deltas;
            return true;
        }
        private static double BlinkFamilyResidual(CompleteBlinkFamily family)
        {
            var mesh = family.bothEyes?.skin ? family.bothEyes.skin.sharedMesh : null;
            if (!mesh || family.left?.skin?.sharedMesh != mesh || family.right?.skin?.sharedMesh != mesh ||
                !TryGetNormalizedFrameDeltas(family.bothEyes, out var blink) ||
                !TryGetNormalizedFrameDeltas(family.left, out var left) ||
                !TryGetNormalizedFrameDeltas(family.right, out var right) ||
                blink.Length != left.Length || blink.Length != right.Length) return double.PositiveInfinity;
            double residualSquared = 0, blinkSquared = 0;
            for (int i = 0; i < blink.Length; i++)
            {
                double dx = blink[i].x - left[i].x - right[i].x;
                double dy = blink[i].y - left[i].y - right[i].y;
                double dz = blink[i].z - left[i].z - right[i].z;
                residualSquared += dx * dx + dy * dy + dz * dz;
                double bx = blink[i].x, by = blink[i].y, bz = blink[i].z;
                blinkSquared += bx * bx + by * by + bz * bz;
            }
            return blinkSquared > 1e-12 ? Math.Sqrt(residualSquared / blinkSquared) : double.PositiveInfinity;
        }
        private static CompleteBlinkFamily PickBlinkFamilyByName(IEnumerable<CompleteBlinkFamily> families)
        {
            return families.OrderBy(f => f.bothEyes.shape, StringComparer.Ordinal)
                .ThenBy(f => f.key, StringComparer.Ordinal).First();
        }
        private static CompleteBlinkFamily ChooseAmbiguousBlinkFamily(GameObject root, List<CompleteBlinkFamily> complete,
            AnimationClip[] expressionClips, out string rule)
        {
            var usage = complete.Select(f => new { family = f, count = PositiveBlendShapeCurveCount(root, f, expressionClips) }).ToArray();
            int maxUsage = usage.Max(s => s.count);
            var usageWinners = usage.Where(s => s.count == maxUsage).ToArray();
            if (usageWinners.Length == 1)
            {
                rule = "animated blend-shape curve usage (" + maxUsage + " positive-value curves)";
                return usageWinners[0].family;
            }

            var residuals = usageWinners.Select(s => new { s.family, residual = BlinkFamilyResidual(s.family) }).ToArray();
            var comparable = residuals.Where(s => !double.IsNaN(s.residual) && !double.IsInfinity(s.residual)).ToArray();
            if (comparable.Length > 0)
            {
                double minimum = comparable.Min(s => s.residual);
                var residualWinners = comparable.Where(s => s.residual == minimum).ToArray();
                if (residualWinners.Length == 1)
                {
                    rule = "normalized vertex-delta residual (blink versus left plus right)";
                    return residualWinners[0].family;
                }
                rule = "ordinal family-name order after tied vertex-delta residuals";
                return PickBlinkFamilyByName(residualWinners.Select(s => s.family));
            }

            rule = "ordinal family-name order (vertex-delta residual unavailable)";
            return PickBlinkFamilyByName(usageWinners.Select(s => s.family));
        }
        private static void AddBlinkAmbiguousChosen(AvatarReport report, string preset, BlinkShapeCandidate chosen,
            string rule, IEnumerable<CompleteBlinkFamily> alternatives)
        {
            string otherNames = string.Join(" / ", alternatives
                .OrderBy(f => f.key, StringComparer.Ordinal)
                .Select(f => BlinkFamilyLabel(f.bothEyes.shape) + ": " + CompleteFamilyShape(f, preset)));
            report.Add(Severity.Warning, "AUTO_EXPRESSION_AMBIGUOUS_CHOSEN", preset,
                "複数の完全なまばたきファミリーから " + rule + " により「" + chosen.shape + "」を選択しました。代替候補: " +
                (string.IsNullOrEmpty(otherNames) ? "なし" : otherNames) + "。Expressionsタブで確認してください。");
        }
        private static void ResolveBlinkFamily(GameObject root, VrmExportOptions options, ShapeCache shapeCache,
            SkinnedMeshRenderer descriptorSkin, int descriptorIndex, AvatarReport report, AnimationClip[] expressionClips,
            Action<string, SkinnedMeshRenderer, string, string> addDetected)
        {
            var candidates = new List<BlinkShapeCandidate>();
            foreach (var skin in root.GetComponentsInChildren<SkinnedMeshRenderer>(true)
                .Where(r => r.enabled && r.gameObject.activeInHierarchy && r.sharedMesh))
            {
                for (int i = 0; i < skin.sharedMesh.blendShapeCount; i++)
                {
                    string shape = skin.sharedMesh.GetBlendShapeName(i);
                    bool isDescriptor = skin == descriptorSkin && i == descriptorIndex;
                    bool wink = IsWinkShape(shape);
                    bool japaneseBlink = IsJapaneseBlinkShape(shape);
                    bool vroidBlink = TryParseFacialPart(shape, out var vroidPart) && vroidPart.channel == "eye" &&
                        GetAliasIndex("blink", "eye " + vroidPart.name) >= 0;
                    if (!isDescriptor && !japaneseBlink && !wink && !vroidBlink &&
                        !Matches("blink", shape) && !Matches("blinkLeft", shape) && !Matches("blinkRight", shape)) continue;
                    if (!shapeCache.Get(skin.sharedMesh, i).effective) continue;
                    if (!TryBlinkFamily(shape, out string family, out bool hasSideMarker)) continue;
                    bool bothEyes = isDescriptor || japaneseBlink || (vroidBlink && string.IsNullOrEmpty(vroidPart.side)) ||
                        (Matches("blink", shape) && !hasSideMarker);
                    bool sideShape = !bothEyes && (hasSideMarker || (vroidBlink && !string.IsNullOrEmpty(vroidPart.side)) ||
                        wink || Matches("blinkLeft", shape) || Matches("blinkRight", shape));
                    if (!bothEyes && !sideShape) continue;
                    candidates.Add(new BlinkShapeCandidate
                    {
                        skin = skin,
                        shape = shape,
                        index = i,
                        family = family,
                        bothEyes = bothEyes,
                        sideShape = sideShape,
                        side = sideShape ? BlinkSide(skin, i, root, shapeCache) : 0
                    });
                }
            }

            var complete = new List<CompleteBlinkFamily>();
            foreach (var family in candidates.GroupBy(c => c.family))
            {
                var both = family.Where(c => c.bothEyes).ToArray();
                var left = family.Where(c => c.sideShape && c.side < -1e-6f).ToArray();
                var right = family.Where(c => c.sideShape && c.side > 1e-6f).ToArray();
                if (both.Length != 1 || left.Length != 1 || right.Length != 1 || !OppositeSides(left[0].side, right[0].side) ||
                    !BlinkSideNameMatches(left[0].shape, left[0].side) ||
                    !BlinkSideNameMatches(right[0].shape, right[0].side)) continue;
                complete.Add(new CompleteBlinkFamily { key = family.Key, bothEyes = both[0], left = left[0], right = right[0] });
            }

            var assignedFamilies = new HashSet<string>(StringComparer.Ordinal);
            foreach (var binding in options.expressions.Where(e => e.preset == "blink" || e.preset == "blinkLeft" || e.preset == "blinkRight"))
            {
                var target = AvatarIds.Resolve(root.transform, binding.rendererId);
                var skin = target ? target.GetComponent<SkinnedMeshRenderer>() : null;
                var match = candidates.FirstOrDefault(c => c.skin == skin && c.shape == binding.blendShape);
                if (match != null) assignedFamilies.Add(match.family);
            }
            var descriptorCandidate = candidates.FirstOrDefault(c => c.skin == descriptorSkin && c.index == descriptorIndex);
            string descriptorFamily = descriptorCandidate == null ? null : descriptorCandidate.family;
            string selectedFamily = null;
            string ambiguityRule = null;
            if (assignedFamilies.Count > 1)
            {
                foreach (string preset in new[] { "blink", "blinkLeft", "blinkRight" })
                {
                    if (ExpressionAssignmentStatus.AutoExcluded(options, preset) || options.expressions.Any(e => e.preset == preset)) continue;
                    AddBlinkUnresolved(report, preset, "Existing blink bindings point to different families; leaving this preset unassigned.",
                        candidates.Where(c => preset == "blink" ? c.bothEyes : c.sideShape));
                }
                return;
            }
            // Evidence priority: an existing binding, then the VRChat descriptor, then a sole
            // complete family, then clip use and geometric consistency for multiple families.
            if (assignedFamilies.Count == 1 && candidates.Any(c => c.family == assignedFamilies.First()))
                selectedFamily = assignedFamilies.First();
            else if (!string.IsNullOrEmpty(descriptorFamily))
                selectedFamily = descriptorFamily;
            else if (complete.Count == 1) selectedFamily = complete[0].key;
            else if (complete.Count > 1)
            {
                var selected = ChooseAmbiguousBlinkFamily(root, complete,
                    expressionClips ?? VrcExpressionImporter.Discover(root), out ambiguityRule);
                selectedFamily = selected.key;
            }

            if (selectedFamily != null)
            {
                var familyCandidates = candidates.Where(c => c.family == selectedFamily).ToArray();
                string representative = familyCandidates.FirstOrDefault(c => c.bothEyes)?.shape ?? familyCandidates.First().shape;
                string familyLabel = BlinkFamilyLabel(representative);
                foreach (string preset in new[] { "blink", "blinkLeft", "blinkRight" })
                {
                    if (ExpressionAssignmentStatus.AutoExcluded(options, preset) || options.expressions.Any(e => e.preset == preset)) continue;
                    var matches = preset == "blink"
                        ? familyCandidates.Where(c => c.bothEyes).ToArray()
                        : familyCandidates.Where(c => c.sideShape && (preset == "blinkLeft" ? c.side < -1e-6f : c.side > 1e-6f)).ToArray();
                    if (matches.Length == 1)
                    {
                        addDetected(preset, matches[0].skin, matches[0].shape, familyLabel);
                        if (!string.IsNullOrEmpty(ambiguityRule))
                            AddBlinkAmbiguousChosen(report, preset, matches[0], ambiguityRule,
                                complete.Where(f => !string.Equals(f.key, selectedFamily, StringComparison.Ordinal)));
                    }
                    else AddBlinkUnresolved(report, preset, "The selected blink family does not provide one effective, geometrically consistent candidate.",
                        matches.Length > 0 ? matches : familyCandidates);
                }
                return;
            }

            foreach (string preset in new[] { "blink", "blinkLeft", "blinkRight" })
            {
                if (ExpressionAssignmentStatus.AutoExcluded(options, preset) || options.expressions.Any(e => e.preset == preset)) continue;
                var named = candidates.Where(c => preset == "blink"
                    ? c.bothEyes && Matches("blink", c.shape)
                    : c.sideShape && Matches(preset, c.shape)).ToArray();
                var eligible = preset == "blink" ? named : named.Where(c => preset == "blinkLeft" ? c.side < -1e-6f : c.side > 1e-6f).ToArray();
                if (named.Length == 1 && eligible.Length == 1)
                    addDetected(preset, eligible[0].skin, eligible[0].shape, null);
                else if (named.Length > 1 || (named.Length == 1 && eligible.Length == 0))
                    AddBlinkUnresolved(report, preset, named.Length > 1
                        ? "Several effective candidates remain; leaving this preset unassigned."
                        : "The candidate name side disagrees with its measured geometry; leaving this preset unassigned.", named);
            }
        }
        private static void AddBlinkUnresolved(AvatarReport report, string preset, string reason, IEnumerable<BlinkShapeCandidate> candidates)
        {
            var names = candidates.Select(c => c.skin.name + ":" + c.shape).Distinct().Take(8).ToArray();
            report.Add(Severity.Warning, "AUTO_EXPRESSION_UNRESOLVED", preset,
                reason + (names.Length == 0 ? " No effective candidate was found." : " Candidates: " + string.Join(" / ", names)));
        }
        private sealed class ClipAssignmentAttempt
        {
            internal AnimationClip clip;
            internal VrmExportOptions options;
            internal AvatarReport report;
        }
        internal static bool TryAssignMatchingClip(GameObject root, string preset, AnimationClip[] matchingClips, VrmExportOptions options, AvatarReport report)
        {
            return TryAssignMatchingClip(root, preset, matchingClips, options, report, new ShapeCache());
        }
        private static bool TryAssignMatchingClip(GameObject root, string preset, AnimationClip[] matchingClips, VrmExportOptions options, AvatarReport report, ShapeCache shapeCache)
        {
            if (!root || options == null || report == null) return false;
            var validShapes = new List<ClipAssignmentAttempt>();
            var validMaterialOnly = new List<ClipAssignmentAttempt>();
            var failed = new List<AvatarReport>();
            foreach (var clip in matchingClips ?? Array.Empty<AnimationClip>())
            {
                if (!clip) continue;
                var attempt = JsonUtility.FromJson<VrmExportOptions>(JsonUtility.ToJson(options));
                ExpressionAssignmentStatus.NormalizeLists(attempt);
                AvatarReport attemptReport;
                try
                {
                    attemptReport = VrcExpressionImporter.Assign(root, clip, SampleTime(clip), preset, attempt);
                }
                catch (Exception e)
                {
                    var skipped = new AvatarReport();
                    skipped.Add(Severity.Warning, "AUTO_CLIP_SKIPPED", preset, e.Message);
                    failed.Add(skipped);
                    continue;
                }

                var cache = shapeCache ?? new ShapeCache();
                foreach (var binding in attempt.expressions.Where(e => e.preset == preset).ToArray())
                {
                    var target = AvatarIds.Resolve(root.transform, binding.rendererId);
                    var skin = target ? target.GetComponent<SkinnedMeshRenderer>() : null;
                    if (!skin || !skin.sharedMesh || cache.Effective(skin.sharedMesh, binding.blendShape)) continue;
                    attempt.expressions.Remove(binding);
                    attemptReport.Add(Severity.Warning, "EXPRESSION_SHAPE_NO_EFFECT", preset,
                        "clip " + clip.name + ": " + binding.blendShape + " dropped; name fallback will be attempted.");
                }

                bool hasUsableShape = attempt.expressions.Any(e => e != null && e.preset == preset && ExpressionAssignmentStatus.ShapeIssue(root, e) == null);
                if (hasUsableShape)
                    validShapes.Add(new ClipAssignmentAttempt { clip = clip, options = attempt, report = attemptReport });
                else if (ExpressionAssignmentStatus.HasUsableAssignment(root, attempt, preset))
                    validMaterialOnly.Add(new ClipAssignmentAttempt { clip = clip, options = attempt, report = attemptReport });
                else
                    failed.Add(attemptReport);
            }

            var valid = validShapes.Count > 0 ? validShapes : validMaterialOnly;
            if (valid.Count == 1)
            {
                var matching = (matchingClips ?? Array.Empty<AnimationClip>()).Where(c => c).Distinct().ToArray();
                if (matching.Length > 1)
                    report.Add(Severity.Info, "AUTO_EXPRESSION_AMBIGUOUS_CHOSEN", preset,
                        "Chosen clip: " + valid[0].clip.name + "; rejected clips: " +
                        string.Join(", ", matching.Where(c => c != valid[0].clip).Select(c => c.name)));
                options.expressions = valid[0].options.expressions;
                options.expressionMaterials = valid[0].options.expressionMaterials;
                options.expressionSettings = valid[0].options.expressionSettings;
                options.excludedAutoExpressionPresets = valid[0].options.excludedAutoExpressionPresets;
                report.findings.AddRange(valid[0].report.findings);
                return true;
            }
            if (valid.Count > 1)
            {
                report.Add(Severity.Warning, "AUTO_AMBIGUOUS", preset,
                    "Multiple matching clips bind usable targets: " + string.Join(", ", matchingClips.Where(c => c).Select(c => c.name)));
                return false;
            }

            var reported = new HashSet<string>(StringComparer.Ordinal);
            foreach (var failedReport in failed)
                foreach (var finding in failedReport.findings.Where(f => f.code != "EXPRESSION_ASSIGNMENT_UNCHANGED" && f.code != "EXPRESSION_PRESET_UNASSIGNED"))
                {
                    string key = finding.code + "\n" + finding.path + "\n" + finding.message;
                    if (reported.Add(key)) report.findings.Add(finding);
                }
            return false;
        }
        private static void PruneResolvedExpressionFindings(AvatarReport report, VrmExportOptions options)
        {
            if (report == null || options == null) return;
            bool HasPreset(string preset) =>
                options.expressions.Any(e => e != null && e.preset == preset) ||
                options.expressionMaterials.Any(e => e != null && e.preset == preset);
            report.findings.RemoveAll(f => f != null &&
                (f.code == "AUTO_EXPRESSION_UNRESOLVED" && HasPreset(f.path) ||
                 f.code == "AUTO_LOOKAT_BONES_MISSING" &&
                 options.expressions.Any(e => e != null && e.preset == f.path)));
            if (options.expressions.Any(e => e != null && e.preset == "blink"))
                report.findings.RemoveAll(f => f != null && f.code == "BLINK_NOT_FOUND");
        }

        internal static AvatarReport AssignExpressions(GameObject root, VrmExportOptions options)
        {
            if (!root || options == null) throw new ArgumentNullException();
            var report = new AvatarReport { avatarName = root.name };
            var next = JsonUtility.FromJson<VrmExportOptions>(JsonUtility.ToJson(options));
            ExpressionAssignmentStatus.NormalizeLists(next);
            var clips = VrcExpressionImporter.Discover(root);
            report.findings.AddRange(AssignVisemesAndBlink(root, next, clips).findings);
            var shapeCache = new ShapeCache();
            var faceSkins = FindFaceRenderers(root, next, out var assignedRenderers);
            var faceAnalysis = BuildFaceAnalysis(root, faceSkins, NativeFrameReader, assignedRenderers);
            foreach (string name in VrmExporter.Presets.Where(n => n != "neutral"))
            {
                if (ExpressionAssignmentStatus.AutoExcluded(next, name)) continue;
                if (next.expressions.Any(e => e.preset == name) || next.expressionMaterials.Any(e => e.preset == name)) continue;
                var matches = clips.Where(c => Matches(name, c.name) || c.name.Split(new[]{' ','_','-','.'},StringSplitOptions.RemoveEmptyEntries).Any(part=>Matches(name,part))).ToArray();
                if (matches.Length > 0 && TryAssignMatchingClip(root, name, matches, next, report, shapeCache)) continue;
                if (ExpressionAssignmentStatus.AutoExcluded(next, name)) continue;
                if (next.expressions.Any(e => e.preset == name) || next.expressionMaterials.Any(e => e.preset == name)) continue;
                if (report.findings.Any(f => f.code == "AUTO_EXPRESSION_UNRESOLVED" && f.path == name)) continue;
                if (name == "blinkLeft" || name == "blinkRight")
                {
                    var blinkCandidates = faceSkins
                        .SelectMany(s => Enumerable.Range(0, s.sharedMesh.blendShapeCount).Select(i => new { skin = s, index = i, shape = s.sharedMesh.GetBlendShapeName(i) }))
                        .Where(c => (Matches(name, c.shape) || FacialPart(name, c.shape)) && shapeCache.Effective(c.skin.sharedMesh, c.shape))
                        .Where(c => IsFaceShape(c.skin, c.index, faceAnalysis))
                        .Where(c => name == "blinkLeft" ? BlinkSide(c.skin, c.index, root, shapeCache) < -1e-6f : BlinkSide(c.skin, c.index, root, shapeCache) > 1e-6f).ToArray();
                    blinkCandidates = PreferCombined(blinkCandidates, c => c.shape);
                    if (blinkCandidates.Length > 0 && blinkCandidates.Length == 1 && SafeComposite(blinkCandidates, c => c.shape))
                    {
                        foreach (var candidate in blinkCandidates)
                        {
                            next.expressions.Add(new ExpressionBinding { preset=name, rendererId=AvatarIds.Of(root.transform,candidate.skin.transform),blendShape=candidate.shape });
                            ReportUnmarkedRenderer(report, name, candidate.skin, candidate.shape);
                        }
                        report.Add(Severity.Info,"AUTO_EXPRESSION",name,$"同名シェイプを{blinkCandidates.Length}メッシュへ割当しました。");
                    }
                    else report.Add(Severity.Warning, "AUTO_EXPRESSION_UNRESOLVED", name, $"候補{blinkCandidates.Length}件で一意に判定できません。表情タブの検索から手動割当してください。" + string.Join(" / ", blinkCandidates.Take(8).Select(c=>c.skin.name+":"+c.shape)));
                }
                else
                {
                    var allCandidates = FindFacialCandidates(name, faceSkins, faceAnalysis, shapeCache);
                    var candidates = SelectFacialCandidates(allCandidates, out var rejected);
                    if (candidates.Length > 0)
                    {
                        foreach (var candidate in candidates)
                        {
                            next.expressions.Add(new ExpressionBinding { preset=name, rendererId=AvatarIds.Of(root.transform,candidate.skin.transform),blendShape=candidate.shape });
                            ReportUnmarkedRenderer(report, name, candidate.skin, candidate.shape);
                        }
                        ReportFacialAmbiguity(report, name, candidates, rejected);
                        report.Add(Severity.Info,"AUTO_EXPRESSION",name,$"Assigned {candidates.Length} face BlendShape(s): " + string.Join(", ", candidates.Take(8).Select(c=>c.skin.name+":"+c.shape)));
                    }
                    else if (ExpressionAssignmentStatus.IsGazePreset(name))
                    {
                        if (HasBothEyeBones(root))
                            report.Add(Severity.Info, "AUTO_LOOKAT_BONES", name,
                                "Humanoidの左右の目ボーンで視線を制御します。");
                        else
                            report.Add(Severity.Warning, "AUTO_LOOKAT_BONES_MISSING", name,
                                "Humanoidの左右の目ボーンが無いため、この視線表情をボーンで出力できません。検索から .anim クリップまたはBlendShapeを割り当ててください。");
                    }
                    else report.Add(Severity.Warning, "AUTO_EXPRESSION_UNRESOLVED", name,
                        "No effective facial BlendShape candidate matched this preset. 検索から .anim クリップまたはBlendShapeを割り当ててください。");
                }
            }
            AssignFacialFallback(root, next, report);
            PruneResolvedExpressionFindings(report, next);
            foreach (var binding in next.expressions.Where(e => e.preset == "blinkLeft" || e.preset == "blinkRight"))
            {
                var target = AvatarIds.Resolve(root.transform, binding.rendererId);
                var skin = target ? target.GetComponent<SkinnedMeshRenderer>() : null;
                if (!skin || !skin.sharedMesh) continue;
                float side = BlinkSide(skin, skin.sharedMesh.GetBlendShapeIndex(binding.blendShape), root, shapeCache);
                if (Mathf.Abs(side) < 1e-6f) continue;
                if ((binding.preset == "blinkRight" && side < 0) || (binding.preset == "blinkLeft" && side > 0))
                    report.Add(Severity.Warning, "EXPRESSION_SIDE_MISMATCH", binding.preset,
                        skin.name + " / " + binding.blendShape + ": 変形の中心がキャラクターの" + (side > 0 ? "右" : "左") +
                        "側にあります（avatar-space side=" + side.ToString("F4") + "）。左右の割当を確認してください。");
            }
            foreach (var finding in report.findings.Where(f => f.code == "EXPRESSION_SHAPE_NO_EFFECT"))
            {
                var replacements = next.expressions.Where(e => e.preset == finding.path).Select(e => e.blendShape).ToArray();
                finding.message += replacements.Length == 0 ? " Final result: no shape assigned." : " Final shape: " + string.Join(", ", replacements);
            }
            options.removeUnusedBlendShapes = next.removeUnusedBlendShapes;
            options.excludedAutoExpressionPresets = next.excludedAutoExpressionPresets;
            options.expressionMaterials = next.expressionMaterials;
            options.expressions = next.expressions; options.expressionSettings = next.expressionSettings;
            report.findings.AddRange(ExpressionAssignmentStatus.Inspect(root, options).findings);
            report.Add(Severity.Info, "AUTO_EXPRESSION_SUMMARY", root.name,
                $"検出クリップ{clips.Length}件、表情{options.expressions.Select(e => e.preset).Concat(options.expressionMaterials.Select(e => e.preset)).Distinct().Count()}種類。既存の割当を保持しました。");
            return report;
        }
        internal static AvatarReport Run(GameObject root, VrmExportOptions options)
        {
            var report = AssignExpressions(root, options);
            if (ModularAvatarBake.HasModularAvatarComponents(root))
            {
                report.Add(Severity.Warning, "AUTO_PHYSICS_BAKE_REQUIRED", root.name,
                    "表情を割当しました。揺れ物はMA衣装を反映した確定コピーで検出してください。");
                return report;
            }
            try
            {
                var next = JsonUtility.FromJson<VrmExportOptions>(JsonUtility.ToJson(options));
                int count = AssignSprings(root, next, report);
                options.springCollisions = next.springCollisions;
                options.convertPhysBones = next.convertPhysBones;
                report.Add(Severity.Info, "AUTO_ASSIGNMENT", root.name, $"揺れ物{count}件を検出しました。");
            }
            catch (Exception e)
            {
                report.Add(Severity.Warning, "AUTO_PHYSICS_FAILED", root.name,
                    e.Message + " 表情割当は保持しました。揺れ物を個別に検証してください。");
            }
            return report;
        }
    }
}
