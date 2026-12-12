using System.Collections;
using System.Linq;
using System.Reflection;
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
    /// Play Mode, REAL World Explorer: the Panzerkampfwagen 35(t) option at Row 3 Box 1 of the real Base Management Menu
    /// on the Home Base. The test checks, in order:
    ///   - a click produces a tank and charges Iron, Aluminium, Military and Fuel;
    ///   - the tank appears at the gate threshold, drives out along the entrance axis, takes a validated formation slot
    ///     in front of the base, faces out and only then becomes selectable;
    ///   - a second tank takes a different slot;
    ///   - selection by a screen click and a move order;
    ///   - a hostile tank in range is destroyed;
    ///   - at a Heli-type base the option is not displayed.
    /// </summary>
    public class PanzerkampfwagenPlayModeTests
    {
        private const string WorldExplorerPath = "Assets/Scenes/Ironveil - World Explorer.unity";
        private const string DefinitionPath = "Assets/Data/Units/WW2/Light Tanks/Panzerkampfwagen 35t.asset";
        private const float TimeoutSeconds = 240f;

        private static void Invoke(BaseMenuController c, string method, BaseInteractionTarget t) =>
            typeof(BaseMenuController).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(c, new object[] { t });

        private static Camera FreeCamera()
        {
            Camera cam = Camera.main;
            Assert.IsNotNull(cam);
            foreach (MonoBehaviour m in cam.GetComponents<MonoBehaviour>())
                if (m.GetType().Name != "UniversalAdditionalCameraData") m.enabled = false;
            return cam;
        }

        private static void Look(Camera cam, Vector3 target, float distance)
        {
            cam.transform.position = target + new Vector3(-0.45f, 0.75f, -0.85f).normalized * distance;
            cam.transform.LookAt(target);
        }

        private static IEnumerator Frames(int n)
        {
            int target = Time.frameCount + n + 1;
            float timeout = Time.realtimeSinceStartup + 10f;
            while (Time.frameCount < target)
            {
                if (Time.realtimeSinceStartup > timeout) Assert.Fail("frames did not advance");
                yield return null;
            }
        }

        private static IEnumerator WaitUntil(System.Func<bool> condition, float realSeconds, string what)
        {
            float end = Time.realtimeSinceStartup + realSeconds;
            while (!condition())
            {
                if (Time.realtimeSinceStartup > end) Assert.Fail("timed out: " + what);
                yield return null;
            }
        }

        private static long Bal(ResourceManager r, ResourceType t) { Assert.IsTrue(r.TryGetBalance(t, out long v)); return v; }

        /// <summary>The Home Base Flak switch is restored even when the test fails part-way (it is switched off below).</summary>
        [TearDown]
        public void RestoreFlakFire() => FlakFireControl.Enabled = true;

        [UnityTest]
        public IEnumerator Panzer_ProducedFromMenu_ExitsGate_Assembles_Selectable_Moves_Fights()
        {
            yield return new EnterPlayMode();
            LogAssert.ignoreFailingMessages = true;
            Scene scene = EditorSceneManager.LoadSceneInPlayMode(WorldExplorerPath, new LoadSceneParameters(LoadSceneMode.Single));
            yield return Ironveil.WorldGeneration.Tests.WorldGenerationTestUtil.WaitForFinalWorld(scene, WorldExplorerPath);

            var def = AssetDatabase.LoadAssetAtPath<UnitDefinition>(DefinitionPath);
            float start = Time.realtimeSinceStartup;
            BaseController home = null;
            int stable = 0;
            while (stable < 30)
            {
                yield return null;
                if (Time.realtimeSinceStartup - start > TimeoutSeconds) Assert.Fail("World Explorer did not settle");
                home = Object.FindObjectsByType<BaseController>(FindObjectsInactive.Exclude).FirstOrDefault(c => c.IsHomeBase);
                BaseFlakDefence d = home != null ? BaseConstruction.GetDefence(home) : null;
                stable = d != null && d.InitialStateApplied && BaseMenuView.Instance != null && BaseMenuView.Instance.IsBuilt ? stable + 1 : 0;
            }

            BaseMenuController controller = BaseMenuController.Instance;
            BaseMenuView view = BaseMenuView.Instance;
            ResourceManager resources = ResourceManager.Instance;
            Assert.AreEqual("Tank", home.GetComponent<BaseFoundation>().BaseType);
            Assert.IsTrue(home.IsPlayerOwned);

            // ---- the option: bootstrap-created, Row 3 Box 1, existing boxes untouched
            BaseMenuUnitProductionOption option = Object.FindObjectsByType<BaseMenuUnitProductionOption>(FindObjectsInactive.Include)
                .SingleOrDefault(o => o.Definition == def);
            Assert.IsNotNull(option, "BaseMenuBootstrap adds the Panzerkampfwagen 35(t) option");
            Assert.IsTrue(option.TryBind());
            int lightRow = 2;
            Assert.AreEqual(BaseMenuCategory.Light, view.Layout.rows[lightRow].category);
            Assert.AreSame(view.GetSlot(lightRow, view.Layout.rows[lightRow].firstSlotColumn), option.Cell, "Row 3 Box 1");
            Assert.AreSame(view.GetSlot(0, 1), Object.FindAnyObjectByType<BaseMenuFlakBuildOption>().Cell, "Row 1 Box 2 unchanged");

            // ---- open the menu on the Home Base and click the option
            Camera cam = FreeCamera();
            Assert.IsTrue(home.GetComponent<BaseInteractionTarget>().TryGetWorldBounds(out Bounds baseBounds));
            Look(cam, baseBounds.center, Mathf.Max(1f, baseBounds.extents.magnitude) * 3.5f);
            view.ScreenSizeOverride = new Vector2(1600f, 900f);
            controller.HoverExitGrace = 1e6f;
            Invoke(controller, "Open", home.GetComponent<BaseInteractionTarget>());
            yield return Frames(3);
            Assert.IsTrue(view.IsShown);
            Assert.IsTrue(option.Icon.gameObject.activeSelf, "displayed at a Tank base");
            Assert.AreSame(def.artwork, option.Icon.sprite);

            long iron = Bal(resources, ResourceType.Iron), al = Bal(resources, ResourceType.Aluminium);
            long mp = Bal(resources, ResourceType.Military), fuel = Bal(resources, ResourceType.Fuel);
            option.Cell.Click();
            Assert.AreEqual(UnitProductionResult.Started, option.LastClickResult, option.LastFeedback);
            Assert.AreEqual(iron - 300000, Bal(resources, ResourceType.Iron));
            Assert.AreEqual(al - 15000, Bal(resources, ResourceType.Aluminium));
            Assert.AreEqual(mp - 12, Bal(resources, ResourceType.Military));
            Assert.AreEqual(fuel - 20, Bal(resources, ResourceType.Fuel));
            BaseUnitProduction queue = UnitProductionRules.GetQueue(home);
            Assert.AreEqual(1, queue.Count);
            yield return Frames(2);
            Assert.IsTrue(option.Progress.gameObject.activeSelf, "progress strip while producing");

            // ---- complete production (55 s of game time) and follow the deployment
            Assert.IsTrue(UnitDeployment.TryGetExitRoute(home, def, out TroopExitRoute route));
            GroundUnit unit = null;
            System.Action<BaseUnitProduction, GroundUnit> onProduced = (q, u) => unit = u;
            BaseUnitProduction.UnitProduced += onProduced;
            Assert.AreEqual(1, queue.Tick(55.0));
            BaseUnitProduction.UnitProduced -= onProduced;
            Assert.IsNotNull(unit);
            Assert.AreEqual(UnitState.Deploying, unit.State);
            Assert.AreEqual(0f, Vector2.Distance(new Vector2(unit.transform.position.x, unit.transform.position.z),
                new Vector2(route.spawn.x, route.spawn.z)), 0.01f, "appears at the gate threshold");
            Assert.AreEqual(0f, Mathf.DeltaAngle(unit.transform.eulerAngles.y, route.yaw), 0.5f, "facing out of the entrance");
            Assert.GreaterOrEqual(unit.AssemblySlot, 0, "a validated formation slot was found in front of the base");
            Assert.AreEqual(route.exit, unit.Mover.Path[0], "first leg: straight out to the exit point");
            Vector3 slot = unit.Mover.Path[unit.Mover.Path.Count - 1];

            Time.timeScale = 4f;
            float maxLateral = 0f;
            float limit = Time.realtimeSinceStartup + 60f;
            while (unit.State == UnitState.Deploying)
            {
                if (Time.realtimeSinceStartup > limit) Assert.Fail("deployment did not finish");
                if (unit.Mover.WaypointIndex == 0)
                    maxLateral = Mathf.Max(maxLateral, Mathf.Abs(Vector3.Dot(unit.transform.position - route.spawn, route.right)));
                Assert.IsFalse(unit.IsSelectable, "not commandable while deploying");
                yield return null;
            }

            Assert.AreEqual(UnitState.Ready, unit.State);
            Assert.Less(maxLateral, route.corridorHalfWidth * 0.5f, "drove straight out through the entrance");
            Assert.AreEqual(0f, Vector2.Distance(new Vector2(unit.transform.position.x, unit.transform.position.z), new Vector2(slot.x, slot.z)), 0.08f);
            Assert.AreEqual(0f, Mathf.DeltaAngle(unit.transform.eulerAngles.y, route.yaw), 1f, "formation faces out");
            Assert.Greater(Vector3.Dot(unit.transform.position - route.exit, route.forward), 0f, "in front of the entrance");
            Assert.GreaterOrEqual(Mathf.Abs(Vector3.Dot(unit.transform.position - route.exit, route.right)),
                UnitDeploymentSettings.Current.laneHalfWidth - 0.1f, "the entrance lane stays free");

            // ---- second tank: a different slot, no overlap
            Assert.AreEqual(UnitProductionResult.Started, UnitProductionRules.TryStartOnLine(home, def));
            GroundUnit second = null;
            System.Action<BaseUnitProduction, GroundUnit> onSecond = (q, u) => second = u;
            BaseUnitProduction.UnitProduced += onSecond;
            Assert.AreEqual(1, queue.Tick(55.0));
            BaseUnitProduction.UnitProduced -= onSecond;
            Assert.IsNotNull(second);
            Assert.AreNotEqual(unit.AssemblySlot, second.AssemblySlot);
            yield return WaitUntil(() => second.State == UnitState.Ready, 60f, "second deployment");
            Assert.Greater(Vector3.Distance(unit.transform.position, second.transform.position), def.footprintRadius * 1.5f, "no overlap");

            // ---- selection by a screen click, then a move order
            controller.HoverExitGrace = 0.2f;
            controller.CloseImmediately();
            yield return Frames(2);
            UnitSelectionController selection = UnitSelectionController.Instance;
            Assert.IsNotNull(selection, "created with the unit system");
            UnitSelectionController.AutoInput = false;
            Look(cam, unit.transform.position, 4f);
            yield return Frames(1);
            Vector3 screen = cam.WorldToScreenPoint(unit.AimPoint);
            Assert.AreSame(unit, selection.HandlePrimaryClick(cam, new Vector2(screen.x, screen.y)), "a click selects the tank");
            TroopGroups.Group group = TroopGroups.GroupOf(unit);
            Assert.IsNotNull(group, "the produced tank joined a troop group");
            Assert.IsTrue(unit.IsSelected);
            foreach (GroundUnit m in group.Members) Assert.IsTrue(m.IsSelected, "a click selects the tank's whole group");
            Assert.IsTrue(unit.SelectionRing == null || !unit.SelectionRing.gameObject.activeSelf, "no ring per grouped vehicle");
            selection.Indicator.Rebuild(cam);
            Assert.AreEqual(1, selection.Indicator.VisibleCount, "one group selection indicator");
            Vector3 dest = unit.transform.position + route.forward * 3f;
            Assert.IsTrue(selection.CommandMove(dest));
            GroupMovement.Formation march = GroupMovement.FormationOf(unit);
            Assert.IsNotNull(march, "the group marches as one formation");
            var finals = group.Members.ToDictionary(m => m, m => march.Finals[march.IndexOf(m)]);
            float pitch = march.Pitch;
            yield return WaitUntil(() => GroupMovement.FormationOf(unit) == null, 60f, "move order");
            foreach (GroundUnit m in group.Members)
            {
                Assert.IsFalse(m.Mover.IsMoving);
                Assert.AreEqual(0f, Vector2.Distance(new Vector2(m.transform.position.x, m.transform.position.z),
                    new Vector2(finals[m].x, finals[m].z)), 0.12f, m.name + " reached its place in the block");
                Assert.Less(Vector3.Distance(m.transform.position, dest), 2.5f * pitch, "the block stands at the destination");
            }

            Assert.AreEqual(-1, unit.AssemblySlot, "left the formation slot");

            // ---- combat: a hostile tank within range is engaged by the turret and destroyed
            // The hostile fixtures stand beside the Home Base deployment area, inside the Home Base's own L1 Flak band (8-10 from its
            // centre since the 2026-12-12 range correction; measured 9.75). That Flak would shoot them (20 per shot) and
            // confound this TROOP-weapon check, so Flak fire is off for the combat segment; TearDown restores it.
            FlakFireControl.Enabled = false;
            GroundUnit enemy = Object.Instantiate(def.prefab, unit.transform.position + route.right * 5f, Quaternion.identity).GetComponent<GroundUnit>();
            enemy.Initialize(def, "ENEMY_TEST");
            enemy.Mover.SnapToGround();
            enemy.Weapon.enabled = false;
            int shots0 = unit.Weapon.ShotsFired + second.Weapon.ShotsFired;
            int flakShots0 = FlakFireControl.Shots;
            BaseController homeBase = Object.FindObjectsByType<BaseController>(FindObjectsInactive.Exclude).FirstOrDefault(c => c.IsHomeBase);
            float enemyFromHome = homeBase != null ? Vector3.Distance(enemy.transform.position, homeBase.transform.position) : -1f;
            yield return WaitUntil(() => enemy == null || !enemy.IsAlive, 30f, "enemy destroyed");
            Assert.Greater(unit.Weapon.ShotsFired + second.Weapon.ShotsFired, shots0,
                $"the tanks fired (Flak shots meanwhile {FlakFireControl.Shots - flakShots0}, enemy {enemyFromHome:0.00} from the Home Base centre)");
            Assert.AreEqual(100f, def.MaxHealth);
            Assert.IsTrue(unit.IsAlive && second.IsAlive);

            // ---- Heli-type base: the option is not displayed, a direct request is refused without charge
            BaseController heli = Object.FindObjectsByType<BaseFoundation>(FindObjectsInactive.Exclude)
                .Where(f => f.BaseType.StartsWith("Heli")).Select(f => f.GetComponent<BaseController>())
                .FirstOrDefault(c => c != null && c.GetComponent<BaseInteractionTarget>() != null);
            if (heli != null)
            {
                long ironBefore = Bal(resources, ResourceType.Iron);
                Assert.AreEqual(UnitProductionResult.BaseTypeNotAllowed, UnitProductionRules.TryStartOnLine(heli, def));
                Assert.AreEqual(ironBefore, Bal(resources, ResourceType.Iron));
                Assert.IsNull(UnitProductionRules.GetQueue(heli));
                controller.HoverExitGrace = 1e6f;
                // 2026-12-10: only the player's own bases show the menu, so the Heli base is captured first (existing
                // debug ownership API); the check stays the same: the option is hidden for the base TYPE.
                Assert.IsTrue(DebugOwnership.TryAssignToPlayer(heli, out string ownError), ownError);
                Invoke(controller, "Open", heli.GetComponent<BaseInteractionTarget>());
                yield return Frames(3);
                Assert.IsFalse(option.Icon.gameObject.activeSelf, $"not displayed at a {heli.GetComponent<BaseFoundation>().BaseType} base");
                option.Cell.Click();
                Assert.AreEqual(UnitProductionResult.BaseTypeNotAllowed, option.LastClickResult);
                // Frames passed since ironBefore, so passive Iron replenishment may have added to it; a charge would remove 300,000.
                Assert.GreaterOrEqual(Bal(resources, ResourceType.Iron), ironBefore, "the refused click charged nothing");
            }
            else
            {
                Debug.Log("PanzerkampfwagenPlayModeTests: no Heli-type base in this world; the edit-mode tests cover every type.");
            }

            UnitSelectionController.AutoInput = true;
            view.ScreenSizeOverride = null;
            Time.timeScale = 1f;
            yield return new ExitPlayMode();
        }
    }
}
