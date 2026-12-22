using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>Receives the result of a damage-carrying projectile it launched.</summary>
public interface IProjectileShooter
{
    /// <summary>The projectile reached its target and <paramref name="applied"/> damage was removed (0 when the target was already gone).</summary>
    void OnProjectileHit(CombatProjectile projectile, float applied);
}

/// <summary>One projectile in flight (pooled; never keep a reference after <see cref="CombatProjectiles.Impacted"/>).</summary>
public sealed class CombatProjectile
{
    public int Serial { get; internal set; }
    public WeaponVisualProfile Profile { get; internal set; }
    /// <summary>World point it left (the barrel tip).</summary>
    public Vector3 Origin { get; internal set; }
    /// <summary>Current position on its path.</summary>
    public Vector3 Position { get; internal set; }
    /// <summary>The locked target: a unit, or a Flak (exactly one is set).</summary>
    public GroundUnit TargetUnit { get; internal set; }
    public FlakHealth TargetFlak { get; internal set; }
    /// <summary>Damage it applies on arrival, or 0 for a visual-only round (the extra rounds of a burst or salvo).</summary>
    public float Damage { get; internal set; }
    public bool CarriesDamage { get; internal set; }
    public GroundUnit Attacker { get; internal set; }
    public IProjectileShooter Shooter { get; internal set; }
    /// <summary>Seconds from launch to impact (fixed at launch from the distance and the profile's speed).</summary>
    public float Duration { get; internal set; }
    public float Elapsed { get; internal set; }
    /// <summary>Where the target was last seen (the impact point if the target disappears in flight).</summary>
    public Vector3 TargetPoint { get; internal set; }
    public bool Impacted { get; internal set; }
    /// <summary>Damage actually removed at impact (after it impacted).</summary>
    public float AppliedDamage { get; internal set; }

    internal float arcHeight;
    /// <summary>Apex height of its arc above the straight line (0 for a flat shot).</summary>
    public float ArcHeight => arcHeight;
    internal float trailTimer;
    /// <summary>Bomb still under the aircraft: longest time it stays there, until the run has brought the aircraft near the target.</summary>
    internal float aboard;
    public bool IsAboard => aboard > 0f;
    internal LineRenderer line;

    /// <summary>True while the locked target still exists and can take damage.</summary>
    public bool TargetAlive => TargetUnit != null ? TargetUnit.IsAlive : (TargetFlak != null && TargetFlak.CanBeAttacked);

    internal Vector3 LiveTargetPoint()
    {
        if (TargetUnit != null) return TargetUnit.BodyPoint;
        if (TargetFlak != null) return TargetFlak.AimPoint;
        return TargetPoint;
    }
}

/// <summary>
/// Combat Visuals Stage 2 (2026-12-09): the projectile system. A shot no longer hits instantly: the weapon launches a
/// projectile from its actual barrel tip, it travels visibly to its LOCKED target, and the shot's damage (computed by
/// the weapon at firing time, exactly as before: UnitDefinition / UnitCombatRules stay authoritative) is applied ONCE,
/// to that same target, when it arrives (user decision 2026-12-09, recommendation 7).
///
///   - Path: from the origin to the target's LIVE aim point, re-read every step, so a projectile never misses or
///     switches to another target; ballistic weapons add an arc (apex = arcFraction x flat distance). Flight time is
///     fixed at launch (distance / speed), so travel is deterministic.
///   - If the target dies or disappears in flight, the projectile finishes at the last seen point with an impact
///     effect and applies nothing (a dead target takes no damage in any case).
///   - Visual-only rounds (extra rounds of a burst or a rocket salvo) carry no damage, so nothing is ever applied twice.
///   - Ticked by UnitSystemDriver.Tick after the units (no Update of its own), so tests step it exactly.
///   - Visuals: one pooled LineRenderer streak per projectile in flight, created in play mode only and hidden when not
///     worth drawing (CombatEffects culling); the simulation runs whatever is drawn.
/// </summary>
public static class CombatProjectiles
{
    private static readonly List<CombatProjectile> active = new List<CombatProjectile>(128);

    /// <summary>Projectiles currently in flight (read-only; tests and performance checks).</summary>
    public static int ActiveCount => active.Count;
    private static readonly Stack<CombatProjectile> pool = new Stack<CombatProjectile>(128);
    private static readonly Stack<LineRenderer> linePool = new Stack<LineRenderer>(64);
    private static Transform lineRoot;
    private static int nextSerial = 1;

    /// <summary>Raised when a projectile arrives (after damage was applied).</summary>
    public static event Action<CombatProjectile> Impacted;
    /// <summary>Raised when a projectile is launched.</summary>
    public static event Action<CombatProjectile> Launched;

    public static IReadOnlyList<CombatProjectile> Active => active;
    public static int Launches { get; private set; }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetForPlaySession()
    {
        active.Clear();
        pool.Clear();
        linePool.Clear();
        lineRoot = null;
        Impacted = null;
        Launched = null;
        nextSerial = 1;
        Launches = 0;
    }

    /// <summary>Drops every projectile in flight without applying anything (tests, world reset).</summary>
    public static void Clear()
    {
        for (int i = active.Count - 1; i >= 0; i--) Recycle(active[i]);
        active.Clear();
    }

    /// <summary>Launches a projectile at a unit. <paramref name="damage"/> &gt; 0 makes it carry the shot's damage.</summary>
    public static CombatProjectile LaunchAtUnit(Vector3 origin, GroundUnit target, float damage, bool carriesDamage,
                                                WeaponVisualProfile profile, GroundUnit attacker, IProjectileShooter shooter)
    {
        if (target == null) return null;
        CombatProjectile p = Take(origin, profile, attacker, shooter, damage, carriesDamage);
        p.TargetUnit = target;
        p.TargetPoint = target.BodyPoint;
        return Begin(p);
    }

    /// <summary>Launches a projectile at a Flak.</summary>
    public static CombatProjectile LaunchAtFlak(Vector3 origin, FlakHealth target, float damage, bool carriesDamage,
                                                WeaponVisualProfile profile, GroundUnit attacker, IProjectileShooter shooter)
    {
        if (target == null) return null;
        CombatProjectile p = Take(origin, profile, attacker, shooter, damage, carriesDamage);
        p.TargetFlak = target;
        p.TargetPoint = target.AimPoint;
        return Begin(p);
    }

    /// <summary>Flight time of a shot from <paramref name="origin"/> to <paramref name="target"/> (path length / speed). Pure.</summary>
    public static float FlightTime(Vector3 origin, Vector3 target, WeaponVisualProfile profile)
    {
        if (profile.IsBomb) return profile.fallSeconds;
        float d = Vector3.Distance(origin, target);
        if (profile.arcFraction > 0f)
        {
            // Arc length of a parabola of apex h over flat distance d, approximated (exact enough for timing).
            float flat = new Vector2(target.x - origin.x, target.z - origin.z).magnitude;
            float h = profile.arcFraction * flat;
            d = Mathf.Sqrt(d * d + 16f / 3f * h * h);
        }

        return profile.projectileSpeed > 0f ? d / profile.projectileSpeed : 0f;
    }

    /// <summary>Point of a path at progress <paramref name="t"/> (0..1): straight line plus the arc. Pure.</summary>
    public static Vector3 PathPoint(Vector3 origin, Vector3 target, float arcHeight, float t)
    {
        Vector3 p = Vector3.LerpUnclamped(origin, target, t);
        p.y += arcHeight * 4f * t * (1f - t);
        return p;
    }

    private static CombatProjectile Take(Vector3 origin, WeaponVisualProfile profile, GroundUnit attacker, IProjectileShooter shooter, float damage, bool carries)
    {
        CombatProjectile p = pool.Count > 0 ? pool.Pop() : new CombatProjectile();
        p.Serial = nextSerial++;
        p.Profile = profile;
        p.Origin = origin;
        p.Position = origin;
        p.Attacker = attacker;
        p.Shooter = shooter;
        p.CarriesDamage = carries && damage > 0f;
        p.Damage = p.CarriesDamage ? damage : 0f;
        p.TargetUnit = null;
        p.TargetFlak = null;
        p.Elapsed = 0f;
        p.Impacted = false;
        p.AppliedDamage = 0f;
        p.trailTimer = 0f;
        p.aboard = 0f;
        return p;
    }

    private static CombatProjectile Begin(CombatProjectile p)
    {
        Vector3 target = p.TargetPoint;
        p.Duration = FlightTime(p.Origin, target, p.Profile);
        float flat = new Vector2(target.x - p.Origin.x, target.z - p.Origin.z).magnitude;
        p.arcHeight = p.Profile.arcFraction * flat;
        if (p.Profile.IsBomb)
        {
            p.arcHeight = BombArc(p.Origin, target);
            // The attack is made: its bomb leaves the aircraft over the target (at once when the run is there already).
            if (p.Attacker != null && p.Attacker.Flight != null) p.aboard = p.Attacker.Flight.BombDelay(target);
        }

        active.Add(p);
        Launches++;
        Launched?.Invoke(p);
        return p;
    }

    /// <summary>Makes <see cref="PathPoint"/> a fall from rest: height lost = drop x t squared.</summary>
    private static float BombArc(Vector3 from, Vector3 to) => Mathf.Max(0f, from.y - to.y) * 0.25f;

    /// <summary>A bomb still aboard stays under its aircraft; it is released over the target, after its longest wait, or when the aircraft is lost.</summary>
    private static bool StaysAboard(CombatProjectile p, float dt)
    {
        if (p.aboard <= 0f) return false;
        p.aboard -= dt;
        AircraftFlight f = p.Attacker != null && p.Attacker.IsAlive ? p.Attacker.Flight : null;
        if (f != null) p.Origin = p.Position = f.BombBay;
        if (f != null && p.aboard > 0f && !f.IsOverRelease(p.TargetPoint)) return true;
        p.aboard = 0f;
        p.arcHeight = BombArc(p.Origin, p.TargetPoint);
        f?.OnBombReleased();
        return false;
    }

    /// <summary>Advances every projectile; impacts apply damage (once) and raise <see cref="Impacted"/>.</summary>
    public static void Tick(float deltaSeconds)
    {
        if (!(deltaSeconds >= 0f) || active.Count == 0) return;
        for (int i = 0; i < active.Count; i++)
        {
            CombatProjectile p = active[i];
            if (p.TargetAlive) p.TargetPoint = p.LiveTargetPoint();
            if (StaysAboard(p, deltaSeconds)) continue;
            p.Elapsed += deltaSeconds;
            float t = p.Duration > 0f ? Mathf.Clamp01(p.Elapsed / p.Duration) : 1f;
            Vector3 previous = p.Position;
            p.Position = PathPoint(p.Origin, p.TargetPoint, p.arcHeight, t);
            if (t < 1f)
            {
                DrawFlight(p, previous, deltaSeconds);
                continue;
            }

            Impact(p, previous);
        }

        for (int i = active.Count - 1; i >= 0; i--)
        {
            if (!active[i].Impacted) continue;
            Recycle(active[i]);
            active.RemoveAt(i);
        }
    }

    private static void Impact(CombatProjectile p, Vector3 previous)
    {
        p.Impacted = true;
        p.Position = p.TargetPoint;
        float applied = 0f;
        if (p.CarriesDamage)
        {
            GroundUnit attacker = p.Attacker != null ? p.Attacker : null; // a destroyed shooter's shell still lands
            if (p.TargetUnit != null && p.TargetUnit.IsAlive && p.TargetUnit.Health != null) applied = p.TargetUnit.Health.TakeDamage(p.Damage, attacker);
            else if (p.TargetFlak != null) applied = p.TargetFlak.TakeDamage(p.Damage, attacker);
        }

        p.AppliedDamage = applied;
        ImpactSurface surface = p.Profile.IsBallistic || p.Profile.IsBomb ? ImpactSurface.Ground : (p.TargetFlak != null ? ImpactSurface.Structure : ImpactSurface.Vehicle);
        CombatEffects.Impact(p.TargetPoint, p.TargetPoint - previous, surface, p.Profile.impactSize);
        if (p.CarriesDamage && p.Shooter != null && !(p.Shooter is UnityEngine.Object o && o == null))
        {
            try { p.Shooter.OnProjectileHit(p, applied); }
            catch (Exception e) { Debug.LogException(e); }
        }

        Impacted?.Invoke(p);
    }

    private static void DrawFlight(CombatProjectile p, Vector3 previous, float dt)
    {
        if (p.Profile.IsBomb)
        {
            float d = Mathf.Max(p.Duration, 1e-3f), t = p.Elapsed / d;
            Vector3 fall = p.TargetPoint - p.Origin;
            fall.y += 4f * p.arcHeight * (1f - 2f * t); // derivative of PathPoint
            AircraftEffects.AddBomb(p.Position, fall, p.Profile.bombLength);
            return;
        }

        if (!Application.isPlaying || p.Profile.streakWidth <= 0f) return;
        if (p.Profile.smokeTrail)
        {
            p.trailTimer -= dt;
            if (p.trailTimer <= 0f)
            {
                p.trailTimer = 0.03f;
                CombatEffects.TrailPuff(p.Position, p.Profile.impactSize * 0.35f);
            }
        }

        bool draw = CombatEffects.IsWorthDrawing(p.Position, Mathf.Max(p.Profile.streakLength * 0.5f, p.Profile.streakWidth * 4f));
        if (!draw)
        {
            if (p.line != null) p.line.enabled = false;
            return;
        }

        if (p.line == null) p.line = TakeLine(p.Profile);
        if (p.line == null) return;
        Vector3 dir = p.Position - previous;
        float moved = dir.magnitude;
        if (moved < 1e-5f) dir = p.TargetPoint - p.Position;
        dir = dir.sqrMagnitude > 1e-10f ? dir.normalized : Vector3.forward;
        float travelled = Vector3.Distance(p.Origin, p.Position);
        Vector3 tail = p.Position - dir * Mathf.Min(p.Profile.streakLength, travelled);
        p.line.SetPosition(0, tail);
        p.line.SetPosition(1, p.Position);
        p.line.enabled = true;
    }

    private static LineRenderer TakeLine(WeaponVisualProfile profile)
    {
        Material mat = CombatEffects.StreakMaterial;
        if (mat == null) return null;
        LineRenderer lr = null;
        while (linePool.Count > 0 && lr == null) lr = linePool.Pop();
        if (lr == null)
        {
            if (lineRoot == null)
            {
                var root = new GameObject("Combat Projectiles");
                UnityEngine.Object.DontDestroyOnLoad(root);
                lineRoot = root.transform;
            }

            var go = new GameObject("Projectile");
            go.transform.SetParent(lineRoot, false);
            lr = go.AddComponent<LineRenderer>();
            lr.useWorldSpace = true;
            lr.positionCount = 2;
            lr.sharedMaterial = mat;
            lr.numCapVertices = 2;
            lr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            lr.receiveShadows = false;
        }

        lr.startWidth = profile.streakWidth * 0.35f; // thin tail ...
        lr.endWidth = profile.streakWidth;           // ... bright head
        Color head = profile.tracerColour;
        Color tail = new Color(head.r, head.g * 0.8f, head.b * 0.6f, 0f);
        lr.startColor = tail;
        lr.endColor = head;
        lr.gameObject.SetActive(true);
        return lr;
    }

    private static void Recycle(CombatProjectile p)
    {
        if (p.line != null)
        {
            p.line.enabled = false;
            linePool.Push(p.line);
            p.line = null;
        }

        p.TargetUnit = null;
        p.TargetFlak = null;
        p.Attacker = null;
        p.Shooter = null;
        pool.Push(p);
    }
}
