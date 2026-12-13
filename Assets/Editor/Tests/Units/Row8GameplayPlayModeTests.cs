using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Ironveil.Economy;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Ironveil.Units.Tests
{
    /// <summary>
    /// Play Mode, REAL World Explorer gameplay (real frames, real terrain, the scene's UnitSystemDriver), Row 8:
    ///   1. production at the Home Base through the normal checks: two Panzer IV, one Conquest Truck, one Ammunition Support Tank;
    ///   2. a Panzer IV fires at a stationary side target: turret traverses, hull never turns, equal firepower per shot;
    ///   3. the support vehicles parked next to a hostile target never acquire it, aim or fire;
    ///   4. the Conquest Truck is ordered to an undefended (Flaks eliminated) non-player base, drives there and captures it.
    /// </summary>
    public class Row8GameplayPlayModeTests
    {
        private const string ScenePath = "Assets/Scenes/Ironveil - World Explorer.unity";

        private static IEnumerator WaitUntil(System.Func<bool> condition, float realSeconds, string what)
        {
            float end = Time.realtimeSinceStartup + realSeconds;
            while (!condition())
            {
                if (Time.realtimeSinceStartup > end) Assert.Fail("timed out: " + what);
                yield return null;
            }
        }

        private static Vector3 Flat(Vector3 v) { v.y = 0f; return v; }

        private static Vector3 Ground(Vector3 p)
        {
            if (GroundNavigation.TrySampleGround(p, out float h, out _)) p.y = h;
            return p;
        }

        private static GroundUnit Target(UnitDefinition targetDef, Vector3 at)
        {
            GroundUnit t = Object.Instantiate(targetDef.prefab, at, Quaternion.identity).GetComponent<GroundUnit>();
            t.Initialize(targetDef, "ENEMY_GROUND_TEST");
            t.Weapon.enabled = false;
            t.Mover.SnapToGround();
            return t;
        }

        [UnityTest]
        public IEnumerator Row8_ProductionTurretSupportAndCapture_InRealGameplay()
        {
            yield return new EnterPlayMode();
            LogAssert.ignoreFailingMessages = true;
            Scene scene = EditorSceneManager.LoadSceneInPlayMode(ScenePath, new LoadSceneParameters(LoadSceneMode.Single));
            yield return Ironveil.WorldGeneration.Tests.WorldGenerationTestUtil.WaitForFinalWorld(scene, ScenePath);
            BaseController home = null;
            int stable = 0;
            float start = Time.realtimeSinceStartup;
            while (stable < 30)
            {
                yield return null;
                if (Time.realtimeSinceStartup - start > 240f) Assert.Fail("World Explorer did not settle");
                home = Object.FindObjectsByType<BaseController>(FindObjectsInactive.Exclude).FirstOrDefault(c => c.IsHomeBase);
                BaseFlakDefence d = home != null ? BaseConstruction.GetDefence(home) : null;
                stable = d != null && d.InitialStateApplied ? stable + 1 : 0;
            }

            var pz4 = AssetDatabase.LoadAssetAtPath<UnitDefinition>("Assets/Data/Units/WW2/Multipurpose Tanks/Panzer IV.asset");
            var truck = AssetDatabase.LoadAssetAtPath<UnitDefinition>("Assets/Data/Units/WW2/Support Vehicles/Conquest Truck.asset");
            var ammo = AssetDatabase.LoadAssetAtPath<UnitDefinition>("Assets/Data/Units/WW2/Support Vehicles/Ammunition Support Tank.asset");
            UnitDefinition targetDef = Object.Instantiate(AssetDatabase.LoadAssetAtPath<UnitDefinition>("Assets/Data/Units/WW2/Heavy Tanks/King Tiger.asset"));
            targetDef.name = targetDef.displayName = "Test Ground Target";
            targetDef.armour = 1e7f;
            ResourceManager resources = ResourceManager.Instance;

            // ---- 1. production
            var order = new[] { pz4, pz4, truck, ammo };
            var units = new List<GroundUnit>();
            System.Action<BaseUnitProduction, GroundUnit> onProduced = (q, u) => units.Add(u);
            BaseUnitProduction.UnitProduced += onProduced;
            foreach (UnitDefinition d in order)
            {
                foreach (UnitCost cost in d.costs) Assert.IsTrue(resources.Ledger.TryAddAboveCapacity(cost.resource, cost.amount, out _));
                var before = d.costs.ToDictionary(k => k.resource, k => { resources.TryGetBalance(k.resource, out long v); return v; });
                Assert.AreEqual(UnitProductionResult.Started, UnitProductionRules.TryStartOnLine(home, d), d.displayName);
                foreach (UnitCost uc in d.costs)
                {
                    resources.TryGetBalance(uc.resource, out long after);
                    Assert.AreEqual(before[uc.resource] - uc.amount, after, d.displayName + ": exact " + uc.resource);
                }
            }

            BaseUnitProduction line = UnitProductionRules.GetQueue(home);
            Time.timeScale = 8f;
            float produceEnd = Time.realtimeSinceStartup + 240f;
            while (units.Count < order.Length && Time.realtimeSinceStartup < produceEnd)
            {
                line.Tick(line.CurrentRemainingSeconds + 0.01);
                yield return null;
            }

            BaseUnitProduction.UnitProduced -= onProduced;
            Assert.AreEqual(order.Length, units.Count, "all produced");
            yield return WaitUntil(() => units.All(u => u.State == UnitState.Ready), 240f, "deployment");
            Time.timeScale = 1f;
            foreach (GroundUnit u in units) if (u.Weapon != null) u.Weapon.enabled = false;
            GroundUnit p0 = units.First(u => u.Definition == pz4);
            GroundUnit t0 = units.Single(u => u.Definition == truck);
            GroundUnit a0 = units.Single(u => u.Definition == ammo);
            Assert.AreEqual(10, TroopGroups.GroupOf(p0).Size, "Panzer IV groups of ten");
            Assert.AreEqual(2, TroopGroups.GroupOf(p0).Count);
            Assert.AreEqual(1, TroopGroups.GroupOf(t0).Size, "Conquest Truck: one per group");
            Assert.AreEqual(5, TroopGroups.GroupOf(a0).Size);

            // ---- 2. Panzer IV vs a stationary side target
            p0.Weapon.enabled = true;
            Vector3 pos0 = p0.transform.position;
            float hullYaw0 = p0.transform.eulerAngles.y;
            GroundUnit still = Target(targetDef, Ground(pos0 + Quaternion.Euler(0f, 100f, 0f) * p0.transform.forward * 6f));
            int shots = 0, wrongDamage = 0;
            System.Action<UnitWeapon, GroundUnit, float> check = (w, v, dmg) => { shots++; if (Mathf.Abs(dmg - pz4.firepower) > 1e-3f) wrongDamage++; };
            p0.Weapon.Fired += check;
            float tStart = Time.time;
            while (Time.time - tStart < 8f)
            {
                yield return null;
                Assert.AreEqual(0f, Mathf.DeltaAngle(hullYaw0, p0.transform.eulerAngles.y), 0.05f, "the hull never turns to aim");
                Assert.IsFalse(p0.Mover.HasAimYaw);
            }

            p0.Weapon.Fired -= check;
            Debug.Log($"[Row 8 gameplay] Panzer IV: shots {shots}, turret yaw {p0.Turret.LocalYaw:0.0}");
            Assert.Greater(shots, 1, "fired, reloaded, fired again");
            Assert.AreEqual(0, wrongDamage, "750 per shot against a heavy tank (no multipliers)");
            Assert.Greater(Mathf.Abs(p0.Turret.LocalYaw), 60f, "the turret traversed to the side");
            Assert.Less(Vector3.Distance(pos0, p0.transform.position), 0.01f, "aiming never moved the tank");
            p0.Weapon.enabled = false;
            Object.Destroy(still.gameObject);
            yield return null;

            // ---- 3. support vehicles next to a hostile target
            foreach (GroundUnit s in new[] { t0, a0 }) s.Weapon.enabled = true; // the weapon gate itself must hold them
            GroundUnit near = Target(targetDef, Ground(a0.transform.position + a0.transform.forward * 1.5f));
            Quaternion aYaw = a0.transform.rotation, tYaw = t0.transform.rotation;
            tStart = Time.time;
            while (Time.time - tStart < 4f)
            {
                yield return null;
                Assert.IsNull(a0.Weapon.Target, "the support tank acquires nothing");
                Assert.IsNull(t0.Weapon.Target, "the truck acquires nothing");
            }

            Assert.AreEqual(0, a0.Weapon.ShotsFired + t0.Weapon.ShotsFired, "support vehicles never fire");
            Assert.AreEqual(aYaw, a0.transform.rotation);
            Assert.AreEqual(tYaw, t0.transform.rotation);
            Assert.AreEqual(near.Health.MaxHealth, near.Health.CurrentHealth, "no damage dealt");
            Object.Destroy(near.gameObject);
            yield return null;

            // ---- 4. the Conquest Truck drives to an undefended base and captures it
            BaseController goal = Object.FindObjectsByType<BaseController>(FindObjectsInactive.Exclude)
                .Where(b => !b.IsHomeBase && b.OwnerId != BaseController.PlayerOwnerId && BaseConstruction.GetDefence(b) != null)
                .OrderBy(b => Flat(b.transform.position - t0.transform.position).sqrMagnitude).FirstOrDefault();
            Assert.IsNotNull(goal, "a non-player base in the World Explorer");
            string ownerBefore = goal.OwnerId;
            BaseFlakDefence defence = BaseConstruction.GetDefence(goal);
            for (int guard = 0; guard < 64 && defence.ConstructedCount > 0; guard++) defence.Demolish(defence.LatestConstructedSlot().SlotId);
            Assert.AreEqual(0, defence.ConstructedCount, "its turrets eliminated (test setup: base combat does not exist yet)");
            foreach (GroundUnit u in UnitRegistry.All.Where(u => u.OwnerId == ownerBefore).ToList()) Object.Destroy(u.gameObject);
            yield return null;
            // Start close (a short drive), then order the truck onto the base: navigation stops it at the footprint edge.
            Assert.IsTrue(SupportVehicleRules.TryGetFootprint(goal, out Vector2 c, out float r));
            Vector3 centre = new Vector3(c.x, 0f, c.y);
            Vector3 dir = Flat(t0.transform.position - centre).normalized;
            if (dir == Vector3.zero) dir = Vector3.back;
            t0.Mover.Stop();
            t0.transform.position = Ground(centre + dir * (r + 6f));
            t0.Mover.SnapToGround();
            Assert.AreNotEqual(BaseCaptureResult.Capturable, SupportVehicleRules.EvaluateCapture(t0, goal), "not yet at the base");
            // The scene's selection controller is a singleton: use it (a second one destroys itself).
            UnitSelectionController selection = UnitSelectionController.Instance;
            GameObject ownSelection = null;
            if (selection == null) { ownSelection = new GameObject("Row 8 Test Selection"); selection = ownSelection.AddComponent<UnitSelectionController>(); }
            selection.Select(t0);
            // 2026-12-12: the capture is a command - select the APC, click the base. CommandCapture is the click's handler
            // (UnitSelectionController.TryCommandCapture picks the base under the cursor and calls it).
            // A real click on the base: aim the scene camera at it, then the selection controller's own left-click handler
            // (the same one mouse input calls) picks the base under the cursor by its structures and issues the order.
            Camera cam = Camera.main;
            Assert.IsNotNull(cam, "scene camera");
            Time.timeScale = 1f;
            yield return null; yield return null; yield return null; // concealment / reveal updates for the truck now beside the base
            // The camera rig moves the camera every frame: aim it in the same frame as the click.
            cam.transform.position = centre + new Vector3(0f, r * 4f + 20f, -(r * 4f + 20f));
            cam.transform.LookAt(centre);
            // Click on one of the base's own visible structures (its largest enabled mesh), as a player does.
            Renderer structure = goal.GetComponentsInChildren<MeshRenderer>(false).Where(x => x.enabled && !x.forceRenderingOff && !x.name.Contains("Reserved Footprint"))
                .OrderByDescending(x => x.bounds.size.sqrMagnitude).FirstOrDefault();
            Assert.IsNotNull(structure, "a visible base structure to click");
            Vector3 sp = cam.WorldToScreenPoint(structure.bounds.center);
            Debug.Log($"[Row 8 gameplay] clicking '{structure.name}' at {structure.bounds.center} (base centre {centre})");
            Ray ray = cam.ScreenPointToRay(new Vector2(sp.x, sp.y));
            Debug.Log($"[Row 8 gameplay] click diag: screen {sp}, picked {(BaseClickTest.PickNonPlayerBase(ray) != null ? BaseClickTest.PickNonPlayerBase(ray).name : "none")}, " +
                      $"raycast goal {BaseClickTest.Raycast(goal, ray, out float hitD)} ({hitD:0.0}), selected {selection.Selected.Count} apc {selection.Selected.Contains(t0)}, " +
                      $"enabled renderers {goal.GetComponentsInChildren<Renderer>(false).Count(x => x.enabled && !x.forceRenderingOff)}/{goal.GetComponentsInChildren<Renderer>(true).Length}, " +
                      $"concealed {(EnemyBaseConcealment.For(goal) != null ? EnemyBaseConcealment.For(goal).IsConcealed.ToString() : "n/a")}");
            Assert.IsNull(selection.HandlePrimaryClick(cam, new Vector2(sp.x, sp.y)), "the click hit the base, not a unit");
            Assert.AreEqual(CaptureOrderResult.Accepted, selection.LastCaptureResult, "capture order on the destroyed base by the click");
            Assert.IsTrue(selection.Selected.Contains(t0), "the APC stays selected after the capture click");
            ConquestCapture.Capture capture = ConquestCapture.Of(t0);
            Assert.IsNotNull(capture);
            Time.timeScale = 4f;
            float diagT = 0f;
            yield return WaitUntil(() => { if (Time.realtimeSinceStartup > diagT) { diagT = Time.realtimeSinceStartup + 3f; Debug.Log($"[Row 8 gameplay] truck {(t0 != null ? t0.State.ToString() : "gone")} phase {capture.phase} elapsed {capture.elapsed:0.0}s owner {goal.OwnerId}"); } return goal.OwnerId == BaseController.PlayerOwnerId; }, 120f, "the truck captures the base");
            Time.timeScale = 1f;
            Debug.Log($"[Row 8 gameplay] captured {goal.name} from {ownerBefore}: entrance at {capture.reachedEntranceAt:0.00}s, inside at {capture.enteredAt:0.00}s, captured at {capture.elapsed:0.00}s");
            Assert.That(capture.elapsed - capture.enteredAt, Is.InRange(0.95f, 1.6f), "1-1.5 s inside");
            yield return null;
            Assert.IsTrue(t0 == null, "the APC disappeared");
            Assert.AreEqual(2, BaseConstruction.GetDefence(goal).ConstructedCount, "two Flaks on the captured base");
            Assert.AreEqual(1, BaseConstruction.GetDefence(goal).FlakLevel, "Level 1");

            if (ownSelection != null) Object.Destroy(ownSelection);
            Object.Destroy(targetDef);
            yield return new ExitPlayMode();
        }
    }
}
