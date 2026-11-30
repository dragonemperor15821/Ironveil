using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Stage 8B: the visible "HOME BASE" marking: a world-space UI text turned towards the camera.
/// UI text uses a CanvasRenderer (not a Renderer), so the base's hover/selection bounds, which are built from its
/// mesh renderers, are unaffected. Created at runtime; no prefab or model is changed.
///
/// Size and placement (final visual cleanup):
///   - Geometry is measured in the BASE'S OWN FRAME (bases are generated with random yaw; a world-aligned box around a
///     45-degree-rotated round arena is sqrt(2) too wide), from the VISIBLE mesh renderers only (Flaks included;
///     disabled ones such as the Reserved Footprint marker are ignored).
///   - The text is scaled so its rendered width is <see cref="WidthFraction"/> (35%) of the base's width (the larger
///     horizontal extent in the base's frame).
///   - It stands just BEYOND THE FAR EDGE of the base as seen from the current camera: its bottom-centre pivot sits at
///     the base's furthest extent along the camera's horizontal view direction (each visible part's box in the base
///     frame taken as its inscribed ellipse: exact for the round arena and air structure), plus a small gap, at the
///     height of the base's highest point plus the gap. Every point of the base is then nearer the camera horizontally
///     and lower, so on screen the base lies below the label's bottom edge at any camera pitch: no wall, building or
///     Flak is covered. Size and placement are refreshed every frame from the current geometry and camera.
/// Colour, font, outline and text are unchanged.
/// </summary>
[DisallowMultipleComponent]
[AddComponentMenu("")]
public sealed class HomeBaseLabel : MonoBehaviour
{
    public const string LabelObjectName = "HOME BASE Label";
    private const float CanvasWidth = 600f;
    private const float CanvasHeight = 140f;

    /// <summary>Rendered text width as a fraction of the base's horizontal width.</summary>
    public const float WidthFraction = 0.35f;

    /// <summary>Gap between the base's far edge (and highest point) and the label's bottom edge, as a fraction of the base width.</summary>
    public const float GapFraction = 0.02f;

    [SerializeField] private Text text;
    [SerializeField] private Canvas canvas;

    private struct Part
    {
        public Vector2 centre;      // XZ centre in the base root's frame (root-local units)
        public Vector2 halfExtents; // XZ half size in the base root's frame
    }

    private BaseController owner;
    private Transform root;
    private Bounds baseBounds;
    private Vector2 localMin, localMax;
    private readonly System.Collections.Generic.List<Renderer> rendererBuffer = new System.Collections.Generic.List<Renderer>(64);
    private readonly System.Collections.Generic.List<Part> parts = new System.Collections.Generic.List<Part>(64);

    public Text Text => text;
    public Canvas Canvas => canvas;

    /// <summary>World-aligned bounds of the base's visible meshes (its top gives the label height).</summary>
    public Bounds BaseBounds => baseBounds;

    /// <summary>Width of the base used for the label size: the larger horizontal extent in the base's own frame, in world units.</summary>
    public float BaseWidth
    {
        get
        {
            float scale = root != null ? root.lossyScale.x : 1f;
            Vector2 size = localMax - localMin;
            return Mathf.Max(1f, Mathf.Max(size.x, size.y) * scale);
        }
    }

    /// <summary>World-space width of the rendered text (preferred text width x the uniform world scale).</summary>
    public float RenderedTextWidth => text != null ? text.preferredWidth * transform.lossyScale.x : 0f;

    public static HomeBaseLabel Ensure(BaseController controller)
    {
        HomeBaseLabel label = controller.GetComponentInChildren<HomeBaseLabel>(true);
        if (label != null) return label;

        var go = new GameObject(LabelObjectName, typeof(RectTransform));
        go.transform.SetParent(controller.transform, false);
        go.transform.rotation = Quaternion.identity;

        label = go.AddComponent<HomeBaseLabel>();
        label.owner = controller;
        label.canvas = go.AddComponent<Canvas>();
        label.canvas.renderMode = RenderMode.WorldSpace;
        RectTransform canvasRect = (RectTransform)go.transform;
        canvasRect.sizeDelta = new Vector2(CanvasWidth, CanvasHeight);
        canvasRect.pivot = new Vector2(0.5f, 0f); // bottom centre: the label grows upwards (away from the base on screen)

        var textGo = new GameObject("Text", typeof(RectTransform));
        textGo.transform.SetParent(go.transform, false);
        RectTransform rt = (RectTransform)textGo.transform;
        rt.anchorMin = Vector2.zero; rt.anchorMax = Vector2.one; rt.offsetMin = Vector2.zero; rt.offsetMax = Vector2.zero;
        label.text = textGo.AddComponent<Text>();
        label.text.text = PlayerHomeBase.LabelText;
        label.text.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        label.text.fontSize = 96;
        label.text.fontStyle = FontStyle.Bold;
        label.text.alignment = TextAnchor.LowerCenter;
        label.text.horizontalOverflow = HorizontalWrapMode.Overflow;
        label.text.verticalOverflow = VerticalWrapMode.Overflow;
        label.text.color = new Color(1f, 0.82f, 0.25f, 1f);
        label.text.raycastTarget = false;
        Outline outline = textGo.AddComponent<Outline>();
        outline.effectColor = new Color(0f, 0f, 0f, 0.85f);
        outline.effectDistance = new Vector2(3f, -3f);

        label.MeasureBase();
        label.ApplyScale();
        label.Place(Camera.main);
        return label;
    }

    /// <summary>Re-measures the base's visible geometry, world-aligned and in the base's own frame (the label has no Renderer).</summary>
    public void MeasureBase()
    {
        if (owner == null) owner = GetComponentInParent<BaseController>();
        root = owner != null ? owner.transform : transform.parent;
        baseBounds = new Bounds(root != null ? root.position : transform.position, Vector3.zero);
        localMin = localMax = Vector2.zero;
        parts.Clear();
        if (root == null) return;

        bool any = false;
        root.GetComponentsInChildren(false, rendererBuffer);
        foreach (Renderer r in rendererBuffer)
        {
            if (!(r is MeshRenderer) && !(r is SkinnedMeshRenderer)) continue;
            // Visible geometry only: the foundation's disabled Reserved Footprint marker mesh is much larger than the base.
            if (!r.enabled) continue;

            // The renderer's own box, carried into the base frame.
            Bounds lb = r.localBounds;
            Matrix4x4 toRoot = root.worldToLocalMatrix * r.transform.localToWorldMatrix;
            Vector2 min = new Vector2(float.MaxValue, float.MaxValue), max = new Vector2(float.MinValue, float.MinValue);
            for (int i = 0; i < 8; i++)
            {
                Vector3 corner = new Vector3((i & 1) == 0 ? lb.min.x : lb.max.x, (i & 2) == 0 ? lb.min.y : lb.max.y, (i & 4) == 0 ? lb.min.z : lb.max.z);
                Vector3 q = toRoot.MultiplyPoint3x4(corner);
                min = Vector2.Min(min, new Vector2(q.x, q.z));
                max = Vector2.Max(max, new Vector2(q.x, q.z));
            }

            parts.Add(new Part { centre = (min + max) * 0.5f, halfExtents = (max - min) * 0.5f });
            if (any)
            {
                baseBounds.Encapsulate(r.bounds);
                localMin = Vector2.Min(localMin, min);
                localMax = Vector2.Max(localMax, max);
            }
            else
            {
                baseBounds = r.bounds;
                localMin = min;
                localMax = max;
                any = true;
            }
        }

        rendererBuffer.Clear();
    }

    /// <summary>Uniform world scale so the rendered text is WidthFraction of the base width.</summary>
    private void ApplyScale()
    {
        float preferred = text != null && text.preferredWidth > 1f ? text.preferredWidth : CanvasWidth;
        float worldScale = BaseWidth * WidthFraction / preferred;
        transform.localScale = Vector3.one;
        Vector3 parentScale = transform.parent != null ? transform.parent.lossyScale : Vector3.one;
        transform.localScale = new Vector3(worldScale / Mathf.Max(1e-6f, parentScale.x),
                                           worldScale / Mathf.Max(1e-6f, parentScale.y),
                                           worldScale / Mathf.Max(1e-6f, parentScale.z));
    }

    /// <summary>
    /// The camera's horizontal view direction (forward projected onto the ground; the camera's up for a straight-down
    /// view). +Z when there is no camera.
    /// </summary>
    public static Vector3 HorizontalViewDirection(Camera cam)
    {
        if (cam == null) return Vector3.forward;
        Vector3 f = Vector3.ProjectOnPlane(cam.transform.forward, Vector3.up);
        if (f.sqrMagnitude < 1e-6f) f = Vector3.ProjectOnPlane(cam.transform.up, Vector3.up);
        return f.sqrMagnitude < 1e-6f ? Vector3.forward : f.normalized;
    }

    /// <summary>The label's anchor (bottom centre) for a horizontal view direction: beyond the base's far edge, above its top.</summary>
    public Vector3 AnchorFor(Vector3 viewDirection)
    {
        float gap = GapFraction * BaseWidth;
        if (root == null || parts.Count == 0)
        {
            return new Vector3(baseBounds.center.x, baseBounds.max.y + gap, baseBounds.center.z) + viewDirection * (baseBounds.extents.magnitude + gap);
        }

        // View direction in the base frame (uniform root scale: a direction keeps its meaning).
        Vector3 local = root.InverseTransformDirection(viewDirection);
        Vector2 v = new Vector2(local.x, local.z);
        v = v.sqrMagnitude > 1e-8f ? v.normalized : Vector2.up;

        // Furthest extent of the base along v: each part's box taken as its inscribed ellipse.
        float support = float.MinValue;
        foreach (Part p in parts)
        {
            float ex = v.x * p.halfExtents.x, ez = v.y * p.halfExtents.y;
            support = Mathf.Max(support, Vector2.Dot(p.centre, v) + Mathf.Sqrt(ex * ex + ez * ez));
        }

        Vector3 anchor = root.TransformPoint(new Vector3(v.x * support, 0f, v.y * support)) + viewDirection * gap;
        anchor.y = baseBounds.max.y + gap;
        return anchor;
    }

    /// <summary>Places and orients the label for <paramref name="cam"/> (also used by tests).</summary>
    public void Place(Camera cam)
    {
        transform.position = AnchorFor(HorizontalViewDirection(cam));
        if (cam != null)
        {
            // Face the camera (readable from any RTS angle).
            transform.rotation = Quaternion.LookRotation(transform.position - cam.transform.position, cam.transform.up);
        }
    }

    private void LateUpdate()
    {
        // Re-measured every frame (one base, no allocation): the base's visible geometry changes after the label is
        // created (World Explorer hides the original structure once the modular foundation is set up; upgrades and
        // Flak construction add or swap models), so bounds captured once at designation go stale.
        MeasureBase();
        ApplyScale();
        Place(Camera.main);
    }
}
