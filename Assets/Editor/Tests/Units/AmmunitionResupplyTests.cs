using System.Collections.Generic;
using System.Linq;
using Ironveil.Economy;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Ironveil.Units.Tests
{
    /// <summary>
    /// Ammunition resupply (user rules 2026-12-19): who may refill whom (Karl-Gerät, air units, everybody else), own and
    /// allied against enemy and neutral suppliers, the base radius, finite vehicle loads, empty troops, and the group total
    /// after every refill. Every round from a base is paid by the receiving player (8,500 Iron, 6,000 Aluminium, 9,000 Fuel).
    /// Nobody fires in these tests unless stated; game time does not advance the ledger here, so there is no income.
    /// </summary>
    public class AmmunitionResupplyTests : UnitTestFixture
    {
        private const string Me = BaseController.PlayerOwnerId;
        private const string Ally = "ALLY";
        private const string Enemy = BaseController.NpcEnemyOwnerId;
        private static readonly Vector3 Far = new Vector3(8000f, 0f, 8000f);
        private static float Radius => UnitDeploymentSettings.Current.baseResupplyRadius;

        private sealed class AlliedWithPlayer : IAllianceRelations
        {
            public bool AreAllied(string a, string b) => (a == Me && b == Ally) || (a == Ally && b == Me);
        }

        private sealed class EverybodyAllied : IAllianceRelations
        {
            public bool AreAllied(string a, string b) => true;
        }

        [SetUp]
        public void SetUpResupply()
        {
            UnitAmmunition.Clear();
            RepairCraneService.Alliances = new AlliedWithPlayer();
            foreach (KeyValuePair<ResourceType, long> c in AmmunitionRefillRules.CostPerUnit) SetBalance(c.Key, c.Value * 1000);
        }

        private void SetBalance(ResourceType r, long value)
        {
            long now = Bal(r);
            if (now > value) Assert.IsTrue(resources.TrySpend(r, now - value));
            else if (now < value) Grant(r, value - now);
        }

        private void SetBalances(long iron, long aluminium, long fuel)
        {
            SetBalance(ResourceType.Iron, iron);
            SetBalance(ResourceType.Aluminium, aluminium);
            SetBalance(ResourceType.Fuel, fuel);
        }

        private void AssertBalances(long iron, long aluminium, long fuel, string message = null) =>
            Assert.AreEqual((iron, aluminium, fuel), (Bal(ResourceType.Iron), Bal(ResourceType.Aluminium), Bal(ResourceType.Fuel)), message);

        [TearDown]
        public void TearDownResupply()
        {
            UnitAmmunition.Clear();
            RepairCraneService.Alliances = null;
        }

        private static UnitDefinition Catalog(string id) => UnitCatalog.Load().units.Single(u => u.unitId == id);

        private GroundUnit Spawn(string id, Vector3 at, string owner = Me, int? rounds = null) => Spawn(Catalog(id), at, owner, rounds);

        private GroundUnit Spawn(UnitDefinition d, Vector3 at, string owner, int? rounds)
        {
            GameObject go = Object.Instantiate(d.prefab, at, Quaternion.identity);
            created.Add(go);
            GroundUnit u = go.GetComponent<GroundUnit>();
            u.Initialize(d, owner);
            u.Weapon.enabled = false;
            if (rounds.HasValue) UnitAmmunition.Set(u, rounds.Value);
            return u;
        }

        private static void MakeTough(GroundUnit u) => u.Health.Configure(u, 1e8f); // enemy Flaks may shoot at it

        private static Vector3 From(BaseController b, float distance) => b.transform.position + new Vector3(0f, 0f, -distance);

        private BaseController BaseOf(string owner, string type = "Tank")
        {
            BaseController b = NewBase(type);
            b.SetOwner(owner);
            return b;
        }

        private static int Get(GroundUnit u) => UnitAmmunition.Get(u);

        // ------------------------------------------------------------ who supplies whom

        [Test]
        public void KarlGeraet_OnlyFromTheKarlAmmunitionTank()
        {
            GroundUnit karl = Spawn("karlgeraet", Far, Me, 0);
            GroundUnit support = Spawn("ammosupporttank", Far + new Vector3(1f, 0f, 0f));
            BaseController b = BaseOf(Me);
            GroundUnit atBase = Spawn("karlgeraet", From(b, 8f), Me, 1);
            Run(3f);
            Assert.AreEqual(0, Get(karl), "not from a normal Ammunition Support Tank");
            Assert.AreEqual(40, Get(support));
            Assert.AreEqual(1, Get(atBase), "not from a base");

            GroundUnit shells = Spawn("karlammotank", Far + new Vector3(-1f, 0f, 0f));
            Run(1f);
            Assert.AreEqual(4, Get(karl), "from empty, without a shot");
            Assert.AreEqual(0, Get(shells));
            Assert.AreEqual(0, karl.Weapon.ShotsFired);
        }

        [Test]
        public void OtherTroops_FromTheSupportTank_NotFromTheKarlAmmunitionTank()
        {
            foreach (string id in new[] { "katyusha", "gpf194" })
            {
                GroundUnit gun = Spawn(id, Far, Me, 0);
                int capacity = UnitAmmunition.Capacity(gun);
                GroundUnit shells = Spawn("karlammotank", Far + new Vector3(1f, 0f, 0f));
                Run(2f);
                Assert.AreEqual(0, Get(gun), id);
                Assert.AreEqual(4, Get(shells), id);
                GroundUnit support = Spawn("ammosupporttank", Far + new Vector3(-1f, 0f, 0f));
                Run(1f);
                Assert.AreEqual(capacity, Get(gun), id + ": refilled without firing");
                Assert.AreEqual(40 - capacity, Get(support), id + ": deducted");
                foreach (GroundUnit u in new[] { gun, shells, support }) u.Remove();
            }
        }

        [Test]
        public void AirUnits_FromNobody_RailAndNavalLikeEveryOtherTroop()
        {
            // No air troop exists yet: the rule is on the unit's domain, shown on copies of a real troop.
            BaseController b = BaseOf(Me);
            foreach (UnitDomain domain in new[] { UnitDomain.Helicopter, UnitDomain.Aircraft, UnitDomain.Rail, UnitDomain.Naval })
            {
                UnitDefinition d = Object.Instantiate(Catalog("katyusha"));
                d.domain = domain;
                created.Add(d);
                bool air = domain == UnitDomain.Helicopter || domain == UnitDomain.Aircraft;
                GroundUnit field = Spawn(d, Far, Me, 3), home = Spawn(d, From(b, 8f), Me, 3);
                GroundUnit support = Spawn("ammosupporttank", Far + new Vector3(1f, 0f, 0f));
                GroundUnit shells = Spawn("karlammotank", Far + new Vector3(-1f, 0f, 0f));
                Run(2f);
                Assert.AreEqual(air ? 3 : 20, Get(field), domain + " beside both ammunition tanks");
                Assert.AreEqual(air ? 3 : 20, Get(home), domain + " at its own base");
                Assert.AreEqual(4, Get(shells));
                foreach (GroundUnit u in new[] { field, home, support, shells }) u.Remove();
            }
        }

        [Test]
        public void UnlimitedTroops_AndAmmunitionVehicles_AreNotReceivers()
        {
            BaseController b = BaseOf(Me);
            int refills = 0;
            System.Action<BaseController, GroundUnit, int> h = (x, y, n) => refills++;
            SupportVehicleSystem.BaseResupplied += h;
            try
            {
                GroundUnit wespe = Spawn("wespe", From(b, 8f));
                GroundUnit support = Spawn("ammosupporttank", From(b, 9f), Me, 5);
                GroundUnit shells = Spawn("karlammotank", From(b, 10f), Me, 0);
                Run(3f);
                Assert.AreEqual(0, refills);
                Assert.IsFalse(UnitAmmunition.HasCapacity(wespe));
                Assert.IsTrue(UnitAmmunition.CanShoot(wespe));
                Assert.AreEqual(5, Get(support), "vehicles are refilled by purchase only, as before");
                Assert.AreEqual(0, Get(shells));
            }
            finally { SupportVehicleSystem.BaseResupplied -= h; }
        }

        // ------------------------------------------------------------ bases

        [Test]
        public void OwnBase_InsideTheRadius_NotOutside_EveryBaseType()
        {
            Assert.AreEqual(15f, Radius);
            foreach (string type in new[] { "Tank", "Air", "Naval", "Rail", "Heli", "Air Naval", "Air Rail", "Heli Naval", "Heli Rail" })
            {
                BaseController b = BaseOf(Me, type);
                GroundUnit inside = Spawn("katyusha", From(b, Radius - 0.05f), Me, 0);
                GroundUnit outside = Spawn("gpf194", From(b, Radius + 0.05f), Me, 0);
                Run(2f);
                Assert.AreEqual(20, Get(inside), type);
                Assert.AreEqual(0, Get(outside), type);
                outside.transform.position = From(b, Radius - 0.05f);
                Run(0.5f);
                Assert.AreEqual(40, Get(outside), type + ": refilled after entering");
            }
        }

        [Test]
        public void BaseInReach_KeepsTheVehiclesLoad()
        {
            BaseController b = BaseOf(Me);
            GroundUnit gun = Spawn("gpf194", From(b, 8f), Me, 10);
            GroundUnit support = Spawn("ammosupporttank", From(b, 9f));
            Run(1f);
            Assert.AreEqual(40, Get(gun));
            Assert.AreEqual(40, Get(support), "the base supplied it: not both");
        }

        // ------------------------------------------------------------ price of a base refill

        [Test]
        public void BaseRefill_OneRound_AndManyRounds_ExactPrice_OnePaymentPerResource()
        {
            BaseController b = BaseOf(Me);
            SetBalances(1000000, 1000000, 1000000);
            GroundUnit gun = Spawn("gpf194", From(b, 8f), Me, 39);
            Run(2f);
            Assert.AreEqual(40, Get(gun));
            AssertBalances(1000000 - 8500, 1000000 - 6000, 1000000 - 9000, "one round; a full troop costs nothing more");

            int payments = 0;
            System.Action<ResourceChange> h = c => payments++;
            resources.ResourceChanged += h;
            SetBalances(1000000, 1000000, 1000000);
            payments = 0;
            UnitAmmunition.Set(gun, 3); // 37 missing
            Run(2f);
            resources.ResourceChanged -= h;
            Assert.AreEqual(40, Get(gun));
            AssertBalances(1000000 - 37 * 8500, 1000000 - 37 * 6000, 1000000 - 37 * 9000, "37 rounds");
            Assert.AreEqual(3, payments, "one payment per resource: 37 payments would start 37 income cycles each");
        }

        [Test]
        public void BaseRefill_Partial_WhenResourcesRunLow_ContinuesWhenTheyReturn()
        {
            BaseController b = BaseOf(Me);
            SetBalances(5 * 8500 + 8499, 1000000, 1000000);
            GroundUnit gun = Spawn("katyusha", From(b, 8f), Me, 0);
            Run(3f);
            Assert.AreEqual(5, Get(gun), "five rounds affordable");
            AssertBalances(8499, 1000000 - 5 * 6000, 1000000 - 5 * 9000, "never negative, nothing for the sixth");
            Grant(ResourceType.Iron, 1);
            Run(1f);
            Assert.AreEqual(6, Get(gun));
            AssertBalances(0, 1000000 - 6 * 6000, 1000000 - 6 * 9000);
        }

        [TestCase(8499, 6000, 9000)]
        [TestCase(8500, 5999, 9000)]
        [TestCase(8500, 6000, 8999)]
        [TestCase(0, 0, 0)]
        public void BaseRefill_AnyResourceShort_NoRound_NoDeduction(int iron, int aluminium, int fuel)
        {
            BaseController b = BaseOf(Me);
            SetBalances(iron, aluminium, fuel);
            GroundUnit gun = Spawn("katyusha", From(b, 8f), Me, 0);
            Run(3f);
            Assert.AreEqual(0, Get(gun), "never free");
            AssertBalances(iron, aluminium, fuel, "nothing taken, not even the affordable ones");
            SetBalances(8500, 6000, 9000);
            Run(3f);
            Assert.AreEqual(1, Get(gun), "exactly one round's price");
            AssertBalances(0, 0, 0);
        }

        [Test]
        public void ManyTroopsAtABase_ShareOneBalance_NeverNegative()
        {
            BaseController b = BaseOf(Me);
            SetBalances(30 * 8500, 30 * 6000, 30 * 9000);
            var guns = new List<GroundUnit>();
            for (int i = 0; i < 4; i++) guns.Add(Spawn("katyusha", From(b, 8f + i), Me, 0));
            Run(3f);
            Assert.AreEqual(30, guns.Sum(Get));
            AssertBalances(0, 0, 0);
        }

        [Test]
        public void AlliedBase_ChargesTheReceivingPlayer_NobodyElsesTroopsChargeThem()
        {
            BaseController allied = BaseOf(Ally), mine = BaseOf(Me);
            SetBalances(1000000, 1000000, 1000000);
            GroundUnit gun = Spawn("gpf194", From(allied, 10f), Me, 38);
            MakeTough(gun);
            Run(1f);
            Assert.AreEqual(40, Get(gun));
            AssertBalances(1000000 - 2 * 8500, 1000000 - 2 * 6000, 1000000 - 2 * 9000, "the receiving player pays at an allied base");

            // An ally's troops have no resource balance in this game: not free, and never at the player's expense.
            SetBalances(1000000, 1000000, 1000000);
            GroundUnit visitor = Spawn("gpf194", From(mine, 10f), Ally, 1), atHome = Spawn("gpf194", From(allied, 12f), Ally, 1);
            GroundUnit enemy = Spawn("gpf194", From(BaseOf(Enemy), 10f), Enemy, 1);
            Run(1f);
            Assert.AreEqual(1, Get(visitor));
            Assert.AreEqual(1, Get(atHome));
            Assert.AreEqual(1, Get(enemy));
            AssertBalances(1000000, 1000000, 1000000, "the player does not pay for them");
            Assert.IsNull(SupportVehicleSystem.PayerFor(Ally));
            Assert.AreSame(resources, SupportVehicleSystem.PayerFor(Me));
        }

        [Test]
        public void TankRefill_NeverChargesTheOwner()
        {
            SetBalances(50000, 60000, 70000);
            GroundUnit gun = Spawn("gpf194", Far, Me, 0), support = Spawn("ammosupporttank", Far + new Vector3(1f, 0f, 0f));
            GroundUnit karl = Spawn("karlgeraet", Far + new Vector3(50f, 0f, 0f), Me, 0), shells = Spawn("karlammotank", Far + new Vector3(51f, 0f, 0f));
            Run(1f);
            Assert.AreEqual(40, Get(gun));
            Assert.AreEqual(0, Get(support));
            Assert.AreEqual(4, Get(karl));
            Assert.AreEqual(0, Get(shells));
            AssertBalances(50000, 60000, 70000);
        }

        [Test]
        public void BaseFirst_ThenTheTankGivesOnlyWhatCouldNotBePaid()
        {
            BaseController b = BaseOf(Me);
            SetBalances(10 * 8500, 1000000, 1000000);
            GroundUnit gun = Spawn("gpf194", From(b, 8f), Me, 0), support = Spawn("ammosupporttank", From(b, 9f));
            Run(1f);
            Assert.AreEqual(40, Get(gun));
            Assert.AreEqual(10, Get(support), "10 bought from the base first, 30 from the tank");
            AssertBalances(0, 1000000 - 10 * 6000, 1000000 - 10 * 9000, "only the base's 10 rounds were charged");
        }

        // ------------------------------------------------------------ friend and foe

        [Test]
        public void AlliedTanksAndBases_Supply_WithTheSameRules()
        {
            GroundUnit gun = Spawn("gpf194", Far, Me, 5), support = Spawn("ammosupporttank", Far + new Vector3(1f, 0f, 0f), Ally);
            GroundUnit karl = Spawn("karlgeraet", Far + new Vector3(50f, 0f, 0f), Me, 0);
            GroundUnit shells = Spawn("karlammotank", Far + new Vector3(51f, 0f, 0f), Ally);
            GroundUnit alliedSupport = Spawn("ammosupporttank", Far + new Vector3(49f, 0f, 0f), Ally);
            GroundUnit alliedGun = Spawn("katyusha", Far + new Vector3(100f, 0f, 0f), Ally, 0);
            GroundUnit mySupport = Spawn("ammosupporttank", Far + new Vector3(101f, 0f, 0f));
            BaseController b = BaseOf(Ally);
            GroundUnit atBase = Spawn("katyusha", From(b, 10f), Me, 2), karlAtBase = Spawn("karlgeraet", From(b, 8f), Me, 2);
            MakeTough(atBase);
            MakeTough(karlAtBase);
            Run(1f);
            Assert.AreEqual(40, Get(gun));
            Assert.AreEqual(5, Get(support), "deducted from the ally's load");
            Assert.AreEqual(4, Get(karl));
            Assert.AreEqual(0, Get(shells));
            Assert.AreEqual(40, Get(alliedSupport), "an allied normal tank never supplies the Karl-Gerät");
            Assert.AreEqual(20, Get(alliedGun), "and the player supplies the ally");
            Assert.AreEqual(20, Get(mySupport));
            Assert.AreEqual(20, Get(atBase));
            Assert.AreEqual(2, Get(karlAtBase));

            RepairCraneService.Alliances = null; // the alliance ends
            UnitAmmunition.Set(gun, 5);
            UnitAmmunition.Set(atBase, 2);
            Run(1f);
            Assert.AreEqual(5, Get(gun));
            Assert.AreEqual(2, Get(atBase));
        }

        [Test]
        public void EnemyAndNeutral_NeverSupply()
        {
            foreach (string owner in new[] { Enemy, "THIRD_PLAYER", BaseController.NeutralOwnerId })
            {
                GroundUnit gun = Spawn("katyusha", Far, Me, 1), support = Spawn("ammosupporttank", Far + new Vector3(1f, 0f, 0f), owner);
                GroundUnit karl = Spawn("karlgeraet", Far + new Vector3(0f, 0f, 1f), Me, 1), shells = Spawn("karlammotank", Far + new Vector3(1f, 0f, 1f), owner);
                BaseController b = BaseOf(owner);
                GroundUnit atBase = Spawn("katyusha", From(b, 10f), Me, 1);
                MakeTough(atBase);
                Run(2f);
                Assert.AreEqual(1, Get(gun), owner);
                Assert.AreEqual(1, Get(karl), owner);
                Assert.AreEqual(1, Get(atBase), owner + " base");
                Assert.AreEqual(40, Get(support), owner);
                Assert.AreEqual(4, Get(shells), owner);
                foreach (GroundUnit u in new[] { gun, support, karl, shells, atBase }) u.Remove();
            }

            Assert.IsTrue(UnitCombatRules.IsFriendly(Me, Me));
            Assert.IsTrue(UnitCombatRules.IsFriendly(Me, Ally));
            Assert.IsFalse(UnitCombatRules.IsFriendly(Me, null));
            RepairCraneService.Alliances = new EverybodyAllied();
            Assert.IsFalse(UnitCombatRules.IsFriendly(Me, BaseController.NeutralOwnerId), "neutral is never an ally");
            Assert.IsFalse(UnitCombatRules.IsFriendly(BaseController.NeutralOwnerId, BaseController.NeutralOwnerId));
        }

        // ------------------------------------------------------------ stock

        [Test]
        public void LimitedStock_PartialRefill_ThenNothing_UntilTheSupplierIsRefilled()
        {
            GroundUnit gun = Spawn("gpf194", Far, Me, 0), support = Spawn("ammosupporttank", Far + new Vector3(1f, 0f, 0f), Me, 7);
            Run(3f);
            Assert.AreEqual(7, Get(gun), "partial");
            Assert.AreEqual(0, Get(support));
            UnitAmmunition.Set(support, 40);
            Run(1f);
            Assert.AreEqual(40, Get(gun));
            Assert.AreEqual(7, Get(support), "33 given, not one more");
        }

        [Test]
        public void ManyReceivers_OneSupplier_NeverOverdrawn()
        {
            GroundUnit support = Spawn("ammosupporttank", Far);
            var guns = new List<GroundUnit>();
            for (int i = 0; i < 4; i++)
                guns.Add(Spawn("katyusha", Far + Quaternion.Euler(0f, 90f * i, 0f) * new Vector3(1.2f, 0f, 0f), Me, 1 + i)); // missing 19 + 18 + 17 + 16 = 70
            int before = guns.Sum(Get) + Get(support);
            for (int i = 0; i < 20; i++)
            {
                UnitSystemDriver.Tick(0.1f);
                Assert.AreEqual(before, guns.Sum(Get) + Get(support), "no round created or lost");
                Assert.GreaterOrEqual(Get(support), 0);
                Assert.IsTrue(guns.All(g => Get(g) <= 20));
            }

            Assert.AreEqual(0, Get(support));
            Assert.AreEqual(50, guns.Sum(Get), "10 + the supplier's 40");
        }

        [Test]
        public void SeveralSuppliers_ShareTheNeed_NearestFirst_NothingDuplicated()
        {
            GroundUnit gun = Spawn("gpf194", Far, Me, 0);
            GroundUnit near = Spawn("ammosupporttank", Far + new Vector3(0.9f, 0f, 0f), Me, 15);
            GroundUnit middle = Spawn("ammosupporttank", Far + new Vector3(-1.2f, 0f, 0f), Ally, 15);
            GroundUnit last = Spawn("ammosupporttank", Far + new Vector3(0f, 0f, 1.5f), Me, 15);
            SupportVehicleSystem.Step();
            Assert.AreEqual(40, Get(gun));
            Assert.AreEqual(0, Get(near));
            Assert.AreEqual(0, Get(middle));
            Assert.AreEqual(5, Get(last), "45 available, 40 needed");
        }

        // ------------------------------------------------------------ suppliers that end

        [Test]
        public void DestroyedDeployingOrCapturedSuppliers_Stop()
        {
            GroundUnit gun = Spawn("katyusha", Far, Me, 0), support = Spawn("ammosupporttank", Far + new Vector3(1f, 0f, 0f), Me, 5);
            Run(1f);
            Assert.AreEqual(5, Get(gun));
            UnitAmmunition.Set(support, 40);
            support.Health.TakeDamage(1e9f, null);
            Run(1f);
            Assert.AreEqual(5, Get(gun), "destroyed");

            BaseController b = BaseOf(Me);
            GroundUnit atBase = Spawn("katyusha", From(b, 12f), Me, 0);
            MakeTough(atBase);
            Run(1f);
            Assert.AreEqual(20, Get(atBase));
            b.SetOwner(Enemy);
            UnitAmmunition.Set(atBase, 2);
            Run(1f);
            Assert.AreEqual(2, Get(atBase), "captured: stops at once");
            b.SetOwner(Me);
            Run(1f);
            Assert.AreEqual(20, Get(atBase), "recaptured");
            b.gameObject.SetActive(false);
            UnitAmmunition.Set(atBase, 2);
            Run(1f);
            Assert.AreEqual(2, Get(atBase), "removed from the world");

            BaseController b2 = BaseOf(Me);
            GroundUnit deploying = Spawn("ammosupporttank", Far + new Vector3(0f, 0f, 1f));
            Assert.IsTrue(SupportVehicleRules.CanSupply(deploying, gun));
            deploying.BeginDeployment(b2, -1, new List<Vector3> { Far + new Vector3(0f, 0f, 1f), Far + new Vector3(0f, 0f, 60f) }, 0f);
            Assert.IsFalse(SupportVehicleRules.CanSupply(deploying, gun), "still leaving its base");
        }

        // ------------------------------------------------------------ the empty troop fights on; the label follows

        [Test]
        public void EmptyTroopInCombat_RefilledWithoutAShot_FiresAgain()
        {
            GroundUnit karl = Spawn("karlgeraet", Far, Me, 0);
            UnitDefinition tough = Object.Instantiate(def);
            tough.armour = 1e7f;
            created.Add(tough);
            Spawn(tough, Far + new Vector3(0f, 0f, 6f), Enemy, null);
            karl.Weapon.enabled = true;
            Run(40f, 0.05f);
            Assert.AreEqual(0, karl.Weapon.ShotsFired, "empty: holds fire");
            Spawn("karlammotank", Far + new Vector3(1f, 0f, 0f));
            Run(0.5f, 0.05f);
            Assert.AreEqual(1, karl.Weapon.ShotsFired);
        }

        [Test]
        public void GroupLabel_FollowsEveryRefill_FromTanksAndBases()
        {
            var selection = new GameObject("Sel").AddComponent<UnitSelectionController>();
            created.Add(selection.gameObject);
            var g = new List<GroundUnit>();
            for (int i = 0; i < 4; i++)
            {
                GroundUnit u = Spawn("gpf194", Far + new Vector3(i * 1.2f, 0f, 0f), Me, 0);
                var token = new object();
                Assert.IsTrue(TroopGroups.TryReserve(token, u.Definition));
                TroopGroups.Admit(u, token);
                g.Add(u);
            }

            GroupSelectionIndicator.Label L()
            {
                selection.Indicator.Rebuild(null);
                return selection.Indicator.Labels.Single();
            }

            Assert.AreEqual("0", L().ammunition);
            Assert.AreEqual(GroupSelectionIndicator.NoAmmunitionLabel, L().ammunitionColour);
            GroundUnit support = Spawn("ammosupporttank", Far + new Vector3(0f, 0f, 1f), Me, 9);
            SupportVehicleSystem.Step();
            Assert.AreEqual("9", L().ammunition, "partial");
            Assert.AreEqual(GroupSelectionIndicator.AmmunitionLabel, L().ammunitionColour);
            UnitAmmunition.Set(support, 40);
            SupportVehicleSystem.Step();
            Assert.AreEqual("49", L().ammunition, "the supplier's whole load arrived in the group");
            BaseController b = BaseOf(Me);
            for (int i = 0; i < g.Count; i++) g[i].transform.position = From(b, 10f) + new Vector3(i * 1.2f, 0f, 0f);
            SupportVehicleSystem.Step();
            Assert.AreEqual("160", L().ammunition, "full");
        }
    }
}
