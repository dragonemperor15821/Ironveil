using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Row 2 Boxes 4-6: the mounting plinth some wall installations stand on (approved for the Air Jammer Tower and
/// Detector, depth 0.022). It is a separate tapered block under the slot; the installation model and its animated
/// parts are never altered. Geometry exactly as validated at Checkpoint 2b: top = the plinth's top rectangle at the
/// model's feet (slot origin, y = 0), bottom = the narrower rectangle that rests on the wall top, sunk
/// <see cref="Embed"/> into it so no gap shows. All values come from the frozen WallInstallationLayout position.
/// Nothing calls this yet; placement / purchase integration is a later stage.
/// </summary>
public static class WallInstallationPlinth
{
    public const string ObjectName = "Mounting Plinth";
    /// <summary>The plinth bottom sinks this far below the wall seat (hidden inside the wall top), as validated.</summary>
    public const float Embed = 0.004f;

    /// <summary>Closed frustum mesh in the slot frame (base-root units), or null when the position has no plinth.</summary>
    public static Mesh BuildMesh(WallInstallationLayout.Position p)
    {
        if (!p.HasPlinth) return null;
        Vector2 c = p.plinthCentre;
        List<Vector2> Rect(Vector2 size) => new List<Vector2>
        {
            c + new Vector2(-size.x, -size.y) * 0.5f, c + new Vector2(size.x, -size.y) * 0.5f,
            c + new Vector2(size.x, size.y) * 0.5f, c + new Vector2(-size.x, size.y) * 0.5f,
        };

        List<Vector2> top = Rect(p.plinthTopSize), bot = Rect(p.plinthBottomSize);
        float y1 = 0f, y0 = -(p.plinthHeight + Embed);
        var v = new List<Vector3>();
        var tri = new List<int>();
        Vector3 mid = new Vector3(c.x, (y0 + y1) * 0.5f, c.y);

        void Quad(Vector3 a, Vector3 b, Vector3 cc, Vector3 d)
        {
            int i = v.Count;
            v.Add(a); v.Add(b); v.Add(cc); v.Add(d);
            bool outward = Vector3.Dot(Vector3.Cross(b - a, cc - a), (a + b + cc + d) * 0.25f - mid) > 0f;
            tri.AddRange(outward ? new[] { i, i + 1, i + 2, i, i + 2, i + 3 } : new[] { i, i + 2, i + 1, i, i + 3, i + 2 });
        }

        for (int k = 0; k < 4; k++)
        {
            int m = (k + 1) % 4;
            Quad(new Vector3(bot[k].x, y0, bot[k].y), new Vector3(top[k].x, y1, top[k].y), new Vector3(top[m].x, y1, top[m].y), new Vector3(bot[m].x, y0, bot[m].y));
        }

        // Top cap only: the bottom is buried in the wall top (as in the validated geometry).
        Quad(new Vector3(top[0].x, y1, top[0].y), new Vector3(top[3].x, y1, top[3].y), new Vector3(top[2].x, y1, top[2].y), new Vector3(top[1].x, y1, top[1].y));

        var uv = new Vector2[v.Count];
        for (int i = 0; i < v.Count; i++) uv[i] = new Vector2(v[i].x + v[i].y, v[i].z) * 4f;
        var mesh = new Mesh { name = ObjectName, vertices = v.ToArray(), triangles = tri.ToArray(), uv = uv };
        mesh.RecalculateNormals();
        mesh.RecalculateBounds();
        return mesh;
    }

    /// <summary>
    /// Creates the plinth as a child of the slot (identity local transform, unit scale) with the given material, or
    /// returns null when the position has no plinth. The plinth is not an occupant and is not registered anywhere.
    /// </summary>
    public static GameObject Create(BuildingSlot slot, WallInstallationLayout.Position p, Material material)
    {
        if (slot == null || !p.HasPlinth) return null;
        var go = new GameObject(ObjectName);
        go.transform.SetParent(slot.transform, false);
        go.transform.localPosition = Vector3.zero;
        go.transform.localRotation = Quaternion.identity;
        go.transform.localScale = Vector3.one;
        go.AddComponent<MeshFilter>().sharedMesh = BuildMesh(p);
        go.AddComponent<MeshRenderer>().sharedMaterial = material;
        return go;
    }

    /// <summary>The slot's plinth (direct child named <see cref="ObjectName"/> with a MeshFilter), or null.</summary>
    public static GameObject Find(BuildingSlot slot)
    {
        if (slot == null) return null;
        foreach (Transform child in slot.transform)
        {
            if (child.name == ObjectName && child.GetComponent<MeshFilter>() != null) return child.gameObject;
        }

        return null;
    }

    /// <summary>
    /// The slot's plinth, created when the position needs one and none stands yet (a level upgrade never duplicates it).
    /// <paramref name="created"/> is true only when this call made it (so a failed purchase can remove exactly that one).
    /// Returns null (created false) for a position without a plinth.
    /// </summary>
    public static GameObject Ensure(BuildingSlot slot, WallInstallationLayout.Position p, Material material, out bool created)
    {
        created = false;
        if (slot == null || !p.HasPlinth) return null;
        GameObject existing = Find(slot);
        if (existing != null) return existing;
        created = true;
        return Create(slot, p, material);
    }

    /// <summary>Removes a plinth (detached first; Destroy is deferred in Play Mode).</summary>
    public static void Remove(GameObject plinth)
    {
        if (plinth == null) return;
        MeshFilter mf = plinth.GetComponent<MeshFilter>();
        Mesh mesh = mf != null ? mf.sharedMesh : null; // generated per plinth (BuildMesh), never an asset
        plinth.transform.SetParent(null, true);
        if (Application.isPlaying) { Object.Destroy(plinth); if (mesh != null) Object.Destroy(mesh); }
        else { Object.DestroyImmediate(plinth); if (mesh != null) Object.DestroyImmediate(mesh); }
    }

    /// <summary>The foundation's wall material (largest renderer outside every slot), as used for the validated plinth renders.</summary>
    public static Material FindWallMaterial(Transform foundationRoot)
    {
        if (foundationRoot == null) return null;
        Material best = null;
        float bestSize = -1f;
        foreach (MeshRenderer r in foundationRoot.GetComponentsInChildren<MeshRenderer>(true))
        {
            if (r.sharedMaterial == null || r.GetComponentInParent<BuildingSlot>() != null) continue;
            float s = r.bounds.size.sqrMagnitude;
            if (s > bestSize) { bestSize = s; best = r.sharedMaterial; }
        }

        return best;
    }
}
