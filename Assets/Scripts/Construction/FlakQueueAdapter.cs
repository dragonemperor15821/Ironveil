using System.Collections.Generic;
using System.Text;
using Ironveil.Economy;

/// <summary>
/// Box 10 -> existing Flak construction. Never builds anything itself: the next Flak is checked with the read-only
/// BaseConstruction.EvaluateFlakConstruction and started with BaseConstruction.TryStartFlakConstruction (which spends
/// that Flak's normal Concrete / Iron / Aluminium, reserves its position and queues it on the base's
/// BaseFlakConstruction, exactly like Box 2). The started order is tracked by its reserved slot ID, which is unique on
/// the base while it is queued, so Box 10 always distinguishes its own Flak from Box 2 orders.
/// Costs, times, positions, the 28-Flak maximum and completion behaviour are entirely the existing system's.
/// </summary>
public sealed class FlakQueueAdapter : IProductionAdapter
{
    public ProductionType Type => ProductionType.Flak;
    public bool IsAvailable => true;
    public string UnavailableText => string.Empty;

    public bool IsBusyWithOtherWork(BaseController controller, string activeToken)
    {
        BaseFlakConstruction queue = BaseConstruction.GetConstructionQueue(controller);
        if (queue == null) return false;
        foreach (BaseFlakConstruction.Order order in queue.Queue)
            if (activeToken == null || order.SlotId != activeToken) return true;
        return false;
    }

    public ProductionStartCheck CheckNext(BaseController controller, ProductionOrder order) => CheckNext(controller);

    public ProductionStartCheck CheckNext(BaseController controller)
    {
        return FromQuote(BaseConstruction.EvaluateFlakConstruction(controller));
    }

    public bool TryStartNext(BaseController controller, ProductionOrder order, int expectedUnitNumber, out string token, out ProductionStartCheck failure)
    {
        token = null;
        failure = default;
        BaseFlakConstruction before = BaseConstruction.GetConstructionQueue(controller);
        var existing = new HashSet<string>();
        if (before != null) foreach (BaseFlakConstruction.Order o in before.Queue) existing.Add(o.SlotId);

        FlakConstructionResult result = BaseConstruction.TryStartFlakConstruction(controller, expectedUnitNumber);
        if (result != FlakConstructionResult.Started)
        {
            failure = FromQuote(BaseConstruction.EvaluateFlakConstruction(controller));
            if (failure.canStart)
            {
                failure.canStart = false;
                failure.reason = ProductionPauseReason.RequirementUnavailable;
                failure.reasonText = "FLAK CONSTRUCTION COULD NOT START (" + result + ")";
            }

            return false;
        }

        BaseFlakConstruction queue = BaseConstruction.GetConstructionQueue(controller);
        for (int i = queue.Count - 1; i >= 0; i--)
        {
            if (existing.Contains(queue.Queue[i].SlotId)) continue;
            token = queue.Queue[i].SlotId; // the order this call just added
            return true;
        }

        failure = new ProductionStartCheck { reason = ProductionPauseReason.RequirementUnavailable, reasonText = "FLAK ORDER NOT FOUND AFTER STARTING" };
        return false;
    }

    public bool IsInProduction(BaseController controller, string token)
    {
        BaseFlakConstruction queue = BaseConstruction.GetConstructionQueue(controller);
        if (queue == null || token == null) return false;
        foreach (BaseFlakConstruction.Order order in queue.Queue)
            if (order.SlotId == token) return true;
        return false;
    }

    public bool WasProduced(BaseController controller, string token)
    {
        BaseFlakDefence defence = BaseConstruction.GetDefence(controller);
        BuildingSlot slot = defence != null && token != null ? defence.GetSlot(token) : null;
        return slot != null && slot.IsOccupied && slot.Occupant.Type == BuildingType.Flak;
    }

    /// <summary>Maps the existing construction quote onto the queue's pause reasons (pure).</summary>
    public static ProductionStartCheck FromQuote(FlakConstructionQuote q)
    {
        var check = new ProductionStartCheck { unitNumber = q.flakNumber };
        switch (q.status)
        {
            case FlakConstructionResult.Available:
                check.canStart = true;
                break;
            case FlakConstructionResult.InsufficientResources:
                check.reason = ProductionPauseReason.InsufficientResources;
                check.reasonText = "INSUFFICIENT RESOURCES: " + Amounts(q.missing) + " short for Flak #" + q.flakNumber;
                break;
            case FlakConstructionResult.StorageInsufficient:
                check.reason = ProductionPauseReason.StorageInsufficient;
                check.reasonText = "STORAGE INSUFFICIENT: Flak #" + q.flakNumber + " costs more than you can store (" + Amounts(q.exceedsStorage) + " over)";
                break;
            case FlakConstructionResult.MaxCapacity:
                check.reason = ProductionPauseReason.MaximumFlakCapacity;
                check.reasonText = "MAXIMUM FLAK CAPACITY REACHED: all " + FlakConstructionRules.MaxFlaks + " positions are built or under construction";
                check.permanent = true;
                break;
            case FlakConstructionResult.BaseDestroyed:
            case FlakConstructionResult.InvalidBase:
                check.reason = ProductionPauseReason.BaseDestroyed;
                check.reasonText = "BASE DESTROYED: it has no surviving turrets";
                break;
            case FlakConstructionResult.NotOwned:
                check.reason = ProductionPauseReason.NotOwned;
                check.reasonText = "NOT YOUR BASE";
                break;
            case FlakConstructionResult.UpgradeInProgress:
                check.reason = ProductionPauseReason.UpgradeInProgress;
                check.reasonText = "FLAK UPGRADE IN PROGRESS";
                break;
            case FlakConstructionResult.RebuildNotEligible:
                check.reason = ProductionPauseReason.RequirementUnavailable;
                check.reasonText = "TURRET #" + FlakConstructionRules.RebuildFlak + " IS REBUILD-ONLY";
                check.permanent = true;
                break;
            default:
                check.reason = ProductionPauseReason.RequirementUnavailable;
                check.reasonText = "FLAK CONSTRUCTION UNAVAILABLE (" + q.status + ")";
                break;
        }

        return check;
    }

    private static string Amounts(List<KeyValuePair<ResourceType, long>> amounts)
    {
        var sb = new StringBuilder();
        if (amounts == null) return string.Empty;
        foreach (KeyValuePair<ResourceType, long> a in amounts)
        {
            if (sb.Length > 0) sb.Append(", ");
            sb.Append(ResourceHudFormat.Amount(a.Value)).Append(' ').Append(a.Key);
        }

        return sb.ToString();
    }
}

/// <summary>
/// Universal queue -> troop production line (2026-12-03). NO RESERVATION (2026-12-12): a troop order paid nothing for
/// its materials when it was added, so starting one SPENDS that troop's normal price now (every cost through
/// ResourceManager.TrySpend, all or nothing) and hands it, with exactly what it paid, to the base's BaseUnitProduction,
/// which builds and deploys it as before and reserves its capacity slot at once. Each start is one ledger transaction,
/// so the resource HUD falls with every troop that starts.
///   - A troop the Group Limit cannot take yet stays pending (GroupCapacity) and later items may proceed.
///   - A troop the resources cannot pay pauses the queue at that order (InsufficientResources / StorageInsufficient):
///     nothing is removed or skipped, and the queue resumes by itself when the resources arrive (resource events mark
///     the queue dirty).
/// The tracking token is the line order's unique serial.
/// </summary>
public sealed class TroopQueueAdapter : IProductionAdapter
{
    public const string TokenPrefix = "troop#";
    private static readonly Dictionary<string, BaseUnitProduction.Order> started = new Dictionary<string, BaseUnitProduction.Order>();

    public ProductionType Type => ProductionType.Troop;
    public bool IsAvailable => true;
    public string UnavailableText => string.Empty;

    /// <summary>True while the troop line holds an order the universal queue did not hand over (direct TryStart calls).</summary>
    public bool IsBusyWithOtherWork(BaseController controller, string activeToken)
    {
        BaseUnitProduction line = UnitProductionRules.GetQueue(controller);
        if (line == null || line.Count == 0) return false;
        for (int i = 0; i < line.Count; i++)
            if (activeToken == null || TokenPrefix + line.Queue[i].Serial != activeToken) return true;
        return false;
    }

    public ProductionStartCheck CheckNext(BaseController controller, ProductionOrder order)
    {
        var check = new ProductionStartCheck();
        UnitDefinition def = order != null ? order.unit : null;
        BaseUnitProduction line = UnitProductionRules.GetQueue(controller);
        check.unitNumber = line != null ? line.ProducedCount + line.Count + 1 : 1;
        UnitProductionQuote q = UnitProductionRules.Evaluate(controller, def, ResourceManager.Instance);
        switch (q.status)
        {
            // Resources are checked AFTER the group capacity (below): a troop waiting for capacity never blocks the queue.
            case UnitProductionResult.Available:
            case UnitProductionResult.InsufficientResources:
            case UnitProductionResult.StorageInsufficient:
                break;
            case UnitProductionResult.NoResourceSystem:
                check.reason = ProductionPauseReason.RequirementUnavailable; check.reasonText = "RESOURCE SYSTEM NOT RUNNING"; return check;
            case UnitProductionResult.NotOwned:
                check.reason = ProductionPauseReason.NotOwned; check.reasonText = "NOT YOUR BASE"; return check;
            case UnitProductionResult.BaseDestroyed:
                check.reason = ProductionPauseReason.BaseDestroyed; check.reasonText = "BASE DESTROYED: it has no surviving turrets"; return check;
            default:
                check.reason = ProductionPauseReason.RequirementUnavailable;
                check.reasonText = (def != null ? def.displayName.ToUpperInvariant() : "TROOP") + " CANNOT BE PRODUCED HERE (" + q.status + ")";
                check.permanent = true;
                return check;
        }

        if (!TroopGroups.GroupLimit.HasValue || TroopGroups.AvailableFor(def, controller) <= 0)
        {
            check.reason = ProductionPauseReason.GroupCapacity;
            check.reasonText = TroopGroups.GroupLimit.HasValue
                ? "WAITING FOR GROUP CAPACITY: " + def.displayName + " starts when the Group Limit has room"
                : "NO GROUP LIMIT ON THIS MAP: " + def.displayName + " waits until a Home Base defines one";
            return check;
        }

        if (q.status == UnitProductionResult.StorageInsufficient)
        {
            check.reason = ProductionPauseReason.StorageInsufficient;
            check.reasonText = "STORAGE INSUFFICIENT: " + def.displayName + " costs more than you can store (" + Amounts(q.exceedsStorage) + " over)";
            return check;
        }

        if (q.status == UnitProductionResult.InsufficientResources)
        {
            check.reason = ProductionPauseReason.InsufficientResources;
            check.reasonText = "INSUFFICIENT RESOURCES: " + Amounts(q.missing) + " short for " + def.displayName;
            return check;
        }

        check.canStart = true;
        return check;
    }

    private static string Amounts(List<KeyValuePair<ResourceType, long>> amounts)
    {
        var sb = new StringBuilder();
        if (amounts != null)
            foreach (KeyValuePair<ResourceType, long> a in amounts)
            {
                if (sb.Length > 0) sb.Append(", ");
                sb.Append(ResourceHudFormat.Amount(a.Value)).Append(' ').Append(a.Key);
            }

        return sb.ToString();
    }

    public bool TryStartNext(BaseController controller, ProductionOrder order, int expectedUnitNumber, out string token, out ProductionStartCheck failure)
    {
        token = null;
        failure = CheckNext(controller, order);
        if (!failure.canStart) return false;
        // Pay this troop's normal price NOW (all or nothing): the one moment its materials leave the ledger.
        ResourceManager resources = ResourceManager.Instance;
        var spent = new List<UnitCost>(order.unit.costs.Count);
        foreach (UnitCost cost in order.unit.costs)
        {
            if (cost.amount <= 0) continue;
            if (!resources.TrySpend(cost.resource, cost.amount, out ResourceTransactionResult _))
            {
                UnitProductionRules.Refund(resources, spent, controller);
                failure = CheckNext(controller, order);
                if (failure.canStart)
                    failure = new ProductionStartCheck { reason = ProductionPauseReason.RequirementUnavailable, reasonText = "TROOP PAYMENT FAILED (" + cost.resource + ")" };
                return false;
            }

            spent.Add(cost);
        }

        BaseUnitProduction line = UnitProductionRules.GetQueue(controller);
        if (line == null) line = controller.gameObject.AddComponent<BaseUnitProduction>();
        BaseUnitProduction.Order o = line.Enqueue(order.unit, spent);
        line.ReserveHead();
        token = TokenPrefix + o.Serial;
        started[token] = o;
        failure = default;
        return true;
    }

    /// <summary>The line order behind a token (null once reconciled or unknown).</summary>
    public static BaseUnitProduction.Order OrderOf(string token) =>
        token != null && started.TryGetValue(token, out BaseUnitProduction.Order o) ? o : null;

    public bool IsInProduction(BaseController controller, string token)
    {
        BaseUnitProduction.Order o = OrderOf(token);
        return o != null && o.Outcome == BaseUnitProduction.OrderOutcome.Pending && o.IsLive;
    }

    public bool WasProduced(BaseController controller, string token)
    {
        BaseUnitProduction.Order o = OrderOf(token);
        if (token != null) started.Remove(token); // asked once, when the queue reconciles the finished troop
        return o != null && o.Outcome == BaseUnitProduction.OrderOutcome.Produced;
    }

    /// <summary>Drops a token after its troop was cancelled (the queue already accounted for it).</summary>
    public static void Forget(string token) { if (token != null) started.Remove(token); }

    [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetForPlaySession() => started.Clear();
}
