/// <summary>
/// Shared combat rules for every unit type (no unit-specific behaviour here).
///
/// Hostility (user decision 2026-12-03): a unit engages only UNITS of a different owner that is neither NEUTRAL nor
/// allied. Alliances use the existing seam (RepairCraneService.Alliances, IAllianceRelations): while it is null no
/// owner is allied with another. A base's Flaks are hostile when the BASE's owner is (Combat Phase 1).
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

    /// <summary>
    /// True when two owners are on the same side: the same owner, or allied through the alliance seam. NEUTRAL is nobody's
    /// friend (not even another neutral's), and "not hostile" alone is never enough.
    /// </summary>
    public static bool IsFriendly(string ownerA, string ownerB)
    {
        if (ownerA == BaseController.NeutralOwnerId || ownerB == BaseController.NeutralOwnerId) return false;
        return RepairCraneService.ResolveRelation(ownerA, ownerB) != RepairRelation.Other;
    }

    /// <summary>Damage dealt by one attack of <paramref name="firepower"/> on a target (armour = hit points: no reduction).</summary>
    public static float DamagePerHit(float firepower) => firepower > 0f ? firepower : 0f;

    /// <summary>
    /// Firepower of one shot for a per-shot range (Row 5 heavy tanks, 2026-12-07): uniformly between
    /// <paramref name="min"/> and <paramref name="max"/> (both inclusive in practice), drawn from <paramref name="rng"/>.
    /// A fixed firepower (max not above min) is returned unchanged, without drawing, so every existing troop deals
    /// exactly what it did before.
    /// </summary>
    public static float RollFirepower(float min, float max, System.Random rng)
    {
        if (!(max > min) || rng == null) return min;
        return min + (float)rng.NextDouble() * (max - min);
    }

    /// <summary>
    /// Combat Phase 1 (2026-12-09): damage of one shot against a base's Flak = the troop's EXISTING "firepower vs base"
    /// (UnitDefinition.firepowerVsBase), fixed per shot (no Row 5 roll, no Row 7 effective split: those are ground-troop
    /// rules). 0 - the troop never damages Flaks - when the value is unresolved, zero (Anti-Rail / Anti-Boat specialists,
    /// anti-air troops) or the unit is a support vehicle. No value is invented or multiplied here.
    /// </summary>
    public static float FirepowerAgainstBase(UnitDefinition d) =>
        d != null && !d.IsSupportVehicle && d.IsResolved(UnitSpecField.FirepowerVsBase) && d.firepowerVsBase > 0f ? d.firepowerVsBase : 0f;

    /// <summary>True when the troop can attack Flaks: a resolved positive firepower vs base and a confirmed reload (CanFire).</summary>
    public static bool CanAttackBases(UnitDefinition d) => FirepowerAgainstBase(d) > 0f && d.CanFire;

    /// <summary>
    /// Fix 8 (2026-12-18): no troop fires NORMALLY beyond the firing range of an L1 base, whatever its own weapon range
    /// (SC units; the outer end of the Flak L1 band, 10). Special engagements are exempt: UnitDefinition.HasSpecialRangeAgainst.
    /// </summary>
    public static readonly float NormalFiringRangeLimitSC = FlakLevelRanges.GetRangeSC(1).Maximum;

    /// <summary>SC units to Unity units, with the same provisional factor as the Flak ranges.</summary>
    public static float ScToUnity(float sc) => sc * FlakRangeTable.ProvisionalScToUnity;
}
