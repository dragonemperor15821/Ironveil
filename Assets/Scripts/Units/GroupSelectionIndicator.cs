using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// ONE selection indicator per selected troop GROUP (2026-12-03), replacing a ring per vehicle: a flat outline on the
/// ground round the group's members (the convex hull of a padded circle round every member, so it hugs the formation
/// and follows it as it moves and changes shape) and one label at the group's centre ("GROUP 3" with its strength,
/// e.g. "5 / 5"). Ungrouped troops keep their own ring (GroundUnit.SetSelected). Drawn with the units' selection
/// material. Lives next to the UnitSelectionController; rebuilt every LateUpdate while anything is selected
/// (allocation-light: meshes, renderers and labels are pooled per indicator slot).
/// </summary>
[DisallowMultipleComponent]
[AddComponentMenu("")]
public sealed class GroupSelectionIndicator : MonoBehaviour
{
    /// <summary>Width of the outline band (world units).</summary>
    public const float OutlineWidth = 0.07f;
    /// <summary>The outline passes this multiple of a member's footprint radius outside it.</summary>
    public const float Padding = 1.55f;
    private const int CirclePoints = 10;

    /// <summary>One drawn group indicator (read by tests).</summary>
    public sealed class Entry
    {
        public TroopGroups.Group group;
        /// <summary>The outline's polygon (world, counter-clockwise in XZ), its last point joined to the first.</summary>
        public readonly List<Vector3> outline = new List<Vector3>(32);
        public Vector3 centre;
        public string label;
        internal GameObject outlineObject;
        internal Mesh mesh;
        internal MeshRenderer renderer;
        internal Text text;
        internal bool used;
    }

    private UnitSelectionController selection;
    private readonly List<Entry> entries = new List<Entry>(4);
    private readonly List<Vector2> points = new List<Vector2>(128);
    private readonly List<Vector2> hull = new List<Vector2>(64);
    private readonly List<Vector3> vertices = new List<Vector3>(128);
    private readonly List<int> triangles = new List<int>(256);
    private Canvas labelCanvas;
    private Font font;

    /// <summary>Indicators currently drawn (one per selected group).</summary>
    public IEnumerable<Entry> Visible
    {
        get { foreach (Entry e in entries) if (e.used) yield return e; }
    }

    public int VisibleCount
    {
        get { int n = 0; foreach (Entry e in entries) if (e.used) n++; return n; }
    }

    public void Bind(UnitSelectionController controller)
    {
        selection = controller;
    }

    private void LateUpdate() => Rebuild(Camera.main);

    /// <summary>Redraws every group indicator for the current selection (LateUpdate; tests call it with their camera).</summary>
    public void Rebuild(Camera cam)
    {
        foreach (Entry e in entries) e.used = false;
        if (selection == null) selection = GetComponent<UnitSelectionController>();
        if (selection != null)
        {
            IReadOnlyList<TroopGroups.Group> groups = selection.SelectedGroups;
            for (int i = 0; i < groups.Count; i++) Draw(groups[i], cam);
        }

        foreach (Entry e in entries)
        {
            if (e.used) continue;
            if (e.outlineObject != null && e.outlineObject.activeSelf) e.outlineObject.SetActive(false);
            if (e.text != null && e.text.gameObject.activeSelf) e.text.gameObject.SetActive(false);
        }
    }

    private void Draw(TroopGroups.Group group, Camera cam)
    {
        points.Clear();
        Vector3 centre = Vector3.zero;
        float y = 0f;
        int alive = 0;
        Material material = null;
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
            if (material == null) material = u.SelectionMaterial;
        }

        if (alive == 0) return;
        centre /= alive;
        Entry e = Next();
        e.group = group;
        e.centre = centre;
        e.label = Label(group, alive);
        ConvexHull(points, hull);
        e.outline.Clear();
        for (int i = 0; i < hull.Count; i++)
        {
            Vector3 w = new Vector3(hull[i].x, centre.y, hull[i].y);
            w.y = GroundNavigation.TrySampleGround(w, out float h, out _) ? h : y / alive;
            e.outline.Add(w + Vector3.up * 0.03f);
        }

        BuildBand(e, material);
        PlaceLabel(e, cam);
    }

    /// <summary>"GROUP 3\n5 / 5": the group's number and its strength against its size.</summary>
    public static string Label(TroopGroups.Group group, int alive) => $"GROUP {group.Number}\n{alive} / {group.Size}";

    private Entry Next()
    {
        foreach (Entry e in entries) if (!e.used) { e.used = true; return e; }
        var n = new Entry { used = true };
        entries.Add(n);
        return n;
    }

    private void BuildBand(Entry e, Material material)
    {
        if (e.outlineObject == null)
        {
            e.outlineObject = new GameObject("Group Selection Outline");
            e.outlineObject.layer = gameObject.layer;
            e.outlineObject.transform.SetParent(transform, false);
            e.mesh = new Mesh { name = "Group Selection Outline" };
            e.mesh.MarkDynamic();
            e.outlineObject.AddComponent<MeshFilter>().sharedMesh = e.mesh;
            e.renderer = e.outlineObject.AddComponent<MeshRenderer>();
            e.renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            e.renderer.receiveShadows = false;
        }

        if (!e.outlineObject.activeSelf) e.outlineObject.SetActive(true);
        e.outlineObject.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
        if (material != null) e.renderer.sharedMaterial = material;

        // A flat band: each hull vertex and a point OutlineWidth inside it (toward the centre).
        vertices.Clear();
        triangles.Clear();
        int n = e.outline.Count;
        Vector3 c = e.centre;
        for (int i = 0; i < n; i++)
        {
            Vector3 o = e.outline[i];
            Vector3 inward = new Vector3(c.x - o.x, 0f, c.z - o.z);
            float len = inward.magnitude;
            Vector3 inner = len > OutlineWidth ? o + inward / len * OutlineWidth : o;
            vertices.Add(inner);
            vertices.Add(o);
            int a = i * 2, b = (i + 1) % n * 2;
            triangles.Add(a); triangles.Add(a + 1); triangles.Add(b);
            triangles.Add(a + 1); triangles.Add(b + 1); triangles.Add(b);
        }

        e.mesh.Clear();
        e.mesh.SetVertices(vertices);
        e.mesh.SetTriangles(triangles, 0);
        e.mesh.RecalculateBounds();
    }

    private void PlaceLabel(Entry e, Camera cam)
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

        if (e.text == null)
        {
            var go = new GameObject("Group Label", typeof(RectTransform));
            go.layer = 5;
            go.transform.SetParent(labelCanvas.transform, false);
            e.text = go.AddComponent<Text>();
            e.text.font = font;
            e.text.fontSize = 13;
            e.text.fontStyle = FontStyle.Bold;
            e.text.alignment = TextAnchor.MiddleCenter;
            e.text.color = new Color(0.55f, 1f, 0.6f, 1f);
            e.text.raycastTarget = false;
            var shadow = go.AddComponent<Outline>();
            shadow.effectColor = new Color(0f, 0f, 0f, 0.85f);
            var rect = (RectTransform)go.transform;
            rect.anchorMin = rect.anchorMax = Vector2.zero; // screen pixels from the bottom-left corner
            rect.sizeDelta = new Vector2(120f, 36f);
        }

        e.text.text = e.label;
        Vector3 sp = cam != null ? cam.WorldToScreenPoint(e.centre + Vector3.up * 0.4f) : new Vector3(0f, 0f, -1f);
        bool show = sp.z > 0f;
        if (e.text.gameObject.activeSelf != show) e.text.gameObject.SetActive(show);
        if (!show) return;
        float scale = labelCanvas.scaleFactor > 0f ? labelCanvas.scaleFactor : 1f;
        ((RectTransform)e.text.transform).anchoredPosition = new Vector2(sp.x, sp.y) / scale;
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
