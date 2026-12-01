using System;
using System.Collections.Generic;
using Ironveil.Economy;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

/// <summary>
/// Row 2 Box 8: the docked Resource Boosting window, built once on the Base Menu canvas next to the menu panel. One row
/// per boostable resource (Concrete, Iron, Aluminium, Fuel) with its boost status and remaining time, the 2x
/// indicator, the price per hour from THIS base's Resource Optimiser, the normal / boosted storage limit, an hours
/// selector limited to what fits under the 15-hour maximum, and a buy button with the exact Gold price.
///
/// Presentation and input only: every purchase goes through ResourceBoostPurchase (validation, payment, boost). Uses
/// the production-queue window's docking (BaseMenuProductionQueueWindow.ComputeDock) and visual style; while open it
/// keeps the menu open (BaseMenuController.KeepOpen) and is "over UI" for the cameras.
/// </summary>
public sealed class BaseMenuResourceBoostWindow
{
    public const string ObjectName = "Resource Boost Window";

    private static readonly Color Steel = BaseMenuInfoPanel.Steel;
    private static readonly Color Gold = BaseMenuInfoPanel.Gold;
    private static readonly Color Body = BaseMenuInfoPanel.BodyText;
    private static readonly Color Muted = BaseMenuInfoPanel.MutedText;
    private static readonly Color ButtonColor = new Color(0.20f, 0.27f, 0.32f, 1f);
    private static readonly Color ButtonBorder = new Color(0.80f, 0.65f, 0.32f, 0.55f);
    private static readonly Color ActiveColor = new Color(0.45f, 0.85f, 0.45f, 1f);
    private static readonly Color Warning = new Color(0.95f, 0.55f, 0.35f, 1f);
    private static readonly Color RowBack = new Color(0.10f, 0.13f, 0.16f, 1f);

    private const float Pad = 10f, Gap = 4f, Line = 24f, RowHeight = 86f;

    public sealed class ResourceRow
    {
        public ResourceType resource;
        public RectTransform root;
        public Text name, status, details;
        public Button minus, plus, max, buy;
        public Text hoursText, buyText;
        public int hours = 1;
    }

    private readonly Font font;
    private readonly Row2ServiceOptionConfig config;
    private readonly List<ResourceRow> rows = new List<ResourceRow>(4);
    private readonly Dictionary<string, float> lastClick = new Dictionary<string, float>();
    private RectTransform root;
    private BaseController shownBase;
    private string feedback;

    public RectTransform Root => root;
    public bool IsOpen => root != null && root.gameObject.activeSelf;
    public BaseController Base => shownBase;
    public IReadOnlyList<ResourceRow> Rows => rows;
    public Text TitleText { get; private set; }
    public Text InfoText { get; private set; }
    public Text FeedbackText { get; private set; }
    public Button CloseButton { get; private set; }
    public string Feedback => feedback;
    public ResourceBoostResult LastResult { get; private set; } = ResourceBoostResult.Available;

    public BaseMenuResourceBoostWindow(Transform canvas, Row2ServiceOptionConfig config)
    {
        this.config = config;
        font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        Build(canvas);
        root.gameObject.SetActive(false);
    }

    public ResourceRow RowFor(ResourceType resource)
    {
        foreach (ResourceRow r in rows) if (r.resource == resource) return r;
        return null;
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

        foreach (ResourceType resource in ResourceBoostRules.Resources)
        {
            var row = new ResourceRow { resource = resource, root = NewRect(resource + " Row", root) };
            row.root.gameObject.AddComponent<Image>().color = RowBack;
            row.name = NewText("Name", row.root, Gold, FontStyle.Bold, TextAnchor.MiddleLeft, 13);
            row.name.text = resource.ToString();
            row.status = NewText("Status", row.root, Body, FontStyle.Bold, TextAnchor.MiddleRight, 12);
            row.details = NewText("Details", row.root, Muted, FontStyle.Normal, TextAnchor.UpperLeft, 11);
            ResourceRow captured = row;
            row.minus = NewButton("Minus", row.root, "-1h", () => StepHours(captured, -1));
            row.hoursText = NewText("Hours", row.root, Gold, FontStyle.Bold, TextAnchor.MiddleCenter, 13);
            row.plus = NewButton("Plus", row.root, "+1h", () => StepHours(captured, 1));
            row.max = NewButton("Max", row.root, "MAX", () => SetMaxHours(captured));
            row.buy = NewButton("Buy", row.root, "BOOST", () => Guarded("buy-" + captured.resource, () => Buy(captured)));
            row.buyText = row.buy.GetComponentInChildren<Text>();
            rows.Add(row);
        }

        FeedbackText = NewText("Feedback", root, Warning, FontStyle.Normal, TextAnchor.UpperLeft, 11);
    }

    // ------------------------------------------------------------------ open / close

    public void Open(BaseController controller)
    {
        if (root == null) return;
        if (!ReferenceEquals(shownBase, controller))
        {
            feedback = null;
            foreach (ResourceRow r in rows) r.hours = 1;
        }

        shownBase = controller;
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

    /// <summary>Gives the menu back its normal behaviour, unless the Row 1 Box 10 queue window took over in the meantime.</summary>
    private static void ReleaseMenu()
    {
        BaseMenuProductionQueueOption queue = BaseMenuView.Instance != null ? BaseMenuView.Instance.GetComponent<BaseMenuProductionQueueOption>() : null;
        if (queue != null && queue.Window != null && queue.Window.IsOpen) return;
        if (BaseMenuController.Instance != null) BaseMenuController.Instance.KeepOpen = false;
        if (BaseMenuView.Instance != null) BaseMenuView.Instance.ReservedLeftPixels = 0f;
    }

    // ------------------------------------------------------------------ actions

    private void Guarded(string key, Action action)
    {
        float now = Time.realtimeSinceStartup;
        float guard = config != null ? config.clickGuardSeconds : 0.35f;
        if (lastClick.TryGetValue(key, out float last) && now - last < guard) return; // repeated click: ignored
        lastClick[key] = now;
        action();
        Refresh(BaseMenuView.Instance);
    }

    /// <summary>Changes a row's selected hours, clamped to 1..what still fits under the 15-hour maximum.</summary>
    public void StepHours(ResourceRow row, int delta)
    {
        row.hours = ClampHours(row.hours + delta, Purchasable(row.resource));
        Refresh(BaseMenuView.Instance);
    }

    public void SetMaxHours(ResourceRow row)
    {
        row.hours = ClampHours(Purchasable(row.resource), Purchasable(row.resource));
        Refresh(BaseMenuView.Instance);
    }

    /// <summary>Buys the row's selected hours through ResourceBoostPurchase (tests call it directly).</summary>
    public ResourceBoostResult Buy(ResourceRow row)
    {
        if (shownBase == null) return LastResult = ResourceBoostResult.InvalidBase;
        ResourceBoostQuote q = ResourceBoostPurchase.Evaluate(shownBase, row.resource, row.hours);
        LastResult = ResourceBoostPurchase.TryPurchase(shownBase, row.resource, row.hours);
        feedback = LastResult == ResourceBoostResult.Boosted
            ? $"{row.resource}: +{row.hours} h boost for {q.GoldCost} Gold ({HalfTimeBuilds.FormatDuration(ResourceManager.Instance.Boosts.Remaining(row.resource).TotalSeconds)} remaining)."
            : StatusText(q.status == ResourceBoostResult.Available ? LastResult : q.status, q);
        row.hours = ClampHours(row.hours, Purchasable(row.resource));
        return LastResult;
    }

    private static int Purchasable(ResourceType resource)
    {
        ResourceManager m = ResourceManager.Instance;
        return m != null && m.Boosts != null ? m.Boosts.PurchasableHours(resource) : ResourceBoostRules.MaxHours;
    }

    /// <summary>
    /// One-line storage summary of a row: "Stored 41,280,000 / 1,500,000,000 - normal limit 1,320,000" while boosted,
    /// "Stored 900,000 / 911,000 - boosted limit 600,000,000" otherwise. Pure.
    /// </summary>
    public static string StorageLine(bool active, long balance, long applicableCapacity, long normalCapacity, long boostedCapacity) =>
        active
            ? $"Stored {ResourceHudFormat.Amount(balance)} / {ResourceHudFormat.Amount(applicableCapacity)} - normal limit {ResourceHudFormat.Amount(normalCapacity)}"
            : $"Stored {ResourceHudFormat.Amount(balance)} / {ResourceHudFormat.Amount(applicableCapacity)} - boosted limit {ResourceHudFormat.Amount(boostedCapacity)}";

    /// <summary>The selectable hours: 1..purchasable (1 when nothing can be bought, the button is then disabled). Pure.</summary>
    public static int ClampHours(int hours, int purchasable) => Mathf.Clamp(hours, 1, Mathf.Max(1, purchasable));

    public static string StatusText(ResourceBoostResult status, ResourceBoostQuote q)
    {
        switch (status)
        {
            case ResourceBoostResult.Available: return $"Available: {q.hours} h for {q.GoldCost} Gold.";
            case ResourceBoostResult.Boosted: return "Boosted.";
            case ResourceBoostResult.InvalidBase: return "Open the menu on a base.";
            case ResourceBoostResult.NotOwned: return "Unavailable: you do not control this base.";
            case ResourceBoostResult.BaseDestroyed: return "Base destroyed: it has no surviving Flak turrets.";
            case ResourceBoostResult.NoResourceSystem: return "Unavailable: the resource system is not running.";
            case ResourceBoostResult.NotBoostable: return "This resource cannot be boosted.";
            case ResourceBoostResult.InvalidHours: return "Choose at least one hour.";
            case ResourceBoostResult.MaximumDurationReached: return $"{q.resource}: already at the {ResourceBoostRules.MaxHours}-hour maximum.";
            case ResourceBoostResult.ExceedsMaximumDuration: return $"{q.resource}: only {q.purchasableHours} more hour{(q.purchasableHours == 1 ? "" : "s")} fit under the {ResourceBoostRules.MaxHours}-hour maximum.";
            case ResourceBoostResult.AtBoostedCapacity: return $"{q.resource} is already at its boosted storage capacity ({ResourceHudFormat.Amount(q.boostedCapacity)}).";
            case ResourceBoostResult.InsufficientGold: return $"Not enough Gold: {ResourceHudFormat.Amount(q.GoldCost)} needed, {ResourceHudFormat.Amount(q.goldBalance)} available.";
            case ResourceBoostResult.SpendFailed: return "The Gold could not be spent; nothing changed.";
            case ResourceBoostResult.ApplyFailed: return "The boost could not be applied; the Gold was refunded.";
            default: return status.ToString();
        }
    }

    // ------------------------------------------------------------------ refresh / layout

    public void Refresh(BaseMenuView view)
    {
        if (!IsOpen) return;
        if (shownBase == null) { Close(); return; }

        ResourceManager resources = ResourceManager.Instance;
        bool owned = shownBase.IsPlayerOwned;
        BuildingInstance optimiser = BuildingUpgrades.FindModel(shownBase, BuildingType.ResourceOptimiser);
        int optimiserLevel = optimiser != null ? optimiser.BuildingLevel : 0;
        long gold = 0;
        if (resources != null && resources.IsInitialized) resources.TryGetBalance(ResourceType.Gold, out gold);

        TitleText.text = "RESOURCE BOOSTING - " + shownBase.BaseName;
        InfoText.text = $"{ResourceBoostRules.ProductionMultiplier}x production, up to {ResourceBoostRules.MaxHours} hours remaining per resource. " +
                        (optimiserLevel > 0 ? $"This base's Resource Optimiser L{optimiserLevel} sets the prices." : "No Resource Optimiser on this base: normal prices.") +
                        $" Your Gold: {ResourceHudFormat.Amount(gold)}.";

        foreach (ResourceRow row in rows)
        {
            ResourceBoostQuote q = ResourceBoostPurchase.Evaluate(shownBase, row.resource, ClampHours(row.hours, Purchasable(row.resource)), resources);
            row.hours = ClampHours(row.hours, q.purchasableHours);
            row.status.text = BaseMenuServiceOption.BoostStatusText(resources, row.resource);
            row.status.color = q.active ? ActiveColor : Muted;
            long current = 0;
            if (resources != null) resources.TryGetCapacity(row.resource, out current);
            row.details.text = $"{BaseMenuServiceOption.RateText(q.price, row.resource)}\n" + StorageLine(q.active, q.balance, current, q.normalCapacity, q.boostedCapacity);
            row.hoursText.text = q.purchasableHours > 0 ? row.hours + " h" : "-";
            bool canChoose = owned && q.purchasableHours > 0;
            SetEnabled(row.minus, canChoose && row.hours > 1);
            SetEnabled(row.plus, canChoose && row.hours < q.purchasableHours);
            SetEnabled(row.max, canChoose && row.hours < q.purchasableHours);
            SetEnabled(row.buy, q.CanBuy);
            row.buyText.text = q.status == ResourceBoostResult.MaximumDurationReached ? "15 H MAX"
                : q.status == ResourceBoostResult.AtBoostedCapacity ? "STORAGE FULL"
                : $"{(q.active ? "EXTEND" : "BOOST")} - {q.GoldCost} GOLD";
        }

        FeedbackText.text = !owned ? "NOT YOUR BASE: capture it to boost production from here." : feedback ?? string.Empty;
        FeedbackText.color = owned && LastResult == ResourceBoostResult.Boosted && feedback != null ? ActiveColor : Warning;

        Vector2 screen = view != null ? view.ScreenSize : new Vector2(Screen.width, Screen.height);
        Rect natural = view != null && view.IsShown ? view.NaturalPanelScreenRect : new Rect(screen.x * 0.5f, screen.y * 0.5f, 0f, 0f);
        BaseMenuProductionQueueWindow.Dock dock = BaseMenuProductionQueueWindow.ComputeDock(screen, natural,
            config != null ? Mathf.Max(BaseMenuProductionQueueWindow.MinWidth, config.windowWidth) : BaseMenuProductionQueueWindow.FullWidth);
        if (view != null) view.ReservedLeftPixels = dock.reserveLeft;
        Rect panelNow = view != null && view.IsShown ? view.PanelScreenRect : natural;
        Layout(dock, screen, panelNow);
    }

    private void Layout(BaseMenuProductionQueueWindow.Dock dock, Vector2 screen, Rect panel)
    {
        float w = dock.width, inner = w - 2f * Pad, y = Pad;
        Place(TitleText.rectTransform, Pad, y, inner - 32f, 28f);
        Place((RectTransform)CloseButton.transform, w - Pad - 26f, y + 1f, 26f, 26f);
        y += 28f + Gap;
        y = PlaceMeasured(InfoText, y, inner, 14f) + Gap;

        foreach (ResourceRow row in rows)
        {
            Place(row.root, Pad, y, inner, RowHeight);
            float rw = inner - 12f;
            Place(row.name.rectTransform, 6f, 4f, rw * 0.4f, 18f);
            Place(row.status.rectTransform, 6f + rw * 0.4f, 4f, rw * 0.6f, 18f);
            Place(row.details.rectTransform, 6f, 22f, rw, 30f);
            float by = RowHeight - Line - 6f;
            float small = 40f;
            Place((RectTransform)row.minus.transform, 6f, by, small, Line);
            Place(row.hoursText.rectTransform, 6f + small + Gap, by, 40f, Line);
            Place((RectTransform)row.plus.transform, 6f + small + 40f + 2f * Gap, by, small, Line);
            Place((RectTransform)row.max.transform, 6f + 2f * small + 40f + 3f * Gap, by, small, Line);
            float bx = 6f + 3f * small + 40f + 4f * Gap;
            Place((RectTransform)row.buy.transform, bx, by, Mathf.Max(60f, rw + 6f - bx), Line);
            y += RowHeight + Gap;
        }

        y = PlaceMeasured(FeedbackText, y, inner, 14f) + Pad;

        root.sizeDelta = new Vector2(w, Mathf.Ceil(y));

        // Vertical: top-aligned with the menu panel; a window taller than the panel is centred on it instead, so at small
        // resolutions it does not run into the bottom-left HUD panels. Always inside the screen margins.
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

    // ------------------------------------------------------------------ uGUI helpers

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
