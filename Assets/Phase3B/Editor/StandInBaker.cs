// SCRATCH PROTOTYPE (Phase 3B): generates the stand-in meshes. Originals are only read; output goes to Phase3B/Generated.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

public static class StandInBaker
{
    private const string Out = "Assets/Phase3B/Generated";
    private const string MeshAsset = Out + "/StandInMeshes.asset";
    internal const string CatalogueAsset = Out + "/Resources/" + StandInCatalogue.ResourcePath + ".asset";

    internal sealed class Source { public Mesh mesh; public Material material; public int budget; public Vector3 up; public string usedBy; }

    public static void BakeLod3Batch() { Run(() => Bake()); }
    public static void BakeLod2Batch() { Run(StandInLod2.Bake); }

    private static void Run(Action bake)
    {
        try { bake(); EditorApplication.Exit(0); }
        catch (Exception e) { Debug.LogException(e); EditorApplication.Exit(1); }
    }

    /// <summary>Stage A. Clears the LOD 2 entries: run StandInLod2.Bake afterwards.</summary>
    public static void Bake()
    {
        Directory.CreateDirectory(Out + "/Resources");
        List<Source> sources = Collect();
        AssetDatabase.DeleteAsset(MeshAsset);
        StandInCatalogue cat = AssetDatabase.LoadAssetAtPath<StandInCatalogue>(CatalogueAsset);
        if (cat == null) { cat = ScriptableObject.CreateInstance<StandInCatalogue>(); AssetDatabase.CreateAsset(cat, CatalogueAsset); }
        cat.entries.Clear();
        string matPath = Out + "/StandIn.mat";
        Material mat = AssetDatabase.LoadAssetAtPath<Material>(matPath);
        if (mat == null) { mat = new Material(Shader.Find("Hidden/Ironveil/Phase3B/StandIn")) { enableInstancing = true }; AssetDatabase.CreateAsset(mat, matPath); }
        cat.standInMaterial = mat;
        bool first = true;
        var csv = new StringBuilder("mesh,used_by,source_tris,lod3_tris,lod3_verts\n");
        var maps = new Dictionary<Material, Maps>();
        foreach (Source s in sources)
        {
            if (!maps.TryGetValue(s.material, out Maps m)) maps.Add(s.material, m = new Maps(s.material));
            var g = new Geometry(s.mesh);
            Mesh low = FromAbove(g, m, s.up, s.budget);
            low.name = s.mesh.name + " LOD3";
            Add(low, ref first);
            var e = new StandInCatalogue.Entry { source = s.mesh, lod3 = low, sourceTriangles = g.tris.Length / 3, lod3Triangles = (int)low.GetIndexCount(0) / 3 };
            cat.entries.Add(e);
            csv.AppendLine($"\"{s.mesh.name}\",\"{s.usedBy}\",{e.sourceTriangles},{e.lod3Triangles},{low.vertexCount}");
        }

        EditorUtility.SetDirty(cat);
        AssetDatabase.SaveAssets();
        File.WriteAllText("C:/Users/sijaa/Ironveil-Reports/ph3b-20261217/data/standins_lod3.csv", csv.ToString());
        Debug.Log($"[PH3B] BAKED {cat.entries.Count} meshes, {cat.entries.Sum(x => x.sourceTriangles)} -> LOD3 {cat.entries.Sum(x => x.lod3Triangles)} triangles");
    }

    private static void Add(Mesh m, ref bool first)
    {
        if (first) AssetDatabase.CreateAsset(m, MeshAsset); else AssetDatabase.AddObjectToAsset(m, MeshAsset);
        first = false;
    }

    /// <summary>Every mesh of the base, hangar, building and unit prefabs, once.</summary>
    internal static List<Source> Collect()
    {
        var found = new Dictionary<Mesh, Source>();
        foreach (string path in AssetDatabase.FindAssets("t:Prefab", new[] { "Assets/Prefabs" }).Select(AssetDatabase.GUIDToAssetPath).OrderBy(x => x))
        {
            GameObject go = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            bool structure = path.Contains("/BaseFoundations/") || path.Contains("Hangar") || path.Contains(" Base.prefab");
            bool flak = path.Contains(" Flak.prefab"), unit = path.Contains("/Units/");
            MeshRenderer[] rs = go.GetComponentsInChildren<MeshRenderer>(true);
            foreach (MeshRenderer r in rs)
            {
                MeshFilter f = r.GetComponent<MeshFilter>();
                if (f == null || f.sharedMesh == null || r.sharedMaterial == null) continue;
                if (f.sharedMesh.subMeshCount != 1 || r.sharedMaterials.Length != 1) { Debug.LogWarning($"[PH3B] skipped {path} {f.sharedMesh.name}: several materials"); continue; }
                if (!AssetDatabase.Contains(f.sharedMesh) || AssetDatabase.GetAssetPath(f.sharedMesh).StartsWith("Library")) continue;
                int budget = structure ? 12 : flak || unit ? 4 : 6;
                if (found.TryGetValue(f.sharedMesh, out Source s)) { s.budget = Mathf.Max(s.budget, budget); continue; }
                found.Add(f.sharedMesh, new Source { mesh = f.sharedMesh, material = r.sharedMaterial, budget = budget, up = r.transform.InverseTransformDirection(Vector3.up).normalized, usedBy = Path.GetFileNameWithoutExtension(path) });
            }
        }

        return found.Values.ToList();
    }

    // ---- reading the original

    internal sealed class Geometry
    {
        public Vector3[] p, n; public Vector2[] uv; public int[] tris; public Bounds bounds;
        public Geometry(Mesh m)
        {
            using (Mesh.MeshDataArray a = MeshUtility.AcquireReadOnlyMeshData(m))
            {
                Mesh.MeshData d = a[0];
                var v = new Unity.Collections.NativeArray<Vector3>(d.vertexCount, Unity.Collections.Allocator.Temp);
                d.GetVertices(v); p = v.ToArray();
                d.GetNormals(v); n = v.ToArray();
                v.Dispose();
                var t = new Unity.Collections.NativeArray<Vector2>(d.vertexCount, Unity.Collections.Allocator.Temp);
                if (d.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.TexCoord0)) d.GetUVs(0, t);
                uv = t.ToArray(); t.Dispose();
                var i = new Unity.Collections.NativeArray<int>(d.GetSubMesh(0).indexCount, Unity.Collections.Allocator.Temp);
                d.GetIndices(i, 0); tris = i.ToArray(); i.Dispose();
            }

            bounds = m.bounds;
        }
    }

    /// <summary>The original material's maps, read back at 512 px through the graphics card (the textures stay unreadable).</summary>
    internal sealed class Maps
    {
        private const int Size = 512;
        private readonly Color[] colour, metal, ao;
        private readonly Color tint; private readonly float metallic, smoothness, occlusion;

        public Maps(Material m)
        {
            tint = m.HasProperty("_BaseColor") ? m.GetColor("_BaseColor").linear : Color.white;
            colour = Read(m, "_BaseMap", true);
            metal = Read(m, "_MetallicGlossMap", false);
            ao = Read(m, "_OcclusionMap", false);
            metallic = m.HasProperty("_Metallic") ? m.GetFloat("_Metallic") : 0f;
            smoothness = m.HasProperty("_Smoothness") ? m.GetFloat("_Smoothness") : 0.5f;
            occlusion = m.HasProperty("_OcclusionStrength") ? m.GetFloat("_OcclusionStrength") : 1f;
        }

        private static Color[] Read(Material m, string name, bool srgb)
        {
            Texture t = m.HasProperty(name) ? m.GetTexture(name) : null;
            if (t == null) return null;
            RenderTexture rt = RenderTexture.GetTemporary(Size, Size, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear), old = RenderTexture.active;
            Graphics.Blit(t, rt);
            RenderTexture.active = rt;
            var copy = new Texture2D(Size, Size, TextureFormat.RGBAFloat, false, true);
            copy.ReadPixels(new Rect(0, 0, Size, Size), 0, 0);
            RenderTexture.active = old;
            RenderTexture.ReleaseTemporary(rt);
            Color[] c = copy.GetPixels(); // linear values: the sRGB texture was decoded while sampling
            Object.DestroyImmediate(copy);
            return c;
        }

        private static Color At(Color[] c, Vector2 uv)
        {
            int x = Mathf.Clamp((int)(Mathf.Repeat(uv.x, 1f) * Size), 0, Size - 1), y = Mathf.Clamp((int)(Mathf.Repeat(uv.y, 1f) * Size), 0, Size - 1);
            return c[y * Size + x];
        }

        /// <summary>Linear colour (rgb) with metallic in a; smoothness and occlusion separately.</summary>
        public void Sample(Vector2 uv, out Vector4 colourMetal, out Vector2 smoothOcclusion)
        {
            Color c = colour != null ? At(colour, uv) : Color.white;
            float mt = metallic, sm = smoothness;
            if (metal != null) { Color g = At(metal, uv); mt = g.r; sm = g.a * smoothness; }
            colourMetal = new Vector4(c.r * tint.r, c.g * tint.g, c.b * tint.b, mt);
            smoothOcclusion = new Vector2(sm, ao != null ? Mathf.Lerp(1f, At(ao, uv).g, occlusion) : 1f);
        }
    }

    // ---- LOD 3: the model seen from above, as a coarse grid of heights and colours with sides down to its foot

    private const int Fine = 8; // samples per grid cell and axis

    internal static Mesh FromAbove(Geometry g, Maps maps, Vector3 up, int cellsAlong)
    {
        // a frame with z = up; the two ground axes follow the mesh's own axes
        Vector3 x = Mathf.Abs(up.x) > 0.7f ? Vector3.up : Vector3.right;
        x = Vector3.ProjectOnPlane(x, up).normalized;
        Vector3 y = Vector3.Cross(up, x);
        var q = new Vector3[g.p.Length];
        Vector3 min = Vector3.positiveInfinity, max = Vector3.negativeInfinity;
        foreach (int i in g.tris)
        {
            q[i] = new Vector3(Vector3.Dot(g.p[i], x), Vector3.Dot(g.p[i], y), Vector3.Dot(g.p[i], up));
            min = Vector3.Min(min, q[i]); max = Vector3.Max(max, q[i]);
        }

        Vector3 size = max - min;
        float cell = Mathf.Max(size.x, size.y) / cellsAlong;
        int nx = Mathf.Max(1, Mathf.RoundToInt(size.x / cell)), ny = Mathf.Max(1, Mathf.RoundToInt(size.y / cell));
        int w = nx * Fine, h = ny * Fine;
        float sx = Mathf.Max(size.x, 1e-6f) / w, sy = Mathf.Max(size.y, 1e-6f) / h;
        var top = Enumerable.Repeat(float.NegativeInfinity, w * h).ToArray();
        var cm = new Vector4[w * h]; var so = new Vector2[w * h]; var nor = new Vector3[w * h];
        for (int t = 0; t < g.tris.Length; t += 3)
        {
            int a = g.tris[t], b = g.tris[t + 1], c = g.tris[t + 2];
            var A = new Vector2((q[a].x - min.x) / sx, (q[a].y - min.y) / sy); var B = new Vector2((q[b].x - min.x) / sx, (q[b].y - min.y) / sy); var C = new Vector2((q[c].x - min.x) / sx, (q[c].y - min.y) / sy);
            float det = (B.x - A.x) * (C.y - A.y) - (C.x - A.x) * (B.y - A.y);
            if (Mathf.Abs(det) < 1e-9f) continue;
            int x0 = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(A.x, B.x, C.x))), x1 = Mathf.Min(w - 1, Mathf.CeilToInt(Mathf.Max(A.x, B.x, C.x)));
            int y0 = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(A.y, B.y, C.y))), y1 = Mathf.Min(h - 1, Mathf.CeilToInt(Mathf.Max(A.y, B.y, C.y)));
            for (int j = y0; j <= y1; j++)
                for (int i = x0; i <= x1; i++)
                {
                    float px = i + 0.5f - A.x, py = j + 0.5f - A.y;
                    float v = (px * (C.y - A.y) - (C.x - A.x) * py) / det, u = ((B.x - A.x) * py - px * (B.y - A.y)) / det, k = 1f - u - v;
                    if (u < 0f || v < 0f || k < 0f) continue;
                    float z = q[a].z * k + q[b].z * v + q[c].z * u;
                    int s = j * w + i;
                    if (z <= top[s]) continue;
                    top[s] = z;
                    maps.Sample(g.uv[a] * k + g.uv[b] * v + g.uv[c] * u, out cm[s], out so[s]);
                    Vector3 n = g.n[a] * k + g.n[b] * v + g.n[c] * u;
                    nor[s] = Vector3.Dot(n, up) < 0f ? -n : n; // two-sided surfaces are lit from the side that is seen
                }
        }

        // one vertex per grid corner, at the middle of the covered samples around it
        var P = new List<Vector3>(); var N = new List<Vector3>(); var K = new List<Color32>(); var S = new List<Vector2>(); var I = new List<int>();
        var at = new int[(nx + 1) * (ny + 1)];
        for (int gy = 0; gy <= ny; gy++)
            for (int gx = 0; gx <= nx; gx++)
            {
                float n = 0f, z = 0f; Vector2 mid = Vector2.zero, s2 = Vector2.zero; Vector4 c4 = Vector4.zero; Vector3 no = Vector3.zero;
                for (int j = gy * Fine - Fine / 2; j < gy * Fine + Fine / 2; j++)
                    for (int i = gx * Fine - Fine / 2; i < gx * Fine + Fine / 2; i++)
                    {
                        if (i < 0 || j < 0 || i >= w || j >= h || float.IsNegativeInfinity(top[j * w + i])) continue;
                        int s = j * w + i;
                        n++; z += top[s]; mid += new Vector2(i + 0.5f, j + 0.5f); c4 += cm[s]; s2 += so[s]; no += nor[s];
                    }

                int id = gy * (nx + 1) + gx;
                at[id] = -1;
                if (n < 3f) continue;
                mid /= n;
                // outer corners reach the real edge instead of the middle of their samples
                if (gx == 0) mid.x = Edge(top, w, h, mid, 0); else if (gx == nx) mid.x = Edge(top, w, h, mid, 1);
                if (gy == 0) mid.y = Edge(top, w, h, mid, 2); else if (gy == ny) mid.y = Edge(top, w, h, mid, 3);
                at[id] = P.Count;
                P.Add(x * (min.x + mid.x * sx) + y * (min.y + mid.y * sy) + up * (z / n));
                N.Add(no.sqrMagnitude > 1e-10f ? no.normalized : up);
                Color col = new Color(c4.x / n, c4.y / n, c4.z / n).gamma; col.a = c4.w / n;
                K.Add(col); S.Add(s2 / n);
            }

        var edges = new Dictionary<(int, int), int>();
        void Tri(int a, int b, int c)
        {
            I.Add(a); I.Add(b); I.Add(c);
            foreach ((int, int) e in new[] { (a, b), (b, c), (c, a) })
                if (edges.ContainsKey((e.Item2, e.Item1))) edges.Remove((e.Item2, e.Item1)); else edges[e] = 1;
        }

        for (int gy = 0; gy < ny; gy++)
            for (int gx = 0; gx < nx; gx++)
            {
                int covered = 0;
                for (int j = gy * Fine; j < (gy + 1) * Fine; j++) for (int i = gx * Fine; i < (gx + 1) * Fine; i++) if (!float.IsNegativeInfinity(top[j * w + i])) covered++;
                if (covered < Fine * Fine * 0.3f) continue;
                int a = at[gy * (nx + 1) + gx], b = at[gy * (nx + 1) + gx + 1], c = at[(gy + 1) * (nx + 1) + gx + 1], d = at[(gy + 1) * (nx + 1) + gx];
                if (a >= 0 && b >= 0 && c >= 0) Tri(a, b, c); else if (a >= 0 && b >= 0 && d >= 0) Tri(a, b, d);
                if (a >= 0 && c >= 0 && d >= 0) Tri(a, c, d); else if (b >= 0 && c >= 0 && d >= 0) Tri(b, c, d);
            }

        if (I.Count == 0) // thinner than the grid (a barrel): a plain strip over the box
        {
            Color col = Color.gray; Vector2 s2 = new Vector2(.5f, 1f); Vector4 c4 = Vector4.zero; int n = 0;
            for (int s = 0; s < w * h; s++) if (!float.IsNegativeInfinity(top[s])) { c4 += cm[s]; n++; }
            if (n > 0) { col = new Color(c4.x / n, c4.y / n, c4.z / n).gamma; col.a = c4.w / n; }
            P.Clear(); N.Clear(); K.Clear(); S.Clear(); edges.Clear();
            for (int k = 0; k < 4; k++) { P.Add(x * (k == 0 || k == 3 ? min.x : max.x) + y * (k < 2 ? min.y : max.y) + up * max.z); N.Add(up); K.Add(col); S.Add(s2); }
            Tri(0, 1, 2); Tri(0, 2, 3);
        }

        // sides: every outline edge goes straight down to the model's foot, lit as a side
        var foot = new Dictionary<int, int>();
        int Foot(int v)
        {
            if (foot.TryGetValue(v, out int f)) return f;
            foot.Add(v, f = P.Count);
            P.Add(P[v] + up * (min.z - Vector3.Dot(P[v], up)));
            N.Add((Vector3.ProjectOnPlane(P[v] - g.bounds.center, up).normalized + up * 0.3f).normalized);
            K.Add(K[v]); S.Add(S[v]);
            return f;
        }

        if (size.z > 0.08f * Mathf.Max(size.x, size.y))
            foreach ((int, int) e in edges.Keys.ToList()) { int a = Foot(e.Item1), b = Foot(e.Item2); I.AddRange(new[] { e.Item1, a, e.Item2, e.Item2, a, b }); }

        var m = new Mesh { vertices = P.ToArray(), normals = N.ToArray(), colors32 = K.ToArray(), uv = S.ToArray(), triangles = I.ToArray() };
        m.bounds = g.bounds;
        m.UploadMeshData(false);
        return m;
    }

    /// <summary>First (or last) covered sample along the row or column through a point.</summary>
    private static float Edge(float[] top, int w, int h, Vector2 p, int side)
    {
        int i = Mathf.Clamp((int)p.x, 0, w - 1), j = Mathf.Clamp((int)p.y, 0, h - 1);
        bool Hit(int a, int b) => !float.IsNegativeInfinity(top[b * w + a]);
        if (side == 0) { for (int a = 0; a < w; a++) if (Hit(a, j)) return a; return p.x; }
        if (side == 1) { for (int a = w - 1; a >= 0; a--) if (Hit(a, j)) return a + 1; return p.x; }
        if (side == 2) { for (int b = 0; b < h; b++) if (Hit(i, b)) return b; return p.y; }
        for (int b = h - 1; b >= 0; b--) if (Hit(i, b)) return b + 1;
        return p.y;
    }
}
