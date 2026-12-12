using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Ironveil.Units.Tests
{
    /// <summary>
    /// GROUP MOVEMENT (2026-12-03): one move order marches each troop group as ONE formation (a leader on one shared
    /// route, fixed slots, the slowest member's pace); formation offsets hold while marching and turning; a destroyed
    /// member leaves and the rest re-form; reverse orders still back into place; health and combat stay per vehicle;
    /// groups still count as groups.
    /// </summary>
    public class GroupMovementTests : UnitTestFixture
    {
        private const string Bt7Path = "Assets/Data/Units/WW2/Light Tanks/BT-7.asset";
        private const string TetrarchPath = "Assets/Data/Units/WW2/Light Tanks/Tetrarch.asset";
        private UnitDefinition bt7, tetrarch;

        [SetUp]
        public void SetUpMovement()
        {
            bt7 = AssetDatabase.LoadAssetAtPath<UnitDefinition>(Bt7Path);
            tetrarch = AssetDatabase.LoadAssetAtPath<UnitDefinition>(TetrarchPath);
            UnitSelectionController.AutoInput = false;
            GroupMovement.Clear();
        }

        [TearDown]
        public void TearDownMovement()
        {
            GroupMovement.Clear();
            UnitSelectionController.AutoInput = true;
            foreach (UnitSelectionController s in Object.FindObjectsByType<UnitSelectionController>(FindObjectsInactive.Include)) Object.DestroyImmediate(s.gameObject);
        }

        private void ProduceNow(BaseController b, UnitDefinition d, int n)
        {
            foreach (UnitCost c in d.costs) Grant(c.resource, c.amount * n);
            Queue(b, d, n);
            Produce(UnitProductionRules.GetQueue(b));
        }

        /// <summary>A mixed group of five (two 35(t) at 1.0, two BT-7 at 1.5, one Tetrarch at 1.6), parked outside the base.</summary>
        private TroopGroups.Group MixedGroup(BaseController b)
        {
            ProduceNow(b, def, 2);
            ProduceNow(b, bt7, 2);
            ProduceNow(b, tetrarch, 1);
            Run(30f);
            TroopGroups.Group g = TroopGroups.Groups.Single();
            Assert.AreEqual(5, g.Count);
            return g;
        }

        private UnitSelectionController NewSelection()
        {
            var go = new GameObject("Test Unit Selection");
            created.Add(go);
            return go.AddComponent<UnitSelectionController>();
        }

        private static float Flat(Vector3 d) { d.y = 0f; return d.magnitude; }

        /// <summary>Largest distance of any member from its ideal slot around the leader.</summary>
        private static float WorstSlotError(GroupMovement.Formation f)
        {
            float worst = 0f;
            for (int i = 0; i < f.Members.Count; i++) worst = Mathf.Max(worst, Flat(f.Members[i].transform.position - f.SlotOf(i)));
            return worst;
        }

        private static float MinSpacing(IReadOnlyList<GroundUnit> units)
        {
            float min = float.MaxValue;
            for (int i = 0; i < units.Count; i++)
            for (int j = i + 1; j < units.Count; j++)
                min = Mathf.Min(min, Flat(units[i].transform.position - units[j].transform.position));
            return min;
        }

        [Test]
        public void OneOrder_WholeGroupMarchesAsOneFormation_OneSharedRoute_OffsetsHeld_ArrivesInBlock()
        {
            BaseController b = NewBase("Tank");
            TroopGroups.Group g = MixedGroup(b);
            UnitSelectionController s = NewSelection();
            s.SelectGroup(g);
            Vector3 destination = b.transform.position + new Vector3(0f, 0f, -30f);
            Assert.IsTrue(s.CommandMove(destination));

            GroupMovement.Formation f = GroupMovement.FormationOf(g.Members[0]);
            Assert.IsNotNull(f);
            Assert.AreEqual(1, GroupMovement.Active.Count, "one formation for the group");
            Assert.AreSame(g, f.Group);
            Assert.AreEqual(5, f.Members.Count);
            Assert.AreEqual(5, f.Offsets.Distinct().Count(), "every member has its own slot");
            Assert.AreEqual(g.Members.Min(m => m.Mover.Speed) * GroupMovement.CruiseFactor, f.CruiseSpeed, 1e-5f, "the slowest member sets the pace");
            Assert.IsTrue(g.Members.All(m => m.Mover.IsFollowingFormation || !m.Mover.IsMoving), "members follow their slots, no private route");

            // March: once assembled, every member stays within one pitch of its slot on the straight legs and nobody
            // bunches. While the shared route bends (the formation heading turns, and 2 s after) the outer members swing
            // wider than their slots: there the turn test's lag limit applies (2026-12-11: deployment now leaves every
            // vehicle exactly on its formation spot, so the group assembles before the bend around the base and the
            // bend is measured too; the bend lag is the same with the hull rule off).
            float pitch = f.Pitch;
            float worstMarching = 0f, worstBend = 0f, minSpacing = float.MaxValue, sinceBend = 99f;
            var headings = new Queue<Vector3>();
            bool assembled = false;
            int steps = 0;
            while (GroupMovement.FormationOf(g.Members[0]) != null && steps++ < 1200)
            {
                Run(0.25f);
                if (f.LeaderArrived || GroupMovement.FormationOf(g.Members[0]) == null) break;
                float err = WorstSlotError(f);
                if (!assembled && err < 0.5f * pitch) assembled = true;
                headings.Enqueue(f.Heading);
                Vector3 headingAgo = headings.Count > 4 ? headings.Dequeue() : headings.Peek(); // 1 s ago
                sinceBend = Vector3.Angle(f.Heading, headingAgo) > 2f ? 0f : sinceBend + 0.25f;
                if (assembled && f.CurrentSpeed > 0f)
                {
                    if (sinceBend < 2f) worstBend = Mathf.Max(worstBend, err);
                    else worstMarching = Mathf.Max(worstMarching, err);
                }
                minSpacing = Mathf.Min(minSpacing, MinSpacing(g.Members));
            }

            Debug.Log($"[GroupMovement] marching slot error max {worstMarching:0.000} on straight legs (pitch {pitch:0.000}), {worstBend:0.000} in the bend (lag limit {LagLimit(pitch):0.000}), min spacing {minSpacing:0.000}, steps {steps}");
            Assert.IsTrue(assembled, "the formation assembled");
            Assert.Less(worstMarching, pitch, "members held their formation offsets while marching");
            Assert.Less(worstBend, LagLimit(pitch), "members followed the formation through the bend");
            Assert.Greater(minSpacing, pitch * 0.55f, "no bunching or driving through each other (assembly and march)");

            Run(30f);
            Assert.IsNull(GroupMovement.FormationOf(g.Members[0]), "the formation completed");
            foreach (GroundUnit m in g.Members)
            {
                Assert.IsFalse(m.Mover.IsMoving, m.name + " stopped");
                Assert.Less(Flat(m.transform.position - destination), 2.5f * pitch, m.name + " stands in the block at the destination");
            }

            Assert.Greater(MinSpacing(g.Members), pitch * 0.85f, "the block stands without overlaps");
        }

        [Test]
        public void Turn_SecondOrderAtRightAngles_FormationWheelsRound_OffsetsStayBounded_FacesTheNewWay()
        {
            BaseController b = NewBase("Tank");
            TroopGroups.Group g = MixedGroup(b);
            UnitSelectionController s = NewSelection();
            s.SelectGroup(g);
            Vector3 first = b.transform.position + new Vector3(0f, 0f, -25f);
            Assert.IsTrue(s.CommandMove(first));
            Run(45f);
            Assert.IsNull(GroupMovement.FormationOf(g.Members[0]));

            // New order 90 degrees to the right of the facing: the formation turns and keeps its shape.
            Vector3 second = first + new Vector3(25f, 0f, 0f);
            Assert.IsTrue(s.CommandMove(second));
            GroupMovement.Formation f = GroupMovement.FormationOf(g.Members[0]);
            float pitch = f.Pitch;
            float worst = 0f;
            for (int i = 0; i < 400 && GroupMovement.FormationOf(g.Members[0]) != null && !f.LeaderArrived; i++)
            {
                Run(0.25f);
                if (f.LeaderArrived || GroupMovement.FormationOf(g.Members[0]) == null) break;
                if (f.CurrentSpeed > 0f) worst = Mathf.Max(worst, WorstSlotError(f));
            }

            Debug.Log($"[GroupMovement] turn: worst slot error while moving {worst:0.000} (pitch {pitch:0.000})");
            Assert.Less(worst, LagLimit(pitch), "the leader never runs away from its members during the turn");
            Run(40f);
            if (GroupMovement.FormationOf(g.Members[0]) != null)
                foreach (GroundUnit m in g.Members)
                {
                    GroupMovement.Formation ff = GroupMovement.FormationOf(m);
                    Debug.Log($"[TurnStuck] {m.name} at {m.transform.position} driving {m.Mover.IsDriving} moving {m.Mover.IsMoving} final {(ff != null ? ff.Finals[ff.IndexOf(m)].ToString() : "-")} leaderArrived {(ff != null && ff.LeaderArrived)}");
                }
            Assert.IsNull(GroupMovement.FormationOf(g.Members[0]));
            Vector3 meanForward = g.Members.Aggregate(Vector3.zero, (a, m) => a + m.transform.forward).normalized;
            Assert.Greater(Vector3.Dot(meanForward, Vector3.right), 0.9f, "the group faces the new direction");
            Assert.Greater(MinSpacing(g.Members), pitch * 0.85f);
        }

        private static float LagLimit(float pitch) => GroupMovement.LagHoldPitches * pitch + 0.5f;

        [Test]
        public void DestroyedMember_LeavesTheFormation_RestReform_GroupIntact_HealthIsPerVehicle()
        {
            BaseController b = NewBase("Tank");
            TroopGroups.Group g = MixedGroup(b);
            UnitSelectionController s = NewSelection();
            s.SelectGroup(g);
            Assert.IsTrue(s.CommandMove(b.transform.position + new Vector3(-20f, 0f, -20f)));
            Run(8f);
            GroupMovement.Formation f = GroupMovement.FormationOf(g.Members[0]);
            Assert.IsNotNull(f);

            GroundUnit victim = g.Members[2];
            GroundUnit[] survivors = g.Members.Where(m => m != victim).ToArray();
            float[] healthBefore = survivors.Select(m => m.Health.CurrentHealth).ToArray();
            victim.Health.TakeDamage(1e6f, null);
            Assert.IsFalse(victim.IsAlive, "the vehicle is destroyed on its own");
            for (int i = 0; i < survivors.Length; i++) Assert.AreEqual(healthBefore[i], survivors[i].Health.CurrentHealth, "the others' health is untouched");

            Assert.AreEqual(4, g.Count, "the group keeps its other members");
            Assert.AreEqual(1, TroopGroups.Groups.Count, "still one group (it counts once against the Group Limit)");
            Assert.AreSame(f, GroupMovement.FormationOf(survivors[0]), "the march continues");
            Assert.AreEqual(4, f.Members.Count, "the destroyed vehicle left the formation");
            Assert.AreEqual(4, f.Offsets.Distinct().Count());
            Assert.AreEqual(GroupFormation.RowsFor(4).Max(), f.Offsets.Select(o => Mathf.Round(o.x * 100f)).Distinct().Count(), "re-laid out as the symmetric layout of four");

            Run(60f);
            Assert.IsNull(GroupMovement.FormationOf(survivors[0]), "the smaller formation arrived");
            // Each vehicle stops within GroundMover's 0.06 arrival tolerance of its slot: neighbours stand at least the
            // spacing minus both tolerances apart (compact spacing 2026-12-10; still far wider than any hull).
            Assert.Greater(MinSpacing(survivors), GroupFormation.PitchFor(survivors) - 0.13f);
        }

        [Test]
        public void Reverse_ShortOrderBehind_StillBacksIntoPlace_NoFormationMarch()
        {
            BaseController b = NewBase("Tank");
            TroopGroups.Group g = MixedGroup(b);
            UnitSelectionController s = NewSelection();
            s.SelectGroup(g);
            Assert.IsTrue(s.CommandMove(b.transform.position + new Vector3(0f, 0f, -25f)));
            Run(50f);
            Assert.IsNull(GroupMovement.FormationOf(g.Members[0]));

            Vector3 facing = g.Members.Aggregate(Vector3.zero, (a, m) => a + m.transform.forward).normalized;
            Vector3 centre = g.Members.Aggregate(Vector3.zero, (a, m) => a + m.transform.position) / g.Count;
            var yaws = g.Members.ToDictionary(m => m, m => m.transform.eulerAngles.y);
            Assert.IsTrue(s.CommandMove(centre - facing * 4f), "short order behind");
            Assert.IsTrue(g.Members.All(m => m.Mover.IsReversing), "the whole group reverses");
            Assert.IsTrue(g.Members.All(m => GroupMovement.FormationOf(m) == null), "a reverse order is a rigid back-up, not a march");
            Run(20f);
            foreach (GroundUnit m in g.Members)
                Assert.Less(Mathf.Abs(Mathf.DeltaAngle(yaws[m], m.transform.eulerAngles.y)), 5f, m.name + " kept its facing");
            Vector3 after = g.Members.Aggregate(Vector3.zero, (a, m) => a + m.transform.position) / g.Count;
            Assert.AreEqual(4f, Vector3.Dot(centre - after, facing), 0.4f, "the formation moved 4 back");

            // A long order behind marches forward as a formation.
            Assert.IsTrue(s.CommandMove(after - facing * 15f));
            Assert.IsTrue(g.Members.All(m => !m.Mover.IsReversing));
            Assert.IsNotNull(GroupMovement.FormationOf(g.Members[0]));
        }

        [Test]
        public void Combat_MarchingVehiclesStillEngageIndividually_AttackOrderLeavesTheFormation()
        {
            BaseController b = NewBase("Tank");
            ProduceNow(b, def, 3);
            Run(30f);
            TroopGroups.Group g = TroopGroups.Groups.Single();
            foreach (GroundUnit m in g.Members) m.Weapon.enabled = true; // the fixture holds fire by default
            UnitSelectionController s = NewSelection();
            s.SelectGroup(g);
            Vector3 destination = b.transform.position + new Vector3(0f, 0f, -30f);

            // A hostile tank beside the route (holding fire, so only our side shoots).
            GameObject go = Object.Instantiate(def.prefab, b.transform.position + new Vector3(4f, 0f, -18f), Quaternion.identity);
            created.Add(go);
            GroundUnit enemy = go.GetComponent<GroundUnit>();
            enemy.Initialize(def, "ENEMY_1");
            enemy.Mover.SnapToGround();
            enemy.Weapon.enabled = false;
            float enemyHealth = enemy.Health.CurrentHealth;

            Assert.IsTrue(s.CommandMove(destination));
            Run(60f);
            Assert.IsTrue(!enemy.IsAlive || enemy.Health.CurrentHealth < enemyHealth, "marching vehicles engaged the enemy with their own weapons");

            // An attack order takes the ordered vehicles out of their formation (individual attack behaviour).
            Assert.IsTrue(s.CommandMove(destination + new Vector3(10f, 0f, 0f)));
            GroundUnit[] members = g.Members.ToArray();
            GameObject go2 = Object.Instantiate(def.prefab, members[0].transform.position + new Vector3(-6f, 0f, 0f), Quaternion.identity);
            created.Add(go2);
            GroundUnit enemy2 = go2.GetComponent<GroundUnit>();
            enemy2.Initialize(def, "ENEMY_1");
            enemy2.Weapon.enabled = false;
            Assert.IsTrue(members[0].CommandAttack(enemy2));
            Assert.IsNull(GroupMovement.FormationOf(members[0]), "the attacker left the formation");
            Assert.IsNotNull(GroupMovement.FormationOf(members[1]), "the others keep marching");
        }

        [Test]
        public void OrderBySlot_KeepsTheCurrentArrangement_FrontRowIsTheForemost()
        {
            var units = new List<GroundUnit>();
            // Five = rows 2-1-2 facing +z: two in front (z = 2), one in the middle (z = 1), two behind (z = 0); scrambled.
            Vector3[] at = { new Vector3(1f, 0f, 0f), new Vector3(-1f, 0f, 2f), new Vector3(1f, 0f, 2f), new Vector3(-1f, 0f, 0f), new Vector3(0f, 0f, 1f) };
            foreach (Vector3 p in at)
            {
                var go = new GameObject("slot probe");
                created.Add(go);
                go.transform.position = p;
                units.Add(go.AddComponent<GroundUnit>());
            }

            CollectionAssert.AreEqual(new[] { 2, 1, 2 }, GroupFormation.RowsFor(5));
            GroupFormation.OrderBySlot(units, Vector3.forward, Vector3.right);
            CollectionAssert.AreEqual(new[] { at[1], at[2], at[4], at[3], at[0] }, units.Select(u => u.transform.position).ToArray(),
                "front row left to right, the middle, then the back row left to right");
        }

        [Test]
        public void GroupLimit_MovementNeverCreatesOrSplitsGroups()
        {
            BaseController b = NewBase("Tank");
            ProduceNow(b, def, 7); // a full mixed group of 5 + a second group of 2
            Run(30f);
            Assert.AreEqual(2, TroopGroups.Groups.Count);
            int inUse = TroopGroups.GroupsInUse;
            UnitSelectionController s = NewSelection();
            s.SelectGroup(TroopGroups.Groups[0]);
            s.SelectGroup(TroopGroups.Groups[1], additive: true);
            Assert.IsTrue(s.CommandMove(b.transform.position + new Vector3(15f, 0f, -25f)));
            Assert.AreEqual(2, GroupMovement.Active.Count, "one formation per group");
            Run(60f);
            Assert.AreEqual(2, TroopGroups.Groups.Count, "still two groups");
            Assert.AreEqual(inUse, TroopGroups.GroupsInUse, "group-limit usage unchanged by movement");
            Assert.AreEqual(new[] { 5, 2 }, TroopGroups.Groups.Select(x => x.Count).ToArray());
        }
    }
}
