using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// One hangar building of a generated base: the activation source of the vehicle menu.
///
/// The hangars are part of a larger imported mesh, so the object carries a convex MeshCollider baked from that hangar's
/// own vertices and sits exactly on the rendered model. It is a trigger on the Ignore Raycast layer: troop orders,
/// selection and terrain queries behave as before. A pointer ray counts only if it enters the collider AND the first
/// visible surface of the model it meets belongs to this hangar (so the base wall in front of it does not count).
/// </summary>
[DisallowMultipleComponent]
[AddComponentMenu("")]
public sealed class VehicleFacility : MonoBehaviour
{
    private const int IgnoreRaycastLayer = 2;
    private static readonly List<MeshFilter> filters = new List<MeshFilter>(64);

    public VehicleMenuCategory Category { get; private set; }
    public BaseInteractionTarget Target { get; private set; }
    /// <summary>Which hangar of the model this is.</summary>
    public int Index { get; private set; }
    public MeshCollider Collider { get; private set; }
    /// <summary>The renderer that draws this hangar (shared with the rest of its model).</summary>
    public Renderer Model { get; private set; }

    private VehicleFacilitySurface surface;
    private Vector3[] outline;

    /// <summary>
    /// Live, drawn, and on a base the player owns (the same ownership rule as the base menu). Read when needed, so
    /// capture, loss and destruction take effect at once.
    /// </summary>
    public bool IsAvailable =>
        this != null && isActiveAndEnabled && Collider != null && Collider.enabled &&
        Model != null && Model.enabled && Model.gameObject.activeInHierarchy && !Model.forceRenderingOff &&
        BaseMenuController.IsMenuAllowed(Target) && Target.Context.IsAlive;

    /// <summary>
    /// Adds the hangar colliders of every configured model drawn by <paramref name="target"/>'s base (its own hierarchy
    /// and the Naval / Rail hangar beside it). Idempotent.
    /// </summary>
    public static void Attach(BaseInteractionTarget target, VehicleMenuConfig config, List<VehicleFacility> results)
    {
        if (target == null || config == null) return;
        Transform root = target.transform, generated = root.parent;
        bool pair = generated != null && generated.GetComponent<BaseSpawner>() == null &&
                    generated.name.StartsWith(BaseMenuBootstrap.GeneratedBasePrefix, System.StringComparison.Ordinal);
        filters.Clear();
        (pair ? generated : root).GetComponentsInChildren(true, filters);
        foreach (MeshFilter filter in filters)
        {
            foreach (VehicleMenuConfig.FacilityModel model in config.models)
            {
                if (model == null || model.sourceMesh == null || filter.sharedMesh != model.sourceMesh) continue;
                if (!filter.TryGetComponent(out Renderer drawn)) continue;
                if (filter.GetComponentInChildren<VehicleFacility>(true) != null) continue;
                VehicleFacilitySurface shared = VehicleFacilitySurface.For(model.surface);
                if (shared == null) continue;
                for (int i = 0; i < model.hulls.Length; i++)
                {
                    var go = new GameObject($"Vehicle Facility {model.category} {i + 1}") { layer = IgnoreRaycastLayer };
                    go.transform.SetParent(filter.transform, false);
                    var facility = go.AddComponent<VehicleFacility>();
                    facility.Initialize(target, model, i, drawn, shared);
                    results.Add(facility);
                }
            }
        }

        filters.Clear();
    }

    private void Initialize(BaseInteractionTarget target, VehicleMenuConfig.FacilityModel model, int index, Renderer drawn, VehicleFacilitySurface shared)
    {
        Target = target;
        Category = model.category;
        Index = index;
        Model = drawn;
        surface = shared;
        outline = model.hulls[index].vertices;
        Collider = gameObject.AddComponent<MeshCollider>();
        Collider.convex = true;
        Collider.isTrigger = true;
        Collider.sharedMesh = model.hulls[index];
    }

    /// <summary>True when the ray hits this hangar itself; <paramref name="distance"/> is to its visible surface.</summary>
    public bool Raycast(Ray ray, float maxDistance, out float distance)
    {
        distance = 0f;
        if (Collider == null || !Collider.Raycast(ray, out _, maxDistance)) return false;
        return surface.Raycast(transform, ray, out int part, out distance) && part == Index && distance <= maxDistance;
    }

    /// <summary>Screen rectangle of the hangar, in pixels. False when any of it is behind the camera.</summary>
    public bool TryGetScreenRect(Camera cam, out Rect rect)
    {
        rect = default;
        if (cam == null || outline == null || outline.Length == 0) return false;
        Vector2 min = Vector2.positiveInfinity, max = Vector2.negativeInfinity;
        Matrix4x4 toWorld = transform.localToWorldMatrix;
        foreach (Vector3 p in outline)
        {
            Vector3 s = cam.WorldToScreenPoint(toWorld.MultiplyPoint3x4(p));
            if (s.z <= 0f) return false;
            min = Vector2.Min(min, s);
            max = Vector2.Max(max, s);
        }

        rect = Rect.MinMaxRect(min.x, min.y, max.x, max.y);
        return true;
    }
}
