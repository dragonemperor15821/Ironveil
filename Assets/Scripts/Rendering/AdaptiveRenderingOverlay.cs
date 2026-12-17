using System.Collections.Generic;
using System.Text;
using UnityEngine;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

/// <summary>
/// Diagnostic overlay of the AdaptiveRenderingManager. F9 cycles: off, panel, panel with a coloured box round every visible
/// object (thick = raised by a priority). The object under the mouse pointer is inspected in the panel. The component
/// exists only while shown, and nothing in it is clickable, so it takes no input away from the game.
/// </summary>
[DisallowMultipleComponent]
[AddComponentMenu("")]
public sealed class AdaptiveRenderingOverlay : MonoBehaviour
{
    public enum Mode { Off = 0, Panel = 1, Boxes = 2 }

    private const float RefreshSeconds = 0.25f;
    private const int MaxBoxes = 1500;

    private static readonly Color[] TierColours =
    {
        new Color(0.35f, 1f, 0.4f), new Color(1f, 0.92f, 0.3f), new Color(1f, 0.6f, 0.2f), new Color(1f, 0.3f, 0.3f),
    };

    private readonly StringBuilder text = new StringBuilder(1400);
    private readonly GUIContent content = new GUIContent(string.Empty);
    private AdaptiveRenderingManager manager;
    private float nextRefresh;
    private GUIStyle style;

    public Mode Current { get; private set; }
    /// <summary>The panel's text.</summary>
    public string Text => content.text;
    /// <summary>The object under the pointer, or null.</summary>
    public AdaptiveObject Inspected { get; private set; }
    /// <summary>Inspects this screen position (pixels, origin bottom left) instead of the mouse's.</summary>
    public Vector2? PointerOverride { get; set; }

    internal void Show(AdaptiveRenderingManager owner, Mode mode)
    {
        manager = owner;
        Current = mode;
        nextRefresh = 0f;
    }

    private void LateUpdate()
    {
        if (manager != null && Time.unscaledTime >= nextRefresh) Refresh();
    }

    /// <summary>Rebuilds the panel from the manager's last results.</summary>
    public void Refresh()
    {
        nextRefresh = Time.unscaledTime + RefreshSeconds;
        text.Clear();
        text.Append("<b>ADAPTIVE RENDERING</b>  (observation only)\n");
        if (manager.HasResults) Describe(manager);
        else text.Append("Waiting for a camera.");
        content.text = text.ToString();
    }

    private void Describe(AdaptiveRenderingManager m)
    {
        AdaptiveRenderingSettings s = AdaptiveRenderingSettings.Current;
        AdaptiveCounts c = m.Counts;
        AdaptiveRenderingManager.Timing t = m.Cost;
        AdaptiveView v = m.LastView;
        text.Append(v.orthographic ? "Orthographic, " : "Perspective, ").Append((int)v.pixelWidth).Append(" x ").Append((int)v.pixelHeight).Append('\n');
        text.Append("Registered  ").Append(c.total);
        if (m.PendingBases > 0) text.Append("   (").Append(m.PendingBases).Append(" bases waiting)");
        text.Append("\nVisible  ").Append(c.visible).Append("     Outside view  ").Append(c.outsideView).Append("     Hidden by game  ").Append(c.hiddenByGame).Append('\n');
        for (int i = 0; i < 4; i++)
        {
            var tier = (RenderTier)i;
            text.Append("<color=#").Append(ColorUtility.ToHtmlStringRGB(TierColours[i])).Append("><b>LOD ").Append(i).Append("  ").Append(c.Of(tier)).Append("</b></color>   ");
            if (i < 3) text.Append("from ").Append(s.MinPixels(tier).ToString("0")).Append(" px");
            else text.Append("smaller");
            text.Append("   (base ").Append(c.Of(AdaptiveKind.Base, tier)).Append(", hangar ").Append(c.Of(AdaptiveKind.Hangar, tier))
                .Append(", building ").Append(c.Of(AdaptiveKind.Building, tier)).Append(", Flak ").Append(c.Of(AdaptiveKind.Flak, tier))
                .Append(", troop ").Append(c.Of(AdaptiveKind.Troop, tier)).Append(")\n");
        }

        text.Append("Priority overrides  ").Append(c.promoted).Append("   (selected ").Append(c.selected).Append(", hovered ").Append(c.hovered)
            .Append(", Home Base ").Append(c.homeBase).Append(", combat ").Append(c.combat).Append(")\n");
        text.Append("In focus  ").Append(c.inFocus).Append('\n');
        text.Append("Pass  ").Append(t.lastPass.ToString("0.000")).Append(" ms     average ").Append(t.averagePass.ToString("0.000"))
            .Append(" ms     per frame ").Append((t.total / Mathf.Max(1, t.frames)).ToString("0.0000")).Append(" ms\n");

        Inspected = Pick(PointerOverride ?? Pointer(), v);
        if (Inspected != null) Describe(Inspected, v);
        else text.Append("\nPoint at an object to inspect it.");
    }

    private void Describe(AdaptiveObject o, in AdaptiveView v)
    {
        text.Append("\n<b>").Append(o.Name).Append("</b>   ").Append(o.Kind);
        if (o.Base != null) text.Append(", ").Append(o.Base.BaseId);
        text.Append("\n<color=#").Append(ColorUtility.ToHtmlStringRGB(TierColours[(int)o.Tier])).Append("><b>LOD ").Append((int)o.Tier).Append("</b></color>");
        if (o.IsPromoted) text.Append("   (LOD ").Append((int)o.SizeTier).Append(" by size; raised by ").Append(o.Priority).Append(')');
        if (o.InFocus) text.Append("   in focus");
        text.Append("\nSize  ").Append(o.Pixels.ToString("0.0")).Append(" px");
        if (v.TryGetScreenRect(o.Root.localToWorldMatrix, o.LocalBounds, out Rect r))
            text.Append("     box on screen ").Append(r.width.ToString("0")).Append(" x ").Append(r.height.ToString("0")).Append(" px");
        text.Append("\nDistance  ").Append(o.Distance.ToString("0.0")).Append("     diameter ").Append(o.Diameter.ToString("0.00")).Append(" units");
    }

    private static Vector2 Pointer()
    {
#if ENABLE_INPUT_SYSTEM
        if (Mouse.current != null) return Mouse.current.position.ReadValue();
#endif
        return new Vector2(-1f, -1f);
    }

    /// <summary>The smallest visible object whose screen box contains the pointer (a Flak before the base under it).</summary>
    private AdaptiveObject Pick(Vector2 pointer, in AdaptiveView v)
    {
        AdaptiveObject best = null;
        float bestArea = float.MaxValue;
        IReadOnlyList<AdaptiveBase> bases = manager.Objects.Bases;
        for (int i = 0; i < bases.Count; i++) Pick(bases[i].Objects, pointer, v, ref best, ref bestArea);
        Pick(manager.Objects.Troops, pointer, v, ref best, ref bestArea);
        return best;
    }

    private static void Pick(IReadOnlyList<AdaptiveObject> objects, Vector2 pointer, in AdaptiveView v, ref AdaptiveObject best, ref float bestArea)
    {
        for (int i = 0; i < objects.Count; i++)
        {
            if (!OnScreen(objects[i], v, out Rect r)) continue;
            float area = r.width * r.height;
            if (area >= bestArea || !r.Contains(pointer)) continue;
            best = objects[i];
            bestArea = area;
        }
    }

    private static bool OnScreen(AdaptiveObject o, in AdaptiveView v, out Rect rect)
    {
        rect = default;
        return o.Visibility == AdaptiveVisibility.Visible && o.Root != null && v.TryGetScreenRect(o.Root.localToWorldMatrix, o.LocalBounds, out rect);
    }

    private void OnGUI()
    {
        if (Event.current.type != EventType.Repaint || manager == null) return;
        if (Current == Mode.Boxes && manager.HasResults)
        {
            AdaptiveView v = manager.LastView;
            int left = MaxBoxes;
            IReadOnlyList<AdaptiveBase> bases = manager.Objects.Bases;
            for (int i = 0; i < bases.Count; i++) DrawBoxes(bases[i].Objects, v, ref left);
            DrawBoxes(manager.Objects.Troops, v, ref left);
        }

        if (style == null) style = new GUIStyle(GUI.skin.label) { fontSize = 14, richText = true, wordWrap = false, padding = new RectOffset(10, 10, 8, 8) };
        Vector2 size = style.CalcSize(content);
        var panel = new Rect(12f, Mathf.Max(12f, (Screen.height - size.y) * 0.5f), size.x, size.y);
        Fill(panel, new Color(0.04f, 0.05f, 0.06f, 0.85f));
        GUI.color = Color.white;
        style.Draw(panel, content, false, false, false, false);
    }

    private static void DrawBoxes(IReadOnlyList<AdaptiveObject> objects, in AdaptiveView v, ref int left)
    {
        for (int i = 0; i < objects.Count && left > 0; i++)
        {
            AdaptiveObject o = objects[i];
            if (!OnScreen(o, v, out Rect r)) continue;
            left--;
            Color colour = TierColours[(int)o.Tier];
            float w = o.IsPromoted ? 3f : 1f, y = Screen.height - r.yMax;
            Fill(new Rect(r.xMin, y, r.width, w), colour);
            Fill(new Rect(r.xMin, y + r.height - w, r.width, w), colour);
            Fill(new Rect(r.xMin, y, w, r.height), colour);
            Fill(new Rect(r.xMax - w, y, w, r.height), colour);
        }
    }

    private static void Fill(Rect rect, Color colour)
    {
        GUI.color = colour;
        GUI.DrawTexture(rect, Texture2D.whiteTexture);
    }
}
