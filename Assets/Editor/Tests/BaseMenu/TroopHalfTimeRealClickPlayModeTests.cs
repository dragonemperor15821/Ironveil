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
    /// Regression for the troop Half-Time failure (2026-12-03): in World Explorer the World Actions bar's canvas sorted
    /// ABOVE the Base Management Menu and overlapped the Box 10 window, so a real click on the TROOPS tab hit "Share
    /// World" and the troop Half-Time button was never reachable. This test clicks like a player does - an EventSystem
    /// raycast at the button's screen centre, then the pointer events on whatever the raycast hit first - and checks
    /// the production system's ACTUAL timer and the Gold balance.
    /// 2026-12-12 correction: HALF TIME was removed from the Box 10 queue window; the test now checks it is absent there
    /// and that Half-Time Builds still halve the troop's timer through their own interface, Row 2 Box 9.
    /// </summary>
    public class TroopHalfTimeRealClickPlayModeTests
    {
        private const string WorldExplorerPath = "Assets/Scenes/Ironveil - World Explorer.unity";
        private const string PanzerPath = "Assets/Data/Units/WW2/Light Tanks/Panzerkampfwagen 35t.asset";
        private const float TimeoutSeconds = 240f;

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

        /// <summary>A player's click at the centre of <paramref name="button"/>: raycast, then press/release/click on the top hit.</summary>
        private static void RealClick(Button button, string what)
        {
            var corners = new Vector3[4];
            ((RectTransform)button.transform).GetWorldCorners(corners);
            Vector2 centre = RectTransformUtility.WorldToScreenPoint(null, (corners[0] + corners[2]) * 0.5f);
            EventSystem es = EventSystem.current;
            Assert.IsNotNull(es, "EventSystem");
            var data = new PointerEventData(es) { position = centre, button = PointerEventData.InputButton.Left };
            var hits = new List<RaycastResult>();
            es.RaycastAll(data, hits);
            Assert.Greater(hits.Count, 0, $"{what}: the click at {centre} hit nothing (screen {Screen.width}x{Screen.height})");
            GameObject top = hits[0].gameObject;
            Assert.IsTrue(top.transform.IsChildOf(button.transform),
                $"{what}: the click at {centre} reached '{top.name}' first, not the button ({string.Join(" > ", hits.Take(4).Select(h => h.gameObject.name))})");
            data.pointerCurrentRaycast = data.pointerPressRaycast = hits[0];
            GameObject press = ExecuteEvents.ExecuteHierarchy(top, data, ExecuteEvents.pointerDownHandler);
            GameObject click = ExecuteEvents.GetEventHandler<IPointerClickHandler>(top);
            data.pointerPress = press ?? click;
            data.rawPointerPress = top;
            ExecuteEvents.Execute(data.pointerPress, data, ExecuteEvents.pointerUpHandler);
            Assert.IsTrue(click != null && ExecuteEvents.Execute(click, data, ExecuteEvents.pointerClickHandler), what + ": click not handled");
        }

        [UnityTest]
        public IEnumerator TroopHalfTime_IsNotInTheQueueWindow_Row2Box9_HalvesTheActualTimer_ChargesTheTableGold()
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
            controller.HoverExitGrace = 1e6f; // batch mode has no mouse: keep the menu open
            Invoke(controller, "Open", home.GetComponent<BaseInteractionTarget>());
            yield return Frames(3);
            Assert.IsTrue(controller.IsMenuVisible);

            // Two 35(t) orders: the first through its Row 3 box, the second through the same production rules.
            UnitDefinition pz = AssetDatabase.LoadAssetAtPath<UnitDefinition>(PanzerPath);
            BaseMenuUnitProductionOption box = Object.FindObjectsByType<BaseMenuUnitProductionOption>(FindObjectsInactive.Include).First(o => o.Definition == pz);
            box.Cell.Click();
            Assert.AreEqual(UnitProductionResult.Started, box.LastClickResult, box.LastFeedback);
            Assert.AreEqual(UnitProductionResult.Started, UnitProductionRules.TryStartOnLine(home, pz));
            BaseUnitProduction line = UnitProductionRules.GetQueue(home);
            Assert.AreEqual(2, line.Count);

            BaseMenuProductionQueueOption option = Object.FindAnyObjectByType<BaseMenuProductionQueueOption>();
            option.TryBind();
            option.Cell.Click();
            yield return Frames(3);
            Assert.IsTrue(option.Window.IsOpen, "Box 10 window open");

            ExplorerWorldUI explorer = Object.FindAnyObjectByType<ExplorerWorldUI>();
            Assert.IsNotNull(explorer);
            Assert.IsTrue(explorer.ActionsRect != null && explorer.ActionsRect.gameObject.activeInHierarchy, "the World Actions bar is shown (the overlap case)");
            Assert.AreEqual(ExplorerWorldUI.ActionsSortingOrder, explorer.ActionsRect.GetComponent<Canvas>().sortingOrder);

            // One shared queue, no picker: Box 10 opens on the current construction, the 35(t) in production.
            Assert.IsFalse(option.Window.IsFlakSelected);
            Assert.AreSame(pz, option.Window.SelectedTroop, "the window works on the item in production");
            // 2026-12-12 correction: HALF TIME is not in the queue window any more ...
            Assert.IsNull(option.Window.Root.Find("Half Time"), "no HALF TIME control in the queue window");
            Assert.IsFalse(option.Window.Root.GetComponentsInChildren<Text>(true).Any(t => t.text != null && t.text.ToUpperInvariant().Contains("HALF TIME")),
                "no HALF TIME text in the queue window");
            // ... the active build's cancel is there instead, reachable by a real click.
            Assert.IsTrue(option.Window.CurrentCancelButton.gameObject.activeInHierarchy && option.Window.CurrentCancelButton.interactable, "CANCEL ACTIVE BUILD shown");

            // ... and Half-Time Builds stay available for the troop in production through their own interface, Row 2 Box 9.
            BaseMenuServiceOption half = Object.FindObjectsByType<BaseMenuServiceOption>(FindObjectsInactive.Include).Single(o => o.Kind == Row2ServiceKind.HalfTimeBuilds);
            half.TryBind();
            yield return Frames(20);
            Assert.IsTrue(line.CurrentInProduction);
            double before = line.CurrentRemainingSeconds;
            Assert.Greater(before, 40.0);
            Assert.IsTrue(res.TryGetBalance(ResourceType.Gold, out long gold0));
            StringAssert.StartsWith("HALF - 2 GOLD", half.BadgeText.text);
            half.Cell.Click();
            double after = line.CurrentRemainingSeconds;
            Assert.IsTrue(res.TryGetBalance(ResourceType.Gold, out long gold1));
            Assert.AreEqual(HalfTimeBuildResult.Accelerated, half.LastHalfTimeResult, half.LastFeedback);
            Assert.AreEqual(gold0 - HalfTimeBuildRules.GoldCost(before), gold1, "the table price (2 Gold under 10 minutes)");
            Assert.AreEqual(before * 0.5, after, 0.05, "the production system's actual remaining time halved");
            Assert.AreEqual(55.0, line.Queue[1].RemainingSeconds, 1e-6, "the queued order behind is untouched");
            yield return Frames(3);
            StringAssert.Contains(HalfTimeBuilds.FormatDuration(line.CurrentRemainingSeconds), option.Window.ActiveText.text, "the queue window's countdown updated immediately");

            // Repeated purchase after the click guard: priced and halved from the updated timer.
            float until = Time.realtimeSinceStartup + 0.5f;
            while (Time.realtimeSinceStartup < until) yield return null;
            double before2 = line.CurrentRemainingSeconds;
            half.Cell.Click();
            Assert.AreEqual(before2 * 0.5, line.CurrentRemainingSeconds, 0.05);
            Assert.IsTrue(res.TryGetBalance(ResourceType.Gold, out long gold2));
            Assert.AreEqual(gold1 - 2, gold2);

            // Insufficient Gold: the click is refused, nothing charged, the timer unchanged, the player told why.
            until = Time.realtimeSinceStartup + 0.5f;
            while (Time.realtimeSinceStartup < until) yield return null;
            Assert.IsTrue(res.TrySpend(ResourceType.Gold, gold2, out _));
            double before3 = line.CurrentRemainingSeconds;
            half.Cell.Click();
            Assert.AreEqual(HalfTimeBuildResult.InsufficientGold, half.LastHalfTimeResult);
            Assert.AreEqual(before3, line.CurrentRemainingSeconds, 0.05, "timer unchanged");
            Assert.IsTrue(res.TryGetBalance(ResourceType.Gold, out long gold3));
            Assert.AreEqual(0, gold3, "nothing charged");
            Assert.IsFalse(string.IsNullOrEmpty(half.LastFeedback), "the player sees why");

            // Waiting for group capacity: the order has not started, so Half Time is unavailable.
            res.Ledger.TryAddAboveCapacity(ResourceType.Gold, 20, out _);
            line.CancelAll();
            TroopGroups.GroupLimitOverride = 0;
            try
            {
                Assert.AreEqual(UnitProductionResult.Started, UnitProductionRules.TryStartOnLine(home, pz));
                yield return Frames(5);
                Assert.AreEqual(BaseUnitProduction.ProductionState.WaitingForCapacity, line.State);
                until = Time.realtimeSinceStartup + 0.5f;
                while (Time.realtimeSinceStartup < until) yield return null;
                Assert.IsTrue(res.TryGetBalance(ResourceType.Gold, out long gold4));
                half.Cell.Click();
                Assert.AreNotEqual(HalfTimeBuildResult.Accelerated, half.LastHalfTimeResult);
                Assert.IsTrue(res.TryGetBalance(ResourceType.Gold, out long gold5));
                Assert.AreEqual(gold4, gold5, "nothing charged while waiting for capacity");
                Assert.AreEqual(55.0, line.CurrentRemainingSeconds, 1e-6, "the waiting order keeps its full time");
            }
            finally
            {
                TroopGroups.GroupLimitOverride = null;
            }

            controller.HoverExitGrace = 0.2f;
            yield return new ExitPlayMode();
        }
    }
}
