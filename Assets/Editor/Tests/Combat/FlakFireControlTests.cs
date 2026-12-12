using System.Collections.Generic;
using System.Linq;
using Ironveil.Units.Tests;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Ironveil.Combat.Tests
{
    /// <summary>
    /// Flak firing (2026-12-11), edit mode - automated verification only, NOT live gameplay. Real Tank Foundation
    /// prefab and Flak complements (EnemyBaseSetup), real rigs, real troops, real projectiles and damage. Flat ground
    /// (no terrain) except where GroundNavigation.TestWorld is set for the terrain line-of-sight checks.
    /// </summary>
    public class FlakFireControlTests : UnitTestFixture
    {
        private const string Pz35tPath = "Assets/Data/Units/WW2/Light Tanks/Panzerkampfwagen 35t.asset";
        private const string PanzerIVPath = "Assets/Data/Units/WW2/Multipurpose Tanks/Panzer IV.asset";
        private const float Dt = 0.02f;

        private UnitDefinition pz35t, panzer4;
        private int serial;
        private readonly List<CombatProjectile> launched = new List<CombatProjectile>();
        private readonly List<(Vector3 origin, GroundUnit target, float damage, float time)> shots = new List<(Vector3, GroundUnit, float, float)>();
        private float clock;

        [SetUp]
        public void SetUpFlakFire()
        {
            pz35t = AssetDatabase.LoadAssetAtPath<UnitDefinition>(Pz35tPath);
            panzer4 = AssetDatabase.LoadAssetAtPath<UnitDefinition>(PanzerIVPath);
            Assert.IsNotNull(pz35t);
            Assert.IsNotNull(panzer4);
            UnitSelectionController.AutoInput = false;
            FlakFireControl.Enabled = true;
            FlakFireControl.Clear();
            CombatProjectiles.Clear();
            CombatReveal.Clear();
            CombatRemains.Clear();
            GroupMovement.Clear();
            GroupBaseAttack.Clear();
            GroupReform.Clear();
            clock = 0f;
            shots.Clear();
            CombatProjectiles.Launched += OnLaunched;
        }

        [TearDown]
        public void TearDownFlakFire()
        {
            CombatProjectiles.Launched -= OnLaunched;
            GroundNavigation.TestWorld = null;
            FlakFireControl.Clear();
            CombatProjectiles.Clear();
            CombatReveal.Clear();
            CombatRemains.Clear();
            GroupMovement.Clear();
            GroupBaseAttack.Clear();
            GroupReform.Clear();
            UnitSelectionController.AutoInput = true;
            foreach (BaseSpawner s in Object.FindObjectsByType<BaseSpawner>(FindObjectsInactive.Include))
                if (s.gameObject.name == "Test Map Spawner") Object.DestroyImmediate(s.gameObject);
        }

        private void OnLaunched(CombatProjectile p)
        {
            if (p.Attacker == null && p.TargetUnit != null && p.CarriesDamage) shots.Add((p.Origin, p.TargetUnit, p.Damage, clock));
        }

        // ------------------------------------------------------------------ helpers

        private BaseController EnemyBase(int flaks, int level, string owner = BaseController.NpcEnemyOwnerId)
        {
            var spawner = new GameObject("Test Map Spawner");
            spawner.AddComponent<BaseSpawner>();
            created.Add(spawner);
            GameObject root = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(FoundationDir + "Tank Foundation.prefab"));
            root.name = "GeneratedBase_Tank_001";
            root.transform.SetParent(spawner.transform, false);
            root.transform.position = Vector3.zero;
            root.transform.localScale = Vector3.one * 6.5f;
            BaseController c = root.AddComponent<BaseController>();
            c.InitializeIdentity("BASE_TANK_" + (++serial).ToString("000"), "Tank Base");
            Assert.AreEqual(BaseConstruction.InitResult.Initialised, BaseConstruction.InitialiseBase(c, settings, null, out string e), e);
            if (owner != BaseController.NeutralOwnerId)
                Assert.IsTrue(EnemyBaseSetup.MakeEnemyBase(c, owner, new EnemyBaseFlakProfile(flaks, level), out e), e);
            BaseCombatState.For(c);
            GroundNavigation.InvalidateObstacles();
            return c;
        }

        private GroundUnit Spawn(UnitDefinition d, Vector3 p, string owner = BaseController.PlayerOwnerId)
        {
            Vector3 face = -p; face.y = 0f;
            GameObject go = Object.Instantiate(d.prefab, p, Quaternion.LookRotation(face.sqrMagnitude > 0f ? face : Vector3.forward));
            created.Add(go);
            GroundUnit u = go.GetComponent<GroundUnit>();
            u.Initialize(d, owner);
            u.Weapon.enabled = false; // the troop never shoots back unless a test says so
            return u;
        }

        private static Vector3 At(float distance, float deg) => Quaternion.Euler(0f, deg, 0f) * Vector3.forward * distance;

        private void Run(float seconds) { for (float t = 0f; t < seconds; t += Dt) { clock += Dt; UnitSystemDriver.Tick(Dt); } }

        private FlakFireControl.BaseFire Fire(BaseController b) => FlakFireControl.For(BaseCombatState.For(b));

        // ------------------------------------------------------------------ spec and bands

        [Test]
        public void Spec_ApprovedInitialValues_AndApprovedBandsUnchanged()
        {
            float[] expected = { 20f, 30f, 30f, 200f };
            for (int l = 1; l <= 4; l++)
            {
                Assert.IsTrue(FlakWeaponSpec.TryGetDamage(l, out float d));
                Assert.AreEqual(expected[l - 1], d, $"L{l} damage per shot");
                Assert.AreEqual(0.5f, FlakWeaponSpec.ReloadFor(l), $"L{l} reload");
                FlakRangeBand band = FlakLevelRanges.GetRangeUnity(l);
                Assert.AreEqual(6f + 2f * l, band.Minimum, 1e-4f, $"L{l} band minimum");
                Assert.AreEqual(8f + 2f * l, band.Maximum, 1e-4f, $"L{l} band maximum");
            }

            Assert.IsFalse(FlakWeaponSpec.TryGetDamage(0, out _));
            Assert.IsFalse(FlakWeaponSpec.TryGetDamage(5, out _));
            Assert.AreEqual(40f, FlakWeaponSpec.ProjectileSpeed);
            Assert.AreEqual(120f, FlakWeaponRig.TraverseDegreesPerSecond);
            Assert.AreEqual(60f, FlakWeaponRig.ElevationDegreesPerSecond);
            Assert.AreEqual(0.5f, FlakWeaponSpec.AimToleranceDegrees);
            Assert.AreEqual(0.25f, FlakWeaponSpec.ScanSeconds);
        }

        // ------------------------------------------------------------------ detection, aim, projectile, damage, death

        [Test]
        public void L1_InBand_Aims_Fires_ProjectileTravels_DamageOnImpact_Kills_ExplosionAndAsh()
        {
            BaseController b = EnemyBase(2, 1);
            GroundUnit t = Spawn(pz35t, At(9f, 30f));
            Vector3 at = t.transform.position;
            Assert.IsTrue(BaseConstruction.GetDefence(b).CanEngage(t.AimPoint), "inside the L1 band 8-10");
            int remains0 = CombatRemains.Created, booms0 = CombatEffects.Destructions;

            // Until the first shell lands the troop is untouched; every hit removes exactly 20.
            float firstImpact = -1f;
            for (float s = 0f; s < 6f && firstImpact < 0f; s += Dt)
            {
                Run(Dt);
                if (t.Health.CurrentHealth < 100f) firstImpact = clock;
            }

            Assert.Greater(shots.Count, 0, "the Flaks fired");
            Assert.IsTrue(CombatReveal.IsRevealing(b), "firing reveals the enemy base (existing rule)");
            float firstShot = shots[0].time;
            float flight = Vector3.Distance(shots[0].origin, t.AimPoint) / FlakWeaponSpec.ProjectileSpeed;
            Debug.Log($"[FlakFire] first shot {firstShot:0.00} s (aim from rest), first impact {firstImpact:0.00} s, flight {flight:0.00} s");
            Assert.GreaterOrEqual(firstImpact - firstShot, flight - 2f * Dt, "damage only on impact, after the flight time");
            Assert.AreEqual(0f, (100f - t.Health.CurrentHealth) % 20f, 1e-3f, "whole 20-damage hits");
            Assert.IsTrue(shots.All(s => s.damage == 20f), "L1 shell carries 20");

            for (float s = 0f; s < 10f && t != null && t.IsAlive; s += Dt) Run(Dt);
            Assert.IsTrue(t == null || !t.IsAlive, "destroyed by Flak fire alone (100 HP = 5 hits)");
            Assert.AreEqual(remains0 + 1, CombatRemains.Created, "ash remains");
            Assert.IsTrue(CombatRemains.TryGetNewest(out CombatRemains.Remains r));
            Assert.AreEqual(at.x, r.position.x, 0.05f);
            Assert.AreEqual(at.z, r.position.z, 0.05f);
            Assert.Greater(CombatEffects.Destructions, booms0, "explosion");
            int after = shots.Count;
            Run(2f);
            Assert.AreEqual(after, shots.Count, "nothing left to shoot: fire stops");
        }

        [Test]
        public void Aim_FirstShot_WaitsForTheTurret_120DegPerSecond_Within0_5Degrees()
        {
            BaseController b = EnemyBase(1, 1);
            Run(0.3f); // first scan: guns known, rig at rest
            FlakFireControl.Gun g = Fire(b).Guns.Single();
            g.rig.SolveAim(At(9f, 0f) + Vector3.up * 0.2f, out float yaw0, out _);
            // Put the troop on the far side of the turret's rest direction.
            float bestDeg = 0f, worst = 0f;
            for (int deg = 0; deg < 360; deg += 10)
            {
                g.rig.SolveAim(At(9f, deg) + Vector3.up * 0.2f, out float y, out _);
                if (Mathf.Abs(Mathf.DeltaAngle(g.rig.Yaw, y)) > worst) { worst = Mathf.Abs(Mathf.DeltaAngle(g.rig.Yaw, y)); bestDeg = deg; }
            }

            GroundUnit t = Spawn(panzer4, At(9f, bestDeg));
            float start = clock;
            for (float s = 0f; s < 5f && shots.Count == 0; s += Dt) Run(Dt);
            Assert.AreEqual(1, shots.Count);
            float waited = shots[0].time - start;
            Debug.Log($"[FlakFire] turret turned {worst:0} deg; first shot after {waited:0.00} s");
            Assert.GreaterOrEqual(waited, (worst - 0.5f) / 120f - 0.03f, "the shot waited for the 120 deg/s traverse");
            g.rig.SolveAim(t.AimPoint, out float ty, out float te);
            Assert.LessOrEqual(Mathf.Abs(Mathf.DeltaAngle(g.rig.Yaw, ty)), 0.5f, "aligned within 0.5 deg");
            Assert.LessOrEqual(Mathf.Abs(g.rig.Elevation - te), 0.5f);
        }

        [Test]
        public void Reload_HalfSecond_OneBarrelPerShot_L1AlternatesTwo_L4CyclesThree()
        {
            foreach (int level in new[] { 1, 4 })
            {
                shots.Clear();
                BaseController b = EnemyBase(1, level);
                FlakRangeBand band = FlakLevelRanges.GetRangeUnity(level);
                GroundUnit t = Spawn(AssetDatabase.LoadAssetAtPath<UnitDefinition>("Assets/Data/Units/WW2/Super Heavy Tanks/Panzer VIII Maus.asset"), At((band.Minimum + band.Maximum) / 2f, 60f));
                Run(6f);
                Assert.Greater(shots.Count, 6, $"L{level}: fired repeatedly");
                for (int i = 1; i < shots.Count; i++)
                    Assert.GreaterOrEqual(shots[i].time - shots[i - 1].time, 0.5f - 1e-3f, $"L{level}: 0.5 s reload");
                Assert.Less(shots[shots.Count - 1].time - shots[1].time, (shots.Count - 2) * 0.5f + 0.1f, $"L{level}: fires every 0.5 s while aligned");
                int barrels = level == 4 ? 3 : 2;
                FlakFireControl.Gun g = Fire(b).Guns.Single();
                Assert.AreEqual(barrels, g.rig.MuzzleCount);
                var distinct = new List<Vector3>();
                foreach (var s in shots.Skip(1).Take(barrels)) Assert.IsFalse(distinct.Any(d => Vector3.Distance(d, s.origin) < 1e-3f), "a different barrel each shot");
                for (int i = 1 + barrels; i < shots.Count; i++)
                    Assert.Less(Vector3.Distance(shots[i].origin, shots[i - barrels].origin), 0.02f, $"L{level}: barrels in turn ({barrels})");
                foreach (var s in shots) Assert.IsTrue(FlakWeaponSpec.TryGetDamage(level, out float d) && s.damage == d);
                Object.DestroyImmediate(t.gameObject);
                FlakFireControl.Clear();
                CombatProjectiles.Clear();
                foreach (BaseSpawner sp in Object.FindObjectsByType<BaseSpawner>(FindObjectsInactive.Include))
                    if (sp.gameObject.name == "Test Map Spawner") Object.DestroyImmediate(sp.gameObject);
            }
        }

        // ------------------------------------------------------------------ band, hostility, domain

        [Test]
        public void BlindSpot_InsideMinimum_AndBeyondMaximum_NeverFired()
        {
            EnemyBase(2, 1);
            GroundUnit inside = Spawn(pz35t, At(6f, 0f)); // inside the 8 minimum: the approved blind spot
            GroundUnit beyond = Spawn(pz35t, At(11.5f, 180f)); // beyond the 10 maximum
            Run(4f);
            Assert.AreEqual(0, shots.Count, "nothing outside the band is ever fired at");
            Assert.AreEqual(100f, inside.Health.CurrentHealth);
            Assert.AreEqual(100f, beyond.Health.CurrentHealth);
        }

        [Test]
        public void Hostility_NeutralBase_FriendlyTroops_AndNonGroundDomains_NeverFired()
        {
            EnemyBase(0, 1, BaseController.NeutralOwnerId);
            Spawn(pz35t, At(9f, 0f));
            Run(2f);
            Assert.AreEqual(0, shots.Count, "a neutral base never fires");

            BaseController npc = EnemyBase(2, 1);
            npc.transform.position = new Vector3(200f, 0f, 0f);
            GroundUnit own = Spawn(pz35t, new Vector3(200f, 0f, 9f), BaseController.NpcEnemyOwnerId);
            UnitDefinition naval = Object.Instantiate(pz35t);
            naval.domain = UnitDomain.Naval;
            created.Add(naval);
            GroundUnit boat = Spawn(naval, new Vector3(200f, 0f, -9f));
            Run(3f);
            Assert.AreEqual(0, shots.Count, "its own troops and a non-ground target are never fired at");
            Assert.AreEqual(100f, own.Health.CurrentHealth);
            Assert.AreEqual(100f, boat.Health.CurrentHealth);

            Spawn(pz35t, new Vector3(203f, 0f, 8.5f)); // 9.0 from the base centre: inside the L1 band 8-10
            Run(3f);
            Assert.Greater(shots.Count, 0, "a hostile ground troop at the same place is fired at");
        }

        // ------------------------------------------------------------------ priority, retention, overkill

        [Test]
        public void Priority_AttackerOfThisBase_BeforeANearerTroop_AndRetentionKeepsTheTarget()
        {
            BaseController b = EnemyBase(2, 1);
            // Both inside the L1 band 8-10: the attacker farther out, the other nearer.
            GroundUnit attacker = Spawn(AssetDatabase.LoadAssetAtPath<UnitDefinition>("Assets/Data/Units/WW2/Super Heavy Tanks/Panzer VIII Maus.asset"), At(9.7f, 90f));
            GroundUnit nearer = Spawn(AssetDatabase.LoadAssetAtPath<UnitDefinition>("Assets/Data/Units/WW2/Super Heavy Tanks/Panzer VIII Maus.asset"), At(8.4f, 78f));
            Run(0.02f); // the base is known to the fire control
            BaseCombatState.For(b).Flaks[0].TakeDamage(1f, attacker); // the farther troop damaged a Flak of this base
            Run(0.6f);
            foreach (FlakFireControl.Gun g in Fire(b).Guns) Assert.AreSame(attacker, g.target, "the attacker of this base first");

            // Retention: a new, nearer non-attacker never steals a held target.
            GroundUnit newcomer = Spawn(AssetDatabase.LoadAssetAtPath<UnitDefinition>("Assets/Data/Units/WW2/Super Heavy Tanks/Panzer VIII Maus.asset"), At(8.2f, 102f));
            Run(1f);
            foreach (FlakFireControl.Gun g in Fire(b).Guns) Assert.AreSame(attacker, g.target, "held until death, band exit or line-of-sight loss");
            Assert.IsTrue(shots.All(s => s.target == attacker));
        }

        [Test]
        public void Overkill_ProjectedHealth_OneL4ShellPerLightTroop_ReleaseOnlyWithAnotherTarget_ElseHoldFire()
        {
            BaseController b = EnemyBase(28, 4);
            var troops = Enumerable.Range(0, 3).Select(i => Spawn(pz35t, At(15f, 40f + i * 2f))).ToList();
            Run(4f);
            Assert.IsTrue(troops.All(t => t == null || !t.IsAlive), "three 100-HP troops vs 28 L4 Flaks (200 per shell)");
            foreach (GroundUnit t in troops)
                Assert.AreEqual(1, shots.Count(s => s.target == t), "exactly one 200 shell per 100-HP troop: no shell wasted in flight");

            // One troop alone: once a shell is in flight that kills it, nobody fires again (hold fire).
            shots.Clear();
            GroundUnit last = Spawn(pz35t, At(15f, 200f));
            Run(3f);
            Assert.AreEqual(1, shots.Count, "hold fire on a doomed troop when there is no other target");
            Assert.IsTrue(last == null || !last.IsAlive);
            Debug.Log($"[FlakFire] overkill check: launched {FlakFireControl.DamageLaunched:0}, applied {FlakFireControl.DamageApplied:0}");
        }

        // ------------------------------------------------------------------ line of sight

        [Test]
        public void LineOfSight_Buildings_BlockPerFlak_FlaksNeverBlock()
        {
            BaseController b = EnemyBase(28, 1);
            Run(0.3f);
            FlakFireControl.BaseFire fire = Fire(b);
            Assert.Greater(fire.BuildingBoxes.Count, 0, "the base's buildings are line-of-sight boxes");
            Assert.IsFalse(fire.BuildingBoxes.Any(r => r.GetComponentInParent<BuildingInstance>().Type == BuildingType.Flak), "Flaks never block");

            // Find a band point that some Flaks cannot see past the buildings while others can.
            Vector3 spot = Vector3.zero;
            List<FlakFireControl.Gun> blocked = null, clear = null;
            for (int deg = 0; deg < 360 && blocked == null; deg += 3)
            {
                Vector3 p = At(9f, deg) + Vector3.up * 0.2f;
                var bl = fire.Guns.Where(g => FlakFireControl.BuildingBlocks(g.rig.Muzzle(0).position, p, fire.BuildingBoxes)).ToList();
                if (bl.Count > 0 && bl.Count < fire.Guns.Count) { spot = At(9f, deg); blocked = bl; clear = fire.Guns.Except(bl).ToList(); }
            }

            Assert.IsNotNull(blocked, "some Flak has its view blocked by a building somewhere on the band");
            Debug.Log($"[FlakFire] building LOS: {blocked.Count} of {fire.Guns.Count} Flaks blocked at {spot}");
            GroundUnit t = Spawn(AssetDatabase.LoadAssetAtPath<UnitDefinition>("Assets/Data/Units/WW2/Super Heavy Tanks/Panzer VIII Maus.asset"), spot);
            Run(2f);
            foreach (FlakFireControl.Gun g in blocked)
                if (!fire.HasLineOfSight(g, t)) Assert.AreEqual(0, g.shots, "a blocked Flak never fires through a building");
            Assert.Greater(clear.Sum(g => g.shots), 0, "Flaks with a clear view fire");
        }

        [Test]
        public void LineOfSight_Terrain_RidgeBlocks_FlatGroundDoesNot()
        {
            Vector3 from = new Vector3(0f, 1f, 0f), to = new Vector3(10f, 0.2f, 0f);
            GroundNavigation.TestWorld = new GroundNavigation.TestWorldOverride { height = 2f, bounds = new Rect(4f, -1f, 2f, 2f) };
            Assert.IsTrue(FlakFireControl.TerrainBlocks(from, to), "a ridge above the line blocks");
            GroundNavigation.TestWorld = new GroundNavigation.TestWorldOverride { height = 0.3f, bounds = new Rect(4f, -1f, 2f, 2f) };
            Assert.IsFalse(FlakFireControl.TerrainBlocks(from, to), "ground below the line does not");
            GroundNavigation.TestWorld = null;
            Assert.IsFalse(FlakFireControl.TerrainBlocks(from, to), "no terrain: clear");

            // In the game loop: a ridge between the base and the troop stops the fire.
            BaseController b = EnemyBase(2, 1);
            GroundUnit t = Spawn(pz35t, At(9f, 90f));
            // The ridge stands BETWEEN the base and the troop (x 5-7.5; the troop at x 9, the Flaks within 3.45 of the centre).
            GroundNavigation.TestWorld = new GroundNavigation.TestWorldOverride { height = 3f, bounds = new Rect(5f, -30f, 2.5f, 60f) };
            Run(3f);
            Assert.AreEqual(0, shots.Count, "terrain blocks line of sight");
            GroundNavigation.TestWorld = null;
            Run(3f);
            Assert.Greater(shots.Count, 0, "clear once the ridge is gone");
        }

        // ------------------------------------------------------------------ destroyed Flak

        [Test]
        public void DestroyedFlak_StopsFiring_ExplosionAndAsh_TheOtherKeepsFiring()
        {
            BaseController b = EnemyBase(2, 1);
            GroundUnit t = Spawn(AssetDatabase.LoadAssetAtPath<UnitDefinition>("Assets/Data/Units/WW2/Super Heavy Tanks/Panzer VIII Maus.asset"), At(9f, 0f));
            Run(2f);
            FlakFireControl.BaseFire fire = Fire(b);
            FlakFireControl.Gun dead = fire.Guns[0], alive = fire.Guns[1];
            int remains0 = CombatRemains.Created;
            dead.flak.TakeDamage(dead.flak.CurrentHitPoints + 1f, null);
            Assert.IsFalse(dead.flak.CanBeAttacked);
            Assert.AreEqual(remains0 + 1, CombatRemains.Created, "Flak destruction leaves ash (existing effect)");
            int deadShots = dead.shots, aliveShots = alive.shots;
            Run(3f);
            Assert.AreEqual(deadShots, dead.shots, "a destroyed Flak never fires");
            Assert.Greater(alive.shots, aliveShots, "the other Flak keeps firing");
        }

        // ------------------------------------------------------------------ strict band at launch (2026-12-11)

        /// <summary>Puts <paramref name="u"/> on the bearing <paramref name="deg"/> so its AIM POINT is exactly <paramref name="distance3D"/> from the base centre.</summary>
        private static void PlaceAimAt(GroundUnit u, BaseController b, float distance3D, float deg)
        {
            Vector3 dir = At(1f, deg);
            float flat = distance3D;
            for (int i = 0; i < 6; i++)
            {
                u.transform.position = b.transform.position + dir * flat;
                float d = FlakLevelRanges.Distance3D(b.transform.position, u.AimPoint);
                flat += distance3D - d;
            }
        }

        private readonly List<(float distance, int level)> launchDistances = new List<(float, int)>();

        private void RecordLaunchDistance(CombatProjectile p, BaseController b)
        {
            if (p.Attacker != null || p.TargetUnit == null) return;
            launchDistances.Add((FlakLevelRanges.Distance3D(b.transform.position, p.TargetPoint), BaseConstruction.GetDefence(b).FlakLevel));
        }

        [Test]
        public void StrictBand_StationaryTargets_AtExactBoundaries_AllFourLevels()
        {
            for (int level = 1; level <= 4; level++)
            {
                FlakRangeBand band = FlakLevelRanges.GetRangeUnity(level);
                foreach ((float d, bool inside) in new[] { (band.Minimum - 0.01f, false), (band.Minimum + 0.01f, true), (band.Maximum - 0.01f, true), (band.Maximum + 0.01f, false) })
                {
                    FlakFireControl.Clear();
                    CombatProjectiles.Clear();
                    shots.Clear();
                    BaseController b = EnemyBase(2, level);
                    Assert.AreEqual(level, BaseConstruction.GetDefence(b).FlakLevel);
                    GroundUnit u = Spawn(panzer4, At(d, 0f));
                    PlaceAimAt(u, b, d, 0f);
                    float actual = FlakLevelRanges.Distance3D(b.transform.position, u.AimPoint);
                    Run(3f);
                    string what = $"L{level} band {band.Minimum}-{band.Maximum}, target aim point at {actual:0.000}";
                    if (inside) Assert.Greater(shots.Count, 0, what + ": inside the band, fired");
                    else Assert.AreEqual(0, shots.Count, what + ": outside the band, never fired");
                    u.Remove();
                    foreach (BaseSpawner sp in Object.FindObjectsByType<BaseSpawner>(FindObjectsInactive.Include))
                        if (sp.gameObject.name == "Test Map Spawner") Object.DestroyImmediate(sp.gameObject);
                }
            }
        }

        [Test]
        public void StrictBand_MovingAndRapidlyCrossingTargets_NoLaunchOutsideTheBand_FireResumesInside_AllFourLevels()
        {
            int totalLaunches = 0, totalHeld = 0;
            for (int level = 1; level <= 4; level++)
            {
                FlakFireControl.Clear();
                CombatProjectiles.Clear();
                launchDistances.Clear();
                BaseController b = EnemyBase(2, level);
                FlakRangeBand band = FlakLevelRanges.GetRangeUnity(level);
                System.Action<CombatProjectile> rec = p => RecordLaunchDistance(p, b);
                CombatProjectiles.Launched += rec;
                try
                {
                    GroundUnit u = Spawn(panzer4, At(band.Maximum - 1f, 30f));
                    u.Health.Configure(u, 1e9f); // a target that lives through the whole sweep (test only)

                    // 1. Driving out across the MAXIMUM and back in (real movement at the troop's own speed).
                    PlaceAimAt(u, b, band.Maximum - 1f, 30f);
                    Run(1.5f);
                    int beforeOut = launchDistances.Count;
                    Assert.Greater(beforeOut, 0, $"L{level}: fires while inside");
                    Assert.IsTrue(u.CommandMove(b.transform.position + At(band.Maximum + 3f, 30f)));
                    Run(6f);
                    Assert.IsTrue(u.CommandMove(b.transform.position + At(band.Maximum - 1.5f, 30f)));
                    Run(6f);
                    int afterReturn = launchDistances.Count;

                    // 2. Driving in across the MINIMUM and back out.
                    PlaceAimAt(u, b, band.Minimum + 1f, 30f);
                    Run(1f);
                    Assert.IsTrue(u.CommandMove(b.transform.position + At(band.Minimum - 3f, 30f)));
                    Run(6f);
                    Assert.IsTrue(u.CommandMove(b.transform.position + At(band.Minimum + 1.5f, 30f)));
                    Run(6f);

                    // 3. Rapid crossing: the target jumps across each boundary every 0.06 s (faster than the 0.25 s scans).
                    foreach (float edge in new[] { band.Maximum, band.Minimum })
                    {
                        for (int k = 0; k < 60; k++)
                        {
                            PlaceAimAt(u, b, edge + ((k & 1) == 0 ? -0.05f : 0.05f), 30f);
                            Run(0.06f);
                        }
                    }

                    var outside = launchDistances.Where(x => x.distance < band.Minimum - 1e-4f || x.distance > band.Maximum + 1e-4f).ToList();
                    Debug.Log($"[StrictBand] L{level} band {band.Minimum}-{band.Maximum}: {launchDistances.Count} launches, distances {launchDistances.Min(x => x.distance):0.000}-{launchDistances.Max(x => x.distance):0.000}, held out of band {FlakFireControl.HeldOutOfBand}");
                    Assert.AreEqual(0, outside.Count, $"L{level}: launches outside the band at {string.Join(", ", outside.Select(x => x.distance.ToString("0.000")))}");
                    Assert.Greater(afterReturn, beforeOut, $"L{level}: firing resumed after the target came back inside");
                    Assert.Greater(FlakFireControl.HeldOutOfBand, 0, $"L{level}: ready shots were held at the boundary (the launch check was exercised)");
                    totalLaunches += launchDistances.Count;
                    totalHeld += FlakFireControl.HeldOutOfBand;
                    u.Remove();
                }
                finally
                {
                    CombatProjectiles.Launched -= rec;
                    foreach (BaseSpawner sp in Object.FindObjectsByType<BaseSpawner>(FindObjectsInactive.Include))
                        if (sp.gameObject.name == "Test Map Spawner") Object.DestroyImmediate(sp.gameObject);
                }
            }

            Debug.Log($"[StrictBand] all levels: {totalLaunches} launches, every one inside its band; {totalHeld} ready shots held at the boundary");
        }
    }
}
