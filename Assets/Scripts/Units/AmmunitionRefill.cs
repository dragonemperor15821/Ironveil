using System.Collections.Generic;
using Ironveil.Economy;
using UnityEngine;

/// <summary>Outcome of an ammunition refill purchase (<see cref="AmmunitionRefill"/>).</summary>
public enum AmmunitionRefillResult
{
    Available = 0,
    Refilled,
    /// <summary>No base: open the menu on a base.</summary>
    InvalidBase,
    /// <summary>Only a base owned by the player is a refill location (enemy and neutral bases never are).</summary>
    NotOwned,
    NoVehicle,
    /// <summary>Only the Ammunition Support Tank and the Karl Ammunition Tank are refilled.</summary>
    NotAnAmmunitionVehicle,
    VehicleNotOwned,
    /// <summary>Destroyed, or still deploying.</summary>
    VehicleNotReady,
    /// <summary>The vehicle is not parked at this base.</summary>
    NotAtBase,
    /// <summary>The vehicle is already at its capacity.</summary>
    AlreadyFull,
    /// <summary>Fewer than one ammunition unit chosen.</summary>
    InvalidQuantity,
    /// <summary>More than the vehicle's remaining capacity chosen.</summary>
    ExceedsCapacity,
    NoResourceSystem,
    /// <summary>A cost is above the storage limit and not already held (the existing production rule).</summary>
    StorageInsufficient,
    InsufficientResources,
    /// <summary>A spend was refused; everything already spent was given back.</summary>
    SpendFailed,
}

/// <summary>The price and state of one refill purchase. Pure data.</summary>
public struct AmmunitionRefillQuote
{
    public AmmunitionRefillResult status;
    public GroundUnit vehicle;
    public int quantity, current, capacity;
    public string unitLabel;
    /// <summary>Total price of <see cref="quantity"/> ammunition units (Iron, Aluminium, Fuel).</summary>
    public List<KeyValuePair<ResourceType, long>> costs;
    public List<KeyValuePair<ResourceType, long>> missing;
    public List<KeyValuePair<ResourceType, long>> exceedsStorage;

    public int Room => Mathf.Max(0, capacity - current);
    public bool CanBuy => status == AmmunitionRefillResult.Available;

    public long CostOf(ResourceType resource)
    {
        if (costs == null) return 0;
        foreach (KeyValuePair<ResourceType, long> c in costs) if (c.Key == resource) return c.Value;
        return 0;
    }
}

/// <summary>Prices of the Row 8 "Refill Ammunition" option (user specification 2026-12-08).</summary>
public static class AmmunitionRefillRules
{
    public const long IronPerUnit = 8500;
    public const long AluminiumPerUnit = 6000;
    public const long FuelPerUnit = 9000;

    /// <summary>Every ammunition unit costs all three (Iron, Aluminium, Fuel), in this order.</summary>
    public static readonly KeyValuePair<ResourceType, long>[] CostPerUnit =
    {
        new KeyValuePair<ResourceType, long>(ResourceType.Iron, IronPerUnit),
        new KeyValuePair<ResourceType, long>(ResourceType.Aluminium, AluminiumPerUnit),
        new KeyValuePair<ResourceType, long>(ResourceType.Fuel, FuelPerUnit),
    };

    /// <summary>Price of <paramref name="quantity"/> units in one resource (0 for a resource that is not charged).</summary>
    public static long Cost(ResourceType resource, int quantity)
    {
        if (quantity <= 0) return 0;
        foreach (KeyValuePair<ResourceType, long> c in CostPerUnit) if (c.Key == resource) return c.Value * quantity;
        return 0;
    }
}

/// <summary>
/// Row 8 "Refill Ammunition" (revision 2026-12-08): buys ammunition for an ammunition vehicle (Ammunition Support Tank,
/// Karl Ammunition Tank) parked at ANY player-owned base (<see cref="SupportVehicleRules.IsRefillLocation"/>; enemy and
/// neutral bases never). Each ammunition unit costs 8,500 Iron, 6,000 Aluminium and 9,000 Fuel; any quantity from 1 to the
/// vehicle's remaining capacity (partial refills), never above the capacity. Payment uses the existing ResourceManager
/// exactly like troop production: storage check, every cost spent through TrySpend, and if any spend fails what was
/// already spent is credited back, so nothing is charged and nothing is added. This is the ONLY source of new ammunition
/// for the ammunition vehicles. Session state only (UnitAmmunition).
/// The automatic base resupply of troops (SupportVehicleSystem.Resupply) pays the same price through the same payment
/// (<see cref="AffordableRounds"/>, <see cref="TryPay"/>).
/// </summary>
public static class AmmunitionRefill
{
    private static readonly List<GroundUnit> buffer = new List<GroundUnit>(32);

    /// <summary>The player's ammunition vehicles parked at <paramref name="b"/> and ready (full ones included), nearest the base first.</summary>
    public static void VehiclesAt(BaseController b, List<GroundUnit> results)
    {
        results.Clear();
        if (b == null || !SupportVehicleRules.TryGetFootprint(b, out Vector2 c, out float r)) return;
        IReadOnlyList<GroundUnit> all = UnitRegistry.All;
        for (int i = 0; i < all.Count; i++)
        {
            GroundUnit u = all[i];
            if (u == null || !u.IsAlive || u.State != UnitState.Ready || u.Definition == null || !u.Definition.IsAmmunitionCarrier) continue;
            if (u.OwnerId != BaseController.PlayerOwnerId || !SupportVehicleRules.IsAtBase(u, b)) continue;
            results.Add(u);
        }

        Vector3 centre = new Vector3(c.x, 0f, c.y);
        results.Sort((x, y) => (x.transform.position - centre).sqrMagnitude.CompareTo((y.transform.position - centre).sqrMagnitude));
    }

    public static AmmunitionRefillQuote Evaluate(BaseController b, GroundUnit vehicle, int quantity) =>
        Evaluate(b, vehicle, quantity, ResourceManager.Instance);

    public static AmmunitionRefillQuote Evaluate(BaseController b, GroundUnit vehicle, int quantity, ResourceManager resources)
    {
        var q = new AmmunitionRefillQuote
        {
            vehicle = vehicle,
            quantity = quantity,
            costs = new List<KeyValuePair<ResourceType, long>>(3),
            missing = new List<KeyValuePair<ResourceType, long>>(3),
            exceedsStorage = new List<KeyValuePair<ResourceType, long>>(3),
        };

        foreach (KeyValuePair<ResourceType, long> c in AmmunitionRefillRules.CostPerUnit)
            q.costs.Add(new KeyValuePair<ResourceType, long>(c.Key, AmmunitionRefillRules.Cost(c.Key, quantity)));

        if (b == null) { q.status = AmmunitionRefillResult.InvalidBase; return q; }
        if (!b.IsPlayerOwned) { q.status = AmmunitionRefillResult.NotOwned; return q; }
        if (vehicle == null) { q.status = AmmunitionRefillResult.NoVehicle; return q; }
        UnitDefinition d = vehicle.Definition;
        if (d == null || !d.IsAmmunitionCarrier) { q.status = AmmunitionRefillResult.NotAnAmmunitionVehicle; return q; }
        q.capacity = UnitAmmunition.Capacity(vehicle);
        q.current = UnitAmmunition.Get(vehicle);
        q.unitLabel = d.ammunitionUnit;
        if (vehicle.OwnerId != BaseController.PlayerOwnerId) { q.status = AmmunitionRefillResult.VehicleNotOwned; return q; }
        if (!vehicle.IsAlive || vehicle.State != UnitState.Ready) { q.status = AmmunitionRefillResult.VehicleNotReady; return q; }
        if (!SupportVehicleRules.IsRefillLocation(vehicle, b)) { q.status = AmmunitionRefillResult.NotAtBase; return q; }
        if (q.Room <= 0) { q.status = AmmunitionRefillResult.AlreadyFull; return q; }
        if (quantity <= 0) { q.status = AmmunitionRefillResult.InvalidQuantity; return q; }
        if (quantity > q.Room) { q.status = AmmunitionRefillResult.ExceedsCapacity; return q; }
        if (resources == null || !resources.IsInitialized) { q.status = AmmunitionRefillResult.NoResourceSystem; return q; }

        foreach (KeyValuePair<ResourceType, long> cost in q.costs)
        {
            if (!resources.IsConfigured(cost.Key)) { q.status = AmmunitionRefillResult.NoResourceSystem; return q; }
            if (resources.CanSpend(cost.Key, cost.Value)) continue; // already held: no capacity question
            resources.TryGetBalance(cost.Key, out long balance);
            q.missing.Add(new KeyValuePair<ResourceType, long>(cost.Key, cost.Value - balance));
            if (resources.TryGetCapacity(cost.Key, out long capacity) && cost.Value > capacity)
                q.exceedsStorage.Add(new KeyValuePair<ResourceType, long>(cost.Key, cost.Value - capacity));
        }

        q.status = q.exceedsStorage.Count > 0 ? AmmunitionRefillResult.StorageInsufficient
            : q.missing.Count > 0 ? AmmunitionRefillResult.InsufficientResources
            : AmmunitionRefillResult.Available;
        return q;
    }

    public static AmmunitionRefillResult TryPurchase(BaseController b, GroundUnit vehicle, int quantity) =>
        TryPurchase(b, vehicle, quantity, ResourceManager.Instance);

    /// <summary>Validates, charges every cost atomically and adds exactly <paramref name="quantity"/> ammunition units.</summary>
    public static AmmunitionRefillResult TryPurchase(BaseController b, GroundUnit vehicle, int quantity, ResourceManager resources)
    {
        AmmunitionRefillQuote q = Evaluate(b, vehicle, quantity, resources);
        if (q.status != AmmunitionRefillResult.Available) return q.status;

        if (!TryPay(resources, quantity)) return AmmunitionRefillResult.SpendFailed;
        int added = UnitAmmunition.Add(vehicle, quantity);
        Debug.Assert(added == quantity, "AmmunitionRefill: the validated quantity must fit");
        return AmmunitionRefillResult.Refilled;
    }

    /// <summary>How many rounds, at most <paramref name="wanted"/>, the current balances pay in full: the scarcest of the three resources decides.</summary>
    public static int AffordableRounds(ResourceManager resources, int wanted)
    {
        if (wanted <= 0 || resources == null || !resources.IsInitialized) return 0;
        long rounds = wanted;
        foreach (KeyValuePair<ResourceType, long> c in AmmunitionRefillRules.CostPerUnit)
            rounds = resources.TryGetBalance(c.Key, out long balance) ? System.Math.Min(rounds, balance / c.Value) : 0;
        return (int)System.Math.Max(0, rounds);
    }

    /// <summary>
    /// Pays for <paramref name="rounds"/> rounds: all three resources in full, or none (a refused spend gives back what was
    /// already taken). ONE payment per resource whatever the number of rounds: every spend starts an income cycle in the
    /// ledger, so paying round by round would multiply the player's income.
    /// </summary>
    public static bool TryPay(ResourceManager resources, int rounds)
    {
        if (rounds <= 0 || resources == null) return false;
        KeyValuePair<ResourceType, long>[] prices = AmmunitionRefillRules.CostPerUnit;
        foreach (KeyValuePair<ResourceType, long> c in prices)
            if (!resources.CanSpend(c.Key, c.Value * rounds)) return false;
        for (int i = 0; i < prices.Length; i++)
        {
            if (resources.TrySpend(prices[i].Key, prices[i].Value * rounds, out ResourceTransactionResult _)) continue;
            for (int k = 0; k < i; k++) ResourceRefunds.CreditAboveCapacity(resources, prices[k].Key, prices[k].Value * rounds);
            return false;
        }

        return true;
    }

    /// <summary>"85,000 Iron · 60,000 Aluminium · 90,000 Fuel". Pure.</summary>
    public static string CostText(int quantity)
    {
        var parts = new List<string>(3);
        foreach (KeyValuePair<ResourceType, long> c in AmmunitionRefillRules.CostPerUnit)
            parts.Add(ResourceHudFormat.Amount(c.Value * Mathf.Max(0, quantity)) + " " + c.Key);
        return string.Join(" · ", parts);
    }

    public static string StatusText(AmmunitionRefillQuote q)
    {
        string unit = string.IsNullOrEmpty(q.unitLabel) ? "ammunition" : q.unitLabel;
        switch (q.status)
        {
            case AmmunitionRefillResult.Available: return $"Available: +{q.quantity} {unit} for {CostText(q.quantity)}.";
            case AmmunitionRefillResult.Refilled: return "Refilled.";
            case AmmunitionRefillResult.InvalidBase: return "Open the menu on a base.";
            case AmmunitionRefillResult.NotOwned: return "Unavailable: ammunition is refilled only at a base you own.";
            case AmmunitionRefillResult.NoVehicle: return "No ammunition vehicle at this base: park an Ammunition Support Tank or a Karl Ammunition Tank next to it.";
            case AmmunitionRefillResult.NotAnAmmunitionVehicle: return "Only the Ammunition Support Tank and the Karl Ammunition Tank are refilled here.";
            case AmmunitionRefillResult.VehicleNotOwned: return "That vehicle is not yours.";
            case AmmunitionRefillResult.VehicleNotReady: return "The vehicle is not ready (destroyed or still deploying).";
            case AmmunitionRefillResult.NotAtBase: return "The vehicle must be parked at this base.";
            case AmmunitionRefillResult.AlreadyFull: return $"Already full: {q.current} / {q.capacity} {unit}.";
            case AmmunitionRefillResult.InvalidQuantity: return "Choose at least one ammunition unit.";
            case AmmunitionRefillResult.ExceedsCapacity: return $"Only {q.Room} more {unit} fit ({q.current} / {q.capacity}).";
            case AmmunitionRefillResult.NoResourceSystem: return "Unavailable: the resource system is not running.";
            case AmmunitionRefillResult.StorageInsufficient: return "Storage too small for this price: " + Join(q.exceedsStorage, "+") + " above your storage limit.";
            case AmmunitionRefillResult.InsufficientResources: return "Not enough resources: " + Join(q.missing, "") + " missing.";
            case AmmunitionRefillResult.SpendFailed: return "The resources could not be spent; nothing changed.";
            default: return q.status.ToString();
        }
    }

    private static string Join(List<KeyValuePair<ResourceType, long>> list, string sign)
    {
        if (list == null || list.Count == 0) return string.Empty;
        var parts = new List<string>(list.Count);
        foreach (KeyValuePair<ResourceType, long> kv in list) parts.Add($"{kv.Key} {sign}{ResourceHudFormat.Amount(kv.Value)}");
        return string.Join(", ", parts);
    }
}
