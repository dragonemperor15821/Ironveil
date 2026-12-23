using System.Collections.Generic;
using System.Linq;
using Ironveil.Economy;
using Ironveil.Units.Tests;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Ironveil.Aircraft.Tests
{
    /// <summary>
    /// Half-Time Builds (Row 2 Box 9) for aircraft: one purchase halves the timer the aircraft line really runs on, at every
    /// owned aircraft base, beside the Flak or troop in production, once per purchase. Real assets, prices and durations.
    /// </summary>
    public class AircraftHalfTimeTests : UnitTestFixture
    {
        private AircraftCatalog catalog;

        [SetUp]
        public void SetUpAircraft()
        {
            catalog = AircraftCatalog.Load();
            AircraftGroups.Clear();
            Grant(ResourceType.Iron, 1000000000);
            Grant(ResourceType.Aluminium, 1000000000);
            Grant(ResourceType.Concrete, 100000000);
            Grant(ResourceType.Fuel, 1000000);
            Grant(ResourceType.Military, 1000000);
            Grant(ResourceType.Gold, 1000);
        }

        [TearDown]
        public void TearDownAircraft()
        {
            AircraftGroups.Clear();
            foreach (GroundUnit u in Object.FindObjectsByType<GroundUnit>(FindObjectsInactive.Include)) Object.DestroyImmediate(u.gameObject);
        }

        private BaseAircraftProduction Order(BaseController b, string id, int count = 1)
        {
            for (int i = 0; i < count; i++) Assert.AreEqual(UnitProductionResult.Started, BaseAircraftProduction.TryStart(b, catalog.Find(id), resources), id);
            return BaseAircraftProduction.Of(b);
        }

        private HalfTimeBuildResult Buy(BaseController b) => HalfTimeBuilds.TryAccelerate(b, resources);

        private static IEnumerable<string> Ids() => AircraftCatalog.Load().entries.Where(e => e?.definition != null).Select(e => e.definition.unitId);

        [TestCaseSource(nameof(Ids))]
        public void EveryAircraft_FullTimeWithoutIt_ExactlyHalfWithIt(string id)
        {
            double full = catalog.Find(id).productionSeconds;
            BaseAircraftProduction normal = Order(NewBase("Air"), id);
            Assert.AreEqual(0, normal.Tick(full - 0.01), "inactive: not before its normal time");
            Assert.AreEqual(1, normal.Tick(0.01), "inactive: at its normal time");

            BaseController b = NewBase("Air");
            BaseAircraftProduction line = Order(b, id);
            long gold = Bal(ResourceType.Gold);
            Assert.AreEqual(HalfTimeBuildResult.Accelerated, Buy(b));
            Assert.AreEqual(gold - HalfTimeBuildRules.GoldCost(full), Bal(ResourceType.Gold), "the troops' price table");
            Assert.AreEqual(full / 2, line.Current.RemainingSeconds, 1e-6);
            Assert.AreEqual(0, line.Tick(full / 2 - 0.01), "the production timer itself: not before half the time");
            Assert.AreEqual(1, line.Tick(0.01), "the production timer itself: at half the time");
            Assert.AreEqual(1, line.ProducedCount);
        }

        [Test]
        public void OnlyTheAircraftInProduction_OncePerPurchase_WaitingOrdersKeepTheirTime()
        {
            BaseController b = NewBase("Air");
            BaseAircraftProduction line = Order(b, "p47", 2);
            Order(b, "me262");
            BaseAircraftProduction.Order head = line.Current;
            line.Tick(20.0); // 80 of 100 s left
            Assert.AreEqual(HalfTimeBuildResult.Accelerated, Buy(b));
            for (int i = 0; i < 5; i++) HalfTimeBuilds.Evaluate(b, resources); // looking at it changes nothing
            line.Tick(0.0);
            Assert.AreEqual(40.0, head.RemainingSeconds, 1e-6, "halved once");
            Assert.AreSame(head, line.Current);
            Assert.AreEqual(3, line.Count);
            Assert.AreEqual(100.0, line.Orders[1].RemainingSeconds, 1e-6);
            Assert.AreEqual(210.0, line.Orders[2].RemainingSeconds, 1e-6);

            Assert.AreEqual(1, line.Tick(40.0));
            Assert.AreEqual(100.0, line.Current.RemainingSeconds, 1e-6, "the next aircraft starts with its full time");
            Assert.AreEqual(HalfTimeBuildResult.Accelerated, Buy(b), "a new purchase serves the new aircraft");
            Assert.AreEqual(1, line.Tick(50.0));
            Assert.AreEqual(0, line.Tick(209.9));
            Assert.AreEqual(1, line.Tick(0.1));
        }

        [Test]
        public void EveryOwnedAircraftBase_CapturedOnesToo_EachOnItsOwn()
        {
            var lines = new List<BaseAircraftProduction>();
            foreach (string type in new[] { "Air", "Air Naval", "Air Rail" })
            {
                BaseController b = NewBase(type);
                b.SetOwner("TEST_ENEMY");
                Assert.AreEqual(HalfTimeBuildResult.NotOwned, HalfTimeBuilds.Evaluate(b, resources).status, type);
                b.SetOwner(BaseController.PlayerOwnerId);
                lines.Add(Order(b, "p47", 2));
            }

            for (int i = 0; i < lines.Count; i++)
            {
                Assert.AreEqual(HalfTimeBuildResult.Accelerated, Buy(lines[i].Controller));
                for (int k = 0; k < lines.Count; k++) Assert.AreEqual(k <= i ? 50.0 : 100.0, lines[k].Current.RemainingSeconds, 1e-6, $"base {k} after purchase {i}");
            }

            foreach (BaseAircraftProduction line in lines)
            {
                Assert.AreEqual(1, line.Tick(50.0));
                Assert.AreEqual(1, line.Count);
            }
        }

        [Test]
        public void TroopAndAircraftTogether_OnePurchaseHalvesBothOnce()
        {
            BaseController b = NewBase("Air");
            BaseAircraftProduction line = Order(b, "p47");
            UnitDefinition troop = TroopFor(b);
            Assert.AreEqual(ProductionQueueResult.Accepted, ProductionQueueManager.AddTroopOrder(b, troop, 2, resources).result);
            ProductionQueueManager.Process(b);
            BaseUnitProduction troops = UnitProductionRules.GetQueue(b);
            troops.Tick(0.0);
            double troopTime = troops.CurrentRemainingSeconds;

            HalfTimeBuildQuote q = HalfTimeBuilds.Evaluate(b, resources);
            Assert.AreEqual(ConstructionItemKind.Troop, q.kind);
            Assert.AreEqual(line.Current.Definition.displayName, q.alsoLabel);
            Assert.AreEqual(HalfTimeBuildRules.GoldCost(System.Math.Max(troopTime, 100.0)), q.goldCost, "one price: the longer remaining time");
            long gold = Bal(ResourceType.Gold);
            Assert.AreEqual(HalfTimeBuildResult.Accelerated, Buy(b));
            Assert.AreEqual(gold - q.goldCost, Bal(ResourceType.Gold), "charged once");
            Assert.AreEqual(troopTime / 2, troops.CurrentRemainingSeconds, 1e-6);
            Assert.AreEqual(50.0, line.Current.RemainingSeconds, 1e-6);
        }

        [Test]
        public void FlakAndAircraftTogether_OnePurchaseHalvesBothOnce()
        {
            BaseController b = NewBase("Air");
            BaseAircraftProduction line = Order(b, "p47");
            Assert.AreEqual(FlakConstructionResult.Started, BaseConstruction.TryStartFlakConstruction(b));
            BaseFlakConstruction flaks = BaseConstruction.GetConstructionQueue(b);
            double flakTime = flaks.CurrentRemainingSeconds;
            Assert.AreEqual(ConstructionItemKind.Flak, HalfTimeBuilds.Evaluate(b, resources).kind);
            Assert.AreEqual(HalfTimeBuildResult.Accelerated, Buy(b));
            Assert.AreEqual(flakTime / 2, flaks.CurrentRemainingSeconds, 1e-6);
            Assert.AreEqual(50.0, line.Current.RemainingSeconds, 1e-6);
        }

        [Test]
        public void Refusals_ChargeNothing_ChangeNothing()
        {
            BaseController b = NewBase("Air");
            Assert.AreEqual(HalfTimeBuildResult.NothingUnderConstruction, Buy(b), "no aircraft line yet");
            BaseAircraftProduction line = Order(b, "p47");
            Assert.IsTrue(resources.TrySpend(ResourceType.Gold, Bal(ResourceType.Gold) - 1, out _));
            Assert.AreEqual(HalfTimeBuildResult.InsufficientGold, Buy(b));
            Assert.AreEqual(1, Bal(ResourceType.Gold));
            Assert.AreEqual(100.0, line.Current.RemainingSeconds, 1e-9);

            Assert.IsTrue(line.CancelActive(catalog.Find("p47")));
            Assert.AreEqual(HalfTimeBuildResult.NothingUnderConstruction, Buy(b), "an empty line");
            Assert.AreEqual(1, Bal(ResourceType.Gold));
        }

        [Test]
        public void MenuText_ShowsTheAircraft_FromTheSameTimer()
        {
            BaseController b = NewBase("Air");
            BaseAircraftProduction line = Order(b, "p47");
            var rows = new List<KeyValuePair<string, string>>();
            BaseMenuServiceOption.BuildHalfTimeContent(null, HalfTimeBuilds.Evaluate(b, resources), rows);
            Assert.AreEqual(line.Current.Definition.displayName, rows.Single(r => r.Key == "Item").Value);
            Assert.AreEqual("1m 40s", rows.Single(r => r.Key == "Remaining").Value);
            Assert.AreEqual(HalfTimeBuildResult.Accelerated, Buy(b));
            Assert.AreEqual(50.0, BaseAircraftProduction.Evaluate(b, line.Current.Definition, resources).currentRemainingSeconds, 1e-6, "the hangar menu's figure");
            Assert.AreEqual(0.5f, line.Current.Progress, 1e-4f, "the progress bar");

            Assert.AreEqual(FlakConstructionResult.Started, BaseConstruction.TryStartFlakConstruction(b));
            BaseMenuServiceOption.BuildHalfTimeContent(null, HalfTimeBuilds.Evaluate(b, resources), rows);
            StringAssert.EndsWith("50s -> 25s", rows.Single(r => r.Key == "Also halved").Value);
        }

        private UnitDefinition TroopFor(BaseController b) =>
            UnitCatalog.Load().units.First(u => u != null && ProductionQueueRules.UsesSharedQueue(u) &&
                                                UnitProductionRules.Evaluate(b, u, resources).status == UnitProductionResult.Available);
    }
}
