using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace AvatarTransmute
{
    /// <summary>
    /// Exports an avatar whose root has a uniform scale at the size VRChat shows. On a working copy the
    /// scale is moved from the root to its direct children, so every world matrix below the root stays
    /// as it is: bones, bind poses, morphs, PhysBones, colliders and constraints need no conversion.
    /// Only data stored in the root's own space has to be multiplied.
    /// </summary>
    internal static class AvatarRootScale
    {
        // Relative difference of the axes: below 0.2 mm on a 2 m avatar.
        private const float UniformTolerance = 1e-4f;
        // Smallest normal float; the determinant of the scale must stay invertible.
        private const float MinimumDeterminant = 1.17549435e-38f;

        private sealed class Record { internal float Scale; }
        private static readonly ConditionalWeakTable<GameObject, Record> Applied =
            new ConditionalWeakTable<GameObject, Record>();

        /// <summary>Why the root scale cannot be exported, or null if it can.</summary>
        internal static string Problem(Vector3 scale)
        {
            string value = $"（現在 {scale.x:G6}, {scale.y:G6}, {scale.z:G6}）";
            if (NonFiniteScaleRepair.HasNonFiniteScale(scale))
                return "アバターのルートの Scale に、数でない値または無限大があります" + value +
                    "。X・Y・Z に同じ正の値を入れてください。";
            if (scale.x <= 0f || scale.y <= 0f || scale.z <= 0f)
                return "アバターのルートの Scale に、0 または負の値があります" + value +
                    "。X・Y・Z に同じ正の値を入れてください。";
            float max = Mathf.Max(scale.x, Mathf.Max(scale.y, scale.z));
            float min = Mathf.Min(scale.x, Mathf.Min(scale.y, scale.z));
            if (max - min > UniformTolerance * max)
                return "アバターのルートの Scale が X・Y・Z で違います" + value +
                    "。形がゆがむため自動では変換しません。X・Y・Z を同じ値にしてください。";
            float determinant = scale.x * scale.y * scale.z;
            if (determinant < MinimumDeterminant || float.IsInfinity(determinant))
                return "アバターのルートの Scale が極端で、計算できません" + value +
                    "。1 に近い値にしてください。";
            return null;
        }

        internal static bool NeedsNormalization(GameObject root) =>
            root && root.transform.localScale != Vector3.one && Problem(root.transform.localScale) == null;

        /// <summary>The scale moved off this working copy, or null if none was.</summary>
        internal static float? AppliedScale(GameObject root) =>
            root && Applied.TryGetValue(root, out var record) ? record.Scale : (float?)null;

        /// <summary>
        /// Returns <paramref name="input"/> itself when there is nothing to do; otherwise a copy the caller
        /// destroys together with the objects added to <paramref name="owned"/>.
        /// </summary>
        internal static GameObject Prepare(GameObject input, List<Object> owned)
        {
            if (!NeedsNormalization(input)) return input;
            var copy = Object.Instantiate(input, input.transform.parent, false);
            try
            {
                copy.name = input.name;
                VrcInitialState.MarkNotSaved(copy);
                Apply(copy, owned);
                return copy;
            }
            catch { Object.DestroyImmediate(copy); throw; }
        }

        internal static void Release(GameObject prepared, GameObject input, List<Object> owned)
        {
            if (prepared && prepared != input) Object.DestroyImmediate(prepared);
            foreach (var item in owned) if (item) Object.DestroyImmediate(item);
            owned.Clear();
        }

        /// <summary>Changes <paramref name="copy"/> in place; never pass a user's avatar.</summary>
        internal static void Apply(GameObject copy, List<Object> owned)
        {
            if (!NeedsNormalization(copy)) return;
            var root = copy.transform;
            float scale = root.localScale.y;
            root.localScale = Vector3.one;
            ScaleChildren(root, scale);
            ScaleRootSpaceMeshes(copy, scale, owned);
            ScaleRootSpaceColliders(copy, scale);
            Applied.Remove(copy);
            Applied.Add(copy, new Record { Scale = scale });
        }

        /// <summary>
        /// Gives a clone of a normalized copy its original root scale back. Animation clips hold the
        /// original local values of the root's children, so they must be sampled against those.
        /// </summary>
        internal static void RestoreForSampling(GameObject source, GameObject clone)
        {
            var scale = AppliedScale(source);
            if (!scale.HasValue) return;
            clone.transform.localScale = Vector3.one * scale.Value;
            ScaleChildren(clone.transform, 1f / scale.Value);
        }

        private static void ScaleChildren(Transform root, float scale)
        {
            foreach (Transform child in root)
            {
                child.localPosition *= scale;
                child.localScale *= scale;
            }
        }

        private static void ScaleRootSpaceMeshes(GameObject copy, float scale, List<Object> owned)
        {
            var root = copy.transform;
            var filter = copy.GetComponent<MeshFilter>();
            if (filter && filter.sharedMesh && filter.sharedMesh.isReadable)
                filter.sharedMesh = ScaledVertices(filter.sharedMesh, scale, owned);
            foreach (var skin in copy.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (skin.rootBone == root || !skin.rootBone && skin.transform == root)
                    skin.localBounds = new Bounds(skin.localBounds.center * scale, skin.localBounds.size * scale);
                var mesh = skin.sharedMesh;
                if (!mesh || !mesh.isReadable) continue;
                var bones = skin.bones;
                var bindposes = mesh.bindposes;
                if (bones.Length != bindposes.Length || Array.IndexOf(bones, root) < 0) continue;
                var clone = Clone(mesh, owned);
                for (int i = 0; i < bones.Length; i++)
                    if (bones[i] == root) bindposes[i] = Matrix4x4.Scale(Vector3.one * scale) * bindposes[i];
                clone.bindposes = bindposes;
                skin.sharedMesh = clone;
            }
        }

        private static Mesh Clone(Mesh mesh, List<Object> owned)
        {
            var clone = Object.Instantiate(mesh);
            clone.name = mesh.name;
            clone.hideFlags = HideFlags.HideAndDontSave;
            owned.Add(clone);
            return clone;
        }

        private static Mesh ScaledVertices(Mesh mesh, float scale, List<Object> owned)
        {
            var clone = Clone(mesh, owned);
            clone.vertices = Array.ConvertAll(mesh.vertices, v => v * scale);
            clone.ClearBlendShapes();
            for (int shape = 0; shape < mesh.blendShapeCount; shape++)
                for (int frame = 0; frame < mesh.GetBlendShapeFrameCount(shape); frame++)
                {
                    var positions = new Vector3[mesh.vertexCount];
                    var normals = new Vector3[mesh.vertexCount];
                    var tangents = new Vector3[mesh.vertexCount];
                    mesh.GetBlendShapeFrameVertices(shape, frame, positions, normals, tangents);
                    clone.AddBlendShapeFrame(mesh.GetBlendShapeName(shape), mesh.GetBlendShapeFrameWeight(shape, frame),
                        Array.ConvertAll(positions, v => v * scale), normals, tangents);
                }
            clone.RecalculateBounds();
            return clone;
        }

        private static void ScaleRootSpaceColliders(GameObject copy, float scale)
        {
            foreach (var component in copy.GetComponentsInChildren<Component>(true))
            {
                if (!component) continue;
                var type = component.GetType();
                if (type.Name == "VRCPhysBoneCollider" && PhysicsSource.ColliderRoot(component) == copy.transform)
                    Multiply(component, scale, "radius", "height", "position");
                else if (type.FullName == PhysicsSource.PortableCollider &&
                    PhysicsSource.ColliderRoot(component) == copy.transform)
                    Multiply(component, scale, "m_radius", "m_height", "m_positionOffset");
                else if (component.transform != copy.transform) continue;
                else if (type.FullName == "UniVRM10.VRM10SpringBoneCollider")
                    Multiply(component, scale, "Radius", "Offset", "Tail");
                else if (type.FullName == "VRM.VRMSpringBoneColliderGroup")
                    using (var data = new SerializedObject(component))
                    {
                        int count = data.FindProperty("Colliders")?.arraySize ?? 0;
                        Multiply(component, scale, Enumerable.Range(0, count)
                            .SelectMany(i => new[] { $"Colliders.Array.data[{i}].Offset", $"Colliders.Array.data[{i}].Radius" })
                            .ToArray());
                    }
            }
        }

        private static void Multiply(Component component, float scale, params string[] paths)
        {
            using (var data = new SerializedObject(component))
            {
                foreach (string path in paths)
                {
                    var property = data.FindProperty(path);
                    if (property == null) continue;
                    if (property.propertyType == SerializedPropertyType.Float) property.floatValue *= scale;
                    else if (property.propertyType == SerializedPropertyType.Vector3) property.vector3Value *= scale;
                }
                data.ApplyModifiedPropertiesWithoutUndo();
            }
        }
    }
}
