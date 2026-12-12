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
    /// Combat Visuals Stages 1-2 (2026-12-09), edit mode:
    ///   Stage 1 - Flak HP percentages from the real FlakHealth (100% at full HP, immediate updates, hidden when destroyed
    ///             and for concealed enemy bases, all four Flak levels);
    ///   Stage 2 - projectiles: shots leave the actual barrel tip, travel to the locked target, apply the existing damage
    ///             exactly once on arrival, never damage another target, burst / salvo extra rounds are visual only,
    ///             artillery elevates and fires a ballistic arc, multi-barrel weapons use separate barrels, and
    ///             troop balance values are untouched.
    /// </summary>
    public class CombatVisualsTests : UnitTestFixture
    {
        private const string Root = "Assets/Data/Units/WW2/";
        private const float Dt = 0.05f;
        private const string Enemy = "ENEMY_TEST";

        private BuildingDefinition flakDef;
        private Camera cam;
        private FlakHpIndicators indicators;

        [SetUp]
        public void SetUpVisuals()
        {
            flakDef = settings.BuildingCatalog.Get(BuildingType.Flak);
            UnitSelectionController.AutoInput = false;
            GroupMovement.Clear();
            EnemyBaseConcealment.DebugRevealAll = false;
        }

        [TearDown]
        public void TearDownVisuals()
        {
            GroupMovement.Clear();
            UnitSelectionController.AutoInput = true;
            EnemyBaseConcealment.DebugRevealAll = false;
            foreach (BaseSpawner s in Object.FindObjectsByType<BaseSpawner>(FindObjectsInactive.Include))
                if (s.gameObject.name == "Test Map Spawner") Object.DestroyImmediate(s.gameObject);
        }

        // ------------------------------------------------------------------ helpers

        private static UnitDefinition Load(string relative)
        {
            var d = AssetDatabase.LoadAssetAtPath<UnitDefinition>(Root + relative);
            Assert.IsNotNull(d, relative);
            return d;
        }

        private GroundUnit Spawn(UnitDefinition d, string owner, Vector3 position, float yaw = 0f)
        {
            GameObject go = Object.Instantiate(d.prefab, position, Quaternion.Euler(0f, yaw, 0f));
            created.Add(go);
            GroundUnit u = go.GetComponent<GroundUnit>();
            u.Initialize(d, owner);
            return u;
        }

        private BaseController EnemyBase(Vector3 position, int flakLevel)
        {
            var spawner = new GameObject("Test Map Spawner");
            spawner.AddComponent<BaseSpawner>();
            created.Add(spawner);
            GameObject root = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(FoundationDir + "Tank Foundation.prefab"));
            root.name = "GeneratedBase_Tank_001";
            root.transform.SetParent(spawner.transform, false);
            root.transform.position = position;
            root.transform.localScale = Vector3.one * 6.5f;
            BaseController c = root.AddComponent<BaseController>();
            c.InitializeIdentity("BASE_TANK_V" + flakLevel, "Tank Base");
            Assert.AreEqual(BaseConstruction.InitResult.Initialised, BaseConstruction.InitialiseBase(c, settings, null, out string e), e);
            Assert.IsTrue(EnemyBaseSetup.MakeEnemyBase(c, BaseController.NpcEnemyOwnerId, new EnemyBaseFlakProfile(2, flakLevel), out e), e);
            GroundNavigation.InvalidateObstacles();
            return c;
        }

        private void LookAt(FlakHealth flak)
        {
            if (cam == null)
            {
                var go = new GameObject("Test HP Camera");
                created.Add(go);
                cam = go.AddComponent<Camera>();
                cam.fieldOfView = 50f;
            }

            Vector3 top = flak.TopPoint;
            cam.transform.position = top + new Vector3(0f, 2.5f, -3.5f);
            cam.transform.LookAt(top);
            if (indicators == null)
            {
                var host = new GameObject("Test Flak HP Indicators");
                created.Add(host);
                indicators = host.AddComponent<FlakHpIndicators>();
            }
        }

        private static void Run(float seconds)
        {
            for (float t = 0f; t < seconds; t += Dt) UnitSystemDriver.Tick(Dt);
        }

        private static Vector3 Outside(BaseCombatState s, FlakHealth flak, float distance)
        {
            Vector3 dir = flak.transform.position - s.transform.position;
            dir.y = 0f;
            Vector3 p = flak.transform.position + dir.normalized * distance;
            p.y = 0f;
            return p;
        }

        // ------------------------------------------------------------------ Stage 1: HP percentages

        [Test]
        public void HealthPercent_FullIs100_AnyDamageBelow100_AliveNeverZero()
        {
            Assert.AreEqual(100, FlakHealth.PercentOf(2_500_000f, 2_500_000f));
            Assert.AreEqual(99, FlakHealth.PercentOf(2_499_999f, 2_500_000f), "any damage shows below 100");
            Assert.AreEqual(50, FlakHealth.PercentOf(1_250_000f, 2_500_000f));
            Assert.AreEqual(1, FlakHealth.PercentOf(1f, 2_500_000f), "a surviving Flak never reads 0%");
            Assert.AreEqual(0, FlakHealth.PercentOf(0f, 2_500_000f));
            Assert.AreEqual(0, FlakHealth.PercentOf(10f, 0f), "unresolved HP");
        }

        [Test]
        public void HpIndicator_PlayerFlak_Shows100_UpdatesImmediately_HiddenWhenDestroyed()
        {
            BaseController b = NewBase("Tank");
            BaseCombatState s = BaseCombatState.For(b);
            Assert.GreaterOrEqual(s.Flaks.Count, 1, "the starting construction gives the base Flaks");
            FlakHealth flak = s.Flaks[0];
            LookAt(flak);

            indicators.Rebuild(cam);
            FlakHpIndicators.Entry e = indicators.Find(flak);
            Assert.IsNotNull(e, "the player's own Flak shows its HP");
            Assert.AreEqual("100%", e.Label);
            Assert.AreEqual(flak.HealthPercent, e.percent, "read from the Flak's own FlakHealth");

            flak.TakeDamage(flak.MaxHitPoints * 0.255f, null); // 74.5% left
            indicators.Rebuild(cam);
            Assert.AreEqual("74%", indicators.Find(flak).Label, "updated on the next frame");

            flak.TakeDamage(flak.CurrentHitPoints, null);
            Assert.IsTrue(flak.IsDestroyed);
            indicators.Rebuild(cam);
            Assert.IsNull(indicators.Find(flak), "a destroyed Flak shows no indicator");
            Assert.IsFalse(indicators.Visible.Any(v => v.flak == flak));
        }

        [Test]
        public void HpIndicator_ConcealedEnemyFlak_NotShown_RevealedShown()
        {
            BaseController b = EnemyBase(Vector3.zero, 1);
            EnemyBaseConcealment c = b.GetComponent<EnemyBaseConcealment>();
            Assert.IsNotNull(c);
            Assert.IsTrue(c.IsConcealed, "enemy bases start concealed");
            FlakHealth flak = BaseCombatState.For(b).Flaks[0];
            LookAt(flak);

            indicators.Rebuild(cam);
            Assert.IsNull(indicators.Find(flak), "a concealed enemy Flak never shows its HP");
            Assert.IsFalse(FlakHpIndicators.MayShow(flak));

            object source = new object();
            c.SetRevealed(source, true);
            indicators.Rebuild(cam);
            Assert.AreEqual("100%", indicators.Find(flak)?.Label, "a revealed enemy Flak shows its HP");

            c.SetRevealed(source, false);
            indicators.Rebuild(cam);
            Assert.IsNull(indicators.Find(flak), "concealed again: hidden again");
        }

        [Test]
        public void HpIndicator_AllFourFlakLevels()
        {
            for (int level = 1; level <= 4; level++)
            {
                BaseController b = EnemyBase(new Vector3(400f * level, 0f, 0f), level);
                b.GetComponent<EnemyBaseConcealment>().SetRevealed(this, true);
                FlakHealth flak = BaseCombatState.For(b).Flaks[0];
                Assert.AreEqual(level, flak.Level);
                Assert.IsTrue(FlakHitPoints.TryGetMaxHitPoints(level, out float max));
                Assert.AreEqual(max, flak.MaxHitPoints, "HP unchanged");
                LookAt(flak);
                indicators.Rebuild(cam);
                Assert.AreEqual("100%", indicators.Find(flak)?.Label, $"L{level} full");
                flak.TakeDamage(max * 0.095f, null); // 90.5%
                indicators.Rebuild(cam);
                Assert.AreEqual("90%", indicators.Find(flak)?.Label, $"L{level} damaged");
            }
        }

        [Test]
        public void HpIndicator_TooFarAway_NotShown()
        {
            BaseController b = NewBase("Tank");
            FlakHealth flak = BaseCombatState.For(b).Flaks[0];
            LookAt(flak);
            cam.transform.position = flak.TopPoint + new Vector3(0f, 1500f, -2000f);
            cam.transform.LookAt(flak.TopPoint);
            indicators.Rebuild(cam);
            Assert.IsNull(indicators.Find(flak), "a speck-sized Flak shows no label (no screen flood when zoomed out)");
        }

        [Test]
        public void HpIndicator_CloseUp_BaseCentreBehindTheCamera_FlakStillLabelled()
        {
            // A close-up camera between the base centre and one of its Flaks, looking outward at it: the Flak fills the view,
            // the base centre is BEHIND the camera. The per-base cull must not hide that Flak's label.
            BaseController b = NewBase("Tank");
            BaseCombatState s = BaseCombatState.For(b);
            FlakHealth flak = s.Flaks[0];
            LookAt(flak);
            Vector3 outward = flak.transform.position - b.transform.position;
            outward.y = 0f;
            outward.Normalize();
            cam.transform.position = flak.TopPoint - outward * 1.2f + Vector3.up * 0.6f;
            cam.transform.LookAt(flak.TopPoint);
            var rt = new RenderTexture(1280, 720, 16);
            cam.targetTexture = rt;
            try
            {
                Assert.Less(cam.WorldToViewportPoint(b.transform.position).z, 0f, "set-up: the base centre is behind the camera");
                Vector3 vp = cam.WorldToViewportPoint(flak.TopPoint);
                Assert.IsTrue(vp.z > 0f && vp.x > 0f && vp.x < 1f && vp.y > 0f && vp.y < 1f, "set-up: the Flak is on screen");
                indicators.Rebuild(cam);
                Assert.IsNotNull(indicators.Find(flak), "the on-screen Flak keeps its HP label");
                Assert.AreEqual("100%", indicators.Find(flak).Label);

                // A base wholly behind the camera (its Flak circle included) is still rejected cheaply.
                cam.transform.position = b.transform.position + outward * (s.FlakRadius + 30f) + Vector3.up * 2f;
                cam.transform.rotation = Quaternion.LookRotation(outward, Vector3.up);
                indicators.Rebuild(cam);
                Assert.IsNull(indicators.Find(flak), "a base behind the camera shows no labels");
            }
            finally
            {
                cam.targetTexture = null;
                rt.Release();
                Object.DestroyImmediate(rt);
            }
        }

        // ------------------------------------------------------------------ Stage 2: projectiles

        [Test]
        public void TankShot_LeavesMuzzle_TravelsToTarget_DamageOnceOnArrival()
        {
            UnitDefinition p4 = Load("Multipurpose Tanks/Panzer IV.asset");
            UnitDefinition tiger = Load("Heavy Tanks/Tiger I.asset");
            GroundUnit shooter = Spawn(p4, BaseController.PlayerOwnerId, Vector3.zero);
            GroundUnit target = Spawn(tiger, Enemy, new Vector3(0f, 0f, 6f), 180f);
            target.Weapon.enabled = false;
            float startHp = target.Health.CurrentHealth;

            CombatProjectile shot = null;
            float hpAtLaunch = -1f;
            int launched = 0, landed = 0;
            float appliedTotal = 0f;
            shooter.Weapon.ShotLaunched += (w, p) =>
            {
                launched++;
                if (shot != null) return;
                shot = p;
                hpAtLaunch = target.Health.CurrentHealth;
                Assert.Less(Vector3.Distance(p.Origin, shooter.Turret.Muzzle.position), 1e-4f, "leaves the barrel tip");
                Assert.AreSame(target, p.TargetUnit, "locked on the target fired at");
                Assert.IsTrue(p.CarriesDamage);
                Assert.AreEqual(w.LastShotFirepower, p.Damage, "the damage rolled at firing time");
                Assert.AreEqual(p.Origin, CombatEffects.LastMuzzleFlashPosition, "muzzle flash at the same barrel tip");
            };
            shooter.Weapon.Fired += (w, v, applied) => { landed++; appliedTotal += applied; Assert.AreSame(target, v); };

            float lastDistance = float.MaxValue;
            bool approached = true, sawFlight = false;
            for (float t = 0f; t < 8f; t += Dt)
            {
                UnitSystemDriver.Tick(Dt);
                if (shot != null && landed == 0 && !shot.Impacted)
                {
                    sawFlight = true;
                    Assert.AreEqual(hpAtLaunch, target.Health.CurrentHealth, "no damage while the shell is in flight");
                    float d = Vector3.Distance(shot.Position, target.AimPoint);
                    if (d > lastDistance + 1e-4f) approached = false;
                    lastDistance = d;
                }
            }

            Assert.IsNotNull(shot, "the tank fired");
            Assert.IsTrue(sawFlight, "the shell was seen in flight (not instant)");
            Assert.IsTrue(approached, "the shell closes on its target every step");
            shooter.Weapon.enabled = false;
            Run(2f); // let every shell in flight land
            Assert.AreEqual(launched, shooter.Weapon.ShotsFired);
            Assert.AreEqual(launched, landed, "every shot lands exactly once");
            Assert.AreEqual(startHp - target.Health.CurrentHealth, appliedTotal, 0.01f, "damage applied exactly once per shot");
            Assert.AreEqual(0, CombatProjectiles.Active.Count);
        }

        [Test]
        public void ShotAtFlak_ImpactsAtTheFlak_ExistingFirepowerVsBase()
        {
            UnitDefinition p4 = Load("Multipurpose Tanks/Panzer IV.asset");
            BaseController b = EnemyBase(Vector3.zero, 1);
            BaseCombatState s = BaseCombatState.For(b);
            FlakHealth near = s.Flaks[0];
            // 1 beyond the L1 band (8-10 from the base centre), within the Panzer IV's 10 range of the Flak: the Flaks
            // cannot answer (6 from the Flak was the old 16-20 band's blind spot; it is now inside the band).
            Vector3 r = near.transform.position - s.transform.position;
            r.y = 0f;
            GroundUnit shooter = Spawn(p4, BaseController.PlayerOwnerId, Outside(s, near, FlakLevelRanges.GetRangeUnity(1).Maximum + 1f - r.magnitude));
            var impacts = new List<Vector3>();
            var applied = new List<float>();
            System.Action<CombatProjectile> onImpact = p =>
            {
                if (p.TargetFlak != near) return;
                Assert.Less(Vector3.Distance(p.Position, near.AimPoint), 1e-3f, "impact at the Flak itself");
                impacts.Add(p.Position);
            };
            CombatProjectiles.Impacted += onImpact;
            shooter.Weapon.FiredAtFlak += (w, f, a) => { Assert.AreSame(near, f); applied.Add(a); };
            try { Run(8f); }
            finally { CombatProjectiles.Impacted -= onImpact; }

            Assert.Greater(applied.Count, 0);
            Assert.AreEqual(applied.Count, impacts.Count);
            Assert.IsTrue(applied.All(a => a == 750f), "the troop's unchanged firepower vs base");
            Assert.AreEqual(near.MaxHitPoints - 750f * applied.Count, near.CurrentHitPoints, 0.01f, "exactly once per shot");
            Assert.AreEqual(near.MaxHitPoints, s.Flaks[1].CurrentHitPoints, "the other Flak is untouched");
            Assert.AreEqual(ImpactSurface.Structure, CombatEffects.LastImpactSurface);
        }

        [Test]
        public void TargetDiesInFlight_NoDamageGoesToAnotherUnit()
        {
            UnitDefinition p4 = Load("Multipurpose Tanks/Panzer IV.asset");
            UnitDefinition tiger = Load("Heavy Tanks/Tiger I.asset");
            GroundUnit shooter = Spawn(p4, BaseController.PlayerOwnerId, Vector3.zero);
            GroundUnit a = Spawn(tiger, Enemy, new Vector3(0f, 0f, 7f), 180f);
            GroundUnit bystander = Spawn(tiger, Enemy, new Vector3(0.9f, 0f, 7.2f), 180f);
            a.Weapon.enabled = false;
            bystander.Weapon.enabled = false;
            CombatProjectile shot = null;
            GroundUnit locked = null;
            shooter.Weapon.ShotLaunched += (w, p) =>
            {
                if (shot != null) return;
                shot = p;
                locked = p.TargetUnit;
                locked.Health.TakeDamage(1e9f, null); // the locked target dies while the shell flies
                w.enabled = false;
            };
            float landedApplied = -1f;
            shooter.Weapon.Fired += (w, v, applied) => landedApplied = applied;
            Run(6f);
            Assert.IsNotNull(shot);
            Assert.AreEqual(0f, landedApplied, "a shell whose target died applies nothing");
            GroundUnit other = locked == a ? bystander : a;
            Assert.IsFalse(locked.IsAlive);
            Assert.AreEqual(other.Health.MaxHealth, other.Health.CurrentHealth, "the other enemy takes no damage");
        }

        [Test]
        public void RocketSalvo_OneRoundCarriesTheDamage_RestAreVisual()
        {
            UnitDefinition katyusha = Load("Artillery/Katyusha.asset");
            UnitDefinition tiger = Load("Heavy Tanks/Tiger I.asset");
            GroundUnit launcher = Spawn(katyusha, BaseController.PlayerOwnerId, Vector3.zero);
            GroundUnit target = Spawn(tiger, Enemy, new Vector3(0f, 0f, 8.5f), 180f); // inside the Katyusha's sight (9) and range (11)
            target.Weapon.enabled = false;
            target.Health.Configure(target, 100000f); // survives the salvo
            Assert.AreEqual(8, launcher.Presentation.Profile.roundsPerShot);
            int launchesBefore = CombatProjectiles.Launches;
            int damageCarriers = 0, visual = 0;
            System.Action<CombatProjectile> onLaunch = p => { if (p.CarriesDamage) damageCarriers++; else visual++; };
            CombatProjectiles.Launched += onLaunch;
            float applied = 0f;
            int landed = 0;
            launcher.Weapon.Fired += (w, v, a) => { landed++; applied += a; w.enabled = false; };
            try
            {
                for (float t = 0f; t < 30f && landed == 0; t += Dt) UnitSystemDriver.Tick(Dt);
                Run(3f);
            }
            finally { CombatProjectiles.Launched -= onLaunch; }

            Assert.AreEqual(1, launcher.Weapon.ShotsFired, "one shot (reload 15 s unchanged)");
            Assert.AreEqual(1, damageCarriers, "exactly one round carries the shot's damage");
            Assert.AreEqual(7, visual, "the other seven rockets are visual only");
            Assert.AreEqual(8, CombatProjectiles.Launches - launchesBefore);
            Assert.AreEqual(1, landed);
            Assert.AreEqual(100000f - target.Health.CurrentHealth, applied, 0.01f, "damage applied once");
            Assert.AreEqual(launcher.Weapon.LastShotFirepower, applied, 1f);
        }

        [Test]
        public void Artillery_ElevatesBarrel_AndFiresBallisticArc()
        {
            UnitDefinition wespe = Load("Artillery/Wespe.asset");
            UnitDefinition tiger = Load("Heavy Tanks/Tiger I.asset");
            GroundUnit gun = Spawn(wespe, BaseController.PlayerOwnerId, Vector3.zero);
            WeaponPresentation pres = gun.Presentation;
            Assert.IsTrue(pres.Profile.IsBallistic);
            Vector3 muzzleLocalRest = gun.transform.InverseTransformPoint(gun.Turret.Muzzle.position);
            GroundUnit target = Spawn(tiger, Enemy, new Vector3(0f, 0f, 8f), 180f);
            target.Weapon.enabled = false;
            target.Health.Configure(target, 1e9f);

            CombatProjectile shot = null;
            float maxLift = 0f, arc = 0f;
            gun.Weapon.ShotLaunched += (w, p) => { if (shot == null) { shot = p; arc = p.ArcHeight; } };
            for (float t = 0f; t < 20f; t += Dt)
            {
                UnitSystemDriver.Tick(Dt);
                if (shot != null && !shot.Impacted)
                {
                    float straightY = Mathf.Lerp(shot.Origin.y, shot.TargetPoint.y, Mathf.Clamp01(shot.Elapsed / shot.Duration));
                    maxLift = Mathf.Max(maxLift, shot.Position.y - straightY);
                }
            }

            Assert.AreEqual(pres.Profile.LaunchElevationDegrees, pres.ElevationDegrees, 0.5f, "the barrel is elevated to the arc's launch angle");
            Vector3 muzzleLocal = gun.transform.InverseTransformPoint(gun.Turret.Muzzle.position);
            Assert.Greater(muzzleLocal.y, muzzleLocalRest.y + 0.005f, "the muzzle rises with the barrel");
            Assert.IsNotNull(shot, "the artillery fired");
            Assert.Greater(arc, 0f);
            Assert.Greater(maxLift, arc * 0.5f, "the shell flies a visible arc above the straight line");
            Assert.AreEqual(ImpactSurface.Ground, CombatEffects.LastImpactSurface, "artillery explodes as a ground burst");
        }

        [Test]
        public void Wirbelwind_FourSeparateBarrels_WithinTheGun()
        {
            UnitDefinition wirbel = Load("Medium Anti-Air/Wirbelwind.asset");
            GroundUnit u = Spawn(wirbel, BaseController.PlayerOwnerId, Vector3.zero);
            WeaponPresentation pres = u.Presentation;
            Assert.AreEqual(4, pres.BarrelCount);
            var tips = Enumerable.Range(0, 4).Select(i => pres.BarrelTip(i)).ToList();
            for (int i = 0; i < 4; i++)
                for (int j = i + 1; j < 4; j++)
                    Assert.Greater(Vector3.Distance(tips[i], tips[j]), 1e-3f, "distinct barrels");
            Bounds gunBounds = u.Turret.Gun.GetComponent<Renderer>().bounds;
            gunBounds.Expand(0.02f);
            foreach (Vector3 t in tips) Assert.IsTrue(gunBounds.Contains(t), "every barrel tip lies on the gun");
            Vector3 first = pres.NextBarrelTip(out _), second = pres.NextBarrelTip(out _);
            Assert.Greater(Vector3.Distance(first, second), 1e-3f, "successive rounds alternate barrels");
        }

        [Test]
        public void WeaponVisuals_EveryTroopClassified_BalanceUntouched()
        {
            UnitCatalog catalog = UnitCatalog.Load();
            Assert.IsNotNull(catalog);
            int armed = 0;
            foreach (UnitDefinition d in catalog.units)
            {
                if (d == null || !d.EngagesAnything) continue;
                armed++;
                float fp = d.firepower, reload = d.reloadSeconds, range = d.weaponRangeSC, vsBase = d.firepowerVsBase;
                WeaponVisualProfile p = WeaponVisuals.For(d);
                Assert.Greater(p.projectileSpeed, 0f, d.unitId);
                Assert.GreaterOrEqual(p.roundsPerShot, 1, d.unitId);
                if (d.unitClass == "Artillery") Assert.IsTrue(p.IsBallistic, d.unitId + ": artillery is ballistic");
                GroundUnit u = Spawn(d, BaseController.PlayerOwnerId, new Vector3(armed * 5f, 0f, 0f));
                Assert.IsNotNull(u.Presentation, d.unitId);
                Assert.AreEqual(fp, d.firepower); Assert.AreEqual(reload, d.reloadSeconds);
                Assert.AreEqual(range, d.weaponRangeSC); Assert.AreEqual(vsBase, d.firepowerVsBase);
            }

            Assert.Greater(armed, 25);
            Assert.AreEqual(WeaponVisualClass.AntiAirAutocannon, WeaponVisuals.For(Load("Medium Anti-Air/Ostwind.asset")).visualClass);
            Assert.AreEqual(WeaponVisualClass.TankDestroyerGun, WeaponVisuals.For(Load("Tank Destroyers/Jagdtiger.asset")).visualClass);
            Assert.AreEqual(WeaponVisualClass.RocketArtillery, WeaponVisuals.For(Load("Artillery/Katyusha.asset")).visualClass);
            Assert.AreEqual(WeaponVisualClass.TankCannon, WeaponVisuals.For(Load("Light Tanks/BT-7.asset")).visualClass);
        }
    }
}
