/// <summary>
/// Combat Phase 1 (2026-12-09): the single source of Flak MAXIMUM HIT POINTS per Flak level. Nothing else in the project
/// may hard-code these values (same rule as FlakUpgradeRules for prices).
///
/// REBALANCED 2026-12-12 (user correction pass; the earlier 2,500,000 / 3,200,000 / 4,200,000 / 5,276,250 are retired).
/// Durability is derived from the full Wespe group, never from a changed Wespe:
///
///   Full-group DPS vs a base   = pieces x firepower vs base / reload
///                              = 27 (Wespe groupSize) x 100 (firepowerVsBase) / 5 s (reloadSeconds) = 540 per second
///                              (UnitCombatRules.DamagePerHit and FlakHealth.TakeDamage apply no modifier)
///   Total base durability      = 540 x target survival time   (L1 20 s, L2 25 s, L3 30 s, L4 35 s)
///                              = 10,800 / 13,500 / 16,200 / 18,900
///   Per Flak                   = total / <see cref="ReferenceFlaksPerBase"/> (an NPC base has 2 Flaks:
///                                InitialBuildingConfig construction orders 1-2)
///
///   L1   5,400 HP     L2   6,750 HP     L3   8,100 HP     L4   9,450 HP
///
/// HP belongs to each Flak (FlakHealth); a base's durability is the sum over its Flaks, so a base with more Flaks than
/// the reference is proportionally tougher. A level change (upgrade) replaces the Flak object, so the new Flak starts at
/// the new level's maximum. A level outside L1..L4 has no HP: <see cref="TryGetMaxHitPoints"/> returns false and such
/// a Flak cannot take damage or be targeted (FlakHealth.CanBeAttacked).
/// </summary>
public static class FlakHitPoints
{
    /// <summary>Pieces in a full Wespe group (Wespe.asset groupSize).</summary>
    public const int ReferenceGroupPieces = 27;
    /// <summary>Wespe firepower vs base per shot (Wespe.asset firepowerVsBase).</summary>
    public const float ReferenceFirepowerVsBase = 100f;
    /// <summary>Wespe reload between shots, seconds (Wespe.asset reloadSeconds).</summary>
    public const float ReferenceReloadSeconds = 5f;
    /// <summary>Active Flaks on the reference (NPC) base the target durability is spread over.</summary>
    public const int ReferenceFlaksPerBase = 2;
    /// <summary>Full Wespe group DPS against a base: 27 x 100 / 5 = 540.</summary>
    public const float ReferenceGroupDps = ReferenceGroupPieces * ReferenceFirepowerVsBase / ReferenceReloadSeconds;

    /// <summary>Target survival time of a reference base against the full Wespe group, per Flak level (index 0 = L1).</summary>
    public static readonly float[] TargetSurvivalSeconds = { 20f, 25f, 30f, 35f };

    public const float L1 = 5_400f;
    public const float L2 = 6_750f;
    public const float L3 = 8_100f;
    public const float L4 = 9_450f;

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

    /// <summary>Durability of a reference base (all its Flaks) at <paramref name="level"/>: HP x ReferenceFlaksPerBase.</summary>
    public static float ReferenceBaseHitPoints(int level) => TryGetMaxHitPoints(level, out float hp) ? hp * ReferenceFlaksPerBase : 0f;
}
