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
    /// Play Mode, REAL World Explorer gameplay (real frames, real terrain, the scene's UnitSystemDriver): the Row 4 Anti-Rail
    /// (Sd.Kfz. 234/4 PaKwagen, Panzerwerfer 42) and Anti-Boat (LVT(A)-4, M40 Gun Motor Carriage) vehicles.
    ///   1. Production at the Home Base through the normal checks (exact charges), deployment from the gate into their own
    ///      dedicated groups (a full group of eight Sd.Kfz. 234/4 and four M40); the four models render with their textures.
    ///   2. Each model surrounded by targets of EVERY invalid category (ground tank, helicopter, aircraft, the other
    ///      specialist domain) and one valid target to the side: only the valid one is engaged; the mount traverses (the
    ///      hull never turns), or for the M40 the whole hull turns; every shot aligned, from the muzzle, at the exact damage.
    ///   3. The Sd.Kfz. 234/4 group marches as one formation with a train and a boat moving alongside: the mounts track the
    ///      train, never the boat, the hulls keep the route.
    ///   4. M40 group combat: two boats on the flanks and a train between them: each M40 turns its own hull to its own
    ///      boat, the train is never touched.
    /// Trains, boats, helicopters and aircraft are TEST FIXTURES (King Tiger copies with that domain): the game has none yet.
    /// Alignment on real terrain uses 4 degrees: the hull tilts with the slope, so the flat-plane measurement differs from
    /// the aimer's (Row 7 note: up to 3.47 degrees on 20 degree slopes); the flat edit-mode tests check the 2 degree gate.
    /// With IRONVEIL_CAPTURE_DIR set, frames are rendered there for a visual review.
    /// </summary>
    public class RailNavalGameplayPlayModeTests
    {
        private const string ScenePath = "Assets/Scenes/Ironveil - World Explorer.unity";
        private const string TargetPath = "Assets/Data/Units/WW2/Heavy Tanks/King Tiger.asset";
        private const float TerrainTolerance = 4f;

        private static string CaptureDir => System.Environment.GetEnvironmentVariable("IRONVEIL_CAPTURE_DIR");
        private Camera captureCam;
        private int frameNo;
        private readonly List<Object> fixtures = new List<Object>();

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

        // Measured in the VEHICLE's plane (the up of the gun's mount, which includes the model's terrain tilt), the frame the
        // aimer aims in. A flat-world angle is not meaningful once ballistic guns elevate (Combat Visuals Stage 2): on a
        // tilted vehicle an elevated bore's flat heading shifts by about atan(tan(elevation) x sin(tilt)), e.g. ~11 degrees at
        // 45 degrees elevation on an 11 degree slope, although the gun is trained exactly on the target.
        private static float MuzzleError(GroundUnit u, GroundUnit target)
        {
            Vector3 up = u.Turret.Gun != null && u.Turret.Gun.parent != null ? u.Turret.Gun.parent.up : u.transform.up;
            return Vector3.Angle(Vector3.ProjectOnPlane(u.Turret.Muzzle.forward, up), Vector3.ProjectOnPlane(target.AimPoint - u.Turret.Muzzle.position, up));
        }

        private static float FlatMuzzleError(GroundUnit u, GroundUnit target) =>
            Vector3.Angle(Flat(u.Turret.Muzzle.forward), Flat(target.AimPoint - u.Turret.Muzzle.position));

        private static float Damage(GroundUnit t) => t.Health.MaxHealth - t.Health.CurrentHealth;

        private void Capture(string phase, Vector3 focus, float height)
        {
            if (string.IsNullOrEmpty(CaptureDir)) return;
            if (captureCam == null)
            {
                captureCam = new GameObject("Rail/Naval Capture Camera").AddComponent<Camera>();
                captureCam.fieldOfView = 35f;
                captureCam.nearClipPlane = 0.05f;
                captureCam.farClipPlane = 500f;
                Camera main = Camera.main;
                if (main != null) { captureCam.clearFlags = main.clearFlags; captureCam.backgroundColor = main.backgroundColor; }
                captureCam.enabled = false;
            }

            captureCam.transform.position = focus + new Vector3(0f, height, -height * 0.55f);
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

        private UnitDefinition FixtureDef(UnitDefinition kt, UnitDomain domain)
        {
            UnitDefinition d = Object.Instantiate(kt);
            d.name = d.displayName = "Test " + domain;
            if (domain != UnitDomain.Ground) d.unitId = "test_" + domain.ToString().ToLowerInvariant();
            d.domain = domain;
            d.armour = 1e7f;
            fixtures.Add(d);
            return d;
        }

        private static GroundUnit Target(UnitDefinition targetDef, Vector3 at)
        {
            GroundUnit t = Object.Instantiate(targetDef.prefab, at, Quaternion.identity).GetComponent<GroundUnit>();
            t.Initialize(targetDef, "ENEMY_TEST");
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
        public IEnumerator RailNaval_StrictTargets_Aiming_Groups_InRealWorldExplorerGameplay()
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
                BaseFlakDefence fd = home != null ? BaseConstruction.GetDefence(home) : null;
                stable = fd != null && fd.InitialStateApplied ? stable + 1 : 0;
            }

            var sdkfz = AssetDatabase.LoadAssetAtPath<UnitDefinition>("Assets/Data/Units/WW2/Anti-Rail/SdKfz 234-4 PaKwagen.asset");
            var werfer = AssetDatabase.LoadAssetAtPath<UnitDefinition>("Assets/Data/Units/WW2/Anti-Rail/Panzerwerfer 42.asset");
            var lvt = AssetDatabase.LoadAssetAtPath<UnitDefinition>("Assets/Data/Units/WW2/Anti-Boat/LVT(A)-4 Amphibious Assault Vehicle.asset");
            var m40 = AssetDatabase.LoadAssetAtPath<UnitDefinition>("Assets/Data/Units/WW2/Anti-Boat/M40 Gun Motor Carriage.asset");
            var kt = AssetDatabase.LoadAssetAtPath<UnitDefinition>(TargetPath);
            UnitDefinition trainDef = FixtureDef(kt, UnitDomain.Rail), boatDef = FixtureDef(kt, UnitDomain.Naval);
            UnitDefinition groundDef = FixtureDef(kt, UnitDomain.Ground), heliDef = FixtureDef(kt, UnitDomain.Helicopter), airDef = FixtureDef(kt, UnitDomain.Aircraft);
            ResourceManager resources = ResourceManager.Instance;

            // ---- 1. production through the normal checks
            var order = Enumerable.Repeat(sdkfz, 8).Concat(Enumerable.Repeat(werfer, 2)).Concat(Enumerable.Repeat(lvt, 2)).Concat(Enumerable.Repeat(m40, 4)).ToArray();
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
            Assert.AreEqual(order.Sum(d => (double)d.productionSeconds), line.QueueRemainingSeconds, 1e-3, "the queue holds every order's full time");
            Time.timeScale = 8f;
            float produceEnd = Time.realtimeSinceStartup + 300f;
            while (units.Count < order.Length && Time.realtimeSinceStartup < produceEnd)
            {
                line.Tick(line.CurrentRemainingSeconds + 0.01);
                yield return null;
            }

            BaseUnitProduction.UnitProduced -= onProduced;
            Assert.AreEqual(order.Length, units.Count, "all produced");
            // A troop destroyed before it reaches Ready can never deploy: fail at once with who, where and by what, instead
            // of waiting for the timeout (e.g. NPC Flak in reach of the Home Base deployment area).
            // Every troop destroyed before Ready is reported individually: identity, serial, the state immediately before
            // destruction, position, lethal hit and source, and the Flak picture at that moment (TroopLossLog).
            using (var losses = new TroopLossLog(units, home.transform.position, before => before != UnitState.Ready))
            {
                yield return WaitUntil(() =>
                {
                    if (losses.Count > 0 || units.Any(u => u == null || !u.IsAlive))
                        Assert.Fail($"{Mathf.Max(losses.Count, units.Count(u => u == null || !u.IsAlive))} of {units.Count} produced troops were destroyed before deployment completed:\n" +
                                    losses.Report());
                    return units.All(u => u.State == UnitState.Ready);
                }, 120f, "deployment");
            }
            Time.timeScale = 1f;
            foreach (GroundUnit u in units) u.Weapon.enabled = false;
            List<GroundUnit> sds = units.Where(u => u.Definition == sdkfz).ToList();
            List<GroundUnit> m40s = units.Where(u => u.Definition == m40).ToList();
            Assert.AreEqual(8, TroopGroups.GroupOf(sds[0]).Count, "a full dedicated group of eight Sd.Kfz. 234/4");
            Assert.AreEqual(4, TroopGroups.GroupOf(m40s[0]).Count, "a full dedicated group of four M40");
            foreach (UnitDefinition d in new[] { sdkfz, werfer, lvt, m40 })
            {
                List<GroundUnit> mine = units.Where(u => u.Definition == d).ToList();
                Assert.IsTrue(mine.All(u => TroopGroups.GroupOf(u) == TroopGroups.GroupOf(mine[0]) && TroopGroups.GroupOf(u).Kind == d), d.displayName + ": own group");
                Assert.AreEqual(d.groupSize, TroopGroups.GroupOf(mine[0]).Size, d.displayName + ": group size");
                // Rendering: every part renders with the imported textures.
                foreach (MeshRenderer r in mine[0].GetComponentsInChildren<MeshRenderer>().Where(r => r.name != "Turret Ring" && r.name != "Selection Ring"))
                {
                    Assert.IsTrue(r.enabled && r.gameObject.activeInHierarchy, d.displayName + " " + r.name + " renders");
                    Assert.IsNotNull(r.sharedMaterial, d.displayName + " " + r.name);
                    Assert.IsNotNull(r.sharedMaterial.GetTexture("_BaseMap"), d.displayName + " " + r.name + ": base colour texture");
                    Assert.IsNotNull(r.GetComponent<MeshFilter>().sharedMesh, d.displayName + " " + r.name);
                }

                Capture("0_model_" + d.unitId, mine[0].transform.position, 1.6f);
            }

            // ---- 2. each model: every invalid category around it, one valid target to the side
            foreach (UnitDefinition d in new[] { sdkfz, werfer, lvt, m40 })
            {
                // The hostile fixtures stand beside the Home Base deployment area, inside the Home Base's own L1 Flak band (8-10 from its
                // centre since the 2026-12-12 range correction; measured 9.75). That Flak would shoot them (20 per shot) and
                // confound this TROOP-weapon check, so Flak fire is off for the combat segment; TearDown restores it.
                FlakFireControl.Enabled = false;
                foreach (GroundUnit u in units) u.Weapon.enabled = false;
                GroundUnit a0 = units.First(u => u.Definition == d);
                a0.Weapon.enabled = true;
                string n = d.displayName;
                bool rail = d.Engages(UnitDomain.Rail);
                Vector3 pos0 = a0.transform.position, fwd0 = Flat(a0.transform.forward).normalized;
                float hullYaw0 = a0.transform.eulerAngles.y;
                var invalid = new List<GroundUnit>();
                UnitDefinition[] invalidDefs = { groundDef, heliDef, airDef, rail ? boatDef : trainDef };
                for (int i = 0; i < invalidDefs.Length; i++)
                    invalid.Add(Target(invalidDefs[i], Ground(pos0 + Quaternion.Euler(0f, -60f + 50f * i, 0f) * fwd0 * 3.5f)));
                GroundUnit valid = Target(rail ? trainDef : boatDef, Ground(pos0 + Quaternion.Euler(0f, 100f, 0f) * fwd0 * 6f));
                float maxRate = 0f, prevYaw = a0.Turret.LocalYaw, firstShotAt = -1f;
                int shots0 = a0.Weapon.ShotsFired, unaligned = 0, wrong = 0;
                // Combat Visuals Stage 2: checked when the shot LEAVES the barrel (aim, muzzle, target, carried damage).
                System.Action<UnitWeapon, CombatProjectile> check = (w, shot) =>
                {
                    GroundUnit v = shot.TargetUnit; float dmg = shot.Damage;
                    if (v != valid) wrong++;
                    if (MuzzleError(a0, v) > TerrainTolerance) unaligned++;
                    Debug.Log($"[Rail/Naval aim] {n}: vehicle-frame error {MuzzleError(a0, v):0.00} deg, flat-world error {FlatMuzzleError(a0, v):0.00} deg, " +
                              $"aimer error {a0.Turret.AimErrorDegrees:0.00} deg, mount tilt {Vector3.Angle(a0.Turret.Gun.parent.up, Vector3.up):0.00} deg, " +
                              $"gun elevation {Quaternion.Angle(Quaternion.identity, a0.Turret.Gun.localRotation):0.0} deg");
                    Assert.Less(Vector3.Distance(w.LastShotOrigin, a0.Turret.Muzzle.position), 1e-3f, n + ": the shot leaves the muzzle");
                    Assert.AreEqual(rail ? d.firepowerVsRail : d.firepowerVsNaval, dmg, 1e-3f, n + ": exact damage");
                };
                a0.Weapon.ShotLaunched += check;
                float t0 = Time.time;
                while (Time.time - t0 < Mathf.Max(8f, d.reloadSeconds * 2f + 3f))
                {
                    yield return null;
                    Assert.IsTrue(a0.Weapon.Target == null || a0.Weapon.Target == valid, n + ": never selects an invalid target");
                    if (d.HasFixedGun)
                    {
                        MountAssert.OnlyElevated(Quaternion.identity, a0.Turret.Gun.localRotation, MountAssert.MaxElevation(a0), n + ": the gun never traverses on the hull (elevation only)");
                    }
                    else
                    {
                        Assert.AreEqual(0f, Mathf.DeltaAngle(hullYaw0, a0.transform.eulerAngles.y), 0.05f, n + ": the hull never turns to aim");
                        maxRate = Mathf.Max(maxRate, Mathf.Abs(Mathf.DeltaAngle(prevYaw, a0.Turret.LocalYaw)) / Mathf.Max(1e-4f, Time.deltaTime));
                        prevYaw = a0.Turret.LocalYaw;
                    }

                    if (firstShotAt < 0f && a0.Weapon.ShotsFired > shots0) firstShotAt = Time.time - t0;
                    if (Time.frameCount % 6 == 0) Capture("1_targets_" + d.unitId, pos0, 6f);
                }

                Debug.Log($"[Rail/Naval gameplay] {n}: first shot {firstShotAt:0.00} s, shots {a0.Weapon.ShotsFired - shots0}, max mount rate {maxRate:0.0} deg/s");
                Assert.Greater(a0.Weapon.ShotsFired - shots0, 1, n + ": fired, reloaded, fired again");
                Assert.AreEqual(0, wrong, n + ": every shot at its own category");
                Assert.AreEqual(0, unaligned, n + ": every shot aligned");
                foreach (GroundUnit t in invalid) Assert.AreEqual(0f, Damage(t), $"{n}: no damage to the {t.Definition.domain} target");
                foreach (GroundUnit t in invalid) Assert.IsFalse(a0.CommandAttack(t), $"{n}: refuses an attack order on the {t.Definition.domain} target");
                Assert.Greater(Damage(valid), 0f, n);
                if (d.HasFixedGun)
                {
                    Assert.Greater(firstShotAt, 0.8f, n + ": waited for the hull to turn (~100 deg at 90 deg/s)");
                    Assert.LessOrEqual(MuzzleError(a0, valid), TerrainTolerance, n + ": the hull faces the target");
                    Assert.Less(Vector3.Distance(pos0, a0.transform.position), 0.05f, n + ": turned in place");
                }
                else
                {
                    Assert.Greater(firstShotAt, 1.4f, n + ": waited for the traverse (~100 deg at 60 deg/s)");
                    Assert.LessOrEqual(maxRate, 60f * 1.01f + 1f, n + ": smooth traverse, never above 60 deg/s");
                    Assert.LessOrEqual(MuzzleError(a0, valid), TerrainTolerance, n + ": mount on the target");
                    Assert.Less(Vector3.Distance(pos0, a0.transform.position), 0.01f, n + ": aiming never moved the vehicle");
                }

                a0.Weapon.ShotLaunched -= check;
                foreach (GroundUnit t in invalid) Object.Destroy(t.gameObject);
                Object.Destroy(valid.gameObject);
                yield return null;
            }

            // ---- 3. the Sd.Kfz. 234/4 group marches with a train and a boat moving alongside
            foreach (GroundUnit u in units) u.Weapon.enabled = false;
            TroopGroups.Group sdGroup = TroopGroups.GroupOf(sds[0]);
            var selection = new GameObject("Rail/Naval Test Selection").AddComponent<UnitSelectionController>();
            selection.SelectGroup(sdGroup);
            Vector3 front = Flat(home.transform.forward).normalized;
            Vector3 lateral = Vector3.Cross(Vector3.up, front);
            Vector3 centre0 = sds.Aggregate(Vector3.zero, (a, u) => a + u.transform.position) / sds.Count;
            Vector3 destination = Ground(centre0 + front * 8f);
            Assert.IsTrue(selection.CommandMove(destination), "group move order");
            foreach (GroundUnit u in sds) u.Weapon.enabled = true;
            GroundUnit train = Target(trainDef, Ground(centre0 + lateral * 7f));
            GroundUnit boat = Target(boatDef, Ground(centre0 - lateral * 5f));
            int marchShots = 0, marchUnaligned = 0, marchWrong = 0;
            // Combat Visuals Stage 2: checked when the shot LEAVES the barrel (aim, muzzle, target, carried damage).
            System.Action<UnitWeapon, CombatProjectile> onFired = (w, shot) =>
            {
                GroundUnit v = shot.TargetUnit; float a = shot.Damage;
                marchShots++;
                if (v != train) marchWrong++;
                if (MuzzleError(w.GetComponent<GroundUnit>(), v) > TerrainTolerance) marchUnaligned++;
            };
            foreach (GroundUnit u in sds) u.Weapon.ShotLaunched += onFired;
            float maxOff = 0f;
            float marchEnd = Time.realtimeSinceStartup + 240f;
            Time.timeScale = 2f;
            while (GroupMovement.FormationOf(sds[0]) != null)
            {
                if (Time.realtimeSinceStartup > marchEnd) Assert.Fail("the formation did not arrive");
                Vector3 c = sds.Aggregate(Vector3.zero, (a, u) => a + u.transform.position) / sds.Count;
                train.transform.position = Ground(c + lateral * 7f + front * Mathf.Sin(Time.time) * 2f);
                boat.transform.position = Ground(c - lateral * 5f);
                yield return null;
                foreach (GroundUnit u in sds)
                {
                    Assert.IsFalse(u.Mover.HasAimYaw, "march: a rotating mount never asks the hull to aim");
                    Assert.IsTrue(u.Weapon.Target == null || u.Weapon.Target == train, "march: never the boat");
                    maxOff = Mathf.Max(maxOff, Mathf.Abs(u.Turret.LocalYaw));
                }

                if (Time.frameCount % 6 == 0) Capture("2_march", sds[0].transform.position, 6f);
            }

            Time.timeScale = 1f;
            Debug.Log($"[Rail/Naval gameplay] march: shots {marchShots}, max mount offset {maxOff:0.0} deg");
            Assert.Greater(marchShots, 0, "the group engaged the train while marching");
            Assert.AreEqual(0, marchWrong, "no shot at the boat");
            Assert.AreEqual(0, marchUnaligned, "every marching shot aligned");
            Assert.Greater(maxOff, 45f, "the mounts traversed off the hull heading to track the train");
            Assert.AreEqual(0f, Damage(boat), "the boat untouched");
            foreach (GroundUnit u in sds) Assert.Less(Flat(u.transform.position - destination).magnitude, 4f, u.name + " arrived with the formation");
            foreach (GroundUnit u in sds) u.Weapon.ShotLaunched -= onFired;
            Object.Destroy(train.gameObject);
            Object.Destroy(boat.gameObject);
            yield return null;

            // ---- 4. M40 group combat: two boats on the flanks, a train between them
            foreach (GroundUnit u in units) u.Weapon.enabled = false;
            foreach (GroundUnit u in m40s) u.Weapon.enabled = true;
            var slots = m40s.Select(u => u.transform.position).ToList();
            Vector3 mc = m40s.Aggregate(Vector3.zero, (acc, u) => acc + u.transform.position) / m40s.Count;
            Vector3 mf = Flat(m40s[0].transform.forward).normalized;
            Vector3 mr = Vector3.Cross(Vector3.up, mf);
            // One boat outward from each of the two members farthest apart (whatever the formation's shape), so those two
            // are each nearest to a different boat; the train sits in front of the group's centre.
            GroundUnit ma = m40s.OrderByDescending(u => Flat(u.transform.position - mc).sqrMagnitude).First();
            GroundUnit mb = m40s.OrderByDescending(u => Flat(u.transform.position - ma.transform.position).sqrMagnitude).First();
            Vector3 outA = Flat(ma.transform.position - mb.transform.position).normalized;
            // The group stands in a ~1.3 m cluster: 3 m beyond each end member makes that member clearly nearest to its boat.
            GroundUnit leftBoat = Target(boatDef, Ground(ma.transform.position + outA * 3f));
            GroundUnit rightBoat = Target(boatDef, Ground(mb.transform.position - outA * 3f));
            GroundUnit middleTrain = Target(trainDef, Ground(mc + mf * 5f));
            var before4 = m40s.Select(u => u.Weapon.ShotsFired).ToList();
            int maxDistinct = 0, groupUnaligned = 0, groupWrong = 0;
            // Combat Visuals Stage 2: checked when the shot LEAVES the barrel (aim, muzzle, target, carried damage).
            System.Action<UnitWeapon, CombatProjectile> groupCheck = (w, shot) =>
            {
                GroundUnit v = shot.TargetUnit; float dmg = shot.Damage;
                if (v == middleTrain) groupWrong++;
                if (MuzzleError(w.GetComponent<GroundUnit>(), v) > TerrainTolerance) groupUnaligned++;
            };
            foreach (GroundUnit u in m40s) u.Weapon.ShotLaunched += groupCheck;
            float tg = Time.time;
            while (Time.time - tg < 12f)
            {
                yield return null;
                maxDistinct = Mathf.Max(maxDistinct, m40s.Where(u => u.Weapon.Target != null).Select(u => u.Weapon.Target).Distinct().Count());
                foreach (GroundUnit u in m40s)
                {
                    MountAssert.OnlyElevated(Quaternion.identity, u.Turret.Gun.localRotation, MountAssert.MaxElevation(u), "M40: the gun never traverses on the hull (elevation only)");
                    Assert.IsTrue(u.Weapon.Target != middleTrain, "M40 never selects the train");
                }

                if (Time.frameCount % 6 == 0) Capture("3_m40_group", mc, 9f);
            }

            Debug.Log("[Rail/Naval gameplay] M40 geometry: " + string.Join(" | ", m40s.Select(u =>
                $"{u.name} at {u.transform.position} yaw {u.transform.eulerAngles.y:0} tgt {(u.Weapon.Target == leftBoat ? "A" : u.Weapon.Target == rightBoat ? "B" : u.Weapon.Target == null ? "-" : "?")} " +
                $"dA {Flat(leftBoat.transform.position - u.transform.position).magnitude:0.0} dB {Flat(rightBoat.transform.position - u.transform.position).magnitude:0.0}")) +
                $" | A {leftBoat.transform.position} alive {leftBoat.IsAlive} B {rightBoat.transform.position} alive {rightBoat.IsAlive} train {middleTrain.transform.position}");
            Debug.Log($"[Rail/Naval gameplay] M40 group: distinct targets {maxDistinct}, shots {string.Join(",", m40s.Select((u, i) => u.Weapon.ShotsFired - before4[i]))}");
            Assert.AreEqual(2, maxDistinct, "the M40s of one group engage different boats at the same time");
            Assert.AreSame(leftBoat, ma.Weapon.Target, "one end of the group on the boat beside it");
            Assert.AreSame(rightBoat, mb.Weapon.Target, "the other end on the other boat");
            Assert.AreEqual(0, groupUnaligned, "every M40 shot aligned with its own hull");
            Assert.AreEqual(0, groupWrong, "no shot at the train");
            Assert.AreEqual(0f, Damage(middleTrain), "the train untouched");
            for (int i = 0; i < m40s.Count; i++)
            {
                Assert.Greater(m40s[i].Weapon.ShotsFired - before4[i], 1, m40s[i].name + " fired in the group fight");
                Assert.Less(Flat(slots[i] - m40s[i].transform.position).magnitude, 0.1f, m40s[i].name + " turned in its slot");
                if (m40s[i].Weapon.Target != null)
                    Assert.LessOrEqual(MuzzleError(m40s[i], m40s[i].Weapon.Target), TerrainTolerance, m40s[i].name + ": hull on its own boat");
            }

            foreach (GroundUnit u in m40s) u.Weapon.ShotLaunched -= groupCheck;
            Object.Destroy(leftBoat.gameObject);
            Object.Destroy(rightBoat.gameObject);
            Object.Destroy(middleTrain.gameObject);
            if (selection != null) Object.Destroy(selection.gameObject);
            if (captureCam != null) Object.Destroy(captureCam.gameObject);
            foreach (Object o in fixtures) Object.Destroy(o);
            Time.timeScale = 1f;
            yield return new ExitPlayMode();
        }
    }
}
