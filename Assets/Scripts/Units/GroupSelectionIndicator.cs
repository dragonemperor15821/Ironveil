using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

/// <summary>
/// Group indicators (2026-12-03; reworked 2026-12-10 for the live-build fixes).
///
/// GROUP LABELS - ALWAYS VISIBLE: every troop group and every aircraft group with a living member shows a label above its
/// formation, selected or not (2026-12-21, approved): the owning player's name on the first line (OwnerNames: "PLAYER",
/// "ENEMY", ...), its current vehicle count with the vehicle type on the second ("27 WESPE"; a group of several types reads
/// "5 TROOPS"), and a GROUP HEALTH BAR directly underneath: the summed current health of its living members over their summed
/// maximum health (each member keeps its own health; the bar only adds them up). Everything is re-read every frame, so the
/// label changes as soon as a vehicle joins, is destroyed, is removed, is damaged or is repaired. Rendering cost: the text is
/// rebuilt and measured only when one of its parts changed, and the bar's fill is resized only when it moved by half a
/// pixel or more; a hidden label does no text work at all. Screen-space text of a fixed pixel size (readable at any
/// zoom), placed above the formation's centre and its tallest vehicle; hidden when the group is behind the camera.
/// Colours follow the team: friendly (player) green, hostile red. A group not owned by the player is labelled only
/// where the player's fog of war shows it (FogOfWar.SampleVisibility), so a hidden enemy group is never revealed by its
/// label. (TroopGroups holds the player's groups only today; the owner rule is in place for any later enemy groups.)
///
/// AMMUNITION (Fix 9, 2026-12-19): a group with troops of limited ammunition (artillery, ammunition vehicles) has a third
/// line under the other two: the sum of the rounds its living members hold NOW (UnitAmmunition.TryGetTotal; re-read every
/// frame, nothing stored here), red "0" when empty. Other groups have no such line. The label of such a group moves up
/// just enough to clear any HP percentage (FlakHpIndicators) it would cover.
///
/// LABEL OVERLAP (2026-12-22, approved): labels never pile on top of each other. Every frame the on-screen labels are
/// ranked and placed greedily; a label whose rectangle (text + bar) would overlap a better-ranked one is hidden, and it
/// comes back as soon as there is room again (zooming in, panning, the other group moving). Ranking: selected groups first,
/// then the group under the mouse cursor, then groups in combat, hostile groups, damaged groups, larger groups and groups
/// nearer the middle of the screen; a label already visible keeps a small bonus so equal neighbours do not flicker. Hiding
/// and restoring fade over <see cref="FadeSeconds"/>; a label that enters the screen appears at once as before. Only the
/// label is hidden - never a unit, its selection, its HP percentage or anything it does. No allocation per frame (pooled
/// lists, a cached comparison); the text is still rebuilt only when it changes.
///
/// NEARBY SPOTS (2026-12-22, approved): before a label is hidden it tries a few spots next to its group - half a label up,
/// a full label up, beside it left / right, and up-left / up-right - and takes the first free one (a label that was shown
/// tries its previous spot first, so labels do not jump). The priority order is unchanged and labels are still never forced
/// where there is no room. Then the individual HP percentages (FlakHpIndicators) are cleared of the drawn labels.
///
/// SELECTION INDICATOR - SELECTED GROUPS ONLY: a green area on the ground under each selected group - a translucent
/// green fill bounded by a solid green band - shaped as the convex hull of a padded circle round every member, so it
/// surrounds the formation, follows its position and orientation and changes with its size. It is drawn only while the
/// group is selected and disappears the frame it is deselected. One mesh per selected group (pooled), no collider: it
/// never takes part in picking, movement, targeting or attacks. Ungrouped troops keep their own ring
/// (GroundUnit.SetSelected).
/// Lives next to the UnitSelectionController; rebuilt every LateUpdate.
/// </summary>
[DisallowMultipleComponent]
[AddComponentMenu("")]
[DefaultExecutionOrder(100)] // after FlakHpIndicators' LateUpdate: labels are placed around this frame's HP percentages
public sealed class GroupSelectionIndicator : MonoBehaviour
{
    /// <summary>Width of the outline band (world units).</summary>
    public const float OutlineWidth = 0.12f;
    /// <summary>The outline passes this multiple of a member's footprint radius outside it.</summary>
    public const float Padding = 1.35f;
    /// <summary>Opacity of the green fill inside the band.</summary>
    public const float FillAlpha = 0.22f;
    public static readonly Color SelectionGreen = new Color(0.35f, 1f, 0.35f, 1f);
    public static readonly Color FriendlyLabel = new Color(0.55f, 1f, 0.6f, 1f);
    public static readonly Color HostileLabel = new Color(1f, 0.42f, 0.38f, 1f);
    /// <summary>Ammunition line while rounds are left (white: told apart from the green HP percentages).</summary>
    public static readonly Color AmmunitionLabel = new Color(1f, 1f, 1f, 1f);
    /// <summary>Ammunition line of an empty group ("0").</summary>
    public static readonly Color NoAmmunitionLabel = new Color(1f, 0.2f, 0.16f, 1f);
    private const int CirclePoints = 10;

    /// <summary>One drawn selection indicator (read by tests).</summary>
    public sealed class Entry
    {
        public TroopGroups.Group group;
        /// <summary>The outline's polygon (world, counter-clockwise in XZ), its last point joined to the first.</summary>
        public readonly List<Vector3> outline = new List<Vector3>(32);
        public Vector3 centre;
        /// <summary>The group's label text (also shown by its always-visible label).</summary>
        public string label;
        internal GameObject outlineObject;
        internal Mesh mesh;
        internal MeshRenderer renderer;
        internal bool used;
    }

    /// <summary>One group label (read by tests).</summary>
    public sealed class Label
    {
        public TroopGroups.Group group;
        /// <summary>The aircraft group (group is null then); aircraft groups are labelled like troop groups.</summary>
        public AircraftGroups.Group aircraft;
        /// <summary>The group's troop short name ("WESPE", "P-47"; "MIXED"). Data only: the first drawn line is <see cref="owner"/>.</summary>
        public string name;
        /// <summary>First line: the owning player's display name (OwnerNames).</summary>
        public string owner;
        /// <summary>Owner id of the group's living members.</summary>
        public string ownerId;
        public string count;
        /// <summary>Group health 0..1: summed current health of the living members / their summed maximum health.</summary>
        public float health;
        public float healthCurrent;
        public float healthMax;
        /// <summary>Third line: the group's remaining ammunition ("210", "0"); null for a group without limited ammunition.</summary>
        public string ammunition;
        public Color ammunitionColour;
        /// <summary>Everything drawn, as rich text.</summary>
        public string Drawn => text != null ? text.text : string.Empty;
        /// <summary>Screen rectangle of the drawn text (pixels); read while <see cref="shown"/>.</summary>
        public Rect ScreenRect { get; internal set; }
        public Vector3 anchor;
        /// <summary>On screen and not hidden by fog (before the overlap rule).</summary>
        public bool shown;
        /// <summary>Hidden because it would overlap a higher-priority label (the units are not affected).</summary>
        public bool overlapHidden;
        /// <summary>Drawn now: on screen, not hidden by the overlap rule (it may still be fading in or out).</summary>
        public bool Visible => shown && !overlapHidden;
        /// <summary>Current opacity of the label (fades when the overlap rule hides or restores it).</summary>
        public float Alpha => alpha;
        /// <summary>Rank used by the overlap rule (higher wins).</summary>
        public float Priority { get; internal set; }
        public bool selected, hovered, fighting;
        public Color colour;
        /// <summary>Colour of the health bar's fill now.</summary>
        public Color HealthColour => HealthBarColour(health);
        /// <summary>Drawn width of the health bar's fill in canvas pixels (0..<see cref="HealthBarWidth"/>).</summary>
        public float FillWidth => fill != null ? fill.sizeDelta.x : 0f;
        internal Text text;
        internal CanvasGroup fade;
        internal float alpha;
        internal bool wasShown, wasVisible;
        internal Vector2 screenPoint;
        /// <summary>Shift (pixels) from the label's own spot to the free spot the overlap rule chose (zero = its own spot).</summary>
        public Vector2 Offset => offset;
        internal Vector2 offset, lastOffset;
        internal Rect baseRect;
        internal RectTransform bar, fill;
        internal Image fillImage;
        internal bool used;
        // What the text was last built from (rebuilt only when one changes).
        internal string drawnOwner, drawnCount, drawnAmmunition;
        internal Color drawnAmmunitionColour;
        internal int drawnAlive = -1;
        internal int rounds;
        internal string roundsText;
        internal UnitDefinition drawnKind;
        internal bool drawnMixed;
        internal Vector2 textSize;
        /// <summary>Times the label's text was rebuilt (tests: it is not rebuilt every frame).</summary>
        public int TextBuilds { get; internal set; }
    }

    /// <summary>Overlap rule on (tests may switch it off to look at every label).</summary>
    public static bool DeclutterLabels = true;
    /// <summary>Fade time when the overlap rule hides or restores a label (seconds, unscaled).</summary>
    public const float FadeSeconds = 0.15f;
    /// <summary>Gap kept between two visible labels (pixels).</summary>
    public const float LabelPadding = 2f;
    /// <summary>The group under the cursor: the nearest label anchor within this many pixels, or whose label the cursor is on.</summary>
    public const float HoverRadiusPixels = 48f;
    /// <summary>Tests: a pointer position instead of the mouse (null = the mouse).</summary>
    public static Vector2? PointerOverride;

    /// <summary>Health bar size in canvas pixels, and the gap between it and the text above.</summary>
    public const float HealthBarWidth = 60f, HealthBarHeight = 5f, HealthBarGap = 2f;
    public static readonly Color HealthBarBack = new Color(0f, 0f, 0f, 0.65f);
    public static readonly Color HealthHigh = new Color(0.35f, 0.92f, 0.35f, 1f);
    public static readonly Color HealthMid = new Color(1f, 0.78f, 0.2f, 1f);
    public static readonly Color HealthLow = new Color(1f, 0.26f, 0.2f, 1f);

    /// <summary>Fill colour of a group health bar: green above 60%, amber above 30%, red below. Pure.</summary>
    public static Color HealthBarColour(float fraction) => fraction > 0.6f ? HealthHigh : fraction > 0.3f ? HealthMid : HealthLow;

    /// <summary>Group health 0..1 of <paramref name="members"/>: summed current over summed maximum health of the living ones. Pure.</summary>
    public static float GroupHealth(IReadOnlyList<GroundUnit> members, out float current, out float maximum)
    {
        current = maximum = 0f;
        for (int i = 0; i < members.Count; i++)
        {
            GroundUnit u = members[i];
            if (u == null || !u.IsAlive || u.Health == null) continue;
            current += Mathf.Max(0f, u.Health.CurrentHealth);
            maximum += u.Health.MaxHealth;
        }

        return maximum > 0f ? Mathf.Clamp01(current / maximum) : 0f;
    }

    private UnitSelectionController selection;
    private readonly List<Entry> entries = new List<Entry>(4);
    private readonly List<Label> labels = new List<Label>(16);
    private readonly List<Vector2> points = new List<Vector2>(128);
    private readonly List<Vector2> hull = new List<Vector2>(64);
    private readonly List<Vector3> vertices = new List<Vector3>(128);
    private readonly List<Color> colours = new List<Color>(128);
    private readonly List<Vector2> uvs = new List<Vector2>(128);
    private readonly List<int> triangles = new List<int>(384);
    private readonly List<Rect> hpRects = new List<Rect>(32);
    private FlakHpIndicators hpLabels;
    private readonly List<Label> ranked = new List<Label>(64);
    private readonly List<Rect> placed = new List<Rect>(64);
    private readonly List<Rect> drawnRects = new List<Rect>(64);
    /// <summary>Nearby spots tried before a label is hidden, in label widths (x) and heights (y); the own spot first.</summary>
    private static readonly Vector2[] Spots =
    {
        new Vector2(0f, 0f), new Vector2(0f, 0.5f), new Vector2(-0.55f, 0f), new Vector2(0.55f, 0f),
        new Vector2(-0.55f, 0.5f), new Vector2(0.55f, 0.5f), new Vector2(0f, 1f),
    };

    /// <summary>Screen boxes of the group labels drawn by the last Rebuild (text, count, ammunition and bar).</summary>
    public IReadOnlyList<Rect> DrawnRects => drawnRects;

    /// <summary>The pointer used for hover (the mouse, or <see cref="PointerOverride"/> in tests).</summary>
    public static Vector2 CurrentPointer()
    {
        if (PointerOverride.HasValue) return PointerOverride.Value;
#if ENABLE_INPUT_SYSTEM
        Mouse mouse = Mouse.current;
        if (mouse != null) return mouse.position.ReadValue();
#endif
        return new Vector2(-1e6f, -1e6f);
    }
    private static readonly System.Comparison<Label> ByPriority = (a, b) => b.Priority.CompareTo(a.Priority);
    private Canvas labelCanvas;
    private Font font;

    /// <summary>Selection indicators currently drawn (one per selected group).</summary>
    public IEnumerable<Entry> Visible
    {
        get { foreach (Entry e in entries) if (e.used) yield return e; }
    }

    public int VisibleCount
    {
        get { int n = 0; foreach (Entry e in entries) if (e.used) n++; return n; }
    }

    /// <summary>Group labels currently laid out (every group with a living member; <see cref="Label.shown"/> = on screen).</summary>
    public IEnumerable<Label> Labels
    {
        get { foreach (Label l in labels) if (l.used) yield return l; }
    }

    /// <summary>The HP percentages to keep clear of: the running instance (tests may set their own).</summary>
    public FlakHpIndicators HpLabels { get => hpLabels != null ? hpLabels : FlakHpIndicators.Instance; set => hpLabels = value; }

    /// <summary>The label canvas (null until the first label). Evidence captures re-target it to their render camera.</summary>
    public Canvas LabelCanvas => labelCanvas;

    public void Bind(UnitSelectionController controller)
    {
        selection = controller;
    }

    private void LateUpdate() => Rebuild(Camera.main, Time.unscaledDeltaTime);

    /// <summary>Redraws every label and every selection indicator (tests call it with their camera); fades are completed at once.</summary>
    public void Rebuild(Camera cam) => Rebuild(cam, FadeSeconds);

    /// <summary>As above; <paramref name="deltaSeconds"/> advances the overlap fades.</summary>
    public void Rebuild(Camera cam, float deltaSeconds)
    {
        foreach (Entry e in entries) e.used = false;
        foreach (Label l in labels) l.used = false;
        if (selection == null) selection = GetComponent<UnitSelectionController>();
        if (selection != null)
        {
            IReadOnlyList<TroopGroups.Group> selected = selection.SelectedGroups;
            for (int i = 0; i < selected.Count; i++) DrawSelection(selected[i]);
        }

        CollectHpRects();
        IReadOnlyList<TroopGroups.Group> groups = TroopGroups.Groups;
        for (int i = 0; i < groups.Count; i++)
        {
            TroopGroups.Group g = groups[i];
            UnitDefinition kind = KindOf(g, out int alive, out bool mixed);
            DrawLabel(g, null, g.Members, kind, mixed, alive, cam);
        }

        IReadOnlyList<AircraftGroups.Group> flights = AircraftGroups.Groups;
        for (int i = 0; i < flights.Count; i++)
        {
            AircraftGroups.Group f = flights[i];
            DrawLabel(null, f, f.Members, f.Kind, false, f.AliveCount, cam);
        }

        Declutter(cam);
        float step = FadeSeconds > 0f ? Mathf.Max(0f, deltaSeconds) / FadeSeconds : 1f;
        foreach (Label l in labels) if (l.used) ApplyVisibility(l, step);

        // The drawn labels' boxes: the individual HP percentages keep clear of them (same frame).
        drawnRects.Clear();
        foreach (Label l in labels)
            if (l.used && l.shown && l.text != null && l.text.gameObject.activeSelf) drawnRects.Add(l.ScreenRect);
        FlakHpIndicators hp = HpLabels;
        if (hp != null) hp.ClearOfGroupLabels(drawnRects);

        foreach (Entry e in entries)
            if (!e.used && e.outlineObject != null && e.outlineObject.activeSelf) e.outlineObject.SetActive(false);
        foreach (Label l in labels)
            if (!l.used && l.text != null && l.text.gameObject.activeSelf) { l.text.gameObject.SetActive(false); l.wasShown = l.wasVisible = false; }
    }

    // ------------------------------------------------------------------ label overlap

    private static Vector2 Pointer() => CurrentPointer();

    /// <summary>Ranks the on-screen labels and hides each one that would overlap a better-ranked one.</summary>
    private void Declutter(Camera cam)
    {
        ranked.Clear();
        foreach (Label l in labels)
        {
            if (!l.used) continue;
            l.overlapHidden = false;
            l.baseRect = l.ScreenRect;
            l.offset = Vector2.zero;
            if (l.shown) ranked.Add(l);
        }

        if (!DeclutterLabels || ranked.Count < 2)
        {
            for (int i = 0; i < ranked.Count; i++) ranked[i].lastOffset = Vector2.zero;
            ranked.Clear();
            return;
        }
        Vector2 pointer = Pointer();
        Rect screen = cam != null ? cam.pixelRect : new Rect(0f, 0f, 1920f, 1080f);
        Vector2 middle = screen.center;
        float reach = Mathf.Max(1f, screen.size.magnitude * 0.5f);
        // The ONE group under the cursor: nearest anchor among the labels the cursor is on or within the hover radius of.
        Label hover = null;
        float best = float.MaxValue;
        for (int i = 0; i < ranked.Count; i++)
        {
            Label l = ranked[i];
            l.hovered = false;
            float d = (l.screenPoint - pointer).sqrMagnitude;
            if (d < best && (d <= HoverRadiusPixels * HoverRadiusPixels || l.ScreenRect.Contains(pointer))) { best = d; hover = l; }
        }

        if (hover != null) hover.hovered = true;
        for (int i = 0; i < ranked.Count; i++)
        {
            Label l = ranked[i];
            float p = 0f;
            if (l.selected) p += 100000f;
            if (l.hovered) p += 50000f;
            if (l.fighting) p += 2000f;
            if (l.colour == HostileLabel) p += 1000f;
            p += (1f - l.health) * 1000f;
            p += Mathf.Min(l.drawnAlive, 30) * 10f;
            p += Mathf.Clamp01(1f - (l.screenPoint - middle).magnitude / reach) * 300f;
            if (l.wasVisible) p += 150f; // hysteresis: equal neighbours do not swap every frame
            l.Priority = p;
        }

        ranked.Sort(ByPriority);
        placed.Clear();
        float scale = labelCanvas != null && labelCanvas.scaleFactor > 0f ? labelCanvas.scaleFactor : 1f;
        for (int i = 0; i < ranked.Count; i++)
        {
            Label l = ranked[i];
            Rect b = l.baseRect;
            bool found = false;
            Vector2 chosen = Vector2.zero;
            // A label that was shown tries its previous spot first (no jumping), then the spots in order.
            for (int c = -1; c < Spots.Length && !found; c++)
            {
                Vector2 shift;
                if (c < 0) { if (!l.wasVisible || l.lastOffset == Vector2.zero) continue; shift = l.lastOffset; }
                else shift = new Vector2(Spots[c].x * b.width, Spots[c].y * b.height);
                Rect r = new Rect(b.x + shift.x - LabelPadding, b.y + shift.y - LabelPadding, b.width + 2f * LabelPadding, b.height + 2f * LabelPadding);
                bool free = true;
                for (int k = 0; k < placed.Count; k++) if (r.Overlaps(placed[k])) { free = false; break; }
                if (!free) continue;
                placed.Add(r);
                chosen = shift;
                found = true;
            }

            if (found)
            {
                l.offset = chosen;
                l.lastOffset = chosen;
                l.ScreenRect = new Rect(b.x + chosen.x, b.y + chosen.y, b.width, b.height);
            }
            else
            {
                l.overlapHidden = true;
                l.offset = l.lastOffset; // fades out where it was
                l.ScreenRect = new Rect(b.x + l.lastOffset.x, b.y + l.lastOffset.y, b.width, b.height);
            }

            if (l.offset != Vector2.zero && l.text != null)
            {
                var rt = (RectTransform)l.text.transform;
                rt.anchoredPosition += l.offset / scale;
            }
        }

        ranked.Clear();
        placed.Clear();
    }

    /// <summary>Shows, hides or fades one label (a label entering the screen appears at once; the overlap rule fades).</summary>
    private static void ApplyVisibility(Label l, float step)
    {
        if (l.text == null) return;
        bool visible = l.shown && !l.overlapHidden;
        float target = visible ? 1f : 0f;
        if (!l.shown || !l.wasShown) l.alpha = target; // off screen / just arrived: no fade
        else l.alpha = Mathf.MoveTowards(l.alpha, target, step);
        bool active = l.shown && l.alpha > 0.001f;
        if (l.text.gameObject.activeSelf != active) l.text.gameObject.SetActive(active);
        if (l.fade != null && !Mathf.Approximately(l.fade.alpha, l.alpha)) l.fade.alpha = l.alpha;
        l.wasShown = l.shown;
        l.wasVisible = visible;
    }

    // ------------------------------------------------------------------ labels

    /// <summary>The group's single troop type, or null for a group of several types (only living members count).</summary>
    public static UnitDefinition KindOf(TroopGroups.Group group, out int alive, out bool mixed)
    {
        alive = 0;
        mixed = false;
        UnitDefinition kind = null;
        for (int i = 0; i < group.Members.Count; i++)
        {
            GroundUnit u = group.Members[i];
            if (u == null || !u.IsAlive) continue;
            alive++;
            if (kind == null) kind = u.Definition;
            else if (u.Definition != kind) mixed = true;
        }

        if (kind == null) kind = group.Kind;
        return mixed ? null : kind;
    }

    /// <summary>The troop's short name ("WESPE", "GPF"); "MIXED" for a group of several types (Label.name; the drawn first
    /// line is the owner's name since 2026-12-21).</summary>
    public static string NameOf(TroopGroups.Group group)
    {
        UnitDefinition kind = KindOf(group, out _, out bool mixed);
        return mixed ? "MIXED" : TroopShortNames.Of(kind);
    }

    /// <summary>Second line: the living pieces and the troop's name ("27 WESPE", "9 194 MM GPF"; "5 TROOPS" when mixed).</summary>
    public static string CountLine(TroopGroups.Group group, out int alive)
    {
        UnitDefinition kind = KindOf(group, out alive, out bool mixed);
        string type = !mixed && kind != null && !string.IsNullOrEmpty(kind.displayName) ? kind.displayName.ToUpperInvariant() : "TROOPS";
        return $"{alive} {type}";
    }

    /// <summary>Both label lines ("WESPE\n27 WESPE").</summary>
    public static string LabelText(TroopGroups.Group group) => NameOf(group) + "\n" + CountLine(group, out _);

    private Label DrawLabel(TroopGroups.Group group, AircraftGroups.Group aircraft, IReadOnlyList<GroundUnit> members,
        UnitDefinition kind, bool mixed, int alive, Camera cam)
    {
        Vector3 centre = Vector3.zero;
        float top = 0f, current = 0f, maximum = 0f;
        int n = 0;
        string owner = null;
        bool anySelected = false, fighting = false;
        for (int i = 0; i < members.Count; i++)
        {
            GroundUnit u = members[i];
            if (u == null || !u.IsAlive) continue;
            Vector3 p = u.transform.position;
            centre += p;
            top = Mathf.Max(top, p.y + 0.35f);
            owner ??= u.OwnerId;
            if (u.IsSelected) anySelected = true;
            if (!fighting && u.Turret != null && u.Turret.HasTarget) fighting = true;
            if (u.Health != null)
            {
                current += Mathf.Max(0f, u.Health.CurrentHealth);
                maximum += u.Health.MaxHealth;
            }

            n++;
        }

        if (n == 0) return null;
        centre /= n;
        Label l = NextLabel();
        l.group = group;
        l.aircraft = aircraft;
        l.ownerId = owner;
        l.selected = anySelected;
        l.fighting = fighting;
        l.owner = OwnerNames.Of(owner);
        l.healthCurrent = current;
        l.healthMax = maximum;
        l.health = maximum > 0f ? Mathf.Clamp01(current / maximum) : 0f;
        if (l.drawnAlive != alive || l.drawnKind != kind || l.drawnMixed != mixed || l.count == null)
        {
            // Count line and short name only change with the living count or the type: no string per frame.
            l.drawnAlive = alive;
            l.drawnKind = kind;
            l.drawnMixed = mixed;
            string type = !mixed && kind != null && !string.IsNullOrEmpty(kind.displayName) ? kind.displayName.ToUpperInvariant() : "TROOPS";
            l.count = alive + " " + type;
            l.name = mixed ? "MIXED" : TroopShortNames.Of(kind);
        }

        l.ammunition = null;
        if (UnitAmmunition.TryGetTotal(members, out int rounds))
        {
            if (l.roundsText == null || l.rounds != rounds) { l.rounds = rounds; l.roundsText = rounds.ToString(); } // a new string only when the total changed
            l.ammunition = l.roundsText;
            l.ammunitionColour = rounds > 0 ? AmmunitionLabel : NoAmmunitionLabel;
        }

        l.anchor = new Vector3(centre.x, Mathf.Max(top, centre.y) + 0.45f, centre.z);
        bool friendly = owner == BaseController.PlayerOwnerId;
        l.colour = friendly ? FriendlyLabel : HostileLabel;
        // Fog of war: a group the player does not own is labelled only where the player can see it.
        bool visibleThroughFog = friendly || !FogOfWar.Enabled || FogOfWar.Texture == null || FogOfWar.SampleVisibility(centre) > 0.5f;
        Vector3 sp = cam != null ? cam.WorldToScreenPoint(l.anchor) : new Vector3(0f, 0f, -1f);
        l.shown = visibleThroughFog && sp.z > 0f && (cam == null || cam.pixelRect.Contains(new Vector2(sp.x, sp.y)));
        PlaceText(l, sp);
        return l;
    }

    private Label NextLabel()
    {
        foreach (Label l in labels) if (!l.used) { l.used = true; return l; }
        var n = new Label { used = true };
        labels.Add(n);
        return n;
    }

    private void PlaceText(Label l, Vector3 sp)
    {
        if (labelCanvas == null)
        {
            var root = new GameObject("Group Labels", typeof(RectTransform));
            root.transform.SetParent(transform, false);
            root.layer = 5; // UI
            labelCanvas = root.AddComponent<Canvas>();
            labelCanvas.renderMode = RenderMode.ScreenSpaceOverlay;
            labelCanvas.sortingOrder = 10; // under the HUD (80) and the menus: labels never cover controls
            font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        }

        if (l.text == null)
        {
            var go = new GameObject("Group Label", typeof(RectTransform));
            go.layer = 5;
            go.transform.SetParent(labelCanvas.transform, false);
            l.text = go.AddComponent<Text>();
            l.text.font = font;
            l.text.fontSize = 14;
            l.text.alignment = TextAnchor.LowerCenter; // bottom edge just above the health bar
            l.text.raycastTarget = false;
            l.text.supportRichText = true;
            l.text.horizontalOverflow = HorizontalWrapMode.Overflow;
            l.text.verticalOverflow = VerticalWrapMode.Overflow;
            l.fade = go.AddComponent<CanvasGroup>(); // fades text and bar together (overlap rule)
            l.fade.blocksRaycasts = false;
            l.fade.interactable = false;
            var shadow = go.AddComponent<Outline>();
            shadow.effectColor = new Color(0f, 0f, 0f, 0.9f);
            shadow.effectDistance = new Vector2(1.2f, -1.2f);
            var rect = (RectTransform)go.transform;
            rect.anchorMin = rect.anchorMax = Vector2.zero; // screen pixels from the bottom-left corner
            rect.pivot = new Vector2(0.5f, 0f);
            rect.sizeDelta = new Vector2(160f, 40f);

            // Health bar: a dark back with a fill growing from its left edge, under the text (children of the label).
            var back = new GameObject("Group Health Bar", typeof(RectTransform));
            back.layer = 5;
            l.bar = (RectTransform)back.transform;
            l.bar.SetParent(rect, false);
            l.bar.anchorMin = l.bar.anchorMax = new Vector2(0.5f, 0f);
            l.bar.pivot = new Vector2(0.5f, 1f);
            l.bar.sizeDelta = new Vector2(HealthBarWidth, HealthBarHeight);
            l.bar.anchoredPosition = new Vector2(0f, -HealthBarGap);
            Image backImage = back.AddComponent<Image>();
            backImage.color = HealthBarBack;
            backImage.raycastTarget = false;
            var fillGo = new GameObject("Fill", typeof(RectTransform));
            fillGo.layer = 5;
            l.fill = (RectTransform)fillGo.transform;
            l.fill.SetParent(l.bar, false);
            l.fill.anchorMin = new Vector2(0f, 0f);
            l.fill.anchorMax = new Vector2(0f, 1f);
            l.fill.pivot = new Vector2(0f, 0.5f);
            l.fill.anchoredPosition = Vector2.zero;
            l.fill.sizeDelta = new Vector2(0f, 0f);
            l.fillImage = fillGo.AddComponent<Image>();
            l.fillImage.raycastTarget = false;
        }

        l.screenPoint = new Vector2(sp.x, sp.y);
        if (!l.shown) return; // shown / hidden in ApplyVisibility, after the overlap rule
        l.text.color = l.colour; // Graphic.color only dirties the mesh when the colour really changed
        if (!ReferenceEquals(l.drawnOwner, l.owner) || !ReferenceEquals(l.drawnCount, l.count) || !ReferenceEquals(l.drawnAmmunition, l.ammunition)
            || (l.ammunition != null && l.drawnAmmunitionColour != l.ammunitionColour))
        {
            l.drawnOwner = l.owner;
            l.drawnCount = l.count;
            l.drawnAmmunition = l.ammunition;
            l.drawnAmmunitionColour = l.ammunitionColour;
            l.text.text = l.ammunition == null
                ? $"<b>{l.owner}</b>\n{l.count}"
                : $"<b>{l.owner}</b>\n{l.count}\n<b><color=#{ColorUtility.ToHtmlStringRGB(l.ammunitionColour)}>{l.ammunition}</color></b>";
            l.textSize = new Vector2(l.text.preferredWidth, l.text.preferredHeight); // measured once per change, not per frame
            l.TextBuilds++;
        }

        float width = Mathf.Round(HealthBarWidth * l.health);
        if (Mathf.Abs(l.fill.sizeDelta.x - width) >= 0.5f) l.fill.sizeDelta = new Vector2(width, 0f);
        l.fillImage.color = HealthBarColour(l.health);

        float scale = labelCanvas.scaleFactor > 0f ? labelCanvas.scaleFactor : 1f;
        float under = (HealthBarHeight + HealthBarGap) * scale;
        Vector2 size = l.textSize * scale;
        var rectOnScreen = new Rect(sp.x - Mathf.Max(size.x, HealthBarWidth * scale) * 0.5f, sp.y, Mathf.Max(size.x, HealthBarWidth * scale), size.y + under);
        if (l.ammunition != null) rectOnScreen.y = ClearOf(rectOnScreen, hpRects);
        l.ScreenRect = rectOnScreen;
        ((RectTransform)l.text.transform).anchoredPosition = new Vector2(sp.x, rectOnScreen.y + under) / scale;
    }

    /// <summary>Screen rectangles of the HP percentages drawn now (same overlay pixels as the group labels).</summary>
    private void CollectHpRects()
    {
        hpRects.Clear();
        FlakHpIndicators hp = HpLabels;
        if (hp == null || hp.VisibleCount == 0 || hp.LabelCanvas == null) return;
        float scale = hp.LabelCanvas.scaleFactor > 0f ? hp.LabelCanvas.scaleFactor : 1f;
        foreach (FlakHpIndicators.Entry e in hp.Visible)
        {
            Vector2 p = ((RectTransform)e.text.transform).anchoredPosition * scale;
            float w = e.text.preferredWidth * scale, h = e.text.preferredHeight * scale;
            hpRects.Add(new Rect(p.x - w * 0.5f, p.y, w, h));
        }
    }

    /// <summary>The lowest bottom edge at or above <paramref name="label"/>'s at which it overlaps none of <paramref name="others"/>. Pure.</summary>
    public static float ClearOf(Rect label, List<Rect> others)
    {
        for (int pass = 0; pass <= others.Count; pass++)
        {
            bool moved = false;
            for (int i = 0; i < others.Count; i++)
            {
                if (!label.Overlaps(others[i])) continue;
                label.y = others[i].yMax;
                moved = true;
            }

            if (!moved) break;
        }

        return label.y;
    }

    // ------------------------------------------------------------------ selection indicator

    private void DrawSelection(TroopGroups.Group group)
    {
        points.Clear();
        Vector3 centre = Vector3.zero;
        float y = 0f;
        int alive = 0;
        for (int i = 0; i < group.Members.Count; i++)
        {
            GroundUnit u = group.Members[i];
            if (u == null || !u.IsAlive || !u.IsSelected) continue;
            Vector3 p = u.transform.position;
            float r = (u.Definition != null ? u.Definition.footprintRadius : 0.34f) * Padding;
            for (int k = 0; k < CirclePoints; k++)
            {
                float a = k * Mathf.PI * 2f / CirclePoints;
                points.Add(new Vector2(p.x + Mathf.Cos(a) * r, p.z + Mathf.Sin(a) * r));
            }

            centre += p;
            y += p.y;
            alive++;
        }

        if (alive == 0) return;
        centre /= alive;
        Entry e = Next();
        e.group = group;
        e.centre = centre;
        e.label = LabelText(group);
        ConvexHull(points, hull);
        e.outline.Clear();
        for (int i = 0; i < hull.Count; i++)
        {
            Vector3 w = new Vector3(hull[i].x, centre.y, hull[i].y);
            w.y = GroundNavigation.TrySampleGround(w, out float h, out _) ? h : y / alive;
            e.outline.Add(w + Vector3.up * 0.03f);
        }

        BuildArea(e);
    }

    private Entry Next()
    {
        foreach (Entry e in entries) if (!e.used) { e.used = true; return e; }
        var n = new Entry { used = true };
        entries.Add(n);
        return n;
    }

    private static Material areaMaterial;

    /// <summary>Transparent material with vertex colours (the combat effects' alpha particle material); null without it.</summary>
    private static Material AreaMaterial
    {
        get
        {
            if (areaMaterial == null)
            {
                CombatEffectsSettings s = CombatEffectsSettings.Load();
                if (s != null) areaMaterial = s.smoke;
            }

            return areaMaterial;
        }
    }

    private void BuildArea(Entry e)
    {
        if (e.outlineObject == null)
        {
            e.outlineObject = new GameObject("Group Selection Area");
            e.outlineObject.layer = gameObject.layer;
            e.outlineObject.transform.SetParent(transform, false);
            e.mesh = new Mesh { name = "Group Selection Area" };
            e.mesh.MarkDynamic();
            e.outlineObject.AddComponent<MeshFilter>().sharedMesh = e.mesh;
            e.renderer = e.outlineObject.AddComponent<MeshRenderer>();
            e.renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            e.renderer.receiveShadows = false;
        }

        if (!e.outlineObject.activeSelf) e.outlineObject.SetActive(true);
        e.outlineObject.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
        Material transparent = AreaMaterial;
        Material solid = null;
        if (transparent == null)
            foreach (GroundUnit u in e.group.Members) if (u != null && u.SelectionMaterial != null) { solid = u.SelectionMaterial; break; }
        e.renderer.sharedMaterial = transparent != null ? transparent : solid;
        bool fill = transparent != null; // the opaque fallback material draws the band only

        // A flat band (each hull vertex and a point OutlineWidth inside it) plus, with the transparent material, a
        // translucent fan filling the inside. Vertex colours carry the green; UVs sit at the soft sprite's opaque centre.
        vertices.Clear();
        colours.Clear();
        uvs.Clear();
        triangles.Clear();
        int n = e.outline.Count;
        Vector3 c = e.centre;
        Color band = SelectionGreen, inside = new Color(SelectionGreen.r, SelectionGreen.g, SelectionGreen.b, FillAlpha);
        for (int i = 0; i < n; i++)
        {
            Vector3 o = e.outline[i];
            Vector3 inward = new Vector3(c.x - o.x, 0f, c.z - o.z);
            float len = inward.magnitude;
            Vector3 inner = len > OutlineWidth ? o + inward / len * OutlineWidth : o;
            vertices.Add(inner);
            vertices.Add(o);
            colours.Add(band);
            colours.Add(band);
            int a = i * 2, b = (i + 1) % n * 2;
            triangles.Add(a); triangles.Add(a + 1); triangles.Add(b);
            triangles.Add(a + 1); triangles.Add(b + 1); triangles.Add(b);
        }

        if (fill && n >= 3)
        {
            int centreIndex = vertices.Count;
            float cy = 0f;
            foreach (Vector3 o in e.outline) cy += o.y;
            vertices.Add(new Vector3(c.x, cy / n, c.z));
            colours.Add(inside);
            int ring = vertices.Count;
            for (int i = 0; i < n; i++) { vertices.Add(vertices[i * 2]); colours.Add(inside); }
            for (int i = 0; i < n; i++)
            {
                triangles.Add(centreIndex); triangles.Add(ring + i); triangles.Add(ring + (i + 1) % n);
            }
        }

        for (int i = 0; i < vertices.Count; i++) uvs.Add(new Vector2(0.5f, 0.5f));
        e.mesh.Clear();
        e.mesh.SetVertices(vertices);
        e.mesh.SetColors(colours);
        e.mesh.SetUVs(0, uvs);
        e.mesh.SetTriangles(triangles, 0);
        e.mesh.RecalculateBounds();
    }

    /// <summary>Convex hull of <paramref name="input"/> (Andrew's monotone chain), counter-clockwise. Pure.</summary>
    public static void ConvexHull(List<Vector2> input, List<Vector2> output)
    {
        output.Clear();
        if (input.Count < 3) { output.AddRange(input); return; }
        input.Sort((a, b) => a.x != b.x ? a.x.CompareTo(b.x) : a.y.CompareTo(b.y));
        for (int pass = 0; pass < 2; pass++)
        {
            int start = output.Count;
            for (int k = 0; k < input.Count; k++)
            {
                Vector2 p = pass == 0 ? input[k] : input[input.Count - 1 - k];
                while (output.Count >= start + 2 && Cross(output[output.Count - 2], output[output.Count - 1], p) <= 0f)
                    output.RemoveAt(output.Count - 1);
                output.Add(p);
            }

            output.RemoveAt(output.Count - 1); // the last point starts the other chain
        }
    }

    private static float Cross(Vector2 o, Vector2 a, Vector2 b) => (a.x - o.x) * (b.y - o.y) - (a.y - o.y) * (b.x - o.x);

    private void OnDestroy()
    {
        foreach (Entry e in entries)
        {
            if (e.mesh == null) continue;
            if (Application.isPlaying) Destroy(e.mesh);
            else DestroyImmediate(e.mesh);
        }
    }
}
