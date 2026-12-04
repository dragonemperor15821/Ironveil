using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Refinement phase 2 (2026-12-02): the Repair Crane healing zones (replacing the 1.25-base-width circle).
///
/// One zone per standing crane, derived from the crane slot's ACTUAL pose (so it follows the base's random yaw and the
/// crane's orientation) and the frozen RepairCraneLayout entry. 8 x 4 tiles (RepairCraneSettings; 0.5 m tiles: 4 x 2 m):
///
///   Perimeter cranes (Position.zoneFollowsWall): a CURVED band that hugs the circular base wall. The cranes stand
///     tangent to the wall; the band starts at the crane's front end, runs 8 tiles along the curve (arc length measured
///     on the band's centre line) toward the back of the base, and reaches 4 tiles radially outward from the crane's
///     wall-side edge. The curve is centred on the base's wall / Flak arc centre (BaseFoundation.FlakLayout.centre).
///   Naval / Rail service cranes: a straight rectangle - 8 tiles along the crane's long axis (slot X, starting at the
///     crane's end opposite Position.zoneDirection), 4 tiles from its back edge out through its open bay (slot +Z) - along
///     the hangar in the water / beside the track.
///
/// Never toward the entrance. A unit is in range of a base when its XZ position lies in any zone of that base. Pure
/// geometry, no allocation in Contains; nothing is drawn.
/// </summary>
public static class RepairCraneZones
{
    /// <summary>One healing zone in world space (XZ plane): a rectangle, or a curved band (annular sector).</summary>
    public struct Zone
    {
        public string slotId;
        /// <summary>Rectangle: world centre. Curved band: the band's middle point (Y = the crane slot's height).</summary>
        public Vector3 centre;
        /// <summary>Unit world direction of the length at the crane (along the crane, away from the entrance).</summary>
        public Vector3 lengthAxis;
        /// <summary>Unit world direction of the breadth at the crane (out through the crane's open bay).</summary>
        public Vector3 breadthAxis;
        /// <summary>Rectangle: side length. Curved band: arc length along the band's centre line.</summary>
        public float length;
        /// <summary>Rectangle: side length. Curved band: radial width.</summary>
        public float breadth;
        /// <summary>World position of the crane end the zone starts from.</summary>
        public Vector3 start;

        /// <summary>True for a curved band following the base wall.</summary>
        public bool curved;
        /// <summary>Curved band: world centre of the wall circle.</summary>
        public Vector3 arcCentre;
        public float innerRadius;
        public float outerRadius;
        /// <summary>Curved band: world angle (radians, atan2(x, z) about arcCentre) where the band starts.</summary>
        public float startAngle;
        /// <summary>Curved band: signed sweep in radians (sign = direction around the base, away from the entrance).</summary>
        public float sweep;

        public bool Contains(Vector3 world)
        {
            if (curved)
            {
                Vector3 r = world - arcCentre;
                r.y = 0f;
                float distance = r.magnitude;
                if (distance < innerRadius - 1e-4f || distance > outerRadius + 1e-4f) return false;
                float delta = Mathf.DeltaAngle(startAngle * Mathf.Rad2Deg, Mathf.Atan2(r.x, r.z) * Mathf.Rad2Deg) * Mathf.Deg2Rad;
                float along = sweep >= 0f ? delta : -delta;
                return along >= -1e-4f && along <= Mathf.Abs(sweep) + 1e-4f;
            }

            Vector3 d = world - centre;
            d.y = 0f;
            return Mathf.Abs(Vector3.Dot(d, lengthAxis)) <= length * 0.5f + 1e-4f &&
                   Mathf.Abs(Vector3.Dot(d, breadthAxis)) <= breadth * 0.5f + 1e-4f;
        }

        /// <summary>World point of the band at <paramref name="t"/> in [0, 1] along it and <paramref name="radius"/> from the wall centre.</summary>
        public Vector3 ArcPoint(float t, float radius)
        {
            float a = startAngle + sweep * t;
            return new Vector3(arcCentre.x + Mathf.Sin(a) * radius, centre.y, arcCentre.z + Mathf.Cos(a) * radius);
        }

        /// <summary>
        /// Closed outline (world): the four corners of a rectangle, or the inner arc, the outer arc (reversed) and the two
        /// radial ends of a curved band (<paramref name="segments"/> per arc).
        /// </summary>
        public void GetOutline(List<Vector3> points, int segments = 24)
        {
            points.Clear();
            if (!curved)
            {
                Vector3 l = lengthAxis * (length * 0.5f), b = breadthAxis * (breadth * 0.5f);
                points.Add(centre - l - b);
                points.Add(centre + l - b);
                points.Add(centre + l + b);
                points.Add(centre - l + b);
                return;
            }

            for (int i = 0; i <= segments; i++) points.Add(ArcPoint(i / (float)segments, innerRadius));
            for (int i = segments; i >= 0; i--) points.Add(ArcPoint(i / (float)segments, outerRadius));
        }

        /// <summary>The four corners (world). Curved band: the two ends of the inner and outer arcs.</summary>
        public void GetCorners(Vector3[] corners)
        {
            if (curved)
            {
                corners[0] = ArcPoint(0f, innerRadius);
                corners[1] = ArcPoint(1f, innerRadius);
                corners[2] = ArcPoint(1f, outerRadius);
                corners[3] = ArcPoint(0f, outerRadius);
                return;
            }

            Vector3 l = lengthAxis * (length * 0.5f), b = breadthAxis * (breadth * 0.5f);
            corners[0] = centre - l - b;
            corners[1] = centre + l - b;
            corners[2] = centre + l + b;
            corners[3] = centre - l + b;
        }
    }

    /// <summary>
    /// Builds the straight zone of one crane slot. The slot's reserved footprint gives the crane's length (slot X) and
    /// width (slot Z).
    /// </summary>
    public static Zone Compute(BuildingSlot slot, RepairCraneLayout.Position position, float lengthWorld, float breadthWorld, float baseScale)
    {
        Transform t = slot.transform;
        Vector3 along = Flat(t.right) * position.ZoneSign;     // slot +/-X, away from the entrance
        Vector3 bay = Flat(t.forward);                         // slot +Z: the open service bay
        float craneLength = slot.ReservedFootprint.x * baseScale;
        float craneWidth = slot.ReservedFootprint.y * baseScale;
        Vector3 start = t.position - along * (craneLength * 0.5f);   // the crane's rear end, seen along the zone
        Vector3 backEdge = -bay * (craneWidth * 0.5f);               // the crane's base-side edge
        return new Zone
        {
            slotId = slot.SlotId,
            lengthAxis = along,
            breadthAxis = bay,
            length = lengthWorld,
            breadth = breadthWorld,
            start = start,
            centre = start + backEdge + along * (lengthWorld * 0.5f) + bay * (breadthWorld * 0.5f),
        };
    }

    /// <summary>
    /// Builds the curved zone of a perimeter crane around the wall centre <paramref name="wallCentre"/> (world): from the
    /// crane's wall-side edge outward by <paramref name="breadthWorld"/>, and <paramref name="lengthWorld"/> of arc (on the
    /// band's centre line) from the crane's front end, in the crane's zone direction.
    /// </summary>
    public static Zone ComputeCurved(BuildingSlot slot, RepairCraneLayout.Position position, float lengthWorld, float breadthWorld, float baseScale, Vector3 wallCentre)
    {
        Zone z = Compute(slot, position, lengthWorld, breadthWorld, baseScale);
        Transform t = slot.transform;
        Vector3 toCrane = t.position - wallCentre;
        toCrane.y = 0f;
        float craneWidth = slot.ReservedFootprint.y * baseScale;
        z.curved = true;
        z.arcCentre = new Vector3(wallCentre.x, t.position.y, wallCentre.z);
        z.innerRadius = Mathf.Max(0.01f, toCrane.magnitude - craneWidth * 0.5f);
        z.outerRadius = z.innerRadius + breadthWorld;
        float middle = (z.innerRadius + z.outerRadius) * 0.5f;
        Vector3 fromCentre = z.start - wallCentre;
        z.startAngle = Mathf.Atan2(fromCentre.x, fromCentre.z);
        // Direction around the circle that matches the crane's zone direction (cross product sign in XZ).
        float turn = toCrane.z * z.lengthAxis.x - toCrane.x * z.lengthAxis.z;
        z.sweep = (turn >= 0f ? 1f : -1f) * lengthWorld / middle;
        z.centre = z.ArcPoint(0.5f, middle);
        return z;
    }

    /// <summary>The zone of one crane slot of <paramref name="controller"/> (built or not), per its layout position.</summary>
    public static Zone ComputeFor(BaseController controller, BuildingSlot slot, RepairCraneLayout.Position position, RepairCraneSettings settings)
    {
        float tile = RepairCraneSettings.TileSize(settings);
        float length = RepairCraneSettings.LengthTiles(settings) * tile;
        float breadth = RepairCraneSettings.BreadthTiles(settings) * tile;
        float baseScale = controller.transform.lossyScale.x;
        BaseFoundation foundation = controller.GetComponent<BaseFoundation>();
        if (position.zoneFollowsWall && foundation != null)
        {
            Vector2 c = foundation.FlakLayout.centre;
            return ComputeCurved(slot, position, length, breadth, baseScale, controller.transform.TransformPoint(new Vector3(c.x, 0f, c.y)));
        }

        return Compute(slot, position, length, breadth, baseScale);
    }

    /// <summary>
    /// The healing zones of every crane standing on <paramref name="controller"/> (appended to <paramref name="zones"/>).
    /// Returns the number added; 0 without cranes, without a foundation or without a layout entry.
    /// </summary>
    public static int Collect(BaseController controller, List<Zone> zones, RepairCraneSettings settings = null, RepairCraneLayout layout = null)
    {
        if (controller == null || zones == null) return 0;
        BaseFoundation foundation = controller.GetComponent<BaseFoundation>();
        if (foundation == null) return 0;
        if (layout == null || settings == null)
        {
            ConstructionSettings cs = ConstructionSettings.Load();
            if (layout == null && cs != null) layout = cs.RepairCraneLayout;
            if (settings == null && cs != null) settings = cs.RepairCraneSettings;
        }

        RepairCraneLayout.Entry entry = layout != null ? layout.ForBaseType(foundation.BaseType) : null;
        if (entry == null) return 0;
        int added = 0;
        foreach (BuildingSlot slot in BuildingUpgrades.FindSlots(controller, BuildingType.RepairCrane))
        {
            if (slot == null || !slot.IsOccupied || !entry.TryGet(slot.SlotId, out RepairCraneLayout.Position position)) continue;
            zones.Add(ComputeFor(controller, slot, position, settings));
            added++;
        }

        return added;
    }

    // ------------------------------------------------------------------ per-base cache (Task 2 fix, 2026-12-03)
    // Healing sessions and the automatic entry scan ask "is this point in a zone?" and "what is the crane level?" many
    // times per second. Collecting slots allocates, so each base keeps its zones and crane level until a slot occupant
    // changes anywhere (BuildingSlot.OccupancyVersion), the base moves, or the zone settings change.

    private sealed class CacheEntry
    {
        public int version = int.MinValue;
        public Vector3 position;
        public Quaternion rotation;
        public Vector3 scale;
        public float tile, length, breadth;
        public int level;
        public readonly List<Zone> zones = new List<Zone>(3);
    }

    private static readonly Dictionary<BaseController, CacheEntry> Cache = new Dictionary<BaseController, CacheEntry>();
    private static readonly List<BaseController> DeadKeys = new List<BaseController>();

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetForPlaySession() => Cache.Clear();

    /// <summary>Drops every cached zone (tests, settings edits).</summary>
    public static void InvalidateCache() => Cache.Clear();

    private static CacheEntry Cached(BaseController controller)
    {
        if (!Cache.TryGetValue(controller, out CacheEntry e))
        {
            if (Cache.Count >= 64) PruneDestroyed();
            e = new CacheEntry();
            Cache[controller] = e;
        }

        Transform t = controller.transform;
        ConstructionSettings cs = ConstructionSettings.Load();
        RepairCraneSettings settings = cs != null ? cs.RepairCraneSettings : null;
        float tile = RepairCraneSettings.TileSize(settings), length = RepairCraneSettings.LengthTiles(settings), breadth = RepairCraneSettings.BreadthTiles(settings);
        if (e.version == BuildingSlot.OccupancyVersion && e.position == t.position && e.rotation == t.rotation && e.scale == t.lossyScale &&
            e.tile == tile && e.length == length && e.breadth == breadth)
            return e;

        e.version = BuildingSlot.OccupancyVersion;
        e.position = t.position; e.rotation = t.rotation; e.scale = t.lossyScale;
        e.tile = tile; e.length = length; e.breadth = breadth;
        e.level = BuildingUpgrades.CurrentLevel(controller, BuildingType.RepairCrane);
        e.zones.Clear();
        if (e.level > BuildingUpgradeRules.NotBuiltLevel) Collect(controller, e.zones, settings);
        return e;
    }

    private static void PruneDestroyed()
    {
        DeadKeys.Clear();
        foreach (KeyValuePair<BaseController, CacheEntry> kv in Cache) if (kv.Key == null) DeadKeys.Add(kv.Key);
        foreach (BaseController k in DeadKeys) Cache.Remove(k);
        DeadKeys.Clear();
    }

    /// <summary>The base's Repair Crane level (0 = none), cached until a building changes.</summary>
    public static int CraneLevel(BaseController controller) =>
        controller != null ? Cached(controller).level : BuildingUpgradeRules.NotBuiltLevel;

    /// <summary>The base's standing crane zones, cached (read only; do not modify).</summary>
    public static IReadOnlyList<Zone> ZonesOf(BaseController controller) =>
        controller != null ? Cached(controller).zones : (IReadOnlyList<Zone>)System.Array.Empty<Zone>();

    /// <summary>True when <paramref name="world"/> lies in a healing zone of one of the base's standing cranes.</summary>
    public static bool IsInAnyZone(BaseController controller, Vector3 world)
    {
        if (controller == null) return false;
        List<Zone> zones = Cached(controller).zones;
        for (int i = 0; i < zones.Count; i++)
        {
            if (zones[i].Contains(world)) return true;
        }

        return false;
    }

    private static Vector3 Flat(Vector3 v)
    {
        v.y = 0f;
        return v.sqrMagnitude > 1e-12f ? v.normalized : Vector3.forward;
    }
}
