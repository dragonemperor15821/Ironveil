using System.Collections.Generic;
using System.Linq;
using Ironveil.Economy;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace Ironveil.Units.Tests
{
    /// <summary>
    /// Row 3 "Light" (2026-12-03): the five boxes (Pz 35(t), BT-7, T-70, Tetrarch, Breda 501), specifications held as
    /// confirmed-or-UNRESOLVED (never placeholders), per-type group sizes (Breda 501 = 27) against the shared Group Limit,
    /// troop queueing in the shared 300-item queue with no queue fee, troop Half-Time Builds and the Box 10 window.
    /// </summary>
    public class Row3LightTroopsTests : UnitTestFixture
    {
        private const string BredaPath = "Assets/Data/Units/WW2/Light Troops/Breda 501.asset";
        private static readonly string[] PendingPaths =
        {
            "Assets/Data/Units/WW2/Light Tanks/BT-7.asset",
            "Assets/Data/Units/WW2/Light Tanks/T-70.asset",
            "Assets/Data/Units/WW2/Light Tanks/Tetrarch.asset",
        };

        private UnitDefinition breda;

        [SetUp]
        public void SetUpRow3()
        {
            breda = AssetDatabase.LoadAssetAtPath<UnitDefinition>(BredaPath);
            Assert.IsNotNull(breda, BredaPath);
        }

        private void GrantBredas(int n)
        {
            Grant(ResourceType.Iron, 95000L * n);
            Grant(ResourceType.Aluminium, 35000L * n);
            Grant(ResourceType.Military, 15L * n);
            Grant(ResourceType.Fuel, 15L * n);
        }

        private static void Kill(GroundUnit u) => u.Health.TakeDamage(1e6f, null);

        // ------------------------------------------------------------ catalog / boxes

        [Test]
        public void Catalog_FiveBoxesInOrder_NoPanhard_Valid()
        {
            UnitCatalog catalog = UnitCatalog.Load();
            Assert.IsTrue(catalog.Validate(out string error), error);
            List<UnitDefinition> row3 = catalog.units.Where(u => u.menuCategory == BaseMenuCategory.Light).OrderBy(u => u.menuBox).ToList();
            CollectionAssert.AreEqual(new[] { "Panzerkampfwagen 35(t)", "BT-7", "T-70", "Tetrarch", "Breda 501" }, row3.Select(u => u.displayName).ToArray());
            CollectionAssert.AreEqual(new[] { 1, 2, 3, 4, 5 }, row3.Select(u => u.menuBox).ToArray());
            Assert.IsFalse(catalog.units.Any(u => u.displayName.Contains("Panhard")));
            var layout = new BaseMenuGridLayout();
            var cells = new HashSet<(int, int)>();
            foreach (UnitDefinition u in row3)
            {
                Assert.IsTrue(BaseMenuUnitProductionOption.ResolveCell(layout, u, out int r, out int c), u.displayName);
                Assert.AreEqual(2, r, "Row 3");
                Assert.IsTrue(cells.Add((r, c)), "one unit per box");
                Assert.IsNotNull(u.prefab, u.displayName + " model registered");
                Assert.IsNotNull(u.prefab.GetComponent<GroundUnit>());
                Assert.IsNotNull(u.artwork, u.displayName + " artwork");
            }
        }

        /// <summary>The confirmed light-tank table (user, 2026-12-03): iron, aluminium, seconds, firepower, armour, range, sight, MP, fuel, speed.</summary>
        private static readonly (string path, long iron, long al, float t, float fp, float arm, float rng, float sight, long mp, long fuel, float spd, UnitSpecField unresolved)[] LightTankTable =
        {
            (DefinitionPath, 300000, 15000, 55f, 450f, 100f, 8f, 9f, 12, 20, 1.0f, UnitSpecField.FirepowerVsBase),
            ("Assets/Data/Units/WW2/Light Tanks/BT-7.asset", 325000, 18000, 55f, 500f, 90f, 8f, 10f, 13, 25, 1.5f, UnitSpecField.FirepowerVsBase | UnitSpecField.Reload),
            ("Assets/Data/Units/WW2/Light Tanks/T-70.asset", 350000, 18000, 60f, 550f, 115f, 8f, 9f, 14, 22, 1.1f, UnitSpecField.FirepowerVsBase | UnitSpecField.Reload),
            ("Assets/Data/Units/WW2/Light Tanks/Tetrarch.asset", 250000, 12000, 45f, 400f, 75f, 7f, 11f, 10, 15, 1.6f, UnitSpecField.FirepowerVsBase | UnitSpecField.Reload),
        };

        [Test]
        public void LightTanks_ConfirmedTable_Exact_MixedGroupsOf5_NoInventedValues()
        {
            foreach (var row in LightTankTable)
            {
                UnitDefinition d = AssetDatabase.LoadAssetAtPath<UnitDefinition>(row.path);
                Assert.IsNotNull(d, row.path);
                string n = d.displayName;
                Assert.AreEqual(row.unresolved, d.unresolvedSpecs, n + ": only the never-supplied fields are unresolved");
                Assert.AreEqual(row.iron, d.CostOf(ResourceType.Iron), n); Assert.AreEqual(row.al, d.CostOf(ResourceType.Aluminium), n);
                Assert.AreEqual(row.mp, d.CostOf(ResourceType.Military), n + " MP"); Assert.AreEqual(row.fuel, d.CostOf(ResourceType.Fuel), n + " Fuel");
                Assert.AreEqual(4, d.costs.Count, n);
                Assert.AreEqual(row.t, d.productionSeconds, n); Assert.AreEqual(row.fp, d.firepower, n); Assert.AreEqual(row.arm, d.armour, n);
                Assert.AreEqual(row.rng, d.weaponRangeSC, n); Assert.AreEqual(row.sight, d.sightRangeSC, n); Assert.AreEqual(row.spd, d.speedSC, 1e-6f, n);
                Assert.AreEqual(5, d.groupSize, n); Assert.AreEqual(5, d.OwnGroupSize, n);
                Assert.IsFalse(d.dedicatedGroups, n + " shares the mixed groups"); Assert.IsFalse(TroopGroups.HasOwnGroups(d), n);
                Assert.AreEqual(5, TroopGroups.GroupSizeOf(d), n);
                Assert.AreEqual(0f, d.firepowerVsBase, n + ": firepower vs base never supplied (0, unresolved)");
                if ((row.unresolved & UnitSpecField.Reload) != 0) { Assert.AreEqual(0f, d.reloadSeconds, n + ": reload never supplied"); Assert.IsFalse(d.CanFire, n + " holds fire"); }
                else { Assert.AreEqual(3f, d.reloadSeconds, n); Assert.IsTrue(d.CanFire, n); }
                Assert.IsTrue(d.Validate(out string e), n + ": " + e);
                Assert.IsTrue(d.CanBeProduced, n + " is producible (no SPECS PENDING)");
                Assert.IsNull(BaseMenuUnitProductionOption.PendingLabel(UnitProductionRules.Evaluate(NewBase("Tank"), d, resources).status), n + " box not pending");
            }

            Assert.IsTrue(breda.dedicatedGroups && breda.FormsDedicatedGroups, "Breda 501: dedicated groups of 27");
            Assert.AreEqual(UnitGroupSettings.Current.unitsPerGroup, 5, "the mixed group size is the global 5");
        }

        [Test]
        public void LightTanks_Eligibility_LightTankRule_HeliBasesRefused()
        {
            UnitDefinition pz = def;
            List<TroopBaseType> rule = UnitEligibilityTable.Current.Find(pz).eligibleBaseTypes;
            foreach (var row in LightTankTable)
            {
                UnitDefinition d = AssetDatabase.LoadAssetAtPath<UnitDefinition>(row.path);
                UnitEligibilityTable.Entry entry = UnitEligibilityTable.Current.Find(d);
                Assert.IsNotNull(entry, d.displayName + " has an eligibility entry");
                CollectionAssert.AreEquivalent(rule, entry.eligibleBaseTypes, d.displayName + " follows the light-tank rule of the 35(t)");
                CollectionAssert.DoesNotContain(entry.eligibleBaseTypes, TroopBaseType.Heli);
                CollectionAssert.DoesNotContain(entry.eligibleBaseTypes, TroopBaseType.HeliNaval);
                CollectionAssert.DoesNotContain(entry.eligibleBaseTypes, TroopBaseType.HeliRail);
            }

            CollectionAssert.AreEqual(new[] { TroopBaseType.Tank }, UnitEligibilityTable.Current.Find(breda).eligibleBaseTypes, "Breda: Tank Base only");
        }

        [Test]
        public void LightTanks_Produce_ExactDeduction_CorrectPrefab_RegisteredGrouped_CombatReady()
        {
            BaseController b = NewBase("Tank");
            foreach (var row in LightTankTable)
            {
                UnitDefinition d = AssetDatabase.LoadAssetAtPath<UnitDefinition>(row.path);
                Grant(ResourceType.Iron, row.iron); Grant(ResourceType.Aluminium, row.al); Grant(ResourceType.Military, row.mp); Grant(ResourceType.Fuel, row.fuel);
                long iron = Bal(ResourceType.Iron), al = Bal(ResourceType.Aluminium), mp = Bal(ResourceType.Military), fuel = Bal(ResourceType.Fuel);
                Assert.AreEqual(UnitProductionResult.Started, UnitProductionRules.TryStartOnLine(b, d), d.displayName);
                Assert.AreEqual(iron - row.iron, Bal(ResourceType.Iron), d.displayName); Assert.AreEqual(al - row.al, Bal(ResourceType.Aluminium));
                Assert.AreEqual(mp - row.mp, Bal(ResourceType.Military)); Assert.AreEqual(fuel - row.fuel, Bal(ResourceType.Fuel));
            }

            BaseUnitProduction line = UnitProductionRules.GetQueue(b);
            Assert.AreEqual(4, line.Count);
            Assert.AreEqual(55.0, line.CurrentRemainingSeconds, 1e-6, "35(t) first, 55 s");
            Assert.AreEqual(4, Produce(line));
            Assert.AreEqual(4, UnitRegistry.Count);
            Assert.AreEqual(1, TroopGroups.Groups.Count, "35(t), BT-7, T-70 and Tetrarch share ONE mixed group");
            Assert.AreEqual(4, TroopGroups.Groups[0].Count);
            Assert.IsNull(TroopGroups.Groups[0].Kind, "mixed group");
            foreach (var row in LightTankTable)
            {
                UnitDefinition d = AssetDatabase.LoadAssetAtPath<UnitDefinition>(row.path);
                GroundUnit u = UnitRegistry.All.Single(x => x.Definition == d);
                StringAssert.StartsWith(d.displayName, u.name);
                CollectionAssert.AreEquivalent(d.prefab.GetComponentsInChildren<MeshFilter>(true).Select(m => m.sharedMesh).ToArray(),
                    u.GetComponentsInChildren<MeshFilter>(true).Where(m => m.GetComponentInParent<RepairHealingIndicator>() == null && m.name != "Selection Ring").Select(m => m.sharedMesh).ToArray(),
                    d.displayName + " spawned from its own prefab (its own meshes)");
                Assert.AreEqual(d.armour, u.Health.MaxHealth, d.displayName);
                Assert.AreEqual(d.SpeedUnity, u.Mover.Speed, 1e-6f, d.displayName);
                Assert.AreEqual(BaseController.PlayerOwnerId, u.OwnerId);
                Assert.AreSame(b, u.HomeBase);
                Assert.AreSame(TroopGroups.Groups[0], TroopGroups.GroupOf(u));
                Assert.AreSame(d, u.Definition, d.displayName + ": the weapon fires only with a confirmed reload (UnitDefinition.CanFire)");
                Assert.IsNotNull(u.Turret, d.displayName + ": turret targeting");
            }
        }

        // ------------------------------------------------------------ Breda 501

        [Test]
        public void Breda_ConfirmedSpecification_Exact()
        {
            Assert.AreEqual(UnitSpecField.None, breda.unresolvedSpecs);
            Assert.AreEqual(95000, breda.CostOf(ResourceType.Iron));
            Assert.AreEqual(35000, breda.CostOf(ResourceType.Aluminium));
            Assert.AreEqual(15, breda.CostOf(ResourceType.Military), "MP 15");
            Assert.AreEqual(15, breda.CostOf(ResourceType.Fuel), "Fuel 15");
            Assert.AreEqual(4, breda.costs.Count);
            Assert.AreEqual(35f, breda.productionSeconds);
            Assert.AreEqual(5f, breda.firepower, "firepower vs troops");
            Assert.AreEqual(1250f, breda.firepowerVsBase);
            Assert.AreEqual(30f, breda.armour);
            Assert.AreEqual(10f, breda.weaponRangeSC);
            Assert.AreEqual(7f, breda.sightRangeSC);
            Assert.AreEqual(1.5f, breda.speedSC);
            Assert.AreEqual(5f, breda.reloadSeconds);
            Assert.AreEqual(27, breda.groupSize);
            Assert.AreEqual(27, breda.OwnGroupSize, "27 - never silently 5");
            Assert.AreEqual(27, TroopGroups.GroupSizeOf(breda));
            Assert.IsTrue(breda.CanBeProduced);
            Assert.IsTrue(breda.CanFire);
            Assert.IsTrue(breda.Validate(out string e), "range 10 above sight 7 is allowed as specified: " + e);
            Assert.AreEqual(5, BaseMenuUnitProductionOption.ListedBatches);
        }

        [Test]
        public void Breda_Eligibility_TankBaseOnly_OthersRefusedWithoutCharge()
        {
            UnitEligibilityTable table = UnitEligibilityTable.Current;
            Assert.IsTrue(table.Validate(out string error), error);
            Assert.IsNotNull(table.Find(breda));
            foreach (TroopBaseType t in TroopBaseTypes.All)
                Assert.AreEqual(t == TroopBaseType.Tank, UnitEligibility.IsEligible(breda, t), t.ToString());

            foreach (string type in new[] { "Heli", "Air", "Naval", "Rail", "Heli Naval", "Heli Rail", "Air Naval", "Air Rail" })
            {
                BaseController other = NewBase(type);
                long iron = Bal(ResourceType.Iron);
                Assert.AreEqual(UnitProductionResult.BaseTypeNotAllowed, UnitProductionRules.TryStartOnLine(other, breda), type);
                Assert.AreEqual(iron, Bal(ResourceType.Iron), type + ": nothing charged");
                Assert.IsNull(UnitProductionRules.GetQueue(other), type + ": nothing queued");
            }

            BaseController tank = NewBase("Tank");
            Assert.AreEqual(UnitProductionResult.Available, UnitProductionRules.Evaluate(tank, breda).status, "Tank Base: producible");

            // A unit without an entry still fails closed (production rules undecided).
            var empty = ScriptableObject.CreateInstance<UnitEligibilityTable>();
            created.Add(empty);
            UnitEligibilityTable.Override = empty;
            Assert.AreEqual(UnitProductionResult.ProductionRulesUndecided, UnitProductionRules.TryStartOnLine(tank, breda));
        }

        [Test]
        public void Breda_Production_ExactCosts_35Seconds_FiresWithConfirmedValues()
        {
            BaseController b = NewBase("Tank");
            AllowAtTank(breda);
            GrantBredas(1);
            long iron = Bal(ResourceType.Iron), al = Bal(ResourceType.Aluminium), mp = Bal(ResourceType.Military), fuel = Bal(ResourceType.Fuel);
            Assert.AreEqual(UnitProductionResult.Started, UnitProductionRules.TryStartOnLine(b, breda));
            Assert.AreEqual(iron - 95000, Bal(ResourceType.Iron));
            Assert.AreEqual(al - 35000, Bal(ResourceType.Aluminium));
            Assert.AreEqual(mp - 15, Bal(ResourceType.Military));
            Assert.AreEqual(fuel - 15, Bal(ResourceType.Fuel));
            BaseUnitProduction line = UnitProductionRules.GetQueue(b);
            Assert.AreEqual(0, line.Tick(34.9));
            Assert.AreEqual(1, line.Tick(0.1), "35 s");
            GroundUnit u = UnitRegistry.All.Single();
            Assert.AreSame(breda, u.Definition);
            Assert.AreEqual(30f, u.Health.MaxHealth);
            Assert.AreSame(breda, TroopGroups.GroupOf(u).Kind);
            Assert.AreEqual(27, TroopGroups.GroupOf(u).Size);

            // The existing damage system: one hit = firepower vs troops (5), cadence = the confirmed 5 s reload.
            var far = new Vector3(5000f, 0f, 5000f);
            GroundUnit gunner = Object.Instantiate(breda.prefab, far, Quaternion.identity).GetComponent<GroundUnit>();
            created.Add(gunner.gameObject);
            gunner.Initialize(breda, BaseController.PlayerOwnerId);
            GroundUnit enemy = Object.Instantiate(breda.prefab, far + new Vector3(3f, 0f, 0f), Quaternion.identity).GetComponent<GroundUnit>();
            created.Add(enemy.gameObject);
            enemy.Initialize(breda, "ENEMY_1");
            enemy.Weapon.enabled = false;
            for (int i = 0; i < 200 && gunner.Weapon.ShotsFired == 0; i++) UnitSystemDriver.Tick(0.05f); // turret traverse
            Assert.AreEqual(1, gunner.Weapon.ShotsFired);
            // Combat Visuals Stage 2: the shell flies, then the damage is applied on arrival (the reload runs meanwhile).
            float flight = 0f;
            for (int i = 0; i < 40 && gunner.Weapon.ShotsLanded == 0; i++) { UnitSystemDriver.Tick(0.05f); flight += 0.05f; }
            Assert.AreEqual(1, gunner.Weapon.ShotsLanded);
            Assert.AreEqual(25f, enemy.Health.CurrentHealth, 0.001f, "30 armour - 5 firepower vs troops");
            Run(4.9f - flight, 0.05f);
            Assert.AreEqual(1, gunner.Weapon.ShotsFired, "reload 5 s");
            Run(0.2f, 0.05f);
            Assert.AreEqual(2, gunner.Weapon.ShotsFired);
            for (int i = 0; i < 40 && gunner.Weapon.ShotsLanded < 2; i++) UnitSystemDriver.Tick(0.05f);
            Assert.AreEqual(20f, enemy.Health.CurrentHealth, 0.001f);
        }

        // ------------------------------------------------------------ group sizes

        [Test]
        public void GroupSize_Breda27_OwnGroups_SharedLimit_PauseAndResume()
        {
            TroopGroups.GroupLimitOverride = 1;
            BaseController b = NewBase("Tank");
            AllowAtTank(breda);
            GrantBredas(28);
            Queue(b, breda, 28);
            BaseUnitProduction line = UnitProductionRules.GetQueue(b);
            Assert.AreEqual(27, Produce(line), "27 Bredas fill ONE group of the Group Limit 1");
            Assert.AreEqual(BaseUnitProduction.ProductionState.WaitingForCapacity, line.State);
            Assert.AreEqual(1, line.Count, "the 28th waits, still queued and paid");
            Assert.AreEqual(1, TroopGroups.Groups.Count);
            Assert.AreEqual(27, TroopGroups.Groups[0].Count);
            Assert.AreSame(breda, TroopGroups.Groups[0].Kind);
            Assert.AreEqual(0, TroopGroups.AvailableFor(breda));

            Kill(UnitRegistry.All.First());
            Assert.AreEqual(1, TroopGroups.AvailableFor(breda), "a lost troop frees its place");
            Assert.AreEqual(1, Produce(line), "resumes on its own");
            Assert.AreEqual(0, line.Count);
            Assert.AreEqual(27, TroopGroups.Groups[0].Count);
        }

        [Test]
        public void GroupSize_MixedKinds_NeverShareAGroup_DefaultTroopsUnchanged()
        {
            UnitDefinition light = TestTroop("Default Tank", 1000, 1f); // unresolved group size: the global 5
            Assert.AreEqual(5, TroopGroups.GroupSizeOf(light));
            Assert.AreEqual(5, TroopGroups.GroupSizeOf(def), "35(t): mixed groups of the global 5");
            TroopGroups.GroupLimitOverride = 2;
            object[] t = Enumerable.Range(0, 40).Select(_ => new object()).ToArray();

            // One default group (5) + one Breda group (27) = the Group Limit 2.
            for (int i = 0; i < 5; i++) Assert.IsTrue(TroopGroups.TryReserve(t[i], light));
            for (int i = 5; i < 32; i++) Assert.IsTrue(TroopGroups.TryReserve(t[i], breda), "Breda " + (i - 4));
            Assert.AreEqual(2, TroopGroups.GroupsInUse);
            Assert.IsFalse(TroopGroups.TryReserve(t[32], light), "a 6th default troop needs a 3rd group");
            Assert.IsFalse(TroopGroups.TryReserve(t[33], breda), "a 28th Breda needs a 3rd group");
            Assert.AreEqual(0, TroopGroups.AvailableFor(light));
            TroopGroups.ReleaseReservation(t[5]);
            Assert.AreEqual(1, TroopGroups.AvailableFor(breda));
            Assert.AreEqual(0, TroopGroups.AvailableFor(light), "a free Breda place is not a default place");
            Assert.IsTrue(TroopGroups.TryReserve(t[33], breda));

            // Only default troops: exactly the original rule (Group Limit x 5).
            TroopGroups.Clear();
            TroopGroups.GroupLimitOverride = 9;
            for (int i = 0; i < 40; i++) Assert.IsTrue(TroopGroups.TryReserve(t[i], light));
            Assert.AreEqual(45, TroopGroups.Capacity);
            Assert.AreEqual(5, TroopGroups.Available);
            Assert.AreEqual(TroopGroups.Capacity - TroopGroups.Occupied, TroopGroups.AvailableFor(light));
            Assert.AreEqual(5, TroopGroups.AvailableFor(def));
            Assert.AreEqual(27, TroopGroups.AvailableFor(breda), "8 of 9 groups in use: one whole group is free for 27 Bredas");
        }

        [Test]
        public void GroupSize_Admit_KeepsKindsApart_InRealDeployments()
        {
            TroopGroups.GroupLimitOverride = 3;
            BaseController b = NewBase("Tank");
            UnitDefinition light = TestTroop("Default Tank", 1000, 1f);
            AllowAtTank(breda, light);
            GrantBredas(3);
            Grant(ResourceType.Iron, 10000);
            Queue(b, light, 2);
            Queue(b, breda, 3);
            Queue(b, light, 2);
            BaseUnitProduction line = UnitProductionRules.GetQueue(b);
            Assert.AreEqual(7, Produce(line));
            Assert.AreEqual(2, TroopGroups.Groups.Count, "one default group (4) + one Breda group (3)");
            foreach (TroopGroups.Group g in TroopGroups.Groups)
            foreach (GroundUnit m in g.Members)
                Assert.AreEqual(g.Kind == null ? light : breda, m.Definition, "kinds never mix");
        }

        // ------------------------------------------------------------ the shared queue: 300 items, no troop fee

        [Test]
        public void TroopQueue_SharesThe300Capacity_NoQueueFee()
        {
            BaseController b = NewBase("Tank");
            UnitDefinition cheap = TestTroop("Cheap Tank", 1, 10f);
            AllowAtTank(cheap);
            Grant(ResourceType.Iron, ProductionQueueRules.MaxUnits + 50);
            long gold = Bal(ResourceType.Gold);
            ProductionQueueManager.Pause(b); // keep every troop pending in the shared queue
            Assert.AreEqual(ProductionQueueResult.Accepted, ProductionQueueManager.AddTroopOrder(b, cheap, ProductionQueueRules.MaxUnits).result);
            Assert.AreEqual(ProductionQueueRules.MaxUnits, ProductionQueueManager.UsedUnits(b), "troops use the shared 300 places");
            ProductionQueueOperation over = ProductionQueueManager.AddTroopOrder(b, cheap, 1);
            Assert.AreEqual(ProductionQueueResult.QueueLimitReached, over.result, "item 301 is refused");
            Assert.AreEqual(UnitProductionResult.ProductionQueueFull, over.troopStatus);
            Assert.AreEqual(gold, Bal(ResourceType.Gold), "no queue fee for troops");
            ProductionQueueManager.CancelQueued(b);
            Assert.AreEqual(ProductionQueueResult.TypeUnavailable, ProductionQueueManager.AddOrder(b, ProductionType.Troop, 1, resources).result,
                "a troop order needs its unit type (AddTroopOrder)");
            Assert.IsTrue(ProductionQueueManager.Adapter(ProductionType.Troop).IsAvailable, "the universal queue produces troops");
        }

        [Test]
        public void CancelWaiting_RefundsQueued_KeepsTheTroopInProduction()
        {
            BaseController b = NewBase("Tank");
            UnitDefinition t = TestTroop("Refund Tank", 1000, 55f); // small price: refunds stay within the Iron storage
            AllowAtTank(t);
            long iron = Bal(ResourceType.Iron);
            Queue(b, t, 3);
            BaseUnitProduction line = UnitProductionRules.GetQueue(b);
            line.Tick(10.0);
            Assert.IsTrue(line.CurrentInProduction);
            Assert.AreEqual(2, line.CancelWaiting());
            Assert.AreEqual(1, line.Count);
            Assert.AreEqual(1, line.BatchCount);
            Assert.AreEqual(45.0, line.QueueRemainingSeconds, 1e-6);
            Assert.AreEqual(iron - 1000, Bal(ResourceType.Iron), "two of three refunded in full");
            Assert.AreEqual(1, TroopGroups.ReservedCount, "the troop in production keeps its slot");
            Assert.AreEqual(1, line.Tick(45.0));
            Assert.AreEqual(0, line.CancelWaiting());
        }

        [Test]
        public void Refund_UncappedMilitary_ReturnedExactly()
        {
            // Regression (found 2026-12-03): Military (MP) has no storage capacity, and the ledger's TryAdd refused it, so
            // cancelled / ownership-lost troops never returned their MP.
            BaseController b = NewBase("Tank");
            Assert.IsFalse(resources.TryGetCapacity(ResourceType.Military, out _), "MP has no storage capacity");
            long mp = Bal(ResourceType.Military);
            Queue(b, def, 1);
            Assert.AreEqual(mp - 12, Bal(ResourceType.Military));
            b.SetOwner("ENEMY_1");
            Assert.AreEqual(0, UnitProductionRules.GetQueue(b).Count);
            Assert.AreEqual(mp, Bal(ResourceType.Military), "MP 12 refunded");
        }

        // ------------------------------------------------------------ Half-Time Builds for troops

        [Test]
        public void HalfTime_Troop_SamePrices_CurrentOnly_RepeatedFromUpdatedTimer()
        {
            BaseController b = NewBase("Tank");
            GrantTanks(2);
            Grant(ResourceType.Gold, 20);
            Queue(b, def, 2);
            BaseUnitProduction line = UnitProductionRules.GetQueue(b);
            line.Tick(15.0); // 40 s left

            HalfTimeBuildQuote q = HalfTimeBuilds.EvaluateTroop(b, resources);
            Assert.AreEqual(HalfTimeBuildResult.Available, q.status);
            Assert.AreEqual(ConstructionItemKind.Troop, q.kind);
            Assert.AreEqual("Panzerkampfwagen 35(t) #1", q.itemLabel);
            Assert.AreEqual(HalfTimeBuildRules.GoldCost(40.0), q.goldCost);
            Assert.AreEqual(2, q.goldCost);
            Assert.AreEqual(1, q.waitingOrders);
            long gold = Bal(ResourceType.Gold);
            Assert.AreEqual(HalfTimeBuildResult.Accelerated, HalfTimeBuilds.TryAccelerateTroop(b, resources));
            Assert.AreEqual(gold - 2, Bal(ResourceType.Gold));
            Assert.AreEqual(20.0, line.CurrentRemainingSeconds, 1e-6, "40 s -> 20 s");
            Assert.AreEqual(55.0, line.Queue[1].RemainingSeconds, 1e-6, "the order behind keeps its full time");
            Assert.AreEqual(HalfTimeBuildResult.Accelerated, HalfTimeBuilds.TryAccelerateTroop(b, resources));
            Assert.AreEqual(10.0, line.CurrentRemainingSeconds, 1e-6, "priced and halved from the updated timer");
            Assert.AreEqual(gold - 4, Bal(ResourceType.Gold));
            HalfTimeBuildQuote universal = HalfTimeBuilds.Evaluate(b, resources);
            Assert.AreEqual(ConstructionItemKind.Troop, universal.kind, "Box 9 (universal) serves the troop in production: no Flak is building");
            Assert.AreEqual(HalfTimeBuildResult.NothingUnderConstruction, HalfTimeBuilds.EvaluateFlak(b, resources).status, "no Flak building");
            Assert.AreEqual(1, line.Tick(10.0));
        }

        [Test]
        public void HalfTime_Troop_Refusals_ChargeNothing()
        {
            BaseController b = NewBase("Tank");
            Assert.AreEqual(HalfTimeBuildResult.NothingUnderConstruction, HalfTimeBuilds.EvaluateTroop(b, resources).status);

            // Paused for capacity: the head has not started, so there is nothing to accelerate.
            TroopGroups.GroupLimitOverride = 0;
            GrantTanks(1);
            Grant(ResourceType.Gold, 20);
            Queue(b, def, 1);
            BaseUnitProduction line = UnitProductionRules.GetQueue(b);
            line.Tick(1.0);
            Assert.AreEqual(BaseUnitProduction.ProductionState.WaitingForCapacity, line.State);
            long gold = Bal(ResourceType.Gold);
            Assert.AreEqual(HalfTimeBuildResult.NothingUnderConstruction, HalfTimeBuilds.TryAccelerateTroop(b, resources));
            Assert.AreEqual(gold, Bal(ResourceType.Gold));

            TroopGroups.GroupLimitOverride = 9;
            line.Tick(1.0);
            Assert.IsTrue(line.CurrentInProduction);
            Assert.IsTrue(resources.TrySpend(ResourceType.Gold, Bal(ResourceType.Gold), out _));
            Assert.AreEqual(HalfTimeBuildResult.InsufficientGold, HalfTimeBuilds.TryAccelerateTroop(b, resources));
            Assert.AreEqual(54.0, line.CurrentRemainingSeconds, 1e-6, "unchanged");

            b.SetOwner("ENEMY_1");
            Assert.AreEqual(HalfTimeBuildResult.NotOwned, HalfTimeBuilds.EvaluateTroop(b, resources).status);
        }

        // ------------------------------------------------------------ menu texts

        [Test]
        public void Menu_PendingAndOwnGroupTexts()
        {
            BaseController b = NewBase("Tank");
            // A unit with no supplied specification still shows SPECS PENDING (the BT-7 itself is now fully specified).
            UnitDefinition bt7 = Object.Instantiate(AssetDatabase.LoadAssetAtPath<UnitDefinition>(PendingPaths[0]));
            created.Add(bt7);
            bt7.unresolvedSpecs = UnitSpecField.All; bt7.costs = new List<UnitCost>(); bt7.productionSeconds = 0f; bt7.firepower = 0f;
            bt7.armour = 0f; bt7.weaponRangeSC = 0f; bt7.sightRangeSC = 0f; bt7.speedSC = 0f; bt7.reloadSeconds = 0f; bt7.groupSize = 0;
            AllowAtTank(bt7);
            UnitProductionQuote q = UnitProductionRules.Evaluate(b, bt7, resources);
            Assert.IsTrue(BaseMenuUnitProductionOption.IsPending(q.status));
            Assert.AreEqual("SPECS PENDING", BaseMenuUnitProductionOption.PendingLabel(q.status));
            StringAssert.Contains("Costs, Production time, Firepower vs troops, Armour, Weapon range, Sight range, Speed unresolved", BaseMenuUnitProductionOption.StatusText(q));
            var rows = new List<KeyValuePair<string, string>>();
            BaseMenuInfoPanel.Content c = BaseMenuUnitProductionOption.BuildContent(bt7, q, resources, "Base", "B1", null, rows);
            // Simplified card (2026-12-04): unresolved values still say so, in the eight card rows only.
            foreach (string key in new[] { "MP", "Iron", "Aluminium", "Production time", "Effective against", "Damage", "Armour", "Fuel per piece" })
                Assert.AreEqual("UNRESOLVED", rows.Single(r => r.Key == key).Value, key);
            StringAssert.DoesNotContain("Reload", c.description, "reload is no longer displayed");

            UnitProductionQuote pz = UnitProductionRules.Evaluate(b, def, resources);
            string pzStats = BaseMenuUnitProductionOption.StatsText(def);
            StringAssert.Contains("Firepower vs troops 450", pzStats);
            StringAssert.Contains("vs base UNRESOLVED", pzStats);
            StringAssert.Contains("Reload 3 s", pzStats);
            Assert.AreEqual("5 per group (mixed groups)", BaseMenuUnitProductionOption.GroupSizeText(def, pz.troopsPerGroup));
            Assert.AreEqual("UNRESOLVED - uses the global 5 per group", BaseMenuUnitProductionOption.GroupSizeText(bt7, pz.troopsPerGroup));
            UnitEligibilityTable.Override = null;

            // The real BT-7: producible at a Tank Base, no pending strip, and its hover says it holds fire (reload not supplied).
            UnitDefinition realBt7 = AssetDatabase.LoadAssetAtPath<UnitDefinition>(PendingPaths[0]);
            UnitProductionQuote rq = UnitProductionRules.Evaluate(b, realBt7, resources);
            Assert.AreEqual(UnitProductionResult.Available, rq.status, "BT-7 at a Tank Base");
            Assert.IsNull(BaseMenuUnitProductionOption.PendingLabel(rq.status), "no SPECS PENDING");
            BaseMenuInfoPanel.Content rc = BaseMenuUnitProductionOption.BuildContent(realBt7, rq, resources, "Base", "B1", null, rows);
            StringAssert.Contains(BaseMenuUnitProductionOption.HoldsFireNote, rc.description);
            Assert.AreEqual("500–500", rows.Single(r => r.Key == "Damage").Value, "single firepower vs troops: no damage differentiation");
            Assert.AreEqual("Ground troops", rows.Single(r => r.Key == "Effective against").Value);
            Assert.AreEqual("5 per group (mixed groups)", BaseMenuUnitProductionOption.GroupSizeText(realBt7, rq.troopsPerGroup));

            UnitProductionQuote bq = UnitProductionRules.Evaluate(b, breda, resources);
            Assert.AreEqual(UnitProductionResult.Available, bq.status, "Tank Base");
            Assert.IsNull(BaseMenuUnitProductionOption.PendingLabel(bq.status));
            Assert.AreEqual("RULES PENDING", BaseMenuUnitProductionOption.PendingLabel(UnitProductionResult.ProductionRulesUndecided));
            Assert.AreEqual("27 per group (own groups)", BaseMenuUnitProductionOption.GroupSizeText(breda, bq.troopsPerGroup));
            StringAssert.StartsWith("Own groups of 27 - 0 / 9 groups in use, room for 243 more", BaseMenuUnitProductionOption.CapacityText(bq));
            string bStats = BaseMenuUnitProductionOption.StatsText(breda);
            StringAssert.Contains("Firepower vs troops 5", bStats);
            StringAssert.Contains("vs base 1,250", bStats);
            StringAssert.Contains("Reload 5 s", bStats);
        }

        // ------------------------------------------------------------ Box 10 TROOPS tab

        [Test]
        public void Box10_TroopsTab_ListsQueue_HalfTime_Cancel_FitsEveryScreen()
        {
            BaseController b = NewBase("Tank");
            UnitDefinition light = TestTroop("Default Tank", 1000, 30f);
            light.artwork = def.artwork;
            AllowAtTank(def, light, breda);
            GrantTanks(3);
            GrantBredas(5);
            Grant(ResourceType.Iron, 10000);
            Grant(ResourceType.Gold, 20);
            // Universal queue: the first 35(t) enters production, the rest are 6 pending orders (5 listed + "+1 more").
            foreach ((UnitDefinition d, int n) in new[] { (def, 2), (breda, 4), (light, 3), (def, 1), (breda, 1), (light, 1) })
                Assert.AreEqual(ProductionQueueResult.Accepted, ProductionQueueManager.AddTroopOrder(b, d, n).result, d.displayName);
            BaseUnitProduction line = UnitProductionRules.GetQueue(b);
            line.Tick(5.0);

            var canvasGo = new GameObject("Test Canvas", typeof(RectTransform), typeof(Canvas));
            created.Add(canvasGo);
            var config = Object.Instantiate(Resources.Load<ProductionQueueOptionConfig>(ProductionQueueOptionConfig.ResourcePath));
            config.clickGuardSeconds = 0f;
            created.Add(config);
            var w = new BaseMenuProductionQueueWindow(canvasGo.transform, config);
            try
            {
                var screen = new Vector2(1280, 720);
                var panel = new Rect(700, 100, 500, 520);
                w.Open(b);
                // Contextual window (2026-12-12, no picker): Box 10 opens on the item in production, here the 35(t).
                Assert.IsTrue(w.HasItem && !w.IsFlakSelected, "Box 10 opens on the item in production (no picker)");
                Assert.AreSame(def, w.SelectedTroop, "the 35(t) in production is the window's item");
                w.Refresh(null, screen, panel);
                StringAssert.StartsWith("BUILD QUEUE - ", w.TitleText.text);
                Assert.IsTrue(w.AddButton.gameObject.activeInHierarchy, "one add button for Flaks and troops");
                Assert.AreEqual("RUNNING", w.StatusText.text);
                Assert.AreEqual("12 / 300 QUEUED", w.CapacityText.text, "11 pending troops + 1 in production share the 300 places");
                Assert.AreEqual("BUILDING: Panzerkampfwagen 35(t) #1 - 50s left", w.ActiveText.text);
                Assert.AreSame(def.artwork, w.CurrentIcon.sprite);
                Assert.AreEqual("1. TROOP 1 × Panzerkampfwagen 35(t) - 55s", w.QueueRowTexts[0].text);
                Assert.AreEqual("2. TROOP 4 × Breda 501 - 2m 20s", w.QueueRowTexts[1].text);
                Assert.AreSame(breda.artwork, w.QueueRowIcons[1].sprite);
                Assert.AreEqual("3. TROOP 3 × Default Tank - 1m 30s", w.QueueRowTexts[2].text,
                    $"720 px lists 3 rows (now {w.QueueRowTexts.Count(t => !string.IsNullOrEmpty(t.text))}; window {w.Root.sizeDelta.y:0} px of {720 - 2f * BaseMenuProductionQueueWindow.ScreenMargin:0}; " +
                    string.Join(", ", w.Root.GetComponentsInChildren<Text>(false).Where(t => !string.IsNullOrEmpty(t.text)).Select(t => $"{t.name} {t.rectTransform.rect.height:0}")) + ")");
                Assert.AreEqual(string.Empty, w.QueueRowTexts[3].text, "a 720-pixel screen lists 3 pending rows");
                Assert.AreEqual("+3 more orders, 3 items", w.QueueMoreText.text);
                w.Refresh(null, new Vector2(1920, 1080), new Rect(900, 100, 700, 700));
                Assert.AreEqual("4. TROOP 1 × Panzerkampfwagen 35(t) - 55s", w.QueueRowTexts[3].text, "taller screens list 5");
                Assert.AreEqual("+1 more order, 1 item", w.QueueMoreText.text);
                w.Refresh(null, screen, panel);
                StringAssert.StartsWith("Waiting: 11 troops - ", w.QueuedText.text);
                // Half Time left the queue window (2026-12-12): its own interface (Row 2 Box 9) still halves the troop.
                Assert.IsNull(w.Root.Find("Half Time"), "no HALF TIME control in the queue window (2026-12-12)");
                Assert.IsFalse(w.Root.GetComponentsInChildren<Text>(true).Any(t => t.text != null && t.text.ToUpperInvariant().Contains("HALF TIME")), "no HALF TIME text in the queue window");

                long gold = Bal(ResourceType.Gold);
                Assert.AreEqual(HalfTimeBuildResult.Accelerated, HalfTimeBuilds.TryAccelerate(b));
                Assert.AreEqual(gold - 2, Bal(ResourceType.Gold));
                Assert.AreEqual(25.0, line.CurrentRemainingSeconds, 1e-6);

                foreach (Vector2 s in new[] { new Vector2(1920, 1080), new Vector2(1600, 900), new Vector2(1280, 720), new Vector2(1024, 768) })
                {
                    w.Refresh(null, s, new Rect(s.x * 0.45f, 80f, s.x * 0.4f, s.y * 0.7f));
                    Assert.LessOrEqual(w.Root.sizeDelta.y, s.y - 2f * BaseMenuProductionQueueWindow.ScreenMargin, $"{s.x}x{s.y} fits");
                    foreach (Text t in w.Root.GetComponentsInChildren<Text>(false))
                    {
                        if (string.IsNullOrEmpty(t.text) || t.resizeTextForBestFit) continue;
                        float need = BaseMenuProductionQueueWindow.MeasureHeight(t, t.rectTransform.rect.width);
                        Assert.LessOrEqual(need, t.rectTransform.rect.height + 2.5f, $"{s.x}x{s.y}: '{t.name}' clipped \"{t.text}\"");
                    }
                }

                long mp = Bal(ResourceType.Military); // Military has no storage cap, so its refund is exact
                w.CancelButton.onClick.Invoke();
                Assert.AreEqual(11, w.LastTroopsCancelled);
                Assert.AreEqual(1, line.Count, "the troop in production finishes");
                Assert.AreEqual(mp, Bal(ResourceType.Military), "waiting troops never paid (2026-12-12, no reservation): no Military moves");
                w.Refresh(null, screen, panel);
                Assert.AreEqual(string.Empty, w.QueueRowTexts[1].text);
                Assert.IsFalse(w.CancelButton.interactable, "nothing left to cancel");

                b.SetOwner("ENEMY_1");
                w.Refresh(null, screen, panel);
                Assert.AreEqual("NOT YOUR BASE", w.StatusText.text);
                Assert.IsFalse(w.CurrentCancelButton.interactable, "not your base: the active build cannot be cancelled");
                Assert.IsFalse(w.AddButton.interactable, "not your base: nothing can be added");
                StringAssert.StartsWith("BUILD QUEUE - ", w.TitleText.text);
            }
            finally
            {
                w.Destroy();
            }
        }
    }
}
