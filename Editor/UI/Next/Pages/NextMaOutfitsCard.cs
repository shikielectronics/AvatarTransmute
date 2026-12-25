using System;
using System.Collections.Generic;
using System.Linq;
using SHIKI.UI;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using static AvatarTransmute.NextUi;

namespace AvatarTransmute
{
    internal static class NextMaOutfitsCard
    {
        internal static VisualElement Build(AvatarTransmuteSession session, Action changed, Action<bool> syncPreview)
        {
            var container = new VisualElement { name = "next-ma-outfits" };
            container.AddToClassList("at-next__ma-outfits");
            Label addError = null;

            void ShowError(string key)
            {
                if (addError == null) return;
                bool show = !string.IsNullOrEmpty(key);
                addError.text = show ? T(key) : "";
                addError.style.display = show ? DisplayStyle.Flex : DisplayStyle.None;
            }

            void Edit(Action<VrmExportOptions> edit, bool immediate = true)
            {
                session.EditPageSettings(T("ma_outfits_title"), o =>
                {
                    o.maOutfitSelections ??= new List<ModularAvatarOutfitSetting>();
                    o.maOutfitPrefabs ??= new List<ModularAvatarOutfitPrefabSetting>();
                    edit(o);
                });
                changed();
                syncPreview(immediate);
                Render();
            }

            void EditOptimization(Action<OptimizationOptions> edit)
            {
                session.EditPageOptimization(T("ma_outfits_title"), o =>
                {
                    o.excludedObjectIds ??= new List<string>();
                    edit(o);
                });
                changed();
                syncPreview(true);
                Render();
            }

            void AddPrefab(GameObject asset)
            {
                if (!asset) return;
                string error = null;
                session.EditPageSettings(T("ma_outfits_title"), o =>
                {
                    o.maOutfitSelections ??= new List<ModularAvatarOutfitSetting>();
                    o.maOutfitPrefabs ??= new List<ModularAvatarOutfitPrefabSetting>();
                    ModularAvatarOutfits.TryAddPrefab(o, asset, out error, out _);
                });
                if (!string.IsNullOrEmpty(error))
                {
                    Render();
                    ShowError(error);
                    return;
                }
                changed();
                syncPreview(true);
                Render();
                ShowError(null);
            }

            void Render()
            {
                container.Clear();
                addError = null;
                if (!ModularAvatarOutfits.IsModularAvatarInstalled)
                {
                    var notice = Text(T("ma_outfits_no_ma"), "at-next__conversion-note");
                    notice.name = "next-ma-outfits-no-ma";
                    container.Add(notice);
                    return;
                }
                container.Add(NextMaFinalizeUi.CreateSuccessBanner(session));
                container.Add(NextMaFinalizeUi.CreateFailureList(session, "next-ma-finalize-failures"));
                container.Add(NextMaFinalizeUi.CreateReferenceIssueList(session, "next-ma-finalize-reference-issues"));

                var avatar = session.Avatar;
                var outfits = ModularAvatarOutfits.Discover(avatar);
                var prefabs = (session.PageOptions.maOutfitPrefabs ?? new List<ModularAvatarOutfitPrefabSetting>())
                    .Where(item => item != null).ToList();
                var stale = new List<ModularAvatarOutfitSetting>();
                foreach (var setting in session.PageOptions.maOutfitSelections ?? new List<ModularAvatarOutfitSetting>())
                {
                    if (setting == null) continue;
                    if (!ModularAvatarOutfits.TryResolveInAvatar(avatar, setting, out _, out _, out _))
                        stale.Add(setting);
                }

                bool showCard = outfits.Count > 0 || prefabs.Count > 0 || stale.Count > 0;
                VisualElement host;
                VisualElement dropTarget;
                if (showCard)
                {
                    var card = new ShikiCard(T("ma_outfits_title")) { name = "next-ma-outfits-card" };
                    card.AddToClassList("at-next__ma-outfits-card");
                    int count = outfits.Count + prefabs.Count;
                    if (count > 0) card.HeaderActions.Add(new ShikiBadge(F("ma_outfits_count", count)));
                    card.Body.AddToClassList("at-next__ma-outfits-body");
                    host = card.Body;
                    dropTarget = card;
                    container.Add(card);
                }
                else
                {
                    host = new VisualElement { name = "next-ma-outfits-add-only" };
                    host.AddToClassList("at-next__ma-outfits-add-only");
                    dropTarget = host;
                    container.Add(host);
                }

                bool hasPending = NextMaFinalizeUi.NeedsFinalize(avatar, session.PageOptions);
                if (hasPending)
                {
                    bool auto = NextMaFinalizeUi.WillAutoApply(avatar, session.PageOptions);
                    var notice = Box("at-next__finalize-row");
                    notice.AddToClassList("at-next__ma-finalize-row");
                    var label = Text(T(auto ? "ma_outfits_bake_optional" : "ma_outfits_bake_required"),
                        auto ? "at-next__conversion-note" : "at-next__ma-outfit-warning");
                    label.name = "next-ma-outfits-bake-required";
                    notice.Add(label);
                    var finalize = NextMaFinalizeUi.CreateButton(session, null,
                        () => { changed(); Render(); }, "next-ma-outfits-finalize-button",
                        auto ? ShikiButtonVariant.Secondary : ShikiButtonVariant.Primary, ShikiButtonSize.Sm);
                    notice.Add(finalize);
                    host.Add(notice);
                    host.Add(NextMaFinalizeUi.CreateErrorLabel(session, "next-ma-outfits-finalize-error"));
                }

                if (showCard)
                {
                    var rows = new ScrollView(ScrollViewMode.Vertical) { name = "next-ma-outfits-rows" };
                    rows.AddToClassList("at-next__ma-outfits-rows");
                    int outfitIndex = 0;
                    foreach (var outfit in outfits)
                    {
                        var current = outfit;
                        var row = new VisualElement { name = "next-ma-outfit-row-" + outfitIndex };
                        row.AddToClassList("at-next__ma-outfit-row");
                        var info = new VisualElement();
                        info.AddToClassList("at-next__ma-outfit-info");
                        var nameRow = new VisualElement();
                        nameRow.AddToClassList("at-next__ma-outfit-name-row");
                        var label = Text(current.displayName, "at-next__ma-outfit-name");
                        label.tooltip = current.label;
                        nameRow.Add(label);
                        if (current.isAccessory)
                        {
                            var badge = new ShikiBadge(T("ma_outfits_accessory"));
                            badge.AddToClassList("at-next__ma-outfit-badge");
                            nameRow.Add(badge);
                        }
                        info.Add(nameRow);
                        info.Add(Text(F("ma_outfits_row_detail", current.meshCount, current.springCount),
                            "at-next__ma-outfit-detail"));
                        if (current.boneMismatch)
                            info.Add(Text(T("ma_outfits_bone_mismatch"), "at-next__ma-outfit-warning"));
                        if (!current.selectable)
                        {
                            var reason = Text(T("ma_outfits_unit_unsafe") +
                                (string.IsNullOrEmpty(current.unsafeReason) ? "" : " " + current.unsafeReason),
                                "at-next__ma-outfit-warning");
                            reason.name = "next-ma-outfit-unsafe-" + outfitIndex;
                            info.Add(reason);
                        }
                        row.Add(info);

                        if (current.selectable)
                        {
                            var toggle = new ShikiSwitch { name = "next-ma-outfit-switch-" + outfitIndex };
                            toggle.AddToClassList("at-next__conversion-switch");
                            toggle.tooltip = T("ma_outfits_toggle_tooltip");
                            toggle.SetValueWithoutNotify(ModularAvatarOutfits.ResolveWorn(session.PageOptions, current));
                            toggle.RegisterValueChangedCallback(evt =>
                                Edit(o => ModularAvatarOutfits.SetSelection(o, current, evt.newValue)));
                            row.Add(toggle);
                        }
                        rows.Add(row);
                        outfitIndex++;
                    }

                    int prefabIndex = 0;
                    foreach (var prefab in prefabs)
                    {
                        var current = prefab;
                        var asset = ModularAvatarOutfits.LoadPrefabAsset(current);
                        string displayName = asset ? asset.name
                            : !string.IsNullOrEmpty(current.instanceName) ? current.instanceName
                            : !string.IsNullOrEmpty(current.assetPath) ? current.assetPath : current.guid;
                        var row = new VisualElement { name = "next-ma-outfit-prefab-row-" + prefabIndex };
                        row.AddToClassList("at-next__ma-outfit-row");
                        var info = new VisualElement();
                        info.AddToClassList("at-next__ma-outfit-info");
                        var label = Text(displayName, "at-next__ma-outfit-name");
                        label.tooltip = current.assetPath ?? "";
                        info.Add(label);
                        if (asset)
                        {
                            info.Add(Text(F("ma_outfits_row_detail", ModularAvatarOutfits.CountMeshes(asset),
                                ModularAvatarOutfits.CountSprings(asset)), "at-next__ma-outfit-detail"));
                        }
                        else
                        {
                            info.Add(Text(T("ma_outfits_prefab_missing"), "at-next__ma-outfit-warning"));
                        }
                        row.Add(info);

                        var toggle = new ShikiSwitch { name = "next-ma-outfit-prefab-switch-" + prefabIndex };
                        toggle.AddToClassList("at-next__conversion-switch");
                        toggle.tooltip = T("ma_outfits_toggle_tooltip");
                        toggle.SetValueWithoutNotify(current.worn);
                        toggle.RegisterValueChangedCallback(evt =>
                            Edit(o => ModularAvatarOutfits.SetPrefabWorn(o, current, evt.newValue)));
                        row.Add(toggle);

                        var remove = new ShikiButton(T("ma_outfits_remove"), ShikiButtonVariant.Ghost,
                            ShikiButtonSize.Sm) { name = "next-ma-outfit-remove-" + prefabIndex };
                        remove.AddToClassList("at-next__ma-outfit-remove");
                        remove.clicked += () => Edit(o => ModularAvatarOutfits.RemovePrefab(o, current));
                        row.Add(remove);
                        rows.Add(row);
                        prefabIndex++;
                    }

                    int staleIndex = 0;
                    foreach (var setting in stale)
                    {
                        var current = setting;
                        var row = new VisualElement { name = "next-ma-outfit-stale-row-" + staleIndex };
                        row.AddToClassList("at-next__ma-outfit-row");
                        var info = new VisualElement();
                        info.AddToClassList("at-next__ma-outfit-info");
                        string displayName = !string.IsNullOrEmpty(current.name) ? current.name
                            : !string.IsNullOrEmpty(current.label) ? current.label : current.path;
                        info.Add(Text(displayName, "at-next__ma-outfit-name"));
                        info.Add(Text(T("ma_outfits_missing"), "at-next__ma-outfit-warning"));
                        row.Add(info);
                        var remove = new ShikiButton(T("ma_outfits_remove"), ShikiButtonVariant.Ghost,
                            ShikiButtonSize.Sm) { name = "next-ma-outfit-remove-stale-" + staleIndex };
                        remove.AddToClassList("at-next__ma-outfit-remove");
                        remove.clicked += () => Edit(o => ModularAvatarOutfits.RemoveSelection(o, current));
                        row.Add(remove);
                        rows.Add(row);
                        staleIndex++;
                    }
                    host.Add(rows);
                    if (outfits.Count > 0 || prefabs.Count > 0)
                        host.Add(Text(T("ma_outfits_priority_note"), "at-next__conversion-note"));

                    var directMeshes = new List<Renderer>();
                    foreach (var renderer in avatar.GetComponentsInChildren<Renderer>(true))
                    {
                        if (renderer && renderer.transform.parent == avatar.transform)
                            directMeshes.Add(renderer);
                    }
                    directMeshes.Sort((a, b) => a.transform.GetSiblingIndex().CompareTo(b.transform.GetSiblingIndex()));
                    if (directMeshes.Count > 0)
                    {
                        var bodySection = new VisualElement { name = "next-ma-outfits-body-section" };
                        bodySection.AddToClassList("at-next__ma-outfits-body-section");
                        bodySection.Add(Text(T("ma_outfits_body_meshes_title"), "at-next__ma-outfit-section-title"));
                        bodySection.Add(Text(T("ma_outfits_body_meshes_hint"), "at-next__conversion-note"));
                        var bodyRows = new ScrollView(ScrollViewMode.Vertical) { name = "next-ma-outfits-body-rows" };
                        bodyRows.AddToClassList("at-next__ma-outfits-body-rows");
                        int bodyIndex = 0;
                        foreach (var renderer in directMeshes)
                        {
                            var currentRenderer = renderer;
                            string id = AvatarIds.Of(avatar.transform, currentRenderer.transform);
                            bool hidden = session.PageOptimization.excludedObjectIds?.Contains(id) == true;
                            var row = new VisualElement { name = "next-ma-outfit-body-row-" + bodyIndex };
                            row.AddToClassList("at-next__ma-outfit-row");
                            var info = new VisualElement();
                            info.AddToClassList("at-next__ma-outfit-info");
                            var label = Text(currentRenderer.gameObject.name, "at-next__ma-outfit-name");
                            label.tooltip = AvatarIds.Label(avatar.transform, currentRenderer.transform);
                            info.Add(label);
                            row.Add(info);
                            var toggle = new ShikiSwitch { name = "next-ma-outfit-body-switch-" + bodyIndex };
                            toggle.AddToClassList("at-next__conversion-switch");
                            toggle.tooltip = T("ma_outfits_body_meshes_hint");
                            toggle.SetValueWithoutNotify(!hidden);
                            toggle.RegisterValueChangedCallback(evt => EditOptimization(o =>
                            {
                                if (evt.newValue) o.excludedObjectIds.Remove(id);
                                else if (!o.excludedObjectIds.Contains(id)) o.excludedObjectIds.Add(id);
                            }));
                            row.Add(toggle);
                            bodyRows.Add(row);
                            bodyIndex++;
                        }
                        bodySection.Add(bodyRows);
                        host.Add(bodySection);
                    }
                }

                var add = new VisualElement { name = "next-ma-outfits-add" };
                add.AddToClassList("at-next__ma-outfits-add");
                add.Add(Text(T("ma_outfits_add_hint"), "at-next__conversion-note"));
                var field = new ObjectField(T("ma_outfits_add_field"))
                {
                    objectType = typeof(GameObject),
                    allowSceneObjects = false,
                    name = "next-ma-outfit-prefab-field"
                };
                field.AddToClassList("at-next__ma-outfits-field");
                field.RegisterValueChangedCallback(evt =>
                {
                    if (!(evt.newValue is GameObject picked)) return;
                    field.SetValueWithoutNotify(null);
                    AddPrefab(picked);
                });
                add.Add(field);
                addError = Text("", "at-next__ma-outfit-warning");
                addError.name = "next-ma-outfits-add-error";
                addError.style.display = DisplayStyle.None;
                add.Add(addError);
                host.Add(add);
                RegisterDrop(dropTarget, AddPrefab);
            }

            Render();
            return container;
        }

        private static void RegisterDrop(VisualElement target, Action<GameObject> onDrop)
        {
            if (target == null) return;
            target.RegisterCallback<DragUpdatedEvent>(evt =>
            {
                if (!TryDraggedPrefab(out _)) return;
                DragAndDrop.visualMode = DragAndDropVisualMode.Copy;
                target.AddToClassList("at-next__ma-outfits-drop-target");
                evt.StopPropagation();
            });
            target.RegisterCallback<DragPerformEvent>(evt =>
            {
                target.RemoveFromClassList("at-next__ma-outfits-drop-target");
                if (!TryDraggedPrefab(out var prefab)) return;
                DragAndDrop.AcceptDrag();
                onDrop?.Invoke(prefab);
                evt.StopPropagation();
            });
            target.RegisterCallback<DragExitedEvent>(_ =>
                target.RemoveFromClassList("at-next__ma-outfits-drop-target"));
        }

        internal static bool TryDraggedPrefab(out GameObject prefab)
        {
            prefab = null;
            foreach (var item in DragAndDrop.objectReferences)
            {
                if (!(item is GameObject gameObject) || !EditorUtility.IsPersistent(gameObject)) continue;
                if (PrefabUtility.GetPrefabAssetType(gameObject) == PrefabAssetType.NotAPrefab) continue;
                prefab = gameObject;
                return true;
            }
            foreach (var path in DragAndDrop.paths)
            {
                if (string.IsNullOrEmpty(path) || !path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase)) continue;
                var asset = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (!asset) continue;
                prefab = asset;
                return true;
            }
            return false;
        }
    }
}
