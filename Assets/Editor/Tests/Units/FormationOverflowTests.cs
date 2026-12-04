using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace Ironveil.Units.Tests
{
    /// <summary>
    /// Dynamic deployment overflow (BaseFormation): the original 98 slots are preserved; rings grow outward without a
    /// slot limit; every slot is validated once and reserved for one unit; routes use the lane and the corridors between
    /// rows; no fallback spawning (a finished unit stays pending); freed slots are reused. 300 and 1,000 queued tanks.
    /// </summary>
    public class FormationOverflowTests : UnitTestFixture
    {
        private static Vector2 Local(BaseFormation f, Vector3 p)
        {
            Vector3 d = p - f.Route.exit;
            return new Vector2(Vector3.Dot(d, f.Route.right), Vector3.Dot(d, f.Route.forward));
        }

        private static void AssertSlotGeometry(BaseFormation f, BaseFormation.Slot sl, string what)
        {
            Vector2 l = Local(f, sl.position);
            Assert.Greater(l.y, 0f, $"{what}: in front of the entrance");
            Assert.GreaterOrEqual(Mathf.Abs(l.x) - f.Spacing.vehicleHalfWidth, f.Spacing.laneHalfWidth - 1e-3f, $"{what}: the central lane stays clear");
        }

        // ------------------------------------------------------------ preservation

        [Test]
        public void OriginalSlots_KeepTheirPositionsAndOrder()
        {
            BaseController b = NewBase("Tank");
            BaseFormation f = BaseFormation.For(b, true);
            Assert.IsTrue(f.TryReserve(def, new List<Vector3>(), out _));
            var original = new List<Vector3>();
            UnitDeployment.BuildCandidates(f.Route, UnitDeploymentSettings.Current, original);
            Assert.AreEqual(98, original.Count, "the original formation (3x3x2 primary + overflow to 7x7x2)");
            Assert.AreEqual(98, f.OriginalSlotCount);
            for (int i = 0; i < original.Count; i++)
            {
                Vector3 a = original[i], s = f.GetSlot(i).position;
                Assert.AreEqual(a.x, s.x, 1e-4f, $"slot {i} x");
                Assert.AreEqual(a.z, s.z, 1e-4f, $"slot {i} z");
            }

            UnitDeploymentSettings set = UnitDeploymentSettings.Current;
            Assert.AreEqual(set.columnSpacing, f.Spacing.columnPitch, 1e-6f, "vehicle-derived spacing does not exceed the configured spacing");
            Assert.AreEqual(set.rowSpacing, f.Spacing.rowPitch, 1e-6f);
            Assert.AreEqual(set.laneHalfWidth, f.Spacing.laneHalfWidth, 1e-6f);
            Assert.AreEqual(0.1508f, f.Spacing.vehicleHalfWidth, 1e-3f, "measured from the tank's collider");
            Assert.GreaterOrEqual(f.Spacing.rowPitch, 2f * f.Spacing.vehicleHalfLength + 2f * f.Spacing.vehicleHalfWidth, "a corridor fits between rows");
        }

        // ------------------------------------------------------------ allocation

        [Test]
        public void ThousandReservations_GrowOutward_UniqueNonOverlapping_ValidatedOnce_Fast()
        {
            BaseController b = NewBase("Tank", 30f);
            BaseFormation f = BaseFormation.For(b, true);
            var path = new List<Vector3>();
            var indices = new List<int>();
            var points = new List<Vector3>();
            var watch = Stopwatch.StartNew();
            for (int n = 0; n < 1000; n++)
            {
                Assert.IsTrue(f.TryReserve(def, path, out int i), $"reservation {n + 1}: the formation keeps growing");
                indices.Add(i);
                points.Add(f.GetSlot(i).position);
                Assert.AreEqual(3, path.Count);
                Vector2 lane = Local(f, path[0]), corridor = Local(f, path[1]), slot = Local(f, path[2]);
                Assert.AreEqual(0f, lane.x, 1e-3f, "first along the central lane");
                Assert.AreEqual(lane.y, corridor.y, 1e-3f, "then sideways along a corridor");
                Assert.AreEqual(corridor.x, slot.x, 1e-3f, "then straight into the slot");
                Assert.AreEqual(f.Spacing.rowPitch * 0.5f, Mathf.Abs(slot.y - corridor.y), 1e-3f, "the corridor runs between two rows");
            }

            long ms = watch.ElapsedMilliseconds;
            Debug.Log($"[FormationOverflowTests] 1,000 reservations in {ms} ms: {f.SlotCount} slots generated in {f.RingCount} rings, {f.ValidationCount} validations");
            Assert.AreEqual(1000, indices.Distinct().Count(), "no slot claimed twice");
            Assert.AreEqual(1000, f.ReservedCount);
            Assert.Greater(indices.Max(), 98, "beyond the original formation");
            CollectionAssert.IsSubsetOf(Enumerable.Range(0, 98).ToArray(), indices, "the original slots are used first");
            Assert.IsTrue(NoneCloser(points, Mathf.Min(f.Spacing.columnPitch, f.Spacing.rowPitch) - 1e-3f, out string detail), detail);
            foreach (int i in indices) AssertSlotGeometry(f, f.GetSlot(i), "slot " + i);
            Assert.LessOrEqual(f.ValidationCount, f.SlotCount, "each slot validated at most once (no recalculation per unit)");
            Assert.Less(f.SlotCount, 1300, "rings are generated only as needed");
            Assert.Less(ms, 5000);
        }

        [Test]
        public void FreedSlots_AreReusedLowestFirst()
        {
            BaseController b = NewBase("Tank");
            BaseFormation f = BaseFormation.For(b, true);
            for (int n = 0; n < 120; n++) Assert.IsTrue(f.TryReserve(def, null, out _));
            Assert.IsTrue(f.Release(110));
            Assert.IsTrue(f.Release(3));
            Assert.IsTrue(f.Release(50));
            Assert.IsFalse(f.Release(50), "already free");
            int version = BaseFormation.GlobalVersion;
            var got = new List<int>();
            for (int n = 0; n < 4; n++) { Assert.IsTrue(f.TryReserve(def, null, out int i)); got.Add(i); }
            CollectionAssert.AreEqual(new[] { 3, 50, 110 }, got.Take(3).ToArray());
            Assert.GreaterOrEqual(got[3], 120, "then the next new slot");
            Assert.AreEqual(version, BaseFormation.GlobalVersion, "reserving does not invalidate anything");
        }

        [Test]
        public void Slots_AvoidWaterRailsOtherBasesAndTheMapEdge_AndRoutesStayClear()
        {
            BaseController b = NewBase("Tank", 0f, new Vector3(0f, 0f, 0f));
            BaseFormation f = BaseFormation.For(b, true);
            Assert.IsTrue(f.TryReserve(def, null, out int first));
            f.Release(first);
            TroopExitRoute r = f.Route;
            // A river across the whole front 9-10 units ahead, a rail line on the right, another base on the left, a map edge.
            Vector3 riverCentre = r.exit + r.forward * 9.5f;
            GroundNavigation.TestWorld.water.Add(new Rect(riverCentre.x - 60f, riverCentre.z - 0.5f, 120f, 1f));
            Vector3 railCentre = r.exit + r.right * 6f;
            GroundNavigation.TestWorld.rails.Add(new Rect(railCentre.x - 0.3f, railCentre.z - 20f, 0.6f, 40f));
            BaseController neighbour = NewBase("Air", 180f, r.exit + r.right * -16f + r.forward * 4f);
            GroundNavigation.TestWorld.bounds = new Rect(r.exit.x - 24f, r.exit.z - 30f, 48f, 60f);
            GroundNavigation.Invalidate(); // world changed: the formation re-validates

            var path = new List<Vector3>();
            var s = UnitDeploymentSettings.Current;
            int count = 0;
            for (int attempt = 0; attempt < 20000; attempt++)
            {
                // A failed attempt may only mean this attempt's validation budget ran out; stop once the formation is exhausted.
                if (!f.TryReserve(def, path, out int i)) { if (f.Exhausted) break; continue; }
                count++;
                Assert.Less(count, 5000, "the formation must stop when the reachable area is used up");
                BaseFormation.Slot sl = f.GetSlot(i);
                Vector3 p = sl.position;
                Assert.IsFalse(GroundNavigation.IsWater(p, f.Spacing.footprintRadius), $"slot {i} in water");
                Assert.IsFalse(GroundNavigation.IsRail(p, f.Spacing.footprintRadius), $"slot {i} on the railway");
                Assert.IsFalse(GroundNavigation.HitsObstacle(p, f.Spacing.footprintRadius, 0f), $"slot {i} in a base footprint");
                Assert.IsTrue(GroundNavigation.TestWorld.bounds.Contains(new Vector2(p.x, p.z)), $"slot {i} off the map");
                Assert.Less(Local(f, p).y, 9f, $"slot {i}: nothing beyond the river is reachable without crossing it");
                Vector3 prev = r.exit;
                foreach (Vector3 q in path)
                {
                    Assert.IsTrue(GroundNavigation.IsSegmentClear(prev, q, f.Spacing.vehicleHalfWidth, s, b), $"slot {i}: route crosses water, rails or a base");
                    prev = q;
                }

                AssertSlotGeometry(f, sl, "slot " + i);
            }

            Assert.Greater(count, 98, "the overflow grew sideways past the river line");
            Assert.IsTrue(f.Exhausted, "stopped at the map edge, not at a slot limit");
            Assert.IsTrue(f.Release(7));
            Assert.IsTrue(f.TryReserve(def, null, out int again), "after exhaustion a freed slot is found at once");
            Assert.AreEqual(7, again, "space freed after exhaustion is used again");
        }

        [Test]
        public void Formation_FollowsBaseOrientation_ForEveryBaseType()
        {
            foreach (string type in new[] { "Tank", "Air", "Naval", "Rail", "Air Rail" })
            foreach (float yaw in new[] { 0f, 90f, 215f })
            {
                BaseController b = NewBase(type, yaw);
                BaseFormation f = BaseFormation.For(b, true);
                for (int n = 0; n < 150; n++) Assert.IsTrue(f.TryReserve(def, null, out _), $"{type} {yaw}: {n}");
                Vector3 front = b.transform.TransformDirection(b.GetComponent<BaseFoundation>().FrontLocal);
                front.y = 0f;
                Assert.Greater(Vector3.Dot(front.normalized, f.Route.forward), 0.999f, $"{type} {yaw}: formation faces the entrance direction");
                for (int i = 0; i < f.SlotCount; i++)
                    if (f.GetSlot(i).reserved) AssertSlotGeometry(f, f.GetSlot(i), $"{type} {yaw} slot {i}");
            }
        }

        // ------------------------------------------------------------ deployment

        [Test]
        public void NoSafeSlot_KeepsTheFinishedUnitPending_ThenUsesAFreedSlot()
        {
            TroopGroups.GroupLimitOverride = 100;
            BaseController b = NewBase("Tank");
            BaseFormation f = BaseFormation.For(b, true);
            Assert.IsTrue(f.TryReserve(def, null, out int probe));
            f.Release(probe);
            TroopExitRoute r = f.Route;
            // A small map: room for only a couple of rows in front of the gate.
            Vector3 c = r.exit + r.forward * 1.5f;
            GroundNavigation.TestWorld.bounds = new Rect(c.x - 9f, c.z - 9f, 18f, 9f + 2.6f);
            if (Mathf.Abs(r.forward.z) < 0.9f) Assert.Inconclusive("expects the base to face +/-Z");
            if (r.forward.z < 0f) GroundNavigation.TestWorld.bounds = new Rect(c.x - 9f, c.z - 2.6f, 18f, 11.6f);
            GroundNavigation.Invalidate();

            UnitDefinition fast = TestTroop("Fast Troop", 1, 1f);
            AllowAtTank(fast);
            Queue(b, fast, 200);
            BaseUnitProduction line = UnitProductionRules.GetQueue(b);
            int deployed = Produce(line);
            Assert.Greater(deployed, 0);
            Assert.Less(deployed, 98, "the small map holds fewer than the original formation");
            Assert.AreEqual(BaseUnitProduction.ProductionState.WaitingForFormationSpace, line.State);
            Assert.IsTrue(f.Exhausted);
            Assert.AreEqual(deployed, UnitRegistry.Count, "nothing spawned at a fallback position");
            Assert.AreEqual(deployed, f.ReservedCount);
            Assert.IsTrue(line.Current.CapacityReserved, "the pending unit keeps its capacity slot");
            Assert.AreEqual(line.Current.DurationSeconds, line.Current.ElapsedSeconds, "finished, waiting for space");
            Assert.AreEqual(0, line.Tick(5.0));
            Assert.AreEqual(deployed, UnitRegistry.Count);

            // A troop destroyed in formation frees its slot: the pending unit takes exactly that slot.
            Run(20f);
            GroundUnit lost = UnitRegistry.All.First(u => u.IsSelectable);
            int slot = lost.AssemblySlot;
            lost.Remove();
            Assert.AreEqual(BaseFormation.SlotState.Valid, f.GetSlot(slot).state);
            int got = line.Tick(0.0);
            Assert.AreEqual(1, got, $"deploys as soon as the slot is freed (no retry delay): state {line.State}, slot {slot} row {f.GetSlot(slot).row} col {f.GetSlot(slot).column} " +
                                    $"now {f.GetSlot(slot).state}/{f.GetSlot(slot).reserved}, free {f.FreeCount}, gate {UnitDeployment.IsGateClear(f.Route, def.footprintRadius)}");
            GroundUnit newest = UnitRegistry.All.OrderByDescending(u => u.Serial).First();
            Assert.AreEqual(slot, newest.AssemblySlot);

            // A troop ordered away also frees its slot (but keeps its group capacity).
            Run(20f);
            GroundUnit leaver = UnitRegistry.All.First(u => u.IsSelectable && u.AssemblySlot >= 0);
            int leaverSlot = leaver.AssemblySlot;
            int troops = TroopGroups.TroopCount;
            Assert.IsTrue(leaver.CommandMove(leaver.transform.position - r.forward * 0.1f + r.right * 0.01f));
            Assert.AreEqual(-1, leaver.AssemblySlot);
            Assert.AreEqual(troops, TroopGroups.TroopCount);
            Run(1f); // let the leaver clear the slot area
            leaver.transform.position += r.right * 40f; // far away, out of the formation
            Assert.AreEqual(1, line.Tick(1.0), "the next order's 1 s timer, then straight into the freed slot");
            Assert.AreEqual(leaverSlot, UnitRegistry.All.OrderByDescending(u => u.Serial).First().AssemblySlot);
        }

        [Test]
        public void ThreeHundredQueued_AllDeploy_IntoDistinctSlots_ThroughTheOverflow_AndFreedSlotsAreReused()
        {
            TroopGroups.GroupLimitOverride = 60; // 300 troops
            GrantTanks(310);
            BaseController b = NewBase("Tank", 120f);
            Queue(b, def, 300);
            BaseUnitProduction line = UnitProductionRules.GetQueue(b);
            var watch = Stopwatch.StartNew();
            Assert.AreEqual(300, Produce(line));
            Run(60f);
            long ms = watch.ElapsedMilliseconds;
            BaseFormation f = BaseFormation.For(b, false);
            Debug.Log($"[FormationOverflowTests] 300 tanks deployed in {ms} ms; {f.SlotCount} slots, {f.RingCount} rings, {f.ValidationCount} validations");

            List<GroundUnit> units = UnitRegistry.All.ToList();
            Assert.AreEqual(300, units.Count);
            Assert.IsTrue(units.All(u => u.State == UnitState.Ready), "every tank reached its slot");
            Assert.AreEqual(300, units.Select(u => u.AssemblySlot).Distinct().Count(), "one tank per slot");
            Assert.Greater(units.Max(u => u.AssemblySlot), 98, "the overflow beyond the original 98 slots was used");
            foreach (GroundUnit u in units)
                Assert.Less(Vector3.Distance(u.transform.position, f.GetSlot(u.AssemblySlot).position), 0.07f, "parked on its slot (mover arrival tolerance 0.06)");
            Assert.IsTrue(NoneCloser(units.Select(u => u.transform.position).ToList(), Mathf.Min(f.Spacing.columnPitch, f.Spacing.rowPitch) - 0.05f, out string detail), detail);
            Assert.AreEqual(60, TroopGroups.Groups.Count);

            // Removal and reuse: 10 tanks in the middle of the formation are destroyed; the next 10 take exactly those slots.
            var freed = units.Where(u => u.AssemblySlot >= 40 && u.AssemblySlot < 50).ToList();
            var freedSlots = freed.Select(u => u.AssemblySlot).OrderBy(i => i).ToList();
            foreach (GroundUnit u in freed) u.Health.TakeDamage(10000f, null);
            Queue(b, def, 10);
            Assert.AreEqual(10, Produce(line));
            Run(30f);
            var newcomers = UnitRegistry.All.OrderByDescending(u => u.Serial).Take(10).ToList();
            CollectionAssert.AreEquivalent(freedSlots, newcomers.Select(u => u.AssemblySlot).ToList());
            Assert.IsTrue(newcomers.All(u => u.State == UnitState.Ready));
            Assert.AreEqual(f.SlotCount, BaseFormation.For(b, false).SlotCount);
        }

        [Test]
        public void ThousandQueued_AllDeploy_WithoutAnyFormationLimit()
        {
            TroopGroups.GroupLimitOverride = 200; // 1,000 troops
            GrantTanks(1000);
            BaseController b = NewBase("Tank", 250f);
            Queue(b, def, 1000);
            BaseUnitProduction line = UnitProductionRules.GetQueue(b);
            var watch = Stopwatch.StartNew();
            Assert.AreEqual(1000, Produce(line));
            Run(90f);
            long ms = watch.ElapsedMilliseconds;
            BaseFormation f = BaseFormation.For(b, false);
            Debug.Log($"[FormationOverflowTests] 1,000 tanks deployed in {ms} ms; {f.SlotCount} slots, {f.RingCount} rings, {f.ValidationCount} validations");

            List<GroundUnit> units = UnitRegistry.All.ToList();
            Assert.AreEqual(1000, units.Count);
            Assert.AreEqual(0, line.Count);
            Assert.AreEqual(1000, units.Select(u => u.AssemblySlot).Distinct().Count());
            Assert.IsTrue(units.All(u => u.State == UnitState.Ready), "every tank reached its slot");
            Assert.IsTrue(NoneCloser(units.Select(u => u.transform.position).ToList(), Mathf.Min(f.Spacing.columnPitch, f.Spacing.rowPitch) - 0.05f, out string detail), detail);
            Assert.LessOrEqual(f.ValidationCount, f.SlotCount, "no slot validated twice");
            Assert.AreEqual(1000, f.ReservedCount);
            Assert.AreEqual(200, TroopGroups.Groups.Count);
        }
    }
}
