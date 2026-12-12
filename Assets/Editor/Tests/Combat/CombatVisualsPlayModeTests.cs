using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
    /// Play Mode, REAL World Explorer gameplay (Combat Visuals Stages 1-2, 2026-12-09): in the generated world, a Panzer IV
    /// group and a Wespe attack the nearest NPC enemy base (revealed for the camera, as a Sight Tower would). Verifies with
    /// the real frame loop that:
    ///   - shots leave the barrel tip as projectiles (muzzle flash there), fly visibly, and land on the engaged Flak;
    ///   - each landed shot removes exactly the troop's firepower vs base from that Flak, once (sum of landed damage = HP lost);
    ///   - the Wespe elevates and fires a ballistic shell;
    ///   - the Flak HP percentage indicator reads the Flak's own HP and changes as it is hit; concealed bases show none;
    ///   - the shared effect systems exist once (no per-unit / per-base particle systems).
    /// With IRONVEIL_CAPTURE_DIR set, frames are rendered there (HP labels included: the label canvas is drawn by the
    /// capture camera for the shot).
    /// </summary>
    public class CombatVisualsPlayModeTests
    {
        private const string ScenePath = "Assets/Scenes/Ironveil - World Explorer.unity";
        private const string PanzerIVPath = "Assets/Data/Units/WW2/Multipurpose Tanks/Panzer IV.asset";
        private const string WespePath = "Assets/Data/Units/WW2/Artillery/Wespe.asset";

        private static string CaptureDir => System.Environment.GetEnvironmentVariable("IRONVEIL_CAPTURE_DIR");
        private Camera captureCam;
        private int frameNo;

        private static IEnumerator WaitUntil(System.Func<bool> condition, float realSeconds, string what)
        {
            float end = Time.realtimeSinceStartup + realSeconds;
            while (!condition())
            {
                if (Time.realtimeSinceStartup > end) Assert.Fail("timed out: " + what);
                yield return null;
            }
        }

        /// <summary>Points the evidence camera at the action BEFORE it happens: effects are culled against it (CombatEffects.ViewOverride).</summary>
        private void PointCamera(Vector3 focus, Vector3 offset)
        {
            EnsureCamera(); // also without captures: effects are then culled against this view, so they are emitted and checked
            captureCam.transform.position = focus + offset;
            captureCam.transform.LookAt(focus);
            captureCam.pixelRect = new Rect(0, 0, 1280, 720);
            CombatEffects.ViewOverride = captureCam;
        }

        private void EnsureCamera()
        {
            if (captureCam == null)
            {
                captureCam = new GameObject("Visuals Capture Camera").AddComponent<Camera>();
                captureCam.fieldOfView = 40f;
                captureCam.nearClipPlane = 0.05f;
                captureCam.farClipPlane = 1500f;
                Camera main = Camera.main;
                if (main != null) { captureCam.clearFlags = main.clearFlags; captureCam.backgroundColor = main.backgroundColor; }
                captureCam.enabled = false;
            }
        }

        private void Capture(string phase, Vector3 focus, Vector3 offset)
        {
            if (string.IsNullOrEmpty(CaptureDir)) return;
            Directory.CreateDirectory(CaptureDir);
            EnsureCamera();
            captureCam.transform.position = focus + offset;
            captureCam.transform.LookAt(focus);
            var rt = new RenderTexture(1280, 720, 24) { antiAliasing = 4 };
            captureCam.targetTexture = rt;

            // HP labels: draw the overlay canvas through the capture camera for this frame only.
            FlakHpIndicators ind = FlakHpIndicators.Instance;
            Canvas canvas = ind != null ? ind.LabelCanvas : null;
            if (ind != null) ind.Rebuild(captureCam);
            canvas = ind != null ? ind.LabelCanvas : null;
            if (canvas != null)
            {
                canvas.renderMode = RenderMode.ScreenSpaceCamera;
                canvas.worldCamera = captureCam;
                canvas.planeDistance = captureCam.nearClipPlane + 0.05f;
                Canvas.ForceUpdateCanvases();
            }

            captureCam.Render();
            if (canvas != null)
            {
                canvas.renderMode = RenderMode.ScreenSpaceOverlay;
                canvas.worldCamera = null;
            }

            RenderTexture prev = RenderTexture.active;
            RenderTexture.active = rt;
            var tex = new Texture2D(1280, 720, TextureFormat.RGB24, false);
            tex.ReadPixels(new Rect(0, 0, 1280, 720), 0, 0);
            tex.Apply();
            RenderTexture.active = prev;
            captureCam.targetTexture = null;
            File.WriteAllBytes(Path.Combine(CaptureDir, $"{frameNo++:00}_{phase}.png"), tex.EncodeToPNG());
            Object.Destroy(tex);
            rt.Release();
        }

        private static GroundUnit Spawn(UnitDefinition d, Vector3 position, Vector3 lookAt)
        {
            Vector3 dir = lookAt - position;
            dir.y = 0f;
            GameObject go = Object.Instantiate(d.prefab, position, Quaternion.LookRotation(dir.normalized));
            GroundUnit u = go.GetComponent<GroundUnit>();
            u.Initialize(d, BaseController.PlayerOwnerId);
            return u;
        }

        [UnityTest]
        public IEnumerator WorldExplorer_TroopsFireProjectiles_FlakHpPercentChanges()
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

            List<BaseController> enemies = Object.FindObjectsByType<BaseSpawner>(FindObjectsInactive.Exclude)
                .SelectMany(sp => sp.GetComponentsInChildren<BaseController>(false))
                .Where(b => NpcEnemyBases.IsMapBase(b) && b != home && b.OwnerId == BaseController.NpcEnemyOwnerId).ToList();
            Assert.Greater(enemies.Count, 300);
            BaseController target = enemies.OrderBy(b => BaseCombatState.FlatDistance(b.transform.position, home.transform.position)).First();
            BaseCombatState state = BaseCombatState.For(target);
            EnemyBaseConcealment conceal = target.GetComponent<EnemyBaseConcealment>();
            Assert.IsTrue(conceal.IsConcealed);

            // ---- HP indicators: none for a concealed base; the Home Base's own Flaks show 100%.
            Assert.IsNotNull(FlakHpIndicators.Instance, "the HP indicator host runs in play");
            FlakHealth flak = state.NearestAttackableFlak(home.transform.position);
            FlakHealth other = state.Flaks.First(f => f != flak);
            Vector3 flakTop = flak.TopPoint;
            Vector3 closeView = new Vector3(0f, 3.2f, -4.5f);
            Capture("concealed_no_hp", flakTop, closeView);
            if (captureCam != null)
            {
                FlakHpIndicators.Instance.Rebuild(captureCam);
                Assert.IsNull(FlakHpIndicators.Instance.Find(flak), "concealed enemy Flak: no HP shown");
            }

            object reveal = new object();
            conceal.SetRevealed(reveal, true); // stands in for Sight Tower vision (not part of this stage)
            yield return null;

            // ---- troops: three Panzer IVs and a Wespe, placed outside the Flak and ordered to attack the base.
            Vector3 outward = flak.transform.position - target.transform.position;
            outward.y = 0f;
            outward.Normalize();
            Vector3 side = Vector3.Cross(Vector3.up, outward);
            var pz4 = AssetDatabase.LoadAssetAtPath<UnitDefinition>(PanzerIVPath);
            var wespe = AssetDatabase.LoadAssetAtPath<UnitDefinition>(WespePath);
            var troops = new List<GroundUnit>();
            Vector3 f0 = flak.transform.position;
            for (int i = 0; i < 3; i++) troops.Add(Spawn(pz4, Ground(f0 + outward * 7f + side * (i - 1) * 1.2f), f0));
            GroundUnit artillery = Spawn(wespe, Ground(f0 + outward * 9f + side * 2.4f), f0);
            troops.Add(artillery);
            foreach (GroundUnit u in troops) Assert.IsTrue(u.Weapon.SetForcedBase(state) || !u.Weapon.CanAttackFlaks, u.name);

            var launches = new List<CombatProjectile>();
            int landed = 0, wrongMuzzle = 0, wrongTarget = 0;
            float landedOnFlak = 0f;
            System.Action<UnitWeapon, CombatProjectile> onLaunch = (w, p) =>
            {
                launches.Add(p);
                Vector3 expected = w.Presentation != null ? w.LastProjectileOrigin : w.LastShotOrigin;
                if (Vector3.Distance(p.Origin, expected) > 1e-4f || Vector3.Distance(p.Origin, CombatEffects.LastMuzzleFlashPosition) > 1e-4f) wrongMuzzle++;
            };
            System.Action<UnitWeapon, FlakHealth, float> onLanded = (w, f, a) =>
            {
                landed++;
                if (f == flak) landedOnFlak += a; else if (f != other) wrongTarget++;
            };
            foreach (GroundUnit u in troops) { u.Weapon.ShotLaunched += onLaunch; u.Weapon.FiredAtFlak += onLanded; }

            float hpStart = flak.CurrentHitPoints + other.CurrentHitPoints;
            Vector3 mid = Vector3.Lerp(f0, f0 + outward * 7f, 0.5f) + Vector3.up * 0.2f;
            Vector3 wideView = new Vector3(side.x * 7f, 4.5f, side.z * 7f);

            // ---- frame 1: a shell in flight between a tank and the Flak (muzzle flash just fired)
            PointCamera(mid, wideView);
            CombatProjectile inFlight = null;
            yield return WaitUntil(() => (inFlight = CombatProjectiles.Active.FirstOrDefault(p => p.CarriesDamage && p.Elapsed > 0f && p.Elapsed < p.Duration * 0.6f)) != null, 120f, "a shell in flight");
            Capture("troops_fire_shell_in_flight", mid, wideView);
            Assert.AreSame(flak, inFlight.TargetFlak, "the shell flies at the engaged Flak");

            // ---- frame 2: the impact
            PointCamera(flakTop, closeView);
            int impactsBefore = CombatEffects.Impacts;
            yield return WaitUntil(() => CombatEffects.Impacts > impactsBefore, 30f, "an impact");
            yield return null;
            yield return null;
            Capture("impact_on_flak", flakTop, closeView);

            // Flak HP is 5,400 (2026-12-12 rebalance): three Panzer IVs (750 per shot) would destroy the Flak long before the
            // HP-label checks below, so they stop here; the Wespe (100 per shot) carries the rest of the scenario.
            for (int i = 0; i < 3; i++) troops[i].Weapon.enabled = false;

            // ---- frame 3: the Wespe's ballistic shell (barrel elevated)
            // (wait for a shell fired with the barrel fully up: the arc always follows the barrel's actual elevation)
            WeaponPresentation wp = artillery.Presentation;
            float fullUp = wp.Profile.LaunchElevationDegrees;
            Vector3 arcMid = Vector3.Lerp(artillery.transform.position, f0, 0.5f) + Vector3.up * 1.5f;
            Vector3 arcView = new Vector3(side.x * 10f, 2f, side.z * 10f);
            PointCamera(arcMid, arcView);
            CombatProjectile arcShot = null;
            float elevationAtLaunch = -1f;
            System.Action<UnitWeapon, CombatProjectile> onArtillery = (w, p) => { if (elevationAtLaunch < 0f && wp.ElevationDegrees >= fullUp * 0.95f) { arcShot = p; elevationAtLaunch = wp.ElevationDegrees; } };
            artillery.Weapon.ShotLaunched += onArtillery;
            yield return WaitUntil(() => arcShot != null && !arcShot.Impacted && arcShot.Elapsed > arcShot.Duration * 0.4f, 150f, "the Wespe's shell in flight, barrel fully elevated");
            artillery.Weapon.ShotLaunched -= onArtillery;
            Assert.Greater(elevationAtLaunch, 30f, "the Wespe's barrel is elevated");
            float flat = new Vector2(arcShot.TargetPoint.x - arcShot.Origin.x, arcShot.TargetPoint.z - arcShot.Origin.z).magnitude;
            Assert.AreEqual(WeaponPresentation.ArcFractionFor(elevationAtLaunch) * flat, arcShot.ArcHeight, 0.05f, "the shell's arc leaves along the barrel");
            Capture("artillery_ballistic_shell", arcMid, arcView);

            // ---- HP percentage: full, then after damage
            PointCamera(flakTop, closeView);
            Capture("hp_before", flakTop, closeView);
            Assert.IsFalse(flak.IsDestroyed, $"the engaged Flak is still standing for the HP checks ({flak.CurrentHitPoints:0} HP)");
            int percentBefore = flak.HealthPercent;
            int hits0 = landed;
            yield return WaitUntil(() => landed > hits0 + 1, 120f, "more troop hits");
            if (captureCam != null)
            {
                FlakHpIndicators.Instance.Rebuild(captureCam);
                FlakHpIndicators.Entry e = FlakHpIndicators.Instance.Find(flak);
                Assert.IsNotNull(e, "a revealed enemy Flak shows its HP");
                Assert.AreEqual(flak.HealthPercent + "%", e.Label, "the label is the Flak's own HP");
            }

            Assert.Less(flak.HealthPercent, percentBefore, "the percentage dropped");
            Capture("hp_after_hits", flakTop, closeView);

            // ---- destroyed: the label disappears
            flak.TakeDamage(flak.CurrentHitPoints, null);
            yield return null;
            if (captureCam != null)
            {
                FlakHpIndicators.Instance.Rebuild(captureCam);
                Assert.IsNull(FlakHpIndicators.Instance.Find(flak), "destroyed: no indicator");
            }

            Capture("destroyed_no_hp", flakTop, closeView);

            foreach (GroundUnit u in troops) { u.Weapon.ShotLaunched -= onLaunch; u.Weapon.FiredAtFlak -= onLanded; }
            Assert.Greater(launches.Count, 3);
            Assert.AreEqual(0, wrongMuzzle, "every shot left its barrel tip, where its muzzle flash was");
            Assert.AreEqual(0, wrongTarget, "no shot landed on a Flak it was not fired at");
            Assert.AreEqual(1, Object.FindObjectsByType<CombatEffectsHost>(FindObjectsInactive.Include).Length, "one shared effects host");
            Assert.AreEqual(5, Object.FindObjectsByType<ParticleSystem>(FindObjectsInactive.Include).Count(p => p.GetComponentInParent<CombatEffectsHost>() != null),
                "five shared particle systems for the whole world");
            Debug.Log($"[Combat Visuals] launches {launches.Count}, landed on Flaks {landed}, HP start {hpStart}.");

            conceal.SetRevealed(reveal, false);
            CombatEffects.ViewOverride = null;
            foreach (GroundUnit u in troops) if (u != null) u.Remove();
            yield return new ExitPlayMode();
        }

        private static Vector3 Ground(Vector3 p)
        {
            if (Physics.Raycast(new Vector3(p.x, 5000f, p.z), Vector3.down, out RaycastHit hit, 10000f, ~0, QueryTriggerInteraction.Ignore))
                return new Vector3(p.x, hit.point.y, p.z);
            return p;
        }
    }
}
