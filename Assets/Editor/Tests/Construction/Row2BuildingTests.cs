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
    /// Row 2 Boxes 1-3: Military Office, Group Extension and Resource Optimiser - BuildingUpgradeRules (levels 0..3, free
    /// L1 construction, the approved Gold table), BuildingUpgrades (construction and upgrades in the building's single
    /// slot), the registered models, PlayerLimits (Group Extension / Military Office bonuses recalculated from scratch)
    /// and ProductionAccelerationPricing (the Resource Optimiser's per-base acceleration price). Real foundations
    /// initialised through BaseConstruction.InitialiseBase and the project ledger (Gold 10,000).
    /// </summary>
    public class Row2BuildingTests
    {
        private const string ConfigPath = "Assets/Data/Economy/HomeBaseResourceConfig.asset";
        private static readonly ResourceType G = ResourceType.Gold;
        private static readonly BuildingType MO = BuildingType.MilitaryOffice, GE = BuildingType.GroupExtension, RO = BuildingType.ResourceOptimiser;
        private static readonly BuildingType[] Row2 = { BuildingType.MilitaryOffice, BuildingType.GroupExtension, BuildingType.ResourceOptimiser };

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
            ResourceStorageExpansion.Attach();
            _resources = ResourceManager.GetOrCreate();
            _created.Add(_resources.gameObject);
            Assert.IsTrue(_resources.Initialize(AssetDatabase.LoadAssetAtPath<HomeBaseResourceConfig>(ConfigPath)), _resources.LastError);
            _nextX = 0;
            PlayerLimits.Attach();
            PlayerLimits.Recalculate();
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
            PlayerLimits.Recalculate();
        }

        // ------------------------------------------------------------ helpers

        private BaseController NewBase(string id, string owner = BaseController.PlayerOwnerId, string foundation = "Tank Foundation")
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

        /// <summary>Builds (free) and upgrades a Row 2 building to <paramref name="level"/> through the real purchase API.</summary>
        private void RaiseTo(BaseController b, BuildingType type, int level)
        {
            while (BuildingUpgrades.CurrentLevel(b, type) < level)
                Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(b, type), $"{type} -> L{BuildingUpgrades.CurrentLevel(b, type) + 1}");
        }

        private static int ModelCount(BaseController b, BuildingType type) =>
            b.GetComponentsInChildren<BuildingInstance>(true).Count(i => i.Type == type);

        // ------------------------------------------------------------ rules

        [Test]
        public void Rules_ThreeLevels_FreeL1_ApprovedGoldTable_Hierarchy()
        {
            CollectionAssert.AreEqual(new[] { MO, GE, RO }, BuildingUpgradeRules.Row2Types.ToArray(), "Row 2 Box 1..3 order");
            foreach (BuildingType t in Row2)
            {
                Assert.IsTrue(BuildingUpgradeRules.IsConstructible(t));
                Assert.IsTrue(BuildingUpgradeRules.IsUpgradable(t));
                Assert.AreEqual(3, BuildingUpgradeRules.MaxLevel(t));
                Assert.AreEqual(0, BuildingUpgradeRules.StartingLevelOf(t), "not built = level 0");
                Assert.AreEqual(1, BuildingUpgradeRules.NextLevel(t, 0));
                Assert.AreEqual(3, BuildingUpgradeRules.NextLevel(t, 2));
                Assert.AreEqual(0, BuildingUpgradeRules.NextLevel(t, 3), "never above L3");
                Assert.IsTrue(BuildingUpgradeRules.TryGetUpgradeCost(t, 0, out BuildingUpgradeCost build));
                Assert.IsTrue(build.IsFree, t + ": L1 construction is free");
                Assert.IsFalse(BuildingUpgradeRules.TryGetUpgradeCost(t, 3, out _), "no price at the maximum");
                Assert.IsFalse(BuildingUpgradeRules.HasMaxUpgrade(t), "no MAX option for Row 2");
            }

            long[] Price(BuildingType t)
            {
                BuildingUpgradeRules.TryGetUpgradeCost(t, 1, out BuildingUpgradeCost a);
                BuildingUpgradeRules.TryGetUpgradeCost(t, 2, out BuildingUpgradeCost b);
                Assert.IsTrue(a.IsGoldOnly && b.IsGoldOnly, t + ": Gold only");
                return new[] { a.gold, b.gold };
            }

            CollectionAssert.AreEqual(new long[] { 23, 41 }, Price(RO), "Resource Optimiser");
            CollectionAssert.AreEqual(new long[] { 31, 55 }, Price(MO), "Military Office");
            CollectionAssert.AreEqual(new long[] { 39, 69 }, Price(GE), "Group Extension");
            Assert.Less(Price(RO)[0], Price(MO)[0]); Assert.Less(Price(MO)[0], Price(GE)[0]);
            Assert.Less(Price(RO)[1], Price(MO)[1]); Assert.Less(Price(MO)[1], Price(GE)[1]);

            // Row 1 unchanged.
            Assert.AreEqual(1, BuildingUpgradeRules.StartingLevelOf(BuildingType.MilitaryCentral));
            Assert.IsFalse(BuildingUpgradeRules.IsConstructible(BuildingType.PowerPlant));
            CollectionAssert.AreEqual(new[] { BuildingType.FactoryRefinery, BuildingType.MilitaryCentral, BuildingType.PowerPlant, BuildingType.BaseCommand },
                BuildingUpgradeRules.UpgradableTypes.ToArray(), "Row 1 Box 3..6 list unchanged");
        }

        // ------------------------------------------------------------ models

        [Test]
        public void Models_EveryLevelRegistered_OptimiserOldL3IsNowL2_NewExportIsL3()
        {
            string Path(BuildingType t, int l) => AssetDatabase.GetAssetPath(Def(t).GetPrefab(l));
            Assert.AreEqual("Assets/Prefabs/Buildings/Level 1/Level 1 Military Office.prefab", Path(MO, 1));
            Assert.AreEqual("Assets/Prefabs/Buildings/Level 2/Level 2 Military Office.prefab", Path(MO, 2));
            Assert.AreEqual("Assets/TripoModels/Level 3 Military Office Modified/tripo_convert_9a9d381f-81fc-4c3e-a513-5625746a863d.fbx", Path(MO, 3), "refinement phase 2: the new L3 export");
            Assert.AreEqual("Assets/Prefabs/Buildings/Level 1/Level 1 Group Extension.prefab", Path(GE, 1));
            Assert.AreEqual("Assets/Prefabs/Buildings/Level 2/Level 2 Group Extension.prefab", Path(GE, 2));
            Assert.AreEqual("Assets/TripoModels/Level 3 Group Extension/sci-fi_fortress_3d_model.fbx", Path(GE, 3));
            Assert.AreEqual("Assets/Prefabs/Buildings/Level 1/Level 1 Resource Optimiser.prefab", Path(RO, 1));
            Assert.AreEqual("Assets/Prefabs/Buildings/Level 2/Level 2 Resource Optimiser.prefab", Path(RO, 2));
            Assert.AreEqual("Assets/Prefabs/Buildings/Level 3/Level 3 Resource Optimiser.prefab", Path(RO, 3));
            Assert.AreEqual("Assets/TripoModels/Level 3 Resource Optimiser/tripo_convert_1146b64c-2e78-4b2c-81e7-acde74b6775f.fbx",
                AssetDatabase.GetAssetPath(PrefabUtility.GetCorrespondingObjectFromSource(Def(RO).GetPrefab(3))), "Resource Optimiser L3 = the NEW export 1146b64c");
            Assert.AreEqual(0.9732f, Def(RO).GetPrefab(3).transform.localScale.x, 1e-5f, "fitted into the approved slot footprint");
            Assert.AreEqual(0.194653392f, ModularFoundationBuilder.SlotFootprints(_settings.BuildingCatalog, null)[RO].y, 0f, "slot footprint unchanged");

            // The L2 prefab variants are made from the right exports.
            string Source(BuildingType t) => AssetDatabase.GetAssetPath(PrefabUtility.GetCorrespondingObjectFromSource(Def(t).GetPrefab(2)));
            StringAssert.Contains("c47ef0fe", Source(MO), "Military Office L2 = new export c47ef0fe");
            StringAssert.Contains("91a0ce3b", Source(GE), "Group Extension L2 = new export 91a0ce3b");
            Assert.AreEqual("Assets/TripoModels/Level 2 Resource Optimiser/industrial_base_3d_model.fbx", Source(RO), "Resource Optimiser L2 = the previous L3 export");
            Assert.AreEqual("740bf143d8d31f94580e6c3db860bcf8", AssetDatabase.AssetPathToGUID(Source(RO)), "same asset as the former L3 (GUID kept)");
            Assert.AreNotEqual(Source(RO), AssetDatabase.GetAssetPath(PrefabUtility.GetCorrespondingObjectFromSource(Def(RO).GetPrefab(3))), "old and new Resource Optimiser models are distinct");
            foreach (BuildingType t in Row2) Assert.AreEqual(3, Def(t).HighestAvailableLevel, t + ": L1..L3, nothing else");
        }

        // ------------------------------------------------------------ construction and upgrades

        [Test]
        public void EveryBuilding_StartsNotBuilt_FreeL1_ThenBothGoldPrices_ModelPerLevel_CappedAtL3([Values(0, 1, 2)] int box)
        {
            BuildingType type = Row2[box];
            BaseController b = NewBase("BASE_TANK_001");
            BuildingSlot slot = BuildingUpgrades.FindSlot(b, type);
            Assert.IsFalse(slot.IsOccupied, "not built on a generated base");
            Assert.AreEqual(0, BuildingUpgrades.CurrentLevel(b, type));
            BuildingUpgradeQuote q = BuildingUpgrades.Evaluate(b, type);
            Assert.AreEqual(BuildingUpgradeResult.Available, q.status);
            Assert.AreEqual(1, q.nextLevel);
            Assert.IsTrue(q.cost.IsFree);

            long gold = Bal(G);
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(b, type, 0));
            Assert.AreEqual(gold, Bal(G), "L1 construction is free");
            for (int level = 1; level <= 3; level++)
            {
                if (level > 1)
                {
                    BuildingUpgradeRules.TryGetUpgradeCost(type, level - 1, out BuildingUpgradeCost cost);
                    long before = Bal(G);
                    Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(b, type, level - 1));
                    Assert.AreEqual(before - cost.gold, Bal(G), $"exactly {cost.gold} Gold for L{level}");
                }

                Assert.AreEqual(level, BuildingUpgrades.CurrentLevel(b, type));
                Assert.AreEqual(Def(type).GetPrefab(level).name, slot.Occupant.name, $"L{level} model");
                Assert.AreSame(slot.transform, slot.Occupant.transform.parent, "same designated slot");
                Assert.AreEqual(1, ModelCount(b, type), "one instance, never a duplicate");
                Assert.IsTrue(BuildingUpgrades.IsModelInSync(b, type));
            }

            long atMax = Bal(G);
            Assert.AreEqual(BuildingUpgradeResult.AtMaximumLevel, BuildingUpgrades.Evaluate(b, type).status);
            Assert.AreEqual(BuildingUpgradeResult.AtMaximumLevel, BuildingUpgrades.TryUpgrade(b, type));
            Assert.AreEqual(3, BuildingUpgrades.CurrentLevel(b, type));
            Assert.AreEqual(atMax, Bal(G), "nothing spent at L3");
        }

        [TestCase(BuildingType.ResourceOptimiser, 23)]
        [TestCase(BuildingType.MilitaryOffice, 31)]
        [TestCase(BuildingType.GroupExtension, 39)]
        public void InsufficientGold_BuysNothing_NeverNegative(BuildingType type, long price)
        {
            BaseController b = NewBase("BASE_TANK_001");
            RaiseTo(b, type, 1);
            SetGold(price - 1);
            Assert.AreEqual(BuildingUpgradeResult.InsufficientGold, BuildingUpgrades.Evaluate(b, type).status);
            Assert.AreEqual(BuildingUpgradeResult.InsufficientGold, BuildingUpgrades.TryUpgrade(b, type));
            Assert.AreEqual(price - 1, Bal(G), "nothing spent");
            Assert.AreEqual(1, BuildingUpgrades.CurrentLevel(b, type));
            Assert.AreEqual(Def(type).GetPrefab(1).name, BuildingUpgrades.FindModel(b, type).name, "L1 model kept");
            SetGold(price);
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(b, type));
            Assert.AreEqual(0, Bal(G), "exactly the price, down to zero");
        }

        [Test]
        public void FreeConstruction_WorksWithZeroGold()
        {
            BaseController b = NewBase("BASE_TANK_001");
            SetGold(0);
            foreach (BuildingType t in Row2) Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(b, t), t.ToString());
            Assert.AreEqual(0, Bal(G));
        }

        [Test]
        public void OneInstancePerBase_EnforcedByTheGameState()
        {
            BaseController b = NewBase("BASE_TANK_001");
            BaseBuildingState state = b.GetComponent<BaseBuildingState>();
            foreach (BuildingType t in Row2)
            {
                Assert.AreEqual(1, state.Slots.Count(s => s.Accepts(t)), t + ": exactly one slot per base");
                RaiseTo(b, t, 3);
                BuildingSlot slot = BuildingUpgrades.FindSlot(b, t);
                Assert.IsNull(BuildingPlacement.Place(slot, Def(t), 1), "a second building cannot be placed into the occupied slot");
                Assert.AreEqual(1, state.CountOf(t), t + " exactly once");
                Assert.AreEqual(1, ModelCount(b, t));
            }

            Assert.AreEqual(3 + 3, state.OccupiedCount, "the starting 3 + one of each Row 2 building");
        }

        [Test]
        public void NeutralAndEnemyBases_CannotBuildOrUpgrade_CaptureEnables()
        {
            BaseController neutral = NewBase("BASE_TANK_101", BaseController.NeutralOwnerId);
            BaseController enemy = NewBase("BASE_TANK_102", "ENEMY_1");
            foreach (BaseController b in new[] { neutral, enemy })
                foreach (BuildingType t in Row2)
                {
                    Assert.AreEqual(BuildingUpgradeResult.NotOwned, BuildingUpgrades.TryUpgrade(b, t), $"{b.OwnerId} {t}");
                    Assert.IsFalse(BuildingUpgrades.FindSlot(b, t).IsOccupied);
                }

            Assert.IsTrue(DebugOwnership.TryAssignToPlayer(neutral, out _));
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(neutral, GE));
        }

        [Test]
        public void DestroyedBuilding_ReadsNotBuilt_FreeToRebuild_NoStaleLevel()
        {
            BaseController b = NewBase("BASE_TANK_001");
            RaiseTo(b, MO, 2);
            BuildingPlacement.Remove(BuildingUpgrades.FindSlot(b, MO));
            Assert.AreEqual(0, BuildingUpgrades.CurrentLevel(b, MO), "level follows the standing model");
            Assert.IsTrue(BuildingUpgrades.IsModelInSync(b, MO));
            long gold = Bal(G);
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(b, MO));
            Assert.AreEqual(1, BuildingUpgrades.CurrentLevel(b, MO), "rebuilt at L1");
            Assert.AreEqual(gold, Bal(G));
        }

        [Test]
        public void FailedConstruction_LeavesSlotEmpty_FailedUpgrade_RefundsAndRestores()
        {
            BaseController b = NewBase("BASE_TANK_001");
            BuildingUpgrades.ReplacementFaultForTests = true;
            Assert.AreEqual(BuildingUpgradeResult.ReplacementFailed, BuildingUpgrades.TryUpgrade(b, RO));
            Assert.IsFalse(BuildingUpgrades.FindSlot(b, RO).IsOccupied);
            Assert.AreEqual(0, BuildingUpgrades.CurrentLevel(b, RO));

            RaiseTo(b, RO, 1);
            BuildingInstance l1 = BuildingUpgrades.FindModel(b, RO);
            long gold = Bal(G);
            BuildingUpgrades.ReplacementFaultForTests = true;
            Assert.AreEqual(BuildingUpgradeResult.ReplacementFailed, BuildingUpgrades.TryUpgrade(b, RO));
            Assert.AreSame(l1, BuildingUpgrades.FindModel(b, RO), "L1 restored");
            Assert.AreEqual(gold, Bal(G), "23 Gold refunded");
        }

        [Test]
        public void Row2_DoesNotChangeRow1()
        {
            BaseController b = NewBase("BASE_TANK_001");
            foreach (BuildingType t in Row2) RaiseTo(b, t, 3);
            Assert.AreEqual(1, BuildingUpgrades.CurrentLevel(b, BuildingType.MilitaryCentral));
            Assert.AreEqual(1, BuildingUpgrades.CurrentLevel(b, BuildingType.FactoryRefinery));
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(b, BuildingType.PowerPlant));
            Assert.AreEqual(2, BuildingUpgrades.CurrentLevel(b, BuildingType.PowerPlant));
        }

        [Test]
        public void AllNineVariants_EveryLevel_GroundedInsideTheSlotFootprint([ValueSource(typeof(BuildingModelPlacementTests), nameof(BuildingModelPlacementTests.Foundations))] string foundation)
        {
            BaseController b = NewBase("BASE_" + foundation.Replace(' ', '_').ToUpperInvariant(), BaseController.PlayerOwnerId, foundation);
            foreach (BuildingType t in Row2)
            {
                BuildingSlot slot = BuildingUpgrades.FindSlot(b, t);
                Assert.IsNotNull(slot, $"{foundation}: {t} slot");
                for (int level = 1; level <= 3; level++)
                {
                    Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(b, t, level - 1), $"{foundation} {t} L{level}");
                    float minY = float.MaxValue, maxX = 0f, maxZ = 0f;
                    foreach (MeshFilter mf in slot.Occupant.GetComponentsInChildren<MeshFilter>(true))
                        foreach (Vector3 v in mf.sharedMesh.vertices)
                        {
                            Vector3 q = slot.transform.InverseTransformPoint(mf.transform.TransformPoint(v));
                            minY = Mathf.Min(minY, q.y); maxX = Mathf.Max(maxX, Mathf.Abs(q.x)); maxZ = Mathf.Max(maxZ, Mathf.Abs(q.z));
                        }
                    string ctx = $"{foundation} {t} L{level}";
                    Assert.That(Mathf.Abs(minY), Is.LessThan(0.002f), ctx + ": grounded on the slot surface");
                    Assert.That(maxX, Is.LessThanOrEqualTo(slot.ReservedFootprint.x * 0.5f + 0.01f), ctx + ": inside the reserved footprint (X)");
                    Assert.That(maxZ, Is.LessThanOrEqualTo(slot.ReservedFootprint.y * 0.5f + 0.01f), ctx + ": inside the reserved footprint (Z)");
                    Assert.AreEqual(1, ModelCount(b, t), ctx + ": one instance");
                }
            }
        }

        // ------------------------------------------------------------ Group Extension / Military Office: PlayerLimits

        [Test]
        public void Bonuses_ScaleWithLevel_PerBuilding()
        {
            CollectionAssert.AreEqual(new[] { 0, 1, 2, 3 }, Enumerable.Range(0, 4).Select(PlayerLimitRules.GroupLimitBonus).ToArray());
            CollectionAssert.AreEqual(new long[] { 0, 500, 1_000, 1_500 }, Enumerable.Range(0, 4).Select(PlayerLimitRules.MilitaryCapacityBonus).ToArray());
            Assert.IsNull(PlayerLimitRules.BaseGroupLimit, "base group limit not finalized: not invented");
            Assert.IsNull(PlayerLimitRules.BaseMilitaryCapacity, "base military capacity not finalized: not invented");
        }

        [Test]
        public void Limits_FollowEveryLevel_OnOneBase()
        {
            BaseController b = NewBase("BASE_TANK_001");
            Assert.AreEqual(0, PlayerLimits.Current.groupLimitBonus);
            for (int level = 1; level <= 3; level++)
            {
                RaiseTo(b, GE, level);
                RaiseTo(b, MO, level);
                Assert.AreEqual(level, PlayerLimits.Current.groupLimitBonus, "GE L" + level);
                Assert.AreEqual(500L * level, PlayerLimits.Current.militaryCapacityBonus, "MO L" + level);
            }

            Assert.IsNull(PlayerLimits.Current.EffectiveGroupLimit, "no effective value without a base value");
            Assert.IsNull(PlayerLimits.Current.EffectiveMilitaryCapacity);
        }

        [Test]
        public void Limits_SumAcrossOwnedBases_SpecExamples()
        {
            BaseController a = NewBase("A"), b = NewBase("B"), c = NewBase("C");
            RaiseTo(a, GE, 1); RaiseTo(b, GE, 1); RaiseTo(c, GE, 1);
            RaiseTo(a, MO, 1); RaiseTo(b, MO, 1); RaiseTo(c, MO, 1);
            Assert.AreEqual(3, PlayerLimits.Current.groupLimitBonus, "three L1 Group Extensions = +3");
            Assert.AreEqual(1_500, PlayerLimits.Current.militaryCapacityBonus, "three L1 Military Offices = +1,500");

            RaiseTo(a, GE, 3); RaiseTo(b, GE, 3); BuildingPlacement.Remove(BuildingUpgrades.FindSlot(c, GE));
            RaiseTo(a, MO, 3); RaiseTo(b, MO, 3); BuildingPlacement.Remove(BuildingUpgrades.FindSlot(c, MO));
            Assert.AreEqual(6, PlayerLimits.Current.groupLimitBonus, "two L3 Group Extensions = +6");
            Assert.AreEqual(3_000, PlayerLimits.Current.militaryCapacityBonus, "two L3 Military Offices = +3,000");
            Assert.AreEqual(2, PlayerLimits.Current.groupExtensions);
        }

        [Test]
        public void Limits_OwnershipLoss_AndCapture_Recalculate()
        {
            BaseController a = NewBase("A");
            RaiseTo(a, GE, 2);
            RaiseTo(a, MO, 2);
            Assert.AreEqual(2, PlayerLimits.Current.groupLimitBonus);
            Assert.IsTrue(DebugOwnership.TryReturnToNeutral(a, out _));
            Assert.AreEqual(0, PlayerLimits.Current.groupLimitBonus, "a lost base no longer counts");
            Assert.AreEqual(0, PlayerLimits.Current.militaryCapacityBonus);
            Assert.IsTrue(DebugOwnership.TryAssignToPlayer(a, out _));
            Assert.AreEqual(2, PlayerLimits.Current.groupLimitBonus, "recaptured: counted again, once");
            Assert.AreEqual(1_000, PlayerLimits.Current.militaryCapacityBonus);
        }

        [Test]
        public void Limits_NeverDoubleCount_RepeatedRecalculation_ReInitialisation_BaseDestroyed()
        {
            BaseController a = NewBase("A"), b = NewBase("B");
            RaiseTo(a, GE, 3); RaiseTo(b, GE, 1);
            for (int i = 0; i < 5; i++) PlayerLimits.Recalculate();
            Assert.AreEqual(4, PlayerLimits.Current.groupLimitBonus, "repeated recalculation changes nothing");
            Assert.AreEqual(BaseConstruction.InitResult.AlreadyInitialised, BaseConstruction.InitialiseBase(a, _settings, null, out _));
            PlayerLimits.Attach(); PlayerLimits.Attach(); // idempotent subscription
            RaiseTo(b, GE, 2);
            Assert.AreEqual(5, PlayerLimits.Current.groupLimitBonus, "one event, one recalculation, no double bonus");
            Assert.AreEqual(PlayerLimits.Calculate().groupLimitBonus, PlayerLimits.Current.groupLimitBonus, "cache equals a fresh calculation");

            Object.DestroyImmediate(b.gameObject); // a base removed without any event (e.g. New World)
            Assert.AreEqual(3, PlayerLimits.Current.groupLimitBonus, "a destroyed contributing base is noticed on read");
        }

        // ------------------------------------------------------------ Resource Optimiser: acceleration pricing

        [Test]
        public void Acceleration_NormalPrice_And_L2Example()
        {
            // Row 2 Box 8 normal prices (Gold per hour): Concrete 1, Iron 2, Aluminium 3, Fuel 4.
            Assert.AreEqual(1, ProductionAccelerationPricing.NormalGoldPerHour(ResourceType.Concrete));
            Assert.AreEqual(2, ProductionAccelerationPricing.NormalGoldPerHour(ResourceType.Iron));
            Assert.AreEqual(3, ProductionAccelerationPricing.NormalGoldPerHour(ResourceType.Aluminium));
            Assert.AreEqual(4, ProductionAccelerationPricing.NormalGoldPerHour(ResourceType.Fuel));
            Assert.AreEqual(0, ProductionAccelerationPricing.NormalGoldPerHour(ResourceType.Gold), "Gold cannot be boosted");
            Assert.IsFalse(ProductionAccelerationPricing.Quote(0, ResourceType.Gold, 5).valid);
            Assert.AreEqual(45, ProductionAccelerationPricing.Quote(0, ResourceType.Aluminium, 15).goldCost, "normal: 3 Gold per hour");
            Assert.AreEqual(15, ProductionAccelerationPricing.Quote(3, ResourceType.Concrete, 15).goldCost, "Concrete: never discounted");
            Assert.IsFalse(ProductionAccelerationPricing.Quote(3, ResourceType.Concrete, 15).discountUnlocked);
            foreach (int hours in new[] { 5, 10, 15 })
            {
                AccelerationQuote q = ProductionAccelerationPricing.Quote(2, ResourceType.Aluminium, hours);
                Assert.AreEqual(hours, q.goldCost, $"L2: {hours} hours = {hours} Gold");
                Assert.AreEqual(3L * hours, q.normalGoldCost);
                Assert.IsTrue(q.discounted && q.discountUnlocked && !q.discountRatePending);
            }

            Assert.AreEqual(15, ProductionAccelerationPricing.Quote(3, ResourceType.Aluminium, 15).goldCost, "L3 keeps the L2 discount");
            Assert.AreEqual(45, ProductionAccelerationPricing.Quote(1, ResourceType.Aluminium, 15).goldCost, "Aluminium is unlocked at L2, not L1");
            Assert.IsFalse(ProductionAccelerationPricing.Quote(2, ResourceType.Aluminium, 0).valid);
        }

        [Test]
        public void Acceleration_UnlockPerLevel_UnapprovedRatesNotInvented()
        {
            Assert.AreEqual(1, ProductionAccelerationPricing.UnlockLevel(ResourceType.Iron));
            Assert.AreEqual(2, ProductionAccelerationPricing.UnlockLevel(ResourceType.Aluminium));
            Assert.AreEqual(3, ProductionAccelerationPricing.UnlockLevel(ResourceType.Fuel));
            AccelerationQuote iron = ProductionAccelerationPricing.Quote(1, ResourceType.Iron, 10);
            Assert.IsTrue(iron.discountUnlocked && iron.discountRatePending, "Iron discount unlocked at L1, rate not approved");
            Assert.AreEqual(20, iron.goldCost, "normal price until the Iron rate is approved");
            AccelerationQuote fuel = ProductionAccelerationPricing.Quote(3, ResourceType.Fuel, 10);
            Assert.IsTrue(fuel.discountUnlocked && fuel.discountRatePending);
            Assert.AreEqual(40, fuel.goldCost, "normal Fuel price (4 Gold per hour) until the Fuel rate is approved");
            Assert.IsFalse(ProductionAccelerationPricing.Quote(2, ResourceType.Fuel, 10).discountUnlocked, "Fuel needs L3");
        }

        [Test]
        public void Acceleration_CumulativeUnlockTable_NeverLosesADiscount_PricedPerResource()
        {
            // Approved table: L1 Iron | L2 Iron + Aluminium | L3 Iron + Aluminium + Fuel (an upgrade keeps every earlier discount).
            var resources = new[] { ResourceType.Iron, ResourceType.Aluminium, ResourceType.Fuel };
            bool[,] expected =
            {
                { false, false, false }, // no Resource Optimiser
                { true,  false, false }, // L1
                { true,  true,  false }, // L2
                { true,  true,  true  }, // L3
            };
            for (int level = 0; level <= 3; level++)
                for (int r = 0; r < resources.Length; r++)
                {
                    AccelerationQuote q = ProductionAccelerationPricing.Quote(level, resources[r], 15);
                    Assert.AreEqual(expected[level, r], q.discountUnlocked, $"L{level} {resources[r]}");
                    if (level > 0 && expected[level - 1, r])
                        Assert.IsTrue(q.discountUnlocked, $"L{level} keeps the {resources[r]} discount unlocked at L{level - 1}");
                    // Each resource is priced on its own: approved rate when unlocked and approved, otherwise the normal price.
                    long expectedCost = q.discountUnlocked && resources[r] == ResourceType.Aluminium ? 15 : ProductionAccelerationPricing.NormalGoldPerHour(resources[r]) * 15;
                    Assert.AreEqual(expectedCost, q.goldCost, $"L{level} {resources[r]} 15 h");
                    Assert.AreEqual(q.discountUnlocked && resources[r] != ResourceType.Aluminium, q.discountRatePending,
                        $"L{level} {resources[r]}: Iron/Fuel rates not approved yet");
                }

            // Aluminium at L3: the single approved rate, applied once (not halved again).
            Assert.AreEqual(15, ProductionAccelerationPricing.Quote(3, ResourceType.Aluminium, 15).goldCost);
            Assert.AreEqual(1, ProductionAccelerationPricing.Quote(3, ResourceType.Aluminium, 15).goldPerHour);
        }

        [Test]
        public void Acceleration_IsBaseSpecific_ReadsThatBasesOptimiser()
        {
            BaseController withOptimiser = NewBase("A"), without = NewBase("B");
            RaiseTo(withOptimiser, RO, 2);
            Assert.AreEqual(15, ProductionAccelerationPricing.Quote(withOptimiser, ResourceType.Aluminium, 15).goldCost, "L2 base: 1 Gold/hour");
            Assert.AreEqual(45, ProductionAccelerationPricing.Quote(without, ResourceType.Aluminium, 15).goldCost, "other base: normal price");
            Assert.AreEqual(2, ProductionAccelerationPricing.Quote(withOptimiser, ResourceType.Aluminium, 15).optimiserLevel);
            Assert.AreEqual(0, ProductionAccelerationPricing.Quote(without, ResourceType.Aluminium, 15).optimiserLevel);
            BuildingPlacement.Remove(BuildingUpgrades.FindSlot(withOptimiser, RO));
            Assert.AreEqual(45, ProductionAccelerationPricing.Quote(withOptimiser, ResourceType.Aluminium, 15).goldCost, "no Resource Optimiser: normal price");
        }
    }
}
