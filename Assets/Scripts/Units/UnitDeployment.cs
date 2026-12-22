using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// The exit of one base, in world space, derived from the base's existing entrance reference: the Flak layout
/// (BaseFoundation.FlakLayout, base-root units: entrance axis x = centre.x, front = +Z / FrontLocal, front clear zone
/// up to frontLimitZ). It therefore follows every base type, position, rotation and scale.
///   spawn    unit centre just outside the closed gate doors (rear against them): where a produced unit appears;
///   exit     on the entrance axis, beyond the entrance Flaks: the unit is out of the base here;
///   forward  the entrance direction (assembly area and formation facing).
/// </summary>
public struct TroopExitRoute
{
    public Vector3 spawn;
    public Vector3 exit;
    public Vector3 forward;
    public Vector3 right;
    public float yaw;
    /// <summary>Half width of the base's entrance corridor (world units).</summary>
    public float corridorHalfWidth;
}

/// <summary>One formation position in front of a base.</summary>
public struct AssemblySlot
{
    public int index;
    public Vector3 position;
    public float yaw;
}

/// <summary>
/// Troop deployment: production completed -> unit appears at the gate threshold -> drives straight out along the
/// entrance axis to the exit point -> drives to the next free formation slot in front of the base -> turns to face
/// out -> becomes selectable (GroundUnit.State Ready). Shared by every ground unit type.
///
/// Formation: BaseFormation (per base) - the original slots in front of the base followed by rings that grow outward
/// without a limit, reserved per unit, validated against terrain, map edge, water, rails, footprints, hangars and other
/// troops, and reached through the central lane (never used by slots) and the corridors between rows. A unit is spawned
/// only once its slot is reserved; otherwise it stays pending in its base's production line (no fallback position).
/// </summary>
public static class UnitDeployment
{
    public enum Outcome
    {
        Deployed,
        GateBusy,
        /// <summary>No safe formation slot right now: the finished unit stays pending (not spawned) and is retried.</summary>
        NoFormationSlot,
        NoDefinition,
        NoEntrance,
        InstantiateFailed,
    }

    private static readonly List<GroundUnit> nearby = new List<GroundUnit>(16);
    private static readonly List<Vector3> path = new List<Vector3>(5);

    /// <summary>Parent of every deployed unit in the active scene (created on demand).</summary>
    public const string UnitsRootName = "Units";

    // ------------------------------------------------------------------ entrance

    public static bool TryGetExitRoute(BaseController controller, UnitDefinition definition, out TroopExitRoute route) =>
        TryGetExitRoute(controller, definition != null ? definition.halfLength : 0.3f, UnitDeploymentSettings.Current, out route);

    public static bool TryGetExitRoute(BaseController controller, float unitHalfLength, UnitDeploymentSettings s, out TroopExitRoute route)
    {
        route = default;
        BaseFoundation foundation = controller != null ? controller.GetComponent<BaseFoundation>() : null;
        if (foundation == null) return false;
        Transform root = controller.transform;
        FlakArcLayout.Parameters p = foundation.FlakLayout;
        float frontZ = p.frontLimitZ > 0f ? p.frontLimitZ : 0.5f;
        float scale = Mathf.Max(1e-4f, Mathf.Abs(root.lossyScale.z));
        float half = unitHalfLength / scale;
        float cx = p.centre.x;

        Vector3 spawnLocal = new Vector3(cx, 0f, frontZ - s.doorSetbackLocal + s.doorGapLocal + half);
        Vector3 exitLocal = new Vector3(cx, 0f, frontZ + s.exitClearanceLocal + half);
        Vector3 forward = root.TransformDirection(foundation.FrontLocal.sqrMagnitude > 0f ? foundation.FrontLocal : Vector3.forward);
        forward.y = 0f;
        forward = forward.sqrMagnitude > 1e-8f ? forward.normalized : Vector3.forward;

        route.spawn = Grounded(root.TransformPoint(spawnLocal));
        route.exit = Grounded(root.TransformPoint(exitLocal));
        route.forward = forward;
        route.right = Vector3.Cross(Vector3.up, forward);
        route.yaw = Mathf.Atan2(forward.x, forward.z) * Mathf.Rad2Deg;
        route.corridorHalfWidth = (p.clearHalfWidth > 0f ? p.clearHalfWidth : 0.145f) * scale;
        return true;
    }

    /// <summary>
    /// Horizontal radius, from the base root, of the troop deployment area of a base built from
    /// <paramref name="foundation"/> at <paramref name="lossyScale"/>: the gate spawn point, the exit point and every
    /// ORIGINAL formation slot (BaseFormation's primary + overflow block, 98 slots with the defaults; more than the
    /// troop capacity), each widened by the largest catalog vehicle's footprint radius. Same exit and slot geometry as
    /// <see cref="TryGetExitRoute(BaseController, float, UnitDeploymentSettings, out TroopExitRoute)"/> and BaseFormation
    /// (largest vehicle), evaluated in the base's own frame, so it does not depend on position or yaw. Used by world
    /// generation to keep NPC Flak away from the Home Base deployment area. False without a foundation.
    /// </summary>
    public static bool TryGetDeploymentAreaRadius(BaseFoundation foundation, Vector3 lossyScale, UnitDeploymentSettings s, out float radius)
    {
        radius = 0f;
        if (foundation == null || s == null) return false;
        VehicleMetrics m = VehicleMetrics.Largest();
        FlakArcLayout.Parameters p = foundation.FlakLayout;
        float frontZ = p.frontLimitZ > 0f ? p.frontLimitZ : 0.5f;
        float sx = Mathf.Max(1e-4f, Mathf.Abs(lossyScale.x)), sz = Mathf.Max(1e-4f, Mathf.Abs(lossyScale.z));
        float half = m.halfLength / sz;
        float cx = p.centre.x;
        Vector3 spawn = new Vector3(cx * sx, 0f, (frontZ - s.doorSetbackLocal + s.doorGapLocal + half) * sz);
        Vector3 exit = new Vector3(cx * sx, 0f, (frontZ + s.exitClearanceLocal + half) * sz);
        Vector3 forward = foundation.FrontLocal.sqrMagnitude > 0f ? foundation.FrontLocal : Vector3.forward;
        forward.y = 0f;
        forward = forward.sqrMagnitude > 1e-8f ? forward.normalized : Vector3.forward;
        var route = new TroopExitRoute { spawn = spawn, exit = exit, forward = forward, right = Vector3.Cross(Vector3.up, forward) };
        BaseFormation.Geometry g = BaseFormation.ComputeGeometry(s, m);
        BaseFormation.BuildOriginalCells(route, g, s, cells);
        float r = Mathf.Max(spawn.magnitude, exit.magnitude);
        foreach (Vector3Int c in cells) r = Mathf.Max(r, BaseFormation.CellPosition(route, g, c.x, c.y, c.z).magnitude);
        radius = r + m.footprintRadius;
        return true;
    }

    private static Vector3 Grounded(Vector3 p)
    {
        if (GroundNavigation.TrySampleGround(p, out float h, out _)) p.y = h;
        return p;
    }

    // ------------------------------------------------------------------ formation

    /// <summary>
    /// The ORIGINAL formation positions in preference order (primary block, then overflow nearest-first), with the
    /// settings' spacing, unvalidated. BaseFormation keeps exactly these as its first slots and grows beyond them.
    /// </summary>
    public static void BuildCandidates(TroopExitRoute route, UnitDeploymentSettings s, List<Vector3> output)
    {
        output.Clear();
        BaseFormation.Geometry g = BaseFormation.ComputeGeometry(s, default);
        BaseFormation.BuildOriginalCells(route, g, s, cells);
        foreach (Vector3Int c in cells) output.Add(BaseFormation.CellPosition(route, g, c.x, c.y, c.z));
    }

    private static readonly List<Vector3Int> cells = new List<Vector3Int>(128);

    /// <summary>True when the ground at <paramref name="p"/> can hold a unit of <paramref name="radius"/>.</summary>
    public static bool IsGroundValid(Vector3 p, float radius, UnitDeploymentSettings s, out Vector3 grounded)
    {
        grounded = p;
        if (!GroundNavigation.TrySampleGround(p, out float h, out Vector3 n)) return false;
        grounded.y = h;
        if (Vector3.Angle(n, Vector3.up) > s.maxSlopeDegrees) return false;
        if (GroundNavigation.IsWater(p, radius + s.waterMargin)) return false;
        if (GroundNavigation.IsRail(p, radius + s.railMargin)) return false;
        return !GroundNavigation.HitsObstacle(p, radius, s.obstacleMargin);
    }

    private static bool IsOccupied(Vector3 p, float radius, GroundUnit except)
    {
        nearby.Clear();
        UnitRegistry.InvalidateGrid();
        UnitRegistry.QueryRadius(p, radius * 2f, nearby);
        for (int i = 0; i < nearby.Count; i++) if (nearby[i] != except && !(nearby[i].Mover != null && nearby[i].Mover.IsAirborne)) { nearby.Clear(); return true; }
        nearby.Clear();
        return false;
    }

    // ------------------------------------------------------------------ deployment

    /// <summary>
    /// Centre of the members of <paramref name="g"/> (the group a new troop will join) that still stand in
    /// <paramref name="controller"/>'s formation, or null (a new group, or its members have left the base).
    /// </summary>
    public static Vector3? GroupMatesCentre(BaseController controller, TroopGroups.Group g)
    {
        if (g == null) return null;
        Vector3 sum = Vector3.zero;
        int n = 0;
        for (int i = 0; i < g.Members.Count; i++)
        {
            GroundUnit u = g.Members[i];
            if (u == null || u.HomeBase != controller || u.AssemblySlot < 0) continue;
            BaseFormation f = controller.GetComponent<BaseFormation>();
            if (f == null || u.AssemblySlot >= f.SlotCount) continue;
            sum += f.GetSlot(u.AssemblySlot).position;
            n++;
        }

        return n > 0 ? sum / n : (Vector3?)null;
    }

    /// <summary>True when no unit stands on the gate threshold (a new unit can appear).</summary>
    public static bool IsGateClear(TroopExitRoute route, float radius) => !IsOccupied(route.spawn, radius, null);

    /// <summary>
    /// Produces <paramref name="definition"/>'s unit for <paramref name="controller"/>: reserves a formation slot FIRST,
    /// then spawns the unit at the gate threshold facing out and starts the drive exit -> lane -> corridor -> slot.
    /// GateBusy when the previous unit still stands on the threshold; NoFormationSlot when no safe slot can be found
    /// right now - nothing is spawned (no fallback position) and the caller retries later.
    /// </summary>
    public static Outcome TryDeploy(BaseController controller, UnitDefinition definition, out GroundUnit unit) =>
        TryDeploy(controller, definition, TroopGroups.PeekGroupFor(definition, controller), out unit);

    /// <summary>As above; <paramref name="joins"/>: the group the troop will join (it parks beside its mates), null for a new one.</summary>
    public static Outcome TryDeploy(BaseController controller, UnitDefinition definition, TroopGroups.Group joins, out GroundUnit unit)
    {
        unit = null;
        if (definition == null || definition.prefab == null || definition.prefab.GetComponent<GroundUnit>() == null) return Outcome.NoDefinition;
        if (!TryGetExitRoute(controller, definition, out TroopExitRoute route)) return Outcome.NoEntrance;
        if (!IsGateClear(route, definition.footprintRadius)) return Outcome.GateBusy;

        BaseFormation formation = BaseFormation.For(controller, true);
        // Group assembly: beside the group-mates already standing in this base's formation (the group it will join).
        if (!formation.TryReserve(definition, formationPath, out int slotIndex, GroupMatesCentre(controller, joins)))
            return Outcome.NoFormationSlot;

        GameObject go = Object.Instantiate(definition.prefab, route.spawn, Quaternion.Euler(0f, route.yaw, 0f), UnitsRoot());
        unit = go != null ? go.GetComponent<GroundUnit>() : null;
        if (unit == null)
        {
            if (go != null) Object.Destroy(go);
            formation.Release(slotIndex);
            return Outcome.InstantiateFailed;
        }

        go.name = $"{definition.displayName} [{controller.BaseId}]";
        unit.Initialize(definition, controller.OwnerId);
        unit.Mover.SnapToGround();
        formation.Assign(slotIndex, unit);

        path.Clear();
        path.Add(route.exit);
        path.AddRange(formationPath);
        unit.BeginDeployment(controller, slotIndex, path, route.yaw);
        return Outcome.Deployed;
    }

    private static readonly List<Vector3> formationPath = new List<Vector3>(4);

    internal static Transform UnitsRoot()
    {
        if (!Application.isPlaying) return null;
        GameObject root = GameObject.Find(UnitsRootName);
        if (root == null) root = new GameObject(UnitsRootName);
        return root.transform;
    }
}
