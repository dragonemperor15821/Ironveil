using System.Collections;
using System.Linq;
using System.Reflection;
using Ironveil.Economy;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace Ironveil.BaseMenu.Tests
{
    /// <summary>
    /// Play Mode test of Row 1 Boxes 3-6 in the REAL Base Management Menu of World Explorer (bootstrap-created menu,
    /// generated bases, the Home Base, the session's ResourceManager). Same method as the Box 1 Play Mode test:
    /// the menu is opened through the controller's own Open / Switch steps and clicks go through BaseMenuCell.Click.
    /// </summary>
    public class BuildingUpgradeOptionPlayModeTests
    {
        private const string WorldExplorerPath = "Assets/Scenes/Ironveil - World Explorer.unity";
        private const float TimeoutSeconds = 240f;

        private BaseMenuController _controller;
        private BaseMenuView _view;
        private ResourceManager _resources;

        private static void Invoke(BaseMenuController c, string method, BaseInteractionTarget t) =>
            typeof(BaseMenuController).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(c, new object[] { t });

        private static void FrameCamera(BaseController b)
        {
            Camera cam = Camera.main;
            Assert.IsNotNull(cam);
            foreach (MonoBehaviour m in cam.GetComponents<MonoBehaviour>())
                if (m.GetType().Name != "UniversalAdditionalCameraData") m.enabled = false;
            Assert.IsTrue(b.GetComponent<BaseInteractionTarget>().TryGetWorldBounds(out Bounds bounds));
            float r = Mathf.Max(1f, Mathf.Max(bounds.extents.x, bounds.extents.z));
            cam.transform.position = bounds.center + new Vector3(-0.45f, 0.75f, -0.85f).normalized * r * 3.5f;
            cam.transform.LookAt(bounds.center);
        }

        private void OpenOn(BaseController b)
        {
            FrameCamera(b);
            BaseInteractionTarget t = b.GetComponent<BaseInteractionTarget>();
            Assert.IsNotNull(t, b.BaseId + " has no interaction target");
            if (_controller.SelectedContext == null) Invoke(_controller, "Open", t);
            else Invoke(_controller, "Switch", t);
            Assert.AreSame(b, _controller.SelectedContext.Controller);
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

        private static IEnumerator WaitRealtime(float seconds)
        {
            float end = Time.realtimeSinceStartup + seconds;
            while (Time.realtimeSinceStartup < end) yield return null;
        }

        private long Bal(ResourceType r)
        {
            Assert.IsTrue(_resources.TryGetBalance(r, out long v));
            return v;
        }

        private static string Row(BaseMenuBuildingUpgradeOption o, string label)
        {
            foreach (Text[] r in o.Info.Rows)
                if (r[0].gameObject.activeInHierarchy && r[0].text == label) return r[1].text;
            return null;
        }

        [UnityTest]
        public IEnumerator Row1Boxes3To6_UpgradeAndRefresh_InTheRealMenu()
        {
            yield return new EnterPlayMode();
            LogAssert.ignoreFailingMessages = true;
            Scene scene = EditorSceneManager.LoadSceneInPlayMode(WorldExplorerPath, new LoadSceneParameters(LoadSceneMode.Single));
            yield return Ironveil.WorldGeneration.Tests.WorldGenerationTestUtil.WaitForFinalWorld(scene, WorldExplorerPath);

            float start = Time.realtimeSinceStartup;
            BaseController home = null, other = null;
            int stable = 0;
            while (stable < 30)
            {
                yield return null;
                if (Time.realtimeSinceStartup - start > TimeoutSeconds) Assert.Fail("World Explorer did not settle");
                home = PlayerHomeBase.Current;
                other = Object.FindObjectsByType<BaseFlakDefence>(FindObjectsInactive.Exclude)
                    .Where(d => d.IsBound && d.InitialStateApplied && d.ConstructedCount == 2 && d.GetComponent<BaseInteractionTarget>() != null)
                    .Select(d => d.GetComponent<BaseController>()).Where(c => c != home)
                    .OrderBy(c => c.BaseId, System.StringComparer.Ordinal).FirstOrDefault();
                bool ready = home != null && other != null && home.GetComponent<BaseFlakDefence>() != null &&
                             home.GetComponent<BaseFlakDefence>().InitialStateApplied && BaseMenuView.Instance != null && BaseMenuView.Instance.IsBuilt;
                stable = ready ? stable + 1 : 0;
            }

            _controller = BaseMenuController.Instance;
            _view = BaseMenuView.Instance;
            _resources = ResourceManager.Instance;
            Assert.IsNotNull(_resources);

            BaseMenuBuildingUpgradeOption[] all = Object.FindObjectsByType<BaseMenuBuildingUpgradeOption>(FindObjectsInactive.Include);
            Assert.AreEqual(14, all.Length, "BaseMenuBootstrap adds Row 1 Boxes 3-6 and 7-9 and Row 2 Boxes 1-7 once each");
            BaseMenuBuildingUpgradeOption[] paired = all.Where(x => BuildingUpgradeRules.IsPairedInstallation(x.BuildingType)).ToArray();
            Assert.AreEqual(3, paired.Length, "Row 2 Boxes 4-6");
            int pairedColumn = 3;
            foreach (BuildingType t in BuildingUpgradeRules.Row2InstallationTypes)
            {
                BaseMenuBuildingUpgradeOption o3 = paired.Single(x => x.BuildingType == t);
                Assert.IsTrue(o3.TryBind(), t.ToString());
                Assert.AreSame(_view.GetSlot(1, pairedColumn++), o3.Cell, t + ": Row 2 cell");
            }
            BaseMenuBuildingUpgradeOption[] row2 = all.Where(x => BuildingUpgradeRules.IsConstructible(x.BuildingType)).ToArray();
            Assert.AreEqual(3, row2.Length, "Row 2 Boxes 1-3");
            int row2Column = 0;
            foreach (BuildingType t in BuildingUpgradeRules.Row2Types)
            {
                BaseMenuBuildingUpgradeOption o2 = row2.Single(x => x.BuildingType == t);
                Assert.IsTrue(o2.TryBind(), t.ToString());
                Assert.AreSame(_view.GetSlot(1, row2Column++), o2.Cell, t + ": Row 2 cell");
            }
            BaseMenuBuildingUpgradeOption[] options = all.Where(x => x.Mode == BuildingUpgradeMode.SingleLevel && !BuildingUpgradeRules.IsConstructible(x.BuildingType) &&
                                                                     !BuildingUpgradeRules.IsGroupInstallation(x.BuildingType)).ToArray();
            BaseMenuBuildingUpgradeOption[] maxOptions = all.Where(x => x.Mode == BuildingUpgradeMode.Max).ToArray();
            Assert.AreEqual(4, options.Length, "Boxes 3-6");
            Assert.AreEqual(3, maxOptions.Length, "Boxes 7-9");
            int column = 2;
            foreach (BuildingType t in BuildingUpgradeRules.UpgradableTypes)
            {
                BaseMenuBuildingUpgradeOption o = options.Single(x => x.BuildingType == t);
                Assert.IsTrue(o.TryBind(), t.ToString());
                Assert.AreSame(_view.GetSlot(0, column++), o.Cell, t + " cell");
            }

            int maxColumn = 6;
            foreach (BuildingType t in BuildingUpgradeRules.MaxUpgradeTypes)
            {
                BaseMenuBuildingUpgradeOption o = maxOptions.Single(x => x.BuildingType == t);
                Assert.IsTrue(o.TryBind(), t + " MAX");
                Assert.AreSame(_view.GetSlot(0, maxColumn++), o.Cell, t + " MAX cell");
            }

            BaseMenuFlakUpgradeOption box1 = Object.FindAnyObjectByType<BaseMenuFlakUpgradeOption>();
            BaseMenuFlakBuildOption box2 = Object.FindAnyObjectByType<BaseMenuFlakBuildOption>();
            Assert.AreSame(_view.GetSlot(0, 0), box1.Cell, "Box 1 unchanged");
            Assert.AreSame(_view.GetSlot(0, 1), box2.Cell, "Box 2 unchanged");

            typeof(BaseMenuController).GetField("hoverExitGrace", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(_controller, 1e6f);
            Time.timeScale = 0f;

            BaseMenuBuildingUpgradeOption military = options.Single(x => x.BuildingType == BuildingType.MilitaryCentral);
            BaseMenuBuildingUpgradeOption factory = options.Single(x => x.BuildingType == BuildingType.FactoryRefinery);
            BaseMenuBuildingUpgradeOption command = options.Single(x => x.BuildingType == BuildingType.BaseCommand);

            // ---- A neutral base never shows the player's base menu: it closes at once, nothing can be bought.
            // 2026-12-10 live-build fix: the base menu is shown ONLY for the player's own bases (BaseMenuController.IsMenuAllowed).
            Assert.IsFalse(other.IsPlayerOwned, "generated bases start neutral");
            long goldNeutral = Bal(ResourceType.Gold);
            OpenOn(other);
            yield return Frames(2);
            Assert.IsFalse(_controller.IsMenuVisible, "no menu on a neutral base");
            Assert.IsFalse(_view.IsShown, "no menu panel on a neutral base");
            Assert.AreEqual(goldNeutral, Bal(ResourceType.Gold));
            Assert.AreEqual(1, BuildingUpgrades.CurrentLevel(other, BuildingType.MilitaryCentral));

            // ---- Captured (existing debug ownership API): L1 image, hover shows 5 Gold; a click buys exactly one level.
            Assert.IsTrue(DebugOwnership.TryAssignToPlayer(other, out string ownError), ownError);
            OpenOn(other);
            yield return Frames(2);
            Assert.IsTrue(_view.IsShown, "the menu opens once the base is the player's");
            Assert.AreEqual(1, military.ShownLevel);
            Assert.AreSame(military.Config.ArtworkForLevel(1), military.Icon.sprite, "cell shows the current level");
            military.Cell.SetHovered(true);
            yield return Frames(1);
            Assert.IsTrue(military.Info.IsShown);
            Assert.AreEqual("UPGRADE MILITARY CENTRAL TO L2", military.Info.Title.text);
            Assert.AreEqual("L1 of 10", Row(military, "Current level"));
            Assert.AreEqual("5 Gold", Row(military, "Cost"));
            long gold = Bal(ResourceType.Gold);
            military.Cell.Click();
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, military.LastClickResult, military.LastFeedback);
            military.Cell.Click();
            Assert.AreNotEqual(BuildingUpgradeResult.Upgraded, military.LastClickResult, "duplicate click refused");
            Assert.AreEqual(gold - 5, Bal(ResourceType.Gold), "exactly 5 Gold, once");
            Assert.AreEqual(2, BuildingUpgrades.CurrentLevel(other, BuildingType.MilitaryCentral));
            yield return Frames(1);
            Assert.AreSame(military.Config.ArtworkForLevel(2), military.Icon.sprite, "cell refreshed to L2");
            Assert.AreEqual("L2 of 10", Row(military, "Current level"));

            // Up to the maximum through the real cell, then MAX LEVEL.
            for (int level = 2; level < 10; level++)
            {
                yield return WaitRealtime(military.Config.clickGuardSeconds + 0.05f);
                yield return Frames(1);
                military.Cell.Click();
                Assert.AreEqual(BuildingUpgradeResult.Upgraded, military.LastClickResult, $"L{level} -> L{level + 1}: {military.LastFeedback}");
            }

            yield return Frames(1);
            Assert.AreEqual(10, BuildingUpgrades.CurrentLevel(other, BuildingType.MilitaryCentral));
            Assert.AreEqual(gold - 45, Bal(ResourceType.Gold));
            Assert.AreSame(military.Config.ArtworkForLevel(10), military.Icon.sprite);
            Assert.IsTrue(military.MaxBadge.gameObject.activeSelf, "MAX LEVEL badge");
            Assert.AreEqual("MILITARY CENTRAL AT MAX LEVEL", military.Info.Title.text);
            yield return WaitRealtime(military.Config.clickGuardSeconds + 0.05f);
            military.Cell.Click();
            Assert.AreEqual(BuildingUpgradeResult.AtMaximumLevel, military.LastClickResult);
            Assert.AreEqual(gold - 45, Bal(ResourceType.Gold));
            military.Cell.SetHovered(false);

            // ---- Box 3 on the Home Base: L1 -> L2 costs materials, swaps the real model and raises storage.
            OpenOn(home);
            yield return Frames(2);
            Assert.AreEqual(1, factory.ShownLevel);
            long concrete = Bal(ResourceType.Concrete);
            Assert.IsTrue(_resources.TryGetCapacity(ResourceType.Concrete, out long capBefore));
            factory.Cell.SetHovered(true);
            yield return Frames(1);
            Assert.AreEqual("UPGRADE FACTORY TO L2", factory.Info.Title.text);
            Assert.AreEqual("+20,000 C, +12,000 I, +8,000 A, +2,000 F", Row(factory, "Home storage bonus"));
            Assert.AreEqual("1,250,000 (you " + ResourceHudFormat.Amount(Bal(ResourceType.Concrete)) + " / " + ResourceHudFormat.Amount(capBefore) + ")", Row(factory, "Concrete"), "menu shows the transaction price");
            Assert.AreEqual("Click to upgrade", Row(factory, "Availability"));
            long goldBefore = Bal(ResourceType.Gold);
            factory.Cell.Click();
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, factory.LastClickResult, factory.LastFeedback);
            Assert.AreEqual(2, BuildingUpgrades.FindModel(home, BuildingType.FactoryRefinery).BuildingLevel, "L2 model in the slot");
            Assert.AreEqual(concrete - 1_250_000, Bal(ResourceType.Concrete), "1,250,000 Concrete spent (time frozen: no replenishment)");
            Assert.IsTrue(_resources.TryGetCapacity(ResourceType.Concrete, out long capAfter));
            Assert.AreEqual(capBefore + 10_000, capAfter, "Home Factory bonus L1 -> L2 (+10,000), applied once");
            Assert.AreEqual("1,300,000", ResourceHudFormat.Amount(BuildingUpgrades.Evaluate(home, BuildingType.FactoryRefinery).cost.concrete), "next price is L2 -> L3");
            Assert.AreEqual(goldBefore, Bal(ResourceType.Gold), "no Gold for the Factory");
            yield return Frames(1);
            Assert.AreSame(factory.Config.ArtworkForLevel(2), factory.Icon.sprite);
            factory.Cell.SetHovered(false);

            // ---- Box 6 on the Home Base; Box 4 there is still L1 (levels are per base).
            command.Cell.SetHovered(true);
            yield return Frames(1);
            command.Cell.Click();
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, command.LastClickResult, command.LastFeedback);
            Assert.AreEqual(2, BuildingUpgrades.CurrentLevel(home, BuildingType.BaseCommand));
            Assert.AreEqual(1, BuildingUpgrades.CurrentLevel(home, BuildingType.MilitaryCentral));
            Assert.AreEqual(1, home.GetComponent<BaseFlakDefence>().FlakLevel, "Flaks untouched");
            Assert.AreEqual(2, home.GetComponent<BaseFlakDefence>().ConstructedCount);
            command.Cell.SetHovered(false);

            // ---- Boxes 7-9 (MAX).
            BaseMenuBuildingUpgradeOption maxMilitary = maxOptions.Single(x => x.BuildingType == BuildingType.MilitaryCentral);
            BaseMenuBuildingUpgradeOption maxPower = maxOptions.Single(x => x.BuildingType == BuildingType.PowerPlant);
            BaseMenuBuildingUpgradeOption maxFactory = maxOptions.Single(x => x.BuildingType == BuildingType.FactoryRefinery);

            // Box 9 on the Home Base: Factory at L2 (bought above) -> L5 for 75 Economy + 15 Gold, storage follows.
            Assert.AreEqual(2, BuildingUpgrades.CurrentLevel(home, BuildingType.FactoryRefinery));
            yield return WaitRealtime(maxFactory.Config.clickGuardSeconds + 0.05f);
            maxFactory.Cell.SetHovered(true);
            yield return Frames(1);
            Assert.AreEqual("MAX FACTORY TO L5", maxFactory.Info.Title.text);
            Assert.AreEqual("L2 of 5", Row(maxFactory, "Current level"));
            Assert.AreEqual("L5", Row(maxFactory, "Target level"));
            Assert.AreEqual("75 (you " + ResourceHudFormat.Amount(Bal(ResourceType.Economy)) + ")", Row(maxFactory, "Economy"));
            Assert.AreEqual("Click to max out", Row(maxFactory, "Availability"));
            Assert.AreSame(maxFactory.Config.ArtworkForLevel(5), maxFactory.Icon.sprite);
            long economy0 = Bal(ResourceType.Economy), gold0 = Bal(ResourceType.Gold), concrete0 = Bal(ResourceType.Concrete);
            Assert.IsTrue(_resources.TryGetCapacity(ResourceType.Concrete, out long cap0));
            maxFactory.Cell.Click();
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, maxFactory.LastClickResult, maxFactory.LastFeedback);
            maxFactory.Cell.Click();
            Assert.AreNotEqual(BuildingUpgradeResult.Upgraded, maxFactory.LastClickResult, "duplicate click refused");
            Assert.AreEqual(economy0 - 75, Bal(ResourceType.Economy), "75 Economy, once");
            Assert.AreEqual(gold0 - 15, Bal(ResourceType.Gold), "15 Gold, once");
            Assert.AreEqual(concrete0, Bal(ResourceType.Concrete), "no materials");
            Assert.AreEqual(5, BuildingUpgrades.FindModel(home, BuildingType.FactoryRefinery).BuildingLevel, "L5 model in the slot");
            Assert.IsTrue(_resources.TryGetCapacity(ResourceType.Concrete, out long cap1));
            Assert.AreEqual(cap0 + 50_500, cap1, "Home Factory L2 -> L5: +30,000 Home bonus +20,500 L5 contribution, once");
            yield return Frames(1);
            Assert.AreEqual("FACTORY MAXED OUT", maxFactory.Info.Title.text);
            Assert.AreEqual("MAXED OUT", Row(maxFactory, "Availability"));
            Assert.IsTrue(maxFactory.MaxBadge.gameObject.activeSelf, "MAXED OUT badge");
            Assert.AreEqual("MAXED OUT", maxFactory.MaxBadgeText.text);
            yield return WaitRealtime(maxFactory.Config.clickGuardSeconds + 0.05f);
            long economy1 = Bal(ResourceType.Economy), gold1 = Bal(ResourceType.Gold);
            maxFactory.Cell.Click();
            Assert.AreEqual(BuildingUpgradeResult.AtMaximumLevel, maxFactory.LastClickResult, "MAXED OUT click");
            Assert.AreEqual(economy1, Bal(ResourceType.Economy)); Assert.AreEqual(gold1, Bal(ResourceType.Gold));
            maxFactory.Cell.SetHovered(false);
            factory.Cell.SetHovered(true);
            yield return Frames(1);
            Assert.AreEqual("FACTORY AT MAX LEVEL", factory.Info.Title.text, "Box 3 follows the MAX purchase");
            factory.Cell.SetHovered(false);

            // Box 7 on the ordinary base: its Military Central was taken to L10 through Box 4 -> MAXED OUT, clicks spend nothing.
            OpenOn(other);
            yield return Frames(2);
            maxMilitary.Cell.SetHovered(true);
            yield return Frames(1);
            Assert.AreEqual("MILITARY CENTRAL MAXED OUT", maxMilitary.Info.Title.text);
            long goldMc = Bal(ResourceType.Gold);
            maxMilitary.Cell.Click();
            Assert.AreEqual(BuildingUpgradeResult.AtMaximumLevel, maxMilitary.LastClickResult);
            Assert.AreEqual(goldMc, Bal(ResourceType.Gold));
            maxMilitary.Cell.SetHovered(false);

            // Box 8 on the same base: Power Plant L1 -> L10 for exactly 50 Gold.
            maxPower.Cell.SetHovered(true);
            yield return Frames(1);
            Assert.AreEqual("MAX POWER PLANT TO L10", maxPower.Info.Title.text);
            Assert.AreEqual("50 Gold", Row(maxPower, "Cost"));
            long goldPp = Bal(ResourceType.Gold);
            maxPower.Cell.Click();
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, maxPower.LastClickResult, maxPower.LastFeedback);
            Assert.AreEqual(goldPp - 50, Bal(ResourceType.Gold));
            Assert.AreEqual(10, BuildingUpgrades.CurrentLevel(other, BuildingType.PowerPlant));
            Assert.AreEqual(1, BuildingUpgrades.CurrentLevel(home, BuildingType.PowerPlant), "levels stay per base");
            yield return Frames(1);
            Assert.AreEqual("POWER PLANT MAXED OUT", maxPower.Info.Title.text);
            maxPower.Cell.SetHovered(false);

            // Boxes 4 + 7 on the Home Base (2026-12-18): two single upgrades (10 Gold), then MAX shows and charges 40, once.
            OpenOn(home);
            yield return Frames(2);
            BaseMenuBuildingUpgradeOption singleMilitary = Object.FindObjectsByType<BaseMenuBuildingUpgradeOption>(FindObjectsInactive.Include)
                .Single(x => x.BuildingType == BuildingType.MilitaryCentral && !x.IsMax);
            long goldHome = Bal(ResourceType.Gold);
            for (int i = 0; i < 2; i++)
            {
                yield return WaitRealtime(singleMilitary.Config.clickGuardSeconds + 0.05f);
                yield return Frames(2);
                singleMilitary.Cell.Click();
                Assert.AreEqual(BuildingUpgradeResult.Upgraded, singleMilitary.LastClickResult, singleMilitary.LastFeedback);
            }

            yield return Frames(2);
            maxMilitary.Cell.SetHovered(true);
            yield return Frames(1);
            Assert.AreEqual("40 Gold", Row(maxMilitary, "Cost"));
            maxMilitary.Cell.Click();
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, maxMilitary.LastClickResult, maxMilitary.LastFeedback);
            maxMilitary.Cell.Click();
            Assert.AreNotEqual(BuildingUpgradeResult.Upgraded, maxMilitary.LastClickResult, "double click refused");
            Assert.AreEqual(goldHome - 50, Bal(ResourceType.Gold), "10 + 40 Gold");
            Assert.AreEqual(10, BuildingUpgrades.CurrentLevel(home, BuildingType.MilitaryCentral));
            maxMilitary.Cell.SetHovered(false);

            // Boxes 1 and 2 unaffected.
            Assert.AreSame(_view.GetSlot(0, 0), box1.Cell);
            Assert.AreSame(_view.GetSlot(0, 1), box2.Cell);

            Time.timeScale = 1f;
            yield return new ExitPlayMode();
        }
    }
}
