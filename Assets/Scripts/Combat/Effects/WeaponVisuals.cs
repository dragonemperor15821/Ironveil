using UnityEngine;

/// <summary>
/// Combat Visuals Stage 2 (2026-12-09): what kind of weapon a troop fires, for PRESENTATION only. Nothing here changes
/// damage, reload, range or targeting (UnitDefinition stays authoritative); it picks the muzzle flash, projectile speed
/// and trajectory, tracer, impact and barrel layout. Values are serialized nowhere; append only.
/// </summary>
public enum WeaponVisualClass
{
    /// <summary>Tank main gun: muzzle flash, recoil, fast flat shell with a short tracer.</summary>
    TankCannon = 0,
    /// <summary>Tank-destroyer gun: heavier flash and smoke, faster and brighter shell.</summary>
    TankDestroyerGun = 1,
    /// <summary>Artillery: barrel elevation, big flash and smoke, slow BALLISTIC shell, large ground explosion.</summary>
    Artillery = 2,
    /// <summary>Rocket artillery: ballistic salvo of rockets with smoke trails.</summary>
    RocketArtillery = 3,
    /// <summary>Machine gun: rapid tracer rounds and small flashes. No current troop uses it (none has a machine gun as its weapon).</summary>
    MachineGun = 4,
    /// <summary>Light autocannon: rapid successive small shells.</summary>
    Autocannon = 5,
    /// <summary>Anti-aircraft autocannon(s): rapid successive tracers, alternating barrels.</summary>
    AntiAirAutocannon = 6,
    /// <summary>Base Flak gun (reserved for the Flak firing stage; not used by troops).</summary>
    FlakGun = 7,
    /// <summary>An aircraft's guns against another aircraft: shown as two lines (AircraftEffects), not as projectiles.</summary>
    AircraftGuns = 8,
    /// <summary>Small silver bomb of an aircraft.</summary>
    SmallBomb = 9,
    /// <summary>Large silver bomb (Ho 229).</summary>
    LargeBomb = 10,
}

/// <summary>Presentation values of one weapon (world units / seconds). Immutable value type.</summary>
public struct WeaponVisualProfile
{
    public WeaponVisualClass visualClass;
    /// <summary>Projectile speed along its path, world units per second.</summary>
    public float projectileSpeed;
    /// <summary>Apex height of a ballistic arc as a fraction of the horizontal distance (0 = flat shot).</summary>
    public float arcFraction;
    /// <summary>Visible streak length of the projectile (world).</summary>
    public float streakLength;
    public float streakWidth;
    public Color tracerColour;
    public float muzzleFlashSize;
    /// <summary>Size of the muzzle smoke puff (0 = none).</summary>
    public float muzzleSmokeSize;
    public float impactSize;
    /// <summary>Rounds shown per shot (the first carries the shot's damage, the others are visual only). 1 = single.</summary>
    public int roundsPerShot;
    /// <summary>Seconds between the rounds of one shot.</summary>
    public float roundInterval;
    /// <summary>Barrel grid (columns across, rows up) and its span as fractions of the gun mesh's width / height.</summary>
    public int barrelColumns, barrelRows;
    public float barrelSpanX, barrelSpanY;
    /// <summary>Rocket: emits a smoke trail along its path.</summary>
    public bool smokeTrail;

    /// <summary>Bomb: drawn as a falling bomb of this length (world) instead of a streak; 0 = not a bomb.</summary>
    public float bombLength;
    /// <summary>Bomb: seconds it falls, whatever the distance (projectileSpeed is not used).</summary>
    public float fallSeconds;

    public bool IsBomb => bombLength > 0f;
    public bool IsBallistic => arcFraction > 0f;

    /// <summary>Launch elevation (degrees) of the ballistic arc over level ground: atan(4 h / d) with h = arcFraction x d, so atan(4 arcFraction).</summary>
    public float LaunchElevationDegrees => arcFraction > 0f ? Mathf.Atan(4f * arcFraction) * Mathf.Rad2Deg : 0f;
}

/// <summary>
/// Central table: troop (UnitDefinition.unitId) -> weapon presentation. Classification follows each troop's
/// description and class (decided 2026-12-09, recommendation 10): tank guns, tank-destroyer guns, artillery, rocket
/// artillery, anti-air autocannons. Multi-barrel weapons get a barrel grid so successive rounds leave different barrels.
/// A unit not listed falls back by its unitClass (never a failure: presentation only).
/// </summary>
public static class WeaponVisuals
{
    public static WeaponVisualProfile For(UnitDefinition def)
    {
        if (def == null) return Profile(WeaponVisualClass.TankCannon);
        switch (def.unitId)
        {
            // Self-propelled and towed artillery (fixed guns, ballistic).
            case "wespe": return Scaled(Profile(WeaponVisualClass.Artillery), 0.85f);
            case "m7priest": return Profile(WeaponVisualClass.Artillery);
            case "gpf194": return Scaled(Profile(WeaponVisualClass.Artillery), 1.25f);
            case "karlgeraet": { var p = Scaled(Profile(WeaponVisualClass.Artillery), 1.8f); p.projectileSpeed = 9f; p.arcFraction = 0.3f; return p; }
            case "m40gmc": return Scaled(Profile(WeaponVisualClass.Artillery), 1.2f); // 155 mm gun (Anti-Boat)
            // Rocket artillery.
            case "katyusha": { var p = Profile(WeaponVisualClass.RocketArtillery); p.roundsPerShot = 8; p.barrelColumns = 4; p.barrelRows = 2; p.barrelSpanX = 0.7f; p.barrelSpanY = 0.25f; return p; }
            case "panzerwerfer42": { var p = Profile(WeaponVisualClass.RocketArtillery); p.roundsPerShot = 6; p.barrelColumns = 3; p.barrelRows = 2; p.barrelSpanX = 0.6f; p.barrelSpanY = 0.45f; return p; }
            // Anti-air autocannons.
            case "wirbelwind": { var p = Profile(WeaponVisualClass.AntiAirAutocannon); p.roundsPerShot = 4; p.barrelColumns = 2; p.barrelRows = 2; p.barrelSpanX = 0.45f; p.barrelSpanY = 0.35f; return p; }
            case "type98aa": { var p = Profile(WeaponVisualClass.AntiAirAutocannon); p.roundsPerShot = 2; p.barrelColumns = 2; p.barrelRows = 1; p.barrelSpanX = 0.45f; return p; }
            case "ostwind": { var p = Scaled(Profile(WeaponVisualClass.AntiAirAutocannon), 1.3f); p.roundsPerShot = 2; p.roundInterval = 0.12f; return p; }
            // Tank destroyers (the T28 is a super-heavy casemate tank destroyer).
            case "jagdpanzer4":
            case "m10wolverine":
            case "m18hellcat": return Profile(WeaponVisualClass.TankDestroyerGun);
            case "jagdtiger":
            case "t28": return Scaled(Profile(WeaponVisualClass.TankDestroyerGun), 1.3f);
            // Heavy and super-heavy tank guns.
            case "kingtiger":
            case "tiger1":
            case "churchill4": return Scaled(Profile(WeaponVisualClass.TankCannon), 1.2f);
            case "maus": return Scaled(Profile(WeaponVisualClass.TankCannon), 1.45f);
            // Light gun carrier.
            case "breda501": return Scaled(Profile(WeaponVisualClass.TankCannon), 0.75f);
        }

        if (def.IsAirborne) return Profile(WeaponVisualClass.Autocannon);
        switch (def.unitClass)
        {
            case "Artillery": return Profile(WeaponVisualClass.Artillery);
            case "Medium Anti-Air": return Profile(WeaponVisualClass.AntiAirAutocannon);
            case "Tank Destroyers":
            case "Super Heavy Tank Destroyers": return Profile(WeaponVisualClass.TankDestroyerGun);
            default: return Profile(WeaponVisualClass.TankCannon);
        }
    }

    /// <summary>Base values of a class.</summary>
    public static WeaponVisualProfile Profile(WeaponVisualClass c)
    {
        var p = new WeaponVisualProfile
        {
            visualClass = c,
            roundsPerShot = 1,
            roundInterval = 0.08f,
            barrelColumns = 1,
            barrelRows = 1,
        };
        switch (c)
        {
            case WeaponVisualClass.TankCannon:
                p.projectileSpeed = 42f; p.streakLength = 0.8f; p.streakWidth = 0.045f;
                p.tracerColour = new Color(1f, 0.78f, 0.38f, 1f);
                p.muzzleFlashSize = 0.32f; p.muzzleSmokeSize = 0.22f; p.impactSize = 0.32f;
                break;
            case WeaponVisualClass.TankDestroyerGun:
                p.projectileSpeed = 58f; p.streakLength = 1.1f; p.streakWidth = 0.055f;
                p.tracerColour = new Color(1f, 0.86f, 0.5f, 1f);
                p.muzzleFlashSize = 0.42f; p.muzzleSmokeSize = 0.3f; p.impactSize = 0.38f;
                break;
            case WeaponVisualClass.Artillery:
                p.projectileSpeed = 13f; p.arcFraction = 0.25f; p.streakLength = 0.35f; p.streakWidth = 0.06f;
                p.tracerColour = new Color(1f, 0.6f, 0.25f, 1f);
                p.muzzleFlashSize = 0.55f; p.muzzleSmokeSize = 0.5f; p.impactSize = 0.7f;
                break;
            case WeaponVisualClass.RocketArtillery:
                p.projectileSpeed = 11f; p.arcFraction = 0.2f; p.streakLength = 0.3f; p.streakWidth = 0.05f;
                p.tracerColour = new Color(1f, 0.55f, 0.2f, 1f);
                p.muzzleFlashSize = 0.3f; p.muzzleSmokeSize = 0.35f; p.impactSize = 0.45f;
                p.roundInterval = 0.11f; p.smokeTrail = true;
                break;
            case WeaponVisualClass.MachineGun:
                p.projectileSpeed = 55f; p.streakLength = 0.5f; p.streakWidth = 0.02f;
                p.tracerColour = new Color(1f, 0.9f, 0.45f, 1f);
                p.muzzleFlashSize = 0.12f; p.impactSize = 0.1f; p.roundsPerShot = 5; p.roundInterval = 0.06f;
                break;
            case WeaponVisualClass.Autocannon:
                p.projectileSpeed = 50f; p.streakLength = 0.55f; p.streakWidth = 0.03f;
                p.tracerColour = new Color(1f, 0.82f, 0.4f, 1f);
                p.muzzleFlashSize = 0.18f; p.impactSize = 0.16f; p.roundsPerShot = 3; p.roundInterval = 0.07f;
                break;
            case WeaponVisualClass.AntiAirAutocannon:
                p.projectileSpeed = 52f; p.streakLength = 0.6f; p.streakWidth = 0.03f;
                p.tracerColour = new Color(1f, 0.55f, 0.3f, 1f);
                p.muzzleFlashSize = 0.2f; p.muzzleSmokeSize = 0.08f; p.impactSize = 0.18f; p.roundInterval = 0.06f;
                break;
            case WeaponVisualClass.FlakGun:
                p.projectileSpeed = 40f; p.streakLength = 0.7f; p.streakWidth = 0.05f;
                p.tracerColour = new Color(1f, 0.7f, 0.35f, 1f);
                p.muzzleFlashSize = 0.4f; p.muzzleSmokeSize = 0.25f; p.impactSize = 0.35f;
                break;
            case WeaponVisualClass.AircraftGuns:
                p.projectileSpeed = 50f; p.muzzleFlashSize = 0.18f; p.impactSize = 0.16f; // no streak: the lines show it
                break;
            case WeaponVisualClass.SmallBomb:
                p.bombLength = AircraftVisuals.SmallBombLength; p.fallSeconds = AircraftVisuals.SmallFallSeconds; p.impactSize = 0.36f;
                break;
            case WeaponVisualClass.LargeBomb:
                p.bombLength = AircraftVisuals.LargeBombLength; p.fallSeconds = AircraftVisuals.LargeFallSeconds; p.impactSize = 0.95f;
                break;
        }

        return p;
    }

    /// <summary>Scales the visual sizes (flash, smoke, impact, streak width) of a profile.</summary>
    public static WeaponVisualProfile Scaled(WeaponVisualProfile p, float k)
    {
        p.muzzleFlashSize *= k;
        p.muzzleSmokeSize *= k;
        p.impactSize *= k;
        p.streakWidth *= k;
        return p;
    }
}
