using System.Collections;
using System.Collections.Generic;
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
    /// Play Mode test of Row 2 Boxes 4-6 (Jammer Tower, Sight Tower, Detector) in the REAL Base Management Menu of World
    /// Explorer: neutral base refused, capture, Jammer / Sight: BUILD - 39 GOLD -> both installations built (one charge, double
    /// click refused), UPGRADE - 99 GOLD -> L2, MAX LEVEL; Detector: L2 artwork from the start, BUILD - 99 GOLD -> both
    /// installations built with the L2 model (one charge), ACTIVE - MAX, no further purchase; fallen base refused; Boxes 1-3
    /// keep BUILD - FREE on the same base.
    /// Clicks go through BaseMenuCell.Click, the menu is opened through the controller's own Open / Switch steps.
    /// </summary>
    public class Row2InstallationOptionPlayModeTests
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

        private long Gold() { Assert.IsTrue(_resources.TryGetBalance(ResourceType.Gold, out long v)); return v; }

        private static string Row(BaseMenuBuildingUpgradeOption o, string label)
        {
            foreach (Text[] r in o.Info.Rows)
                if (r[0].gameObject.activeInHierarchy && r[0].text == label) return r[1].text;
            return null;
        }

        private static string Badge(BaseMenuBuildingUpgradeOption o) => o.MaxBadge.gameObject.activeSelf ? o.MaxBadgeText.text : null;

        [UnityTest]
        public IEnumerator Row2Boxes4To6_BuildUpgradeMax_InTheRealMenu()
        {
            yield return new EnterPlayMode();
            LogAssert.ignoreFailingMessages = true;
            Scene scene = EditorSceneManager.LoadSceneInPlayMode(WorldExplorerPath, new LoadSceneParameters(LoadSceneMode.Single));
            yield return Ironveil.WorldGeneration.Tests.WorldGenerationTestUtil.WaitForFinalWorld(scene, WorldExplorerPath);

            float start = Time.realtimeSinceStartup;
            BaseController other = null;
            int stable = 0;
            while (stable < 30)
            {
                yield return null;
                if (Time.realtimeSinceStartup - start > TimeoutSeconds) Assert.Fail("World Explorer did not settle");
                other = Object.FindObjectsByType<BaseFlakDefence>(FindObjectsInactive.Exclude)
                    .Where(d => d.IsBound && d.InitialStateApplied && d.ConstructedCount == 2 && d.GetComponent<BaseInteractionTarget>() != null)
                    .Select(d => d.GetComponent<BaseController>()).Where(c => c != PlayerHomeBase.Current && c.GetComponent<BaseFoundation>().LayoutFamily == BaseLayoutFamily.Air)
                    .OrderBy(c => c.BaseId, System.StringComparer.Ordinal).FirstOrDefault();
                stable = other != null && BaseMenuView.Instance != null && BaseMenuView.Instance.IsBuilt ? stable + 1 : 0;
            }

            _controller = BaseMenuController.Instance;
            _view = BaseMenuView.Instance;
            _resources = ResourceManager.Instance;
            typeof(BaseMenuController).GetField("hoverExitGrace", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(_controller, 1e6f);
            Time.timeScale = 0f;

            BaseMenuBuildingUpgradeOption[] all = Object.FindObjectsByType<BaseMenuBuildingUpgradeOption>(FindObjectsInactive.Include);
            BaseMenuBuildingUpgradeOption[] boxes = BuildingUpgradeRules.Row2InstallationTypes
                .Select(t => all.Single(o => o.BuildingType == t && o.Mode == BuildingUpgradeMode.SingleLevel)).ToArray();
            for (int i = 0; i < 3; i++)
            {
                Assert.IsTrue(boxes[i].TryBind(), boxes[i].BuildingType.ToString());
                Assert.AreSame(_view.GetSlot(1, 3 + i), boxes[i].Cell, boxes[i].BuildingType + ": Row 2, column " + (3 + i));
            }

            BaseMenuBuildingUpgradeOption office = all.Single(o => o.BuildingType == BuildingType.MilitaryOffice);

            // ---- Neutral base: price visible, purchase refused.
            Assert.IsFalse(other.IsPlayerOwned);
            OpenOn(other);
            yield return Frames(2);
            BaseMenuBuildingUpgradeOption jammer = boxes[0];
            Assert.AreEqual("BUILD - 39 GOLD", Badge(jammer));
            jammer.Cell.SetHovered(true);
            yield return Frames(1);
            Assert.AreEqual("JAMMER TOWER UPGRADE UNAVAILABLE", jammer.Info.Title.text);
            Assert.AreEqual("Not your base", Row(jammer, "Availability"));
            long gold = Gold();
            jammer.Cell.Click();
            Assert.AreEqual(BuildingUpgradeResult.NotOwned, jammer.LastClickResult);
            Assert.AreEqual(gold, Gold());
            jammer.Cell.SetHovered(false);

            // ---- Captured: Jammer / Sight offer the 39 Gold build with the L1 image and preview.
            Assert.IsTrue(DebugOwnership.TryAssignToPlayer(other, out string ownError), ownError);
            yield return Frames(2);
            Assert.AreEqual("BUILD - FREE", Badge(office), "Box 1 unchanged on the same base");
            foreach (BaseMenuBuildingUpgradeOption box in boxes.Take(2))
            {
                string upper = box.Config.displayName.ToUpperInvariant();
                Assert.AreEqual(0, box.ShownLevel);
                Assert.AreEqual("BUILD - 39 GOLD", Badge(box), box.BuildingType.ToString());
                Assert.AreSame(box.Config.ArtworkForLevel(1), box.Icon.sprite);
                box.Cell.SetHovered(true);
                yield return Frames(1);
                Assert.IsTrue(box.Info.IsShown);
                Assert.AreEqual($"BUILD {upper} (L1, 39 GOLD)", box.Info.Title.text);
                Assert.AreSame(box.Config.ArtworkForLevel(1), box.Info.Preview.sprite, "hover preview: L1");
                Assert.AreEqual("39 Gold", Row(box, "Cost"));
                Assert.AreEqual("2 (both sides of the entrance, one purchase)", Row(box, "Installations"));
                StringAssert.Contains("builds BOTH installations", box.Info.Description.text);

                gold = Gold();
                box.Cell.Click();
                Assert.AreEqual(BuildingUpgradeResult.Upgraded, box.LastClickResult, box.LastFeedback);
                box.Cell.Click();
                Assert.AreNotEqual(BuildingUpgradeResult.Upgraded, box.LastClickResult, "double click refused");
                Assert.AreEqual(gold - 39, Gold(), "exactly 39 Gold, once");
                Assert.AreEqual(1, BuildingUpgrades.CurrentLevel(other, box.BuildingType));
                Assert.IsTrue(BuildingUpgrades.FindSlots(other, box.BuildingType).All(s => s.IsOccupied), "both installations built");
                StringAssert.Contains("Built both", box.LastFeedback);
                yield return Frames(1);
                Assert.AreEqual("UPGRADE - 99 GOLD", Badge(box));
                Assert.AreSame(box.Config.ArtworkForLevel(1), box.Icon.sprite, "cell: L1 current level");
                Assert.AreSame(box.Config.ArtworkForLevel(2), box.Info.Preview.sprite, "hover preview: L2");
                Assert.AreEqual($"UPGRADE {upper} TO L2", box.Info.Title.text);
                Assert.AreEqual("99 Gold", Row(box, "Cost"));
                Assert.AreEqual("L1 of 2", Row(box, "Current level"));
                StringAssert.Contains("upgrades BOTH", box.Info.Description.text);

                yield return WaitRealtime(box.Config.clickGuardSeconds + 0.05f);
                yield return Frames(1);
                gold = Gold();
                box.Cell.Click();
                Assert.AreEqual(BuildingUpgradeResult.Upgraded, box.LastClickResult, box.LastFeedback);
                Assert.AreEqual(gold - 99, Gold(), "exactly 99 Gold");
                yield return Frames(1);
                Assert.AreEqual(2, BuildingUpgrades.CurrentLevel(other, box.BuildingType));
                Assert.AreEqual("MAX LEVEL", Badge(box));
                Assert.AreSame(box.Config.ArtworkForLevel(2), box.Icon.sprite);
                Assert.AreEqual(BaseMenuBuildingUpgradeOption.MaxLevelIconTint, box.Icon.color, "dimmed at the maximum");
                Assert.AreEqual($"{upper} AT MAX LEVEL", box.Info.Title.text);
                Assert.IsNull(Row(box, "Cost"), "no further purchase offered");
                yield return WaitRealtime(box.Config.clickGuardSeconds + 0.05f);
                gold = Gold();
                box.Cell.Click();
                Assert.AreEqual(BuildingUpgradeResult.AtMaximumLevel, box.LastClickResult);
                Assert.AreEqual(gold, Gold());
                box.Cell.SetHovered(false);
                yield return Frames(1);
            }

            // ---- Detector: one level, L2 artwork from the start, 99 Gold for both installations, then ACTIVE - MAX.
            BaseMenuBuildingUpgradeOption detector = boxes[2];
            Assert.AreEqual(BuildingType.Detector, detector.BuildingType);
            Sprite detectorArt = detector.Config.ArtworkForLevel(1);
            Assert.AreEqual("Assets/IRONVEIL/UI/Detector/Level 2 Detector.png", UnityEditor.AssetDatabase.GetAssetPath(detectorArt));
            Assert.AreEqual(0, detector.ShownLevel);
            Assert.AreEqual("BUILD - 99 GOLD", Badge(detector));
            Assert.AreSame(detectorArt, detector.Icon.sprite, "cell: L2 Detector image before construction");
            detector.Cell.SetHovered(true);
            yield return Frames(1);
            Assert.AreEqual("BUILD DETECTOR (99 GOLD)", detector.Info.Title.text);
            Assert.AreSame(detectorArt, detector.Info.Preview.sprite);
            Assert.AreEqual("99 Gold", Row(detector, "Cost"));
            Assert.AreEqual("2 (both sides of the entrance, one purchase)", Row(detector, "Installations"));
            StringAssert.Contains("builds BOTH installations", detector.Info.Description.text);

            gold = Gold();
            detector.Cell.Click();
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, detector.LastClickResult, detector.LastFeedback);
            detector.Cell.Click();
            Assert.AreNotEqual(BuildingUpgradeResult.Upgraded, detector.LastClickResult, "double click refused");
            Assert.AreEqual(gold - 99, Gold(), "exactly 99 Gold, once");
            Assert.AreEqual(1, BuildingUpgrades.CurrentLevel(other, BuildingType.Detector));
            List<BuildingSlot> detectorSlots = BuildingUpgrades.FindSlots(other, BuildingType.Detector);
            Assert.AreEqual(2, detectorSlots.Count);
            Assert.IsTrue(detectorSlots.All(s => s.IsOccupied && s.Occupant.name == "Level 2 Detector"), "both installations, L2 model");
            StringAssert.Contains("Built both", detector.LastFeedback);
            yield return Frames(1);
            Assert.AreEqual("ACTIVE - MAX", Badge(detector));
            Assert.AreSame(detectorArt, detector.Icon.sprite, "cell: completed Detector image");
            Assert.AreEqual(BaseMenuBuildingUpgradeOption.MaxLevelIconTint, detector.Icon.color, "dimmed: nothing more to buy");
            Assert.AreEqual("DETECTOR ACTIVE", detector.Info.Title.text);
            Assert.AreSame(detectorArt, detector.Info.Preview.sprite);
            Assert.IsNull(Row(detector, "Cost"), "no further purchase offered");
            yield return WaitRealtime(detector.Config.clickGuardSeconds + 0.05f);
            gold = Gold();
            detector.Cell.Click();
            Assert.AreEqual(BuildingUpgradeResult.AtMaximumLevel, detector.LastClickResult);
            Assert.AreEqual(gold, Gold(), "nothing charged after construction");
            detector.Cell.SetHovered(false);
            yield return Frames(1);

            Assert.AreEqual(4, other.GetComponentsInChildren<MeshFilter>(true).Count(m => m.name == WallInstallationPlinth.ObjectName),
                "Air: Jammer + Detector plinths on both sides");
            Assert.AreEqual("BUILD - FREE", Badge(office), "Box 1 still unchanged");

            // ---- Fallen base: refused, nothing charged.
            Assert.IsTrue(DebugOwnership.TryAssignToPlayer(other, out _));
            while (BaseConstruction.TryDemolishFlak(other)) { }
            yield return Frames(2);
            gold = Gold();
            office.Cell.Click();
            Assert.AreEqual(BuildingUpgradeResult.BaseDestroyed, office.LastClickResult);
            boxes[1].Cell.Click();
            Assert.AreEqual(BuildingUpgradeResult.BaseDestroyed, boxes[1].LastClickResult);
            Assert.AreEqual(gold, Gold());

            Time.timeScale = 1f;
            yield return new ExitPlayMode();
        }
    }
}
