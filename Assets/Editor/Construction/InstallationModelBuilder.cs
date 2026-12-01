using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Row 2 Boxes 4-6: builds the six installation prefabs (Jammer Tower, Sight Tower, Detector; L1 and L2) from the
/// imported Tripo FBX files, which are never modified. Each mesh is split (InstallationMeshSplitter) into a static
/// structure and separate moving parts; every moving part hangs from its own pivot transform on its rotation axis and is
/// driven by InstallationAnimator. Every cut between parts is an EXACT horizontal plane cut closed by a flat cap.
///
///   Jammer Tower  the rings are separate pieces in the mesh -> Static + Ring (L1) / Ring Lower + Ring Upper (L2); spin.
///   Detector      Static + Mast + Dish. The dish (everything above the pedestal neck plane) spins through 360 degrees.
///                 The mast pole (with its collar) is cut above its plinth and moved straight away from the dish axis by
///                 the smallest offset that gives the full spin a clearance of at least DetectorClearanceMargin. The
///                 plinth itself is never cut out of the base block: where the move is larger than the plinth can carry
///                 (L1), the plinth's outer half is duplicated with the mast, so the plinth simply reads as longer.
///   Sight Tower   L2: Static + Camera (the roof sensor above its neck plane), scanning +-45 degrees. L1 has no camera:
///                 the L2 camera is mounted on the L1 roof (largest scale and mount nearest the roof centre that clear the
///                 L1 antennas over the whole scan and sit on the roof); the L1 tower itself is unchanged.
///
/// Prefab layout (root identity rotation and unit scale, so BuildingPlacement places it like every other building):
///   root [InstallationAnimator]
///     Static            mesh child with the FBX import rotation (X 270)
///     Mast              (Detector) moved static part
///     <Part> Pivot      on the rotation axis, identity rotation -> <Part> mesh child (X 270)
/// All lengths are model units (the model is 1.0 tall) in the imported mesh space (z up, -y = model front).
/// </summary>
public static class InstallationModelBuilder
{
    public enum Kind { JammerTower, SightTower, Detector }

    public const float DetectorClearanceMargin = 0.02f;
    public const float SightClearanceMargin = 0.015f;
    public const float SampleSpacing = 0.004f;
    public const float MaxMountFloat = 0.02f;
    /// <summary>The duplicated plinth half sits this much higher than the original, so the coplanar tops never z-fight.</summary>
    public const float PlinthCopyLift = 0.002f;
    private const string ModelRoot = "Assets/TripoModels";
    private const string PrefabRoot = "Assets/Prefabs/Buildings";
    private static readonly Quaternion ImportRotation = Quaternion.Euler(270f, 0f, 0f);

    public sealed class Spec
    {
        public Kind kind;
        public int level;
        public string displayName;
        // Detector
        public Vector2 mastGuess;
        public float neckZ;
        /// <summary>Height of the cut that frees the mast pole; negative = automatic (top of the plinth/buttress).</summary>
        public float poleClipZ = -1f;
        /// <summary>Largest horizontal reach of the pole and collar above the cut.</summary>
        public float poleRadius;
        /// <summary>Duplicate the plinth's outer half with the moved mast (needed when the move exceeds the plinth top).</summary>
        public bool copyPlinth;
        public float plinthHalfSize;
        /// <summary>The duplicated base (collar + plinth below the pole cut) excludes triangles at x >= copyMaxX (the block face it is fused to).</summary>
        public float copyMaxX = float.PositiveInfinity;
        // Sight Tower (L2 camera extraction)
        public Vector2 cameraCentre;
        public float cameraMinZ, cameraRadius;

        public string Folder => $"Level {level} {displayName}";
        public string ModelFolder => $"{ModelRoot}/{Folder}";
        public string SplitFolder => $"{ModelFolder}/Split";
        public string PrefabPath => $"{PrefabRoot}/Level {level}/{Folder}.prefab";
    }

    public static readonly Spec[] Specs =
    {
        new Spec { kind = Kind.JammerTower, level = 1, displayName = "Jammer Tower" },
        new Spec { kind = Kind.JammerTower, level = 2, displayName = "Jammer Tower" },
        new Spec { kind = Kind.SightTower, level = 2, displayName = "Sight Tower", cameraCentre = new Vector2(0.015f, 0.03f), cameraMinZ = 0.863f, cameraRadius = 0.13f },
        new Spec { kind = Kind.SightTower, level = 1, displayName = "Sight Tower" },
        new Spec { kind = Kind.Detector, level = 1, displayName = "Detector", mastGuess = new Vector2(-0.332f, -0.211f), neckZ = 0.44f, poleClipZ = 0.105f, poleRadius = 0.075f, copyPlinth = true, plinthHalfSize = 0.115f },
        new Spec { kind = Kind.Detector, level = 2, displayName = "Detector", mastGuess = new Vector2(-0.362f, -0.178f), neckZ = 0.42f, poleClipZ = -1f, poleRadius = 0.06f },
    };

    public static Spec Find(Kind kind, int level) => Specs.First(s => s.kind == kind && s.level == level);

    /// <summary>The split of one model: part per triangle, part names and pivots (mesh space), plus the derived placements.</summary>
    public sealed class Analysis
    {
        public Spec spec;
        public GameObject fbx;
        public Mesh sourceMesh;
        public Material material;
        public InstallationMeshSplitter.SourceMesh original;
        public InstallationMeshSplitter.SourceMesh source; // after the exact cuts
        public int splitTriangles;
        public int[] partOf;
        public List<string> partNames = new List<string>();
        public List<Vector3> pivots = new List<Vector3>();
        public List<int> unassignedIslands = new List<int>();
        public StringBuilder log = new StringBuilder();

        // Detector
        public Vector2 dishAxis, mastAxis;
        public float neckRadius, neckZ, poleClipZ;
        public Vector3 mastOffset;
        public List<int> plinthCopy = new List<int>();
        public InstallationClearance.Result dishVsMast, dishVsMastOriginal, dishVsStatic;
        public float mastFootSupported, mastFootWorstDrop;

        // Sight Tower
        public InstallationClearance.Result cameraClearance;
        public Vector3 cameraMount;      // L1: mesh-space mount point of the camera pivot
        public float cameraScale = 1f;   // L1: camera scale on the L1 roof
        public float cameraFloat;        // L1: largest gap between the camera base and the roof below it
        public Analysis cameraSource;    // L1: the L2 analysis the camera comes from

        public bool measure = true;

        public int PartIndex(string name) => partNames.IndexOf(name);
    }

    // ------------------------------------------------------------------ analysis

    public static GameObject LoadFbx(Spec spec)
    {
        string guid = AssetDatabase.FindAssets("t:Model", new[] { spec.ModelFolder }).Single();
        return AssetDatabase.LoadAssetAtPath<GameObject>(AssetDatabase.GUIDToAssetPath(guid));
    }

    /// <param name="measure">False: only the split (parts, pivots, cuts); skips the clearance searches and measurements.</param>
    public static Analysis Analyse(Spec spec, bool measure = true)
    {
        var a = new Analysis { spec = spec, fbx = LoadFbx(spec), measure = measure };
        MeshFilter mf = a.fbx.GetComponentInChildren<MeshFilter>(true);
        a.sourceMesh = mf.sharedMesh;
        a.material = mf.GetComponent<MeshRenderer>().sharedMaterial;
        a.original = InstallationMeshSplitter.SourceMesh.From(a.sourceMesh);
        a.source = a.original;
        a.partNames.Add("Static");
        a.pivots.Add(Vector3.zero);
        switch (spec.kind)
        {
            case Kind.JammerTower: a.partOf = new int[a.source.TriangleCount]; AnalyseJammer(a); break;
            case Kind.Detector: AnalyseDetector(a); break;
            case Kind.SightTower:
                if (spec.level == 2) AnalyseSightL2(a); else { a.partOf = new int[a.source.TriangleCount]; AnalyseSightL1(a); }
                break;
        }

        return a;
    }

    private static float HDist(Vector3 p, Vector2 c) => new Vector2(p.x - c.x, p.y - c.y).magnitude;

    private static void AnalyseJammer(Analysis a)
    {
        int[] comp = InstallationMeshSplitter.Components(a.source, out int count);
        var sizes = new int[count];
        foreach (int c in comp) sizes[c]++;
        int largest = Array.IndexOf(sizes, sizes.Max());
        var rings = Enumerable.Range(0, count).Where(c => c != largest)
            .Select(c => new { c, minZ = Enumerable.Range(0, comp.Length).Where(t => comp[t] == c).Min(t => a.source.Centroid(t).z) })
            .OrderBy(r => r.minZ).ToList();
        a.log.AppendLine($"  components {count}: sizes {string.Join(", ", sizes)}; static = component {largest}");
        for (int i = 0; i < rings.Count; i++)
        {
            string name = rings.Count == 1 ? "Ring" : i == 0 ? "Ring Lower" : "Ring Upper";
            int part = a.partNames.Count;
            a.partNames.Add(name);
            var verts = new List<Vector3>();
            float minZ = float.MaxValue;
            for (int t = 0; t < comp.Length; t++)
            {
                if (comp[t] != rings[i].c) continue;
                a.partOf[t] = part;
                for (int k = 0; k < 3; k++)
                {
                    Vector3 p = a.source.vertices[a.source.triangles[3 * t + k]];
                    verts.Add(p);
                    minZ = Mathf.Min(minZ, p.z);
                }
            }

            Vector2 c = InstallationClearance.CircleCentre(verts, out float radius);
            a.pivots.Add(new Vector3(c.x, c.y, minZ));
            a.log.AppendLine($"  {name}: {sizes[rings[i].c]} triangles, circle centre ({c.x:F4}, {c.y:F4}) radius {radius:F4}, base z {minZ:F4}");
        }
    }

    private static void AnalyseDetector(Analysis a)
    {
        Spec s = a.spec;
        var src0 = a.original;

        // Mast axis: centroid of the thin pole between the base and the dish rim.
        Vector2 mast = s.mastGuess;
        for (int it = 0; it < 4; it++)
        {
            var pole = src0.vertices.Where(p => p.z > 0.30f && p.z < 0.55f && HDist(p, mast) < 0.06f).ToList();
            mast = new Vector2(pole.Average(p => p.x), pole.Average(p => p.y));
        }

        a.mastAxis = mast;

        // Pole cut height: given, or the lowest height above which everything near the axis is pole (r <= 0.055).
        float clipZ = s.poleClipZ;
        if (clipZ < 0f)
        {
            for (float z = 0.05f; z < 0.45f; z += 0.005f)
            {
                bool poleOnly = src0.vertices.Where(p => p.z >= z && p.z <= 0.45f && HDist(p, mast) < 0.12f).All(p => HDist(p, mast) <= 0.055f);
                if (poleOnly) { clipZ = z + 0.002f; break; }
            }
        }

        a.poleClipZ = clipZ;

        // Exact cuts: the dish neck plane (around the neck) and the pole plane (around the mast).
        var neckBand = src0.vertices.Where(p => Mathf.Abs(p.z - s.neckZ) < 0.02f && HDist(p, mast) > 0.12f).ToList();
        Vector2 neckGuess = new Vector2((neckBand.Min(p => p.x) + neckBand.Max(p => p.x)) / 2, (neckBand.Min(p => p.y) + neckBand.Max(p => p.y)) / 2);
        var src1 = InstallationMeshSplitter.ClipHorizontal(src0, s.neckZ, neckGuess, 0.25f, out int splitNeck);
        var src = InstallationMeshSplitter.ClipHorizontal(src1, clipZ, mast, s.poleRadius + 0.02f, out int splitPole);
        a.source = src;
        a.splitTriangles = splitNeck + splitPole;
        a.partOf = new int[src.TriangleCount];

        HashSet<int> mastSet = InstallationMeshSplitter.Grow(src,
            Enumerable.Range(0, src.TriangleCount).Where(t => { Vector3 c = src.Centroid(t); return c.z > 0.30f && c.z < 0.50f && HDist(c, mast) < 0.05f; }),
            t =>
            {
                Vector3 c = src.Centroid(t);
                if (c.z < clipZ) return false;
                return HDist(c, mast) <= s.poleRadius;
            });
        HashSet<int> dishSet = InstallationMeshSplitter.Grow(src,
            Enumerable.Range(0, src.TriangleCount).Where(t => { Vector3 c = src.Centroid(t); return c.z > 0.8f && HDist(c, mast) > 0.12f; }),
            t => !mastSet.Contains(t) && src.Centroid(t).z >= s.neckZ);

        int[] islands = InstallationMeshSplitter.Components(src, out int nIslands,
            t => !mastSet.Contains(t) && !dishSet.Contains(t) && src.Centroid(t).z >= s.neckZ && HDist(src.Centroid(t), neckGuess) < 0.6f);
        for (int i = 0; i < nIslands; i++)
        {
            var cs = Enumerable.Range(0, islands.Length).Where(t => islands[t] == i).Select(t => src.Centroid(t)).ToList();
            a.unassignedIslands.Add(cs.Count);
            a.log.AppendLine($"  island above the neck kept static: {cs.Count} triangles at ({cs.Average(c => c.x):F3}, {cs.Average(c => c.y):F3}, {cs.Average(c => c.z):F3})");
        }

        a.partNames.Add("Mast"); a.partNames.Add("Dish");
        foreach (int t in mastSet) a.partOf[t] = 1;
        foreach (int t in dishSet) a.partOf[t] = 2;

        // Dish axis: circle through the exact neck cut.
        var neck = CutVertices(a, 2, 0);
        a.dishAxis = InstallationClearance.CircleCentre(neck, out _);
        a.neckRadius = neck.Max(p => HDist(p, a.dishAxis));
        a.neckZ = s.neckZ;
        a.pivots.Add(new Vector3(mast.x, mast.y, clipZ));                     // Mast (moved static part)
        a.pivots.Add(new Vector3(a.dishAxis.x, a.dishAxis.y, s.neckZ));      // Dish
        Vector2 dir = (mast - a.dishAxis).normalized;

        if (s.copyPlinth)
        {
            for (int t = 0; t < src.TriangleCount; t++)
            {
                if (a.partOf[t] != 0) continue;
                Vector3 c = src.Centroid(t);
                Vector2 d = new Vector2(c.x - mast.x, c.y - mast.y);
                if (c.z < clipZ && c.x < s.copyMaxX && Mathf.Abs(d.x) <= s.plinthHalfSize && Mathf.Abs(d.y) <= s.plinthHalfSize) a.plinthCopy.Add(t);
            }
        }

        a.log.AppendLine($"  exact cuts: neck plane z {s.neckZ:F3} ({splitNeck} triangles split), pole plane z {clipZ:F3}{(s.poleClipZ < 0f ? " (automatic)" : "")} ({splitPole} split)");
        a.log.AppendLine($"  mast axis ({mast.x:F4}, {mast.y:F4}): pole+collar {mastSet.Count} triangles{(s.copyPlinth ? $", whole plinth duplicated ({a.plinthCopy.Count} triangles)" : "")}; dish {dishSet.Count}; static {src.TriangleCount - mastSet.Count - dishSet.Count}");
        a.log.AppendLine($"  dish axis (neck circle fit) ({a.dishAxis.x:F4}, {a.dishAxis.y:F4}), neck radius {a.neckRadius:F4}, {neck.Count} cut vertices");

        if (!a.measure) return;

        // Clearance search: move the mast straight away from the dish axis.
        Mesh dish = InstallationMeshSplitter.BuildPart(src, a.partOf, 2, Vector3.zero, "tmp", false).mesh;
        Mesh mastMesh = InstallationMeshSplitter.BuildPart(src, a.partOf, 1, Vector3.zero, "tmp", false, a.plinthCopy, new Vector3(0f, 0f, PlinthCopyLift)).mesh;
        Mesh stat = InstallationMeshSplitter.BuildPart(src, a.partOf, 0, Vector3.zero, "tmp", true).mesh;
        List<Vector3> dishPts = InstallationClearance.Sample(dish, Matrix4x4.identity, SampleSpacing);
        List<Vector3> mastPts = InstallationClearance.Sample(mastMesh, Matrix4x4.identity, SampleSpacing);
        a.dishVsMastOriginal = InstallationClearance.SweptMinDistance(dishPts, mastPts, a.dishAxis, 0f, 360f);
        float offset = 0f;
        InstallationClearance.Result r = a.dishVsMastOriginal;
        while (r.distance < DetectorClearanceMargin && offset < 0.2f)
        {
            offset += 0.0025f;
            Vector3 d3 = new Vector3(dir.x, dir.y, 0f) * offset;
            r = InstallationClearance.SweptMinDistance(dishPts, mastPts.Select(p => p + d3).ToList(), a.dishAxis, 0f, 360f);
        }

        a.mastOffset = new Vector3(dir.x, dir.y, 0f) * offset;
        a.dishVsMast = r;

        // The dish against the rest of the structure (the neck contact zone, where the parts meet by design, excluded).
        float ignoreR = a.neckRadius + 0.03f, ignoreZ = s.neckZ - 0.06f;
        List<Vector3> statPts = InstallationClearance.Sample(stat, Matrix4x4.identity, SampleSpacing,
            p => !(HDist(p, a.dishAxis) <= ignoreR && p.z >= ignoreZ));
        a.dishVsStatic = InstallationClearance.SweptMinDistance(dishPts, statPts, a.dishAxis, 0f, 360f);

        // The moved pole's base must stand on structure (the plinth/buttress top, or the duplicated plinth half).
        Matrix4x4 moved = Matrix4x4.Translate(a.mastOffset);
        var foot = InstallationClearance.Sample(mastMesh, Matrix4x4.identity, SampleSpacing,
            p => p.z >= clipZ - 1e-4f && p.z < clipZ + 0.004f && HDist(p, mast) <= s.poleRadius).Select(p => p + a.mastOffset).ToList();
        int supported = 0; float worst = 0f;
        foreach (Vector3 p in foot)
        {
            float? h1 = InstallationClearance.HeightAt(stat, Matrix4x4.identity, new Vector2(p.x, p.y));
            float? h2 = s.copyPlinth ? InstallationClearance.HeightAt(mastMesh, moved, new Vector2(p.x, p.y)) : null;
            float best = Mathf.Max(h1 ?? 0f, h2.HasValue && h2.Value <= clipZ + PlinthCopyLift + 1e-4f ? h2.Value : 0f);
            float drop = p.z - best;
            if (drop <= 0.01f) supported++;
            worst = Mathf.Max(worst, drop);
        }

        a.mastFootSupported = foot.Count > 0 ? supported / (float)foot.Count : 0f;
        a.mastFootWorstDrop = worst;
        a.log.AppendLine($"  dish vs mast, full 360: original {a.dishVsMastOriginal.distance:F4} -> mast moved {offset:F4} along ({dir.x:F3}, {dir.y:F3}) -> {r.distance:F4} (margin {DetectorClearanceMargin})");
        a.log.AppendLine($"  dish vs rest of structure, full 360: {a.dishVsStatic.distance:F4}");
        a.log.AppendLine($"  moved pole base: {a.mastFootSupported:P0} of {foot.Count} base samples stand on structure within 0.01; worst gap {a.mastFootWorstDrop:F4}");
    }

    private static void AnalyseSightL2(Analysis a)
    {
        Spec s = a.spec;
        var src = InstallationMeshSplitter.ClipHorizontal(a.original, s.cameraMinZ, s.cameraCentre, s.cameraRadius + 0.02f, out int split);
        a.source = src;
        a.splitTriangles = split;
        a.partOf = new int[src.TriangleCount];
        Func<int, bool> allowed = t => { Vector3 c = src.Centroid(t); return c.z >= s.cameraMinZ && HDist(c, s.cameraCentre) <= s.cameraRadius; };
        HashSet<int> cam = InstallationMeshSplitter.Grow(src,
            Enumerable.Range(0, src.TriangleCount).Where(t => allowed(t) && src.Centroid(t).z >= s.cameraMinZ + 0.04f && HDist(src.Centroid(t), s.cameraCentre) < 0.06f), allowed);
        int[] islands = InstallationMeshSplitter.Components(src, out int n, t => allowed(t) && !cam.Contains(t));
        for (int i = 0; i < n; i++) a.unassignedIslands.Add(islands.Count(x => x == i));
        a.partNames.Add("Camera");
        foreach (int t in cam) a.partOf[t] = 1;

        var cut = CutVertices(a, 1, 0);
        Vector2 centre = InstallationClearance.CircleCentre(cut, out _);
        a.pivots.Add(new Vector3(centre.x, centre.y, s.cameraMinZ));
        a.log.AppendLine($"  exact cut: camera neck plane z {s.cameraMinZ:F3} ({split} triangles split); camera {cam.Count} triangles, axis (neck circle fit) ({centre.x:F4}, {centre.y:F4}), {cut.Count} cut vertices; other islands in the region (kept static): {(n == 0 ? "none" : string.Join(", ", a.unassignedIslands))}");

        if (!a.measure) return;
        Mesh camMesh = InstallationMeshSplitter.BuildPart(src, a.partOf, 1, Vector3.zero, "tmp", false).mesh;
        Mesh stat = InstallationMeshSplitter.BuildPart(src, a.partOf, 0, Vector3.zero, "tmp", true).mesh;
        List<Vector3> camPts = InstallationClearance.Sample(camMesh, Matrix4x4.identity, SampleSpacing);
        // Everything of the tower above the camera's base plane is an obstacle (the roof antenna, the railing tops).
        List<Vector3> statPts = InstallationClearance.Sample(stat, Matrix4x4.identity, SampleSpacing, p => p.z > s.cameraMinZ + 0.002f);
        a.cameraClearance = InstallationClearance.SweptMinDistance(camPts, statPts, centre, -InstallationAnimator.SightScanHalfAngle, InstallationAnimator.SightScanHalfAngle);
        a.log.AppendLine($"  camera scan +-{InstallationAnimator.SightScanHalfAngle} vs the rest of the tower above the camera base: {(a.cameraClearance.hasStatic ? a.cameraClearance.distance.ToString("F4") : "nothing above the base")} (margin {SightClearanceMargin})");
    }

    private static void AnalyseSightL1(Analysis a)
    {
        var src = a.source;
        if (!a.measure)
        {
            a.pivots.Add(Vector3.zero);
            a.partNames.Add("Camera (from L2)");
            return;
        }

        Analysis l2 = Analyse(Find(Kind.SightTower, 2), false);
        a.cameraSource = l2;
        Mesh camMesh = InstallationMeshSplitter.BuildPart(l2.source, l2.partOf, 1, l2.pivots[1], "tmp", true).mesh; // pivot-relative, base at z 0
        List<Vector3> camLocal = InstallationClearance.Sample(camMesh, Matrix4x4.identity, SampleSpacing);
        // The flat neck cap, thinned to its outline + a few interior points (24 samples keep the search light on memory/CPU).
        List<Vector3> footAll = camLocal.Where(p => p.z < 0.003f).ToList();
        int stride = Mathf.Max(1, footAll.Count / 24);
        List<Vector3> footLocal = footAll.Where((p, i) => i % stride == 0).ToList();
        float camReach = camLocal.Max(p => new Vector2(p.x, p.y).magnitude);
        Mesh stat = RoofMesh(a.sourceMesh, 0.6f);

        var roof = src.vertices.Where(p => p.z > 0.72f).ToList();
        float x0 = roof.Min(p => p.x), x1 = roof.Max(p => p.x), y0 = roof.Min(p => p.y), y1 = roof.Max(p => p.y);
        Vector2 roofCentre = new Vector2((x0 + x1) / 2, (y0 + y1) / 2);
        List<Vector3> statAll = InstallationClearance.Sample(stat, Matrix4x4.identity, SampleSpacing, p => p.z > 0.6f);
        a.log.AppendLine($"  L1 roof (verts z>0.72) x[{x0:F3},{x1:F3}] y[{y0:F3},{y1:F3}]; camera from L2: {camLocal.Count} samples, neck base {footLocal.Count} samples, reach {camReach:F3}");

        float[] scales = { 1f, 0.95f, 0.9f, 0.85f, 0.8f, 0.75f, 0.7f };
        bool found = false;
        foreach (float sc in scales)
        {
            var best = (score: float.MaxValue, mount: Vector3.zero, res: default(InstallationClearance.Result), flt: 0f);
            for (float x = x0; x <= x1 + 1e-4f; x += 0.01f)
            {
                for (float y = y0; y <= y1 + 1e-4f; y += 0.01f)
                {
                    // Mount height: the highest roof point under the camera's neck (the neck never sinks into the roof).
                    float top = float.MinValue, low = float.MaxValue; bool all = true;
                    foreach (Vector3 f in footLocal)
                    {
                        float? h = InstallationClearance.HeightAt(stat, Matrix4x4.identity, new Vector2(x + f.x * sc, y + f.y * sc));
                        if (!h.HasValue || h.Value < 0.6f) { all = false; break; }
                        top = Mathf.Max(top, h.Value); low = Mathf.Min(low, h.Value);
                    }

                    if (!all) continue;
                    float flt = top - low;
                    if (flt > MaxMountFloat) continue;
                    var mount = new Vector3(x, y, top);
                    var statPts = statAll.Where(p => p.z > top + 0.004f && new Vector2(p.x - x, p.y - y).magnitude <= camReach * sc + 0.05f).ToList();
                    var camPts = camLocal.Select(p => p * sc + mount).ToList();
                    var res = InstallationClearance.SweptMinDistance(camPts, statPts, new Vector2(x, y), -InstallationAnimator.SightScanHalfAngle, InstallationAnimator.SightScanHalfAngle);
                    if (res.hasStatic && res.distance < SightClearanceMargin) continue;
                    float score = (new Vector2(x, y) - roofCentre).magnitude;
                    if (score >= best.score) continue;
                    // Verify the candidate against EVERY neck sample (the search above used a thinned set).
                    float topFull = float.MinValue, lowFull = float.MaxValue; bool allFull = true;
                    foreach (Vector3 f in footAll)
                    {
                        float? h = InstallationClearance.HeightAt(stat, Matrix4x4.identity, new Vector2(x + f.x * sc, y + f.y * sc));
                        if (!h.HasValue || h.Value < 0.6f) { allFull = false; break; }
                        topFull = Mathf.Max(topFull, h.Value); lowFull = Mathf.Min(lowFull, h.Value);
                    }

                    if (!allFull || topFull - lowFull > MaxMountFloat) continue;
                    if (topFull > top + 1e-6f)
                    {
                        mount = new Vector3(x, y, topFull);
                        statPts = statAll.Where(p => p.z > topFull + 0.004f && new Vector2(p.x - x, p.y - y).magnitude <= camReach * sc + 0.05f).ToList();
                        res = InstallationClearance.SweptMinDistance(camLocal.Select(p => p * sc + mount).ToList(), statPts, new Vector2(x, y), -InstallationAnimator.SightScanHalfAngle, InstallationAnimator.SightScanHalfAngle);
                        if (res.hasStatic && res.distance < SightClearanceMargin) continue;
                    }

                    best = (score, mount, res, topFull - lowFull);
                }
            }

            if (best.score < float.MaxValue)
            {
                a.cameraScale = sc; a.cameraMount = best.mount; a.cameraClearance = best.res; a.cameraFloat = best.flt;
                found = true;
                break;
            }
        }

        a.log.AppendLine(found
            ? $"  camera mount ({a.cameraMount.x:F4}, {a.cameraMount.y:F4}, {a.cameraMount.z:F4}) scale {a.cameraScale:F2}; roof unevenness under the neck {a.cameraFloat:F4}; scan +-{InstallationAnimator.SightScanHalfAngle} clearance to the L1 antennas/roof {(a.cameraClearance.hasStatic ? a.cameraClearance.distance.ToString("F4") : "nothing in reach")} (margin {SightClearanceMargin})"
            : "  NO camera mount found on the L1 roof (needs the antenna fallback)");
        a.pivots.Add(a.cameraMount);
        a.partNames.Add("Camera (from L2)");
    }

    /// <summary>Triangles of <paramref name="m"/> with any vertex above <paramref name="minZ"/> (for fast height queries).</summary>
    private static Mesh RoofMesh(Mesh m, float minZ)
    {
        Vector3[] v = m.vertices; int[] t = m.triangles;
        var keep = new List<int>();
        for (int i = 0; i < t.Length; i += 3)
            if (v[t[i]].z > minZ || v[t[i + 1]].z > minZ || v[t[i + 2]].z > minZ) { keep.Add(t[i]); keep.Add(t[i + 1]); keep.Add(t[i + 2]); }
        var r = new Mesh { indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
        r.vertices = v; r.triangles = keep.ToArray();
        return r;
    }

    /// <summary>Positions of the welded vertices on edges shared between parts <paramref name="pa"/> and <paramref name="pb"/>.</summary>
    public static List<Vector3> CutVertices(Analysis a, int pa, int pb)
    {
        var src = a.source;
        var first = new Dictionary<int, int>();
        for (int i = 0; i < src.weld.Length; i++) if (!first.ContainsKey(src.weld[i])) first.Add(src.weld[i], i);
        var ids = new HashSet<int>();
        var pts = new List<Vector3>();
        foreach (var kv in src.EdgeTriangles)
        {
            bool hasA = kv.Value.Any(t => a.partOf[t] == pa), hasB = kv.Value.Any(t => a.partOf[t] == pb);
            if (!hasA || !hasB) continue;
            int w0 = (int)(kv.Key >> 32), w1 = (int)(kv.Key & 0xffffffff);
            foreach (int w in new[] { w0, w1 })
                if (ids.Add(w)) pts.Add(src.vertices[first[w]]);
        }

        return pts;
    }

    public static double Area(InstallationMeshSplitter.SourceMesh s, Func<int, bool> filter = null)
    {
        double sum = 0;
        for (int t = 0; t < s.TriangleCount; t++)
        {
            if (filter != null && !filter(t)) continue;
            Vector3 a = s.vertices[s.triangles[3 * t]], b = s.vertices[s.triangles[3 * t + 1]], c = s.vertices[s.triangles[3 * t + 2]];
            sum += Vector3.Cross(b - a, c - a).magnitude * 0.5;
        }

        return sum;
    }

    // ------------------------------------------------------------------ build

    public static Vector3 ToRoot(Vector3 meshPoint) => ImportRotation * meshPoint;

    [MenuItem("Tools/IRONVEIL/Installations/Build Installation Prefabs")]
    public static void BuildMenu() => Debug.Log(Build());

    public static void BuildBatch()
    {
        int code = 0;
        try
        {
            string report = Build();
            string outDir = Environment.GetEnvironmentVariable("ROW2B_OUT");
            if (!string.IsNullOrEmpty(outDir)) File.WriteAllText(Path.Combine(outDir, "build_report.txt"), report);
            Debug.Log(report);
        }
        catch (Exception e) { Debug.LogException(e); code = 1; }
        EditorApplication.Exit(code);
    }

    public static string Build()
    {
        var sb = new StringBuilder("Row 2 Boxes 4-6 installation prefab build\n");
        Mesh l2Camera = null;
        Material l2Material = null;
        foreach (Spec spec in Specs) // L2 Sight Tower is listed before L1 (L1 borrows its camera mesh)
        {
            Analysis a = Analyse(spec);
            sb.AppendLine($"{spec.Folder}: source {a.original.TriangleCount} triangles, {a.original.vertices.Length} vertices");
            sb.Append(a.log);
            EnsureFolder(spec.SplitFolder);

            var root = new GameObject(spec.Folder);
            var parts = new List<InstallationAnimator.Part>();
            int total = 0;
            double partArea = 0;
            for (int p = 0; p < a.partNames.Count; p++)
            {
                string pname = a.partNames[p];
                if (pname == "Camera (from L2)") continue;
                bool moving = p > 0 && pname != "Mast";
                bool isMast = pname == "Mast";
                InstallationMeshSplitter.PartResult pr = InstallationMeshSplitter.BuildPart(a.source, a.partOf, p, a.pivots[p], $"{spec.Folder} {pname}", true,
                    isMast ? a.plinthCopy : null, new Vector3(0f, 0f, PlinthCopyLift));
                total += pr.sourceTriangles;
                int part = p;
                partArea += Area(a.source, t => a.partOf[t] == part);
                Mesh mesh = SaveMesh(pr.mesh, $"{spec.SplitFolder}/{spec.Folder} {pname}.asset");
                sb.AppendLine($"  part {pname}: {pr.sourceTriangles} source + {pr.duplicatedTriangles} duplicated + {pr.capTriangles} cap triangles; {pr.cutLoops} cut loops capped ({pr.planarLoops} ear-clipped, {pr.fanFallbackLoops} fan fallback, {pr.bentLoopsSplit} bent loops split in two, worst non-planarity {pr.worstLoopNonPlanarity:F5}), {pr.openChains} open chains{pr.loopNotes}");
                if (spec.kind == Kind.SightTower && spec.level == 2 && pname == "Camera") { l2Camera = mesh; l2Material = a.material; }

                if (p == 0)
                {
                    AddMeshChild(root.transform, "Static", mesh, a.material, Vector3.zero, 1f);
                }
                else if (isMast) // Detector mast: static, moved away from the dish axis
                {
                    AddMeshChild(root.transform, pname, mesh, a.material, ToRoot(a.pivots[p] + a.mastOffset), 1f);
                }
                else if (moving)
                {
                    var pivot = new GameObject(pname + " Pivot").transform;
                    pivot.SetParent(root.transform, false);
                    pivot.localPosition = ToRoot(a.pivots[p]);
                    MeshRenderer mr = AddMeshChild(pivot, pname, mesh, a.material, Vector3.zero, 1f);
                    parts.Add(PartFor(spec.kind, pname, pivot, mr));
                }
            }

            double origArea = Area(a.original);
            sb.AppendLine($"  conservation: {total} of {a.source.TriangleCount} triangles assigned once ({a.original.TriangleCount} original, {a.splitTriangles} split exactly on the cut planes) -> {(total == a.source.TriangleCount ? "OK" : "MISMATCH")}; surface area {partArea:F6} vs original {origArea:F6} (diff {Math.Abs(partArea - origArea):E1})");

            if (spec.kind == Kind.SightTower && spec.level == 1)
            {
                var pivot = new GameObject("Camera Pivot").transform;
                pivot.SetParent(root.transform, false);
                pivot.localPosition = ToRoot(a.cameraMount);
                MeshRenderer mr = AddMeshChild(pivot, "Camera", l2Camera, l2Material, Vector3.zero, a.cameraScale);
                parts.Add(PartFor(spec.kind, "Camera", pivot, mr));
            }

            root.AddComponent<InstallationAnimator>().EditorInitialize(parts.ToArray());
            string animated = string.Join(", ", parts.Select(x => $"{x.pivot.name} {x.mode} {(x.mode == InstallationAnimator.Mode.Spin ? x.degreesPerSecond + " deg/s" : "+-" + x.scanHalfAngle + " deg / " + x.scanPeriod + " s")}"));
            EnsureFolder(Path.GetDirectoryName(spec.PrefabPath).Replace('\\', '/'));
            PrefabUtility.SaveAsPrefabAsset(root, spec.PrefabPath);
            UnityEngine.Object.DestroyImmediate(root);
            sb.AppendLine($"  prefab {spec.PrefabPath}: animated parts {animated}");
        }

        AssetDatabase.SaveAssets();
        return sb.ToString();
    }

    private static InstallationAnimator.Part PartFor(Kind kind, string name, Transform pivot, Renderer r)
    {
        var part = new InstallationAnimator.Part { pivot = pivot, visibilityRenderer = r, scanPeriod = InstallationAnimator.SightScanPeriod };
        switch (kind)
        {
            case Kind.JammerTower:
                part.mode = InstallationAnimator.Mode.Spin;
                part.degreesPerSecond = name == "Ring Upper" ? InstallationAnimator.JammerUpperRingDegreesPerSecond : InstallationAnimator.JammerRingDegreesPerSecond;
                break;
            case Kind.Detector:
                part.mode = InstallationAnimator.Mode.Spin;
                part.degreesPerSecond = InstallationAnimator.DetectorDishDegreesPerSecond;
                break;
            case Kind.SightTower:
                part.mode = InstallationAnimator.Mode.Scan;
                part.scanHalfAngle = InstallationAnimator.SightScanHalfAngle;
                break;
        }

        return part;
    }

    private static MeshRenderer AddMeshChild(Transform parent, string name, Mesh mesh, Material material, Vector3 localPosition, float scale)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        go.transform.localPosition = localPosition;
        go.transform.localRotation = ImportRotation;
        go.transform.localScale = Vector3.one * scale;
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        MeshRenderer mr = go.AddComponent<MeshRenderer>();
        mr.sharedMaterial = material;
        return mr;
    }

    private static Mesh SaveMesh(Mesh mesh, string path)
    {
        Mesh existing = AssetDatabase.LoadAssetAtPath<Mesh>(path);
        if (existing == null)
        {
            AssetDatabase.CreateAsset(mesh, path);
            return mesh;
        }

        existing.Clear();
        EditorUtility.CopySerialized(mesh, existing);
        existing.name = mesh.name;
        EditorUtility.SetDirty(existing);
        UnityEngine.Object.DestroyImmediate(mesh);
        return existing;
    }

    private static void EnsureFolder(string path)
    {
        if (AssetDatabase.IsValidFolder(path)) return;
        string parent = Path.GetDirectoryName(path).Replace('\\', '/');
        EnsureFolder(parent);
        AssetDatabase.CreateFolder(parent, Path.GetFileName(path));
    }
}
