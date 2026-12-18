using System.Collections.Generic;
using System.Linq;
using Ironveil.Economy;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Ironveil.Units.Tests
{
    /// <summary>
    /// Row 7 "Tank Destroyer" (user specification 2026-12-08): M18 Hellcat, M10 Wolverine, Jagdpanzer IV, Jagdtiger.
    ///   - exact specification values (Iron, Aluminium, MP, Fuel per piece, time, firepower effective / other, armour,
    ///     ranges, speed, reload, pieces per group), the catalog, Row 7 Boxes 1-4, the imported models and prefabs;
    ///   - EVERY piece has an independently rotating turret (the casemate Jagdpanzer IV and Jagdtiger included): smooth
    ///     90 deg/s traverse, the hull never turns to aim, shots leave the muzzle along the turret's heading, moving targets
    ///     are tracked, pieces of one group pick and track different targets;
    ///   - effective / other damage by target class (UnitTargetClasses), fixed per shot, one shot per reload;
    ///   - production (exact charges and timers, unlimited queue, cancel refunds, Half Time), dedicated groups, the Group
    ///     Limit, formation movement, base-type eligibility;
    ///   - the shared eight-row troop card; earlier rows unchanged.
    /// Ground targets are TEST FIXTURES: copies of real definitions (so they keep their unit id, hence their target class)
    /// with huge armour and the weapon off.
    /// </summary>
    public class TankDestroyersTests : UnitTestFixture
    {
        private const string Dir = "Assets/Data/Units/WW2/Tank Destroyers/";
        private UnitDefinition m18, m10, jp4, jt;

        private struct Row
        {
            public string name, effective, time; public long iron, al, mp, fuel; public float seconds, eff, other, armour, range, sight, speed, reload;
            public int group; public GroundTargetClass classes;
        }

        /// <summary>The supplied table (user, 2026-12-08; final).</summary>
        private static readonly Row[] Table =
        {
            new Row { name = "M18 Hellcat", iron = 1600000, al = 600000, seconds = 300f, mp = 40, eff = 750f, other = 275f, armour = 75f, range = 9f, sight = 14f,
                      speed = 2.2f, fuel = 45, reload = 2f, group = 12, time = "5m",
                      classes = GroundTargetClass.MediumTank | GroundTargetClass.HeavyTank, effective = "Medium tanks and heavy tanks" },
            new Row { name = "M10 Wolverine", iron = 2400000, al = 900000, seconds = 480f, mp = 60, eff = 1000f, other = 375f, armour = 120f, range = 10f, sight = 12f,
                      speed = 1.4f, fuel = 55, reload = 2.5f, group = 10, time = "8m",
                      classes = GroundTargetClass.MediumTank | GroundTargetClass.HeavyTank | GroundTargetClass.ArmouredVehicle,
                      effective = "Medium tanks, heavy tanks and armoured vehicles" },
            new Row { name = "Jagdpanzer IV", iron = 3200000, al = 1200000, seconds = 660f, mp = 85, eff = 1400f, other = 525f, armour = 200f, range = 11f, sight = 13f,
                      speed = 1.0f, fuel = 65, reload = 3f, group = 8, time = "11m",
                      classes = GroundTargetClass.MediumTank | GroundTargetClass.HeavyTank | GroundTargetClass.SuperHeavyTank,
                      effective = "Medium tanks, heavy tanks and super-heavy tanks" },
            new Row { name = "Jagdtiger", iron = 8500000, al = 4000000, seconds = 1680f, mp = 190, eff = 2800f, other = 1050f, armour = 450f, range = 13f, sight = 15f,
                      speed = 0.6f, fuel = 110, reload = 3f, group = 3, time = "28m",
                      classes = GroundTargetClass.HeavyTank | GroundTargetClass.SuperHeavyTank | GroundTargetClass.FortifiedVehicle,
                      effective = "Heavy tanks, super-heavy tanks and fortified ground vehicles" },
        };

        [SetUp]
        public void SetUpRow7()
        {
            m18 = Load(Dir + "M18 Hellcat.asset");
            m10 = Load(Dir + "M10 Wolverine.asset");
            jp4 = Load(Dir + "Jagdpanzer IV.asset");
            jt = Load(Dir + "Jagdtiger.asset");
            UnitSelectionController.AutoInput = false;
            GroupMovement.Clear();
        }

        [TearDown]
        public void TearDownRow7()
        {
            GroupMovement.Clear();
            UnitSelectionController.AutoInput = true;
            foreach (UnitSelectionController s in Object.FindObjectsByType<UnitSelectionController>(FindObjectsInactive.Include)) Object.DestroyImmediate(s.gameObject);
        }

        private static UnitDefinition Load(string path)
        {
            var d = AssetDatabase.LoadAssetAtPath<UnitDefinition>(path);
            Assert.IsNotNull(d, path);
            return d;
        }

        private UnitDefinition[] All => new[] { m18, m10, jp4, jt };
        private UnitDefinition ByName(string n) => All.Single(d => d.displayName == n);
        private static Row RowOf(UnitDefinition d) => Table.Single(r => r.name == d.displayName);

        private void GrantFor(UnitDefinition d, int n)
        {
            foreach (UnitCost c in d.costs) Grant(c.resource, c.amount * n);
        }

        private GroundUnit Spawn(UnitDefinition d, string owner, Vector3 position, float yaw = 0f)
        {
            GameObject go = Object.Instantiate(d.prefab, position, Quaternion.Euler(0f, yaw, 0f));
            created.Add(go);
            GroundUnit u = go.GetComponent<GroundUnit>();
            u.Initialize(d, owner);
            return u;
        }

        /// <summary>TEST FIXTURE ONLY: a hostile ground target, a copy of <paramref name="like"/> (its unit id, so its target class), weapon off.</summary>
        private GroundUnit Target(Vector3 position, UnitDefinition like = null, float armour = 1e6f)
        {
            UnitDefinition d = Object.Instantiate(like != null ? like : def);
            d.name = d.displayName = "Test Ground Target";
            d.armour = armour;
            created.Add(d);
            GroundUnit u = Spawn(d, "ENEMY_GROUND", position);
            u.Weapon.enabled = false;
            return u;
        }

        private UnitSelectionController NewSelection()
        {
            var go = new GameObject("Test Unit Selection");
            created.Add(go);
            return go.AddComponent<UnitSelectionController>();
        }

        private static UnitDefinition Catalog(string unitId) => UnitCatalog.Load().units.Single(u => u.unitId == unitId);
        private static string A(long v) => ResourceHudFormat.Amount(v);
        private static float Damage(GroundUnit target) => target.Health.MaxHealth - target.Health.CurrentHealth;
        private static float Flat(Vector3 d) { d.y = 0f; return d.magnitude; }
        private static float YawOf(Vector3 v) => Mathf.Atan2(v.x, v.z) * Mathf.Rad2Deg;

        /// <summary>Angle between the muzzle's flat heading and the direction to <paramref name="p"/>.</summary>
        private static float MuzzleErrorTo(GroundUnit u, Vector3 p)
        {
            Vector3 f = u.Turret.Muzzle.forward;
            f.y = 0f;
            Vector3 to = p - u.Turret.Muzzle.position;
            to.y = 0f;
            return Vector3.Angle(f, to);
        }

        private static readonly Vector3 Far = new Vector3(8000f, 0f, 8000f);

        // ------------------------------------------------------------ catalog / models

        [Test]
        public void Catalog_Row7_FourBoxesInOrder_ImportedModels_EveryPieceHasARotatingTurret()
        {
            UnitCatalog catalog = UnitCatalog.Load();
            Assert.IsTrue(catalog.Validate(out string error), error);
            List<UnitDefinition> row7 = catalog.units.Where(u => u.menuCategory == BaseMenuCategory.TankDestroyer).OrderBy(u => u.menuBox).ToList();
            CollectionAssert.AreEqual(new[] { "M18 Hellcat", "M10 Wolverine", "Jagdpanzer IV", "Jagdtiger" }, row7.Select(u => u.displayName).ToArray());
            CollectionAssert.AreEqual(new[] { 1, 2, 3, 4 }, row7.Select(u => u.menuBox).ToArray());
            var layout = new BaseMenuGridLayout();
            Vector3 pz = def.prefab.GetComponent<BoxCollider>().size;
            foreach (UnitDefinition u in row7)
            {
                string n = u.displayName;
                Assert.IsTrue(BaseMenuUnitProductionOption.ResolveCell(layout, u, out int r, out int col), n);
                Assert.AreEqual(6, r, n + ": Row 7");
                Assert.AreEqual(BaseMenuCategory.TankDestroyer, layout.rows[r].category);
                Assert.AreEqual(layout.rows[r].firstSlotColumn + u.menuBox - 1, col, n);
                Assert.IsNotNull(u.artwork, n + " artwork");
                StringAssert.StartsWith("Assets/IRONVEIL/UI/Troops/Tank Destroyers/", AssetDatabase.GetAssetPath(u.artwork), n);
                Assert.IsNotNull(u.prefab, n + " prefab");
                int tris = 0;
                foreach (MeshRenderer mr in u.prefab.GetComponentsInChildren<MeshRenderer>())
                {
                    Mesh mesh = mr.GetComponent<MeshFilter>().sharedMesh;
                    if (mr.name == "Turret Ring") continue; // the flat deck plate under the turret
                    tris += mesh.triangles.Length / 3;
                    Assert.IsNotNull(mr.sharedMaterial.GetTexture("_BaseMap"), n + ": base colour texture");
                    Assert.IsNotNull(mr.sharedMaterial.GetTexture("_BumpMap"), n + ": normal map");
                    Assert.IsNotNull(mr.sharedMaterial.GetTexture("_MetallicGlossMap"), n + ": metallic / smoothness map");
                    StringAssert.StartsWith("Assets/TripoModels/", AssetDatabase.GetAssetPath(mesh), n + ": the imported Tripo model");
                }

                Assert.Less(tris, 6000, n + ": no extra geometry (the single Tripo mesh, split)");
                TurretAimer aimer = u.prefab.GetComponent<TurretAimer>();
                Transform hull = u.prefab.transform.Find("Model/Hull");
                Assert.IsFalse(aimer.IsFixedMount, n + ": a rotating turret, not a fixed gun");
                Assert.IsNotNull(aimer.Turret, n + ": turret transform");
                Assert.AreEqual("Turret", aimer.Turret.name, n);
                Assert.AreSame(hull, aimer.Turret.parent, n + ": the turret sits on the hull");
                Assert.AreSame(aimer.Turret, aimer.Gun.parent, n + ": the gun is mounted in the turret");
                Assert.AreSame(aimer.Gun, aimer.Muzzle.parent, n + ": the muzzle is the barrel tip");
                Assert.AreEqual(Quaternion.identity, aimer.Turret.localRotation, n + ": turret at rest faces forward");
                Assert.Greater(aimer.Turret.GetComponent<MeshFilter>().sharedMesh.triangles.Length, 300, n + ": turret geometry separated");
                Assert.Greater(aimer.Gun.GetComponent<MeshFilter>().sharedMesh.triangles.Length, 0, n + ": gun geometry");
                Assert.IsNotNull(hull.Find("Turret Ring"), n + ": deck under the turret (no opening while it traverses)");
                Assert.Greater(aimer.Muzzle.position.z, u.prefab.GetComponent<BoxCollider>().bounds.max.z - 0.02f, n + ": muzzle at the front end of the barrel");
                Assert.AreEqual(0f, aimer.Muzzle.position.x, 0.02f, n + ": barrel on the centre line");
                BoxCollider box = u.prefab.GetComponent<BoxCollider>();
                Assert.AreEqual(0f, box.center.y - box.size.y * 0.5f, 1e-3f, n + ": stands on the ground");
                Assert.LessOrEqual(box.size.x, pz.x, n + ": no wider than the 35(t) (formation pitch)");
                Assert.LessOrEqual(box.size.z, pz.z + 1e-4f, n + ": no longer than the 35(t)");
                Assert.IsTrue(u.prefab.GetComponent<VehicleAnimator>().IsTracked, n + ": tracked running gear");
            }
        }

        // ------------------------------------------------------------ specification

        [Test]
        public void Specification_MatchesTheSuppliedTable()
        {
            foreach (Row row in Table)
            {
                UnitDefinition d = ByName(row.name);
                string n = row.name;
                Assert.IsTrue(d.Validate(out string error), n + ": " + error);
                Assert.AreEqual(UnitSpecField.FirepowerVsBase, d.unresolvedSpecs, n + ": only firepower vs base was not supplied");
                Assert.AreEqual(row.iron, d.CostOf(ResourceType.Iron), n);
                Assert.AreEqual(row.al, d.CostOf(ResourceType.Aluminium), n);
                Assert.AreEqual(row.mp, d.CostOf(ResourceType.Military), n + " MP");
                Assert.AreEqual(row.fuel, d.CostOf(ResourceType.Fuel), n + " fuel per piece");
                Assert.AreEqual(4, d.costs.Count, n);
                Assert.AreEqual(row.seconds, d.productionSeconds, n);
                Assert.AreEqual(row.time, FlakBuildOptionConfig.FormatDuration(Mathf.RoundToInt(d.productionSeconds)), n);
                Assert.AreEqual(row.eff, d.firepower, n + ": effective firepower");
                Assert.AreEqual(row.other, d.firepowerVsOther, n + ": other firepower");
                Assert.AreEqual(0f, d.firepowerMax, n + ": no per-shot range (deterministic)");
                Assert.AreEqual(row.classes, d.effectiveAgainstClasses, n + ": effective target classes");
                Assert.AreEqual(row.armour, d.armour, n);
                Assert.AreEqual(row.range, d.weaponRangeSC, n);
                Assert.AreEqual(row.sight, d.sightRangeSC, n);
                Assert.AreEqual(row.speed, d.speedSC, 1e-5f, n);
                Assert.AreEqual(row.reload, d.reloadSeconds, n);
                Assert.AreEqual(row.group, d.groupSize, n);
                Assert.IsTrue(d.FormsDedicatedGroups, n);
                Assert.AreEqual(WeaponMount.RotatingTurret, d.weaponMount, n);
                Assert.AreEqual(90f, d.turretTurnDegreesPerSecond, n + ": the 90 deg/s turning speed");
                Assert.AreEqual(2f, d.aimToleranceDegrees, n + ": the existing firing tolerance");
                Assert.AreEqual(UnitDomainMask.Ground, d.engages, n);
                Assert.AreEqual(UnitDomain.Ground, d.domain, n);
                Assert.IsTrue(d.CanBeProduced && d.CanFire, n);
                Assert.AreEqual(row.effective, d.EffectiveAgainstText, n);
                Assert.AreEqual("WW2 · Ground Troops · Tank Destroyers", d.CategoryPath, n);
                Assert.AreEqual(BaseMenuCategory.TankDestroyer, d.menuCategory, n);
                Assert.AreEqual(GroundTargetClass.ArmouredVehicle, UnitTargetClasses.Of(d), n + ": a tank destroyer is an armoured vehicle as a target");
                CollectionAssert.AreEquivalent(TankModelBuilder.TankDestroyerEligibleBaseTypes, UnitEligibilityTable.Current.Find(d).eligibleBaseTypes, n + ": eligibility");
            }
        }

        // ------------------------------------------------------------ effectiveness

        [Test]
        public void Effectiveness_EveryCatalogUnitIsClassified_EachDestroyerPicksEffectiveOrOther()
        {
            List<UnitDefinition> units = UnitCatalog.Load().units;
            foreach (UnitDefinition u in units) Assert.IsTrue(UnitTargetClasses.IsClassified(u.unitId), u.displayName + ": has a target-class entry");
            foreach (Row row in Table)
            {
                UnitDefinition d = ByName(row.name);
                foreach (UnitDefinition target in units)
                {
                    bool effective = (UnitTargetClasses.Of(target) & row.classes) != GroundTargetClass.None;
                    Assert.AreEqual(effective, d.IsEffectiveAgainst(target), $"{row.name} vs {target.displayName}");
                    Assert.AreEqual(effective ? row.eff : row.other, d.FirepowerAgainstUnit(target), $"{row.name} vs {target.displayName}");
                    Assert.AreEqual(d.FirepowerAgainstUnit(target), d.FirepowerMaxAgainstUnit(target), row.name + ": fixed per shot");
                }

                Assert.AreEqual(row.other, d.FirepowerAgainstUnit(null), row.name + ": an unclassified target takes the other firepower");
            }

            // Spot checks, by name.
            Assert.AreEqual(750f, m18.FirepowerAgainstUnit(Catalog("ostwind")), "M18 vs a medium tank: effective");
            Assert.AreEqual(750f, m18.FirepowerAgainstUnit(Catalog("kingtiger")), "M18 vs a heavy tank: effective");
            Assert.AreEqual(275f, m18.FirepowerAgainstUnit(Catalog("maus")), "M18 vs a super-heavy tank: other");
            Assert.AreEqual(275f, m18.FirepowerAgainstUnit(Catalog("pzkpfw35t")), "M18 vs a light tank: other");
            Assert.AreEqual(1000f, m10.FirepowerAgainstUnit(Catalog("wespe")), "M10 vs an armoured vehicle: effective");
            Assert.AreEqual(1000f, m10.FirepowerAgainstUnit(Catalog("jagdtiger")), "M10 vs a tank destroyer (armoured vehicle): effective");
            Assert.AreEqual(375f, m10.FirepowerAgainstUnit(Catalog("katyusha")), "M10 vs an unarmoured truck: other");
            Assert.AreEqual(1400f, jp4.FirepowerAgainstUnit(Catalog("maus")), "Jagdpanzer IV vs a super-heavy tank: effective");
            Assert.AreEqual(525f, jp4.FirepowerAgainstUnit(Catalog("m18hellcat")), "Jagdpanzer IV vs a tank destroyer: other");
            Assert.AreEqual(2800f, jt.FirepowerAgainstUnit(Catalog("t28")), "Jagdtiger vs the T28: effective");
            Assert.AreEqual(1050f, jt.FirepowerAgainstUnit(Catalog("wirbelwind")), "Jagdtiger vs a medium tank: other");
        }

        [Test]
        public void Damage_EffectiveAndOther_FixedPerShot_OneShotPerReload_ExactIntervals()
        {
            const float dt = 0.02f;
            UnitDefinition heavy = Catalog("kingtiger"), light = Catalog("pzkpfw35t");
            foreach (Row row in Table)
            {
                UnitDefinition d = ByName(row.name);
                foreach (bool effective in new[] { true, false })
                {
                    UnitRegistry.Clear();
                    GroundUnit gun = Spawn(d, BaseController.PlayerOwnerId, Far);
                    GroundUnit target = Target(Far + new Vector3(0f, 0f, 6f), effective ? heavy : light);
                    float expected = effective ? row.eff : row.other;
                    var times = new List<float>();
                    var applied = new List<float>();
                    gun.Weapon.Fired += (w, v, a) => applied.Add(a);
                    float t = 0f, last = 0f, duration = row.reload * 3f + 0.5f;
                    while (t < duration)
                    {
                        UnitSystemDriver.Tick(dt);
                        t += dt;
                        float now = Damage(target);
                        if (gun.Weapon.FiredThisStep) times.Add(t);
                        // Combat Visuals Stage 2: damage lands with the projectile, so it changes only on a landing step
                        if (!gun.Weapon.ShotLandedThisStep) Assert.AreEqual(last, now, 1e-2f, row.name + ": no damage between shots");
                        last = now;
                    }

                    LandInFlight(gun);

                    string n = row.name + (effective ? " vs heavy (effective)" : " vs light (other)");
                    Assert.AreEqual(4, times.Count, n + ": a shot at once, then one per reload");
                    foreach (float a in applied) Assert.AreEqual(expected, a, 1e-3f, n + ": exact firepower per shot");
                    Assert.AreEqual(expected * times.Count, Damage(target), 0.5f, n);
                    for (int i = 1; i < times.Count; i++) Assert.AreEqual(row.reload, times[i] - times[i - 1], dt + 1e-3f, n + ": reload interval");
                    Object.DestroyImmediate(gun.gameObject);
                    Object.DestroyImmediate(target.gameObject);
                }
            }
        }

        // ------------------------------------------------------------ turrets

        [Test]
        public void Turret_EachModel_SmoothTraverseAt90_HullUntouched_FiresOnlyWhenAimed_FromTheMuzzle_AlongTheBarrel()
        {
            const float dt = 0.02f;
            foreach (UnitDefinition d in All)
            {
                UnitRegistry.Clear();
                GroundUnit gun = Spawn(d, BaseController.PlayerOwnerId, Far);
                Quaternion hull = gun.transform.rotation;
                Vector3 hullPos = gun.transform.position;
                TurretAimer aimer = gun.Turret;
                Vector3 offset = new Vector3(6f, 0f, -1f); // right, slightly behind: ~99 deg of traverse
                GroundUnit target = Target(Far + offset);
                float prev = aimer.LocalYaw, maxStep = 0f, firstShot = -1f, t = 0f;
                int shots = 0, offMuzzle = 0, offHeading = 0;
                string n = d.displayName;
                // Checked AT the shot (the Fired event comes from inside the weapon step, before the turret settles further).
                gun.Weapon.ShotLaunched += (w, p) =>
                {
                    GroundUnit v = p.TargetUnit; // Combat Visuals Stage 2: checked when the shot LEAVES the barrel (Fired now reports the landing).
                    if (Vector3.Distance(w.LastShotOrigin, aimer.Muzzle.position) > 1e-5f) offMuzzle++;
                    if (Vector3.Angle(Flat3(aimer.Muzzle.forward), w.LastShotDirection) > 0.05f) offHeading++;
                };
                for (int i = 0; i < (int)(8f / dt); i++)
                {
                    UnitSystemDriver.Tick(dt);
                    t += dt;
                    maxStep = Mathf.Max(maxStep, Mathf.Abs(Mathf.DeltaAngle(prev, aimer.LocalYaw)));
                    prev = aimer.LocalYaw;
                    // The barrel always points where the turret points (the gun never rotates on the turret).
                    Assert.AreEqual(Quaternion.identity, aimer.Gun.localRotation, n + ": the gun is fixed in the turret");
                    Assert.Less(Vector3.Angle(Flat3(aimer.Muzzle.forward), Flat3(aimer.Turret.forward)), 0.5f, n + ": muzzle along the turret heading");
                    if (!gun.Weapon.FiredThisStep) continue;
                    shots++;
                    if (firstShot < 0f) firstShot = t;
                    Vector3 to = Flat3(target.AimPoint - gun.Weapon.LastShotOrigin);
                    Assert.LessOrEqual(Vector3.Angle(gun.Weapon.LastShotDirection, to), d.aimToleranceDegrees + 0.5f, n + ": fires only when the turret is aimed");
                }

                Assert.AreEqual(0, offMuzzle, n + ": every shot leaves the muzzle");
                Assert.AreEqual(0, offHeading, n + ": every shot goes along the actual barrel / turret heading");

                float traverse = Mathf.Abs(Mathf.Atan2(6f, -1f) * Mathf.Rad2Deg);
                Assert.Greater(shots, 0, n + ": fired");
                Assert.GreaterOrEqual(firstShot, (traverse - d.aimToleranceDegrees - 1f) / 90f, n + ": no snap: the first shot waited for the 90 deg/s traverse");
                Assert.LessOrEqual(firstShot, traverse / 90f + 0.3f, n + ": and came as soon as it was aimed");
                Assert.AreEqual(YawOf(offset), aimer.LocalYaw, d.aimToleranceDegrees, n + ": turret on the target");
                Assert.LessOrEqual(maxStep, 90f * dt + 0.01f, n + ": smooth, rate-limited traverse at 90 deg/s");
                Assert.Greater(maxStep, 90f * dt - 0.01f, n + ": at the full 90 deg/s");
                Assert.AreEqual(hull, gun.transform.rotation, n + ": the hull never turns to aim");
                Assert.AreEqual(hullPos, gun.transform.position, n + ": nor moves");
                Assert.IsFalse(gun.Mover.HasAimYaw, n + ": no hull aim request");

                target.Health.TakeDamage(1e12f, null);
                Run(4f, dt);
                Assert.AreEqual(0f, aimer.LocalYaw, 0.01f, n + ": turret returns to the hull's forward direction");
                Object.DestroyImmediate(gun.gameObject);
            }
        }

        private static Vector3 Flat3(Vector3 v) { v.y = 0f; return v; }

        [Test]
        public void Turret_TracksAMovingTarget_EveryShotAligned_HullStill()
        {
            const float dt = 0.02f;
            foreach (UnitDefinition d in All)
            {
                UnitRegistry.Clear();
                GroundUnit gun = Spawn(d, BaseController.PlayerOwnerId, Far);
                Quaternion hull = gun.transform.rotation;
                float radius = Mathf.Min(7f, d.weaponRangeSC - 1f);
                GroundUnit circler = Target(Far + new Vector3(0f, 0f, radius));
                float angle = 0f, maxErr = 0f;
                int shots = 0, unaligned = 0;
                gun.Weapon.ShotLaunched += (w, p) => { shots++; if (MuzzleErrorTo(gun, p.TargetUnit.AimPoint) > d.aimToleranceDegrees + 0.5f) unaligned++; }; // at launch (Combat Visuals Stage 2)
                for (float t = 0f; t < 12f; t += dt)
                {
                    angle += 30f * dt; // the target circles the vehicle at 30 deg/s (well inside the 90 deg/s traverse)
                    circler.transform.position = Far + Quaternion.Euler(0f, angle, 0f) * new Vector3(0f, 0f, radius);
                    UnitSystemDriver.Tick(dt);
                    if (t > 1f) maxErr = Mathf.Max(maxErr, MuzzleErrorTo(gun, circler.AimPoint));
                }

                string n = d.displayName;
                Assert.Less(maxErr, 2f, n + ": the turret stays on the moving target");
                Assert.GreaterOrEqual(shots, Mathf.FloorToInt(11f / d.reloadSeconds), n + ": keeps firing on its reload while tracking");
                Assert.AreEqual(0, unaligned, n + ": every shot aligned with the moving target");
                Assert.AreEqual(hull, gun.transform.rotation, n + ": the hull stayed still");
                Object.DestroyImmediate(gun.gameObject);
            }
        }

        [Test]
        public void Turret_WhileDriving_TracksASideTarget_HullFollowsItsRoute()
        {
            const float dt = 0.02f;
            UnitRegistry.Clear();
            GroundUnit gun = Spawn(m10, BaseController.PlayerOwnerId, Far);
            GroundUnit side = Target(Far + new Vector3(6f, 0f, 4f));
            Assert.IsTrue(gun.CommandMove(Far + new Vector3(0f, 0f, 8f)), "drive straight ahead");
            float maxHullTurn = 0f, maxErr = 0f;
            float yaw0 = gun.transform.eulerAngles.y;
            for (float t = 0f; t < 5f && gun.Mover.IsMoving; t += dt)
            {
                UnitSystemDriver.Tick(dt);
                maxHullTurn = Mathf.Max(maxHullTurn, Mathf.Abs(Mathf.DeltaAngle(yaw0, gun.transform.eulerAngles.y)));
                if (t > 1.2f) maxErr = Mathf.Max(maxErr, MuzzleErrorTo(gun, side.AimPoint));
            }

            Assert.Less(maxHullTurn, 1f, "the hull keeps its straight route (it never turns to aim)");
            Assert.Less(maxErr, 2.5f, "the turret tracks the side target while the hull drives");
            Assert.Greater(gun.Weapon.ShotsFired, 0, "fires on the move");
        }

        [Test]
        public void Turret_PiecesOfOneGroup_TargetDifferentEnemies_Independently()
        {
            const float dt = 0.02f;
            BaseController b = NewBase("Tank");
            GrantFor(m18, 3);
            Queue(b, m18, 3);
            Assert.AreEqual(3, Produce(UnitProductionRules.GetQueue(b)));
            TroopGroups.Group g = TroopGroups.Groups.Single(x => x.Kind == m18);
            Assert.AreEqual(3, g.Count, "one group");
            // Place the three pieces apart (as in a wide formation), each with its own nearest enemy on a different bearing.
            var pieces = g.Members.ToList();
            Vector3[] at = { Far, Far + new Vector3(12f, 0f, 0f), Far + new Vector3(24f, 0f, 0f) };
            Vector3[] enemyOffset = { new Vector3(-5f, 0f, 3f), new Vector3(0f, 0f, -6f), new Vector3(5f, 0f, 3f) };
            var enemies = new GroundUnit[3];
            for (int i = 0; i < 3; i++)
            {
                pieces[i].Mover.Stop();
                pieces[i].transform.SetPositionAndRotation(at[i], Quaternion.identity);
                pieces[i].Weapon.enabled = true;
                enemies[i] = Target(at[i] + enemyOffset[i]);
            }

            for (float t = 0f; t < 6f; t += dt) UnitSystemDriver.Tick(dt);
            for (int i = 0; i < 3; i++)
            {
                GroundUnit p = pieces[i];
                Assert.AreSame(enemies[i], p.Weapon.Target, $"piece {i + 1} engages its own nearest enemy, not a group-wide target");
                Assert.AreEqual(0f, Mathf.DeltaAngle(YawOf(enemyOffset[i]), p.Turret.LocalYaw), 2f, $"piece {i + 1}: its own turret on its own target");
                Assert.Greater(p.Weapon.ShotsFired, 0, $"piece {i + 1} fired");
                Assert.AreEqual(0f, Mathf.DeltaAngle(0f, p.transform.eulerAngles.y), 0.01f, $"piece {i + 1}: hull unturned");
            }

            Assert.AreEqual(3, pieces.Select(p => Mathf.RoundToInt(p.Turret.LocalYaw)).Distinct().Count(), "three different turret headings");
            Assert.AreEqual(3, pieces.Select(p => p.Weapon.Target).Distinct().Count(), "three different targets");
        }

        [Test]
        public void Reload_PerVehicle_NotResetByTargetChange()
        {
            const float dt = 0.01f;
            foreach (UnitDefinition d in All)
            {
                UnitRegistry.Clear();
                GroundUnit gun = Spawn(d, BaseController.PlayerOwnerId, Far);
                GroundUnit first = Target(Far + new Vector3(0f, 0f, 6f), null, 1f); // dies to the first shot
                GroundUnit second = Target(Far + new Vector3(6f, 0f, 4f));           // ~56 deg right: needs traverse
                float t = 0f, t1 = -1f, t2 = -1f;
                while (t < 10f && t2 < 0f)
                {
                    UnitSystemDriver.Tick(dt);
                    t += dt;
                    if (gun.Weapon.FiredThisStep) { if (t1 < 0f) t1 = t; else t2 = t; }
                }

                string n = d.displayName;
                Assert.Greater(t1, 0f, n);
                Assert.Greater(t2, 0f, n + " engaged the second target");
                Assert.GreaterOrEqual(t2 - t1, d.reloadSeconds - 1e-3f, n + ": a target change never shortens the reload");
                Assert.LessOrEqual(t2 - t1, d.reloadSeconds + 0.05f, n + ": the traverse happened during the reload");
                Object.DestroyImmediate(gun.gameObject);
                Object.DestroyImmediate(second.gameObject);
                if (first != null) Object.DestroyImmediate(first.gameObject);
            }
        }

        [Test]
        public void Range_AcquiresWithinSight_FiresOnlyWithinWeaponRange_AttackOrderCloses()
        {
            foreach (UnitDefinition d in All)
            {
                UnitRegistry.Clear();
                string n = d.displayName;
                GroundUnit gun = Spawn(d, BaseController.PlayerOwnerId, Far);
                // Beyond sight: never acquired.
                GroundUnit far = Target(Far + new Vector3(0f, 0f, d.sightRangeSC + 1f));
                Run(2f, 0.05f);
                Assert.IsNull(gun.Weapon.Target, n + ": not acquired beyond its sight");
                Object.DestroyImmediate(far.gameObject);
                // Within sight but beyond weapon range (sight is above range for all four): not a target.
                GroundUnit seen = Target(Far + new Vector3(0f, 0f, (d.sightRangeSC + d.weaponRangeSC) * 0.5f));
                Run(3f, 0.05f);
                Assert.IsNull(gun.Weapon.Target, n + ": seen, but not acquired beyond its firing range (Fix 8)");
                Assert.AreEqual(0, gun.Weapon.ShotsFired, n + ": holds fire beyond its weapon range");
                Assert.IsFalse(gun.Weapon.InWeaponRange(seen), n);
                // Attack order: it closes to weapon range and fires.
                Assert.IsTrue(gun.CommandAttack(seen), n + ": attack order");
                Run(20f, 0.05f);
                Assert.Greater(gun.Weapon.ShotsFired, 0, n + ": fired once in range");
                Assert.LessOrEqual(Flat(seen.transform.position - gun.transform.position), d.weaponRangeSC + 0.05f, n + ": closed to its weapon range");
                Object.DestroyImmediate(gun.gameObject);
                Object.DestroyImmediate(seen.gameObject);
            }
        }

        [Test]
        public void TargetEligibility_FriendlyAndNeutralUnitsAreNeverEngaged()
        {
            UnitRegistry.Clear();
            GroundUnit gun = Spawn(jt, BaseController.PlayerOwnerId, Far);
            GroundUnit friend = Spawn(def, BaseController.PlayerOwnerId, Far + new Vector3(0f, 0f, 5f));
            friend.Weapon.enabled = false;
            GroundUnit neutral = Spawn(def, BaseController.NeutralOwnerId, Far + new Vector3(3f, 0f, 3f));
            neutral.Weapon.enabled = false;
            Run(4f, 0.05f);
            Assert.IsNull(gun.Weapon.Target);
            Assert.AreEqual(0, gun.Weapon.ShotsFired);
            Assert.IsFalse(gun.CommandAttack(friend), "no attack order on a friendly unit");
        }

        // ------------------------------------------------------------ production / groups

        [Test]
        public void Production_ExactCostsAndTimers_DedicatedGroups()
        {
            foreach (Row row in Table)
            {
                UnitRegistry.Clear();
                TroopGroups.Clear();
                UnitDefinition d = ByName(row.name);
                BaseController b = NewBase("Tank");
                GrantFor(d, 1);
                long iron = Bal(ResourceType.Iron), al = Bal(ResourceType.Aluminium), mp = Bal(ResourceType.Military), fuel = Bal(ResourceType.Fuel);
                Assert.AreEqual(UnitProductionResult.Started, UnitProductionRules.TryStartOnLine(b, d), row.name);
                Assert.AreEqual(iron - row.iron, Bal(ResourceType.Iron), row.name);
                Assert.AreEqual(al - row.al, Bal(ResourceType.Aluminium), row.name);
                Assert.AreEqual(mp - row.mp, Bal(ResourceType.Military), row.name + " MP");
                Assert.AreEqual(fuel - row.fuel, Bal(ResourceType.Fuel), row.name + " Fuel");
                BaseUnitProduction line = UnitProductionRules.GetQueue(b);
                Assert.AreEqual(row.seconds, line.CurrentRemainingSeconds, 1e-6, row.name);
                Assert.AreEqual(0, line.Tick(row.seconds - 0.1), row.name + ": not before its time");
                Assert.AreEqual(1, line.Tick(0.1), row.name);
                GroundUnit u = UnitRegistry.All.Single();
                Assert.AreSame(d, u.Definition);
                Assert.AreEqual(row.armour, u.Health.MaxHealth);
                Assert.AreSame(d, TroopGroups.GroupOf(u).Kind, row.name + ": own group");
                Assert.AreEqual(row.group, TroopGroups.GroupOf(u).Size);
                Assert.IsFalse(u.Turret.IsFixedMount, row.name);
                Assert.AreEqual(90f, u.Turret.TurnDegreesPerSecond, row.name + ": configured at 90 deg/s");
            }
        }

        [Test]
        public void Production_InsufficientResources_RefusedAndNothingCharged()
        {
            BaseController b = NewBase("Tank");
            long iron = Bal(ResourceType.Iron);
            // Starting balances cannot pay a Jagdtiger (8.5 M Iron): refused, nothing spent, nothing queued.
            Assume.That(iron < jt.CostOf(ResourceType.Iron));
            UnitProductionResult r = UnitProductionRules.TryStartOnLine(b, jt);
            Assert.IsTrue(r == UnitProductionResult.InsufficientResources || r == UnitProductionResult.StorageInsufficient, r.ToString());
            Assert.AreEqual(iron, Bal(ResourceType.Iron));
            BaseUnitProduction line = UnitProductionRules.GetQueue(b);
            Assert.IsTrue(line == null || line.Count == 0);
        }

        [Test]
        public void Queue_Unlimited_ResourcesAreTheOnlyLimit()
        {
            BaseController b = NewBase("Tank");
            GrantFor(m18, 40);
            Queue(b, m18, 40); // well past any group size or the Group Limit: no queue cap
            Assert.AreEqual(40, UnitProductionRules.GetQueue(b).Count);
            Assert.AreEqual(40 * 300.0, UnitProductionRules.GetQueue(b).QueueRemainingSeconds, 1e-6, "40 x 5 minutes");
        }

        [Test]
        public void Production_CancelInProduction_90PercentMaterials_100PercentMilitary_QueueIntact()
        {
            BaseController b = NewBase("Tank");
            GrantFor(jt, 1);
            GrantFor(m10, 2);
            Assert.AreEqual(ProductionQueueResult.Accepted, ProductionQueueManager.AddTroopOrder(b, jt, 1).result);
            Assert.AreEqual(ProductionQueueResult.Accepted, ProductionQueueManager.AddTroopOrder(b, m10, 2).result);
            BaseProductionQueue q = ProductionQueueManager.GetQueue(b);
            long iron = Bal(ResourceType.Iron), al = Bal(ResourceType.Aluminium), mil = Bal(ResourceType.Military);
            ProductionQueueOperation op = ProductionQueueManager.CancelActive(b, q.ActiveCancelToken);
            Assert.AreEqual(ProductionQueueResult.Removed, op.result);
            // 2026-12-12 (no reservation): the next order STARTS at once and pays its own price, so it is subtracted here.
            Assert.AreEqual(iron + 8500000L * 9 / 10 - m10.CostOf(ResourceType.Iron), Bal(ResourceType.Iron), "90% of the Iron");
            Assert.AreEqual(al + 4000000L * 9 / 10 - m10.CostOf(ResourceType.Aluminium), Bal(ResourceType.Aluminium), "90% of the Aluminium");
            Assert.AreEqual(mil + 190 - m10.CostOf(ResourceType.Military), Bal(ResourceType.Military), "Military released in full");
            Assert.AreSame(m10, TroopQueueAdapter.OrderOf(q.ActiveToken).Definition, "the next order started");
            Assert.AreEqual(1, q.PendingTroops(m10));
            Assert.AreEqual(480.0, UnitProductionRules.GetQueue(b).CurrentRemainingSeconds, 1e-6, "M10: 8 minutes");
        }

        [Test]
        public void HalfTime_Jagdtiger_28Minutes_Halved_PricedFromTheTable()
        {
            BaseController b = NewBase("Tank");
            GrantFor(jt, 1);
            Grant(ResourceType.Gold, 10);
            Queue(b, jt, 1);
            BaseUnitProduction line = UnitProductionRules.GetQueue(b);
            line.Tick(0.0);
            HalfTimeBuildQuote quote = HalfTimeBuilds.EvaluateTroop(b, resources);
            Assert.AreEqual(1680.0, quote.remainingSeconds, 1e-6);
            Assert.AreEqual(HalfTimeBuildRules.GoldCost(1680.0), quote.goldCost, "the shared Half Time price table");
            long gold = Bal(ResourceType.Gold);
            Assert.AreEqual(HalfTimeBuildResult.Accelerated, HalfTimeBuilds.TryAccelerateTroop(b, resources));
            Assert.AreEqual(gold - quote.goldCost, Bal(ResourceType.Gold));
            Assert.AreEqual(840.0, line.CurrentRemainingSeconds, 1e-6, "28 min -> 14 min");
            Assert.AreEqual(0, line.Tick(839.9));
            Assert.AreEqual(1, line.Tick(0.2), "built when the halved timer runs out");
        }

        [Test]
        public void Groups_EachTypeFillsItsOwnSize_ThenANewGroup_OneClickSelectsTheGroup()
        {
            foreach (Row row in Table)
            {
                UnitRegistry.Clear();
                TroopGroups.Clear();
                UnitDefinition d = ByName(row.name);
                BaseController b = NewBase("Tank");
                GrantFor(d, row.group + 1);
                Queue(b, d, row.group + 1);
                Assert.AreEqual(row.group + 1, Produce(UnitProductionRules.GetQueue(b)), row.name);
                List<TroopGroups.Group> groups = TroopGroups.Groups.Where(g => g.Kind == d).OrderBy(g => g.Number).ToList();
                CollectionAssert.AreEqual(new[] { row.group, 1 }, groups.Select(g => g.Count).ToArray(), row.name + $": {row.group} per group");
                Run(60f);
                UnitSelectionController s = NewSelection();
                s.Select(groups[0].Members[groups[0].Count - 1]);
                Assert.AreEqual(row.group, s.Selected.Count, row.name + ": one vehicle selects its whole group");
                Object.DestroyImmediate(s.gameObject);
            }
        }

        [Test]
        public void GroupLimit_NineJagdtigerGroups_TheNextOrderWaitsForCapacity()
        {
            Assert.AreEqual(9, TroopGroups.GroupLimitOverride, "Home Base Group Limit (unchanged)");
            BaseController b = NewBase("Tank");
            GrantFor(jt, 28);
            Queue(b, jt, 28);
            BaseUnitProduction line = UnitProductionRules.GetQueue(b);
            Assert.AreEqual(27, Produce(line), "nine groups of three");
            Assert.AreEqual(9, TroopGroups.Groups.Count(g => g.Kind == jt));
            Assert.IsTrue(TroopGroups.Groups.All(g => g.Count == 3));
            Assert.AreEqual(1, line.Count, "the 28th order is still queued");
            Assert.AreEqual(BaseUnitProduction.ProductionState.WaitingForCapacity, line.State, "paused for the Group Limit, not refused");
        }

        [Test]
        public void Formation_M10GroupMarchesAsOne_AtItsPace_AndArrives()
        {
            BaseController b = NewBase("Tank");
            GrantFor(m10, 10);
            Queue(b, m10, 10);
            Assert.AreEqual(10, Produce(UnitProductionRules.GetQueue(b)));
            Run(40f);
            TroopGroups.Group g = TroopGroups.Groups.Single(x => x.Kind == m10);
            UnitSelectionController s = NewSelection();
            s.SelectGroup(g);
            Vector3 destination = b.transform.position + new Vector3(0f, 0f, -25f);
            Assert.IsTrue(s.CommandMove(destination));
            GroupMovement.Formation f = GroupMovement.FormationOf(g.Members[0]);
            Assert.IsNotNull(f, "one formation");
            Assert.IsTrue(g.Members.All(m => GroupMovement.FormationOf(m) == f), "every piece in the same formation");
            Assert.AreEqual(1.4f * GroupMovement.CruiseFactor, f.CruiseSpeed, 1e-4f, "the group's pace");
            for (int i = 0; i < 1600 && GroupMovement.FormationOf(g.Members[0]) != null; i++) Run(0.25f);
            Assert.IsNull(GroupMovement.FormationOf(g.Members[0]), "arrived");
            foreach (GroundUnit m in g.Members) Assert.Less(Flat(m.transform.position - destination), 7f, m.name);
            var points = g.Members.Select(m => m.transform.position).ToList();
            // 2026-12-10 compact spacing: each vehicle within GroundMover's 0.06 arrival tolerance of its slot, slots PitchFor apart.
            Assert.IsTrue(NoneCloser(points, GroupFormation.PitchFor(g.Members) - 0.13f, out string detail), "formation spacing kept: " + detail);
        }

        [Test]
        public void Eligibility_EstablishedTroopRule_NoHeliBases()
        {
            foreach (UnitDefinition d in All)
            {
                BaseController heli = NewBase("Heli");
                GrantFor(d, 1);
                Assert.AreEqual(UnitProductionResult.BaseTypeNotAllowed, UnitProductionRules.TryStartOnLine(heli, d), d.displayName + " at a Heli Base");
                BaseController tank = NewBase("Tank");
                Assert.AreEqual(UnitProductionResult.Started, UnitProductionRules.TryStartOnLine(tank, d), d.displayName + " at a Tank Base");
                UnitProductionRules.GetQueue(tank).CancelAll();
            }
        }

        // ------------------------------------------------------------ menu

        [Test]
        public void Menu_Row7Card_TheSharedEightRows_DamageUpperEffectiveLowerOther()
        {
            BaseController b = NewBase("Tank");
            var rows = new List<KeyValuePair<string, string>>();
            foreach (UnitDefinition d in All)
            {
                Row row = RowOf(d);
                UnitProductionQuote q = UnitProductionRules.Evaluate(b, d, resources);
                BaseMenuInfoPanel.Content c = BaseMenuUnitProductionOption.BuildContent(d, q, resources, "Base", "B1", null, rows);
                string n = d.displayName;
                Assert.AreEqual(n.ToUpperInvariant(), c.title);
                Assert.AreSame(d.artwork, c.preview, n + ": its artwork");
                CollectionAssert.AreEqual(BaseMenuUnitProductionOption.CardStatLabels, rows.Take(8).Select(r => r.Key).ToArray(), n);
                Assert.IsFalse(rows.Any(r => BaseMenuUnitProductionOption.HeavyCardExtraLabels.Contains(r.Key)), n + ": the established eight rows only");
                string Value(string key) => rows.Single(r => r.Key == key).Value;
                Assert.AreEqual(A(row.mp) + " / " + A(Bal(ResourceType.Military)), Value("MP"), n);
                Assert.AreEqual(A(row.iron) + " / " + A(Bal(ResourceType.Iron)), Value("Iron"), n);
                Assert.AreEqual(A(row.al) + " / " + A(Bal(ResourceType.Aluminium)), Value("Aluminium"), n);
                Assert.AreEqual(row.time, Value("Production time"), n);
                Assert.AreEqual(row.effective, Value("Effective against"), n);
                Assert.AreEqual($"{A((long)row.eff)}–{A((long)row.other)}", Value("Damage"), n + ": upper (effective) – lower (other)");
                Assert.AreEqual(row.armour.ToString("0.##"), Value("Armour"), n);
                Assert.AreEqual(A(row.fuel) + " / " + A(Bal(ResourceType.Fuel)), Value("Fuel per piece"), n);
            }
        }

        // ------------------------------------------------------------ earlier rows preserved

        [Test]
        public void EarlierRows_NoEffectivenessSplit_DamageAndTurretSpeedUnchanged()
        {
            List<UnitDefinition> units = UnitCatalog.Load().units;
            foreach (UnitDefinition d in units.Where(u => u.menuCategory != BaseMenuCategory.TankDestroyer))
            {
                Assert.AreEqual(GroundTargetClass.None, d.effectiveAgainstClasses, d.displayName);
                Assert.AreEqual(0f, d.firepowerVsOther, d.displayName);
                Assert.AreEqual(60f, d.turretTurnDegreesPerSecond, d.displayName + ": turret speed unchanged");
                foreach (UnitDefinition target in units)
                {
                    Assert.AreEqual(d.FirepowerAgainst(target.domain), d.FirepowerAgainstUnit(target), d.displayName + " vs " + target.displayName);
                    Assert.AreEqual(d.FirepowerMaxAgainst(target.domain), d.FirepowerMaxAgainstUnit(target), d.displayName + " vs " + target.displayName);
                }
            }

            // The 35(t) still deals exactly 450 per shot to a Row 7 vehicle.
            GroundUnit pz = Spawn(def, BaseController.PlayerOwnerId, Far);
            GroundUnit target7 = Target(Far + new Vector3(0f, 0f, 5f), m18);
            var applied = new List<float>();
            pz.Weapon.Fired += (w, v, a) => applied.Add(a);
            Run(7f, 0.01f);
            Assert.GreaterOrEqual(applied.Count, 2);
            foreach (float a in applied) Assert.AreEqual(450f, a);
        }
    }
}
