using System.Collections;
using System.IO;
using System.Linq;
using Ironveil.Economy;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Ironveil.Combat.Tests
{
    /// <summary>
    /// Play Mode, REAL World Explorer (Flak mesh preparation, 2026-12-09): the Home Base's placed Flaks use the rigged
    /// prefabs. Their HP, HP labels and the base's hover bounds work; turning a turret moves only the turret and barrels;
    /// after the collective upgrade to L4 the rigged L4 model (three muzzles) is placed. Evidence frames with
    /// IRONVEIL_CAPTURE_DIR.
    /// </summary>
    public class FlakRigPlayModeTests
    {
        private const string ScenePath = "Assets/Scenes/Ironveil - World Explorer.unity";
        private static string CaptureDir => System.Environment.GetEnvironmentVariable("IRONVEIL_CAPTURE_DIR");
        private Camera cam;
        private RenderTexture viewport;
        private int frameNo = 20;

        private void Shot(string phase, Vector3 focus, Vector3 offset)
        {
            if (cam == null)
            {
                cam = new GameObject("Rig Capture Camera").AddComponent<Camera>();
                cam.fieldOfView = 35f;
                cam.nearClipPlane = 0.01f;
                cam.farClipPlane = 500f;
                Camera main = Camera.main;
                if (main != null) { cam.clearFlags = main.clearFlags; cam.backgroundColor = main.backgroundColor; }
                cam.enabled = false;
                // A fixed 1280x720 viewport whether or not frames are saved: without a target the camera projects onto the
                // batch-mode screen (a few pixels), and every Flak would fall under the HP label's minimum on-screen height.
                viewport = new RenderTexture(1280, 720, 24) { antiAliasing = 4 };
                cam.targetTexture = viewport;
            }

            cam.transform.position = focus + offset;
            cam.transform.LookAt(focus);
            if (string.IsNullOrEmpty(CaptureDir)) return;
            Directory.CreateDirectory(CaptureDir);
            cam.Render();
            RenderTexture prev = RenderTexture.active;
            RenderTexture.active = viewport;
            var tex = new Texture2D(1280, 720, TextureFormat.RGB24, false);
            tex.ReadPixels(new Rect(0, 0, 1280, 720), 0, 0);
            tex.Apply();
            RenderTexture.active = prev;
            File.WriteAllBytes(Path.Combine(CaptureDir, $"{frameNo++:00}_{phase}.png"), tex.EncodeToPNG());
            Object.Destroy(tex);
        }

        [UnityTest]
        public IEnumerator WorldExplorer_PlacedFlaksAreRigged_HpHoverAndUpgradeWork()
        {
            yield return new EnterPlayMode();
            LogAssert.ignoreFailingMessages = true;
            Scene scene = EditorSceneManager.LoadSceneInPlayMode(ScenePath, new LoadSceneParameters(LoadSceneMode.Single));
            yield return Ironveil.WorldGeneration.Tests.WorldGenerationTestUtil.WaitForFinalWorld(scene, ScenePath);
            BaseController home = null;
            int stable = 0;
            float start = Time.realtimeSinceStartup;
            while (stable < 30)
            {
                yield return null;
                if (Time.realtimeSinceStartup - start > 240f) Assert.Fail("World Explorer did not settle");
                home = Object.FindObjectsByType<BaseController>(FindObjectsInactive.Exclude).FirstOrDefault(c => c.IsHomeBase);
                BaseFlakDefence d = home != null ? BaseConstruction.GetDefence(home) : null;
                stable = d != null && d.InitialStateApplied ? stable + 1 : 0;
            }

            FlakHealth[] flaks = home.GetComponentsInChildren<FlakHealth>();
            Assert.GreaterOrEqual(flaks.Length, 2);
            foreach (FlakHealth f in flaks)
            {
                FlakWeaponRig rig = f.GetComponentInChildren<FlakWeaponRig>();
                Assert.IsNotNull(rig, "placed Flak uses the rigged prefab");
                Assert.AreEqual(2, rig.MuzzleCount, "L1 two barrels");
                Assert.AreEqual(100, f.HealthPercent, "HP works");
                Assert.Greater(f.ModelHeight, 0.05f, "HP anchor measured from the part renderers");
            }

            // Hover picking: the base's interaction bounds still enclose its Flaks.
            BaseInteractionTarget target = home.GetComponent<BaseInteractionTarget>() ?? home.GetComponentInChildren<BaseInteractionTarget>();
            Assert.IsNotNull(target);
            target.RecalculateBounds();
            Assert.IsTrue(target.TryGetWorldBounds(out Bounds hb));
            foreach (FlakHealth f in flaks) Assert.IsTrue(hb.Contains(f.TopPoint) || hb.SqrDistance(f.TopPoint) < 0.05f, "hover bounds cover the Flak");

            // HP label for the player's own Flak, through the real indicator system.
            FlakHealth first = flaks[0];
            Vector3 view = new Vector3(0.55f, 0.45f, -0.75f);
            Shot("flak_L1_rest", first.TopPoint, view);
            Assert.IsNotNull(FlakHpIndicators.Instance);
            FlakHpIndicators.Instance.Rebuild(cam);
            Assert.IsNotNull(FlakHpIndicators.Instance.Find(first), "the HP label still shows (base centre at viewport " +
                cam.WorldToViewportPoint(home.transform.position).ToString("F3") + ", Flak top at " + cam.WorldToViewportPoint(first.TopPoint).ToString("F3") +
                ", Flak radius " + BaseCombatState.For(home).FlakRadius.ToString("F2") + ")");
            Assert.AreEqual("100%", FlakHpIndicators.Instance.Find(first).Label);

            // Turret and barrels move; the foundation and the Flak root do not.
            FlakWeaponRig r0 = first.GetComponentInChildren<FlakWeaponRig>();
            Transform foundation = r0.transform.Find(FlakModelBuilder.FoundationName);
            Quaternion fRot = foundation.rotation, rootRot = r0.transform.rotation;
            foreach (FlakHealth f in flaks) f.GetComponentInChildren<FlakWeaponRig>().SetPose(70f, 30f);
            Assert.AreEqual(fRot, foundation.rotation);
            Assert.AreEqual(rootRot, r0.transform.rotation);
            yield return null;
            Shot("flak_L1_turret_turned_barrels_raised", first.TopPoint, view);

            // Collective upgrade to L4: the rigged L4 model with three muzzles is placed.
            Assert.IsTrue(ResourceManager.Instance.Ledger.TryAddAboveCapacity(ResourceType.Gold, 500, out _));
            for (int level = 1; level < 4; level++)
            {
                Assert.AreEqual(FlakUpgradeResult.Upgraded, BaseConstruction.TryUpgradeFlaks(home), "to L" + (level + 1));
                yield return null;
                if (level + 1 == 4) break;
                // L2 and L3: the rigged models are placed, two barrels each, full HP; turret and barrels move.
                FlakHealth[] mid = home.GetComponentsInChildren<FlakHealth>();
                Assert.AreEqual(flaks.Length, mid.Length);
                foreach (FlakHealth f in mid)
                {
                    FlakWeaponRig rig = f.GetComponentInChildren<FlakWeaponRig>();
                    Assert.IsNotNull(rig, "L" + (level + 1) + " rigged");
                    Assert.AreEqual(2, rig.MuzzleCount, "L" + (level + 1) + " two barrels");
                    Assert.AreEqual(100, f.HealthPercent);
                }

                FlakWeaponRig r = mid[0].GetComponentInChildren<FlakWeaponRig>();
                Transform fnd = r.transform.Find(FlakModelBuilder.FoundationName);
                Quaternion fr = fnd.rotation;
                Shot($"flak_L{level + 1}_rest", mid[0].TopPoint, view);
                r.SetPose(-60f, 25f);
                Assert.AreEqual(fr, fnd.rotation, "L" + (level + 1) + " foundation fixed");
                Shot($"flak_L{level + 1}_turret_turned_barrels_raised", mid[0].TopPoint, view);
                r.ResetPose();
            }

            FlakHealth[] l4 = home.GetComponentsInChildren<FlakHealth>();
            Assert.AreEqual(flaks.Length, l4.Length);
            foreach (FlakHealth f in l4)
            {
                FlakWeaponRig rig = f.GetComponentInChildren<FlakWeaponRig>();
                Assert.IsNotNull(rig);
                Assert.AreEqual(3, rig.MuzzleCount, "L4 three barrels");
                Assert.AreEqual(100, f.HealthPercent);
            }

            FlakHealth f4 = l4[0];
            Shot("flak_L4_rest", f4.TopPoint, view * 1.1f);
            Vector3 aimPoint = f4.TopPoint + (home.transform.position - f4.transform.position).normalized * -3f + Vector3.up * 1.2f;
            FlakWeaponRig rig4 = f4.GetComponentInChildren<FlakWeaponRig>();
            for (int i = 0; i < 300 && !rig4.AimAt(aimPoint, 0.02f); i++) { }
            Assert.Less(Vector3.Angle(rig4.Muzzle(1).forward, aimPoint - rig4.Muzzle(1).position), 3f, "the L4 barrels point at the aim point");
            yield return null;
            Shot("flak_L4_aimed", f4.TopPoint, view * 1.1f);

            cam.targetTexture = null;
            viewport.Release();
            Object.Destroy(cam.gameObject);
            yield return new ExitPlayMode();
        }
    }
}
