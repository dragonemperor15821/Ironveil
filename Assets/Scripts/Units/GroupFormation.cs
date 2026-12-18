using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Move-order formations for troop GROUPS (2026-12-03). This extends the selection controller's original move grid
/// (same spacing rule: the larger of 0.8 and 2.4 x the largest footprint radius) instead of adding a second movement
/// system: orders still go through GroundUnit.CommandMove -> GroundMover.MoveTo (route planning around bases, river
/// banks, terrain following).
///
///   - Each troop group in the order gets ONE formation block: a symmetric count-based layout (<see cref="RowsFor"/>,
///     e.g. 7 = 2-3-2, 27 = 5-6-5-6-5) at compact hull-based spacing (<see cref="SpacingFor"/>), facing the direction of travel (from the selection's centre to the destination).
///     Troops without a group form one block of their own. Slots are assigned by where the troops stand NOW relative
///     to the direction of travel (the foremost troops take the front row, each row left to right), so nobody crosses
///     the block to reach a slot when the group turns (2026-12-03, group movement).
///   - The plan also returns each troop's SLOT OFFSET in its block (lateral, depth) and the block centre: GroupMovement
///     keeps those offsets around the group's moving leader while it marches (one shared route per group), and the
///     resolved positions below are where the formation finally stands.
///   - Blocks stand side by side across the direction of travel, centred on the clicked point, <see cref="GroupGap"/> apart, so no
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
        /// <summary>Distance between neighbouring troops in a row (the closest slot spacing) in this order.</summary>
        public float pitch;
        /// <summary>Distance between rows (front to back; at least a hull length plus clearance). 0 = <see cref="pitch"/>.</summary>
        public float depthPitch;
    }

    private sealed class Block
    {
        public TroopGroups.Group group;
        public readonly List<GroundUnit> units = new List<GroundUnit>(8);
        public Spacing spacing;
        public float width;
        public float slowest;
    }

    private static readonly List<Block> blocks = new List<Block>(8);
    private static readonly Stack<Block> pool = new Stack<Block>();
    private static readonly List<Vector3> taken = new List<Vector3>(32);

    /// <summary>
    /// Side-to-side gap left between neighbouring hulls (world units). Kept at 0.22 in the 2026-12-12 spacing pass: measured,
    /// a smaller side gap breaks valid formation behaviour - at 0.16 (and 0.11) 12 M18s / 7 Panzer IVs no longer stand
    /// mirror-symmetric (neighbours turning in their slots touch hulls and the spacing nudges push them off their slots),
    /// and at 0.19 (with the 0.08 depth gap) two groups marching one behind the other close to 0.30 apart (less than one
    /// slot). The hulls themselves are never shrunk; VehicleHullSpacing keeps every pair at least 0.01 apart.
    /// </summary>
    public const float LateralClearance = 0.22f;
    /// <summary>Front-to-back gap left between neighbouring hulls (world units); reduced from 0.15 to 0.08 (2026-12-12): blocks
    /// stand about 10% shallower per row; symmetry, reform and group-separation tests pass with it.</summary>
    public const float DepthClearance = 0.08f;
    /// <summary>Groups larger than this use a centred grid instead of the searched symmetric pattern.</summary>
    public const int MaxPatternCount = 60;

    /// <summary>Slot spacing of a formation: <see cref="lateral"/> between neighbours in a row, <see cref="depth"/> between rows.</summary>
    public struct Spacing
    {
        public float lateral;
        public float depth;
        public Spacing(float lateral, float depth) { this.lateral = lateral; this.depth = depth; }
    }

    /// <summary>
    /// COMPACT SPACING (2026-12-10): from the members' MEASURED hulls (GroundUnit.HullSize) - the widest hull plus
    /// <see cref="LateralClearance"/> across, the longest hull plus <see cref="DepthClearance"/> between rows. Replaces
    /// the old single pitch max(0.8, 2.4 x footprint radius) = 0.816 in both directions, which left about two hull
    /// widths of empty ground between neighbours.
    /// </summary>
    public static Spacing SpacingFor(IReadOnlyList<GroundUnit> units)
    {
        float width = 0f, length = 0f;
        for (int i = 0; i < units.Count; i++)
        {
            GroundUnit u = units[i];
            if (u == null) continue;
            Vector2 hull = u.HullSize;
            if (hull.x <= 0f || hull.y <= 0f) { float d = (u.Definition != null ? u.Definition.footprintRadius : 0.34f) * 1.8f; hull = new Vector2(d, d); }
            width = Mathf.Max(width, hull.x);
            length = Mathf.Max(length, hull.y);
        }

        if (width <= 0f) width = length = 0.6f;
        return new Spacing(width + LateralClearance, length + DepthClearance);
    }

    /// <summary>The closest distance between two neighbouring slots (the lateral spacing).</summary>
    public static float PitchFor(IReadOnlyList<GroundUnit> units) => SpacingFor(units).lateral;

    /// <summary>Gap between two groups' blocks standing side by side (keeps groups visibly separate).</summary>
    public static float GroupGap(Spacing sp) => Mathf.Max(sp.depth, sp.lateral * 2f);

    // ------------------------------------------------------------------ symmetric count-based layouts

    private static readonly Dictionary<int, int[]> patternCache = new Dictionary<int, int[]>();
    private static readonly List<int> patternScratch = new List<int>(16);

    /// <summary>
    /// SYMMETRIC FORMATIONS (2026-12-10): the vehicles per row, front to back, for a group of <paramref name="count"/>.
    /// Every row is centred and the sequence is a palindrome whose neighbouring rows differ by at most one, so the
    /// layout is symmetric left-right AND front-back about the group centre, and rows of alternating size interleave
    /// (hexagonal look). Among those, the most compact one with a front at least as broad as the block is deep is
    /// chosen: 1 = [1], 2 = [2], 3 = [3], 4 = [2,2], 5 = [2,1,2], 6 = [3,3], 7 = [2,3,2] (one centre vehicle and six
    /// round it), 9 = [3,3,3], 10 = [3,4,3], 12 = [4,4,4], 15 = [5,5,5], 27 = [5,6,5,6,5]. Pure; cached per count.
    /// </summary>
    public static int[] RowsFor(int count)
    {
        count = Mathf.Max(1, count);
        if (patternCache.TryGetValue(count, out int[] cached)) return cached;
        int[] best = null;
        if (count <= MaxPatternCount)
        {
            float bestScore = float.PositiveInfinity;
            int maxRows = Mathf.Min(count, 14);
            for (int rows = 1; rows <= maxRows; rows++)
            {
                patternScratch.Clear();
                SearchPattern(count, rows, (rows + 1) / 2, patternScratch, ref best, ref bestScore);
            }
        }

        if (best == null)
        {
            // Large blocks: a centred grid about 1.5 x as wide as deep (the last row centred).
            int columns = Mathf.Clamp(Mathf.CeilToInt(Mathf.Sqrt(count * 1.5f)), 1, count);
            int rows = (count + columns - 1) / columns;
            best = new int[rows];
            for (int r = 0; r < rows; r++) best[r] = Mathf.Min(columns, count - r * columns);
        }

        patternCache[count] = best;
        return best;
    }

    private static void SearchPattern(int count, int rows, int half, List<int> prefix, ref int[] best, ref float bestScore)
    {
        // Weighted total so far: rows mirrored into the back half count twice, the middle row (odd row count) once.
        int sum = 0;
        for (int i = 0; i < prefix.Count; i++) sum += i < rows / 2 ? 2 * prefix[i] : prefix[i];
        if (sum > count) return;
        if (prefix.Count == half)
        {
            if (sum != count) return;
            int[] full = new int[rows];
            for (int i = 0; i < half; i++) full[i] = prefix[i];
            for (int i = half; i < rows; i++) full[i] = prefix[rows - 1 - i];
            float score = PatternScore(full, count);
            if (score < bestScore - 1e-5f) { bestScore = score; best = full; }
            return;
        }

        int lo = 1, hi = 16;
        if (prefix.Count > 0) { lo = Mathf.Max(1, prefix[prefix.Count - 1] - 1); hi = prefix[prefix.Count - 1] + 1; }
        for (int c = lo; c <= hi; c++)
        {
            if (sum + (prefix.Count < rows / 2 ? 2 * c : c) > count) break;
            prefix.Add(c);
            SearchPattern(count, rows, half, prefix, ref best, ref bestScore);
            prefix.RemoveAt(prefix.Count - 1);
        }
    }

    /// <summary>Compactness (bounding half-diagonal at nominal spacing) plus penalties: a front narrower than the block
    /// is deep, a very long thin line, equal neighbouring rows (a little), a lone vehicle at the front of a big group.</summary>
    private static float PatternScore(int[] rows, int count)
    {
        const float lateral = 0.52f, depth = 0.75f;
        int widest = 0, equal = 0;
        for (int i = 0; i < rows.Length; i++)
        {
            widest = Mathf.Max(widest, rows[i]);
            if (i > 0 && rows[i] == rows[i - 1]) equal++;
        }

        float w = (widest - 1) * lateral, d = (rows.Length - 1) * depth;
        float aspect = (w + lateral) / (d + depth);
        float score = Mathf.Sqrt(w * w + d * d) * 0.5f;
        score += 0.5f * Mathf.Max(0f, 1f - aspect) + 0.3f * Mathf.Max(0f, aspect - 2.5f) + 0.04f * equal;
        if (count > 4 && Mathf.Min(rows[0], rows[rows.Length - 1]) == 1) score += 0.4f;
        return score;
    }

    /// <summary>
    /// Offset of slot <paramref name="index"/> in a formation of <paramref name="count"/> (x = lateral to the right,
    /// y = depth forward), centred on the group centre. Slot order: rows from the front, each row left to right. Pure.
    /// </summary>
    public static Vector2 SlotOffset(int count, int index, Spacing sp)
    {
        int[] rows = RowsFor(count);
        int row = 0, start = 0;
        while (row < rows.Length - 1 && index >= start + rows[row]) { start += rows[row]; row++; }
        int col = index - start;
        float lateral = (col - (rows[row] - 1) * 0.5f) * sp.lateral;
        float depth = ((rows.Length - 1) * 0.5f - row) * sp.depth;
        return new Vector2(lateral, depth);
    }

    /// <summary>World position of slot <paramref name="index"/> around <paramref name="centre"/> facing <paramref name="forward"/>.</summary>
    public static Vector3 SlotPosition(Vector3 centre, Vector3 forward, Vector3 right, Spacing sp, int count, int index)
    {
        Vector2 o = SlotOffset(count, index, sp);
        return centre + right * o.x + forward * o.y;
    }

    /// <summary>Front row of a formation of <paramref name="count"/>: its depth ahead of the centre and its half width.</summary>
    public static void FrontRow(int count, Spacing sp, out float depthAhead, out float halfWidth)
    {
        int[] rows = RowsFor(count);
        depthAhead = (rows.Length - 1) * 0.5f * sp.depth;
        halfWidth = (rows[0] - 1) * 0.5f * sp.lateral;
    }

    /// <summary>Width of a formation of <paramref name="count"/> (outer slot centres, plus one lateral spacing).</summary>
    public static float WidthOf(int count, Spacing sp)
    {
        int widest = 0;
        foreach (int r in RowsFor(count)) widest = Mathf.Max(widest, r);
        return widest * sp.lateral;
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
        float total = 0f, gap = 0f;
        foreach (Block b in blocks)
        {
            b.spacing = SpacingFor(b.units);
            OrderBySlot(b.units, forward, right);
            b.width = WidthOf(b.units.Count, b.spacing);
            total += b.width;
            gap = Mathf.Max(gap, GroupGap(b.spacing));
        }

        total += gap * (blocks.Count - 1); // a clear gap between neighbouring groups' blocks
        taken.Clear();
        UnitDeploymentSettings s = UnitDeploymentSettings.Current;
        float x = -total * 0.5f;
        int blockIndex = 0;
        foreach (Block b in blocks)
        {
            Vector3 blockCentre = destination + right * (x + b.width * 0.5f);
            for (int k = 0; k < b.units.Count; k++)
            {
                Vector3 slot = SlotPosition(blockCentre, forward, right, b.spacing, b.units.Count, k);
                Vector3 rel = slot - blockCentre;
                Vector3 p = Resolve(slot, b.units[k].Definition != null ? b.units[k].Definition.footprintRadius : 0.34f, b.spacing.lateral, s);
                taken.Add(p);
                output.Add(new Assignment
                {
                    unit = b.units[k], position = p, maxSpeed = b.slowest, yaw = yaw, reverse = reverse,
                    group = b.group, block = blockIndex, blockCentre = blockCentre, forward = forward, pitch = b.spacing.lateral, depthPitch = b.spacing.depth,
                    offset = new Vector2(Vector3.Dot(rel, right), Vector3.Dot(rel, forward)),
                });
            }

            blockIndex++;

            if (b.group != null) b.group.SetAnchor(blockCentre, forward);
            x += b.width + gap;
        }
    }

    /// <summary>
    /// Sorts a block's troops into slot order (<see cref="SlotOffset"/>: rows of <see cref="RowsFor"/> from the front,
    /// each row left to right): the troops furthest along <paramref name="forward"/> fill the front row and each row is
    /// ordered by its troops' lateral position, so the formation keeps the troops' current relative arrangement
    /// instead of swapping them across the block. Pure apart from reading positions.
    /// </summary>
    public static void OrderBySlot(List<GroundUnit> units, Vector3 forward, Vector3 right)
    {
        if (units.Count <= 1) return;
        units.Sort((a, b) => Vector3.Dot(b.transform.position, forward).CompareTo(Vector3.Dot(a.transform.position, forward)));
        int[] rows = RowsFor(units.Count);
        int start = 0;
        foreach (int n in rows)
        {
            int take = Mathf.Min(n, units.Count - start);
            if (take <= 0) break;
            units.Sort(start, take, Comparer<GroundUnit>.Create((a, b) =>
                Vector3.Dot(a.transform.position, right).CompareTo(Vector3.Dot(b.transform.position, right))));
            start += take;
        }
    }

    /// <summary>
    /// A troop that joined a group already sent somewhere drives to its place in that group's formation (called when it
    /// has finished leaving its base, TroopGroups.SettleArrival, which checks the assembly radius). No effect for a group that was never ordered.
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
        Spacing sp = SpacingFor(g.Members);
        float pitch = sp.lateral;
        int count = Mathf.Max(g.Count, index + 1);
        Vector3 p = SlotPosition(g.AnchorPosition, forward, right, sp, count, index);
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
