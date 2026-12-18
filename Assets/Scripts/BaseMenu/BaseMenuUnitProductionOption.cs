using System.Collections.Generic;
using Ironveil.Economy;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Base Management Menu: a troop production option (one per UnitCatalog entry, e.g. Row 3 "Light" Box 1 =
/// Panzerkampfwagen 35(t)). Added by BaseMenuBootstrap next to BaseMenuView; the cell comes from the definition's
/// category row and box, so new units need no menu code.
///
/// Mirrors Row 1 Box 2 (Build Additional Flaks): the unit artwork inside the cell, the shared BaseMenuInfoPanel on
/// hover (name, artwork, category, statistics, each cost against the current balance, production time, queue,
/// availability), a progress strip while the base is producing, and protected clicks (the click must be for the base
/// the cell was showing, not in the frame it changed, plus a double-click guard). Everything shown and every click goes
/// through UnitProductionRules, so the menu never spends resources or creates units itself.
/// Only units the selected base may manufacture are displayed (central UnitEligibilityTable, by base type): at an
/// ineligible base the cell shows no artwork, no hover panel and no progress, and a click does nothing (the backend
/// refuses it the same way a direct call is refused).
/// Row 3 (2026-12-03): a registered unit whose specification is incomplete (SpecificationsUnresolved: BT-7, T-70,
/// Tetrarch) or whose production rules are not decided (ProductionRulesUndecided: no eligibility entry) is still
/// SHOWN - dimmed artwork, a "SPECS PENDING" / "RULES PENDING" strip, a hover panel listing every value with
/// "UNRESOLVED" where the design has not supplied it - but a click never produces anything.
/// The strip under each box shows that unit: its time left while it is the order in production, "QUEUED n" while
/// orders of it wait behind another unit.
/// </summary>
// One component PER CATALOG UNIT on the menu host (BaseMenuBootstrap adds them): multiple components are intended.
[DefaultExecutionOrder(1030)] // after BaseMenuView (1020) has positioned the panel
[AddComponentMenu("")]
public sealed class BaseMenuUnitProductionOption : MonoBehaviour
{
    public const string IconName = "Unit Production Icon";
    public const string ProgressName = "Unit Production Progress";
    public const float ClickGuardSeconds = 0.35f;
    public const float CellPadding = 0.06f;

    [SerializeField] private UnitDefinition definition;

    private BaseMenuView view;
    private BaseMenuCell cell;
    private int row = -1, column = -1;
    private Image icon;
    private BaseMenuInfoPanel info;
    private bool hovered;
    private bool reportedMissing;
    private readonly List<KeyValuePair<string, string>> rows = new List<KeyValuePair<string, string>>(10);

    private RectTransform progressRoot;
    private Image progressFill;
    private Text progressText;

    private BaseController shownBase;
    private int shownQueued;
    private bool hasShown;
    private int shownChangedFrame = -1;

    private BaseController feedbackBase;
    private string feedback;
    private BaseController guardBase;
    private float guardUntil;
    private string shownKey;

    public UnitDefinition Definition => definition;
    public BaseMenuCell Cell => cell;
    public Image Icon => icon;
    public BaseMenuInfoPanel Info => info;
    public RectTransform Progress => progressRoot;
    public Text ProgressText => progressText;
    public int Row => row;
    public int Column => column;
    public UnitProductionQuote CurrentQuote { get; private set; }
    public BaseController ShownBase => hasShown ? shownBase : null;
    public UnitProductionResult LastClickResult { get; private set; } = UnitProductionResult.Available;
    public string LastFeedback => feedback;

    /// <summary>The option of <paramref name="def"/> on the menu host, or null.</summary>
    public static BaseMenuUnitProductionOption Find(GameObject host, UnitDefinition def)
    {
        if (host == null) return null;
        foreach (BaseMenuUnitProductionOption o in host.GetComponents<BaseMenuUnitProductionOption>())
            if (o.definition == def) return o;
        return null;
    }

    public void Configure(UnitDefinition def)
    {
        definition = def;
        cell = null;
        TryBind();
    }

    private void OnEnable() => TryBind();

    private void OnDisable() => Unbind();

    private void OnDestroy()
    {
        Unbind();
        info?.Destroy();
        info = null;
        DestroyObject(icon != null ? icon.gameObject : null);
        DestroyObject(progressRoot != null ? progressRoot.gameObject : null);
    }

    private static void DestroyObject(GameObject go)
    {
        if (go == null) return;
        if (Application.isPlaying) Destroy(go);
        else DestroyImmediate(go);
    }

    // ------------------------------------------------------------------ binding

    /// <summary>Resolves the definition's cell (category row, box) once the view is built. Idempotent.</summary>
    public bool TryBind()
    {
        if (definition == null) return false;
        BaseMenuView target = GetComponent<BaseMenuView>();
        if (target == null) target = BaseMenuView.Instance;
        if (target == null || !target.IsBuilt) return false;

        if (!ResolveCell(target.Layout, definition, out int r, out int c))
        {
            if (!reportedMissing)
            {
                reportedMissing = true;
                Debug.LogError($"BaseMenuUnitProductionOption: no {definition.menuCategory} box {definition.menuBox} in the menu layout.", this);
            }

            return false;
        }

        BaseMenuCell slot = target.GetSlot(r, c);
        if (slot == null) return false;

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
            row = r;
            column = c;
            PlaceIcon();
            PlaceProgress();
            hovered = cell.IsHovered;
            shownKey = null;
        }

        if (info == null && view.Canvas != null) info = new BaseMenuInfoPanel(view.Canvas.transform);
        return true;
    }

    /// <summary>Grid row / column of a definition: the row of its category, the box counted after the folder header.</summary>
    public static bool ResolveCell(BaseMenuGridLayout layout, UnitDefinition def, out int r, out int c)
    {
        r = c = -1;
        if (layout == null || def == null) return false;
        for (int i = 0; i < layout.RowCount; i++)
        {
            BaseMenuRowDefinition rowDef = layout.rows[i];
            if (rowDef == null || rowDef.kind != BaseMenuRowKind.Category || rowDef.category != def.menuCategory) continue;
            int col = rowDef.firstSlotColumn + def.menuBox - 1;
            if (col < rowDef.firstSlotColumn || col >= layout.ColumnCount) return false;
            r = i;
            c = col;
            return true;
        }

        return false;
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
        info?.Hide();
    }

    private void PlaceIcon()
    {
        DestroyObject(icon != null ? icon.gameObject : null);
        icon = null;
        GameObject go = new GameObject(IconName, typeof(RectTransform));
        go.layer = 5;
        RectTransform rect = (RectTransform)go.transform;
        rect.SetParent(cell.Content, false);
        rect.pivot = new Vector2(0.5f, 0.5f);
        rect.offsetMin = Vector2.zero;
        rect.offsetMax = Vector2.zero;
        Rect px = view.Layout.GetSlotPixelRect(row, column);
        float padX = px.width > 0f ? CellPadding * px.height / px.width : 0f;
        rect.anchorMin = new Vector2(padX, CellPadding);
        rect.anchorMax = new Vector2(1f - padX, 1f - CellPadding);
        icon = go.AddComponent<Image>();
        icon.sprite = definition.artwork;
        icon.type = Image.Type.Simple;
        icon.preserveAspect = true;
        icon.color = Color.white;
        icon.raycastTarget = false;
    }

    private void PlaceProgress()
    {
        DestroyObject(progressRoot != null ? progressRoot.gameObject : null);
        GameObject root = new GameObject(ProgressName, typeof(RectTransform));
        root.layer = 5;
        progressRoot = (RectTransform)root.transform;
        progressRoot.SetParent(cell.Content, false);
        progressRoot.anchorMin = new Vector2(0.04f, 0.04f);
        progressRoot.anchorMax = new Vector2(0.96f, 0.30f);
        progressRoot.offsetMin = Vector2.zero;
        progressRoot.offsetMax = Vector2.zero;
        Image back = root.AddComponent<Image>();
        back.color = new Color(0.04f, 0.06f, 0.08f, 0.82f);
        back.raycastTarget = false;

        GameObject fill = new GameObject("Fill", typeof(RectTransform));
        fill.layer = 5;
        RectTransform fillRect = (RectTransform)fill.transform;
        fillRect.SetParent(progressRoot, false);
        fillRect.anchorMin = Vector2.zero;
        fillRect.anchorMax = new Vector2(0f, 1f);
        fillRect.offsetMin = Vector2.zero;
        fillRect.offsetMax = Vector2.zero;
        progressFill = fill.AddComponent<Image>();
        progressFill.color = new Color(BaseMenuInfoPanel.Gold.r, BaseMenuInfoPanel.Gold.g, BaseMenuInfoPanel.Gold.b, 0.85f);
        progressFill.raycastTarget = false;

        GameObject label = new GameObject("Label", typeof(RectTransform));
        label.layer = 5;
        RectTransform labelRect = (RectTransform)label.transform;
        labelRect.SetParent(progressRoot, false);
        labelRect.anchorMin = Vector2.zero;
        labelRect.anchorMax = Vector2.one;
        labelRect.offsetMin = new Vector2(2f, 0f);
        labelRect.offsetMax = new Vector2(-2f, 0f);
        progressText = label.AddComponent<Text>();
        progressText.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        progressText.alignment = TextAnchor.MiddleCenter;
        progressText.color = Color.white;
        progressText.fontStyle = FontStyle.Bold;
        progressText.resizeTextForBestFit = true;
        progressText.resizeTextMinSize = 6;
        progressText.resizeTextMaxSize = 40;
        progressText.raycastTarget = false;
        Outline outline = label.AddComponent<Outline>();
        outline.effectColor = new Color(0f, 0f, 0f, 0.9f);
        root.SetActive(false);
    }

    // ------------------------------------------------------------------ input

    private void OnCellHoverChanged(BaseMenuCell changed, bool isHovered)
    {
        if (changed != cell) return;
        hovered = isHovered;
        Refresh(true);
    }

    private void OnCellClicked(BaseMenuView.CellClick click)
    {
        if (click.cell == null || click.cell != cell) return;
        HandleClick(click.selected);
    }

    /// <summary>A click on the cell for the menu's base: starts ONE production when the rules allow it.</summary>
    public UnitProductionResult HandleClick(BaseContext selected)
    {
        BaseController controller = selected != null ? selected.Controller : null;
        UnitProductionQuote quote = UnitProductionRules.Evaluate(controller, definition);
        UnitProductionResult result;

        if (quote.status == UnitProductionResult.BaseTypeNotAllowed)
        {
            LastClickResult = UnitProductionResult.BaseTypeNotAllowed; // not displayed at this base: nothing happens
            return LastClickResult;
        }

        if (controller != null && ReferenceEquals(controller, guardBase) && Time.realtimeSinceStartup < guardUntil)
        {
            result = UnitProductionResult.StaleRequest; // a double click: ignored, the start message stays
        }
        else if (!hasShown || !ReferenceEquals(controller, shownBase) || Time.frameCount == shownChangedFrame)
        {
            result = UnitProductionResult.StaleRequest;
            SetFeedback(controller, "The menu had not shown this base yet; nothing was produced.");
        }
        else if (controller != null && controller.IsPlayerOwned && ProductionQueueRules.UsesSharedQueue(definition) &&
                 ProductionQueueManager.HasAnyProduction(controller))
        {
            // The base is producing (an active build or waiting items, of ANY troop or Flak): the click opens the queue
            // window for THE CLICKED troop - "how often?" with the live Gold price, its own queue state and CANCEL
            // WAITING - and, always visible below, the ACTIVE build with CANCEL ACTIVE BUILD and the waiting list.
            // Nothing is queued until the player confirms with OK. Root cause of the bug fixed here (2026-12-12): the
            // window opened only for the troop that was itself in production or waiting; a click on ANY OTHER troop (or
            // on Build Flak) while something was being built silently queued one more item, so the active build's
            // cancellation was not reachable from that click.
            result = UnitProductionResult.QueueOptionsOffered;
            BaseMenuProductionQueueOption box10 = BaseMenuProductionQueueOption.Of(view);
            LastQueueWindowOpened = box10 != null && box10.OpenFor(controller, definition);
            LastPromptOpened = false;
            SetFeedback(controller, ProductionQueueManager.IsActiveItem(controller, definition)
                ? $"{definition.displayName} is in production here: cancel it or queue more in the queue window."
                : $"Production is running here: queue {definition.displayName} or cancel the active build in the queue window.");
        }
        else if (!quote.CanStart && !(ProductionQueueRules.UsesSharedQueue(definition) && quote.status == UnitProductionResult.InsufficientResources))
        {
            result = quote.status;
            SetFeedback(controller, StatusText(quote));
        }
        else if (!ProductionQueueRules.UsesSharedQueue(definition))
        {
            // APC / Conquest Truck: never in the shared queue (nor its 300 places); produced directly on the troop line.
            bool busy = controller != null && controller.IsPlayerOwned && ProductionQueueManager.HasAnyProduction(controller);
            result = UnitProductionRules.TryStart(controller, definition, shownQueued);
            // Existing rules, costs and time. While production runs, the queue window also opens on the current
            // construction, so the active build's cancel stays reachable from this click.
            if (busy && result == UnitProductionResult.Started)
            {
                BaseMenuProductionQueueOption box10 = BaseMenuProductionQueueOption.Of(view);
                LastQueueWindowOpened = box10 != null && box10.OpenCurrent(controller);
            }
            else LastQueueWindowOpened = false;
            switch (result)
            {
                case UnitProductionResult.Started:
                    guardBase = controller;
                    guardUntil = Time.realtimeSinceStartup + ClickGuardSeconds;
                    BaseUnitProduction line = UnitProductionRules.GetQueue(controller);
                    bool first = line != null && line.Count == 1;
                    SetFeedback(controller, first
                        ? $"Production started: {definition.displayName}, {FlakBuildOptionConfig.FormatDuration(Mathf.RoundToInt(definition.productionSeconds))} (not in the shared queue)."
                        : $"Queued on the troop line: {definition.displayName} (paid; not in the shared queue).");
                    break;
                case UnitProductionResult.StaleRequest:
                    SetFeedback(controller, "The production queue had already changed; nothing was produced.");
                    break;
                default:
                    UnitProductionQuote after = UnitProductionRules.Evaluate(controller, definition);
                    after.status = result;
                    SetFeedback(controller, "Production not started: " + StatusText(after));
                    break;
            }
        }
        else
        {
            // IDLE base (nothing active, nothing waiting): one troop, no queue fee and no reservation - it pays its price
            // when it starts (at once with the resources; otherwise it waits, paused while the resources are short).
            LastQueueWindowOpened = false;
            ProductionQueueOperation op = ProductionQueueManager.AddTroopOrder(controller, definition, 1, shownQueued);
            result = op.troopStatus;
            switch (result)
            {
                case UnitProductionResult.Started:
                    guardBase = controller;
                    guardUntil = Time.realtimeSinceStartup + ClickGuardSeconds;
                    BaseMenuProductionQueueOption.Of(view)?.Remember(controller, definition);
                    bool producing = ProductionQueueManager.IsActiveItem(controller, definition);
                    BaseProductionQueue q = ProductionQueueManager.GetQueue(controller);
                    bool shortOfResources = !producing && q != null && q.State == ProductionQueueState.AutomaticallyPaused &&
                                            q.PauseReason == ProductionPauseReason.InsufficientResources;
                    SetFeedback(controller, producing
                        ? $"Production started: {definition.displayName}, {FlakBuildOptionConfig.FormatDuration(Mathf.RoundToInt(definition.productionSeconds))}."
                        : shortOfResources
                            ? $"Queued: {definition.displayName} - waiting for resources; it starts (and is paid) automatically when they are there."
                            : $"Queued: {definition.displayName} starts (and is paid) when the items ahead of it in the production queue are done.");
                    break;
                case UnitProductionResult.StaleRequest:
                    SetFeedback(controller, "The production queue had already changed; nothing was produced.");
                    break;
                default:
                    UnitProductionQuote after = UnitProductionRules.Evaluate(controller, definition);
                    after.status = result;
                    SetFeedback(controller, "Production not started: " + StatusText(after));
                    break;
            }
        }

        LastClickResult = result;
        shownKey = null;
        Refresh(true);
        return result;
    }

    /// <summary>True when the last click opened the cancel prompt (tests).</summary>
    public bool LastPromptOpened { get; private set; }
    /// <summary>True when the last click opened the queue window for this troop (QueueOptionsOffered).</summary>
    public bool LastQueueWindowOpened { get; private set; }

    private void SetFeedback(BaseController controller, string text)
    {
        feedbackBase = controller;
        feedback = text;
    }

    // ------------------------------------------------------------------ refresh

    private void LateUpdate()
    {
        if (view == null || icon == null) TryBind();
        Refresh(false);
    }

    public void UpdateInfo() => Refresh(true);

    public void Refresh(bool force)
    {
        if (definition == null || cell == null || icon == null || view == null) return;
        BaseMenuController menu = BaseMenuController.Instance;
        BaseContext selected = menu != null ? menu.SelectedContext : null;
        BaseController selectedBase = selected != null ? selected.Controller : null;
        UnitProductionQuote quote = UnitProductionRules.Evaluate(selectedBase, definition);
        CurrentQuote = quote;

        if (!ReferenceEquals(selectedBase, shownBase) && !ReferenceEquals(feedbackBase, selectedBase))
        {
            feedback = null;
            feedbackBase = null;
        }

        if (!ReferenceEquals(selectedBase, shownBase) || quote.queuedCount != shownQueued) shownChangedFrame = Time.frameCount;
        shownBase = selectedBase;
        shownQueued = quote.queuedCount;
        hasShown = selectedBase != null;

        // Only units this base may manufacture are displayed.
        bool eligible = quote.status != UnitProductionResult.BaseTypeNotAllowed;
        if (icon.gameObject.activeSelf != eligible) icon.gameObject.SetActive(eligible);
        Color tint = IsPending(quote.status) ? PendingTint : Color.white;
        if (icon.color != tint) icon.color = tint;
        UpdateProgress(eligible ? selectedBase : null, quote.status);

        if (info == null) return;
        bool visible = eligible && hovered && view.IsShown && cell.IsHovered;
        if (!visible)
        {
            info.Hide();
            shownKey = null;
            return;
        }

        Rect panel = view.PanelScreenRect;
        Vector2 screen = view.ScreenSize;
        ResourceManager res = ResourceManager.Instance;
        var balances = new System.Text.StringBuilder();
        foreach (UnitCost c in definition.costs) balances.Append(Balance(res, c.resource)).Append(',');
        string key = $"{selected?.BaseId}|{quote.status}|{quote.queuedCount}|{quote.productionState}|{quote.troopsOccupied}|{quote.troopCapacity}|{quote.groupsInUse}|{quote.availableForUnit}|{balances}|{(long)System.Math.Ceiling(quote.currentRemainingSeconds)}|{feedback}|{panel}|{screen}|{ProductionQueueManager.UsedUnits(selectedBase)}";
        if (!force && info.IsShown && key == shownKey) return;

        string shownFeedback = ReferenceEquals(feedbackBase, selectedBase) ? feedback : null;
        info.Show(BuildContent(definition, quote, res, selected != null ? selected.BaseName : null, selected != null ? selected.BaseId : null,
            shownFeedback, rows, UnitProductionRules.GetQueue(selectedBase), selectedBase != null ? ProductionQueueManager.UsedUnits(selectedBase) : -1), CellScreenRect(), panel, screen, BaseMenuFlakBuildOption.InfoWidth(panel.height));
        shownKey = key;
    }

    /// <summary>Dimmed artwork of a registered unit that cannot be produced yet (specification or rules pending).</summary>
    public static readonly Color PendingTint = new Color(0.55f, 0.55f, 0.55f, 0.75f);

    /// <summary>True for the statuses of a shown-but-unproducible unit (specs unresolved, production rules undecided).</summary>
    public static bool IsPending(UnitProductionResult status) =>
        status == UnitProductionResult.SpecificationsUnresolved || status == UnitProductionResult.ProductionRulesUndecided;

    /// <summary>Strip label of a pending unit ("SPECS PENDING" / "RULES PENDING"), null otherwise. Pure.</summary>
    public static string PendingLabel(UnitProductionResult status) =>
        status == UnitProductionResult.SpecificationsUnresolved ? "SPECS PENDING"
        : status == UnitProductionResult.ProductionRulesUndecided ? "RULES PENDING" : null;

    private string progressShown;
    private float progressFillShown = -1f;

    private void UpdateProgress(BaseController selectedBase, UnitProductionResult status)
    {
        if (progressRoot == null) return;
        BaseUnitProduction queue = UnitProductionRules.GetQueue(selectedBase);
        BaseUnitProduction.Order current = queue != null ? queue.Current : null;
        int mine = queue != null ? queue.CountOf(definition) : 0;
        string label = null;
        float fill = 0f;
        if (current != null && current.Definition == definition)
        {
            fill = current.Progress;
            label = ProgressLabel(current.RemainingSeconds, queue.Count - 1, queue.State);
        }
        else if (mine > 0) label = "QUEUED " + ResourceHudFormat.Amount(mine);
        else if (selectedBase != null) label = PendingLabel(status);

        bool active = label != null;
        if (progressRoot.gameObject.activeSelf != active) progressRoot.gameObject.SetActive(active);
        if (!active) return;
        if (!Mathf.Approximately(fill, progressFillShown))
        {
            RectTransform fillRect = progressFill.rectTransform;
            Vector2 max = fillRect.anchorMax;
            max.x = fill;
            fillRect.anchorMax = max;
            progressFillShown = fill;
        }

        if (label != progressShown) progressText.text = progressShown = label;
    }

    /// <summary>"0:42", "0:42  +2", "0:42  +1,299" (current order's time left, orders waiting behind it). Pure; used by tests.</summary>
    public static string ProgressLabel(double remainingSeconds, int waiting)
    {
        long s = (long)System.Math.Ceiling(System.Math.Max(0.0, remainingSeconds));
        string time = s >= 3600 ? $"{s / 3600}:{s % 3600 / 60:00}:{s % 60:00}" : $"{s / 60}:{s % 60:00}";
        return time + (waiting > 0 ? "  +" + ResourceHudFormat.Amount(waiting) : string.Empty);
    }

    /// <summary>The strip label with the line's state: "PAUSED  +299" while capacity is full, "WAITING  +3" while a finished unit waits for space.</summary>
    public static string ProgressLabel(double remainingSeconds, int waiting, BaseUnitProduction.ProductionState state)
    {
        string more = waiting > 0 ? "  +" + ResourceHudFormat.Amount(waiting) : string.Empty;
        switch (state)
        {
            case BaseUnitProduction.ProductionState.WaitingForCapacity: return "PAUSED" + more;
            case BaseUnitProduction.ProductionState.WaitingForFormationSpace: return "WAITING" + more;
            default: return ProgressLabel(remainingSeconds, waiting);
        }
    }

    /// <summary>Hover text of the line's state while it is not simply producing (null otherwise).</summary>
    public static string ProductionStateText(UnitProductionQuote q)
    {
        switch (q.productionState)
        {
            case BaseUnitProduction.ProductionState.WaitingForCapacity:
                return q.groupLimitKnown
                    ? $"Paused: group capacity full ({ResourceHudFormat.Amount(q.troopsOccupied)} / {ResourceHudFormat.Amount(q.troopCapacity)} troops). Resumes when a troop is lost or the Group Limit grows."
                    : "Paused: no Group Limit on this map, so no troop capacity.";
            case BaseUnitProduction.ProductionState.WaitingForFormationSpace: return "Finished: waiting for free formation space in front of the base.";
            case BaseUnitProduction.ProductionState.WaitingForGate: return "Finished: leaving through the gate.";
            default: return null;
        }
    }

    /// <summary>
    /// "12 / 45 troops (9 groups × 5)" for a unit in the shared default groups; "Own groups of 27 - 3 / 9 groups in use"
    /// for a unit with its own group size; "No Group Limit on this map". Pure; used by tests.
    /// </summary>
    public static string CapacityText(UnitProductionQuote q)
    {
        if (!q.groupLimitKnown) return "No Group Limit on this map";
        if (q.unitHasOwnGroups)
            return $"Own groups of {ResourceHudFormat.Amount(q.unitGroupSize)} - {ResourceHudFormat.Amount(q.groupsInUse)} / {ResourceHudFormat.Amount(q.groupLimit)} groups in use, room for {ResourceHudFormat.Amount(q.availableForUnit)} more";
        return $"{ResourceHudFormat.Amount(q.troopsOccupied)} / {ResourceHudFormat.Amount(q.troopCapacity)} troops ({ResourceHudFormat.Amount(q.groupLimit)} groups × {q.troopsPerGroup})";
    }

    /// <summary>A specification value, or "UNRESOLVED" when the design has not supplied it. Pure.</summary>
    public static string Spec(UnitDefinition def, UnitSpecField field, string value) =>
        def != null && def.IsResolved(field) ? value : "UNRESOLVED";

    /// <summary>One-line combat summary with UNRESOLVED for every missing value. Pure; used by tests.</summary>
    public static string StatsText(UnitDefinition def) =>
        $"Firepower vs troops {Spec(def, UnitSpecField.FirepowerVsTroops, def.firepower.ToString("0.##"))} · " +
        $"vs base {Spec(def, UnitSpecField.FirepowerVsBase, ResourceHudFormat.Amount((long)def.firepowerVsBase))} · " +
        $"Armour {Spec(def, UnitSpecField.Armour, def.armour.ToString("0.##"))}\n" +
        $"Range {Spec(def, UnitSpecField.WeaponRange, def.EffectiveWeaponRangeSC.ToString("0.#"))} · " +
        $"Sight {Spec(def, UnitSpecField.SightRange, def.sightRangeSC.ToString("0.#"))} · " +
        $"Speed {Spec(def, UnitSpecField.Speed, def.speedSC.ToString("0.0#"))} · " +
        $"Reload {Spec(def, UnitSpecField.Reload, def.reloadSeconds.ToString("0.##") + " s")}";

    /// <summary>
    /// Group size value (pure): a unit with dedicated groups ("27 per group (own groups)"), a confirmed size shared in
    /// the mixed groups ("5 per group (mixed groups)"), or an unresolved size using the global default.
    /// </summary>
    public static string GroupSizeText(UnitDefinition def, int globalSize)
    {
        if (def != null && TroopGroups.HasOwnGroups(def)) return $"{ResourceHudFormat.Amount(def.OwnGroupSize)} per group (own groups)";
        if (def != null && def.OwnGroupSize > 0) return $"{ResourceHudFormat.Amount(globalSize)} per group (mixed groups)";
        return $"UNRESOLVED - uses the global {globalSize} per group";
    }

    /// <summary>Hover note for a producible unit whose weapon cannot fire yet (reload not supplied). Pure.</summary>
    public const string HoldsFireNote = "Holds fire: its reload has not been supplied (it moves, tracks targets and can be repaired).";

    /// <summary>Batches shown one by one in the hover panel's queue order; any further batches are summarised in one line.</summary>
    public const int ListedBatches = 5;

    /// <summary>
    /// The base's whole queue in FIFO order as batches, e.g. "1. 300 × Panzerkampfwagen 35(t)  2. 4 × BT-7"; past
    /// <see cref="ListedBatches"/> batches the rest is summarised ("+3 more batches, 120 units"). Pure; used by tests.
    /// </summary>
    public static string QueueOrderText(BaseUnitProduction queue)
    {
        if (queue == null || queue.BatchCount == 0) return string.Empty;
        var text = new System.Text.StringBuilder();
        int listed = Mathf.Min(queue.BatchCount, ListedBatches);
        long rest = queue.Count;
        for (int i = 0; i < listed; i++)
        {
            BaseUnitProduction.Batch b = queue.GetBatch(i);
            if (i > 0) text.Append('\n');
            if (queue.BatchCount > 1) text.Append(i + 1).Append(". ");
            text.Append(ResourceHudFormat.Amount(b.count)).Append(" × ").Append(b.definition != null ? b.definition.displayName : "Unknown unit");
            rest -= b.count;
        }

        int more = queue.BatchCount - listed;
        if (more > 0) text.Append('\n').Append($"+{ResourceHudFormat.Amount(more)} more batch{(more == 1 ? "" : "es")}, {ResourceHudFormat.Amount(rest)} units");
        return text.ToString();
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

    // ------------------------------------------------------------------ content (pure)

    private static long Balance(ResourceManager res, ResourceType r) => res != null && res.TryGetBalance(r, out long b) ? b : 0;

    /// <summary>Hover label of a cost: "Military (MP)" for the Military cost, otherwise the resource name.</summary>
    public static string CostLabel(ResourceType r) => r == ResourceType.Military ? "Military (MP)" : r.ToString();

    private static string Amounts(List<KeyValuePair<ResourceType, long>> list, bool plus)
    {
        if (list == null || list.Count == 0) return string.Empty;
        var parts = new List<string>(list.Count);
        foreach (KeyValuePair<ResourceType, long> m in list)
            parts.Add(plus ? $"{CostLabel(m.Key)} (+{ResourceHudFormat.Amount(m.Value)})" : $"{ResourceHudFormat.Amount(m.Value)} {CostLabel(m.Key)}");
        return string.Join(", ", parts);
    }

    /// <summary>One-line status (descriptions and click feedback). Pure; used by tests.</summary>
    public static string StatusText(UnitProductionQuote q)
    {
        switch (q.status)
        {
            case UnitProductionResult.Available: return "Available: click to produce.";
            case UnitProductionResult.Started: return "Production started.";
            case UnitProductionResult.NoDefinition: return "Unavailable: the unit is not configured.";
            case UnitProductionResult.PrefabMissing: return "Unavailable: the unit model is missing.";
            case UnitProductionResult.InvalidBase: return "Base destroyed: it no longer exists.";
            case UnitProductionResult.NotInitialised: return "Unavailable: this base has no production facilities.";
            case UnitProductionResult.BaseDestroyed: return "Base destroyed: it has no surviving turrets.";
            case UnitProductionResult.BaseTypeNotAllowed:
                return q.hasBaseType ? $"Not produced at a {TroopBaseTypes.DisplayName(q.baseType)}." : "Not produced at this base type.";
            case UnitProductionResult.NotOwned: return "Unavailable: you do not control this base. Capture it to produce troops.";
            case UnitProductionResult.NoResourceSystem: return "Unavailable: the resource system is not running.";
            case UnitProductionResult.InsufficientResources: return "Not enough resources: missing " + Amounts(q.missing, false) + ".";
            case UnitProductionResult.StorageInsufficient: return StorageRefusalText.Explain("this unit", q.exceedsStorage);
            case UnitProductionResult.SpendFailed: return "The resources could not be spent.";
            case UnitProductionResult.StaleRequest: return "The production queue has changed.";
            case UnitProductionResult.SpecificationsUnresolved:
                return "Not producible yet: specification incomplete (" + UnitDefinition.FieldNames(q.definition != null ? q.definition.MissingForProduction : UnitSpecField.None) + " unresolved).";
            case UnitProductionResult.ProductionRulesUndecided: return "Not producible yet: which base types may produce this unit has not been decided.";
            case UnitProductionResult.ProductionQueueFull: return BaseMenuFlakBuildOption.ProductionQueueFullText;
            case UnitProductionResult.NotInSharedQueue: return "Produced directly at the base, not through the shared production queue.";
            case UnitProductionResult.UseSharedQueue: return "Produced through the shared production queue.";
            case UnitProductionResult.InsufficientGold: return "Not enough Gold for the queue fee (1 Gold per 10, rounded up).";
            case UnitProductionResult.QueueOptionsOffered: return "Already in production here: queue more or cancel in the queue window.";
            default: return q.status.ToString();
        }
    }

    /// <summary>
    /// True when a click that would otherwise produce is refused because the base's shared production queue (300 items,
    /// Flaks + troops) is full. Never for the APC / Conquest Truck, which is produced outside the queue. Pure.
    /// </summary>
    public static bool SharedQueueFull(UnitDefinition def, UnitProductionResult status, int sharedQueueUsed) =>
        status == UnitProductionResult.Available && sharedQueueUsed >= ProductionQueueRules.MaxUnits &&
        ProductionQueueRules.UsesSharedQueue(def);

    /// <summary>Short availability value for the hover panel. Pure; used by tests.</summary>
    public static string AvailabilityText(UnitProductionQuote q)
    {
        switch (q.status)
        {
            case UnitProductionResult.Available: return "Click to produce";
            case UnitProductionResult.BaseTypeNotAllowed: return "Not at this base type";
            case UnitProductionResult.InsufficientResources:
                var names = new List<string>();
                foreach (KeyValuePair<ResourceType, long> m in q.missing) names.Add(CostLabel(m.Key));
                return "Missing " + string.Join(", ", names) + " - click to queue (starts when paid)";
            case UnitProductionResult.StorageInsufficient: return "Needs more storage";
            case UnitProductionResult.SpecificationsUnresolved: return "Specification pending";
            case UnitProductionResult.ProductionRulesUndecided: return "Production rules pending";
            case UnitProductionResult.NotOwned: return "Not your base";
            case UnitProductionResult.BaseDestroyed:
            case UnitProductionResult.InvalidBase: return "Base destroyed";
            case UnitProductionResult.ProductionQueueFull: return "Queue full";
            default: return "Unavailable";
        }
    }

    /// <summary>
    /// The simplified troop card (user specification 2026-12-04), identical for Row 3 (Light) and Row 4 (Medium): ONLY
    /// these statistics, in this order. Speed, sight, weapon range, reload and group size stay in the definition and in
    /// gameplay; they are just not shown.
    /// </summary>
    public static readonly string[] CardStatLabels =
    {
        "MP", "Iron", "Aluminium", "Production time", "Effective against", "Damage", "Armour", "Fuel per piece",
    };

    /// <summary>
    /// Row 5 "Heavy" cards (user specification 2026-12-07) also show these, after the eight shared statistics: the heavy
    /// tank specification lists weapon range, sight range, speed and reload on every card. Rows 3 and 4 keep exactly the
    /// eight (their simplified card is unchanged).
    /// </summary>
    public static readonly string[] HeavyCardExtraLabels = { "Weapon range", "Sight range", "Speed", "Reload" };

    /// <summary>
    /// True when the card shows <see cref="HeavyCardExtraLabels"/>: Row 5 "Heavy" and Row 6 "Artillery" (their
    /// specifications list weapon range, sight range, speed and reload on every card).
    /// </summary>
    public static bool ShowsHeavyCardExtras(UnitDefinition def) =>
        def != null && (def.menuCategory == BaseMenuCategory.Heavy || def.menuCategory == BaseMenuCategory.Artillery);

    /// <summary>Row 6 artillery cards end with the specified ammunition capacity ("3 shells", "8 salvos").</summary>
    public const string AmmunitionLabel = "Ammunition";

    /// <summary>Ammunition row value of an artillery piece without an ammunition limit.</summary>
    public const string UnlimitedAmmunitionText = "Unlimited";

    /// <summary>Row 8 support vehicles: the "Effective against" row is replaced by their dedicated function.</summary>
    public const string FunctionLabel = "Function";

    /// <summary>Row 8 cards end with the pieces per group.</summary>
    public const string PiecesPerGroupLabel = "Pieces per group";

    /// <summary>Damage row of a Row 8 support vehicle.</summary>
    public const string NoWeaponDamageText = "None (no weapon)";

    /// <summary>Weapon range row of a Row 8 support vehicle (weapon range 0, as specified).</summary>
    public const string NoWeaponRangeText = "0 (no weapon)";

    /// <summary>Hover note of a Row 8 support vehicle (instead of the holds-fire note).</summary>
    public const string SupportVehicleNote = "Support vehicle: no weapon. It never attacks troops, buildings or bases.";

    /// <summary>
    /// Row 8 "Special" cards (user specification 2026-12-08): the eight shared rows (a support vehicle shows its Function
    /// instead of "Effective against", and no damage), then weapon range, sight range, speed, reload (combat tanks only:
    /// "where applicable"), the ammunition a carrier holds, and the pieces per group.
    /// </summary>
    public static bool ShowsSpecialCard(UnitDefinition def) => def != null && def.menuCategory == BaseMenuCategory.Special;

    /// <summary>
    /// True when the card lists the full statistics after the eight shared rows (weapon range, sight range, speed, reload,
    /// pieces per group): Row 8 "Special", and the Anti-Rail / Anti-Boat vehicles of Row 4 (user specification
    /// 2026-12-09). The Row 4 anti-air cards keep their eight rows.
    /// </summary>
    public static bool ShowsFullStatCard(UnitDefinition def) => ShowsSpecialCard(def) || (def != null && def.IsRailOrNavalSpecialist);

    /// <summary>Damage row prefix of an Anti-Rail vehicle (it damages trains only).</summary>
    public const string RailDamagePrefix = "Trains";

    /// <summary>Damage row prefix of an Anti-Boat vehicle (it damages naval ships and boats only).</summary>
    public const string NavalDamagePrefix = "Ships and boats";

    /// <summary>
    /// "350–180": damage against the effective target – against the less effective ones; a per-shot firepower range (Row 5)
    /// shows its minimum–maximum ("1,800–2,500"); "UNRESOLVED" without a confirmed value. Pure.
    /// </summary>
    public static string DamageText(UnitDefinition def)
    {
        // Row 8 support vehicles have no weapon at all: never a misleading "0" damage figure.
        if (def != null && def.IsSupportVehicle) return NoWeaponDamageText;
        // Row 6 artillery and the Row 8 multipurpose tanks: both supplied firepowers, labelled ("Ground 550 · Base 550").
        if (def != null && (def.menuCategory == BaseMenuCategory.Artillery || def.menuCategory == BaseMenuCategory.Special) &&
            def.IsResolved(UnitSpecField.FirepowerVsTroops) && def.IsResolved(UnitSpecField.FirepowerVsBase))
            return $"Ground {ResourceHudFormat.Amount((long)Mathf.Round(def.firepower))} · Base {ResourceHudFormat.Amount((long)Mathf.Round(def.firepowerVsBase))}";
        // Anti-Rail / Anti-Boat: the one target category they can damage, labelled ("Trains 1,000", "Ships and boats 600").
        if (def != null && def.IsRailOrNavalSpecialist)
        {
            var parts = new List<string>(2);
            if (def.Engages(UnitDomain.Rail)) parts.Add($"{RailDamagePrefix} {ResourceHudFormat.Amount((long)Mathf.Round(def.firepowerVsRail))}");
            if (def.Engages(UnitDomain.Naval)) parts.Add($"{NavalDamagePrefix} {ResourceHudFormat.Amount((long)Mathf.Round(def.firepowerVsNaval))}");
            return parts.Count > 0 ? string.Join(" · ", parts) : "UNRESOLVED";
        }
        if (def != null && def.HasFirepowerRange && def.IsResolved(UnitSpecField.FirepowerVsTroops) && (def.engages & UnitDomainMask.Ground) != 0)
            return $"{ResourceHudFormat.Amount((long)Mathf.Round(def.firepower))}–{ResourceHudFormat.Amount((long)Mathf.Round(def.firepowerMax))}";
        if (def == null || !def.TryGetDamageBounds(out float upper, out float lower)) return "UNRESOLVED";
        return $"{ResourceHudFormat.Amount((long)Mathf.Round(upper))}–{ResourceHudFormat.Amount((long)Mathf.Round(lower))}";
    }

    /// <summary>"Helicopters, especially", "Ground troops", ...; "UNRESOLVED" when nothing is confirmed. Pure.</summary>
    public static string EffectiveAgainstText(UnitDefinition def)
    {
        string text = def != null ? def.EffectiveAgainstText : string.Empty;
        return string.IsNullOrEmpty(text) ? "UNRESOLVED" : text;
    }

    /// <summary>One cost row value: "275,000 / 1,300,000" (amount / current balance), "UNRESOLVED" when costs are not supplied. Pure.</summary>
    private static string CostValue(UnitDefinition def, ResourceManager res, ResourceType r)
    {
        if (!def.IsResolved(UnitSpecField.Costs)) return "UNRESOLVED";
        return $"{ResourceHudFormat.Amount(def.CostOf(r))} / {ResourceHudFormat.Amount(Balance(res, r))}";
    }

    /// <summary>The eight card statistics (label, value) in <see cref="CardStatLabels"/> order, then <see cref="HeavyCardExtraLabels"/> on a Row 5 card. Pure apart from reading balances.</summary>
    public static void AppendCardStats(UnitDefinition def, ResourceManager res, List<KeyValuePair<string, string>> rowBuffer)
    {
        rowBuffer.Add(new KeyValuePair<string, string>(CardStatLabels[0], CostValue(def, res, ResourceType.Military)));
        rowBuffer.Add(new KeyValuePair<string, string>(CardStatLabels[1], CostValue(def, res, ResourceType.Iron)));
        rowBuffer.Add(new KeyValuePair<string, string>(CardStatLabels[2], CostValue(def, res, ResourceType.Aluminium)));
        rowBuffer.Add(new KeyValuePair<string, string>(CardStatLabels[3],
            Spec(def, UnitSpecField.ProductionTime, FlakBuildOptionConfig.FormatDuration(Mathf.RoundToInt(def.productionSeconds)))));
        rowBuffer.Add(new KeyValuePair<string, string>(def.IsSupportVehicle ? FunctionLabel : CardStatLabels[4], EffectiveAgainstText(def)));
        rowBuffer.Add(new KeyValuePair<string, string>(CardStatLabels[5], DamageText(def)));
        rowBuffer.Add(new KeyValuePair<string, string>(CardStatLabels[6], Spec(def, UnitSpecField.Armour, def.armour.ToString("0.##"))));
        rowBuffer.Add(new KeyValuePair<string, string>(CardStatLabels[7],
            def.IsResolved(UnitSpecField.Costs) ? $"{ResourceHudFormat.Amount(def.CostOf(ResourceType.Fuel))} / {ResourceHudFormat.Amount(Balance(res, ResourceType.Fuel))}" : "UNRESOLVED"));
        if (ShowsFullStatCard(def))
        {
            rowBuffer.Add(new KeyValuePair<string, string>(HeavyCardExtraLabels[0],
                def.IsSupportVehicle ? NoWeaponRangeText : Spec(def, UnitSpecField.WeaponRange, def.EffectiveWeaponRangeSC.ToString("0.#"))));
            rowBuffer.Add(new KeyValuePair<string, string>(HeavyCardExtraLabels[1], Spec(def, UnitSpecField.SightRange, def.sightRangeSC.ToString("0.#"))));
            rowBuffer.Add(new KeyValuePair<string, string>(HeavyCardExtraLabels[2], Spec(def, UnitSpecField.Speed, def.speedSC.ToString("0.0#"))));
            if (!def.IsSupportVehicle)
                rowBuffer.Add(new KeyValuePair<string, string>(HeavyCardExtraLabels[3], Spec(def, UnitSpecField.Reload, def.reloadSeconds.ToString("0.##") + " s")));
            if (def.IsAmmunitionCarrier) rowBuffer.Add(new KeyValuePair<string, string>(AmmunitionLabel, def.AmmunitionText));
            rowBuffer.Add(new KeyValuePair<string, string>(PiecesPerGroupLabel, Spec(def, UnitSpecField.GroupSize, def.groupSize.ToString())));
            return;
        }
        if (!ShowsHeavyCardExtras(def)) return;
        rowBuffer.Add(new KeyValuePair<string, string>(HeavyCardExtraLabels[0], Spec(def, UnitSpecField.WeaponRange, def.EffectiveWeaponRangeSC.ToString("0.#"))));
        rowBuffer.Add(new KeyValuePair<string, string>(HeavyCardExtraLabels[1], Spec(def, UnitSpecField.SightRange, def.sightRangeSC.ToString("0.#"))));
        rowBuffer.Add(new KeyValuePair<string, string>(HeavyCardExtraLabels[2], Spec(def, UnitSpecField.Speed, def.speedSC.ToString("0.0#"))));
        rowBuffer.Add(new KeyValuePair<string, string>(HeavyCardExtraLabels[3], Spec(def, UnitSpecField.Reload, def.reloadSeconds.ToString("0.##") + " s")));
        // Row 6 artillery always shows its ammunition: the specified capacity, or "Unlimited" (M7 Priest, Wespe).
        if (def.menuCategory == BaseMenuCategory.Artillery)
            rowBuffer.Add(new KeyValuePair<string, string>(AmmunitionLabel, def.ammunitionCapacity > 0 ? def.AmmunitionText : UnlimitedAmmunitionText));
    }

    /// <summary>
    /// Hover content (the troop card). Pure apart from reading balances; used by tests. Shows the eight card statistics
    /// (<see cref="CardStatLabels"/>), then only the live order state the player acts on: the queue while orders exist and
    /// the availability of a click. Statistics outside the card (speed, ranges, reload, group size) are not shown.
    /// </summary>
    public static BaseMenuInfoPanel.Content BuildContent(UnitDefinition def, UnitProductionQuote q, ResourceManager res, string baseName,
        string baseId, string feedback, List<KeyValuePair<string, string>> rowBuffer, BaseUnitProduction queue = null, int sharedQueueUsed = -1)
    {
        rowBuffer.Clear();
        string identity = string.IsNullOrEmpty(baseName) ? baseId : string.IsNullOrEmpty(baseId) ? baseName : $"{baseName} ({baseId})";
        string footer = identity ?? string.Empty;
        if (!string.IsNullOrEmpty(feedback)) footer = feedback + (string.IsNullOrEmpty(footer) ? string.Empty : "\n" + footer);

        var content = new BaseMenuInfoPanel.Content
        {
            title = def.displayName.ToUpperInvariant(),
            preview = def.artwork,
            description = def.CategoryPath,
            rows = rowBuffer,
            footer = footer,
        };

        if (q.status == UnitProductionResult.NotOwned ||
            q.status == UnitProductionResult.NotInitialised || q.status == UnitProductionResult.BaseDestroyed ||
            q.status == UnitProductionResult.InvalidBase || q.status == UnitProductionResult.StorageInsufficient ||
            IsPending(q.status))
            content.description += "\n" + StatusText(q);
        else if (def.IsSupportVehicle) content.description += "\n" + SupportVehicleNote;
        else if (!def.CanFire) content.description += "\n" + HoldsFireNote;

        AppendCardStats(def, res, rowBuffer);
        if (q.queuedCount > 0)
        {
            // The base's whole queue (shared by every troop type, FIFO): what is being built now, the queue's size and
            // total time, and its order (troop counts; the shared Flak + troop capacity is the "Shared queue" row).
            BaseUnitProduction.Order current = queue != null ? queue.Current : null;
            string currentName = current != null && current.Definition != null ? current.Definition.displayName + ": " : string.Empty;
            string state = ProductionStateText(q);
            // No troop on the line (a Flak or nothing is in production): say so rather than "0s left".
            rowBuffer.Add(new KeyValuePair<string, string>("In production", state ?? (current == null
                ? "No troop right now"
                : $"{currentName}{FlakBuildOptionConfig.FormatRemaining(q.currentRemainingSeconds)} left")));
            string units = q.queuedCount == 1 ? "1 unit" : ResourceHudFormat.Amount(q.queuedCount) + " units";
            rowBuffer.Add(new KeyValuePair<string, string>("Queue", $"{units}, all done in {HalfTimeBuilds.FormatDuration(q.queueRemainingSeconds)}"));
            if (q.queuedOfThisUnit != q.queuedCount)
                rowBuffer.Add(new KeyValuePair<string, string>("Of this unit", ResourceHudFormat.Amount(q.queuedOfThisUnit)));
            string order = QueueOrderText(queue);
            if (order.Length > 0) rowBuffer.Add(new KeyValuePair<string, string>("Queue order", order));
        }
        // Flaks and troops share one production queue (300 items); the APC / Conquest Truck is produced outside it.
        if (sharedQueueUsed >= 0 && q.status != UnitProductionResult.BaseTypeNotAllowed)
            rowBuffer.Add(new KeyValuePair<string, string>(BaseMenuFlakBuildOption.SharedQueueLabel,
                ProductionQueueRules.UsesSharedQueue(def) ? BaseMenuFlakBuildOption.SharedQueueText(sharedQueueUsed) : "Not used (produced directly)"));
        rowBuffer.Add(new KeyValuePair<string, string>("Availability", SharedQueueFull(def, q.status, sharedQueueUsed)
            ? AvailabilityText(new UnitProductionQuote { status = UnitProductionResult.ProductionQueueFull })
            : AvailabilityText(q)));
        return content;
    }
}
