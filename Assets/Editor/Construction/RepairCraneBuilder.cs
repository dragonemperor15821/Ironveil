using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Row 2 Box 7 (Repair Crane): builds every crane asset from the imported Tripo exports (never modified) and the APPROVED
/// positions below:
///   - Assets/Prefabs/Buildings/Level 1|2/Level N Repair Crane.prefab (Prefab Variants of the FBX: imported root rotation
///     X 270, unit scale; the same recipe as every other building level prefab);
///   - Definitions/RepairCrane.asset (levels 1 and 2) appended to the BuildingCatalog;
///   - RepairCraneLayout.asset (one entry per base type) and RepairCraneSettings.asset (approved repair values), both
///     referenced from IronveilConstructionSettings;
///   - the crane slots of the nine foundation prefabs (their own "Repair Crane Slots" group, appended after every existing
///     slot so the order of the existing slots in BaseBuildingState is untouched).
/// Idempotent. ModularFoundationBuilder.BuildFoundation calls AddCraneSlots too, so a full rebuild reproduces the slots.
///
/// Approved geometry (base-root units, +Z = entrance; model long axis = slot +X, open service bay = slot +Z):
///   Perimeter (2 per base, mirrored): between the boundary wall and the Flak arcs, one each side of the entrance; the crane
///     points radially outward with its bay facing the entrance axis. Ground / Heli: 21 deg from the front axis, centre
///     radius 0.53 (inner end on the apron at r 0.485, between the entrance corridor |x| >= 0.145 and the first Flak).
///     Air: the Air wall and its first Flak row leave no radial gap, so the pair stands just outside the first Flak row at
///     22.5 deg, radius 0.645, along the arc with the bay facing outward (>= 0.012 from every Flak). Scale 0.09.
///   Naval dock crane: in the water beside the Naval Hangar (+X side), long axis parallel to the hangar, bay facing it;
///     floats on the water surface. Naval / Heli Naval (0.13, 0.85); Air Naval (0.12, 0.92). Scale 0.11.
///   Rail track crane: beside the tracks on the base side, next to the Rail Hangar (-X end; the track bends toward the base
///     on the +X side), long axis parallel to the track, bay facing it. Rail / Heli Rail (-0.14, 1.037); Air Rail
///     (-0.15, 1.111). Scale 0.11.
/// The service positions were verified on the generated MainBuild world (all 42 Naval-family bases: the footprint stays
/// >= 0.03 inside the river; all 28 Rail-family bases: >= 0.0129 outside the rail corridor).
/// </summary>
public static class RepairCraneBuilder
{
    public const string LayoutPath = ModularFoundationBuilder.DataDir + "/RepairCraneLayout.asset";
    public const string SettingsPath = ModularFoundationBuilder.DataDir + "/RepairCraneSettings.asset";
    public const string DefinitionPath = ModularFoundationBuilder.DefinitionDir + "/RepairCrane.asset";
    public const string DisplayName = "Repair Crane";

    public static readonly string[] FbxPaths =
    {
        null,
        "Assets/TripoModels/Level 1 Repair Crane/tripo_convert_7c3834c1-ece0-41a7-886c-5410493045f5.fbx",
        "Assets/TripoModels/Level 2 Repair Crane/tripo_convert_97d82d0b-8621-46a6-8f4e-c2ad3b9cd65d.fbx",
    };

    public static string PrefabPath(int level) => $"Assets/Prefabs/Buildings/Level {level}/Level {level} {DisplayName}.prefab";

    public const float PerimeterScale = 0.09f;
    public const float ServiceScale = 0.11f;

    public struct Spot
    {
        public float x, y, z, yaw;
        public RepairCraneSeat seat;
    }

    public struct EntrySpec
    {
        public string baseType;
        public BaseLayoutFamily family;
        public RepairServiceKind service;
        public Spot right;     // the left crane mirrors it
        public Spot serviceCrane;
    }

    private static readonly Spot GroundPerimeter = new Spot { x = 0.19f, z = 0.495f, yaw = -69f, seat = RepairCraneSeat.TerrainOrFoundation };
    // Air: 22.5 deg, radius 0.645, along the arc (bay facing outward): the closest spot that clears every Flak / wall slot by
    // >= 0.012 on BOTH sides (the Air layout is not exactly symmetric) and keeps the entrance corridor free (numeric search
    // over the real slot footprints of the Air foundations).
    private static readonly Spot AirPerimeter = new Spot { x = 0.24683f, z = 0.5959f, yaw = 22.5f, seat = RepairCraneSeat.Terrain };
    private static readonly Spot GroundDock = new Spot { x = 0.13f, z = 0.85f, yaw = -90f, seat = RepairCraneSeat.Water };
    private static readonly Spot AirDock = new Spot { x = 0.12f, z = 0.92f, yaw = -90f, seat = RepairCraneSeat.Water };
    private static readonly Spot GroundTrack = new Spot { x = -0.14f, z = 1.037f, yaw = 0f, seat = RepairCraneSeat.Terrain };
    private static readonly Spot AirTrack = new Spot { x = -0.15f, z = 1.111f, yaw = 0f, seat = RepairCraneSeat.Terrain };

    public static readonly EntrySpec[] Approved =
    {
        new EntrySpec { baseType = "Tank", family = BaseLayoutFamily.Ground, service = RepairServiceKind.None, right = GroundPerimeter },
        new EntrySpec { baseType = "Naval", family = BaseLayoutFamily.Ground, service = RepairServiceKind.Naval, right = GroundPerimeter, serviceCrane = GroundDock },
        new EntrySpec { baseType = "Rail", family = BaseLayoutFamily.Ground, service = RepairServiceKind.Rail, right = GroundPerimeter, serviceCrane = GroundTrack },
        new EntrySpec { baseType = "Heli", family = BaseLayoutFamily.GroundHeli, service = RepairServiceKind.None, right = GroundPerimeter },
        new EntrySpec { baseType = "Heli Naval", family = BaseLayoutFamily.GroundHeli, service = RepairServiceKind.Naval, right = GroundPerimeter, serviceCrane = GroundDock },
        new EntrySpec { baseType = "Heli Rail", family = BaseLayoutFamily.GroundHeli, service = RepairServiceKind.Rail, right = GroundPerimeter, serviceCrane = GroundTrack },
        new EntrySpec { baseType = "Air", family = BaseLayoutFamily.Air, service = RepairServiceKind.None, right = AirPerimeter },
        new EntrySpec { baseType = "Air Naval", family = BaseLayoutFamily.Air, service = RepairServiceKind.Naval, right = AirPerimeter, serviceCrane = AirDock },
        new EntrySpec { baseType = "Air Rail", family = BaseLayoutFamily.Air, service = RepairServiceKind.Rail, right = AirPerimeter, serviceCrane = AirTrack },
    };

    // ------------------------------------------------------------------ entry points

    [MenuItem("Tools/IRONVEIL/Modular Bases/Build Repair Cranes (Row 2 Box 7)")]
    public static void BuildFromMenu() => Debug.Log(BuildAll());

    /// <summary>Batch: -executeMethod RepairCraneBuilder.BuildBatch (report via STAGE3A_OUT).</summary>
    public static void BuildBatch()
    {
        string report = BuildAll();
        ModularFoundationBuilder.WriteOut("repair_crane_build_report.txt", report);
        Debug.Log(report);
    }

    public static string BuildAll()
    {
        var log = new StringBuilder("=== Row 2 Box 7 Repair Crane builder ===\n");
        GameObject[] prefabs = EnsurePrefabs(log);
        Vector2[] modelFootprints = { Vector2.zero, ModelFootprint(prefabs[1]), ModelFootprint(prefabs[2]) };
        Vector2 envelope = Vector2.Max(modelFootprints[1], modelFootprints[2]);
        log.AppendLine($"  model footprint (model units, X by Z): L1 {modelFootprints[1].x:F4}x{modelFootprints[1].y:F4} L2 {modelFootprints[2].x:F4}x{modelFootprints[2].y:F4}");
        RepairCraneLayout layout = EnsureLayout(envelope, log);
        RepairCraneSettings settings = EnsureSettings(log);
        EnsureDefinition(prefabs, log);
        ConstructionSettings cs = AssetDatabase.LoadAssetAtPath<ConstructionSettings>(ConstructionSettingsBuilder.AssetPath);
        if (cs != null)
        {
            cs.EditorSetRepairCrane(layout, settings);
            EditorUtility.SetDirty(cs);
            log.AppendLine($"  {ConstructionSettingsBuilder.AssetPath}: repair crane layout + settings referenced");
        }
        else log.AppendLine("  ERROR no ConstructionSettings asset");

        AssetDatabase.SaveAssets();
        ApplyToExistingFoundations(layout, log);
        AssetDatabase.SaveAssets();
        log.AppendLine("=== done ===");
        return log.ToString();
    }

    // ------------------------------------------------------------------ assets

    private static GameObject[] EnsurePrefabs(StringBuilder log)
    {
        var result = new GameObject[3];
        for (int level = 1; level <= 2; level++)
        {
            string path = PrefabPath(level);
            GameObject existing = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (existing != null) { result[level] = existing; log.AppendLine($"  prefab reused: {path}"); continue; }
            GameObject fbx = AssetDatabase.LoadAssetAtPath<GameObject>(FbxPaths[level]);
            if (fbx == null) { log.AppendLine($"  ERROR missing FBX {FbxPaths[level]}"); continue; }
            GameObject inst = (GameObject)PrefabUtility.InstantiatePrefab(fbx);
            inst.name = $"Level {level} {DisplayName}";
            inst.transform.localPosition = Vector3.zero;
            GameObject saved = PrefabUtility.SaveAsPrefabAsset(inst, path, out bool ok);
            UnityEngine.Object.DestroyImmediate(inst);
            log.AppendLine($"  prefab created: {path} ok={ok} rot={saved.transform.localEulerAngles} scale={saved.transform.localScale}");
            result[level] = saved;
        }

        return result;
    }

    /// <summary>X by Z extent of a prefab placed the way BuildingPlacement places it (identity slot, unit scale), model units.</summary>
    public static Vector2 ModelFootprint(GameObject prefab)
    {
        if (prefab == null) return Vector2.zero;
        GameObject inst = UnityEngine.Object.Instantiate(prefab);
        inst.transform.position = Vector3.zero;
        inst.transform.localRotation = prefab.transform.localRotation;
        Bounds b = default; bool first = true;
        foreach (Renderer r in inst.GetComponentsInChildren<Renderer>())
        {
            if (first) { b = r.bounds; first = false; } else b.Encapsulate(r.bounds);
        }

        UnityEngine.Object.DestroyImmediate(inst);
        // Symmetric about the pivot (BuildingPlacement centres the model on the slot origin).
        return new Vector2(2f * Mathf.Max(Mathf.Abs(b.min.x), Mathf.Abs(b.max.x)), 2f * Mathf.Max(Mathf.Abs(b.min.z), Mathf.Abs(b.max.z)));
    }

    /// <summary>Yaw rotation exactly as a Transform stores it (Transform normalises), so the slots stay bit-identical to the layout.</summary>
    private static Quaternion TransformRotation(float yaw)
    {
        var go = new GameObject("rotation probe") { hideFlags = HideFlags.HideAndDontSave };
        go.transform.localRotation = Quaternion.Euler(0f, yaw, 0f);
        Quaternion q = go.transform.localRotation;
        UnityEngine.Object.DestroyImmediate(go);
        return q;
    }

    private static RepairCraneLayout.Position Make(string slotId, Spot s, bool mirror, float scale, Vector2 envelope)
    {
        float x = mirror ? -s.x : s.x, yaw = mirror ? -s.yaw : s.yaw;
        return new RepairCraneLayout.Position
        {
            slotId = slotId,
            localPosition = new Vector3(x, s.y, s.z),
            yawDegrees = yaw,
            localRotation = TransformRotation(yaw),
            reservedFootprint = new Vector2((float)Math.Round(envelope.x * scale, 5), (float)Math.Round(envelope.y * scale, 5)),
            seat = s.seat,
        };
    }

    private static RepairCraneLayout EnsureLayout(Vector2 envelope, StringBuilder log)
    {
        var entries = new List<RepairCraneLayout.Entry>();
        foreach (EntrySpec spec in Approved)
        {
            var e = new RepairCraneLayout.Entry
            {
                layoutName = spec.baseType,
                baseTypes = new[] { spec.baseType },
                family = spec.family,
                service = spec.service,
                perimeterScale = PerimeterScale,
                serviceScale = spec.service == RepairServiceKind.None ? 0f : ServiceScale,
                right = Make(RepairCraneLayout.RightSlotId, spec.right, false, PerimeterScale, envelope),
                left = Make(RepairCraneLayout.LeftSlotId, spec.right, true, PerimeterScale, envelope),
                serviceCrane = spec.service == RepairServiceKind.None ? default
                    : Make(RepairCraneLayout.ServiceSlotId(spec.service), spec.serviceCrane, false, ServiceScale, envelope),
            };
            if (!e.Validate(out string error)) log.AppendLine("  ERROR " + error);
            entries.Add(e);
        }

        RepairCraneLayout layout = AssetDatabase.LoadAssetAtPath<RepairCraneLayout>(LayoutPath);
        if (layout == null)
        {
            layout = ScriptableObject.CreateInstance<RepairCraneLayout>();
            AssetDatabase.CreateAsset(layout, LayoutPath);
        }

        layout.EditorSetEntries(entries);
        EditorUtility.SetDirty(layout);
        log.AppendLine($"  layout {LayoutPath}: {entries.Count} entries ({string.Join(", ", entries.Select(e => $"{e.layoutName}={e.CraneCount}"))})");
        return layout;
    }

    private static RepairCraneSettings EnsureSettings(StringBuilder log)
    {
        RepairCraneSettings settings = AssetDatabase.LoadAssetAtPath<RepairCraneSettings>(SettingsPath);
        if (settings == null)
        {
            settings = ScriptableObject.CreateInstance<RepairCraneSettings>();
            settings.EditorInitialize(RepairCraneSettings.DefaultRepairFractionPerSecond, RepairCraneSettings.DefaultServiceRadius);
            AssetDatabase.CreateAsset(settings, SettingsPath);
            log.AppendLine($"  settings created {SettingsPath} (approved defaults)");
        }
        else log.AppendLine($"  settings kept {SettingsPath}: {settings.RepairFractionPerSecond}/s, radius {settings.ServiceRadius}");

        return settings;
    }

    private static void EnsureDefinition(GameObject[] prefabs, StringBuilder log)
    {
        var levels = new List<BuildingDefinition.LevelModel>();
        for (int level = 1; level <= RepairCraneRules.MaxLevel; level++)
        {
            if (prefabs[level] == null) { log.AppendLine($"  WARNING model missing for RepairCrane L{level}"); continue; }
            levels.Add(new BuildingDefinition.LevelModel { level = level, prefab = prefabs[level], facingYawOffset = 0f, visualScale = 0f });
        }

        BuildingDefinition def = AssetDatabase.LoadAssetAtPath<BuildingDefinition>(DefinitionPath);
        if (def == null)
        {
            def = ScriptableObject.CreateInstance<BuildingDefinition>();
            AssetDatabase.CreateAsset(def, DefinitionPath);
        }

        string note = "Repair Crane (Row 2 Box 7): 2 per base (perimeter, one each side of the entrance), 3 on Naval / Rail bases " +
                      "(+ the dock / track crane; RepairCraneLayout). Models present for building levels 1, 2. L2 is the approved maximum " +
                      "level (RepairCraneRules). Instance scale = the slot's (perimeter 0.09, service 0.11).";
        def.EditorInitialize(BuildingType.RepairCrane, DisplayName, PerimeterScale, 3, levels, note);
        EditorUtility.SetDirty(def);

        BuildingCatalog catalog = AssetDatabase.LoadAssetAtPath<BuildingCatalog>(ModularFoundationBuilder.CatalogPath);
        var defs = new List<BuildingDefinition>(catalog.Definitions);
        int at = defs.FindIndex(d => d != null && d.Type == BuildingType.RepairCrane);
        if (at >= 0) defs[at] = def; else defs.Add(def);
        catalog.EditorSetDefinitions(defs);
        EditorUtility.SetDirty(catalog);
        log.AppendLine($"  definition {DefinitionPath}: levels [{string.Join(", ", levels.Select(l => l.level))}]; catalog {defs.Count} definitions");
    }

    // ------------------------------------------------------------------ slots

    /// <summary>
    /// Adds the base type's crane slots (own group, appended to <paramref name="slots"/>). Used by
    /// ModularFoundationBuilder.BuildFoundation and by ApplyToExistingFoundations.
    /// </summary>
    public static void AddCraneSlots(string baseType, Transform root, List<BuildingSlot> slots, StringBuilder log)
    {
        RepairCraneLayout layout = AssetDatabase.LoadAssetAtPath<RepairCraneLayout>(LayoutPath);
        RepairCraneLayout.Entry entry = layout != null ? layout.ForBaseType(baseType) : null;
        if (entry == null) { log.AppendLine("  repair crane slots: none (no frozen RepairCraneLayout entry for this base type)"); return; }
        if (!entry.Validate(out string error)) { log.AppendLine($"  ERROR repair crane layout '{entry.layoutName}' invalid: {error}; no crane slots added"); return; }

        GameObject group = new GameObject(RepairCraneLayout.SlotGroupName);
        group.transform.SetParent(root, false);
        // In the hierarchy the crane group goes just before the wall installation group, which stays the root's last child
        // (validated); in BaseBuildingState the crane slots are appended after every existing slot.
        Transform wall = root.Find(WallInstallationLayout.SlotGroupName);
        if (wall != null) group.transform.SetSiblingIndex(wall.GetSiblingIndex());
        foreach (RepairCraneLayout.Position p in entry.Positions())
        {
            GameObject go = new GameObject("Slot " + p.slotId);
            go.transform.SetParent(group.transform, false);
            go.transform.localPosition = p.localPosition;
            go.transform.localRotation = p.localRotation;
            go.transform.localScale = Vector3.one;
            BuildingSlot slot = go.AddComponent<BuildingSlot>();
            bool onGround = p.seat != RepairCraneSeat.Water;
            slot.EditorInitialize(p.slotId, new[] { BuildingType.RepairCrane }, entry.ScaleOf(p.slotId), p.reservedFootprint, onGround);
            slot.EditorSetFoundationSupport(p.seat == RepairCraneSeat.TerrainOrFoundation);
            slots.Add(slot);
            log.AppendLine($"  crane slot {p.slotId,-18} ({p.localPosition.x:F4}, {p.localPosition.y:F4}, {p.localPosition.z:F4}) yaw {p.yawDegrees:F2} " +
                           $"scale {entry.ScaleOf(p.slotId):F3} footprint {p.reservedFootprint.x:F4}x{p.reservedFootprint.y:F4} seat {p.seat}");
        }

        log.AppendLine($"  repair crane slots from frozen layout '{entry.layoutName}': {entry.CraneCount} ({entry.service})");
    }

    /// <summary>Replaces ONLY the crane slot group of each existing foundation prefab (everything else untouched).</summary>
    public static void ApplyToExistingFoundations(RepairCraneLayout layout, StringBuilder log)
    {
        foreach (ModularFoundationBuilder.BaseSpec spec in ModularFoundationBuilder.Bases)
        {
            string path = ModularFoundationBuilder.FoundationPath(spec.baseType);
            GameObject root = PrefabUtility.LoadPrefabContents(path);
            try
            {
                BaseBuildingState state = root.GetComponent<BaseBuildingState>();
                var slots = state.Slots.Where(s => s != null && !s.Accepts(BuildingType.RepairCrane)).ToList();
                Transform old = root.transform.Find(RepairCraneLayout.SlotGroupName);
                if (old != null) UnityEngine.Object.DestroyImmediate(old.gameObject);
                log.AppendLine($"{spec.baseType}:");
                AddCraneSlots(spec.baseType, root.transform, slots, log);
                state.EditorSetSlots(slots);
                PrefabUtility.SaveAsPrefabAsset(root, path, out bool ok);
                log.AppendLine($"  saved {path} ok={ok}; slots {slots.Count}");
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(root);
            }
        }
    }
}
