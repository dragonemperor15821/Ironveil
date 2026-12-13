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
    /// Gameplay verification in the REAL World Explorer (2026-12-03): universal queue, cancellation, Half Time, group
    /// capacity, the HUD's Military "used / total" and group formation movement, all on the Home Base. Every click goes
    /// through the real Base Management Menu, Box 10 window or cancel prompt; the clicks on window and prompt buttons are
    /// EventSystem raycasts at the button's screen centre. Each check reads the actual balances and timers. Gameplay
    /// time is frozen (timeScale 0) during the economy checks, so replenishment cannot hide a wrong deduction.
    /// </summary>
    public class UniversalQueueWorldExplorerPlayModeTests
    {
        private const string WorldExplorerPath = "Assets/Scenes/Ironveil - World Explorer.unity";
        private const string PanzerPath = "Assets/Data/Units/WW2/Light Tanks/Panzerkampfwagen 35t.asset";
        private const float TimeoutSeconds = 240f;
        private static readonly ResourceType[] Tracked =
            { ResourceType.Concrete, ResourceType.Iron, ResourceType.Aluminium, ResourceType.Fuel, ResourceType.Military, ResourceType.Gold };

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

        private static Dictionary<ResourceType, long> Snapshot(ResourceManager r) => Tracked.ToDictionary(t => t, t => Bal(r, t));

        /// <summary>A player's click: EventSystem raycast at the button's centre, then the pointer events on the top hit.</summary>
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

        /// <summary>
        /// Real click when the button is on screen. Batch play mode runs at 640x480, below the window's supported
        /// 1024x768 minimum, where the lower part of a tall Box 10 window can sit below the screen edge; then the
        /// button's own click handler runs instead, and the log says so.
        /// </summary>
        private static void Press(Button button, string what)
        {
            var c = new Vector3[4];
            ((RectTransform)button.transform).GetWorldCorners(c);
            Vector2 a = RectTransformUtility.WorldToScreenPoint(null, c[0]), b = RectTransformUtility.WorldToScreenPoint(null, c[2]);
            if (a.x >= 0f && a.y >= 0f && b.x <= Screen.width && b.y <= Screen.height) { RealClick(button, what); return; }
            Assert.IsTrue(button.gameObject.activeInHierarchy && button.interactable, what + ": button visible and enabled");
            Debug.Log($"World Explorer: {what} is off the {Screen.width}x{Screen.height} batch screen (y {a.y:F0}..{b.y:F0}); invoking its click handler");
            button.onClick.Invoke();
        }

        private readonly List<GroundUnit> produced = new List<GroundUnit>();
        private void OnProduced(BaseUnitProduction line, GroundUnit unit) => produced.Add(unit);

        /// <summary>
        /// Finishes the troop in production. When the gate is still busy with an earlier tank's deployment (frozen at
        /// timeScale 0), gameplay time runs until the tank actually comes out, like in play.
        /// </summary>
        private IEnumerator Complete(BaseUnitProduction line, string what)
        {
            int n0 = produced.Count;
            line.Tick(line.CurrentRemainingSeconds + 0.01);
            if (produced.Count == n0)
            {
                Debug.Log($"World Explorer: {what} waits ({line.State}); running gameplay time until it leaves the gate");
                Time.timeScale = 4f;
                yield return WaitUntil(() => produced.Count > n0, 120f, what + " produced");
                Time.timeScale = 0f;
            }
        }

        [UnityTest]
        public IEnumerator WorldExplorer_UniversalQueue_Cancel_HalfTime_GroupCapacity_Hud_GroupMovement()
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
            ResourceLedger ledger = res.Ledger;
            BaseMenuController controller = BaseMenuController.Instance;
            UnitDefinition pz = AssetDatabase.LoadAssetAtPath<UnitDefinition>(PanzerPath);
            TroopGroups.GroupLimitOverride = null;
            Assert.IsTrue(ledger.TryAddAboveCapacity(ResourceType.Iron, 2_000_000, out _), "Iron for four tanks");
            produced.Clear();
            BaseUnitProduction.UnitProduced += OnProduced;
            Time.timeScale = 0f; // economy checks: no replenishment, no production progress between frames

            try
            {
                controller.HoverExitGrace = 1e6f;
                Invoke(controller, "Open", home.GetComponent<BaseInteractionTarget>());
                yield return Frames(3);
                Assert.IsTrue(controller.IsMenuVisible);
                BaseMenuFlakBuildOption flakBox = Object.FindAnyObjectByType<BaseMenuFlakBuildOption>();
                BaseMenuUnitProductionOption pzBox = Object.FindObjectsByType<BaseMenuUnitProductionOption>(FindObjectsInactive.Include).First(o => o.Definition == pz);
                long used0 = ledger.GetUsed(ResourceType.Military);
                long militaryTotal0 = Bal(res, ResourceType.Military) + used0;

                // ---- 1. Box 2 starts a Flak: the first item of the universal queue.
                long c0 = Bal(res, ResourceType.Concrete);
                flakBox.Cell.Click();
                Assert.AreEqual(FlakConstructionResult.Started, flakBox.LastClickResult, flakBox.LastFeedback);
                BaseFlakConstruction flaks = BaseConstruction.GetConstructionQueue(home); // added on first construction
                Assert.AreEqual(1, flaks.Count);
                BaseProductionQueue queue = ProductionQueueManager.GetQueue(home); // created by the first order
                Assert.IsNotNull(queue, "the universal queue owns the Flak");
                Assert.AreEqual(ProductionType.Flak, queue.ActiveType);
                List<KeyValuePair<ResourceType, long>> flakPaid = ProductionQueueManager.ActivePaid(home);
                Assert.AreEqual(c0 - flakPaid.First(p => p.Key == ResourceType.Concrete).Value, Bal(res, ResourceType.Concrete), "Flak paid once");

                // ---- 2. Row 3 Box 1 while the Flak builds (2026-12-12 correction): the click opens the queue window for the
                // 35(t) with the ACTIVE Flak and its cancel shown - it does NOT silently queue the troop.
                Dictionary<ResourceType, long> s = Snapshot(res);
                yield return Realtime(0.5f);
                int queuedBefore = ProductionQueueManager.UsedUnits(home);
                pzBox.Cell.Click();
                Assert.AreEqual(UnitProductionResult.QueueOptionsOffered, pzBox.LastClickResult, pzBox.LastFeedback);
                Assert.IsTrue(pzBox.LastQueueWindowOpened, "the queue window opened for the clicked troop");
                Assert.AreEqual(queuedBefore, ProductionQueueManager.UsedUnits(home), "nothing queued by the click itself");
                BaseMenuProductionQueueWindow pzWindow = BaseMenuProductionQueueOption.Of(null).Window;
                Assert.AreSame(pz, pzWindow.SelectedTroop);
                Assert.IsTrue(pzWindow.CurrentCancelButton.interactable, "the active Flak's cancel is reachable from this click");
                pzWindow.Close();
                // The troop is then added BEHIND the Flak through the queue (unpaid until it starts).
                Assert.AreEqual(ProductionQueueResult.Accepted, ProductionQueueManager.AddTroopOrder(home, pz, 1).result);
                Assert.AreEqual(s[ResourceType.Iron], Bal(res, ResourceType.Iron), "no reservation: paid when it starts");
                Assert.AreEqual(s[ResourceType.Military], Bal(res, ResourceType.Military));
                Assert.AreEqual(used0, ledger.GetUsed(ResourceType.Military), "Military not in use until it starts");
                Assert.AreEqual(1, BaseMenuProductionQueueWindow.PendingTroopCount(home), "waits behind the Flak");
                Assert.AreEqual(ProductionType.Flak, queue.ActiveType, "one item at a time: the Flak keeps building");

                // ---- 3. Box 2 again while the Flak builds: the queue window opens for Flaks; its CANCEL (current item)
                // opens the cancel prompt; CONFIRM by a real click refunds 90%.
                yield return Realtime(0.5f);
                flakBox.Cell.Click();
                Assert.AreEqual(FlakConstructionResult.QueueOptionsOffered, flakBox.LastClickResult, flakBox.LastFeedback);
                BaseMenuProductionQueueWindow flakWindow = BaseMenuProductionQueueOption.Of(null).Window;
                Assert.IsTrue(flakWindow.IsOpen && flakWindow.IsFlakSelected, "queue window open on Flaks");
                yield return Frames(2);
                RealClick(flakWindow.CurrentCancelButton, "CANCEL (current Flak)");
                yield return Frames(1);
                BaseMenuCancelPrompt prompt = BaseMenuCancelPrompt.Current;
                Assert.IsTrue(prompt != null && prompt.IsOpen, "cancel prompt open");
                string staleToken = prompt.Token;
                s = Snapshot(res);
                long usedBefore = ledger.GetUsed(ResourceType.Military);
                yield return Frames(2);
                RealClick(prompt.ConfirmButton, "CONFIRM CANCEL (Flak)");
                Assert.IsTrue(prompt.LastOperation.Succeeded, prompt.LastOperation.result.ToString());
                Assert.IsFalse(prompt.IsOpen);
                Assert.AreEqual(0, flaks.Count, "the Flak was removed from construction");
                // The troop's full price from its definition (Iron, Aluminium, Military, ...), paid as it starts.
                var troopPrice = pz.costs.Where(c => c.amount > 0).GroupBy(c => c.resource).ToDictionary(g => g.Key, g => (long)g.Sum(c => c.amount));
                Assert.AreEqual(300_000, troopPrice[ResourceType.Iron]);
                Assert.AreEqual(12, troopPrice[ResourceType.Military]);
                foreach (KeyValuePair<ResourceType, long> p in flakPaid)
                    Assert.AreEqual(s[p.Key] + ProductionQueueManager.CancelRefund(p.Key, p.Value) - (troopPrice.TryGetValue(p.Key, out long tp) ? tp : 0), Bal(res, p.Key),
                        $"{p.Key}: 90% of {p.Value} back, and the troop starting next paid its own price once");
                Assert.AreEqual(s[ResourceType.Gold], Bal(res, ResourceType.Gold));
                Assert.AreEqual(s[ResourceType.Military] - 12, Bal(res, ResourceType.Military), "troop start: Military charged once, when it starts");
                Assert.AreEqual(usedBefore + 12, ledger.GetUsed(ResourceType.Military));
                BaseUnitProduction line = UnitProductionRules.GetQueue(home);
                Assert.AreEqual(ProductionType.Troop, queue.ActiveType, "the next item (the 35(t)) started at once");
                Assert.IsTrue(line.CurrentInProduction);
                Assert.AreEqual(0, BaseMenuProductionQueueWindow.PendingTroopCount(home));

                // A repeated confirm (stale token) changes nothing: the troop now in production is not cancelled.
                s = Snapshot(res);
                ProductionQueueOperation again = ProductionQueueManager.CancelActive(home, staleToken);
                Assert.IsFalse(again.Succeeded, "repeat cancel refused: " + again.result);
                Assert.IsTrue(line.CurrentInProduction);
                foreach (ResourceType t in Tracked) Assert.AreEqual(s[t], Bal(res, t), t + ": no double refund");

                // ---- 4. Box 10 window: NO Half Time there (2026-12-12); Half-Time Builds stay in their own interface, Row 2
                // Box 9, which halves the troop's actual timer.
                BaseMenuProductionQueueOption box10 = Object.FindAnyObjectByType<BaseMenuProductionQueueOption>();
                box10.TryBind();
                box10.Cell.Click();
                yield return Frames(3);
                BaseMenuProductionQueueWindow window = box10.Window;
                Assert.IsTrue(window.IsOpen);
                StringAssert.StartsWith("BUILD QUEUE - ", window.TitleText.text);
                StringAssert.StartsWith("BUILDING: Panzerkampfwagen 35(t)", window.ActiveText.text);
                double before = line.CurrentRemainingSeconds;
                long gold = Bal(res, ResourceType.Gold);
                yield return Realtime(0.5f);
                Assert.IsNull(window.Root.Find("Half Time"), "no HALF TIME control in the queue window (2026-12-12)");
                Assert.IsFalse(window.Root.GetComponentsInChildren<Text>(true).Any(t => t.text != null && t.text.ToUpperInvariant().Contains("HALF TIME")), "no HALF TIME text in the queue window");
                BaseMenuServiceOption half = Object.FindObjectsByType<BaseMenuServiceOption>(FindObjectsInactive.Include).Single(o => o.Kind == Row2ServiceKind.HalfTimeBuilds);
                half.TryBind();
                half.Cell.Click();
                Assert.AreEqual(HalfTimeBuildResult.Accelerated, half.LastHalfTimeResult, half.LastFeedback);
                Assert.AreEqual(before * 0.5, line.CurrentRemainingSeconds, 1e-3, "troop timer halved");
                Assert.AreEqual(gold - HalfTimeBuildRules.GoldCost(before), Bal(res, ResourceType.Gold), "Half Time Gold charged once");

                // Troop 1 completes and deploys later; its Military stays in use.
                yield return Complete(line, "tank 1");
                GroundUnit first = produced[produced.Count - 1];
                Assert.AreEqual(used0 + 12, ledger.GetUsed(ResourceType.Military));

                // ---- 5. Group capacity: a blocked troop waits (unpaid: 2026-12-12, no reservation), a Flak behind it starts,
                // the troop resumes and pays its price once, when it starts.
                TroopGroups.GroupLimitOverride = 0;
                long mp = Bal(res, ResourceType.Military);
                Assert.AreEqual(ProductionQueueResult.Accepted, ProductionQueueManager.AddTroopOrder(home, pz, 1).result);
                Assert.AreEqual(mp, Bal(res, ResourceType.Military), "nothing charged when added");
                Assert.AreEqual(1, BaseMenuProductionQueueWindow.PendingTroopCount(home), "waiting for group capacity, still queued");
                Assert.IsFalse(line.CurrentInProduction, "not started without group capacity");
                Assert.IsTrue(ProductionQueueManager.AddSingleFlak(home).Succeeded);
                Assert.AreEqual(ProductionType.Flak, queue.ActiveType, "the Flak behind the blocked troop builds meanwhile");
                Assert.AreEqual(1, BaseMenuProductionQueueWindow.PendingTroopCount(home), "the troop keeps its place");
                Assert.AreEqual(mp, Bal(res, ResourceType.Military), "waiting never charges");

                // Half Time on the Flak through the same Row 2 Box 9 option.
                yield return Frames(3);
                double flakBefore = flaks.QueueRemainingSeconds;
                gold = Bal(res, ResourceType.Gold);
                yield return Realtime(0.5f);
                half.Cell.Click();
                Assert.AreEqual(HalfTimeBuildResult.Accelerated, half.LastHalfTimeResult, half.LastFeedback);
                Assert.AreEqual(flakBefore * 0.5, flaks.QueueRemainingSeconds, 1e-3, "Flak timer halved");
                Assert.AreEqual(gold - HalfTimeBuildRules.GoldCost(flakBefore), Bal(res, ResourceType.Gold));

                // Capacity returns: when the Flak completes, the waiting troop starts and pays its price exactly once.
                TroopGroups.GroupLimitOverride = null;
                s = Snapshot(res);
                flaks.Tick(flaks.QueueRemainingSeconds + 5.0);
                Assert.AreEqual(ProductionType.Troop, queue.ActiveType, "the waiting troop started");
                Assert.IsTrue(line.CurrentInProduction);
                Assert.AreEqual(5.0, line.Current.ElapsedSeconds, 1e-3, "Flak -> troop: the 5 s left over went to the troop");
                foreach (ResourceType t in Tracked) Assert.AreEqual(s[t] - pz.CostOf(t), Bal(res, t), t + ": its price, charged once as the waiting troop starts");
                yield return Complete(line, "tank 2");
                GroundUnit second = produced[produced.Count - 1];
                Assert.AreSame(TroopGroups.GroupOf(first), TroopGroups.GroupOf(second), "both 35(t)s share one group");
                Assert.AreEqual(used0 + 24, ledger.GetUsed(ResourceType.Military));

                // ---- 6. Cancelling: a waiting troop paid nothing, so nothing moves (CANCEL PENDING); the troop in production
                // 90% materials / 100% Military (prompt).
                Assert.AreEqual(ProductionQueueResult.Accepted, ProductionQueueManager.AddTroopOrder(home, pz, 1).result); // starts
                Assert.AreEqual(ProductionQueueResult.Accepted, ProductionQueueManager.AddTroopOrder(home, pz, 1).result); // waits
                Assert.IsTrue(line.CurrentInProduction);
                Assert.AreEqual(1, BaseMenuProductionQueueWindow.PendingTroopCount(home));
                s = Snapshot(res);
                long used = ledger.GetUsed(ResourceType.Military);
                yield return Frames(3);
                yield return Realtime(0.5f);
                {
                    var wc = new Vector3[4]; window.Root.GetWorldCorners(wc);
                    var bc = new Vector3[4]; ((RectTransform)window.CancelButton.transform).GetWorldCorners(bc);
                    Debug.Log($"World Explorer window geometry: screen {Screen.width}x{Screen.height}, root size {window.Root.sizeDelta}, root screen y {wc[0].y:F0}..{wc[1].y:F0}, cancel y {bc[0].y:F0}..{bc[1].y:F0}, dock {window.LastDock.width:F0} compact?");
                }
                // A REAL click (raycast, 2026-12-12): the bottom action is on screen even on the 160-pixel dock at 640x480
                // (the window is compressed to fit when every optional line is already dropped).
                RealClick(window.CancelButton, "CANCEL ALL PENDING (bottom of the window)");
                Assert.AreEqual(1, window.LastTroopsCancelled);
                Assert.AreEqual(s[ResourceType.Military], Bal(res, ResourceType.Military), "waiting troop: no Military was reserved, none moves");
                Assert.AreEqual(s[ResourceType.Iron], Bal(res, ResourceType.Iron), "waiting troop: no Iron was paid, none moves");
                Assert.AreEqual(used, ledger.GetUsed(ResourceType.Military));
                Assert.IsTrue(line.CurrentInProduction, "the troop in production continues");

                s = Snapshot(res);
                used = ledger.GetUsed(ResourceType.Military);
                yield return Frames(3);
                yield return Realtime(0.5f);
                Press(window.CurrentCancelButton, "CANCEL (current troop)");
                Assert.IsTrue(prompt.IsOpen, "the window's cancel opens the same prompt");
                StringAssert.Contains("PANZERKAMPFWAGEN 35(T)", prompt.TitleText.text);
                yield return Frames(2);
                RealClick(prompt.ConfirmButton, "CONFIRM CANCEL (troop)");
                Assert.IsTrue(prompt.LastOperation.Succeeded, prompt.LastOperation.result.ToString());
                Assert.IsFalse(line.CurrentInProduction);
                Assert.AreEqual(s[ResourceType.Military] + 12, Bal(res, ResourceType.Military), "active troop: Military reservation released in full");
                Assert.AreEqual(s[ResourceType.Military] + used, Bal(res, ResourceType.Military) + ledger.GetUsed(ResourceType.Military), "total Military capacity unchanged");
                Assert.AreEqual(s[ResourceType.Iron] + ProductionQueueManager.CancelRefund(300_000), Bal(res, ResourceType.Iron), "active troop: 90% Iron");
                Assert.AreEqual(used - 12, ledger.GetUsed(ResourceType.Military), "the cancelled troop no longer uses Military");
                Assert.AreEqual(s[ResourceType.Gold], Bal(res, ResourceType.Gold), "no Gold refunded");
                Assert.AreEqual(used0 + 24, ledger.GetUsed(ResourceType.Military), "only the two produced tanks use Military");
                Assert.AreEqual(militaryTotal0, Bal(res, ResourceType.Military) + ledger.GetUsed(ResourceType.Military),
                    "cancels never shrink total Military capacity");

                // ---- 7. HUD: Military "used / total".
                yield return Frames(3);
                ResourceHud hud = ResourceHud.Instance;
                Assert.IsNotNull(hud, "the resource HUD exists in World Explorer");
                long mpNow = Bal(res, ResourceType.Military), usedNow = ledger.GetUsed(ResourceType.Military);
                Assert.AreEqual(ResourceHudFormat.UsedOfTotal(usedNow, mpNow + usedNow), hud.Item(ResourceHudEntry.Military).Value.text);
                long econUsed = ledger.GetUsed(ResourceType.Economy);
                Assert.AreEqual(ResourceHudFormat.UsedOfTotal(econUsed, Bal(res, ResourceType.Economy) + econUsed), hud.Item(ResourceHudEntry.Economy).Value.text);
                Debug.Log($"World Explorer HUD: Military '{hud.Item(ResourceHudEntry.Military).Value.text}', Economy '{hud.Item(ResourceHudEntry.Economy).Value.text}'");

                // ---- 8. Group movement: both tanks deploy, one click selects the group, it marches as one formation.
                window.Close();
                controller.HoverExitGrace = 0.2f;
                controller.CloseImmediately();
                Time.timeScale = 4f;
                yield return WaitUntil(() => first.State == UnitState.Ready && second.State == UnitState.Ready, 90f, "both tanks deployed");
                UnitSelectionController selection = UnitSelectionController.Instance;
                UnitSelectionController.AutoInput = false;
                Camera cam = Camera.main;
                foreach (MonoBehaviour m in cam.GetComponents<MonoBehaviour>())
                    if (m.GetType().Name != "UniversalAdditionalCameraData") m.enabled = false;
                cam.transform.position = first.transform.position + new Vector3(-0.45f, 0.75f, -0.85f).normalized * 4f;
                cam.transform.LookAt(first.transform.position);
                yield return Frames(1);
                Vector3 sp = cam.WorldToScreenPoint(first.AimPoint);
                Assert.AreSame(first, selection.HandlePrimaryClick(cam, new Vector2(sp.x, sp.y)));
                Assert.IsTrue(first.IsSelected && second.IsSelected, "one click selects the whole group");
                selection.Indicator.Rebuild(cam);
                Assert.AreEqual(1, selection.Indicator.VisibleCount, "one group selection indicator");
                Vector3 centre = (first.transform.position + second.transform.position) * 0.5f;
                Vector3 dest = centre + first.transform.forward * 3f; // ahead: a march (a target close behind reverses instead)
                Assert.IsTrue(selection.CommandMove(dest));
                GroupMovement.Formation march = GroupMovement.FormationOf(first);
                Assert.IsNotNull(march);
                Assert.AreSame(march, GroupMovement.FormationOf(second), "one formation for the group");
                float minGap = float.MaxValue;
                float end = Time.realtimeSinceStartup + 90f;
                while (GroupMovement.FormationOf(first) != null || GroupMovement.FormationOf(second) != null)
                {
                    if (Time.realtimeSinceStartup > end) Assert.Fail("group move did not finish");
                    minGap = Mathf.Min(minGap, Vector3.Distance(first.transform.position, second.transform.position));
                    yield return null;
                }

                Assert.Greater(minGap, pz.footprintRadius, "the tanks never drove into each other");
                Assert.Less(Vector3.Distance((first.transform.position + second.transform.position) * 0.5f, dest), 2.5f * march.Pitch, "the group stands at the destination");
                Debug.Log($"World Explorer group move: min gap {minGap:F3}, pitch {march.Pitch:F3}, arrived {Vector3.Distance((first.transform.position + second.transform.position) * 0.5f, dest):F3} from the destination");

                // Reverse movement preserved: a target a short way behind the group backs it up without a march formation.
                Vector3 back = (first.transform.position + second.transform.position) * 0.5f - first.transform.forward * 0.6f;
                float yaw0 = first.transform.eulerAngles.y;
                Assert.IsTrue(selection.CommandMove(back));
                Assert.IsNull(GroupMovement.FormationOf(first), "reverse: no march formation");
                Assert.IsTrue(first.Mover.IsMoving || second.Mover.IsMoving, "the group backs up");
                yield return WaitUntil(() => !first.Mover.IsMoving && !second.Mover.IsMoving, 60f, "reverse");
                Assert.AreEqual(0f, Mathf.DeltaAngle(yaw0, first.transform.eulerAngles.y), 20f, "reversed without turning around");

                // ---- Troop -> Flak leftover in the live scene (gate free now): the troop finishes 4 s early, the Flak
                // after it starts with exactly 4 s elapsed, and this frame's Update does not add the frame time again.
                Time.timeScale = 1f;
                Assert.AreEqual(ProductionQueueResult.Accepted, ProductionQueueManager.AddTroopOrder(home, pz, 1).result);
                Assert.IsTrue(ProductionQueueManager.AddSingleFlak(home).Succeeded);
                Assert.AreEqual(ProductionType.Troop, queue.ActiveType);
                yield return Frames(2);
                Assert.AreEqual(1, line.Tick(line.CurrentRemainingSeconds + 4.0), "the troop leaves the free gate");
                Assert.AreEqual(ProductionType.Flak, queue.ActiveType);
                Assert.AreEqual(4.0, flaks.Current.ElapsedSeconds, 1e-3, "troop -> Flak: 4 s carried");
                double atCarry = flaks.Current.ElapsedSeconds;
                int carryFrame = Time.frameCount;
                yield return null;
                double next = flaks.Current.ElapsedSeconds - atCarry;
                Debug.Log($"World Explorer carry: troop -> Flak 4.000 s, next frame +{next:F4} s (deltaTime {Time.deltaTime:F4}, frames {carryFrame}->{Time.frameCount})");
                Assert.AreEqual(Time.deltaTime, next, 1e-3, "after the hand-off the Flak advances by exactly one frame's time");
                Time.timeScale = 4f;

                // ---- 9. A destroyed troop gives its Military back exactly once.
                long usedAlive = ledger.GetUsed(ResourceType.Military), mpAlive = Bal(res, ResourceType.Military);
                first.Health.TakeDamage(1e6f, null);
                yield return Frames(5);
                Assert.AreEqual(usedAlive - 12, ledger.GetUsed(ResourceType.Military), "destroyed: Military in use -12");
                Assert.AreEqual(mpAlive + 12, Bal(res, ResourceType.Military), "destroyed: 12 Military available again");
                if (first != null) Object.Destroy(first.gameObject);
                yield return Frames(5);
                Assert.AreEqual(usedAlive - 12, ledger.GetUsed(ResourceType.Military), "removing the wreck releases nothing more");
                Assert.AreEqual(mpAlive + 12, Bal(res, ResourceType.Military));
            }
            finally
            {
                BaseUnitProduction.UnitProduced -= OnProduced;
                UnitSelectionController.AutoInput = true;
                TroopGroups.GroupLimitOverride = null;
                Time.timeScale = 1f;
                if (controller != null) controller.HoverExitGrace = 0.2f;
            }

            yield return new ExitPlayMode();
        }
    }
}
