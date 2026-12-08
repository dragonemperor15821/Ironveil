using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Base Management Menu, Row 8 ("Special"): the "Refill Ammunition" option (revision 2026-12-08), in the first box after
/// the seven Row 8 troops. Added by BaseMenuBootstrap next to BaseMenuView. It exists in Row 8 only.
///
/// The cell shows the option name and a badge with the state for the menu's base (vehicles to refill, none parked, not
/// your base). Hover shows the shared info panel with the price per ammunition unit; a click opens the docked
/// BaseMenuAmmunitionRefillWindow (vehicle and quantity selection, total price, purchase). Rules, validation and payment
/// are AmmunitionRefill's; this class only presents and forwards.
///
/// The menu artwork gives each category row 8 boxes, so the option sits in Box 8 (<see cref="MenuBox"/>): no box 9 exists
/// in the artwork. No artwork was supplied for the option: the cell shows its name as text.
/// </summary>
[DefaultExecutionOrder(1034)] // after BaseMenuView (1020) has positioned the panel
[DisallowMultipleComponent]
[AddComponentMenu("")]
public sealed class BaseMenuAmmunitionRefillOption : MonoBehaviour
{
    public const string DisplayName = "Refill Ammunition";
    public const string LabelName = "Row 8 Refill Ammunition Label";
    public const string BadgeName = "Row 8 Refill Ammunition Badge";
    /// <summary>Row 8 box of the option: the first free box after the seven troops (category rows hold 8 boxes).</summary>
    public const int MenuBox = 8;
    public const BaseMenuCategory Category = BaseMenuCategory.Special;
    public const string Description =
        "Buy ammunition for an Ammunition Support Tank or a Karl Ammunition Tank parked at this base. Any base you own can " +
        "refill them; enemy and neutral bases cannot. Each ammunition unit costs Iron, Aluminium and Fuel; partial refills " +
        "are allowed, never above the vehicle's capacity.";

    private BaseMenuView view;
    private BaseMenuCell cell;
    private int row = -1, column = -1;
    private Text label;
    private RectTransform labelRect, badge;
    private Text badgeText;
    private BaseMenuInfoPanel info;
    private BaseMenuAmmunitionRefillWindow window;
    private bool hovered;
    private readonly List<GroundUnit> vehicles = new List<GroundUnit>(8);
    private readonly List<KeyValuePair<string, string>> rows = new List<KeyValuePair<string, string>>(10);

    public BaseMenuCell Cell => cell;
    public Text Label => label;
    public Text BadgeText => badgeText;
    public BaseMenuInfoPanel Info => info;
    public BaseMenuAmmunitionRefillWindow Window => window;

    /// <summary>The option's cell in <paramref name="layout"/>: the Special row, Box <see cref="MenuBox"/>.</summary>
    public static bool ResolveCell(BaseMenuGridLayout layout, out int rowIndex, out int columnIndex)
    {
        rowIndex = columnIndex = -1;
        if (layout == null || layout.rows == null) return false;
        for (int r = 0; r < layout.rows.Length; r++)
        {
            BaseMenuRowDefinition def = layout.rows[r];
            if (def == null || def.kind != BaseMenuRowKind.Category || def.category != Category) continue;
            int c = def.firstSlotColumn + MenuBox - 1;
            if (c < def.firstSlotColumn || c >= layout.ColumnCount) return false;
            rowIndex = r;
            columnIndex = c;
            return true;
        }

        return false;
    }

    /// <summary>True when the Box 10 production-queue window or the Resource Boosting window is open (one docked window at a time).</summary>
    public static bool AnotherDockedWindowOpen()
    {
        BaseMenuView v = BaseMenuView.Instance;
        if (v == null) return false;
        BaseMenuProductionQueueOption queue = v.GetComponent<BaseMenuProductionQueueOption>();
        if (queue != null && queue.Window != null && queue.Window.IsOpen) return true;
        BaseMenuServiceOption boost = BaseMenuServiceOption.Find(v.gameObject, Row2ServiceKind.ResourceBoosting);
        return boost != null && boost.Window != null && boost.Window.IsOpen;
    }

    private void OnEnable() => TryBind();

    private void OnDisable()
    {
        Unbind();
        info?.Hide();
        window?.Close();
    }

    private void OnDestroy()
    {
        Unbind();
        info?.Destroy();
        info = null;
        window?.Destroy();
        window = null;
        foreach (Component c in new Component[] { labelRect, badge })
        {
            if (c == null) continue;
            if (Application.isPlaying) Destroy(c.gameObject);
            else DestroyImmediate(c.gameObject);
        }
    }

    // ------------------------------------------------------------------ binding

    public bool TryBind()
    {
        BaseMenuView target = GetComponent<BaseMenuView>();
        if (target == null) target = BaseMenuView.Instance;
        if (target == null || !target.IsBuilt) return false;
        if (!ResolveCell(target.Layout, out int r, out int c)) return false;
        BaseMenuCell slot = target.GetSlot(r, c);
        if (slot == null) return false;

        if (view != target)
        {
            Unbind();
            view = target;
            view.CellHoverChanged += OnCellHoverChanged;
            view.CellClicked += OnCellClicked;
        }

        if (cell != slot || label == null)
        {
            cell = slot;
            row = r;
            column = c;
            PlaceCellContent();
            hovered = cell.IsHovered;
        }

        if (view.Canvas != null)
        {
            if (info == null) info = new BaseMenuInfoPanel(view.Canvas.transform);
            if (window == null) window = new BaseMenuAmmunitionRefillWindow(view.Canvas.transform);
        }

        return true;
    }

    private void Unbind()
    {
        if (view != null)
        {
            view.CellHoverChanged -= OnCellHoverChanged;
            view.CellClicked -= OnCellClicked;
        }

        view = null;
        hovered = false;
    }

    private void PlaceCellContent()
    {
        foreach (Component c in new Component[] { labelRect, badge })
            if (c != null) { if (Application.isPlaying) Destroy(c.gameObject); else DestroyImmediate(c.gameObject); }

        Font font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        labelRect = NewRect(LabelName, cell.Content);
        labelRect.anchorMin = new Vector2(0.04f, 0.36f);
        labelRect.anchorMax = new Vector2(0.96f, 0.96f);
        label = labelRect.gameObject.AddComponent<Text>();
        label.font = font;
        label.text = "REFILL\nAMMUNITION";
        label.alignment = TextAnchor.MiddleCenter;
        label.color = BaseMenuInfoPanel.Gold;
        label.fontStyle = FontStyle.Bold;
        label.resizeTextForBestFit = true;
        label.resizeTextMinSize = 4;
        label.resizeTextMaxSize = 40;
        label.raycastTarget = false; // hover and clicks belong to the cell
        labelRect.gameObject.AddComponent<Outline>().effectColor = new Color(0f, 0f, 0f, 0.9f);

        // Badge: same look as the other menu badges (dark strip, gold best-fit text).
        badge = NewRect(BadgeName, cell.Content);
        badge.anchorMin = new Vector2(0.02f, 0.03f);
        badge.anchorMax = new Vector2(0.98f, 0.34f);
        Image back = badge.gameObject.AddComponent<Image>();
        back.color = new Color(0.04f, 0.06f, 0.08f, 0.82f);
        back.raycastTarget = false;
        RectTransform text = NewRect("Label", badge);
        text.anchorMin = Vector2.zero;
        text.anchorMax = Vector2.one;
        text.offsetMin = new Vector2(2f, 0f);
        text.offsetMax = new Vector2(-2f, 0f);
        badgeText = text.gameObject.AddComponent<Text>();
        badgeText.font = font;
        badgeText.alignment = TextAnchor.MiddleCenter;
        badgeText.color = BaseMenuInfoPanel.Gold;
        badgeText.fontStyle = FontStyle.Bold;
        badgeText.resizeTextForBestFit = true;
        badgeText.resizeTextMinSize = 4;
        badgeText.resizeTextMaxSize = 40;
        badgeText.raycastTarget = false;
        text.gameObject.AddComponent<Outline>().effectColor = new Color(0f, 0f, 0f, 0.9f);
        badge.gameObject.SetActive(false);
    }

    private static RectTransform NewRect(string name, Transform parent)
    {
        var go = new GameObject(name, typeof(RectTransform));
        go.layer = 5;
        var rect = (RectTransform)go.transform;
        rect.SetParent(parent, false);
        rect.offsetMin = rect.offsetMax = Vector2.zero;
        return rect;
    }

    // ------------------------------------------------------------------ input

    private void OnCellHoverChanged(BaseMenuCell changed, bool isHovered)
    {
        if (changed != cell) return;
        hovered = isHovered;
        Refresh();
    }

    private void OnCellClicked(BaseMenuView.CellClick click)
    {
        if (click.cell == null || click.cell != cell) return;
        HandleClick(click.selected);
    }

    /// <summary>A click on the cell for the menu's base: opens the window, on the map-selected vehicle when it is parked there.</summary>
    public void HandleClick(BaseContext selected)
    {
        BaseController controller = selected != null ? selected.Controller : null;
        if (controller == null || window == null) return;
        CloseOtherWindows();
        window.Open(controller, MapSelectedVehicle());
        info?.Hide();
    }

    private static GroundUnit MapSelectedVehicle()
    {
        UnitSelectionController s = UnitSelectionController.Instance;
        if (s == null) return null;
        foreach (GroundUnit u in s.Selected)
            if (u != null && u.Definition != null && u.Definition.IsAmmunitionCarrier) return u;
        return null;
    }

    private void CloseOtherWindows()
    {
        BaseMenuView v = view != null ? view : BaseMenuView.Instance;
        if (v == null) return;
        BaseMenuProductionQueueOption queue = v.GetComponent<BaseMenuProductionQueueOption>();
        if (queue != null && queue.Window != null && queue.Window.IsOpen) queue.Window.Close();
        BaseMenuServiceOption boost = BaseMenuServiceOption.Find(v.gameObject, Row2ServiceKind.ResourceBoosting);
        if (boost != null && boost.Window != null && boost.Window.IsOpen) boost.Window.Close();
    }

    // ------------------------------------------------------------------ refresh

    private void LateUpdate()
    {
        if (view == null || cell == null) TryBind();
        Refresh();
    }

    public void Refresh()
    {
        if (cell == null || view == null || badgeText == null) return;
        BaseMenuController controller = BaseMenuController.Instance;
        BaseContext selected = controller != null ? controller.SelectedContext : null;
        BaseController selectedBase = selected != null ? selected.Controller : null;
        AmmunitionRefill.VehiclesAt(selectedBase, vehicles);

        string badgeLabel = Badge(selectedBase, vehicles);
        badge.gameObject.SetActive(!string.IsNullOrEmpty(badgeLabel));
        badgeText.text = badgeLabel ?? string.Empty;
        bool available = selectedBase != null && selectedBase.IsPlayerOwned;
        label.color = available ? BaseMenuInfoPanel.Gold : BaseMenuServiceOption.UnavailableIconTint;

        // The window belongs to one base: it closes when the menu closes, shows another base or another docked window opens.
        if (window != null && window.IsOpen)
        {
            if (AnotherDockedWindowOpen() || controller == null || !controller.IsMenuVisible || !ReferenceEquals(window.Base, selectedBase)) window.Close();
            else window.Refresh(view);
        }

        if (info == null) return;
        bool visible = hovered && view.IsShown && cell.IsHovered && (window == null || !window.IsOpen);
        if (!visible)
        {
            info.Hide();
            return;
        }

        BaseMenuInfoPanel.Content content = BuildContent(selectedBase, vehicles, rows);
        content.footer = selected != null ? $"{selected.BaseName} ({selected.BaseId})" : "Open the menu on a base.";
        Rect panel = view.PanelScreenRect;
        info.Show(content, CellScreenRect(), panel, view.ScreenSize, BaseMenuFlakUpgradeOption.InfoWidth(panel.height));
    }

    public Rect CellScreenRect()
    {
        Rect panel = view.PanelScreenRect;
        Rect px = view.Layout.GetSlotPixelRect(row, column);
        Vector2 art = view.Layout.artworkSize;
        float sx = panel.width / Mathf.Max(1f, art.x);
        float sy = panel.height / Mathf.Max(1f, art.y);
        return new Rect(panel.x + px.xMin * sx, panel.y + (art.y - px.yMax) * sy, px.width * sx, px.height * sy);
    }

    // ------------------------------------------------------------------ pure texts (tests)

    /// <summary>"REFILL (2)", "NO AMMO VEHICLE", "NOT YOUR BASE"; none without a base. Pure.</summary>
    public static string Badge(BaseController controller, IReadOnlyList<GroundUnit> vehiclesAtBase)
    {
        if (controller == null) return null;
        if (!controller.IsPlayerOwned) return "NOT YOUR BASE";
        int n = vehiclesAtBase != null ? vehiclesAtBase.Count : 0;
        return n > 0 ? $"REFILL ({n})" : "NO AMMO VEHICLE";
    }

    public static BaseMenuInfoPanel.Content BuildContent(BaseController controller, IReadOnlyList<GroundUnit> vehiclesAtBase, List<KeyValuePair<string, string>> rowBuffer)
    {
        rowBuffer.Clear();
        var content = new BaseMenuInfoPanel.Content
        {
            title = DisplayName.ToUpperInvariant(),
            preview = null,
            description = Description,
            rows = rowBuffer,
        };

        foreach (KeyValuePair<Ironveil.Economy.ResourceType, long> c in AmmunitionRefillRules.CostPerUnit)
            rowBuffer.Add(new KeyValuePair<string, string>(c.Key + " per unit", Ironveil.Economy.ResourceHudFormat.Amount(c.Value)));
        rowBuffer.Add(new KeyValuePair<string, string>("Ammunition Support Tank", "up to 40 supply loads"));
        rowBuffer.Add(new KeyValuePair<string, string>("Karl Ammunition Tank", "up to 4 Karl shells"));

        if (controller == null) { content.description = "Open the menu on a base to refill ammunition vehicles."; return content; }
        if (!controller.IsPlayerOwned)
        {
            content.title = DisplayName.ToUpperInvariant() + " UNAVAILABLE";
            content.description = "Unavailable: ammunition is refilled only at a base you own.";
            rowBuffer.Add(new KeyValuePair<string, string>("Availability", "Not your base"));
            return content;
        }

        int n = vehiclesAtBase != null ? vehiclesAtBase.Count : 0;
        rowBuffer.Add(new KeyValuePair<string, string>("Vehicles at this base", n.ToString()));
        rowBuffer.Add(new KeyValuePair<string, string>("Availability", n > 0 ? "Click to choose" : "Park an ammunition vehicle here"));
        return content;
    }
}
