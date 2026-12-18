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
    /// Row 5 "Heavy" troops (user specification 2026-12-07): King Tiger, Tiger I, Churchill IV, Panzer VIII Maus, T28.
    ///   - exact specification values (costs, MP, Fuel per piece, time, firepower per shot min / max, armour, ranges,
    ///     speed, reload, pieces per group), production through the shared system, dedicated groups of 5 / 6 / 7 / 3 / 3;
    ///   - shot-then-reload: every shot deals a damage rolled between the minimum and the maximum, then the reload
    ///     interval; the reload is per vehicle and never reset by target changes, turning or movement;
    ///   - the four turreted tanks aim with their turret (hull untouched); the T28 has NO turret and turns its WHOLE
    ///     body, smoothly, firing only once aligned, without oscillating and without its mover fighting the aim;
    ///   - the Row 5 card (the eight shared statistics + weapon range, sight, speed, reload);
    ///   - earlier troops unchanged (fixed firepower, turret mount).
    /// Ground targets are TEST FIXTURES (copies of the 35(t) with huge armour and the weapon off).
    /// </summary>
    public class HeavyTanksTests : UnitTestFixture
    {
        private const string HeavyDir = "Assets/Data/Units/WW2/Heavy Tanks/";
        private const string SuperDir = "Assets/Data/Units/WW2/Super Heavy Tanks/";
        private const string DestroyerDir = "Assets/Data/Units/WW2/Super Heavy Tank Destroyers/";

        private UnitDefinition kingTiger, tiger, churchill, maus, t28;

        private struct Row
        {
            public string name; public long iron, al, mp, fuel; public float seconds, min, max, armour, range, sight, speed, reload;
            public int group; public string effective, time; public WeaponMount mount; public string unitClass;
        }

        /// <summary>The authoritative table (user, 2026-12-07).</summary>
        private static readonly Row[] Table =
        {
            new Row { name = "King Tiger", iron = 9500000, al = 5500000, seconds = 1400f, mp = 175, min = 1800f, max = 2500f, armour = 4166f, range = 10f, sight = 17f,
                      speed = 1.0f, fuel = 100, reload = 4f, group = 5, effective = "Heavy Tanks, Medium Tanks, Ground Troops", time = "23m 20s",
                      mount = WeaponMount.RotatingTurret, unitClass = "Heavy Tanks" },
            new Row { name = "Tiger I", iron = 5500000, al = 2500000, seconds = 960f, mp = 130, min = 1200f, max = 1800f, armour = 2500f, range = 10f, sight = 14f,
                      speed = 1.1f, fuel = 85, reload = 3f, group = 6, effective = "Medium Tanks, Heavy Tanks, Ground Troops", time = "16m",
                      mount = WeaponMount.RotatingTurret, unitClass = "Heavy Tanks" },
            new Row { name = "Churchill IV", iron = 4000000, al = 2000000, seconds = 840f, mp = 110, min = 800f, max = 1200f, armour = 2800f, range = 8f, sight = 12f,
                      speed = 0.9f, fuel = 75, reload = 3f, group = 7, effective = "Infantry, Light Tanks, Medium Tanks", time = "14m",
                      mount = WeaponMount.RotatingTurret, unitClass = "Heavy Tanks" },
            new Row { name = "Panzer VIII Maus", iron = 11000000, al = 3000000, seconds = 2400f, mp = 250, min = 3000f, max = 7500f, armour = 5000f, range = 9f, sight = 17f,
                      speed = 0.5f, fuel = 125, reload = 5f, group = 3, effective = "Heavy Tanks, Fortified Ground Units, Ground Troops", time = "40m",
                      mount = WeaponMount.RotatingTurret, unitClass = "Super Heavy Tanks" },
            new Row { name = "T28", iron = 9500000, al = 4500000, seconds = 1800f, mp = 750, min = 2000f, max = 5000f, armour = 7500f, range = 10f, sight = 15f,
                      speed = 0.5f, fuel = 100, reload = 5f, group = 3, effective = "Heavy Tanks, Fortified Positions, Ground Troops", time = "30m",
                      mount = WeaponMount.FixedCasemate, unitClass = "Super Heavy Tank Destroyers" },
        };

        [SetUp]
        public void SetUpRow5()
        {
            kingTiger = Load(HeavyDir + "King Tiger.asset");
            tiger = Load(HeavyDir + "Tiger I.asset");
            churchill = Load(HeavyDir + "Churchill IV.asset");
            maus = Load(SuperDir + "Panzer VIII Maus.asset");
            t28 = Load(DestroyerDir + "T28.asset");
            UnitSelectionController.AutoInput = false;
            GroupMovement.Clear();
        }

        [TearDown]
        public void TearDownRow5()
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

        private UnitDefinition[] All => new[] { kingTiger, tiger, churchill, maus, t28 };
        private UnitDefinition[] Turreted => new[] { kingTiger, tiger, churchill, maus };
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

        /// <summary>TEST FIXTURE ONLY: a hostile ground target (a 35(t) copy, weapon off) of the given armour.</summary>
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

        /// <summary>Degrees between the vehicle's heading and the direction to <paramref name="p"/> (flat).</summary>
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
        public void Catalog_Row5_FiveBoxesInOrder_ModelsTexturedAndRigged()
        {
            UnitCatalog catalog = UnitCatalog.Load();
            Assert.IsTrue(catalog.Validate(out string error), error);
            List<UnitDefinition> row5 = catalog.units.Where(u => u.menuCategory == BaseMenuCategory.Heavy).OrderBy(u => u.menuBox).ToList();
            CollectionAssert.AreEqual(new[] { "King Tiger", "Tiger I", "Churchill IV", "Panzer VIII Maus", "T28" }, row5.Select(u => u.displayName).ToArray());
            CollectionAssert.AreEqual(new[] { 1, 2, 3, 4, 5 }, row5.Select(u => u.menuBox).ToArray());
            var layout = new BaseMenuGridLayout();
            foreach (UnitDefinition u in row5)
            {
                string n = u.displayName;
                Assert.IsTrue(BaseMenuUnitProductionOption.ResolveCell(layout, u, out int r, out _), n);
                Assert.AreEqual(4, r, n + ": Row 5");
                Assert.AreEqual(BaseMenuCategory.Heavy, layout.rows[r].category);
                Assert.IsNotNull(u.artwork, n + " artwork");
                Assert.IsNotNull(u.prefab, n + " prefab");

                // Imported model, textured: every renderer uses the unit's URP material with the Tripo base colour and normal maps.
                foreach (MeshRenderer mr in u.prefab.GetComponentsInChildren<MeshRenderer>())
                {
                    Assert.IsNotNull(mr.sharedMaterial, n + ": " + mr.name + " material");
                    if (mr.name == "Turret Ring") continue;
                    Assert.IsNotNull(mr.sharedMaterial.GetTexture("_BaseMap"), n + ": base colour texture");
                    Assert.IsNotNull(mr.sharedMaterial.GetTexture("_BumpMap"), n + ": normal map");
                    MeshFilter mf = mr.GetComponent<MeshFilter>();
                    Assert.IsNotNull(mf.sharedMesh, n + ": " + mr.name + " mesh");
                    StringAssert.StartsWith("Assets/TripoModels/", AssetDatabase.GetAssetPath(mf.sharedMesh), n + ": split from the imported Tripo model");
                }

                TurretAimer aimer = u.prefab.GetComponent<TurretAimer>();
                Transform hull = u.prefab.transform.Find("Model/Hull");
                Assert.IsNotNull(hull, n + ": Model > Hull");
                Assert.IsNotNull(hull.Find("Running Gear"), n);
                Assert.IsNotNull(aimer.Gun, n + ": gun");
                Assert.AreSame(aimer.Gun, aimer.Muzzle.parent, n + ": muzzle on the gun");
                Assert.Greater(aimer.Muzzle.position.z, hull.position.z + 0.15f, n + ": the gun points to the vehicle front");
                Assert.Greater(aimer.Gun.GetComponent<MeshFilter>().sharedMesh.triangles.Length, 0, n + ": barrel geometry");
                if (u.HasFixedGun)
                {
                    Assert.IsTrue(aimer.IsFixedMount, n + ": fixed casemate mount");
                    Assert.IsNull(aimer.Turret, n + ": NO turret transform");
                    Assert.AreSame(hull, aimer.Gun.parent, n + ": the gun is mounted in the hull");
                    Assert.IsFalse(u.prefab.GetComponentsInChildren<Transform>(true).Any(t => t.name.Contains("Turret")), n + ": no turret (nor ring, nor substitute) anywhere");
                }
                else
                {
                    Assert.IsFalse(aimer.IsFixedMount, n);
                    Assert.IsNotNull(aimer.Turret, n + ": turret pivot");
                    Assert.AreSame(hull, aimer.Turret.parent, n + ": the turret sits on the hull");
                    Assert.AreSame(aimer.Turret, aimer.Gun.parent, n + ": the barrel follows the turret");
                    Assert.IsNull(aimer.Turret.Find("Running Gear"), n);
                    Assert.AreEqual(Quaternion.identity, aimer.Turret.localRotation, n + ": the turret rests at 0");
                    Assert.Greater(aimer.Turret.GetComponent<MeshFilter>().sharedMesh.triangles.Length, 0, n + ": turret geometry");
                    Assert.Less(Mathf.Abs(aimer.Turret.localPosition.x), 0.01f, n + ": turret pivot on the centre line");
                }

                // Grounded: the collider rests on the root (lowest point at 0) and the vehicle stays within the 35(t)'s
                // footprint, so the formation pitch and the preserved slots do not move.
                BoxCollider box = u.prefab.GetComponent<BoxCollider>();
                Assert.AreEqual(0f, box.center.y - box.size.y * 0.5f, 1e-3f, n + ": the collider stands on the ground");
                Vector3 pz = def.prefab.GetComponent<BoxCollider>().size;
                Assert.LessOrEqual(box.size.x, pz.x, n + " width");
                Assert.LessOrEqual(box.size.z, pz.z + 1e-4f, n + " length");
                Assert.AreEqual(box.size.z * 0.5f, u.halfLength, 1e-3f, n + ": half length = the model's");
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
                Assert.AreEqual(row.unitClass, d.unitClass, n);
                Assert.AreEqual(row.iron, d.CostOf(ResourceType.Iron), n);
                Assert.AreEqual(row.al, d.CostOf(ResourceType.Aluminium), n);
                Assert.AreEqual(row.mp, d.CostOf(ResourceType.Military), n + " MP");
                Assert.AreEqual(row.fuel, d.CostOf(ResourceType.Fuel), n + " fuel per piece");
                Assert.AreEqual(4, d.costs.Count, n + ": Iron, Aluminium, MP, Fuel only");
                Assert.AreEqual(row.seconds, d.productionSeconds, n);
                Assert.AreEqual(row.time, FlakBuildOptionConfig.FormatDuration(Mathf.RoundToInt(d.productionSeconds)), n);
                Assert.AreEqual(row.min, d.firepower, n + ": minimum firepower per shot");
                Assert.AreEqual(row.max, d.firepowerMax, n + ": maximum firepower per shot");
                Assert.IsTrue(d.HasFirepowerRange, n);
                Assert.AreEqual(row.min, d.FirepowerAgainst(UnitDomain.Ground), n);
                Assert.AreEqual(row.max, d.FirepowerMaxAgainst(UnitDomain.Ground), n);
                Assert.AreEqual(UnitDomainMask.Ground, d.engages, n + ": ground only");
                Assert.IsFalse(d.Engages(UnitDomain.Helicopter) || d.Engages(UnitDomain.Aircraft), n);
                Assert.AreEqual(row.armour, d.armour, n);
                Assert.AreEqual(row.armour, d.MaxHealth, n + ": armour = hit points");
                Assert.AreEqual(row.range, d.weaponRangeSC, n);
                Assert.AreEqual(row.sight, d.sightRangeSC, n);
                Assert.AreEqual(row.range, d.WeaponRangeUnityAgainst(UnitDomain.Ground), 1e-4f, n);
                Assert.AreEqual(Mathf.Min(row.sight, row.range), d.MaxAcquisitionRangeUnity, 1e-4f, n + ": acquires within sight and firing range (Fix 8)");
                Assert.AreEqual(row.speed, d.speedSC, 1e-5f, n);
                Assert.AreEqual(row.reload, d.reloadSeconds, n + ": reload");
                Assert.IsTrue(d.IsResolved(UnitSpecField.Reload), n);
                Assert.AreEqual(row.group, d.groupSize, n);
                Assert.AreEqual(row.group, d.OwnGroupSize, n);
                Assert.IsTrue(d.FormsDedicatedGroups, n + ": own groups of its size");
                Assert.AreEqual(row.mount, d.weaponMount, n);
                Assert.IsTrue(d.CanBeProduced, n + " " + UnitDefinition.FieldNames(d.MissingForProduction));
                Assert.IsTrue(d.CanFire, n);
                Assert.AreEqual(UnitSpecField.FirepowerVsBase, d.unresolvedSpecs, n + ": only firepower vs base was not supplied");
                Assert.AreEqual(BaseMenuCategory.Heavy, d.menuCategory, n);
                Assert.AreEqual(row.effective, d.EffectiveAgainstText, n);
                Assert.AreEqual($"{A((long)row.min)}–{A((long)row.max)}", BaseMenuUnitProductionOption.DamageText(d), n + ": min–max");
                Assert.IsNotNull(UnitEligibilityTable.Current.Find(d), n + ": eligibility entry");
            }
        }

        [Test]
        public void Firepower_Roll_IsUniformBetweenMinAndMax_FixedValuesNeverDraw()
        {
            var rng = new System.Random(12345);
            float lo = float.MaxValue, hi = float.MinValue;
            double sum = 0;
            const int n = 20000;
            for (int i = 0; i < n; i++)
            {
                float v = UnitCombatRules.RollFirepower(1800f, 2500f, rng);
                Assert.GreaterOrEqual(v, 1800f);
                Assert.LessOrEqual(v, 2500f);
                lo = Mathf.Min(lo, v);
                hi = Mathf.Max(hi, v);
                sum += v;
            }

            Assert.Less(lo, 1800f + 7f, "reaches the minimum");
            Assert.Greater(hi, 2500f - 7f, "reaches the maximum");
            Assert.AreEqual(2150.0, sum / n, 7.0, "uniform: mean at the midpoint");
            var untouched = new System.Random(1);
            double before = new System.Random(1).NextDouble();
            Assert.AreEqual(450f, UnitCombatRules.RollFirepower(450f, 0f, untouched), "a fixed firepower is returned unchanged");
            Assert.AreEqual(450f, UnitCombatRules.RollFirepower(450f, 450f, untouched));
            Assert.AreEqual(before, untouched.NextDouble(), "and draws nothing");
        }

        // ------------------------------------------------------------ production

        [Test]
        public void Production_ChargesExactCosts_ExactTimers_DedicatedGroups_FromTheImportedPrefab()
        {
            foreach (Row row in Table)
            {
                UnitRegistry.Clear();
                TroopGroups.Clear();
                UnitDefinition d = ByName(row.name);
                BaseController b = NewBase("Tank");
                Assert.AreNotEqual(UnitProductionResult.Available, UnitProductionRules.Evaluate(b, d, resources).status, row.name + ": not affordable from the start balances");
                GrantFor(d, 1);
                long iron = Bal(ResourceType.Iron), al = Bal(ResourceType.Aluminium), mp = Bal(ResourceType.Military), fuel = Bal(ResourceType.Fuel);
                Assert.AreEqual(UnitProductionResult.Started, UnitProductionRules.TryStartOnLine(b, d), row.name + " (real eligibility table)");
                Assert.AreEqual(iron - row.iron, Bal(ResourceType.Iron), row.name);
                Assert.AreEqual(al - row.al, Bal(ResourceType.Aluminium), row.name);
                Assert.AreEqual(mp - row.mp, Bal(ResourceType.Military), row.name + " MP");
                Assert.AreEqual(fuel - row.fuel, Bal(ResourceType.Fuel), row.name + " Fuel");
                BaseUnitProduction line = UnitProductionRules.GetQueue(b);
                Assert.AreEqual(row.seconds, line.CurrentRemainingSeconds, 1e-6, row.name + ": timer");
                Assert.AreEqual(0, line.Tick(row.seconds - 0.1), row.name + ": not before its time");
                Assert.AreEqual(1, line.Tick(0.1), row.name + $": {row.seconds} s");
                GroundUnit u = UnitRegistry.All.Single();
                Assert.AreSame(d, u.Definition);
                Assert.AreEqual(row.armour, u.Health.MaxHealth);
                Assert.AreSame(d, TroopGroups.GroupOf(u).Kind, row.name + ": its own group");
                Assert.AreEqual(row.group, TroopGroups.GroupOf(u).Size, row.name);
                Assert.AreEqual(d.HasFixedGun, u.Turret.IsFixedMount, row.name);
                Assert.AreEqual(row.speed, u.Mover.Speed, 1e-5f, row.name + ": speed (SC 1:1 Unity)");
            }
        }

        [Test]
        public void Production_CancelInProduction_Refunds90PercentMaterials_Releases100PercentMilitary_QueueIntact()
        {
            BaseController b = NewBase("Tank");
            GrantFor(kingTiger, 1);
            GrantFor(t28, 2);
            long milUsed = resources.Ledger.GetUsed(ResourceType.Military);
            Assert.AreEqual(ProductionQueueResult.Accepted, ProductionQueueManager.AddTroopOrder(b, kingTiger, 1).result);
            Assert.AreEqual(ProductionQueueResult.Accepted, ProductionQueueManager.AddTroopOrder(b, t28, 2).result);
            Assert.AreEqual(milUsed + 175, resources.Ledger.GetUsed(ResourceType.Military), "Military in use: the King Tiger in production (the T28s pay when they start)");
            BaseProductionQueue q = ProductionQueueManager.GetQueue(b);
            long iron = Bal(ResourceType.Iron), al = Bal(ResourceType.Aluminium), mil = Bal(ResourceType.Military);
            ProductionQueueOperation op = ProductionQueueManager.CancelActive(b, q.ActiveCancelToken);
            Assert.AreEqual(ProductionQueueResult.Removed, op.result);
            StringAssert.StartsWith("King Tiger", op.itemLabel);
            // 2026-12-12 (no reservation): the next order STARTS at once and pays its own price, so it is subtracted here.
            Assert.AreEqual(iron + 9500000L * 9 / 10 - t28.CostOf(ResourceType.Iron), Bal(ResourceType.Iron), "90% of the Iron");
            Assert.AreEqual(al + 5500000L * 9 / 10 - t28.CostOf(ResourceType.Aluminium), Bal(ResourceType.Aluminium), "90% of the Aluminium");
            Assert.AreEqual(mil + 175 - 750, Bal(ResourceType.Military), "Military released in full (the T28 reserved its 750)");
            Assert.AreEqual(milUsed + 750, resources.Ledger.GetUsed(ResourceType.Military), "only the started T28 uses Military");
            Assert.AreSame(t28, TroopQueueAdapter.OrderOf(q.ActiveToken).Definition, "the next order (a T28) started");
            Assert.AreEqual(1, q.PendingTroops(t28), "the other T28 still waits");
            Assert.AreEqual(1800.0, UnitProductionRules.GetQueue(b).CurrentRemainingSeconds, 1e-6, "T28: 30 minutes");
        }

        [Test]
        public void Groups_EachTypeFillsItsOwnSize_ThenStartsANewGroup_OneClickSelectsTheWholeGroup()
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
                CollectionAssert.AreEqual(new[] { row.group, 1 }, groups.Select(g => g.Count).ToArray(), row.name + $": {row.group} pieces per group");
                Assert.AreEqual(groups.Count, TroopGroups.Groups.Count, row.name + ": no mixed group");
                Run(40f);
                UnitSelectionController s = NewSelection();
                s.Select(groups[0].Members[1]);
                Assert.AreEqual(row.group, s.Selected.Count, row.name + ": selecting one vehicle selects its whole group");
                CollectionAssert.AreEquivalent(groups[0].Members, s.Selected);
                Object.DestroyImmediate(s.gameObject);
            }
        }

        [Test]
        public void Groups_MoveAsAFormation_AtTheSlowestPace_DedicatedGroupsStaySeparate()
        {
            BaseController b = NewBase("Tank");
            GrantFor(kingTiger, 5);
            GrantFor(maus, 3);
            Queue(b, kingTiger, 5);
            Queue(b, maus, 3);
            Assert.AreEqual(8, Produce(UnitProductionRules.GetQueue(b)));
            Run(30f);
            TroopGroups.Group kt = TroopGroups.Groups.Single(g => g.Kind == kingTiger);
            TroopGroups.Group mg = TroopGroups.Groups.Single(g => g.Kind == maus);
            UnitSelectionController s = NewSelection();
            s.SelectGroup(kt);
            s.SelectGroup(mg, true);
            Vector3 destination = b.transform.position + new Vector3(0f, 0f, -25f);
            Assert.IsTrue(s.CommandMove(destination));
            GroupMovement.Formation fk = GroupMovement.FormationOf(kt.Members[0]);
            GroupMovement.Formation fm = GroupMovement.FormationOf(mg.Members[0]);
            Assert.IsNotNull(fk);
            Assert.IsNotNull(fm);
            Assert.AreNotSame(fk, fm, "one formation per group");
            Assert.AreEqual(1.0f * GroupMovement.CruiseFactor, fk.CruiseSpeed, 1e-4f, "King Tiger group: its own pace");
            Assert.AreEqual(0.5f * GroupMovement.CruiseFactor, fm.CruiseSpeed, 1e-4f, "Maus group: speed 0.5");
            for (int i = 0; i < 1600 && (GroupMovement.FormationOf(kt.Members[0]) != null || GroupMovement.FormationOf(mg.Members[0]) != null); i++) Run(0.25f);
            Assert.IsNull(GroupMovement.FormationOf(kt.Members[0]), "King Tiger formation arrived");
            Assert.IsNull(GroupMovement.FormationOf(mg.Members[0]), "Maus formation arrived");
            foreach (GroundUnit m in kt.Members.Concat(mg.Members))
            {
                Assert.IsFalse(m.Mover.IsMoving, m.name);
                Assert.Less(Flat(m.transform.position - destination), 6f, m.name + " at the destination");
            }

            Assert.AreEqual(5, kt.Count);
            Assert.AreEqual(3, mg.Count);
        }

        // ------------------------------------------------------------ shot-then-reload

        [Test]
        public void Damage_EachShotRollsBetweenMinAndMax_OneShotPerReload_NoDamageBetweenShots()
        {
            const float dt = 0.01f;
            foreach (UnitDefinition d in All)
            {
                Row row = RowOf(d);
                UnitRegistry.Clear();
                GroundUnit gun = Spawn(d, BaseController.PlayerOwnerId, Far);
                GroundUnit target = Target(Far + new Vector3(0f, 0f, 6f)); // dead ahead: already aimed (turret and fixed gun)
                var shotTimes = new List<float>();
                var shotDamage = new List<float>();
                gun.Weapon.Fired += (w, v, applied) => shotDamage.Add(applied);
                float t = 0f, last = 0f;
                while (t < 31f)
                {
                    UnitSystemDriver.Tick(dt);
                    t += dt;
                    float now = Damage(target);
                    if (gun.Weapon.FiredThisStep) shotTimes.Add(t);
                    // Combat Visuals Stage 2: damage lands with the projectile, so it changes only on a landing step
                    if (!gun.Weapon.ShotLandedThisStep) Assert.AreEqual(last, now, 1e-2f, $"{row.name}: no damage between shots");
                    last = now;
                }

                LandInFlight(gun);
                string n = row.name;
                Assert.GreaterOrEqual(shotTimes.Count, Mathf.FloorToInt(30f / row.reload), n + ": one shot per reload over 30 s");
                Assert.LessOrEqual(shotTimes.Count, Mathf.FloorToInt(31f / row.reload) + 1, n + ": never faster");
                foreach (float applied in shotDamage)
                {
                    Assert.GreaterOrEqual(applied, row.min - 1e-2f, n + ": at least the minimum per shot");
                    Assert.LessOrEqual(applied, row.max + 1e-2f, n + ": at most the maximum per shot");
                }

                Assert.Greater(shotDamage.Distinct().Count(), shotDamage.Count / 2, n + ": rolled per shot, not a fixed value");
                Assert.AreEqual(shotDamage.Sum(), Damage(target), 0.5f, n + ": total = the sum of the shots (not a DPS)");
                for (int i = 1; i < shotTimes.Count; i++)
                {
                    float interval = shotTimes[i] - shotTimes[i - 1];
                    Assert.GreaterOrEqual(interval, row.reload - 1e-3f, n + ": never faster than the reload");
                    Assert.LessOrEqual(interval, row.reload + dt + 1e-3f, n + ": fires again as soon as reloaded");
                }

                Object.DestroyImmediate(gun.gameObject);
                Object.DestroyImmediate(target.gameObject);
            }
        }

        [Test]
        public void Reload_PerVehicle_NotResetByTargetChange_Turning_OrMovement()
        {
            const float dt = 0.01f;
            foreach (UnitDefinition d in new[] { kingTiger, t28 })
            {
                UnitRegistry.Clear();
                float reload = d.reloadSeconds;
                GroundUnit gun = Spawn(d, BaseController.PlayerOwnerId, Far);
                GroundUnit other = Spawn(d, BaseController.PlayerOwnerId, Far + new Vector3(40f, 0f, 0f)); // a second vehicle, its own reload
                GroundUnit first = Target(Far + new Vector3(0f, 0f, 6f), 1f); // dies to the first shot
                GroundUnit second = Target(Far + new Vector3(6f, 0f, 4f));     // ~56 deg right, farther than the first: needs turning
                GroundUnit otherTarget = Target(Far + new Vector3(40f, 0f, 6f));
                float t = 0f, t1 = -1f, t2 = -1f;
                while (t < 15f && t2 < 0f)
                {
                    UnitSystemDriver.Tick(dt);
                    t += dt;
                    if (gun.Weapon.FiredThisStep) { if (t1 < 0f) t1 = t; else t2 = t; }
                }

                string n = d.displayName;
                Assert.Greater(t1, 0f, n + " fired at the first target");
                Assert.IsTrue(first == null || !first.IsAlive, n + ": first target destroyed");
                Assert.Greater(t2, 0f, n + " engaged the second target");
                Assert.GreaterOrEqual(t2 - t1, reload - 1e-3f, n + ": changing target did not reset (shorten) the reload");
                Assert.LessOrEqual(t2 - t1, reload + 0.3f, n + ": the turn happened during the reload, the shot came when reloaded");
                Assert.Greater(other.Weapon.ShotsFired, 0, n + ": the other vehicle fires on its own timer");

                // Movement: the reload keeps counting down exactly while the vehicle drives and turns.
                float before = gun.Weapon.ReloadRemaining;
                Assert.Greater(before, 1f, n);
                Assert.IsTrue(gun.CommandMove(Far + new Vector3(-20f, 0f, 0f)), n + ": move order (a 90 deg turn, then driving)");
                for (int i = 0; i < 100; i++) UnitSystemDriver.Tick(dt);
                Assert.AreEqual(before - 1f, gun.Weapon.ReloadRemaining, 0.02f, n + ": reload counted down 1 s while moving");
                Assert.IsTrue(gun.Mover.IsMoving, n);
                Object.DestroyImmediate(gun.gameObject);
                Object.DestroyImmediate(other.gameObject);
                Object.DestroyImmediate(second.gameObject);
                Object.DestroyImmediate(otherTarget.gameObject);
                if (first != null) Object.DestroyImmediate(first.gameObject);
            }
        }

        // ------------------------------------------------------------ turreted tanks

        [Test]
        public void Turret_RotatesToTheTarget_HullUntouched_FiresOnlyWhenAimed_ShotsAlongTheBarrel()
        {
            const float dt = 0.02f;
            foreach (UnitDefinition d in Turreted)
            {
                UnitRegistry.Clear();
                GroundUnit gun = Spawn(d, BaseController.PlayerOwnerId, Far);
                Quaternion hull = gun.transform.rotation;
                Vector3 hullPos = gun.transform.position;
                TurretAimer aimer = gun.Turret;
                GroundUnit target = Target(Far + new Vector3(6f, 0f, -1f)); // right, slightly behind: ~99 deg of traverse
                float rate = d.turretTurnDegreesPerSecond, prev = aimer.LocalYaw, maxStep = 0f;
                int shots = 0;
                string n = d.displayName;
                for (int i = 0; i < (int)(12f / dt); i++)
                {
                    UnitSystemDriver.Tick(dt);
                    maxStep = Mathf.Max(maxStep, Mathf.Abs(Mathf.DeltaAngle(prev, aimer.LocalYaw)));
                    prev = aimer.LocalYaw;
                    if (!gun.Weapon.FiredThisStep) continue;
                    shots++;
                    Vector3 to = target.AimPoint - gun.Weapon.LastShotOrigin;
                    to.y = 0f;
                    Assert.LessOrEqual(Vector3.Angle(gun.Weapon.LastShotDirection, to), d.aimToleranceDegrees + 0.5f, n + ": fires only when the turret is aimed");
                    Vector3 barrel = aimer.Gun.forward;
                    barrel.y = 0f;
                    Assert.Less(Vector3.Angle(barrel, gun.Weapon.LastShotDirection), rate * dt + 0.5f, n + ": the barrel follows the turret");
                }

                Assert.GreaterOrEqual(shots, Mathf.FloorToInt(10f / d.reloadSeconds), n + ": fires once traversed");
                Assert.AreEqual(Mathf.Atan2(6f, -1f) * Mathf.Rad2Deg, aimer.LocalYaw, d.aimToleranceDegrees, n + ": turret on the target");
                Assert.LessOrEqual(maxStep, rate * dt + 0.01f, n + ": smooth, rate-limited traverse");
                Assert.AreEqual(hull, gun.transform.rotation, n + ": the hull never turns to aim");
                Assert.AreEqual(hullPos, gun.transform.position, n + ": nor moves");
                Assert.IsFalse(gun.Mover.HasAimYaw, n + ": no hull aim request for a turreted tank");

                target.Health.TakeDamage(1e12f, null);
                Run(6f, dt);
                Assert.AreEqual(0f, aimer.LocalYaw, 0.01f, n + ": turret returns to the hull's forward direction");
                Object.DestroyImmediate(gun.gameObject);
            }
        }

        // ------------------------------------------------------------ T28: whole-body aiming

        [Test]
        public void T28_TurnsItsWholeBody_Smoothly_NoTurret_FiresOnlyWhenAligned_NoOscillation()
        {
            const float dt = 0.02f;
            GroundUnit gun = Spawn(t28, BaseController.PlayerOwnerId, Far);
            TurretAimer aimer = gun.Turret;
            Transform gunT = aimer.Gun;
            Quaternion gunLocal = gunT.localRotation;
            Vector3 gunLocalPos = gunT.localPosition;
            Vector3 position = gun.transform.position;
            float rate = t28.hullTurnDegreesPerSecond;

            foreach (Vector3 offset in new[] { new Vector3(7f, 0f, 0f), new Vector3(0f, 0f, -7f), new Vector3(-5f, 0f, 5f) })
            {
                GroundUnit target = Target(Far + offset);
                float startYaw = gun.transform.eulerAngles.y;
                float desired = Mathf.Atan2(offset.x, offset.z) * Mathf.Rad2Deg;
                float prevYaw = startYaw, maxStep = 0f, lastSign = 0f;
                int reversals = 0, shots = 0;
                bool aligned = false;
                float settledMin = float.MaxValue, settledMax = float.MinValue;
                string n = $"T28 vs target at {offset}";
                for (int i = 0; i < (int)(16f / dt); i++)
                {
                    UnitSystemDriver.Tick(dt);
                    float yaw = gun.transform.eulerAngles.y;
                    float step = Mathf.DeltaAngle(prevYaw, yaw);
                    maxStep = Mathf.Max(maxStep, Mathf.Abs(step));
                    if (Mathf.Abs(step) > 1e-3f)
                    {
                        float sign = Mathf.Sign(step);
                        if (lastSign != 0f && sign != lastSign) reversals++;
                        lastSign = sign;
                    }

                    prevYaw = yaw;
                    if (Mathf.Abs(Mathf.DeltaAngle(yaw, desired)) < 0.01f) aligned = true;
                    if (aligned) { settledMin = Mathf.Min(settledMin, yaw); settledMax = Mathf.Max(settledMax, yaw); }
                    Assert.AreEqual(0f, aimer.LocalYaw, n + ": nothing rotates on the hull");
                    Assert.AreEqual(gunLocal, gunT.localRotation, n + ": the gun stays fixed in the hull");
                    if (!gun.Weapon.FiredThisStep) continue;
                    shots++;
                    Assert.LessOrEqual(HullErrorTo(gun, target.transform.position), t28.aimToleranceDegrees + 0.01f, n + ": fires only once the hull is aligned");
                    Vector3 muzzle = aimer.Muzzle.forward;
                    muzzle.y = 0f;
                    Vector3 hullFwd = gun.transform.forward;
                    Assert.Less(Vector3.Angle(muzzle, hullFwd), 0.5f, n + ": the shot leaves along the hull's heading");
                }

                Assert.IsTrue(aligned, n + ": the whole vehicle turned onto the target");
                Assert.AreEqual(0f, Mathf.DeltaAngle(gun.transform.eulerAngles.y, desired), 0.01f, n + ": facing it exactly");
                Assert.LessOrEqual(maxStep, rate * dt + 0.01f, n + ": smooth turn at the hull rate (never snapped)");
                Assert.AreEqual(0, reversals, n + ": turned one way only, no oscillation");
                Assert.Less(settledMax - settledMin, 0.05f, n + ": holds its heading once aligned");
                Assert.GreaterOrEqual(shots, 2, n + ": fires on its reload cycle once aligned");
                Assert.AreEqual(0f, Flat(gun.transform.position - position), 1e-4f, n + ": aiming never moves the vehicle");
                Assert.IsTrue(gun.Mover.IsAimingHull, n);
                Object.DestroyImmediate(target.gameObject);
                Run(1f, dt);
                Assert.IsFalse(gun.Mover.HasAimYaw, n + ": aim released without a target");
                Assert.AreEqual(gunLocalPos, gunT.localPosition, n + ": the gun's recoil returned to its fixed mount");
            }
        }

        [Test]
        public void T28_MovementOwnsTheHullWhileDriving_ThenItAims_WithoutFightingOrOscillating()
        {
            const float dt = 0.02f;
            GroundUnit gun = Spawn(t28, BaseController.PlayerOwnerId, Far);
            GroundUnit target = Target(Far + new Vector3(8f, 0f, 4f));
            Assert.IsTrue(gun.CommandMove(Far + new Vector3(0f, 0f, 6f)), "drive forward");
            float minForwardDot = 1f;
            int shotsWhileDriving = 0, i = 0;
            for (; i < 2000 && gun.Mover.IsDriving; i++)
            {
                UnitSystemDriver.Tick(dt);
                if (gun.Mover.IsDriving) minForwardDot = Mathf.Min(minForwardDot, Vector3.Dot(gun.transform.forward, Vector3.forward));
                if (gun.Weapon.FiredThisStep) shotsWhileDriving++;
            }

            Assert.Greater(minForwardDot, 0.99f, "while driving, the move order owns the hull (no aim turn)");
            Assert.AreEqual(0, shotsWhileDriving, "the target is ~63 deg off the heading: no shot while driving");
            Assert.AreEqual(Far.z + 6f, gun.transform.position.z, 0.1f, "it reached the destination");

            float prevYaw = gun.transform.eulerAngles.y, lastSign = 0f;
            int reversals = 0, shots = 0;
            Vector3 stopped = gun.transform.position;
            for (int k = 0; k < (int)(12f / dt); k++)
            {
                UnitSystemDriver.Tick(dt);
                float step = Mathf.DeltaAngle(prevYaw, gun.transform.eulerAngles.y);
                prevYaw = gun.transform.eulerAngles.y;
                if (Mathf.Abs(step) > 1e-3f)
                {
                    if (lastSign != 0f && Mathf.Sign(step) != lastSign) reversals++;
                    lastSign = Mathf.Sign(step);
                }

                if (gun.Weapon.FiredThisStep)
                {
                    shots++;
                    Assert.LessOrEqual(HullErrorTo(gun, target.transform.position), t28.aimToleranceDegrees + 0.01f, "aligned when firing");
                }
            }

            Assert.Greater(shots, 0, "turned onto the target after stopping and fired");
            Assert.AreEqual(0, reversals, "no oscillation between moving and aiming");
            Assert.AreEqual(0f, Flat(gun.transform.position - stopped), 1e-4f, "the mover did not restart");
            Assert.IsFalse(gun.Mover.IsMoving, "idle, aiming");
        }

        [Test]
        public void T28_InAFormation_GroupAimsWholeBodies_HoldsSlots_ThenResumesTheFormationFacing()
        {
            const float dt = 0.05f;
            BaseController b = NewBase("Tank");
            GrantFor(t28, 3);
            Queue(b, t28, 3);
            Assert.AreEqual(3, Produce(UnitProductionRules.GetQueue(b)));
            Run(30f);
            TroopGroups.Group g = TroopGroups.Groups.Single(x => x.Kind == t28);
            UnitSelectionController s = NewSelection();
            s.SelectGroup(g);
            Vector3 destination = b.transform.position + new Vector3(0f, 0f, -25f);
            Assert.IsTrue(s.CommandMove(destination));
            Assert.IsNotNull(GroupMovement.FormationOf(g.Members[0]));
            for (int i = 0; i < 2400 && GroupMovement.FormationOf(g.Members[0]) != null; i++) Run(0.25f);
            Assert.IsNull(GroupMovement.FormationOf(g.Members[0]), "the formation arrived");
            float formationYaw = g.Members[0].transform.eulerAngles.y;

            // A hostile target to the side of the block: every T28 turns its whole body onto it, in place.
            Vector3 centre = Vector3.zero;
            foreach (GroundUnit m in g.Members) centre += m.transform.position / g.Count;
            Vector3 right = Quaternion.Euler(0f, formationYaw + 90f, 0f) * Vector3.forward;
            GroundUnit target = Target(centre + right * 6f);
            var slots = g.Members.Select(m => m.transform.position).ToList();
            var reversals = new int[g.Count];
            var lastSign = new float[g.Count];
            var prevYaw = g.Members.Select(m => m.transform.eulerAngles.y).ToArray();
            foreach (GroundUnit m in g.Members) m.Weapon.enabled = true; // produced test units hold fire by default
            for (int k = 0; k < (int)(14f / dt); k++)
            {
                UnitSystemDriver.Tick(dt);
                for (int i = 0; i < g.Count; i++)
                {
                    float yaw = g.Members[i].transform.eulerAngles.y;
                    float step = Mathf.DeltaAngle(prevYaw[i], yaw);
                    prevYaw[i] = yaw;
                    if (Mathf.Abs(step) < 1e-3f) continue;
                    if (lastSign[i] != 0f && Mathf.Sign(step) != lastSign[i]) reversals[i]++;
                    lastSign[i] = Mathf.Sign(step);
                }
            }

            for (int i = 0; i < g.Count; i++)
            {
                GroundUnit m = g.Members[i];
                Assert.Greater(m.Weapon.ShotsFired, 0, m.name + ": fired");
                Assert.LessOrEqual(HullErrorTo(m, target.transform.position), t28.aimToleranceDegrees, m.name + ": whole body on the target");
                Assert.AreEqual(0, reversals[i], m.name + ": no oscillation");
                // Hull clearance (approved 2026-12-11): turning a whole hull across its row needs room, so a T28 may be nudged a
                // few centimetres aside instead of turning into its neighbour - never beyond its cap (the reach its measured
                // hull gains while turning); no oscillation (checked above).
                Assert.LessOrEqual(Flat(m.transform.position - slots[i]), m.Mover.MaxAimDisplacement + GroundMover.ParkedSlotTolerance, m.name + ": stays at its slot (only a capped hull-clearance nudge, no drive)");
            }

            // Target gone: a member still turning to its formation heading resumes it (the aim never leaves it stuck).
            target.Health.TakeDamage(1e12f, null);
            Run(8f, dt);
            foreach (GroundUnit m in g.Members) Assert.IsFalse(m.Mover.HasAimYaw, m.name + ": aim released");
            for (int i = 0; i < g.Count; i++)
                Assert.LessOrEqual(Flat(g.Members[i].transform.position - slots[i]), GroundMover.ParkedSlotTolerance, g.Members[i].name + ": back at its slot once the target is gone (no drift)");
            Assert.AreEqual(3, g.Count);
        }

        [Test]
        public void T28_GroupArrivingWithATargetInSight_FormationCompletes_ThenFacesTheFormationHeadingAgain()
        {
            const float dt = 0.05f;
            BaseController b = NewBase("Tank");
            GrantFor(t28, 3);
            Queue(b, t28, 3);
            Assert.AreEqual(3, Produce(UnitProductionRules.GetQueue(b)));
            Run(30f);
            TroopGroups.Group g = TroopGroups.Groups.Single(x => x.Kind == t28);
            foreach (GroundUnit m in g.Members) m.Weapon.enabled = true;
            Vector3 centre = g.Members.Aggregate(Vector3.zero, (a, m) => a + m.transform.position) / g.Count;
            Vector3 destination = b.transform.position + new Vector3(0f, 0f, -25f);
            Vector3 heading = destination - centre;
            heading.y = 0f;
            float formationYaw = Mathf.Atan2(heading.x, heading.z) * Mathf.Rad2Deg;
            // A hostile target beside the destination, inside sight (15) and off the formation heading.
            GroundUnit target = Target(destination + Quaternion.Euler(0f, formationYaw + 90f, 0f) * Vector3.forward * 7f);
            UnitSelectionController s = NewSelection();
            s.SelectGroup(g);
            Assert.IsTrue(s.CommandMove(destination));
            int i = 0;
            for (; i < 4000 && GroupMovement.FormationOf(g.Members[0]) != null; i++) UnitSystemDriver.Tick(dt);
            Assert.IsNull(GroupMovement.FormationOf(g.Members[0]), "the formation completed although its T28 are aiming at a target");
            Run(8f, dt);
            foreach (GroundUnit m in g.Members)
            {
                Assert.IsTrue(m.Mover.IsAimingHull, m.name + " is aiming");
                Assert.LessOrEqual(HullErrorTo(m, target.transform.position), t28.aimToleranceDegrees, m.name + ": whole body on the target");
                Assert.Greater(m.Weapon.ShotsFired, 0, m.name + " fired");
            }

            // Target gone: every T28 turns back to the formation heading it had not finished turning to.
            target.Health.TakeDamage(1e12f, null);
            Run(6f, dt);
            foreach (GroundUnit m in g.Members)
            {
                Assert.IsFalse(m.Mover.HasAimYaw, m.name);
                Assert.AreEqual(0f, Mathf.DeltaAngle(m.transform.eulerAngles.y, formationYaw), 1f, m.name + " faces the formation heading again");
                Assert.IsFalse(m.Mover.IsMoving, m.name + " settled");
            }
        }

        // ------------------------------------------------------------ menu

        [Test]
        public void Menu_Row5Card_ShowsTheSharedEight_PlusRangeSightSpeedReload()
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
                Assert.AreSame(d.artwork, c.preview);
                CollectionAssert.AreEqual(BaseMenuUnitProductionOption.CardStatLabels.Concat(BaseMenuUnitProductionOption.HeavyCardExtraLabels).ToArray(),
                    rows.Take(12).Select(r => r.Key).ToArray(), n + ": the shared eight, then range, sight, speed, reload");
                string Value(string key) => rows.Single(r => r.Key == key).Value;
                Assert.AreEqual(A(row.mp) + " / " + A(Bal(ResourceType.Military)), Value("MP"), n);
                Assert.AreEqual(A(row.iron) + " / " + A(Bal(ResourceType.Iron)), Value("Iron"), n);
                Assert.AreEqual(A(row.al) + " / " + A(Bal(ResourceType.Aluminium)), Value("Aluminium"), n);
                Assert.AreEqual(row.time, Value("Production time"), n);
                Assert.AreEqual(row.effective, Value("Effective against"), n);
                Assert.AreEqual($"{A((long)row.min)}–{A((long)row.max)}", Value("Damage"), n + ": firepower min–max");
                Assert.AreEqual(row.armour.ToString("0.##"), Value("Armour"), n);
                Assert.AreEqual(A(row.fuel) + " / " + A(Bal(ResourceType.Fuel)), Value("Fuel per piece"), n);
                Assert.AreEqual(row.range.ToString("0.#"), Value("Weapon range"), n);
                Assert.AreEqual(row.sight.ToString("0.#"), Value("Sight range"), n);
                Assert.AreEqual(row.speed.ToString("0.0#"), Value("Speed"), n);
                Assert.AreEqual(row.reload.ToString("0.##") + " s", Value("Reload"), n);
                StringAssert.DoesNotContain(BaseMenuUnitProductionOption.HoldsFireNote, c.description, n + ": it fires");
            }
        }

        // ------------------------------------------------------------ earlier rows preserved

        [Test]
        public void EarlierTroops_KeepFixedFirepower_TurretMount_AndExactShotDamage()
        {
            // The rows built before Row 5 (Light, Medium); Row 6 artillery is fixed-gun by design. The Row 4 Anti-Rail /
            // Anti-Boat specialists (2026-12-09, M40 fixed gun) are checked in RailNavalTroopsTests.
            foreach (UnitDefinition d in UnitCatalog.Load().units.Where(u => (u.menuCategory == BaseMenuCategory.Light || u.menuCategory == BaseMenuCategory.Medium) && !u.IsRailOrNavalSpecialist))
            {
                Assert.AreEqual(0f, d.firepowerMax, d.displayName + ": no firepower range");
                Assert.IsFalse(d.HasFirepowerRange, d.displayName);
                Assert.AreEqual(WeaponMount.RotatingTurret, d.weaponMount, d.displayName);
                Assert.IsFalse(d.prefab.GetComponent<TurretAimer>().IsFixedMount, d.displayName);
                Assert.AreEqual(d.FirepowerAgainst(UnitDomain.Ground), d.FirepowerMaxAgainst(UnitDomain.Ground), d.displayName);
            }

            // The 35(t) still deals exactly 450 per shot, every shot, at 3 s.
            GroundUnit pz = Spawn(def, BaseController.PlayerOwnerId, Far);
            GroundUnit target = Target(Far + new Vector3(0f, 0f, 5f));
            var applied = new List<float>();
            pz.Weapon.Fired += (w, v, a) => applied.Add(a);
            Run(10f, 0.01f);
            Assert.GreaterOrEqual(applied.Count, 3);
            foreach (float a in applied) Assert.AreEqual(450f, a, "unchanged fixed firepower");
            Assert.IsFalse(pz.Mover.HasAimYaw, "a turreted troop never asks the hull to aim");
        }
    }
}
