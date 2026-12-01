using Ironveil.Economy;

/// <summary>
/// Row 2 Box 3 - the Resource Optimiser's effect: it makes production ACCELERATION (Row 2 Box 8, Resource Boosting)
/// cheaper in GOLD on the base that contains it. It never changes production speed, output or resource generation.
/// This is the single source of the boost prices; ResourceBoostPurchase (Box 8) quotes and charges through it.
///
/// Approved values:
///   Normal boost price (no discount), Gold per hour of boost:
///     Concrete 1    Iron 2    Aluminium 3    Fuel 4
///   (Row 2 Box 8 spec, 2026-12-01; supersedes the earlier flat 2 Gold per hour.)
/// Which boost each Resource Optimiser level makes cheaper (cumulative: a higher level keeps the lower levels' discounts;
/// Concrete is never discounted):
///   L1 Iron     L2 Aluminium     L3 Fuel
/// Discounted rates: Aluminium 1 Gold per hour (approved). The Iron (L1) and Fuel (L3) discounted rates are NOT
/// established, so they are not invented: those boosts are quoted at the normal price with
/// <see cref="AccelerationQuote.discountRatePending"/> set until their rates are approved. They are configured in ONE
/// place (<see cref="IronDiscountedGoldPerHour"/>, <see cref="FuelDiscountedGoldPerHour"/>; null = pending).
///
/// Base-specific: the level is read from the Resource Optimiser standing on the base where the boost is bought
/// (BuildingUpgrades.FindModel); other bases keep the normal price. The discount is applied exactly once - the cost is
/// rate x hours with ONE rate, never a reduction stacked on another reduction.
/// </summary>
public static class ProductionAccelerationPricing
{
    /// <summary>Normal (undiscounted) boost price of a resource in Gold per hour; 0 for a resource that cannot be boosted.</summary>
    public static long NormalGoldPerHour(ResourceType resource)
    {
        switch (resource)
        {
            case ResourceType.Concrete: return 1;
            case ResourceType.Iron: return 2;
            case ResourceType.Aluminium: return 3;
            case ResourceType.Fuel: return 4;
            default: return 0;
        }
    }

    /// <summary>Resource Optimiser L2+ Aluminium price (approved: 1 Gold per hour).</summary>
    public const long OptimisedGoldPerHourL2 = 1;

    /// <summary>Resource Optimiser L1+ Iron price: NOT approved yet (null = pending, quoted at the normal price).</summary>
    public static readonly long? IronDiscountedGoldPerHour = null;

    /// <summary>Resource Optimiser L3 Fuel price: NOT approved yet (null = pending, quoted at the normal price).</summary>
    public static readonly long? FuelDiscountedGoldPerHour = null;

    /// <summary>The Resource Optimiser level that unlocks the cheaper boost of <paramref name="resource"/>, or 0 for none.</summary>
    public static int UnlockLevel(ResourceType resource)
    {
        switch (resource)
        {
            case ResourceType.Iron: return 1;
            case ResourceType.Aluminium: return 2;
            case ResourceType.Fuel: return 3;
            default: return 0;
        }
    }

    /// <summary>True when a Resource Optimiser at <paramref name="optimiserLevel"/> unlocks the cheaper boost of <paramref name="resource"/>.</summary>
    public static bool IsDiscountUnlocked(int optimiserLevel, ResourceType resource)
    {
        int unlock = UnlockLevel(resource);
        return unlock > 0 && optimiserLevel >= unlock;
    }

    /// <summary>
    /// The approved discounted Gold-per-hour rate of a resource's boost, or null while it is not established
    /// (only the L2 Aluminium rate is approved; Iron / Fuel are configured above).
    /// </summary>
    public static long? DiscountedGoldPerHour(ResourceType resource)
    {
        switch (resource)
        {
            case ResourceType.Aluminium: return OptimisedGoldPerHourL2;
            case ResourceType.Iron: return IronDiscountedGoldPerHour;
            case ResourceType.Fuel: return FuelDiscountedGoldPerHour;
            default: return null;
        }
    }

    /// <summary>Gold price of boosting <paramref name="resource"/> for <paramref name="hours"/> on the base, from that base's own Resource Optimiser.</summary>
    public static AccelerationQuote Quote(BaseController controller, ResourceType resource, int hours)
    {
        BuildingInstance optimiser = controller != null ? BuildingUpgrades.FindModel(controller, BuildingType.ResourceOptimiser) : null;
        return Quote(optimiser != null ? optimiser.BuildingLevel : 0, resource, hours);
    }

    /// <summary>Pure pricing for a given Resource Optimiser level (0 = no Resource Optimiser on the base).</summary>
    public static AccelerationQuote Quote(int optimiserLevel, ResourceType resource, int hours)
    {
        var q = new AccelerationQuote { resource = resource, hours = hours, optimiserLevel = optimiserLevel };
        long normalRate = NormalGoldPerHour(resource);
        if (hours <= 0 || normalRate <= 0) { q.valid = false; return q; }
        q.valid = true;
        q.normalGoldPerHour = normalRate;
        q.normalGoldCost = normalRate * hours;
        q.discountUnlocked = IsDiscountUnlocked(optimiserLevel, resource);
        long? rate = q.discountUnlocked ? DiscountedGoldPerHour(resource) : null;
        q.discountRatePending = q.discountUnlocked && !rate.HasValue;
        q.goldPerHour = rate ?? normalRate;
        q.goldCost = q.goldPerHour * hours;
        q.discounted = q.goldCost < q.normalGoldCost;
        return q;
    }
}

/// <summary>Price of one acceleration (boost) on one base. Plain data.</summary>
public struct AccelerationQuote
{
    public bool valid;
    public ResourceType resource;
    public int hours;
    public int optimiserLevel;
    public long goldPerHour;
    public long goldCost;
    /// <summary>The resource's normal (undiscounted) rate.</summary>
    public long normalGoldPerHour;
    public long normalGoldCost;
    /// <summary>The base's Resource Optimiser level unlocks this resource's cheaper boost.</summary>
    public bool discountUnlocked;
    /// <summary>The cheaper boost is unlocked but its rate is not approved yet: quoted at the normal price.</summary>
    public bool discountRatePending;
    /// <summary>The quoted price is below the normal price.</summary>
    public bool discounted;
}
