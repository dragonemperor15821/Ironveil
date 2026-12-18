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
    /// Panzerkampfwagen 35(t) and the shared unit framework: definition values, the central base-type eligibility table
    /// (no charge and no queue at ineligible bases, checked for every base foundation), exact cost deduction, the 55 s
    /// production timer, turret independence, combat (range, sight, hostility, 450 damage), movement, formation geometry,
    /// prefab hierarchy and the Row 3 Box 1 menu placement. Edit mode: units are ticked through UnitSystemDriver.Tick.
    /// </summary>
    public class PanzerkampfwagenTests
    {
        private const string ConfigPath = "Assets/Data/Economy/HomeBaseResourceConfig.asset";
        private const string DefinitionPath = "Assets/Data/Units/WW2/Light Tanks/Panzerkampfwagen 35t.asset";
        private const string PrefabPath = "Assets/Prefabs/Units/WW2/Light Tanks/Panzerkampfwagen 35(t).prefab";
        private const string FoundationDir = "Assets/Prefabs/BaseFoundations/";

        private static readonly string[] AllFoundationTypes =
            { "Tank", "Heli", "Air", "Naval", "Rail", "Heli Naval", "Heli Rail", "Air Naval", "Air Rail" };
        private static readonly string[] HeliTypes = { "Heli", "Heli Naval", "Heli Rail" };

        private readonly List<Object> created = new List<Object>();
        private ConstructionSettings settings;
        private ResourceManager resources;
        private UnitDefinition def;
        private int nextX;

        [SetUp]
        public void SetUp()
        {
            settings = Resources.Load<ConstructionSettings>(ConstructionSettings.ResourcePath);
            def = AssetDatabase.LoadAssetAtPath<UnitDefinition>(DefinitionPath);
            Assert.IsNotNull(def, "definition asset built by TankModelBuilder");
            UnitRegistry.Clear();
            UnitEligibilityTable.Override = null;
            // Edit mode has no terrain and no Home Base: a flat test world, and the Home Base Group Limit (9 x 5 = 45 troops).
            GroundNavigation.TestWorld = new GroundNavigation.TestWorldOverride();
            GroundNavigation.Invalidate();
            TroopGroups.Clear();
            TroopGroups.GroupLimitOverride = PlayerLimitRules.HomeBaseGroupLimit;
            nextX = 0;
        }

        [TearDown]
        public void TearDown()
        {
            UnitEligibilityTable.Override = null;
            foreach (GroundUnit u in Object.FindObjectsByType<GroundUnit>(FindObjectsInactive.Include)) created.Add(u.gameObject);
            foreach (ResourceManager m in Object.FindObjectsByType<ResourceManager>(FindObjectsInactive.Include)) created.Add(m.gameObject);
            foreach (BuildingInstance b in Object.FindObjectsByType<BuildingInstance>(FindObjectsInactive.Include))
                if (b.transform.parent == null) created.Add(b.gameObject);
            foreach (Object o in created) if (o != null) Object.DestroyImmediate(o);
            created.Clear();
            UnitRegistry.Clear();
            TroopGroups.Clear();
            TroopGroups.GroupLimitOverride = null;
            GroundNavigation.TestWorld = null;
            GroundNavigation.Invalidate();
        }

        // ------------------------------------------------------------ helpers

        private void UseProjectResources()
        {
            resources = ResourceManager.GetOrCreate();
            created.Add(resources.gameObject);
            Assert.IsTrue(resources.Initialize(AssetDatabase.LoadAssetAtPath<HomeBaseResourceConfig>(ConfigPath)), resources.LastError);
        }

        private BaseController NewBase(string type, string owner = BaseController.PlayerOwnerId)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(FoundationDir + type + " Foundation.prefab");
            Assert.IsNotNull(prefab, type);
            GameObject root = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
            created.Add(root);
            root.transform.position = new Vector3(120f * nextX++, 0f, 0f);
            root.transform.localScale = Vector3.one * 6.5f;
            BaseController c = root.AddComponent<BaseController>();
            c.InitializeIdentity("BASE_" + type.Replace(" ", "_").ToUpperInvariant() + "_" + nextX, type + " Base");
            Assert.AreEqual(BaseConstruction.InitResult.Initialised, BaseConstruction.InitialiseBase(c, settings, null, out string e), e);
            c.SetOwner(owner);
            return c;
        }

        private GroundUnit Spawn(string owner, Vector3 position, float yaw = 0f) => Spawn(def, owner, position, yaw);

        private GroundUnit Spawn(UnitDefinition d, string owner, Vector3 position, float yaw = 0f)
        {
            GameObject go = Object.Instantiate(d.prefab, position, Quaternion.Euler(0f, yaw, 0f));
            created.Add(go);
            GroundUnit u = go.GetComponent<GroundUnit>();
            u.Initialize(d, owner);
            return u;
        }

        /// <summary>
        /// TEST FIXTURE ONLY (never game data): a copy of the 35(t) whose reload is UNRESOLVED, to prove the shared weapon
        /// rule that a unit without a confirmed reload never fires (no placeholder cadence).
        /// </summary>
        private UnitDefinition UnresolvedReloadCopy()
        {
            UnitDefinition d = Object.Instantiate(def);
            d.unresolvedSpecs |= UnitSpecField.Reload;
            d.reloadSeconds = 0f;
            created.Add(d);
            return d;
        }

        private long Bal(ResourceType r) { Assert.IsTrue(resources.TryGetBalance(r, out long v)); return v; }

        private static void Run(float seconds, float step = 0.05f)
        {
            for (float t = 0f; t < seconds; t += step) UnitSystemDriver.Tick(step);
        }

        // ------------------------------------------------------------ definition

        [Test]
        public void Definition_HasTheSpecifiedValues()
        {
            Assert.AreEqual("Panzerkampfwagen 35(t)", def.displayName);
            Assert.AreEqual(300000, def.CostOf(ResourceType.Iron));
            Assert.AreEqual(15000, def.CostOf(ResourceType.Aluminium));
            Assert.AreEqual(12, def.CostOf(ResourceType.Military), "MP 12 = 12 Military per tank");
            Assert.AreEqual(20, def.CostOf(ResourceType.Fuel), "Fuel 20 per tank");
            Assert.AreEqual(4, def.costs.Count);
            Assert.AreEqual(55f, def.productionSeconds);
            Assert.AreEqual(450f, def.firepower);
            Assert.AreEqual(100f, def.armour);
            Assert.AreEqual(100f, def.MaxHealth, "armour is the hit-point pool");
            Assert.AreEqual(8f, def.weaponRangeSC);
            Assert.AreEqual(9f, def.sightRangeSC);
            Assert.AreEqual(1f, def.speedSC);
            // Reload 3 s (user decision 2026-12-03); group size 5, mixed groups (user table 2026-12-03). Not supplied: firepower vs base, unresolved and held at 0.
            Assert.AreEqual(3f, def.reloadSeconds);
            Assert.IsTrue(def.CanFire);
            Assert.AreEqual(UnitSpecField.FirepowerVsBase, def.unresolvedSpecs, "group size confirmed 2026-12-03 (mixed groups of 5); firepower vs base never supplied");
            Assert.AreEqual(0f, def.firepowerVsBase);
            Assert.AreEqual(5, def.groupSize);
            Assert.IsFalse(def.dedicatedGroups, "mixed groups");
            Assert.IsTrue(def.CanBeProduced, "every production field is confirmed");
            Assert.AreEqual(BaseMenuCategory.Light, def.menuCategory);
            Assert.AreEqual(1, def.menuBox);
            Assert.AreSame(AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath), def.prefab);
            Assert.IsNotNull(def.artwork);
            Assert.IsTrue(def.Validate(out string error), error);
            Assert.AreEqual("WW2 · Ground Troops · Light Tanks", def.CategoryPath);
        }

        [Test]
        public void Catalog_ListsTheUnit_Once()
        {
            UnitCatalog catalog = UnitCatalog.Load();
            Assert.IsNotNull(catalog);
            Assert.AreEqual(1, catalog.units.Count(u => u == def));
            Assert.IsTrue(catalog.Validate(out string error), error);
        }

        [Test]
        public void Menu_PlacesTheUnitAtRow3Box1()
        {
            var layout = new BaseMenuGridLayout();
            Assert.IsTrue(BaseMenuUnitProductionOption.ResolveCell(layout, def, out int row, out int column));
            Assert.AreEqual(2, row, "Row 3 (index 2)");
            Assert.AreEqual(BaseMenuCategory.Light, layout.rows[row].category);
            Assert.AreEqual(layout.rows[row].firstSlotColumn, column, "Box 1 = first slot after the folder");
        }

        // ------------------------------------------------------------ eligibility

        [Test]
        public void BaseTypes_ParseEveryFoundationType()
        {
            foreach (string type in AllFoundationTypes)
            {
                Assert.IsTrue(TroopBaseTypes.TryParse(type, out TroopBaseType t), type);
                Assert.AreEqual(type, TroopBaseTypes.BaseTypeName(t));
            }

            Assert.IsTrue(TroopBaseTypes.TryParse("Air Heli Base", out TroopBaseType airHeli));
            Assert.AreEqual(TroopBaseType.AirHeli, airHeli);
            Assert.IsFalse(TroopBaseTypes.TryParse("Castle", out _));
            Assert.AreEqual(10, TroopBaseTypes.All.Length);
        }

        [Test]
        public void Eligibility_Panzer_EveryBaseTypeExceptHeliTypes()
        {
            UnitEligibilityTable table = UnitEligibilityTable.Current;
            Assert.IsNotNull(table, "Resources/IronveilUnitEligibility");
            Assert.IsTrue(table.Validate(out string error), error);
            var expected = new[] { TroopBaseType.Tank, TroopBaseType.Air, TroopBaseType.Naval, TroopBaseType.Rail, TroopBaseType.AirNaval, TroopBaseType.AirRail };
            foreach (TroopBaseType t in TroopBaseTypes.All)
                Assert.AreEqual(expected.Contains(t), UnitEligibility.IsEligible(def, t), t.ToString());
            Assert.IsFalse(UnitEligibility.IsEligible(def, TroopBaseType.AirHeli), "Air Heli is a Heli-type base");
        }

        [Test]
        public void Eligibility_IsSeparateFromStatistics_AndFailsClosed()
        {
            var empty = ScriptableObject.CreateInstance<UnitEligibilityTable>();
            created.Add(empty);
            UnitEligibilityTable.Override = empty;
            foreach (TroopBaseType t in TroopBaseTypes.All)
                Assert.IsFalse(UnitEligibility.IsEligible(def, t), "a unit without rules is produced nowhere");

            // A different rule set changes eligibility without touching the definition (e.g. a Heli-only unit).
            empty.entries.Add(new UnitEligibilityTable.Entry { unit = def, eligibleBaseTypes = new List<TroopBaseType> { TroopBaseType.Heli } });
            Assert.IsTrue(UnitEligibility.IsEligible(def, TroopBaseType.Heli));
            Assert.IsFalse(UnitEligibility.IsEligible(def, TroopBaseType.Tank));
            Assert.IsFalse(UnitEligibility.IsEligible(def, TroopBaseType.HeliNaval), "hybrids follow their own rules");
        }

        [Test]
        public void Production_EveryFoundation_HeliRefusedWithoutChargeOrQueue_OthersAvailable()
        {
            UseProjectResources();
            foreach (string type in AllFoundationTypes)
            {
                BaseController b = NewBase(type);
                long iron = Bal(ResourceType.Iron), al = Bal(ResourceType.Aluminium), mp = Bal(ResourceType.Military), fuel = Bal(ResourceType.Fuel);
                bool heli = HeliTypes.Contains(type);
                UnitProductionResult r = UnitProductionRules.TryStartOnLine(b, def);
                if (heli)
                {
                    Assert.AreEqual(UnitProductionResult.BaseTypeNotAllowed, r, type);
                    Assert.AreEqual(iron, Bal(ResourceType.Iron), type);
                    Assert.AreEqual(al, Bal(ResourceType.Aluminium), type);
                    Assert.AreEqual(mp, Bal(ResourceType.Military), type);
                    Assert.AreEqual(fuel, Bal(ResourceType.Fuel), type);
                    Assert.IsNull(UnitProductionRules.GetQueue(b), $"{type}: no queue entry");
                    Assert.IsFalse(UnitProductionRules.IsBaseTypeAllowed(b, def));
                }
                else
                {
                    Assert.AreEqual(UnitProductionResult.Started, r, type);
                    Assert.AreEqual(1, UnitProductionRules.GetQueue(b).Count, type);
                    UnitProductionRules.GetQueue(b).CancelAll(); // refund, keep balances for the next base
                    Assert.AreEqual(iron, Bal(ResourceType.Iron), $"{type}: refunded");
                }
            }
        }

        [Test]
        public void Production_HeliBase_RefusedEvenWhenOwnedAndRich_BeforeOwnershipCheck()
        {
            UseProjectResources();
            BaseController heli = NewBase("Heli", "ENEMY_1");
            Assert.AreEqual(UnitProductionResult.BaseTypeNotAllowed, UnitProductionRules.Evaluate(heli, def).status,
                "eligibility is checked before ownership");
        }

        [Test]
        public void Production_DeductsExactCosts_ThenCompletesAfter55Seconds()
        {
            UseProjectResources();
            BaseController b = NewBase("Tank");
            long iron = Bal(ResourceType.Iron), al = Bal(ResourceType.Aluminium), mp = Bal(ResourceType.Military), fuel = Bal(ResourceType.Fuel);
            Assert.AreEqual(UnitProductionResult.Started, UnitProductionRules.TryStartOnLine(b, def));
            Assert.AreEqual(iron - 300000, Bal(ResourceType.Iron));
            Assert.AreEqual(al - 15000, Bal(ResourceType.Aluminium));
            Assert.AreEqual(mp - 12, Bal(ResourceType.Military));
            Assert.AreEqual(fuel - 20, Bal(ResourceType.Fuel));

            BaseUnitProduction queue = UnitProductionRules.GetQueue(b);
            Assert.AreEqual(0, queue.Tick(54.9), "not finished before 55 s");
            Assert.AreEqual(1, queue.Count);
            Assert.AreEqual(0.1, queue.CurrentRemainingSeconds, 1e-6);
            Assert.AreEqual(1, queue.Tick(0.1), "finished at 55 s");
            Assert.AreEqual(0, queue.Count);
            Assert.AreEqual(1, UnitRegistry.Count);
            GroundUnit unit = UnitRegistry.All[0];
            Assert.AreEqual(UnitState.Deploying, unit.State, "not commandable until deployed");
            Assert.IsFalse(unit.IsSelectable);
            Assert.AreSame(b, unit.HomeBase);
            Assert.AreEqual(BaseController.PlayerOwnerId, unit.OwnerId);
            Assert.AreEqual(iron - 300000, Bal(ResourceType.Iron), "completion charges nothing more");
        }

        [Test]
        public void Production_InsufficientResources_NoChargeNoQueue()
        {
            UseProjectResources();
            BaseController b = NewBase("Tank");
            Assert.IsTrue(resources.TrySpend(ResourceType.Fuel, Bal(ResourceType.Fuel) - 19, out _));
            long iron = Bal(ResourceType.Iron);
            UnitProductionQuote q = UnitProductionRules.Evaluate(b, def);
            Assert.AreEqual(UnitProductionResult.InsufficientResources, q.status);
            Assert.AreEqual(ResourceType.Fuel, q.missing.Single().Key);
            Assert.AreEqual(1, q.missing.Single().Value);
            Assert.AreEqual(UnitProductionResult.InsufficientResources, UnitProductionRules.TryStartOnLine(b, def));
            Assert.AreEqual(iron, Bal(ResourceType.Iron));
            Assert.IsNull(UnitProductionRules.GetQueue(b));
        }

        [Test]
        public void Production_NotOwned_AndStaleMenuView()
        {
            UseProjectResources();
            Assert.AreEqual(UnitProductionResult.NotOwned, UnitProductionRules.TryStartOnLine(NewBase("Tank", "ENEMY_1"), def));
            BaseController b = NewBase("Tank");
            Assert.AreEqual(UnitProductionResult.Started, UnitProductionRules.TryStartOnLine(b, def));
            Assert.AreEqual(UnitProductionResult.StaleRequest, UnitProductionRules.TryStartOnLine(b, def, expectedQueued: 0), "stale menu view");
            Assert.AreEqual(UnitProductionResult.Started, UnitProductionRules.TryStartOnLine(b, def, expectedQueued: 1));
            Assert.AreEqual(2, UnitProductionRules.GetQueue(b).Count);
        }

        [Test]
        public void Production_OwnershipLoss_CancelsAndRefunds()
        {
            UseProjectResources();
            BaseController b = NewBase("Tank");
            long iron = Bal(ResourceType.Iron);
            Assert.AreEqual(UnitProductionResult.Started, UnitProductionRules.TryStartOnLine(b, def));
            b.SetOwner("ENEMY_1");
            Assert.AreEqual(0, UnitProductionRules.GetQueue(b).Count);
            Assert.AreEqual(iron, Bal(ResourceType.Iron));
        }

        // ------------------------------------------------------------ prefab

        [Test]
        public void Prefab_HasIndependentHullTurretGunAndRunningGear()
        {
            GameObject asset = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath);
            GameObject prefab = Object.Instantiate(asset);
            created.Add(prefab);
            Transform root = prefab.transform;
            Transform model = root.Find("Model");
            Transform hull = model.Find("Hull");
            Transform gear = hull.Find("Running Gear");
            Transform turret = hull.Find("Turret");
            Transform gun = turret.Find("Gun");
            Transform muzzle = gun.Find("Muzzle");
            Assert.IsNotNull(gear);
            Assert.IsNotNull(muzzle);
            foreach (Transform t in new[] { hull, gear, turret, gun })
                Assert.IsTrue(t.GetComponent<MeshFilter>().sharedMesh.triangles.Length > 0, t.name);
            TurretAimer aimer = prefab.GetComponent<TurretAimer>();
            Assert.AreSame(turret, aimer.Turret);
            Assert.AreSame(gun, aimer.Gun);
            Assert.AreSame(muzzle, aimer.Muzzle);
            Assert.IsTrue(prefab.GetComponent<BoxCollider>().isTrigger);
            Assert.IsTrue(prefab.GetComponent<Rigidbody>().isKinematic);
            Assert.IsNull(prefab.GetComponentInChildren<UnityEngine.AI.NavMeshAgent>());

            // Proportions: 0.6 long, wider than tall is not required, length is the longest side; forward = +Z (muzzle ahead).
            Bounds b = new Bounds(root.position, Vector3.zero);
            foreach (Renderer r in prefab.GetComponentsInChildren<Renderer>()) b.Encapsulate(r.bounds);
            Assert.AreEqual(0.6f, b.size.z, 0.02f, "world length");
            Assert.Greater(b.size.z, b.size.x);
            Assert.AreEqual(0f, b.min.y, 0.01f, "pivot on the ground");
            Assert.Greater(muzzle.position.z, turret.position.z, "the gun points forward (+Z)");
            Assert.Greater(muzzle.position.z, 0.25f, "the muzzle is at the barrel tip");
        }

        // ------------------------------------------------------------ turret

        [Test]
        public void Turret_TraversesIndependently_HullUnchanged_GunFollows()
        {
            GroundUnit u = Spawn(BaseController.PlayerOwnerId, Vector3.zero);
            u.Weapon.enabled = false; // manual aim (the weapon would clear it without a target)
            TurretAimer aimer = u.Turret;
            Quaternion hull = u.transform.rotation;
            aimer.AimAt(new Vector3(5f, 0f, 0f)); // to the right
            UnitSystemDriver.Tick(0.5f);
            Assert.AreEqual(30f, aimer.LocalYaw, 0.5f, "rate limited: 60 deg/s");
            Run(2f);
            Assert.AreEqual(90f, aimer.LocalYaw, 1f);
            Assert.AreEqual(hull, u.transform.rotation, "the hull never turns to aim");
            Assert.AreEqual(0f, Vector3.Angle(aimer.FiringDirection, Vector3.right), 1.5f, "the gun points with the turret");
            Assert.AreEqual(0f, aimer.Gun.localEulerAngles.y, 0.01f, "the gun is fixed to the turret (no own traverse)");
            Assert.IsTrue(aimer.IsAimed(def.aimToleranceDegrees));
        }

        [Test]
        public void Turret_KeepsTargetWhileHullTurns()
        {
            GroundUnit u = Spawn(BaseController.PlayerOwnerId, Vector3.zero);
            u.Weapon.enabled = false;
            u.Turret.AimAt(new Vector3(0f, 0f, 5f));
            Run(0.5f);
            u.transform.rotation = Quaternion.Euler(0f, 40f, 0f); // hull turns underneath
            Run(1.5f);
            Assert.AreEqual(-40f, u.Turret.LocalYaw, 1f);
            Assert.AreEqual(0f, Vector3.Angle(u.Turret.FiringDirection, Vector3.forward), 1.5f);
        }

        // ------------------------------------------------------------ combat

        [Test]
        public void Combat_EngagesHostileInRange_450DamageKills()
        {
            GroundUnit me = Spawn(BaseController.PlayerOwnerId, Vector3.zero);
            GroundUnit enemy = Spawn("ENEMY_1", new Vector3(5f, 0f, 0f));
            enemy.Weapon.enabled = false; // the target does not shoot back
            int shots = 0;
            me.Weapon.Fired += (w, t, applied) => { shots++; Assert.AreEqual(100f, applied, "450 firepower, 100 hit points"); };
            Run(3f);
            Assert.AreEqual(1, shots);
            Assert.IsFalse(enemy.IsAlive);
            Assert.AreEqual(UnitState.Dead, enemy.State);
            Assert.AreEqual(1, UnitRegistry.Count, "the destroyed tank is removed");
        }

        [Test]
        public void Combat_FiresOnlyWhenAimed()
        {
            GroundUnit me = Spawn(BaseController.PlayerOwnerId, Vector3.zero);
            GroundUnit enemy = Spawn("ENEMY_1", new Vector3(0f, 0f, -5f)); // behind: 180 deg traverse = 3 s
            enemy.Weapon.enabled = false;
            UnitSystemDriver.Tick(0.3f);
            Run(1f);
            Assert.AreEqual(0, me.Weapon.ShotsFired, "turning, not yet aimed");
            Assert.AreSame(enemy, me.Weapon.Target);
            Run(3f);
            Assert.AreEqual(1, me.Weapon.ShotsFired);
            float d = Vector3.Distance(me.Turret.MuzzlePosition, me.transform.position);
            Assert.Greater(d, 0.1f, "shots start at the muzzle, not the hull centre");
        }

        [Test]
        public void Combat_UnresolvedReload_TracksButHoldsFire()
        {
            UnitDefinition unresolved = UnresolvedReloadCopy();
            Assert.IsFalse(unresolved.CanFire);
            Assert.IsTrue(def.CanFire, "the real 35(t) reload is confirmed (3 s)");
            GroundUnit me = Spawn(unresolved, BaseController.PlayerOwnerId, Vector3.zero);
            GroundUnit enemy = Spawn("ENEMY_1", new Vector3(5f, 0f, 0f));
            enemy.Weapon.enabled = false;
            Run(6f);
            Assert.AreSame(enemy, me.Weapon.Target, "acquired and tracked");
            Assert.AreEqual(90f, me.Turret.LocalYaw, 1f, "the turret aims at it");
            Assert.AreEqual(0, me.Weapon.ShotsFired, "but never fires without a confirmed reload");
            Assert.AreEqual(100f, enemy.Health.CurrentHealth);
        }

        [Test]
        public void Combat_InSightButOutOfRange_IsNotATarget()
        {
            GroundUnit me = Spawn(BaseController.PlayerOwnerId, Vector3.zero);
            GroundUnit enemy = Spawn("ENEMY_1", new Vector3(8.5f, 0f, 0f));
            me.Mover.Stop();
            Run(3f);
            Assert.IsNull(me.Weapon.Target, "seen (sight 9), but not acquired beyond its firing range 8 (Fix 8)");
            Assert.AreEqual(0, me.Weapon.ShotsFired, "not within range 8");
            enemy.transform.position = new Vector3(7.5f, 0f, 0f);
            enemy.Weapon.enabled = false;
            Run(0.5f);
            Assert.AreSame(enemy, me.Weapon.Target, "acquired once in range");
            Run(2f);
            Assert.Greater(me.Weapon.ShotsFired, 0, "and fired at");
        }

        [Test]
        public void Combat_IgnoresOutOfSight_Neutral_AndOwnUnits()
        {
            GroundUnit me = Spawn(BaseController.PlayerOwnerId, Vector3.zero);
            Spawn("ENEMY_1", new Vector3(9.5f, 0f, 0f));
            Spawn(BaseController.NeutralOwnerId, new Vector3(3f, 0f, 0f));
            Spawn(BaseController.PlayerOwnerId, new Vector3(-3f, 0f, 0f));
            Run(4f);
            Assert.IsNull(me.Weapon.Target);
            Assert.AreEqual(0, me.Weapon.ShotsFired);
            Assert.IsFalse(UnitCombatRules.IsHostile("PLAYER", "PLAYER"));
            Assert.IsFalse(UnitCombatRules.IsHostile("PLAYER", BaseController.NeutralOwnerId));
            Assert.IsTrue(UnitCombatRules.IsHostile("PLAYER", "ENEMY_1"));
        }

        // ------------------------------------------------------------ movement

        [Test]
        public void Movement_TurnsTowardTravel_DrivesAtSpeed_StopsAtDestination()
        {
            GroundUnit u = Spawn(BaseController.PlayerOwnerId, Vector3.zero);
            Assert.IsTrue(u.CommandMove(new Vector3(4f, 0f, 0f)));
            Run(0.5f);
            Assert.Less(u.transform.position.x, 0.2f, "pivots before driving off at 90 deg");
            Run(1.5f);
            Vector3 to = new Vector3(4f, 0f, 0f) - u.transform.position;
            Assert.AreEqual(0f, Mathf.DeltaAngle(u.transform.eulerAngles.y, Mathf.Atan2(to.x, to.z) * Mathf.Rad2Deg), 1f, "hull faces the direction of travel");
            float x0 = u.transform.position.x;
            Run(1f);
            Assert.AreEqual(1f, u.transform.position.x - x0, 0.06f, "speed 1.0 SC = 1 unit/s");
            Run(5f);
            Assert.IsFalse(u.Mover.IsMoving);
            Assert.AreEqual(4f, u.transform.position.x, 0.07f);
            Assert.AreEqual(0f, u.transform.position.z, 0.07f);
        }

        [Test]
        public void Movement_DeployingUnitsRefuseOrders()
        {
            GroundUnit u = Spawn(BaseController.PlayerOwnerId, Vector3.zero);
            u.BeginDeployment(null, 0, new List<Vector3> { new Vector3(0f, 0f, 2f) }, 0f);
            Assert.IsFalse(u.CommandMove(new Vector3(3f, 0f, 0f)));
            Run(3f);
            Assert.AreEqual(UnitState.Ready, u.State, "ready after reaching the slot and facing out");
            Assert.IsTrue(u.CommandMove(new Vector3(3f, 0f, 0f)));
        }

        // ------------------------------------------------------------ deployment geometry

        [Test]
        public void Deployment_ExitRouteFollowsTheEntrance_OfEveryEligibleBaseType()
        {
            UseProjectResources();
            foreach (string type in AllFoundationTypes.Where(t => !HeliTypes.Contains(t)))
            {
                BaseController b = NewBase(type);
                b.transform.rotation = Quaternion.Euler(0f, 37f, 0f);
                Assert.IsTrue(UnitDeployment.TryGetExitRoute(b, def, out TroopExitRoute route), type);
                Vector3 front = b.transform.TransformDirection(b.GetComponent<BaseFoundation>().FrontLocal).normalized;
                Assert.AreEqual(0f, Vector3.Angle(route.forward, front), 0.1f, $"{type}: leaves along the entrance axis");
                Vector3 local = b.transform.InverseTransformPoint(route.spawn);
                Vector3 exitLocal = b.transform.InverseTransformPoint(route.exit);
                FlakArcLayout.Parameters p = b.GetComponent<BaseFoundation>().FlakLayout;
                Assert.AreEqual(p.centre.x, local.x, 1e-3f, $"{type}: centred in the gate");
                Assert.Greater(local.z - def.halfLength / 6.5f, p.frontLimitZ - 0.07f, $"{type}: rear against the gate doors");
                Assert.Greater(exitLocal.z - def.halfLength / 6.5f, p.frontLimitZ, $"{type}: fully outside at the exit point");
                Assert.Greater(Vector3.Dot(route.exit - route.spawn, route.forward), 0.5f);
            }
        }

        [Test]
        public void Deployment_FormationSlots_KeepTheLaneFree_NoOverlap_AdaptToOrientation()
        {
            UnitDeploymentSettings s = UnitDeploymentSettings.Current;
            var route = new TroopExitRoute { exit = new Vector3(10f, 0f, 5f), forward = new Vector3(0.6f, 0f, 0.8f) };
            route.right = Vector3.Cross(Vector3.up, route.forward);
            var slots = new List<Vector3>();
            UnitDeployment.BuildCandidates(route, s, slots);
            int primary = s.rows * s.columnsPerSide * 2;
            Assert.Greater(slots.Count, primary, "overflow positions exist");
            for (int i = 0; i < slots.Count; i++)
            {
                Vector3 d = slots[i] - route.exit;
                Assert.GreaterOrEqual(Mathf.Abs(Vector3.Dot(d, route.right)), s.laneHalfWidth, "the entrance lane stays free");
                Assert.Greater(Vector3.Dot(d, route.forward), 0f, "in front of the entrance");
                for (int j = 0; j < i; j++)
                    Assert.GreaterOrEqual(Vector3.Distance(slots[i], slots[j]), Mathf.Min(s.columnSpacing, s.rowSpacing) - 1e-3f, "no overlap");
            }

            // First slots are the nearest row, alternating sides.
            Assert.Greater(Vector3.Dot(slots[0] - route.exit, route.right), 0f);
            Assert.Less(Vector3.Dot(slots[1] - route.exit, route.right), 0f);
            Assert.AreEqual(s.firstRowOffset, Vector3.Dot(slots[0] - route.exit, route.forward), 1e-3f);
        }

        // ------------------------------------------------------------ repair hook

        [Test]
        public void Health_ImplementsTheRepairCraneContract()
        {
            GroundUnit u = Spawn(BaseController.PlayerOwnerId, Vector3.zero);
            IRepairableUnit r = u.Health;
            Assert.AreEqual(RepairUnitCategory.GroundTroop, r.Category);
            Assert.AreEqual(BaseController.PlayerOwnerId, r.OwnerId);
            u.Health.TakeDamage(60f, null);
            Assert.AreEqual(0.4f, r.HealthFraction, 1e-4f);
            r.Repair(0.25f);
            Assert.AreEqual(0.65f, r.HealthFraction, 1e-4f);
        }
    }
}
