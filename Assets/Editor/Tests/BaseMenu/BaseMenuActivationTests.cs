using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Ironveil.BaseMenu.Tests
{
    /// <summary>
    /// Refinement phase 2 (2026-12-02): the base menu activates only over the central base area (central building slots +
    /// the entrance), never over Flak positions, wall installations, Repair Cranes, the outer walls or the terrain around
    /// the base. All nine foundations, rotated like generated bases, picked with real camera rays at the World Explorer
    /// pitch from several directions; nearby bases never take each other's menus; the wider whole-base volume only keeps
    /// an already open menu open; a moving camera never starts opening a menu.
    /// </summary>
    public class BaseMenuActivationTests
    {
        private static readonly string[] Foundations =
            { "Tank", "Naval", "Rail", "Heli", "Heli Naval", "Heli Rail", "Air", "Air Naval", "Air Rail" };

        private readonly List<Object> _created = new List<Object>();
        private BaseHoverController _hover;
        private Camera _camera;
        private int _next;

        [SetUp]
        public void SetUp()
        {
            var host = new GameObject("Activation Test Host");
            _created.Add(host);
            _hover = host.AddComponent<BaseHoverController>();
            _hover.DebugLogging = false;
            _hover.EnsureInitialized();
            var cam = new GameObject("Activation Test Camera");
            _created.Add(cam);
            _camera = cam.AddComponent<Camera>();
            _camera.fieldOfView = 38f;
            _camera.pixelRect = new Rect(0, 0, 1600, 900);
            _next = 0;
        }

        [TearDown]
        public void TearDown()
        {
            foreach (Object o in _created) if (o != null) Object.DestroyImmediate(o);
            _created.Clear();
        }

        private BaseInteractionTarget NewBase(string type, Vector3 position, float yaw)
        {
            GameObject root = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>($"Assets/Prefabs/BaseFoundations/{type} Foundation.prefab"));
            _created.Add(root);
            root.transform.SetPositionAndRotation(position, Quaternion.Euler(0f, yaw, 0f));
            root.transform.localScale = Vector3.one * 6.5f;
            BaseController c = root.AddComponent<BaseController>();
            c.InitializeIdentity("ACT_" + type.Replace(" ", "_") + "_" + _next++, type + " Base");
            BaseInteractionTarget t = root.AddComponent<BaseInteractionTarget>();
            Assert.IsTrue(t.Bind(c, null), "registered");
            return t;
        }

        private static Vector3 World(BaseInteractionTarget t, float x, float z, float y = 0.02f) => t.transform.TransformPoint(new Vector3(x, y, z));

        /// <summary>Ray from a World Explorer-like camera (pitch 30, given azimuth) through <paramref name="target"/>.</summary>
        private static Ray CameraRay(Vector3 target, float azimuth, float pitch = 30f, float distance = 40f)
        {
            Quaternion rot = Quaternion.Euler(pitch, azimuth, 0f);
            Vector3 origin = target - rot * Vector3.forward * distance;
            return new Ray(origin, (target - origin).normalized);
        }

        private static readonly float[] Azimuths = { 0f, 90f, 180f, 270f, 45f, 225f };

        private BaseInteractionTarget PickAt(Vector3 world, float azimuth) => _hover.Pick(CameraRay(world, azimuth), out _);

        // ------------------------------------------------------------ region geometry

        [Test]
        public void EveryVariant_HasACentralRegion_CoveringBuildingsAndTheEntrance_ButNoPerimeterSlot()
        {
            foreach (string type in Foundations)
            {
                BaseInteractionTarget t = NewBase(type, new Vector3(6000f + 200f * _next, 0f, 3000f), 37f * _next);
                Assert.IsTrue(t.HasActivationRegion, type);
                Assert.AreEqual(2, t.ActivationPolygons.Count, type + ": central hull + entrance strip");
                BaseFoundation f = t.GetComponent<BaseFoundation>();
                BuildingSlot[] slots = t.GetComponentsInChildren<BuildingSlot>(true);

                foreach (BuildingSlot s in slots)
                {
                    Vector3 local = t.transform.InverseTransformPoint(s.transform.position);
                    var xz = new Vector2(local.x, local.z);
                    if (BaseInteractionTarget.IsCentralSlot(s))
                    {
                        Assert.IsTrue(t.ActivationRegionContains(xz), $"{type}: central building {s.SlotId} activates the menu");
                        continue;
                    }

                    Assert.IsFalse(t.ActivationRegionContains(xz), $"{type}: {s.SlotId} at {xz} must NOT activate the menu");
                    if (!s.Accepts(BuildingType.Flak) && !s.Accepts(BuildingType.RepairCrane)) continue;
                    // The whole footprint of every Flak / crane position stays outside.
                    Quaternion rel = Quaternion.Inverse(t.transform.rotation) * s.transform.rotation;
                    for (int k = 0; k < 4; k++)
                    {
                        Vector3 c = local + rel * new Vector3(((k & 1) == 0 ? -0.5f : 0.5f) * s.ReservedFootprint.x, 0f, ((k & 2) == 0 ? -0.5f : 0.5f) * s.ReservedFootprint.y);
                        Assert.IsFalse(t.ActivationRegionContains(new Vector2(c.x, c.z)), $"{type}: corner of {s.SlotId} inside the activation region");
                    }
                }

                FlakArcLayout.Parameters p = f.FlakLayout;
                Assert.IsTrue(t.ActivationRegionContains(new Vector2(p.centre.x, p.frontLimitZ - 0.02f)), type + ": the entrance");
                Assert.IsTrue(t.ActivationRegionContains(new Vector2(p.centre.x, 0.35f)), type + ": just behind the entrance");
                Assert.IsTrue(t.ActivationRegionContains(Vector2.zero), type + ": base centre");

                // Outer walls and terrain around the base.
                Vector3 c0 = f.ReservedFootprintCenter, size = f.ReservedFootprintSize;
                foreach (Vector2 outside in new[]
                         {
                             new Vector2(c0.x + size.x * 0.5f, c0.z), new Vector2(c0.x - size.x * 0.5f, c0.z),
                             new Vector2(c0.x, c0.z - size.z * 0.5f), new Vector2(c0.x + size.x * 0.5f, c0.z + size.z * 0.5f),
                             new Vector2(0.75f, 0f), new Vector2(-0.75f, 0.3f), new Vector2(0f, -0.75f), new Vector2(0f, 1.2f),
                         })
                    Assert.IsFalse(t.ActivationRegionContains(outside), $"{type}: wall / terrain point {outside} must not activate");
            }
        }

        // ------------------------------------------------------------ real rays

        [Test]
        public void CameraRays_OverFlaksCranesAndWalls_DoNotPickTheBase_CentreAndEntranceDo()
        {
            foreach (string type in Foundations)
            {
                BaseInteractionTarget t = NewBase(type, new Vector3(9000f + 200f * _next, 0f, -3000f), 113f * _next);
                BaseFoundation f = t.GetComponent<BaseFoundation>();
                foreach (float az in Azimuths)
                {
                    Assert.AreSame(t, PickAt(World(t, 0f, 0f, 0.05f), az), $"{type} az {az}: base centre");
                    Assert.AreSame(t, PickAt(World(t, f.FlakLayout.centre.x, f.FlakLayout.frontLimitZ - 0.03f), az), $"{type} az {az}: entrance");
                }

                foreach (BuildingSlot s in t.GetComponentsInChildren<BuildingSlot>(true))
                {
                    if (!s.Accepts(BuildingType.Flak) && !s.Accepts(BuildingType.RepairCrane)) continue;
                    // Approaching the perimeter: the camera looks at the slot from outside the base, toward the base (straight
                    // in and up to 45 degrees either side). Aim at the top of a model standing there (~0.04 base units).
                    Vector3 top = s.transform.position + Vector3.up * (0.04f * t.transform.lossyScale.y);
                    Vector3 inward = t.transform.position - s.transform.position; inward.y = 0f; inward.Normalize();
                    float inwardAz = Mathf.Atan2(inward.x, inward.z) * Mathf.Rad2Deg;
                    foreach (float az in new[] { inwardAz, inwardAz + 45f, inwardAz - 45f, inwardAz + 25f, inwardAz - 25f })
                        Assert.IsNull(_hover.Pick(CameraRay(top, az), out _), $"{type} az {az:0}: {s.SlotId} must not open the menu");
                }

                foreach (float az in Azimuths)
                {
                    Vector3 side = World(t, f.ReservedFootprintCenter.x + f.ReservedFootprintSize.x * 0.5f + 0.02f, 0f);
                    float sideAz = Mathf.Atan2(-(side - t.transform.position).x, -(side - t.transform.position).z) * Mathf.Rad2Deg;
                    Assert.IsNull(PickAt(side, sideAz + az * 0.25f - 22f), $"{type}: terrain beside the wall");
                }
            }
        }

        [Test]
        public void NearbyBases_NeverActivateEachOther()
        {
            // Two bases closer than any generated pair (1.15 base widths between centres).
            BaseInteractionTarget a = NewBase("Tank", new Vector3(12000f, 0f, 0f), 90f);
            BaseInteractionTarget b = NewBase("Heli", new Vector3(12000f + 1.15f * 6.5f, 0f, 0f), 270f);
            // Cameras on A's side or looking across both (never from behind B, where B's own buildings really cover A's Flaks).
            foreach (float az in new[] { 0f, 45f, 90f, 135f, 180f })
            {
                Assert.AreSame(a, PickAt(World(a, 0f, 0f), az), "A's centre picks A, az " + az);
                Assert.AreSame(b, PickAt(World(b, 0f, 0f), az), "B's centre picks B, az " + az);
                foreach (BuildingSlot s in a.GetComponentsInChildren<BuildingSlot>(true).Where(s => s.Accepts(BuildingType.Flak)))
                {
                    BaseInteractionTarget hit = _hover.Pick(CameraRay(s.transform.position + Vector3.up * 0.25f, az), out _);
                    Assert.AreNotSame(b, hit, $"A's {s.SlotId} must never open B's menu (az {az})");
                }
            }
        }

        [Test]
        public void WholeBaseVolume_OnlyKeepsAnOpenMenuOpen()
        {
            BaseInteractionTarget t = NewBase("Tank", new Vector3(15000f, 0f, 0f), 0f);
            BuildingSlot flak = t.GetComponentsInChildren<BuildingSlot>(true).First(s => s.SlotId == "Flak_R1_07");
            Vector3 flakTop = flak.transform.position + Vector3.up * 0.2f;

            _camera.transform.SetPositionAndRotation(flakTop - Quaternion.Euler(60f, 0f, 0f) * Vector3.forward * 30f, Quaternion.Euler(60f, 0f, 0f));
            Vector2 screen = _camera.WorldToScreenPoint(flakTop);
            _hover.ProcessPointer(_camera, screen, false);
            Assert.IsNull(_hover.CurrentTarget, "the Flak does not activate the menu");
            Assert.IsTrue(_hover.IsPointerOverFootprint(t), "but it is part of the base for keeping an open menu open");
            Assert.IsTrue(t.IntersectRayFootprint(_camera.ScreenPointToRay(screen), out _));
        }

        [Test]
        public void CameraMovement_IsReported_SoTheMenuNeverOpensWhileTheViewMoves()
        {
            BaseInteractionTarget t = NewBase("Tank", new Vector3(18000f, 0f, 0f), 0f);
            Vector3 centre = World(t, 0f, 0f);
            _camera.transform.SetPositionAndRotation(centre - Quaternion.Euler(50f, 0f, 0f) * Vector3.forward * 30f, Quaternion.Euler(50f, 0f, 0f));
            Vector2 screen = _camera.WorldToScreenPoint(centre);
            _hover.ProcessPointer(_camera, screen, false);
            Assert.AreSame(t, _hover.CurrentTarget);
            Assert.IsFalse(_hover.ViewMovedThisFrame, "first frame: no movement");
            _hover.ProcessPointer(_camera, screen, false);
            Assert.IsFalse(_hover.ViewMovedThisFrame, "still camera");
            _camera.transform.position += Vector3.right * 0.3f; // keyboard pan under a still cursor
            _hover.ProcessPointer(_camera, screen, false);
            Assert.IsTrue(_hover.ViewMovedThisFrame, "the camera moved under the pointer");
            _hover.ProcessPointer(_camera, screen, false);
            Assert.IsFalse(_hover.ViewMovedThisFrame, "stopped");
        }

        [Test]
        public void HullAndPrism_PureGeometry()
        {
            Vector2[] hull = BaseInteractionTarget.ConvexHull(new List<Vector2>
                { new Vector2(0, 0), new Vector2(1, 0), new Vector2(1, 1), new Vector2(0, 1), new Vector2(0.5f, 0.5f) });
            Assert.AreEqual(4, hull.Length, "interior point dropped");
            Assert.IsTrue(BaseInteractionTarget.ConvexContains(hull, new Vector2(0.5f, 0.2f)));
            Assert.IsFalse(BaseInteractionTarget.ConvexContains(hull, new Vector2(1.2f, 0.5f)));
            Assert.IsTrue(BaseInteractionTarget.RayEntersPrism(new Vector3(0.5f, 5f, 0.5f), Vector3.down, hull, 0f, 1f, out float t1));
            Assert.AreEqual(4f, t1, 1e-4f, "enters through the top");
            Assert.IsFalse(BaseInteractionTarget.RayEntersPrism(new Vector3(2f, 5f, 0.5f), Vector3.down, hull, 0f, 1f, out _));
            Assert.IsTrue(BaseInteractionTarget.RayEntersPrism(new Vector3(-3f, 0.5f, 0.5f), Vector3.right, hull, 0f, 1f, out float t2));
            Assert.AreEqual(3f, t2, 1e-4f, "enters through the side");
        }
    }
}
