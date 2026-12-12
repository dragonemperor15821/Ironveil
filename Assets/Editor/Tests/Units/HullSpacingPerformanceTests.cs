using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Debug = UnityEngine.Debug;
using Object = UnityEngine.Object;

namespace Ironveil.Units.Tests
{
    /// <summary>
    /// Performance of the hull-spacing rule (2026-12-11): every drive step and turn of every moving vehicle checks the
    /// other vehicles' hulls (a scan of the unit registry with a distance pre-filter). Many groups of Panzer IV move at
    /// the same time (40, 80 and 160 moving vehicles: marching through each other's lanes, so the rule is busy); the whole
    /// unit simulation step is timed with the rule on and, for the same orders from the same start, off. Editor batch
    /// timings - indicative of the cost of the rule relative to the rest of the step, not of a WebGL frame.
    /// </summary>
    public class HullSpacingPerformanceTests : UnitTestFixture
    {
        private const float Dt = 1f / 30f;
        private const string Pz4Path = "Assets/Data/Units/WW2/Multipurpose Tanks/Panzer IV.asset";

        [SetUp]
        public void SetUpPerf()
        {
            UnitSelectionController.AutoInput = false;
            GroupMovement.Clear();
        }

        [TearDown]
        public void TearDownPerf()
        {
            VehicleHullSpacing.Enabled = true;
            GroupMovement.Clear();
            UnitSelectionController.AutoInput = true;
            foreach (UnitSelectionController s in Object.FindObjectsByType<UnitSelectionController>(FindObjectsInactive.Include)) Object.DestroyImmediate(s.gameObject);
        }

        private struct Result
        {
            public double meanMs, p95Ms, maxMs;
            public int steps;
        }

        /// <summary>
        /// <paramref name="groups"/> groups of 10 in two facing blocks; each block marches through the other (crossing
        /// lanes), all orders at once; times <paramref name="seconds"/> of simulation.
        /// </summary>
        private Result Measure(UnitDefinition pz4, int groups, bool hull, float seconds, out float maxOverlap)
        {
            VehicleHullSpacing.Enabled = hull;
            var sel = new GameObject("Test Unit Selection").AddComponent<UnitSelectionController>();
            var units = new List<GroundUnit>();
            var orders = new List<(TroopGroups.Group g, Vector3 to)>();
            int groupCount = 0;
            for (int k = 0; k < groups; k++)
            {
                bool north = k % 2 == 0;
                int lane = k / 2;
                Vector3 origin = new Vector3(lane * 7f, 0f, north ? -20f : 20f);
                float yaw = north ? 0f : 180f;
                var block = new List<GroundUnit>();
                for (int i = 0; i < 10; i++)
                {
                    Vector3 p = origin + new Vector3((i % 5 - 2) * 0.9f, 0f, (i / 5) * 1.2f * (north ? -1f : 1f));
                    GameObject go = Object.Instantiate(pz4.prefab, p, Quaternion.Euler(0f, yaw, 0f));
                    created.Add(go);
                    GroundUnit u = go.GetComponent<GroundUnit>();
                    u.Initialize(pz4, BaseController.PlayerOwnerId);
                    u.Weapon.enabled = false;
                    object token = new object();
                    Assert.IsTrue(TroopGroups.TryReserve(token), "troop capacity");
                    TroopGroups.Admit(u, token);
                    units.Add(u);
                    block.Add(u);
                }

                // Crossing: each block (its group or groups) marches to the other side, half a lane over, through the
                // opposite blocks.
                foreach (TroopGroups.Group g in block.Select(TroopGroups.GroupOf).Distinct())
                {
                    orders.Add((g, new Vector3(lane * 7f + 3.5f, 0f, north ? 20f : -20f) + Vector3.right * (orders.Count(o => o.g != g) % 2 == 0 ? 0f : 0f)));
                    groupCount++;
                }
            }

            foreach ((TroopGroups.Group g, Vector3 to) in orders)
            {
                sel.SelectGroup(g);
                Assert.IsTrue(sel.CommandMove(to));
            }

            var times = new List<double>();
            var sw = new Stopwatch();
            maxOverlap = 0f;
            Debug.Log($"[HullPerf] {units.Count} vehicles in {groupCount} groups (group size {pz4.groupSize}, capped by the group rules)");
            for (float t = 0f; t < seconds; t += Dt)
            {
                sw.Restart();
                UnitSystemDriver.Tick(Dt);
                sw.Stop();
                times.Add(sw.Elapsed.TotalMilliseconds);
                if (times.Count % 15 == 0)
                    for (int i = 0; i < units.Count; i++)
                    for (int j = i + 1; j < units.Count; j++)
                        maxOverlap = Mathf.Max(maxOverlap, HullClearanceTests.Overlap(units[i], units[j]));
            }

            foreach (GroundUnit u in units) u.Remove();
            GroupMovement.Clear();
            TroopGroups.Clear();
            Object.DestroyImmediate(sel.gameObject);
            times.Sort();
            return new Result
            {
                meanMs = times.Average(),
                p95Ms = times[(int)(0.95 * (times.Count - 1))],
                maxMs = times[times.Count - 1],
                steps = times.Count,
            };
        }

        [Test]
        public void ManyMovingTroops_HullRuleCost_MeasuredAgainstTheSameMovesWithoutIt()
        {
            var pz4 = AssetDatabase.LoadAssetAtPath<UnitDefinition>(Pz4Path);
            Assert.IsNotNull(pz4);
            TroopGroups.GroupLimitOverride = 32;
            // Warm-up (JIT, first-use allocations), not reported.
            Measure(pz4, 2, true, 1f, out _);
            var lines = new List<string>();
            foreach (int groups in new[] { 4, 8, 16 })
            {
                Result off = Measure(pz4, groups, false, 12f, out float overlapOff);
                Result on = Measure(pz4, groups, true, 12f, out float overlapOn);
                string line = $"{groups * 10} moving vehicles: step mean {on.meanMs:0.00} ms with the rule vs {off.meanMs:0.00} ms without " +
                              $"(rule +{on.meanMs - off.meanMs:0.00} ms); p95 {on.p95Ms:0.00} vs {off.p95Ms:0.00}; max {on.maxMs:0.00} vs {off.maxMs:0.00}; " +
                              $"overlap with the rule {overlapOn:0.000}, without {overlapOff:0.000}; {on.steps} steps";
                Debug.Log("[HullPerf] " + line);
                lines.Add(line);
                Assert.LessOrEqual(overlapOn, 0.001f, groups * 10 + " vehicles: no overlap with the rule");
            }

            Debug.Log("[HullPerf] summary\n" + string.Join("\n", lines));
        }
    }
}
