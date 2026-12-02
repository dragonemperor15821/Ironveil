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
    /// Row 2 Boxes 4-6, Checkpoint 5: the paired wall installations' economy and purchases (Jammer Tower / Sight Tower: 39 Gold
    /// to build the pair, 99 Gold to upgrade it, max L2; Detector: ONE level for 99 Gold, built with the existing L2 Detector
    /// model, never upgraded). Both installations are always built / upgraded
    /// together with ONE charge, atomically (second-side failure rolls both back and refunds), PairMismatch blocks, the Air
    /// Jammer / Detector stand on the approved plinth (never duplicated, cleaned up on failure), Ground / Heli never get one,
    /// and Row 2 Boxes 1-3 plus every single-slot building keep their exact behaviour. Real foundations, project ledger.
    /// </summary>
    public class WallInstallationPurchaseTests
    {
        private const string ConfigPath = "Assets/Data/Economy/HomeBaseResourceConfig.asset";
        private static readonly ResourceType G = ResourceType.Gold;
        private static readonly BuildingType Jammer = BuildingType.JammerTower, Sight = BuildingType.SightTower, Detector = BuildingType.Detector;
        private static readonly BuildingType[] Installations = { BuildingType.JammerTower, BuildingType.SightTower, BuildingType.Detector };
        /// <summary>The two-level installations (39 / 99 Gold, max L2).</summary>
        private static readonly BuildingType[] TwoLevel = { BuildingType.JammerTower, BuildingType.SightTower };
        private const string DetectorPrefabPath = "Assets/Prefabs/Buildings/Level 2/Level 2 Detector.prefab";
        private const string DetectorL1PrefabPath = "Assets/Prefabs/Buildings/Level 1/Level 1 Detector.prefab";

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
            BuildingUpgrades.PairSlotFaultIndexForTests = -1;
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
            BuildingUpgrades.PairSlotFaultIndexForTests = -1;
            if (PlayerHomeBase.HasHomeBase) PlayerHomeBase.Release(PlayerHomeBase.Current);
            ResourceStorageExpansion.Detach();
            foreach (ResourceManager m in Object.FindObjectsByType<ResourceManager>(FindObjectsInactive.Include)) _created.Add(m.gameObject);
            foreach (BuildingInstance b in Object.FindObjectsByType<BuildingInstance>(FindObjectsInactive.Include))
                if (b.transform.parent == null) _created.Add(b.gameObject);
            foreach (MeshFilter mf in Object.FindObjectsByType<MeshFilter>(FindObjectsInactive.Include))
                if (mf.transform.parent == null && mf.name == WallInstallationPlinth.ObjectName) _created.Add(mf.gameObject);
            foreach (Object o in _created) if (o != null) Object.DestroyImmediate(o);
            _created.Clear();
        }

        // ------------------------------------------------------------ helpers

        private BaseController NewBase(string id, string foundation = "Tank Foundation", string owner = BaseController.PlayerOwnerId)
        {
            GameObject root = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>($"Assets/Prefabs/BaseFoundations/{foundation}.prefab"));
            _created.Add(root);
            root.transform.position = new Vector3(80f * _nextX++, 0f, 0f);
            root.transform.localScale = Vector3.one * 6.5f;
            BaseController c = root.AddComponent<BaseController>();
            c.InitializeIdentity(id, foundation);
            Assert.AreEqual(BaseConstruction.InitResult.Initialised, BaseConstruction.InitialiseBase(c, _settings, null, out string e), e);
            if (owner != null) c.SetOwner(owner);
            return c;
        }

        private BuildingDefinition Def(BuildingType t) => _settings.BuildingCatalog.Get(t);
        private long Bal(ResourceType r) { Assert.IsTrue(_resources.TryGetBalance(r, out long v)); return v; }

        private void SetGold(long amount)
        {
            long now = Bal(G);
            if (now > amount) Assert.IsTrue(_resources.TrySpend(G, now - amount));
            else if (now < amount) Assert.IsTrue(_resources.Ledger.TryAdd(G, amount - now));
        }

        private static List<BuildingSlot> Slots(BaseController b, BuildingType t) => BuildingUpgrades.FindSlots(b, t);

        private static int Plinths(BuildingSlot slot) =>
            slot.transform.Cast<Transform>().Count(c => c.name == WallInstallationPlinth.ObjectName);

        private static int AllPlinths(BaseController b) =>
            b.GetComponentsInChildren<MeshFilter>(true).Count(m => m.name == WallInstallationPlinth.ObjectName);

        private static int Models(BaseController b, BuildingType t) =>
            b.GetComponentsInChildren<BuildingInstance>(true).Count(i => i.Type == t);

        private void AssertPair(BaseController b, BuildingType t, int level, string what)
        {
            List<BuildingSlot> slots = Slots(b, t);
            Assert.AreEqual(2, slots.Count, what);
            Assert.AreEqual(WallInstallationLayout.SlotId(t, true), slots[0].SlotId, what);
            Assert.AreEqual(WallInstallationLayout.SlotId(t, false), slots[1].SlotId, what);
            Assert.AreEqual(level, BuildingUpgrades.CurrentLevel(b, t), what);
            Assert.IsTrue(BuildingUpgrades.TryGetPairLevel(b, t, out int pairLevel) && pairLevel == level, what + ": consistent pair");
            Assert.IsTrue(BuildingUpgrades.IsModelInSync(b, t), what + ": in sync");
            Assert.AreEqual(level == 0 ? 0 : 2, Models(b, t), what + ": model count");
            foreach (BuildingSlot s in slots)
            {
                Assert.AreEqual(level > 0, s.IsOccupied, $"{what} {s.SlotId} occupied");
                if (level == 0) continue;
                Assert.AreEqual(level, s.Occupant.BuildingLevel, $"{what} {s.SlotId} level");
                Assert.AreEqual(Def(t).GetPrefab(level).name, s.Occupant.name, $"{what} {s.SlotId} model");
                Assert.IsTrue(s.Occupant.gameObject.activeSelf);
                float rel = s.Occupant.transform.lossyScale.x / b.transform.lossyScale.x;
                Assert.AreEqual(s.InstanceScale, rel, 1e-6f, $"{what} {s.SlotId}: scale relative to the base root = the wall slot's scale");
            }
        }

        private WallInstallationLayout.Position Position(BaseController b, BuildingSlot s)
        {
            Assert.IsTrue(BuildingUpgrades.TryGetWallPosition(b, s, out WallInstallationLayout.Position p), s.SlotId);
            return p;
        }

        // ------------------------------------------------------------ rules and data

        [Test]
        public void Rules_JammerSight_ExactGoldCosts_39_99_MaxLevel2_Paired_NoMax()
        {
            CollectionAssert.AreEqual(Installations, BuildingUpgradeRules.Row2InstallationTypes.ToArray(), "Row 2 Box 4..6 order");
            foreach (BuildingType t in TwoLevel)
            {
                Assert.IsFalse(BuildingUpgradeRules.IsSingleLevel(t));
                Assert.IsTrue(BuildingUpgradeRules.IsPairedInstallation(t));
                Assert.IsTrue(BuildingUpgradeRules.IsUpgradable(t));
                Assert.IsFalse(BuildingUpgradeRules.IsConstructible(t), "not a Row 2 Box 1-3 building (no free construction)");
                Assert.AreEqual(2, BuildingUpgradeRules.SlotsPerBase(t));
                Assert.AreEqual(2, BuildingUpgradeRules.MaxLevel(t));
                Assert.AreEqual(0, BuildingUpgradeRules.StartingLevelOf(t));
                Assert.AreEqual(1, BuildingUpgradeRules.NextLevel(t, 0));
                Assert.AreEqual(2, BuildingUpgradeRules.NextLevel(t, 1));
                Assert.AreEqual(0, BuildingUpgradeRules.NextLevel(t, 2), "never above L2");
                Assert.IsTrue(BuildingUpgradeRules.TryGetUpgradeCost(t, 0, out BuildingUpgradeCost toL1));
                Assert.IsTrue(BuildingUpgradeRules.TryGetUpgradeCost(t, 1, out BuildingUpgradeCost toL2));
                Assert.IsTrue(toL1.IsGoldOnly && toL1.gold == 39, t + " L0 -> L1 = 39 Gold");
                Assert.IsTrue(toL2.IsGoldOnly && toL2.gold == 99, t + " L1 -> L2 = 99 Gold");
                Assert.IsFalse(BuildingUpgradeRules.TryGetUpgradeCost(t, 2, out _), "no price at the maximum");
                Assert.IsFalse(BuildingUpgradeRules.HasMaxUpgrade(t));
                Assert.IsFalse(BuildingUpgradeRules.TryGetRow2Cost(t, 0, out _), "the Row 2 Box 1-3 table does not apply");
            }

            foreach (BuildingType t in new[] { BuildingType.FactoryRefinery, BuildingType.Flak, BuildingType.MilitaryOffice })
                Assert.AreEqual(1, BuildingUpgradeRules.SlotsPerBase(t));
            Assert.AreEqual(19, (int)BuildingUpgradeResult.PairMismatch, "PairMismatch appended after every existing result");
        }

        [Test]
        public void Rules_Detector_SingleLevel_99Gold_NoUpgrade()
        {
            BuildingType t = Detector;
            Assert.IsTrue(BuildingUpgradeRules.IsPairedInstallation(t));
            Assert.IsTrue(BuildingUpgradeRules.IsUpgradable(t), "purchasable (built from level 0)");
            Assert.IsFalse(BuildingUpgradeRules.IsConstructible(t));
            Assert.IsTrue(BuildingUpgradeRules.IsSingleLevel(t));
            Assert.AreEqual(2, BuildingUpgradeRules.SlotsPerBase(t), "two installations");
            Assert.AreEqual(1, BuildingUpgradeRules.MaxLevel(t), "one purchasable level");
            Assert.AreEqual(1, BuildingUpgradeRules.DetectorMaxLevel);
            Assert.AreEqual(99, BuildingUpgradeRules.DetectorGoldToBuild);
            Assert.AreEqual(0, BuildingUpgradeRules.StartingLevelOf(t));
            Assert.AreEqual(1, BuildingUpgradeRules.NextLevel(t, 0));
            Assert.AreEqual(0, BuildingUpgradeRules.NextLevel(t, 1), "no upgrade after construction");
            Assert.IsTrue(BuildingUpgradeRules.TryGetUpgradeCost(t, 0, out BuildingUpgradeCost build));
            Assert.IsTrue(build.IsGoldOnly && build.gold == 99, "build = 99 Gold");
            Assert.IsFalse(BuildingUpgradeRules.TryGetUpgradeCost(t, 1, out _), "no price once built");
            Assert.IsFalse(BuildingUpgradeRules.TryGetInstallationCost(t, 1, out _));
            Assert.IsFalse(BuildingUpgradeRules.TryGetUpgradeCost(t, 2, out _));
            Assert.IsFalse(BuildingUpgradeRules.IsValidLevel(t, 2));
            Assert.AreEqual(1, BuildingUpgradeRules.Sanitize(t, 2), "a stray L2 reads as the single level");
            Assert.IsFalse(BuildingUpgradeRules.HasMaxUpgrade(t));

            // Every other building keeps more than one level.
            foreach (BuildingType other in System.Enum.GetValues(typeof(BuildingType)).Cast<BuildingType>().Where(x => x != Detector))
                Assert.IsFalse(BuildingUpgradeRules.IsSingleLevel(other), other.ToString());
        }

        [Test]
        public void Row2Boxes1to3_RulesAndCosts_Unchanged()
        {
            CollectionAssert.AreEqual(new[] { BuildingType.MilitaryOffice, BuildingType.GroupExtension, BuildingType.ResourceOptimiser },
                BuildingUpgradeRules.Row2Types.ToArray());
            var expected = new Dictionary<BuildingType, long[]>
            {
                { BuildingType.ResourceOptimiser, new long[] { 0, 23, 41 } },
                { BuildingType.MilitaryOffice, new long[] { 0, 31, 55 } },
                { BuildingType.GroupExtension, new long[] { 0, 39, 69 } },
            };
            foreach (var kv in expected)
            {
                Assert.IsTrue(BuildingUpgradeRules.IsConstructible(kv.Key));
                Assert.IsFalse(BuildingUpgradeRules.IsPairedInstallation(kv.Key));
                Assert.AreEqual(3, BuildingUpgradeRules.MaxLevel(kv.Key));
                for (int lv = 0; lv < 3; lv++)
                {
                    Assert.IsTrue(BuildingUpgradeRules.TryGetUpgradeCost(kv.Key, lv, out BuildingUpgradeCost c));
                    Assert.AreEqual(kv.Value[lv], c.gold, $"{kv.Key} L{lv}");
                }
            }

            Assert.AreEqual(5, BuildingUpgradeRules.MilitaryCentralGoldPerUpgrade);
            Assert.AreEqual(5, BuildingUpgradeRules.PowerPlantGoldPerUpgrade);
            Assert.AreEqual(7, BuildingUpgradeRules.BaseCommandGoldPerUpgrade);
        }

        [Test]
        public void Definitions_JammerSightL1L2_DetectorSingleL2_Scales_TypesRegisteredInTheCatalog()
        {
            Assert.AreEqual(12, _settings.BuildingCatalog.Definitions.Count, "8 + 3 wall installations + the Repair Crane (Row 2 Box 7)");
            Assert.IsNotNull(_settings.WallInstallationLayout, "ConstructionSettings references the frozen layout");
            string[] names = { "Jammer Tower", "Sight Tower", "Detector" };
            for (int i = 0; i < 2; i++)
            {
                BuildingDefinition d = Def(Installations[i]);
                Assert.IsNotNull(d, Installations[i].ToString());
                Assert.AreEqual(Installations[i], d.Type);
                Assert.AreEqual(names[i], d.DisplayName);
                Assert.AreEqual(0.05f, d.InstanceScale, 0f);
                Assert.AreEqual(2, d.MaxCount, "two installations per base");
                Assert.AreEqual(2, d.HighestAvailableLevel);
                for (int lv = 1; lv <= 2; lv++)
                {
                    GameObject prefab = d.GetPrefab(lv);
                    Assert.AreEqual($"Assets/Prefabs/Buildings/Level {lv}/Level {lv} {names[i]}.prefab", AssetDatabase.GetAssetPath(prefab));
                    Assert.AreEqual(0f, d.GetFacingYawOffset(lv));
                    Assert.AreEqual(1f, d.GetVisualScale(lv));
                    Assert.AreEqual(Vector3.one, prefab.transform.localScale);
                    Assert.AreEqual(Quaternion.identity, prefab.transform.localRotation);
                    Assert.IsNotNull(prefab.GetComponent<InstallationAnimator>());
                }
            }

            // Detector: ONE level whose model is the existing Level 2 Detector prefab.
            BuildingDefinition det = Def(Detector);
            Assert.AreEqual("Detector", det.DisplayName);
            Assert.AreEqual(0.05f, det.InstanceScale, 0f);
            Assert.AreEqual(2, det.MaxCount, "two installations per base");
            Assert.AreEqual(1, det.Levels.Count);
            Assert.AreEqual(1, det.HighestAvailableLevel);
            GameObject only = det.GetPrefab(1);
            Assert.AreEqual(DetectorPrefabPath, AssetDatabase.GetAssetPath(only));
            Assert.IsNull(det.GetPrefab(2), "no second level");
            Assert.AreEqual(0f, det.GetFacingYawOffset(1));
            Assert.AreEqual(1f, det.GetVisualScale(1));
            Assert.AreEqual(Vector3.one, only.transform.localScale);
            Assert.AreEqual(Quaternion.identity, only.transform.localRotation);
            Assert.IsNotNull(only.GetComponent<InstallationAnimator>());
        }

        [Test]
        public void Detector_NoL1ModelOrArtwork_ReferencedByTheRuntimeData()
        {
            // The runtime purchase path takes models only from the catalog's definition (BuildingDefinition.GetPrefab) and
            // artwork only from the menu config: neither depends on the L1 Detector prefab or image any more.
            BuildingDefinition d = Def(Detector);
            Assert.IsFalse(d.Levels.Any(l => AssetDatabase.GetAssetPath(l.prefab) == DetectorL1PrefabPath), "definition");
            var roots = new[]
            {
                AssetDatabase.GetAssetPath(_settings), AssetDatabase.GetAssetPath(_settings.BuildingCatalog), AssetDatabase.GetAssetPath(d),
                "Assets/UI/Resources/IronveilDetectorUpgradeOption.asset",
            };
            string[] deps = AssetDatabase.GetDependencies(roots, true);
            CollectionAssert.Contains(deps, DetectorPrefabPath, "the L2 Detector model is the dependency");
            CollectionAssert.DoesNotContain(deps, DetectorL1PrefabPath, "no L1 Detector prefab dependency");
            CollectionAssert.DoesNotContain(deps, "Assets/IRONVEIL/UI/Detector/Level 1 Detector.png", "no L1 Detector artwork dependency");
            Assert.IsFalse(deps.Any(p => p.Contains("Level 1 Detector")), "nothing from the L1 Detector import");

            // A real purchase places only L2 Detector models.
            BaseController b = NewBase("BASE_TANK_505");
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(b, Detector));
            Assert.IsFalse(b.GetComponentsInChildren<Transform>(true).Any(x => x.name.Contains("Level 1 Detector")), "no L1 Detector object");
        }

        // ------------------------------------------------------------ purchases

        [Test]
        public void BuildAndUpgrade_BothInstallationsTogether_OneChargeEach_Ground()
        {
            BaseController b = NewBase("BASE_TANK_501");
            foreach (BuildingType t in TwoLevel)
            {
                AssertPair(b, t, 0, t + " not built");
                BuildingUpgradeQuote q = BuildingUpgrades.Evaluate(b, t);
                Assert.AreEqual(BuildingUpgradeResult.Available, q.status);
                Assert.AreEqual(0, q.currentLevel); Assert.AreEqual(1, q.nextLevel); Assert.AreEqual(2, q.maxLevel);
                Assert.AreEqual(39, q.cost.gold);
                Assert.IsFalse(q.hasModel);

                long before = Bal(G);
                Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(b, t));
                Assert.AreEqual(before - 39, Bal(G), t + ": 39 Gold charged once for the pair");
                AssertPair(b, t, 1, t + " built");
                Assert.AreEqual(99, BuildingUpgrades.Evaluate(b, t).cost.gold);
                Assert.IsTrue(BuildingUpgrades.Evaluate(b, t).hasModel);

                before = Bal(G);
                Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(b, t));
                Assert.AreEqual(before - 99, Bal(G), t + ": 99 Gold charged once for the pair");
                AssertPair(b, t, 2, t + " upgraded");

                before = Bal(G);
                Assert.AreEqual(BuildingUpgradeResult.AtMaximumLevel, BuildingUpgrades.Evaluate(b, t).status);
                Assert.AreEqual(BuildingUpgradeResult.AtMaximumLevel, BuildingUpgrades.TryUpgrade(b, t));
                Assert.AreEqual(before, Bal(G), "nothing charged at the maximum");
                AssertPair(b, t, 2, t + " still L2");
                Assert.AreEqual(BuildingUpgradeResult.NotUpgradable, BuildingUpgrades.EvaluateMax(b, t).status, "no MAX option");
            }

            Assert.AreEqual(10_000 - 2 * (39 + 99), Bal(G), "Jammer + Sight built and upgraded: exactly 2 x 138 Gold");
            Assert.AreEqual(0, AllPlinths(b), "no plinth on a Ground base");
        }

        [TestCase("Tank Foundation")]
        [TestCase("Air Foundation")]
        public void Detector_BuiltDirectly_99GoldOnce_BothSidesL2Model_NoUpgrade(string foundation)
        {
            BaseController b = NewBase("BASE_DET_" + foundation.GetHashCode(), foundation);
            AssertPair(b, Detector, 0, "not built");
            BuildingUpgradeQuote q = BuildingUpgrades.Evaluate(b, Detector);
            Assert.AreEqual(BuildingUpgradeResult.Available, q.status);
            Assert.AreEqual(0, q.currentLevel); Assert.AreEqual(1, q.nextLevel); Assert.AreEqual(1, q.maxLevel);
            Assert.AreEqual(99, q.cost.gold);
            Assert.IsTrue(q.cost.IsGoldOnly);

            int spends = 0;
            long spentAmount = 0;
            void Count(ResourceChange c)
            {
                if (c.Resource != G || c.Delta >= 0) return;
                spends++;
                spentAmount -= c.Delta;
            }

            long before = Bal(G);
            _resources.Ledger.Changed += Count;
            try
            {
                Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(b, Detector));
                // Further purchases (double click, another click later) are refused and charge nothing.
                Assert.AreEqual(BuildingUpgradeResult.AtMaximumLevel, BuildingUpgrades.TryUpgrade(b, Detector));
                Assert.AreEqual(BuildingUpgradeResult.AtMaximumLevel, BuildingUpgrades.TryUpgrade(b, Detector, 1));
            }
            finally
            {
                _resources.Ledger.Changed -= Count;
            }

            Assert.AreEqual(1, spends, "one Gold spend for both installations");
            Assert.AreEqual(99, spentAmount);
            Assert.AreEqual(before - 99, Bal(G), "exactly 99 Gold, once");
            AssertPair(b, Detector, 1, "built");
            foreach (BuildingSlot s in Slots(b, Detector))
            {
                Assert.AreEqual("Level 2 Detector", s.Occupant.name, s.SlotId + ": the existing L2 model");
                Assert.AreEqual(DetectorPrefabPath, AssetDatabase.GetAssetPath(s.Occupant.Definition.GetPrefab(s.Occupant.BuildingLevel)));
                Assert.IsNotNull(s.Occupant.GetComponentInChildren<InstallationAnimator>(true), "dish animator kept");
            }

            BuildingUpgradeQuote after = BuildingUpgrades.Evaluate(b, Detector);
            Assert.AreEqual(BuildingUpgradeResult.AtMaximumLevel, after.status);
            Assert.AreEqual(0, after.nextLevel);
            Assert.IsTrue(after.hasModel);
            Assert.AreEqual(BuildingUpgradeResult.NotUpgradable, BuildingUpgrades.EvaluateMax(b, Detector).status, "no MAX option");
            Assert.AreEqual(2, Models(b, Detector), "still exactly two installations");
        }

        [Test]
        public void OneSpendPerPair_LedgerSeesASingleTransaction()
        {
            BaseController b = NewBase("BASE_TANK_502");
            int spends = 0;
            long spentAmount = 0;
            long last = Bal(G);
            void Count(ResourceChange c)
            {
                if (c.Resource != G || c.Delta >= 0) return;
                spends++;
                spentAmount -= c.Delta;
            }

            _resources.Ledger.Changed += Count;
            try
            {
                Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(b, Jammer));
                Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(b, Jammer));
                Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(b, Detector));
            }
            finally
            {
                _resources.Ledger.Changed -= Count;
            }

            Assert.AreEqual(3, spends, "one Gold spend per purchase (not one per installation)");
            Assert.AreEqual(39 + 99 + 99, spentAmount);
            Assert.AreEqual(last - 237, Bal(G));
        }

        [TestCase("Tank Foundation")]
        [TestCase("Naval Foundation")]
        [TestCase("Heli Foundation")]
        [TestCase("Heli Rail Foundation")]
        public void GroundAndHeli_NeverReceiveAPlinth(string foundation)
        {
            BaseController b = NewBase("BASE_GH_" + foundation.GetHashCode(), foundation);
            foreach (BuildingType t in Installations)
            {
                foreach (BuildingSlot s in Slots(b, t)) Assert.IsFalse(Position(b, s).HasPlinth, s.SlotId);
                int max = BuildingUpgradeRules.MaxLevel(t);
                for (int i = 0; i < max; i++) Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(b, t));
                AssertPair(b, t, max, foundation + " " + t);
            }

            Assert.AreEqual(0, AllPlinths(b), foundation + ": no plinth anywhere");
        }

        [TestCase("Air Foundation")]
        [TestCase("Air Naval Foundation")]
        [TestCase("Air Rail Foundation")]
        public void Air_JammerAndDetector_GetThePlinth_SightDoesNot_PersistsAcrossUpgrade(string foundation)
        {
            BaseController b = NewBase("BASE_AIR_" + foundation.GetHashCode(), foundation);
            Material wall = WallInstallationPlinth.FindWallMaterial(b.transform);
            foreach (BuildingType t in Installations)
            {
                bool expectPlinth = t != Sight;
                Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(b, t));
                AssertPair(b, t, 1, foundation + " " + t + " L1");
                var plinthsAtL1 = new List<GameObject>();
                foreach (BuildingSlot s in Slots(b, t))
                {
                    WallInstallationLayout.Position p = Position(b, s);
                    Assert.AreEqual(expectPlinth, p.HasPlinth, s.SlotId);
                    Assert.AreEqual(expectPlinth ? 1 : 0, Plinths(s), s.SlotId + " plinth count");
                    if (!expectPlinth) continue;
                    GameObject plinth = WallInstallationPlinth.Find(s);
                    Assert.AreEqual(0.022f, p.plinthDepth, 0f);
                    Assert.AreEqual(Vector3.zero, plinth.transform.localPosition);
                    Assert.AreEqual(Quaternion.identity, plinth.transform.localRotation);
                    Assert.AreEqual(Vector3.one, plinth.transform.localScale);
                    Bounds mb = plinth.GetComponent<MeshFilter>().sharedMesh.bounds;
                    Assert.AreEqual(0f, mb.max.y, 1e-6f, "plinth top at the model's feet (slot origin)");
                    Assert.AreEqual(-(p.plinthHeight + WallInstallationPlinth.Embed), mb.min.y, 1e-6f);
                    Assert.AreEqual(p.plinthTopSize.x, mb.size.x, 1e-5f);
                    Assert.AreEqual(p.plinthTopSize.y, mb.size.z, 1e-5f);
                    Assert.AreSame(wall, plinth.GetComponent<MeshRenderer>().sharedMaterial, "the foundation's wall material");
                    Assert.AreEqual(Vector3.zero, s.Occupant.transform.localPosition, "the model stands on the plinth top");
                    plinthsAtL1.Add(plinth);
                }

                if (BuildingUpgradeRules.IsSingleLevel(t))
                {
                    Assert.AreEqual(BuildingUpgradeResult.AtMaximumLevel, BuildingUpgrades.TryUpgrade(b, t), "Detector: no upgrade");
                    foreach (BuildingSlot s in Slots(b, t)) Assert.AreEqual(1, Plinths(s), "plinth kept, not duplicated");
                    continue;
                }

                Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(b, t));
                AssertPair(b, t, 2, foundation + " " + t + " L2");
                List<BuildingSlot> slots = Slots(b, t);
                for (int i = 0; i < plinthsAtL1.Count; i++)
                {
                    Assert.AreEqual(1, Plinths(slots[i]), "upgrade does not duplicate the plinth");
                    Assert.AreSame(plinthsAtL1[i], WallInstallationPlinth.Find(slots[i]), "the same plinth stays under the replaced model");
                    Assert.AreEqual(Vector3.zero, plinthsAtL1[i].transform.localPosition);
                }
            }

            Assert.AreEqual(4, AllPlinths(b), "Air: 2 Jammer + 2 Detector plinths");
        }

        [TestCase(1)]
        [TestCase(0)]
        public void SlotFailure_RollsBackBothSides_RefundsEverything_CleansUpPlinths(int failingSlot)
        {
            BaseController b = NewBase("BASE_AIR_510", "Air Foundation");
            long gold = Bal(G);

            // Detector build (its only level, 99 Gold): the right side and its plinth are made first when the left side fails.
            BuildingUpgrades.PairSlotFaultIndexForTests = failingSlot;
            Assert.AreEqual(99, BuildingUpgrades.Evaluate(b, Detector).cost.gold);
            Assert.AreEqual(BuildingUpgradeResult.ReplacementFailed, BuildingUpgrades.TryUpgrade(b, Detector));
            Assert.AreEqual(gold, Bal(G), "full 99 Gold refund");
            AssertPair(b, Detector, 0, "rolled back to not built");
            Assert.AreEqual(0, AllPlinths(b), "the temporary plinth was removed");
            Assert.IsFalse(BuildingUpgrades.IsUpgrading(b));
            Assert.AreEqual(-1, BuildingUpgrades.PairSlotFaultIndexForTests, "hook consumed");
            Assert.IsFalse(BuildingUpgrades.ReplacementFaultForTests);

            Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(b, Detector), "a clean retry succeeds");
            Assert.AreEqual(gold - 99, Bal(G), "the retry charges 99 Gold once");
            AssertPair(b, Detector, 1, "built");
            Assert.AreEqual(2, AllPlinths(b));

            // Jammer upgrade (L1 -> L2): both L1 models are restored, the existing plinths stay exactly as they were.
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(b, Jammer));
            AssertPair(b, Jammer, 1, "Jammer built");
            List<GameObject> plinths = Slots(b, Jammer).Select(WallInstallationPlinth.Find).ToList();
            List<BuildingInstance> models = Slots(b, Jammer).Select(s => s.Occupant).ToList();
            gold = Bal(G);
            BuildingUpgrades.PairSlotFaultIndexForTests = failingSlot;
            Assert.AreEqual(BuildingUpgradeResult.ReplacementFailed, BuildingUpgrades.TryUpgrade(b, Jammer));
            Assert.AreEqual(gold, Bal(G), "full refund");
            AssertPair(b, Jammer, 1, "rolled back to L1");
            CollectionAssert.AreEqual(models, Slots(b, Jammer).Select(s => s.Occupant).ToList(), "the original L1 models are back");
            CollectionAssert.AreEqual(plinths, Slots(b, Jammer).Select(WallInstallationPlinth.Find).ToList(), "plinths untouched");
            Assert.AreEqual(4, AllPlinths(b), "2 Detector + 2 Jammer plinths");
            AssertPair(b, Detector, 1, "Detector unaffected");
        }

        [Test]
        public void PairMismatch_OneSideMissing_OrLevelsDiffer_BlocksAndChargesNothing()
        {
            BaseController b = NewBase("BASE_TANK_520");
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(b, Jammer));
            List<BuildingSlot> slots = Slots(b, Jammer);

            // Left installation removed (destroyed): the pair is inconsistent.
            BuildingPlacement.Remove(slots[1]);
            long gold = Bal(G);
            Assert.IsFalse(BuildingUpgrades.TryGetPairLevel(b, Jammer, out int lower));
            Assert.AreEqual(0, lower, "the lower side");
            Assert.AreEqual(0, BuildingUpgrades.CurrentLevel(b, Jammer));
            Assert.AreEqual(BuildingUpgradeResult.PairMismatch, BuildingUpgrades.Evaluate(b, Jammer).status);
            Assert.AreEqual(BuildingUpgradeResult.PairMismatch, BuildingUpgrades.TryUpgrade(b, Jammer));
            Assert.AreEqual(gold, Bal(G));
            Assert.IsFalse(BuildingUpgrades.IsModelInSync(b, Jammer));
            Assert.IsTrue(slots[0].IsOccupied && !slots[1].IsOccupied, "nothing was placed or removed");

            // Levels differ: right L2, left L1.
            Assert.IsNotNull(BuildingPlacement.Place(slots[1], Def(Jammer), 1));
            AssertPair(b, Jammer, 1, "consistent again");
            Assert.IsTrue(BuildingUpgrades.TryReplaceModel(slots[0], Def(Jammer), 2, out string error), error);
            Assert.AreEqual(BuildingUpgradeResult.PairMismatch, BuildingUpgrades.TryUpgrade(b, Jammer));
            Assert.AreEqual(1, BuildingUpgrades.CurrentLevel(b, Jammer), "the lower side");
            Assert.AreEqual(gold, Bal(G));
            Assert.AreEqual(2, slots[0].Occupant.BuildingLevel);
            Assert.AreEqual(1, slots[1].Occupant.BuildingLevel);
        }

        [Test]
        public void MissingModels_ModelMissing_NothingCharged()
        {
            BaseController b = NewBase("BASE_TANK_530");
            BuildingDefinition onlyL1 = ScriptableObject.CreateInstance<BuildingDefinition>();
            _created.Add(onlyL1);
            onlyL1.EditorInitialize(Sight, "Sight Tower", 0.05f, 2,
                new List<BuildingDefinition.LevelModel> { new BuildingDefinition.LevelModel { level = 1, prefab = Def(Sight).GetPrefab(1) } }, "test");
            long gold = Bal(G);
            Assert.AreEqual(BuildingUpgradeResult.ModelMissing, BuildingUpgrades.TryUpgrade(b, Sight, null, _resources), "no definition");
            Assert.AreEqual(BuildingUpgradeResult.ModelMissing, BuildingUpgrades.TryUpgrade(b, Sight, Def(Jammer), _resources), "another type's definition");
            Assert.AreEqual(gold, Bal(G));
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(b, Sight, onlyL1, _resources), "L1 model present");
            gold = Bal(G);
            Assert.AreEqual(BuildingUpgradeResult.ModelMissing, BuildingUpgrades.Evaluate(b, Sight, onlyL1, _resources).status);
            Assert.AreEqual(BuildingUpgradeResult.ModelMissing, BuildingUpgrades.TryUpgrade(b, Sight, onlyL1, _resources), "no L2 model");
            Assert.AreEqual(gold, Bal(G));
            Assert.AreEqual(1, BuildingUpgrades.CurrentLevel(b, Sight));
        }

        [Test]
        public void MissingSlot_NotInitialised_NothingCharged()
        {
            BaseController b = NewBase("BASE_TANK_540");
            BuildingSlot left = Slots(b, Detector)[1];
            Object.DestroyImmediate(left.gameObject);
            long gold = Bal(G);
            Assert.AreEqual(1, Slots(b, Detector).Count);
            Assert.AreEqual(BuildingUpgradeResult.NotInitialised, BuildingUpgrades.Evaluate(b, Detector).status);
            Assert.AreEqual(BuildingUpgradeResult.NotInitialised, BuildingUpgrades.TryUpgrade(b, Detector));
            Assert.AreEqual(gold, Bal(G));
            Assert.IsFalse(Slots(b, Detector)[0].IsOccupied, "the remaining side was not built alone");
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(b, Jammer), "other pairs unaffected");
        }

        [Test]
        public void InsufficientGold_BuysNothing_ExactPriceSucceeds()
        {
            BaseController b = NewBase("BASE_TANK_550");
            SetGold(38);
            Assert.AreEqual(BuildingUpgradeResult.InsufficientGold, BuildingUpgrades.Evaluate(b, Jammer).status);
            Assert.AreEqual(BuildingUpgradeResult.InsufficientGold, BuildingUpgrades.TryUpgrade(b, Jammer));
            Assert.AreEqual(38, Bal(G));
            AssertPair(b, Jammer, 0, "nothing built");
            SetGold(39);
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(b, Jammer));
            Assert.AreEqual(0, Bal(G));
            SetGold(98);
            Assert.AreEqual(BuildingUpgradeResult.InsufficientGold, BuildingUpgrades.TryUpgrade(b, Jammer));
            Assert.AreEqual(98, Bal(G));
            AssertPair(b, Jammer, 1, "still L1");

            // Detector: 98 Gold is not enough for its 99 Gold build; exactly 99 succeeds.
            Assert.AreEqual(BuildingUpgradeResult.InsufficientGold, BuildingUpgrades.Evaluate(b, Detector).status);
            Assert.AreEqual(BuildingUpgradeResult.InsufficientGold, BuildingUpgrades.TryUpgrade(b, Detector));
            Assert.AreEqual(98, Bal(G));
            AssertPair(b, Detector, 0, "Detector not built");
            SetGold(99);
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(b, Detector));
            Assert.AreEqual(0, Bal(G));
            AssertPair(b, Detector, 1, "Detector built");
        }

        [Test]
        public void NotOwned_AndFallenBase_Blocked()
        {
            BaseController neutral = NewBase("BASE_TANK_560", owner: BaseController.NeutralOwnerId);
            BaseController enemy = NewBase("BASE_TANK_561", owner: "ENEMY_1");
            long gold = Bal(G);
            foreach (BaseController b in new[] { neutral, enemy })
                foreach (BuildingType t in Installations)
                {
                    Assert.AreEqual(BuildingUpgradeResult.NotOwned, BuildingUpgrades.TryUpgrade(b, t), $"{b.OwnerId} {t}");
                    AssertPair(b, t, 0, b.OwnerId);
                }

            Assert.AreEqual(gold, Bal(G));
            BaseController fallen = NewBase("BASE_TANK_562");
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(fallen, Sight));
            gold = Bal(G);
            while (BaseConstruction.TryDemolishFlak(fallen)) { }
            Assert.AreEqual(BuildingUpgradeResult.BaseDestroyed, BuildingUpgrades.Evaluate(fallen, Sight).status);
            Assert.AreEqual(BuildingUpgradeResult.BaseDestroyed, BuildingUpgrades.TryUpgrade(fallen, Sight));
            Assert.AreEqual(BuildingUpgradeResult.BaseDestroyed, BuildingUpgrades.TryUpgrade(fallen, Jammer));
            Assert.AreEqual(gold, Bal(G));
            AssertPair(fallen, Sight, 1, "unchanged");
        }

        [Test]
        public void UpgradeInProgress_ReentrantPurchaseRefused_ExpectedLevelGuard()
        {
            BaseController b = NewBase("BASE_TANK_570");
            BuildingUpgradeResult inner = BuildingUpgradeResult.Available, other = BuildingUpgradeResult.Available;
            void Handler(BaseBuildingLevels l, BuildingType t)
            {
                inner = BuildingUpgrades.TryUpgrade(b, Jammer);
                other = BuildingUpgrades.TryUpgrade(b, BuildingType.MilitaryOffice);
            }

            BaseBuildingLevels.Changed += Handler;
            try
            {
                Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(b, Jammer));
            }
            finally
            {
                BaseBuildingLevels.Changed -= Handler;
            }

            Assert.AreEqual(BuildingUpgradeResult.UpgradeInProgress, inner);
            Assert.AreEqual(BuildingUpgradeResult.UpgradeInProgress, other, "the base-wide flag also guards other buildings");
            Assert.AreEqual(10_000 - 39, Bal(G), "charged once");
            AssertPair(b, Jammer, 1, "one level only");
            Assert.IsFalse(BuildingUpgrades.IsUpgrading(b));

            long gold = Bal(G);
            Assert.AreEqual(BuildingUpgradeResult.LevelChanged, BuildingUpgrades.TryUpgrade(b, Jammer, 2), "stale expected level");
            Assert.AreEqual(gold, Bal(G));
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(b, Jammer, 1));
            AssertPair(b, Jammer, 2, "guarded purchase");
        }

        [Test]
        public void ExistingSingleSlotBuildings_Unchanged_AlongsideInstallations()
        {
            BaseController b = NewBase("BASE_AIR_580", "Air Foundation");
            foreach (BuildingType t in Installations) Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(b, t));
            long gold = Bal(G);

            // Row 2 Boxes 1-3: free construction in their single slot, then the unchanged Gold table.
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(b, BuildingType.MilitaryOffice));
            Assert.AreEqual(gold, Bal(G), "Military Office L1 is still free");
            Assert.AreEqual(31, BuildingUpgrades.Evaluate(b, BuildingType.MilitaryOffice).cost.gold);
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(b, BuildingType.MilitaryOffice));
            Assert.AreEqual(gold - 31, Bal(G));
            Assert.AreEqual(1, b.GetComponent<BaseBuildingState>().Slots.Count(s => s.Accepts(BuildingType.MilitaryOffice)), "one slot");

            // Row 1: Power Plant 5 Gold per upgrade from L1.
            gold = Bal(G);
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(b, BuildingType.PowerPlant));
            Assert.AreEqual(gold - 5, Bal(G));
            Assert.AreEqual(2, BuildingUpgrades.CurrentLevel(b, BuildingType.PowerPlant));

            // Single-slot lookups never see the wall slots.
            foreach (BuildingType t in new[] { BuildingType.MilitaryOffice, BuildingType.PowerPlant, BuildingType.FactoryRefinery })
            {
                Assert.AreEqual(1, BuildingUpgrades.FindSlots(b, t).Count);
                Assert.AreSame(BuildingUpgrades.FindSlot(b, t), BuildingUpgrades.FindSlots(b, t)[0]);
                Assert.IsFalse(WallInstallationLayout.IsWallInstallation(BuildingUpgrades.FindSlot(b, t).AcceptedTypes[0]));
            }

            foreach (BuildingType t in Installations) AssertPair(b, t, 1, t + " unaffected");
            Assert.AreEqual(4, AllPlinths(b));
        }
    }
}
