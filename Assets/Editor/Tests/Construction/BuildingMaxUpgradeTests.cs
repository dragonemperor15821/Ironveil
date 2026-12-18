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
    /// Row 1 Boxes 7-9: one-click MAX upgrades (BuildingUpgradeRules.TryGetMaxUpgradeCost, BuildingUpgrades.EvaluateMax /
    /// TryUpgradeToMax). Real Tank foundations initialised through BaseConstruction.InitialiseBase, the project
    /// HomeBaseResourceConfig ledger (Gold 10,000 capped; Economy 1,000, no capacity, never refundable) and the storage
    /// expansion attached, like the single-level building upgrade tests.
    /// </summary>
    public class BuildingMaxUpgradeTests
    {
        private const string ConfigPath = "Assets/Data/Economy/HomeBaseResourceConfig.asset";
        private static readonly ResourceType C = ResourceType.Concrete, I = ResourceType.Iron, A = ResourceType.Aluminium, F = ResourceType.Fuel,
            G = ResourceType.Gold, E = ResourceType.Economy;
        private const long HC = 1_300_000, HI = 900_000, HA = 400_000, HF = 100_000, StartGold = 10_000, StartEconomy = 1_000;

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
            BuildingUpgrades.MaxSpendFaultForTests = null;
            ResourceStorageExpansion.Attach();
            _resources = ResourceManager.GetOrCreate();
            _created.Add(_resources.gameObject);
            Assert.IsTrue(_resources.Initialize(_config), _resources.LastError);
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
            Assert.IsTrue(PlayerHomeBase.TryDesignate(home, out string error), error);
            return home;
        }

        private BuildingDefinition Def(BuildingType t) => _settings.BuildingCatalog.Get(t);
        private long Bal(ResourceType r) { Assert.IsTrue(_resources.TryGetBalance(r, out long v)); return v; }
        private long Cap(ResourceType r) { Assert.IsTrue(_resources.TryGetCapacity(r, out long v)); return v; }
        private long[] AllBalances() => new[] { C, I, A, F, G, E }.Select(Bal).ToArray();

        private void SpendTo(ResourceType r, long amount)
        {
            long now = Bal(r);
            Assert.GreaterOrEqual(now, amount, r + " can only be lowered (Economy cannot be added)");
            if (now > amount) Assert.IsTrue(_resources.TrySpend(r, now - amount));
            Assert.AreEqual(amount, Bal(r));
        }

        private void SetFactoryModel(BaseController b, int level)
        {
            BuildingSlot slot = BuildingUpgrades.FindSlot(b, Factory);
            BuildingPlacement.Remove(slot);
            Assert.IsNotNull(BuildingPlacement.Place(slot, Def(Factory), level));
        }

        private void AssertCaps(long c, long i, long a, long f, string m)
        {
            Assert.AreEqual(c, Cap(C), "Concrete " + m); Assert.AreEqual(i, Cap(I), "Iron " + m);
            Assert.AreEqual(a, Cap(A), "Aluminium " + m); Assert.AreEqual(f, Cap(F), "Fuel " + m);
        }

        // ------------------------------------------------------------ 1. rules

        [Test]
        public void Rules_MaxCosts_FromTheExistingMaxLevels()
        {
            for (int level = 1; level < BuildingUpgradeRules.MilitaryCentralMaxLevel; level++)
            {
                Assert.IsTrue(BuildingUpgradeRules.TryGetMaxUpgradeCost(Military, level, out BuildingUpgradeCost mc));
                Assert.AreEqual(50, mc.gold); Assert.AreEqual(0, mc.economy); Assert.IsTrue(mc.IsGoldOnly);
                Assert.IsTrue(BuildingUpgradeRules.TryGetMaxUpgradeCost(Power, level, out BuildingUpgradeCost pp));
                Assert.AreEqual(50, pp.gold); Assert.AreEqual(0, pp.economy);
            }

            long[] economy = { 100, 75, 50, 25 };
            for (int level = 1; level < BuildingUpgradeRules.FactoryMaxLevel; level++)
            {
                Assert.IsTrue(BuildingUpgradeRules.TryGetMaxUpgradeCost(Factory, level, out BuildingUpgradeCost f));
                Assert.AreEqual(15, f.gold, "L" + level);
                Assert.AreEqual(economy[level - 1], f.economy, "L" + level);
                Assert.AreEqual(25 * (BuildingUpgradeRules.FactoryMaxLevel - level), f.economy);
                Assert.AreEqual(0, f.concrete + f.iron + f.aluminium + f.fuel, "premium shortcut: no materials");
                CollectionAssert.AreEqual(new[] { E, G }, f.Amounts().Select(x => x.Key).ToArray());
            }

            Assert.IsFalse(BuildingUpgradeRules.TryGetMaxUpgradeCost(Military, 10, out _), "MAXED OUT");
            Assert.IsFalse(BuildingUpgradeRules.TryGetMaxUpgradeCost(Power, 10, out _));
            Assert.IsFalse(BuildingUpgradeRules.TryGetMaxUpgradeCost(Factory, 5, out _));
            Assert.IsFalse(BuildingUpgradeRules.TryGetMaxUpgradeCost(Command, 1, out _), "Base Command has no MAX option");
            Assert.IsFalse(BuildingUpgradeRules.TryGetMaxUpgradeCost(BuildingType.Flak, 1, out _));
            CollectionAssert.AreEqual(new[] { Military, Power, Factory }, BuildingUpgradeRules.MaxUpgradeTypes.ToArray(), "Box 7..9 order");

            // Single-level prices are unchanged.
            Assert.IsTrue(BuildingUpgradeRules.TryGetUpgradeCost(Military, 1, out BuildingUpgradeCost single));
            Assert.AreEqual(5, single.gold);
            Assert.IsTrue(BuildingUpgradeRules.TryGetUpgradeCost(Factory, 1, out BuildingUpgradeCost singleFactory));
            Assert.AreEqual(1_250_000, singleFactory.concrete); Assert.AreEqual(0, singleFactory.economy);
        }

        // ------------------------------------------------------------ 2. Military Central / Power Plant

        [Test]
        public void GoldMax_FromEveryUnpaidLevel_ToL10_Exactly50Gold([Values(BuildingType.MilitaryCentral, BuildingType.PowerPlant)] BuildingType type)
        {
            for (int start = 1; start <= 9; start++)
            {
                BaseController b = NewBase($"BASE_TANK_{type}_{start}");
                b.gameObject.AddComponent<BaseBuildingLevels>().SetStoredLevel(type, start);
                Assert.AreEqual(start, BuildingUpgrades.CurrentLevel(b, type));
                BuildingUpgradeQuote q = BuildingUpgrades.EvaluateMax(b, type);
                Assert.AreEqual(BuildingUpgradeResult.Available, q.status, "L" + start);
                Assert.IsTrue(q.isMax);
                Assert.AreEqual(10, q.nextLevel);
                long[] before = AllBalances();
                Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgradeToMax(b, type, start), "L" + start);
                Assert.AreEqual(10, BuildingUpgrades.CurrentLevel(b, type), "straight to the maximum");
                Assert.AreEqual(before[4] - 50, Bal(G), "exactly 50 Gold from L" + start);
                // Refinement phase 2: MAX spends no Economy; a Power Plant is CREDITED +100 Economy per level gained.
                Assert.AreEqual(before[5] + (type == BuildingType.PowerPlant ? BuildingStatGrants.AmountFor(type, start, 10) : 0), Bal(E), "no Economy spent (Power Plant: +100 per level gained)");
                Assert.AreEqual(before[0], Bal(C), "no materials");

                // MAXED OUT: nothing more.
                long gold = Bal(G);
                Assert.AreEqual(BuildingUpgradeResult.AtMaximumLevel, BuildingUpgrades.EvaluateMax(b, type).status);
                Assert.AreEqual(BuildingUpgradeResult.AtMaximumLevel, BuildingUpgrades.TryUpgradeToMax(b, type));
                Assert.AreEqual(gold, Bal(G));
            }
        }

        // ------------------------------------------------------------ 2b. single upgrades already paid reduce MAX (2026-12-18)

        private void BuySingles(BaseController b, BuildingType type, int n)
        {
            for (int i = 0; i < n; i++) Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(b, type), $"{type} single upgrade {i + 1}");
        }

        [Test]
        public void GoldMax_PaidSingleUpgrades_ReduceThePrice_ChargedExactlyOnce(
            [Values(BuildingType.MilitaryCentral, BuildingType.PowerPlant)] BuildingType type, [NUnit.Framework.Range(0, 8)] int singles)
        {
            BaseController b = NewBase("BASE_TANK_001");
            long startGold = Bal(G), startEconomy = Bal(E);
            BuySingles(b, type, singles);
            Assert.AreEqual(startGold - 5 * singles, Bal(G));
            Assert.AreEqual(5 * singles, BuildingUpgrades.GoldPaidForUpgrades(b, type));

            long expected = 50 - 5 * singles;
            BuildingUpgradeQuote q = BuildingUpgrades.EvaluateMax(b, type);
            Assert.AreEqual(BuildingUpgradeResult.Available, q.status);
            Assert.AreEqual(expected, q.cost.gold);
            Assert.AreEqual(1 + singles, q.currentLevel);
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgradeToMax(b, type, q.currentLevel));
            Assert.AreEqual(startGold - 50, Bal(G), "singles + MAX = 50 Gold in total");
            Assert.AreEqual(10, BuildingUpgrades.CurrentLevel(b, type));
            Assert.AreEqual(startEconomy + (type == BuildingType.PowerPlant ? BuildingStatGrants.AmountFor(type, 1, 10) : 0), Bal(E), "level rewards unchanged, granted once");

            Assert.AreEqual(BuildingUpgradeResult.LevelChanged, BuildingUpgrades.TryUpgradeToMax(b, type, q.currentLevel), "repeated click");
            Assert.AreEqual(BuildingUpgradeResult.AtMaximumLevel, BuildingUpgrades.TryUpgradeToMax(b, type));
            Assert.AreEqual(startGold - 50, Bal(G), "nothing deducted twice");
        }

        [TestCase(BuildingType.MilitaryCentral, BuildingType.PowerPlant)]
        [TestCase(BuildingType.PowerPlant, BuildingType.MilitaryCentral)]
        public void GoldMax_Reduction_IsPerBuildingAndPerBase(BuildingType bought, BuildingType other)
        {
            BaseController a = NewBase("A"), b = NewBase("B");
            BuySingles(a, bought, 2);
            BuySingles(a, Command, 1);
            Assert.AreEqual(40, BuildingUpgrades.EvaluateMax(a, bought).cost.gold);
            Assert.AreEqual(50, BuildingUpgrades.EvaluateMax(a, other).cost.gold, "the other building paid nothing");
            Assert.AreEqual(50, BuildingUpgrades.EvaluateMax(b, bought).cost.gold, "another base paid nothing");
            Assert.AreEqual(15, BuildingUpgrades.EvaluateMax(a, Factory).cost.gold, "MAX Factory unchanged");
            Assert.AreEqual(100, BuildingUpgrades.EvaluateMax(a, Factory).cost.economy);
        }

        [TestCase(BuildingType.MilitaryCentral)]
        [TestCase(BuildingType.PowerPlant)]
        public void GoldMax_FailedOrRefusedSingleUpgrades_EarnNothing(BuildingType type)
        {
            BaseController b = NewBase("BASE_TANK_001");
            BuySingles(b, type, 1);
            BuildingUpgrades.ReplacementFaultForTests = true;
            Assert.AreEqual(BuildingUpgradeResult.ReplacementFailed, BuildingUpgrades.TryUpgrade(b, type), "rolled back and refunded");
            Assert.AreEqual(BuildingUpgradeResult.LevelChanged, BuildingUpgrades.TryUpgrade(b, type, 1), "stale click");
            SpendTo(G, 4);
            Assert.AreEqual(BuildingUpgradeResult.InsufficientGold, BuildingUpgrades.TryUpgrade(b, type));
            Assert.AreEqual(5, BuildingUpgrades.GoldPaidForUpgrades(b, type), "only the completed one counts");
            Assert.AreEqual(45, BuildingUpgrades.EvaluateMax(b, type).cost.gold);
        }

        [TestCase(BuildingType.MilitaryCentral)]
        [TestCase(BuildingType.PowerPlant)]
        public void GoldMax_ReducedPrice_InsufficientGold_AndFailedMax_KeepPriceAndGold(BuildingType type)
        {
            BaseController b = NewBase("BASE_TANK_001");
            BuySingles(b, type, 2);
            SpendTo(G, 39);
            BuildingUpgradeQuote q = BuildingUpgrades.EvaluateMax(b, type);
            Assert.AreEqual(BuildingUpgradeResult.InsufficientGold, q.status);
            Assert.AreEqual(1, q.missing.Single(m => m.Key == G).Value, "1 of 40 short");
            Assert.AreEqual(BuildingUpgradeResult.InsufficientGold, BuildingUpgrades.TryUpgradeToMax(b, type));
            Assert.AreEqual(39, Bal(G));
            Assert.AreEqual(3, BuildingUpgrades.CurrentLevel(b, type));

            Assert.IsTrue(_resources.Ledger.TryAdd(G, 1));
            BuildingUpgrades.MaxSpendFaultForTests = G;
            Assert.AreEqual(BuildingUpgradeResult.SpendFailed, BuildingUpgrades.TryUpgradeToMax(b, type));
            BuildingUpgrades.ReplacementFaultForTests = true;
            Assert.AreEqual(BuildingUpgradeResult.ReplacementFailed, BuildingUpgrades.TryUpgradeToMax(b, type));
            Assert.AreEqual(40, Bal(G));
            Assert.AreEqual(40, BuildingUpgrades.EvaluateMax(b, type).cost.gold, "a failed MAX changes no price");
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgradeToMax(b, type));
            Assert.AreEqual(0, Bal(G), "exactly the remaining 40");
        }

        [Test]
        public void Rules_RemainingMaxGold_NeverNegative_FactoryIgnoresPaidGold()
        {
            foreach (BuildingType type in new[] { Military, Power })
            {
                foreach (long paid in new long[] { 50, 55, 1000 })
                {
                    Assert.IsTrue(BuildingUpgradeRules.TryGetMaxUpgradeCost(type, 2, paid, out BuildingUpgradeCost c));
                    Assert.AreEqual(0, c.gold);
                }

                Assert.IsTrue(BuildingUpgradeRules.TryGetMaxUpgradeCost(type, 2, -5, out BuildingUpgradeCost full));
                Assert.AreEqual(50, full.gold, "never above the full price");
            }

            Assert.IsTrue(BuildingUpgradeRules.TryGetMaxUpgradeCost(Factory, 2, 10, out BuildingUpgradeCost f));
            Assert.AreEqual(15, f.gold);
            Assert.AreEqual(75, f.economy);
        }

        // ------------------------------------------------------------ 2c. full Military Central = 1,000 Military (2026-12-18)

        private const ResourceType MilitaryPoints = ResourceType.Military;

        [Test]
        public void MilitaryMax_FullUpgrade_GrantsExactly1000Military_Once_WithRemainingGoldPrice([NUnit.Framework.Range(0, 8)] int singles)
        {
            BaseController b = NewBase("BASE_TANK_001");
            long start = Bal(MilitaryPoints), gold = Bal(G);
            for (int i = 1; i <= singles; i++)
            {
                BuySingles(b, Military, 1);
                Assert.AreEqual(start + 100 * i, Bal(MilitaryPoints), "a single upgrade still grants 100");
            }

            int level = BuildingUpgrades.CurrentLevel(b, Military);
            Assert.AreEqual(50 - 5 * singles, BuildingUpgrades.EvaluateMax(b, Military).cost.gold, "Fix 2 price");
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgradeToMax(b, Military, level));
            Assert.AreEqual(start + 1_000, Bal(MilitaryPoints), "1,000 Military in total");
            Assert.AreEqual(gold - 50, Bal(G));

            Assert.AreEqual(BuildingUpgradeResult.LevelChanged, BuildingUpgrades.TryUpgradeToMax(b, Military, level), "repeated click");
            Assert.AreEqual(BuildingUpgradeResult.AtMaximumLevel, BuildingUpgrades.TryUpgradeToMax(b, Military));
            Assert.AreEqual(BuildingUpgradeResult.AtMaximumLevel, BuildingUpgrades.TryUpgrade(b, Military));
            Assert.AreEqual(start + 1_000, Bal(MilitaryPoints), "never granted twice");

            BaseController other = NewBase("BASE_TANK_002");
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgradeToMax(other, Military));
            Assert.AreEqual(start + 2_000, Bal(MilitaryPoints), "1,000 per base");
        }

        [Test]
        public void MilitaryMax_RefusedOrFailed_GrantsNothing_ThenExactly1000()
        {
            BaseController b = NewBase("BASE_TANK_001");
            long start = Bal(MilitaryPoints);
            SpendTo(G, 49);
            Assert.AreEqual(BuildingUpgradeResult.InsufficientGold, BuildingUpgrades.TryUpgradeToMax(b, Military));
            Assert.AreEqual(start, Bal(MilitaryPoints));
            Assert.IsTrue(_resources.Ledger.TryAdd(G, 1));
            BuildingUpgrades.MaxSpendFaultForTests = G;
            Assert.AreEqual(BuildingUpgradeResult.SpendFailed, BuildingUpgrades.TryUpgradeToMax(b, Military));
            BuildingUpgrades.ReplacementFaultForTests = true;
            Assert.AreEqual(BuildingUpgradeResult.ReplacementFailed, BuildingUpgrades.TryUpgradeToMax(b, Military));
            Assert.AreEqual(start, Bal(MilitaryPoints), "failed purchases grant nothing");
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgradeToMax(b, Military));
            Assert.AreEqual(start + 1_000, Bal(MilitaryPoints));
        }

        [Test]
        public void MaxRewards_OtherBuildingsUnchanged()
        {
            BaseController b = NewBase("BASE_TANK_001");
            long military = Bal(MilitaryPoints), economy = Bal(E);
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgradeToMax(b, Power));
            Assert.AreEqual(economy + 900, Bal(E), "Power Plant: still 900 Economy");
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgradeToMax(b, Factory));
            Assert.AreEqual(economy + 900 - 100, Bal(E), "Factory: only its price");
            Assert.AreEqual(military, Bal(MilitaryPoints));
            Assert.AreEqual(0, BuildingStatGrants.AmountForMax(Military, 10), "nothing at the maximum");
        }

        [Test]
        public void GoldMax_WithStandingModel_ReplacedOnceByTheL10Model()
        {
            BaseController b = NewBase("BASE_TANK_001");
            BuildingSlot slot = BuildingUpgrades.FindSlot(b, Military);
            Assert.IsNotNull(BuildingPlacement.Place(slot, Def(Military), 3));
            int changes = 0;
            void Count(BuildingSlot s, BuildingType t) { if (s == slot) changes++; }
            BuildingPlacement.Changed += Count;
            try
            {
                Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgradeToMax(b, Military, 3));
            }
            finally
            {
                BuildingPlacement.Changed -= Count;
            }

            Assert.AreEqual(1, changes, "exactly one model replacement (no level-by-level loop)");
            Assert.AreEqual(10, slot.Occupant.BuildingLevel);
            Assert.AreEqual(Def(Military).GetPrefab(10).name, slot.Occupant.name);
            Assert.AreEqual(1, slot.GetComponentsInChildren<BuildingInstance>(true).Length, "old model removed");
            Assert.AreEqual(10, b.GetComponent<BaseBuildingLevels>().StoredLevel(Military));
        }

        [TestCase(BuildingType.MilitaryCentral)]
        [TestCase(BuildingType.PowerPlant)]
        public void GoldMax_InsufficientGold_NothingHappens(BuildingType type)
        {
            BaseController b = NewBase("BASE_TANK_001");
            SpendTo(G, 49);
            long[] before = AllBalances();
            Assert.AreEqual(BuildingUpgradeResult.InsufficientGold, BuildingUpgrades.EvaluateMax(b, type).status);
            Assert.AreEqual(BuildingUpgradeResult.InsufficientGold, BuildingUpgrades.TryUpgradeToMax(b, type));
            CollectionAssert.AreEqual(before, AllBalances());
            Assert.AreEqual(1, BuildingUpgrades.CurrentLevel(b, type));
            Assert.IsTrue(_resources.Ledger.TryAdd(G, 1), "Gold has a capacity, so it can be added back");
            Assert.AreEqual(50, Bal(G));
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgradeToMax(b, type));
            Assert.AreEqual(0, Bal(G), "down to exactly zero, never negative");
        }

        // ------------------------------------------------------------ 3. Factory / Refinery

        [TestCase(1, 100)]
        [TestCase(2, 75)]
        [TestCase(3, 50)]
        [TestCase(4, 25)]
        public void FactoryMax_FromLevel_ToL5_ExactPrice_NoMaterials(int start, int economy)
        {
            BaseController b = NewBase("BASE_TANK_001");
            if (start != 1) SetFactoryModel(b, start);
            BuildingUpgradeQuote q = BuildingUpgrades.EvaluateMax(b, Factory);
            Assert.AreEqual(BuildingUpgradeResult.Available, q.status);
            Assert.AreEqual(economy, q.cost.economy);
            Assert.AreEqual(15, q.cost.gold);
            Assert.AreEqual(0, q.exceedsStorage.Count, "no storage prerequisite");
            long[] before = AllBalances();
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgradeToMax(b, Factory, start));
            BuildingInstance model = BuildingUpgrades.FindModel(b, Factory);
            Assert.AreEqual(5, model.BuildingLevel);
            Assert.AreEqual(Def(Factory).GetPrefab(5).name, model.name, "L5 model");
            Assert.AreEqual(before[4] - 15, Bal(G), "15 Gold");
            Assert.AreEqual(before[5] - economy, Bal(E), economy + " Economy");
            CollectionAssert.AreEqual(before.Take(4).ToArray(), AllBalances().Take(4).ToArray(), "no Concrete, Iron, Aluminium or Fuel");
            Assert.AreEqual(BuildingUpgradeResult.AtMaximumLevel, BuildingUpgrades.EvaluateMax(b, Factory).status, "MAXED OUT");
            long[] atMax = AllBalances();
            Assert.AreEqual(BuildingUpgradeResult.AtMaximumLevel, BuildingUpgrades.TryUpgradeToMax(b, Factory));
            CollectionAssert.AreEqual(atMax, AllBalances(), "clicking MAXED OUT spends nothing");
            Assert.AreEqual(BuildingUpgradeResult.AtMaximumLevel, BuildingUpgrades.Evaluate(b, Factory).status, "Box 3 now at max too");
        }

        [Test]
        public void FactoryMax_InsufficientEconomy_Gold_OrBoth_NoPartialDeduction()
        {
            BaseController b = NewBase("BASE_TANK_001");
            Assert.AreEqual(100, BuildingUpgrades.EvaluateMax(b, Factory).cost.economy);

            SpendTo(E, 99); // Gold fine
            long[] before = AllBalances();
            Assert.AreEqual(BuildingUpgradeResult.InsufficientEconomy, BuildingUpgrades.EvaluateMax(b, Factory).status);
            Assert.AreEqual(BuildingUpgradeResult.InsufficientEconomy, BuildingUpgrades.TryUpgradeToMax(b, Factory));
            CollectionAssert.AreEqual(before, AllBalances(), "no Gold taken while Economy is short");

            SpendTo(G, 14); // both short
            before = AllBalances();
            Assert.AreEqual(BuildingUpgradeResult.InsufficientResources, BuildingUpgrades.EvaluateMax(b, Factory).status);
            Assert.AreEqual(BuildingUpgradeResult.InsufficientResources, BuildingUpgrades.TryUpgradeToMax(b, Factory));
            CollectionAssert.AreEqual(before, AllBalances());

            BaseController rich = NewBase("BASE_TANK_002"); // Economy 99 < 100 still; use a base needing 25 (L4)
            SetFactoryModel(rich, 4);
            before = AllBalances();
            Assert.AreEqual(BuildingUpgradeResult.InsufficientGold, BuildingUpgrades.EvaluateMax(rich, Factory).status, "Economy fine, Gold short");
            Assert.AreEqual(BuildingUpgradeResult.InsufficientGold, BuildingUpgrades.TryUpgradeToMax(rich, Factory));
            CollectionAssert.AreEqual(before, AllBalances(), "no Economy taken while Gold is short");
            Assert.AreEqual(1, BuildingUpgrades.CurrentLevel(b, Factory));
            Assert.AreEqual(4, BuildingUpgrades.CurrentLevel(rich, Factory));
        }

        [Test]
        public void FactoryMax_MissingFactory_IsRefused()
        {
            BaseController b = NewBase("BASE_TANK_001");
            BuildingPlacement.Remove(BuildingUpgrades.FindSlot(b, Factory));
            long[] before = AllBalances();
            Assert.AreEqual(BuildingUpgradeResult.BuildingMissing, BuildingUpgrades.TryUpgradeToMax(b, Factory));
            CollectionAssert.AreEqual(before, AllBalances());
        }

        // ------------------------------------------------------------ 4. ownership, guards, isolation

        [TestCase(BuildingType.MilitaryCentral)]
        [TestCase(BuildingType.PowerPlant)]
        [TestCase(BuildingType.FactoryRefinery)]
        public void NeutralEnemy_Blocked_CaptureEnables_LossBlocks(BuildingType type)
        {
            BaseController neutral = NewBase("BASE_TANK_101", BaseController.NeutralOwnerId);
            BaseController enemy = NewBase("BASE_TANK_102", "ENEMY_1");
            long[] before = AllBalances();
            foreach (BaseController b in new[] { neutral, enemy })
            {
                Assert.AreEqual(BuildingUpgradeResult.NotOwned, BuildingUpgrades.EvaluateMax(b, type).status, b.OwnerId);
                Assert.AreEqual(BuildingUpgradeResult.NotOwned, BuildingUpgrades.TryUpgradeToMax(b, type, 1), b.OwnerId);
            }

            CollectionAssert.AreEqual(before, AllBalances());
            Assert.IsTrue(DebugOwnership.TryAssignToPlayer(neutral, out _));
            Assert.AreEqual(BuildingUpgradeResult.Available, BuildingUpgrades.EvaluateMax(neutral, type).status, "captured");
            Assert.IsTrue(DebugOwnership.TryReturnToNeutral(neutral, out _));
            before = AllBalances();
            Assert.AreEqual(BuildingUpgradeResult.NotOwned, BuildingUpgrades.TryUpgradeToMax(neutral, type), "lost");
            CollectionAssert.AreEqual(before, AllBalances());
            Assert.AreEqual(1, BuildingUpgrades.CurrentLevel(neutral, type));
        }

        [Test]
        public void DuplicateStaleAndReentrantPurchases_BuyOnce()
        {
            BaseController b = NewBase("BASE_TANK_001");
            long[] before = AllBalances();
            Assert.AreEqual(BuildingUpgradeResult.LevelChanged, BuildingUpgrades.TryUpgradeToMax(b, Factory, 2), "stale expected level");
            CollectionAssert.AreEqual(before, AllBalances());

            BuildingUpgradeResult inner = BuildingUpgradeResult.Available;
            void Handler(BaseBuildingLevels l, BuildingType t) => inner = BuildingUpgrades.TryUpgradeToMax(b, Power);
            BaseBuildingLevels.Changed += Handler;
            try
            {
                Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgradeToMax(b, Factory, 1));
            }
            finally
            {
                BaseBuildingLevels.Changed -= Handler;
            }

            Assert.AreEqual(BuildingUpgradeResult.UpgradeInProgress, inner, "re-entrant purchase refused");
            Assert.AreEqual(1, BuildingUpgrades.CurrentLevel(b, Power));
            long gold = Bal(G), economy = Bal(E);
            Assert.AreEqual(BuildingUpgradeResult.LevelChanged, BuildingUpgrades.TryUpgradeToMax(b, Factory, 1), "repeated click for the level already bought");
            Assert.AreEqual(gold, Bal(G)); Assert.AreEqual(economy, Bal(E));
            Assert.AreEqual(StartGold - 15, gold); Assert.AreEqual(StartEconomy - 100, economy);
            Assert.IsFalse(BuildingUpgrades.IsUpgrading(b));
        }

        [Test]
        public void LevelsArePerBase()
        {
            BaseController a = NewBase("A"), b = NewBase("B");
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgradeToMax(a, Military));
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgradeToMax(a, Factory));
            Assert.AreEqual(10, BuildingUpgrades.CurrentLevel(a, Military));
            Assert.AreEqual(5, BuildingUpgrades.CurrentLevel(a, Factory));
            Assert.AreEqual(1, BuildingUpgrades.CurrentLevel(b, Military));
            Assert.AreEqual(1, BuildingUpgrades.CurrentLevel(b, Factory));
            Assert.AreEqual(BuildingUpgradeResult.NotUpgradable, BuildingUpgrades.EvaluateMax(a, Command).status, "no MAX Base Command");
        }

        // ------------------------------------------------------------ 5. failure / rollback

        [Test]
        public void ReplacementFailure_OldModelRestored_NothingSpent()
        {
            BaseController home = NewHomeBase();
            BuildingInstance before = BuildingUpgrades.FindModel(home, Factory);
            long[] balances = AllBalances();
            long cap = Cap(C);
            BuildingUpgrades.ReplacementFaultForTests = true;
            Assert.AreEqual(BuildingUpgradeResult.ReplacementFailed, BuildingUpgrades.TryUpgradeToMax(home, Factory));
            Assert.AreSame(before, BuildingUpgrades.FindModel(home, Factory));
            Assert.IsTrue(before.gameObject.activeSelf);
            Assert.AreEqual(1, BuildingUpgrades.CurrentLevel(home, Factory));
            CollectionAssert.AreEqual(balances, AllBalances(), "Gold and Economy untouched");
            Assert.AreEqual(cap, Cap(C));
            Assert.IsFalse(BuildingUpgrades.IsUpgrading(home));
        }

        [TestCase(ResourceType.Gold)]
        [TestCase(ResourceType.Economy)]
        public void SpendFailureAfterReplacement_RollsBack_RefundsGold_NeverLosesEconomy(ResourceType failing)
        {
            BaseController home = NewHomeBase();
            BuildingInstance before = BuildingUpgrades.FindModel(home, Factory);
            long[] balances = AllBalances();
            BuildingUpgrades.MaxSpendFaultForTests = failing;
            Assert.AreEqual(BuildingUpgradeResult.SpendFailed, BuildingUpgrades.TryUpgradeToMax(home, Factory, 1));
            CollectionAssert.AreEqual(balances, AllBalances(), "Gold refunded / never taken; Economy never taken");
            BuildingSlot slot = BuildingUpgrades.FindSlot(home, Factory);
            Assert.AreSame(before, slot.Occupant, "the original L1 model is back");
            Assert.IsTrue(before.gameObject.activeSelf);
            Assert.AreEqual(1, slot.GetComponentsInChildren<BuildingInstance>(true).Length, "the L5 model was removed");
            Assert.AreEqual(1, BuildingUpgrades.CurrentLevel(home, Factory));
            AssertCaps(1_320_000, 911_000, 406_000, 102_000, "storage recalculated back to Home Factory L1");
            Assert.AreEqual(1, ResourceStorageExpansion.LastCalculation.homeBaseFactoryLevel);

            Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgradeToMax(home, Factory, 1), "works once the fault is gone");
        }

        // ------------------------------------------------------------ 6. Factory storage

        [Test]
        public void HomeBase_MaxL1ToL5_L5Storage_BonusOnce_NoCapturedBasesNeeded()
        {
            BaseController home = NewHomeBase();
            AssertCaps(1_320_000, 911_000, 406_000, 102_000, "Home Factory L1");
            Assert.AreEqual(BuildingUpgradeResult.StorageInsufficient, Evaluate4(home), "the normal path still needs storage at L3 -> L4");
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgradeToMax(home, Factory, 1), "premium shortcut with Home Base storage only");
            AssertCaps(1_380_500, 951_100, 429_500, 111_000, "Home Factory L5");
            Assert.AreEqual(5, ResourceStorageExpansion.LastCalculation.homeBaseFactoryLevel);
            Assert.IsTrue(ResourceStorageExpansion.LastCalculation.homeBaseBonusApplied);
            for (int k = 0; k < 5; k++) ResourceStorageExpansion.Recalculate(_resources);
            AssertCaps(1_380_500, 951_100, 429_500, 111_000, "after repeated recalculation");
            Assert.AreEqual(HC, Bal(C), "no Concrete spent");
        }

        private BuildingUpgradeResult Evaluate4(BaseController home)
        {
            // What the normal L3 -> L4 step would say with Home Base storage only (pure calculation, nothing changes).
            StorageCalculation at3 = ResourceStorageExpansion.Calculate(_config, new[] { new BaseStorageSource(PlayerHomeBase.HomeBaseId, true, 3, 1, true) });
            BuildingUpgradeRules.TryGetUpgradeCost(Factory, 3, out BuildingUpgradeCost cost);
            return cost.concrete > at3.TargetCapacity(C) ? BuildingUpgradeResult.StorageInsufficient : BuildingUpgradeResult.Available;
        }

        [Test]
        public void OrdinaryBase_MaxL1ToL5_GetsTheExistingL5Contribution()
        {
            BaseController b = NewBase("BASE_TANK_001");
            AssertCaps(HC + 10_000, HI + 5_000, HA + 2_000, HF + 1_000, "ordinary L1");
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgradeToMax(b, Factory));
            AssertCaps(HC + 30_500, HI + 21_100, HA + 9_500, HF + 6_000, "ordinary L5");
            Assert.IsFalse(ResourceStorageExpansion.LastCalculation.homeBaseBonusApplied);
            ResourceStorageExpansion.Recalculate(_resources);
            AssertCaps(HC + 30_500, HI + 21_100, HA + 9_500, HF + 6_000, "after a refresh");
        }
    }
}
