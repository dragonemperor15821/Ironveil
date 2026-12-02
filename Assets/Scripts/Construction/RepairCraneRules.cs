/// <summary>Unit families a Repair Crane can repair (the unit system itself is not implemented yet).</summary>
public enum RepairUnitCategory
{
    GroundTroop = 0,
    Helicopter = 1,
    Aircraft = 2,
    /// <summary>Repairable only at a Naval base (its dock crane).</summary>
    Boat = 3,
    /// <summary>Repairable only at a Rail base (its track crane).</summary>
    Train = 4,
}

/// <summary>How a unit's owner relates to the owner of the base whose cranes would repair it.</summary>
public enum RepairRelation
{
    /// <summary>Owned by the base's owner.</summary>
    Own = 0,
    /// <summary>Owned by an ally of the base's owner (alliances are a future system; nothing reports this yet).</summary>
    Allied = 1,
    /// <summary>Any other owner (neutral, enemy, unknown).</summary>
    Other = 2,
}

/// <summary>Outcome of RepairCraneRules.Evaluate / RepairCraneService.TryBeginRepair.</summary>
public enum RepairEligibility
{
    Eligible = 0,
    /// <summary>No Repair Crane bought on this base (level 0).</summary>
    NoCranes,
    /// <summary>The base is not owned by the player, or it has fallen (no Flak left), or it is gone.</summary>
    BaseUnavailable,
    /// <summary>Boats need a Naval base.</summary>
    BoatsNeedNavalBase,
    /// <summary>Trains need a Rail base.</summary>
    TrainsNeedRailBase,
    /// <summary>Allied units need Repair Crane level 2.</summary>
    AlliedNeedsLevel2,
    /// <summary>Neutral / enemy units are never repaired.</summary>
    NotOwnOrAllied,
    /// <summary>The unit is destroyed, at full health, or invalid.</summary>
    InvalidUnit,
    /// <summary>The unit is already being repaired by a base (one repair at a time).</summary>
    AlreadyRepairing,
    /// <summary>The unit is outside the base's repair range (RepairCraneSettings.ServiceRadius).</summary>
    OutOfRange,
}

/// <summary>
/// The single source of the Row 2 Box 7 Repair Crane rules (prices and healing eligibility). Nothing else may hard-code
/// these values.
///
///   Level 1  100 Gold  repairs the base owner's own ground troops, helicopters and aircraft; boats only at a Naval base,
///                      trains only at a Rail base.
///   Level 2  200 Gold  everything of level 1, plus the same unit families of ALLIED owners.
///
/// One purchase builds / upgrades every crane of the base together (2 on a standard base, 3 on a Naval or Rail base),
/// charged once. Alliances do not exist yet: the relation is an input (RepairRelation), resolved by
/// RepairCraneService.ResolveRelation through an optional IAllianceRelations seam; with no alliance system nothing is ever
/// Allied, so level 2 changes nothing in play until that system exists.
/// </summary>
public static class RepairCraneRules
{
    public const int MaxLevel = 2;
    /// <summary>Approved Gold price of building the base's cranes (L0 -> L1), charged once for all of them.</summary>
    public const long GoldToL1 = 100;
    /// <summary>Approved Gold price of upgrading the base's cranes (L1 -> L2), charged once for all of them.</summary>
    public const long GoldToL2 = 200;
    /// <summary>The level that adds allied units.</summary>
    public const int AlliedRepairLevel = 2;

    public static bool TryGetCost(int currentLevel, out BuildingUpgradeCost cost)
    {
        cost = default;
        switch (currentLevel)
        {
            case BuildingUpgradeRules.NotBuiltLevel: cost = BuildingUpgradeCost.FromGold(GoldToL1); return true;
            case 1: cost = BuildingUpgradeCost.FromGold(GoldToL2); return true;
            default: return false;
        }
    }

    /// <summary>True when the base's special crane allows this unit family (boats: Naval, trains: Rail, others: any base).</summary>
    public static bool BaseServes(RepairServiceKind service, RepairUnitCategory category)
    {
        switch (category)
        {
            case RepairUnitCategory.Boat: return service == RepairServiceKind.Naval;
            case RepairUnitCategory.Train: return service == RepairServiceKind.Rail;
            default: return true;
        }
    }

    public static bool RepairsAllies(int craneLevel) => craneLevel >= AlliedRepairLevel;

    /// <summary>
    /// Pure eligibility of one unit at one base: crane level (0 = none), the base's special crane, the unit family and the
    /// unit owner's relation to the base owner. Base availability (ownership, fallen) is checked by RepairCraneService.
    /// </summary>
    public static RepairEligibility Evaluate(int craneLevel, RepairServiceKind service, RepairUnitCategory category, RepairRelation relation)
    {
        if (craneLevel <= BuildingUpgradeRules.NotBuiltLevel) return RepairEligibility.NoCranes;
        if (relation == RepairRelation.Other) return RepairEligibility.NotOwnOrAllied;
        if (relation == RepairRelation.Allied && !RepairsAllies(craneLevel)) return RepairEligibility.AlliedNeedsLevel2;
        if (!BaseServes(service, category))
            return category == RepairUnitCategory.Boat ? RepairEligibility.BoatsNeedNavalBase : RepairEligibility.TrainsNeedRailBase;
        return RepairEligibility.Eligible;
    }
}
