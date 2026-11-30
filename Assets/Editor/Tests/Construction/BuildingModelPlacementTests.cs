using System.Collections.Generic;
using System.Linq;
using Ironveil.Economy;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Ironveil.Construction.Tests
{
    /// <summary>
    /// Stage 3B: physical building models follow the logical upgrade level. Military Central (L1-L10), Power Plant
    /// (L1-L10), Base Command (L1-L5) and Factory / Refinery (L1-L5) on real foundations initialised through
    /// BaseConstruction.InitialiseBase (2 x L1 Flak + 1 x L1 Factory / Refinery, nothing else), the project ledger and
    /// the storage expansion attached. An empty Military Central / Power Plant / Base Command slot means L1, not built;
    /// the first upgrade constructs the L2 model in the designated slot, later upgrades replace it in place.
    /// </summary>
    public class BuildingModelPlacementTests
    {
        private const string ConfigPath = "Assets/Data/Economy/HomeBaseResourceConfig.asset";
        private const string FoundationFolder = "Assets/Prefabs/BaseFoundations/";
        private static readonly ResourceType G = ResourceType.Gold, E = ResourceType.Economy, C = ResourceType.Concrete;

        private static readonly BuildingType Factory = BuildingType.FactoryRefinery, Military = BuildingType.MilitaryCentral,
            Power = BuildingType.PowerPlant, Command = BuildingType.BaseCommand;

        private static readonly BuildingType[] GoldBuildings = { BuildingType.MilitaryCentral, BuildingType.PowerPlant, BuildingType.BaseCommand };

        public static readonly string[] Foundations =
        {
            "Tank Foundation", "Heli Foundation", "Air Foundation", "Naval Foundation", "Rail Foundation",
            "Heli Naval Foundation", "Heli Rail Foundation", "Air Naval Foundation", "Air Rail Foundation",
        };

        // Slot-frame tolerances in base-root units (the base root is scaled 6.5 at runtime).
        private const float GroundTolerance = 0.002f;
        private const float FootprintTolerance = 0.01f;

        private readonly List<Object> _created = new List<Object>();
        private ConstructionSettings _settings;
        private ResourceManager _resources;
        private int _nextX;

        [SetUp]
        public void SetUp()
        {
            _settings = Resources.Load<ConstructionSettings>(ConstructionSettings.ResourcePath);
            if (PlayerHomeBase.HasHomeBase) PlayerHomeBase.Release(PlayerHomeBase.Current);
            BuildingUpgrades.ReplacementFaultForTests = false;
            BuildingUpgrades.MaxSpendFaultForTests = null;
            ResourceStorageExpansion.Attach();
            _resources = ResourceManager.GetOrCreate();
            _created.Add(_resources.gameObject);
            Assert.IsTrue(_resources.Initialize(AssetDatabase.LoadAssetAtPath<HomeBaseResourceConfig>(ConfigPath)), _resources.LastError);
            _nextX = 0;
        }

        [TearDown]
        public void TearDown()
        {
            BuildingUpgrades.ReplacementFaultForTests = false;
            BuildingUpgrades.MaxSpendFaultForTests = null;
            if (PlayerHomeBase.HasHomeBase) PlayerHomeBase.Release(PlayerHomeBase.Current);
            ResourceStorageExpansion.Detach();
            foreach (ResourceManager m in Object.FindObjectsByType<ResourceManager>(FindObjectsInactive.Include)) _created.Add(m.gameObject);
            foreach (BuildingInstance b in Object.FindObjectsByType<BuildingInstance>(FindObjectsInactive.Include))
                if (b.transform.parent == null) _created.Add(b.gameObject);
            foreach (Object o in _created) if (o != null) Object.DestroyImmediate(o);
            _created.Clear();
        }

        // ------------------------------------------------------------ helpers

        private BaseController NewBase(string id, string foundation = "Tank Foundation", string owner = BaseController.PlayerOwnerId)
        {
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(FoundationFolder + foundation + ".prefab");
            Assert.IsNotNull(prefab, foundation);
            GameObject root = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
            _created.Add(root);
            root.transform.position = new Vector3(80f * _nextX++, 0f, 0f);
            root.transform.localScale = Vector3.one * 6.5f;
            BaseController c = root.AddComponent<BaseController>();
            c.InitializeIdentity(id, foundation);
            Assert.AreEqual(BaseConstruction.InitResult.Initialised, BaseConstruction.InitialiseBase(c, _settings, null, out string e), e);
            if (owner != null) c.SetOwner(owner);
            return c;
        }

        private BaseController NewHomeBase()
        {
            BaseController home = NewBase(PlayerHomeBase.HomeBaseId);
            home.InitializeIdentity(PlayerHomeBase.HomeBaseId, PlayerHomeBase.HomeBaseName);
            Assert.IsTrue(PlayerHomeBase.TryDesignate(home, out string error), error);
            return home;
        }

        private BuildingDefinition Def(BuildingType t) => _settings.BuildingCatalog.Get(t);
        private long Bal(ResourceType r) { Assert.IsTrue(_resources.TryGetBalance(r, out long v)); return v; }

        private static int ModelCount(BaseController b, BuildingType type) =>
            b.GetComponentsInChildren<BuildingInstance>(true).Count(i => i.Type == type);

        /// <summary>Exactly one active model of <paramref name="level"/>, in the slot, on the slot transform, correctly scaled and in sync.</summary>
        private void AssertModelAt(BaseController b, BuildingType type, int level, string context)
        {
            BuildingSlot slot = BuildingUpgrades.FindSlot(b, type);
            BuildingInstance model = slot.Occupant;
            Assert.IsNotNull(model, $"{context}: a model stands");
            Assert.AreEqual(type, model.Type, context);
            Assert.AreEqual(level, model.BuildingLevel, context);
            GameObject prefab = Def(type).GetPrefab(level);
            Assert.AreEqual(prefab.name, model.name, $"{context}: the registered L{level} model");
            Assert.IsTrue(model.gameObject.activeInHierarchy, context);
            Assert.AreSame(slot.transform, model.transform.parent, $"{context}: same designated slot");
            Assert.AreEqual(Vector3.zero, model.transform.localPosition, context);
            Assert.That(Quaternion.Angle(prefab.transform.localRotation, model.transform.localRotation), Is.LessThan(0.01f), $"{context}: import rotation and slot facing");
            Vector3 expectedScale = prefab.transform.localScale * (slot.InstanceScale * Def(type).GetVisualScale(level));
            Assert.That(Vector3.Distance(expectedScale, model.transform.localScale), Is.LessThan(1e-5f), $"{context}: approved scale");
            Assert.AreEqual(1, ModelCount(b, type), $"{context}: no duplicate {type} model");
            Assert.AreEqual(1, slot.GetComponentsInChildren<BuildingInstance>(true).Length, $"{context}: one model in the slot");
            Assert.AreEqual(level, BuildingUpgrades.CurrentLevel(b, type), context);
            Assert.IsTrue(BuildingUpgrades.IsModelInSync(b, type), $"{context}: model and level agree");
        }

        private void AssertNotBuilt(BaseController b, BuildingType type, string context)
        {
            Assert.IsFalse(BuildingUpgrades.FindSlot(b, type).IsOccupied, $"{context}: slot empty");
            Assert.AreEqual(0, ModelCount(b, type), context);
            Assert.AreEqual(1, BuildingUpgrades.CurrentLevel(b, type), context);
            Assert.IsTrue(BuildingUpgrades.IsModelInSync(b, type), $"{context}: L1 not built is in sync");
        }

        /// <summary>
        /// Mesh vertices of the slot's model in the slot frame (base-root units): the lowest point stands on the slot
        /// surface (grounded, not floating or sunk) and the horizontal extent lies inside the slot's reserved footprint.
        /// </summary>
        private static void AssertGroundedInFootprint(BuildingSlot slot, string context, List<string> report)
        {
            BuildingInstance model = slot.Occupant;
            float minY = float.MaxValue, maxX = 0f, maxZ = 0f;
            foreach (MeshFilter mf in model.GetComponentsInChildren<MeshFilter>(true))
            {
                if (mf.sharedMesh == null) continue;
                foreach (Vector3 v in mf.sharedMesh.vertices)
                {
                    Vector3 p = slot.transform.InverseTransformPoint(mf.transform.TransformPoint(v));
                    minY = Mathf.Min(minY, p.y);
                    maxX = Mathf.Max(maxX, Mathf.Abs(p.x));
                    maxZ = Mathf.Max(maxZ, Mathf.Abs(p.z));
                }
            }

            Vector2 fp = slot.ReservedFootprint;
            report?.Add($"{context}\tminY={minY:F5}\thalfX={maxX:F4}/{fp.x * 0.5f:F4}\thalfZ={maxZ:F4}/{fp.y * 0.5f:F4}");
            Assert.That(minY, Is.Not.EqualTo(float.MaxValue), $"{context}: has a mesh");
            Assert.That(Mathf.Abs(minY), Is.LessThan(GroundTolerance), $"{context}: grounded on the slot surface (minY {minY:F5})");
            Assert.That(maxX, Is.LessThanOrEqualTo(fp.x * 0.5f + FootprintTolerance), $"{context}: inside the reserved footprint (X)");
            Assert.That(maxZ, Is.LessThanOrEqualTo(fp.y * 0.5f + FootprintTolerance), $"{context}: inside the reserved footprint (Z)");
        }

        // ------------------------------------------------------------ 0. registration and starting state

        [Test]
        public void EveryLevel_HasItsTripoModelRegistered()
        {
            foreach (BuildingType type in BuildingUpgradeRules.UpgradableTypes)
            {
                BuildingDefinition def = Def(type);
                Assert.IsNotNull(def, type.ToString());
                for (int level = 1; level <= BuildingUpgradeRules.MaxLevel(type); level++)
                {
                    GameObject prefab = def.GetPrefab(level);
                    Assert.IsNotNull(prefab, $"{type} L{level}");
                    string path = AssetDatabase.GetAssetPath(prefab);
                    StringAssert.Contains($"Level {level} ", path, $"{type} L{level} uses its own level's export ({path})");
                    Assert.IsTrue(path.StartsWith("Assets/Prefabs/Buildings/") || path.StartsWith("Assets/TripoModels/"), path);
                }

                Assert.AreEqual(BuildingUpgradeRules.MaxLevel(type), def.HighestAvailableLevel, type + ": a model for the maximum level");
                Assert.AreEqual(BuildingUpgradeRules.MaxLevel(type), def.Levels.Select(l => l.level).Distinct().Count(), type + ": one model per level");
            }
        }

        [Test]
        public void StartingConfiguration_Unchanged_TwoFlaksOneFactory_NothingElseBuilt()
        {
            BaseController b = NewBase("BASE_TANK_001");
            BaseBuildingState state = b.GetComponent<BaseBuildingState>();
            Assert.AreEqual(2, state.CountOf(BuildingType.Flak));
            Assert.AreEqual(1, state.CountOf(Factory));
            Assert.AreEqual(3, state.OccupiedCount);
            AssertModelAt(b, Factory, 1, "L1 Factory / Refinery");
            foreach (BuildingType type in GoldBuildings) AssertNotBuilt(b, type, type + " at start");
        }

        // ------------------------------------------------------------ 1-2. Military Central / Power Plant (and Base Command) L1..max

        [TestCase(BuildingType.MilitaryCentral)]
        [TestCase(BuildingType.PowerPlant)]
        [TestCase(BuildingType.BaseCommand)]
        public void GoldBuilding_EveryLevel_ShowsItsOwnModel_InTheSameSlot(BuildingType type)
        {
            BaseController b = NewBase("BASE_TANK_001");
            BuildingSlot slot = BuildingUpgrades.FindSlot(b, type);
            AssertNotBuilt(b, type, "L1");
            BuildingInstance previous = null;
            for (int level = 2; level <= BuildingUpgradeRules.MaxLevel(type); level++)
            {
                Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(b, type, level - 1), $"L{level - 1} -> L{level}");
                AssertModelAt(b, type, level, $"{type} L{level}");
                Assert.AreSame(slot, BuildingUpgrades.FindSlot(b, type), "the building never changes slot");
                Assert.IsTrue(previous == null, $"L{level - 1} model destroyed (no duplicate)"); // Unity null: destroyed
                previous = slot.Occupant;
            }

            Assert.AreEqual(BuildingUpgradeResult.AtMaximumLevel, BuildingUpgrades.TryUpgrade(b, type));
            AssertModelAt(b, type, BuildingUpgradeRules.MaxLevel(type), "after the refused upgrade at max");
            Assert.AreEqual(3 + 1, b.GetComponent<BaseBuildingState>().OccupiedCount, "starting 3 + this building");
        }

        [TestCase(BuildingType.MilitaryCentral)]
        [TestCase(BuildingType.PowerPlant)]
        public void GoldBuilding_Max_FromNotBuilt_PlacesL10(BuildingType type)
        {
            BaseController b = NewBase("BASE_TANK_001");
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgradeToMax(b, type, 1));
            AssertModelAt(b, type, 10, "MAX from L1");
        }

        [TestCase(BuildingType.MilitaryCentral, 4)]
        [TestCase(BuildingType.PowerPlant, 7)]
        public void GoldBuilding_Max_FromMidLevel_ReplacesModel(BuildingType type, int from)
        {
            BaseController b = NewBase("BASE_TANK_001");
            for (int level = 1; level < from; level++) Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(b, type));
            AssertModelAt(b, type, from, "before MAX");
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgradeToMax(b, type, from));
            AssertModelAt(b, type, 10, $"MAX from L{from}");
        }

        // ------------------------------------------------------------ 3. Factory / Refinery L1..L5

        [Test]
        public void Factory_Max_ReplacesL1WithL5_StorageFollows()
        {
            BaseController home = NewHomeBase();
            Assert.IsTrue(_resources.TryGetCapacity(C, out long before));
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgradeToMax(home, Factory, 1));
            AssertModelAt(home, Factory, 5, "MAX Factory");
            Assert.IsTrue(_resources.TryGetCapacity(C, out long after));
            Assert.Greater(after, before, "Home Base Factory L5 storage bonus applied");
        }

        [Test]
        public void Factory_EveryLevelModel_PlacedInSlot_Synchronised()
        {
            // Level-by-level Factory purchases need captured storage (BuildingUpgradeTests covers that path); here every
            // level's model is set through the same reversible model change the purchases use.
            BaseController b = NewBase("BASE_TANK_001");
            BuildingSlot slot = BuildingUpgrades.FindSlot(b, Factory);
            for (int level = 2; level <= BuildingUpgradeRules.FactoryMaxLevel; level++)
            {
                Assert.IsTrue(BuildingUpgrades.TryBeginSetModel(slot, Factory, Def(Factory), level, out BuildingUpgrades.PendingReplacement p, out string error), error);
                p.Commit();
                AssertModelAt(b, Factory, level, "Factory L" + level);
            }
        }

        // ------------------------------------------------------------ 4. failure / rollback

        [TestCase(BuildingType.MilitaryCentral)]
        [TestCase(BuildingType.PowerPlant)]
        [TestCase(BuildingType.BaseCommand)]
        public void FirstPlacementFailure_SlotStaysEmpty_Refunded(BuildingType type)
        {
            BaseController b = NewBase("BASE_TANK_001");
            long gold = Bal(G);
            BuildingUpgrades.ReplacementFaultForTests = true;
            Assert.AreEqual(BuildingUpgradeResult.ReplacementFailed, BuildingUpgrades.TryUpgrade(b, type));
            AssertNotBuilt(b, type, "after the failed first placement");
            Assert.AreEqual(gold, Bal(G), "refunded");
            Assert.IsFalse(BuildingUpgrades.IsUpgrading(b));
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(b, type), "a later purchase still works");
            AssertModelAt(b, type, 2, "after the retry");
        }

        [TestCase(BuildingType.MilitaryCentral)]
        [TestCase(BuildingType.PowerPlant)]
        public void MidLevelReplacementFailure_RestoresPreviousModel(BuildingType type)
        {
            BaseController b = NewBase("BASE_TANK_001");
            for (int level = 1; level < 3; level++) Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(b, type));
            BuildingInstance l3 = BuildingUpgrades.FindModel(b, type);
            long gold = Bal(G);
            BuildingUpgrades.ReplacementFaultForTests = true;
            Assert.AreEqual(BuildingUpgradeResult.ReplacementFailed, BuildingUpgrades.TryUpgrade(b, type));
            Assert.AreSame(l3, BuildingUpgrades.FindModel(b, type), "the L3 model itself is restored");
            AssertModelAt(b, type, 3, "after the failed L3 -> L4");
            Assert.AreEqual(gold, Bal(G));
        }

        [TestCase(BuildingType.MilitaryCentral)]
        [TestCase(BuildingType.PowerPlant)]
        public void MaxFirstPlacement_SpendFailure_RemovesModel_RefundsGold(BuildingType type)
        {
            BaseController b = NewBase("BASE_TANK_001");
            long gold = Bal(G), economy = Bal(E);
            int changedEvents = 0;
            void OnChanged(BuildingSlot s, BuildingType t) { if (t == type) changedEvents++; }
            BuildingPlacement.Changed += OnChanged;
            try
            {
                BuildingUpgrades.MaxSpendFaultForTests = G;
                Assert.AreEqual(BuildingUpgradeResult.SpendFailed, BuildingUpgrades.TryUpgradeToMax(b, type));
            }
            finally
            {
                BuildingPlacement.Changed -= OnChanged;
            }

            AssertNotBuilt(b, type, "after the failed MAX");
            Assert.AreEqual(2, changedEvents, "placed, then removed again (listeners see the slot empty)");
            Assert.AreEqual(gold, Bal(G));
            Assert.AreEqual(economy, Bal(E));
        }

        [Test]
        public void MaxFactory_SpendFailure_RestoresL1Model()
        {
            BaseController home = NewHomeBase();
            BuildingInstance l1 = BuildingUpgrades.FindModel(home, Factory);
            BuildingUpgrades.MaxSpendFaultForTests = E;
            Assert.AreEqual(BuildingUpgradeResult.SpendFailed, BuildingUpgrades.TryUpgradeToMax(home, Factory));
            Assert.AreSame(l1, BuildingUpgrades.FindModel(home, Factory));
            AssertModelAt(home, Factory, 1, "after the failed MAX Factory");
        }

        [Test]
        public void SlotHeldByAnotherType_IsRefused_NothingChanged()
        {
            BaseController b = NewBase("BASE_TANK_001");
            BuildingSlot factorySlot = BuildingUpgrades.FindSlot(b, Factory);
            BuildingInstance factory = factorySlot.Occupant;
            Assert.IsFalse(BuildingUpgrades.TryBeginSetModel(factorySlot, Military, Def(Military), 2, out _, out string error));
            StringAssert.Contains("holds a", error);
            Assert.AreSame(factory, factorySlot.Occupant);
        }

        // ------------------------------------------------------------ 5-6. all nine variants: positioning, grounding, no duplicates

        [Test]
        public void AllNineVariants_EveryLevel_GroundedInsideItsSlotFootprint_NoDuplicates(
            [ValueSource(nameof(Foundations))] string foundation)
        {
            BaseController b = NewBase("BASE_" + foundation.Replace(' ', '_').ToUpperInvariant(), foundation);
            var report = new List<string>();
            foreach (BuildingType type in BuildingUpgradeRules.UpgradableTypes)
            {
                BuildingSlot slot = BuildingUpgrades.FindSlot(b, type);
                Assert.IsNotNull(slot, $"{foundation}: {type} slot");
                if (type == Factory)
                {
                    AssertGroundedInFootprint(slot, $"{foundation} {type} L1", report);
                    for (int level = 2; level <= BuildingUpgradeRules.FactoryMaxLevel; level++)
                    {
                        Assert.IsTrue(BuildingUpgrades.TryBeginSetModel(slot, type, Def(type), level, out BuildingUpgrades.PendingReplacement p, out string error), error);
                        p.Commit();
                        AssertModelAt(b, type, level, $"{foundation} {type} L{level}");
                        AssertGroundedInFootprint(slot, $"{foundation} {type} L{level}", report);
                    }

                    continue;
                }

                // L1 is not built; the L1 model is still verified in the slot (it is a registered model).
                Assert.IsNotNull(BuildingPlacement.Place(slot, Def(type), 1));
                AssertGroundedInFootprint(slot, $"{foundation} {type} L1", report);
                BuildingPlacement.Remove(slot);
                for (int level = 2; level <= BuildingUpgradeRules.MaxLevel(type); level++)
                {
                    Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(b, type, level - 1), $"{foundation} {type} L{level}");
                    AssertModelAt(b, type, level, $"{foundation} {type} L{level}");
                    AssertGroundedInFootprint(slot, $"{foundation} {type} L{level}", report);
                }
            }

            BaseBuildingState state = b.GetComponent<BaseBuildingState>();
            Assert.AreEqual(2, state.CountOf(BuildingType.Flak), "Flaks untouched");
            foreach (BuildingType type in BuildingUpgradeRules.UpgradableTypes) Assert.AreEqual(1, state.CountOf(type), type + " exactly once");
            TestContext.WriteLine(string.Join("\n", report));
        }

        // ------------------------------------------------------------ 7. Home Base and other player-owned bases

        [Test]
        public void HomeBase_And_CapturedBase_GetModels_NeutralDoesNot()
        {
            BaseController home = NewHomeBase();
            BaseController neutral = NewBase("BASE_TANK_101", owner: BaseController.NeutralOwnerId);
            foreach (BuildingType type in GoldBuildings)
            {
                Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(home, type));
                AssertModelAt(home, type, 2, "Home Base " + type);
                Assert.AreEqual(BuildingUpgradeResult.NotOwned, BuildingUpgrades.TryUpgrade(neutral, type));
                AssertNotBuilt(neutral, type, "neutral " + type);
            }

            Assert.IsTrue(DebugOwnership.TryAssignToPlayer(neutral, out _));
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgradeToMax(neutral, Military));
            AssertModelAt(neutral, Military, 10, "captured base MAX Military Central");
            Assert.IsTrue(DebugOwnership.TryReturnToNeutral(neutral, out _));
            AssertModelAt(neutral, Military, 10, "the building stays when the base is lost");
            Assert.IsTrue(PlayerHomeBase.IsHomeBase(home), "Home Base designation untouched");
        }
    }
}
