using System.Collections;
using System.Collections.Generic;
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
using Object = UnityEngine.Object;

namespace Ironveil.Units.Tests
{
    /// <summary>
    /// RTS controls in REAL World Explorer play mode through the Input System (2026-12-03): a virtual mouse device feeds
    /// the same Update paths a player's mouse does (UnitSelectionController.Update, ExplorerCameraController.Update,
    /// the EventSystem's InputSystemUIInputModule). Troops are produced by the real production/deployment path at the
    /// Home Base. Checks: left drag draws the box and selects several types without panning; a click selects one; a
    /// a click selects the troop's whole group (one indicator); a drag that starts over UI (World Actions bar) does nothing; right click orders
    /// every selected troop into one block per group without panning; right and middle drags still pan the camera
    /// without ordering.
    /// </summary>
    public class RtsInputPlayModeTests
    {
        private const string WorldExplorerPath = "Assets/Scenes/Ironveil - World Explorer.unity";
        private const float TimeoutSeconds = 240f;

        private Mouse mouse;
        private Vector2 mousePos;
        private MouseState state;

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

        private static void Grant(ResourceManager res, long amount)
        {
            foreach (ResourceType r in new[] { ResourceType.Iron, ResourceType.Aluminium, ResourceType.Fuel, ResourceType.Military, ResourceType.Gold })
                if (res.IsConfigured(r)) res.Ledger.TryAddAboveCapacity(r, amount, out _);
        }

        private static UnitDefinition Load(string path)
        {
            UnitDefinition d = AssetDatabase.LoadAssetAtPath<UnitDefinition>(path);
            Assert.IsNotNull(d, path);
            return d;
        }

        /// <summary>Real production at <paramref name="b"/>: orders through UnitProductionRules, build time skipped, deployment and driving out real.</summary>
        private static IEnumerator Produce(BaseController b, IEnumerable<UnitDefinition> orders)
        {
            foreach (UnitDefinition d in orders) Assert.AreEqual(UnitProductionResult.Started, UnitProductionRules.TryStartOnLine(b, d), d.displayName);
            BaseUnitProduction line = UnitProductionRules.GetQueue(b);
            float start = Time.realtimeSinceStartup;
            Time.timeScale = 8f; // the troops still drive out through the real deployment path, just faster
            while (line.Count > 0 || UnitRegistry.All.Any(u => u != null && u.State == UnitState.Deploying) || UnitRegistry.All.Any(u => u != null && u.Mover.IsMoving))
            {
                if (Time.realtimeSinceStartup - start > TimeoutSeconds) Assert.Fail($"production did not settle: {line.Count} left, state {line.State}");
                if (line.Count > 0 && line.CurrentInProduction) line.Tick(line.CurrentRemainingSeconds);
                yield return null;
            }

            Time.timeScale = 1f;
        }

        private IEnumerator Pointer(Vector2 position, bool left = false, bool right = false, bool middle = false, int frames = 1)
        {
            mousePos = position;
            state = new MouseState { position = position };
            if (left) state = state.WithButton(MouseButton.Left);
            if (right) state = state.WithButton(MouseButton.Right);
            if (middle) state = state.WithButton(MouseButton.Middle);
            InputSystem.QueueStateEvent(mouse, state);
            yield return Frames(frames);
        }

        private IEnumerator DragPath(Vector2 from, Vector2 to, bool left = false, bool right = false, bool middle = false, int steps = 8)
        {
            yield return Pointer(from, left, right, middle, 2);
            for (int i = 1; i <= steps; i++) yield return Pointer(Vector2.Lerp(from, to, i / (float)steps), left, right, middle);
        }

        private static Vector2 ScreenOf(Vector3 world) { Vector3 p = Camera.main.WorldToScreenPoint(world); return new Vector2(p.x, p.y); }

        private static float Flat(Vector3 d) { d.y = 0f; return d.magnitude; }

        [UnityTest]
        [Timeout(600000)] // World Explorer generation + real production and deployment take longer than the 180 s default
        public IEnumerator Rts_RealInputSystemMouse_DragSelect_ClickSelectsGroup_UiExcluded_RightClickMove_CameraStillPans()
        {
            yield return new EnterPlayMode();
            LogAssert.ignoreFailingMessages = true;
            Scene scene = EditorSceneManager.LoadSceneInPlayMode(WorldExplorerPath, new LoadSceneParameters(LoadSceneMode.Single));
            yield return Ironveil.WorldGeneration.Tests.WorldGenerationTestUtil.WaitForFinalWorld(scene, WorldExplorerPath);
            ExplorerWorldManager world = null;
            float t0 = Time.realtimeSinceStartup;
            while (world == null || !world.IsReady || !PlayerHomeBase.HasHomeBase || BaseMenuController.Instance == null) // the selection controller appears with the first unit
            {
                if (Time.realtimeSinceStartup - t0 > TimeoutSeconds) Assert.Fail("World Explorer did not settle");
                yield return null;
                world = Object.FindAnyObjectByType<ExplorerWorldManager>();
            }

            yield return Frames(30);
            InputSettings.BackgroundBehavior oldBackground = InputSystem.settings.backgroundBehavior;
            InputSettings.EditorInputBehaviorInPlayMode oldEditor = InputSystem.settings.editorInputBehaviorInPlayMode;
            float oldHover = BaseMenuController.Instance.HoverActivationDelay;
            try
            {
                // Batch mode has no focused window: let the virtual device's events through, and keep the base menu
                // from opening on hover while the pointer crosses the Home Base.
                InputSystem.settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
                InputSystem.settings.editorInputBehaviorInPlayMode = InputSettings.EditorInputBehaviorInPlayMode.AllDeviceInputAlwaysGoesToGameView;
                BaseMenuController.Instance.HoverActivationDelay = 1e6f;

                BaseController home = PlayerHomeBase.Current;
                Grant(ResourceManager.Instance, 50_000_000);
                UnitDefinition pz = Load("Assets/Data/Units/WW2/Light Tanks/Panzerkampfwagen 35t.asset");
                UnitDefinition bt7 = Load("Assets/Data/Units/WW2/Light Tanks/BT-7.asset");
                UnitDefinition tetrarch = Load("Assets/Data/Units/WW2/Light Tanks/Tetrarch.asset");
                UnitDefinition breda = Load("Assets/Data/Units/WW2/Light Troops/Breda 501.asset");
                yield return Produce(home, new[] { breda, pz, breda, bt7, tetrarch });
                GroundUnit[] mine = UnitRegistry.All.Where(u => u != null && u.OwnerId == BaseController.PlayerOwnerId).ToArray();
                Assert.AreEqual(5, mine.Length);
                Assert.AreEqual(2, TroopGroups.Groups.Count, "one Breda group (2/27) + one mixed group (3/5)");

                // Frame the troops with the Explorer's own camera controller (it stays enabled for the pan checks).
                ExplorerCameraController cameraController = Object.FindAnyObjectByType<ExplorerCameraController>();
                Assert.IsNotNull(cameraController);
                Vector3 centre = mine.Aggregate(Vector3.zero, (a, u) => a + u.transform.position) / mine.Length;
                // An enemy tank among them (durable, holding fire) - it must never be selected.
                GameObject enemyGo = Object.Instantiate(pz.prefab, centre + Camera.main.transform.right * 0.6f, Quaternion.identity);
                GroundUnit enemy = enemyGo.GetComponent<GroundUnit>();
                enemy.Initialize(pz, "ENEMY_1");
                enemy.Weapon.enabled = false;
                enemy.Health.Configure(enemy, 1e9f);
                enemy.Mover.SnapToGround();
                foreach (GroundUnit u in mine) u.Weapon.enabled = false; // no shooting during the input checks
                cameraController.FocusOn(centre);
                yield return Frames(90);
                Rect screen = new Rect(0f, 0f, Screen.width, Screen.height);
                foreach (GroundUnit u in mine) Assert.IsTrue(screen.Contains(ScreenOf(u.transform.position)), $"{u.name} on screen at {ScreenOf(u.transform.position)} ({Screen.width}x{Screen.height})");
                Assert.IsTrue(screen.Contains(ScreenOf(enemy.transform.position)), "enemy on screen");

                mouse = InputSystem.AddDevice<Mouse>("RTS Test Mouse");
                mouse.MakeCurrent();
                yield return Pointer(new Vector2(5f, 5f), frames: 3);
                UnitSelectionController selection = UnitSelectionController.Instance;
                Assert.IsNotNull(selection, "the unit system (and its selection controller) started with the first troop");
                Assert.IsTrue(UnitSelectionController.AutoInput);
                selection.ClearSelection();

                // 1. Left drag: rectangle drawn, all five friendly troops of three types selected, camera NOT panned.
                Vector2 min = new Vector2(float.MaxValue, float.MaxValue), max = new Vector2(float.MinValue, float.MinValue);
                foreach (GroundUnit u in mine) { Vector2 p = ScreenOf(u.transform.position); min = Vector2.Min(min, p); max = Vector2.Max(max, p); }
                { Vector2 e = ScreenOf(enemy.transform.position); min = Vector2.Min(min, e); max = Vector2.Max(max, e); }
                min = Vector2.Max(min - Vector2.one * 25f, Vector2.one * 2f); max = Vector2.Min(max + Vector2.one * 25f, screen.size - Vector2.one * 2f);
                Vector3 focus0 = cameraController.Focus;
                yield return DragPath(min, max, left: true);
                Assert.IsTrue(selection.IsBoxSelecting, "left drag draws the selection rectangle");
                Assert.IsTrue(selection.SelectionBoxVisual.gameObject.activeInHierarchy);
                yield return Pointer(max, frames: 2);
                Assert.IsFalse(selection.SelectionBoxVisual.gameObject.activeInHierarchy, "rectangle hidden after release");
                CollectionAssert.AreEquivalent(mine, selection.Selected, "drag box selected every friendly troop inside it");
                CollectionAssert.DoesNotContain(selection.Selected, enemy, "the enemy inside the rectangle is not selected");
                Vector2 ep = ScreenOf(enemy.transform.position);
                yield return Pointer(ep, left: true); yield return Pointer(ep, frames: 1);
                Assert.AreEqual(0, selection.Selected.Count, "clicking the enemy selects nothing");
                Assert.Less(Flat(cameraController.Focus - focus0), 0.01f, "a left drag no longer pans the Explorer camera");

                // 2. A click on one troop selects its whole group (one logical selection, one indicator).
                GroundUnit firstBreda = mine.First(u => u.Definition == breda);
                Vector2 bp = ScreenOf(firstBreda.transform.position);
                yield return Pointer(bp, left: true); yield return Pointer(bp, frames: 2);
                CollectionAssert.AreEquivalent(mine.Where(u => u.Definition == breda).ToArray(), selection.Selected, "click selects its group (the two Bredas)");
                Assert.AreEqual(1, selection.SelectedGroups.Count);
                Assert.AreEqual(1, selection.Indicator.VisibleCount, "one group indicator drawn in the live game");
                Assert.IsTrue(selection.Selected.All(u => u.SelectionRing == null || !u.SelectionRing.gameObject.activeSelf), "no ring per vehicle");
                yield return Pointer(bp, left: true); yield return Pointer(bp, frames: 1);
                Assert.AreEqual(2, selection.Selected.Count, "a second click keeps the group selected");

                // 3. A drag that starts on the World Actions bar (UI) never selects or clears.
                ExplorerWorldUI ui = Object.FindAnyObjectByType<ExplorerWorldUI>();
                var corners = new Vector3[4];
                ui.ActionsRect.GetWorldCorners(corners);
                Vector2 overBar = (corners[0] + corners[2]) * 0.5f;
                Assert.IsTrue(ui.ActionsRect.gameObject.activeInHierarchy);
                yield return DragPath(overBar, max, left: true);
                Assert.IsFalse(selection.IsBoxSelecting, "no rectangle from a press on UI");
                yield return Pointer(max, frames: 2);
                Assert.AreEqual(2, selection.Selected.Count, "the selection is unchanged by a drag that started on UI");

                // 4. Select all, right click the ground: every troop ordered, one block per group, camera not panned.
                yield return DragPath(min, max, left: true);
                yield return Pointer(max, frames: 2);
                Assert.AreEqual(5, selection.Selected.Count);
                int orders = 0;
                void Count(GroundUnit u, Vector3 p) => orders++;
                selection.OrderIssued += Count;
                Vector3 target = centre + Camera.main.transform.right * 6f;
                Assert.IsTrue(UnitSelectionController.TryGroundPoint(Camera.main, ScreenOf(target), out Vector3 ground), "target on the ground");
                focus0 = cameraController.Focus;
                yield return Pointer(ScreenOf(target), right: true, frames: 2);
                yield return Pointer(ScreenOf(target), frames: 2);
                selection.OrderIssued -= Count;
                Assert.AreEqual(5, orders, "right click ordered every selected troop");
                Assert.Less(Flat(cameraController.Focus - focus0), 0.05f, "a right CLICK does not pan");
                Vector3 FinalOf(GroundUnit u) { GroupMovement.Formation f = GroupMovement.FormationOf(u); return f.Finals[f.IndexOf(u)]; }
                Assert.IsTrue(mine.All(u => GroupMovement.FormationOf(u) != null), "every troop marches in a formation");
                List<Vector3> dest = mine.Select(FinalOf).ToList();
                for (int i = 0; i < dest.Count; i++) for (int j = i + 1; j < dest.Count; j++)
                    Assert.Greater(Flat(dest[i] - dest[j]), GroupFormation.PitchFor(mine) * 0.85f, "no overlapping destinations");
                Vector3 bredaBlock = mine.Where(u => u.Definition == breda).Aggregate(Vector3.zero, (a, u) => a + FinalOf(u)) / 2f;
                Vector3 mixedBlock = mine.Where(u => u.Definition != breda).Aggregate(Vector3.zero, (a, u) => a + FinalOf(u)) / 3f;
                Assert.Greater(Flat(bredaBlock - mixedBlock), GroupFormation.PitchFor(mine), "separate formation blocks per group");
                float slowestMixed = mine.Where(u => u.Definition != breda).Min(u => u.Mover.Speed);
                GroupMovement.Formation mixed = GroupMovement.FormationOf(mine.First(u => u.Definition != breda));
                Assert.AreEqual(slowestMixed * GroupMovement.CruiseFactor, mixed.CruiseSpeed, 1e-5f, "mixed group marches at its slowest member's pace");

                // 5. Right drag and middle drag still pan; neither issues an order.
                orders = 0;
                selection.OrderIssued += Count;
                Vector2 c = screen.center;
                focus0 = cameraController.Focus;
                yield return DragPath(c, c + new Vector2(120f, 0f), right: true);
                yield return Pointer(c + new Vector2(120f, 0f), frames: 3);
                Vector3 afterRight = cameraController.Focus;
                Assert.Greater(Flat(afterRight - focus0), 0.2f, "right drag pans the camera");
                yield return DragPath(c, c + new Vector2(0f, 120f), middle: true);
                yield return Pointer(c + new Vector2(0f, 120f), frames: 3);
                Assert.Greater(Flat(cameraController.Focus - afterRight), 0.2f, "middle drag pans the camera");
                selection.OrderIssued -= Count;
                Assert.AreEqual(0, orders, "a camera drag never orders troops");
            }
            finally
            {
                if (mouse != null) InputSystem.RemoveDevice(mouse);
                InputSystem.settings.backgroundBehavior = oldBackground;
                InputSystem.settings.editorInputBehaviorInPlayMode = oldEditor;
                if (BaseMenuController.Instance != null) BaseMenuController.Instance.HoverActivationDelay = oldHover;
                Time.timeScale = 1f;
            }

            yield return new ExitPlayMode();
        }
    }
}
