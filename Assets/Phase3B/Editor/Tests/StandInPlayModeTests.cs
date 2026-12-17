using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Ironveil.WorldGeneration.Tests;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Ironveil.Phase3B.Tests
{
    /// <summary>Renders the scene camera on request, after every LateUpdate (batch mode does not draw by itself).</summary>
    [DefaultExecutionOrder(30000)]
    public sealed class StandInTestCamera : MonoBehaviour
    {
        public Camera cam; public bool wanted; public Color32[] pixels; public RenderTexture target;
        private void LateUpdate()
        {
            if (!wanted) return;
            wanted = false;
            cam.Render();
            RenderTexture old = RenderTexture.active; RenderTexture.active = target;
            var t = new Texture2D(target.width, target.height, TextureFormat.RGBA32, false);
            t.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0);
            pixels = t.GetPixels32();
            RenderTexture.active = old;
            Destroy(t);
        }
    }

    /// <summary>SCRATCH PROTOTYPE (Phase 3B): stand-ins in the real MainBuild. Needs a graphics device.</summary>
    public class StandInPlayModeTests
    {
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        private static string Shots => "C:/Users/sijaa/Ironveil-Reports/ph3b-production-20261217/shots/editor_" + (StageA ? "A_" : "B_");
        /// <summary>The whole test runs for Stage B, or with PH3B_MODE=A for Stage A (an environment variable survives the domain reload).</summary>
        private static bool StageA => Environment.GetEnvironmentVariable("PH3B_MODE") == "A";
        private static AdaptiveStandIns.Mode Full => StageA ? AdaptiveStandIns.Mode.Lod3 : AdaptiveStandIns.Mode.Lod3AndLod2;

        private AdaptiveRenderingManager manager;
        private AdaptiveStandIns standIns;
        private StandInTestCamera shooter;
        private Camera cam;
        private Vector3 focus;

        private static StandInCatalogue Catalogue() => Resources.Load<StandInCatalogue>(StandInCatalogue.ResourcePath);

        [Test]
        public void Catalogue_IsLightAndComplete()
        {
            StandInCatalogue c = Catalogue();
            Assert.Greater(c.entries.Count, 200);
            Assert.AreEqual(c.entries.Count, c.entries.Select(e => e.source).Distinct().Count());
            Assert.IsTrue(c.standInMaterial.enableInstancing);
            foreach (StandInCatalogue.Entry e in c.entries)
            {
                StringAssert.DoesNotContain("Phase3B", AssetDatabase.GetAssetPath(e.source), "the source is the original asset");
                Assert.LessOrEqual(e.lod3Triangles, 450, e.source.name);
                Assert.AreEqual(e.source.bounds, e.lod3.bounds, e.source.name);
                Assert.IsNotNull(e.lod2, e.source.name);
                Assert.AreEqual(e.source.bounds, e.lod2.bounds, e.source.name);
                Assert.AreEqual(e.lod2Triangles, (int)e.lod2.GetIndexCount(0) / 3, e.source.name);
                Assert.LessOrEqual(e.lod2Triangles, e.sourceTriangles > 400 ? Mathf.Max(e.sourceTriangles / 2, 400) : e.sourceTriangles, e.source.name + ": lighter than the original");
                Assert.AreEqual(e.lod2.vertexCount, e.lod2.colors32.Length, e.source.name);
            }

            foreach (string path in AssetDatabase.FindAssets("t:Prefab", new[] { "Assets/Prefabs/Units", "Assets/Prefabs/Buildings", "Assets/Prefabs/BaseFoundations" }).Select(AssetDatabase.GUIDToAssetPath))
            {
                if (path.Contains("Reserved")) continue;
                foreach (MeshFilter f in AssetDatabase.LoadAssetAtPath<GameObject>(path).GetComponentsInChildren<MeshFilter>())
                {
                    MeshRenderer r = f.GetComponent<MeshRenderer>();
                    if (r == null || r.sharedMaterial == null || f.sharedMesh == null) continue;
                    Assert.IsTrue(c.entries.Any(e => e.source == f.sharedMesh), path + " " + f.sharedMesh.name);
                }
            }
        }

        [UnityTest]
        public IEnumerator MainBuild_StandInsFollowTheGame()
        {
            yield return new EnterPlayMode();
            LogAssert.ignoreFailingMessages = true;
            string path = WorldGenerationTestUtil.MainBuildPath;
            Scene scene = EditorSceneManager.LoadSceneInPlayMode(path, new LoadSceneParameters(LoadSceneMode.Single));
            yield return WorldGenerationTestUtil.WaitForFinalWorld(scene, path);
            manager = AdaptiveRenderingManager.Instance;
            standIns = AdaptiveStandIns.Instance;
            Assert.AreEqual(AdaptiveStandIns.DefaultMode, standIns.CurrentMode, "production starts with the default mode");
            Assert.AreEqual(AdaptiveStandIns.Mode.Lod3AndLod2, AdaptiveStandIns.DefaultMode, "Stage A + B are on by default");
            standIns.SetMode(AdaptiveStandIns.Mode.Off); // the rest of the test compares against the originals
            yield return Settle(0.5f);
            Assert.IsTrue(standIns.WarmedUp, "the shader is prepared while the world loads");
            Assert.AreEqual(0, standIns.Current.groups + standIns.Current.batches, "the warm-up replaces nothing");
            cam = Camera.main;
            foreach (Camera c in Camera.allCameras) Assert.Greater(c.WorldToViewportPoint(AdaptiveStandIns.WarmUpPosition).z, c.farClipPlane, "the warm-up draw is out of sight of " + c.name);
            var target = new RenderTexture(1920, 1080, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            cam.targetTexture = target;
            shooter = new GameObject("shooter").AddComponent<StandInTestCamera>();
            shooter.cam = cam; shooter.target = target;
            BaseController home = PlayerHomeBase.Current;
            manager.Objects.TryGet(home, out AdaptiveBase homeEntry);
            focus = home.transform.position;

            // ---- farthest zoom: everything LOD 3 is replaced, nothing else, and no renderer flag changes
            yield return View(700f);
            List<string> before = RendererState();
            yield return Picture(); Color32[] original = shooter.pixels; Save("before_700");
            string sound = Classification();
            standIns.SetMode(Full);
            yield return Settle(1.5f);
            Assert.AreEqual(sound, Classification(), "the manager classifies exactly as before");
            CheckSelection("700");
            Assert.Greater(standIns.Current.lod3, 300);
            CollectionAssert.AreEqual(before, RendererState(), "no renderer, mesh, material or active flag changed");
            yield return Picture(); Color32[] replaced = shooter.pixels; Save("after_700");
            standIns.drawStandIns = false;
            yield return Settle(0.2f);
            yield return Picture(); Color32[] empty = shooter.pixels; Save("originals_hidden_700");
            standIns.drawStandIns = true;
            yield return Settle(0.2f);
            float without = Difference(original, empty, home), with = Difference(original, replaced, home);
            Debug.Log($"[PH3B] mean difference at the bases: originals hidden and nothing drawn {without:F2}, with stand-ins {with:F2}; {standIns.Current.lod3} LOD 3, {standIns.Current.lod2} LOD 2, {standIns.Current.batches} batches, {standIns.Current.triangles} triangles, {standIns.Current.lastFrameMs:F3} ms");
            Assert.Greater(without, 4f, "the originals are really not drawn");
            Assert.Less(with, without * 0.5f, "the stand-ins take their place");

            // ---- revealed and concealed: stand-ins of buildings appear and vanish with the game's own flag, at once
            EnemyBaseConcealment.DebugRevealAll = true;
            yield return Settle(2f);
            CheckSelection("revealed");
            int revealed = standIns.Current.lod3;
            Assert.Greater(revealed, 1200);
            yield return Picture(); Save("after_700_revealed");
            EnemyBaseConcealment.DebugRevealAll = false;
            yield return null; yield return null;
            NothingHiddenIsDrawn("one frame after concealment");
            Assert.Less(standIns.Current.lod3, revealed - 600);
            yield return Settle(1.3f);
            CheckSelection("concealed again");
            CollectionAssert.AreEqual(before, RendererState());

            // ---- a destroyed Flak never comes back as a stand-in, a captured base is drawn in its normal colours
            BaseController enemy = manager.Objects.Bases.Select(b => b.Controller).Where(c => c.OwnerId == BaseController.NpcEnemyOwnerId)
                .OrderBy(c => Vector3.Distance(c.transform.position, focus)).First();
            EnemyBaseConcealment.For(enemy).SetRevealed(this, true);
            yield return Settle(1.3f);
            FlakHealth flak = BaseCombatState.For(enemy).Flaks[0];
            Assert.AreEqual(3, standIns.ShownFor(flak.transform), "a revealed Flak has a stand-in");
            flak.TakeDamage(1e9f, null);
            yield return null; yield return null;
            Assert.AreEqual(0, standIns.ShownFor(flak.transform), "destroyed: the game's own wreck is drawn");
            for (int i = 0; i < 100; i++) FlakHealth.TickWrecks(0.1f);
            yield return Settle(1.3f);
            Assert.AreEqual(0, standIns.ShownFor(flak.transform), "removed wreck: nothing is drawn");
            Assert.IsTrue(flak.GetComponentsInChildren<MeshRenderer>().All(r => !r.enabled));
            EnemyBaseConcealment.For(enemy).SetRevealed(this, false);
            yield return null; yield return null;
            Assert.IsTrue(Dark(enemy), "concealed: the base is dark");
            enemy.SetOwner(BaseController.PlayerOwnerId);
            yield return Settle(1.3f);
            Assert.AreEqual(3, standIns.ShownFor(enemy.transform));
            Assert.IsFalse(Dark(enemy), "captured: normal colours");
            manager.Objects.TryGet(enemy, out AdaptiveBase captured);
            Assert.IsTrue(captured.Objects.Where(o => o.Root != flak.transform).All(o => standIns.ShownFor(o.Root) == 3), "captured: everything shown");
            Assert.AreEqual(0, standIns.ShownFor(flak.transform));

            // ---- construction and upgrade
            Assert.IsNotNull(BaseConstruction.TryConstructFlak(home));
            yield return Settle();
            BaseConstruction.TryUpgradeFlaks(home);
            yield return Settle(1.3f);
            CheckSelection("after construction and upgrade");

            yield return MediumZoom(enemy, home);

            // ---- troops: follow their unit, selection brings the detail back
            UnitDefinition wespe = UnitCatalog.Load().Find("wespe");
            var troop = Object.Instantiate(wespe.prefab, focus + new Vector3(16f, 0f, 0f), Quaternion.identity).GetComponent<GroundUnit>();
            troop.Initialize(wespe, BaseController.PlayerOwnerId);
            yield return View(60f);
            yield return Settle();
            Assert.AreEqual(3, standIns.ShownFor(troop.transform));
            Vector3 moved = troop.transform.position + new Vector3(0f, 0f, 3f);
            troop.transform.position = moved;
            yield return null; yield return null;
            Assert.Less(StandInPosition(troop.transform), 0.05f, "the stand-in is where the troop is");
            troop.SetSelected(true, false);
            yield return Settle();
            Assert.AreEqual(StageA ? 0 : 2, standIns.ShownFor(troop.transform), "a selected troop gets one level more detail");
            if (!StageA)
            {
                troop.transform.SetPositionAndRotation(moved + new Vector3(0f, 0f, -2f), Quaternion.Euler(0f, 75f, 0f));
                yield return null; yield return null;
                Assert.Less(StandInPosition(troop.transform), 0.05f, "the LOD 2 stand-in is where the troop is");
                moved = troop.transform.position;
            }

            troop.SetSelected(false, false);
            troop.Remove();
            yield return Settle();
            NothingHiddenIsDrawn("after a troop was removed");

            // ---- every zoom on the way in and out, then off: exactly as before
            foreach (float z in new[] { 10f, 30f, 60f, 100f, 150f, 300f, 450f, 700f })
            {
                yield return View(z);
                CheckSelection("zoom " + z);
            }

            List<string> on = RendererState();
            yield return View(150f);
            standIns.SetMode(AdaptiveStandIns.Mode.Off);
            yield return Settle();
            yield return Picture(); Save("before_150"); original = shooter.pixels;
            Assert.AreEqual(0, Object.FindObjectsByType<LODGroup>(FindObjectsInactive.Include).Length, "no LODGroup is left");
            standIns.SetMode(Full);
            yield return Settle(1.5f);
            yield return Picture(); Save("after_150");
            CollectionAssert.AreEqual(on, RendererState());

            // ---- a new world
            WorldGenerationPrototype generator = Object.FindAnyObjectByType<WorldGenerationPrototype>();
            Assert.IsTrue(generator.RegenerateBases(generator.CurrentBaseSeed + 1));
            yield return Settle(3f);
            for (float t = Time.realtimeSinceStartup; manager.PendingBases > 0 && Time.realtimeSinceStartup - t < 60f;) yield return null;
            yield return View(700f);
            yield return Settle(3f);
            CheckSelection("new world");
            Assert.Greater(standIns.Current.lod3, 300);
            Assert.LessOrEqual(standIns.Current.groups, manager.Objects.ObjectCount, "no groups of the old world are left");
            yield return new ExitPlayMode();
        }

        /// <summary>Zoom 300 and 20: base models, and Flaks of a revealed enemy base, in their LOD 2 range.</summary>
        private IEnumerator MediumZoom(BaseController captured, BaseController home)
        {
            yield return View(300f);
            standIns.SetMode(AdaptiveStandIns.Mode.Off);
            yield return Settle(0.3f);
            List<string> before = RendererState();
            yield return Picture(); Color32[] original = shooter.pixels; Save("before_300");
            string classes = Classification();
            standIns.SetMode(Full);
            yield return Settle(1.5f);
            Assert.AreEqual(classes, Classification());
            CheckSelection("300");
            CollectionAssert.AreEqual(before, RendererState(), "300: nothing changed on the originals");
            yield return Picture(); Color32[] replaced = shooter.pixels; Save("after_300");
            foreach (AdaptiveObject o in All().Where(o => standIns.ShownFor(o.Root) != 0)) Assert.IsFalse(standIns.OriginalIsDrawn(o.Root), "drawn twice: " + o.Name);
            Assert.IsTrue(All().Any(o => o.Visibility == AdaptiveVisibility.Visible && standIns.ShownFor(o.Root) == 0 && standIns.OriginalIsDrawn(o.Root)), "the check above can see a drawn original");
            standIns.drawStandIns = false;
            yield return Settle(0.2f);
            yield return Picture(); Color32[] empty = shooter.pixels;
            standIns.drawStandIns = true;
            yield return Settle(0.2f);
            float without = Difference(original, empty, home), with = Difference(original, replaced, home);
            Debug.Log($"[PH3B] zoom 300: mean difference at the bases, nothing drawn {without:F2}, with stand-ins {with:F2}; {standIns.Current.lod3} LOD 3, {standIns.Current.lod2} LOD 2, {standIns.Current.batches} batches, {standIns.Current.triangles} triangles");
            if (StageA) { Assert.AreEqual(0, standIns.Current.lod2); yield break; }
            Assert.Greater(standIns.Current.lod2, 100);
            Assert.Less(with, without * 0.3f);

            // concealed and captured bases at LOD 2
            AdaptiveBase enemy = manager.Objects.Bases.Where(b => b.Controller.OwnerId == BaseController.NpcEnemyOwnerId && b.Objects[0].Tier == RenderTier.Lod2 && b.Objects[0].Visibility == AdaptiveVisibility.Visible)
                .OrderBy(b => Vector3.Distance(b.Controller.transform.position, focus)).First();
            Assert.AreEqual(2, standIns.ShownFor(enemy.Controller.transform));
            Assert.IsTrue(Dark(enemy.Controller), "LOD 2: a concealed base is dark");
            Assert.IsFalse(Dark(captured), "LOD 2: a captured base has its normal colours");
            enemy.Controller.SetOwner(BaseController.PlayerOwnerId);
            yield return null; yield return null;
            Assert.IsFalse(Dark(enemy.Controller), "LOD 2: captured just now");
            enemy.Controller.SetOwner(BaseController.NpcEnemyOwnerId);
            yield return null; yield return null;
            Assert.IsTrue(Dark(enemy.Controller));

            // Flaks: LOD 2 only while revealed and intact, and their turrets keep turning
            Vector3 old = focus;
            focus = enemy.Controller.transform.position;
            yield return View(20f);
            FlakHealth[] flaks = BaseCombatState.For(enemy.Controller).Flaks.ToArray();
            foreach (FlakHealth f in flaks) Assert.AreEqual(0, standIns.ShownFor(f.transform), "a concealed Flak has no stand-in");
            EnemyBaseConcealment.For(enemy.Controller).SetRevealed(this, true);
            yield return Settle(1.3f);
            CheckSelection("20 revealed");
            Assert.AreEqual(2, standIns.ShownFor(flaks[0].transform), "a revealed Flak has its LOD 2");
            Transform part = flaks[0].GetComponentsInChildren<MeshRenderer>().Select(r => r.transform).First(t => t != flaks[0].transform);
            Quaternion turned = part.localRotation;
            part.localRotation = turned * Quaternion.Euler(0f, 40f, 0f);
            yield return null; yield return null;
            Assert.Less(StandInTurn(flaks[0].transform), 0.5f, "the stand-in turns with the Flak");
            part.localRotation = turned;
            EnemyBaseConcealment.For(enemy.Controller).SetRevealed(this, false);
            yield return null; yield return null;
            Assert.AreEqual(0, standIns.ShownFor(flaks[0].transform), "concealed again: gone at once");
            EnemyBaseConcealment.For(enemy.Controller).SetRevealed(this, true);
            yield return Settle(1.3f);
            flaks[0].TakeDamage(1e9f, null);
            yield return null; yield return null;
            Assert.AreEqual(0, standIns.ShownFor(flaks[0].transform), "destroyed at LOD 2: the game's own wreck is drawn");
            EnemyBaseConcealment.For(enemy.Controller).SetRevealed(this, false);
            focus = old;
        }

        // ---- helpers

        private string Classification()
        {
            AdaptiveCounts c = manager.Counts;
            return $"{c.total} {c.visible} {c.outsideView} {c.hiddenByGame} {c.Of(RenderTier.Lod0)} {c.Of(RenderTier.Lod1)} {c.Of(RenderTier.Lod2)} {c.Of(RenderTier.Lod3)} {c.promoted}";
        }

        private IEnumerable<AdaptiveObject> All() => manager.Objects.Bases.SelectMany(b => b.Objects).Concat(manager.Objects.Troops);

        /// <summary>Exactly the visible objects of the right tier are replaced, and exactly their originals are skipped.</summary>
        private void CheckSelection(string when)
        {
            int three = 0, two = 0;
            foreach (AdaptiveObject o in All())
            {
                bool visible = o.Visibility == AdaptiveVisibility.Visible;
                FlakHealth f = o.Root.GetComponent<FlakHealth>();
                int want = !visible || (f != null && f.IsDestroyed) ? 0 : o.Tier == RenderTier.Lod3 ? 3 : o.Tier == RenderTier.Lod2 && standIns.CurrentMode == AdaptiveStandIns.Mode.Lod3AndLod2 ? 2 : 0;
                Assert.AreEqual(want, standIns.ShownFor(o.Root), $"{when}: {o.Name} {o.Kind} {o.Visibility} {o.Tier}");
                if (want == 3) three++; else if (want == 2) two++;
            }

            CheckBatches(when);
            Assert.AreEqual(three, standIns.Current.lod3, when);
            Assert.AreEqual(two, standIns.Current.lod2, when);
            NothingHiddenIsDrawn(when);
        }

        private void NothingHiddenIsDrawn(string when)
        {
            foreach (object r in Active())
            {
                var o = (AdaptiveObject)Get(r, "source");
                Assert.IsTrue(o.Root != null && o.Root.gameObject.activeInHierarchy, when);
                Assert.IsTrue(o.IsDrawnByGame, $"{when}: {o.Name} is hidden by the game");
            }
        }

        /// <summary>Every shown part is in exactly one batch, with the mesh of its level; batches respect the fixed instance limit.</summary>
        private void CheckBatches(string when)
        {
            StandInCatalogue c = Catalogue();
            var want = new Dictionary<Mesh, int>();
            foreach (object r in Active())
            {
                int level = (int)Get(r, "shown");
                foreach (object p in (IEnumerable)Get(r, "parts"))
                {
                    if (level == 3 && (bool)Get(p, "small")) continue;
                    StandInCatalogue.Entry e = c.entries[(int)Get(p, "entry")];
                    Mesh m = level == 3 ? e.lod3 : e.lod2;
                    want[m] = want.TryGetValue(m, out int n) ? n + 1 : 1;
                }
            }

            var have = new Dictionary<Mesh, int>();
            int draws = 0;
            foreach (object b in (IEnumerable)typeof(AdaptiveStandIns).GetField("batchList", Private).GetValue(standIns))
            {
                int still = ((ICollection)Get(b, "still")).Count, moving = ((ICollection)Get(b, "moving")).Count;
                draws += Mathf.CeilToInt(still / 120f) + Mathf.CeilToInt(moving / 120f);
                if (still + moving == 0) continue;
                var m = (Mesh)Get(b, "mesh");
                have[m] = (have.TryGetValue(m, out int n) ? n : 0) + still + moving;
            }

            CollectionAssert.AreEquivalent(want.Select(x => $"{x.Key.name} {x.Value}"), have.Select(x => $"{x.Key.name} {x.Value}"), when);
            Assert.AreEqual(draws, standIns.Current.batches, when);
        }

        private float StandInTurn(Transform root)
        {
            object rec = Active().First(r => ReferenceEquals(((AdaptiveObject)Get(r, "source")).Root, root));
            return ((IEnumerable)Get(rec, "parts")).Cast<object>().Max(p => Vector3.Angle(((Matrix4x4)Get(p, "matrix")).GetColumn(2), ((MeshRenderer)Get(p, "renderer")).transform.forward));
        }

        private IEnumerable<object> Active() => ((IEnumerable)typeof(AdaptiveStandIns).GetField("active", Private).GetValue(standIns)).Cast<object>();
        private static object Get(object o, string field) => o.GetType().GetField(field, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).GetValue(o);
        private bool Dark(BaseController b) => Active().Where(r => ((AdaptiveObject)Get(r, "source")).Root == b.transform).Any(r => (bool)Get(r, "dark"));

        private float StandInPosition(Transform root)
        {
            object rec = Active().First(r => ReferenceEquals(((AdaptiveObject)Get(r, "source")).Root, root));
            return ((IEnumerable)Get(rec, "parts")).Cast<object>().Max(p => Vector3.Distance(((Matrix4x4)Get(p, "matrix")).GetColumn(3), ((MeshRenderer)Get(p, "renderer")).transform.position));
        }

        /// <summary>Mean brightness difference in a small box round every base.</summary>
        private float Difference(Color32[] a, Color32[] b, BaseController home)
        {
            double sum = 0; int n = 0;
            foreach (AdaptiveBase e in manager.Objects.Bases)
            {
                if (e.Controller == home) continue;
                Vector3 p = cam.WorldToScreenPoint(e.Objects[0].Centre);
                for (int y = (int)p.y - 2; y <= p.y + 2; y++)
                    for (int x = (int)p.x - 2; x <= p.x + 2; x++)
                    {
                        if (x < 0 || y < 0 || x >= 1920 || y >= 1080) continue;
                        Color32 c = a[y * 1920 + x], d = b[y * 1920 + x];
                        sum += (Mathf.Abs(c.r - d.r) + Mathf.Abs(c.g - d.g) + Mathf.Abs(c.b - d.b)) / 3f; n++;
                    }
            }

            return (float)(sum / n);
        }

        private IEnumerator Picture()
        {
            shooter.pixels = null; shooter.wanted = true;
            yield return null; yield return null;
            Assert.IsNotNull(shooter.pixels);
        }

        private void Save(string name)
        {
            var t = new Texture2D(1920, 1080, TextureFormat.RGB24, false);
            t.SetPixels32(shooter.pixels);
            File.WriteAllBytes(Shots + name + ".png", t.EncodeToPNG());
            Object.Destroy(t);
        }

        private IEnumerator Settle(float seconds = 0.5f) { for (float t = Time.realtimeSinceStartup; Time.realtimeSinceStartup - t < seconds;) yield return null; }

        private IEnumerator View(float zoom)
        {
            RTSMainCamera rts = cam.GetComponent<RTSMainCamera>();
            typeof(RTSMainCamera).GetField("_currentZoom", Private).SetValue(rts, zoom);
            var centre = (Vector3)typeof(RTSMainCamera).GetField("_mapCenter", Private).GetValue(rts);
            typeof(RTSMainCamera).GetField("_currentPan", Private).SetValue(rts, new Vector3(focus.x - centre.x, 0f, focus.z - centre.z));
            yield return Settle(2f);
            Assert.AreEqual(zoom, cam.orthographicSize, zoom * 0.02f);
        }

        private static List<string> RendererState() =>
            Object.FindObjectsByType<MeshRenderer>(FindObjectsInactive.Include).Where(r => r.GetComponentInParent<BaseController>() != null)
                .Select(r => $"{r.GetEntityId()} {r.enabled} {r.forceRenderingOff} {r.gameObject.layer} {r.HasPropertyBlock()} {r.GetComponent<MeshFilter>()?.sharedMesh?.name} {r.sharedMaterial?.name} {r.gameObject.activeInHierarchy} {r.transform.position}")
                .OrderBy(x => x).ToList();
    }
}
