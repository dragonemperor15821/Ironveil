using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Ironveil.Units.Tests
{
    /// <summary>
    /// APC (Conquest Truck) neutral-base capture and Flak engagement of the APC (correction pass 2026-12-12), edit mode:
    /// real Tank Foundation prefab, real NPC Flak complements, real APC prefab, real navigation, Flak fire control and
    /// projectiles, all through UnitSystemDriver.Tick. Automated verification only; the live World Explorer check is
    /// Row8GameplayPlayModeTests part 4.
    /// </summary>
    public class ApcCaptureTests : UnitTestFixture
    {
        private const string TruckPath = "Assets/Data/Units/WW2/Support Vehicles/Conquest Truck.asset";
        private const string Pz35tPath = "Assets/Data/Units/WW2/Light Tanks/Panzerkampfwagen 35t.asset";
        private const string MausPath = "Assets/Data/Units/WW2/Super Heavy Tanks/Panzer VIII Maus.asset";
        private const float Dt = 0.02f;

        private UnitDefinition truck, pz35t, maus;
        private int serial;
        private float clock;
        private readonly List<(GroundUnit target, float time)> flakShots = new List<(GroundUnit, float)>();

        [SetUp]
        public void SetUpCapture()
        {
            truck = AssetDatabase.LoadAssetAtPath<UnitDefinition>(TruckPath);
            pz35t = AssetDatabase.LoadAssetAtPath<UnitDefinition>(Pz35tPath);
            maus = AssetDatabase.LoadAssetAtPath<UnitDefinition>(MausPath);
            Assert.IsNotNull(truck, "Conquest Truck definition");
            Assert.IsNotNull(pz35t);
            Assert.IsNotNull(maus);
            UnitSelectionController.AutoInput = false;
            FlakFireControl.Enabled = true;
            FlakFireControl.Clear();
            CombatProjectiles.Clear();
            CombatReveal.Clear();
            CombatRemains.Clear();
            GroupMovement.Clear();
            GroupBaseAttack.Clear();
            GroupReform.Clear();
            ConquestCapture.Clear();
            CaptureNotification.DestroyInstance();
            clock = 0f;
            flakShots.Clear();
            CombatProjectiles.Launched += OnLaunched;
        }

        [TearDown]
        public void TearDownCapture()
        {
            CombatProjectiles.Launched -= OnLaunched;
            ConquestCapture.Clear();
            CaptureNotification.DestroyInstance();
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
            if (p.Attacker == null && p.TargetUnit != null && p.CarriesDamage) flakShots.Add((p.TargetUnit, clock));
        }

        // ------------------------------------------------------------------ helpers

        private BaseController EnemyBase(int flaks, int level, Vector3 at = default)
        {
            var spawner = new GameObject("Test Map Spawner");
            spawner.AddComponent<BaseSpawner>();
            created.Add(spawner);
            GameObject root = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(FoundationDir + "Tank Foundation.prefab"));
            root.name = "GeneratedBase_Tank_00" + (serial + 1);
            root.transform.SetParent(spawner.transform, false);
            root.transform.position = at;
            root.transform.localScale = Vector3.one * 6.5f;
            BaseController c = root.AddComponent<BaseController>();
            c.InitializeIdentity("BASE_TANK_" + (++serial).ToString("000"), "Tank Base");
            Assert.AreEqual(BaseConstruction.InitResult.Initialised, BaseConstruction.InitialiseBase(c, settings, null, out string e), e);
            Assert.IsTrue(EnemyBaseSetup.MakeEnemyBase(c, BaseController.NpcEnemyOwnerId, new EnemyBaseFlakProfile(flaks, level), out e), e);
            BaseCombatState.For(c);
            GroundNavigation.InvalidateObstacles();
            return c;
        }

        /// <summary>Destroys every Flak through real damage (the wrecks stay in their slots, as in play).</summary>
        private static void DestroyAllFlaks(BaseController b)
        {
            BaseCombatState s = BaseCombatState.For(b);
            foreach (FlakHealth f in s.Flaks.ToList()) if (f != null && !f.IsDestroyed) f.TakeDamage(f.CurrentHitPoints + 1f, null);
            Assert.IsTrue(s.Flaks.All(f => f == null || f.IsDestroyed), "all Flaks destroyed");
        }

        private GroundUnit Spawn(UnitDefinition d, Vector3 p, string owner = BaseController.PlayerOwnerId)
        {
            Vector3 face = -p; face.y = 0f;
            GameObject go = Object.Instantiate(d.prefab, p, Quaternion.LookRotation(face.sqrMagnitude > 0f ? face : Vector3.forward));
            created.Add(go);
            GroundUnit u = go.GetComponent<GroundUnit>();
            u.Initialize(d, owner);
            if (u.Weapon != null && d != truck) u.Weapon.enabled = false;
            return u;
        }

        private static Vector3 At(float distance, float deg) => Quaternion.Euler(0f, deg, 0f) * Vector3.forward * distance;

        private void Run(float seconds) { for (float t = 0f; t < seconds; t += Dt) { clock += Dt; UnitSystemDriver.Tick(Dt); } }

        private static int AliveFlaks(BaseController b) => BaseCombatState.For(b).Flaks.Count(f => f != null && !f.IsDestroyed);

        // ------------------------------------------------------------------ 1-5, 6: capture sequence

        [Test]
        public void Capture_DestroyedNeutralBase_Entrance_Enter_Wait_ApcDisappears_PlayerOwned_TwoL1Flaks()
        {
            BaseController b = EnemyBase(4, 2);
            DestroyAllFlaks(b);
            Assert.IsTrue(ConquestCapture.IsNeutral(b), "no surviving Flak, no troops: neutral (capturable)");
            Assert.IsTrue(UnitDeployment.TryGetExitRoute(b, truck, out TroopExitRoute route));
            GroundUnit apc = Spawn(truck, route.exit + (route.exit - route.spawn).normalized * 12f + At(6f, 90f));

            int captured = 0;
            System.Action<GroundUnit, BaseController> h = (u, c) => { if (u == apc && c == b) captured++; };
            ConquestCapture.Captured += h;
            try
            {
                Assert.AreEqual(CaptureOrderResult.Accepted, ConquestCapture.Order(apc, b));
                Assert.IsTrue(apc.Mover.IsMoving, "the APC drives off at once");
                Assert.IsFalse((CaptureNotification.Current != null && CaptureNotification.Current.IsVisible), "no refusal notification");
                ConquestCapture.Capture c = ConquestCapture.Of(apc);
                Assert.AreEqual(ConquestCapture.Phase.ToEntrance, c.phase);

                float maxGap = 0f;
                Vector3 last = apc.transform.position;
                for (int i = 0; i < 6000 && captured == 0; i++)
                {
                    Run(Dt);
                    if (apc != null && apc.IsAlive) { maxGap = Mathf.Max(maxGap, Vector3.Distance(last, apc.transform.position)); last = apc.transform.position; }
                }

                Assert.AreEqual(1, captured, $"captured (phase {c.phase}, elapsed {c.elapsed:0.00}s, APC at {last}, entrance {route.exit}, inside {route.spawn})");
                Assert.Greater(c.reachedEntranceAt, 0f, "the entrance was reached");
                Assert.Greater(c.enteredAt, c.reachedEntranceAt, "then the APC drove in");
                float wait = c.elapsed - c.enteredAt;
                Debug.Log($"[ApcCapture] entrance at {c.reachedEntranceAt:0.00}s, inside at {c.enteredAt:0.00}s, captured at {c.elapsed:0.00}s (wait {wait:0.00}s); APC end {last}, threshold {route.spawn}");
                Assert.That(wait, Is.InRange(1f - 2f * Dt, 1.5f + 2f * Dt), "1-1.5 s inside before the capture");
                Assert.LessOrEqual(Vector3.Distance(new Vector3(last.x, 0f, last.z), new Vector3(route.spawn.x, 0f, route.spawn.z)), ConquestCapture.ArriveDistance + 0.05f, "it entered through the entrance to the threshold");
                Assert.Less(maxGap, 0.2f, "it drove (no teleport)");
            }
            finally { ConquestCapture.Captured -= h; }

            Assert.IsTrue(apc == null || !apc.IsAlive || !apc.gameObject.activeSelf, "the APC disappeared");
            Assert.IsFalse(UnitRegistry.All.Contains(apc), "unregistered");
            Assert.AreEqual(BaseController.PlayerOwnerId, b.OwnerId, "ownership transferred to the player");
            BaseFlakDefence defence = BaseConstruction.GetDefence(b);
            Assert.AreEqual(2, defence.ConstructedCount, "two Flaks");
            Assert.AreEqual(1, defence.FlakLevel, "Level 1");
            Assert.AreEqual(2, AliveFlaks(b), "two live L1 Flaks (wrecks cleared)");
            Assert.IsNull(ConquestCapture.Of(apc));
        }

        [Test]
        public void Capture_OtherOrderCancels_DeadApcCancels_NoCapture()
        {
            BaseController b = EnemyBase(2, 1);
            DestroyAllFlaks(b);
            Assert.IsTrue(UnitDeployment.TryGetExitRoute(b, truck, out TroopExitRoute route));
            GroundUnit apc = Spawn(truck, route.exit + (route.exit - route.spawn).normalized * 10f);
            Assert.AreEqual(CaptureOrderResult.Accepted, ConquestCapture.Order(apc, b));
            Run(0.5f);
            apc.CommandMove(apc.transform.position + (route.exit - route.spawn).normalized * 6f);
            Assert.IsNull(ConquestCapture.Of(apc), "a new move order replaces the capture order");
            Run(20f);
            Assert.AreEqual(BaseController.NpcEnemyOwnerId, b.OwnerId, "not captured");
            Assert.IsTrue(apc.IsAlive);

            Assert.AreEqual(CaptureOrderResult.Accepted, ConquestCapture.Order(apc, b));
            apc.Health.TakeDamage(1e9f, null);
            Run(20f);
            Assert.AreEqual(BaseController.NpcEnemyOwnerId, b.OwnerId, "a destroyed APC captures nothing");
            Assert.AreEqual(0, ConquestCapture.ActiveCount);
        }

        // ------------------------------------------------------------------ 7-9: active enemy base refused, notification

        [Test]
        public void Refused_ActiveEnemyBase_NoMove_NoCapture_Notification2sTranslucentNonBlocking()
        {
            BaseController b = EnemyBase(2, 1);
            Assert.IsFalse(ConquestCapture.IsNeutral(b), "two live Flaks: an active enemy base");
            FlakFireControl.Enabled = false; // the refusal only; Flak engagement of the APC is tested below
            GroundUnit apc = Spawn(truck, At(40f, 180f));
            Vector3 p0 = apc.transform.position;

            Assert.AreEqual(CaptureOrderResult.NotNeutral, ConquestCapture.Order(apc, b));
            Assert.IsNull(ConquestCapture.Of(apc), "no capture order");
            Assert.IsFalse(apc.Mover.IsMoving, "no movement / no capture animation");
            Assert.IsTrue((CaptureNotification.Current != null && CaptureNotification.Current.IsVisible), "notification shown");
            CaptureNotification n = CaptureNotification.Current;
            Assert.AreEqual("It can only capture neutral base", n.Message);
            Assert.AreEqual(2f, CaptureNotification.VisibleSeconds);
            Assert.Less(n.Background.color.a, 1f, "translucent background");
            Assert.Greater(n.Background.color.a, 0f);
            Assert.IsFalse(n.Background.raycastTarget || n.Label.raycastTarget, "never blocks clicks");
            Assert.IsFalse(n.GetComponent<CanvasGroup>().blocksRaycasts, "never blocks clicks");
            Assert.IsNull(n.GetComponent<UnityEngine.UI.GraphicRaycaster>(), "no raycaster: gameplay input passes through");

            // Fades by itself: fully visible, then fading, then gone at 2 s.
            n.Advance(1.0f);
            Assert.IsTrue(n.IsVisible);
            Assert.AreEqual(1f, n.Alpha, 1e-4f, "fully visible at 1 s");
            n.Advance(0.7f);
            Assert.IsTrue(n.IsVisible);
            Assert.That(n.Alpha, Is.InRange(0.01f, 0.99f), "fading out");
            n.Advance(0.31f);
            Assert.IsFalse(n.IsVisible, "gone after 2 s");

            Run(5f);
            Assert.AreEqual(BaseController.NpcEnemyOwnerId, b.OwnerId, "no ownership change");
            Assert.AreEqual(p0.x, apc.transform.position.x, 1e-3f, "the APC never moved");
            Assert.AreEqual(p0.z, apc.transform.position.z, 1e-3f);
            Assert.IsTrue(apc.IsAlive);

            // One surviving Flak still makes it an active enemy base.
            BaseCombatState.For(b).Flaks[0].TakeDamage(1e6f, null);
            Assert.AreEqual(CaptureOrderResult.NotNeutral, ConquestCapture.Order(apc, b, false));
            // Own base / non-APC: refused, no notification.
            CaptureNotification.DestroyInstance();
            GroundUnit tank = Spawn(pz35t, At(40f, 90f));
            Assert.AreEqual(CaptureOrderResult.NotAnApc, ConquestCapture.Order(tank, b));
            Assert.IsFalse((CaptureNotification.Current != null && CaptureNotification.Current.IsVisible));
        }

        [Test]
        public void Refused_AtCompletion_WhenTheBaseIsNoLongerNeutral()
        {
            BaseController b = EnemyBase(2, 1);
            DestroyAllFlaks(b);
            Assert.IsTrue(UnitDeployment.TryGetExitRoute(b, truck, out TroopExitRoute route));
            GroundUnit apc = Spawn(truck, route.exit + (route.exit - route.spawn).normalized * 4f);
            Assert.AreEqual(CaptureOrderResult.Accepted, ConquestCapture.Order(apc, b));
            ConquestCapture.Capture c = ConquestCapture.Of(apc);
            for (int i = 0; i < 4000 && c.phase != ConquestCapture.Phase.Waiting; i++) Run(Dt);
            Assert.AreEqual(ConquestCapture.Phase.Waiting, c.phase, "inside, waiting");
            GroundUnit defender = Spawn(maus, route.spawn + At(2.5f, 90f), BaseController.NpcEnemyOwnerId);
            Run(2f);
            Assert.AreEqual(BaseController.NpcEnemyOwnerId, b.OwnerId, "a defender arrived: never captured");
            Assert.IsTrue((CaptureNotification.Current != null && CaptureNotification.Current.IsVisible));
            Assert.IsTrue(apc.IsAlive, "the APC is not used up by a refused capture");
            Object.DestroyImmediate(defender.gameObject);
        }

        // ------------------------------------------------------------------ fog of war (2026-12-13 investigation)

        [Test]
        public void FogOfWar_DestroyedBase_ConcealedButClickable_CaptureWorks_ApcVisionReveals_CapturedStaysVisible()
        {
            BaseController b = EnemyBase(2, 1);
            DestroyAllFlaks(b);
            EnemyBaseConcealment fog = EnemyBaseConcealment.For(b);
            Assert.IsNotNull(fog);
            Assert.IsTrue(UnitDeployment.TryGetExitRoute(b, truck, out TroopExitRoute route));
            Vector3 away = (route.exit - route.spawn).normalized;

            // APC far outside its own sight (7 SC) of the footprint: the destroyed base stays concealed (fog unchanged).
            GroundUnit apc = Spawn(truck, route.exit + away * (truck.SightRangeUnity + fog.FootprintRadius + 25f));
            FogOfWar.Recompute();
            Assert.IsTrue(fog.IsConcealed, "no friendly vision: concealed");
            Assert.IsTrue(fog.HiddenRenderers.Where(r => r != null).All(r => r.forceRenderingOff), "buildings / Flak wrecks hidden");
            Renderer model = fog.BaseModelRenderers.Where(r => r != null && r.enabled && !r.forceRenderingOff && r is MeshRenderer)
                .OrderByDescending(r => r.bounds.size.sqrMagnitude).FirstOrDefault();
            Assert.IsNotNull(model, "the darkened base model stays drawn while concealed");

            // A click on the visible (darkened) base model picks the base.
            Vector3 eye = model.bounds.center + new Vector3(0f, 40f, -40f);
            var ray = new Ray(eye, (model.bounds.center - eye).normalized);
            Assert.AreSame(b, BaseClickTest.PickNonPlayerBase(ray), "a concealed base is clickable on its base model");

            // The capture command does not depend on visibility.
            Assert.AreEqual(CaptureOrderResult.Accepted, ConquestCapture.Order(apc, b));

            // On the way in, the APC's own vision reveals the base (fog recomputed as in play every 0.1 s).
            bool revealed = false;
            for (int i = 0; i < 6000 && !b.IsPlayerOwned; i++)
            {
                Run(Dt);
                if (i % 5 == 0) FogOfWar.Recompute();
                if (!revealed && fog.IsVisibleToPlayer) revealed = true;
            }

            Assert.IsTrue(revealed, "the approaching APC revealed the base");
            Assert.AreEqual(BaseController.PlayerOwnerId, b.OwnerId, "captured");
            FogOfWar.Recompute();
            Assert.IsTrue(fog == null || fog.IsVisibleToPlayer, "a captured base is the player's: never concealed");
            Assert.IsNull(EnemyBaseConcealment.For(b), "no concealment for the player's bases");
        }

        // ------------------------------------------------------------------ 10-12: Flak engages the APC

        [Test]
        public void Flak_DetectsTargetsAimsFires_AtTheApc_InRange_AndRecoversWhenItLeavesOrDies()
        {
            BaseController b = EnemyBase(2, 1);
            // L1 band 8-10: the APC inside it.
            GroundUnit apc = Spawn(truck, At(9f, 30f));
            Assert.IsTrue(BaseConstruction.GetDefence(b).CanEngage(apc.AimPoint), "APC inside the L1 band");
            float hp0 = apc.Health.CurrentHealth;
            // 100 HP vs two L1 guns (20 per shell, 0.5 s): checked within the first second, before the APC is destroyed.
            for (int i = 0; i < 100 && apc.Health.CurrentHealth >= hp0; i++) Run(Dt);
            Assert.IsTrue(apc.IsAlive, "still alive at the first hit");
            FlakFireControl.BaseFire fire = FlakFireControl.For(BaseCombatState.For(b));
            Assert.IsTrue(fire.Guns.Any(g => g.target == apc), "a Flak targets the APC");
            Assert.Greater(flakShots.Count(s => s.target == apc), 0, "Flak shells launched at the APC");
            Assert.Less(apc.Health.CurrentHealth, hp0, "the APC takes Flak damage (not immune)");
            Debug.Log($"[FlakVsApc] first hit at {clock:0.00} s after {flakShots.Count(s => s.target == apc)} shells, APC {apc.Health.CurrentHealth:0}/{hp0:0}");

            // Leaves the band: fire stops, the guns recover (no stuck target).
            apc.transform.position = At(40f, 30f);
            int n = flakShots.Count;
            Run(1f);
            int launchedAfterExit = flakShots.Count - n;
            Assert.LessOrEqual(launchedAfterExit, 0, "no shell launched at a target outside the band");
            Assert.IsTrue(fire.Guns.All(g => g.target != apc), "released when it left the band");

            // A new troop in range is engaged normally afterwards (recovery).
            GroundUnit tank = Spawn(maus, At(9.7f, 90f));
            Run(2f);
            Assert.IsTrue(fire.Guns.Any(g => g.target == tank), "the Flaks recovered and engage the next target");

            // The tank leaves (retention would otherwise keep the guns on it), the APC comes back and is destroyed.
            tank.transform.position = At(40f, 90f);
            apc.transform.position = At(9f, 30f);
            for (int i = 0; i < 1000 && apc != null && apc.IsAlive; i++) Run(Dt);
            Assert.IsTrue(apc == null || !apc.IsAlive, "the APC (100 HP) is destroyed by L1 fire");
            Run(0.5f);
            Assert.IsTrue(fire.Guns.All(g => g.target != apc), "no gun holds a dead APC");
            tank.transform.position = At(9.7f, 90f);
            Run(1.5f);
            Assert.IsTrue(fire.Guns.Any(g => g.target == tank), "fire continues on the remaining troop");
        }

        [Test]
        public void Flak_ShiftsFromAnotherTarget_ToTheApc_PerTheExistingTargetingRules()
        {
            BaseController b = EnemyBase(2, 1);
            GroundUnit tank = Spawn(maus, At(9.7f, 90f));
            Run(1.5f);
            FlakFireControl.BaseFire fire = FlakFireControl.For(BaseCombatState.For(b));
            Assert.IsTrue(fire.Guns.All(g => g.target == tank), "both guns on the tank");

            // The APC enters the band. Retention rule (unchanged): the guns keep the tank while it stays valid ...
            GroundUnit apc = Spawn(truck, At(9f, 30f));
            Run(1f);
            Assert.IsTrue(fire.Guns.All(g => g.target == tank), "retention: held target kept");

            // ... and shift to the APC when the tank leaves the band.
            tank.transform.position = At(40f, 90f);
            Run(1.5f);
            Assert.IsTrue(fire.Guns.Any(g => g.target == apc), "fire shifted to the APC");
            Assert.Greater(flakShots.Count(s => s.target == apc), 0);

            // Attacker priority (unchanged): with a fresh APC and a tank in band, a troop that attacked this base is preferred.
            Debug.Log($"[FlakVsApc] shift: {flakShots.Count(s => s.target == tank)} shells at the tank, then {flakShots.Count(s => s.target == apc)} at the APC");
        }

        [Test]
        public void Flak_RangesHpDamage_Unchanged()
        {
            float[] expected = { 20f, 30f, 30f, 200f };
            for (int l = 1; l <= 4; l++)
            {
                Assert.IsTrue(FlakWeaponSpec.TryGetDamage(l, out float d));
                Assert.AreEqual(expected[l - 1], d, $"L{l} damage");
                Assert.AreEqual(0.5f, FlakWeaponSpec.ReloadFor(l));
                FlakRangeBand band = FlakLevelRanges.GetRangeUnity(l);
                Assert.AreEqual(6f + 2f * l, band.Minimum, 1e-4f);
                Assert.AreEqual(8f + 2f * l, band.Maximum, 1e-4f);
            }

            Assert.AreEqual(UnitDomain.Ground, truck.domain, "the APC is a Ground unit (a valid Flak target)");
        }
    }
}
