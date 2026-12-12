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
    /// Play Mode test of Row 1 Box 10 in the REAL Base Management Menu of World Explorer: the bootstrap-created option,
    /// a click through BaseMenuCell.Click, the docked window keeping the menu open without a pointer (batch mode has no
    /// mouse, so the controller sees "over nothing" every frame), an order added through the window's button and
    /// processed by BaseProductionQueue.Update into the existing Flak construction system.
    /// </summary>
    public class ProductionQueuePlayModeTests
    {
        private const string WorldExplorerPath = "Assets/Scenes/Ironveil - World Explorer.unity";
        private const float TimeoutSeconds = 240f;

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

        [UnityTest]
        public IEnumerator Box10_OpensDockedWindow_KeepsMenuOpen_AddsOrder_StartsOneFlak()
        {
            yield return new EnterPlayMode();
            LogAssert.ignoreFailingMessages = true;
            Scene scene = EditorSceneManager.LoadSceneInPlayMode(WorldExplorerPath, new LoadSceneParameters(LoadSceneMode.Single));
            yield return Ironveil.WorldGeneration.Tests.WorldGenerationTestUtil.WaitForFinalWorld(scene, WorldExplorerPath);

            float start = Time.realtimeSinceStartup;
            BaseController target = null;
            int stable = 0;
            while (stable < 30)
            {
                yield return null;
                if (Time.realtimeSinceStartup - start > TimeoutSeconds) Assert.Fail("World Explorer did not settle");
                target = Object.FindObjectsByType<BaseFlakDefence>(FindObjectsInactive.Exclude)
                    .Where(d => d.IsBound && d.InitialStateApplied && d.ConstructedCount == 2 && d.GetComponent<BaseInteractionTarget>() != null)
                    .Select(d => d.GetComponent<BaseController>()).Where(c => !c.IsHomeBase)
                    .OrderBy(c => c.BaseId, System.StringComparer.Ordinal).FirstOrDefault();
                stable = target != null && BaseMenuView.Instance != null && BaseMenuView.Instance.IsBuilt ? stable + 1 : 0;
            }

            BaseMenuController controller = BaseMenuController.Instance;
            BaseMenuView view = BaseMenuView.Instance;
            BaseMenuProductionQueueOption option = Object.FindAnyObjectByType<BaseMenuProductionQueueOption>();
            ResourceManager resources = ResourceManager.Instance;
            Assert.IsNotNull(option, "BaseMenuBootstrap adds Box 10");
            Assert.AreEqual(1, Object.FindObjectsByType<BaseMenuProductionQueueOption>(FindObjectsInactive.Include).Length);
            Assert.IsTrue(option.TryBind());
            Assert.AreSame(view.GetSlot(0, 9), option.Cell, "Box 10 = Row 1, column 9");
            Assert.AreSame(view.GetSlot(0, 0), Object.FindAnyObjectByType<BaseMenuFlakUpgradeOption>().Cell, "Box 1 unchanged");
            Assert.AreSame(view.GetSlot(0, 1), Object.FindAnyObjectByType<BaseMenuFlakBuildOption>().Cell, "Box 2 unchanged");
            if (option.Config.artwork == null)
                Assert.AreEqual("PRODUCTION QUEUE", option.Placeholder.text, "text label until Queue.png is imported");
            else
                Assert.AreSame(option.Config.artwork, option.Icon.sprite);

            Assert.IsTrue(DebugOwnership.TryAssignToPlayer(target, out string ownError), ownError);
            Time.timeScale = 0f; // construction waits; the queue still processes on unscaled time

            // Batch mode's 640x480 screen is too small for any side-by-side layout: lay the menu out at 1600x900.
            view.ScreenSizeOverride = new Vector2(1600f, 900f);
            // Open the menu (grace raised only while the cell is clicked: batch mode has no pointer on the base).
            controller.HoverExitGrace = 1e6f;
            FrameCamera(target);
            Invoke(controller, "Open", target.GetComponent<BaseInteractionTarget>());
            yield return Frames(2);
            Assert.IsTrue(view.IsShown);
            StringAssert.StartsWith("0 / 300", option.StripText.text);

            option.Cell.Click();
            Assert.IsTrue(option.Window.IsOpen, "a click opens the docked window");
            Assert.AreSame(target, option.Window.Base);
            // Contextual window (2026-12-12): nothing produced on this base yet, so Box 10 has no item to repeat.
            Assert.IsFalse(option.Window.HasItem);
            Assert.IsFalse(option.Window.AddButton.interactable, "no item: OK disabled");
            option.Window.OpenFor(target, null); // as Box 2 opens it for the Flak item
            Assert.IsTrue(controller.KeepOpen);
            yield return Frames(3); // the panel applies the window's reserved space on the next layout pass
            Rect panel = view.PanelScreenRect;
            Vector2 pos = option.Window.Root.anchoredPosition, size = option.Window.Root.sizeDelta, screen = view.ScreenSize;
            var windowRect = new Rect(pos.x, pos.y - size.y, size.x, size.y);
            float gap = windowRect.xMax <= panel.xMin ? panel.xMin - windowRect.xMax : windowRect.xMin - panel.xMax;
            Assert.IsFalse(windowRect.Overlaps(panel), $"never over the menu panel (window {windowRect}, panel {panel})");
            Assert.GreaterOrEqual(gap, BaseMenuProductionQueueWindow.PanelGap - 0.5f, "intentional spacing to the menu panel");
            Assert.GreaterOrEqual(windowRect.xMin, BaseMenuProductionQueueWindow.ScreenMargin - 0.5f, "screen margin");
            Assert.LessOrEqual(windowRect.xMax, screen.x - BaseMenuProductionQueueWindow.ScreenMargin + 0.5f, $"kept on screen ({windowRect}, screen {screen})");
            Assert.IsTrue(option.Window.Root.GetComponent<Image>().raycastTarget, "the window is UI: cameras ignore the pointer over it");

            // With the normal grace, the pointer "over nothing" every frame would close the menu: the window keeps it open.
            controller.HoverExitGrace = 0.2f;
            yield return WaitRealtime(1f);
            Assert.IsTrue(controller.IsMenuVisible, "menu stays open while the window is open");
            Assert.IsTrue(option.Window.IsOpen);

            // Add an order through the window's button; BaseProductionQueue.Update processes it.
            Assert.IsTrue(resources.TryGetBalance(ResourceType.Gold, out long gold0));
            option.Window.QuantitySlider.value = 20; // the selection bar
            yield return WaitRealtime(0.25f);
            option.Window.AddButton.onClick.Invoke();
            Assert.AreEqual(ProductionQueueResult.Accepted, option.Window.LastOperation.result, option.Window.Feedback);
            Assert.IsTrue(resources.TryGetBalance(ResourceType.Gold, out long gold1));
            Assert.AreEqual(gold0 - 2, gold1, "20 units: 2 Gold");
            yield return WaitRealtime(0.5f);
            BaseProductionQueue queue = ProductionQueueManager.GetQueue(target);
            Assert.AreEqual(ProductionQueueState.Running, queue.State);
            Assert.AreEqual(1, BaseConstruction.GetConstructionQueue(target).Count, "exactly one Flak handed to the existing system");
            Assert.AreEqual(queue.ActiveToken, BaseConstruction.GetConstructionQueue(target).Current.SlotId);
            Assert.AreEqual(3, BaseConstruction.GetConstructionQueue(target).Current.FlakNumber);
            yield return Frames(1);
            Assert.AreEqual("20 / 300 QUEUED", option.Window.CapacityText.text);
            Assert.AreEqual("RUNNING", option.Window.StatusText.text);
            StringAssert.StartsWith("BUILDING: Flak #3", option.Window.ActiveText.text);
            Assert.AreEqual("20 / 300", option.StripText.text);
            Assert.AreEqual("RUNNING", option.StateText.text);

            // Closing the window releases the menu, which then closes normally (nothing over it).
            option.Window.CloseButton.onClick.Invoke();
            Assert.IsFalse(option.Window.IsOpen);
            Assert.IsFalse(controller.KeepOpen);
            yield return WaitRealtime(1f);
            Assert.IsFalse(controller.IsMenuVisible, "without the window the menu closes as before");
            Assert.AreEqual(1, BaseConstruction.GetConstructionQueue(target).Count, "the queue keeps working with the window closed");

            view.ScreenSizeOverride = null;
            Time.timeScale = 1f;
            yield return new ExitPlayMode();
        }
    }
}
