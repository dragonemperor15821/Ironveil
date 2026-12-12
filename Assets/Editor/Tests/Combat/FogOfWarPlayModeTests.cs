using System.Collections;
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
    /// Play Mode, REAL World Explorer (Combat Visuals Stage 3, 2026-12-09): fog of war in the generated world.
    ///   - the fog host runs once and its pass is drawn by game cameras; outside vision the rendered terrain is darker;
    ///   - the Home Base sees 12, then 30 / 45 after Sight Tower L1 / L2 purchases; enemy bases whose footprint enters
    ///     vision are revealed, the others stay concealed;
    ///   - a troop's own sight reveals an enemy base;
    ///   - combat reveal lights a fired base for 5 s, then concealment returns; a jammed base stays concealed while its
    ///     muzzle flash and impact are still drawn.
    /// With IRONVEIL_CAPTURE_DIR set, evidence frames are written there.
    /// </summary>
    public class FogOfWarPlayModeTests
    {
        private const string ScenePath = "Assets/Scenes/Ironveil - World Explorer.unity";
        private const string PanzerIVPath = "Assets/Data/Units/WW2/Multipurpose Tanks/Panzer IV.asset";
        private static string CaptureDir => System.Environment.GetEnvironmentVariable("IRONVEIL_CAPTURE_DIR");
        private Camera cam;
        private int frameNo;

        private void Aim(Vector3 focus, float height, float back, float yaw = 0f)
        {
            if (cam == null)
            {
                cam = new GameObject("Fog Capture Camera").AddComponent<Camera>();
                cam.fieldOfView = 40f;
                cam.nearClipPlane = 0.1f;
                cam.farClipPlane = 2000f;
                Camera main = Camera.main;
                if (main != null) { cam.clearFlags = main.clearFlags; cam.backgroundColor = main.backgroundColor; }
                cam.enabled = false;
            }

            Quaternion r = Quaternion.Euler(0f, yaw, 0f);
            cam.transform.position = focus + r * new Vector3(0f, height, -back);
            cam.transform.LookAt(focus);
            CombatEffects.ViewOverride = cam;
        }

        /// <summary>Renders the camera; returns the frame (caller destroys it). Saved when captures are enabled.</summary>
        private Texture2D Render(string phase)
        {
            var rt = new RenderTexture(1280, 720, 24) { antiAliasing = 1 };
            cam.pixelRect = new Rect(0, 0, 1280, 720);
            cam.targetTexture = rt;
            cam.Render();
            RenderTexture prev = RenderTexture.active;
            RenderTexture.active = rt;
            var tex = new Texture2D(1280, 720, TextureFormat.RGB24, false);
            tex.ReadPixels(new Rect(0, 0, 1280, 720), 0, 0);
            tex.Apply();
            RenderTexture.active = prev;
            cam.targetTexture = null;
            rt.Release();
            if (!string.IsNullOrEmpty(CaptureDir))
            {
                Directory.CreateDirectory(CaptureDir);
                File.WriteAllBytes(Path.Combine(CaptureDir, $"{frameNo++:00}_{phase}.png"), tex.EncodeToPNG());
            }

            return tex;
        }

        /// <summary>Mean luminance of a 15x15 patch around the screen point of a world position.</summary>
        private float Luminance(Texture2D tex, Vector3 world)
        {
            Vector3 s = cam.WorldToViewportPoint(world); // viewport: independent of the (detached) target size
            Assert.Greater(s.z, 0f, "point in front of the camera");
            s.x *= tex.width;
            s.y *= tex.height;
            int cx = Mathf.Clamp((int)s.x, 8, tex.width - 9), cy = Mathf.Clamp((int)s.y, 8, tex.height - 9);
            float sum = 0f;
            for (int y = -7; y <= 7; y++)
            for (int x = -7; x <= 7; x++)
            {
                Color c = tex.GetPixel(cx + x, cy + y);
                sum += 0.2126f * c.r + 0.7152f * c.g + 0.0722f * c.b;
            }

            return sum / 225f;
        }

        private static Vector3 Ground(Vector3 p)
        {
            Terrain t = Terrain.activeTerrains.FirstOrDefault(x => x != null && Contains(x, p));
            if (t != null) p.y = t.SampleHeight(p) + t.GetPosition().y;
            return p;
        }

        private static bool Contains(Terrain t, Vector3 p)
        {
            Vector3 o = t.GetPosition(), s = t.terrainData.size;
            return p.x >= o.x && p.z >= o.z && p.x <= o.x + s.x && p.z <= o.z + s.z;
        }

        private static float Flat(Vector3 a, Vector3 b) => Vector2.Distance(new Vector2(a.x, a.z), new Vector2(b.x, b.z));

        [UnityTest]
        public IEnumerator WorldExplorer_FogOfWar_Vision_SightTower_CombatReveal()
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

            Assert.IsNotNull(FogOfWarHost.Instance, "fog host started with the enemy bases");
            Assert.AreEqual(1, Object.FindObjectsByType<FogOfWarHost>(FindObjectsInactive.Include).Length, "one fog host");
            CombatReveal.Clear();
            FogOfWar.InvalidateBases();
            FogOfWar.Recompute();
            Vector3 h = home.transform.position;
            var enemies = EnemyBaseConcealment.All.Where(c => c != null && c.Controller != null)
                .OrderBy(c => Flat(c.Controller.transform.position, h)).ToList();
            Assert.Greater(enemies.Count, 300);
            var fps = enemies.Select(e => e.FootprintRadius).OrderBy(v => v).ToList();
            Debug.Log($"[Fog] footprint radius min {fps[0]:F2} median {fps[fps.Count / 2]:F2} max {fps[fps.Count - 1]:F2}");
            foreach (EnemyBaseConcealment e in enemies.Where(e => e.FootprintRadius > 6f).Take(5))
                Debug.Log($"[Fog] large footprint {e.Controller.name} {e.FootprintRadius:F2}: " + string.Join(", ",
                    e.BaseModelRenderers.Where(r => r != null).OrderByDescending(r => r.bounds.extents.magnitude).Take(4)
                        .Select(r => r.name + " " + r.bounds.size.ToString("F1"))));

            // ---------------------------------------------------------- Home Base, no Sight Tower: 12 units.
            Assert.AreEqual(0, BuildingUpgrades.CurrentLevel(home, BuildingType.SightTower));
            Assert.AreEqual(12f, FogOfWar.Circles.First(c => c.owner == home).radius);
            foreach (EnemyBaseConcealment e in enemies)
            {
                bool expected = Flat(e.Controller.transform.position, h) <= 12f + e.FootprintRadius;
                Assert.AreEqual(expected, e.IsVisibleToPlayer, $"{e.Controller.name} at {Flat(e.Controller.transform.position, h):F1}");
            }

            int before = FogOfWarHost.PassesEnqueued;
            Aim(h, 55f, 32f, 20f);
            Texture2D t0 = Render("home_base_vision_12");
            Assert.Greater(FogOfWarHost.PassesEnqueued, before, "the fog pass is drawn by game cameras");
            // Same pixels with the fog off: outside vision the surface is darkened, inside vision it is unchanged.
            FogOfWar.Enabled = false;
            Texture2D tOff = Render("home_base_vision_12_fog_off_reference");
            FogOfWar.Enabled = true;
            Vector3 lit = Ground(h + new Vector3(0f, 0f, -6f));
            Vector3 dark = Ground(h + new Vector3(0f, 0f, 22f));
            float litRatio = Luminance(t0, lit) / Mathf.Max(1e-4f, Luminance(tOff, lit));
            float darkRatio = Luminance(t0, dark) / Mathf.Max(1e-4f, Luminance(tOff, dark));
            Debug.Log($"[Fog] luminance fog-on / fog-off: inside vision {litRatio:F3}, outside vision {darkRatio:F3}");
            Assert.Greater(litRatio, 0.95f, "inside vision the scene is drawn as authored");
            Assert.Less(darkRatio, 0.6f, "outside vision the terrain is rendered darker");
            Object.Destroy(tOff);
            Object.Destroy(t0);

            // ---------------------------------------------------------- Sight Tower L1 (30) and L2 (45).
            ResourceManager rm = ResourceManager.Instance;
            Assert.IsNotNull(rm);
            Assert.IsTrue(rm.Ledger.TryAddAboveCapacity(ResourceType.Gold, 1000, out _));
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(home, BuildingType.SightTower));
            FogOfWar.Recompute();
            Assert.AreEqual(30f, FogOfWar.Circles.First(c => c.owner == home).radius);
            foreach (EnemyBaseConcealment e in enemies.Take(12))
                Assert.AreEqual(Flat(e.Controller.transform.position, h) <= 30f + e.FootprintRadius, e.IsVisibleToPlayer, e.Controller.name);
            yield return null;
            Aim(h, 80f, 45f, 20f);
            Object.Destroy(Render("sight_tower_L1_30"));

            Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(home, BuildingType.SightTower));
            FogOfWar.Recompute();
            Assert.AreEqual(45f, FogOfWar.Circles.First(c => c.owner == home).radius);
            foreach (EnemyBaseConcealment e in enemies.Take(12))
                Assert.AreEqual(Flat(e.Controller.transform.position, h) <= 45f + e.FootprintRadius, e.IsVisibleToPlayer, e.Controller.name);
            yield return null;
            Aim(h, 115f, 60f, 20f);
            Object.Destroy(Render("sight_tower_L2_45"));
            FogOfWar.Enabled = false;
            Object.Destroy(Render("sight_tower_L2_45_fog_off_reference"));
            FogOfWar.Enabled = true;
            Aim(enemies[0].Controller.transform.position, 18f, 16f, 200f);
            Object.Destroy(Render("revealed_enemy_base_close"));

            // ---------------------------------------------------------- A troop's own sight reveals a far enemy base.
            EnemyBaseConcealment far = enemies.First(e => Flat(e.Controller.transform.position, h) > 70f && e.IsConcealed);
            Vector3 fc = far.Controller.transform.position;
            Vector3 toHome = new Vector3(h.x - fc.x, 0f, h.z - fc.z).normalized;
            var pz4 = AssetDatabase.LoadAssetAtPath<UnitDefinition>(PanzerIVPath);
            Vector3 spot = Ground(fc + toHome * (pz4.SightRangeUnity + far.FootprintRadius + 4f));
            GroundUnit scout = Object.Instantiate(pz4.prefab, spot, Quaternion.LookRotation(-toHome)).GetComponent<GroundUnit>();
            scout.Initialize(pz4, BaseController.PlayerOwnerId);
            scout.Weapon.enabled = false;
            FogOfWar.Recompute();
            Assert.IsTrue(far.IsConcealed, "just outside the troop's sight");
            Aim(Vector3.Lerp(spot, fc, 0.5f), 30f, 24f, Quaternion.LookRotation(-toHome).eulerAngles.y + 180f);
            Object.Destroy(Render("troop_sight_before"));
            scout.transform.position = Ground(fc + toHome * (pz4.SightRangeUnity + far.FootprintRadius - 1.5f));
            FogOfWar.Recompute();
            Assert.IsTrue(far.IsVisibleToPlayer, "the footprint entered the troop's sight: base revealed");
            yield return null;
            Object.Destroy(Render("troop_sight_reveals_base"));
            Object.Destroy(scout.gameObject);
            yield return null;
            FogOfWar.Recompute();
            Assert.IsTrue(far.IsConcealed, "no permanent intelligence");

            // ---------------------------------------------------------- Combat reveal: 12 units, 5 s linger.
            EnemyBaseConcealment fired = enemies.First(e => Flat(e.Controller.transform.position, h) > 120f && e.IsConcealed);
            FlakHealth flak = fired.Controller.GetComponentsInChildren<FlakHealth>().First();
            Vector3 bc = fired.Controller.transform.position;
            Aim(bc, 26f, 26f, 30f);
            Object.Destroy(Render("combat_reveal_before"));
            CombatReveal.NotifyFlakFired(flak);
            FogOfWar.Recompute();
            Assert.IsTrue(fired.IsVisibleToPlayer, "revealed when its Flak fires");
            Vector3 muzzle = flak.TopPoint;
            CombatEffects.MuzzleFlash(muzzle, (cam.transform.position - muzzle).normalized, 0.9f, 0.6f);
            Time.captureDeltaTime = 1f / 60f; // one short frame: the particles are simulated (the flash lives 0.07 s)
            yield return null;
            Time.captureDeltaTime = 0f;
            Object.Destroy(Render("combat_reveal_firing"));
            float t = Time.realtimeSinceStartup;
            yield return new WaitUntil(() => !CombatReveal.IsRevealing(fired.Controller) || Time.realtimeSinceStartup - t > 9f);
            float lingered = Time.realtimeSinceStartup - t;
            Debug.Log($"[Fog] combat reveal lingered {lingered:F2} s");
            Assert.That(lingered, Is.InRange(4.5f, 7f), "about 5 s after the last shot");
            yield return null;
            yield return null;
            Assert.IsTrue(fired.IsConcealed, "concealment returned");
            Object.Destroy(Render("combat_reveal_ended"));

            // ---------------------------------------------------------- Jammed base fires: stays concealed, effects visible.
            EnemyBaseConcealment jammed = enemies.First(e => Flat(e.Controller.transform.position, h) > 120f && e.IsConcealed && e != fired);
            var jammer = new object();
            jammed.SetJammed(jammer, true);
            FlakHealth jf = jammed.Controller.GetComponentsInChildren<FlakHealth>().First();
            CombatReveal.NotifyFlakFired(jf);
            FogOfWar.Recompute();
            Assert.IsTrue(jammed.IsConcealed, "Jammer protection respected while firing");
            Vector3 jc = jammed.Controller.transform.position;
            Aim(jc, 22f, 22f, 30f);
            CombatEffects.ResetCounters();
            Vector3 jm = jf.TopPoint;
            CombatEffects.MuzzleFlash(jm, (cam.transform.position - jm).normalized, 0.9f, 0.6f);
            CombatEffects.Impact(Ground(jc + (cam.transform.position - jc).normalized * 7f), Vector3.down, ImpactSurface.Ground, 1.2f);
            Assert.AreEqual(1, CombatEffects.MuzzleFlashes, "the muzzle flash is emitted at a concealed base");
            Assert.AreEqual(1, CombatEffects.Impacts);
            Time.captureDeltaTime = 1f / 60f;
            yield return null;
            Time.captureDeltaTime = 0f;
            Assert.IsTrue(jammed.IsConcealed);
            Object.Destroy(Render("jammed_base_fires_effects_visible"));
            jammed.SetJammed(jammer, false);
            CombatReveal.Clear();

            Object.Destroy(cam.gameObject);
            CombatEffects.ViewOverride = null;
            yield return new ExitPlayMode();
        }
    }
}
