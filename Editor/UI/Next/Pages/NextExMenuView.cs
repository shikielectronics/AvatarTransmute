using System;
using System.Collections.Generic;
using System.Linq;
using SHIKI.UI;
using UnityEngine;
using UnityEngine.UIElements;
using static AvatarTransmute.NextUi;

namespace AvatarTransmute
{
    /// <summary>
    /// Radial reproduction of the VRChat Expression Menu. The view is a header strip (breadcrumb) above a
    /// square disc. Items sit on a ring starting at 12 o'clock and running clockwise. Navigation state (path into
    /// submenus and the selected item) lives in this view and is mirrored to <see cref="NextExMenuMemory"/>.
    /// </summary>
    internal sealed class NextExMenuView : VisualElement
    {
        internal const float HeaderHeight = 36f;
        internal const float MaxDiameter = 420f;
        internal const float MinDiameter = 220f;
        internal const float DetailMinWidth = 200f;
        internal const float DetailGap = 12f;
        internal const float DetailReserveBelow = 170f;
        internal const float MaxItemSize = 84f;
        internal const float MinItemSize = 28f;
        internal const float ReferenceDiameter = 360f;
        internal const float BaseIconSize = 36f;
        internal const float MinIconSize = 24f;
        internal const float MaxIconSize = 40f;
        internal const int MaxNameLines = 2;
        internal const float ApproxCharWidth = 6.5f;
        internal const float CenterRadiusRatio = 0.22f;
        internal const float RingRadiusRatio = 0.62f;
        internal const float RingRadiusFraction = 0.5f * RingRadiusRatio;
        internal const float CenterRadiusFraction = 0.5f * CenterRadiusRatio;

        private static readonly Color DiscColor = new Color(0.13f, 0.15f, 0.19f, 1f);
        private static readonly Color HoverSectorColor = new Color(0.19f, 0.22f, 0.28f, 1f);
        private static readonly Color SelectedSectorColor = new Color(0.22f, 0.29f, 0.40f, 1f);
        private static readonly Color SelectedStrokeColor = new Color(0.55f, 0.72f, 0.96f, 1f);
        private static readonly Color CenterColor = new Color(0.18f, 0.20f, 0.25f, 1f);
        private static readonly Color SectorStrokeColor = new Color(0.30f, 0.34f, 0.42f, 1f);

        private readonly VrcMenuNode root;
        private readonly int memoryKey;
        private readonly Func<VrcMenuNode, bool?> toggleState;
        private readonly Func<VrcMenuNode, bool> isReachable;
        private readonly Action<VrcMenuNode> activate;
        private readonly List<int> path = new List<int>();
        private readonly List<VisualElement> itemContainers = new List<VisualElement>();
        private readonly List<VrcMenuNode> renderedNodes = new List<VrcMenuNode>();
        private readonly VisualElement disc;
        private readonly UnityEngine.UIElements.Button centerButton;
        private readonly Label breadcrumb;
        private float currentDiameter;
        private int selected = -1;
        private int hovered = -1;
        private bool keyboardFocus;

        /// <param name="root">Tree from VrcToggleCatalog.BuildMenuTree.</param>
        /// <param name="memoryKey">Key that identifies the avatar; memory is only reused for the same key.</param>
        /// <param name="toggleState">Returns ON/OFF for Toggle nodes, null for other kinds.</param>
        /// <param name="isReachable">False when the node's parameter is outside the outfit parameter set.</param>
        /// <param name="activate">Called for every non-SubMenu activation (after selection).</param>
        internal NextExMenuView(VrcMenuNode root, int memoryKey, Func<VrcMenuNode, bool?> toggleState,
            Func<VrcMenuNode, bool> isReachable, Action<VrcMenuNode> activate)
        {
            name = "next-outfits-exmenu";
            AddToClassList("at-next__exmenu");
            focusable = true;
            this.root = root ?? new VrcMenuNode { controlType = "Menu" };
            this.memoryKey = memoryKey;
            this.toggleState = toggleState;
            this.isReachable = isReachable ?? (_ => true);
            this.activate = activate;

            if (NextExMenuMemory.Key == memoryKey)
            {
                path.AddRange(NextExMenuMemory.Path);
                selected = NextExMenuMemory.Selected;
            }

            style.flexDirection = FlexDirection.Column;
            style.alignItems = Align.Center;

            breadcrumb = new Label { name = "next-exmenu-breadcrumb", pickingMode = PickingMode.Ignore };
            breadcrumb.AddToClassList("at-next__exmenu-breadcrumb");
            breadcrumb.style.height = HeaderHeight;
            breadcrumb.style.width = Length.Percent(100f);
            breadcrumb.style.flexShrink = 0f;

            disc = new VisualElement { name = "next-exmenu-disc" };
            disc.AddToClassList("at-next__exmenu-disc");
            disc.style.position = Position.Relative;
            disc.style.flexShrink = 0f;
            disc.style.width = 0f;
            disc.style.height = 0f;

            centerButton = new UnityEngine.UIElements.Button(() => Back()) { name = "next-exmenu-center" };
            centerButton.AddToClassList("at-next__exmenu-center");
            centerButton.style.position = Position.Absolute;
            centerButton.style.display = DisplayStyle.None;
            disc.Add(centerButton);

            Add(breadcrumb);
            Add(disc);

            disc.generateVisualContent += DrawMenu;
            disc.RegisterCallback<GeometryChangedEvent>(_ => LayoutItems());
            disc.RegisterCallback<PointerMoveEvent>(OnDiscPointerMove);
            disc.RegisterCallback<PointerLeaveEvent>(OnDiscPointerLeave);
            disc.RegisterCallback<ClickEvent>(OnDiscClick);
            RegisterCallback<PointerDownEvent>(OnPointerDown);
            RegisterCallback<BlurEvent>(OnBlur);
            RegisterCallback<KeyDownEvent>(OnKeyDown);
            Render();
        }

        // ----- Pure layout (unit tested) ---------------------------------------------------------------

        /// <summary>Sizing result for the menu area. <see cref="DetailBeside"/> is false when the detail
        /// panel goes below the disc.</summary>
        internal readonly struct MenuLayout
        {
            internal readonly float Diameter;
            internal readonly bool DetailBeside;

            internal MenuLayout(float diameter, bool detailBeside)
            {
                Diameter = diameter;
                DetailBeside = detailBeside;
            }
        }

        /// <summary>Disc diameter for the body area (width and height available for header, disc and detail).
        /// Detail goes beside the disc when the width allows it, otherwise below and the disc shrinks to leave
        /// room for the detail panel (using <paramref name="detailHeight"/> when measured).
        /// The result is clamped to [MinDiameter, MaxDiameter].</summary>
        internal static MenuLayout ComputeLayout(float availableWidth, float availableHeight, float detailHeight = float.NaN)
        {
            bool beside = availableWidth >= MinDiameter + DetailGap + DetailMinWidth;
            bool hasHeight = !float.IsNaN(availableHeight) && availableHeight > 0f;
            float room;
            if (beside)
            {
                float maxByWidth = availableWidth - DetailGap - DetailMinWidth;
                room = hasHeight ? Math.Min(maxByWidth, availableHeight - HeaderHeight) : maxByWidth;
            }
            else
            {
                float reserve = !float.IsNaN(detailHeight) && detailHeight > 0f
                    ? detailHeight + DetailGap
                    : DetailReserveBelow;
                room = hasHeight
                    ? Math.Min(availableWidth, availableHeight - HeaderHeight - reserve)
                    : availableWidth;
            }
            return new MenuLayout(Mathf.Clamp(room, MinDiameter, MaxDiameter), beside);
        }

        /// <summary>Disc side length inside a view of the given size (the header strip is excluded).</summary>
        internal static float DiscSide(float width, float height) => Mathf.Min(width, height - HeaderHeight);

        /// <summary>Item size that keeps the content inside its sector: at most 20% of the disc, and no wider than
        /// 90% of the chord between neighbouring items on the ring.</summary>
        internal static float ComputeItemSize(float diameter, int count)
        {
            float ring = diameter * RingRadiusFraction;
            float chord = count > 1 ? 2f * ring * Mathf.Sin(Mathf.PI / count) : diameter;
            return Mathf.Clamp(Mathf.Min(diameter * 0.2f, chord * 0.9f), MinItemSize, MaxItemSize);
        }

        /// <summary>Inscribed box size (width, height) available inside a single sector at <paramref name="diameter"/>
        /// for <paramref name="count"/> sectors. Guaranteed to stay inside the disc and outside the center circle
        /// at any sector angle when centered on the item ring.</summary>
        internal static Vector2 ComputeSectorInscribedSize(float diameter, int count)
        {
            if (float.IsNaN(diameter) || diameter <= 0f) return Vector2.zero;
            float outerRadius = diameter * 0.5f;
            float innerRadius = outerRadius * CenterRadiusRatio;
            float ringRadius = outerRadius * RingRadiusRatio;
            float radialClearance = Mathf.Min(outerRadius - ringRadius, ringRadius - innerRadius);
            float maxSquareSide = radialClearance * Mathf.Sqrt(2f);
            float chord = count > 1 ? 2f * ringRadius * Mathf.Sin(Mathf.PI / count) : maxSquareSide;
            return new Vector2(Mathf.Min(chord * 0.88f, maxSquareSide), maxSquareSide);
        }

        /// <summary>Icon draw size scaled proportionally to <paramref name="diameter"/>, clamped to
        /// [MinIconSize, MaxIconSize], and bounded by the sector's inscribed region.</summary>
        internal static float ComputeIconSize(float diameter, int count)
        {
            if (float.IsNaN(diameter) || diameter <= 0f) return MinIconSize;
            float scaled = BaseIconSize * (diameter / ReferenceDiameter);
            Vector2 inscribed = ComputeSectorInscribedSize(diameter, count);
            float maxInSector = Mathf.Min(inscribed.x * 0.72f, inscribed.y * 0.55f);
            float target = Mathf.Min(scaled, maxInSector);
            return Mathf.Clamp(target, MinIconSize, MaxIconSize);
        }

        /// <summary>Returns the sector index at <paramref name="localPoint"/> inside a square disc of
        /// <paramref name="diameter"/> with <paramref name="count"/> sectors, or -1 inside the center circle
        /// or outside the outer radius.</summary>
        internal static int HitTestSector(Vector2 localPoint, float diameter, int count)
        {
            if (count <= 0 || float.IsNaN(diameter) || diameter <= 0f) return -1;
            float outerRadius = diameter * 0.5f;
            float innerRadius = outerRadius * CenterRadiusRatio;
            float dx = localPoint.x - outerRadius;
            float dy = localPoint.y - outerRadius;
            float distSq = dx * dx + dy * dy;
            if (distSq <= innerRadius * innerRadius || distSq > outerRadius * outerRadius) return -1;

            float degrees = Mathf.Atan2(dy, dx) * Mathf.Rad2Deg + 90f;
            if (degrees < 0f) degrees += 360f;
            if (degrees >= 360f) degrees -= 360f;
            int index = Mathf.FloorToInt(degrees / (360f / count));
            return Mathf.Clamp(index, 0, count - 1);
        }

        /// <summary>Formats an item name into at most <paramref name="maxLines"/> lines without breaking words
        /// mid-word when possible. Appends '…' when the name exceeds the allowed lines.</summary>
        internal static string FormatItemName(string rawName, int maxCharsPerLine, int maxLines = MaxNameLines)
        {
            if (string.IsNullOrEmpty(rawName)) return string.Empty;
            int lineLimit = Math.Max(2, maxCharsPerLine);
            int allowedLines = Math.Max(1, maxLines);
            string trimmed = rawName.Trim();
            if (trimmed.Length <= lineLimit) return trimmed;

            var lines = new List<string>(allowedLines);
            int pos = 0;
            bool truncated = false;

            while (pos < trimmed.Length && lines.Count < allowedLines)
            {
                while (pos < trimmed.Length && char.IsWhiteSpace(trimmed[pos])) pos++;
                if (pos >= trimmed.Length) break;

                int remaining = trimmed.Length - pos;
                bool isLastLine = lines.Count == allowedLines - 1;
                if (remaining <= lineLimit)
                {
                    lines.Add(trimmed.Substring(pos).TrimEnd());
                    pos = trimmed.Length;
                    break;
                }

                if (isLastLine)
                {
                    int cut = FindWordBreak(trimmed, pos, lineLimit - 1);
                    if (cut <= pos) cut = pos + Math.Max(1, lineLimit - 1);
                    lines.Add(trimmed.Substring(pos, cut - pos).TrimEnd() + "…");
                    truncated = true;
                    break;
                }

                int breakPos = FindWordBreak(trimmed, pos, lineLimit);
                if (breakPos > pos)
                {
                    lines.Add(trimmed.Substring(pos, breakPos - pos).TrimEnd());
                    pos = breakPos;
                }
                else
                {
                    lines.Add(trimmed.Substring(pos, lineLimit));
                    pos += lineLimit;
                }
            }

            if (!truncated && pos < trimmed.Length && lines.Count > 0)
            {
                string last = lines[lines.Count - 1];
                if (last.Length >= lineLimit) last = last.Substring(0, Math.Max(1, lineLimit - 1));
                lines[lines.Count - 1] = last.TrimEnd() + "…";
            }

            return string.Join("\n", lines);
        }

        private static int FindWordBreak(string text, int start, int maxLen)
        {
            int end = Math.Min(text.Length, start + maxLen);
            for (int i = end; i > start; i--)
            {
                char prev = text[i - 1];
                if (char.IsWhiteSpace(prev)) return i - 1;
                if (prev == '_' || prev == '-' || prev == '/') return i;
            }
            return -1;
        }

        internal static string IndicatorSymbol(VrcMenuNode node, bool? toggleOn)
        {
            if (node == null) return string.Empty;
            if (toggleOn.HasValue) return toggleOn.Value ? "✓" : "○";
            if (node.IsSubMenu) return ">";
            if (IsPuppet(node.controlType)) return "◎";
            if (node.controlType == "Button") return "•";
            return string.Empty;
        }

        /// <summary>Start angle of sector <paramref name="index"/> in Painter2D degrees (0 = 3 o'clock, clockwise positive).
        /// Sector 0 starts at 12 o'clock (-90).</summary>
        internal static float SectorStartDegrees(int index, int count) =>
            -90f + 360f * index / Math.Max(1, count);

        internal static float SectorCenterDegrees(int index, int count) =>
            SectorStartDegrees(index, count) + 180f / Math.Max(1, count);

        internal static Vector2 PointOnRing(float degrees, float radius)
        {
            float radians = degrees * Mathf.Deg2Rad;
            return new Vector2(Mathf.Cos(radians) * radius, Mathf.Sin(radians) * radius);
        }

        internal static Vector2 ItemOffset(int index, int count, float radius) =>
            PointOnRing(SectorCenterDegrees(index, count), radius);

        internal static bool IsPuppet(string controlType) =>
            controlType == "RadialPuppet" || controlType == "TwoAxisPuppet" || controlType == "FourAxisPuppet";

        internal static int PuppetAxisCount(string controlType) => controlType switch
        {
            "RadialPuppet" => 1,
            "TwoAxisPuppet" => 2,
            "FourAxisPuppet" => 4,
            _ => 0
        };

        /// <summary>VRChat puppet axis ranges: RadialPuppet and FourAxisPuppet are 0..1; TwoAxisPuppet is -1..1.</summary>
        internal static void GetPuppetRange(string controlType, out float minimum, out float maximum)
        {
            minimum = controlType == "TwoAxisPuppet" ? -1f : 0f;
            maximum = 1f;
        }

        internal static float ClampPuppetValue(string controlType, float value)
        {
            GetPuppetRange(controlType, out float minimum, out float maximum);
            if (float.IsNaN(value)) return minimum;
            if (float.IsInfinity(value)) return value > 0f ? maximum : minimum;
            return Mathf.Clamp(value, minimum, maximum);
        }

        internal static string TypeCaption(string controlType) => controlType switch
        {
            "Toggle" => T("outfits_exmenu_type_toggle"),
            "SubMenu" => T("outfits_exmenu_type_submenu"),
            "Button" => T("outfits_exmenu_type_button"),
            "RadialPuppet" => T("outfits_exmenu_type_radial"),
            "TwoAxisPuppet" => T("outfits_exmenu_type_two_axis"),
            "FourAxisPuppet" => T("outfits_exmenu_type_four_axis"),
            "Menu" => T("outfits_exmenu_type_menu"),
            _ => T("outfits_exmenu_type_unknown")
        };

        /// <summary>Walks <paramref name="path"/> from the root. Stops at the first invalid index, SubMenu-less
        /// node, or cycle cut; <paramref name="validCount"/> is the number of path entries that were usable.</summary>
        internal static List<VrcMenuNode> ResolveChain(VrcMenuNode root, IList<int> path, out int validCount)
        {
            var chain = new List<VrcMenuNode> { root };
            var current = root;
            validCount = 0;
            for (int depth = 0; depth < path.Count; depth++)
            {
                int index = path[depth];
                if (index < 0 || index >= current.children.Count) break;
                var next = current.children[index];
                if (!next.IsSubMenu || next.isCycleReference) break;
                chain.Add(next);
                current = next;
                validCount++;
            }
            return chain;
        }

        // ----- Size ------------------------------------------------------------------------------------

        /// <summary>Sets the view to a disc of the given diameter plus the header strip.</summary>
        internal void SetDiameter(float diameter)
        {
            float clamped = float.IsNaN(diameter) || diameter <= 0f ? 0f : diameter;
            currentDiameter = clamped;
            disc.style.width = clamped;
            disc.style.height = clamped;
            style.width = clamped;
            style.height = clamped > 0f ? clamped + HeaderHeight : HeaderHeight;
            LayoutItems();
        }

        // ----- State -----------------------------------------------------------------------------------

        /// <summary>Raised whenever selection, entered submenu, or back navigation changes the active node.</summary>
        internal event Action StateChanged;

        internal IReadOnlyList<int> Path => path;
        internal int Selected => selected;

        internal void Refresh() => Render();

        internal IReadOnlyList<VrcMenuNode> CurrentItems
        {
            get
            {
                var chain = Chain();
                return chain[chain.Count - 1].children;
            }
        }

        internal VrcMenuNode SelectedNode
        {
            get
            {
                var list = CurrentItems;
                return selected >= 0 && selected < list.Count ? list[selected] : null;
            }
        }

        internal IReadOnlyList<string> Breadcrumb
        {
            get
            {
                var chain = ResolveChain(root, path, out _);
                var names = new List<string> { T("outfits_exmenu_root") };
                for (int i = 1; i < chain.Count; i++) names.Add(chain[i].name);
                return names;
            }
        }

        internal int IndexOfCurrent(VrcMenuNode node) => CurrentItems.ToList().IndexOf(node);

        /// <summary>Selects the item. Returns false when the index is out of range.</summary>
        internal bool Select(int index)
        {
            if (index < 0 || index >= CurrentItems.Count) return false;
            if (selected == index) return true;
            selected = index;
            Save();
            Render();
            StateChanged?.Invoke();
            return true;
        }

        /// <summary>Enters a SubMenu item. Returns false for non-submenus and cycle cuts.</summary>
        internal bool Enter(int index)
        {
            var list = CurrentItems;
            if (index < 0 || index >= list.Count) return false;
            var node = list[index];
            if (!node.IsSubMenu || node.isCycleReference) return false;
            path.Add(index);
            selected = node.children.Count > 0 ? 0 : -1;
            Save();
            Render();
            StateChanged?.Invoke();
            return true;
        }

        /// <summary>Leaves the current submenu, re-selecting the submenu item we came from. False at root.</summary>
        internal bool Back()
        {
            Chain();
            if (path.Count == 0) return false;
            selected = path[path.Count - 1];
            path.RemoveAt(path.Count - 1);
            Save();
            Render();
            StateChanged?.Invoke();
            return true;
        }

        /// <summary>Click or Enter. SubMenus are entered; everything else is selected and passed to the callback.</summary>
        internal bool Activate(int index)
        {
            var list = CurrentItems;
            if (index < 0 || index >= list.Count) return false;
            var node = list[index];
            if (node.IsSubMenu && !node.isCycleReference) return Enter(index);
            Select(index);
            activate?.Invoke(node);
            return true;
        }

        private List<VrcMenuNode> Chain()
        {
            var chain = ResolveChain(root, path, out int valid);
            if (valid < path.Count) path.RemoveRange(valid, path.Count - valid);
            return chain;
        }

        private void Save()
        {
            NextExMenuMemory.Key = memoryKey;
            NextExMenuMemory.Path.Clear();
            NextExMenuMemory.Path.AddRange(path);
            NextExMenuMemory.Selected = selected;
        }

        private void MoveSelection(int delta)
        {
            int count = CurrentItems.Count;
            if (count == 0) return;
            int next = selected < 0
                ? (delta > 0 ? 0 : count - 1)
                : (selected + delta + count) % count;
            Select(next);
        }

        private void OnKeyDown(KeyDownEvent evt)
        {
            bool handled = true;
            switch (evt.keyCode)
            {
                case KeyCode.LeftArrow: MoveSelection(-1); break;
                case KeyCode.RightArrow: MoveSelection(1); break;
                case KeyCode.Return:
                case KeyCode.KeypadEnter: Activate(selected < 0 ? 0 : selected); break;
                case KeyCode.Backspace:
                case KeyCode.Escape: Back(); break;
                default: handled = false; break;
            }
            if (handled)
            {
                if (!keyboardFocus)
                {
                    keyboardFocus = true;
                    disc.MarkDirtyRepaint();
                }
                evt.StopPropagation();
            }
        }

        private void OnPointerDown(PointerDownEvent evt)
        {
            if (!keyboardFocus) return;
            keyboardFocus = false;
            disc.MarkDirtyRepaint();
        }

        private void OnBlur(BlurEvent evt)
        {
            if (!keyboardFocus) return;
            keyboardFocus = false;
            disc.MarkDirtyRepaint();
        }

        // ----- Pointer interaction ---------------------------------------------------------------------

        private float CurrentDiscSide()
        {
            var rect = disc.contentRect;
            if (!float.IsNaN(rect.width) && !float.IsNaN(rect.height) && rect.width > 0f && rect.height > 0f)
                return Mathf.Min(rect.width, rect.height);
            return currentDiameter;
        }

        private void OnDiscPointerMove(PointerMoveEvent evt)
        {
            float side = CurrentDiscSide();
            int hit = HitTestSector(new Vector2(evt.localPosition.x, evt.localPosition.y), side, itemContainers.Count);
            if (hit == hovered) return;
            hovered = hit;
            disc.tooltip = hit >= 0 && hit < renderedNodes.Count ? FullDisplayName(renderedNodes[hit]) : string.Empty;
            disc.MarkDirtyRepaint();
        }

        private void OnDiscPointerLeave(PointerLeaveEvent evt)
        {
            if (hovered == -1) return;
            hovered = -1;
            disc.tooltip = string.Empty;
            disc.MarkDirtyRepaint();
        }

        private void OnDiscClick(ClickEvent evt)
        {
            HandleDiscClick(new Vector2(evt.localPosition.x, evt.localPosition.y));
        }

        internal bool HandleDiscClick(Vector2 localPoint)
        {
            float side = CurrentDiscSide();
            int hit = HitTestSector(localPoint, side, itemContainers.Count);
            return hit >= 0 && Activate(hit);
        }

        private static string FullDisplayName(VrcMenuNode node) =>
            node == null || string.IsNullOrEmpty(node.name) ? TypeCaption(node?.controlType) : node.name;

        // ----- Rendering -------------------------------------------------------------------------------

        private void Render()
        {
            foreach (var item in itemContainers) item.RemoveFromHierarchy();
            itemContainers.Clear();
            renderedNodes.Clear();
            hovered = -1;

            var menu = Chain();
            var children = menu[menu.Count - 1].children;
            if (selected >= children.Count) selected = -1;

            for (int i = 0; i < children.Count; i++)
            {
                var node = children[i];
                renderedNodes.Add(node);
                bool? toggleOn = toggleState?.Invoke(node);
                string fullName = FullDisplayName(node);

                var item = new VisualElement
                {
                    name = "next-exmenu-item-" + i,
                    pickingMode = PickingMode.Ignore,
                    tooltip = fullName
                };
                item.AddToClassList("at-next__exmenu-item");
                item.style.position = Position.Absolute;
                item.EnableInClassList("at-next__exmenu-item--selected", selected == i);
                item.EnableInClassList("at-next__exmenu-item--unavailable", !isReachable(node));
                item.EnableInClassList("at-next__exmenu-item--cycle", node.isCycleReference);
                item.EnableInClassList("at-next__exmenu-item--on", toggleOn == true);
                item.EnableInClassList("at-next__exmenu-item--off", toggleOn == false);

                var iconWrap = new VisualElement { pickingMode = PickingMode.Ignore };
                iconWrap.AddToClassList("at-next__exmenu-icon-wrap");
                if (node.icon != null)
                {
                    var image = new UnityEngine.UIElements.Image
                    {
                        image = node.icon,
                        scaleMode = ScaleMode.ScaleToFit,
                        pickingMode = PickingMode.Ignore
                    };
                    image.AddToClassList("at-next__exmenu-icon");
                    iconWrap.Add(image);
                }

                string symbol = IndicatorSymbol(node, toggleOn);
                if (!string.IsNullOrEmpty(symbol))
                {
                    var badge = new Label(symbol)
                    {
                        name = "next-exmenu-badge-" + i,
                        pickingMode = PickingMode.Ignore
                    };
                    badge.AddToClassList("at-next__exmenu-badge");
                    badge.EnableInClassList("at-next__exmenu-badge--on", toggleOn == true);
                    badge.EnableInClassList("at-next__exmenu-badge--off", toggleOn == false);
                    badge.EnableInClassList("at-next__exmenu-badge--submenu", node.IsSubMenu);
                    badge.EnableInClassList("at-next__exmenu-badge--puppet", IsPuppet(node.controlType));
                    badge.EnableInClassList("at-next__exmenu-badge--button", node.controlType == "Button");
                    iconWrap.Add(badge);
                }
                item.Add(iconWrap);

                var nameLabel = new Label(fullName)
                {
                    name = "next-exmenu-name-" + i,
                    pickingMode = PickingMode.Ignore,
                    tooltip = fullName
                };
                nameLabel.AddToClassList("at-next__exmenu-name");
                item.Add(nameLabel);

                disc.Add(item);
                itemContainers.Add(item);
            }

            bool inSubmenu = menu.Count > 1;
            breadcrumb.text = string.Join(" > ", Breadcrumb);
            breadcrumb.EnableInClassList("at-next__exmenu-breadcrumb--root", !inSubmenu);
            // The root centre stays empty; inside a submenu it is the back affordance.
            centerButton.text = inSubmenu ? T("outfits_exmenu_back") : string.Empty;
            centerButton.SetEnabled(inSubmenu);
            centerButton.EnableInClassList("at-next__exmenu-center--root", !inSubmenu);
            centerButton.pickingMode = inSubmenu ? PickingMode.Position : PickingMode.Ignore;
            LayoutItems();
            disc.MarkDirtyRepaint();
        }

        private void LayoutItems()
        {
            float side = CurrentDiscSide();
            if (float.IsNaN(side) || side <= 0f)
            {
                foreach (var item in itemContainers) item.style.display = DisplayStyle.None;
                centerButton.style.display = DisplayStyle.None;
                return;
            }

            var center = new Vector2(side * 0.5f, side * 0.5f);
            float ringRadius = side * RingRadiusFraction;
            int count = itemContainers.Count;
            Vector2 inscribed = ComputeSectorInscribedSize(side, count);
            float boxWidth = inscribed.x;
            float boxHeight = inscribed.y;
            float iconSize = ComputeIconSize(side, count);
            int maxCharsPerLine = Mathf.Max(6, Mathf.FloorToInt(boxWidth / ApproxCharWidth));
            var half = new Vector2(boxWidth * 0.5f, boxHeight * 0.5f);

            for (int i = 0; i < count; i++)
            {
                Vector2 position = center + ItemOffset(i, count, ringRadius) - half;
                var item = itemContainers[i];
                item.style.display = DisplayStyle.Flex;
                item.style.left = position.x;
                item.style.top = position.y;
                item.style.width = boxWidth;
                item.style.height = boxHeight;

                var icon = item.Q<UnityEngine.UIElements.Image>(className: "at-next__exmenu-icon");
                if (icon != null)
                {
                    icon.style.width = iconSize;
                    icon.style.height = iconSize;
                }

                var nameLabel = item.Q<Label>(className: "at-next__exmenu-name");
                if (nameLabel != null && i < renderedNodes.Count)
                {
                    string fullName = FullDisplayName(renderedNodes[i]);
                    nameLabel.text = FormatItemName(fullName, maxCharsPerLine, MaxNameLines);
                    nameLabel.tooltip = fullName;
                    nameLabel.style.maxWidth = boxWidth;
                }
            }

            float centerRadius = side * CenterRadiusFraction;
            centerButton.style.display = DisplayStyle.Flex;
            centerButton.style.left = center.x - centerRadius;
            centerButton.style.top = center.y - centerRadius;
            centerButton.style.width = centerRadius * 2f;
            centerButton.style.height = centerRadius * 2f;
            disc.MarkDirtyRepaint();
        }

        private void DrawMenu(MeshGenerationContext context)
        {
            var rect = disc.contentRect;
            if (rect.width <= 0f || rect.height <= 0f) return;

            var painter = context.painter2D;
            float side = Mathf.Min(rect.width, rect.height);
            if (side <= 0f) return;
            var center = new Vector2(rect.width * 0.5f, rect.height * 0.5f);
            float outer = side * 0.5f;
            float inner = side * CenterRadiusFraction;
            int count = itemContainers.Count;

            painter.fillColor = DiscColor;
            painter.BeginPath();
            painter.Arc(center, outer, 0f, 360f);
            painter.Fill();

            if (count > 0)
            {
                if (hovered >= 0 && hovered < count && hovered != selected)
                    FillSector(painter, center, outer, hovered, count, HoverSectorColor);
                if (selected >= 0 && selected < count)
                    FillSector(painter, center, outer, selected, count, SelectedSectorColor);

                painter.strokeColor = SectorStrokeColor;
                painter.lineWidth = 1.25f;
                painter.BeginPath();
                painter.Arc(center, outer - 0.75f, 0f, 360f);
                painter.Stroke();

                if (count > 1)
                {
                    for (int i = 0; i < count; i++)
                    {
                        float deg = SectorStartDegrees(i, count);
                        painter.BeginPath();
                        painter.MoveTo(center + PointOnRing(deg, inner));
                        painter.LineTo(center + PointOnRing(deg, outer));
                        painter.Stroke();
                    }
                }

                if (selected >= 0 && selected < count)
                    StrokeSectorOutline(painter, center, inner, outer - 1f, selected, count, SelectedStrokeColor);
            }

            painter.fillColor = CenterColor;
            painter.BeginPath();
            painter.Arc(center, inner, 0f, 360f);
            painter.Fill();

            painter.strokeColor = SectorStrokeColor;
            painter.lineWidth = 1.25f;
            painter.BeginPath();
            painter.Arc(center, inner, 0f, 360f);
            painter.Stroke();

            if (keyboardFocus)
            {
                painter.strokeColor = SelectedStrokeColor;
                painter.lineWidth = 2f;
                painter.BeginPath();
                painter.Arc(center, outer - 1f, 0f, 360f);
                painter.Stroke();
            }
        }

        private static void FillSector(Painter2D painter, Vector2 center, float outer, int index, int count, Color color)
        {
            painter.fillColor = color;
            painter.BeginPath();
            if (count <= 1)
            {
                painter.Arc(center, outer, 0f, 360f);
            }
            else
            {
                float startDeg = SectorStartDegrees(index, count);
                float endDeg = SectorStartDegrees(index + 1, count);
                painter.MoveTo(center);
                painter.LineTo(center + PointOnRing(startDeg, outer));
                painter.Arc(center, outer, startDeg, endDeg);
                painter.LineTo(center);
            }
            painter.Fill();
        }

        private static void StrokeSectorOutline(Painter2D painter, Vector2 center, float inner, float outer,
            int index, int count, Color color)
        {
            painter.strokeColor = color;
            painter.lineWidth = 2f;
            if (count <= 1)
            {
                painter.BeginPath();
                painter.Arc(center, outer, 0f, 360f);
                painter.Stroke();
                return;
            }
            float startDeg = SectorStartDegrees(index, count);
            float endDeg = SectorStartDegrees(index + 1, count);
            painter.BeginPath();
            painter.MoveTo(center + PointOnRing(startDeg, inner));
            painter.LineTo(center + PointOnRing(startDeg, outer));
            painter.Arc(center, outer, startDeg, endDeg);
            painter.LineTo(center + PointOnRing(endDeg, inner));
            painter.Stroke();
        }
    }

    /// <summary>Remembers the open submenu and selection for the current avatar across page re-renders (in memory only).</summary>
    internal static class NextExMenuMemory
    {
        internal static int Key = int.MinValue;
        internal static readonly List<int> Path = new List<int>();
        internal static int Selected = -1;

        internal static void Clear()
        {
            Key = int.MinValue;
            Path.Clear();
            Selected = -1;
        }
    }

    /// <summary>Services the detail panel needs from the page. All changes go through the page's override path.</summary>
    internal sealed class NextExMenuDetailContext
    {
        internal VrcMenuNode MenuRoot;
        internal Func<string, VrcToggleOption> Lookup;
        internal IEnumerable<VrcParameterOverride> Overrides;
        internal Func<IEnumerable<VrcParameterOverride>> GetOverrides;
        internal Action<VrcToggleOption, float> Apply;
        internal Action<VrcToggleOption, string, float> ApplyPuppet;
        internal Action<VrcToggleOption> TurnOff;
        internal Action<VrcToggleOption> Reset;
        internal Action<VrcMenuNode> Open;

        internal IEnumerable<VrcParameterOverride> CurrentOverrides => GetOverrides?.Invoke() ?? Overrides;
    }

    internal static class NextExMenuDetail
    {
        /// <summary>Adds every parameter that the detail panel can edit or reset for <paramref name="node"/>.</summary>
        internal static void CollectNodeEditableParameters(
            VrcMenuNode node,
            Func<string, VrcToggleOption> lookup,
            ICollection<string> destination)
        {
            if (node == null || destination == null) return;
            if (node.IsSubMenu || node.controlType == "Button" || node.controlType == "Menu") return;

            if (NextExMenuView.IsPuppet(node.controlType))
            {
                int axisCount = Math.Min(node.subParameterNames.Count, NextExMenuView.PuppetAxisCount(node.controlType));
                for (int i = 0; i < axisCount; i++)
                {
                    string sub = node.subParameterNames[i];
                    if (!string.IsNullOrEmpty(sub) && lookup?.Invoke(sub) != null)
                        destination.Add(sub);
                }
                return;
            }

            if (!string.IsNullOrEmpty(node.parameterName) && lookup?.Invoke(node.parameterName) != null)
                destination.Add(node.parameterName);
        }

        /// <summary>Collects the exact set of parameters editable or resettable from the detail panel across the menu tree.</summary>
        internal static void CollectEditableParameters(
            VrcMenuNode root,
            Func<string, VrcToggleOption> lookup,
            ISet<string> destination)
        {
            if (root == null || destination == null) return;
            CollectNodeEditableParameters(root, lookup, destination);
            if (root.isCycleReference) return;
            foreach (var child in root.children)
                CollectEditableParameters(child, lookup, destination);
        }

        /// <summary>Finds other Toggle nodes in <paramref name="root"/> that share <paramref name="target"/>'s parameter.</summary>
        internal static List<VrcMenuNode> FindSharedTogglePeers(VrcMenuNode root, VrcMenuNode target)
        {
            var peers = new List<VrcMenuNode>();
            if (root == null || target == null || string.IsNullOrEmpty(target.parameterName)) return peers;
            CollectSharedTogglePeers(root, target, peers);
            return peers;
        }

        private static void CollectSharedTogglePeers(VrcMenuNode node, VrcMenuNode target, List<VrcMenuNode> peers)
        {
            if (node == null) return;
            if (!ReferenceEquals(node, target) &&
                node.controlType == "Toggle" &&
                string.Equals(node.parameterName, target.parameterName, StringComparison.Ordinal))
            {
                peers.Add(node);
            }
            if (node.isCycleReference) return;
            foreach (var child in node.children)
                CollectSharedTogglePeers(child, target, peers);
        }

        internal static VisualElement Build(VrcMenuNode node, NextExMenuDetailContext context)
        {
            var panel = new VisualElement { name = "next-outfits-exmenu-detail" };
            panel.AddToClassList("at-next__exmenu-detail");
            if (node == null)
            {
                panel.Add(Note(T("outfits_exmenu_select_hint"), "next-exmenu-select-hint"));
                return panel;
            }

            var title = new Label(string.IsNullOrEmpty(node.name) ? NextExMenuView.TypeCaption(node.controlType) : node.name);
            title.AddToClassList("at-next__exmenu-detail-title");
            panel.Add(title);
            panel.Add(Row(T("outfits_exmenu_detail_control_type"), NextExMenuView.TypeCaption(node.controlType)));

            if (node.IsSubMenu)
            {
                panel.Add(Row(T("outfits_exmenu_detail_children"),
                    F("outfits_exmenu_submenu_count", node.children.Count)));
                if (node.isCycleReference)
                {
                    panel.Add(Note(T("outfits_exmenu_cycle"), "next-exmenu-cycle"));
                    return panel;
                }
                var open = new ShikiButton(T("outfits_exmenu_detail_open"), ShikiButtonVariant.Secondary)
                {
                    name = "next-exmenu-open"
                };
                open.clicked += () => context.Open?.Invoke(node);
                panel.Add(open);
                return panel;
            }

            if (node.controlType == "Button")
            {
                panel.Add(Note(T("outfits_exmenu_button_note"), "next-exmenu-button-note"));
                if (!string.IsNullOrEmpty(node.parameterName) &&
                    NextOutfitsSettings.TryGetOverrideValue(context.CurrentOverrides, node.parameterName, out float savedValue))
                {
                    var option = context.Lookup?.Invoke(node.parameterName);
                    var valueType = option?.valueType ?? VrcToggleValueType.Float;
                    var warning = new Label(F("outfits_exmenu_button_saved_override",
                        NextOutfitsSettings.FormatValue(savedValue, valueType)))
                    {
                        name = "next-exmenu-button-saved-override"
                    };
                    warning.AddToClassList("at-next__exmenu-detail-warning");
                    panel.Add(warning);
                }
                return panel;
            }

            if (NextExMenuView.IsPuppet(node.controlType))
            {
                BuildPuppet(panel, node, context);
                return panel;
            }

            BuildToggleOrParameter(panel, node, context);
            return panel;
        }

        private static void BuildToggleOrParameter(VisualElement panel, VrcMenuNode node, NextExMenuDetailContext context)
        {
            var option = string.IsNullOrEmpty(node.parameterName) ? null : context.Lookup?.Invoke(node.parameterName);
            if (option == null)
            {
                panel.Add(Note(T("outfits_exmenu_unmapped"), "next-exmenu-unmapped"));
                return;
            }

            var currentOverrides = context.CurrentOverrides;
            bool overridden = NextOutfitsSettings.HasOverride(currentOverrides, option.parameterName);
            float current = NextOutfitsSettings.ResolveValue(option, currentOverrides);
            panel.Add(Row(T("outfits_exmenu_detail_parameter"), option.parameterName));
            panel.Add(Row(T("outfits_exmenu_detail_value_type"), NextOutfitsSettings.TypeName(option.valueType)));
            if (node.controlType == "Toggle")
                panel.Add(Row(T("outfits_exmenu_detail_on_value"),
                    NextOutfitsSettings.FormatValue(node.value, option.valueType)));
            panel.Add(Row(T("outfits_exmenu_detail_default"),
                NextOutfitsSettings.FormatValue(option.defaultValue, option.valueType)));
            panel.Add(Row(T("outfits_exmenu_detail_current"),
                NextOutfitsSettings.FormatValue(current, option.valueType)));
            panel.Add(Row(T("outfits_exmenu_detail_override"),
                overridden ? NextOutfitsSettings.FormatValue(current, option.valueType) : T("outfits_exmenu_detail_none")));

            if (node.controlType == "Toggle")
            {
                var sharedPeers = FindSharedTogglePeers(context.MenuRoot, node);
                var zeroPeers = sharedPeers
                    .Where(peer => Mathf.Abs(peer.value) < 1e-4f)
                    .Select(peer => string.IsNullOrEmpty(peer.name) ? peer.parameterName : peer.name)
                    .Where(peerName => !string.IsNullOrEmpty(peerName))
                    .Distinct(StringComparer.Ordinal)
                    .ToList();
                if (zeroPeers.Count > 0)
                {
                    string separator = Localizer.LanguageIndex == 0 || Localizer.LanguageIndex == 2 ||
                        Localizer.LanguageIndex == 3 ? "、" : ", ";
                    panel.Add(Note(F("outfits_exmenu_toggle_off_note_named", string.Join(separator, zeroPeers)),
                        "next-exmenu-toggle-off-note"));
                }
                else if (option.valueType == VrcToggleValueType.Int || sharedPeers.Count > 0)
                {
                    panel.Add(Note(T("outfits_exmenu_toggle_off_note"), "next-exmenu-toggle-off-note"));
                }

                var actions = new VisualElement();
                actions.AddToClassList("at-next__exmenu-detail-actions");
                var turnOff = new ShikiButton(T("outfits_exmenu_detail_turn_off"), ShikiButtonVariant.Secondary)
                {
                    name = "next-exmenu-turn-off-" + option.parameterName
                };
                turnOff.SetEnabled(NextOutfitsSettings.IsToggleOn(node, current) && Mathf.Abs(current) >= 1e-4f);
                turnOff.clicked += () => context.TurnOff?.Invoke(option);
                actions.Add(turnOff);
                actions.Add(ResetButton(option.parameterName, overridden, () => context.Reset?.Invoke(option)));
                panel.Add(actions);
                return;
            }

            panel.Add(ResetButton(option.parameterName, overridden, () => context.Reset?.Invoke(option)));
        }

        private static void BuildPuppet(VisualElement panel, VrcMenuNode node, NextExMenuDetailContext context)
        {
            int added = 0;
            int axisCount = Math.Min(node.subParameterNames.Count, NextExMenuView.PuppetAxisCount(node.controlType));
            NextExMenuView.GetPuppetRange(node.controlType, out float minimum, out float maximum);
            for (int i = 0; i < axisCount; i++)
            {
                string parameter = node.subParameterNames[i];
                var option = string.IsNullOrEmpty(parameter) ? null : context.Lookup?.Invoke(parameter);
                if (option == null) continue;

                string label = i < node.labels.Count && !string.IsNullOrEmpty(node.labels[i])
                    ? node.labels[i]
                    : parameter;
                var currentOverrides = context.CurrentOverrides;
                bool overridden = NextOutfitsSettings.HasOverride(currentOverrides, parameter);
                float rawValue = NextOutfitsSettings.ResolveValue(option, currentOverrides);
                float clampedValue = NextExMenuView.ClampPuppetValue(node.controlType, rawValue);
                bool outOfRange = overridden && (rawValue < minimum - 1e-4f || rawValue > maximum + 1e-4f);

                var key = new Label(label);
                key.AddToClassList("at-next__exmenu-detail-key");
                panel.Add(key);
                var slider = new ShikiSlider(minimum, maximum, 0.01f, clampedValue) { name = "next-exmenu-axis-" + parameter };
                panel.Add(slider);

                Label warning = null;
                if (outOfRange)
                {
                    warning = new Label(F("outfits_exmenu_puppet_range_warning",
                        NextOutfitsSettings.FormatValue(rawValue, option.valueType),
                        NextOutfitsSettings.FormatValue(minimum, VrcToggleValueType.Float),
                        NextOutfitsSettings.FormatValue(maximum, VrcToggleValueType.Float)))
                    {
                        name = "next-exmenu-axis-warning-" + parameter
                    };
                    warning.AddToClassList("at-next__exmenu-detail-warning");
                    panel.Add(warning);
                }

                var capturedOption = option;
                string capturedParameter = parameter;
                string capturedControlType = node.controlType;
                var reset = ResetButton(parameter, overridden, () => context.Reset?.Invoke(capturedOption));
                panel.Add(reset);

                slider.RegisterValueChangedCallback(evt =>
                {
                    float clamped = NextExMenuView.ClampPuppetValue(capturedControlType, evt.newValue);
                    if (Mathf.Abs(clamped - evt.newValue) > 1e-5f)
                        slider.SetValueWithoutNotify(clamped);
                    if (context.ApplyPuppet != null) context.ApplyPuppet(capturedOption, capturedControlType, clamped);
                    else context.Apply?.Invoke(capturedOption, clamped);

                    var updatedOverrides = context.CurrentOverrides;
                    bool nowOverridden = context.GetOverrides != null || context.Overrides != null
                        ? NextOutfitsSettings.HasOverride(updatedOverrides, capturedParameter)
                        : Mathf.Abs(clamped - capturedOption.defaultValue) >= 1e-4f;
                    reset.SetEnabled(nowOverridden);
                    if (warning != null)
                    {
                        float afterRaw = NextOutfitsSettings.ResolveValue(capturedOption, updatedOverrides);
                        bool stillOutOfRange = nowOverridden &&
                            (afterRaw < minimum - 1e-4f || afterRaw > maximum + 1e-4f);
                        warning.style.display = stillOutOfRange ? DisplayStyle.Flex : DisplayStyle.None;
                    }
                });
                added++;
            }

            if (added == 0) panel.Add(Note(T("outfits_exmenu_unmapped"), "next-exmenu-unmapped"));
        }

        private static ShikiButton ResetButton(string parameterName, bool enabled, Action onClick)
        {
            var reset = new ShikiButton(T("outfits_exmenu_detail_reset"), ShikiButtonVariant.Ghost)
            {
                name = "next-exmenu-reset-" + parameterName
            };
            reset.SetEnabled(enabled);
            reset.clicked += onClick;
            return reset;
        }

        private static VisualElement Row(string label, string value)
        {
            var row = new VisualElement();
            row.AddToClassList("at-next__exmenu-detail-row");
            var key = new Label(label);
            key.AddToClassList("at-next__exmenu-detail-key");
            var val = new Label(value);
            val.AddToClassList("at-next__exmenu-detail-value");
            row.Add(key);
            row.Add(val);
            return row;
        }

        private static Label Note(string text, string elementName)
        {
            var note = new Label(text) { name = elementName };
            note.AddToClassList("at-next__conversion-note");
            return note;
        }
    }
}
