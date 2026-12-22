using System;
using System.Collections.Generic;
using Ironveil.Economy;
using UnityEngine;

/// <summary>One production cost entry (resource, amount).</summary>
[Serializable]
public struct UnitCost
{
    public ResourceType resource;
    [Min(0)] public long amount;

    public UnitCost(ResourceType resource, long amount)
    {
        this.resource = resource;
        this.amount = amount;
    }
}

/// <summary>
/// Specification fields of a troop that may still be UNRESOLVED (not supplied by the design). An unresolved field holds
/// no placeholder value: its number is 0 and every system that would need it refuses to use it (see
/// <see cref="UnitDefinition.unresolvedSpecs"/>). Values are serialized as flags; append only.
/// </summary>
[Flags]
public enum UnitSpecField
{
    None = 0,
    /// <summary>Every resource cost (Iron, Aluminium, MP, Fuel, ...).</summary>
    Costs = 1 << 0,
    ProductionTime = 1 << 1,
    FirepowerVsTroops = 1 << 2,
    FirepowerVsBase = 1 << 3,
    Armour = 1 << 4,
    WeaponRange = 1 << 5,
    SightRange = 1 << 6,
    Speed = 1 << 7,
    Reload = 1 << 8,
    GroupSize = 1 << 9,
    /// <summary>Firepower vs helicopters (anti-air weapons).</summary>
    FirepowerVsHelicopters = 1 << 10,
    /// <summary>Firepower vs aircraft (anti-air weapons).</summary>
    FirepowerVsAircraft = 1 << 11,
    /// <summary>Firepower vs railway vehicles / trains (Anti-Rail weapons, 2026-12-09).</summary>
    FirepowerVsRail = 1 << 12,
    /// <summary>Firepower vs naval ships and boats (Anti-Boat weapons, 2026-12-09).</summary>
    FirepowerVsNaval = 1 << 13,
    // All keeps its original meaning (the ten ground fields): assets serialized with it are unchanged.
    All = Costs | ProductionTime | FirepowerVsTroops | FirepowerVsBase | Armour | WeaponRange | SightRange | Speed | Reload | GroupSize,
}

/// <summary>
/// What a unit IS as a target: a ground unit, a helicopter, an aircraft, a railway vehicle (train) or a naval vessel
/// (ship / boat). Every existing troop is Ground; the shared targeting (UnitWeapon) engages a unit only when the attacker's
/// definition engages its domain, so a future helicopter, aircraft, train or boat unit becomes a target of the matching
/// specialists just by its definition's <see cref="UnitDefinition.domain"/>. Values are serialized; append only.
/// Rail and Naval (2026-12-09, Anti-Rail / Anti-Boat vehicles): a Rail target is a train (a railway VEHICLE: railway
/// infrastructure is terrain, never a unit, so never a target); Naval covers ships and boats alike.
/// </summary>
public enum UnitDomain
{
    Ground = 0,
    Helicopter = 1,
    Aircraft = 2,
    Rail = 3,
    Naval = 4,
}

/// <summary>
/// How the main gun is aimed (Row 5, 2026-12-07). RotatingTurret: the turret traverses on the hull (TurretAimer), the hull
/// keeps its own heading. FixedCasemate: the gun is fixed in the hull (T28): there is NO turret, the WHOLE vehicle turns
/// to point its frontal gun at the target (GroundMover hull aim), and it fires only once aligned. Append only.
/// </summary>
public enum WeaponMount
{
    RotatingTurret = 0,
    FixedCasemate = 1,
}

/// <summary>
/// What kind of ground target a unit IS, for weapons with an effective / other damage split (Row 7 tank destroyers,
/// 2026-12-08: "Firepower vs Ground (Effective / Other)"). A unit may carry several flags. The classification of every
/// troop is kept centrally in <see cref="UnitTargetClasses"/>; a weapon deals its effective firepower to a target that
/// carries any class in its <see cref="UnitDefinition.effectiveAgainstClasses"/>, otherwise its "other" firepower.
/// Values are serialized as flags; append only.
/// </summary>
[Flags]
public enum GroundTargetClass
{
    None = 0,
    LightTank = 1 << 0,
    MediumTank = 1 << 1,
    HeavyTank = 1 << 2,
    SuperHeavyTank = 1 << 3,
    ArmouredVehicle = 1 << 4,
    FortifiedVehicle = 1 << 5,
}

/// <summary>
/// Dedicated non-combat function of a support vehicle (Row 8 "Special", 2026-12-08). None = an ordinary troop (every
/// earlier unit and the Row 8 multipurpose tanks). A support vehicle has NO weapon: its definition engages nothing, so
/// it never acquires a target, fires, deals damage or accepts an attack order; its function runs in
/// <see cref="SupportVehicleSystem"/>, independently of combat. Values are serialized; append only.
/// </summary>
public enum UnitSupportRole
{
    None = 0,
    /// <summary>Conquest Truck: captures undefended enemy or neutral bases (BaseController capture).</summary>
    BaseConquest = 1,
    /// <summary>Ammunition Support Tank: carries supply loads and transfers them to units that use ammunition.</summary>
    AmmunitionSupply = 2,
    /// <summary>Karl Ammunition Tank: refilled at any player-owned base; transfers Karl shells only to the Karl-Gerät.</summary>
    KarlAmmunitionSupply = 3,
}

/// <summary>Set of target domains a weapon engages (or a unit is effective against).</summary>
[Flags]
public enum UnitDomainMask
{
    None = 0,
    Ground = 1 << 0,
    Helicopter = 1 << 1,
    Aircraft = 1 << 2,
    Air = Helicopter | Aircraft,
    /// <summary>Railway vehicles (trains).</summary>
    Rail = 1 << 3,
    /// <summary>Naval ships and boats.</summary>
    Naval = 1 << 4,
}

/// <summary>
/// Everything that makes one troop type different from another: identity, menu placement, artwork, prefab,
/// production price and time, combat statistics and movement characteristics.
/// The shared systems (production, deployment, selection, movement, turret, weapon, health) read only this,
/// so a new tank (BT-7, M3 Stuart, ...) is a new asset + prefab, not new code.
///
/// Ranges and speed are SC units, converted to Unity units with the project's provisional factor
/// (FlakRangeTable.ProvisionalScToUnity), exactly like the Flak ranges.
/// Which base types may produce the unit is NOT here: see UnitEligibilityTable (kept separate from statistics and costs).
/// </summary>
[CreateAssetMenu(menuName = "IRONVEIL/Units/Unit Definition", fileName = "UnitDefinition")]
public sealed class UnitDefinition : ScriptableObject
{
    [Header("Identity")]
    [Tooltip("Stable identifier (never shown).")]
    public string unitId = "unit";
    public string displayName = "Unit";
    public string era = "WW2";
    public string branch = "Ground Troops";
    public string unitClass = "Light Tanks";
    [TextArea(2, 5)] public string description = string.Empty;

    [Header("Presentation")]
    [Tooltip("Menu / hover artwork (rendered from the model).")]
    public Sprite artwork;
    [Tooltip("Deployable prefab (GroundUnit + GroundMover + TurretAimer + UnitWeapon + UnitHealth).")]
    public GameObject prefab;

    [Header("Base Management Menu")]
    [Tooltip("Category row the unit appears in.")]
    public BaseMenuCategory menuCategory = BaseMenuCategory.Light;
    [Tooltip("1-based box inside the category row (Box 1 = first slot after the folder header).")]
    [Min(1)] public int menuBox = 1;

    [Header("Specification status")]
    [Tooltip("Fields the design has not supplied yet. They hold 0 (never a placeholder): production needs costs, time, " +
             "armour, firepower vs troops, ranges and speed; the weapon needs firepower vs troops and reload; an " +
             "unresolved group size uses the global group capacity (UnitGroupSettings).")]
    public UnitSpecField unresolvedSpecs = UnitSpecField.None;

    [Header("Production")]
    public List<UnitCost> costs = new List<UnitCost>();
    [Min(0f)] public float productionSeconds = 55f;

    [Header("Combat")]
    [Tooltip("Firepower vs troops: damage of one successful attack on a unit. With a firepower range (firepowerMax above " +
             "it) this is the MINIMUM damage of one shot.")]
    [Min(0f)] public float firepower = 450f;
    [Tooltip("Maximum firepower vs troops per shot (Row 5 heavy tanks: \"Firepower per shot against Ground: minimum / " +
             "maximum\"). 0 = a single fixed value (firepower). Above firepower: every shot deals a uniformly rolled damage " +
             "between firepower and this, once per reload interval.")]
    [Min(0f)] public float firepowerMax;
    [Tooltip("Row 7 effective / other split: the ground target classes this weapon is EFFECTIVE against. None (every " +
             "earlier troop) = one ground firepower for every target. Otherwise a target carrying any of these classes " +
             "(UnitTargetClasses) takes firepower, every other ground target takes firepowerVsOther.")]
    public GroundTargetClass effectiveAgainstClasses = GroundTargetClass.None;
    [Tooltip("Row 7: firepower vs ground targets OUTSIDE effectiveAgainstClasses (one shot per reload). Used only when " +
             "effectiveAgainstClasses is set.")]
    [Min(0f)] public float firepowerVsOther;
    [Tooltip("Firepower vs base: damage of one attack on a base. Recorded only: no base-damage system exists yet.")]
    [Min(0f)] public float firepowerVsBase;
    [Tooltip("Armour. In IRONVEIL (user decision 2026-12-03) armour IS the unit's hit points.")]
    [Min(0f)] public float armour = 100f;
    [Tooltip("Weapon range, SC units.")]
    [Min(0f)] public float weaponRangeSC = 8f;
    [Tooltip("Sight / acquisition range, SC units.")]
    [Min(0f)] public float sightRangeSC = 9f;
    [Tooltip("Seconds between shots. 0 while Reload is unresolved: the unit then holds fire.")]
    [Min(0f)] public float reloadSeconds;
    [Tooltip("How the gun is aimed: a rotating turret, or a fixed casemate gun aimed by turning the whole vehicle (T28).")]
    public WeaponMount weaponMount = WeaponMount.RotatingTurret;
    [Tooltip("The gun fires only when the turret points within this many degrees of the target.")]
    [Range(0.1f, 20f)] public float aimToleranceDegrees = 2f;
    [Tooltip("Seconds between target scans (staggered per unit).")]
    [Range(0.05f, 2f)] public float targetScanSeconds = 0.25f;

    [Header("Target domains (anti-air)")]
    [Tooltip("What this unit is as a target. Every ground troop is Ground; helicopters and aircraft are targets only of " +
             "weapons that engage their domain.")]
    public UnitDomain domain = UnitDomain.Ground;
    [Tooltip("Target domains the weapon attacks. Ground troops: Ground (firepower vs troops). Anti-air troops: " +
             "Helicopter | Aircraft only, so their anti-air damage never applies to ground troops or bases.")]
    public UnitDomainMask engages = UnitDomainMask.Ground;
    [Tooltip("Firepower vs helicopters: damage of one firing event on a helicopter (one shot per reload).")]
    [Min(0f)] public float firepowerVsHelicopters;
    [Tooltip("Firepower vs aircraft: damage of one firing event on an aircraft (one shot per reload).")]
    [Min(0f)] public float firepowerVsAircraft;
    [Tooltip("Firepower vs railway vehicles (trains): damage of one firing event on a train (one shot per reload). Anti-Rail weapons.")]
    [Min(0f)] public float firepowerVsRail;
    [Tooltip("Firepower vs naval ships and boats: damage of one firing event on a vessel (one shot per reload). Anti-Boat weapons.")]
    [Min(0f)] public float firepowerVsNaval;
    [Tooltip("Weapon ENGAGEMENT range multiplier against helicopters (Wirbelwind: 2). Never changes the sight range.")]
    [Min(0.01f)] public float weaponRangeMultiplierVsHelicopters = 1f;
    [Tooltip("Weapon ENGAGEMENT range multiplier against aircraft (Type 98 AA Tank: 2). Never changes the sight range.")]
    [Min(0.01f)] public float weaponRangeMultiplierVsAircraft = 1f;
    [Tooltip("Menu text of what the unit is effective against. Empty: derived from its highest damage value.")]
    public string effectiveAgainst = string.Empty;

    [Header("Ammunition (Row 6 artillery)")]
    [Tooltip("Ammunition capacity as SPECIFIED (Karl-Gerät 3 shells, Katyusha 8 salvos, ...). 0 = the unit has no " +
             "ammunition limit (every earlier troop). It is the limit of the runtime count (UnitAmmunition); every " +
             "shot spends one and an empty unit holds fire. Near friendly suppliers refill it (SupportVehicleSystem).")]
    [Min(0)] public int ammunitionCapacity;
    [Tooltip("Unit of the ammunition capacity as specified: \"shells\" or \"salvos\" (Row 8 carriers: \"supply loads\", \"Karl shells\").")]
    public string ammunitionUnit = string.Empty;

    [Header("Aircraft")]
    [Tooltip("Height above the ground at which the unit flies (world units). 0 = a ground vehicle (every troop). Above 0: it " +
             "flies straight over terrain, water and bases, belongs to the aircraft groups (AircraftGroups), never to the " +
             "troop groups, and is produced on the base's aircraft line (BaseAircraftProduction).")]
    [Min(0f)] public float flightAltitude;
    [Tooltip("Fuel consumption per aircraft, as specified. NOT part of the production price. Recorded and shown only: the game " +
             "has no rule yet for when flying units use fuel.")]
    [Min(0)] public int fuelConsumption;
    [Tooltip("Stealth: ordinary sight does not detect it. A hostile owner can target or see it only while one of its " +
             "stealth detectors covers it (StealthDetection).")]
    public bool stealth;
    [Tooltip("Detects stealth units within its own sight range, for its owner and that owner's allies.")]
    public bool detectsStealth;
    [Tooltip("Aircraft with limited ammunition: friendly bases and Ammunition Support Tanks refill it like an ordinary " +
             "troop. False (the default): nobody resupplies an air unit.")]
    public bool airResupply;

    [Header("Support role (Row 8 special vehicles)")]
    [Tooltip("Dedicated non-combat function. None for every combat troop. A support vehicle has no weapon (engages " +
             "nothing, firepower 0); for an ammunition carrier the ammunition capacity above is what it CARRIES.")]
    public UnitSupportRole supportRole = UnitSupportRole.None;

    [Header("Groups")]
    [Tooltip("Troops of this type per group. 0 while GroupSize is unresolved: the global UnitGroupSettings capacity applies.")]
    [Min(0)] public int groupSize;
    [Tooltip("True: this type forms DEDICATED groups holding only itself, of its own group size (Breda 501: 27). False: it " +
             "shares the MIXED groups with every other non-dedicated type, of the global size (UnitGroupSettings, 5): " +
             "Panzerkampfwagen 35(t), BT-7, T-70 and Tetrarch (user decision 2026-12-03).")]
    public bool dedicatedGroups;

    [Header("Movement")]
    [Tooltip("Speed, SC units per second.")]
    [Min(0f)] public float speedSC = 1f;
    [Tooltip("Hull rotation speed (provisional).")]
    [Min(1f)] public float hullTurnDegreesPerSecond = 90f;
    [Tooltip("Turret traverse speed (provisional).")]
    [Min(1f)] public float turretTurnDegreesPerSecond = 60f;

    [Header("Footprint (world units)")]
    [Tooltip("Half length of the hull along its forward axis.")]
    [Min(0.01f)] public float halfLength = 0.3f;
    [Tooltip("Radius used for spacing (formation slots, overlap checks).")]
    [Min(0.01f)] public float footprintRadius = 0.34f;

    [Header("Repair")]
    public RepairUnitCategory repairCategory = RepairUnitCategory.GroundTroop;

    // Weapon range above sight range is allowed (Breda 501: range 10, sight 7, as specified): the unit acquires targets
    // within sight and fires within weapon range, so it reaches past its sight only on an attack order.
    // weaponRangeSC is the SPECIFIED range; what the weapon really reaches is EffectiveWeaponRangeSC / WeaponRange...Against.
    /// <summary>True for a flying aircraft (domain Aircraft with a flight altitude).</summary>
    public bool IsAirborne => domain == UnitDomain.Aircraft && flightAltitude > 0f;

    public float MaxHealth => armour;
    public float WeaponRangeUnity => UnitCombatRules.ScToUnity(EffectiveWeaponRangeSC);
    public float SightRangeUnity => UnitCombatRules.ScToUnity(sightRangeSC);
    public float SpeedUnity => UnitCombatRules.ScToUnity(speedSC);

    /// <summary>The domain's bit in a <see cref="UnitDomainMask"/>.</summary>
    public static UnitDomainMask MaskOf(UnitDomain d) => (UnitDomainMask)(1 << (int)d);

    /// <summary>The specification field holding the firepower against <paramref name="d"/>.</summary>
    public static UnitSpecField FirepowerField(UnitDomain d) =>
        d == UnitDomain.Helicopter ? UnitSpecField.FirepowerVsHelicopters
        : d == UnitDomain.Aircraft ? UnitSpecField.FirepowerVsAircraft
        : d == UnitDomain.Rail ? UnitSpecField.FirepowerVsRail
        : d == UnitDomain.Naval ? UnitSpecField.FirepowerVsNaval : UnitSpecField.FirepowerVsTroops;

    /// <summary>The last <see cref="UnitDomain"/> value (domain loops run 0..LastDomain).</summary>
    public const UnitDomain LastDomain = UnitDomain.Naval;

    /// <summary>Railway and naval target domains (the Anti-Rail / Anti-Boat specialists).</summary>
    public const UnitDomainMask RailOrNaval = UnitDomainMask.Rail | UnitDomainMask.Naval;

    /// <summary>Damage of one firing event (one shot; one per reload) against a target of domain <paramref name="d"/> (0 when not engaged).</summary>
    public float FirepowerAgainst(UnitDomain d)
    {
        if ((engages & MaskOf(d)) == 0 || !IsResolved(FirepowerField(d))) return 0f;
        switch (d)
        {
            case UnitDomain.Helicopter: return firepowerVsHelicopters;
            case UnitDomain.Aircraft: return firepowerVsAircraft;
            case UnitDomain.Rail: return firepowerVsRail;
            case UnitDomain.Naval: return firepowerVsNaval;
            default: return firepower;
        }
    }

    /// <summary>True when the ground firepower is a per-shot range (minimum <see cref="firepower"/>, maximum <see cref="firepowerMax"/>).</summary>
    public bool HasFirepowerRange => firepowerMax > firepower;

    /// <summary>Highest damage of one firing event against <paramref name="d"/> (the range maximum for ground; otherwise <see cref="FirepowerAgainst"/>).</summary>
    public float FirepowerMaxAgainst(UnitDomain d)
    {
        float min = FirepowerAgainst(d);
        return d == UnitDomain.Ground && min > 0f && HasFirepowerRange ? firepowerMax : min;
    }

    /// <summary>True when the ground firepower is split into effective (<see cref="firepower"/>) and other (<see cref="firepowerVsOther"/>) by target class.</summary>
    public bool HasTargetEffectiveness => effectiveAgainstClasses != GroundTargetClass.None;

    /// <summary>True when this weapon is EFFECTIVE against <paramref name="target"/> (its classes intersect <see cref="effectiveAgainstClasses"/>).</summary>
    public bool IsEffectiveAgainst(UnitDefinition target) =>
        HasTargetEffectiveness && (UnitTargetClasses.Of(target) & effectiveAgainstClasses) != GroundTargetClass.None;

    /// <summary>
    /// Damage of one shot against the unit <paramref name="target"/> (minimum of a per-shot range). Equal to
    /// <see cref="FirepowerAgainst"/> of its domain, except for a ground target of a weapon with an effective / other
    /// split, which takes <see cref="firepower"/> when effective and <see cref="firepowerVsOther"/> otherwise (fixed, no roll).
    /// </summary>
    public float FirepowerAgainstUnit(UnitDefinition target)
    {
        UnitDomain d = target != null ? target.domain : UnitDomain.Ground;
        float f = FirepowerAgainst(d);
        if (d != UnitDomain.Ground || f <= 0f || !HasTargetEffectiveness) return f;
        return IsEffectiveAgainst(target) ? firepower : firepowerVsOther;
    }

    /// <summary>Highest damage of one shot against <paramref name="target"/> (equal to <see cref="FirepowerAgainstUnit"/> for an effective / other split: no roll).</summary>
    public float FirepowerMaxAgainstUnit(UnitDefinition target)
    {
        UnitDomain d = target != null ? target.domain : UnitDomain.Ground;
        return d == UnitDomain.Ground && HasTargetEffectiveness ? FirepowerAgainstUnit(target) : FirepowerMaxAgainst(d);
    }

    /// <summary>"3 shells", "8 salvos"; empty when the unit has no ammunition limit.</summary>
    public string AmmunitionText => ammunitionCapacity > 0
        ? (string.IsNullOrWhiteSpace(ammunitionUnit) ? ammunitionCapacity.ToString() : $"{ammunitionCapacity} {ammunitionUnit}")
        : string.Empty;

    /// <summary>True for a Row 8 support vehicle (Conquest Truck, ammunition carriers): no weapon, a dedicated function.</summary>
    public bool IsSupportVehicle => supportRole != UnitSupportRole.None;

    /// <summary>True for an ammunition carrier (its <see cref="ammunitionCapacity"/> is the load it carries and transfers).</summary>
    public bool IsAmmunitionCarrier => supportRole == UnitSupportRole.AmmunitionSupply || supportRole == UnitSupportRole.KarlAmmunitionSupply;

    /// <summary>True when the unit itself fires ammunition with a finite capacity (a possible resupply receiver; never a carrier).</summary>
    public bool UsesLimitedAmmunition => ammunitionCapacity > 0 && !IsSupportVehicle;

    /// <summary>
    /// True for an Anti-Rail / Anti-Boat specialist (2026-12-09): its weapon engages trains and / or naval vessels and
    /// NOTHING else (no ground troops, aircraft, buildings or bases). Every earlier troop is false.
    /// </summary>
    public bool IsRailOrNavalSpecialist => (engages & RailOrNaval) != 0 && (engages & ~RailOrNaval) == 0;

    /// <summary>True when the gun is fixed in the hull and the whole vehicle turns to aim.</summary>
    public bool HasFixedGun => weaponMount == WeaponMount.FixedCasemate;

    /// <summary>True when the weapon attacks targets of domain <paramref name="d"/> (in the mask, with a confirmed positive firepower).</summary>
    public bool Engages(UnitDomain d) => FirepowerAgainst(d) > 0f;

    /// <summary>Weapon engagement range multiplier against <paramref name="d"/> (ground: always 1). Read-only: nothing ever stacks it.</summary>
    public float WeaponRangeMultiplierAgainst(UnitDomain d) =>
        d == UnitDomain.Helicopter ? Mathf.Max(0.01f, weaponRangeMultiplierVsHelicopters)
        : d == UnitDomain.Aircraft ? Mathf.Max(0.01f, weaponRangeMultiplierVsAircraft) : 1f;

    /// <summary>
    /// True when attacking <paramref name="d"/> is a SPECIAL engagement with its own longer range, not normal fire (Fix 8):
    /// a domain with an extended range multiplier (Wirbelwind vs helicopters, Type 98 vs aircraft: 2 x 8), or an Anti-Rail /
    /// Anti-Boat specialist, which fires at nothing but its special target (Panzerwerfer 42, M40: 20).
    /// </summary>
    public bool HasSpecialRangeAgainst(UnitDomain d) => WeaponRangeMultiplierAgainst(d) > 1f || IsRailOrNavalSpecialist;

    /// <summary>
    /// The weapon range before any multiplier, SC units: the specified range, for normal fire at most the L1 base firing
    /// range (UnitCombatRules.NormalFiringRangeLimitSC). A specialist without normal fire keeps its specified range.
    /// </summary>
    public float EffectiveWeaponRangeSC =>
        IsRailOrNavalSpecialist ? weaponRangeSC : Mathf.Min(weaponRangeSC, UnitCombatRules.NormalFiringRangeLimitSC);

    /// <summary>
    /// Weapon range against <paramref name="d"/>, SC units. The one range every check uses (acquisition, chase, group
    /// attack positions, firing). Special: specified range x multiplier; normal: limited to the L1 base firing range.
    /// </summary>
    public float WeaponRangeSCAgainst(UnitDomain d) =>
        HasSpecialRangeAgainst(d) ? weaponRangeSC * WeaponRangeMultiplierAgainst(d) : EffectiveWeaponRangeSC * WeaponRangeMultiplierAgainst(d);

    /// <summary>Weapon (firing) range against <paramref name="d"/>, Unity units.</summary>
    public float WeaponRangeUnityAgainst(UnitDomain d) => UnitCombatRules.ScToUnity(WeaponRangeSCAgainst(d));

    /// <summary>
    /// Range within which a target of domain <paramref name="d"/> is AUTO-ACQUIRED, Unity units: what it sees AND may
    /// fire at (Fix 8: never a target beyond its firing range; Breda 501 range 10 / sight 7 still acquires within 7). A
    /// domain with an extended engagement range (multiplier above 1: Wirbelwind vs helicopters, Type 98 vs aircraft) is
    /// acquired out to that range, so the doubled range is really used; the sight range itself is never changed.
    /// </summary>
    public float AcquisitionRangeUnityAgainst(UnitDomain d) =>
        WeaponRangeMultiplierAgainst(d) > 1f ? WeaponRangeUnityAgainst(d) : Mathf.Min(SightRangeUnity, WeaponRangeUnityAgainst(d));

    /// <summary>The widest acquisition range over every engaged domain (the radius of one target scan).</summary>
    public float MaxAcquisitionRangeUnity
    {
        get
        {
            float r = 0f;
            for (int d = 0; d <= (int)LastDomain; d++)
                if (Engages((UnitDomain)d)) r = Mathf.Max(r, AcquisitionRangeUnityAgainst((UnitDomain)d));
            return r > 0f ? r : SightRangeUnity;
        }
    }

    /// <summary>True when the weapon engages at least one domain.</summary>
    public bool EngagesAnything
    {
        get
        {
            for (int d = 0; d <= (int)LastDomain; d++) if (Engages((UnitDomain)d)) return true;
            return false;
        }
    }

    /// <summary>
    /// Every confirmed damage value of the unit (vs troops, vs base, vs helicopters, vs aircraft; an anti-air weapon's
    /// firepower vs troops / base only when it has them). Upper = against its effective target, lower = against the less
    /// effective ones. False when no damage value is confirmed.
    /// </summary>
    public bool TryGetDamageBounds(out float upper, out float lower)
    {
        float hi = float.MinValue, lo = float.MaxValue;
        bool any = false;
        void Take(bool ok, float v) { if (!ok) return; any = true; hi = Mathf.Max(hi, v); lo = Mathf.Min(lo, v); }
        Take((engages & UnitDomainMask.Ground) != 0 && IsResolved(UnitSpecField.FirepowerVsTroops), firepower);
        Take((engages & UnitDomainMask.Ground) != 0 && IsResolved(UnitSpecField.FirepowerVsTroops) && HasFirepowerRange, firepowerMax);
        Take((engages & UnitDomainMask.Ground) != 0 && IsResolved(UnitSpecField.FirepowerVsTroops) && HasTargetEffectiveness, firepowerVsOther);
        Take(IsResolved(UnitSpecField.FirepowerVsBase), firepowerVsBase);
        Take((engages & UnitDomainMask.Helicopter) != 0 && IsResolved(UnitSpecField.FirepowerVsHelicopters), firepowerVsHelicopters);
        Take((engages & UnitDomainMask.Aircraft) != 0 && IsResolved(UnitSpecField.FirepowerVsAircraft), firepowerVsAircraft);
        Take((engages & UnitDomainMask.Rail) != 0 && IsResolved(UnitSpecField.FirepowerVsRail), firepowerVsRail);
        Take((engages & UnitDomainMask.Naval) != 0 && IsResolved(UnitSpecField.FirepowerVsNaval), firepowerVsNaval);
        upper = any ? hi : 0f;
        lower = any ? lo : 0f;
        return any;
    }

    /// <summary>
    /// "Effective against" text: <see cref="effectiveAgainst"/> when set, otherwise derived from the highest confirmed
    /// damage value (vs base: "Bases"; vs troops: "Ground troops"; ...). Empty when no damage value is confirmed.
    /// </summary>
    public string EffectiveAgainstText
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(effectiveAgainst)) return effectiveAgainst;
            if (!TryGetDamageBounds(out float upper, out _)) return string.Empty;
            if ((engages & UnitDomainMask.Ground) != 0 && IsResolved(UnitSpecField.FirepowerVsTroops) && Mathf.Max(firepower, firepowerMax) >= upper &&
                !(IsResolved(UnitSpecField.FirepowerVsBase) && firepowerVsBase > firepower)) return "Ground troops";
            if (IsResolved(UnitSpecField.FirepowerVsBase) && firepowerVsBase >= upper) return "Bases";
            if (Engages(UnitDomain.Rail) && firepowerVsRail >= upper) return "Railway vehicles (trains)";
            if (Engages(UnitDomain.Naval) && firepowerVsNaval >= upper) return "Naval ships and boats";
            bool heli = Engages(UnitDomain.Helicopter) && firepowerVsHelicopters >= upper;
            bool air = Engages(UnitDomain.Aircraft) && firepowerVsAircraft >= upper;
            return heli && air ? "Helicopters and Aircraft" : heli ? "Helicopters" : air ? "Aircraft" : string.Empty;
        }
    }

    /// <summary>Fields the shared production system cannot work without.</summary>
    public const UnitSpecField RequiredForProduction = UnitSpecField.Costs | UnitSpecField.ProductionTime | UnitSpecField.Armour |
                                                       UnitSpecField.FirepowerVsTroops | UnitSpecField.WeaponRange |
                                                       UnitSpecField.SightRange | UnitSpecField.Speed;

    /// <summary>True when the design supplied <paramref name="field"/> (every flag of it).</summary>
    public bool IsResolved(UnitSpecField field) => (unresolvedSpecs & field) == 0;

    /// <summary>
    /// The production-blocking fields of THIS unit: the shared set, where the firepower requirement follows the domains
    /// the weapon engages (an anti-air troop needs firepower vs helicopters / aircraft, not vs troops).
    /// </summary>
    public UnitSpecField RequiredFieldsForProduction
    {
        get
        {
            UnitSpecField required = RequiredForProduction;
            if ((engages & UnitDomainMask.Ground) == 0) required &= ~UnitSpecField.FirepowerVsTroops;
            if ((engages & UnitDomainMask.Helicopter) != 0) required |= UnitSpecField.FirepowerVsHelicopters;
            if ((engages & UnitDomainMask.Aircraft) != 0) required |= UnitSpecField.FirepowerVsAircraft;
            if ((engages & UnitDomainMask.Rail) != 0) required |= UnitSpecField.FirepowerVsRail;
            if ((engages & UnitDomainMask.Naval) != 0) required |= UnitSpecField.FirepowerVsNaval;
            // Aircraft always form groups of their own configured size, and none is built that could not fire.
            if (IsAirborne) required |= UnitSpecField.GroupSize | UnitSpecField.Reload;
            return required;
        }
    }

    /// <summary>Production-blocking fields still unresolved (None when the unit may be produced).</summary>
    public UnitSpecField MissingForProduction => unresolvedSpecs & RequiredFieldsForProduction;

    public bool CanBeProduced => MissingForProduction == UnitSpecField.None;

    /// <summary>The weapon fires only with a confirmed firepower vs troops AND a confirmed reload (no placeholder cadence).</summary>
    /// Every weapon (ground and anti-air) needs a confirmed positive firepower against at least one engaged domain and a
    /// confirmed reload: firepower is always damage per firing event, one event per reload interval.
    public bool CanFire => EngagesAnything && IsResolved(UnitSpecField.Reload) && reloadSeconds > 0f;

    /// <summary>The unit's confirmed group size, or 0 when unresolved (the global group capacity applies).</summary>
    public int OwnGroupSize => IsResolved(UnitSpecField.GroupSize) && groupSize > 0 ? groupSize : 0;

    /// <summary>True when this type forms dedicated groups of its own size (a confirmed size and <see cref="dedicatedGroups"/>).</summary>
    public bool FormsDedicatedGroups => dedicatedGroups && OwnGroupSize > 0;

    /// <summary>"Costs, Production time" style list of the fields in <paramref name="fields"/>.</summary>
    public static string FieldNames(UnitSpecField fields)
    {
        if (fields == UnitSpecField.None) return string.Empty;
        var names = new List<string>(10);
        if ((fields & UnitSpecField.Costs) != 0) names.Add("Costs");
        if ((fields & UnitSpecField.ProductionTime) != 0) names.Add("Production time");
        if ((fields & UnitSpecField.FirepowerVsTroops) != 0) names.Add("Firepower vs troops");
        if ((fields & UnitSpecField.FirepowerVsBase) != 0) names.Add("Firepower vs base");
        if ((fields & UnitSpecField.Armour) != 0) names.Add("Armour");
        if ((fields & UnitSpecField.WeaponRange) != 0) names.Add("Weapon range");
        if ((fields & UnitSpecField.SightRange) != 0) names.Add("Sight range");
        if ((fields & UnitSpecField.Speed) != 0) names.Add("Speed");
        if ((fields & UnitSpecField.Reload) != 0) names.Add("Reload");
        if ((fields & UnitSpecField.GroupSize) != 0) names.Add("Group size");
        if ((fields & UnitSpecField.FirepowerVsHelicopters) != 0) names.Add("Firepower vs helicopters");
        if ((fields & UnitSpecField.FirepowerVsAircraft) != 0) names.Add("Firepower vs aircraft");
        if ((fields & UnitSpecField.FirepowerVsRail) != 0) names.Add("Firepower vs trains");
        if ((fields & UnitSpecField.FirepowerVsNaval) != 0) names.Add("Firepower vs ships and boats");
        return string.Join(", ", names);
    }

    /// <summary>Cost of one resource (0 when the unit does not cost it).</summary>
    public long CostOf(ResourceType resource)
    {
        long total = 0;
        if (costs == null) return 0;
        foreach (UnitCost c in costs) if (c.resource == resource) total += c.amount;
        return total;
    }

    /// <summary>"WW2 · Ground Troops · Light Tanks".</summary>
    public string CategoryPath => $"{era} · {branch} · {unitClass}";

    /// <summary>Rejects definitions the shared systems could not use.</summary>
    public bool Validate(out string error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(unitId)) error = "unitId is empty";
        else if (string.IsNullOrWhiteSpace(displayName)) error = "displayName is empty";
        else if (menuCategory == BaseMenuCategory.None && !IsAirborne) error = "menuCategory is None";
        else if (IsResolved(UnitSpecField.ProductionTime) && productionSeconds <= 0f) error = "productionSeconds must be positive";
        else if (IsResolved(UnitSpecField.Costs) && (costs == null || costs.Count == 0)) error = "no production costs";
        else if (!IsResolved(UnitSpecField.Costs) && costs != null && costs.Count > 0) error = "costs are unresolved but listed";
        else if (IsResolved(UnitSpecField.Armour) && armour <= 0f) error = "armour must be positive";
        else if (IsSupportVehicle && engages != UnitDomainMask.None) error = "a support vehicle has no weapon (it must engage nothing)";
        else if (IsSupportVehicle && (firepower != 0f || firepowerMax != 0f || firepowerVsOther != 0f || firepowerVsBase != 0f ||
                                      firepowerVsHelicopters != 0f || firepowerVsAircraft != 0f || firepowerVsRail != 0f ||
                                      firepowerVsNaval != 0f || reloadSeconds != 0f ||
                                      effectiveAgainstClasses != GroundTargetClass.None))
            error = "a support vehicle has no weapon (every firepower and the reload must be 0)";
        else if (IsAmmunitionCarrier && ammunitionCapacity <= 0) error = "an ammunition carrier needs a positive ammunition capacity";
        else if (supportRole == UnitSupportRole.BaseConquest && ammunitionCapacity != 0) error = "the conquest vehicle carries no ammunition";
        // A support vehicle has no weapon, so no reload applies to it (its reload is 0, never a placeholder).
        else if (IsResolved(UnitSpecField.Reload) && reloadSeconds <= 0f && !IsSupportVehicle) error = "reload must be positive";
        else if (!IsResolved(UnitSpecField.Reload) && reloadSeconds != 0f) error = "reload is unresolved but has a value";
        else if (IsResolved(UnitSpecField.GroupSize) && groupSize <= 0) error = "group size must be positive";
        else if (!IsResolved(UnitSpecField.GroupSize) && groupSize != 0) error = "group size is unresolved but has a value";
        else if (dedicatedGroups && !IsResolved(UnitSpecField.GroupSize)) error = "dedicated groups need a confirmed group size";
        else if (!IsResolved(UnitSpecField.FirepowerVsBase) && firepowerVsBase != 0f) error = "firepower vs base is unresolved but has a value";
        else if (!IsResolved(UnitSpecField.FirepowerVsTroops) && firepower != 0f && (engages & UnitDomainMask.Ground) == 0) error = "firepower vs troops is unresolved but has a value";
        else if (firepowerMax != 0f && !IsResolved(UnitSpecField.FirepowerVsTroops)) error = "firepower vs troops is unresolved but has a maximum";
        else if (firepowerMax != 0f && firepowerMax < firepower) error = "maximum firepower is below the minimum";
        else if (!HasTargetEffectiveness && firepowerVsOther != 0f) error = "firepower vs other targets is set without effective target classes";
        else if (HasTargetEffectiveness && firepowerMax != 0f) error = "an effective / other split cannot also have a per-shot range";
        else if (HasTargetEffectiveness && IsResolved(UnitSpecField.FirepowerVsTroops) && (firepowerVsOther <= 0f || firepowerVsOther > firepower))
            error = "firepower vs other targets must be positive and not above the effective firepower";
        else if (!IsResolved(UnitSpecField.FirepowerVsHelicopters) && firepowerVsHelicopters != 0f) error = "firepower vs helicopters is unresolved but has a value";
        else if (!IsResolved(UnitSpecField.FirepowerVsAircraft) && firepowerVsAircraft != 0f) error = "firepower vs aircraft is unresolved but has a value";
        else if (!IsResolved(UnitSpecField.FirepowerVsRail) && firepowerVsRail != 0f) error = "firepower vs trains is unresolved but has a value";
        else if (!IsResolved(UnitSpecField.FirepowerVsNaval) && firepowerVsNaval != 0f) error = "firepower vs ships and boats is unresolved but has a value";
        // Strict specialists: an Anti-Rail / Anti-Boat weapon carries no damage value for any other target category.
        else if (IsRailOrNavalSpecialist && (firepower != 0f || firepowerMax != 0f || firepowerVsOther != 0f || firepowerVsBase != 0f ||
                                             firepowerVsHelicopters != 0f || firepowerVsAircraft != 0f))
            error = "an Anti-Rail / Anti-Boat specialist has no firepower against any other target category";
        else if ((engages & UnitDomainMask.Rail) == 0 && firepowerVsRail != 0f) error = "firepower vs trains is set but the weapon does not engage trains";
        else if ((engages & UnitDomainMask.Naval) == 0 && firepowerVsNaval != 0f) error = "firepower vs ships and boats is set but the weapon does not engage them";
        else if (costs != null)
        {
            var seen = new HashSet<ResourceType>();
            foreach (UnitCost c in costs)
            {
                if (c.amount <= 0) { error = $"cost of {c.resource} must be positive"; break; }
                if (!seen.Add(c.resource)) { error = $"{c.resource} listed twice"; break; }
            }
        }

        return error == null;
    }
}
