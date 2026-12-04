using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// What ground troops need to know about the world, without NavMesh or per-frame scene searches:
///   - terrain height and normal through the SAME WorldTerrainQueryProvider BaseSpawner and Flak grounding use;
///   - water: every RiverGenerator route (world space) and its width;
///   - rail corridors: every RailGenerator route and its corridor half width;
///   - solid obstacles: each base's footprint (its Flak ring) and each Naval / Rail hangar, as circles.
/// Routes and obstacles are cached and rebuilt only when the world changes (route counts, base set).
/// Polylines are bucketed in an XZ grid, so a point query visits a handful of segments.
/// </summary>
public static class GroundNavigation
{
    public struct Circle
    {
        public Vector2 centre;
        public float radius;
        public BaseController owner; // base the obstacle belongs to (footprint or hangar)
        /// <summary>True for the base's own footprint circle (false for a hangar).</summary>
        public bool footprint;
    }

    /// <summary>
    /// TEST HOOK: a flat world for edit-mode tests (no terrain provider there). Inside <see cref="bounds"/> the ground
    /// is at <see cref="height"/> with an up normal; outside it no ground answers (the map boundary). Optional water
    /// rectangles stand in for rivers. Null in the game.
    /// </summary>
    public sealed class TestWorldOverride
    {
        public float height;
        public Rect bounds = new Rect(-1000f, -1000f, 2000f, 2000f);
        public readonly List<Rect> water = new List<Rect>();
        public readonly List<Rect> rails = new List<Rect>();
    }

    public static TestWorldOverride TestWorld;

    private static int worldVersion;
    private static int obstacleHash;

    /// <summary>
    /// Changes whenever the static world that troop paths depend on changes (river / rail routes, the base and hangar
    /// obstacle set, the test world). Formation caches compare it to know when to re-validate.
    /// </summary>
    public static int WorldVersion
    {
        get
        {
            EnsureRoutes();
            _ = Obstacles;
            return worldVersion;
        }
    }

    private sealed class PolylineIndex
    {
        private const float Cell = 16f;
        private readonly List<Vector2> a = new List<Vector2>();
        private readonly List<Vector2> b = new List<Vector2>();
        private readonly List<float> halfWidth = new List<float>();
        private readonly Dictionary<long, List<int>> grid = new Dictionary<long, List<int>>();

        public int SegmentCount => a.Count;

        public void Clear()
        {
            a.Clear(); b.Clear(); halfWidth.Clear(); grid.Clear();
        }

        public void Add(IReadOnlyList<Vector3> route, float width)
        {
            if (route == null) return;
            for (int i = 0; i + 1 < route.Count; i++)
            {
                Vector2 p = new Vector2(route[i].x, route[i].z), q = new Vector2(route[i + 1].x, route[i + 1].z);
                int index = a.Count;
                a.Add(p); b.Add(q); halfWidth.Add(width);
                float r = width + 2f;
                int x0 = C(Mathf.Min(p.x, q.x) - r), x1 = C(Mathf.Max(p.x, q.x) + r);
                int z0 = C(Mathf.Min(p.y, q.y) - r), z1 = C(Mathf.Max(p.y, q.y) + r);
                for (int x = x0; x <= x1; x++)
                for (int z = z0; z <= z1; z++)
                {
                    long k = ((long)x << 32) ^ (uint)z;
                    if (!grid.TryGetValue(k, out List<int> list)) grid.Add(k, list = new List<int>(4));
                    list.Add(index);
                }
            }
        }

        /// <summary>True when (x, z) is within a segment's half width + margin.</summary>
        public bool Contains(float x, float z, float margin)
        {
            if (!grid.TryGetValue(((long)C(x) << 32) ^ (uint)C(z), out List<int> list)) return false;
            Vector2 p = new Vector2(x, z);
            for (int i = 0; i < list.Count; i++)
            {
                int s = list[i];
                float limit = halfWidth[s] + margin;
                if (SqrDistanceToSegment(p, a[s], b[s]) <= limit * limit) return true;
            }

            return false;
        }

        private static int C(float v) => Mathf.FloorToInt(v / Cell);
    }

    private static readonly PolylineIndex water = new PolylineIndex();
    private static readonly PolylineIndex rails = new PolylineIndex();
    private static readonly List<Circle> circles = new List<Circle>(64);
    private static int routeSignature = int.MinValue;
    private static bool obstaclesDirty = true;
    private static float obstaclesBuiltAt = float.NegativeInfinity;
    private static int obstaclesRegistryCount = -1;
    private static float nextProviderSearch;
    private static WorldTerrainQueryProvider provider;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetForPlaySession() => Invalidate();

    /// <summary>Forgets every cache (new world, tests).</summary>
    public static void Invalidate()
    {
        worldVersion++;
        water.Clear();
        rails.Clear();
        circles.Clear();
        routeSignature = int.MinValue;
        obstaclesDirty = true;
        provider = null;
        nextProviderSearch = 0f;
        nextGeneratorSearch = float.NegativeInfinity;
    }

    /// <summary>Marks the base obstacle set stale (bases added, removed or regenerated).</summary>
    public static void InvalidateObstacles() => obstaclesDirty = true;

    // ------------------------------------------------------------------ terrain

    /// <summary>Terrain height and normal at (x, z). False (height = input y, normal = up) when no terrain answers.</summary>
    public static bool TrySampleGround(Vector3 world, out float height, out Vector3 normal)
    {
        if (TestWorld != null)
        {
            normal = Vector3.up;
            height = TestWorld.bounds.Contains(new Vector2(world.x, world.z)) ? TestWorld.height : world.y;
            return TestWorld.bounds.Contains(new Vector2(world.x, world.z));
        }

        WorldTerrainQueryProvider p = Provider();
        if (p != null && p.TryGetHeightAndNormal(world, 50f, out height, out normal)) return true;
        height = world.y;
        normal = Vector3.up;
        return false;
    }

    private static WorldTerrainQueryProvider Provider()
    {
        if (provider != null && provider.IsReady) return provider;
        float now = Time.realtimeSinceStartup;
        if (provider == null && now < nextProviderSearch) return null;
        nextProviderSearch = now + 1f; // never search the scene more than once a second
        provider = Object.FindAnyObjectByType<WorldTerrainQueryProvider>();
        return provider != null && provider.IsReady ? provider : null;
    }

    // ------------------------------------------------------------------ water / rails

    public static bool IsWater(Vector3 world, float margin)
    {
        EnsureRoutes();
        if (TestWorld != null && InAny(TestWorld.water, world, margin)) return true;
        return water.Contains(world.x, world.z, margin);
    }

    public static bool IsRail(Vector3 world, float margin)
    {
        EnsureRoutes();
        if (TestWorld != null && InAny(TestWorld.rails, world, margin)) return true;
        return rails.Contains(world.x, world.z, margin);
    }

    private static bool InAny(List<Rect> rects, Vector3 p, float margin)
    {
        for (int i = 0; i < rects.Count; i++)
        {
            Rect r = rects[i];
            if (p.x >= r.xMin - margin && p.x <= r.xMax + margin && p.z >= r.yMin - margin && p.z <= r.yMax + margin) return true;
        }

        return false;
    }

    private static RiverGenerator[] rivers = new RiverGenerator[0];
    private static RailGenerator[] railGens = new RailGenerator[0];
    private static float nextGeneratorSearch = float.NegativeInfinity;

    private static void EnsureRoutes()
    {
        float now = Time.realtimeSinceStartup;
        if (now >= nextGeneratorSearch || now < nextGeneratorSearch - 10f)
        {
            // The generator set changes only with the world; look for it at most every 2 seconds.
            nextGeneratorSearch = now + 2f;
            rivers = Object.FindObjectsByType<RiverGenerator>(FindObjectsInactive.Exclude);
            railGens = Object.FindObjectsByType<RailGenerator>(FindObjectsInactive.Exclude);
        }

        int signature = 17;
        foreach (RiverGenerator r in rivers) if (r != null) signature = Sign(signature, r.GeneratedRoute, r.RiverWidth);
        foreach (RailGenerator r in railGens) if (r != null) signature = Sign(signature, r.GeneratedRoute, r.RailCorridorHalfWidth);
        if (signature == routeSignature) return;
        routeSignature = signature;
        worldVersion++;
        water.Clear();
        rails.Clear();
        foreach (RiverGenerator r in rivers) if (r != null) water.Add(r.GeneratedRoute, r.RiverWidth * 0.5f);
        foreach (RailGenerator r in railGens) if (r != null) rails.Add(r.GeneratedRoute, r.RailCorridorHalfWidth);
    }

    private static int Sign(int h, IReadOnlyList<Vector3> route, float width)
    {
        unchecked
        {
            int count = route != null ? route.Count : 0;
            h = h * 31 + count;
            h = h * 31 + width.GetHashCode();
            if (count > 0) h = h * 31 + route[0].GetHashCode() * 7 + route[count - 1].GetHashCode();
            return h;
        }
    }

    // ------------------------------------------------------------------ solid obstacles

    /// <summary>Base footprints (Flak ring) and Naval / Rail hangars as XZ circles.</summary>
    public static IReadOnlyList<Circle> Obstacles
    {
        get
        {
            float now = Time.realtimeSinceStartup;
            if (obstaclesDirty || BaseRegistry.Count != obstaclesRegistryCount || now > obstaclesBuiltAt + 5f || now < obstaclesBuiltAt)
            {
                RebuildObstacles();
                obstaclesBuiltAt = now;
                obstaclesRegistryCount = BaseRegistry.Count;
            }

            return circles;
        }
    }

    /// <summary>Radius of a base's solid footprint in world units: its Flak ring (both rows + the Flak footprint).</summary>
    public static float BaseFootprintRadius(BaseController controller)
    {
        if (controller == null) return 0f;
        float scale = Mathf.Abs(controller.transform.lossyScale.x);
        BaseFoundation f = controller.GetComponent<BaseFoundation>();
        if (f == null) return 0.6f * scale;
        FlakArcLayout.Parameters p = f.FlakLayout;
        float local = p.innerRadius + p.rowSeparation + Mathf.Max(p.flakHalfExtent, 0.025f) * 1.25f;
        return (local > 0.3f ? local : 0.6f) * scale;
    }

    private static void RebuildObstacles()
    {
        obstaclesDirty = false;
        circles.Clear();
        foreach (BaseController c in Object.FindObjectsByType<BaseController>(FindObjectsInactive.Exclude))
        {
            Transform root = c.transform;
            Vector3 centre = root.position;
            BaseFoundation f = c.GetComponent<BaseFoundation>();
            if (f != null) centre = root.TransformPoint(new Vector3(f.FlakLayout.centre.x, 0f, f.FlakLayout.centre.y));
            circles.Add(new Circle { centre = new Vector2(centre.x, centre.z), radius = BaseFootprintRadius(c), owner = c, footprint = true });

            // Naval / Rail hangars are siblings of the main base under its GeneratedBase_ root.
            Transform generated = root.parent;
            if (generated == null || generated.GetComponent<BaseSpawner>() != null) continue;
            foreach (Transform child in generated)
            {
                if (child == root || !child.name.Contains("Hangar")) continue;
                bool any = false;
                Bounds bounds = default;
                foreach (Renderer r in child.GetComponentsInChildren<Renderer>())
                {
                    if (!any) { bounds = r.bounds; any = true; }
                    else bounds.Encapsulate(r.bounds);
                }

                if (!any) continue;
                circles.Add(new Circle
                {
                    centre = new Vector2(bounds.center.x, bounds.center.z),
                    radius = Mathf.Max(bounds.extents.x, bounds.extents.z),
                    owner = c,
                });
            }
        }

        int hash = 17;
        unchecked
        {
            for (int i = 0; i < circles.Count; i++)
                hash = (hash * 31 + circles[i].centre.GetHashCode()) * 31 + circles[i].radius.GetHashCode();
        }

        if (hash != obstacleHash)
        {
            obstacleHash = hash;
            worldVersion++;
        }
    }

    /// <summary>True when a disc of <paramref name="radius"/> at (x, z) overlaps an obstacle circle.</summary>
    public static bool HitsObstacle(Vector3 world, float radius, float margin)
    {
        IReadOnlyList<Circle> list = Obstacles;
        Vector2 p = new Vector2(world.x, world.z);
        for (int i = 0; i < list.Count; i++)
        {
            float r = list[i].radius + radius + margin;
            if ((list[i].centre - p).sqrMagnitude < r * r) return true;
        }

        return false;
    }

    /// <summary>
    /// True when a unit of <paramref name="radius"/> can drive straight from <paramref name="from"/> to <paramref name="to"/>:
    /// no obstacle circle crossed (circles containing the start are ignored, so a unit can always leave one), no
    /// water and no rail corridor along the way.
    /// </summary>
    public static bool IsSegmentClear(Vector3 from, Vector3 to, float radius, UnitDeploymentSettings s) =>
        IsSegmentClear(from, to, radius, s, null);

    /// <summary>
    /// As above; the footprint circle of <paramref name="ignoreFootprintOf"/> is skipped (a base's own troops leave
    /// it through its entrance, and the circle is a coarse stand-in that reaches past the gate). Its hangars still count.
    /// </summary>
    public static bool IsSegmentClear(Vector3 from, Vector3 to, float radius, UnitDeploymentSettings s, BaseController ignoreFootprintOf)
    {
        Vector2 a = new Vector2(from.x, from.z), b = new Vector2(to.x, to.z);
        IReadOnlyList<Circle> list = Obstacles;
        for (int i = 0; i < list.Count; i++)
        {
            if (ignoreFootprintOf != null && list[i].footprint && list[i].owner == ignoreFootprintOf) continue;
            float r = list[i].radius + radius + s.obstacleMargin;
            if ((list[i].centre - a).sqrMagnitude < r * r) continue; // starting inside: leaving is allowed
            if (SqrDistanceToSegment(list[i].centre, a, b) < r * r) return false;
        }

        float length = Vector2.Distance(a, b);
        int steps = Mathf.Max(1, Mathf.CeilToInt(length / Mathf.Max(0.05f, s.pathSampleStep)));
        for (int k = 0; k <= steps; k++)
        {
            Vector3 p = Vector3.Lerp(from, to, k / (float)steps);
            if (IsWater(p, radius + s.waterMargin) || IsRail(p, radius + s.railMargin)) return false;
        }

        return true;
    }

    /// <summary>
    /// Straight-line route around base footprints for a player move order: returns the waypoints (destination last).
    /// Each crossed footprint adds one detour point beside it; a destination inside a footprint is moved to its edge.
    /// Computed once per order (no per-frame pathfinding).
    /// </summary>
    public static void PlanRoute(Vector3 from, Vector3 to, float radius, List<Vector3> waypoints)
    {
        waypoints.Clear();
        IReadOnlyList<Circle> list = Obstacles;
        Vector2 dest = new Vector2(to.x, to.z);
        Vector2 start = new Vector2(from.x, from.z);
        for (int i = 0; i < list.Count; i++)
        {
            float r = list[i].radius + radius;
            Vector2 d = dest - list[i].centre;
            if (d.sqrMagnitude < r * r && (start - list[i].centre).sqrMagnitude >= r * r)
                dest = list[i].centre + (d.sqrMagnitude > 1e-6f ? d.normalized : Vector2.up) * (r + 0.05f);
        }

        Vector2 current = start;
        for (int guard = 0; guard < 8; guard++)
        {
            int hit = -1;
            float best = float.MaxValue;
            for (int i = 0; i < list.Count; i++)
            {
                float r = list[i].radius + radius;
                if ((list[i].centre - current).sqrMagnitude < r * r) continue;
                if (SqrDistanceToSegment(list[i].centre, current, dest) >= r * r) continue;
                float along = Vector2.Dot(list[i].centre - current, (dest - current).normalized);
                if (along < best) { best = along; hit = i; }
            }

            if (hit < 0) break;
            Circle c = list[hit];
            Vector2 dir = (dest - current).normalized;
            Vector2 side = new Vector2(-dir.y, dir.x);
            float s = Vector2.Dot(current - c.centre, side) >= 0f ? 1f : -1f;
            float detour = (c.radius + radius) * 1.2f;
            Vector2 p = c.centre + side * (s * detour);
            waypoints.Add(new Vector3(p.x, to.y, p.y));
            current = p;
        }

        waypoints.Add(new Vector3(dest.x, to.y, dest.y));
    }

    public static float SqrDistanceToSegment(Vector2 p, Vector2 a, Vector2 b)
    {
        Vector2 ab = b - a;
        float len2 = ab.sqrMagnitude;
        float t = len2 > 1e-9f ? Mathf.Clamp01(Vector2.Dot(p - a, ab) / len2) : 0f;
        return (a + ab * t - p).sqrMagnitude;
    }
}
