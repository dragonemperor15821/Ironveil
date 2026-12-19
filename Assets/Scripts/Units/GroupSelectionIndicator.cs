using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Group indicators (2026-12-03; reworked 2026-12-10 for the live-build fixes).
///
/// GROUP LABELS - ALWAYS VISIBLE: every troop group with a living member shows a two-line label above its formation,
/// selected or not: its name on the first line and its current vehicle count with the vehicle type on the second
/// ("WESPE" / "27 WESPE"; a group of several types reads "MIXED" / "5 TROOPS"). The count is re-read every frame, so it changes
/// as soon as a vehicle joins, is destroyed or is removed. Screen-space text of a fixed pixel size (readable at any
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
        public string name;
        public string count;
        /// <summary>Third line: the group's remaining ammunition ("210", "0"); null for a group without limited ammunition.</summary>
        public string ammunition;
        public Color ammunitionColour;
        /// <summary>Everything drawn, as rich text.</summary>
        public string Drawn => text != null ? text.text : string.Empty;
        /// <summary>Screen rectangle of the drawn text (pixels); read while <see cref="shown"/>.</summary>
        public Rect ScreenRect { get; internal set; }
        public Vector3 anchor;
        public bool shown;
        public Color colour;
        internal Text text;
        internal bool used;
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

    private void LateUpdate() => Rebuild(Camera.main);

    /// <summary>Redraws every label and every selection indicator (LateUpdate; tests call it with their camera).</summary>
    public void Rebuild(Camera cam)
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
        for (int i = 0; i < groups.Count; i++) DrawLabel(groups[i], cam);

        foreach (Entry e in entries)
            if (!e.used && e.outlineObject != null && e.outlineObject.activeSelf) e.outlineObject.SetActive(false);
        foreach (Label l in labels)
            if (!l.used && l.text != null && l.text.gameObject.activeSelf) l.text.gameObject.SetActive(false);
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

    /// <summary>First line: the troop's short name ("WESPE", "GPF"); "MIXED" for a group of several types.
    /// Never the player's name, never a generated callsign.</summary>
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

    private void DrawLabel(TroopGroups.Group group, Camera cam)
    {
        Vector3 centre = Vector3.zero;
        float top = 0f;
        int n = 0;
        string owner = null;
        for (int i = 0; i < group.Members.Count; i++)
        {
            GroundUnit u = group.Members[i];
            if (u == null || !u.IsAlive) continue;
            Vector3 p = u.transform.position;
            centre += p;
            top = Mathf.Max(top, p.y + 0.35f);
            owner ??= u.OwnerId;
            n++;
        }

        if (n == 0) return;
        centre /= n;
        Label l = NextLabel();
        l.group = group;
        l.name = NameOf(group);
        l.count = CountLine(group, out _);
        l.ammunition = null;
        if (UnitAmmunition.TryGetTotal(group.Members, out int rounds))
        {
            l.ammunition = rounds.ToString();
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
            l.text.alignment = TextAnchor.LowerCenter; // bottom edge just above the formation
            l.text.raycastTarget = false;
            l.text.supportRichText = true;
            l.text.horizontalOverflow = HorizontalWrapMode.Overflow;
            l.text.verticalOverflow = VerticalWrapMode.Overflow;
            var shadow = go.AddComponent<Outline>();
            shadow.effectColor = new Color(0f, 0f, 0f, 0.9f);
            shadow.effectDistance = new Vector2(1.2f, -1.2f);
            var rect = (RectTransform)go.transform;
            rect.anchorMin = rect.anchorMax = Vector2.zero; // screen pixels from the bottom-left corner
            rect.pivot = new Vector2(0.5f, 0f);
            rect.sizeDelta = new Vector2(160f, 40f);
        }

        if (l.text.gameObject.activeSelf != l.shown) l.text.gameObject.SetActive(l.shown);
        if (!l.shown) return;
        l.text.color = l.colour;
        l.text.text = l.ammunition == null
            ? $"<b>{l.name}</b>\n{l.count}"
            : $"<b>{l.name}</b>\n{l.count}\n<b><color=#{ColorUtility.ToHtmlStringRGB(l.ammunitionColour)}>{l.ammunition}</color></b>";
        float scale = labelCanvas.scaleFactor > 0f ? labelCanvas.scaleFactor : 1f;
        Vector2 size = new Vector2(l.text.preferredWidth, l.text.preferredHeight) * scale;
        var rectOnScreen = new Rect(sp.x - size.x * 0.5f, sp.y, size.x, size.y);
        if (l.ammunition != null) rectOnScreen.y = ClearOf(rectOnScreen, hpRects);
        l.ScreenRect = rectOnScreen;
        ((RectTransform)l.text.transform).anchoredPosition = new Vector2(sp.x, rectOnScreen.y) / scale;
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
