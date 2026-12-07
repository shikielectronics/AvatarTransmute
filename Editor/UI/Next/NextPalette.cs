using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine.UIElements;

namespace AvatarTransmute
{
    internal enum NextPaletteEntryKind
    {
        Action,
        Setting
    }

    internal sealed class NextPaletteEntryDefinition
    {
        internal string Id { get; }
        internal NextPaletteEntryKind Kind { get; }
        internal string[] Labels { get; }
        internal string[] PageLabels { get; }
        internal string Icon { get; }
        internal string Shortcut { get; }
        internal NextPage? Page { get; }
        internal string TargetName { get; }
        internal Action Invoke { get; }
        internal bool RequiresAdvanced { get; }

        internal NextPaletteEntryDefinition(string id, NextPaletteEntryKind kind, string[] labels,
            string[] pageLabels = null, string icon = null, string shortcut = null,
            NextPage? page = null, string targetName = null, Action invoke = null,
            bool requiresAdvanced = false)
        {
            Id = id ?? string.Empty;
            Kind = kind;
            Labels = NormalizeTranslations(labels);
            PageLabels = NormalizeTranslations(pageLabels);
            Icon = icon ?? string.Empty;
            Shortcut = shortcut ?? string.Empty;
            Page = page;
            TargetName = targetName ?? string.Empty;
            Invoke = invoke;
            RequiresAdvanced = requiresAdvanced;
        }

        private static string[] NormalizeTranslations(string[] values)
        {
            if (values == null || values.Length == 0) return new[] { string.Empty, string.Empty, string.Empty, string.Empty, string.Empty };
            if (values.Length == 5) return (string[])values.Clone();

            var result = new string[5];
            string fallback = values.Length > 1 ? values[1] ?? string.Empty : values[0] ?? string.Empty;
            for (int i = 0; i < result.Length; i++)
                result[i] = i < values.Length ? values[i] ?? string.Empty : fallback;
            return result;
        }
    }

    internal sealed class NextPaletteEntry
    {
        private readonly NextPaletteEntryDefinition definition;

        internal string Id => definition.Id;
        internal NextPaletteEntryKind Kind => definition.Kind;
        internal string Icon => definition.Icon;
        internal string Shortcut => definition.Shortcut;
        internal NextPage? Page => definition.Page;
        internal string TargetName => definition.TargetName;
        internal Action Invoke => definition.Invoke;
        internal bool RequiresAdvanced => definition.RequiresAdvanced;

        internal NextPaletteEntry(NextPaletteEntryDefinition definition)
        {
            this.definition = definition;
        }

        internal string LabelAt(int languageIndex) => definition.Labels[ClampLanguage(languageIndex)];

        internal string TitleAt(int languageIndex)
        {
            int index = ClampLanguage(languageIndex);
            string label = definition.Labels[index];
            if (Kind != NextPaletteEntryKind.Setting || string.IsNullOrEmpty(definition.PageLabels[index]))
                return label;
            return label + " — " + definition.PageLabels[index];
        }

        internal bool Matches(string query)
        {
            string normalizedQuery = Normalize(query);
            if (normalizedQuery.Length == 0) return true;

            for (int i = 0; i < definition.Labels.Length; i++)
            {
                if (IsMatch(normalizedQuery, TitleAt(i))) return true;
                if (IsMatch(normalizedQuery, definition.Labels[i])) return true;
                if (Kind == NextPaletteEntryKind.Setting && IsMatch(normalizedQuery, definition.PageLabels[i]))
                    return true;
            }
            return false;
        }

        private static bool IsMatch(string normalizedQuery, string value)
        {
            string candidate = Normalize(value);
            if (candidate.Length == 0) return false;
            if (candidate.IndexOf(normalizedQuery, StringComparison.Ordinal) >= 0) return true;

            int queryIndex = 0;
            for (int i = 0; i < candidate.Length && queryIndex < normalizedQuery.Length; i++)
                if (candidate[i] == normalizedQuery[queryIndex]) queryIndex++;
            return queryIndex == normalizedQuery.Length;
        }

        private static string Normalize(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return string.Empty;
            return new string(value.Trim().ToLowerInvariant().Where(c => !char.IsWhiteSpace(c)).ToArray());
        }

        private static int ClampLanguage(int languageIndex) => Math.Max(0, Math.Min(4, languageIndex));
    }

    internal static class NextPaletteEntryBuilder
    {
        internal static List<NextPaletteEntry> Build(IEnumerable<NextPaletteEntryDefinition> definitions)
        {
            var entries = new List<NextPaletteEntry>();
            var ids = new HashSet<string>(StringComparer.Ordinal);
            if (definitions == null) return entries;

            foreach (var definition in definitions)
            {
                if (definition == null || string.IsNullOrWhiteSpace(definition.Id) || !ids.Add(definition.Id))
                    continue;
                entries.Add(new NextPaletteEntry(definition));
            }
            return entries;
        }

        internal static List<NextPaletteEntry> Filter(IEnumerable<NextPaletteEntry> entries, string query)
        {
            var filtered = new List<NextPaletteEntry>();
            if (entries == null) return filtered;

            foreach (var entry in entries)
                if (entry != null && entry.Matches(query)) filtered.Add(entry);
            return filtered;
        }
    }

    internal static class NextPaletteSettingsIndexer
    {
        private static readonly NextPage[] settingPages =
        {
            NextPage.Materials,
            NextPage.Expressions,
            NextPage.Outfits,
            NextPage.Physics,
            NextPage.Meta,
            NextPage.Reduce,
            NextPage.Covered,
            NextPage.Bones,
            NextPage.Meshes,
            NextPage.Export
        };

        internal static List<NextPaletteEntryDefinition> Collect(
            Action<NextPage, VisualElement> buildPage,
            Func<NextPage, string, string, bool, NextPaletteEntryDefinition> createDefinition)
        {
            var definitions = new List<NextPaletteEntryDefinition>();
            if (buildPage == null || createDefinition == null) return definitions;

            foreach (var page in settingPages)
            {
                var pageContent = new VisualElement();
                buildPage(page, pageContent);
                definitions.AddRange(CollectFromPage(pageContent, page, createDefinition));
            }
            return definitions;
        }

        internal static List<NextPaletteEntryDefinition> CollectFromPage(VisualElement pageContent,
            NextPage page, Func<NextPage, string, string, bool, NextPaletteEntryDefinition> createDefinition)
        {
            var definitions = new List<NextPaletteEntryDefinition>();
            if (pageContent == null || createDefinition == null) return definitions;

            pageContent.Query<VisualElement>(className: "at-next__palette-setting").ForEach(row =>
            {
                if (!(row.userData is string key) || string.IsNullOrEmpty(key)) return;
                var definition = createDefinition(page, key, row.name,
                    row.ClassListContains("at-next__advanced"));
                if (definition != null) definitions.Add(definition);
            });
            return definitions;
        }
    }

    internal sealed class NextPaletteSelectionModel
    {
        private int count;

        internal int SelectedIndex { get; private set; } = -1;

        internal void Reset(int itemCount)
        {
            count = Math.Max(0, itemCount);
            SelectedIndex = count == 0 ? -1 : 0;
        }

        internal int Move(int delta)
        {
            if (count == 0) return SelectedIndex = -1;
            if (SelectedIndex < 0) return SelectedIndex = 0;

            SelectedIndex = ((SelectedIndex + delta) % count + count) % count;
            return SelectedIndex;
        }
    }
}
