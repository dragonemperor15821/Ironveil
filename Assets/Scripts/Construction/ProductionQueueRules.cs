using System;
using System.Collections.Generic;
using Ironveil.Economy;

/// <summary>
/// Row 1 Box 10 - the per-base production queue: the single source of its rules.
///
/// SHARED QUEUE (2026-12-12): ONE authoritative queue per base for Flaks (all four levels) AND every eligible troop,
/// with ONE capacity of 300 production items shared by all of them:
///   Capacity   300 items per base = every unstarted Flak + every unstarted troop of every order + the one item
///              (Flak or troop) in production. Adding Flaks leaves less room for troops and vice versa; cancelling,
///              removing or completing an item frees its place. The limit is checked synchronously on the main thread
///              before anything is charged, so rapid clicks can never push the queue past 300.
///   Queue fee  Gold, separate from production costs, for every QUANTITY order placed through the queue window - Flaks
///              and troops alike (2026-12-12): ceil(quantity / 10) = (quantity + 9) / 10 for the quantity being added
///              (1 -> 1, 10 -> 1, 11 -> 2, 45 -> 5, 300 -> 30). A single click on Box 2 or a Row 3 box adds one item
///              without a fee, as before.
///   Materials  NEVER reserved (2026-12-12): placing an order takes no Concrete / Iron / Aluminium / Fuel / Military /
///              Economy. Each item pays its normal price when it STARTS (the Flak construction system, or the troop
///              line via TroopQueueAdapter). When the next item cannot be paid the queue pauses at it (AUTOMATICALLY
///              PAUSED: INSUFFICIENT RESOURCES), keeps every remaining item and resumes on its own when it can.
///   Refunds    removing or reducing unstarted items refunds the queue fee proportionally per fee-paid tranche, with
///              cumulative floor rounding and the exact remainder on the final removal (see FeeTranche); unstarted
///              items paid no materials, so nothing else is owed. A unit handed to its production system has consumed
///              its fee.
///   Excluded   APC / Conquest Truck (base-conquest vehicles, <see cref="UsesSharedQueue"/>) never enter this queue:
///              they keep their own direct production on the troop line (UnitProductionRules.TryStart) and use none
///              of the 300 places.
/// </summary>
public static class ProductionQueueRules
{
    /// <summary>Capacity of the shared queue: Flaks and troops together, per base.</summary>
    public const int MaxUnits = 300;
    public const int UnitsPerGold = 10;

    /// <summary>Unit IDs that never use the shared queue (the APC is the Conquest Truck's design name).</summary>
    public static readonly string[] ExcludedUnitIds = { "conquesttruck", "apc" };

    /// <summary>
    /// True when <paramref name="unit"/> is produced through the shared queue. False for the APC / Conquest Truck
    /// (by unit ID or by its base-conquest role), which keep their direct production rules, and for null.
    /// </summary>
    public static bool UsesSharedQueue(UnitDefinition unit)
    {
        if (unit == null) return false;
        if (unit.supportRole == UnitSupportRole.BaseConquest) return false;
        if (unit.IsAirborne) return false; // aircraft: their own line (BaseAircraftProduction)
        string id = unit.unitId != null ? unit.unitId.Trim() : string.Empty;
        foreach (string excluded in ExcludedUnitIds)
            if (string.Equals(id, excluded, StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }

    /// <summary>Queue fee in Gold for adding <paramref name="quantity"/> units: (quantity + 9) / 10; 0 for quantity &lt;= 0.</summary>
    public static long QueueFee(long quantity) => quantity <= 0 ? 0 : (quantity + UnitsPerGold - 1) / UnitsPerGold;

    /// <summary>Integer floor of a / b for a &gt;= 0, b &gt; 0.</summary>
    public static long FloorDiv(long a, long b) => a / b;

    /// <summary>Integer ceiling of a / b for a &gt;= 0, b &gt; 0.</summary>
    public static long CeilDiv(long a, long b) => (a + b - 1) / b;

    /// <summary>
    /// Estimated normal Flak construction cost of <paramref name="quantity"/> Flaks starting at Flak number
    /// <paramref name="firstFlakNumber"/> (FlakConstructionRules prices). Numbers above the 28-Flak maximum cannot be
    /// built and are counted in <paramref name="beyondMaximum"/>. An estimate only: each Flak's real price is fixed when
    /// it starts.
    /// </summary>
    public static FlakConstructionCost EstimateFlakCost(int firstFlakNumber, int quantity, out int buildable, out int beyondMaximum)
    {
        var total = new FlakConstructionCost();
        buildable = 0;
        beyondMaximum = 0;
        for (int k = 0; k < quantity; k++)
        {
            int number = Math.Max(FlakConstructionRules.FirstCostedFlak, firstFlakNumber + k);
            if (number > FlakConstructionRules.MaxFlaks || !FlakConstructionRules.TryGetCost(number, out FlakConstructionCost cost))
            {
                beyondMaximum++;
                continue;
            }

            buildable++;
            total.concrete += cost.concrete;
            total.iron += cost.iron;
            total.aluminium += cost.aluminium;
            total.durationSeconds += cost.durationSeconds;
        }

        return total;
    }
}

/// <summary>What a queue order produces. Values are serialized; append only.</summary>
public enum ProductionType
{
    Flak = 0,
    /// <summary>A troop (ProductionOrder.unit): pays its price when it starts; queue fee for quantity orders; shares the 300-item capacity.</summary>
    Troop = 1,
}

/// <summary>Outcome of a ProductionQueueManager operation.</summary>
public enum ProductionQueueResult
{
    Accepted = 0,
    Updated,
    Removed,
    Paused,
    Resumed,
    InvalidBase,
    /// <summary>The base is not a modular foundation with a Flak defence system.</summary>
    NotInitialised,
    NotOwned,
    InvalidQuantity,
    /// <summary>The shared 300-item limit (Flaks + troops) would be exceeded.</summary>
    QueueLimitReached,
    InsufficientGold,
    NoResourceSystem,
    OrderNotFound,
    /// <summary>The production type is not available in this phase (troops).</summary>
    TypeUnavailable,
    /// <summary>The caller's expected queue state is stale (rapid / duplicate click): nothing changed.</summary>
    QueueChanged,
    SpendFailed,
    /// <summary>The order's only remaining unit is the one under construction; it cannot be removed.</summary>
    NothingToRemove,
    /// <summary>A troop order was refused by the unit rules (see ProductionQueueOperation.troopStatus).</summary>
    TroopRefused,
    /// <summary>Cancel: nothing is in production (or the shown item is no longer the one in production).</summary>
    NothingInProduction,
    /// <summary>The unit never uses the shared queue (APC / Conquest Truck: direct production).</summary>
    ExcludedFromQueue,
}

/// <summary>Display state of a base's Box 10 queue.</summary>
public enum ProductionQueueState
{
    Empty = 0,
    Running,
    WaitingForExistingConstruction,
    ManuallyPaused,
    AutomaticallyPaused,
    NotYourBase,
}

/// <summary>Why the next unit cannot start (automatic pause).</summary>
public enum ProductionPauseReason
{
    None = 0,
    InsufficientResources,
    StorageInsufficient,
    MaximumFlakCapacity,
    BaseDestroyed,
    NotOwned,
    UpgradeInProgress,
    TypeUnavailable,
    /// <summary>Any other existing requirement (model missing, no resource system, rebuild rule, ...).</summary>
    RequirementUnavailable,
    /// <summary>A troop waits for group capacity (Group Limit): it stays pending, paid once, and later items proceed.</summary>
    GroupCapacity,
}

/// <summary>
/// One fee-paid quantity addition of an order. Units leave a tranche either by being started (consumed: their fee is
/// spent) or by being removed unstarted (refund-eligible). Refund accounting is cumulative and integer:
///   refundableMax  = fee - ceil(fee * consumed / quantity)          (consumed units always keep their share)
///   target refund  = floor(fee * removed / quantity), capped at refundableMax, while unstarted units remain;
///                  = refundableMax once the tranche has no unstarted units left (the exact remainder).
/// Each removal pays only (target - already refunded), so repeated small edits can never refund more than the
/// cumulative floor, and the total never exceeds the fee paid.
/// </summary>
[Serializable]
public sealed class FeeTranche
{
    public int quantity;
    public long fee;
    public int consumed;
    public int removed;
    public long refunded;

    public FeeTranche(int quantity, long fee)
    {
        this.quantity = quantity;
        this.fee = fee;
    }

    /// <summary>Units of this tranche not yet started or removed.</summary>
    public int Unstarted => quantity - consumed - removed;

    public long RefundableMax => quantity <= 0 ? 0 : fee - ProductionQueueRules.CeilDiv(fee * consumed, quantity);

    /// <summary>Removes up to <paramref name="units"/> unstarted units; returns how many were removed and the Gold now owed.</summary>
    public int Remove(int units, out long refundDelta)
    {
        refundDelta = 0;
        int take = Math.Min(Math.Max(0, units), Unstarted);
        if (take == 0) return 0;
        removed += take;
        long target = Unstarted == 0
            ? RefundableMax
            : Math.Min(ProductionQueueRules.FloorDiv(fee * removed, quantity), RefundableMax);
        refundDelta = Math.Max(0, target - refunded);
        refunded += refundDelta;
        return take;
    }

    /// <summary>Marks one unstarted unit as started (its fee share is consumed). False when none is left.</summary>
    public bool Consume()
    {
        if (Unstarted <= 0) return false;
        consumed++;
        return true;
    }
}

/// <summary>One order of a base's universal production queue (a Flak or a troop type, with a quantity).</summary>
[Serializable]
public sealed class ProductionOrder
{
    public int id;
    public ProductionType type;
    /// <summary>The troop type of a Troop order (null for Flaks).</summary>
    public UnitDefinition unit;
    public bool IsTroop => type == ProductionType.Troop;
    /// <summary>Total quantity ever accepted for this order (all tranches).</summary>
    public int requested;
    /// <summary>Units not started yet (the active unit is not included).</summary>
    public int remaining;
    /// <summary>Units handed to the construction system.</summary>
    public int started;
    /// <summary>Units whose construction completed.</summary>
    public int completed;
    /// <summary>Units whose construction failed after starting (the construction system refunded their materials).</summary>
    public int failed;
    /// <summary>Units cancelled while in production (90% of what they paid was refunded).</summary>
    public int cancelled;
    public List<FeeTranche> tranches = new List<FeeTranche>();

    public long FeePaid { get { long s = 0; foreach (FeeTranche t in tranches) s += t.fee; return s; } }
    public long FeeRefunded { get { long s = 0; foreach (FeeTranche t in tranches) s += t.refunded; return s; } }
}

/// <summary>Result of one queue operation, including the Gold moved.</summary>
public struct ProductionQueueOperation
{
    public ProductionQueueResult result;
    public int orderId;
    /// <summary>Queue fee charged by this operation.</summary>
    public long feeCharged;
    /// <summary>Queue-fee refund owed by this operation (proportional accounting).</summary>
    public long refundOwed;
    /// <summary>Of the owed refund, what the ledger actually credited (Gold capacity may limit it).</summary>
    public long refundCredited;
    /// <summary>Owed but not credited because the Gold storage was full.</summary>
    public long RefundUncredited => refundOwed - refundCredited;
    /// <summary>Troop orders: the unit rules' verdict (Started when accepted).</summary>
    public UnitProductionResult troopStatus;
    /// <summary>Cancel: what was refunded per resource (90% of what the cancelled item actually paid).</summary>
    public List<KeyValuePair<ResourceType, long>> refunded;
    /// <summary>Cancel: label of the cancelled item ("Flak #5", "Panzerkampfwagen 35(t) #3").</summary>
    public string itemLabel;
    public bool Succeeded => result == ProductionQueueResult.Accepted || result == ProductionQueueResult.Updated ||
                             result == ProductionQueueResult.Removed || result == ProductionQueueResult.Paused ||
                             result == ProductionQueueResult.Resumed;
}

/// <summary>Read-only check of the next unit an adapter would start.</summary>
public struct ProductionStartCheck
{
    public bool canStart;
    public ProductionPauseReason reason;
    /// <summary>Precise, player-facing reason (e.g. "INSUFFICIENT RESOURCES: 12,000 Concrete short").</summary>
    public string reasonText;
    /// <summary>The unit number the next start would produce (Flak number), 0 when unknown.</summary>
    public int unitNumber;
    /// <summary>True when only editing / removing the order can clear the block (e.g. the 28-Flak maximum).</summary>
    public bool permanent;
}

/// <summary>
/// Connects the queue to one existing production system. Box 10 never produces anything itself: an adapter starts
/// ONE unit through the existing system and reports when it has finished.
/// </summary>
public interface IProductionAdapter
{
    ProductionType Type { get; }
    /// <summary>False while the production system does not exist (troops in phase 1).</summary>
    bool IsAvailable { get; }
    string UnavailableText { get; }
    /// <summary>True while the underlying system is busy with work that Box 10 did not start (Box 2 orders).</summary>
    bool IsBusyWithOtherWork(BaseController controller, string activeToken);
    /// <summary>Read-only: can the next unit of <paramref name="order"/> start now?</summary>
    ProductionStartCheck CheckNext(BaseController controller, ProductionOrder order);
    /// <summary>Starts exactly one unit of <paramref name="order"/>; returns its tracking token (or false with the blocking check).</summary>
    bool TryStartNext(BaseController controller, ProductionOrder order, int expectedUnitNumber, out string token, out ProductionStartCheck failure);
    /// <summary>True while the unit identified by <paramref name="token"/> is still in production.</summary>
    bool IsInProduction(BaseController controller, string token);
    /// <summary>After it left production: true when it was produced, false when the existing system reported a failure.</summary>
    bool WasProduced(BaseController controller, string token);
}
