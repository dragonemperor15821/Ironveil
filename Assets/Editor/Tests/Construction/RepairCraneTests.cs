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
    /// Row 2 Box 7 - Repair Crane: the frozen layout (2 cranes per base, 3 on every Naval / Rail variant with the dock / track
    /// crane only there), the economy (L1 100 Gold, L2 200 Gold, charged ONCE for all cranes of the base, atomic with rollback,
    /// ownership / fallen-base / duplicate checks, L2 replaces the L1 models in place), and the repair rules and service
    /// (own units at L1, allied units only at L2 through the alliance seam, boats only at Naval bases, trains only at Rail
    /// bases; sessions end on capture, destruction or crane loss). Real foundations, project ledger, fake units.
    /// </summary>
    public class RepairCraneTests
    {
        private const string ConfigPath = "Assets/Data/Economy/HomeBaseResourceConfig.asset";
        private static readonly ResourceType G = ResourceType.Gold;
        private const BuildingType Crane = BuildingType.RepairCrane;

        private static readonly (string type, int cranes, RepairServiceKind service)[] Variants =
        {
            ("Tank", 2, RepairServiceKind.None), ("Heli", 2, RepairServiceKind.None), ("Air", 2, RepairServiceKind.None),
            ("Naval", 3, RepairServiceKind.Naval), ("Heli Naval", 3, RepairServiceKind.Naval), ("Air Naval", 3, RepairServiceKind.Naval),
            ("Rail", 3, RepairServiceKind.Rail), ("Heli Rail", 3, RepairServiceKind.Rail), ("Air Rail", 3, RepairServiceKind.Rail),
        };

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
            RepairCraneService.ClearAll();
            RepairCraneService.Alliances = null;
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
            RepairCraneService.ClearAll();
            RepairCraneService.Alliances = null;
            if (PlayerHomeBase.HasHomeBase) PlayerHomeBase.Release(PlayerHomeBase.Current);
            ResourceStorageExpansion.Detach();
            foreach (ResourceManager m in Object.FindObjectsByType<ResourceManager>(FindObjectsInactive.Include)) _created.Add(m.gameObject);
            foreach (BuildingInstance b in Object.FindObjectsByType<BuildingInstance>(FindObjectsInactive.Include))
                if (b.transform.parent == null) _created.Add(b.gameObject);
            foreach (Object o in _created) if (o != null) Object.DestroyImmediate(o);
            _created.Clear();
        }

        // ------------------------------------------------------------ helpers

        private BaseController NewBase(string foundation, string owner = BaseController.PlayerOwnerId)
        {
            GameObject root = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>($"Assets/Prefabs/BaseFoundations/{foundation} Foundation.prefab"));
            _created.Add(root);
            root.transform.position = new Vector3(80f * _nextX++, 0f, 0f);
            root.transform.localScale = Vector3.one * 6.5f;
            BaseController c = root.AddComponent<BaseController>();
            c.InitializeIdentity("CRANE_TEST_" + foundation.Replace(' ', '_') + "_" + _nextX, foundation);
            Assert.AreEqual(BaseConstruction.InitResult.Initialised, BaseConstruction.InitialiseBase(c, _settings, null, out string e), e);
            if (owner != null) c.SetOwner(owner);
            return c;
        }

        private BuildingDefinition Def => _settings.BuildingCatalog.Get(Crane);
        private long Bal(ResourceType r) { Assert.IsTrue(_resources.TryGetBalance(r, out long v)); return v; }

        private void SetGold(long amount)
        {
            long now = Bal(G);
            if (now > amount) Assert.IsTrue(_resources.TrySpend(G, now - amount));
            else if (now < amount) Assert.IsTrue(_resources.Ledger.TryAdd(G, amount - now));
        }

        private static int Models(BaseController b) => b.GetComponentsInChildren<BuildingInstance>(true).Count(i => i.Type == Crane);

        private void AssertCranes(BaseController b, int expectedCount, int level, string what)
        {
            List<BuildingSlot> slots = BuildingUpgrades.FindSlots(b, Crane);
            Assert.AreEqual(expectedCount, slots.Count, what + ": crane slots");
            Assert.AreEqual(expectedCount, BuildingUpgrades.ExpectedSlotCount(b, Crane), what);
            Assert.AreEqual(level, BuildingUpgrades.CurrentLevel(b, Crane), what + ": level");
            Assert.IsTrue(BuildingUpgrades.TryGetPairLevel(b, Crane, out int l) && l == level, what + ": consistent");
            Assert.IsTrue(BuildingUpgrades.IsModelInSync(b, Crane), what + ": in sync");
            Assert.AreEqual(level == 0 ? 0 : expectedCount, Models(b), what + ": crane models (no duplicates)");
            foreach (BuildingSlot s in slots)
            {
                Assert.AreEqual(level > 0, s.IsOccupied, $"{what} {s.SlotId}");
                Assert.AreEqual(level > 0 ? 1 : 0, s.GetComponentsInChildren<BuildingInstance>(true).Length, $"{what} {s.SlotId}: one model at most");
                if (level == 0) continue;
                Assert.AreEqual(level, s.Occupant.BuildingLevel);
                Assert.AreEqual($"Level {level} Repair Crane", s.Occupant.name, $"{what} {s.SlotId}: model");
                Assert.AreEqual(s.InstanceScale, s.Occupant.transform.lossyScale.x / b.transform.lossyScale.x, 1e-6f, $"{what} {s.SlotId}: scale");
            }
        }

        private void KillAllFlaks(BaseController b)
        {
            BaseFlakDefence d = BaseConstruction.GetDefence(b);
            while (d.ConstructedCount > 0) Assert.IsTrue(BaseConstruction.TryDemolishFlak(b));
        }

        private sealed class FakeUnit : IRepairableUnit
        {
            public string OwnerId { get; set; } = BaseController.PlayerOwnerId;
            public RepairUnitCategory Category { get; set; }
            public bool IsAlive { get; set; } = true;
            public float HealthFraction { get; set; } = 0.5f;
            public Vector3 Position { get; set; }
            public void Repair(float f) => HealthFraction = Mathf.Min(1f, HealthFraction + f);
        }

        private sealed class FakeAlliances : IAllianceRelations
        {
            public readonly HashSet<string> Allies = new HashSet<string>();
            public bool AreAllied(string a, string b) => Allies.Contains(b) || Allies.Contains(a);
        }

        private static FakeUnit UnitAt(BaseController b, RepairUnitCategory c, string owner = BaseController.PlayerOwnerId) =>
            new FakeUnit { Category = c, OwnerId = owner, Position = ZonePoint(b) };

        /// <summary>Centre of the right perimeter crane's healing zone (computed from the slot, built or not).</summary>
        internal static Vector3 ZonePoint(BaseController b)
        {
            RepairCraneLayout layout = ConstructionSettings.Load().RepairCraneLayout;
            RepairCraneLayout.Entry entry = layout.ForBaseType(b.GetComponent<BaseFoundation>().BaseType);
            BuildingSlot slot = BuildingUpgrades.FindSlots(b, BuildingType.RepairCrane).First(s => s.SlotId == RepairCraneLayout.RightSlotId);
            Assert.IsTrue(entry.TryGet(slot.SlotId, out RepairCraneLayout.Position p));
            return RepairCraneZones.ComputeFor(b, slot, p, ConstructionSettings.Load().RepairCraneSettings).centre;
        }

        // ------------------------------------------------------------ rules

        [Test]
        public void Rules_Prices_100_200_MaxLevel2_GroupInstallation()
        {
            Assert.AreEqual(BuildingType.RepairCrane, BuildingUpgradeRules.Row2RepairCraneType);
            Assert.AreEqual(11, (int)BuildingType.RepairCrane, "appended after the Detector");
            Assert.AreEqual(2, BuildingUpgradeRules.MaxLevel(Crane));
            Assert.AreEqual(0, BuildingUpgradeRules.StartingLevelOf(Crane), "not built at start");
            Assert.IsTrue(BuildingUpgradeRules.IsGroupInstallation(Crane));
            Assert.IsFalse(BuildingUpgradeRules.IsPairedInstallation(Crane), "not one of the Boxes 4-6 wall pairs");
            Assert.IsFalse(BuildingUpgradeRules.IsConstructible(Crane), "no free construction");
            Assert.IsFalse(BuildingUpgradeRules.HasMaxUpgrade(Crane));
            Assert.IsTrue(BuildingUpgradeRules.TryGetUpgradeCost(Crane, 0, out BuildingUpgradeCost l1));
            Assert.IsTrue(l1.IsGoldOnly); Assert.AreEqual(100, l1.gold);
            Assert.IsTrue(BuildingUpgradeRules.TryGetUpgradeCost(Crane, 1, out BuildingUpgradeCost l2));
            Assert.IsTrue(l2.IsGoldOnly); Assert.AreEqual(200, l2.gold);
            Assert.IsFalse(BuildingUpgradeRules.TryGetUpgradeCost(Crane, 2, out _), "no step beyond L2");
            Assert.AreEqual(100, RepairCraneRules.GoldToL1);
            Assert.AreEqual(200, RepairCraneRules.GoldToL2);
            // Boxes 4-6 unchanged.
            Assert.IsTrue(BuildingUpgradeRules.TryGetUpgradeCost(BuildingType.JammerTower, 0, out BuildingUpgradeCost j));
            Assert.AreEqual(39, j.gold);
            Assert.IsTrue(BuildingUpgradeRules.TryGetUpgradeCost(BuildingType.Detector, 0, out BuildingUpgradeCost d));
            Assert.AreEqual(99, d.gold);
        }

        [Test]
        public void Eligibility_L1_OwnUnits_BoatsNavalOnly_TrainsRailOnly_NoAllies()
        {
            RepairServiceKind[] bases = { RepairServiceKind.None, RepairServiceKind.Naval, RepairServiceKind.Rail };
            foreach (RepairServiceKind s in bases)
            {
                foreach (RepairUnitCategory c in new[] { RepairUnitCategory.GroundTroop, RepairUnitCategory.Helicopter, RepairUnitCategory.Aircraft })
                {
                    Assert.AreEqual(RepairEligibility.Eligible, RepairCraneRules.Evaluate(1, s, c, RepairRelation.Own), $"{c} at {s}");
                    Assert.AreEqual(RepairEligibility.Eligible, RepairCraneRules.Evaluate(2, s, c, RepairRelation.Own), $"{c} at {s} L2");
                    Assert.AreEqual(RepairEligibility.AlliedNeedsLevel2, RepairCraneRules.Evaluate(1, s, c, RepairRelation.Allied), $"allied {c} at L1");
                    Assert.AreEqual(RepairEligibility.Eligible, RepairCraneRules.Evaluate(2, s, c, RepairRelation.Allied), $"allied {c} at L2");
                    Assert.AreEqual(RepairEligibility.NotOwnOrAllied, RepairCraneRules.Evaluate(2, s, c, RepairRelation.Other), "enemy never");
                    Assert.AreEqual(RepairEligibility.NoCranes, RepairCraneRules.Evaluate(0, s, c, RepairRelation.Own), "no cranes");
                }
            }

            Assert.AreEqual(RepairEligibility.Eligible, RepairCraneRules.Evaluate(1, RepairServiceKind.Naval, RepairUnitCategory.Boat, RepairRelation.Own));
            Assert.AreEqual(RepairEligibility.BoatsNeedNavalBase, RepairCraneRules.Evaluate(2, RepairServiceKind.None, RepairUnitCategory.Boat, RepairRelation.Own));
            Assert.AreEqual(RepairEligibility.BoatsNeedNavalBase, RepairCraneRules.Evaluate(2, RepairServiceKind.Rail, RepairUnitCategory.Boat, RepairRelation.Own));
            Assert.AreEqual(RepairEligibility.Eligible, RepairCraneRules.Evaluate(1, RepairServiceKind.Rail, RepairUnitCategory.Train, RepairRelation.Own));
            Assert.AreEqual(RepairEligibility.TrainsNeedRailBase, RepairCraneRules.Evaluate(2, RepairServiceKind.None, RepairUnitCategory.Train, RepairRelation.Own));
            Assert.AreEqual(RepairEligibility.TrainsNeedRailBase, RepairCraneRules.Evaluate(2, RepairServiceKind.Naval, RepairUnitCategory.Train, RepairRelation.Own));
            Assert.AreEqual(RepairEligibility.Eligible, RepairCraneRules.Evaluate(2, RepairServiceKind.Naval, RepairUnitCategory.Boat, RepairRelation.Allied), "allied boats at a Naval base, L2");
            Assert.AreEqual(RepairEligibility.AlliedNeedsLevel2, RepairCraneRules.Evaluate(1, RepairServiceKind.Rail, RepairUnitCategory.Train, RepairRelation.Allied));
        }

        [Test]
        public void Relation_NoAllianceSystem_NobodyIsAllied_SeamEnablesAllies()
        {
            Assert.IsNull(RepairCraneService.Alliances, "no alliance system yet");
            Assert.AreEqual(RepairRelation.Own, RepairCraneService.ResolveRelation("PLAYER", "PLAYER"));
            Assert.AreEqual(RepairRelation.Other, RepairCraneService.ResolveRelation("PLAYER", "AI_1"));
            Assert.AreEqual(RepairRelation.Other, RepairCraneService.ResolveRelation("PLAYER", null));
            var fake = new FakeAlliances();
            fake.Allies.Add("AI_1");
            RepairCraneService.Alliances = fake;
            Assert.AreEqual(RepairRelation.Allied, RepairCraneService.ResolveRelation("PLAYER", "AI_1"));
            Assert.AreEqual(RepairRelation.Other, RepairCraneService.ResolveRelation("PLAYER", "AI_2"));
        }

        [Test]
        public void Settings_ApprovedDefaults_Referenced()
        {
            // Refinement phase 2: 2% of max HP per MINUTE (full repair in 50 minutes) and an 8 x 4 tile rectangle.
            Assert.AreEqual(0.02f, RepairCraneSettings.DefaultRepairFractionPerMinute, 0f, "approved 2% of max HP per minute");
            Assert.AreEqual(3000f, RepairCraneSettings.SecondsForFullRepair(null), 0.5f, "full recovery takes 50 minutes");
            Assert.AreEqual(8f, RepairCraneSettings.DefaultZoneLengthTiles, 0f);
            Assert.AreEqual(4f, RepairCraneSettings.DefaultZoneBreadthTiles, 0f);
            Assert.IsNotNull(_settings.RepairCraneSettings, "ConstructionSettings references the repair settings");
            Assert.AreEqual(0.02f, _settings.RepairCraneSettings.RepairFractionPerMinute, 0f);
            Assert.AreEqual(0.02f / 60f, _settings.RepairCraneSettings.RepairFractionPerSecond, 1e-9f);
            Assert.AreEqual(8f, _settings.RepairCraneSettings.ZoneLengthTiles, 0f);
            Assert.AreEqual(4f, _settings.RepairCraneSettings.ZoneBreadthTiles, 0f);
            Assert.AreEqual(0.02f / 60f, RepairCraneSettings.FractionPerSecond(null), 1e-9f, "fallback without an asset");
        }

        // ------------------------------------------------------------ layout and slots

        [Test]
        public void Layout_TwoCranesPerBase_ThreeOnNavalAndRail_ServiceOnlyOnItsVariants()
        {
            RepairCraneLayout layout = _settings.RepairCraneLayout;
            Assert.IsNotNull(layout);
            Assert.AreEqual(9, layout.Entries.Count, "one entry per base type");
            foreach (var (type, cranes, service) in Variants)
            {
                RepairCraneLayout.Entry e = layout.ForBaseType(type);
                Assert.IsNotNull(e, type);
                Assert.IsTrue(e.Validate(out string err), err);
                Assert.AreEqual(service, e.service, type);
                Assert.AreEqual(cranes, e.CraneCount, type);
                Assert.AreEqual(service, layout.ServiceFor(type));
                Assert.AreEqual(0.1125f, e.perimeterScale, 1e-6f, "1.25x the Box 7 perimeter scale (0.09)");
                if (service != RepairServiceKind.None) Assert.AreEqual(0.1375f, e.serviceScale, 1e-6f, "1.25x the Box 7 service scale (0.11)");
                Assert.AreEqual(e.right.localPosition.x, -e.left.localPosition.x, 1e-6f, "mirrored about the entrance axis");
                // Refinement phase 2: beside the base (outside the side walls), not in front of the entrance.
                Assert.Greater(Mathf.Abs(e.right.localPosition.x), 0.52f, "outside the side wall, clear of the entrance approach");
                Assert.Less(e.right.localPosition.z, 0.3f, "alongside the base, not in front of it");
                Assert.IsTrue(e.right.zoneFollowsWall && e.left.zoneFollowsWall, "perimeter zones follow the curved wall");
                Assert.That(Mathf.Abs(e.right.yawDegrees), Is.InRange(70f, 90f), "tangent to the wall beside the base");
                if (service != RepairServiceKind.None) Assert.IsFalse(e.serviceCrane.zoneFollowsWall, "service cranes keep a straight zone");
                if (service == RepairServiceKind.Naval)
                {
                    Assert.AreEqual(RepairCraneLayout.NavalSlotId, e.serviceCrane.slotId);
                    Assert.AreEqual(RepairCraneSeat.Water, e.serviceCrane.seat, "the dock crane stands in the water");
                }

                if (service == RepairServiceKind.Rail)
                {
                    Assert.AreEqual(RepairCraneLayout.RailSlotId, e.serviceCrane.slotId);
                    Assert.AreEqual(RepairCraneSeat.Terrain, e.serviceCrane.seat, "the track crane stands beside the tracks");
                }
            }

            Assert.AreEqual(RepairServiceKind.None, layout.ServiceFor("Unknown Type"));
        }

        [Test]
        public void Foundations_HaveExactlyTheirCraneSlots_FollowingTheBaseRotation()
        {
            foreach (var (type, cranes, service) in Variants)
            {
                BaseController b = NewBase(type);
                b.transform.rotation = Quaternion.Euler(0f, 137f, 0f);
                List<BuildingSlot> slots = BuildingUpgrades.FindSlots(b, Crane);
                Assert.AreEqual(cranes, slots.Count, type);
                Assert.AreEqual(cranes, b.GetComponent<BaseBuildingState>().Slots.Count(s => s.Accepts(Crane)), type + ": no extra crane slots");
                Assert.AreEqual(RepairCraneLayout.RightSlotId, slots[0].SlotId);
                Assert.AreEqual(RepairCraneLayout.LeftSlotId, slots[1].SlotId);
                if (cranes == 3) Assert.AreEqual(RepairCraneLayout.ServiceSlotId(service), slots[2].SlotId);
                Assert.AreEqual(service == RepairServiceKind.Naval, b.GetComponent<BaseBuildingState>().FindSlot(RepairCraneLayout.NavalSlotId) != null, type + ": dock crane only on Naval variants");
                Assert.AreEqual(service == RepairServiceKind.Rail, b.GetComponent<BaseBuildingState>().FindSlot(RepairCraneLayout.RailSlotId) != null, type + ": track crane only on Rail variants");
                foreach (BuildingSlot s in slots)
                {
                    Assert.IsTrue(s.transform.IsChildOf(b.transform), "slots follow the base transform");
                    Assert.IsTrue(BuildingUpgrades.TryGetCranePosition(b, s, out RepairCraneLayout.Position p));
                    Assert.AreEqual(p.localPosition.x, b.transform.InverseTransformPoint(s.transform.position).x, 1e-4f, "rotation-invariant local position");
                }

                Assert.AreEqual(service, RepairCraneService.ServiceOf(b));
            }
        }

        // ------------------------------------------------------------ purchases

        [Test]
        public void Purchase_L1_100Gold_Once_BuildsEveryCrane_L2_200Gold_ReplacesInPlace()
        {
            foreach (var (type, cranes, _) in new[] { Variants[0], Variants[3], Variants[6], Variants[8] })
            {
                BaseController b = NewBase(type);
                AssertCranes(b, cranes, 0, type + " start");
                SetGold(1000);
                BuildingUpgradeQuote q = BuildingUpgrades.Evaluate(b, Crane);
                Assert.AreEqual(BuildingUpgradeResult.Available, q.status);
                Assert.AreEqual(100, q.cost.gold);
                Assert.AreEqual(cranes, q.installationCount);
                Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(b, Crane, 0));
                Assert.AreEqual(900, Bal(G), type + ": 100 Gold charged once for all cranes");
                AssertCranes(b, cranes, 1, type + " L1");
                var l1Models = BuildingUpgrades.FindSlots(b, Crane).Select(s => s.Occupant.gameObject).ToList();

                Assert.AreEqual(200, BuildingUpgrades.Evaluate(b, Crane).cost.gold);
                Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(b, Crane, 1));
                Assert.AreEqual(700, Bal(G), type + ": 200 Gold charged once");
                AssertCranes(b, cranes, 2, type + " L2");
                Assert.IsTrue(l1Models.All(m => m == null), "the L1 models were replaced, not kept beside the L2 ones");

                BuildingUpgradeQuote max = BuildingUpgrades.Evaluate(b, Crane);
                Assert.AreEqual(BuildingUpgradeResult.AtMaximumLevel, max.status);
                Assert.AreEqual(BuildingUpgradeResult.AtMaximumLevel, BuildingUpgrades.TryUpgrade(b, Crane));
                Assert.AreEqual(700, Bal(G), "nothing charged at MAX");
                AssertCranes(b, cranes, 2, type + " still L2");
            }
        }

        [Test]
        public void Purchase_DuplicateOrStale_Refused_NoDoubleCharge()
        {
            BaseController b = NewBase("Naval");
            SetGold(1000);
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(b, Crane, 0));
            AssertCranes(b, 3, 1, "L1");
            // The menu passes the level it showed: a repeated L1 -> L2 click after the upgrade went through is stale.
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(b, Crane, 1));
            Assert.AreEqual(BuildingUpgradeResult.LevelChanged, BuildingUpgrades.TryUpgrade(b, Crane, 1), "a second click for the same upgrade is refused");
            Assert.AreEqual(700, Bal(G), "charged once per purchase");
            AssertCranes(b, 3, 2, "after duplicate");
        }

        [Test]
        public void Purchase_ThirdCraneFails_RollsBackAll_Refunds()
        {
            BaseController b = NewBase("Rail");
            SetGold(500);
            BuildingUpgrades.PairSlotFaultIndexForTests = 2; // the track crane
            LogAssertExpect();
            Assert.AreEqual(BuildingUpgradeResult.ReplacementFailed, BuildingUpgrades.TryUpgrade(b, Crane, 0));
            Assert.AreEqual(500, Bal(G), "refunded");
            AssertCranes(b, 3, 0, "rolled back");

            Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(b, Crane, 0));
            BuildingUpgrades.PairSlotFaultIndexForTests = 1;
            LogAssertExpect();
            Assert.AreEqual(BuildingUpgradeResult.ReplacementFailed, BuildingUpgrades.TryUpgrade(b, Crane, 1));
            Assert.AreEqual(400, Bal(G), "the failed L2 upgrade was refunded");
            AssertCranes(b, 3, 1, "L1 models restored on every crane");
        }

        private static void LogAssertExpect() =>
            UnityEngine.TestTools.LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("RepairCrane pair purchase .* failed"));

        [Test]
        public void Purchase_Ownership_FallenBase_Gold_Mismatch()
        {
            BaseController neutral = NewBase("Tank", owner: null);
            SetGold(1000);
            Assert.AreEqual(BuildingUpgradeResult.NotOwned, BuildingUpgrades.TryUpgrade(neutral, Crane));
            BaseController poor = NewBase("Heli");
            SetGold(99);
            Assert.AreEqual(BuildingUpgradeResult.InsufficientGold, BuildingUpgrades.TryUpgrade(poor, Crane));
            Assert.AreEqual(99, Bal(G));
            BaseController fallen = NewBase("Air");
            KillAllFlaks(fallen);
            SetGold(1000);
            Assert.AreEqual(BuildingUpgradeResult.BaseDestroyed, BuildingUpgrades.TryUpgrade(fallen, Crane));
            Assert.AreEqual(1000, Bal(G));

            // A missing crane (e.g. destroyed) blocks further purchases until the group is consistent again.
            BaseController mixed = NewBase("Naval");
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(mixed, Crane));
            BuildingPlacement.Remove(mixed.GetComponent<BaseBuildingState>().FindSlot(RepairCraneLayout.NavalSlotId));
            Assert.AreEqual(BuildingUpgradeResult.PairMismatch, BuildingUpgrades.Evaluate(mixed, Crane).status);
            Assert.AreEqual(0, BuildingUpgrades.CurrentLevel(mixed, Crane), "the lowest crane counts");
        }

        [Test]
        public void Purchase_LeavesOtherRow2BuildingsUntouched()
        {
            BaseController b = NewBase("Naval");
            SetGold(10_000);
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(b, BuildingType.JammerTower));
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(b, Crane));
            Assert.AreEqual(1, BuildingUpgrades.CurrentLevel(b, BuildingType.JammerTower));
            Assert.AreEqual(0, BuildingUpgrades.CurrentLevel(b, BuildingType.SightTower));
            Assert.AreEqual(0, BuildingUpgrades.CurrentLevel(b, BuildingType.MilitaryOffice));
            Assert.AreEqual(2, b.GetComponentsInChildren<BuildingInstance>(true).Count(i => i.Type == BuildingType.JammerTower));
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(b, BuildingType.JammerTower));
            Assert.AreEqual(1, BuildingUpgrades.CurrentLevel(b, Crane), "a Jammer upgrade does not touch the cranes");
            AssertCranes(b, 3, 1, "cranes");
        }

        // ------------------------------------------------------------ repair service

        [Test]
        public void Service_Eligibility_OnRealBases()
        {
            BaseController tank = NewBase("Tank"), naval = NewBase("Naval"), rail = NewBase("Rail");
            Assert.AreEqual(RepairEligibility.NoCranes, RepairCraneService.Evaluate(tank, UnitAt(tank, RepairUnitCategory.GroundTroop)));
            SetGold(10_000);
            foreach (BaseController b in new[] { tank, naval, rail }) Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(b, Crane));

            Assert.AreEqual(RepairEligibility.Eligible, RepairCraneService.Evaluate(tank, UnitAt(tank, RepairUnitCategory.GroundTroop)));
            Assert.AreEqual(RepairEligibility.Eligible, RepairCraneService.Evaluate(tank, UnitAt(tank, RepairUnitCategory.Helicopter)));
            Assert.AreEqual(RepairEligibility.Eligible, RepairCraneService.Evaluate(tank, UnitAt(tank, RepairUnitCategory.Aircraft)));
            Assert.AreEqual(RepairEligibility.BoatsNeedNavalBase, RepairCraneService.Evaluate(tank, UnitAt(tank, RepairUnitCategory.Boat)));
            Assert.AreEqual(RepairEligibility.TrainsNeedRailBase, RepairCraneService.Evaluate(tank, UnitAt(tank, RepairUnitCategory.Train)));
            Assert.AreEqual(RepairEligibility.Eligible, RepairCraneService.Evaluate(naval, UnitAt(naval, RepairUnitCategory.Boat)));
            Assert.AreEqual(RepairEligibility.TrainsNeedRailBase, RepairCraneService.Evaluate(naval, UnitAt(naval, RepairUnitCategory.Train)));
            Assert.AreEqual(RepairEligibility.Eligible, RepairCraneService.Evaluate(rail, UnitAt(rail, RepairUnitCategory.Train)));
            Assert.AreEqual(RepairEligibility.BoatsNeedNavalBase, RepairCraneService.Evaluate(rail, UnitAt(rail, RepairUnitCategory.Boat)));

            // Allies: never without an alliance system; with one, only at L2.
            FakeUnit ally = UnitAt(tank, RepairUnitCategory.GroundTroop, "AI_ALLY");
            Assert.AreEqual(RepairEligibility.NotOwnOrAllied, RepairCraneService.Evaluate(tank, ally));
            var alliances = new FakeAlliances();
            alliances.Allies.Add("AI_ALLY");
            RepairCraneService.Alliances = alliances;
            Assert.AreEqual(RepairEligibility.AlliedNeedsLevel2, RepairCraneService.Evaluate(tank, ally));
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(tank, Crane));
            Assert.AreEqual(RepairEligibility.Eligible, RepairCraneService.Evaluate(tank, ally));
            Assert.AreEqual(RepairEligibility.NotOwnOrAllied, RepairCraneService.Evaluate(tank, UnitAt(tank, RepairUnitCategory.GroundTroop, "AI_ENEMY")));

            // Invalid / out of range.
            Assert.AreEqual(RepairEligibility.InvalidUnit, RepairCraneService.Evaluate(tank, new FakeUnit { HealthFraction = 1f, Position = tank.transform.position }));
            Assert.AreEqual(RepairEligibility.InvalidUnit, RepairCraneService.Evaluate(tank, new FakeUnit { IsAlive = false, Position = tank.transform.position }));
            var far = UnitAt(tank, RepairUnitCategory.GroundTroop);
            far.Position = tank.transform.TransformPoint(new Vector3(0f, 0f, 3f));
            Assert.AreEqual(RepairEligibility.OutOfRange, RepairCraneService.Evaluate(tank, far));
        }

        [Test]
        public void Service_Sessions_Repair_OneBaseAtATime_EndOnCompletion()
        {
            BaseController a = NewBase("Tank"), b = NewBase("Heli");
            SetGold(10_000);
            BuildingUpgrades.TryUpgrade(a, Crane);
            BuildingUpgrades.TryUpgrade(b, Crane);
            FakeUnit unit = UnitAt(a, RepairUnitCategory.GroundTroop);
            unit.HealthFraction = 0.9f;
            var ended = new List<RepairCraneService.EndReason>();
            RepairCraneService.SessionEnded += (u, c, e, r) => ended.Add(r);
            try
            {
                Assert.AreEqual(RepairEligibility.Eligible, RepairCraneService.TryBeginRepair(a, unit));
                Assert.AreEqual(RepairEligibility.AlreadyRepairing, RepairCraneService.TryBeginRepair(a, unit), "no duplicate session");
                unit.Position = b.transform.position;
                Assert.AreEqual(RepairEligibility.AlreadyRepairing, RepairCraneService.TryBeginRepair(b, unit), "one base at a time");
                unit.Position = ZonePoint(a);
                RepairCraneService.Tick(60f);
                Assert.AreEqual(0.9f + RepairCraneSettings.DefaultRepairFractionPerMinute, unit.HealthFraction, 1e-5f, "2% per minute");
                RepairCraneService.Tick(600f);
                Assert.AreEqual(1f, unit.HealthFraction, 1e-6f);
                Assert.IsFalse(RepairCraneService.IsRepairing(unit));
                CollectionAssert.AreEqual(new[] { RepairCraneService.EndReason.Completed }, ended);
            }
            finally
            {
                RepairCraneService.ClearAll();
            }
        }

        [Test]
        public void Service_StopsOnCapture_Destruction_FallenBase_CraneLoss()
        {
            SetGold(10_000);
            BaseController captured = NewBase("Tank"), destroyed = NewBase("Heli"), fallen = NewBase("Air"), lost = NewBase("Naval");
            foreach (BaseController b in new[] { captured, destroyed, fallen, lost }) BuildingUpgrades.TryUpgrade(b, Crane);
            FakeUnit u1 = UnitAt(captured, RepairUnitCategory.GroundTroop), u2 = UnitAt(destroyed, RepairUnitCategory.Helicopter),
                u3 = UnitAt(fallen, RepairUnitCategory.Aircraft), u4 = UnitAt(lost, RepairUnitCategory.Boat);
            Assert.AreEqual(RepairEligibility.Eligible, RepairCraneService.TryBeginRepair(captured, u1));
            Assert.AreEqual(RepairEligibility.Eligible, RepairCraneService.TryBeginRepair(destroyed, u2));
            Assert.AreEqual(RepairEligibility.Eligible, RepairCraneService.TryBeginRepair(fallen, u3));
            Assert.AreEqual(RepairEligibility.Eligible, RepairCraneService.TryBeginRepair(lost, u4));
            Assert.AreEqual(4, RepairCraneService.ActiveCount);

            captured.SetOwner("AI_ENEMY"); // OwnerChanged cancels at once
            Assert.IsFalse(RepairCraneService.IsRepairing(u1), "capture ends the session immediately");
            Assert.AreEqual(RepairEligibility.BaseUnavailable, RepairCraneService.TryBeginRepair(captured, u1), "and no new session at an enemy base");

            // Destroyed base: BaseController.BaseDestroyed cancels in Play mode; the per-tick re-check ends it in any case.
            Assert.AreEqual(1, RepairCraneService.CancelBase(destroyed), "the destroy handler cancels exactly that base's session");
            Assert.AreEqual(RepairEligibility.Eligible, RepairCraneService.TryBeginRepair(destroyed, u2));
            Object.DestroyImmediate(destroyed.gameObject);
            RepairCraneService.Tick(1f);
            Assert.IsFalse(RepairCraneService.IsRepairing(u2), "a destroyed base repairs nothing");

            KillAllFlaks(fallen);
            BuildingPlacement.Remove(lost.GetComponent<BaseBuildingState>().FindSlot(RepairCraneLayout.NavalSlotId));
            float h3 = u3.HealthFraction, h4 = u4.HealthFraction;
            RepairCraneService.Tick(1f);
            Assert.AreEqual(h3, u3.HealthFraction, 0f, "a fallen base repairs nothing");
            Assert.AreEqual(h4, u4.HealthFraction, 0f, "losing the dock crane (group inconsistent -> level 0) stops boat repairs");
            Assert.AreEqual(0, RepairCraneService.ActiveCount);
        }
    }
}
