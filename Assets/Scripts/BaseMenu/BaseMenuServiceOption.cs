using System;
using System.Collections.Generic;
using Ironveil.Economy;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Base Management Menu: one Row 2 service option - Box 8 Resource Boosting, Box 9 Half-Time Builds or Box 10 Immediate
/// Resources (Row2ServiceOptionConfig.kind). Added by BaseMenuBootstrap next to BaseMenuView, one component per box.
///
/// The cell shows the option artwork and a badge with the live state (price, cooldown, active boosts). Unavailable
/// states dim the artwork. Hover shows the shared info panel. A click:
///   Box 8  opens the docked BaseMenuResourceBoostWindow (resource and hours selection, purchase);
///   Box 9  buys a Half-Time Build for the menu's base (HalfTimeBuilds.TryAccelerate);
///   Box 10 buys the Immediate Resources package (ImmediateResources.TryPurchase).
/// All rules, validation and transactions are the services'; this class only presents and forwards. A purchase starts
/// a short per-base click guard, so a double click never buys twice.
/// </summary>
// No DisallowMultipleComponent: BaseMenuBootstrap adds one component per box (three on the same host).
[DefaultExecutionOrder(1034)] // after BaseMenuView (1020) has positioned the panel
[AddComponentMenu("")]
public sealed class BaseMenuServiceOption : MonoBehaviour
{
    public const string IconNamePrefix = "Row 2 Service Icon ";
    public const string BadgeNamePrefix = "Row 2 Service Badge ";
    /// <summary>Artwork tint while the option cannot be used (not owned, cooldown, nothing to accelerate, ...).</summary>
    public static readonly Color UnavailableIconTint = BaseMenuFlakUpgradeOption.MaxLevelIconTint;

    [SerializeField] private Row2ServiceKind kind;
    [SerializeField] private bool configured;

    private Row2ServiceOptionConfig config;
    private BaseMenuView view;
    private BaseMenuCell cell;
    private Image icon;
    private RectTransform badge;
    private Text badgeText;
    private BaseMenuInfoPanel info;
    private BaseMenuResourceBoostWindow window;
    private bool hovered;
    private bool reportedMissing;
    private BaseController guardBase;
    private float guardUntil;
    private string feedback;
    private BaseController feedbackBase;
    private readonly List<KeyValuePair<string, string>> rows = new List<KeyValuePair<string, string>>(10);

    public Row2ServiceKind Kind => kind;
    public Row2ServiceOptionConfig Config => config;
    public BaseMenuCell Cell => cell;
    public Image Icon => icon;
    public Text BadgeText => badgeText;
    public BaseMenuInfoPanel Info => info;
    /// <summary>Box 8 only: the docked boost window.</summary>
    public BaseMenuResourceBoostWindow Window => window;
    public string LastFeedback => feedback;
    public HalfTimeBuildResult LastHalfTimeResult { get; private set; } = HalfTimeBuildResult.Available;
    public ImmediateResourcesResult LastImmediateResult { get; private set; } = ImmediateResourcesResult.Available;

    /// <summary>The option of <paramref name="optionKind"/> on <paramref name="host"/>, or null.</summary>
    public static BaseMenuServiceOption Find(GameObject host, Row2ServiceKind optionKind)
    {
        if (host == null) return null;
        foreach (BaseMenuServiceOption o in host.GetComponents<BaseMenuServiceOption>())
            if (o.configured && o.kind == optionKind) return o;
        return null;
    }

    /// <summary>Sets which box this component is (called once by BaseMenuBootstrap right after AddComponent).</summary>
    public void Configure(Row2ServiceKind optionKind)
    {
        kind = optionKind;
        configured = true;
        config = null;
        TryBind();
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
        foreach (Component c in new Component[] { icon, badge })
        {
            if (c == null) continue;
            if (Application.isPlaying) Destroy(c.gameObject);
            else DestroyImmediate(c.gameObject);
        }
    }

    // ------------------------------------------------------------------ binding

    public bool TryBind()
    {
        if (!configured) return false;
        if (config == null) config = Resources.Load<Row2ServiceOptionConfig>(Row2ServiceOptionConfig.ResourcePathFor(kind));
        if (config == null)
        {
            if (!reportedMissing)
            {
                reportedMissing = true;
                Debug.LogError($"BaseMenuServiceOption: config missing (Resources/{Row2ServiceOptionConfig.ResourcePathFor(kind)}); the {kind} box stays empty.", this);
            }

            return false;
        }

        BaseMenuView target = GetComponent<BaseMenuView>();
        if (target == null) target = BaseMenuView.Instance;
        if (target == null || !target.IsBuilt) return false;
        BaseMenuCell slot = target.GetSlot(config.row, config.column);
        if (slot == null)
        {
            if (!reportedMissing)
            {
                reportedMissing = true;
                Debug.LogError($"BaseMenuServiceOption: no menu slot at row {config.row}, column {config.column}.", this);
            }

            return false;
        }

        if (view != target)
        {
            Unbind();
            view = target;
            view.CellHoverChanged += OnCellHoverChanged;
            view.CellClicked += OnCellClicked;
        }

        if (cell != slot || icon == null)
        {
            cell = slot;
            PlaceCellContent();
            hovered = cell.IsHovered;
        }

        if (view.Canvas != null)
        {
            if (info == null) info = new BaseMenuInfoPanel(view.Canvas.transform);
            if (window == null && kind == Row2ServiceKind.ResourceBoosting) window = new BaseMenuResourceBoostWindow(view.Canvas.transform, config);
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
        foreach (Component c in new Component[] { icon, badge })
            if (c != null) { if (Application.isPlaying) Destroy(c.gameObject); else DestroyImmediate(c.gameObject); }

        Rect px = view.Layout.GetSlotPixelRect(config.row, config.column);
        float pad = Mathf.Clamp01(config.cellPadding);
        float padX = px.width > 0f ? pad * px.height / px.width : 0f;

        RectTransform iconRect = NewRect(IconNamePrefix + kind, cell.Content);
        iconRect.anchorMin = new Vector2(padX, pad);
        iconRect.anchorMax = new Vector2(1f - padX, 1f - pad);
        icon = iconRect.gameObject.AddComponent<Image>();
        icon.sprite = config.artwork;
        icon.preserveAspect = true;
        icon.raycastTarget = false; // hover and clicks belong to the cell
        icon.enabled = config.artwork != null;

        // Badge: same look as the Row 1 / Row 2 building badges (dark strip, gold best-fit text).
        badge = NewRect(BadgeNamePrefix + kind, cell.Content);
        badge.anchorMin = new Vector2(0.02f, 0.03f); // UI refinement: wider, taller badge (larger best-fit text)
        badge.anchorMax = new Vector2(0.98f, 0.34f);
        Image back = badge.gameObject.AddComponent<Image>();
        back.color = new Color(0.04f, 0.06f, 0.08f, 0.82f);
        back.raycastTarget = false;
        RectTransform label = NewRect("Label", badge);
        label.anchorMin = Vector2.zero;
        label.anchorMax = Vector2.one;
        label.offsetMin = new Vector2(2f, 0f);
        label.offsetMax = new Vector2(-2f, 0f);
        badgeText = label.gameObject.AddComponent<Text>();
        badgeText.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        badgeText.alignment = TextAnchor.MiddleCenter;
        badgeText.color = BaseMenuInfoPanel.Gold;
        badgeText.fontStyle = FontStyle.Bold;
        badgeText.resizeTextForBestFit = true;
        badgeText.resizeTextMinSize = 4;
        badgeText.resizeTextMaxSize = 40;
        badgeText.raycastTarget = false;
        label.gameObject.AddComponent<Outline>().effectColor = new Color(0f, 0f, 0f, 0.9f);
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

    /// <summary>A click on the cell for the menu's base (tests call it directly).</summary>
    public void HandleClick(BaseContext selected)
    {
        BaseController controller = selected != null ? selected.Controller : null;
        switch (kind)
        {
            case Row2ServiceKind.ResourceBoosting:
                if (controller == null || window == null) return;
                CloseOtherWindows();
                window.Open(controller);
                info?.Hide();
                return;

            case Row2ServiceKind.HalfTimeBuilds:
            {
                if (IsGuarded(controller)) { LastHalfTimeResult = HalfTimeBuildResult.SpendFailed; return; }
                HalfTimeBuildQuote q = HalfTimeBuilds.Evaluate(controller);
                if (!q.CanBuy)
                {
                    LastHalfTimeResult = q.status;
                    SetFeedback(controller, HalfTimeStatusText(q));
                    return;
                }

                LastHalfTimeResult = HalfTimeBuilds.TryAccelerate(controller);
                if (LastHalfTimeResult == HalfTimeBuildResult.Accelerated)
                {
                    StartGuard(controller);
                    SetFeedback(controller, $"{q.itemLabel}: {HalfTimeBuilds.FormatDuration(q.remainingSeconds)} -> {HalfTimeBuilds.FormatDuration(q.newRemainingSeconds)}{AlsoHalved(q)} for {q.goldCost} Gold.");
                }
                else
                {
                    HalfTimeBuildQuote after = HalfTimeBuilds.Evaluate(controller);
                    after.status = LastHalfTimeResult;
                    SetFeedback(controller, "Half-Time Build failed: " + HalfTimeStatusText(after));
                }

                return;
            }

            case Row2ServiceKind.ImmediateResources:
            {
                if (IsGuarded(controller)) { LastImmediateResult = ImmediateResourcesResult.SpendFailed; return; }
                ImmediateResourcesQuote q = ImmediateResources.Evaluate(controller);
                if (!q.CanBuy)
                {
                    LastImmediateResult = q.status;
                    SetFeedback(controller, ImmediateStatusText(q));
                    return;
                }

                LastImmediateResult = ImmediateResources.TryPurchase(controller);
                if (LastImmediateResult == ImmediateResourcesResult.Purchased)
                {
                    StartGuard(controller);
                    SetFeedback(controller, $"Immediate Resources delivered for {ImmediateResourcesRules.GoldPrice} Gold. Next purchase in {ImmediateResources.FormatCooldown(ImmediateResourcesRules.Cooldown)}.");
                }
                else
                {
                    ImmediateResourcesQuote after = ImmediateResources.Evaluate(controller);
                    after.status = LastImmediateResult;
                    SetFeedback(controller, "Purchase failed: " + ImmediateStatusText(after));
                }

                return;
            }
        }
    }

    private bool IsGuarded(BaseController controller) =>
        controller != null && ReferenceEquals(controller, guardBase) && Time.realtimeSinceStartup < guardUntil;

    private void StartGuard(BaseController controller)
    {
        guardBase = controller;
        guardUntil = Time.realtimeSinceStartup + (config != null ? config.clickGuardSeconds : 0f);
    }

    private void SetFeedback(BaseController controller, string text)
    {
        feedbackBase = controller;
        feedback = text;
    }

    /// <summary>Closes the Row 1 Box 10 production-queue window (one docked window at a time).</summary>
    private void CloseOtherWindows()
    {
        BaseMenuProductionQueueOption queue = view != null ? view.GetComponent<BaseMenuProductionQueueOption>() : null;
        if (queue == null && BaseMenuView.Instance != null) queue = BaseMenuView.Instance.GetComponent<BaseMenuProductionQueueOption>();
        if (queue != null && queue.Window != null && queue.Window.IsOpen) queue.Window.Close();
    }

    // ------------------------------------------------------------------ refresh

    private void LateUpdate()
    {
        if (view == null || cell == null) TryBind();
        Refresh();
    }

    public void Refresh()
    {
        if (config == null || cell == null || view == null || badgeText == null) return;
        BaseMenuController controller = BaseMenuController.Instance;
        BaseContext selected = controller != null ? controller.SelectedContext : null;
        BaseController selectedBase = selected != null ? selected.Controller : null;
        ResourceManager resources = ResourceManager.Instance;
        if (!ReferenceEquals(feedbackBase, selectedBase)) { feedback = null; feedbackBase = null; }

        string badgeLabel;
        bool available;
        BaseMenuInfoPanel.Content content;
        switch (kind)
        {
            case Row2ServiceKind.ResourceBoosting:
                badgeLabel = BoostBadge(selectedBase, resources);
                available = selectedBase != null && selectedBase.IsPlayerOwned;
                content = BuildBoostContent(config, selectedBase, resources, rows);
                break;
            case Row2ServiceKind.HalfTimeBuilds:
            {
                HalfTimeBuildQuote q = HalfTimeBuilds.Evaluate(selectedBase, resources);
                badgeLabel = HalfTimeBadge(q);
                available = q.CanBuy;
                content = BuildHalfTimeContent(config, q, rows);
                break;
            }
            default:
            {
                ImmediateResourcesQuote q = ImmediateResources.Evaluate(selectedBase, resources);
                badgeLabel = ImmediateBadge(q);
                available = q.CanBuy;
                content = BuildImmediateContent(config, q, rows);
                break;
            }
        }

        badge.gameObject.SetActive(!string.IsNullOrEmpty(badgeLabel));
        badgeText.text = badgeLabel ?? string.Empty;
        icon.color = available ? Color.white : UnavailableIconTint;

        // The Box 8 window belongs to one base: it closes when the menu closes or shows another base.
        if (window != null && window.IsOpen)
        {
            BaseMenuProductionQueueOption queue = view.GetComponent<BaseMenuProductionQueueOption>();
            bool queueOpen = queue != null && queue.Window != null && queue.Window.IsOpen; // one docked window at a time
            if (queueOpen || controller == null || !controller.IsMenuVisible || !ReferenceEquals(window.Base, selectedBase)) window.Close();
            else window.Refresh(view);
        }

        if (info == null) return;
        bool visible = hovered && view.IsShown && cell.IsHovered && (window == null || !window.IsOpen);
        if (!visible)
        {
            info.Hide();
            return;
        }

        string identity = selected != null ? $"{selected.BaseName} ({selected.BaseId})" : "Open the menu on a base.";
        content.footer = string.IsNullOrEmpty(feedback) ? identity : feedback + "\n" + identity;
        Rect panel = view.PanelScreenRect;
        info.Show(content, CellScreenRect(), panel, view.ScreenSize, BaseMenuFlakUpgradeOption.InfoWidth(panel.height));
    }

    public Rect CellScreenRect()
    {
        Rect panel = view.PanelScreenRect;
        Rect px = view.Layout.GetSlotPixelRect(config.row, config.column);
        Vector2 art = view.Layout.artworkSize;
        float sx = panel.width / Mathf.Max(1f, art.x);
        float sy = panel.height / Mathf.Max(1f, art.y);
        return new Rect(panel.x + px.xMin * sx, panel.y + (art.y - px.yMax) * sy, px.width * sx, px.height * sy);
    }

    // ------------------------------------------------------------------ pure texts (tests)

    private static string N(long value) => ResourceHudFormat.Amount(value);


    /// <summary>Box 8 badge: "2x ACTIVE (n)" while boosts run, "BOOST" otherwise; none without a base or on a foreign base. Pure.</summary>
    public static string BoostBadge(BaseController controller, ResourceManager resources)
    {
        if (controller == null) return null;
        if (!controller.IsPlayerOwned) return "NOT YOUR BASE";
        int active = resources != null && resources.Boosts != null ? resources.Boosts.ActiveCount : 0;
        return active > 0 ? $"2x ACTIVE ({active})" : "BOOST";
    }

    /// <summary>Box 9 badge: "HALF - 6 GOLD" when something can be accelerated, otherwise the state. Pure.</summary>
    public static string HalfTimeBadge(HalfTimeBuildQuote q)
    {
        switch (q.status)
        {
            case HalfTimeBuildResult.Available:
            case HalfTimeBuildResult.InsufficientGold: return $"HALF - {q.goldCost} GOLD";
            case HalfTimeBuildResult.NothingUnderConstruction: return "NO BUILD";
            case HalfTimeBuildResult.NotOwned: return "NOT YOUR BASE";
            case HalfTimeBuildResult.BaseDestroyed: return "BASE DESTROYED";
            default: return null;
        }
    }

    /// <summary>Box 10 badge: "BUY - 45 GOLD", "WAIT 2d 23h" (short, readable in the cell) or "NOT ELIGIBLE". Pure.</summary>
    public static string ImmediateBadge(ImmediateResourcesQuote q)
    {
        switch (q.status)
        {
            case ImmediateResourcesResult.Available:
            case ImmediateResourcesResult.InsufficientGold: return $"BUY - {ImmediateResourcesRules.GoldPrice} GOLD";
            case ImmediateResourcesResult.OnCooldown: return "WAIT " + ImmediateResources.FormatCooldownShort(q.cooldownRemaining);
            case ImmediateResourcesResult.NotEligible: return "NOT ELIGIBLE";
            case ImmediateResourcesResult.NotOwned: return "NOT YOUR BASE";
            case ImmediateResourcesResult.BaseDestroyed: return "BASE DESTROYED";
            default: return null;
        }
    }

    /// <summary>Box 8 hover value of one resource: "2x - 3h 12m 00s left - 1 Gold/h" or "Inactive - 2 Gold/h". Pure.</summary>
    public static string BoostHoverValue(ResourceManager resources, ResourceType resource, AccelerationQuote price)
    {
        string rate = (price.valid ? price.goldPerHour : ProductionAccelerationPricing.NormalGoldPerHour(resource)) + " Gold/h";
        if (resources == null || resources.Boosts == null || !resources.Boosts.IsActive(resource)) return "Inactive - " + rate;
        return $"2x - {HalfTimeBuilds.FormatDuration(resources.Boosts.Remaining(resource).TotalSeconds)} left - {rate}";
    }

    /// <summary>Box 8 status of one resource: "2x ACTIVE - 3h 12m 00s left" or "Inactive". Pure.</summary>
    public static string BoostStatusText(ResourceManager resources, ResourceType resource)
    {
        if (resources == null || resources.Boosts == null || !resources.Boosts.IsActive(resource)) return "Inactive";
        return $"2x ACTIVE - {HalfTimeBuilds.FormatDuration(resources.Boosts.Remaining(resource).TotalSeconds)} left";
    }

    /// <summary>"Aluminium 1 Gold/h (optimised, normal 3)" / "Iron 2 Gold/h (discount rate pending)" / "Concrete 1 Gold/h". Pure.</summary>
    public static string RateText(AccelerationQuote price, ResourceType resource)
    {
        long normal = ProductionAccelerationPricing.NormalGoldPerHour(resource);
        if (!price.valid) return $"{normal} Gold/h";
        if (price.discounted) return $"{price.goldPerHour} Gold/h (Resource Optimiser, normal {normal})";
        if (price.discountRatePending) return $"{price.goldPerHour} Gold/h (Resource Optimiser discount rate pending)";
        return $"{price.goldPerHour} Gold/h";
    }

    public static BaseMenuInfoPanel.Content BuildBoostContent(Row2ServiceOptionConfig config, BaseController controller, ResourceManager resources,
        List<KeyValuePair<string, string>> rowBuffer)
    {
        rowBuffer.Clear();
        var content = new BaseMenuInfoPanel.Content
        {
            title = "RESOURCE BOOSTING",
            preview = config != null ? config.artwork : null,
            description = config != null ? config.description : string.Empty,
            rows = rowBuffer,
        };

        if (controller == null) { content.description = "Open the menu on a base to boost production."; return content; }
        if (!controller.IsPlayerOwned) { content.title = "RESOURCE BOOSTING UNAVAILABLE"; content.description = "Unavailable: you do not control this base."; return content; }

        foreach (ResourceType r in ResourceBoostRules.Resources)
        {
            AccelerationQuote price = ProductionAccelerationPricing.Quote(controller, r, 1);
            rowBuffer.Add(new KeyValuePair<string, string>(r.ToString(), BoostHoverValue(resources, r, price)));
        }

        rowBuffer.Add(new KeyValuePair<string, string>("Effect", $"{ResourceBoostRules.ProductionMultiplier}x production"));
        rowBuffer.Add(new KeyValuePair<string, string>("Max duration", $"{ResourceBoostRules.MaxHours} hours remaining"));
        rowBuffer.Add(new KeyValuePair<string, string>("Boosted storage", "Concrete 1.5B, others 600M"));
        rowBuffer.Add(new KeyValuePair<string, string>("Availability", "Click to choose"));
        return content;
    }

    /// <summary>", P-38 Lightning: 1m 40s -> 50s" for an aircraft halved by the same purchase; otherwise empty. Pure.</summary>
    private static string AlsoHalved(HalfTimeBuildQuote q) => q.alsoLabel == null ? string.Empty
        : $", {q.alsoLabel}: {HalfTimeBuilds.FormatDuration(q.alsoRemainingSeconds)} -> {HalfTimeBuilds.FormatDuration(q.alsoNewRemainingSeconds)}";

    public static string HalfTimeStatusText(HalfTimeBuildQuote q)
    {
        switch (q.status)
        {
            case HalfTimeBuildResult.Available: return $"Available: click to halve {q.itemLabel}'s{(q.alsoLabel != null ? $" and {q.alsoLabel}'s" : string.Empty)} remaining time for {q.goldCost} Gold.";
            case HalfTimeBuildResult.Accelerated: return "Accelerated.";
            case HalfTimeBuildResult.InvalidBase: return "Open the menu on a base.";
            case HalfTimeBuildResult.NotOwned: return "Unavailable: you do not control this base.";
            case HalfTimeBuildResult.BaseDestroyed: return "Base destroyed: it has no surviving Flak turrets.";
            case HalfTimeBuildResult.NothingUnderConstruction: return "Nothing is under construction on this base.";
            case HalfTimeBuildResult.NoResourceSystem: return "Unavailable: the resource system is not running.";
            case HalfTimeBuildResult.InsufficientGold: return $"Not enough Gold: {N(q.goldCost)} needed, {N(q.goldBalance)} available.";
            case HalfTimeBuildResult.SpendFailed: return "The Gold could not be spent; nothing changed.";
            case HalfTimeBuildResult.AccelerateFailed: return "The timer could not be changed; the Gold was refunded.";
            default: return q.status.ToString();
        }
    }

    public static BaseMenuInfoPanel.Content BuildHalfTimeContent(Row2ServiceOptionConfig config, HalfTimeBuildQuote q, List<KeyValuePair<string, string>> rowBuffer)
    {
        rowBuffer.Clear();
        var content = new BaseMenuInfoPanel.Content
        {
            title = q.status == HalfTimeBuildResult.Available || q.status == HalfTimeBuildResult.InsufficientGold
                ? $"HALF-TIME BUILD ({q.goldCost} GOLD)" : "HALF-TIME BUILDS",
            preview = config != null ? config.artwork : null,
            description = config != null ? config.description : string.Empty,
            rows = rowBuffer,
        };

        if (q.kind != ConstructionItemKind.None)
        {
            rowBuffer.Add(new KeyValuePair<string, string>("Item", q.itemLabel));
            rowBuffer.Add(new KeyValuePair<string, string>("Remaining", HalfTimeBuilds.FormatDuration(q.remainingSeconds)));
            rowBuffer.Add(new KeyValuePair<string, string>("Cost", $"{q.goldCost} Gold"));
            rowBuffer.Add(new KeyValuePair<string, string>("After purchase", HalfTimeBuilds.FormatDuration(q.newRemainingSeconds)));
            if (q.alsoLabel != null)
                rowBuffer.Add(new KeyValuePair<string, string>("Also halved", $"{q.alsoLabel}, {HalfTimeBuilds.FormatDuration(q.alsoRemainingSeconds)} -> {HalfTimeBuilds.FormatDuration(q.alsoNewRemainingSeconds)}"));
            if (q.waitingOrders > 0)
                rowBuffer.Add(new KeyValuePair<string, string>("Waiting", $"{q.waitingOrders} order{(q.waitingOrders == 1 ? "" : "s")} (not accelerated)"));
            rowBuffer.Add(new KeyValuePair<string, string>("Your Gold", N(q.goldBalance)));
        }

        rowBuffer.Add(new KeyValuePair<string, string>("Availability", HalfTimeAvailability(q)));
        if (q.status != HalfTimeBuildResult.Available) content.description += "\n" + HalfTimeStatusText(q);
        return content;
    }

    public static string HalfTimeAvailability(HalfTimeBuildQuote q)
    {
        switch (q.status)
        {
            case HalfTimeBuildResult.Available: return $"Click to halve ({q.goldCost} Gold)";
            case HalfTimeBuildResult.InsufficientGold: return $"Need {N(q.goldCost - q.goldBalance)} more Gold";
            case HalfTimeBuildResult.NothingUnderConstruction: return "Nothing under construction";
            case HalfTimeBuildResult.NotOwned: return "Not your base";
            case HalfTimeBuildResult.BaseDestroyed: return "Base destroyed";
            default: return "Unavailable";
        }
    }

    public static string ImmediateStatusText(ImmediateResourcesQuote q)
    {
        switch (q.status)
        {
            case ImmediateResourcesResult.Available: return $"Available: click to buy the package for {ImmediateResourcesRules.GoldPrice} Gold.";
            case ImmediateResourcesResult.Purchased: return "Purchased.";
            case ImmediateResourcesResult.InvalidBase: return "Open the menu on a base.";
            case ImmediateResourcesResult.NotOwned: return "Unavailable: you do not control this base.";
            case ImmediateResourcesResult.BaseDestroyed: return "Base destroyed: it has no surviving Flak turrets.";
            case ImmediateResourcesResult.NoResourceSystem: return "Unavailable: the resource system is not running.";
            case ImmediateResourcesResult.OnCooldown: return $"On cooldown: next purchase in {ImmediateResources.FormatCooldown(q.cooldownRemaining)}.";
            case ImmediateResourcesResult.NotEligible:
                return $"Not eligible: {string.Join(", ", q.overThreshold)} at or above {N(ImmediateResourcesRules.EligibilityThreshold)}. All four must be below it.";
            case ImmediateResourcesResult.InsufficientGold:
                return $"Not enough Gold: {N(ImmediateResourcesRules.GoldPrice)} needed, {N(q.goldBalance)} available.";
            case ImmediateResourcesResult.SpendFailed: return "The Gold could not be spent; nothing changed.";
            case ImmediateResourcesResult.GrantFailed: return "The package could not be delivered; the Gold was refunded.";
            default: return q.status.ToString();
        }
    }

    public static BaseMenuInfoPanel.Content BuildImmediateContent(Row2ServiceOptionConfig config, ImmediateResourcesQuote q, List<KeyValuePair<string, string>> rowBuffer)
    {
        rowBuffer.Clear();
        var content = new BaseMenuInfoPanel.Content
        {
            title = q.status == ImmediateResourcesResult.OnCooldown ? "IMMEDIATE RESOURCES - COOLDOWN"
                : $"IMMEDIATE RESOURCES ({ImmediateResourcesRules.GoldPrice} GOLD)",
            preview = config != null ? config.artwork : null,
            description = config != null ? config.description : string.Empty,
            rows = rowBuffer,
        };

        foreach (KeyValuePair<ResourceType, long> p in ImmediateResourcesRules.Package)
            rowBuffer.Add(new KeyValuePair<string, string>(p.Key.ToString(), "+" + N(p.Value)));
        rowBuffer.Add(new KeyValuePair<string, string>("Price", $"{ImmediateResourcesRules.GoldPrice} Gold"));
        rowBuffer.Add(new KeyValuePair<string, string>("Eligibility", q.overThreshold != null && q.overThreshold.Count > 0
            ? $"Not eligible ({string.Join(", ", q.overThreshold)} >= {N(ImmediateResourcesRules.EligibilityThreshold)})"
            : $"Eligible (all below {N(ImmediateResourcesRules.EligibilityThreshold)})"));
        rowBuffer.Add(new KeyValuePair<string, string>("Cooldown", q.cooldownRemaining > TimeSpan.Zero
            ? ImmediateResources.FormatCooldown(q.cooldownRemaining) + " remaining" : "Ready (3 days after each purchase)"));
        rowBuffer.Add(new KeyValuePair<string, string>("Availability", ImmediateAvailability(q)));
        if (q.status != ImmediateResourcesResult.Available) content.description += "\n" + ImmediateStatusText(q);
        return content;
    }

    public static string ImmediateAvailability(ImmediateResourcesQuote q)
    {
        switch (q.status)
        {
            case ImmediateResourcesResult.Available: return $"Click to buy ({ImmediateResourcesRules.GoldPrice} Gold)";
            case ImmediateResourcesResult.InsufficientGold: return $"Need {N(ImmediateResourcesRules.GoldPrice - q.goldBalance)} more Gold";
            case ImmediateResourcesResult.OnCooldown: return "On cooldown";
            case ImmediateResourcesResult.NotEligible: return "Not eligible";
            case ImmediateResourcesResult.NotOwned: return "Not your base";
            case ImmediateResourcesResult.BaseDestroyed: return "Base destroyed";
            default: return "Unavailable";
        }
    }
}
