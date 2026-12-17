// SCRATCH PROTOTYPE (Phase 3B): original / stand-in pairs under MainBuild's lighting, camera angle and distance fog.
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class StandInSheet
{
    private const string Shots = "C:/Users/sijaa/Ironveil-Reports/ph3b-20261217/shots/";

    public static void Lod3Batch() => Make(3, 11f);
    public static void Lod2Batch() { Make(2, 12f); Make(2, 40f); Make(32, 12f); }

    /// <param name="level">3 or 2: original against that level; 32: LOD 2 against LOD 3 at the switching size.</param>
    private static void Make(int level, float px)
    {
        EditorSceneManager.OpenScene("Assets/Scenes/Ironveil - MainBuild.unity");
        foreach (Camera c in Object.FindObjectsByType<Camera>(FindObjectsInactive.Include)) c.gameObject.SetActive(false);
        foreach (Canvas c in Object.FindObjectsByType<Canvas>(FindObjectsInactive.Include)) c.gameObject.SetActive(false);
        var cat = AssetDatabase.LoadAssetAtPath<StandInCatalogue>("Assets/Phase3B/Generated/Resources/Phase3BStandIns.asset");
        var entry = cat.entries.ToDictionary(e => e.source);
        string[] prefabs = AssetDatabase.FindAssets("t:Prefab", new[] { "Assets/Prefabs/BaseFoundations", "Assets/Prefabs/Buildings", "Assets/Prefabs/Units" })
            .Select(AssetDatabase.GUIDToAssetPath).Where(p => !p.Contains("Reserved")).Concat(AssetDatabase.FindAssets("t:Prefab", new[] { "Assets/Prefabs" }).Select(AssetDatabase.GUIDToAssetPath).Where(p => p.EndsWith(" Base.prefab") || p.EndsWith("Hangar.prefab"))).Distinct().OrderBy(x => x).ToArray();

        var camera = new GameObject("Sheet camera").AddComponent<Camera>();
        camera.orthographic = true; camera.nearClipPlane = 0.3f; camera.farClipPlane = 2500f;
        camera.clearFlags = CameraClearFlags.SolidColor; camera.backgroundColor = new Color(.45f, .5f, .56f);
        camera.transform.rotation = Quaternion.Euler(60f, 0f, 0f);
        const int cell = 64, columns = 12;
        int big = 4; // the second picture has four times the size
        int rows = Mathf.CeilToInt(prefabs.Length / (float)(columns / 2));
        var small = new Texture2D(columns * cell, rows * cell, TextureFormat.RGB24, false);
        var large = new Texture2D(columns * cell * 2, rows * cell * 2, TextureFormat.RGB24, false);
        for (int i = 0; i < 3; i++) Render(camera, Vector3.up * 2000f, 1f, px, cell); // the first picture is drawn before the reflection is ready
        var csv = new StringBuilder("prefab,level,px,original_r,g,b,standin_r,g,b,original_cover,standin_cover\n");
        for (int i = 0; i < prefabs.Length; i++)
        {
            var go = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(prefabs[i]));
            go.transform.position = new Vector3(0f, 2000f, 0f);
            MeshRenderer[] rs = go.GetComponentsInChildren<MeshRenderer>().Where(r => r.sharedMaterial != null && r.GetComponent<MeshFilter>().sharedMesh != null).ToArray();
            Bounds b = rs[0].bounds; foreach (MeshRenderer r in rs) b.Encapsulate(r.bounds);
            float diameter = b.size.magnitude;
            var pics = new Color[2][]; var bigPics = new Color[2][];
            for (int side = 0; side < 2; side++)
            {
                int shown = level == 32 ? (side == 0 ? 2 : 3) : side == 0 ? 0 : level;
                var extra = new List<GameObject>();
                foreach (MeshRenderer r in rs)
                {
                    Mesh mesh = r.GetComponent<MeshFilter>().sharedMesh;
                    r.forceRenderingOff = shown != 0 && entry.ContainsKey(mesh);
                    if (shown == 0 || !entry.TryGetValue(mesh, out StandInCatalogue.Entry e)) continue;
                    if (shown == 3 && Vector3.Scale(r.localBounds.size, r.transform.lossyScale).magnitude < 0.3f * diameter) continue;
                    var s = new GameObject("s"); extra.Add(s);
                    s.transform.SetParent(r.transform, false);
                    s.AddComponent<MeshFilter>().sharedMesh = shown == 3 ? e.lod3 : e.lod2;
                    s.AddComponent<MeshRenderer>().sharedMaterial = cat.standInMaterial;
                }

                pics[side] = Render(camera, b.center, diameter, px, cell);
                bigPics[side] = Render(camera, b.center, diameter, 96f, cell * 2);
                foreach (GameObject g in extra) Object.DestroyImmediate(g);
            }

            int cx = i % (columns / 2) * 2, cy = rows - 1 - i / (columns / 2);
            for (int side = 0; side < 2; side++)
            {
                small.SetPixels((cx + side) * cell, cy * cell, cell, cell, pics[side]);
                large.SetPixels((cx + side) * cell * 2, cy * cell * 2, cell * 2, cell * 2, bigPics[side]);
            }

            csv.AppendLine($"\"{Path.GetFileNameWithoutExtension(prefabs[i])}\",{level},{px},{Mean(pics[0])},{Mean(pics[1])},{Cover(pics[0])},{Cover(pics[1])}");
            Object.DestroyImmediate(go);
        }

        File.WriteAllBytes($"{Shots}sheet_lod{level}_{px:0}px.png", small.EncodeToPNG());
        File.WriteAllBytes($"{Shots}sheet_lod{level}_{px:0}px_enlarged.png", large.EncodeToPNG());
        File.WriteAllText($"{Shots}../data/sheet_lod{level}_{px:0}px.csv", csv.ToString());
        Debug.Log($"[PH3B] sheet lod {level} at {px} px: {prefabs.Length} prefabs");
    }

    private static Color[] Render(Camera c, Vector3 centre, float diameter, float px, int size)
    {
        var rt = new RenderTexture(size, size, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
        c.orthographicSize = diameter * size / (2f * px);
        c.transform.position = centre - c.transform.forward * 600f;
        c.targetTexture = rt;
        c.Render();
        RenderTexture.active = rt;
        var t = new Texture2D(size, size, TextureFormat.RGB24, false);
        t.ReadPixels(new Rect(0, 0, size, size), 0, 0);
        Color[] p = t.GetPixels();
        RenderTexture.active = null; c.targetTexture = null;
        Object.DestroyImmediate(t); rt.Release(); Object.DestroyImmediate(rt);
        return p;
    }

    private static bool Object_(Color c, Color bg) => Mathf.Abs(c.r - bg.r) + Mathf.Abs(c.g - bg.g) + Mathf.Abs(c.b - bg.b) > 0.04f;
    private static string Mean(Color[] p)
    {
        Color[] o = p.Where(c => Object_(c, p[0])).ToArray();
        return o.Length == 0 ? "0,0,0" : $"{o.Average(c => c.r) * 255:0},{o.Average(c => c.g) * 255:0},{o.Average(c => c.b) * 255:0}";
    }
    private static int Cover(Color[] p) => p.Count(c => Object_(c, p[0]));
}
