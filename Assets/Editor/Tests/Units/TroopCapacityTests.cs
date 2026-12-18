using System.Collections.Generic;
using System.Linq;
using Ironveil.Economy;
using NUnit.Framework;
using UnityEngine;

namespace Ironveil.Units.Tests
{
    /// <summary>
    /// Troop production vs group capacity: capacity = Group Limit x troops per group; orders enter production only with
    /// a free capacity slot; a full army pauses the (unlimited, FIFO) queue without cancelling or re-charging anything,
    /// and production resumes by itself when a troop is destroyed. Groups fill to 5 and never exceed the Group Limit.
    /// </summary>
    public class TroopCapacityTests : UnitTestFixture
    {
        private static void AssertGroupsConsistent(string what)
        {
            int per = TroopGroups.TroopsPerGroup;
            var seen = new HashSet<GroundUnit>();
            foreach (TroopGroups.Group g in TroopGroups.Groups)
            {
                Assert.LessOrEqual(g.Count, per, $"{what}: group {g.Number} over capacity");
                Assert.Greater(g.Count, 0, $"{what}: empty group {g.Number} kept");
                foreach (GroundUnit u in g.Members)
                {
                    Assert.IsTrue(seen.Add(u), $"{what}: {u.name} in two groups");
                    Assert.AreSame(g, TroopGroups.GroupOf(u), what);
                }
            }

            Assert.AreEqual(TroopGroups.TroopCount, seen.Count, $"{what}: every troop in exactly one group");
            Assert.AreEqual(TroopGroups.Groups.Select(g => g.Number).Distinct().Count(), TroopGroups.Groups.Count, $"{what}: group numbers unique");
            if (TroopGroups.GroupLimit.HasValue) Assert.LessOrEqual(TroopGroups.Groups.Count, TroopGroups.GroupLimit.Value, $"{what}: never more groups than the limit");
        }

        // ------------------------------------------------------------ capacity

        [Test]
        public void Capacity_IsGroupLimitTimesTroopsPerGroup_AndUsesTheApprovedGroupLimit()
        {
            Assert.AreEqual(5, TroopGroups.TroopsPerGroup, "UnitGroupSettings: 5 troops per group");
            TroopGroups.GroupLimitOverride = 10;
            Assert.AreEqual(50, TroopGroups.Capacity, "10 groups x 5");
            TroopGroups.GroupLimitOverride = PlayerLimitRules.HomeBaseGroupLimit;
            Assert.AreEqual(45, TroopGroups.Capacity, "approved Home Base Group Limit 9 x 5");

            TroopGroups.GroupLimitOverride = null;
            Assert.AreEqual(PlayerLimits.Current.EffectiveGroupLimit, TroopGroups.GroupLimit, "reads the existing Group Limit (PlayerLimits)");
            Assert.IsNull(TroopGroups.GroupLimit, "no Home Base in this edit-mode scene");
            Assert.AreEqual(0, TroopGroups.Capacity, "no defined Group Limit: no capacity");
        }

        [Test]
        public void FourTroops_Exactly46MoreEnterProduction_ThenPause_DestroyOneResumes_BatchOf300Intact()
        {
            TroopGroups.GroupLimitOverride = 10; // the user's example: 10 groups x 5 = 50
            GrantTanks(304);
            BaseController b = NewBase("Tank");
            Queue(b, def, 4);
            BaseUnitProduction line = UnitProductionRules.GetQueue(b);
            Assert.AreEqual(4, Produce(line));
            Assert.AreEqual(4, TroopGroups.TroopCount);

            long iron = Bal(ResourceType.Iron), al = Bal(ResourceType.Aluminium), mp = Bal(ResourceType.Military), fuel = Bal(ResourceType.Fuel);
            Queue(b, def, 300);
            Assert.AreEqual(iron - 300000L * 300, Bal(ResourceType.Iron), "the batch of 300 is charged once, when queued");
            iron = Bal(ResourceType.Iron);

            Assert.AreEqual(46, Produce(line), "exactly 46 additional troops enter production");
            Assert.AreEqual(50, TroopGroups.TroopCount);
            Assert.AreEqual(0, TroopGroups.Available);
            Assert.AreEqual(BaseUnitProduction.ProductionState.WaitingForCapacity, line.State, "paused");
            Assert.AreEqual(254, line.Count, "the 47th and every later order stay queued");
            Assert.AreEqual(254, line.GetBatch(0).count);
            Assert.AreEqual(1, line.BatchCount);
            BaseUnitProduction.Order head = line.Current;
            Assert.IsFalse(head.CapacityReserved);
            Assert.AreEqual(0.0, head.ElapsedSeconds, "the next troop has not entered production");
            Assert.AreEqual(0, line.Tick(10000.0), "waits however long");
            Assert.AreEqual(0.0, head.ElapsedSeconds);
            Assert.AreEqual(10, TroopGroups.Groups.Count);
            Assert.IsTrue(TroopGroups.Groups.All(g => g.Count == 5));
            AssertGroupsConsistent("full");
            Assert.AreEqual(iron, Bal(ResourceType.Iron), "pausing charges nothing");
            Assert.AreEqual(al - 15000L * 300, Bal(ResourceType.Aluminium));
            Assert.AreEqual(mp - 12L * 300, Bal(ResourceType.Military));
            Assert.AreEqual(fuel - 20L * 300, Bal(ResourceType.Fuel));

            // Moving away from the base frees nothing.
            Run(30f);
            GroundUnit mover = UnitRegistry.All.First(u => u.IsSelectable);
            Assert.IsTrue(mover.CommandMove(mover.transform.position + mover.transform.right * 30f));
            Assert.AreEqual(0, line.Tick(100.0));
            Assert.AreEqual(50, TroopGroups.TroopCount, "a troop leaving its base keeps its capacity slot");

            // Destroying one troop releases one slot; production resumes on its own.
            GroundUnit victim = UnitRegistry.All.First(u => u != mover);
            TroopGroups.Group victimGroup = TroopGroups.GroupOf(victim);
            victim.Health.TakeDamage(10000f, null);
            Assert.AreEqual(49, TroopGroups.TroopCount);
            Assert.AreEqual(4, victimGroup.Count, "removed from its group");
            Assert.AreEqual(1, Produce(line), "exactly one more troop");
            Assert.AreEqual(50, TroopGroups.TroopCount);
            Assert.AreEqual(5, victimGroup.Count, "the new troop fills the freed place");
            Assert.AreEqual(10, TroopGroups.Groups.Count, "no 11th group");
            Assert.AreEqual(253, line.Count);
            CollectionAssert.AreEqual(Enumerable.Range(52, 253).ToArray(), line.Queue.Select(o => o.Number).ToArray(), "FIFO order intact");
            Assert.AreEqual(iron, Bal(ResourceType.Iron), "resuming charges nothing");
            AssertGroupsConsistent("after resume");
        }

        [Test]
        public void MixedTroopTypes_ShareGroups_SeveralDistantBases_ShareOneGroupLimit()
        {
            UnitDefinition a = TestTroop("Test Troop A", 10, 5f);
            UnitDefinition c = TestTroop("Test Troop B", 10, 8f);
            AllowAtTank(a, c);
            TroopGroups.GroupLimitOverride = 1; // 5 troops
            BaseController b1 = NewBase("Tank"), b2 = NewBase("Tank");
            foreach (UnitDefinition d in new[] { a, c, a, c }) Queue(b1, d, 1);
            foreach (UnitDefinition d in new[] { c, a, c, a }) Queue(b2, d, 1);
            BaseUnitProduction l1 = UnitProductionRules.GetQueue(b1), l2 = UnitProductionRules.GetQueue(b2);

            // The bases are 300 apart: a troop never joins a group at the other base (assembly radius, 2026-12-18).
            Assert.AreEqual(4, Produce(l1, l2), "the one allowed group belongs to the first base");
            Assert.AreEqual(0, l1.Count);
            Assert.AreEqual(4, l2.Count, "the second base would need a second group");
            Assert.AreEqual(BaseUnitProduction.ProductionState.WaitingForCapacity, l2.State);
            Assert.AreEqual(1, TroopGroups.Groups.Count);
            Assert.IsTrue(UnitRegistry.All.Any(u => u.Definition == a) && UnitRegistry.All.Any(u => u.Definition == c), "both types in one group");
            AssertGroupsConsistent("mixed");

            TroopGroups.GroupLimitOverride = 2;
            Assert.AreEqual(4, Produce(l1, l2), "a second group is allowed: the second base fills its own");
            CollectionAssert.AreEqual(new[] { 4, 4 }, TroopGroups.Groups.Select(g => g.Count).ToArray());
            Assert.IsTrue(TroopGroups.Groups.All(g => g.Members.Select(m => m.HomeBase).Distinct().Count() == 1), "one base per group");
            AssertGroupsConsistent("two bases");
        }

        [Test]
        public void Groups_FillInOrder_ReuseFreedPlaces_NeverExceedTheLimit()
        {
            TroopGroups.GroupLimitOverride = 3;
            var units = new List<GroundUnit>();
            for (int i = 0; i < 12; i++)
            {
                GroundUnit u = Object.Instantiate(def.prefab, new Vector3(i * 2f, 0f, 0f), Quaternion.identity).GetComponent<GroundUnit>();
                created.Add(u.gameObject);
                u.Initialize(def, BaseController.PlayerOwnerId);
                object token = new object();
                Assert.IsTrue(TroopGroups.TryReserve(token));
                TroopGroups.Admit(u, token);
                units.Add(u);
            }

            CollectionAssert.AreEqual(new[] { 5, 5, 2 }, TroopGroups.Groups.Select(g => g.Count).ToArray(), "each group filled to 5 before the next");
            Assert.AreEqual(0, TroopGroups.ReservedCount);
            units[1].Remove();
            CollectionAssert.AreEqual(new[] { 4, 5, 2 }, TroopGroups.Groups.Select(g => g.Count).ToArray());

            var tokens = Enumerable.Range(0, 4).Select(_ => new object()).ToList();
            Assert.IsTrue(tokens.All(TroopGroups.TryReserve), "11 troops + 4 reservations = 15");
            Assert.IsFalse(TroopGroups.TryReserve(new object()), "the 16th does not fit 3 x 5");
            GroundUnit extra = Object.Instantiate(def.prefab).GetComponent<GroundUnit>();
            created.Add(extra.gameObject);
            extra.Initialize(def, BaseController.PlayerOwnerId);
            Assert.AreEqual(1, TroopGroups.Admit(extra, tokens[0]).Number, "fills the freed place in group 1, no new group");
            foreach (object t in tokens.Skip(1)) TroopGroups.ReleaseReservation(t);
            AssertGroupsConsistent("refill");

            // Group Limit lowered below the groups in use: no new group is ever created, existing groups keep their troops.
            TroopGroups.GroupLimitOverride = 2;
            Assert.AreEqual(10, TroopGroups.Capacity);
            Assert.IsFalse(TroopGroups.TryReserve(new object()), "12 troops already exceed 2 x 5");
            Assert.AreEqual(3, TroopGroups.Groups.Count, "troops are never removed by a lower limit");
            Assert.IsTrue(units.Take(1).All(u => TroopGroups.IsMember(u)));
            Assert.IsTrue(units[0].IsSelectable, "group membership does not affect individual selection");
        }

        [Test]
        public void CancelAndOwnershipLoss_RefundExactly_AndReleaseCapacity()
        {
            TroopGroups.GroupLimitOverride = 1;
            BaseController b = NewBase("Tank");
            long iron = Bal(ResourceType.Iron), al = Bal(ResourceType.Aluminium);
            Queue(b, def, 3);
            BaseUnitProduction line = UnitProductionRules.GetQueue(b);
            line.Tick(1.0);
            Assert.IsTrue(line.Current.CapacityReserved);
            Assert.AreEqual(1, TroopGroups.Occupied, "the order in production holds one slot; waiting orders hold none");
            Assert.AreEqual(3, line.CancelAll());
            Assert.AreEqual(0, TroopGroups.Occupied, "cancelling releases the slot");
            Assert.AreEqual(iron, Bal(ResourceType.Iron), "full refund");
            Assert.AreEqual(al, Bal(ResourceType.Aluminium));

            Queue(b, def, 2);
            line.Tick(1.0);
            Assert.AreEqual(1, TroopGroups.Occupied);
            b.SetOwner("ENEMY_1");
            Assert.AreEqual(0, line.Count);
            Assert.AreEqual(0, TroopGroups.Occupied, "losing the base releases the slot");
            Assert.AreEqual(iron, Bal(ResourceType.Iron));
        }

        [Test]
        public void NoGroupLimit_OrdersAreQueuedButNothingEntersProduction()
        {
            TroopGroups.GroupLimitOverride = null; // edit-mode scene without a Home Base: Group Limit undefined
            BaseController b = NewBase("Tank");
            long iron = Bal(ResourceType.Iron);
            Assert.AreEqual(UnitProductionResult.Started, UnitProductionRules.TryStartOnLine(b, def), "the queue still accepts orders");
            Assert.AreEqual(iron - 300000, Bal(ResourceType.Iron));
            BaseUnitProduction line = UnitProductionRules.GetQueue(b);
            Assert.AreEqual(0, line.Tick(1000.0));
            Assert.AreEqual(BaseUnitProduction.ProductionState.WaitingForCapacity, line.State);
            Assert.AreEqual(0.0, line.Current.ElapsedSeconds);
            Assert.AreEqual(0, UnitRegistry.Count);

            UnitProductionQuote q = UnitProductionRules.Evaluate(b, def);
            Assert.AreEqual("No Group Limit on this map", BaseMenuUnitProductionOption.CapacityText(q));
            StringAssert.StartsWith("Paused: no Group Limit", BaseMenuUnitProductionOption.ProductionStateText(q));
            Assert.AreEqual("PAUSED", BaseMenuUnitProductionOption.ProgressLabel(55, 0, line.State));

            TroopGroups.GroupLimitOverride = 9;
            q = UnitProductionRules.Evaluate(b, def);
            Assert.AreEqual("0 / 45 troops (9 groups × 5)", BaseMenuUnitProductionOption.CapacityText(q));
            Assert.AreEqual(1, Produce(line), "resumes as soon as a Group Limit exists");
        }
    }
}
