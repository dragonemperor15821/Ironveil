using System;
using System.Collections.Generic;
using Ironveil.Economy;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

/// <summary>
/// Row 8 "Refill Ammunition": the docked window, built once on the Base Menu canvas next to the menu panel (same docking
/// and style as the Row 2 Box 8 Resource Boosting window). It lists the player's ammunition vehicles parked at the
/// menu's base: a vehicle selector (previous / next, starting on the vehicle selected on the map when it is one of
/// them), its ammunition "20 / 40 supply loads", a quantity selector (-1 / +1 / MAX, limited to the remaining capacity),
/// the total Iron, Aluminium and Fuel price with the player's balances, and a buy button.
///
/// Presentation and input only: every purchase goes through AmmunitionRefill (validation, payment, ammunition). While
/// open it keeps the menu open (BaseMenuController.KeepOpen).
/// </summary>
public sealed class BaseMenuAmmunitionRefillWindow
{
    public const string ObjectName = "Ammunition Refill Window";
    public const float WindowWidth = 400f;
    public const float ClickGuardSeconds = 0.35f;

    private static readonly Color Steel = BaseMenuInfoPanel.Steel;
    private static readonly Color Gold = BaseMenuInfoPanel.Gold;
    private static readonly Color Body = BaseMenuInfoPanel.BodyText;
    private static readonly Color Muted = BaseMenuInfoPanel.MutedText;
    private static readonly Color ButtonColor = new Color(0.20f, 0.27f, 0.32f, 1f);
    private static readonly Color ButtonBorder = new Color(0.80f, 0.65f, 0.32f, 0.55f);
    private static readonly Color ActiveColor = new Color(0.45f, 0.85f, 0.45f, 1f);
    private static readonly Color Warning = new Color(0.95f, 0.55f, 0.35f, 1f);
    private static readonly Color RowBack = new Color(0.10f, 0.13f, 0.16f, 1f);

    private const float Pad = 10f, Gap = 4f, Line = 24f;

    private readonly Font font;
    private readonly List<GroundUnit> vehicles = new List<GroundUnit>(8);
    private readonly Dictionary<string, float> lastClick = new Dictionary<string, float>();
    private RectTransform root, vehicleRow;
    private BaseController shownBase;
    private GroundUnit selected;
    private int quantity = 1;
    private string feedback;

    public RectTransform Root => root;
    public bool IsOpen => root != null && root.gameObject.activeSelf;
    public BaseController Base => shownBase;
    public IReadOnlyList<GroundUnit> Vehicles => vehicles;
    public GroundUnit SelectedVehicle => selected;
    public int Quantity => quantity;
    public string Feedback => feedback;
    public AmmunitionRefillResult LastResult { get; private set; } = AmmunitionRefillResult.Available;

    public Text TitleText { get; private set; }
    public Text InfoText { get; private set; }
    public Text VehicleText { get; private set; }
    public Text AmmunitionText { get; private set; }
    public Text QuantityText { get; private set; }
    public Text CostText { get; private set; }
    public Text FeedbackText { get; private set; }
    public Text BuyText { get; private set; }
    public Button CloseButton { get; private set; }
    public Button PreviousButton { get; private set; }
    public Button NextButton { get; private set; }
    public Button MinusButton { get; private set; }
    public Button PlusButton { get; private set; }
    public Button MaxButton { get; private set; }
    public Button BuyButton { get; private set; }

    public BaseMenuAmmunitionRefillWindow(Transform canvas)
    {
        font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        Build(canvas);
        root.gameObject.SetActive(false);
    }

    // ------------------------------------------------------------------ build

    private void Build(Transform canvas)
    {
        root = NewRect(ObjectName, canvas);
        root.anchorMin = root.anchorMax = Vector2.zero;
        root.pivot = new Vector2(0f, 1f);
        Image back = root.gameObject.AddComponent<Image>();
        back.color = Steel;
        back.raycastTarget = true;
        Outline frame = root.gameObject.AddComponent<Outline>();
        frame.effectColor = new Color(Gold.r, Gold.g, Gold.b, 0.6f);
        frame.effectDistance = new Vector2(1f, -1f);

        TitleText = NewText("Title", root, Gold, FontStyle.Bold, TextAnchor.MiddleLeft, 15);
        CloseButton = NewButton("Close", root, "X", Close);
        InfoText = NewText("Info", root, Muted, FontStyle.Normal, TextAnchor.UpperLeft, 11);

        vehicleRow = NewRect("Vehicle Row", root);
        vehicleRow.gameObject.AddComponent<Image>().color = RowBack;
        PreviousButton = NewButton("Previous", vehicleRow, "<", () => SelectNext(-1));
        VehicleText = NewText("Vehicle", vehicleRow, Gold, FontStyle.Bold, TextAnchor.MiddleCenter, 13);
        NextButton = NewButton("Next", vehicleRow, ">", () => SelectNext(1));
        AmmunitionText = NewText("Ammunition", vehicleRow, Body, FontStyle.Bold, TextAnchor.MiddleCenter, 12);
        MinusButton = NewButton("Minus", vehicleRow, "-1", () => StepQuantity(-1));
        QuantityText = NewText("Quantity", vehicleRow, Gold, FontStyle.Bold, TextAnchor.MiddleCenter, 13);
        PlusButton = NewButton("Plus", vehicleRow, "+1", () => StepQuantity(1));
        MaxButton = NewButton("Max", vehicleRow, "MAX", SetMaxQuantity);
        CostText = NewText("Cost", vehicleRow, Muted, FontStyle.Normal, TextAnchor.UpperLeft, 11);
        BuyButton = NewButton("Buy", vehicleRow, "REFILL", () => Guarded("buy", () => Buy()));
        BuyText = BuyButton.GetComponentInChildren<Text>();

        FeedbackText = NewText("Feedback", root, Warning, FontStyle.Normal, TextAnchor.UpperLeft, 11);
    }

    // ------------------------------------------------------------------ open / close

    /// <summary>Opens for <paramref name="controller"/>, starting on <paramref name="preferred"/> when it is a vehicle at that base.</summary>
    public void Open(BaseController controller, GroundUnit preferred = null)
    {
        if (root == null) return;
        if (!ReferenceEquals(shownBase, controller))
        {
            feedback = null;
            selected = null;
            quantity = 1;
        }

        shownBase = controller;
        AmmunitionRefill.VehiclesAt(shownBase, vehicles);
        if (preferred != null && vehicles.Contains(preferred) && preferred != selected) { selected = preferred; quantity = 1; }
        root.gameObject.SetActive(true);
        root.SetAsLastSibling();
        if (BaseMenuController.Instance != null) BaseMenuController.Instance.KeepOpen = true;
        Refresh(BaseMenuView.Instance);
    }

    public void Close()
    {
        if (root == null) return;
        bool wasOpen = root.gameObject.activeSelf;
        root.gameObject.SetActive(false);
        shownBase = null;
        if (wasOpen) ReleaseMenu();
    }

    public void Destroy()
    {
        if (IsOpen) ReleaseMenu();
        if (root == null) return;
        if (Application.isPlaying) UnityEngine.Object.Destroy(root.gameObject);
        else UnityEngine.Object.DestroyImmediate(root.gameObject);
        root = null;
    }

    /// <summary>Gives the menu back its normal behaviour, unless another docked window (Box 10 queue, Resource Boosting) is open.</summary>
    private static void ReleaseMenu()
    {
        if (BaseMenuAmmunitionRefillOption.AnotherDockedWindowOpen()) return;
        if (BaseMenuController.Instance != null) BaseMenuController.Instance.KeepOpen = false;
        if (BaseMenuView.Instance != null) BaseMenuView.Instance.ReservedLeftPixels = 0f;
    }

    // ------------------------------------------------------------------ actions

    private void Guarded(string key, Action action)
    {
        float now = Time.realtimeSinceStartup;
        if (lastClick.TryGetValue(key, out float last) && now - last < ClickGuardSeconds) return; // repeated click: ignored
        lastClick[key] = now;
        action();
        Refresh(BaseMenuView.Instance);
    }

    /// <summary>Selects the previous (-1) or next (+1) vehicle at the base, wrapping around.</summary>
    public void SelectNext(int delta)
    {
        AmmunitionRefill.VehiclesAt(shownBase, vehicles);
        if (vehicles.Count == 0) { selected = null; return; }
        int i = selected != null ? vehicles.IndexOf(selected) : -1;
        i = i < 0 ? 0 : ((i + delta) % vehicles.Count + vehicles.Count) % vehicles.Count;
        if (vehicles[i] != selected) { selected = vehicles[i]; quantity = 1; feedback = null; }
        Refresh(BaseMenuView.Instance);
    }

    /// <summary>Selects <paramref name="vehicle"/> when it is one of the vehicles at the base (tests, map selection).</summary>
    public bool Select(GroundUnit vehicle)
    {
        AmmunitionRefill.VehiclesAt(shownBase, vehicles);
        if (vehicle == null || !vehicles.Contains(vehicle)) return false;
        if (vehicle != selected) { selected = vehicle; quantity = 1; feedback = null; }
        Refresh(BaseMenuView.Instance);
        return true;
    }

    public void StepQuantity(int delta)
    {
        quantity = ClampQuantity(quantity + delta, Room());
        Refresh(BaseMenuView.Instance);
    }

    public void SetMaxQuantity()
    {
        quantity = ClampQuantity(Room(), Room());
        Refresh(BaseMenuView.Instance);
    }

    /// <summary>Sets the quantity directly, clamped to 1..remaining capacity (tests).</summary>
    public void SetQuantity(int value)
    {
        quantity = ClampQuantity(value, Room());
        Refresh(BaseMenuView.Instance);
    }

    private int Room() => selected != null ? UnitAmmunition.Missing(selected) : 0;

    /// <summary>The selectable quantity: 1..room (1 when the vehicle is full; the buy button is then disabled). Pure.</summary>
    public static int ClampQuantity(int value, int room) => Mathf.Clamp(value, 1, Mathf.Max(1, room));

    /// <summary>Buys the chosen quantity for the selected vehicle through AmmunitionRefill (tests call it directly).</summary>
    public AmmunitionRefillResult Buy()
    {
        if (shownBase == null) return LastResult = AmmunitionRefillResult.InvalidBase;
        AmmunitionRefillQuote q = AmmunitionRefill.Evaluate(shownBase, selected, quantity);
        LastResult = AmmunitionRefill.TryPurchase(shownBase, selected, quantity);
        if (LastResult == AmmunitionRefillResult.Refilled)
        {
            feedback = $"{selected.Definition.displayName}: +{quantity} {q.unitLabel} for {AmmunitionRefill.CostText(quantity)} " +
                       $"({UnitAmmunition.Get(selected)} / {UnitAmmunition.Capacity(selected)}).";
        }
        else
        {
            if (q.status == AmmunitionRefillResult.Available) q.status = LastResult;
            feedback = AmmunitionRefill.StatusText(q);
        }

        quantity = ClampQuantity(quantity, Room());
        return LastResult;
    }

    // ------------------------------------------------------------------ refresh / layout

    /// <summary>"Ammunition Support Tank 2 of 3 (Group 4)". Pure.</summary>
    public static string VehicleLabel(GroundUnit vehicle, int index, int count)
    {
        if (vehicle == null || vehicle.Definition == null) return "No ammunition vehicle";
        TroopGroups.Group g = TroopGroups.GroupOf(vehicle);
        string group = g != null ? $" (Group {g.Number})" : string.Empty;
        return $"{vehicle.Definition.displayName} {index + 1} of {count}{group}";
    }

    public void Refresh(BaseMenuView view)
    {
        if (!IsOpen) return;
        if (shownBase == null) { Close(); return; }

        AmmunitionRefill.VehiclesAt(shownBase, vehicles);
        if (selected != null && !vehicles.Contains(selected)) { selected = null; quantity = 1; }
        if (selected == null && vehicles.Count > 0) selected = vehicles[0];
        quantity = ClampQuantity(quantity, Room());

        ResourceManager resources = ResourceManager.Instance;
        bool owned = shownBase.IsPlayerOwned;
        AmmunitionRefillQuote q = AmmunitionRefill.Evaluate(shownBase, selected, quantity, resources);

        TitleText.text = "REFILL AMMUNITION - " + shownBase.BaseName;
        InfoText.text = $"Per ammunition unit: {AmmunitionRefill.CostText(1)}. Ammunition vehicles parked at any base you own can be refilled, up to their capacity." +
                        $" Your resources: {Balances(resources)}.";

        int index = selected != null ? vehicles.IndexOf(selected) : -1;
        VehicleText.text = selected != null ? VehicleLabel(selected, index, vehicles.Count) : "No ammunition vehicle at this base";
        AmmunitionText.text = selected != null ? $"{q.current} / {q.capacity} {q.unitLabel}" : "-";
        AmmunitionText.color = selected != null && q.Room == 0 ? ActiveColor : Body;
        QuantityText.text = selected != null && q.Room > 0 ? quantity.ToString() : "-";
        CostText.text = selected != null && q.Room > 0 ? $"Total for {quantity}: {AmmunitionRefill.CostText(quantity)}" : string.Empty;
        bool canChoose = owned && selected != null && q.Room > 0;
        SetEnabled(PreviousButton, vehicles.Count > 1);
        SetEnabled(NextButton, vehicles.Count > 1);
        SetEnabled(MinusButton, canChoose && quantity > 1);
        SetEnabled(PlusButton, canChoose && quantity < q.Room);
        SetEnabled(MaxButton, canChoose && quantity < q.Room);
        SetEnabled(BuyButton, q.CanBuy);
        BuyText.text = selected == null ? "NO VEHICLE" : q.status == AmmunitionRefillResult.AlreadyFull ? "FULL" : $"REFILL +{quantity}";

        string status = !owned ? "NOT YOUR BASE: ammunition is refilled only at a base you own."
            : selected == null ? AmmunitionRefill.StatusText(q)
            : q.status != AmmunitionRefillResult.Available && q.status != AmmunitionRefillResult.AlreadyFull && feedback == null ? AmmunitionRefill.StatusText(q)
            : feedback ?? string.Empty;
        FeedbackText.text = status;
        FeedbackText.color = owned && LastResult == AmmunitionRefillResult.Refilled && feedback != null ? ActiveColor : Warning;

        Vector2 screen = view != null ? view.ScreenSize : new Vector2(Screen.width, Screen.height);
        Rect natural = view != null && view.IsShown ? view.NaturalPanelScreenRect : new Rect(screen.x * 0.5f, screen.y * 0.5f, 0f, 0f);
        BaseMenuProductionQueueWindow.Dock dock = BaseMenuProductionQueueWindow.ComputeDock(screen, natural, Mathf.Max(BaseMenuProductionQueueWindow.MinWidth, WindowWidth));
        if (view != null) view.ReservedLeftPixels = dock.reserveLeft;
        Rect panelNow = view != null && view.IsShown ? view.PanelScreenRect : natural;
        Layout(dock, screen, panelNow);
    }

    private static string Balances(ResourceManager resources)
    {
        if (resources == null || !resources.IsInitialized) return "-";
        var parts = new List<string>(3);
        foreach (KeyValuePair<ResourceType, long> c in AmmunitionRefillRules.CostPerUnit)
        {
            resources.TryGetBalance(c.Key, out long v);
            parts.Add(ResourceHudFormat.Amount(v) + " " + c.Key);
        }

        return string.Join(" · ", parts);
    }

    private void Layout(BaseMenuProductionQueueWindow.Dock dock, Vector2 screen, Rect panel)
    {
        float w = dock.width, inner = w - 2f * Pad, y = Pad;
        Place(TitleText.rectTransform, Pad, y, inner - 32f, 28f);
        Place((RectTransform)CloseButton.transform, w - Pad - 26f, y + 1f, 26f, 26f);
        y += 28f + Gap;
        y = PlaceMeasured(InfoText, y, inner, 14f) + Gap;

        float rw = inner - 12f, small = 40f, ry = 6f;
        Place((RectTransform)PreviousButton.transform, 6f, ry, 28f, Line);
        Place(VehicleText.rectTransform, 6f + 28f + Gap, ry, rw - 2f * (28f + Gap), Line);
        Place((RectTransform)NextButton.transform, 6f + rw - 28f, ry, 28f, Line);
        ry += Line + Gap;
        Place(AmmunitionText.rectTransform, 6f, ry, rw, 18f);
        ry += 18f + Gap;
        Place((RectTransform)MinusButton.transform, 6f, ry, small, Line);
        Place(QuantityText.rectTransform, 6f + small + Gap, ry, 40f, Line);
        Place((RectTransform)PlusButton.transform, 6f + small + 40f + 2f * Gap, ry, small, Line);
        Place((RectTransform)MaxButton.transform, 6f + 2f * small + 40f + 3f * Gap, ry, small, Line);
        float bx = 6f + 3f * small + 40f + 4f * Gap;
        Place((RectTransform)BuyButton.transform, bx, ry, Mathf.Max(60f, rw + 6f - bx), Line);
        ry += Line + Gap;
        float ch = string.IsNullOrEmpty(CostText.text) ? 0f : Mathf.Max(14f, BaseMenuProductionQueueWindow.MeasureHeight(CostText, rw));
        Place(CostText.rectTransform, 6f, ry, rw, ch);
        ry += ch + 6f;
        Place(vehicleRow, Pad, y, inner, ry);
        y += ry + Gap;

        y = PlaceMeasured(FeedbackText, y, inner, 14f) + Pad;
        root.sizeDelta = new Vector2(w, Mathf.Ceil(y));

        // Vertical placement: as the Resource Boosting window (top-aligned with the panel, inside the screen margins).
        float margin = BaseMenuProductionQueueWindow.ScreenMargin;
        float h = root.sizeDelta.y;
        float top = panel.height > 0f ? Mathf.Max(panel.yMax, panel.center.y + h * 0.5f) : screen.y * 0.5f + h * 0.5f;
        top = Mathf.Clamp(top, Mathf.Min(screen.y - margin, margin + h), screen.y - margin);
        root.anchoredPosition = new Vector2(Mathf.Round(dock.x), Mathf.Round(top));
    }

    private float PlaceMeasured(Text text, float y, float width, float minHeight)
    {
        float h = string.IsNullOrEmpty(text.text) ? 0f : Mathf.Max(minHeight, BaseMenuProductionQueueWindow.MeasureHeight(text, width));
        Place(text.rectTransform, Pad, y, width, h);
        return y + h;
    }

    // ------------------------------------------------------------------ uGUI helpers (as the Resource Boosting window)

    private static void SetEnabled(Button button, bool enabled)
    {
        button.interactable = enabled;
        Image image = button.targetGraphic as Image;
        if (image != null) image.color = enabled ? ButtonColor : BaseMenuProductionQueueWindow.DisabledButtonColor;
        Outline border = button.GetComponent<Outline>();
        if (border != null) border.enabled = enabled;
        Text label = button.GetComponentInChildren<Text>();
        if (label != null) label.color = enabled ? Body : BaseMenuProductionQueueWindow.DisabledTextColor;
    }

    private static RectTransform NewRect(string name, Transform parent)
    {
        var go = new GameObject(name, typeof(RectTransform));
        go.layer = 5;
        var rect = (RectTransform)go.transform;
        rect.SetParent(parent, false);
        return rect;
    }

    private static void Place(RectTransform rect, float x, float y, float w, float h)
    {
        rect.anchorMin = rect.anchorMax = new Vector2(0f, 1f);
        rect.pivot = new Vector2(0f, 1f);
        rect.anchoredPosition = new Vector2(x, -y);
        rect.sizeDelta = new Vector2(w, h);
    }

    private Text NewText(string name, Transform parent, Color color, FontStyle style, TextAnchor anchor, int size)
    {
        RectTransform rect = NewRect(name, parent);
        Text text = rect.gameObject.AddComponent<Text>();
        text.font = font;
        text.fontSize = size;
        text.fontStyle = style;
        text.alignment = anchor;
        text.color = color;
        text.horizontalOverflow = HorizontalWrapMode.Wrap;
        text.verticalOverflow = VerticalWrapMode.Truncate;
        text.raycastTarget = false;
        return text;
    }

    private Button NewButton(string name, Transform parent, string label, UnityAction onClick)
    {
        RectTransform rect = NewRect(name, parent);
        Image image = rect.gameObject.AddComponent<Image>();
        image.color = ButtonColor;
        Outline border = rect.gameObject.AddComponent<Outline>();
        border.effectColor = ButtonBorder;
        border.effectDistance = new Vector2(1f, -1f);
        Button button = rect.gameObject.AddComponent<Button>();
        button.targetGraphic = image;
        ColorBlock colors = button.colors;
        colors.normalColor = Color.white;
        colors.highlightedColor = new Color(1.25f, 1.25f, 1.25f, 1f);
        colors.pressedColor = new Color(0.8f, 0.8f, 0.8f, 1f);
        colors.disabledColor = Color.white;
        button.colors = colors;
        if (onClick != null) button.onClick.AddListener(onClick);
        Text text = NewText("Label", rect, Body, FontStyle.Bold, TextAnchor.MiddleCenter, 11);
        text.text = label;
        text.resizeTextForBestFit = true;
        text.resizeTextMinSize = 8;
        text.resizeTextMaxSize = 11;
        text.rectTransform.anchorMin = Vector2.zero;
        text.rectTransform.anchorMax = Vector2.one;
        text.rectTransform.offsetMin = text.rectTransform.offsetMax = Vector2.zero;
        return button;
    }
}
