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
    /// Row 1 Boxes 3-6: BuildingUpgradeRules + BuildingUpgrades + the Factory storage progression
    /// (BaseStorageRules / ResourceStorageExpansion). Bases are temporary instances of the real Tank foundation
    /// initialised through BaseConstruction.InitialiseBase (2 x L1 Flak + L1 Factory / Refinery), with the real
    /// HomeBaseResourceConfig ledger and the storage expansion attached, exactly like the storage tests.
    /// </summary>
    public class BuildingUpgradeTests
    {
        private const string ConfigPath = "Assets/Data/Economy/HomeBaseResourceConfig.asset";
        private static readonly ResourceType C = ResourceType.Concrete, I = ResourceType.Iron, A = ResourceType.Aluminium, F = ResourceType.Fuel, G = ResourceType.Gold;
        private const long HC = 1_300_000, HI = 900_000, HA = 400_000, HF = 100_000;

        private static readonly BuildingType Factory = BuildingType.FactoryRefinery, Military = BuildingType.MilitaryCentral,
            Power = BuildingType.PowerPlant, Command = BuildingType.BaseCommand;

        private readonly List<Object> _created = new List<Object>();
        private ConstructionSettings _settings;
        private HomeBaseResourceConfig _config;
        private ResourceManager _resources;
        private int _nextX;

        [SetUp]
        public void SetUp()
        {
            _settings = Resources.Load<ConstructionSettings>(ConstructionSettings.ResourcePath);
            _config = AssetDatabase.LoadAssetAtPath<HomeBaseResourceConfig>(ConfigPath);
            if (PlayerHomeBase.HasHomeBase) PlayerHomeBase.Release(PlayerHomeBase.Current);
            BuildingUpgrades.ReplacementFaultForTests = false;
            ResourceStorageExpansion.Attach();
            _resources = ResourceManager.GetOrCreate();
            _created.Add(_resources.gameObject);
            Assert.IsTrue(_resources.Initialize(_config), _resources.LastError);
            _nextX = 0;
            _captured = 0;
        }

        [TearDown]
        public void TearDown()
        {
            BuildingUpgrades.ReplacementFaultForTests = false;
            if (PlayerHomeBase.HasHomeBase) PlayerHomeBase.Release(PlayerHomeBase.Current);
            ResourceStorageExpansion.Detach();
            foreach (ResourceManager m in Object.FindObjectsByType<ResourceManager>(FindObjectsInactive.Include)) _created.Add(m.gameObject);
            foreach (BuildingInstance b in Object.FindObjectsByType<BuildingInstance>(FindObjectsInactive.Include))
                if (b.transform.parent == null) _created.Add(b.gameObject);
            foreach (Object o in _created) if (o != null) Object.DestroyImmediate(o);
            _created.Clear();
        }

        // ------------------------------------------------------------ helpers

        /// <summary>A generated base, owned by the player unless <paramref name="owner"/> says otherwise (upgrades need ownership).</summary>
        private BaseController NewBase(string id, string owner = BaseController.PlayerOwnerId)
        {
            GameObject root = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/BaseFoundations/Tank Foundation.prefab"));
            _created.Add(root);
            root.transform.position = new Vector3(80f * _nextX++, 0f, 0f);
            root.transform.localScale = Vector3.one * 6.5f;
            BaseController c = root.AddComponent<BaseController>();
            c.InitializeIdentity(id, "Tank Base");
            Assert.AreEqual(BaseConstruction.InitResult.Initialised, BaseConstruction.InitialiseBase(c, _settings, null, out string e), e);
            if (owner != null) c.SetOwner(owner);
            return c;
        }

        private BaseController NewHomeBase()
        {
            BaseController home = NewBase(PlayerHomeBase.HomeBaseId);
            home.InitializeIdentity(PlayerHomeBase.HomeBaseId, PlayerHomeBase.HomeBaseName);
            home.SetOwner(BaseController.PlayerOwnerId);
            Assert.IsTrue(PlayerHomeBase.TryDesignate(home, out string error), error);
            return home;
        }

        private BaseController NewOwnedBase(string id, int factoryLevel)
        {
            BaseController b = NewBase(id, null);
            if (factoryLevel != 1)
            {
                BuildingSlot slot = BuildingUpgrades.FindSlot(b, Factory);
                BuildingPlacement.Remove(slot);
                Assert.IsNotNull(BuildingPlacement.Place(slot, Def(Factory), factoryLevel));
            }

            b.SetOwner(BaseController.PlayerOwnerId);
            return b;
        }

        private BuildingDefinition Def(BuildingType t) => _settings.BuildingCatalog.Get(t);
        private long Bal(ResourceType r) { Assert.IsTrue(_resources.TryGetBalance(r, out long v)); return v; }
        private long Cap(ResourceType r) { Assert.IsTrue(_resources.TryGetCapacity(r, out long v)); return v; }

        private void Fill(params ResourceType[] types)
        {
            foreach (ResourceType r in types)
            {
                long room = Cap(r) - Bal(r);
                if (room > 0) Assert.IsTrue(_resources.Ledger.TryAdd(r, room), r.ToString());
            }
        }

        private void SetGold(long amount)
        {
            long now = Bal(G);
            if (now > amount) Assert.IsTrue(_resources.TrySpend(G, now - amount));
            else if (now < amount) Assert.IsTrue(_resources.Ledger.TryAdd(G, amount - now));
            Assert.AreEqual(amount, Bal(G));
        }

        private void AssertCaps(long c, long i, long a, long f, string m = "")
        {
            Assert.AreEqual(c, Cap(C), "Concrete " + m);
            Assert.AreEqual(i, Cap(I), "Iron " + m);
            Assert.AreEqual(a, Cap(A), "Aluminium " + m);
            Assert.AreEqual(f, Cap(F), "Fuel " + m);
        }

        private int _captured;

        /// <summary>Climbs the Factory one purchase at a time; whenever a price exceeds the storage, captures one more base
        /// with an L5 Factory / Refinery (the existing per-base storage) - the way a player expands storage.</summary>
        private void UpgradeFactoryTo(BaseController b, int level)
        {
            while (BuildingUpgrades.CurrentLevel(b, Factory) < level)
            {
                Fill(C, I, A, F);
                while (BuildingUpgrades.Evaluate(b, Factory).status == BuildingUpgradeResult.StorageInsufficient)
                {
                    NewOwnedBase($"BASE_TANK_{++_captured:000}", 5);
                    Fill(C, I, A, F);
                }

                Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(b, Factory), "Factory to L" + (BuildingUpgrades.CurrentLevel(b, Factory) + 1));
            }
        }

        // Home-Base-only storage by Home Factory level (verified against HomeBaseResourceConfig + BaseStorageRules).
        private static readonly long[,] HomeOnly =
        {
            { 1_320_000, 911_000, 406_000, 102_000 },
            { 1_330_000, 917_000, 410_000, 103_000 },
            { 1_340_000, 923_000, 414_000, 104_000 },
            { 1_350_000, 929_000, 418_000, 105_000 },
            { 1_380_500, 951_100, 429_500, 111_000 },
        };

        // ------------------------------------------------------------ 1. rules

        [Test]
        public void Rules_MaxLevelsAndGoldPrices()
        {
            Assert.AreEqual(5, BuildingUpgradeRules.MaxLevel(Factory));
            Assert.AreEqual(10, BuildingUpgradeRules.MaxLevel(Military));
            Assert.AreEqual(10, BuildingUpgradeRules.MaxLevel(Power));
            Assert.AreEqual(5, BuildingUpgradeRules.MaxLevel(Command));
            Assert.AreEqual(0, BuildingUpgradeRules.MaxLevel(BuildingType.Flak), "Flak keeps its own rules");
            Assert.IsTrue(BuildingUpgradeRules.IsUpgradable(BuildingType.ResourceOptimiser), "Row 2 (Row2BuildingTests)");
            CollectionAssert.AreEqual(new[] { Factory, Military, Power, Command }, BuildingUpgradeRules.UpgradableTypes.ToArray(), "Box 3..6 order");

            foreach (var (type, gold) in new[] { (Military, 5L), (Power, 5L), (Command, 7L) })
            {
                for (int level = 1; level < BuildingUpgradeRules.MaxLevel(type); level++)
                {
                    Assert.IsTrue(BuildingUpgradeRules.TryGetUpgradeCost(type, level, out BuildingUpgradeCost cost), $"{type} L{level}");
                    Assert.AreEqual(gold, cost.gold, $"{type} L{level} fixed price");
                    Assert.IsTrue(cost.IsGoldOnly);
                    Assert.AreEqual(level + 1, BuildingUpgradeRules.NextLevel(type, level));
                }

                Assert.IsFalse(BuildingUpgradeRules.TryGetUpgradeCost(type, BuildingUpgradeRules.MaxLevel(type), out _), type + " at max");
                Assert.AreEqual(0, BuildingUpgradeRules.NextLevel(type, BuildingUpgradeRules.MaxLevel(type)));
            }
        }

        [Test]
        public void Rules_FactoryCostTable_ApprovedValues_Progressive()
        {
            long[,] expected =
            {
                { 1_250_000, 850_000, 390_000, 98_000 },
                { 1_300_000, 880_000, 400_000, 100_000 },
                { 1_450_000, 1_000_000, 460_000, 120_000 },
                { 1_650_000, 1_150_000, 520_000, 140_000 },
            };
            BuildingUpgradeCost previous = default;
            for (int level = 1; level <= 4; level++)
            {
                Assert.IsTrue(BuildingUpgradeRules.TryGetUpgradeCost(Factory, level, out BuildingUpgradeCost cost));
                Assert.AreEqual(expected[level - 1, 0], cost.concrete, "Concrete L" + level);
                Assert.AreEqual(expected[level - 1, 1], cost.iron, "Iron L" + level);
                Assert.AreEqual(expected[level - 1, 2], cost.aluminium, "Aluminium L" + level);
                Assert.AreEqual(expected[level - 1, 3], cost.fuel, "Fuel L" + level);
                Assert.AreEqual(0, cost.gold, "no Gold");
                Assert.IsFalse(cost.IsGoldOnly);
                Assert.Greater(cost.concrete, previous.concrete); Assert.Greater(cost.iron, previous.iron);
                Assert.Greater(cost.aluminium, previous.aluminium); Assert.Greater(cost.fuel, previous.fuel);
                CollectionAssert.AreEqual(new[] { C, I, A, F }, cost.Amounts().Select(x => x.Key).ToArray());
                previous = cost;
            }

            Assert.IsFalse(BuildingUpgradeRules.TryGetUpgradeCost(Factory, 5, out _));
        }

        [Test]
        public void Definitions_RegisterEveryLevelModel()
        {
            foreach (BuildingType type in BuildingUpgradeRules.UpgradableTypes)
            {
                BuildingDefinition def = Def(type);
                int max = BuildingUpgradeRules.MaxLevel(type);
                CollectionAssert.AreEqual(Enumerable.Range(1, max).ToArray(), def.Levels.Select(l => l.level).ToArray(), type.ToString());
                Assert.AreEqual(max, def.HighestAvailableLevel);
                Assert.AreEqual(max, def.Levels.Select(l => l.prefab).Distinct().Count(), type + ": one distinct model per level");
                foreach (BuildingDefinition.LevelModel lv in def.Levels) Assert.AreEqual(0f, lv.facingYawOffset, $"{type} L{lv.level} facing");
            }
        }

        // ------------------------------------------------------------ 2. starting state

        [Test]
        public void EveryBuilding_StartsAtLevel1()
        {
            BaseController b = NewBase("B1");
            foreach (BuildingType type in BuildingUpgradeRules.UpgradableTypes)
            {
                BuildingUpgradeQuote q = BuildingUpgrades.Evaluate(b, type);
                Assert.AreEqual(1, q.currentLevel, type.ToString());
                Assert.AreEqual(2, q.nextLevel, type.ToString());
                Assert.AreEqual(BuildingUpgradeResult.Available, q.status, type.ToString());
            }

            Assert.IsTrue(BuildingUpgrades.Evaluate(b, Factory).hasModel, "the L1 Factory / Refinery stands");
            Assert.AreEqual(1, BuildingUpgrades.FindModel(b, Factory).BuildingLevel);
            Assert.IsNull(BuildingUpgrades.FindModel(b, Military), "Military Central slot empty on a generated base");
            Assert.IsNull(b.GetComponent<BaseBuildingLevels>(), "nothing stored before the first upgrade");
        }

        // ------------------------------------------------------------ 3. Gold upgrades

        [TestCase(BuildingType.MilitaryCentral, 10, 5)]
        [TestCase(BuildingType.PowerPlant, 10, 5)]
        [TestCase(BuildingType.BaseCommand, 5, 7)]
        public void GoldBuilding_EveryTransition_DeductsExactlyThePrice_StopsAtMax(BuildingType type, int max, int price)
        {
            BaseController b = NewBase("B1");
            long concrete = Bal(C);
            for (int level = 1; level < max; level++)
            {
                long before = Bal(G);
                Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(b, type, level), $"L{level} -> L{level + 1}");
                Assert.AreEqual(before - price, Bal(G), $"exactly {price} Gold for L{level + 1}");
                Assert.AreEqual(level + 1, BuildingUpgrades.CurrentLevel(b, type));
            }

            long atMax = Bal(G);
            Assert.AreEqual(BuildingUpgradeResult.AtMaximumLevel, BuildingUpgrades.Evaluate(b, type).status);
            Assert.AreEqual(BuildingUpgradeResult.AtMaximumLevel, BuildingUpgrades.TryUpgrade(b, type));
            Assert.AreEqual(max, BuildingUpgrades.CurrentLevel(b, type), "never above the maximum");
            Assert.AreEqual(atMax, Bal(G), "nothing spent at the maximum");
            Assert.AreEqual(10_000 - (max - 1) * price, atMax, "total spent");
            Assert.AreEqual(concrete, Bal(C), "Gold buildings cost no Concrete");
            foreach (BuildingType other in BuildingUpgradeRules.UpgradableTypes.Where(t => t != type))
                Assert.AreEqual(1, BuildingUpgrades.CurrentLevel(b, other), other + " unchanged");
        }

        [TestCase(BuildingType.MilitaryCentral, 5)]
        [TestCase(BuildingType.PowerPlant, 5)]
        [TestCase(BuildingType.BaseCommand, 7)]
        public void GoldBuilding_InsufficientGold_BuysNothing(BuildingType type, int price)
        {
            BaseController b = NewBase("B1");
            SetGold(price - 1);
            BuildingUpgradeQuote q = BuildingUpgrades.Evaluate(b, type);
            Assert.AreEqual(BuildingUpgradeResult.InsufficientGold, q.status);
            Assert.AreEqual(price, q.cost.gold);
            Assert.AreEqual(BuildingUpgradeResult.InsufficientGold, BuildingUpgrades.TryUpgrade(b, type));
            Assert.AreEqual(price - 1, Bal(G), "no negative or partial spend");
            Assert.AreEqual(1, BuildingUpgrades.CurrentLevel(b, type));
            SetGold(price);
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(b, type));
            Assert.AreEqual(0, Bal(G), "exactly the price, down to zero");
        }

        [Test]
        public void DuplicatePurchase_ExpectedLevelGuard_BuysOnce()
        {
            BaseController b = NewBase("B1");
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(b, Military, 1));
            long gold = Bal(G);
            Assert.AreEqual(BuildingUpgradeResult.LevelChanged, BuildingUpgrades.TryUpgrade(b, Military, 1), "repeated click for the level already bought");
            Assert.AreEqual(gold, Bal(G));
            Assert.AreEqual(2, BuildingUpgrades.CurrentLevel(b, Military));
        }

        [Test]
        public void ReentrantPurchase_FromChangedEvent_IsRefused()
        {
            BaseController b = NewBase("B1");
            BuildingUpgradeResult inner = BuildingUpgradeResult.Available;
            void Handler(BaseBuildingLevels l, BuildingType t) => inner = BuildingUpgrades.TryUpgrade(b, Power);
            BaseBuildingLevels.Changed += Handler;
            try
            {
                Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(b, Power));
            }
            finally
            {
                BaseBuildingLevels.Changed -= Handler;
            }

            Assert.AreEqual(BuildingUpgradeResult.UpgradeInProgress, inner);
            Assert.AreEqual(2, BuildingUpgrades.CurrentLevel(b, Power));
            Assert.AreEqual(10_000 - 5, Bal(G));
            Assert.IsFalse(BuildingUpgrades.IsUpgrading(b), "flag cleared");
        }

        [TestCase(BuildingType.FactoryRefinery)]
        [TestCase(BuildingType.MilitaryCentral)]
        [TestCase(BuildingType.PowerPlant)]
        [TestCase(BuildingType.BaseCommand)]
        public void NeutralAndEnemyBases_CannotBeUpgraded(BuildingType type)
        {
            BaseController neutral = NewBase("BASE_TANK_101", BaseController.NeutralOwnerId);
            BaseController enemy = NewBase("BASE_TANK_102", "ENEMY_1");
            long g = Bal(G), c = Bal(C);
            foreach (BaseController b in new[] { neutral, enemy })
            {
                BuildingUpgradeQuote q = BuildingUpgrades.Evaluate(b, type);
                Assert.AreEqual(BuildingUpgradeResult.NotOwned, q.status, b.OwnerId);
                Assert.AreEqual(1, q.currentLevel, "the level is still reported");
                Assert.AreEqual(BuildingUpgradeResult.NotOwned, BuildingUpgrades.TryUpgrade(b, type), b.OwnerId);
                Assert.AreEqual(BuildingUpgradeResult.NotOwned, BuildingUpgrades.TryUpgrade(b, type, 1), b.OwnerId + " with the guard");
                Assert.AreEqual(1, BuildingUpgrades.CurrentLevel(b, type));
            }

            Assert.AreEqual(g, Bal(G), "no Gold spent");
            Assert.AreEqual(c, Bal(C), "no Concrete spent");

            // Capturing the base (existing ownership field) makes it upgradable; losing it blocks it again.
            Assert.IsTrue(DebugOwnership.TryAssignToPlayer(neutral, out _));
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(neutral, type));
            Assert.IsTrue(DebugOwnership.TryReturnToNeutral(neutral, out _));
            Assert.AreEqual(BuildingUpgradeResult.NotOwned, BuildingUpgrades.Evaluate(neutral, type).status);
            Assert.AreEqual(2, BuildingUpgrades.CurrentLevel(neutral, type), "levels bought stay with the base");
        }

        [Test]
        public void LevelsArePerBase()
        {
            BaseController a = NewBase("A"), b = NewBase("B");
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(a, Command));
            Assert.AreEqual(2, BuildingUpgrades.CurrentLevel(a, Command));
            Assert.AreEqual(1, BuildingUpgrades.CurrentLevel(b, Command));
        }

        [Test]
        public void InvalidInputs_AreReportedWithoutSpending()
        {
            Assert.AreEqual(BuildingUpgradeResult.InvalidBase, BuildingUpgrades.TryUpgrade(null, Military));
            BaseController b = NewBase("B1");
            Assert.AreEqual(BuildingUpgradeResult.NotUpgradable, BuildingUpgrades.TryUpgrade(b, BuildingType.Flak));
            Assert.AreEqual(BuildingUpgradeResult.ModelMissing, BuildingUpgrades.TryUpgrade(b, Military, Def(Power), _resources));
            Assert.AreEqual(BuildingUpgradeResult.NoResourceSystem, BuildingUpgrades.TryUpgrade(b, Military, Def(Military), null));
            Assert.AreEqual(10_000, Bal(G));

            // A fallen base (no Flak left) cannot be upgraded.
            while (BaseConstruction.TryDemolishFlak(b)) { }
            Assert.AreEqual(BuildingUpgradeResult.BaseDestroyed, BuildingUpgrades.TryUpgrade(b, Military));
            Assert.AreEqual(10_000, Bal(G));
        }

        // ------------------------------------------------------------ 4. models

        [Test]
        public void Factory_ModelTransitions_L1ToL5_InPlace()
        {
            BaseController b = NewHomeBase();
            BuildingSlot slot = BuildingUpgrades.FindSlot(b, Factory);
            BuildingInstance l1 = slot.Occupant;
            Vector3 pos = l1.transform.localPosition;
            Quaternion rot = l1.transform.localRotation;
            for (int level = 2; level <= 5; level++)
            {
                UpgradeFactoryTo(b, level);
                BuildingInstance model = slot.Occupant;
                Assert.IsNotNull(model);
                Assert.AreEqual(level, model.BuildingLevel);
                Assert.AreEqual(Def(Factory).GetPrefab(level).name, model.name, "L" + level + " model");
                Assert.AreSame(slot.transform, model.transform.parent);
                Assert.AreEqual(pos, model.transform.localPosition);
                Assert.AreEqual(rot, model.transform.localRotation, "same import rotation and facing as L1");
                Assert.AreEqual(1, slot.GetComponentsInChildren<BuildingInstance>(true).Length, "old model removed");
                Assert.AreEqual(1, b.GetComponent<BaseBuildingState>().CountOf(Factory));
                Assert.AreEqual(level, b.GetComponent<BaseBuildingLevels>().StoredLevel(Factory));
                Assert.IsTrue(BuildingUpgrades.IsModelInSync(b, Factory), "Stage 3B: model and level agree at L" + level);
            }

            Assert.IsTrue(l1 == null, "L1 model destroyed");
            Assert.AreEqual(BuildingUpgradeResult.AtMaximumLevel, BuildingUpgrades.TryUpgrade(b, Factory));
        }

        [Test]
        public void GoldBuilding_WithStandingModel_IsSwappedPerLevel_EmptySlot_GetsNextLevelModel()
        {
            BaseController b = NewBase("B1");
            BuildingSlot slot = BuildingUpgrades.FindSlot(b, Military);
            Assert.IsNotNull(BuildingPlacement.Place(slot, Def(Military), 1), "place an L1 Military Central");
            for (int level = 2; level <= 10; level++)
            {
                Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(b, Military));
                Assert.AreEqual(level, slot.Occupant.BuildingLevel);
                Assert.AreEqual(Def(Military).GetPrefab(level).name, slot.Occupant.name);
                Assert.AreEqual(1, slot.GetComponentsInChildren<BuildingInstance>(true).Length);
            }

            // Stage 3B: an empty slot (L1, not built) receives the next level's model; model and level never disagree.
            BuildingSlot empty = BuildingUpgrades.FindSlot(b, Command);
            Assert.IsFalse(empty.IsOccupied, "Base Command not built at L1");
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(b, Command));
            Assert.IsTrue(empty.IsOccupied, "the L2 model is constructed in the empty slot");
            Assert.AreEqual(2, empty.Occupant.BuildingLevel);
            Assert.AreEqual(Def(Command).GetPrefab(2).name, empty.Occupant.name);
            Assert.AreEqual(2, BuildingUpgrades.CurrentLevel(b, Command));
            Assert.IsTrue(BuildingUpgrades.IsModelInSync(b, Command));
        }

        [Test]
        public void ReplacementFailure_RollsBack_AndRefunds()
        {
            BaseController b = NewHomeBase();
            BuildingInstance before = BuildingUpgrades.FindModel(b, Factory);
            long c = Bal(C), i = Bal(I), a = Bal(A), cap = Cap(C);
            BuildingUpgrades.ReplacementFaultForTests = true;
            Assert.AreEqual(BuildingUpgradeResult.ReplacementFailed, BuildingUpgrades.TryUpgrade(b, Factory));
            Assert.AreSame(before, BuildingUpgrades.FindModel(b, Factory), "old model restored");
            Assert.IsTrue(before.gameObject.activeSelf);
            Assert.AreEqual(1, BuildingUpgrades.CurrentLevel(b, Factory));
            Assert.AreEqual(c, Bal(C)); Assert.AreEqual(i, Bal(I)); Assert.AreEqual(a, Bal(A));
            Assert.AreEqual(cap, Cap(C), "storage unchanged");
            Assert.IsFalse(BuildingUpgrades.IsUpgrading(b));
        }

        [Test]
        public void Factory_Missing_IsRefused()
        {
            BaseController b = NewBase("B1");
            BuildingPlacement.Remove(BuildingUpgrades.FindSlot(b, Factory));
            Assert.AreEqual(BuildingUpgradeResult.BuildingMissing, BuildingUpgrades.TryUpgrade(b, Factory));
            Assert.AreEqual(HC, Bal(C));
        }

        // ------------------------------------------------------------ 5. Factory storage progression

        [Test]
        public void HomeBaseFactory_StorageProgression_L1ToL5()
        {
            BaseController home = NewHomeBase();
            for (int level = 1; level <= 5; level++)
            {
                UpgradeFactoryTo(home, level);
                long n = _captured; // captured L5 bases add their existing contribution on top
                AssertCaps(HomeOnly[level - 1, 0] + n * 30_500, HomeOnly[level - 1, 1] + n * 21_100,
                    HomeOnly[level - 1, 2] + n * 9_500, HomeOnly[level - 1, 3] + n * 6_000, $"Home Factory L{level} + {n} captured");
                Assert.AreEqual(level, ResourceStorageExpansion.LastCalculation.homeBaseFactoryLevel);
                Assert.IsTrue(ResourceStorageExpansion.LastCalculation.homeBaseBonusApplied);

                StorageCalculation homeOnly = ResourceStorageExpansion.Calculate(_config, new[] { new BaseStorageSource(PlayerHomeBase.HomeBaseId, true, level, 1, true) });
                Assert.AreEqual(HomeOnly[level - 1, 0], homeOnly.TargetCapacity(C), "Home-only Concrete L" + level);
                Assert.AreEqual(HomeOnly[level - 1, 1], homeOnly.TargetCapacity(I), "Home-only Iron L" + level);
                Assert.AreEqual(HomeOnly[level - 1, 2], homeOnly.TargetCapacity(A), "Home-only Aluminium L" + level);
                Assert.AreEqual(HomeOnly[level - 1, 3], homeOnly.TargetCapacity(F), "Home-only Fuel L" + level);
            }

            Assert.AreEqual(1_380_500, HomeOnly[4, 0]); Assert.AreEqual(951_100, HomeOnly[4, 1]); Assert.AreEqual(429_500, HomeOnly[4, 2]);
            Assert.AreEqual(10_000, Bal(G), "Factory upgrades cost no Gold");
        }

        [Test]
        public void HomeBonusTable_ApprovedValues_L5IsTheFullAmount()
        {
            long[,] expected = { { 10_000, 6_000, 4_000, 1_000 }, { 20_000, 12_000, 8_000, 2_000 }, { 30_000, 18_000, 12_000, 3_000 },
                                 { 40_000, 24_000, 16_000, 4_000 }, { 50_000, 30_000, 20_000, 5_000 } };
            ResourceType[] order = { C, I, A, F };
            for (int level = 1; level <= 5; level++)
                for (int r = 0; r < 4; r++)
                    Assert.AreEqual(expected[level - 1, r], BaseStorageRules.HomeBaseFactoryBonus(level, order[r]), $"{order[r]} L{level}");
            foreach (ResourceType r in BaseStorageRules.Resources)
            {
                Assert.AreEqual(BaseStorageRules.HomeBaseL5Bonus(r), BaseStorageRules.HomeBaseFactoryBonus(5, r));
                Assert.AreEqual(0, BaseStorageRules.HomeBaseFactoryBonus(0, r));
                Assert.AreEqual(0, BaseStorageRules.HomeBaseFactoryBonus(6, r));
            }

            Assert.AreEqual(0, BaseStorageRules.HomeBaseFactoryBonus(5, G));
        }

        [Test]
        public void OrdinaryBaseFactory_NeverGetsTheHomeBonus()
        {
            BaseController b = NewOwnedBase("BASE_TANK_001", 1);
            BuildingSlot slot = BuildingUpgrades.FindSlot(b, Factory);
            for (int level = 1; level <= 4; level++)
            {
                BuildingPlacement.Remove(slot);
                Assert.IsNotNull(BuildingPlacement.Place(slot, Def(Factory), level));
                AssertCaps(HC + 10_000, HI + 5_000, HA + 2_000, HF + 1_000, $"ordinary L{level} = L1 contribution only");
            }

            BuildingPlacement.Remove(slot);
            Assert.IsNotNull(BuildingPlacement.Place(slot, Def(Factory), 5));
            AssertCaps(HC + 30_500, HI + 21_100, HA + 9_500, HF + 6_000, "ordinary L5 = existing L5 contribution");
            Assert.IsFalse(ResourceStorageExpansion.LastCalculation.homeBaseBonusApplied);
            Assert.IsNull(ResourceStorageExpansion.LastCalculation.homeBaseId);
        }

        [Test]
        public void StorageBonus_IsNeverDuplicated()
        {
            BaseController home = NewHomeBase();
            UpgradeFactoryTo(home, 3);
            AssertCaps(1_340_000, 923_000, 414_000, 104_000, "L3");
            for (int k = 0; k < 5; k++) ResourceStorageExpansion.Recalculate(_resources);
            AssertCaps(1_340_000, 923_000, 414_000, 104_000, "after repeated recalculation");

            // Re-placing the same level (as a reload / re-initialisation would) adds nothing.
            BuildingSlot slot = BuildingUpgrades.FindSlot(home, Factory);
            BuildingPlacement.Remove(slot);
            Assert.IsNotNull(BuildingPlacement.Place(slot, Def(Factory), 3));
            AssertCaps(1_340_000, 923_000, 414_000, 104_000, "after re-placing L3");

            // A refused purchase changes nothing either.
            Assert.AreEqual(BuildingUpgradeResult.StorageInsufficient, BuildingUpgrades.TryUpgrade(home, Factory));
            AssertCaps(1_340_000, 923_000, 414_000, 104_000, "after a refused purchase");

            // Bonus follows the level down as well (Home Factory replaced at L1).
            BuildingPlacement.Remove(slot);
            Assert.IsNotNull(BuildingPlacement.Place(slot, Def(Factory), 1));
            AssertCaps(1_320_000, 911_000, 406_000, 102_000, "back at L1");
        }

        // ------------------------------------------------------------ 6. Factory affordability

        [Test]
        public void Factory_L2AndL3_AffordableWithHomeBaseOnly()
        {
            BaseController home = NewHomeBase();
            Assert.AreEqual(BuildingUpgradeResult.Available, BuildingUpgrades.Evaluate(home, Factory).status, "L1 -> L2 with the starting stock");
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(home, Factory, 1));
            Assert.AreEqual(HC - 1_250_000, Bal(C)); Assert.AreEqual(HI - 850_000, Bal(I));
            Assert.AreEqual(HA - 390_000, Bal(A)); Assert.AreEqual(HF - 98_000, Bal(F));
            Assert.AreEqual(10_000, Bal(G));

            BuildingUpgradeQuote wait = BuildingUpgrades.Evaluate(home, Factory);
            Assert.AreEqual(BuildingUpgradeResult.InsufficientResources, wait.status, "fits storage, only needs replenishment");
            Assert.AreEqual(0, wait.exceedsStorage.Count);
            long c = Bal(C);
            Assert.AreEqual(BuildingUpgradeResult.InsufficientResources, BuildingUpgrades.TryUpgrade(home, Factory));
            Assert.AreEqual(c, Bal(C), "a refused purchase spends nothing (no negative balance)");

            // Passive replenishment refills up to the (Home-only L2) limit, which holds the L2 -> L3 price.
            _resources.Tick(600f);
            Assert.AreEqual(Cap(C), Bal(C), "replenishment stops at the limit");
            Assert.AreEqual(BuildingUpgradeResult.Available, BuildingUpgrades.Evaluate(home, Factory).status, "L2 -> L3 within Home storage");
            c = Bal(C);
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(home, Factory, 2));
            Assert.AreEqual(c - 1_300_000, Bal(C));
            Assert.AreEqual(3, BuildingUpgrades.CurrentLevel(home, Factory));
        }

        [Test]
        public void Factory_L4_UnaffordableWithHomeBaseOnlyStorage_EvenWithPassiveIncome()
        {
            BaseController home = NewHomeBase();
            UpgradeFactoryTo(home, 3);
            Assert.AreEqual(0, _captured, "L2 and L3 needed no captured base");
            _resources.Tick(3600f); // an hour of passive income
            BuildingUpgradeQuote q = BuildingUpgrades.Evaluate(home, Factory);
            Assert.AreEqual(BuildingUpgradeResult.StorageInsufficient, q.status, "full storage still cannot hold the L4 price");
            CollectionAssert.AreEquivalent(new[] { C, I, A, F }, q.exceedsStorage.Select(e => e.Key).ToArray(), "all four exceed");
            long c = Bal(C);
            Assert.AreEqual(BuildingUpgradeResult.StorageInsufficient, BuildingUpgrades.TryUpgrade(home, Factory));
            Assert.AreEqual(c, Bal(C), "nothing spent");

            // Every L4 / L5 price exceeds even the absolute Home-only maximum (Home Factory at L5) in every resource.
            StorageCalculation homeMax = ResourceStorageExpansion.Calculate(_config, new[] { new BaseStorageSource(PlayerHomeBase.HomeBaseId, true, 5, 1, true) });
            for (int level = 3; level <= 4; level++)
            {
                BuildingUpgradeRules.TryGetUpgradeCost(Factory, level, out BuildingUpgradeCost cost);
                foreach (ResourceType r in new[] { C, I, A, F })
                    Assert.Greater(cost.Get(r), homeMax.TargetCapacity(r), $"L{level} {r}");
            }

            // ...while L2 / L3 fit the Home-only storage at the level they are bought from, and L2 fits the starting stock.
            for (int level = 1; level <= 2; level++)
            {
                StorageCalculation at = ResourceStorageExpansion.Calculate(_config, new[] { new BaseStorageSource(PlayerHomeBase.HomeBaseId, true, level, 1, true) });
                BuildingUpgradeRules.TryGetUpgradeCost(Factory, level, out BuildingUpgradeCost cost);
                foreach (ResourceType r in new[] { C, I, A, F }) Assert.LessOrEqual(cost.Get(r), at.TargetCapacity(r), $"L{level} {r}");
            }

            BuildingUpgradeRules.TryGetUpgradeCost(Factory, 1, out BuildingUpgradeCost first);
            Assert.LessOrEqual(first.concrete, HC, "starting stock covers L1 -> L2: Concrete");
            Assert.LessOrEqual(first.iron, HI, "starting stock covers L1 -> L2: Iron");
            Assert.LessOrEqual(first.aluminium, HA, "starting stock covers L1 -> L2: Aluminium");
            Assert.LessOrEqual(first.fuel, HF, "starting stock covers L1 -> L2: Fuel");
        }

        [Test]
        public void StorageCheck_IgnoresAnExcessBalance_KeptAboveALoweredLimit()
        {
            BaseController home = NewHomeBase();
            UpgradeFactoryTo(home, 3);
            var captured = new List<BaseController>();
            for (int k = 1; k <= 5; k++) captured.Add(NewOwnedBase($"BASE_TANK_{k:000}", 5));
            Fill(C, I, A, F);
            Assert.AreEqual(BuildingUpgradeResult.Available, BuildingUpgrades.Evaluate(home, Factory).status);
            foreach (BaseController b in captured) b.SetOwner(BaseController.NeutralOwnerId); // bases lost: limits drop, excess kept
            Assert.GreaterOrEqual(Bal(C), 1_450_000, "excess balance preserved above the lowered limit");
            Assert.AreEqual(BuildingUpgradeResult.StorageInsufficient, BuildingUpgrades.TryUpgrade(home, Factory), "the storage limit, not the balance, decides");
            Assert.AreEqual(3, BuildingUpgrades.CurrentLevel(home, Factory));
        }

        [Test]
        public void Factory_L4AndL5_BecomeAffordable_WithCapturedStorage()
        {
            BaseController home = NewHomeBase();
            UpgradeFactoryTo(home, 3);

            // Captured bases with their (existing) L5 Factory / Refinery storage: 4 are not enough, 5 are.
            for (int k = 1; k <= 4; k++) NewOwnedBase($"BASE_TANK_{k:000}", 5);
            Fill(C, I, A, F);
            Assert.AreEqual(BuildingUpgradeResult.StorageInsufficient, BuildingUpgrades.Evaluate(home, Factory).status, "4 captured L5 bases");
            NewOwnedBase("BASE_TANK_005", 5);
            Fill(C, I, A, F);
            Assert.AreEqual(BuildingUpgradeResult.Available, BuildingUpgrades.Evaluate(home, Factory).status, "5 captured L5 bases");
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(home, Factory, 3));
            Assert.AreEqual(4, BuildingUpgrades.CurrentLevel(home, Factory));

            // L5 needs further expansion: 10 captured L5 bases are not enough, 11 are.
            for (int k = 6; k <= 10; k++) NewOwnedBase($"BASE_TANK_{k:000}", 5);
            Fill(C, I, A, F);
            Assert.AreEqual(BuildingUpgradeResult.StorageInsufficient, BuildingUpgrades.Evaluate(home, Factory).status, "10 captured L5 bases");
            NewOwnedBase("BASE_TANK_011", 5);
            Fill(C, I, A, F);
            Assert.AreEqual(BuildingUpgradeResult.Available, BuildingUpgrades.Evaluate(home, Factory).status, "11 captured L5 bases");
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(home, Factory, 4));
            Assert.AreEqual(5, BuildingUpgrades.CurrentLevel(home, Factory));
        }

        [Test]
        public void Factory_StorageThresholds_PureCalculation()
        {
            // Captured bases as generated (Factory / Refinery L1): L4 needs 23 (Aluminium), L5 needs 51 (Aluminium).
            Assert.AreEqual(23, BasesNeeded(3, 1));
            Assert.AreEqual(51, BasesNeeded(4, 1));
            // Captured bases with an L5 Factory / Refinery: L4 needs 5, L5 needs 11.
            Assert.AreEqual(5, BasesNeeded(3, 5));
            Assert.AreEqual(11, BasesNeeded(4, 5));
            Assert.AreEqual(0, BasesNeeded(1, 1)); Assert.AreEqual(0, BasesNeeded(2, 1));
        }

        private int BasesNeeded(int homeLevel, int capturedFactoryLevel)
        {
            BuildingUpgradeRules.TryGetUpgradeCost(Factory, homeLevel, out BuildingUpgradeCost cost);
            for (int n = 0; n <= 350; n++)
            {
                var sources = new List<BaseStorageSource> { new BaseStorageSource(PlayerHomeBase.HomeBaseId, true, homeLevel, 1, true) };
                for (int k = 0; k < n; k++) sources.Add(new BaseStorageSource($"B{k:000}", true, capturedFactoryLevel));
                StorageCalculation calc = ResourceStorageExpansion.Calculate(_config, sources);
                if (cost.Amounts().All(x => x.Value <= calc.TargetCapacity(x.Key))) return n;
            }

            return -1;
        }

        // ------------------------------------------------------------ 7. Flak untouched

        [Test]
        public void BuildingUpgrades_LeaveFlaksAlone_AndFlakUpgradeStillWorks()
        {
            BaseController home = NewHomeBase();
            BaseFlakDefence defence = home.GetComponent<BaseFlakDefence>();
            BuildingInstance[] flaks = home.GetComponentsInChildren<BuildingInstance>().Where(x => x.Type == BuildingType.Flak).ToArray();
            UpgradeFactoryTo(home, 2);
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(home, Military));
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(home, Command));
            CollectionAssert.AreEqual(flaks, home.GetComponentsInChildren<BuildingInstance>().Where(x => x.Type == BuildingType.Flak).ToArray());
            Assert.AreEqual(1, defence.FlakLevel);

            long gold = Bal(G);
            Assert.AreEqual(FlakUpgradeResult.Upgraded, BaseConstruction.TryUpgradeFlaks(home, 1));
            Assert.AreEqual(gold - FlakUpgradeRules.GoldCostL1ToL2, Bal(G));
            Assert.AreEqual(2, defence.FlakLevel);
            Assert.AreEqual(2, BuildingUpgrades.CurrentLevel(home, Factory), "Flak upgrade leaves the Factory alone");
            Assert.AreEqual(2, BuildingUpgrades.CurrentLevel(home, Military));
        }
    }
}
