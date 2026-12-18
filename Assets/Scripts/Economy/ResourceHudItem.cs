using System;
using UnityEngine;
using UnityEngine.UI;

namespace Ironveil.Economy
{
    /// <summary>
    /// One HUD entry: the eight ledger values (Concrete .. Group Limit, in <see cref="ResourceType"/> order) plus the
    /// player's Base Limit. <see cref="ResourceHudEntry"/> numbers match <see cref="ResourceType"/> for the first eight.
    /// </summary>
    public enum ResourceHudEntry
    {
        Concrete = 0,
        Iron = 1,
        Aluminium = 2,
        Fuel = 3,
        Economy = 4,
        Military = 5,
        Gold = 6,
        GroupLimit = 7,
        BaseLimit = 8,
    }

    /// <summary>
    /// One of the nine HUD items. Plain C# view built and owned by <see cref="ResourceHud"/>; it holds no values.
    /// Every value it shows is pushed in by <see cref="ResourceHud"/> (from the live ledger, or from PlayerLimits for
    /// Group Limit and Base Limit).
    ///
    /// Refinement phase 2 (2026-12-02): capacities are no longer shown anywhere (no "/ capacity" text, no storage fill
    /// bar, no FULL badge); each item is just the current amount or limit.
    ///
    ///   [icon] LABEL ................ ×cycles
    ///   VALUE
    ///   CAPTION ................... STATUS      (replenishing resources only: "+30,000 / 5s"  "NEXT 3.2s")
    /// </summary>
    public sealed class ResourceHudItem
    {
        public ResourceHudEntry Entry { get; }

        /// <summary>The ledger resource of this item. Only meaningful when <see cref="IsResource"/> (not for Base Limit).</summary>
        public ResourceType Resource => (ResourceType)Math.Min((int)Entry, ResourceTypeRules.Count - 1);

        public bool IsResource => (int)Entry < ResourceTypeRules.Count;
        public bool IsPrimary { get; }
        public RectTransform Root { get; }

        public Text Label { get; }
        public Text Cycles { get; }
        public Text Value { get; }
        public Text Caption { get; }
        public Text Status { get; }

        private readonly RectTransform icon;
        private readonly RectTransform iconInner;

        // Last pushed values, so unchanged frames rebuild no text meshes.
        private int lastTenths = -1;
        private int lastCycles = -1;

        internal ResourceHudItem(ResourceHudEntry entry, Transform parent, Font font)
        {
            Entry = entry;
            IsPrimary = ResourceHudFormat.IsPrimary(entry);

            Root = NewRect("Item " + entry, parent);

            // Primary: filled icy diamond. Strategic: hollow steel diamond.
            icon = NewRect("Icon", Root);
            icon.localRotation = Quaternion.Euler(0f, 0f, 45f);
            AddImage(icon, IsPrimary ? ResourceHudStyle.Icy : ResourceHudStyle.Steel);
            iconInner = NewRect("Inner", icon);
            iconInner.anchorMin = Vector2.zero; iconInner.anchorMax = Vector2.one;
            AddImage(iconInner, ResourceHudStyle.IconHollow);
            iconInner.gameObject.SetActive(!IsPrimary);

            Label = NewText("Label", Root, font, FontStyle.Bold, TextAnchor.MiddleLeft, ResourceHudStyle.Label, false);
            Label.text = ResourceHudFormat.DisplayName(entry);
            Cycles = NewText("Cycles", Root, font, FontStyle.Bold, TextAnchor.MiddleRight, ResourceHudStyle.Icy, false);
            Value = NewText("Value", Root, font, FontStyle.Bold, TextAnchor.MiddleLeft, ResourceHudStyle.Value, true);
            Caption = NewText("Caption", Root, font, FontStyle.Normal, TextAnchor.MiddleLeft, ResourceHudStyle.Muted, false);
            Status = NewText("Status", Root, font, FontStyle.Bold, TextAnchor.MiddleRight, ResourceHudStyle.Icy, false);
        }

        // ------------------------------------------------------------ content

        /// <summary>No value available (unbound, not configured, or a limit not defined on this map): an em dash.</summary>
        internal void ShowUnavailable()
        {
            SetText(Value, ResourceHudFormat.Unavailable);
            Value.color = ResourceHudStyle.Unavailable;
            SetText(Caption, string.Empty);
            SetText(Status, string.Empty);
            SetCycles(0);
            lastTenths = -1;
        }

        /// <summary>Shows a live amount (balance or limit). Never a capacity.</summary>
        internal void ShowValue(long value)
        {
            Value.color = ResourceHudStyle.Value;
            SetText(Value, ResourceHudFormat.Amount(value));
        }

        /// <summary>Military / Economy: "used / total" (2026-12-03).</summary>
        internal void ShowUsage(long used, long total)
        {
            Value.color = ResourceHudStyle.Value;
            SetText(Value, ResourceHudFormat.UsedOfTotal(used, total));
        }

        /// <summary>Group Limit / Base Limit: "current/maximum" (Fix 7, 2026-12-18).</summary>
        internal void ShowLimit(long current, long maximum)
        {
            Value.color = ResourceHudStyle.Value;
            SetText(Value, ResourceHudFormat.CountOfLimit(current, maximum));
        }

        /// <summary>Resources that do not replenish, and the limits: no caption, no status.</summary>
        internal void ShowNoCaption()
        {
            SetText(Caption, string.Empty);
            SetText(Status, string.Empty);
            SetCycles(0);
            lastTenths = -1;
        }

        /// <summary>Replenishment rate caption, "+30,000 / 5s".</summary>
        internal void ShowReplenishment(long amount, TimeSpan interval)
        {
            SetText(Caption, ResourceHudFormat.Replenishment(amount, interval));
        }

        /// <summary>Countdown to the next scheduled tick and the active cycle count; empty when no cycle runs.</summary>
        internal void ShowCycleState(int activeCycles, bool hasNextTick, TimeSpan untilNextTick)
        {
            SetCycles(activeCycles);
            if (hasNextTick)
            {
                int tenths = ResourceHudFormat.CountdownTenths(untilNextTick);
                if (tenths != lastTenths)
                {
                    lastTenths = tenths;
                    Status.text = ResourceHudFormat.Countdown(tenths);
                }
                Status.color = ResourceHudStyle.Icy;
                return;
            }

            lastTenths = -1;
            SetText(Status, string.Empty); // no "FULL": that would be a capacity comparison
        }

        private void SetCycles(int count)
        {
            if (count == lastCycles) return;
            lastCycles = count;
            Cycles.text = ResourceHudFormat.Cycles(count);
        }

        private static void SetText(Text t, string s)
        {
            if (t.text != s) t.text = s;
        }

        // ------------------------------------------------------------ layout

        /// <summary>Places the item at <paramref name="x"/> (bar units) with the given width and metrics.</summary>
        internal void Layout(float x, float width, ResourceHudMetrics m)
        {
            Place(Root, x, 0f, width, m.Height);
            float inner = width - 2f * m.pad;
            float y = m.topPad;

            // Row 1: icon + label, cycles badge on the right.
            float iconBox = m.icon * 1.41421356f; // rotated square's bounding box
            Place(icon, m.pad + (iconBox - m.icon) * 0.5f, y + (m.labelRow - m.icon) * 0.5f, m.icon, m.icon);
            icon.pivot = new Vector2(0.5f, 0.5f);
            icon.anchoredPosition = new Vector2(m.pad + iconBox * 0.5f, -(y + m.labelRow * 0.5f));
            float iconInset = Mathf.Max(1.5f, m.icon * 0.22f);
            iconInner.offsetMin = new Vector2(iconInset, iconInset);
            iconInner.offsetMax = new Vector2(-iconInset, -iconInset);
            float labelX = m.pad + iconBox + Mathf.Max(3f, 5f * m.fit);
            PlaceText(Label, labelX, y, inner - (labelX - m.pad), m.labelRow, m.labelFont);
            PlaceText(Cycles, m.pad, y, inner, m.labelRow, m.labelFont);
            y += m.labelRow;

            // Row 2: the value.
            PlaceText(Value, m.pad, y, inner, m.valueRow, m.valueFont);
            y += m.valueRow + m.gap;

            // Row 3: caption left, status right.
            PlaceText(Caption, m.pad, y, inner, m.captionRow, m.captionFont);
            PlaceText(Status, m.pad, y, inner, m.captionRow, m.captionFont);
        }

        /// <summary>Widest text in this item relative to the width available to it, for overflow checks (≤ 1 fits).</summary>
        public float WorstFillRatio()
        {
            float inner = Value.rectTransform.rect.width;
            if (inner <= 0f) return 0f;
            float row1 = (Label.rectTransform.anchoredPosition.x - Value.rectTransform.anchoredPosition.x) + Label.preferredWidth + Gap(Cycles) + Cycles.preferredWidth;
            float row2 = Value.preferredWidth;
            float row3 = Caption.preferredWidth + Gap(Status) + Status.preferredWidth;
            return Mathf.Max(row1, Mathf.Max(row2, row3)) / inner;
        }

        private static float Gap(Text t) => string.IsNullOrEmpty(t.text) ? 0f : 6f;

        private static void PlaceText(Text t, float x, float y, float w, float h, int size)
        {
            if (t.fontSize != size) t.fontSize = size;
            Place(t.rectTransform, x, y, w, h);
        }

        /// <summary>Top-left anchored placement in parent units (y grows downwards).</summary>
        internal static void Place(RectTransform r, float x, float y, float w, float h)
        {
            r.anchorMin = r.anchorMax = new Vector2(0f, 1f);
            r.pivot = new Vector2(0f, 1f);
            r.anchoredPosition = new Vector2(Mathf.Round(x), -Mathf.Round(y));
            r.sizeDelta = new Vector2(Mathf.Round(w), Mathf.Round(h));
        }

        // ------------------------------------------------------------ construction helpers

        internal static RectTransform NewRect(string name, Transform parent)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.layer = 5; // UI
            var r = (RectTransform)go.transform;
            r.SetParent(parent, false);
            return r;
        }

        internal static Image AddImage(RectTransform r, Color color)
        {
            Image image = r.gameObject.AddComponent<Image>();
            image.color = color;
            image.raycastTarget = false; // only the bar background blocks the pointer
            return image;
        }

        private static Text NewText(string name, Transform parent, Font font, FontStyle style, TextAnchor anchor, Color color, bool shadow)
        {
            RectTransform r = NewRect(name, parent);
            Text t = r.gameObject.AddComponent<Text>();
            t.font = font;
            t.fontStyle = style;
            t.alignment = anchor;
            t.color = color;
            t.raycastTarget = false;
            t.supportRichText = false;
            t.horizontalOverflow = HorizontalWrapMode.Overflow;
            t.verticalOverflow = VerticalWrapMode.Overflow;
            t.text = string.Empty;
            if (shadow)
            {
                Shadow s = r.gameObject.AddComponent<Shadow>();
                s.effectColor = ResourceHudStyle.TextShadow;
                s.effectDistance = new Vector2(1f, -1f);
            }
            return t;
        }
    }
}
