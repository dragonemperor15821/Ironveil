using System;
using System.Collections.Generic;
using Ironveil.Economy;
using UnityEngine;
using Object = UnityEngine.Object;

/// <summary>
/// Row 1 Boxes 3-6: runtime upgrade API for the Factory / Refinery, Military Central, Power Plant and Base
/// Command of ONE base. Same architecture as the Flak upgrade (BaseConstruction.EvaluateFlakUpgrade /
/// TryUpgradeFlaks): a read-only quote for the menu, then an all-or-nothing purchase with an expected-level
/// guard, an in-progress flag against re-entrant purchases, and a full refund on any failure. Prices and
/// levels come from BuildingUpgradeRules; resources from the shared ResourceManager.
///
///   Evaluate   - what an upgrade would do right now (nothing is spent or changed).
///   TryUpgrade - spends the price and raises the building one level. When the building's model stands in
///                its slot it is replaced in place by the next level's model (BuildingDefinition); the
///                Factory / Refinery must be standing (storage depends on it), the other three may be
///                untracked by a model (empty slot on generated bases).
///   Levels are not persisted: they reset with every Play session, like Gold, resources and Flak levels.
///
/// Storage: replacing the Factory / Refinery goes through BuildingPlacement.Place, whose Changed event makes
/// ResourceStorageExpansion rebuild every limit from scratch, so the Home Base Factory bonus always follows the
/// current level and can never be added twice.
/// </summary>
public static class BuildingUpgrades
{
    /// <summary>Test hook: makes the next model replacement fail (rollback path).</summary>
    public static bool ReplacementFaultForTests;

    // ------------------------------------------------------------------ state

    public static BuildingSlot FindSlot(BaseController controller, BuildingType type)
    {
        BaseBuildingState state = controller != null ? controller.GetComponent<BaseBuildingState>() : null;
        if (state == null) return null;
        foreach (BuildingSlot slot in state.Slots)
            if (slot != null && slot.Accepts(type)) return slot;
        return null;
    }

    /// <summary>The building's model on the base, or null when its slot is empty (or there is no slot).</summary>
    public static BuildingInstance FindModel(BaseController controller, BuildingType type)
    {
        BuildingSlot slot = FindSlot(controller, type);
        return slot != null && slot.IsOccupied && slot.Occupant.Type == type ? slot.Occupant : null;
    }

    /// <summary>The current level of <paramref name="type"/> on the base: the standing model's level, else the stored level (L1).</summary>
    public static int CurrentLevel(BaseController controller, BuildingType type)
    {
        BuildingInstance model = FindModel(controller, type);
        if (model != null) return BuildingUpgradeRules.Sanitize(type, model.BuildingLevel);
        BaseBuildingLevels levels = controller != null ? controller.GetComponent<BaseBuildingLevels>() : null;
        return levels != null ? levels.StoredLevel(type) : BuildingUpgradeRules.StartingLevel;
    }

    public static bool IsUpgrading(BaseController controller)
    {
        BaseBuildingLevels levels = controller != null ? controller.GetComponent<BaseBuildingLevels>() : null;
        return levels != null && levels.IsUpgrading;
    }

    private static BaseBuildingLevels EnsureLevels(BaseController controller)
    {
        BaseBuildingLevels levels = controller.GetComponent<BaseBuildingLevels>();
        return levels != null ? levels : controller.gameObject.AddComponent<BaseBuildingLevels>();
    }

    public static BuildingDefinition ProjectDefinition(BuildingType type)
    {
        ConstructionSettings settings = ConstructionSettings.Load();
        return settings != null && settings.BuildingCatalog != null ? settings.BuildingCatalog.Get(type) : null;
    }

    // ------------------------------------------------------------------ quote

    /// <summary>What upgrading <paramref name="type"/> on this base would do now, with the project's definition and ResourceManager.Instance.</summary>
    public static BuildingUpgradeQuote Evaluate(BaseController controller, BuildingType type)
    {
        return Evaluate(controller, type, ProjectDefinition(type), ResourceManager.Instance);
    }

    /// <summary>
    /// Read-only quote with explicit dependencies. Checks, in order: base, upgradable type, modular foundation,
    /// an upgrade already running, player ownership (neutral / enemy bases: NotOwned), a fallen base (no Flak left), the Factory / Refinery standing, below the maximum, next-level model
    /// registered, resource system, then every price against the storage capacity (StorageInsufficient: more
    /// storage is needed, waiting cannot help) and against the balance (InsufficientGold / InsufficientResources).
    /// </summary>
    public static BuildingUpgradeQuote Evaluate(BaseController controller, BuildingType type, BuildingDefinition definition,
        ResourceManager resources)
    {
        var quote = new BuildingUpgradeQuote
        {
            type = type,
            currentLevel = BuildingUpgradeRules.StartingLevel,
            maxLevel = BuildingUpgradeRules.MaxLevel(type),
            missing = new List<KeyValuePair<ResourceType, long>>(4),
            exceedsStorage = new List<KeyValuePair<ResourceType, long>>(4),
        };

        if (resources != null && resources.IsInitialized)
        {
            resources.TryGetBalance(ResourceType.Gold, out quote.goldBalance);
            resources.TryGetBalance(ResourceType.Concrete, out quote.concreteBalance);
            resources.TryGetBalance(ResourceType.Iron, out quote.ironBalance);
            resources.TryGetBalance(ResourceType.Aluminium, out quote.aluminiumBalance);
            resources.TryGetBalance(ResourceType.Fuel, out quote.fuelBalance);
            resources.TryGetCapacity(ResourceType.Concrete, out quote.concreteCapacity);
            resources.TryGetCapacity(ResourceType.Iron, out quote.ironCapacity);
            resources.TryGetCapacity(ResourceType.Aluminium, out quote.aluminiumCapacity);
            resources.TryGetCapacity(ResourceType.Fuel, out quote.fuelCapacity);
        }

        if (controller == null) { quote.status = BuildingUpgradeResult.InvalidBase; return quote; }
        if (!BuildingUpgradeRules.IsUpgradable(type)) { quote.status = BuildingUpgradeResult.NotUpgradable; return quote; }
        if (FindSlot(controller, type) == null) { quote.status = BuildingUpgradeResult.NotInitialised; return quote; }

        quote.hasModel = FindModel(controller, type) != null;
        quote.currentLevel = CurrentLevel(controller, type);
        quote.nextLevel = BuildingUpgradeRules.NextLevel(type, quote.currentLevel);
        BuildingUpgradeRules.TryGetUpgradeCost(type, quote.currentLevel, out quote.cost);

        if (IsUpgrading(controller)) { quote.status = BuildingUpgradeResult.UpgradeInProgress; return quote; }
        // Only the player's own bases (BaseController ownership; spawning and capture logic are untouched).
        if (!controller.IsPlayerOwned) { quote.status = BuildingUpgradeResult.NotOwned; return quote; }
        BaseFlakDefence defence = BaseConstruction.GetDefence(controller);
        if (defence != null && defence.ConstructedCount <= 0) { quote.status = BuildingUpgradeResult.BaseDestroyed; return quote; }
        if (type == BuildingType.FactoryRefinery && !quote.hasModel) { quote.status = BuildingUpgradeResult.BuildingMissing; return quote; }
        if (quote.nextLevel == 0) { quote.status = BuildingUpgradeResult.AtMaximumLevel; return quote; }
        if (definition == null || definition.Type != type || !definition.HasLevel(quote.nextLevel))
        {
            quote.status = BuildingUpgradeResult.ModelMissing;
            return quote;
        }

        if (resources == null || !resources.IsInitialized) { quote.status = BuildingUpgradeResult.NoResourceSystem; return quote; }
        foreach (KeyValuePair<ResourceType, long> amount in quote.cost.Amounts())
        {
            if (!resources.IsConfigured(amount.Key)) { quote.status = BuildingUpgradeResult.NoResourceSystem; return quote; }
            if (resources.TryGetCapacity(amount.Key, out long capacity) && amount.Value > capacity)
                quote.exceedsStorage.Add(new KeyValuePair<ResourceType, long>(amount.Key, amount.Value - capacity));
            if (!resources.CanSpend(amount.Key, amount.Value))
                quote.missing.Add(new KeyValuePair<ResourceType, long>(amount.Key, Math.Max(1, amount.Value - quote.Balance(amount.Key))));
        }

        quote.status = quote.exceedsStorage.Count > 0 ? BuildingUpgradeResult.StorageInsufficient
            : quote.missing.Count == 0 ? BuildingUpgradeResult.Available
            : quote.cost.IsGoldOnly ? BuildingUpgradeResult.InsufficientGold
            : BuildingUpgradeResult.InsufficientResources;
        return quote;
    }

    // ------------------------------------------------------------------ purchase

    /// <summary>Buys one upgrade of <paramref name="type"/> on the base with the project's definition and ResourceManager.Instance.</summary>
    /// <param name="expectedCurrentLevel">
    /// Optional purchase guard: the level the caller showed. When not 0 and the building is no longer at that
    /// level (a repeated click that was already served), nothing is bought and LevelChanged is returned.
    /// </param>
    public static BuildingUpgradeResult TryUpgrade(BaseController controller, BuildingType type, int expectedCurrentLevel = 0)
    {
        return TryUpgrade(controller, type, ProjectDefinition(type), ResourceManager.Instance, expectedCurrentLevel);
    }

    /// <summary>
    /// The upgrade transaction (all or nothing):
    ///   1. validate (Evaluate) and the optional expected level;
    ///   2. mark the base as upgrading (re-entrant or duplicate purchases are refused);
    ///   3. spend every resource of the price, or nothing (partial spends are refunded);
    ///   4. replace the standing model by the next level's model (rolled back on failure, price refunded);
    ///   5. store the level and raise BaseBuildingLevels.Changed.
    /// </summary>
    public static BuildingUpgradeResult TryUpgrade(BaseController controller, BuildingType type, BuildingDefinition definition,
        ResourceManager resources, int expectedCurrentLevel = 0)
    {
        BuildingUpgradeQuote quote = Evaluate(controller, type, definition, resources);
        if (quote.status == BuildingUpgradeResult.InvalidBase || quote.status == BuildingUpgradeResult.NotUpgradable ||
            quote.status == BuildingUpgradeResult.NotInitialised || quote.status == BuildingUpgradeResult.UpgradeInProgress)
        {
            return quote.status;
        }

        if (expectedCurrentLevel != 0 && expectedCurrentLevel != quote.currentLevel) return BuildingUpgradeResult.LevelChanged;
        if (quote.status != BuildingUpgradeResult.Available) return quote.status;

        BaseBuildingLevels levels = EnsureLevels(controller);
        levels.IsUpgrading = true;
        var spent = new List<KeyValuePair<ResourceType, long>>(4);
        try
        {
            foreach (KeyValuePair<ResourceType, long> amount in quote.cost.Amounts())
            {
                if (!resources.TrySpend(amount.Key, amount.Value, out ResourceTransactionResult spendResult))
                {
                    Refund(resources, spent, controller);
                    spent.Clear();
                    Debug.LogWarning($"{type} upgrade of {controller.BaseId}: {amount.Key} spend refused ({spendResult}); nothing was taken.", controller);
                    return BuildingUpgradeResult.SpendFailed;
                }

                spent.Add(amount);
            }

            BuildingSlot slot = FindSlot(controller, type);
            if (slot.IsOccupied && slot.Occupant.Type == type && !TryReplaceModel(slot, definition, quote.nextLevel, out string error))
            {
                Refund(resources, spent, controller);
                spent.Clear();
                Debug.LogWarning($"{type} upgrade of {controller.BaseId} to L{quote.nextLevel} failed and was rolled back (refunded): {error}", controller);
                return BuildingUpgradeResult.ReplacementFailed;
            }

            spent.Clear(); // committed
            levels.SetStoredLevel(type, quote.nextLevel);
            levels.NotifyChanged(type); // still marked upgrading: listeners cannot buy again re-entrantly
            return BuildingUpgradeResult.Upgraded;
        }
        catch (Exception exception)
        {
            if (spent.Count > 0) Refund(resources, spent, controller);
            Debug.LogException(exception, controller);
            return BuildingUpgradeResult.ReplacementFailed;
        }
        finally
        {
            levels.IsUpgrading = false;
        }
    }

    private static void Refund(ResourceManager resources, List<KeyValuePair<ResourceType, long>> spent, Object context)
    {
        // Each amount was just spent from the same ledger, so it fits under the capacity again.
        foreach (KeyValuePair<ResourceType, long> amount in spent)
        {
            if (resources.Ledger == null || !resources.Ledger.TryAdd(amount.Key, amount.Value, out ResourceTransactionResult result))
                Debug.LogError($"Building upgrade refund of {amount.Value} {amount.Key} FAILED.", context);
        }
    }

    /// <summary>
    /// Replaces the slot's model by <paramref name="level"/>'s model in place. The old model is parked (inactive,
    /// still in the slot) while the new one is placed; on failure it is restored exactly. On success the old model
    /// is detached before it is destroyed (Destroy is deferred and hover bounds include inactive renderers).
    /// Only the placement raises BuildingPlacement.Changed, so storage never sees an empty Factory slot.
    /// </summary>
    public static bool TryReplaceModel(BuildingSlot slot, BuildingDefinition definition, int level, out string error)
    {
        error = null;
        BuildingInstance old = slot != null ? slot.Occupant : null;
        if (old == null) { error = "no model in the slot"; return false; }
        if (definition == null || definition.GetPrefab(level) == null) { error = $"no L{level} model registered"; return false; }

        bool wasActive = old.gameObject.activeSelf;
        slot.ClearOccupant();
        old.gameObject.SetActive(false);

        BuildingInstance created = null;
        if (ReplacementFaultForTests)
        {
            ReplacementFaultForTests = false;
            error = "injected test fault";
        }
        else
        {
            created = BuildingPlacement.Place(slot, definition, level);
            if (created == null) error = $"BuildingPlacement.Place refused L{level}";
        }

        if (created == null)
        {
            old.gameObject.SetActive(wasActive);
            slot.SetOccupant(old);
            return false;
        }

        old.transform.SetParent(null, true);
        if (Application.isPlaying) Object.Destroy(old.gameObject);
        else Object.DestroyImmediate(old.gameObject);
        return true;
    }
}
