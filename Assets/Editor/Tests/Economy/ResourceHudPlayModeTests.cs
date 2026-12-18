using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Ironveil.Economy.Tests
{
    /// <summary>
    /// Real Play Mode tests of the Stage 4 HUD in the actual MainBuild and World Explorer scenes: automatic creation,
    /// one HUD across scene switches, live values, Explorer layout against the real ExplorerWorldUI rectangles,
    /// pointer blocking, and the Base Management Menu's components and sorting order.
    /// </summary>
    public class ResourceHudPlayModeTests
    {
        private const float SceneLoadTimeoutSeconds = 120f;

        [UnityTest]
        public IEnumerator MainBuild_ShowsHud_AndMenuStillWorks()
        {
            yield return new EnterPlayMode();
            LogAssert.ignoreFailingMessages = true;
            try
            {
                Time.timeScale = 0f;
                yield return LoadScene(ResourceManagerTests.MainBuildPath);
                yield return null; // HUD LateUpdate

                ResourceHud hud = AssertSingleHud();
                ResourceManager manager = ResourceManager.Instance;
                Assert.AreSame(manager, hud.BoundManager);
                Assert.AreEqual("DontDestroyOnLoad", hud.gameObject.scene.name);
                Assert.AreEqual(80, hud.Canvas.sortingOrder);
                Assert.AreEqual(ResourceHudPlacementMode.FullWidthTop, hud.Placement.mode);
                Assert.IsTrue(hud.Canvas.isActiveAndEnabled && hud.Bar.gameObject.activeInHierarchy);
                Assert.AreEqual("1,300,000", hud.Items[(int)ResourceType.Concrete].Value.text);
                Assert.AreEqual(1, ResourceHudTests.CountHudHandlers(manager, "ResourceChanged"));

                // Live update after spending in the real scene.
                manager.TrySpend(ResourceType.Concrete, 250_000);
                Assert.AreEqual("1,050,000", hud.Items[(int)ResourceType.Concrete].Value.text);
                yield return null;
                Assert.AreEqual("in 5.0s", hud.Items[(int)ResourceType.Concrete].Status.text, "Paused: countdown holds.");

                // Pointer: an EventSystem exists, and the HUD blocks the world only inside the bar.
                Assert.IsNotNull(EventSystem.current ?? Object.FindAnyObjectByType<EventSystem>(), "EventSystem required for pointer-over-UI checks.");
                Rect bar = BarScreenRect(hud);
                Assert.IsTrue(HudHit(new Vector2(bar.center.x, bar.center.y)), "Pointer over the HUD must count as over UI.");
                Assert.IsTrue(HudHit(new Vector2(bar.xMin + 3, bar.yMax - 3)), "Corner of the bar.");
                Assert.IsFalse(HudHit(new Vector2(bar.center.x, bar.yMin - 20)), "Below the HUD the world stays interactive.");
                Assert.IsFalse(HudHit(new Vector2(Screen.width * 0.5f, Screen.height * 0.5f)));

                // Base Management Menu: same components as before, sorting order 90 above the HUD.
                BaseMenuBootstrap menu = BaseMenuBootstrap.Instance;
                Assert.IsNotNull(menu, "Base menu bootstrap must still be created.");
                Assert.IsNotNull(menu.GetComponent<BaseHoverController>());
                Assert.IsNotNull(menu.GetComponent<BaseMenuController>());
                BaseMenuView view = menu.GetComponent<BaseMenuView>();
                Assert.IsNotNull(view);
                if (view.Canvas != null)
                {
                    Assert.AreEqual(90, view.Canvas.sortingOrder);
                    Assert.Greater(view.Canvas.sortingOrder, hud.Canvas.sortingOrder, "Menu stays above the HUD.");
                }
                Assert.IsNotNull(Object.FindAnyObjectByType<RTSMainCamera>(), "MainBuild camera is untouched.");
            }
            finally
            {
                Time.timeScale = 1f;
            }
            yield return new ExitPlayMode();
        }

        [UnityTest]
        public IEnumerator SceneTransitions_KeepOneHud_WithTheSameState()
        {
            yield return new EnterPlayMode();
            LogAssert.ignoreFailingMessages = true;
            try
            {
                Time.timeScale = 0f;
                yield return LoadScene(ResourceManagerTests.MainBuildPath);
                ResourceHud hud = AssertSingleHud();
                ResourceManager manager = ResourceManager.Instance;
                manager.TrySpend(ResourceType.Iron, 300_000);
                manager.TrySpend(ResourceType.Gold, 1_234);

                // --- World Explorer
                yield return LoadScene(ResourceManagerTests.WorldExplorerPath);
                yield return null;
                Assert.AreSame(hud, AssertSingleHud(), "Same HUD instance after the scene switch.");
                Assert.AreEqual(1, ResourceHudTests.CountHudHandlers(manager, "ResourceChanged"), "No duplicate subscription.");
                Assert.AreEqual(1, ResourceHudTests.CountHudHandlers(manager, "LedgerReset"));
                Assert.AreEqual("600,000", hud.Items[(int)ResourceType.Iron].Value.text);
                Assert.AreEqual("8,766", hud.Items[(int)ResourceType.Gold].Value.text);

                ExplorerWorldUI explorer = Object.FindAnyObjectByType<ExplorerWorldUI>();
                Assert.IsNotNull(explorer);
                Canvas explorerCanvas = explorer.PanelRect.GetComponentInParent<Canvas>().rootCanvas;
                Assert.AreEqual(100, explorerCanvas.sortingOrder);
                Assert.Less(hud.Canvas.sortingOrder, explorerCanvas.sortingOrder);
                Assert.AreEqual(ResourceHudPlacementMode.ExplorerTopLeft, hud.Placement.mode, "Explorer layout without the panel.");

                // Refinement phase 2: the information panel and the controls card are hidden, the HUD starts at the left.
                Assert.IsFalse(explorer.InformationPanelsVisible);
                Assert.IsFalse(explorer.PanelRect.gameObject.activeInHierarchy, "IRONVEIL WORLD EXPLORER panel hidden");
                Assert.IsFalse(explorer.ControlsRect.gameObject.activeInHierarchy, "Controls panel hidden");
                Rect bar = BarScreenRect(hud);
                Assert.LessOrEqual(bar.xMin, 40f, $"HUD {bar} starts close to the left edge");
                Assert.GreaterOrEqual(bar.xMin, 0f);
                Assert.LessOrEqual(bar.xMax, Screen.width + 0.5f);

                // Task 2 fix (2026-12-03): New World and Share World stay reachable in gameplay, in the World Actions bar
                // just below the HUD (the same buttons and listeners as in the information panel). The Explorer regenerates
                // a random seed after start-up, so wait until its world is ready (buttons disabled while generating).
                ExplorerWorldManager world = explorer.GetComponent<ExplorerWorldManager>();
                float readyDeadline = Time.realtimeSinceStartup + 180f;
                while (!world.IsReady && Time.realtimeSinceStartup < readyDeadline) yield return null;
                Assert.IsTrue(world.IsReady, "World Explorer ready");
                yield return null;
                Assert.IsTrue(explorer.ActionsRect.gameObject.activeInHierarchy, "World Actions bar shown");
                Assert.IsTrue(explorer.NewWorldButton.gameObject.activeInHierarchy, "New World visible");
                Assert.IsTrue(explorer.ShareButton.gameObject.activeInHierarchy, "Share World visible");
                Assert.IsTrue(explorer.NewWorldButton.transform.IsChildOf(explorer.ActionsRect));
                Assert.IsTrue(explorer.ShareButton.transform.IsChildOf(explorer.ActionsRect));
                Rect actions = ScreenRect(explorer.ActionsRect);
                Assert.IsFalse(bar.Overlaps(actions), $"HUD {bar} overlaps the World Actions bar {actions}");
                Assert.Less(actions.yMax, bar.yMin + 0.5f, "World Actions below the HUD");
                Assert.GreaterOrEqual(actions.xMin, 0f);
                Assert.LessOrEqual(actions.xMax, Screen.width + 0.5f);
                Assert.GreaterOrEqual(actions.yMin, 0f, "inside the screen");
                foreach (UnityEngine.UI.Button button in new[] { explorer.NewWorldButton, explorer.ShareButton })
                {
                    Rect r = ScreenRect((RectTransform)button.transform);
                    Assert.IsTrue(actions.Contains(r.center), $"{button.name} inside the bar");
                    Assert.IsTrue(button.interactable, $"{button.name} clickable once the world is ready");
                }

                // Share World works through its button: a copy result (or the fallback) is reported in the bar's status line.
                explorer.ShareButton.onClick.Invoke();
                float shareDeadline = Time.realtimeSinceStartup + 5f;
                while (world.LastShareOutcome == ExplorerWorldManager.ShareOutcome.None && Time.realtimeSinceStartup < shareDeadline) yield return null;
                Assert.AreNotEqual(ExplorerWorldManager.ShareOutcome.None, world.LastShareOutcome, "Share World ran");
                StringAssert.IsMatch("Link copied|Clipboard unavailable|Copy failed", explorer.StatusText.text);
                Assert.IsTrue(explorer.StatusText.transform.IsChildOf(explorer.ActionsRect), "share feedback shown in the bar");

                // The New World indicator appears below the HUD, never over it.
                typeof(ExplorerWorldUI).GetMethod("ShowIndicator", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                    .Invoke(explorer, new object[] { "Generating a new base arrangement...", true, -1f });
                yield return null;
                Rect ind = ScreenRect(explorer.IndicatorRect);
                Assert.IsFalse(bar.Overlaps(ind), $"HUD {bar} overlaps the Explorer indicator {ind}.");
                Assert.Less(ind.yMax, bar.yMin + 0.5f, "indicator below the HUD");
                explorer.IndicatorRect.gameObject.SetActive(false);

                // Final adjustment (2026-12-03): the World Actions bar at 1920x1080, 2560x1440 and 1366x768 (96 dpi). Both
                // overlay canvases are laid out for that screen; rectangles are measured from the top-left corner, where
                // the HUD and the bar are anchored, so they are the positions that screen would show. The indicator is
                // anchored at the TOP CENTRE: the batch screen is narrower than the size laid out for, so its measured
                // rectangle is moved by half the width difference to where that screen would centre it.
                foreach (Vector2 size in new[] { new Vector2(1920f, 1080f), new Vector2(2560f, 1440f), new Vector2(1366f, 768f) })
                {
                    hud.ViewportOverride = size; hud.DpiOverride = 96f; hud.UpdateLayout(true);
                    explorer.ScreenSizeOverride = size; explorer.DpiOverride = 96f;
                    for (int i = 0; i < 3; i++) yield return null;
                    typeof(ExplorerWorldUI).GetMethod("ShowIndicator", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                        .Invoke(explorer, new object[] { "Generating a new base arrangement...", true, -1f });
                    for (int i = 0; i < 2; i++) yield return null;
                    Rect hudTL = TopLeft(BarScreenRect(hud)), act = TopLeft(ScreenRect(explorer.ActionsRect)), indTL = TopLeft(ScreenRect(explorer.IndicatorRect));
                    indTL.x += (size.x - Screen.width) * 0.5f;
                    string at = $"at {size.x}x{size.y}: HUD {hudTL}, World Actions {act}, indicator {indTL}";
                    Assert.IsFalse(hudTL.Overlaps(act), "World Actions overlaps the HUD " + at);
                    Assert.GreaterOrEqual(act.yMin, hudTL.yMax + 4f, "World Actions below the HUD with a gap " + at);
                    Assert.IsFalse(indTL.Overlaps(act), "World Actions overlaps the New World indicator " + at);
                    Assert.IsFalse(hudTL.Overlaps(indTL), "indicator overlaps the HUD " + at);
                    Assert.GreaterOrEqual(act.xMin, 4f, "left margin " + at);
                    Assert.LessOrEqual(act.xMax, size.x - 4f, "inside the screen " + at);
                    Assert.LessOrEqual(act.yMax, size.y * 0.5f, "near the top, clear of the rest of the screen " + at);
                    foreach (UnityEngine.UI.Button button in new[] { explorer.NewWorldButton, explorer.ShareButton })
                        Assert.IsTrue(act.Contains(TopLeft(ScreenRect((RectTransform)button.transform)).center), $"{button.name} inside the bar " + at);
                    Debug.Log("World Actions layout " + at);
                    explorer.IndicatorRect.gameObject.SetActive(false);
                }

                hud.ViewportOverride = null; hud.DpiOverride = null; hud.UpdateLayout(true);
                explorer.ScreenSizeOverride = null; explorer.DpiOverride = null;
                yield return null;

                manager.TrySpend(ResourceType.Fuel, 10_000);
                Assert.AreEqual("90,000", hud.Items[(int)ResourceType.Fuel].Value.text, "Live in World Explorer.");

                // --- back to MainBuild
                yield return LoadScene(ResourceManagerTests.MainBuildPath);
                yield return null;
                Assert.AreSame(hud, AssertSingleHud());
                Assert.AreEqual(ResourceHudPlacementMode.FullWidthTop, hud.Placement.mode);
                Assert.AreEqual("90,000", hud.Items[(int)ResourceType.Fuel].Value.text);
                Assert.AreEqual(1, ResourceHudTests.CountHudHandlers(manager, "ResourceChanged"));
                Assert.AreEqual(1, ResourceManager.LedgersCreatedThisSession, "The HUD never creates a ledger.");

                // Ledger reset in Play Mode reaches the HUD.
                Assert.IsTrue(manager.ResetToInitialConfiguration());
                Assert.AreEqual("900,000", hud.Items[(int)ResourceType.Iron].Value.text);
            }
            finally
            {
                Time.timeScale = 1f;
            }
            yield return new ExitPlayMode();
        }

        [UnityTest]
        public IEnumerator WorldExplorer_ShowsHud_AndDestroyedHudUnsubscribes()
        {
            yield return new EnterPlayMode();
            LogAssert.ignoreFailingMessages = true;
            try
            {
                Time.timeScale = 1f;
                yield return LoadScene(ResourceManagerTests.WorldExplorerPath);
                yield return null;
                ResourceHud hud = AssertSingleHud();
                ResourceManager manager = ResourceManager.Instance;
                Assert.AreEqual("10,000", hud.Items[(int)ResourceType.Gold].Value.text);

                // Refinement phase 2: a map with a Home Base starts at Group Limit 9 and Base Limit 10.
                float waitStart = Time.realtimeSinceStartup;
                while (!PlayerHomeBase.HasHomeBase)
                {
                    Assert.Less(Time.realtimeSinceStartup - waitStart, SceneLoadTimeoutSeconds, "World Explorer never spawned its Home Base.");
                    yield return null;
                }
                yield return null;
                Assert.AreEqual("0/9", hud.Items[(int)ResourceType.GroupLimit].Value.text, "Group Limit on a Home Base map");
                Assert.AreEqual("1/10", hud.Item(ResourceHudEntry.BaseLimit).Value.text, "Base Limit on a Home Base map");

                // Real-time replenishment through Update -> ledger -> event -> HUD.
                manager.TrySpend(ResourceType.Aluminium, 50_000);
                float start = Time.realtimeSinceStartup;
                while (manager.Ledger.GetBalance(ResourceType.Aluminium) == 350_000)
                {
                    Assert.Less(Time.realtimeSinceStartup - start, 60f, "No replenishment within 60 s.");
                    yield return null;
                }
                yield return null;
                Assert.AreEqual(ResourceHudFormat.Amount(manager.Ledger.GetBalance(ResourceType.Aluminium)),
                    hud.Items[(int)ResourceType.Aluminium].Value.text);
                StringAssert.StartsWith("in ", hud.Items[(int)ResourceType.Aluminium].Status.text);

                // Destroy: subscriptions removed; the next scene load creates exactly one new HUD.
                Object.Destroy(hud.gameObject);
                yield return null;
                Assert.IsTrue(hud == null);
                Assert.AreEqual(0, ResourceHudTests.CountHudHandlers(manager, "ResourceChanged"));
                Assert.AreEqual(0, ResourceHudTests.CountHudHandlers(manager, "LedgerReset"));

                yield return LoadScene(ResourceManagerTests.WorldExplorerPath);
                yield return null;
                ResourceHud again = AssertSingleHud();
                Assert.AreEqual(1, ResourceHudTests.CountHudHandlers(manager, "ResourceChanged"));
                Assert.AreEqual(ResourceHudFormat.Amount(manager.Ledger.GetBalance(ResourceType.Aluminium)),
                    again.Items[(int)ResourceType.Aluminium].Value.text);
            }
            finally
            {
                Time.timeScale = 1f;
            }
            yield return new ExitPlayMode();
        }

        // ------------------------------------------------------------ helpers

        private static ResourceHud AssertSingleHud()
        {
            ResourceHud[] all = Object.FindObjectsByType<ResourceHud>(FindObjectsInactive.Include);
            Assert.AreEqual(1, all.Length, "Exactly one Resource HUD.");
            Assert.AreSame(all[0], ResourceHud.Instance);
            int canvases = 0;
            foreach (Canvas c in Object.FindObjectsByType<Canvas>(FindObjectsInactive.Include))
                if (c.name == ResourceHud.CanvasName) canvases++;
            Assert.AreEqual(1, canvases, "Exactly one HUD canvas.");
            return all[0];
        }

        private static readonly Vector3[] Corners = new Vector3[4];

        /// <summary>Screen rect (pixels, bottom-left origin) of an overlay-canvas element.</summary>
        private static Rect ScreenRect(RectTransform rt)
        {
            rt.GetWorldCorners(Corners);
            return Rect.MinMaxRect(Corners[0].x, Corners[0].y, Corners[2].x, Corners[2].y);
        }

        private static Rect BarScreenRect(ResourceHud hud) => ScreenRect(hud.Bar);

        /// <summary>A screen-pixel rect (bottom-left origin) measured from the screen's top-left corner instead.</summary>
        private static Rect TopLeft(Rect r) => Rect.MinMaxRect(r.xMin, Screen.height - r.yMax, r.xMax, Screen.height - r.yMin);

        private static bool HudHit(Vector2 screenPoint)
        {
            EventSystem es = EventSystem.current ?? Object.FindAnyObjectByType<EventSystem>();
            var data = new PointerEventData(es) { position = screenPoint };
            var results = new List<RaycastResult>();
            es.RaycastAll(data, results);
            foreach (RaycastResult r in results)
                if (r.gameObject != null && r.gameObject.GetComponentInParent<ResourceHud>() != null) return true;
            return false;
        }

        private static IEnumerator LoadScene(string path)
        {
            Scene scene = EditorSceneManager.LoadSceneInPlayMode(path, new LoadSceneParameters(LoadSceneMode.Single));
            float start = Time.realtimeSinceStartup;
            while (!scene.isLoaded)
            {
                if (Time.realtimeSinceStartup - start > SceneLoadTimeoutSeconds)
                    Assert.Fail($"Timed out loading {path}.");
                yield return null;
            }
            yield return null;
        }
    }
}
