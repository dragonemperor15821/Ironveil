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

    public ProductionStartCheck CheckNext(BaseController controller)
    {
        return FromQuote(BaseConstruction.EvaluateFlakConstruction(controller));
    }

    public bool TryStartNext(BaseController controller, int expectedUnitNumber, out string token, out ProductionStartCheck failure)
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
/// Reserved troop adapter: troop production does not exist in the project yet (no troop definitions, timers,
/// GroupLimit configuration or spawning), so it is always unavailable and never starts anything.
/// </summary>
public sealed class TroopQueueAdapter : IProductionAdapter
{
    public const string ComingSoon = "TROOP PRODUCTION - COMING SOON";

    public ProductionType Type => ProductionType.Troop;
    public bool IsAvailable => false;
    public string UnavailableText => ComingSoon;
    public bool IsBusyWithOtherWork(BaseController controller, string activeToken) => false;

    public ProductionStartCheck CheckNext(BaseController controller) =>
        new ProductionStartCheck { reason = ProductionPauseReason.TypeUnavailable, reasonText = ComingSoon, permanent = true };

    public bool TryStartNext(BaseController controller, int expectedUnitNumber, out string token, out ProductionStartCheck failure)
    {
        token = null;
        failure = CheckNext(controller);
        return false;
    }

    public bool IsInProduction(BaseController controller, string token) => false;
    public bool WasProduced(BaseController controller, string token) => false;
}
