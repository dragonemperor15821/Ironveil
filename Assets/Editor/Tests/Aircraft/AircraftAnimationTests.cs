using System;
using System.Collections.Generic;
using System.Linq;
using Ironveil.Economy;
using Ironveil.Units.Tests;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Ironveil.Aircraft.Tests
{
    /// <summary>Flight, attack presentation, fuel, hangar departure and staging of aircraft (2026-12-20), on the real assets.</summary>
    public class AircraftAnimationTests : UnitTestFixture
    {
        private const string Me = BaseController.PlayerOwnerId, Foe = "TEST_ENEMY";
        private const float Dt = 0.02f;
        private static readonly Vector3 Far = new Vector3(5000f, 0f, 5000f);
        private static readonly string[] Ids = { "il2", "a20", "me109", "me262", "b7a", "typhoon", "b29", "ho229", "p47", "p38" };

        private AircraftCatalog catalog;

        [SetUp]
        public void SetUpAircraft()
        {
            catalog = AircraftCatalog.Load();
            Reset();
        }

        [TearDown]
        public void TearDownAircraft()
        {
            foreach (GroundUnit u in Object.FindObjectsByType<GroundUnit>(FindObjectsInactive.Include)) Object.DestroyImmediate(u.gameObject);
            Reset();
        }

        private static void Reset()
        {
            AircraftGroups.Clear();
            UnitAmmunition.Clear();
            FlakFireControl.Clear();
            CombatProjectiles.Clear();
            AircraftEffects.Clear();
            AircraftFuel.Clear();
        }

        private GroundUnit Spawn(string id, Vector3 at, string owner = Me) => Spawn(catalog.Find(id), at, owner);

        private GroundUnit Spawn(UnitDefinition d, Vector3 at, string owner = Me)
        {
            GameObject go = Object.Instantiate(d.prefab, at, Quaternion.identity);
            created.Add(go);
            GroundUnit u = go.GetComponent<GroundUnit>();
            u.Initialize(d, owner);
            u.Mover.SnapToGround();
            return u;
        }

        /// <summary>A target that never shoots and hardly dies.</summary>
        private GroundUnit Target(Vector3 at, UnitDomain domain)
        {
            GroundUnit u;
            if (domain == UnitDomain.Aircraft) u = Spawn("p47", at, Foe);
            else
            {
                UnitDefinition d = Object.Instantiate(def);
                d.domain = domain;
                created.Add(d);
                u = Spawn(d, at, Foe);
            }

            u.Weapon.enabled = false;
            u.Health.Configure(u, 1e7f);
            return u;
        }

        private static void Fly(float seconds, Action step = null)
        {
            for (float t = 0f; t < seconds - 1e-4f; t += Dt) { UnitSystemDriver.Tick(Dt); step?.Invoke(); }
        }

        private static float Flat(Vector3 a, Vector3 b) => new Vector2(a.x - b.x, a.z - b.z).magnitude;

        // ------------------------------------------------------------ flight

        [TestCaseSource(nameof(Ids))]
        public void Idle_CirclesWithoutStopping_Smoothly_WithoutFuel(string id)
        {
            GroundUnit u = Spawn(id, Far);
            Vector3 station = u.transform.position, last = u.BodyPoint;
            float yaw = u.Flight.Yaw, bankPeak = 0f, farthest = 0f, turned = 0f;
            Fly(20f, () =>
            {
                float moved = Vector3.Distance(last, u.BodyPoint), dyaw = Mathf.DeltaAngle(yaw, u.Flight.Yaw);
                Assert.Greater(moved / Dt, 0.8f, "never motionless");
                Assert.Less(moved / Dt, u.Definition.SpeedUnity * 1.6f + 1f, "no jump");
                Assert.Less(Mathf.Abs(dyaw) / Dt, 190f, "no sudden turn");
                turned += dyaw;
                last = u.BodyPoint;
                yaw = u.Flight.Yaw;
                bankPeak = Mathf.Max(bankPeak, Mathf.Abs(u.Flight.Bank));
                farthest = Mathf.Max(farthest, Flat(station, u.BodyPoint));
            });
            Assert.Greater(Mathf.Abs(turned), 400f, "round and round");
            Assert.Greater(bankPeak, 8f, "leans into the turn");
            Assert.Less(farthest, 5f, "round its place");
            Assert.Less(Vector3.Distance(station, u.transform.position), 1e-3f, "its place stays where it was ordered");
            Assert.AreEqual(0.0, u.Flight.FuelUsed);
            Assert.AreEqual(0.0, AircraftFuel.TotalUsed);
            Assert.AreEqual(AircraftFlightMode.Circling, u.Flight.Mode);
        }

        [TestCaseSource(nameof(Ids))]
        public void Travel_FliesThere_UsesFuelOnlyUnderWay_ThenCircles(string id)
        {
            Grant(ResourceType.Fuel, 100000);
            GroundUnit u = Spawn(id, Far);
            Fly(1f);
            long before = Bal(ResourceType.Fuel);
            Vector3 goal = Far + new Vector3(30f, 0f, 12f);
            Assert.IsTrue(u.CommandMove(goal));
            float driving = 0f;
            for (float t = 0f; t < 30f && u.Mover.IsDriving; t += Dt) { driving += Dt; UnitSystemDriver.Tick(Dt); }
            double used = u.Flight.FuelUsed;
            Assert.AreEqual(u.Definition.fuelConsumption * driving / AircraftFuel.SecondsPerConsumption, used, u.Definition.fuelConsumption * 2.0 * Dt / AircraftFuel.SecondsPerConsumption);
            Assert.Less(Flat(u.BodyPoint, goal), 6f, "the visible aircraft arrives with it");
            Fly(15f);
            Assert.AreEqual(used, u.Flight.FuelUsed, "circling there is free");
            Assert.AreEqual(before - (long)Math.Floor(used), Bal(ResourceType.Fuel), 1.0, "taken from the player's Fuel");
            Assert.AreEqual(AircraftFlightMode.Circling, u.Flight.Mode);
            Assert.Less(Flat(u.BodyPoint, goal), 5f);
        }

        private void SetFuel(long amount)
        {
            long had = Bal(ResourceType.Fuel);
            if (had > 0) Assert.IsTrue(ResourceManager.Instance.TrySpend(ResourceType.Fuel, had));
            if (amount > 0) Grant(ResourceType.Fuel, amount);
            Assert.AreEqual(amount, Bal(ResourceType.Fuel));
        }

        private static readonly object[] ApprovedRates =
        {
            new object[] { "p47", 450 }, new object[] { "p38", 500 }, new object[] { "me109", 350 }, new object[] { "me262", 650 }, new object[] { "b29", 1000 },
            new object[] { "ho229", 850 }, new object[] { "il2", 550 }, new object[] { "a20", 500 }, new object[] { "b7a", 500 }, new object[] { "typhoon", 550 },
        };

        [TestCaseSource(nameof(ApprovedRates))]
        public void Fuel_ApprovedRatePerFiveSeconds_Proportional_ForAnyDuration(string id, int perFive)
        {
            UnitDefinition d = catalog.Find(id);
            Assert.AreEqual(perFive, AircraftFuel.For(d, 5.0), 1e-9);
            Assert.AreEqual(perFive / 5.0, AircraftFuel.For(d, 1.0), 1e-9);
            foreach (float seconds in new[] { 0.5f, 2f, 5f, 7.3f })
            {
                Reset();
                SetFuel(50000);
                GroundUnit u = Spawn(d, Far);
                Assert.IsTrue(u.CommandMove(Far + Vector3.forward * 200f));
                int steps = Mathf.RoundToInt(seconds / Dt);
                for (int i = 0; i < steps; i++) UnitSystemDriver.Tick(Dt);
                Assert.IsTrue(u.Mover.IsDriving);
                double expected = perFive / 5.0 * steps * Dt;
                Assert.AreEqual(expected, u.Flight.FuelUsed, 0.01, id + " " + seconds);
                u.Mover.Stop();
                Fly(1f);
                Assert.AreEqual(expected, u.Flight.FuelUsed, 0.01, "stopped: no more");
                Assert.AreEqual(50000 - expected, Bal(ResourceType.Fuel), 1.01, "taken from the player's balance");
                u.Remove();
            }
        }

        [TestCaseSource(nameof(Ids))]
        public void Fuel_Zero_StopsThere_KeepsTheOrder_AndFliesOnAfterARefill(string id)
        {
            UnitDefinition d = catalog.Find(id);
            SetFuel(Mathf.RoundToInt(d.fuelConsumption / 5f * 2f)); // two seconds of travel
            GroundUnit u = Spawn(d, Far);
            Vector3 goal = Far + new Vector3(40f, 0f, 10f);
            Assert.IsTrue(u.CommandMove(goal));
            Vector3 destination = u.Mover.Destination;
            for (int i = 0; i < 400 && !u.Flight.WaitingForFuel; i++)
            {
                UnitSystemDriver.Tick(Dt);
                Assert.GreaterOrEqual(Bal(ResourceType.Fuel), 0);
            }

            Assert.IsTrue(u.Flight.WaitingForFuel);
            UnitSystemDriver.Tick(Dt);
            Assert.AreEqual(0, Bal(ResourceType.Fuel), "used up, never below zero");
            Vector3 stopped = u.transform.position;
            Assert.Greater(Flat(Far, stopped), 1f, "it got somewhere");
            Assert.Greater(Flat(stopped, goal), 5f, "and not there");
            double used = u.Flight.FuelUsed;
            Fly(20f, () => Assert.Less(Flat(u.BodyPoint, stopped), 6f, "stays there, visible"));
            Assert.AreEqual(stopped, u.transform.position);
            Assert.AreEqual(used, u.Flight.FuelUsed, "waiting is free");
            Assert.IsTrue(u.IsAlive);
            Assert.AreEqual(UnitState.Ready, u.State);
            Assert.AreEqual(AircraftFlightMode.Circling, u.Flight.Mode);
            Assert.AreEqual(destination, u.Mover.Destination, "the order is kept");

            Grant(ResourceType.Fuel, 50000);
            Fly(2f * Dt);
            Assert.IsFalse(u.Flight.WaitingForFuel, "flies on by itself");
            Assert.AreEqual(destination, u.Mover.Destination);
            Fly(30f);
            Assert.Less(Flat(u.transform.position, goal), 0.5f, "arrives where it was sent");
            Assert.Greater(u.Flight.FuelUsed, used, "and pays for the rest");
            Assert.AreEqual(0, AircraftFuel.Waiting);
        }

        [Test]
        public void Fuel_RefillBelowTheNextStretch_StartsNobody_AndTheLineIsServedInOrder()
        {
            SetFuel(0);
            GroundUnit first = Spawn("p47", Far), second = Spawn("p47", Far + Vector3.right * 20f);
            first.Mover.MoveTo(Far + Vector3.forward * 100f);
            second.Mover.MoveTo(Far + new Vector3(20f, 0f, 100f));
            Fly(1f);
            Assert.AreEqual(2, AircraftFuel.Waiting);
            Grant(ResourceType.Fuel, 449);
            Fly(3f);
            Assert.AreEqual(2, AircraftFuel.Waiting, "450 is what the next five seconds need");
            Assert.AreEqual(449, Bal(ResourceType.Fuel));
            Grant(ResourceType.Fuel, 1);
            Fly(5f * Dt);
            Assert.AreEqual(1, AircraftFuel.Waiting, "enough for one");
            Assert.AreNotEqual(first.Flight.WaitingForFuel, second.Flight.WaitingForFuel);
            Fly(6f);
            Assert.AreEqual(0, Bal(ResourceType.Fuel));
            Assert.AreEqual(2, AircraftFuel.Waiting);
            Assert.AreEqual(450.0, first.Flight.FuelUsed + second.Flight.FuelUsed, 0.01, "nothing is travelled on credit");
            Grant(ResourceType.Fuel, 450);
            Fly(6f);
            Assert.AreEqual(450.0, first.Flight.FuelUsed, 0.01, "each had its turn");
            Assert.AreEqual(450.0, second.Flight.FuelUsed, 0.01);
        }

        [Test]
        public void Fuel_TheExistingRefillStartsWaitingAircraftAgain_AndManyNeverGoBelowZero()
        {
            SetFuel(3000);
            var planes = new List<GroundUnit>();
            for (int i = 0; i < 40; i++)
            {
                GroundUnit u = Spawn(Ids[i % Ids.Length], Far + new Vector3(i % 8 * 3f, 0f, i / 8 * 3f));
                u.Mover.MoveTo(u.transform.position + Vector3.forward * 60f);
                planes.Add(u);
            }

            double refilled = 0.0;
            bool waited = false;
            for (int i = 0; i < 40000 && planes.Any(u => u.Mover.IsDriving); i++)
            {
                long before = Bal(ResourceType.Fuel);
                ResourceManager.Instance.Tick(Dt); // the ledger's own replenishment
                refilled += Bal(ResourceType.Fuel) - before;
                UnitSystemDriver.Tick(Dt);
                Assert.GreaterOrEqual(Bal(ResourceType.Fuel), 0);
                waited |= AircraftFuel.Waiting > 20;
            }

            Assert.IsTrue(waited);
            Assert.IsTrue(planes.All(u => !u.Mover.IsDriving), "all arrive in the end");
            Assert.AreEqual(3000 + refilled - Bal(ResourceType.Fuel) + AircraftFuel.Owed, planes.Sum(u => u.Flight.FuelUsed), 2.0, "every unit of Fuel is accounted for");
        }

        [Test]
        public void Fuel_WaitingAircraft_TakeNewOrders_AndStopEndsTheWait()
        {
            SetFuel(0);
            GroundUnit u = Spawn("il2", Far);
            Assert.IsTrue(u.CommandMove(Far + Vector3.forward * 30f));
            Fly(0.5f);
            Assert.IsTrue(u.Flight.WaitingForFuel);
            Assert.AreEqual(0f, Flat(u.transform.position, Far), 1e-3f);
            Assert.IsTrue(u.CommandMove(Far + Vector3.right * 10f));
            Fly(0.5f);
            Assert.IsTrue(u.Flight.WaitingForFuel);
            u.Mover.Stop();
            Fly(0.5f);
            Assert.AreEqual(0, AircraftFuel.Waiting);
            Assert.IsTrue(u.CommandMove(Far + Vector3.right * 10f));
            Grant(ResourceType.Fuel, 5000);
            Fly(10f);
            Assert.Less(Flat(u.transform.position, Far + Vector3.right * 10f), 0.5f, "the last order counts");
        }

        [Test]
        public void Fuel_CombatUsesNone_EnemiesUseNotThePlayers()
        {
            SetFuel(5000);
            GroundUnit bomber = Spawn("il2", Far), fighter = Spawn("me109", Far + Vector3.right * 80f);
            GroundUnit tank = Target(Far + Vector3.forward * 4f, UnitDomain.Ground), plane = Target(Far + new Vector3(80f, 0f, 4f), UnitDomain.Aircraft);
            bomber.CommandAttack(tank);
            fighter.CommandAttack(plane);
            Fly(12f);
            Assert.Greater(bomber.Weapon.ShotsFired, 2);
            Assert.Greater(fighter.Weapon.ShotsFired, 2);
            Assert.AreEqual(0.0, AircraftFuel.TotalUsed, "attacks in range");
            GroundUnit foe = Spawn("p47", Far + new Vector3(500f, 0f, 0f), Foe);
            foe.Mover.MoveTo(foe.transform.position + Vector3.forward * 20f);
            Fly(6f);
            Assert.Less(Flat(foe.transform.position, Far + new Vector3(500f, 0f, 20f)), 0.5f);
            Assert.AreEqual(5000, Bal(ResourceType.Fuel));
        }

        [TestCaseSource(nameof(Ids))]
        public void Shadow_IsBaked_SofterPalerLargerWithHeight_FollowsHeadingAndBank(string id)
        {
            AircraftCatalog.Entry e = catalog.ShadowOf(catalog.Find(id));
            Assert.IsNotNull(e, "baked");
            Assert.IsTrue(catalog.shadowMaterial.enableInstancing);
            Assert.AreEqual(1, catalog.entries.Count(x => x.shadowCell == e.shadowCell), "a cell of its own");
            Assert.That(e.shadowSize, Is.InRange(0.7f, 3f));
            Matrix4x4 low = AircraftShadows.Shape(e, Vector3.zero, Vector3.up, 30f, 0f, 0f, 0.2f, 1f, 1f), high = AircraftShadows.Shape(e, Vector3.zero, Vector3.up, 30f, 0f, 0f, 3f, 1f, 1f);
            Assert.Greater(high.m11, low.m11, "softer");
            Assert.Less(high.m21, low.m21, "paler");
            Assert.Greater(((Vector3)high.GetColumn(0)).magnitude, ((Vector3)low.GetColumn(0)).magnitude, "larger");
            Assert.Less(Vector3.Angle(high.GetColumn(2), Quaternion.Euler(0f, 30f, 0f) * Vector3.forward), 0.1f, "points where the aircraft points");
            Matrix4x4 banked = AircraftShadows.Shape(e, Vector3.zero, Vector3.up, 30f, 50f, 0f, 3f, 1f, 1f);
            Assert.Less(((Vector3)banked.GetColumn(0)).magnitude, ((Vector3)high.GetColumn(0)).magnitude, "narrower in a bank");
            Assert.Less(AircraftShadows.Shape(e, Vector3.zero, Vector3.up, 0f, 0f, 0f, 3f, 1f, AircraftFlight.CloakedOpacity).m21, high.m21, "fainter while see-through");
        }

        // ------------------------------------------------------------ optimisation pass (2026-12-21): same results, fewer engine calls

        [Test]
        public void Attitude_IsUnitysEuler_AndForwardFollowsTheHeading()
        {
            var r = new System.Random(5);
            for (int i = 0; i < 2000; i++)
            {
                float x = (float)(r.NextDouble() * 720 - 360), y = (float)(r.NextDouble() * 720 - 360), z = (float)(r.NextDouble() * 720 - 360);
                Quaternion mine = AircraftFlight.Euler(x, y, z), unity = Quaternion.Euler(x, y, z);
                Assert.Less(Quaternion.Angle(mine, unity), 0.01f, $"{x} {y} {z}");
                Assert.AreEqual(1f, Mathf.Sqrt(mine.x * mine.x + mine.y * mine.y + mine.z * mine.z + mine.w * mine.w), 1e-5f);
            }

            GroundUnit u = Spawn("p47", Far);
            Fly(2f);
            Assert.Less(Vector3.Angle(u.Flight.Forward, Quaternion.Euler(0f, u.Flight.Yaw, 0f) * Vector3.forward), 0.01f);
        }

        [Test]
        public void ShadowShape_IsTheSameAsWithUnitysRotations_OnSlopes()
        {
            AircraftCatalog.Entry e = catalog.ShadowOf(catalog.Find("b29"));
            var r = new System.Random(9);
            for (int i = 0; i < 500; i++)
            {
                Vector3 normal = new Vector3((float)(r.NextDouble() - 0.5), 1f, (float)(r.NextDouble() - 0.5)).normalized;
                if (i == 0) normal = Vector3.up;
                float yaw = (float)(r.NextDouble() * 720 - 360);
                Matrix4x4 m = AircraftShadows.Shape(e, new Vector3(3f, 1f, -2f), normal, yaw, 20f, 10f, 2.5f, 1f, 1f);
                Quaternion q = Quaternion.FromToRotation(Vector3.up, normal) * Quaternion.Euler(0f, yaw, 0f);
                Assert.Less(Vector3.Angle(m.GetColumn(0), q * Vector3.right), 0.1f, "across"); // float rounding: Unity's own result differs by up to ~0.03 degrees
                Assert.Less(Vector3.Angle(m.GetColumn(2), q * Vector3.forward), 0.1f, "along");
            }
        }

        [Test]
        public void AircraftView_CullsExactlyLikeCombatEffects_InBothCameraKinds()
        {
            var go = new GameObject("view test");
            try
            {
                Camera cam = go.AddComponent<Camera>();
                cam.pixelRect = new Rect(0, 0, 960, 540);
                CombatEffects.ViewOverride = cam;
                var r = new System.Random(3);
                foreach (bool ortho in new[] { false, true })
                {
                    cam.orthographic = ortho;
                    cam.orthographicSize = 12f;
                    cam.fieldOfView = 38f;
                    go.transform.SetPositionAndRotation(new Vector3(5f, 40f, -30f), Quaternion.Euler(50f, 20f, 0f));
                    AircraftView view = AircraftView.Now();
                    Assert.IsTrue(view.valid);
                    int agree = 0, shown = 0;
                    for (int i = 0; i < 4000; i++)
                    {
                        var p = new Vector3((float)(r.NextDouble() * 160 - 80), (float)(r.NextDouble() * 20), (float)(r.NextDouble() * 160 - 60));
                        float size = (float)(r.NextDouble() * 0.2);
                        bool expected = CombatEffects.IsWorthDrawing(p, size);
                        if (expected == view.IsWorthDrawing(p, size)) agree++;
                        if (expected) shown++;
                    }

                    Assert.Greater(shown, 150, "enough points in view");
                    Assert.GreaterOrEqual(agree, 3996, ortho ? "orthographic" : "perspective"); // only float rounding right on an edge may differ
                }
            }
            finally
            {
                CombatEffects.ViewOverride = null;
                Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void ShadowMaterial_RaisesCoverage_NeverAboveTheStrength()
        {
            Assert.AreEqual(1.6f, catalog.shadowMaterial.GetFloat("_Gain"), 1e-4f, "thin parts reach the full strength on detailed ground");
            Assert.AreEqual(1, catalog.shadowMaterial.shader.passCount, "one pass: no extra draw calls");
        }

        [Test]
        public void Circles_AreNotSynchronised()
        {
            var all = new List<GroundUnit>();
            for (int i = 0; i < 12; i++) all.Add(Spawn("p47", Far + new Vector3(i * 40f, 0f, 0f)));
            Fly(10f);
            Assert.Greater(all.Select(u => Mathf.Round(u.Flight.CircleRadius * 100f)).Distinct().Count(), 8);
            Assert.Greater(all.Select(u => Mathf.Round(u.Flight.Yaw / 10f)).Distinct().Count(), 6);
        }

        // ------------------------------------------------------------ attacks

        [TestCaseSource(nameof(Ids))]
        public void GroundAttack_RunsWithBombs_ByType_WithoutTouchingDamageOrCadence(string id)
        {
            GroundUnit u = Spawn(id, Far), target = Target(Far + new Vector3(0f, 0f, u_Range(id) * 0.7f), UnitDomain.Ground);
            UnitDefinition d = u.Definition;
            AircraftBombs bombs = AircraftVisuals.BombsOf(d);
            Assert.AreEqual(id == "ho229" ? AircraftBombs.Large : id == "me109" || id == "me262" ? AircraftBombs.None : AircraftBombs.Small, bombs, id);
            int carrying = 0;
            var shotsAt = new List<float>();
            float now = 0f;
            void Launched(CombatProjectile p)
            {
                if (p.Attacker != u || !p.CarriesDamage) return;
                carrying++;
                shotsAt.Add(now);
                Assert.AreEqual(bombs == AircraftBombs.None ? 0f : bombs == AircraftBombs.Large ? AircraftVisuals.LargeBombLength : AircraftVisuals.SmallBombLength, p.Profile.bombLength, id);
            }

            float closest = 99f, releaseDistance = 0f;
            void Impacted(CombatProjectile p)
            {
                if (p.Attacker == u && p.Profile.IsBomb) releaseDistance = Mathf.Max(releaseDistance, Flat(p.Origin, target.transform.position));
            }

            CombatProjectiles.Launched += Launched;
            CombatProjectiles.Impacted += Impacted;
            float seconds = d.reloadSeconds * 5f + 4f;
            try { Fly(seconds, () => { now += Dt; closest = Mathf.Min(closest, Flat(u.BodyPoint, target.BodyPoint)); Assert.AreEqual(0, AircraftEffects.GunLines, "no gun lines on the ground"); }); }
            finally { CombatProjectiles.Launched -= Launched; CombatProjectiles.Impacted -= Impacted; }

            Assert.Less(closest, 1f, "flies over its target");
            Assert.GreaterOrEqual(u.Flight.Runs, 3, "and comes back");
            Assert.AreEqual(u.Weapon.ShotsFired, carrying);
            for (int i = 1; i < shotsAt.Count; i++) Assert.AreEqual(d.reloadSeconds, shotsAt[i] - shotsAt[i - 1], 2f * Dt + 1e-3f, "the weapon's own cadence");
            Assert.AreEqual(1e7f - u.Weapon.ShotsLanded * d.firepower, target.Health.CurrentHealth, 8f, "one hit per attack, nothing from the other bombs");
            Assert.AreEqual(bombs == AircraftBombs.Small, u.Flight.VisualBombs > 0);
            if (bombs == AircraftBombs.Small) Assert.Greater(u.Flight.VisualBombs, 2 * (AircraftVisuals.StickBombs - 1), "several bombs per run");
            if (bombs != AircraftBombs.None) Assert.Less(releaseDistance, 3.5f, "released near the target");
            if (d.UsesLimitedAmmunition) Assert.AreEqual(UnitAmmunition.Capacity(u) - u.Weapon.ShotsFired, UnitAmmunition.Get(u), "one round per attack");
        }

        private float u_Range(string id) => catalog.Find(id).WeaponRangeUnity;

        [TestCaseSource(nameof(Ids))]
        public void AirToAir_TwoLines_FollowTheTarget_EndWithTheAttack(string id)
        {
            GroundUnit u = Spawn(id, Far);
            Fly(3f, () => Assert.AreEqual(0, AircraftEffects.GunLines));
            GroundUnit passive = Target(Far + new Vector3(60f, 0f, 0f), UnitDomain.Aircraft); // out of reach
            Fly(1f, () => Assert.AreEqual(0, AircraftEffects.GunLines));
            GroundUnit target = Target(Far + new Vector3(0f, 0f, u_Range(id) * 0.6f), UnitDomain.Aircraft);
            int steps = 0, lit = 0;
            Fly(u.Definition.reloadSeconds * 3f + 2f, () =>
            {
                steps++;
                Assert.AreEqual(u.Weapon.AttackActive ? 2 : 0, AircraftEffects.GunLines);
                if (!u.Flight.ShowsGunLines) { Assert.AreEqual(0, lit, "never interrupted"); return; }
                lit++;
                Assert.Less(Vector3.Distance(u.Flight.GunLineTarget, target.BodyPoint), 0.5f);
            });
            Assert.Greater(lit, steps / 2);
            Assert.AreEqual(0, u.Flight.VisualBombs, "no bombs in the air");
            Assert.AreEqual(1e7f - u.Weapon.ShotsLanded * u.Definition.firepowerVsAircraft, target.Health.CurrentHealth, 8f);
            target.Health.TakeDamage(1e9f, null);
            UnitSystemDriver.Tick(Dt);
            Assert.AreEqual(0, AircraftEffects.GunLines, "gone at once");
            Assert.IsTrue(passive.IsAlive);
        }

        [Test]
        public void Ho229_SeeThrough_SolidWhileAttacking_SmoothBothWays_OthersAlwaysSolid()
        {
            foreach (UnitDomain domain in new[] { UnitDomain.Ground, UnitDomain.Aircraft })
            {
                GroundUnit u = Spawn("ho229", Far);
                MeshRenderer r = u.Flight.Body.GetComponent<MeshRenderer>();
                Material solid = r.sharedMaterial;
                Fly(2f);
                Assert.AreEqual(AircraftFlight.CloakedOpacity, u.Flight.Opacity, 1e-3f);
                Assert.AreSame(catalog.cloakedMaterial, r.sharedMaterial);
                Assert.IsTrue(r.enabled && !r.forceRenderingOff);
                GroundUnit target = Target(Far + new Vector3(0f, 0f, 5f), domain);
                float last = u.Flight.Opacity, biggest = 0f, since = 0f;
                bool attacked = false;
                Fly(12f, () =>
                {
                    biggest = Mathf.Max(biggest, Mathf.Abs(u.Flight.Opacity - last));
                    last = u.Flight.Opacity;
                    since = u.Weapon.ShotsFired > 0 ? since + Dt : 0f;
                    if (since > AircraftFlight.RevealSeconds + 2f * Dt) { attacked = true; Assert.AreEqual(1f, u.Flight.Opacity, "solid for the whole attack"); Assert.AreSame(solid, r.sharedMaterial); }
                });
                Assert.IsTrue(attacked);
                target.Health.TakeDamage(1e9f, null);
                Fly(3f, () => { biggest = Mathf.Max(biggest, Mathf.Abs(u.Flight.Opacity - last)); last = u.Flight.Opacity; });
                Assert.AreEqual(AircraftFlight.CloakedOpacity, u.Flight.Opacity, 1e-3f);
                Assert.Less(biggest, 0.06f, "no jump");
                Object.DestroyImmediate(u.gameObject);
                UnitRegistry.PruneDestroyed();
            }

            foreach (string id in Ids.Where(i => i != "ho229")) Assert.AreEqual(1f, Spawn(id, Far + new Vector3(900f, 0f, 0f)).Flight.Opacity);
        }

        [Test]
        public void ManyAttackers_EachItsOwn_NoneMergedOrHidden()
        {
            GroundUnit ground = Target(Far, UnitDomain.Ground);
            var all = new List<GroundUnit>();
            for (int i = 0; i < 40; i++) all.Add(Spawn(i % 2 == 0 ? "il2" : "p47", Far + Quaternion.Euler(0f, i * 9f, 0f) * Vector3.forward * (3f + i % 4)));
            Fly(8f);
            Assert.IsTrue(all.All(u => u.Weapon.ShotsFired > 1 && u.Flight.VisualBombs > 0), "everyone attacks");
            Assert.AreEqual(40, all.Select(u => u.Flight.Body).Distinct().Count());
            Assert.IsTrue(all.All(u => u.Flight.Body.GetComponent<MeshRenderer>().enabled && u.Flight.Body.localScale.x > 0f));
            Assert.Greater(all.Select(u => Mathf.Round(u.Flight.Yaw / 5f)).Distinct().Count(), 20, "different headings");
            Assert.Greater(all.Select(u => Vector3Int.RoundToInt(u.BodyPoint * 4f)).Distinct().Count(), 34, "different places");
            Assert.AreEqual(1e7f - all.Sum(u => u.Weapon.ShotsLanded * u.Definition.firepower), ground.Health.CurrentHealth, 64f);
        }

        // ------------------------------------------------------------ the drawing rate never matters

        [Test]
        public void SkippedSteps_DoNotChangeTheFight()
        {
            (int, float, double) Fight(int every)
            {
                Reset();
                GroundUnit u = Spawn("il2", Far), t = Target(Far + new Vector3(0f, 0f, 5f), UnitDomain.Ground);
                for (int i = 0; i < 500; i++)
                {
                    u.Tick(Dt);
                    u.Flight.Tick(Dt, every);
                    CombatProjectiles.Tick(Dt);
                }

                var result = (u.Weapon.ShotsFired, t.Health.CurrentHealth, u.Flight.FuelUsed);
                Object.DestroyImmediate(u.gameObject);
                Object.DestroyImmediate(t.gameObject);
                UnitRegistry.PruneDestroyed();
                return result;
            }

            Assert.AreEqual(Fight(1).Item1, Fight(6).Item1);
        }

        // ------------------------------------------------------------ production and staging

        private BaseAircraftProduction Produce(BaseController b, int n, string id = "p47")
        {
            Grant(ResourceType.Iron, 100000000);
            Grant(ResourceType.Aluminium, 100000000);
            Grant(ResourceType.Military, 100000);
            for (int i = 0; i < n; i++) Assert.AreEqual(UnitProductionResult.Started, BaseAircraftProduction.TryStart(b, catalog.Find(id)));
            return BaseAircraftProduction.Of(b);
        }

        [Test]
        public void Finished_RollsOut_TakesOff_FliesToTheFront_Circles_WithoutFuel()
        {
            BaseController air = NewBase("Air");
            Produce(air, 1).Tick(1000.0);
            GroundUnit u = UnitRegistry.All.Single();
            Vector3 start = u.BodyPoint;
            float ground = u.transform.position.y - u.Mover.Altitude;
            Assert.Less(Flat(start, u.transform.position), 0.01f);
            Assert.Less(start.y - ground, 0.5f, "on the hangar floor, not in the air");
            Assert.AreEqual(AircraftFlightMode.TakingOff, u.Flight.Mode);
            Vector3 last = start;
            bool left = false;
            Fly(AircraftFlight.RollSeconds - 0.1f, () =>
            {
                Assert.AreEqual(start.y, u.BodyPoint.y, 0.02f, "rolls on the ground");
                Assert.Less(Vector3.Distance(last, u.BodyPoint) / Dt, 3f);
                last = u.BodyPoint;
            });
            Assert.Greater(Flat(start, u.BodyPoint), 1f, "out of the hangar");
            Fly(15f, () =>
            {
                Assert.Less(Vector3.Distance(last, u.BodyPoint) / Dt, u.Definition.SpeedUnity * 2f, "no jump to its place");
                last = u.BodyPoint;
                left |= u.BodyPoint.y - ground > 2f;
            });
            Assert.IsTrue(left);
            Assert.AreEqual(UnitState.Ready, u.State);
            Assert.AreEqual(AircraftFlightMode.Circling, u.Flight.Mode);
            BaseFoundation foundation = air.GetComponent<BaseFoundation>();
            Vector3 front = air.transform.TransformDirection(foundation != null && foundation.FrontLocal.sqrMagnitude > 0f ? foundation.FrontLocal : Vector3.forward);
            Assert.Greater(Vector3.Dot(u.transform.position - air.transform.position, front.normalized), GroundNavigation.BaseFootprintRadius(air), "in front of the base");
            Assert.Less(Flat(u.BodyPoint, u.transform.position), 5f);
            Assert.AreEqual(0.0, AircraftFuel.TotalUsed, "the departure is not a journey");
            Assert.IsTrue(u.CommandMove(u.transform.position + Vector3.right * 10f));
            Fly(1f);
            Assert.Greater(AircraftFuel.TotalUsed, 0.0, "an order is");
        }

        [Test]
        public void ThirtyAircraft_ThirtyPlaces_NobodyIsMoved_FreedPlacesAreUsedAgain()
        {
            BaseController air = NewBase("Air");
            BaseAircraftProduction line = Produce(air, 31);
            var places = new List<Vector3>();
            for (int i = 0; i < 30; i++)
            {
                line.Tick(100.0);
                Fly(3f);
                GroundUnit newest = UnitRegistry.All.OrderBy(u => u.Serial).Last();
                places.Add(newest.Mover.Destination);
            }

            Fly(15f);
            List<GroundUnit> all = UnitRegistry.All.OrderBy(u => u.Serial).ToList();
            Assert.AreEqual(30, all.Count);
            for (int i = 0; i < 30; i++)
            {
                Assert.Less(Flat(all[i].transform.position, places[i]), 0.15f, $"{i} is where it was first sent");
                for (int k = 0; k < i; k++) Assert.GreaterOrEqual(Flat(places[i], places[k]), BaseAircraftProduction.StagingClearance, $"{i} / {k}");
            }

            Assert.Less(places.Max(p => Flat(p, air.transform.position)), 40f, "still near the base");
            Fly(3f, () =>
            {
                int close = 0;
                for (int i = 0; i < 30; i++) for (int k = 0; k < i; k++) if (Vector3.Distance(all[i].BodyPoint, all[k].BodyPoint) < 0.35f) close++;
                Assert.LessOrEqual(close, 3, "no pile");
            });
            Vector3 freed = places[0];
            Object.DestroyImmediate(all[0].gameObject);
            UnitRegistry.PruneDestroyed();
            line.Tick(100.0);
            Assert.Less(Flat(UnitRegistry.All.OrderBy(u => u.Serial).Last().Mover.Destination, freed), 0.01f);
        }

        [Test]
        public void SeveralFinishedAtOnce_LeaveOneAfterTheOther()
        {
            BaseController air = NewBase("Air");
            Assert.AreEqual(4, Produce(air, 4).Tick(400.0));
            List<GroundUnit> all = UnitRegistry.All.OrderBy(u => u.Serial).ToList();
            Fly(1.1f);
            Assert.Greater(all[0].Flight.Speed, 0.5f);
            Assert.AreEqual(0f, all[1].Flight.Speed);
            Fly(20f);
            Assert.IsTrue(all.All(u => u.State == UnitState.Ready));
            for (int i = 0; i < 4; i++) for (int k = 0; k < i; k++) Assert.Greater(Flat(all[i].transform.position, all[k].transform.position), 2.6f);
        }

        // ------------------------------------------------------------ assets

        [Test]
        public void StandIns_KnowEveryAircraft_AndAreLighter()
        {
            var c = Resources.Load<StandInCatalogue>(StandInCatalogue.ResourcePath);
            foreach (AircraftCatalog.Entry a in catalog.entries)
            {
                Mesh m = a.definition.prefab.GetComponentInChildren<MeshFilter>().sharedMesh;
                StandInCatalogue.Entry e = c.entries.SingleOrDefault(x => x.source == m);
                Assert.IsNotNull(e, a.definition.displayName);
                Assert.LessOrEqual(e.lod2Triangles, e.sourceTriangles / 2);
                Assert.LessOrEqual(e.lod3Triangles, 450);
                Assert.AreEqual(m.bounds, e.lod2.bounds);
            }
        }
    }
}
