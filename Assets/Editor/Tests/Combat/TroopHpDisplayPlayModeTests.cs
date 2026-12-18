using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Ironveil.Economy;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Ironveil.Combat.Tests
{
    /// <summary>
    /// Fix 5 (2026-12-18), Play Mode in the real World Explorer: the real frame loop shows the HP percentage over troops a
    /// Repair Crane heals (with the green +, through the game's own camera at its starting view) and over a troop that enemy
    /// Flaks shoot at. With IRONVEIL_CAPTURE_DIR set, both are rendered there.
    /// </summary>
    public class TroopHpDisplayPlayModeTests
    {
        private const string ScenePath = "Assets/Scenes/Ironveil - World Explorer.unity";
        private const string Units = "Assets/Data/Units/WW2/";

        private static GroundUnit Spawn(string path, Vector3 p, float yaw)
        {
            var d = AssetDatabase.LoadAssetAtPath<UnitDefinition>(Units + path);
            if (Physics.Raycast(new Vector3(p.x, 5000f, p.z), Vector3.down, out RaycastHit hit, 10000f, ~0, QueryTriggerInteraction.Ignore)) p.y = hit.point.y;
            GroundUnit u = Object.Instantiate(d.prefab, p, Quaternion.Euler(0f, yaw, 0f)).GetComponent<GroundUnit>();
            u.Initialize(d, BaseController.PlayerOwnerId);
            return u;
        }

        private static void Capture(Camera cam, string name)
        {
            string dir = System.Environment.GetEnvironmentVariable("IRONVEIL_CAPTURE_DIR");
            if (string.IsNullOrEmpty(dir)) return;
            Directory.CreateDirectory(dir);
            var rt = new RenderTexture(1920, 1080, 24) { antiAliasing = 4 };
            RenderTexture previousTarget = cam.targetTexture, previousActive = RenderTexture.active;
            cam.targetTexture = rt;
            FlakHpIndicators labels = FlakHpIndicators.Instance;
            labels.Rebuild(cam);
            Canvas canvas = labels.LabelCanvas;
            canvas.renderMode = RenderMode.ScreenSpaceCamera;
            canvas.worldCamera = cam;
            canvas.planeDistance = cam.nearClipPlane + 0.05f;
            Canvas.ForceUpdateCanvases();
            cam.Render();
            cam.Render(); // the first render into a new target can return stale memory in batch mode
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.worldCamera = null;
            RenderTexture.active = rt;
            var tex = new Texture2D(1920, 1080, TextureFormat.RGB24, false);
            tex.ReadPixels(new Rect(0, 0, 1920, 1080), 0, 0);
            tex.Apply();
            File.WriteAllBytes(Path.Combine(dir, name + ".png"), tex.EncodeToPNG());
            RenderTexture.active = previousActive;
            cam.targetTexture = previousTarget;
            Object.Destroy(tex);
            rt.Release();
        }

        [UnityTest]
        public IEnumerator WorldExplorer_HealingAndCombat_ShowTroopPercentages()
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

            // ---- healing at the Home Base, seen by the game's own camera
            ResourceManager.Instance.Ledger.TryAddAboveCapacity(ResourceType.Gold, 1000, out _);
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(home, BuildingType.RepairCrane));
            var zones = new List<RepairCraneZones.Zone>();
            RepairCraneZones.Collect(home, zones);
            var healed = new List<GroundUnit>();
            string[] types = { "Light Tanks/Panzerkampfwagen 35t.asset", "Support Vehicles/Conquest Truck.asset" };
            for (int i = 0; i < 2; i++)
            {
                GroundUnit u = Spawn(types[i], zones[i].centre, 0f);
                u.Health.TakeDamage(u.Health.MaxHealth * (0.305f + 0.4f * i), null);
                healed.Add(u);
            }

            float[] hp = healed.Select(u => u.Health.CurrentHealth).ToArray();
            float end = Time.time + 6f; // longer than the 5 s a combat label lasts: only healing can keep it
            while (Time.time < end) yield return null;
            yield return new WaitForEndOfFrame();
            for (int i = 0; i < 2; i++)
            {
                UnitHealth h = healed[i].Health;
                Assert.IsTrue(RepairHealingIndicators.IsShown(h), "green + " + types[i]);
                Assert.Greater(h.CurrentHealth, hp[i], "healing");
                Assert.AreEqual(h.HealthPercent + "%", FlakHpIndicators.Instance.Find(h)?.Label, "percentage with the +, game camera: " + types[i]);
            }

            Capture(Camera.main, "healing_game_camera");

            // ---- combat: the nearest enemy base's Flaks shoot at a King Tiger
            BaseController target = Object.FindObjectsByType<BaseController>(FindObjectsInactive.Exclude)
                .Where(b => b.OwnerId == BaseController.NpcEnemyOwnerId && NpcEnemyBases.IsMapBase(b))
                .OrderBy(b => BaseCombatState.FlatDistance(b.transform.position, home.transform.position)).First();
            BaseCombatState state = BaseCombatState.For(target);
            FlakHealth flak = state.NearestAttackableFlak(home.transform.position);
            Vector3 outward = flak.transform.position - target.transform.position;
            outward.y = 0f;
            outward.Normalize();
            GroundUnit tiger = Spawn("Heavy Tanks/King Tiger.asset", flak.transform.position + outward * 6f, 0f);
            var camera = new GameObject("Troop HP Capture Camera").AddComponent<Camera>();
            camera.fieldOfView = 40f;
            camera.nearClipPlane = 0.05f;
            camera.farClipPlane = 1500f;
            camera.enabled = false;
            end = Time.realtimeSinceStartup + 120f;
            int seen = 100, drops = 0;
            while (drops < 3 && tiger != null && tiger.IsAlive)
            {
                if (Time.realtimeSinceStartup > end) Assert.Fail("the Flaks never hit the troop");
                yield return null;
                if (tiger == null || !tiger.IsAlive || tiger.Health.HealthPercent == seen) continue;
                Assert.Less(tiger.Health.HealthPercent, seen);
                seen = tiger.Health.HealthPercent;
                drops++;
                camera.transform.position = tiger.transform.position + new Vector3(0f, 4f, -6f);
                camera.transform.LookAt(tiger.transform);
                FlakHpIndicators.Instance.Rebuild(camera);
                Assert.AreEqual(seen + "%", FlakHpIndicators.Instance.Find(tiger.Health)?.Label, "drops with the hit");
                if (drops == 3) Capture(camera, "combat");
            }

            Assert.GreaterOrEqual(drops, 1, "hit by the Flaks at least once while alive");
            if (tiger != null && tiger.IsAlive)
            {
                UnitHealth h = tiger.Health;
                h.TakeDamage(h.CurrentHealth, null);
                FlakHpIndicators.Instance.Rebuild(camera);
                Assert.IsFalse(FlakHpIndicators.Instance.Visible.Any(e => ReferenceEquals(e.troop, h)), "destroyed: no label");
            }

            foreach (GroundUnit u in healed) if (u != null) u.Remove();
            yield return null;
            yield return null;
            Assert.AreEqual(0, TroopHpDisplay.Entries.Count, "nothing left behind");
            yield return new ExitPlayMode();
        }
    }
}
