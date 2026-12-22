using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Combat Visuals Stage 1 (2026-12-09): the HP PERCENTAGE above every individual Flak ("100%" at full health), read
/// straight from that Flak's own FlakHealth every frame (no separate visual HP: <see cref="FlakHealth.HealthPercent"/>),
/// so a hit shows on the very next frame.
///
/// Shown for a Flak only while ALL of these hold:
///   - it is not destroyed and its HP is specified (a destroyed Flak's indicator disappears at once);
///   - its base is visible to the player: a CONCEALED enemy base (EnemyBaseConcealment.IsConcealed) never shows its
///     Flaks' HP; the player's own bases have no concealment and always show;
///   - it is in front of the camera and on screen, and its model is at least <see cref="MinModelPixels"/> tall on
///     screen. Zoomed far out the Flaks are specks and the labels go away, so 351 bases never flood the screen.
///
/// TROOPS (Fix 5, 2026-12-18): the same labels also show a troop's percentage while its HP changes, in combat and while a
/// Repair Crane heals it (<see cref="TroopHpDisplay"/> lists them: no scan over the army). Hidden in the fog for enemy
/// troops, and when the model is smaller than <see cref="MinTroopPixels"/> on screen.
///
/// SELECTED AND HOVERED UNITS / GROUP LABELS (2026-12-22, approved): every selected unit and the one unit under the cursor
/// show their percentage as well (also at full health), drawn first. After the group labels are placed in the same frame,
/// GroupSelectionIndicator hands their screen boxes to <see cref="ClearOfGroupLabels"/>: a troop percentage that would
/// cover a group name, count or health bar is hidden, except a selected / hovered unit's, which moves beside or under its
/// model instead (hidden only if no place is free). Flak percentages are unchanged. HP values are only read, never changed.
///
/// SELECTED UNITS AT EXTREME ZOOM (2026-12-22, approved): a SELECTED unit keeps its percentage even when its model is
/// smaller than <see cref="MinTroopPixels"/>, but only where it reads clearly. Such labels are placed last, once the group
/// labels of the frame are known (<see cref="ClearOfGroupLabels"/>): directly above the unit, else directly under it (never
/// to the side, where it could be taken for a neighbour's), and only where it overlaps no group label and no other
/// percentage; otherwise it is not shown (the most damaged placed first). Hovered and unselected units keep the size limit.
///
/// One screen-space overlay canvas (sorting order 10: under the HUD and menus, like the group labels), small bold
/// labels pooled and reused; the text string changes only when the percentage does (cached "0%".."100%" strings), so
/// a frame allocates nothing. Bases off screen are rejected with one projection of the base centre before their Flaks
/// are looked at. Created on demand in play mode by the first BaseCombatState (<see cref="EnsureRunning"/>).
/// </summary>
[DisallowMultipleComponent]
[AddComponentMenu("")]
public sealed class FlakHpIndicators : MonoBehaviour
{
    public const string HostName = "Flak HP Indicators";
    /// <summary>Smallest on-screen model height (pixels) at which a Flak shows its percentage.</summary>
    public const float MinModelPixels = 9f;
    /// <summary>Smallest on-screen model size (pixels, its largest extent) at which a troop shows its percentage.</summary>
    public const float MinTroopPixels = 14f;
    /// <summary>Label font size (pixels at canvas scale 1).</summary>
    public const int FontSize = 12;
    /// <summary>Gap between the top of the model and the label, pixels.</summary>
    public const float LabelGapPixels = 7f;
    public const int CanvasSortingOrder = 10;

    private static FlakHpIndicators instance;
    private static readonly string[] percentText = BuildPercentText();

    /// <summary>One drawn indicator (read by tests).</summary>
    public sealed class Entry
    {
        /// <summary>The Flak shown (null for a troop's label).</summary>
        public FlakHealth flak;
        /// <summary>The troop shown (null for a Flak's label).</summary>
        public UnitHealth troop;
        public int percent = -1;
        public Text text;
        public bool used;
        /// <summary>A selected unit or the unit under the cursor (shown even at full health; moved aside instead of hidden).</summary>
        public bool priority;
        internal Vector2 anchor;
        internal float modelPixels;
        /// <summary>A selected unit drawn below <see cref="MinTroopPixels"/> (shown only at its own place, never moved).</summary>
        internal bool small;
        public string Label => text != null ? text.text : string.Empty;
    }

    /// <summary>A unit counts as under the cursor within this many pixels of its body on screen (the nearest one).</summary>
    public const float HoverUnitPixels = 22f;

    private readonly List<Entry> entries = new List<Entry>(64);
    private readonly HashSet<UnitHealth> drawnTroops = new HashSet<UnitHealth>();
    private readonly Vector2[] spots = new Vector2[3];

    /// <summary>Troop percentages hidden by the last <see cref="ClearOfGroupLabels"/> because a group label was there.</summary>
    public int HiddenByGroupLabels { get; private set; }
    private UnitSelectionController selection;
    /// <summary>Whose selected units show their percentage (default: the session's controller; tests set their own).</summary>
    public UnitSelectionController Selection { get => selection != null ? selection : UnitSelectionController.Instance; set => selection = value; }

    /// <summary>The unit treated as under the cursor by the last <see cref="Rebuild"/> (null for none).</summary>
    public UnitHealth Hovered { get; private set; }
    private Canvas canvas;
    private Font font;
    private int usedCount;

    public static FlakHpIndicators Instance => instance;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetForPlaySession() => instance = null;

    /// <summary>Starts the indicator host (play mode only, once).</summary>
    public static void EnsureRunning()
    {
        if (instance != null || !Application.isPlaying) return;
        var go = new GameObject(HostName);
        DontDestroyOnLoad(go);
        instance = go.AddComponent<FlakHpIndicators>();
    }

    /// <summary>Indicators drawn by the last <see cref="Rebuild"/>.</summary>
    public IEnumerable<Entry> Visible
    {
        get { foreach (Entry e in entries) if (e.used) yield return e; }
    }

    public int VisibleCount => usedCount;

    /// <summary>The label canvas (null until the first label). Evidence captures re-target it to their render camera.</summary>
    public Canvas LabelCanvas => canvas;

    /// <summary>The drawn indicator of <paramref name="flak"/>, or null when it is not shown.</summary>
    public Entry Find(FlakHealth flak)
    {
        foreach (Entry e in entries) if (e.used && e.flak == flak) return e;
        return null;
    }

    /// <summary>The drawn indicator of <paramref name="troop"/>, or null when it is not shown.</summary>
    public Entry Find(UnitHealth troop)
    {
        foreach (Entry e in entries) if (e.used && e.troop == troop) return e;
        return null;
    }

    private void Awake()
    {
        if (instance == null && Application.isPlaying) instance = this;
    }

    private void OnDestroy()
    {
        if (instance == this) instance = null;
    }

    private void LateUpdate()
    {
        TroopHpDisplay.Tick(Time.deltaTime);
        Rebuild(Camera.main);
    }

    /// <summary>True when the HP of <paramref name="flak"/> may be shown at all (alive, specified, base visible). Pure of the camera.</summary>
    public static bool MayShow(FlakHealth flak)
    {
        if (flak == null || !flak.IsResolved || flak.IsDestroyed || !flak.isActiveAndEnabled) return false;
        BaseController b = flak.Base;
        if (b == null) return true;
        EnemyBaseConcealment c = b.GetComponent<EnemyBaseConcealment>();
        return c == null || !c.IsConcealed;
    }

    /// <summary>Redraws every indicator for <paramref name="cam"/> (LateUpdate; tests call it with their own camera).</summary>
    public void Rebuild(Camera cam)
    {
        for (int i = 0; i < entries.Count; i++) entries[i].used = false;
        usedCount = 0;
        if (cam != null)
        {
            IReadOnlyList<BaseCombatState> bases = BaseCombatState.All;
            for (int b = 0; b < bases.Count; b++)
            {
                BaseCombatState s = bases[b];
                if (s == null || !s.isActiveAndEnabled && Application.isPlaying) continue;
                if (!BaseMayBeOnScreen(cam, s)) continue;
                IReadOnlyList<FlakHealth> flaks = s.Flaks;
                for (int i = 0; i < flaks.Count; i++) TryDraw(flaks[i], cam);
            }

            // Selected units and the unit under the cursor first (shown at full health too), then the listed ones.
            drawnTroops.Clear();
            UnitSelectionController sel = Selection;
            if (sel != null)
            {
                IReadOnlyList<GroundUnit> selected = sel.Selected;
                for (int i = 0; i < selected.Count; i++)
                    if (selected[i] != null && selected[i].Health != null) TryDraw(selected[i].Health.DisplayEntry, cam, true);
            }

            Hovered = FindHovered(cam);
            if (Hovered != null) TryDraw(Hovered.DisplayEntry, cam, true);
            IReadOnlyList<TroopHpDisplay.Entry> troops = TroopHpDisplay.Entries;
            for (int i = 0; i < troops.Count; i++) TryDraw(troops[i], cam, false);
            // Selected units too small for the size limit: candidates, placed after the group labels (ClearOfGroupLabels).
            smallSelected.Clear();
            if (sel != null)
            {
                IReadOnlyList<GroundUnit> selected = sel.Selected;
                for (int i = 0; i < selected.Count; i++)
                    if (selected[i] != null && selected[i].Health != null) TryDraw(selected[i].Health.DisplayEntry, cam, true, true);
            }
        }
        else { Hovered = null; smallSelected.Clear(); }

        for (int i = 0; i < entries.Count; i++)
        {
            Entry e = entries[i];
            if (e.used) continue;
            e.flak = null;
            e.troop = null;
            if (e.text != null && e.text.gameObject.activeSelf) e.text.gameObject.SetActive(false);
        }
    }

    /// <summary>
    /// Cheap reject: the base (its centre padded by its Flak radius) is wholly behind the camera or well off screen. A base
    /// the camera stands inside or next to (a close-up of one Flak, the centre behind the lens) is never rejected here;
    /// each Flak's own checks decide.
    /// </summary>
    private static bool BaseMayBeOnScreen(Camera cam, BaseCombatState s)
    {
        Vector3 c = s.transform.position;
        Vector3 v = cam.WorldToViewportPoint(c);
        float r = s.FlakRadius + 2f;
        if (v.z <= -r) return false;   // the whole Flak circle is behind the camera
        if (v.z <= r) return true;     // straddles the camera plane: the projection of the centre means nothing here
        // Pad by the base's Flak radius projected at that depth (generous: a quarter screen at least).
        Vector3 edge = cam.WorldToViewportPoint(c + cam.transform.right * r);
        float pad = Mathf.Max(0.25f, Mathf.Abs(edge.x - v.x));
        return v.x > -pad && v.x < 1f + pad && v.y > -pad && v.y < 1f + pad;
    }

    private void TryDraw(FlakHealth flak, Camera cam)
    {
        if (!MayShow(flak)) return;
        Vector3 top = flak.TopPoint;
        Vector3 spTop = cam.WorldToScreenPoint(top);
        if (spTop.z <= 0f) return;
        Vector3 spBottom = cam.WorldToScreenPoint(top - Vector3.up * flak.ModelHeight);
        if (Mathf.Abs(spTop.y - spBottom.y) < MinModelPixels) return;
        if (spTop.x < -40f || spTop.x > cam.pixelWidth + 40f || spTop.y < -20f || spTop.y > cam.pixelHeight + 40f) return;

        Entry e = Take();
        e.flak = flak;
        e.troop = null;
        e.priority = false;
        Write(e, flak.HealthPercent, spTop);
    }

    private void TryDraw(TroopHpDisplay.Entry troop, Camera cam, bool priority, bool smallPass = false)
    {
        if (troop == null || !TroopHpDisplay.MayShow(troop.health) || drawnTroops.Contains(troop.health)) return;
        Vector3 point = troop.LabelPoint;
        Vector3 sp = cam.WorldToScreenPoint(point);
        if (sp.z <= 0f) return;
        if (sp.x < -40f || sp.x > cam.pixelWidth + 40f || sp.y < -20f || sp.y > cam.pixelHeight + 40f) return;
        float modelPixels = Mathf.Abs(cam.WorldToScreenPoint(point + cam.transform.up * troop.Size).y - sp.y);
        bool small = modelPixels < MinTroopPixels;
        if (small != smallPass) return; // too small: only selected units, and only as candidates (below)
        if (small)
        {
            drawnTroops.Add(troop.health);
            smallSelected.Add(new SmallCandidate { health = troop.health, anchor = new Vector2(sp.x, sp.y), modelPixels = modelPixels });
            return;
        }

        drawnTroops.Add(troop.health);
        Entry e = Take();
        e.flak = null;
        e.troop = troop.health;
        e.priority = priority;
        e.anchor = new Vector2(sp.x, sp.y);
        e.modelPixels = modelPixels;
        e.small = false;
        Write(e, troop.health.HealthPercent, sp);
    }

    private struct SmallCandidate { public UnitHealth health; public Vector2 anchor; public float modelPixels; }
    private readonly List<SmallCandidate> smallSelected = new List<SmallCandidate>(32);
    private static readonly System.Comparison<SmallCandidate> MostDamagedFirst = (x, y) =>
        x.health == null || y.health == null ? 0 : x.health.HealthPercent.CompareTo(y.health.HealthPercent);

    /// <summary>
    /// Selected units below the size limit (collected by <see cref="Rebuild"/>): each is shown directly above, else directly
    /// under, its unit where the label overlaps no group label and no percentage shown so far; otherwise not at all. The most
    /// damaged are placed first.
    /// </summary>
    private void PlaceSmallSelected(List<Rect> groupLabels)
    {
        if (smallSelected.Count == 0) return;
        EnsureCanvas();
        float scale = canvas.scaleFactor > 0f ? canvas.scaleFactor : 1f;
        smallSelected.Sort(MostDamagedFirst); // where only some fit, the most damaged units are the ones shown
        for (int i = 0; i < smallSelected.Count; i++)
        {
            SmallCandidate c = smallSelected[i];
            if (c.health == null) continue;
            int percent = c.health.HealthPercent;
            float h = LabelBox(Vector2.zero, percent, scale).height;
            spots[0] = new Vector2(c.anchor.x, c.anchor.y + LabelGapPixels); // as Write places a label above its unit
            spots[1] = new Vector2(c.anchor.x, c.anchor.y - c.modelPixels - h - 2f * scale);
            for (int s = 0; s < 2; s++)
            {
                Rect box = LabelBox(spots[s], percent, scale);
                if (!IsFree(box, groupLabels) || !ClearOfShownPercentages(box, scale)) continue;
                Entry e = TakeFree();
                e.flak = null;
                e.troop = c.health;
                e.priority = true;
                e.small = true;
                e.anchor = c.anchor;
                e.modelPixels = c.modelPixels;
                Write(e, percent, c.anchor);
                ((RectTransform)e.text.transform).anchoredPosition = spots[s] / scale;
                break;
            }
        }

        smallSelected.Clear();
    }

    private bool ClearOfShownPercentages(Rect box, float scale)
    {
        for (int i = 0; i < entries.Count; i++)
        {
            Entry o = entries[i];
            if (!o.used || o.percent < 0 || o.text == null || !o.text.gameObject.activeSelf) continue;
            if (box.Overlaps(LabelBox(((RectTransform)o.text.transform).anchoredPosition * scale, o.percent, scale))) return false;
        }

        return true;
    }

    /// <summary>Any unused label (after ClearOfGroupLabels hid some, the used ones are no longer contiguous).</summary>
    private Entry TakeFree()
    {
        for (int i = 0; i < entries.Count; i++)
        {
            Entry f = entries[i];
            if (f.used) continue;
            if (f.text == null) f.text = CreateLabel();
            f.used = true;
            usedCount++;
            return f;
        }

        Entry e = new Entry { text = CreateLabel(), used = true };
        entries.Add(e);
        usedCount++;
        return e;
    }

    /// <summary>The one unit nearest the cursor within <see cref="HoverUnitPixels"/> of its body on screen (shown units only).</summary>
    private static UnitHealth FindHovered(Camera cam)
    {
        if (!Application.isPlaying && !GroupSelectionIndicator.PointerOverride.HasValue) return null; // edit-mode tests: no stray mouse
        Vector2 pointer = GroupSelectionIndicator.CurrentPointer();
        if (!cam.pixelRect.Contains(pointer)) return null;
        UnitHealth best = null;
        float bestD = HoverUnitPixels * HoverUnitPixels;
        IReadOnlyList<GroundUnit> all = UnitRegistry.All;
        for (int i = 0; i < all.Count; i++)
        {
            GroundUnit u = all[i];
            if (u == null || !u.IsAlive || u.Health == null) continue;
            Vector3 sp = cam.WorldToScreenPoint(u.BodyPoint);
            if (sp.z <= 0f) continue;
            float d = (new Vector2(sp.x, sp.y) - pointer).sqrMagnitude;
            if (d < bestD && TroopHpDisplay.MayShow(u.Health)) { bestD = d; best = u.Health; }
        }

        return best;
    }

    /// <summary>Screen box (pixels) of a troop percentage whose bottom centre is at <paramref name="bottom"/>. Pure.</summary>
    public static Rect LabelBox(Vector2 bottom, int percent, float scale)
    {
        float w = ((percent >= 100 ? 4 : percent >= 10 ? 3 : 2) * 8f + 2f) * scale, h = 15f * scale; // bold 12 px digits + %
        return new Rect(bottom.x - w * 0.5f, bottom.y, w, h);
    }

    /// <summary>
    /// Called by GroupSelectionIndicator after it placed this frame's group labels (<paramref name="groupLabels"/>: screen
    /// boxes of every drawn label). A troop percentage over a group label is hidden; a selected / hovered unit's moves
    /// to the right, left or under its model instead, whichever is free first. Flak percentages are not touched.
    /// </summary>
    public void ClearOfGroupLabels(List<Rect> groupLabels)
    {
        HiddenByGroupLabels = 0;
        if (groupLabels == null || groupLabels.Count == 0 || canvas == null) { PlaceSmallSelected(groupLabels ?? noRects); return; }
        float scale = canvas.scaleFactor > 0f ? canvas.scaleFactor : 1f;
        for (int i = 0; i < entries.Count; i++)
        {
            Entry e = entries[i];
            if (!e.used || e.troop == null) continue;
            Vector2 above = new Vector2(e.anchor.x, e.anchor.y + LabelGapPixels);
            if (IsFree(LabelBox(above, e.percent, scale), groupLabels)) continue;
            bool moved = false;
            if (e.priority && !e.small)
            {
                Rect box = LabelBox(above, e.percent, scale);
                float side = box.width * 0.5f + 10f * scale, mid = e.anchor.y - e.modelPixels * 0.5f - box.height * 0.5f;
                Vector2 right = new Vector2(e.anchor.x + side, mid), left = new Vector2(e.anchor.x - side, mid);
                Vector2 under = new Vector2(e.anchor.x, e.anchor.y - e.modelPixels - box.height - 2f * scale);
                spots[0] = right; spots[1] = left; spots[2] = under;
                foreach (Vector2 c in spots)
                {
                    if (!IsFree(LabelBox(c, e.percent, scale), groupLabels)) continue;
                    ((RectTransform)e.text.transform).anchoredPosition = c / scale;
                    moved = true;
                    break;
                }
            }

            if (moved) continue;
            e.used = false; // hidden: a group label is here (the unit and its HP are untouched)
            usedCount--;
            HiddenByGroupLabels++;
            if (e.text.gameObject.activeSelf) e.text.gameObject.SetActive(false);
        }

        PlaceSmallSelected(groupLabels);
    }

    private static readonly List<Rect> noRects = new List<Rect>(0);

    private static bool IsFree(Rect box, List<Rect> others)
    {
        for (int k = 0; k < others.Count; k++) if (box.Overlaps(others[k])) return false;
        return true;
    }

    private void Write(Entry e, int p, Vector3 screenPoint)
    {
        if (p != e.percent)
        {
            e.percent = p;
            e.text.text = percentText[p];
            e.text.color = ColourFor(p);
        }

        if (!e.text.gameObject.activeSelf) e.text.gameObject.SetActive(true);
        float scale = canvas.scaleFactor > 0f ? canvas.scaleFactor : 1f;
        ((RectTransform)e.text.transform).anchoredPosition = new Vector2(screenPoint.x, screenPoint.y + LabelGapPixels) / scale;
    }

    /// <summary>Label colour: green above 60%, amber above 30%, red at or below. Pure.</summary>
    public static Color ColourFor(int percent)
    {
        if (percent > 60) return new Color(0.55f, 1f, 0.55f, 1f);
        if (percent > 30) return new Color(1f, 0.82f, 0.3f, 1f);
        return new Color(1f, 0.38f, 0.32f, 1f);
    }

    private Entry Take()
    {
        EnsureCanvas();
        // Labels are taken in order after every Rebuild reset, so the first unused one is always at usedCount.
        Entry e = usedCount < entries.Count ? entries[usedCount] : null;
        if (e == null)
        {
            e = new Entry();
            entries.Add(e);
        }

        if (e.text == null) e.text = CreateLabel();
        e.used = true;
        usedCount++;
        return e;
    }

    private void EnsureCanvas()
    {
        if (canvas != null) return;
        var root = new GameObject("Flak HP Labels", typeof(RectTransform));
        root.transform.SetParent(transform, false);
        root.layer = 5; // UI
        canvas = root.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = CanvasSortingOrder;
        font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
    }

    private Text CreateLabel()
    {
        var go = new GameObject("Flak HP", typeof(RectTransform));
        go.layer = 5;
        go.transform.SetParent(canvas.transform, false);
        Text t = go.AddComponent<Text>();
        t.font = font;
        t.fontSize = FontSize;
        t.fontStyle = FontStyle.Bold;
        t.alignment = TextAnchor.LowerCenter;
        t.horizontalOverflow = HorizontalWrapMode.Overflow;
        t.verticalOverflow = VerticalWrapMode.Overflow;
        t.raycastTarget = false;
        var outline = go.AddComponent<Outline>();
        outline.effectColor = new Color(0f, 0f, 0f, 0.9f);
        outline.effectDistance = new Vector2(1f, -1f);
        var rect = (RectTransform)go.transform;
        rect.anchorMin = rect.anchorMax = Vector2.zero; // screen pixels from the bottom-left corner
        rect.pivot = new Vector2(0.5f, 0f);              // grows upwards from just above the model
        rect.sizeDelta = new Vector2(48f, 16f);
        go.SetActive(false);
        return t;
    }

    private static string[] BuildPercentText()
    {
        var s = new string[101];
        for (int i = 0; i <= 100; i++) s[i] = i + "%";
        return s;
    }
}
