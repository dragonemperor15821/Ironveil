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
    /// Regression tests for the Flak construction limit bug (2026-12-02).
    ///
    /// Root cause: BaseConstruction.EvaluateFlakConstruction refused any Flak whose price exceeded the current storage
    /// CAPACITY (StorageInsufficient), even when the player's balance already covered it. Capacity is derived from the
    /// number of owned bases, so a player holding enough resources (Immediate Resources granted above the limit, a
    /// balance kept after a Resource Boost ended, or after owned bases were lost) was refused because of the number of
    /// bases they owned. The storage rule now applies only to a price the player does not already hold, which keeps the
    /// passive-storage restriction (only #3..#12 with one Home Base) intact.
    ///
    /// Real foundation prefabs, the project's resource config, the real storage expansion (Home Base designation and
    /// ownership changes recalculate the shared limits).
    /// </summary>
    public class FlakConstructionLimitRegressionTests
    {
        private const string ConfigPath = "Assets/Data/Economy/HomeBaseResourceConfig.asset";
        private const string FoundationDir = "Assets/Prefabs/BaseFoundations/";
        private static readonly ResourceType C = ResourceType.Concrete, I = ResourceType.Iron, A = ResourceType.Aluminium;
        private static readonly ResourceType[] Materials = { C, I, A };

        private readonly List<Object> _created = new List<Object>();
        private ConstructionSettings _settings;
        private BuildingDefinition _flak;
        private ResourceManager _resources;
        private int _nextX;

        [SetUp]
        public void SetUp()
        {
            _settings = Resources.Load<ConstructionSettings>(ConstructionSettings.ResourcePath);
            _flak = _settings.BuildingCatalog.Get(BuildingType.Flak);
            if (PlayerHomeBase.HasHomeBase) PlayerHomeBase.Release(PlayerHomeBase.Current);
            ResourceStorageExpansion.Attach();
            _resources = ResourceManager.GetOrCreate();
            _created.Add(_resources.gameObject);
            Assert.IsTrue(_resources.Initialize(AssetDatabase.LoadAssetAtPath<HomeBaseResourceConfig>(ConfigPath)), _resources.LastError);
            _nextX = 0;
        }

        [TearDown]
        public void TearDown()
        {
            if (PlayerHomeBase.HasHomeBase) PlayerHomeBase.Release(PlayerHomeBase.Current);
            ResourceStorageExpansion.Detach();
            foreach (ResourceManager m in Object.FindObjectsByType<ResourceManager>(FindObjectsInactive.Include)) _created.Add(m.gameObject);
            foreach (BuildingInstance b in Object.FindObjectsByType<BuildingInstance>(FindObjectsInactive.Include))
                if (b.transform.parent == null) _created.Add(b.gameObject);
            foreach (Object o in _created) if (o != null) Object.DestroyImmediate(o);
            _created.Clear();
        }

        // ------------------------------------------------------------------ helpers

        private BaseController NewBase(string id, string type = "Tank", bool owned = true)
        {
            GameObject root = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(FoundationDir + type + " Foundation.prefab"));
            _created.Add(root);
            root.transform.position = new Vector3(80f * _nextX++, 0f, 0f);
            root.transform.localScale = Vector3.one * 6.5f;
            BaseController c = root.AddComponent<BaseController>();
            c.InitializeIdentity(id, type + " Base");
            Assert.AreEqual(BaseConstruction.InitResult.Initialised, BaseConstruction.InitialiseBase(c, _settings, null, out string e), e);
            if (owned) c.SetOwner(BaseController.PlayerOwnerId);
            return c;
        }

        /// <summary>The player's only base: owned and designated Home Base (storage = config + its Factory + Home bonus).</summary>
        private BaseController HomeBase()
        {
            BaseController home = NewBase("HOME_BASE");
            Assert.IsTrue(PlayerHomeBase.TryDesignate(home, out string error), error);
            ResourceStorageExpansion.Recalculate(_resources);
            return home;
        }

        private List<BaseController> ExtraOwnedBases(int count)
        {
            var list = new List<BaseController>();
            for (int k = 0; k < count; k++) list.Add(NewBase($"EXTRA_{k:00}"));
            return list;
        }

        private long Bal(ResourceType r) { Assert.IsTrue(_resources.TryGetBalance(r, out long v)); return v; }
        private long Cap(ResourceType r) { Assert.IsTrue(_resources.TryGetCapacity(r, out long v)); return v; }

        /// <summary>Passive production: fill every material up to (never above) its current storage limit.</summary>
        private void FillToCapacity()
        {
            foreach (ResourceType r in Materials)
            {
                long missing = Cap(r) - Bal(r);
                if (missing > 0) Assert.IsTrue(_resources.Ledger.TryAdd(r, missing));
            }
        }

        private void SetBalance(ResourceType r, long amount)
        {
            long now = Bal(r);
            if (now > amount) Assert.IsTrue(_resources.TrySpend(r, now - amount));
            else if (now < amount) Assert.IsTrue(_resources.Ledger.TryAddAboveCapacity(r, amount - now, out _));
        }

        private FlakConstructionQuote Quote(BaseController c) => BaseConstruction.EvaluateFlakConstruction(c, _flak, _resources);
        private FlakConstructionResult Start(BaseController c, int expected = 0) => BaseConstruction.TryStartFlakConstruction(c, _flak, _resources, expected);

        private static FlakConstructionCost Cost(int n)
        {
            Assert.IsTrue(FlakConstructionRules.TryGetCost(n, out FlakConstructionCost cost));
            return cost;
        }

        /// <summary>Builds Flaks with passive (capacity-limited) resources until the base has <paramref name="built"/>.</summary>
        private void BuildPassivelyUpTo(BaseController c, int built)
        {
            while (c.GetComponent<BaseFlakDefence>().ConstructedCount < built)
            {
                FillToCapacity();
                int next = Quote(c).flakNumber;
                Assert.AreEqual(FlakConstructionResult.Available, Quote(c).status, "#" + next + " with passive storage");
                Assert.AreEqual(FlakConstructionResult.Started, Start(c, next), "#" + next);
                BaseConstruction.GetConstructionQueue(c).Tick(10_000);
            }
        }

        /// <summary>Menu (Box 2), queue (Box 10) and the construction system agree on eligibility.</summary>
        private static void AssertSurfacesAgree(FlakConstructionQuote q, string what)
        {
            bool menuSaysBuild = BaseMenuFlakBuildOption.AvailabilityText(q) == "Click to build";
            Assert.AreEqual(q.CanStart, menuSaysBuild, what + ": Box 2 availability matches eligibility (" + BaseMenuFlakBuildOption.AvailabilityText(q) + ")");
            Assert.AreEqual(q.CanStart, FlakQueueAdapter.FromQuote(q).canStart, what + ": Box 10 queue start check matches eligibility");
        }

        // ------------------------------------------------------------------ one Home Base

        [Test]
        public void HomeBaseOnly_Builds3To12_WithPassiveStorage()
        {
            BaseController home = HomeBase();
            Assert.AreEqual(1_320_000, Cap(C), "config 1.3M + Factory L1 10k + Home L1 bonus 10k");
            for (int n = 3; n <= 12; n++)
            {
                FillToCapacity();
                FlakConstructionQuote q = Quote(home);
                Assert.AreEqual(n, q.flakNumber);
                Assert.AreEqual(FlakConstructionResult.Available, q.status, "#" + n);
                AssertSurfacesAgree(q, "#" + n);
                var before = Materials.Select(Bal).ToArray();
                Assert.AreEqual(FlakConstructionResult.Started, Start(home, n), "#" + n);
                FlakConstructionCost cost = Cost(n);
                Assert.AreEqual(before[0] - cost.concrete, Bal(C), "#" + n + " Concrete charged exactly");
                Assert.AreEqual(before[1] - cost.iron, Bal(I));
                Assert.AreEqual(before[2] - cost.aluminium, Bal(A));
                BaseConstruction.GetConstructionQueue(home).Tick(cost.durationSeconds + 1);
            }

            Assert.AreEqual(12, home.GetComponent<BaseFlakDefence>().ConstructedCount);
        }

        [Test]
        public void HomeBaseOnly_PassiveStorageStillBlocks13_EvenWithFullStorage()
        {
            BaseController home = HomeBase();
            BuildPassivelyUpTo(home, 12);
            FillToCapacity();
            FlakConstructionQuote q = Quote(home);
            Assert.AreEqual(13, q.flakNumber);
            Assert.AreEqual(FlakConstructionResult.StorageInsufficient, q.status, "one Home Base cannot passively collect #13");
            CollectionAssert.AreEquivalent(new[]
            {
                new KeyValuePair<ResourceType, long>(C, 1_350_000 - 1_320_000),
                new KeyValuePair<ResourceType, long>(I, 931_500 - 911_000),
                new KeyValuePair<ResourceType, long>(A, 418_500 - 406_000),
            }, q.exceedsStorage);
            AssertSurfacesAgree(q, "#13 passive");
            var before = Materials.Select(Bal).ToArray();
            Assert.AreEqual(FlakConstructionResult.StorageInsufficient, Start(home));
            CollectionAssert.AreEqual(before, Materials.Select(Bal).ToArray(), "nothing spent");
        }

        [Test]
        public void BugRegression_HomeBaseOnly_HeldResourcesAboveCapacity_Build13()
        {
            // Immediate Resources grants above the storage limit: the player HOLDS #13's price with one base.
            BaseController home = HomeBase();
            BuildPassivelyUpTo(home, 12);
            FlakConstructionCost cost = Cost(13);
            SetBalance(C, cost.concrete); SetBalance(I, cost.iron); SetBalance(A, cost.aluminium);
            Assert.Greater(Bal(C), Cap(C), "balance above the one-base limit");

            FlakConstructionQuote q = Quote(home);
            Assert.AreEqual(FlakConstructionResult.Available, q.status, "held resources must not be refused because of the base count");
            Assert.AreEqual(0, q.exceedsStorage.Count);
            AssertSurfacesAgree(q, "#13 held");
            Assert.AreEqual(FlakConstructionResult.Started, Start(home, 13));
            Assert.AreEqual(0, Bal(C)); Assert.AreEqual(0, Bal(I)); Assert.AreEqual(0, Bal(A));
        }

        [Test]
        public void BugRegression_LosingBasesKeepsTheBalance_ConstructionStillAllowed()
        {
            BaseController home = HomeBase();
            List<BaseController> extra = ExtraOwnedBases(8); // +80k Concrete, +40k Iron, +16k Aluminium storage
            Assert.GreaterOrEqual(Cap(A), Cost(13).aluminium, "expanded storage holds #13");
            BuildPassivelyUpTo(home, 12);
            FillToCapacity();
            Assert.AreEqual(FlakConstructionResult.Available, Quote(home).status, "#13 with expanded storage");

            foreach (BaseController b in extra) b.SetOwner(BaseController.NeutralOwnerId); // bases lost
            Assert.AreEqual(1_320_000, Cap(C), "storage back to one Home Base");
            Assert.GreaterOrEqual(Bal(C), Cost(13).concrete, "the ledger keeps the excess");

            FlakConstructionQuote q = Quote(home);
            Assert.AreEqual(FlakConstructionResult.Available, q.status, "the resources are still there: the base count must not refuse them");
            AssertSurfacesAgree(q, "#13 after losing bases");
            Assert.AreEqual(FlakConstructionResult.Started, Start(home, 13));

            // Once spent, #14 needs a balance passive production cannot collect with one base: blocked again.
            BaseConstruction.GetConstructionQueue(home).Tick(10_000);
            FillToCapacity();
            Assert.AreEqual(FlakConstructionResult.StorageInsufficient, Quote(home).status, "#14 passive with one base");
        }

        [Test]
        public void BugRegression_BoostEnded_ExcessBalanceStillBuilds()
        {
            BaseController home = HomeBase();
            BuildPassivelyUpTo(home, 12);
            foreach (ResourceType r in Materials) Assert.AreEqual(ResourceBoostResult.Boosted, ResourceBoostPurchase.TryPurchase(home, r, 1));
            FlakConstructionCost cost = Cost(13);
            foreach (ResourceType r in Materials) Assert.IsTrue(_resources.Ledger.TryAdd(r, 2_000_000));
            _resources.AdvanceTime(System.TimeSpan.FromHours(1)); // boosts end: normal limits, excess kept
            foreach (ResourceType r in Materials) Assert.Greater(Bal(r), Cap(r), r + " above the normal limit");
            Assert.Greater(Bal(C), cost.concrete);
            FlakConstructionQuote q = Quote(home);
            Assert.AreEqual(FlakConstructionResult.Available, q.status);
            AssertSurfacesAgree(q, "#13 after boost");
        }

        // ------------------------------------------------------------------ more bases

        [Test]
        public void MoreBases_DoNotChangeAlreadyPermittedConstruction()
        {
            // #3..#12 are permitted with one Home Base; owning more bases neither changes their price nor their status.
            BaseController single = HomeBase();
            FillToCapacity();
            FlakConstructionQuote alone = Quote(single);
            ExtraOwnedBases(10);
            FillToCapacity();
            FlakConstructionQuote many = Quote(single);
            Assert.AreEqual(FlakConstructionResult.Available, alone.status);
            Assert.AreEqual(alone.status, many.status);
            Assert.AreEqual(alone.flakNumber, many.flakNumber);
            Assert.AreEqual(alone.cost.concrete, many.cost.concrete, "price does not depend on the base count");
            Assert.AreEqual(alone.cost.durationSeconds, many.cost.durationSeconds);

            // #2 stays rebuild-only and never becomes an ordinary purchase with more bases.
            Assert.AreNotEqual(2, many.flakNumber);
        }

        [Test]
        public void MoreBases_DoNotBypassResourceRequirements()
        {
            BaseController home = HomeBase();
            ExtraOwnedBases(10);
            FlakConstructionCost cost = Cost(3);
            SetBalance(C, cost.concrete - 1); SetBalance(I, cost.iron); SetBalance(A, cost.aluminium);
            FlakConstructionQuote q = Quote(home);
            Assert.AreEqual(FlakConstructionResult.InsufficientResources, q.status);
            CollectionAssert.AreEquivalent(new[] { new KeyValuePair<ResourceType, long>(C, 1) }, q.missing);
            AssertSurfacesAgree(q, "short by 1 Concrete");
            var before = Materials.Select(Bal).ToArray();
            Assert.AreEqual(FlakConstructionResult.InsufficientResources, Start(home));
            CollectionAssert.AreEqual(before, Materials.Select(Bal).ToArray(), "nothing spent");

            SetBalance(C, cost.concrete);
            Assert.AreEqual(FlakConstructionResult.Available, Quote(home).status, "exactly the price is enough");
        }

        [Test]
        public void SufficientAllowed_InsufficientRejected_OneHomeBase()
        {
            BaseController home = HomeBase();
            FlakConstructionCost cost = Cost(3);
            foreach (ResourceType r in Materials) SetBalance(r, cost.Amount(r));
            Assert.AreEqual(FlakConstructionResult.Available, Quote(home).status, "sufficient");
            SetBalance(A, cost.aluminium - 100);
            FlakConstructionQuote q = Quote(home);
            Assert.AreEqual(FlakConstructionResult.InsufficientResources, q.status, "insufficient");
            Assert.AreEqual(0, q.exceedsStorage.Count, "a price that fits storage is never a storage problem");
            Assert.AreEqual("Missing Aluminium", BaseMenuFlakBuildOption.AvailabilityText(q));
            CollectionAssert.AreEquivalent(new[] { new KeyValuePair<ResourceType, long>(A, 100) }, q.missing);
        }

        // ------------------------------------------------------------------ preserved rules

        [Test]
        public void MaximumOf28_StillEnforced_WithHeldResourcesAndManyBases()
        {
            BaseController home = HomeBase();
            ExtraOwnedBases(4);
            BaseFlakDefence d = home.GetComponent<BaseFlakDefence>();
            for (int guard = 0; d.ConstructedCount < FlakConstructionRules.MaxFlaks && guard < 40; guard++)
            {
                FlakConstructionCost cost = Cost(Quote(home).flakNumber);
                foreach (ResourceType r in Materials) SetBalance(r, cost.Amount(r));
                Assert.AreEqual(FlakConstructionResult.Started, Start(home));
                BaseConstruction.GetConstructionQueue(home).Tick(10_000);
            }

            Assert.AreEqual(28, d.ConstructedCount);
            foreach (ResourceType r in Materials) SetBalance(r, 50_000_000);
            FlakConstructionQuote q = Quote(home);
            Assert.AreEqual(FlakConstructionResult.MaxCapacity, q.status);
            AssertSurfacesAgree(q, "28 built");
            Assert.AreEqual(FlakConstructionResult.MaxCapacity, Start(home));
            Assert.AreEqual(28, d.ConstructedCount);
        }

        [Test]
        public void RebuildRule_Number2_OnlyAtOneFlakWithNothingQueued()
        {
            BaseController home = HomeBase();
            FillToCapacity();
            Assert.AreEqual(3, Quote(home).flakNumber, "two starting Flaks: the next purchase is #3, never #2");

            Assert.IsTrue(BaseConstruction.TryDemolishFlak(home));
            FlakConstructionQuote q = Quote(home);
            Assert.AreEqual(2, q.flakNumber);
            Assert.IsTrue(q.isRebuild);
            Assert.AreEqual(FlakConstructionResult.Available, q.status, "one Flak left: #2 rebuild");
            Assert.AreEqual(FlakConstructionResult.Started, Start(home, 2));
            Assert.AreEqual(3, Quote(home).flakNumber, "while #2 is queued the next number is #3");
            BaseConstruction.GetConstructionQueue(home).Tick(10_000);
            Assert.AreEqual(2, home.GetComponent<BaseFlakDefence>().ConstructedCount);
        }

        [Test]
        public void QueueFeeAndCapacity_Unchanged()
        {
            Assert.AreEqual(0, ProductionQueueRules.QueueFee(0));
            Assert.AreEqual(1, ProductionQueueRules.QueueFee(1));
            Assert.AreEqual(1, ProductionQueueRules.QueueFee(10));
            Assert.AreEqual(2, ProductionQueueRules.QueueFee(11));
            Assert.AreEqual(30, ProductionQueueRules.QueueFee(300));
            Assert.AreEqual(300, ProductionQueueRules.MaxUnits);

            BaseController home = HomeBase();
            ExtraOwnedBases(5);
            Assert.AreEqual(ProductionQueueResult.QueueLimitReached,
                ProductionQueueManager.EvaluateAdd(home, ProductionType.Flak, 301, _resources, out _), "more bases do not raise the 300-unit limit");
            Assert.AreEqual(ProductionQueueResult.Accepted, ProductionQueueManager.EvaluateAdd(home, ProductionType.Flak, 300, _resources, out long fee));
            Assert.AreEqual(30, fee);
        }

        [Test]
        public void OwnershipAndDestruction_StillRefuse()
        {
            BaseController home = HomeBase();
            BaseController neutral = NewBase("NEUTRAL_BASE", owned: false);
            FillToCapacity();
            Assert.AreEqual(FlakConstructionResult.NotOwned, Quote(neutral).status);
            AssertSurfacesAgree(Quote(neutral), "neutral");

            BaseController fallen = NewBase("FALLEN_BASE");
            while (fallen.GetComponent<BaseFlakDefence>().ConstructedCount > 0) Assert.IsTrue(BaseConstruction.TryDemolishFlak(fallen));
            Assert.AreEqual(FlakConstructionResult.BaseDestroyed, Quote(fallen).status);
            AssertSurfacesAgree(Quote(fallen), "fallen");
            Assert.AreEqual(FlakConstructionResult.Available, Quote(home).status);
        }
    }
}
