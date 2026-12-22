using System.Collections.Generic;
using Ironveil.Units.Tests;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Ironveil.Economy.Tests
{
    /// <summary>
    /// 2026-12-22 (approved): every owned Air / Air Naval / Air Rail base adds 100 Fuel per second (+500 per 5 s tick) to Fuel
    /// production. Counted from the scene on capture, loss and destruction, never twice, multiplied by the Fuel boost,
    /// storage unchanged. Edit mode with real base foundations and the real resource configuration.
    /// </summary>
    public class AirBaseFuelProductionTests : UnitTestFixture
    {
        private const string Foe = "TEST_ENEMY";
        private const long BaseTick = 5000; // HomeBaseResourceConfig: Fuel +5,000 per 5 s

        [SetUp]
        public void SetUpFuel()
        {
            AirBaseFuelProduction.Attach();
            AirBaseFuelProduction.Recalculate(resources);
        }

        [TearDown]
        public void TearDownFuel() => AirBaseFuelProduction.Detach();

        private long Tick => resources.Ledger.GetEffectiveReplenishAmount(ResourceType.Fuel);

        [Test]
        public void Calculation_100FuelPerSecondPerBase_At_1_10_25_50_100Bases()
        {
            var expected = new Dictionary<int, long> { { 0, 0 }, { 1, 100 }, { 10, 1000 }, { 25, 2500 }, { 50, 5000 }, { 100, 10000 } };
            foreach (KeyValuePair<int, long> kv in expected)
            {
                Assert.AreEqual(kv.Value, AirBaseFuelProduction.FuelPerSecond(kv.Key), kv.Key + " bases");
                Assert.AreEqual(kv.Value * 5, AirBaseFuelProduction.BonusPerTickFor(kv.Key, 5000), kv.Key + " bases, per 5 s tick");
                long total = BaseTick + kv.Value * 5;
                Debug.Log($"[AirFuel] {kv.Key} owned air bases: {total / 5:N0} Fuel/s (+{total:N0} per 5 s), boosted {2 * total / 5:N0}/s");
            }

            Assert.AreEqual(0, AirBaseFuelProduction.FuelPerSecond(-3));
            CollectionAssert.AreEquivalent(new[] { TroopBaseType.Air, TroopBaseType.AirNaval, TroopBaseType.AirRail }, AirBaseFuelProduction.EligibleTypes);
        }

        [Test]
        public void OwnedAirBases_AddFuel_OtherTypesDoNot_CaptureLossAndDestructionUpdateIt_NeverTwice()
        {
            Assert.AreEqual(BaseTick, Tick, "no air base yet");
            BaseController air = NewBase("Air"), naval = NewBase("Air Naval"), rail = NewBase("Air Rail");
            NewBase("Tank");
            NewBase("Heli");
            NewBase("Naval");
            Assert.AreEqual(3, AirBaseFuelProduction.CountedBases, "only the three aircraft-capable bases (recounted on each capture)");
            Assert.AreEqual(BaseTick + 3 * 500, Tick, "+100/s each");

            air.SetOwner(Foe); // lost
            Assert.AreEqual(BaseTick + 2 * 500, Tick);
            air.SetOwner(BaseController.PlayerOwnerId); // captured back
            Assert.AreEqual(BaseTick + 3 * 500, Tick);

            for (int i = 0; i < 5; i++) AirBaseFuelProduction.Recalculate(resources);
            Assert.AreEqual(BaseTick + 3 * 500, Tick, "recounting replaces, never adds");

            BaseController foeAir = NewBase("Air");
            foeAir.SetOwner(Foe);
            Assert.AreEqual(BaseTick + 3 * 500, Tick, "a base someone else owns adds nothing");

            // Destroyed (New World): BaseController.OnDestroy raises BaseDestroyed in play mode (the in-scene probe covers
            // that); edit mode does not run OnDestroy, so the handler's own path is called: recount without the dying base.
            AirBaseFuelProduction.Recalculate(resources, rail);
            created.Remove(rail.gameObject);
            Object.DestroyImmediate(rail.gameObject);
            Assert.AreEqual(2, AirBaseFuelProduction.CountedBases);
            Assert.AreEqual(BaseTick + 2 * 500, Tick);
            AirBaseFuelProduction.Recalculate(resources);
            Assert.AreEqual(2, AirBaseFuelProduction.CountedBases, "and stays gone afterwards");
            Assert.IsNotNull(naval);
        }

        [Test]
        public void TenOwnedAirBases_ProduceThroughTheLedger_BoostDoublesTheWholeTick_StorageUnchanged()
        {
            Assert.IsTrue(resources.TryGetCapacity(ResourceType.Fuel, out long capacityBefore));
            for (int i = 0; i < 10; i++) NewBase(i % 3 == 0 ? "Air Naval" : i % 3 == 1 ? "Air Rail" : "Air");
            Assert.AreEqual(10, AirBaseFuelProduction.CountedBases);
            Assert.AreEqual(BaseTick + 10 * 500, Tick, "2,000 Fuel/s");
            Assert.IsTrue(resources.TryGetCapacity(ResourceType.Fuel, out long capacity));
            Assert.AreEqual(ResourceStorageExpansion.IsAttached ? capacityBefore + 10 * 1000 : capacityBefore, capacity, "storage: only the existing rule, nothing new");

            ResourceLedger ledger = resources.Ledger;
            Assert.IsTrue(ledger.TrySpend(ResourceType.Fuel, ledger.GetBalance(ResourceType.Fuel)));
            ledger.Advance(System.TimeSpan.FromSeconds(5));
            Assert.AreEqual(10000, ledger.GetBalance(ResourceType.Fuel), "one 5 s tick: 5,000 + 10 x 500");
            Assert.IsTrue(ledger.TrySetReplenishMultiplier(ResourceType.Fuel, 2, out _));
            ledger.Advance(System.TimeSpan.FromSeconds(5));
            Assert.AreEqual(30000, ledger.GetBalance(ResourceType.Fuel), "boosted tick doubles configured amount and bonus");
            Assert.IsTrue(ledger.TrySetReplenishMultiplier(ResourceType.Fuel, 1, out _));

            Assert.AreEqual(0, ledger.GetReplenishBonus(ResourceType.Iron), "only Fuel");
            Assert.IsFalse(ledger.TrySetReplenishBonus(ResourceType.Gold, 10, out ResourceTransactionResult r), "Gold does not replenish");
            Assert.AreEqual(ResourceTransactionResult.InvalidAmount, r);
            Assert.IsFalse(ledger.TrySetReplenishBonus(ResourceType.Fuel, -1, out _));
        }

        [Test]
        public void ProductionStopsAtTheExistingFuelLimit()
        {
            for (int i = 0; i < 4; i++) NewBase("Air");
            ResourceLedger ledger = resources.Ledger;
            Assert.IsTrue(resources.TryGetCapacity(ResourceType.Fuel, out long capacity));
            Assert.IsTrue(ledger.TrySpend(ResourceType.Fuel, 1000));
            ledger.Advance(System.TimeSpan.FromSeconds(60));
            Assert.AreEqual(capacity, ledger.GetBalance(ResourceType.Fuel), "fills to the limit, never above");
        }
    }
}
