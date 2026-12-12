using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Combat Visuals - Flak mesh preparation (approved 2026-12-09): splits each of the four Flak models (one fused Tripo mesh
/// each; the FBX files are never modified) into
///   Fixed foundation  - the plinth, everything below the turret ring cut;
///   Rotating turret   - everything above the ring cut (exact horizontal plane cut inside the ring cylinder, capped);
///   Elevating barrels - the turret's barrel group in front of the turret face (exact vertical plane cut, capped);
///   Muzzle points     - one per barrel tip (found from the barrel geometry).
/// Part boundaries were measured per model from cross-sections of the exported meshes (Ironveil-Reports/combat-visuals/
/// flakmesh); the values are the <see cref="Spec"/> entries. Every source triangle goes to exactly one part, so the
/// stationary model is the original surface (plus flat caps on the cut faces, hidden inside the joint).
///
/// Prefabs: L1-L3 keep their existing prefab assets (same GUIDs and root object ids, so Flak.asset and every reference stay
/// valid): the root's own mesh renderer is removed and the parts are added as children. L4 was the raw "L6 Base Turret"
/// FBX (an FBX cannot hold added parts), so a new prefab variant of that FBX is created (Level 4 Flak.prefab) and
/// Flak.asset level 4 points to it; the FBX itself and the base prefabs that use it directly are unchanged.
/// Menu: Tools/IRONVEIL/Combat/Build Flak Weapon Rigs. Batch: -executeMethod FlakModelBuilder.BuildBatch
/// </summary>
public static class FlakModelBuilder
{
    public const string FlakDefinitionPath = "Assets/Data/Construction/Definitions/Flak.asset";
    public const string FoundationName = "Flak Foundation";
    public const string TurretPivotName = "Turret Yaw";
    public const string TurretName = "Flak Turret";
    public const string GunPivotName = "Gun Elevation";
    public const string GunName = "Flak Guns";
    public const string MuzzlePrefix = "Muzzle ";
    public const float MinElevation = -5f;
    public const float MaxElevation = 60f;

    public sealed class Spec
    {
        public int level;
        public string fbx;
        public string prefab;
        public string splitFolder;
        /// <summary>Barrel direction at rest in mesh space (horizontal).</summary>
        public Vector3 barrelDirection;
        /// <summary>Turret ring axis (mesh x, y) and cylinder radius of the exact horizontal cut.</summary>
        public Vector2 ringCentre;
        public float ringRadius;
        public float ringZ;
        /// <summary>Barrel cut: mesh axis (0 x, 1 y), plane value; the barrel group lies on the barrel-direction side above gunMinZ.</summary>
        public int gunAxis;
        public float gunValue;
        public float gunMinZ;
        public int barrels;
    }

    private const string Tripo = "Assets/TripoModels/";

    public static readonly Spec[] Specs =
    {
        new Spec { level = 1, fbx = Tripo + "Level 1 Base Flak/futuristic_dual-barrel_turret_3d_model.fbx",
            prefab = "Assets/Prefabs/Buildings/Level 1/Level 1 Flak.prefab", splitFolder = Tripo + "Level 1 Base Flak/Split",
            barrelDirection = Vector3.right, ringCentre = new Vector2(-0.105f, 0f), ringRadius = 0.24f, ringZ = 0.24f,
            gunAxis = 0, gunValue = 0.10f, gunMinZ = 0.30f, barrels = 2 },
        new Spec { level = 2, fbx = Tripo + "Level 2 Base Flak/tripo_convert_11b3dd5d-015b-4120-8a05-f9c624370aa8.fbx",
            prefab = "Assets/Prefabs/Buildings/Level 2/Level 2 Flak.prefab", splitFolder = Tripo + "Level 2 Base Flak/Split",
            barrelDirection = Vector3.down, ringCentre = new Vector2(0f, 0.08f), ringRadius = 0.23f, ringZ = 0.235f,
            gunAxis = 1, gunValue = -0.16f, gunMinZ = 0.30f, barrels = 2 },
        new Spec { level = 3, fbx = Tripo + "Level 3 Base Flak/tripo_convert_f96e9d7a-a615-4f0d-919f-466ab602db7e.fbx",
            prefab = "Assets/Prefabs/Buildings/Level 3/Level 3 Flak.prefab", splitFolder = Tripo + "Level 3 Base Flak/Split",
            barrelDirection = Vector3.down, ringCentre = new Vector2(0f, 0.07f), ringRadius = 0.23f, ringZ = 0.24f,
            gunAxis = 1, gunValue = -0.14f, gunMinZ = 0.30f, barrels = 2 },
        new Spec { level = 4, fbx = Tripo + "L6 Base Turret/mecha_tank_3d_model.fbx",
            prefab = "Assets/Prefabs/Buildings/Level 4/Level 4 Flak.prefab", splitFolder = Tripo + "L6 Base Turret/Split",
            barrelDirection = Vector3.down, ringCentre = new Vector2(0f, 0f), ringRadius = 0.30f, ringZ = 0.26f,
            gunAxis = 1, gunValue = -0.11f, gunMinZ = 0.40f, barrels = 3 },
    };

    public const int Foundation = 0, Turret = 1, Guns = 2;

    /// <summary>Result of splitting one model (mesh space).</summary>
    public sealed class Split
    {
        public Spec spec;
        public InstallationMeshSplitter.SourceMesh original, source;
        public int[] partOf;
        public int ringSplit, gunSplit;
        public Vector3 turretPivot, gunPivot;
        public List<Vector3> muzzles = new List<Vector3>();
        public StringBuilder log = new StringBuilder();
    }

    private static float Along(Spec s, Vector3 p) => s.gunAxis == 0 ? p.x : p.y;
    private static float Lateral(Spec s, Vector3 p) => s.gunAxis == 0 ? p.y : p.x;
    private static float Forward(Spec s) => s.gunAxis == 0 ? Mathf.Sign(s.barrelDirection.x) : Mathf.Sign(s.barrelDirection.y);
    private static bool InGunRegion(Spec s, Vector3 c) => c.z > s.gunMinZ && (Along(s, c) - s.gunValue) * Forward(s) > 0f;

    public static Mesh SourceMeshOf(Spec spec)
    {
        GameObject fbx = AssetDatabase.LoadAssetAtPath<GameObject>(spec.fbx);
        if (fbx == null) throw new InvalidOperationException("missing FBX " + spec.fbx);
        return fbx.GetComponentInChildren<MeshFilter>(true).sharedMesh;
    }

    /// <summary>Splits one model into foundation / turret / guns and finds the muzzle points.</summary>
    public static Split Analyse(Spec spec)
    {
        var a = new Split { spec = spec };
        a.original = InstallationMeshSplitter.SourceMesh.From(SourceMeshOf(spec));
        var ringCut = InstallationMeshSplitter.ClipHorizontal(a.original, spec.ringZ, spec.ringCentre, spec.ringRadius, out a.ringSplit);
        a.source = InstallationMeshSplitter.ClipAxis(ringCut, spec.gunAxis, spec.gunValue, c => c.z > spec.gunMinZ, out a.gunSplit);
        var s = a.source;
        int n = s.TriangleCount;
        a.partOf = new int[n];

        // Turret vs foundation (one model can be a single connected piece, so connectivity is used within each side of
        // the ring plane):
        //   turret core      grown from the triangles above the (exact) ring cut inside the ring cylinder, through
        //                    triangles above the plane only;
        //   foundation core  grown from the plinth (well below the plane) through triangles below the plane only;
        //   leftovers        below the plane but not reachable from the plinth (parts hanging from the turret) -> turret;
        //                    above the plane but not reachable from the turret core (plinth decorations) -> foundation.
        var above = new bool[n];
        var inCyl = new bool[n];
        for (int t = 0; t < n; t++)
        {
            Vector3 c = s.Centroid(t);
            above[t] = c.z >= spec.ringZ;
            inCyl[t] = new Vector2(c.x - spec.ringCentre.x, c.y - spec.ringCentre.y).magnitude <= spec.ringRadius;
        }

        var turretCore = InstallationMeshSplitter.Grow(s, Enumerable.Range(0, n).Where(t => above[t] && inCyl[t]), t => above[t]);
        var foundationCore = InstallationMeshSplitter.Grow(s, Enumerable.Range(0, n).Where(t => s.Centroid(t).z < spec.ringZ - 0.06f), t => !above[t]);
        // Separate pieces that do not reach the ring cut (boxes, antennas) move as one, with the side holding most of
        // their surface: a piece is never torn in two.
        int[] comp = InstallationMeshSplitter.Components(s, out int pieces);
        var crossesRing = new bool[pieces];
        var areaAbove = new double[pieces];
        var areaBelow = new double[pieces];
        for (int t = 0; t < n; t++)
        {
            Vector3 p0 = s.vertices[s.triangles[3 * t]], p1 = s.vertices[s.triangles[3 * t + 1]], p2 = s.vertices[s.triangles[3 * t + 2]];
            double ar = Vector3.Cross(p1 - p0, p2 - p0).magnitude * 0.5;
            if (above[t]) areaAbove[comp[t]] += ar; else areaBelow[comp[t]] += ar;
            float zMin = Mathf.Min(p0.z, Mathf.Min(p1.z, p2.z)), zMax = Mathf.Max(p0.z, Mathf.Max(p1.z, p2.z));
            if (inCyl[t] && zMin < spec.ringZ + 1e-5f && zMax > spec.ringZ - 1e-5f) crossesRing[comp[t]] = true;
        }

        int hanging = 0, decorations = 0, wholePieces = 0;
        for (int k = 0; k < pieces; k++) if (!crossesRing[k]) wholePieces++;
        for (int t = 0; t < n; t++)
        {
            bool turret;
            int k = comp[t];
            if (!crossesRing[k]) turret = areaAbove[k] > areaBelow[k];
            else if (above[t]) { turret = turretCore.Contains(t); if (!turret) decorations++; }
            else { turret = !foundationCore.Contains(t); if (turret) hanging++; }
            a.partOf[t] = turret ? Turret : Foundation;
            if (turret && InGunRegion(spec, s.Centroid(t))) a.partOf[t] = Guns;
        }

        a.log.AppendLine($"  {hanging} triangles below the ring plane hang from the turret; {decorations} above it belong to the foundation; {wholePieces} separate pieces kept whole");
        a.log.AppendLine($"  connected pieces: {pieces}; exact cuts: ring {a.ringSplit} triangles, barrels {a.gunSplit} triangles");

        // Muzzles: barrel-group vertices near the foremost extent, clustered across the barrels.
        var gunVerts = new List<Vector3>();
        for (int t = 0; t < n; t++)
            if (a.partOf[t] == Guns) for (int e = 0; e < 3; e++) gunVerts.Add(s.vertices[s.triangles[3 * t + e]]);
        if (gunVerts.Count == 0) throw new InvalidOperationException($"L{spec.level}: empty barrel group");
        float f = Forward(spec);
        float tipAlong = gunVerts.Max(p => Along(spec, p) * f);
        var tipVerts = gunVerts.Where(p => Along(spec, p) * f >= tipAlong - 0.04f).OrderBy(p => Lateral(spec, p)).ToList();
        var clusters = new List<List<Vector3>> { new List<Vector3> { tipVerts[0] } };
        for (int i = 1; i < tipVerts.Count; i++)
        {
            if (Lateral(spec, tipVerts[i]) - Lateral(spec, tipVerts[i - 1]) > 0.025f) clusters.Add(new List<Vector3>());
            clusters[clusters.Count - 1].Add(tipVerts[i]);
        }

        // Barrels whose tips are set back (a shorter barrel) are found from a wider window.
        if (clusters.Count < spec.barrels)
        {
            tipVerts = gunVerts.Where(p => Along(spec, p) * f >= tipAlong - 0.12f).OrderBy(p => Lateral(spec, p)).ToList();
            clusters = new List<List<Vector3>> { new List<Vector3> { tipVerts[0] } };
            for (int i = 1; i < tipVerts.Count; i++)
            {
                if (Lateral(spec, tipVerts[i]) - Lateral(spec, tipVerts[i - 1]) > 0.025f) clusters.Add(new List<Vector3>());
                clusters[clusters.Count - 1].Add(tipVerts[i]);
            }
        }

        clusters = clusters.OrderByDescending(c => c.Count).Take(spec.barrels).OrderBy(c => Lateral(spec, c[0])).ToList();
        foreach (List<Vector3> c in clusters)
        {
            float tip = c.Max(p => Along(spec, p) * f) * f;
            float lat = c.Average(p => Lateral(spec, p));
            float z = c.Average(p => p.z);
            a.muzzles.Add(spec.gunAxis == 0 ? new Vector3(tip, lat, z) : new Vector3(lat, tip, z));
        }

        if (a.muzzles.Count != spec.barrels)
            throw new InvalidOperationException($"L{spec.level}: found {a.muzzles.Count} barrel tips, expected {spec.barrels}");

        a.turretPivot = new Vector3(spec.ringCentre.x, spec.ringCentre.y, spec.ringZ);
        float axisZ = a.muzzles.Average(m => m.z);
        float axisLat = a.muzzles.Average(m => Lateral(spec, m));
        a.gunPivot = spec.gunAxis == 0 ? new Vector3(spec.gunValue, axisLat, axisZ) : new Vector3(axisLat, spec.gunValue, axisZ);
        a.log.AppendLine($"  turret pivot {V(a.turretPivot)}; trunnion {V(a.gunPivot)}; muzzles " + string.Join(" ", a.muzzles.Select(V)));
        return a;
    }

    private static string V(Vector3 v) => $"({v.x:F3}, {v.y:F3}, {v.z:F3})";

    // ------------------------------------------------------------------ build

    [MenuItem("Tools/IRONVEIL/Combat/Build Flak Weapon Rigs")]
    public static void BuildMenu() => Debug.Log(Build());

    public static void BuildBatch()
    {
        int code = 0;
        try
        {
            string report = Build();
            string outDir = Environment.GetEnvironmentVariable("IRONVEIL_PROBE_OUT");
            if (!string.IsNullOrEmpty(outDir)) File.WriteAllText(Path.Combine(outDir, "flak_rig_build_report.txt"), report);
            Debug.Log(report);
        }
        catch (Exception e) { Debug.LogException(e); code = 1; }
        EditorApplication.Exit(code);
    }

    public static string Build()
    {
        var sb = new StringBuilder("Flak weapon rig build (Combat Visuals, Flak mesh preparation)\n");
        foreach (Spec spec in Specs)
        {
            Split a = Analyse(spec);
            sb.AppendLine($"L{spec.level}: {spec.fbx}: source {a.original.TriangleCount} triangles, {a.original.vertices.Length} vertices");
            sb.Append(a.log);
            EnsureFolder(spec.splitFolder);

            string[] names = { FoundationName, TurretName, GunName };
            Vector3[] pivots = { Vector3.zero, a.turretPivot, a.gunPivot };
            var meshes = new Mesh[3];
            int total = 0;
            for (int p = 0; p < 3; p++)
            {
                InstallationMeshSplitter.PartResult pr = InstallationMeshSplitter.BuildPart(a.source, a.partOf, p, pivots[p], $"Level {spec.level} {names[p]}", true);
                total += pr.sourceTriangles;
                meshes[p] = SaveMesh(pr.mesh, $"{spec.splitFolder}/Level {spec.level} {names[p]}.asset");
                sb.AppendLine($"  part {names[p]}: {pr.sourceTriangles} source + {pr.capTriangles} cap triangles; {pr.cutLoops} cut loops capped ({pr.planarLoops} ear-clipped, {pr.fanFallbackLoops} fan fallback), {pr.openChains} open chains");
            }

            string dbg = Environment.GetEnvironmentVariable("IRONVEIL_PROBE_OUT");
            if (!string.IsNullOrEmpty(dbg)) WritePartsObj(a, Path.Combine(dbg, $"parts_L{spec.level}.obj"));
            sb.AppendLine($"  conservation: {total} of {a.source.TriangleCount} triangles assigned once -> {(total == a.source.TriangleCount ? "OK" : "MISMATCH")}");
            if (total != a.source.TriangleCount) throw new InvalidOperationException($"L{spec.level}: triangle conservation failed");
            sb.AppendLine("  " + WritePrefab(spec, a, meshes));
        }

        AssetDatabase.SaveAssets();
        return sb.ToString();
    }

    /// <summary>Analysis output: the split mesh with one OBJ group per part (for the report renders).</summary>
    public static void WritePartsObj(Split a, string path)
    {
        var w = new StringBuilder();
        foreach (Vector3 v in a.source.vertices) w.AppendLine($"v {v.x:R} {v.y:R} {v.z:R}");
        for (int p = 0; p < 3; p++)
        {
            w.AppendLine("g part" + p);
            for (int t = 0; t < a.source.TriangleCount; t++)
                if (a.partOf[t] == p) w.AppendLine($"f {a.source.triangles[3 * t] + 1} {a.source.triangles[3 * t + 1] + 1} {a.source.triangles[3 * t + 2] + 1}");
        }

        foreach (Vector3 m in a.muzzles) w.AppendLine($"# muzzle {m.x:R} {m.y:R} {m.z:R}");
        File.WriteAllText(path, w.ToString());
    }

    private static string WritePrefab(Spec spec, Split a, Mesh[] meshes)
    {
        bool created = false;
        if (AssetDatabase.LoadAssetAtPath<GameObject>(spec.prefab) == null)
        {
            // L4: a new prefab variant of the FBX (same recipe as the L1-L3 Flak prefabs).
            GameObject fbx = AssetDatabase.LoadAssetAtPath<GameObject>(spec.fbx);
            var inst = (GameObject)PrefabUtility.InstantiatePrefab(fbx);
            inst.name = Path.GetFileNameWithoutExtension(spec.prefab);
            inst.transform.localPosition = Vector3.zero;
            EnsureFolder(Path.GetDirectoryName(spec.prefab).Replace('\\', '/'));
            PrefabUtility.SaveAsPrefabAsset(inst, spec.prefab);
            UnityEngine.Object.DestroyImmediate(inst);
            created = true;
        }

        GameObject root = PrefabUtility.LoadPrefabContents(spec.prefab);
        try
        {
            // Rebuild-safe: drop earlier generated parts, then the root's own (whole-model) mesh.
            foreach (string n in new[] { FoundationName, TurretPivotName })
            {
                Transform old = root.transform.Find(n);
                if (old != null) UnityEngine.Object.DestroyImmediate(old.gameObject);
            }

            Material material = null;
            MeshRenderer rootRenderer = root.GetComponent<MeshRenderer>();
            if (rootRenderer != null) material = rootRenderer.sharedMaterial;
            if (material == null)
            {
                GameObject fbx = AssetDatabase.LoadAssetAtPath<GameObject>(spec.fbx);
                material = fbx.GetComponentInChildren<MeshRenderer>(true).sharedMaterial;
            }

            if (rootRenderer != null) UnityEngine.Object.DestroyImmediate(rootRenderer);
            MeshFilter rootFilter = root.GetComponent<MeshFilter>();
            if (rootFilter != null) UnityEngine.Object.DestroyImmediate(rootFilter);

            AddMesh(root.transform, FoundationName, meshes[Foundation], material);
            var yaw = new GameObject(TurretPivotName).transform;
            yaw.SetParent(root.transform, false);
            yaw.localPosition = a.turretPivot;
            AddMesh(yaw, TurretName, meshes[Turret], material);
            var pitch = new GameObject(GunPivotName).transform;
            pitch.SetParent(yaw, false);
            pitch.localPosition = a.gunPivot - a.turretPivot;
            AddMesh(pitch, GunName, meshes[Guns], material);
            var muzzles = new Transform[a.muzzles.Count];
            for (int i = 0; i < muzzles.Length; i++)
            {
                var m = new GameObject(MuzzlePrefix + (i + 1)).transform;
                m.SetParent(pitch, false);
                m.localPosition = a.muzzles[i] - a.gunPivot;
                m.localRotation = Quaternion.LookRotation(spec.barrelDirection, Vector3.forward);
                muzzles[i] = m;
            }

            FlakWeaponRig rig = root.GetComponent<FlakWeaponRig>();
            if (rig == null) rig = root.AddComponent<FlakWeaponRig>();
            rig.EditorInitialize(yaw, pitch, muzzles, spec.barrelDirection, MinElevation, MaxElevation);
            PrefabUtility.SaveAsPrefabAsset(root, spec.prefab);
        }
        finally
        {
            PrefabUtility.UnloadPrefabContents(root);
        }

        string registered = "";
        if (spec.level == 4) registered = RegisterLevel4(spec.prefab);
        return $"prefab {spec.prefab} ({(created ? "created as a variant of the FBX" : "existing asset updated, GUID " + AssetDatabase.AssetPathToGUID(spec.prefab))}){registered}";
    }

    /// <summary>Points Flak.asset level 4 at the rigged prefab (it referenced the raw FBX, which cannot hold parts).</summary>
    private static string RegisterLevel4(string prefabPath)
    {
        BuildingDefinition flak = AssetDatabase.LoadAssetAtPath<BuildingDefinition>(FlakDefinitionPath);
        GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
        var so = new SerializedObject(flak);
        SerializedProperty levels = so.FindProperty("levels");
        for (int i = 0; i < levels.arraySize; i++)
        {
            SerializedProperty e = levels.GetArrayElementAtIndex(i);
            if (e.FindPropertyRelative("level").intValue != 4) continue;
            e.FindPropertyRelative("prefab").objectReferenceValue = prefab;
            so.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(flak);
            return "; Flak.asset level 4 -> " + prefabPath;
        }

        throw new InvalidOperationException("Flak.asset has no level 4 entry");
    }

    private static void AddMesh(Transform parent, string name, Mesh mesh, Material material)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        go.AddComponent<MeshRenderer>().sharedMaterial = material;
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
