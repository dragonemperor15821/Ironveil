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

namespace Ironveil.Units.Tests
{
    /// <summary>
    /// Play Mode, REAL World Explorer gameplay (real frames, real terrain, the scene's UnitSystemDriver): the T28 casemate
    /// tank destroyer aims with its WHOLE vehicle.
    ///   1. A group of three T28 is produced, deploys, and marches as a formation; a moving hostile target nearby never
    ///      makes a driving T28 turn off its route (movement owns the hull while driving).
    ///   2. Stationary target: the whole vehicle turns onto it smoothly, fires once aligned, and holds that heading through
    ///      the reload.
    ///   3. Moving target (circling): the hull keeps tracking it, also during every reload, one way only, and every shot
    ///      leaves aligned.
    ///   4. Group combat: all three T28 engage moving targets from their slots, every shot aligned, nobody leaves its slot.
    /// Throughout: no turret anywhere, the gun never rotates relative to the hull, hull / tracks / gun share the root's
    /// yaw (only the suspension's small pitch / roll moves the hull on the tracks).
    /// With the environment variable IRONVEIL_CAPTURE_DIR set, frames are also rendered there for a visual review.
    /// </summary>
    public class T28GameplayPlayModeTests
    {
        private const string ScenePath = "Assets/Scenes/Ironveil - World Explorer.unity";
        private const string T28Path = "Assets/Data/Units/WW2/Super Heavy Tank Destroyers/T28.asset";
        private const string TargetPath = "Assets/Data/Units/WW2/Light Tanks/Panzerkampfwagen 35t.asset";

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

        private static float HullError(GroundUnit u, GroundUnit target)
        {
            Vector3 to = target.transform.position - u.transform.position;
            to.y = 0f;
            Vector3 f = u.transform.forward;
            f.y = 0f;
            return Vector3.Angle(f, to);
        }

        /// <summary>Invariants of the casemate on every frame: no turret, the gun fixed in the hull, one shared yaw.</summary>
        private static void AssertCasemate(GroundUnit u, Quaternion gunRest, string phase)
        {
            Assert.IsNull(u.Turret.Turret, phase + ": no turret");
            Assert.AreEqual(0f, u.Turret.LocalYaw, phase + ": nothing traverses on the hull");
            Assert.AreEqual(gunRest, u.Turret.Gun.localRotation, phase + ": the gun never rotates relative to the hull");
            Transform hull = u.Turret.Gun.parent;
            Assert.AreEqual("Hull", hull.name, phase);
            Transform gear = hull.Find("Running Gear");
            Transform model = hull.parent;
            // No part has a yaw of its own: the terrain tilt (Model) and the suspension (Hull / Running Gear) are pitch and
            // roll only, so the whole vehicle - hull, tracks and gun - turns only with the root.
            foreach (Transform part in new[] { model, hull, gear, u.Turret.Gun })
                Assert.AreEqual(0f, LocalYaw(part), 0.2f, phase + ": " + part.name + " has no yaw of its own");
            float rootYaw = u.transform.eulerAngles.y;
            // World headings agree up to the projection of the small terrain / suspension tilt.
            Assert.AreEqual(0f, Mathf.DeltaAngle(rootYaw, YawOf(hull)), 2f, phase + ": hull heading = vehicle heading");
            Assert.AreEqual(0f, Mathf.DeltaAngle(rootYaw, YawOf(gear)), 2f, phase + ": tracks heading = vehicle heading");
            Assert.AreEqual(0f, Mathf.DeltaAngle(rootYaw, YawOf(u.Turret.Muzzle)), 2f, phase + ": gun heading = vehicle heading");
        }

        /// <summary>Twist of a transform about its parent's up axis (swing-twist decomposition), degrees.</summary>
        private static float LocalYaw(Transform t)
        {
            Quaternion q = t.localRotation;
            var twist = new Quaternion(0f, q.y, 0f, q.w);
            float m = Mathf.Sqrt(twist.y * twist.y + twist.w * twist.w);
            if (m < 1e-6f) return 0f;
            return Mathf.DeltaAngle(0f, 2f * Mathf.Atan2(twist.y / m, twist.w / m) * Mathf.Rad2Deg);
        }

        private static float YawOf(Transform t)
        {
            Vector3 f = t.forward;
            f.y = 0f;
            return Mathf.Atan2(f.x, f.z) * Mathf.Rad2Deg;
        }

        private void Capture(string phase, Vector3 focus, float height)
        {
            if (string.IsNullOrEmpty(CaptureDir)) return;
            if (captureCam == null)
            {
                captureCam = new GameObject("T28 Capture Camera").AddComponent<Camera>();
                captureCam.fieldOfView = 35f;
                captureCam.nearClipPlane = 0.05f;
                captureCam.farClipPlane = 500f;
                Camera main = Camera.main;
                if (main != null) { captureCam.clearFlags = main.clearFlags; captureCam.backgroundColor = main.backgroundColor; }
                captureCam.enabled = false;
            }

            captureCam.transform.position = focus + new Vector3(0f, height, -height * 0.35f);
            captureCam.transform.LookAt(focus);
            var rt = new RenderTexture(1280, 720, 24) { antiAliasing = 4 };
            captureCam.targetTexture = rt;
            captureCam.Render();
            RenderTexture prev = RenderTexture.active;
            RenderTexture.active = rt;
            var tex = new Texture2D(1280, 720, TextureFormat.RGB24, false);
            tex.ReadPixels(new Rect(0, 0, 1280, 720), 0, 0);
            tex.Apply();
            RenderTexture.active = prev;
            captureCam.targetTexture = null;
            File.WriteAllBytes(Path.Combine(CaptureDir, $"{phase}_{frameNo++:0000}.png"), tex.EncodeToPNG());
            Object.Destroy(tex);
            rt.Release();
        }

        private GroundUnit Target(UnitDefinition targetDef, Vector3 at)
        {
            GroundUnit t = Object.Instantiate(targetDef.prefab, at, Quaternion.identity).GetComponent<GroundUnit>();
            t.Initialize(targetDef, "ENEMY_GROUND_TEST");
            t.Weapon.enabled = false;
            t.Mover.SnapToGround();
            return t;
        }

        private static Vector3 Ground(Vector3 p)
        {
            if (GroundNavigation.TrySampleGround(p, out float h, out _)) p.y = h;
            return p;
        }

        /// <summary>The Home Base Flak switch is restored even when the test fails part-way (it is switched off below).</summary>
        [TearDown]
        public void RestoreFlakFire() => FlakFireControl.Enabled = true;

        [UnityTest]
        public IEnumerator T28_WholeVehicleAiming_StationaryMovingReloadAndGroupCombat_InRealGameplay()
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

            var t28 = AssetDatabase.LoadAssetAtPath<UnitDefinition>(T28Path);
            UnitDefinition targetDef = Object.Instantiate(AssetDatabase.LoadAssetAtPath<UnitDefinition>(TargetPath));
            targetDef.name = targetDef.displayName = "Test Ground Target";
            targetDef.unitId = "test_ground_target";
            targetDef.armour = 1e6f; // survives the measurement; destroyed explicitly
            ResourceManager resources = ResourceManager.Instance;

            // ---- produce a group of three T28 (exact costs through the normal checks) and let them deploy
            var units = new List<GroundUnit>();
            System.Action<BaseUnitProduction, GroundUnit> onProduced = (q, u) => units.Add(u);
            BaseUnitProduction.UnitProduced += onProduced;
            for (int i = 0; i < 3; i++)
            {
                foreach (UnitCost cost in t28.costs) Assert.IsTrue(resources.Ledger.TryAddAboveCapacity(cost.resource, cost.amount, out _));
                Assert.AreEqual(UnitProductionResult.Started, UnitProductionRules.TryStartOnLine(home, t28));
            }

            BaseUnitProduction line = UnitProductionRules.GetQueue(home);
            Time.timeScale = 8f;
            float produceEnd = Time.realtimeSinceStartup + 120f;
            while (units.Count < 3 && Time.realtimeSinceStartup < produceEnd)
            {
                line.Tick(t28.productionSeconds + 0.01); // completes the order in production; the next leaves when the gate is clear
                yield return null;
            }

            BaseUnitProduction.UnitProduced -= onProduced;
            Assert.AreEqual(3, units.Count);
            yield return WaitUntil(() => units.All(u => u.State == UnitState.Ready), 120f, "T28 deployment");
            Time.timeScale = 1f;
            foreach (GroundUnit u in units) u.Weapon.enabled = false; // quiet while marching to the test ground
            TroopGroups.Group group = TroopGroups.GroupOf(units[0]);
            Assert.AreEqual(3, group.Count, "one dedicated group of three");
            Quaternion gunRest = units[0].Turret.Gun.localRotation;

            // The hostile fixtures stand beside the Home Base deployment area, inside the Home Base's own L1 Flak band (8-10
            // from its centre since the 2026-12-12 range correction). Its fire (measured: 13 shots before phase 3) changes
            // which target dies when and confounds this TROOP-aim check, so Flak fire is off here; TearDown restores it.
            FlakFireControl.Enabled = false;

            // ---- 1. group march with a moving hostile target alongside: driving T28 keep to the formation route
            var selection = new GameObject("T28 Test Selection").AddComponent<UnitSelectionController>();
            selection.SelectGroup(group);
            Vector3 front = home.transform.forward;
            front.y = 0f;
            front.Normalize();
            Vector3 lateral = Vector3.Cross(Vector3.up, front);
            Vector3 centre0 = units.Aggregate(Vector3.zero, (a, u) => a + u.transform.position) / 3f;
            Vector3 destination = Ground(centre0 + front * 10f);
            Assert.IsTrue(selection.CommandMove(destination), "group move order");
            foreach (GroundUnit u in units) u.Weapon.enabled = true;
            GroundUnit runner = Target(targetDef, Ground(centre0 + lateral * 7f));
            int unalignedShots = 0;
            // Measured as the shell LEAVES the barrel (ShotLaunched): Fired is raised at impact (projectiles), when the
            // target has moved on and may be gone.
            System.Action<UnitWeapon, CombatProjectile> onFired = (w, p) =>
            {
                GroundUnit shooter = w.GetComponent<GroundUnit>();
                GroundUnit v = p.TargetUnit;
                if (v != null && HullError(shooter, v) > t28.aimToleranceDegrees + 0.5f) unalignedShots++;
            };
            foreach (GroundUnit u in units) u.Weapon.ShotLaunched += onFired;
            float marchEnd = Time.realtimeSinceStartup + 120f;
            Time.timeScale = 2f;
            while (GroupMovement.FormationOf(units[0]) != null)
            {
                if (Time.realtimeSinceStartup > marchEnd) Assert.Fail("the formation did not arrive");
                runner.transform.position = Ground(units[0].transform.position + lateral * 7f + front * Mathf.Sin(Time.time) * 2f);
                foreach (GroundUnit u in units) AssertCasemate(u, gunRest, "march");
                if (Time.frameCount % 6 == 0) Capture("1_march", units[0].transform.position, 4f);
                yield return null;
            }

            Time.timeScale = 1f;
            Object.Destroy(runner.gameObject);
            yield return null;
            Assert.AreEqual(0, unalignedShots, "no shot left unaligned while marching");
            foreach (GroundUnit u in units) Assert.Less(Vector3.Distance(Vector3.ProjectOnPlane(u.transform.position - destination, Vector3.up), Vector3.zero), 3f, u.name + " arrived with the formation");

            // ---- 2. stationary target to the side of one T28
            GroundUnit a0 = units[0];
            foreach (GroundUnit u in units.Skip(1)) u.Weapon.enabled = false;
            Vector3 pos0 = a0.transform.position;
            Vector3 side = Quaternion.Euler(0f, 100f, 0f) * a0.transform.forward;
            GroundUnit still = Target(targetDef, Ground(pos0 + side * 7f));
            float maxStep = 0f, prevYaw = a0.transform.eulerAngles.y;
            int shots0 = a0.Weapon.ShotsFired, reloadFrames = 0;
            float reloadDrift = 0f, alignedYaw = float.NaN, settledMin = float.MaxValue, settledMax = float.MinValue;
            float t0 = Time.time;
            while (Time.time - t0 < 14f)
            {
                yield return null;
                float yaw = a0.transform.eulerAngles.y;
                float rate = Mathf.Abs(Mathf.DeltaAngle(prevYaw, yaw)) / Mathf.Max(1e-4f, Time.deltaTime);
                maxStep = Mathf.Max(maxStep, rate);
                prevYaw = yaw;
                AssertCasemate(a0, gunRest, "stationary");
                if (a0.Weapon.ShotsFired > shots0 && float.IsNaN(alignedYaw)) alignedYaw = yaw;
                if (!float.IsNaN(alignedYaw) && a0.Weapon.ReloadRemaining > 0f)
                {
                    reloadFrames++;
                    // During the reload the vehicle keeps facing the target (within the firing tolerance; the first
                    // shot leaves at the tolerance edge and the hull then closes the last degree).
                    reloadDrift = Mathf.Max(reloadDrift, HullError(a0, still));
                    if (t28.reloadSeconds - a0.Weapon.ReloadRemaining > 1f)
                    {
                        settledMin = Mathf.Min(settledMin, yaw);
                        settledMax = Mathf.Max(settledMax, yaw);
                    }
                }

                if (Time.frameCount % 5 == 0) Capture("2_stationary", pos0, 6f);
            }

            Assert.Greater(a0.Weapon.ShotsFired - shots0, 1, "fired, reloaded, fired again");
            Assert.LessOrEqual(HullError(a0, still), t28.aimToleranceDegrees, "the whole vehicle faces the target");
            Assert.LessOrEqual(maxStep, t28.hullTurnDegreesPerSecond * 1.01f + 1f, "turned at the hull rate, never snapped");
            Assert.Greater(reloadFrames, 10, "reload frames observed");
            Assert.LessOrEqual(reloadDrift, t28.aimToleranceDegrees + 0.01f, "kept facing the target through every reload");
            Assert.Less(settledMax - settledMin, 0.05f, "and holds a steady heading once settled");
            // Hull clearance (2026-12-11): a T28 next to its group mates may be nudged aside (never driven) to turn its whole
            // hull without overlapping them - bounded by half a hull length.
            Assert.LessOrEqual(Vector3.Distance(pos0, a0.transform.position), a0.Mover.MaxAimDisplacement + 0.01f, "aiming never drove the vehicle (hull-clearance nudge within the T28's cap only)");
            Object.Destroy(still.gameObject);
            yield return null;

            // ---- 3. moving target circling the T28 (20 deg/s, radius 7): tracking through every reload, one way only
            GroundUnit circler = Target(targetDef, Ground(pos0 + a0.transform.forward * 7f));
            float angle = 0f, maxLateError = 0f, maxReloadError = 0f, lastSign = 0f;
            int reversals = 0, shotsMoving = 0, reloadSamples = 0;
            bool locked = false;
            int before = a0.Weapon.ShotsFired;
            unalignedShots = 0;
            Vector3 baseFwd = a0.transform.forward;
            prevYaw = a0.transform.eulerAngles.y;
            t0 = Time.time;
            while (Time.time - t0 < 24f)
            {
                angle += 20f * Time.deltaTime;
                circler.transform.position = Ground(pos0 + Quaternion.Euler(0f, angle, 0f) * baseFwd * 7f);
                yield return null;
                float yaw = a0.transform.eulerAngles.y;
                float step = Mathf.DeltaAngle(prevYaw, yaw);
                prevYaw = yaw;
                // Counted once the T28 has ACQUIRED the circling target and its hull has locked on. Before that it may
                // still be finishing the previous phase's turn, or - for up to one target scan (targetScanSeconds) after
                // the phase-2 target was removed - resuming a formation facing that the aim had held back (documented
                // GroundMover rule). Neither is oscillation while tracking. (2026-12-22: the hull merely starting on the
                // circler's bearing was not proof of a lock and made this count depend on frame timing.)
                if (!locked && a0.Weapon.Target == circler && HullError(a0, circler) <= t28.aimToleranceDegrees) locked = true;
                if (locked && Mathf.Abs(step) > 1e-3f)
                {
                    if (lastSign != 0f && Mathf.Sign(step) != lastSign)
                    {
                        reversals++;
                        Debug.Log($"[T28 gameplay] reversal at {Time.time - t0:0.00} s: step {step:0.0000} deg, hull error {HullError(a0, circler):0.00} deg, " +
                                  $"moved {Vector3.Distance(pos0, a0.transform.position):0.000} from its place, Flak shots so far {FlakFireControl.Shots}");
                    }
                    lastSign = Mathf.Sign(step);
                }

                AssertCasemate(a0, gunRest, "moving target");
                if (Time.time - t0 > 3f)
                {
                    float err = HullError(a0, circler);
                    maxLateError = Mathf.Max(maxLateError, err);
                    if (a0.Weapon.ReloadRemaining > 0f) { maxReloadError = Mathf.Max(maxReloadError, err); reloadSamples++; }
                }

                if (Time.frameCount % 5 == 0) Capture("3_moving", pos0, 9f);
            }

            shotsMoving = a0.Weapon.ShotsFired - before;
            Debug.Log($"[T28 gameplay] moving target: shots {shotsMoving}, max tracking error {maxLateError:0.00} deg, during reload {maxReloadError:0.00} deg ({reloadSamples} frames), reversals {reversals}");
            Assert.GreaterOrEqual(shotsMoving, 4, "fires on its 5 s cycle while tracking (24 s)");
            Assert.AreEqual(0, unalignedShots, "every shot left aligned");
            Assert.Less(maxLateError, 3f, "the hull keeps on the moving target");
            Assert.Greater(reloadSamples, 30);
            Assert.Less(maxReloadError, 3f, "and keeps tracking it during the reload");
            Assert.AreEqual(0, reversals, "turned one way only (no oscillation)");
            Assert.LessOrEqual(Vector3.Distance(pos0, a0.transform.position), a0.Mover.MaxAimDisplacement + 0.01f, "the tracking never drove the vehicle (hull-clearance nudge within the T28's cap only)");
            Object.Destroy(circler.gameObject);
            yield return null;

            // ---- 4. group combat: all three T28 from their slots against two targets crossing in front of the block
            foreach (GroundUnit u in units) u.Weapon.enabled = true;
            var slots = units.Select(u => u.transform.position).ToList();
            var shotsBefore = units.Select(u => u.Weapon.ShotsFired).ToList();
            Vector3 c = units.Aggregate(Vector3.zero, (acc, u) => acc + u.transform.position) / 3f;
            Vector3 fwd = units[0].transform.forward;
            Vector3 right = Vector3.Cross(Vector3.up, fwd);
            GroundUnit crossA = Target(targetDef, Ground(c + fwd * 7f - right * 6f));
            GroundUnit crossB = Target(targetDef, Ground(c + fwd * 8.5f + right * 6f));
            unalignedShots = 0;
            t0 = Time.time;
            while (Time.time - t0 < 16f)
            {
                float s = (Time.time - t0) / 16f;
                crossA.transform.position = Ground(c + fwd * 7f + right * Mathf.Lerp(-6f, 6f, s));
                crossB.transform.position = Ground(c + fwd * 8.5f + right * Mathf.Lerp(6f, -6f, s));
                yield return null;
                foreach (GroundUnit u in units) AssertCasemate(u, gunRest, "group combat");
                if (Time.frameCount % 5 == 0) Capture("4_group", c, 8f);
            }

            for (int i = 0; i < units.Count; i++)
            {
                Assert.Greater(units[i].Weapon.ShotsFired - shotsBefore[i], 1, units[i].name + " fired in the group fight");
                Assert.LessOrEqual(Vector3.Distance(slots[i], units[i].transform.position), units[i].Mover.MaxAimDisplacement + GroundMover.ParkedSlotTolerance, units[i].name + " held its slot (hull-clearance nudge within the T28's cap only)");
            }

            Assert.AreEqual(0, unalignedShots, "every group shot left aligned with its hull");
            foreach (GroundUnit u in units) u.Weapon.ShotLaunched -= onFired;
            Object.Destroy(crossA.gameObject);
            Object.Destroy(crossB.gameObject);
            if (selection != null) Object.Destroy(selection.gameObject);
            if (captureCam != null) Object.Destroy(captureCam.gameObject);
            Object.Destroy(targetDef);
            Time.timeScale = 1f;
            yield return new ExitPlayMode();
        }
    }
}
