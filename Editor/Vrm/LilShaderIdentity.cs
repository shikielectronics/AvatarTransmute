using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace AvatarTransmute
{
    // Custom lilToon shaders keep lilToon's declarations but may use any name. This maps them to the
    // installed lilToon shader they were generated from, so name-based rules see the standard name.
    // Only shader declarations are read: a material keeps old values after its shader is switched.
    internal static class LilShaderIdentity
    {
        private const string VersionProperty = "_lilToonVersion";
        // Tolerates a derivative made from another lilToon version, which lacks a few properties.
        private const float RequiredCoverage = 0.9f;
        // Low, because a derivative may drop variants such as lightmaps.
        private const float RequiredKeywords = 0.5f;

        private sealed class Structure
        {
            internal Shader Shader;
            internal HashSet<string> Properties, Keywords;
            internal List<string> Passes;
            internal string RenderType;
        }

        private static readonly Dictionary<int, Shader> Equivalents = new Dictionary<int, Shader>();
        private static readonly Dictionary<int, string> Names = new Dictionary<int, string>();
        private static List<Structure> standards;
        private static string standardFolder;

        [InitializeOnLoadMethod]
        private static void ClearCacheOnImport() => EditorApplication.projectChanged += () =>
        {
            Equivalents.Clear();
            Names.Clear();
            standards = null;
        };

        internal static string NameOf(Material material) =>
            material && material.shader ? NameOf(material.shader) : string.Empty;

        internal static string NameOf(Shader shader)
        {
            int id = shader.GetInstanceID();
            if (Names.TryGetValue(id, out string name)) return name;
            var standard = StandardOf(shader);
            return Names[id] = standard ? standard.name : shader.name;
        }

        // Null for the standard shaders themselves and for shaders that are not lilToon.
        internal static Shader StandardOf(Shader shader)
        {
            if (!shader) return null;
            int id = shader.GetInstanceID();
            if (!Equivalents.TryGetValue(id, out var standard))
                Equivalents[id] = standard = FindStandard(shader);
            return standard;
        }

        // Properties added by the derivative whose values can change the look of this material.
        internal static List<string> ChangedOwnProperties(Material material)
        {
            var changed = new List<string>();
            var shader = material ? material.shader : null;
            var standard = StandardOf(shader);
            if (!standard) return changed;
            var disabled = new List<string>();
            var features = new List<string>();
            for (int i = 0; i < shader.GetPropertyCount(); i++)
            {
                // lilToon convention: _UseFoo switches every _Foo* property.
                string name = shader.GetPropertyName(i);
                if (!name.StartsWith("_Use", StringComparison.Ordinal) || name.Length == 4 ||
                    !IsNumber(shader.GetPropertyType(i))) continue;
                string feature = "_" + name.Substring(4);
                features.Add(feature);
                if (material.GetFloat(name) == 0) disabled.Add(feature);
            }
            for (int i = 0; i < shader.GetPropertyCount(); i++)
            {
                string name = shader.GetPropertyName(i);
                if (standard.FindPropertyIndex(name) >= 0 || !Changed(material, shader, i, name)) continue;
                string owner = features.Where(x => name.StartsWith(x, StringComparison.Ordinal))
                    .OrderByDescending(x => x.Length).FirstOrDefault();
                if (owner == null || !disabled.Contains(owner)) changed.Add(name);
            }
            return changed;
        }

        private static bool IsNumber(ShaderPropertyType type) =>
            type == ShaderPropertyType.Float || type == ShaderPropertyType.Range;

        private static bool Changed(Material material, Shader shader, int index, string name)
        {
            switch (shader.GetPropertyType(index))
            {
                case ShaderPropertyType.Texture:
                    return material.GetTexture(name);
                case ShaderPropertyType.Color:
                    return material.GetColor(name) != (Color)shader.GetPropertyDefaultVectorValue(index);
                case ShaderPropertyType.Vector:
                    return material.GetVector(name) != shader.GetPropertyDefaultVectorValue(index);
                case ShaderPropertyType.Int:
                    return material.GetInteger(name) != shader.GetPropertyDefaultIntValue(index);
                default:
                    return !Mathf.Approximately(material.GetFloat(name), shader.GetPropertyDefaultFloatValue(index));
            }
        }

        private static Shader FindStandard(Shader shader)
        {
            if (shader.FindPropertyIndex(VersionProperty) < 0) return null;
            var candidates = Standards();
            if (candidates.Count == 0 || FolderOf(shader) == standardFolder) return null;
            var source = Read(shader);
            var best = candidates
                .Where(x => x.Properties.Count(source.Properties.Contains) >= RequiredCoverage * x.Properties.Count)
                .OrderByDescending(x => Similarity(source, x))
                // The fur variants differ only by queue. A derivative may change it, so it decides ties only.
                .ThenByDescending(x => x.Shader.renderQueue == shader.renderQueue)
                // Tessellation variants are structurally equal to the plain ones and convert the same way.
                .ThenBy(x => x.Shader.name.Length)
                .FirstOrDefault();
            // Check the winner only, so a failed outline derivative is not replaced by a plain variant.
            return best != null && DrawsLike(source, best) ? best.Shader : null;
        }

        // Another shader can reuse all declarations and draw in its own way. A derivative may add passes,
        // but it keeps the main passes of the standard shader and the variants they are compiled with.
        private static bool DrawsLike(Structure source, Structure standard) =>
            standard.Passes.Where(x => x.StartsWith("FORWARD", StringComparison.Ordinal) &&
                !x.StartsWith("FORWARD_ADD", StringComparison.Ordinal)).All(source.Passes.Contains) &&
            standard.Keywords.Count(source.Keywords.Contains) >= RequiredKeywords * standard.Keywords.Count;

        private static List<Structure> Standards()
        {
            if (standards != null) return standards;
            standards = new List<Structure>();
            var main = Shader.Find("lilToon");
            standardFolder = FolderOf(main);
            if (string.IsNullOrEmpty(standardFolder)) return standards;
            foreach (string guid in AssetDatabase.FindAssets("t:Shader", new[] { standardFolder }))
            {
                var shader = AssetDatabase.LoadAssetAtPath<Shader>(AssetDatabase.GUIDToAssetPath(guid));
                if (shader && shader.name.IndexOf("lilToon", StringComparison.OrdinalIgnoreCase) >= 0 &&
                    shader.FindPropertyIndex(VersionProperty) >= 0)
                    standards.Add(Read(shader));
            }
            return standards;
        }

        private static string FolderOf(Shader shader)
        {
            string path = shader ? AssetDatabase.GetAssetPath(shader) : null;
            return string.IsNullOrEmpty(path) ? string.Empty : Path.GetDirectoryName(path).Replace('\\', '/');
        }

        private static Structure Read(Shader shader)
        {
            // Pass names are only exposed through a material.
            var material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                return new Structure
                {
                    Shader = shader,
                    Properties = new HashSet<string>(Enumerable.Range(0, shader.GetPropertyCount())
                        .Select(shader.GetPropertyName)),
                    Keywords = new HashSet<string>(shader.keywordSpace.keywordNames),
                    Passes = Enumerable.Range(0, material.passCount).Select(material.GetPassName).ToList(),
                    RenderType = material.GetTag("RenderType", false, string.Empty)
                };
            }
            finally { UnityEngine.Object.DestroyImmediate(material); }
        }

        private static float Similarity(Structure a, Structure b)
        {
            float score = Overlap(a.Properties.Count, b.Properties.Count, a.Properties.Count(b.Properties.Contains)) +
                Overlap(a.Keywords.Count, b.Keywords.Count, a.Keywords.Count(b.Keywords.Contains));
            var rest = new List<string>(b.Passes);
            score += Overlap(a.Passes.Count, b.Passes.Count, a.Passes.Count(rest.Remove));
            return score + (a.RenderType == b.RenderType ? 1 : 0);
        }

        private static float Overlap(int a, int b, int common) =>
            a + b == common ? 1 : common / (float)(a + b - common);
    }
}
