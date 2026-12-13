using System;
using System.Collections.Generic;
using Ironveil.Economy;
using UnityEngine;

/// <summary>
/// Row 1 Box 10: every authoritative production-queue operation (the menu only presents and forwards clicks).
/// All operations run synchronously on Unity's main thread, so a check and the change it guards can never be
/// separated by another click; an optional expected-state guard additionally rejects clicks made on a stale view.
///
///   AddOrder / IncreaseOrder  check ownership, quantity, the 300-unit limit and the queue fee, spend the fee (Gold),
///                             then record the order / tranche. Nothing is charged when anything is refused.
///   ReduceOrder / RemoveOrder remove unstarted units only and refund their queue fee proportionally (FeeTranche).
///                             The unit already in production always finishes; its fee is consumed.
///   Pause / Resume            the manual pause (separate from the automatic pause).
///   Process                   one step: reconcile the unit in production, apply the ownership rule, then start at most
///                             ONE next unit through the production adapter, or record the precise pause reason.
///   ClearForOwnershipLoss     the approved policy: clear every unstarted order with proportional refunds.
///
/// Normal production costs (Flak materials) are never charged or refunded here: the existing construction system
/// charges each Flak when it starts.
///
/// UNIVERSAL QUEUE (2026-12-03): the same queue holds troop orders.
/// SHARED CAPACITY (2026-12-12): Flaks and troops share ONE 300-item capacity (BaseProductionQueue.UsedUnits); every
/// add of either kind is checked against it before anything is charged. APC / Conquest Truck never enter the queue
/// (ProductionQueueRules.UsesSharedQueue).
///   AddTroopOrder   checks the unit rules (UnitProductionRules.Evaluate, resources excepted) and the shared capacity,
///                   charges only the queue fee for a quantity order (1 Gold per 10, rounded up; a single click pays none)
///                   and records the order. NO RESOURCE RESERVATION (2026-12-12): materials are never taken when an
///                   order is placed - the troop pays its price when it actually STARTS (TroopQueueAdapter), exactly
///                   like a Flak, so the HUD falls with each start. A start the resources cannot pay pauses the queue
///                   at that order (AUTOMATICALLY PAUSED: INSUFFICIENT RESOURCES); nothing is removed and it resumes by
///                   itself when the resources are there.
///   Process         ONE item in production per base, Flak or troop, in queue order. A troop the Group Limit cannot
///                   take yet stays pending (GroupCapacity; nothing charged again) and the next item may start.
///   CancelActive    cancels the item in production (Phase 4): removes it from its executor, releases its Flak
///                   position or capacity slot and refunds 90% (floor) of what it actually paid, above storage
///                   capacity; then the queue continues. Gold (queue fees, Half-Time Builds) is never refunded by it.
///   Pending troops removed from the queue (CancelQueued / ReduceOrder / CancelPendingOf / ownership loss) paid no
///   materials, so only their queue-fee share is refunded (FeeTranche, the same proportional accounting as Flaks).
/// </summary>
public static class ProductionQueueManager
{
    private static readonly Dictionary<ProductionType, IProductionAdapter> adapters = new Dictionary<ProductionType, IProductionAdapter>
    {
        { ProductionType.Flak, new FlakQueueAdapter() },
        { ProductionType.Troop, new TroopQueueAdapter() },
    };

    /// <summary>The adapter of a production type (future types register here; the manager is unchanged).</summary>
    public static IProductionAdapter Adapter(ProductionType type) => adapters.TryGetValue(type, out IProductionAdapter a) ? a : null;

    public static BaseProductionQueue GetQueue(BaseController controller) =>
        controller != null ? controller.GetComponent<BaseProductionQueue>() : null;

    private static BaseProductionQueue EnsureQueue(BaseController controller)
    {
        BaseProductionQueue queue = controller.GetComponent<BaseProductionQueue>();
        return queue != null ? queue : controller.gameObject.AddComponent<BaseProductionQueue>();
    }

    /// <summary>Units used on the base (0 without a queue).</summary>
    public static int UsedUnits(BaseController controller)
    {
        BaseProductionQueue queue = GetQueue(controller);
        return queue != null ? queue.UsedUnits : 0;
    }

    // ------------------------------------------------------------------ validation shared by every edit

    private static ProductionQueueResult CheckManageable(BaseController controller)
    {
        if (controller == null) return ProductionQueueResult.InvalidBase;
        if (BaseConstruction.GetDefence(controller) == null) return ProductionQueueResult.NotInitialised;
        if (!controller.IsPlayerOwned) return ProductionQueueResult.NotOwned;
        return ProductionQueueResult.Accepted;
    }

    // ------------------------------------------------------------------ add / increase

    /// <summary>Read-only: what adding <paramref name="quantity"/> units would do (fee, limit, Gold).</summary>
    public static ProductionQueueResult EvaluateAdd(BaseController controller, ProductionType type, int quantity, ResourceManager resources, out long fee) =>
        EvaluateAdd(controller, type, quantity, resources, true, out fee);

    private static ProductionQueueResult EvaluateAdd(BaseController controller, ProductionType type, int quantity, ResourceManager resources, bool chargeFee, out long fee)
    {
        fee = chargeFee ? ProductionQueueRules.QueueFee(quantity) : 0;
        if (type == ProductionType.Troop) return ProductionQueueResult.TypeUnavailable; // troops: AddTroopOrder (a unit type is needed)
        ProductionQueueResult check = CheckManageable(controller);
        if (check != ProductionQueueResult.Accepted) return check;
        IProductionAdapter adapter = Adapter(type);
        if (adapter == null || !adapter.IsAvailable) return ProductionQueueResult.TypeUnavailable;
        if (quantity <= 0) return ProductionQueueResult.InvalidQuantity;
        if (UsedUnits(controller) + quantity > ProductionQueueRules.MaxUnits) return ProductionQueueResult.QueueLimitReached;
        if (resources == null || !resources.IsInitialized || !resources.IsConfigured(ResourceType.Gold)) return ProductionQueueResult.NoResourceSystem;
        if (fee > 0 && !resources.CanSpend(ResourceType.Gold, fee)) return ProductionQueueResult.InsufficientGold; // CanSpend(0) is InvalidAmount
        return ProductionQueueResult.Accepted;
    }

    public static ProductionQueueOperation AddOrder(BaseController controller, ProductionType type, int quantity, int expectedUsedUnits = -1) =>
        AddOrder(controller, type, quantity, ResourceManager.Instance, expectedUsedUnits);

    /// <summary>
    /// Adds a new order of <paramref name="quantity"/> units (charging only the queue fee). <paramref name="expectedUsedUnits"/>
    /// (when &gt;= 0) is the capacity the caller showed: a different live value means the view is stale and nothing happens.
    /// </summary>
    public static ProductionQueueOperation AddOrder(BaseController controller, ProductionType type, int quantity, ResourceManager resources,
        int expectedUsedUnits = -1) => AddOrder(controller, type, quantity, resources, expectedUsedUnits, true);

    /// <summary>
    /// Row 1 Box 2 (Build Flak): adds ONE Flak to the universal queue WITHOUT a queue fee, then processes the queue at
    /// once, so on an idle base it starts (and is charged) immediately, exactly as Box 2 always did; behind other items it
    /// waits its turn and is charged when it starts.
    /// </summary>
    public static ProductionQueueOperation AddSingleFlak(BaseController controller, ResourceManager resources = null)
    {
        ProductionQueueOperation op = AddOrder(controller, ProductionType.Flak, 1, resources ?? ResourceManager.Instance, -1, false);
        if (op.Succeeded) Process(controller);
        return op;
    }

    private static ProductionQueueOperation AddOrder(BaseController controller, ProductionType type, int quantity, ResourceManager resources,
        int expectedUsedUnits, bool chargeFee)
    {
        var op = new ProductionQueueOperation();
        // A click made on a stale view is refused first, whatever else it would hit.
        if (expectedUsedUnits >= 0 && CheckManageable(controller) == ProductionQueueResult.Accepted && expectedUsedUnits != UsedUnits(controller))
        {
            op.result = ProductionQueueResult.QueueChanged;
            return op;
        }

        op.result = EvaluateAdd(controller, type, quantity, resources, chargeFee, out long fee);
        if (op.result != ProductionQueueResult.Accepted) return op;

        if (fee > 0 && !resources.TrySpend(ResourceType.Gold, fee, out ResourceTransactionResult spend))
        {
            op.result = ProductionQueueResult.SpendFailed;
            return op;
        }

        BaseProductionQueue queue = EnsureQueue(controller);
        ProductionOrder order = queue.AppendOrder(type, quantity, fee);
        op.orderId = order.id;
        op.feeCharged = fee;
        queue.MarkDirty();
        queue.RaiseChanged();
        return op;
    }

    // ------------------------------------------------------------------ troops

    /// <summary>Troops waiting on the base: unstarted troops in the universal queue plus the troop line (in production / deploying).</summary>
    public static int TroopsQueued(BaseController controller, UnitDefinition unit = null)
    {
        BaseProductionQueue queue = GetQueue(controller);
        BaseUnitProduction line = UnitProductionRules.GetQueue(controller);
        int pending = queue != null ? queue.PendingTroops(unit) : 0;
        int inLine = line == null ? 0 : unit == null ? line.Count : line.CountOf(unit);
        return pending + inLine;
    }

    /// <summary>
    /// Read-only: can <paramref name="quantity"/> troops of <paramref name="unit"/> be added? Every unit rule except
    /// resources (no reservation: a shortfall only pauses the queue when the troop's turn comes), the shared 300-item
    /// capacity and - for a quantity order (<paramref name="chargeFee"/>) - the Gold of the queue fee.
    /// </summary>
    public static UnitProductionResult EvaluateTroopAdd(BaseController controller, UnitDefinition unit, int quantity, ResourceManager resources,
        bool chargeFee = false) => EvaluateTroopAdd(controller, unit, quantity, resources, chargeFee, out _);

    public static UnitProductionResult EvaluateTroopAdd(BaseController controller, UnitDefinition unit, int quantity, ResourceManager resources,
        bool chargeFee, out long fee)
    {
        fee = chargeFee ? ProductionQueueRules.QueueFee(quantity) : 0;
        if (unit != null && !ProductionQueueRules.UsesSharedQueue(unit)) return UnitProductionResult.NotInSharedQueue;
        UnitProductionQuote q = UnitProductionRules.Evaluate(controller, unit, resources);
        // Resources are NOT a reason to refuse an order (no reservation): they are paid when each troop starts.
        if (q.status != UnitProductionResult.Available && q.status != UnitProductionResult.InsufficientResources &&
            q.status != UnitProductionResult.StorageInsufficient) return q.status;
        if (quantity <= 0) return UnitProductionResult.StaleRequest;
        // One shared capacity: troops and Flaks together never exceed 300 items.
        if ((long)UsedUnits(controller) + quantity > ProductionQueueRules.MaxUnits) return UnitProductionResult.ProductionQueueFull;
        if (fee > 0 && (resources == null || !resources.IsConfigured(ResourceType.Gold))) return UnitProductionResult.NoResourceSystem;
        if (fee > 0 && !resources.CanSpend(ResourceType.Gold, fee)) return UnitProductionResult.InsufficientGold;
        return UnitProductionResult.Available;
    }

    public static ProductionQueueOperation AddTroopOrder(BaseController controller, UnitDefinition unit, int quantity, int expectedQueued = -1) =>
        AddTroopOrder(controller, unit, quantity, ResourceManager.Instance, expectedQueued);

    /// <summary>
    /// Adds <paramref name="quantity"/> troops of <paramref name="unit"/> to the universal queue. Every unit rule except
    /// resources is checked first; nothing is charged or queued when anything is refused. NO materials are taken here
    /// (no reservation): each troop pays its price when it starts. A quantity order (<paramref name="chargeFee"/>, the
    /// queue window) pays the queue fee of 1 Gold per 10, rounded up; a single click (Row 3 box) pays none. The shared
    /// 300-item capacity applies. The queue is processed at once, so on an idle base with the resources the first troop
    /// enters production immediately. <paramref name="expectedQueued"/> (when &gt;= 0) is the <see cref="TroopsQueued"/>
    /// count the caller showed: a different live value is a stale click and nothing happens.
    /// </summary>
    public static ProductionQueueOperation AddTroopOrder(BaseController controller, UnitDefinition unit, int quantity, ResourceManager resources,
        int expectedQueued = -1, bool chargeFee = false)
    {
        var op = new ProductionQueueOperation { result = ProductionQueueResult.TroopRefused };
        op.troopStatus = EvaluateTroopAdd(controller, unit, quantity, resources, chargeFee, out long fee);
        if (op.troopStatus == UnitProductionResult.ProductionQueueFull) op.result = ProductionQueueResult.QueueLimitReached;
        else if (op.troopStatus == UnitProductionResult.NotInSharedQueue) op.result = ProductionQueueResult.ExcludedFromQueue;
        else if (op.troopStatus == UnitProductionResult.InsufficientGold) op.result = ProductionQueueResult.InsufficientGold;
        if (op.troopStatus != UnitProductionResult.Available) return op;
        if (expectedQueued >= 0 && expectedQueued != TroopsQueued(controller)) { op.troopStatus = UnitProductionResult.StaleRequest; return op; }

        if (fee > 0 && !resources.TrySpend(ResourceType.Gold, fee, out ResourceTransactionResult _))
        {
            op.troopStatus = UnitProductionResult.SpendFailed;
            op.result = ProductionQueueResult.SpendFailed;
            return op;
        }

        BaseProductionQueue queue = EnsureQueue(controller);
        ProductionOrder order = queue.AppendOrder(ProductionType.Troop, quantity, fee, unit);
        op.orderId = order.id;
        op.feeCharged = fee;
        op.result = ProductionQueueResult.Accepted;
        op.troopStatus = UnitProductionResult.Started;
        queue.MarkDirty();
        queue.RaiseChanged();
        Process(controller);
        return op;
    }

    /// <summary>
    /// The queue window's OK (2026-12-12): queues <paramref name="quantity"/> of the window's item - Flaks when
    /// <paramref name="unit"/> is null, otherwise that troop - paying the queue fee of 1 Gold per 10, rounded up.
    /// <paramref name="expectedUsedUnits"/> (when &gt;= 0) is the shared capacity the window showed.
    /// </summary>
    public static ProductionQueueOperation QueueItem(BaseController controller, UnitDefinition unit, int quantity, ResourceManager resources,
        int expectedUsedUnits = -1)
    {
        if (expectedUsedUnits >= 0 && CheckManageable(controller) == ProductionQueueResult.Accepted && expectedUsedUnits != UsedUnits(controller))
            return new ProductionQueueOperation { result = ProductionQueueResult.QueueChanged };
        if (unit == null)
        {
            ProductionQueueOperation op = AddOrder(controller, ProductionType.Flak, quantity, resources);
            if (op.Succeeded) Process(controller);
            return op;
        }

        return AddTroopOrder(controller, unit, quantity, resources, -1, true);
    }

    // ------------------------------------------------------------------ per item (the queue window's context)

    /// <summary>True when <paramref name="order"/> produces the item: any Flak order for a null unit, else that troop.</summary>
    public static bool IsItem(ProductionOrder order, UnitDefinition unit) =>
        order != null && (unit == null ? order.type == ProductionType.Flak : order.type == ProductionType.Troop && order.unit == unit);

    /// <summary>The item in production on the base (null unit = Flak); false when nothing is.</summary>
    public static bool TryGetActiveItem(BaseController controller, out UnitDefinition unit)
    {
        unit = null;
        if (!TryGetActive(controller, out ProductionType type, out _, out _, out UnitDefinition active)) return false;
        unit = type == ProductionType.Troop ? active : null;
        return type == ProductionType.Flak || active != null;
    }

    /// <summary>True while the item (null = Flak) is the one in production on the base.</summary>
    public static bool IsActiveItem(BaseController controller, UnitDefinition unit) =>
        TryGetActiveItem(controller, out UnitDefinition active) && active == unit;

    /// <summary>Unstarted units of the item (null = Flak) waiting in the base's shared queue.</summary>
    public static int PendingOf(BaseController controller, UnitDefinition unit)
    {
        BaseProductionQueue queue = GetQueue(controller);
        if (queue == null) return 0;
        int n = 0;
        foreach (ProductionOrder o in queue.Orders) if (IsItem(o, unit)) n += Math.Max(0, o.remaining);
        return n;
    }

    /// <summary>
    /// True while the base has ANY production in the shared queue: an active build (Flak or troop) or unstarted items
    /// waiting. A click on any production box then opens the queue window (with the active build's cancel) instead of
    /// silently queueing (2026-12-12 correction).
    /// </summary>
    public static bool HasAnyProduction(BaseController controller)
    {
        if (TryGetActive(controller, out _, out _, out _, out _)) return true;
        BaseProductionQueue queue = GetQueue(controller);
        if (queue == null) return false;
        foreach (ProductionOrder o in queue.Orders) if (o.remaining > 0) return true;
        return false;
    }

    /// <summary>True when the item (null = Flak) is in production or waiting in the base's shared queue.</summary>
    public static bool HasProductionOf(BaseController controller, UnitDefinition unit) =>
        IsActiveItem(controller, unit) || PendingOf(controller, unit) > 0;

    /// <summary>
    /// Cancels every UNSTARTED unit of the item (null = Flak) through <see cref="RemoveOrder(BaseController, int, ResourceManager, int)"/>,
    /// so each order is refunded with exactly the existing proportional queue-fee rules. The unit in production is never
    /// touched (it has its own cancel). Returns the combined Gold moved; Removed when anything was cancelled.
    /// </summary>
    public static ProductionQueueOperation CancelPendingOf(BaseController controller, UnitDefinition unit, ResourceManager resources = null)
    {
        if (resources == null) resources = ResourceManager.Instance;
        var total = new ProductionQueueOperation { result = ProductionQueueResult.NothingToRemove };
        if (CheckManageable(controller) is var check && check != ProductionQueueResult.Accepted) { total.result = check; return total; }
        BaseProductionQueue queue = GetQueue(controller);
        if (queue == null) return total;
        var ids = new List<int>();
        foreach (ProductionOrder o in queue.Orders) if (o.remaining > 0 && IsItem(o, unit)) ids.Add(o.id);
        foreach (int id in ids)
        {
            ProductionQueueOperation op = RemoveOrder(controller, id, resources);
            if (!op.Succeeded) continue;
            total.result = ProductionQueueResult.Removed;
            total.refundOwed += op.refundOwed;
            total.refundCredited += op.refundCredited;
        }

        return total;
    }

    public static ProductionQueueOperation IncreaseOrder(BaseController controller, int orderId, int quantity, int expectedUsedUnits = -1) =>
        IncreaseOrder(controller, orderId, quantity, ResourceManager.Instance, expectedUsedUnits);

    /// <summary>Adds <paramref name="quantity"/> units to an order, charging the queue fee of the added quantity only (a new tranche).</summary>
    public static ProductionQueueOperation IncreaseOrder(BaseController controller, int orderId, int quantity, ResourceManager resources,
        int expectedUsedUnits = -1)
    {
        var op = new ProductionQueueOperation { orderId = orderId };
        BaseProductionQueue queue = GetQueue(controller);
        ProductionOrder order = queue != null ? queue.Find(orderId) : null;
        if (CheckManageable(controller) is var check && check != ProductionQueueResult.Accepted) { op.result = check; return op; }
        if (order == null) { op.result = ProductionQueueResult.OrderNotFound; return op; }
        if (expectedUsedUnits >= 0 && expectedUsedUnits != queue.UsedUnits) { op.result = ProductionQueueResult.QueueChanged; return op; }
        op.result = EvaluateAdd(controller, order.type, quantity, resources, out long fee);
        if (op.result != ProductionQueueResult.Accepted) return op;

        if (!resources.TrySpend(ResourceType.Gold, fee, out ResourceTransactionResult spend))
        {
            op.result = ProductionQueueResult.SpendFailed;
            return op;
        }

        order.tranches.Add(new FeeTranche(quantity, fee));
        order.requested += quantity;
        order.remaining += quantity;
        op.feeCharged = fee;
        op.result = ProductionQueueResult.Updated;
        queue.PausePermanent = false;
        queue.MarkDirty();
        queue.RaiseChanged();
        return op;
    }

    // ------------------------------------------------------------------ reduce / remove

    public static ProductionQueueOperation ReduceOrder(BaseController controller, int orderId, int quantity, int expectedRemaining = -1) =>
        ReduceOrder(controller, orderId, quantity, ResourceManager.Instance, expectedRemaining);

    /// <summary>
    /// Removes <paramref name="quantity"/> UNSTARTED units from an order and refunds their queue fee proportionally
    /// (newest tranche first). The unit in production is never affected. An order with nothing left (and no unit in
    /// production) disappears. <paramref name="expectedRemaining"/> (when &gt;= 0) guards against a stale view.
    /// </summary>
    public static ProductionQueueOperation ReduceOrder(BaseController controller, int orderId, int quantity, ResourceManager resources,
        int expectedRemaining = -1)
    {
        var op = new ProductionQueueOperation { orderId = orderId };
        if (CheckManageable(controller) is var check && check != ProductionQueueResult.Accepted) { op.result = check; return op; }
        BaseProductionQueue queue = GetQueue(controller);
        ProductionOrder order = queue != null ? queue.Find(orderId) : null;
        if (order == null) { op.result = ProductionQueueResult.OrderNotFound; return op; }
        if (expectedRemaining >= 0 && expectedRemaining != order.remaining) { op.result = ProductionQueueResult.QueueChanged; return op; }
        if (quantity <= 0) { op.result = ProductionQueueResult.InvalidQuantity; return op; }
        if (order.remaining <= 0) { op.result = ProductionQueueResult.NothingToRemove; return op; }

        int take = Math.Min(quantity, order.remaining);
        op.refundOwed = RemoveUnstarted(order, take);
        op.refundCredited = CreditGold(resources, op.refundOwed); // unstarted troops paid no materials: the fee share is all
        bool gone = order.remaining == 0 && queue.ActiveOrderId != order.id;
        if (gone) queue.RemoveOrder(order);
        op.result = gone ? ProductionQueueResult.Removed : ProductionQueueResult.Updated;
        queue.LastRefund = op;
        queue.PausePermanent = false;
        queue.MarkDirty();
        queue.RaiseChanged();
        return op;
    }

    /// <summary>Removes every unstarted unit of an order (its unit in production, if any, finishes).</summary>
    public static ProductionQueueOperation RemoveOrder(BaseController controller, int orderId, int expectedRemaining = -1) =>
        RemoveOrder(controller, orderId, ResourceManager.Instance, expectedRemaining);

    public static ProductionQueueOperation RemoveOrder(BaseController controller, int orderId, ResourceManager resources, int expectedRemaining = -1)
    {
        BaseProductionQueue queue = GetQueue(controller);
        ProductionOrder order = queue != null ? queue.Find(orderId) : null;
        int all = order != null ? Math.Max(1, order.remaining) : 1;
        return ReduceOrder(controller, orderId, all, resources, expectedRemaining);
    }

    /// <summary>Unstarted units waiting on the base (every order's remaining quantity; the unit in production is not included).</summary>
    public static int QueuedUnits(BaseController controller)
    {
        BaseProductionQueue queue = GetQueue(controller);
        if (queue == null) return 0;
        int n = 0;
        foreach (ProductionOrder o in queue.Orders) n += Math.Max(0, o.remaining);
        return n;
    }

    /// <summary>
    /// Simplified queue UI (2026-12-02): cancels every UNSTARTED unit of every order through <see cref="RemoveOrder(BaseController, int, ResourceManager, int)"/>,
    /// so each order is refunded with exactly the existing proportional rules. The unit already in production is never
    /// affected and finishes normally. Returns the combined Gold moved; Removed when anything was cancelled, otherwise
    /// the first refusal (NothingToRemove when nothing was waiting).
    /// </summary>
    public static ProductionQueueOperation CancelQueued(BaseController controller, ResourceManager resources = null)
    {
        if (resources == null) resources = ResourceManager.Instance;
        var total = new ProductionQueueOperation { result = ProductionQueueResult.NothingToRemove };
        if (CheckManageable(controller) is var check && check != ProductionQueueResult.Accepted) { total.result = check; return total; }
        BaseProductionQueue queue = GetQueue(controller);
        if (queue == null) return total;

        var ids = new List<int>();
        foreach (ProductionOrder o in queue.Orders) if (o.remaining > 0) ids.Add(o.id);
        bool any = false;
        foreach (int id in ids)
        {
            ProductionQueueOperation op = RemoveOrder(controller, id, resources);
            if (!op.Succeeded) continue;
            any = true;
            total.refundOwed += op.refundOwed;
            total.refundCredited += op.refundCredited;
        }

        if (any) total.result = ProductionQueueResult.Removed;
        return total;
    }

    /// <summary>Removes <paramref name="units"/> unstarted units, newest tranche first; returns the Gold refund owed.</summary>
    private static long RemoveUnstarted(ProductionOrder order, int units)
    {
        long owed = 0;
        int left = units;
        for (int i = order.tranches.Count - 1; i >= 0 && left > 0; i--)
        {
            int taken = order.tranches[i].Remove(left, out long delta);
            owed += delta;
            left -= taken;
        }

        order.remaining -= units - left;
        return owed;
    }

    /// <summary>Credits a refund up to the free Gold capacity; returns the amount actually credited (never more than owed).</summary>
    private static long CreditGold(ResourceManager resources, long owed)
    {
        if (owed <= 0 || resources == null || resources.Ledger == null) return 0;
        long room = owed;
        if (resources.TryGetCapacity(ResourceType.Gold, out long capacity) && resources.TryGetBalance(ResourceType.Gold, out long balance))
            room = Math.Min(owed, Math.Max(0, capacity - balance));
        if (room <= 0) return 0;
        if (!resources.Ledger.TryAdd(ResourceType.Gold, room, out ResourceTransactionResult result))
        {
            Debug.LogWarning($"Production queue: refund of {room} Gold was refused ({result}).");
            return 0;
        }

        if (room < owed) Debug.LogWarning($"Production queue: {owed - room} Gold of a {owed} Gold queue-fee refund exceeded the Gold storage and was not credited.");
        return room;
    }

    // ------------------------------------------------------------------ pause

    public static ProductionQueueOperation Pause(BaseController controller) => SetManualPause(controller, true);
    public static ProductionQueueOperation Resume(BaseController controller) => SetManualPause(controller, false);

    private static ProductionQueueOperation SetManualPause(BaseController controller, bool paused)
    {
        var op = new ProductionQueueOperation();
        if (CheckManageable(controller) is var check && check != ProductionQueueResult.Accepted) { op.result = check; return op; }
        BaseProductionQueue queue = EnsureQueue(controller);
        queue.ManuallyPaused = paused;
        op.result = paused ? ProductionQueueResult.Paused : ProductionQueueResult.Resumed;
        queue.MarkDirty();
        Process(controller);
        queue.RaiseChanged();
        return op;
    }

    // ------------------------------------------------------------------ ownership

    /// <summary>
    /// Approved ownership-loss policy: every unstarted unit of every order is removed with its proportional queue-fee
    /// refund, the queue becomes empty (and un-paused) for the next owner. A unit already handed to the construction
    /// system keeps building there as an ordinary order (it is not cancelled or refunded).
    /// </summary>
    public static ProductionQueueOperation ClearForOwnershipLoss(BaseController controller, ResourceManager resources = null)
    {
        var op = new ProductionQueueOperation { result = ProductionQueueResult.Removed };
        BaseProductionQueue queue = GetQueue(controller);
        if (queue == null || (queue.Orders.Count == 0 && !queue.HasActive && !queue.ManuallyPaused)) return op;
        resources = resources ?? ResourceManager.Instance;
        foreach (ProductionOrder order in queue.Orders)
        {
            op.refundOwed += RemoveUnstarted(order, order.remaining);
        }

        op.refundCredited = CreditGold(resources, op.refundOwed);
        queue.ClearAllOrders();
        queue.ClearActive();
        queue.ManuallyPaused = false;
        queue.PausePermanent = false;
        queue.State = ProductionQueueState.Empty;
        queue.PauseReason = ProductionPauseReason.None;
        queue.PauseText = null;
        queue.LastRefund = op;
        queue.RaiseChanged();
        return op;
    }

    // ------------------------------------------------------------------ cancel the item in production (Phase 4)

    /// <summary>Share of the paid resources a cancelled item gives back: 90%, rounded down.</summary>
    public const int CancelRefundPercent = 90;

    /// <summary>90% of <paramref name="paid"/>, rounded down (pure).</summary>
    public static long CancelRefund(long paid) => paid <= 0 ? 0 : paid * CancelRefundPercent / 100;

    /// <summary>
    /// What cancelling the item in production gives back of <paramref name="paid"/> <paramref name="resource"/>:
    /// Military and Economy are capacity reservations, released in full (100%); consumable materials (Concrete, Iron,
    /// Aluminium, Fuel) are refunded at <see cref="CancelRefundPercent"/>% (floor).
    /// </summary>
    public static long CancelRefund(ResourceType resource, long paid) =>
        paid <= 0 ? 0 : ResourceLedger.TracksUsage(resource) ? paid : CancelRefund(paid);

    /// <summary>What is in production on the base right now (for the cancel prompt), or false.</summary>
    public static bool TryGetActive(BaseController controller, out ProductionType type, out string label, out string token, out UnitDefinition unit)
    {
        type = ProductionType.Flak; label = null; token = null; unit = null;
        BaseProductionQueue queue = GetQueue(controller);
        if (queue == null || !queue.HasActive) return false;
        type = queue.ActiveType;
        token = queue.ActiveToken;
        if (type == ProductionType.Troop)
        {
            BaseUnitProduction.Order o = TroopQueueAdapter.OrderOf(token);
            unit = o != null ? o.Definition : queue.Find(queue.ActiveOrderId)?.unit;
            label = (unit != null ? unit.displayName : "Troop") + (o != null ? " #" + o.Number : string.Empty);
        }
        else label = "Flak #" + queue.ActiveUnitNumber;
        return true;
    }

    /// <summary>Resources the item in production actually paid (Flak materials or the troop's snapshot).</summary>
    public static List<KeyValuePair<ResourceType, long>> ActivePaid(BaseController controller)
    {
        var paid = new List<KeyValuePair<ResourceType, long>>();
        BaseProductionQueue queue = GetQueue(controller);
        if (queue == null || !queue.HasActive) return paid;
        if (queue.ActiveType == ProductionType.Troop)
        {
            BaseUnitProduction.Order o = TroopQueueAdapter.OrderOf(queue.ActiveToken);
            if (o != null) foreach (UnitCost c in o.Paid) if (c.amount > 0) paid.Add(new KeyValuePair<ResourceType, long>(c.resource, c.amount));
        }
        else
        {
            BaseFlakConstruction construction = BaseConstruction.GetConstructionQueue(controller);
            if (construction != null)
                foreach (BaseFlakConstruction.Order o in construction.Queue)
                    if (o.SlotId == queue.ActiveToken)
                        foreach (KeyValuePair<ResourceType, long> a in o.Cost.Amounts()) if (a.Value > 0) paid.Add(a);
        }

        return paid;
    }

    public static ProductionQueueOperation CancelActive(BaseController controller, string expectedToken) =>
        CancelActive(controller, expectedToken, ResourceManager.Instance);

    /// <summary>
    /// Cancels the item IN PRODUCTION on the base (a Flak under construction or a troop being produced), atomically on
    /// the main thread:
    ///   1. validates ownership and that <paramref name="expectedToken"/> (when not null; BaseProductionQueue.
    ///      ActiveCancelToken, unique per activation) is still the item in production: a repeated or stale request finds a different token (or none) and changes nothing;
    ///   2. removes the item from its executor (the Flak's reserved position is released; the troop's capacity slot is
    ///      freed); no other queue entry is touched;
    ///   3. refunds 90% (floor) of every consumable material the item actually paid, credited ABOVE storage capacity
    ///      (950,000 + 100,000 = 1,050,000), the other 10% is forfeited; Military and Economy are capacity reservations
    ///      and are released in full (100%), so the player's total capacity never shrinks. Gold spent on the queue fee or on Half-Time Builds for it
    ///      is NOT refunded (both were consumed when the item started / was accelerated);
    ///   4. processes the queue, so the next item starts at once.
    /// </summary>
    public static ProductionQueueOperation CancelActive(BaseController controller, string expectedToken, ResourceManager resources)
    {
        var op = new ProductionQueueOperation { refunded = new List<KeyValuePair<ResourceType, long>>() };
        if (controller == null) { op.result = ProductionQueueResult.InvalidBase; return op; }
        if (!controller.IsPlayerOwned) { op.result = ProductionQueueResult.NotOwned; return op; }
        BaseProductionQueue queue = GetQueue(controller);
        if (queue == null || !queue.HasActive) { op.result = ProductionQueueResult.NothingInProduction; return op; }
        if (expectedToken != null && expectedToken != queue.ActiveCancelToken) { op.result = ProductionQueueResult.QueueChanged; return op; }
        if (resources == null || resources.Ledger == null) { op.result = ProductionQueueResult.NoResourceSystem; return op; }

        TryGetActive(controller, out ProductionType type, out op.itemLabel, out string token, out _);
        List<KeyValuePair<ResourceType, long>> paid = ActivePaid(controller);
        bool removed;
        if (type == ProductionType.Troop)
        {
            BaseUnitProduction line = UnitProductionRules.GetQueue(controller);
            BaseUnitProduction.Order o = TroopQueueAdapter.OrderOf(token);
            removed = line != null && o != null && line.RemoveHeadForCancel(o.Serial) != null;
        }
        else
        {
            BaseFlakConstruction construction = BaseConstruction.GetConstructionQueue(controller);
            BaseFlakDefence defence = BaseConstruction.GetDefence(controller);
            int index = -1;
            if (construction != null)
                for (int i = 0; i < construction.Count; i++) if (construction.Queue[i].SlotId == token) index = i;
            removed = index >= 0 && construction.RemoveAt(index) != null;
            if (removed && defence != null) defence.ReleaseReservation(token);
        }

        if (!removed) { op.result = ProductionQueueResult.NothingInProduction; return op; }

        foreach (KeyValuePair<ResourceType, long> p in paid)
        {
            long back = CancelRefund(p.Key, p.Value);
            long forfeited = p.Value - back;
            if (back > 0 && !ResourceRefunds.CreditAboveCapacity(resources, p.Key, back))
                Debug.LogWarning($"Cancel refund of {back} {p.Key} was refused by the ledger.", controller);
            ResourceRefunds.WriteOff(resources, p.Key, forfeited);
            op.refunded.Add(new KeyValuePair<ResourceType, long>(p.Key, back));
        }

        if (type == ProductionType.Troop) TroopQueueAdapter.Forget(token);
        ProductionOrder order = queue.Find(queue.ActiveOrderId);
        if (order != null) order.cancelled++;
        queue.ClearActive();
        if (order != null && order.remaining == 0) queue.RemoveOrder(order);
        op.orderId = order != null ? order.id : 0;
        op.result = ProductionQueueResult.Removed;
        queue.MarkDirty();
        Process(controller);
        queue.RaiseChanged();
        return op;
    }

    // ------------------------------------------------------------------ time hand-off

    /// <summary>
    /// Leftover processing time, category-independent: an executor whose item finished <paramref name="seconds"/> before
    /// the end of its tick, and whose queue is now empty, passes that time to the item the universal queue started
    /// next when it lives in the OTHER executor (troop to Flak, Flak to troop). The same executor already continues
    /// with the leftover in its own loop (Flak to Flak, troop to troop). Nothing happens without a next item.
    /// </summary>
    public static void CarryLeftover(BaseController controller, ProductionType finished, double seconds)
    {
        if (controller == null || !(seconds > 1e-9) || double.IsInfinity(seconds)) return;
        BaseProductionQueue queue = GetQueue(controller);
        if (queue == null || !queue.HasActive || queue.ActiveType == finished) return;
        if (queue.ActiveType == ProductionType.Troop)
        {
            BaseUnitProduction line = UnitProductionRules.GetQueue(controller);
            if (line != null) line.TickCarried(seconds);
        }
        else
        {
            BaseFlakConstruction construction = BaseConstruction.GetConstructionQueue(controller);
            if (construction != null) construction.TickCarried(seconds);
        }
    }

    // ------------------------------------------------------------------ processing

    /// <summary>
    /// One processing step for the base's queue (BaseProductionQueue.Update calls it; tests call it directly):
    ///   1. reconcile the unit in production (completed or failed in the existing system);
    ///   2. a base the player no longer owns is cleared (ownership policy);
    ///   3. with a unit in production: RUNNING (one at a time);
    ///   4. manual pause: MANUALLY PAUSED (nothing new starts);
    ///   5. otherwise check the orders in queue order and start exactly one, or AUTOMATICALLY PAUSED with the reason;
    ///      an order whose executor holds work outside the queue waits for it (WAITING FOR EXISTING CONSTRUCTION).
    /// The only order ever passed over is a troop waiting for group capacity (it stays pending, paid once); nothing
    /// else is skipped and no order is ever deleted here.
    /// </summary>
    public static ProductionQueueState Process(BaseController controller)
    {
        BaseProductionQueue queue = GetQueue(controller);
        if (queue == null) return ProductionQueueState.Empty;
        ProductionQueueState before = queue.State;
        string beforeText = queue.PauseText;
        bool changed = Reconcile(controller, queue);

        if (queue.Orders.Count == 0 && !queue.HasActive)
        {
            SetState(queue, queue.ManuallyPaused ? ProductionQueueState.ManuallyPaused : ProductionQueueState.Empty, default);
        }
        else if (!controller.IsPlayerOwned)
        {
            ClearForOwnershipLoss(controller);
            changed = true;
        }
        else if (queue.HasActive)
        {
            SetState(queue, queue.ManuallyPaused ? ProductionQueueState.ManuallyPaused : ProductionQueueState.Running, default);
        }
        else if (queue.ManuallyPaused)
        {
            SetState(queue, ProductionQueueState.ManuallyPaused, default);
        }
        else
        {
            // In queue order. A troop the Group Limit cannot take yet stays pending and the next order is tried; any
            // other block pauses the queue at that order (orders are never skipped for resources or limits).
            // Work outside the queue (direct Flak construction, or a troop line busy with an excluded unit such as the
            // Conquest Truck) holds only the orders that need THAT executor: a Flak order waits at its place (WAITING
            // FOR EXISTING CONSTRUCTION); troop orders stay pending while the troop line is busy, so later Flaks may
            // proceed, exactly as a troop waiting for group capacity does.
            ProductionStartCheck capacityWait = default;
            bool waitingTroop = false, waitingOther = false, decided = false;
            for (int i = 0; i < queue.Orders.Count && !decided; i++)
            {
                ProductionOrder head = queue.Orders[i];
                if (head.remaining <= 0) continue;
                IProductionAdapter adapter = Adapter(head.type);
                if (adapter != null && adapter.IsAvailable && adapter.IsBusyWithOtherWork(controller, null))
                {
                    waitingOther = true;
                    if (head.type == ProductionType.Troop) continue;
                    SetState(queue, ProductionQueueState.WaitingForExistingConstruction, default);
                    decided = true;
                    break;
                }

                if (adapter == null || !adapter.IsAvailable)
                {
                    SetState(queue, ProductionQueueState.AutomaticallyPaused, new ProductionStartCheck
                    {
                        reason = ProductionPauseReason.TypeUnavailable, reasonText = adapter != null ? adapter.UnavailableText : "UNAVAILABLE", permanent = true
                    });
                    decided = true;
                    break;
                }

                ProductionStartCheck check = adapter.CheckNext(controller, head);
                if (!check.canStart && head.type == ProductionType.Troop && check.reason == ProductionPauseReason.GroupCapacity)
                {
                    if (!waitingTroop) capacityWait = check;
                    waitingTroop = true;
                    continue;
                }

                decided = true;
                if (!check.canStart)
                {
                    SetState(queue, ProductionQueueState.AutomaticallyPaused, check);
                }
                else if (adapter.TryStartNext(controller, head, check.unitNumber, out string token, out ProductionStartCheck failure))
                {
                    ConsumeOneUnit(head);
                    queue.SetActive(head.id, token, check.unitNumber, head.type);
                    SetState(queue, ProductionQueueState.Running, default);
                    changed = true;
                }
                else
                {
                    SetState(queue, ProductionQueueState.AutomaticallyPaused, failure);
                }
            }

            if (!decided)
            {
                if (waitingOther && !waitingTroop) SetState(queue, ProductionQueueState.WaitingForExistingConstruction, default);
                else SetState(queue, ProductionQueueState.AutomaticallyPaused, capacityWait);
            }
        }

        if (changed || queue.State != before || queue.PauseText != beforeText) queue.RaiseChanged();
        return queue.State;
    }

    /// <summary>The unit in production left the construction system: count it and free its capacity.</summary>
    private static bool Reconcile(BaseController controller, BaseProductionQueue queue)
    {
        if (!queue.HasActive) return false;
        ProductionOrder order = queue.Find(queue.ActiveOrderId);
        IProductionAdapter adapter = Adapter(queue.ActiveType);
        if (adapter.IsInProduction(controller, queue.ActiveToken)) return false;

        bool produced = adapter.WasProduced(controller, queue.ActiveToken);
        if (order != null)
        {
            if (produced) order.completed++;
            else
            {
                order.failed++;
                queue.LastFailure = $"Unit #{queue.ActiveUnitNumber} of order {order.id} failed in the construction system (its materials were refunded there).";
            }
        }

        queue.ClearActive();
        if (order != null && order.remaining == 0) queue.RemoveOrder(order);
        return true;
    }

    private static void ConsumeOneUnit(ProductionOrder order)
    {
        foreach (FeeTranche t in order.tranches)
        {
            if (t.Consume()) break; // oldest tranche first
        }

        order.remaining--;
        order.started++;
    }

    private static void SetState(BaseProductionQueue queue, ProductionQueueState state, ProductionStartCheck check)
    {
        queue.State = state;
        queue.PauseReason = state == ProductionQueueState.AutomaticallyPaused ? check.reason : ProductionPauseReason.None;
        queue.PauseText = state == ProductionQueueState.AutomaticallyPaused ? check.reasonText : null;
        queue.PausePermanent = state == ProductionQueueState.AutomaticallyPaused && check.permanent;
    }

    // ------------------------------------------------------------------ estimates for the menu

    /// <summary>
    /// The Flak number the first unit of a NEW order would get: built + every queued construction (Box 2 and the Box 10
    /// unit in production) + every unstarted Box 10 Flak ahead of it + 1. An estimate for display only.
    /// </summary>
    public static int NextFlakNumberForNewOrder(BaseController controller)
    {
        BaseFlakDefence defence = BaseConstruction.GetDefence(controller);
        BaseFlakConstruction construction = BaseConstruction.GetConstructionQueue(controller);
        int built = defence != null ? defence.ConstructedCount : 0;
        int queued = construction != null ? construction.Count : 0;
        int ahead = 0;
        BaseProductionQueue queue = GetQueue(controller);
        if (queue != null)
            foreach (ProductionOrder o in queue.Orders)
                if (o.type == ProductionType.Flak) ahead += o.remaining;
        return built + queued + ahead + 1;
    }
}
