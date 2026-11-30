using Ironveil.Economy;

/// <summary>
/// Row 2 Box 3 - the Resource Optimiser's effect: it makes production ACCELERATION (boosting) cheaper in GOLD on the base
/// that contains it. It never changes production speed, output or resource generation. This is the per-base pricing
/// interface the acceleration feature uses; the project has no acceleration action yet (Box 10's queue and the Flak
/// construction timers have no speed-up), so nothing calls it in gameplay today.
///
/// Approved values (the single source):
///   Normal acceleration       30 Gold for 15 hours  = 2 Gold per hour of boost (any resource, any base)
///   Resource Optimiser L2     15 Gold for 15 hours  = 1 Gold per hour of boost (approved example)
/// Which boost each level makes cheaper (cumulative: a higher level keeps the lower levels' discounts):
///   L1 Iron     L2 Aluminium     L3 Fuel
/// The discounted rate is approved only for the L2 discount (Aluminium, 1 Gold per hour). The Iron (L1) and Fuel (L3)
/// discounted rates are NOT established yet, so they are not invented: those boosts are quoted at the normal price
/// with <see cref="AccelerationQuote.discountRatePending"/> set, until their rates are approved
/// (<see cref="DiscountedGoldPerHour"/>).
///
/// Base-specific: the level is read from the Resource Optimiser standing on the base being accelerated
/// (BuildingUpgrades.FindModel); other bases keep the normal price. The discount is applied exactly once - the cost is
/// rate x hours with ONE rate, never a reduction stacked on another reduction.
///
/// Integration point for the future acceleration action (e.g. a Box 10 / Flak construction speed-up or a resource
/// production boost): call <see cref="Quote"/> for the base and boost, check the Gold with ResourceManager.CanSpend,
/// then spend exactly quote.goldCost through ResourceManager.TrySpend before applying the boost.
/// </summary>
public static class ProductionAccelerationPricing
{
    /// <summary>Normal acceleration price: 30 Gold for 15 hours.</summary>
    public const long NormalGoldPerHour = 2;

    /// <summary>Resource Optimiser L2 price (approved example: 15 Gold for 15 hours).</summary>
    public const long OptimisedGoldPerHourL2 = 1;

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
    /// (only the L2 Aluminium rate is approved).
    /// </summary>
    public static long? DiscountedGoldPerHour(ResourceType resource) =>
        resource == ResourceType.Aluminium ? OptimisedGoldPerHourL2 : (long?)null;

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
        if (hours <= 0) { q.valid = false; return q; }
        q.valid = true;
        q.normalGoldCost = NormalGoldPerHour * hours;
        q.discountUnlocked = IsDiscountUnlocked(optimiserLevel, resource);
        long? rate = q.discountUnlocked ? DiscountedGoldPerHour(resource) : null;
        q.discountRatePending = q.discountUnlocked && !rate.HasValue;
        q.goldPerHour = rate ?? NormalGoldPerHour;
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
    public long normalGoldCost;
    /// <summary>The base's Resource Optimiser level unlocks this resource's cheaper boost.</summary>
    public bool discountUnlocked;
    /// <summary>The cheaper boost is unlocked but its rate is not approved yet: quoted at the normal price.</summary>
    public bool discountRatePending;
    /// <summary>The quoted price is below the normal price.</summary>
    public bool discounted;
}
