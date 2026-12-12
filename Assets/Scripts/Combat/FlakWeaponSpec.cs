/// <summary>
/// FLAK WEAPON SPECIFICATION - approved initial gameplay values (2026-12-11, "Profile A" damage with a 0.5 s reload),
/// subject to testing and future balance review. The single source of these numbers in code; never change them
/// without approval.
///
///   damage per shot   L1 20, L2 30, L3 30, L4 200 (one direct hit = one damage event, on impact; no class
///                     multipliers, no falloff, no splash)
///   reload            0.5 s per Flak per shot, every level (one barrel per shot, barrels in turn)
///   projectile speed  40 world units per second (straight, locked to its target)
///   turret traverse   120 deg/s;  barrel elevation 60 deg/s;  aim tolerance 0.5 deg
///   target scan       every 0.25 s per base (staggered between bases); "attacking" window 5 s
///
/// Range bands are NOT here: they are the approved FlakLevelRanges (L1 8-10, L2 10-12, L3 12-14, L4 14-16 since 2026-12-12; 3D from the base centre).
/// </summary>
public static class FlakWeaponSpec
{
    public const float ReloadSeconds = 0.5f;
    public const float ProjectileSpeed = 40f;
    public const float TraverseDegreesPerSecond = 120f;
    public const float ElevationDegreesPerSecond = 60f;
    public const float AimToleranceDegrees = 0.5f;
    public const float ScanSeconds = 0.25f;
    public const float AttackerWindowSeconds = 5f;

    // Index 0 = Flak L1.
    private static readonly float[] DamagePerShot = { 20f, 30f, 30f, 200f };

    /// <summary>Damage of one shot of a Flak of <paramref name="flakLevel"/>; false outside L1..L4.</summary>
    public static bool TryGetDamage(int flakLevel, out float damage)
    {
        damage = 0f;
        if (flakLevel < 1 || flakLevel > DamagePerShot.Length) return false;
        damage = DamagePerShot[flakLevel - 1];
        return true;
    }

    /// <summary>Seconds between two shots of one Flak (every level).</summary>
    public static float ReloadFor(int flakLevel) => ReloadSeconds;
}
