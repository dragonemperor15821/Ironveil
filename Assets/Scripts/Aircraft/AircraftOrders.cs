using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Orders and spacing of aircraft in the air. A move order lays the selected aircraft out in a block across the direction of
/// travel, group after group, each group at the pace of its slowest member; attacks use the unit's own attack orders.
/// </summary>
public static class AircraftOrders
{
    private const float SpacingFactor = 1.15f;
    /// <summary>Share of two aircraft's combined radius below which they are pushed apart (smaller than the block spacing).</summary>
    private const float ClearanceFactor = 0.95f;

    private static readonly List<GroundUnit> order = new List<GroundUnit>(16);
    private static readonly List<GroundUnit> flying = new List<GroundUnit>(32);
    private static readonly Dictionary<(int, int), int> firstInCell = new Dictionary<(int, int), int>(64);
    private static readonly List<int> nextInCell = new List<int>(32);

    /// <summary>Distance between two aircraft of a block holding <paramref name="units"/>.</summary>
    public static float Pitch(IReadOnlyList<GroundUnit> units)
    {
        float r = 0f;
        for (int i = 0; i < units.Count; i++) r = Mathf.Max(r, units[i].Definition.footprintRadius);
        return Mathf.Max(0.1f, 2f * r * SpacingFactor);
    }

    public static bool Move(IReadOnlyList<GroundUnit> units, Vector3 destination, Action<GroundUnit, Vector3> issued)
    {
        order.Clear();
        Vector3 centre = Vector3.zero;
        for (int i = 0; i < units.Count; i++)
        {
            if (units[i] == null || !units[i].IsSelectable) continue;
            order.Add(units[i]);
            centre += units[i].transform.position;
        }

        if (order.Count == 0) return false;
        Vector3 forward = destination - centre / order.Count;
        forward.y = 0f;
        forward = forward.sqrMagnitude > 1e-4f ? forward.normalized : order[0].transform.forward;
        Vector3 right = Vector3.Cross(Vector3.up, forward);
        float yaw = Mathf.Atan2(forward.x, forward.z) * Mathf.Rad2Deg;
        order.Sort((a, b) =>
        {
            int ga = AircraftGroups.GroupOf(a)?.Number ?? int.MaxValue, gb = AircraftGroups.GroupOf(b)?.Number ?? int.MaxValue;
            return ga != gb ? ga.CompareTo(gb) : a.Serial.CompareTo(b.Serial);
        });

        float pitch = Pitch(order);
        int columns = Mathf.CeilToInt(Mathf.Sqrt(order.Count)), rows = (order.Count + columns - 1) / columns;
        bool any = false;
        for (int i = 0; i < order.Count; i++)
        {
            int row = i / columns, inRow = Mathf.Min(columns, order.Count - row * columns);
            Vector3 p = destination + right * ((i % columns - (inRow - 1) * 0.5f) * pitch) + forward * (((rows - 1) * 0.5f - row) * pitch);
            if (!order[i].CommandMove(p, GroupSpeed(order[i]), yaw)) continue;
            any = true;
            issued?.Invoke(order[i], p);
        }

        order.Clear();
        return any;
    }

    private static float GroupSpeed(GroundUnit unit)
    {
        AircraftGroups.Group g = AircraftGroups.GroupOf(unit);
        float speed = unit.Mover.Speed;
        if (g != null) foreach (GroundUnit m in g.Members) if (m != null && m.IsAlive) speed = Mathf.Min(speed, m.Mover.Speed);
        return speed;
    }

    /// <summary>
    /// Aircraft whose stations ended up on top of each other (attacks on one target) drift apart. Only neighbours are compared
    /// (a grid, rebuilt every step), so the cost grows with the number of aircraft, not with its square.
    /// </summary>
    public static void Tick(float deltaSeconds)
    {
        flying.Clear();
        IReadOnlyList<GroundUnit> all = UnitRegistry.All;
        for (int i = 0; i < all.Count; i++)
        {
            GroundUnit u = all[i];
            if (u != null && u.State == UnitState.Ready && u.IsAlive && u.Mover.IsAirborne) flying.Add(u);
        }

        if (flying.Count < 2) return;
        float widest = 0.1f;
        for (int i = 0; i < flying.Count; i++) widest = Mathf.Max(widest, flying[i].Definition.footprintRadius);
        float cell = 2f * widest * ClearanceFactor + 0.2f; // two aircraft in contact are always in neighbouring cells
        firstInCell.Clear();
        nextInCell.Clear();
        for (int i = 0; i < flying.Count; i++)
        {
            (int, int) c = CellOf(flying[i].transform.position, cell);
            nextInCell.Add(firstInCell.TryGetValue(c, out int first) ? first : -1);
            firstInCell[c] = i;
        }

        for (int i = 0; i < flying.Count; i++)
        {
            (int x, int z) = CellOf(flying[i].transform.position, cell);
            for (int dx = -1; dx <= 1; dx++)
            for (int dz = -1; dz <= 1; dz++)
            {
                if (!firstInCell.TryGetValue((x + dx, z + dz), out int k)) continue;
                for (; k >= 0; k = nextInCell[k]) if (k > i) PushApart(i, k, deltaSeconds);
            }
        }
    }

    private static (int, int) CellOf(Vector3 p, float cell) => (Mathf.FloorToInt(p.x / cell), Mathf.FloorToInt(p.z / cell));

    private static void PushApart(int i, int k, float deltaSeconds)
    {
        Transform a = flying[i].transform, b = flying[k].transform;
        float clear = (flying[i].Definition.footprintRadius + flying[k].Definition.footprintRadius) * ClearanceFactor;
        Vector3 d = b.position - a.position;
        d.y = 0f;
        float distance = d.magnitude;
        if (distance >= clear) return;
        Vector3 away = distance > 1e-3f ? d / distance : Quaternion.Euler(0f, flying[k].Serial * 137.5f, 0f) * Vector3.forward;
        float step = Mathf.Min((clear - distance) * 0.5f, deltaSeconds);
        a.position -= away * step;
        b.position += away * step;
    }
}
