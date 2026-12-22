using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Vehicle menu (phase 1): imports the supplied artwork as an unmodified sprite and bakes the hangar geometry out of the
/// Air base model into Resources/IronveilVehicleMenuConfig. The FBX, the foundations and the scenes are only read.
///
/// The three aircraft hangars are welded into the base mesh, so each is selected by its measured ground outline (Air
/// Foundation space): every triangle inside the outline that rises above the ground. Menu sizes set on the asset survive a rebuild.
/// </summary>
public static class VehicleMenuAssetBuilder
{
    public const string ArtworkPath = "Assets/UI/IRONVEIL_VehicleMenu.png";
    public const string ConfigPath = "Assets/UI/Resources/" + VehicleMenuConfig.ResourcePath + ".asset";
    private const string AirFoundation = "Assets/Prefabs/BaseFoundations/Air Foundation.prefab";

    private const float OutlineMargin = 0.006f;
    private const float GroundTop = 0.02f;

    /// <summary>Ground outline (x, z) of each aircraft hangar in Air Foundation space.</summary>
    private static readonly Vector2[][] AircraftHangars =
    {
        new[] { new Vector2(-0.3878f, -0.1664f), new Vector2(-0.3553f, -0.1323f), new Vector2(-0.2782f, -0.1909f), new Vector2(-0.3033f, -0.2336f) },
        new[] { new Vector2(-0.2834f, -0.2507f), new Vector2(-0.2557f, -0.2176f), new Vector2(-0.1690f, -0.2869f), new Vector2(-0.1950f, -0.3184f) },
        new[] { new Vector2(-0.1439f, -0.3200f), new Vector2(-0.0771f, -0.2443f), new Vector2(-0.0433f, -0.2709f), new Vector2(-0.1096f, -0.3493f) },
    };

    [MenuItem("Tools/IRONVEIL/Vehicle Menu/Build Assets")]
    public static void Build()
    {
        Sprite artwork = ImportArtwork();
        var config = AssetDatabase.LoadAssetAtPath<VehicleMenuConfig>(ConfigPath);
        if (config == null)
        {
            config = ScriptableObject.CreateInstance<VehicleMenuConfig>();
            AssetDatabase.CreateAsset(config, ConfigPath);
        }

        foreach (Mesh old in AssetDatabase.LoadAllAssetsAtPath(ConfigPath).OfType<Mesh>().ToArray())
            UnityEngine.Object.DestroyImmediate(old, true);

        // Every category shares the supplied background; only aircraft have a facility model in this phase.
        config.categories = Enum.GetValues(typeof(VehicleMenuCategory)).Cast<VehicleMenuCategory>()
            .Select(c => new VehicleMenuConfig.CategoryEntry { category = c, artwork = artwork }).ToArray();
        VehicleMenuConfig.FacilityModel aircraft = BakeAircraft();
        config.models = new[] { aircraft };
        AssetDatabase.AddObjectToAsset(aircraft.surface, config);
        foreach (Mesh hull in aircraft.hulls) AssetDatabase.AddObjectToAsset(hull, config);
        EditorUtility.SetDirty(config);
        AssetDatabase.SaveAssets();
        Debug.Log($"VehicleMenuAssetBuilder: artwork {artwork.rect.size}, {aircraft.hulls.Length} aircraft hangars, triangles " +
                  string.Join(" / ", Enumerable.Range(0, aircraft.surface.subMeshCount).Select(i => aircraft.surface.GetIndexCount(i) / 3)));
    }

    private static Sprite ImportArtwork()
    {
        AssetDatabase.ImportAsset(ArtworkPath);
        if (!(AssetImporter.GetAtPath(ArtworkPath) is TextureImporter importer)) throw new FileNotFoundException("Menu artwork missing", ArtworkPath);
        // Same settings as the base menu artwork: full size, uncompressed, no mip maps, no resampling.
        importer.textureType = TextureImporterType.Sprite;
        importer.spriteImportMode = SpriteImportMode.Single;
        importer.mipmapEnabled = false;
        importer.npotScale = TextureImporterNPOTScale.None;
        importer.maxTextureSize = 2048;
        importer.textureCompression = TextureImporterCompression.Uncompressed;
        importer.wrapMode = TextureWrapMode.Clamp;
        importer.filterMode = FilterMode.Bilinear;
        var settings = new TextureImporterSettings();
        importer.ReadTextureSettings(settings);
        settings.spriteMeshType = SpriteMeshType.FullRect;
        settings.spriteGenerateFallbackPhysicsShape = false;
        importer.SetTextureSettings(settings);
        importer.SaveAndReimport();
        return AssetDatabase.LoadAssetAtPath<Sprite>(ArtworkPath);
    }

    private static VehicleMenuConfig.FacilityModel BakeAircraft()
    {
        GameObject foundation = AssetDatabase.LoadAssetAtPath<GameObject>(AirFoundation);
        MeshFilter filter = foundation.GetComponentsInChildren<MeshFilter>(true)
            .Single(f => AssetDatabase.GetAssetPath(f.sharedMesh).Contains("/Air Base Structure/"));
        Mesh source = filter.sharedMesh;
        Matrix4x4 toFoundation = foundation.transform.worldToLocalMatrix * filter.transform.localToWorldMatrix;

        // Weld by position: UV seams do not matter here.
        Vector3[] raw = source.vertices;
        var ids = new Dictionary<Vector3, int>();
        var vertices = new List<Vector3>();
        int[] weld = raw.Select(v =>
        {
            if (!ids.TryGetValue(v, out int id)) { ids.Add(v, id = vertices.Count); vertices.Add(v); }
            return id;
        }).ToArray();
        Vector3[] placed = vertices.Select(v => toFoundation.MultiplyPoint3x4(v)).ToArray();

        var parts = Enumerable.Range(0, AircraftHangars.Length + 1).Select(_ => new List<int>()).ToArray();
        int[] triangles = source.triangles;
        for (int t = 0; t < triangles.Length; t += 3)
        {
            int[] tri = { weld[triangles[t]], weld[triangles[t + 1]], weld[triangles[t + 2]] };
            int part = Array.FindIndex(AircraftHangars, o => tri.All(i => Inside(o, placed[i])));
            if (part < 0 || tri.Max(i => placed[i].y) <= GroundTop) part = AircraftHangars.Length;
            parts[part].AddRange(tri);
        }

        var surface = new Mesh { name = "Aircraft Hangar Surface", subMeshCount = parts.Length };
        surface.SetVertices(vertices);
        for (int i = 0; i < parts.Length; i++) surface.SetTriangles(parts[i], i);

        var hulls = new Mesh[AircraftHangars.Length];
        for (int i = 0; i < hulls.Length; i++)
        {
            if (parts[i].Count == 0) throw new InvalidOperationException($"Hangar {i + 1}: no triangles; the Air base model has changed, measure its outline again.");
            List<int> used = parts[i].Distinct().ToList();
            hulls[i] = new Mesh { name = $"Aircraft Hangar {i + 1} Collision" };
            hulls[i].SetVertices(used.Select(v => vertices[v]).ToList());
            hulls[i].SetTriangles(parts[i].Select(v => used.IndexOf(v)).ToList(), 0);
        }

        return new VehicleMenuConfig.FacilityModel { category = VehicleMenuCategory.Aircraft, sourceMesh = source, surface = surface, hulls = hulls };
    }

    private static bool Inside(Vector2[] outline, Vector3 p)
    {
        for (int i = 0; i < outline.Length; i++)
        {
            Vector2 a = outline[i], e = (outline[(i + 1) % outline.Length] - a).normalized;
            if (e.x * (p.z - a.y) - e.y * (p.x - a.x) > OutlineMargin) return false; // outlines run clockwise
        }

        return true;
    }
}
