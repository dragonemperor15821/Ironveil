using System.Linq;
using Ironveil.Economy;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.UI;

namespace Ironveil.Units.Tests
{
    /// <summary>
    /// 2026-12-12 correction pass (production queue, resources, HUD): the Gold queue fee (1 per 10, rounded up), the one
    /// 300 limit for slider / price / backend, NO resource reservation (materials are paid as each unit starts, the
    /// queue pauses while they are short and resumes by itself), cancellation of one item's waiting units while other
    /// items are queued, the HUD following every per-unit charge, and Immediate Resources' real balances.
    /// </summary>
    public class QueueCorrectionPassTests : UnitTestFixture
    {
        private static BaseProductionQueue Q(BaseController b) => ProductionQueueManager.GetQueue(b);

        private UnitDefinition Troop(string name, long iron, float seconds = 10f)
        {
            UnitDefinition d = TestTroop(name, iron, seconds);
            AllowAtTank(d);
            return d;
        }

        private void DrainIron()
        {
            long iron = Bal(ResourceType.Iron);
            if (iron > 0) Assert.IsTrue(resources.TrySpend(ResourceType.Iron, iron));
        }

        // ------------------------------------------------------------------ 1. price and capacity

        [TestCase(1, 1)]
        [TestCase(10, 1)]
        [TestCase(11, 2)]
        [TestCase(20, 2)]
        [TestCase(45, 5)]
        [TestCase(100, 10)]
        [TestCase(200, 20)]
        [TestCase(300, 30)]
        public void QueueFee_OneGoldPerTen_RoundedUp(int quantity, long gold)
        {
            Assert.AreEqual(gold, ProductionQueueRules.QueueFee(quantity));
        }

        [Test]
        public void FortyFiveTroops_CostFiveGold_AndNoMaterialsAtAll()
        {
            BaseController b = NewBase("Tank");
            UnitDefinition t = Troop("Fee Troop", 650_000);
            Grant(ResourceType.Gold, 100);
            ProductionQueueManager.Pause(b); // nothing starts: shows what the add itself charges
            long gold = Bal(ResourceType.Gold), iron = Bal(ResourceType.Iron);
            ProductionQueueOperation op = ProductionQueueManager.QueueItem(b, t, 45, resources, ProductionQueueManager.UsedUnits(b));
            Assert.AreEqual(ProductionQueueResult.Accepted, op.result, op.troopStatus.ToString());
            Assert.AreEqual(gold - 5, Bal(ResourceType.Gold), "45 units: 5 Gold, not 45");
            Assert.AreEqual(iron, Bal(ResourceType.Iron), "no reservation: no material moves when the order is added");
            Assert.AreEqual(45, ProductionQueueManager.PendingOf(b, t));
        }

        [Test]
        public void ExactlyThreeHundred_Accepted_ThreeHundredAndOne_Refused_SameLimitEverywhere()
        {
            BaseController b = NewBase("Tank");
            UnitDefinition t = Troop("Cap Troop", 1);
            Grant(ResourceType.Gold, 100);
            ProductionQueueManager.Pause(b);
            Assert.AreEqual(300, ProductionQueueRules.MaxUnits);
            Assert.AreEqual(ProductionQueueResult.QueueLimitReached, ProductionQueueManager.QueueItem(b, t, 301, resources, 0).result, "301 in one order");
            long gold = Bal(ResourceType.Gold);
            Assert.AreEqual(ProductionQueueResult.Accepted, ProductionQueueManager.QueueItem(b, t, 300, resources, 0).result);
            Assert.AreEqual(gold - 30, Bal(ResourceType.Gold), "300 units: 30 Gold");
            Assert.AreEqual(300, ProductionQueueManager.UsedUnits(b));
            Assert.AreEqual(ProductionQueueResult.QueueLimitReached, ProductionQueueManager.QueueItem(b, t, 1, resources, 300).result, "item 301");
            Assert.AreEqual(ProductionQueueResult.QueueLimitReached, ProductionQueueManager.QueueItem(b, null, 1, resources, 300).result, "a Flak as item 301");
            Assert.AreEqual(gold - 30, Bal(ResourceType.Gold), "refusals charge nothing");
        }

        // ------------------------------------------------------------------ 1. no reservation, pause, auto-resume

        [Test]
        public void ShortOfMaterials_Accepted_Paused_KeptInOrder_ResumesWhenThereAndPaysPerUnit()
        {
            BaseController b = NewBase("Tank");
            UnitDefinition t = Troop("Short Troop", 1_000);
            Grant(ResourceType.Gold, 10);
            DrainIron();
            ProductionQueueOperation op = ProductionQueueManager.QueueItem(b, t, 3, resources, 0);
            Assert.AreEqual(ProductionQueueResult.Accepted, op.result, "accepted without the resources: " + op.troopStatus);
            ProductionQueueManager.Process(b);
            Assert.AreEqual(ProductionQueueState.AutomaticallyPaused, Q(b).State);
            Assert.AreEqual(ProductionPauseReason.InsufficientResources, Q(b).PauseReason);
            Assert.AreEqual(3, ProductionQueueManager.PendingOf(b, t), "nothing removed or skipped while paused");
            Assert.IsFalse(ProductionQueueManager.IsActiveItem(b, t));

            // Enough for ONE: it starts and pays; the other two wait, paused again.
            Grant(ResourceType.Iron, 1_000);
            ProductionQueueManager.Process(b);
            Assert.IsTrue(ProductionQueueManager.IsActiveItem(b, t), "resumed by itself");
            Assert.AreEqual(0, Bal(ResourceType.Iron), "the unit paid its 1,000 Iron when it started");
            Assert.AreEqual(2, ProductionQueueManager.PendingOf(b, t));

            BaseUnitProduction line = UnitProductionRules.GetQueue(b);
            line.Tick(line.CurrentRemainingSeconds);
            ProductionQueueManager.Process(b);
            Assert.IsFalse(ProductionQueueManager.IsActiveItem(b, t), "the next one waits for its Iron");
            Assert.AreEqual(ProductionPauseReason.InsufficientResources, Q(b).PauseReason);
            Assert.AreEqual(2, ProductionQueueManager.PendingOf(b, t));

            Grant(ResourceType.Iron, 2_000);
            ProductionQueueManager.Process(b);
            Assert.IsTrue(ProductionQueueManager.IsActiveItem(b, t));
            Assert.AreEqual(1_000, Bal(ResourceType.Iron), "one unit at a time: only the starting unit pays");
            Assert.AreEqual(1, ProductionQueueManager.PendingOf(b, t));
        }

        // ------------------------------------------------------------------ 2. cancellation after switching items

        [Test]
        public void CancelWaitingOfOneItem_AfterOtherItemsWereQueued_OnlyThatItem_FeeShareRefunded()
        {
            BaseController b = NewBase("Tank");
            UnitDefinition a = TestTroop("Troop A", 1, 10f), c = TestTroop("Troop C", 1, 10f);
            AllowAtTank(a, c);
            // No extra Gold grant: the starting balance is at the 10,000 storage cap, so the fees paid below leave room for
            // the refund (a refund beyond the cap is not credited - existing storage rule).
            ProductionQueueManager.Pause(b);
            Assert.IsTrue(ProductionQueueManager.QueueItem(b, a, 20, resources, -1).Succeeded);
            Assert.IsTrue(ProductionQueueManager.QueueItem(b, null, 10, resources, -1).Succeeded, "then a Flak order");
            Assert.IsTrue(ProductionQueueManager.QueueItem(b, c, 5, resources, -1).Succeeded, "then another troop");
            Assert.IsTrue(ProductionQueueManager.HasProductionOf(b, a), "A is still reachable after switching to other items");

            long gold = Bal(ResourceType.Gold);
            ProductionQueueOperation op = ProductionQueueManager.CancelPendingOf(b, a, resources);
            Assert.IsTrue(op.Succeeded, op.result.ToString());
            resources.TryGetCapacity(ResourceType.Gold, out long goldCap);
            Assert.AreEqual(2, op.refundOwed, "20 waiting units: their 2 Gold queue fee is owed back");
            Assert.AreEqual(gold + 2, Bal(ResourceType.Gold), $"credited to the ledger (owed {op.refundOwed}, credited {op.refundCredited}, Gold {gold}/{goldCap})");
            Assert.AreEqual(0, ProductionQueueManager.PendingOf(b, a));
            Assert.AreEqual(10, ProductionQueueManager.PendingOf(b, null), "the Flak order is untouched");
            Assert.AreEqual(5, ProductionQueueManager.PendingOf(b, c), "the other troop is untouched");
            Assert.AreEqual(15, ProductionQueueManager.UsedUnits(b));
        }

        // ------------------------------------------------------------------ 3B. HUD follows every per-unit charge

        [Test]
        public void Hud_IronFallsAsEachUnitStarts_FromTheOneLedger()
        {
            BaseController b = NewBase("Tank");
            UnitDefinition t = Troop("Hud Troop", 10_000, 5f);
            Grant(ResourceType.Gold, 10);
            ResourceHud hud = ResourceHud.GetOrCreate();
            created.Add(hud.gameObject);
            hud.ViewportOverride = new Vector2(1920, 1080);
            hud.DpiOverride = 96f;
            try
            {
                Assert.IsTrue(hud.Bind(resources));
                hud.UpdateLayout(true);
                Text IronText() => hud.Items[(int)ResourceType.Iron].Value;
                long iron0 = Bal(ResourceType.Iron);
                Assert.AreEqual(ResourceHudFormat.Amount(iron0), IronText().text);

                Assert.IsTrue(ProductionQueueManager.QueueItem(b, t, 3, resources, 0).Succeeded);
                Assert.AreEqual(ResourceHudFormat.Amount(iron0 - 10_000), IronText().text, "unit 1 starts at once: the HUD shows its charge immediately");
                BaseUnitProduction line = UnitProductionRules.GetQueue(b);
                for (int k = 2; k <= 3; k++)
                {
                    line.Tick(line.CurrentRemainingSeconds);
                    ProductionQueueManager.Process(b);
                    for (int i = 0; i < 40 && ProductionQueueManager.PendingOf(b, t) > 3 - k; i++) { Run(1f); line.Tick(0.0); ProductionQueueManager.Process(b); }
                    Assert.AreEqual(3 - k, ProductionQueueManager.PendingOf(b, t), $"unit {k} started (left the waiting list)");
                    Assert.IsTrue(ProductionQueueManager.IsActiveItem(b, t), $"unit {k} in production");
                    Assert.AreEqual(iron0 - k * 10_000L, Bal(ResourceType.Iron));
                    Assert.AreEqual(ResourceHudFormat.Amount(iron0 - k * 10_000L), IronText().text, $"unit {k}: HUD = ledger balance, no visual-only value");
                }
            }
            finally
            {
                hud.Unbind();
            }
        }

        // ------------------------------------------------------------------ 3A. Immediate Resources: real balances

        [Test]
        public void ImmediateResources_AddsFortyMillionIron_ToTheRealBalance_AndTheHud()
        {
            BaseController b = NewBase("Tank");
            Grant(ResourceType.Gold, ImmediateResourcesRules.GoldPrice);
            ResourceHud hud = ResourceHud.GetOrCreate();
            created.Add(hud.gameObject);
            hud.ViewportOverride = new Vector2(1920, 1080);
            hud.DpiOverride = 96f;
            try
            {
                Assert.IsTrue(hud.Bind(resources));
                hud.UpdateLayout(true);
                long iron0 = Bal(ResourceType.Iron);
                Assert.IsTrue(resources.TryGetCapacity(ResourceType.Iron, out long cap0));
                Assert.AreEqual(ImmediateResourcesResult.Purchased, ImmediateResources.TryPurchase(b, resources));
                Assert.AreEqual(iron0 + 40_000_000L, Bal(ResourceType.Iron), "the whole 40M is added to the one ledger balance, above capacity");
                Assert.IsTrue(resources.TryGetCapacity(ResourceType.Iron, out long cap1));
                Assert.AreEqual(cap0, cap1, "storage capacity itself unchanged (the grant is above capacity)");
                Assert.AreEqual(ResourceHudFormat.Amount(iron0 + 40_000_000L), hud.Items[(int)ResourceType.Iron].Value.text, "HUD shows it at once");
            }
            finally
            {
                hud.Unbind();
            }
        }
    }
}
