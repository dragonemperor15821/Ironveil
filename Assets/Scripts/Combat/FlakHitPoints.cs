/// <summary>
/// Combat Phase 1 (2026-12-09): the single source of Flak MAXIMUM HIT POINTS per Flak level. Nothing else in the project
/// may hard-code these values (same rule as FlakUpgradeRules for prices).
///
/// Official specification (user, corrected 2026-12-09; four levels, FlakUpgradeRules.MaxLevel = 4):
///   L1   2,500,000 HP
///   L2   3,200,000 HP
///   L3   4,200,000 HP
///   L4   5,276,250 HP   (the maximum level, the L6 Base Turret model; the historical Howitzer benchmark:
///                        50 Howitzers x 3,750 DPS = 187,500 combined DPS, 5,276,250 calculated damage against a Flak)
///
/// HP belongs to each Flak (FlakHealth); a level change (upgrade) replaces the Flak object, so the new Flak starts at
/// the new level's maximum. A level outside L1..L4 has no HP: <see cref="TryGetMaxHitPoints"/> returns false and such
/// a Flak cannot take damage or be targeted (FlakHealth.CanBeAttacked).
/// </summary>
public static class FlakHitPoints
{
    public const float L1 = 2_500_000f;
    public const float L2 = 3_200_000f;
    public const float L3 = 4_200_000f;
    public const float L4 = 5_276_250f;

    /// <summary>The maximum HP of a Flak of <paramref name="level"/>; false when the level is not L1..L4.</summary>
    public static bool TryGetMaxHitPoints(int level, out float maxHitPoints)
    {
        switch (level)
        {
            case 1: maxHitPoints = L1; return true;
            case 2: maxHitPoints = L2; return true;
            case 3: maxHitPoints = L3; return true;
            case 4: maxHitPoints = L4; return true;
            default:
                maxHitPoints = 0f;
                return false;
        }
    }

    /// <summary>True when the level has a specified HP (L1..L4).</summary>
    public static bool IsResolved(int level) => TryGetMaxHitPoints(level, out _);
}
