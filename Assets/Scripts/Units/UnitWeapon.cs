using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Target acquisition and firing for any turreted unit, driven entirely by its UnitDefinition:
///   - scans for the nearest HOSTILE live unit within sight and firing range every targetScanSeconds (staggered per unit,
///     through UnitRegistry's spatial grid: no per-frame searches), keeping a still-valid target;
///   - the turret (TurretAimer) traverses toward the target; the hull is never turned to aim;
///   - fires only when the target is within weapon range, the gun points at it (aim tolerance) and the reload is done,
///     and only for a unit whose firepower vs troops AND reload are confirmed (UnitDefinition.CanFire); a unit with an
///     unresolved reload tracks targets but holds fire;
///   - a shot starts at the muzzle and hits the target for the definition's firepower (UnitCombatRules: armour is hit
///     points, so no reduction).
/// An explicit attack order (forced target) is kept until the target dies and makes the unit close to weapon range.
/// Combat Visuals Stage 2 (2026-12-09): a shot is a PROJECTILE (CombatProjectiles), launched from the barrel tip
/// (WeaponPresentation) toward the locked target and carrying the damage rolled at firing time; that damage is applied
/// once, to that target, on arrival (no misses, no retargeting). <see cref="ShotLaunched"/> is raised when the shot leaves
/// the barrel (recoil, flash); <see cref="Fired"/> / <see cref="FiredAtFlak"/> when it lands, with the damage applied.
/// The old debug tracer line is gone.
///
/// Target domains (2026-12-04, anti-air troops): a unit engages only targets whose domain (Ground / Helicopter /
/// Aircraft, from the target's definition) its own definition engages (UnitDefinition.Engages), and the damage is the
/// firepower against that domain. Ranges are per domain and always derived from the definition (never stored or
/// multiplied on the weapon, so nothing can stack on reacquisition): firing needs the target within
/// WeaponRangeUnityAgainst(domain) (base weapon range x the domain's multiplier); auto-acquisition and keeping a target
/// use AcquisitionRangeUnityAgainst(domain) (sight limited to the firing range, or the extended engagement range of a multiplied domain).
/// Ground troops engage only Ground, so nothing changes for them.
/// Firepower is always damage per FIRING EVENT (anti-air included, user decision 2026-12-04): one shot of the firepower
/// against the target's domain, then the definition's reload interval before the next.
/// Shots always leave from the muzzle and need the turret aimed within the aim tolerance, so the firing direction is
/// the turret's actual heading.
///
/// Row 5 (2026-12-07):
///   - a FIREPOWER RANGE (UnitDefinition.firepowerMax above firepower) rolls each shot's damage uniformly between the
///     minimum and the maximum (UnitCombatRules.RollFirepower), from a per-unit random stream seeded by the unit's serial
///     (reproducible); a fixed firepower is applied unchanged, so earlier troops are untouched;
///   - a FIXED CASEMATE gun (T28): there is no turret; TurretAimer measures the aim error against the hull's heading and
///     GroundUnit turns the whole vehicle (GroundMover hull aim). The same "aimed within tolerance" test gates firing.
/// Row 7 (2026-12-08): a weapon with an EFFECTIVE / OTHER split (UnitDefinition.effectiveAgainstClasses) deals its
/// effective firepower to a target whose class (UnitTargetClasses) it is effective against, else its "other" firepower;
/// both are fixed per shot (no roll). Every piece still picks and tracks its own target with its own turret.
/// Anti-Rail / Anti-Boat (2026-12-09): the Rail (trains) and Naval (ships, boats) domains use the same gate. A specialist
/// engages ONLY its domain, so scanning, keeping a target, attack orders (SetForcedTarget) and firing all refuse every
/// other category; there is no fallback damage.
/// The reload timer belongs to each weapon, counts down every step and is set only by a shot: moving, turning,
/// changing or losing targets never resets it.
///
/// Combat Phase 1 (2026-12-09): a base's FLAKS are targets too (FlakHealth, through BaseCombatState). Only a troop with
/// a resolved positive "firepower vs base" (UnitCombatRules.CanAttackBases) engages them, dealing exactly that value per
/// shot with its own reload, weapon range (no multiplier), aim tolerance and muzzle - the same firing path as against
/// units. Hostility is the Flak's BASE owner's. Units come first: a Flak is acquired only when no hostile unit is in
/// reach. An attack order on a base (SetForcedBase) makes the unit close to weapon range of the base's nearest surviving
/// Flak and, when that Flak is destroyed, move on to the next surviving one; the order ends when none is left. A
/// destroyed Flak (or one whose HP is unresolved) is never a target. Concealment does not matter: a hidden Flak is real.
///
/// Ammunition (Fix 9, 2026-12-19): a unit with a finite capacity (UnitDefinition.UsesLimitedAmmunition) spends one round per
/// shot, at units and Flaks alike (UnitAmmunition.TryConsume); with none left it tracks its target but holds fire.
/// </summary>
[DisallowMultipleComponent]
public sealed class UnitWeapon : MonoBehaviour, IProjectileShooter
{
    [Tooltip("Legacy debug tracer material (no longer drawn: shots are projectiles since Combat Visuals Stage 2).")]
    [SerializeField] private Material tracerMaterial;

    private static readonly List<GroundUnit> scanBuffer = new List<GroundUnit>(32);

    private GroundUnit unit;
    private UnitDefinition definition;
    private TurretAimer aimer;
    private float scanTimer;
    private float reloadTimer;
    private GroundUnit target;
    private GroundUnit forcedTarget;
    private WeaponPresentation presentation;
    private System.Random damageRng;
    private FlakHealth flakTarget;
    private BaseCombatState forcedBase;

    /// <summary>Raised when a shot at a unit LANDS: (weapon, target, damage applied). Raised once per shot.</summary>
    public event Action<UnitWeapon, GroundUnit, float> Fired;
    /// <summary>Raised when a shot at a Flak LANDS: (weapon, Flak, damage applied). Raised once per shot.</summary>
    public event Action<UnitWeapon, FlakHealth, float> FiredAtFlak;
    /// <summary>Raised when a shot LEAVES the barrel (any target): (weapon, the damage-carrying projectile).</summary>
    public event Action<UnitWeapon, CombatProjectile> ShotLaunched;

    /// <summary>The Flak currently engaged (null while a unit is the target or nothing is).</summary>
    public FlakHealth FlakTarget => flakTarget;
    /// <summary>The base of an attack order on a base, or null.</summary>
    public BaseCombatState ForcedBase => forcedBase;
    /// <summary>True when this troop can damage Flaks at all (resolved firepower vs base, confirmed reload).</summary>
    public bool CanAttackFlaks => UnitCombatRules.CanAttackBases(definition);

    public GroundUnit Target => target;
    public GroundUnit ForcedTarget => forcedTarget;
    public int ShotsFired { get; private set; }
    /// <summary>Damage rolled for the last shot (before the target's health clamps it).</summary>
    public float LastShotFirepower { get; private set; }
    public float ReloadRemaining => reloadTimer;
    public Material TracerMaterial { get => tracerMaterial; set => tracerMaterial = value; }
    /// <summary>Presentation (barrels, flashes, elevation); null until bound.</summary>
    public WeaponPresentation Presentation => presentation;
    /// <summary>The damage-carrying projectile of the last shot (pooled: valid until it lands).</summary>
    public CombatProjectile LastProjectile { get; private set; }
    /// <summary>World point the last shot's projectile left (the barrel tip used; the Muzzle for a single barrel).</summary>
    public Vector3 LastProjectileOrigin { get; private set; }
    /// <summary>True on the step in which the weapon fired (the shot left the barrel).</summary>
    public bool FiredThisStep { get; private set; }
    /// <summary>True on the step in which one of this weapon's shots landed (its damage was applied then).</summary>
    public bool ShotLandedThisStep { get; private set; }
    /// <summary>Shots of this weapon that have landed (each applied its damage once).</summary>
    public int ShotsLanded { get; private set; }
    /// <summary>True while a target is in range and this weapon may fire at it (aiming and reloading included).</summary>
    public bool Engaging => enabled && definition != null && definition.CanFire && (UnitAmmunition.CanShoot(unit) || reloadTimer > 0f) &&
        (target != null ? target.IsAlive && InWeaponRange(target) : flakTarget != null && flakTarget.CanBeAttacked && InWeaponRange(flakTarget));
    /// <summary>
    /// True from the first shot at the current target until the attack ends: the target is lost, dead, changed or out of
    /// range, or no further shot follows (ammunition, aim). Presentation only: an aircraft's gun lines follow it.
    /// </summary>
    public bool AttackActive => Engaging && !ReferenceEquals(attacked, null) && ReferenceEquals(attacked, target != null ? (object)target : flakTarget) &&
        sinceShot <= definition.reloadSeconds + AttackEndSeconds;
    private const float AttackEndSeconds = 0.6f;
    private object attacked;
    private float sinceShot;

    /// <summary>Muzzle and heading of the last shot (world): where it left the barrel and the barrel's direction then.</summary>
    public Vector3 LastShotOrigin { get; private set; }
    public Vector3 LastShotDirection { get; private set; }

    public void Configure(GroundUnit owner, UnitDefinition def, TurretAimer turret)
    {
        unit = owner;
        definition = def;
        aimer = turret;
        float interval = def != null ? def.targetScanSeconds : 0.25f;
        // Deterministic stagger so thousands of units do not all scan on the same frame.
        scanTimer = ((owner != null ? owner.Serial : 0) * 7919 % 997) / 997f * interval;
        reloadTimer = 0f;
        target = null;
        forcedTarget = null;
        flakTarget = null;
        forcedBase = null;
        clearBase = null;
        ownsBase = null;
        attacked = null;
        // Per-unit damage stream (firepower ranges only): reproducible for a given serial, independent between units.
        damageRng = new System.Random(unchecked((owner != null ? owner.Serial : 0) * 486187739 + 17));
    }

    /// <summary>Binds the presentation that shows this weapon's shots (GroundUnit.Initialize).</summary>
    public void BindPresentation(WeaponPresentation p) => presentation = p;

    /// <summary>Tests: reseeds this weapon's damage stream.</summary>
    public void SeedDamage(int seed) => damageRng = new System.Random(seed);

    /// <summary>Attack order: engage this unit (if hostile) until it dies, closing to weapon range.</summary>
    public bool SetForcedTarget(GroundUnit enemy)
    {
        if (!IsHostileLive(enemy) || !Engages(enemy)) return false;
        forcedTarget = enemy;
        target = enemy;
        forcedBase = null;
        flakTarget = null;
        return true;
    }

    /// <summary>
    /// Attack order on a hostile base: engage its nearest surviving Flak, closing to weapon range, then each next
    /// surviving Flak until none is left. False when this troop cannot damage Flaks or the base has no attackable Flak.
    /// </summary>
    public bool SetForcedBase(BaseCombatState enemyBase)
    {
        if (unit == null || enemyBase == null || enemyBase.Controller == null || !CanAttackFlaks) return false;
        if (!UnitCombatRules.IsHostile(unit.OwnerId, enemyBase.Controller.OwnerId)) return false;
        FlakHealth first = enemyBase.NearestAttackableFlak(transform.position);
        if (first == null) return false;
        forcedBase = enemyBase;
        forcedTarget = null;
        target = null;
        flakTarget = first;
        return true;
    }

    /// <summary>
    /// GROUP FOCUS (2026-12-12, GroupBaseAttack): fire at <paramref name="groupTarget"/> - the group's target Flak - whenever
    /// it is attackable and within this weapon's range; otherwise as <see cref="PreferFlakInRange()"/>. A group then
    /// finishes one Flak with whole volleys instead of splitting each volley across Flaks (measured: 27 Wespes split
    /// about 14/13 needed 4-5 volleys per 5,400-HP Flak instead of 2). Damage, range and reload are unchanged.
    /// </summary>
    public void PreferFlakInRange(FlakHealth groupTarget)
    {
        if (forcedBase == null) return;
        forcedBase.Refresh();
        if (OutOfRangeOfEveryFlak()) return; // nothing to choose from: the search below would change nothing
        if (groupTarget != null && ForcedBaseOwns(groupTarget) && IsHostileFlak(groupTarget) && InWeaponRange(groupTarget))
        {
            flakTarget = groupTarget;
            target = null;
            return;
        }

        PreferFlakInRange();
    }

    /// <summary>
    /// Group base attack: switch to the forced base's nearest surviving Flak WITHIN weapon range, when the current target
    /// is out of range (the troop holds its formation slot and engages what it can reach). No change otherwise.
    /// </summary>
    public void PreferFlakInRange()
    {
        if (forcedBase == null || (flakTarget != null && FlakStillValid(flakTarget) && InWeaponRange(flakTarget))) return;
        IReadOnlyList<FlakHealth> flaks = forcedBase.Flaks;
        List<Vector2> positions = forcedBase.FlakPositions;
        Vector3 p = transform.position;
        float range = FlakWeaponRange;
        FlakHealth best = null;
        float bestD = float.MaxValue, nearest = float.MaxValue;
        for (int i = 0; i < positions.Count; i++)
        {
            float dx = p.x - positions[i].x, dz = p.z - positions[i].y;
            float d = Mathf.Sqrt(dx * dx + dz * dz);
            if (d < nearest) nearest = d;
            if (d <= range && d < bestD && IsHostileFlak(flaks[i])) { bestD = d; best = flaks[i]; }
        }

        if (best != null) { flakTarget = best; target = null; }
        else RememberClearance(p, nearest, range);
    }

    // ---- what the last searches found out, kept until it can change (Phase 2D, 2026-12-16; decisions are unchanged)

    /// <summary>Rounding margin of the clearance (world units): it can only cause an extra search, never a missed one.</summary>
    private const float ClearanceMargin = 0.01f;

    private BaseCombatState clearBase;
    private int clearVersion;
    private Vector2 clearFrom;
    private float clearDistance, clearRange;

    private BaseCombatState ownsBase;
    private int ownsVersion;
    private FlakHealth ownsFlak;
    private bool ownsResult;

    /// <summary>
    /// True when no Flak of the forced base can be in weapon range: at the last search the nearest one (destroyed ones
    /// included) was out of range by clearDistance, and this troop has moved less than that since. Ends with any change of
    /// the order, the base's Flak list or the weapon range.
    /// </summary>
    private bool OutOfRangeOfEveryFlak()
    {
        if (!ReferenceEquals(clearBase, forcedBase) || clearVersion != forcedBase.FlakListVersion || clearRange != FlakWeaponRange) return false;
        Vector3 p = transform.position;
        float dx = p.x - clearFrom.x, dz = p.z - clearFrom.y;
        return dx * dx + dz * dz < clearDistance * clearDistance;
    }

    private void RememberClearance(Vector3 from, float nearest, float range)
    {
        clearDistance = nearest - range - ClearanceMargin;
        clearBase = clearDistance > 0f ? forcedBase : null;
        clearVersion = forcedBase.FlakListVersion;
        clearFrom = new Vector2(from.x, from.z);
        clearRange = range;
    }

    /// <summary>forcedBase.Owns(f), with the last answer kept until the Flak, the order or the base's Flak list changes.</summary>
    private bool ForcedBaseOwns(FlakHealth f)
    {
        forcedBase.Refresh();
        if (!ReferenceEquals(f, ownsFlak) || !ReferenceEquals(forcedBase, ownsBase) || ownsVersion != forcedBase.FlakListVersion)
        {
            ownsFlak = f;
            ownsBase = forcedBase;
            ownsVersion = forcedBase.FlakListVersion;
            ownsResult = forcedBase.Owns(f);
        }

        return ownsResult;
    }

    public void ClearForcedTarget()
    {
        forcedTarget = null;
        forcedBase = null;
    }

    public void Tick(float deltaSeconds)
    {
        if (unit == null || definition == null || aimer == null) return;
        float dt = Mathf.Max(0f, deltaSeconds);
        FiredThisStep = false;
        ShotLandedThisStep = false;
        if (reloadTimer > 0f) reloadTimer = Mathf.Max(0f, reloadTimer - dt);
        sinceShot += dt;

        // Row 8 support vehicles (and any definition engaging nothing): no weapon, so no target scan, no aim, no fire.
        // Every earlier troop engages at least one domain, so this never applies to them.
        if (!definition.EngagesAnything)
        {
            target = null;
            forcedTarget = null;
            aimer.ClearAim();
            return;
        }

        if (forcedTarget != null && !IsHostileLive(forcedTarget)) forcedTarget = null;
        if (forcedBase != null && !ForcedBaseStillValid()) forcedBase = null;
        scanTimer -= dt;
        if (scanTimer <= 0f)
        {
            scanTimer += definition.targetScanSeconds;
            if (scanTimer <= 0f) scanTimer = definition.targetScanSeconds;
            Reacquire();
        }

        if (target != null && !StillValid(target)) target = null;
        if (flakTarget != null && !FlakStillValid(flakTarget))
        {
            // A destroyed Flak is dropped at once; an attack order moves on to the base's next surviving Flak.
            flakTarget = forcedBase != null ? forcedBase.NearestAttackableFlak(transform.position) : null;
            if (flakTarget == null) forcedBase = null;
        }

        if (target == null && flakTarget != null)
        {
            TickFlak(flakTarget);
            return;
        }

        if (target == null)
        {
            aimer.ClearAim();
            return;
        }

        Vector3 aim = target.AimPoint; // the target's LIVE position, re-read every step
        aimer.AimAt(aim);
        // No confirmed reload (or firepower): the unit tracks targets but holds fire - never a placeholder cadence.
        if (!definition.CanFire || !InWeaponRange(target) || !aimer.IsAimed(definition.aimToleranceDegrees)) return;
        if (reloadTimer <= 0f && UnitAmmunition.CanShoot(unit)) Fire(target);
    }

    /// <summary>Domain of a target (its definition's; Ground without one).</summary>
    public static UnitDomain DomainOf(GroundUnit u) => u != null && u.Definition != null ? u.Definition.domain : UnitDomain.Ground;

    /// <summary>True when this weapon attacks <paramref name="u"/>'s domain.</summary>
    public bool Engages(GroundUnit u) => definition != null && definition.Engages(DomainOf(u));

    /// <summary>Firing range against <paramref name="u"/> (base weapon range x its domain's multiplier).</summary>
    public float WeaponRangeAgainst(GroundUnit u) => definition != null ? definition.WeaponRangeUnityAgainst(DomainOf(u)) : 0f;

    /// <summary>Auto-acquisition range against <paramref name="u"/> (within sight and firing range, or the extended range of a multiplied domain).</summary>
    public float AcquisitionRangeAgainst(GroundUnit u) => definition != null ? definition.AcquisitionRangeUnityAgainst(DomainOf(u)) : 0f;

    public bool InWeaponRange(GroundUnit u) => u != null && FlatDistance(u) <= WeaponRangeAgainst(u);

    private void Reacquire()
    {
        if (forcedTarget != null)
        {
            target = forcedTarget;
            flakTarget = null;
            unit.ChaseForWeapon(forcedTarget, WeaponRangeAgainst(forcedTarget));
            return;
        }

        if (forcedBase != null)
        {
            target = null;
            if (flakTarget == null || !FlakStillValid(flakTarget)) flakTarget = forcedBase.NearestAttackableFlak(transform.position);
            // A troop in a GROUP base attack never chases alone: GroupBaseAttack moves its whole formation.
            if (flakTarget != null) { if (!unit.HoldsFormationAttack) unit.ChaseToward(flakTarget.transform.position, FlakWeaponRange); }
            else forcedBase = null;
            return;
        }

        if (target != null && StillValid(target)) return; // keep a valid target: no thrashing

        target = null;
        scanBuffer.Clear();
        UnitRegistry.QueryRadius(transform.position, definition.MaxAcquisitionRangeUnity, scanBuffer);
        float best = float.MaxValue;
        for (int i = 0; i < scanBuffer.Count; i++)
        {
            GroundUnit u = scanBuffer[i];
            if (u == unit || !IsHostileLive(u) || !Engages(u)) continue;
            float d = FlatDistance(u);
            if (d > AcquisitionRangeAgainst(u)) continue;
            if (d < best) { best = d; target = u; }
        }

        scanBuffer.Clear();
        if (target != null) { flakTarget = null; return; } // units first
        if (flakTarget != null && FlakStillValid(flakTarget)) return;
        flakTarget = AcquireFlak();
    }

    // ------------------------------------------------------------------ Flak targets (Combat Phase 1)

    /// <summary>Firing range against a Flak: the base weapon range (no multiplier).</summary>
    public float FlakWeaponRange => definition != null ? definition.WeaponRangeUnityAgainst(UnitDomain.Ground) : 0f;

    /// <summary>Auto-acquisition range for Flaks: within sight and within normal firing range.</summary>
    public float FlakAcquisitionRange => definition != null ? definition.AcquisitionRangeUnityAgainst(UnitDomain.Ground) : 0f;

    public bool InWeaponRange(FlakHealth f) => f != null && FlatDistanceTo(f.transform.position) <= FlakWeaponRange;

    private bool IsHostileFlak(FlakHealth f) =>
        f != null && f.CanBeAttacked && UnitCombatRules.IsHostile(unit.OwnerId, f.OwnerId);

    private bool FlakStillValid(FlakHealth f) =>
        CanAttackFlaks && IsHostileFlak(f) &&
        ((forcedBase != null && ForcedBaseOwns(f)) || FlatDistanceTo(f.transform.position) <= FlakAcquisitionRange);

    private bool ForcedBaseStillValid() =>
        forcedBase != null && forcedBase.Controller != null && CanAttackFlaks &&
        UnitCombatRules.IsHostile(unit.OwnerId, forcedBase.Controller.OwnerId);

    /// <summary>The nearest hostile attackable Flak within <see cref="FlakAcquisitionRange"/>, or null (none for a troop that cannot damage Flaks).</summary>
    private FlakHealth AcquireFlak()
    {
        if (!CanAttackFlaks) return null;
        float range = FlakAcquisitionRange;
        Vector3 p = transform.position;
        FlakHealth best = null;
        float bestD = float.MaxValue;
        IReadOnlyList<BaseCombatState> bases = BaseCombatState.All;
        for (int b = 0; b < bases.Count; b++)
        {
            BaseCombatState s = bases[b];
            if (s == null || s.Controller == null || !UnitCombatRules.IsHostile(unit.OwnerId, s.Controller.OwnerId)) continue;
            if (BaseCombatState.FlatDistance(p, s.transform.position) > range + s.FlakRadius) continue; // whole base out of reach
            IReadOnlyList<FlakHealth> flaks = s.Flaks;
            for (int i = 0; i < flaks.Count; i++)
            {
                FlakHealth f = flaks[i];
                if (f == null || !f.CanBeAttacked) continue;
                float d = FlatDistanceTo(f.transform.position);
                if (d <= range && d < bestD) { bestD = d; best = f; }
            }
        }

        return best;
    }

    private void TickFlak(FlakHealth flak)
    {
        aimer.AimAt(flak.AimPoint);
        if (!definition.CanFire || !CanAttackFlaks || !InWeaponRange(flak) || !aimer.IsAimed(definition.aimToleranceDegrees)) return;
        if (reloadTimer <= 0f && UnitAmmunition.CanShoot(unit)) FireAtFlak(flak);
    }

    private void FireAtFlak(FlakHealth flak)
    {
        UnitAmmunition.TryConsume(unit, 1); // no effect for unlimited ammunition
        reloadTimer = definition.reloadSeconds;
        ShotsFired++;
        Vector3 from = aimer.MuzzlePosition;
        RecordShot(from);
        LastShotFirepower = UnitCombatRules.DamagePerHit(UnitCombatRules.FirepowerAgainstBase(definition));
        Vector3 tip = BarrelTip(out Vector3 dir);
        CombatProjectile p = CombatProjectiles.LaunchAtFlak(tip, flak, LastShotFirepower, true, VisualProfile(null), unit, this);
        Launch(p, tip, dir, null, flak);
    }

    private float FlatDistanceTo(Vector3 b)
    {
        Vector3 a = transform.position;
        float dx = a.x - b.x, dz = a.z - b.z;
        return Mathf.Sqrt(dx * dx + dz * dz);
    }

    private bool StillValid(GroundUnit u) =>
        IsHostileLive(u) && Engages(u) && (u == forcedTarget || FlatDistance(u) <= AcquisitionRangeAgainst(u));

    private bool IsHostileLive(GroundUnit u) =>
        u != null && u != unit && u.IsAlive && UnitCombatRules.IsHostile(unit.OwnerId, u.OwnerId) &&
        StealthDetection.CanTarget(unit.OwnerId, u);

    private float FlatDistance(GroundUnit u)
    {
        Vector3 a = transform.position, b = u.transform.position;
        float dx = a.x - b.x, dz = a.z - b.z;
        return Mathf.Sqrt(dx * dx + dz * dz);
    }

    private void Fire(GroundUnit victim)
    {
        UnitAmmunition.TryConsume(unit, 1); // no effect for unlimited ammunition
        reloadTimer = definition.reloadSeconds;
        ShotsFired++;
        Vector3 from = aimer.MuzzlePosition;
        RecordShot(from);
        // Per target: the firepower against its domain; a Row 7 effective / other split picks by the target's class (fixed).
        UnitDefinition victimDef = victim.Definition;
        float firepower = UnitCombatRules.RollFirepower(definition.FirepowerAgainstUnit(victimDef), definition.FirepowerMaxAgainstUnit(victimDef), damageRng);
        LastShotFirepower = UnitCombatRules.DamagePerHit(firepower);
        Vector3 tip = BarrelTip(out Vector3 dir);
        CombatProjectile p = CombatProjectiles.LaunchAtUnit(tip, victim, LastShotFirepower, true, VisualProfile(victim), unit, this);
        Launch(p, tip, dir, victim, null);
    }

    private WeaponVisualProfile VisualProfile(GroundUnit victim)
    {
        if (definition.IsAirborne) return AircraftVisuals.ProfileFor(definition, victim != null && AircraftVisuals.IsAir(victim.Domain));
        return presentation != null ? presentation.ShotProfile : WeaponVisuals.For(definition);
    }

    private Vector3 BarrelTip(out Vector3 direction)
    {
        if (presentation != null) return presentation.NextBarrelTip(out direction);
        direction = aimer.FiringDirection;
        return aimer.MuzzlePosition;
    }

    private void Launch(CombatProjectile p, Vector3 tip, Vector3 dir, GroundUnit victim, FlakHealth flak)
    {
        LastProjectile = p;
        LastProjectileOrigin = tip;
        attacked = victim != null ? (object)victim : flak;
        sinceShot = 0f;
        if (presentation != null) presentation.OnShot(tip, dir, victim, flak);
        else CombatEffects.MuzzleFlash(tip, dir, 0f, 0f);
        ShotLaunched?.Invoke(this, p);
    }

    /// <summary>A shot of this weapon landed: report it (the projectile system applied the damage, once).</summary>
    void IProjectileShooter.OnProjectileHit(CombatProjectile projectile, float applied)
    {
        ShotsLanded++;
        ShotLandedThisStep = true;
        // Reference checks: a target destroyed in flight still gets its (zero-damage) report, so every shot reports once.
        if (!ReferenceEquals(projectile.TargetUnit, null)) Fired?.Invoke(this, projectile.TargetUnit, applied);
        else if (!ReferenceEquals(projectile.TargetFlak, null)) FiredAtFlak?.Invoke(this, projectile.TargetFlak, applied);
    }

    private void RecordShot(Vector3 from)
    {
        FiredThisStep = true;
        LastShotOrigin = from;
        Vector3 dir = aimer.Turret != null ? aimer.Turret.forward : aimer.FiringDirection;
        dir.y = 0f;
        LastShotDirection = dir.sqrMagnitude > 1e-10f ? dir.normalized : transform.forward;
    }
}
