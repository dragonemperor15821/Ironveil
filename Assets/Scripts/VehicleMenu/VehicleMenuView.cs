using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

/// <summary>
/// Vehicle production menu (phase 1): one Screen Space Overlay panel showing the supplied artwork at its own aspect,
/// reused for every hangar and category. Same canvas conventions as BaseMenuView (constant pixel size, whole pixels,
/// below the World Explorer controls). It is placed against the hangar's screen rectangle, above it or else below, and
/// kept inside the screen. The six category rows and their 48 slots are part of the artwork; <see cref="SlotAnchors"/> locates
/// them, and each vehicle family fills them with its own content (aircraft: AircraftProductionMenu).
/// </summary>
[DisallowMultipleComponent]
[AddComponentMenu("")]
public sealed class VehicleMenuView : MonoBehaviour
{
    public const string CanvasName = "Vehicle Menu Canvas";
    public const string PanelName = "Vehicle Menu Panel";

    // The artwork's printed grid, measured in its pixels (origin top left).
    private static readonly Vector2 ArtworkSize = new Vector2(1651f, 953f);
    private static readonly float[] RowLines = { 178f, 276f, 368f, 462f, 553f, 643f, 737f };
    private static readonly float[] ColumnLines = { 338f, 500f, 662f, 825f, 988f, 1151f, 1315f, 1480f, 1645f };
    public const int Rows = 6, SlotsPerRow = 8;

    /// <summary>Slot <paramref name="slot"/> (1-based) of category row <paramref name="row"/> (0-based) as anchors inside the panel.</summary>
    public static Rect SlotAnchors(int row, int slot)
    {
        float x0 = ColumnLines[slot - 1] / ArtworkSize.x, x1 = ColumnLines[slot] / ArtworkSize.x;
        float y0 = 1f - RowLines[row + 1] / ArtworkSize.y, y1 = 1f - RowLines[row] / ArtworkSize.y;
        return Rect.MinMaxRect(x0, y0, x1, y1);
    }

    private readonly List<RaycastResult> raycastResults = new List<RaycastResult>(16);
    private VehicleMenuConfig config;
    private Canvas canvas;
    private RectTransform panel;
    private VehicleFacility shownFor;
    private bool below;

    public bool IsShown => panel != null && panel.gameObject.activeSelf;
    /// <summary>Panel rectangle in screen pixels (bottom-left origin); valid while shown.</summary>
    public Rect ScreenRect { get; private set; }
    public Image Image { get; private set; }
    public Canvas Canvas => canvas;
    /// <summary>The panel; slot content is parented here.</summary>
    public RectTransform Panel => panel;
    public Vector2 ScreenSize => ScreenSizeOverride ?? new Vector2(Screen.width, Screen.height);
    /// <summary>Tests only: used instead of Screen.width / height.</summary>
    public Vector2? ScreenSizeOverride { get; set; }

    public void Build(VehicleMenuConfig menuConfig)
    {
        config = menuConfig;
        var canvasObject = new GameObject(CanvasName, typeof(RectTransform)) { layer = 5 };
        canvasObject.transform.SetParent(transform, false);
        canvas = canvasObject.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = config.sortingOrder;
        canvasObject.AddComponent<CanvasScaler>().uiScaleMode = CanvasScaler.ScaleMode.ConstantPixelSize;
        canvasObject.AddComponent<GraphicRaycaster>();

        var panelObject = new GameObject(PanelName, typeof(RectTransform)) { layer = 5 };
        panel = (RectTransform)panelObject.transform;
        panel.SetParent(canvasObject.transform, false);
        panel.anchorMin = panel.anchorMax = panel.pivot = Vector2.zero;
        Image = panelObject.AddComponent<Image>();
        Image.preserveAspect = true;
        Image.raycastTarget = true; // camera and selection input stop at the panel, as with the base menu
        panelObject.SetActive(false);
    }

    /// <summary>Shows or moves the panel for <paramref name="facility"/>. False when it has no artwork or is off screen.</summary>
    public bool Show(VehicleFacility facility, Camera cam)
    {
        Sprite artwork = config.ArtworkFor(facility.Category);
        Vector2 screen = ScreenSize;
        if (artwork == null || !facility.TryGetScreenRect(cam, out Rect hangar) || !hangar.Overlaps(new Rect(Vector2.zero, screen)))
        {
            Hide();
            return false;
        }

        if (shownFor != facility)
        {
            shownFor = facility;
            below = false;
        }

        if (Image.sprite != artwork) Image.sprite = artwork;
        Vector2 size = BaseMenuView.ComputePanelSize(screen, artwork.rect.width / artwork.rect.height,
            config.screenHeightFraction, config.maxScreenFraction, config.minHeightPixels);
        ScreenRect = Place(screen, hangar, size, config.screenMarginPixels, ref below);
        panel.sizeDelta = ScreenRect.size;
        panel.anchoredPosition = ScreenRect.position;
        if (!IsShown)
        {
            BaseMenuView.EnsureEventSystem();
            panel.gameObject.SetActive(true);
        }

        return true;
    }

    public void Hide()
    {
        shownFor = null;
        if (panel != null) panel.gameObject.SetActive(false);
    }

    /// <summary>
    /// Panel touching the hangar's screen rectangle, above it or <paramref name="below"/> it. The side only changes when the
    /// current one has no room and the other has, so it does not jump while the camera moves. With room on neither side
    /// it overlaps the hangar; the pointer is then on the menu, which keeps it open.
    /// </summary>
    public static Rect Place(Vector2 screen, Rect hangar, Vector2 size, float margin, ref bool below)
    {
        bool fitsAbove = hangar.yMax + size.y <= screen.y - margin;
        bool fitsBelow = hangar.yMin - size.y >= margin;
        if (below ? !fitsBelow && fitsAbove : !fitsAbove && fitsBelow) below = !below;
        float centreY = below ? hangar.yMin - size.y * 0.5f : hangar.yMax + size.y * 0.5f;
        return BaseMenuView.PlacePanel(screen, new Vector2(hangar.center.x, centreY), size, margin);
    }

    /// <summary>True when the point is on the shown panel and no other UI covers it there.</summary>
    public bool ContainsScreenPoint(Vector2 point)
    {
        if (!IsShown || !ScreenRect.Contains(point)) return false;
        EventSystem events = EventSystem.current;
        if (events == null) return true;
        raycastResults.Clear();
        events.RaycastAll(new PointerEventData(events) { position = point }, raycastResults);
        bool ours = raycastResults.Count == 0 || raycastResults[0].gameObject.transform.IsChildOf(canvas.transform);
        raycastResults.Clear();
        return ours;
    }
}
