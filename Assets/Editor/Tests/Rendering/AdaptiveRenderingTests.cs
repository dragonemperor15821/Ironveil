using System.Collections.Generic;
using System.Linq;
using System.Text;
using Ironveil.Economy;
using Ironveil.Units.Tests;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools.Constraints;
using Is = UnityEngine.TestTools.Constraints.Is;
using Object = UnityEngine.Object;

namespace Ironveil.Rendering.Tests
{
    /// <summary>
    /// Phase 3A: the size calculation for both projections, the tier rules, registration of real bases and troops, and the
    /// guarantee that classification changes nothing in the scene.
    /// </summary>
    public class AdaptiveRenderingTests : UnitTestFixture
    {
        private const int Width = 1920, Height = 1080;
        private readonly Plane[] planes = new Plane[6];
        private AdaptiveRenderingSettings s;

        [SetUp]
        public void SetUp()
        {
            s = ScriptableObject.CreateInstance<AdaptiveRenderingSettings>(); // the built-in defaults, whatever the project asset says
            s.lod0MinPixels = 120f;
            s.lod1MinPixels = 40f;
            s.lod2MinPixels = 12f;
            s.focusSizeFactor = 1f;
            created.Add(s);
        }

        private Camera NewCamera(bool orthographic, float zoom)
        {
            var go = new GameObject("Test Camera");
            created.Add(go);
            var rt = new RenderTexture(Width, Height, 0);
            created.Add(rt);
            Camera cam = go.AddComponent<Camera>();
            cam.targetTexture = rt;
            cam.orthographic = orthographic;
            if (orthographic) cam.orthographicSize = zoom; else cam.fieldOfView = zoom;
            cam.nearClipPlane = 0.3f;
            cam.farClipPlane = 2500f;
            return cam;
        }

        /// <summary>MainBuild's view (orthographic, 60 degrees, 600 units away) or the World Explorer's (FOV 38, 30 degrees, distance from the visible span).</summary>
        private Camera GameCamera(bool orthographic, float zoom, Vector3 focus)
        {
            Camera cam = NewCamera(orthographic, orthographic ? zoom : 38f);
            float distance = orthographic ? 600f : zoom / (2f * Mathf.Tan(19f * Mathf.Deg2Rad));
            cam.transform.rotation = Quaternion.Euler(orthographic ? 60f : 30f, 0f, 0f);
            cam.transform.position = focus - cam.transform.forward * distance;
            return cam;
        }

        // ---- size on screen

        [Test]
        public void SizeInPixels_MatchesTheCameraProjection_InBothProjections()
        {
            foreach (bool ortho in new[] { true, false })
            foreach (float zoom in ortho ? new[] { 10f, 60f, 300f, 700f } : new[] { 20f, 38f, 70f })
            foreach (float yaw in new[] { 0f, 45f, 200f })
            {
                Camera cam = NewCamera(ortho, zoom);
                cam.transform.SetPositionAndRotation(new Vector3(40f, 90f, -30f), Quaternion.Euler(35f, yaw, 0f));
                AdaptiveView v = AdaptiveView.Capture(cam, planes);
                foreach (float depth in new[] { 5f, 60f, 400f })
                {
                    Vector3 centre = cam.transform.position + cam.transform.forward * depth + cam.transform.right * (depth * 0.1f);
                    const float diameter = 3f;
                    float expected = cam.WorldToScreenPoint(centre + cam.transform.up * diameter * 0.5f).y - cam.WorldToScreenPoint(centre - cam.transform.up * diameter * 0.5f).y;
                    Assert.AreEqual(expected, v.SizeInPixels(centre, diameter), expected * 0.002f + 0.01f, $"ortho {ortho} zoom {zoom} yaw {yaw} depth {depth}");
                }
            }
        }

        [Test]
        public void SameSizeOnScreen_GivesTheSameTier_WhateverTheCamera()
        {
            foreach (float pixels in new[] { 3f, 20f, 70f, 100f, 400f })
            {
                // the same object at the same size on screen: once far away in MainBuild, once close in the World Explorer
                Camera ortho = NewCamera(true, 2f * Height / (2f * pixels));
                Camera persp = NewCamera(false, 38f);
                AdaptiveView a = AdaptiveView.Capture(ortho, planes);
                AdaptiveView b = AdaptiveView.Capture(persp, planes);
                float depth = 2f * Height / (2f * Mathf.Tan(19f * Mathf.Deg2Rad) * pixels);
                float inOrtho = a.SizeInPixels(new Vector3(0f, 0f, 600f), 2f), inPersp = b.SizeInPixels(new Vector3(0f, 0f, depth), 2f);
                Assert.AreEqual(pixels, inOrtho, pixels * 0.001f);
                Assert.AreEqual(pixels, inPersp, pixels * 0.001f);
                Assert.AreEqual(s.TierFor(inOrtho), s.TierFor(inPersp));
            }
        }

        [Test]
        public void Orthographic_DistanceDoesNotMatter_Perspective_ItDoes()
        {
            AdaptiveView o = AdaptiveView.Capture(NewCamera(true, 60f), planes), p = AdaptiveView.Capture(NewCamera(false, 38f), planes);
            Assert.AreEqual(o.SizeInPixels(Vector3.forward * 10f, 2f), o.SizeInPixels(Vector3.forward * 2000f, 2f), 0.001f);
            Assert.AreEqual(p.SizeInPixels(Vector3.forward * 10f, 2f), 10f * p.SizeInPixels(Vector3.forward * 100f, 2f), 0.05f);
        }

        [Test]
        public void CameraInsideAnObject_GivesFullDetail()
        {
            AdaptiveView v = AdaptiveView.Capture(NewCamera(false, 38f), planes);
            foreach (Vector3 c in new[] { Vector3.zero, Vector3.back * 2f, Vector3.right * 3f })
                Assert.AreEqual(RenderTier.Lod0, s.TierFor(v.SizeInPixels(c, 8f)), c.ToString());
        }

        [Test]
        public void ScreenRect_MatchesWorldToScreenPoint()
        {
            foreach (bool ortho in new[] { true, false })
            {
                Camera cam = NewCamera(ortho, ortho ? 12f : 38f);
                cam.transform.SetPositionAndRotation(new Vector3(0f, 12f, -18f), Quaternion.Euler(33f, 4f, 0f));
                AdaptiveView v = AdaptiveView.Capture(cam, planes);
                Matrix4x4 m = Matrix4x4.TRS(new Vector3(1f, 0.5f, 1f), Quaternion.Euler(0f, 37f, 0f), new Vector3(2f, 1f, 3f));
                var local = new Bounds(new Vector3(0f, 0.4f, 0f), new Vector3(1f, 0.8f, 1.5f));
                Assert.IsTrue(v.TryGetScreenRect(m, local, out Rect r));
                float minY = float.MaxValue, maxY = float.MinValue, minX = float.MaxValue, maxX = float.MinValue;
                for (int i = 0; i < 8; i++)
                {
                    Vector3 corner = local.center + Vector3.Scale(local.extents, new Vector3((i & 1) * 2 - 1, (i >> 1 & 1) * 2 - 1, (i >> 2 & 1) * 2 - 1));
                    Vector3 p = cam.WorldToScreenPoint(m.MultiplyPoint3x4(corner));
                    minX = Mathf.Min(minX, p.x); maxX = Mathf.Max(maxX, p.x); minY = Mathf.Min(minY, p.y); maxY = Mathf.Max(maxY, p.y);
                }

                Assert.AreEqual(minX, r.xMin, 0.05f);
                Assert.AreEqual(maxX, r.xMax, 0.05f);
                Assert.AreEqual(minY, r.yMin, 0.05f);
                Assert.AreEqual(maxY, r.yMax, 0.05f);
            }
        }

        [Test]
        public void Frustum_NeverRejectsWhatUnityWouldDraw()
        {
            var random = new System.Random(12345);
            float Next(float range) => (float)(random.NextDouble() * 2.0 - 1.0) * range;
            foreach (bool ortho in new[] { true, false })
            {
                Camera cam = GameCamera(ortho, 60f, Vector3.zero);
                AdaptiveView v = AdaptiveView.Capture(cam, planes);
                int drawn = 0, outside = 0, inside = 0;
                for (int i = 0; i < 20000; i++)
                {
                    var b = new Bounds(new Vector3(Next(150f), Next(5f), Next(150f)), new Vector3(1f + Next(0.9f), 1f + Next(0.9f), 1f + Next(0.9f)) * 4f);
                    bool unity = GeometryUtility.TestPlanesAABB(planes, b);
                    AdaptiveView.Overlap mine = v.Test(b.center, b.extents.magnitude);
                    if (unity) { drawn++; Assert.AreNotEqual(AdaptiveView.Overlap.Outside, mine); }
                    if (mine == AdaptiveView.Overlap.Outside) outside++;
                    if (mine == AdaptiveView.Overlap.Inside) { inside++; Assert.IsTrue(unity); }
                }

                Assert.Greater(drawn, 1000);
                Assert.Greater(outside, 1000);
                Assert.Greater(inside, 1000);
            }
        }

        // ---- tiers

        [Test]
        public void Tiers_FollowTheThresholds()
        {
            Assert.AreEqual(RenderTier.Lod0, s.TierFor(120f));
            Assert.AreEqual(RenderTier.Lod1, s.TierFor(119.9f));
            Assert.AreEqual(RenderTier.Lod1, s.TierFor(40f));
            Assert.AreEqual(RenderTier.Lod2, s.TierFor(39.9f));
            Assert.AreEqual(RenderTier.Lod2, s.TierFor(12f));
            Assert.AreEqual(RenderTier.Lod3, s.TierFor(11.9f));
            Assert.AreEqual(RenderTier.Lod3, s.TierFor(0f));
        }

        [Test]
        public void Hysteresis_HoldsTheTierNearAThreshold_AndNeverSticksFarFromIt()
        {
            // small movements round a threshold never change the tier, from either side
            foreach (RenderTier start in new[] { RenderTier.Lod1, RenderTier.Lod2 })
            {
                RenderTier t = start;
                for (int i = 0; i < 100; i++)
                {
                    t = s.TierFor(40f * (i % 2 == 0 ? 1.08f : 0.92f), t);
                    Assert.AreEqual(start, t);
                }
            }

            Assert.AreEqual(RenderTier.Lod1, s.TierFor(44.1f, RenderTier.Lod2), "gains detail past the margin");
            Assert.AreEqual(RenderTier.Lod2, s.TierFor(35.9f, RenderTier.Lod1), "loses detail past the margin");
            Assert.AreEqual(RenderTier.Lod0, s.TierFor(1000f, RenderTier.Lod3), "several tiers at once");
            Assert.AreEqual(RenderTier.Lod3, s.TierFor(1f, RenderTier.Lod0), "several tiers at once");
            Assert.AreEqual(RenderTier.Lod1, s.TierFor(125f, RenderTier.Lod3), "crosses only the thresholds it has cleared");

            // one slow zoom in and out: every tier appears once per direction
            int changes = 0;
            RenderTier now = RenderTier.Lod3;
            for (float px = 1f; px < 400f; px *= 1.02f) { RenderTier n = s.TierFor(px, now); Assert.LessOrEqual(n, now); if (n != now) changes++; now = n; }
            for (float px = 400f; px > 1f; px /= 1.02f) { RenderTier n = s.TierFor(px, now); Assert.GreaterOrEqual(n, now); if (n != now) changes++; now = n; }
            Assert.AreEqual(6, changes);
        }

        // ---- real bases, buildings and troops

        private AdaptiveCounts Classify(AdaptiveObjectSet set, Camera cam)
        {
            AdaptiveView v = AdaptiveView.Capture(cam, planes);
            var counts = new AdaptiveCounts();
            foreach (AdaptiveBase b in set.Bases) set.Classify(b, v, s, counts);
            foreach (AdaptiveObject o in set.Troops) set.ClassifyTroop(o, v, s, counts);
            Assert.AreEqual(set.ObjectCount, counts.total);
            Assert.AreEqual(counts.total, counts.visible + counts.outsideView + counts.hiddenByGame);
            Assert.AreEqual(counts.visible, Enumerable.Range(0, 4).Sum(t => counts.Of((RenderTier)t)));
            return counts;
        }

        private GroundUnit NewTroop(Vector3 position)
        {
            var u = Object.Instantiate(def.prefab, position, Quaternion.identity).GetComponent<GroundUnit>();
            u.Initialize(def, BaseController.PlayerOwnerId);
            return u;
        }

        [Test]
        public void Base_RegistersItsModelBuildingsAndFlaks_AndFollowsConstructionUpgradeAndDemolition()
        {
            BaseController c = NewBase("Tank");
            var set = new AdaptiveObjectSet();
            AdaptiveBase b = set.AddBase(c);
            int Count(AdaptiveKind k) => b.Objects.Count(o => o.Kind == k);
            Assert.AreSame(b, set.AddBase(c), "registering twice changes nothing");
            Assert.AreEqual(1, Count(AdaptiveKind.Base));
            Assert.AreEqual(2, Count(AdaptiveKind.Flak));
            Assert.AreEqual(1, Count(AdaptiveKind.Building));
            Assert.AreEqual(4, set.ObjectCount);
            Assert.IsFalse(set.SyncBuildings(b), "nothing changed");

            Assert.IsNotNull(BaseConstruction.TryConstructFlak(c));
            Assert.IsTrue(set.SyncBuildings(b));
            Assert.AreEqual(3, Count(AdaptiveKind.Flak));

            Grant(ResourceType.Gold, 100000);
            AdaptiveObject[] before = b.Objects.Where(o => o.Kind == AdaptiveKind.Flak).ToArray();
            FlakUpgradeResult upgrade = BaseConstruction.TryUpgradeFlaks(c);
            Assert.IsTrue(set.SyncBuildings(b), "upgrade: " + upgrade);
            AdaptiveObject[] after = b.Objects.Where(o => o.Kind == AdaptiveKind.Flak).ToArray();
            Assert.AreEqual(3, after.Length);
            Assert.IsEmpty(after.Intersect(before), "upgraded Flaks are new models and are measured again");
            Assert.IsTrue(after.All(o => o.Root != null && o.Root.GetComponent<BuildingInstance>().BuildingLevel == 2));

            Assert.IsTrue(BaseConstruction.TryDemolishFlak(c));
            Assert.IsTrue(set.SyncBuildings(b));
            Assert.AreEqual(2, Count(AdaptiveKind.Flak));
            Assert.AreEqual(4, set.ObjectCount);

            set.RemoveBase(b);
            Assert.AreEqual(0, set.ObjectCount);
            Assert.IsFalse(set.TryGet(c, out AdaptiveBase _));
        }

        [Test]
        public void MeasuredSphere_ContainsTheModel_AtAnyBaseRotation()
        {
            var diameters = new List<float>();
            foreach (float yaw in new[] { 0f, 30f, 45f, 211f })
            {
                var set = new AdaptiveObjectSet();
                foreach (AdaptiveObject o in set.AddBase(NewBase("Tank", yaw)).Objects)
                {
                    if (o.Kind == AdaptiveKind.Base) diameters.Add(o.Diameter);
                    foreach (MeshRenderer r in o.Root.GetComponentsInChildren<MeshRenderer>())
                    {
                        if (r.sharedMaterial == null || (o.Kind == AdaptiveKind.Base && EnemyBaseConcealment.IsInfrastructure(r.transform, o.Root))) continue;
                        Bounds lb = r.localBounds;
                        for (int i = 0; i < 8; i++)
                        {
                            Vector3 corner = r.transform.TransformPoint(lb.center + Vector3.Scale(lb.extents, new Vector3((i & 1) * 2 - 1, (i >> 1 & 1) * 2 - 1, (i >> 2 & 1) * 2 - 1)));
                            Assert.LessOrEqual(Vector3.Distance(corner, o.Centre), o.Diameter * 0.5f + 0.01f, $"{o.Name} / {r.name} at {yaw}");
                        }
                    }
                }
            }

            Assert.Less(diameters.Max() - diameters.Min(), 0.01f, "the size does not depend on how the base is turned");
        }

        [Test]
        public void Zoom_WalksThroughTheTiers_InBothScenesCameras()
        {
            BaseController c = NewBase("Tank");
            var set = new AdaptiveObjectSet();
            AdaptiveBase b = set.AddBase(c);
            foreach (bool ortho in new[] { true, false })
            {
                var last = new Dictionary<AdaptiveObject, RenderTier>();
                foreach (float zoom in ortho ? new[] { 10f, 30f, 60f, 150f, 300f, 700f } : new[] { 10f, 28f, 60f, 150f, 400f, 1500f })
                {
                    AdaptiveCounts counts = Classify(set, GameCamera(ortho, zoom, c.transform.position));
                    Assert.AreEqual(4, counts.visible, $"whole base in view, ortho {ortho}, zoom {zoom}");
                    foreach (AdaptiveObject o in b.Objects)
                    {
                        if (last.TryGetValue(o, out RenderTier t)) Assert.GreaterOrEqual(o.Tier, t, $"{o.Name}: zooming out never adds detail");
                        last[o] = o.Tier;
                    }

                    if (zoom == 10f) Assert.AreEqual(RenderTier.Lod0, last[b.Objects[0]], "the base fills the view at maximum zoom");
                }

                Assert.IsTrue(last.Values.All(t => t == RenderTier.Lod3), $"everything is a stand-in at the widest view, ortho {ortho}");
            }
        }

        [Test]
        public void TurningTheCameraOrATroop_DoesNotChangeTheTier()
        {
            GroundUnit u = NewTroop(Vector3.zero);
            var set = new AdaptiveObjectSet();
            set.SyncTroops(UnitRegistry.All);
            AdaptiveObject o = set.Troops.Single();
            Camera cam = GameCamera(false, 28f, o.Centre);
            Classify(set, cam);
            float pixels = o.Pixels;
            for (int yaw = 0; yaw < 360; yaw += 45)
            {
                cam.transform.rotation = Quaternion.Euler(30f, yaw, 0f);
                cam.transform.position = o.Root.TransformPoint(o.LocalBounds.center) - cam.transform.forward * 41f;
                Classify(set, cam);
                if (yaw == 0) pixels = o.Pixels;
                Assert.AreEqual(pixels, o.Pixels, pixels * 0.001f, "camera yaw " + yaw);
                u.transform.rotation = Quaternion.Euler(0f, -yaw, 0f);
            }
        }

        [Test]
        public void Troops_AreFollowedWhileTheyMove_AndDroppedWhenRemoved()
        {
            GroundUnit a = NewTroop(Vector3.zero), b = NewTroop(new Vector3(500f, 0f, 0f));
            var set = new AdaptiveObjectSet();
            set.SyncTroops(UnitRegistry.All);
            Assert.AreEqual(2, set.ObjectCount);
            Camera cam = GameCamera(true, 10f, Vector3.zero);
            AdaptiveCounts counts = Classify(set, cam);
            Assert.AreEqual(1, counts.visible);
            Assert.AreEqual(1, counts.outsideView);

            b.transform.position = new Vector3(2f, 0f, 0f);
            Assert.AreEqual(2, Classify(set, cam).visible, "moved into view");

            Assert.IsTrue(set.TryGet(a, out AdaptiveObject kept));
            b.Remove();
            set.SyncTroops(UnitRegistry.All);
            Assert.AreEqual(1, set.ObjectCount);
            Assert.IsTrue(set.TryGet(a, out AdaptiveObject same));
            Assert.AreSame(kept, same, "troops that stay keep their record");
            Assert.AreEqual(1, Classify(set, cam).visible);

            Object.DestroyImmediate(a.gameObject); // gone before the registry noticed
            Assert.AreEqual(0, Classify(set, cam).visible);
        }

        [Test]
        public void Priority_RaisesOneTier_ButNotTinyObjects()
        {
            GroundUnit u = NewTroop(Vector3.zero);
            var set = new AdaptiveObjectSet();
            set.SyncTroops(UnitRegistry.All);
            AdaptiveObject o = set.Troops.Single();
            foreach ((float pixels, RenderTier plain, RenderTier raised) in new[]
                     {
                         (200f, RenderTier.Lod0, RenderTier.Lod0), (60f, RenderTier.Lod1, RenderTier.Lod0), (20f, RenderTier.Lod2, RenderTier.Lod1),
                         (8f, RenderTier.Lod3, RenderTier.Lod2), (3f, RenderTier.Lod3, RenderTier.Lod3),
                     })
            {
                Camera cam = GameCamera(true, o.Diameter * Height / (2f * pixels), Vector3.zero);
                u.SetSelected(false);
                o.Visibility = AdaptiveVisibility.Unknown; // no memory of the last size
                Assert.AreEqual(0, Classify(set, cam).promoted);
                Assert.AreEqual(plain, o.Tier, pixels + " px");
                u.SetSelected(true, false);
                AdaptiveCounts c = Classify(set, cam);
                Assert.AreEqual(raised, o.Tier, pixels + " px, selected");
                Assert.AreEqual(plain, o.SizeTier);
                Assert.AreEqual(plain == raised ? 0 : 1, c.selected);
                Assert.AreEqual(plain == raised ? 0 : 1, c.promoted);
            }
        }

        [Test]
        public void Focus_FavoursTheScreenCentre()
        {
            s.focusSizeFactor = 1.25f;
            GroundUnit u = NewTroop(Vector3.zero);
            var set = new AdaptiveObjectSet();
            set.SyncTroops(UnitRegistry.All);
            AdaptiveObject o = set.Troops.Single();
            Camera cam = GameCamera(true, o.Diameter * Height / (2f * 105f), Vector3.zero); // 105 px: LOD 1 by size, LOD 0 in focus
            Classify(set, cam);
            Assert.IsTrue(o.InFocus);
            Assert.AreEqual(RenderTier.Lod0, o.Tier);
            Assert.AreEqual(105f, o.Pixels, 0.5f, "the reported size stays the real one");
            o.Visibility = AdaptiveVisibility.Unknown;
            cam.transform.position += cam.transform.right * (cam.orthographicSize * 0.8f);
            Classify(set, cam);
            Assert.IsFalse(o.InFocus);
            Assert.AreEqual(RenderTier.Lod1, o.Tier);
        }

        [Test]
        public void ConcealedAndRemovedObjects_AreCountedAsHidden_AndStayHidden()
        {
            BaseController c = NewBase("Tank");
            c.SetOwner(BaseController.NpcEnemyOwnerId);
            EnemyBaseConcealment hide = EnemyBaseConcealment.For(c);
            Assert.IsTrue(hide.IsConcealed);
            var set = new AdaptiveObjectSet();
            AdaptiveBase b = set.AddBase(c);
            Camera cam = GameCamera(true, 10f, c.transform.position);
            AdaptiveCounts counts = Classify(set, cam);
            Assert.AreEqual(1, counts.visible, "only the darkened base model");
            Assert.AreEqual(3, counts.hiddenByGame);
            Assert.IsTrue(hide.HiddenRenderers.All(r => r.forceRenderingOff), "still concealed");

            var source = new object();
            hide.SetRevealed(source, true);
            Assert.AreEqual(4, Classify(set, cam).visible, "revealed");

            FlakHealth flak = BaseCombatState.For(c).Flaks[0];
            flak.TakeDamage(1e9f, null);
            Assert.AreEqual(4, Classify(set, cam).visible, "the wreck is still drawn");
            for (int i = 0; i < 100; i++) FlakHealth.TickWrecks(0.1f);
            Assert.IsTrue(flak.WreckRemoved);
            counts = Classify(set, cam);
            Assert.AreEqual(3, counts.visible);
            Assert.AreEqual(1, counts.hiddenByGame);
            Assert.IsTrue(flak.GetComponentsInChildren<MeshRenderer>().All(r => !r.enabled), "still removed");
        }

        // ---- observation only

        private static string SceneState()
        {
            var sb = new StringBuilder();
            var block = new MaterialPropertyBlock();
            foreach (Transform t in Object.FindObjectsByType<Transform>(FindObjectsInactive.Include).OrderBy(x => x.GetEntityId().GetHashCode()))
            {
                sb.Append(t.name).Append(t.gameObject.activeSelf).Append(t.gameObject.layer).Append(t.localPosition.ToString("R")).Append(t.localRotation.ToString("R")).Append(t.localScale.ToString("R"));
                foreach (Component c in t.GetComponents<Component>())
                {
                    sb.Append('|').Append(c.GetType().Name);
                    if (c is Collider col) sb.Append(col.enabled).Append(col.bounds);
                    if (c is MeshFilter f) sb.Append(f.sharedMesh != null ? f.sharedMesh.GetEntityId().ToString() : "-");
                    if (!(c is Renderer r)) continue;
                    r.GetPropertyBlock(block);
                    sb.Append(r.enabled).Append(r.forceRenderingOff).Append(r.shadowCastingMode).Append(r.receiveShadows).Append(r.renderingLayerMask)
                        .Append(r.HasPropertyBlock()).Append(block.GetColor("_BaseColor")).Append(r.localBounds);
                    foreach (Material m in r.sharedMaterials) sb.Append(m != null ? m.GetEntityId().ToString() : "-");
                }

                sb.Append('\n');
            }

            return sb.ToString();
        }

        [Test]
        public void RegistrationAndClassification_ChangeNothingInTheScene()
        {
            BaseController own = NewBase("Tank"), enemy = NewBase("Air", 40f, new Vector3(20f, 0f, 0f));
            enemy.SetOwner(BaseController.NpcEnemyOwnerId);
            EnemyBaseConcealment.For(enemy);
            BaseCombatState.For(enemy).Flaks[0].TakeDamage(1e9f, null);
            NewTroop(new Vector3(8f, 0f, 0f)).SetSelected(true);
            Camera near = GameCamera(true, 12f, Vector3.zero), far = GameCamera(true, 700f, Vector3.zero), explorer = GameCamera(false, 60f, Vector3.zero);
            string before = SceneState();

            var set = new AdaptiveObjectSet();
            set.AddBase(own);
            set.AddBase(enemy);
            set.SyncTroops(UnitRegistry.All);
            foreach (Camera cam in new[] { near, far, explorer, near }) Classify(set, cam);

            Assert.AreEqual(before, SceneState());
        }

        [Test]
        public void Classification_AllocatesNothing()
        {
            BaseController c = NewBase("Tank");
            NewTroop(Vector3.zero);
            var set = new AdaptiveObjectSet();
            AdaptiveBase b = set.AddBase(c);
            set.SyncTroops(UnitRegistry.All);
            Camera cam = GameCamera(false, 28f, Vector3.zero);
            var counts = new AdaptiveCounts();
            void Pass()
            {
                AdaptiveView v = AdaptiveView.Capture(cam, planes);
                counts.Clear();
                set.SyncBuildings(b);
                set.Classify(b, v, s, counts);
                set.ClassifyTroop(set.Troops[0], v, s, counts);
            }

            Pass();
            Assert.That(() => { Pass(); }, Is.Not.AllocatingGCMemory());
        }
    }
}
