using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Bakes the silhouettes of every aircraft in the catalogue, seen from above, as distance fields into one small texture, and
/// creates the shadow material (AircraftShadows). Run it again when an aircraft is added or its model changes.
/// </summary>
public static class AircraftShadowBuilder
{
    private const string Folder = "Assets/Data/Units/WW2/Aircraft/";
    private const string TextureAsset = Folder + "Aircraft Shadow Shapes.asset", MaterialAsset = Folder + "Aircraft Shadows.mat";
    private const int Cell = 256, Columns = 4;

    [MenuItem("IRONVEIL/Units/Bake Aircraft Shadows")]
    public static void Bake()
    {
        var catalog = AssetDatabase.LoadAssetAtPath<AircraftCatalog>("Assets/Data/Units/Resources/" + AircraftCatalog.ResourcePath + ".asset");
        int rows = Mathf.CeilToInt(catalog.entries.Count / (float)Columns);
        var pixels = new Color32[Cell * Columns * Cell * rows];
        for (int i = 0; i < catalog.entries.Count; i++)
        {
            AircraftCatalog.Entry e = catalog.entries[i];
            byte[] field = Silhouette(e.definition.prefab, out float size);
            e.shadowCell = i;
            e.shadowSize = size;
            for (int y = 0; y < Cell; y++)
            for (int x = 0; x < Cell; x++)
            {
                byte v = field[y * Cell + x];
                pixels[((i / Columns) * Cell + y) * Cell * Columns + (i % Columns) * Cell + x] = new Color32(v, v, v, 255);
            }
        }

        var baked = new Texture2D(Cell * Columns, Cell * rows, TextureFormat.R8, true, true);
        baked.SetPixels32(pixels);
        baked.Apply(true, false);
        baked.name = "Aircraft Shadow Shapes";
        baked.wrapMode = TextureWrapMode.Clamp;
        baked.filterMode = FilterMode.Trilinear;
        var texture = AssetDatabase.LoadAssetAtPath<Texture2D>(TextureAsset);
        if (texture == null)
        {
            AssetDatabase.CreateAsset(baked, TextureAsset);
            texture = baked;
        }
        else
        {
            EditorUtility.CopySerialized(baked, texture);
            Object.DestroyImmediate(baked);
        }

        Shader shader = Shader.Find("Ironveil/AircraftShadows");
        var material = AssetDatabase.LoadAssetAtPath<Material>(MaterialAsset);
        if (material == null) AssetDatabase.CreateAsset(material = new Material(shader), MaterialAsset);
        material.shader = shader;
        material.enableInstancing = true;
        material.SetTexture("_MainTex", texture);
        material.SetFloat("_Columns", Columns);
        material.SetFloat("_Rows", rows);
        EditorUtility.SetDirty(material);
        EditorUtility.SetDirty(texture);
        catalog.shadowMaterial = material;
        EditorUtility.SetDirty(catalog);
        AssetDatabase.SaveAssets();
        Debug.Log($"[AIRCRAFT] {catalog.entries.Count} shadows baked, {Cell * Columns} x {Cell * rows}");
    }

    /// <summary>Distance field (128 = outline, more = inside) of the prefab from above; <paramref name="size"/> = world width of the cell.</summary>
    private static byte[] Silhouette(GameObject prefab, out float size)
    {
        Transform root = prefab.transform;
        var points = new List<Vector2>();
        var triangles = new List<int>();
        foreach (MeshFilter f in prefab.GetComponentsInChildren<MeshFilter>(true))
        {
            var g = new StandInBaker.Geometry(f.sharedMesh);
            int first = points.Count;
            Matrix4x4 m = Matrix4x4.Scale(root.localScale) * root.worldToLocalMatrix * f.transform.localToWorldMatrix;
            foreach (Vector3 v in g.p)
            {
                Vector3 w = m.MultiplyPoint3x4(v);
                points.Add(new Vector2(w.x, w.z));
            }

            foreach (int t in g.tris) triangles.Add(first + t);
        }

        float reach = 0f;
        foreach (Vector2 p in points) reach = Mathf.Max(reach, Mathf.Abs(p.x), Mathf.Abs(p.y));
        size = 2f * (reach + AircraftShadows.FieldWidth * 1.1f);
        var inside = new bool[Cell * Cell];
        float scale = Cell / size;
        for (int i = 0; i < triangles.Count; i += 3)
            Fill(inside, At(points[triangles[i]], scale), At(points[triangles[i + 1]], scale), At(points[triangles[i + 2]], scale));

        int spread = Mathf.CeilToInt(AircraftShadows.FieldWidth * scale);
        var field = new byte[Cell * Cell];
        for (int y = 0; y < Cell; y++)
        for (int x = 0; x < Cell; x++)
        {
            bool self = inside[y * Cell + x];
            int best = spread * spread;
            for (int b = Mathf.Max(0, y - spread); b <= Mathf.Min(Cell - 1, y + spread); b++)
            for (int a = Mathf.Max(0, x - spread); a <= Mathf.Min(Cell - 1, x + spread); a++)
                if (inside[b * Cell + a] != self) best = Mathf.Min(best, (a - x) * (a - x) + (b - y) * (b - y));
            float d = (Mathf.Sqrt(best) - 0.5f) / (AircraftShadows.FieldWidth * scale);
            field[y * Cell + x] = (byte)Mathf.RoundToInt(255f * Mathf.Clamp01(0.5f + (self ? 0.5f : -0.5f) * d));
        }

        return field;
    }

    private static Vector2 At(Vector2 p, float scale) => p * scale + Vector2.one * (Cell * 0.5f);

    private static void Fill(bool[] inside, Vector2 a, Vector2 b, Vector2 c)
    {
        int x0 = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(a.x, Mathf.Min(b.x, c.x)) - 0.5f)), x1 = Mathf.Min(Cell - 1, Mathf.CeilToInt(Mathf.Max(a.x, Mathf.Max(b.x, c.x))));
        int y0 = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(a.y, Mathf.Min(b.y, c.y)) - 0.5f)), y1 = Mathf.Min(Cell - 1, Mathf.CeilToInt(Mathf.Max(a.y, Mathf.Max(b.y, c.y))));
        float area = Cross(a, b, c);
        if (Mathf.Abs(area) < 1e-6f) return;
        for (int y = y0; y <= y1; y++)
        for (int x = x0; x <= x1; x++)
        {
            var p = new Vector2(x + 0.5f, y + 0.5f);
            if (Cross(a, b, p) / area >= 0f && Cross(b, c, p) / area >= 0f && Cross(c, a, p) / area >= 0f) inside[y * Cell + x] = true;
        }
    }

    private static float Cross(Vector2 a, Vector2 b, Vector2 p) => (b.x - a.x) * (p.y - a.y) - (b.y - a.y) * (p.x - a.x);
}
