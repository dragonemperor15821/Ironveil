using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools.Constraints;
using Debug = UnityEngine.Debug;
using Is = UnityEngine.TestTools.Constraints.Is;
using Object = UnityEngine.Object;

namespace Ironveil.Units.Tests
{
    /// <summary>
    /// The narrower neighbour search of VehicleHullSpacing (2026-12-15) must make exactly the decisions of the original
    /// search (<see cref="ReferenceHullSpacing"/>): the same answer AND the same blocking vehicle, which decides slides and
    /// nudges. Checked on random crowds moved after the grid was built (up to the movement the search allows for), on real
    /// crossing traffic at normal and hitch-sized steps, and when vehicles appear, go or are placed elsewhere mid-step.
    /// </summary>
    public class HullSpacingEquivalenceTests : UnitTestFixture
    {
        private const float Frame = 1f / 60f, Hitch = 1f / 3f; // Unity's longest frame (maximumDeltaTime) is 1/3 s
        private static readonly PropertyInfo StateProperty = typeof(GroundUnit).GetProperty(nameof(GroundUnit.State));

        private System.Random rng;
        private int checks, refused;

        [SetUp]
        public void SetUpEquivalence()
        {
            rng = new System.Random(20261215);
            checks = refused = 0;
            UnitSelectionController.AutoInput = false;
            GroupMovement.Clear();
        }

        [TearDown]
        public void TearDownEquivalence()
        {
            GroupMovement.Clear();
            UnitSelectionController.AutoInput = true;
        }

        private float R() => (float)rng.NextDouble();

        private Vector3 RandomDirection()
        {
            float a = R() * 2f * Mathf.PI;
            return new Vector3(Mathf.Sin(a), 0f, Mathf.Cos(a));
        }

        private static List<UnitDefinition> AllTroops() => AssetDatabase.FindAssets("t:UnitDefinition", new[] { "Assets/Data/Units" })
            .Select(g => AssetDatabase.LoadAssetAtPath<UnitDefinition>(AssetDatabase.GUIDToAssetPath(g)))
            .Where(d => d != null && d.prefab != null && !d.IsAirborne) // aircraft fly over vehicles: no hull spacing (AircraftTests)
            .OrderBy(d => d.name, System.StringComparer.Ordinal).ToList();

        private GroundUnit Spawn(UnitDefinition d, Vector3 p, float yaw)
        {
            GameObject go = Object.Instantiate(d.prefab, p, Quaternion.Euler(0f, yaw, 0f));
            created.Add(go);
            GroundUnit u = go.GetComponent<GroundUnit>();
            u.Initialize(d, BaseController.PlayerOwnerId);
            u.Weapon.enabled = false;
            return u;
        }

        private static void SetState(GroundUnit u, UnitState s) => StateProperty.SetValue(u, s);

        private static void BeginStep(float dt)
        {
            VehicleHullSpacing.BeginStep(dt);
            ReferenceHullSpacing.BeginStep(dt);
        }

        /// <summary>Builds both grids from where the vehicles stand now.</summary>
        private static void BuildGrids(GroundUnit any)
        {
            Vector3 p = any.transform.position;
            VehicleHullSpacing.Allowed(any, p, 0f, p, 1f, out _);
            ReferenceHullSpacing.Allowed(any, p, 0f, p, 1f, out _);
        }

        /// <summary>One check asked of both searches.</summary>
        private bool Compare(GroundUnit a, Vector3 from, float fromYaw, Vector3 to, float toYaw, string context)
        {
            bool expected = ReferenceHullSpacing.Allowed(a, from, fromYaw, to, toYaw, out GroundUnit expectedBlocker);
            bool actual = VehicleHullSpacing.Allowed(a, from, fromYaw, to, toYaw, out GroundUnit blocker);
            checks++;
            if (!expected) refused++;
            if (expected != actual || !ReferenceEquals(expectedBlocker, blocker))
                Assert.Fail($"{context}: {a.name} {from:F4}/{fromYaw:F3} -> {to:F4}/{toYaw:F3}: reference {expected} ({(expectedBlocker == null ? "-" : expectedBlocker.name)}), " +
                            $"production {actual} ({(blocker == null ? "-" : blocker.name)}), check {checks}");
            return actual;
        }

        /// <summary>A random turn in place and a random sweep step from where the vehicle stands.</summary>
        private void CompareTurnAndStep(GroundUnit a, string context)
        {
            Vector3 p = a.transform.position;
            float yaw = a.transform.eulerAngles.y;
            Compare(a, p, yaw, p, yaw + (R() - 0.5f) * 30f, context);
            Compare(a, p, yaw, p + RandomDirection() * (R() * VehicleHullSpacing.MaxSweepStep), yaw, context);
        }

        [Test]
        public void Constants_AreThoseOfTheReference()
        {
            Assert.AreEqual(ReferenceHullSpacing.Clearance, VehicleHullSpacing.Clearance);
            Assert.AreEqual(ReferenceHullSpacing.MaxSweepStep, VehicleHullSpacing.MaxSweepStep);
            Assert.AreEqual(ReferenceHullSpacing.GridCell, VehicleHullSpacing.GridCell);
        }

        /// <summary>Every troop type, field and deploying, in dense random crowds; every vehicle is moved by a share of the allowance AFTER the grid was built.</summary>
        [Test]
        public void RandomCrowds_MovedAfterTheGridWasBuilt_SameDecisions([Values(0.001f, Frame, Hitch)] float dt)
        {
            List<UnitDefinition> troops = AllTroops();
            var units = new List<GroundUnit>();
            for (int i = 0; i < 60; i++) units.Add(Spawn(troops[i % troops.Count], Vector3.zero, 0f));
            foreach (float share in new[] { 0f, 0.5f, 0.9f, 0.99f })
            {
                for (int round = 0; round < 100; round++)
                {
                    Vector3 origin = new Vector3(R() * 400f - 200f, 0f, R() * 400f - 200f);
                    foreach (GroundUnit u in units)
                    {
                        u.transform.SetPositionAndRotation(origin + new Vector3(R() * 5f, 0f, R() * 5f), Quaternion.Euler(0f, R() * 360f, 0f));
                        SetState(u, R() < 0.3f ? UnitState.Deploying : UnitState.Ready);
                    }

                    BeginStep(dt);
                    BuildGrids(units[0]);
                    float moved = share * ReferenceHullSpacing.MovePad;
                    foreach (GroundUnit u in units) u.transform.position += RandomDirection() * moved;
                    foreach (GroundUnit u in units) CompareTurnAndStep(u, $"dt {dt}, moved {share} of the allowance, round {round}");
                }
            }

            Debug.Log($"[HullEquivalence] random crowds, dt {dt:0.0000}: {checks} checks, {refused} refused, 0 differences");
            Assert.Greater(refused, checks / 20, "the crowds are dense enough to mean something");
            Assert.Less(refused, checks, "and not everything is refused");
        }

        /// <summary>The real movement code: four mixed columns cross. Both grids are built before the step and asked after it, when every vehicle has moved.</summary>
        [Test]
        public void CrossingTraffic_RealMovement_SameDecisions([Values(Frame, 0.1f, Hitch)] float dt)
        {
            List<UnitDefinition> troops = AllTroops().Where(d => d.domain == UnitDomain.Ground).ToList();
            var units = new List<GroundUnit>();
            for (int i = 0; i < 160; i++)
            {
                int side = i % 4, k = i / 4;
                Quaternion q = Quaternion.Euler(0f, 90f * side, 0f);
                units.Add(Spawn(troops[i % troops.Count], q * new Vector3((k % 8 - 3.5f) * 0.8f, 0f, -9f - (k / 8) * 0.9f), 90f * side));
            }

            foreach (GroundUnit u in units) { Vector3 p = u.transform.position; u.CommandMove(new Vector3(-p.x, 0f, -p.z)); }
            VehicleHullSpacing.ResetCounters();
            var before = new Vector3[units.Count];
            int steps = Mathf.CeilToInt(30f / dt);
            float furthest = 0f, room = float.PositiveInfinity;
            for (int s = 0; s < steps; s++)
            {
                ReferenceHullSpacing.BeginStep(dt);
                float pad = ReferenceHullSpacing.MovePad; // builds the reference grid from the positions before the step
                for (int i = 0; i < units.Count; i++) before[i] = units[i].transform.position;
                UnitSystemDriver.Tick(dt);
                for (int i = 0; i < units.Count; i++)
                {
                    float moved = Vector3.Distance(before[i], units[i].transform.position);
                    furthest = Mathf.Max(furthest, moved);
                    room = Mathf.Min(room, pad - moved);
                }

                foreach (GroundUnit u in units) CompareTurnAndStep(u, $"dt {dt}, step {s}");
            }

            Debug.Log($"[HullEquivalence] crossing traffic, dt {dt:0.0000}: {checks} checks, {refused} refused, 0 differences; furthest move in a step {furthest:0.000}, " +
                      $"allowance left at least {room:0.000}; blocks {VehicleHullSpacing.Blocks} slides {VehicleHullSpacing.Slides} nudges {VehicleHullSpacing.Nudges}");
            Assert.Greater(VehicleHullSpacing.Blocks + VehicleHullSpacing.Slides + VehicleHullSpacing.Nudges, 100, "the columns met");
            Assert.Greater(refused, 100);
            Assert.Greater(room, 0.25f, "real movement stays well inside the movement the search allows for");
        }

        [Test]
        public void VehicleAppearingOrGoingMidStep_IsSeenAtOnce()
        {
            UnitDefinition d = AllTroops().First(t => t.domain == UnitDomain.Ground);
            GroundUnit a = Spawn(d, Vector3.zero, 0f);
            SetState(a, UnitState.Ready);
            BeginStep(Frame);
            BuildGrids(a);
            Vector3 step = Vector3.forward * VehicleHullSpacing.MaxSweepStep;
            Assert.IsTrue(Compare(a, Vector3.zero, 0f, step, 0f, "alone"));

            GroundUnit b = Spawn(d, Vector3.forward * (a.HullSize.y + 0.02f), 0f);
            SetState(b, UnitState.Ready);
            Assert.IsFalse(Compare(a, Vector3.zero, 0f, step, 0f, "a vehicle appeared ahead"));

            b.Remove();
            Assert.IsTrue(Compare(a, Vector3.zero, 0f, step, 0f, "it is gone"));
        }

        [Test]
        public void VehiclePlacedElsewhereMidStep_IsSeenAfterInvalidateGrid()
        {
            UnitDefinition d = AllTroops().First(t => t.domain == UnitDomain.Ground);
            GroundUnit a = Spawn(d, Vector3.zero, 0f), b = Spawn(d, new Vector3(50f, 0f, 0f), 0f);
            SetState(a, UnitState.Ready);
            SetState(b, UnitState.Ready);
            BeginStep(Frame);
            BuildGrids(a);
            b.transform.position = Vector3.forward * (a.HullSize.y + 0.02f); // far beyond any movement within a step
            VehicleHullSpacing.InvalidateGrid();
            Vector3 step = Vector3.forward * VehicleHullSpacing.MaxSweepStep;
            Assert.IsFalse(VehicleHullSpacing.Allowed(a, Vector3.zero, 0f, step, 0f, out GroundUnit blocker));
            Assert.AreSame(b, blocker);
        }

        /// <summary>Grid rebuilds and checks allocate nothing once the lists have grown; the cost next to the reference is logged, not asserted (Editor timing).</summary>
        [Test]
        public void ChecksAndGridRebuilds_AllocateNothing()
        {
            List<UnitDefinition> troops = AllTroops();
            var units = new List<GroundUnit>();
            for (int i = 0; i < 160; i++)
            {
                GroundUnit u = Spawn(troops[i % troops.Count], new Vector3((i % 16) * 0.9f, 0f, (i / 16) * 1.3f), R() * 360f);
                SetState(u, i % 5 == 0 ? UnitState.Deploying : UnitState.Ready);
                units.Add(u);
            }

            void Production() { VehicleHullSpacing.BeginStep(Frame); foreach (GroundUnit u in units) { Vector3 p = u.transform.position; VehicleHullSpacing.Allowed(u, p, 0f, p, 1f, out _); } }
            void Reference() { ReferenceHullSpacing.BeginStep(Frame); foreach (GroundUnit u in units) { Vector3 p = u.transform.position; ReferenceHullSpacing.Allowed(u, p, 0f, p, 1f, out _); } }
            for (int i = 0; i < 20; i++) { Production(); Reference(); }

            // Unity's GC.Alloc counter (System.GC.GetAllocatedBytesForCurrentThread always reads 0 in this Editor), with a control.
            byte[] control = null;
            Assert.That(() => { control = new byte[4096]; }, Is.AllocatingGCMemory(), "the counter counts");
            Assert.AreEqual(4096, control.Length);
            Assert.That(() => { for (int i = 0; i < 200; i++) Production(); }, Is.Not.AllocatingGCMemory(), "200 grid builds and 32,000 checks");

            var sw = Stopwatch.StartNew();
            for (int i = 0; i < 200; i++) Reference();
            double reference = sw.Elapsed.TotalMilliseconds / 200;
            sw.Restart();
            for (int i = 0; i < 200; i++) Production();
            Debug.Log($"[HullEquivalence] grid build + 160 checks: production {sw.Elapsed.TotalMilliseconds / 200:0.000} ms, reference {reference:0.000} ms (Editor)");
        }
    }
}
