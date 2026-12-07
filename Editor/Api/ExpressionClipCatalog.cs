using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace AvatarTransmute
{
    internal sealed class ExpressionClipChoice
    {
        internal AnimationClip Clip;
        internal string Label;
        internal string StableId;
        internal string SearchText;
    }

    internal static class ExpressionClipCatalog
    {
        private const string DuplicateSeparator = " · ";
        internal const int DefaultLimit = 50;

        internal static ExpressionClipChoice[] Describe(IEnumerable<AnimationClip> clips)
        {
            var seen = new HashSet<AnimationClip>();
            var entries = new List<ExpressionClipChoice>();
            foreach (var clip in clips ?? Enumerable.Empty<AnimationClip>())
            {
                if (!clip || !seen.Add(clip)) continue;
                string assetPath = AssetDatabase.GetAssetPath(clip) ?? string.Empty;
                bool mainAsset = !string.IsNullOrEmpty(assetPath) &&
                    AssetDatabase.LoadMainAssetAtPath(assetPath) == clip;
                string label = BaseLabel(assetPath, clip.name, mainAsset);
                string stableId = StableId(clip, assetPath);
                string fileName = FileLabel(assetPath);
                entries.Add(new ExpressionClipChoice
                {
                    Clip = clip,
                    Label = label,
                    StableId = stableId,
                    SearchText = label + "\n" + (clip.name ?? string.Empty) + "\n" + fileName
                });
            }

            var duplicateLabels = new HashSet<string>(
                entries.GroupBy(e => e.Label, StringComparer.Ordinal)
                    .Where(g => g.Count() > 1)
                    .Select(g => g.Key),
                StringComparer.Ordinal);
            foreach (var entry in entries)
            {
                if (duplicateLabels.Contains(entry.Label))
                    entry.Label = entry.Label + DuplicateSeparator + ShortIdentifier(entry.StableId);
                entry.SearchText += "\n" + entry.Label;
            }
            return entries.ToArray();
        }

        internal static ExpressionClipChoice[] Filter(IEnumerable<ExpressionClipChoice> choices, string query,
            int limit = DefaultLimit)
        {
            return Filter(choices, query, limit, out _);
        }

        internal static ExpressionClipChoice[] Filter(IEnumerable<ExpressionClipChoice> choices, string query,
            int limit, out int total)
        {
            string trimmed = (query ?? string.Empty).Trim();
            var matches = (choices ?? Enumerable.Empty<ExpressionClipChoice>())
                .Where(choice => choice != null && choice.Clip)
                .Where(choice => trimmed.Length == 0 ||
                    (choice.SearchText ?? string.Empty).IndexOf(trimmed, StringComparison.OrdinalIgnoreCase) >= 0)
                .ToArray();
            total = matches.Length;
            if (limit <= 0) return matches;
            return matches.Take(limit).ToArray();
        }

        internal static string BaseLabel(string assetPath, string clipName, bool mainAsset)
        {
            string fileName = FileLabel(assetPath);
            if (mainAsset && !string.IsNullOrEmpty(fileName) &&
                string.Equals(System.IO.Path.GetExtension(assetPath), ".anim", StringComparison.OrdinalIgnoreCase))
                return fileName;
            if (!string.IsNullOrWhiteSpace(clipName)) return clipName.Trim();
            return string.IsNullOrEmpty(fileName) ? "AnimationClip" : fileName;
        }

        internal static string StableId(AnimationClip clip, string assetPath)
        {
            if (!string.IsNullOrEmpty(assetPath) &&
                AssetDatabase.TryGetGUIDAndLocalFileIdentifier(clip, out string guid, out long localId))
                return guid + ":" + localId.ToString(CultureInfo.InvariantCulture);
            return "transient:" + (clip ? clip.name : string.Empty) + ":" +
                (clip ? clip.GetInstanceID().ToString(CultureInfo.InvariantCulture) : "0");
        }

        internal static string ShortIdentifier(string stableId)
        {
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(stableId ?? string.Empty));
                var text = new StringBuilder(8);
                for (int i = 0; i < 4; i++) text.Append(hash[i].ToString("x2", CultureInfo.InvariantCulture));
                return text.ToString();
            }
        }

        private static string FileLabel(string assetPath)
        {
            if (string.IsNullOrEmpty(assetPath)) return string.Empty;
            try { return System.IO.Path.GetFileNameWithoutExtension(assetPath); }
            catch (ArgumentException) { return string.Empty; }
        }
    }
}
