using System.Collections;
using System.Collections.Generic;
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
    /// Play Mode, REAL scenes (World Explorer and MainBuild): the five Row 5 heavy tank options of the real Base
    /// Management Menu on the Home Base. For each troop: the option is bootstrap-created in Row 5 at its box with its
    /// rendered artwork; its card shows the shared eight statistics plus range, sight, speed and reload; a click charges
    /// the exact Iron, Aluminium, MP and Fuel; production completes after its exact time with the imported model; the
    /// vehicle deploys on the real terrain, and then destroys a hostile TEST ground target held behind it: the four
    /// turreted tanks traverse their turret (~180 deg) without turning the hull, the T28 turns its WHOLE body (~180 deg)
    /// and has no turret.
    /// </summary>
    public class HeavyTanksPlayModeTests
    {
        private const string WorldExplorerPath = "Assets/Scenes/Ironveil - World Explorer.unity";
        private const string MainBuildPath = "Assets/Scenes/Ironveil - MainBuild.unity";
        private const float TimeoutSeconds = 240f;
        private static readonly string[] DefinitionPaths =
        {
            "Assets/Data/Units/WW2/Heavy Tanks/King Tiger.asset",
            "Assets/Data/Units/WW2/Heavy Tanks/Tiger I.asset",
            "Assets/Data/Units/WW2/Heavy Tanks/Churchill IV.asset",
            "Assets/Data/Units/WW2/Super Heavy Tanks/Panzer VIII Maus.asset",
            "Assets/Data/Units/WW2/Super Heavy Tank Destroyers/T28.asset",
        };

        public static IEnumerable<string> Scenes => new[] { WorldExplorerPath, MainBuildPath };

        private static void Invoke(BaseMenuController c, string method, BaseInteractionTarget t) =>
            typeof(BaseMenuController).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(c, new object[] { t });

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

        [UnityTest]
        public IEnumerator HeavyTanks_ProducedFromRow5_Deploy_DestroyATargetBehind_TurretOrWholeBody([ValueSource(nameof(Scenes))] string scenePath)
        {
            yield return new EnterPlayMode();
            LogAssert.ignoreFailingMessages = true;
            Scene scene = EditorSceneManager.LoadSceneInPlayMode(scenePath, new LoadSceneParameters(LoadSceneMode.Single));
            yield return Ironveil.WorldGeneration.Tests.WorldGenerationTestUtil.WaitForFinalWorld(scene, scenePath);

            float start = Time.realtimeSinceStartup;
            BaseController home = null;
            int stable = 0;
            while (stable < 30)
            {
                yield return null;
                if (Time.realtimeSinceStartup - start > TimeoutSeconds) Assert.Fail(scenePath + " did not settle");
                home = Object.FindObjectsByType<BaseController>(FindObjectsInactive.Exclude).FirstOrDefault(c => c.IsHomeBase);
                BaseFlakDefence d = home != null ? BaseConstruction.GetDefence(home) : null;
                stable = d != null && d.InitialStateApplied && BaseMenuView.Instance != null && BaseMenuView.Instance.IsBuilt ? stable + 1 : 0;
            }

            BaseMenuController controller = BaseMenuController.Instance;
            BaseMenuView view = BaseMenuView.Instance;
            ResourceManager resources = ResourceManager.Instance;
            Assert.IsTrue(home.IsPlayerOwned);
            view.ScreenSizeOverride = new Vector2(1600f, 900f);
            controller.HoverExitGrace = 1e6f;
            Invoke(controller, "Open", home.GetComponent<BaseInteractionTarget>());
            yield return Frames(3);
            Assert.IsTrue(view.IsShown);

            const int heavyRow = 4;
            Assert.AreEqual(BaseMenuCategory.Heavy, view.Layout.rows[heavyRow].category, "Row 5 = Heavy");
            for (int i = 0; i < DefinitionPaths.Length; i++)
            {
                var def = AssetDatabase.LoadAssetAtPath<UnitDefinition>(DefinitionPaths[i]);
                Assert.IsNotNull(def, DefinitionPaths[i]);
                string n = def.displayName;
                BaseMenuUnitProductionOption option = Object.FindObjectsByType<BaseMenuUnitProductionOption>(FindObjectsInactive.Include)
                    .SingleOrDefault(o => o.Definition == def);
                Assert.IsNotNull(option, n + ": BaseMenuBootstrap adds the option");
                Assert.IsTrue(option.TryBind());
                Assert.AreSame(view.GetSlot(heavyRow, view.Layout.rows[heavyRow].firstSlotColumn + i), option.Cell, $"{n}: Row 5 Box {i + 1}");
                yield return Frames(2);
                Assert.IsTrue(option.Icon.gameObject.activeSelf, n + ": displayed at the Tank Home Base");
                Assert.AreSame(def.artwork, option.Icon.sprite);

                foreach (UnitCost c in def.costs)
                    Assert.IsTrue(resources.Ledger.TryAddAboveCapacity(c.resource, c.amount, out ResourceTransactionResult r), r.ToString());
                UnitProductionQuote quote = UnitProductionRules.Evaluate(home, def, resources);
                Assert.AreEqual(UnitProductionResult.Available, quote.status, n + ": " + quote.status);
                var rows = new List<KeyValuePair<string, string>>();
                BaseMenuUnitProductionOption.BuildContent(def, quote, resources, home.BaseName, home.BaseId, null, rows);
                CollectionAssert.AreEqual(BaseMenuUnitProductionOption.CardStatLabels.Concat(BaseMenuUnitProductionOption.HeavyCardExtraLabels).ToArray(),
                    rows.Take(12).Select(r => r.Key).ToArray(), n + " card");

                long iron = Bal(resources, ResourceType.Iron), al = Bal(resources, ResourceType.Aluminium);
                long mp = Bal(resources, ResourceType.Military), fuel = Bal(resources, ResourceType.Fuel);
                option.Cell.Click();
                Assert.AreEqual(UnitProductionResult.Started, option.LastClickResult, n + ": " + option.LastFeedback);
                Assert.AreEqual(iron - def.CostOf(ResourceType.Iron), Bal(resources, ResourceType.Iron), n);
                Assert.AreEqual(al - def.CostOf(ResourceType.Aluminium), Bal(resources, ResourceType.Aluminium), n);
                Assert.AreEqual(mp - def.CostOf(ResourceType.Military), Bal(resources, ResourceType.Military), n + " MP");
                Assert.AreEqual(fuel - def.CostOf(ResourceType.Fuel), Bal(resources, ResourceType.Fuel), n + " Fuel");

                BaseUnitProduction queue = UnitProductionRules.GetQueue(home);
                GroundUnit unit = null;
                System.Action<BaseUnitProduction, GroundUnit> onProduced = (q, u) => unit = u;
                BaseUnitProduction.UnitProduced += onProduced;
                Assert.AreEqual(0, queue.Tick(def.productionSeconds - 0.25), n + ": not before its time");
                Assert.AreEqual(1, queue.Tick(0.25), n + $": {def.productionSeconds} s");
                BaseUnitProduction.UnitProduced -= onProduced;
                Assert.IsNotNull(unit);
                Assert.AreSame(def, unit.Definition);
                Assert.AreEqual(def.HasFixedGun, unit.Turret.IsFixedMount, n);

                Time.timeScale = 8f;
                yield return WaitUntil(() => unit.State == UnitState.Ready, 90f, n + " deployment");
                Time.timeScale = 1f;
                Assert.AreSame(def, TroopGroups.GroupOf(unit).Kind, n + ": own group");
                Assert.AreEqual(def.groupSize, TroopGroups.GroupOf(unit).Size, n);
                foreach (Renderer rr in unit.GetComponentsInChildren<Renderer>())
                    if (!(rr is LineRenderer)) Assert.IsNotNull(rr.sharedMaterial, n + ": " + rr.name + " material");

                // TEST FIXTURE ONLY: a hostile ground target held behind the vehicle (three of its maximum shots to destroy).
                UnitDefinition targetDef = Object.Instantiate(AssetDatabase.LoadAssetAtPath<UnitDefinition>("Assets/Data/Units/WW2/Light Tanks/Panzerkampfwagen 35t.asset"));
                targetDef.name = targetDef.displayName = "Test Ground Target";
                targetDef.unitId = "test_ground_target";
                targetDef.armour = def.firepowerMax * 2.5f;
                Vector3 centre = unit.transform.position;
                Vector3 back = -unit.transform.forward;
                GroundUnit target = Object.Instantiate(targetDef.prefab, centre + back * 5f, Quaternion.identity).GetComponent<GroundUnit>();
                target.Initialize(targetDef, "ENEMY_GROUND_TEST");
                target.Weapon.enabled = false;
                Quaternion hull = unit.transform.rotation;
                float maxTurretYaw = 0f, maxHullTurn = 0f;
                float limit = Time.realtimeSinceStartup + 60f;
                Time.timeScale = 4f;
                while (target != null && target.IsAlive)
                {
                    if (Time.realtimeSinceStartup > limit) Assert.Fail(n + ": the target was not destroyed");
                    if (target != null) target.transform.position = centre + back * 5f; // held directly behind (live position)
                    maxTurretYaw = Mathf.Max(maxTurretYaw, Mathf.Abs(unit.Turret.LocalYaw));
                    maxHullTurn = Mathf.Max(maxHullTurn, Quaternion.Angle(hull, unit.transform.rotation));
                    yield return null;
                }

                Time.timeScale = 1f;
                Assert.Greater(unit.Weapon.ShotsFired, 0, n + " fired");
                Assert.LessOrEqual(unit.Weapon.LastShotFirepower, def.firepowerMax + 0.01f, n);
                Assert.GreaterOrEqual(unit.Weapon.LastShotFirepower, def.firepower - 0.01f, n);
                if (def.HasFixedGun)
                {
                    Assert.IsNull(unit.Turret.Turret, n + ": no turret");
                    Assert.Greater(maxHullTurn, 160f, n + ": the whole vehicle turned to the target behind it");
                    Assert.AreEqual(0f, unit.Turret.LocalYaw, n + ": nothing traversed on the hull");
                }
                else
                {
                    Assert.Greater(maxTurretYaw, 160f, n + ": the turret turned to the target behind the vehicle");
                    Assert.Less(maxHullTurn, 1f, n + ": the hull did not turn to aim");
                }

                unit.Weapon.enabled = false; // the next troop is measured on its own
                Object.Destroy(targetDef);
            }

            controller.CloseImmediately();
            view.ScreenSizeOverride = null;
            Time.timeScale = 1f;
            yield return new ExitPlayMode();
        }
    }
}
