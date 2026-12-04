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
    /// Row 1 Box 10 production queue (phase 1, Flak): ProductionQueueRules, FeeTranche refund accounting,
    /// ProductionQueueManager and the FlakQueueAdapter over the EXISTING Flak construction system. Real Tank foundations
    /// initialised through BaseConstruction.InitialiseBase; resources from the project config (or plentiful materials
    /// for long construction runs, Gold as configured: 10,000 with capacity 10,000).
    /// </summary>
    public class ProductionQueueTests
    {
        private const string ConfigPath = "Assets/Data/Economy/HomeBaseResourceConfig.asset";
        private const long Plenty = 1_000_000_000_000L;
        private static readonly ResourceType C = ResourceType.Concrete, I = ResourceType.Iron, A = ResourceType.Aluminium, G = ResourceType.Gold;

        private readonly List<Object> _created = new List<Object>();
        private ConstructionSettings _settings;
        private ResourceManager _resources;
        private int _nextX;

        [SetUp]
        public void SetUp()
        {
            _settings = Resources.Load<ConstructionSettings>(ConstructionSettings.ResourcePath);
            _nextX = 0;
        }

        [TearDown]
        public void TearDown()
        {
            foreach (ResourceManager m in Object.FindObjectsByType<ResourceManager>(FindObjectsInactive.Include)) _created.Add(m.gameObject);
            foreach (BuildingInstance b in Object.FindObjectsByType<BuildingInstance>(FindObjectsInactive.Include))
                if (b.transform.parent == null) _created.Add(b.gameObject);
            foreach (Object o in _created) if (o != null) Object.DestroyImmediate(o);
            _created.Clear();
        }

        // ------------------------------------------------------------ helpers

        private void UseProjectResources()
        {
            _resources = ResourceManager.GetOrCreate();
            _created.Add(_resources.gameObject);
            Assert.IsTrue(_resources.Initialize(AssetDatabase.LoadAssetAtPath<HomeBaseResourceConfig>(ConfigPath)), _resources.LastError);
        }

        private void UsePlentifulMaterials()
        {
            var project = AssetDatabase.LoadAssetAtPath<HomeBaseResourceConfig>(ConfigPath);
            var entries = project.Entries.Select(e =>
                e.Resource == C || e.Resource == I || e.Resource == A ? new ResourceConfigEntry(e.Resource, Plenty, true, Plenty, false, 0, 0) : e).ToList();
            HomeBaseResourceConfig config = HomeBaseResourceConfig.CreateRuntime(entries);
            _created.Add(config);
            _resources = ResourceManager.GetOrCreate();
            _created.Add(_resources.gameObject);
            Assert.IsTrue(_resources.Initialize(config), _resources.LastError);
        }

        private BaseController NewBase(string id, string owner = BaseController.PlayerOwnerId)
        {
            GameObject root = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/BaseFoundations/Tank Foundation.prefab"));
            _created.Add(root);
            root.transform.position = new Vector3(80f * _nextX++, 0f, 0f);
            root.transform.localScale = Vector3.one * 6.5f;
            BaseController c = root.AddComponent<BaseController>();
            c.InitializeIdentity(id, "Tank Base");
            Assert.AreEqual(BaseConstruction.InitResult.Initialised, BaseConstruction.InitialiseBase(c, _settings, null, out string e), e);
            c.SetOwner(owner);
            return c;
        }

        private long Bal(ResourceType r) { Assert.IsTrue(_resources.TryGetBalance(r, out long v)); return v; }
        private static BaseProductionQueue Q(BaseController c) => ProductionQueueManager.GetQueue(c);
        private static BaseFlakConstruction Construction(BaseController c) => BaseConstruction.GetConstructionQueue(c);
        private static BaseFlakDefence Defence(BaseController c) => c.GetComponent<BaseFlakDefence>();

        private static void FinishCurrentConstruction(BaseController c)
        {
            BaseFlakConstruction q = Construction(c);
            Assert.IsNotNull(q);
            q.Tick(q.CurrentRemainingSeconds + 0.001);
        }

        private void SpendTo(ResourceType r, long amount)
        {
            long now = Bal(r);
            if (now > amount) Assert.IsTrue(_resources.TrySpend(r, now - amount));
        }

        private ProductionQueueOperation Add(BaseController c, int qty, int expected = -1) =>
            ProductionQueueManager.AddOrder(c, ProductionType.Flak, qty, _resources, expected);

        // ------------------------------------------------------------ 1. fee

        [TestCase(1, 1)] [TestCase(10, 1)] [TestCase(11, 2)] [TestCase(20, 2)] [TestCase(21, 3)]
        [TestCase(50, 5)] [TestCase(100, 10)] [TestCase(200, 20)] [TestCase(300, 30)] [TestCase(0, 0)]
        public void QueueFee_IsCeilingOfQuantityOverTen(int quantity, int fee)
        {
            Assert.AreEqual(fee, ProductionQueueRules.QueueFee(quantity));
            Assert.AreEqual(300, ProductionQueueRules.MaxUnits);
        }

        // ------------------------------------------------------------ 2. refund accounting (pure)

        [Test]
        public void Tranche_FullRemoval_RefundsTheWholeFee()
        {
            var t = new FeeTranche(20, 2);
            Assert.AreEqual(20, t.Remove(20, out long r));
            Assert.AreEqual(2, r);
            Assert.AreEqual(0, t.Remove(5, out long none)); Assert.AreEqual(0, none);
        }

        [Test]
        public void Tranche_PartialRemovals_CumulativeFloor_FinalRemainder()
        {
            var t = new FeeTranche(20, 2);
            t.Remove(5, out long r1); Assert.AreEqual(0, r1, "floor(2*5/20) = 0");
            t.Remove(5, out long r2); Assert.AreEqual(1, r2, "cumulative floor(2*10/20) = 1");
            t.Remove(9, out long r3); Assert.AreEqual(0, r3, "floor(2*19/20) = 1, already refunded");
            t.Remove(1, out long r4); Assert.AreEqual(1, r4, "last unstarted unit: the exact remainder");
            Assert.AreEqual(2, t.refunded);
        }

        [Test]
        public void Tranche_ConsumedUnitsKeepTheirFee()
        {
            var small = new FeeTranche(10, 1);
            Assert.IsTrue(small.Consume());
            small.Remove(9, out long r); Assert.AreEqual(0, r, "1 Gold for 10 units, 1 started: nothing refundable");
            var big = new FeeTranche(20, 2);
            big.Consume();
            big.Remove(19, out long r2); Assert.AreEqual(1, r2, "2 - ceil(2*1/20) = 1");
            var done = new FeeTranche(10, 1);
            for (int i = 0; i < 10; i++) Assert.IsTrue(done.Consume());
            Assert.AreEqual(0, done.Remove(1, out long r3)); Assert.AreEqual(0, r3, "completed units: nothing to refund");
        }

        [Test]
        public void Tranche_NoSequenceOfEditsRefundsMoreThanPaid()
        {
            var rng = new System.Random(1234);
            for (int trial = 0; trial < 2000; trial++)
            {
                int q = rng.Next(1, 301);
                var t = new FeeTranche(q, ProductionQueueRules.QueueFee(q));
                long total = 0;
                while (t.Unstarted > 0)
                {
                    if (rng.Next(3) == 0) t.Consume();
                    else { t.Remove(rng.Next(1, 4), out long d); total += d; Assert.GreaterOrEqual(d, 0); }
                    Assert.LessOrEqual(total, t.fee, "never more than paid");
                    Assert.LessOrEqual(total, t.fee - ProductionQueueRules.CeilDiv(t.fee * t.consumed, q), "consumed units keep their share");
                }

                Assert.AreEqual(total, t.refunded);
                if (t.consumed == 0) Assert.AreEqual(t.fee, total, "nothing started: everything refunded in the end");
            }

            var single = new FeeTranche(300, 30);
            long sum = 0;
            for (int i = 0; i < 300; i++) { single.Remove(1, out long d); sum += d; }
            Assert.AreEqual(30, sum, "300 one-unit removals refund exactly 30");
        }

        // ------------------------------------------------------------ 3. capacity and fee charging

        [Test]
        public void Capacity_Exactly300_Then301Rejected_NoFeeOnReject()
        {
            UseProjectResources();
            BaseController b = NewBase("BASE_TANK_001");
            ProductionQueueManager.Pause(b); // keep everything unstarted for the capacity check
            Assert.AreEqual(ProductionQueueResult.QueueLimitReached, Add(b, 301).result);
            Assert.AreEqual(10_000, Bal(G));
            ProductionQueueOperation op = Add(b, 300);
            Assert.AreEqual(ProductionQueueResult.Accepted, op.result);
            Assert.AreEqual(30, op.feeCharged);
            Assert.AreEqual(10_000 - 30, Bal(G));
            Assert.AreEqual(300, Q(b).UsedUnits);
            Assert.AreEqual(ProductionQueueResult.QueueLimitReached, Add(b, 1).result);
            Assert.AreEqual(10_000 - 30, Bal(G), "rejected: no fee");
            Assert.AreEqual(ProductionQueueResult.QueueLimitReached, ProductionQueueManager.IncreaseOrder(b, op.orderId, 1, _resources).result);
        }

        [Test]
        public void Capacity_RemainingRespected_StaleAndRapidClicksRejected()
        {
            UseProjectResources();
            BaseController b = NewBase("BASE_TANK_001");
            ProductionQueueManager.Pause(b);
            Assert.AreEqual(ProductionQueueResult.Accepted, Add(b, 200).result);
            Assert.AreEqual(ProductionQueueResult.QueueLimitReached, Add(b, 101).result);
            Assert.AreEqual(ProductionQueueResult.Accepted, Add(b, 100, expected: 200).result);
            long gold = Bal(G);
            Assert.AreEqual(ProductionQueueResult.QueueChanged, Add(b, 1, expected: 200).result, "a second click made on the old view");
            Assert.AreEqual(gold, Bal(G));
            Assert.AreEqual(300, Q(b).UsedUnits);
        }

        [Test]
        public void Capacity_IsPerBase_AndBox2OrdersDoNotCount()
        {
            UsePlentifulMaterials();
            BaseController a = NewBase("A"), b = NewBase("B");
            Assert.AreEqual(FlakConstructionResult.Started, BaseConstruction.TryStartFlakConstruction(a)); // Box 2
            Assert.AreEqual(0, ProductionQueueManager.UsedUnits(a), "Box 2 orders are not Box 10 units");
            ProductionQueueManager.Pause(a);
            ProductionQueueManager.Pause(b);
            Assert.AreEqual(ProductionQueueResult.Accepted, Add(a, 300).result);
            Assert.AreEqual(ProductionQueueResult.Accepted, Add(b, 300).result, "independent capacity");
            Assert.AreEqual(300, Q(a).UsedUnits);
            Assert.AreEqual(300, Q(b).UsedUnits);
        }

        [Test]
        public void InsufficientGold_RejectsAtomically()
        {
            UseProjectResources();
            BaseController b = NewBase("BASE_TANK_001");
            SpendTo(G, 1);
            Assert.AreEqual(ProductionQueueResult.InsufficientGold, Add(b, 11).result, "11 units cost 2 Gold");
            Assert.AreEqual(1, Bal(G));
            Assert.IsTrue(Q(b) == null || Q(b).Orders.Count == 0);
            Assert.AreEqual(ProductionQueueResult.Accepted, Add(b, 10).result);
            Assert.AreEqual(0, Bal(G), "never negative");
        }

        [Test]
        public void TroopsAndNotOwnedBases_AreRefused()
        {
            UseProjectResources();
            BaseController mine = NewBase("BASE_TANK_001");
            Assert.AreEqual(ProductionQueueResult.TypeUnavailable, ProductionQueueManager.AddOrder(mine, ProductionType.Troop, 10, _resources).result);
            Assert.IsTrue(ProductionQueueManager.Adapter(ProductionType.Troop).IsAvailable, "troops: AddTroopOrder (universal queue)");
            foreach (string owner in new[] { BaseController.NeutralOwnerId, "ENEMY_1" })
            {
                BaseController b = NewBase("BASE_" + owner, owner);
                Assert.AreEqual(ProductionQueueResult.NotOwned, Add(b, 10).result, owner);
                Assert.AreEqual(ProductionQueueResult.NotOwned, ProductionQueueManager.Pause(b).result);
            }

            Assert.AreEqual(10_000, Bal(G));
        }

        // ------------------------------------------------------------ 4. Flak integration

        [Test]
        public void Order_StartsOneFlakAtATime_ThroughTheExistingSystem_BuildsExactlyN()
        {
            UsePlentifulMaterials();
            BaseController b = NewBase("BASE_TANK_001");
            Assert.AreEqual(ProductionQueueResult.Accepted, Add(b, 3).result);
            long c0 = Bal(C), i0 = Bal(I), a0 = Bal(A);
            for (int n = 3; n <= 5; n++)
            {
                Assert.AreEqual(ProductionQueueState.Running, ProductionQueueManager.Process(b), "#" + n);
                Assert.AreEqual(ProductionQueueState.Running, ProductionQueueManager.Process(b), "a second step never starts another Flak");
                Assert.AreEqual(1, Construction(b).Count, "exactly one Flak queued in the existing system");
                BaseFlakConstruction.Order order = Construction(b).Current;
                Assert.AreEqual(n, order.FlakNumber);
                Assert.AreEqual(Q(b).ActiveToken, order.SlotId, "Box 10 tracks its own order by its reserved position");
                Assert.IsTrue(FlakConstructionRules.TryGetCost(n, out FlakConstructionCost cost));
                Assert.AreEqual(c0 - cost.concrete, Bal(C), "existing #" + n + " price");
                Assert.AreEqual(i0 - cost.iron, Bal(I)); Assert.AreEqual(a0 - cost.aluminium, Bal(A));
                Assert.AreEqual(cost.durationSeconds, order.DurationSeconds, "existing construction time");
                Assert.AreEqual(1, Defence(b).ReservedCount, "position reserved by the existing system");
                Assert.AreEqual(3 - (n - 3), Q(b).UsedUnits, "the active unit still counts");
                c0 = Bal(C); i0 = Bal(I); a0 = Bal(A);
                FinishCurrentConstruction(b); // the completion starts the next Flak at once (universal queue feed)
            }

            ProductionQueueManager.Process(b);
            Assert.AreEqual(5, Defence(b).ConstructedCount, "2 starting + exactly 3 built");
            Assert.AreEqual(0, Q(b).Orders.Count, "completed order removed");
            Assert.AreEqual(0, Q(b).UsedUnits, "completion frees capacity");
            Assert.AreEqual(ProductionQueueState.Empty, Q(b).State);
        }

        [Test]
        public void Box2OrdersFinishFirst_Box10Waits_AndKeepsSequence()
        {
            UsePlentifulMaterials();
            BaseController b = NewBase("BASE_TANK_001");
            Assert.AreEqual(FlakConstructionResult.Started, BaseConstruction.TryStartFlakConstruction(b)); // Box 2: #3
            Add(b, 2);
            Assert.AreEqual(ProductionQueueState.WaitingForExistingConstruction, ProductionQueueManager.Process(b));
            Assert.AreEqual(1, Construction(b).Count, "nothing started while Box 2 builds");
            FinishCurrentConstruction(b);
            Assert.AreEqual(ProductionQueueState.Running, ProductionQueueManager.Process(b));
            Assert.AreEqual(4, Construction(b).Current.FlakNumber, "Box 10 continues with #4");

            // Box 2 adds while Box 10 builds: Box 10 finishes its Flak, then waits for Box 2's.
            Assert.AreEqual(FlakConstructionResult.Started, BaseConstruction.TryStartFlakConstruction(b)); // Box 2: #5
            FinishCurrentConstruction(b);
            Assert.AreEqual(ProductionQueueState.WaitingForExistingConstruction, ProductionQueueManager.Process(b));
            Assert.AreEqual(1, Q(b).Orders[0].completed);
            Assert.AreEqual(5, Construction(b).Current.FlakNumber);
            FinishCurrentConstruction(b);
            Assert.AreEqual(ProductionQueueState.Running, ProductionQueueManager.Process(b));
            Assert.AreEqual(6, Construction(b).Current.FlakNumber);
        }

        [Test]
        public void MaximumFlakCapacity_PausesPermanently_KeepsRemaining_UntilEdited()
        {
            UsePlentifulMaterials();
            BaseController b = NewBase("BASE_TANK_001");
            Assert.AreEqual(ProductionQueueResult.Accepted, Add(b, 30).result);
            for (int guard = 0; guard < 40; guard++)
            {
                ProductionQueueState s = ProductionQueueManager.Process(b);
                if (s != ProductionQueueState.Running) break;
                FinishCurrentConstruction(b);
            }

            Assert.AreEqual(28, Defence(b).ConstructedCount, "the 28-Flak maximum is still enforced");
            Assert.AreEqual(ProductionQueueState.AutomaticallyPaused, Q(b).State);
            Assert.AreEqual(ProductionPauseReason.MaximumFlakCapacity, Q(b).PauseReason);
            Assert.IsTrue(Q(b).PausePermanent);
            StringAssert.StartsWith("MAXIMUM FLAK CAPACITY REACHED", Q(b).PauseText);
            Assert.AreEqual(4, Q(b).Orders[0].remaining, "30 - 26 built: kept, not skipped");
            Assert.AreEqual(ProductionQueueState.AutomaticallyPaused, ProductionQueueManager.Process(b), "stays paused");
            ProductionQueueOperation op = ProductionQueueManager.RemoveOrder(b, Q(b).Orders[0].id, _resources);
            Assert.AreEqual(ProductionQueueResult.Removed, op.result);
            Assert.AreEqual(ProductionQueueState.Empty, ProductionQueueManager.Process(b));
        }

        // ------------------------------------------------------------ 5. pause / resume

        [TestCase(ResourceType.Concrete)]
        [TestCase(ResourceType.Iron)]
        [TestCase(ResourceType.Aluminium)]
        public void InsufficientMaterial_AutoPauses_ThenResumes(ResourceType material)
        {
            UseProjectResources();
            BaseController b = NewBase("BASE_TANK_001");
            Add(b, 5);
            SpendTo(material, 0);
            long c0 = Bal(C), i0 = Bal(I), a0 = Bal(A);
            Assert.AreEqual(ProductionQueueState.AutomaticallyPaused, ProductionQueueManager.Process(b));
            Assert.AreEqual(ProductionPauseReason.InsufficientResources, Q(b).PauseReason);
            StringAssert.Contains(material.ToString(), Q(b).PauseText);
            Assert.IsTrue(Construction(b) == null || Construction(b).Count == 0, "nothing started");
            Assert.AreEqual(c0, Bal(C)); Assert.AreEqual(i0, Bal(I)); Assert.AreEqual(a0, Bal(A));
            Assert.AreEqual(5, Q(b).Orders[0].remaining, "order and quantity preserved");
            _resources.Tick(60f); // passive replenishment refills the material
            Assert.AreEqual(ProductionQueueState.Running, ProductionQueueManager.Process(b), "automatic resume");
            Assert.AreEqual(4, Q(b).Orders[0].remaining);
        }

        [Test]
        public void StorageInsufficient_AutoPauses()
        {
            UseProjectResources();
            BaseController b = NewBase("BASE_TANK_001");
            Assert.IsTrue(_resources.TrySetCapacity(C, 10_000, out _), "below Flak #3's 20,000 Concrete");
            // The ledger keeps a balance above a lowered limit, and a price already held is never refused for storage
            // (2026-12-02): drain Concrete so passive production would have to collect the price, which storage forbids.
            Assert.IsTrue(_resources.TryGetBalance(C, out long concrete));
            Assert.IsTrue(_resources.TrySpend(C, concrete - 5_000));
            Add(b, 1);
            Assert.AreEqual(ProductionQueueState.AutomaticallyPaused, ProductionQueueManager.Process(b));
            Assert.AreEqual(ProductionPauseReason.StorageInsufficient, Q(b).PauseReason);
            StringAssert.StartsWith("STORAGE INSUFFICIENT", Q(b).PauseText);
        }

        [Test]
        public void ManualPause_BlocksNewStarts_SurvivesResourceChanges_ActiveFinishes()
        {
            UsePlentifulMaterials();
            BaseController b = NewBase("BASE_TANK_001");
            Add(b, 3);
            Assert.AreEqual(ProductionQueueState.Running, ProductionQueueManager.Process(b));
            Assert.AreEqual(ProductionQueueResult.Paused, ProductionQueueManager.Pause(b).result);
            Assert.AreEqual(ProductionQueueState.ManuallyPaused, Q(b).State);
            FinishCurrentConstruction(b);
            Assert.IsTrue(_resources.TrySpend(C, 1), "a resource change while paused");
            Assert.AreEqual(ProductionQueueState.ManuallyPaused, ProductionQueueManager.Process(b), "active Flak finished, nothing new; the manual pause holds");
            Assert.AreEqual(3, Defence(b).ConstructedCount, "the active Flak completed during the pause");
            Assert.AreEqual(2, Q(b).Orders[0].remaining);
            Assert.AreEqual(0, Construction(b).Count);
            Assert.AreEqual(ProductionQueueResult.Resumed, ProductionQueueManager.Resume(b).result);
            Assert.AreEqual(ProductionQueueState.Running, Q(b).State);
            Assert.AreEqual(1, Construction(b).Count);
        }

        [Test]
        public void FallenBase_CannotStartProduction()
        {
            UsePlentifulMaterials();
            BaseController b = NewBase("BASE_TANK_001");
            Add(b, 2);
            while (BaseConstruction.TryDemolishFlak(b)) { }
            Assert.AreEqual(ProductionQueueState.AutomaticallyPaused, ProductionQueueManager.Process(b));
            Assert.AreEqual(ProductionPauseReason.BaseDestroyed, Q(b).PauseReason);
            Assert.IsTrue(Construction(b) == null || Construction(b).Count == 0);
        }

        // ------------------------------------------------------------ 6. editing and refunds

        [Test]
        public void ReduceIncreaseRemove_WaitingOrder_FeesAndRefunds()
        {
            UseProjectResources();
            BaseController b = NewBase("BASE_TANK_001");
            ProductionQueueManager.Pause(b);
            ProductionQueueOperation add = Add(b, 20);
            Assert.AreEqual(2, add.feeCharged);
            ProductionQueueOperation inc = ProductionQueueManager.IncreaseOrder(b, add.orderId, 10, _resources);
            Assert.AreEqual(ProductionQueueResult.Updated, inc.result);
            Assert.AreEqual(1, inc.feeCharged, "fee on the added 10 only");
            Assert.AreEqual(10_000 - 3, Bal(G));
            Assert.AreEqual(2, Q(b).Find(add.orderId).tranches.Count);
            long concrete = Bal(C);

            ProductionQueueOperation red = ProductionQueueManager.ReduceOrder(b, add.orderId, 5, _resources);
            Assert.AreEqual(ProductionQueueResult.Updated, red.result);
            Assert.AreEqual(25, Q(b).UsedUnits, "capacity freed immediately");
            Assert.AreEqual(0, red.refundOwed, "newest tranche (10 for 1 Gold): floor(1*5/10) = 0");
            ProductionQueueOperation red2 = ProductionQueueManager.ReduceOrder(b, add.orderId, 5, _resources);
            Assert.AreEqual(1, red2.refundOwed, "the newest tranche fully removed: its exact Gold");
            ProductionQueueOperation rem = ProductionQueueManager.RemoveOrder(b, add.orderId, _resources);
            Assert.AreEqual(ProductionQueueResult.Removed, rem.result);
            Assert.AreEqual(2, rem.refundOwed);
            Assert.AreEqual(rem.refundOwed, rem.refundCredited);
            Assert.AreEqual(10_000, Bal(G), "all 3 Gold back: nothing started");
            Assert.AreEqual(concrete, Bal(C), "no construction material spent or refunded");
            Assert.AreEqual(0, Q(b).Orders.Count);
        }

        [Test]
        public void RemovingTheActiveOrder_ActiveFlakFinishes_ItsFeeConsumed()
        {
            UsePlentifulMaterials();
            BaseController b = NewBase("BASE_TANK_001");
            ProductionQueueOperation add = Add(b, 5); // 1 Gold
            ProductionQueueManager.Process(b);
            long concrete = Bal(C);
            ProductionQueueOperation rem = ProductionQueueManager.RemoveOrder(b, add.orderId, _resources);
            Assert.AreEqual(ProductionQueueResult.Updated, rem.result, "the order stays while its Flak builds");
            Assert.AreEqual(0, rem.refundOwed, "5 units for 1 Gold, 1 started: 1 - ceil(1/5) = 0 refundable");
            Assert.AreEqual(0, Q(b).Find(add.orderId).remaining);
            Assert.AreEqual(1, Q(b).UsedUnits, "only the active unit");
            Assert.AreEqual(ProductionQueueResult.NothingToRemove, ProductionQueueManager.ReduceOrder(b, add.orderId, 1, _resources).result,
                "the active unit cannot be removed");
            Assert.AreEqual(1, Construction(b).Count, "not cancelled");
            Assert.AreEqual(concrete, Bal(C), "construction materials not refunded");
            FinishCurrentConstruction(b);
            ProductionQueueManager.Process(b);
            Assert.AreEqual(3, Defence(b).ConstructedCount);
            Assert.AreEqual(0, Q(b).Orders.Count, "removed after its Flak completed");
        }

        [Test]
        public void GoldCapacity_LimitsTheCreditedRefund_AndReportsIt()
        {
            UseProjectResources();
            BaseController b = NewBase("BASE_TANK_001");
            ProductionQueueManager.Pause(b);
            ProductionQueueOperation add = Add(b, 20);
            Assert.IsTrue(_resources.Ledger.TryAdd(G, 2), "Gold back at its 10,000 capacity");
            ProductionQueueOperation rem = ProductionQueueManager.RemoveOrder(b, add.orderId, _resources);
            Assert.AreEqual(2, rem.refundOwed);
            Assert.AreEqual(0, rem.refundCredited);
            Assert.AreEqual(2, rem.RefundUncredited, "reported, not silently claimed");
            Assert.AreEqual(10_000, Bal(G));
        }

        // ------------------------------------------------------------ 7. ownership

        [Test]
        public void OwnershipLoss_ClearsQueue_RefundsUnstarted_ActiveFlakContinues_NewOwnerStartsEmpty()
        {
            UsePlentifulMaterials();
            BaseController b = NewBase("BASE_TANK_001");
            Add(b, 20); // 2 Gold
            ProductionQueueManager.Process(b);
            Assert.AreEqual(10_000 - 2, Bal(G));
            b.SetOwner("ENEMY_1");
            Assert.AreEqual(ProductionQueueState.Empty, ProductionQueueManager.Process(b));
            Assert.AreEqual(0, Q(b).Orders.Count, "cleared");
            Assert.AreEqual(0, Q(b).UsedUnits);
            Assert.AreEqual(1, Q(b).LastRefund.refundOwed, "20 units for 2 Gold, 1 started: 2 - ceil(2/20) = 1 back");
            Assert.AreEqual(10_000 - 1, Bal(G));
            Assert.AreEqual(1, Construction(b).Count, "the started Flak keeps building under the existing system");
            Assert.AreEqual(ProductionQueueResult.NotOwned, Add(b, 1).result, "the previous owner cannot manage it");

            Assert.IsTrue(DebugOwnership.TryAssignToPlayer(b, out _));
            Assert.AreEqual(0, Q(b).Orders.Count, "new owner: empty queue");
            Assert.IsFalse(Q(b).ManuallyPaused);
            Add(b, 1);
            Assert.AreEqual(ProductionQueueState.WaitingForExistingConstruction, ProductionQueueManager.Process(b), "the old Flak is ordinary existing construction now");
            FinishCurrentConstruction(b);
            Assert.AreEqual(ProductionQueueState.Running, ProductionQueueManager.Process(b));
        }

        [Test]
        public void QueuesAreIndependentPerBase()
        {
            UsePlentifulMaterials();
            BaseController a = NewBase("A"), b = NewBase("B");
            Add(a, 3);
            ProductionQueueManager.Process(a);
            ProductionQueueManager.Process(b);
            Assert.IsNull(Q(b), "no queue created on B");
            Assert.AreEqual(1, Construction(a).Count);
            Assert.IsTrue(Construction(b) == null || Construction(b).Count == 0);
            ProductionQueueManager.Pause(b);
            Assert.IsFalse(Q(a).ManuallyPaused);
        }

        [Test]
        public void FlakEstimate_UsesExistingPrices_AndFlagsTheMaximum()
        {
            FlakConstructionCost est = ProductionQueueRules.EstimateFlakCost(27, 4, out int buildable, out int beyond);
            Assert.AreEqual(2, buildable);
            Assert.AreEqual(2, beyond);
            FlakConstructionRules.TryGetCost(27, out FlakConstructionCost c27);
            FlakConstructionRules.TryGetCost(28, out FlakConstructionCost c28);
            Assert.AreEqual(c27.concrete + c28.concrete, est.concrete);
        }
    }
}
