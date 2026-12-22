using System;
using System.Collections.Generic;
using System.IO;
using Ironveil.Economy;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

/// <summary>
/// Builds the Row 3 troop units from their imported Tripo models (re-runnable; it owns only the files it lists), one
/// <see cref="Spec"/> per unit:
///   - texture / FBX import settings (normal map, linear packed metallic-smoothness map, readable mesh, no materials);
///   - Materials/&lt;Asset&gt;.mat, cloned from the existing Tripo Flak material (same URP Lit setup);
///   - the single Tripo mesh split into Hull, Running Gear, Turret and Gun meshes (Meshes/), each re-pivoted in the
///     vehicle frame (+Z forward, +Y up): Turret at the turret ring / gun mount centre, Gun at the mantlet, plus a
///     Muzzle point (part boundaries measured per model, see the Spec values);
///   - the prefab under Assets/Prefabs/Units/WW2/&lt;class&gt;/ with the shared unit components;
///   - the menu artwork (rendered, same 357x281 white-background style as the Flak artwork);
///   - the UnitDefinition (CONFIRMED values only; every value the design has not supplied is flagged unresolved and
///     left at 0), the UnitCatalog (Resources) and the deployment settings asset.
/// Eligibility (which base types may produce a unit) is written only for units the user decided (all five Row 3 troops,
/// approved 2026-12-03: the four light tanks every base type except the Heli types, the Breda 501 Tank Bases only); a unit
/// without a decision would get no entry: fail closed, never invented.
/// Animation: a VehicleAnimator (procedural, like TurretAimer) on every prefab; wheeled vehicles (Spec.Wheels) get their
/// wheels split into separate re-pivoted meshes under Running Gear.
/// Row 4 (2026-12-04): the Medium anti-air troops (Wirbelwind, Ostwind, Type 98 AA Tank), round open turrets split at the
/// measured ring (Spec.TurretRadius). Build them alone with -executeMethod TankModelBuilder.BuildMediumBatch.
/// Row 5 (2026-12-07): the heavy tanks (King Tiger, Tiger I, Churchill IV, Panzer VIII Maus) with box turrets measured
/// from filled side / top projections, and the T28 with a FIXED casemate gun (Spec.FixedGun: no turret part, the gun is a
/// child of the hull and TurretAimer is bound in fixed mode, so the whole vehicle turns to aim). Build them alone with
/// -executeMethod TankModelBuilder.BuildHeavyBatch.
/// Row 6 (2026-12-07): the artillery (Karl-Gerät, Katyusha, M7 Priest, 194 mm GPF, Wespe), every one a FIXED gun (the
/// T28 casemate mode: the whole vehicle aims). Build them alone with -executeMethod TankModelBuilder.BuildArtilleryBatch.
/// Row 7 (2026-12-08): the tank destroyers (M18 Hellcat, M10 Wolverine, Jagdpanzer IV, Jagdtiger). EVERY piece has an
/// independently rotating turret (user rule), including the historically casemate Jagdpanzer IV and Jagdtiger: their
/// casemate superstructure is split as the turret (Spec.RectangularTurretDeck covers its rectangular footprint on the
/// hull). Build them alone with -executeMethod TankModelBuilder.BuildTankDestroyerBatch.
/// Row 8 (2026-12-08): "Special". Three SUPPORT vehicles (Conquest Truck - source folder "APC" -, Ammunition Support
/// Tank, Karl Ammunition Tank) with NO weapon (Spec.NoWeapon: hull and running gear only, no turret, gun or muzzle) and
/// four multipurpose tanks (M3 Lee, Panzer IV, M4 Sherman, Comet) with rotating turrets and one firepower for every
/// target. Build them alone with -executeMethod TankModelBuilder.BuildSpecialBatch.
/// Row 4 additions (2026-12-09): the Anti-Rail (Sd.Kfz. 234/4 PaKwagen, Panzerwerfer 42) and Anti-Boat (LVT(A)-4, M40 Gun
/// Motor Carriage) vehicles in Row 4 Boxes 4-7. Their weapons engage ONLY trains (UnitDomain.Rail) or ONLY naval vessels
/// (UnitDomain.Naval). The first three have a rotating weapon mount; the M40 is a FIXED gun (the whole vehicle aims). Build
/// them alone with -executeMethod TankModelBuilder.BuildRailNavalBatch (BuildMediumBatch would also rebuild the anti-air row).
/// Menu: IRONVEIL / Units / Build Row 3 Troops. Batch: -executeMethod TankModelBuilder.BuildBatch
/// </summary>
public static class TankModelBuilder
{
    public const string TemplateMaterialPath = "Assets/TripoModels/Level 2 Base Flak/Materials/Level_2_Base_Flak.mat";
    public const string CatalogPath = "Assets/Data/Units/Resources/" + UnitCatalog.ResourcePath + ".asset";
    public const string EligibilityPath = "Assets/Data/Units/Resources/" + UnitEligibilityTable.ResourcePath + ".asset";
    public const string SettingsPath = "Assets/Data/Units/Resources/" + UnitDeploymentSettings.ResourcePath + ".asset";
    public const string SelectionMaterialPath = "Assets/Data/Units/Materials/Unit Selection Ring.mat";
    public const string TracerMaterialPath = "Assets/Data/Units/Materials/Unit Shot Tracer.mat";

    /// <summary>
    /// One unit: model files, part boundaries (model-length units of the vehicle frame: f = forward, x = lateral,
    /// h = height above the lowest point; triangles are classified by centroid) and the definition data.
    /// </summary>
    public sealed class Spec
    {
        public string Folder;          // Assets/TripoModels/<Folder>
        public string FbxUuid;         // tripo_convert_<uuid>.fbx / .fbm
        public string TexturePrefix;   // <prefix>_basecolor.jpg ...
        public string AssetName;       // material / mesh / definition file stem
        public string DisplayName;     // prefab + artwork file name, menu title
        public string UnitClass;       // "Light Tanks" (also the prefab / data / artwork folder)
        public string UnitId;
        public string Description;
        public int MenuBox;
        /// <summary>World length (visual scale). Kept within the 35(t)'s footprint (length AND width) so the formation's preserved slots never move.</summary>
        public float WorldLength;
        public float TurretBottomH, TurretRearF, TurretFrontF = 9f, TurretBustleRearF, TurretBustleMinH, TurretHalfWidth;
        public float GunRearF, GunHalfWidth, GunMinH, RunningGearMinX, RunningGearMaxH;
        /// <summary>
        /// Round turret (the open anti-air turrets): when above 0, the turret is every triangle above TurretBottomH inside
        /// this radius of (x 0, f TurretCentreF) - the measured turret ring - and its pivot is the ring centre (instead
        /// of the box test and the turret's bounding-box centre).
        /// </summary>
        public float TurretRadius, TurretCentreF;
        /// <summary>Menu row (Row 3 = Light, Row 4 = Medium).</summary>
        public BaseMenuCategory MenuCategory = BaseMenuCategory.Light;
        /// <summary>Measured front along the model's length axis: +1 / -1, or 0 = detect it from the high barrel overhang.</summary>
        public int FrontAlongAxis;
        /// <summary>Writes the CONFIRMED specification (and the unresolved flags) into the definition.</summary>
        public Action<UnitDefinition> ApplySpecification;
        /// <summary>Decided eligible base types, or null when the user has not decided (no entry is written).</summary>
        public TroopBaseType[] EligibleBaseTypes;
        /// <summary>
        /// Wheeled vehicle: the running gear's wheels are separate round shells, split into their own re-pivoted meshes
        /// so VehicleAnimator can spin them. 0 = tracked (track and road wheels are one fused shell per side: not split).
        /// </summary>
        public int Wheels;
        /// <summary>
        /// Casemate gun fixed in the hull (T28): no turret part, no turret ring; the gun (barrel + mantlet) is split from
        /// the hull only so it can recoil, is a child of the hull and never rotates on it.
        /// </summary>
        public bool FixedGun;
        /// <summary>Recoil travel (fraction of the gun's length) for VehicleAnimator; below 0 keeps its default. 0 = no recoil (a rocket rack does not slide back).</summary>
        public float RecoilFraction = -1f;
        /// <summary>
        /// The turret is a box casemate as wide as the hull top (Jagdpanzer IV, Jagdtiger): the deck plate under it is a
        /// rectangle of the casemate's measured BASE (DeckRearF..DeckFrontF, |x| below DeckHalfWidth) instead of the
        /// elliptical ring: hidden under the casemate at rest, it covers exactly what the traverse uncovers.
        /// </summary>
        public bool RectangularTurretDeck;
        public float DeckRearF, DeckFrontF, DeckHalfWidth;
        /// <summary>
        /// Row 8 support vehicle (Conquest Truck, ammunition carriers): NO weapon. The model is split only into hull and
        /// running gear (no turret, gun, turret ring or muzzle); TurretAimer is bound to nothing, so nothing ever rotates
        /// to aim and no shot can leave the vehicle.
        /// </summary>
        public bool NoWeapon;
        /// <summary>
        /// Front limit of the gun part (model-length units; 9 = none, every earlier unit). The Panzerwerfer 42's launcher is
        /// as high as the cab antenna in front of it: the limit keeps the antenna in the hull.
        /// </summary>
        public float GunFrontF = 9f;
        /// <summary>File-safe stem of the prefab / artwork files when the display name is not one ("Sd.Kfz. 234/4"); null = DisplayName.</summary>
        public string FileName;
        public string FileStem => string.IsNullOrEmpty(FileName) ? DisplayName : FileName;

        public string ModelDir => "Assets/TripoModels/" + Folder;
        public string FbxPath => $"{ModelDir}/tripo_convert_{FbxUuid}.fbx";
        public string TextureDir => $"{ModelDir}/tripo_convert_{FbxUuid}.fbm";
        public string MaterialPath => $"{ModelDir}/Materials/{AssetName}.mat";
        public string RingMaterialPath => $"{ModelDir}/Materials/{AssetName}_TurretRing.mat";
        public string MeshDir => ModelDir + "/Meshes";
        public string PrefabPath => $"Assets/Prefabs/Units/WW2/{UnitClass}/{FileStem}.prefab";
        public string ArtworkPath => $"Assets/IRONVEIL/UI/Troops/{UnitClass}/{FileStem}.png";
        public string DefinitionPath => $"Assets/Data/Units/WW2/{UnitClass}/{AssetName.Replace('_', ' ')}.asset";
        public string Texture(string kind) => $"{TextureDir}/{TexturePrefix}_{kind}";
    }

    /// <summary>
    /// Base types allowed to manufacture the Panzerkampfwagen 35(t) (user decision 2026-12-03: every base type EXCEPT the
    /// Heli types: Heli, Heli Naval, Heli Rail, Air Heli). Written only when the unit has no entry yet, so edits made in
    /// the table are kept. Other units get no entry here (unproducible until their rules are decided).
    /// </summary>
    public static readonly TroopBaseType[] PanzerEligibleBaseTypes =
    {
        TroopBaseType.Tank, TroopBaseType.Air, TroopBaseType.Naval, TroopBaseType.Rail, TroopBaseType.AirNaval, TroopBaseType.AirRail,
    };

    /// <summary>
    /// Base types for the BT-7, T-70 and Tetrarch (2026-12-03): no decision was ever supplied for them, so they follow
    /// the established LIGHT TANK rule decided for the Panzerkampfwagen 35(t) (every base type except the Heli types).
    /// Reported to the user for confirmation; change the entries in Resources/IronveilUnitEligibility to differ.
    /// </summary>
    public static readonly TroopBaseType[] LightTankEligibleBaseTypes = PanzerEligibleBaseTypes;

    /// <summary>Base types allowed to manufacture the Breda 501 (user decision 2026-12-03): Tank Base ONLY.</summary>
    public static readonly TroopBaseType[] BredaEligibleBaseTypes = { TroopBaseType.Tank };

    /// <summary>
    /// The confirmed light-tank table (December 2 specification, restated by the user 2026-12-03): costs (MP and Fuel
    /// are extra production costs, the 35(t) rule), time, firepower vs troops, armour, ranges, speed and group size 5
    /// (mixed groups). Reload and firepower vs base were never supplied for the BT-7, T-70 and Tetrarch: they stay
    /// UNRESOLVED (value 0), so the unit is produced, moves and tracks targets but holds fire until its reload is given.
    /// </summary>
    private static void LightTank(UnitDefinition d, long iron, long aluminium, float seconds, float firepower, float armour,
                                  float rangeSC, float sightSC, long mp, long fuel, float speedSC)
    {
        d.unresolvedSpecs = UnitSpecField.FirepowerVsBase | UnitSpecField.Reload;
        d.costs = new List<UnitCost>
        {
            new UnitCost(ResourceType.Iron, iron),
            new UnitCost(ResourceType.Aluminium, aluminium),
            new UnitCost(ResourceType.Military, mp),
            new UnitCost(ResourceType.Fuel, fuel),
        };
        d.productionSeconds = seconds;
        d.firepower = firepower;
        d.firepowerVsBase = 0f;
        d.armour = armour;
        d.weaponRangeSC = rangeSC;
        d.sightRangeSC = sightSC;
        d.speedSC = speedSC;
        d.reloadSeconds = 0f;
        d.groupSize = 5;
        d.dedicatedGroups = false;
    }

    /// <summary>Base types for the Row 4 Medium anti-air troops: no decision was supplied (2026-12-04); they follow the
    /// established light-tank rule (every base type except the Heli types). Reported to the user for confirmation.</summary>
    public static readonly TroopBaseType[] MediumAntiAirEligibleBaseTypes = PanzerEligibleBaseTypes;

    /// <summary>
    /// The Row 4 Medium anti-air specification (user, 2026-12-04; authoritative, exact): Iron, Aluminium, time, MP,
    /// firepower vs helicopters / aircraft, armour, weapon range 8, sight 9, Fuel (an extra production cost per piece,
    /// the 35(t) rule), pieces per group (DEDICATED groups of that size), speed, and the weapon engagement range
    /// multipliers (Wirbelwind x2 vs helicopters, Type 98 x2 vs aircraft) and the reload interval (2026-12-04: firepower is
    /// damage per FIRING EVENT; Wirbelwind 0.75 s, Ostwind 0.5 s, Type 98 0.75 s). They engage ONLY
    /// helicopters and aircraft: firepower vs troops / vs base were not supplied (unresolved, 0), so their anti-air damage
    /// never applies to ground troops or bases.
    /// </summary>
    private static void MediumAntiAir(UnitDefinition d, long iron, long aluminium, float seconds, long mp, float vsHelicopters,
                                      float vsAircraft, float armour, long fuel, int piecesPerGroup, float speedSC,
                                      float rangeMultiplierVsHelicopters, float rangeMultiplierVsAircraft, float reloadSeconds,
                                      string effectiveAgainst)
    {
        d.unresolvedSpecs = UnitSpecField.FirepowerVsTroops | UnitSpecField.FirepowerVsBase;
        d.costs = new List<UnitCost>
        {
            new UnitCost(ResourceType.Iron, iron),
            new UnitCost(ResourceType.Aluminium, aluminium),
            new UnitCost(ResourceType.Military, mp),
            new UnitCost(ResourceType.Fuel, fuel),
        };
        d.productionSeconds = seconds;
        d.firepower = 0f;
        d.firepowerVsBase = 0f;
        d.domain = UnitDomain.Ground;
        d.engages = UnitDomainMask.Air;
        d.firepowerVsHelicopters = vsHelicopters;
        d.firepowerVsAircraft = vsAircraft;
        d.weaponRangeMultiplierVsHelicopters = rangeMultiplierVsHelicopters;
        d.weaponRangeMultiplierVsAircraft = rangeMultiplierVsAircraft;
        d.effectiveAgainst = effectiveAgainst;
        d.armour = armour;
        d.weaponRangeSC = 8f;
        d.sightRangeSC = 9f;
        d.speedSC = speedSC;
        d.reloadSeconds = reloadSeconds;
        d.groupSize = piecesPerGroup;
        d.dedicatedGroups = true;
    }

    /// <summary>Base types for the Row 5 heavy tanks: no decision was supplied (2026-12-07); they follow the established
    /// light-tank rule (every base type except the Heli types), like Row 4. Reported to the user for confirmation.</summary>
    public static readonly TroopBaseType[] HeavyTankEligibleBaseTypes = PanzerEligibleBaseTypes;

    /// <summary>
    /// The Row 5 heavy tank specification (user, 2026-12-07; exact): Iron, Aluminium, production time, MP (an extra
    /// production cost, the 35(t) rule), firepower per shot against Ground as a minimum / maximum (each shot rolls
    /// between them), armour, weapon range, sight range, speed, Fuel per piece (an extra production cost), reload
    /// (seconds after each shot) and pieces per group (DEDICATED groups of that size, the Row 4 rule). Firepower vs base
    /// was not supplied (unresolved, 0; no base-damage system exists either). They engage Ground only.
    /// </summary>
    private static void HeavyTank(UnitDefinition d, long iron, long aluminium, float seconds, long mp, float firepowerMin,
                                  float firepowerMax, float armour, float rangeSC, float sightSC, float speedSC, long fuel,
                                  float reloadSeconds, int piecesPerGroup, string effectiveAgainst, WeaponMount mount)
    {
        d.unresolvedSpecs = UnitSpecField.FirepowerVsBase;
        d.costs = new List<UnitCost>
        {
            new UnitCost(ResourceType.Iron, iron),
            new UnitCost(ResourceType.Aluminium, aluminium),
            new UnitCost(ResourceType.Military, mp),
            new UnitCost(ResourceType.Fuel, fuel),
        };
        d.productionSeconds = seconds;
        d.firepower = firepowerMin;
        d.firepowerMax = firepowerMax;
        d.firepowerVsBase = 0f;
        d.domain = UnitDomain.Ground;
        d.engages = UnitDomainMask.Ground;
        d.effectiveAgainst = effectiveAgainst;
        d.armour = armour;
        d.weaponRangeSC = rangeSC;
        d.sightRangeSC = sightSC;
        d.speedSC = speedSC;
        d.reloadSeconds = reloadSeconds;
        d.groupSize = piecesPerGroup;
        d.dedicatedGroups = true;
        d.weaponMount = mount;
    }

    /// <summary>
    /// Base types for the Row 6 artillery: no decision was supplied (2026-12-07); they follow the established troop rule
    /// used by every row since the 35(t) (every base type except the Heli types). Reported to the user for confirmation.
    /// </summary>
    public static readonly TroopBaseType[] ArtilleryEligibleBaseTypes = PanzerEligibleBaseTypes;

    /// <summary>
    /// The Row 6 artillery specification (user, 2026-12-07; exact): Iron, Aluminium, production time, MP (an extra
    /// production cost), ground firepower (one shot per reload), base firepower (recorded: base combat is Phase 2),
    /// armour, weapon range, sight range, speed, Fuel per piece (an extra production cost), reload, ammunition capacity
    /// per vehicle (authoritative 2026-12-07: Karl-Gerät 4 shells, Katyusha 20 salvos, GPF 40 shells, M7 Priest and Wespe
    /// UNLIMITED = 0; recorded only: consumption / replenishment are deferred) and pieces per group (DEDICATED groups).
    /// Every one is a fixed
    /// gun: the whole vehicle aims (the T28 casemate mode). Nothing is unresolved.
    /// </summary>
    private static void Artillery(UnitDefinition d, long iron, long aluminium, float seconds, long mp, float groundFirepower,
                                  float baseFirepower, float armour, float rangeSC, float sightSC, float speedSC, long fuel,
                                  float reloadSeconds, int ammunition, string ammunitionUnit, int piecesPerGroup, string effectiveAgainst)
    {
        d.unresolvedSpecs = UnitSpecField.None;
        d.costs = new List<UnitCost>
        {
            new UnitCost(ResourceType.Iron, iron),
            new UnitCost(ResourceType.Aluminium, aluminium),
            new UnitCost(ResourceType.Military, mp),
            new UnitCost(ResourceType.Fuel, fuel),
        };
        d.productionSeconds = seconds;
        d.firepower = groundFirepower;
        d.firepowerMax = 0f;
        d.firepowerVsBase = baseFirepower;
        d.domain = UnitDomain.Ground;
        d.engages = UnitDomainMask.Ground;
        d.effectiveAgainst = effectiveAgainst;
        d.armour = armour;
        d.weaponRangeSC = rangeSC;
        d.sightRangeSC = sightSC;
        d.speedSC = speedSC;
        d.reloadSeconds = reloadSeconds;
        d.ammunitionCapacity = ammunition;
        d.ammunitionUnit = ammunitionUnit;
        d.groupSize = piecesPerGroup;
        d.dedicatedGroups = true;
        d.weaponMount = WeaponMount.FixedCasemate;
    }

    /// <summary>Base types for the Row 7 tank destroyers: no decision was supplied (2026-12-08); they follow the established
    /// troop rule used by every row since the 35(t) (every base type except the Heli types). Reported for confirmation.</summary>
    public static readonly TroopBaseType[] TankDestroyerEligibleBaseTypes = PanzerEligibleBaseTypes;

    /// <summary>
    /// Turret traverse of the Row 7 tank destroyers (user, 2026-12-08: "the established turning speed of 90 degrees per
    /// second"; the same rate as the hull turn). Earlier rows keep the definition default.
    /// </summary>
    public const float TankDestroyerTurretDegreesPerSecond = 90f;

    /// <summary>
    /// The Row 7 tank destroyer specification (user, 2026-12-08; exact, final): Iron, Aluminium, production time, MP (an
    /// extra production cost, the 35(t) rule), firepower vs Ground EFFECTIVE / OTHER (one fixed shot per reload: the
    /// effective value against the target classes listed, the other value against every other ground target), armour,
    /// weapon range, sight range, speed, Fuel per piece (an extra production cost), reload and pieces per group
    /// (DEDICATED groups). Firepower vs base was not supplied (unresolved, 0). Every piece has a rotating turret.
    /// </summary>
    private static void TankDestroyer(UnitDefinition d, long iron, long aluminium, float seconds, long mp, float effective,
                                      float other, float armour, float rangeSC, float sightSC, float speedSC, long fuel,
                                      float reloadSeconds, int piecesPerGroup, GroundTargetClass effectiveAgainst, string effectiveText)
    {
        d.unresolvedSpecs = UnitSpecField.FirepowerVsBase;
        d.costs = new List<UnitCost>
        {
            new UnitCost(ResourceType.Iron, iron),
            new UnitCost(ResourceType.Aluminium, aluminium),
            new UnitCost(ResourceType.Military, mp),
            new UnitCost(ResourceType.Fuel, fuel),
        };
        d.productionSeconds = seconds;
        d.firepower = effective;
        d.firepowerMax = 0f;
        d.effectiveAgainstClasses = effectiveAgainst;
        d.firepowerVsOther = other;
        d.firepowerVsBase = 0f;
        d.domain = UnitDomain.Ground;
        d.engages = UnitDomainMask.Ground;
        d.effectiveAgainst = effectiveText;
        d.armour = armour;
        d.weaponRangeSC = rangeSC;
        d.sightRangeSC = sightSC;
        d.speedSC = speedSC;
        d.reloadSeconds = reloadSeconds;
        d.groupSize = piecesPerGroup;
        d.dedicatedGroups = true;
        d.weaponMount = WeaponMount.RotatingTurret;
        d.turretTurnDegreesPerSecond = TankDestroyerTurretDegreesPerSecond;
    }

    /// <summary>Base types for Row 8 "Special": no decision was supplied (2026-12-08); they follow the established troop
    /// rule used by every row since the 35(t) (every base type except the Heli types). Reported for confirmation.</summary>
    public static readonly TroopBaseType[] SpecialEligibleBaseTypes = PanzerEligibleBaseTypes;

    /// <summary>
    /// A Row 8 support vehicle (user specification 2026-12-08; exact): Iron, Aluminium, production time, MP and Fuel per
    /// piece (extra production costs, the 35(t) rule), armour, sight range, speed, ammunition capacity (what a carrier
    /// holds: 40 supply loads / 4 Karl shells; 0 for the Conquest Truck) and pieces per group (DEDICATED groups).
    /// Firepower 0 and weapon range 0 as specified: the vehicle has NO weapon (engages nothing, no reload), and its
    /// dedicated function (<paramref name="role"/>) runs in SupportVehicleSystem. The card shows <paramref name="function"/>.
    /// </summary>
    private static void SupportVehicle(UnitDefinition d, UnitSupportRole role, long iron, long aluminium, float seconds, long mp,
                                       float armour, float sightSC, float speedSC, long fuel, int ammunition, string ammunitionUnit,
                                       int piecesPerGroup, string function)
    {
        d.unresolvedSpecs = UnitSpecField.None;
        d.costs = new List<UnitCost>
        {
            new UnitCost(ResourceType.Iron, iron),
            new UnitCost(ResourceType.Aluminium, aluminium),
            new UnitCost(ResourceType.Military, mp),
            new UnitCost(ResourceType.Fuel, fuel),
        };
        d.productionSeconds = seconds;
        d.firepower = 0f;
        d.firepowerMax = 0f;
        d.firepowerVsBase = 0f;
        d.domain = UnitDomain.Ground;
        d.engages = UnitDomainMask.None;
        d.effectiveAgainst = function;
        d.armour = armour;
        d.weaponRangeSC = 0f;
        d.sightRangeSC = sightSC;
        d.speedSC = speedSC;
        d.reloadSeconds = 0f;
        d.ammunitionCapacity = ammunition;
        d.ammunitionUnit = ammunitionUnit;
        d.supportRole = role;
        d.groupSize = piecesPerGroup;
        d.dedicatedGroups = true;
        d.weaponMount = WeaponMount.RotatingTurret;
    }

    /// <summary>Card text of the Row 8 multipurpose tanks: equal damage against every valid target.</summary>
    public const string MultipurposeEffectiveText = "All targets (equal damage)";

    /// <summary>
    /// A Row 8 multipurpose tank (user specification 2026-12-08; exact): Iron, Aluminium, production time, MP and Fuel per
    /// piece (extra production costs), ONE firepower for every valid target (firepower vs ground = firepower vs base =
    /// <paramref name="firepower"/>: no effective / other split, no per-shot range, no target-class multiplier), armour,
    /// weapon range, sight range, speed, reload and pieces per group (DEDICATED groups). Rotating turret; the turret
    /// traverse keeps the definition default (no Row 8 rate was supplied).
    /// </summary>
    private static void MultipurposeTank(UnitDefinition d, long iron, long aluminium, float seconds, long mp, float firepower,
                                         float armour, float rangeSC, float sightSC, float speedSC, long fuel, float reloadSeconds,
                                         int piecesPerGroup)
    {
        d.unresolvedSpecs = UnitSpecField.None;
        d.costs = new List<UnitCost>
        {
            new UnitCost(ResourceType.Iron, iron),
            new UnitCost(ResourceType.Aluminium, aluminium),
            new UnitCost(ResourceType.Military, mp),
            new UnitCost(ResourceType.Fuel, fuel),
        };
        d.productionSeconds = seconds;
        d.firepower = firepower;
        d.firepowerMax = 0f;
        d.effectiveAgainstClasses = GroundTargetClass.None;
        d.firepowerVsOther = 0f;
        d.firepowerVsBase = firepower;
        d.domain = UnitDomain.Ground;
        d.engages = UnitDomainMask.Ground;
        d.effectiveAgainst = MultipurposeEffectiveText;
        d.armour = armour;
        d.weaponRangeSC = rangeSC;
        d.sightRangeSC = sightSC;
        d.speedSC = speedSC;
        d.reloadSeconds = reloadSeconds;
        d.supportRole = UnitSupportRole.None;
        d.groupSize = piecesPerGroup;
        d.dedicatedGroups = true;
        d.weaponMount = WeaponMount.RotatingTurret;
    }

    /// <summary>Base types for the Row 4 Anti-Rail / Anti-Boat vehicles: no decision was supplied (2026-12-09); they follow the
    /// established troop rule used by every row since the 35(t) (every base type except the Heli types). Reported for confirmation.</summary>
    public static readonly TroopBaseType[] RailNavalEligibleBaseTypes = PanzerEligibleBaseTypes;

    /// <summary>Unit ids of the Row 4 Anti-Rail / Anti-Boat vehicles (the only units BuildRailNavalBatch builds).</summary>
    public static readonly string[] RailNavalUnitIds = { "sdkfz234pak", "panzerwerfer42", "lvta4", "m40gmc" };

    /// <summary>Card text of the Anti-Rail vehicles.</summary>
    public const string AntiRailEffectiveText = "Railway vehicles (trains) ONLY";

    /// <summary>Card text of the Anti-Boat vehicles.</summary>
    public const string AntiBoatEffectiveText = "Naval ships and boats ONLY";

    /// <summary>
    /// A Row 4 Anti-Rail / Anti-Boat vehicle (user specification 2026-12-09; authoritative, exact): Iron, Aluminium,
    /// production time, MP and Fuel per piece (extra production costs, the 35(t) rule), firepower vs its ONE target domain
    /// (trains or naval vessels; one fixed shot per reload), armour, weapon range, sight range, speed, reload and pieces per
    /// group (DEDICATED groups). STRICT specialisation: the weapon engages only <paramref name="target"/>; every other
    /// firepower is 0 by specification (no ground troops, aircraft, buildings or bases; no fallback damage), so nothing
    /// is left unresolved. Turret traverse keeps the definition default (no rate was supplied).
    /// </summary>
    private static void RailNavalSpecialist(UnitDefinition d, UnitDomain target, long iron, long aluminium, float seconds, long mp,
                                            float firepower, float armour, float rangeSC, float sightSC, float speedSC, long fuel,
                                            float reloadSeconds, int piecesPerGroup, WeaponMount mount)
    {
        if (target != UnitDomain.Rail && target != UnitDomain.Naval) throw new ArgumentException("Rail or Naval only", nameof(target));
        d.unresolvedSpecs = UnitSpecField.None;
        d.costs = new List<UnitCost>
        {
            new UnitCost(ResourceType.Iron, iron),
            new UnitCost(ResourceType.Aluminium, aluminium),
            new UnitCost(ResourceType.Military, mp),
            new UnitCost(ResourceType.Fuel, fuel),
        };
        d.productionSeconds = seconds;
        d.firepower = 0f;
        d.firepowerMax = 0f;
        d.firepowerVsBase = 0f;
        d.effectiveAgainstClasses = GroundTargetClass.None;
        d.firepowerVsOther = 0f;
        d.domain = UnitDomain.Ground;
        d.engages = UnitDefinition.MaskOf(target);
        d.firepowerVsRail = target == UnitDomain.Rail ? firepower : 0f;
        d.firepowerVsNaval = target == UnitDomain.Naval ? firepower : 0f;
        d.effectiveAgainst = target == UnitDomain.Rail ? AntiRailEffectiveText : AntiBoatEffectiveText;
        d.armour = armour;
        d.weaponRangeSC = rangeSC;
        d.sightRangeSC = sightSC;
        d.speedSC = speedSC;
        d.reloadSeconds = reloadSeconds;
        d.supportRole = UnitSupportRole.None;
        d.groupSize = piecesPerGroup;
        d.dedicatedGroups = true;
        d.weaponMount = mount;
    }

    /// <summary>Measured part boundaries of one Row 7 model (model-length units), kept apart so the probe and the Spec share them.</summary>
    public struct Boundaries
    {
        public float TurretBottomH, TurretRearF, TurretFrontF, TurretBustleRearF, TurretBustleMinH, TurretHalfWidth;
        public float GunRearF, GunHalfWidth, GunMinH, RunningGearMinX, RunningGearMaxH;
    }

    public static readonly Boundaries M18 = new Boundaries
    {
        TurretBottomH = 0.255f, TurretRearF = -0.29f, TurretFrontF = 0.07f, TurretBustleRearF = -0.38f, TurretBustleMinH = 0.29f, TurretHalfWidth = 0.17f,
        GunRearF = 0.06f, GunHalfWidth = 0.04f, GunMinH = 0.275f, RunningGearMinX = 0.15f, RunningGearMaxH = 0.17f,
    };

    public static readonly Boundaries M10 = new Boundaries
    {
        TurretBottomH = 0.28f, TurretRearF = -0.38f, TurretFrontF = 0.075f, TurretBustleRearF = -0.38f, TurretBustleMinH = 0.28f, TurretHalfWidth = 0.18f,
        GunRearF = 0.05f, GunHalfWidth = 0.045f, GunMinH = 0.31f, RunningGearMinX = 0.13f, RunningGearMaxH = 0.15f,
    };

    public static readonly Boundaries JP4 = new Boundaries
    {
        TurretBottomH = 0.165f, TurretRearF = -0.355f, TurretFrontF = 0.10f, TurretBustleRearF = -0.355f, TurretBustleMinH = 0.165f, TurretHalfWidth = 0.205f,
        GunRearF = 0.09f, GunHalfWidth = 0.06f, GunMinH = 0.178f, RunningGearMinX = 0.10f, RunningGearMaxH = 0.12f,
    };

    public static readonly Boundaries JT = new Boundaries
    {
        TurretBottomH = 0.20f, TurretRearF = -0.38f, TurretFrontF = 0.118f, TurretBustleRearF = -0.38f, TurretBustleMinH = 0.20f, TurretHalfWidth = 0.175f,
        GunRearF = 0.115f, GunHalfWidth = 0.04f, GunMinH = 0.22f, RunningGearMinX = 0.10f, RunningGearMaxH = 0.15f,
    };

    /// <summary>Row 3 "Light", Boxes 1-5 (user order 2026-12-03; no Panhard AML-60); Row 4 "Medium", Boxes 1-3 (2026-12-04); Row 5 "Heavy", Boxes 1-5 (2026-12-07); Row 6 "Artillery", Boxes 1-5 (2026-12-07); Row 7 "Tank Destroyer", Boxes 1-4 (2026-12-08).</summary>
    public static readonly Spec[] Units =
    {
        new Spec
        {
            Folder = "Panzerkampfwagen 35t", FbxUuid = "294f31be-5edf-4641-b2e4-79372f76706a", TexturePrefix = "Panzerkampfwagen_35t",
            AssetName = "Panzerkampfwagen_35t", DisplayName = "Panzerkampfwagen 35(t)", UnitClass = "Light Tanks", UnitId = "pzkpfw35t",
            Description = "Czechoslovak-built light tank in German service.", MenuBox = 1, WorldLength = 0.6f,
            TurretBottomH = 0.358f, TurretRearF = -0.175f, TurretBustleRearF = -0.20f, TurretBustleMinH = 0.37f, TurretHalfWidth = 0.152f,
            GunRearF = 0.19f, GunHalfWidth = 0.09f, GunMinH = 0.358f, RunningGearMinX = 0.135f, RunningGearMaxH = 0.235f,
            EligibleBaseTypes = PanzerEligibleBaseTypes,
            ApplySpecification = d =>
            {
                // Confirmed table (December 2 specification, restated 2026-12-03) + reload 3 s. Group size 5 (mixed groups).
                // Firepower vs base was never supplied: unresolved (no base-damage system exists yet either).
                d.unresolvedSpecs = UnitSpecField.FirepowerVsBase;
                d.costs = new List<UnitCost>
                {
                    new UnitCost(ResourceType.Iron, 300000),
                    new UnitCost(ResourceType.Aluminium, 15000),
                    new UnitCost(ResourceType.Military, 12),
                    new UnitCost(ResourceType.Fuel, 20),
                };
                d.productionSeconds = 55f;
                d.firepower = 450f;
                d.firepowerVsBase = 0f;
                d.armour = 100f;
                d.weaponRangeSC = 8f;
                d.sightRangeSC = 9f;
                d.speedSC = 1f;
                d.reloadSeconds = 3f;
                d.groupSize = 5;
                d.dedicatedGroups = false;
            },
        },
        new Spec
        {
            Folder = "BT-7", FbxUuid = "d742be5e-41d9-452f-917d-ce7b827de65d", TexturePrefix = "BT7",
            AssetName = "BT-7", DisplayName = "BT-7", UnitClass = "Light Tanks", UnitId = "bt7",
            Description = "Soviet fast light tank.", MenuBox = 2, WorldLength = 0.6f,
            TurretBottomH = 0.29f, TurretRearF = -0.22f, TurretFrontF = 0.30f, TurretBustleRearF = -0.22f, TurretBustleMinH = 0.29f, TurretHalfWidth = 0.19f,
            GunRearF = 0.20f, GunHalfWidth = 0.035f, GunMinH = 0.30f, RunningGearMinX = 0.15f, RunningGearMaxH = 0.20f,
            EligibleBaseTypes = LightTankEligibleBaseTypes,
            ApplySpecification = d => LightTank(d, 325000, 18000, 55f, 500f, 90f, 8f, 10f, 13, 25, 1.5f),
        },
        new Spec
        {
            Folder = "T-70", FbxUuid = "e5baad09-b05f-460a-9929-32819d29bf0a", TexturePrefix = "T70",
            AssetName = "T-70", DisplayName = "T-70", UnitClass = "Light Tanks", UnitId = "t70",
            Description = "Soviet light tank.", MenuBox = 3, WorldLength = 0.53f,
            TurretBottomH = 0.355f, TurretRearF = -0.135f, TurretFrontF = 0.33f, TurretBustleRearF = -0.135f, TurretBustleMinH = 0.355f, TurretHalfWidth = 0.17f,
            GunRearF = 0.27f, GunHalfWidth = 0.04f, GunMinH = 0.34f, RunningGearMinX = 0.19f, RunningGearMaxH = 0.24f,
            EligibleBaseTypes = LightTankEligibleBaseTypes,
            ApplySpecification = d => LightTank(d, 350000, 18000, 60f, 550f, 115f, 8f, 9f, 14, 22, 1.1f),
        },
        new Spec
        {
            Folder = "Tetrarch", FbxUuid = "35218a9b-fbeb-4c2e-95bf-91fa2a039e79", TexturePrefix = "Tetrarch",
            AssetName = "Tetrarch", DisplayName = "Tetrarch", UnitClass = "Light Tanks", UnitId = "tetrarch",
            Description = "British airborne light tank.", MenuBox = 4, WorldLength = 0.5f,
            TurretBottomH = 0.365f, TurretRearF = -0.245f, TurretFrontF = 0.20f, TurretBustleRearF = -0.245f, TurretBustleMinH = 0.365f, TurretHalfWidth = 0.17f,
            GunRearF = 0.16f, GunHalfWidth = 0.04f, GunMinH = 0.36f, RunningGearMinX = 0.19f, RunningGearMaxH = 0.24f,
            EligibleBaseTypes = LightTankEligibleBaseTypes,
            ApplySpecification = d => LightTank(d, 250000, 12000, 45f, 400f, 75f, 7f, 11f, 10, 15, 1.6f),
        },
        new Spec
        {
            Folder = "Breda 501", FbxUuid = "d317b33e-580a-41be-b752-c32631b80f84", TexturePrefix = "Breda_501",
            AssetName = "Breda_501", DisplayName = "Breda 501", UnitClass = "Light Troops", UnitId = "breda501",
            Description = "WW2 anti-base fodder: a six-wheeled gun carrier fielded in large groups.", MenuBox = 5, WorldLength = 0.6f,
            Wheels = 6, // measured: 4 single round wheel shells + the left middle and rear wheels fused into one shell
            // The "turret" is the shielded pedestal gun mount; the gun is its breech + barrel.
            TurretBottomH = 0.27f, TurretRearF = -0.03f, TurretFrontF = 0.12f, TurretBustleRearF = -0.03f, TurretBustleMinH = 0.27f, TurretHalfWidth = 0.15f,
            GunRearF = -0.03f, GunHalfWidth = 0.035f, GunMinH = 0.305f, RunningGearMinX = 0.13f, RunningGearMaxH = 0.17f,
            EligibleBaseTypes = BredaEligibleBaseTypes,
            ApplySpecification = d =>
            {
                // Confirmed table (2026-12-03), every field supplied. MP and Fuel are extra production costs (the 35(t)
                // rule). Firepower vs base is recorded: no base-damage system exists yet, so nothing applies it.
                d.unresolvedSpecs = UnitSpecField.None;
                d.costs = new List<UnitCost>
                {
                    new UnitCost(ResourceType.Iron, 95000),
                    new UnitCost(ResourceType.Aluminium, 35000),
                    new UnitCost(ResourceType.Military, 15),
                    new UnitCost(ResourceType.Fuel, 15),
                };
                d.productionSeconds = 35f;
                d.firepower = 5f;
                d.firepowerVsBase = 1250f;
                d.armour = 30f;
                d.weaponRangeSC = 10f;
                d.sightRangeSC = 7f;
                d.speedSC = 1.5f;
                d.reloadSeconds = 5f;
                d.groupSize = 27;
                d.dedicatedGroups = true; // never in the mixed groups
            },
        },
        // ---- Row 4 "Medium": anti-air. One fused Tripo mesh each (no hierarchy); the open round turret is split at
        // its measured ring (centre / radius / bottom from the vertex distribution), the barrels are the thin geometry
        // ahead of the turret wall above the breech height. Barrels are modelled elevated; the gun has no elevation joint.
        new Spec
        {
            Folder = "Wirbelwind", FbxUuid = "4231ee85-4953-45d3-b9c9-8ceb4481932d", TexturePrefix = "Wirbelwind",
            AssetName = "Wirbelwind", DisplayName = "Wirbelwind", UnitClass = "Medium Anti-Air", UnitId = "wirbelwind",
            Description = "German quadruple 20 mm anti-air tank: the helicopter specialist.", MenuBox = 1,
            WorldLength = 0.58f, // width 0.297 world: no wider than the 35(t) (0.302), so the formation pitch and preserved slots stay
            MenuCategory = BaseMenuCategory.Medium, FrontAlongAxis = 1, // barrels measured at +Z (height slices)
            TurretRadius = 0.23f, TurretCentreF = -0.029f, TurretBottomH = 0.305f, TurretHalfWidth = 0.23f,
            GunRearF = 0.185f, GunHalfWidth = 0.07f, GunMinH = 0.42f, RunningGearMinX = 0.18f, RunningGearMaxH = 0.24f,
            EligibleBaseTypes = MediumAntiAirEligibleBaseTypes,
            ApplySpecification = d => MediumAntiAir(d, 275000, 20000, 55f, 12, 350f, 180f, 85f, 20, 12, 1.5f, 2f, 1f, 0.75f, "Helicopters, especially"),
        },
        new Spec
        {
            Folder = "Ostwind", FbxUuid = "6eba9202-faca-478b-813c-125dd21773b1", TexturePrefix = "Ostwind",
            AssetName = "Ostwind", DisplayName = "Ostwind", UnitClass = "Medium Anti-Air", UnitId = "ostwind",
            Description = "German 37 mm anti-air tank: budget multipurpose anti-air.", MenuBox = 2, WorldLength = 0.6f,
            MenuCategory = BaseMenuCategory.Medium, FrontAlongAxis = 1, // barrels measured at +Z (height slices)
            TurretRadius = 0.215f, TurretCentreF = -0.056f, TurretBottomH = 0.30f, TurretHalfWidth = 0.215f,
            GunRearF = 0.14f, GunHalfWidth = 0.045f, GunMinH = 0.42f, RunningGearMinX = 0.18f, RunningGearMaxH = 0.24f,
            EligibleBaseTypes = MediumAntiAirEligibleBaseTypes,
            ApplySpecification = d => MediumAntiAir(d, 200000, 15000, 40f, 10, 180f, 180f, 75f, 18, 15, 2f, 1f, 1f, 0.5f, "Helicopters and Aircraft"),
        },
        new Spec
        {
            Folder = "Type 98 AA Tank", FbxUuid = "f78b201a-8e72-4063-8fdc-85abede2bd72", TexturePrefix = "Type_98_AA_Tank",
            AssetName = "Type_98_AA_Tank", DisplayName = "Type 98 AA Tank", UnitClass = "Medium Anti-Air", UnitId = "type98aa",
            Description = "Japanese twin 20 mm anti-air tank: the aircraft specialist.", MenuBox = 3,
            WorldLength = 0.56f, // width 0.299 world: no wider than the 35(t) (0.302), so the formation pitch and preserved slots stay
            MenuCategory = BaseMenuCategory.Medium, FrontAlongAxis = 1, // barrels measured at +Z (height slices)
            TurretRadius = 0.208f, TurretCentreF = -0.031f, TurretBottomH = 0.365f, TurretHalfWidth = 0.208f,
            GunRearF = 0.16f, GunHalfWidth = 0.10f, GunMinH = 0.42f, RunningGearMinX = 0.18f, RunningGearMaxH = 0.24f,
            EligibleBaseTypes = MediumAntiAirEligibleBaseTypes,
            ApplySpecification = d => MediumAntiAir(d, 250000, 18000, 50f, 11, 140f, 380f, 65f, 18, 12, 1.5f, 1f, 2f, 0.75f, "Aircraft, especially"),
        },
        // ---- Row 5 "Heavy" (2026-12-07). One fused Tripo mesh each; part boundaries measured from filled side / top
        // projections of the triangles (model-length units). World length 0.6 = the 35(t)'s, and every model is narrower
        // than the 35(t) at that length, so the formation pitch and the preserved slots do not move.
        new Spec
        {
            Folder = "King Tiger", FbxUuid = "35edc6ef-3437-4504-ac77-f935ed3b7245", TexturePrefix = "King_Tiger",
            AssetName = "King_Tiger", DisplayName = "King Tiger", UnitClass = "Heavy Tanks", UnitId = "kingtiger",
            Description = "German heavy tank (Tiger II): long 88 mm gun and thick sloped armour.", MenuBox = 1, WorldLength = 0.6f,
            MenuCategory = BaseMenuCategory.Heavy, FrontAlongAxis = 1, // barrel measured at +Z
            TurretBottomH = 0.245f, TurretRearF = -0.335f, TurretFrontF = 0.06f, TurretBustleRearF = -0.335f, TurretBustleMinH = 0.245f, TurretHalfWidth = 0.15f,
            GunRearF = 0.06f, GunHalfWidth = 0.04f, GunMinH = 0.25f, RunningGearMinX = 0.15f, RunningGearMaxH = 0.165f,
            EligibleBaseTypes = HeavyTankEligibleBaseTypes,
            ApplySpecification = d => HeavyTank(d, 9500000, 5500000, 1400f, 175, 1800f, 2500f, 4166f, 10f, 17f, 1.0f, 100, 4f, 5,
                "Heavy Tanks, Medium Tanks, Ground Troops", WeaponMount.RotatingTurret),
        },
        new Spec
        {
            Folder = "Tiger I", FbxUuid = "446410fd-fe57-41d7-b62d-736e82ce01a0", TexturePrefix = "Tiger_1",
            AssetName = "Tiger_I", DisplayName = "Tiger I", UnitClass = "Heavy Tanks", UnitId = "tiger1",
            Description = "German heavy tank with the 88 mm KwK 36.", MenuBox = 2, WorldLength = 0.6f,
            MenuCategory = BaseMenuCategory.Heavy, FrontAlongAxis = 1,
            TurretBottomH = 0.262f, TurretRearF = -0.335f, TurretFrontF = 0.08f, TurretBustleRearF = -0.335f, TurretBustleMinH = 0.262f, TurretHalfWidth = 0.18f,
            GunRearF = 0.08f, GunHalfWidth = 0.04f, GunMinH = 0.265f, RunningGearMinX = 0.17f, RunningGearMaxH = 0.18f,
            EligibleBaseTypes = HeavyTankEligibleBaseTypes,
            ApplySpecification = d => HeavyTank(d, 5500000, 2500000, 960f, 130, 1200f, 1800f, 2500f, 10f, 14f, 1.1f, 85, 3f, 6,
                "Medium Tanks, Heavy Tanks, Ground Troops", WeaponMount.RotatingTurret),
        },
        new Spec
        {
            Folder = "Churchill IV", FbxUuid = "e562f115-7c19-4f1a-82ca-e32a3e0fb324", TexturePrefix = "Churchill_IV",
            AssetName = "Churchill_IV", DisplayName = "Churchill IV", UnitClass = "Heavy Tanks", UnitId = "churchill4",
            Description = "British infantry tank: slow, heavily armoured.", MenuBox = 3, WorldLength = 0.6f,
            MenuCategory = BaseMenuCategory.Heavy, FrontAlongAxis = 1,
            TurretBottomH = 0.258f, TurretRearF = -0.26f, TurretFrontF = 0.135f, TurretBustleRearF = -0.26f, TurretBustleMinH = 0.258f, TurretHalfWidth = 0.145f,
            GunRearF = 0.135f, GunHalfWidth = 0.035f, GunMinH = 0.27f, RunningGearMinX = 0.17f, RunningGearMaxH = 0.18f,
            EligibleBaseTypes = HeavyTankEligibleBaseTypes,
            ApplySpecification = d => HeavyTank(d, 4000000, 2000000, 840f, 110, 800f, 1200f, 2800f, 8f, 12f, 0.9f, 75, 3f, 7,
                "Infantry, Light Tanks, Medium Tanks", WeaponMount.RotatingTurret),
        },
        new Spec
        {
            Folder = "Panzer VIII Maus", FbxUuid = "7395dfe0-53a8-4a22-b60e-738ba7d84a36", TexturePrefix = "Panzer_VIII_Maus",
            AssetName = "Panzer_VIII_Maus", DisplayName = "Panzer VIII Maus", UnitClass = "Super Heavy Tanks", UnitId = "maus",
            Description = "German super-heavy tank: 128 mm gun, the heaviest tank ever built.", MenuBox = 4, WorldLength = 0.6f,
            MenuCategory = BaseMenuCategory.Heavy, FrontAlongAxis = 1,
            TurretBottomH = 0.21f, TurretRearF = -0.41f, TurretFrontF = 0.03f, TurretBustleRearF = -0.41f, TurretBustleMinH = 0.21f, TurretHalfWidth = 0.16f,
            GunRearF = 0.03f, GunHalfWidth = 0.035f, GunMinH = 0.235f, RunningGearMinX = 0.13f, RunningGearMaxH = 0.13f,
            EligibleBaseTypes = HeavyTankEligibleBaseTypes,
            ApplySpecification = d => HeavyTank(d, 11000000, 3000000, 2400f, 250, 3000f, 7500f, 5000f, 9f, 17f, 0.5f, 125, 5f, 3,
                "Heavy Tanks, Fortified Ground Units, Ground Troops", WeaponMount.RotatingTurret),
        },
        new Spec
        {
            Folder = "T28", FbxUuid = "865bdbdb-0f45-4a60-a332-b6c56ea84c20", TexturePrefix = "T28_Super_Heavy_Tank",
            AssetName = "T28", DisplayName = "T28", UnitClass = "Super Heavy Tank Destroyers", UnitId = "t28",
            Description = "American super-heavy tank destroyer: a 105 mm gun fixed in the hull, aimed by turning the whole vehicle.", MenuBox = 5, WorldLength = 0.6f,
            MenuCategory = BaseMenuCategory.Heavy, FrontAlongAxis = 1, FixedGun = true,
            GunRearF = 0.15f, GunHalfWidth = 0.04f, GunMinH = 0.10f, RunningGearMinX = 0.10f, RunningGearMaxH = 0.12f,
            EligibleBaseTypes = HeavyTankEligibleBaseTypes,
            ApplySpecification = d => HeavyTank(d, 9500000, 4500000, 1800f, 750, 2000f, 5000f, 7500f, 10f, 15f, 0.5f, 100, 5f, 3,
                "Heavy Tanks, Fortified Positions, Ground Troops", WeaponMount.FixedCasemate),
        },
        // ---- Row 6 "Artillery" (2026-12-07). Every one a FIXED gun (no turret part; the gun - barrel, mortar or rocket
        // rack - is split from the hull only for recoil and is a child of the hull). Boundaries measured from filled side /
        // top projections. World length capped so no vehicle is wider than the 35(t) (formation pitch / preserved slots).
        new Spec
        {
            Folder = "Karl-Gerat", FbxUuid = "571cbef9-4e37-4c0d-95a0-922eed2d2421", TexturePrefix = "Karl-Gerat",
            AssetName = "Karl-Gerat", DisplayName = "Karl-Gerät", UnitClass = "Artillery", UnitId = "karlgeraet",
            Description = "German 60 cm self-propelled siege mortar.", MenuBox = 1, WorldLength = 0.6f,
            MenuCategory = BaseMenuCategory.Artillery, FrontAlongAxis = 1, FixedGun = true, // mortar measured at +Z
            GunRearF = 0.12f, GunHalfWidth = 0.08f, GunMinH = 0.37f, RunningGearMinX = 0.15f, RunningGearMaxH = 0.14f,
            EligibleBaseTypes = ArtilleryEligibleBaseTypes,
            ApplySpecification = d => Artillery(d, 11000000, 8000000, 3600f, 1200, 2500f, 18000f, 500f, 13f, 8f, 0.3f, 120, 35f,
                4, "shells", 1, "Bases and heavily fortified structures"),
        },
        new Spec
        {
            Folder = "Katyusha", FbxUuid = "9ad67db4-adc7-494a-9ce3-af4c5d48c9d9", TexturePrefix = "Katyusha",
            AssetName = "Katyusha", DisplayName = "Katyusha", UnitClass = "Artillery", UnitId = "katyusha",
            Description = "Soviet truck-mounted rocket launcher.", MenuBox = 2, WorldLength = 0.6f,
            MenuCategory = BaseMenuCategory.Artillery, FrontAlongAxis = 1, FixedGun = true, // cab and rail tips measured at +X (the model's length axis)
            Wheels = 8, RecoilFraction = 0f, // eight round wheel shells measured (dual rear wheels); a rocket rack does not slide back
            GunRearF = -0.52f, GunHalfWidth = 0.2f, GunMinH = 0.395f, RunningGearMinX = 0.11f, RunningGearMaxH = 0.2f,
            EligibleBaseTypes = ArtilleryEligibleBaseTypes,
            ApplySpecification = d => Artillery(d, 1500000, 600000, 360f, 30, 450f, 100f, 40f, 11f, 9f, 1.5f, 35, 15f,
                20, "salvos", 8, "Ground troops, especially clustered formations"),
        },
        new Spec
        {
            Folder = "M7 Priest", FbxUuid = "12e5d76d-8272-4f09-ac9a-06c908048ced", TexturePrefix = "M7_Priest",
            AssetName = "M7_Priest", DisplayName = "M7 Priest", UnitClass = "Artillery", UnitId = "m7priest",
            Description = "American 105 mm self-propelled howitzer.", MenuBox = 3,
            WorldLength = 0.53f, // width 0.299 world: no wider than the 35(t) (0.302)
            MenuCategory = BaseMenuCategory.Artillery, FrontAlongAxis = 1, FixedGun = true,
            GunRearF = 0.21f, GunHalfWidth = 0.07f, GunMinH = 0.36f, RunningGearMinX = 0.18f, RunningGearMaxH = 0.15f,
            EligibleBaseTypes = ArtilleryEligibleBaseTypes,
            ApplySpecification = d => Artillery(d, 2000000, 750000, 480f, 65, 300f, 100f, 150f, 11f, 12f, 1.1f, 55, 8f,
                0, string.Empty, 27, "Ground troops and armoured formations"),
        },
        new Spec
        {
            Folder = "GPF Saint Chamond", FbxUuid = "2b216c02-28d1-48b3-bc06-57f179e55179", TexturePrefix = "GPF_Saint_Chamond",
            AssetName = "194mm_GPF", DisplayName = "194 mm GPF", UnitClass = "Artillery", UnitId = "gpf194",
            Description = "French Canon de 194 mm GPF on its Saint-Chamond tracked carriage.", MenuBox = 4, WorldLength = 0.6f,
            MenuCategory = BaseMenuCategory.Artillery, FrontAlongAxis = 1, FixedGun = true,
            GunRearF = 0.16f, GunHalfWidth = 0.045f, GunMinH = 0.315f, RunningGearMinX = 0.15f, RunningGearMaxH = 0.12f,
            EligibleBaseTypes = ArtilleryEligibleBaseTypes,
            ApplySpecification = d => Artillery(d, 5500000, 2500000, 1080f, 70, 900f, 8000f, 65f, 12f, 8f, 0.4f, 70, 18f,
                40, "shells", 4, "Bases, fortifications and heavy ground units"),
        },
        new Spec
        {
            Folder = "Wespe", FbxUuid = "d65dd6db-ed74-47de-a81c-d77f03f872c7", TexturePrefix = "Wespe",
            AssetName = "Wespe", DisplayName = "Wespe", UnitClass = "Artillery", UnitId = "wespe",
            Description = "German 105 mm self-propelled howitzer.", MenuBox = 5,
            WorldLength = 0.54f, // width 0.297 world: no wider than the 35(t) (0.302)
            MenuCategory = BaseMenuCategory.Artillery, FrontAlongAxis = 1, FixedGun = true,
            GunRearF = 0.06f, GunHalfWidth = 0.05f, GunMinH = 0.37f, RunningGearMinX = 0.17f, RunningGearMaxH = 0.17f,
            EligibleBaseTypes = ArtilleryEligibleBaseTypes,
            ApplySpecification = d => Artillery(d, 650000, 250000, 240f, 22, 180f, 100f, 90f, 10f, 12f, 1.4f, 35, 5f,
                0, string.Empty, 27, "Ground troops and light fortifications"),
        },
        // ---- Row 7 "Tank Destroyer" (2026-12-08). One fused Tripo mesh each (no hierarchy, no turret or muzzle node), barrel
        // at +Z; boundaries measured from filled side / top / front projections (model-length units). World length 0.6:
        // every model is narrower than the 35(t) at that length (width / length 0.38-0.43), so the formation pitch and
        // the preserved slots do not move. Every piece has a ROTATING turret; the Jagdpanzer IV and Jagdtiger casemate
        // superstructures are their turrets (user rule).
        new Spec
        {
            Folder = "M18 Hellcat", FbxUuid = "0ff46abe-52ad-40e7-8e8f-6cbc14d839c7", TexturePrefix = "M18_Hellcat",
            AssetName = "M18_Hellcat", DisplayName = "M18 Hellcat", UnitClass = "Tank Destroyers", UnitId = "m18hellcat",
            Description = "American fast tank destroyer: 76 mm gun in an open-topped turret.", MenuBox = 1, WorldLength = 0.6f,
            MenuCategory = BaseMenuCategory.TankDestroyer, FrontAlongAxis = 1, // barrel measured at +Z
            TurretBottomH = M18.TurretBottomH, TurretRearF = M18.TurretRearF, TurretFrontF = M18.TurretFrontF, TurretBustleRearF = M18.TurretBustleRearF,
            TurretBustleMinH = M18.TurretBustleMinH, TurretHalfWidth = M18.TurretHalfWidth,
            GunRearF = M18.GunRearF, GunHalfWidth = M18.GunHalfWidth, GunMinH = M18.GunMinH, RunningGearMinX = M18.RunningGearMinX, RunningGearMaxH = M18.RunningGearMaxH,
            EligibleBaseTypes = TankDestroyerEligibleBaseTypes,
            ApplySpecification = d => TankDestroyer(d, 1600000, 600000, 300f, 40, 750f, 275f, 75f, 9f, 14f, 2.2f, 45, 2f, 12,
                GroundTargetClass.MediumTank | GroundTargetClass.HeavyTank, "Medium tanks and heavy tanks"),
        },
        new Spec
        {
            Folder = "M10 Wolverine", FbxUuid = "cdaced70-1899-4a7d-a7a6-b750f5375698", TexturePrefix = "M10_Wolverine",
            AssetName = "M10_Wolverine", DisplayName = "M10 Wolverine", UnitClass = "Tank Destroyers", UnitId = "m10wolverine",
            Description = "American tank destroyer: 3-inch gun in an open-topped turret.", MenuBox = 2, WorldLength = 0.6f,
            MenuCategory = BaseMenuCategory.TankDestroyer, FrontAlongAxis = 1,
            TurretBottomH = M10.TurretBottomH, TurretRearF = M10.TurretRearF, TurretFrontF = M10.TurretFrontF, TurretBustleRearF = M10.TurretBustleRearF,
            TurretBustleMinH = M10.TurretBustleMinH, TurretHalfWidth = M10.TurretHalfWidth,
            GunRearF = M10.GunRearF, GunHalfWidth = M10.GunHalfWidth, GunMinH = M10.GunMinH, RunningGearMinX = M10.RunningGearMinX, RunningGearMaxH = M10.RunningGearMaxH,
            EligibleBaseTypes = TankDestroyerEligibleBaseTypes,
            ApplySpecification = d => TankDestroyer(d, 2400000, 900000, 480f, 60, 1000f, 375f, 120f, 10f, 12f, 1.4f, 55, 2.5f, 10,
                GroundTargetClass.MediumTank | GroundTargetClass.HeavyTank | GroundTargetClass.ArmouredVehicle,
                "Medium tanks, heavy tanks and armoured vehicles"),
        },
        new Spec
        {
            Folder = "Jagdpanzer IV", FbxUuid = "fa772166-4049-48ad-a612-66a96ee69f9c", TexturePrefix = "Jagdpanzer_IV",
            AssetName = "Jagdpanzer_IV", DisplayName = "Jagdpanzer IV", UnitClass = "Tank Destroyers", UnitId = "jagdpanzer4",
            Description = "German tank destroyer on the Panzer IV chassis: the casemate traverses as a turret in IRONVEIL.", MenuBox = 3, WorldLength = 0.6f,
            MenuCategory = BaseMenuCategory.TankDestroyer, FrontAlongAxis = 1,
            RectangularTurretDeck = true, DeckRearF = -0.35f, DeckFrontF = 0.04f, DeckHalfWidth = 0.198f, // casemate base (top projection)
            TurretBottomH = JP4.TurretBottomH, TurretRearF = JP4.TurretRearF, TurretFrontF = JP4.TurretFrontF, TurretBustleRearF = JP4.TurretBustleRearF,
            TurretBustleMinH = JP4.TurretBustleMinH, TurretHalfWidth = JP4.TurretHalfWidth,
            GunRearF = JP4.GunRearF, GunHalfWidth = JP4.GunHalfWidth, GunMinH = JP4.GunMinH, RunningGearMinX = JP4.RunningGearMinX, RunningGearMaxH = JP4.RunningGearMaxH,
            EligibleBaseTypes = TankDestroyerEligibleBaseTypes,
            ApplySpecification = d => TankDestroyer(d, 3200000, 1200000, 660f, 85, 1400f, 525f, 200f, 11f, 13f, 1.0f, 65, 3f, 8,
                GroundTargetClass.MediumTank | GroundTargetClass.HeavyTank | GroundTargetClass.SuperHeavyTank,
                "Medium tanks, heavy tanks and super-heavy tanks"),
        },
        new Spec
        {
            Folder = "Jagdtiger", FbxUuid = "d514580d-81e8-4c46-abe8-3c2dfc2e3d89", TexturePrefix = "Jagdtiger",
            AssetName = "Jagdtiger", DisplayName = "Jagdtiger", UnitClass = "Tank Destroyers", UnitId = "jagdtiger",
            Description = "German heavy tank destroyer with the 128 mm PaK 44: the casemate traverses as a turret in IRONVEIL.", MenuBox = 4, WorldLength = 0.6f,
            MenuCategory = BaseMenuCategory.TankDestroyer, FrontAlongAxis = 1,
            RectangularTurretDeck = true, DeckRearF = -0.375f, DeckFrontF = 0.02f, DeckHalfWidth = 0.155f, // casemate base (top projection)
            TurretBottomH = JT.TurretBottomH, TurretRearF = JT.TurretRearF, TurretFrontF = JT.TurretFrontF, TurretBustleRearF = JT.TurretBustleRearF,
            TurretBustleMinH = JT.TurretBustleMinH, TurretHalfWidth = JT.TurretHalfWidth,
            GunRearF = JT.GunRearF, GunHalfWidth = JT.GunHalfWidth, GunMinH = JT.GunMinH, RunningGearMinX = JT.RunningGearMinX, RunningGearMaxH = JT.RunningGearMaxH,
            EligibleBaseTypes = TankDestroyerEligibleBaseTypes,
            ApplySpecification = d => TankDestroyer(d, 8500000, 4000000, 1680f, 190, 2800f, 1050f, 450f, 13f, 15f, 0.6f, 110, 3f, 3,
                GroundTargetClass.HeavyTank | GroundTargetClass.SuperHeavyTank | GroundTargetClass.FortifiedVehicle,
                "Heavy tanks, super-heavy tanks and fortified ground vehicles"),
        },
        // ---- Row 8 "Special" (2026-12-08). One fused Tripo mesh each; boundaries measured from height-coloured top / side
        // projections (model-length units). World length capped so no vehicle is wider than the 35(t) (0.302): Ammunition
        // Support Tank 0.49 (width / length 0.615), M4 Sherman 0.55 (0.546), the others 0.6. The source folder "APC" is the
        // Conquest Truck (its name everywhere in the game).
        // Support vehicles (NoWeapon): hull + running gear only, no turret, gun or muzzle.
        new Spec
        {
            Folder = "Conquest Truck", FbxUuid = "a4cf727c-d3ab-47a8-bbeb-b5b9bef37413", TexturePrefix = "APC",
            AssetName = "Conquest_Truck", DisplayName = "Conquest Truck", UnitClass = "Support Vehicles", UnitId = "conquesttruck",
            Description = "Dedicated base-conquest vehicle: captures undefended enemy or neutral bases. It has no weapon.", MenuBox = 1,
            WorldLength = 0.6f, MenuCategory = BaseMenuCategory.Special, FrontAlongAxis = 1, NoWeapon = true, // cab measured at +Z
            Wheels = 4, RunningGearMinX = 0.12f, RunningGearMaxH = 0.19f,
            EligibleBaseTypes = SpecialEligibleBaseTypes,
            ApplySpecification = d => SupportVehicle(d, UnitSupportRole.BaseConquest, 150000, 100000, 90f, 10, 100f, 7f, 1.5f, 25,
                0, string.Empty, 1, "Captures undefended enemy or neutral bases"),
        },
        new Spec
        {
            Folder = "Ammunition Support Tank", FbxUuid = "cd442eb9-e28d-4da8-ac8b-f8c932a0a3ce", TexturePrefix = "Ammunition_Support_Tank",
            AssetName = "Ammunition_Support_Tank", DisplayName = "Ammunition Support Tank", UnitClass = "Support Vehicles", UnitId = "ammosupporttank",
            Description = "General ammunition resupply vehicle: carries supply loads for the artillery and heavy vehicles that use ammunition. It has no weapon.",
            MenuBox = 2, WorldLength = 0.49f, MenuCategory = BaseMenuCategory.Special, FrontAlongAxis = 1, NoWeapon = true,
            RunningGearMinX = 0.22f, RunningGearMaxH = 0.2f,
            EligibleBaseTypes = SpecialEligibleBaseTypes,
            ApplySpecification = d => SupportVehicle(d, UnitSupportRole.AmmunitionSupply, 950000, 450000, 420f, 12, 90f, 6f, 2f, 45,
                40, "supply loads", 5, "Resupplies artillery and heavy vehicles that use ammunition"),
        },
        new Spec
        {
            Folder = "Karl Ammunition Tank", FbxUuid = "166b256d-7e45-4a09-a564-083b4c818445", TexturePrefix = "karl_ammunition_tank",
            AssetName = "Karl_Ammunition_Tank", DisplayName = "Karl Ammunition Tank", UnitClass = "Support Vehicles", UnitId = "karlammotank",
            Description = "Dedicated Karl-Gerät ammunition carrier: refilled at any base you own, it supplies only the Karl-Gerät. It has no weapon.",
            MenuBox = 3, WorldLength = 0.6f, MenuCategory = BaseMenuCategory.Special, FrontAlongAxis = 1, NoWeapon = true,
            RunningGearMinX = 0.15f, RunningGearMaxH = 0.15f,
            EligibleBaseTypes = SpecialEligibleBaseTypes,
            ApplySpecification = d => SupportVehicle(d, UnitSupportRole.KarlAmmunitionSupply, 1800000, 1000000, 600f, 20, 150f, 5f, 1.5f, 75,
                4, "Karl shells", 2, "Supplies Karl shells to the Karl-Gerät only (refilled at any base you own)"),
        },
        // Multipurpose tanks: rotating turrets. M3 Lee: the ROUND 37 mm turret on top is the rotating turret (the 75 mm
        // sponson gun stays in the hull); M4 Sherman: barrel measured at -X (its model length axis is X).
        new Spec
        {
            Folder = "M3 Lee", FbxUuid = "e6b8eba4-952a-4a17-8918-547b9955069b", TexturePrefix = "M3_Lee",
            AssetName = "M3_Lee", DisplayName = "M3 Lee", UnitClass = "Multipurpose Tanks", UnitId = "m3lee",
            Description = "American medium tank: a multipurpose tank with equal damage against every valid target.", MenuBox = 4, WorldLength = 0.6f,
            MenuCategory = BaseMenuCategory.Special, FrontAlongAxis = 1,
            TurretRadius = 0.15f, TurretCentreF = -0.145f, TurretBottomH = 0.40f, TurretHalfWidth = 0.15f,
            GunRearF = 0.0f, GunHalfWidth = 0.03f, GunMinH = 0.43f, RunningGearMinX = 0.17f, RunningGearMaxH = 0.20f,
            EligibleBaseTypes = SpecialEligibleBaseTypes,
            ApplySpecification = d => MultipurposeTank(d, 1500000, 550000, 300f, 35, 550f, 120f, 9f, 10f, 1.5f, 45, 2f, 12),
        },
        new Spec
        {
            Folder = "Panzer IV", FbxUuid = "25e49b98-4e93-4e1e-9abe-e39cc547c26d", TexturePrefix = "Panzer_IV",
            AssetName = "Panzer_IV", DisplayName = "Panzer IV", UnitClass = "Multipurpose Tanks", UnitId = "panzer4",
            Description = "German medium tank: a multipurpose tank with equal damage against every valid target.", MenuBox = 5, WorldLength = 0.6f,
            MenuCategory = BaseMenuCategory.Special, FrontAlongAxis = 1,
            TurretBottomH = 0.272f, TurretRearF = -0.37f, TurretFrontF = 0.05f, TurretBustleRearF = -0.37f, TurretBustleMinH = 0.272f, TurretHalfWidth = 0.17f,
            GunRearF = 0.03f, GunHalfWidth = 0.05f, GunMinH = 0.285f, RunningGearMinX = 0.16f, RunningGearMaxH = 0.21f,
            EligibleBaseTypes = SpecialEligibleBaseTypes,
            ApplySpecification = d => MultipurposeTank(d, 2200000, 850000, 420f, 50, 750f, 180f, 10f, 11f, 2f, 55, 2.5f, 10),
        },
        new Spec
        {
            Folder = "M4 Sherman", FbxUuid = "3a814f84-0009-4aab-9b87-94b0aa6d8f0e", TexturePrefix = "M4_Sherman",
            AssetName = "M4_Sherman", DisplayName = "M4 Sherman", UnitClass = "Multipurpose Tanks", UnitId = "m4sherman",
            Description = "American medium tank: a versatile multipurpose tank with equal damage against every valid target.", MenuBox = 6,
            WorldLength = 0.55f, MenuCategory = BaseMenuCategory.Special, FrontAlongAxis = -1,
            TurretBottomH = 0.325f, TurretRearF = -0.255f, TurretFrontF = 0.14f, TurretBustleRearF = -0.255f, TurretBustleMinH = 0.325f, TurretHalfWidth = 0.21f,
            GunRearF = 0.10f, GunHalfWidth = 0.045f, GunMinH = 0.34f, RunningGearMinX = 0.17f, RunningGearMaxH = 0.20f,
            EligibleBaseTypes = SpecialEligibleBaseTypes,
            ApplySpecification = d => MultipurposeTank(d, 2800000, 1100000, 540f, 65, 950f, 230f, 10f, 11f, 1.5f, 60, 2.5f, 8),
        },
        new Spec
        {
            Folder = "Comet", FbxUuid = "db742f29-5692-4d98-801c-8a2411c419e4", TexturePrefix = "Comet",
            AssetName = "Comet", DisplayName = "Comet", UnitClass = "Multipurpose Tanks", UnitId = "comet",
            Description = "British cruiser tank: an advanced multipurpose tank with equal damage against every valid target.", MenuBox = 7, WorldLength = 0.6f,
            MenuCategory = BaseMenuCategory.Special, FrontAlongAxis = 1,
            TurretBottomH = 0.245f, TurretRearF = -0.335f, TurretFrontF = 0.04f, TurretBustleRearF = -0.335f, TurretBustleMinH = 0.245f, TurretHalfWidth = 0.155f,
            GunRearF = 0.03f, GunHalfWidth = 0.035f, GunMinH = 0.255f, RunningGearMinX = 0.16f, RunningGearMaxH = 0.17f,
            EligibleBaseTypes = SpecialEligibleBaseTypes,
            ApplySpecification = d => MultipurposeTank(d, 4200000, 1700000, 780f, 90, 1300f, 310f, 12f, 13f, 1f, 70, 3f, 6),
        },
        // ---- Row 4 "Medium" Boxes 4-7 (2026-12-09): Anti-Rail / Anti-Boat. One fused Tripo mesh each (no hierarchy, no
        // turret node, no animation); boundaries measured from height / lateral-coloured side, top and front projections
        // (model-length units, vehicle frame). World length 0.6: width / length 0.39-0.49, so none is wider than the 35(t).
        new Spec
        {
            // Wheeled 8x8 armoured car; the export's length axis is X and its barrel points to -X. The PaK 40 shield and
            // pedestal in the open compartment are the rotating weapon mount (the netted stowage box behind it stays hull).
            Folder = "SdKfz 234-4 PaKwagen", FbxUuid = "84ed81d1-80b0-4188-8e9e-02641954245e", TexturePrefix = "Sd_Kfz__2344_PaKwagen",
            AssetName = "SdKfz_234-4_PaKwagen", DisplayName = "Sd.Kfz. 234/4 PaKwagen", FileName = "SdKfz 234-4 PaKwagen",
            UnitClass = "Anti-Rail", UnitId = "sdkfz234pak",
            Description = "German eight-wheeled armoured car carrying a 75 mm PaK 40: a fast Anti-Rail vehicle that attacks trains only.",
            MenuBox = 4, WorldLength = 0.6f, MenuCategory = BaseMenuCategory.Medium, FrontAlongAxis = -1, Wheels = 8,
            TurretBottomH = 0.25f, TurretRearF = -0.08f, TurretFrontF = 0.13f, TurretBustleRearF = -0.08f, TurretBustleMinH = 0.25f, TurretHalfWidth = 0.10f,
            GunRearF = 0.11f, GunHalfWidth = 0.035f, GunMinH = 0.31f, RunningGearMinX = 0.12f, RunningGearMaxH = 0.19f, // wheels: round shells 0.18 tall
            EligibleBaseTypes = RailNavalEligibleBaseTypes,
            ApplySpecification = d => RailNavalSpecialist(d, UnitDomain.Rail, 1800000, 650000, 360f, 50, 1000f, 100f, 10f, 12f, 1.8f, 50, 2.5f, 8,
                WeaponMount.RotatingTurret),
        },
        new Spec
        {
            // Half-track (Maultier) with the ten-tube 15 cm launcher over the rear body: the launcher cradle / pedestal is the
            // rotating mount, the two tube banks are the "gun" (they do not recoil); the cab antenna is kept out (GunFrontF).
            Folder = "Panzerwerfer 42", FbxUuid = "8ab2bd08-4dd2-4561-9acd-928feeee0b60", TexturePrefix = "Panzerwerfer_42",
            AssetName = "Panzerwerfer_42", DisplayName = "Panzerwerfer 42", UnitClass = "Anti-Rail", UnitId = "panzerwerfer42",
            Description = "German half-track with the ten-tube 15 cm Nebelwerfer launcher: a long-range Anti-Rail vehicle that attacks trains only.",
            MenuBox = 5, WorldLength = 0.6f, MenuCategory = BaseMenuCategory.Medium, FrontAlongAxis = 1, Wheels = 2, RecoilFraction = 0f,
            TurretBottomH = 0.33f, TurretRearF = -0.47f, TurretFrontF = -0.02f, TurretBustleRearF = -0.47f, TurretBustleMinH = 0.33f, TurretHalfWidth = 0.215f,
            GunRearF = -0.50f, GunFrontF = 0.02f, GunHalfWidth = 0.215f, GunMinH = 0.405f, RunningGearMinX = 0.135f, RunningGearMaxH = 0.19f, // front wheels 0.18 tall
            EligibleBaseTypes = RailNavalEligibleBaseTypes,
            ApplySpecification = d => RailNavalSpecialist(d, UnitDomain.Rail, 3800000, 1500000, 780f, 85, 550f, 125f, 20f, 12f, 1.2f, 75, 3f, 6,
                WeaponMount.RotatingTurret),
        },
        new Spec
        {
            // Amphibious tractor with the round open 75 mm howitzer turret (measured ring centre f 0, radius 0.16).
            Folder = "LVT(A)-4 Amphibious Assault Vehicle", FbxUuid = "c7b562c1-f608-4c8c-8d93-3ba01a2fa36f", TexturePrefix = "LVT(A)-4_Amphibious_Assault_Vehicle",
            AssetName = "LVT(A)-4_Amphibious_Assault_Vehicle", DisplayName = "LVT(A)-4 Amphibious Assault Vehicle", UnitClass = "Anti-Boat", UnitId = "lvta4",
            Description = "American amphibious tracked assault vehicle with a 75 mm howitzer turret: an Anti-Boat vehicle that attacks naval ships and boats only.",
            MenuBox = 6, WorldLength = 0.6f, MenuCategory = BaseMenuCategory.Medium, FrontAlongAxis = 1,
            TurretRadius = 0.16f, TurretCentreF = 0f, TurretBottomH = 0.31f, TurretHalfWidth = 0.16f,
            GunRearF = 0.15f, GunHalfWidth = 0.045f, GunMinH = 0.30f, RunningGearMinX = 0.165f, RunningGearMaxH = 0.27f,
            EligibleBaseTypes = RailNavalEligibleBaseTypes,
            ApplySpecification = d => RailNavalSpecialist(d, UnitDomain.Naval, 2200000, 850000, 420f, 60, 1000f, 130f, 10f, 11f, 1.5f, 60, 2.5f, 8,
                WeaponMount.RotatingTurret),
        },
        new Spec
        {
            // 155 mm gun on the M4 chassis: the artillery-type vehicle, a FIXED gun (the whole vehicle turns to aim).
            Folder = "M40 Gun Motor Carriage", FbxUuid = "28ba2f8c-b76e-45e2-b8bf-44697f89c4e8", TexturePrefix = "M40_Gun_Motor_Carriage",
            AssetName = "M40_Gun_Motor_Carriage", DisplayName = "M40 Gun Motor Carriage", UnitClass = "Anti-Boat", UnitId = "m40gmc",
            Description = "American 155 mm self-propelled gun: the heavy Anti-Boat vehicle, it turns its whole hull to fire on naval ships and boats only.",
            MenuBox = 7, WorldLength = 0.6f, MenuCategory = BaseMenuCategory.Medium, FrontAlongAxis = 1, FixedGun = true,
            GunRearF = -0.05f, GunHalfWidth = 0.035f, GunMinH = 0.31f, RunningGearMinX = 0.12f, RunningGearMaxH = 0.16f,
            EligibleBaseTypes = RailNavalEligibleBaseTypes,
            ApplySpecification = d => RailNavalSpecialist(d, UnitDomain.Naval, 5500000, 2200000, 1080f, 130, 600f, 180f, 20f, 13f, 0.8f, 100, 3f, 4,
                WeaponMount.FixedCasemate),
        },
    };

    public static Spec Find(string unitId) => Array.Find(Units, u => u.UnitId == unitId);

    private enum Part { Hull, RunningGear, Turret, Gun, Wheel }

    /// <summary>One wheel found in the running gear: its triangles and bounds in the vehicle frame (model-length units).</summary>
    private sealed class WheelShell
    {
        public readonly List<int> tris = new List<int>();
        public Bounds bounds;
        public Vector3 Centre => bounds.center;
        public float Radius => bounds.size.y * 0.5f;
    }

    /// <summary>
    /// Wheels of a wheeled vehicle: the running-gear triangles grouped into connected shells (vertices welded by
    /// position); a shell as tall as the largest one with a round side profile is one wheel; one about twice as long as
    /// tall is two touching wheels and is split at its middle. Everything else (mudguards, brackets) stays running gear.
    /// Throws when the count is not the expected one: the split must never silently half-work.
    /// </summary>
    private static List<WheelShell> FindWheels(Spec spec, Vector3[] v, int[] tris, Part[] parts, Frame frame)
    {
        var weldKey = new Dictionary<Vector3Int, int>();
        var weld = new int[v.Length];
        for (int i = 0; i < v.Length; i++) weld[i] = -1;
        var gear = new List<int>();
        for (int t = 0; t < parts.Length; t++) if (parts[t] == Part.RunningGear) gear.Add(t);
        foreach (int t in gear)
            for (int k = 0; k < 3; k++)
            {
                int i = tris[t * 3 + k];
                if (weld[i] >= 0) continue;
                Vector3 c = frame.Coords(v[i]);
                var key = new Vector3Int(Mathf.RoundToInt(c.x * 20000f), Mathf.RoundToInt(c.y * 20000f), Mathf.RoundToInt(c.z * 20000f));
                if (!weldKey.TryGetValue(key, out int id)) { id = weldKey.Count; weldKey.Add(key, id); }
                weld[i] = id;
            }

        var parent = new int[weldKey.Count];
        for (int i = 0; i < parent.Length; i++) parent[i] = i;
        int Find(int a) { while (parent[a] != a) { parent[a] = parent[parent[a]]; a = parent[a]; } return a; }
        foreach (int t in gear)
        {
            int a = Find(weld[tris[t * 3]]);
            parent[Find(weld[tris[t * 3 + 1]])] = a;
            parent[Find(weld[tris[t * 3 + 2]])] = a;
        }

        var shells = new Dictionary<int, WheelShell>();
        foreach (int t in gear)
        {
            int root = Find(weld[tris[t * 3]]);
            Vector3 c = frame.Coords((v[tris[t * 3]] + v[tris[t * 3 + 1]] + v[tris[t * 3 + 2]]) / 3f);
            if (!shells.TryGetValue(root, out WheelShell s)) { s = new WheelShell { bounds = new Bounds(c, Vector3.zero) }; shells.Add(root, s); }
            s.tris.Add(t);
            for (int k = 0; k < 3; k++) s.bounds.Encapsulate(frame.Coords(v[tris[t * 3 + k]]));
        }

        float maxH = 0f;
        foreach (WheelShell s in shells.Values) if (s.tris.Count >= 50) maxH = Mathf.Max(maxH, s.bounds.size.y);
        var wheels = new List<WheelShell>();
        foreach (WheelShell s in shells.Values)
        {
            Vector3 size = s.bounds.size;
            if (s.tris.Count < 50 || size.y < 0.75f * maxH) continue;
            float lengthRatio = size.z / Mathf.Max(1e-6f, size.y);
            if (lengthRatio >= 0.8f && lengthRatio <= 1.25f) wheels.Add(s);
            else if (lengthRatio >= 1.7f && lengthRatio <= 2.3f)
            {
                // Two touching wheels: split at the middle, by triangle centroid.
                var front = new WheelShell();
                var rear = new WheelShell();
                float mid = s.bounds.center.z;
                foreach (int t in s.tris)
                {
                    Vector3 c = frame.Coords((v[tris[t * 3]] + v[tris[t * 3 + 1]] + v[tris[t * 3 + 2]]) / 3f);
                    WheelShell half = c.z >= mid ? front : rear;
                    if (half.tris.Count == 0) half.bounds = new Bounds(c, Vector3.zero);
                    half.tris.Add(t);
                    for (int k = 0; k < 3; k++) half.bounds.Encapsulate(frame.Coords(v[tris[t * 3 + k]]));
                }

                wheels.Add(front);
                wheels.Add(rear);
            }
        }

        if (wheels.Count != spec.Wheels)
            throw new InvalidOperationException($"{spec.DisplayName}: expected {spec.Wheels} wheels in the running gear, found {wheels.Count}; the wheel split must be revisited.");
        // Left side first, then front to back on each side.
        wheels.Sort((a, b) =>
        {
            int side = Math.Sign(a.Centre.x).CompareTo(Math.Sign(b.Centre.x));
            return side != 0 ? side : b.Centre.z.CompareTo(a.Centre.z);
        });
        foreach (WheelShell w in wheels) foreach (int t in w.tris) parts[t] = Part.Wheel;
        return wheels;
    }

    [MenuItem("IRONVEIL/Units/Build Row 3 Troops")]
    public static void BuildMenu() => BuildAll(true);

    /// <summary>
    /// Builds only the units of one menu row (re-running the whole builder would also regenerate the reviewed Row 3
    /// assets). Batch: -executeMethod TankModelBuilder.BuildMediumBatch
    /// </summary>
    public static void BuildMediumBatch()
    {
        try
        {
            BuildRow(BaseMenuCategory.Medium, true);
            EditorApplication.Exit(0);
        }
        catch (Exception e)
        {
            Debug.LogException(e);
            EditorApplication.Exit(1);
        }
    }

    /// <summary>Builds only Row 5 "Heavy". Batch: -executeMethod TankModelBuilder.BuildHeavyBatch</summary>
    public static void BuildHeavyBatch()
    {
        try
        {
            BuildRow(BaseMenuCategory.Heavy, true);
            EditorApplication.Exit(0);
        }
        catch (Exception e)
        {
            Debug.LogException(e);
            EditorApplication.Exit(1);
        }
    }

    /// <summary>Builds only Row 7 "Tank Destroyer". Batch: -executeMethod TankModelBuilder.BuildTankDestroyerBatch</summary>
    public static void BuildTankDestroyerBatch()
    {
        try
        {
            BuildRow(BaseMenuCategory.TankDestroyer, true);
            EditorApplication.Exit(0);
        }
        catch (Exception e)
        {
            Debug.LogException(e);
            EditorApplication.Exit(1);
        }
    }

    /// <summary>Builds only Row 8 "Special". Batch: -executeMethod TankModelBuilder.BuildSpecialBatch</summary>
    public static void BuildSpecialBatch()
    {
        try
        {
            BuildRow(BaseMenuCategory.Special, true);
            EditorApplication.Exit(0);
        }
        catch (Exception e)
        {
            Debug.LogException(e);
            EditorApplication.Exit(1);
        }
    }

    /// <summary>Builds only the Row 4 Anti-Rail / Anti-Boat vehicles (never the anti-air three). Batch: -executeMethod TankModelBuilder.BuildRailNavalBatch</summary>
    public static void BuildRailNavalBatch()
    {
        try
        {
            BuildUnits(RailNavalUnitIds, true);
            EditorApplication.Exit(0);
        }
        catch (Exception e)
        {
            Debug.LogException(e);
            EditorApplication.Exit(1);
        }
    }

    /// <summary>Builds exactly the listed units (by id).</summary>
    public static void BuildUnits(string[] unitIds, bool renderArtwork)
    {
        Material selection = UnlitMaterial(SelectionMaterialPath, new Color(0.35f, 1f, 0.35f, 1f));
        Material tracer = UnlitMaterial(TracerMaterialPath, new Color(1f, 0.82f, 0.35f, 1f));
        var report = new System.Text.StringBuilder();
        foreach (string id in unitIds)
        {
            Spec spec = Find(id) ?? throw new InvalidOperationException("No spec for " + id);
            report.AppendLine(Build(spec, renderArtwork, selection, tracer));
        }

        BuildSettings();
        AssetDatabase.SaveAssets();
        UnitCatalog catalog = AssetDatabase.LoadAssetAtPath<UnitCatalog>(CatalogPath);
        if (!catalog.Validate(out string catalogError)) throw new InvalidOperationException("Catalog invalid: " + catalogError);
        Debug.Log("[TankModelBuilder] Built " + string.Join(", ", unitIds) + ".\n" + report);
    }

    /// <summary>Builds only Row 6 "Artillery". Batch: -executeMethod TankModelBuilder.BuildArtilleryBatch</summary>
    public static void BuildArtilleryBatch()
    {
        try
        {
            BuildRow(BaseMenuCategory.Artillery, true);
            EditorApplication.Exit(0);
        }
        catch (Exception e)
        {
            Debug.LogException(e);
            EditorApplication.Exit(1);
        }
    }

    public static void BuildRow(BaseMenuCategory row, bool renderArtwork)
    {
        Material selection = UnlitMaterial(SelectionMaterialPath, new Color(0.35f, 1f, 0.35f, 1f));
        Material tracer = UnlitMaterial(TracerMaterialPath, new Color(1f, 0.82f, 0.35f, 1f));
        var report = new System.Text.StringBuilder();
        foreach (Spec spec in Units) if (spec.MenuCategory == row) report.AppendLine(Build(spec, renderArtwork, selection, tracer));
        BuildSettings();
        AssetDatabase.SaveAssets();
        UnitCatalog catalog = AssetDatabase.LoadAssetAtPath<UnitCatalog>(CatalogPath);
        if (!catalog.Validate(out string catalogError)) throw new InvalidOperationException("Catalog invalid: " + catalogError);
        Debug.Log($"[TankModelBuilder] Built the {row} row.\n" + report);
    }

    public static void BuildBatch()
    {
        try
        {
            BuildAll(true);
            EditorApplication.Exit(0);
        }
        catch (Exception e)
        {
            Debug.LogException(e);
            EditorApplication.Exit(1);
        }
    }

    public static void BuildAll(bool renderArtwork)
    {
        Material selection = UnlitMaterial(SelectionMaterialPath, new Color(0.35f, 1f, 0.35f, 1f));
        Material tracer = UnlitMaterial(TracerMaterialPath, new Color(1f, 0.82f, 0.35f, 1f));
        var report = new System.Text.StringBuilder();
        foreach (Spec spec in Units) report.AppendLine(Build(spec, renderArtwork, selection, tracer));
        BuildSettings();
        AssetDatabase.SaveAssets();
        UnitCatalog catalog = AssetDatabase.LoadAssetAtPath<UnitCatalog>(CatalogPath);
        if (!catalog.Validate(out string catalogError)) throw new InvalidOperationException("Catalog invalid: " + catalogError);
        Debug.Log("[TankModelBuilder] Built the Row 3 troops.\n" + report);
    }

    private static string Build(Spec spec, bool renderArtwork, Material selection, Material tracer)
    {
        ConfigureImports(spec);
        Material material = BuildMaterial(spec);
        Material ringMaterial = spec.FixedGun || spec.NoWeapon ? null : BuildRingMaterial(spec); // no turret: no turret ring
        UnitDefinition definition = BuildDefinition(spec);
        GameObject prefab = BuildPrefab(spec, material, ringMaterial, selection, tracer, out string report);
        definition.prefab = prefab;
        if (renderArtwork) definition.artwork = RenderArtwork(spec, prefab);
        else if (definition.artwork == null) definition.artwork = AssetDatabase.LoadAssetAtPath<Sprite>(spec.ArtworkPath);
        EditorUtility.SetDirty(definition);
        BuildCatalog(definition);
        BuildEligibility(spec, definition);
        if (!definition.Validate(out string error)) throw new InvalidOperationException(spec.DisplayName + " definition invalid: " + error);
        return $"{spec.DisplayName}: {report}";
    }

    // ------------------------------------------------------------------ imports

    private static void ConfigureImports(Spec spec)
    {
        EnsureFolder(spec.ModelDir + "/Materials");
        EnsureFolder(spec.MeshDir);
        AssetDatabase.ImportAsset(spec.TextureDir, ImportAssetOptions.ImportRecursive);

        SetTexture(spec.Texture("basecolor.jpg"), TextureImporterType.Default, true);
        SetTexture(spec.Texture("normal.jpg"), TextureImporterType.NormalMap, false);
        SetTexture(spec.Texture("metallic_Smoothness.png"), TextureImporterType.Default, false);

        var model = (ModelImporter)AssetImporter.GetAtPath(spec.FbxPath);
        if (model == null) throw new FileNotFoundException("Tank FBX is not imported: " + spec.FbxPath);
        bool dirty = false;
        if (!model.isReadable) { model.isReadable = true; dirty = true; }
        if (model.materialImportMode != ModelImporterMaterialImportMode.None) { model.materialImportMode = ModelImporterMaterialImportMode.None; dirty = true; }
        if (model.animationType != ModelImporterAnimationType.None) { model.animationType = ModelImporterAnimationType.None; dirty = true; }
        if (model.importAnimation) { model.importAnimation = false; dirty = true; }
        if (model.addCollider) { model.addCollider = false; dirty = true; }
        if (dirty) model.SaveAndReimport();
    }

    internal static void SetTexture(string path, TextureImporterType type, bool srgb)
    {
        var ti = (TextureImporter)AssetImporter.GetAtPath(path);
        if (ti == null) throw new FileNotFoundException("Texture is not imported: " + path);
        if (ti.textureType == type && ti.sRGBTexture == srgb && ti.maxTextureSize == 2048) return;
        ti.textureType = type;
        ti.sRGBTexture = srgb;
        ti.maxTextureSize = 2048;
        ti.SaveAndReimport();
    }

    private static Material BuildMaterial(Spec spec)
    {
        var template = AssetDatabase.LoadAssetAtPath<Material>(TemplateMaterialPath);
        if (template == null) throw new FileNotFoundException("Template material missing: " + TemplateMaterialPath);
        var mat = AssetDatabase.LoadAssetAtPath<Material>(spec.MaterialPath);
        if (mat == null)
        {
            mat = new Material(template) { name = spec.AssetName };
            AssetDatabase.CreateAsset(mat, spec.MaterialPath);
        }
        else
        {
            mat.shader = template.shader;
            mat.CopyPropertiesFromMaterial(template);
        }

        mat.SetTexture("_BaseMap", AssetDatabase.LoadAssetAtPath<Texture2D>(spec.Texture("basecolor.jpg")));
        mat.SetTexture("_MainTex", AssetDatabase.LoadAssetAtPath<Texture2D>(spec.Texture("basecolor.jpg")));
        mat.SetTexture("_BumpMap", AssetDatabase.LoadAssetAtPath<Texture2D>(spec.Texture("normal.jpg")));
        mat.SetTexture("_MetallicGlossMap", AssetDatabase.LoadAssetAtPath<Texture2D>(spec.Texture("metallic_Smoothness.png")));
        mat.SetColor("_BaseColor", Color.white);
        mat.EnableKeyword("_NORMALMAP");
        mat.EnableKeyword("_METALLICSPECGLOSSMAP");
        EditorUtility.SetDirty(mat);
        return mat;
    }

    private static Material BuildRingMaterial(Spec spec)
    {
        var template = AssetDatabase.LoadAssetAtPath<Material>(TemplateMaterialPath);
        var mat = AssetDatabase.LoadAssetAtPath<Material>(spec.RingMaterialPath);
        if (mat == null)
        {
            mat = new Material(template.shader) { name = spec.AssetName + "_TurretRing" };
            AssetDatabase.CreateAsset(mat, spec.RingMaterialPath);
        }

        mat.SetColor("_BaseColor", new Color(0.13f, 0.13f, 0.12f, 1f));
        mat.SetFloat("_Metallic", 0.3f);
        mat.SetFloat("_Smoothness", 0.25f);
        EditorUtility.SetDirty(mat);
        return mat;
    }

    private static Material UnlitMaterial(string path, Color color)
    {
        EnsureFolder(Path.GetDirectoryName(path).Replace('\\', '/'));
        Shader shader = Shader.Find("Universal Render Pipeline/Unlit");
        if (shader == null) throw new InvalidOperationException("URP Unlit shader not found.");
        var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (mat == null)
        {
            mat = new Material(shader) { name = Path.GetFileNameWithoutExtension(path) };
            AssetDatabase.CreateAsset(mat, path);
        }

        mat.shader = shader;
        mat.SetColor("_BaseColor", color);
        EditorUtility.SetDirty(mat);
        return mat;
    }

    // ------------------------------------------------------------------ mesh split + prefab

    private struct Frame
    {
        public Vector3 origin;   // ground centre (model space)
        public Vector3 forward, right;
        public float length;     // model length (model units)
        public Quaternion toVehicle;

        public Vector3 Coords(Vector3 p)
        {
            Vector3 d = p - origin;
            return new Vector3(Vector3.Dot(d, right), d.y, Vector3.Dot(d, forward)) / length; // (x, h, f)
        }
    }

    private static GameObject BuildPrefab(Spec spec, Material material, Material ringMaterial, Material selection, Material tracer, out string report)
    {
        var fbx = AssetDatabase.LoadAssetAtPath<GameObject>(spec.FbxPath);
        if (fbx == null) throw new FileNotFoundException(spec.FbxPath);
        GameObject source = Object.Instantiate(fbx);
        try
        {
            source.transform.position = Vector3.zero; // keep the importer's root rotation (Z-up -> Y-up axis conversion)
            MeshFilter[] filters = source.GetComponentsInChildren<MeshFilter>();
            if (filters.Length != 1)
                throw new InvalidOperationException($"Expected the Tripo model to be ONE mesh, found {filters.Length}; the part split must be revisited.");
            MeshFilter mf = filters[0];
            Mesh mesh = mf.sharedMesh;
            Matrix4x4 m = mf.transform.localToWorldMatrix;
            Matrix4x4 n = m.inverse.transpose;

            Vector3[] v = mesh.vertices;
            Vector3[] nr = mesh.normals;
            Vector4[] tg = mesh.tangents;
            Vector2[] uv = mesh.uv;
            for (int i = 0; i < v.Length; i++) v[i] = m.MultiplyPoint3x4(v[i]);
            if (nr.Length == v.Length) for (int i = 0; i < nr.Length; i++) nr[i] = n.MultiplyVector(nr[i]).normalized;
            if (tg.Length == v.Length)
                for (int i = 0; i < tg.Length; i++)
                {
                    Vector3 t = m.MultiplyVector(tg[i]).normalized;
                    tg[i] = new Vector4(t.x, t.y, t.z, tg[i].w);
                }

            Frame frame = MeasureFrame(v, spec.FrontAlongAxis);
            int[] tris = mesh.triangles;
            var parts = new Part[tris.Length / 3];
            var counts = new int[5];
            for (int t = 0; t < parts.Length; t++)
            {
                Vector3 c = frame.Coords((v[tris[t * 3]] + v[tris[t * 3 + 1]] + v[tris[t * 3 + 2]]) / 3f);
                parts[t] = Classify(spec, c.x, c.y, c.z);
                counts[(int)parts[t]]++;
            }

            // Pivots (vehicle frame, model units relative to the ground centre). A fixed gun has no turret part.
            // A support vehicle (NoWeapon) has neither turret nor gun: no pivots to measure.
            Bounds turretBounds = spec.FixedGun || spec.NoWeapon ? new Bounds() : PartBounds(v, tris, parts, Part.Turret, frame);
            Bounds gunBounds = spec.NoWeapon ? new Bounds() : PartBounds(v, tris, parts, Part.Gun, frame);
            Bounds barrelTip = spec.NoWeapon ? new Bounds() : TipBounds(v, tris, parts, frame, gunBounds.max.z - 0.03f);
            Vector3 turretPivot = spec.TurretRadius > 0f
                ? new Vector3(0f, spec.TurretBottomH, spec.TurretCentreF) // the measured turret ring centre
                : new Vector3(turretBounds.center.x, spec.TurretBottomH, turretBounds.center.z);
            Vector3 gunPivot = new Vector3(barrelTip.center.x, barrelTip.center.y, Mathf.Max(spec.GunRearF, gunBounds.min.z));
            Vector3 muzzle = new Vector3(barrelTip.center.x, barrelTip.center.y, gunBounds.max.z);

            List<WheelShell> wheelShells = spec.Wheels > 0 ? FindWheels(spec, v, tris, parts, frame) : new List<WheelShell>();
            foreach (WheelShell w in wheelShells) { counts[(int)Part.RunningGear] -= w.tris.Count; counts[(int)Part.Wheel] += w.tris.Count; }

            string n0 = spec.AssetName;
            Mesh hullMesh = Extract(n0 + "_Hull", v, nr, tg, uv, tris, parts, Part.Hull, frame, Vector3.zero);
            Mesh gearMesh = Extract(n0 + "_RunningGear", v, nr, tg, uv, tris, parts, Part.RunningGear, frame, Vector3.zero);
            Mesh turretMesh = spec.FixedGun || spec.NoWeapon ? null : Extract(n0 + "_Turret", v, nr, tg, uv, tris, parts, Part.Turret, frame, turretPivot);
            Mesh gunMesh = spec.NoWeapon ? null : Extract(n0 + "_Gun", v, nr, tg, uv, tris, parts, Part.Gun, frame, gunPivot);
            Mesh ringMesh = spec.FixedGun || spec.NoWeapon ? null
                : spec.RectangularTurretDeck
                ? RectPlate(n0 + "_TurretRing", spec.DeckHalfWidth, spec.DeckRearF - turretPivot.z, spec.DeckFrontF - turretPivot.z)
                : spec.TurretRadius > 0f
                ? RingDisc(n0 + "_TurretRing", spec.TurretRadius * 0.9f, spec.TurretRadius * 0.9f, 40)
                : RingDisc(n0 + "_TurretRing", turretBounds.extents.x * 0.9f, turretBounds.extents.z * 0.85f, 40);
            hullMesh = SaveMesh(spec, hullMesh);
            gearMesh = SaveMesh(spec, gearMesh);
            if (turretMesh != null) turretMesh = SaveMesh(spec, turretMesh);
            if (gunMesh != null) gunMesh = SaveMesh(spec, gunMesh);
            if (ringMesh != null) ringMesh = SaveMesh(spec, ringMesh);
            var wheelMeshes = new List<Mesh>();
            for (int w = 0; w < wheelShells.Count; w++)
            {
                var own = new HashSet<int>(wheelShells[w].tris);
                wheelMeshes.Add(SaveMesh(spec, Extract($"{n0}_Wheel{w + 1}", v, nr, tg, uv, tris, t => own.Contains(t), frame, wheelShells[w].Centre)));
            }

            float scale = spec.WorldLength; // vehicle-frame meshes are in model-length units (length 1)
            var root = new GameObject(spec.DisplayName);
            try
            {
                Transform model = Child(root.transform, "Model", Vector3.zero);
                model.localScale = Vector3.one * scale;
                Transform hull = MeshChild(model, "Hull", Vector3.zero, hullMesh, material);
                Transform gear = MeshChild(hull, "Running Gear", Vector3.zero, gearMesh, material);
                var wheelTs = new Transform[wheelShells.Count];
                var wheelRadii = new float[wheelShells.Count];
                float halfTrack = 0f;
                for (int w = 0; w < wheelShells.Count; w++)
                {
                    WheelShell ws = wheelShells[w];
                    int sideIndex = 0;
                    for (int o = 0; o < w; o++) if (Math.Sign(wheelShells[o].Centre.x) == Math.Sign(ws.Centre.x)) sideIndex++;
                    wheelTs[w] = MeshChild(gear, $"Wheel {(ws.Centre.x < 0f ? "L" : "R")}{sideIndex + 1}", ws.Centre, wheelMeshes[w], material);
                    wheelRadii[w] = ws.Radius * scale;
                    halfTrack += Mathf.Abs(ws.Centre.x) * scale / wheelShells.Count;
                }
                Transform turret = null, gun = null, muzzleT = null;
                if (spec.NoWeapon)
                {
                    // Support vehicle: no weapon, no turret, no muzzle. Nothing rotates to aim.
                }
                else if (spec.FixedGun)
                {
                    // Casemate: the gun is mounted in the hull (no turret, no ring). The whole vehicle aims.
                    gun = MeshChild(hull, "Gun", gunPivot, gunMesh, material);
                }
                else
                {
                    MeshChild(hull, "Turret Ring", new Vector3(turretPivot.x, spec.TurretBottomH - 0.002f, turretPivot.z), ringMesh, ringMaterial);
                    turret = MeshChild(hull, "Turret", turretPivot, turretMesh, material);
                    gun = MeshChild(turret, "Gun", gunPivot - turretPivot, gunMesh, material);
                }

                if (gun != null) muzzleT = Child(gun, "Muzzle", muzzle - gunPivot);

                Bounds all = PartBounds(v, tris, null, Part.Hull, frame);
                var box = root.AddComponent<BoxCollider>();
                box.isTrigger = true;
                box.center = new Vector3(all.center.x, all.center.y, all.center.z) * scale;
                box.size = all.size * scale;
                var body = root.AddComponent<Rigidbody>();
                body.isKinematic = true;
                body.useGravity = false;
                body.interpolation = RigidbodyInterpolation.None;

                var unit = root.AddComponent<GroundUnit>();
                var mover = root.AddComponent<GroundMover>();
                var aimer = root.AddComponent<TurretAimer>();
                var weapon = root.AddComponent<UnitWeapon>();
                var health = root.AddComponent<UnitHealth>();
                var animator = root.AddComponent<VehicleAnimator>();
                if (spec.NoWeapon) aimer.Bind(null, null, null);
                else if (spec.FixedGun) aimer.BindFixed(gun, muzzleT);
                else aimer.Bind(turret, gun, muzzleT);
                if (wheelShells.Count == 0) halfTrack = spec.RunningGearMinX * scale;
                animator.Bind(hull, gear, gun, wheelTs, wheelRadii, halfTrack, wheelShells.Count == 0);
                if (spec.RecoilFraction >= 0f)
                {
                    var aso = new SerializedObject(animator);
                    aso.FindProperty("recoilFraction").floatValue = spec.RecoilFraction;
                    aso.ApplyModifiedPropertiesWithoutUndo();
                }
                weapon.TracerMaterial = tracer;
                unit.SelectionMaterial = selection;
                var so = new SerializedObject(unit);
                so.FindProperty("mover").objectReferenceValue = mover;
                so.FindProperty("turret").objectReferenceValue = aimer;
                so.FindProperty("weapon").objectReferenceValue = weapon;
                so.FindProperty("health").objectReferenceValue = health;
                so.FindProperty("animator").objectReferenceValue = animator;
                so.FindProperty("aimHeight").floatValue = all.center.y * scale;
                so.ApplyModifiedPropertiesWithoutUndo();
                var mso = new SerializedObject(mover);
                mso.FindProperty("tiltRoot").objectReferenceValue = model;
                mso.ApplyModifiedPropertiesWithoutUndo();

                EnsureFolder(Path.GetDirectoryName(spec.PrefabPath).Replace('\\', '/'));
                GameObject saved = PrefabUtility.SaveAsPrefabAsset(root, spec.PrefabPath, out bool ok);
                if (!ok || saved == null) throw new InvalidOperationException("Prefab save failed: " + spec.PrefabPath);

                report =
                    $"Model length {frame.length:0.###} model units, forward {frame.forward}, scale {scale:0.###} (world length {spec.WorldLength}).\n" +
                    $"Triangles hull {counts[0]}, running gear {counts[1]}, turret {counts[2]}, gun {counts[3]}, wheels {counts[4]} in {wheelShells.Count} wheels.\n" +
                    (spec.NoWeapon ? "Support vehicle: no weapon (no turret, gun or muzzle).\n"
                        : (spec.FixedGun ? "Fixed casemate gun (no turret). " : $"Turret pivot {turretPivot}, ") + $"gun pivot {gunPivot}, muzzle {muzzle} (model-length units).\n") +
                    $"Bounds {all.size * scale} world.";
                return saved;
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }
        finally
        {
            Object.DestroyImmediate(source);
        }
    }

    private static Part Classify(Spec u, float x, float h, float f)
    {
        float ax = Mathf.Abs(x);
        if (u.NoWeapon) return ax > u.RunningGearMinX && h < u.RunningGearMaxH ? Part.RunningGear : Part.Hull; // hull + running gear only
        if (h > u.GunMinH && f > u.GunRearF && f < u.GunFrontF && ax < u.GunHalfWidth) return Part.Gun;
        if (u.FixedGun) { } // no turret part
        else if (u.TurretRadius > 0f)
        {
            float df = f - u.TurretCentreF;
            if (h > u.TurretBottomH && df * df + x * x < u.TurretRadius * u.TurretRadius) return Part.Turret;
        }
        else if (ax < u.TurretHalfWidth && f < u.TurretFrontF &&
            ((h > u.TurretBottomH && f > u.TurretRearF) || (h > u.TurretBustleMinH && f > u.TurretBustleRearF))) return Part.Turret;
        if (ax > u.RunningGearMinX && h < u.RunningGearMaxH) return Part.RunningGear;
        return Part.Hull;
    }

    /// <summary>
    /// Vehicle frame of the model: up = +Y; the length axis is the longer horizontal extent; the FRONT is the end the
    /// gun barrel reaches (the farthest high, thin geometry: the barrel overhangs the hull at the front).
    /// </summary>
    private static Frame MeasureFrame(Vector3[] v, int frontAlongAxis = 0)
    {
        Vector3 min = Vector3.positiveInfinity, max = Vector3.negativeInfinity;
        foreach (Vector3 p in v) { min = Vector3.Min(min, p); max = Vector3.Max(max, p); }
        Vector3 size = max - min;
        bool alongZ = size.z >= size.x;
        Vector3 axis = alongZ ? Vector3.forward : Vector3.right;
        float length = alongZ ? size.z : size.x;
        Vector3 centre = new Vector3((min.x + max.x) * 0.5f, min.y, (min.z + max.z) * 0.5f);
        float highY = min.y + 0.65f * length;
        float lo = 0f, hi = 0f;
        foreach (Vector3 p in v)
        {
            if (p.y < highY) continue;
            float s = Vector3.Dot(p - centre, axis);
            lo = Mathf.Min(lo, s);
            hi = Mathf.Max(hi, s);
        }

        // A measured front (Spec.FrontAlongAxis) wins: the low open anti-air turrets have nothing that high, and their
        // highest single vertex is not reliably the barrel tip.
        Vector3 forward = frontAlongAxis > 0 ? axis : frontAlongAxis < 0 ? -axis : hi >= -lo ? axis : -axis;
        var frame = new Frame
        {
            origin = centre,
            forward = forward,
            right = Vector3.Cross(Vector3.up, forward),
            length = length,
            toVehicle = Quaternion.Inverse(Quaternion.LookRotation(forward, Vector3.up)),
        };
        return frame;
    }

    private static Bounds PartBounds(Vector3[] v, int[] tris, Part[] parts, Part part, Frame frame)
    {
        bool any = false;
        var b = new Bounds();
        for (int t = 0; t < tris.Length / 3; t++)
        {
            if (parts != null && parts[t] != part) continue;
            for (int k = 0; k < 3; k++)
            {
                Vector3 c = frame.Coords(v[tris[t * 3 + k]]);
                Vector3 p = new Vector3(c.x, c.y, c.z);
                if (!any) { b = new Bounds(p, Vector3.zero); any = true; }
                else b.Encapsulate(p);
            }
        }

        if (!any) throw new InvalidOperationException($"No {part} geometry found: the part split does not match this model.");
        return b;
    }

    private static Bounds TipBounds(Vector3[] v, int[] tris, Part[] parts, Frame frame, float minF)
    {
        bool any = false;
        var b = new Bounds();
        for (int t = 0; t < tris.Length / 3; t++)
        {
            if (parts[t] != Part.Gun) continue;
            for (int k = 0; k < 3; k++)
            {
                Vector3 c = frame.Coords(v[tris[t * 3 + k]]);
                if (c.z < minF) continue;
                if (!any) { b = new Bounds(c, Vector3.zero); any = true; }
                else b.Encapsulate(c);
            }
        }

        if (!any) throw new InvalidOperationException("Gun barrel tip not found.");
        return b;
    }

    private static Mesh Extract(string name, Vector3[] v, Vector3[] nr, Vector4[] tg, Vector2[] uv, int[] tris, Part[] parts, Part part,
        Frame frame, Vector3 pivot) =>
        Extract(name, v, nr, tg, uv, tris, t => parts[t] == part, frame, pivot);

    private static Mesh Extract(string name, Vector3[] v, Vector3[] nr, Vector4[] tg, Vector2[] uv, int[] tris, Func<int, bool> include,
        Frame frame, Vector3 pivot)
    {
        var map = new Dictionary<int, int>();
        var pos = new List<Vector3>();
        var nor = new List<Vector3>();
        var tan = new List<Vector4>();
        var uvs = new List<Vector2>();
        var idx = new List<int>();
        bool hasN = nr.Length == v.Length, hasT = tg.Length == v.Length, hasUv = uv.Length == v.Length;
        for (int t = 0; t < tris.Length / 3; t++)
        {
            if (!include(t)) continue;
            for (int k = 0; k < 3; k++)
            {
                int i = tris[t * 3 + k];
                if (!map.TryGetValue(i, out int j))
                {
                    j = pos.Count;
                    map[i] = j;
                    pos.Add(frame.Coords(v[i]) - pivot);
                    if (hasN) nor.Add(frame.toVehicle * nr[i]);
                    if (hasT)
                    {
                        Vector3 r = frame.toVehicle * new Vector3(tg[i].x, tg[i].y, tg[i].z);
                        tan.Add(new Vector4(r.x, r.y, r.z, tg[i].w));
                    }

                    if (hasUv) uvs.Add(uv[i]);
                }

                idx.Add(j);
            }
        }

        var mesh = new Mesh { name = name };
        if (pos.Count > 65535) mesh.indexFormat = IndexFormat.UInt32;
        mesh.SetVertices(pos);
        if (hasN) mesh.SetNormals(nor);
        if (hasT) mesh.SetTangents(tan);
        if (hasUv) mesh.SetUVs(0, uvs);
        mesh.SetTriangles(idx, 0);
        if (!hasN) mesh.RecalculateNormals();
        mesh.RecalculateBounds();
        return mesh;
    }

    /// <summary>Flat elliptical plate (the turret ring deck seen when the turret traverses).</summary>
    private static Mesh RingDisc(string name, float rx, float rz, int segments)
    {
        var verts = new Vector3[segments + 1];
        var normals = new Vector3[segments + 1];
        var tris = new int[segments * 3];
        verts[0] = Vector3.zero;
        normals[0] = Vector3.up;
        for (int i = 0; i < segments; i++)
        {
            float a = i * Mathf.PI * 2f / segments;
            verts[i + 1] = new Vector3(Mathf.Sin(a) * rx, 0f, Mathf.Cos(a) * rz);
            normals[i + 1] = Vector3.up;
            tris[i * 3] = 0;
            tris[i * 3 + 1] = i + 1;
            tris[i * 3 + 2] = (i + 1) % segments + 1;
        }

        var mesh = new Mesh { name = name, vertices = verts, normals = normals, triangles = tris };
        mesh.RecalculateBounds();
        return mesh;
    }

    /// <summary>Flat rectangular plate (the deck under a box casemate turret, seen when it traverses); z relative to the turret pivot.</summary>
    private static Mesh RectPlate(string name, float hx, float rearZ, float frontZ)
    {
        var verts = new[] { new Vector3(-hx, 0f, rearZ), new Vector3(-hx, 0f, frontZ), new Vector3(hx, 0f, frontZ), new Vector3(hx, 0f, rearZ) };
        var normals = new[] { Vector3.up, Vector3.up, Vector3.up, Vector3.up };
        var mesh = new Mesh { name = name, vertices = verts, normals = normals, triangles = new[] { 0, 1, 2, 0, 2, 3 } };
        mesh.RecalculateBounds();
        return mesh;
    }

    private static Mesh SaveMesh(Spec spec, Mesh mesh)
    {
        string path = $"{spec.MeshDir}/{mesh.name}.asset";
        var existing = AssetDatabase.LoadAssetAtPath<Mesh>(path);
        if (existing == null)
        {
            AssetDatabase.CreateAsset(mesh, path);
            return mesh;
        }

        // Rewrite the data in place (keeps the asset GUID; CopySerialized does not reliably replace mesh buffers).
        existing.Clear();
        existing.indexFormat = mesh.indexFormat;
        existing.vertices = mesh.vertices;
        existing.normals = mesh.normals;
        existing.tangents = mesh.tangents;
        existing.uv = mesh.uv;
        existing.SetTriangles(mesh.triangles, 0);
        existing.RecalculateBounds();
        existing.name = mesh.name;
        Object.DestroyImmediate(mesh);
        EditorUtility.SetDirty(existing);
        return existing;
    }

    private static Transform Child(Transform parent, string name, Vector3 localPosition)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        go.transform.localPosition = localPosition;
        return go.transform;
    }

    private static Transform MeshChild(Transform parent, string name, Vector3 localPosition, Mesh mesh, Material material)
    {
        Transform t = Child(parent, name, localPosition);
        t.gameObject.AddComponent<MeshFilter>().sharedMesh = mesh;
        var r = t.gameObject.AddComponent<MeshRenderer>();
        r.sharedMaterial = material;
        return t;
    }

    // ------------------------------------------------------------------ data

    private static UnitDefinition BuildDefinition(Spec spec)
    {
        EnsureFolder(Path.GetDirectoryName(spec.DefinitionPath).Replace('\\', '/'));
        var def = AssetDatabase.LoadAssetAtPath<UnitDefinition>(spec.DefinitionPath);
        if (def == null)
        {
            def = ScriptableObject.CreateInstance<UnitDefinition>();
            AssetDatabase.CreateAsset(def, spec.DefinitionPath);
        }

        def.unitId = spec.UnitId;
        def.displayName = spec.DisplayName;
        def.era = "WW2";
        def.branch = "Ground Troops";
        def.unitClass = spec.UnitClass;
        def.description = spec.Description;
        def.menuCategory = spec.MenuCategory;
        def.menuBox = spec.MenuBox;
        // Ground-troop defaults for the anti-air fields; the specification overrides them (re-runs stay deterministic).
        def.domain = UnitDomain.Ground;
        def.engages = UnitDomainMask.Ground;
        def.firepowerVsHelicopters = 0f;
        def.firepowerVsAircraft = 0f;
        def.firepowerVsRail = 0f;
        def.firepowerVsNaval = 0f;
        def.weaponRangeMultiplierVsHelicopters = 1f;
        def.weaponRangeMultiplierVsAircraft = 1f;
        def.effectiveAgainst = string.Empty;
        def.firepowerMax = 0f;
        def.weaponMount = WeaponMount.RotatingTurret;
        def.ammunitionCapacity = 0;
        def.ammunitionUnit = string.Empty;
        def.effectiveAgainstClasses = GroundTargetClass.None;
        def.firepowerVsOther = 0f;
        def.supportRole = UnitSupportRole.None;
        spec.ApplySpecification(def);
        def.halfLength = spec.WorldLength * 0.5f;
        def.footprintRadius = 0.34f;
        def.repairCategory = RepairUnitCategory.GroundTroop;
        EditorUtility.SetDirty(def);
        return def;
    }

    private static void BuildCatalog(UnitDefinition def)
    {
        EnsureFolder(Path.GetDirectoryName(CatalogPath).Replace('\\', '/'));
        var catalog = AssetDatabase.LoadAssetAtPath<UnitCatalog>(CatalogPath);
        if (catalog == null)
        {
            catalog = ScriptableObject.CreateInstance<UnitCatalog>();
            AssetDatabase.CreateAsset(catalog, CatalogPath);
        }

        catalog.units.RemoveAll(u => u == null);
        if (!catalog.units.Contains(def)) catalog.units.Add(def);
        catalog.units.Sort((a, b) => a.menuCategory != b.menuCategory ? a.menuCategory.CompareTo(b.menuCategory) : a.menuBox.CompareTo(b.menuBox));
        EditorUtility.SetDirty(catalog);
    }

    /// <summary>Writes the decided eligibility of a unit, only when it has no entry yet (table edits are kept). Undecided units get none.</summary>
    private static void BuildEligibility(Spec spec, UnitDefinition def)
    {
        var table = AssetDatabase.LoadAssetAtPath<UnitEligibilityTable>(EligibilityPath);
        if (table == null)
        {
            table = ScriptableObject.CreateInstance<UnitEligibilityTable>();
            AssetDatabase.CreateAsset(table, EligibilityPath);
        }

        table.entries.RemoveAll(e => e == null || e.unit == null);
        if (spec.EligibleBaseTypes != null && table.Find(def) == null)
            table.entries.Add(new UnitEligibilityTable.Entry { unit = def, eligibleBaseTypes = new List<TroopBaseType>(spec.EligibleBaseTypes) });
        EditorUtility.SetDirty(table);
    }

    private static void BuildSettings()
    {
        if (AssetDatabase.LoadAssetAtPath<UnitDeploymentSettings>(SettingsPath) != null) return; // keep tuned values
        AssetDatabase.CreateAsset(ScriptableObject.CreateInstance<UnitDeploymentSettings>(), SettingsPath);
    }

    // ------------------------------------------------------------------ artwork

    public const int ArtWidth = 357, ArtHeight = 281;

    private static Sprite RenderArtwork(Spec spec, GameObject prefab)
    {
        string artworkPath = spec.ArtworkPath;
        EnsureFolder(Path.GetDirectoryName(artworkPath).Replace('\\', '/'));
        RenderTo(prefab, artworkPath, 0f, 28f, 150f);
        AssetDatabase.ImportAsset(artworkPath, ImportAssetOptions.ForceUpdate);
        var importer = (TextureImporter)AssetImporter.GetAtPath(artworkPath);
        importer.textureType = TextureImporterType.Sprite;
        importer.spriteImportMode = SpriteImportMode.Single;
        importer.mipmapEnabled = false;
        importer.alphaIsTransparency = false;
        importer.SaveAndReimport();
        return AssetDatabase.LoadAssetAtPath<Sprite>(artworkPath);
    }

    /// <summary>
    /// Verification renders (not assets): every unit's turret traversed 0 / 90 degrees, into the folder named by the
    /// IRONVEIL_RENDER_DIR environment variable. Batch: -executeMethod TankModelBuilder.RenderTurretCheckBatch
    /// </summary>
    public static void RenderTurretCheckBatch()
    {
        try
        {
            string dir = Environment.GetEnvironmentVariable("IRONVEIL_RENDER_DIR");
            string only = Environment.GetEnvironmentVariable("IRONVEIL_RENDER_UNITS"); // optional comma list of unit ids
            foreach (Spec spec in Units)
            {
                if (!string.IsNullOrEmpty(only) && Array.IndexOf(only.Split(','), spec.UnitId) < 0) continue;
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(spec.PrefabPath);
                foreach (float yaw in new[] { 0f, 90f })
                    RenderTo(prefab, Path.Combine(dir, $"{spec.UnitId}_turret_{yaw:0}.png"), yaw, 35f, 120f);
            }

            EditorApplication.Exit(0);
        }
        catch (Exception e)
        {
            Debug.LogException(e);
            EditorApplication.Exit(1);
        }
    }

    internal static void RenderTo(GameObject prefab, string outputPath, float turretYaw, float pitch, float azimuth, float framing = 0.7f)
    {
        var stage = EditorSceneManager.NewPreviewScene();
        var objects = new List<GameObject>();
        RenderTexture rt = null, small = null;
        try
        {
            GameObject tank = (GameObject)PrefabUtility.InstantiatePrefab(prefab, stage);
            objects.Add(tank);
            tank.transform.rotation = Quaternion.identity;
            TurretAimer aimer = tank.GetComponent<TurretAimer>();
            if (aimer.Turret != null) aimer.Turret.localRotation = Quaternion.Euler(0f, turretYaw, 0f);
            else tank.transform.rotation = Quaternion.Euler(0f, turretYaw, 0f); // fixed gun: the whole vehicle turns
            Bounds b = new Bounds(tank.transform.position, Vector3.zero);
            foreach (Renderer r in tank.GetComponentsInChildren<Renderer>()) b.Encapsulate(r.bounds);

            var lightGo = new GameObject("Key");
            objects.Add(lightGo);
            SceneManager_Move(lightGo, stage);
            var key = lightGo.AddComponent<Light>();
            key.type = LightType.Directional;
            key.intensity = 1.6f;
            key.color = new Color(1f, 0.97f, 0.92f);
            lightGo.transform.rotation = Quaternion.Euler(45f, 145f, 0f);
            var fillGo = new GameObject("Fill");
            objects.Add(fillGo);
            SceneManager_Move(fillGo, stage);
            var fill = fillGo.AddComponent<Light>();
            fill.type = LightType.Directional;
            fill.intensity = 0.7f;
            fillGo.transform.rotation = Quaternion.Euler(25f, -40f, 0f);

            var camGo = new GameObject("Camera");
            objects.Add(camGo);
            SceneManager_Move(camGo, stage);
            var cam = camGo.AddComponent<Camera>();
            cam.scene = stage;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = Color.white;
            cam.fieldOfView = 22f;
            cam.nearClipPlane = 0.01f;
            cam.farClipPlane = 100f;
            // Three-quarter front-left view from above, like the Flak artwork.
            Vector3 dir = Quaternion.Euler(pitch, azimuth, 0f) * Vector3.back;
            float radius = b.extents.magnitude;
            float distance = radius / Mathf.Sin(cam.fieldOfView * 0.5f * Mathf.Deg2Rad) * framing;
            camGo.transform.position = b.center - dir * -distance;
            camGo.transform.LookAt(b.center);

            rt = new RenderTexture(ArtWidth * 2, ArtHeight * 2, 24, RenderTextureFormat.ARGB32) { antiAliasing = 8 };
            small = new RenderTexture(ArtWidth, ArtHeight, 0, RenderTextureFormat.ARGB32);
            cam.targetTexture = rt;
            cam.aspect = (float)ArtWidth / ArtHeight;
            cam.Render();
            cam.Render(); // the first render can return stale data
            Graphics.Blit(rt, small);
            var prev = RenderTexture.active;
            RenderTexture.active = small;
            var tex = new Texture2D(ArtWidth, ArtHeight, TextureFormat.RGB24, false);
            tex.ReadPixels(new Rect(0, 0, ArtWidth, ArtHeight), 0, 0);
            tex.Apply();
            RenderTexture.active = prev;
            File.WriteAllBytes(outputPath, tex.EncodeToPNG());
            Object.DestroyImmediate(tex);
            cam.targetTexture = null;
        }
        finally
        {
            foreach (GameObject go in objects) if (go != null) Object.DestroyImmediate(go);
            if (rt != null) rt.Release();
            if (small != null) small.Release();
            EditorSceneManager.ClosePreviewScene(stage);
        }
    }

    private static void SceneManager_Move(GameObject go, UnityEngine.SceneManagement.Scene scene) =>
        UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(go, scene);

    internal static void EnsureFolder(string path)
    {
        if (AssetDatabase.IsValidFolder(path)) return;
        string parent = Path.GetDirectoryName(path).Replace('\\', '/');
        EnsureFolder(parent);
        AssetDatabase.CreateFolder(parent, Path.GetFileName(path));
    }
}
