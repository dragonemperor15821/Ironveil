using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Target acquisition and firing for any turreted unit, driven entirely by its UnitDefinition:
///   - scans for the nearest HOSTILE live unit within sight range every targetScanSeconds (staggered per unit,
///     through UnitRegistry's spatial grid: no per-frame searches), keeping a still-valid target;
///   - the turret (TurretAimer) traverses toward the target; the hull is never turned to aim;
///   - fires only when the target is within weapon range, the gun points at it (aim tolerance) and the reload is done,
///     and only for a unit whose firepower vs troops AND reload are confirmed (UnitDefinition.CanFire); a unit with an
///     unresolved reload tracks targets but holds fire;
///   - a shot starts at the muzzle and hits the target for the definition's firepower (UnitCombatRules: armour is hit
///     points, so no reduction); a short tracer line from the muzzle shows it.
/// An explicit attack order (forced target) is kept until the target dies and makes the unit close to weapon range.
/// IRONVEIL had no projectile system; this is an instant-hit model (no travel time, no misses).
///
/// Target domains (2026-12-04, anti-air troops): a unit engages only targets whose domain (Ground / Helicopter /
/// Aircraft, from the target's definition) its own definition engages (UnitDefinition.Engages), and the damage is the
/// firepower against that domain. Ranges are per domain and always derived from the definition (never stored or
/// multiplied on the weapon, so nothing can stack on reacquisition): firing needs the target within
/// WeaponRangeUnityAgainst(domain) (base weapon range x the domain's multiplier); auto-acquisition and keeping a target
/// use AcquisitionRangeUnityAgainst(domain) (the sight range, or the extended engagement range of a multiplied domain).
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
/// other category; there is no fallback damage. Buildings and bases are not units, so no weapon can ever target them.
/// The reload timer belongs to each weapon, counts down every step and is set only by a shot: moving, turning,
/// changing or losing targets never resets it.
/// </summary>
[DisallowMultipleComponent]
public sealed class UnitWeapon : MonoBehaviour
{
    [Tooltip("Material of the shot tracer (assigned by the prefab, so it is included in builds).")]
    [SerializeField] private Material tracerMaterial;
    [SerializeField] private float tracerSeconds = 0.08f;
    [SerializeField] private float tracerWidth = 0.035f;

    private static readonly List<GroundUnit> scanBuffer = new List<GroundUnit>(32);

    private GroundUnit unit;
    private UnitDefinition definition;
    private TurretAimer aimer;
    private float scanTimer;
    private float reloadTimer;
    private GroundUnit target;
    private GroundUnit forcedTarget;
    private LineRenderer tracer;
    private float tracerTimer;
    private System.Random damageRng;

    /// <summary>Raised for every shot: (weapon, target, damage applied).</summary>
    public event Action<UnitWeapon, GroundUnit, float> Fired;

    public GroundUnit Target => target;
    public GroundUnit ForcedTarget => forcedTarget;
    public int ShotsFired { get; private set; }
    /// <summary>Damage rolled for the last shot (before the target's health clamps it).</summary>
    public float LastShotFirepower { get; private set; }
    public float ReloadRemaining => reloadTimer;
    public Material TracerMaterial { get => tracerMaterial; set => tracerMaterial = value; }
    public LineRenderer Tracer => tracer;
    /// <summary>True on the step in which the weapon fired.</summary>
    public bool FiredThisStep { get; private set; }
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
        // Per-unit damage stream (firepower ranges only): reproducible for a given serial, independent between units.
        damageRng = new System.Random(unchecked((owner != null ? owner.Serial : 0) * 486187739 + 17));
    }

    /// <summary>Tests: reseeds this weapon's damage stream.</summary>
    public void SeedDamage(int seed) => damageRng = new System.Random(seed);

    /// <summary>Attack order: engage this unit (if hostile) until it dies, closing to weapon range.</summary>
    public bool SetForcedTarget(GroundUnit enemy)
    {
        if (!IsHostileLive(enemy) || !Engages(enemy)) return false;
        forcedTarget = enemy;
        target = enemy;
        return true;
    }

    public void ClearForcedTarget() => forcedTarget = null;

    public void Tick(float deltaSeconds)
    {
        if (unit == null || definition == null || aimer == null) return;
        float dt = Mathf.Max(0f, deltaSeconds);
        FiredThisStep = false;
        if (reloadTimer > 0f) reloadTimer = Mathf.Max(0f, reloadTimer - dt);
        UpdateTracer(dt);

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
        scanTimer -= dt;
        if (scanTimer <= 0f)
        {
            scanTimer += definition.targetScanSeconds;
            if (scanTimer <= 0f) scanTimer = definition.targetScanSeconds;
            Reacquire();
        }

        if (target != null && !StillValid(target)) target = null;
        if (target == null)
        {
            aimer.ClearAim();
            return;
        }

        Vector3 aim = target.AimPoint; // the target's LIVE position, re-read every step
        aimer.AimAt(aim);
        // No confirmed reload (or firepower): the unit tracks targets but holds fire - never a placeholder cadence.
        if (!definition.CanFire || !InWeaponRange(target) || !aimer.IsAimed(definition.aimToleranceDegrees)) return;
        if (reloadTimer <= 0f) Fire(target);
    }

    /// <summary>Domain of a target (its definition's; Ground without one).</summary>
    public static UnitDomain DomainOf(GroundUnit u) => u != null && u.Definition != null ? u.Definition.domain : UnitDomain.Ground;

    /// <summary>True when this weapon attacks <paramref name="u"/>'s domain.</summary>
    public bool Engages(GroundUnit u) => definition != null && definition.Engages(DomainOf(u));

    /// <summary>Firing range against <paramref name="u"/> (base weapon range x its domain's multiplier).</summary>
    public float WeaponRangeAgainst(GroundUnit u) => definition != null ? definition.WeaponRangeUnityAgainst(DomainOf(u)) : 0f;

    /// <summary>Auto-acquisition range against <paramref name="u"/> (sight, or the extended range of a multiplied domain).</summary>
    public float AcquisitionRangeAgainst(GroundUnit u) => definition != null ? definition.AcquisitionRangeUnityAgainst(DomainOf(u)) : 0f;

    public bool InWeaponRange(GroundUnit u) => u != null && FlatDistance(u) <= WeaponRangeAgainst(u);

    private void Reacquire()
    {
        if (forcedTarget != null)
        {
            target = forcedTarget;
            unit.ChaseForWeapon(forcedTarget, WeaponRangeAgainst(forcedTarget));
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
    }

    private bool StillValid(GroundUnit u) =>
        IsHostileLive(u) && Engages(u) && (u == forcedTarget || FlatDistance(u) <= AcquisitionRangeAgainst(u));

    private bool IsHostileLive(GroundUnit u) =>
        u != null && u != unit && u.IsAlive && UnitCombatRules.IsHostile(unit.OwnerId, u.OwnerId);

    private float FlatDistance(GroundUnit u)
    {
        Vector3 a = transform.position, b = u.transform.position;
        float dx = a.x - b.x, dz = a.z - b.z;
        return Mathf.Sqrt(dx * dx + dz * dz);
    }

    private void Fire(GroundUnit victim)
    {
        reloadTimer = definition.reloadSeconds;
        ShotsFired++;
        Vector3 from = aimer.MuzzlePosition;
        Vector3 to = victim.AimPoint;
        RecordShot(from);
        ShowTracer(from, to);
        // Per target: the firepower against its domain; a Row 7 effective / other split picks by the target's class (fixed).
        UnitDefinition victimDef = victim.Definition;
        float firepower = UnitCombatRules.RollFirepower(definition.FirepowerAgainstUnit(victimDef), definition.FirepowerMaxAgainstUnit(victimDef), damageRng);
        LastShotFirepower = UnitCombatRules.DamagePerHit(firepower);
        float applied = victim.Health != null ? victim.Health.TakeDamage(LastShotFirepower, unit) : 0f;
        Fired?.Invoke(this, victim, applied);
    }

    private void RecordShot(Vector3 from)
    {
        FiredThisStep = true;
        LastShotOrigin = from;
        Vector3 dir = aimer.Turret != null ? aimer.Turret.forward : aimer.FiringDirection;
        dir.y = 0f;
        LastShotDirection = dir.sqrMagnitude > 1e-10f ? dir.normalized : transform.forward;
    }

    private void ShowTracer(Vector3 from, Vector3 to)
    {
        if (!Application.isPlaying || tracerMaterial == null) return;
        if (tracer == null)
        {
            var go = new GameObject("Shot Tracer");
            go.transform.SetParent(transform, false);
            tracer = go.AddComponent<LineRenderer>();
            tracer.useWorldSpace = true;
            tracer.positionCount = 2;
            tracer.sharedMaterial = tracerMaterial;
            tracer.startWidth = tracerWidth;
            tracer.endWidth = tracerWidth * 0.4f;
            tracer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            tracer.receiveShadows = false;
        }

        tracer.SetPosition(0, from);
        tracer.SetPosition(1, to);
        tracer.enabled = true;
        tracerTimer = tracerSeconds;
    }

    private void UpdateTracer(float dt)
    {
        if (tracer == null || !tracer.enabled) return;
        tracerTimer -= dt;
        if (tracerTimer <= 0f) tracer.enabled = false;
    }
}
