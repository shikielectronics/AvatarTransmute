using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using AvatarTransmute.ThirdParty.Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Animations;

namespace AvatarTransmute
{
    /// <summary>
    /// Unity / VRChat Constraint を VRM 1.0 の <c>VRMC_node_constraint</c> 拡張として書き出し、
    /// 出力 JSON の整合性を検証する。
    /// VRChat SDK へのコンパイル時依存を作らないため、VRC Constraint は reflection で読み取る。
    /// </summary>
    internal static class NodeConstraintWriter
    {
        internal const string ExtensionName = "VRMC_node_constraint";
        internal const string SpecVersion = "1.0";

        private const string UnityConstraintNamespace = "UnityEngine.Animations.";
        private const string VrcConstraintNamespace = "VRC.SDK3.Dynamics.Constraint.Components.";

        private static readonly HashSet<string> ValidAimAxes = new HashSet<string>(StringComparer.Ordinal)
        {
            "PositiveX", "NegativeX", "PositiveY", "NegativeY", "PositiveZ", "NegativeZ"
        };

        private static readonly HashSet<string> ValidRollAxes = new HashSet<string>(StringComparer.Ordinal)
        {
            "X", "Y", "Z"
        };

        private enum ConstraintKind
        {
            Rotation,
            Roll,
            Aim
        }

        private sealed class Candidate
        {
            internal int targetNodeId;
            internal int sourceNodeId;
            internal Transform target;
            internal Transform source;
            internal ConstraintKind kind;
            internal string axis;
            internal float weight;
            internal string sourceTypeName;
            internal bool isParentApproximation;
        }

        private readonly struct SourceEntry
        {
            internal readonly Transform transform;
            internal readonly float weight;

            internal SourceEntry(Transform transform, float weight)
            {
                this.transform = transform;
                this.weight = weight;
            }
        }

        /// <summary>
        /// <paramref name="root"/> 配下の有効な Unity / VRChat Constraint を
        /// <paramref name="glbNodes"/> の各ノードへ <c>VRMC_node_constraint</c> として書き出す。
        /// </summary>
        /// <returns>書き出した Constraint の件数。</returns>
        internal static int Write(GameObject root, JArray glbNodes, Dictionary<Transform, int> nodeIds, AvatarReport report)
        {
            if (!root || glbNodes == null || nodeIds == null || nodeIds.Count == 0)
                return 0;

            var parents = BuildParentArray(glbNodes);
            var candidates = new Dictionary<int, Candidate>();

            foreach (var transform in root.GetComponentsInChildren<Transform>(true))
            {
                foreach (var component in transform.GetComponents<Component>())
                {
                    if (!component) continue;
                    string fullName = component.GetType().FullName ?? component.GetType().Name;
                    if (!IsSupportedConstraintTypeName(fullName)) continue;

                    bool enabled = AvatarAnalyzer.IsEnabled(component);
                    bool active = ReadBoolMember(component, "IsActive", "constraintActive", true);
                    float globalWeight = ReadFloatMember(component, "Weight", "weight", 1f);
                    if (!ConstraintValidationPolicy.IsEffective(enabled, active, globalWeight))
                        continue;
                    if (!IsFinite(globalWeight) || globalWeight <= 0f)
                        continue;

                    bool isVrc = fullName.StartsWith(VrcConstraintNamespace, StringComparison.Ordinal);
                    Transform target = isVrc ? (ReadTransformMember(component, "TargetTransform") ?? component.transform) : component.transform;
                    if (!target || !nodeIds.TryGetValue(target, out int targetNodeId) ||
                        targetNodeId < 0 || targetNodeId >= glbNodes.Count)
                        continue;

                    string shortName = ShortType(fullName);
                    string targetLabel = AvatarIds.Label(root.transform, target);

                    if (ReadBoolMember(component, "FreezeToWorld", "freezeToWorld", false))
                    {
                        report?.Add(Severity.Warning, "NODE_CONSTRAINT_UNSUPPORTED_SKIPPED", targetLabel,
                            $"{shortName} は FreezeToWorld が有効なため VRMC_node_constraint へ変換できません。省略します。");
                        continue;
                    }

                    if (!TryClassifyConstraint(component, shortName, out var kind, out string axis, out bool isParentApprox, out string skipReason))
                    {
                        report?.Add(Severity.Warning, "NODE_CONSTRAINT_UNSUPPORTED_SKIPPED", targetLabel,
                            $"{shortName} は VRMC_node_constraint で表現できないため省略します（{skipReason}）。");
                        continue;
                    }

                    var rawSources = ReadSources(component);
                    var validSources = new List<(Transform transform, int nodeId, float weight)>();
                    for (int i = 0; i < rawSources.Count; i++)
                    {
                        var entry = rawSources[i];
                        if (!entry.transform) continue;
                        if (!IsFinite(entry.weight) || entry.weight <= 0f) continue;
                        if (!nodeIds.TryGetValue(entry.transform, out int srcId) || srcId < 0 || srcId >= glbNodes.Count)
                            continue;
                        validSources.Add((entry.transform, srcId, entry.weight));
                    }

                    if (validSources.Count == 0)
                    {
                        report?.Add(Severity.Warning, "NODE_CONSTRAINT_UNSUPPORTED_SKIPPED", targetLabel,
                            $"{shortName} に出力ノード内の有効な Source がないため VRMC_node_constraint を省略します。");
                        continue;
                    }

                    if (validSources.Count > 1)
                    {
                        report?.Add(Severity.Warning, "NODE_CONSTRAINT_UNSUPPORTED_SKIPPED", targetLabel,
                            $"{shortName} は複数 Source ({validSources.Count}件) を持つため、単一 Source のみ対応する VRMC_node_constraint を省略します。");
                        continue;
                    }

                    float effectiveWeight = Mathf.Clamp01(globalWeight * validSources[0].weight);
                    if (!IsFinite(effectiveWeight) || effectiveWeight <= 0f)
                        continue;

                    if (candidates.ContainsKey(targetNodeId))
                    {
                        report?.Add(Severity.Warning, "NODE_CONSTRAINT_UNSUPPORTED_SKIPPED", targetLabel,
                            $"同一ノードに複数の有効な Constraint があるため {shortName} を省略します（VRMC_node_constraint は 1 ノード 1 制約です）。");
                        continue;
                    }

                    candidates[targetNodeId] = new Candidate
                    {
                        targetNodeId = targetNodeId,
                        sourceNodeId = validSources[0].nodeId,
                        target = target,
                        source = validSources[0].transform,
                        kind = kind,
                        axis = axis,
                        weight = effectiveWeight,
                        sourceTypeName = shortName,
                        isParentApproximation = isParentApprox
                    };
                }
            }

            if (candidates.Count == 0)
                return 0;

            var candidateSources = candidates.ToDictionary(kv => kv.Key, kv => kv.Value.sourceNodeId);
            var cyclicNodes = FindCyclicNodes(candidateSources, parents);

            int exported = 0;
            var acceptedSources = new Dictionary<int, int>();

            foreach (var kv in candidates.OrderBy(x => x.Key))
            {
                var c = kv.Value;
                string targetLabel = AvatarIds.Label(root.transform, c.target);

                if (cyclicNodes.Contains(c.targetNodeId))
                {
                    report?.Add(Severity.Warning, "NODE_CONSTRAINT_CYCLE_SKIPPED", targetLabel,
                        $"{c.sourceTypeName} ({c.target.name} ← {c.source.name}) は循環依存を形成するため VRMC_node_constraint への書き出しを省略しました。");
                    continue;
                }

                acceptedSources[c.targetNodeId] = c.sourceNodeId;
                if (HasCycle(acceptedSources, parents))
                {
                    acceptedSources.Remove(c.targetNodeId);
                    report?.Add(Severity.Warning, "NODE_CONSTRAINT_CYCLE_SKIPPED", targetLabel,
                        $"{c.sourceTypeName} ({c.target.name} ← {c.source.name}) は循環依存を形成するため VRMC_node_constraint への書き出しを省略しました。");
                    continue;
                }

                WriteConstraintToNode((JObject)glbNodes[c.targetNodeId], c);
                exported++;

                if (c.isParentApproximation)
                {
                    report?.Add(Severity.Warning, "NODE_CONSTRAINT_PARENT_ROTATION_ONLY", targetLabel,
                        $"{c.sourceTypeName} ({c.target.name} ← {c.source.name}) を rotation 制約として書き出しました。VRMC_node_constraint は平行移動を含まないため、位置追従は再現されません。");
                }

                report?.Add(Severity.Info, "NODE_CONSTRAINT_EXPORTED", targetLabel,
                    $"{c.sourceTypeName} を VRMC_node_constraint ({DescribeConstraint(c)}) として書き出しました: {c.target.name} ← {c.source.name} (weight={c.weight:F3})。");
            }

            return exported;
        }

        /// <summary>
        /// glTF/VRM 1.0 JSON 内の全ノードの <c>VRMC_node_constraint</c> を検証する。
        /// </summary>
        internal static void Validate(JObject json, Action<bool, string> require, Func<JToken, JArray, string, int> index)
        {
            if (json == null) return;
            if (require == null) throw new ArgumentNullException(nameof(require));
            if (index == null) throw new ArgumentNullException(nameof(index));

            var nodes = json["nodes"] as JArray ?? new JArray();
            var parents = BuildParentArray(nodes);
            var constraintSources = new Dictionary<int, int>();

            for (int i = 0; i < nodes.Count; i++)
            {
                var nodeObj = nodes[i] as JObject;
                var extToken = nodeObj?["extensions"]?[ExtensionName];
                if (extToken == null) continue;

                var extObj = extToken as JObject;
                require(extObj != null, $"node[{i}] の VRMC_node_constraint はオブジェクトである必要があります");
                if (extObj == null) continue;

                string specVersion = extObj["specVersion"]?.Type == JTokenType.String ? (string)extObj["specVersion"] : null;
                require(specVersion == SpecVersion, $"node[{i}] の VRMC_node_constraint.specVersion は \"1.0\" である必要があります");

                var constraint = extObj["constraint"] as JObject;
                bool validConstraintContainer = constraint != null && constraint.Count == 1;
                require(validConstraintContainer, $"node[{i}] の VRMC_node_constraint.constraint は roll/aim/rotation のいずれか1つを持つ必要があります");
                if (!validConstraintContainer) continue;

                var prop = constraint.Properties().First();
                string kind = prop.Name;
                bool validKind = kind == "roll" || kind == "aim" || kind == "rotation";
                require(validKind, $"node[{i}] の VRMC_node_constraint に未知の制約種別があります: {kind}");
                if (!validKind) continue;

                var body = prop.Value as JObject;
                require(body != null, $"node[{i}] の VRMC_node_constraint.{kind} はオブジェクトである必要があります");
                if (body == null) continue;

                int source = index(body["source"], nodes, $"node[{i}] VRMC_node_constraint.{kind}.source");
                require(source != i, $"node[{i}] の VRMC_node_constraint が自身を参照しています");

                var weightToken = body["weight"];
                if (weightToken != null)
                {
                    bool validWeight = (weightToken.Type == JTokenType.Float || weightToken.Type == JTokenType.Integer) &&
                                       !double.IsNaN((double)weightToken) && !double.IsInfinity((double)weightToken) &&
                                       (double)weightToken >= 0.0 && (double)weightToken <= 1.0;
                    require(validWeight, $"node[{i}] の VRMC_node_constraint.{kind}.weight は 0〜1 の有限値である必要があります");
                }

                if (kind == "aim")
                {
                    string aimAxis = body["aimAxis"]?.Type == JTokenType.String ? (string)body["aimAxis"] : null;
                    require(aimAxis != null && ValidAimAxes.Contains(aimAxis),
                        $"node[{i}] の VRMC_node_constraint.aim.aimAxis が不正です: {aimAxis}");
                }
                else if (kind == "roll")
                {
                    string rollAxis = body["rollAxis"]?.Type == JTokenType.String ? (string)body["rollAxis"] : null;
                    require(rollAxis != null && ValidRollAxes.Contains(rollAxis),
                        $"node[{i}] の VRMC_node_constraint.roll.rollAxis が不正です: {rollAxis}");
                }

                if (source >= 0 && source < nodes.Count)
                    constraintSources[i] = source;
            }

            if (constraintSources.Count > 0)
                require(!HasCycle(constraintSources, parents), "VRMC_node_constraint の依存グラフに循環があります");
        }

        /// <summary>
        /// Constraint 依存グラフ（および任意の glTF 親子階層）に循環が存在するか判定する。
        /// </summary>
        internal static bool HasCycle(IReadOnlyDictionary<int, int> constraintSources, int[] parents = null)
        {
            if (constraintSources == null || constraintSources.Count == 0)
                return false;

            // 0 = unvisited, 1 = visiting, 2 = visited
            var state = new Dictionary<int, int>();

            bool Dfs(int node)
            {
                if (state.TryGetValue(node, out int current))
                    return current == 1;

                state[node] = 1;

                if (constraintSources.TryGetValue(node, out int src))
                {
                    if (Dfs(src)) return true;
                }

                if (parents != null && node >= 0 && node < parents.Length)
                {
                    int parent = parents[node];
                    if (parent >= 0 && Dfs(parent)) return true;
                }

                state[node] = 2;
                return false;
            }

            foreach (var node in constraintSources.Keys)
            {
                if (Dfs(node))
                    return true;
            }

            return false;
        }

        /// <summary>
        /// Unity 左手系の Aim ベクトルを glTF/VRM 1.0 右手系（X軸反転）の <c>aimAxis</c> 列挙名へ変換する。
        /// </summary>
        internal static string MapAimAxis(Vector3 unityAimVector)
        {
            if (!IsFinite(unityAimVector.x) || !IsFinite(unityAimVector.y) || !IsFinite(unityAimVector.z) ||
                unityAimVector.sqrMagnitude < 1e-8f)
                return "PositiveZ";

            // Unity左手系 -> glTF右手系: X反転、Y・Z維持
            float gx = -unityAimVector.x;
            float gy = unityAimVector.y;
            float gz = unityAimVector.z;

            float ax = Mathf.Abs(gx);
            float ay = Mathf.Abs(gy);
            float az = Mathf.Abs(gz);

            if (ax >= ay && ax >= az)
                return gx >= 0f ? "PositiveX" : "NegativeX";
            if (ay >= az)
                return gy >= 0f ? "PositiveY" : "NegativeY";
            return gz >= 0f ? "PositiveZ" : "NegativeZ";
        }

        private static HashSet<int> FindCyclicNodes(IReadOnlyDictionary<int, int> constraintSources, int[] parents)
        {
            var cyclic = new HashSet<int>();
            foreach (var start in constraintSources.Keys)
            {
                if (CanReachSelf(start, constraintSources, parents))
                    cyclic.Add(start);
            }
            return cyclic;
        }

        private static bool CanReachSelf(int start, IReadOnlyDictionary<int, int> constraintSources, int[] parents)
        {
            var visited = new HashSet<int>();
            var stack = new Stack<int>();

            void PushNeighbors(int node)
            {
                if (constraintSources.TryGetValue(node, out int src))
                    stack.Push(src);
                if (parents != null && node >= 0 && node < parents.Length && parents[node] >= 0)
                    stack.Push(parents[node]);
            }

            PushNeighbors(start);
            while (stack.Count > 0)
            {
                int current = stack.Pop();
                if (current == start) return true;
                if (!visited.Add(current)) continue;
                PushNeighbors(current);
            }
            return false;
        }

        private static int[] BuildParentArray(JArray glbNodes)
        {
            int count = glbNodes?.Count ?? 0;
            var parents = new int[count];
            for (int i = 0; i < count; i++) parents[i] = -1;

            for (int i = 0; i < count; i++)
            {
                var children = glbNodes[i]?["children"] as JArray;
                if (children == null) continue;
                foreach (var childToken in children)
                {
                    if (childToken == null || childToken.Type != JTokenType.Integer) continue;
                    int child = (int)childToken;
                    if (child >= 0 && child < count && child != i)
                        parents[child] = i;
                }
            }
            return parents;
        }

        private static void WriteConstraintToNode(JObject nodeObj, Candidate candidate)
        {
            var body = new JObject
            {
                ["source"] = candidate.sourceNodeId,
                ["weight"] = candidate.weight
            };

            string key;
            switch (candidate.kind)
            {
                case ConstraintKind.Roll:
                    key = "roll";
                    body["rollAxis"] = candidate.axis;
                    break;
                case ConstraintKind.Aim:
                    key = "aim";
                    body["aimAxis"] = candidate.axis;
                    break;
                default:
                    key = "rotation";
                    break;
            }

            var nodeExtensions = nodeObj["extensions"] as JObject;
            if (nodeExtensions == null)
            {
                nodeExtensions = new JObject();
                nodeObj["extensions"] = nodeExtensions;
            }

            nodeExtensions[ExtensionName] = new JObject
            {
                ["specVersion"] = SpecVersion,
                ["constraint"] = new JObject
                {
                    [key] = body
                }
            };
        }

        private static string DescribeConstraint(Candidate c)
        {
            switch (c.kind)
            {
                case ConstraintKind.Roll: return $"roll/{c.axis}";
                case ConstraintKind.Aim: return $"aim/{c.axis}";
                default: return "rotation";
            }
        }

        private static bool TryClassifyConstraint(Component component, string shortName,
            out ConstraintKind kind, out string axis, out bool isParentApproximation, out string skipReason)
        {
            kind = ConstraintKind.Rotation;
            axis = null;
            isParentApproximation = false;
            skipReason = null;

            if (shortName == "RotationConstraint" || shortName == "VRCRotationConstraint")
            {
                ReadAffectedRotationAxes(component, out bool ax, out bool ay, out bool az);
                int count = (ax ? 1 : 0) + (ay ? 1 : 0) + (az ? 1 : 0);
                if (count == 0)
                {
                    skipReason = "回転対象軸がありません";
                    return false;
                }
                if (count == 1)
                {
                    kind = ConstraintKind.Roll;
                    axis = ax ? "X" : (ay ? "Y" : "Z");
                    return true;
                }
                if (count == 3)
                {
                    kind = ConstraintKind.Rotation;
                    return true;
                }
                skipReason = "2軸のみ有効な回転制約は VRMC_node_constraint 非対応です";
                return false;
            }

            if (shortName == "AimConstraint" || shortName == "VRCAimConstraint")
            {
                Vector3 aimVector = component is AimConstraint unityAim
                    ? unityAim.aimVector
                    : ReadVector3Member(component, "AimAxis", "aimAxis", "aimVector", Vector3.forward);
                kind = ConstraintKind.Aim;
                axis = MapAimAxis(aimVector);
                return true;
            }

            if (shortName == "ParentConstraint" || shortName == "VRCParentConstraint")
            {
                ReadAffectedRotationAxes(component, out bool ax, out bool ay, out bool az);
                if (!ax && !ay && !az)
                {
                    skipReason = "回転対象軸が無効です";
                    return false;
                }
                kind = ConstraintKind.Rotation;
                isParentApproximation = true;
                return true;
            }

            skipReason = "未対応の Constraint 種別です";
            return false;
        }

        private static void ReadAffectedRotationAxes(Component component, out bool ax, out bool ay, out bool az)
        {
            if (component is RotationConstraint unityRot)
            {
                var flags = unityRot.rotationAxis;
                ax = (flags & Axis.X) != 0;
                ay = (flags & Axis.Y) != 0;
                az = (flags & Axis.Z) != 0;
                return;
            }

            if (component is ParentConstraint unityParent)
            {
                var flags = unityParent.rotationAxis;
                ax = (flags & Axis.X) != 0;
                ay = (flags & Axis.Y) != 0;
                az = (flags & Axis.Z) != 0;
                return;
            }

            // VRChat SDK 3.7+: AffectsRotationX / AffectsRotationY / AffectsRotationZ
            object rx = ReadMember(component, "AffectsRotationX");
            object ry = ReadMember(component, "AffectsRotationY");
            object rz = ReadMember(component, "AffectsRotationZ");
            if (rx != null || ry != null || rz != null)
            {
                ax = rx == null || Convert.ToBoolean(rx);
                ay = ry == null || Convert.ToBoolean(ry);
                az = rz == null || Convert.ToBoolean(rz);
                return;
            }

            // Fallback: FreezeRotationAxes bitmask (1=X, 2=Y, 4=Z; set bit means frozen/not affected)
            object freeze = ReadMember(component, "FreezeRotationAxes") ?? ReadMember(component, "freezeRotationAxes");
            if (freeze != null)
            {
                try
                {
                    int mask = Convert.ToInt32(freeze);
                    ax = (mask & 1) == 0;
                    ay = (mask & 2) == 0;
                    az = (mask & 4) == 0;
                    return;
                }
                catch { }
            }

            ax = ay = az = true;
        }

        internal static bool IsSupportedConstraintTypeName(string fullName)
        {
            if (string.IsNullOrEmpty(fullName)) return false;
            if (!fullName.EndsWith("Constraint", StringComparison.Ordinal)) return false;
            return fullName.StartsWith(UnityConstraintNamespace, StringComparison.Ordinal) ||
                   fullName.StartsWith(VrcConstraintNamespace, StringComparison.Ordinal);
        }

        private static List<SourceEntry> ReadSources(Component component)
        {
            var result = new List<SourceEntry>();
            if (component is IConstraint unityConstraint)
            {
                try
                {
                    int count = unityConstraint.sourceCount;
                    for (int i = 0; i < count; i++)
                    {
                        var src = unityConstraint.GetSource(i);
                        result.Add(new SourceEntry(src.sourceTransform, src.weight));
                    }
                }
                catch { }
                return result;
            }

            object sources = ReadMember(component, "Sources");
            if (sources is IEnumerable enumerable)
            {
                foreach (var item in enumerable)
                    AddSourceEntry(result, item);
            }
            else if (sources != null)
            {
                try
                {
                    var countObj = ReadMember(sources, "Count");
                    int count = countObj == null ? 0 : Convert.ToInt32(countObj);
                    var type = sources.GetType();
                    const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                    var itemProperty = type.GetProperties(flags)
                        .FirstOrDefault(x => x.GetIndexParameters().Length == 1 &&
                                             x.GetIndexParameters()[0].ParameterType == typeof(int));
                    if (itemProperty != null)
                    {
                        for (int i = 0; i < count; i++)
                            AddSourceEntry(result, itemProperty.GetValue(sources, new object[] { i }));
                    }
                }
                catch { }
            }

            if (result.Count == 0)
            {
                try
                {
                    var type = component.GetType();
                    const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                    var countMethod = type.GetMethod("GetSourceCount", flags);
                    var getMethod = type.GetMethod("GetSource", flags);
                    if (countMethod != null && getMethod != null)
                    {
                        int count = Convert.ToInt32(countMethod.Invoke(component, null));
                        for (int i = 0; i < count; i++)
                            AddSourceEntry(result, getMethod.Invoke(component, new object[] { i }));
                    }
                }
                catch { }
            }

            return result;
        }

        private static void AddSourceEntry(List<SourceEntry> result, object item)
        {
            if (item == null) return;
            var transform = ReadTransformMember(item, "SourceTransform") ??
                            ReadTransformMember(item, "sourceTransform") ??
                            ReadTransformMember(item, "source");
            float weight = ReadFloatMember(item, "Weight", "weight", 1f);
            result.Add(new SourceEntry(transform, weight));
        }

        private static object ReadMember(object obj, string name)
        {
            if (obj == null) return null;
            var type = obj.GetType();
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            try
            {
                var p = type.GetProperty(name, flags);
                if (p != null && p.GetIndexParameters().Length == 0) return p.GetValue(obj, null);
                var f = type.GetField(name, flags);
                if (f != null) return f.GetValue(obj);
            }
            catch { }
            return null;
        }

        private static Transform ReadTransformMember(object obj, string name)
        {
            var value = ReadMember(obj, name);
            if (value is Transform t) return t;
            if (value is GameObject go) return go.transform;
            return null;
        }

        private static float ReadFloatMember(object obj, string publicName, string fallbackName, float fallback)
        {
            try
            {
                object value = ReadMember(obj, publicName) ?? ReadMember(obj, fallbackName);
                return value == null ? fallback : Convert.ToSingle(value);
            }
            catch { return fallback; }
        }

        private static bool ReadBoolMember(object obj, string publicName, string fallbackName, bool fallback)
        {
            try
            {
                object value = ReadMember(obj, publicName) ?? ReadMember(obj, fallbackName);
                return value == null ? fallback : Convert.ToBoolean(value);
            }
            catch { return fallback; }
        }

        private static Vector3 ReadVector3Member(object obj, string name1, string name2, string name3, Vector3 fallback)
        {
            object value = ReadMember(obj, name1) ?? ReadMember(obj, name2) ?? ReadMember(obj, name3);
            return value is Vector3 v ? v : fallback;
        }

        private static bool IsFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

        private static string ShortType(string fullName)
        {
            if (string.IsNullOrEmpty(fullName)) return "Constraint";
            int i = fullName.LastIndexOf('.');
            return i >= 0 ? fullName.Substring(i + 1) : fullName;
        }
    }
}
