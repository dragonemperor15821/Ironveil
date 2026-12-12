using System;
using System.Collections.Generic;
using Ironveil.Economy;
using UnityEngine;

/// <summary>
/// The UNIVERSAL production queue of ONE base (Flaks and troops, 2026-12-03; first built as the Row 1 Box 10 Flak queue), on the base root next to BaseFlakConstruction (added on demand by
/// ProductionQueueManager). Holds only state: the ordered orders, the Box 10 unit currently in production, the
/// fee-paid tranches, the manual pause flag and the last automatic pause. ProductionQueueManager owns every rule and
/// every resource operation; this component just drives ProductionQueueManager.Process from Update, immediately after a
/// relevant change (resources, storage, construction, Flak defence, ownership) and otherwise at a throttled poll.
/// Session state only (no save system); it disappears with the base.
/// </summary>
[DisallowMultipleComponent]
[AddComponentMenu("")]
public sealed class BaseProductionQueue : MonoBehaviour
{
    /// <summary>Fallback poll interval (unscaled seconds) when no relevant event arrives.</summary>
    public const float PollSeconds = 0.25f;

    [SerializeField] private List<ProductionOrder> orders = new List<ProductionOrder>();
    [SerializeField] private int nextOrderId = 1;
    [SerializeField] private int activeOrderId;
    [SerializeField] private string activeToken;
    [SerializeField] private int activeUnitNumber;
    [SerializeField] private ProductionType activeType;
    [SerializeField] private long activations;
    [SerializeField] private bool manuallyPaused;

    private bool dirty = true;
    private float pollTimer;
    private ResourceManager subscribedResources;
    private bool subscribed;

    /// <summary>Raised after this base's queue changed (orders, active unit, pause state, ownership cleanup).</summary>
    public static event Action<BaseProductionQueue> Changed;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStaticEvents() => Changed = null;

    public IReadOnlyList<ProductionOrder> Orders => orders;
    public bool ManuallyPaused { get => manuallyPaused; internal set => manuallyPaused = value; }

    /// <summary>Order whose unit is in production now (0 when none).</summary>
    public int ActiveOrderId => activeOrderId;
    /// <summary>Tracking token of the unit in production (the Flak's reserved slot ID), or null.</summary>
    public string ActiveToken => activeToken;
    /// <summary>Unit number in production (the Flak number), 0 when none.</summary>
    public int ActiveUnitNumber => activeUnitNumber;
    public bool HasActive => !string.IsNullOrEmpty(activeToken);
    /// <summary>Type of the unit in production (meaningful while <see cref="HasActive"/>).</summary>
    public ProductionType ActiveType => activeType;
    /// <summary>
    /// Unique identity of THIS activation (the executor token can repeat: a Flak started after a cancel may reuse the
    /// freed position). Cancel requests carry it, so a repeated or stale confirm can never cancel the next item.
    /// </summary>
    public string ActiveCancelToken => HasActive ? activeToken + "@" + activations : null;

    /// <summary>Display state from the last processing step.</summary>
    public ProductionQueueState State { get; internal set; } = ProductionQueueState.Empty;
    public ProductionPauseReason PauseReason { get; internal set; }
    public string PauseText { get; internal set; }
    /// <summary>True while the automatic pause can only be cleared by editing / removing the blocked order.</summary>
    public bool PausePermanent { get; internal set; }
    /// <summary>The last refund report (ownership cleanup or an edit).</summary>
    public ProductionQueueOperation LastRefund { get; internal set; }
    /// <summary>Most recent production failure reported by the existing system, or null.</summary>
    public string LastFailure { get; internal set; }

    /// <summary>
    /// Items counted against the SHARED 300 limit (2026-12-12): every unstarted Flak and every unstarted troop of every
    /// order, plus the one item (Flak or troop) in production. Computed from the orders themselves on every call, so
    /// it can never drift: adding, cancelling, removing or completing an item changes it exactly once.
    /// </summary>
    public int UsedUnits
    {
        get
        {
            int used = HasActive ? 1 : 0;
            for (int i = 0; i < orders.Count; i++) used += Math.Max(0, orders[i].remaining);
            return used;
        }
    }

    /// <summary>Flaks holding shared capacity: unstarted Flaks plus the Flak in production.</summary>
    public int UsedFlakUnits
    {
        get
        {
            int used = HasActive && activeType == ProductionType.Flak ? 1 : 0;
            for (int i = 0; i < orders.Count; i++) if (orders[i].type == ProductionType.Flak) used += Math.Max(0, orders[i].remaining);
            return used;
        }
    }

    /// <summary>Troops holding shared capacity: unstarted troops plus the troop in production.</summary>
    public int UsedTroopUnits => UsedUnits - UsedFlakUnits;

    /// <summary>Unstarted troops of every troop order (or of <paramref name="unit"/> only).</summary>
    public int PendingTroops(UnitDefinition unit = null)
    {
        int n = 0;
        for (int i = 0; i < orders.Count; i++)
            if (orders[i].type == ProductionType.Troop && (unit == null || orders[i].unit == unit)) n += orders[i].remaining;
        return n;
    }

    /// <summary>Full production time of every unstarted troop.</summary>
    public double PendingTroopSeconds()
    {
        double t = 0.0;
        for (int i = 0; i < orders.Count; i++)
            if (orders[i].type == ProductionType.Troop && orders[i].unit != null) t += orders[i].unit.productionSeconds * orders[i].remaining;
        return t;
    }

    public int FreeUnits => Math.Max(0, ProductionQueueRules.MaxUnits - UsedUnits);

    public ProductionOrder Find(int orderId)
    {
        for (int i = 0; i < orders.Count; i++) if (orders[i].id == orderId) return orders[i];
        return null;
    }

    // ------------------------------------------------------------------ state changes (manager only)

    internal ProductionOrder AppendOrder(ProductionType type, int quantity, long fee, UnitDefinition unit = null, List<UnitCost> paidPerUnit = null)
    {
        var order = new ProductionOrder { id = nextOrderId++, type = type, requested = quantity, remaining = quantity, unit = unit };
        if (paidPerUnit != null) order.paidPerUnit.AddRange(paidPerUnit);
        order.tranches.Add(new FeeTranche(quantity, fee));
        orders.Add(order);
        return order;
    }

    internal void RemoveOrder(ProductionOrder order) => orders.Remove(order);

    internal void SetActive(int orderId, string token, int unitNumber, ProductionType type = ProductionType.Flak)
    {
        activeOrderId = orderId;
        activeToken = token;
        if (!string.IsNullOrEmpty(token)) activations++;
        activeUnitNumber = unitNumber;
        activeType = type;
    }

    internal void ClearActive() => SetActive(0, null, 0);

    internal void ClearAllOrders() => orders.Clear();

    /// <summary>Asks for a processing step at the next Update.</summary>
    public void MarkDirty() => dirty = true;

    internal void RaiseChanged()
    {
        Action<BaseProductionQueue> handlers = Changed;
        if (handlers == null) return;
        foreach (Delegate d in handlers.GetInvocationList())
        {
            try { ((Action<BaseProductionQueue>)d)(this); }
            catch (Exception e) { Debug.LogException(e, this); }
        }
    }

    // ------------------------------------------------------------------ driving

    private void OnEnable()
    {
        if (subscribed) return;
        BaseFlakConstruction.Changed += OnConstructionChanged;
        BaseUnitProduction.Changed += OnTroopLineChanged;
        TroopGroups.Changed += OnGroupsChanged; // a freed group slot lets a waiting troop start
        BaseFlakDefence.Changed += OnDefenceChanged;
        BaseController.OwnerChanged += OnOwnerChanged;
        subscribed = true;
        dirty = true;
    }

    private void OnDisable()
    {
        if (subscribed)
        {
            BaseFlakConstruction.Changed -= OnConstructionChanged;
            BaseUnitProduction.Changed -= OnTroopLineChanged;
            TroopGroups.Changed -= OnGroupsChanged;
            BaseFlakDefence.Changed -= OnDefenceChanged;
            BaseController.OwnerChanged -= OnOwnerChanged;
            subscribed = false;
        }

        UnsubscribeResources();
    }

    private void Update()
    {
        EnsureResourceSubscription();
        pollTimer += Time.unscaledDeltaTime;
        if (!dirty && pollTimer < PollSeconds) return;
        dirty = false;
        pollTimer = 0f;
        BaseController controller = GetComponent<BaseController>();
        if (controller != null) ProductionQueueManager.Process(controller);
    }

    private void EnsureResourceSubscription()
    {
        ResourceManager current = ResourceManager.Instance;
        if (ReferenceEquals(current, subscribedResources)) return;
        UnsubscribeResources();
        if (current == null) return;
        current.ResourceChanged += OnResourceChanged;
        current.CapacityChanged += OnCapacityChanged;
        current.LedgerReset += OnLedgerReset;
        subscribedResources = current;
    }

    private void UnsubscribeResources()
    {
        if (!ReferenceEquals(subscribedResources, null) && subscribedResources != null)
        {
            subscribedResources.ResourceChanged -= OnResourceChanged;
            subscribedResources.CapacityChanged -= OnCapacityChanged;
            subscribedResources.LedgerReset -= OnLedgerReset;
        }

        subscribedResources = null;
    }

    private void OnResourceChanged(ResourceChange change) => dirty = true;
    private void OnCapacityChanged(ResourceCapacityChange change) => dirty = true;
    private void OnLedgerReset() => dirty = true;
    private void OnConstructionChanged(BaseFlakConstruction queue) { if (queue != null && queue.gameObject == gameObject) dirty = true; }
    private void OnTroopLineChanged(BaseUnitProduction line) { if (line != null && line.gameObject == gameObject) dirty = true; }
    private void OnGroupsChanged() => dirty = true;
    private void OnDefenceChanged(BaseFlakDefence defence) { if (defence != null && defence.gameObject == gameObject) dirty = true; }

    private void OnOwnerChanged(BaseController controller, string from, string to)
    {
        if (controller == null || controller.gameObject != gameObject) return;
        // Approved policy: losing the base clears its Box 10 queue at once (fees of unstarted units refunded).
        if (from == BaseController.PlayerOwnerId && to != BaseController.PlayerOwnerId) ProductionQueueManager.ClearForOwnershipLoss(controller);
        dirty = true;
    }
}
