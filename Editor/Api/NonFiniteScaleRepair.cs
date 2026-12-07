using System;
using System.Collections.Generic;
using UnityEngine;

namespace AvatarTransmute
{
    internal static class NonFiniteScaleRepair
    {
        internal static GameObject Prepare(GameObject input, List<string> repaired)
        {
            if (!input) throw new ArgumentNullException(nameof(input));
            bool bad(Transform t) => HasNonFiniteScale(t.localScale);
            var originals = input.GetComponentsInChildren<Transform>(true);
            if (Array.TrueForAll(originals, t => !bad(t))) return input;

            // Never modify a scene/prefab source, even if validation ultimately fails.
            var copy = UnityEngine.Object.Instantiate(input);
            try
            {
                var nodes = copy.GetComponentsInChildren<Transform>(true);
                for (int i = 0; i < nodes.Length; i++)
                {
                    var t = nodes[i];
                    if (!bad(t)) continue;
                    bool hasScaleConstraint = false;
                    foreach (var component in t.GetComponents<Component>())
                    {
                        if (!component || !component.GetType().Name.EndsWith("ScaleConstraint", StringComparison.Ordinal)) continue;
                        hasScaleConstraint = true;
                        if (component is Behaviour behaviour) behaviour.enabled = false;
                    }
                    if (!hasScaleConstraint) continue;
                    var value = ReplaceNonFiniteComponents(t.localScale, out bool replaced);
                    if (!replaced) continue;
                    t.localScale = value;
                    repaired.Add(AvatarIds.Label(copy.transform, t));
                }
                return copy;
            }
            catch { UnityEngine.Object.DestroyImmediate(copy); throw; }
        }
        internal static void Report(AvatarReport report, List<string> repaired)
        {
            if (repaired.Count > 0) report.Add(Severity.Warning, "NONFINITE_CONSTRAINT_SCALE_REPAIRED", "",
                $"出力専用コピーのScaleConstraint由来の非有限Scale {repaired.Count} 箇所を1へ置換し、当該Constraintを無効化しました。元のScene/Prefabは変更していません。" +
                "本来のScaleは復元できないため、手足の外観とSkinの変形を確認してください。場所: " + string.Join(", ", repaired));
        }
        internal static bool HasNonFiniteScale(Vector3 value) =>
            Invalid(value.x) || Invalid(value.y) || Invalid(value.z);

        internal static Vector3 ReplaceNonFiniteComponents(Vector3 value, out bool replaced)
        {
            bool x = Invalid(value.x), y = Invalid(value.y), z = Invalid(value.z);
            replaced = x || y || z;
            return new Vector3(x ? 1f : value.x, y ? 1f : value.y, z ? 1f : value.z);
        }

        private static bool Invalid(float v) => float.IsNaN(v) || float.IsInfinity(v);
    }
}
