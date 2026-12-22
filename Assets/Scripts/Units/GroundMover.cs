using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Tracked-vehicle movement along straight waypoint legs, without NavMesh or physics:
///   - the hull turns toward the next waypoint at the hull turn rate and drives only when roughly facing it
///     (speed scaled by the cosine of the remaining angle, so it pivots before driving off at an angle);
///   - the unit follows the terrain height through GroundNavigation (one raycast per tick, only while moving) and the
///     model child is tilted to the smoothed terrain normal; the root stays upright for gameplay;
///   - player orders are planned once around base footprints (GroundNavigation.PlanRoute) and stop at a river bank;
///   - it stops on arrival, optionally turning to a final facing (formation slots face out of the base);
///   - REVERSE (2026-12-03): a player order may ask to reverse (<see cref="WantsReverse"/>: a short, direct move mostly
///     behind the hull). The hull then turns its REAR toward the waypoint and backs along -forward at the same effective
///     speed (no separate reverse speed exists in the troop specs, so none is invented), keeping its facing. Only a
///     direct single-leg route reverses; a route planned around a base, scripted paths (deployment) and attack
///     approaches always drive forward.
///   - FORMATION FOLLOW (2026-12-03, GroupMovement): a unit marching in a group formation is steered toward its
///     formation slot, which moves with the group's leader. <see cref="FollowTo"/> replaces the single target every
///     tick without route planning (the leader's route was planned once for the whole block); the hull still turns
///     at its own rate, pivots before driving off at an angle, follows the terrain and stops at water.
///   - HULL AIM (2026-12-07, fixed casemate guns: T28): <see cref="SetAimYaw"/> asks the whole vehicle to face a target.
///     Priority is fixed, so the two never fight or oscillate: while the mover is DRIVING a leg, movement owns the hull
///     and the aim request waits; whenever it is not driving (idle, stopped in range, standing in its formation slot,
///     or only turning to a final facing) the aim owns the hull and the pending final facing waits until the aim is
///     cleared. The hull turns at the normal hull turn rate (smooth, never snapped), stops exactly on the aim yaw, and
///     the root's position is never changed by aiming.
///   - HULL SPACING (2026-12-11): every drive step and every hull rotation goes through VehicleHullSpacing, so a
///     vehicle never drives or turns into another vehicle's measured hull (blocked steps slide along it; a blocked turn
///     nudges the vehicle away first). <see cref="HullBlockedSeconds"/> tells how long the hull has been held up.
///   - AIM ANCHOR (2026-12-11, approved): a hull aim beside neighbours may need those nudges (a few centimetres
///     sideways) to swing the whole vehicle without touching another hull. They never add up to formation drift: the
///     spot where the vehicle stood when it began aiming is kept (<see cref="AimAnchor"/>) across target changes; no
///     nudge takes it further than <see cref="MaxAimDisplacement"/> from that spot - the reach its own measured hull
///     gains while it turns in place (half diagonal - half width + hull-centre offset: a turning rectangle never leaves
///     its resting outline grown by that much), the most it ever needs to clear one neighbour (T28, 0.242 x 0.600 hull:
///     about 0.2) - and once it has no target it eases back onto it (never into another hull).
///     A drive order replaces the anchor. A vehicle boxed in on both sides (it cannot step away from the hull in its way)
///     asks that neighbour to step aside instead - only if the neighbour is itself hull-aiming, and only within the
///     neighbour's own cap; a vehicle that is not aiming is never moved. Aim direction, turn rate, weapon and firing are
///     unchanged.
/// Ticked by GroundUnit; does nothing while idle.
/// </summary>
[DisallowMultipleComponent]
public sealed class GroundMover : MonoBehaviour
{
    [SerializeField] private float speed = 1f;
    [SerializeField] private float turnDegreesPerSecond = 90f;
    [SerializeField] private float arriveTolerance = 0.06f;
    [Tooltip("Model child tilted to the terrain normal (the root stays upright).")]
    [SerializeField] private Transform tiltRoot;
    [Tooltip("Angle above which the hull pivots in place before driving.")]
    [SerializeField, Range(10f, 90f)] private float driveAngle = 60f;

    /// <summary>Longest move (world units, flat) made in reverse; a longer one turns round and drives forward.</summary>
    public const float ReverseMaxDistance = 6f;
    /// <summary>A move reverses when its direction is within this angle of straight behind the hull.</summary>
    public const float ReverseConeDegrees = 60f;
    /// <summary>
    /// Wider cone a unit accepts when its GROUP reverses (its own slot may sit a little to the side); outside it the
    /// unit drives forward instead of pivoting its rear round.
    /// </summary>
    public const float GroupReverseConeDegrees = 90f;

    private readonly List<Vector3> path = new List<Vector3>(8);
    private int index;
    private bool moving;
    private bool facing;
    private bool hasFinalYaw;
    private float finalYaw;
    private bool hazardChecks;
    private bool reversing;
    private bool following;
    private float radius = 0.3f;
    private float speedLimit = float.PositiveInfinity;
    private Vector3 groundNormal = Vector3.up;
    private bool hasAimYaw;
    private float aimYaw;
    private bool aimAnchored;
    private Vector3 aimAnchor;
    private float aimAnchorYaw;
    private float aimClearSeconds;
    private GroundUnit owner;
    private bool ownerLooked;

    private float altitude;

    /// <summary>
    /// Aircraft: flies at <paramref name="height"/> above the ground, straight to its destination - no route round bases, no
    /// water stop, no hull spacing and no terrain tilt. 0 = a ground vehicle.
    /// </summary>
    public void ConfigureFlight(float height) => altitude = Mathf.Max(0f, height);

    public bool IsAirborne => altitude > 0f;
    public float Altitude => altitude;

    /// <summary>Raised when the mover finished its path (and final facing).</summary>
    public event Action<GroundMover> Arrived;
    /// <summary>Raised when a player order stopped early (river bank).</summary>
    public event Action<GroundMover> Blocked;

    public float Speed => speed;
    /// <summary>Speed actually driven: the unit's speed, capped by the current order's limit (a group moves at its slowest member's speed).</summary>
    public float EffectiveSpeed => Mathf.Min(speed, speedLimit);
    public float SpeedLimit => speedLimit;
    public float TurnDegreesPerSecond => turnDegreesPerSecond;
    public bool IsMoving => moving || facing;
    /// <summary>True while driving a leg (movement owns the hull; a hull aim waits).</summary>
    public bool IsDriving => moving;
    /// <summary>True while a hull aim is requested (fixed casemate gun).</summary>
    public bool HasAimYaw => hasAimYaw;
    public float AimYaw => aimYaw;
    /// <summary>True while the hull aim currently owns the hull (requested and not driving).</summary>
    public bool IsAimingHull => hasAimYaw && !moving;
    /// <summary>True while the current order is driven in reverse (rear first).</summary>
    public bool IsReversing => moving && reversing;
    /// <summary>True while the unit is steered by a group formation (<see cref="FollowTo"/>).</summary>
    public bool IsFollowingFormation => following && (moving || facing);
    public float Radius => radius;
    public IReadOnlyList<Vector3> Path => path;
    public int WaypointIndex => index;
    public Vector3 Destination => path.Count > 0 ? path[path.Count - 1] : transform.position;
    public Transform TiltRoot => tiltRoot;
    /// <summary>Seconds the hull has been held up by another vehicle's hull without making its full step (0 when free).</summary>
    public float HullBlockedSeconds { get; private set; }

    /// <summary>A drive held up by a hull this close to its destination ends there (stop short; see the drive step).</summary>
    public const float HullStopShortDistance = 0.6f;

    /// <summary>A parked formation member this close to its slot stays parked (see FollowTo).</summary>
    public const float ParkedSlotTolerance = 0.1f;

    /// <summary>Largest heading error (degrees) at which a DEPLOYING vehicle drives on; beyond it, it pivots in place first.</summary>
    public const float DeploymentDriveAngle = 1f;

    /// <summary>Seconds without a target before an aim-displaced vehicle returns to its rest pose (a target switch or a
    /// re-scan in between never swings the hull back and forth).</summary>
    public const float AimReleaseSeconds = 1f;
    /// <summary>
    /// A hull aim this close (degrees) is on target: bearing changes smaller than this (a neighbour's clearance step
    /// shifting the vehicle a few millimetres) are not chased. Far inside every weapon's aim tolerance (T28: 2).
    /// </summary>
    public const float AimDeadbandDegrees = 0.01f;
    /// <summary>How many vehicles down a row a boxed-in hull aim may ask to step aside.</summary>
    public const int YieldDepth = 3;
    /// <summary>An aim-displaced vehicle this close to its anchor is back on it.</summary>
    public const float AimAnchorTolerance = 0.005f;

    /// <summary>True while the vehicle keeps the spot where its current hull aim began (see the class notes).</summary>
    public bool HasAimAnchor => aimAnchored;
    public Vector3 AimAnchor => aimAnchor;
    /// <summary>Heading the vehicle had when its current hull aim began (its rest pose).</summary>
    public float AimAnchorYaw => aimAnchorYaw;
    /// <summary>Flat distance from the aim anchor (0 without one).</summary>
    public float AimDisplacement => aimAnchored ? FlatOffset(transform.position - aimAnchor).magnitude : 0f;
    /// <summary>Cap on <see cref="AimDisplacement"/>: the reach the measured hull gains while turning in place (see the class notes).</summary>
    public float MaxAimDisplacement
    {
        get
        {
            GroundUnit u = Owner;
            return u != null && u.HullSize.x > 0f && u.HullSize.y > 0f ? AimDisplacementFor(u.HullSize, u.HullCentre) : 0f;
        }
    }

    /// <summary>
    /// The aim displacement cap for a hull of <paramref name="hullSize"/> (x width, y length) centred
    /// <paramref name="hullCentre"/> from the pivot: half diagonal - half width + |centre offset|.
    /// </summary>
    public static float AimDisplacementFor(Vector2 hullSize, Vector2 hullCentre) =>
        0.5f * hullSize.magnitude - 0.5f * Mathf.Min(hullSize.x, hullSize.y) + hullCentre.magnitude;

    private GroundUnit Owner
    {
        get
        {
            if (!ownerLooked) { owner = GetComponent<GroundUnit>(); ownerLooked = true; }
            return owner;
        }
    }

    /// <summary>Turns the hull to <paramref name="yaw"/> unless that swings it into another hull (then it nudges away). True when turned.</summary>
    private bool TryTurn(Transform t, float currentYaw, float yaw, float dt, bool aiming = false)
    {
        GroundUnit u = Owner;
        if (IsAirborne) { t.rotation = Quaternion.Euler(0f, yaw, 0f); return true; }
        if (u == null || VehicleHullSpacing.CanRotate(u, t.position, currentYaw, yaw, out GroundUnit blocker))
        {
            t.rotation = Quaternion.Euler(0f, yaw, 0f);
            return true;
        }

        float nudge = Mathf.Max(0.01f, EffectiveSpeed * 0.5f * dt);
        Vector3 p = VehicleHullSpacing.NudgeApart(u, t.position, currentYaw, blocker, nudge, out GroundUnit wall);
        // A hull aim never nudges the vehicle further than the cap from where it began aiming (no accumulated drift): a
        // step that would cross it is shortened to the room left, down to nothing.
        for (float part = nudge; aiming && aimAnchored && p != t.position && FlatOffset(p - aimAnchor).magnitude > MaxAimDisplacement; )
        {
            part *= 0.5f;
            p = part < 1e-4f ? t.position : VehicleHullSpacing.NudgeApart(u, t.position, currentYaw, blocker, part, out wall);
        }
        // Boxed in: the neighbour in the way, or the one refusing the step away from it, steps aside if it is itself
        // hull-aiming, within its own cap (never a vehicle that is not aiming).
        if (aiming && p == t.position)
        {
            if (blocker != null && blocker.Mover != null) blocker.Mover.YieldAimSpace(u, nudge, YieldDepth);
            if (wall != null && wall != blocker && wall.Mover != null) wall.Mover.YieldAimSpace(u, nudge, YieldDepth);
        }
        if (p != t.position && GroundNavigation.TrySampleGround(p, out float h, out Vector3 n)) { p.y = h; groundNormal = n; }
        t.position = p;
        HullBlockedSeconds += dt;
        return false;
    }

    /// <summary>
    /// A hull-aiming neighbour <paramref name="from"/> cannot turn and cannot step away from this vehicle: if this vehicle
    /// is itself hull-aiming (anchored), it steps up to <paramref name="distance"/> away from the neighbour, within its own
    /// cap and never into another hull. A vehicle that is not aiming does nothing.
    /// </summary>
    public void YieldAimSpace(GroundUnit from, float distance, int depth = YieldDepth)
    {
        if (!hasAimYaw || moving || !aimAnchored || from == null || depth <= 0) return;
        GroundUnit u = Owner;
        if (u == null) return;
        Transform t = transform;
        Vector3 p = VehicleHullSpacing.NudgeApart(u, t.position, t.eulerAngles.y, from, distance, out GroundUnit wall);
        // Its own step refused by a further neighbour: that one is asked in turn (down the row, a few vehicles deep).
        if (p == t.position && wall != null && wall != from && wall.Mover != null) wall.Mover.YieldAimSpace(u, distance, depth - 1);
        if (p == t.position || FlatOffset(p - aimAnchor).magnitude > MaxAimDisplacement) return;
        if (GroundNavigation.TrySampleGround(p, out float h, out Vector3 n)) { p.y = h; groundNormal = n; }
        t.position = p;
    }

    /// <summary>
    /// No target any more (for <see cref="AimReleaseSeconds"/>), and displaced by the aim's clearance nudges: the vehicle returns to its rest pose - it turns
    /// back to the heading it had when it began aiming (same turn rate and cap as the aim), then eases back onto the spot
    /// at the nudge rate, never into another hull (three hulls abreast cannot all stand broadside in their slots, so the
    /// heading comes first). The anchor is dropped once reached. A vehicle the aim never displaced keeps its heading.
    /// </summary>
    private void ReturnToAimAnchor(float dt)
    {
        Transform t = transform;
        Vector3 off = FlatOffset(aimAnchor - t.position);
        float d = off.magnitude;
        if (d <= AimAnchorTolerance) { aimAnchored = false; return; }
        float yaw = t.eulerAngles.y;
        // Heading first (a pending formation facing turns the hull itself; the two never pull against each other).
        if (!facing && Mathf.Abs(Mathf.DeltaAngle(yaw, aimAnchorYaw)) > 0.5f)
        {
            TryTurn(t, yaw, Mathf.MoveTowardsAngle(yaw, aimAnchorYaw, turnDegreesPerSecond * dt), dt, true);
            return;
        }

        float stepLength = Mathf.Min(d, Mathf.Max(0.01f, EffectiveSpeed * 0.5f * dt));
        Vector3 want = t.position + off / d * stepLength;
        GroundUnit u = Owner;
        if (u != null && !VehicleHullSpacing.Allowed(u, t.position, yaw, want, yaw, out _)) return; // waits for room
        if (GroundNavigation.TrySampleGround(want, out float h, out Vector3 n)) { want.y = h; groundNormal = n; }
        t.position = want;
        if (d - stepLength <= AimAnchorTolerance) aimAnchored = false;
    }


    /// <summary>
    /// Held at the end of its own drive, close to the destination, for as long as a formation member is
    /// (GroupMovement.HullHoldArriveSeconds): the drive ends there, short of the point, instead of pushing on for ever into
    /// a vehicle that occupies the last few centimetres (never overlapping it). True when it stopped.
    /// </summary>
    private bool StopShortHeldByHull(float distance)
    {
        if (following || index != path.Count - 1 || HullBlockedSeconds < GroupMovement.HullHoldArriveSeconds || distance > HullStopShortDistance)
            return false;
        if (!VehicleHullSpacing.Applies(Owner)) return false; // deploying: waits for the vehicle ahead, reaches its own slot
        moving = false;
        reversing = false;
        if (hasFinalYaw) facing = true;
        else Arrived?.Invoke(this);
        return true;
    }

    /// <summary>Direction of the last movement step (world, flat), or the hull forward.</summary>
    public Vector3 LastTravelDirection { get; private set; }
    /// <summary>Distance driven since the unit was configured (tests, statistics).</summary>
    public float DistanceTravelled { get; private set; }

    public void Configure(float speedUnity, float hullTurnDegreesPerSecond, float unitRadius, Transform tilt = null)
    {
        speed = Mathf.Max(0f, speedUnity);
        turnDegreesPerSecond = Mathf.Max(1f, hullTurnDegreesPerSecond);
        radius = Mathf.Max(0.01f, unitRadius);
        if (tilt != null) tiltRoot = tilt;
        LastTravelDirection = Flat(transform.forward);
    }

    /// <summary>
    /// True when a move from <paramref name="from"/> to <paramref name="to"/> by a hull facing <paramref name="facing"/>
    /// should be made in reverse: no longer than <see cref="ReverseMaxDistance"/> and within
    /// <paramref name="coneDegrees"/> of straight behind. Pure.
    /// </summary>
    public static bool WantsReverse(Vector3 facing, Vector3 from, Vector3 to, float coneDegrees = ReverseConeDegrees)
    {
        Vector3 d = to - from;
        d.y = 0f;
        facing.y = 0f;
        float length = d.magnitude;
        if (length < 0.05f || length > ReverseMaxDistance || facing.sqrMagnitude < 1e-6f) return false;
        return Vector3.Angle(-facing, d) <= coneDegrees;
    }

    /// <summary>Attack approach / internal order: plans around base footprints once, then drives FORWARD; stops at a river bank.</summary>
    public bool MoveTo(Vector3 destination) => MoveTo(destination, float.PositiveInfinity, null);

    /// <summary>
    /// Player order with a speed limit (a group drives at its slowest member's speed, so it stays together) and an
    /// optional final facing (a formation faces the direction it was sent).
    /// </summary>
    public bool MoveTo(Vector3 destination, float maxSpeed, float? yaw) => MoveTo(destination, maxSpeed, yaw, false);

    /// <summary>
    /// As <see cref="MoveTo(Vector3, float, float?)"/>; with <paramref name="reverse"/> the unit backs to the destination
    /// when the route is one direct leg that lies within <see cref="GroupReverseConeDegrees"/> of behind it (otherwise
    /// it drives forward as usual).
    /// </summary>
    public bool MoveTo(Vector3 destination, float maxSpeed, float? yaw, bool reverse)
    {
        if (IsAirborne) { path.Clear(); path.Add(destination); reverse = false; }
        else GroundNavigation.PlanRoute(transform.position, destination, radius, path);
        if (path.Count == 0) return false;
        following = false;
        reversing = reverse && path.Count == 1
            && WantsReverse(transform.forward, transform.position, path[0], GroupReverseConeDegrees);
        index = 0;
        moving = true;
        facing = false;
        hasFinalYaw = yaw.HasValue;
        finalYaw = yaw ?? 0f;
        hazardChecks = true;
        speedLimit = maxSpeed > 0f ? maxSpeed : float.PositiveInfinity;
        return true;
    }

    /// <summary>
    /// Formation follow (GroupMovement): drive straight toward <paramref name="target"/> (the unit's slot in its moving
    /// group formation, already kept clear of water and obstacles by the formation) at most at
    /// <paramref name="maxSpeed"/> and never faster than the unit's own speed; on reaching it, turn to
    /// <paramref name="yaw"/> (the formation heading). Called every tick with the slot's new position: no route is
    /// planned, the facing state is kept while the slot has not moved away, so a unit standing in its slot simply
    /// turns with the formation instead of restarting. With <paramref name="reverse"/> the unit backs to the slot.
    /// </summary>
    public void FollowTo(Vector3 target, float maxSpeed, float yaw, bool reverse = false)
    {
        Vector3 pos = transform.position;
        float dx = target.x - pos.x, dz = target.z - pos.z;
        bool atSlot = dx * dx + dz * dz <= arriveTolerance * arriveTolerance;
        // Hull clearance: a vehicle parked in its slot that a refused turn nudged a few centimetres aside stays parked
        // (keeps turning there) instead of starting a drive back, whose pivot would nudge it further off.
        if (!atSlot && following && !moving && dx * dx + dz * dz <= ParkedSlotTolerance * ParkedSlotTolerance) atSlot = true;
        following = true;
        hasFinalYaw = true;
        finalYaw = yaw;
        speedLimit = maxSpeed > 0f ? maxSpeed : float.PositiveInfinity;
        hazardChecks = true;
        if (atSlot)
        {
            // Already in the slot: keep (or start) turning to the formation heading; no new leg.
            if (moving) { moving = false; reversing = false; path.Clear(); index = 0; }
            facing = Mathf.Abs(Mathf.DeltaAngle(transform.eulerAngles.y, yaw)) >= 0.5f;
            return;
        }

        path.Clear();
        path.Add(target);
        index = 0;
        moving = true;
        facing = false;
        reversing = reverse && WantsReverse(transform.forward, pos, target, GroupReverseConeDegrees);
    }

    /// <summary>Scripted path (deployment): follows the points as given, then turns to <paramref name="yaw"/> when set.</summary>
    public void FollowPath(IList<Vector3> points, float? yaw, bool checkHazards)
    {
        path.Clear();
        if (points != null) for (int i = 0; i < points.Count; i++) path.Add(points[i]);
        speedLimit = float.PositiveInfinity;
        reversing = false;
        following = false;
        index = 0;
        moving = path.Count > 0;
        hasFinalYaw = yaw.HasValue;
        finalYaw = yaw ?? 0f;
        facing = !moving && hasFinalYaw;
        hazardChecks = checkHazards;
        if (!moving && !facing) Arrived?.Invoke(this);
    }

    /// <summary>Fixed casemate gun: turn the whole vehicle to <paramref name="yaw"/> whenever it is not driving a leg.</summary>
    public void SetAimYaw(float yaw)
    {
        hasAimYaw = true;
        aimYaw = Mathf.DeltaAngle(0f, yaw);
    }

    /// <summary>No target: the hull is free again (a pending final facing resumes).</summary>
    public void ClearAimYaw() => hasAimYaw = false;

    public void Stop()
    {
        moving = false;
        facing = false;
        reversing = false;
        following = false;
        path.Clear();
        index = 0;
    }

    /// <summary>Places the unit on the terrain at its current XZ (used after spawning).</summary>
    public void SnapToGround()
    {
        Vector3 p = transform.position;
        if (GroundNavigation.TrySampleGround(p, out float h, out Vector3 n))
        {
            p.y = h + altitude;
            transform.position = p;
            if (!IsAirborne) groundNormal = n;
        }

        ApplyTilt(1f);
    }

    public void Tick(float deltaSeconds)
    {
        if (!moving && hasAimYaw)
        {
            // Hull aim owns the hull while not driving; the final facing (if any) waits.
            float adt = Mathf.Max(0f, deltaSeconds);
            Transform at = transform;
            aimClearSeconds = 0f;
            // Rest pose: here, facing the formation heading when one is still pending (the aim interrupted that turn).
            if (!aimAnchored) { aimAnchored = true; aimAnchor = at.position; aimAnchorYaw = facing && hasFinalYaw ? finalYaw : at.eulerAngles.y; }
            float current = at.eulerAngles.y;
            if (Mathf.Abs(Mathf.DeltaAngle(current, aimYaw)) > AimDeadbandDegrees)
                TryTurn(at, current, Mathf.MoveTowardsAngle(current, aimYaw, turnDegreesPerSecond * adt), adt, true);
            ApplyTilt(Mathf.Clamp01(adt * 8f));
            return;
        }

        if (!hasAimYaw) aimClearSeconds += Mathf.Max(0f, deltaSeconds);
        if (!moving && aimAnchored && aimClearSeconds >= AimReleaseSeconds) ReturnToAimAnchor(Mathf.Max(0f, deltaSeconds));
        if (moving) aimAnchored = false; // a drive order: the vehicle leaves the spot on purpose
        if (!moving && !facing) return;
        float dt = Mathf.Max(0f, deltaSeconds);
        Transform t = transform;

        if (facing)
        {
            float startYaw = t.eulerAngles.y;
            float yaw = Mathf.MoveTowardsAngle(startYaw, finalYaw, turnDegreesPerSecond * dt);
            if (!TryTurn(t, startYaw, yaw, dt)) yaw = startYaw;
            else HullBlockedSeconds = 0f;
            // A final turn that the parked neighbours' hulls keep refusing ends at the current heading (never overlapping).
            // (Deploying: the vehicle ahead always moves on, so it waits and finishes facing out.)
            bool hullGaveUp = HullBlockedSeconds >= GroupMovement.HullHoldArriveSeconds && VehicleHullSpacing.Applies(Owner);
            if (hullGaveUp || Mathf.Abs(Mathf.DeltaAngle(yaw, finalYaw)) < 0.5f)
            {
                facing = false;
                if (aimAnchored) aimAnchorYaw = finalYaw; // the formation heading is the rest heading
                Arrived?.Invoke(this);
            }

            return;
        }

        float budget = EffectiveSpeed * dt;
        int guard = 0;
        while (moving && guard++ < 4)
        {
            Vector3 pos = t.position;
            Vector3 target = path[index];
            Vector3 to = new Vector3(target.x - pos.x, 0f, target.z - pos.z);
            float distance = to.magnitude;
            if (distance <= arriveTolerance)
            {
                index++;
                if (index >= path.Count)
                {
                    moving = false;
                    reversing = false;
                    if (hasFinalYaw) facing = true;
                    else Arrived?.Invoke(this);
                }

                continue;
            }

            float desiredYaw = Mathf.Atan2(to.x, to.z) * Mathf.Rad2Deg;
            if (reversing) desiredYaw += 180f; // the rear points at the waypoint
            float currentYaw = t.eulerAngles.y;
            float newYaw = Mathf.MoveTowardsAngle(currentYaw, desiredYaw, turnDegreesPerSecond * dt);
            if (!TryTurn(t, currentYaw, newYaw, dt))
            {
                newYaw = currentYaw;
                if (StopShortHeldByHull(distance)) break;
            }

            float remaining = Mathf.Abs(Mathf.DeltaAngle(newYaw, desiredYaw));
            // Deployment turns on the spot at each waypoint (lane, corridor) and then drives straight: an arc through the
            // corner would cut into the parked front row; the lane / corridor crossings leave room to pivot in place.
            float allowedAngle = Owner != null && Owner.State == UnitState.Deploying ? DeploymentDriveAngle : driveAngle;
            if (remaining > allowedAngle || budget <= 0f) break; // pivot first

            float step = Mathf.Min(distance, budget * Mathf.Clamp01(Mathf.Cos(remaining * Mathf.Deg2Rad)));
            if (step <= 0f) break;
            Vector3 forward = reversing ? -t.forward : t.forward;
            Vector3 next = pos + new Vector3(forward.x, 0f, forward.z).normalized * step;
            bool hullBlocked = false;
            if (IsAirborne)
            {
                if (GroundNavigation.TrySampleGround(next, out float below, out _)) next.y = below + altitude;
                t.position = next;
                LastTravelDirection = Flat(next - pos);
                DistanceTravelled += step;
                budget -= step;
                if (step < distance) break;
                continue;
            }

            if (Owner != null) next = VehicleHullSpacing.ResolveStep(Owner, pos, next, newYaw, out hullBlocked);
            if (hullBlocked) HullBlockedSeconds += dt;
            else HullBlockedSeconds = 0f;
            step = new Vector3(next.x - pos.x, 0f, next.z - pos.z).magnitude;
            if (step <= 1e-5f)
            {
                // Held up by another hull this tick. Held at the end of its own drive, close to the destination, for as long
                // as a formation member is (GroupMovement.HullHoldArriveSeconds): it stops short there instead of pushing on
                // for ever into a vehicle that occupies the last few centimetres (never overlapping it).
                StopShortHeldByHull(distance);
                break;
            }
            if (hazardChecks && GroundNavigation.IsWater(next, radius * 0.5f))
            {
                Stop();
                Blocked?.Invoke(this);
                break;
            }

            if (GroundNavigation.TrySampleGround(next, out float h, out Vector3 n))
            {
                next.y = h;
                groundNormal = n;
            }

            t.position = next;
            LastTravelDirection = Flat(next - pos);
            DistanceTravelled += step;
            budget -= step;
            if (hullBlocked) break; // slid or stopped short: the rest of the step waits for the next tick
            if (step < distance) break; // budget used up
        }

        ApplyTilt(Mathf.Clamp01(dt * 8f));
    }

    private void ApplyTilt(float blend)
    {
        if (tiltRoot == null || tiltRoot == transform) return;
        Vector3 localNormal = transform.InverseTransformDirection(groundNormal);
        Quaternion target = Quaternion.FromToRotation(Vector3.up, localNormal);
        tiltRoot.localRotation = Quaternion.Slerp(tiltRoot.localRotation, target, blend);
    }

    private static Vector3 FlatOffset(Vector3 v) { v.y = 0f; return v; }

    private static Vector3 Flat(Vector3 v)
    {
        v.y = 0f;
        return v.sqrMagnitude > 1e-8f ? v.normalized : Vector3.forward;
    }
}
