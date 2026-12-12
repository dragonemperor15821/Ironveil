using System;
using Ironveil.Economy;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Ironveil.Units.Tests
{
    /// <summary>
    /// Heavy tank economy (design decision 2026-12-07): Row 5 prices are ABOVE ordinary Home Base storage on purpose. The
    /// intended route is Resource Boosting (Row 2 Box 8), Buy Resources (Row 2 Box 10, Immediate Resources) and Factory
    /// storage upgrades. These tests drive the EXISTING mechanics unchanged and check that:
    ///   - at the start the heavy tanks are refused with the existing storage message, and nothing is charged;
    ///   - a bought package (granted above capacity) is credited and pays for a King Tiger through the normal checks;
    ///   - Iron / Aluminium boosts double production and raise the limit, so the price can be accumulated, and then pay;
    ///   - spending, refusals, cooldowns and boost expiry behave as before (no free resources, no bypass).
    /// No price, capacity or economy rule is changed by Row 5.
    /// </summary>
    public class HeavyTankEconomyTests : UnitTestFixture
    {
        private UnitDefinition kingTiger, tiger, churchill, maus, t28;

        [SetUp]
        public void SetUpEconomy()
        {
            kingTiger = AssetDatabase.LoadAssetAtPath<UnitDefinition>("Assets/Data/Units/WW2/Heavy Tanks/King Tiger.asset");
            tiger = AssetDatabase.LoadAssetAtPath<UnitDefinition>("Assets/Data/Units/WW2/Heavy Tanks/Tiger I.asset");
            churchill = AssetDatabase.LoadAssetAtPath<UnitDefinition>("Assets/Data/Units/WW2/Heavy Tanks/Churchill IV.asset");
            maus = AssetDatabase.LoadAssetAtPath<UnitDefinition>("Assets/Data/Units/WW2/Super Heavy Tanks/Panzer VIII Maus.asset");
            t28 = AssetDatabase.LoadAssetAtPath<UnitDefinition>("Assets/Data/Units/WW2/Super Heavy Tank Destroyers/T28.asset");
        }

        private UnitDefinition[] All => new[] { kingTiger, tiger, churchill, maus, t28 };

        private long Cap(ResourceType r) { Assert.IsTrue(resources.TryGetCapacity(r, out long v)); return v; }

        [Test]
        public void Start_EveryHeavyTankIsAboveStorage_ExistingStorageMessage_NothingCharged()
        {
            BaseController b = NewBase("Tank");
            // Ordinary storage: the config's 900,000 / 400,000, plus this base's Factory L1 when storage expansion is
            // attached (it is once any play-mode test has run in the session). Either way far below every heavy price.
            Assert.That(Cap(ResourceType.Iron), Is.EqualTo(900_000).Or.EqualTo(900_000 + BaseStorageRules.L1Contribution(ResourceType.Iron)), "ordinary Iron storage (unchanged)");
            Assert.That(Cap(ResourceType.Aluminium), Is.EqualTo(400_000).Or.EqualTo(400_000 + BaseStorageRules.L1Contribution(ResourceType.Aluminium)), "ordinary Aluminium storage (unchanged)");
            foreach (UnitDefinition d in All)
            {
                long iron = Bal(ResourceType.Iron), al = Bal(ResourceType.Aluminium), mp = Bal(ResourceType.Military);
                UnitProductionQuote q = UnitProductionRules.Evaluate(b, d, resources);
                Assert.AreEqual(UnitProductionResult.StorageInsufficient, q.status, d.displayName);
                Assert.AreEqual(StorageRefusalText.Explain("this unit", q.exceedsStorage), BaseMenuUnitProductionOption.StatusText(q), d.displayName + ": the existing message");
                Assert.AreEqual("Needs more storage", BaseMenuUnitProductionOption.AvailabilityText(q), d.displayName);
                Assert.AreEqual(UnitProductionResult.StorageInsufficient, UnitProductionRules.TryStartOnLine(b, d), d.displayName + ": refused");
                Assert.AreEqual(iron, Bal(ResourceType.Iron), d.displayName + ": nothing charged");
                Assert.AreEqual(al, Bal(ResourceType.Aluminium));
                Assert.AreEqual(mp, Bal(ResourceType.Military));
            }

            Assert.AreEqual(0, UnitProductionRules.GetQueue(b) == null ? 0 : UnitProductionRules.GetQueue(b).Count, "nothing queued");
        }

        [Test]
        public void BuyResources_PackageIsCreditedAboveCapacity_AndPaysForKingTigers_ThroughTheNormalChecks()
        {
            BaseController b = NewBase("Tank");
            long capBefore = Cap(ResourceType.Iron);
            Grant(ResourceType.Gold, ImmediateResourcesRules.GoldPrice);
            long iron = Bal(ResourceType.Iron), al = Bal(ResourceType.Aluminium), gold = Bal(ResourceType.Gold);
            Assert.AreEqual(ImmediateResourcesResult.Purchased, ImmediateResources.TryPurchase(b, resources));
            Assert.AreEqual(iron + 40_000_000, Bal(ResourceType.Iron), "40M Iron credited");
            Assert.AreEqual(al + 40_000_000, Bal(ResourceType.Aluminium), "40M Aluminium credited");
            Assert.AreEqual(gold - 45, Bal(ResourceType.Gold), "45 Gold");
            Assert.AreEqual(capBefore, Cap(ResourceType.Iron), "storage itself is unchanged: the package sits above it");

            // Above the limit, passive production of the resource pauses (existing policy): no free accumulation.
            long held = Bal(ResourceType.Iron);
            resources.AdvanceTime(TimeSpan.FromMinutes(10));
            Assert.AreEqual(held, Bal(ResourceType.Iron), "no passive Iron while above the limit");

            Assert.AreEqual(UnitProductionResult.Available, UnitProductionRules.Evaluate(b, kingTiger, resources).status);
            // 40.9M Iron pays for four King Tigers (9.5M each); the fifth is refused by the ordinary checks, uncharged.
            for (int i = 0; i < 4; i++)
            {
                long before = Bal(ResourceType.Iron), alBefore = Bal(ResourceType.Aluminium);
                Assert.AreEqual(UnitProductionResult.Started, UnitProductionRules.TryStartOnLine(b, kingTiger), "King Tiger " + (i + 1));
                Assert.AreEqual(before - 9_500_000, Bal(ResourceType.Iron), "exact Iron");
                Assert.AreEqual(alBefore - 5_500_000, Bal(ResourceType.Aluminium), "exact Aluminium");
            }

            long left = Bal(ResourceType.Iron);
            Assert.Less(left, 9_500_000);
            UnitProductionResult fifth = UnitProductionRules.TryStartOnLine(b, kingTiger);
            Assert.AreNotEqual(UnitProductionResult.Started, fifth, "no fifth King Tiger");
            Assert.AreEqual(left, Bal(ResourceType.Iron), "the refusal charged nothing");
            Assert.AreEqual(4, UnitProductionRules.GetQueue(b).Count);

            // A second package is refused (global 3-day cooldown): no repeat purchase exploit.
            Grant(ResourceType.Gold, 45);
            Assert.AreEqual(ImmediateResourcesResult.OnCooldown, ImmediateResources.TryPurchase(b, resources));
        }

        [Test]
        public void ResourceBoost_IronAndAluminium_DoubleProduction_RaiseTheLimit_ThePriceIsAccumulated_ThenPaid()
        {
            BaseController b = NewBase("Tank");
            long normalCap = Cap(ResourceType.Iron);
            Grant(ResourceType.Gold, 500);
            long ironStart = Bal(ResourceType.Iron), alStart = Bal(ResourceType.Aluminium);
            Assert.AreEqual(ResourceBoostResult.Boosted, ResourceBoostPurchase.TryPurchase(b, ResourceType.Iron, 15, resources));
            Assert.AreEqual(ResourceBoostResult.Boosted, ResourceBoostPurchase.TryPurchase(b, ResourceType.Aluminium, 15, resources));
            Assert.AreEqual(600_000_000, Cap(ResourceType.Iron), "boosted Iron limit");
            Assert.AreEqual(600_000_000, Cap(ResourceType.Aluminium), "boosted Aluminium limit");

            // With the boosted limit the price fits in storage: the refusal becomes the ordinary "not enough resources".
            UnitProductionQuote q = UnitProductionRules.Evaluate(b, kingTiger, resources);
            Assert.AreEqual(UnitProductionResult.InsufficientResources, q.status);
            StringAssert.StartsWith("Not enough resources: missing", BaseMenuUnitProductionOption.StatusText(q));

            // Doubled production: Iron 2 x 20,000 per 5 s, Aluminium 2 x 10,000 per 5 s.
            resources.AdvanceTime(TimeSpan.FromMinutes(25));
            Assert.AreEqual(ironStart + 300 * 40_000, Bal(ResourceType.Iron), "25 min of doubled Iron");
            Assert.AreEqual(alStart + 300 * 20_000, Bal(ResourceType.Aluminium), "25 min of doubled Aluminium");
            Assert.AreEqual(UnitProductionResult.Available, UnitProductionRules.Evaluate(b, kingTiger, resources).status, "accumulated");
            long iron = Bal(ResourceType.Iron), al = Bal(ResourceType.Aluminium);
            Assert.AreEqual(UnitProductionResult.Started, UnitProductionRules.TryStartOnLine(b, kingTiger));
            Assert.AreEqual(iron - 9_500_000, Bal(ResourceType.Iron));
            Assert.AreEqual(al - 5_500_000, Bal(ResourceType.Aluminium));

            // Boost expiry: the limit returns to normal, what is held is kept (no loss, no gain), production pauses above it.
            resources.AdvanceTime(TimeSpan.FromHours(15));
            Assert.AreEqual(normalCap, Cap(ResourceType.Iron), "limit back to normal after the boost");
            long kept = Bal(ResourceType.Iron);
            Assert.Greater(kept, normalCap, "accumulated Iron above the normal limit is kept");
            resources.AdvanceTime(TimeSpan.FromMinutes(5));
            Assert.AreEqual(kept, Bal(ResourceType.Iron), "and no more is produced while above it");
        }

        [Test]
        public void FactoryStorage_AloneNeverReachesTheLargestPrices_AsDesigned()
        {
            // Every base at Factory / Refinery L5 (L1 contribution + L5 bonus) plus the Home Base L5 bonus: the most
            // ordinary (unboosted) storage any player can have with 351 bases.
            long maxIron = 900_000 + 351 * (BaseStorageRules.L1Contribution(ResourceType.Iron) + BaseStorageRules.L5Bonus(ResourceType.Iron))
                           + BaseStorageRules.HomeBaseL5Bonus(ResourceType.Iron);
            long maxAl = 400_000 + 351 * (BaseStorageRules.L1Contribution(ResourceType.Aluminium) + BaseStorageRules.L5Bonus(ResourceType.Aluminium))
                         + BaseStorageRules.HomeBaseL5Bonus(ResourceType.Aluminium);
            Debug.Log($"[HeavyTankEconomy] max ordinary storage: Iron {maxIron:N0}, Aluminium {maxAl:N0}");
            Assert.Less(maxIron, kingTiger.CostOf(ResourceType.Iron), "King Tiger needs a boost or a purchase");
            Assert.Less(maxIron, t28.CostOf(ResourceType.Iron), "T28 too");
            Assert.Less(maxIron, maus.CostOf(ResourceType.Iron), "Maus too");
            Assert.Greater(maxIron, churchill.CostOf(ResourceType.Iron), "Churchill IV Iron fits with heavy storage investment");
            Assert.Less(maxAl, kingTiger.CostOf(ResourceType.Aluminium), "King Tiger Aluminium needs a boost or a purchase");
        }
    }
}
