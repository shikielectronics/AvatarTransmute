using System;
using System.Collections.Generic;
using UnityEngine;

namespace AvatarTransmute
{
    public static class AvatarIds
    {
        public static string Of(Transform root, Transform target)
        {
            if (!root || !target)
                throw new ArgumentNullException();
            var parts = new List<string>();
            for (var t = target; t != root; t = t.parent)
            {
                if (!t || !t.parent)
                    throw new ArgumentException("Target is outside avatar.");
                parts.Add(t.GetSiblingIndex().ToString());
            }
            parts.Reverse();
            return string.Join("/", parts);
        }
        public static Transform Resolve(Transform root, string id)
        {
            if (!root || id == null)
                return null;
            if (id.Length == 0)
                return root;
            var t = root;
            foreach (var part in id.Split('/'))
            {
                if (!int.TryParse(part, out var n) || n < 0 || n >= t.childCount)
                    return null;
                t = t.GetChild(n);
            }
            return t;
        }
        public static string Label(Transform root, Transform t)
        {
            return UnityEditor.AnimationUtility.CalculateTransformPath(t, root);
        }
    }
}
