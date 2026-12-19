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
    /// Row 8 ammunition revision (user specification 2026-12-08):
    ///   - capacities: Ammunition Support Tank 40 supply loads, Karl Ammunition Tank 4 Karl shells, both produced full;
    ///   - automatic transfer (2026-12-19: also without a consumption event, see AmmunitionResupplyTests): 1 round = 1 load,
    ///     multi-round events, partial transfers from a short carrier, the receiver's capacity, nearest carrier first,
    ///     the Karl Ammunition Tank only to the Karl-Gerät, the Ammunition Support Tank never to it, nothing without a near
    ///     carrier, nothing over time;
    ///   - refill purchases at ANY player-owned base (several base types), never at enemy / neutral bases: exact price per
    ///     unit (8,500 Iron, 6,000 Aluminium, 9,000 Fuel), exact deduction, insufficient resources, partial refills,
    ///     capacity limits, the user's two examples;
    ///   - the Row 8 "Refill Ammunition" option (Row 8 only) and its window: vehicle selection, quantity, total, purchase.
    /// </summary>
    public class Row8AmmunitionTests : UnitTestFixture
    {
        private UnitDefinition ammo, karlAmmo, karl, katyusha, gpf, priest, lee;
        private static readonly Vector3 Far = new Vector3(8000f, 0f, 8000f);

        [SetUp]
        public void SetUpAmmunition()
        {
            ammo = Load("Assets/Data/Units/WW2/Support Vehicles/Ammunition Support Tank.asset");
            karlAmmo = Load("Assets/Data/Units/WW2/Support Vehicles/Karl Ammunition Tank.asset");
            lee = Load("Assets/Data/Units/WW2/Multipurpose Tanks/M3 Lee.asset");
            karl = Catalog("karlgeraet");
            katyusha = Catalog("katyusha");
            gpf = Catalog("gpf194");
            priest = Catalog("m7priest");
            UnitAmmunition.Clear();
        }

        [TearDown]
        public void TearDownAmmunition() => UnitAmmunition.Clear();

        private static UnitDefinition Load(string path)
        {
            var d = AssetDatabase.LoadAssetAtPath<UnitDefinition>(path);
            Assert.IsNotNull(d, path);
            return d;
        }

        private static UnitDefinition Catalog(string unitId) => UnitCatalog.Load().units.Single(u => u.unitId == unitId);

        private GroundUnit Spawn(UnitDefinition d, Vector3 position, string owner = null)
        {
            GameObject go = Object.Instantiate(d.prefab, position, Quaternion.identity);
            created.Add(go);
            GroundUnit u = go.GetComponent<GroundUnit>();
            u.Initialize(d, owner ?? BaseController.PlayerOwnerId);
            if (u.Weapon != null) u.Weapon.enabled = false; // ammunition tests: nobody shoots
            return u;
        }

        /// <summary>A point <paramref name="extra"/> beyond the base footprint plus a vehicle footprint (south of the base).</summary>
        private static Vector3 AtBase(BaseController b, float extra = 0.3f)
        {
            Assert.IsTrue(SupportVehicleRules.TryGetFootprint(b, out Vector2 c, out float r));
            return new Vector3(c.x, 0f, c.y - (r + 0.34f + extra));
        }

        private void SetBalance(ResourceType r, long value)
        {
            long now = Bal(r);
            if (now > value) Assert.IsTrue(resources.TrySpend(r, now - value));
            else if (now < value) Grant(r, value - now);
            Assert.AreEqual(value, Bal(r));
        }

        private void GrantRefills(int units)
        {
            foreach (KeyValuePair<ResourceType, long> c in AmmunitionRefillRules.CostPerUnit) Grant(c.Key, c.Value * units);
        }

        // ------------------------------------------------------------ capacities

        [Test]
        public void Capacities_40SupplyLoads_4KarlShells_ProducedFull_NeverAboveOrBelow()
        {
            Assert.AreEqual(40, ammo.ammunitionCapacity);
            Assert.AreEqual("supply loads", ammo.ammunitionUnit);
            Assert.AreEqual(4, karlAmmo.ammunitionCapacity);
            Assert.AreEqual("Karl shells", karlAmmo.ammunitionUnit);
            GroundUnit a = Spawn(ammo, Far);
            GroundUnit k = Spawn(karlAmmo, Far + new Vector3(3f, 0f, 0f));
            Assert.AreEqual(40, UnitAmmunition.Get(a), "produced with its 40 supply loads");
            Assert.AreEqual(4, UnitAmmunition.Get(k), "produced with its 4 Karl shells (no garage loading exists any more)");
            Assert.AreEqual(0, UnitAmmunition.Add(a, 1));
            Assert.AreEqual(0, UnitAmmunition.Add(k, 1));
            UnitAmmunition.Set(a, 999);
            UnitAmmunition.Set(k, 999);
            Assert.AreEqual(40, UnitAmmunition.Get(a));
            Assert.AreEqual(4, UnitAmmunition.Get(k));
            Assert.AreEqual(40, UnitAmmunition.Remove(a, 99));
            Assert.AreEqual(0, UnitAmmunition.Get(a));
            Assert.IsFalse(UnitAmmunition.TryConsume(k, 1), "an ammunition vehicle transfers; it does not consume");
        }

        // ------------------------------------------------------------ automatic transfer after consumption

        [Test]
        public void KarlGeraet_OneTwoThreeShellsConsumed_SameNumberTransferred()
        {
            GroundUnit k = Spawn(karlAmmo, Far);
            GroundUnit g = Spawn(karl, Far + new Vector3(0f, 0f, 1f));
            var events = new List<int>();
            System.Action<GroundUnit, GroundUnit, int> h = (from, to, n) => { if (from == k && to == g) events.Add(n); };
            SupportVehicleSystem.AmmunitionTransferred += h;
            try
            {
                Assert.IsTrue(UnitAmmunition.TryConsume(g, 1));
                Assert.AreEqual(4, UnitAmmunition.Get(g), "1 consumed, 1 transferred at once");
                Assert.AreEqual(3, UnitAmmunition.Get(k));
                Assert.IsTrue(UnitAmmunition.TryConsume(g, 2));
                Assert.AreEqual(4, UnitAmmunition.Get(g), "2 consumed, 2 transferred");
                Assert.AreEqual(1, UnitAmmunition.Get(k));
                UnitAmmunition.Set(k, 4);
                Assert.IsTrue(UnitAmmunition.TryConsume(g, 3));
                Assert.AreEqual(4, UnitAmmunition.Get(g), "3 consumed, 3 transferred");
                Assert.AreEqual(1, UnitAmmunition.Get(k));
                CollectionAssert.AreEqual(new[] { 1, 2, 3 }, events, "one transfer per consumption event, 1:1");
            }
            finally { SupportVehicleSystem.AmmunitionTransferred -= h; }
        }

        [Test]
        public void SupportTank_OneTwoThreeRoundsConsumed_SameNumberOfSupplyLoads()
        {
            GroundUnit a = Spawn(ammo, Far);
            GroundUnit kat = Spawn(katyusha, Far + new Vector3(0.9f, 0f, 0f));
            GroundUnit g = Spawn(gpf, Far + new Vector3(-0.9f, 0f, 0f));
            Assert.IsTrue(UnitAmmunition.TryConsume(kat, 1));
            Assert.AreEqual(20, UnitAmmunition.Get(kat));
            Assert.AreEqual(39, UnitAmmunition.Get(a), "1 round = 1 supply load");
            Assert.IsTrue(UnitAmmunition.TryConsume(g, 2));
            Assert.AreEqual(40, UnitAmmunition.Get(g));
            Assert.AreEqual(37, UnitAmmunition.Get(a), "2 rounds = 2 supply loads");
            Assert.IsTrue(UnitAmmunition.TryConsume(kat, 3));
            Assert.AreEqual(20, UnitAmmunition.Get(kat));
            Assert.AreEqual(34, UnitAmmunition.Get(a), "3 rounds = 3 supply loads (one event)");
        }

        [Test]
        public void ShortCarrier_TransfersOnlyWhatItHas_TheRestFollowsOnceItIsRefilled()
        {
            GroundUnit a = Spawn(ammo, Far);
            GroundUnit g = Spawn(gpf, Far + new Vector3(0f, 0f, 1f));
            UnitAmmunition.Set(a, 2);
            Assert.IsTrue(UnitAmmunition.TryConsume(g, 5));
            Assert.AreEqual(37, UnitAmmunition.Get(g), "5 consumed, only the 2 available transferred");
            Assert.AreEqual(0, UnitAmmunition.Get(a));
            Run(5f, 0.05f);
            Assert.AreEqual(37, UnitAmmunition.Get(g), "no regeneration over time");

            UnitAmmunition.Set(a, 40); // refilled (purchase), still parked next to the GPF
            Run(5f, 0.05f);
            Assert.AreEqual(40, UnitAmmunition.Get(g), "the refilled carrier makes up the missing 3 without a shot");
            Assert.AreEqual(37, UnitAmmunition.Get(a));
            Assert.IsTrue(UnitAmmunition.TryConsume(g, 1));
            Assert.AreEqual(40, UnitAmmunition.Get(g), "1 consumed, 1 transferred at once");
            Assert.AreEqual(36, UnitAmmunition.Get(a));
        }

        [Test]
        public void ReceiverCapacity_IsNeverExceeded()
        {
            GroundUnit k = Spawn(karlAmmo, Far);
            GroundUnit g = Spawn(karl, Far + new Vector3(0f, 0f, 1f));
            Assert.AreEqual(4, UnitAmmunition.Capacity(g));
            Assert.AreEqual(0, SupportVehicleSystem.ReplenishAfterConsumption(g, 3), "a full receiver takes nothing even when asked");
            Assert.AreEqual(4, UnitAmmunition.Get(k));
            UnitAmmunition.Set(g, 3);
            Assert.AreEqual(1, SupportVehicleSystem.ReplenishAfterConsumption(g, 3), "never above its 4 shells");
            Assert.AreEqual(4, UnitAmmunition.Get(g));
            Assert.AreEqual(3, UnitAmmunition.Get(k));
            Assert.AreEqual(0, SupportVehicleRules.TryTransfer(k, g, 5), "direct transfer clamps to the capacity too");
        }

        [Test]
        public void KarlAmmunitionTank_SuppliesOnlyTheKarlGeraet_SupportTankNeverSuppliesIt()
        {
            GroundUnit k = Spawn(karlAmmo, Far);
            GroundUnit kat = Spawn(katyusha, Far + new Vector3(0.9f, 0f, 0f));
            GroundUnit g = Spawn(gpf, Far + new Vector3(-0.9f, 0f, 0f));
            Assert.IsTrue(UnitAmmunition.TryConsume(kat, 2));
            Assert.IsTrue(UnitAmmunition.TryConsume(g, 2));
            Assert.AreEqual(18, UnitAmmunition.Get(kat), "the Karl Ammunition Tank never supplies the Katyusha");
            Assert.AreEqual(38, UnitAmmunition.Get(g), "nor the GPF");
            Assert.AreEqual(4, UnitAmmunition.Get(k));

            UnitRegistry.Clear();
            UnitAmmunition.Clear();
            GroundUnit a = Spawn(ammo, Far + new Vector3(50f, 0f, 0f));
            GroundUnit gerat = Spawn(karl, Far + new Vector3(50f, 0f, 1f));
            Assert.IsTrue(UnitAmmunition.TryConsume(gerat, 2));
            Assert.AreEqual(2, UnitAmmunition.Get(gerat), "Karl shells come only from the Karl Ammunition Tank");
            Assert.AreEqual(40, UnitAmmunition.Get(a));
            Assert.IsFalse(SupportVehicleRules.CanSupply(a, gerat));
            Assert.IsFalse(SupportVehicleRules.CanSupply(k, kat));
            Assert.IsTrue(SupportVehicleRules.CanSupply(k, gerat));
            Assert.IsTrue(SupportVehicleRules.CanSupply(a, kat));
        }

        [Test]
        public void NoNearbyCarrier_NoReplenishment_NoRegenerationOverTime()
        {
            GroundUnit a = Spawn(ammo, Far);
            GroundUnit g = Spawn(gpf, Far + new Vector3(0f, 0f, 6f));
            GroundUnit kat = Spawn(katyusha, Far + new Vector3(500f, 0f, 0f));
            Assert.IsTrue(UnitAmmunition.TryConsume(g, 4));
            Assert.IsTrue(UnitAmmunition.TryConsume(kat, 4));
            Assert.AreEqual(36, UnitAmmunition.Get(g), "carrier too far: nothing");
            Assert.AreEqual(16, UnitAmmunition.Get(kat), "no carrier at all: nothing");
            Run(30f, 0.1f);
            Assert.AreEqual(36, UnitAmmunition.Get(g), "never regenerates");
            Assert.AreEqual(16, UnitAmmunition.Get(kat));
            Assert.AreEqual(40, UnitAmmunition.Get(a));

            // Moving next to it later refills it (2026-12-19).
            g.transform.position = Far + new Vector3(0f, 0f, 1f);
            Run(5f, 0.05f);
            Assert.AreEqual(40, UnitAmmunition.Get(g));
            Assert.AreEqual(36, UnitAmmunition.Get(a));

            // An enemy carrier never supplies.
            GroundUnit enemyCarrier = Spawn(ammo, Far + new Vector3(500f, 0f, 1f), "ENEMY_GROUND");
            Assert.IsTrue(UnitAmmunition.TryConsume(kat, 1));
            Assert.AreEqual(15, UnitAmmunition.Get(kat));
            Assert.AreEqual(40, UnitAmmunition.Get(enemyCarrier));
        }

        [Test]
        public void NoConsumption_StillRefilled()
        {
            GroundUnit a = Spawn(ammo, Far);
            GroundUnit k = Spawn(karlAmmo, Far + new Vector3(2f, 0f, 0f));
            GroundUnit g = Spawn(gpf, Far + new Vector3(0f, 0f, 1f));
            GroundUnit gerat = Spawn(karl, Far + new Vector3(2f, 0f, 1f));
            UnitAmmunition.Set(g, 10); // lowered without a consumption event (e.g. a save restore)
            UnitAmmunition.Set(gerat, 1);
            Run(30f, 0.1f);
            Assert.AreEqual(40, UnitAmmunition.Get(g), "no shot needed");
            Assert.AreEqual(4, UnitAmmunition.Get(gerat));
            Assert.AreEqual(10, UnitAmmunition.Get(a), "40 - 30");
            Assert.AreEqual(1, UnitAmmunition.Get(k), "4 - 3");
            Assert.IsFalse(UnitAmmunition.TryConsume(gerat, 5), "cannot consume more than it holds");
            Assert.AreEqual(4, UnitAmmunition.Get(gerat));
            Assert.AreEqual(1, UnitAmmunition.Get(k), "a refused consumption transfers nothing");
            Assert.IsFalse(UnitAmmunition.TryConsume(g, 0));
            Assert.AreEqual(10, UnitAmmunition.Get(a));
            Assert.AreEqual(0, UnitAmmunition.Capacity(Spawn(priest, Far + new Vector3(-2f, 0f, 0f))), "unlimited ammunition: nothing to consume or supply");
            Assert.IsFalse(UnitAmmunition.TryConsume(Spawn(lee, Far + new Vector3(-4f, 0f, 0f)), 1), "a unit without limited ammunition consumes nothing");
        }

        [Test]
        public void ManyUnitsAndEvents_SharedCarrier_NearestCarrierFirst_TotalsExact()
        {
            GroundUnit near = Spawn(ammo, Far + new Vector3(0f, 0f, 0.8f));
            GroundUnit second = Spawn(ammo, Far + new Vector3(0f, 0f, -1.1f));
            GroundUnit kat = Spawn(katyusha, Far);
            GroundUnit g = Spawn(gpf, Far + new Vector3(1f, 0f, 0f));
            UnitAmmunition.Set(near, 3);
            var transfers = new List<string>();
            System.Action<GroundUnit, GroundUnit, int> h = (from, to, n) => transfers.Add($"{(from == near ? "near" : "second")}->{(to == kat ? "kat" : "gpf")}:{n}");
            SupportVehicleSystem.AmmunitionTransferred += h;
            try
            {
                Assert.IsTrue(UnitAmmunition.TryConsume(kat, 2));
                Assert.IsTrue(UnitAmmunition.TryConsume(g, 4));
                Assert.IsTrue(UnitAmmunition.TryConsume(kat, 5));
                Assert.IsTrue(UnitAmmunition.TryConsume(g, 1));
                Assert.AreEqual(20, UnitAmmunition.Get(kat), "every event replenished");
                Assert.AreEqual(40, UnitAmmunition.Get(g));
                Assert.AreEqual(0, UnitAmmunition.Get(near), "the nearest carrier gave its 3 first");
                Assert.AreEqual(40 - (12 - 3), UnitAmmunition.Get(second), "the second gave the rest: 12 consumed in total, 12 transferred");
                Assert.AreEqual("near->kat:2", transfers[0]);
                Assert.AreEqual(12, transfers.Sum(t => int.Parse(t.Substring(t.IndexOf(':') + 1))));
            }
            finally { SupportVehicleSystem.AmmunitionTransferred -= h; }
        }

        [Test]
        public void ArtilleryFiring_SpendsOneRoundPerShot_ReplacedByTheNearCarrier()
        {
            GroundUnit k = Spawn(karlAmmo, Far + new Vector3(0f, 0f, -1f));
            GroundUnit g = Spawn(karl, Far);
            g.Weapon.enabled = true;
            UnitDefinition targetDef = Object.Instantiate(def);
            targetDef.armour = 1e7f;
            created.Add(targetDef);
            GroundUnit target = Spawn(targetDef, Far + new Vector3(0f, 0f, 6f), "ENEMY_GROUND");
            Run(80f, 0.05f);
            int shots = g.Weapon.ShotsFired;
            Assert.Greater(shots, 1, "the Karl-Gerät fires on its reload as before");
            Assert.LessOrEqual(shots, 4);
            Assert.AreEqual(4, UnitAmmunition.Get(g), "Fix 9: every shot is spent and replaced 1:1 by the near carrier");
            Assert.AreEqual(4 - shots, UnitAmmunition.Get(k), "from the carrier's own shells");
            Assert.Less(target.Health.CurrentHealth, target.Health.MaxHealth);
        }

        // ------------------------------------------------------------ refill locations

        [Test]
        public void Refill_AtAnyOwnedBase_OfEveryType()
        {
            foreach (string type in new[] { "Tank", "Heli", "Air", "Naval", "Rail", "Heli Naval", "Air Rail" })
            {
                UnitRegistry.Clear();
                UnitAmmunition.Clear();
                BaseController b = NewBase(type);
                GroundUnit a = Spawn(ammo, AtBase(b));
                UnitAmmunition.Set(a, 30);
                GrantRefills(10);
                Assert.IsTrue(SupportVehicleRules.IsRefillLocation(a, b), type);
                Assert.AreEqual(AmmunitionRefillResult.Refilled, AmmunitionRefill.TryPurchase(b, a, 10, resources), type + ": any base you own");
                Assert.AreEqual(40, UnitAmmunition.Get(a), type);
            }
        }

        [Test]
        public void Refill_RefusedAtEnemyAndNeutralBases_AndAwayFromTheBase()
        {
            BaseController enemy = NewBase("Tank");
            enemy.SetOwner("ENEMY_GROUND");
            BaseController neutral = NewBase("Tank");
            neutral.SetOwner(BaseController.NeutralOwnerId);
            BaseController own = NewBase("Tank");
            GrantRefills(40);
            long iron = Bal(ResourceType.Iron);
            foreach (BaseController b in new[] { enemy, neutral })
            {
                GroundUnit a = Spawn(ammo, AtBase(b));
                UnitAmmunition.Set(a, 10);
                Assert.IsFalse(SupportVehicleRules.IsRefillLocation(a, b));
                Assert.AreEqual(AmmunitionRefillResult.NotOwned, AmmunitionRefill.TryPurchase(b, a, 5, resources), b.OwnerId);
                Assert.AreEqual(10, UnitAmmunition.Get(a));
            }

            GroundUnit away = Spawn(karlAmmo, AtBase(own, 4f));
            UnitAmmunition.Set(away, 1);
            Assert.AreEqual(AmmunitionRefillResult.NotAtBase, AmmunitionRefill.TryPurchase(own, away, 1, resources), "must be parked at the base");
            GroundUnit enemyVehicle = Spawn(ammo, AtBase(own, 0.5f), "ENEMY_GROUND");
            UnitAmmunition.Set(enemyVehicle, 1);
            Assert.AreEqual(AmmunitionRefillResult.VehicleNotOwned, AmmunitionRefill.TryPurchase(own, enemyVehicle, 1, resources));
            Assert.AreEqual(AmmunitionRefillResult.NotAnAmmunitionVehicle, AmmunitionRefill.TryPurchase(own, Spawn(katyusha, AtBase(own, 0.2f)), 1, resources));
            Assert.AreEqual(AmmunitionRefillResult.NoVehicle, AmmunitionRefill.TryPurchase(own, null, 1, resources));
            Assert.AreEqual(AmmunitionRefillResult.InvalidBase, AmmunitionRefill.TryPurchase(null, away, 1, resources));
            Assert.AreEqual(iron, Bal(ResourceType.Iron), "nothing was charged");
        }

        [Test]
        public void Refill_NoFreeLoadingAnyMore_OwnedBaseAloneAddsNothing()
        {
            BaseController own = NewBase("Tank");
            GroundUnit k = Spawn(karlAmmo, AtBase(own));
            GroundUnit a = Spawn(ammo, AtBase(own, 0.8f));
            UnitAmmunition.Set(k, 0);
            UnitAmmunition.Set(a, 0);
            Run(30f, 0.1f);
            Assert.AreEqual(0, UnitAmmunition.Get(k), "parked at an owned base: nothing is added without a purchase");
            Assert.AreEqual(0, UnitAmmunition.Get(a));
        }

        // ------------------------------------------------------------ prices, deduction, limits

        [Test]
        public void Price_PerAmmunitionUnit_ExactForEveryQuantity()
        {
            Assert.AreEqual(8500, AmmunitionRefillRules.IronPerUnit);
            Assert.AreEqual(6000, AmmunitionRefillRules.AluminiumPerUnit);
            Assert.AreEqual(9000, AmmunitionRefillRules.FuelPerUnit);
            CollectionAssert.AreEqual(new[] { ResourceType.Iron, ResourceType.Aluminium, ResourceType.Fuel }, AmmunitionRefillRules.CostPerUnit.Select(c => c.Key).ToArray(), "all three, nothing else");
            for (int n = 1; n <= 40; n++)
            {
                Assert.AreEqual(8500L * n, AmmunitionRefillRules.Cost(ResourceType.Iron, n));
                Assert.AreEqual(6000L * n, AmmunitionRefillRules.Cost(ResourceType.Aluminium, n));
                Assert.AreEqual(9000L * n, AmmunitionRefillRules.Cost(ResourceType.Fuel, n));
                Assert.AreEqual(0, AmmunitionRefillRules.Cost(ResourceType.Gold, n));
                Assert.AreEqual(0, AmmunitionRefillRules.Cost(ResourceType.Military, n));
            }

            Assert.AreEqual("85,000 Iron · 60,000 Aluminium · 90,000 Fuel", AmmunitionRefill.CostText(10));
        }

        [Test]
        public void Example_SupportTank_20To30_Costs85k60k90k_ExactDeduction()
        {
            BaseController b = NewBase("Tank");
            GroundUnit a = Spawn(ammo, AtBase(b));
            UnitAmmunition.Set(a, 20);
            GrantRefills(10);
            var before = new Dictionary<ResourceType, long>();
            foreach (ResourceType r in new[] { ResourceType.Iron, ResourceType.Aluminium, ResourceType.Fuel, ResourceType.Concrete, ResourceType.Gold, ResourceType.Military })
                before[r] = Bal(r);
            AmmunitionRefillQuote q = AmmunitionRefill.Evaluate(b, a, 10, resources);
            Assert.AreEqual(AmmunitionRefillResult.Available, q.status);
            Assert.AreEqual(85000, q.CostOf(ResourceType.Iron));
            Assert.AreEqual(60000, q.CostOf(ResourceType.Aluminium));
            Assert.AreEqual(90000, q.CostOf(ResourceType.Fuel));
            Assert.AreEqual(AmmunitionRefillResult.Refilled, AmmunitionRefill.TryPurchase(b, a, 10, resources));
            Assert.AreEqual(30, UnitAmmunition.Get(a), "20/40 + 10 = 30/40");
            Assert.AreEqual(before[ResourceType.Iron] - 85000, Bal(ResourceType.Iron));
            Assert.AreEqual(before[ResourceType.Aluminium] - 60000, Bal(ResourceType.Aluminium));
            Assert.AreEqual(before[ResourceType.Fuel] - 90000, Bal(ResourceType.Fuel));
            Assert.AreEqual(before[ResourceType.Concrete], Bal(ResourceType.Concrete), "nothing else charged");
            Assert.AreEqual(before[ResourceType.Gold], Bal(ResourceType.Gold));
            Assert.AreEqual(before[ResourceType.Military], Bal(ResourceType.Military));
        }

        [Test]
        public void Example_KarlTank_2To4_Costs17k12k18k()
        {
            BaseController b = NewBase("Rail");
            GroundUnit k = Spawn(karlAmmo, AtBase(b));
            UnitAmmunition.Set(k, 2);
            GrantRefills(2);
            long iron = Bal(ResourceType.Iron), al = Bal(ResourceType.Aluminium), fuel = Bal(ResourceType.Fuel);
            Assert.AreEqual(AmmunitionRefillResult.Refilled, AmmunitionRefill.TryPurchase(b, k, 2, resources));
            Assert.AreEqual(4, UnitAmmunition.Get(k), "2/4 + 2 = 4/4");
            Assert.AreEqual(iron - 17000, Bal(ResourceType.Iron));
            Assert.AreEqual(al - 12000, Bal(ResourceType.Aluminium));
            Assert.AreEqual(fuel - 18000, Bal(ResourceType.Fuel));
        }

        [Test]
        public void InsufficientResources_RefusedAtomically_NothingChargedOrAdded()
        {
            BaseController b = NewBase("Tank");
            GroundUnit a = Spawn(ammo, AtBase(b));
            UnitAmmunition.Set(a, 0);
            foreach (ResourceType short_ in new[] { ResourceType.Iron, ResourceType.Aluminium, ResourceType.Fuel })
            {
                SetBalance(ResourceType.Iron, 85000);
                SetBalance(ResourceType.Aluminium, 60000);
                SetBalance(ResourceType.Fuel, 90000);
                SetBalance(short_, AmmunitionRefillRules.Cost(short_, 10) - 1);
                AmmunitionRefillQuote q = AmmunitionRefill.Evaluate(b, a, 10, resources);
                Assert.AreEqual(AmmunitionRefillResult.InsufficientResources, q.status, short_.ToString());
                Assert.AreEqual(1, q.missing.Single(m => m.Key == short_).Value, short_ + ": 1 short");
                StringAssert.Contains("Not enough resources", AmmunitionRefill.StatusText(q));
                Assert.AreEqual(AmmunitionRefillResult.InsufficientResources, AmmunitionRefill.TryPurchase(b, a, 10, resources));
                Assert.AreEqual(0, UnitAmmunition.Get(a), short_ + ": nothing added");
                Assert.AreEqual(short_ == ResourceType.Iron ? 84999 : 85000, Bal(ResourceType.Iron), short_ + ": nothing charged");
                Assert.AreEqual(short_ == ResourceType.Aluminium ? 59999 : 60000, Bal(ResourceType.Aluminium));
                Assert.AreEqual(short_ == ResourceType.Fuel ? 89999 : 90000, Bal(ResourceType.Fuel));
                // A smaller quantity the player CAN afford still works (partial refill).
                Assert.AreEqual(AmmunitionRefillResult.Refilled, AmmunitionRefill.TryPurchase(b, a, 9, resources), short_ + ": 9 affordable");
                Assert.AreEqual(9, UnitAmmunition.Get(a));
                UnitAmmunition.Set(a, 0);
            }
        }

        [Test]
        public void PartialRefill_CapacityLimits_FullVehiclePrevented()
        {
            BaseController b = NewBase("Tank");
            GroundUnit a = Spawn(ammo, AtBase(b));
            GroundUnit k = Spawn(karlAmmo, AtBase(b, 0.9f));
            GrantRefills(100);
            Assert.AreEqual(AmmunitionRefillResult.AlreadyFull, AmmunitionRefill.TryPurchase(b, a, 1, resources), "full: purchase prevented");
            Assert.AreEqual(AmmunitionRefillResult.AlreadyFull, AmmunitionRefill.TryPurchase(b, k, 1, resources));
            UnitAmmunition.Set(a, 35);
            Assert.AreEqual(AmmunitionRefillResult.ExceedsCapacity, AmmunitionRefill.TryPurchase(b, a, 6, resources), "6 do not fit into 35/40");
            Assert.AreEqual(AmmunitionRefillResult.InvalidQuantity, AmmunitionRefill.TryPurchase(b, a, 0, resources));
            Assert.AreEqual(AmmunitionRefillResult.InvalidQuantity, AmmunitionRefill.TryPurchase(b, a, -3, resources));
            Assert.AreEqual(35, UnitAmmunition.Get(a));
            Assert.AreEqual(AmmunitionRefillResult.Refilled, AmmunitionRefill.TryPurchase(b, a, 2, resources), "partial");
            Assert.AreEqual(37, UnitAmmunition.Get(a));
            Assert.AreEqual(AmmunitionRefillResult.Refilled, AmmunitionRefill.TryPurchase(b, a, 3, resources), "exactly to the capacity");
            Assert.AreEqual(40, UnitAmmunition.Get(a));
            UnitAmmunition.Set(k, 0);
            Assert.AreEqual(AmmunitionRefillResult.ExceedsCapacity, AmmunitionRefill.TryPurchase(b, k, 5, resources), "Karl: 4 at most");
            Assert.AreEqual(AmmunitionRefillResult.Refilled, AmmunitionRefill.TryPurchase(b, k, 4, resources));
            Assert.AreEqual(4, UnitAmmunition.Get(k));
            Assert.AreEqual(AmmunitionRefillResult.AlreadyFull, AmmunitionRefill.TryPurchase(b, k, 1, resources));
        }

        [Test]
        public void Refill_RefusedWhileDeploying()
        {
            BaseController b = NewBase("Tank");
            GroundUnit a = Spawn(ammo, AtBase(b));
            UnitAmmunition.Set(a, 0);
            a.BeginDeployment(b, -1, new List<Vector3> { AtBase(b) + new Vector3(0f, 0f, -40f) }, 0f);
            GrantRefills(1);
            Assert.AreEqual(AmmunitionRefillResult.VehicleNotReady, AmmunitionRefill.TryPurchase(b, a, 1, resources));
        }

        // ------------------------------------------------------------ menu option and window

        [Test]
        public void MenuOption_Row8Only_AfterTheSevenTroops()
        {
            var layout = new BaseMenuGridLayout();
            Assert.IsTrue(BaseMenuAmmunitionRefillOption.ResolveCell(layout, out int r, out int c));
            Assert.AreEqual(BaseMenuCategory.Special, layout.rows[r].category, "Row 8 only");
            Assert.AreEqual(7, r);
            Assert.AreEqual(layout.rows[r].firstSlotColumn + 7, c, "Box 8: the first box after the seven troops (the artwork has 8 per category row)");
            Assert.AreEqual(layout.ColumnCount - 1, c, "the last box of the row");
            foreach (UnitDefinition u in UnitCatalog.Load().units)
            {
                Assert.IsTrue(BaseMenuUnitProductionOption.ResolveCell(layout, u, out int ur, out int uc));
                Assert.IsFalse(ur == r && uc == c, u.displayName + " does not share the cell");
            }

            Assert.AreEqual(7, UnitCatalog.Load().units.Count(u => u.menuCategory == BaseMenuCategory.Special), "the seven Row 8 troops are unchanged");
        }

        [Test]
        public void MenuOption_BadgeAndHoverTexts()
        {
            BaseController own = NewBase("Tank");
            BaseController enemy = NewBase("Tank");
            enemy.SetOwner("ENEMY_GROUND");
            var list = new List<GroundUnit>();
            Assert.IsNull(BaseMenuAmmunitionRefillOption.Badge(null, list));
            Assert.AreEqual("NOT YOUR BASE", BaseMenuAmmunitionRefillOption.Badge(enemy, list));
            Assert.AreEqual("NO AMMO VEHICLE", BaseMenuAmmunitionRefillOption.Badge(own, list));
            Spawn(ammo, AtBase(own));
            Spawn(karlAmmo, AtBase(own, 0.9f));
            Spawn(katyusha, AtBase(own, 0.6f));
            Spawn(ammo, AtBase(own, 6f));
            AmmunitionRefill.VehiclesAt(own, list);
            Assert.AreEqual(2, list.Count, "the two ammunition vehicles parked at the base (not the Katyusha, not the one away)");
            Assert.AreEqual("REFILL (2)", BaseMenuAmmunitionRefillOption.Badge(own, list));
            var rows = new List<KeyValuePair<string, string>>();
            BaseMenuInfoPanel.Content content = BaseMenuAmmunitionRefillOption.BuildContent(own, list, rows);
            Assert.AreEqual("REFILL AMMUNITION", content.title);
            Assert.AreEqual("8,500", rows.Single(x => x.Key == "Iron per unit").Value);
            Assert.AreEqual("6,000", rows.Single(x => x.Key == "Aluminium per unit").Value);
            Assert.AreEqual("9,000", rows.Single(x => x.Key == "Fuel per unit").Value);
            Assert.AreEqual("2", rows.Single(x => x.Key == "Vehicles at this base").Value);
            BaseMenuAmmunitionRefillOption.BuildContent(enemy, list, rows);
            Assert.AreEqual("Not your base", rows.Single(x => x.Key == "Availability").Value);
        }

        [Test]
        public void Window_SelectVehicle_ChooseQuantity_ShowsTotal_Buys()
        {
            var canvasGo = new GameObject("Test Canvas", typeof(Canvas));
            created.Add(canvasGo);
            var window = new BaseMenuAmmunitionRefillWindow(canvasGo.transform);
            BaseController b = NewBase("Tank");
            GroundUnit a = Spawn(ammo, AtBase(b));
            GroundUnit k = Spawn(karlAmmo, AtBase(b, 0.9f));
            UnitAmmunition.Set(a, 20);
            UnitAmmunition.Set(k, 2);
            GrantRefills(12);
            long iron = Bal(ResourceType.Iron), al = Bal(ResourceType.Aluminium), fuel = Bal(ResourceType.Fuel);

            window.Open(b, k);
            Assert.IsTrue(window.IsOpen);
            Assert.AreSame(k, window.SelectedVehicle, "starts on the vehicle selected on the map");
            Assert.AreEqual(2, window.Vehicles.Count);
            StringAssert.StartsWith("Karl Ammunition Tank", window.VehicleText.text);
            Assert.AreEqual("2 / 4 Karl shells", window.AmmunitionText.text);
            window.SetMaxQuantity();
            Assert.AreEqual(2, window.Quantity, "MAX = the remaining capacity");
            window.StepQuantity(1);
            Assert.AreEqual(2, window.Quantity, "never above the remaining capacity");
            Assert.AreEqual("Total for 2: 17,000 Iron · 12,000 Aluminium · 18,000 Fuel", window.CostText.text, "total shown before confirming");
            Assert.IsTrue(window.BuyButton.interactable);
            Assert.AreEqual(AmmunitionRefillResult.Refilled, window.Buy());
            Assert.AreEqual(4, UnitAmmunition.Get(k));
            window.Refresh(null);
            Assert.AreEqual("FULL", window.BuyText.text);
            Assert.IsFalse(window.BuyButton.interactable, "full: purchase prevented");

            window.SelectNext(1);
            Assert.AreSame(a, window.SelectedVehicle);
            Assert.AreEqual(1, window.Quantity);
            window.SetQuantity(10);
            Assert.AreEqual("Total for 10: 85,000 Iron · 60,000 Aluminium · 90,000 Fuel", window.CostText.text);
            Assert.AreEqual(AmmunitionRefillResult.Refilled, window.Buy());
            Assert.AreEqual(30, UnitAmmunition.Get(a));
            Assert.AreEqual(iron - 17000 - 85000, Bal(ResourceType.Iron));
            Assert.AreEqual(al - 12000 - 60000, Bal(ResourceType.Aluminium));
            Assert.AreEqual(fuel - 18000 - 90000, Bal(ResourceType.Fuel));

            // Unaffordable: the button is disabled and a direct buy is refused.
            SetBalance(ResourceType.Fuel, 0);
            window.SetQuantity(1);
            Assert.IsFalse(window.BuyButton.interactable);
            Assert.AreEqual(AmmunitionRefillResult.InsufficientResources, window.Buy());
            Assert.AreEqual(30, UnitAmmunition.Get(a));
            StringAssert.Contains("Not enough resources", window.Feedback);

            window.Close();
            Assert.IsFalse(window.IsOpen);
            window.Destroy();
        }

        [Test]
        public void Window_EnemyBase_NotYourBase_NoPurchase()
        {
            var canvasGo = new GameObject("Test Canvas", typeof(Canvas));
            created.Add(canvasGo);
            var window = new BaseMenuAmmunitionRefillWindow(canvasGo.transform);
            BaseController enemy = NewBase("Tank");
            enemy.SetOwner("ENEMY_GROUND");
            window.Open(enemy);
            Assert.AreEqual(0, window.Vehicles.Count);
            Assert.IsFalse(window.BuyButton.interactable);
            StringAssert.Contains("NOT YOUR BASE", window.FeedbackText.text);
            window.Destroy();
        }
    }
}
