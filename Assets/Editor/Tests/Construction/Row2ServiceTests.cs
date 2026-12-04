using System;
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
    /// Row 2 Boxes 8-10: Resource Boosting (2x production, 15-hour maximum, extension, base-specific Resource Optimiser
    /// pricing, boosted storage limits), Half-Time Builds (price brackets, halving the current remaining time, queue
    /// continuity, paused game / queue) and Immediate Resources (package, 45 Gold, eligibility, global 3-day cooldown,
    /// atomic grant above capacity). Runtime state lives on the session ResourceManager (no persistence, approved).
    /// Real foundations, project ledger (HomeBaseResourceConfig), time driven through ResourceManager.AdvanceTime.
    /// </summary>
    public class Row2ServiceTests
    {
        private const string ConfigPath = "Assets/Data/Economy/HomeBaseResourceConfig.asset";
        private static readonly ResourceType G = ResourceType.Gold, C = ResourceType.Concrete, I = ResourceType.Iron,
            A = ResourceType.Aluminium, F = ResourceType.Fuel;

        private readonly List<Object> _created = new List<Object>();
        private ConstructionSettings _settings;
        private ResourceManager _resources;
        private int _nextX;

        [SetUp]
        public void SetUp()
        {
            _settings = Resources.Load<ConstructionSettings>(ConstructionSettings.ResourcePath);
            if (PlayerHomeBase.HasHomeBase) PlayerHomeBase.Release(PlayerHomeBase.Current);
            ImmediateResources.GrantFaultForTests = false;
            foreach (ResourceManager m in Object.FindObjectsByType<ResourceManager>(FindObjectsInactive.Include)) Object.DestroyImmediate(m.gameObject);
            _resources = ResourceManager.GetOrCreate();
            _created.Add(_resources.gameObject);
            Assert.IsTrue(_resources.Initialize(AssetDatabase.LoadAssetAtPath<HomeBaseResourceConfig>(ConfigPath)), _resources.LastError);
            _nextX = 0;
        }

        [TearDown]
        public void TearDown()
        {
            ImmediateResources.GrantFaultForTests = false;
            if (PlayerHomeBase.HasHomeBase) PlayerHomeBase.Release(PlayerHomeBase.Current);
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

        private void RaiseOptimiser(BaseController b, int level)
        {
            while (BuildingUpgrades.CurrentLevel(b, BuildingType.ResourceOptimiser) < level)
                Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(b, BuildingType.ResourceOptimiser));
        }

        private long Bal(ResourceType r) { Assert.IsTrue(_resources.TryGetBalance(r, out long v)); return v; }
        private long Cap(ResourceType r) { Assert.IsTrue(_resources.TryGetCapacity(r, out long v)); return v; }

        private void SetBalance(ResourceType r, long amount)
        {
            long now = Bal(r);
            if (now > amount) Assert.IsTrue(_resources.TrySpend(r, now - amount));
            else if (now < amount) Assert.IsTrue(_resources.Ledger.TryAddAboveCapacity(r, amount - now, out _));
        }

        private static TimeSpan Hours(double h) => TimeSpan.FromHours(h);

        // ============================================================ Box 8 - Resource Boosting

        [Test]
        public void Boost_Rules_Prices_Capacities_MaxHours()
        {
            CollectionAssert.AreEqual(new[] { C, I, A, F }, ResourceBoostRules.Resources.ToArray());
            Assert.AreEqual(15, ResourceBoostRules.MaxHours);
            Assert.AreEqual(2, ResourceBoostRules.ProductionMultiplier);
            Assert.AreEqual(1_500_000_000L, ResourceBoostRules.BoostedCapacity(C));
            Assert.AreEqual(600_000_000L, ResourceBoostRules.BoostedCapacity(I));
            Assert.AreEqual(600_000_000L, ResourceBoostRules.BoostedCapacity(A));
            Assert.AreEqual(600_000_000L, ResourceBoostRules.BoostedCapacity(F));
            Assert.IsFalse(ResourceBoostRules.IsBoostable(G));
            Assert.AreEqual(15, ResourceBoostRules.PurchasableHours(TimeSpan.Zero));
            Assert.AreEqual(10, ResourceBoostRules.PurchasableHours(Hours(5)));
            Assert.AreEqual(3, ResourceBoostRules.PurchasableHours(Hours(12)));
            Assert.AreEqual(2, ResourceBoostRules.PurchasableHours(Hours(12.5)), "only whole hours that fit");
            Assert.AreEqual(0, ResourceBoostRules.PurchasableHours(Hours(15)));
            Assert.AreEqual(0, ResourceBoostRules.PurchasableHours(Hours(14.2)));
        }

        [Test]
        public void Boost_EachResource_NormalPricesWithoutOptimiser_ChargedOnce()
        {
            BaseController b = NewBase("BASE_B8_1");
            long[] perHour = { 1, 2, 3, 4 };
            for (int i = 0; i < 4; i++)
            {
                ResourceType r = ResourceBoostRules.Resources[i];
                ResourceBoostQuote q = ResourceBoostPurchase.Evaluate(b, r, 5);
                Assert.AreEqual(ResourceBoostResult.Available, q.status, r.ToString());
                Assert.AreEqual(perHour[i] * 5, q.GoldCost, r + ": cost proportional to hours");
                long gold = Bal(G);
                Assert.AreEqual(ResourceBoostResult.Boosted, ResourceBoostPurchase.TryPurchase(b, r, 5));
                Assert.AreEqual(gold - perHour[i] * 5, Bal(G), r + ": charged once");
                Assert.IsTrue(_resources.Boosts.IsActive(r));
                Assert.AreEqual(Hours(5), _resources.Boosts.Remaining(r));
                Assert.AreEqual(2, _resources.Ledger.GetReplenishMultiplier(r), r + ": 2x production");
                Assert.AreEqual(ResourceBoostRules.BoostedCapacity(r), Cap(r), r + ": boosted storage limit while active");
            }

            Assert.AreEqual(4, _resources.Boosts.ActiveCount);
        }

        [Test]
        public void Boost_ResourceOptimiser_BaseSpecific_Cumulative()
        {
            BaseController plain = NewBase("BASE_B8_PLAIN");
            BaseController l1 = NewBase("BASE_B8_RO1");
            BaseController l3 = NewBase("BASE_B8_RO3");
            RaiseOptimiser(l1, 1);
            RaiseOptimiser(l3, 3);

            // Aluminium: approved 1 Gold/h from L2 (cumulative, kept at L3); normal 3 Gold/h elsewhere.
            Assert.AreEqual(30, ResourceBoostPurchase.Evaluate(plain, A, 10).GoldCost, "no optimiser: 3 Gold/h");
            Assert.AreEqual(30, ResourceBoostPurchase.Evaluate(l1, A, 10).GoldCost, "L1 does not unlock Aluminium");
            Assert.AreEqual(10, ResourceBoostPurchase.Evaluate(l3, A, 10).GoldCost, "L3 keeps the L2 Aluminium discount");
            // Concrete is never discounted.
            Assert.AreEqual(10, ResourceBoostPurchase.Evaluate(l3, C, 10).GoldCost);
            // Iron (L1) and Fuel (L3) rates are not approved: normal price, flagged pending.
            ResourceBoostQuote iron = ResourceBoostPurchase.Evaluate(l1, I, 10);
            Assert.AreEqual(20, iron.GoldCost);
            Assert.IsTrue(iron.price.discountUnlocked && iron.price.discountRatePending);
            ResourceBoostQuote fuel = ResourceBoostPurchase.Evaluate(l3, F, 10);
            Assert.AreEqual(40, fuel.GoldCost);
            Assert.IsTrue(fuel.price.discountUnlocked && fuel.price.discountRatePending);

            long gold = Bal(G);
            Assert.AreEqual(ResourceBoostResult.Boosted, ResourceBoostPurchase.TryPurchase(l3, A, 15));
            Assert.AreEqual(gold - 15, Bal(G), "bought on the L3 base: 15 Gold for 15 hours");
        }

        [Test]
        public void Boost_ProductionActuallyDoubles_AndEndsExactly()
        {
            BaseController b = NewBase("BASE_B8_PROD");
            SetBalance(C, 300_000); // the spend starts one replenishment cycle (30,000 every 5 s)
            Assert.AreEqual(1, _resources.Ledger.GetActiveCycleCount(C));

            _resources.AdvanceTime(TimeSpan.FromSeconds(50));
            Assert.AreEqual(600_000, Bal(C), "normal: 10 ticks x 30,000");

            Assert.AreEqual(ResourceBoostResult.Boosted, ResourceBoostPurchase.TryPurchase(b, C, 1));
            _resources.AdvanceTime(TimeSpan.FromSeconds(50));
            Assert.AreEqual(1_200_000, Bal(C), "boosted: 10 ticks x 60,000 (2x)");

            // The rest of the hour stays boosted, then production returns to normal at exactly the expiry.
            long before = Bal(C);
            _resources.AdvanceTime(Hours(1) - TimeSpan.FromSeconds(50));
            Assert.IsFalse(_resources.Boosts.IsActive(C), "expired after exactly 1 hour");
            Assert.AreEqual(1, _resources.Ledger.GetReplenishMultiplier(C));
            long boostedTicks = (long)((3600 - 50) / 5);
            Assert.AreEqual(before + boostedTicks * 60_000, Bal(C), "every tick of the boost hour was doubled");
            Assert.AreEqual(1_300_000, Cap(C), "normal storage limit back");
            Assert.AreEqual(0, _resources.Ledger.GetActiveCycleCount(C), "above the normal limit: production paused, excess kept");
        }

        [Test]
        public void Boost_Extension_Cumulative_NeverAbove15Hours_MultiplierContinuous()
        {
            BaseController b = NewBase("BASE_B8_EXT");
            Assert.AreEqual(ResourceBoostResult.Boosted, ResourceBoostPurchase.TryPurchase(b, I, 5));
            Assert.AreEqual(Hours(5), _resources.Boosts.Remaining(I));
            Assert.AreEqual(ResourceBoostResult.Boosted, ResourceBoostPurchase.TryPurchase(b, I, 5));
            Assert.AreEqual(Hours(10), _resources.Boosts.Remaining(I), "5 + 5 = 10 hours");
            Assert.AreEqual(2, _resources.Ledger.GetReplenishMultiplier(I), "still 2x while extended");

            Assert.AreEqual(ResourceBoostResult.Boosted, ResourceBoostPurchase.TryPurchase(b, I, 2));
            Assert.AreEqual(Hours(12), _resources.Boosts.Remaining(I));

            long gold = Bal(G);
            Assert.AreEqual(ResourceBoostResult.ExceedsMaximumDuration, ResourceBoostPurchase.Evaluate(b, I, 5).status, "12 + 5 would exceed 15");
            Assert.AreEqual(ResourceBoostResult.ExceedsMaximumDuration, ResourceBoostPurchase.TryPurchase(b, I, 5));
            Assert.AreEqual(gold, Bal(G), "nothing charged");
            Assert.AreEqual(3, ResourceBoostPurchase.Evaluate(b, I, 3).purchasableHours);
            Assert.AreEqual(ResourceBoostResult.Boosted, ResourceBoostPurchase.TryPurchase(b, I, 3));
            Assert.AreEqual(Hours(15), _resources.Boosts.Remaining(I), "exactly the 15-hour maximum");
            Assert.AreEqual(ResourceBoostResult.MaximumDurationReached, ResourceBoostPurchase.TryPurchase(b, I, 1));

            // Time passing frees whole hours again; the multiplier never dropped in between.
            _resources.AdvanceTime(TimeSpan.FromMinutes(90));
            Assert.AreEqual(1, ResourceBoostPurchase.Evaluate(b, I, 1).purchasableHours, "13.5 h left: one whole hour fits");
            Assert.AreEqual(2, _resources.Ledger.GetReplenishMultiplier(I));
            Assert.AreEqual(ResourceBoostResult.InvalidHours, ResourceBoostPurchase.Evaluate(b, I, 0).status);
        }

        [Test]
        public void Boost_CannotStartAtBoostedCapacity_ProductionStopsAtTheBoostedCap()
        {
            BaseController b = NewBase("BASE_B8_CAP");
            SetBalance(I, 600_000_000);
            long gold = Bal(G);
            Assert.AreEqual(ResourceBoostResult.AtBoostedCapacity, ResourceBoostPurchase.Evaluate(b, I, 1).status);
            Assert.AreEqual(ResourceBoostResult.AtBoostedCapacity, ResourceBoostPurchase.TryPurchase(b, I, 1));
            Assert.AreEqual(gold, Bal(G));
            Assert.IsFalse(_resources.Boosts.IsActive(I));

            // Fuel boosted, filled to just below its 600M cap: production clamps exactly at the cap, no overflow.
            Assert.AreEqual(ResourceBoostResult.Boosted, ResourceBoostPurchase.TryPurchase(b, F, 2));
            SetBalance(F, 600_000_000 - 6_999);
            SetBalance(F, 600_000_000 - 7_000); // a spend: production runs (2 x 5,000 per tick and cycle)
            Assert.Greater(_resources.Ledger.GetActiveCycleCount(F), 0, "raising the limit at boost start and the spend each started a cycle");
            _resources.AdvanceTime(TimeSpan.FromSeconds(60));
            Assert.AreEqual(600_000_000, Bal(F), "clamped at the boosted capacity");
            Assert.AreEqual(0, _resources.Ledger.GetActiveCycleCount(F), "production stopped");
            Assert.AreEqual(ResourceBoostResult.AtBoostedCapacity, ResourceBoostPurchase.Evaluate(b, F, 1).status, "no extension while full");
        }

        [Test]
        public void Boost_StorageExpansionWhileBoosted_KeepsTheBoostedLimit_NormalReturnsAfter()
        {
            BaseController b = NewBase("BASE_B8_STORE");
            Assert.AreEqual(ResourceBoostResult.Boosted, ResourceBoostPurchase.TryPurchase(b, A, 1));
            Assert.IsTrue(_resources.TrySetCapacity(A, 450_000, out _), "the storage system changes the normal limit");
            Assert.AreEqual(600_000_000, Cap(A), "boosted limit kept while active");
            Assert.IsTrue(_resources.TryGetNormalCapacity(A, out long normal));
            Assert.AreEqual(450_000, normal);
            _resources.AdvanceTime(Hours(1));
            Assert.AreEqual(450_000, Cap(A), "the new normal limit applies when the boost ends");
        }

        [Test]
        public void Boost_FactoryStorageCheck_UsesTheApplicableCapacity_NormalAgainAfterExpiry()
        {
            BaseController b = NewBase("BASE_B8_FACTORY");
            BuildingType factory = BuildingType.FactoryRefinery;
            foreach (ResourceType r in new[] { C, I, A, F }) SetBalance(r, 2_000_000);
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(b, factory), "L1 -> L2");
            foreach (ResourceType r in new[] { C, I, A, F }) SetBalance(r, 2_000_000);
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(b, factory), "L2 -> L3");

            // L3 -> L4 (1.45M / 1.0M / 460k / 120k) exceeds every normal limit (1.3M / 900k / 400k / 100k).
            foreach (ResourceType r in new[] { C, I, A, F }) SetBalance(r, 2_000_000);
            BuildingUpgradeQuote q = BuildingUpgrades.Evaluate(b, factory);
            Assert.AreEqual(BuildingUpgradeResult.StorageInsufficient, q.status);
            CollectionAssert.AreEquivalent(new[] { C, I, A, F }, q.exceedsStorage.Select(e => e.Key).ToArray());

            // Boosting Concrete lifts only Concrete's limit.
            Assert.AreEqual(ResourceBoostResult.Boosted, ResourceBoostPurchase.TryPurchase(b, C, 1));
            q = BuildingUpgrades.Evaluate(b, factory);
            Assert.AreEqual(BuildingUpgradeResult.StorageInsufficient, q.status);
            CollectionAssert.AreEquivalent(new[] { I, A, F }, q.exceedsStorage.Select(e => e.Key).ToArray(), "Concrete fits its boosted limit");
            Assert.AreEqual(1_500_000_000, q.concreteCapacity, "the quote reports the applicable (boosted) capacity");

            // All four boosted: the price fits the temporary storage, so the upgrade is available.
            foreach (ResourceType r in new[] { I, A, F }) Assert.AreEqual(ResourceBoostResult.Boosted, ResourceBoostPurchase.TryPurchase(b, r, 1));
            q = BuildingUpgrades.Evaluate(b, factory);
            Assert.AreEqual(0, q.exceedsStorage.Count);
            Assert.AreEqual(BuildingUpgradeResult.Available, q.status);

            // Expiry: normal limits again, the balances above them are kept, and the check blocks again.
            _resources.AdvanceTime(Hours(1));
            foreach (ResourceType r in new[] { C, I, A, F })
            {
                Assert.IsFalse(_resources.Boosts.IsActive(r));
                Assert.Greater(Bal(r), Cap(r), r + ": excess retained above the normal limit");
            }

            Assert.AreEqual(1_300_000, Cap(C));
            q = BuildingUpgrades.Evaluate(b, factory);
            Assert.AreEqual(BuildingUpgradeResult.StorageInsufficient, q.status, "normal capacity applies again");
            Assert.AreEqual(1_300_000, q.concreteCapacity);
        }

        [Test]
        public void Boost_FlakConstructionStorageCheck_UsesTheApplicableCapacity()
        {
            BaseController b = NewBase("BASE_B8_FLAK");
            FlakConstructionQuote q = default;
            for (int guard = 0; guard < 30; guard++)
            {
                // Passive production: balances fill up to (never above) the normal storage limit.
                foreach (ResourceType r in new[] { C, I, A, F }) SetBalance(r, Cap(r));
                q = BaseConstruction.EvaluateFlakConstruction(b);
                if (q.status != FlakConstructionResult.Available) break;
                Assert.AreEqual(FlakConstructionResult.Started, BaseConstruction.TryStartFlakConstruction(b));
                BaseConstruction.GetConstructionQueue(b).Tick(100_000.0); // the queue exists once a Flak was started
            }

            Assert.AreEqual(FlakConstructionResult.StorageInsufficient, q.status, "a Flak whose price exceeds the normal storage");
            List<ResourceType> over = q.exceedsStorage.Select(e => e.Key).ToList();
            Assert.Greater(over.Count, 0);
            foreach (ResourceType r in over) Assert.AreEqual(ResourceBoostResult.Boosted, ResourceBoostPurchase.TryPurchase(b, r, 1));
            q = BaseConstruction.EvaluateFlakConstruction(b);
            Assert.AreEqual(0, q.exceedsStorage.Count, "the boosted limits can hold the price");
            Assert.AreEqual(FlakConstructionResult.InsufficientResources, q.status, "storage fits; the balance still has to be collected");
            foreach (ResourceType r in new[] { C, I, A }) SetBalance(r, q.cost.Amount(r) + 1_000); // collected under the boosted limit
            q = BaseConstruction.EvaluateFlakConstruction(b);
            Assert.AreEqual(FlakConstructionResult.Available, q.status);

            // Expiry: normal limits again. The 3M balances are kept and already hold the price, so construction stays
            // allowed (2026-12-02 fix: a held price is never refused for storage); once spent below the price it blocks.
            _resources.AdvanceTime(Hours(1));
            Assert.AreEqual(FlakConstructionResult.Available, BaseConstruction.EvaluateFlakConstruction(b).status, "after expiry, price still held");
            foreach (ResourceType r in over) SetBalance(r, q.cost.Amount(r) - 1);
            Assert.AreEqual(FlakConstructionResult.StorageInsufficient, BaseConstruction.EvaluateFlakConstruction(b).status, "after expiry, price no longer held");
        }

        [Test]
        public void Boost_InsufficientGold_Ownership_FallenBase()
        {
            BaseController b = NewBase("BASE_B8_GOLD");
            SetBalance(G, 59);
            Assert.AreEqual(ResourceBoostResult.InsufficientGold, ResourceBoostPurchase.TryPurchase(b, F, 15), "60 Gold needed");
            Assert.AreEqual(59, Bal(G));
            Assert.IsFalse(_resources.Boosts.IsActive(F));
            SetBalance(G, 60);
            Assert.AreEqual(ResourceBoostResult.Boosted, ResourceBoostPurchase.TryPurchase(b, F, 15));
            Assert.AreEqual(0, Bal(G));

            SetBalance(G, 1000);
            BaseController neutral = NewBase("BASE_B8_N", BaseController.NeutralOwnerId);
            Assert.AreEqual(ResourceBoostResult.NotOwned, ResourceBoostPurchase.TryPurchase(neutral, C, 1));
            Assert.AreEqual(ResourceBoostResult.InvalidBase, ResourceBoostPurchase.TryPurchase(null, C, 1));
            Assert.AreEqual(ResourceBoostResult.NotBoostable, ResourceBoostPurchase.TryPurchase(b, G, 1));
            while (BaseConstruction.TryDemolishFlak(b)) { }
            Assert.AreEqual(ResourceBoostResult.BaseDestroyed, ResourceBoostPurchase.TryPurchase(b, C, 1));
            Assert.AreEqual(1000, Bal(G));
        }

        [Test]
        public void Boost_RuntimeState_HeldByTheSessionManager_SnapshotRestore()
        {
            BaseController b = NewBase("BASE_B8_STATE");
            Assert.AreEqual(ResourceBoostResult.Boosted, ResourceBoostPurchase.TryPurchase(b, C, 4));
            Assert.AreSame(_resources, ResourceManager.GetOrCreate(), "one session manager (DontDestroyOnLoad in Play Mode)");
            Assert.AreSame(_resources.Boosts, ResourceManager.Instance.Boosts, "the same boost state for every scene");

            List<ResourceBoostSnapshot> saved = _resources.Boosts.Snapshot();
            Assert.AreEqual(1, saved.Count);
            Assert.AreEqual(Hours(4).Ticks, saved[0].remainingTicks);
            _resources.RestoreBoosts(new ResourceBoostSnapshot[0]);
            Assert.IsFalse(_resources.Boosts.IsActive(C));
            Assert.AreEqual(1, _resources.Ledger.GetReplenishMultiplier(C));
            Assert.AreEqual(1_300_000, Cap(C));
            _resources.RestoreBoosts(saved);
            Assert.AreEqual(Hours(4), _resources.Boosts.Remaining(C), "restore seam for the future save system");
            Assert.AreEqual(2, _resources.Ledger.GetReplenishMultiplier(C));
            Assert.AreEqual(1_500_000_000, Cap(C));

            Assert.IsTrue(_resources.ResetToInitialConfiguration());
            Assert.AreEqual(0, _resources.Boosts.ActiveCount, "a new ledger (new game) starts without boosts");
        }

        // ============================================================ Box 9 - Half-Time Builds

        [Test]
        public void HalfTime_PriceBrackets_AndExactBoundaries()
        {
            Assert.AreEqual(0, HalfTimeBuildRules.GoldCost(0));
            Assert.AreEqual(2, HalfTimeBuildRules.GoldCost(1));
            Assert.AreEqual(2, HalfTimeBuildRules.GoldCost(600), "exactly 10 min");
            Assert.AreEqual(4, HalfTimeBuildRules.GoldCost(600.001));
            Assert.AreEqual(4, HalfTimeBuildRules.GoldCost(1800), "exactly 30 min");
            Assert.AreEqual(6, HalfTimeBuildRules.GoldCost(1800.001));
            Assert.AreEqual(6, HalfTimeBuildRules.GoldCost(2400), "40 min example");
            Assert.AreEqual(6, HalfTimeBuildRules.GoldCost(3600), "exactly 60 min");
            Assert.AreEqual(8, HalfTimeBuildRules.GoldCost(3600.001));
            Assert.AreEqual(8, HalfTimeBuildRules.GoldCost(36000));
            // The approved example: 40 min -> 6 Gold -> 20 min -> 4 Gold -> 10 min.
            double t = 2400;
            Assert.AreEqual(6, HalfTimeBuildRules.GoldCost(t)); t = HalfTimeBuildRules.HalvedRemaining(t);
            Assert.AreEqual(1200, t);
            Assert.AreEqual(4, HalfTimeBuildRules.GoldCost(t)); t = HalfTimeBuildRules.HalvedRemaining(t);
            Assert.AreEqual(600, t);
            Assert.AreEqual(2, HalfTimeBuildRules.GoldCost(t));
        }

        [Test]
        public void HalfTime_HalvesTheCurrentTimer_RepeatedFromTheUpdatedTimer_QueueContinues()
        {
            BaseController b = NewBase("BASE_B9_1");
            SetBalance(C, 50_000_000); SetBalance(I, 50_000_000); SetBalance(A, 50_000_000); SetBalance(F, 50_000_000);
            Assert.AreEqual(FlakConstructionResult.Started, BaseConstruction.TryStartFlakConstruction(b));
            Assert.AreEqual(FlakConstructionResult.Started, BaseConstruction.TryStartFlakConstruction(b));
            BaseFlakConstruction queue = BaseConstruction.GetConstructionQueue(b);
            Assert.AreEqual(2, queue.Count);
            BaseFlakConstruction.Order head = queue.Current, second = queue.Queue[1];
            double secondDuration = second.RemainingSeconds;

            queue.Tick(30.0); // part-way through: the halving uses the CURRENT remaining time
            double r0 = head.RemainingSeconds;
            HalfTimeBuildQuote q = HalfTimeBuilds.Evaluate(b);
            Assert.AreEqual(HalfTimeBuildResult.Available, q.status);
            Assert.AreEqual(ConstructionItemKind.Flak, q.kind);
            Assert.AreEqual("Flak #" + head.FlakNumber, q.itemLabel);
            Assert.AreEqual(r0, q.remainingSeconds, 1e-9);
            Assert.AreEqual(r0 / 2, q.newRemainingSeconds, 1e-9);
            Assert.AreEqual(HalfTimeBuildRules.GoldCost(r0), q.goldCost);
            Assert.AreEqual(1, q.waitingOrders);

            long gold = Bal(G);
            Assert.AreEqual(HalfTimeBuildResult.Accelerated, HalfTimeBuilds.TryAccelerate(b));
            Assert.AreEqual(gold - q.goldCost, Bal(G), "charged once");
            Assert.AreEqual(r0 / 2, head.RemainingSeconds, 1e-6, "halved");
            Assert.AreSame(head, queue.Current, "same order, same position: nothing restarted");
            Assert.AreEqual(2, queue.Count, "no duplicate or lost order");

            HalfTimeBuildQuote again = HalfTimeBuilds.Evaluate(b);
            Assert.AreEqual(r0 / 2, again.remainingSeconds, 1e-6, "priced from the updated timer");
            Assert.AreEqual(HalfTimeBuildRules.GoldCost(r0 / 2), again.goldCost);
            Assert.AreEqual(HalfTimeBuildResult.Accelerated, HalfTimeBuilds.TryAccelerate(b));
            Assert.AreEqual(r0 / 4, head.RemainingSeconds, 1e-6);
            Assert.AreEqual(secondDuration, second.RemainingSeconds, 1e-9, "the waiting order is not accelerated");

            int flaks = b.GetComponent<BaseFlakDefence>().ConstructedCount;
            Assert.AreEqual(1, queue.Tick(r0 / 4 + 0.001), "completes after the halved time");
            Assert.AreEqual(flaks + 1, b.GetComponent<BaseFlakDefence>().ConstructedCount);
            Assert.AreSame(second, queue.Current, "the queue continues with the next order");
            Assert.AreEqual(secondDuration, second.RemainingSeconds, 0.01);
        }

        [Test]
        public void HalfTime_PausedGame_AndPausedProductionQueue_StayValid()
        {
            BaseController b = NewBase("BASE_B9_2");
            SetBalance(C, 50_000_000); SetBalance(I, 50_000_000); SetBalance(A, 50_000_000); SetBalance(F, 50_000_000);
            Assert.AreEqual(FlakConstructionResult.Started, BaseConstruction.TryStartFlakConstruction(b));
            BaseFlakConstruction queue = BaseConstruction.GetConstructionQueue(b);
            double r0 = queue.CurrentRemainingSeconds;

            // Paused game (no ticks; Time.timeScale 0): the timer is changed directly and resumes from the new value.
            queue.Tick(0.0);
            Assert.AreEqual(HalfTimeBuildResult.Accelerated, HalfTimeBuilds.TryAccelerate(b));
            queue.Tick(0.0);
            Assert.AreEqual(r0 / 2, queue.CurrentRemainingSeconds, 1e-6);

            // A manually paused Box 10 queue does not stop the unit already building, so it can still be accelerated.
            Assert.AreEqual(ProductionQueueResult.Paused, ProductionQueueManager.Pause(b).result);
            Assert.AreEqual(HalfTimeBuildResult.Accelerated, HalfTimeBuilds.TryAccelerate(b));
            Assert.AreEqual(r0 / 4, queue.CurrentRemainingSeconds, 1e-6);
            Assert.IsTrue(ProductionQueueManager.GetQueue(b).ManuallyPaused, "pause untouched");

            queue.Tick(r0); // finish
            Assert.AreEqual(0, queue.Count);
            long gold = Bal(G);
            Assert.AreEqual(HalfTimeBuildResult.NothingUnderConstruction, HalfTimeBuilds.TryAccelerate(b), "an empty / paused queue with nothing building");
            Assert.AreEqual(gold, Bal(G));
        }

        [Test]
        public void HalfTime_InsufficientGold_Ownership()
        {
            BaseController b = NewBase("BASE_B9_3");
            SetBalance(C, 50_000_000); SetBalance(I, 50_000_000); SetBalance(A, 50_000_000); SetBalance(F, 50_000_000);
            Assert.AreEqual(FlakConstructionResult.Started, BaseConstruction.TryStartFlakConstruction(b));
            BaseFlakConstruction queue = BaseConstruction.GetConstructionQueue(b);
            double r0 = queue.CurrentRemainingSeconds;
            long cost = HalfTimeBuildRules.GoldCost(r0);
            SetBalance(G, cost - 1);
            Assert.AreEqual(HalfTimeBuildResult.InsufficientGold, HalfTimeBuilds.TryAccelerate(b));
            Assert.AreEqual(cost - 1, Bal(G));
            Assert.AreEqual(r0, queue.CurrentRemainingSeconds, 1e-9, "timer untouched");
            SetBalance(G, cost);
            Assert.AreEqual(HalfTimeBuildResult.Accelerated, HalfTimeBuilds.TryAccelerate(b));
            Assert.AreEqual(0, Bal(G));

            BaseController neutral = NewBase("BASE_B9_N", BaseController.NeutralOwnerId);
            Assert.AreEqual(HalfTimeBuildResult.NotOwned, HalfTimeBuilds.Evaluate(neutral).status);
            Assert.AreEqual(HalfTimeBuildResult.InvalidBase, HalfTimeBuilds.Evaluate(null).status);
        }

        // ============================================================ Box 10 - Immediate Resources

        [Test]
        public void Immediate_Rules()
        {
            Assert.AreEqual(45, ImmediateResourcesRules.GoldPrice);
            Assert.AreEqual(10_000_000, ImmediateResourcesRules.EligibilityThreshold);
            Assert.AreEqual(TimeSpan.FromDays(3), ImmediateResourcesRules.Cooldown);
            CollectionAssert.AreEqual(new[] { C, I, A, F }, ImmediateResourcesRules.Package.Select(p => p.Key).ToArray());
            CollectionAssert.AreEqual(new long[] { 40_000_000, 40_000_000, 40_000_000, 10_000_000 }, ImmediateResourcesRules.Package.Select(p => p.Value).ToArray());
            Assert.IsTrue(ImmediateResourcesRules.IsBelowThreshold(9_999_999));
            Assert.IsFalse(ImmediateResourcesRules.IsBelowThreshold(10_000_000), "exactly 10M is not eligible");
        }

        [Test]
        public void Immediate_Purchase_FullPackageAboveCapacity_45Gold_CooldownStarts()
        {
            BaseController b = NewBase("BASE_B10_1");
            var before = new Dictionary<ResourceType, long> { { C, Bal(C) }, { I, Bal(I) }, { A, Bal(A) }, { F, Bal(F) } };
            long gold = Bal(G);
            Assert.AreEqual(ImmediateResourcesResult.Available, ImmediateResources.Evaluate(b).status);
            Assert.AreEqual(ImmediateResourcesResult.Purchased, ImmediateResources.TryPurchase(b));
            Assert.AreEqual(gold - 45, Bal(G), "exactly 45 Gold");
            foreach (KeyValuePair<ResourceType, long> p in ImmediateResourcesRules.Package)
                Assert.AreEqual(before[p.Key] + p.Value, Bal(p.Key), p.Key + ": the full amount, nothing discarded");
            Assert.AreEqual(1_300_000, Cap(C), "storage limits unchanged (approved: grant above capacity)");
            Assert.AreEqual(0, _resources.Ledger.GetActiveCycleCount(C), "above the limit: passive production paused");
            Assert.IsTrue(_resources.ImmediateResourcesCooldown.IsActive);
            Assert.AreEqual(TimeSpan.FromDays(3), _resources.ImmediateResourcesCooldown.Remaining);

            // A second purchase (double click) is refused by the cooldown; nothing changes.
            long goldAfter = Bal(G), concrete = Bal(C);
            Assert.AreEqual(ImmediateResourcesResult.OnCooldown, ImmediateResources.TryPurchase(b));
            Assert.AreEqual(goldAfter, Bal(G));
            Assert.AreEqual(concrete, Bal(C));
        }

        [Test]
        public void Immediate_Eligibility_AllFourBelow10M_Exactly10MFails()
        {
            BaseController b = NewBase("BASE_B10_2");
            foreach (ResourceType r in new[] { C, I, A, F })
            {
                SetBalance(r, 10_000_000);
                ImmediateResourcesQuote q = ImmediateResources.Evaluate(b);
                Assert.AreEqual(ImmediateResourcesResult.NotEligible, q.status, r + " exactly 10M");
                CollectionAssert.AreEqual(new[] { r }, q.overThreshold);
                long gold = Bal(G);
                Assert.AreEqual(ImmediateResourcesResult.NotEligible, ImmediateResources.TryPurchase(b));
                Assert.AreEqual(gold, Bal(G));
                SetBalance(r, 25_000_000);
                Assert.AreEqual(ImmediateResourcesResult.NotEligible, ImmediateResources.Evaluate(b).status, r + " above 10M");
                SetBalance(r, 9_999_999);
                Assert.AreEqual(ImmediateResourcesResult.Available, ImmediateResources.Evaluate(b).status, r + " just below");
            }
        }

        [Test]
        public void Immediate_GlobalCooldown_ThreeDays_AcrossBases()
        {
            BaseController a = NewBase("BASE_B10_A"), other = NewBase("BASE_B10_B");
            Assert.AreEqual(ImmediateResourcesResult.Purchased, ImmediateResources.TryPurchase(a));
            Assert.AreEqual(ImmediateResourcesResult.OnCooldown, ImmediateResources.Evaluate(other).status, "global, not per base");
            foreach (ResourceType r in new[] { C, I, A, F }) SetBalance(r, 1_000_000);

            _resources.AdvanceTime(TimeSpan.FromDays(3) - TimeSpan.FromTicks(1));
            Assert.AreEqual(ImmediateResourcesResult.OnCooldown, ImmediateResources.Evaluate(other).status);
            Assert.AreEqual(TimeSpan.FromTicks(1), ImmediateResources.Evaluate(other).cooldownRemaining);
            _resources.AdvanceTime(TimeSpan.FromTicks(1));
            foreach (ResourceType r in new[] { C, I, A, F }) SetBalance(r, 1_000_000); // replenishment may have run meanwhile
            Assert.AreEqual(ImmediateResourcesResult.Available, ImmediateResources.Evaluate(other).status, "after exactly 3 days");
            Assert.AreSame(_resources.ImmediateResourcesCooldown, ResourceManager.GetOrCreate().ImmediateResourcesCooldown, "held by the session manager");
        }

        [Test]
        public void Immediate_InsufficientGold_GrantFailure_NoPartialTransaction()
        {
            BaseController b = NewBase("BASE_B10_3");
            SetBalance(G, 44);
            var before = new Dictionary<ResourceType, long> { { C, Bal(C) }, { I, Bal(I) }, { A, Bal(A) }, { F, Bal(F) } };
            Assert.AreEqual(ImmediateResourcesResult.InsufficientGold, ImmediateResources.TryPurchase(b));
            Assert.AreEqual(44, Bal(G));
            foreach (var kv in before) Assert.AreEqual(kv.Value, Bal(kv.Key), "nothing granted");
            Assert.IsFalse(_resources.ImmediateResourcesCooldown.IsActive);

            SetBalance(G, 100);
            ImmediateResources.GrantFaultForTests = true;
            Assert.AreEqual(ImmediateResourcesResult.GrantFailed, ImmediateResources.TryPurchase(b));
            Assert.AreEqual(100, Bal(G), "Gold refunded");
            foreach (var kv in before) Assert.AreEqual(kv.Value, Bal(kv.Key), "no partial package");
            Assert.IsFalse(_resources.ImmediateResourcesCooldown.IsActive, "no cooldown without the package");
            Assert.IsFalse(ImmediateResources.GrantFaultForTests, "hook consumed");

            // The grant itself is all-or-nothing: an impossible amount anywhere adds nothing at all.
            var bad = new[] { new KeyValuePair<ResourceType, long>(C, 5), new KeyValuePair<ResourceType, long>(I, long.MaxValue) };
            Assert.IsFalse(_resources.TryGrantAboveCapacity(bad, out _));
            Assert.AreEqual(before[C], Bal(C));

            Assert.AreEqual(ImmediateResourcesResult.Purchased, ImmediateResources.TryPurchase(b), "a clean retry succeeds");
            Assert.AreEqual(55, Bal(G));

            BaseController neutral = NewBase("BASE_B10_N", BaseController.NeutralOwnerId);
            Assert.AreEqual(ImmediateResourcesResult.NotOwned, ImmediateResources.Evaluate(neutral).status);
        }

        // ============================================================ ledger primitives

        [Test]
        public void Ledger_MultiplierAndAboveCapacity_Primitives()
        {
            ResourceLedger l = _resources.Ledger;
            Assert.AreEqual(1, l.GetReplenishMultiplier(C));
            Assert.AreEqual(30_000, l.GetEffectiveReplenishAmount(C));
            Assert.IsTrue(l.TrySetReplenishMultiplier(C, 2, out _));
            Assert.AreEqual(60_000, l.GetEffectiveReplenishAmount(C));
            Assert.IsFalse(l.TrySetReplenishMultiplier(C, 0, out _));
            Assert.IsTrue(l.TrySetReplenishMultiplier(C, 1, out _));

            Assert.AreEqual(ResourceTransactionResult.ExceedsCapacity, l.EvaluateAdd(F, 1), "normal adds still respect the limit");
            Assert.IsTrue(l.TryAddAboveCapacity(F, 5_000_000, out _));
            Assert.AreEqual(5_100_000, l.GetBalance(F));
            Assert.IsFalse(l.TryAddAboveCapacity(F, 0, out _));
            Assert.IsFalse(l.TryAddAboveCapacity(ResourceType.GroupLimit, 1, out _), "unconfigured");
        }
    }
}
