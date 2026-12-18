using System;
using System.Collections.Generic;
using Ironveil.Economy;
using UnityEngine;
using Object = UnityEngine.Object;

/// <summary>
/// Row 1 Boxes 3-6: runtime upgrade API for the Factory / Refinery, Military Central, Power Plant and Base
/// Command of ONE base - and Row 2 Boxes 1-3 (Military Office, Group Extension, Resource Optimiser: level 0 = not built,
/// the free L0 -> L1 step constructs the L1 model in the building's single slot, then two Gold upgrades to L3). Same architecture as the Flak upgrade (BaseConstruction.EvaluateFlakUpgrade /
/// TryUpgradeFlaks): a read-only quote for the menu, then an all-or-nothing purchase with an expected-level
/// guard, an in-progress flag against re-entrant purchases, and a full refund on any failure. Prices and
/// levels come from BuildingUpgradeRules; resources from the shared ResourceManager.
///
///   Evaluate   - what an upgrade would do right now (nothing is spent or changed).
///   TryUpgrade - spends the price and raises the building one level. The building's model always follows
///                the level (Stage 3B): a standing model is replaced in place by the next level's model
///                (BuildingDefinition); an empty slot (Military Central, Power Plant, Base Command at L1, not
///                built on generated bases) receives the next level's model, so L1 -> L2 constructs the L2
///                building. The Factory / Refinery must be standing (storage depends on it).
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

    /// <summary>Test hook: makes the next MAX-purchase spend of this resource fail after the model was replaced.</summary>
    public static ResourceType? MaxSpendFaultForTests;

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

    /// <summary>
    /// The current level of <paramref name="type"/> on the base: the standing model's level, else the stored level (L1).
    /// Row 2 buildings (BuildingUpgradeRules.IsConstructible) exist only as their model: an empty slot is level 0 (not
    /// built), also after the building was removed or destroyed.
    /// </summary>
    public static int CurrentLevel(BaseController controller, BuildingType type)
    {
        // Row 2 Boxes 4-7: the group's level (the lowest installation while the group is inconsistent; see TryGetPairLevel).
        if (BuildingUpgradeRules.IsGroupInstallation(type))
        {
            TryGetPairLevel(controller, type, out int pairLevel);
            return pairLevel;
        }

        BuildingInstance model = FindModel(controller, type);
        if (model != null) return BuildingUpgradeRules.Sanitize(type, model.BuildingLevel);
        if (BuildingUpgradeRules.IsConstructible(type)) return BuildingUpgradeRules.NotBuiltLevel;
        BaseBuildingLevels levels = controller != null ? controller.GetComponent<BaseBuildingLevels>() : null;
        return levels != null ? levels.StoredLevel(type) : BuildingUpgradeRules.StartingLevel;
    }

    /// <summary>Gold spent on completed single-level upgrades of <paramref name="type"/> on this base (reduces its MAX price).</summary>
    public static long GoldPaidForUpgrades(BaseController controller, BuildingType type)
    {
        BaseBuildingLevels levels = controller != null ? controller.GetComponent<BaseBuildingLevels>() : null;
        return levels != null ? levels.GoldPaidForUpgrades(type) : 0;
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
        // Row 2 Boxes 4-7 have their own group path; every other building continues below unchanged.
        if (BuildingUpgradeRules.IsGroupInstallation(type)) return EvaluatePair(controller, type, definition, resources);

        var quote = new BuildingUpgradeQuote
        {
            type = type,
            currentLevel = BuildingUpgradeRules.StartingLevelOf(type),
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
            resources.TryGetBalance(ResourceType.Economy, out quote.economyBalance);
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
    ///   4. set the slot's model to the next level (replace the standing model, or place it into the empty slot;
    ///      rolled back on failure, price refunded);
    ///   5. store the level and raise BaseBuildingLevels.Changed.
    /// </summary>
    public static BuildingUpgradeResult TryUpgrade(BaseController controller, BuildingType type, BuildingDefinition definition,
        ResourceManager resources, int expectedCurrentLevel = 0)
    {
        // Row 2 Boxes 4-6 have their own paired transaction; every other building continues below unchanged.
        if (BuildingUpgradeRules.IsGroupInstallation(type)) return TryUpgradePair(controller, type, definition, resources, expectedCurrentLevel);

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
        PendingReplacement placed = null;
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

            // Stage 3B: the model always follows the level. A standing model is replaced in place; an empty slot
            // (Military Central / Power Plant / Base Command still at L1 on a generated base) receives the next
            // level's model, so the first purchase L1 -> L2 constructs the L2 building in its designated slot.
            BuildingSlot slot = FindSlot(controller, type);
            if (!TryBeginSetModel(slot, type, definition, quote.nextLevel, out placed, out string error))
            {
                Refund(resources, spent, controller);
                spent.Clear();
                Debug.LogWarning($"{type} upgrade of {controller.BaseId} to L{quote.nextLevel} failed and was rolled back (refunded): {error}", controller);
                return BuildingUpgradeResult.ReplacementFailed;
            }

            spent.Clear(); // committed
            placed.Commit();
            levels.SetStoredLevel(type, quote.nextLevel);
            levels.RecordPaidUpgrade(type, quote.cost.gold); // reduces the MAX price (Military Central, Power Plant)
            BuildingStatGrants.Apply(controller, type, quote.currentLevel, quote.nextLevel, resources); // Economy / Military, once
            levels.NotifyChanged(type); // still marked upgrading: listeners cannot buy again re-entrantly
            return BuildingUpgradeResult.Upgraded;
        }
        catch (Exception exception)
        {
            placed?.Rollback();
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
        if (!TryBeginReplaceModel(slot, definition, level, out PendingReplacement pending, out error)) return false;
        pending.Commit();
        return true;
    }

    /// <summary>A model replacement whose old model is still parked in the slot: Commit destroys it, Rollback restores it.</summary>
    public sealed class PendingReplacement
    {
        internal BuildingSlot slot;
        internal BuildingInstance old;
        internal BuildingInstance created;
        internal bool wasActive;
        internal BuildingType type;
        private bool done;

        public BuildingInstance Created => created;

        /// <summary>Detaches and destroys the parked old model (Destroy is deferred; hover bounds include inactive renderers).</summary>
        public void Commit()
        {
            if (done) return;
            done = true;
            if (old == null) return; // a first placement into an empty slot: nothing was parked
            old.transform.SetParent(null, true);
            if (Application.isPlaying) Object.Destroy(old.gameObject);
            else Object.DestroyImmediate(old.gameObject);
        }

        /// <summary>
        /// Removes the new model and restores the old one exactly. The placement raised BuildingPlacement.Changed, so a
        /// Factory / Refinery rollback recalculates storage from the restored scene (ResourceStorageExpansion).
        /// </summary>
        public void Rollback()
        {
            if (done) return;
            done = true;
            slot.ClearOccupant();
            created.transform.SetParent(null, true);
            if (Application.isPlaying) Object.Destroy(created.gameObject);
            else Object.DestroyImmediate(created.gameObject);
            if (old != null)
            {
                old.gameObject.SetActive(wasActive);
                slot.SetOccupant(old);
            }
            else
            {
                // A first placement is undone: the slot is empty again, exactly as before the purchase.
                BuildingPlacement.NotifyRemoved(slot, type);
            }

            if (type == BuildingType.FactoryRefinery) ResourceStorageExpansion.Recalculate();
        }
    }

    /// <summary>
    /// Stage 3B: first half of setting the slot's model to <paramref name="level"/>. A standing model of
    /// <paramref name="type"/> is replaced in place (TryBeginReplaceModel); an EMPTY slot receives the level's model
    /// through BuildingPlacement.Place (Military Central / Power Plant / Base Command are not built at L1 on generated
    /// bases, so their first upgrade constructs them). Either way the caller must Commit or Rollback; Rollback of a
    /// first placement empties the slot again. Fails (nothing changed) for a slot held by another building type.
    /// </summary>
    public static bool TryBeginSetModel(BuildingSlot slot, BuildingType type, BuildingDefinition definition, int level,
        out PendingReplacement pending, out string error)
    {
        pending = null;
        error = null;
        if (slot == null) { error = "no slot"; return false; }
        if (slot.IsOccupied)
        {
            if (slot.Occupant.Type != type) { error = $"slot {slot.SlotId} holds a {slot.Occupant.Type}"; return false; }
            return TryBeginReplaceModel(slot, definition, level, out pending, out error);
        }

        if (definition == null || definition.Type != type || definition.GetPrefab(level) == null) { error = $"no L{level} model registered"; return false; }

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

        if (created == null) return false;
        pending = new PendingReplacement { slot = slot, old = null, created = created, wasActive = true, type = type };
        return true;
    }

    /// <summary>
    /// Stage 3B invariant: true when the slot's model and the logical level agree - exactly one active model stands,
    /// it is that level's registered model and the stored level (if any) equals its level, or (Military Central / Power Plant / Base
    /// Command only) the slot is empty and the building is at L1, not yet built. Also false for a duplicate model.
    /// </summary>
    public static bool IsModelInSync(BaseController controller, BuildingType type)
    {
        if (BuildingUpgradeRules.IsGroupInstallation(type)) return IsPairInSync(controller, type);

        BuildingSlot slot = FindSlot(controller, type);
        if (slot == null) return false;
        if (slot.GetComponentsInChildren<BuildingInstance>(true).Length > (slot.IsOccupied ? 1 : 0)) return false;
        BaseBuildingLevels levels = controller.GetComponent<BaseBuildingLevels>();
        bool hasStored = levels != null && levels.HasStoredLevel(type);
        BuildingInstance model = FindModel(controller, type);
        // Row 2: an empty slot is simply level 0 (not built), whatever was bought before the building was removed.
        if (model == null && BuildingUpgradeRules.IsConstructible(type)) return !slot.IsOccupied;
        if (model == null)
            return type != BuildingType.FactoryRefinery && !slot.IsOccupied &&
                   (!hasStored || levels.StoredLevel(type) == BuildingUpgradeRules.StartingLevel);
        // A model placed directly (initial configuration, a captured base's Factory) is authoritative until a purchase stores a level.
        if (hasStored && levels.StoredLevel(type) != model.BuildingLevel) return false;
        GameObject expected = model.Definition != null ? model.Definition.GetPrefab(model.BuildingLevel) : null;
        return model.gameObject.activeSelf && expected != null && model.name == expected.name;
    }

    /// <summary>
    /// First half of a model replacement: parks the old model (inactive, still in the slot) and places
    /// <paramref name="level"/>'s model through BuildingPlacement.Place. On failure the old model is restored and
    /// false is returned. The caller must Commit or Rollback the returned replacement.
    /// </summary>
    public static bool TryBeginReplaceModel(BuildingSlot slot, BuildingDefinition definition, int level,
        out PendingReplacement pending, out string error)
    {
        pending = null;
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

        pending = new PendingReplacement { slot = slot, old = old, created = created, wasActive = wasActive, type = old.Type };
        return true;
    }

    // ------------------------------------------------------------------ Row 1 Boxes 7-9: one-click MAX

    /// <summary>What a MAX upgrade of <paramref name="type"/> on this base would do now (project definition, ResourceManager.Instance).</summary>
    public static BuildingUpgradeQuote EvaluateMax(BaseController controller, BuildingType type)
    {
        return EvaluateMax(controller, type, ProjectDefinition(type), ResourceManager.Instance);
    }

    /// <summary>
    /// Read-only MAX quote: the same base checks as <see cref="Evaluate(BaseController, BuildingType, BuildingDefinition, ResourceManager)"/>
    /// (base, upgradable type, foundation, upgrade running, ownership, fallen base, Factory standing, below the maximum),
    /// then the maximum level's model, the resource system, and the complete MAX price
    /// (BuildingUpgradeRules.TryGetMaxUpgradeCost, less the Gold already paid for single upgrades on this base). There is deliberately NO storage check and no material cost:
    /// MAX is a premium shortcut. Short of Gold only: InsufficientGold; of Economy only: InsufficientEconomy;
    /// of both: InsufficientResources.
    /// </summary>
    public static BuildingUpgradeQuote EvaluateMax(BaseController controller, BuildingType type, BuildingDefinition definition,
        ResourceManager resources)
    {
        BuildingUpgradeQuote quote = Evaluate(controller, type, definition, resources);
        quote.isMax = true;
        quote.exceedsStorage.Clear();
        quote.missing.Clear();
        quote.cost = default;
        if (!BuildingUpgradeRules.HasMaxUpgrade(type) && quote.status != BuildingUpgradeResult.InvalidBase)
        {
            quote.status = BuildingUpgradeResult.NotUpgradable;
            quote.nextLevel = 0;
            return quote;
        }

        switch (quote.status)
        {
            // Base-level refusals and the maximum carry over unchanged.
            case BuildingUpgradeResult.InvalidBase:
            case BuildingUpgradeResult.NotUpgradable:
            case BuildingUpgradeResult.NotInitialised:
            case BuildingUpgradeResult.UpgradeInProgress:
            case BuildingUpgradeResult.NotOwned:
            case BuildingUpgradeResult.BaseDestroyed:
            case BuildingUpgradeResult.BuildingMissing:
            case BuildingUpgradeResult.AtMaximumLevel:
                if (quote.status == BuildingUpgradeResult.AtMaximumLevel) quote.nextLevel = 0;
                else if (quote.currentLevel < quote.maxLevel) quote.nextLevel = quote.maxLevel;
                BuildingUpgradeRules.TryGetMaxUpgradeCost(type, quote.currentLevel, GoldPaidForUpgrades(controller, type), out quote.cost);
                return quote;
        }

        quote.nextLevel = quote.maxLevel;
        BuildingUpgradeRules.TryGetMaxUpgradeCost(type, quote.currentLevel, GoldPaidForUpgrades(controller, type), out quote.cost);
        if (definition == null || definition.Type != type || !definition.HasLevel(quote.maxLevel))
        {
            quote.status = BuildingUpgradeResult.ModelMissing;
            return quote;
        }

        if (resources == null || !resources.IsInitialized) { quote.status = BuildingUpgradeResult.NoResourceSystem; return quote; }
        bool goldShort = false, economyShort = false;
        foreach (KeyValuePair<ResourceType, long> amount in quote.cost.Amounts())
        {
            if (!resources.IsConfigured(amount.Key)) { quote.status = BuildingUpgradeResult.NoResourceSystem; return quote; }
            if (resources.CanSpend(amount.Key, amount.Value)) continue;
            quote.missing.Add(new KeyValuePair<ResourceType, long>(amount.Key, Math.Max(1, amount.Value - quote.Balance(amount.Key))));
            if (amount.Key == ResourceType.Gold) goldShort = true;
            else if (amount.Key == ResourceType.Economy) economyShort = true;
        }

        quote.status = goldShort && economyShort ? BuildingUpgradeResult.InsufficientResources
            : goldShort ? BuildingUpgradeResult.InsufficientGold
            : economyShort ? BuildingUpgradeResult.InsufficientEconomy
            : BuildingUpgradeResult.Available;
        return quote;
    }

    /// <summary>Buys the MAX upgrade of <paramref name="type"/> on the base (project definition, ResourceManager.Instance).</summary>
    public static BuildingUpgradeResult TryUpgradeToMax(BaseController controller, BuildingType type, int expectedCurrentLevel = 0)
    {
        return TryUpgradeToMax(controller, type, ProjectDefinition(type), ResourceManager.Instance, expectedCurrentLevel);
    }

    /// <summary>
    /// The MAX purchase. Economy has no storage capacity, so the ledger cannot take it back (TryAdd refuses resources
    /// without a capacity); the transaction is therefore ordered so Economy is never spent before everything else
    /// has succeeded:
    ///   1. validate completely (EvaluateMax: base, ownership, level below max, complete Gold + Economy price
    ///      affordable, maximum-level model registered) and the optional expected level;
    ///   2. mark the base as upgrading (re-entrant / duplicate purchases refused);
    ///   3. ONE reversible model change straight to the maximum level: a standing model is parked and replaced, an
    ///      empty slot receives the maximum level's model (Stage 3B);
    ///   4. spend Gold (refundable), then Economy last. The single-threaded ledger cannot change between the
    ///      validation and these calls, so they succeed; if one is refused anyway, the Gold already taken is refunded
    ///      and the old model restored (Economy was never taken);
    ///   5. commit: destroy the parked model, store the maximum level, raise BaseBuildingLevels.Changed.
    /// Factory / Refinery storage follows through the placement's BuildingPlacement.Changed (and a recalculation on rollback).
    /// </summary>
    public static BuildingUpgradeResult TryUpgradeToMax(BaseController controller, BuildingType type, BuildingDefinition definition,
        ResourceManager resources, int expectedCurrentLevel = 0)
    {
        BuildingUpgradeQuote quote = EvaluateMax(controller, type, definition, resources);
        if (quote.status == BuildingUpgradeResult.InvalidBase || quote.status == BuildingUpgradeResult.NotUpgradable ||
            quote.status == BuildingUpgradeResult.NotInitialised || quote.status == BuildingUpgradeResult.UpgradeInProgress)
        {
            return quote.status;
        }

        if (expectedCurrentLevel != 0 && expectedCurrentLevel != quote.currentLevel) return BuildingUpgradeResult.LevelChanged;
        if (quote.status != BuildingUpgradeResult.Available) return quote.status;

        BaseBuildingLevels levels = EnsureLevels(controller);
        levels.IsUpgrading = true;
        PendingReplacement pending = null;
        long goldSpent = 0;
        try
        {
            BuildingSlot slot = FindSlot(controller, type);
            if (!TryBeginSetModel(slot, type, definition, quote.maxLevel, out pending, out string error))
            {
                Debug.LogWarning($"MAX {type} of {controller.BaseId} to L{quote.maxLevel} failed; nothing was spent: {error}", controller);
                return BuildingUpgradeResult.ReplacementFailed;
            }

            if (quote.cost.gold > 0)
            {
                if (!MaxSpend(resources, ResourceType.Gold, quote.cost.gold, out ResourceTransactionResult goldResult))
                {
                    pending?.Rollback();
                    Debug.LogWarning($"MAX {type} of {controller.BaseId}: Gold spend refused ({goldResult}); the model was restored, nothing was taken.", controller);
                    return BuildingUpgradeResult.SpendFailed;
                }

                goldSpent = quote.cost.gold;
            }

            if (quote.cost.economy > 0 && !MaxSpend(resources, ResourceType.Economy, quote.cost.economy, out ResourceTransactionResult economyResult))
            {
                RefundGold(resources, goldSpent, controller);
                goldSpent = 0;
                pending?.Rollback();
                Debug.LogWarning($"MAX {type} of {controller.BaseId}: Economy spend refused ({economyResult}); Gold refunded, the model was restored.", controller);
                return BuildingUpgradeResult.SpendFailed;
            }

            goldSpent = 0; // committed
            pending?.Commit();
            levels.SetStoredLevel(type, quote.maxLevel);
            BuildingStatGrants.ApplyMax(controller, type, quote.currentLevel, resources); // Economy / Military, once
            levels.NotifyChanged(type); // still marked upgrading: listeners cannot buy again re-entrantly
            return BuildingUpgradeResult.Upgraded;
        }
        catch (Exception exception)
        {
            RefundGold(resources, goldSpent, controller);
            pending?.Rollback();
            Debug.LogException(exception, controller);
            return BuildingUpgradeResult.ReplacementFailed;
        }
        finally
        {
            levels.IsUpgrading = false;
        }
    }

    private static bool MaxSpend(ResourceManager resources, ResourceType resource, long amount, out ResourceTransactionResult result)
    {
        if (MaxSpendFaultForTests == resource)
        {
            MaxSpendFaultForTests = null;
            result = ResourceTransactionResult.InsufficientBalance;
            return false;
        }

        return resources.TrySpend(resource, amount, out result);
    }

    private static void RefundGold(ResourceManager resources, long gold, Object context)
    {
        if (gold <= 0) return;
        // Gold has a capacity and the amount was just spent, so it always fits again.
        if (resources.Ledger == null || !resources.Ledger.TryAdd(ResourceType.Gold, gold, out ResourceTransactionResult result))
            Debug.LogError($"MAX upgrade refund of {gold} Gold FAILED.", context);
    }

    // ------------------------------------------------------------------ Row 2 Boxes 4-7: group installations (paired wall installations, Repair Cranes)

    /// <summary>
    /// Test hook: makes the model placement of pair slot index n (0 = right, 1 = left) fail once (the second-side
    /// failure / rollback path). -1 = off.
    /// </summary>
    public static int PairSlotFaultIndexForTests = -1;

    /// <summary>
    /// The building's slots on the base in a fixed order: for a paired installation the right then the left wall slot
    /// (WallInstallationLayout slot ids); for the Repair Cranes the right, the left and (Naval / Rail) the service crane slot
    /// of the base type's RepairCraneLayout entry; for every other building its single slot (FindSlot). Missing slots are
    /// left out.
    /// </summary>
    public static List<BuildingSlot> FindSlots(BaseController controller, BuildingType type)
    {
        var result = new List<BuildingSlot>(3);
        if (!BuildingUpgradeRules.IsGroupInstallation(type))
        {
            BuildingSlot single = FindSlot(controller, type);
            if (single != null) result.Add(single);
            return result;
        }

        BaseBuildingState state = controller != null ? controller.GetComponent<BaseBuildingState>() : null;
        if (state == null) return result;
        if (type == BuildingType.RepairCrane)
        {
            RepairCraneLayout.Entry entry = CraneEntry(controller);
            if (entry == null) return result;
            foreach (RepairCraneLayout.Position p in entry.Positions())
            {
                BuildingSlot slot = state.FindSlot(p.slotId);
                if (slot != null && slot.Accepts(type)) result.Add(slot);
            }

            return result;
        }

        foreach (bool right in new[] { true, false })
        {
            BuildingSlot slot = state.FindSlot(WallInstallationLayout.SlotId(type, right));
            if (slot != null && slot.Accepts(type)) result.Add(slot);
        }

        return result;
    }

    /// <summary>
    /// Installations one purchase of <paramref name="type"/> sets on this base: 2 for a paired wall installation; for the
    /// Repair Cranes 2, or 3 on a Naval / Rail base (0 when the base type has no RepairCraneLayout entry); 1 otherwise.
    /// </summary>
    public static int ExpectedSlotCount(BaseController controller, BuildingType type)
    {
        if (type == BuildingType.RepairCrane)
        {
            RepairCraneLayout.Entry entry = CraneEntry(controller);
            return entry != null ? entry.CraneCount : 0;
        }

        return BuildingUpgradeRules.SlotsPerBase(type);
    }

    /// <summary>The base type's Repair Crane layout entry (project ConstructionSettings), or null.</summary>
    public static RepairCraneLayout.Entry CraneEntry(BaseController controller)
    {
        ConstructionSettings settings = ConstructionSettings.Load();
        RepairCraneLayout layout = settings != null ? settings.RepairCraneLayout : null;
        BaseFoundation foundation = controller != null ? controller.GetComponent<BaseFoundation>() : null;
        return layout != null && foundation != null ? layout.ForBaseType(foundation.BaseType) : null;
    }

    /// <summary>The frozen layout position of one Repair Crane slot of this base.</summary>
    public static bool TryGetCranePosition(BaseController controller, BuildingSlot slot, out RepairCraneLayout.Position position)
    {
        position = default;
        RepairCraneLayout.Entry entry = CraneEntry(controller);
        return entry != null && slot != null && entry.TryGet(slot.SlotId, out position);
    }

    /// <summary>True when the slot has its frozen layout position (wall layout for Boxes 4-6, crane layout for Box 7).</summary>
    private static bool HasFrozenPosition(BaseController controller, BuildingSlot slot, BuildingType type) =>
        type == BuildingType.RepairCrane ? TryGetCranePosition(controller, slot, out _) : TryGetWallPosition(controller, slot, out _);

    /// <summary>Level of one installation: its model's level, 0 for an empty slot, -1 for a slot held by another type.</summary>
    private static int InstallationLevel(BuildingSlot slot, BuildingType type)
    {
        if (!slot.IsOccupied) return BuildingUpgradeRules.NotBuiltLevel;
        return slot.Occupant.Type == type ? BuildingUpgradeRules.Sanitize(type, slot.Occupant.BuildingLevel) : -1;
    }

    /// <summary>
    /// The group's level: true when every installation of the group exists and all stand at the same level (all empty =
    /// level 0). False when a slot is missing or the installations differ (PairMismatch); <paramref name="level"/> is then
    /// the lowest one. Pairs (Boxes 4-6) have 2 installations, Repair Cranes 2 or 3 (ExpectedSlotCount).
    /// </summary>
    public static bool TryGetPairLevel(BaseController controller, BuildingType type, out int level)
    {
        level = BuildingUpgradeRules.NotBuiltLevel;
        List<BuildingSlot> slots = FindSlots(controller, type);
        int expected = ExpectedSlotCount(controller, type);
        if (expected <= 0 || slots.Count != expected) return false;
        int min = int.MaxValue, max = int.MinValue;
        foreach (BuildingSlot slot in slots)
        {
            int l = InstallationLevel(slot, type);
            min = Math.Min(min, l);
            max = Math.Max(max, l);
        }

        level = Math.Max(BuildingUpgradeRules.NotBuiltLevel, min);
        return min == max && min >= 0;
    }

    /// <summary>The frozen layout position of one wall slot of this base (plinth data), from the project ConstructionSettings.</summary>
    public static bool TryGetWallPosition(BaseController controller, BuildingSlot slot, out WallInstallationLayout.Position position)
    {
        position = default;
        ConstructionSettings settings = ConstructionSettings.Load();
        WallInstallationLayout layout = settings != null ? settings.WallInstallationLayout : null;
        BaseFoundation foundation = controller != null ? controller.GetComponent<BaseFoundation>() : null;
        WallInstallationLayout.FamilyLayout family = layout != null && foundation != null ? layout.ForBaseType(foundation.BaseType) : null;
        return family != null && slot != null && family.TryGet(slot.SlotId, out position);
    }

    /// <summary>
    /// Read-only quote for a paired installation. Checks, in order: base, both wall slots present with their frozen layout
    /// positions (NotInitialised), an upgrade already running, player ownership, a fallen base, both installations at the
    /// same level (PairMismatch), below the maximum, the next level's model registered, the resource system, then the Gold
    /// price (charged once for the pair) against the storage capacity and the balance.
    /// </summary>
    private static BuildingUpgradeQuote EvaluatePair(BaseController controller, BuildingType type, BuildingDefinition definition,
        ResourceManager resources)
    {
        var quote = new BuildingUpgradeQuote
        {
            type = type,
            currentLevel = BuildingUpgradeRules.NotBuiltLevel,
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
            resources.TryGetBalance(ResourceType.Economy, out quote.economyBalance);
            resources.TryGetCapacity(ResourceType.Concrete, out quote.concreteCapacity);
            resources.TryGetCapacity(ResourceType.Iron, out quote.ironCapacity);
            resources.TryGetCapacity(ResourceType.Aluminium, out quote.aluminiumCapacity);
            resources.TryGetCapacity(ResourceType.Fuel, out quote.fuelCapacity);
        }

        if (controller == null) { quote.status = BuildingUpgradeResult.InvalidBase; return quote; }
        List<BuildingSlot> slots = FindSlots(controller, type);
        int expected = ExpectedSlotCount(controller, type);
        quote.installationCount = expected;
        if (type == BuildingType.RepairCrane)
        {
            RepairCraneLayout.Entry entry = CraneEntry(controller);
            quote.repairService = entry != null ? entry.service : RepairServiceKind.None;
        }

        if (expected <= 0 || slots.Count != expected || !slots.TrueForAll(s => HasFrozenPosition(controller, s, type)))
        {
            quote.status = BuildingUpgradeResult.NotInitialised;
            return quote;
        }

        bool consistent = TryGetPairLevel(controller, type, out int level);
        quote.currentLevel = level;
        quote.hasModel = consistent && level > BuildingUpgradeRules.NotBuiltLevel;
        quote.nextLevel = BuildingUpgradeRules.NextLevel(type, level);
        BuildingUpgradeRules.TryGetUpgradeCost(type, level, out quote.cost);

        if (IsUpgrading(controller)) { quote.status = BuildingUpgradeResult.UpgradeInProgress; return quote; }
        if (!controller.IsPlayerOwned) { quote.status = BuildingUpgradeResult.NotOwned; return quote; }
        BaseFlakDefence defence = BaseConstruction.GetDefence(controller);
        if (defence != null && defence.ConstructedCount <= 0) { quote.status = BuildingUpgradeResult.BaseDestroyed; return quote; }
        if (!consistent) { quote.status = BuildingUpgradeResult.PairMismatch; return quote; }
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

    /// <summary>
    /// The paired transaction (all or nothing, both installations together):
    ///   1. validate (EvaluatePair) and the optional expected level;
    ///   2. mark the base as upgrading (re-entrant or duplicate purchases are refused);
    ///   3. spend the price ONCE for the pair (partial spends are refunded);
    ///   4. set the right, then the left slot's model to the next level (TryBeginSetModel: place into the empty slot, or
    ///      replace the standing model in place), and ensure each side's mounting plinth where the frozen layout requires
    ///      one (created only if missing, so upgrades never duplicate it; the model is never altered);
    ///   5. on any failure: roll back every model change in reverse order, remove the plinths this purchase created,
    ///      refund the complete price;
    ///   6. commit both, store the level once and raise BaseBuildingLevels.Changed once.
    /// </summary>
    private static BuildingUpgradeResult TryUpgradePair(BaseController controller, BuildingType type, BuildingDefinition definition,
        ResourceManager resources, int expectedCurrentLevel)
    {
        BuildingUpgradeQuote quote = EvaluatePair(controller, type, definition, resources);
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
        var pending = new List<PendingReplacement>(2);
        var createdPlinths = new List<GameObject>(2);
        try
        {
            foreach (KeyValuePair<ResourceType, long> amount in quote.cost.Amounts())
            {
                if (!resources.TrySpend(amount.Key, amount.Value, out ResourceTransactionResult spendResult))
                {
                    Refund(resources, spent, controller);
                    spent.Clear();
                    Debug.LogWarning($"{type} pair purchase on {controller.BaseId}: {amount.Key} spend refused ({spendResult}); nothing was taken.", controller);
                    return BuildingUpgradeResult.SpendFailed;
                }

                spent.Add(amount);
            }

            List<BuildingSlot> slots = FindSlots(controller, type);
            Material wallMaterial = null;
            for (int i = 0; i < slots.Count; i++)
            {
                if (PairSlotFaultIndexForTests == i)
                {
                    PairSlotFaultIndexForTests = -1;
                    ReplacementFaultForTests = true;
                }

                string error = null;
                bool ok = TryBeginSetModel(slots[i], type, definition, quote.nextLevel, out PendingReplacement step, out error);
                if (ok) pending.Add(step);
                // Box 7: seat each new crane on the terrain / foundation, or on the water (Naval dock crane).
                if (ok && type == BuildingType.RepairCrane && TryGetCranePosition(controller, slots[i], out RepairCraneLayout.Position crane))
                    RepairCraneSeating.Seat(controller, slots[i], crane);
                if (ok && type != BuildingType.RepairCrane && TryGetWallPosition(controller, slots[i], out WallInstallationLayout.Position position) && position.HasPlinth)
                {
                    if (wallMaterial == null) wallMaterial = WallInstallationPlinth.FindWallMaterial(controller.transform);
                    GameObject plinth = WallInstallationPlinth.Ensure(slots[i], position, wallMaterial, out bool created);
                    if (created) createdPlinths.Add(plinth);
                    if (plinth == null) { ok = false; error = "mounting plinth could not be created"; }
                }

                if (!ok)
                {
                    RollbackPair(pending, createdPlinths);
                    Refund(resources, spent, controller);
                    spent.Clear();
                    Debug.LogWarning($"{type} pair purchase on {controller.BaseId} to L{quote.nextLevel} failed at {slots[i].SlotId} and was rolled back on both sides (refunded): {error}", controller);
                    return BuildingUpgradeResult.ReplacementFailed;
                }
            }

            spent.Clear(); // committed
            foreach (PendingReplacement step in pending) step.Commit();
            levels.SetStoredLevel(type, quote.nextLevel);
            levels.NotifyChanged(type); // still marked upgrading: listeners cannot buy again re-entrantly
            return BuildingUpgradeResult.Upgraded;
        }
        catch (Exception exception)
        {
            RollbackPair(pending, createdPlinths);
            if (spent.Count > 0) Refund(resources, spent, controller);
            Debug.LogException(exception, controller);
            return BuildingUpgradeResult.ReplacementFailed;
        }
        finally
        {
            ReplacementFaultForTests = false;
            levels.IsUpgrading = false;
        }
    }

    /// <summary>Undoes a partial pair purchase: model changes in reverse order, then the plinths it created.</summary>
    private static void RollbackPair(List<PendingReplacement> pending, List<GameObject> createdPlinths)
    {
        for (int i = pending.Count - 1; i >= 0; i--) pending[i].Rollback();
        pending.Clear();
        for (int i = createdPlinths.Count - 1; i >= 0; i--) WallInstallationPlinth.Remove(createdPlinths[i]);
        createdPlinths.Clear();
    }

    /// <summary>
    /// The pair's invariant: both slots present, both installations at the same level, each standing model the level's
    /// registered model with no duplicates, and exactly one plinth under each standing installation whose layout position
    /// requires one (none elsewhere).
    /// </summary>
    private static bool IsPairInSync(BaseController controller, BuildingType type)
    {
        List<BuildingSlot> slots = FindSlots(controller, type);
        if (slots.Count != ExpectedSlotCount(controller, type) || !TryGetPairLevel(controller, type, out int level)) return false;
        foreach (BuildingSlot slot in slots)
        {
            if (slot.GetComponentsInChildren<BuildingInstance>(true).Length > (slot.IsOccupied ? 1 : 0)) return false;
            int plinths = 0;
            foreach (Transform child in slot.transform) if (child.name == WallInstallationPlinth.ObjectName) plinths++;
            bool needsPlinth = type != BuildingType.RepairCrane &&
                               TryGetWallPosition(controller, slot, out WallInstallationLayout.Position position) && position.HasPlinth;
            if (level == BuildingUpgradeRules.NotBuiltLevel)
            {
                if (slot.IsOccupied || plinths > (needsPlinth ? 1 : 0)) return false;
                continue;
            }

            BuildingInstance model = slot.Occupant;
            GameObject expected = model.Definition != null ? model.Definition.GetPrefab(model.BuildingLevel) : null;
            if (!model.gameObject.activeSelf || expected == null || model.name != expected.name) return false;
            if (plinths != (needsPlinth ? 1 : 0)) return false;
        }

        return true;
    }
}
