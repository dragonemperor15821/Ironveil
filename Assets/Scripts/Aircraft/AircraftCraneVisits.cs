using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Repair at home for waiting aircraft (2026-12-21, approved with conditions).
///
/// An aircraft's staging place lies in front of its base, about 6 units from the nearest Repair Crane healing zone (measured
/// on every Air base type), so an aircraft waiting there is never inside a zone. The approved conditions keep the actual
/// healing zones (RepairCraneZones) as the only place where healing happens. So a DAMAGED aircraft that is WAITING AT ITS OWN
/// STAGING PLACE (circling there, no order, no target, not driving, its home base still its own) and whose home base's cranes
/// may repair it (RepairCraneService rules: player-owned standing base, crane level, category, relation) moves its circle over
/// a point inside one of that base's crane zones. The existing RepairCraneService then repairs it like any unit in the zone:
/// one session per unit, the crane's configured rate, nothing free or extra. When it is fully repaired (or the base can no
/// longer repair it) it flies back to its staging place (or the nearest free one, if another aircraft took it).
///
/// Nothing else changes: aircraft that were ordered elsewhere, are attacking, or are away from home are never sent and never
/// healed (they heal only where any unit would: inside a zone). A new order from the player during the visit ends the visit
/// (the aircraft is not sent back). The flight to the crane and back is an ordinary journey and uses Fuel at the aircraft's
/// own rate; without Fuel it waits like any other journey. Runtime only.
/// Driven from RepairCraneService's automatic entry scan (every 0.25 s).
/// </summary>
public static class AircraftCraneVisits
{
    /// <summary>An aircraft counts as at its staging place within this distance (world units, ground plane).</summary>
    public const float AtStagingDistance = 0.35f;
    /// <summary>The visit is still the aircraft's own order while it heads for its visit destination (within this distance), or
    /// circles inside a crane zone of its home base (aircraft sent to one point are spread apart on arrival).</summary>
    public const float SameOrderDistance = 0.25f;

    private sealed class Visit
    {
        public GroundUnit unit;
        public BaseController home;
        public Vector3 point;
        /// <summary>The mover's destination right after the order (the mover may adjust the point).</summary>
        public Vector3 destination;
        public Vector3 staging;
    }

    private static readonly Dictionary<GroundUnit, Visit> Visits = new Dictionary<GroundUnit, Visit>();
    private static readonly List<GroundUnit> Done = new List<GroundUnit>();
    private static readonly Dictionary<BaseController, List<Vector3>> PointsOf = new Dictionary<BaseController, List<Vector3>>();
    private static int pointsVersion = int.MinValue;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetForPlaySession() => Clear();

    public static void Clear()
    {
        Visits.Clear();
        PointsOf.Clear();
        pointsVersion = int.MinValue;
    }

    /// <summary>Aircraft on their way to, or circling over, a crane of their home base.</summary>
    public static int ActiveCount => Visits.Count;

    public static bool IsVisiting(GroundUnit unit) => unit != null && Visits.ContainsKey(unit);

    /// <summary>The point over the crane zone the aircraft was sent to (false when it is not visiting).</summary>
    public static bool TryGetPoint(GroundUnit unit, out Vector3 point)
    {
        point = default;
        if (unit == null || !Visits.TryGetValue(unit, out Visit v)) return false;
        point = v.point;
        return true;
    }

    /// <summary>One pass: ends finished visits, then sends newly damaged waiting aircraft. Returns the aircraft sent now.</summary>
    public static int Scan()
    {
        if (pointsVersion != BuildingSlot.OccupancyVersion) { PointsOf.Clear(); pointsVersion = BuildingSlot.OccupancyVersion; }
        UpdateVisits();
        int sent = 0;
        IReadOnlyList<GroundUnit> all = UnitRegistry.All;
        for (int i = 0; i < all.Count; i++)
        {
            GroundUnit u = all[i];
            if (u == null || u.Flight == null || Visits.ContainsKey(u)) continue;
            if (!IsWaitingDamagedAtHome(u)) continue;
            BaseController home = u.HomeBase;
            if (!CanRepair(home, u)) continue;
            if (RepairCraneService.IsInRange(home, u.Health.Position)) continue; // already in a zone: the service heals it there
            if (!TryPickPoint(home, u.transform.position, out Vector3 point)) continue;
            if (!u.Mover.MoveTo(point)) continue;
            Visits[u] = new Visit { unit = u, home = home, point = point, destination = u.Mover.Destination, staging = u.Flight.StagingPlace };
            sent++;
        }

        return sent;
    }

    /// <summary>Damaged, alive, ready, circling idle (no order, no target, not driving, not waiting for Fuel) at its own staging place.</summary>
    public static bool IsWaitingDamagedAtHome(GroundUnit u)
    {
        if (u == null || u.Flight == null || !u.IsAlive || u.State != UnitState.Ready || u.Health == null) return false;
        if (u.Health.HealthFraction >= 1f || RepairCraneService.IsRepairing(u.Health)) return false;
        AircraftFlight f = u.Flight;
        if (!f.HasStagingPlace || f.WaitingForFuel || f.Mode != AircraftFlightMode.Circling) return false;
        if (u.Mover.IsDriving || u.Weapon.ForcedTarget != null) return false;
        if (u.HomeBase == null || u.HomeBaseLost) return false;
        return Flat(u.transform.position, f.StagingPlace) <= AtStagingDistance;
    }

    /// <summary>The base's cranes may repair this unit (everything RepairCraneService checks except the position).</summary>
    public static bool CanRepair(BaseController home, GroundUnit u)
    {
        if (home == null || u == null || u.Health == null || !RepairCraneService.IsBaseAvailable(home)) return false;
        int level = RepairCraneService.CraneLevel(home);
        if (level <= BuildingUpgradeRules.NotBuiltLevel) return false;
        return RepairCraneRules.Evaluate(level, RepairCraneService.ServiceOf(home), u.Health.Category,
            RepairCraneService.ResolveRelation(home.OwnerId, u.OwnerId)) == RepairEligibility.Eligible;
    }

    private static void UpdateVisits()
    {
        if (Visits.Count == 0) return;
        Done.Clear();
        foreach (KeyValuePair<GroundUnit, Visit> kv in Visits)
        {
            GroundUnit u = kv.Key;
            Visit v = kv.Value;
            if (u == null || !u.IsAlive || u.Flight == null) { Done.Add(u); continue; }
            bool ours = u.Mover.IsDriving
                ? Flat(u.Mover.Destination, v.destination) <= SameOrderDistance || Flat(u.Mover.Destination, v.point) <= SameOrderDistance
                : RepairCraneService.IsInRange(v.home, u.Health.Position) || Flat(u.transform.position, v.point) <= SameOrderDistance;
            if (!ours) { Done.Add(u); continue; } // the player (or a group order) took over
            bool repaired = u.Health.HealthFraction >= 1f;
            if (!repaired && CanRepair(v.home, u)) continue; // keep circling over the crane: the service repairs it there
            GoBack(u, v); // repaired, or its base can no longer repair it
            Done.Add(u);
        }

        foreach (GroundUnit u in Done) Visits.Remove(u);
        Done.Clear();
    }

    private static void GoBack(GroundUnit u, Visit v)
    {
        Vector3 back = v.staging;
        if (!BaseAircraftProduction.IsFree(back, BaseAircraftProduction.StagingClearance) && v.home != null)
            back = BaseAircraftProduction.StagingPosition(v.home, u.Definition, out _); // its place was taken meanwhile
        if (u.Mover.MoveTo(back)) u.Flight.SetStagingPlace(back);
    }

    /// <summary>A point inside one of the base's crane zones: the one with the fewest visiting aircraft, then the nearest.</summary>
    private static bool TryPickPoint(BaseController home, Vector3 from, out Vector3 point)
    {
        point = default;
        List<Vector3> points = Points(home);
        int best = -1, bestUsers = int.MaxValue;
        float bestDistance = float.MaxValue;
        for (int i = 0; i < points.Count; i++)
        {
            int users = 0;
            foreach (Visit v in Visits.Values) if (v.home == home && Flat(v.point, points[i]) < 0.01f) users++;
            float d = Flat(points[i], from);
            if (users < bestUsers || (users == bestUsers && d < bestDistance)) { best = i; bestUsers = users; bestDistance = d; }
        }

        if (best < 0) return false;
        point = points[best];
        return true;
    }

    /// <summary>Visit points of a base: the middle and the quarter points of each crane zone that lie inside it (cached).</summary>
    internal static List<Vector3> Points(BaseController home)
    {
        if (PointsOf.TryGetValue(home, out List<Vector3> list)) return list;
        list = new List<Vector3>(8);
        foreach (RepairCraneZones.Zone z in RepairCraneZones.ZonesOf(home))
        {
            for (int k = -1; k <= 1; k++)
            {
                Vector3 p = z.centre + z.lengthAxis * (k * z.length * 0.25f);
                if (z.curved && k != 0)
                {
                    // Along the band: rotate the middle point about the wall centre by a quarter of the sweep.
                    Vector3 r = z.centre - z.arcCentre;
                    p = z.arcCentre + Quaternion.Euler(0f, k * z.sweep * 0.25f * Mathf.Rad2Deg, 0f) * r;
                }

                if (RepairCraneService.IsInRange(home, p)) list.Add(p);
            }
        }

        PointsOf[home] = list;
        return list;
    }

    private static float Flat(Vector3 a, Vector3 b)
    {
        float x = a.x - b.x, z = a.z - b.z;
        return Mathf.Sqrt(x * x + z * z);
    }
}
