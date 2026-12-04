using System;
using System.Collections.Generic;
using System.Text;
using Ironveil.Economy;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

/// <summary>
/// Row 1 Box 10: the docked PRODUCTION QUEUE window of a base, built once on the Base Menu canvas next to the menu panel
/// (BaseMenuView). A presentation and interaction layer only: every action forwards to ProductionQueueManager (or
/// HalfTimeBuilds / the cancel prompt), which performs all validation and every resource operation; the window redraws
/// from the base's universal queue (BaseProductionQueue).
///
/// UNIVERSAL QUEUE (2026-12-03), one window for Flaks and troops:
///   1. pick WHAT to add with the two tabs: FLAKS (the quantity bar, the queue fee in Gold - 1 per 10 Flaks - and the
///      300-unit / 28-Flak limits, unchanged) or TROOPS (a picker of the troops this base may produce, a quantity bar
///      and the full price of the selection - troops are paid when added, no queue fee, no limit);
///   2. confirm with the add button;
///   3. below, always visible: the item IN PRODUCTION (icon, name, time left, progress) with HALF TIME (the one
///      Half-Time Build mechanism for Flaks and troops) and CANCEL (opens the cancel prompt: 90% refund), then the
///      PENDING items in queue order, each tagged FLAK or TROOP with its time, and one button that cancels every
///      pending item (unstarted Flaks refund their queue-fee share; pending troops refund their price in full).
///
/// While open it sets BaseMenuController.KeepOpen, so the menu and window stay open independently of the pointer.
/// Its graphics are raycast targets on the menu canvas (GraphicRaycaster), so the pointer over the window is "over UI"
/// for the cameras and the menu controller: camera input never reaches it.
///
/// Layout is responsive (<see cref="ComputeDock"/>): beside the menu panel when either side has room, otherwise a
/// narrower window at the left screen edge with the panel shifted right just enough (BaseMenuView.ReservedLeftPixels),
/// so it never covers the menu's cells and never leaves the screen. Every text box is sized to its measured text.
/// Texts that depend on live timers are rebuilt only when their whole-second value changes.
/// </summary>
public sealed class BaseMenuProductionQueueWindow
{
    public const string ObjectName = "Production Queue Window";

    public const float FullWidth = 460f;
    public const float MinWidth = 280f;
    public const float ScreenMargin = 16f;
    public const float PanelGap = 16f;
    /// <summary>Pending items listed one by one; further items are summarised in one line.</summary>
    public const int QueueRows = 5;
    /// <summary>Pending rows on a short screen (height below <see cref="ShortScreenHeight"/>), so the window always fits.</summary>
    public const int ShortScreenRows = 3;
    public const float ShortScreenHeight = 800f;
    /// <summary>Kept name (tests): the pending rows.</summary>
    public const int TroopRows = QueueRows;

    private static readonly Color Steel = BaseMenuInfoPanel.Steel;
    private static readonly Color Gold = BaseMenuInfoPanel.Gold;
    private static readonly Color Body = BaseMenuInfoPanel.BodyText;
    private static readonly Color Muted = BaseMenuInfoPanel.MutedText;
    private static readonly Color ButtonColor = new Color(0.20f, 0.27f, 0.32f, 1f);
    private static readonly Color ConfirmColor = new Color(0.36f, 0.29f, 0.12f, 1f);
    private static readonly Color DangerColor = new Color(0.40f, 0.17f, 0.13f, 1f);
    private static readonly Color ButtonBorder = new Color(0.80f, 0.65f, 0.32f, 0.55f);
    /// <summary>Disabled controls: near-background fill, no gold border, dim text (clearly different from enabled).</summary>
    public static readonly Color DisabledButtonColor = new Color(0.09f, 0.11f, 0.13f, 0.75f);
    public static readonly Color DisabledTextColor = new Color(0.45f, 0.48f, 0.52f, 0.7f);
    private static readonly Color BarBack = new Color(0.03f, 0.05f, 0.06f, 1f);
    private static readonly Color BarFill = new Color(0.80f, 0.65f, 0.32f, 0.9f);
    private static readonly Color Warning = new Color(0.95f, 0.55f, 0.35f, 1f);
    private static readonly Color Success = new Color(0.55f, 0.85f, 0.55f, 1f);

    /// <summary>Docking result of <see cref="ComputeDock"/>.</summary>
    public struct Dock
    {
        public float width;
        /// <summary>Left edge in screen pixels.</summary>
        public float x;
        /// <summary>Screen pixels at the left edge the menu panel must keep free (0 when docked beside it).</summary>
        public float reserveLeft;
        public bool dockedRight;
        public bool compact;
    }

    /// <summary>The window's two tabs: what the add controls add.</summary>
    public enum Tab { Flaks = 0, Troops = 1 }

    private readonly ProductionQueueOptionConfig config;
    private readonly Font font;
    private readonly Dictionary<string, float> lastClick = new Dictionary<string, float>();

    private RectTransform root;
    private RectTransform capacityBar;
    private RectTransform activeBar;
    private RectTransform troopSection;
    private GameObject[] flakElements;
    private BaseController shownBase;
    private Tab tab = Tab.Flaks;
    private int quantity = 10;
    private int troopQuantity = 1;
    private UnitDefinition selectedTroop;
    private readonly List<UnitDefinition> troopChoices = new List<UnitDefinition>();
    private readonly Image[] rowIcons = new Image[QueueRows];
    private readonly Text[] rowTexts = new Text[QueueRows];
    private string feedback;
    private bool feedbackIsSuccess;
    private string feedbackStateKey;
    private bool refreshing;
    private SharedKey sharedKey;
    private bool sharedKeyValid;

    /// <summary>Everything the shared texts depend on; they are rebuilt only when it changes (no per-frame strings).</summary>
    private struct SharedKey
    {
        public bool owned, hasActive, deploying;
        public string token;
        public long remainingCeil, halfCost, gold;
        public int orders, flaks, troops, state, reason, half, other, groups, rows;

        public bool Same(in SharedKey o) =>
            owned == o.owned && hasActive == o.hasActive && deploying == o.deploying && ReferenceEquals(token, o.token) &&
            remainingCeil == o.remainingCeil && halfCost == o.halfCost && gold == o.gold && orders == o.orders && flaks == o.flaks &&
            troops == o.troops && state == o.state && reason == o.reason && half == o.half && other == o.other && groups == o.groups && rows == o.rows;
    }
    private int tabLabelFlak = -1, tabLabelTroop = -1;
    private int rowLimit = QueueRows;
    private bool compactDock;

    public RectTransform Root => root;
    public bool IsOpen => root != null && root.gameObject.activeSelf;
    public BaseController Base => shownBase;
    public Tab CurrentTab => tab;
    /// <summary>The selected number of Flaks to queue (1..free capacity).</summary>
    public int Quantity => quantity;
    public string Feedback => feedback;
    public Dock LastDock { get; private set; }

    public Text TitleText { get; private set; }
    public Button CloseButton { get; private set; }
    public Button FlakTabButton { get; private set; }
    public Button TroopTabButton { get; private set; }

    // FLAKS tab
    public Text CapacityText { get; private set; }
    public Image CapacityFill { get; private set; }
    public Text StatusText { get; private set; }
    public Text SelectLabel { get; private set; }
    public Text QuantityText { get; private set; }
    /// <summary>The Flak quantity bar (whole numbers, 1..free capacity).</summary>
    public Slider QuantitySlider { get; private set; }
    public Button Minus1 { get; private set; }
    public Button Plus1 { get; private set; }
    public Text RangeText { get; private set; }
    public Text FeeText { get; private set; }
    public Text LimitText { get; private set; }
    /// <summary>Confirms the Flak selection: adds one order of <see cref="Quantity"/> Flaks and pays the queue fee.</summary>
    public Button AddButton { get; private set; }
    public Text AddButtonText { get; private set; }

    // TROOPS tab
    public Text TroopInfoText { get; private set; }
    public Text TroopStatusText { get; private set; }
    public Text TroopCapacityText { get; private set; }
    public Button TroopPrevButton { get; private set; }
    public Button TroopNextButton { get; private set; }
    public Image TroopPickIcon { get; private set; }
    public Text TroopPickText { get; private set; }
    public Text TroopQuantityText { get; private set; }
    public Slider TroopQuantitySlider { get; private set; }
    public Button TroopMinus { get; private set; }
    public Button TroopPlus { get; private set; }
    public Text TroopCostText { get; private set; }
    /// <summary>Confirms the troop selection: adds <see cref="TroopQuantity"/> of <see cref="SelectedTroop"/>, paid in full now.</summary>
    public Button TroopAddButton { get; private set; }
    public Text TroopAddButtonText { get; private set; }
    public UnitDefinition SelectedTroop => selectedTroop;
    public int TroopQuantity => troopQuantity;
    /// <summary>Troops this base may produce (the picker's choices).</summary>
    public IReadOnlyList<UnitDefinition> TroopChoices => troopChoices;

    // Shared: in production + pending
    public Image CurrentIcon { get; private set; }
    /// <summary>The item in production ("BUILDING: Flak #5 - 2m 10s left").</summary>
    public Text ActiveText { get; private set; }
    public Image ActiveFill { get; private set; }
    /// <summary>Half-Time Build for the item in production, Flak or troop (HalfTimeBuilds.Evaluate / TryAccelerate).</summary>
    public Button HalfTimeButton { get; private set; }
    public Text HalfTimeText { get; private set; }
    /// <summary>Opens the cancel prompt for the item in production (90% refund).</summary>
    public Button CurrentCancelButton { get; private set; }
    public IReadOnlyList<Image> QueueRowIcons => rowIcons;
    public IReadOnlyList<Text> QueueRowTexts => rowTexts;
    public Text QueueMoreText { get; private set; }
    /// <summary>"Waiting in queue: 12 Flaks, 3 troops".</summary>
    public Text QueuedText { get; private set; }
    /// <summary>Cancels every PENDING item (unstarted Flaks and troops); the item in production continues.</summary>
    public Button CancelButton { get; private set; }
    public Text FeedbackText { get; private set; }

    // Kept names (tests, earlier troop tab): the shared elements serve troops too.
    public Image TroopActiveIcon => CurrentIcon;
    public Text TroopActiveText => ActiveText;
    public Image TroopActiveFill => ActiveFill;
    public Button TroopHalfTimeButton => HalfTimeButton;
    public Text TroopHalfTimeText => HalfTimeText;
    public IReadOnlyList<Image> TroopRowIcons => rowIcons;
    public IReadOnlyList<Text> TroopRowTexts => rowTexts;
    public Text TroopMoreText => QueueMoreText;
    public Text TroopTotalText => QueuedText;
    public Button TroopCancelButton => CancelButton;

    /// <summary>Results of the last actions (tests).</summary>
    public ProductionQueueOperation LastOperation { get; private set; }
    public HalfTimeBuildResult LastTroopHalfTime { get; private set; } = HalfTimeBuildResult.Available;
    /// <summary>Kept name: the result of the last Half-Time click (Flak or troop).</summary>
    public HalfTimeBuildResult LastHalfTime => LastTroopHalfTime;
    public int LastTroopsCancelled { get; private set; }

    public BaseMenuProductionQueueWindow(Transform canvas, ProductionQueueOptionConfig config)
    {
        this.config = config;
        font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        Build(canvas);
        root.gameObject.SetActive(false);
    }

    // ------------------------------------------------------------------ responsive docking (pure)

    /// <summary>
    /// Where the window goes for a screen and the menu panel's natural rectangle:
    ///   1. right of the panel when there is room for the full width (panel unchanged);
    ///   2. else left of the panel when there is room (panel unchanged);
    ///   3. else at the left screen margin, as wide as the screen allows (FullWidth..MinWidth, compact below
    ///      FullWidth), and the panel keeps that strip plus a gap free (reserveLeft).
    /// Margins and gaps are always at least ScreenMargin / PanelGap. Pure; tested at every supported resolution.
    /// </summary>
    public static Dock ComputeDock(Vector2 screen, Rect panel, float fullWidth = FullWidth)
    {
        var d = new Dock();
        if (panel.xMax + PanelGap + fullWidth <= screen.x - ScreenMargin)
        {
            d.width = fullWidth; d.x = panel.xMax + PanelGap; d.dockedRight = true;
            return d;
        }

        if (panel.xMin - PanelGap - fullWidth >= ScreenMargin)
        {
            d.width = fullWidth; d.x = panel.xMin - PanelGap - fullWidth;
            return d;
        }

        float available = screen.x - panel.width - 2f * ScreenMargin - PanelGap;
        d.width = Mathf.Floor(Mathf.Clamp(available, Mathf.Min(MinWidth, Mathf.Max(160f, available)), fullWidth));
        d.x = ScreenMargin;
        d.reserveLeft = ScreenMargin + d.width + PanelGap;
        d.compact = d.width < fullWidth;
        return d;
    }

    // ------------------------------------------------------------------ build (elements; positions come from Layout)

    private const float Gap = 6f;

    private void Build(Transform canvas)
    {
        root = NewRect(ObjectName, canvas);
        root.anchorMin = root.anchorMax = Vector2.zero;
        root.pivot = new Vector2(0f, 1f);
        Image back = root.gameObject.AddComponent<Image>();
        back.color = Steel;
        back.raycastTarget = true; // the window is UI: the cameras and menu controller ignore the pointer over it
        Outline frame = root.gameObject.AddComponent<Outline>();
        frame.effectColor = new Color(Gold.r, Gold.g, Gold.b, 0.75f);
        frame.effectDistance = new Vector2(2f, -2f);

        TitleText = NewText("Title", root, Gold, FontStyle.Bold, TextAnchor.MiddleLeft, 18);
        TitleText.resizeTextForBestFit = true; // a long base name on a narrow dock shrinks, never clips
        TitleText.resizeTextMinSize = 10;
        TitleText.horizontalOverflow = HorizontalWrapMode.Wrap;
        CloseButton = NewButton("Close", root, "X", () => Close(), ButtonColor);
        FlakTabButton = NewButton("Flaks Tab", root, "FLAKS", () => ShowTab(Tab.Flaks), ButtonColor);
        TroopTabButton = NewButton("Troops Tab", root, "TROOPS", () => ShowTab(Tab.Troops), ButtonColor);

        // FLAKS tab
        capacityBar = NewRect("Capacity Bar", root);
        capacityBar.gameObject.AddComponent<Image>().color = BarBack;
        RectTransform fill = NewRect("Fill", capacityBar);
        fill.anchorMin = Vector2.zero; fill.anchorMax = new Vector2(0f, 1f); fill.offsetMin = fill.offsetMax = Vector2.zero;
        CapacityFill = fill.gameObject.AddComponent<Image>();
        CapacityFill.color = BarFill;
        CapacityText = NewText("Capacity", capacityBar, Body, FontStyle.Bold, TextAnchor.MiddleCenter, 15);
        Stretch(CapacityText.rectTransform);
        StatusText = NewText("Status", root, Body, FontStyle.Bold, TextAnchor.UpperLeft, 15);
        SelectLabel = NewText("Select Label", root, Muted, FontStyle.Bold, TextAnchor.MiddleLeft, 14);
        SelectLabel.text = "FLAKS TO QUEUE";
        QuantityText = NewText("Quantity", root, Gold, FontStyle.Bold, TextAnchor.MiddleRight, 30);
        Minus1 = NewButton("Minus 1", root, "-", () => Step(-1), ButtonColor);
        QuantitySlider = NewSlider("Quantity Bar", root, v => SetQuantity(v));
        Plus1 = NewButton("Plus 1", root, "+", () => Step(1), ButtonColor);
        RangeText = NewText("Range", root, Muted, FontStyle.Normal, TextAnchor.MiddleCenter, 13);
        FeeText = NewText("Fee", root, Body, FontStyle.Bold, TextAnchor.UpperLeft, 17);
        LimitText = NewText("Limit", root, Warning, FontStyle.Normal, TextAnchor.UpperLeft, 13);
        AddButton = NewButton("Confirm", root, "QUEUE FLAKS", () => Guarded("add", AddOrder), ConfirmColor);
        AddButtonText = AddButton.GetComponentInChildren<Text>();
        AddButtonText.resizeTextMaxSize = 18;
        flakElements = new[]
        {
            capacityBar.gameObject, StatusText.gameObject, SelectLabel.gameObject, QuantityText.gameObject, Minus1.gameObject,
            QuantitySlider.gameObject, Plus1.gameObject, RangeText.gameObject, FeeText.gameObject, LimitText.gameObject,
            AddButton.gameObject,
        };

        // TROOPS tab
        troopSection = NewRect("Troop Section", root);
        TroopInfoText = NewText("Troop Info", troopSection, Muted, FontStyle.Normal, TextAnchor.UpperLeft, 13);
        TroopInfoText.text = "Troops are paid in full when added. No queue limit and no queue fee.";
        TroopStatusText = NewText("Troop Status", troopSection, Body, FontStyle.Bold, TextAnchor.UpperLeft, 15);
        TroopCapacityText = NewText("Troop Capacity", troopSection, Muted, FontStyle.Normal, TextAnchor.UpperLeft, 13);
        TroopPrevButton = NewButton("Troop Previous", troopSection, "<", () => PickTroop(-1), ButtonColor);
        TroopPickIcon = NewIcon("Troop Pick Icon", troopSection);
        TroopPickText = NewText("Troop Pick", troopSection, Gold, FontStyle.Bold, TextAnchor.MiddleLeft, 15);
        TroopNextButton = NewButton("Troop Next", troopSection, ">", () => PickTroop(1), ButtonColor);
        TroopQuantityText = NewText("Troop Quantity", troopSection, Gold, FontStyle.Bold, TextAnchor.MiddleRight, 26);
        TroopMinus = NewButton("Troop Minus 1", troopSection, "-", () => SetTroopQuantity(troopQuantity - 1), ButtonColor);
        TroopQuantitySlider = NewSlider("Troop Quantity Bar", troopSection, v => SetTroopQuantity(v));
        TroopPlus = NewButton("Troop Plus 1", troopSection, "+", () => SetTroopQuantity(troopQuantity + 1), ButtonColor);
        TroopCostText = NewText("Troop Cost", troopSection, Body, FontStyle.Bold, TextAnchor.UpperLeft, 15);
        TroopAddButton = NewButton("Troop Confirm", troopSection, "QUEUE TROOPS", () => Guarded("troop-add", AddTroops), ConfirmColor);
        TroopAddButtonText = TroopAddButton.GetComponentInChildren<Text>();
        TroopAddButtonText.resizeTextMaxSize = 18;
        troopSection.gameObject.SetActive(false);

        // Shared: the item in production and the pending items
        CurrentIcon = NewIcon("Current Icon", root);
        ActiveText = NewText("Active", root, Body, FontStyle.Normal, TextAnchor.MiddleLeft, 15);
        activeBar = NewRect("Active Bar", root);
        activeBar.gameObject.AddComponent<Image>().color = BarBack;
        RectTransform activeFill = NewRect("Fill", activeBar);
        activeFill.anchorMin = Vector2.zero; activeFill.anchorMax = new Vector2(0f, 1f); activeFill.offsetMin = activeFill.offsetMax = Vector2.zero;
        ActiveFill = activeFill.gameObject.AddComponent<Image>();
        ActiveFill.color = BarFill;
        HalfTimeButton = NewButton("Half Time", root, "HALF TIME", () => Guarded("half", HalfTime), ConfirmColor);
        HalfTimeText = HalfTimeButton.GetComponentInChildren<Text>();
        CurrentCancelButton = NewButton("Cancel Current", root, "CANCEL", () => Guarded("cancel-current", CancelCurrent), DangerColor);
        for (int i = 0; i < QueueRows; i++)
        {
            rowIcons[i] = NewIcon("Queue Row Icon " + (i + 1), root);
            rowTexts[i] = NewText("Queue Row " + (i + 1), root, Body, FontStyle.Normal, TextAnchor.MiddleLeft, 14);
        }

        QueueMoreText = NewText("Queue More", root, Muted, FontStyle.Normal, TextAnchor.UpperLeft, 13);
        QueuedText = NewText("Queued", root, Body, FontStyle.Normal, TextAnchor.MiddleLeft, 15);
        CancelButton = NewButton("Cancel Queued", root, "CANCEL PENDING", () => Guarded("cancel", CancelQueued), ButtonColor);
        FeedbackText = NewText("Feedback", root, Warning, FontStyle.Normal, TextAnchor.UpperLeft, 14);
    }

    private Image NewIcon(string name, Transform parent)
    {
        RectTransform rect = NewRect(name, parent);
        Image image = rect.gameObject.AddComponent<Image>();
        image.preserveAspect = true;
        image.raycastTarget = false;
        image.enabled = false;
        return image;
    }

    /// <summary>Switches what the add controls add (Flaks or troops); the queue below is the same.</summary>
    public void ShowTab(Tab value)
    {
        tab = value;
        sharedKeyValid = false;
        SetFeedback(null);
        Refresh(BaseMenuView.Instance);
    }

    private Slider NewSlider(string name, Transform parent, Action<int> onChanged)
    {
        RectTransform rect = NewRect(name, parent);
        Slider slider = rect.gameObject.AddComponent<Slider>();

        RectTransform background = NewRect("Background", rect);
        background.anchorMin = new Vector2(0f, 0.32f); background.anchorMax = new Vector2(1f, 0.68f);
        background.offsetMin = background.offsetMax = Vector2.zero;
        Image backImage = background.gameObject.AddComponent<Image>();
        backImage.color = BarBack;
        Outline backBorder = background.gameObject.AddComponent<Outline>();
        backBorder.effectColor = ButtonBorder;
        backBorder.effectDistance = new Vector2(1f, -1f);

        RectTransform fillArea = NewRect("Fill Area", rect);
        fillArea.anchorMin = new Vector2(0f, 0.32f); fillArea.anchorMax = new Vector2(1f, 0.68f);
        fillArea.offsetMin = new Vector2(2f, 2f); fillArea.offsetMax = new Vector2(-2f, -2f);
        RectTransform fill = NewRect("Fill", fillArea);
        fill.offsetMin = fill.offsetMax = Vector2.zero;
        fill.gameObject.AddComponent<Image>().color = BarFill;

        RectTransform handleArea = NewRect("Handle Slide Area", rect);
        handleArea.anchorMin = Vector2.zero; handleArea.anchorMax = Vector2.one;
        handleArea.offsetMin = new Vector2(10f, 0f); handleArea.offsetMax = new Vector2(-10f, 0f);
        RectTransform handle = NewRect("Handle", handleArea);
        handle.sizeDelta = new Vector2(20f, 0f);
        Image handleImage = handle.gameObject.AddComponent<Image>();
        handleImage.color = new Color(0.93f, 0.80f, 0.45f, 1f);
        Outline handleBorder = handle.gameObject.AddComponent<Outline>();
        handleBorder.effectColor = new Color(0f, 0f, 0f, 0.6f);
        handleBorder.effectDistance = new Vector2(1f, -1f);

        slider.fillRect = fill;
        slider.handleRect = handle;
        slider.targetGraphic = handleImage;
        slider.direction = Slider.Direction.LeftToRight;
        slider.wholeNumbers = true;
        slider.minValue = 1f;
        slider.maxValue = ProductionQueueRules.MaxUnits;
        slider.SetValueWithoutNotify(1f);
        ColorBlock colors = slider.colors;
        colors.normalColor = Color.white;
        colors.highlightedColor = new Color(1.2f, 1.2f, 1.2f, 1f);
        colors.pressedColor = new Color(0.85f, 0.85f, 0.85f, 1f);
        colors.disabledColor = new Color(0.45f, 0.45f, 0.45f, 0.6f);
        slider.colors = colors;
        slider.onValueChanged.AddListener(v => { if (!refreshing) onChanged(Mathf.RoundToInt(v)); });
        return slider;
    }

    // ------------------------------------------------------------------ open / close

    /// <summary>Opens the window for <paramref name="controller"/> and keeps the menu open while it is shown.</summary>
    public void Open(BaseController controller)
    {
        if (root == null) return;
        if (!ReferenceEquals(shownBase, controller)) { SetFeedback(null); quantity = 10; troopQuantity = 1; sharedKeyValid = false; }
        shownBase = controller;
        root.gameObject.SetActive(true);
        root.SetAsLastSibling();
        if (BaseMenuController.Instance != null) BaseMenuController.Instance.KeepOpen = true;
        Refresh(BaseMenuView.Instance);
    }

    public void Close()
    {
        if (root == null) return;
        root.gameObject.SetActive(false);
        shownBase = null;
        if (BaseMenuController.Instance != null) BaseMenuController.Instance.KeepOpen = false;
        if (BaseMenuView.Instance != null) BaseMenuView.Instance.ReservedLeftPixels = 0f; // the panel returns to its normal place
    }

    public void Destroy()
    {
        if (IsOpen)
        {
            if (BaseMenuController.Instance != null) BaseMenuController.Instance.KeepOpen = false;
            if (BaseMenuView.Instance != null) BaseMenuView.Instance.ReservedLeftPixels = 0f;
        }

        if (root == null) return;
        if (Application.isPlaying) UnityEngine.Object.Destroy(root.gameObject);
        else UnityEngine.Object.DestroyImmediate(root.gameObject);
        root = null;
    }

    // ------------------------------------------------------------------ actions (forwarded to the manager)

    private void Guarded(string key, Action action)
    {
        float now = Time.realtimeSinceStartup;
        float guard = config != null ? config.clickGuardSeconds : 0.2f;
        if (lastClick.TryGetValue(key, out float last) && now - last < guard) return; // repeated click: ignored
        lastClick[key] = now;
        action();
        sharedKeyValid = false;
        Refresh(BaseMenuView.Instance);
    }

    /// <summary>Free Flak queue capacity of the shown base (300 minus the Flaks already queued or in production).</summary>
    public int FreeCapacity => shownBase != null ? Mathf.Max(0, ProductionQueueRules.MaxUnits - ProductionQueueManager.UsedUnits(shownBase)) : ProductionQueueRules.MaxUnits;

    /// <summary>Selects <paramref name="value"/> Flaks, clamped to 1..free capacity (at least 1).</summary>
    public void SetQuantity(int value)
    {
        quantity = Mathf.Clamp(value, 1, Mathf.Max(1, FreeCapacity));
        Refresh(BaseMenuView.Instance);
    }

    /// <summary>Changes the selected Flak quantity by <paramref name="delta"/>, clamped to 1..free capacity.</summary>
    public void Step(int delta) => SetQuantity(quantity + delta);

    /// <summary>Most troops one add may order: as many as the player can pay for, at least 1, at most <see cref="MaxTroopsPerAdd"/>.</summary>
    public const int MaxTroopsPerAdd = 300;

    /// <summary>Troops of the selected type the player can pay for now (1..MaxTroopsPerAdd for the bar).</summary>
    public int AffordableTroops
    {
        get
        {
            ResourceManager resources = ResourceManager.Instance;
            if (selectedTroop == null || resources == null || !resources.IsInitialized) return 1;
            long n = MaxTroopsPerAdd;
            foreach (UnitCost c in selectedTroop.costs)
            {
                if (c.amount <= 0) continue;
                resources.TryGetBalance(c.resource, out long balance);
                n = Math.Min(n, balance / c.amount);
            }

            return (int)Math.Max(1, n);
        }
    }

    /// <summary>Selects <paramref name="value"/> troops, clamped to 1..what the player can pay for.</summary>
    public void SetTroopQuantity(int value)
    {
        troopQuantity = Mathf.Clamp(value, 1, AffordableTroops);
        Refresh(BaseMenuView.Instance);
    }

    /// <summary>Selects the troop type <paramref name="definition"/> (when this base may produce it).</summary>
    public void SelectTroop(UnitDefinition definition)
    {
        if (definition != null && troopChoices.Contains(definition)) selectedTroop = definition;
        troopQuantity = 1;
        Refresh(BaseMenuView.Instance);
    }

    /// <summary>Steps through the troops this base may produce.</summary>
    public void PickTroop(int delta)
    {
        if (troopChoices.Count == 0) return;
        int i = Mathf.Max(0, troopChoices.IndexOf(selectedTroop));
        selectedTroop = troopChoices[((i + delta) % troopChoices.Count + troopChoices.Count) % troopChoices.Count];
        troopQuantity = 1;
        Refresh(BaseMenuView.Instance);
    }

    private void AddOrder()
    {
        if (shownBase == null) return;
        int ordered = quantity;
        LastOperation = ProductionQueueManager.AddOrder(shownBase, ProductionType.Flak, ordered, ProductionQueueManager.UsedUnits(shownBase));
        if (LastOperation.Succeeded) ProductionQueueManager.Process(shownBase);
        SetFeedback(Describe(LastOperation, $"Queued {ordered} Flak{(ordered == 1 ? string.Empty : "s")}"), LastOperation.Succeeded);
    }

    private void AddTroops()
    {
        if (shownBase == null || selectedTroop == null) return;
        int ordered = troopQuantity;
        LastOperation = ProductionQueueManager.AddTroopOrder(shownBase, selectedTroop, ordered, ProductionQueueManager.TroopsQueued(shownBase));
        SetFeedback(LastOperation.Succeeded
            ? $"Queued {ordered} × {selectedTroop.displayName}: {TroopCostLine(selectedTroop, ordered, false)} paid."
            : "Troops not queued: " + BaseMenuUnitProductionOption.StatusText(TroopQuote(LastOperation.troopStatus)), LastOperation.Succeeded);
        troopQuantity = 1;
    }

    private UnitProductionQuote TroopQuote(UnitProductionResult status)
    {
        UnitProductionQuote q = UnitProductionRules.Evaluate(shownBase, selectedTroop);
        q.status = status;
        return q;
    }

    private void CancelQueued()
    {
        if (shownBase == null) return;
        int flaks = PendingFlaks(shownBase), troops = PendingTroopCount(shownBase);
        LastOperation = ProductionQueueManager.CancelQueued(shownBase);
        LastTroopsCancelled = LastOperation.Succeeded ? troops : 0;
        SetFeedback(Describe(LastOperation, "Cancelled " + PendingSummary(flaks, troops) + (troops > 0 ? " (troop prices refunded)" : string.Empty)), LastOperation.Succeeded);
    }

    private void HalfTime()
    {
        if (shownBase == null) return;
        HalfTimeBuildQuote q = HalfTimeBuilds.Evaluate(shownBase);
        LastTroopHalfTime = q.status == HalfTimeBuildResult.Available ? HalfTimeBuilds.TryAccelerate(shownBase) : q.status;
        if (LastTroopHalfTime == HalfTimeBuildResult.Accelerated)
            SetFeedback($"{q.itemLabel}: {HalfTimeBuilds.FormatDuration(q.remainingSeconds)} -> {HalfTimeBuilds.FormatDuration(q.newRemainingSeconds)} for {q.goldCost} Gold.", true);
        else
        {
            q.status = LastTroopHalfTime;
            SetFeedback("Half-Time Build not bought: " + BaseMenuServiceOption.HalfTimeStatusText(q));
        }
    }

    /// <summary>Opens the cancel prompt for the item in production.</summary>
    private void CancelCurrent()
    {
        if (shownBase == null || root == null) return;
        BaseMenuCancelPrompt prompt = BaseMenuCancelPrompt.For(root.GetComponentInParent<Canvas>());
        if (prompt == null || !prompt.Open(shownBase)) SetFeedback("Nothing is in production.");
    }

    /// <summary>
    /// Records an action's feedback together with the queue state it was given in. When the queue later enters a
    /// different state (e.g. an automatic pause after "Queued"), the message is stale and is cleared.
    /// </summary>
    private void SetFeedback(string text, bool success = false)
    {
        feedback = text;
        feedbackIsSuccess = success;
        feedbackStateKey = text != null ? StateKey(ProductionQueueManager.GetQueue(shownBase)) : null;
    }

    private string StateKey(BaseProductionQueue queue)
    {
        string auto = queue != null && queue.State == ProductionQueueState.AutomaticallyPaused ? queue.PauseText : string.Empty;
        bool owned = shownBase != null && shownBase.IsPlayerOwned;
        return auto + "|" + (queue != null && queue.ManuallyPaused) + "|" + owned;
    }

    /// <summary>Player-facing text for an operation result (pure).</summary>
    public static string Describe(ProductionQueueOperation op, string success)
    {
        string text;
        switch (op.result)
        {
            case ProductionQueueResult.Accepted:
            case ProductionQueueResult.Updated:
            case ProductionQueueResult.Removed:
            case ProductionQueueResult.Paused:
            case ProductionQueueResult.Resumed:
                text = success + (op.feeCharged > 0 ? $" - queue fee {ResourceHudFormat.Amount(op.feeCharged)} Gold." : ".");
                break;
            case ProductionQueueResult.QueueLimitReached: text = "QUEUE LIMIT REACHED: at most " + ProductionQueueRules.MaxUnits + " units per base."; break;
            case ProductionQueueResult.InsufficientGold: text = "INSUFFICIENT GOLD for the queue fee."; break;
            case ProductionQueueResult.NotOwned: text = "NOT YOUR BASE."; break;
            case ProductionQueueResult.TypeUnavailable: text = "Troops are added from the TROOPS tab (no queue limit, no queue fee)."; break;
            case ProductionQueueResult.NothingInProduction: text = "Nothing is in production."; break;
            case ProductionQueueResult.QueueChanged: text = "The queue changed; nothing was done."; break;
            case ProductionQueueResult.NothingToRemove: text = "Nothing is waiting in the queue; a Flak under construction always finishes."; break;
            case ProductionQueueResult.NotInitialised: text = "Unavailable: this base has no Flak defence system."; break;
            case ProductionQueueResult.NoResourceSystem: text = "Unavailable: the resource system is not running."; break;
            default: text = op.result.ToString(); break;
        }

        if (op.refundOwed > 0)
        {
            text += op.RefundUncredited > 0
                ? $" Queue-fee refund: {ResourceHudFormat.Amount(op.refundCredited)} of {ResourceHudFormat.Amount(op.refundOwed)} Gold credited ({ResourceHudFormat.Amount(op.RefundUncredited)} not credited: Gold storage full)."
                : $" Queue-fee refund: {ResourceHudFormat.Amount(op.refundCredited)} Gold.";
        }

        return text;
    }

    /// <summary>Status line for a queue (pure).</summary>
    public static string StatusLine(BaseController controller, BaseProductionQueue queue)
    {
        if (controller != null && !controller.IsPlayerOwned) return "NOT YOUR BASE";
        if (queue == null) return "QUEUE EMPTY";
        switch (queue.State)
        {
            case ProductionQueueState.Running: return "RUNNING";
            case ProductionQueueState.WaitingForExistingConstruction: return "WAITING FOR EXISTING CONSTRUCTION";
            case ProductionQueueState.ManuallyPaused: return "MANUALLY PAUSED";
            case ProductionQueueState.AutomaticallyPaused:
                return "AUTOMATICALLY PAUSED: " + queue.PauseText + (queue.PausePermanent ? " - cancel the queued Flaks to continue" : string.Empty);
            case ProductionQueueState.NotYourBase: return "NOT YOUR BASE";
            default: return queue.Orders.Count == 0 && !queue.HasActive ? "QUEUE EMPTY" : "RUNNING";
        }
    }

    /// <summary>
    /// Estimate line for a new order of <paramref name="quantity"/> Flaks starting at <paramref name="firstFlakNumber"/>
    /// (pure). Never claims the base can never build again: it says how many of this order fit the 28-Flak limit after
    /// the Flaks already built or queued.
    /// </summary>
    public static string EstimateLine(int firstFlakNumber, int quantity)
    {
        FlakConstructionCost est = ProductionQueueRules.EstimateFlakCost(firstFlakNumber, quantity, out int buildable, out int beyond);
        if (buildable == 0)
        {
            return $"Over the {FlakConstructionRules.MaxFlaks}-Flak limit: the Flaks already built or queued fill every position, so this order " +
                   "would pause until you edit or remove orders.";
        }

        string text = $"Estimated Flak cost (estimate, set as each Flak starts): {ResourceHudFormat.Amount(est.concrete)} Concrete, " +
                      $"{ResourceHudFormat.Amount(est.iron)} Iron, {ResourceHudFormat.Amount(est.aluminium)} Aluminium";
        if (beyond > 0)
            text += $"\nOnly {buildable} of these {quantity} fit the {FlakConstructionRules.MaxFlaks}-Flak limit; the queue pauses after them until you edit or remove the order.";
        return text;
    }

    /// <summary>
    /// The one warning the simplified window keeps (pure): how many of the selected Flaks fit the base's 28 positions
    /// after the Flaks already built or queued. Null when all of them fit.
    /// </summary>
    public static string LimitLine(int firstFlakNumber, int quantity)
    {
        ProductionQueueRules.EstimateFlakCost(firstFlakNumber, quantity, out int buildable, out int beyond);
        if (beyond <= 0) return null;
        if (buildable == 0)
            return $"All {FlakConstructionRules.MaxFlaks} Flak positions are built or queued: these Flaks would wait until positions free up.";
        return $"Only {buildable} of {quantity} fit the {FlakConstructionRules.MaxFlaks}-Flak limit; the rest wait until positions free up.";
    }

    /// <summary>Confirm-button label (pure): quantity and fee in one line.</summary>
    public static string ConfirmLabel(int quantity) =>
        $"QUEUE {quantity} FLAK{(quantity == 1 ? string.Empty : "S")} - {ResourceHudFormat.Amount(ProductionQueueRules.QueueFee(quantity))} GOLD";

    /// <summary>Fee line (pure): the fee for the selection, the Gold available and the 1-per-10 rule.</summary>
    public static string FeeLine(int quantity, long gold) =>
        $"Queue fee: {ResourceHudFormat.Amount(ProductionQueueRules.QueueFee(quantity))} Gold (you have {ResourceHudFormat.Amount(gold)})\n" +
        $"1 Gold per {ProductionQueueRules.UnitsPerGold} Flaks, rounded up";

    /// <summary>Player-wide group usage line (pure apart from reading TroopGroups).</summary>
    public static string TroopCapacityLine()
    {
        int? limit = TroopGroups.GroupLimit;
        if (!limit.HasValue) return "No Group Limit on this map: queued troops wait.";
        return $"Groups in use: {TroopGroups.GroupsInUse} / {limit.Value} - {ResourceHudFormat.Amount(TroopGroups.TroopCount)} troops deployed, " +
               $"{ResourceHudFormat.Amount(TroopGroups.ReservedCount)} in production";
    }

    // ------------------------------------------------------------------ queue texts (pure)

    /// <summary>Unstarted Flaks in the universal queue.</summary>
    public static int PendingFlaks(BaseController controller)
    {
        BaseProductionQueue queue = ProductionQueueManager.GetQueue(controller);
        if (queue == null) return 0;
        int n = 0;
        foreach (ProductionOrder o in queue.Orders) if (o.type == ProductionType.Flak) n += o.remaining;
        return n;
    }

    /// <summary>Unstarted troops in the universal queue.</summary>
    public static int PendingTroopCount(BaseController controller)
    {
        BaseProductionQueue queue = ProductionQueueManager.GetQueue(controller);
        return queue != null ? queue.PendingTroops() : 0;
    }

    /// <summary>"12 Flaks, 3 troops" (pure).</summary>
    public static string PendingSummary(int flaks, int troops)
    {
        var parts = new List<string>(2);
        if (flaks > 0) parts.Add($"{ResourceHudFormat.Amount(flaks)} Flak{(flaks == 1 ? string.Empty : "s")}");
        if (troops > 0) parts.Add($"{ResourceHudFormat.Amount(troops)} troop{(troops == 1 ? string.Empty : "s")}");
        return parts.Count == 0 ? "nothing" : string.Join(", ", parts);
    }

    /// <summary>
    /// One pending row (pure apart from reading the order): "2. TROOP 5 × BT-7 - 12m 30s" or "1. FLAK 12 × Flak #4-#15 -
    /// 3h 00m 00s"; a troop the Group Limit cannot take yet says so instead of a time.
    /// </summary>
    public static string QueueRowLine(int index, ProductionOrder order, int firstFlakNumber, bool waitingForCapacity)
    {
        if (order.type == ProductionType.Troop)
        {
            string name = order.unit != null ? order.unit.displayName : "Unknown unit";
            double seconds = order.unit != null ? order.unit.productionSeconds * (double)order.remaining : 0.0;
            return $"{index + 1}. TROOP {ResourceHudFormat.Amount(order.remaining)} × {name} - " +
                   (waitingForCapacity ? "waiting for group capacity" : HalfTimeBuilds.FormatDuration(seconds));
        }

        FlakConstructionCost est = ProductionQueueRules.EstimateFlakCost(firstFlakNumber, order.remaining, out int buildable, out _);
        string numbers = order.remaining == 1 ? $"Flak #{firstFlakNumber}" : $"Flak #{firstFlakNumber}-#{firstFlakNumber + order.remaining - 1}";
        return $"{index + 1}. FLAK {ResourceHudFormat.Amount(order.remaining)} × {numbers} - " +
               (buildable > 0 ? HalfTimeBuilds.FormatDuration(est.durationSeconds) : "over the Flak limit");
    }

    /// <summary>Price of <paramref name="count"/> troops: "1,200 Iron, 24 Military" (pure).</summary>
    public static string TroopCostLine(UnitDefinition unit, int count, bool withLabel = true)
    {
        if (unit == null) return string.Empty;
        var sb = new StringBuilder(withLabel ? "Cost (paid now): " : string.Empty);
        bool any = false;
        foreach (UnitCost c in unit.costs)
        {
            if (c.amount <= 0) continue;
            if (any) sb.Append(", ");
            sb.Append(ResourceHudFormat.Amount(c.amount * count)).Append(' ').Append(c.resource);
            any = true;
        }

        if (!any) sb.Append("free");
        if (withLabel) sb.Append("\nNo queue fee. Time: ").Append(HalfTimeBuilds.FormatDuration(unit.productionSeconds * (double)count));
        return sb.ToString();
    }

    /// <summary>Troop add-button label (pure).</summary>
    public static string TroopConfirmLabel(UnitDefinition unit, int count) =>
        unit == null ? "NO TROOP AVAILABLE" : $"QUEUE {ResourceHudFormat.Amount(count)} × {unit.displayName.ToUpperInvariant()}";

    /// <summary>State line of the shown base's troops (pure apart from reading the queues).</summary>
    public static string TroopStatusLine(BaseController controller)
    {
        if (controller != null && !controller.IsPlayerOwned) return "NOT YOUR BASE";
        BaseUnitProduction line = UnitProductionRules.GetQueue(controller);
        BaseProductionQueue queue = ProductionQueueManager.GetQueue(controller);
        int pending = queue != null ? queue.PendingTroops() : 0;
        bool capacityWait = queue != null && queue.State == ProductionQueueState.AutomaticallyPaused && queue.PauseReason == ProductionPauseReason.GroupCapacity;
        if (line != null && line.Count > 0)
        {
            switch (line.State)
            {
                case BaseUnitProduction.ProductionState.WaitingForCapacity: capacityWait = true; break;
                case BaseUnitProduction.ProductionState.WaitingForGate: return "FINISHED: LEAVING THROUGH THE GATE";
                case BaseUnitProduction.ProductionState.WaitingForFormationSpace: return "FINISHED: WAITING FOR FORMATION SPACE";
                default: if (!capacityWait) return "PRODUCING"; break;
            }
        }

        if (capacityWait || (pending > 0 && queue.PauseReason == ProductionPauseReason.GroupCapacity))
            return TroopGroups.GroupLimit.HasValue
                ? "PAUSED: GROUP CAPACITY FULL - resumes automatically when a troop is lost or the Group Limit grows"
                : "PAUSED: NO GROUP LIMIT ON THIS MAP - troops wait until a Home Base defines one";
        if (pending > 0) return $"QUEUED: {ResourceHudFormat.Amount(pending)} troop{(pending == 1 ? string.Empty : "s")} waiting their turn";
        return "NO TROOPS QUEUED";
    }

    /// <summary>Half-Time button label for the item in production, Flak or troop (pure).</summary>
    public static string HalfTimeLabel(HalfTimeBuildQuote q) =>
        q.kind != ConstructionItemKind.None
            ? $"HALF TIME - {q.goldCost} GOLD ({HalfTimeBuilds.FormatDuration(q.remainingSeconds)} -> {HalfTimeBuilds.FormatDuration(q.newRemainingSeconds)})"
            : "HALF TIME - NOTHING IN PRODUCTION";

    /// <summary>Narrow docks: "HALF TIME - 2 GOLD" (the times are on the line above).</summary>
    public static string HalfTimeShortLabel(HalfTimeBuildQuote q) =>
        q.kind != ConstructionItemKind.None ? $"HALF TIME - {q.goldCost} GOLD" : "HALF TIME";

    /// <summary>Kept name (tests): the same label.</summary>
    public static string TroopHalfTimeLabel(HalfTimeBuildQuote q) => HalfTimeLabel(q);

    // ------------------------------------------------------------------ refresh

    /// <summary>Docks the window beside the menu panel and redraws it from the live queue. Tests call it directly.</summary>
    public void Refresh(BaseMenuView view) => Refresh(view, null, null);

    /// <summary>
    /// Same, with an explicit screen size and natural panel rectangle (tests). When <paramref name="view"/> is given
    /// the panel is told how much space to keep free on the left (BaseMenuView.ReservedLeftPixels).
    /// </summary>
    public void Refresh(BaseMenuView view, Vector2? screenOverride, Rect? panelOverride)
    {
        if (!IsOpen) return;
        if (shownBase == null) { Close(); return; }

        BaseProductionQueue queue = ProductionQueueManager.GetQueue(shownBase);
        ResourceManager resources = ResourceManager.Instance;
        bool owned = shownBase.IsPlayerOwned;
        int used = queue != null ? queue.UsedUnits : 0;
        int free = ProductionQueueRules.MaxUnits - used;
        quantity = Mathf.Clamp(quantity, 1, Mathf.Max(1, free));

        // Stale feedback: an action's message only stands while the queue is still in the state it produced.
        if (feedback != null && feedbackStateKey != StateKey(queue)) SetFeedback(null);

        bool troops = tab == Tab.Troops;
        foreach (GameObject go in flakElements) if (go.activeSelf == troops) go.SetActive(!troops);
        if (troopSection.gameObject.activeSelf != troops) troopSection.gameObject.SetActive(troops);
        SetTabStyle(FlakTabButton, !troops);
        SetTabStyle(TroopTabButton, troops);
        TitleText.text = "PRODUCTION QUEUE - " + shownBase.BaseName;

        Vector2 screen = screenOverride ?? (view != null ? view.ScreenSize : new Vector2(Screen.width, Screen.height));
        Rect natural = panelOverride ?? (view != null && view.IsShown ? view.NaturalPanelScreenRect : new Rect(screen.x * 0.5f, screen.y * 0.5f, 0f, 0f));
        Dock dock = ComputeDock(screen, natural, config != null ? Mathf.Max(MinWidth, config.windowWidth) : FullWidth);
        compactDock = dock.width < 380f;

        // A short screen lists fewer pending rows and drops the troop hint line, so the window always fits.
        bool shortScreen = screen.y < ShortScreenHeight;
        rowLimit = shortScreen ? ShortScreenRows : QueueRows;
        TroopInfoText.text = shortScreen ? string.Empty : "Troops are paid in full when added. No queue limit and no queue fee.";

        long gold = 0;
        if (resources != null && resources.IsInitialized) resources.TryGetBalance(ResourceType.Gold, out gold);
        if (troops) RefreshTroopPicker(owned);
        else RefreshFlakSelection(queue, owned, used, free, gold);
        RefreshShared(queue, owned, resources);

        int pendingFlaks = PendingFlaks(shownBase), pendingTroops = PendingTroopCount(shownBase);
        bool flakActive = queue != null && queue.HasActive && queue.ActiveType == ProductionType.Flak;
        bool troopActive = queue != null && queue.HasActive && queue.ActiveType == ProductionType.Troop;
        SetTabLabel(FlakTabButton, "FLAKS", pendingFlaks + (flakActive ? 1 : 0));
        SetTabLabel(TroopTabButton, "TROOPS", pendingTroops + (troopActive ? 1 : 0));
        if (!owned) { FeedbackText.text = "NOT YOUR BASE: capture it to produce here."; FeedbackText.color = Warning; }
        else if (!string.IsNullOrEmpty(feedback)) { FeedbackText.text = feedback; FeedbackText.color = feedbackIsSuccess ? Success : Warning; }
        else if (!troops && free <= 0) { FeedbackText.text = "QUEUE LIMIT REACHED: " + ProductionQueueRules.MaxUnits + " Flaks queued."; FeedbackText.color = Warning; }
        else FeedbackText.text = string.Empty;

        LastDock = dock;
        if (view != null) view.ReservedLeftPixels = dock.reserveLeft;
        Rect panelNow = panelOverride ?? (view != null && view.IsShown ? view.PanelScreenRect : natural);
        Layout(dock, screen, panelNow);

        // Still taller than the screen (e.g. 640x480): list fewer pending rows, down to none, then drop the troop hint
        // and capacity lines, until the window fits. The controls themselves always stay on screen.
        float maxHeight = screen.y - 2f * ScreenMargin;
        bool linesDropped = false;
        while (root.sizeDelta.y > maxHeight && (rowLimit > 0 || !linesDropped))
        {
            if (rowLimit > 0) rowLimit--;
            else { linesDropped = true; TroopInfoText.text = string.Empty; TroopCapacityText.text = string.Empty; }
            sharedKeyValid = false;
            RefreshShared(queue, owned, resources);
            Layout(dock, screen, panelNow);
        }
    }

    private void RefreshFlakSelection(BaseProductionQueue queue, bool owned, int used, int free, long gold)
    {
        CapacityText.text = $"{used} / {ProductionQueueRules.MaxUnits} Flaks";
        CapacityFill.rectTransform.anchorMax = new Vector2(Mathf.Clamp01(used / (float)ProductionQueueRules.MaxUnits), 1f);
        StatusText.text = StatusLine(shownBase, queue);
        StatusText.color = !owned || (queue != null && queue.State == ProductionQueueState.AutomaticallyPaused) ? Warning : Body;

        bool canQueue = owned && free > 0;
        refreshing = true;
        QuantitySlider.minValue = 1f;
        QuantitySlider.maxValue = Mathf.Max(2, free); // a one-value range still draws a usable bar; the value is clamped below
        QuantitySlider.SetValueWithoutNotify(quantity);
        QuantitySlider.interactable = canQueue && free > 1;
        refreshing = false;
        QuantityText.text = quantity.ToString();
        RangeText.text = free > 0 ? $"1 - {free} (free queue capacity)" : "queue full";
        FeeText.text = FeeLine(quantity, gold);
        FeeText.color = gold < ProductionQueueRules.QueueFee(quantity) ? Warning : Body;
        LimitText.text = owned ? LimitLine(ProductionQueueManager.NextFlakNumberForNewOrder(shownBase), quantity) ?? string.Empty : string.Empty;
        AddButtonText.text = ConfirmLabel(quantity);
        SetEnabled(AddButton, canQueue, confirm: true);
        SetEnabled(Minus1, canQueue && quantity > 1);
        SetEnabled(Plus1, canQueue && quantity < free);
    }

    /// <summary>The troops this base may produce (eligible at its base type, in the eligibility table's order).</summary>
    private void RebuildTroopChoices()
    {
        troopChoices.Clear();
        UnitEligibilityTable table = UnitEligibilityTable.Current;
        if (table != null && table.entries != null)
            foreach (UnitEligibilityTable.Entry e in table.entries)
                if (e != null && e.unit != null && UnitProductionRules.IsBaseTypeAllowed(shownBase, e.unit) && !troopChoices.Contains(e.unit))
                    troopChoices.Add(e.unit);
        if (selectedTroop == null || !troopChoices.Contains(selectedTroop)) selectedTroop = troopChoices.Count > 0 ? troopChoices[0] : null;
    }

    private void RefreshTroopPicker(bool owned)
    {
        RebuildTroopChoices();
        TroopStatusText.text = TroopStatusLine(shownBase);
        TroopStatusText.color = !owned || TroopStatusText.text.StartsWith("PAUSED", StringComparison.Ordinal) ? Warning : Body;
        TroopCapacityText.text = TroopCapacityLine();
        TroopPickIcon.sprite = selectedTroop != null ? selectedTroop.artwork : null;
        TroopPickIcon.enabled = TroopPickIcon.sprite != null;
        SetEnabled(TroopPrevButton, troopChoices.Count > 1);
        SetEnabled(TroopNextButton, troopChoices.Count > 1);

        int affordable = AffordableTroops;
        troopQuantity = Mathf.Clamp(troopQuantity, 1, affordable);
        UnitProductionQuote q = selectedTroop != null ? UnitProductionRules.Evaluate(shownBase, selectedTroop) : default;
        UnitProductionResult verdict = selectedTroop != null && ResourceManager.Instance != null
            ? ProductionQueueManager.EvaluateTroopAdd(shownBase, selectedTroop, troopQuantity, ResourceManager.Instance)
            : UnitProductionResult.NoDefinition;
        TroopPickText.text = selectedTroop == null ? "No troop can be produced at this base."
            : $"{selectedTroop.displayName}  ({troopChoices.IndexOf(selectedTroop) + 1} / {troopChoices.Count})";
        bool canAdd = owned && verdict == UnitProductionResult.Available;
        refreshing = true;
        TroopQuantitySlider.minValue = 1f;
        TroopQuantitySlider.maxValue = Mathf.Max(2, affordable);
        TroopQuantitySlider.SetValueWithoutNotify(troopQuantity);
        TroopQuantitySlider.interactable = owned && selectedTroop != null && affordable > 1;
        refreshing = false;
        TroopQuantityText.text = troopQuantity.ToString();
        if (selectedTroop == null) TroopCostText.text = string.Empty;
        else if (verdict == UnitProductionResult.Available) TroopCostText.text = TroopCostLine(selectedTroop, troopQuantity);
        else { q.status = verdict; TroopCostText.text = TroopCostLine(selectedTroop, troopQuantity) + "\n" + BaseMenuUnitProductionOption.StatusText(q); }
        TroopCostText.color = canAdd ? Body : Warning;
        TroopAddButtonText.text = TroopConfirmLabel(selectedTroop, troopQuantity);
        SetEnabled(TroopAddButton, canAdd, confirm: true);
        SetEnabled(TroopMinus, owned && troopQuantity > 1);
        SetEnabled(TroopPlus, owned && troopQuantity < affordable);
    }

    /// <summary>The item in production and the pending list; strings are rebuilt only when what they show changed.</summary>
    private void RefreshShared(BaseProductionQueue queue, bool owned, ResourceManager resources)
    {
        bool hasActive = ProductionQueueManager.TryGetActive(shownBase, out ProductionType type, out string label, out string token, out UnitDefinition unit);
        double remaining = 0.0;
        float progress = 0f;
        bool deploying = false;
        Sprite icon = null;
        if (hasActive && type == ProductionType.Troop)
        {
            BaseUnitProduction.Order o = TroopQueueAdapter.OrderOf(token);
            if (o != null) { remaining = o.RemainingSeconds; progress = o.Progress; deploying = o.IsFinished; }
            icon = unit != null ? unit.artwork : null;
        }
        else if (hasActive)
        {
            BaseFlakConstruction construction = BaseConstruction.GetConstructionQueue(shownBase);
            if (construction != null)
                foreach (BaseFlakConstruction.Order o in construction.Queue)
                    if (o.SlotId == token) { remaining = o.RemainingSeconds; progress = o.Progress; }
        }

        BaseFlakConstruction other = !hasActive ? BaseConstruction.GetConstructionQueue(shownBase) : null;
        BaseUnitProduction otherTroops = !hasActive ? UnitProductionRules.GetQueue(shownBase) : null;
        if (!hasActive && other != null && other.Current != null) { remaining = other.Current.RemainingSeconds; progress = other.Current.Progress; }
        else if (!hasActive && otherTroops != null && otherTroops.Current != null) { remaining = otherTroops.CurrentRemainingSeconds; progress = otherTroops.Current.Progress; }
        ActiveFill.rectTransform.anchorMax = new Vector2(progress, 1f);

        HalfTimeBuildQuote half = HalfTimeBuilds.Evaluate(shownBase, resources);
        int orderCount = queue != null ? queue.Orders.Count : 0;
        var key = new SharedKey
        {
            owned = owned, hasActive = hasActive, token = token, remainingCeil = (long)Math.Ceiling(remaining), deploying = deploying,
            orders = orderCount, flaks = PendingFlaks(shownBase), troops = PendingTroopCount(shownBase),
            state = queue != null ? (int)queue.State : -1, reason = queue != null ? (int)queue.PauseReason : -1,
            half = (int)half.status, halfCost = half.goldCost, gold = half.goldBalance,
            other = (other != null ? other.Count : 0) * 100000 + (otherTroops != null ? otherTroops.Count : 0), groups = TroopGroups.Occupied,
            rows = rowLimit + (compactDock ? 100 : 0),
        };
        if (sharedKeyValid && key.Same(sharedKey)) return;
        sharedKey = key;
        sharedKeyValid = true;

        CurrentIcon.sprite = icon;
        CurrentIcon.enabled = icon != null;
        if (hasActive && deploying) ActiveText.text = $"FINISHED: {label} - deploying";
        else if (hasActive) ActiveText.text = $"BUILDING: {label} - {HalfTimeBuilds.FormatDuration(remaining)} left";
        else if (other != null && other.Current != null)
            ActiveText.text = $"WAITING FOR EXISTING CONSTRUCTION: Flak #{other.Current.FlakNumber} - {FlakBuildOptionConfig.FormatRemaining(other.Current.RemainingSeconds)} left";
        else if (otherTroops != null && otherTroops.Current != null)
            ActiveText.text = $"WAITING FOR EXISTING PRODUCTION: {otherTroops.Current.Definition?.displayName} #{otherTroops.Current.Number}";
        else ActiveText.text = "Nothing in production.";
        HalfTimeText.text = compactDock ? HalfTimeShortLabel(half) : HalfTimeLabel(half);
        SetEnabled(HalfTimeButton, half.status == HalfTimeBuildResult.Available, confirm: true);
        SetEnabled(CurrentCancelButton, owned && hasActive && !deploying);

        int listed = 0, rest = 0, restItems = 0;
        int nextFlak = ProductionQueueManager.NextFlakNumberForNewOrder(shownBase);
        if (queue != null)
        {
            // First Flak number of the first pending Flak order: the next new-order number minus every pending Flak.
            nextFlak -= PendingFlaks(shownBase);
            bool capacityWait = queue.PauseReason == ProductionPauseReason.GroupCapacity || queue.State == ProductionQueueState.Running;
            foreach (ProductionOrder o in queue.Orders)
            {
                if (o.remaining <= 0) continue;
                bool waiting = o.type == ProductionType.Troop && capacityWait && TroopGroups.GroupLimit.HasValue && TroopGroups.AvailableFor(o.unit) <= 0;
                if (listed < rowLimit)
                {
                    rowTexts[listed].text = QueueRowLine(listed, o, nextFlak, waiting);
                    Sprite s = o.type == ProductionType.Troop && o.unit != null ? o.unit.artwork : null;
                    rowIcons[listed].sprite = s;
                    rowIcons[listed].enabled = s != null;
                    listed++;
                }
                else { restItems++; rest += o.remaining; }

                if (o.type == ProductionType.Flak) nextFlak += o.remaining;
            }
        }

        for (int i = listed; i < QueueRows; i++)
        {
            rowTexts[i].text = string.Empty;
            rowIcons[i].sprite = null;
            rowIcons[i].enabled = false;
        }

        QueueMoreText.text = restItems > 0 ? $"+{ResourceHudFormat.Amount(restItems)} more order{(restItems == 1 ? "" : "s")}, {ResourceHudFormat.Amount(rest)} unit{(rest == 1 ? "" : "s")}" : string.Empty;
        int flaks = PendingFlaks(shownBase), troops = PendingTroopCount(shownBase);
        QueuedText.text = flaks + troops > 0 ? "Waiting in queue: " + PendingSummary(flaks, troops) : "Nothing waiting in the queue.";
        SetEnabled(CancelButton, owned && flaks + troops > 0);
    }

    /// <summary>The selected tab is lit gold and not clickable; the other tab is an ordinary enabled button.</summary>
    private static void SetTabStyle(Button button, bool selected)
    {
        button.interactable = !selected;
        if (button.targetGraphic != null) button.targetGraphic.color = selected ? ConfirmColor : ButtonColor;
        Outline outline = button.GetComponent<Outline>();
        if (outline != null) outline.enabled = true;
        Text label = button.GetComponentInChildren<Text>();
        if (label != null) label.color = selected ? Gold : Body;
    }

    private void SetTabLabel(Button button, string name, int count)
    {
        ref int last = ref (button == FlakTabButton ? ref tabLabelFlak : ref tabLabelTroop);
        if (last == count) return;
        last = count;
        button.GetComponentInChildren<Text>().text = count > 0 ? $"{name} ({ResourceHudFormat.Amount(count)})" : name;
    }

    /// <summary>Positions every element top-down for the dock width; text boxes take their measured height.</summary>
    private void Layout(Dock dock, Vector2 screen, Rect panel)
    {
        float w = dock.width;
        bool small = w < 380f;
        float pad = small ? 12f : 16f, inner = w - 2f * pad, y = pad;
        int body = small ? 13 : 15;
        StatusText.fontSize = body; ActiveText.fontSize = body; QueuedText.fontSize = body;
        FeeText.fontSize = small ? 15 : 17;
        LimitText.fontSize = small ? 12 : 13;
        FeedbackText.fontSize = small ? 12 : 14;
        RangeText.fontSize = small ? 12 : 13;
        TitleText.resizeTextMaxSize = small ? 15 : 18;
        QuantityText.fontSize = small ? 24 : 30;

        float closeSize = small ? 28f : 32f;
        Place(TitleText.rectTransform, pad, y, inner - closeSize - Gap, closeSize);
        Place((RectTransform)CloseButton.transform, w - pad - closeSize, y, closeSize, closeSize);
        y += closeSize + Gap;

        float tabH = small ? 28f : 32f, tabW = (inner - Gap) * 0.5f;
        Place((RectTransform)FlakTabButton.transform, pad, y, tabW, tabH);
        Place((RectTransform)TroopTabButton.transform, pad + tabW + Gap, y, tabW, tabH);
        y += tabH + Gap;

        y = tab == Tab.Troops ? LayoutTroops(pad, y, inner, small) : LayoutFlaks(pad, y, inner, small);
        y = LayoutShared(pad, y + Gap * 2f, inner, small);

        if (!string.IsNullOrEmpty(FeedbackText.text))
        {
            y += Gap;
            y = PlaceMeasured(FeedbackText, pad, y, inner, 16f);
        }
        else Place(FeedbackText.rectTransform, pad, y, inner, 0f);

        y += pad;
        root.sizeDelta = new Vector2(w, Mathf.Ceil(y));

        // Vertical: top-aligned with the menu panel, always inside the screen margins.
        float h = root.sizeDelta.y;
        float top = panel.height > 0f ? panel.yMax : screen.y * 0.5f + h * 0.5f;
        top = Mathf.Clamp(top, Mathf.Min(screen.y - ScreenMargin, ScreenMargin + h), screen.y - ScreenMargin);
        root.anchoredPosition = new Vector2(Mathf.Round(dock.x), Mathf.Round(top));
    }

    /// <summary>The FLAKS tab: what to add.</summary>
    private float LayoutFlaks(float pad, float y, float inner, bool small)
    {
        Place(capacityBar, pad, y, inner, small ? 22f : 26f);
        y += (small ? 22f : 26f) + Gap;
        y = PlaceMeasured(StatusText, pad, y, inner, 18f) + Gap;

        // Selection: label + big number, then  [-] ====bar==== [+]  and the allowed range.
        float qtyH = small ? 32f : 40f;
        Place(SelectLabel.rectTransform, pad, y, inner * 0.6f, qtyH);
        Place(QuantityText.rectTransform, pad + inner * 0.4f, y, inner * 0.6f, qtyH);
        y += qtyH;
        float nudge = small ? 32f : 38f, barH = small ? 30f : 36f;
        Place((RectTransform)Minus1.transform, pad, y, nudge, barH);
        Place((RectTransform)QuantitySlider.transform, pad + nudge + Gap, y, inner - 2f * (nudge + Gap), barH);
        Place((RectTransform)Plus1.transform, pad + inner - nudge, y, nudge, barH);
        y += barH + 2f;
        Place(RangeText.rectTransform, pad, y, inner, 18f);
        y += 18f + Gap;
        y = PlaceMeasured(FeeText, pad, y, inner, 20f) + Gap;
        if (string.IsNullOrEmpty(LimitText.text)) Place(LimitText.rectTransform, pad, y, inner, 0f);
        else y = PlaceMeasured(LimitText, pad, y, inner, 16f) + Gap;
        float confirmH = small ? 40f : 48f;
        Place((RectTransform)AddButton.transform, pad, y, inner, confirmH);
        return y + confirmH;
    }

    /// <summary>The TROOPS tab: what to add (inside the troop section, which spans the window).</summary>
    private float LayoutTroops(float pad, float y, float inner, bool small)
    {
        Place(troopSection, 0f, 0f, inner + 2f * pad, 0f); // children are placed from the window's top-left corner
        int body = small ? 13 : 15;
        TroopStatusText.fontSize = body; TroopPickText.fontSize = body; TroopCostText.fontSize = small ? 13 : 15;
        TroopInfoText.fontSize = small ? 12 : 13; TroopCapacityText.fontSize = small ? 12 : 13;
        TroopQuantityText.fontSize = small ? 22 : 26;

        if (string.IsNullOrEmpty(TroopInfoText.text)) Place(TroopInfoText.rectTransform, pad, y, inner, 0f);
        else y = PlaceMeasured(TroopInfoText, pad, y, inner, 16f) + 2f;
        y = PlaceMeasured(TroopStatusText, pad, y, inner, 18f) + 2f;
        if (string.IsNullOrEmpty(TroopCapacityText.text)) { Place(TroopCapacityText.rectTransform, pad, y, inner, 0f); y += Gap; }
        else y = PlaceMeasured(TroopCapacityText, pad, y, inner, 16f) + Gap;

        float nudge = small ? 32f : 38f, pickH = small ? 40f : 48f;
        Place((RectTransform)TroopPrevButton.transform, pad, y + (pickH - nudge) * 0.5f, nudge, nudge);
        Place(TroopPickIcon.rectTransform, pad + nudge + Gap, y, pickH, pickH);
        float nameX = pad + nudge + Gap * 2f + pickH;
        Place(TroopPickText.rectTransform, nameX, y, inner - (nameX - pad) - nudge - Gap, pickH);
        Place((RectTransform)TroopNextButton.transform, pad + inner - nudge, y + (pickH - nudge) * 0.5f, nudge, nudge);
        y += pickH + Gap;

        float barH = small ? 30f : 36f, qtyW = small ? 54f : 64f;
        Place((RectTransform)TroopMinus.transform, pad, y, nudge, barH);
        Place((RectTransform)TroopQuantitySlider.transform, pad + nudge + Gap, y, inner - 2f * (nudge + Gap) - qtyW - Gap, barH);
        Place((RectTransform)TroopPlus.transform, pad + inner - nudge - qtyW - Gap, y, nudge, barH);
        Place(TroopQuantityText.rectTransform, pad + inner - qtyW, y, qtyW, barH);
        y += barH + Gap;
        y = PlaceMeasured(TroopCostText, pad, y, inner, 18f) + Gap;
        float confirmH = small ? 40f : 48f;
        Place((RectTransform)TroopAddButton.transform, pad, y, inner, confirmH);
        return y + confirmH;
    }

    /// <summary>In production (icon, line, bar, HALF TIME + CANCEL) and the pending list, under either tab.</summary>
    private float LayoutShared(float pad, float y, float inner, bool small)
    {
        float iconS = small ? 36f : 44f;
        bool icon = CurrentIcon.enabled;
        Place(CurrentIcon.rectTransform, pad, y, icon ? iconS : 0f, icon ? iconS : 0f);
        float textX = pad + (icon ? iconS + Gap : 0f), textW = inner - (textX - pad);
        float activeH = Mathf.Max(icon ? iconS : 20f, MeasureHeight(ActiveText, textW));
        Place(ActiveText.rectTransform, textX, y, textW, activeH);
        y += activeH + 2f;
        Place(activeBar, pad, y, inner, 8f);
        y += 8f + Gap;

        float buttonH = small ? 34f : 40f, cancelW = small ? 92f : 110f;
        Place((RectTransform)HalfTimeButton.transform, pad, y, inner - cancelW - Gap, buttonH);
        Place((RectTransform)CurrentCancelButton.transform, pad + inner - cancelW, y, cancelW, buttonH);
        y += buttonH + Gap * 2f;

        float rowIcon = small ? 22f : 28f;
        foreach (Text t in rowTexts) t.fontSize = small ? 12 : 14;
        for (int i = 0; i < QueueRows; i++)
        {
            bool shown = !string.IsNullOrEmpty(rowTexts[i].text);
            float rowW = inner - rowIcon - Gap;
            float rowH = shown ? Mathf.Max(rowIcon, MeasureHeight(rowTexts[i], rowW)) : 0f;
            Place(rowIcons[i].rectTransform, pad, y, rowIcon, shown ? rowIcon : 0f);
            Place(rowTexts[i].rectTransform, pad + rowIcon + Gap, y, rowW, rowH);
            if (shown) y += rowH + 2f;
        }

        QueueMoreText.fontSize = small ? 12 : 13;
        if (string.IsNullOrEmpty(QueueMoreText.text)) Place(QueueMoreText.rectTransform, pad, y, inner, 0f);
        else y = PlaceMeasured(QueueMoreText, pad, y, inner, 16f) + 2f;
        y += Gap;

        float pendW = small ? 124f : 150f, rowH2 = small ? 30f : 34f;
        float queuedW = inner - pendW - Gap;
        float queuedH = Mathf.Max(rowH2, MeasureHeight(QueuedText, queuedW));
        Place(QueuedText.rectTransform, pad, y, queuedW, queuedH);
        Place((RectTransform)CancelButton.transform, pad + inner - pendW, y, pendW, rowH2);
        return y + queuedH;
    }

    private float PlaceMeasured(Text text, float x, float y, float width, float minHeight)
    {
        float h = Mathf.Max(minHeight, MeasureHeight(text, width));
        Place(text.rectTransform, x, y, width, h);
        return y + h;
    }

    /// <summary>Height the text needs at <paramref name="width"/> (wrapping), in pixels, with a small safety margin.</summary>
    public static float MeasureHeight(Text text, float width)
    {
        if (string.IsNullOrEmpty(text.text)) return 0f;
        TextGenerationSettings settings = text.GetGenerationSettings(new Vector2(width, 0f));
        return Mathf.Ceil(text.cachedTextGeneratorForLayout.GetPreferredHeight(text.text, settings) / Mathf.Max(0.0001f, text.pixelsPerUnit)) + 2f;
    }

    /// <summary>
    /// Interactable state with an unmistakable look: enabled = lit fill, gold border, light text; disabled = dark fill,
    /// no border, dim text. A disabled Button never receives clicks (Button.interactable = false).
    /// </summary>
    private static void SetEnabled(Button button, bool enabled, bool confirm = false)
    {
        button.interactable = enabled;
        if (button.targetGraphic != null) button.targetGraphic.color = enabled ? (confirm ? ConfirmColor : ButtonColor) : DisabledButtonColor;
        Outline outline = button.GetComponent<Outline>();
        if (outline != null) outline.enabled = enabled;
        Text label = button.GetComponentInChildren<Text>();
        if (label != null) label.color = enabled ? (confirm ? Gold : Body) : DisabledTextColor;
    }

    // ------------------------------------------------------------------ uGUI helpers

    private static RectTransform NewRect(string name, Transform parent)
    {
        var go = new GameObject(name, typeof(RectTransform));
        go.layer = 5;
        var rect = (RectTransform)go.transform;
        rect.SetParent(parent, false);
        return rect;
    }

    /// <summary>Places a rect at (x, y) from the parent's top-left, in pixels.</summary>
    private static void Place(RectTransform rect, float x, float y, float w, float h)
    {
        rect.anchorMin = rect.anchorMax = new Vector2(0f, 1f);
        rect.pivot = new Vector2(0f, 1f);
        rect.anchoredPosition = new Vector2(x, -y);
        rect.sizeDelta = new Vector2(w, h);
    }

    private static void Stretch(RectTransform rect)
    {
        rect.anchorMin = Vector2.zero; rect.anchorMax = Vector2.one;
        rect.pivot = new Vector2(0.5f, 0.5f);
        rect.offsetMin = rect.offsetMax = Vector2.zero;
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

    private Button NewButton(string name, Transform parent, string label, UnityAction onClick, Color fillColor)
    {
        RectTransform rect = NewRect(name, parent);
        Image image = rect.gameObject.AddComponent<Image>();
        image.color = fillColor;
        Outline border = rect.gameObject.AddComponent<Outline>();
        border.effectColor = ButtonBorder;
        border.effectDistance = new Vector2(1f, -1f);
        Button button = rect.gameObject.AddComponent<Button>();
        button.targetGraphic = image;
        ColorBlock colors = button.colors;
        colors.normalColor = Color.white;
        colors.highlightedColor = new Color(1.35f, 1.35f, 1.35f, 1f);
        colors.pressedColor = new Color(0.75f, 0.75f, 0.75f, 1f);
        colors.selectedColor = Color.white;
        colors.disabledColor = Color.white; // the disabled look comes from SetEnabled (fill, border, text)
        colors.fadeDuration = 0.06f;
        button.colors = colors;
        if (onClick != null) button.onClick.AddListener(onClick);
        Text text = NewText("Label", rect, Body, FontStyle.Bold, TextAnchor.MiddleCenter, 15);
        text.text = label;
        text.resizeTextForBestFit = true; // narrow (compact) buttons shrink their label, never below 11 px
        text.resizeTextMinSize = 11;
        text.resizeTextMaxSize = 16;
        Stretch(text.rectTransform);
        return button;
    }
}
