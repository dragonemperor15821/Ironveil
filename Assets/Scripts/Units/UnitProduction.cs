using System;
using System.Collections.Generic;
using Ironveil.Economy;
using UnityEngine;
using Object = UnityEngine.Object;

// The editor tests drive the troop line and the Flak executor directly (TryStartOnLine, TryStartFlakConstruction):
// those are internal so that no game script outside this assembly reaches them, and EntryPointAuditTests checks that
// no game script inside it does either (except the shared production queue's own adapters).
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Assembly-CSharp-Editor")]

/// <summary>Outcome of evaluating or starting a unit production.</summary>
public enum UnitProductionResult
{
    Available = 0,
    Started = 1,
    NoDefinition,
    PrefabMissing,
    InvalidBase,
    NotInitialised,
    BaseDestroyed,
    /// <summary>The base's type is not eligible for this unit (UnitEligibilityTable), or the base type is unknown.</summary>
    BaseTypeNotAllowed,
    NotOwned,
    NoResourceSystem,
    InsufficientResources,
    StorageInsufficient,
    SpendFailed,
    /// <summary>The click was made on a view that no longer matches the live state (stale menu).</summary>
    StaleRequest,
    /// <summary>
    /// The unit's specification is incomplete (UnitDefinition.MissingForProduction: costs, time, armour, firepower vs
    /// troops, ranges or speed unresolved): it is registered and shown, but never produced with placeholder values.
    /// </summary>
    SpecificationsUnresolved,
    /// <summary>The unit has no entry in the central UnitEligibilityTable: its production rules are not decided (fail closed).</summary>
    ProductionRulesUndecided,
    /// <summary>Row 3 click while this troop is in production: the cancel prompt was offered, nothing was queued.</summary>
    CancelOffered,
    /// <summary>The base's shared production queue (Flaks + troops, 300 items) has no room for the requested quantity.</summary>
    ProductionQueueFull,
    /// <summary>The unit never uses the shared production queue (APC / Conquest Truck): it is produced directly.</summary>
    NotInSharedQueue,
    /// <summary>The unit uses the shared production queue (ProductionQueueManager.AddTroopOrder), so it can never be
    /// started directly on the troop line: only APC / Conquest Truck production bypasses the queue.</summary>
    UseSharedQueue,
    /// <summary>A quantity order through the queue window: not enough Gold for its queue fee (1 Gold per 10, rounded up).</summary>
    InsufficientGold,
    /// <summary>Row 3 / Box 2 click while the item already has production on the base: the queue window was opened for it.</summary>
    QueueOptionsOffered,
    /// <summary>An aircraft is produced on the base's aircraft line only (BaseAircraftProduction), never as a troop.</summary>
    UseAircraftLine,
}

/// <summary>Read-only evaluation of one production at one base (what the menu shows, what a start checks).</summary>
public struct UnitProductionQuote
{
    public UnitProductionResult status;
    public UnitDefinition definition;
    /// <summary>The base's type (valid when <see cref="hasBaseType"/>).</summary>
    public TroopBaseType baseType;
    public bool hasBaseType;
    /// <summary>Shortfall per resource (cost - balance), for InsufficientResources.</summary>
    public List<KeyValuePair<ResourceType, long>> missing;
    /// <summary>Cost above capacity per resource, for StorageInsufficient.</summary>
    public List<KeyValuePair<ResourceType, long>> exceedsStorage;
    public int queuedCount;
    public int queuedOfThisUnit;
    public double currentRemainingSeconds;
    public double queueRemainingSeconds;
    /// <summary>What the base's production line is doing (paused for capacity, waiting for formation space...).</summary>
    public BaseUnitProduction.ProductionState productionState;
    /// <summary>The player's Group Limit is defined (false without a Home Base: nothing enters production).</summary>
    public bool groupLimitKnown;
    public int groupLimit;
    public int troopsPerGroup;
    /// <summary>Group Limit x troops per group.</summary>
    public int troopCapacity;
    /// <summary>Troops in groups + orders in production (each holds a capacity slot).</summary>
    public int troopsOccupied;
    /// <summary>Troops per group of THIS unit: its own confirmed group size, or the global default.</summary>
    public int unitGroupSize;
    /// <summary>True when this unit forms its own groups (a confirmed group size of its own, e.g. Breda 501 = 27).</summary>
    public bool unitHasOwnGroups;
    /// <summary>Groups in use (existing + needed by reservations), counted against the Group Limit.</summary>
    public int groupsInUse;
    /// <summary>How many more of this unit could enter production now (TroopGroups.AvailableFor).</summary>
    public int availableForUnit;

    public bool CanStart => status == UnitProductionResult.Available;
}

/// <summary>
/// Every authoritative unit-production operation, shared by all troop types (the menu only presents and forwards
/// clicks; direct calls go through the same checks, so a Heli base can never produce a ground vehicle).
///
/// Order of checks: definition, specification completeness (UnitDefinition.CanBeProduced: a unit registered with
/// unresolved costs or combat values is never produced with placeholders), prefab, base, production rules decided
/// (an entry in the UnitEligibilityTable; none = ProductionRulesUndecided, fail closed), base eligibility (the base's type vs the central UnitEligibilityTable),
/// ownership, resources. This class sets no queue-size limit of its own: troops reach production through the base's
/// SHARED production queue (ProductionQueueManager.AddTroopOrder), whose single 300-item capacity is shared with the
/// Flaks (2026-12-12); TryStart below is the direct path kept for units outside that queue (APC / Conquest Truck). Accepting an
/// order never consults troop capacity; capacity (TroopGroups: Group Limit x troops per group) only decides when the
/// head order may ENTER production (BaseUnitProduction.Tick), so a full army pauses the queue instead of refusing it. Resources use the existing ResourceManager exactly like Flak construction:
/// a price above storage capacity that the player does not already hold is StorageInsufficient; otherwise any
/// shortfall is InsufficientResources. A start spends every cost through ResourceManager.TrySpend and, if any spend
/// fails, refunds what was spent: nothing is charged or queued when production is refused.
/// </summary>
public static class UnitProductionRules
{
    public static BaseUnitProduction GetQueue(BaseController controller) =>
        controller != null ? controller.GetComponent<BaseUnitProduction>() : null;

    /// <summary>True when the base's type may produce the unit (ownership and resources not considered).</summary>
    public static bool IsBaseTypeAllowed(BaseController controller, UnitDefinition definition) =>
        UnitEligibility.IsEligible(controller, definition);

    public static UnitProductionQuote Evaluate(BaseController controller, UnitDefinition definition) =>
        Evaluate(controller, definition, ResourceManager.Instance);

    public static UnitProductionQuote Evaluate(BaseController controller, UnitDefinition definition, ResourceManager resources)
    {
        var q = new UnitProductionQuote
        {
            definition = definition,
            missing = new List<KeyValuePair<ResourceType, long>>(),
            exceedsStorage = new List<KeyValuePair<ResourceType, long>>(),
        };

        BaseUnitProduction queue = GetQueue(controller);
        if (queue != null)
        {
            q.queuedCount = queue.Count;
            q.queuedOfThisUnit = queue.CountOf(definition);
            q.currentRemainingSeconds = queue.CurrentRemainingSeconds;
            q.queueRemainingSeconds = queue.QueueRemainingSeconds;
            q.productionState = queue.State;
        }

        // Universal queue (2026-12-03): troops waiting there count as queued at this base.
        BaseProductionQueue universal = ProductionQueueManager.GetQueue(controller);
        if (universal != null)
        {
            q.queuedCount += universal.PendingTroops();
            if (definition != null) q.queuedOfThisUnit += universal.PendingTroops(definition);
            q.queueRemainingSeconds += universal.PendingTroopSeconds();
        }

        int? limit = TroopGroups.GroupLimit;
        q.groupLimitKnown = limit.HasValue;
        q.groupLimit = limit ?? 0;
        q.troopsPerGroup = TroopGroups.TroopsPerGroup;
        q.troopCapacity = TroopGroups.Capacity;
        q.troopsOccupied = TroopGroups.Occupied;
        q.groupsInUse = TroopGroups.GroupsInUse;

        if (definition == null) { q.status = UnitProductionResult.NoDefinition; return q; }
        q.unitGroupSize = TroopGroups.GroupSizeOf(definition);
        q.unitHasOwnGroups = TroopGroups.HasOwnGroups(definition);
        q.availableForUnit = TroopGroups.AvailableFor(definition, controller);
        // Registered units with an incomplete specification are refused before anything else: never a placeholder price.
        if (!definition.CanBeProduced) { q.status = UnitProductionResult.SpecificationsUnresolved; return q; }
        if (definition.prefab == null || definition.prefab.GetComponent<GroundUnit>() == null) { q.status = UnitProductionResult.PrefabMissing; return q; }
        if (controller == null) { q.status = UnitProductionResult.InvalidBase; return q; }
        q.hasBaseType = TroopBaseTypes.TryGet(controller, out q.baseType);
        // Eligibility first (before ownership, resources and the queue): an ineligible base never charges or queues.
        UnitEligibilityTable table = UnitEligibilityTable.Current;
        if (table == null || table.Find(definition) == null) { q.status = UnitProductionResult.ProductionRulesUndecided; return q; }
        if (!q.hasBaseType || !UnitEligibility.IsEligible(definition, q.baseType)) { q.status = UnitProductionResult.BaseTypeNotAllowed; return q; }
        BaseFlakDefence defence = BaseConstruction.GetDefence(controller);
        if (defence == null) { q.status = UnitProductionResult.NotInitialised; return q; }
        if (defence.InitialStateApplied && defence.ConstructedCount == 0) { q.status = UnitProductionResult.BaseDestroyed; return q; }
        if (!controller.IsPlayerOwned) { q.status = UnitProductionResult.NotOwned; return q; }
        if (resources == null || !resources.IsInitialized) { q.status = UnitProductionResult.NoResourceSystem; return q; }

        foreach (UnitCost cost in definition.costs)
        {
            if (!resources.IsConfigured(cost.resource)) { q.status = UnitProductionResult.NoResourceSystem; return q; }
            if (resources.CanSpend(cost.resource, cost.amount)) continue; // already held: no capacity question
            resources.TryGetBalance(cost.resource, out long balance);
            q.missing.Add(new KeyValuePair<ResourceType, long>(cost.resource, cost.amount - balance));
            if (resources.TryGetCapacity(cost.resource, out long capacity) && cost.amount > capacity)
                q.exceedsStorage.Add(new KeyValuePair<ResourceType, long>(cost.resource, cost.amount - capacity));
        }

        q.status = q.exceedsStorage.Count > 0 ? UnitProductionResult.StorageInsufficient
            : q.missing.Count > 0 ? UnitProductionResult.InsufficientResources
            : UnitProductionResult.Available;
        return q;
    }

    public static UnitProductionResult TryStart(BaseController controller, UnitDefinition definition, int expectedQueued = -1) =>
        TryStart(controller, definition, ResourceManager.Instance, expectedQueued);

    /// <summary>
    /// Starts ONE production DIRECTLY on the base's troop line - only for units that never use the shared production
    /// queue (APC / Conquest Truck, ProductionQueueRules.UsesSharedQueue false). Every other troop is refused with
    /// UseSharedQueue before anything is checked or charged: it must go through ProductionQueueManager.AddTroopOrder so
    /// it counts against the 300 items shared with the Flaks. <paramref name="expectedQueued"/> (when &gt;= 0) is the
    /// line length the caller showed; a different live value means a stale view and nothing happens.
    /// </summary>
    public static UnitProductionResult TryStart(BaseController controller, UnitDefinition definition, ResourceManager resources, int expectedQueued = -1)
    {
        if (definition != null && ProductionQueueRules.UsesSharedQueue(definition)) return UnitProductionResult.UseSharedQueue;
        return TryStartOnLine(controller, definition, resources, expectedQueued);
    }

    /// <summary>Editor tests only: TryStart without the shared-queue refusal (drives the troop line directly).</summary>
    internal static UnitProductionResult TryStartOnLine(BaseController controller, UnitDefinition definition, int expectedQueued = -1) =>
        TryStartOnLine(controller, definition, ResourceManager.Instance, expectedQueued);

    /// <summary>
    /// The direct start itself: checks everything, spends every cost atomically, appends the order to the base's troop
    /// line. Reached in game code only through TryStart (excluded units).
    /// </summary>
    internal static UnitProductionResult TryStartOnLine(BaseController controller, UnitDefinition definition, ResourceManager resources, int expectedQueued = -1)
    {
        if (definition != null && definition.IsAirborne) return UnitProductionResult.UseAircraftLine;
        UnitProductionQuote q = Evaluate(controller, definition, resources);
        if (q.status != UnitProductionResult.Available) return q.status;
        if (expectedQueued >= 0 && expectedQueued != q.queuedCount) return UnitProductionResult.StaleRequest;
        if (!TryPay(controller, definition, resources, out List<UnitCost> spent)) return UnitProductionResult.SpendFailed;

        BaseUnitProduction queue = GetQueue(controller);
        if (queue == null) queue = controller.gameObject.AddComponent<BaseUnitProduction>();
        queue.Enqueue(definition, spent);
        return UnitProductionResult.Started;
    }

    /// <summary>Spends every cost of <paramref name="definition"/>, or nothing (what was spent is given back). False when it failed.</summary>
    internal static bool TryPay(BaseController controller, UnitDefinition definition, ResourceManager resources, out List<UnitCost> spent)
    {
        spent = new List<UnitCost>(definition.costs.Count);
        foreach (UnitCost cost in definition.costs)
        {
            if (!resources.TrySpend(cost.resource, cost.amount, out ResourceTransactionResult _))
            {
                foreach (UnitCost back in spent) RefundAmount(resources, back.resource, back.amount, controller);
                return false;
            }

            spent.Add(cost);
        }

        return true;
    }

    /// <summary>Gives a production's resources back (each clamped to the free capacity, like Flak refunds).</summary>
    public static void Refund(ResourceManager resources, IReadOnlyList<UnitCost> paid, Object context)
    {
        if (resources == null || paid == null) return;
        for (int i = 0; i < paid.Count; i++) RefundAmount(resources, paid[i].resource, paid[i].amount, context);
    }

    private static void RefundAmount(ResourceManager resources, ResourceType resource, long amount, Object context)
    {
        if (resources == null || resources.Ledger == null || amount <= 0) return;
        if (!resources.TryGetCapacity(resource, out _))
        {
            // No storage capacity configured (Military / MP, Economy): there is no limit to clamp to, and the ledger's
            // TryAdd refuses such a resource (CapacityNotConfigured), so the exact amount paid is restored directly.
            // Military / Economy: released from "used" (ResourceRefunds), never more than once.
            if (!ResourceRefunds.CreditAboveCapacity(resources, resource, amount))
                Debug.LogWarning($"Unit production refund of {amount} {resource} failed.", context);
            return;
        }

        long room = amount;
        if (resources.TryGetCapacity(resource, out long capacity) && resources.TryGetBalance(resource, out long balance))
            room = Math.Min(amount, Math.Max(0, capacity - balance));
        if (room > 0 && !resources.Ledger.TryAdd(resource, room, out ResourceTransactionResult result))
            Debug.LogWarning($"Unit production refund of {room} {resource} failed: {result}", context);
        if (room < amount)
            Debug.LogWarning($"Unit production refund: {amount - room} {resource} exceeded the capacity and was not returned.", context);
    }
}
