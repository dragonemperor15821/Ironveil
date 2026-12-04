using System;
using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

/// <summary>
/// Optional: a repairable unit that can carry the healing indicator (UnitHealth implements it); units without it are
/// still repaired, just without the visual.
/// </summary>
public interface IRepairIndicatorAnchor
{
    /// <summary>Transform the indicator follows (the unit's root). Null hides the indicator.</summary>
    Transform IndicatorAnchor { get; }
}

/// <summary>
/// Refinement phase 2 (2026-12-02): the green + shown above units while a Repair Crane is healing them. Real units
/// (UnitHealth) carry it since the automatic repair entry (Task 2 fix, 2026-12-03).
///
/// Driven only by RepairCraneService sessions: SessionStarted shows it, SessionEnded (completed, left the zone, became
/// ineligible, base captured / destroyed, cancelled) hides it in the same call. A unit outside every zone or not eligible
/// never gets a session, so it never shows the indicator. Runtime objects only; cleared every Play session.
/// </summary>
public static class RepairHealingIndicators
{
    public const string IndicatorName = "Healing Indicator";
    public static readonly Color IndicatorColor = new Color(0.16f, 1f, 0.26f, 1f); // final pass: more saturated green
    /// <summary>Dark outline drawn behind the glyph so the + reads against snow, water and bright ground.</summary>
    public static readonly Color OutlineColor = new Color(0.01f, 0.09f, 0.03f, 0.9f);

    private static readonly Dictionary<IRepairableUnit, RepairHealingIndicator> Shown = new Dictionary<IRepairableUnit, RepairHealingIndicator>();
    private static bool attached;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetForPlaySession()
    {
        Shown.Clear();
        attached = false; // RepairCraneService clears its events at the same time
    }

    /// <summary>Number of indicators currently shown.</summary>
    public static int Count
    {
        get
        {
            Prune();
            return Shown.Count;
        }
    }

    /// <summary>True while <paramref name="unit"/> shows the green +.</summary>
    public static bool IsShown(IRepairableUnit unit) => unit != null && Shown.TryGetValue(unit, out RepairHealingIndicator i) && i != null && i.gameObject.activeInHierarchy;

    /// <summary>The indicator object of <paramref name="unit"/>, or null.</summary>
    public static RepairHealingIndicator Get(IRepairableUnit unit) => unit != null && Shown.TryGetValue(unit, out RepairHealingIndicator i) && i != null ? i : null;

    /// <summary>Subscribes to RepairCraneService (idempotent).</summary>
    public static void EnsureAttached()
    {
        if (attached) return;
        attached = true;
        RepairCraneService.SessionStarted += OnStarted;
        RepairCraneService.SessionEnded += OnEnded;
    }

    /// <summary>Tests / teardown: hides everything and unsubscribes.</summary>
    public static void Detach()
    {
        foreach (RepairHealingIndicator i in Shown.Values) if (i != null) Destroy(i.gameObject);
        Shown.Clear();
        if (!attached) return;
        attached = false;
        RepairCraneService.SessionStarted -= OnStarted;
        RepairCraneService.SessionEnded -= OnEnded;
    }

    private static void OnStarted(IRepairableUnit unit, BaseController controller) => Show(unit);

    private static void OnEnded(IRepairableUnit unit, BaseController controller, RepairEligibility eligibility, RepairCraneService.EndReason reason) => Hide(unit);

    private static void Show(IRepairableUnit unit)
    {
        if (unit == null || IsShown(unit)) return;
        Transform anchor = unit is IRepairIndicatorAnchor a ? a.IndicatorAnchor : null;
        if (anchor == null) return;
        Shown[unit] = RepairHealingIndicator.Create(anchor);
    }

    private static void Hide(IRepairableUnit unit)
    {
        if (unit == null || !Shown.TryGetValue(unit, out RepairHealingIndicator indicator)) return;
        Shown.Remove(unit);
        if (indicator != null) Destroy(indicator.gameObject);
    }

    private static readonly List<IRepairableUnit> Dead = new List<IRepairableUnit>();

    private static void Prune()
    {
        Dead.Clear();
        foreach (KeyValuePair<IRepairableUnit, RepairHealingIndicator> kv in Shown) if (kv.Value == null) Dead.Add(kv.Key);
        foreach (IRepairableUnit u in Dead) Shown.Remove(u);
        Dead.Clear();
    }

    private static void Destroy(Object o)
    {
        if (Application.isPlaying) Object.Destroy(o);
        else Object.DestroyImmediate(o);
    }
}

/// <summary>
/// The green + itself: a world-space glyph above its anchor that always faces the camera. It is NOT parented to the
/// unit (a unit root may carry any, even non-uniform, scale), so its size is uniform.
///
/// Task 2 fix (2026-12-03): sized to the unit and cheap per frame.
///   - The unit's renderers are read ONCE when the indicator is created: they give the unit's rendered size and the
///     height of its top above the anchor. Every frame the glyph only follows the anchor by that cached offset and turns
///     toward the camera (no renderer search, no allocation).
///   - Glyph height = <see cref="SizeFactor"/> x the unit's size (the larger of its height and half its length),
///     clamped to [<see cref="MinGlyphHeight"/>, <see cref="MaxGlyphHeight"/>] world units: about 0.3 units over a
///     Panzerkampfwagen 35(t) (0.30 x 0.34 x 0.60) and a Breda 501 (0.24 x 0.24 x 0.60), i.e. about half a tank long,
///     instead of the old fixed minimum of 0.5 units (larger than the tank). It floats <see cref="LiftFraction"/> of the
///     glyph height above the unit's top.
///
/// Final adjustment (2026-12-03): about 22% larger (about 27 px over a Panzerkampfwagen 35(t) and 21 px over a Breda 501
/// at the Explorer's 1080p Home Base framing, plus the outline) with the same proportional scaling, a more saturated
/// green, and a dark outline: a second, slightly larger glyph drawn behind it.
/// </summary>
[DisallowMultipleComponent]
[AddComponentMenu("")]
public sealed class RepairHealingIndicator : MonoBehaviour
{
    /// <summary>Glyph line height in world units at scale 1 (characterSize 0.08 x fontSize 64 / 10).</summary>
    public const float BaseGlyphHeight = 0.512f;

    /// <summary>Glyph height as a share of the unit's size.</summary>
    public const float SizeFactor = 1.1f;

    /// <summary>Smallest and largest glyph heights in world units.</summary>
    public const float MinGlyphHeight = 0.24f;
    public const float MaxGlyphHeight = 2f;

    /// <summary>Gap between the unit's top and the glyph's centre, as a share of the glyph height.</summary>
    public const float LiftFraction = 0.55f;

    /// <summary>Outline glyph size relative to the green glyph (about 2 px of dark edge at gameplay distance).</summary>
    public const float OutlineScale = 1.22f;

    private Transform anchor;
    private TextMesh glyph;
    private TextMesh outline;
    private float offsetY;
    private float glyphHeight;

    public Transform Anchor => anchor;
    public TextMesh Glyph => glyph;
    public TextMesh Outline => outline;

    /// <summary>The glyph's line height in world units (sized to the unit when created).</summary>
    public float GlyphHeight => glyphHeight;

    /// <summary>Glyph height for a unit of the given rendered height and length. Pure.</summary>
    public static float GlyphHeightFor(float unitHeight, float unitLength) =>
        Mathf.Clamp(SizeFactor * Mathf.Max(unitHeight, 0.5f * unitLength), MinGlyphHeight, MaxGlyphHeight);

    internal static RepairHealingIndicator Create(Transform anchor)
    {
        var go = new GameObject(RepairHealingIndicators.IndicatorName);
        RepairHealingIndicator indicator = go.AddComponent<RepairHealingIndicator>();
        indicator.anchor = anchor;
        indicator.glyph = go.AddComponent<TextMesh>();
        Font font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        indicator.glyph.font = font;
        indicator.glyph.text = "+";
        indicator.glyph.fontSize = 64;
        indicator.glyph.characterSize = 0.08f;
        indicator.glyph.fontStyle = FontStyle.Bold;
        indicator.glyph.anchor = TextAnchor.MiddleCenter;
        indicator.glyph.alignment = TextAlignment.Center;
        indicator.glyph.color = RepairHealingIndicators.IndicatorColor;
        MeshRenderer renderer = go.GetComponent<MeshRenderer>();
        if (font != null && renderer != null) { renderer.sharedMaterial = font.material; renderer.sortingOrder = 1; }

        // Outline: the same glyph, dark and slightly larger, just behind the green one (created once, never per frame).
        var back = new GameObject("Outline");
        back.transform.SetParent(go.transform, false);
        back.transform.localPosition = new Vector3(0f, 0f, 0.02f); // +z faces away from the camera (see Follow)
        back.transform.localScale = Vector3.one * OutlineScale;
        indicator.outline = back.AddComponent<TextMesh>();
        indicator.outline.font = font;
        indicator.outline.text = "+";
        indicator.outline.fontSize = 64;
        indicator.outline.characterSize = 0.08f;
        indicator.outline.fontStyle = FontStyle.Bold;
        indicator.outline.anchor = TextAnchor.MiddleCenter;
        indicator.outline.alignment = TextAlignment.Center;
        indicator.outline.color = RepairHealingIndicators.OutlineColor;
        MeshRenderer backRenderer = back.GetComponent<MeshRenderer>();
        if (font != null && backRenderer != null) { backRenderer.sharedMaterial = font.material; backRenderer.sortingOrder = 0; }
        indicator.Measure();
        indicator.Follow();
        return indicator;
    }

    /// <summary>Reads the unit's renderers once: its size (glyph height) and the height of its top above the anchor.</summary>
    private void Measure()
    {
        float top = anchor.position.y, height = 0f, length = 0f;
        bool any = false;
        foreach (Renderer r in anchor.GetComponentsInChildren<Renderer>())
        {
            if (r == null || r.gameObject == gameObject) continue;
            Bounds b = r.bounds;
            if (!any) { top = b.max.y; any = true; }
            else top = Mathf.Max(top, b.max.y);
            height = Mathf.Max(height, b.size.y);
            length = Mathf.Max(length, Mathf.Max(b.size.x, b.size.z));
        }

        glyphHeight = GlyphHeightFor(height, length);
        offsetY = (top - anchor.position.y) + LiftFraction * glyphHeight;
        transform.localScale = Vector3.one * (glyphHeight / BaseGlyphHeight); // uniform, never the unit's scale
    }

    private void LateUpdate()
    {
        if (anchor == null) { Destroy(gameObject); return; } // the unit is gone
        Follow();
    }

    /// <summary>Keeps the glyph at the cached height above the anchor and turned toward the camera. No allocation.</summary>
    public void Follow()
    {
        if (anchor == null) return;
        Vector3 p = anchor.position;
        transform.position = new Vector3(p.x, p.y + offsetY, p.z);
        Camera cam = Camera.main;
        if (cam != null) transform.rotation = Quaternion.LookRotation(transform.position - cam.transform.position, Vector3.up);
    }
}
