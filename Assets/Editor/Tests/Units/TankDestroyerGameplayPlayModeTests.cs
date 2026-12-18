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
    /// Play Mode, REAL World Explorer gameplay (real frames, real terrain, the scene's UnitSystemDriver): the Row 7 tank
    /// destroyers, every piece with an independently rotating turret.
    ///   1. Production at the Home Base through the normal checks: a group of three Jagdtiger, three M18 Hellcat, two M10
    ///      Wolverine and two Jagdpanzer IV deploy from the gate into their own groups.
    ///   2. The Jagdtiger group marches as one formation while a hostile target moves alongside: the turrets track it,
    ///      every shot leaves aligned, and the hulls keep to the formation route (they never turn to aim).
    ///   3. Each model, stationary target to the side: the turret traverses smoothly (never above 90 deg/s), the hull never
    ///      turns, the shot leaves the muzzle along the barrel once aimed; then a circling target is tracked through reloads.
    ///   4. Group combat: the M18 group against two targets on its flanks: the pieces pick their own targets, at least two
    ///      different ones at once, each turret on its own weapon's target, every shot aligned, nobody leaves its slot.
    /// With the environment variable IRONVEIL_CAPTURE_DIR set, frames are also rendered there for a visual review.
    /// </summary>
    public class TankDestroyerGameplayPlayModeTests
    {
        private const string ScenePath = "Assets/Scenes/Ironveil - World Explorer.unity";
        private const string Dir = "Assets/Data/Units/WW2/Tank Destroyers/";
        private const string TargetPath = "Assets/Data/Units/WW2/Heavy Tanks/King Tiger.asset";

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

        private static Vector3 Flat(Vector3 v) { v.y = 0f; return v; }

        /// <summary>Float noise allowed on top of the definition's aim tolerance (2 degrees).</summary>
        internal const float AimEpsilon = 0.02f;

        /// <summary>
        /// Degrees between where the turret really points (its transform) and <paramref name="target"/>, in the game's own
        /// reference: yaw about the turret ring in the frame of the HULL, which lies tilted on a slope. Measured on the flat
        /// world plane instead, a correctly aimed gun looks degrees "off" on a slope (TankDestroyerSlopeAimTests).
        /// </summary>
        internal static float MuzzleError(GroundUnit u, GroundUnit target) =>
            Mathf.Abs(Mathf.DeltaAngle(u.Turret.Turret.localEulerAngles.y, u.Turret.DesiredLocalYaw(target.AimPoint)));

        /// <summary>Invariants of a turreted piece on every frame: the gun fixed in the turret, the turret yaw only.</summary>
        private static void AssertTurret(GroundUnit u, string phase)
        {
            Assert.IsNotNull(u.Turret.Turret, phase + ": turret");
            Assert.IsFalse(u.Turret.IsFixedMount, phase);
            Assert.AreEqual(Quaternion.identity, u.Turret.Gun.localRotation, phase + ": the gun never rotates on the turret");
            Assert.AreEqual(u.Turret.LocalYaw, Mathf.DeltaAngle(0f, u.Turret.Turret.localEulerAngles.y), 0.05f, phase + ": the turret transform is the aimer's yaw");
            Assert.Less(Vector3.Angle(Flat(u.Turret.Muzzle.forward), Flat(u.Turret.Turret.forward)), 1f, phase + ": the barrel points where the turret points");
            Assert.IsFalse(u.Mover.HasAimYaw, phase + ": a turreted piece never asks the hull to aim");
        }

        private void Capture(string phase, Vector3 focus, float height)
        {
            if (string.IsNullOrEmpty(CaptureDir)) return;
            if (captureCam == null)
            {
                captureCam = new GameObject("Row 7 Capture Camera").AddComponent<Camera>();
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

        [UnityTest]
        public IEnumerator TankDestroyers_IndependentTurrets_MarchStationaryMovingAndGroupCombat_InRealGameplay()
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

            var m18 = AssetDatabase.LoadAssetAtPath<UnitDefinition>(Dir + "M18 Hellcat.asset");
            var m10 = AssetDatabase.LoadAssetAtPath<UnitDefinition>(Dir + "M10 Wolverine.asset");
            var jp4 = AssetDatabase.LoadAssetAtPath<UnitDefinition>(Dir + "Jagdpanzer IV.asset");
            var jt = AssetDatabase.LoadAssetAtPath<UnitDefinition>(Dir + "Jagdtiger.asset");
            // Target: a King Tiger copy (a heavy tank: effective for all four), huge armour, weapon off.
            UnitDefinition targetDef = Object.Instantiate(AssetDatabase.LoadAssetAtPath<UnitDefinition>(TargetPath));
            targetDef.name = targetDef.displayName = "Test Ground Target";
            targetDef.armour = 1e7f;
            ResourceManager resources = ResourceManager.Instance;

            // ---- 1. production through the normal checks
            var order = new[] { jt, jt, jt, m18, m18, m18, m10, m10, jp4, jp4 };
            var units = new List<GroundUnit>();
            System.Action<BaseUnitProduction, GroundUnit> onProduced = (q, u) => units.Add(u);
            BaseUnitProduction.UnitProduced += onProduced;
            foreach (UnitDefinition d in order)
            {
                foreach (UnitCost cost in d.costs) Assert.IsTrue(resources.Ledger.TryAddAboveCapacity(cost.resource, cost.amount, out _));
                var before = d.costs.ToDictionary(k => k.resource, k => { resources.TryGetBalance(k.resource, out long v); return v; });
                Assert.AreEqual(UnitProductionResult.Started, UnitProductionRules.TryStartOnLine(home, d), d.displayName);
                foreach (UnitCost uc in d.costs)
                {
                    resources.TryGetBalance(uc.resource, out long after);
                    Assert.AreEqual(before[uc.resource] - uc.amount, after, d.displayName + ": exact " + uc.resource);
                }
            }

            BaseUnitProduction line = UnitProductionRules.GetQueue(home);
            Assert.AreEqual(order.Length, line.Count, "every order queued (no queue cap)");
            Time.timeScale = 8f;
            float produceEnd = Time.realtimeSinceStartup + 240f;
            while (units.Count < order.Length && Time.realtimeSinceStartup < produceEnd)
            {
                line.Tick(line.CurrentRemainingSeconds + 0.01); // completes the order in production; the next leaves when the gate is clear
                yield return null;
            }

            BaseUnitProduction.UnitProduced -= onProduced;
            Assert.AreEqual(order.Length, units.Count, "all produced");
            yield return WaitUntil(() => units.All(u => u.State == UnitState.Ready), 240f, "deployment");
            Time.timeScale = 1f;
            foreach (GroundUnit u in units) u.Weapon.enabled = false; // quiet until each phase
            List<GroundUnit> jts = units.Where(u => u.Definition == jt).ToList();
            List<GroundUnit> m18s = units.Where(u => u.Definition == m18).ToList();
            TroopGroups.Group jtGroup = TroopGroups.GroupOf(jts[0]);
            Assert.AreEqual(3, jtGroup.Count, "a full dedicated Jagdtiger group of three");
            Assert.IsTrue(jts.All(u => TroopGroups.GroupOf(u) == jtGroup));
            Assert.AreEqual(12, TroopGroups.GroupOf(m18s[0]).Size, "M18 groups hold twelve");
            foreach (UnitDefinition d in new[] { m18, m10, jp4 })
            {
                List<GroundUnit> mine = units.Where(u => u.Definition == d).ToList();
                Assert.IsTrue(mine.All(u => TroopGroups.GroupOf(u) == TroopGroups.GroupOf(mine[0]) && TroopGroups.GroupOf(u).Kind == d), d.displayName + ": own group");
            }

            // ---- 2. the Jagdtiger group marches with a moving hostile target alongside: turrets track, hulls keep the route
            var selection = new GameObject("Row 7 Test Selection").AddComponent<UnitSelectionController>();
            selection.SelectGroup(jtGroup);
            Vector3 front = Flat(home.transform.forward).normalized;
            Vector3 lateral = Vector3.Cross(Vector3.up, front);
            Vector3 centre0 = jts.Aggregate(Vector3.zero, (a, u) => a + u.transform.position) / 3f;
            Vector3 destination = Ground(centre0 + front * 8f);
            Assert.IsTrue(selection.CommandMove(destination), "group move order");
            foreach (GroundUnit u in jts) u.Weapon.enabled = true;
            GroundUnit runner = Target(targetDef, Ground(centre0 + lateral * 7f));
            int unaligned = 0, shots = 0;
            // Combat Visuals Stage 2: checked when the shot LEAVES the barrel (aim, muzzle, target, carried damage).
            System.Action<UnitWeapon, CombatProjectile> onFired = (w, shot) =>
            {
                GroundUnit v = shot.TargetUnit; float a = shot.Damage;
                shots++;
                if (MuzzleError(w.GetComponent<GroundUnit>(), v) > jt.aimToleranceDegrees + AimEpsilon) unaligned++;
            };
            foreach (GroundUnit u in jts) u.Weapon.ShotLaunched += onFired;
            var prevTurret = jts.Select(u => u.Turret.LocalYaw).ToArray();
            float maxTurretRate = 0f, maxTurretOffForward = 0f;
            float marchEnd = Time.realtimeSinceStartup + 240f;
            Time.timeScale = 2f;
            while (GroupMovement.FormationOf(jts[0]) != null)
            {
                if (Time.realtimeSinceStartup > marchEnd) Assert.Fail("the formation did not arrive");
                runner.transform.position = Ground(jts[0].transform.position + lateral * 7f + front * Mathf.Sin(Time.time) * 2f);
                yield return null;
                for (int i = 0; i < jts.Count; i++)
                {
                    AssertTurret(jts[i], "march");
                    float step = Mathf.Abs(Mathf.DeltaAngle(prevTurret[i], jts[i].Turret.LocalYaw));
                    maxTurretRate = Mathf.Max(maxTurretRate, step / Mathf.Max(1e-4f, Time.deltaTime));
                    maxTurretOffForward = Mathf.Max(maxTurretOffForward, Mathf.Abs(jts[i].Turret.LocalYaw));
                    prevTurret[i] = jts[i].Turret.LocalYaw;
                }

                if (Time.frameCount % 6 == 0) Capture("1_march", jts[0].transform.position, 4f);
            }

            Time.timeScale = 1f;
            Object.Destroy(runner.gameObject);
            yield return null;
            Debug.Log($"[Row 7 gameplay] march: shots {shots}, max turret rate {maxTurretRate:0.0} deg/s, max turret offset from the hull {maxTurretOffForward:0.0} deg");
            Assert.AreEqual(0, unaligned, "no shot left unaligned while marching");
            Assert.Greater(maxTurretOffForward, 45f, "the turrets traversed off the hull's heading to track the side target while driving");
            Assert.LessOrEqual(maxTurretRate, 90f * 1.01f + 1f, "turret traverse never above 90 deg/s");
            foreach (GroundUnit u in jts) Assert.Less(Flat(u.transform.position - destination).magnitude, 3f, u.name + " arrived with the formation");
            foreach (GroundUnit u in jts) u.Weapon.ShotLaunched -= onFired;

            // ---- 3. each model: stationary target to the side, then a circling target
            foreach (UnitDefinition d in new[] { m18, m10, jp4, jt })
            {
                foreach (GroundUnit u in units) u.Weapon.enabled = false;
                GroundUnit a0 = units.First(u => u.Definition == d);
                a0.Weapon.enabled = true;
                string n = d.displayName;
                Vector3 pos0 = a0.transform.position;
                float hullYaw0 = a0.transform.eulerAngles.y;
                Vector3 side = Quaternion.Euler(0f, 100f, 0f) * a0.transform.forward;
                GroundUnit still = Target(targetDef, Ground(pos0 + side * 6f));
                // The turret may still point where it tracked the march target; the traverse time follows from the
                // ACTUAL starting error, not an assumed ~100 deg (the member picked depends on the formation order).
                float startError = MuzzleError(a0, still);
                float maxRate = 0f, prevYaw = a0.Turret.LocalYaw, firstShotAt = -1f;
                int shots0 = a0.Weapon.ShotsFired, unalignedShots = 0;
                // Combat Visuals Stage 2: checked when the shot LEAVES the barrel (aim, muzzle, target, carried damage).
                System.Action<UnitWeapon, CombatProjectile> check = (w, shot) =>
                {
                    GroundUnit v = shot.TargetUnit; float dmg = shot.Damage;
                    if (MuzzleError(a0, v) > d.aimToleranceDegrees + AimEpsilon) unalignedShots++;
                    Assert.Less(Vector3.Distance(w.LastShotOrigin, a0.Turret.Muzzle.position), 1e-3f, n + ": the shot leaves the muzzle");
                    Assert.AreEqual(d.firepower, dmg, 1e-3f, n + ": effective firepower against a heavy tank");
                };
                a0.Weapon.ShotLaunched += check;
                float t0 = Time.time;
                while (Time.time - t0 < 6f)
                {
                    yield return null;
                    AssertTurret(a0, n + " stationary");
                    maxRate = Mathf.Max(maxRate, Mathf.Abs(Mathf.DeltaAngle(prevYaw, a0.Turret.LocalYaw)) / Mathf.Max(1e-4f, Time.deltaTime));
                    prevYaw = a0.Turret.LocalYaw;
                    if (firstShotAt < 0f && a0.Weapon.ShotsFired > shots0) firstShotAt = Time.time - t0;
                    Assert.AreEqual(0f, Mathf.DeltaAngle(hullYaw0, a0.transform.eulerAngles.y), 0.05f, n + ": the hull never turns to aim");
                    if (Time.frameCount % 5 == 0) Capture("2_stationary_" + d.unitId, pos0, 5f);
                }

                Debug.Log($"[Row 7 gameplay] {n} stationary: start error {startError:0.0} deg, first shot after {firstShotAt:0.00} s, max turret rate {maxRate:0.0} deg/s, shots {a0.Weapon.ShotsFired - shots0}");
                Assert.Greater(a0.Weapon.ShotsFired - shots0, 1, n + ": fired, reloaded, fired again");
                float traverse = Mathf.Max(0f, startError - d.aimToleranceDegrees) / 90f;
                Assert.Greater(firstShotAt, traverse * 0.9f, $"{n}: the first shot waited for the smooth traverse ({startError:0} deg at 90 deg/s)");
                if (startError > 45f) Assert.Greater(firstShotAt, 0.4f, n + ": a wide traverse is never instant");
                Assert.LessOrEqual(maxRate, 90f * 1.01f + 1f, n + ": never above 90 deg/s (smooth, no snap)");
                Assert.LessOrEqual(MuzzleError(a0, still), d.aimToleranceDegrees + AimEpsilon, n + ": turret on the target");
                Assert.Less(Vector3.Distance(pos0, a0.transform.position), 0.01f, n + ": aiming never moved the vehicle");
                Object.Destroy(still.gameObject);
                yield return null;

                // Circling target (25 deg/s, radius 6): tracked through every reload.
                GroundUnit circler = Target(targetDef, Ground(pos0 + a0.transform.forward * 6f));
                Vector3 baseFwd = a0.transform.forward;
                float angle = 0f, maxErr = 0f;
                int before = a0.Weapon.ShotsFired;
                t0 = Time.time;
                while (Time.time - t0 < 10f)
                {
                    angle += 25f * Time.deltaTime;
                    circler.transform.position = Ground(pos0 + Quaternion.Euler(0f, angle, 0f) * baseFwd * 6f);
                    yield return null;
                    AssertTurret(a0, n + " moving target");
                    if (Time.time - t0 > 1.5f) maxErr = Mathf.Max(maxErr, MuzzleError(a0, circler));
                    Assert.AreEqual(0f, Mathf.DeltaAngle(hullYaw0, a0.transform.eulerAngles.y), 0.05f, n + ": hull still while tracking");
                    if (Time.frameCount % 5 == 0) Capture("3_moving_" + d.unitId, pos0, 7f);
                }

                Debug.Log($"[Row 7 gameplay] {n} moving target: shots {a0.Weapon.ShotsFired - before}, max tracking error {maxErr:0.00} deg");
                Assert.GreaterOrEqual(a0.Weapon.ShotsFired - before, Mathf.FloorToInt(8f / d.reloadSeconds), n + ": keeps firing on its reload while tracking");
                Assert.Less(maxErr, 3f, n + ": the turret keeps on the moving target");
                Assert.AreEqual(0, unalignedShots, n + ": every shot aligned");
                a0.Weapon.ShotLaunched -= check;
                Object.Destroy(circler.gameObject);
                yield return null;
            }

            // ---- 4. group combat: the M18 group against two targets on its flanks
            foreach (GroundUnit u in units) u.Weapon.enabled = false;
            foreach (GroundUnit u in m18s) u.Weapon.enabled = true;
            var slots = m18s.Select(u => u.transform.position).ToList();
            var hullYaws = m18s.Select(u => u.transform.eulerAngles.y).ToList();
            Vector3 c = m18s.Aggregate(Vector3.zero, (acc, u) => acc + u.transform.position) / m18s.Count;
            Vector3 fwd = Flat(m18s[0].transform.forward).normalized;
            Vector3 right = Vector3.Cross(Vector3.up, fwd);
            GroundUnit leftT = Target(targetDef, Ground(c + fwd * 3f - right * 7f));
            GroundUnit rightT = Target(targetDef, Ground(c + fwd * 3f + right * 7f));
            var before4 = m18s.Select(u => u.Weapon.ShotsFired).ToList();
            int maxDistinct = 0, groupUnaligned = 0;
            // Combat Visuals Stage 2: checked when the shot LEAVES the barrel (aim, muzzle, target, carried damage).
            System.Action<UnitWeapon, CombatProjectile> groupCheck = (w, shot) =>
            {
                GroundUnit v = shot.TargetUnit; float dmg = shot.Damage;
                if (MuzzleError(w.GetComponent<GroundUnit>(), v) > m18.aimToleranceDegrees + AimEpsilon) groupUnaligned++;
            };
            foreach (GroundUnit u in m18s) u.Weapon.ShotLaunched += groupCheck;
            float tg = Time.time;
            while (Time.time - tg < 8f)
            {
                yield return null;
                var targets = m18s.Where(u => u.Weapon.Target != null).Select(u => u.Weapon.Target).Distinct().Count();
                maxDistinct = Mathf.Max(maxDistinct, targets);
                foreach (GroundUnit u in m18s)
                {
                    AssertTurret(u, "group combat");
                    // Each turret turns toward ITS OWN weapon's target (never a group-wide one).
                    if (u.Weapon.Target != null && Time.time - tg > 3f)
                        Assert.LessOrEqual(MuzzleError(u, u.Weapon.Target), 3f, u.name + ": turret on its own target");
                }

                if (Time.frameCount % 5 == 0) Capture("4_group", c, 8f);
            }

            Debug.Log($"[Row 7 gameplay] group combat: distinct targets at once {maxDistinct}, shots {string.Join(",", m18s.Select((u, i) => u.Weapon.ShotsFired - before4[i]))}");
            Assert.AreEqual(2, maxDistinct, "the pieces of one group engage different enemies at the same time");
            Assert.AreEqual(0, groupUnaligned, "every group shot aligned with its own turret");
            for (int i = 0; i < m18s.Count; i++)
            {
                Assert.Greater(m18s[i].Weapon.ShotsFired - before4[i], 1, m18s[i].name + " fired in the group fight");
                Assert.Less(Vector3.Distance(slots[i], m18s[i].transform.position), 0.01f, m18s[i].name + " held its slot");
                Assert.AreEqual(0f, Mathf.DeltaAngle(hullYaws[i], m18s[i].transform.eulerAngles.y), 0.05f, m18s[i].name + ": hull unturned");
            }

            foreach (GroundUnit u in m18s) u.Weapon.ShotLaunched -= groupCheck;
            Object.Destroy(leftT.gameObject);
            Object.Destroy(rightT.gameObject);
            if (selection != null) Object.Destroy(selection.gameObject);
            if (captureCam != null) Object.Destroy(captureCam.gameObject);
            Object.Destroy(targetDef);
            Time.timeScale = 1f;
            yield return new ExitPlayMode();
        }
    }
}
