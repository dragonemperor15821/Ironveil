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
        GroundNavigation.PlanRoute(transform.position, destination, radius, path);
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
            p.y = h;
            transform.position = p;
            groundNormal = n;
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
            float current = at.eulerAngles.y;
            if (Mathf.Abs(Mathf.DeltaAngle(current, aimYaw)) > 1e-3f)
                at.rotation = Quaternion.Euler(0f, Mathf.MoveTowardsAngle(current, aimYaw, turnDegreesPerSecond * adt), 0f);
            ApplyTilt(Mathf.Clamp01(adt * 8f));
            return;
        }

        if (!moving && !facing) return;
        float dt = Mathf.Max(0f, deltaSeconds);
        Transform t = transform;

        if (facing)
        {
            float yaw = Mathf.MoveTowardsAngle(t.eulerAngles.y, finalYaw, turnDegreesPerSecond * dt);
            t.rotation = Quaternion.Euler(0f, yaw, 0f);
            if (Mathf.Abs(Mathf.DeltaAngle(yaw, finalYaw)) < 0.5f)
            {
                facing = false;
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
            t.rotation = Quaternion.Euler(0f, newYaw, 0f);
            float remaining = Mathf.Abs(Mathf.DeltaAngle(newYaw, desiredYaw));
            if (remaining > driveAngle || budget <= 0f) break; // pivot first

            float step = Mathf.Min(distance, budget * Mathf.Clamp01(Mathf.Cos(remaining * Mathf.Deg2Rad)));
            if (step <= 0f) break;
            Vector3 forward = reversing ? -t.forward : t.forward;
            Vector3 next = pos + new Vector3(forward.x, 0f, forward.z).normalized * step;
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

    private static Vector3 Flat(Vector3 v)
    {
        v.y = 0f;
        return v.sqrMagnitude > 1e-8f ? v.normalized : Vector3.forward;
    }
}
