using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// BASE CLICK TEST (2026-12-10): decides whether a pointer ray hits the ACTUAL structures of a base - its base model,
/// buildings, Flaks and other installations, and its Naval / Rail hangars - for the right-click order.
///
/// Root cause it replaces: the right-click order used BaseHoverController.Pick, the base-MENU activation region. That
/// region is deliberately oversized (an entrance activation polygon around the base plus building prisms) and it even
/// excludes the Flaks themselves, so a click on open ground next to an enemy base became a base attack, while a click on
/// a Flak did not.
///
/// The test: every visible MeshRenderer / SkinnedMeshRenderer under the base (and its hangar siblings) is a box in the
/// renderer's OWN space (its local mesh bounds, oriented with the object - not the world AABB, which grows when the
/// object is rotated), and the ray must enter one of those boxes. Excluded: renderers that are disabled or not drawn
/// (Renderer.forceRenderingOff - e.g. a concealed enemy base's hidden installations: only what the player can see can
/// be clicked), the invisible Reserved Footprint, and anything that is not a mesh (labels, particles, lines).
/// Pure geometry, no colliders and no physics; nothing is cached, so construction, upgrades and wrecks are followed.
/// </summary>
public static class BaseClickTest
{
    private static readonly List<Renderer> renderers = new List<Renderer>(64);

    /// <summary>The hostile (to the player) base whose structures the ray hits first, or null.</summary>
    public static BaseCombatState PickHostileBase(Ray ray)
    {
        IReadOnlyList<BaseCombatState> all = BaseCombatState.All;
        BaseCombatState best = null;
        float bestDistance = float.PositiveInfinity;
        for (int i = 0; i < all.Count; i++)
        {
            BaseCombatState s = all[i];
            if (s == null || s.Controller == null || !s.Controller.gameObject.activeInHierarchy) continue;
            if (!UnitCombatRules.IsHostile(BaseController.PlayerOwnerId, s.Controller.OwnerId)) continue;
            if (Raycast(s.Controller, ray, out float d) && d < bestDistance) { bestDistance = d; best = s; }
        }

        return best;
    }

    /// <summary>
    /// Any base NOT owned by the player (NPC / enemy / neutral) whose structures the ray hits first, or null (APC capture
    /// orders: the player clicks directly on the base). Every base is a footprint owner in GroundNavigation's obstacle set.
    /// </summary>
    public static BaseController PickNonPlayerBase(Ray ray)
    {
        IReadOnlyList<GroundNavigation.Circle> list = GroundNavigation.Obstacles;
        BaseController best = null;
        float bestDistance = float.PositiveInfinity;
        for (int i = 0; i < list.Count; i++)
        {
            if (!list[i].footprint) continue;
            BaseController c = list[i].owner;
            if (c == null || c.IsPlayerOwned || !c.gameObject.activeInHierarchy) continue;
            if (Raycast(c, ray, out float d) && d < bestDistance) { bestDistance = d; best = c; }
        }

        return best;
    }

    /// <summary>True when <paramref name="ray"/> enters a visible structure of <paramref name="controller"/>'s base.</summary>
    public static bool Raycast(BaseController controller, Ray ray, out float distance)
    {
        distance = float.PositiveInfinity;
        if (controller == null) return false;
        Transform root = controller.transform;

        // Coarse reject: the ray must pass within the base's reach (footprint, hangars and building heights included).
        float reach = Mathf.Max(GroundNavigation.BaseFootprintRadius(controller), 1f) * 3f;
        Vector3 toCentre = root.position - ray.origin;
        float along = Vector3.Dot(toCentre, ray.direction);
        if ((toCentre - ray.direction * along).sqrMagnitude > reach * reach && toCentre.sqrMagnitude > reach * reach) return false;

        TestTree(root, ray, ref distance);
        Transform generated = root.parent;
        if (generated != null && generated.GetComponent<BaseSpawner>() == null)
        {
            foreach (Transform child in generated)
                if (child != root && child.name.Contains("Hangar")) TestTree(child, ray, ref distance);
        }

        return !float.IsPositiveInfinity(distance);
    }

    private static void TestTree(Transform tree, Ray ray, ref float distance)
    {
        renderers.Clear();
        tree.GetComponentsInChildren(false, renderers);
        for (int i = 0; i < renderers.Count; i++)
        {
            Renderer r = renderers[i];
            if (r == null || !r.enabled || r.forceRenderingOff) continue;
            if (!(r is MeshRenderer) && !(r is SkinnedMeshRenderer)) continue;
            if (r.gameObject.name.Contains("Reserved Footprint")) continue;
            if (!r.bounds.IntersectRay(ray)) continue; // world AABB first (cheap)
            if (RayHitsOrientedBox(r.transform, r.localBounds, ray, out float d) && d < distance) distance = d;
        }

        renderers.Clear();
    }

    /// <summary>Ray against <paramref name="local"/> in <paramref name="t"/>'s space; <paramref name="distance"/> in world units.</summary>
    public static bool RayHitsOrientedBox(Transform t, Bounds local, Ray ray, out float distance)
    {
        distance = 0f;
        Matrix4x4 toLocal = t.worldToLocalMatrix;
        Vector3 o = toLocal.MultiplyPoint3x4(ray.origin);
        Vector3 dir = toLocal.MultiplyVector(ray.direction);
        if (dir.sqrMagnitude < 1e-12f) return false;
        if (!local.IntersectRay(new Ray(o, dir), out float tLocal)) return false; // Ray normalises dir: tLocal is local length
        Vector3 hitLocal = o + dir.normalized * tLocal;
        distance = Vector3.Distance(ray.origin, t.localToWorldMatrix.MultiplyPoint3x4(hitLocal));
        return true;
    }
}
