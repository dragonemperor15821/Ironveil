// SCRATCH PROTOTYPE (Phase 3B, Stage B): generates the LOD 2 meshes next to the untouched Stage A ones.
//
// Detail follows the size on screen, not a fixed percentage: an LOD 2 object is at most 44 px tall (40 px plus the 10 %
// hysteresis), so a mesh gets one grid cell per PixelsPerCell at that size. Like LOD 3 the colours come from the original's
// own textures and are stored in the vertices, so both levels share one material and the one shader program that is
// prepared while the scene loads.
//
// The LOD 3 method (heights seen from above, sides straight down) fills legs and openings, which shows at this size.
// Here the original's vertices are merged into cells instead, so walls, rims and gaps stay.
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;

public static class StandInLod2
{
    private const string MeshAsset = "Assets/Phase3B/Generated/StandInMeshesLod2.asset";
    private const string Csv = "C:/Users/sijaa/Ironveil-Reports/ph3b-20261217/data/standins_lod2.csv";
    /// <summary>The largest an LOD 2 object gets on screen.</summary>
    private const float LargestPixels = 44f;
    /// <summary>A mesh this light keeps its shape and only loses its textures.</summary>
    private const int KeepShapeBelow = 400;
    private const float MostOfTheOriginal = 0.5f;

    private static float PixelsPerCell(string category) => category == "Base" || category == "Hangar" ? 1.4f : 1.6f;

    private static string Category(string prefab) =>
        prefab.Contains("Hangar") ? "Hangar" :
        prefab.Contains("/BaseFoundations/") || prefab.EndsWith(" Base.prefab") ? "Base" :
        prefab.EndsWith(" Flak.prefab") ? "Flak" :
        prefab.Contains("/Units/") ? "Troop" : "Building";

    public static void Bake()
    {
        StandInCatalogue cat = AssetDatabase.LoadAssetAtPath<StandInCatalogue>(StandInBaker.CatalogueAsset);
        Dictionary<Mesh, StandInCatalogue.Entry> entries = cat.entries.ToDictionary(e => e.source);
        Dictionary<Mesh, (float share, string category)> shares = Shares();
        AssetDatabase.DeleteAsset(MeshAsset);
        var csv = new StringBuilder("mesh,used_by,category,share_of_object,cells,kept_shape,source_tris,lod2_tris,lod2_verts,lod3_tris\n");
        var maps = new Dictionary<Material, StandInBaker.Maps>();
        bool first = true;
        foreach (StandInBaker.Source s in StandInBaker.Collect())
        {
            StandInCatalogue.Entry e = entries[s.mesh];
            (float share, string category) = shares[s.mesh];
            if (!maps.TryGetValue(s.material, out StandInBaker.Maps m)) maps.Add(s.material, m = new StandInBaker.Maps(s.material));
            var g = new StandInBaker.Geometry(s.mesh);
            int cells = Mathf.Max(s.budget, Mathf.CeilToInt(share * LargestPixels / PixelsPerCell(category))); // never coarser than LOD 3
            bool kept = e.sourceTriangles <= KeepShapeBelow;
            Mesh low;
            if (kept) low = Merged(g, m, s.up, 0f);
            else
                for (float c = cells; ; c *= 0.85f)
                {
                    low = Merged(g, m, s.up, Mathf.Max(g.bounds.size.x, g.bounds.size.y, g.bounds.size.z) / c);
                    if (low.GetIndexCount(0) / 3 <= e.sourceTriangles * MostOfTheOriginal) { cells = Mathf.RoundToInt(c); break; }
                    Object.DestroyImmediate(low);
                }
            low.name = s.mesh.name + " LOD2";
            if (first) AssetDatabase.CreateAsset(low, MeshAsset); else AssetDatabase.AddObjectToAsset(low, MeshAsset);
            first = false;
            e.lod2 = low;
            e.lod2Triangles = (int)low.GetIndexCount(0) / 3;
            csv.AppendLine($"\"{s.mesh.name}\",\"{s.usedBy}\",{category},{share:0.000},{cells},{(kept ? 1 : 0)},{e.sourceTriangles},{e.lod2Triangles},{low.vertexCount},{e.lod3Triangles}");
        }

        EditorUtility.SetDirty(cat);
        AssetDatabase.SaveAssets();
        File.WriteAllText(Csv, csv.ToString(), new UTF8Encoding(false));
        Debug.Log($"[PH3B] LOD 2: {cat.entries.Count(e => e.lod2 != null)} of {cat.entries.Count} meshes, {cat.entries.Sum(e => e.sourceTriangles)} -> {cat.entries.Sum(e => e.lod2Triangles)} triangles (LOD 3 {cat.entries.Sum(e => e.lod3Triangles)})");
    }

    /// <summary>How long each mesh is compared with the diameter of the object it belongs to; the largest use counts.</summary>
    private static Dictionary<Mesh, (float, string)> Shares()
    {
        var found = new Dictionary<Mesh, (float, string)>();
        foreach (string path in AssetDatabase.FindAssets("t:Prefab", new[] { "Assets/Prefabs" }).Select(AssetDatabase.GUIDToAssetPath).OrderBy(x => x))
        {
            GameObject go = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            string category = Category(path);
            MeshRenderer[] rs = go.GetComponentsInChildren<MeshRenderer>(true).Where(r => r.sharedMaterial != null && r.GetComponent<MeshFilter>()?.sharedMesh != null).ToArray();
            if (rs.Length == 0) continue;
            Bounds all = rs[0].bounds;
            foreach (MeshRenderer r in rs) all.Encapsulate(r.bounds);
            foreach (MeshRenderer r in rs)
            {
                Mesh mesh = r.GetComponent<MeshFilter>().sharedMesh;
                Vector3 size = Vector3.Scale(mesh.bounds.size, r.transform.lossyScale);
                // a base prefab can also hold other things; its model is measured by itself
                float whole = category == "Base" || category == "Hangar" ? size.magnitude : all.size.magnitude;
                float share = Mathf.Max(Mathf.Abs(size.x), Mathf.Abs(size.y), Mathf.Abs(size.z)) / whole;
                if (!found.TryGetValue(mesh, out (float share, string category) old)) found.Add(mesh, (share, category));
                else if (share > old.share) found[mesh] = (share, old.category);
            }
        }

        return found;
    }

    /// <summary>
    /// Vertices merged per cell (0 = none), with their textures' mean colours. Surfaces facing different ways keep separate
    /// normals, so edges stay crisp. Undersides are left out: the camera always looks down at 60 degrees.
    /// </summary>
    internal static Mesh Merged(StandInBaker.Geometry g, StandInBaker.Maps maps, Vector3 up, float cell)
    {
        var place = new Dictionary<(int, int, int), int>(); // cell -> position
        var position = new List<Vector3>(); var positionWeight = new List<float>();
        var vertexOf = new Dictionary<(int, int), int>(); // position and facing -> vertex
        var at = new List<int>(); var normal = new List<Vector3>(); var colour = new List<Vector4>(); var surface = new List<Vector2>(); var weight = new List<float>();
        var triangles = new List<int>(); var seen = new HashSet<(int, int, int)>();
        Vector3 origin = g.bounds.min;

        int Place(int v)
        {
            Vector3 d = cell > 0f ? (g.p[v] - origin) / cell : Vector3.zero;
            (int, int, int) key = cell > 0f ? (Mathf.FloorToInt(d.x), Mathf.FloorToInt(d.y), Mathf.FloorToInt(d.z)) : (v, 0, 0);
            if (place.TryGetValue(key, out int i)) return i;
            place.Add(key, i = position.Count);
            position.Add(Vector3.zero); positionWeight.Add(0f);
            return i;
        }

        const int n = 5;
        for (int t = 0; t < g.tris.Length; t += 3)
        {
            int a = g.tris[t], b = g.tris[t + 1], c = g.tris[t + 2];
            Vector3 cross = Vector3.Cross(g.p[b] - g.p[a], g.p[c] - g.p[a]);
            float area = cross.magnitude;
            if (area <= 0f) continue;
            Vector3 face = cross / area;
            if (Vector3.Dot(face, up) < -0.55f) continue;
            int axis = Mathf.Abs(face.x) > Mathf.Abs(face.y) ? (Mathf.Abs(face.x) > Mathf.Abs(face.z) ? 0 : 2) : (Mathf.Abs(face.y) > Mathf.Abs(face.z) ? 1 : 2);
            int facing = cell > 0f ? axis * 2 + (face[axis] < 0f ? 1 : 0) : 0;
            var corner = new int[3];
            for (int k = 0; k < 3; k++)
            {
                int v = g.tris[t + k], p = Place(v);
                position[p] += g.p[v] * area; positionWeight[p] += area;
                if (!vertexOf.TryGetValue((p, facing), out int o))
                {
                    vertexOf.Add((p, facing), o = at.Count);
                    at.Add(p); normal.Add(Vector3.zero); colour.Add(Vector4.zero); surface.Add(Vector2.zero); weight.Add(0f);
                }

                normal[o] += g.n[v] * area;
                corner[k] = o;
            }

            for (int i = 0; i <= n; i++)
                for (int j = 0; i + j <= n; j++)
                {
                    var w = new Vector3(i, j, n - i - j) / n;
                    maps.Sample(g.uv[a] * w.x + g.uv[b] * w.y + g.uv[c] * w.z, out Vector4 cm, out Vector2 so);
                    for (int k = 0; k < 3; k++) { int o = corner[k]; float f = w[k] * area; colour[o] += cm * f; surface[o] += so * f; weight[o] += f; }
                }

            int x = at[corner[0]], y = at[corner[1]], z = at[corner[2]];
            if (x == y || y == z || z == x) continue;
            int lo = Mathf.Min(x, y, z), hi = Mathf.Max(x, y, z);
            if (!seen.Add((lo, x + y + z - lo - hi, hi))) continue; // two sides of a thin sheet: one is enough, the shader draws both
            triangles.AddRange(corner);
        }

        // only the vertices in use
        var index = new Dictionary<int, int>();
        var P = new List<Vector3>(); var N = new List<Vector3>(); var K = new List<Color32>(); var S = new List<Vector2>();
        for (int i = 0; i < triangles.Count; i++)
        {
            int o = triangles[i];
            if (!index.TryGetValue(o, out int v))
            {
                index.Add(o, v = P.Count);
                P.Add(position[at[o]] / positionWeight[at[o]]);
                N.Add(normal[o].sqrMagnitude > 1e-20f ? normal[o].normalized : up);
                Vector4 c = colour[o] / weight[o];
                Color x = new Color(c.x, c.y, c.z).gamma;
                x.a = c.w;
                K.Add(x); S.Add(surface[o] / weight[o]);
            }

            triangles[i] = v;
        }

        var m = new Mesh { vertices = P.ToArray(), normals = N.ToArray(), colors32 = K.ToArray(), uv = S.ToArray(), triangles = triangles.ToArray() };
        m.bounds = g.bounds;
        m.UploadMeshData(false);
        return m;
    }
}
