using UnityEngine;

/// <summary>What an aircraft's visible flight is doing.</summary>
public enum AircraftFlightMode
{
    /// <summary>No order: circling round its station.</summary>
    Circling = 0,
    /// <summary>Under way to a destination or into range.</summary>
    Travelling = 1,
    /// <summary>Attack runs over a target that is not in the air.</summary>
    AttackRun = 2,
    /// <summary>Pursuit of an aircraft.</summary>
    Dogfight = 3,
    /// <summary>Rolling out of the hangar and taking off.</summary>
    TakingOff = 4,
}

/// <summary>
/// The visible flight of ONE aircraft (2026-12-20). It never stands still: speed, turn rate, bank and pitch are limited and
/// smoothed, so it always flies forward along curves.
///
/// GAMEPLAY STAYS ON THE UNIT ROOT. The root is the aircraft's station: GroundMover moves it under orders exactly as before,
/// and range, aim, reload, Flak bands, stealth and vision are measured from it, so no combat result depends on this class.
/// What flies is the model ("Airframe") with the gun, the pick collider and the selection ring; projectiles, labels and
/// effects use <see cref="Position"/>. In turn the flight follows the weapon: an attack run is timed to pass over the
/// target when the weapon has reloaded, and bombs, gun lines and the Ho 229's visibility come only from its real attacks.
///
/// Every aircraft has its own circle, altitude, speed, side and run offset (from its serial), so groups do not move in step.
/// Stepped by AircraftFlightSystem (no Update, no Animator, no allocation per step).
/// </summary>
public sealed class AircraftFlight
{
    private const float MaxStep = 0.05f;
    private const float SnapDistance = 60f;
    private const float GroundSampleSeconds = 0.2f;
    private const float MinClearance = 1.2f;
    /// <summary>Opacity of a Ho 229 that is not attacking.</summary>
    public const float CloakedOpacity = 0.35f;
    public const float RevealSeconds = 0.35f, CloakSeconds = 0.8f;
    /// <summary>The Ho 229 stays solid this long after the last moment of an attack.</summary>
    public const float RevealHoldSeconds = 0.5f;

    private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
    private static MaterialPropertyBlock block;

    private readonly GroundUnit unit;
    private readonly UnitDefinition definition;
    private readonly Transform root, body, gun;
    private readonly BoxCollider box;
    private readonly Vector3 boxCentre;
    private const float BoxStep = 0.05f;
    private const int BoxRefreshSteps = 8;
    private Vector3 boxAt;
    private int boxAge;
    private bool boxPlaced;
    private float appliedScale = float.NaN;
    private readonly Vector3 bodyOffset;
    private readonly Quaternion bodyRotation = Quaternion.identity;
    private readonly MeshRenderer renderer;
    private readonly Material solid, cloaked;

    // its own habits
    private readonly float circleRadius, circleSpeed, circleSide, height, phase, lateral, trail;
    // the attack pattern of its type
    private readonly float runSpeed, runTurn, runExtend, runPeriods, releaseLead, runFarthest;

    private Vector3 position;
    private float yaw, turn, speed, bank, pitch, climb;
    /// <summary>Longest a bomb (and its damage) waits under the aircraft for the release point.</summary>
    public const float MaxBombDelay = 1.6f;
    private const float TurnLagSeconds = 0.2f; // rolling into and out of the turn
    private float passDue;
    private float groundY, groundTimer, time, turnSide = 1f, breakYaw, breakSeconds;
    private bool started, hasGround, breaking;
    private Vector3 lastTarget;
    private bool hadTarget;
    private Vector3 targetVelocity;
    private int bombsLeft, bombsDropped;
    private float bombTimer;
    private float solidity, holdSolid;
    private float owedSeconds;
    private int skipped;

    public AircraftFlight(GroundUnit owner)
    {
        unit = owner;
        definition = owner.Definition;
        root = owner.transform;
        gun = owner.Turret != null ? owner.Turret.Gun : null;
        body = root.Find("Airframe");
        if (body != null)
        {
            renderer = body.GetComponent<MeshRenderer>();
            bodyOffset = Vector3.Scale(body.localPosition, root.lossyScale);
            bodyRotation = body.localRotation;
            bodyScale = body.localScale;
        }

        if (AircraftCatalog.Load() != null) ShadowShape = AircraftCatalog.Load().ShadowOf(definition);
        if (ShadowShape != null && AircraftShadows.Available) // drawn by AircraftShadows at every distance instead
            foreach (Renderer part in root.GetComponentsInChildren<Renderer>(true)) part.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        box = root.GetComponent<BoxCollider>();
        if (box != null) boxCentre = box.center;
        if (definition.stealth && renderer != null)
        {
            solid = renderer.sharedMaterial;
            AircraftCatalog catalog = AircraftCatalog.Load();
            cloaked = catalog != null ? catalog.CloakedMaterialOf(definition) : null;
        }

        float r = Mathf.Max(0.2f, definition.footprintRadius), v = Mathf.Max(0.5f, definition.SpeedUnity);
        var habit = new System.Random(unchecked(owner.Serial * 486187739 + 71));
        float R(float a, float b) => a + (float)habit.NextDouble() * (b - a);
        circleRadius = (1.15f + 1.6f * r) * R(0.8f, 1.25f);
        circleSpeed = Mathf.Min(v, Mathf.Clamp(0.45f * v, 1.7f, 2.8f)) * R(0.88f, 1.12f);
        circleSide = habit.Next(4) == 0 ? -1f : 1f; // most turn the same way, as a loose swarm
        height = R(0.15f, 0.6f);
        phase = R(0f, 6.28f);
        lateral = R(-0.45f, 0.45f);
        trail = 1.5f + r + R(0f, 1.3f);
        turnSide = habit.Next(2) == 0 ? -1f : 1f;
        PlanRun(definition, out runSpeed, out runTurn, out runExtend, out runPeriods);
        runFarthest = Mathf.Max(runExtend, Mathf.Min(6f, 0.6f * Mathf.Max(1f, definition.WeaponRangeUnity)));
        releaseLead = AircraftVisuals.BombsOf(definition) == AircraftBombs.Small
            ? Mathf.Min(2.8f, runSpeed * (AircraftVisuals.SmallFallSeconds * 0.55f + AircraftVisuals.StickBombs * AircraftVisuals.StickInterval * 0.5f))
            : AircraftVisuals.BombsOf(definition) == AircraftBombs.Large ? runSpeed * AircraftVisuals.LargeFallSeconds * 0.6f : 2.2f;
    }

    /// <summary>Baked ground shadow (null: none) and where it lies now (AircraftShadows).</summary>
    internal readonly AircraftCatalog.Entry ShadowShape;
    internal AircraftShadows.Ground ShadowGround;
    internal bool IsModelShown => renderer != null && renderer.enabled && !renderer.forceRenderingOff && renderer.gameObject.activeInHierarchy;
    internal float Altitude => unit.Mover.Altitude;
    /// <summary>While it leaves the hangar: the paved floor of the (possibly tilted) base, which the terrain lookup does not know.</summary>
    internal bool TryLaunchFloor(Vector3 at, out float height, out Vector3 normal)
    {
        normal = launchUp;
        height = LaunchFloorAt(at);
        return climbingOut;
    }

    private Vector3 launchFloor, launchUp = Vector3.up;
    private float LaunchFloorAt(Vector3 at) =>
        launchFloor.y - (launchUp.x * (at.x - launchFloor.x) + launchUp.z * (at.z - launchFloor.z)) / launchUp.y;
    /// <summary>Below 1 only while it rolls out of the hangar.</summary>
    internal float VisualScale => climbingOut && rollTime < RollSeconds ? Mathf.SmoothStep(HangarScale, 1f, rollTime / RollSeconds) : 1f;

    /// <summary>The model (always there: the root itself if the prefab has no separate one).</summary>
    public Transform Body => body != null ? body : root;
    // ---- leaving the hangar

    /// <summary>Seconds from standing in the hangar to lifting off.</summary>
    public const float RollSeconds = 1.7f;
    private const float RollAcceleration = 1.3f;
    /// <summary>Size inside the hangar: wings wider than its door grow to their full size while rolling out.</summary>
    private const float HangarScale = 0.6f;
    private float launchWait = -1f, rollTime, rootWait;
    private bool climbingOut;
    private readonly Vector3 bodyScale = Vector3.one;

    /// <summary>
    /// The completed aircraft stands in the hangar at <paramref name="floor"/>; after <paramref name="wait"/> seconds it rolls out
    /// along <paramref name="doorYaw"/>, lifts off, climbs and flies to the place its station is sent to. No fuel is used.
    /// </summary>
    internal void BeginLaunch(Vector3 floor, Vector3 floorUp, float doorYaw, float wait)
    {
        Begin();
        launchUp = floorUp.y > 0.5f ? floorUp : Vector3.up;
        launchFloor = floor + Vector3.up * FloorRelief;
        position = floor;
        position.y = launchFloor.y + Belly() + 0.04f;
        yaw = doorYaw;
        speed = 0f;
        launchWait = Mathf.Max(0f, wait);
        rollTime = 0f;
        rootWait = launchWait + RollSeconds;
        climbingOut = true;
        Mode = AircraftFlightMode.TakingOff;
        Apply();
    }

    /// <summary>The paving rises up to this much above the foot of the hangars (measured in both scenes' bases).</summary>
    private const float FloorRelief = 0.11f;

    /// <summary>How far the full-size model reaches below the aircraft's position: it rolls out at one height.</summary>
    private float Belly()
    {
        if (renderer == null) return 0.06f + 0.12f * definition.footprintRadius;
        if (belly < 0f)
        {
            Bounds b = renderer.localBounds;
            Vector3 size = Vector3.Scale(bodyScale, root.lossyScale);
            float low = 0f;
            for (int i = 0; i < 8; i++)
            {
                Vector3 corner = b.center + Vector3.Scale(b.extents, new Vector3((i & 1) * 2 - 1, (i & 2) - 1, (i & 4) / 2 - 1));
                low = Mathf.Min(low, (bodyOffset + bodyRotation * Vector3.Scale(size, corner)).y);
            }

            belly = -low;
        }

        return belly;
    }

    private float belly = -1f;

    /// <summary>The station waits while the aircraft is on the ground (GroundUnit; counts its own time, so it does not depend on drawing).</summary>
    internal bool IsRollingOut(float deltaSeconds)
    {
        if (rootWait <= 0f) return false;
        rootWait -= deltaSeconds;
        return true;
    }

    /// <summary>On the ground: standing, then rolling faster and faster. True while it lasts.</summary>
    private bool StepRoll(float dt)
    {
        if (launchWait < 0f) return false;
        if (launchWait > 0f) { launchWait = Mathf.Max(0f, launchWait - dt); return true; }
        rollTime += dt;
        speed = RollAcceleration * rollTime;
        position += Forward * (speed * dt);
        position.y = LaunchFloorAt(position) + Belly() + 0.04f;
        pitch = -10f * Mathf.SmoothStep(0f, 1f, (rollTime - 0.65f * RollSeconds) / (0.35f * RollSeconds)); // the nose comes up just before it leaves the ground
        if (rollTime >= RollSeconds) launchWait = -1f;
        return true;
    }

    /// <summary>Where the visible aircraft is.</summary>
    public Vector3 Position => started ? position : root.position;
    public Vector3 Forward
    {
        get
        {
            float r = yaw * Mathf.Deg2Rad; // = Quaternion.Euler(0, yaw, 0) * Vector3.forward
            return new Vector3(Mathf.Sin(r), 0f, Mathf.Cos(r));
        }
    }

    public Vector3 Velocity => Forward * speed + Vector3.up * climb;
    public Quaternion Attitude => Euler(pitch, yaw, -bank);

    /// <summary>Quaternion.Euler (z, then x, then y), worked out here: it is asked several times per aircraft and step.</summary>
    internal static Quaternion Euler(float x, float y, float z)
    {
        float hx = x * 0.5f * Mathf.Deg2Rad, hy = y * 0.5f * Mathf.Deg2Rad, hz = z * 0.5f * Mathf.Deg2Rad;
        float sx = Mathf.Sin(hx), cx = Mathf.Cos(hx), sy = Mathf.Sin(hy), cy = Mathf.Cos(hy), sz = Mathf.Sin(hz), cz = Mathf.Cos(hz);
        return new Quaternion(
            cy * sx * cz + sy * cx * sz,
            sy * cx * cz - cy * sx * sz,
            cy * cx * sz - sy * sx * cz,
            cy * cx * cz + sy * sx * sz);
    }
    public float Yaw => yaw;
    /// <summary>Degrees; positive = leaning into a right turn.</summary>
    public float Bank => bank;
    public float Pitch => pitch;
    public float Speed => speed;
    public float CircleRadius => circleRadius;
    public AircraftFlightMode Mode { get; private set; }

    /// <summary>The staging place the aircraft was given when produced (its home station); see AircraftCraneVisits.</summary>
    public Vector3 StagingPlace { get; private set; }
    public bool HasStagingPlace { get; private set; }

    internal void SetStagingPlace(Vector3 place)
    {
        StagingPlace = place;
        HasStagingPlace = true;
    }
    /// <summary>Passes over the current kind of target flown so far.</summary>
    public int Runs { get; private set; }
    /// <summary>True while its two gun lines are shown: an air-to-air attack is in progress.</summary>
    public bool ShowsGunLines { get; private set; }
    public Vector3 GunLineTarget { get; private set; }
    /// <summary>1 = opaque. Below 1 only for a Ho 229 that is not attacking.</summary>
    public float Opacity => cloaked != null ? Mathf.Lerp(CloakedOpacity, 1f, solidity) : 1f;
    public bool IsTranslucent => cloaked != null && solidity < 1f;
    /// <summary>Visual-only bombs dropped so far (the damage-carrying ones are projectiles).</summary>
    public int VisualBombs => bombsDropped;
    /// <summary>Fuel used so far (kept by AircraftFuel).</summary>
    public double FuelUsed { get; internal set; }
    /// <summary>Out of Fuel on the way: it circles where it stopped until AircraftFuel lets it fly on; its order stays.</summary>
    public bool WaitingForFuel { get; internal set; }
    internal bool FuelUnderWay;
    internal float Phase => phase;
    /// <summary>The two gun muzzles in the wings.</summary>
    internal Vector3 GunPoint(int side) =>
        position + Attitude * new Vector3((side == 0 ? -0.34f : 0.34f) * definition.footprintRadius, 0f, definition.halfLength * 0.55f);
    internal Vector3 BombBay => position - Attitude * Vector3.up * (0.1f + 0.12f * definition.footprintRadius);

    // ------------------------------------------------------------------ the attack pattern

    /// <summary>
    /// Loop of an attack run: over the target, straight on for <paramref name="extend"/>, a turn back onto it. Chosen so that
    /// one loop takes <paramref name="periods"/> whole reloads at a comfortable speed and stays well inside weapon range. Pure.
    /// </summary>
    public static void PlanRun(UnitDefinition d, out float speed, out float turnDegrees, out float extend, out float periods)
    {
        float v = Mathf.Max(0.5f, d.SpeedUnity), reload = Mathf.Max(0.5f, d.reloadSeconds), r = Mathf.Max(0.2f, d.footprintRadius);
        float cap = Mathf.Lerp(215f, 120f, Mathf.InverseLerp(0.45f, 0.85f, r)) * Mathf.Deg2Rad; // big aircraft turn slower
        float wide = 1f + 1.1f * r, far = Mathf.Min(4.2f, 0.5f * Mathf.Max(1f, d.WeaponRangeUnity));
        for (int k = 1; k <= 4; k++)
        for (int tight = 0; tight < 2; tight++)
        for (float share = 0.9f; share >= 0.5f; share -= 0.05f)
        {
            float s = share * v, w = tight == 0 ? Mathf.Min(cap, s / wide) : cap, radius = s / w, loop = s * k * reload * 0.95f;
            if (LoopLength(0f, radius) * 1.02f > loop || LoopLength(far, radius) < loop) continue;
            float lo = 0f, hi = far;
            for (int i = 0; i < 24; i++) { float mid = (lo + hi) * 0.5f; if (LoopLength(mid, radius) < loop) lo = mid; else hi = mid; }
            speed = s; turnDegrees = w * Mathf.Rad2Deg; extend = lo; periods = k;
            return;
        }

        speed = 0.6f * v; turnDegrees = cap * Mathf.Rad2Deg; extend = far * 0.6f; periods = 1f;
    }

    private static float LoopLength(float extend, float radius) => 2f * extend + radius * (2f * Mathf.PI - 2f * Mathf.Atan(extend / radius));

    // ------------------------------------------------------------------ stepping

    /// <summary>
    /// One simulation step. <paramref name="every"/> above 1 (out of view, or tiny on screen) collects the time and flies it
    /// every that many steps; the path stays the same curve.
    /// </summary>
    internal void Tick(float deltaSeconds, int every)
    {
        owedSeconds += deltaSeconds;
        bool attackingNow = unit.Weapon.AttackActive;
        bool engaged = attackingNow || (unit.State == UnitState.Ready && !UnderWay && unit.Weapon.Engaging);
        bool air = attackingNow && unit.Weapon.Target != null && AircraftVisuals.IsAir(unit.Weapon.Target.Domain);
        ShowsGunLines = air; // read every step: the lines end with the attack
        if (air) GunLineTarget = unit.Weapon.Target.BodyPoint;
        if (cloaked != null) TickCloak(engaged, deltaSeconds);
        if (started && ++skipped < every) return;
        skipped = 0;
        float left = Mathf.Min(owedSeconds, 0.5f);
        owedSeconds = 0f;
        if (!started || (Flat(root.position) - Flat(position)).sqrMagnitude > SnapDistance * SnapDistance) Begin();
        while (left > 1e-5f)
        {
            float dt = Mathf.Min(left, MaxStep);
            left -= dt;
            Step(dt);
        }

        Apply();
    }

    private void Begin()
    {
        started = true;
        position = root.position;
        yaw = root.eulerAngles.y;
        speed = circleSpeed;
        turn = bank = pitch = climb = 0f;
        hasGround = false;
        hadTarget = false;
        breaking = false;
        climbingOut = false;
        launchWait = -1f;
    }

    private void Step(float dt)
    {
        time += dt;
        if (StepRoll(dt)) return;
        float wantYaw, wantSpeed, maxTurn, wantHeight = height + 0.08f * Mathf.Sin(time * 0.9f + phase);
        float v = Mathf.Max(0.5f, definition.SpeedUnity);
        AircraftFlightMode mode = Decide(out Vector3 target);
        if (climbingOut && mode == AircraftFlightMode.Travelling) mode = AircraftFlightMode.TakingOff;
        if (mode != Mode) { breaking = false; breakSeconds = 0f; Mode = mode; }
        TrackTarget(mode, target, dt);

        switch (mode)
        {
            case AircraftFlightMode.TakingOff:
                SteerTravel(v, out wantYaw, out wantSpeed);
                wantSpeed = Mathf.Max(wantSpeed, 0.75f * v);
                maxTurn = position.y < groundY + 0.55f * unit.Mover.Altitude ? 12f : 90f; // straight ahead until it is clear of the buildings
                break;
            case AircraftFlightMode.Travelling:
                SteerTravel(v, out wantYaw, out wantSpeed);
                maxTurn = 130f;
                break;
            case AircraftFlightMode.AttackRun:
                SteerRun(target, dt, out wantYaw, out wantSpeed);
                maxTurn = runTurn * 1.08f;
                if (!breaking && (Flat(target) - Flat(position)).sqrMagnitude < 9f) wantHeight = 0.05f; // down for the run, up again after it
                break;
            case AircraftFlightMode.Dogfight:
                SteerDogfight(target, v, dt, out wantYaw, out wantSpeed);
                maxTurn = 165f;
                break;
            default:
                SteerCircle(v, out wantYaw, out wantSpeed);
                maxTurn = 120f;
                break;
        }

        // heading: limited turn rate, itself smoothed, so every turn is rolled into and out of
        float error = Mathf.DeltaAngle(yaw, wantYaw);
        if (mode == AircraftFlightMode.AttackRun && !breaking && Mathf.Abs(error) > 110f) error = turnSide * Mathf.Abs(error);
        float wantTurn = Mathf.Clamp(error * 4f, -maxTurn, maxTurn);
        turn = Mathf.MoveTowards(turn, wantTurn, maxTurn * 4.5f * dt);
        yaw = Mathf.Repeat(yaw + turn * dt, 360f);
        speed = Mathf.MoveTowards(speed, wantSpeed, v * 1.4f * dt);
        Vector3 f = Forward;
        position += f * (speed * dt);

        // height above the ground under (and just ahead of) the aircraft
        groundTimer -= dt;
        if (groundTimer <= 0f || !hasGround)
        {
            groundTimer = GroundSampleSeconds;
            float h = root.position.y - unit.Mover.Altitude;
            if (GroundNavigation.TrySampleGround(position + f * (speed * 0.35f), out float ahead, out _)) h = ahead;
            if (!hasGround && !climbingOut) position.y = root.position.y;
            groundY = h;
            hasGround = true;
        }

        float wantY = groundY + unit.Mover.Altitude + wantHeight;
        float most = climbingOut ? 0.75f * speed : 3.2f;
        climb = Mathf.Lerp(climb, Mathf.Clamp((wantY - position.y) * 2.2f, -2.2f, most), 1f - Mathf.Exp(-6f * dt));
        position.y += climb * dt;
        if (climbingOut) climbingOut = position.y < wantY - 0.4f;
        else position.y = Mathf.Max(position.y, groundY + MinClearance);

        // attitude: bank of a coordinated turn (scaled gravity), nose along the climb and slightly up in a turn
        float wantBank = Mathf.Clamp(Mathf.Atan(speed * turn * Mathf.Deg2Rad / 7f) * Mathf.Rad2Deg, -64f, 64f);
        bank = Mathf.Lerp(bank, wantBank, 1f - Mathf.Exp(-9f * dt));
        float wantPitch = -Mathf.Clamp(Mathf.Atan2(climb, Mathf.Max(1f, speed)) * Mathf.Rad2Deg + Mathf.Abs(bank) * 0.06f, -22f, 22f);
        pitch = Mathf.Lerp(pitch, wantPitch, 1f - Mathf.Exp(-6f * dt));
        TickStick(dt);
    }

    private bool UnderWay => unit.Mover.IsDriving && !WaitingForFuel;

    private AircraftFlightMode Decide(out Vector3 target)
    {
        target = default;
        if (UnderWay) return AircraftFlightMode.Travelling;
        UnitWeapon w = unit.Weapon;
        if (unit.State != UnitState.Ready || !w.enabled || !UnitAmmunition.CanShoot(unit)) return AircraftFlightMode.Circling;
        if (w.Target != null && w.Target.IsAlive && w.InWeaponRange(w.Target))
        {
            target = w.Target.BodyPoint;
            return AircraftVisuals.IsAir(w.Target.Domain) ? AircraftFlightMode.Dogfight : AircraftFlightMode.AttackRun;
        }

        if (w.Target == null && w.FlakTarget != null && w.FlakTarget.CanBeAttacked && w.InWeaponRange(w.FlakTarget))
        {
            target = w.FlakTarget.AimPoint;
            return AircraftFlightMode.AttackRun;
        }

        return AircraftFlightMode.Circling;
    }

    private void TrackTarget(AircraftFlightMode mode, Vector3 target, float dt)
    {
        bool has = mode == AircraftFlightMode.AttackRun || mode == AircraftFlightMode.Dogfight;
        if (has && hadTarget && (target - lastTarget).sqrMagnitude < 4f) targetVelocity = Vector3.Lerp(targetVelocity, (target - lastTarget) / dt, 1f - Mathf.Exp(-5f * dt));
        else targetVelocity = Vector3.zero;
        lastTarget = target;
        hadTarget = has;
    }

    // ------------------------------------------------------------------ steering (wanted heading and speed)

    /// <summary>Round the station: along the circle, leaning in or out until the distance fits.</summary>
    private void SteerCircle(float v, out float wantYaw, out float wantSpeed)
    {
        Vector2 off = Flat(position) - Flat(root.position);
        float d = off.magnitude;
        float bearing = d > 0.01f ? Mathf.Atan2(off.x, off.y) * Mathf.Rad2Deg : yaw - 90f * circleSide;
        float wanted = circleRadius * (1f + 0.08f * Mathf.Sin(time * 0.37f + phase));
        float inward = Mathf.Atan(1.8f * (d - wanted) / wanted) * Mathf.Rad2Deg;
        wantYaw = bearing + circleSide * (90f + inward);
        wantSpeed = d > 2.5f * circleRadius ? Mathf.Min(v, circleSpeed + (d - 2.5f * circleRadius)) : circleSpeed;
    }

    /// <summary>With the station as it travels: onto its line, then beside it at its speed.</summary>
    private void SteerTravel(float v, out float wantYaw, out float wantSpeed)
    {
        GroundMover m = unit.Mover;
        Vector3 to = m.WaypointIndex < m.Path.Count ? m.Path[m.WaypointIndex] - root.position : root.forward;
        Vector2 dir = Flat(to);
        dir = dir.sqrMagnitude > 0.04f ? dir.normalized : Flat(root.forward).normalized;
        Vector2 off = Flat(root.position) - Flat(position);
        float behind = Vector2.Dot(off, dir);
        float side = off.x * dir.y - off.y * dir.x + 0.12f * Mathf.Sin(time * 0.8f + phase); // + = the line is to the right
        wantYaw = Mathf.Atan2(dir.x, dir.y) * Mathf.Rad2Deg + Mathf.Atan(side / 1.6f) * Mathf.Rad2Deg;
        wantSpeed = Mathf.Clamp(m.EffectiveSpeed + 1.4f * behind, 0.45f * v, 1.35f * v);
    }

    /// <summary>Over the target as the weapon finishes reloading, straight on, and back for the next run.</summary>
    private void SteerRun(Vector3 target, float dt, out float wantYaw, out float wantSpeed)
    {
        Vector2 to = Flat(target) - Flat(position);
        float d = to.magnitude;
        Vector3 f = Forward;
        float along = to.x * f.x + to.y * f.z;
        wantSpeed = runSpeed;
        if (breaking)
        {
            breakSeconds -= dt;
            wantYaw = breakYaw;
            passDue -= dt;
            // Turn back when the way round to the release point takes just as long as the weapon needs: the passes stay in step.
            if (TimeBack(d) < passDue && d < runFarthest && breakSeconds > 0f) return;
            breaking = false;
        }
        else if (d < 0.3f || (along <= 0f && d < 1.2f))
        {
            breaking = true;
            breakYaw = yaw + turnSide * 8f;
            breakSeconds = (runFarthest + 1f) / runSpeed;
            passDue = unit.Weapon.ReloadRemaining;
            for (int i = 0; i < 4 && passDue + MaxBombDelay < TimeBack(d); i++) passDue += Mathf.Max(0.5f, definition.reloadSeconds);
            Runs++;
            turnSide = -turnSide; // the next turn goes the other way
            wantYaw = breakYaw;
            return;
        }

        float bearing = d > 0.01f ? Mathf.Atan2(to.x, to.y) * Mathf.Rad2Deg : yaw;
        wantYaw = bearing + Mathf.Atan(lateral / Mathf.Max(1f, d)) * Mathf.Rad2Deg;
        if (Mathf.Abs(Mathf.DeltaAngle(yaw, bearing)) > 45f) return;
        // Reach the release point with the end of a reload: the nearest one this speed can meet.
        float way = Mathf.Max(0f, d - releaseLead), reload = Mathf.Max(0.5f, definition.reloadSeconds), due = unit.Weapon.ReloadRemaining;
        float natural = way / runSpeed;
        while (due + reload * 0.5f < natural) due += reload;
        wantSpeed = Mathf.Clamp(due > 0.05f ? way / due : 1.25f * runSpeed, 0.7f * runSpeed, 1.25f * runSpeed);
    }

    /// <summary>Seconds from here (just past the target, flying away from it) round to the release point of the next run.</summary>
    private float TimeBack(float d) =>
        (LoopLength(d, runSpeed / (runTurn * Mathf.Deg2Rad)) - d - releaseLead) / runSpeed + TurnLagSeconds;

    /// <summary>Behind the other aircraft, nose on it; too close it breaks away and comes round again.</summary>
    private void SteerDogfight(Vector3 target, float v, float dt, out float wantYaw, out float wantSpeed)
    {
        Vector3 lead = target + targetVelocity * 0.25f;
        Vector2 to = Flat(lead) - Flat(position);
        float d = to.magnitude, bearing = d > 0.01f ? Mathf.Atan2(to.x, to.y) * Mathf.Rad2Deg : yaw;
        if (breaking)
        {
            breakSeconds -= dt;
            wantYaw = breakYaw;
            wantSpeed = 0.8f * v;
            if (breakSeconds > 0f && d < 1.4f * trail) return;
            breaking = false;
        }
        else if (d < 0.9f)
        {
            breaking = true;
            breakSeconds = 0.9f;
            breakYaw = yaw + turnSide * 25f;
            turnSide = -turnSide;
            Runs++;
        }

        wantYaw = bearing + Mathf.Atan(lateral / Mathf.Max(1f, d)) * Mathf.Rad2Deg;
        wantSpeed = Mathf.Clamp(Flat(targetVelocity).magnitude + (d - trail) * 1.3f, Mathf.Min(1.5f, 0.45f * v), v);
    }

    // ------------------------------------------------------------------ attacks shown

    /// <summary>A bomb is released this close to the target; a run that is still further away keeps it aboard a little longer.</summary>
    internal bool IsOverRelease(Vector3 target) => (Flat(target) - Flat(Position)).sqrMagnitude <= releaseLead * releaseLead * 1.2f;

    /// <summary>Longest time a bomb stays aboard after the attack was made: normally a moment. Short, because the damage waits with it.</summary>
    internal float BombDelay(Vector3 target) =>
        IsOverRelease(target) ? 0.001f : MaxBombDelay;

    /// <summary>The damage-carrying bomb left the aircraft: the rest of a small stick follows it.</summary>
    internal void OnBombReleased()
    {
        if (AircraftVisuals.BombsOf(definition) != AircraftBombs.Small) return;
        bombsLeft = AircraftVisuals.StickBombs - 1;
        bombTimer = AircraftVisuals.StickInterval;
    }

    private void TickStick(float dt)
    {
        if (bombsLeft <= 0) return;
        bombTimer -= dt;
        if (bombTimer > 0f) return;
        bombTimer += AircraftVisuals.StickInterval;
        bombsLeft--;
        bombsDropped++;
        if (!hadTarget) { bombsLeft = 0; return; } // the target is gone: the run ends
        AircraftEffects.DropBomb(BombBay + Attitude * Vector3.right * ((bombsLeft & 1) == 0 ? 0.1f : -0.1f), Velocity, lastTarget, 1.35f * Mathf.Max(runSpeed, speed));
    }

    private void TickCloak(bool attacking, float dt)
    {
        holdSolid = attacking ? RevealHoldSeconds : Mathf.Max(0f, holdSolid - dt);
        float before = solidity;
        solidity = Mathf.MoveTowards(solidity, holdSolid > 0f ? 1f : 0f, dt / (holdSolid > 0f ? RevealSeconds : CloakSeconds));
        if (renderer == null || (before == solidity && renderer.sharedMaterial == (solidity >= 1f ? solid : cloaked))) return;
        if (solidity >= 1f)
        {
            renderer.sharedMaterial = solid;
            renderer.SetPropertyBlock(null);
            return;
        }

        renderer.sharedMaterial = cloaked;
        block ??= new MaterialPropertyBlock();
        Color c = cloaked.GetColor(BaseColorId);
        c.a = Opacity;
        block.SetColor(BaseColorId, c);
        renderer.SetPropertyBlock(block);
    }

    // ------------------------------------------------------------------ pose

    /// <summary>Puts the model, the gun, the pick collider and the selection ring where the aircraft is; never the root.</summary>
    private void Apply()
    {
        Quaternion attitude = Attitude;
        if (body != null)
        {
            float grown = VisualScale;
            body.SetPositionAndRotation(position + attitude * bodyOffset * grown, attitude * bodyRotation);
            if (grown != appliedScale) // only while it rolls out of the hangar
            {
                appliedScale = grown;
                body.localScale = bodyScale * grown;
            }
        }

        if (gun != null) gun.SetPositionAndRotation(position, attitude);
        // The pick collider follows in steps of BoxStep (or every BoxRefreshSteps): moving a collider is work for the
        // physics engine, and a click is matched within a much wider tolerance anyway.
        if (box != null && (!boxPlaced || (position - boxAt).sqrMagnitude > BoxStep * BoxStep || ++boxAge >= BoxRefreshSteps))
        {
            boxPlaced = true;
            boxAt = position;
            boxAge = 0;
            box.center = boxCentre + root.InverseTransformPoint(position);
        }
        Transform ring = unit.SelectionRing;
        if (ring != null && ring.gameObject.activeSelf) ring.position = position;
    }

    private static Vector2 Flat(Vector3 v) => new Vector2(v.x, v.z);
}
