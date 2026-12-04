using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Move-order formations for troop GROUPS (2026-12-03). This extends the selection controller's original move grid
/// (same spacing rule: the larger of 0.8 and 2.4 x the largest footprint radius) instead of adding a second movement
/// system: orders still go through GroundUnit.CommandMove -> GroundMover.MoveTo (route planning around bases, river
/// banks, terrain following).
///
///   - Each troop group in the order gets ONE formation block: rows of <see cref="ColumnsFor"/> columns (5 = 3 + 2,
///     27 = 7 rows of up to 7 ... ), facing the direction of travel (from the selection's centre to the destination).
///     Troops without a group form one block of their own. Slots are assigned by where the troops stand NOW relative
///     to the direction of travel (the foremost troops take the front row, each row left to right), so nobody crosses
///     the block to reach a slot when the group turns (2026-12-03, group movement).
///   - The plan also returns each troop's SLOT OFFSET in its block (lateral, depth) and the block centre: GroupMovement
///     keeps those offsets around the group's moving leader while it marches (one shared route per group), and the
///     resolved positions below are where the formation finally stands.
///   - Blocks stand side by side across the direction of travel, centred on the clicked point, one pitch apart, so no
///     two troops ever get the same destination.
///   - A slot whose ground cannot hold a unit (water, rail corridor, base footprint, steep slope, outside the map) is
///     moved to the nearest free valid point within <see cref="SearchRings"/> pitches; if none exists the slot is
///     kept (the mover stops at the river bank, as for any order).
///   - REVERSE: when the order is short and lies behind the selection's mean facing (GroundMover.WantsReverse), the
///     WHOLE order reverses: the blocks are laid out facing the current direction (front row stays the front row),
///     every unit backs into its slot, and they keep facing the way they faced. One decision per order, so all members
///     of a block move the same way at the same (slowest-member) speed and the formation holds.
///   - Each block drives at its slowest member's speed, so a mixed group (35(t) 1.0, BT-7 1.5 ...) stays together; a
///     troop is never made faster than its own speed.
///   - The order records each group's ANCHOR (block centre and facing). A troop produced later for that group drives
///     to its place in the block once it has left its base (<see cref="JoinAnchoredGroup"/>).
/// Allocation-light: the per-order lists are reused.
/// </summary>
public static class GroupFormation
{
    /// <summary>Rings of alternative points searched around a slot whose ground is invalid.</summary>
    public const int SearchRings = 3;

    public struct Assignment
    {
        public GroundUnit unit;
        public Vector3 position;
        public float maxSpeed;
        public float yaw;
        public bool reverse;
        /// <summary>The troop's group (null for ungrouped troops, which share one block).</summary>
        public TroopGroups.Group group;
        /// <summary>Index of the troop's block in this order (one block per group).</summary>
        public int block;
        /// <summary>Centre of the troop's block at the destination (before any slot was moved off invalid ground).</summary>
        public Vector3 blockCentre;
        /// <summary>The block's facing (XZ, normalised; the direction of travel, or the old facing for a reverse order).</summary>
        public Vector3 forward;
        /// <summary>The troop's slot relative to its block centre: x = lateral (right), y = depth (forward).</summary>
        public Vector2 offset;
        /// <summary>Distance between neighbouring troops in this order.</summary>
        public float pitch;
    }

    private sealed class Block
    {
        public TroopGroups.Group group;
        public readonly List<GroundUnit> units = new List<GroundUnit>(8);
        public int columns;
        public int rows;
        public float width;
        public float slowest;
    }

    private static readonly List<Block> blocks = new List<Block>(8);
    private static readonly Stack<Block> pool = new Stack<Block>();
    private static readonly List<Vector3> taken = new List<Vector3>(32);

    /// <summary>Columns of a block of <paramref name="count"/> troops: about 1.5 wide per row deep (5 -> 3, 27 -> 7).</summary>
    public static int ColumnsFor(int count) => Mathf.Clamp(Mathf.CeilToInt(Mathf.Sqrt(count * 1.5f)), 1, Mathf.Max(1, count));

    /// <summary>Distance between neighbouring troops (the original move grid's spacing rule).</summary>
    public static float PitchFor(IReadOnlyList<GroundUnit> units)
    {
        float pitch = 0.8f;
        for (int i = 0; i < units.Count; i++)
            if (units[i] != null && units[i].Definition != null) pitch = Mathf.Max(pitch, units[i].Definition.footprintRadius * 2.4f);
        return pitch;
    }

    /// <summary>
    /// The formation for an order of <paramref name="units"/> to <paramref name="destination"/>: one destination per
    /// unit (in <paramref name="output"/>, same order as the units are grouped), and every group's anchor updated.
    /// </summary>
    public static void Plan(IReadOnlyList<GroundUnit> units, Vector3 destination, List<Assignment> output)
    {
        output.Clear();
        ReleaseBlocks();
        if (units == null || units.Count == 0) return;

        // Direction of travel: from the selection's centre to the destination (the current facing when they coincide).
        Vector3 centre = Vector3.zero, facing = Vector3.zero;
        int n = 0;
        for (int i = 0; i < units.Count; i++)
        {
            GroundUnit u = units[i];
            if (u == null) continue;
            centre += u.transform.position;
            facing += u.transform.forward;
            n++;
        }

        if (n == 0) return;
        centre /= n;
        Vector3 forward = destination - centre;
        forward.y = 0f;
        if (forward.sqrMagnitude < 0.25f) { forward = facing; forward.y = 0f; }
        forward = forward.sqrMagnitude > 1e-6f ? forward.normalized : Vector3.forward;
        // Reverse: short and behind the mean facing -> the formation keeps facing the current way and backs into place.
        // Only a selection that faces broadly one way reverses together (mean facing length >= 0.7 of a unit vector).
        Vector3 meanFacing = facing / n;
        meanFacing.y = 0f;
        bool reverse = meanFacing.magnitude >= 0.7f && GroundMover.WantsReverse(meanFacing, centre, destination);
        if (reverse) forward = -forward;
        Vector3 right = new Vector3(forward.z, 0f, -forward.x);
        float yaw = Mathf.Atan2(forward.x, forward.z) * Mathf.Rad2Deg;
        float pitch = PitchFor(units);

        // One block per group, in group-number order; ungrouped troops share one block at the end.
        for (int i = 0; i < units.Count; i++)
        {
            GroundUnit u = units[i];
            if (u == null) continue;
            TroopGroups.Group g = TroopGroups.GroupOf(u);
            Block b = FindBlock(g);
            if (b == null)
            {
                b = pool.Count > 0 ? pool.Pop() : new Block();
                b.group = g;
                b.units.Clear();
                b.slowest = float.PositiveInfinity;
                blocks.Add(b);
            }

            b.units.Add(u);
            b.slowest = Mathf.Min(b.slowest, u.Mover != null ? u.Mover.Speed : float.PositiveInfinity);
        }

        blocks.Sort((x, y) => Number(x).CompareTo(Number(y)));
        float total = 0f;
        foreach (Block b in blocks)
        {
            b.columns = ColumnsFor(b.units.Count);
            b.rows = (b.units.Count + b.columns - 1) / b.columns;
            OrderBySlot(b.units, b.columns, forward, right);
            b.width = b.columns * pitch;
            total += b.width;
        }

        total += pitch * (blocks.Count - 1); // one pitch between neighbouring blocks
        taken.Clear();
        UnitDeploymentSettings s = UnitDeploymentSettings.Current;
        float x = -total * 0.5f;
        int blockIndex = 0;
        foreach (Block b in blocks)
        {
            Vector3 blockCentre = destination + right * (x + b.width * 0.5f);
            for (int k = 0; k < b.units.Count; k++)
            {
                Vector3 slot = SlotPosition(blockCentre, forward, right, pitch, b.columns, b.rows, b.units.Count, k);
                Vector3 rel = slot - blockCentre;
                Vector3 p = Resolve(slot, b.units[k].Definition != null ? b.units[k].Definition.footprintRadius : 0.34f, pitch, s);
                taken.Add(p);
                output.Add(new Assignment
                {
                    unit = b.units[k], position = p, maxSpeed = b.slowest, yaw = yaw, reverse = reverse,
                    group = b.group, block = blockIndex, blockCentre = blockCentre, forward = forward, pitch = pitch,
                    offset = new Vector2(Vector3.Dot(rel, right), Vector3.Dot(rel, forward)),
                });
            }

            blockIndex++;

            if (b.group != null) b.group.SetAnchor(blockCentre, forward);
            x += b.width + pitch;
        }
    }

    /// <summary>
    /// Sorts a block's troops into slot order (slot k = row k / columns from the front, column k % columns from the
    /// left; a short last row is centred, so its troops are ordered left to right among themselves): the troops furthest
    /// along <paramref name="forward"/> fill the front row and each row is ordered by its troops' lateral position. The
    /// formation therefore keeps the troops' current relative arrangement instead of swapping them across the block.
    /// Pure apart from reading positions.
    /// </summary>
    public static void OrderBySlot(List<GroundUnit> units, int columns, Vector3 forward, Vector3 right)
    {
        if (units.Count <= 1) return;
        units.Sort((a, b) => Vector3.Dot(b.transform.position, forward).CompareTo(Vector3.Dot(a.transform.position, forward)));
        for (int start = 0; start < units.Count; start += columns)
        {
            int n = Mathf.Min(columns, units.Count - start);
            units.Sort(start, n, Comparer<GroundUnit>.Create((a, b) =>
                Vector3.Dot(a.transform.position, right).CompareTo(Vector3.Dot(b.transform.position, right))));
        }
    }

    /// <summary>
    /// Position <paramref name="index"/> of a block of <paramref name="count"/> troops centred on <paramref name="centre"/>:
    /// row by row from the front, each row centred (a short last row stays in the middle). Pure.
    /// </summary>
    public static Vector3 SlotPosition(Vector3 centre, Vector3 forward, Vector3 right, float pitch, int columns, int rows, int count, int index)
    {
        int row = index / columns, col = index % columns;
        int inRow = Mathf.Min(columns, count - row * columns);
        float lateral = (col - (inRow - 1) * 0.5f) * pitch;
        float depth = ((rows - 1) * 0.5f - row) * pitch; // front row ahead of the centre
        return centre + right * lateral + forward * depth;
    }

    /// <summary>
    /// A troop that joined a group already sent somewhere drives to its place in that group's formation (called when it
    /// has finished leaving its base). No effect for a group that was never ordered.
    /// </summary>
    public static bool JoinAnchoredGroup(GroundUnit unit)
    {
        if (unit == null || !unit.IsSelectable) return false;
        TroopGroups.Group g = TroopGroups.GroupOf(unit);
        if (g == null || !g.HasAnchor) return false;
        int index = g.IndexOf(unit);
        if (index < 0) return false;
        Vector3 forward = g.AnchorForward;
        Vector3 right = new Vector3(forward.z, 0f, -forward.x);
        float pitch = PitchFor(g.Members);
        int count = Mathf.Max(g.Count, index + 1);
        int columns = ColumnsFor(count), rows = (count + columns - 1) / columns;
        Vector3 p = SlotPosition(g.AnchorPosition, forward, right, pitch, columns, rows, count, index);
        taken.Clear();
        for (int i = 0; i < g.Members.Count; i++)
            if (g.Members[i] != null && g.Members[i] != unit) taken.Add(g.Members[i].Mover != null && g.Members[i].Mover.IsMoving ? g.Members[i].Mover.Destination : g.Members[i].transform.position);
        p = Resolve(p, unit.Definition != null ? unit.Definition.footprintRadius : 0.34f, pitch, UnitDeploymentSettings.Current);
        return unit.CommandMove(p, float.PositiveInfinity, Mathf.Atan2(forward.x, forward.z) * Mathf.Rad2Deg);
    }

    private static Block FindBlock(TroopGroups.Group g)
    {
        for (int i = 0; i < blocks.Count; i++) if (ReferenceEquals(blocks[i].group, g)) return blocks[i];
        return null;
    }

    private static int Number(Block b) => b.group != null ? b.group.Number : int.MaxValue;

    private static void ReleaseBlocks()
    {
        foreach (Block b in blocks) { b.units.Clear(); b.group = null; pool.Push(b); }
        blocks.Clear();
    }

    /// <summary>The slot itself when its ground is valid and free, otherwise the nearest valid free point around it.</summary>
    private static Vector3 Resolve(Vector3 p, float radius, float pitch, UnitDeploymentSettings s)
    {
        if (Usable(p, radius, pitch, s, out Vector3 grounded)) return grounded;
        for (int ring = 1; ring <= SearchRings; ring++)
        {
            int steps = 8 * ring;
            for (int k = 0; k < steps; k++)
            {
                float a = k * Mathf.PI * 2f / steps;
                Vector3 q = p + new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * (ring * pitch);
                if (Usable(q, radius, pitch, s, out grounded)) return grounded;
            }
        }

        return p; // nothing better nearby: the route planner / river-bank stop handles it like any other order
    }

    private static bool Usable(Vector3 p, float radius, float pitch, UnitDeploymentSettings s, out Vector3 grounded)
    {
        grounded = p;
        for (int i = 0; i < taken.Count; i++)
        {
            Vector3 d = taken[i] - p;
            d.y = 0f;
            if (d.sqrMagnitude < pitch * pitch * 0.81f) return false; // another troop's destination
        }

        return UnitDeployment.IsGroundValid(p, radius, s, out grounded);
    }
}
