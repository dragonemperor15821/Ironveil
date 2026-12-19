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
    /// Row 6 "Artillery" (user specification 2026-12-07, Phase 1): Karl-Gerät, Katyusha, M7 Priest, 194 mm GPF, Wespe.
    ///   - exact specification values (costs, MP, Fuel per piece, time, ground and base firepower, armour, ranges, speed,
    ///     reload, ammunition capacity, pieces per group), the catalog, Row 6 Boxes 1-5, models and prefabs;
    ///   - every one is a FIXED gun: no turret anywhere, the gun never rotates on the hull, the whole vehicle turns at the
    ///     hull rate onto its target, fires only within the 2 degree tolerance, tracks through the reload and turns again
    ///     on a target switch (the T28 casemate mode, reused);
    ///   - ground combat: the supplied firepower per shot, one shot per reload;
    ///   - production, cancel refunds, dedicated groups of 1 / 8 / 27 / 4 / 27, the Group Limit, formation movement;
    ///   - the Row 6 card;
    ///   - Phase 2 is NOT active: base firepower and ammunition capacity are recorded and shown only.
    /// Ground targets are TEST FIXTURES (copies of the 35(t) with huge armour and the weapon off).
    /// </summary>
    public class ArtilleryTroopsTests : UnitTestFixture
    {
        private const string Dir = "Assets/Data/Units/WW2/Artillery/";
        private UnitDefinition karl, katyusha, priest, gpf, wespe;

        private struct Row
        {
            public string name; public long iron, al, mp, fuel; public float seconds, ground, vsBase, armour, range, sight, speed, reload;
            public int ammo, group; public string ammoUnit, effective, time;
        }

        /// <summary>The authoritative table (user, 2026-12-07; ammunition per vehicle corrected the same day: 4 / 20 / unlimited / 40 / unlimited, 0 = unlimited).</summary>
        private static readonly Row[] Table =
        {
            new Row { name = "Karl-Gerät", iron = 11000000, al = 8000000, seconds = 3600f, mp = 1200, ground = 2500f, vsBase = 18000f, armour = 500f,
                      range = 13f, sight = 8f, speed = 0.3f, fuel = 120, reload = 35f, ammo = 4, ammoUnit = "shells", group = 1,
                      effective = "Bases and heavily fortified structures", time = "1h 00m" },
            new Row { name = "Katyusha", iron = 1500000, al = 600000, seconds = 360f, mp = 30, ground = 450f, vsBase = 100f, armour = 40f,
                      range = 11f, sight = 9f, speed = 1.5f, fuel = 35, reload = 15f, ammo = 20, ammoUnit = "salvos", group = 8,
                      effective = "Ground troops, especially clustered formations", time = "6m" },
            new Row { name = "M7 Priest", iron = 2000000, al = 750000, seconds = 480f, mp = 65, ground = 300f, vsBase = 100f, armour = 150f,
                      range = 11f, sight = 12f, speed = 1.1f, fuel = 55, reload = 8f, ammo = 0, ammoUnit = "", group = 27,
                      effective = "Ground troops and armoured formations", time = "8m" },
            new Row { name = "194 mm GPF", iron = 5500000, al = 2500000, seconds = 1080f, mp = 70, ground = 900f, vsBase = 8000f, armour = 65f,
                      range = 12f, sight = 8f, speed = 0.4f, fuel = 70, reload = 18f, ammo = 40, ammoUnit = "shells", group = 4,
                      effective = "Bases, fortifications and heavy ground units", time = "18m" },
            new Row { name = "Wespe", iron = 650000, al = 250000, seconds = 240f, mp = 22, ground = 180f, vsBase = 100f, armour = 90f,
                      range = 10f, sight = 12f, speed = 1.4f, fuel = 35, reload = 5f, ammo = 0, ammoUnit = "", group = 27,
                      effective = "Ground troops and light fortifications", time = "4m" },
        };

        [SetUp]
        public void SetUpRow6()
        {
            karl = Load(Dir + "Karl-Gerat.asset");
            katyusha = Load(Dir + "Katyusha.asset");
            priest = Load(Dir + "M7 Priest.asset");
            gpf = Load(Dir + "194mm GPF.asset");
            wespe = Load(Dir + "Wespe.asset");
            UnitSelectionController.AutoInput = false;
            GroupMovement.Clear();
        }

        [TearDown]
        public void TearDownRow6()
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

        private UnitDefinition[] All => new[] { karl, katyusha, priest, gpf, wespe };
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

        /// <summary>TEST FIXTURE ONLY: a hostile ground target (a 35(t) copy, weapon off).</summary>
        private GroundUnit Target(Vector3 position, float armour = 1e6f)
        {
            UnitDefinition d = Object.Instantiate(def);
            d.name = d.displayName = "Test Ground Target";
            d.unitId = "test_ground_target";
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

        private static string A(long v) => ResourceHudFormat.Amount(v);
        private static float Damage(GroundUnit target) => target.Health.MaxHealth - target.Health.CurrentHealth;
        private static float Flat(Vector3 d) { d.y = 0f; return d.magnitude; }

        private static float HullErrorTo(GroundUnit u, Vector3 p)
        {
            Vector3 to = p - u.transform.position;
            to.y = 0f;
            Vector3 f = u.transform.forward;
            f.y = 0f;
            return Vector3.Angle(f, to);
        }

        private static readonly Vector3 Far = new Vector3(8000f, 0f, 8000f);

        // ------------------------------------------------------------ catalog / models

        [Test]
        public void Catalog_Row6_FiveBoxesInOrder_ModelsTextured_FixedGunsNoTurret()
        {
            UnitCatalog catalog = UnitCatalog.Load();
            Assert.IsTrue(catalog.Validate(out string error), error);
            List<UnitDefinition> row6 = catalog.units.Where(u => u.menuCategory == BaseMenuCategory.Artillery).OrderBy(u => u.menuBox).ToList();
            CollectionAssert.AreEqual(new[] { "Karl-Gerät", "Katyusha", "M7 Priest", "194 mm GPF", "Wespe" }, row6.Select(u => u.displayName).ToArray());
            CollectionAssert.AreEqual(new[] { 1, 2, 3, 4, 5 }, row6.Select(u => u.menuBox).ToArray());
            var layout = new BaseMenuGridLayout();
            Vector3 pz = def.prefab.GetComponent<BoxCollider>().size;
            foreach (UnitDefinition u in row6)
            {
                string n = u.displayName;
                Assert.IsTrue(BaseMenuUnitProductionOption.ResolveCell(layout, u, out int r, out _), n);
                Assert.AreEqual(5, r, n + ": Row 6");
                Assert.AreEqual(BaseMenuCategory.Artillery, layout.rows[r].category);
                Assert.IsNotNull(u.artwork, n + " artwork");
                Assert.IsNotNull(u.prefab, n + " prefab");
                foreach (MeshRenderer mr in u.prefab.GetComponentsInChildren<MeshRenderer>())
                {
                    Assert.IsNotNull(mr.sharedMaterial, n + ": " + mr.name);
                    Assert.IsNotNull(mr.sharedMaterial.GetTexture("_BaseMap"), n + ": base colour texture");
                    Assert.IsNotNull(mr.sharedMaterial.GetTexture("_BumpMap"), n + ": normal map");
                    StringAssert.StartsWith("Assets/TripoModels/", AssetDatabase.GetAssetPath(mr.GetComponent<MeshFilter>().sharedMesh), n + ": the imported Tripo model");
                }

                TurretAimer aimer = u.prefab.GetComponent<TurretAimer>();
                Transform hull = u.prefab.transform.Find("Model/Hull");
                Assert.IsNotNull(hull, n);
                Assert.IsTrue(aimer.IsFixedMount, n + ": fixed gun");
                Assert.IsNull(aimer.Turret, n + ": no turret");
                Assert.AreSame(hull, aimer.Gun.parent, n + ": the gun is mounted in the hull");
                Assert.AreSame(aimer.Gun, aimer.Muzzle.parent, n);
                Assert.IsFalse(u.prefab.GetComponentsInChildren<Transform>(true).Any(t => t.name.Contains("Turret")), n + ": no turret, ring or substitute");
                Assert.Greater(aimer.Muzzle.position.z, hull.position.z + 0.1f, n + ": fires along the vehicle's front");
                Assert.Greater(aimer.Gun.GetComponent<MeshFilter>().sharedMesh.triangles.Length, 0, n + ": weapon geometry");
                BoxCollider box = u.prefab.GetComponent<BoxCollider>();
                Assert.AreEqual(0f, box.center.y - box.size.y * 0.5f, 1e-3f, n + ": stands on the ground");
                Assert.LessOrEqual(box.size.x, pz.x, n + ": no wider than the 35(t) (formation pitch)");
                Assert.LessOrEqual(box.size.z, pz.z + 1e-4f, n + ": no longer than the 35(t)");
            }

            VehicleAnimator k = katyusha.prefab.GetComponent<VehicleAnimator>();
            Assert.AreEqual(8, k.WheelCount, "Katyusha: eight wheel shells split for animation");
            Assert.IsFalse(k.IsTracked);
            Assert.AreEqual(0f, k.RecoilDistance, "the rocket rack does not slide back");
        }

        // ------------------------------------------------------------ specification

        [Test]
        public void Specification_MatchesTheAuthoritativeTable()
        {
            foreach (Row row in Table)
            {
                UnitDefinition d = ByName(row.name);
                string n = row.name;
                Assert.IsTrue(d.Validate(out string error), n + ": " + error);
                Assert.AreEqual(UnitSpecField.None, d.unresolvedSpecs, n + ": every value supplied");
                Assert.AreEqual(row.iron, d.CostOf(ResourceType.Iron), n);
                Assert.AreEqual(row.al, d.CostOf(ResourceType.Aluminium), n);
                Assert.AreEqual(row.mp, d.CostOf(ResourceType.Military), n + " MP");
                Assert.AreEqual(row.fuel, d.CostOf(ResourceType.Fuel), n + " fuel per piece");
                Assert.AreEqual(4, d.costs.Count, n);
                Assert.AreEqual(row.seconds, d.productionSeconds, n);
                Assert.AreEqual(row.time, FlakBuildOptionConfig.FormatDuration(Mathf.RoundToInt(d.productionSeconds)), n);
                Assert.AreEqual(row.ground, d.firepower, n + ": ground firepower");
                Assert.AreEqual(0f, d.firepowerMax, n + ": a single value");
                Assert.AreEqual(row.ground, d.FirepowerAgainst(UnitDomain.Ground), n);
                Assert.AreEqual(row.vsBase, d.firepowerVsBase, n + ": base firepower (recorded)");
                Assert.AreEqual(row.armour, d.armour, n);
                Assert.AreEqual(row.range, d.weaponRangeSC, n);
                Assert.AreEqual(row.sight, d.sightRangeSC, n);
                Assert.AreEqual(row.speed, d.speedSC, 1e-5f, n);
                Assert.AreEqual(row.reload, d.reloadSeconds, n);
                Assert.AreEqual(row.ammo, d.ammunitionCapacity, n + ": ammunition capacity");
                Assert.AreEqual(row.ammoUnit, d.ammunitionUnit, n);
                Assert.AreEqual(row.group, d.groupSize, n);
                Assert.IsTrue(d.FormsDedicatedGroups, n);
                Assert.AreEqual(WeaponMount.FixedCasemate, d.weaponMount, n + ": whole-vehicle aiming");
                Assert.AreEqual(90f, d.hullTurnDegreesPerSecond, n + ": the existing turning speed");
                Assert.AreEqual(2f, d.aimToleranceDegrees, n + ": the existing firing tolerance");
                Assert.AreEqual(UnitDomainMask.Ground, d.engages, n);
                Assert.IsTrue(d.CanBeProduced && d.CanFire, n);
                Assert.AreEqual(row.effective, d.EffectiveAgainstText, n);
                Assert.AreEqual(BaseMenuCategory.Artillery, d.menuCategory, n);
                Assert.AreEqual($"Ground {A((long)row.ground)} · Base {A((long)row.vsBase)}", BaseMenuUnitProductionOption.DamageText(d), n);
                Assert.IsNotNull(UnitEligibilityTable.Current.Find(d), n + ": eligibility entry");
            }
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
                Assert.IsTrue(u.Turret.IsFixedMount, row.name);
            }
        }

        [Test]
        public void Production_CancelInProduction_90PercentMaterials_100PercentMilitary_QueueIntact()
        {
            BaseController b = NewBase("Tank");
            GrantFor(karl, 1);
            GrantFor(wespe, 2);
            Assert.AreEqual(ProductionQueueResult.Accepted, ProductionQueueManager.AddTroopOrder(b, karl, 1).result);
            Assert.AreEqual(ProductionQueueResult.Accepted, ProductionQueueManager.AddTroopOrder(b, wespe, 2).result);
            BaseProductionQueue q = ProductionQueueManager.GetQueue(b);
            long iron = Bal(ResourceType.Iron), al = Bal(ResourceType.Aluminium), mil = Bal(ResourceType.Military);
            ProductionQueueOperation op = ProductionQueueManager.CancelActive(b, q.ActiveCancelToken);
            Assert.AreEqual(ProductionQueueResult.Removed, op.result);
            // 2026-12-12 (no reservation): the next order STARTS at once and pays its own price, so it is subtracted here.
            Assert.AreEqual(iron + 11000000L * 9 / 10 - wespe.CostOf(ResourceType.Iron), Bal(ResourceType.Iron), "90% of the Iron");
            Assert.AreEqual(al + 8000000L * 9 / 10 - wespe.CostOf(ResourceType.Aluminium), Bal(ResourceType.Aluminium), "90% of the Aluminium");
            Assert.AreEqual(mil + 1200 - wespe.CostOf(ResourceType.Military), Bal(ResourceType.Military), "Military released in full");
            Assert.AreSame(wespe, TroopQueueAdapter.OrderOf(q.ActiveToken).Definition, "the next order started");
            Assert.AreEqual(1, q.PendingTroops(wespe));
            Assert.AreEqual(240.0, UnitProductionRules.GetQueue(b).CurrentRemainingSeconds, 1e-6, "Wespe: 4 minutes");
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
        public void GroupLimit_KarlGeraetGroupsOfOne_UseOneGroupEach_TheTenthWaitsForCapacity()
        {
            Assert.AreEqual(9, TroopGroups.GroupLimitOverride, "Home Base Group Limit (unchanged)");
            BaseController b = NewBase("Tank");
            GrantFor(karl, 10);
            Queue(b, karl, 10);
            BaseUnitProduction line = UnitProductionRules.GetQueue(b);
            Assert.AreEqual(9, Produce(line), "nine Karl-Gerät: nine groups of one");
            Assert.AreEqual(9, TroopGroups.Groups.Count(g => g.Kind == karl));
            Assert.IsTrue(TroopGroups.Groups.All(g => g.Count == 1));
            Assert.AreEqual(1, line.Count, "the tenth order is still queued");
            Assert.AreEqual(BaseUnitProduction.ProductionState.WaitingForCapacity, line.State, "paused for the Group Limit, not refused");
        }

        [Test]
        public void Formation_KatyushaGroupMarchesAsOne_AtItsPace_AndArrives()
        {
            BaseController b = NewBase("Tank");
            GrantFor(katyusha, 8);
            Queue(b, katyusha, 8);
            Assert.AreEqual(8, Produce(UnitProductionRules.GetQueue(b)));
            Run(40f);
            TroopGroups.Group g = TroopGroups.Groups.Single(x => x.Kind == katyusha);
            UnitSelectionController s = NewSelection();
            s.SelectGroup(g);
            Vector3 destination = b.transform.position + new Vector3(0f, 0f, -25f);
            Assert.IsTrue(s.CommandMove(destination));
            GroupMovement.Formation f = GroupMovement.FormationOf(g.Members[0]);
            Assert.IsNotNull(f);
            Assert.AreEqual(1.5f * GroupMovement.CruiseFactor, f.CruiseSpeed, 1e-4f);
            for (int i = 0; i < 1600 && GroupMovement.FormationOf(g.Members[0]) != null; i++) Run(0.25f);
            Assert.IsNull(GroupMovement.FormationOf(g.Members[0]), "arrived");
            foreach (GroundUnit m in g.Members) Assert.Less(Flat(m.transform.position - destination), 6f, m.name);
            Assert.AreEqual(8, g.Count);
        }

        // ------------------------------------------------------------ hull aiming

        [Test]
        public void HullAiming_EachTurnsItsWholeBody_FiresOnlyAligned_TracksInReload_SwitchesTargetsByTurningAgain()
        {
            const float dt = 0.02f;
            foreach (UnitDefinition d in All)
            {
                Row row = RowOf(d);
                UnitRegistry.Clear();
                GroundUnit gun = Spawn(d, BaseController.PlayerOwnerId, Far);
                TurretAimer aimer = gun.Turret;
                Quaternion gunLocal = aimer.Gun.localRotation;
                Vector3 position = gun.transform.position;
                string n = row.name;
                // First target to the right (within sight 8 of the shortest-sighted ones), then a switch to one behind-left.
                Vector3[] offsets = { new Vector3(6f, 0f, 1f), new Vector3(-4f, 0f, -5f) };
                float lastShot = -1f, t = 0f;
                foreach (Vector3 offset in offsets)
                {
                    GroundUnit target = Target(Far + offset);
                    float desired = Mathf.Atan2(offset.x, offset.z) * Mathf.Rad2Deg;
                    float prevYaw = gun.transform.eulerAngles.y, maxStep = 0f, lastSign = 0f;
                    int reversals = 0, shots = 0;
                    float window = row.reload + 6f;
                    for (float local = 0f; local < window; local += dt)
                    {
                        UnitSystemDriver.Tick(dt);
                        t += dt;
                        float yaw = gun.transform.eulerAngles.y;
                        float step = Mathf.DeltaAngle(prevYaw, yaw);
                        maxStep = Mathf.Max(maxStep, Mathf.Abs(step));
                        if (Mathf.Abs(step) > 1e-3f)
                        {
                            if (lastSign != 0f && Mathf.Sign(step) != lastSign) reversals++;
                            lastSign = Mathf.Sign(step);
                        }

                        prevYaw = yaw;
                        Assert.AreEqual(0f, aimer.LocalYaw, n + ": nothing rotates on the hull");
                        MountAssert.OnlyElevated(gunLocal, aimer.Gun.localRotation, MountAssert.MaxElevation(gun), n + ": the gun stays fixed in the hull (elevation only)");
                        if (!gun.Weapon.FiredThisStep) continue;
                        shots++;
                        Assert.LessOrEqual(HullErrorTo(gun, target.transform.position), d.aimToleranceDegrees + 0.01f, n + ": fires only once aligned");
                        if (lastShot >= 0f) Assert.GreaterOrEqual(t - lastShot, row.reload - 1e-3f, n + ": never faster than the reload (also across the target switch)");
                        lastShot = t;
                    }

                    string phase = $"{n} vs target at {offset}";
                    Assert.Greater(shots, 0, phase + ": fired");
                    Assert.AreEqual(0f, Mathf.DeltaAngle(gun.transform.eulerAngles.y, desired), 0.05f, phase + ": the whole vehicle faces it");
                    Assert.LessOrEqual(maxStep, d.hullTurnDegreesPerSecond * dt + 0.01f, phase + ": turned at 90 deg/s, never snapped");
                    Assert.AreEqual(0, reversals, phase + ": one way only");
                    Assert.AreEqual(0f, Flat(gun.transform.position - position), 1e-4f, phase + ": aiming never moves the vehicle");
                    Object.DestroyImmediate(target.gameObject); // target switch: the next one needs the whole hull to turn again
                }

                Object.DestroyImmediate(gun.gameObject);
            }
        }

        // ------------------------------------------------------------ ground combat

        [Test]
        public void GroundDamage_SuppliedFirepowerPerShot_OneShotPerReload_NoDamageBetween()
        {
            const float dt = 0.02f;
            foreach (UnitDefinition d in All)
            {
                Row row = RowOf(d);
                UnitRegistry.Clear();
                GroundUnit gun = Spawn(d, BaseController.PlayerOwnerId, Far);
                GroundUnit target = Target(Far + new Vector3(0f, 0f, 6f));
                var times = new List<float>();
                var applied = new List<float>();
                gun.Weapon.Fired += (w, v, a) => applied.Add(a);
                float t = 0f, last = 0f, duration = row.reload * 3f + 1f;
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
                Assert.AreEqual(4, times.Count, row.name + ": a shot at once, then one per reload (3 reloads)");
                foreach (float a in applied) Assert.AreEqual(row.ground, a, 1e-3f, row.name + ": the ground firepower per shot");
                Assert.AreEqual(row.ground * times.Count, Damage(target), 0.5f, row.name);
                for (int i = 1; i < times.Count; i++) Assert.AreEqual(row.reload, times[i] - times[i - 1], dt + 1e-3f, row.name + ": reload interval");
                Object.DestroyImmediate(gun.gameObject);
                Object.DestroyImmediate(target.gameObject);
            }
        }

        [Test]
        public void Range_KarlGeraet_AcquiresWithinSight8_FiresTo10OnAnAttackOrder()
        {
            GroundUnit gun = Spawn(karl, BaseController.PlayerOwnerId, Far);
            GroundUnit target = Target(Far + new Vector3(0f, 0f, 9f)); // beyond sight 8, within its range: specified 13, normal fire at most 10 (Fix 8)
            Run(3f, 0.05f);
            Assert.IsNull(gun.Weapon.Target, "not auto-acquired beyond its sight");
            Assert.AreEqual(0, gun.Weapon.ShotsFired);
            Assert.IsTrue(gun.CommandAttack(target), "attack order");
            Run(2f, 0.05f);
            Assert.AreEqual(1, gun.Weapon.ShotsFired, "fires out to its weapon range");
            Assert.AreEqual(Far.z, gun.transform.position.z, 0.01f, "in range: it did not drive closer");
        }

        [Test]
        public void Katyusha_FiresIts20Salvos_ThenHoldsFire_UnlimitedArtilleryHasNoCapacity()
        {
            // Fix 9 (2026-12-19): every salvo is spent, so the Katyusha stops after its 20 specified salvos.
            GroundUnit gun = Spawn(katyusha, BaseController.PlayerOwnerId, Far);
            Target(Far + new Vector3(0f, 0f, 6f));
            Run(15f * 22f, 0.05f);
            Assert.AreEqual(20, gun.Weapon.ShotsFired, "22 reloads, 20 salvos");
            Assert.AreEqual(0, UnitAmmunition.Get(gun));
            Assert.AreEqual(20, katyusha.ammunitionCapacity, "the specified capacity is unchanged");
            Assert.AreEqual(0, wespe.ammunitionCapacity, "Wespe: unlimited");
            Assert.AreEqual(0, priest.ammunitionCapacity, "M7 Priest: unlimited");
            // Bases are not targets: no hostile unit, no target, however close a hostile base is.
            BaseController hostile = NewBase("Tank", 0f, Far + new Vector3(0f, 0f, -10f));
            hostile.SetOwner("ENEMY_BASE_OWNER");
            UnitRegistry.Clear();
            GroundUnit karlUnit = Spawn(karl, BaseController.PlayerOwnerId, Far + new Vector3(0f, 0f, -2f)); // 8 from the hostile base centre: within sight and range
            Run(3f, 0.05f);
            Assert.IsNull(karlUnit.Weapon.Target, "base targeting is Phase 2");
            Assert.AreEqual(0, karlUnit.Weapon.ShotsFired);
        }

        // ------------------------------------------------------------ menu

        [Test]
        public void Menu_Row6Card_SharedEight_RangeSightSpeedReload_Ammunition()
        {
            BaseController b = NewBase("Tank");
            var rows = new List<KeyValuePair<string, string>>();
            string[] expected = BaseMenuUnitProductionOption.CardStatLabels.Concat(BaseMenuUnitProductionOption.HeavyCardExtraLabels)
                .Concat(new[] { BaseMenuUnitProductionOption.AmmunitionLabel }).ToArray();
            foreach (UnitDefinition d in All)
            {
                Row row = RowOf(d);
                UnitProductionQuote q = UnitProductionRules.Evaluate(b, d, resources);
                BaseMenuInfoPanel.Content c = BaseMenuUnitProductionOption.BuildContent(d, q, resources, "Base", "B1", null, rows);
                string n = d.displayName;
                Assert.AreEqual(n.ToUpperInvariant(), c.title);
                CollectionAssert.AreEqual(expected, rows.Take(13).Select(r => r.Key).ToArray(), n);
                string Value(string key) => rows.Single(r => r.Key == key).Value;
                Assert.AreEqual(A(row.mp) + " / " + A(Bal(ResourceType.Military)), Value("MP"), n);
                Assert.AreEqual(A(row.iron) + " / " + A(Bal(ResourceType.Iron)), Value("Iron"), n);
                Assert.AreEqual(A(row.al) + " / " + A(Bal(ResourceType.Aluminium)), Value("Aluminium"), n);
                Assert.AreEqual(row.time, Value("Production time"), n);
                Assert.AreEqual(row.effective, Value("Effective against"), n);
                Assert.AreEqual($"Ground {A((long)row.ground)} · Base {A((long)row.vsBase)}", Value("Damage"), n + ": both firepowers");
                Assert.AreEqual(row.armour.ToString("0.##"), Value("Armour"), n);
                Assert.AreEqual(A(row.fuel) + " / " + A(Bal(ResourceType.Fuel)), Value("Fuel per piece"), n);
                Assert.AreEqual(Mathf.Min(row.range, UnitCombatRules.NormalFiringRangeLimitSC).ToString("0.#"), Value("Weapon range"), n + ": the range it really fires at (Fix 8)");
                Assert.AreEqual(row.sight.ToString("0.#"), Value("Sight range"), n);
                Assert.AreEqual(row.speed.ToString("0.0#"), Value("Speed"), n);
                Assert.AreEqual(row.reload.ToString("0.##") + " s", Value("Reload"), n);
                Assert.AreEqual(row.ammo > 0 ? $"{row.ammo} {row.ammoUnit}" : "Unlimited", Value("Ammunition"), n);
            }
        }

        // ------------------------------------------------------------ earlier rows preserved

        [Test]
        public void EarlierRows_NoAmmunition_NoArtilleryCardRows_StatsUnchanged()
        {
            BaseController b = NewBase("Tank");
            var rows = new List<KeyValuePair<string, string>>();
            // Earlier rows only: Row 8 "Special" (later; its carriers hold ammunition, its tanks show "Ground · Base") is covered by Row8SpecialTests.
            foreach (UnitDefinition d in UnitCatalog.Load().units.Where(u => u.menuCategory != BaseMenuCategory.Artillery && u.menuCategory != BaseMenuCategory.Special))
            {
                Assert.AreEqual(0, d.ammunitionCapacity, d.displayName);
                Assert.AreEqual(string.Empty, d.AmmunitionText, d.displayName);
                BaseMenuUnitProductionOption.BuildContent(d, UnitProductionRules.Evaluate(b, d, resources), resources, "Base", "B1", null, rows);
                Assert.IsFalse(rows.Any(r => r.Key == BaseMenuUnitProductionOption.AmmunitionLabel), d.displayName + ": no ammunition row");
                StringAssert.DoesNotStartWith("Ground ", rows.Single(r => r.Key == "Damage").Value, d.displayName + ": damage text unchanged");
            }

            Assert.AreEqual(450f, def.firepower, "35(t) unchanged");
            Assert.AreEqual(3f, def.reloadSeconds);
        }
    }
}
