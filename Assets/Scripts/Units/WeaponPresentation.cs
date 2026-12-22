using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Combat Visuals Stage 2 (2026-12-09): how ONE troop's weapon looks when it fires. Presentation only: it never decides
/// whether, when or at what the unit fires, nor the damage (UnitWeapon does, unchanged); it is told about each shot and
/// shows it.
///
///   - BARRELS: the troop's measured Muzzle (TankModelBuilder) is the barrel tip. A multi-barrel weapon (WeaponVisuals
///     barrel grid: Wirbelwind 2x2, Type 98 twin, rocket racks) spreads its rounds over a grid centred on that tip,
///     sized from the gun mesh, in the gun's frame, so every round leaves a barrel and follows the turret.
///   - ROUNDS: the first round of a shot carries the shot's damage (UnitWeapon launches it); the remaining rounds of a
///     burst or salvo are visual only, launched <see cref="WeaponVisualProfile.roundInterval"/> apart at the same target,
///     each with its own muzzle flash.
///   - ELEVATION (ballistic weapons: artillery, rockets): while the unit has a target the gun elevates to the launch
///     angle of its arc (WeaponVisualProfile.LaunchElevationDegrees) at <see cref="ElevationDegreesPerSecond"/>, and
///     returns to level when it has none. The gun pivots about its mantlet (its own pivot); the Muzzle is the gun's
///     child, so rounds leave the raised barrel. Yaw aim and the firing gate are untouched.
///   - RECOIL stays with VehicleAnimator (driven by UnitWeapon.ShotLaunched).
/// Added at runtime by GroundUnit (no prefab change); ticked by GroundUnit after the animator.
/// </summary>
[DisallowMultipleComponent]
[AddComponentMenu("")]
public sealed class WeaponPresentation : MonoBehaviour
{
    public const float ElevationDegreesPerSecond = 40f;
    /// <summary>Flattest arc a ballistic shot ever flies (apex / flat distance), e.g. when it fires before the barrel is fully up.</summary>
    public const float MinArcFraction = 0.04f;

    private struct PendingRound
    {
        public float delay;
        public GroundUnit unitTarget;
        public FlakHealth flakTarget;
    }

    private GroundUnit unit;
    private TurretAimer aimer;
    private WeaponVisualProfile profile;
    private Transform gun;
    private Quaternion gunRestRotation;
    private Vector3[] barrelOffsets = new Vector3[0]; // gun-local offsets from the muzzle
    private int nextBarrel;
    private float elevation;
    private readonly List<PendingRound> pending = new List<PendingRound>(8);

    public WeaponVisualProfile Profile => profile;

    /// <summary>
    /// The profile a shot fired NOW uses: a ballistic shot's arc follows the barrel's actual elevation (launch angle
    /// atan(4 h / d) = the elevation, so h / d = tan(elevation) / 4, at least <see cref="MinArcFraction"/>), so the shell
    /// always leaves along the barrel. Flat weapons are unchanged.
    /// </summary>
    public WeaponVisualProfile ShotProfile
    {
        get
        {
            if (!profile.IsBallistic) return profile;
            WeaponVisualProfile p = profile;
            p.arcFraction = ArcFractionFor(elevation);
            return p;
        }
    }

    /// <summary>Arc fraction of a ballistic shot fired at <paramref name="elevationDegrees"/>. Pure.</summary>
    public static float ArcFractionFor(float elevationDegrees) =>
        Mathf.Max(MinArcFraction, Mathf.Tan(Mathf.Clamp(elevationDegrees, 0f, 80f) * Mathf.Deg2Rad) / 4f);
    public float ElevationDegrees => elevation;
    /// <summary>The gun's rest rotation on its mount (before any elevation).</summary>
    public Quaternion GunRestRotation => gunRestRotation;
    public int BarrelCount => barrelOffsets.Length;
    public int PendingRounds => pending.Count;

    public void Configure(GroundUnit owner, TurretAimer turretAimer, WeaponVisualProfile visual)
    {
        unit = owner;
        aimer = turretAimer;
        profile = visual;
        if (gun != null) gun.localRotation = gunRestRotation;
        gun = aimer != null ? aimer.Gun : null;
        gunRestRotation = gun != null ? gun.localRotation : Quaternion.identity;
        elevation = 0f;
        nextBarrel = 0;
        pending.Clear();
        barrelOffsets = BuildBarrelOffsets(gun, aimer != null ? aimer.Muzzle : null, visual);
    }

    /// <summary>World position of barrel <paramref name="index"/>'s tip (the Muzzle itself for a single barrel).</summary>
    public Vector3 BarrelTip(int index)
    {
        Transform m = aimer != null ? aimer.Muzzle : null;
        Vector3 basePoint = aimer != null ? aimer.MuzzlePosition : transform.position;
        if (barrelOffsets.Length == 0 || gun == null || m == null) return basePoint;
        Vector3 o = barrelOffsets[((index % barrelOffsets.Length) + barrelOffsets.Length) % barrelOffsets.Length];
        return basePoint + gun.TransformVector(o);
    }

    /// <summary>The next barrel's tip (cycles through the grid) and the bore direction.</summary>
    public Vector3 NextBarrelTip(out Vector3 direction)
    {
        direction = aimer != null ? aimer.FiringDirection : transform.forward;
        Vector3 p = BarrelTip(nextBarrel);
        nextBarrel = barrelOffsets.Length > 0 ? (nextBarrel + 1) % barrelOffsets.Length : 0;
        return p;
    }

    /// <summary>UnitWeapon fired: flash at the barrel used, and queue the visual-only rest of the burst / salvo.</summary>
    public void OnShot(Vector3 barrelTip, Vector3 direction, GroundUnit unitTarget, FlakHealth flakTarget)
    {
        if (unit.Flight != null)
        {
            bool air = unitTarget != null && AircraftVisuals.IsAir(unitTarget.Domain);
            profile = AircraftVisuals.ProfileFor(unit.Definition, air); // bombs, guns or the two lines, by what is attacked
        }

        CombatEffects.MuzzleFlash(barrelTip, direction, profile.muzzleFlashSize, profile.muzzleSmokeSize);
        for (int i = 1; i < profile.roundsPerShot; i++)
        {
            pending.Add(new PendingRound { delay = profile.roundInterval * i, unitTarget = unitTarget, flakTarget = flakTarget });
        }
    }

    public void Tick(float deltaSeconds)
    {
        float dt = Mathf.Max(0f, deltaSeconds);
        TickRounds(dt);
        if (gun == null || !profile.IsBallistic) return;
        float desired = aimer != null && aimer.HasTarget ? profile.LaunchElevationDegrees : 0f;
        float next = Mathf.MoveTowards(elevation, desired, ElevationDegreesPerSecond * dt);
        if (Mathf.Approximately(next, elevation)) return;
        elevation = next;
        gun.localRotation = gunRestRotation * Quaternion.Euler(-elevation, 0f, 0f);
    }

    private void TickRounds(float dt)
    {
        for (int i = pending.Count - 1; i >= 0; i--)
        {
            PendingRound r = pending[i];
            r.delay -= dt;
            if (r.delay > 0f) { pending[i] = r; continue; }
            pending.RemoveAt(i);
            bool unitOk = r.unitTarget != null && r.unitTarget.IsAlive;
            bool flakOk = r.flakTarget != null && r.flakTarget.CanBeAttacked;
            if (!unitOk && !flakOk) continue; // the target is gone: the rest of the burst is not shown
            Vector3 tip = NextBarrelTip(out Vector3 dir);
            CombatEffects.MuzzleFlash(tip, dir, profile.muzzleFlashSize * 0.85f, profile.muzzleSmokeSize * 0.5f);
            if (unitOk) CombatProjectiles.LaunchAtUnit(tip, r.unitTarget, 0f, false, ShotProfile, unit, null);
            else CombatProjectiles.LaunchAtFlak(tip, r.flakTarget, 0f, false, ShotProfile, unit, null);
        }
    }

    /// <summary>
    /// Barrel grid offsets (gun-local) centred on the muzzle: columns across the gun's width, rows up its height,
    /// spanning barrelSpanX / barrelSpanY of the gun mesh's size. A single barrel gives one zero offset. Pure of state.
    /// </summary>
    public static Vector3[] BuildBarrelOffsets(Transform gun, Transform muzzle, WeaponVisualProfile p)
    {
        int cols = Mathf.Max(1, p.barrelColumns), rows = Mathf.Max(1, p.barrelRows);
        var result = new Vector3[cols * rows];
        Vector3 size = Vector3.zero;
        MeshFilter mf = gun != null ? gun.GetComponent<MeshFilter>() : null;
        if (mf != null && mf.sharedMesh != null) size = mf.sharedMesh.bounds.size;
        float spanX = size.x * p.barrelSpanX, spanY = size.y * p.barrelSpanY;
        int k = 0;
        // Order: alternate sides first (left/right, then the next row), so successive rounds visibly alternate.
        for (int r = 0; r < rows; r++)
        {
            for (int c = 0; c < cols; c++)
            {
                int col = (c % 2 == 0) ? c / 2 : cols - 1 - c / 2;
                float x = cols > 1 ? (col / (float)(cols - 1) - 0.5f) * spanX : 0f;
                float y = rows > 1 ? (0.5f - r / (float)(rows - 1)) * spanY : 0f;
                result[k++] = new Vector3(x, y, 0f);
            }
        }

        return result;
    }

    private void OnDisable()
    {
        pending.Clear();
    }
}
