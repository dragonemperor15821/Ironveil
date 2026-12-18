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
    /// Row 4 "Medium" Anti-Rail / Anti-Boat vehicles (user specification 2026-12-09): Sd.Kfz. 234/4 PaKwagen and Panzerwerfer
    /// 42 (Anti-Rail: trains ONLY), LVT(A)-4 Amphibious Assault Vehicle and M40 Gun Motor Carriage (Anti-Boat: naval ships and
    /// boats ONLY), Row 4 Boxes 4-7.
    ///   - registration, row placement, the imported models (rotating weapon mount for the first three, fixed gun for the M40);
    ///   - every statistic exactly as specified;
    ///   - STRICT target specialisation through the whole combat pipeline: no acquisition, keeping, attack order, aim, shot
    ///     or damage against any other category (ground troops of every class, helicopters, aircraft, the other specialist
    ///     domain, buildings, bases), no fallback damage;
    ///   - aiming (turret traverse / whole-vehicle turn, only aligned shots, from the muzzle, while moving and when switching
    ///     targets, every group member on its own), firing and reload intervals, ranges;
    ///   - production charges and timers, cancel refunds, Gold Half Time Builds, the unlimited queue, dedicated groups,
    ///     group selection and formation movement, eligibility, the troop card; earlier rows unchanged.
    /// Trains, boats, helicopters and aircraft are TEST FIXTURES (copies of a ground troop with that domain, huge armour, weapon
    /// off): the game has no such units yet.
    /// </summary>
    public class RailNavalTroopsTests : UnitTestFixture
    {
        private const string RailDir = "Assets/Data/Units/WW2/Anti-Rail/";
        private const string BoatDir = "Assets/Data/Units/WW2/Anti-Boat/";
        private UnitDefinition sdkfz, werfer, lvt, m40;

        private struct Row
        {
            public string name, time, unitClass; public long iron, al, mp, fuel; public float seconds, firepower, armour, range, sight, speed, reload;
            public int group, box; public UnitDomain target; public bool fixedGun; public long halfTimeGold;
        }

        /// <summary>The authoritative table (user, 2026-12-09).</summary>
        private static readonly Row[] Table =
        {
            new Row { name = "Sd.Kfz. 234/4 PaKwagen", unitClass = "Anti-Rail", box = 4, target = UnitDomain.Rail, iron = 1800000, al = 650000, seconds = 360f, time = "6m",
                      mp = 50, firepower = 1000f, armour = 100f, range = 10f, sight = 12f, speed = 1.8f, fuel = 50, reload = 2.5f, group = 8, halfTimeGold = 2 },
            new Row { name = "Panzerwerfer 42", unitClass = "Anti-Rail", box = 5, target = UnitDomain.Rail, iron = 3800000, al = 1500000, seconds = 780f, time = "13m",
                      mp = 85, firepower = 550f, armour = 125f, range = 20f, sight = 12f, speed = 1.2f, fuel = 75, reload = 3f, group = 6, halfTimeGold = 4 },
            new Row { name = "LVT(A)-4 Amphibious Assault Vehicle", unitClass = "Anti-Boat", box = 6, target = UnitDomain.Naval, iron = 2200000, al = 850000, seconds = 420f,
                      time = "7m", mp = 60, firepower = 1000f, armour = 130f, range = 10f, sight = 11f, speed = 1.5f, fuel = 60, reload = 2.5f, group = 8, halfTimeGold = 2 },
            new Row { name = "M40 Gun Motor Carriage", unitClass = "Anti-Boat", box = 7, target = UnitDomain.Naval, iron = 5500000, al = 2200000, seconds = 1080f, time = "18m",
                      mp = 130, firepower = 600f, armour = 180f, range = 20f, sight = 13f, speed = 0.8f, fuel = 100, reload = 3f, group = 4, fixedGun = true, halfTimeGold = 4 },
        };

        [SetUp]
        public void SetUpRailNaval()
        {
            sdkfz = Load(RailDir + "SdKfz 234-4 PaKwagen.asset");
            werfer = Load(RailDir + "Panzerwerfer 42.asset");
            lvt = Load(BoatDir + "LVT(A)-4 Amphibious Assault Vehicle.asset");
            m40 = Load(BoatDir + "M40 Gun Motor Carriage.asset");
            UnitSelectionController.AutoInput = false;
            GroupMovement.Clear();
        }

        [TearDown]
        public void TearDownRailNaval()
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

        private UnitDefinition[] All => new[] { sdkfz, werfer, lvt, m40 };
        private UnitDefinition ByName(string n) => All.Single(d => d.displayName == n);
        private static Row RowOf(UnitDefinition d) => Table.Single(r => r.name == d.displayName);
        private static UnitDefinition Catalog(string unitId) => UnitCatalog.Load().units.Single(u => u.unitId == unitId);
        private static string A(long v) => ResourceHudFormat.Amount(v);
        private static float Damage(GroundUnit target) => target.Health.MaxHealth - target.Health.CurrentHealth;
        private static float Flat(Vector3 d) { d.y = 0f; return d.magnitude; }
        private static Vector3 Flat3(Vector3 v) { v.y = 0f; return v; }
        private static float YawOf(Vector3 v) => Mathf.Atan2(v.x, v.z) * Mathf.Rad2Deg;
        private static readonly Vector3 Far = new Vector3(8000f, 0f, 8000f);
        private static UnitDomain Other(UnitDomain d) => d == UnitDomain.Rail ? UnitDomain.Naval : UnitDomain.Rail;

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

        /// <summary>
        /// TEST FIXTURE ONLY: a hostile target of <paramref name="domain"/> (a train, a boat, a helicopter, an aircraft, or a
        /// ground troop): a copy of <paramref name="like"/> (the 35(t) by default; a ground copy keeps its unit id, so its
        /// target class), huge armour, weapon off.
        /// </summary>
        private GroundUnit Target(UnitDomain domain, Vector3 position, UnitDefinition like = null, float armour = 1e6f, string owner = "ENEMY")
        {
            UnitDefinition d = Object.Instantiate(like != null ? like : def);
            d.name = d.displayName = "Test " + domain + (like != null ? " " + like.displayName : string.Empty);
            if (domain != UnitDomain.Ground) d.unitId = "test_" + domain.ToString().ToLowerInvariant();
            d.domain = domain;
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

        private static Vector3 AtBase(BaseController b, float extra)
        {
            Assert.IsTrue(SupportVehicleRules.TryGetFootprint(b, out Vector2 c, out float r));
            return new Vector3(c.x, 0f, c.y - (r + 0.34f + extra));
        }

        /// <summary>Every category these vehicles must never attack, as fixtures, for a specialist of <paramref name="own"/>.</summary>
        private List<(string, UnitDomain, UnitDefinition)> InvalidCategories(UnitDomain own) => new List<(string, UnitDomain, UnitDefinition)>
        {
            ("light tank", UnitDomain.Ground, Catalog("pzkpfw35t")),
            ("heavy tank", UnitDomain.Ground, Catalog("kingtiger")),
            ("super-heavy fortified", UnitDomain.Ground, Catalog("t28")),
            ("tank destroyer", UnitDomain.Ground, Catalog("jagdtiger")),
            ("artillery", UnitDomain.Ground, Catalog("karlgeraet")),
            ("anti-air tank", UnitDomain.Ground, Catalog("wirbelwind")),
            ("support vehicle", UnitDomain.Ground, Catalog("conquesttruck")),
            ("helicopter", UnitDomain.Helicopter, null),
            ("aircraft", UnitDomain.Aircraft, null),
            (Other(own) == UnitDomain.Rail ? "train" : "boat", Other(own), null),
        };

        // ------------------------------------------------------------ registration / models

        [Test]
        public void Catalog_Row4_Boxes4To7_InOrder_AfterTheAntiAirThree()
        {
            UnitCatalog catalog = UnitCatalog.Load();
            Assert.IsTrue(catalog.Validate(out string error), error);
            List<UnitDefinition> row4 = catalog.units.Where(u => u.menuCategory == BaseMenuCategory.Medium).OrderBy(u => u.menuBox).ToList();
            CollectionAssert.AreEqual(new[] { "wirbelwind", "ostwind", "type98aa", "sdkfz234pak", "panzerwerfer42", "lvta4", "m40gmc" },
                row4.Select(u => u.unitId).ToArray(), "Row 4: the anti-air three, then the four new vehicles");
            CollectionAssert.AreEqual(new[] { 1, 2, 3, 4, 5, 6, 7 }, row4.Select(u => u.menuBox).ToArray());
            var layout = new BaseMenuGridLayout();
            foreach (UnitDefinition d in All)
            {
                Row row = RowOf(d);
                Assert.AreEqual(row.box, d.menuBox, d.displayName);
                Assert.IsTrue(BaseMenuUnitProductionOption.ResolveCell(layout, d, out int r, out int c), d.displayName);
                Assert.AreEqual(3, r, d.displayName + ": Row 4");
                Assert.AreEqual(BaseMenuCategory.Medium, layout.rows[r].category);
                Assert.Contains(d, catalog.units);
                Assert.AreSame(d, catalog.Find(d.unitId));
                Assert.IsTrue(UnitTargetClasses.IsClassified(d.unitId), d.displayName + ": target class entry");
                Assert.AreEqual(GroundTargetClass.ArmouredVehicle, UnitTargetClasses.Of(d), d.displayName);
            }
        }

        [Test]
        public void Models_ImportedTripoMeshes_WeaponMountHierarchy_Footprint()
        {
            foreach (UnitDefinition d in All)
            {
                string n = d.displayName;
                Assert.IsNotNull(d.artwork, n + " artwork");
                Assert.IsNotNull(d.prefab, n + " prefab");
                TurretAimer aimer = d.prefab.GetComponent<TurretAimer>();
                Assert.IsNotNull(aimer, n);
                Assert.IsNotNull(aimer.Gun, n + ": gun");
                Assert.IsNotNull(aimer.Muzzle, n + ": muzzle");
                Assert.AreSame(aimer.Gun, aimer.Muzzle.parent, n);
                Transform hull = d.prefab.transform.Find("Model/Hull");
                Assert.IsNotNull(hull, n + ": Model > Hull");
                Assert.IsNotNull(hull.Find("Running Gear"), n + ": running gear on the hull");
                if (RowOf(d).fixedGun)
                {
                    Assert.IsTrue(aimer.IsFixedMount, n + ": fixed gun (the whole vehicle aims)");
                    Assert.IsNull(aimer.Turret, n + ": no turret");
                    Assert.AreSame(hull, aimer.Gun.parent, n + ": the gun is mounted in the hull");
                    Assert.AreEqual(WeaponMount.FixedCasemate, d.weaponMount, n);
                }
                else
                {
                    Assert.IsFalse(aimer.IsFixedMount, n);
                    Assert.IsNotNull(aimer.Turret, n + ": rotating weapon mount");
                    Assert.AreSame(hull, aimer.Turret.parent, n + ": the mount sits on the hull");
                    Assert.AreSame(aimer.Turret, aimer.Gun.parent, n + ": the weapon is a child of the mount");
                    Assert.IsNull(aimer.Turret.Find("Running Gear"), n);
                    Assert.AreEqual(Quaternion.identity, aimer.Turret.localRotation, n + ": the mount rests facing forward");
                    Assert.AreEqual(WeaponMount.RotatingTurret, d.weaponMount, n);
                    StringAssert.StartsWith("Assets/TripoModels/", AssetDatabase.GetAssetPath(aimer.Turret.GetComponent<MeshFilter>().sharedMesh), n);
                }

                // The weapon points to the vehicle front: ahead of its mount pivot (the Panzerwerfer's launcher sits over the
                // rear body, so its tube mouths are just behind the vehicle centre), or ahead of the centre for the fixed gun.
                Transform pivot = aimer.Turret != null ? aimer.Turret : d.prefab.transform;
                Assert.Greater(aimer.Muzzle.position.z, pivot.position.z + 0.05f, n + ": the weapon points to the vehicle front");
                StringAssert.StartsWith("Assets/TripoModels/", AssetDatabase.GetAssetPath(aimer.Gun.GetComponent<MeshFilter>().sharedMesh), n + ": split from the imported model");
                Assert.IsNotNull(d.prefab.GetComponent<VehicleAnimator>(), n + ": animator");
                Vector3 size = d.prefab.GetComponent<BoxCollider>().size, pz = def.prefab.GetComponent<BoxCollider>().size;
                Assert.LessOrEqual(size.x, pz.x, n + ": no wider than the 35(t) (formation slots)");
                Assert.LessOrEqual(size.z, pz.z + 1e-4f, n + ": no longer than the 35(t)");
            }

            // The original exports are kept beside the generated meshes.
            foreach (string fbx in new[]
                     {
                         "Assets/TripoModels/SdKfz 234-4 PaKwagen/tripo_convert_84ed81d1-80b0-4188-8e9e-02641954245e.fbx",
                         "Assets/TripoModels/Panzerwerfer 42/tripo_convert_8ab2bd08-4dd2-4561-9acd-928feeee0b60.fbx",
                         "Assets/TripoModels/LVT(A)-4 Amphibious Assault Vehicle/tripo_convert_c7b562c1-f608-4c8c-8d93-3ba01a2fa36f.fbx",
                         "Assets/TripoModels/M40 Gun Motor Carriage/tripo_convert_28ba2f8c-b76e-45e2-b8bf-44697f89c4e8.fbx",
                     })
                Assert.IsNotNull(AssetDatabase.LoadAssetAtPath<GameObject>(fbx), fbx);
        }

        // ------------------------------------------------------------ specification

        [Test]
        public void Specification_MatchesTheSuppliedTableExactly()
        {
            foreach (Row row in Table)
            {
                UnitDefinition d = ByName(row.name);
                string n = row.name;
                Assert.IsTrue(d.Validate(out string error), n + ": " + error);
                Assert.AreEqual(UnitSpecField.None, d.unresolvedSpecs, n + ": nothing unresolved");
                Assert.IsTrue(d.CanBeProduced, n);
                Assert.IsTrue(d.CanFire, n);
                Assert.AreEqual(row.iron, d.CostOf(ResourceType.Iron), n);
                Assert.AreEqual(row.al, d.CostOf(ResourceType.Aluminium), n);
                Assert.AreEqual(row.mp, d.CostOf(ResourceType.Military), n + " MP");
                Assert.AreEqual(row.fuel, d.CostOf(ResourceType.Fuel), n + " Fuel per piece");
                Assert.AreEqual(4, d.costs.Count, n + ": Iron, Aluminium, MP, Fuel only");
                Assert.AreEqual(row.seconds, d.productionSeconds, n);
                Assert.AreEqual(row.firepower, d.FirepowerAgainst(row.target), n + ": firepower vs its target");
                Assert.AreEqual(row.target == UnitDomain.Rail ? row.firepower : 0f, d.firepowerVsRail, n);
                Assert.AreEqual(row.target == UnitDomain.Naval ? row.firepower : 0f, d.firepowerVsNaval, n);
                Assert.AreEqual(row.armour, d.armour, n);
                Assert.AreEqual(row.armour, d.MaxHealth, n + ": armour = hit points");
                Assert.AreEqual(row.range, d.weaponRangeSC, n);
                Assert.AreEqual(row.range, d.WeaponRangeSCAgainst(row.target), n + ": no range multiplier");
                Assert.AreEqual(row.sight, d.sightRangeSC, n);
                Assert.AreEqual(row.speed, d.speedSC, n);
                Assert.AreEqual(row.reload, d.reloadSeconds, n);
                Assert.AreEqual(row.group, d.groupSize, n);
                Assert.AreEqual(row.group, d.OwnGroupSize, n);
                Assert.IsTrue(d.FormsDedicatedGroups, n + ": dedicated groups");
                Assert.AreEqual(UnitDomain.Ground, d.domain, n + ": a ground vehicle as a target");
                Assert.AreEqual(UnitDefinition.MaskOf(row.target), d.engages, n + ": engages its ONE domain");
                Assert.IsTrue(d.IsRailOrNavalSpecialist, n);
                Assert.AreEqual(row.fixedGun ? WeaponMount.FixedCasemate : WeaponMount.RotatingTurret, d.weaponMount, n);
                Assert.AreEqual(row.unitClass, d.unitClass, n);
                Assert.AreEqual("WW2 · Ground Troops · " + row.unitClass, d.CategoryPath, n);
                Assert.AreEqual(row.target == UnitDomain.Rail ? TankModelBuilder.AntiRailEffectiveText : TankModelBuilder.AntiBoatEffectiveText, d.EffectiveAgainstText, n);
                Assert.AreEqual(60f, d.turretTurnDegreesPerSecond, n + ": definition default traverse (none supplied)");
                Assert.AreEqual(2f, d.aimToleranceDegrees, n + ": the shared 2 degree firing tolerance");
                Assert.AreEqual(UnitSupportRole.None, d.supportRole, n);
                Assert.AreEqual(0, d.ammunitionCapacity, n + ": no ammunition limit specified");
            }
        }

        [Test]
        public void Validation_RejectsASpecialistWithAnyOtherFirepower()
        {
            foreach (UnitDefinition d in All)
            {
                foreach (System.Action<UnitDefinition> spoil in new System.Action<UnitDefinition>[]
                         {
                             x => x.firepower = 100f, x => x.firepowerVsBase = 100f, x => x.firepowerVsHelicopters = 100f,
                             x => x.firepowerVsAircraft = 100f,
                             x => { if (x.engages == UnitDomainMask.Rail) x.firepowerVsNaval = 100f; else x.firepowerVsRail = 100f; },
                         })
                {
                    UnitDefinition copy = Object.Instantiate(d);
                    created.Add(copy);
                    spoil(copy);
                    Assert.IsFalse(copy.Validate(out _), d.displayName + ": a damage value outside its category is refused");
                }
            }
        }

        // ------------------------------------------------------------ strict target specialisation

        [Test]
        public void Targets_DefinitionLevel_OnlyItsDomain_ZeroAgainstEveryCatalogTroop()
        {
            List<UnitDefinition> catalog = UnitCatalog.Load().units;
            foreach (UnitDefinition d in All)
            {
                Row row = RowOf(d);
                for (int dom = 0; dom <= (int)UnitDefinition.LastDomain; dom++)
                {
                    var domain = (UnitDomain)dom;
                    Assert.AreEqual(domain == row.target, d.Engages(domain), $"{d.displayName} engages {domain}");
                    Assert.AreEqual(domain == row.target ? row.firepower : 0f, d.FirepowerAgainst(domain), $"{d.displayName} vs {domain}");
                    Assert.AreEqual(domain == row.target ? row.firepower : 0f, d.FirepowerMaxAgainst(domain), $"{d.displayName} vs {domain}");
                }

                foreach (UnitDefinition t in catalog)
                {
                    Assert.AreEqual(0f, d.FirepowerAgainstUnit(t), $"{d.displayName} vs {t.displayName}: no fallback damage");
                    Assert.AreEqual(0f, d.FirepowerMaxAgainstUnit(t), $"{d.displayName} vs {t.displayName}");
                }

                Assert.AreEqual(0f, d.FirepowerAgainstUnit(null), d.displayName + ": an unknown target counts as ground");
                Assert.AreEqual(0f, d.firepowerVsBase, d.displayName + ": never damages bases");
            }
        }

        [Test]
        public void Targets_NeverAcquireAimFireOrDamageAnyOtherCategory_RefuseAttackOrders_ThenEngageTheirOwn()
        {
            foreach (UnitDefinition d in All)
            {
                Row row = RowOf(d);
                UnitRegistry.Clear();
                GroundUnit gun = Spawn(d, BaseController.PlayerOwnerId, Far);
                var invalid = new List<(string label, GroundUnit unit)>();
                List<(string, UnitDomain, UnitDefinition)> cats = InvalidCategories(row.target);
                for (int i = 0; i < cats.Count; i++)
                {
                    (string label, UnitDomain domain, UnitDefinition like) = cats[i];
                    float a = i * Mathf.PI * 2f / cats.Count;
                    // Well within sight and weapon range, all around the vehicle (and closer than the valid target added later).
                    invalid.Add((label, Target(domain, Far + new Vector3(Mathf.Sin(a), 0f, Mathf.Cos(a)) * 4f, like)));
                }

                Quaternion yaw = gun.transform.rotation;
                Run(8f, 0.05f);
                string n = d.displayName;
                Assert.IsNull(gun.Weapon.Target, n + ": selects no invalid target");
                Assert.IsFalse(gun.Turret.HasTarget, n + ": aims at nothing");
                Assert.AreEqual(0, gun.Weapon.ShotsFired, n + ": never fires");
                Assert.AreEqual(yaw, gun.transform.rotation, n + ": never turns toward an invalid target");
                if (gun.Turret.Turret != null) Assert.AreEqual(0f, gun.Turret.LocalYaw, 1e-4f, n + ": the mount stays forward");
                foreach ((string label, GroundUnit u) in invalid)
                {
                    Assert.AreEqual(0f, Damage(u), $"{n}: no damage to the {label}");
                    Assert.IsFalse(gun.CommandAttack(u), $"{n}: refuses an attack order on the {label}");
                    Assert.IsFalse(gun.Weapon.SetForcedTarget(u), $"{n}: the weapon itself refuses the {label}");
                    Assert.IsNull(gun.Weapon.ForcedTarget, n);
                }

                Assert.IsFalse(gun.Mover.IsMoving, n + ": never chases an invalid target");

                // Its own category, farther away than every invalid target: selected, engaged, damaged by its exact firepower.
                GroundUnit valid = Target(row.target, Far + new Vector3(0f, 0f, 6f));
                Run(row.reload * 2f + 3f, 0.05f);
                Assert.AreSame(valid, gun.Weapon.Target, n + ": its own category is selected");
                Assert.Greater(gun.Weapon.ShotsFired, 0, n + ": fires at it");
                Assert.AreEqual(gun.Weapon.ShotsFired * row.firepower, Damage(valid), 1e-2f, n + ": exact damage per shot");
                foreach ((string label, GroundUnit u) in invalid) Assert.AreEqual(0f, Damage(u), $"{n}: still no damage to the {label}");
                Assert.IsTrue(gun.CommandAttack(valid), n + ": accepts an attack order on its own category");
                Object.DestroyImmediate(gun.gameObject);
                foreach (var (_, u) in invalid) Object.DestroyImmediate(u.gameObject);
                Object.DestroyImmediate(valid.gameObject);
            }
        }

        [Test]
        public void Targets_CannotDamageBuildingsOrBases()
        {
            BaseController b = NewBase("Tank");
            b.SetOwner("ENEMY");
            int turrets = SupportVehicleRules.SurvivingTurrets(b);
            float health = b.CurrentHealth;
            var guns = All.Select((d, i) => Spawn(d, BaseController.PlayerOwnerId, AtBase(b, 0.3f + 0.8f * i))).ToList();
            Run(20f, 0.05f);
            Assert.AreEqual(turrets, SupportVehicleRules.SurvivingTurrets(b), "no building destroyed");
            Assert.AreEqual(health, b.CurrentHealth, "no base damage");
            foreach (GroundUnit g in guns)
            {
                Assert.AreEqual(0, g.Weapon.ShotsFired, g.Definition.displayName + ": never fires at a base or building");
                Assert.IsNull(g.Weapon.Target, g.Definition.displayName);
            }
        }

        [Test]
        public void Targets_FriendlyAndNeutralTrainsAndBoatsAreNeverEngaged()
        {
            foreach (UnitDefinition d in All)
            {
                UnitRegistry.Clear();
                UnitDomain own = RowOf(d).target;
                GroundUnit gun = Spawn(d, BaseController.PlayerOwnerId, Far);
                GroundUnit friend = Target(own, Far + new Vector3(0f, 0f, 5f), owner: BaseController.PlayerOwnerId);
                GroundUnit neutral = Target(own, Far + new Vector3(3f, 0f, 3f), owner: BaseController.NeutralOwnerId);
                Run(4f, 0.05f);
                Assert.IsNull(gun.Weapon.Target, d.displayName);
                Assert.AreEqual(0, gun.Weapon.ShotsFired, d.displayName);
                Assert.IsFalse(gun.CommandAttack(friend), d.displayName + ": no attack order on a friendly vehicle");
                Assert.IsFalse(gun.CommandAttack(neutral), d.displayName);
                Object.DestroyImmediate(gun.gameObject);
                Object.DestroyImmediate(friend.gameObject);
                Object.DestroyImmediate(neutral.gameObject);
            }
        }

        // ------------------------------------------------------------ firing / reload / ranges

        [Test]
        public void Firing_ExactFirepowerPerShot_ExactReloadIntervals()
        {
            const float dt = 0.02f;
            foreach (UnitDefinition d in All)
            {
                Row row = RowOf(d);
                UnitRegistry.Clear();
                GroundUnit gun = Spawn(d, BaseController.PlayerOwnerId, Far);
                GroundUnit target = Target(row.target, Far + new Vector3(0f, 0f, 6f));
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

                LandInFlight(gun); // Combat Visuals Stage 2: the last shot lands
                string n = d.displayName;
                Assert.AreEqual(4, times.Count, n + ": a shot at once (already aligned), then one per reload");
                foreach (float a in applied) Assert.AreEqual(row.firepower, a, 1e-3f, n + ": exact firepower per shot");
                for (int i = 1; i < times.Count; i++) Assert.AreEqual(row.reload, times[i] - times[i - 1], dt + 1e-3f, n + ": reload interval");
                Assert.AreEqual(4 * row.firepower, Damage(target), 1e-2f, n);
                Object.DestroyImmediate(gun.gameObject);
                Object.DestroyImmediate(target.gameObject);
            }
        }

        [Test]
        public void Firing_KillsAVehicleOfItsArmour()
        {
            foreach (UnitDefinition d in All)
            {
                Row row = RowOf(d);
                UnitRegistry.Clear();
                GroundUnit gun = Spawn(d, BaseController.PlayerOwnerId, Far);
                GroundUnit target = Target(row.target, Far + new Vector3(0f, 0f, 6f), armour: row.firepower * 2f);
                Run(row.reload + 1f, 0.05f);
                Assert.IsFalse(target.IsAlive, d.displayName + ": two shots destroy a vehicle of twice its firepower");
                Object.DestroyImmediate(gun.gameObject);
            }
        }

        [Test]
        public void Ranges_AcquireWithinSight_FireWithinWeaponRange_AttackOrderBeyondSight()
        {
            foreach (UnitDefinition d in All)
            {
                Row row = RowOf(d);
                string n = d.displayName;
                UnitRegistry.Clear();
                GroundUnit gun = Spawn(d, BaseController.PlayerOwnerId, Far);
                GroundUnit far = Target(row.target, Far + new Vector3(0f, 0f, d.SightRangeUnity + 1f));
                Run(2f, 0.05f);
                Assert.IsNull(gun.Weapon.Target, n + ": not auto-acquired beyond its sight");
                Object.DestroyImmediate(far.gameObject);

                float mid = (d.SightRangeUnity + d.WeaponRangeUnity) * 0.5f;
                GroundUnit t = Target(row.target, Far + new Vector3(0f, 0f, mid));
                Run(3f, 0.05f);
                Vector3 start = gun.transform.position;
                if (d.weaponRangeSC > d.sightRangeSC)
                {
                    // Range 20 beyond sight 12 / 13 (the established Breda 501 rule): reached on an attack order, without moving.
                    Assert.IsNull(gun.Weapon.Target, n + ": beyond its sight, not auto-acquired");
                    Assert.IsTrue(gun.CommandAttack(t), n + ": attack order");
                    Run(row.reload + 4f, 0.05f);
                    Assert.Greater(gun.Weapon.ShotsFired, 0, n + ": fires within its weapon range of " + row.range);
                    Assert.Less(Flat(gun.transform.position - start), 0.05f, n + ": already in range, no need to close");
                }
                else
                {
                    Assert.IsNull(gun.Weapon.Target, n + ": seen, but not acquired beyond its firing range (Fix 8)");
                    Assert.AreEqual(0, gun.Weapon.ShotsFired, n + ": holds fire beyond its weapon range");
                    Assert.IsTrue(gun.CommandAttack(t), n);
                    Run(20f, 0.05f);
                    Assert.Greater(gun.Weapon.ShotsFired, 0, n + ": closed and fired");
                    Assert.LessOrEqual(Flat(t.transform.position - gun.transform.position), d.WeaponRangeUnity + 0.05f, n);
                }

                Object.DestroyImmediate(gun.gameObject);
                Object.DestroyImmediate(t.gameObject);
            }
        }

        // ------------------------------------------------------------ aiming

        [Test]
        public void Aiming_RotatingMounts_TraverseOnly_HullUntouched_FireOnlyAligned_FromTheMuzzle()
        {
            const float dt = 0.02f;
            foreach (UnitDefinition d in new[] { sdkfz, werfer, lvt })
            {
                UnitRegistry.Clear();
                GroundUnit gun = Spawn(d, BaseController.PlayerOwnerId, Far);
                Quaternion hull = gun.transform.rotation;
                TurretAimer aimer = gun.Turret;
                Vector3 offset = new Vector3(6f, 0f, -1f);
                GroundUnit target = Target(RowOf(d).target, Far + offset);
                float prev = aimer.LocalYaw, maxStep = 0f, firstShot = -1f, t = 0f;
                int shots = 0, offMuzzle = 0, unaligned = 0;
                string n = d.displayName;
                gun.Weapon.ShotLaunched += (w, p) =>
                {
                    GroundUnit v = p.TargetUnit; // Combat Visuals Stage 2: checked when the shot LEAVES the barrel (Fired now reports the landing).
                    shots++;
                    if (firstShot < 0f) firstShot = t;
                    if (Vector3.Distance(w.LastShotOrigin, aimer.Muzzle.position) > 1e-5f) offMuzzle++;
                    if (Vector3.Angle(w.LastShotDirection, Flat3(v.AimPoint - w.LastShotOrigin)) > d.aimToleranceDegrees + 0.5f) unaligned++;
                };
                for (; t < 8f; t += dt)
                {
                    UnitSystemDriver.Tick(dt);
                    maxStep = Mathf.Max(maxStep, Mathf.Abs(Mathf.DeltaAngle(prev, aimer.LocalYaw)));
                    prev = aimer.LocalYaw;
                }

                float bearing = YawOf(offset);
                Assert.Greater(shots, 0, n + ": fired");
                Assert.AreEqual(0, offMuzzle, n + ": every shot leaves the muzzle");
                Assert.AreEqual(0, unaligned, n + ": fires only when the mount is aligned");
                Assert.GreaterOrEqual(firstShot, (bearing - d.aimToleranceDegrees) / d.turretTurnDegreesPerSecond - 0.05f, n + ": no shot before the traverse is done");
                Assert.AreEqual(bearing, aimer.LocalYaw, d.aimToleranceDegrees, n + ": the mount is on the target");
                Assert.LessOrEqual(maxStep, d.turretTurnDegreesPerSecond * dt + 0.01f, n + ": smooth, rate-limited traverse");
                Assert.AreEqual(hull, gun.transform.rotation, n + ": the chassis never turns to aim");
                Assert.IsFalse(gun.Mover.HasAimYaw, n);

                // Combat over: the mount returns to the vehicle's forward direction.
                Object.DestroyImmediate(target.gameObject);
                Run(5f, 0.05f);
                Assert.AreEqual(0f, aimer.LocalYaw, 0.01f, n + ": returns forward when there is no target");
                Object.DestroyImmediate(gun.gameObject);
            }
        }

        [Test]
        public void Aiming_M40_WholeVehicleTurnsToFace_FiresOnlyOnceAligned()
        {
            const float dt = 0.02f;
            UnitRegistry.Clear();
            GroundUnit gun = Spawn(m40, BaseController.PlayerOwnerId, Far);
            TurretAimer aimer = gun.Turret;
            Assert.IsTrue(aimer.IsFixedMount);
            Vector3 offset = new Vector3(8f, 0f, 0f); // 90 degrees to the right
            GroundUnit target = Target(UnitDomain.Naval, Far + offset);
            Transform gunT = aimer.Gun;
            Quaternion gunLocal = gunT.localRotation;
            float firstShot = -1f, t = 0f;
            int shots = 0, unaligned = 0;
            bool aimRequested = false;
            gun.Weapon.ShotLaunched += (w, p) =>
            {
                GroundUnit v = p.TargetUnit; // Combat Visuals Stage 2: checked when the shot LEAVES the barrel (Fired now reports the landing).
                shots++;
                if (firstShot < 0f) firstShot = t;
                if (Vector3.Angle(w.LastShotDirection, Flat3(v.AimPoint - w.LastShotOrigin)) > m40.aimToleranceDegrees + 0.5f) unaligned++;
                if (Vector3.Distance(w.LastShotOrigin, aimer.Muzzle.position) > 1e-5f) unaligned++;
            };
            for (; t < 8f; t += dt)
            {
                UnitSystemDriver.Tick(dt);
                aimRequested |= gun.Mover.HasAimYaw;
            }

            Assert.IsTrue(aimRequested, "the whole vehicle is asked to face the target");
            Assert.Greater(shots, 0, "fired");
            Assert.AreEqual(0, unaligned, "fires only when the hull points the gun at the target, from the muzzle");
            Assert.GreaterOrEqual(firstShot, (90f - m40.aimToleranceDegrees) / m40.hullTurnDegreesPerSecond - 0.05f, "no shot before the hull has turned");
            Assert.AreEqual(90f, Mathf.DeltaAngle(0f, gun.transform.eulerAngles.y), m40.aimToleranceDegrees, "the hull faces the target");
            MountAssert.OnlyElevated(gunLocal, gunT.localRotation, MountAssert.MaxElevation(gun), "the gun never traverses on the hull (elevation only)");
            Assert.Less(Flat(gun.transform.position - Far), 0.05f, "turns in place");
        }

        [Test]
        public void Aiming_TargetSwitch_ReAlignsBeforeFiringAgain()
        {
            const float dt = 0.02f;
            foreach (UnitDefinition d in All)
            {
                Row row = RowOf(d);
                UnitRegistry.Clear();
                GroundUnit gun = Spawn(d, BaseController.PlayerOwnerId, Far);
                // The first target dies to one shot; the second is 150 degrees away.
                GroundUnit first = Target(row.target, Far + new Vector3(Mathf.Sin(30f * Mathf.Deg2Rad), 0f, Mathf.Cos(30f * Mathf.Deg2Rad)) * 5f, armour: row.firepower);
                GroundUnit second = Target(row.target, Far + new Vector3(Mathf.Sin(-120f * Mathf.Deg2Rad), 0f, Mathf.Cos(-120f * Mathf.Deg2Rad)) * 7f);
                float t = 0f, killAt = -1f, firstOnSecond = -1f;
                int unaligned = 0;
                gun.Weapon.ShotLaunched += (w, p) =>
                {
                    GroundUnit v = p.TargetUnit; // Combat Visuals Stage 2: checked when the shot LEAVES the barrel (Fired now reports the landing).
                    if (Vector3.Angle(w.LastShotDirection, Flat3(v.AimPoint - w.LastShotOrigin)) > d.aimToleranceDegrees + 0.5f) unaligned++;
                    if (v == first) killAt = t;
                    if (v == second && firstOnSecond < 0f) firstOnSecond = t;
                };
                for (; t < 15f; t += dt) UnitSystemDriver.Tick(dt);
                string n = d.displayName;
                float rate = d.HasFixedGun ? d.hullTurnDegreesPerSecond : d.turretTurnDegreesPerSecond;
                Assert.IsFalse(first.IsAlive, n + ": first target destroyed");
                Assert.Greater(Damage(second), 0f, n + ": switched to the second target");
                Assert.AreEqual(0, unaligned, n + ": every shot aligned, before and after the switch");
                Assert.GreaterOrEqual(firstOnSecond - killAt, (150f - 2f * d.aimToleranceDegrees) / rate - 0.1f, n + ": re-aligned (" + rate + " deg/s) before firing again");
                Object.DestroyImmediate(gun.gameObject);
                Object.DestroyImmediate(second.gameObject);
            }
        }

        [Test]
        public void Aiming_WhileMoving_MountsTrack_M40OnlyFiresAligned()
        {
            const float dt = 0.05f;
            foreach (UnitDefinition d in All)
            {
                Row row = RowOf(d);
                UnitRegistry.Clear();
                GroundUnit gun = Spawn(d, BaseController.PlayerOwnerId, Far);
                GroundUnit target = Target(row.target, Far + new Vector3(7f, 0f, 10f));
                Assert.IsTrue(gun.CommandMove(Far + new Vector3(0f, 0f, 20f)));
                int shots = 0, unaligned = 0, whileMoving = 0;
                gun.Weapon.ShotLaunched += (w, p) =>
                {
                    GroundUnit v = p.TargetUnit; // Combat Visuals Stage 2: checked when the shot LEAVES the barrel (Fired now reports the landing).
                    shots++;
                    if (gun.Mover.IsMoving) whileMoving++;
                    if (Vector3.Angle(w.LastShotDirection, Flat3(v.AimPoint - w.LastShotOrigin)) > d.aimToleranceDegrees + 0.5f) unaligned++;
                };
                bool hullAimedWhileMoving = false;
                for (float t = 0f; t < 60f; t += dt)
                {
                    UnitSystemDriver.Tick(dt);
                    if (!d.HasFixedGun && gun.Mover.IsMoving && gun.Mover.HasAimYaw) hullAimedWhileMoving = true;
                }

                string n = d.displayName;
                Assert.Greater(shots, 0, n + ": engaged the target");
                Assert.AreEqual(0, unaligned, n + ": every shot aligned during and after movement");
                Assert.IsFalse(hullAimedWhileMoving, n + ": the chassis is never turned to aim");
                if (d.HasFixedGun) Assert.AreEqual(0, whileMoving, n + ": the fixed gun fires only once stopped and turned to the side target");
                else Assert.Greater(whileMoving, 0, n + ": the mount tracks and fires while driving");
                Object.DestroyImmediate(gun.gameObject);
                Object.DestroyImmediate(target.gameObject);
            }
        }

        [Test]
        public void Aiming_EveryGroupMemberAimsAndFiresIndependently()
        {
            const float dt = 0.02f;
            foreach (UnitDefinition d in All)
            {
                Row row = RowOf(d);
                UnitRegistry.Clear();
                var members = new List<GroundUnit>();
                for (int i = 0; i < row.group; i++) members.Add(Spawn(d, BaseController.PlayerOwnerId, Far + new Vector3(i * 1.0f, 0f, 0f)));
                float span = row.group - 1;
                GroundUnit left = Target(row.target, Far + new Vector3(-3f, 0f, 5f));
                GroundUnit right = Target(row.target, Far + new Vector3(span + 3f, 0f, 5f));
                var unaligned = new int[row.group];
                var foreignMuzzle = new int[row.group];
                for (int i = 0; i < row.group; i++)
                {
                    int k = i;
                    TurretAimer aimer = members[k].Turret;
                    members[k].Weapon.ShotLaunched += (w, p) =>
                    {
                        GroundUnit v = p.TargetUnit; // Combat Visuals Stage 2: checked when the shot LEAVES the barrel (Fired now reports the landing).
                        if (Vector3.Angle(w.LastShotDirection, Flat3(v.AimPoint - w.LastShotOrigin)) > d.aimToleranceDegrees + 0.5f) unaligned[k]++;
                        if (Vector3.Distance(w.LastShotOrigin, aimer.Muzzle.position) > 1e-5f) foreignMuzzle[k]++;
                    };
                }

                for (float t = 0f; t < row.reload * 2f + 4f; t += dt) UnitSystemDriver.Tick(dt);
                string n = d.displayName;
                for (int i = 0; i < row.group; i++)
                {
                    Assert.Greater(members[i].Weapon.ShotsFired, 0, $"{n} #{i + 1}: fired");
                    Assert.AreEqual(0, unaligned[i], $"{n} #{i + 1}: its own aim");
                    Assert.AreEqual(0, foreignMuzzle[i], $"{n} #{i + 1}: from its own muzzle");
                }

                Assert.AreSame(left, members[0].Weapon.Target, n + ": the leftmost member engages the left target");
                Assert.AreSame(right, members[row.group - 1].Weapon.Target, n + ": the rightmost the right one");
                float Heading(GroundUnit u) => u.Turret.Turret != null ? u.Turret.LocalYaw : Mathf.DeltaAngle(0f, u.transform.eulerAngles.y);
                Assert.Greater(Mathf.Abs(Mathf.DeltaAngle(Heading(members[0]), Heading(members[row.group - 1]))), 30f, n + ": members aim in different directions");
                foreach (GroundUnit m in members) Object.DestroyImmediate(m.gameObject);
                Object.DestroyImmediate(left.gameObject);
                Object.DestroyImmediate(right.gameObject);
            }
        }

        // ------------------------------------------------------------ production / groups

        [Test]
        public void Production_ExactCharges_MPAndMaterials_Timers_DedicatedGroups_Speed()
        {
            foreach (Row row in Table)
            {
                UnitRegistry.Clear();
                TroopGroups.Clear();
                UnitDefinition d = ByName(row.name);
                BaseController b = NewBase("Tank");
                GrantFor(d, 1);
                long iron = Bal(ResourceType.Iron), al = Bal(ResourceType.Aluminium), mp = Bal(ResourceType.Military), fuel = Bal(ResourceType.Fuel);
                long gold = Bal(ResourceType.Gold), concrete = Bal(ResourceType.Concrete);
                Assert.AreEqual(UnitProductionResult.Started, UnitProductionRules.TryStartOnLine(b, d), row.name);
                Assert.AreEqual(iron - row.iron, Bal(ResourceType.Iron), row.name + " Iron");
                Assert.AreEqual(al - row.al, Bal(ResourceType.Aluminium), row.name + " Aluminium");
                Assert.AreEqual(mp - row.mp, Bal(ResourceType.Military), row.name + " MP");
                Assert.AreEqual(fuel - row.fuel, Bal(ResourceType.Fuel), row.name + " Fuel");
                Assert.AreEqual(gold, Bal(ResourceType.Gold), row.name + ": no Gold fee");
                Assert.AreEqual(concrete, Bal(ResourceType.Concrete), row.name + ": no Concrete");
                BaseUnitProduction line = UnitProductionRules.GetQueue(b);
                Assert.AreEqual(row.seconds, line.CurrentRemainingSeconds, 1e-6, row.name);
                Assert.AreEqual(0, line.Tick(row.seconds - 0.1), row.name + ": not before its time");
                Assert.AreEqual(1, line.Tick(0.1), row.name);
                GroundUnit u = UnitRegistry.All.Single();
                Assert.AreSame(d, u.Definition);
                Assert.AreEqual(row.armour, u.Health.MaxHealth, row.name);
                Assert.AreSame(d, TroopGroups.GroupOf(u).Kind, row.name + ": own group");
                Assert.AreEqual(row.group, TroopGroups.GroupOf(u).Size, row.name);
                Assert.AreEqual(d.SpeedUnity, u.Mover.Speed, 1e-5f, row.name + ": its speed");
                Assert.AreEqual(row.fixedGun, u.Turret.IsFixedMount, row.name);
                if (!row.fixedGun) Assert.AreEqual(60f, u.Turret.TurnDegreesPerSecond, row.name);
            }
        }

        [Test]
        public void Production_InsufficientResources_RefusedAndNothingCharged()
        {
            BaseController b = NewBase("Tank");
            // Leave less Iron than the cheapest of the four needs (the other balances stay as they are).
            Assert.IsTrue(resources.TrySpend(ResourceType.Iron, Bal(ResourceType.Iron), out _));
            Grant(ResourceType.Iron, sdkfz.CostOf(ResourceType.Iron) - 1);
            foreach (UnitDefinition d in All)
            {
                long iron = Bal(ResourceType.Iron), mp = Bal(ResourceType.Military);
                Assert.Less(iron, d.CostOf(ResourceType.Iron), d.displayName);
                UnitProductionResult r = UnitProductionRules.TryStartOnLine(b, d);
                Assert.IsTrue(r == UnitProductionResult.InsufficientResources || r == UnitProductionResult.StorageInsufficient, d.displayName + ": " + r);
                Assert.AreEqual(iron, Bal(ResourceType.Iron), d.displayName);
                Assert.AreEqual(mp, Bal(ResourceType.Military), d.displayName);
            }

            BaseUnitProduction line = UnitProductionRules.GetQueue(b);
            Assert.IsTrue(line == null || line.Count == 0);
        }

        [Test]
        public void Production_CancelInProduction_90PercentMaterials_100PercentMilitary_NextStarts()
        {
            BaseController b = NewBase("Tank");
            GrantFor(werfer, 1);
            GrantFor(lvt, 2);
            Assert.AreEqual(ProductionQueueResult.Accepted, ProductionQueueManager.AddTroopOrder(b, werfer, 1).result);
            Assert.AreEqual(ProductionQueueResult.Accepted, ProductionQueueManager.AddTroopOrder(b, lvt, 2).result);
            BaseProductionQueue q = ProductionQueueManager.GetQueue(b);
            long iron = Bal(ResourceType.Iron), al = Bal(ResourceType.Aluminium), mil = Bal(ResourceType.Military);
            Assert.AreEqual(ProductionQueueResult.Removed, ProductionQueueManager.CancelActive(b, q.ActiveCancelToken).result);
            // 2026-12-12 (no reservation): the next order STARTS at once and pays its own price, so it is subtracted here.
            Assert.AreEqual(iron + 3800000L * 9 / 10 - lvt.CostOf(ResourceType.Iron), Bal(ResourceType.Iron), "90% of the Iron");
            Assert.AreEqual(al + 1500000L * 9 / 10 - lvt.CostOf(ResourceType.Aluminium), Bal(ResourceType.Aluminium), "90% of the Aluminium");
            Assert.AreEqual(mil + 85 - lvt.CostOf(ResourceType.Military), Bal(ResourceType.Military), "MP released in full");
            Assert.AreSame(lvt, TroopQueueAdapter.OrderOf(q.ActiveToken).Definition, "the next order started");
            Assert.AreEqual(420.0, UnitProductionRules.GetQueue(b).CurrentRemainingSeconds, 1e-6, "LVT(A)-4: 7 minutes");
        }

        [Test]
        public void Production_HalfTimeBuild_HalvesTheOrderInProduction_ChargesTheTableGold()
        {
            foreach (Row row in Table)
            {
                UnitRegistry.Clear();
                TroopGroups.Clear();
                UnitDefinition d = ByName(row.name);
                BaseController b = NewBase("Tank");
                GrantFor(d, 2);
                Grant(ResourceType.Gold, 20);
                Queue(b, d, 2);
                BaseUnitProduction line = UnitProductionRules.GetQueue(b);
                line.Tick(0.0);
                HalfTimeBuildQuote q = HalfTimeBuilds.EvaluateTroop(b, resources);
                Assert.AreEqual(HalfTimeBuildResult.Available, q.status, row.name);
                Assert.AreEqual(row.seconds, q.remainingSeconds, 1e-6, row.name);
                Assert.AreEqual(row.halfTimeGold, q.goldCost, row.name + ": the shared price table");
                Assert.AreEqual(HalfTimeBuildRules.GoldCost(row.seconds), q.goldCost, row.name);
                long gold = Bal(ResourceType.Gold);
                Assert.AreEqual(HalfTimeBuildResult.Accelerated, HalfTimeBuilds.TryAccelerateTroop(b, resources), row.name);
                Assert.AreEqual(gold - row.halfTimeGold, Bal(ResourceType.Gold), row.name + ": Gold charged once");
                Assert.AreEqual(row.seconds * 0.5, line.CurrentRemainingSeconds, 1e-6, row.name + ": halved");
                Assert.AreEqual(row.seconds * 0.5 + row.seconds, line.QueueRemainingSeconds, 1e-6, row.name + ": the waiting order keeps its full time");
                Assert.AreEqual(1, line.Tick(row.seconds * 0.5), row.name + ": delivered at the halved time");
            }
        }

        [Test]
        public void Queue_Unlimited_ResourcesAreTheOnlyLimit()
        {
            BaseController b = NewBase("Tank");
            GrantFor(sdkfz, 30);
            Queue(b, sdkfz, 30);
            Assert.AreEqual(30, UnitProductionRules.GetQueue(b).Count);
            Assert.AreEqual(30 * 360.0, UnitProductionRules.GetQueue(b).QueueRemainingSeconds, 1e-6, "30 x 6 minutes");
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
        public void Formation_EachGroupMarchesAsOne_AtItsOwnPace_SpacingKept()
        {
            BaseController b = NewBase("Tank");
            GrantFor(sdkfz, 8);
            GrantFor(m40, 4);
            Queue(b, sdkfz, 8);
            Queue(b, m40, 4);
            Assert.AreEqual(12, Produce(UnitProductionRules.GetQueue(b)));
            Run(40f);
            TroopGroups.Group sg = TroopGroups.Groups.Single(x => x.Kind == sdkfz);
            TroopGroups.Group mg = TroopGroups.Groups.Single(x => x.Kind == m40);
            UnitSelectionController s = NewSelection();
            s.SelectGroup(sg);
            s.SelectGroup(mg, true);
            Vector3 destination = b.transform.position + new Vector3(0f, 0f, -25f);
            Assert.IsTrue(s.CommandMove(destination));
            GroupMovement.Formation fs = GroupMovement.FormationOf(sg.Members[0]);
            GroupMovement.Formation fm = GroupMovement.FormationOf(mg.Members[0]);
            Assert.IsNotNull(fs);
            Assert.IsNotNull(fm);
            Assert.IsTrue(sg.Members.All(m => GroupMovement.FormationOf(m) == fs), "every Sd.Kfz. 234/4 in one formation");
            Assert.IsTrue(mg.Members.All(m => GroupMovement.FormationOf(m) == fm), "every M40 in one formation");
            Assert.AreEqual(1.8f * GroupMovement.CruiseFactor, fs.CruiseSpeed, 1e-4f, "Sd.Kfz. 234/4 pace");
            Assert.AreEqual(0.8f * GroupMovement.CruiseFactor, fm.CruiseSpeed, 1e-4f, "M40 pace");
            for (int i = 0; i < 4000 && (GroupMovement.FormationOf(sg.Members[0]) != null || GroupMovement.FormationOf(mg.Members[0]) != null); i++) Run(0.25f);
            Assert.IsNull(GroupMovement.FormationOf(sg.Members[0]), "Sd.Kfz. group arrived");
            Assert.IsNull(GroupMovement.FormationOf(mg.Members[0]), "M40 group arrived");
            var points = sg.Members.Concat(mg.Members).Select(m => m.transform.position).ToList();
            foreach (Vector3 p in points) Assert.Less(Flat(p - destination), 9f);
            // 2026-12-10 compact spacing: each vehicle within GroundMover's 0.06 arrival tolerance of its slot, slots PitchFor apart.
            Assert.IsTrue(NoneCloser(points, GroupFormation.PitchFor(sg.Members.Concat(mg.Members).ToList()) - 0.13f, out string detail), "formation spacing kept: " + detail);
            foreach (GroundUnit m in sg.Members.Concat(mg.Members)) Assert.AreEqual(0, m.Weapon.ShotsFired, "nothing to shoot at on the march");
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
                var types = new List<TroopBaseType>();
                UnitEligibilityTable.Current.GetEligible(d, types);
                CollectionAssert.AreEquivalent(TankModelBuilder.PanzerEligibleBaseTypes, types, d.displayName);
            }
        }

        // ------------------------------------------------------------ menu

        [Test]
        public void Menu_Cards_ShowEveryRequiredStatistic()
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
                Assert.AreEqual(n.ToUpperInvariant(), c.title, n + ": name");
                Assert.AreSame(d.artwork, c.preview, n + ": model image");
                CollectionAssert.AreEqual(
                    BaseMenuUnitProductionOption.CardStatLabels.Concat(BaseMenuUnitProductionOption.HeavyCardExtraLabels)
                        .Concat(new[] { BaseMenuUnitProductionOption.PiecesPerGroupLabel }).ToArray(),
                    rows.Where(r => r.Key != "Availability").Select(r => r.Key).ToArray(), n + ": the standard rows, in order");
                Assert.AreEqual(A(row.mp) + " / " + A(Bal(ResourceType.Military)), Value("MP"), n);
                Assert.AreEqual(A(row.iron) + " / " + A(Bal(ResourceType.Iron)), Value("Iron"), n);
                Assert.AreEqual(A(row.al) + " / " + A(Bal(ResourceType.Aluminium)), Value("Aluminium"), n);
                Assert.AreEqual(row.time, Value("Production time"), n);
                Assert.AreEqual(row.target == UnitDomain.Rail ? TankModelBuilder.AntiRailEffectiveText : TankModelBuilder.AntiBoatEffectiveText, Value("Effective against"), n);
                string prefix = row.target == UnitDomain.Rail ? BaseMenuUnitProductionOption.RailDamagePrefix : BaseMenuUnitProductionOption.NavalDamagePrefix;
                Assert.AreEqual($"{prefix} {A((long)row.firepower)}", Value("Damage"), n + ": firepower against its only category");
                Assert.AreEqual(row.armour.ToString("0.##"), Value("Armour"), n);
                Assert.AreEqual(A(row.fuel) + " / " + A(Bal(ResourceType.Fuel)), Value("Fuel per piece"), n);
                Assert.AreEqual(row.range.ToString("0.#"), Value("Weapon range"), n);
                Assert.AreEqual(row.sight.ToString("0.#"), Value("Sight range"), n);
                Assert.AreEqual(row.speed.ToString("0.0#"), Value("Speed"), n);
                Assert.AreEqual(row.reload.ToString("0.##") + " s", Value("Reload"), n);
                Assert.AreEqual(row.group.ToString(), Value(BaseMenuUnitProductionOption.PiecesPerGroupLabel), n);
                StringAssert.DoesNotContain(BaseMenuUnitProductionOption.HoldsFireNote, c.description, n);
                StringAssert.DoesNotContain("UNRESOLVED", string.Join("|", rows.Select(r => r.Value)), n);
            }
        }

        // ------------------------------------------------------------ earlier rows preserved

        [Test]
        public void EarlierRows_Unchanged_NeverEngageTrainsOrBoats_SameCards()
        {
            BaseController b = NewBase("Tank");
            var rows = new List<KeyValuePair<string, string>>();
            List<UnitDefinition> catalog = UnitCatalog.Load().units;
            Assert.AreEqual(33, catalog.Count, "29 earlier troops + the 4 new vehicles (no duplicates)");
            Assert.AreEqual(catalog.Count, catalog.Select(u => u.unitId).Distinct().Count());
            foreach (UnitDefinition d in catalog.Where(u => !All.Contains(u)))
            {
                string n = d.displayName;
                Assert.IsFalse(d.IsRailOrNavalSpecialist, n);
                Assert.IsFalse(d.Engages(UnitDomain.Rail), n + ": masks unchanged");
                Assert.IsFalse(d.Engages(UnitDomain.Naval), n);
                Assert.AreEqual(0f, d.firepowerVsRail, n);
                Assert.AreEqual(0f, d.firepowerVsNaval, n);
                Assert.AreEqual(UnitDomain.Ground, d.domain, n);
                Assert.IsTrue(d.Validate(out string error), n + ": " + error);
                Assert.IsTrue(UnitTargetClasses.IsClassified(d.unitId), n);
                BaseMenuUnitProductionOption.BuildContent(d, UnitProductionRules.Evaluate(b, d, resources), resources, "Base", "B1", null, rows);
                string damage = rows.Single(r => r.Key == "Damage").Value;
                StringAssert.DoesNotStartWith(BaseMenuUnitProductionOption.RailDamagePrefix, damage, n);
                StringAssert.DoesNotStartWith(BaseMenuUnitProductionOption.NavalDamagePrefix, damage, n);
            }

            // The Row 4 anti-air cards keep exactly their eight rows; their combat values are untouched.
            foreach (string id in new[] { "wirbelwind", "ostwind", "type98aa" })
            {
                UnitDefinition d = Catalog(id);
                BaseMenuUnitProductionOption.BuildContent(d, UnitProductionRules.Evaluate(b, d, resources), resources, "Base", "B1", null, rows);
                CollectionAssert.AreEqual(BaseMenuUnitProductionOption.CardStatLabels, rows.Where(r => r.Key != "Availability").Select(r => r.Key).ToArray(), d.displayName);
                Assert.AreEqual(UnitDomainMask.Air, d.engages, d.displayName);
            }

            Assert.AreEqual(350f, Catalog("wirbelwind").firepowerVsHelicopters);
            Assert.AreEqual(450f, def.firepower);
            Assert.AreEqual(2800f, Catalog("jagdtiger").firepower);
            Assert.AreEqual(1300f, Catalog("comet").firepower);
        }

        [Test]
        public void EarlierTroops_DoNotAttackTheNewVehicles_DifferentlyThanAnyArmouredVehicle()
        {
            // The new vehicles are ordinary ground targets (ArmouredVehicle) for every earlier weapon.
            UnitDefinition m10 = Catalog("m10wolverine"), wespe = Catalog("wespe");
            foreach (UnitDefinition d in All)
            {
                Assert.AreEqual(m10.FirepowerAgainstUnit(wespe), m10.FirepowerAgainstUnit(d), d.displayName + ": M10 treats it like any armoured vehicle");
                Assert.AreEqual(def.firepower, def.FirepowerAgainstUnit(d), d.displayName);
            }
        }
    }
}
