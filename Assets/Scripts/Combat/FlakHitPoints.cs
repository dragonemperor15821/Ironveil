/// <summary>
/// Combat Phase 1 (2026-12-09): the single source of Flak MAXIMUM HIT POINTS per Flak level. Nothing else in the project
/// may hard-code these values (same rule as FlakUpgradeRules for prices).
///
/// Official specification (user, 2026-12-09):
///   L1   2,500,000 HP
///   L2   3,750,000 HP
///   L3   5,276,250 HP   (the historical Howitzer benchmark: 50 Howitzers x 3,750 DPS = 187,500 combined DPS,
///                        5,276,250 calculated damage against a Flak; retained for the highest specified level only)
///
/// L4 (the L6 Base Turret model, FlakUpgradeRules.MaxLevel = 4) has NO specified HP. It is UNRESOLVED, not a
/// placeholder: <see cref="TryGetMaxHitPoints"/> returns false, and a Flak whose HP is unresolved cannot take damage or
/// be targeted (FlakHealth.CanBeAttacked). Reported for a decision.
///
/// HP belongs to each Flak (FlakHealth); a level change (upgrade) replaces the Flak object, so the new Flak starts at
/// the new level's maximum.
/// </summary>
public static class FlakHitPoints
{
    public const float L1 = 2_500_000f;
    public const float L2 = 3_750_000f;
    public const float L3 = 5_276_250f;

    /// <summary>Maximum HP of L4; <c>null</c> = not specified (unresolved).</summary>
    public static readonly float? L4 = null;

    /// <summary>The maximum HP of a Flak of <paramref name="level"/>; false when the level is invalid or its HP unresolved.</summary>
    public static bool TryGetMaxHitPoints(int level, out float maxHitPoints)
    {
        switch (level)
        {
            case 1: maxHitPoints = L1; return true;
            case 2: maxHitPoints = L2; return true;
            case 3: maxHitPoints = L3; return true;
            case 4:
                maxHitPoints = L4 ?? 0f;
                return L4.HasValue && L4.Value > 0f;
            default:
                maxHitPoints = 0f;
                return false;
        }
    }

    /// <summary>True when the level's HP is specified.</summary>
    public static bool IsResolved(int level) => TryGetMaxHitPoints(level, out _);
}
