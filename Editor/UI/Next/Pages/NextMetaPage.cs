using System;
using System.Linq;
using SHIKI.UI;
using UnityEngine.UIElements;
using static AvatarTransmute.NextConversionUi;
using static AvatarTransmute.NextUi;

namespace AvatarTransmute
{
    internal static class NextMetaPage
    {
        internal static void Build(VisualElement root, AvatarTransmuteSession session, bool advanced, Action changed)
        {
            Heading(root, T("meta"), T("desc_meta"));
            var options = session.PageOptions;
            var notice = Box("at-next__meta-alert");
            root.Add(notice);
            var card = Surface();
            root.Add(card);

            var title = new ShikiTextField { name = "next-meta-title" };
            var author = new ShikiTextField(T("meta_author_example")) { name = "next-meta-author" };
            title.SetValueWithoutNotify(options.title);
            author.SetValueWithoutNotify(options.author);
            var titleRow = Row("meta_title", title);
            var authorRow = Row("meta_author", author);
            title.RegisterValueChangedCallback(evt => Edit(o => o.title = evt.newValue));
            author.RegisterValueChangedCallback(evt => Edit(o => o.author = evt.newValue));
            card.Body.Add(titleRow);
            card.Body.Add(authorRow);
            if (advanced)
            {
                card.Body.Add(Row("meta_version", Field("next-meta-version", options.version,
                    value => Edit(o => o.version = value)), advanced: true));
            }

            Choice("meta_permission", options.avatarPermission, new[] { "onlyAuthor", "onlySeparatelyLicensedPerson", "everyone" },
                new[] { "meta_only_author", "meta_licensed", "meta_everyone" }, (o, v) => o.avatarPermission = v);
            Choice("meta_commercial", options.commercialUsage, new[] { "personalNonProfit", "personalProfit", "corporation" },
                new[] { "meta_nonprofit", "meta_personal_profit", "meta_corporation" }, (o, v) => o.commercialUsage = v);

            if (advanced)
            {
                Choice("meta_modification", options.modification,
                    new[] { "prohibited", "allowModification", "allowModificationRedistribution" },
                    new[] { "meta_prohibited", "meta_modify", "meta_modify_redistribute" },
                    (o, v) => o.modification = v, true);
                card.Body.Add(Row("meta_copyright", Field("next-meta-copyright", options.copyrightInformation,
                    value => Edit(o => o.copyrightInformation = value)), advanced: true));
                card.Body.Add(Row("meta_license", Field("next-meta-license", options.otherLicenseUrl,
                    value => Edit(o => o.otherLicenseUrl = value)), advanced: true));
                AddToggle("meta_redistribution", options.allowRedistribution, (o, v) => o.allowRedistribution = v);
                AddToggle("meta_violence", options.allowViolentUsage, (o, v) => o.allowViolentUsage = v);
                AddToggle("meta_sexual", options.allowSexualUsage, (o, v) => o.allowSexualUsage = v);
                AddToggle("meta_politics", options.allowPoliticalOrReligiousUsage, (o, v) => o.allowPoliticalOrReligiousUsage = v);
                AddToggle("meta_hate", options.allowAntisocialOrHateUsage, (o, v) => o.allowAntisocialOrHateUsage = v);
            }
            ValidateFields();

            void ValidateFields()
            {
                bool titleMissing = string.IsNullOrWhiteSpace(options.title);
                bool authorMissing = string.IsNullOrWhiteSpace(options.author);
                titleRow.Description = titleMissing ? T("meta_field_required") : "";
                authorRow.Description = authorMissing ? T("meta_field_required") : "";
                titleRow.EnableInClassList("at-next__meta-missing", titleMissing);
                authorRow.EnableInClassList("at-next__meta-missing", authorMissing);
                notice.Clear();
                if (titleMissing || authorMissing)
                    notice.Add(new ShikiAlert(ShikiAlertVariant.Danger, T(titleMissing && authorMissing ? "meta_missing" :
                        titleMissing ? "meta_need_title" : "meta_need_author"), T("meta_need_desc")));
            }

            void Edit(Action<VrmExportOptions> edit)
            {
                session.EditPageSettings(T("meta"), edit);
                ValidateFields();
                changed();
            }

            void Choice(string key, string current, string[] values, string[] labels,
                Action<VrmExportOptions, string> setter, bool extra = false)
            {
                int selected = Array.IndexOf(values, current);
                if (selected < 0)
                {
                    selected = values.Length;
                    values = values.Append(current).ToArray();
                    labels = labels.Append("meta_invalid").ToArray();
                }
                var control = new ShikiSelect(labels.Select(T), selected) { name = "next-" + key.Replace('_', '-') };
                control.RegisterValueChangedCallback(evt => Edit(o => setter(o, values[evt.newValue])));
                card.Body.Add(Row(key, control, advanced: extra));
            }

            void AddToggle(string key, bool value, Action<VrmExportOptions, bool> setter) =>
                card.Body.Add(Row(key, Toggle("next-" + key.Replace('_', '-'), value,
                    v => Edit(o => setter(o, v))), advanced: true));
        }
    }
}
