using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Ironveil.Economy;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace Ironveil.BaseMenu.Tests
{
    /// <summary>
    /// Fix 6 (2026-12-18): the menu of a CAPTURED base offers the same options as the Home Base's. In the real scenes, one
    /// base of every type is captured by an APC (real capture order, entry and wait) and its menu opened with a real mouse:
    /// every building box is shown with the base's own level, and the troop boxes are exactly those the eligibility table
    /// allows there (none at the Heli types, whose production is pending). Purchases and orders clicked there change that
    /// base only. With IRONVEIL_CAPTURE_DIR set, every menu is rendered there.
    /// </summary>
    public class CapturedBaseMenuPlayModeTests
    {
        private const string TruckPath = "Assets/Data/Units/WW2/Support Vehicles/Conquest Truck.asset";
        private static readonly string[] Types = { "Tank", "Air", "Naval", "Rail", "Air Naval", "Air Rail", "Heli", "Heli Naval", "Heli Rail" };

        private Mouse mouse;

        private static IEnumerator Frames(int n) { for (int i = 0; i < n; i++) yield return null; }

        private static IEnumerator Seconds(float s)
        {
            float end = Time.realtimeSinceStartup + s;
            while (Time.realtimeSinceStartup < end) yield return null;
        }

        private static IEnumerator Until(System.Func<bool> done, float timeout, string what)
        {
            float end = Time.realtimeSinceStartup + timeout;
            while (!done())
            {
                if (Time.realtimeSinceStartup > end) Assert.Fail("timed out: " + what);
                yield return null;
            }
        }

        private static string TypeOf(BaseController b) => b.GetComponent<BaseFoundation>()?.BaseType;

        private static BaseController[] Bases() => Object.FindObjectsByType<BaseController>(FindObjectsInactive.Exclude);

        private static T[] Options<T>() where T : MonoBehaviour => Object.FindObjectsByType<T>(FindObjectsInactive.Include);

        private static bool Shown(Image icon) => icon != null && icon.gameObject.activeInHierarchy && icon.enabled && icon.sprite != null;

        private static BaseMenuBuildingUpgradeOption Building(BuildingType type) =>
            Options<BaseMenuBuildingUpgradeOption>().Single(o => o.CurrentQuote.type == type && !o.CurrentQuote.isMax);

        private void Point(Vector2 p) => InputSystem.QueueStateEvent(mouse, new MouseState { position = p });

        private IEnumerator LeaveMenu()
        {
            Point(new Vector2(3f, 3f));
            yield return Until(() => !BaseMenuController.Instance.IsMenuVisible, 10f, "menu closed");
        }

        /// <summary>Points the real mouse at the centre of <paramref name="b"/> until its menu is open.</summary>
        private IEnumerator OpenMenu(BaseController b)
        {
            yield return LeaveMenu();
            var explorer = Object.FindAnyObjectByType<ExplorerCameraController>();
            if (explorer != null) explorer.FocusOn(b.transform.position);
            else
            {
                Object.FindAnyObjectByType<RTSMainCamera>().enabled = false; // framed by the test instead
                Camera.main.orthographicSize = 12f;
                Camera.main.transform.position = b.transform.position - Camera.main.transform.forward * 200f;
            }

            yield return Frames(60);
            Point(Camera.main.WorldToScreenPoint(b.transform.position));
            yield return Until(() => BaseMenuController.Instance.SelectedContext?.Controller == b && BaseMenuView.Instance.IsShown, 10f, "menu of " + b.BaseId);
            yield return Frames(3);
        }

        /// <summary>Destroys the Flaks and captures <paramref name="b"/> with an APC through the game's capture order.</summary>
        private static IEnumerator Capture(BaseController b, UnitDefinition truck)
        {
            foreach (FlakHealth f in BaseCombatState.For(b).Flaks.ToList()) f.TakeDamage(f.CurrentHitPoints + 1f, null);
            Assert.IsTrue(UnitDeployment.TryGetExitRoute(b, truck, out TroopExitRoute route));
            // At the entrance (the drive across the map is ApcCaptureTests' subject): where an ordinary route to it ends.
            var way = new List<Vector3>();
            GroundNavigation.PlanRoute(route.exit + (route.exit - route.spawn).normalized * 10f, route.exit, truck.footprintRadius, way);
            GroundUnit apc = Object.Instantiate(truck.prefab, way[way.Count - 1], Quaternion.Euler(0f, route.yaw + 180f, 0f)).GetComponent<GroundUnit>();
            apc.Initialize(truck, BaseController.PlayerOwnerId);
            Assert.AreEqual(CaptureOrderResult.Accepted, ConquestCapture.Order(apc, b), b.BaseId);
            yield return Until(() => b.IsPlayerOwned, 40f, "capture of " + b.BaseId);
            Assert.AreEqual(2, BaseConstruction.GetDefence(b).ConstructedCount, "two starting Flaks");
            Assert.IsFalse(b.IsHomeBase, "no Home Base privileges");
        }

        /// <summary>The open menu of <paramref name="b"/> offers every building box and exactly its eligible troops.</summary>
        private static void AssertOptions(BaseController b)
        {
            string at = TypeOf(b) + " " + b.BaseId;
            BaseMenuBuildingUpgradeOption[] buildings = Options<BaseMenuBuildingUpgradeOption>();
            Assert.AreEqual(14, buildings.Length, "building boxes");
            foreach (BaseMenuBuildingUpgradeOption o in buildings)
            {
                BuildingUpgradeQuote q = o.CurrentQuote;
                Assert.IsTrue(Shown(o.Icon), $"{at}: {q.type} box shown");
                Assert.AreEqual(BuildingUpgrades.CurrentLevel(b, q.type), q.currentLevel, $"{at}: {q.type} level of this base");
                Assert.AreEqual(BuildingUpgradeResult.Available, q.status, $"{at}: {q.type}{(q.isMax ? " MAX" : "")}");
            }

            Assert.IsTrue(Shown(Options<BaseMenuFlakBuildOption>().Single().Icon), at + ": Build Flak");
            Assert.IsTrue(Shown(Options<BaseMenuFlakUpgradeOption>().Single().Icon), at + ": Upgrade Flaks");
            Assert.AreEqual(FlakConstructionResult.Available, BaseConstruction.EvaluateFlakConstruction(b).status, at);
            foreach (BaseMenuServiceOption o in Options<BaseMenuServiceOption>()) Assert.IsTrue(Shown(o.Icon), $"{at}: {o.Kind}");

            // Heli, Heli Naval, Heli Rail: no troops, and the menu says so.
            BaseMenuTroopNotice notice = Options<BaseMenuTroopNotice>().Single();
            Assert.AreEqual(TypeOf(b).StartsWith("Heli"), notice.IsShown, at + ": troop production message");
            if (notice.IsShown)
            {
                Assert.AreEqual("Troop production not available for this base type yet.", notice.Text.text);
                var corners = new Vector3[4];
                notice.Banner.GetWorldCorners(corners);
                Rect panel = BaseMenuView.Instance.PanelScreenRect;
                Assert.IsTrue(panel.Contains(corners[0]) && panel.Contains(corners[2]), at + ": message inside the menu");
                Assert.IsTrue(corners[0].x >= 0f && corners[0].y >= 0f && corners[2].x <= Screen.width && corners[2].y <= Screen.height, at + ": on screen");
                Assert.AreEqual(notice.Text.text.Length, notice.Text.cachedTextGenerator.characterCountVisible, at + ": whole message drawn");
            }

            BaseMenuUnitProductionOption[] troops = Options<BaseMenuUnitProductionOption>();
            Assert.Greater(troops.Length, 30);
            foreach (BaseMenuUnitProductionOption o in troops)
            {
                Assert.AreEqual(UnitEligibility.IsEligible(b, o.Definition), Shown(o.Icon), $"{at}: {o.Definition.displayName} shown as the eligibility table says");
                if (Shown(o.Icon)) Assert.That(o.CurrentQuote.status, Is.EqualTo(UnitProductionResult.Available).Or.EqualTo(UnitProductionResult.StorageInsufficient), $"{at}: {o.Definition.displayName}");
            }

            int shown = troops.Count(o => Shown(o.Icon));
            string type = TypeOf(b);
            int expected = type.StartsWith("Heli") ? 0 : type == "Tank" ? troops.Length : troops.Length - 1; // Breda 501: Tank bases only
            Assert.AreEqual(expected, shown, at + ": troop boxes");
        }

        /// <summary>Building levels, Flak level, production and orders of a base, as text.</summary>
        private static string State(BaseController b)
        {
            BaseFlakDefence d = BaseConstruction.GetDefence(b);
            BaseProductionQueue q = ProductionQueueManager.GetQueue(b);
            string levels = string.Join(",", Options<BaseMenuBuildingUpgradeOption>().Where(o => !o.CurrentQuote.isMax)
                .Select(o => o.CurrentQuote.type).OrderBy(t => t).Select(t => t + "=" + BuildingUpgrades.CurrentLevel(b, t)));
            return $"{b.BaseId} {levels} flaks {d.ConstructedCount} L{d.FlakLevel} queue {(q != null ? q.UsedUnits : 0)} troops {UnitProductionRules.GetQueue(b)?.Count ?? 0}";
        }

        /// <summary>Buys a building upgrade, a free building, a troop and a Flak through the boxes of the open menu.</summary>
        private IEnumerator BuyAndProduce(BaseController b, BaseController home)
        {
            string at = TypeOf(b) + " " + b.BaseId;
            ResourceManager res = ResourceManager.Instance;
            Dictionary<BaseController, string> others = Bases().Where(x => x.IsPlayerOwned && x != b).ToDictionary(x => x, State);
            Assert.IsTrue(others.ContainsKey(home));

            res.TryGetBalance(ResourceType.Gold, out long gold);
            BaseMenuBuildingUpgradeOption power = Building(BuildingType.PowerPlant);
            long price = power.CurrentQuote.cost.gold;
            power.Cell.Click();
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, power.LastClickResult, at + ": " + power.LastFeedback);
            Assert.AreEqual(2, BuildingUpgrades.CurrentLevel(b, BuildingType.PowerPlant), at);
            res.TryGetBalance(ResourceType.Gold, out long goldAfter);
            Assert.AreEqual(gold - price, goldAfter, at + ": the player's Gold paid for it");

            BaseMenuBuildingUpgradeOption optimiser = Building(BuildingType.ResourceOptimiser);
            optimiser.Cell.Click();
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, optimiser.LastClickResult, at + ": " + optimiser.LastFeedback);
            Assert.AreEqual(1, BuildingUpgrades.CurrentLevel(b, BuildingType.ResourceOptimiser), at);

            if (!TypeOf(b).StartsWith("Heli"))
            {
                BaseMenuUnitProductionOption troop = Options<BaseMenuUnitProductionOption>()
                    .First(o => o.CurrentQuote.status == UnitProductionResult.Available && ProductionQueueRules.UsesSharedQueue(o.Definition));
                troop.Cell.Click();
                Assert.AreEqual(UnitProductionResult.Started, troop.LastClickResult, at + ": " + troop.LastFeedback);
                yield return Frames(3);
                Assert.IsTrue(ProductionQueueManager.IsActiveItem(b, troop.Definition), at + ": in production at this base");
                Assert.AreEqual(1, UnitProductionRules.GetQueue(b).Count, at);
                // The queue window belongs to this base too.
                BaseMenuProductionQueueOption box10 = Options<BaseMenuProductionQueueOption>().Single();
                box10.Cell.Click();
                yield return Frames(2);
                Assert.IsTrue(box10.Window.IsOpen, at);
                Assert.AreSame(troop.Definition, box10.Window.SelectedTroop, at + ": its queue window shows its production");
                box10.Window.Close();
            }
            else
            {
                BaseMenuFlakBuildOption flak = Options<BaseMenuFlakBuildOption>().Single();
                flak.Cell.Click();
                Assert.AreEqual(FlakConstructionResult.Started, flak.LastClickResult, at + ": " + flak.LastFeedback);
                yield return Frames(3);
                Assert.IsTrue(ProductionQueueManager.IsActiveItem(b, null), at + ": Flak under construction at this base");
            }

            foreach (KeyValuePair<BaseController, string> o in others) Assert.AreEqual(o.Value, State(o.Key), at + ": no other base changed");
        }

        private static void Render(string name)
        {
            string dir = System.Environment.GetEnvironmentVariable("IRONVEIL_CAPTURE_DIR");
            if (string.IsNullOrEmpty(dir)) return;
            Directory.CreateDirectory(dir);
            Camera cam = Camera.main;
            Canvas canvas = BaseMenuView.Instance.Canvas;
            CanvasScaler scaler = canvas.GetComponent<CanvasScaler>();
            int w = Screen.width * 2, h = Screen.height * 2;
            var rt = new RenderTexture(w, h, 24);
            RenderTexture previousActive = RenderTexture.active, previousTarget = cam.targetTexture;
            cam.targetTexture = rt;
            scaler.scaleFactor = 2f;
            canvas.renderMode = RenderMode.ScreenSpaceCamera;
            canvas.worldCamera = cam;
            canvas.planeDistance = cam.nearClipPlane + 0.05f;
            Canvas.ForceUpdateCanvases();
            cam.Render();
            cam.Render(); // the first render into a new target can return stale memory in batch mode
            RenderTexture.active = rt;
            var tex = new Texture2D(w, h, TextureFormat.RGB24, false);
            tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
            tex.Apply();
            File.WriteAllBytes(Path.Combine(dir, name.Replace(" ", "_") + ".png"), tex.EncodeToPNG());
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.worldCamera = null;
            scaler.scaleFactor = 1f;
            cam.targetTexture = previousTarget;
            RenderTexture.active = previousActive;
            Object.Destroy(tex);
            rt.Release();
        }

        [UnityTest]
        [Timeout(900000)]
        public IEnumerator EveryCapturedBaseType_OffersItsOptions_AndOrdersAffectOnlyThatBase(
            [Values("Ironveil - World Explorer", "Ironveil - MainBuild")] string sceneName)
        {
            yield return new EnterPlayMode();
            LogAssert.ignoreFailingMessages = true;
            string path = "Assets/Scenes/" + sceneName + ".unity";
            Scene scene = EditorSceneManager.LoadSceneInPlayMode(path, new LoadSceneParameters(LoadSceneMode.Single));
            bool explorer = sceneName.Contains("Explorer");
            if (explorer) yield return Ironveil.WorldGeneration.Tests.WorldGenerationTestUtil.WaitForFinalWorld(scene, path);
            yield return Until(() => (!explorer || Object.FindAnyObjectByType<ExplorerWorldManager>()?.IsReady == true) && BaseRegistry.Count > 300 &&
                                     PlayerHomeBase.HasHomeBase && BaseMenuView.Instance != null && BaseMenuView.Instance.IsBuilt, 240f, "world ready");
            yield return Frames(60);

            InputSettings.BackgroundBehavior oldBackground = InputSystem.settings.backgroundBehavior;
            InputSettings.EditorInputBehaviorInPlayMode oldEditor = InputSystem.settings.editorInputBehaviorInPlayMode;
            try
            {
                InputSystem.settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
                InputSystem.settings.editorInputBehaviorInPlayMode = InputSettings.EditorInputBehaviorInPlayMode.AllDeviceInputAlwaysGoesToGameView;
                mouse = InputSystem.AddDevice<Mouse>("Fix 6 Test Mouse");
                mouse.MakeCurrent();
                BaseController home = PlayerHomeBase.Current;
                Assert.IsTrue(ResourceManager.Instance.Ledger.TryAddAboveCapacity(ResourceType.Gold, 5000, out _));
                UnitDefinition truck = AssetDatabase.LoadAssetAtPath<UnitDefinition>(TruckPath);

                yield return OpenMenu(home);
                AssertOptions(home);
                Render(sceneName + " Home");
                string homeBefore = State(home);

                BaseController first = null;
                foreach (string type in Types)
                {
                    BaseController b = Bases().Where(x => x.OwnerId == BaseController.NpcEnemyOwnerId && TypeOf(x) == type)
                        .OrderBy(x => (x.transform.position - home.transform.position).sqrMagnitude).FirstOrDefault();
                    Assert.IsNotNull(b, "an enemy base of type " + type);
                    yield return Capture(b, truck);
                    // The same resources for every type (production spends them).
                    foreach (ResourceType r in new[] { ResourceType.Iron, ResourceType.Aluminium, ResourceType.Fuel, ResourceType.Concrete })
                        if (ResourceManager.Instance.TryGetCapacity(r, out long cap) && ResourceManager.Instance.TryGetBalance(r, out long have) && cap > have)
                            ResourceManager.Instance.Ledger.TryAdd(r, cap - have, out _);
                    yield return OpenMenu(b);
                    AssertOptions(b);
                    Render(sceneName + " captured " + type);
                    yield return BuyAndProduce(b, home);
                    Debug.Log($"[Fix 6] {sceneName}: captured {State(b)}");
                    first = first != null ? first : b;
                }

                // Home Base and captured base in turn: each menu shows its own levels.
                yield return OpenMenu(home);
                AssertOptions(home);
                Assert.AreEqual(homeBefore, State(home), "nothing was bought or queued at the Home Base");
                yield return OpenMenu(first);
                Assert.AreEqual(2, Building(BuildingType.PowerPlant).CurrentQuote.currentLevel);

                // Lost: the menu closes and its production is cleared. Captured again: the menu is back with the base's levels.
                first.SetOwner(BaseController.NpcEnemyOwnerId);
                yield return Frames(2);
                Assert.IsFalse(BaseMenuController.Instance.IsMenuVisible, "an enemy base has no menu");
                Assert.IsFalse(ProductionQueueManager.HasAnyProduction(first), "the lost base's production is cleared");
                yield return Seconds(1f);
                Assert.IsFalse(BaseMenuController.Instance.IsMenuVisible, "and it does not come back");
                yield return Capture(first, truck);
                yield return OpenMenu(first);
                Assert.AreEqual(Options<BaseMenuUnitProductionOption>().Length, Options<BaseMenuUnitProductionOption>().Count(o => Shown(o.Icon)), "recaptured Tank base: every troop");
                Assert.AreEqual(2, Building(BuildingType.PowerPlant).CurrentQuote.currentLevel, "the base keeps its buildings");
                Assert.AreEqual(homeBefore, State(home));
            }
            finally
            {
                if (mouse != null) InputSystem.RemoveDevice(mouse);
                mouse = null;
                InputSystem.settings.backgroundBehavior = oldBackground;
                InputSystem.settings.editorInputBehaviorInPlayMode = oldEditor;
            }

            yield return new ExitPlayMode();
        }
    }
}
