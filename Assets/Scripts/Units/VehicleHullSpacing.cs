using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// HULL SPACING (2026-12-11, live-verification follow-up): ground vehicles never drive or turn into each other.
///
/// Live gameplay showed hulls overlapping (up to 0.17 units) while groups approached a base, crossed each other or
/// turned in place: group avoidance only knew its own mates, measured centre distances, and let a blocked member creep
/// on at 20% speed. This is ONE rule applied in GroundMover to every movement step and every hull rotation, for every
/// order (group march, settling, base attack approach, individual chase, deployment), between all vehicles of the same
/// domain - group-mates or not.
///
///   - Geometry: each vehicle's MEASURED hull rectangle (GroundUnit.HullSize / HullCentre: the meshes' footprint in the
///     unit's own frame; vehicles have no physics colliders) at its ACTUAL heading; separating-axis test.
///   - A step or rotation is allowed when it keeps at least <see cref="Clearance"/> to every other hull, or when it does
///     not bring the two hulls closer than they already are (so vehicles that are too close can always move apart).
///   - A blocked step slides along the other hull (the part of the step toward it is removed); head-on it sidesteps to
///     the right of its travel, so two vehicles meeting nose to nose pass each other instead of locking.
///   - A blocked rotation (two neighbours pivoting into each other) nudges the vehicle a little away from the hull in
///     the way; the turn continues once there is room.
///   - Long moves are swept in steps of at most <see cref="MaxSweepStep"/>, so a fast step cannot jump through a hull.
///   - Neighbours are found in a fine grid (<see cref="GridCell"/>) built once per simulation step (and again when a
///     unit appears or goes); each lookup is widened by the most any vehicle can move within the step, so no hull is
///     missed while the cost grows with the vehicles nearby, not with every vehicle on the map. Vehicles out of that
///     range are dropped by their position at grid build, before the full test (2026-12-15); the decisions are those of
///     the original search, kept as the reference in HullSpacingEquivalenceTests. Code that places a vehicle elsewhere
///     in the middle of a step (a teleport, not driving) must call <see cref="InvalidateGrid"/>.
/// Vehicle models, speeds, turn rates, ranges and statistics are unchanged; only where a step may go is limited.
/// SCOPE: troops in the field (UnitState.Ready: every move order, formation march, reform and base attack).
/// DEPLOYMENT (approved exemption with safeguards, 2026-12-11): a troop still DEPLOYING from its base is exempt from the
/// field rule - enforcing it against the parked formation at the gate stalled deployment and production - and keeps the
/// existing deployment spacing (gate threshold, reserved distinct slots, the lane and corridors). Only this applies to it:
///   - deploying vehicles never run into each other: each keeps <see cref="DeploymentFollowGap"/> behind every vehicle
///     that started deploying BEFORE it (right of way by spawn order, so the queue can never lock) and waits there - no
///     sliding or nudging off its scripted route;
///   - field vehicles give way to deploying ones (a field troop is held by a deploying hull, never the reverse), and a
///     deploying vehicle never moves a parked one (only the moving vehicle's own position is ever changed);
///   - the moment a vehicle has finished deploying (UnitState.Ready, in its slot) the normal field rule governs it.
/// The exemption covers nothing else: ordinary battlefield movement and combat formations always use the field rule.
/// </summary>
public static class VehicleHullSpacing
{
    /// <summary>Smallest gap (world units) a moving vehicle keeps to another hull. Formation slots leave 0.15 or more.</summary>
    public const float Clearance = 0.01f;
    /// <summary>Longest single sweep step (world units).</summary>
    public const float MaxSweepStep = 0.08f;

    /// <summary>Hull spacing on/off (on in gameplay; a test may switch it off to compare).</summary>
    public static bool Enabled = true;

    /// <summary>Steps or rotations refused or redirected since the last reset (tests, diagnostics).</summary>
    public static int Blocks { get; private set; }
    public static int Slides { get; private set; }
    public static int Nudges { get; private set; }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetForPlaySession()
    {
        Enabled = true;
        ResetCounters();
    }

    public static void ResetCounters() { Blocks = 0; Slides = 0; Nudges = 0; }

    // ------------------------------------------------------------------ neighbour grid

    /// <summary>Cell size (world units) of the neighbour grid.</summary>
    public const float GridCell = 2f;
    /// <summary>A vehicle and where it stood when the grid was built.</summary>
    private struct Entry { public GroundUnit unit; public float x, z; }
    private static readonly Dictionary<long, List<Entry>> grid = new Dictionary<long, List<Entry>>(128);
    private static readonly Stack<List<Entry>> freeCells = new Stack<List<Entry>>();
    private static bool gridValid;
    private static int gridRegistryVersion = -1;
    private static float stepSeconds = 0.25f;
    private static float maxReach, maxDeployGap, movePad;

    /// <summary>A new simulation step of <paramref name="deltaSeconds"/>: units moved, the grid is rebuilt on first use.</summary>
    public static void BeginStep(float deltaSeconds)
    {
        gridValid = false;
        if (deltaSeconds > 0f) stepSeconds = deltaSeconds;
    }

    /// <summary>The grid is rebuilt on next use. Required after placing a vehicle elsewhere in the middle of a step.</summary>
    public static void InvalidateGrid() => gridValid = false;

    private static int GridCoord(float v) => Mathf.FloorToInt(v / GridCell);
    private static long GridKey(int x, int z) => ((long)x << 32) ^ (uint)z;

    private static void EnsureGrid()
    {
        if (gridValid && gridRegistryVersion == UnitRegistry.Version) return;
        gridValid = true;
        gridRegistryVersion = UnitRegistry.Version;
        foreach (List<Entry> l in grid.Values) { l.Clear(); freeCells.Push(l); }
        grid.Clear();
        maxReach = 0f;
        maxDeployGap = 0f;
        float maxSpeed = 0f;
        IReadOnlyList<GroundUnit> all = UnitRegistry.All;
        for (int i = 0; i < all.Count; i++)
        {
            GroundUnit u = all[i];
            if (u == null || !u.IsAlive || u.HullSize.x <= 0f || u.HullSize.y <= 0f) continue;
            if (u.Mover != null && u.Mover.IsAirborne) continue; // aircraft fly over the vehicles
            Vector3 p = u.transform.position;
            long key = GridKey(GridCoord(p.x), GridCoord(p.z));
            if (!grid.TryGetValue(key, out List<Entry> list))
            {
                list = freeCells.Count > 0 ? freeCells.Pop() : new List<Entry>(8);
                grid.Add(key, list);
            }

            list.Add(new Entry { unit = u, x = p.x, z = p.z });
            maxReach = Mathf.Max(maxReach, Reach(u));
            maxDeployGap = Mathf.Max(maxDeployGap, DeploymentFollowGap(u));
            if (u.Mover != null) maxSpeed = Mathf.Max(maxSpeed, u.Mover.Speed);
        }

        // Anyone may have moved this far since the grid was built (drive step plus clearance nudges / yields).
        movePad = 3f * maxSpeed * stepSeconds + 0.5f;
    }

    // ------------------------------------------------------------------ geometry

    private static Vector2 Forward(float yaw)
    {
        float r = yaw * Mathf.Deg2Rad;
        return new Vector2(Mathf.Sin(r), Mathf.Cos(r));
    }

    /// <summary>
    /// Separation of two oriented rectangles (centres, forward axes, size x = width, y = length): the largest gap along
    /// the four separating axes. Positive: apart by at least that much; negative: overlapping by that much (depth).
    /// </summary>
    public static float Gap(Vector2 ca, Vector2 fa, Vector2 sizeA, Vector2 cb, Vector2 fb, Vector2 sizeB)
    {
        Vector2 ra = new Vector2(fa.y, -fa.x), rb = new Vector2(fb.y, -fb.x);
        Vector2 d = cb - ca;
        float best = float.NegativeInfinity;
        for (int k = 0; k < 4; k++)
        {
            Vector2 ax = k == 0 ? fa : k == 1 ? ra : k == 2 ? fb : rb;
            float ea = Mathf.Abs(Vector2.Dot(fa, ax)) * sizeA.y * 0.5f + Mathf.Abs(Vector2.Dot(ra, ax)) * sizeA.x * 0.5f;
            float eb = Mathf.Abs(Vector2.Dot(fb, ax)) * sizeB.y * 0.5f + Mathf.Abs(Vector2.Dot(rb, ax)) * sizeB.x * 0.5f;
            float g = Mathf.Abs(Vector2.Dot(d, ax)) - ea - eb;
            if (g > best) best = g;
        }

        return best;
    }

    private static Vector2 HullCentre(GroundUnit u, Vector3 position, Vector2 forward)
    {
        Vector2 right = new Vector2(forward.y, -forward.x);
        return new Vector2(position.x, position.z) + right * u.HullCentre.x + forward * u.HullCentre.y;
    }

    /// <summary>Gap between <paramref name="a"/> placed at (<paramref name="position"/>, <paramref name="yaw"/>) and <paramref name="b"/> where it stands.</summary>
    public static float GapAt(GroundUnit a, Vector3 position, float yaw, GroundUnit b)
    {
        Vector2 fa = Forward(yaw), fb = Forward(b.transform.eulerAngles.y);
        return Gap(HullCentre(a, position, fa), fa, a.HullSize, HullCentre(b, b.transform.position, fb), fb, b.HullSize);
    }

    /// <summary>Current gap between two units' hulls.</summary>
    public static float GapBetween(GroundUnit a, GroundUnit b) => GapAt(a, a.transform.position, a.transform.eulerAngles.y, b);

    private static float Reach(GroundUnit u) => 0.5f * u.HullSize.magnitude + u.HullCentre.magnitude;

    /// <summary>True when the normal FIELD rule governs <paramref name="a"/>: a living field troop (Ready) with a measured hull.</summary>
    public static bool Applies(GroundUnit a) =>
        a != null && a.State == UnitState.Ready && a.HullSize.x > 0f && a.HullSize.y > 0f;

    /// <summary>True when <paramref name="a"/> is under the deployment safeguard (deploying, with a measured hull).</summary>
    public static bool InDeployment(GroundUnit a) =>
        a != null && a.State == UnitState.Deploying && a.IsAlive && a.HullSize.x > 0f && a.HullSize.y > 0f;

    private static bool Governed(GroundUnit a) => Applies(a) || InDeployment(a);

    /// <summary>
    /// Gap a deploying vehicle keeps behind <paramref name="leader"/> (an earlier deploying vehicle): the leader's half
    /// hull length plus twice its hull-centre offset, so the leader can pivot in place (into a corridor or its slot)
    /// without its swinging hull reaching the follower (a rotated rectangle stays within its half length of the unrotated
    /// one), plus <see cref="Clearance"/>.
    /// </summary>
    public static float DeploymentFollowGap(GroundUnit leader) =>
        0.5f * leader.HullSize.y + 2f * leader.HullCentre.magnitude + Clearance;

    private static bool Relevant(GroundUnit a, GroundUnit b, Vector3 around)
    {
        if (b == null || ReferenceEquals(a, b) || !b.IsAlive || b.Definition == null || a.Definition == null) return false;
        if (a.State == UnitState.Deploying)
        {
            // Deployment: held only by vehicles that started deploying before it (never by the parked formation).
            if (b.State != UnitState.Deploying || b.Serial >= a.Serial) return false;
        }
        else if (b.State != UnitState.Ready && b.State != UnitState.Deploying) return false; // field troops yield to deployment
        if (b.Definition.domain != a.Definition.domain) return false;
        if (b.HullSize.x <= 0f || b.HullSize.y <= 0f) return false;
        Vector3 d = b.transform.position - around;
        float r = Reach(a) + Reach(b) + ClearanceTo(a, b) + MaxSweepStep;
        return d.x * d.x + d.z * d.z < r * r;
    }

    private static float ClearanceTo(GroundUnit a, GroundUnit b) =>
        a.State == UnitState.Deploying ? DeploymentFollowGap(b) : Clearance;

    // ------------------------------------------------------------------ rules

    /// <summary>
    /// True when moving <paramref name="a"/> from (from, fromYaw) to (to, toYaw) keeps the clearance to every other hull,
    /// or at least brings none closer; otherwise false with the hull in the way.
    /// </summary>
    public static bool Allowed(GroundUnit a, Vector3 from, float fromYaw, Vector3 to, float toYaw, out GroundUnit blocker) =>
        Allowed(a, from, fromYaw, to, toYaw, Clearance, out blocker);

    private static bool Allowed(GroundUnit a, Vector3 from, float fromYaw, Vector3 to, float toYaw, float clearance, out GroundUnit blocker)
    {
        blocker = null;
        if (!Enabled || !Governed(a)) return true;
        EnsureGrid();
        // Everyone within Relevant range now stood within r when the grid was built (movePad covers the movement since).
        float r = Reach(a) + maxReach + (a.State == UnitState.Deploying ? Mathf.Max(Clearance, maxDeployGap) : Clearance) + MaxSweepStep + movePad;
        float r2 = r * r;
        int minX = GridCoord(to.x - r), maxX = GridCoord(to.x + r);
        int minZ = GridCoord(to.z - r), maxZ = GridCoord(to.z + r);
        Vector2 toForward = Forward(toYaw), toCentre = HullCentre(a, to, toForward);
        Vector2 fromForward = default, fromCentre = default;
        bool haveFrom = false;
        // The first blocker found decides slides and nudges: the cell order and the order within a cell matter.
        for (int x = minX; x <= maxX; x++)
        for (int z = minZ; z <= maxZ; z++)
        {
            if (!grid.TryGetValue(GridKey(x, z), out List<Entry> list)) continue;
            for (int i = 0; i < list.Count; i++)
            {
                Entry e = list[i];
                float dx = e.x - to.x, dz = e.z - to.z;
                if (dx * dx + dz * dz > r2) continue;
                GroundUnit b = e.unit;
                if (!Relevant(a, b, to)) continue;
                Transform bt = b.transform;
                Vector2 bForward = Forward(bt.eulerAngles.y), bCentre = HullCentre(b, bt.position, bForward);
                float after = Gap(toCentre, toForward, a.HullSize, bCentre, bForward, b.HullSize);
                if (after >= Mathf.Max(clearance, ClearanceTo(a, b))) continue;
                if (!haveFrom) { fromForward = Forward(fromYaw); fromCentre = HullCentre(a, from, fromForward); haveFrom = true; }
                float before = Gap(fromCentre, fromForward, a.HullSize, bCentre, bForward, b.HullSize);
                if (after >= before - 1e-5f) continue; // never closer than now: moving apart is always allowed
                blocker = b;
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// The furthest point along the step <paramref name="from"/> -> <paramref name="to"/> (at <paramref name="yaw"/>)
    /// that <paramref name="a"/> may reach, sliding along a hull in the way. <paramref name="blocked"/> is true when the
    /// step could not be completed as asked.
    /// </summary>
    public static Vector3 ResolveStep(GroundUnit a, Vector3 from, Vector3 to, float yaw, out bool blocked)
    {
        blocked = false;
        if (!Enabled || !Governed(a)) return to;
        Vector3 delta = to - from;
        delta.y = 0f;
        float length = delta.magnitude;
        if (length < 1e-6f) return to;
        Vector3 dir = delta / length;
        int steps = Mathf.Max(1, Mathf.CeilToInt(length / MaxSweepStep));
        float stepLength = length / steps;
        Vector3 pos = from;
        for (int s = 0; s < steps; s++)
        {
            Vector3 want = pos + dir * stepLength;
            if (Allowed(a, pos, yaw, want, yaw, out GroundUnit blocker)) { pos = want; continue; }

            blocked = true;
            if (InDeployment(a)) { Blocks++; break; } // deployment: wait on the route (no slide off it)
            Vector3 away = pos - blocker.transform.position;
            away.y = 0f;
            away = away.sqrMagnitude > 1e-8f ? away.normalized : -dir;
            Vector3 step = dir * stepLength;
            float into = Vector3.Dot(step, away);
            Vector3 slide = into < 0f ? step - away * into : step;
            if (slide.magnitude < 0.25f * stepLength) slide = new Vector3(dir.z, 0f, -dir.x) * (0.5f * stepLength); // head-on: keep right
            Vector3 alt = pos + slide;
            if (Allowed(a, pos, yaw, alt, yaw, out _)) { pos = alt; Slides++; continue; }
            Blocks++;
            break;
        }

        pos.y = to.y;
        return pos;
    }

    /// <summary>True when <paramref name="a"/> may turn in place from <paramref name="fromYaw"/> to <paramref name="toYaw"/>.</summary>
    public static bool CanRotate(GroundUnit a, Vector3 position, float fromYaw, float toYaw, out GroundUnit blocker) =>
        Allowed(a, position, fromYaw, position, toYaw, Clearance, out blocker);

    /// <summary>
    /// A rotation is blocked by <paramref name="blocker"/>: returns a position up to <paramref name="distance"/> away from
    /// it (never closer to any other hull), or <paramref name="position"/> when no such step exists.
    /// </summary>
    public static Vector3 NudgeApart(GroundUnit a, Vector3 position, float yaw, GroundUnit blocker, float distance) =>
        NudgeApart(a, position, yaw, blocker, distance, out _);

    /// <summary>As <see cref="NudgeApart(GroundUnit, Vector3, float, GroundUnit, float)"/>; <paramref name="wall"/> is the hull that refused the step (null when it was made or not tried).</summary>
    public static Vector3 NudgeApart(GroundUnit a, Vector3 position, float yaw, GroundUnit blocker, float distance, out GroundUnit wall)
    {
        wall = null;
        // Deployment never nudges off the scripted route: a deploying vehicle waits for the one ahead instead.
        if (!Enabled || !Applies(a) || blocker == null || !(distance > 0f)) return position;
        Vector3 away = position - blocker.transform.position;
        away.y = 0f;
        if (away.sqrMagnitude < 1e-8f) away = a.transform.right;
        Vector3 to = position + away.normalized * Mathf.Min(distance, MaxSweepStep);
        if (!Allowed(a, position, yaw, to, yaw, out wall)) return position;
        Nudges++;
        return to;
    }
}
