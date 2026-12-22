using System;
using System.Collections.Generic;
using System.Linq;
using Ironveil.Economy;
using Ironveil.Units.Tests;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Ironveil.Aircraft.Tests
{
    /// <summary>
    /// Phase 2 aircraft, edit mode, on the real aircraft assets with the approved statistics (2026-12-20); no test values.
    /// </summary>
    public class AircraftTests : UnitTestFixture
    {
        private const string Me = BaseController.PlayerOwnerId, Foe = "TEST_ENEMY", Ally = "TEST_ALLY";
        private const float Dt = 0.05f;
        private const float TargetHealth = 1e6f;
        private static readonly Vector3 Far = new Vector3(5000f, 0f, 5000f);

        private sealed class AlliedWithPlayer : IAllianceRelations
        {
            public bool AreAllied(string a, string b) => (a == Me && b == Ally) || (a == Ally && b == Me);
        }

        private AircraftCatalog catalog;

        [SetUp]
        public void SetUpAircraft()
        {
            catalog = AircraftCatalog.Load();
            Assert.IsNotNull(catalog);
            AircraftGroups.Clear();
            UnitAmmunition.Clear();
            FlakFireControl.Clear();
            RepairCraneService.Alliances = new AlliedWithPlayer();
        }

        [TearDown]
        public void TearDownAircraft()
        {
            AircraftGroups.Clear();
            UnitAmmunition.Clear();
            FlakFireControl.Clear();
            RepairCraneService.Alliances = null;
            foreach (GroundUnit u in Object.FindObjectsByType<GroundUnit>(FindObjectsInactive.Include)) Object.DestroyImmediate(u.gameObject);
        }

        private UnitDefinition Asset(string id)
        {
            UnitDefinition d = catalog.Find(id);
            Assert.IsNotNull(d, id);
            return d;
        }

        private GroundUnit Spawn(UnitDefinition d, Vector3 at, string owner = Me)
        {
            GameObject go = Object.Instantiate(d.prefab, at, Quaternion.identity);
            created.Add(go);
            GroundUnit u = go.GetComponent<GroundUnit>();
            u.Initialize(d, owner);
            u.Mover.SnapToGround();
            return u;
        }

        private GroundUnit Target(Vector3 at, UnitDomain domain, string owner = Foe)
        {
            UnitDefinition d = Object.Instantiate(def);
            d.domain = domain;
            created.Add(d);
            GroundUnit u = Spawn(d, at, owner);
            u.Weapon.enabled = false;
            u.Health.Configure(u, TargetHealth);
            return u;
        }

        private void Wealth()
        {
            Grant(ResourceType.Iron, 100000000);
            Grant(ResourceType.Aluminium, 100000000);
            Grant(ResourceType.Military, 100000);
        }

        private static void Fly(float seconds) { for (float t = 0f; t < seconds - 1e-4f; t += Dt) UnitSystemDriver.Tick(Dt); }

        // ------------------------------------------------------------ models and catalog

        private static readonly (string id, AircraftRole role, float normal, float special, UnitDomain? against, int ammo)[] Confirmed =
        {
            ("il2", AircraftRole.AntiGround, 150, 2500, UnitDomain.Ground, 0),
            ("a20", AircraftRole.AntiGround, 175, 2200, UnitDomain.Ground, 0),
            ("me109", AircraftRole.AntiAir, 100, 1800, UnitDomain.Aircraft, 0),
            ("me262", AircraftRole.AntiAir, 500, 7000, UnitDomain.Aircraft, 40),
            ("b7a", AircraftRole.AntiNaval, 150, 3500, UnitDomain.Naval, 0),
            ("typhoon", AircraftRole.AntiRail, 175, 3500, UnitDomain.Rail, 0),
            ("b29", AircraftRole.AntiBase, 250, 2500, null, 0),
            ("ho229", AircraftRole.AntiBase, 500, 7000, null, 30),
            ("p47", AircraftRole.Multipurpose, 150, 1200, UnitDomain.Ground, 0),
            ("p38", AircraftRole.Multipurpose, 180, 1200, UnitDomain.Aircraft, 0),
        };

        [Test]
        public void Catalog_TenAircraft_InTheirCategories_P38Once_NotAmongTheTroops()
        {
            Assert.IsTrue(catalog.Validate(out string error), error);
            CollectionAssert.AreEquivalent(Confirmed.Select(c => (c.id, c.role)), catalog.entries.Select(e => (e.definition.unitId, e.role)));
            Assert.AreEqual(1, catalog.entries.Count(e => e.definition.displayName.Contains("P-38")));
            Assert.IsFalse(UnitCatalog.Load().units.Any(u => u.IsAirborne), "not in the base menu's catalog");
        }

        [Test]
        public void ConfirmedCombatValues_PerTarget_AndAmmunition()
        {
            foreach (var c in Confirmed)
            {
                UnitDefinition d = Asset(c.id);
                float V(UnitDomain x) => c.against == x ? c.special : c.normal;
                Assert.AreEqual(V(UnitDomain.Ground), d.firepower, c.id);
                Assert.AreEqual(V(UnitDomain.Aircraft), d.firepowerVsAircraft, c.id);
                Assert.AreEqual(V(UnitDomain.Helicopter), d.firepowerVsHelicopters, c.id);
                Assert.AreEqual(V(UnitDomain.Rail), d.firepowerVsRail, c.id);
                Assert.AreEqual(V(UnitDomain.Naval), d.firepowerVsNaval, c.id);
                Assert.AreEqual(c.against == null ? c.special : c.normal, d.firepowerVsBase, c.id);
                Assert.AreEqual(c.ammo, d.ammunitionCapacity, c.id);
                Assert.AreEqual(c.ammo > 0, d.UsesLimitedAmmunition, c.id);
                Assert.AreEqual(c.id == "ho229", d.stealth, c.id);
                Assert.AreEqual(c.id == "p38", d.detectsStealth, c.id);
            }

            Assert.AreEqual(28f, Asset("p38").sightRangeSC);
            Assert.IsTrue(Asset("p38").IsResolved(UnitSpecField.SightRange));
        }

        /// <summary>The approved tables, typed here independently of AircraftBuilder.</summary>
        private static readonly (string id, long iron, long aluminium, long mp, int fuel, float build, float reload, float armour, float range, float sight, float speed, int group)[] Approved =
        {
            ("p47", 250000, 1200000, 450, 450, 100, 2.0f, 1600, 7, 16, 5.0f, 5),
            ("p38", 300000, 1500000, 500, 500, 120, 1.8f, 1250, 8, 28, 5.5f, 5),
            ("me109", 200000, 900000, 400, 350, 90, 1.5f, 850, 7, 17, 6.0f, 6),
            ("me262", 550000, 2500000, 750, 650, 210, 2.0f, 1100, 9, 19, 8.0f, 3),
            ("b29", 900000, 5000000, 1200, 1000, 300, 5.0f, 2200, 10, 18, 4.0f, 1),
            ("ho229", 1100000, 6000000, 1000, 850, 330, 4.0f, 1450, 9, 20, 7.0f, 1),
            ("il2", 400000, 1800000, 650, 550, 150, 2.5f, 1900, 7, 15, 4.5f, 4),
            ("a20", 350000, 1600000, 550, 500, 135, 2.2f, 1250, 8, 17, 6.0f, 4),
            ("b7a", 350000, 1700000, 600, 500, 150, 3.0f, 1200, 8, 17, 5.5f, 3),
            ("typhoon", 400000, 1900000, 600, 550, 150, 2.5f, 1700, 8, 16, 5.5f, 4),
        };

        [Test]
        public void ApprovedTable_EveryAircraft_Exact_Complete_AndProducible()
        {
            Assert.AreEqual(10, Approved.Length);
            foreach (var a in Approved)
            {
                UnitDefinition d = Asset(a.id);
                Assert.AreEqual(UnitSpecField.None, d.unresolvedSpecs, a.id);
                Assert.IsTrue(d.CanBeProduced && d.CanFire, a.id);
                Assert.AreEqual(3, d.costs.Count, a.id + ": Iron, Aluminium and MP only");
                Assert.AreEqual((a.iron, a.aluminium, a.mp), (d.CostOf(ResourceType.Iron), d.CostOf(ResourceType.Aluminium), d.CostOf(ResourceType.Military)), a.id);
                Assert.AreEqual(0, d.CostOf(ResourceType.Fuel), a.id + ": fuel is no purchase cost");
                Assert.AreEqual(a.fuel, d.fuelConsumption, a.id);
                Assert.AreEqual((a.build, a.reload, a.armour), (d.productionSeconds, d.reloadSeconds, d.armour), a.id);
                Assert.AreEqual((a.range, a.sight, a.speed, a.group), (d.weaponRangeSC, d.sightRangeSC, d.speedSC, d.groupSize), a.id);
                Assert.AreEqual(a.range, d.EffectiveWeaponRangeSC, a.id + ": not shortened by the normal range cap");
            }
        }

        [Test]
        public void EveryAircraft_ChargesItsPriceWithoutFuel_AndTakesItsBuildTime()
        {
            Wealth();
            foreach (var a in Approved)
            {
                BaseController air = NewBase("Air");
                long iron = Bal(ResourceType.Iron), alu = Bal(ResourceType.Aluminium), mp = Bal(ResourceType.Military), fuel = Bal(ResourceType.Fuel);
                Assert.AreEqual(UnitProductionResult.Started, BaseAircraftProduction.TryStart(air, Asset(a.id)), a.id);
                Assert.AreEqual((iron - a.iron, alu - a.aluminium, mp - a.mp, fuel),
                    (Bal(ResourceType.Iron), Bal(ResourceType.Aluminium), Bal(ResourceType.Military), Bal(ResourceType.Fuel)), a.id);
                BaseAircraftProduction line = BaseAircraftProduction.Of(air);
                Assert.AreEqual(0, line.Tick(a.build - 0.1), a.id + " too early");
                Assert.AreEqual(1, line.Tick(0.2), a.id + " on time");
            }

            Assert.AreEqual(10, UnitRegistry.All.Count);
        }

        [Test]
        public void EveryAircraft_FillsGroupsOfItsOwnSize()
        {
            Wealth();
            foreach (var a in Approved)
            {
                BaseController air = NewBase("Air");
                for (int i = 0; i < a.group + 1; i++) Assert.AreEqual(UnitProductionResult.Started, BaseAircraftProduction.TryStart(air, Asset(a.id)), a.id);
                BaseAircraftProduction.Of(air).Tick(10000.0);
                CollectionAssert.AreEquivalent(new[] { a.group, 1 }, AircraftGroups.Groups.Where(g => g.Kind.unitId == a.id).Select(g => g.Count), a.id);
            }
        }

        [Test]
        public void EveryAircraft_FiresAtItsReloadInterval()
        {
            foreach (var a in Approved)
            {
                GroundUnit plane = Spawn(Asset(a.id), Far);
                GroundUnit target = Target(Far + new Vector3(0f, 0f, 4f), UnitDomain.Ground);
                float now = 0f;
                var shots = new List<float>();
                plane.Weapon.ShotLaunched += (w, p) => shots.Add(now);
                plane.CommandAttack(target);
                const float step = 0.01f; // a shot leaves on the first step after the reload: measured with short steps
                while (shots.Count < 5 && now < 40f) { UnitSystemDriver.Tick(step); now += step; }
                Assert.AreEqual(5, shots.Count, a.id);
                Assert.AreEqual(a.reload, (shots[4] - shots[0]) / 4f, 2f * step, a.id);
                plane.Remove();
                target.Remove();
            }
        }

        [Test]
        public void StartingStorage_HoldsNoAircraftPrice_BuyResourcesPaysForThem()
        {
            // As for the heavy tanks: the price is above the Home Base's storage; boosting or buying resources is the route.
            BaseController air = NewBase("Air");
            foreach (var a in Approved)
            {
                Assert.AreEqual(UnitProductionResult.StorageInsufficient, BaseAircraftProduction.TryStart(air, Asset(a.id)), a.id);
                Assert.IsTrue(resources.TryGetCapacity(ResourceType.Aluminium, out long capacity));
                Assert.Greater(a.aluminium, capacity, a.id);
            }

            Assert.IsTrue(BaseAircraftProduction.Of(air) == null, "nothing ordered or charged");
            Grant(ResourceType.Gold, ImmediateResourcesRules.GoldPrice);
            Assert.AreEqual(ImmediateResourcesResult.Purchased, ImmediateResources.TryPurchase(air, resources));
            Assert.AreEqual(UnitProductionResult.Started, BaseAircraftProduction.TryStart(air, Asset("ho229")), "1,000 MP at the start");
            Assert.AreEqual(UnitProductionResult.InsufficientResources, BaseAircraftProduction.TryStart(air, Asset("me109")), "its MP is in use");
        }

        [Test]
        public void Prefabs_DrawTheirOwnImportedMesh_Textured_Upright_Complete()
        {
            var meshes = new HashSet<Mesh>();
            foreach (AircraftBuilder.Spec s in AircraftBuilder.Units)
            {
                UnitDefinition d = Asset(s.id);
                GameObject p = d.prefab;
                Assert.IsNotNull(p, s.id);
                Assert.IsNotNull(d.artwork, s.id);
                MeshFilter[] f = p.GetComponentsInChildren<MeshFilter>(true);
                Assert.AreEqual(1, f.Length, s.id);
                Assert.AreEqual(s.FbxPath, AssetDatabase.GetAssetPath(f[0].sharedMesh), "the FBX's mesh, not a copy");
                Assert.IsTrue(meshes.Add(f[0].sharedMesh), s.id);
                Material m = f[0].GetComponent<MeshRenderer>().sharedMaterial;
                foreach (string map in new[] { "_BaseMap", "_BumpMap", "_MetallicGlossMap" })
                    StringAssert.StartsWith("Assets/TripoModels/Aircraft/" + s.folder, AssetDatabase.GetAssetPath(m.GetTexture(map)), s.id + map);
                Vector3 size = p.GetComponent<BoxCollider>().size;
                Assert.AreEqual(s.size, Mathf.Max(size.x, size.z), 0.01f, s.id);
                Assert.Less(size.y, 0.5f * Mathf.Min(size.x, size.z), s.id + " lies flat");
                foreach (Type t in new[] { typeof(GroundUnit), typeof(GroundMover), typeof(TurretAimer), typeof(UnitWeapon), typeof(UnitHealth) })
                    Assert.IsTrue(p.GetComponent(t) != null, s.id + " " + t.Name);
                Assert.IsTrue(p.GetComponent<VehicleAnimator>() == null, "no animations in this phase");
            }
        }

        // ------------------------------------------------------------ production

        [Test]
        public void EligibleOnlyAtAircraftBases()
        {
            foreach (AircraftCatalog.Entry e in catalog.entries)
            foreach (TroopBaseType t in TroopBaseTypes.All)
                Assert.AreEqual(AircraftBuilder.BaseTypes.Contains(t), UnitEligibility.IsEligible(e.definition, t), e.definition.name + " " + t);

            Wealth();
            UnitDefinition d = Asset("p47");
            foreach (string type in new[] { "Tank", "Naval", "Rail", "Heli", "Heli Naval", "Heli Rail" })
                Assert.AreEqual(UnitProductionResult.BaseTypeNotAllowed, BaseAircraftProduction.TryStart(NewBase(type), d), type);
            foreach (string type in new[] { "Air", "Air Naval", "Air Rail" })
                Assert.AreEqual(UnitProductionResult.Started, BaseAircraftProduction.TryStart(NewBase(type), d), type);
        }

        [Test]
        public void Order_FliesToItsPlace_AndItsMilitaryIsFreedWhenLost()
        {
            Wealth();
            BaseController air = NewBase("Air");
            UnitDefinition d = Asset("p47");
            long mp = Bal(ResourceType.Military);
            Assert.AreEqual(UnitProductionResult.Started, BaseAircraftProduction.TryStart(air, d));
            Assert.AreEqual(mp - 450, Bal(ResourceType.Military));

            BaseAircraftProduction line = BaseAircraftProduction.Of(air);
            Assert.AreEqual(0, line.Tick(99.9));
            Assert.AreEqual(0, UnitRegistry.All.Count);
            Assert.AreEqual(1, line.Tick(0.2));
            GroundUnit u = UnitRegistry.All.Single();
            Assert.AreSame(d, u.Definition);
            Assert.AreEqual(Me, u.OwnerId);
            Fly(10f);
            Assert.AreEqual(UnitState.Ready, u.State);
            Assert.AreEqual(AircraftBuilder.FlightAltitude, u.transform.position.y, 1e-3f, "in the air");
            Vector3 off = u.transform.position - air.transform.position;
            Assert.Greater(new Vector2(off.x, off.z).magnitude, GroundNavigation.BaseFootprintRadius(air), "outside the base");

            u.Health.TakeDamage(1e9f, null);
            Assert.AreEqual(mp, Bal(ResourceType.Military), "its Military is free again once it is lost, as for troops");
        }

        [Test]
        public void Refused_WithoutResourcesOrOwnership_ChangesNothing()
        {
            BaseController air = NewBase("Air");
            UnitDefinition d = Asset("b29");
            Grant(ResourceType.Iron, 10000000);
            Grant(ResourceType.Aluminium, 10000000);
            Assert.AreEqual(1000, Bal(ResourceType.Military), "starting MP");
            long iron = Bal(ResourceType.Iron);
            Assert.AreEqual(UnitProductionResult.InsufficientResources, BaseAircraftProduction.TryStart(air, d), "1,200 MP needed");
            Assert.AreEqual(iron, Bal(ResourceType.Iron));
            air.SetOwner(Foe);
            Assert.AreEqual(UnitProductionResult.NotOwned, BaseAircraftProduction.TryStart(air, Asset("p47")));
        }

        [Test]
        public void Cancel_WaitingInFull_Active90Percent_LosingTheBaseRefundsTheLine()
        {
            Wealth();
            BaseController air = NewBase("Air");
            UnitDefinition d = Asset("p47");
            long iron = Bal(ResourceType.Iron);
            for (int i = 0; i < 3; i++) Assert.AreEqual(UnitProductionResult.Started, BaseAircraftProduction.TryStart(air, d));
            BaseAircraftProduction line = BaseAircraftProduction.Of(air);
            Assert.AreEqual(2, line.CancelWaiting(d));
            Assert.AreEqual(iron - 250000, Bal(ResourceType.Iron));
            Assert.IsTrue(line.CancelActive(d));
            Assert.AreEqual(iron - 25000, Bal(ResourceType.Iron));
            Assert.AreEqual(0, line.Count);

            iron = Bal(ResourceType.Iron);
            for (int i = 0; i < 2; i++) BaseAircraftProduction.TryStart(air, d);
            air.SetOwner(Foe);
            Assert.AreEqual(0, line.Count);
            Assert.AreEqual(iron, Bal(ResourceType.Iron));
        }

        [Test]
        public void TroopLinesRefuseAircraft_AndTheSharedQueueIsUntouched()
        {
            Wealth();
            BaseController air = NewBase("Air");
            UnitDefinition d = Asset("p47");
            Assert.IsFalse(ProductionQueueRules.UsesSharedQueue(d));
            Assert.AreEqual(UnitProductionResult.UseAircraftLine, UnitProductionRules.TryStart(air, d, resources));
            int used = ProductionQueueManager.UsedUnits(air);
            Assert.AreEqual(UnitProductionResult.Started, BaseAircraftProduction.TryStart(air, d));
            Assert.AreEqual(used, ProductionQueueManager.UsedUnits(air));
        }

        // ------------------------------------------------------------ groups

        [Test]
        public void Groups_FillToTheirOwnSize_OneTypeEach_NeverTroopGroups()
        {
            Wealth();
            BaseController air = NewBase("Air");
            UnitDefinition p47 = Asset("p47"), me262 = Asset("me262");
            for (int i = 0; i < 6; i++) BaseAircraftProduction.TryStart(air, p47);
            for (int i = 0; i < 2; i++) BaseAircraftProduction.TryStart(air, me262);
            BaseAircraftProduction.Of(air).Tick(6 * 100.0 + 2 * 210.0);
            Fly(15f);
            CollectionAssert.AreEqual(new[] { (5, "p47"), (1, "p47"), (2, "me262") }, AircraftGroups.Groups.Select(g => (g.Count, g.Kind.unitId)));
            Assert.AreEqual(0, TroopGroups.Groups.Count, "no troop group, so the HUD count and the Group Limit are unaffected");
            Assert.IsTrue(UnitRegistry.All.All(u => TroopGroups.GroupOf(u) == null));
            for (int i = 0; i < 8; i++)
            for (int k = i + 1; k < 8; k++)
                Assert.Greater(Vector3.Distance(UnitRegistry.All[i].transform.position, UnitRegistry.All[k].transform.position), p47.footprintRadius, "apart in the air");

            AircraftGroups.Group jets = AircraftGroups.Groups[2];
            UnitAmmunition.Set(jets.Members[0], 1);
            Assert.IsTrue(UnitAmmunition.TryGetTotal(jets.Members, out int rounds));
            Assert.AreEqual(41, rounds, "own ammunition");
            AircraftGroups.Groups[1].Members[0].Remove();
            Assert.AreEqual(2, AircraftGroups.Groups.Count, "an empty group ends");
        }

        [Test]
        public void Troops_DriveUnderIdleAircraft()
        {
            GroundUnit tank = Spawn(def, Far);
            GroundUnit plane = Spawn(Asset("p47"), Far);
            Vector3 before = plane.transform.position;
            Assert.IsTrue(tank.CommandMove(Far + new Vector3(0f, 0f, 3f)));
            Fly(15f);
            Assert.AreEqual(Far.z + 3f, tank.transform.position.z, 0.2f);
            Assert.AreEqual(0f, tank.transform.position.y, 1e-3f);
            Assert.Less(Vector3.Distance(before, plane.transform.position), 1e-3f);
        }

        [Test]
        public void MoveOrder_AircraftFlyStraightOverABase_InABlock()
        {
            BaseController b = NewBase("Tank", 0f, Far);
            UnitDefinition d = Asset("p47");
            GroundUnit[] planes = { Spawn(d, Far + new Vector3(-20f, 0f, 0f)), Spawn(d, Far + new Vector3(-20f, 0f, 2f)) };
            Assert.IsTrue(AircraftOrders.Move(planes, Far + new Vector3(20f, 0f, 0f), null));
            float nearest = float.MaxValue;
            for (int i = 0; i < 1200 && planes.Any(p => p.Mover.IsMoving); i++)
            {
                Fly(Dt);
                Vector3 off = planes[0].transform.position - b.transform.position;
                nearest = Mathf.Min(nearest, new Vector2(off.x, off.z).magnitude);
            }

            Assert.Less(nearest, 2f, "over the base, not round it");
            foreach (GroundUnit p in planes) Assert.Less(Mathf.Abs(p.transform.position.x - Far.x - 20f), 2f);
            Assert.Greater(Vector3.Distance(planes[0].transform.position, planes[1].transform.position), 2f * d.footprintRadius);
        }

        // ------------------------------------------------------------ combat

        [Test]
        public void Damage_SpecialisedOnlyAgainstItsCategory([Values("il2", "a20", "me109", "me262", "b7a", "typhoon", "b29", "ho229", "p47", "p38")] string id)
        {
            var c = Confirmed.Single(x => x.id == id);
            foreach (UnitDomain domain in new[] { UnitDomain.Ground, UnitDomain.Aircraft, UnitDomain.Helicopter, UnitDomain.Naval, UnitDomain.Rail })
            {
                GroundUnit plane = Spawn(Asset(id), Far);
                GroundUnit target = Target(Far + new Vector3(0f, 0f, 4f), domain);
                plane.CommandAttack(target);
                for (int i = 0; i < 200 && plane.Weapon.ShotsFired == 0; i++) Fly(Dt);
                Assert.AreEqual(1, plane.Weapon.ShotsFired, $"{id} vs {domain}");
                plane.Weapon.enabled = false;
                LandInFlight(plane);
                Assert.AreEqual(c.against == domain ? c.special : c.normal, TargetHealth - target.Health.CurrentHealth, 1f, $"{id} vs {domain}");
                plane.Remove();
                target.Remove();
            }
        }

        [Test]
        public void BaseAttack_AntiBaseUsesItsSpecialisedFirepower_OthersTheNormalOne([Values("b29", "p47")] string id)
        {
            BaseController foe = NewBase("Tank", 0f, Far);
            foe.SetOwner(Foe);
            FlakFireControl.Enabled = false;
            try
            {
                UnitDefinition d = Asset(id);
                GroundUnit plane = Spawn(d, Far + new Vector3(0f, 0f, -16f));
                FlakHealth[] flaks = BaseCombatState.For(foe).Flaks.ToArray();
                float max = flaks[0].CurrentHitPoints, before = flaks.Sum(f => (float)f.CurrentHitPoints);
                Assert.Less(d.firepowerVsBase, max, "one hit must not be capped by the Flak's health here");
                Assert.IsTrue(plane.CommandAttackBase(BaseCombatState.For(foe)));
                for (int i = 0; i < 600 && plane.Weapon.ShotsFired == 0; i++) Fly(Dt);
                Assert.AreEqual(1, plane.Weapon.ShotsFired, id + " attacks a base");
                plane.Weapon.enabled = false;
                LandInFlight(plane);
                Assert.AreEqual(d.firepowerVsBase, before - flaks.Sum(f => (float)f.CurrentHitPoints), 1f, id);
            }
            finally { FlakFireControl.Enabled = true; }
        }

        // ------------------------------------------------------------ ammunition

        [Test]
        public void Ammunition_SpentPerShot_StopsAtZero_ResumesAfterRefill_OthersUnlimited()
        {
            GroundUnit jet = Spawn(Asset("me262"), Far), other = Spawn(Asset("me262"), Far + new Vector3(60f, 0f, 0f));
            GroundUnit target = Target(Far + new Vector3(0f, 0f, 4f), UnitDomain.Aircraft);
            Assert.AreEqual(40, UnitAmmunition.Get(jet));
            jet.CommandAttack(target);
            Fly(12f);
            Assert.Greater(jet.Weapon.ShotsFired, 3);
            Assert.LessOrEqual(jet.Weapon.ShotsFired, 7, "the reload still applies");
            Assert.AreEqual(40 - jet.Weapon.ShotsFired, UnitAmmunition.Get(jet));
            Assert.AreEqual(40, UnitAmmunition.Get(other), "each aircraft has its own");
            Fly(80f);
            Assert.AreEqual(0, UnitAmmunition.Get(jet));
            Assert.AreEqual(40, jet.Weapon.ShotsFired, "cannot fire at zero");
            UnitAmmunition.Set(jet, 2);
            jet.CommandAttack(target);
            Fly(6f);
            Assert.AreEqual(42, jet.Weapon.ShotsFired, "fires again once refilled");

            GroundUnit unlimited = Spawn(Asset("me109"), Far + new Vector3(0f, 0f, 8f));
            unlimited.CommandAttack(target);
            Fly(30f);
            Assert.Greater(unlimited.Weapon.ShotsFired, 16, "unlimited");
            Assert.IsFalse(UnitAmmunition.HasCapacity(unlimited));
        }

        [Test]
        public void Resupply_FromOwnBase_AndSupportTank()
        {
            foreach (KeyValuePair<ResourceType, long> c in AmmunitionRefillRules.CostPerUnit) Grant(c.Key, c.Value * 100);
            BaseController air = NewBase("Air");
            GroundUnit stealth = Spawn(Asset("ho229"), air.transform.position + new Vector3(0f, 0f, -8f));
            UnitAmmunition.Set(stealth, 0);
            GroundUnit jet = Spawn(Asset("me262"), Far);
            UnitAmmunition.Set(jet, 0);
            GroundUnit tank = Spawn(UnitCatalog.Load().units.Single(u => u.unitId == "ammosupporttank"), Far + new Vector3(1f, 0f, 0f));
            Fly(3f);
            Assert.AreEqual(30, UnitAmmunition.Get(stealth));
            Assert.AreEqual(40, UnitAmmunition.Get(jet));
            Assert.AreEqual(0, UnitAmmunition.Get(tank), "one empty Me 262 takes the tank's whole load");
        }

        // ------------------------------------------------------------ stealth

        [Test]
        public void Stealth_HiddenFromOrdinarySight_DetectedByP38WithinItsSight_SharedWithAllies()
        {
            GroundUnit ho = Spawn(Asset("ho229"), Far, Foe);
            ho.Weapon.enabled = false;
            GroundUnit fighter = Spawn(Asset("me109"), Far + new Vector3(0f, 0f, -4f));
            Fly(2f);
            Assert.IsFalse(StealthDetection.CanTarget(Me, ho));
            Assert.IsTrue(StealthDetection.CanTarget(Foe, ho), "its owner always sees it");
            Assert.AreEqual(0, fighter.Weapon.ShotsFired);
            Assert.IsTrue(ho.GetComponentsInChildren<Renderer>().All(r => r.forceRenderingOff), "not drawn");

            GroundUnit scout = Spawn(Asset("p38"), Far, Ally);
            scout.Weapon.enabled = false;
            float sight = scout.Definition.SightRangeUnity;
            scout.transform.position = Far + new Vector3(sight + 0.5f, 2.5f, 0f);
            Assert.IsFalse(StealthDetection.CanTarget(Me, ho), "outside its detection radius");
            scout.transform.position = Far + new Vector3(sight - 0.5f, 2.5f, 0f);
            Assert.IsTrue(StealthDetection.CanTarget(Me, ho), "detected, shared with the ally");
            for (int i = 0; i < 100 && fighter.Weapon.ShotsFired == 0; i++) Fly(Dt);
            Assert.AreEqual(1, fighter.Weapon.ShotsFired);
            fighter.Weapon.enabled = false;
            LandInFlight(fighter);
            Assert.AreEqual(0f, ho.Health.CurrentHealth, "normal combat: one 1,800 hit on 1,450 armour destroys it");
        }

        [Test]
        public void Stealth_DetectedByADetectorBuilding_NotByAnOrdinaryBase()
        {
            BaseController b = NewBase("Tank", 0f, Far);
            Assert.IsNotNull(BaseCombatState.For(b)); // the game registers every base (NpcEnemyBases)
            GroundUnit ho = Spawn(Asset("ho229"), Far + new Vector3(0f, 0f, -21f), Foe);
            Assert.IsFalse(StealthDetection.CanTarget(Me, ho));
            Grant(ResourceType.Gold, 1000);
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(b, BuildingType.Detector));
            Assert.IsTrue(StealthDetection.CanTarget(Me, ho), "inside the 22 units of a base with a Detector");
            ho.transform.position = Far + new Vector3(0f, 2.5f, -23f);
            Assert.IsFalse(StealthDetection.CanTarget(Me, ho), "outside");
        }

        // ------------------------------------------------------------ Flaks

        [Test]
        public void Flaks_FireAtAircraft_StealthOnlyWhenDetected()
        {
            BaseController foe = NewBase("Tank", 0f, Far);
            foe.SetOwner(Foe);
            Assert.IsNotNull(BaseCombatState.For(foe)); // the game registers every base (NpcEnemyBases)
            UnitDefinition d = Asset("p47"), s = Asset("ho229");
            GroundUnit plane = Spawn(d, Far + new Vector3(0f, 0f, -9f));
            plane.Weapon.enabled = false;
            Fly(6f);
            Assert.Less(plane.Health.CurrentHealth, 1600f, "an aircraft in the Flak band is hit");
            if (plane != null && plane.IsAlive) plane.Remove();
            GroundUnit ho = Spawn(s, Far + new Vector3(0f, 0f, -9f));
            ho.Weapon.enabled = false;
            Fly(6f);
            Assert.AreEqual(1450f, ho.Health.CurrentHealth, "undetected");
            GroundUnit scout = Spawn(Asset("p38"), Far + new Vector3(0f, 0f, -20f), Foe);
            scout.Weapon.enabled = false;
            Fly(6f);
            Assert.Less(ho.Health.CurrentHealth, 1450f, "detected by the defender's P-38");
        }
    }
}
