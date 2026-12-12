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
    /// Play Mode test of Row 2 Box 7 (Repair Crane) in the REAL Base Management Menu of World Explorer on a generated Naval
    /// base: neutral refused, capture, BUILD - 100 GOLD with the L1 image -> all 3 cranes built for one charge (double click
    /// refused), the cell advances to the L2 image with UPGRADE - 200 GOLD -> L2 replaces the L1 models in place, MAX LEVEL;
    /// the dock crane floats on the river surface beside the hangar and the perimeter cranes stand on the ground.
    /// </summary>
    public class RepairCraneOptionPlayModeTests
    {
        private const string WorldExplorerPath = "Assets/Scenes/Ironveil - World Explorer.unity";
        private const float TimeoutSeconds = 240f;

        private BaseMenuController _controller;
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
        public IEnumerator Row2Box7_BuildUpgradeMax_NavalBase_InTheRealMenu()
        {
            yield return new EnterPlayMode();
            LogAssert.ignoreFailingMessages = true;
            Scene scene = EditorSceneManager.LoadSceneInPlayMode(WorldExplorerPath, new LoadSceneParameters(LoadSceneMode.Single));
            yield return Ironveil.WorldGeneration.Tests.WorldGenerationTestUtil.WaitForFinalWorld(scene, WorldExplorerPath);

            float start = Time.realtimeSinceStartup;
            BaseController naval = null;
            int stable = 0;
            while (stable < 30)
            {
                yield return null;
                if (Time.realtimeSinceStartup - start > TimeoutSeconds) Assert.Fail("World Explorer did not settle");
                naval = Object.FindObjectsByType<BaseFlakDefence>(FindObjectsInactive.Exclude)
                    .Where(d => d.IsBound && d.InitialStateApplied && d.ConstructedCount == 2 && d.GetComponent<BaseInteractionTarget>() != null)
                    .Select(d => d.GetComponent<BaseController>())
                    .Where(c => c != PlayerHomeBase.Current && c.GetComponent<BaseFoundation>().BaseType == "Naval")
                    .OrderBy(c => c.BaseId, System.StringComparer.Ordinal).FirstOrDefault();
                stable = naval != null && BaseMenuView.Instance != null && BaseMenuView.Instance.IsBuilt ? stable + 1 : 0;
            }

            _controller = BaseMenuController.Instance;
            _resources = ResourceManager.Instance;
            typeof(BaseMenuController).GetField("hoverExitGrace", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(_controller, 1e6f);
            Time.timeScale = 0f;

            BaseMenuBuildingUpgradeOption crane = Object.FindObjectsByType<BaseMenuBuildingUpgradeOption>(FindObjectsInactive.Include)
                .Single(o => o.BuildingType == BuildingType.RepairCrane);
            Assert.IsTrue(crane.TryBind());
            Assert.AreSame(BaseMenuView.Instance.GetSlot(1, 6), crane.Cell, "Row 2, Box 7 (column 6)");

            // A neutral Naval base never shows the player's base menu: it closes at once, nothing can be bought.
            // 2026-12-10 live-build fix: the base menu is shown ONLY for the player's own bases (BaseMenuController.IsMenuAllowed).
            FrameCamera(naval);
            long gold = Gold();
            Invoke(_controller, "Open", naval.GetComponent<BaseInteractionTarget>());
            yield return Frames(2);
            Assert.IsFalse(_controller.IsMenuVisible, "no menu on a neutral base");
            Assert.AreEqual(gold, Gold());

            Assert.IsTrue(DebugOwnership.TryAssignToPlayer(naval, out string ownError), ownError);
            if (Gold() < 300) Assert.IsTrue(_resources.Ledger.TryAdd(ResourceType.Gold, 300 - Gold()));
            Invoke(_controller, "Open", naval.GetComponent<BaseInteractionTarget>());
            Assert.AreSame(naval, _controller.SelectedContext.Controller);
            yield return Frames(2);

            Assert.AreEqual("BUILD - 100 GOLD", Badge(crane));
            Assert.AreSame(crane.Config.ArtworkForLevel(1), crane.Icon.sprite, "cell: the L1 crane before the first purchase");
            crane.Cell.SetHovered(true);
            yield return Frames(1);
            Assert.AreEqual("BUILD REPAIR CRANE (L1, 100 GOLD)", crane.Info.Title.text);
            Assert.AreSame(crane.Config.ArtworkForLevel(1), crane.Info.Preview.sprite);
            Assert.AreEqual("100 Gold", Row(crane, "Cost"));
            Assert.AreEqual("3 (sides + dock, one purchase)", Row(crane, "Cranes"));

            gold = Gold();
            crane.Cell.Click();
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, crane.LastClickResult, crane.LastFeedback);
            crane.Cell.Click();
            Assert.AreNotEqual(BuildingUpgradeResult.Upgraded, crane.LastClickResult, "double click refused");
            Assert.AreEqual(gold - 100, Gold(), "exactly 100 Gold, once, for all three cranes");
            StringAssert.Contains("Built all 3 Repair Cranes", crane.LastFeedback);
            Assert.AreEqual(3, BuildingUpgrades.FindSlots(naval, BuildingType.RepairCrane).Count(s => s.IsOccupied));

            // Seated in the real world: the dock crane on the water, the perimeter cranes on the ground.
            BaseBuildingState state = naval.GetComponent<BaseBuildingState>();
            Transform dock = state.FindSlot(RepairCraneLayout.NavalSlotId).Occupant.transform;
            RiverGenerator river = Object.FindAnyObjectByType<RiverGenerator>();
            float water = river.GeneratedRoute.OrderBy(p => (new Vector2(p.x, p.z) - new Vector2(dock.position.x, dock.position.z)).sqrMagnitude).First().y;
            float height = dock.GetComponentsInChildren<Renderer>().Max(r => r.bounds.size.y);
            Assert.AreEqual(water - height * RepairCraneSeating.WaterDraughtFraction, dock.position.y, height * 0.25f, "dock crane floats on the river surface");
            foreach (string id in new[] { RepairCraneLayout.RightSlotId, RepairCraneLayout.LeftSlotId })
            {
                BuildingSlot s = state.FindSlot(id);
                FlakGrounding.HeightQuery q = BaseConstruction.FindTerrainQuery();
                Assert.IsNotNull(q);
                Assert.IsTrue(q(s.transform.position, out float ground));
                Assert.AreEqual(ground, s.Occupant.transform.position.y, 0.25f, id + ": stands on the ground");
            }

            yield return Frames(1);
            Assert.AreEqual("UPGRADE - 200 GOLD", Badge(crane));
            Assert.AreSame(crane.Config.ArtworkForLevel(2), crane.Icon.sprite, "cell: the L2 crane (next upgrade) after L1");
            Assert.AreSame(crane.Config.ArtworkForLevel(2), crane.Info.Preview.sprite);
            Assert.AreEqual("UPGRADE REPAIR CRANE TO L2", crane.Info.Title.text);
            Assert.AreEqual("200 Gold", Row(crane, "Cost"));

            yield return WaitRealtime(crane.Config.clickGuardSeconds + 0.05f);
            yield return Frames(1);
            gold = Gold();
            crane.Cell.Click();
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, crane.LastClickResult, crane.LastFeedback);
            Assert.AreEqual(gold - 200, Gold(), "exactly 200 Gold");
            Assert.AreEqual(3, naval.GetComponentsInChildren<BuildingInstance>(true).Count(i => i.Type == BuildingType.RepairCrane), "L2 replaced the L1 cranes");
            Assert.IsTrue(BuildingUpgrades.FindSlots(naval, BuildingType.RepairCrane).All(s => s.Occupant.BuildingLevel == 2));
            yield return Frames(1);
            Assert.AreEqual("MAX LEVEL", Badge(crane));
            Assert.AreSame(crane.Config.ArtworkForLevel(2), crane.Icon.sprite);
            Assert.AreEqual(BaseMenuBuildingUpgradeOption.MaxLevelIconTint, crane.Icon.color, "dimmed at the maximum");
            Assert.IsNull(Row(crane, "Cost"));
            yield return WaitRealtime(crane.Config.clickGuardSeconds + 0.05f);
            gold = Gold();
            crane.Cell.Click();
            Assert.AreEqual(BuildingUpgradeResult.AtMaximumLevel, crane.LastClickResult);
            Assert.AreEqual(gold, Gold());
            crane.Cell.SetHovered(false);

            Time.timeScale = 1f;
            yield return new ExitPlayMode();
        }
    }
}
