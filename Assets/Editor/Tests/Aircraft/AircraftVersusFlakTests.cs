using System.Linq;

using Ironveil.Units.Tests;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Ironveil.Aircraft.Tests
{
    /// <summary>
    /// The approved aircraft against the current Flak values (2026-12-12 rebalance, unchanged): hits per Flak level, and one
    /// aircraft attacking a real NPC base until it is out of rounds, shot down or finished. The log is the balance report.
    /// </summary>
    public class AircraftVersusFlakTests : UnitTestFixture
    {
        private const float Dt = 0.05f;

        [SetUp]
        public void SetUpFlaks() { FlakFireControl.Clear(); UnitAmmunition.Clear(); }

        [TearDown]
        public void TearDownFlaks()
        {
            FlakFireControl.Clear();
            UnitAmmunition.Clear();
            AircraftGroups.Clear();
            foreach (GroundUnit u in Object.FindObjectsByType<GroundUnit>(FindObjectsInactive.Include)) Object.DestroyImmediate(u.gameObject);
        }

        [Test]
        public void FlakHealth_IsUnchanged()
        {
            var expected = new[] { 5400f, 6750f, 8100f, 9450f };
            for (int i = 0; i < 4; i++)
            {
                Assert.IsTrue(FlakHitPoints.TryGetMaxHitPoints(i + 1, out float hp));
                Assert.AreEqual(expected[i], hp);
            }
        }

        /// <summary>An NPC base with 2 Flaks of <paramref name="level"/>, set up as the game does.</summary>
        private BaseCombatState BaseAtLevel(int level)
        {
            var root = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(FoundationDir + "Tank Foundation.prefab"));
            created.Add(root);
            root.transform.localScale = Vector3.one * 6.5f;
            BaseController c = root.AddComponent<BaseController>();
            c.InitializeIdentity("BASE_TANK_001", "Tank Base");
            Assert.AreEqual(BaseConstruction.InitResult.Initialised, BaseConstruction.InitialiseBase(c, settings, null, out string e), e);
            Assert.IsTrue(EnemyBaseSetup.MakeEnemyBase(c, BaseController.NpcEnemyOwnerId, new EnemyBaseFlakProfile(2, level), out e), e);
            GroundNavigation.InvalidateObstacles();
            return BaseCombatState.For(c);
        }

        /// <summary>Real attack orders, shots, projectiles and Flak fire; every hit measured on the Flak it struck.</summary>
        [Test]
        public void EveryAircraft_HitsToDestroyAFlak_EveryLevel(
            [Values("ho229", "b29", "il2", "a20", "me109", "me262", "b7a", "typhoon", "p47", "p38")] string id, [Values(1, 2, 3, 4)] int level)
        {
            BaseCombatState state = BaseAtLevel(level);
            UnitDefinition d = AircraftCatalog.Load().Find(id);
            float hp = new[] { 5400f, 6750f, 8100f, 9450f }[level - 1];
            foreach (FlakHealth f in state.Flaks) Assert.AreEqual(hp, f.CurrentHitPoints, "Flak level " + level);
            GroundUnit plane = Object.Instantiate(d.prefab, new Vector3(0f, 0f, -30f), Quaternion.identity).GetComponent<GroundUnit>();
            plane.Initialize(d, BaseController.PlayerOwnerId);
            plane.Mover.SnapToGround();
            plane.Health.Configure(plane, 1e9f); // only to count hits: whether it survives is measured in the test below
            if (UnitAmmunition.HasCapacity(plane)) Assert.AreEqual(d.ammunitionCapacity, UnitAmmunition.Get(plane));
            Assert.IsTrue(plane.CommandAttackBase(state));
            int hits = 0;
            float left = state.Flaks.Sum(f => (float)f.CurrentHitPoints);
            for (float t = 0f; t < 600f && state.DestroyedFlaks == 0; t += Dt)
            {
                if (UnitAmmunition.HasCapacity(plane) && UnitAmmunition.Get(plane) == 0) UnitAmmunition.Set(plane, d.ammunitionCapacity);
                UnitSystemDriver.Tick(Dt);
                float now = state.Flaks.Sum(f => (float)f.CurrentHitPoints);
                if (now < left) { hits++; if (state.DestroyedFlaks == 0) Assert.AreEqual(d.firepowerVsBase, left - now, 0.5f, "damage per hit"); }
                left = now;
            }

            Assert.AreEqual(1, state.DestroyedFlaks, id);
            Assert.AreEqual(Mathf.CeilToInt(hp / d.firepowerVsBase), hits, id + " hits");
            if (id == "ho229") Assert.AreEqual(new[] { 1, 1, 2, 2 }[level - 1], hits);
            if (id == "b29") Assert.AreEqual(new[] { 3, 3, 4, 4 }[level - 1], hits);
            Debug.Log($"[Hits per Flak] {id} L{level}: {hits}");
        }

        [Test]
        public void SingleAircraft_AttacksANpcBase_UntilDecided([Values("ho229", "b29", "p47", "ground:panzer4", "ground:comet", "ground:wespe")] string id, [Values(1, 2, 3, 4)] int level)
        {
            BaseCombatState state = BaseAtLevel(level);
            bool control = id.StartsWith("ground:");
            UnitDefinition d = control ? UnitCatalog.Load().units.Single(u => u.unitId == id.Substring(7)) : AircraftCatalog.Load().Find(id);
            Assert.IsNotNull(d);
            GameObject go = Object.Instantiate(d.prefab, new Vector3(0f, 0f, -30f), Quaternion.identity);
            GroundUnit plane = go.GetComponent<GroundUnit>();
            plane.Initialize(d, BaseController.PlayerOwnerId);
            plane.Mover.SnapToGround();
            int total = state.TotalFlaks;
            Assert.AreEqual(level, state.Flaks[0].Level);
            int flakShots = FlakFireControl.Shots;
            float health = d.armour, t = 0f, firstShot = -1f;
            int shots = 0;
            float nearest = float.MaxValue;
            Assert.IsTrue(plane.CommandAttackBase(state));
            for (; t < 300f; t += Dt)
            {
                UnitSystemDriver.Tick(Dt);
                if (plane == null || !plane.IsAlive) { health = 0f; break; }
                health = plane.Health.CurrentHealth;
                if (plane.Weapon.ShotsFired > 0 && firstShot < 0f) firstShot = t;
                nearest = Mathf.Min(nearest, (plane.AimPoint - state.Controller.transform.position).magnitude);
                shots = plane.Weapon.ShotsFired;
                if (state.DestroyedFlaks == total || (UnitAmmunition.HasCapacity(plane) && UnitAmmunition.Get(plane) == 0 && CombatProjectiles.ActiveCount == 0)) break;
            }

            Debug.Log($"[Aircraft vs base] {d.displayName} against {total} Flaks L{level}: {state.DestroyedFlaks} destroyed with {shots} shots, " +
                      $"{t - firstShot:0.0} s after the first shot, health left {health:0}/{d.armour:0}; range vs base {d.EffectiveWeaponRangeSC}, " +
                      $"nearest to the base centre {nearest:0.0}, Flak ring {state.FlakRadius:0.0}, Flak shots {FlakFireControl.Shots - flakShots}");
            if (id != "ho229") return;
            Assert.AreEqual(d.armour, health, "nothing at the NPC base detects it");
            Assert.AreEqual(total, state.DestroyedFlaks, "one load is enough");
        }
    }
}
