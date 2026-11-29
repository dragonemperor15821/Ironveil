using System.Collections.Generic;
using Ironveil.Economy;

/// <summary>
/// The single source of the Row 1 building upgrade rules (Base Management Menu Boxes 3-6): which buildings can
/// be upgraded, their level range and the price of every upgrade. Nothing else may hard-code these values.
/// Flak upgrades (Box 1) and Flak construction (Box 2) have their own rules (FlakUpgradeRules,
/// FlakConstructionRules) and are not affected.
///
///   Box 3  Factory / Refinery   L1..L5    Concrete + Iron + Aluminium + Fuel (approved table below)
///   Box 4  Military Central     L1..L10   5 Gold per upgrade (fixed)
///   Box 5  Power Plant          L1..L10   5 Gold per upgrade (fixed)
///   Box 6  Base Command         L1..L5    7 Gold per upgrade (fixed)
///
/// Every building starts at L1 (InitialBuildingConfig places the Factory / Refinery at L1; Military Central,
/// Power Plant and Base Command are tracked from L1 even while their slots are empty).
///
/// FACTORY / REFINERY: the approved cost table, verified against the existing storage system
/// (HomeBaseResourceConfig capacities + ResourceStorageExpansion; see BaseStorageRules). With only the Home Base
/// the player's storage is (Concrete / Iron / Aluminium / Fuel)
///   Factory L1  1,320,000    911,000   406,000   102,000
///   Factory L2  1,330,000    917,000   410,000   103,000
///   Factory L3  1,340,000    923,000   414,000   104,000
///   Factory L4  1,350,000    929,000   418,000   105,000
///   Factory L5  1,380,500    951,100   429,500   111,000   (absolute Home-Base-only maximum)
/// and the approved prices are
///   L1 -> L2   1,250,000    850,000   390,000    98,000   fits Home-only L1 storage and the starting stock
///   L2 -> L3   1,300,000    880,000   400,000   100,000   fits Home-only L2 storage
///   L3 -> L4   1,450,000  1,000,000   460,000   120,000   ALL FOUR exceed even the Home-only L5 maximum
///   L4 -> L5   1,650,000  1,150,000   520,000   140,000   needs further storage expansion
/// L4 and L5 therefore become affordable only once captured bases have raised the storage limits; there is no
/// base-count rule. BuildingUpgrades reports StorageInsufficient while a price exceeds the current capacity,
/// whatever the balance (a balance kept above a lowered limit cannot bypass it; replenishment stops at the limit).
/// </summary>
public static class BuildingUpgradeRules
{
    public const int StartingLevel = 1;

    public const int FactoryMaxLevel = 5;
    public const int MilitaryCentralMaxLevel = 10;
    public const int PowerPlantMaxLevel = 10;
    public const int BaseCommandMaxLevel = 5;

    public const long MilitaryCentralGoldPerUpgrade = 5;
    public const long PowerPlantGoldPerUpgrade = 5;
    public const long BaseCommandGoldPerUpgrade = 7;

    // ---- Row 1 Boxes 7-9: one-click MAX upgrades (current level -> the building's maximum, one purchase).
    /// <summary>Box 7: MAX Military Central, a flat price from any level below the maximum.</summary>
    public const long MilitaryCentralMaxGold = 50;
    /// <summary>Box 8: MAX Power Plant, a flat price from any level below the maximum.</summary>
    public const long PowerPlantMaxGold = 50;
    /// <summary>Box 9: MAX Factory / Refinery Gold part (flat).</summary>
    public const long FactoryMaxGold = 15;
    /// <summary>Box 9: MAX Factory / Refinery Economy per remaining level (25 x (max - current)).</summary>
    public const long FactoryMaxEconomyPerLevel = 25;

    /// <summary>The Row 1 Box 7..9 MAX options, in box order.</summary>
    public static readonly IReadOnlyList<BuildingType> MaxUpgradeTypes = new[]
    {
        BuildingType.MilitaryCentral, BuildingType.PowerPlant, BuildingType.FactoryRefinery,
    };

    public static bool HasMaxUpgrade(BuildingType type) =>
        type == BuildingType.MilitaryCentral || type == BuildingType.PowerPlant || type == BuildingType.FactoryRefinery;

    /// <summary>
    /// Price of the one-click MAX upgrade from <paramref name="currentLevel"/> to <see cref="MaxLevel"/>; false at the
    /// maximum, for an invalid level, or for a building without a MAX option. MAX Factory / Refinery is a deliberate
    /// premium shortcut: Economy + Gold only, no materials and no storage prerequisite. Single-level prices are unchanged.
    /// </summary>
    public static bool TryGetMaxUpgradeCost(BuildingType type, int currentLevel, out BuildingUpgradeCost cost)
    {
        cost = default;
        if (!HasMaxUpgrade(type) || !CanUpgradeFrom(type, currentLevel)) return false;
        switch (type)
        {
            case BuildingType.MilitaryCentral: cost = BuildingUpgradeCost.FromGold(MilitaryCentralMaxGold); return true;
            case BuildingType.PowerPlant: cost = BuildingUpgradeCost.FromGold(PowerPlantMaxGold); return true;
            case BuildingType.FactoryRefinery:
                cost = new BuildingUpgradeCost { gold = FactoryMaxGold, economy = FactoryMaxEconomyPerLevel * (MaxLevel(type) - currentLevel) };
                return true;
            default: return false;
        }
    }

    /// <summary>The Row 1 Box 3..6 buildings, in box order.</summary>
    public static readonly IReadOnlyList<BuildingType> UpgradableTypes = new[]
    {
        BuildingType.FactoryRefinery, BuildingType.MilitaryCentral, BuildingType.PowerPlant, BuildingType.BaseCommand,
    };

    public static bool IsUpgradable(BuildingType type) => MaxLevel(type) > 0;

    /// <summary>Highest level of an upgradable building, or 0 for any other type.</summary>
    public static int MaxLevel(BuildingType type)
    {
        switch (type)
        {
            case BuildingType.FactoryRefinery: return FactoryMaxLevel;
            case BuildingType.MilitaryCentral: return MilitaryCentralMaxLevel;
            case BuildingType.PowerPlant: return PowerPlantMaxLevel;
            case BuildingType.BaseCommand: return BaseCommandMaxLevel;
            default: return 0;
        }
    }

    public static bool IsValidLevel(BuildingType type, int level) => level >= StartingLevel && level <= MaxLevel(type);

    /// <summary>Clamps a stored value into the building's range (unset or corrupt reads as L1).</summary>
    public static int Sanitize(BuildingType type, int level)
    {
        int max = MaxLevel(type);
        if (max <= 0) return StartingLevel;
        return level < StartingLevel ? StartingLevel : level > max ? max : level;
    }

    public static bool CanUpgradeFrom(BuildingType type, int currentLevel) => IsValidLevel(type, currentLevel) && currentLevel < MaxLevel(type);

    /// <summary>The level an upgrade from <paramref name="currentLevel"/> leads to, or 0 when none is allowed.</summary>
    public static int NextLevel(BuildingType type, int currentLevel) => CanUpgradeFrom(type, currentLevel) ? currentLevel + 1 : 0;

    /// <summary>Price of the upgrade from <paramref name="currentLevel"/>; false at the maximum or for an invalid level/type.</summary>
    public static bool TryGetUpgradeCost(BuildingType type, int currentLevel, out BuildingUpgradeCost cost)
    {
        cost = default;
        if (!CanUpgradeFrom(type, currentLevel)) return false;
        switch (type)
        {
            case BuildingType.MilitaryCentral: cost = BuildingUpgradeCost.FromGold(MilitaryCentralGoldPerUpgrade); return true;
            case BuildingType.PowerPlant: cost = BuildingUpgradeCost.FromGold(PowerPlantGoldPerUpgrade); return true;
            case BuildingType.BaseCommand: cost = BuildingUpgradeCost.FromGold(BaseCommandGoldPerUpgrade); return true;
            case BuildingType.FactoryRefinery: return TryGetFactoryCost(currentLevel, out cost);
            default: return false;
        }
    }

    /// <summary>The Factory / Refinery price table (see the class summary).</summary>
    public static bool TryGetFactoryCost(int currentLevel, out BuildingUpgradeCost cost)
    {
        switch (currentLevel)
        {
            case 1: cost = BuildingUpgradeCost.FromMaterials(1_250_000, 850_000, 390_000, 98_000); return true;
            case 2: cost = BuildingUpgradeCost.FromMaterials(1_300_000, 880_000, 400_000, 100_000); return true;
            case 3: cost = BuildingUpgradeCost.FromMaterials(1_450_000, 1_000_000, 460_000, 120_000); return true;
            case 4: cost = BuildingUpgradeCost.FromMaterials(1_650_000, 1_150_000, 520_000, 140_000); return true;
            default: cost = default; return false;
        }
    }
}

/// <summary>Resources one building upgrade costs (shared player-wide ledger).</summary>
public struct BuildingUpgradeCost
{
    public long gold;
    public long concrete;
    public long iron;
    public long aluminium;
    public long fuel;
    /// <summary>Economy (only the MAX Factory / Refinery option uses it).</summary>
    public long economy;

    public static BuildingUpgradeCost FromGold(long gold) => new BuildingUpgradeCost { gold = gold };

    public static BuildingUpgradeCost FromMaterials(long concrete, long iron, long aluminium, long fuel) =>
        new BuildingUpgradeCost { concrete = concrete, iron = iron, aluminium = aluminium, fuel = fuel };

    public bool IsGoldOnly => gold > 0 && concrete == 0 && iron == 0 && aluminium == 0 && fuel == 0 && economy == 0;

    public long Get(ResourceType resource)
    {
        switch (resource)
        {
            case ResourceType.Gold: return gold;
            case ResourceType.Concrete: return concrete;
            case ResourceType.Iron: return iron;
            case ResourceType.Aluminium: return aluminium;
            case ResourceType.Fuel: return fuel;
            case ResourceType.Economy: return economy;
            default: return 0;
        }
    }

    /// <summary>Every resource with a positive amount, in a fixed order (Concrete, Iron, Aluminium, Fuel, Economy, Gold).</summary>
    public IEnumerable<KeyValuePair<ResourceType, long>> Amounts()
    {
        if (concrete > 0) yield return new KeyValuePair<ResourceType, long>(ResourceType.Concrete, concrete);
        if (iron > 0) yield return new KeyValuePair<ResourceType, long>(ResourceType.Iron, iron);
        if (aluminium > 0) yield return new KeyValuePair<ResourceType, long>(ResourceType.Aluminium, aluminium);
        if (fuel > 0) yield return new KeyValuePair<ResourceType, long>(ResourceType.Fuel, fuel);
        if (economy > 0) yield return new KeyValuePair<ResourceType, long>(ResourceType.Economy, economy);
        if (gold > 0) yield return new KeyValuePair<ResourceType, long>(ResourceType.Gold, gold);
    }
}

/// <summary>Outcome of BuildingUpgrades.Evaluate / TryUpgrade.</summary>
public enum BuildingUpgradeResult
{
    /// <summary>Evaluate: the upgrade can be bought now.</summary>
    Available = 0,
    /// <summary>TryUpgrade: the price was spent and the building is one level higher.</summary>
    Upgraded,
    /// <summary>No base (null or destroyed controller).</summary>
    InvalidBase,
    /// <summary>The type is not a Row 1 Box 3..6 building.</summary>
    NotUpgradable,
    /// <summary>The base is not a modular foundation (no BaseBuildingState), or not initialised yet.</summary>
    NotInitialised,
    /// <summary>The Factory / Refinery is not standing on this base (destroyed); storage depends on it.</summary>
    BuildingMissing,
    /// <summary>The building is already at its maximum level.</summary>
    AtMaximumLevel,
    /// <summary>The next level has no registered model in the building's definition.</summary>
    ModelMissing,
    /// <summary>The shared resource system is not running.</summary>
    NoResourceSystem,
    /// <summary>A price exceeds the player's current storage capacity: more storage (captured bases) is needed.</summary>
    StorageInsufficient,
    /// <summary>Not enough Gold (Gold-priced upgrades).</summary>
    InsufficientGold,
    /// <summary>Not enough Concrete / Iron / Aluminium / Fuel right now (the price fits the storage).</summary>
    InsufficientResources,
    /// <summary>An upgrade on this base is already running (re-entrant call).</summary>
    UpgradeInProgress,
    /// <summary>The caller's expected current level no longer matches (stale or duplicate purchase).</summary>
    LevelChanged,
    /// <summary>A resource could not be taken from the ledger (everything taken was refunded).</summary>
    SpendFailed,
    /// <summary>The next-level model could not be placed; the old model was restored and the price refunded.</summary>
    ReplacementFailed,
    /// <summary>The base has fallen: no Flak turret is left standing (same rule as the Flak options).</summary>
    BaseDestroyed,
    /// <summary>The base is not owned by the player (neutral or enemy): its buildings cannot be upgraded.</summary>
    NotOwned,
    /// <summary>MAX Factory / Refinery: not enough Economy (the Gold part is affordable).</summary>
    InsufficientEconomy,
}

/// <summary>What one building upgrade on one base would do right now (read-only).</summary>
public struct BuildingUpgradeQuote
{
    public BuildingUpgradeResult status;
    public BuildingType type;
    /// <summary>True for a one-click MAX quote (BuildingUpgrades.EvaluateMax): nextLevel is the maximum level.</summary>
    public bool isMax;
    public int currentLevel;
    /// <summary>Level after the upgrade, or 0 when none is possible.</summary>
    public int nextLevel;
    public int maxLevel;
    /// <summary>Price of the next upgrade (all zero at the maximum).</summary>
    public BuildingUpgradeCost cost;
    public long goldBalance, concreteBalance, ironBalance, aluminiumBalance, fuelBalance, economyBalance;
    public long concreteCapacity, ironCapacity, aluminiumCapacity, fuelCapacity;
    /// <summary>True when the building's model stands in its slot on the base.</summary>
    public bool hasModel;
    /// <summary>Resources short right now (amount missing), when the price fits the storage.</summary>
    public List<KeyValuePair<ResourceType, long>> missing;
    /// <summary>Resources whose price exceeds the current storage capacity (amount over the limit).</summary>
    public List<KeyValuePair<ResourceType, long>> exceedsStorage;

    public bool CanUpgrade => status == BuildingUpgradeResult.Available;

    public long Balance(ResourceType resource)
    {
        switch (resource)
        {
            case ResourceType.Gold: return goldBalance;
            case ResourceType.Concrete: return concreteBalance;
            case ResourceType.Iron: return ironBalance;
            case ResourceType.Aluminium: return aluminiumBalance;
            case ResourceType.Fuel: return fuelBalance;
            case ResourceType.Economy: return economyBalance;
            default: return 0;
        }
    }

    public long Capacity(ResourceType resource)
    {
        switch (resource)
        {
            case ResourceType.Concrete: return concreteCapacity;
            case ResourceType.Iron: return ironCapacity;
            case ResourceType.Aluminium: return aluminiumCapacity;
            case ResourceType.Fuel: return fuelCapacity;
            default: return 0;
        }
    }
}
