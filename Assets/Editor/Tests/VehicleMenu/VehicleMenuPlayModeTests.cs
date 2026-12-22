using System.Collections;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace Ironveil.VehicleMenu.Tests
{
    /// <summary>
    /// Vehicle menu phase 1 in the real MainBuild and World Explorer scenes, with a real mouse device and the scene's own
    /// camera. With IRONVEIL_CAPTURE_DIR set, the menu is rendered there.
    /// </summary>
    public class VehicleMenuPlayModeTests
    {
        private Mouse mouse;

        private static IEnumerator Frames(int n) { for (int i = 0; i < n; i++) yield return null; }

        private static IEnumerator Until(System.Func<bool> done, float timeout, string what)
        {
            float end = Time.realtimeSinceStartup + timeout;
            while (!done())
            {
                if (Time.realtimeSinceStartup > end) Assert.Fail("timed out: " + what);
                yield return null;
            }
        }

        private void Point(Vector2 p) => InputSystem.QueueStateEvent(mouse, new MouseState { position = p });

        private static Vector3 Centre(VehicleFacility f) => f.transform.TransformPoint(f.Collider.sharedMesh.bounds.center);

        private static bool BaseMenuShown => BaseMenuController.Instance.IsMenuVisible;

        private static VehicleMenuController Menu => VehicleMenuController.Instance;

        /// <summary>A screen point over <paramref name="f"/> that the game accepts, or false.</summary>
        private static bool TryPoint(VehicleFacility f, out Vector2 point)
        {
            point = default;
            Camera cam = Camera.main;
            if (!f.TryGetScreenRect(cam, out Rect r)) return false;
            foreach (float y in new[] { 0.5f, 0.6f, 0.4f, 0.7f, 0.3f, 0.8f })
            foreach (float x in new[] { 0.5f, 0.6f, 0.4f, 0.7f, 0.3f, 0.8f, 0.2f })
            {
                point = new Vector2(Mathf.Lerp(r.xMin, r.xMax, x), Mathf.Lerp(r.yMin, r.yMax, y));
                if (cam.pixelRect.Contains(point) && VehicleFacilityPicker.Pick(Menu.Facilities, cam.ScreenPointToRay(point), cam.farClipPlane) == f) return true;
            }

            return false;
        }

        private static void Frame(Vector3 at)
        {
            var explorer = Object.FindAnyObjectByType<ExplorerCameraController>();
            if (explorer != null) { explorer.FocusOn(at); return; }
            Object.FindAnyObjectByType<RTSMainCamera>().enabled = false; // framed by the test instead
            Camera.main.orthographicSize = 8f;
            Camera.main.transform.position = at - Camera.main.transform.forward * 200f;
        }

        private static void Render(string name)
        {
            string dir = System.Environment.GetEnvironmentVariable("IRONVEIL_CAPTURE_DIR");
            if (string.IsNullOrEmpty(dir) || SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null) return;
            Directory.CreateDirectory(dir);
            Camera cam = Camera.main;
            int w = (int)Menu.View.ScreenSize.x, h = (int)Menu.View.ScreenSize.y;
            var rt = new RenderTexture(w, h, 24);
            RenderTexture target = cam.targetTexture, active = RenderTexture.active;
            Canvas canvas = Menu.View.Canvas;
            cam.targetTexture = rt;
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
            cam.targetTexture = target;
            RenderTexture.active = active;
            Object.Destroy(tex);
            rt.Release();
        }

        [UnityTest]
        [Timeout(900000)]
        public IEnumerator HangarMenu_WorksWithTheRealMouseAndCamera(
            [Values("Ironveil - World Explorer", "Ironveil - MainBuild")] string sceneName)
        {
            yield return new EnterPlayMode();
            LogAssert.ignoreFailingMessages = true;
            string path = "Assets/Scenes/" + sceneName + ".unity";
            Scene scene = EditorSceneManager.LoadSceneInPlayMode(path, new LoadSceneParameters(LoadSceneMode.Single));
            bool explorer = sceneName.Contains("Explorer");
            if (explorer) yield return Ironveil.WorldGeneration.Tests.WorldGenerationTestUtil.WaitForFinalWorld(scene, path);
            yield return Until(() => (!explorer || Object.FindAnyObjectByType<ExplorerWorldManager>()?.IsReady == true) && BaseRegistry.Count > 300 &&
                                     PlayerHomeBase.HasHomeBase && BaseMenuView.Instance != null && Menu != null, 240f, "world ready");
            yield return Frames(60);

            InputSettings.BackgroundBehavior oldBackground = InputSystem.settings.backgroundBehavior;
            InputSettings.EditorInputBehaviorInPlayMode oldEditor = InputSystem.settings.editorInputBehaviorInPlayMode;
            try
            {
                InputSystem.settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
                InputSystem.settings.editorInputBehaviorInPlayMode = InputSettings.EditorInputBehaviorInPlayMode.AllDeviceInputAlwaysGoesToGameView;
                mouse = InputSystem.AddDevice<Mouse>("Vehicle Menu Test Mouse");
                mouse.MakeCurrent();
                Point(new Vector2(3f, 3f));

                // Every Air-family base of the generated world has its three hangars, and nothing else has any.
                VehicleFacility[] all = Menu.Facilities.Where(f => f != null).ToArray();
                int airBases = Object.FindObjectsByType<BaseFoundation>(FindObjectsInactive.Exclude).Count(f => f.BaseType.StartsWith("Air"));
                Assert.Greater(airBases, 50);
                Assert.AreEqual(3 * airBases, all.Length);
                Assert.IsTrue(all.All(f => f.Target.GetComponent<BaseFoundation>().BaseType.StartsWith("Air")));

                // An Air base whose hangars the scene's camera can see (its direction is fixed).
                Vector3 home = PlayerHomeBase.Current.transform.position;
                VehicleFacility first = null, second = null;
                BaseController b = null;
                foreach (BaseInteractionTarget t in all.Select(f => f.Target).Distinct().OrderBy(t => (t.transform.position - home).sqrMagnitude).Take(40))
                {
                    BaseController c = t.Context.Controller;
                    string owner = c.OwnerId;
                    if (c.IsPlayerOwned) continue;
                    Frame(t.transform.position);
                    yield return Frames(explorer ? 60 : 3);
                    c.SetOwner(BaseController.PlayerOwnerId);
                    VehicleFacility[] seen = all.Where(f => f.Target == t && TryPoint(f, out _)).ToArray();
                    c.SetOwner(owner);
                    if (seen.Length < 2) continue;
                    (b, first, second) = (c, seen[0], seen[1]);
                    break;
                }

                Assert.IsNotNull(b, "a base with two visible hangars");
                string enemy = b.OwnerId;

                // Enemy hangar: nothing.
                b.SetOwner(BaseController.PlayerOwnerId);
                Assert.IsTrue(TryPoint(first, out Vector2 onFirst));
                b.SetOwner(enemy);
                Point(onFirst);
                yield return Frames(30);
                Assert.IsFalse(Menu.IsOpen, "enemy hangar");

                // Own hangar: opens; the base menu stays away.
                b.SetOwner(BaseController.PlayerOwnerId);
                yield return Until(() => Menu.IsOpen, 2f, "menu opens");
                Assert.AreSame(first, Menu.Current);
                Assert.IsTrue(new Rect(0, 0, Screen.width, Screen.height).Contains(Menu.View.ScreenRect.min) && Menu.View.ScreenRect.xMax <= Screen.width && Menu.View.ScreenRect.yMax <= Screen.height, "on screen");
                for (int i = 0; i < 90; i++)
                {
                    yield return null;
                    Assert.IsTrue(Menu.View.IsShown, "steady on the hangar");
                    Assert.IsFalse(BaseMenuShown, "one menu at a time");
                }

                Render(sceneName + " hangar menu");

                // Along the way to the menu, and resting on it.
                Vector2 onMenu = Menu.View.ScreenRect.center;
                for (int i = 0; i <= 10; i++)
                {
                    Point(Vector2.Lerp(onFirst, onMenu, i / 10f));
                    yield return null;
                    Assert.IsTrue(Menu.View.IsShown, "moving to the menu, step " + i);
                }

                for (int i = 0; i < 90; i++)
                {
                    yield return null;
                    Assert.IsTrue(Menu.View.IsShown && !BaseMenuShown, "steady on the menu");
                }

                // Outside both.
                Point(new Vector2(3f, 3f));
                yield return Until(() => !Menu.View.IsShown, 2f, "menu closes");

                // Hangar to hangar.
                Assert.IsTrue(TryPoint(second, out Vector2 onSecond));
                Point(onSecond);
                yield return Until(() => Menu.Current == second, 2f, "second hangar");
                if (!Menu.View.ScreenRect.Contains(onFirst))
                {
                    Point(onFirst);
                    for (int i = 0; i < 10; i++)
                    {
                        yield return null;
                        Assert.IsTrue(Menu.View.IsShown, "no gap while switching");
                    }

                    Assert.AreSame(first, Menu.Current);
                }

                Point(new Vector2(3f, 3f));
                yield return Until(() => !Menu.View.IsShown, 2f, "menu closes");

                // The base itself: its own menu as before, not the hangar's.
                Point(Camera.main.WorldToScreenPoint(b.transform.position));
                yield return Until(() => BaseMenuShown, 5f, "base menu of the same base");
                Assert.IsFalse(Menu.IsOpen);
                Point(new Vector2(3f, 3f));
                yield return Until(() => !BaseMenuShown, 5f, "base menu closes");

                // Lost while open.
                Point(onFirst);
                yield return Until(() => Menu.IsOpen, 2f, "open again");
                b.SetOwner(enemy);
                yield return Frames(2);
                Assert.IsFalse(Menu.View.IsShown, "lost base");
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

        private IEnumerator Click(Vector2 p, bool right = false)
        {
            Point(p);
            yield return Frames(3);
            InputSystem.QueueStateEvent(mouse, new MouseState { position = p }.WithButton(right ? MouseButton.Right : MouseButton.Left));
            yield return Frames(2);
            Point(p);
            yield return Frames(3);
        }

        private static Vector2 ButtonPoint(Button b)
        {
            var corners = new Vector3[4];
            ((RectTransform)b.transform).GetWorldCorners(corners);
            return (corners[0] + corners[2]) * 0.5f; // overlay canvas: world = screen
        }

        /// <summary>Phase 2: hangar, aircraft slot, production window, flight, selection and orders with the real mouse.</summary>
        [UnityTest]
        [Timeout(900000)]
        public IEnumerator Aircraft_ProducedSelectedAndOrdered_WithTheRealMouse(
            [Values("Ironveil - World Explorer", "Ironveil - MainBuild")] string sceneName)
        {
            yield return new EnterPlayMode();
            LogAssert.ignoreFailingMessages = true;
            string path = "Assets/Scenes/" + sceneName + ".unity";
            Scene scene = EditorSceneManager.LoadSceneInPlayMode(path, new LoadSceneParameters(LoadSceneMode.Single));
            bool explorer = sceneName.Contains("Explorer");
            if (explorer) yield return Ironveil.WorldGeneration.Tests.WorldGenerationTestUtil.WaitForFinalWorld(scene, path);
            yield return Until(() => (!explorer || Object.FindAnyObjectByType<ExplorerWorldManager>()?.IsReady == true) && BaseRegistry.Count > 300 &&
                                     PlayerHomeBase.HasHomeBase && BaseMenuView.Instance != null && Menu != null, 240f, "world ready");
            yield return Frames(60);

            InputSettings.BackgroundBehavior oldBackground = InputSystem.settings.backgroundBehavior;
            InputSettings.EditorInputBehaviorInPlayMode oldEditor = InputSystem.settings.editorInputBehaviorInPlayMode;
            try
            {
                InputSystem.settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
                InputSystem.settings.editorInputBehaviorInPlayMode = InputSettings.EditorInputBehaviorInPlayMode.AllDeviceInputAlwaysGoesToGameView;
                mouse = InputSystem.AddDevice<Mouse>("Aircraft Test Mouse");
                mouse.MakeCurrent();
                Point(new Vector2(3f, 3f));

                Vector3 home = PlayerHomeBase.Current.transform.position;
                VehicleFacility hangar = null;
                BaseController b = null;
                foreach (BaseInteractionTarget t in Menu.Facilities.Where(f => f != null).Select(f => f.Target).Distinct().OrderBy(t => (t.transform.position - home).sqrMagnitude).Take(40).ToArray())
                {
                    b = t.Context.Controller;
                    string owner = b.OwnerId;
                    Frame(t.transform.position);
                    yield return Frames(explorer ? 60 : 3);
                    b.SetOwner(BaseController.PlayerOwnerId);
                    hangar = Menu.Facilities.FirstOrDefault(f => f != null && f.Target == t && TryPoint(f, out _));
                    if (hangar != null) break;
                    b.SetOwner(owner);
                }

                Assert.IsTrue(hangar != null, "a visible hangar");
                FlakFireControl.Enabled = false;

                // The menu holds the aircraft; a click on a slot opens its production window and the menu stays.
                Assert.IsTrue(TryPoint(hangar, out Vector2 at));
                Point(at);
                yield return Until(() => Menu.IsOpen, 3f, "menu opens");
                yield return Frames(3);
                Menu.View.ScreenSizeOverride = new Vector2(1600, 900); // readable capture
                yield return Frames(2);
                Render(sceneName + " aircraft menu");
                Menu.Aircraft.Open(Menu.Aircraft.Slots.Single(x => x.Definition.unitId == "ho229").Definition);
                yield return Frames(2);
                Render(sceneName + " aircraft window large");
                Menu.Aircraft.CloseWindow();
                Menu.View.ScreenSizeOverride = null;
                yield return Frames(3);
                AircraftProductionMenu.Slot slot = Menu.Aircraft.Slots.Single(x => x.Definition.unitId == "p47");
                Vector2 onSlot = Menu.Aircraft.ScreenRect(slot.entry).center;
                for (int i = 0; i <= 10; i++) { Point(Vector2.Lerp(at, onSlot, i / 10f)); yield return null; }
                yield return Frames(5);
                Assert.AreSame(slot, Menu.Aircraft.Hovered);
                Render(sceneName + " aircraft card");
                yield return Click(onSlot);
                Assert.AreSame(slot.Definition, Menu.Aircraft.Opened, "the click opened the window");
                yield return Frames(30);
                Assert.IsTrue(Menu.Aircraft.IsWindowOpen, "and it stays");
                Render(sceneName + " aircraft window");

                // Orders with the approved statistics; the resources are granted, the build time is skipped below.
                UnitDefinition d = slot.Definition;
                foreach (var r in new[] { Ironveil.Economy.ResourceType.Iron, Ironveil.Economy.ResourceType.Aluminium, Ironveil.Economy.ResourceType.Military })
                    Assert.IsTrue(Ironveil.Economy.ResourceManager.Instance.Ledger.TryAddAboveCapacity(r, 10000000, out _));
                yield return Frames(2);
                for (int i = 0; i < 3; i++)
                {
                    yield return Click(ButtonPoint(Menu.Aircraft.ProduceButton));
                    Assert.AreEqual(i + 1, BaseAircraftProduction.Of(b).Count + BaseAircraftProduction.Of(b).ProducedCount, "one order per click");
                    yield return new WaitForSecondsRealtime(0.4f);
                }

                Render(sceneName + " aircraft window producing");
                yield return Click(ButtonPoint(Menu.Aircraft.CloseButton));
                Assert.IsFalse(Menu.Aircraft.IsWindowOpen);
                Assert.IsTrue(Menu.IsOpen, "only the window closed");
                Point(new Vector2(3f, 3f));
                yield return Until(() => !Menu.View.IsShown, 3f, "menu closes");

                int troopGroups = TroopGroups.Groups.Count;
                BaseAircraftProduction.Of(b).Tick(3 * d.productionSeconds);
                yield return Until(() => AircraftGroups.AircraftCount == 3 && UnitRegistry.All.All(u => !u.Mover.IsMoving), 60f, "three aircraft in the air");
                Assert.AreEqual(1, AircraftGroups.Groups.Count);
                Assert.AreEqual(troopGroups, TroopGroups.Groups.Count);
                GroundUnit[] planes = AircraftGroups.Groups[0].Members.ToArray();
                Vector3 centre = planes.Aggregate(Vector3.zero, (v, u) => v + u.transform.position) / 3f;
                Frame(centre);
                yield return Frames(90);
                // The explorer centres the ground, so aircraft fly high in the picture, possibly under the resource bar: move it until they are central.
                for (int i = 0; explorer && i < 6; i++)
                {
                    Transform eye = Camera.main.transform;
                    Vector3 looked = eye.position + eye.forward * ((centre.y - eye.position.y) / eye.forward.y);
                    Frame(Object.FindAnyObjectByType<ExplorerCameraController>().Focus + centre - looked);
                    yield return Frames(60);
                }


                // A click on the visible (circling) aircraft selects the whole group, a right click sends it there.
                UnitSelectionController selection = UnitSelectionController.Instance;
                // (the one nearest the middle of the view: another may just pass behind the resource bar)
                Vector2 middle = new Vector2(Screen.width, Screen.height) * 0.5f;
                yield return Click(planes.Select(u => (Vector2)Camera.main.WorldToScreenPoint(u.BodyPoint)).OrderBy(s => (s - middle).sqrMagnitude).First());
                CollectionAssert.AreEquivalent(planes, selection.Selected);
                Assert.AreEqual(0, selection.SelectedGroups.Count, "no troop group");
                Render(sceneName + " aircraft selected");
                Vector2 goal = new Vector2(Screen.width * 0.5f, Screen.height * 0.3f);
                Vector3[] from = planes.Select(u => u.transform.position).ToArray();
                yield return Click(goal, right: true);
                Assert.IsTrue(planes.All(u => u.Mover.IsMoving), "ordered");
                yield return Until(() => planes.All(u => !u.Mover.IsMoving), 60f, "arrived");
                for (int i = 0; i < 3; i++) Assert.Greater(Vector3.Distance(from[i], planes[i].transform.position), 0.2f);
                foreach (GroundUnit u in planes)
                {
                    Assert.IsTrue(GroundNavigation.TrySampleGround(u.transform.position, out float ground, out _));
                    Assert.AreEqual(d.flightAltitude, u.transform.position.y - ground, 0.05f, "at its altitude over the real terrain");
                }

                Render(sceneName + " aircraft moved");
            }
            finally
            {
                FlakFireControl.Enabled = true;
                if (mouse != null) InputSystem.RemoveDevice(mouse);
                mouse = null;
                InputSystem.settings.backgroundBehavior = oldBackground;
                InputSystem.settings.editorInputBehaviorInPlayMode = oldEditor;
            }

            yield return new ExitPlayMode();
        }
    }
}
