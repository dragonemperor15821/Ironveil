/// <summary>
/// Shared combat rules for every unit type (no unit-specific behaviour here).
///
/// Hostility (user decision 2026-12-03): a unit engages only UNITS of a different owner that is neither NEUTRAL nor
/// allied. Alliances use the existing seam (RepairCraneService.Alliances, IAllianceRelations): while it is null no
/// owner is allied with another. Bases are not targets yet.
///
/// Damage: armour is the unit's hit points, so a hit subtracts the attacker's full firepower (no reduction).
/// </summary>
public static class UnitCombatRules
{
    public static bool IsHostile(string ownerA, string ownerB)
    {
        if (string.IsNullOrEmpty(ownerA) || string.IsNullOrEmpty(ownerB)) return false;
        if (ownerA == ownerB) return false;
        if (ownerA == BaseController.NeutralOwnerId || ownerB == BaseController.NeutralOwnerId) return false;
        IAllianceRelations alliances = RepairCraneService.Alliances;
        return alliances == null || !alliances.AreAllied(ownerA, ownerB);
    }

    /// <summary>Damage dealt by one attack of <paramref name="firepower"/> on a target (armour = hit points: no reduction).</summary>
    public static float DamagePerHit(float firepower) => firepower > 0f ? firepower : 0f;

    /// <summary>SC units to Unity units, with the same provisional factor as the Flak ranges.</summary>
    public static float ScToUnity(float sc) => sc * FlakRangeTable.ProvisionalScToUnity;
}
