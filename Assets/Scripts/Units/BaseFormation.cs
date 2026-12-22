using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// The troop formation in front of ONE base (on the base root, added on demand by UnitDeployment): an open-ended
/// grid of assembly slots with reservations. Independent of troop groups and of the production queue.
///
/// Layout (entrance frame of the base: its exit point, entrance direction and right vector, so every base type and
/// orientation is covered): rows ahead of the exit, columns on both sides of a central lane that is never used.
///   - Slots 0..N-1 are the ORIGINAL formation, unchanged in position and order: the primary block (rows x columns
///     per side, row by row, inner columns first, right then left) followed by the overflow block nearest-first
///     (UnitDeploymentSettings; 98 slots with the defaults).
///   - Beyond that the formation grows outward ring by ring WITHOUT A SLOT LIMIT: each ring adds the next row (across
///     the full width) and the next column on both sides, nearest-first. Rings are generated only when every earlier
///     slot is taken or unusable, and each slot is validated once, so deploying one more tank never recomputes the
///     formation.
///   - Spacing comes from the largest unit in the catalog (its collider): columns at least vehicle width + clearance,
///     rows at least vehicle length + a driving corridor (vehicle width + clearance), the lane at least half a vehicle
///     wide + clearance. The settings' spacing is used when it is larger (the original 98 positions are preserved for
///     the Panzerkampfwagen 35(t)).
///
/// A slot is used only when its ground is valid (terrain answers, i.e. inside the map; slope; no water; no rail
/// corridor; clear of base footprints and hangars), no troop stands there (troops driving past do not count) or is reserved there (also by another
/// base's formation), and a route reaches it: exit -> along the lane -> along the corridor between two rows -> into
/// the slot. The corridor behind the row is used unless the slot opposite it is taken, then the one in front (the unit
/// then turns about inside its own slot). Lane and corridor clearance (water, rails, footprints, map edge) is checked
/// incrementally and cached. Static results are cached until GroundNavigation.WorldVersion changes or the base moves;
/// then the unreserved slots are re-validated (a world change, never per deployment).
///
/// Reservations prevent two units from claiming one slot. A slot is released when its unit is destroyed / removed or
/// takes a player order; freed slots are reused lowest-index first. When no safe slot can be found the caller keeps the
/// unit in pending deployment (nothing is spawned) and retries; SlotReleased / GlobalVersion signal freed space.
/// Each attempt validates at most UnitDeploymentSettings.maxSlotChecksPerAttempt new slots (frame budget, not a
/// capacity limit); the formation stops growing only when a whole ring lies outside the map (no ground answers).
/// </summary>
[DisallowMultipleComponent]
[AddComponentMenu("")]
public sealed class BaseFormation : MonoBehaviour
{
    public enum SlotState : byte { Unchecked = 0, Valid = 1, Invalid = 2 }

    public struct Slot
    {
        public int row;
        public int column;
        /// <summary>+1 right of the lane, -1 left.</summary>
        public int side;
        public Vector3 position;
        public SlotState state;
        public bool reserved;
        public GroundUnit occupant;
    }

    /// <summary>Formation spacing actually used (world units).</summary>
    public struct Geometry
    {
        public float columnPitch;
        public float rowPitch;
        public float laneHalfWidth;
        public float firstRowOffset;
        public float vehicleHalfWidth;
        public float vehicleHalfLength;
        public float footprintRadius;
        public float clearance;
    }

    private struct Extent
    {
        public float clearTo;
        public bool blocked;
    }

    private struct ReservedPoint
    {
        public BaseFormation owner;
        public int index;
        public Vector3 position;
    }

    private const float LaneStep = 0.5f;
    private const float ReservedCell = 2f;

    private static readonly Dictionary<long, List<ReservedPoint>> reservedGrid = new Dictionary<long, List<ReservedPoint>>();
    private static readonly List<GroundUnit> nearby = new List<GroundUnit>(16);

    private readonly List<Slot> slots = new List<Slot>(128);
    private readonly Dictionary<long, int> cellIndex = new Dictionary<long, int>(128);
    private readonly SortedSet<int> free = new SortedSet<int>();
    private readonly List<int> unreachable = new List<int>(8);
    private readonly List<int> byDistance = new List<int>(128);
    private readonly List<int> ringEnds = new List<int>(16);
    private readonly Dictionary<long, Extent> corridors = new Dictionary<long, Extent>();
    private Extent lane;

    private BaseController controller;
    private TroopExitRoute route;
    private Geometry geo;
    private bool configured;
    private int seenWorldVersion = int.MinValue;
    private Vector3 seenPosition;
    private Quaternion seenRotation;
    private Vector3 seenScale;

    private int validated;
    private int currentRing;
    private bool ringHasGround;
    private bool exhausted;
    private int rowsGenerated;
    private int colsGenerated;
    private int reservedCount;

    /// <summary>Raised when a slot is released (pending deployments may now fit).</summary>
    public static event Action<BaseFormation> SlotReleased;

    /// <summary>Increments whenever any formation frees space or is re-validated.</summary>
    public static int GlobalVersion { get; private set; }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetForPlaySession()
    {
        SlotReleased = null;
        reservedGrid.Clear();
        GlobalVersion = 0;
        VehicleMetrics.Reset();
    }

    public BaseController Controller => controller;
    public TroopExitRoute Route => route;
    public Geometry Spacing => geo;
    public int SlotCount => slots.Count;
    /// <summary>Number of slots of the original formation (preserved positions).</summary>
    public int OriginalSlotCount => ringEnds.Count > 0 ? ringEnds[0] : 0;
    public int ValidatedCount => validated;
    public int FreeCount => free.Count;
    public int ReservedCount => reservedCount;
    public bool Exhausted => exhausted;
    public int RingCount => ringEnds.Count;
    /// <summary>Slot validations performed (diagnostics: grows with slots, never per deployment).</summary>
    public int ValidationCount { get; private set; }
    public Slot GetSlot(int index) => slots[index];

    /// <summary>The formation of <paramref name="c"/> (created when <paramref name="create"/>).</summary>
    public static BaseFormation For(BaseController c, bool create)
    {
        if (c == null) return null;
        BaseFormation f = c.GetComponent<BaseFormation>();
        if (f == null && create) f = c.gameObject.AddComponent<BaseFormation>();
        if (f != null) f.controller = c;
        return f;
    }

    private void OnDestroy()
    {
        for (int i = 0; i < slots.Count; i++) if (slots[i].reserved) GridRemove(i, slots[i].position);
    }

    // ------------------------------------------------------------------ reservation API

    /// <summary>
    /// Group assembly (2026-12-03): reserves the free safe slot NEAREST to <paramref name="near"/> (the troop's group-mates
    /// standing in this formation), so a group assembles side by side instead of wherever the lowest free index happens
    /// to be. The original block is validated first (once per base, within the per-attempt budget) so the nearest
    /// choice is made among real slots; falls back to the lowest-index rule when no free slot is reachable.
    /// </summary>
    public bool TryReserve(UnitDefinition unit, List<Vector3> path, out int index, Vector3? near)
    {
        if (!near.HasValue) return TryReserve(unit, path, out index);
        index = -1;
        path?.Clear();
        if (!EnsureCurrent()) return false;
        UnitDeploymentSettings s = UnitDeploymentSettings.Current;
        float radius = Mathf.Max(geo.footprintRadius, unit != null ? unit.footprintRadius : 0f);
        var route = path ?? new List<Vector3>(3);
        UnitRegistry.InvalidateGrid();

        int budget = Mathf.Max(1, s.maxSlotChecksPerAttempt);
        int original = OriginalSlotCount;
        while (validated < original && validated < slots.Count && budget > 0)
        {
            int i = validated++;
            if (slots[i].reserved) ringHasGround = true;
            else
            {
                budget--;
                if (Validate(i, s) && slots[i].state == SlotState.Valid) free.Add(i);
            }

            CloseFinishedRings();
        }

        Vector3 target = near.Value;
        byDistance.Clear();
        foreach (int i in free) byDistance.Add(i);
        byDistance.Sort((a, b) =>
        {
            float da = (slots[a].position - target).sqrMagnitude, db = (slots[b].position - target).sqrMagnitude;
            return da != db ? da.CompareTo(db) : a.CompareTo(b);
        });

        int found = -1;
        unreachable.Clear();
        foreach (int i in byDistance)
        {
            if (IsOccupied(i, radius)) continue;
            if (TryRoute(i, route)) { found = i; break; }
            unreachable.Add(i);
        }

        byDistance.Clear();
        foreach (int i in unreachable) MarkInvalid(i);
        if (found < 0) return TryReserve(unit, path, out index);
        Reserve(found, null);
        index = found;
        return true;
    }

    /// <summary>
    /// Finds and reserves the lowest-index safe slot and the route to it (lane point, corridor point, slot; the caller
    /// prepends the unit's exit point). False when none can be found right now (pending deployment).
    /// </summary>
    public bool TryReserve(UnitDefinition unit, List<Vector3> path, out int index)
    {
        index = -1;
        path?.Clear();
        if (!EnsureCurrent()) return false;
        UnitDeploymentSettings s = UnitDeploymentSettings.Current;
        float radius = Mathf.Max(geo.footprintRadius, unit != null ? unit.footprintRadius : 0f);
        var route = path ?? new List<Vector3>(3);
        UnitRegistry.InvalidateGrid();

        int found = -1;
        unreachable.Clear();
        foreach (int i in free)
        {
            if (IsOccupied(i, radius)) continue;
            if (TryRoute(i, route)) { found = i; break; }
            unreachable.Add(i);
        }

        foreach (int i in unreachable) MarkInvalid(i);

        int budget = Mathf.Max(1, s.maxSlotChecksPerAttempt);
        while (found < 0 && budget > 0)
        {
            if (validated >= slots.Count)
            {
                if (exhausted || !GenerateRing()) break;
                continue;
            }

            int i = validated++;
            if (slots[i].reserved) ringHasGround = true;
            else
            {
                budget--;
                if (Validate(i, s))
                {
                    if (!IsOccupied(i, radius) && TryRoute(i, route)) found = i;
                    else if (slots[i].state == SlotState.Valid) free.Add(i);
                }
            }

            CloseFinishedRings();
        }

        if (found < 0) { route.Clear(); return false; }
        Reserve(found, null);
        index = found;
        return true;
    }

    /// <summary>Records the unit that took a reserved slot.</summary>
    public void Assign(int index, GroundUnit unit)
    {
        if (index < 0 || index >= slots.Count || !slots[index].reserved) return;
        Slot sl = slots[index];
        sl.occupant = unit;
        slots[index] = sl;
    }

    /// <summary>Frees a slot (its unit left, died or never spawned). With a unit given, only that unit's slot is freed.</summary>
    public bool Release(int index, GroundUnit unit = null)
    {
        if (index < 0 || index >= slots.Count) return false;
        Slot sl = slots[index];
        if (!sl.reserved) return false;
        if (unit != null && sl.occupant != null && sl.occupant != unit) return false;
        sl.reserved = false;
        sl.occupant = null;
        slots[index] = sl;
        reservedCount--;
        GridRemove(index, sl.position);
        if (sl.state == SlotState.Valid) free.Add(index);
        GlobalVersion++;
        SlotReleased?.Invoke(this);
        return true;
    }

    // ------------------------------------------------------------------ geometry

    private bool EnsureCurrent()
    {
        if (controller == null) controller = GetComponent<BaseController>();
        if (controller == null) return false;
        Transform t = controller.transform;
        int world = GroundNavigation.WorldVersion;
        if (configured && world == seenWorldVersion && t.position == seenPosition && t.rotation == seenRotation && t.lossyScale == seenScale)
            return true;

        UnitDeploymentSettings s = UnitDeploymentSettings.Current;
        VehicleMetrics m = VehicleMetrics.Largest();
        if (!UnitDeployment.TryGetExitRoute(controller, m.halfLength, s, out TroopExitRoute r)) return false;
        route = r;
        geo = ComputeGeometry(s, m);
        seenWorldVersion = world;
        seenPosition = t.position;
        seenRotation = t.rotation;
        seenScale = t.lossyScale;

        if (!configured)
        {
            configured = true;
            GenerateOriginal(s);
        }
        else
        {
            Revalidate();
        }

        return true;
    }

    public static Geometry ComputeGeometry(UnitDeploymentSettings s, VehicleMetrics m)
    {
        float c = Mathf.Max(0f, s.vehicleClearance);
        return new Geometry
        {
            columnPitch = Mathf.Max(s.columnSpacing, 2f * m.halfWidth + 2f * c),
            rowPitch = Mathf.Max(s.rowSpacing, 2f * m.halfLength + 2f * m.halfWidth + 2f * c),
            laneHalfWidth = Mathf.Max(s.laneHalfWidth, m.halfWidth + c),
            firstRowOffset = s.firstRowOffset,
            vehicleHalfWidth = m.halfWidth,
            vehicleHalfLength = m.halfLength,
            footprintRadius = m.footprintRadius,
            clearance = c,
        };
    }

    public static float Lateral(Geometry g, int column) => g.laneHalfWidth + g.columnPitch * (column + 0.5f);
    public static float Ahead(Geometry g, int row) => g.firstRowOffset + row * g.rowPitch;
    /// <summary>Depth of the corridor in front of row <paramref name="k"/> (between rows k-1 and k).</summary>
    public static float CorridorDepth(Geometry g, int k) => Mathf.Max(0f, g.firstRowOffset + (k - 0.5f) * g.rowPitch);

    public static Vector3 CellPosition(TroopExitRoute r, Geometry g, int row, int column, int side) =>
        r.exit + r.forward * Ahead(g, row) + r.right * (side * Lateral(g, column));

    /// <summary>
    /// The original formation cells in their original order: the primary block row by row (inner columns first, right
    /// then left), then the rest of the overflow rectangle sorted nearest-first from the exit point.
    /// </summary>
    public static void BuildOriginalCells(TroopExitRoute r, Geometry g, UnitDeploymentSettings s, List<Vector3Int> cells)
    {
        cells.Clear();
        for (int row = 0; row < s.rows; row++)
            for (int k = 0; k < s.columnsPerSide; k++)
                for (int side = 1; side >= -1; side -= 2)
                    cells.Add(new Vector3Int(row, k, side));

        int start = cells.Count;
        int rows = Mathf.Max(s.rows, s.overflowRows), cols = Mathf.Max(s.columnsPerSide, s.overflowColumnsPerSide);
        for (int row = 0; row < rows; row++)
            for (int k = 0; k < cols; k++)
            {
                if (row < s.rows && k < s.columnsPerSide) continue;
                for (int side = 1; side >= -1; side -= 2) cells.Add(new Vector3Int(row, k, side));
            }

        // Same comparison as the original formation (squared distance of the slot position to the exit point).
        cells.Sort(start, cells.Count - start, new CellDistance(r, g, false));
    }

    private sealed class CellDistance : IComparer<Vector3Int>
    {
        private readonly TroopExitRoute r;
        private readonly Geometry g;
        private readonly bool stable;

        public CellDistance(TroopExitRoute r, Geometry g, bool stable) { this.r = r; this.g = g; this.stable = stable; }

        public int Compare(Vector3Int a, Vector3Int b)
        {
            int d = (CellPosition(r, g, a.x, a.y, a.z) - r.exit).sqrMagnitude.CompareTo((CellPosition(r, g, b.x, b.y, b.z) - r.exit).sqrMagnitude);
            if (d != 0 || !stable) return d;
            if (a.x != b.x) return a.x.CompareTo(b.x);
            if (a.y != b.y) return a.y.CompareTo(b.y);
            return b.z.CompareTo(a.z); // right first
        }
    }

    private static readonly List<Vector3Int> cellBuffer = new List<Vector3Int>(128);

    private void GenerateOriginal(UnitDeploymentSettings s)
    {
        slots.Clear();
        cellIndex.Clear();
        free.Clear();
        ringEnds.Clear();
        BuildOriginalCells(route, geo, s, cellBuffer);
        foreach (Vector3Int c in cellBuffer) AddSlot(c);
        ringEnds.Add(slots.Count);
        rowsGenerated = Mathf.Max(s.rows, s.overflowRows);
        colsGenerated = Mathf.Max(s.columnsPerSide, s.overflowColumnsPerSide);
        ResetValidation();
    }

    /// <summary>Adds the next ring: row R across columns 0..C and column C on rows 0..R-1, both sides, nearest-first.</summary>
    private bool GenerateRing()
    {
        int r = rowsGenerated, c = colsGenerated;
        cellBuffer.Clear();
        for (int k = 0; k <= c; k++)
            for (int side = 1; side >= -1; side -= 2) cellBuffer.Add(new Vector3Int(r, k, side));
        for (int row = 0; row < r; row++)
            for (int side = 1; side >= -1; side -= 2) cellBuffer.Add(new Vector3Int(row, c, side));
        cellBuffer.Sort(new CellDistance(route, geo, true));
        foreach (Vector3Int cell in cellBuffer) AddSlot(cell);
        rowsGenerated = r + 1;
        colsGenerated = c + 1;
        ringEnds.Add(slots.Count);
        return cellBuffer.Count > 0;
    }

    private void AddSlot(Vector3Int c)
    {
        cellIndex[CellKey(c.x, c.y, c.z)] = slots.Count;
        slots.Add(new Slot { row = c.x, column = c.y, side = c.z, position = CellPosition(route, geo, c.x, c.y, c.z), state = SlotState.Unchecked });
    }

    private static long CellKey(int row, int column, int side) => ((long)row << 33) ^ ((long)column << 1) ^ (side > 0 ? 1L : 0L);

    private void ResetValidation()
    {
        validated = 0;
        currentRing = 0;
        ringHasGround = false;
        exhausted = false;
        lane = default;
        corridors.Clear();
    }

    /// <summary>World or base changed: unreserved slots move to the new geometry and are validated again lazily.</summary>
    private void Revalidate()
    {
        free.Clear();
        for (int i = 0; i < slots.Count; i++)
        {
            Slot sl = slots[i];
            if (sl.reserved) continue; // its unit stands (or is heading) there
            sl.position = CellPosition(route, geo, sl.row, sl.column, sl.side);
            sl.state = SlotState.Unchecked;
            slots[i] = sl;
        }

        ResetValidation();
        GlobalVersion++;
    }

    private void CloseFinishedRings()
    {
        while (currentRing < ringEnds.Count && validated >= ringEnds[currentRing])
        {
            // A whole expansion ring without any ground lies outside the map: the formation cannot grow further.
            if (currentRing > 0 && !ringHasGround) exhausted = true;
            currentRing++;
            ringHasGround = false;
        }
    }

    // ------------------------------------------------------------------ validation

    private bool Validate(int i, UnitDeploymentSettings s)
    {
        ValidationCount++;
        Slot sl = slots[i];
        Vector3 p = sl.position;
        bool ground = GroundNavigation.TrySampleGround(p, out float h, out Vector3 n);
        bool valid = false;
        if (ground)
        {
            ringHasGround = true;
            p.y = h;
            sl.position = p;
            float r = geo.footprintRadius;
            valid = Vector3.Angle(n, Vector3.up) <= s.maxSlopeDegrees
                    && !GroundNavigation.IsWater(p, r + s.waterMargin)
                    && !GroundNavigation.IsRail(p, r + s.railMargin)
                    && !GroundNavigation.HitsObstacle(p, r, s.obstacleMargin);
        }

        sl.state = valid ? SlotState.Valid : SlotState.Invalid;
        slots[i] = sl;
        return valid;
    }

    private void MarkInvalid(int i)
    {
        Slot sl = slots[i];
        sl.state = SlotState.Invalid;
        slots[i] = sl;
        free.Remove(i);
    }

    private bool IsOccupied(int i, float radius)
    {
        Vector3 p = slots[i].position;
        nearby.Clear();
        UnitRegistry.QueryRadius(p, radius * 2f, nearby);
        bool hit = false;
        // A troop standing there blocks the slot; one driving past (deploying to its own reserved slot, or under orders) does not.
        for (int k = 0; k < nearby.Count && !hit; k++) hit = nearby[k].Mover == null || (!nearby[k].Mover.IsMoving && !nearby[k].Mover.IsAirborne);
        nearby.Clear();
        if (hit) return true;
        return GridHits(p, radius * 2f);
    }

    private bool IsReservedCell(int row, int column, int side) =>
        row >= 0 && cellIndex.TryGetValue(CellKey(row, column, side), out int i) && slots[i].reserved;

    /// <summary>The route to slot <paramref name="i"/>: lane point, corridor point, slot. False when no corridor reaches it.</summary>
    private bool TryRoute(int i, List<Vector3> path)
    {
        Slot sl = slots[i];
        bool backOpen = sl.row == 0 || !IsReservedCell(sl.row - 1, sl.column, sl.side);
        bool frontOpen = !IsReservedCell(sl.row + 1, sl.column, sl.side);
        int first = backOpen || !frontOpen ? sl.row : sl.row + 1;
        int second = first == sl.row ? sl.row + 1 : sl.row;
        return TryCorridorRoute(sl, first, path) || TryCorridorRoute(sl, second, path);
    }

    private bool TryCorridorRoute(Slot sl, int k, List<Vector3> path)
    {
        path.Clear();
        UnitDeploymentSettings s = UnitDeploymentSettings.Current;
        float depth = CorridorDepth(geo, k);
        float lateral = Lateral(geo, sl.column);
        if (!LaneClear(depth, s) || !CorridorClear(k, sl.side, lateral, s)) return false;
        Vector3 lanePoint = route.exit + route.forward * depth;
        Vector3 corridorPoint = lanePoint + route.right * (sl.side * lateral);
        if (!GroundNavigation.IsSegmentClear(corridorPoint, sl.position, PathRadius, s, controller)) return false;
        path.Add(Grounded(lanePoint));
        path.Add(Grounded(corridorPoint));
        path.Add(sl.position);
        return true;
    }

    private float PathRadius => geo.vehicleHalfWidth + geo.clearance;

    private static Vector3 Grounded(Vector3 p)
    {
        if (GroundNavigation.TrySampleGround(p, out float h, out _)) p.y = h;
        return p;
    }

    private bool LaneClear(float depth, UnitDeploymentSettings s)
    {
        while (lane.clearTo < depth - 1e-4f)
        {
            if (lane.blocked) return false;
            float next = lane.clearTo + LaneStep;
            Vector3 a = route.exit + route.forward * lane.clearTo, b = route.exit + route.forward * next;
            if (!GroundNavigation.TrySampleGround(b, out _, out _) || !GroundNavigation.IsSegmentClear(a, b, PathRadius, s, controller))
            {
                lane.blocked = true;
                return false;
            }

            lane.clearTo = next;
        }

        return true;
    }

    private bool CorridorClear(int k, int side, float lateral, UnitDeploymentSettings s)
    {
        long key = ((long)k << 1) | (side > 0 ? 1L : 0L);
        corridors.TryGetValue(key, out Extent e);
        bool ok = true;
        Vector3 origin = route.exit + route.forward * CorridorDepth(geo, k);
        while (e.clearTo < lateral - 1e-4f)
        {
            if (e.blocked) { ok = false; break; }
            float next = e.clearTo + LaneStep;
            Vector3 a = origin + route.right * (side * e.clearTo), b = origin + route.right * (side * next);
            if (!GroundNavigation.TrySampleGround(b, out _, out _) || !GroundNavigation.IsSegmentClear(a, b, PathRadius, s, controller))
            {
                e.blocked = true;
                ok = false;
                break;
            }

            e.clearTo = next;
        }

        corridors[key] = e;
        return ok;
    }

    // ------------------------------------------------------------------ reservations

    private void Reserve(int i, GroundUnit unit)
    {
        Slot sl = slots[i];
        sl.reserved = true;
        sl.occupant = unit;
        slots[i] = sl;
        free.Remove(i);
        reservedCount++;
        GridAdd(i, sl.position);
    }

    private static long GridKey(float x, float z) =>
        ((long)Mathf.FloorToInt(x / ReservedCell) << 32) ^ (uint)Mathf.FloorToInt(z / ReservedCell);

    private void GridAdd(int i, Vector3 p)
    {
        long key = GridKey(p.x, p.z);
        if (!reservedGrid.TryGetValue(key, out List<ReservedPoint> list)) reservedGrid.Add(key, list = new List<ReservedPoint>(4));
        list.Add(new ReservedPoint { owner = this, index = i, position = p });
    }

    private void GridRemove(int i, Vector3 p)
    {
        if (!reservedGrid.TryGetValue(GridKey(p.x, p.z), out List<ReservedPoint> list)) return;
        for (int k = list.Count - 1; k >= 0; k--)
            if (list[k].owner == this && list[k].index == i) { list.RemoveAt(k); break; }
    }

    /// <summary>True when a slot reserved by ANOTHER formation lies within <paramref name="distance"/> of <paramref name="p"/>.</summary>
    private bool GridHits(Vector3 p, float distance)
    {
        int x0 = Mathf.FloorToInt((p.x - distance) / ReservedCell), x1 = Mathf.FloorToInt((p.x + distance) / ReservedCell);
        int z0 = Mathf.FloorToInt((p.z - distance) / ReservedCell), z1 = Mathf.FloorToInt((p.z + distance) / ReservedCell);
        float d2 = distance * distance;
        for (int x = x0; x <= x1; x++)
        for (int z = z0; z <= z1; z++)
        {
            if (!reservedGrid.TryGetValue(((long)x << 32) ^ (uint)z, out List<ReservedPoint> list)) continue;
            for (int k = 0; k < list.Count; k++)
            {
                ReservedPoint rp = list[k];
                if (rp.owner == this || rp.owner == null) continue;
                float dx = rp.position.x - p.x, dz = rp.position.z - p.z;
                if (dx * dx + dz * dz < d2) return true;
            }
        }

        return false;
    }
}

/// <summary>Size of the largest deployable vehicle (from the catalog's prefabs), cached for the session.</summary>
public struct VehicleMetrics
{
    public float halfWidth;
    public float halfLength;
    public float footprintRadius;

    private static bool cached;
    private static VehicleMetrics largest;

    public static void Reset() => cached = false;

    public static VehicleMetrics Of(UnitDefinition def)
    {
        var m = new VehicleMetrics { halfWidth = 0.15f, halfLength = 0.3f, footprintRadius = 0.34f };
        if (def == null) return m;
        m.halfLength = def.halfLength;
        m.footprintRadius = def.footprintRadius;
        m.halfWidth = Mathf.Min(def.halfLength, def.footprintRadius);
        BoxCollider box = def.prefab != null ? def.prefab.GetComponent<BoxCollider>() : null;
        if (box != null)
        {
            Vector3 scale = def.prefab.transform.localScale;
            m.halfWidth = Mathf.Abs(box.size.x * scale.x) * 0.5f;
            m.halfLength = Mathf.Max(def.halfLength, Mathf.Abs(box.size.z * scale.z) * 0.5f);
        }

        return m;
    }

    public static VehicleMetrics Largest()
    {
        if (cached) return largest;
        largest = new VehicleMetrics { halfWidth = 0f, halfLength = 0f, footprintRadius = 0f };
        UnitCatalog catalog = UnitCatalog.Load();
        bool any = false;
        if (catalog != null && catalog.units != null)
        {
            foreach (UnitDefinition d in catalog.units)
            {
                if (d == null) continue;
                VehicleMetrics m = Of(d);
                largest.halfWidth = Mathf.Max(largest.halfWidth, m.halfWidth);
                largest.halfLength = Mathf.Max(largest.halfLength, m.halfLength);
                largest.footprintRadius = Mathf.Max(largest.footprintRadius, m.footprintRadius);
                any = true;
            }
        }

        if (!any) largest = Of(null);
        cached = true;
        return largest;
    }
}
