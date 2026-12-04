using System;
using Ironveil.Economy;
using UnityEngine;

/// <summary>
/// Refinement phase 2 (2026-12-02): the Economy and Military gained by building upgrades, credited to the player's
/// ledger once per purchased level (the single source of truth the HUD shows):
///   Power Plant       +100 Economy  per level gained (L1 -> L2 = +100; MAX L1 -> L10 = +900)
///   Military Central  +100 Military per level gained
///   Military Office   +500 Military per level gained (the free L1 construction counts: 0 -> 1 = +500)
///
/// Called by BuildingUpgrades only after an upgrade has been committed (price spent, model placed, level stored), with
/// the level before and after, so one purchase is credited exactly once and a refused or rolled-back purchase credits
/// nothing. Economy and Military have no storage capacity, so the credit uses the ledger's above-capacity add.
/// Credits are not revoked when a base is later lost (they were earned by the purchase).
/// </summary>
public static class BuildingStatGrants
{
    public const long PowerPlantEconomyPerLevel = 100;
    public const long MilitaryCentralMilitaryPerLevel = 100;
    public const long MilitaryOfficeMilitaryPerLevel = 500;

    /// <summary>The resource and amount ONE level of <paramref name="type"/> grants; false for every other building.</summary>
    public static bool TryGetPerLevel(BuildingType type, out ResourceType resource, out long amount)
    {
        switch (type)
        {
            case BuildingType.PowerPlant: resource = ResourceType.Economy; amount = PowerPlantEconomyPerLevel; return true;
            case BuildingType.MilitaryCentral: resource = ResourceType.Military; amount = MilitaryCentralMilitaryPerLevel; return true;
            case BuildingType.MilitaryOffice: resource = ResourceType.Military; amount = MilitaryOfficeMilitaryPerLevel; return true;
            default: resource = default; amount = 0; return false;
        }
    }

    /// <summary>Amount granted for an upgrade from <paramref name="fromLevel"/> to <paramref name="toLevel"/> (0 when none).</summary>
    public static long AmountFor(BuildingType type, int fromLevel, int toLevel)
    {
        if (!TryGetPerLevel(type, out _, out long perLevel)) return 0;
        int gained = Math.Max(0, toLevel - Math.Max(0, fromLevel));
        return perLevel * gained;
    }

    /// <summary>Credits the grant for a committed upgrade. Returns the amount credited (0 when none or refused).</summary>
    public static long Apply(BaseController controller, BuildingType type, int fromLevel, int toLevel, ResourceManager resources)
    {
        if (!TryGetPerLevel(type, out ResourceType resource, out _)) return 0;
        long amount = AmountFor(type, fromLevel, toLevel);
        if (amount <= 0 || resources == null || resources.Ledger == null) return 0;
        if (!resources.Ledger.TryAddAboveCapacity(resource, amount, out ResourceTransactionResult result))
        {
            Debug.LogWarning($"{type} L{fromLevel} -> L{toLevel} on {(controller != null ? controller.BaseId : "?")}: {amount} {resource} could not be credited ({result}).", controller);
            return 0;
        }

        return amount;
    }
}
