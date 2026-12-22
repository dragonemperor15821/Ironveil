using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Adds the stand-ins of the aircraft to the catalogue; every other entry and mesh stays as it is. Run it again after
/// StandInBaker.Bake / StandInLod2.Bake or when an aircraft is added.
///
/// Both levels are made with the LOD 2 method (vertices merged into cells) and keep their undersides: an aircraft banks, and in
/// the World Explorer it is seen from the side, where the LOD 3 method (heights seen from above) would show a solid block.
/// </summary>
public static class StandInAircraft
{
    private const string MeshAsset = "Assets/Phase3B/Generated/StandInMeshesAircraft.asset";
    /// <summary>Grid cells along the aircraft: about one per 1.6 px at the largest size of the level (44 and 13 px).</summary>
    private const int Lod2Cells = 27, Lod3Cells = 11;
    private const int Lod3Most = 450;

    [MenuItem("IRONVEIL/Units/Bake Aircraft Stand-ins")]
    public static void Bake()
    {
        var cat = AssetDatabase.LoadAssetAtPath<StandInCatalogue>(StandInBaker.CatalogueAsset);
        var aircraft = AssetDatabase.LoadAssetAtPath<AircraftCatalog>("Assets/Data/Units/Resources/" + AircraftCatalog.ResourcePath + ".asset");
        var meshes = new List<Mesh>();
        foreach (AircraftCatalog.Entry a in aircraft.entries)
        {
            MeshFilter f = a.definition.prefab.GetComponentInChildren<MeshFilter>(true);
            Mesh source = f.sharedMesh;
            var g = new StandInBaker.Geometry(source);
            var m = new StandInBaker.Maps(f.GetComponent<MeshRenderer>().sharedMaterial);
            int triangles = g.tris.Length / 3;
            Mesh lod2 = Reduce(g, m, Lod2Cells, triangles / 2), lod3 = Reduce(g, m, Lod3Cells, Lod3Most);
            lod2.name = a.definition.displayName + " LOD2";
            lod3.name = a.definition.displayName + " LOD3";
            meshes.Add(lod2);
            meshes.Add(lod3);
            cat.entries.RemoveAll(e => e.source == source);
            cat.entries.Add(new StandInCatalogue.Entry
            {
                source = source, lod2 = lod2, lod3 = lod3, sourceTriangles = triangles,
                lod2Triangles = (int)lod2.GetIndexCount(0) / 3, lod3Triangles = (int)lod3.GetIndexCount(0) / 3,
            });
        }

        AssetDatabase.DeleteAsset(MeshAsset);
        for (int i = 0; i < meshes.Count; i++) if (i == 0) AssetDatabase.CreateAsset(meshes[i], MeshAsset); else AssetDatabase.AddObjectToAsset(meshes[i], MeshAsset);
        EditorUtility.SetDirty(cat);
        AssetDatabase.SaveAssets();
        Debug.Log("[PH3B] Aircraft stand-ins: " + string.Join(", ", cat.entries.Skip(cat.entries.Count - aircraft.entries.Count).Select(e => $"{e.source.name} {e.sourceTriangles}/{e.lod2Triangles}/{e.lod3Triangles}")));
    }

    private static Mesh Reduce(StandInBaker.Geometry g, StandInBaker.Maps m, int cells, int most)
    {
        float size = Mathf.Max(g.bounds.size.x, g.bounds.size.y, g.bounds.size.z);
        for (float c = cells; ; c *= 0.88f)
        {
            Mesh low = StandInLod2.Merged(g, m, Vector3.zero, size / c); // no "up": nothing is left out as an underside
            if (low.GetIndexCount(0) / 3 <= most) return low;
            Object.DestroyImmediate(low);
        }
    }
}
