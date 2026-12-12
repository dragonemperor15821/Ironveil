using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Every live ground unit of the session, plus a coarse XZ spatial grid for radius queries (target acquisition,
/// formation occupancy). The grid is rebuilt at most once per frame, lazily, on the first query of that frame, so the
/// cost is O(units) per frame however many units scan; a scan then visits only the cells it overlaps.
/// No per-unit allocations: units are stored in plain lists reused from frame to frame.
/// </summary>
public static class UnitRegistry
{
    /// <summary>Grid cell size in world units (about one weapon range).</summary>
    public const float CellSize = 8f;

    private static readonly List<GroundUnit> units = new List<GroundUnit>(64);
    private static readonly Dictionary<long, List<GroundUnit>> cells = new Dictionary<long, List<GroundUnit>>(64);
    private static readonly Stack<List<GroundUnit>> freeLists = new Stack<List<GroundUnit>>();
    private static int gridFrame = -1;
    private static int gridVersion = -1;
    private static int version;

    public static event Action<GroundUnit> Registered;
    public static event Action<GroundUnit> Unregistered;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetForPlaySession() => Clear();

    public static IReadOnlyList<GroundUnit> All => units;
    public static int Count => units.Count;
    /// <summary>Changes whenever a unit is registered or unregistered.</summary>
    public static int Version => version;

    internal static void Register(GroundUnit unit)
    {
        if (unit == null || units.Contains(unit)) return;
        units.Add(unit);
        version++;
        Registered?.Invoke(unit);
        UnitSystemDriver.EnsureRunning();
    }

    internal static void Unregister(GroundUnit unit)
    {
        int i = units.IndexOf(unit);
        if (i < 0) return;
        units[i] = units[units.Count - 1];
        units.RemoveAt(units.Count - 1);
        version++;
        Unregistered?.Invoke(unit);
    }

    /// <summary>Removes destroyed units (Unity null) without callbacks.</summary>
    public static int PruneDestroyed()
    {
        int removed = 0;
        for (int i = units.Count - 1; i >= 0; i--)
        {
            if (units[i] != null) continue;
            units[i] = units[units.Count - 1];
            units.RemoveAt(units.Count - 1);
            removed++;
        }

        if (removed > 0) version++;
        return removed;
    }

    public static void Clear()
    {
        units.Clear();
        ClearGrid();
        gridFrame = -1;
        version++;
    }

    /// <summary>Forces the next query to rebuild the grid (positions changed within one frame, e.g. in tests).</summary>
    public static void InvalidateGrid() => gridFrame = -1;

    /// <summary>Live units within <paramref name="radius"/> (XZ) of <paramref name="centre"/>, appended to <paramref name="results"/>.</summary>
    public static void QueryRadius(Vector3 centre, float radius, List<GroundUnit> results)
    {
        EnsureGrid();
        float r2 = radius * radius;
        int minX = Cell(centre.x - radius), maxX = Cell(centre.x + radius);
        int minZ = Cell(centre.z - radius), maxZ = Cell(centre.z + radius);
        for (int x = minX; x <= maxX; x++)
        for (int z = minZ; z <= maxZ; z++)
        {
            if (!cells.TryGetValue(Key(x, z), out List<GroundUnit> list)) continue;
            for (int i = 0; i < list.Count; i++)
            {
                GroundUnit u = list[i];
                if (u == null || !u.IsAlive) continue;
                Vector3 p = u.transform.position;
                float dx = p.x - centre.x, dz = p.z - centre.z;
                if (dx * dx + dz * dz <= r2) results.Add(u);
            }
        }
    }

    private static void EnsureGrid()
    {
        int frame = Time.frameCount;
        if (frame == gridFrame && version == gridVersion) return;
        gridFrame = frame;
        gridVersion = version;
        ClearGrid();
        for (int i = 0; i < units.Count; i++)
        {
            GroundUnit u = units[i];
            if (u == null || !u.IsAlive) continue;
            Vector3 p = u.transform.position;
            long key = Key(Cell(p.x), Cell(p.z));
            if (!cells.TryGetValue(key, out List<GroundUnit> list))
            {
                list = freeLists.Count > 0 ? freeLists.Pop() : new List<GroundUnit>(8);
                cells.Add(key, list);
            }

            list.Add(u);
        }
    }

    private static void ClearGrid()
    {
        foreach (List<GroundUnit> list in cells.Values)
        {
            list.Clear();
            freeLists.Push(list);
        }

        cells.Clear();
    }

    private static int Cell(float v) => Mathf.FloorToInt(v / CellSize);
    private static long Key(int x, int z) => ((long)x << 32) ^ (uint)z;
}
