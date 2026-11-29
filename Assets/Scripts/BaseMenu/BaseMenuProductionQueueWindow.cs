using System;
using System.Collections.Generic;
using Ironveil.Economy;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

/// <summary>
/// Row 1 Box 10: the docked production-queue window, built once on the Base Menu canvas next to the menu panel
/// (BaseMenuView). A presentation and interaction layer only: every button forwards to ProductionQueueManager, which
/// performs all validation and every resource operation, and the window redraws from the base's BaseProductionQueue.
///
/// While open it sets BaseMenuController.KeepOpen, so the menu and window stay open independently of the pointer.
/// Its graphics are raycast targets on the menu canvas (GraphicRaycaster), so the pointer over the window is "over UI"
/// for the cameras and the menu controller, exactly like the resource HUD: camera input never reaches it.
///
/// Layout is responsive (<see cref="ComputeDock"/>): beside the menu panel when either side has room, otherwise a
/// narrower window at the left screen edge with the panel shifted right just enough (BaseMenuView.ReservedLeftPixels),
/// so it never covers the menu's cells and never leaves the screen. Every text box is sized to its measured text; the
/// order list grows with its content up to the available height and scrolls beyond it.
/// </summary>
public sealed class BaseMenuProductionQueueWindow
{
    public const string ObjectName = "Production Queue Window";
    public const string TroopsComingSoon = "TROOPS - COMING SOON";

    public const float FullWidth = 400f;
    public const float MinWidth = 260f;
    public const float ScreenMargin = 16f;
    public const float PanelGap = 16f;

    private static readonly Color Steel = BaseMenuInfoPanel.Steel;
    private static readonly Color Gold = BaseMenuInfoPanel.Gold;
    private static readonly Color Body = BaseMenuInfoPanel.BodyText;
    private static readonly Color Muted = BaseMenuInfoPanel.MutedText;
    private static readonly Color ButtonColor = new Color(0.20f, 0.27f, 0.32f, 1f);
    private static readonly Color ButtonBorder = new Color(0.80f, 0.65f, 0.32f, 0.55f);
    /// <summary>Disabled controls: near-background fill, no gold border, dim text (clearly different from enabled).</summary>
    public static readonly Color DisabledButtonColor = new Color(0.09f, 0.11f, 0.13f, 0.75f);
    public static readonly Color DisabledTextColor = new Color(0.45f, 0.48f, 0.52f, 0.7f);
    private static readonly Color BarBack = new Color(0.03f, 0.05f, 0.06f, 1f);
    private static readonly Color BarFill = new Color(0.80f, 0.65f, 0.32f, 0.9f);
    private static readonly Color Warning = new Color(0.95f, 0.55f, 0.35f, 1f);
    private static readonly Color RowBack = new Color(0.10f, 0.13f, 0.16f, 1f);

    public sealed class OrderRow
    {
        public RectTransform root;
        public Text label;
        public Button minus10, minus1, plus1, plus10, remove;
        public int orderId;
    }

    /// <summary>Result of the responsive docking computation (screen pixels, bottom-left origin).</summary>
    public struct Dock
    {
        public float width;
        /// <summary>Window left edge.</summary>
        public float x;
        /// <summary>Pixels the menu panel must keep free at the left edge (0 when it does not move).</summary>
        public float reserveLeft;
        public bool dockedRight;
        public bool compact;
    }

    private readonly Font font;
    private readonly ProductionQueueOptionConfig config;
    private readonly List<OrderRow> rows = new List<OrderRow>();
    private readonly Dictionary<string, float> lastClick = new Dictionary<string, float>();

    private RectTransform root;
    private RectTransform capacityBar;
    private RectTransform activeBar;
    private RectTransform listViewport;
    private RectTransform listContent;
    private ScrollRect listScroll;
    private Scrollbar listScrollbar;
    private Text emptyText;
    private BaseController shownBase;
    private int quantity = 10;
    private string feedback;
    private string feedbackStateKey;

    public RectTransform Root => root;
    public bool IsOpen => root != null && root.gameObject.activeSelf;
    public BaseController Base => shownBase;
    public int Quantity => quantity;
    public string Feedback => feedback;
    public Dock LastDock { get; private set; }
    public ScrollRect ListScroll => listScroll;
    public RectTransform ListViewport => listViewport;
    public Text EmptyText => emptyText;

    public Text TitleText { get; private set; }
    public Text CapacityText { get; private set; }
    public Image CapacityFill { get; private set; }
    public Text StatusText { get; private set; }
    public Button FlakTypeButton { get; private set; }
    public Button TroopTypeButton { get; private set; }
    public Text QuantityText { get; private set; }
    public Button Minus50, Minus10, Minus1, Plus1, Plus10, Plus50;
    public Text FeeText { get; private set; }
    public Text EstimateText { get; private set; }
    public Button AddButton { get; private set; }
    public Button PauseButton { get; private set; }
    public Text PauseButtonText { get; private set; }
    public Button CloseButton { get; private set; }
    public Text ActiveText { get; private set; }
    public Image ActiveFill { get; private set; }
    public Text OrdersHeader { get; private set; }
    public Text MoreText { get; private set; }
    public Text FeedbackText { get; private set; }
    public IReadOnlyList<OrderRow> Rows => rows;

    /// <summary>The last operation forwarded by a window control.</summary>
    public ProductionQueueOperation LastOperation { get; private set; }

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

    private const float Pad = 10f, Line = 24f, Gap = 4f, RowHeight = 46f, RowSpacing = 2f;

    private int MaxVisibleRows => config != null ? config.visibleOrders : 6;

    private void Build(Transform canvas)
    {
        root = NewRect(ObjectName, canvas);
        root.anchorMin = root.anchorMax = Vector2.zero;
        root.pivot = new Vector2(0f, 1f);
        Image back = root.gameObject.AddComponent<Image>();
        back.color = Steel;
        back.raycastTarget = true; // the window is UI: the cameras and menu controller ignore the pointer over it
        Outline frame = root.gameObject.AddComponent<Outline>();
        frame.effectColor = new Color(Gold.r, Gold.g, Gold.b, 0.6f);
        frame.effectDistance = new Vector2(1f, -1f);

        TitleText = NewText("Title", root, Gold, FontStyle.Bold, TextAnchor.MiddleLeft, 15);
        CloseButton = NewButton("Close", root, "X", () => Close());

        capacityBar = NewRect("Capacity Bar", root);
        capacityBar.gameObject.AddComponent<Image>().color = BarBack;
        RectTransform fill = NewRect("Fill", capacityBar);
        fill.anchorMin = Vector2.zero; fill.anchorMax = new Vector2(0f, 1f); fill.offsetMin = fill.offsetMax = Vector2.zero;
        CapacityFill = fill.gameObject.AddComponent<Image>();
        CapacityFill.color = BarFill;
        CapacityText = NewText("Capacity", capacityBar, Body, FontStyle.Bold, TextAnchor.MiddleCenter, 13);
        Stretch(CapacityText.rectTransform);

        StatusText = NewText("Status", root, Body, FontStyle.Bold, TextAnchor.UpperLeft, 12);
        FlakTypeButton = NewButton("Type Flak", root, "FLAK", null);
        TroopTypeButton = NewButton("Type Troops", root, TroopsComingSoon, null);
        Minus50 = NewButton("Minus 50", root, "-50", () => Step(-50));
        Minus10 = NewButton("Minus 10", root, "-10", () => Step(-10));
        Minus1 = NewButton("Minus 1", root, "-1", () => Step(-1));
        QuantityText = NewText("Quantity", root, Gold, FontStyle.Bold, TextAnchor.MiddleCenter, 15);
        Plus1 = NewButton("Plus 1", root, "+1", () => Step(1));
        Plus10 = NewButton("Plus 10", root, "+10", () => Step(10));
        Plus50 = NewButton("Plus 50", root, "+50", () => Step(50));
        FeeText = NewText("Fee", root, Body, FontStyle.Normal, TextAnchor.UpperLeft, 12);
        EstimateText = NewText("Estimate", root, Muted, FontStyle.Normal, TextAnchor.UpperLeft, 11);
        AddButton = NewButton("Add Order", root, "ADD ORDER", () => Guarded("add", AddOrder));
        PauseButton = NewButton("Pause", root, "PAUSE", () => Guarded("pause", TogglePause));
        PauseButtonText = PauseButton.GetComponentInChildren<Text>();
        ActiveText = NewText("Active", root, Body, FontStyle.Normal, TextAnchor.UpperLeft, 12);
        activeBar = NewRect("Active Bar", root);
        activeBar.gameObject.AddComponent<Image>().color = BarBack;
        RectTransform activeFill = NewRect("Fill", activeBar);
        activeFill.anchorMin = Vector2.zero; activeFill.anchorMax = new Vector2(0f, 1f); activeFill.offsetMin = activeFill.offsetMax = Vector2.zero;
        ActiveFill = activeFill.gameObject.AddComponent<Image>();
        ActiveFill.color = BarFill;
        OrdersHeader = NewText("Orders Header", root, Gold, FontStyle.Bold, TextAnchor.MiddleLeft, 12);
        emptyText = NewText("No Orders", root, Muted, FontStyle.Italic, TextAnchor.MiddleLeft, 11);
        emptyText.text = "No orders queued.";

        // Scrolling order list (grows with its content up to the available height).
        listViewport = NewRect("Order List", root);
        Image viewportImage = listViewport.gameObject.AddComponent<Image>();
        viewportImage.color = new Color(0f, 0f, 0f, 0.001f); // receives the scroll wheel
        listViewport.gameObject.AddComponent<RectMask2D>();
        listContent = NewRect("Content", listViewport);
        listContent.anchorMin = new Vector2(0f, 1f); listContent.anchorMax = new Vector2(1f, 1f); listContent.pivot = new Vector2(0.5f, 1f);
        listContent.offsetMin = listContent.offsetMax = Vector2.zero;
        listScroll = listViewport.gameObject.AddComponent<ScrollRect>();
        listScroll.horizontal = false;
        listScroll.vertical = true;
        listScroll.movementType = ScrollRect.MovementType.Clamped;
        listScroll.scrollSensitivity = 24f;
        listScroll.viewport = listViewport;
        listScroll.content = listContent;
        RectTransform scrollbarRect = NewRect("Scrollbar", root);
        scrollbarRect.gameObject.AddComponent<Image>().color = BarBack;
        RectTransform handle = NewRect("Handle", scrollbarRect);
        handle.offsetMin = handle.offsetMax = Vector2.zero;
        Image handleImage = handle.gameObject.AddComponent<Image>();
        handleImage.color = BarFill;
        listScrollbar = scrollbarRect.gameObject.AddComponent<Scrollbar>();
        listScrollbar.direction = Scrollbar.Direction.BottomToTop;
        listScrollbar.handleRect = handle;
        listScrollbar.targetGraphic = handleImage;
        listScroll.verticalScrollbar = listScrollbar;
        listScroll.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.Permanent;

        MoreText = NewText("More", root, Muted, FontStyle.Italic, TextAnchor.MiddleLeft, 11); // kept for compatibility (unused: the list scrolls)
        FeedbackText = NewText("Feedback", root, Warning, FontStyle.Normal, TextAnchor.UpperLeft, 11);
    }

    private OrderRow NewOrderRow(int index)
    {
        var row = new OrderRow { root = NewRect("Order " + index, listContent) };
        row.root.gameObject.AddComponent<Image>().color = RowBack;
        row.label = NewText("Label", row.root, Body, FontStyle.Normal, TextAnchor.MiddleLeft, 11);
        int i = index;
        row.minus10 = NewButton("Minus 10", row.root, "-10", () => Guarded("row-10-" + i, () => EditRow(i, -10)));
        row.minus1 = NewButton("Minus 1", row.root, "-1", () => Guarded("row-1-" + i, () => EditRow(i, -1)));
        row.plus1 = NewButton("Plus 1", row.root, "+1", () => Guarded("row+1-" + i, () => EditRow(i, 1)));
        row.plus10 = NewButton("Plus 10", row.root, "+10", () => Guarded("row+10-" + i, () => EditRow(i, 10)));
        row.remove = NewButton("Remove", row.root, "REMOVE", () => Guarded("row-x-" + i, () => RemoveRow(i)));
        return row;
    }

    // ------------------------------------------------------------------ open / close

    /// <summary>Opens the window for <paramref name="controller"/> and keeps the menu open while it is shown.</summary>
    public void Open(BaseController controller)
    {
        if (root == null) return;
        if (!ReferenceEquals(shownBase, controller)) { SetFeedback(null); quantity = 10; }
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
        Refresh(BaseMenuView.Instance);
    }

    /// <summary>Changes the selected quantity, clamped to 1..free capacity (at least 1).</summary>
    public void Step(int delta)
    {
        int free = shownBase != null ? Mathf.Max(1, ProductionQueueRules.MaxUnits - ProductionQueueManager.UsedUnits(shownBase)) : ProductionQueueRules.MaxUnits;
        quantity = Mathf.Clamp(quantity + delta, 1, free);
        Refresh(BaseMenuView.Instance);
    }

    private void AddOrder()
    {
        if (shownBase == null) return;
        LastOperation = ProductionQueueManager.AddOrder(shownBase, ProductionType.Flak, quantity, ProductionQueueManager.UsedUnits(shownBase));
        SetFeedback(Describe(LastOperation, "Order added"));
    }

    private void TogglePause()
    {
        if (shownBase == null) return;
        BaseProductionQueue queue = ProductionQueueManager.GetQueue(shownBase);
        bool paused = queue != null && queue.ManuallyPaused;
        LastOperation = paused ? ProductionQueueManager.Resume(shownBase) : ProductionQueueManager.Pause(shownBase);
        SetFeedback(Describe(LastOperation, paused ? "Queue resumed" : "Queue manually paused"));
    }

    private void EditRow(int index, int delta)
    {
        if (shownBase == null || index >= rows.Count || rows[index].orderId == 0) return;
        BaseProductionQueue queue = ProductionQueueManager.GetQueue(shownBase);
        ProductionOrder order = queue != null ? queue.Find(rows[index].orderId) : null;
        if (order == null) return;
        LastOperation = delta > 0
            ? ProductionQueueManager.IncreaseOrder(shownBase, order.id, delta, queue.UsedUnits)
            : ProductionQueueManager.ReduceOrder(shownBase, order.id, -delta, order.remaining);
        SetFeedback(Describe(LastOperation, delta > 0 ? "Order increased" : "Order reduced"));
    }

    private void RemoveRow(int index)
    {
        if (shownBase == null || index >= rows.Count || rows[index].orderId == 0) return;
        BaseProductionQueue queue = ProductionQueueManager.GetQueue(shownBase);
        ProductionOrder order = queue != null ? queue.Find(rows[index].orderId) : null;
        if (order == null) return;
        LastOperation = ProductionQueueManager.RemoveOrder(shownBase, order.id, order.remaining);
        SetFeedback(Describe(LastOperation, "Order removed"));
    }

    /// <summary>
    /// Records an action's feedback together with the queue state it was given in. When the queue later enters a
    /// different state (e.g. an automatic pause after "Queue resumed"), the message is stale and is cleared.
    /// </summary>
    private void SetFeedback(string text)
    {
        feedback = text;
        feedbackStateKey = text != null ? StateKey(ProductionQueueManager.GetQueue(shownBase)) : null;
    }

    /// <summary>
    /// What an action message must still agree with: the automatic pause (and its reason) and the manual pause. A queue
    /// that merely starts running after "Order added" keeps the message; entering an automatic pause, losing the base or
    /// a pause toggle makes it stale.
    /// </summary>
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
            case ProductionQueueResult.TypeUnavailable: text = TroopsComingSoon + "."; break;
            case ProductionQueueResult.QueueChanged: text = "The queue changed; nothing was done."; break;
            case ProductionQueueResult.NothingToRemove: text = "Only the unit under construction is left; it will finish."; break;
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
                return "AUTOMATICALLY PAUSED: " + queue.PauseText + (queue.PausePermanent ? " - edit or remove the order to continue" : string.Empty);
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

    /// <summary>Order-row label (pure): the complete production information.</summary>
    public static string RowLabel(int index, ProductionOrder order, bool activeUnit) =>
        $"{index + 1}. FLAK  {order.remaining} left{(activeUnit ? " + 1 building" : string.Empty)}  ({order.completed} of {order.requested} built)";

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

        TitleText.text = "PRODUCTION QUEUE - " + shownBase.BaseName;
        CapacityText.text = $"{used} / {ProductionQueueRules.MaxUnits} units";
        CapacityFill.rectTransform.anchorMax = new Vector2(Mathf.Clamp01(used / (float)ProductionQueueRules.MaxUnits), 1f);
        StatusText.text = StatusLine(shownBase, queue);
        StatusText.color = !owned || (queue != null && queue.State == ProductionQueueState.AutomaticallyPaused) ? Warning : Body;

        QuantityText.text = quantity.ToString();
        long fee = ProductionQueueRules.QueueFee(quantity);
        long gold = 0;
        if (resources != null && resources.IsInitialized) resources.TryGetBalance(ResourceType.Gold, out gold);
        FeeText.text = $"Queue fee: {ResourceHudFormat.Amount(fee)} Gold for {quantity} unit{(quantity == 1 ? string.Empty : "s")} (you have {ResourceHudFormat.Amount(gold)})";
        EstimateText.text = EstimateLine(ProductionQueueManager.NextFlakNumberForNewOrder(shownBase), quantity);

        SetEnabled(AddButton, owned && free > 0);
        foreach (Button b in new[] { Minus50, Minus10, Minus1, Plus1, Plus10, Plus50 }) SetEnabled(b, owned && free > 0);
        SetEnabled(PauseButton, owned);
        PauseButtonText.text = queue != null && queue.ManuallyPaused ? "RESUME" : "PAUSE";
        SetEnabled(FlakTypeButton, owned, selected: owned); // the only available type: shown selected, not a toggle
        FlakTypeButton.interactable = false;
        SetEnabled(TroopTypeButton, false);              // phase 1: troop production does not exist

        RefreshActive(queue);
        int count = RefreshOrders(queue, owned);

        if (!owned) FeedbackText.text = "NOT YOUR BASE: capture it to manage its production queue.";
        else if (!string.IsNullOrEmpty(feedback)) FeedbackText.text = feedback;
        else if (free <= 0) FeedbackText.text = "QUEUE LIMIT REACHED: " + ProductionQueueRules.MaxUnits + " units queued.";
        else FeedbackText.text = string.Empty;

        Vector2 screen = screenOverride ?? (view != null ? view.ScreenSize : new Vector2(Screen.width, Screen.height));
        Rect natural = panelOverride ?? (view != null && view.IsShown ? view.NaturalPanelScreenRect : new Rect(screen.x * 0.5f, screen.y * 0.5f, 0f, 0f));
        Dock dock = ComputeDock(screen, natural, config != null ? Mathf.Max(MinWidth, config.windowWidth) : FullWidth);
        LastDock = dock;
        if (view != null) view.ReservedLeftPixels = dock.reserveLeft;
        Rect panelNow = panelOverride ?? (view != null && view.IsShown ? view.PanelScreenRect : natural);
        Layout(dock, count, screen, panelNow);
    }

    /// <summary>Positions every element top-down for the dock width; text boxes take their measured height.</summary>
    private void Layout(Dock dock, int orderCount, Vector2 screen, Rect panel)
    {
        float w = dock.width, inner = w - 2f * Pad, y = Pad;
        int body = w < 320f ? 11 : 12;
        StatusText.fontSize = body; FeeText.fontSize = body; ActiveText.fontSize = body;

        TitleText.fontSize = w < 320f ? 13 : 15;
        Place(TitleText.rectTransform, Pad, y, inner - 32f, 28f);
        Place((RectTransform)CloseButton.transform, w - Pad - 26f, y + 1f, 26f, 26f);
        y += 28f + Gap;

        Place(capacityBar, Pad, y, inner, 20f);
        y += 20f + Gap;

        y = PlaceMeasured(StatusText, y, inner, 16f) + Gap;

        float half = (inner - Gap) * 0.5f;
        Place((RectTransform)FlakTypeButton.transform, Pad, y, half, Line);
        Place((RectTransform)TroopTypeButton.transform, Pad + half + Gap, y, half, Line);
        y += Line + Gap;

        float qtyW = w < 320f ? 34f : 44f;
        float step = Mathf.Floor((inner - qtyW - 6f * Gap) / 6f);
        float x = Pad;
        foreach (Button b in new[] { Minus50, Minus10, Minus1 }) { Place((RectTransform)b.transform, x, y, step, Line); x += step + Gap; }
        Place(QuantityText.rectTransform, x, y, qtyW, Line); x += qtyW + Gap;
        foreach (Button b in new[] { Plus1, Plus10, Plus50 }) { Place((RectTransform)b.transform, x, y, step, Line); x += step + Gap; }
        y += Line + Gap;

        y = PlaceMeasured(FeeText, y, inner, 16f);
        y = PlaceMeasured(EstimateText, y, inner, 14f) + Gap;

        Place((RectTransform)AddButton.transform, Pad, y, half, 28f);
        Place((RectTransform)PauseButton.transform, Pad + half + Gap, y, half, 28f);
        y += 28f + Gap;

        y = PlaceMeasured(ActiveText, y, inner, 16f);
        Place(activeBar, Pad, y, inner, 6f);
        y += 6f + Gap + 2f;

        Place(OrdersHeader.rectTransform, Pad, y, inner, 20f);
        y += 20f;

        // Feedback is measured first so the list can take what is left of the available height.
        float feedbackH = string.IsNullOrEmpty(FeedbackText.text) ? 0f : MeasureHeight(FeedbackText, inner);
        float maxHeight = Mathf.Max(200f, screen.y - 2f * ScreenMargin);
        float fixedBelow = (feedbackH > 0f ? Gap + feedbackH : 0f) + Pad;
        float listMax = Mathf.Max(RowHeight, maxHeight - y - fixedBelow);
        float listNeeded = orderCount * (RowHeight + RowSpacing);
        float listH = orderCount == 0 ? 0f : Mathf.Min(listNeeded, Mathf.Min(listMax, MaxVisibleRows * (RowHeight + RowSpacing)));

        emptyText.gameObject.SetActive(orderCount == 0);
        if (orderCount == 0)
        {
            Place(emptyText.rectTransform, Pad, y, inner, 18f);
            y += 18f;
        }

        bool scrolls = listNeeded > listH + 0.5f;
        float listW = scrolls ? inner - 10f : inner;
        listViewport.gameObject.SetActive(orderCount > 0);
        Place(listViewport, Pad, y, listW, listH);
        listContent.sizeDelta = new Vector2(0f, listNeeded);
        listScrollbar.gameObject.SetActive(scrolls);
        Place((RectTransform)listScrollbar.transform, Pad + inner - 6f, y, 6f, listH);
        for (int i = 0; i < rows.Count; i++) LayoutRow(rows[i], i, listW);
        y += listH;

        MoreText.text = string.Empty;
        Place(MoreText.rectTransform, Pad, y, inner, 0f);
        if (feedbackH > 0f)
        {
            y += Gap;
            Place(FeedbackText.rectTransform, Pad, y, inner, feedbackH);
            y += feedbackH;
        }
        else Place(FeedbackText.rectTransform, Pad, y, inner, 0f);

        y += Pad;
        root.sizeDelta = new Vector2(w, Mathf.Ceil(y));

        // Vertical: top-aligned with the menu panel, always inside the screen margins.
        float h = root.sizeDelta.y;
        float top = panel.height > 0f ? panel.yMax : screen.y * 0.5f + h * 0.5f;
        top = Mathf.Clamp(top, Mathf.Min(screen.y - ScreenMargin, ScreenMargin + h), screen.y - ScreenMargin);
        root.anchoredPosition = new Vector2(Mathf.Round(dock.x), Mathf.Round(top));
    }

    private void LayoutRow(OrderRow row, int index, float width)
    {
        Place(row.root, 0f, index * (RowHeight + RowSpacing), width, RowHeight);
        Place(row.label.rectTransform, 6f, 2f, width - 12f, 18f);
        float removeW = width < 300f ? 58f : 66f;
        float b = Mathf.Min(40f, Mathf.Floor((width - 12f - removeW - 4f * Gap) / 4f));
        float x = width - 6f - removeW - 4f * (b + Gap);
        foreach (Button btn in new[] { row.minus10, row.minus1, row.plus1, row.plus10 })
        {
            Place((RectTransform)btn.transform, x, 21f, b, 22f);
            x += b + Gap;
        }

        Place((RectTransform)row.remove.transform, x, 21f, removeW, 22f);
    }

    private float PlaceMeasured(Text text, float y, float width, float minHeight)
    {
        float h = Mathf.Max(minHeight, MeasureHeight(text, width));
        Place(text.rectTransform, Pad, y, width, h);
        return y + h;
    }

    /// <summary>Height the text needs at <paramref name="width"/> (wrapping), in pixels, with a small safety margin.</summary>
    public static float MeasureHeight(Text text, float width)
    {
        if (string.IsNullOrEmpty(text.text)) return 0f;
        TextGenerationSettings settings = text.GetGenerationSettings(new Vector2(width, 0f));
        return Mathf.Ceil(text.cachedTextGeneratorForLayout.GetPreferredHeight(text.text, settings) / Mathf.Max(0.0001f, text.pixelsPerUnit)) + 2f;
    }

    private void RefreshActive(BaseProductionQueue queue)
    {
        BaseFlakConstruction construction = BaseConstruction.GetConstructionQueue(shownBase);
        BaseFlakConstruction.Order active = null;
        if (queue != null && queue.HasActive && construction != null)
            foreach (BaseFlakConstruction.Order o in construction.Queue)
                if (o.SlotId == queue.ActiveToken) active = o;

        if (active != null)
        {
            ActiveText.text = $"BUILDING: Flak #{active.FlakNumber} - {FlakBuildOptionConfig.FormatRemaining(active.RemainingSeconds)} left";
            ActiveFill.rectTransform.anchorMax = new Vector2(active.Progress, 1f);
        }
        else if (queue != null && queue.State == ProductionQueueState.WaitingForExistingConstruction && construction != null && construction.Current != null)
        {
            ActiveText.text = $"WAITING FOR EXISTING CONSTRUCTION: Flak #{construction.Current.FlakNumber} (Box 2) - {FlakBuildOptionConfig.FormatRemaining(construction.Current.RemainingSeconds)} left";
            ActiveFill.rectTransform.anchorMax = new Vector2(construction.Current.Progress, 1f);
        }
        else
        {
            ActiveText.text = "No Box 10 unit under construction.";
            ActiveFill.rectTransform.anchorMax = new Vector2(0f, 1f);
        }
    }

    private int RefreshOrders(BaseProductionQueue queue, bool owned)
    {
        int count = queue != null ? queue.Orders.Count : 0;
        OrdersHeader.text = $"ORDERS ({count})";
        while (rows.Count < count) rows.Add(NewOrderRow(rows.Count));
        bool hasFree = queue != null && ProductionQueueRules.MaxUnits - queue.UsedUnits > 0;
        for (int i = 0; i < rows.Count; i++)
        {
            OrderRow row = rows[i];
            bool has = i < count;
            row.root.gameObject.SetActive(has);
            row.orderId = has ? queue.Orders[i].id : 0;
            if (!has) continue;
            ProductionOrder order = queue.Orders[i];
            bool active = queue.HasActive && queue.ActiveOrderId == order.id;
            row.label.text = RowLabel(i, order, active);
            SetEnabled(row.plus1, owned && hasFree);
            SetEnabled(row.plus10, owned && hasFree);
            SetEnabled(row.minus1, owned && order.remaining > 0);
            SetEnabled(row.minus10, owned && order.remaining > 0);
            SetEnabled(row.remove, owned && order.remaining > 0);
        }

        return count;
    }

    /// <summary>
    /// Interactable state with an unmistakable look: enabled = lit fill, gold border, light text; disabled = dark fill,
    /// no border, dim text. A disabled Button never receives clicks (Button.interactable = false).
    /// </summary>
    private static void SetEnabled(Button button, bool enabled, bool selected = false)
    {
        button.interactable = enabled;
        bool lit = enabled || selected;
        if (button.targetGraphic != null) button.targetGraphic.color = lit ? ButtonColor : DisabledButtonColor;
        Outline outline = button.GetComponent<Outline>();
        if (outline != null) outline.enabled = lit;
        Text label = button.GetComponentInChildren<Text>();
        if (label != null) label.color = lit ? Body : DisabledTextColor;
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
        colors.disabledColor = Color.white; // the disabled look comes from SetEnabled (fill, border, text)
        button.colors = colors;
        if (onClick != null) button.onClick.AddListener(onClick);
        Text text = NewText("Label", rect, Body, FontStyle.Bold, TextAnchor.MiddleCenter, 11);
        text.text = label;
        text.resizeTextForBestFit = true; // narrow (compact) buttons shrink their label, never below 9 px
        text.resizeTextMinSize = 9;
        text.resizeTextMaxSize = 11;
        Stretch(text.rectTransform);
        return button;
    }
}
