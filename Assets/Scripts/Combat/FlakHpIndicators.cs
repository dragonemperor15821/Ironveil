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
        public string Label => text != null ? text.text : string.Empty;
    }

    private readonly List<Entry> entries = new List<Entry>(64);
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

            IReadOnlyList<TroopHpDisplay.Entry> troops = TroopHpDisplay.Entries;
            for (int i = 0; i < troops.Count; i++) TryDraw(troops[i], cam);
        }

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
        Write(e, flak.HealthPercent, spTop);
    }

    private void TryDraw(TroopHpDisplay.Entry troop, Camera cam)
    {
        if (!TroopHpDisplay.MayShow(troop.health)) return;
        Vector3 point = troop.LabelPoint;
        Vector3 sp = cam.WorldToScreenPoint(point);
        if (sp.z <= 0f) return;
        if (sp.x < -40f || sp.x > cam.pixelWidth + 40f || sp.y < -20f || sp.y > cam.pixelHeight + 40f) return;
        if (Mathf.Abs(cam.WorldToScreenPoint(point + cam.transform.up * troop.Size).y - sp.y) < MinTroopPixels) return;

        Entry e = Take();
        e.flak = null;
        e.troop = troop.health;
        Write(e, troop.health.HealthPercent, sp);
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
