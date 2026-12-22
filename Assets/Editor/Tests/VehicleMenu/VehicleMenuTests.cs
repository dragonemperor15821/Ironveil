using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Ironveil.VehicleMenu.Tests
{
    /// <summary>
    /// Vehicle menu phase 1: real Air foundations, real camera rays and synthetic pointer input. The menu opens only from
    /// the hangar buildings, stays over hangar or menu, closes outside both, switches directly and never takes over a base
    /// it should not.
    /// </summary>
    public class VehicleMenuTests
    {
        private static readonly string[] AirTypes = { "Air", "Air Naval", "Air Rail" };
        private static readonly string[] OtherTypes = { "Tank", "Naval", "Rail", "Heli", "Heli Naval", "Heli Rail" };
        private static readonly Vector2 Screen = new Vector2(1600, 900);

        private readonly List<Object> created = new List<Object>();
        private VehicleMenuConfig config;
        private VehicleMenuController menu;
        private BaseHoverController baseHover;
        private Camera cam;
        private int next;

        [SetUp]
        public void SetUp()
        {
            BaseRegistry.Clear();
            config = Resources.Load<VehicleMenuConfig>(VehicleMenuConfig.ResourcePath);
            Assert.IsNotNull(config, "menu config");
            baseHover = New<BaseHoverController>("Hover");
            baseHover.DebugLogging = false;
            menu = New<VehicleMenuController>("Vehicle Menu Test");
            menu.Initialize(config, baseHover);
            menu.View.ScreenSizeOverride = Screen;
            cam = New<Camera>("Camera");
            cam.fieldOfView = 38f;
            cam.farClipPlane = 1000f;
            cam.pixelRect = new Rect(Vector2.zero, Screen);
            next = 0;
        }

        [TearDown]
        public void TearDown()
        {
            menu.Shutdown(); // edit mode does not call OnDisable
            Object.DestroyImmediate(menu.gameObject);
            foreach (Object o in created) if (o != null) Object.DestroyImmediate(o);
            created.Clear();
            BaseRegistry.Clear();
        }

        private T New<T>(string name) where T : Component
        {
            var go = new GameObject(name);
            created.Add(go);
            return go.AddComponent<T>();
        }

        private BaseInteractionTarget NewBase(string type, Vector3 position, float yaw, string owner = BaseController.PlayerOwnerId)
        {
            var root = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>($"Assets/Prefabs/BaseFoundations/{type} Foundation.prefab"));
            created.Add(root);
            root.transform.SetPositionAndRotation(position, Quaternion.Euler(0f, yaw, 0f));
            root.transform.localScale = Vector3.one * 6.5f;
            BaseController c = root.AddComponent<BaseController>();
            c.InitializeIdentity("VM_" + next++, type + " Base");
            c.AssignGeneratedOwner(owner);
            BaseInteractionTarget t = root.AddComponent<BaseInteractionTarget>();
            Assert.IsTrue(t.Bind(c, null));
            Physics.SyncTransforms();
            return t;
        }

        private VehicleFacility[] Hangars(BaseInteractionTarget b) => menu.Facilities.Where(f => f != null && f.Target == b).OrderBy(f => f.Index).ToArray();

        private static Vector3 Roof(VehicleFacility f)
        {
            Bounds b = f.Collider.sharedMesh.bounds;
            Vector3 c = f.transform.TransformPoint(b.center);
            return c;
        }

        private void Look(Vector3 target, float azimuth, float pitch = 45f, float distance = 25f)
        {
            Quaternion r = Quaternion.Euler(pitch, azimuth, 0f);
            cam.transform.SetPositionAndRotation(target - r * Vector3.forward * distance, r);
            Tick(new Vector2(-10, -10), 10f); // the view has moved: settle with the pointer off screen
        }

        private void Tick(Vector2 position, float dt = 0.02f, bool pressed = false, bool overUI = false) =>
            menu.Tick(dt, cam, new VehicleMenuController.Pointer { valid = true, position = position, pressed = pressed, overUI = overUI });

        private Vector2 At(Vector3 world) => cam.WorldToScreenPoint(world);

        private float InwardAzimuth(BaseInteractionTarget b) => b.transform.eulerAngles.y + 218f; // from the base centre toward the hangars

        // ---------------------------------------------------------------- assets

        [Test]
        public void Artwork_IsTheSuppliedImage_FullSize_AndEveryCategoryHasIt()
        {
            foreach (VehicleMenuCategory c in System.Enum.GetValues(typeof(VehicleMenuCategory)))
            {
                Sprite s = config.ArtworkFor(c);
                Assert.IsNotNull(s, c.ToString());
                Assert.AreEqual(new Vector2(1651, 953), s.rect.size);
                Assert.AreEqual(1651, s.texture.width, "not downscaled by the importer");
                Assert.AreEqual(953, s.texture.height);
            }

            Assert.IsTrue(menu.View.Image.preserveAspect);
            // Phase 2 (2026-12-20): the slots now hold the aircraft. The artwork itself stays the supplied image; only the
            // aircraft content lies on it, hidden while no aircraft hangar is shown.
            Assert.AreEqual(1, menu.View.Image.transform.childCount, "only the aircraft content");
            Assert.IsFalse(menu.View.Image.transform.GetChild(0).gameObject.activeSelf, "hidden while closed");
        }

        [Test]
        public void OnlyAirBases_GetHangars_ThreeEach_AsTriggersInsideTheModel()
        {
            foreach (string type in AirTypes)
            {
                VehicleFacility[] h = Hangars(NewBase(type, new Vector3(500f * next, 0f, 0f), 40f * next));
                Assert.AreEqual(3, h.Length, type);
                foreach (VehicleFacility f in h)
                {
                    Assert.AreEqual(VehicleMenuCategory.Aircraft, f.Category);
                    Assert.IsTrue(f.Collider.isTrigger && f.Collider.convex);
                    Assert.Less(f.Collider.bounds.size.x, 0.2f * 6.5f, "a building, not a base-sized volume");
                    Assert.Less(f.Collider.bounds.size.z, 0.2f * 6.5f);
                }
            }

            foreach (string type in OtherTypes) Assert.IsEmpty(Hangars(NewBase(type, new Vector3(500f * next, 0f, 0f), 0f)), type);
        }

        [Test]
        public void Registration_IsIdempotent()
        {
            BaseInteractionTarget b = NewBase("Air", Vector3.zero, 0f);
            b.gameObject.SetActive(false);
            b.gameObject.SetActive(true);
            BaseRegistry.Unregister(b);
            BaseRegistry.Register(b);
            Assert.AreEqual(3, Hangars(b).Length);
        }

        // ---------------------------------------------------------------- strict hover

        [Test]
        public void HangarOpens_EverythingElseOnTheBaseDoesNot()
        {
            foreach (string type in AirTypes)
            {
                BaseInteractionTarget b = NewBase(type, new Vector3(500f * next, 0f, 0f), 73f * next);
                foreach (VehicleFacility f in Hangars(b))
                {
                    Look(Roof(f), InwardAzimuth(b));
                    Tick(At(Roof(f)));
                    Assert.AreSame(f, menu.Current, $"{type} hangar {f.Index}");
                    Assert.IsTrue(menu.View.IsShown);
                }

                Look(b.transform.position, InwardAzimuth(b), 60f, 40f);
                foreach (BuildingSlot s in b.GetComponentsInChildren<BuildingSlot>(true))
                {
                    Tick(At(s.transform.position + Vector3.up * 0.1f));
                    Assert.IsNull(menu.Hovered, $"{type}: {s.SlotId}");
                    Assert.IsFalse(menu.IsOpen, $"{type}: {s.SlotId}");
                }

                foreach (Vector3 local in new[] { new Vector3(0, 0, 0), new Vector3(-0.28f, 0.01f, -0.1f), new Vector3(0.9f, 0f, 0f), new Vector3(-0.6f, 0f, -0.6f) })
                {
                    Tick(At(b.transform.TransformPoint(local)));
                    Assert.IsFalse(menu.IsOpen, $"{type}: ground at {local}");
                }
            }
        }

        /// <summary>
        /// Pixel sweep over the whole base: the menu responds exactly where the first visible triangle of the model is a
        /// hangar triangle (found here with Unity's own collider on the full model, independent of the game's test).
        /// </summary>
        [Test]
        public void PixelSweep_MatchesTheVisibleHangarSurface()
        {
            BaseInteractionTarget b = NewBase("Air", Vector3.zero, 30f);
            VehicleFacility[] hangars = Hangars(b);
            Mesh surface = config.models[0].surface;
            var probe = new GameObject("Full model");
            created.Add(probe);
            probe.transform.SetParent(hangars[0].transform.parent, false);
            var full = probe.AddComponent<MeshCollider>();
            full.sharedMesh = surface;
            Physics.SyncTransforms();
            int hangarTriangles = Enumerable.Range(0, 3).Sum(i => (int)surface.GetIndexCount(i) / 3);
            int onHangar = 0, differences = 0;
            foreach (float azimuth in new[] { 0f, 60f, 120f, 180f, 240f, 300f })
            foreach (float pitch in new[] { 30f, 60f })
            {
                Look(Roof(hangars[1]), azimuth, pitch, 7f);
                for (int x = 4; x < Screen.x; x += 10)
                for (int y = 4; y < Screen.y; y += 10)
                {
                    Ray ray = cam.ScreenPointToRay(new Vector3(x, y));
                    bool expected = full.Raycast(ray, out RaycastHit hit, 100f) && hit.triangleIndex < hangarTriangles;
                    bool actual = hangars.Any(h => h.Raycast(ray, 100f, out _));
                    if (expected) onHangar++;
                    if (expected != actual) differences++;
                }
            }

            Debug.Log($"[VehicleMenu] sweep: {onHangar} hangar pixels, {differences} differences");
            Assert.Greater(onHangar, 500);
            Assert.LessOrEqual(differences, onHangar / 200, "only single edge pixels may differ");
        }

        [Test]
        public void JustOutsideTheHangar_DoesNotOpen()
        {
            BaseInteractionTarget b = NewBase("Air", Vector3.zero, 0f);
            foreach (VehicleFacility f in Hangars(b))
            {
                Look(Roof(f), InwardAzimuth(b), 89f, 20f);
                Assert.IsTrue(f.TryGetScreenRect(cam, out Rect r));
                foreach (Vector2 p in new[] { new Vector2(r.xMin - 3, r.center.y), new Vector2(r.xMax + 3, r.center.y), new Vector2(r.center.x, r.yMin - 3), new Vector2(r.center.x, r.yMax + 3) })
                {
                    Tick(p);
                    Assert.IsNull(menu.Hovered, $"hangar {f.Index}, 3 px outside");
                }
            }
        }

        [Test]
        public void AnythingInFront_Blocks()
        {
            BaseInteractionTarget b = NewBase("Air", Vector3.zero, 0f);
            VehicleFacility f = Hangars(b)[1];
            Look(Roof(f), InwardAzimuth(b));
            Vector2 p = At(Roof(f));

            GameObject building = GameObject.CreatePrimitive(PrimitiveType.Cube); // a building has a renderer and no collider
            created.Add(building);
            Object.DestroyImmediate(building.GetComponent<Collider>());
            building.transform.SetParent(b.transform, true);
            building.transform.position = Vector3.Lerp(cam.transform.position, Roof(f), 0.8f);
            Tick(p);
            Assert.IsFalse(menu.IsOpen, "behind a building");
            Object.DestroyImmediate(building);

            GameObject ground = GameObject.CreatePrimitive(PrimitiveType.Cube); // terrain: a solid collider
            created.Add(ground);
            ground.transform.position = Vector3.Lerp(cam.transform.position, Roof(f), 0.8f);
            Physics.SyncTransforms();
            Tick(p);
            Assert.IsFalse(menu.IsOpen, "behind terrain");
            Object.DestroyImmediate(ground);

            Look(Roof(f), InwardAzimuth(b) + 180f, 8f); // from outside, low: the base wall is in front
            Tick(At(Roof(f)));
            Assert.IsFalse(menu.IsOpen, "behind the base wall");

            Look(Roof(f), InwardAzimuth(b));
            Tick(p);
            Assert.IsTrue(menu.IsOpen, "clear again");
        }

        // ---------------------------------------------------------------- lifecycle

        [Test]
        public void StaysFromHangarToMenu_ClosesOutsideBoth_WithoutFlicker()
        {
            BaseInteractionTarget b = NewBase("Air", Vector3.zero, 0f);
            VehicleFacility f = Hangars(b)[0];
            Look(Roof(f), InwardAzimuth(b));
            Assert.IsFalse(menu.View.IsShown, "starts hidden");
            Vector2 from = At(Roof(f));
            Tick(from);
            Assert.IsTrue(menu.View.IsShown);
            Vector2 to = menu.View.ScreenRect.center;
            for (int i = 0; i <= 30; i++)
            {
                Tick(Vector2.Lerp(from, to, i / 30f));
                Assert.IsTrue(menu.View.IsShown, "step " + i);
                Assert.AreSame(f, menu.Current);
            }

            for (int i = 0; i < 200; i++) Tick(to, 0.1f, overUI: true);
            Assert.IsTrue(menu.View.IsShown, "resting on the menu");
            for (int i = 0; i < 50; i++)
            {
                Tick(from);
                Assert.IsTrue(menu.View.IsShown, "resting on the hangar");
            }

            Tick(new Vector2(5, 5));
            Tick(new Vector2(5, 5), 0.2f);
            Assert.IsFalse(menu.View.IsShown, "outside both");
            Assert.IsFalse(menu.IsOpen);
        }

        [Test]
        public void SwitchesDirectlyBetweenHangars()
        {
            BaseInteractionTarget b = NewBase("Air", Vector3.zero, 0f);
            VehicleFacility[] h = Hangars(b);
            Look(b.transform.position, InwardAzimuth(b), 60f, 25f);
            for (int round = 0; round < 3; round++)
                foreach (VehicleFacility f in h)
                {
                    Vector2 p = At(Roof(f));
                    if (menu.View.IsShown && menu.View.ScreenRect.Contains(p)) { menu.Close(); } // that hangar is under the open menu
                    Tick(p);
                    Assert.AreSame(f, menu.Current);
                    Assert.IsTrue(menu.View.IsShown, "shown in the frame of the switch");
                }
        }

        [Test]
        public void EnemyNeutralLostDisabledAndDestroyedHangars_AreSafe()
        {
            foreach (string owner in new[] { BaseController.NpcEnemyOwnerId, BaseController.NeutralOwnerId })
            {
                BaseInteractionTarget e = NewBase("Air", new Vector3(500f * next, 0f, 0f), 0f, owner);
                Look(Roof(Hangars(e)[0]), InwardAzimuth(e));
                Tick(At(Roof(Hangars(e)[0])));
                Assert.IsFalse(menu.IsOpen, owner);
                Assert.IsFalse(baseHover.ExternalBlock, "an enemy hangar changes nothing for the base menu");
                e.Context.Controller.SetOwner(BaseController.PlayerOwnerId);
                Tick(At(Roof(Hangars(e)[0])));
                Assert.IsTrue(menu.IsOpen, "captured");
                e.Context.Controller.SetOwner(BaseController.NpcEnemyOwnerId);
                Tick(At(Roof(Hangars(e)[0])), 0f);
                Assert.IsFalse(menu.View.IsShown, "lost: closes at once");
            }

            BaseInteractionTarget b = NewBase("Air", new Vector3(500f * next, 0f, 0f), 0f);
            VehicleFacility f = Hangars(b)[0];
            Look(Roof(f), InwardAzimuth(b));
            Vector2 p = At(Roof(f));
            Tick(p);
            Assert.IsTrue(menu.IsOpen);
            b.gameObject.SetActive(false);
            Tick(p, 0f);
            Assert.IsFalse(menu.View.IsShown, "disabled");
            b.gameObject.SetActive(true);
            Physics.SyncTransforms();
            Tick(p);
            Assert.IsTrue(menu.IsOpen, "enabled again");
            Object.DestroyImmediate(b.gameObject);
            Tick(p, 0f);
            Assert.IsFalse(menu.View.IsShown, "destroyed");
            Assert.IsFalse(menu.IsOpen);
        }

        [Test]
        public void DragsCameraMovesAndOtherUI_NeverOpen()
        {
            BaseInteractionTarget b = NewBase("Air", Vector3.zero, 0f);
            VehicleFacility f = Hangars(b)[0];
            Look(Roof(f), InwardAzimuth(b));
            Vector2 p = At(Roof(f));
            Tick(p, pressed: true);
            Assert.IsFalse(menu.IsOpen, "button held");
            Tick(p, overUI: true);
            Assert.IsFalse(menu.IsOpen, "over other UI");
            cam.transform.position += cam.transform.right * 0.05f;
            Tick(p);
            Assert.IsFalse(menu.IsOpen, "camera moving under the pointer");
            Tick(p);
            Assert.IsTrue(menu.IsOpen, "camera stopped");
        }

        [Test]
        public void MenuFollowsTheHangar_AndTheBaseMenuYieldsOnlyMeanwhile()
        {
            BaseInteractionTarget b = NewBase("Air", Vector3.zero, 0f);
            VehicleFacility f = Hangars(b)[0];
            Look(Roof(f), InwardAzimuth(b));
            Tick(At(Roof(f)));
            Assert.IsTrue(baseHover.ExternalBlock);
            for (int i = 0; i < 20; i++)
            {
                cam.transform.position += cam.transform.right * 0.1f;
                Tick(At(Roof(f)));
                Assert.IsTrue(f.TryGetScreenRect(cam, out Rect r));
                Rect s = menu.View.ScreenRect;
                Assert.IsTrue(Mathf.Abs(s.yMin - r.yMax) <= 1f || Mathf.Abs(s.yMax - r.yMin) <= 1f, "touches its hangar");
            }

            Tick(new Vector2(5, 5), 1f);
            Assert.IsFalse(baseHover.ExternalBlock);
        }

        [Test]
        public void Placement_StaysOnScreen_KeepsAspect_AtEveryResolution()
        {
            const float aspect = 1651f / 953f;
            foreach (Vector2 screen in new[] { new Vector2(960, 540), new Vector2(1280, 720), new Vector2(1280, 1024), new Vector2(1920, 1080), new Vector2(2560, 1080), new Vector2(3840, 2160), new Vector2(720, 1280) })
            {
                Vector2 size = BaseMenuView.ComputePanelSize(screen, aspect, config.screenHeightFraction, config.maxScreenFraction, config.minHeightPixels);
                Assert.AreEqual(aspect, size.x / size.y, 0.02f, screen.ToString());
                bool below = false;
                for (float x = -0.1f; x <= 1.1f; x += 0.1f)
                for (float y = -0.1f; y <= 1.1f; y += 0.1f)
                {
                    var hangar = new Rect(x * screen.x, y * screen.y, 0.08f * screen.x, 0.08f * screen.y);
                    Rect r = VehicleMenuView.Place(screen, hangar, size, config.screenMarginPixels, ref below);
                    Assert.IsTrue(r.xMin >= 0 && r.yMin >= 0 && r.xMax <= screen.x && r.yMax <= screen.y, $"{screen} {hangar}: {r}");
                    Assert.AreEqual(size, r.size);
                }
            }
        }
    }
}
