using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Ironveil.WorldGeneration.Tests;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Ironveil.Rendering.Tests
{
    /// <summary>
    /// Phase 3A in the two real scenes: every base, building, Flak and troop is registered and classified while the camera
    /// zooms, pans and rotates and the world changes, and the manager leaves every renderer as it found it.
    /// </summary>
    public class AdaptiveRenderingPlayModeTests
    {
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        private static readonly FieldInfo OrthoZoom = typeof(RTSMainCamera).GetField("_currentZoom", Private);
        private static readonly FieldInfo OrthoPan = typeof(RTSMainCamera).GetField("_currentPan", Private);
        private static readonly FieldInfo Span = typeof(ExplorerCameraController).GetField("span", Private);
        private static readonly FieldInfo TargetSpan = typeof(ExplorerCameraController).GetField("targetSpan", Private);
        private static readonly FieldInfo Yaw = typeof(ExplorerCameraController).GetField("yaw", Private);
        private static readonly FieldInfo TargetYaw = typeof(ExplorerCameraController).GetField("targetYaw", Private);

        private AdaptiveRenderingManager manager;
        private Camera cam;

        [UnityTest]
        public IEnumerator MainBuild_ClassifiesTheWorld() => Run(WorldGenerationTestUtil.MainBuildPath);

        [UnityTest]
        public IEnumerator WorldExplorer_ClassifiesTheWorld() => Run(WorldGenerationTestUtil.WorldExplorerPath);

        private IEnumerator Run(string path)
        {
            yield return new EnterPlayMode();
            LogAssert.ignoreFailingMessages = true;
            Scene scene = EditorSceneManager.LoadSceneInPlayMode(path, new LoadSceneParameters(LoadSceneMode.Single));
            yield return WorldGenerationTestUtil.WaitForFinalWorld(scene, path);
            manager = AdaptiveRenderingManager.Instance;
            Assert.IsNotNull(manager, "created by itself");
            Assert.IsNull(manager.Overlay, "no overlay unless asked for");
            yield return AllRegistered();

            cam = Camera.main;
            bool ortho = cam.orthographic;
            BaseController home = PlayerHomeBase.Current;
            yield return Settle();
            CheckRegistered("after loading");
            Assert.AreEqual(351, manager.Objects.Bases.Count);
            Assert.AreEqual(70, manager.Objects.Bases.Sum(b => b.Objects.Count(o => o.Kind == AdaptiveKind.Hangar)), "hangars");

            // zoom: nothing gains detail when zooming out; the Home Base keeps its priority
            Assert.IsTrue(manager.Objects.TryGet(home, out AdaptiveBase homeEntry));
            AdaptiveObject homeModel = homeEntry.Objects[0];
            RenderTier last = RenderTier.Lod0;
            foreach (float zoom in ortho ? new[] { 10f, 60f, 300f, 700f } : new[] { 3f, 28f, 60f, 150f })
            {
                yield return View(home.transform.position, zoom, null);
                AdaptiveCounts c = manager.Counts;
                Debug.Log($"[Adaptive] {(ortho ? "ortho" : "span")} {zoom}: visible {c.visible} outside {c.outsideView} hidden {c.hiddenByGame} LOD {c.Of(RenderTier.Lod0)}/{c.Of(RenderTier.Lod1)}/{c.Of(RenderTier.Lod2)}/{c.Of(RenderTier.Lod3)} promoted {c.promoted}, home {homeModel.Pixels:F1} px {homeModel.Tier}");
                CheckCounts("zoom " + zoom);
                Assert.AreEqual(AdaptiveVisibility.Visible, homeModel.Visibility);
                Assert.AreEqual(AdaptivePriority.HomeBase, homeEntry.Priority & AdaptivePriority.HomeBase);
                Assert.GreaterOrEqual(homeModel.Tier, last);
                last = homeModel.Tier;
                if (zoom <= 10f) Assert.AreEqual(RenderTier.Lod0, homeModel.Tier, "zoomed in: full detail");
            }

            Assert.Greater(homeModel.SizeTier, RenderTier.Lod0, "zoomed out: less detail by size");
            CheckNothingInViewIsMissed();

            // movement and rotation
            float zoomMid = ortho ? 60f : 28f;
            AdaptiveBase far = manager.Objects.Bases.OrderByDescending(b => Vector3.Distance(b.Controller.transform.position, home.transform.position)).First();
            yield return View(far.Controller.transform.position, zoomMid, null);
            Assert.AreEqual(AdaptiveVisibility.Visible, far.Objects[0].Visibility, "panned to another base");
            Assert.AreEqual(AdaptiveVisibility.OutsideView, homeModel.Visibility, "the Home Base is out of view");
            CheckCounts("after moving");
            yield return View(home.transform.position, zoomMid, null);
            if (!ortho)
            {
                float size = 0f;
                foreach (float yaw in new[] { 0f, 90f, 225f })
                {
                    yield return View(home.transform.position, zoomMid, yaw);
                    CheckCounts("yaw " + yaw);
                    if (size > 0f) Assert.AreEqual(size, homeModel.Pixels, size * 0.06f, "turning the camera keeps the size");
                    size = homeModel.Pixels;
                }
            }

            // a still camera and a still world need no new pass over the bases between idle refreshes
            int basePasses = manager.Cost.basePasses, passes = manager.Cost.passes;
            for (float t = Time.unscaledTime; Time.unscaledTime - t < 2.5f;) yield return null;
            Assert.Greater(manager.Cost.passes - passes, 10, "troops are checked all the time");
            Assert.LessOrEqual(manager.Cost.basePasses - basePasses, 6, "bases only now and then");

            // runtime construction and upgrade
            int flaks = homeEntry.Objects.Count(o => o.Kind == AdaptiveKind.Flak);
            Assert.IsNotNull(BaseConstruction.TryConstructFlak(home));
            yield return Settle();
            Assert.AreEqual(flaks + 1, homeEntry.Objects.Count(o => o.Kind == AdaptiveKind.Flak), "a new Flak is classified");
            BaseFlakDefence defence = BaseConstruction.GetDefence(home);
            int level = defence.FlakLevel;
            FlakUpgradeResult upgrade = BaseConstruction.TryUpgradeFlaks(home);
            yield return Settle();
            Assert.AreEqual(level + 1, defence.FlakLevel, "upgrade: " + upgrade);
            Assert.IsTrue(homeEntry.Objects.Where(o => o.Kind == AdaptiveKind.Flak).All(o => o.Root.GetComponent<BuildingInstance>().BuildingLevel == level + 1), "upgraded Flaks");
            CheckRegistered("after construction and upgrade");

            // runtime troops: selected, and in combat with an enemy base
            UnitDefinition wespe = UnitCatalog.Load().Find("wespe");
            BaseController enemy = manager.Objects.Bases.Select(b => b.Controller).Where(c => c.OwnerId == BaseController.NpcEnemyOwnerId)
                .OrderBy(c => Vector3.Distance(c.transform.position, home.transform.position)).First();
            Assert.IsTrue(manager.Objects.TryGet(enemy, out AdaptiveBase enemyEntry));
            Assert.AreEqual(AdaptivePriority.None, enemyEntry.Priority);
            Vector3 p = enemy.transform.position + (home.transform.position - enemy.transform.position).normalized * 14f;
            var troop = Object.Instantiate(wespe.prefab, p, Quaternion.identity).GetComponent<GroundUnit>();
            troop.Initialize(wespe, BaseController.PlayerOwnerId);
            yield return View(p, ortho ? 12f : 28f, null); // large enough on screen for a priority, also in a small batch-mode window
            Assert.IsTrue(manager.Objects.TryGet(troop, out AdaptiveObject troopEntry), "the new troop is registered");
            Assert.AreEqual(AdaptiveVisibility.Visible, troopEntry.Visibility);
            troop.SetSelected(true, false);
            yield return Settle();
            Assert.AreEqual(AdaptivePriority.Selected, troopEntry.Priority & AdaptivePriority.Selected);
            Assert.Less(troopEntry.Tier, troopEntry.SizeTier, "selected: one tier more");
            Assert.IsTrue(troop.CommandAttackBase(BaseCombatState.For(enemy)));
            yield return Settle();
            Assert.AreEqual(AdaptivePriority.Combat, enemyEntry.Priority & AdaptivePriority.Combat, "the attacked base");
            troop.Remove();
            CombatReveal.Clear();
            yield return Settle();
            Assert.IsFalse(manager.Objects.TryGet(troop, out AdaptiveObject _), "the removed troop is gone");
            CombatReveal.Clear();
            yield return Settle();
            Assert.AreEqual(AdaptivePriority.None, enemyEntry.Priority & AdaptivePriority.Combat, "combat over");

            // a destroyed Flak, then a captured base
            FlakHealth flak = BaseCombatState.For(enemy).Flaks[0];
            AdaptiveObject flakEntry = enemyEntry.Objects.First(o => o.Root == flak.transform);
            flak.TakeDamage(1e9f, null);
            for (int i = 0; i < 100; i++) FlakHealth.TickWrecks(0.1f);
            yield return Settle(1.3f);
            Assert.AreEqual(AdaptiveVisibility.HiddenByGame, flakEntry.Visibility, "a removed wreck counts as hidden");
            enemy.SetOwner(BaseController.PlayerOwnerId);
            yield return Settle(1.3f);
            Assert.IsTrue(enemyEntry.Objects.Where(o => o != flakEntry).All(o => o.Visibility == AdaptiveVisibility.Visible), "a captured base shows everything");
            Assert.IsTrue(flak.GetComponentsInChildren<MeshRenderer>().All(r => !r.enabled), "the destroyed Flak stays gone");
            CheckRegistered("after the capture");

            // the overlay appears on request and disappears completely
            manager.SetOverlay(AdaptiveRenderingOverlay.Mode.Panel);
            manager.Overlay.PointerOverride = cam.WorldToScreenPoint(enemyEntry.Objects[0].Centre);
            manager.Overlay.Refresh();
            StringAssert.Contains("LOD 3", manager.Overlay.Text);
            Assert.IsNotNull(manager.Overlay.Inspected, "an object under the pointer is inspected");
            manager.SetOverlay(AdaptiveRenderingOverlay.Mode.Off);
            yield return null;
            Assert.IsNull(manager.GetComponent<AdaptiveRenderingOverlay>());

            // a running manager leaves every renderer alone: same flags, meshes and materials with it on and off
            yield return View(home.transform.position, ortho ? 700f : 150f, null);
            manager.enabled = false;
            yield return Settle();
            List<string> off = RendererState();
            manager.enabled = true;
            yield return Settle();
            CollectionAssert.AreEqual(off, RendererState());

            // a new world: the old bases are gone, the new ones are registered
            AdaptiveBase[] oldBases = manager.Objects.Bases.ToArray();
            WorldGenerationPrototype generator = Object.FindAnyObjectByType<WorldGenerationPrototype>();
            Assert.IsTrue(generator.RegenerateBases(generator.CurrentBaseSeed + 1));
            yield return AllRegistered();
            yield return Settle();
            CheckRegistered("after regeneration");
            Assert.IsEmpty(manager.Objects.Bases.Intersect(oldBases));
            CheckCounts("after regeneration");
            AdaptiveRenderingManager.Timing cost = manager.Cost;
            Debug.Log($"[Adaptive] {path}: pass average {cost.averagePass:F4} ms, registration {cost.registrationTotal:F1} ms in total, most in one frame {cost.registrationPeakFrame:F2} ms, {cost.frames} frames, {cost.total / cost.frames:F5} ms per frame");
            yield return new ExitPlayMode();
        }

        private IEnumerator AllRegistered()
        {
            yield return null; // the registry changes first
            yield return null;
            for (float t = Time.realtimeSinceStartup; manager.PendingBases > 0 || manager.Objects.Bases.Count < BaseRegistry.Count;)
            {
                Assert.Less(Time.realtimeSinceStartup - t, 60f, $"registration finishes ({manager.Objects.Bases.Count} of {BaseRegistry.Count}, {manager.PendingBases} waiting)");
                yield return null;
            }
        }

        /// <summary>Real time for the camera to ease and the manager to run a pass (batch frames are very short).</summary>
        private IEnumerator Settle(float seconds = 0.4f)
        {
            for (float t = Time.realtimeSinceStartup; Time.realtimeSinceStartup - t < seconds;) yield return null;
        }

        private IEnumerator View(Vector3 focus, float zoom, float? yaw)
        {
            if (cam.orthographic)
            {
                RTSMainCamera rts = cam.GetComponent<RTSMainCamera>();
                OrthoZoom.SetValue(rts, zoom);
                var centre = (Vector3)typeof(RTSMainCamera).GetField("_mapCenter", Private).GetValue(rts);
                OrthoPan.SetValue(rts, new Vector3(focus.x - centre.x, 0f, focus.z - centre.z));
                yield return Settle(1.5f);
                Assert.AreEqual(zoom, cam.orthographicSize, zoom * 0.02f);
            }
            else
            {
                ExplorerCameraController explorer = cam.GetComponent<ExplorerCameraController>();
                Span.SetValue(explorer, zoom);
                TargetSpan.SetValue(explorer, zoom);
                if (yaw.HasValue) { Yaw.SetValue(explorer, yaw.Value); TargetYaw.SetValue(explorer, yaw.Value); }
                explorer.FocusOn(focus);
                yield return Settle(1f);
            }
        }

        private void CheckCounts(string when)
        {
            AdaptiveCounts c = manager.Counts;
            Assert.AreEqual(manager.Objects.ObjectCount, c.total, when);
            Assert.AreEqual(c.total, c.visible + c.outsideView + c.hiddenByGame, when);
            Assert.AreEqual(c.visible, Enumerable.Range(0, 4).Sum(t => c.Of((RenderTier)t)), when);
            AdaptiveObject[] all = manager.Objects.Bases.SelectMany(b => b.Objects).Concat(manager.Objects.Troops).ToArray();
            Assert.AreEqual(c.visible, all.Count(o => o.Visibility == AdaptiveVisibility.Visible), when);
            Assert.AreEqual(c.hiddenByGame, all.Count(o => o.Visibility == AdaptiveVisibility.HiddenByGame), when);
        }

        /// <summary>The records match what really stands in the scene, found by searching it.</summary>
        private void CheckRegistered(string when)
        {
            var targets = new List<BaseInteractionTarget>();
            BaseRegistry.GetAll(targets);
            CollectionAssert.AreEquivalent(targets.Select(t => t.Context.Controller), manager.Objects.Bases.Select(b => b.Controller), when);
            BuildingInstance[] standing = targets.SelectMany(t => t.GetComponentsInChildren<BuildingInstance>()).Where(b => b.Slot != null && b.Slot.Occupant == b).ToArray();
            AdaptiveObject[] records = manager.Objects.Bases.SelectMany(b => b.Objects).Where(o => o.Kind == AdaptiveKind.Building || o.Kind == AdaptiveKind.Flak).ToArray();
            CollectionAssert.AreEquivalent(standing.Select(b => b.transform), records.Select(o => o.Root), when);
            Assert.AreEqual(targets.Count, manager.Objects.Bases.Count(b => b.Objects.Any(o => o.Kind == AdaptiveKind.Base)), when + ": every base has a model");
        }

        /// <summary>
        /// No object with a mesh box reaching into the view is recorded as outside it. The boxes are the meshes' own (oriented)
        /// ones: the world-aligned box Unity culls with is larger than a turned model and can reach into view without it.
        /// </summary>
        private void CheckNothingInViewIsMissed()
        {
            Plane[] planes = GeometryUtility.CalculateFrustumPlanes(cam);
            int inView = 0;
            foreach (AdaptiveObject o in manager.Objects.Bases.SelectMany(b => b.Objects))
            {
                bool any = o.Root.GetComponentsInChildren<MeshRenderer>().Any(r => r.sharedMaterial != null && Reaches(r, planes) &&
                    (o.Kind != AdaptiveKind.Base || !EnemyBaseConcealment.IsInfrastructure(r.transform, o.Root)));
                if (!any) continue;
                inView++;
                Assert.AreNotEqual(AdaptiveVisibility.OutsideView, o.Visibility, o.Name);
            }

            Assert.Greater(inView, 10);
        }

        private static bool Reaches(Renderer r, Plane[] planes)
        {
            Bounds b = r.localBounds;
            Vector3[] corners = Enumerable.Range(0, 8).Select(i => r.transform.TransformPoint(b.center +
                Vector3.Scale(b.extents, new Vector3((i & 1) * 2 - 1, (i >> 1 & 1) * 2 - 1, (i >> 2 & 1) * 2 - 1)))).ToArray();
            return planes.All(p => corners.Any(c => p.GetDistanceToPoint(c) > 0.05f)); // margin: the camera may still ease a little after the pass
        }

        private static List<string> RendererState() =>
            Object.FindObjectsByType<MeshRenderer>(FindObjectsInactive.Include).Where(r => r.GetComponentInParent<BaseController>() != null)
                .Select(r => $"{r.GetEntityId()} {r.enabled} {r.forceRenderingOff} {r.shadowCastingMode} {r.HasPropertyBlock()} {r.GetComponent<MeshFilter>()?.sharedMesh?.name} {r.sharedMaterial?.name} {r.gameObject.activeInHierarchy}")
                .OrderBy(x => x).ToList();
    }
}
