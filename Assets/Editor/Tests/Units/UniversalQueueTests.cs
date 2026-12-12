using System.Collections.Generic;
using System.Linq;
using Ironveil.Economy;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Ironveil.Units.Tests
{
    /// <summary>
    /// UNIVERSAL QUEUE, CANCEL, HALF TIME AND HUD USAGE (2026-12-03): one queue per base for Flaks and troops, processed
    /// in order one item at a time; troops paid when added, no fee, sharing the 300-item capacity with Flaks; a troop the Group Limit cannot take stays
    /// pending (never charged again) while later items proceed; cancelling the item in production refunds 90% above
    /// storage capacity, atomically; one Half-Time Build mechanism; Military / Economy "used / total".
    /// </summary>
    public class UniversalQueueTests : UnitTestFixture
    {
        private const string Bt7Path = "Assets/Data/Units/WW2/Light Tanks/BT-7.asset";

        private static BaseFlakConstruction Construction(BaseController b) => BaseConstruction.GetConstructionQueue(b);
        private static BaseProductionQueue Queue(BaseController b) => ProductionQueueManager.GetQueue(b);

        /// <summary>A Tank base with plenty of every resource for Flaks and troops.</summary>
        private BaseController RichBase()
        {
            BaseController b = NewBase("Tank");
            foreach (ResourceType r in new[] { ResourceType.Concrete, ResourceType.Iron, ResourceType.Aluminium })
            {
                resources.TryGetCapacity(r, out long cap);
                resources.TryGetBalance(r, out long bal);
                if (cap > bal) Grant(r, cap - bal);
            }

            GrantTanks(20);
            Grant(ResourceType.Gold, 1000);
            return b;
        }

        private static void FinishFlak(BaseController b)
        {
            BaseFlakConstruction c = Construction(b);
            Assert.IsNotNull(c.Current, "a Flak is building");
            c.Tick(c.Current.RemainingSeconds + 0.001);
        }

        [Test]
        public void Interleaved_FlaksAndTroops_ProcessedInQueueOrder_OneAtATime_LeftoverTimeCarries()
        {
            BaseController b = RichBase();
            Assert.IsTrue(ProductionQueueManager.AddSingleFlak(b).Succeeded, "Box 2 path: one Flak, no fee");
            long ironBefore = Bal(ResourceType.Iron);
            ProductionQueueOperation troops = ProductionQueueManager.AddTroopOrder(b, def, 2);
            Assert.AreEqual(ProductionQueueResult.Accepted, troops.result);
            Assert.AreEqual(ironBefore, Bal(ResourceType.Iron), "no reservation (2026-12-12): nothing is charged when the troops are added");
            Assert.IsTrue(ProductionQueueManager.AddOrder(b, ProductionType.Flak, 1).Succeeded);

            BaseProductionQueue q = Queue(b);
            Assert.AreEqual(ProductionType.Flak, q.ActiveType, "the first item is in production");
            Assert.IsTrue(UnitProductionRules.GetQueue(b) == null || UnitProductionRules.GetQueue(b).Count == 0, "troops wait their turn");
            Assert.AreEqual(1, Construction(b).Count, "one Flak at a time");
            Assert.AreEqual(2, ProductionQueueManager.TroopsQueued(b));

            FinishFlak(b); // completion feeds the queue synchronously
            Assert.AreEqual(ProductionType.Troop, q.ActiveType, "the troops come next, in order");
            Assert.AreEqual(0, Construction(b).Count, "the later Flak waits");
            BaseUnitProduction line = UnitProductionRules.GetQueue(b);
            Assert.AreEqual(1, line.Count, "the line holds only the troop in production");
            Assert.IsTrue(line.CurrentInProduction);
            Assert.AreEqual(ironBefore - 300000L, Bal(ResourceType.Iron), "the first troop pays its price as it starts; the second still waits unpaid");

            // First troop finishes with 7 s to spare: the second starts at once with those 7 s already elapsed.
            Assert.AreEqual(1, line.Tick(line.CurrentRemainingSeconds + 7.0));
            Assert.AreEqual(ProductionType.Troop, q.ActiveType);
            Assert.AreEqual(7.0, line.Current.ElapsedSeconds, 1e-6, "leftover time carried into the next troop");
            Assert.AreEqual(ironBefore - 2 * 300000L, Bal(ResourceType.Iron), "the second troop paid once, as it started");
            line.Tick(line.CurrentRemainingSeconds);
            for (int i = 0; i < 40 && line.Count > 0; i++) { Run(1f); line.Tick(0.0); } // the first troop clears the gate
            Assert.AreEqual(0, line.Count);
            Assert.AreEqual(ProductionType.Flak, q.ActiveType, "then the second Flak");
            Assert.AreEqual(1, Construction(b).Count);
            FinishFlak(b);
            Assert.IsFalse(q.HasActive);
            Assert.AreEqual(0, q.Orders.Count, "everything processed");
        }

        [Test]
        public void TroopQueue_NoFee_SharesTheOneCapacityWithFlaks()
        {
            BaseController b = RichBase();
            UnitDefinition cheap = TestTroop("Cheap Troop", 1, 10f);
            AllowAtTank(cheap);
            long gold = Bal(ResourceType.Gold);
            ProductionQueueOperation op = ProductionQueueManager.AddTroopOrder(b, cheap, 200);
            Assert.AreEqual(ProductionQueueResult.Accepted, op.result);
            Assert.AreEqual(0, op.feeCharged);
            Assert.AreEqual(gold, Bal(ResourceType.Gold), "no queue fee for troops");
            Assert.AreEqual(200, ProductionQueueManager.TroopsQueued(b));
            Assert.AreEqual(200, ProductionQueueManager.UsedUnits(b), "troops use the shared capacity");
            Assert.AreEqual(ProductionQueueResult.QueueLimitReached, ProductionQueueManager.AddOrder(b, ProductionType.Flak, 101).result, "only 100 places left for Flaks");
            Assert.IsTrue(ProductionQueueManager.AddOrder(b, ProductionType.Flak, 100).Succeeded, "200 troops + 100 Flaks = 300");
            Assert.AreEqual(300, ProductionQueueManager.UsedUnits(b));
            Assert.AreEqual(ProductionQueueResult.QueueLimitReached, ProductionQueueManager.AddOrder(b, ProductionType.Flak, 1).result);
            Assert.AreEqual(ProductionQueueResult.QueueLimitReached, ProductionQueueManager.AddTroopOrder(b, cheap, 1).result);
        }

        [Test]
        public void Troop_Unaffordable_IsQueued_NothingCharged_PausesForResources()
        {
            // Superseded rule (2026-12-12, no resource reservation): an order the player cannot pay for yet is ACCEPTED;
            // nothing is charged and the queue pauses until each unit's price is available when it starts.
            BaseController b = NewBase("Tank");
            Assert.IsTrue(resources.TrySpend(ResourceType.Iron, Bal(ResourceType.Iron) - 100_000, out _), "leave less Iron than one troop's 300,000");
            long iron = Bal(ResourceType.Iron);
            ProductionQueueOperation op = ProductionQueueManager.AddTroopOrder(b, def, 300);
            Assert.AreEqual(ProductionQueueResult.Accepted, op.result);
            Assert.AreEqual(iron, Bal(ResourceType.Iron), "nothing charged at queue time");
            Assert.AreEqual(300, ProductionQueueManager.TroopsQueued(b), "all 300 wait in the queue");
            BaseProductionQueue q = Queue(b);
            ProductionQueueManager.Process(b);
            Assert.IsFalse(q.HasActive, "nothing starts while the price is short");
            Assert.AreEqual(ProductionQueueState.AutomaticallyPaused, q.State);
            Assert.AreEqual(ProductionPauseReason.InsufficientResources, q.PauseReason);
            Assert.AreEqual(iron, Bal(ResourceType.Iron), "still nothing charged");
        }

        [Test]
        public void GroupLimit_BlockedTroopStaysPending_NotChargedAgain_LaterItemsProceed_ResumesWhenRoomFrees()
        {
            BaseController b = RichBase();
            TroopGroups.GroupLimitOverride = 0; // no group room at all
            ProductionQueueManager.AddTroopOrder(b, def, 1);
            long iron = Bal(ResourceType.Iron), mil = Bal(ResourceType.Military);
            Assert.IsTrue(ProductionQueueManager.AddSingleFlak(b).Succeeded);
            UnitDefinition bt7 = AssetDatabase.LoadAssetAtPath<UnitDefinition>(Bt7Path);
            foreach (UnitCost c in bt7.costs) Grant(c.resource, c.amount);
            ProductionQueueManager.AddTroopOrder(b, bt7, 1); // a later troop, also blocked
            iron = Bal(ResourceType.Iron); mil = Bal(ResourceType.Military);

            BaseProductionQueue q = Queue(b);
            Assert.AreEqual(ProductionType.Flak, q.ActiveType, "the Flak behind the blocked troop proceeds");
            Assert.AreSame(def, q.Orders.First(o => o.type == ProductionType.Troop).unit, "the blocked troop keeps its place ahead of the later one");
            Assert.AreEqual(2, q.PendingTroops(), "both troops stay pending, not discarded");
            FinishFlak(b);
            ProductionQueueManager.Process(b);
            Assert.IsFalse(q.HasActive);
            Assert.AreEqual(ProductionQueueState.AutomaticallyPaused, q.State);
            Assert.AreEqual(ProductionPauseReason.GroupCapacity, q.PauseReason);
            StringAssert.Contains("GROUP CAPACITY", q.PauseText);
            for (int i = 0; i < 5; i++) ProductionQueueManager.Process(b);
            Assert.AreEqual(mil, Bal(ResourceType.Military), "nothing charged while it waits for group room");
            Assert.AreEqual(iron, Bal(ResourceType.Iron), "nothing charged or refunded while it waits");

            TroopGroups.GroupLimitOverride = PlayerLimitRules.HomeBaseGroupLimit;
            ProductionQueueManager.Process(b);
            Assert.AreEqual(ProductionType.Troop, q.ActiveType, "starts as soon as the Group Limit has room");
            Assert.AreSame(def, TroopQueueAdapter.OrderOf(q.ActiveToken).Definition, "reconsidered first: queue position kept");
            Assert.AreEqual(1, q.PendingTroops(bt7), "the later troop still waits behind it");
            long defMil = def.costs.Where(c => c.resource == ResourceType.Military).Sum(c => c.amount);
            Assert.AreEqual(mil - defMil, Bal(ResourceType.Military), "charged exactly once, when it starts");
            Assert.AreEqual(iron - 300000L, Bal(ResourceType.Iron), "charged exactly once, when it starts");
            Assert.AreEqual(1, TroopGroups.ReservedCount, "its capacity slot is reserved at once");
        }

        [Test]
        public void CancelFlak_Refunds90Percent_AboveCapacity_ReleasesPosition_NextItemStarts_NoDoubleRefund_FeeKept()
        {
            BaseController b = RichBase();
            Assert.IsTrue(ProductionQueueManager.AddOrder(b, ProductionType.Flak, 2).Succeeded);
            ProductionQueueManager.Process(b);
            BaseProductionQueue q = Queue(b);
            BaseFlakDefence defence = BaseConstruction.GetDefence(b);
            Assert.AreEqual(ProductionType.Flak, q.ActiveType);
            int reserved = defence.ReservedCount;
            FlakConstructionCost paid = Construction(b).Current.Cost;
            Assert.Greater(paid.concrete, 0);

            // Fill Concrete to capacity: the refund must go ABOVE it (approved exception).
            resources.TryGetCapacity(ResourceType.Concrete, out long cap);
            resources.TryGetBalance(ResourceType.Concrete, out long bal);
            if (cap > bal) Grant(ResourceType.Concrete, cap - bal);
            long concrete = Bal(ResourceType.Concrete), iron = Bal(ResourceType.Iron), gold = Bal(ResourceType.Gold);
            string token = q.ActiveCancelToken;

            ProductionQueueOperation op = ProductionQueueManager.CancelActive(b, token);
            Assert.AreEqual(ProductionQueueResult.Removed, op.result);
            long nextConcrete = Construction(b).Current.Cost.concrete; // the next Flak started at once and paid its own
            Assert.AreEqual(concrete + paid.concrete * 9 / 10 - nextConcrete, Bal(ResourceType.Concrete), "90% (floor) of the Concrete paid, above capacity");
            Assert.Greater(concrete + paid.concrete * 9 / 10, cap, "the refund took Concrete above the storage capacity");
            Assert.AreEqual(iron + paid.iron * 9 / 10 - Construction(b).Current.Cost.iron, Bal(ResourceType.Iron),
                "Iron: 90% back, minus what the next Flak paid when it started");
            Assert.AreEqual(gold, Bal(ResourceType.Gold), "the queue fee (Gold) is not refunded");
            Assert.AreEqual(1, Construction(b).Count, "the next Flak started at once");
            Assert.IsTrue(q.HasActive, "the next Flak is in production");
            Assert.AreEqual(reserved, defence.ReservedCount, "the cancelled position was released: the next Flak reuses it, nothing leaks");

            long after = Bal(ResourceType.Concrete);
            Assert.AreEqual(ProductionQueueResult.QueueChanged, ProductionQueueManager.CancelActive(b, token).result,
                "a repeated request is refused, even though the next Flak reuses the freed position");
            Assert.IsTrue(q.HasActive, "the next Flak was not cancelled");
            Assert.AreEqual(after, Bal(ResourceType.Concrete), "no double refund");
        }

        [Test]
        public void CancelTroop_Refunds90PercentMaterials_Releases100PercentMilitary_FreesCapacity_OtherEntriesUntouched()
        {
            BaseController b = RichBase();
            UnitDefinition bt7 = AssetDatabase.LoadAssetAtPath<UnitDefinition>(Bt7Path);
            foreach (UnitCost c in bt7.costs) Grant(c.resource, c.amount * 3);
            long milBefore = Bal(ResourceType.Military), usedBefore = resources.Ledger.GetUsed(ResourceType.Military);
            ProductionQueueManager.AddTroopOrder(b, def, 1);
            ProductionQueueManager.AddTroopOrder(b, bt7, 2);
            long milPaid = def.costs.Where(c => c.resource == ResourceType.Military).Sum(c => c.amount);
            long bt7Mil = bt7.costs.Where(c => c.resource == ResourceType.Military).Sum(c => c.amount);
            long bt7Iron = bt7.costs.Where(c => c.resource == ResourceType.Iron).Sum(c => c.amount);
            Assert.AreEqual(usedBefore + milPaid, resources.Ledger.GetUsed(ResourceType.Military),
                "Military in use: only the troop in production has paid (the two waiting BT-7s pay when they start)");

            BaseProductionQueue q = Queue(b);
            Assert.AreEqual(ProductionType.Troop, q.ActiveType);
            Assert.AreEqual(1, TroopGroups.ReservedCount);
            long iron = Bal(ResourceType.Iron), mil = Bal(ResourceType.Military);
            ProductionQueueOperation op = ProductionQueueManager.CancelActive(b, q.ActiveCancelToken);
            Assert.AreEqual(ProductionQueueResult.Removed, op.result);
            StringAssert.StartsWith(def.displayName, op.itemLabel);
            Assert.AreEqual(iron + 300000L * 9 / 10 - bt7Iron, Bal(ResourceType.Iron), "90% of the Iron paid back, minus the next BT-7 paying as it started");
            Assert.AreEqual(mil + milPaid - bt7Mil, Bal(ResourceType.Military), "Military is a reservation: released in full (the next BT-7 took its own)");
            Assert.AreEqual(usedBefore + bt7Mil, resources.Ledger.GetUsed(ResourceType.Military),
                "the cancelled troop no longer uses Military; only the started BT-7 does");
            Assert.AreEqual(milBefore, Bal(ResourceType.Military) + resources.Ledger.GetUsed(ResourceType.Military),
                "total Military capacity unchanged by the cancel");
            CollectionAssert.Contains(op.refunded, new KeyValuePair<ResourceType, long>(ResourceType.Military, milPaid));

            // The next entry (a BT-7) started; the other BT-7 is still pending; nothing else changed.
            Assert.AreEqual(ProductionType.Troop, q.ActiveType);
            Assert.AreSame(bt7, TroopQueueAdapter.OrderOf(q.ActiveToken).Definition);
            Assert.AreEqual(1, q.PendingTroops(bt7));
            Assert.AreEqual(1, TroopGroups.ReservedCount, "the cancelled slot was freed and the next troop holds one");
            Assert.AreEqual(1, UnitProductionRules.GetQueue(b).Count);
            Assert.AreEqual(milBefore - bt7Mil, Bal(ResourceType.Military), "the waiting BT-7 has not paid yet");
        }

        [Test]
        public void HalfTime_OneMechanism_FlakOrTroop_HalvesOnce_ChargesOnce_TimerUpdatesAtOnce()
        {
            BaseController b = RichBase();
            ProductionQueueManager.AddTroopOrder(b, def, 1);
            HalfTimeBuildQuote q = HalfTimeBuilds.Evaluate(b);
            Assert.AreEqual(ConstructionItemKind.Troop, q.kind, "the troop in production");
            BaseUnitProduction line = UnitProductionRules.GetQueue(b);
            double before = line.CurrentRemainingSeconds;
            long gold = Bal(ResourceType.Gold);
            Assert.AreEqual(HalfTimeBuildResult.Accelerated, HalfTimeBuilds.TryAccelerate(b));
            Assert.AreEqual(before * 0.5, line.CurrentRemainingSeconds, 1e-6, "halved at once");
            Assert.AreEqual(gold - HalfTimeBuildRules.GoldCost(before), Bal(ResourceType.Gold), "charged once, existing price table");
            Assert.AreEqual(before * 0.5, HalfTimeBuilds.Evaluate(b).remainingSeconds, 1e-6, "the displayed timer reads the new value");

            line.Tick(line.CurrentRemainingSeconds);
            Assert.IsTrue(ProductionQueueManager.AddSingleFlak(b).Succeeded);
            q = HalfTimeBuilds.Evaluate(b);
            Assert.AreEqual(ConstructionItemKind.Flak, q.kind, "the same button serves the Flak in production");
            double flakBefore = Construction(b).CurrentRemainingSeconds;
            gold = Bal(ResourceType.Gold);
            Assert.AreEqual(HalfTimeBuildResult.Accelerated, HalfTimeBuilds.TryAccelerate(b));
            Assert.AreEqual(flakBefore * 0.5, Construction(b).CurrentRemainingSeconds, 1e-6);
            Assert.AreEqual(gold - HalfTimeBuildRules.GoldCost(flakBefore), Bal(ResourceType.Gold));

            // Cancelling the accelerated Flak refunds 90% of its materials but never the Half-Time Gold.
            long goldAfterHalf = Bal(ResourceType.Gold);
            Assert.AreEqual(ProductionQueueResult.Removed, ProductionQueueManager.CancelActive(b, Queue(b).ActiveCancelToken).result);
            Assert.AreEqual(goldAfterHalf, Bal(ResourceType.Gold), "Half-Time Gold is not refunded");
        }

        [Test]
        public void PendingTroops_CancelledFromTheQueue_NothingWasCharged_NothingLost_OwnershipLossToo()
        {
            // 2026-12-12 (no reservation): pending troops never paid, so cancelling them moves no materials at all.
            BaseController b = RichBase();
            ProductionQueueManager.AddTroopOrder(b, def, 1); // in production
            long iron = Bal(ResourceType.Iron);
            ProductionQueueManager.AddTroopOrder(b, def, 3);
            Assert.AreEqual(iron, Bal(ResourceType.Iron), "the three waiting troops paid nothing");
            ProductionQueueOperation op = ProductionQueueManager.CancelQueued(b);
            Assert.AreEqual(ProductionQueueResult.Removed, op.result);
            Assert.AreEqual(iron, Bal(ResourceType.Iron), "pending troops never started: nothing to refund, nothing lost");
            Assert.AreEqual(0, Queue(b).PendingTroops(), "the three waiting troops were removed");
            Assert.IsTrue(Queue(b).HasActive, "the troop in production continues");

            ProductionQueueManager.AddTroopOrder(b, def, 2);
            Assert.AreEqual(iron, Bal(ResourceType.Iron));
            b.SetOwner("ENEMY_1");
            ProductionQueueManager.ClearForOwnershipLoss(b);
            Assert.GreaterOrEqual(Bal(ResourceType.Iron), iron, "ownership loss never costs the pending troops anything");
        }

        [Test]
        public void Usage_MilitaryUsedAndTotal_ProductionDestructionRemoval_AndBuildingGrants()
        {
            BaseController b = RichBase();
            ResourceLedger ledger = resources.Ledger;
            long used0 = ledger.GetUsed(ResourceType.Military);
            long total0 = Bal(ResourceType.Military) + used0;
            ProductionQueueManager.AddTroopOrder(b, def, 2);
            long mp = def.costs.Where(c => c.resource == ResourceType.Military).Sum(c => c.amount);
            Assert.AreEqual(used0 + mp, ledger.GetUsed(ResourceType.Military), "used rises as each troop starts (one in production, one waiting unpaid)");
            Assert.AreEqual(total0, Bal(ResourceType.Military) + ledger.GetUsed(ResourceType.Military), "total unchanged");

            BaseUnitProduction line = UnitProductionRules.GetQueue(b);
            Assert.AreEqual(2, Produce(line), "both deployed (the second waits for the gate)");
            Run(5f);
            GroundUnit[] units = UnitRegistry.All.Where(u => u != null).ToArray();
            Assert.AreEqual(2, units.Length);
            Assert.AreEqual(2, TroopUsage.HeldCount);

            units[0].Health.TakeDamage(1e6f, null); // destroyed
            Assert.AreEqual(used0 + mp, ledger.GetUsed(ResourceType.Military), "a destroyed troop frees its Military");
            units[1].Remove(); // permanently removed
            Assert.AreEqual(used0, ledger.GetUsed(ResourceType.Military), "a removed troop frees its Military");
            Assert.AreEqual(total0, Bal(ResourceType.Military) + ledger.GetUsed(ResourceType.Military));
            Assert.IsFalse(TroopUsage.Release(units[1]), "released exactly once");

            // A building upgrade grant raises the total, not the used amount.
            BuildingStatGrants.Apply(b, BuildingType.MilitaryCentral, 1, 2, resources);
            Assert.AreEqual(total0 + BuildingStatGrants.MilitaryCentralMilitaryPerLevel, Bal(ResourceType.Military) + ledger.GetUsed(ResourceType.Military));
            Assert.AreEqual("12 / 1,500", ResourceHudFormat.UsedOfTotal(12, 1500));
        }

        // ------------------------------------------------------------ final corrections (2026-12-03)

        [Test]
        public void CancelRefundRule_ReservationsReleasedInFull_ConsumablesNinetyPercent()
        {
            foreach (ResourceType r in new[] { ResourceType.Military, ResourceType.Economy })
                Assert.AreEqual(12L, ProductionQueueManager.CancelRefund(r, 12), r + ": capacity reservation, 100%");
            foreach (ResourceType r in new[] { ResourceType.Concrete, ResourceType.Iron, ResourceType.Aluminium, ResourceType.Fuel })
            {
                Assert.AreEqual(270_000L, ProductionQueueManager.CancelRefund(r, 300_000), r + ": consumable, 90%");
                Assert.AreEqual(17L, ProductionQueueManager.CancelRefund(r, 19), r + ": floor");
            }

            Assert.AreEqual(0L, ProductionQueueManager.CancelRefund(ResourceType.Military, 0));
            Assert.AreEqual(0L, ProductionQueueManager.CancelRefund(ResourceType.Iron, -5));
            StringAssert.Contains("12 Military", BaseMenuCancelPrompt.Describe(ProductionType.Troop, "Panzerkampfwagen 35(t) #1",
                new List<KeyValuePair<ResourceType, long>> { new KeyValuePair<ResourceType, long>(ResourceType.Iron, 300_000), new KeyValuePair<ResourceType, long>(ResourceType.Military, 12) }),
                "the prompt shows the full Military release");
        }

        [Test]
        public void CancelActiveTroop_MaterialsNinetyPercent_MilitaryFullyReleased_TotalCapacityUnchanged_RepeatedCancelsNeverShrinkIt()
        {
            BaseController b = RichBase();
            ResourceLedger ledger = resources.Ledger;
            long total0 = Bal(ResourceType.Military) + ledger.GetUsed(ResourceType.Military);
            long econ0 = Bal(ResourceType.Economy) + ledger.GetUsed(ResourceType.Economy);
            var paid = def.costs.Where(c => c.amount > 0).ToDictionary(c => c.resource, c => (long)c.amount);
            for (int round = 0; round < 5; round++)
            {
                ProductionQueueManager.AddTroopOrder(b, def, 1);
                BaseProductionQueue q = Queue(b);
                Assert.AreEqual(ProductionType.Troop, q.ActiveType);
                var before = paid.Keys.ToDictionary(r => r, Bal);
                ProductionQueueOperation op = ProductionQueueManager.CancelActive(b, q.ActiveCancelToken);
                Assert.AreEqual(ProductionQueueResult.Removed, op.result);
                foreach (KeyValuePair<ResourceType, long> p in paid)
                {
                    long expected = ResourceLedger.TracksUsage(p.Key) ? p.Value : p.Value * 9 / 10;
                    Assert.AreEqual(before[p.Key] + expected, Bal(p.Key), $"round {round}: {p.Key}");
                }

                Assert.AreEqual(total0, Bal(ResourceType.Military) + ledger.GetUsed(ResourceType.Military), $"round {round}: total Military unchanged");
                Assert.AreEqual(0, ledger.GetUsed(ResourceType.Military), "nothing left reserved");
                Assert.AreEqual(econ0, Bal(ResourceType.Economy) + ledger.GetUsed(ResourceType.Economy), "total Economy unchanged");
                Assert.AreEqual(0, TroopGroups.ReservedCount, "group capacity slot freed");
            }

            // Waiting items paid nothing (2026-12-12, no reservation): cancelling them leaves every balance as it was.
            ProductionQueueManager.AddTroopOrder(b, def, 1); // starts
            ProductionQueueManager.AddTroopOrder(b, def, 1); // waits
            long iron = Bal(ResourceType.Iron), fuel = Bal(ResourceType.Fuel), mil = Bal(ResourceType.Military);
            ProductionQueueOperation pending = ProductionQueueManager.CancelQueued(b);
            Assert.IsTrue(pending.Succeeded, pending.result.ToString());
            Assert.AreEqual(iron, Bal(ResourceType.Iron), "waiting: no Iron was paid, none moves");
            Assert.AreEqual(fuel, Bal(ResourceType.Fuel), "waiting: no Fuel was paid, none moves");
            Assert.AreEqual(mil, Bal(ResourceType.Military), "waiting: no Military was reserved, none moves");
        }

        [Test]
        public void LeftoverTime_CarriesAcrossCategories_FlakToTroop_TroopToFlak_ExactlyOnce()
        {
            BaseController b = RichBase();
            Assert.IsTrue(ProductionQueueManager.AddSingleFlak(b).Succeeded);
            Assert.AreEqual(ProductionQueueResult.Accepted, ProductionQueueManager.AddTroopOrder(b, def, 1).result);
            Assert.IsTrue(ProductionQueueManager.AddSingleFlak(b).Succeeded);
            BaseProductionQueue q = Queue(b);
            BaseFlakConstruction flaks = Construction(b);

            // Flak -> troop: the Flak finishes 9 s before the end of the tick; the troop starts with those 9 s elapsed.
            Assert.AreEqual(1, flaks.Tick(flaks.Current.RemainingSeconds + 9.0));
            Assert.AreEqual(ProductionType.Troop, q.ActiveType);
            BaseUnitProduction line = UnitProductionRules.GetQueue(b);
            Assert.AreEqual(9.0, line.Current.ElapsedSeconds, 1e-6, "Flak -> troop leftover carried");

            // Troop -> Flak: the troop finishes 6 s early; the next Flak starts with 6 s elapsed.
            Assert.AreEqual(1, line.Tick(line.CurrentRemainingSeconds + 6.0));
            Assert.AreEqual(ProductionType.Flak, q.ActiveType);
            Assert.AreEqual(6.0, flaks.Current.ElapsedSeconds, 1e-6, "troop -> Flak leftover carried");

            // Nothing next: the leftover goes nowhere and nothing breaks.
            Assert.AreEqual(1, flaks.Tick(flaks.Current.RemainingSeconds + 3.0));
            Assert.IsFalse(q.HasActive);
        }

        [Test]
        public void LeftoverTime_OneLongTick_ChainsThroughFlakTroopFlak_TotalTimeConserved()
        {
            BaseController b = RichBase();
            Assert.IsTrue(ProductionQueueManager.AddSingleFlak(b).Succeeded);
            Assert.AreEqual(ProductionQueueResult.Accepted, ProductionQueueManager.AddTroopOrder(b, def, 1).result);
            Assert.IsTrue(ProductionQueueManager.AddSingleFlak(b).Succeeded);
            BaseFlakConstruction flaks = Construction(b);
            double flak1 = flaks.Current.RemainingSeconds;
            double troop = def.productionSeconds;
            Assert.Greater(troop, 0.0);

            // One tick long enough for Flak 1 and the troop, plus 4 s into Flak 2: every second is used exactly once.
            flaks.Tick(flak1 + troop + 4.0);
            Assert.AreEqual(ProductionType.Flak, Queue(b).ActiveType, "Flak 1 and the troop both finished in one tick");
            Assert.AreEqual(4.0, flaks.Current.ElapsedSeconds, 1e-6, "Flak 2 got exactly the remaining 4 s");
            Assert.AreEqual(0, UnitProductionRules.GetQueue(b).Count);
        }
    }
}
