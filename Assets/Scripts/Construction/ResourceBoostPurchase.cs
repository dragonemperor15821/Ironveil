using System;
using Ironveil.Economy;

/// <summary>Outcome of ResourceBoostPurchase.Evaluate / TryPurchase (Row 2 Box 8).</summary>
public enum ResourceBoostResult
{
    /// <summary>Evaluate: the boost can be bought now.</summary>
    Available = 0,
    /// <summary>TryPurchase: the price was paid and the boost started or was extended.</summary>
    Boosted,
    InvalidBase,
    /// <summary>The base is not the player's (neutral or enemy).</summary>
    NotOwned,
    /// <summary>The base has fallen (no Flak left), same rule as the other menu options.</summary>
    BaseDestroyed,
    NoResourceSystem,
    /// <summary>Only Concrete, Iron, Aluminium and Fuel can be boosted.</summary>
    NotBoostable,
    InvalidHours,
    /// <summary>The boost already has 15 hours (or less than one whole hour short of it) remaining.</summary>
    MaximumDurationReached,
    /// <summary>The requested hours would take the remaining time above 15 hours.</summary>
    ExceedsMaximumDuration,
    /// <summary>The resource is already at its boosted storage capacity.</summary>
    AtBoostedCapacity,
    InsufficientGold,
    /// <summary>The Gold could not be taken (nothing changed).</summary>
    SpendFailed,
    /// <summary>The boost could not be applied after payment; the Gold was refunded.</summary>
    ApplyFailed,
}

/// <summary>What one Box 8 purchase would do right now (read-only).</summary>
public struct ResourceBoostQuote
{
    public ResourceBoostResult status;
    public ResourceType resource;
    public int hours;
    /// <summary>Whole hours that can still be bought (15-hour maximum minus the remaining time).</summary>
    public int purchasableHours;
    public bool active;
    public TimeSpan remaining;
    /// <summary>Price from the base's own Resource Optimiser (ProductionAccelerationPricing).</summary>
    public AccelerationQuote price;
    public long goldBalance;
    public long balance;
    /// <summary>The normal storage limit (storage system) and the limit while boosted.</summary>
    public long normalCapacity, boostedCapacity;

    public bool CanBuy => status == ResourceBoostResult.Available;
    public long GoldCost => price.valid ? price.goldCost : 0;
}

/// <summary>
/// Row 2 Box 8 - Resource Boosting: buys whole hours of 2x production for ONE resource (Concrete, Iron, Aluminium,
/// Fuel). The boost is player-wide (the player has one shared resource ledger); the PRICE comes from the Resource
/// Optimiser of the base where it is bought (ProductionAccelerationPricing.Quote(base, ...)). All rules are in
/// ResourceBoostRules; the runtime state, the 2x production and the boosted storage limit are ResourceManager's.
///
/// Transaction: validate (base, ownership, fallen base, resource, hours within the 15-hour maximum, boosted capacity,
/// Gold) -> spend the Gold once -> apply the boost; if applying fails the Gold is refunded, so Gold is never taken
/// without a boost. A repeated click re-evaluates from the new remaining time, so it can never exceed 15 hours.
/// </summary>
public static class ResourceBoostPurchase
{
    public static ResourceBoostQuote Evaluate(BaseController controller, ResourceType resource, int hours) =>
        Evaluate(controller, resource, hours, ResourceManager.Instance);

    public static ResourceBoostQuote Evaluate(BaseController controller, ResourceType resource, int hours, ResourceManager resources)
    {
        var q = new ResourceBoostQuote
        {
            resource = resource,
            hours = hours,
            boostedCapacity = ResourceBoostRules.BoostedCapacity(resource),
        };

        bool ready = resources != null && resources.IsInitialized && resources.Boosts != null;
        if (ready)
        {
            resources.TryGetBalance(ResourceType.Gold, out q.goldBalance);
            resources.TryGetBalance(resource, out q.balance);
            resources.TryGetNormalCapacity(resource, out q.normalCapacity);
            q.active = resources.Boosts.IsActive(resource);
            q.remaining = resources.Boosts.Remaining(resource);
            q.purchasableHours = resources.Boosts.PurchasableHours(resource);
        }

        q.price = ProductionAccelerationPricing.Quote(controller, resource, Math.Max(1, hours));

        if (controller == null) { q.status = ResourceBoostResult.InvalidBase; return q; }
        if (!controller.IsPlayerOwned) { q.status = ResourceBoostResult.NotOwned; return q; }
        BaseFlakDefence defence = BaseConstruction.GetDefence(controller);
        if (defence != null && defence.ConstructedCount <= 0) { q.status = ResourceBoostResult.BaseDestroyed; return q; }
        if (!ResourceBoostRules.IsBoostable(resource)) { q.status = ResourceBoostResult.NotBoostable; return q; }
        if (!ready || !resources.IsConfigured(ResourceType.Gold)) { q.status = ResourceBoostResult.NoResourceSystem; return q; }

        switch (resources.EvaluateBoost(resource, Math.Max(1, hours)))
        {
            case ResourceBoostStatus.NotBoostable: q.status = ResourceBoostResult.NotBoostable; return q;
            case ResourceBoostStatus.NotConfigured: q.status = ResourceBoostResult.NoResourceSystem; return q;
            case ResourceBoostStatus.ExceedsMaximumDuration:
                q.status = q.purchasableHours <= 0 ? ResourceBoostResult.MaximumDurationReached : ResourceBoostResult.ExceedsMaximumDuration;
                return q;
            case ResourceBoostStatus.AtBoostedCapacity: q.status = ResourceBoostResult.AtBoostedCapacity; return q;
        }

        if (hours < 1) { q.status = ResourceBoostResult.InvalidHours; return q; }
        q.status = resources.CanSpend(ResourceType.Gold, q.price.goldCost) ? ResourceBoostResult.Available : ResourceBoostResult.InsufficientGold;
        return q;
    }

    public static ResourceBoostResult TryPurchase(BaseController controller, ResourceType resource, int hours) =>
        TryPurchase(controller, resource, hours, ResourceManager.Instance);

    public static ResourceBoostResult TryPurchase(BaseController controller, ResourceType resource, int hours, ResourceManager resources)
    {
        ResourceBoostQuote q = Evaluate(controller, resource, hours, resources);
        if (q.status != ResourceBoostResult.Available) return q.status;

        long cost = q.price.goldCost;
        if (!resources.TrySpend(ResourceType.Gold, cost, out _)) return ResourceBoostResult.SpendFailed;

        ResourceBoostStatus applied;
        try
        {
            applied = resources.TryApplyBoost(resource, hours);
        }
        catch (Exception e)
        {
            UnityEngine.Debug.LogException(e);
            applied = ResourceBoostStatus.NotConfigured;
        }

        if (applied == ResourceBoostStatus.Ok) return ResourceBoostResult.Boosted;
        RefundGold(resources, cost);
        return ResourceBoostResult.ApplyFailed;
    }

    /// <summary>Gives Gold back after a failed step (it was just spent, so it always fits under the Gold capacity).</summary>
    internal static void RefundGold(ResourceManager resources, long gold)
    {
        if (gold <= 0 || resources == null || resources.Ledger == null) return;
        if (!resources.Ledger.TryAdd(ResourceType.Gold, gold, out ResourceTransactionResult result))
            UnityEngine.Debug.LogError($"Refund of {gold} Gold FAILED ({result}).");
    }
}
