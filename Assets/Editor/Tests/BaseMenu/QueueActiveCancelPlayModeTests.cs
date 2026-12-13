using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Ironveil.Economy;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace Ironveil.BaseMenu.Tests
{
    /// <summary>
    /// Correction pass 2026-12-12, in the REAL World Explorer on the Home Base: the reported queue interaction. Wespe
    /// starts; clicking Wespe again opens the queue window with the ACTIVE build and its cancel; clicking another troop
    /// (T28) or the Flak box while the Wespe builds also opens it with the active cancel - it never silently queues; the
    /// active block and the waiting rows are visually different; HALF TIME is not in the window but works from Row 2
    /// Box 9; MAX / 300 / Gold fee; cancel active, one waiting order, all waiting. Window and prompt buttons are pressed
    /// by EventSystem raycasts when on the 640x480 batch screen (else their handler, logged). Time frozen (timeScale 0).
    /// </summary>
    public class QueueActiveCancelPlayModeTests
    {
        private const string WorldExplorerPath = "Assets/Scenes/Ironveil - World Explorer.unity";
        private const string WespePath = "Assets/Data/Units/WW2/Artillery/Wespe.asset";
        private const string T28Path = "Assets/Data/Units/WW2/Super Heavy Tank Destroyers/T28.asset";
        private const float TimeoutSeconds = 240f;
        private static readonly ResourceType[] All =
            { ResourceType.Concrete, ResourceType.Iron, ResourceType.Aluminium, ResourceType.Fuel, ResourceType.Military };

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

        private static IEnumerator Realtime(float seconds)
        {
            float until = Time.realtimeSinceStartup + seconds;
            while (Time.realtimeSinceStartup < until) yield return null;
        }

        private static long Bal(ResourceManager r, ResourceType t) { Assert.IsTrue(r.TryGetBalance(t, out long v)); return v; }

        private static void RealClick(Button button, string what)
        {
            Assert.IsTrue(button.gameObject.activeInHierarchy && button.interactable, what + ": button visible and enabled");
            var corners = new Vector3[4];
            ((RectTransform)button.transform).GetWorldCorners(corners);
            Vector2 centre = RectTransformUtility.WorldToScreenPoint(null, (corners[0] + corners[2]) * 0.5f);
            EventSystem es = EventSystem.current;
            Assert.IsNotNull(es, "EventSystem");
            var data = new PointerEventData(es) { position = centre, button = PointerEventData.InputButton.Left };
            var hits = new List<RaycastResult>();
            es.RaycastAll(data, hits);
            Assert.Greater(hits.Count, 0, $"{what}: the click at {centre} hit nothing");
            GameObject top = hits[0].gameObject;
            Assert.IsTrue(top.transform.IsChildOf(button.transform),
                $"{what}: the click at {centre} reached '{top.name}' first ({string.Join(" > ", hits.Take(4).Select(h => h.gameObject.name))})");
            data.pointerCurrentRaycast = data.pointerPressRaycast = hits[0];
            GameObject press = ExecuteEvents.ExecuteHierarchy(top, data, ExecuteEvents.pointerDownHandler);
            GameObject click = ExecuteEvents.GetEventHandler<IPointerClickHandler>(top);
            data.pointerPress = press ?? click;
            data.rawPointerPress = top;
            ExecuteEvents.Execute(data.pointerPress, data, ExecuteEvents.pointerUpHandler);
            Assert.IsTrue(click != null && ExecuteEvents.Execute(click, data, ExecuteEvents.pointerClickHandler), what + ": click not handled");
        }

        private static void Press(Button button, string what)
        {
            var c = new Vector3[4];
            ((RectTransform)button.transform).GetWorldCorners(c);
            Vector2 a = RectTransformUtility.WorldToScreenPoint(null, c[0]), b = RectTransformUtility.WorldToScreenPoint(null, c[2]);
            if (a.x >= 0f && a.y >= 0f && b.x <= Screen.width && b.y <= Screen.height) { RealClick(button, what); return; }
            Assert.IsTrue(button.gameObject.activeInHierarchy && button.interactable, what + ": button visible and enabled");
            Debug.Log($"[QueueActiveCancel] {what} is off the {Screen.width}x{Screen.height} batch screen; invoking its click handler");
            button.onClick.Invoke();
        }

        private static void AssertNoHalfTime(BaseMenuProductionQueueWindow w)
        {
            Assert.IsNull(w.Root.Find("Half Time"), "no HALF TIME control in the queue window");
            Assert.IsFalse(w.Root.GetComponentsInChildren<Text>(true).Any(t => t.text != null && t.text.ToUpperInvariant().Contains("HALF TIME")), "no HALF TIME text");
        }

        /// <summary>The window shows the active build (highlighted, with its enabled cancel) whatever item it opened on.</summary>
        private static void AssertActiveCancelShown(BaseMenuProductionQueueWindow w, string activeName, string context)
        {
            Assert.IsTrue(w.IsOpen, context + ": window open");
            StringAssert.StartsWith("BUILDING: " + activeName, w.ActiveText.text, context + ": the active build is shown");
            Assert.AreEqual("IN PRODUCTION", w.ActiveHeaderText.text, context);
            Assert.IsTrue(w.CurrentCancelButton.gameObject.activeInHierarchy && w.CurrentCancelButton.interactable, context + ": CANCEL ACTIVE BUILD enabled");
            Assert.AreEqual("CANCEL ACTIVE BUILD", w.CurrentCancelText.text, context);
            Assert.IsTrue(w.ActivePanel.gameObject.activeInHierarchy, context + ": highlighted active block");
            Assert.AreEqual(BaseMenuProductionQueueWindow.ActivePanelColor, w.ActivePanel.color, context + ": active block highlighted, waiting rows plain");
            AssertNoHalfTime(w);
        }

        [UnityTest]
        public IEnumerator Wespe_ClickAgain_ClickT28_ClickFlak_AlwaysOffersActiveCancel_NeverSilentlyQueues()
        {
            yield return new EnterPlayMode();
            LogAssert.ignoreFailingMessages = true;
            Scene scene = EditorSceneManager.LoadSceneInPlayMode(WorldExplorerPath, new LoadSceneParameters(LoadSceneMode.Single));
            yield return Ironveil.WorldGeneration.Tests.WorldGenerationTestUtil.WaitForFinalWorld(scene, WorldExplorerPath);
            ExplorerWorldManager world = Object.FindAnyObjectByType<ExplorerWorldManager>();
            float t0 = Time.realtimeSinceStartup;
            while (world == null || !world.IsReady || !PlayerHomeBase.HasHomeBase || BaseMenuView.Instance == null || !BaseMenuView.Instance.IsBuilt)
            {
                if (Time.realtimeSinceStartup - t0 > TimeoutSeconds) Assert.Fail("World Explorer did not settle");
                yield return null;
                world = world != null ? world : Object.FindAnyObjectByType<ExplorerWorldManager>();
            }

            yield return Frames(30);
            BaseController home = PlayerHomeBase.Current;
            ResourceManager res = ResourceManager.Instance;
            BaseMenuController controller = BaseMenuController.Instance;
            UnitDefinition wespe = AssetDatabase.LoadAssetAtPath<UnitDefinition>(WespePath);
            UnitDefinition t28 = AssetDatabase.LoadAssetAtPath<UnitDefinition>(T28Path);
            Assert.IsNotNull(wespe);
            Assert.IsNotNull(t28);
            foreach (ResourceType r in All) res.Ledger.TryAddAboveCapacity(r, 50_000_000, out _);
            res.Ledger.TryAddAboveCapacity(ResourceType.Gold, 1000, out _);
            Time.timeScale = 0f;

            try
            {
                controller.HoverExitGrace = 1e6f;
                Invoke(controller, "Open", home.GetComponent<BaseInteractionTarget>());
                yield return Frames(3);
                Assert.IsTrue(controller.IsMenuVisible);
                BaseMenuUnitProductionOption wespeBox = Object.FindObjectsByType<BaseMenuUnitProductionOption>(FindObjectsInactive.Include).First(o => o.Definition == wespe);
                BaseMenuUnitProductionOption t28Box = Object.FindObjectsByType<BaseMenuUnitProductionOption>(FindObjectsInactive.Include).First(o => o.Definition == t28);
                BaseMenuFlakBuildOption flakBox = Object.FindAnyObjectByType<BaseMenuFlakBuildOption>();

                // ---- 1. Wespe starts (idle base: the click produces directly).
                wespeBox.Cell.Click();
                Assert.AreEqual(UnitProductionResult.Started, wespeBox.LastClickResult, wespeBox.LastFeedback);
                Assert.IsTrue(ProductionQueueManager.TryGetActiveItem(home, out UnitDefinition active) && active == wespe, "Wespe in production");
                int used = ProductionQueueManager.UsedUnits(home);
                Assert.AreEqual(1, used);

                // ---- 2. Wespe again: the window opens with the ACTIVE Wespe and its cancel.
                yield return Realtime(0.5f);
                wespeBox.Cell.Click();
                Assert.AreEqual(UnitProductionResult.QueueOptionsOffered, wespeBox.LastClickResult, wespeBox.LastFeedback);
                Assert.IsTrue(wespeBox.LastQueueWindowOpened);
                BaseMenuProductionQueueWindow w = BaseMenuProductionQueueOption.Of(null).Window;
                yield return Frames(2);
                Assert.AreSame(wespe, w.SelectedTroop);
                AssertActiveCancelShown(w, "Wespe", "Wespe clicked again");
                Assert.AreEqual(used, ProductionQueueManager.UsedUnits(home), "the click queued nothing");

                // MAX / 300 / Gold fee through the window: 45 Wespe = 5 Gold; then MAX fills to 300 = 1 Gold per 10, rounded up.
                Assert.AreEqual(5, ProductionQueueRules.QueueFee(45));
                Assert.AreEqual(30, ProductionQueueRules.QueueFee(300));
                long gold = Bal(res, ResourceType.Gold);
                long iron = Bal(res, ResourceType.Iron);
                w.SetQuantity(45);
                yield return Realtime(0.5f);
                Press(w.AddButton, "OK x45");
                Assert.IsTrue(w.LastOperation.Succeeded, w.Feedback);
                Assert.AreEqual(gold - 5, Bal(res, ResourceType.Gold), "45 queued = 5 Gold");
                Assert.AreEqual(iron, Bal(res, ResourceType.Iron), "no materials reserved for waiting units");
                Assert.AreEqual(46, ProductionQueueManager.UsedUnits(home));
                yield return Frames(2);
                Press(w.MaxButton, "MAX");
                Assert.AreEqual(254, w.Quantity, "MAX = the free places of the 300");
                gold = Bal(res, ResourceType.Gold);
                yield return Realtime(0.5f);
                Press(w.AddButton, "OK x MAX");
                Assert.IsTrue(w.LastOperation.Succeeded, w.Feedback);
                Assert.AreEqual(gold - ProductionQueueRules.QueueFee(254), Bal(res, ResourceType.Gold));
                Assert.AreEqual(ProductionQueueRules.MaxUnits, ProductionQueueManager.UsedUnits(home), "300 / 300");
                yield return Frames(2);
                StringAssert.StartsWith("WAITING IN QUEUE (", w.WaitingHeaderText.text);
                AssertActiveCancelShown(w, "Wespe", "after MAX");
                w.Close();

                // ---- 3. Another troop (T28) while the Wespe builds: the window opens on T28 WITH the active cancel.
                yield return Realtime(0.5f);
                t28Box.Cell.Click();
                Assert.AreEqual(UnitProductionResult.QueueOptionsOffered, t28Box.LastClickResult, t28Box.LastFeedback);
                Assert.IsTrue(t28Box.LastQueueWindowOpened, "the queue window opened for T28");
                yield return Frames(2);
                Assert.AreSame(t28, w.SelectedTroop);
                AssertActiveCancelShown(w, "Wespe", "T28 clicked while the Wespe builds");
                Assert.AreEqual(ProductionQueueRules.MaxUnits, ProductionQueueManager.UsedUnits(home), "no silent T28 order");
                Assert.AreEqual(0, ProductionQueueManager.PendingOf(home, t28));
                w.Close();

                // ---- 4. The Flak box while the Wespe builds: same.
                yield return Realtime(0.5f);
                flakBox.Cell.Click();
                Assert.AreEqual(FlakConstructionResult.QueueOptionsOffered, flakBox.LastClickResult, flakBox.LastFeedback);
                Assert.IsTrue(flakBox.LastQueueWindowOpened);
                yield return Frames(2);
                Assert.IsTrue(w.IsFlakSelected);
                AssertActiveCancelShown(w, "Wespe", "Flak clicked while the Wespe builds");
                Assert.AreEqual(0, ProductionQueueManager.PendingOf(home, null), "no silent Flak order");

                // ---- 5. Half Time is in Row 2 Box 9, not the window: it halves the active Wespe.
                BaseMenuServiceOption half = Object.FindObjectsByType<BaseMenuServiceOption>(FindObjectsInactive.Include).Single(o => o.Kind == Row2ServiceKind.HalfTimeBuilds);
                half.TryBind();
                BaseUnitProduction line = UnitProductionRules.GetQueue(home);
                double before = line.CurrentRemainingSeconds;
                gold = Bal(res, ResourceType.Gold);
                yield return Realtime(0.5f);
                half.Cell.Click();
                Assert.AreEqual(HalfTimeBuildResult.Accelerated, half.LastHalfTimeResult, half.LastFeedback);
                Assert.AreEqual(before * 0.5, line.CurrentRemainingSeconds, 1e-3, "the Wespe's timer halved");
                Assert.AreEqual(gold - HalfTimeBuildRules.GoldCost(before), Bal(res, ResourceType.Gold));
                yield return Frames(2);
                AssertNoHalfTime(w);

                // ---- 6. CANCEL ACTIVE BUILD by a real click: the prompt opens ON TOP, CONFIRM refunds 90%, the next Wespe starts.
                yield return Realtime(0.5f);
                Press(w.CurrentCancelButton, "CANCEL ACTIVE BUILD");
                yield return Frames(1);
                BaseMenuCancelPrompt prompt = BaseMenuCancelPrompt.Current;
                Assert.IsNotNull(prompt);
                Assert.IsTrue(prompt.IsOpen, "cancel prompt shown");
                long ironBefore = Bal(res, ResourceType.Iron);
                long paidIron = ProductionQueueManager.ActivePaid(home).Where(p => p.Key == ResourceType.Iron).Sum(p => p.Value);
                Assert.Greater(paidIron, 0, "the active Wespe paid Iron when it started");
                Press(prompt.ConfirmButton, "CONFIRM cancel");
                Assert.IsTrue(prompt.LastOperation.Succeeded, prompt.LastOperation.result.ToString());
                // 90% back for the cancelled Wespe, then the next Wespe pays its full price as it starts.
                Assert.AreEqual(ironBefore + paidIron * 9 / 10 - paidIron, Bal(res, ResourceType.Iron), 1.0, "90% refund, next Wespe paid at start");
                Assert.IsTrue(ProductionQueueManager.TryGetActiveItem(home, out active) && active == wespe, "the next Wespe started");
                Assert.AreEqual(ProductionQueueRules.MaxUnits - 1, ProductionQueueManager.UsedUnits(home));
                yield return Frames(2);

                // ---- 7. Cancel one waiting order (row X), then all waiting; the active build continues.
                w.Open(home);
                yield return Frames(2);
                int beforeRow = ProductionQueueManager.UsedUnits(home);
                if (!w.QueueRowCancelButtons[0].gameObject.activeInHierarchy)
                {
                    // The 640x480 batch screen is below the supported 1024x768 minimum and lists no waiting rows: lay the
                    // window out for 1280x720 (still the real window and buttons) to reach the row X.
                    Debug.Log($"[QueueActiveCancel] batch screen {Screen.width}x{Screen.height} lists no rows; laying out for 1280x720");
                    w.Refresh(null, new Vector2(1280, 720), new Rect(700, 100, 500, 520));
                }
                Debug.Log($"[QueueActiveCancel] before row X: open {w.IsOpen}, root active {w.Root.gameObject.activeInHierarchy}, row0 '{w.QueueRowTexts[0].text}', " +
                          $"button self {w.QueueRowCancelButtons[0].gameObject.activeSelf}, waiting '{w.WaitingHeaderText.text}', menu {controller.IsMenuVisible}, orders {ProductionQueueManager.GetQueue(home).Orders.Count(o => o.remaining > 0)}");
                yield return Realtime(0.5f);
                Debug.Log($"[QueueActiveCancel] after wait: open {w.IsOpen}, row0 '{w.QueueRowTexts[0].text}', button self {w.QueueRowCancelButtons[0].gameObject.activeSelf}");
                if (!w.QueueRowCancelButtons[0].gameObject.activeInHierarchy) w.Refresh(null, new Vector2(1280, 720), new Rect(700, 100, 500, 520));
                Press(w.QueueRowCancelButtons[0], "row 1 X");
                Assert.IsTrue(w.LastOperation.Succeeded, w.Feedback);
                Assert.Less(ProductionQueueManager.UsedUnits(home), beforeRow, "one waiting order removed");
                w.Refresh(null, new Vector2(1280, 720), new Rect(700, 100, 500, 520));
                yield return Realtime(0.5f);
                if (ProductionQueueManager.UsedUnits(home) > 1) Press(w.CancelButton, "CANCEL ALL PENDING");
                Assert.AreEqual(1, ProductionQueueManager.UsedUnits(home), "only the active build remains");
                Assert.IsTrue(ProductionQueueManager.TryGetActiveItem(home, out active) && active == wespe, "the active build continues");
                Debug.Log("[QueueActiveCancel] Wespe start, re-click, T28 click, Flak click, MAX/300/fee, Row 2 Half Time, cancel active/row/all: OK");
            }
            finally
            {
                Time.timeScale = 1f;
                controller.HoverExitGrace = 0.2f;
            }

            yield return new ExitPlayMode();
        }
    }
}
