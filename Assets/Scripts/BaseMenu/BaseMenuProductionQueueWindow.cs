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
/// ONE SHARED QUEUE (2026-12-12): Flaks and troops share one queue and one capacity of 300 items per base.
/// CONTEXTUAL "BUILD QUEUE: HOW OFTEN?" (2026-12-12 correction pass, after the user's reference video): there is NO
/// item picker any more. The window always works on ONE production item, given by how it was opened:
///   - clicking a troop box (Row 3+) or the Build Flak box (Box 2) while that item already has production on the base
///     opens the window for that item (a click on an item with no production still starts one, as before);
///   - Box 10 opens it for the CURRENT construction (the item in production, else the next item waiting, else the
///     item last produced or queued here this session) - "repeats the current construction X times".
///   1. the capacity bar shows the shared total ("65 / 300 QUEUED") and how it splits between Flaks and troops;
///   2. the item (icon, name), how many with one quantity bar ("45x"), 1 up to the FREE SHARED CAPACITY (300 minus what
///      is queued or in production) - never limited by what the player can pay for, because nothing is reserved;
///   3. the live Gold price (1 Gold per 10, rounded up) and OK / CANCEL / MAX (the free capacity); the item's own queue
///      state and CANCEL WAITING for its unstarted units (queue-fee share refunded);
///   4. below, always visible and visually separate: the ACTIVE BUILD ("IN PRODUCTION" header, a highlighted block with
///      icon, name, time left, progress and CANCEL ACTIVE BUILD, which opens the cancel prompt: 90% refund), then the
///      "WAITING IN QUEUE" list in queue order, each tagged FLAK or TROOP with its quantity and time and its own cancel
///      button (X), the total pending time, and one button that cancels every pending item (unstarted items refund their
///      queue-fee share; they paid no materials).
/// HALF TIME is NOT offered here (2026-12-12 correction): Half-Time Builds stay available for the item in production
/// through their own interface, Row 2 Box 9 (BaseMenuServiceOption, HalfTimeBuilds).
/// CLICK ROUTING (2026-12-12 correction): while a base has ANY production (an active build or waiting items), a click on
/// any troop box or on Build Flak opens this window for the clicked item instead of silently queueing it, so the active
/// build's cancellation is always one click away.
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

    private readonly ProductionQueueOptionConfig config;
    private readonly Font font;
    private readonly Dictionary<string, float> lastClick = new Dictionary<string, float>();

    private RectTransform root;
    private RectTransform capacityBar;
    private RectTransform activeBar;
    private RectTransform activePanel;
    private BaseController shownBase;
    /// <summary>Default quantity of a new Flak selection.</summary>
    public const int DefaultFlakQuantity = 10;
    private int quantity = DefaultFlakQuantity;
    /// <summary>The window's item: null = Flak, otherwise a troop type (meaningful while <see cref="hasItem"/>).</summary>
    private UnitDefinition selectedTroop;
    /// <summary>False when Box 10 opened the window on a base with nothing to repeat (no current or recent item).</summary>
    private bool hasItem = true;
    /// <summary>The item last produced or queued per base this session (Box 10's fallback context).</summary>
    private readonly Dictionary<BaseController, UnitDefinition> recentItem = new Dictionary<BaseController, UnitDefinition>();
    private readonly Image[] rowIcons = new Image[QueueRows];
    private readonly Text[] rowTexts = new Text[QueueRows];
    private readonly Button[] rowCancelButtons = new Button[QueueRows];
    private readonly int[] rowOrderIds = new int[QueueRows];
    private readonly int[] rowOrderRemaining = new int[QueueRows];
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
        public long remainingCeil;
        public int orders, flaks, troops, state, reason, other, groups, rows;
        public long orderSig;

        public bool Same(in SharedKey o) =>
            owned == o.owned && hasActive == o.hasActive && deploying == o.deploying && ReferenceEquals(token, o.token) &&
            remainingCeil == o.remainingCeil && orders == o.orders && flaks == o.flaks &&
            troops == o.troops && state == o.state && reason == o.reason && other == o.other && groups == o.groups && rows == o.rows &&
            orderSig == o.orderSig;
    }
    private int rowLimit = QueueRows;
    private bool compactDock;

    public RectTransform Root => root;
    public bool IsOpen => root != null && root.gameObject.activeSelf;
    public BaseController Base => shownBase;
    /// <summary>The selected number of items to queue (1..<see cref="MaxSelectable"/>).</summary>
    public int Quantity => quantity;
    public string Feedback => feedback;
    public Dock LastDock { get; private set; }

    public Text TitleText { get; private set; }
    public Button CloseButton { get; private set; }

    // Shared capacity (Flaks + troops)
    /// <summary>"65 / 300 QUEUED": the one shared capacity.</summary>
    public Text CapacityText { get; private set; }
    public Image CapacityFill { get; private set; }
    /// <summary>"Shared by Flaks and troops: 20 Flaks, 45 troops".</summary>
    public Text CapacityBreakdownText { get; private set; }
    public Text StatusText { get; private set; }
    /// <summary>Player-wide group usage (troops wait for group capacity).</summary>
    public Text GroupsText { get; private set; }

    // What to add: one picker for Flaks and troops
    public Image PickIcon { get; private set; }
    /// <summary>"FLAK (base turret)  1 / 12" or "PANZER IV  4 / 12".</summary>
    public Text PickText { get; private set; }
    public Text QuantityText { get; private set; }
    /// <summary>The quantity bar (whole numbers, 1..<see cref="MaxSelectable"/>).</summary>
    public Slider QuantitySlider { get; private set; }
    public Button Minus1 { get; private set; }
    public Button Plus1 { get; private set; }
    public Text RangeText { get; private set; }
    /// <summary>Flak: the queue fee; troop: the full price paid now.</summary>
    public Text CostText { get; private set; }
    /// <summary>Flak: the 28-position warning; troop: the refusal reason, if any.</summary>
    public Text LimitText { get; private set; }
    /// <summary>Confirms the selection: adds one order of <see cref="Quantity"/> of the selected item to the shared queue.</summary>
    /// <summary>OK: queues the selected quantity of the window's item.</summary>
    public Button AddButton { get; private set; }
    public Text AddButtonText { get; private set; }
    /// <summary>CANCEL (reference layout): closes the window, nothing is queued.</summary>
    public Button CancelWindowButton { get; private set; }
    /// <summary>MAX: selects the whole free shared capacity (its label shows the number).</summary>
    public Button MaxButton { get; private set; }
    public Text MaxButtonText { get; private set; }
    /// <summary>The window item's own queue state ("Wespe: 1 in production, 44 waiting").</summary>
    public Text ItemStateText { get; private set; }
    /// <summary>Cancels every unstarted unit of the window's item.</summary>
    public Button CancelItemButton { get; private set; }
    public Text CancelItemButtonText { get; private set; }
    /// <summary>True while the window works on an item (false: Box 10 found nothing to repeat).</summary>
    public bool HasItem => hasItem;
    /// <summary>Kept name: the Flak queue-fee line is the cost line.</summary>
    public Text FeeText => CostText;
    /// <summary>The selected troop type, or null while Flak is selected.</summary>
    public UnitDefinition SelectedTroop => selectedTroop;
    public bool IsFlakSelected => hasItem && selectedTroop == null;

    // Shared: the active build + the waiting entries (two visually separate sections)
    /// <summary>"IN PRODUCTION" - the header of the active-build block.</summary>
    public Text ActiveHeaderText { get; private set; }
    /// <summary>The highlighted background of the active-build block (waiting rows have none).</summary>
    public Image ActivePanel { get; private set; }
    public Image CurrentIcon { get; private set; }
    /// <summary>The item in production ("BUILDING: Flak #5 - 2m 10s left").</summary>
    public Text ActiveText { get; private set; }
    public Image ActiveFill { get; private set; }
    /// <summary>CANCEL ACTIVE BUILD: opens the cancel prompt for the item in production (90% refund).</summary>
    public Button CurrentCancelButton { get; private set; }
    public Text CurrentCancelText { get; private set; }
    /// <summary>"WAITING IN QUEUE (n)" - the header of the pending list.</summary>
    public Text WaitingHeaderText { get; private set; }
    public IReadOnlyList<Image> QueueRowIcons => rowIcons;
    public IReadOnlyList<Text> QueueRowTexts => rowTexts;
    public Text QueueMoreText { get; private set; }
    /// <summary>"Waiting in queue: 12 Flaks, 3 troops".</summary>
    public Text QueuedText { get; private set; }
    /// <summary>Cancels every PENDING item (unstarted Flaks and troops); the item in production continues.</summary>
    public Button CancelButton { get; private set; }
    public Text FeedbackText { get; private set; }

    /// <summary>Per pending row: removes that order's unstarted items (ProductionQueueManager.RemoveOrder, existing refunds).</summary>
    public IReadOnlyList<Button> QueueRowCancelButtons => rowCancelButtons;
    /// <summary>Order ID shown on each pending row (0 when the row is empty).</summary>
    public IReadOnlyList<int> QueueRowOrderIds => rowOrderIds;

    /// <summary>Results of the last actions (tests).</summary>
    public ProductionQueueOperation LastOperation { get; private set; }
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

        // The one shared capacity
        capacityBar = NewRect("Capacity Bar", root);
        capacityBar.gameObject.AddComponent<Image>().color = BarBack;
        RectTransform fill = NewRect("Fill", capacityBar);
        fill.anchorMin = Vector2.zero; fill.anchorMax = new Vector2(0f, 1f); fill.offsetMin = fill.offsetMax = Vector2.zero;
        CapacityFill = fill.gameObject.AddComponent<Image>();
        CapacityFill.color = BarFill;
        CapacityText = NewText("Capacity", capacityBar, Body, FontStyle.Bold, TextAnchor.MiddleCenter, 15);
        Stretch(CapacityText.rectTransform);
        CapacityBreakdownText = NewText("Capacity Breakdown", root, Muted, FontStyle.Normal, TextAnchor.UpperLeft, 13);
        StatusText = NewText("Status", root, Body, FontStyle.Bold, TextAnchor.UpperLeft, 15);
        GroupsText = NewText("Groups", root, Muted, FontStyle.Normal, TextAnchor.UpperLeft, 13);

        // The window's item (no picker: it comes from the box that opened the window) and one quantity bar
        PickIcon = NewIcon("Item Icon", root);
        PickText = NewText("Item", root, Gold, FontStyle.Bold, TextAnchor.MiddleLeft, 15);
        QuantityText = NewText("Quantity", root, Gold, FontStyle.Bold, TextAnchor.MiddleRight, 26);
        Minus1 = NewButton("Minus 1", root, "-", () => Step(-1), ButtonColor);
        QuantitySlider = NewSlider("Quantity Bar", root, v => SetQuantity(v));
        Plus1 = NewButton("Plus 1", root, "+", () => Step(1), ButtonColor);
        RangeText = NewText("Range", root, Muted, FontStyle.Normal, TextAnchor.MiddleCenter, 13);
        CostText = NewText("Cost", root, Body, FontStyle.Bold, TextAnchor.UpperLeft, 15);
        LimitText = NewText("Limit", root, Warning, FontStyle.Normal, TextAnchor.UpperLeft, 13);
        ItemStateText = NewText("Item State", root, Body, FontStyle.Normal, TextAnchor.MiddleLeft, 14);
        CancelItemButton = NewButton("Cancel Item Waiting", root, "CANCEL WAITING", () => Guarded("cancel-item", CancelItemWaiting), DangerColor);
        CancelItemButtonText = CancelItemButton.GetComponentInChildren<Text>();
        AddButton = NewButton("Confirm", root, "OK", () => Guarded("add", AddSelected), ConfirmColor);
        AddButtonText = AddButton.GetComponentInChildren<Text>();
        AddButtonText.resizeTextMaxSize = 18;
        CancelWindowButton = NewButton("Cancel Window", root, "CANCEL", () => Close(), ButtonColor);
        MaxButton = NewButton("Max", root, ProductionQueueRules.MaxUnits.ToString(), () => SetQuantity(MaxSelectable), ButtonColor);
        MaxButtonText = MaxButton.GetComponentInChildren<Text>();

        // Shared: the ACTIVE build (highlighted block) and the WAITING items (plain rows), visually separate
        activePanel = NewRect("Active Build Panel", root);
        ActivePanel = activePanel.gameObject.AddComponent<Image>();
        ActivePanel.color = ActivePanelColor;
        ActivePanel.raycastTarget = false;
        Outline activeFrame = activePanel.gameObject.AddComponent<Outline>();
        activeFrame.effectColor = new Color(Gold.r, Gold.g, Gold.b, 0.85f);
        activeFrame.effectDistance = new Vector2(1.5f, -1.5f);
        ActiveHeaderText = NewText("Active Header", root, Gold, FontStyle.Bold, TextAnchor.MiddleLeft, 14);
        ActiveHeaderText.text = ActiveHeaderLabel;
        CurrentIcon = NewIcon("Current Icon", root);
        ActiveText = NewText("Active", root, Body, FontStyle.Bold, TextAnchor.MiddleLeft, 15);
        activeBar = NewRect("Active Bar", root);
        activeBar.gameObject.AddComponent<Image>().color = BarBack;
        RectTransform activeFill = NewRect("Fill", activeBar);
        activeFill.anchorMin = Vector2.zero; activeFill.anchorMax = new Vector2(0f, 1f); activeFill.offsetMin = activeFill.offsetMax = Vector2.zero;
        ActiveFill = activeFill.gameObject.AddComponent<Image>();
        ActiveFill.color = BarFill;
        CurrentCancelButton = NewButton("Cancel Current", root, CancelActiveLabel, () => Guarded("cancel-current", CancelCurrent), DangerColor);
        CurrentCancelText = CurrentCancelButton.GetComponentInChildren<Text>();
        // Two lines fit the side-by-side button ("CANCEL ACTIVE BUILD" never clipped): best fit within 9-14 px.
        CurrentCancelText.resizeTextForBestFit = true;
        CurrentCancelText.resizeTextMinSize = 9;
        CurrentCancelText.resizeTextMaxSize = 14;
        CurrentCancelText.horizontalOverflow = HorizontalWrapMode.Wrap;
        WaitingHeaderText = NewText("Waiting Header", root, Muted, FontStyle.Bold, TextAnchor.MiddleLeft, 14);
        for (int i = 0; i < QueueRows; i++)
        {
            int row = i;
            rowIcons[i] = NewIcon("Queue Row Icon " + (i + 1), root);
            rowTexts[i] = NewText("Queue Row " + (i + 1), root, Body, FontStyle.Normal, TextAnchor.MiddleLeft, 14);
            rowCancelButtons[i] = NewButton("Queue Row Cancel " + (i + 1), root, "X", () => Guarded("row-cancel-" + row, () => CancelRow(row)), DangerColor);
        }

        QueueMoreText = NewText("Queue More", root, Muted, FontStyle.Normal, TextAnchor.UpperLeft, 13);
        QueuedText = NewText("Queued", root, Body, FontStyle.Normal, TextAnchor.MiddleLeft, 15);
        CancelButton = NewButton("Cancel Queued", root, "CANCEL ALL PENDING", () => Guarded("cancel", CancelQueued), ButtonColor);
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

    /// <summary>
    /// Box 10: opens the window for <paramref name="controller"/> on its CURRENT construction (<see cref="TryGetContextItem"/>)
    /// and keeps the menu open while it is shown. With nothing to repeat the window opens without an item and says how
    /// to start one.
    /// </summary>
    public void Open(BaseController controller)
    {
        UnitDefinition recent = null;
        bool remembered = controller != null && recentItem.TryGetValue(controller, out recent);
        bool found = TryGetContextItem(controller, remembered, recent, out UnitDefinition item);
        OpenInternal(controller, found, item);
    }

    /// <summary>
    /// Opens the window for one production item of <paramref name="controller"/>: Flaks when <paramref name="troop"/> is
    /// null, otherwise that troop (the Box 2 / Row 3 click on an item that already has production there).
    /// </summary>
    public void OpenFor(BaseController controller, UnitDefinition troop) => OpenInternal(controller, true, troop);

    /// <summary>Records the item last produced or queued on <paramref name="controller"/> (Box 10's fallback context).</summary>
    public void Remember(BaseController controller, UnitDefinition troopOrNullForFlak)
    {
        if (controller != null) recentItem[controller] = troopOrNullForFlak;
    }

    /// <summary>
    /// The CURRENT construction of a base (pure apart from reading the queue): the item in production; else the first
    /// item waiting in the queue; else the remembered item. Null unit = Flak. False when there is nothing to repeat.
    /// </summary>
    public static bool TryGetContextItem(BaseController controller, bool hasRemembered, UnitDefinition remembered, out UnitDefinition item)
    {
        item = null;
        if (controller == null) return false;
        if (ProductionQueueManager.TryGetActiveItem(controller, out item)) return true;
        BaseProductionQueue queue = ProductionQueueManager.GetQueue(controller);
        if (queue != null)
            foreach (ProductionOrder o in queue.Orders)
                if (o.remaining > 0 && (o.type == ProductionType.Flak || o.unit != null)) { item = o.type == ProductionType.Flak ? null : o.unit; return true; }
        item = remembered;
        return hasRemembered;
    }

    private void OpenInternal(BaseController controller, bool found, UnitDefinition item)
    {
        if (root == null) return;
        bool sameContext = ReferenceEquals(shownBase, controller) && hasItem == found && ReferenceEquals(selectedTroop, item);
        if (!sameContext)
        {
            SetFeedback(null);
            sharedKeyValid = false;
            quantity = DefaultFlakQuantity;
        }

        hasItem = found;
        selectedTroop = found ? item : null;
        if (found) Remember(controller, item);
        shownBase = controller;
        root.gameObject.SetActive(true);
        root.SetAsLastSibling();
        BaseMenuCancelPrompt.Current?.BringToFront(); // an open cancel prompt stays above the window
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

    /// <summary>Free SHARED capacity of the shown base: 300 minus every Flak and troop queued or in production.</summary>
    public int FreeCapacity => shownBase != null ? Mathf.Max(0, ProductionQueueRules.MaxUnits - ProductionQueueManager.UsedUnits(shownBase)) : ProductionQueueRules.MaxUnits;

    /// <summary>
    /// Most items the window may add: the FREE SHARED CAPACITY (300 minus every Flak and troop queued or in production),
    /// at least 1 so the bar stays usable (the add itself is refused when nothing fits). Never limited by resources:
    /// nothing is reserved, each item pays when it starts. The same limit the backend enforces (ProductionQueueRules.MaxUnits).
    /// </summary>
    public int MaxSelectable => Mathf.Max(1, FreeCapacity);

    /// <summary>Selects <paramref name="value"/> items, clamped to 1..<see cref="MaxSelectable"/>.</summary>
    public void SetQuantity(int value)
    {
        quantity = Mathf.Clamp(value, 1, MaxSelectable);
        Refresh(BaseMenuView.Instance);
    }

    /// <summary>Changes the selected quantity by <paramref name="delta"/>, clamped to 1..<see cref="MaxSelectable"/>.</summary>
    public void Step(int delta) => SetQuantity(quantity + delta);

    /// <summary>Makes Flak the window's item (tests; a Box 2 click uses <see cref="OpenFor"/>).</summary>
    public void SelectFlak() => Select(null);

    /// <summary>Makes <paramref name="definition"/> the window's item when this base may queue it (otherwise nothing changes).</summary>
    public void SelectTroop(UnitDefinition definition)
    {
        if (definition == null || shownBase == null || !ProductionQueueRules.UsesSharedQueue(definition) ||
            !UnitProductionRules.IsBaseTypeAllowed(shownBase, definition)) return;
        Select(definition);
    }

    private void Select(UnitDefinition troopOrFlak)
    {
        if (hasItem && ReferenceEquals(selectedTroop, troopOrFlak)) { Refresh(BaseMenuView.Instance); return; }
        hasItem = true;
        selectedTroop = troopOrFlak;
        Remember(shownBase, troopOrFlak);
        quantity = Mathf.Clamp(DefaultFlakQuantity, 1, MaxSelectable);
        SetFeedback(null);
        Refresh(BaseMenuView.Instance);
    }

    /// <summary>OK: queues the selected quantity of the window's item, paying only the queue fee (1 Gold per 10, rounded up).</summary>
    private void AddSelected()
    {
        if (shownBase == null || !hasItem)
        {
            // Nothing to repeat yet (contextual window): an explicit refusal, never a stale or default "Accepted".
            LastOperation = new ProductionQueueOperation { result = ProductionQueueResult.TypeUnavailable };
            SetFeedback(NoItemText, false);
            return;
        }

        int ordered = quantity;
        string name = selectedTroop == null ? $"Flak{(ordered == 1 ? string.Empty : "s")}" : "× " + selectedTroop.displayName;
        LastOperation = ProductionQueueManager.QueueItem(shownBase, selectedTroop, ordered, ResourceManager.Instance, ProductionQueueManager.UsedUnits(shownBase));
        if (LastOperation.Succeeded) Remember(shownBase, selectedTroop);
        if (selectedTroop != null && !LastOperation.Succeeded && LastOperation.result == ProductionQueueResult.TroopRefused)
            SetFeedback("Not queued: " + BaseMenuUnitProductionOption.StatusText(TroopQuote(LastOperation.troopStatus)));
        else
            SetFeedback(Describe(LastOperation, $"Queued {ordered} {name}") + (LastOperation.Succeeded ? " Materials are paid as each one starts." : string.Empty),
                LastOperation.Succeeded);
        quantity = Mathf.Clamp(quantity, 1, MaxSelectable);
    }

    private UnitProductionQuote TroopQuote(UnitProductionResult status)
    {
        UnitProductionQuote q = UnitProductionRules.Evaluate(shownBase, selectedTroop);
        q.status = status;
        return q;
    }

    /// <summary>CANCEL WAITING: removes every unstarted unit of the window's item (queue-fee shares refunded).</summary>
    private void CancelItemWaiting()
    {
        if (shownBase == null || !hasItem) return;
        int waiting = ProductionQueueManager.PendingOf(shownBase, selectedTroop);
        LastOperation = ProductionQueueManager.CancelPendingOf(shownBase, selectedTroop);
        if (selectedTroop != null) LastTroopsCancelled = LastOperation.Succeeded ? waiting : 0;
        SetFeedback(Describe(LastOperation, $"Cancelled {ResourceHudFormat.Amount(waiting)} waiting {ItemName(selectedTroop, waiting)}"), LastOperation.Succeeded);
    }

    /// <summary>"Flak" / "Flaks" or the troop's name (pure).</summary>
    public static string ItemName(UnitDefinition troop, int count) =>
        troop == null ? (count == 1 ? "Flak" : "Flaks") : troop.displayName;

    /// <summary>The X of pending row <paramref name="row"/>: removes that order's unstarted items with the existing refunds.</summary>
    private void CancelRow(int row)
    {
        if (shownBase == null || row < 0 || row >= QueueRows || rowOrderIds[row] == 0) return;
        BaseProductionQueue queue = ProductionQueueManager.GetQueue(shownBase);
        ProductionOrder order = queue != null ? queue.Find(rowOrderIds[row]) : null;
        if (order == null) { SetFeedback("The queue changed; nothing was done."); return; }
        string what = order.type == ProductionType.Troop
            ? $"{ResourceHudFormat.Amount(order.remaining)} × {(order.unit != null ? order.unit.displayName : "troop")}"
            : $"{ResourceHudFormat.Amount(order.remaining)} Flak{(order.remaining == 1 ? string.Empty : "s")}";
        LastOperation = ProductionQueueManager.RemoveOrder(shownBase, rowOrderIds[row], rowOrderRemaining[row]);
        SetFeedback(Describe(LastOperation, "Cancelled " + what), LastOperation.Succeeded);
    }

    private void CancelQueued()
    {
        if (shownBase == null) return;
        int flaks = PendingFlaks(shownBase), troops = PendingTroopCount(shownBase);
        LastOperation = ProductionQueueManager.CancelQueued(shownBase);
        LastTroopsCancelled = LastOperation.Succeeded ? troops : 0;
        SetFeedback(Describe(LastOperation, "Cancelled " + PendingSummary(flaks, troops)), LastOperation.Succeeded);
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
            case ProductionQueueResult.QueueLimitReached:
                text = "QUEUE LIMIT REACHED: Flaks and troops share one queue of at most " + ProductionQueueRules.MaxUnits + " items per base."; break;
            case ProductionQueueResult.InsufficientGold: text = "INSUFFICIENT GOLD for the queue fee."; break;
            case ProductionQueueResult.NotOwned: text = "NOT YOUR BASE."; break;
            case ProductionQueueResult.TypeUnavailable: text = "Troops are queued from their own box or from Box 10 on the current troop."; break;
            case ProductionQueueResult.SpendFailed: text = "The Gold payment failed; nothing was queued."; break;
            case ProductionQueueResult.ExcludedFromQueue: text = "This unit is produced directly at the base, not through the shared queue."; break;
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

    /// <summary>Gold price line (pure): the fee for the selection, the Gold available and the 1-per-10 rule.</summary>
    public static string FeeLine(int quantity, long gold, bool materialsNote = true) =>
        $"Gold price: {ResourceHudFormat.Amount(ProductionQueueRules.QueueFee(quantity))} (you have {ResourceHudFormat.Amount(gold)}) - 1 per {ProductionQueueRules.UnitsPerGold}, rounded up" +
        (materialsNote ? "\nMaterials are paid as each one starts." : string.Empty);

    /// <summary>"45x" (pure): the quantity as the reference window shows it.</summary>
    public static string QuantityLine(int quantity) => quantity + "x";

    /// <summary>The window item's own queue state (pure apart from reading the queue): "Wespe: 1 in production, 44 waiting".</summary>
    public static string ItemStateLine(BaseController controller, UnitDefinition troop)
    {
        bool active = ProductionQueueManager.IsActiveItem(controller, troop);
        int waiting = ProductionQueueManager.PendingOf(controller, troop);
        string name = troop == null ? "Flak" : troop.displayName;
        if (!active && waiting == 0) return name + ": nothing queued";
        var parts = new List<string>(2);
        if (active) parts.Add("1 in production");
        if (waiting > 0) parts.Add($"{ResourceHudFormat.Amount(waiting)} waiting");
        return name + ": " + string.Join(", ", parts);
    }

    /// <summary>Per-troop price, paid when each one starts (pure): "Each (paid when it starts): 650,000 Iron, ...".</summary>
    public static string TroopUnitCostLine(UnitDefinition unit) => unit == null ? string.Empty : "Each (paid when it starts): " + TroopCostLine(unit, 1, false);

    /// <summary>Player-wide group usage line (pure apart from reading TroopGroups).</summary>
    public static string TroopCapacityLine()
    {
        int? limit = TroopGroups.GroupLimit;
        if (!limit.HasValue) return "No Group Limit on this map: queued troops wait.";
        return $"Groups in use: {TroopGroups.GroupsInUse} / {limit.Value} - {ResourceHudFormat.Amount(TroopGroups.TroopCount)} troops deployed, " +
               $"{ResourceHudFormat.Amount(TroopGroups.ReservedCount)} in production";
    }

    // ------------------------------------------------------------------ queue texts (pure)

    /// <summary>Capacity bar text (pure): "65 / 300 QUEUED".</summary>
    public static string CapacityLine(int used) => $"{used} / {ProductionQueueRules.MaxUnits} QUEUED";

    /// <summary>
    /// Under the bar (pure): "Flaks and troops share this capacity: 20 Flaks, 45 troops" - each count includes the
    /// item in production of that kind.
    /// </summary>
    public static string BreakdownLine(int flaks, int troops) =>
        $"Flaks and troops share this capacity: {ResourceHudFormat.Amount(flaks)} Flak{(flaks == 1 ? string.Empty : "s")}, " +
        $"{ResourceHudFormat.Amount(troops)} troop{(troops == 1 ? string.Empty : "s")}";

    /// <summary>Item label (pure): "BUILD QUEUE: HOW OFTEN?" over the item's name.</summary>
    public static string ItemLine(UnitDefinition troop) =>
        "BUILD QUEUE: HOW OFTEN?\n" + (troop == null ? "FLAK (base turret)" : troop.displayName);

    /// <summary>Box 10 on a base with nothing to repeat (pure).</summary>
    public const string NoItemText = "Nothing to repeat yet: click a troop or Build Flak to start one, then queue more of it here.";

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
        var sb = new StringBuilder(withLabel ? "Materials (paid as each starts): " : string.Empty);
        bool any = false;
        foreach (UnitCost c in unit.costs)
        {
            if (c.amount <= 0) continue;
            if (any) sb.Append(", ");
            sb.Append(ResourceHudFormat.Amount(c.amount * count)).Append(' ').Append(c.resource);
            any = true;
        }

        if (!any) sb.Append("free");
        if (withLabel) sb.Append("\nTime: ").Append(HalfTimeBuilds.FormatDuration(unit.productionSeconds * (double)count));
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

    /// <summary>Header of the active-build block.</summary>
    public const string ActiveHeaderLabel = "IN PRODUCTION";
    /// <summary>The active build's cancel button.</summary>
    public const string CancelActiveLabel = "CANCEL ACTIVE BUILD";
    /// <summary>Background of the active-build block (the waiting rows have none, so the two read as separate).</summary>
    public static readonly Color ActivePanelColor = new Color(0.30f, 0.24f, 0.10f, 0.85f);

    /// <summary>"WAITING IN QUEUE (12)" / "WAITING IN QUEUE: nothing" (pure).</summary>
    public static string WaitingHeaderLine(int pendingItems) =>
        pendingItems > 0 ? $"WAITING IN QUEUE ({ResourceHudFormat.Amount(pendingItems)})" : "WAITING IN QUEUE: nothing";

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
        if (hasItem && selectedTroop != null && !UnitProductionRules.IsBaseTypeAllowed(shownBase, selectedTroop)) hasItem = false;
        quantity = Mathf.Clamp(quantity, 1, MaxSelectable);

        // Stale feedback: an action's message only stands while the queue is still in the state it produced.
        if (feedback != null && feedbackStateKey != StateKey(queue)) SetFeedback(null);
        TitleText.text = "BUILD QUEUE - " + shownBase.BaseName;

        Vector2 screen = screenOverride ?? (view != null ? view.ScreenSize : new Vector2(Screen.width, Screen.height));
        Rect natural = panelOverride ?? (view != null && view.IsShown ? view.NaturalPanelScreenRect : new Rect(screen.x * 0.5f, screen.y * 0.5f, 0f, 0f));
        Dock dock = ComputeDock(screen, natural, config != null ? Mathf.Max(MinWidth, config.windowWidth) : FullWidth);
        compactDock = dock.width < 380f;

        // A short screen lists fewer pending rows, so the window always fits.
        bool shortScreen = screen.y < ShortScreenHeight;
        rowLimit = shortScreen ? ShortScreenRows : QueueRows;

        long gold = 0;
        if (resources != null && resources.IsInitialized) resources.TryGetBalance(ResourceType.Gold, out gold);
        RefreshCapacity(queue, owned, used);
        RefreshSelection(owned, free, gold);
        RefreshShared(queue, owned, resources);

        if (!owned) { FeedbackText.text = "NOT YOUR BASE: capture it to produce here."; FeedbackText.color = Warning; }
        else if (!string.IsNullOrEmpty(feedback)) { FeedbackText.text = feedback; FeedbackText.color = feedbackIsSuccess ? Success : Warning; }
        else if (free <= 0)
        {
            FeedbackText.text = "QUEUE FULL: " + ProductionQueueRules.MaxUnits + " / " + ProductionQueueRules.MaxUnits +
                                " Flaks and troops queued. Cancel items or wait for production to free places.";
            FeedbackText.color = Warning;
        }
        else FeedbackText.text = string.Empty;

        LastDock = dock;
        if (view != null) view.ReservedLeftPixels = dock.reserveLeft;
        Rect panelNow = panelOverride ?? (view != null && view.IsShown ? view.PanelScreenRect : natural);
        Layout(dock, screen, panelNow);

        // Still taller than the screen (e.g. 640x480): list fewer pending rows, down to none, then drop the group and
        // breakdown lines, then (2026-12-12, contextual window) the troop's per-unit price line, the range text and the
        // Gold-price explanation, until the window fits. The controls themselves always stay on screen.
        float maxHeight = screen.y - 2f * ScreenMargin;
        int dropped = 0;
        const int Droppable = 4;
        while (root.sizeDelta.y > maxHeight && (rowLimit > 0 || dropped < Droppable))
        {
            if (rowLimit > 0) rowLimit--;
            else
            {
                switch (dropped++)
                {
                    case 0: GroupsText.text = string.Empty; CapacityBreakdownText.text = string.Empty; break;
                    case 1: LimitText.text = string.Empty; break;
                    case 2: RangeText.text = string.Empty; break;
                    default:
                        if (hasItem) CostText.text = $"Gold price: {ResourceHudFormat.Amount(ProductionQueueRules.QueueFee(quantity))} (you have {ResourceHudFormat.Amount(gold)})";
                        break;
                }
            }

            sharedKeyValid = false;
            RefreshShared(queue, owned, resources);
            if (dropped > 0) { GroupsText.text = string.Empty; CapacityBreakdownText.text = string.Empty; }
            Layout(dock, screen, panelNow);
        }

        // Last resort (2026-12-12, e.g. a 160-pixel dock at 640x480): still taller than the screen with every optional
        // line dropped - compress the whole window uniformly so EVERY control (OK, CANCEL, MAX, the cancels and
        // CANCEL ALL PENDING at the bottom) stays on screen and clickable (UI raycasts follow the scale). Nothing is
        // removed; 1 (no change) whenever the window fits, e.g. at 720p and above.
        FitScale = root.sizeDelta.y > maxHeight ? maxHeight / root.sizeDelta.y : 1f;
        root.localScale = new Vector3(FitScale, FitScale, 1f);
        if (FitScale < 1f) root.anchoredPosition = new Vector2(root.anchoredPosition.x, Mathf.Round(screen.y - ScreenMargin));
    }

    /// <summary>Uniform scale applied to the window so it fits the screen (1 = natural size; below 1 only on tiny screens).</summary>
    public float FitScale { get; private set; } = 1f;

    /// <summary>The one shared capacity: bar, totals per kind, the queue state and the group usage.</summary>
    private void RefreshCapacity(BaseProductionQueue queue, bool owned, int used)
    {
        CapacityText.text = CapacityLine(used);
        CapacityFill.rectTransform.anchorMax = new Vector2(Mathf.Clamp01(used / (float)ProductionQueueRules.MaxUnits), 1f);
        CapacityFill.color = used >= ProductionQueueRules.MaxUnits ? Warning : BarFill;
        CapacityBreakdownText.text = BreakdownLine(queue != null ? queue.UsedFlakUnits : 0, queue != null ? queue.UsedTroopUnits : 0);
        StatusText.text = StatusLine(shownBase, queue);
        StatusText.color = !owned || (queue != null && queue.State == ProductionQueueState.AutomaticallyPaused) ? Warning : Body;
        GroupsText.text = TroopCapacityLine();
    }

    private Sprite flakArtwork;
    private bool flakArtworkLoaded;

    /// <summary>The Row 1 Box 2 (Build Flak) artwork, shown for the Flak item; null when it is not configured.</summary>
    private Sprite FlakArtwork
    {
        get
        {
            if (!flakArtworkLoaded)
            {
                flakArtworkLoaded = true;
                FlakBuildOptionConfig flak = Resources.Load<FlakBuildOptionConfig>(FlakBuildOptionConfig.ResourcePath);
                flakArtwork = flak != null ? flak.artwork : null;
            }

            return flakArtwork;
        }
    }

    /// <summary>The window's item, the quantity bar ("45x"), the live Gold price, OK / CANCEL / MAX and the item's queue state.</summary>
    private void RefreshSelection(bool owned, int free, long gold)
    {
        PickText.text = hasItem ? ItemLine(selectedTroop) : "BUILD QUEUE: HOW OFTEN?";
        Sprite art = !hasItem ? null : selectedTroop != null ? selectedTroop.artwork : FlakArtwork;
        PickIcon.sprite = art;
        PickIcon.enabled = art != null;

        int max = MaxSelectable;
        long fee = ProductionQueueRules.QueueFee(quantity);
        bool canQueue = owned && hasItem && free > 0 && quantity <= free;
        if (!hasItem)
        {
            CostText.text = NoItemText;
            CostText.color = Warning;
            LimitText.text = string.Empty;
        }
        else
        {
            // A troop's own price line below already says its materials are paid as each one starts: not repeated here.
            CostText.text = FeeLine(quantity, gold, materialsNote: selectedTroop == null);
            CostText.color = gold < fee ? Warning : Body;
            if (gold < fee) canQueue = false;
            if (selectedTroop == null)
                LimitText.text = owned ? LimitLine(ProductionQueueManager.NextFlakNumberForNewOrder(shownBase), quantity) ?? string.Empty : string.Empty;
            else
            {
                UnitProductionResult verdict = ResourceManager.Instance != null
                    ? ProductionQueueManager.EvaluateTroopAdd(shownBase, selectedTroop, quantity, ResourceManager.Instance, true)
                    : UnitProductionResult.NoResourceSystem;
                if (verdict != UnitProductionResult.Available) canQueue = false;
                LimitText.text = !owned ? string.Empty
                    : verdict == UnitProductionResult.Available || verdict == UnitProductionResult.InsufficientGold || verdict == UnitProductionResult.ProductionQueueFull
                        ? TroopUnitCostLine(selectedTroop)
                        : BaseMenuUnitProductionOption.StatusText(TroopQuote(verdict));
            }
        }

        AddButtonText.text = "OK";
        refreshing = true;
        QuantitySlider.minValue = 1f;
        QuantitySlider.maxValue = Mathf.Max(2, max); // a one-value range still draws a usable bar; the value is clamped
        QuantitySlider.SetValueWithoutNotify(quantity);
        QuantitySlider.interactable = owned && hasItem && free > 0 && max > 1;
        refreshing = false;
        QuantityText.text = QuantityLine(quantity);
        RangeText.text = free <= 0 ? "queue full" : $"1 - {free} of {ProductionQueueRules.MaxUnits} free";
        MaxButtonText.text = Mathf.Max(1, free).ToString();
        SetEnabled(AddButton, canQueue, confirm: true);
        SetEnabled(CancelWindowButton, true);
        SetEnabled(MaxButton, owned && hasItem && free > 1 && quantity < max);
        SetEnabled(Minus1, owned && hasItem && free > 0 && quantity > 1);
        SetEnabled(Plus1, owned && hasItem && free > 0 && quantity < max);

        int waiting = hasItem ? ProductionQueueManager.PendingOf(shownBase, selectedTroop) : 0;
        ItemStateText.text = hasItem ? ItemStateLine(shownBase, selectedTroop) : string.Empty;
        CancelItemButtonText.text = "CANCEL WAITING"; // the count is on the state text beside it ("N waiting")
        SetEnabled(CancelItemButton, owned && waiting > 0);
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

        int orderCount = queue != null ? queue.Orders.Count : 0;
        long orderSig = 0;
        if (queue != null) foreach (ProductionOrder o in queue.Orders) orderSig = orderSig * 31 + o.id * 1009L + o.remaining;
        var key = new SharedKey
        {
            owned = owned, hasActive = hasActive, token = token, remainingCeil = (long)Math.Ceiling(remaining), deploying = deploying,
            orders = orderCount, flaks = PendingFlaks(shownBase), troops = PendingTroopCount(shownBase),
            state = queue != null ? (int)queue.State : -1, reason = queue != null ? (int)queue.PauseReason : -1,
            other = (other != null ? other.Count : 0) * 100000 + (otherTroops != null ? otherTroops.Count : 0), groups = TroopGroups.Occupied,
            rows = rowLimit + (compactDock ? 100 : 0), orderSig = orderSig,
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
        SetEnabled(CurrentCancelButton, owned && hasActive && !deploying);
        ActivePanel.color = hasActive ? ActivePanelColor : DisabledButtonColor;

        int listed = 0, rest = 0, restItems = 0;
        double pendingSeconds = 0.0;
        int nextFlak = ProductionQueueManager.NextFlakNumberForNewOrder(shownBase);
        if (queue != null)
        {
            // First Flak number of the first pending Flak order: the next new-order number minus every pending Flak.
            nextFlak -= PendingFlaks(shownBase);
            bool capacityWait = queue.PauseReason == ProductionPauseReason.GroupCapacity || queue.State == ProductionQueueState.Running;
            foreach (ProductionOrder o in queue.Orders)
            {
                if (o.remaining <= 0) continue;
                pendingSeconds += OrderSeconds(o, nextFlak);
                bool waiting = o.type == ProductionType.Troop && capacityWait && TroopGroups.GroupLimit.HasValue && TroopGroups.AvailableFor(o.unit, shownBase) <= 0;
                if (listed < rowLimit)
                {
                    rowTexts[listed].text = QueueRowLine(listed, o, nextFlak, waiting);
                    Sprite s = o.type == ProductionType.Troop && o.unit != null ? o.unit.artwork : FlakArtwork;
                    rowIcons[listed].sprite = s;
                    rowIcons[listed].enabled = s != null;
                    rowOrderIds[listed] = o.id;
                    rowOrderRemaining[listed] = o.remaining;
                    rowCancelButtons[listed].gameObject.SetActive(true);
                    SetEnabled(rowCancelButtons[listed], owned);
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
            rowOrderIds[i] = 0;
            rowOrderRemaining[i] = 0;
            rowCancelButtons[i].gameObject.SetActive(false);
        }

        QueueMoreText.text = restItems > 0 ? $"+{ResourceHudFormat.Amount(restItems)} more order{(restItems == 1 ? "" : "s")}, {ResourceHudFormat.Amount(rest)} item{(rest == 1 ? "" : "s")}" : string.Empty;
        int flaks = PendingFlaks(shownBase), troops = PendingTroopCount(shownBase);
        WaitingHeaderText.text = WaitingHeaderLine(flaks + troops);
        QueuedText.text = flaks + troops > 0
            ? "Waiting: " + PendingSummary(flaks, troops) + " - " + HalfTimeBuilds.FormatDuration(pendingSeconds) + " in total"
            : "Nothing waiting in the queue.";
        SetEnabled(CancelButton, owned && flaks + troops > 0);
    }

    /// <summary>Normal production time of an order's unstarted items (Flaks: the estimate from their numbers).</summary>
    public static double OrderSeconds(ProductionOrder order, int firstFlakNumber)
    {
        if (order == null || order.remaining <= 0) return 0.0;
        if (order.type == ProductionType.Troop) return order.unit != null ? order.unit.productionSeconds * (double)order.remaining : 0.0;
        return ProductionQueueRules.EstimateFlakCost(firstFlakNumber, order.remaining, out _, out _).durationSeconds;
    }

    /// <summary>Positions every element top-down for the dock width; text boxes take their measured height.</summary>
    private void Layout(Dock dock, Vector2 screen, Rect panel)
    {
        float w = dock.width;
        bool small = w < 380f;
        float pad = small ? 12f : 16f, inner = w - 2f * pad, y = pad;
        int body = small ? 13 : 15;
        StatusText.fontSize = body; ActiveText.fontSize = body; QueuedText.fontSize = body; PickText.fontSize = body;
        ItemStateText.fontSize = small ? 12 : 14;
        CostText.fontSize = small ? 13 : 15;
        CapacityBreakdownText.fontSize = small ? 12 : 13; GroupsText.fontSize = small ? 12 : 13;
        LimitText.fontSize = small ? 12 : 13;
        FeedbackText.fontSize = small ? 12 : 14;
        RangeText.fontSize = small ? 12 : 13;
        TitleText.resizeTextMaxSize = small ? 15 : 18;
        QuantityText.fontSize = small ? 22 : 26;

        float closeSize = small ? 28f : 32f;
        Place(TitleText.rectTransform, pad, y, inner - closeSize - Gap, closeSize);
        Place((RectTransform)CloseButton.transform, w - pad - closeSize, y, closeSize, closeSize);
        y += closeSize + Gap;

        y = LayoutAdd(pad, y, inner, small);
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

    /// <summary>The shared capacity, then what to add: one picker (Flak or a troop), one quantity bar, the cost, the add button.</summary>
    private float LayoutAdd(float pad, float y, float inner, bool small)
    {
        Place(capacityBar, pad, y, inner, small ? 22f : 26f);
        y += (small ? 22f : 26f) + 2f;
        y = PlaceOptional(CapacityBreakdownText, pad, y, inner, 2f);
        y = PlaceMeasured(StatusText, pad, y, inner, 18f) + 2f;
        y = PlaceOptional(GroupsText, pad, y, inner, Gap);

        float nudge = small ? 32f : 38f, pickH = small ? 40f : 48f;
        bool icon = PickIcon.enabled;
        Place(PickIcon.rectTransform, pad, y, icon ? pickH : 0f, pickH);
        float nameX = pad + (icon ? pickH + Gap : 0f);
        Place(PickText.rectTransform, nameX, y, inner - (nameX - pad), pickH);
        y += pickH + Gap;

        float barH = small ? 30f : 36f, qtyW = small ? 54f : 64f;
        Place((RectTransform)Minus1.transform, pad, y, nudge, barH);
        Place((RectTransform)QuantitySlider.transform, pad + nudge + Gap, y, inner - 2f * (nudge + Gap) - qtyW - Gap, barH);
        Place((RectTransform)Plus1.transform, pad + inner - nudge - qtyW - Gap, y, nudge, barH);
        Place(QuantityText.rectTransform, pad + inner - qtyW, y, qtyW, barH);
        y += barH + 2f;
        // One line under the bar: the selectable range, the item's own queue state and its CANCEL WAITING (not rows of
        // their own, so a 720-pixel screen still lists three pending queue rows). A narrow dock (e.g. 160 px beside the
        // World Actions bar) has no room for three columns: the state and CANCEL WAITING then take full-width lines and
        // the range text is left out (the bar itself shows the range).
        float itemBtnW = small ? 116f : 140f, itemH = small ? 26f : 30f;
        if (inner - itemBtnW - 2f * Gap >= 150f)
        {
            bool rangeShown = !string.IsNullOrEmpty(RangeText.text);
            float rangeW = rangeShown ? (inner - itemBtnW - 2f * Gap) * 0.34f : 0f;
            float stateW = inner - itemBtnW - (rangeShown ? 2f : 1f) * Gap - rangeW;
            float infoH = Mathf.Max(itemH, Mathf.Max(rangeShown ? MeasureHeight(RangeText, rangeW) : 0f, MeasureHeight(ItemStateText, stateW)));
            Place(RangeText.rectTransform, pad, y, rangeW, rangeShown ? infoH : 0f);
            Place(ItemStateText.rectTransform, pad + rangeW + (rangeShown ? Gap : 0f), y, stateW, infoH);
            Place((RectTransform)CancelItemButton.transform, pad + inner - itemBtnW, y + (infoH - itemH) * 0.5f, itemBtnW, itemH);
            y += infoH + Gap;
        }
        else
        {
            Place(RangeText.rectTransform, pad, y, inner, 0f);
            RangeText.text = string.Empty;
            y = PlaceOptional(ItemStateText, pad, y, inner, 2f);
            Place((RectTransform)CancelItemButton.transform, pad, y, inner, itemH);
            y += itemH + Gap;
        }
        y = PlaceMeasured(CostText, pad, y, inner, 18f) + Gap;
        y = PlaceOptional(LimitText, pad, y, inner, Gap);

        // OK / CANCEL / MAX, as in the reference window
        float confirmH = small ? 40f : 48f, third = (inner - 2f * Gap) / 3f;
        Place((RectTransform)AddButton.transform, pad, y, third, confirmH);
        Place((RectTransform)CancelWindowButton.transform, pad + third + Gap, y, third, confirmH);
        Place((RectTransform)MaxButton.transform, pad + 2f * (third + Gap), y, third, confirmH);
        return y + confirmH;
    }

    /// <summary>Places a text that may be empty (then it takes no height).</summary>
    private float PlaceOptional(Text text, float x, float y, float width, float after)
    {
        if (string.IsNullOrEmpty(text.text)) { Place(text.rectTransform, x, y, width, 0f); return y; }
        return PlaceMeasured(text, x, y, width, 16f) + after;
    }

    /// <summary>
    /// The ACTIVE build (header, highlighted block: icon, line, bar, CANCEL ACTIVE BUILD) and, separately below it, the
    /// WAITING list (header, each order with its own X).
    /// </summary>
    private float LayoutShared(float pad, float y, float inner, bool small)
    {
        ActiveHeaderText.fontSize = small ? 12 : 14;
        WaitingHeaderText.fontSize = small ? 12 : 14;
        float headerH = small ? 18f : 20f;
        Place(ActiveHeaderText.rectTransform, pad, y, inner, headerH);
        y += headerH + 2f;

        float blockTop = y, inset = 6f;
        float iconS = small ? 36f : 44f;
        float buttonH = small ? 34f : 40f;
        // CANCEL ACTIVE BUILD beside the active item when the window is wide enough (keeps the block as short as the old
        // active line, so a 720-pixel screen still lists three waiting rows); below it in a narrow dock.
        bool side = inner >= 300f;
        float cancelW = side ? (small ? 118f : 140f) : inner - 2f * inset;
        y += inset;
        bool icon = CurrentIcon.enabled;
        Place(CurrentIcon.rectTransform, pad + inset, y, icon ? iconS : 0f, icon ? iconS : 0f);
        float textX = pad + inset + (icon ? iconS + Gap : 0f);
        float textW = inner - inset - (textX - pad) - (side ? cancelW + Gap : 0f);
        float activeH = Mathf.Max(icon ? iconS - 10f : 20f, MeasureHeight(ActiveText, textW));
        Place(ActiveText.rectTransform, textX, y, textW, activeH);
        float barY = y + activeH + 2f;
        Place(activeBar, textX, barY, textW, 8f);
        float contentBottom = Mathf.Max(barY + 8f, y + (icon ? iconS : 0f));
        if (side)
        {
            float bh = Mathf.Max(buttonH, Mathf.Min(contentBottom - y, buttonH + 8f));
            Place((RectTransform)CurrentCancelButton.transform, pad + inner - inset - cancelW, y + Mathf.Max(0f, (contentBottom - y - bh) * 0.5f), cancelW, bh);
            y = Mathf.Max(contentBottom, y + bh) + inset;
        }
        else
        {
            y = contentBottom + Gap;
            Place((RectTransform)CurrentCancelButton.transform, pad + inset, y, cancelW, buttonH);
            y += buttonH + inset;
        }

        Place(activePanel, pad, blockTop, inner, y - blockTop);
        y += Gap * 2f;

        Place(WaitingHeaderText.rectTransform, pad, y, inner, headerH);
        y += headerH + 2f;

        float rowIcon = small ? 22f : 28f;
        foreach (Text t in rowTexts) t.fontSize = small ? 12 : 14;
        float rowCancel = small ? 26f : 30f;
        for (int i = 0; i < QueueRows; i++)
        {
            bool shown = !string.IsNullOrEmpty(rowTexts[i].text);
            float rowW = inner - rowIcon - rowCancel - 2f * Gap;
            float rowH = shown ? Mathf.Max(Mathf.Max(rowIcon, rowCancel), MeasureHeight(rowTexts[i], rowW)) : 0f;
            Place(rowIcons[i].rectTransform, pad, y, rowIcon, shown ? rowIcon : 0f);
            Place(rowTexts[i].rectTransform, pad + rowIcon + Gap, y, rowW, rowH);
            Place((RectTransform)rowCancelButtons[i].transform, pad + inner - rowCancel, y + (rowH - rowCancel) * 0.5f, rowCancel, shown ? rowCancel : 0f);
            if (shown) y += rowH + 2f;
        }

        QueueMoreText.fontSize = small ? 12 : 13;
        if (string.IsNullOrEmpty(QueueMoreText.text)) Place(QueueMoreText.rectTransform, pad, y, inner, 0f);
        else y = PlaceMeasured(QueueMoreText, pad, y, inner, 16f) + 2f;
        y += Gap;

        float pendW = small ? 132f : 170f, rowH2 = small ? 30f : 34f;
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
