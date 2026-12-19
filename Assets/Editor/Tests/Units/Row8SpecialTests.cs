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
    /// Row 8 "Special" (user specification 2026-12-08): Conquest Truck, Ammunition Support Tank, Karl Ammunition Tank
    /// (support vehicles, NO combat functionality) and M3 Lee, Panzer IV, M4 Sherman, Comet (multipurpose tanks, equal
    /// damage against every valid target).
    ///   - exact specification values, the catalog, Row 8 Boxes 1-7, the imported models and prefabs, the Conquest Truck name;
    ///   - support vehicles never acquire, aim, fire, deal damage or take an attack order;
    ///   - Conquest Truck: captures undefended neutral / enemy bases through BaseController capture, never defended ones
    ///     (surviving Flak turrets or troops of the owner), whoever eliminated the defenders;
    ///   - Ammunition Support Tank: 40 supply loads, real transfers to near units that use ammunition, limits respected,
    ///     never to the Karl-Gerät; Karl Ammunition Tank: 4 Karl shells, only to the Karl-Gerät (details: Row8AmmunitionTests);
    ///   - multipurpose tanks: one fixed firepower against every target, the reload intervals, rotating turrets;
    ///   - production (exact charges and timers, cancel refunds), dedicated groups, the Group Limit, formation movement,
    ///     eligibility, the Row 8 card; earlier rows unchanged.
    /// Ground targets are TEST FIXTURES (copies of real definitions with huge armour and the weapon off).
    /// </summary>
    public class Row8SpecialTests : UnitTestFixture
    {
        private const string SupportDir = "Assets/Data/Units/WW2/Support Vehicles/";
        private const string TankDir = "Assets/Data/Units/WW2/Multipurpose Tanks/";
        private UnitDefinition truck, ammo, karlAmmo, lee, pz4, sherman, comet;

        private struct Row
        {
            public string name, time; public long iron, al, mp, fuel; public float seconds, firepower, armour, range, sight, speed, reload;
            public int group, ammunition; public string ammunitionUnit; public UnitSupportRole role;
        }

        /// <summary>The supplied table (user, 2026-12-08).</summary>
        private static readonly Row[] Table =
        {
            new Row { name = "Conquest Truck", iron = 150000, al = 100000, seconds = 90f, time = "1m 30s", mp = 10, firepower = 0f, armour = 100f, range = 0f,
                      sight = 7f, speed = 1.5f, fuel = 25, group = 1, role = UnitSupportRole.BaseConquest },
            new Row { name = "Ammunition Support Tank", iron = 950000, al = 450000, seconds = 420f, time = "7m", mp = 12, firepower = 0f, armour = 90f, range = 0f,
                      sight = 6f, speed = 2f, fuel = 45, group = 5, ammunition = 40, ammunitionUnit = "supply loads", role = UnitSupportRole.AmmunitionSupply },
            new Row { name = "Karl Ammunition Tank", iron = 1800000, al = 1000000, seconds = 600f, time = "10m", mp = 20, firepower = 0f, armour = 150f, range = 0f,
                      sight = 5f, speed = 1.5f, fuel = 75, group = 2, ammunition = 4, ammunitionUnit = "Karl shells", role = UnitSupportRole.KarlAmmunitionSupply },
            new Row { name = "M3 Lee", iron = 1500000, al = 550000, seconds = 300f, time = "5m", mp = 35, firepower = 550f, armour = 120f, range = 9f, sight = 10f,
                      speed = 1.5f, fuel = 45, reload = 2f, group = 12 },
            new Row { name = "Panzer IV", iron = 2200000, al = 850000, seconds = 420f, time = "7m", mp = 50, firepower = 750f, armour = 180f, range = 10f, sight = 11f,
                      speed = 2f, fuel = 55, reload = 2.5f, group = 10 },
            new Row { name = "M4 Sherman", iron = 2800000, al = 1100000, seconds = 540f, time = "9m", mp = 65, firepower = 950f, armour = 230f, range = 10f, sight = 11f,
                      speed = 1.5f, fuel = 60, reload = 2.5f, group = 8 },
            new Row { name = "Comet", iron = 4200000, al = 1700000, seconds = 780f, time = "13m", mp = 90, firepower = 1300f, armour = 310f, range = 12f, sight = 13f,
                      speed = 1f, fuel = 70, reload = 3f, group = 6 },
        };

        [SetUp]
        public void SetUpRow8()
        {
            truck = Load(SupportDir + "Conquest Truck.asset");
            ammo = Load(SupportDir + "Ammunition Support Tank.asset");
            karlAmmo = Load(SupportDir + "Karl Ammunition Tank.asset");
            lee = Load(TankDir + "M3 Lee.asset");
            pz4 = Load(TankDir + "Panzer IV.asset");
            sherman = Load(TankDir + "M4 Sherman.asset");
            comet = Load(TankDir + "Comet.asset");
            UnitAmmunition.Clear();
            UnitSelectionController.AutoInput = false;
            GroupMovement.Clear();
        }

        [TearDown]
        public void TearDownRow8()
        {
            GroupMovement.Clear();
            UnitAmmunition.Clear();
            UnitSelectionController.AutoInput = true;
            foreach (UnitSelectionController s in Object.FindObjectsByType<UnitSelectionController>(FindObjectsInactive.Include)) Object.DestroyImmediate(s.gameObject);
        }

        private static UnitDefinition Load(string path)
        {
            var d = AssetDatabase.LoadAssetAtPath<UnitDefinition>(path);
            Assert.IsNotNull(d, path);
            return d;
        }

        private UnitDefinition[] All => new[] { truck, ammo, karlAmmo, lee, pz4, sherman, comet };
        private UnitDefinition[] Support => new[] { truck, ammo, karlAmmo };
        private UnitDefinition[] Tanks => new[] { lee, pz4, sherman, comet };
        private UnitDefinition ByName(string n) => All.Single(d => d.displayName == n);
        private static Row RowOf(UnitDefinition d) => Table.Single(r => r.name == d.displayName);
        private static UnitDefinition Catalog(string unitId) => UnitCatalog.Load().units.Single(u => u.unitId == unitId);
        private static string A(long v) => ResourceHudFormat.Amount(v);
        private static float Damage(GroundUnit target) => target.Health.MaxHealth - target.Health.CurrentHealth;
        private static float Flat(Vector3 d) { d.y = 0f; return d.magnitude; }
        private static Vector3 Flat3(Vector3 v) { v.y = 0f; return v; }
        private static float YawOf(Vector3 v) => Mathf.Atan2(v.x, v.z) * Mathf.Rad2Deg;
        private static readonly Vector3 Far = new Vector3(8000f, 0f, 8000f);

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
        private GroundUnit Target(Vector3 position, UnitDefinition like = null, float armour = 1e6f, string owner = "ENEMY_GROUND")
        {
            UnitDefinition d = Object.Instantiate(like != null ? like : def);
            d.name = d.displayName = "Test Ground Target";
            d.armour = armour;
            created.Add(d);
            GroundUnit u = Spawn(d, owner, position);
            u.Weapon.enabled = false;
            return u;
        }

        private UnitSelectionController NewSelection()
        {
            var go = new GameObject("Test Unit Selection");
            created.Add(go);
            return go.AddComponent<UnitSelectionController>();
        }

        /// <summary>A point at <paramref name="extra"/> beyond the base's footprint edge plus the unit's footprint (south of the base).</summary>
        private static Vector3 AtBase(BaseController b, float extra)
        {
            Assert.IsTrue(SupportVehicleRules.TryGetFootprint(b, out Vector2 c, out float r));
            return new Vector3(c.x, 0f, c.y - (r + 0.34f + extra));
        }

        /// <summary>Eliminates every Flak turret of the base (through the existing BaseFlakDefence.Demolish).</summary>
        private static void EliminateTurrets(BaseController b)
        {
            BaseFlakDefence defence = BaseConstruction.GetDefence(b);
            Assert.IsNotNull(defence);
            for (int guard = 0; guard < 64 && defence.ConstructedCount > 0; guard++)
                Assert.IsTrue(defence.Demolish(defence.LatestConstructedSlot().SlotId));
            Assert.AreEqual(0, defence.ConstructedCount);
        }

        // ------------------------------------------------------------ catalog / models

        [Test]
        public void Catalog_Row8_SevenBoxesInOrder_ImportedModels()
        {
            UnitCatalog catalog = UnitCatalog.Load();
            Assert.IsTrue(catalog.Validate(out string error), error);
            List<UnitDefinition> row8 = catalog.units.Where(u => u.menuCategory == BaseMenuCategory.Special).OrderBy(u => u.menuBox).ToList();
            CollectionAssert.AreEqual(Table.Select(r => r.name).ToArray(), row8.Select(u => u.displayName).ToArray());
            CollectionAssert.AreEqual(new[] { 1, 2, 3, 4, 5, 6, 7 }, row8.Select(u => u.menuBox).ToArray());
            Assert.AreEqual(row8.Count, row8.Select(u => u.unitId).Distinct().Count(), "no duplicate definitions");
            var layout = new BaseMenuGridLayout();
            Vector3 pz = def.prefab.GetComponent<BoxCollider>().size;
            foreach (UnitDefinition u in row8)
            {
                string n = u.displayName;
                Assert.IsTrue(BaseMenuUnitProductionOption.ResolveCell(layout, u, out int r, out int col), n);
                Assert.AreEqual(BaseMenuCategory.Special, layout.rows[r].category, n + ": Row 8");
                Assert.AreEqual(7, r, n + ": the eighth row of the menu");
                Assert.AreEqual(layout.rows[r].firstSlotColumn + u.menuBox - 1, col, n);
                Assert.IsNotNull(u.artwork, n + " artwork");
                Assert.IsNotNull(u.prefab, n + " prefab");
                Assert.AreEqual(n, u.prefab.name, n + ": prefab named after the unit");
                StringAssert.EndsWith("/" + n + ".png", AssetDatabase.GetAssetPath(u.artwork), n);
                int tris = 0;
                foreach (MeshRenderer mr in u.prefab.GetComponentsInChildren<MeshRenderer>())
                {
                    Mesh mesh = mr.GetComponent<MeshFilter>().sharedMesh;
                    if (mr.name == "Turret Ring") continue;
                    tris += mesh.triangles.Length / 3;
                    Assert.IsNotNull(mr.sharedMaterial.GetTexture("_BaseMap"), n + ": base colour texture");
                    Assert.IsNotNull(mr.sharedMaterial.GetTexture("_BumpMap"), n + ": normal map");
                    Assert.IsNotNull(mr.sharedMaterial.GetTexture("_MetallicGlossMap"), n + ": metallic / smoothness map");
                    StringAssert.StartsWith("Assets/TripoModels/", AssetDatabase.GetAssetPath(mesh), n + ": the imported Tripo model");
                }

                Assert.Less(tris, 8000, n + ": no extra geometry (the single Tripo mesh, split)");
                BoxCollider box = u.prefab.GetComponent<BoxCollider>();
                Assert.AreEqual(0f, box.center.y - box.size.y * 0.5f, 1e-3f, n + ": stands on the ground");
                Assert.LessOrEqual(box.size.x, pz.x + 1e-4f, n + ": no wider than the 35(t) (formation pitch)");
                Assert.LessOrEqual(box.size.z, pz.z + 1e-4f, n + ": no longer than the 35(t)");
                foreach (System.Type t in new[] { typeof(GroundUnit), typeof(GroundMover), typeof(TurretAimer), typeof(UnitWeapon), typeof(UnitHealth), typeof(VehicleAnimator) })
                    Assert.IsNotNull(u.prefab.GetComponent(t), n + ": shared unit component " + t.Name);

                TurretAimer aimer = u.prefab.GetComponent<TurretAimer>();
                Transform hull = u.prefab.transform.Find("Model/Hull");
                Assert.IsNotNull(hull, n);
                if (u.IsSupportVehicle)
                {
                    Assert.IsNull(aimer.Turret, n + ": no turret");
                    Assert.IsNull(aimer.Gun, n + ": no gun");
                    Assert.IsNull(aimer.Muzzle, n + ": no muzzle");
                    Assert.IsNull(hull.Find("Turret Ring"), n + ": no turret ring");
                    Assert.IsNull(u.prefab.transform.Find("Model/Hull/Turret"), n);
                    Assert.IsNull(u.prefab.transform.Find("Model/Hull/Gun"), n);
                }
                else
                {
                    Assert.IsFalse(aimer.IsFixedMount, n + ": a rotating turret");
                    Assert.AreSame(hull, aimer.Turret.parent, n + ": the turret sits on the hull");
                    Assert.AreSame(aimer.Turret, aimer.Gun.parent, n + ": the gun is mounted in the turret");
                    Assert.AreSame(aimer.Gun, aimer.Muzzle.parent, n + ": the muzzle is the barrel tip");
                    Assert.Greater(aimer.Turret.GetComponent<MeshFilter>().sharedMesh.triangles.Length / 3, 300, n + ": turret geometry separated");
                    Assert.Greater(aimer.Gun.GetComponent<MeshFilter>().sharedMesh.triangles.Length, 0, n + ": gun geometry");
                    Assert.IsNotNull(hull.Find("Turret Ring"), n + ": deck under the turret");
                    Assert.Greater(aimer.Muzzle.position.z, aimer.Turret.position.z, n + ": the barrel points forward");
                }

                Assert.AreEqual(u != truck, u.prefab.GetComponent<VehicleAnimator>().IsTracked, n + (u == truck ? ": wheeled" : ": tracked"));
            }

            Assert.AreEqual(4, truck.prefab.GetComponent<VehicleAnimator>().WheelCount, "the Conquest Truck's four wheels spin");
        }

        [Test]
        public void ConquestTruck_IsTheNameEverywhere_NeverAPC()
        {
            foreach (UnitDefinition u in UnitCatalog.Load().units)
            {
                StringAssert.DoesNotContain("APC", u.displayName, u.unitId);
                StringAssert.DoesNotContain("APC", u.description, u.unitId);
            }

            Assert.AreEqual("Conquest Truck", truck.displayName);
            Assert.AreEqual("Conquest Truck", truck.name, "definition asset name");
            StringAssert.Contains("/Conquest Truck.prefab", AssetDatabase.GetAssetPath(truck.prefab));
            StringAssert.Contains("/Conquest Truck.png", AssetDatabase.GetAssetPath(truck.artwork));
            StringAssert.StartsWith("Assets/TripoModels/Conquest Truck/", AssetDatabase.GetAssetPath(truck.prefab.GetComponentInChildren<MeshFilter>().sharedMesh));
            BaseController b = NewBase("Tank");
            var rows = new List<KeyValuePair<string, string>>();
            BaseMenuInfoPanel.Content c = BaseMenuUnitProductionOption.BuildContent(truck, UnitProductionRules.Evaluate(b, truck, resources), resources, "Base", "B1", null, rows);
            Assert.AreEqual("CONQUEST TRUCK", c.title);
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
                Assert.AreEqual(UnitSpecField.None, d.unresolvedSpecs, n + ": every value supplied");
                Assert.AreEqual(row.iron, d.CostOf(ResourceType.Iron), n);
                Assert.AreEqual(row.al, d.CostOf(ResourceType.Aluminium), n);
                Assert.AreEqual(row.mp, d.CostOf(ResourceType.Military), n + " MP");
                Assert.AreEqual(row.fuel, d.CostOf(ResourceType.Fuel), n + " fuel per piece");
                Assert.AreEqual(4, d.costs.Count, n);
                Assert.AreEqual(row.seconds, d.productionSeconds, n);
                Assert.AreEqual(row.time, FlakBuildOptionConfig.FormatDuration(Mathf.RoundToInt(d.productionSeconds)), n);
                Assert.AreEqual(row.firepower, d.firepower, n + ": firepower");
                Assert.AreEqual(row.armour, d.armour, n);
                Assert.AreEqual(row.range, d.weaponRangeSC, n);
                Assert.AreEqual(row.sight, d.sightRangeSC, n);
                Assert.AreEqual(row.speed, d.speedSC, 1e-5f, n);
                Assert.AreEqual(row.reload, d.reloadSeconds, n);
                Assert.AreEqual(row.group, d.groupSize, n);
                Assert.IsTrue(d.FormsDedicatedGroups, n + ": its own groups");
                Assert.AreEqual(row.role, d.supportRole, n);
                Assert.AreEqual(row.ammunition, d.ammunitionCapacity, n + ": ammunition capacity");
                Assert.AreEqual(row.ammunitionUnit ?? string.Empty, d.ammunitionUnit, n);
                Assert.AreEqual(UnitDomain.Ground, d.domain, n);
                Assert.AreEqual(BaseMenuCategory.Special, d.menuCategory, n);
                Assert.IsTrue(d.CanBeProduced, n);
                Assert.AreEqual(0f, d.firepowerMax, n + ": no per-shot range");
                Assert.AreEqual(GroundTargetClass.None, d.effectiveAgainstClasses, n + ": no target-class effectiveness");
                Assert.AreEqual(0f, d.firepowerVsOther, n);
                CollectionAssert.AreEquivalent(TankModelBuilder.SpecialEligibleBaseTypes, UnitEligibilityTable.Current.Find(d).eligibleBaseTypes, n + ": eligibility");
                Assert.IsTrue(UnitTargetClasses.IsClassified(d.unitId), n + ": target class entry");
                if (row.role != UnitSupportRole.None)
                {
                    Assert.IsTrue(d.IsSupportVehicle, n);
                    Assert.AreEqual(UnitDomainMask.None, d.engages, n + ": no weapon");
                    Assert.AreEqual(0f, d.firepowerVsBase, n);
                    Assert.IsFalse(d.CanFire, n + ": cannot fire");
                    Assert.IsFalse(d.EngagesAnything, n);
                    Assert.AreEqual("WW2 · Ground Troops · Support Vehicles", d.CategoryPath, n);
                }
                else
                {
                    Assert.IsFalse(d.IsSupportVehicle, n);
                    Assert.AreEqual(UnitDomainMask.Ground, d.engages, n);
                    Assert.AreEqual(row.firepower, d.firepowerVsBase, n + ": firepower vs base = firepower vs ground");
                    Assert.AreEqual(WeaponMount.RotatingTurret, d.weaponMount, n);
                    Assert.IsTrue(d.CanFire, n);
                    Assert.AreEqual(TankModelBuilder.MultipurposeEffectiveText, d.EffectiveAgainstText, n);
                    Assert.AreEqual(GroundTargetClass.MediumTank, UnitTargetClasses.Of(d), n);
                    Assert.AreEqual("WW2 · Ground Troops · Multipurpose Tanks", d.CategoryPath, n);
                }
            }
        }

        // ------------------------------------------------------------ support vehicles: no combat

        [Test]
        public void SupportVehicles_NeverAcquireAimFireOrDamage_RefuseAttackOrders()
        {
            List<UnitDefinition> catalog = UnitCatalog.Load().units;
            foreach (UnitDefinition d in Support)
            {
                string n = d.displayName;
                foreach (UnitDefinition target in catalog)
                {
                    Assert.AreEqual(0f, d.FirepowerAgainstUnit(target), n + " vs " + target.displayName);
                    Assert.AreEqual(0f, d.FirepowerMaxAgainstUnit(target), n + " vs " + target.displayName);
                }

                for (int dom = 0; dom <= (int)UnitDomain.Aircraft; dom++) Assert.IsFalse(d.Engages((UnitDomain)dom), n + " engages " + (UnitDomain)dom);

                UnitRegistry.Clear();
                GroundUnit u = Spawn(d, BaseController.PlayerOwnerId, Far);
                GroundUnit close = Target(Far + new Vector3(0f, 0f, 1.5f), def, 1000f);
                GroundUnit side = Target(Far + new Vector3(2f, 0f, 0f), Catalog("kingtiger"), 1000f);
                int fired = 0;
                u.Weapon.Fired += (w, v, a) => fired++;
                Quaternion yaw = u.transform.rotation;
                Run(10f, 0.05f);
                Assert.IsNull(u.Weapon.Target, n + ": acquires no target");
                Assert.IsNull(u.Weapon.ForcedTarget, n);
                Assert.IsFalse(u.Turret.HasTarget, n + ": aims at nothing");
                Assert.AreEqual(0, u.Weapon.ShotsFired, n + ": never fires");
                Assert.AreEqual(0, fired, n);
                Assert.AreEqual(0f, Damage(close), n + ": deals no damage");
                Assert.AreEqual(0f, Damage(side), n);
                Assert.IsFalse(u.CommandAttack(close), n + ": refuses an attack order");
                Assert.IsNull(u.Weapon.ForcedTarget, n);
                Assert.AreEqual(yaw, u.transform.rotation, n + ": never turns to aim");
                Assert.IsFalse(u.Mover.IsMoving, n + ": never chases");
                Assert.IsTrue(u.IsAlive, n);
            }
        }

        [Test]
        public void SupportVehicles_AreValidTargets_TheirArmourIsTheirHitPoints()
        {
            foreach (UnitDefinition d in Support)
            {
                UnitRegistry.Clear();
                GroundUnit u = Spawn(d, BaseController.PlayerOwnerId, Far);
                GroundUnit enemy = Spawn(lee, "ENEMY_GROUND", Far + new Vector3(0f, 0f, 5f));
                Assert.AreEqual(d.armour, u.Health.MaxHealth, d.displayName);
                float hp = u.Health.CurrentHealth;
                Run(10f, 0.05f);
                Assert.Greater(enemy.Weapon.ShotsFired, 0, d.displayName + ": enemies fire at it");
                // Armour = hit points: one 550 shot destroys any of the three (armour 90-150).
                Assert.AreEqual(0f, u.Health.CurrentHealth, d.displayName + ": destroyed by the hits (armour " + hp + ")");
                Assert.IsFalse(u.IsAlive, d.displayName);
                Object.DestroyImmediate(enemy.gameObject);
            }
        }

        [Test]
        public void SupportVehicles_CannotDamageBuildingsOrBases()
        {
            BaseController b = NewBase("Tank");
            b.SetOwner("ENEMY_GROUND");
            int turrets = SupportVehicleRules.SurvivingTurrets(b);
            float health = b.CurrentHealth;
            foreach (UnitDefinition d in Support) Spawn(d, BaseController.PlayerOwnerId, AtBase(b, 0.3f + 0.7f * System.Array.IndexOf(Support, d)));
            Run(20f, 0.05f);
            Assert.AreEqual(turrets, SupportVehicleRules.SurvivingTurrets(b), "no building destroyed");
            Assert.AreEqual(health, b.CurrentHealth, "no base damage");
            Assert.AreEqual("ENEMY_GROUND", b.OwnerId, "a defended base is not captured");
        }

        // ------------------------------------------------------------ Conquest Truck

        // 2026-12-12 correction: capture is a COMMAND (select the APC, click the base): the truck drives to the entrance,
        // enters, waits 1-1.5 s and disappears; the base becomes the player's. Parking next to a base no longer captures
        // it. These tests keep the old eligibility checks (turrets, troops, ownership) on the new command path.

        /// <summary>Orders the capture and runs until it ends (or the limit). True when the base became the player's.</summary>
        private static bool CaptureByCommand(GroundUnit t, BaseController b, float limitSeconds = 120f)
        {
            Assert.AreEqual(CaptureOrderResult.Accepted, ConquestCapture.Order(t, b, false), "capture order accepted");
            for (float s = 0f; s < limitSeconds && !b.IsPlayerOwned && ConquestCapture.Of(t) != null; s += 0.05f) Run(0.05f, 0.05f);
            return b.IsPlayerOwned;
        }

        [Test]
        public void ConquestTruck_CapturesAnUndefendedNeutralBase()
        {
            ConquestCapture.Clear();
            BaseController b = NewBase("Tank");
            b.SetOwner(BaseController.NeutralOwnerId);
            EliminateTurrets(b);
            GroundUnit t = Spawn(truck, BaseController.PlayerOwnerId, AtBase(b, 0.3f));
            Assert.AreEqual(BaseCaptureResult.Capturable, SupportVehicleRules.EvaluateCapture(t, b));
            Run(5f, 0.05f);
            Assert.AreEqual(BaseController.NeutralOwnerId, b.OwnerId, "parking at the base no longer captures it (2026-12-12)");
            int captured = 0;
            System.Action<GroundUnit, BaseController> h = (u, c) => { if (u == t && c == b) captured++; };
            SupportVehicleSystem.BaseCaptured += h;
            try { Assert.IsTrue(CaptureByCommand(t, b), "captured by the command"); }
            finally { SupportVehicleSystem.BaseCaptured -= h; }
            Assert.AreEqual(BaseController.PlayerOwnerId, b.OwnerId, "captured through the existing ownership system");
            Assert.AreEqual(1, captured);
            Assert.AreEqual(0f, b.CaptureProgress, "the capture progress was consumed by the existing capture system");
            Assert.IsFalse(t.IsAlive && t.gameObject.activeSelf, "the truck is used up: it disappears (2026-12-12)");
            Assert.AreEqual(2, BaseConstruction.GetDefence(b).ConstructedCount, "the captured base starts with its two L1 Flaks");
        }

        [Test]
        public void ConquestTruck_CapturesAnUndefendedEnemyBase_RaisesOwnerChanged()
        {
            ConquestCapture.Clear();
            BaseController b = NewBase("Tank");
            b.SetOwner("ENEMY_GROUND");
            EliminateTurrets(b);
            string from = null, to = null;
            System.Action<BaseController, string, string> h = (c, f, n) => { if (c == b && n == BaseController.PlayerOwnerId) { from = f; to = n; } };
            BaseController.OwnerChanged += h;
            try { Assert.IsTrue(CaptureByCommand(Spawn(truck, BaseController.PlayerOwnerId, AtBase(b, 0.5f)), b)); }
            finally { BaseController.OwnerChanged -= h; }

            Assert.AreEqual(BaseController.PlayerOwnerId, b.OwnerId);
            Assert.AreEqual("ENEMY_GROUND", from);
            Assert.AreEqual(BaseController.PlayerOwnerId, to);
        }

        [Test]
        public void ConquestTruck_CannotCaptureABaseWithSurvivingTurrets()
        {
            ConquestCapture.Clear();
            BaseController b = NewBase("Tank");
            b.SetOwner("ENEMY_GROUND");
            Assume.That(SupportVehicleRules.SurvivingTurrets(b), Is.GreaterThan(0), "a new base has its starting Flaks");
            GroundUnit t = Spawn(truck, BaseController.PlayerOwnerId, AtBase(b, 0.3f));
            Assert.AreEqual(BaseCaptureResult.DefendedByTurrets, SupportVehicleRules.EvaluateCapture(t, b));
            Assert.AreEqual(CaptureOrderResult.NotNeutral, ConquestCapture.Order(t, b, false), "defended: refused");
            Run(30f, 0.25f);
            Assert.AreEqual("ENEMY_GROUND", b.OwnerId, "defended: not captured");
            // A single surviving turret still defends it.
            BaseFlakDefence defence = BaseConstruction.GetDefence(b);
            while (defence.ConstructedCount > 1) defence.Demolish(defence.LatestConstructedSlot().SlotId);
            Assert.AreEqual(CaptureOrderResult.NotNeutral, ConquestCapture.Order(t, b, false), "one surviving turret defends the base");
            Run(5f, 0.25f);
            Assert.AreEqual("ENEMY_GROUND", b.OwnerId, "one surviving turret defends the base");
            defence.Demolish(defence.LatestConstructedSlot().SlotId);
            Assert.IsTrue(CaptureByCommand(t, b), "captured once the last defender is gone");
        }

        [Test]
        public void ConquestTruck_DefendingTroopsBlockCapture_WhoeverEliminatesThem()
        {
            foreach (string eliminator in new[] { BaseController.PlayerOwnerId, "THIRD_PLAYER" })
            {
                UnitRegistry.Clear();
                ConquestCapture.Clear();
                BaseController b = NewBase("Tank");
                b.SetOwner("ENEMY_GROUND");
                EliminateTurrets(b);
                GroundUnit defender = Target(AtBase(b, 0.2f) + new Vector3(1f, 0f, 0f), def, 100f, "ENEMY_GROUND");
                GroundUnit t = Spawn(truck, BaseController.PlayerOwnerId, AtBase(b, 0.3f));
                Assert.AreEqual(BaseCaptureResult.DefendedByTroops, SupportVehicleRules.EvaluateCapture(t, b), eliminator);
                Assert.AreEqual(CaptureOrderResult.NotNeutral, ConquestCapture.Order(t, b, false), eliminator + ": defended by troops");
                Run(5f, 0.25f);
                Assert.AreEqual("ENEMY_GROUND", b.OwnerId, eliminator + ": defended by troops");
                GroundUnit killer = Spawn(def, eliminator, Far + new Vector3(50f, 0f, 0f));
                killer.Weapon.enabled = false;
                defender.Health.TakeDamage(1e9f, killer);
                Assert.IsFalse(defender.IsAlive);
                Assert.IsTrue(CaptureByCommand(t, b), eliminator + " eliminated the defenders: the truck captures");
            }
        }

        [Test]
        public void ConquestTruck_OnlyAtTheBase_NotOwnedHomeOrAlliedBases_NotWhileDeploying()
        {
            ConquestCapture.Clear();
            BaseController b = NewBase("Tank");
            b.SetOwner(BaseController.NeutralOwnerId);
            EliminateTurrets(b);
            GroundUnit t = Spawn(truck, BaseController.PlayerOwnerId, AtBase(b, 1.6f));
            Assert.AreEqual(BaseCaptureResult.OutOfReach, SupportVehicleRules.EvaluateCapture(t, b));
            Run(5f, 0.25f);
            Assert.AreEqual(BaseController.NeutralOwnerId, b.OwnerId, "no order: no capture");
            Assert.IsTrue(CaptureByCommand(t, b), "ordered: it drives in and captures");
            Assert.AreEqual(CaptureOrderResult.AlreadyOwned, ConquestCapture.Validate(Spawn(truck, BaseController.PlayerOwnerId, Far), b, out _), "own base");

            Assert.AreEqual(BaseCaptureResult.NotAConquestVehicle, SupportVehicleRules.EvaluateCapture(Spawn(lee, BaseController.PlayerOwnerId, Far), b), "only the Conquest Truck captures");
            GroundUnit enemyTruck = Spawn(truck, "ENEMY_GROUND", AtBase(b, 0.3f));
            Assert.AreEqual(BaseCaptureResult.OwnerCannotCapture, SupportVehicleRules.EvaluateCapture(enemyTruck, b),
                "the existing capture system assigns bases to the player only");
            Assert.AreEqual(CaptureOrderResult.NotAnApc, ConquestCapture.Validate(enemyTruck, b, out _), "the player commands only the player's APC");
            Run(1f, 0.05f);
            Assert.AreEqual(BaseController.PlayerOwnerId, b.OwnerId);
            Assert.AreEqual(BaseCaptureResult.NoBase, SupportVehicleRules.EvaluateCapture(enemyTruck, null));

            // While leaving its base the truck is not ready: it cannot be ordered to capture.
            BaseController n2 = NewBase("Tank");
            n2.SetOwner(BaseController.NeutralOwnerId);
            EliminateTurrets(n2);
            GroundUnit deploying = Spawn(truck, BaseController.PlayerOwnerId, AtBase(n2, 0.3f));
            deploying.BeginDeployment(b, -1, new List<Vector3> { AtBase(n2, 0.3f) + new Vector3(0f, 0f, -40f) }, 0f);
            Assert.AreEqual(BaseCaptureResult.VehicleNotReady, SupportVehicleRules.EvaluateCapture(deploying, n2));
            Assert.AreEqual(CaptureOrderResult.NotAnApc, ConquestCapture.Validate(deploying, n2, out _), "not selectable while deploying");
        }

        // ------------------------------------------------------------ ammunition (transfer and refill: Row8AmmunitionTests)

        [Test]
        public void ArtilleryAmmunition_EveryShotSpendsOneRound()
        {
            // Fix 9 (2026-12-19) wired the deferred consumption: one round per shot (details: GroupAmmunitionTests).
            GroundUnit karl = Spawn(Catalog("karlgeraet"), BaseController.PlayerOwnerId, Far);
            GroundUnit target = Target(Far + new Vector3(0f, 0f, 6f));
            Run(80f, 0.05f);
            Assert.Greater(karl.Weapon.ShotsFired, 1, "the Karl-Gerät fires on its reload as before");
            Assert.AreEqual(4 - karl.Weapon.ShotsFired, UnitAmmunition.Get(karl), "one shell per shot, no carrier near");
            Assert.Greater(Damage(target), 0f);
        }

        // ------------------------------------------------------------ multipurpose tanks

        [Test]
        public void MultipurposeTanks_IdenticalDamageAgainstEveryTarget_NoMultipliers()
        {
            List<UnitDefinition> catalog = UnitCatalog.Load().units;
            foreach (UnitDefinition d in Tanks)
            {
                Row row = RowOf(d);
                Assert.IsFalse(d.HasTargetEffectiveness, d.displayName);
                Assert.IsFalse(d.HasFirepowerRange, d.displayName);
                foreach (UnitDefinition target in catalog.Where(t => t.domain == UnitDomain.Ground))
                {
                    Assert.AreEqual(row.firepower, d.FirepowerAgainstUnit(target), $"{d.displayName} vs {target.displayName}");
                    Assert.AreEqual(row.firepower, d.FirepowerMaxAgainstUnit(target), $"{d.displayName} vs {target.displayName}: fixed");
                    Assert.IsFalse(d.IsEffectiveAgainst(target), $"{d.displayName}: no specialised effectiveness");
                }

                Assert.AreEqual(row.firepower, d.FirepowerAgainstUnit(null), d.displayName + ": unclassified target");
                Assert.AreEqual(row.firepower, d.firepowerVsBase, d.displayName + ": same against bases");
                Assert.IsTrue(d.TryGetDamageBounds(out float upper, out float lower));
                Assert.AreEqual(row.firepower, upper, d.displayName);
                Assert.AreEqual(row.firepower, lower, d.displayName + ": no lower 'other' value");
                Assert.AreEqual(0f, d.FirepowerAgainst(UnitDomain.Helicopter), d.displayName + ": ground weapon");
                Assert.AreEqual(0f, d.FirepowerAgainst(UnitDomain.Aircraft), d.displayName);
            }
        }

        [Test]
        public void MultipurposeTanks_Damage_FixedPerShot_SameOnLightHeavyAndArmoured_ExactReloads()
        {
            const float dt = 0.02f;
            UnitDefinition[] targets = { Catalog("pzkpfw35t"), Catalog("kingtiger"), Catalog("maus"), Catalog("katyusha"), Catalog("jagdtiger") };
            foreach (UnitDefinition d in Tanks)
            {
                Row row = RowOf(d);
                foreach (UnitDefinition like in targets)
                {
                    UnitRegistry.Clear();
                    GroundUnit gun = Spawn(d, BaseController.PlayerOwnerId, Far);
                    GroundUnit target = Target(Far + new Vector3(0f, 0f, 6f), like);
                    var times = new List<float>();
                    var applied = new List<float>();
                    gun.Weapon.Fired += (w, v, a) => applied.Add(a);
                    float t = 0f, duration = row.reload * 3f + 0.5f;
                    while (t < duration)
                    {
                        UnitSystemDriver.Tick(dt);
                        t += dt;
                        if (gun.Weapon.FiredThisStep) times.Add(t);
                    }

                    string n = $"{d.displayName} vs {like.displayName}";
                    Assert.AreEqual(4, times.Count, n + ": a shot at once, then one per reload");
                    foreach (float a in applied) Assert.AreEqual(row.firepower, a, 1e-3f, n + ": exact firepower per shot");
                    for (int i = 1; i < times.Count; i++) Assert.AreEqual(row.reload, times[i] - times[i - 1], dt + 1e-3f, n + ": reload interval");
                    Object.DestroyImmediate(gun.gameObject);
                    Object.DestroyImmediate(target.gameObject);
                }
            }
        }

        [Test]
        public void MultipurposeTanks_TurretTraverses_HullUntouched_FiresFromTheMuzzleWhenAimed()
        {
            const float dt = 0.02f;
            foreach (UnitDefinition d in Tanks)
            {
                UnitRegistry.Clear();
                GroundUnit gun = Spawn(d, BaseController.PlayerOwnerId, Far);
                Quaternion hull = gun.transform.rotation;
                TurretAimer aimer = gun.Turret;
                Vector3 offset = new Vector3(6f, 0f, -1f);
                GroundUnit target = Target(Far + offset);
                float prev = aimer.LocalYaw, maxStep = 0f;
                int shots = 0, offMuzzle = 0, unaligned = 0;
                string n = d.displayName;
                gun.Weapon.ShotLaunched += (w, p) =>
                {
                    GroundUnit v = p.TargetUnit; // Combat Visuals Stage 2: checked when the shot LEAVES the barrel (Fired now reports the landing).
                    shots++;
                    if (Vector3.Distance(w.LastShotOrigin, aimer.Muzzle.position) > 1e-5f) offMuzzle++;
                    if (Vector3.Angle(w.LastShotDirection, Flat3(v.AimPoint - w.LastShotOrigin)) > d.aimToleranceDegrees + 0.5f) unaligned++;
                };
                for (float t = 0f; t < 8f; t += dt)
                {
                    UnitSystemDriver.Tick(dt);
                    maxStep = Mathf.Max(maxStep, Mathf.Abs(Mathf.DeltaAngle(prev, aimer.LocalYaw)));
                    prev = aimer.LocalYaw;
                }

                Assert.Greater(shots, 0, n + ": fired");
                Assert.AreEqual(0, offMuzzle, n + ": every shot leaves the muzzle");
                Assert.AreEqual(0, unaligned, n + ": fires only when the turret is aimed");
                Assert.AreEqual(YawOf(offset), aimer.LocalYaw, d.aimToleranceDegrees, n + ": turret on the target");
                Assert.LessOrEqual(maxStep, d.turretTurnDegreesPerSecond * dt + 0.01f, n + ": smooth, rate-limited traverse");
                Assert.AreEqual(60f, d.turretTurnDegreesPerSecond, n + ": the definition default traverse (no Row 8 rate was supplied)");
                Assert.AreEqual(hull, gun.transform.rotation, n + ": the hull never turns to aim");
                Assert.IsFalse(gun.Mover.HasAimYaw, n);
                Object.DestroyImmediate(gun.gameObject);
            }
        }

        [Test]
        public void MultipurposeTanks_AcquireWithinSight_FireOnlyWithinWeaponRange()
        {
            foreach (UnitDefinition d in Tanks)
            {
                UnitRegistry.Clear();
                string n = d.displayName;
                GroundUnit gun = Spawn(d, BaseController.PlayerOwnerId, Far);
                GroundUnit far = Target(Far + new Vector3(0f, 0f, d.sightRangeSC + 1f));
                Run(2f, 0.05f);
                Assert.IsNull(gun.Weapon.Target, n + ": not acquired beyond its sight");
                Object.DestroyImmediate(far.gameObject);
                GroundUnit seen = Target(Far + new Vector3(0f, 0f, (d.sightRangeSC + d.weaponRangeSC) * 0.5f));
                Run(3f, 0.05f);
                Assert.IsNull(gun.Weapon.Target, n + ": seen, but not acquired beyond its firing range (Fix 8)");
                Assert.AreEqual(0, gun.Weapon.ShotsFired, n + ": holds fire beyond its weapon range");
                Assert.IsTrue(gun.CommandAttack(seen), n + ": attack order");
                Run(20f, 0.05f);
                Assert.Greater(gun.Weapon.ShotsFired, 0, n + ": fired once in range");
                Assert.LessOrEqual(Flat(seen.transform.position - gun.transform.position), d.weaponRangeSC + 0.05f, n);
                Object.DestroyImmediate(gun.gameObject);
                Object.DestroyImmediate(seen.gameObject);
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
                Assert.AreEqual(d.SpeedUnity, u.Mover.Speed, 1e-5f, row.name + ": its speed");
            }
        }

        [Test]
        public void Production_Cancel_90PercentMaterials_100PercentMilitary()
        {
            BaseController b = NewBase("Tank");
            GrantFor(comet, 1);
            GrantFor(truck, 2);
            Assert.AreEqual(ProductionQueueResult.Accepted, ProductionQueueManager.AddTroopOrder(b, comet, 1).result);
            // The Conquest Truck (the APC) never uses the shared queue (2026-12-12): it is produced directly on the line.
            Assert.AreEqual(ProductionQueueResult.ExcludedFromQueue, ProductionQueueManager.AddTroopOrder(b, truck, 2).result);
            Assert.AreEqual(UnitProductionResult.Started, UnitProductionRules.TryStart(b, truck));
            BaseProductionQueue q = ProductionQueueManager.GetQueue(b);
            long iron = Bal(ResourceType.Iron), al = Bal(ResourceType.Aluminium), mil = Bal(ResourceType.Military);
            Assert.AreEqual(ProductionQueueResult.Removed, ProductionQueueManager.CancelActive(b, q.ActiveCancelToken).result);
            Assert.AreEqual(iron + 4200000L * 9 / 10, Bal(ResourceType.Iron), "90% of the Iron");
            Assert.AreEqual(al + 1700000L * 9 / 10, Bal(ResourceType.Aluminium), "90% of the Aluminium");
            Assert.AreEqual(mil + 90, Bal(ResourceType.Military), "Military released in full");
            Assert.IsFalse(q.HasActive, "nothing else was in the shared queue");
            Assert.AreSame(truck, UnitProductionRules.GetQueue(b).Current.Definition, "the directly produced truck is next on the line");
            Assert.AreEqual(90.0, UnitProductionRules.GetQueue(b).CurrentRemainingSeconds, 1e-6, "Conquest Truck: 90 seconds");
        }

        [Test]
        public void Queue_Unlimited_ResourcesAreTheOnlyLimit()
        {
            BaseController b = NewBase("Tank");
            GrantFor(truck, 30);
            Queue(b, truck, 30);
            Assert.AreEqual(30, UnitProductionRules.GetQueue(b).Count);
            Assert.AreEqual(30 * 90.0, UnitProductionRules.GetQueue(b).QueueRemainingSeconds, 1e-6);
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
        public void GroupLimit_NineConquestTruckGroups_TheNextOrderWaitsForCapacity()
        {
            Assert.AreEqual(9, TroopGroups.GroupLimitOverride, "Home Base Group Limit (unchanged)");
            BaseController b = NewBase("Tank");
            GrantFor(truck, 10);
            Queue(b, truck, 10);
            BaseUnitProduction line = UnitProductionRules.GetQueue(b);
            Assert.AreEqual(9, Produce(line), "nine groups of one");
            Assert.AreEqual(9, TroopGroups.Groups.Count(g => g.Kind == truck));
            Assert.AreEqual(1, line.Count, "the 10th order is still queued");
            Assert.AreEqual(BaseUnitProduction.ProductionState.WaitingForCapacity, line.State, "paused for the Group Limit, not refused");
        }

        [Test]
        public void Formation_EachGroupMarchesAsOne_AtItsSlowestPace_SupportGroupsIncluded()
        {
            BaseController b = NewBase("Tank");
            GrantFor(comet, 6);
            GrantFor(ammo, 5);
            Queue(b, comet, 6);
            Queue(b, ammo, 5);
            Assert.AreEqual(11, Produce(UnitProductionRules.GetQueue(b)));
            Run(40f);
            TroopGroups.Group cg = TroopGroups.Groups.Single(x => x.Kind == comet);
            TroopGroups.Group ag = TroopGroups.Groups.Single(x => x.Kind == ammo);
            UnitSelectionController s = NewSelection();
            s.SelectGroup(cg);
            s.SelectGroup(ag, true);
            Vector3 destination = b.transform.position + new Vector3(0f, 0f, -25f);
            Assert.IsTrue(s.CommandMove(destination));
            GroupMovement.Formation fc = GroupMovement.FormationOf(cg.Members[0]);
            GroupMovement.Formation fa = GroupMovement.FormationOf(ag.Members[0]);
            Assert.IsNotNull(fc);
            Assert.IsNotNull(fa);
            Assert.IsTrue(cg.Members.All(m => GroupMovement.FormationOf(m) == fc), "every Comet in one formation");
            Assert.IsTrue(ag.Members.All(m => GroupMovement.FormationOf(m) == fa), "every support tank in one formation");
            Assert.AreEqual(1f * GroupMovement.CruiseFactor, fc.CruiseSpeed, 1e-4f, "Comet pace");
            Assert.AreEqual(2f * GroupMovement.CruiseFactor, fa.CruiseSpeed, 1e-4f, "support tank pace");
            for (int i = 0; i < 2400 && (GroupMovement.FormationOf(cg.Members[0]) != null || GroupMovement.FormationOf(ag.Members[0]) != null); i++) Run(0.25f);
            Assert.IsNull(GroupMovement.FormationOf(cg.Members[0]), "Comets arrived");
            Assert.IsNull(GroupMovement.FormationOf(ag.Members[0]), "support tanks arrived");
            var points = cg.Members.Concat(ag.Members).Select(m => m.transform.position).ToList();
            foreach (Vector3 p in points) Assert.Less(Flat(p - destination), 9f);
            // 2026-12-10 compact spacing: each vehicle within GroundMover's 0.06 arrival tolerance of its slot, slots PitchFor apart.
            Assert.IsTrue(NoneCloser(points, GroupFormation.PitchFor(cg.Members.Concat(ag.Members).ToList()) - 0.13f, out string detail), "formation spacing kept: " + detail);
            foreach (GroundUnit m in ag.Members) Assert.AreEqual(0, m.Weapon.ShotsFired);
        }

        [Test]
        public void AttackOrderOnAMixedSelection_TanksAttack_SupportVehiclesDoNot()
        {
            UnitRegistry.Clear();
            GroundUnit m3 = Spawn(lee, BaseController.PlayerOwnerId, Far);
            GroundUnit sup = Spawn(ammo, BaseController.PlayerOwnerId, Far + new Vector3(1f, 0f, 0f));
            GroundUnit con = Spawn(truck, BaseController.PlayerOwnerId, Far + new Vector3(-1f, 0f, 0f));
            GroundUnit enemy = Target(Far + new Vector3(0f, 0f, 20f));
            Assert.IsTrue(m3.CommandAttack(enemy), "the tank takes the attack order");
            Assert.IsFalse(sup.CommandAttack(enemy), "the support tank does not");
            Assert.IsFalse(con.CommandAttack(enemy), "the Conquest Truck does not");
            Vector3 supAt = sup.transform.position, conAt = con.transform.position;
            Run(15f, 0.05f);
            Assert.Greater(m3.Weapon.ShotsFired, 0, "the tank closed and fired");
            Assert.AreEqual(supAt, sup.transform.position, "the support tank was not drawn into the attack");
            Assert.AreEqual(conAt, con.transform.position, "nor the truck");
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
        public void Menu_Row8Cards_SupportFunctions_CombatStats()
        {
            BaseController b = NewBase("Tank");
            var rows = new List<KeyValuePair<string, string>>();
            foreach (UnitDefinition d in All)
            {
                Row row = RowOf(d);
                UnitProductionQuote q = UnitProductionRules.Evaluate(b, d, resources);
                BaseMenuInfoPanel.Content c = BaseMenuUnitProductionOption.BuildContent(d, q, resources, "Base", "B1", null, rows);
                string n = d.displayName;
                string Value(string key) => rows.Single(r => r.Key == key).Value;
                Assert.AreSame(d.artwork, c.preview, n);
                Assert.AreEqual(A(row.mp) + " / " + A(Bal(ResourceType.Military)), Value("MP"), n);
                Assert.AreEqual(A(row.iron) + " / " + A(Bal(ResourceType.Iron)), Value("Iron"), n);
                Assert.AreEqual(A(row.al) + " / " + A(Bal(ResourceType.Aluminium)), Value("Aluminium"), n);
                Assert.AreEqual(row.time, Value("Production time"), n);
                Assert.AreEqual(row.armour.ToString("0.##"), Value("Armour"), n);
                Assert.AreEqual(A(row.fuel) + " / " + A(Bal(ResourceType.Fuel)), Value("Fuel per piece"), n);
                Assert.AreEqual(row.sight.ToString("0.#"), Value("Sight range"), n);
                Assert.AreEqual(row.speed.ToString("0.0#"), Value("Speed"), n);
                Assert.AreEqual(row.group.ToString(), Value(BaseMenuUnitProductionOption.PiecesPerGroupLabel), n);
                StringAssert.DoesNotContain(BaseMenuUnitProductionOption.HoldsFireNote, c.description, n);
                Assert.LessOrEqual(rows.Count(r => r.Key != "Availability"), 13, n + ": no taller than the Row 6 card");
                if (d.IsSupportVehicle)
                {
                    Assert.IsFalse(rows.Any(r => r.Key == "Effective against"), n + ": no combat effectiveness text");
                    Assert.AreEqual(d.effectiveAgainst, Value(BaseMenuUnitProductionOption.FunctionLabel), n + ": its dedicated function");
                    Assert.AreEqual(BaseMenuUnitProductionOption.NoWeaponDamageText, Value("Damage"), n);
                    Assert.AreEqual(BaseMenuUnitProductionOption.NoWeaponRangeText, Value("Weapon range"), n);
                    Assert.IsFalse(rows.Any(r => r.Key == "Reload"), n + ": no reload (not applicable)");
                    // The note is shown unless a blocking status (storage too small, not owned, ...) takes its place (existing rule).
                    if (q.status == UnitProductionResult.Available || q.status == UnitProductionResult.InsufficientResources)
                        StringAssert.Contains(BaseMenuUnitProductionOption.SupportVehicleNote, c.description, n);
                    else StringAssert.Contains(BaseMenuUnitProductionOption.StatusText(q), c.description, n);
                    if (row.ammunition > 0) Assert.AreEqual($"{row.ammunition} {row.ammunitionUnit}", Value(BaseMenuUnitProductionOption.AmmunitionLabel), n);
                    else Assert.IsFalse(rows.Any(r => r.Key == BaseMenuUnitProductionOption.AmmunitionLabel), n + ": carries no ammunition");
                }
                else
                {
                    Assert.AreEqual(TankModelBuilder.MultipurposeEffectiveText, Value("Effective against"), n);
                    Assert.AreEqual($"Ground {A((long)row.firepower)} · Base {A((long)row.firepower)}", Value("Damage"), n + ": the same against ground and base");
                    Assert.AreEqual(Mathf.Min(row.range, UnitCombatRules.NormalFiringRangeLimitSC).ToString("0.#"), Value("Weapon range"), n + ": the range it really fires at (Fix 8)");
                    Assert.AreEqual(row.reload.ToString("0.##") + " s", Value("Reload"), n);
                    Assert.IsFalse(rows.Any(r => r.Key == BaseMenuUnitProductionOption.FunctionLabel), n);
                    Assert.IsFalse(rows.Any(r => r.Key == BaseMenuUnitProductionOption.AmmunitionLabel), n);
                }
            }

            StringAssert.Contains("undefended", truck.effectiveAgainst);
            StringAssert.Contains("Karl-Gerät only", karlAmmo.effectiveAgainst);
        }

        // ------------------------------------------------------------ earlier rows preserved

        [Test]
        public void EarlierRows_Unchanged_NoSupportRole_SameCards()
        {
            BaseController b = NewBase("Tank");
            var rows = new List<KeyValuePair<string, string>>();
            List<UnitDefinition> catalog = UnitCatalog.Load().units;
            Assert.AreEqual(33, catalog.Count, "22 earlier troops + 7 Row 8 + 4 Row 4 Anti-Rail / Anti-Boat (2026-12-09; no duplicates)");
            Assert.AreEqual(catalog.Count, catalog.Select(u => u.unitId).Distinct().Count());
            // The Row 4 Anti-Rail / Anti-Boat vehicles have their own full card (RailNavalTroopsTests).
            foreach (UnitDefinition d in catalog.Where(u => u.menuCategory != BaseMenuCategory.Special && !u.IsRailOrNavalSpecialist))
            {
                string n = d.displayName;
                Assert.AreEqual(UnitSupportRole.None, d.supportRole, n);
                Assert.IsTrue(d.Validate(out string error), n + ": " + error);
                Assert.IsTrue(d.EngagesAnything, n + ": still armed");
                BaseMenuUnitProductionOption.BuildContent(d, UnitProductionRules.Evaluate(b, d, resources), resources, "Base", "B1", null, rows);
                Assert.IsFalse(rows.Any(r => r.Key == BaseMenuUnitProductionOption.FunctionLabel || r.Key == BaseMenuUnitProductionOption.PiecesPerGroupLabel), n + ": card unchanged");
                Assert.AreNotEqual(BaseMenuUnitProductionOption.NoWeaponDamageText, rows.Single(r => r.Key == "Damage").Value, n);
            }

            // Spot checks of earlier statistics.
            Assert.AreEqual(450f, def.firepower);
            Assert.AreEqual(4, Catalog("karlgeraet").ammunitionCapacity);
            Assert.AreEqual(20, Catalog("katyusha").ammunitionCapacity);
            Assert.AreEqual(40, Catalog("gpf194").ammunitionCapacity);
            Assert.AreEqual(2800f, Catalog("jagdtiger").firepower);
            Assert.AreEqual(1050f, Catalog("jagdtiger").FirepowerAgainstUnit(lee), "Row 7 split still applies: a Row 8 medium tank is 'other' for the Jagdtiger");
            Assert.AreEqual(750f, Catalog("m18hellcat").FirepowerAgainstUnit(lee), "and 'effective' for the M18 Hellcat");
        }
    }
}
