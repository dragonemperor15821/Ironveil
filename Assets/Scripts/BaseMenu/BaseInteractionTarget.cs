using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Base Management Menu (Phase 1A): marks one generated main base as an
/// interaction target. Added at runtime by BaseMenuBootstrap, next to the
/// base's BaseController; never placed on hangars.
///
/// Holds the BaseContext, keeps the base registered in BaseRegistry while
/// enabled, and provides world-space bounds built only from the main base's
/// own renderers. For Naval/Rail bases the hangar is a sibling of the main
/// base (both under the GeneratedBase_* root), so it is excluded by
/// construction. No colliders are added and no transform or renderer is
/// modified. No Update loop.
/// </summary>
[DisallowMultipleComponent]
[AddComponentMenu("")]
public sealed class BaseInteractionTarget : MonoBehaviour
{
    private static readonly List<Renderer> rendererBuffer = new List<Renderer>(64);

    private Renderer[] renderers = new Renderer[0];
    private Bounds cachedBounds;
    private bool hasBounds;

    // Phase 1B: oriented box of the same main-base renderers, in this base's
    // local frame. The world AABB of a rotated base can swallow its sibling
    // hangar; the oriented box follows the base's yaw and does not.
    private Bounds cachedLocalBounds;
    private Matrix4x4 cachedWorldToLocal = Matrix4x4.identity;
    private Matrix4x4 cachedLocalToWorld = Matrix4x4.identity;

    // Refinement phase 2 (2026-12-02): menu activation region. The oriented box above covers the whole main base
    // (Flak arcs, outer walls, wall installations, Repair Cranes), so the menu opened while the pointer was still over
    // the perimeter defences. Picking now uses a dedicated region in the base-root XZ plane built from the foundation's
    // own slots: the convex hull of the central building slots (Base Command, Military Central, Power Plant, Factory /
    // Refinery, Military Office, Group Extension, Resource Optimiser) plus the entrance strip (the Flak layout's front
    // clear zone, from the base centre to the front limit). Both are extruded vertically over the base's height.
    // Bases without a foundation keep the oriented box.
    private readonly List<Vector2[]> activationPolygons = new List<Vector2[]>(2);
    private float activationMinY;
    private float activationMaxY;
    private bool subscribedToPlacement;

    /// <summary>Lowest top of the activation prism, in base-root units (a level-1 building is about 0.1 tall).</summary>
    public const float MinimumActivationHeight = 0.15f;

    /// <summary>
    /// Height of the ground-level part of the region (base-root units): the hull floor (roads and squares between the
    /// central buildings) and the entrance strip. Open ground stays low, so a ray aimed at a Flak or wall just outside
    /// never clips a tall invisible volume above empty ground; the central buildings themselves get prisms of their own
    /// height (<see cref="BuildingPrismCount"/>).
    /// </summary>
    public const float EntranceActivationHeight = 0.03f;

    // Full-height prisms over each central building's reserved footprint (base-root XZ rectangle + rendered top).
    private readonly List<Vector2[]> buildingPrisms = new List<Vector2[]>(8);
    private readonly List<float> buildingTops = new List<float>(8);

    /// <summary>Number of standing central buildings with a full-height prism.</summary>
    public int BuildingPrismCount => buildingPrisms.Count;

    // Perimeter positions (Flak, wall installations, Repair Cranes) block the pick: a ray that meets one of them before
    // the activation region is over that defence, not over the central base. Footprint up to max(model top, nominal).
    private readonly List<Vector2[]> perimeterPrisms = new List<Vector2[]>(40);
    private readonly List<float> perimeterTops = new List<float>(40);

    /// <summary>Nominal blocking height of an empty perimeter position (base-root units; a Flak is ~0.05 tall).</summary>
    public const float PerimeterBlockHeight = 0.06f;

    /// <summary>Number of perimeter positions that block the menu pick.</summary>
    public int PerimeterBlockerCount => perimeterPrisms.Count;

    public BaseContext Context { get; private set; }

    /// <summary>True when the menu activation region was built from the foundation (otherwise the oriented box is used).</summary>
    public bool HasActivationRegion => ActivationPolygons.Count > 0;

    /// <summary>Convex activation polygons in base-root XZ (counter-clockwise). Empty without a foundation.</summary>
    public IReadOnlyList<Vector2[]> ActivationPolygons
    {
        get
        {
            if (!hasBounds) RecalculateBounds();
            return activationPolygons;
        }
    }

    /// <summary>Activation prism height range in base-root units.</summary>
    public Vector2 ActivationHeightRange => new Vector2(activationMinY, activationMaxY);

    public string BaseId => Context != null ? Context.BaseId : string.Empty;

    /// <summary>Number of main-base renderers contributing to the bounds.</summary>
    public int RendererCount => renderers.Length;

    /// <summary>
    /// Binds this target to the base's identity components and registers it.
    /// Safe to call again (e.g. after regeneration); rebinding refreshes the
    /// context and renderer cache.
    /// </summary>
    public bool Bind(BaseController controller, BaseLevelInfo levelInfo)
    {
        if (controller == null || controller.gameObject != gameObject)
        {
            Debug.LogWarning("BaseInteractionTarget: must sit on the base's BaseController object.", this);
            return false;
        }

        if (Context != null && Context.BaseId != controller.BaseId)
        {
            BaseRegistry.Unregister(this);
        }

        Context = new BaseContext(controller, levelInfo);
        CacheRenderers();
        RecalculateBounds();
        SubscribeToPlacement();

        // OnEnable does not run for components added in edit mode, so register
        // directly whenever the object is live.
        return isActiveAndEnabled && BaseRegistry.Register(this);
    }

    /// <summary>
    /// World-space bounds of the main base's rendered geometry (hangars and
    /// any other sibling objects excluded). Cached; bases are static.
    /// </summary>
    public bool TryGetWorldBounds(out Bounds bounds)
    {
        if (!hasBounds)
        {
            RecalculateBounds();
        }

        bounds = cachedBounds;
        return hasBounds;
    }

    /// <summary>Rebuilds the cached bounds from the current renderer state.</summary>
    public void RecalculateBounds()
    {
        hasBounds = false;
        for (int i = 0; i < renderers.Length; i++)
        {
            Renderer r = renderers[i];
            if (r == null || !r.enabled || !r.gameObject.activeInHierarchy)
            {
                continue;
            }

            if (hasBounds)
            {
                cachedBounds.Encapsulate(r.bounds);
            }
            else
            {
                cachedBounds = r.bounds;
                hasBounds = true;
            }
        }

        if (!hasBounds)
        {
            cachedBounds = new Bounds(transform.position, Vector3.zero);
        }

        RecalculateLocalBounds();
        RecalculateActivationRegion();
    }

    /// <summary>
    /// Ray test for hover picking (menu activation): cheap world-AABB rejection first, then the activation region
    /// (central buildings + entrance; see <see cref="BuildActivationPolygons"/>), or the oriented main-base box for a
    /// base without a foundation. Returns the world-space distance from the ray origin to the entry point.
    /// Allocation-free.
    /// </summary>
    public bool IntersectRay(Ray worldRay, out float distance)
    {
        distance = 0f;
        if (!TryGetWorldBounds(out Bounds world) || !world.IntersectRay(worldRay))
        {
            return false;
        }

        if (activationPolygons.Count == 0)
        {
            return IntersectRayFootprint(worldRay, out distance);
        }

        Vector3 localOrigin = cachedWorldToLocal.MultiplyPoint3x4(worldRay.origin);
        Vector3 localDirection = cachedWorldToLocal.MultiplyVector(worldRay.direction);
        float best = float.PositiveInfinity;
        for (int i = 0; i < activationPolygons.Count; i++)
        {
            if (RayEntersPrism(localOrigin, localDirection, activationPolygons[i], activationMinY, EntranceActivationHeight, out float t) && t < best)
            {
                best = t;
            }
        }

        for (int i = 0; i < buildingPrisms.Count; i++)
        {
            if (RayEntersPrism(localOrigin, localDirection, buildingPrisms[i], activationMinY, buildingTops[i], out float t) && t < best)
            {
                best = t;
            }
        }

        if (float.IsPositiveInfinity(best))
        {
            return false;
        }

        // The pointer is over a Flak / wall installation / crane position in front of the region: not the central base.
        for (int i = 0; i < perimeterPrisms.Count; i++)
        {
            if (RayEntersPrism(localOrigin, localDirection, perimeterPrisms[i], activationMinY, perimeterTops[i], out float t) && t <= best)
            {
                return false;
            }
        }

        Vector3 worldHit = cachedLocalToWorld.MultiplyPoint3x4(localOrigin + localDirection * best);
        distance = Vector3.Dot(worldHit - worldRay.origin, worldRay.direction);
        return true;
    }

    /// <summary>True when the base-root XZ point lies in the activation region (any height).</summary>
    public bool ActivationRegionContains(Vector2 baseLocalXZ)
    {
        IReadOnlyList<Vector2[]> polygons = ActivationPolygons;
        for (int i = 0; i < polygons.Count; i++)
        {
            if (ConvexContains(polygons[i], baseLocalXZ)) return true;
        }

        return false;
    }

    /// <summary>
    /// The whole main base (the pre-refinement hover volume): world AABB, then the oriented box of every main-base
    /// renderer. The menu uses it only to stay open while the pointer moves from the selected base to its menu;
    /// it never opens a menu.
    /// </summary>
    public bool IntersectRayFootprint(Ray worldRay, out float distance)
    {
        distance = 0f;
        if (!TryGetWorldBounds(out Bounds world) || !world.IntersectRay(worldRay))
        {
            return false;
        }

        Vector3 localOrigin = cachedWorldToLocal.MultiplyPoint3x4(worldRay.origin);
        Vector3 localDirection = cachedWorldToLocal.MultiplyVector(worldRay.direction);
        Ray localRay = new Ray(localOrigin, localDirection);
        if (!cachedLocalBounds.IntersectRay(localRay, out float localDistance))
        {
            return false;
        }

        Vector3 worldHit = cachedLocalToWorld.MultiplyPoint3x4(localRay.GetPoint(localDistance));
        distance = Vector3.Dot(worldHit - worldRay.origin, worldRay.direction);
        return true;
    }

    private void RecalculateLocalBounds()
    {
        cachedWorldToLocal = transform.worldToLocalMatrix;
        cachedLocalToWorld = transform.localToWorldMatrix;
        bool any = false;
        for (int i = 0; i < renderers.Length; i++)
        {
            Renderer r = renderers[i];
            if (r == null || !r.enabled || !r.gameObject.activeInHierarchy)
            {
                continue;
            }

            // Mesh-space bounds when available (tight); otherwise the
            // renderer's world AABB re-expressed in the base frame.
            Matrix4x4 toBase;
            Bounds source;
            MeshFilter filter = r is MeshRenderer ? r.GetComponent<MeshFilter>() : null;
            if (filter != null && filter.sharedMesh != null)
            {
                source = filter.sharedMesh.bounds;
                toBase = cachedWorldToLocal * r.transform.localToWorldMatrix;
            }
            else
            {
                source = r.bounds;
                toBase = cachedWorldToLocal;
            }

            Vector3 c = source.center;
            Vector3 e = source.extents;
            for (int k = 0; k < 8; k++)
            {
                Vector3 corner = toBase.MultiplyPoint3x4(new Vector3(
                    c.x + ((k & 1) == 0 ? -e.x : e.x),
                    c.y + ((k & 2) == 0 ? -e.y : e.y),
                    c.z + ((k & 4) == 0 ? -e.z : e.z)));
                if (any)
                {
                    cachedLocalBounds.Encapsulate(corner);
                }
                else
                {
                    cachedLocalBounds = new Bounds(corner, Vector3.zero);
                    any = true;
                }
            }
        }

        if (!any)
        {
            cachedLocalBounds = new Bounds(Vector3.zero, Vector3.zero);
        }
    }

    private void RecalculateActivationRegion()
    {
        if (!BuildActivationPolygons(transform, activationPolygons))
        {
            activationPolygons.Clear();
            return;
        }

        // Vertical extent: the base's rendered height (buildings included), never thinner than a nominal building.
        activationMinY = Mathf.Min(0f, cachedLocalBounds.min.y) - 0.01f;
        activationMaxY = Mathf.Max(cachedLocalBounds.max.y, MinimumActivationHeight);

        // One prism per standing central building (its reserved footprint up to its rendered top), and one blocking prism
        // per perimeter position.
        buildingPrisms.Clear();
        buildingTops.Clear();
        perimeterPrisms.Clear();
        perimeterTops.Clear();
        Quaternion inverseRoot = Quaternion.Inverse(transform.rotation);
        foreach (BuildingSlot slot in GetComponentsInChildren<BuildingSlot>(true))
        {
            bool central = IsCentralSlot(slot);
            if (central && slot.Occupant == null) continue;
            float top = central ? float.NegativeInfinity : PerimeterBlockHeight;
            if (slot.Occupant != null)
            foreach (Renderer r in slot.Occupant.GetComponentsInChildren<Renderer>(true))
            {
                if (!IsGeometry(r) || !r.enabled || !r.gameObject.activeInHierarchy) continue;
                Bounds b = r.bounds;
                for (int k = 0; k < 4; k++)
                {
                    Vector3 corner = new Vector3((k & 1) == 0 ? b.min.x : b.max.x, b.max.y, (k & 2) == 0 ? b.min.z : b.max.z);
                    top = Mathf.Max(top, cachedWorldToLocal.MultiplyPoint3x4(corner).y);
                }
            }

            if (!central && slot.GroundOnTerrain) top = Mathf.Max(top, PerimeterBlockHeight); // terrain may sit a little higher

            if (float.IsNegativeInfinity(top)) continue;
            Vector3 centre = transform.InverseTransformPoint(slot.transform.position);
            Quaternion relative = inverseRoot * slot.transform.rotation;
            Vector2 half = slot.ReservedFootprint * 0.5f;
            var rect = new List<Vector2>(4);
            for (int k = 0; k < 4; k++)
            {
                Vector3 c = centre + relative * new Vector3((k & 1) == 0 ? -half.x : half.x, 0f, (k & 2) == 0 ? -half.y : half.y);
                rect.Add(new Vector2(c.x, c.z));
            }

            if (central)
            {
                buildingPrisms.Add(ConvexHull(rect));
                buildingTops.Add(Mathf.Max(top, EntranceActivationHeight));
            }
            else
            {
                perimeterPrisms.Add(ConvexHull(rect));
                perimeterTops.Add(top);
            }
        }
    }

    /// <summary>
    /// True for a slot of the central building area. Flak positions, the paired wall installations (Jammer Tower,
    /// Sight Tower, Detector) and the Repair Cranes stand on the perimeter and are excluded.
    /// </summary>
    public static bool IsCentralSlot(BuildingSlot slot)
    {
        if (slot == null || slot.AcceptedTypes == null || slot.AcceptedTypes.Length == 0) return false;
        foreach (BuildingType type in slot.AcceptedTypes)
        {
            if (type == BuildingType.Flak || BuildingUpgradeRules.IsGroupInstallation(type)) return false;
        }

        return true;
    }

    /// <summary>
    /// Builds the menu activation polygons of a foundation base in its root XZ plane (base-root units): the convex
    /// hull of every central slot's reserved footprint, and the entrance strip (half-width = the Flak layout's
    /// front clear zone, from the base centre to its front limit). False when the root has no foundation or no
    /// central slots. Works for every base variant because it reads that variant's own slots.
    /// </summary>
    public static bool BuildActivationPolygons(Transform root, List<Vector2[]> output)
    {
        output.Clear();
        if (root == null) return false;
        BaseFoundation foundation = root.GetComponent<BaseFoundation>();
        if (foundation == null) return false;

        var corners = new List<Vector2>(64);
        Quaternion inverseRoot = Quaternion.Inverse(root.rotation);
        foreach (BuildingSlot slot in root.GetComponentsInChildren<BuildingSlot>(true))
        {
            if (!IsCentralSlot(slot)) continue;
            Vector3 centre = root.InverseTransformPoint(slot.transform.position);
            Quaternion relative = inverseRoot * slot.transform.rotation;
            Vector2 half = slot.ReservedFootprint * 0.5f;
            for (int k = 0; k < 4; k++)
            {
                Vector3 corner = centre + relative * new Vector3((k & 1) == 0 ? -half.x : half.x, 0f, (k & 2) == 0 ? -half.y : half.y);
                corners.Add(new Vector2(corner.x, corner.z));
            }
        }

        if (corners.Count < 3) return false;
        output.Add(ConvexHull(corners));

        FlakArcLayout.Parameters layout = foundation.FlakLayout;
        float halfWidth = layout.clearHalfWidth > 0f ? layout.clearHalfWidth : 0.145f;
        float front = layout.frontLimitZ > 0f ? layout.frontLimitZ : 0.5f;
        float cx = layout.centre.x;
        output.Add(new[]
        {
            new Vector2(cx - halfWidth, layout.centre.y), new Vector2(cx + halfWidth, layout.centre.y),
            new Vector2(cx + halfWidth, front), new Vector2(cx - halfWidth, front),
        });
        return true;
    }

    /// <summary>Convex hull (Andrew's monotone chain), counter-clockwise, no collinear points.</summary>
    public static Vector2[] ConvexHull(List<Vector2> points)
    {
        var sorted = new List<Vector2>(points);
        sorted.Sort((a, b) => a.x != b.x ? a.x.CompareTo(b.x) : a.y.CompareTo(b.y));
        var hull = new Vector2[sorted.Count * 2];
        int k = 0;
        for (int i = 0; i < sorted.Count; i++)
        {
            while (k >= 2 && Cross(hull[k - 2], hull[k - 1], sorted[i]) <= 0f) k--;
            hull[k++] = sorted[i];
        }

        for (int i = sorted.Count - 2, lower = k + 1; i >= 0; i--)
        {
            while (k >= lower && Cross(hull[k - 2], hull[k - 1], sorted[i]) <= 0f) k--;
            hull[k++] = sorted[i];
        }

        var result = new Vector2[Mathf.Max(0, k - 1)];
        System.Array.Copy(hull, result, result.Length);
        return result;
    }

    private static float Cross(Vector2 o, Vector2 a, Vector2 b) => (a.x - o.x) * (b.y - o.y) - (a.y - o.y) * (b.x - o.x);

    /// <summary>Point in a counter-clockwise convex polygon (boundary counts as inside).</summary>
    public static bool ConvexContains(Vector2[] polygon, Vector2 p)
    {
        if (polygon == null || polygon.Length < 3) return false;
        for (int i = 0; i < polygon.Length; i++)
        {
            if (Cross(polygon[i], polygon[(i + 1) % polygon.Length], p) < -1e-6f) return false;
        }

        return true;
    }

    /// <summary>
    /// Ray against a vertical prism (counter-clockwise convex polygon in XZ, extruded from minY to maxY), all in the
    /// same frame (Cyrus-Beck clipping). <paramref name="t"/> is the ray parameter of the entry point (0 when the
    /// origin is inside).
    /// </summary>
    public static bool RayEntersPrism(Vector3 origin, Vector3 direction, Vector2[] polygon, float minY, float maxY, out float t)
    {
        t = 0f;
        if (polygon == null || polygon.Length < 3) return false;
        float enter = 0f;
        float exit = float.PositiveInfinity;
        if (!Clip(-direction.y, origin.y - minY, ref enter, ref exit)) return false; // y >= minY
        if (!Clip(direction.y, maxY - origin.y, ref enter, ref exit)) return false;  // y <= maxY
        for (int i = 0; i < polygon.Length; i++)
        {
            Vector2 a = polygon[i];
            Vector2 b = polygon[(i + 1) % polygon.Length];
            // Outward normal of a counter-clockwise edge in the XZ plane.
            float nx = b.y - a.y;
            float nz = -(b.x - a.x);
            float denominator = nx * direction.x + nz * direction.z;
            float numerator = nx * (a.x - origin.x) + nz * (a.y - origin.z);
            if (!Clip(denominator, numerator, ref enter, ref exit)) return false;
        }

        t = enter;
        return enter <= exit;
    }

    // One half-space constraint: denominator * t <= numerator.
    private static bool Clip(float denominator, float numerator, ref float enter, ref float exit)
    {
        if (Mathf.Abs(denominator) < 1e-9f) return numerator >= 0f;
        float value = numerator / denominator;
        if (denominator > 0f) { if (value < exit) exit = value; }
        else if (value > enter) enter = value;
        return enter <= exit;
    }

    private void SubscribeToPlacement()
    {
        if (subscribedToPlacement) return;
        BuildingPlacement.Changed += OnPlacementChanged;
        subscribedToPlacement = true;
    }

    private void UnsubscribeFromPlacement()
    {
        if (!subscribedToPlacement) return;
        BuildingPlacement.Changed -= OnPlacementChanged;
        subscribedToPlacement = false;
    }

    // A building placed, upgraded or removed on this base changes its height: rebuild lazily.
    private void OnPlacementChanged(BuildingSlot slot, BuildingType type)
    {
        if (this == null || slot == null || !slot.transform.IsChildOf(transform)) return;
        CacheRenderers();
        hasBounds = false;
    }

    private void CacheRenderers()
    {
        // Only renderers in the main base's own hierarchy; mesh geometry only
        // (particles, lines and trails would distort the hover volume).
        rendererBuffer.Clear();
        GetComponentsInChildren(true, rendererBuffer);
        int count = 0;
        for (int i = 0; i < rendererBuffer.Count; i++)
        {
            if (IsGeometry(rendererBuffer[i])) count++;
        }

        renderers = new Renderer[count];
        int index = 0;
        for (int i = 0; i < rendererBuffer.Count; i++)
        {
            if (IsGeometry(rendererBuffer[i])) renderers[index++] = rendererBuffer[i];
        }

        rendererBuffer.Clear();
    }

    private static bool IsGeometry(Renderer r)
    {
        return r is MeshRenderer || r is SkinnedMeshRenderer;
    }

    private void OnEnable()
    {
        if (Context != null)
        {
            BaseRegistry.Register(this);
        }
    }

    private void OnDisable()
    {
        BaseRegistry.Unregister(this);
    }

    private void OnDestroy()
    {
        UnsubscribeFromPlacement();
        BaseRegistry.Unregister(this);
    }
}
