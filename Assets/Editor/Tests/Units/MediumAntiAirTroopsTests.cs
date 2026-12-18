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
    /// Row 4 "Medium" anti-air troops (user specification 2026-12-04): Wirbelwind, Ostwind, Type 98 AA Tank.
    ///   - exact specification values, production through the shared system (Iron, Aluminium, MP, Fuel, timers, queue),
    ///     dedicated groups of 12 / 15 / 12;
    ///   - target domains: they engage ONLY helicopters and aircraft, with separate damage per domain (firepower =
    ///     damage per FIRING EVENT, one shot per reload interval: 0.75 / 0.5 / 0.75 s), and never ground troops;
    ///   - per-domain engagement range (Wirbelwind x2 vs helicopters, Type 98 x2 vs aircraft, Ostwind normal), sight
    ///     unchanged at 9, no stacking on reacquisition;
    ///   - independent 360-degree turret tracking of moving air targets, smooth (rate limited), hull untouched, shots
    ///     along the turret's actual heading, return to the default orientation when combat ends;
    ///   - the simplified troop card shared by Row 3 and Row 4.
    /// Air targets are TEST FIXTURES only (copies of a ground troop with a Helicopter / Aircraft domain): the game has no
    /// helicopter or aircraft units yet.
    /// </summary>
    public class MediumAntiAirTroopsTests : UnitTestFixture
    {
        private const string Dir = "Assets/Data/Units/WW2/Medium Anti-Air/";
        private const string WirbelwindPath = Dir + "Wirbelwind.asset";
        private const string OstwindPath = Dir + "Ostwind.asset";
        private const string Type98Path = Dir + "Type 98 AA Tank.asset";

        private UnitDefinition wirbelwind, ostwind, type98;

        private struct Row
        {
            public string name; public long iron, al, mp, fuel; public float seconds, heli, air, armour, speed, heliMul, airMul, reload; public int group;
            public string effective, damage;
        }

        /// <summary>The authoritative table (user, 2026-12-04).</summary>
        private static readonly Row[] Table =
        {
            new Row { name = "Wirbelwind", iron = 275000, al = 20000, seconds = 55f, mp = 12, heli = 350f, air = 180f, armour = 85f, fuel = 20, group = 12, reload = 0.75f,
                      speed = 1.5f, heliMul = 2f, airMul = 1f, effective = "Helicopters, especially", damage = "350–180" },
            new Row { name = "Ostwind", iron = 200000, al = 15000, seconds = 40f, mp = 10, heli = 180f, air = 180f, armour = 75f, fuel = 18, group = 15, reload = 0.5f,
                      speed = 2f, heliMul = 1f, airMul = 1f, effective = "Helicopters and Aircraft", damage = "180–180" },
            new Row { name = "Type 98 AA Tank", iron = 250000, al = 18000, seconds = 50f, mp = 11, heli = 140f, air = 380f, armour = 65f, fuel = 18, group = 12, reload = 0.75f,
                      speed = 1.5f, heliMul = 1f, airMul = 2f, effective = "Aircraft, especially", damage = "380–140" },
        };

        [SetUp]
        public void SetUpRow4()
        {
            wirbelwind = AssetDatabase.LoadAssetAtPath<UnitDefinition>(WirbelwindPath);
            ostwind = AssetDatabase.LoadAssetAtPath<UnitDefinition>(OstwindPath);
            type98 = AssetDatabase.LoadAssetAtPath<UnitDefinition>(Type98Path);
            Assert.IsNotNull(wirbelwind, WirbelwindPath);
            Assert.IsNotNull(ostwind, OstwindPath);
            Assert.IsNotNull(type98, Type98Path);
        }

        private UnitDefinition[] All => new[] { wirbelwind, ostwind, type98 };

        private UnitDefinition ByName(string n) => All.Single(d => d.displayName == n);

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

        /// <summary>TEST FIXTURE ONLY: a hostile air target (a ground troop copy with a Helicopter / Aircraft domain, huge armour, weapon off).</summary>
        private GroundUnit AirTarget(UnitDomain domain, Vector3 position, float armour = 1e6f)
        {
            UnitDefinition d = Object.Instantiate(def);
            d.name = d.displayName = "Test " + domain;
            d.unitId = "test_" + domain.ToString().ToLowerInvariant();
            d.domain = domain;
            d.armour = armour;
            created.Add(d);
            GroundUnit u = Spawn(d, "ENEMY_AIR", position);
            u.Weapon.enabled = false;
            return u;
        }

        private static string A(long v) => ResourceHudFormat.Amount(v);

        private static float Damage(GroundUnit target) => target.Health.MaxHealth - target.Health.CurrentHealth;

        private static readonly Vector3 Far = new Vector3(8000f, 0f, 8000f);

        // ------------------------------------------------------------ catalog / models

        [Test]
        public void Catalog_Row4_ThreeBoxesInOrder_ModelsAndArtwork()
        {
            UnitCatalog catalog = UnitCatalog.Load();
            Assert.IsTrue(catalog.Validate(out string error), error);
            // Row 4 also holds the Anti-Rail / Anti-Boat vehicles in Boxes 4-7 (2026-12-09, RailNavalTroopsTests): the
            // anti-air three keep Boxes 1-3.
            List<UnitDefinition> row4 = catalog.units.Where(u => u.menuCategory == BaseMenuCategory.Medium && u.unitClass == "Medium Anti-Air").OrderBy(u => u.menuBox).ToList();
            CollectionAssert.AreEqual(new[] { "Wirbelwind", "Ostwind", "Type 98 AA Tank" }, row4.Select(u => u.displayName).ToArray());
            CollectionAssert.AreEqual(new[] { 1, 2, 3 }, row4.Select(u => u.menuBox).ToArray());
            var layout = new BaseMenuGridLayout();
            foreach (UnitDefinition u in row4)
            {
                Assert.IsTrue(BaseMenuUnitProductionOption.ResolveCell(layout, u, out int r, out int c), u.displayName);
                Assert.AreEqual(3, r, "Row 4");
                Assert.AreEqual(BaseMenuCategory.Medium, layout.rows[r].category);
                Assert.IsNotNull(u.artwork, u.displayName + " artwork");
                Assert.IsNotNull(u.prefab, u.displayName + " prefab");

                // Hierarchy: Model > Hull > Turret > Gun > Muzzle; Running Gear on the hull (never under the turret).
                TurretAimer aimer = u.prefab.GetComponent<TurretAimer>();
                Assert.IsNotNull(aimer.Turret, "turret pivot");
                Assert.AreEqual("Hull", aimer.Turret.parent.name, "the turret pivot sits on the hull");
                Assert.AreSame(aimer.Turret, aimer.Gun.parent, "the barrels are children of the turret");
                Assert.AreSame(aimer.Gun, aimer.Muzzle.parent);
                Transform hull = aimer.Turret.parent;
                Assert.IsNotNull(hull.Find("Running Gear"));
                Assert.IsNull(aimer.Turret.Find("Running Gear"));
                Assert.AreEqual(Quaternion.identity, aimer.Turret.localRotation, "the turret rests at 0 (vehicle forward)");
                Assert.Greater(aimer.Muzzle.position.z, aimer.Turret.position.z, "the barrels point to the vehicle front");
                MeshFilter tm = aimer.Turret.GetComponent<MeshFilter>(), gm = aimer.Gun.GetComponent<MeshFilter>();
                Assert.Greater(tm.sharedMesh.triangles.Length, 0);
                Assert.Greater(gm.sharedMesh.triangles.Length, 0);
                StringAssert.StartsWith("Assets/TripoModels/", AssetDatabase.GetAssetPath(tm.sharedMesh), "split from the imported Tripo model");
                // Formation pitch = the largest catalog vehicle: never wider / longer than the 35(t), so the preserved slots stay.
                Vector3 size = u.prefab.GetComponent<BoxCollider>().size, pz = def.prefab.GetComponent<BoxCollider>().size;
                Assert.LessOrEqual(size.x, pz.x, u.displayName + " width");
                Assert.LessOrEqual(size.z, pz.z + 1e-4f, u.displayName + " length");
            }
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
                Assert.AreEqual(row.iron, d.CostOf(ResourceType.Iron), n);
                Assert.AreEqual(row.al, d.CostOf(ResourceType.Aluminium), n);
                Assert.AreEqual(row.mp, d.CostOf(ResourceType.Military), n + " MP");
                Assert.AreEqual(row.fuel, d.CostOf(ResourceType.Fuel), n + " fuel per piece");
                Assert.AreEqual(4, d.costs.Count, n + ": Iron, Aluminium, MP, Fuel only");
                Assert.AreEqual(row.seconds, d.productionSeconds, n);
                Assert.AreEqual(row.heli, d.firepowerVsHelicopters, n);
                Assert.AreEqual(row.air, d.firepowerVsAircraft, n);
                Assert.AreEqual(row.heli, d.FirepowerAgainst(UnitDomain.Helicopter), n);
                Assert.AreEqual(row.air, d.FirepowerAgainst(UnitDomain.Aircraft), n);
                Assert.AreEqual(0f, d.FirepowerAgainst(UnitDomain.Ground), n + ": never damages ground troops");
                Assert.IsFalse(d.Engages(UnitDomain.Ground), n);
                Assert.AreEqual(UnitDomainMask.Air, d.engages, n);
                Assert.AreEqual(row.armour, d.armour, n);
                Assert.AreEqual(row.armour, d.MaxHealth, n + ": armour = hit points");
                Assert.AreEqual(8f, d.weaponRangeSC, n);
                Assert.AreEqual(9f, d.sightRangeSC, n);
                Assert.AreEqual(9f, d.SightRangeUnity, 1e-4f, n + ": sight never doubled");
                Assert.AreEqual(row.heliMul, d.weaponRangeMultiplierVsHelicopters, n);
                Assert.AreEqual(row.airMul, d.weaponRangeMultiplierVsAircraft, n);
                Assert.AreEqual(8f * row.heliMul, d.WeaponRangeSCAgainst(UnitDomain.Helicopter), 1e-4f, n);
                Assert.AreEqual(8f * row.airMul, d.WeaponRangeSCAgainst(UnitDomain.Aircraft), 1e-4f, n);
                Assert.AreEqual(row.speed, d.speedSC, n);
                Assert.AreEqual(row.group, d.groupSize, n);
                Assert.AreEqual(row.group, d.OwnGroupSize, n);
                Assert.IsTrue(d.FormsDedicatedGroups, n + ": own groups of its size");
                Assert.AreEqual(row.reload, d.reloadSeconds, n + ": reload interval");
                Assert.IsTrue(d.IsResolved(UnitSpecField.Reload), n);
                Assert.IsTrue(d.CanBeProduced, n + " " + UnitDefinition.FieldNames(d.MissingForProduction));
                Assert.IsTrue(d.CanFire, n);
                Assert.AreEqual(BaseMenuCategory.Medium, d.menuCategory, n);
                Assert.AreEqual(row.effective, d.EffectiveAgainstText, n);
                Assert.AreEqual(row.damage, BaseMenuUnitProductionOption.DamageText(d), n);
            }

            Assert.AreEqual(40f, ostwind.productionSeconds, "Ostwind: 40 s (user, 2026-12-04, final)");
        }

        // ------------------------------------------------------------ production

        [Test]
        public void Production_ChargesExactCosts_ExactTimers_DedicatedGroups()
        {
            foreach (Row row in Table)
            {
                UnitRegistry.Clear();
                TroopGroups.Clear();
                UnitDefinition d = ByName(row.name);
                BaseController b = NewBase("Tank");
                AllowAtTank(d);
                GrantFor(d, 1);
                long iron = Bal(ResourceType.Iron), al = Bal(ResourceType.Aluminium), mp = Bal(ResourceType.Military), fuel = Bal(ResourceType.Fuel);
                Assert.AreEqual(UnitProductionResult.Started, UnitProductionRules.TryStartOnLine(b, d), row.name);
                Assert.AreEqual(iron - row.iron, Bal(ResourceType.Iron), row.name);
                Assert.AreEqual(al - row.al, Bal(ResourceType.Aluminium), row.name);
                Assert.AreEqual(mp - row.mp, Bal(ResourceType.Military), row.name);
                Assert.AreEqual(fuel - row.fuel, Bal(ResourceType.Fuel), row.name);
                BaseUnitProduction line = UnitProductionRules.GetQueue(b);
                Assert.AreEqual(0, line.Tick(row.seconds - 0.1), row.name + ": not before its time");
                Assert.AreEqual(1, line.Tick(0.1), row.name + $": {row.seconds} s");
                GroundUnit u = UnitRegistry.All.Single();
                Assert.AreSame(d, u.Definition);
                Assert.AreEqual(row.armour, u.Health.MaxHealth);
                Assert.AreSame(d, TroopGroups.GroupOf(u).Kind, row.name + ": its own group");
                Assert.AreEqual(row.group, TroopGroups.GroupOf(u).Size, row.name);
                Assert.IsTrue(u.GetComponent<TurretAimer>().Turret.name == "Turret", "spawned from the imported model prefab");
            }
        }

        [Test]
        public void Groups_OstwindFillsFifteen_ThenStartsASecondGroup()
        {
            BaseController b = NewBase("Tank");
            AllowAtTank(ostwind);
            GrantFor(ostwind, 16);
            Queue(b, ostwind, 16);
            BaseUnitProduction line = UnitProductionRules.GetQueue(b);
            Assert.AreEqual(16, Produce(line));
            List<TroopGroups.Group> groups = TroopGroups.Groups.Where(g => g.Kind == ostwind).OrderBy(g => g.Number).ToList();
            Assert.AreEqual(2, groups.Count);
            Assert.AreEqual(15, groups[0].Count, "15 pieces per group");
            Assert.AreEqual(1, groups[1].Count);
        }

        [Test]
        public void Groups_WirbelwindAndType98_TwelvePerGroup()
        {
            BaseController b = NewBase("Tank");
            AllowAtTank(wirbelwind, type98);
            GrantFor(wirbelwind, 13);
            GrantFor(type98, 12);
            Queue(b, wirbelwind, 13);
            Queue(b, type98, 12);
            Assert.AreEqual(25, Produce(UnitProductionRules.GetQueue(b)));
            List<TroopGroups.Group> w = TroopGroups.Groups.Where(g => g.Kind == wirbelwind).OrderBy(g => g.Number).ToList();
            List<TroopGroups.Group> t = TroopGroups.Groups.Where(g => g.Kind == type98).ToList();
            CollectionAssert.AreEqual(new[] { 12, 1 }, w.Select(g => g.Count).ToArray());
            Assert.AreEqual(1, t.Count, "a Type 98 never joins a Wirbelwind group");
            Assert.AreEqual(12, t[0].Count);
        }

        // ------------------------------------------------------------ damage per domain

        [Test]
        public void Damage_PerDomain_IsTheFirepowerPerFiringEvent_AtTheReloadInterval_AndNeverGround()
        {
            const float dt = 0.01f;
            foreach (Row row in Table)
            {
                UnitDefinition d = ByName(row.name);
                foreach (UnitDomain domain in new[] { UnitDomain.Helicopter, UnitDomain.Aircraft })
                {
                    UnitRegistry.Clear();
                    GroundUnit gun = Spawn(d, BaseController.PlayerOwnerId, Far);
                    GroundUnit target = AirTarget(domain, Far + new Vector3(0f, 0f, 5f)); // dead ahead: the turret is already aimed
                    float perShot = domain == UnitDomain.Helicopter ? row.heli : row.air;
                    var shotTimes = new List<float>();
                    var shotDamage = new List<float>();
                    gun.Weapon.Fired += (w, v, applied) => shotDamage.Add(applied);
                    float t = 0f;
                    float last = Damage(target);
                    while (t < 5f)
                    {
                        UnitSystemDriver.Tick(dt);
                        t += dt;
                        float now = Damage(target);
                        if (gun.Weapon.FiredThisStep) shotTimes.Add(t);
                        // Combat Visuals Stage 2: damage lands with the projectile, so it changes only on a landing step
                        if (!gun.Weapon.ShotLandedThisStep) Assert.AreEqual(last, now, 1e-3f, $"{row.name}: no damage between firing events");
                        last = now;
                    }

                    LandInFlight(gun);

                    string n = $"{row.name} vs {domain}";
                    Assert.GreaterOrEqual(shotTimes.Count, 2, n);
                    foreach (float applied in shotDamage) Assert.AreEqual(perShot, applied, 1e-3f, n + ": one firing event = the full firepower");
                    Assert.AreEqual(perShot * shotTimes.Count, Damage(target), 1e-2f, n + ": total = shots x firepower");
                    for (int i = 1; i < shotTimes.Count; i++)
                    {
                        float interval = shotTimes[i] - shotTimes[i - 1];
                        Assert.GreaterOrEqual(interval, row.reload - 1e-3f, n + ": never faster than the reload");
                        Assert.LessOrEqual(interval, row.reload + dt + 1e-3f, n + ": fires again as soon as reloaded");
                    }

                    int expectedShots = Mathf.FloorToInt((t - shotTimes[0]) / row.reload) + 1;
                    Assert.AreEqual(expectedShots, shotTimes.Count, 1, n + ": shots over 5 s at the reload interval");
                    Object.DestroyImmediate(gun.gameObject);
                    Object.DestroyImmediate(target.gameObject);
                }

                // A hostile GROUND troop in range: never targeted, never damaged.
                UnitRegistry.Clear();
                GroundUnit aa = Spawn(d, BaseController.PlayerOwnerId, Far);
                GroundUnit tank = Spawn(def, "ENEMY_GROUND", Far + new Vector3(0f, 0f, 4f));
                tank.Weapon.enabled = false;
                Run(3f, 0.05f);
                Assert.IsNull(aa.Weapon.Target, row.name + " ignores ground troops");
                Assert.AreEqual(0, aa.Weapon.ShotsFired);
                Assert.AreEqual(tank.Health.MaxHealth, tank.Health.CurrentHealth, row.name + ": no anti-air damage on ground troops");
                Assert.IsFalse(aa.CommandAttack(tank), "an attack order on a ground troop is refused");
                Object.DestroyImmediate(aa.gameObject);
                Object.DestroyImmediate(tank.gameObject);
            }
        }

        [Test]
        public void Damage_KillsAHelicopterOfArmour()
        {
            // 700 hit points vs Wirbelwind's 350 per firing event: exactly two shots, 0.75 s apart.
            GroundUnit gun = Spawn(wirbelwind, BaseController.PlayerOwnerId, Far);
            GroundUnit heli = AirTarget(UnitDomain.Helicopter, Far + new Vector3(0f, 0f, 6f), 700f);
            float t = 0f, first = -1f, second = -1f;
            while (heli != null && heli.IsAlive && t < 5f)
            {
                UnitSystemDriver.Tick(0.01f);
                t += 0.01f;
                if (first < 0f && gun.Weapon.ShotsFired == 1) first = t;
                if (second < 0f && gun.Weapon.ShotsFired == 2) second = t;
            }

            Assert.IsTrue(heli == null || !heli.IsAlive, "destroyed");
            Assert.AreEqual(2, gun.Weapon.ShotsFired, "350 + 350 = 700");
            // Combat Visuals Stage 2: the kill comes when the second shot LANDS; the shots themselves are a reload apart.
            Assert.AreEqual(0.75f, second - first, 0.011f, "the second shot one reload interval after the first");
        }

        // ------------------------------------------------------------ ranges

        /// <summary>Places a target at <paramref name="distance"/> (ahead) and runs 1.5 s: (acquired, fired).</summary>
        private (bool acquired, bool fired) Probe(UnitDefinition d, UnitDomain domain, float distance)
        {
            UnitRegistry.Clear();
            GroundUnit gun = Spawn(d, BaseController.PlayerOwnerId, Far);
            GroundUnit target = AirTarget(domain, Far + new Vector3(0f, 0f, distance));
            bool acquired = false;
            for (int i = 0; i < 30; i++) { UnitSystemDriver.Tick(0.05f); acquired |= gun.Weapon.Target == target; }
            bool fired = gun.Weapon.ShotsFired > 0;
            Object.DestroyImmediate(gun.gameObject);
            Object.DestroyImmediate(target.gameObject);
            return (acquired, fired);
        }

        [Test]
        public void Range_Wirbelwind_DoubleOnlyAgainstHelicopters()
        {
            Assert.AreEqual((true, true), Probe(wirbelwind, UnitDomain.Helicopter, 15.5f), "helicopter at 15.5: within 16");
            Assert.AreEqual((false, false), Probe(wirbelwind, UnitDomain.Helicopter, 16.5f), "helicopter beyond 16");
            Assert.AreEqual((true, true), Probe(wirbelwind, UnitDomain.Aircraft, 7.5f), "aircraft within 8");
            Assert.AreEqual((false, false), Probe(wirbelwind, UnitDomain.Aircraft, 8.5f), "aircraft at 8.5: seen (sight 9), out of the normal range 8: not a target (Fix 8)");
            Assert.AreEqual((false, false), Probe(wirbelwind, UnitDomain.Aircraft, 12f), "aircraft range NOT doubled");
        }

        [Test]
        public void Range_Type98_DoubleOnlyAgainstAircraft()
        {
            Assert.AreEqual((true, true), Probe(type98, UnitDomain.Aircraft, 15.5f), "aircraft within 16");
            Assert.AreEqual((false, false), Probe(type98, UnitDomain.Aircraft, 16.5f));
            Assert.AreEqual((true, true), Probe(type98, UnitDomain.Helicopter, 7.5f));
            Assert.AreEqual((false, false), Probe(type98, UnitDomain.Helicopter, 8.5f));
            Assert.AreEqual((false, false), Probe(type98, UnitDomain.Helicopter, 12f), "helicopter range NOT doubled");
        }

        [Test]
        public void Range_Ostwind_NormalAgainstBoth_SightNine()
        {
            foreach (UnitDomain domain in new[] { UnitDomain.Helicopter, UnitDomain.Aircraft })
            {
                Assert.AreEqual((true, true), Probe(ostwind, domain, 7.5f), domain + " within 8");
                Assert.AreEqual((false, false), Probe(ostwind, domain, 8.5f), domain + " seen, out of range: not a target (Fix 8)");
                Assert.AreEqual((false, false), Probe(ostwind, domain, 9.5f), domain + " beyond sight 9");
                Assert.AreEqual(8f, ostwind.WeaponRangeUnityAgainst(domain), 1e-4f);
                Assert.AreEqual(8f, ostwind.AcquisitionRangeUnityAgainst(domain), 1e-4f);
            }

            foreach (UnitDefinition d in All) Assert.AreEqual(9f, d.SightRangeUnity, 1e-4f, d.displayName + ": sight 9 for all three");
        }

        [Test]
        public void Range_Multiplier_NeverStacks_OnReacquisition()
        {
            GroundUnit gun = Spawn(wirbelwind, BaseController.PlayerOwnerId, Far);
            GroundUnit heli = AirTarget(UnitDomain.Helicopter, Far + new Vector3(0f, 0f, 10f));
            for (int cycle = 0; cycle < 6; cycle++)
            {
                heli.transform.position = Far + new Vector3(0f, 0f, 10f); // in range: acquired
                UnitRegistry.InvalidateGrid();
                Run(0.6f, 0.05f);
                Assert.AreSame(heli, gun.Weapon.Target, "cycle " + cycle);
                Assert.AreEqual(16f, gun.Weapon.WeaponRangeAgainst(heli), 1e-4f, "still 2 x 8 after reacquisition " + cycle);
                heli.transform.position = Far + new Vector3(0f, 0f, 30f); // out of range: dropped
                UnitRegistry.InvalidateGrid();
                Run(0.6f, 0.05f);
                Assert.IsNull(gun.Weapon.Target, "dropped beyond 16, cycle " + cycle);
            }

            Assert.AreEqual(2f, wirbelwind.weaponRangeMultiplierVsHelicopters, "the definition is never modified");
            Assert.AreEqual(8f, wirbelwind.weaponRangeSC);
            heli.transform.position = Far + new Vector3(0f, 0f, 16.5f);
            UnitRegistry.InvalidateGrid();
            int shots = gun.Weapon.ShotsFired;
            Run(1f, 0.05f);
            Assert.AreEqual(shots, gun.Weapon.ShotsFired, "16.5 stays out of range: no 4 x");
        }

        // ------------------------------------------------------------ turret

        [Test]
        public void Turret_Tracks360_Smoothly_HullUntouched_ShotsAlongTheTurret()
        {
            foreach (UnitDefinition d in All)
            {
                UnitRegistry.Clear();
                GroundUnit gun = Spawn(d, BaseController.PlayerOwnerId, Far, 30f);
                Quaternion hull = gun.transform.rotation;
                Vector3 hullPos = gun.transform.position;
                TurretAimer aimer = gun.Turret;
                float rate = d.turretTurnDegreesPerSecond;
                // A helicopter circling the vehicle at radius 6, 30 deg/s (half the traverse rate), two full laps.
                GroundUnit heli = AirTarget(d.weaponRangeMultiplierVsAircraft > 1f ? UnitDomain.Aircraft : UnitDomain.Helicopter, Far + new Vector3(0f, 0f, 6f));
                const float dt = 0.05f;
                float angle = 0f, unwrapped = 0f, prevYaw = aimer.LocalYaw, maxStep = 0f, maxLateError = 0f, maxShotError = 0f;
                int shotSteps = 0;
                for (int i = 0; i < (int)(24f / dt); i++)
                {
                    angle += 30f * dt;
                    heli.transform.position = Far + Quaternion.Euler(0f, angle, 0f) * new Vector3(0f, 0f, 6f);
                    UnitSystemDriver.Tick(dt);
                    float yaw = aimer.LocalYaw;
                    float step = Mathf.DeltaAngle(prevYaw, yaw);
                    maxStep = Mathf.Max(maxStep, Mathf.Abs(step));
                    unwrapped += step;
                    prevYaw = yaw;
                    if (i * dt > 4f) maxLateError = Mathf.Max(maxLateError, aimer.AimErrorDegrees);
                    if (gun.Weapon.FiredThisStep)
                    {
                        shotSteps++;
                        Vector3 toTarget = heli.AimPoint - gun.Weapon.LastShotOrigin;
                        toTarget.y = 0f;
                        maxShotError = Mathf.Max(maxShotError, Vector3.Angle(gun.Weapon.LastShotDirection, toTarget));
                        Vector3 turretHeading = aimer.Turret.forward;
                        turretHeading.y = 0f;
                        // Recorded when it fired; the turret then traversed at most one step (rate x dt) in the same tick.
                        Assert.LessOrEqual(Vector3.Angle(turretHeading, gun.Weapon.LastShotDirection), rate * dt + 0.01f, "the shot leaves along the turret");
                    }
                }

                string n = d.displayName;
                // Two laps of the target = 720 deg, minus the initial offset (hull yaw 30) and the trailing lag: continuous, never unwound.
                Assert.Greater(Mathf.Abs(unwrapped), 640f, n + ": nearly two full turns in one direction, no flipping back");
                Assert.LessOrEqual(maxStep, rate * dt + 0.01f, n + ": smooth, rate-limited traverse (never snaps)");
                Assert.Less(maxLateError, 6f, n + ": keeps on a moving target once caught up");
                // ~20 s on target after catching up, one shot per reload interval.
                Assert.Greater(shotSteps, Mathf.FloorToInt(18f / d.reloadSeconds), n + ": fires while tracking all round, behind the vehicle too");
                Assert.LessOrEqual(maxShotError, d.aimToleranceDegrees + 0.5f, n + ": shots only along the aimed turret");
                Assert.AreEqual(hull, gun.transform.rotation, n + ": the hull never turns to aim");
                Assert.AreEqual(hullPos, gun.transform.position, n + ": nor moves");
                Vector3 e = aimer.Turret.localEulerAngles;
                Assert.AreEqual(0f, Mathf.DeltaAngle(0f, e.x), 0.01f, n + ": no pitch");
                Assert.AreEqual(0f, Mathf.DeltaAngle(0f, e.z), 0.01f, n + ": no roll");
                Assert.AreSame(aimer.Turret, aimer.Gun.parent, n + ": barrels stay on the turret");

                // Combat ends (target destroyed): smooth return to the default orientation.
                heli.transform.position = Far + new Vector3(0f, 0f, -6f); // behind
                Run(4f, dt);
                // World -Z from a hull yawed 30: 150 deg off the hull's forward, i.e. behind the vehicle.
                Assert.AreEqual(0f, Mathf.DeltaAngle(aimer.LocalYaw, Mathf.DeltaAngle(30f, 180f)), 3f, n + ": tracks a target behind the vehicle");
                heli.Health.TakeDamage(1e9f, null);
                prevYaw = aimer.LocalYaw;
                float t = 0f;
                while (Mathf.Abs(aimer.LocalYaw) > 0.01f && t < 6f)
                {
                    UnitSystemDriver.Tick(dt);
                    t += dt;
                    Assert.LessOrEqual(Mathf.Abs(Mathf.DeltaAngle(prevYaw, aimer.LocalYaw)), rate * dt + 0.01f, n + ": smooth return");
                    prevYaw = aimer.LocalYaw;
                }

                Assert.AreEqual(0f, aimer.LocalYaw, 0.01f, n + ": back to the hull's forward direction");
                Assert.IsNull(gun.Weapon.Target);
                Object.DestroyImmediate(gun.gameObject);
            }
        }

        [Test]
        public void Turret_TracksWhileTheHullDrives_HullFollowsItsOrder()
        {
            GroundUnit gun = Spawn(ostwind, BaseController.PlayerOwnerId, Far);
            GroundUnit heli = AirTarget(UnitDomain.Helicopter, Far + new Vector3(5f, 0f, -3f));
            Assert.IsTrue(gun.CommandMove(Far + new Vector3(0f, 0f, 20f)), "drive forward");
            float minForwardDot = 1f;
            for (int i = 0; i < 80; i++)
            {
                heli.transform.position = gun.transform.position + new Vector3(5f, 0f, -3f); // keeps station behind-right
                UnitSystemDriver.Tick(0.05f);
                minForwardDot = Mathf.Min(minForwardDot, Vector3.Dot(gun.transform.forward, Vector3.forward));
            }

            Assert.Greater(minForwardDot, 0.99f, "the hull keeps to its move order, never turned to aim");
            Assert.Greater(gun.transform.position.z, Far.z + 3f, "it drove");
            Vector3 to = heli.AimPoint - gun.Turret.Turret.position;
            to.y = 0f;
            Vector3 heading = gun.Turret.Turret.forward;
            heading.y = 0f;
            Assert.Less(Vector3.Angle(heading, to), 3f, "the turret holds the target behind-right while driving");
            Assert.Greater(Mathf.Abs(gun.Turret.LocalYaw), 100f);
        }

        // ------------------------------------------------------------ menu (Row 3 + Row 4)

        [Test]
        public void Menu_Row3AndRow4_ShowOnlyTheEightCardStatistics()
        {
            BaseController b = NewBase("Tank");
            UnitCatalog catalog = UnitCatalog.Load();
            var expectedDamage = new Dictionary<string, string>
            {
                { "Panzerkampfwagen 35(t)", "450–450" }, { "BT-7", "500–500" }, { "T-70", "550–550" }, { "Tetrarch", "400–400" },
                { "Breda 501", "1,250–5" },
                { "Wirbelwind", "350–180" }, { "Ostwind", "180–180" }, { "Type 98 AA Tank", "380–140" },
            };
            var expectedEffective = new Dictionary<string, string>
            {
                { "Panzerkampfwagen 35(t)", "Ground troops" }, { "BT-7", "Ground troops" }, { "T-70", "Ground troops" }, { "Tetrarch", "Ground troops" },
                { "Breda 501", "Bases" },
                { "Wirbelwind", "Helicopters, especially" }, { "Ostwind", "Helicopters and Aircraft" }, { "Type 98 AA Tank", "Aircraft, especially" },
            };
            string[] hidden = { "Group size", "Group capacity", "Speed", "Sight", "Range", "Reload", "Firepower", "Pieces" };
            var rows = new List<KeyValuePair<string, string>>();
            int checkedUnits = 0;
            // The Row 4 Anti-Rail / Anti-Boat specialists (2026-12-09) have their own full card (RailNavalTroopsTests).
            foreach (UnitDefinition d in catalog.units.Where(u => (u.menuCategory == BaseMenuCategory.Light || u.menuCategory == BaseMenuCategory.Medium) && !u.IsRailOrNavalSpecialist))
            {
                UnitProductionQuote q = UnitProductionRules.Evaluate(b, d, resources);
                BaseMenuInfoPanel.Content c = BaseMenuUnitProductionOption.BuildContent(d, q, resources, "Base", "B1", null, rows);
                string n = d.displayName;
                CollectionAssert.AreEqual(BaseMenuUnitProductionOption.CardStatLabels, rows.Take(8).Select(r => r.Key).ToArray(), n + ": same eight rows, same order");
                string Value(string key) => rows.Single(r => r.Key == key).Value;
                Assert.AreEqual(A(d.CostOf(ResourceType.Military)) + " / " + A(Bal(ResourceType.Military)), Value("MP"), n);
                Assert.AreEqual(A(d.CostOf(ResourceType.Iron)) + " / " + A(Bal(ResourceType.Iron)), Value("Iron"), n);
                Assert.AreEqual(A(d.CostOf(ResourceType.Aluminium)) + " / " + A(Bal(ResourceType.Aluminium)), Value("Aluminium"), n);
                Assert.AreEqual(A(d.CostOf(ResourceType.Fuel)) + " / " + A(Bal(ResourceType.Fuel)), Value("Fuel per piece"), n);
                Assert.AreEqual(FlakBuildOptionConfig.FormatDuration(Mathf.RoundToInt(d.productionSeconds)), Value("Production time"), n);
                Assert.AreEqual(d.armour.ToString("0.##"), Value("Armour"), n);
                Assert.AreEqual(expectedDamage[n], Value("Damage"), n);
                Assert.AreEqual(expectedEffective[n], Value("Effective against"), n);
                foreach (KeyValuePair<string, string> r in rows)
                foreach (string h in hidden)
                    StringAssert.DoesNotContain(h, r.Key, n + ": " + h + " is not displayed");
                foreach (string h in hidden) StringAssert.DoesNotContain(h, c.description, n);
                checkedUnits++;
            }

            Assert.AreEqual(8, checkedUnits, "5 Light + 3 Medium");
            Assert.AreEqual("40s", FlakBuildOptionConfig.FormatDuration(Mathf.RoundToInt(ostwind.productionSeconds)), "Ostwind card: 40 seconds");
        }

        // ------------------------------------------------------------ Row 3 preserved

        [Test]
        public void LightTroops_Unchanged_GroundOnly()
        {
            foreach (UnitDefinition d in UnitCatalog.Load().units.Where(u => u.menuCategory == BaseMenuCategory.Light))
            {
                Assert.AreEqual(UnitDomain.Ground, d.domain, d.displayName);
                Assert.AreEqual(UnitDomainMask.Ground, d.engages, d.displayName + ": ground only");
                Assert.AreEqual(1f, d.WeaponRangeMultiplierAgainst(UnitDomain.Helicopter));
                Assert.AreEqual(d.WeaponRangeUnity, d.WeaponRangeUnityAgainst(UnitDomain.Ground));
                Assert.AreEqual(Mathf.Min(d.SightRangeUnity, d.WeaponRangeUnity), d.MaxAcquisitionRangeUnity, d.displayName + ": acquisition = sight, at most the firing range (Fix 8)");
                Assert.AreEqual(d.firepower, d.FirepowerAgainst(UnitDomain.Ground), d.displayName);
                Assert.IsFalse(d.Engages(UnitDomain.Helicopter) || d.Engages(UnitDomain.Aircraft), d.displayName + " has no anti-air");
            }

            // The 35(t) ignores an air target in range and still kills a ground tank exactly as before (one 450 hit).
            GroundUnit pz = Spawn(def, BaseController.PlayerOwnerId, Far);
            GroundUnit heli = AirTarget(UnitDomain.Helicopter, Far + new Vector3(0f, 0f, 3f));
            Run(2f, 0.05f);
            Assert.IsNull(pz.Weapon.Target);
            Assert.AreEqual(heli.Health.MaxHealth, heli.Health.CurrentHealth);
            GroundUnit enemy = Spawn(def, "ENEMY_GROUND", Far + new Vector3(0f, 0f, 4f));
            enemy.Weapon.enabled = false;
            UnitRegistry.InvalidateGrid();
            for (int i = 0; i < 100 && pz.Weapon.ShotsFired == 0; i++) UnitSystemDriver.Tick(0.05f);
            LandInFlight(pz); // the shell lands (Combat Visuals Stage 2)
            Assert.AreEqual(1, pz.Weapon.ShotsFired);
            Assert.IsFalse(enemy != null && enemy.IsAlive, "450 firepower one-shots 100 armour");
        }
    }
}
