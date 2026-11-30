using System.Collections;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Ironveil.WorldGeneration.Tests
{
    /// <summary>
    /// MainBuild startup view: once the world (350 bases + the Home Base) has generated, RTSMainCamera centres on the
    /// designated Home Base (PlayerHomeBase) and shows the whole base; zoom and pan input keep working.
    /// </summary>
    public class HomeBaseStartupViewPlayModeTests
    {
        private const string MainBuildPath = "Assets/Scenes/Ironveil - MainBuild.unity";

        private static readonly FieldInfo CurrentZoom = typeof(RTSMainCamera).GetField("_currentZoom", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo CurrentPan = typeof(RTSMainCamera).GetField("_currentPan", BindingFlags.Instance | BindingFlags.NonPublic);

        [UnityTest]
        public IEnumerator MainBuild_StartsCentredOnTheHomeBase_WholeBaseVisible_ControlsStillWork()
        {
            yield return new EnterPlayMode();
            LogAssert.ignoreFailingMessages = true;
            try
            {
                Scene scene = EditorSceneManager.LoadSceneInPlayMode(MainBuildPath, new LoadSceneParameters(LoadSceneMode.Single));
                yield return WorldGenerationTestUtil.WaitForFinalWorld(scene, MainBuildPath);
                for (int i = 0; i < 10; i++) yield return null; // let the camera settle

                BaseController home = PlayerHomeBase.Current;
                Assert.IsNotNull(home, "MainBuild designates a Home Base");
                RTSMainCamera rts = Object.FindAnyObjectByType<RTSMainCamera>();
                Assert.IsNotNull(rts);
                Assert.IsTrue(rts.FocusesHomeBaseOnStart);
                Camera cam = rts.GetComponent<Camera>();

                Bounds b = RenderedBounds(home.transform);
                Vector3 centre = cam.WorldToViewportPoint(b.center);
                Assert.AreEqual(0.5f, centre.x, 0.03f, "Home Base centred horizontally");
                Assert.AreEqual(0.5f, centre.y, 0.03f, "Home Base centred vertically");

                float minX = 1f, maxX = 0f, minY = 1f, maxY = 0f;
                for (int i = 0; i < 8; i++)
                {
                    Vector3 c = b.center + Vector3.Scale(b.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                    Vector3 v = cam.WorldToViewportPoint(c);
                    minX = Mathf.Min(minX, v.x); maxX = Mathf.Max(maxX, v.x); minY = Mathf.Min(minY, v.y); maxY = Mathf.Max(maxY, v.y);
                }
                Assert.IsTrue(minX >= 0f && maxX <= 1f && minY >= 0f && maxY <= 1f, $"whole base inside the view ({minX:F2}..{maxX:F2}, {minY:F2}..{maxY:F2})");
                Assert.Greater(Mathf.Max(maxX - minX, maxY - minY), 0.3f, "base framed prominently");

                // The Home Base is the base nearest the centre of the first view.
                BaseController nearest = Object.FindObjectsByType<BaseController>(FindObjectsSortMode.None)
                    .OrderBy(c => ((Vector2)cam.WorldToViewportPoint(c.transform.position) - new Vector2(0.5f, 0.5f)).sqrMagnitude)
                    .First();
                Assert.AreSame(home, nearest, "first base in view is the Home Base");

                // Orientation unchanged: the configured 60 degree elevation.
                Assert.AreEqual(60f, Vector3.Angle(cam.transform.forward, Vector3.ProjectOnPlane(cam.transform.forward, Vector3.up)), 0.5f);

                // Controls: zoom and pan requests still drive the camera.
                float before = cam.orthographicSize;
                CurrentZoom.SetValue(rts, before * 2f);
                Vector3 posBefore = cam.transform.position;
                CurrentPan.SetValue(rts, (Vector3)CurrentPan.GetValue(rts) + new Vector3(20f, 0f, 0f));
                // Zoom eases over zoomSmoothTime: wait real time (batch frames are ~1 ms; WaitForSeconds is not honoured here).
                float waitStart = Time.realtimeSinceStartup;
                while (Time.realtimeSinceStartup - waitStart < 2f) yield return null;
                Assert.Greater(cam.orthographicSize, before * 1.5f, "zoom eases toward the requested size");
                Assert.Greater(cam.transform.position.x - posBefore.x, 15f, "pan moves the view");
            }
            finally
            {
                Time.timeScale = 1f;
            }
            yield return new ExitPlayMode();
        }

        private static Bounds RenderedBounds(Transform root)
        {
            Bounds b = default(Bounds);
            bool any = false;
            foreach (Renderer r in root.GetComponentsInChildren<Renderer>(false))
            {
                if (!r.enabled || !(r is MeshRenderer || r is SkinnedMeshRenderer)) continue;
                if (!any) { b = r.bounds; any = true; } else b.Encapsulate(r.bounds);
            }
            Assert.IsTrue(any, "Home Base has rendered geometry");
            return b;
        }
    }
}
