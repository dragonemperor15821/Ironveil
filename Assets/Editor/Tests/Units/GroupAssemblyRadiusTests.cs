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
    /// GROUP ASSEMBLY RADIUS (2026-12-18): a produced troop joins an incomplete group only within 15 world units of its
    /// producing base; otherwise it stays at its base and forms a new group. Covers the boundary, moving groups, groups
    /// leaving during production and deployment, the Group Limit, neighbouring bases and very large parked armies.
    /// </summary>
    public class GroupAssemblyRadiusTests : UnitTestFixture
    {
        private const string BredaPath = "Assets/Data/Units/WW2/Light Troops/Breda 501.asset";
        private const string Bt7Path = "Assets/Data/Units/WW2/Light Tanks/BT-7.asset";
        private UnitDefinition breda, bt7;
        private UnitSelectionController selection;

        private static float Radius => UnitDeploymentSettings.Current.groupAssemblyRadius;

        [SetUp]
        public void SetUpRadius()
        {
            breda = AssetDatabase.LoadAssetAtPath<UnitDefinition>(BredaPath);
            bt7 = AssetDatabase.LoadAssetAtPath<UnitDefinition>(Bt7Path);
            UnitSelectionController.AutoInput = false;
            GroupMovement.Clear();
            GroupReform.Clear();
            var go = new GameObject("Test Unit Selection");
            created.Add(go);
            selection = go.AddComponent<UnitSelectionController>();
        }

        [TearDown]
        public void TearDownRadius()
        {
            UnitSelectionController.AutoInput = true;
            GroupMovement.Clear();
            GroupReform.Clear();
        }

        // ------------------------------------------------------------ helpers

        private BaseUnitProduction Order(BaseController b, UnitDefinition d, int n)
        {
            foreach (UnitCost c in d.costs) Grant(c.resource, c.amount * n);
            Queue(b, d, n);
            return UnitProductionRules.GetQueue(b);
        }

        private List<GroundUnit> ProduceNow(BaseController b, UnitDefinition d, int n)
        {
            var before = new HashSet<GroundUnit>(UnitRegistry.All);
            Produce(Order(b, d, n));
            return UnitRegistry.All.Where(u => !before.Contains(u)).OrderBy(u => u.Serial).ToList();
        }

        private void Send(TroopGroups.Group g, Vector3 to)
        {
            selection.SelectGroup(g);
            Assert.IsTrue(selection.CommandMove(to));
        }

        private static float Flat(Vector3 a, Vector3 b) => new Vector2(a.x - b.x, a.z - b.z).magnitude;

        private GroundUnit Loose(UnitDefinition d, Vector3 at)
        {
            GroundUnit u = Object.Instantiate(d.prefab, at, Quaternion.identity).GetComponent<GroundUnit>();
            created.Add(u.gameObject);
            u.Initialize(d, BaseController.PlayerOwnerId);
            u.Weapon.enabled = false;
            return u;
        }

        private static void AssertParkedAt(BaseController b, GroundUnit u)
        {
            Assert.AreEqual(UnitState.Ready, u.State);
            Assert.GreaterOrEqual(u.AssemblySlot, 0, "still holds its assembly slot");
            Assert.AreSame(b, u.HomeBase);
            Assert.IsFalse(u.Mover.IsMoving, "stands still");
            Assert.Less(Flat(u.transform.position, b.transform.position), Radius, "in front of its base");
        }

        // ------------------------------------------------------------ the radius

        [Test]
        public void Radius_Is15_AndCoversTheOriginalAssemblyArea_OfEveryBaseType()
        {
            Assert.AreEqual(15f, Radius, 1e-4f);
            foreach (string type in new[] { "Tank", "Naval", "Rail", "Air", "Air Naval", "Air Rail", "Heli", "Heli Naval", "Heli Rail" })
            {
                var foundation = AssetDatabase.LoadAssetAtPath<GameObject>(FoundationDir + type + " Foundation.prefab").GetComponent<BaseFoundation>();
                Assert.IsTrue(UnitDeployment.TryGetDeploymentAreaRadius(foundation, Vector3.one * 6.5f, UnitDeploymentSettings.Current, out float r), type);
                Assert.Less(r, Radius, type + ": the whole original assembly area lies inside the radius");
            }
        }

        [TestCase("Tank", 0f)]
        [TestCase("Tank", 137f)]
        [TestCase("Air", 90f)]
        [TestCase("Heli Rail", 215f)]
        public void Boundary_CentreAndAnchorBothCount_AtAnyRotation(string type, float yaw)
        {
            BaseController b = NewBase(type, yaw, new Vector3(1000f, 0f, -700f));
            GroundUnit u = Loose(breda, Vector3.zero);
            TroopGroups.Group g = TroopGroups.Admit(u, null);
            for (int k = 0; k < 8; k++)
            {
                Vector3 dir = Quaternion.Euler(0f, 45f * k, 0f) * Vector3.forward;
                Vector3 inside = b.transform.position + dir * (Radius - 0.05f), outside = b.transform.position + dir * (Radius + 0.05f);
                u.transform.position = inside; g.SetAnchor(inside, dir);
                Assert.IsTrue(TroopGroups.IsLocal(g, b), "just inside");
                u.transform.position = inside + Vector3.up * 40f;
                Assert.IsTrue(TroopGroups.IsLocal(g, b), "flat distance: height does not count");
                u.transform.position = outside; g.SetAnchor(outside, dir);
                Assert.IsFalse(TroopGroups.IsLocal(g, b), "just outside");
                u.transform.position = inside;
                Assert.IsFalse(TroopGroups.IsLocal(g, b), "marching away: near now, destination outside");
                u.transform.position = outside; g.SetAnchor(inside, dir);
                Assert.IsFalse(TroopGroups.IsLocal(g, b), "on its way: destination near, troops still outside");
            }
        }

        // ------------------------------------------------------------ distant groups

        [Test]
        public void DistantGroup_NewTroopStaysAtItsBase_FormsANewGroup_WhichTheNextOnesFill()
        {
            BaseController b = NewBase("Tank");
            ProduceNow(b, breda, 2);
            Run(30f);
            TroopGroups.Group far = TroopGroups.Groups.Single();
            Send(far, b.transform.position + new Vector3(0f, 0f, 60f));
            Run(80f);
            Vector3[] stood = far.Members.Select(m => m.transform.position).ToArray();

            GroundUnit third = ProduceNow(b, breda, 1).Single();
            Run(60f);
            TroopGroups.Group near = TroopGroups.GroupOf(third);
            Assert.AreNotSame(far, near);
            Assert.AreEqual(2, TroopGroups.Groups.Count);
            Assert.AreEqual(2, far.Count, "the distant group is unchanged");
            AssertParkedAt(b, third);

            GroundUnit fourth = ProduceNow(b, breda, 1).Single();
            Run(60f);
            Assert.AreSame(near, TroopGroups.GroupOf(fourth), "the next one joins the group at the base, not the lower-numbered distant one");
            AssertParkedAt(b, fourth);
            for (int i = 0; i < stood.Length; i++) Assert.Less(Flat(stood[i], far.Members[i].transform.position), 0.05f, "the distant group was not disturbed");
        }

        [Test]
        public void DistantMixedGroup_LightTanksFormANewMixedGroup_BroughtBack_FillsFirst()
        {
            BaseController b = NewBase("Tank");
            ProduceNow(b, def, 3);
            Run(30f);
            TroopGroups.Group far = TroopGroups.Groups.Single();
            Send(far, b.transform.position + new Vector3(40f, 0f, 20f));
            Run(80f);
            GroundUnit tank = ProduceNow(b, bt7, 1).Single();
            Run(30f);
            Assert.AreNotSame(far, TroopGroups.GroupOf(tank));
            Assert.IsNull(TroopGroups.GroupOf(tank).Kind, "a mixed group");

            Send(far, b.transform.position + new Vector3(10f, 0f, 8f));
            Run(80f);
            GroundUnit refill = ProduceNow(b, bt7, 1).Single();
            Run(60f);
            Assert.AreSame(far, TroopGroups.GroupOf(refill), "back inside the radius: the lowest-numbered local group fills first, as before");
            Assert.Less(Flat(refill.transform.position, far.AnchorPosition), 4f, "drove out to its group");
            Assert.AreEqual(2, TroopGroups.Groups.Count);
        }

        [Test]
        public void FullLocalGroup_AndADistantOneWithRoom_StartsANewGroup()
        {
            BaseController b = NewBase("Tank");
            ProduceNow(b, breda, 3);
            Run(30f);
            TroopGroups.Group far = TroopGroups.Groups.Single();
            Send(far, b.transform.position + new Vector3(0f, 0f, 60f));
            Run(80f);
            List<GroundUnit> more = ProduceNow(b, breda, 28);
            CollectionAssert.AreEqual(new[] { 3, 27, 1 }, TroopGroups.Groups.Select(g => g.Count).ToArray());
            Assert.IsTrue(more.All(u => TroopGroups.GroupOf(u) != far));
        }

        // ------------------------------------------------------------ the group leaves meanwhile

        [Test]
        public void GroupLeavesDuringProduction_TheFinishedTroopFormsANewGroup()
        {
            BaseController b = NewBase("Tank");
            ProduceNow(b, breda, 2);
            Run(30f);
            TroopGroups.Group g = TroopGroups.Groups.Single();
            BaseUnitProduction line = Order(b, breda, 1);
            line.Tick(1.0);
            Assert.AreEqual(1, TroopGroups.GroupsInUse, "it would join the group at the base");
            Send(g, b.transform.position + new Vector3(0f, 0f, 60f));
            Assert.AreEqual(2, TroopGroups.GroupsInUse, "the group is leaving: the order now needs a new group");
            Assert.AreEqual(1, Produce(line));
            Run(90f);
            GroundUnit late = UnitRegistry.All.OrderBy(u => u.Serial).Last();
            Assert.AreNotSame(g, TroopGroups.GroupOf(late));
            AssertParkedAt(b, late);
        }

        [Test]
        public void GroupLeavesDuringDeployment_TheTroopStaysAndMovesToANewGroup_TheMarchIsUndisturbed()
        {
            BaseController b = NewBase("Tank");
            ProduceNow(b, breda, 3);
            Run(30f);
            TroopGroups.Group g = TroopGroups.Groups.Single();
            GroundUnit late = DeployOne(b, breda);
            Assert.AreSame(g, TroopGroups.GroupOf(late));
            Send(g, b.transform.position + new Vector3(0f, 0f, 60f));
            int reformed = GroupReform.Reformed;
            Run(120f);
            Assert.AreNotSame(g, TroopGroups.GroupOf(late), "moved to a group of its own");
            Assert.AreEqual(1, TroopGroups.GroupOf(late).Count);
            Assert.AreEqual(3, g.Count);
            Assert.AreEqual(2, TroopGroups.Groups.Count);
            AssertParkedAt(b, late);
            Assert.IsTrue(g.Members.All(m => Flat(m.transform.position, g.AnchorPosition) < 4f), "the group arrived");
            Assert.AreEqual(reformed, GroupReform.Reformed, "the transfer is not a loss: no re-forming");
        }

        [Test]
        public void GroupLeavesDuringDeployment_GroupLimitFull_StaysParkedAsAMember_GoesWithTheNextOrder()
        {
            TroopGroups.GroupLimitOverride = 1;
            BaseController b = NewBase("Tank");
            ProduceNow(b, breda, 2);
            Run(30f);
            TroopGroups.Group g = TroopGroups.Groups.Single();
            GroundUnit late = DeployOne(b, breda);
            Send(g, b.transform.position + new Vector3(0f, 0f, 60f));
            Run(120f);
            Assert.AreSame(g, TroopGroups.GroupOf(late), "no other group is possible: it keeps its membership");
            Assert.AreEqual(1, TroopGroups.Groups.Count);
            AssertParkedAt(b, late);
            Assert.AreEqual(0, TroopGroups.AvailableFor(breda, b), "a parked straggler does not make the distant group local");

            Vector3 rally = b.transform.position + new Vector3(0f, 0f, 30f);
            Send(g, rally);
            Run(120f);
            Assert.IsTrue(g.Members.All(m => Flat(m.transform.position, rally) < 4f), "the player's next order moves all three");
        }

        private GroundUnit DeployOne(BaseController b, UnitDefinition d)
        {
            BaseUnitProduction line = Order(b, d, 1);
            Assert.AreEqual(1, line.Tick(d.productionSeconds + 0.5));
            GroundUnit u = UnitRegistry.All.OrderBy(x => x.Serial).Last();
            Assert.AreEqual(UnitState.Deploying, u.State);
            return u;
        }

        // ------------------------------------------------------------ Group Limit

        [Test]
        public void GroupLimit_OnlyADistantGroupHasRoom_SharedQueueWaitsUnpaid_ResumesWhenTheGroupReturns()
        {
            TroopGroups.GroupLimitOverride = 1;
            BaseController b = NewBase("Tank");
            ProduceNow(b, breda, 2);
            Run(30f);
            TroopGroups.Group g = TroopGroups.Groups.Single();
            Send(g, b.transform.position + new Vector3(0f, 0f, 60f));
            Run(80f);
            Assert.AreEqual(0, TroopGroups.AvailableFor(breda, b));
            Assert.AreEqual(25, TroopGroups.AvailableFor(breda), "without a base: every group counts");
            foreach (UnitCost c in breda.costs) Grant(c.resource, c.amount);
            long[] before = breda.costs.Select(c => Bal(c.resource)).ToArray();
            Assert.AreEqual(ProductionQueueResult.Accepted, ProductionQueueManager.AddTroopOrder(b, breda, 1).result);
            BaseProductionQueue queue = ProductionQueueManager.GetQueue(b);
            Assert.AreEqual(ProductionPauseReason.GroupCapacity, queue.PauseReason);
            CollectionAssert.AreEqual(before, breda.costs.Select(c => Bal(c.resource)).ToArray(), "waiting: nothing paid");

            Send(g, b.transform.position + new Vector3(0f, 0f, 11f));
            Run(80f);
            ProductionQueueManager.Process(b);
            Assert.AreEqual(ProductionQueueState.Running, queue.State, "the group is back: production starts");
            Produce(UnitProductionRules.GetQueue(b));
            Run(60f);
            Assert.AreEqual(3, g.Count);
            Assert.AreEqual(1, TroopGroups.Groups.Count, "never above the Group Limit");
        }

        [Test]
        public void GroupLimit_GroupLeavesDuringProduction_FinishedTroopWaitsInside_UntilThereIsRoom()
        {
            TroopGroups.GroupLimitOverride = 1;
            BaseController b = NewBase("Tank");
            ProduceNow(b, breda, 2);
            Run(30f);
            TroopGroups.Group g = TroopGroups.Groups.Single();
            BaseUnitProduction line = Order(b, breda, 1);
            line.Tick(1.0);
            Send(g, b.transform.position + new Vector3(0f, 0f, 60f));
            Assert.AreEqual(0, Produce(line));
            Assert.AreEqual(BaseUnitProduction.ProductionState.WaitingForCapacity, line.State);
            Assert.IsTrue(line.Current.IsFinished);
            Assert.AreEqual(2, UnitRegistry.Count, "not spawned");
            TroopGroups.GroupLimitOverride = 2;
            Assert.AreEqual(1, Produce(line), "leaves as soon as a new group is allowed");
            CollectionAssert.AreEqual(new[] { 2, 1 }, TroopGroups.Groups.Select(x => x.Count).ToArray());
        }

        // ------------------------------------------------------------ several bases

        [Test]
        public void NeighbouringBases_ParkedGroupsAreNotShared_OneOrderedGroupIs_OnePlaceIsNeverPromisedTwice()
        {
            BaseController a = NewBase("Tank", 0f, Vector3.zero), b = NewBase("Tank", 0f, new Vector3(14f, 0f, 0f));
            ProduceNow(a, def, 4);
            Run(30f);
            TroopGroups.Group g = TroopGroups.Groups.Single();
            Assert.IsTrue(TroopGroups.IsLocal(g, a));
            Assert.IsFalse(TroopGroups.IsLocal(g, b), "parked at another base: never split between two");

            Send(g, new Vector3(7f, 0f, 9f));
            Run(60f);
            Assert.IsTrue(TroopGroups.IsLocal(g, a) && TroopGroups.IsLocal(g, b), "standing between both bases");
            BaseUnitProduction la = Order(a, def, 1), lb = Order(b, def, 1);
            la.Tick(1.0);
            lb.Tick(1.0);
            Assert.AreEqual(2, TroopGroups.GroupsInUse, "one free place: the second order needs a new group");
            Assert.AreEqual(2, Produce(la, lb));
            Run(60f);
            CollectionAssert.AreEqual(new[] { 5, 1 }, TroopGroups.Groups.Select(x => x.Count).ToArray());
        }

        // ------------------------------------------------------------ very large armies

        [Test]
        public void ParkedArmyBeyondTheRadius_StillFillsItsGroupsAtTheBase()
        {
            TroopGroups.GroupLimitOverride = 100;
            BaseController b = NewBase("Tank");
            List<GroundUnit> army = ProduceNow(b, def, 243);
            Run(60f);
            Assert.AreEqual(243, army.Count);
            Assert.Greater(army.Max(u => Flat(u.transform.position, b.transform.position)), Radius, "the assembly area has grown past the radius");
            Assert.AreEqual(49, TroopGroups.Groups.Count, "48 full groups and one of 3: none was left incomplete");
            Assert.AreEqual(3, TroopGroups.Groups[48].Count);
        }
    }
}
