using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Finds the hangar directly under a pointer ray: the nearest available hangar whose own surface the ray hits, unless
/// something stands in front of it - terrain, a troop, a building, Flak or other installation, or another base.
/// Buildings have no colliders, so they are tested like right-click orders do (BaseClickTest: each renderer's oriented
/// box). There is no distance, proximity or screen-area test.
/// </summary>
public static class VehicleFacilityPicker
{
    private static readonly RaycastHit[] hits = new RaycastHit[32];
    private static readonly List<Renderer> renderers = new List<Renderer>(64);
    private static readonly List<BaseInteractionTarget> bases = new List<BaseInteractionTarget>(512);

    public static VehicleFacility Pick(IReadOnlyList<VehicleFacility> facilities, Ray ray, float maxDistance)
    {
        VehicleFacility best = null;
        float bestDistance = maxDistance;
        for (int i = 0; i < facilities.Count; i++)
        {
            VehicleFacility f = facilities[i];
            if (f == null || !f.IsAvailable || !f.Raycast(ray, bestDistance, out float d)) continue;
            best = f;
            bestDistance = d;
        }

        return best != null && !IsCovered(best, ray, bestDistance) ? best : null;
    }

    private static bool IsCovered(VehicleFacility facility, Ray ray, float distance)
    {
        int n = Physics.RaycastNonAlloc(ray, hits, distance, ~0, QueryTriggerInteraction.Collide);
        for (int i = 0; i < n; i++)
        {
            Collider c = hits[i].collider;
            if (!c.isTrigger || c.GetComponentInParent<GroundUnit>() != null) return true;
        }

        BaseController own = facility.Target.Context.Controller;
        Transform generated = own.transform.parent;
        bool pair = generated != null && generated.GetComponent<BaseSpawner>() == null &&
                    generated.name.StartsWith(BaseMenuBootstrap.GeneratedBasePrefix, System.StringComparison.Ordinal);
        renderers.Clear();
        (pair ? generated : own.transform).GetComponentsInChildren(false, renderers);
        bool covered = false;
        foreach (Renderer r in renderers)
        {
            // The hangar's own model was already tested exactly, triangle by triangle.
            if (r == facility.Model || !r.enabled || r.forceRenderingOff) continue;
            if (!(r is MeshRenderer) && !(r is SkinnedMeshRenderer)) continue;
            if (!r.bounds.IntersectRay(ray)) continue;
            if (!BaseClickTest.RayHitsOrientedBox(r.transform, r.localBounds, ray, out float d) || d >= distance) continue;
            covered = true;
            break;
        }

        renderers.Clear();
        if (covered) return true;

        BaseRegistry.GetAll(bases);
        foreach (BaseInteractionTarget b in bases)
        {
            if (b == facility.Target || b.Context == null || !b.Context.IsAlive) continue;
            if (!b.TryGetWorldBounds(out Bounds world) || !world.IntersectRay(ray, out float near) || near >= distance) continue;
            if (BaseClickTest.Raycast(b.Context.Controller, ray, out float d) && d < distance) { covered = true; break; }
        }

        bases.Clear();
        return covered;
    }
}
