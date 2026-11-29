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
    public static ProductionQueueResult EvaluateAdd(BaseController controller, ProductionType type, int quantity, ResourceManager resources, out long fee)
    {
        fee = ProductionQueueRules.QueueFee(quantity);
        ProductionQueueResult check = CheckManageable(controller);
        if (check != ProductionQueueResult.Accepted) return check;
        IProductionAdapter adapter = Adapter(type);
        if (adapter == null || !adapter.IsAvailable) return ProductionQueueResult.TypeUnavailable;
        if (quantity <= 0) return ProductionQueueResult.InvalidQuantity;
        if (UsedUnits(controller) + quantity > ProductionQueueRules.MaxUnits) return ProductionQueueResult.QueueLimitReached;
        if (resources == null || !resources.IsInitialized || !resources.IsConfigured(ResourceType.Gold)) return ProductionQueueResult.NoResourceSystem;
        if (!resources.CanSpend(ResourceType.Gold, fee)) return ProductionQueueResult.InsufficientGold;
        return ProductionQueueResult.Accepted;
    }

    public static ProductionQueueOperation AddOrder(BaseController controller, ProductionType type, int quantity, int expectedUsedUnits = -1) =>
        AddOrder(controller, type, quantity, ResourceManager.Instance, expectedUsedUnits);

    /// <summary>
    /// Adds a new order of <paramref name="quantity"/> units (charging only the queue fee). <paramref name="expectedUsedUnits"/>
    /// (when &gt;= 0) is the capacity the caller showed: a different live value means the view is stale and nothing happens.
    /// </summary>
    public static ProductionQueueOperation AddOrder(BaseController controller, ProductionType type, int quantity, ResourceManager resources,
        int expectedUsedUnits = -1)
    {
        var op = new ProductionQueueOperation();
        // A click made on a stale view is refused first, whatever else it would hit.
        if (expectedUsedUnits >= 0 && CheckManageable(controller) == ProductionQueueResult.Accepted && expectedUsedUnits != UsedUnits(controller))
        {
            op.result = ProductionQueueResult.QueueChanged;
            return op;
        }

        op.result = EvaluateAdd(controller, type, quantity, resources, out long fee);
        if (op.result != ProductionQueueResult.Accepted) return op;

        if (!resources.TrySpend(ResourceType.Gold, fee, out ResourceTransactionResult spend))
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
        op.refundCredited = CreditGold(resources, op.refundOwed);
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
        foreach (ProductionOrder order in queue.Orders) op.refundOwed += RemoveUnstarted(order, order.remaining);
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

    // ------------------------------------------------------------------ processing

    /// <summary>
    /// One processing step for the base's queue (BaseProductionQueue.Update calls it; tests call it directly):
    ///   1. reconcile the unit in production (completed or failed in the existing system);
    ///   2. a base the player no longer owns is cleared (ownership policy);
    ///   3. with a unit in production: RUNNING (one at a time);
    ///   4. manual pause: MANUALLY PAUSED (nothing new starts);
    ///   5. older work in the construction system (Box 2): WAITING FOR EXISTING CONSTRUCTION;
    ///   6. otherwise check the head order's next unit and start exactly one, or AUTOMATICALLY PAUSED with the reason.
    /// Never skips an order, never starts a later order, never deletes orders.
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
            ProductionOrder head = queue.Orders[0];
            IProductionAdapter adapter = Adapter(head.type);
            if (adapter == null || !adapter.IsAvailable)
            {
                SetState(queue, ProductionQueueState.AutomaticallyPaused, new ProductionStartCheck
                {
                    reason = ProductionPauseReason.TypeUnavailable, reasonText = adapter != null ? adapter.UnavailableText : "UNAVAILABLE", permanent = true
                });
            }
            else if (adapter.IsBusyWithOtherWork(controller, null))
            {
                SetState(queue, ProductionQueueState.WaitingForExistingConstruction, default);
            }
            else
            {
                ProductionStartCheck check = adapter.CheckNext(controller);
                if (!check.canStart)
                {
                    SetState(queue, ProductionQueueState.AutomaticallyPaused, check);
                }
                else if (adapter.TryStartNext(controller, check.unitNumber, out string token, out ProductionStartCheck failure))
                {
                    ConsumeOneUnit(head);
                    queue.SetActive(head.id, token, check.unitNumber);
                    SetState(queue, ProductionQueueState.Running, default);
                    changed = true;
                }
                else
                {
                    SetState(queue, ProductionQueueState.AutomaticallyPaused, failure);
                }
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
        IProductionAdapter adapter = Adapter(order != null ? order.type : ProductionType.Flak);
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
