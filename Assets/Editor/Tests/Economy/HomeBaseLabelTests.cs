using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace Ironveil.Economy.Tests
{
    /// <summary>
    /// The HOME BASE label: 35% of the base's visible width, placed just beyond the base's far edge for the current
    /// camera so that on screen it never covers the base (walls, buildings, Flaks), for any camera yaw and RTS pitch,
    /// at any base position; colour, font, outline and text unchanged.
    /// </summary>
    public class HomeBaseLabelTests
    {
        private readonly List<Object> _created = new List<Object>();
        private ConstructionSettings _settings;

        [SetUp]
        public void SetUp()
        {
            _settings = Resources.Load<ConstructionSettings>(ConstructionSettings.ResourcePath);
            if (PlayerHomeBase.HasHomeBase) PlayerHomeBase.Release(PlayerHomeBase.Current);
        }

        [TearDown]
        public void TearDown()
        {
            if (PlayerHomeBase.HasHomeBase) PlayerHomeBase.Release(PlayerHomeBase.Current);
            foreach (Object o in _created) if (o != null) Object.DestroyImmediate(o);
            _created.Clear();
        }

        private BaseController NewHomeBase(Vector3 position)
        {
            GameObject root = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/BaseFoundations/Tank Foundation.prefab"));
            _created.Add(root);
            root.transform.position = position;
            root.transform.localScale = Vector3.one * 6.5f;
            BaseController c = root.AddComponent<BaseController>();
            c.InitializeIdentity(PlayerHomeBase.HomeBaseId, PlayerHomeBase.HomeBaseName);
            Assert.AreEqual(BaseConstruction.InitResult.Initialised, BaseConstruction.InitialiseBase(c, _settings, null, out string e), e);
            c.SetOwner(BaseController.PlayerOwnerId);
            Assert.IsTrue(PlayerHomeBase.TryDesignate(c, out string error), error);
            return c;
        }

        private static Bounds VisibleBounds(BaseController b)
        {
            Bounds bounds = default;
            bool any = false;
            foreach (Renderer r in b.GetComponentsInChildren<Renderer>(false))
            {
                if (!r.enabled || !(r is MeshRenderer || r is SkinnedMeshRenderer)) continue;
                if (any) bounds.Encapsulate(r.bounds); else { bounds = r.bounds; any = true; }
            }

            return bounds;
        }

        private Camera NewCamera(bool orthographic)
        {
            var go = new GameObject("Label Test Camera");
            _created.Add(go);
            Camera cam = go.AddComponent<Camera>();
            cam.orthographic = orthographic;
            cam.aspect = 16f / 9f;
            return cam;
        }

        [Test]
        public void Label_Is35PercentOfTheVisibleBaseWidth_IdentityUnchanged()
        {
            BaseController home = NewHomeBase(Vector3.zero);
            HomeBaseLabel label = home.GetComponentInChildren<HomeBaseLabel>(true);
            Bounds visible = VisibleBounds(home);
            float width = Mathf.Max(visible.size.x, visible.size.z);
            Assert.AreEqual(width, label.BaseWidth, width * 1e-4f, "measured from the visible geometry (Reserved Footprint marker ignored)");
            Assert.AreEqual(HomeBaseLabel.WidthFraction * width, label.RenderedTextWidth, width * 0.005f, "text width = 35% of the base width");
            Assert.AreEqual(0.35f, HomeBaseLabel.WidthFraction);

            Assert.AreEqual("HOME BASE", label.Text.text);
            Assert.AreEqual(new Color(1f, 0.82f, 0.25f, 1f), label.Text.color, "same yellow");
            Assert.AreEqual(96, label.Text.fontSize);
            Assert.AreEqual(FontStyle.Bold, label.Text.fontStyle);
            Assert.AreEqual("LegacyRuntime", label.Text.font.name);
            Outline outline = label.Text.GetComponent<Outline>();
            Assert.IsNotNull(outline, "same outline");
            Assert.AreEqual(new Color(0f, 0f, 0f, 0.85f), outline.effectColor);
            Assert.AreEqual(RenderMode.WorldSpace, label.Canvas.renderMode);
            Assert.AreEqual(0, label.GetComponentsInChildren<Renderer>(true).Length, "no Renderer: hover/selection bounds unchanged");
        }

        /// <summary>World positions of every vertex of the base's visible meshes (the real geometry, not boxes).</summary>
        private static List<Vector3> VisibleVertices(BaseController b)
        {
            var result = new List<Vector3>();
            foreach (MeshRenderer r in b.GetComponentsInChildren<MeshRenderer>(false))
            {
                if (!r.enabled) continue;
                MeshFilter mf = r.GetComponent<MeshFilter>();
                if (mf == null || mf.sharedMesh == null) continue;
                Matrix4x4 m = r.transform.localToWorldMatrix;
                foreach (Vector3 v in mf.sharedMesh.vertices) result.Add(m.MultiplyPoint3x4(v));
            }

            return result;
        }

        [Test]
        public void Label_StandsBeyondTheFarEdge_NeverCoversTheBase_AnyYawPitchPositionAndBaseRotation(
            [Values(false, true)] bool orthographic)
        {
            var positions = new[] { Vector3.zero, new Vector3(-415f, 11.5f, 212.6f), new Vector3(330.8f, 9.8f, -350.1f) };
            var baseYaws = new[] { 0f, 45f, 130f };
            for (int n = 0; n < positions.Length; n++)
            {
                if (PlayerHomeBase.HasHomeBase) PlayerHomeBase.Release(PlayerHomeBase.Current);
                BaseController home = NewHomeBase(positions[n]);
                home.transform.rotation = Quaternion.Euler(0f, baseYaws[n], 0f); // generated bases have random yaw
                HomeBaseLabel label = home.GetComponentInChildren<HomeBaseLabel>(true);
                label.MeasureBase();
                List<Vector3> vertices = VisibleVertices(home);
                Bounds b = VisibleBounds(home);
                Camera cam = NewCamera(orthographic);
                foreach (float pitch in new[] { 35f, 50f, 70f, 89.9f })
                {
                    foreach (float yaw in new[] { 0f, 45f, 90f, 160f, 270f })
                    {
                        string context = $"{(orthographic ? "ortho" : "persp")} base {positions[n]} yaw {baseYaws[n]} camera pitch {pitch} yaw {yaw}";
                        cam.transform.rotation = Quaternion.Euler(pitch, yaw, 0f);
                        float span = Mathf.Max(b.size.x, b.size.z) * 1.35f;
                        cam.orthographicSize = span * 0.5f;
                        cam.fieldOfView = 40f;
                        float distance = orthographic ? 400f : span * 0.5f / Mathf.Tan(20f * Mathf.Deg2Rad) + b.extents.magnitude;
                        cam.transform.position = b.center - cam.transform.forward * distance;
                        cam.farClipPlane = 5000f;
                        label.Place(cam);

                        // Bottom edge of the label strictly above every vertex of the base on screen.
                        float baseTop = float.MinValue;
                        foreach (Vector3 v in vertices) baseTop = Mathf.Max(baseTop, cam.WorldToViewportPoint(v).y);
                        Vector3 half = label.transform.right * (label.RenderedTextWidth * 0.5f);
                        float bottom = Mathf.Min(cam.WorldToViewportPoint(label.transform.position - half).y,
                                                 cam.WorldToViewportPoint(label.transform.position + half).y);
                        Assert.Greater(bottom, baseTop, context + ": label clear of the base on screen");
                        Assert.Less(bottom - baseTop, 0.12f, context + ": just beyond the far edge, not detached");
                        Assert.Greater(label.transform.position.y, b.max.y, context + ": above the highest point");
                        Vector3 toLabel = Vector3.ProjectOnPlane(label.transform.position - b.center, Vector3.up);
                        Assert.Greater(Vector3.Dot(toLabel, HomeBaseLabel.HorizontalViewDirection(cam)), 0f, context + ": on the far side");
                        Assert.Greater(Vector3.Dot(label.transform.forward, cam.transform.forward), 0.5f, context + ": faces the camera");
                    }
                }

                // Width is measured in the base's own frame: rotating the base does not change the label size.
                Assert.AreEqual(HomeBaseLabel.WidthFraction * label.BaseWidth, label.RenderedTextWidth, label.BaseWidth * 0.005f);
            }
        }

        [Test]
        public void Label_FollowsABuildingAddedToTheBase()
        {
            BaseController home = NewHomeBase(Vector3.zero);
            HomeBaseLabel label = home.GetComponentInChildren<HomeBaseLabel>(true);
            float before = label.BaseBounds.max.y;
            BuildingSlot slot = BuildingUpgrades.FindSlot(home, BuildingType.MilitaryCentral);
            Assert.IsNotNull(BuildingPlacement.Place(slot, _settings.BuildingCatalog.Get(BuildingType.MilitaryCentral), 10));
            label.MeasureBase();
            Assert.GreaterOrEqual(label.BaseBounds.max.y, before);
            Assert.AreEqual(VisibleBounds(home).max.y, label.BaseBounds.max.y, 1e-3f, "re-measured with the new building");
        }
    }
}
