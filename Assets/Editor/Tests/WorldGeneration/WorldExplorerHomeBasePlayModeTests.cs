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
using Object = UnityEngine.Object;

namespace Ironveil.WorldGeneration.Tests
{
    /// <summary>
    /// World Explorer (the real scene): every generated world - the startup world with its random seed and further
    /// seeds applied the way New World does - has the 350 standard bases with the unchanged distribution plus exactly
    /// one player-owned Home Base; the camera's first view is centred on that Home Base and shows all of it; and every
    /// gameplay system treats it as the player's own base (menu, Flak upgrade and construction, building upgrades,
    /// production queue, storage).
    /// </summary>
    public class WorldExplorerHomeBasePlayModeTests
    {
        private const string WorldExplorerPath = "Assets/Scenes/Ironveil - World Explorer.unity";
        private const float TimeoutSeconds = 300f;
        private static readonly int[] ExtraSeeds = { 12345, 777, 424242 };

        private static readonly Dictionary<string, int> Distribution = new Dictionary<string, int>
        {
            { "Tank", 110 }, { "Heli", 90 }, { "Air", 80 }, { "Naval", 25 }, { "Rail", 17 },
            { "Heli Naval", 11 }, { "Heli Rail", 7 }, { "Air Naval", 6 }, { "Air Rail", 4 },
        };

        [UnityTest]
        public IEnumerator WorldExplorer_EveryWorldHasAPlayerHomeBase_CameraStartsOnIt_AllSystemsTreatItAsOwned()
        {
            yield return new EnterPlayMode();
            LogAssert.ignoreFailingMessages = true;
            try
            {
                Scene scene = EditorSceneManager.LoadSceneInPlayMode(WorldExplorerPath, new LoadSceneParameters(LoadSceneMode.Single));
                yield return WorldGenerationTestUtil.WaitForFinalWorld(scene, WorldExplorerPath);

                ExplorerWorldManager manager = Object.FindAnyObjectByType<ExplorerWorldManager>();
                ExplorerCameraController explorerCamera = Object.FindAnyObjectByType<ExplorerCameraController>();
                BaseSpawner spawner = Object.FindAnyObjectByType<BaseSpawner>();
                WorldGenerationPrototype generator = Object.FindAnyObjectByType<WorldGenerationPrototype>();
                Assert.IsNotNull(manager); Assert.IsNotNull(explorerCamera); Assert.IsNotNull(spawner); Assert.IsNotNull(generator);
                Assert.IsTrue(manager.IsReady, "World Explorer reached Ready: " + manager.LastError);
                Assert.IsTrue(spawner.SpawnsPlayerHomeBase, "World Explorer's map has the player's Home Base");

                // 1) The startup world (random seed applied by ExplorerWorldManager, camera reset by it).
                yield return Settle();
                AssertWorld(spawner, "startup seed " + manager.CurrentSeed);
                AssertCameraOnHomeBase(explorerCamera, "startup seed " + manager.CurrentSeed);

                // 2) Further seeds, applied exactly as New World does (RegenerateBases, then ResetView).
                var homePositions = new HashSet<Vector3> { PlayerHomeBase.Current.transform.position };
                foreach (int seed in ExtraSeeds)
                {
                    Assert.IsTrue(generator.RegenerateBases(seed), "seed " + seed + " regenerated");
                    explorerCamera.ResetView();
                    yield return Settle();
                    AssertWorld(spawner, "seed " + seed);
                    AssertCameraOnHomeBase(explorerCamera, "seed " + seed);
                    homePositions.Add(PlayerHomeBase.Current.transform.position);
                }
                Assert.Greater(homePositions.Count, 1, "different seeds give different worlds (Home Base moves)");

                // R / New World framing again focuses the Home Base, not the base nearest the centre.
                explorerCamera.ResetView();
                Assert.AreSame(PlayerHomeBase.Current.transform, explorerCamera.FocusBase);

                // 3) Gameplay systems treat the Home Base as the player's base.
                yield return AssertHomeBaseIsOwnedInEverySystem(PlayerHomeBase.Current);
            }
            finally
            {
                Time.timeScale = 1f;
            }
            yield return new ExitPlayMode();
        }

        // ------------------------------------------------------------ world + camera

        private static IEnumerator Settle()
        {
            float start = Time.realtimeSinceStartup;
            int stable = 0;
            while (stable < 10)
            {
                yield return null;
                if (Time.realtimeSinceStartup - start > TimeoutSeconds) Assert.Fail("world did not settle");
                BaseController home = PlayerHomeBase.Current;
                BaseFlakDefence d = home != null ? home.GetComponent<BaseFlakDefence>() : null;
                bool ready = d != null && d.InitialStateApplied && BaseMenuView.Instance != null && BaseMenuView.Instance.IsBuilt;
                stable = ready ? stable + 1 : 0;
            }
        }

        private static void AssertWorld(BaseSpawner spawner, string label)
        {
            BaseController home = PlayerHomeBase.Current;
            Assert.IsNotNull(home, $"{label}: Home Base designated ({spawner.LastHomeBaseFailure})");
            Assert.AreEqual(BaseSpawner.HomeBaseObjectName, home.name, label);
            Assert.AreEqual(PlayerHomeBase.HomeBaseId, home.BaseId, label);
            Assert.IsTrue(home.IsPlayerOwned, $"{label}: Home Base owned by the player");
            Assert.IsTrue(home.IsHomeBase, label);
            Assert.AreSame(spawner.LastHomeBase, home, $"{label}: the spawner's Home Base, not another base");
            Assert.AreEqual("HOME BASE", home.GetComponentInChildren<HomeBaseLabel>(true).Text.text, label);

            BaseFlakDefence defence = home.GetComponent<BaseFlakDefence>();
            Assert.IsTrue(defence.InitialStateApplied && defence.ConstructedCount == 2, $"{label}: initialised with 2 x L1 Flak");
            Assert.AreEqual(1, home.GetComponent<BaseBuildingState>().CountOf(BuildingType.FactoryRefinery), $"{label}: L1 Factory / Refinery");
            Assert.IsNotNull(home.GetComponent<BaseInteractionTarget>(), $"{label}: registered for hover and the menu");

            List<Transform> standard = spawner.transform.Cast<Transform>()
                .Where(t => t.gameObject.activeInHierarchy && t.name.StartsWith("GeneratedBase_") && t.name != BaseSpawner.HomeBaseObjectName)
                .ToList();
            Assert.AreEqual(350, standard.Count, $"{label}: 350 standard bases");
            foreach (var kv in Distribution)
                Assert.AreEqual(kv.Value, standard.Count(r => VariantOf(r) == kv.Key), $"{label}: {kv.Key} count");
            BaseController[] all = spawner.GetComponentsInChildren<BaseController>(false);
            Assert.AreEqual(351, all.Length, $"{label}: 350 standard + the Home Base");
            Assert.AreEqual(1, all.Count(b => b.IsHomeBase), $"{label}: exactly one Home Base");
            Assert.AreEqual(1, all.Count(b => b.IsPlayerOwned), $"{label}: only the Home Base starts player-owned");
        }

        private static string VariantOf(Transform root)
        {
            string rest = root.name.Substring("GeneratedBase_".Length);
            return rest.Substring(0, rest.LastIndexOf('_'));
        }

        private static void AssertCameraOnHomeBase(ExplorerCameraController explorerCamera, string label)
        {
            BaseController home = PlayerHomeBase.Current;
            Assert.IsTrue(explorerCamera.IsFramed, label);
            Assert.IsTrue(explorerCamera.FocusedHomeBase, $"{label}: framed on the Home Base");
            Assert.AreSame(home.transform, explorerCamera.FocusBase, $"{label}: focus base is the Home Base");

            Camera cam = explorerCamera.GetComponent<Camera>();
            // Low, elevated perspective strategy view, looking at the Home Base from its front (entrance side).
            Assert.IsFalse(cam.orthographic, $"{label}: perspective projection");
            Assert.AreEqual(30f, cam.transform.eulerAngles.x, 0.5f, $"{label}: 30-degree oblique pitch");
            Assert.AreEqual(38f, cam.fieldOfView, 0.01f, $"{label}: field of view");
            BaseFoundation foundation = home.GetComponentInChildren<BaseFoundation>(true);
            Vector3 front = Vector3.ProjectOnPlane(foundation.transform.TransformDirection(foundation.FrontLocal), Vector3.up).normalized;
            Vector3 viewFlat = Vector3.ProjectOnPlane(cam.transform.forward, Vector3.up).normalized;
            Assert.Less(Vector3.Angle(viewFlat, -front), 1f, $"{label}: camera looks at the Home Base from its front");

            // The complete footprint: every vertex of every visible part (hangars excluded) and all 28 Flak positions.
            float minX = 1f, maxX = 0f, minY = 1f, maxY = 0f;
            void Add(Vector3 world, string what)
            {
                Vector3 v = cam.WorldToViewportPoint(world);
                Assert.Greater(v.z, cam.nearClipPlane, $"{label}: {what} in front of the camera");
                minX = Mathf.Min(minX, v.x); maxX = Mathf.Max(maxX, v.x); minY = Mathf.Min(minY, v.y); maxY = Mathf.Max(maxY, v.y);
            }
            foreach (MeshRenderer r in home.GetComponentsInChildren<MeshRenderer>(false))
            {
                if (!r.enabled) continue;
                if (r.transform.name.Contains("Hangar") || (r.transform.parent != null && r.transform.parent.name.Contains("Hangar"))) continue;
                MeshFilter mf = r.GetComponent<MeshFilter>();
                if (mf == null || mf.sharedMesh == null) continue;
                Matrix4x4 m = r.transform.localToWorldMatrix;
                foreach (Vector3 vert in mf.sharedMesh.vertices) Add(m.MultiplyPoint3x4(vert), r.name);
            }
            int flakSlots = 0;
            foreach (BuildingSlot slot in home.GetComponentsInChildren<BuildingSlot>(true))
            {
                if (!slot.Accepts(BuildingType.Flak)) continue;
                flakSlots++;
                Add(slot.transform.position, slot.SlotId);
            }
            Assert.AreEqual(28, flakSlots, $"{label}: all 28 Flak positions checked");
            Assert.IsTrue(minX >= 0f && maxX <= 1f && minY >= 0f && maxY <= 1f,
                $"{label}: whole Home Base and all 28 Flak positions inside the first view ({minX:F2}..{maxX:F2}, {minY:F2}..{maxY:F2})");
            Assert.AreEqual(0.5f, (minX + maxX) * 0.5f, 0.05f, $"{label}: Home Base centred horizontally");
            Assert.AreEqual(0.5f, (minY + maxY) * 0.5f, 0.06f, $"{label}: Home Base centred vertically");
            // Fills most of the height on wide windows; on narrow ones (the 4:3 batch window) the width limit wins.
            Assert.Greater(Mathf.Max(maxY - minY, maxX - minX), 0.70f,
                $"{label}: Home Base fills most of the view (height {maxY - minY:F2}, width {maxX - minX:F2}, aspect {cam.aspect:F2})");

            BaseController nearest = Object.FindObjectsByType<BaseController>(FindObjectsSortMode.None)
                .Where(c => c.gameObject.activeInHierarchy)
                .OrderBy(c => ((Vector2)cam.WorldToViewportPoint(RenderedBounds(c.transform).center) - new Vector2(0.5f, 0.5f)).sqrMagnitude)
                .First();
            Assert.AreSame(home, nearest, $"{label}: the first base in view is the Home Base, not {nearest.BaseId}");
        }

        private static Bounds RenderedBounds(Transform root)
        {
            Bounds b = new Bounds(root.position, Vector3.zero);
            bool any = false;
            foreach (Renderer r in root.GetComponentsInChildren<Renderer>(false))
            {
                if (!r.enabled || !(r is MeshRenderer || r is SkinnedMeshRenderer)) continue;
                if (r.transform.name.Contains("Hangar") || (r.transform.parent != null && r.transform.parent.name.Contains("Hangar"))) continue;
                if (!any) { b = r.bounds; any = true; } else b.Encapsulate(r.bounds);
            }
            return b;
        }

        // ------------------------------------------------------------ gameplay systems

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

        private static IEnumerator AssertHomeBaseIsOwnedInEverySystem(BaseController home)
        {
            // Storage: the Home Base (L1 Factory / Refinery + the Home-only bonus) is the only contributing base.
            ResourceManager resources = ResourceManager.Instance;
            Assert.IsNotNull(resources);
            Assert.IsTrue(ResourceStorageExpansion.IsAttached);
            Assert.IsTrue(resources.TryGetCapacity(ResourceType.Concrete, out long concrete));
            Assert.AreEqual(1_320_000, concrete, "Home Base storage contribution");

            BaseMenuController controller = BaseMenuController.Instance;
            BaseMenuView view = BaseMenuView.Instance;
            view.ScreenSizeOverride = new Vector2(1600f, 900f);
            controller.HoverExitGrace = 1e6f; // batch mode has no pointer on the base
            Invoke(controller, "Open", home.GetComponent<BaseInteractionTarget>());
            yield return Frames(2);
            Assert.IsTrue(view.IsShown, "the management menu opens on the Home Base");
            Assert.AreSame(home, controller.SelectedContext.Controller);

            // Box 3: building upgrade (owned-only).
            BaseMenuBuildingUpgradeOption military = Object.FindObjectsByType<BaseMenuBuildingUpgradeOption>(FindObjectsInactive.Include)
                .Single(o => o.Mode == BuildingUpgradeMode.SingleLevel && o.BuildingType == BuildingType.MilitaryCentral);
            Assert.IsTrue(military.TryBind());
            military.Cell.Click();
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, military.LastClickResult, military.LastFeedback);

            // Box 1: Flak upgrade L1 -> L2 (every Flak replaced, visual scale preserved).
            BaseMenuFlakUpgradeOption box1 = Object.FindAnyObjectByType<BaseMenuFlakUpgradeOption>();
            Assert.IsTrue(box1.TryBind());
            box1.Cell.Click();
            Assert.AreEqual(FlakUpgradeResult.Upgraded, box1.LastClickResult);
            Assert.AreEqual(2, home.GetComponent<BaseFlakDefence>().FlakLevel);

            // Box 2: Flak construction.
            BaseMenuFlakBuildOption box2 = Object.FindAnyObjectByType<BaseMenuFlakBuildOption>();
            Assert.IsTrue(box2.TryBind());
            box2.Cell.Click();
            Assert.AreEqual(FlakConstructionResult.Started, box2.LastClickResult);

            // Box 10: the production queue is the player's - never NOT YOUR BASE.
            BaseMenuProductionQueueOption box10 = Object.FindAnyObjectByType<BaseMenuProductionQueueOption>();
            Assert.IsTrue(box10.TryBind());
            yield return Frames(1);
            Assert.AreNotEqual("NOT YOURS", box10.StateText.text, "Box 10 cell");
            box10.Cell.Click();
            Assert.IsTrue(box10.Window.IsOpen, "the queue window opens");
            yield return Frames(2);
            Assert.AreNotEqual("NOT YOUR BASE", box10.Window.StatusText.text);
            Assert.IsTrue(box10.Window.AddButton.interactable, "ADD ORDER enabled on the Home Base");
            box10.Window.AddButton.onClick.Invoke();
            Assert.AreEqual(ProductionQueueResult.Accepted, box10.Window.LastOperation.result, box10.Window.Feedback);
            Assert.IsFalse(box10.Window.Feedback != null && box10.Window.Feedback.Contains("NOT YOUR BASE"), box10.Window.Feedback);
            box10.Window.Close();
        }
    }
}
