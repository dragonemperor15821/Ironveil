using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Triangles of a model that contains hangars, each labelled with its hangar (or none). Answers "which part of the model
/// is the first visible one along this ray". Back faces are skipped, as in rendering. Shared by every base using the
/// model; only queried after a ray has entered a hangar collider.
/// </summary>
public sealed class VehicleFacilitySurface
{
    /// <summary>Returned for a hit on the model outside every hangar (wall, ground).</summary>
    public const int NoPart = -1;

    private static readonly Dictionary<Mesh, VehicleFacilitySurface> cache = new Dictionary<Mesh, VehicleFacilitySurface>();

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetForPlaySession() => cache.Clear();

    private readonly Vector3[] a, edge1, edge2;
    private readonly int[] part;

    private VehicleFacilitySurface(Mesh mesh)
    {
        Vector3[] v = mesh.vertices;
        var parts = new List<int>();
        var corners = new List<int>();
        for (int s = 0; s < mesh.subMeshCount; s++)
        {
            int[] t = mesh.GetTriangles(s);
            corners.AddRange(t);
            for (int i = 0; i < t.Length; i += 3) parts.Add(s == mesh.subMeshCount - 1 ? NoPart : s);
        }

        part = parts.ToArray();
        a = new Vector3[part.Length];
        edge1 = new Vector3[part.Length];
        edge2 = new Vector3[part.Length];
        for (int i = 0; i < part.Length; i++)
        {
            a[i] = v[corners[3 * i]];
            edge1[i] = v[corners[3 * i + 1]] - a[i];
            edge2[i] = v[corners[3 * i + 2]] - a[i];
        }
    }

    public static VehicleFacilitySurface For(Mesh mesh)
    {
        if (mesh == null) return null;
        if (!cache.TryGetValue(mesh, out VehicleFacilitySurface s)) cache.Add(mesh, s = new VehicleFacilitySurface(mesh));
        return s;
    }

    /// <summary>First front-facing triangle along the world ray, for the model placed at <paramref name="model"/>.</summary>
    public bool Raycast(Transform model, Ray ray, out int hitPart, out float distance)
    {
        // The direction is not normalised in model space, so the ray parameter stays the world distance.
        Vector3 o = model.InverseTransformPoint(ray.origin), d = model.InverseTransformVector(ray.direction);
        float best = float.PositiveInfinity;
        hitPart = NoPart;
        for (int i = 0; i < part.Length; i++)
        {
            Vector3 p = Vector3.Cross(d, edge2[i]);
            float det = Vector3.Dot(edge1[i], p);
            if (det <= 0f) continue; // back face or parallel
            Vector3 s = o - a[i];
            float u = Vector3.Dot(s, p);
            if (u < 0f || u > det) continue;
            Vector3 q = Vector3.Cross(s, edge1[i]);
            float w = Vector3.Dot(d, q);
            if (w < 0f || u + w > det) continue;
            float t = Vector3.Dot(edge2[i], q) / det;
            if (t <= 0f || t >= best) continue;
            best = t;
            hitPart = part[i];
        }

        distance = best;
        return !float.IsPositiveInfinity(best);
    }
}
