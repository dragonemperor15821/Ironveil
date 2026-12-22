using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Ironveil.Economy;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

/// <summary>
/// Builds the aircraft from their imported Tripo models (re-runnable; it owns only the files it names): import settings,
/// material, prefab, menu artwork, UnitDefinition, AircraftCatalog and the eligible base types. The prefab draws the FBX's
/// own mesh (no copy). Flight and attacks are animated at runtime (AircraftFlight).
///
/// SPECIFICATIONS: <see cref="Units"/> holds what has been confirmed. Every <see cref="Agreed"/> value left out is flagged
/// unresolved: it stays 0, shows as "UNRESOLVED" and blocks production, never replaced by a guess. To complete an aircraft,
/// fill in its Agreed values and run IRONVEIL / Units / Build Aircraft.
/// </summary>
public static class AircraftBuilder
{
    private const string ModelRoot = "Assets/TripoModels/Aircraft/";
    private const string PrefabRoot = "Assets/Prefabs/Units/WW2/Aircraft/";
    private const string DataRoot = "Assets/Data/Units/WW2/Aircraft/";
    private const string ArtRoot = "Assets/IRONVEIL/UI/Aircraft/";
    public const string CatalogPath = "Assets/Data/Units/Resources/" + AircraftCatalog.ResourcePath + ".asset";

    /// <summary>Height above the ground (world units): clear of the base buildings. Visual choice.</summary>
    public const float FlightAltitude = 2.5f;

    /// <summary>Bases with aircraft hangars.</summary>
    public static readonly TroopBaseType[] BaseTypes = { TroopBaseType.Air, TroopBaseType.AirNaval, TroopBaseType.AirRail };

    /// <summary>The agreed aircraft configuration table. null = not supplied yet.</summary>
    public sealed class Agreed
    {
        /// <summary>The purchase price: Iron, Aluminium and Military (MP). Fuel is consumption, not part of the price.</summary>
        public UnitCost[] costs;
        public int fuelConsumption;
        public float? productionSeconds, reloadSeconds, armour, weaponRange, sightRange, speed;
        public int? groupSize;

        /// <summary>One complete row of the approved tables (2026-12-20).</summary>
        public static Agreed Row(long iron, long aluminium, long mp, int fuel, float build, float reload, float armour, float range, float sight, float speed, int group) => new Agreed
        {
            costs = new[]
            {
                new UnitCost { resource = ResourceType.Iron, amount = iron },
                new UnitCost { resource = ResourceType.Aluminium, amount = aluminium },
                new UnitCost { resource = ResourceType.Military, amount = mp },
            },
            fuelConsumption = fuel, productionSeconds = build, reloadSeconds = reload, armour = armour,
            weaponRange = range, sightRange = sight, speed = speed, groupSize = group,
        };
    }

    public sealed class Spec
    {
        public string id, name, folder, texture, description;
        public AircraftRole role;
        public int slot;
        /// <summary>Longest horizontal side in world units (visual scale; a tank is 0.6 long).</summary>
        public float size;
        /// <summary>Turn that points the model's nose to +Z.</summary>
        public float noseYaw;
        public float normal, special;
        /// <summary>What the specialised firepower applies to: one domain, or the buildings (Flaks) of a base.</summary>
        public UnitDomain? specialDomain;
        /// <summary>0 = unlimited.</summary>
        public int ammunition;
        public string ammunitionUnit = string.Empty;
        public bool stealth, detectsStealth;
        public Agreed agreed = new Agreed();

        public string MaterialPath => $"{ModelRoot}{folder}/Materials/{texture}.mat";
        public string PrefabPath => $"{PrefabRoot}{name}.prefab";
        public string DefinitionPath => $"{DataRoot}{name}.asset";
        public string ArtworkPath => $"{ArtRoot}{name}.png";
        public string FbxPath => Directory.GetFiles(ModelRoot + folder, "*.fbx").Single().Replace('\\', '/');
        public string Texture(string kind) => $"{Path.ChangeExtension(FbxPath, ".fbm")}/{texture}_{kind}";
    }

    public static readonly Spec[] Units =
    {
        new Spec { id = "il2", name = "Il-2 Sturmovik", folder = "Il-2 Sturmovik", texture = "Il-2_Sturmovik", role = AircraftRole.AntiGround, slot = 1, size = 0.9f, noseYaw = -90f,
            normal = 150, special = 2500, specialDomain = UnitDomain.Ground, description = "Armoured ground-attack aircraft, specialised against ground units.",
            agreed = Agreed.Row(iron: 400000, aluminium: 1800000, mp: 650, fuel: 550, build: 150, reload: 2.5f, armour: 1900, range: 7, sight: 15, speed: 4.5f, group: 4) },
        new Spec { id = "a20", name = "A-20 Havoc", folder = "A20 Havoc", texture = "A20_Havoc", role = AircraftRole.AntiGround, slot = 2, size = 1.05f, noseYaw = -90f,
            normal = 175, special = 2200, specialDomain = UnitDomain.Ground, description = "Twin-engine attack aircraft, specialised against ground units.",
            agreed = Agreed.Row(iron: 350000, aluminium: 1600000, mp: 550, fuel: 500, build: 135, reload: 2.2f, armour: 1250, range: 8, sight: 17, speed: 6, group: 4) },
        new Spec { id = "me109", name = "Me 109", folder = "Me109", texture = "Me109", role = AircraftRole.AntiAir, slot = 1, size = 0.75f, noseYaw = -90f,
            normal = 100, special = 1800, specialDomain = UnitDomain.Aircraft, description = "Fighter, specialised against aircraft.",
            agreed = Agreed.Row(iron: 200000, aluminium: 900000, mp: 400, fuel: 350, build: 90, reload: 1.5f, armour: 850, range: 7, sight: 17, speed: 6, group: 6) },
        new Spec { id = "me262", name = "Me 262", folder = "Me262", texture = "Me262", role = AircraftRole.AntiAir, slot = 2, size = 0.85f,
            normal = 500, special = 7000, specialDomain = UnitDomain.Aircraft, ammunition = 40, ammunitionUnit = "rounds", description = "Jet fighter, specialised against aircraft. Needs ammunition.",
            agreed = Agreed.Row(iron: 550000, aluminium: 2500000, mp: 750, fuel: 650, build: 210, reload: 2, armour: 1100, range: 9, sight: 19, speed: 8, group: 3) },
        new Spec { id = "b7a", name = "B7A Ryusei", folder = "B7A Ryusei", texture = "B7A_Ryusei", role = AircraftRole.AntiNaval, slot = 1, size = 0.95f, noseYaw = -90f,
            normal = 150, special = 3500, specialDomain = UnitDomain.Naval, description = "Carrier attack aircraft, specialised against naval units.",
            agreed = Agreed.Row(iron: 350000, aluminium: 1700000, mp: 600, fuel: 500, build: 150, reload: 3, armour: 1200, range: 8, sight: 17, speed: 5.5f, group: 3) },
        new Spec { id = "typhoon", name = "Hawker Typhoon", folder = "Hawker Typhoon", texture = "Hawker_Typhoon", role = AircraftRole.AntiRail, slot = 1, size = 0.85f, noseYaw = -90f,
            normal = 175, special = 3500, specialDomain = UnitDomain.Rail, description = "Fighter-bomber, specialised against rail units.",
            agreed = Agreed.Row(iron: 400000, aluminium: 1900000, mp: 600, fuel: 550, build: 150, reload: 2.5f, armour: 1700, range: 8, sight: 16, speed: 5.5f, group: 4) },
        new Spec { id = "b29", name = "B-29 Superfortress", folder = "B29 Superfortress", texture = "B29_Superfortress", role = AircraftRole.AntiBase, slot = 1, size = 1.7f, noseYaw = -90f,
            normal = 250, special = 2500, description = "Heavy bomber, specialised against buildings.",
            agreed = Agreed.Row(iron: 900000, aluminium: 5000000, mp: 1200, fuel: 1000, build: 300, reload: 5, armour: 2200, range: 10, sight: 18, speed: 4, group: 1) },
        new Spec { id = "ho229", name = "Ho 229", folder = "Horten Ho 229", texture = "Horten_Ho_229", role = AircraftRole.AntiBase, slot = 2, size = 1.0f,
            normal = 500, special = 7000, ammunition = 30, ammunitionUnit = "rounds", stealth = true, description = "Stealth flying wing, specialised against buildings. Needs ammunition.",
            agreed = Agreed.Row(iron: 1100000, aluminium: 6000000, mp: 1000, fuel: 850, build: 330, reload: 4, armour: 1450, range: 9, sight: 20, speed: 7, group: 1) },
        new Spec { id = "p47", name = "P-47 Thunderbolt", folder = "P47 Thunderbolt", texture = "P47_Thunderbolt", role = AircraftRole.Multipurpose, slot = 1, size = 0.85f, noseYaw = -90f,
            normal = 150, special = 1200, specialDomain = UnitDomain.Ground, description = "Multipurpose fighter, stronger against ground units.",
            agreed = Agreed.Row(iron: 250000, aluminium: 1200000, mp: 450, fuel: 450, build: 100, reload: 2, armour: 1600, range: 7, sight: 16, speed: 5, group: 5) },
        new Spec { id = "p38", name = "P-38 Lightning", folder = "P38 Lightning", texture = "P38_Lightning", role = AircraftRole.Multipurpose, slot = 2, size = 1.0f,
            normal = 180, special = 1200, specialDomain = UnitDomain.Aircraft, detectsStealth = true, description = "Multipurpose fighter and reconnaissance aircraft: stronger against aircraft, detects stealth.",
            agreed = Agreed.Row(iron: 300000, aluminium: 1500000, mp: 500, fuel: 500, build: 120, reload: 1.8f, armour: 1250, range: 8, sight: 28, speed: 5.5f, group: 5) },
    };

    [MenuItem("IRONVEIL/Units/Build Aircraft")]
    public static void BuildMenu() => Build();

    /// <summary>Batch: -executeMethod AircraftBuilder.BuildBatch</summary>
    public static void BuildBatch()
    {
        try
        {
            Build();
            EditorApplication.Exit(0);
        }
        catch (Exception e)
        {
            Debug.LogException(e);
            EditorApplication.Exit(1);
        }
    }

    public static void Build()
    {
        foreach (string f in new[] { PrefabRoot, DataRoot, ArtRoot }) TankModelBuilder.EnsureFolder(f.TrimEnd('/'));
        AircraftCatalog catalog = LoadOrCreate<AircraftCatalog>(CatalogPath);
        var eligibility = AssetDatabase.LoadAssetAtPath<UnitEligibilityTable>(TankModelBuilder.EligibilityPath);
        catalog.entries.Clear();
        foreach (Spec s in Units)
        {
            ConfigureImports(s);
            GameObject prefab = BuildPrefab(s, BuildMaterial(s));
            UnitDefinition d = BuildDefinition(s, prefab);
            catalog.entries.Add(new AircraftCatalog.Entry { definition = d, role = s.role, slot = s.slot });
            if (eligibility.Find(d) == null)
                eligibility.entries.Add(new UnitEligibilityTable.Entry { unit = d, eligibleBaseTypes = new List<TroopBaseType>(BaseTypes) });
        }

        catalog.cloakedMaterial = BuildCloakedMaterial(Units.Single(u => u.stealth));
        EditorUtility.SetDirty(catalog);
        EditorUtility.SetDirty(eligibility);
        AssetDatabase.SaveAssets();
        if (!catalog.Validate(out string error)) throw new InvalidOperationException("Aircraft catalog: " + error);
        Debug.Log("[AircraftBuilder] " + string.Join("\n", catalog.entries.Select(e =>
            $"{e.role} {e.slot}: {e.definition.displayName}; unresolved: {UnitDefinition.FieldNames(e.definition.unresolvedSpecs)}")));
    }

    private static T LoadOrCreate<T>(string path) where T : ScriptableObject
    {
        var asset = AssetDatabase.LoadAssetAtPath<T>(path);
        if (asset != null) return asset;
        asset = ScriptableObject.CreateInstance<T>();
        AssetDatabase.CreateAsset(asset, path);
        return asset;
    }

    private static void ConfigureImports(Spec s)
    {
        TankModelBuilder.SetTexture(s.Texture("basecolor.jpg"), TextureImporterType.Default, true);
        TankModelBuilder.SetTexture(s.Texture("normal.jpg"), TextureImporterType.NormalMap, false);
        TankModelBuilder.SetTexture(s.Texture("metallic_Smoothness.png"), TextureImporterType.Default, false);
        var model = (ModelImporter)AssetImporter.GetAtPath(s.FbxPath);
        if (model.materialImportMode == ModelImporterMaterialImportMode.None && !model.importAnimation) return;
        model.materialImportMode = ModelImporterMaterialImportMode.None;
        model.animationType = ModelImporterAnimationType.None;
        model.importAnimation = false;
        model.SaveAndReimport();
    }

    private static Material BuildMaterial(Spec s)
    {
        var template = AssetDatabase.LoadAssetAtPath<Material>(TankModelBuilder.TemplateMaterialPath);
        var mat = AssetDatabase.LoadAssetAtPath<Material>(s.MaterialPath);
        if (mat == null)
        {
            TankModelBuilder.EnsureFolder(Path.GetDirectoryName(s.MaterialPath).Replace('\\', '/'));
            mat = new Material(template);
            AssetDatabase.CreateAsset(mat, s.MaterialPath);
        }
        else mat.CopyPropertiesFromMaterial(template);

        var colour = AssetDatabase.LoadAssetAtPath<Texture2D>(s.Texture("basecolor.jpg"));
        mat.SetTexture("_BaseMap", colour);
        mat.SetTexture("_MainTex", colour);
        mat.SetTexture("_BumpMap", AssetDatabase.LoadAssetAtPath<Texture2D>(s.Texture("normal.jpg")));
        mat.SetTexture("_MetallicGlossMap", AssetDatabase.LoadAssetAtPath<Texture2D>(s.Texture("metallic_Smoothness.png")));
        mat.SetColor("_BaseColor", Color.white);
        mat.EnableKeyword("_NORMALMAP");
        mat.EnableKeyword("_METALLICSPECGLOSSMAP");
        EditorUtility.SetDirty(mat);
        return mat;
    }

    public const string CloakedMaterialPath = DataRoot + "Aircraft Cloaked.mat";

    /// <summary>The aircraft's own material, alpha-blended but still writing depth, so it looks like one see-through body.</summary>
    private static Material BuildCloakedMaterial(Spec s)
    {
        var solid = AssetDatabase.LoadAssetAtPath<Material>(s.MaterialPath);
        var mat = AssetDatabase.LoadAssetAtPath<Material>(CloakedMaterialPath);
        if (mat == null) AssetDatabase.CreateAsset(mat = new Material(solid), CloakedMaterialPath);
        else mat.CopyPropertiesFromMaterial(solid);
        mat.SetFloat("_Surface", 1f);
        mat.SetFloat("_Blend", 0f);
        mat.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.SrcAlpha);
        mat.SetFloat("_DstBlend", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
        mat.SetFloat("_SrcBlendAlpha", (float)UnityEngine.Rendering.BlendMode.One);
        mat.SetFloat("_DstBlendAlpha", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
        mat.SetFloat("_ZWrite", 1f);
        mat.SetFloat("_BlendModePreserveSpecular", 0f);
        mat.SetColor("_BaseColor", new Color(1f, 1f, 1f, AircraftFlight.CloakedOpacity));
        mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
        mat.SetOverrideTag("RenderType", "Transparent");
        mat.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent;
        EditorUtility.SetDirty(mat);
        return mat;
    }

    /// <summary>Batch: only the see-through material and its place in the catalog; nothing else is rebuilt.</summary>
    public static void BuildCloakedMaterialBatch()
    {
        var catalog = AssetDatabase.LoadAssetAtPath<AircraftCatalog>(CatalogPath);
        catalog.cloakedMaterial = BuildCloakedMaterial(Units.Single(u => u.stealth));
        EditorUtility.SetDirty(catalog);
        AssetDatabase.SaveAssets();
    }

    private static GameObject BuildPrefab(Spec s, Material material)
    {
        MeshFilter source = AssetDatabase.LoadAssetAtPath<GameObject>(s.FbxPath).GetComponentsInChildren<MeshFilter>(true).Single();
        var root = new GameObject(s.name);
        try
        {
            Transform body = Child(root.transform, "Airframe");
            body.localRotation = Quaternion.Euler(0f, s.noseYaw, 0f) * source.transform.rotation;
            body.localScale = source.transform.lossyScale;
            body.gameObject.AddComponent<MeshFilter>().sharedMesh = source.sharedMesh;
            MeshRenderer drawn = body.gameObject.AddComponent<MeshRenderer>();
            drawn.sharedMaterial = material;
            Vector3 size = drawn.bounds.size;
            body.localScale *= s.size / Mathf.Max(size.x, size.z);
            body.localPosition = -drawn.bounds.center; // the root is the middle of the aircraft
            Bounds b = drawn.bounds;

            Transform gun = Child(root.transform, "Gun");
            Transform muzzle = Child(gun, "Muzzle");
            muzzle.localPosition = new Vector3(0f, 0f, b.extents.z);

            var unit = root.AddComponent<GroundUnit>();
            var mover = root.AddComponent<GroundMover>();
            var aimer = root.AddComponent<TurretAimer>();
            aimer.BindFixed(gun, muzzle); // fixed forward guns: the whole aircraft turns to aim
            var weapon = root.AddComponent<UnitWeapon>();
            weapon.TracerMaterial = AssetDatabase.LoadAssetAtPath<Material>(TankModelBuilder.TracerMaterialPath);
            var health = root.AddComponent<UnitHealth>();
            unit.SelectionMaterial = AssetDatabase.LoadAssetAtPath<Material>(TankModelBuilder.SelectionMaterialPath);
            var so = new SerializedObject(unit);
            so.FindProperty("mover").objectReferenceValue = mover;
            so.FindProperty("turret").objectReferenceValue = aimer;
            so.FindProperty("weapon").objectReferenceValue = weapon;
            so.FindProperty("health").objectReferenceValue = health;
            so.FindProperty("aimHeight").floatValue = 0f;
            so.ApplyModifiedPropertiesWithoutUndo();
            var box = root.AddComponent<BoxCollider>();
            box.isTrigger = true;
            box.size = b.size;
            var rigid = root.AddComponent<Rigidbody>(); // as on the troops: kinematic, only for picking
            rigid.isKinematic = true;
            rigid.useGravity = false;
            return PrefabUtility.SaveAsPrefabAsset(root, s.PrefabPath);
        }
        finally
        {
            Object.DestroyImmediate(root);
        }
    }

    private static Transform Child(Transform parent, string name)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        return go.transform;
    }

    private static UnitDefinition BuildDefinition(Spec s, GameObject prefab)
    {
        UnitDefinition d = LoadOrCreate<UnitDefinition>(s.DefinitionPath);
        d.unitId = s.id;
        d.displayName = s.name;
        d.era = "WW2";
        d.branch = "Aircraft";
        d.unitClass = ObjectNames.NicifyVariableName(s.role.ToString()).Replace("Anti ", "Anti-");
        d.description = s.description;
        d.prefab = prefab;
        d.artwork = RenderArtwork(s, prefab);
        d.menuCategory = BaseMenuCategory.None; // hangar menu only
        d.menuBox = 1;
        d.domain = UnitDomain.Aircraft;
        d.flightAltitude = FlightAltitude;
        d.repairCategory = RepairUnitCategory.Aircraft;
        d.weaponMount = WeaponMount.FixedCasemate;
        Vector3 size = prefab.GetComponent<BoxCollider>().size;
        d.halfLength = size.z * 0.5f;
        d.footprintRadius = Mathf.Max(size.x, size.z) * 0.5f;

        // Normal firepower against everything, the specialised one only against its own target category.
        d.engages = UnitDomainMask.Ground | UnitDomainMask.Air | UnitDomainMask.Rail | UnitDomainMask.Naval;
        float Against(UnitDomain domain) => s.specialDomain == domain ? s.special : s.normal;
        d.firepower = Against(UnitDomain.Ground);
        d.firepowerVsHelicopters = Against(UnitDomain.Helicopter);
        d.firepowerVsAircraft = Against(UnitDomain.Aircraft);
        d.firepowerVsRail = Against(UnitDomain.Rail);
        d.firepowerVsNaval = Against(UnitDomain.Naval);
        d.firepowerVsBase = s.specialDomain == null ? s.special : s.normal;
        d.effectiveAgainst = s.specialDomain == null ? "Buildings" : s.specialDomain == UnitDomain.Aircraft ? "Aircraft" : s.specialDomain + " units";
        d.ammunitionCapacity = s.ammunition;
        d.ammunitionUnit = s.ammunitionUnit;
        d.airResupply = s.ammunition > 0;
        d.stealth = s.stealth;
        d.detectsStealth = s.detectsStealth;

        Agreed a = s.agreed;
        UnitSpecField missing = UnitSpecField.None;
        float Value(float? v, UnitSpecField field)
        {
            if (!v.HasValue) missing |= field;
            return v ?? 0f;
        }

        if (a.costs == null) missing |= UnitSpecField.Costs;
        d.costs = new List<UnitCost>(a.costs ?? new UnitCost[0]);
        d.fuelConsumption = a.fuelConsumption;
        d.productionSeconds = Value(a.productionSeconds, UnitSpecField.ProductionTime);
        d.reloadSeconds = Value(a.reloadSeconds, UnitSpecField.Reload);
        d.armour = Value(a.armour, UnitSpecField.Armour);
        d.weaponRangeSC = Value(a.weaponRange, UnitSpecField.WeaponRange);
        d.sightRangeSC = Value(a.sightRange, UnitSpecField.SightRange);
        d.speedSC = Value(a.speed, UnitSpecField.Speed);
        d.groupSize = (int)Value(a.groupSize, UnitSpecField.GroupSize);
        d.dedicatedGroups = false; // a troop-group setting; aircraft use AircraftGroups
        d.unresolvedSpecs = missing;
        EditorUtility.SetDirty(d);
        return d;
    }

    private static Sprite RenderArtwork(Spec s, GameObject prefab)
    {
        TankModelBuilder.RenderTo(prefab, s.ArtworkPath, 0f, 28f, 150f, 0.85f);
        AssetDatabase.ImportAsset(s.ArtworkPath, ImportAssetOptions.ForceUpdate);
        var importer = (TextureImporter)AssetImporter.GetAtPath(s.ArtworkPath);
        if (importer.textureType != TextureImporterType.Sprite || importer.mipmapEnabled)
        {
            importer.textureType = TextureImporterType.Sprite;
            importer.spriteImportMode = SpriteImportMode.Single;
            importer.mipmapEnabled = false;
            importer.alphaIsTransparency = false;
            importer.SaveAndReimport();
        }

        return AssetDatabase.LoadAssetAtPath<Sprite>(s.ArtworkPath);
    }

    /// <summary>Verification renders (not assets) from above and from the side into IRONVEIL_RENDER_DIR.</summary>
    public static void RenderCheckBatch()
    {
        string dir = Environment.GetEnvironmentVariable("IRONVEIL_RENDER_DIR");
        foreach (Spec s in Units)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(s.PrefabPath);
            TankModelBuilder.RenderTo(prefab, Path.Combine(dir, s.id + "_top.png"), 0f, 89f, 0f);
            TankModelBuilder.RenderTo(prefab, Path.Combine(dir, s.id + "_side.png"), 0f, 5f, 270f);
        }

        EditorApplication.Exit(0);
    }
}
