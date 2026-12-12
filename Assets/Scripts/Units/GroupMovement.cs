using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// GROUP MOVEMENT (2026-12-03): a move order sends each troop group as ONE formation instead of every vehicle driving
/// its own route to its own point.
///
///   - One <see cref="Formation"/> per group in the order (GroupFormation.Plan decides the blocks, the slot of every
///     troop in its block and the final, ground-checked positions). Troops without a group share one formation.
///   - The formation has a virtual LEADER with ONE shared route (GroundNavigation.PlanRoute, planned once with the
///     block's half-width as clearance, so the whole block passes beside a base) and a HEADING. The leader drives the
///     route at <see cref="CruiseFactor"/> x the slowest member's speed (the slowest troop can always catch up); the
///     heading turns toward each leg at <see cref="HeadingTurnDegreesPerSecond"/>, and the leader slows while it turns,
///     so the block wheels round instead of bending.
///   - Every member is steered to its SLOT = leader + its fixed offset (lateral, depth) in the heading's frame
///     (GroundMover.FollowTo). A member behind its slot drives faster (up to its own speed), one ahead of it slows, so
///     members do not bunch, overtake each other or oscillate. Members never choose their own routes or destinations.
///   - The leader waits for stragglers: beyond <see cref="LagSlowPitches"/> pitches of slot error it slows, beyond
///     <see cref="LagHoldPitches"/> it holds, so the formation (re)assembles before it marches on.
///   - OBSTACLES: a slot over water, a rail corridor or an obstacle is pulled in toward the leader's track (half the
///     lateral offset, then the track itself) until the ground is clear again, then returns to its place: the
///     formation squeezes past and reforms instead of breaking.
///   - LOCAL AVOIDANCE (vehicles have no physical collision): a member with a group-mate close ahead in its path slows
///     down and sidesteps to its right (both sidestep right in a head-on meeting, so they pass), so members never
///     drive through each other while the formation assembles, turns or settles.
///   - On arrival the members drive to the final positions of the plan and turn to the formation's facing.
///   - A destroyed or removed member leaves the formation and the rest are re-laid out as a smaller block (same
///     relative arrangement), without stopping the march. A member given another order (attack, a new move) leaves too.
/// Only movement is shared: health, damage, targeting, firing and every unit-specific value stay per vehicle.
/// Short orders behind the group (reverse, GroundMover.WantsReverse) do not use a formation: GroupFormation lays the
/// block out facing the old way and every member backs straight into its slot, which keeps the shape rigidly.
/// Ticked once per simulation step by UnitSystemDriver, before the units. Session state only.
/// </summary>
public static class GroupMovement
{
    /// <summary>The leader cruises at this fraction of the slowest member's speed, leaving every member room to catch up.</summary>
    public const float CruiseFactor = 0.9f;
    /// <summary>How fast the formation's heading turns toward the next leg of its route.</summary>
    public const float HeadingTurnDegreesPerSecond = 45f;
    /// <summary>Extra speed (world units per second) per world unit a member lies behind its slot.</summary>
    public const float CatchUpGain = 1.2f;
    /// <summary>Slot error (in pitches) above which the leader slows down for stragglers.</summary>
    public const float LagSlowPitches = 1.25f;
    /// <summary>Slot error (in pitches) at which the leader stops and waits.</summary>
    public const float LagHoldPitches = 3f;
    /// <summary>Members aim this many seconds of leader travel ahead of their slot, so they glide instead of stopping in it every frame.</summary>
    public const float LookAheadSeconds = 0.35f;
    /// <summary>Slots are checked against the ground at most this often (seconds).</summary>
    public const float SlotCheckInterval = 0.2f;
    /// <summary>A group-mate closer than this many pitches ahead in a member's path makes it yield and sidestep.</summary>
    public const float AvoidPitches = 0.9f;
    /// <summary>At this many pitches the yielding member has slowed to its crawl speed.</summary>
    public const float AvoidStopPitches = 0.62f;
    /// <summary>Members beside each other are pushed apart below this fraction of the side-by-side spacing.</summary>
    public const float SideSeparation = 0.85f;
    /// <summary>
    /// Settling: a member held up this long by another vehicle's hull (VehicleHullSpacing) counts as arrived, so a slot
    /// occupied by a vehicle outside the formation never keeps the formation open; it stops short instead of overlapping.
    /// </summary>
    public const float HullHoldArriveSeconds = 1.5f;
    /// <summary>
    /// Marching: while a member has been held up by a hull for this long, the leader does not stop for it (it keeps at
    /// least <see cref="HullHeldLeaderFactor"/> of its pace), so two groups meeting head-on move their slots past each
    /// other and the members pass around instead of waiting for each other for ever.
    /// </summary>
    public const float HullHeldLeaderSeconds = 0.3f;
    /// <summary>Settling: a member held up by a hull this long may swap its final slot with a mate (SwapHeldSlots).</summary>
    public const float HullSwapSeconds = 0.4f;
    /// <summary>Settling: a slot this close behind a member is backed into rather than turned round to.</summary>
    public const float SettleReverseDistance = 1.2f;
    /// <summary>Slot swaps made while settling (tests, diagnostics).</summary>
    public static int SlotSwaps { get; private set; }
    public const float HullHeldLeaderFactor = 0.4f;

    private static readonly Vector2[] Squeeze = { new Vector2(1f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, 1f), new Vector2(0f, 0.5f), new Vector2(0f, 0f) };

    public sealed class Formation
    {
        internal readonly List<GroundUnit> members = new List<GroundUnit>(8);
        internal readonly List<Vector2> offsets = new List<Vector2>(8);
        internal readonly List<Vector3> finals = new List<Vector3>(8);
        internal readonly List<int> squeeze = new List<int>(8);
        internal readonly List<Vector3> route = new List<Vector3>(4);
        internal int leg;
        internal float slotTimer;
        internal float finalYaw;
        internal Vector3 finalCentre;
        internal float radius = 0.34f;

        /// <summary>The group this formation moves (null for the shared block of ungrouped troops).</summary>
        public TroopGroups.Group Group { get; internal set; }
        public IReadOnlyList<GroundUnit> Members => members;
        /// <summary>Slot offset of member i: x = lateral (right of the heading), y = depth (along the heading).</summary>
        public IReadOnlyList<Vector2> Offsets => offsets;
        /// <summary>Where member i finally stands (ground-checked by GroupFormation).</summary>
        public IReadOnlyList<Vector3> Finals => finals;
        /// <summary>The leader's route (planned once); the last point is the block centre at the destination.</summary>
        public IReadOnlyList<Vector3> Route => route;
        public int Leg => leg;
        /// <summary>The virtual leader: the moving centre of the block.</summary>
        public Vector3 Leader { get; internal set; }
        /// <summary>The formation's facing (XZ, normalised).</summary>
        public Vector3 Heading { get; internal set; } = Vector3.forward;
        public Vector3 Right => new Vector3(Heading.z, 0f, -Heading.x);
        public float Pitch { get; internal set; }
        /// <summary>Row spacing (front to back); local avoidance keeps at least this fraction of it between mates.</summary>
        public float DepthPitch { get; internal set; }
        /// <summary>The leader's cruise speed (CruiseFactor x the slowest member).</summary>
        public float CruiseSpeed { get; internal set; }
        /// <summary>The leader's speed in the last step (lower while turning or waiting for stragglers).</summary>
        public float CurrentSpeed { get; internal set; }
        public bool LeaderArrived { get; internal set; }
        /// <summary>Largest distance of a member from its slot in the last step.</summary>
        public float MaxSlotError { get; internal set; }

        /// <summary>The ideal slot of member <paramref name="i"/> around the leader (before any squeeze past obstacles).</summary>
        public Vector3 SlotOf(int i) => Leader + Right * offsets[i].x + Heading * offsets[i].y;

        public int IndexOf(GroundUnit unit) => members.IndexOf(unit);
    }

    private static readonly List<Formation> formations = new List<Formation>(8);
    private static readonly Dictionary<GroundUnit, Formation> byUnit = new Dictionary<GroundUnit, Formation>(32);
    private static readonly Stack<Formation> pool = new Stack<Formation>();
    private static readonly List<int> blockScratch = new List<int>(32);
    private static bool subscribed;

    /// <summary>Raised when a formation starts, loses a member or completes.</summary>
    public static event Action Changed;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetForPlaySession()
    {
        Clear();
        Changed = null;
        UnitRegistry.Unregistered -= OnUnregistered;
        subscribed = false;
    }

    public static IReadOnlyList<Formation> Active => formations;

    public static Formation FormationOf(GroundUnit unit) => unit != null && byUnit.TryGetValue(unit, out Formation f) ? f : null;

    /// <summary>Forgets every formation (tests, new world). The units keep their current mover state.</summary>
    public static void Clear()
    {
        foreach (Formation f in formations) Recycle(f);
        formations.Clear();
        byUnit.Clear();
    }

    // ------------------------------------------------------------------ orders

    /// <summary>
    /// Starts one formation per block of <paramref name="plan"/> (a forward GroupFormation plan). Every unit leaves any
    /// formation it was in. Returns the number of units now marching. The first step runs at once, so every member has
    /// its slot target before the next frame.
    /// </summary>
    public static int Begin(IReadOnlyList<GroupFormation.Assignment> plan)
    {
        if (plan == null || plan.Count == 0) return 0;
        Subscribe();
        for (int i = 0; i < plan.Count; i++) if (plan[i].unit != null) Detach(plan[i].unit, false);

        int marching = 0;
        blockScratch.Clear();
        for (int i = 0; i < plan.Count; i++) if (!blockScratch.Contains(plan[i].block)) blockScratch.Add(plan[i].block);
        foreach (int block in blockScratch)
        {
            Formation f = pool.Count > 0 ? pool.Pop() : new Formation();
            Vector3 centre = Vector3.zero;
            float slowest = float.PositiveInfinity;
            GroupFormation.Assignment first = default;
            bool any = false;
            for (int i = 0; i < plan.Count; i++)
            {
                GroupFormation.Assignment a = plan[i];
                if (a.block != block || a.unit == null || !a.unit.IsSelectable) continue;
                if (!any) { first = a; any = true; }
                f.members.Add(a.unit);
                f.offsets.Add(a.offset);
                f.finals.Add(a.position);
                f.squeeze.Add(0);
                centre += a.unit.transform.position;
                slowest = Mathf.Min(slowest, a.unit.Mover != null ? a.unit.Mover.Speed : float.PositiveInfinity);
                if (a.unit.Definition != null) f.radius = Mathf.Max(f.radius, a.unit.Definition.footprintRadius);
            }

            if (!any) { Recycle(f); continue; }
            centre /= f.members.Count;
            f.Group = first.group;
            f.Pitch = first.pitch;
            f.DepthPitch = first.depthPitch > 0f ? first.depthPitch : first.pitch;
            f.finalCentre = first.blockCentre;
            f.finalYaw = first.yaw;
            f.CruiseSpeed = (float.IsInfinity(slowest) ? 1f : slowest) * CruiseFactor;
            f.Leader = new Vector3(centre.x, first.blockCentre.y, centre.z);
            float halfWidth = HalfExtent(f);
            GroundNavigation.PlanRoute(f.Leader, first.blockCentre, halfWidth, f.route);
            if (f.route.Count == 0) f.route.Add(first.blockCentre);
            Vector3 toFirst = f.route[0] - f.Leader;
            toFirst.y = 0f;
            f.Heading = toFirst.sqrMagnitude > 0.25f ? toFirst.normalized : first.forward;
            f.leg = 0;
            f.slotTimer = 0f;
            f.LeaderArrived = false;
            formations.Add(f);
            foreach (GroundUnit u in f.members)
            {
                byUnit[u] = f;
                u.BeginGroupMarch();
                marching++;
            }

            Step(f, 0f);
        }

        Raise();
        return marching;
    }

    /// <summary>Takes <paramref name="unit"/> out of its formation (another order, death, removal); the rest re-form.</summary>
    public static void Detach(GroundUnit unit) => Detach(unit, true);

    /// <summary>
    /// Ends the march of <paramref name="unit"/>'s whole formation where it stands (GroupBaseAttack, 2026-12-12: every
    /// member already reaches a Flak, so the block stops and fires instead of driving on to its exact slots - a fixed
    /// casemate cannot aim while it drives). Every member's mover stops; positions, hull spacing and groups are kept.
    /// </summary>
    public static void HaltFormationOf(GroundUnit unit)
    {
        Formation f = FormationOf(unit);
        if (f == null) return;
        foreach (GroundUnit u in f.members)
        {
            if (ReferenceEquals(u, null)) continue;
            byUnit.Remove(u);
            if (u != null && u.Mover != null) u.Mover.Stop();
        }

        formations.Remove(f);
        Recycle(f);
        Raise();
    }

    private static void Detach(GroundUnit unit, bool relayout)
    {
        if (ReferenceEquals(unit, null) || !byUnit.TryGetValue(unit, out Formation f)) return;
        byUnit.Remove(unit);
        int i = f.members.IndexOf(unit);
        if (i >= 0) RemoveMember(f, i);
        if (f.members.Count == 0) { formations.Remove(f); Recycle(f); }
        else if (relayout) Relayout(f);
        Raise();
    }

    // ------------------------------------------------------------------ simulation

    /// <summary>One step of every formation (UnitSystemDriver, before the units move).</summary>
    public static void Tick(float deltaSeconds)
    {
        if (formations.Count == 0 || !(deltaSeconds >= 0f)) return;
        bool changed = false;
        for (int i = formations.Count - 1; i >= 0; i--)
        {
            if (i >= formations.Count) continue;
            Formation f = formations[i];
            if (Step(f, deltaSeconds)) continue;
            foreach (GroundUnit u in f.members)
            {
                if (ReferenceEquals(u, null)) continue;
                byUnit.Remove(u);
                // A member counted as arrived because a hull held it (HullHoldArriveSeconds) stops where it stands, short
                // of its slot, instead of following a formation that no longer exists.
                if (u != null && u.Mover != null && u.Mover.IsFollowingFormation && u.Mover.HullBlockedSeconds >= HullHoldArriveSeconds) u.Mover.Stop();
            }

            formations.RemoveAt(i);
            Recycle(f);
            changed = true;
        }

        if (changed) Raise();
    }

    /// <summary>Advances one formation; false once it has finished (every member at its final position) or is empty.</summary>
    private static bool Step(Formation f, float dt)
    {
        bool lost = false;
        for (int i = f.members.Count - 1; i >= 0; i--)
        {
            GroundUnit u = f.members[i];
            if (u != null && u.IsAlive && u.State == UnitState.Ready) continue;
            if (!ReferenceEquals(u, null)) byUnit.Remove(u);
            RemoveMember(f, i);
            lost = true;
        }

        if (f.members.Count == 0) return false;
        if (lost) Relayout(f);

        // Slot error: how far the members are from where the formation wants them.
        float worst = 0f;
        for (int i = 0; i < f.members.Count; i++)
        {
            Vector3 d = SqueezedSlot(f, i) - f.members[i].transform.position;
            d.y = 0f;
            worst = Mathf.Max(worst, d.magnitude);
        }

        f.MaxSlotError = worst;
        if (!f.LeaderArrived) AdvanceLeader(f, dt, worst);

        f.slotTimer -= dt;
        bool recheck = f.slotTimer <= 0f;
        if (recheck) f.slotTimer = SlotCheckInterval;

        float yaw = Mathf.Atan2(f.Heading.x, f.Heading.z) * Mathf.Rad2Deg;
        if (f.LeaderArrived) SwapHeldSlots(f);
        bool allArrived = true;
        for (int i = 0; i < f.members.Count; i++)
        {
            GroundUnit u = f.members[i];
            if (f.LeaderArrived)
            {
                Vector3 final = f.finals[i];
                // Settling: avoidance may only slow the member, never move its target - a pushed target would be
                // reached and taken as "arrived", leaving the member short of its slot (seen at the compact spacing).
                Vector3 probe = final;
                float settle = Avoid(f, i, ref probe) * (u.Mover != null ? u.Mover.Speed : 1f);
                // Hull clearance: a slot a short way BEHIND the vehicle is backed into (GroundMover reverse cone) instead
                // of pivoting round among its parked neighbours, which their hulls would refuse.
                u.FollowFormation(final, settle, f.finalYaw, reverse: FlatDistance(u.transform.position, final) < SettleReverseDistance);
                // A fixed-gun vehicle (T28) standing in its slot while its hull aims at a target has arrived: its final
                // facing waits for the aim (GroundMover hull aim) and resumes when the target is gone, so the formation
                // must not stay open for as long as the fight lasts. Every other unit: unchanged.
                bool heldByHull = u.Mover.HullBlockedSeconds >= HullHoldArriveSeconds;
                if (!heldByHull && (u.Mover.IsDriving || (u.Mover.IsMoving && !u.Mover.IsAimingHull))) allArrived = false;
                continue;
            }

            allArrived = false;
            if (recheck) f.squeeze[i] = FindSqueeze(f, i);
            Vector3 slot = SqueezedSlot(f, i);
            Vector3 pos = u.transform.position;
            Vector3 d = slot - pos;
            d.y = 0f;
            float along = Vector3.Dot(d, f.Heading); // > 0: behind the slot
            float own = u.Mover != null ? u.Mover.Speed : f.CruiseSpeed;
            float speed = f.CurrentSpeed > 0.01f
                ? Mathf.Clamp(f.CurrentSpeed + CatchUpGain * along, 0.15f * f.CurrentSpeed, own)
                : Mathf.Min(own, Mathf.Max(0.25f * own, CatchUpGain * d.magnitude));
            Vector3 aim = f.CurrentSpeed > 0.01f ? slot + f.Heading * (f.CurrentSpeed * LookAheadSeconds) : slot;
            speed *= Avoid(f, i, ref aim);
            u.FollowFormation(aim, speed, yaw);
        }

        return !(f.LeaderArrived && allArrived);
    }

    /// <summary>
    /// Local avoidance for member <paramref name="i"/> heading for <paramref name="aim"/>: for every group-mate closer
    /// than <see cref="AvoidPitches"/> and roughly ahead in its path, the member slows (down to a crawl at
    /// <see cref="AvoidStopPitches"/>) and its aim is pushed to the side away from the mate (to its right when the
    /// mate is dead ahead). Returns the speed factor (0.2..1). Allocation-free; O(members) per member.
    /// </summary>
    private static float Avoid(Formation f, int i, ref Vector3 aim)
    {
        Vector3 p = f.members[i].transform.position;
        Vector3 dir = aim - p;
        dir.y = 0f;
        float length = dir.magnitude;
        if (length < 1e-4f) return 1f;
        dir /= length;
        Vector3 right = new Vector3(dir.z, 0f, -dir.x);
        float avoid = Mathf.Max(f.Pitch, f.DepthPitch); // hull lengths, not just the side-by-side spacing
        float near = AvoidPitches * avoid, stop = AvoidStopPitches * avoid;
        float factor = 1f;
        Vector3 push = Vector3.zero;
        // Final approach: slots never overlap (GroupFormation spacing), so a mate already PARKED in its own final slot
        // cannot block this member's last stretch into its slot - it is ignored, otherwise the compact side-by-side
        // spacing (closer than the avoidance radius) pushes the member away from its slot for ever.
        bool finalApproach = f.LeaderArrived && length < near * 1.5f;
        for (int j = 0; j < f.members.Count; j++)
        {
            if (j == i) continue;
            if (finalApproach && IsParked(f, j)) continue;
            Vector3 v = f.members[j].transform.position - p;
            v.y = 0f;
            float d = v.magnitude;
            if (d >= near || d < 1e-5f) continue;
            Vector3 vn = v / d;
            if (Vector3.Dot(vn, dir) < 0.35f)
            {
                // Beside or behind: no slowing, but never closer than SideSeparation x the row spacing (about a hull
                // width plus clearance): a gentle sideways push apart, needed at the compact spacing.
                // Marching only: once the leader has arrived every member settles into its own non-overlapping slot.
                float sep = SideSeparation * f.Pitch;
                if (!f.LeaderArrived && d < sep) push -= vn * (1f - d / sep);
                continue;
            }
            float k = Mathf.Clamp01((d - stop) / (near - stop));
            factor = Mathf.Min(factor, Mathf.Max(0.2f, k));
            float side = Vector3.Dot(vn, right);
            push += (side > 0.15f ? -right : right) * (1f - k); // away from the mate; dead ahead: keep right
        }

        // Push in proportion to how close the conflicts are (at most one spacing), so a slight side overlap only nudges.
        if (push.sqrMagnitude > 0f) aim = p + dir * Mathf.Min(length, f.Pitch) + Vector3.ClampMagnitude(push, 1f) * f.Pitch;
        return factor;
    }

    /// <summary>
    /// Settling (hull clearance): two members that hold each other up on the way to their slots - crossing paths
    /// inside a compact block, where the gap between hulls is narrower than a hull - swap their final slots when that
    /// shortens their combined way. The layout is unchanged; only who stands where. At most one swap per step.
    /// </summary>
    private static void SwapHeldSlots(Formation f)
    {
        for (int i = 0; i < f.members.Count; i++)
        {
            GroundUnit a = f.members[i];
            if (a == null || a.Mover == null || a.Mover.HullBlockedSeconds < HullSwapSeconds) continue;
            for (int j = 0; j < f.members.Count; j++)
            {
                GroundUnit b = f.members[j];
                if (j == i || b == null || b.Mover == null || IsParked(f, j) && b.Mover.HullBlockedSeconds <= 0f) continue;
                if (a.Definition != b.Definition) continue; // same vehicle type: the slots fit either
                float now = FlatDistance(a.transform.position, f.finals[i]) + FlatDistance(b.transform.position, f.finals[j]);
                float swapped = FlatDistance(a.transform.position, f.finals[j]) + FlatDistance(b.transform.position, f.finals[i]);
                if (swapped >= now - 0.05f) continue;
                (f.finals[i], f.finals[j]) = (f.finals[j], f.finals[i]);
                (f.offsets[i], f.offsets[j]) = (f.offsets[j], f.offsets[i]);
                (f.squeeze[i], f.squeeze[j]) = (f.squeeze[j], f.squeeze[i]);
                SlotSwaps++;
                return;
            }
        }
    }

    private static float FlatDistance(Vector3 a, Vector3 b)
    {
        float dx = a.x - b.x, dz = a.z - b.z;
        return Mathf.Sqrt(dx * dx + dz * dz);
    }

    /// <summary>Member <paramref name="j"/> stands still in its final slot.</summary>
    private static bool IsParked(Formation f, int j)
    {
        GroundUnit u = f.members[j];
        if (u == null || (u.Mover != null && u.Mover.IsDriving)) return false;
        Vector3 d = f.finals[j] - u.transform.position;
        d.y = 0f;
        return d.sqrMagnitude < 0.1f * 0.1f;
    }

    private static void AdvanceLeader(Formation f, float dt, float slotError)
    {
        float slow = LagSlowPitches * f.Pitch, hold = LagHoldPitches * f.Pitch;
        float lagFactor = slotError <= slow ? 1f : slotError >= hold ? 0f : 1f - (slotError - slow) / (hold - slow);
        for (int i = 0; i < f.members.Count && lagFactor < HullHeldLeaderFactor; i++)
            if (f.members[i] != null && f.members[i].Mover.HullBlockedSeconds >= HullHeldLeaderSeconds) lagFactor = HullHeldLeaderFactor;

        Vector3 target = f.route[f.leg];
        Vector3 to = target - f.Leader;
        to.y = 0f;
        while (to.sqrMagnitude < 1e-6f && f.leg < f.route.Count - 1)
        {
            f.leg++;
            target = f.route[f.leg];
            to = target - f.Leader;
            to.y = 0f;
        }

        float distance = to.magnitude;
        if (distance < 1e-3f)
        {
            Arrive(f);
            return;
        }

        Vector3 desired = to / distance;
        // The last few pitches of the route: the block turns to its final facing as it settles.
        if (f.leg == f.route.Count - 1 && distance < f.Pitch * 2f) desired = Vector3.Slerp(FinalForward(f), desired, distance / (f.Pitch * 2f)).normalized;
        float angle = Vector3.SignedAngle(f.Heading, desired, Vector3.up);
        float turn = Mathf.Clamp(angle, -HeadingTurnDegreesPerSecond * dt, HeadingTurnDegreesPerSecond * dt);
        f.Heading = (Quaternion.Euler(0f, turn, 0f) * f.Heading).normalized;
        float remaining = Mathf.Abs(angle - turn);
        float turnFactor = Mathf.Clamp(1f - (remaining - 15f) / 60f, 0.25f, 1f);

        f.CurrentSpeed = f.CruiseSpeed * lagFactor * turnFactor;
        float step = Mathf.Min(distance, f.CurrentSpeed * dt);
        Vector3 next = f.Leader + to / distance * step;
        next.y = target.y;
        f.Leader = next;
        if (step >= distance - 1e-4f)
        {
            if (f.leg < f.route.Count - 1) f.leg++;
            else Arrive(f);
        }
    }

    private static void Arrive(Formation f)
    {
        f.LeaderArrived = true;
        f.CurrentSpeed = 0f;
        f.Leader = f.finalCentre;
        f.Heading = FinalForward(f);
    }

    private static Vector3 FinalForward(Formation f) => Quaternion.Euler(0f, f.finalYaw, 0f) * Vector3.forward;

    /// <summary>Member i's slot after squeezing toward the leader's track (obstacles).</summary>
    private static Vector3 SqueezedSlot(Formation f, int i)
    {
        Vector2 s = Squeeze[Mathf.Clamp(f.squeeze[i], 0, Squeeze.Length - 1)];
        Vector2 o = f.offsets[i];
        return f.Leader + f.Right * (o.x * s.x) + f.Heading * (o.y * s.y);
    }

    /// <summary>The least squeeze whose slot stands on clear ground (water, rails and obstacles excluded).</summary>
    private static int FindSqueeze(Formation f, int i)
    {
        UnitDeploymentSettings s = UnitDeploymentSettings.Current;
        GroundUnit u = f.members[i];
        float r = u.Definition != null ? u.Definition.footprintRadius : f.radius;
        Vector2 o = f.offsets[i];
        for (int k = 0; k < Squeeze.Length; k++)
        {
            Vector3 p = f.Leader + f.Right * (o.x * Squeeze[k].x) + f.Heading * (o.y * Squeeze[k].y);
            if (GroundNavigation.IsWater(p, r + s.waterMargin) || GroundNavigation.IsRail(p, r + s.railMargin)) continue;
            if (GroundNavigation.HitsObstacle(p, r, s.obstacleMargin) && !GroundNavigation.HitsObstacle(u.transform.position, r, s.obstacleMargin)) continue;
            return k;
        }

        return Squeeze.Length - 1;
    }

    // ------------------------------------------------------------------ layout

    /// <summary>
    /// Lays the remaining members out as a block of their new size, keeping their relative arrangement (members are
    /// re-assigned in their old slot order: front to back, left to right). Final positions move with them.
    /// </summary>
    private static void Relayout(Formation f)
    {
        int n = f.members.Count;
        if (n == 0) return;
        // Current slot order of the survivors.
        var order = new List<int>(n);
        for (int i = 0; i < n; i++) order.Add(i);
        order.Sort((a, b) =>
        {
            int depth = f.offsets[b].y.CompareTo(f.offsets[a].y);
            return depth != 0 ? depth : f.offsets[a].x.CompareTo(f.offsets[b].x);
        });

        var members = new List<GroundUnit>(n);
        foreach (int i in order) members.Add(f.members[i]);
        GroupFormation.Spacing sp = GroupFormation.SpacingFor(members);
        Vector3 finalForward = FinalForward(f), finalRight = new Vector3(finalForward.z, 0f, -finalForward.x);
        UnitDeploymentSettings s = UnitDeploymentSettings.Current;
        f.members.Clear();
        f.offsets.Clear();
        f.finals.Clear();
        f.squeeze.Clear();
        for (int k = 0; k < n; k++)
        {
            Vector2 offset = GroupFormation.SlotOffset(n, k, sp); // the symmetric layout for the new count
            GroundUnit u = members[k];
            Vector3 final = f.finalCentre + finalRight * offset.x + finalForward * offset.y;
            float r = u.Definition != null ? u.Definition.footprintRadius : f.radius;
            if (UnitDeployment.IsGroundValid(final, r, s, out Vector3 grounded)) final = grounded;
            f.members.Add(u);
            f.offsets.Add(offset);
            f.finals.Add(final);
            f.squeeze.Add(0);
        }

        f.slotTimer = 0f;
    }

    private static float HalfExtent(Formation f)
    {
        float half = f.radius;
        for (int i = 0; i < f.offsets.Count; i++) half = Mathf.Max(half, f.offsets[i].magnitude + f.radius);
        return half;
    }

    private static void RemoveMember(Formation f, int i)
    {
        f.members.RemoveAt(i);
        f.offsets.RemoveAt(i);
        f.finals.RemoveAt(i);
        f.squeeze.RemoveAt(i);
    }

    private static void Recycle(Formation f)
    {
        f.members.Clear();
        f.offsets.Clear();
        f.finals.Clear();
        f.squeeze.Clear();
        f.route.Clear();
        f.Group = null;
        f.LeaderArrived = false;
        f.CurrentSpeed = 0f;
        f.MaxSlotError = 0f;
        f.radius = 0.34f;
        pool.Push(f);
    }

    private static void Subscribe()
    {
        if (subscribed) return;
        subscribed = true;
        UnitRegistry.Unregistered += OnUnregistered;
    }

    private static void OnUnregistered(GroundUnit unit) => Detach(unit);

    private static void Raise()
    {
        Action handlers = Changed;
        if (handlers == null) return;
        foreach (Delegate d in handlers.GetInvocationList())
        {
            try { ((Action)d)(); }
            catch (Exception e) { Debug.LogException(e); }
        }
    }
}
