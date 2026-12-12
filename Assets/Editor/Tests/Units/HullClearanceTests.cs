using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Ironveil.Units.Tests
{
    /// <summary>
    /// Live-verification follow-up (2026-12-11): vehicle hulls must not overlap. Measured on every simulation step with
    /// the vehicles' measured hull rectangles (GroundUnit.HullSize / HullCentre, the meshes' footprint in the unit's own
    /// frame; vehicles have no physics colliders) at their ACTUAL headings - an independent separating-axis test here, not
    /// the production helper. Mixed vehicle sizes, four approach directions, crossing groups, two groups attacking one
    /// base, losses during the approach, and reinforcement of a group with a vacancy.
    /// </summary>
    public class HullClearanceTests : UnitTestFixture
    {
        private const float Dt = 0.05f;
        private static readonly string[] MixedPaths =
        {
            "Assets/Data/Units/WW2/Multipurpose Tanks/Panzer IV.asset",
            "Assets/Data/Units/WW2/Heavy Tanks/King Tiger.asset",
            "Assets/Data/Units/WW2/Multipurpose Tanks/M4 Sherman.asset",
            "Assets/Data/Units/WW2/Heavy Tanks/Tiger I.asset",
            "Assets/Data/Units/WW2/Heavy Tanks/Churchill IV.asset",
        };

        /// <summary>Base attackers only (UnitCombatRules.CanAttackBases): four different hull sizes.</summary>
        private static readonly string[] AttackerPaths =
        {
            "Assets/Data/Units/WW2/Multipurpose Tanks/Panzer IV.asset",
            "Assets/Data/Units/WW2/Multipurpose Tanks/M4 Sherman.asset",
            "Assets/Data/Units/WW2/Multipurpose Tanks/M3 Lee.asset",
            "Assets/Data/Units/WW2/Multipurpose Tanks/Comet.asset",
            "Assets/Data/Units/WW2/Multipurpose Tanks/Panzer IV.asset",
        };

        private UnitDefinition[] mixed, attackers;

        [SetUp]
        public void SetUpHull()
        {
            mixed = MixedPaths.Select(p => AssetDatabase.LoadAssetAtPath<UnitDefinition>(p)).ToArray();
            Assert.IsTrue(mixed.All(d => d != null), "mixed definitions");
            attackers = AttackerPaths.Select(p => AssetDatabase.LoadAssetAtPath<UnitDefinition>(p)).ToArray();
            Assert.IsTrue(attackers.All(d => d != null && UnitCombatRules.CanAttackBases(d)), "attacker definitions");
            UnitSelectionController.AutoInput = false;
            GroupMovement.Clear();
            GroupBaseAttack.Clear();
            CombatRemains.Clear();
        }

        [TearDown]
        public void TearDownHull()
        {
            GroupBaseAttack.Clear();
            GroupMovement.Clear();
            CombatRemains.Clear();
            UnitSelectionController.AutoInput = true;
            foreach (UnitSelectionController s in Object.FindObjectsByType<UnitSelectionController>(FindObjectsInactive.Include)) Object.DestroyImmediate(s.gameObject);
            foreach (BaseSpawner s in Object.FindObjectsByType<BaseSpawner>(FindObjectsInactive.Include))
                if (s.gameObject.name == "Test Map Spawner") Object.DestroyImmediate(s.gameObject);
        }

        // ------------------------------------------------------------------ independent hull geometry

        private static Vector2 Flat2(Vector3 v) => new Vector2(v.x, v.z);

        /// <summary>Penetration depth of two units' oriented hull rectangles (0 = not overlapping), separating-axis test.</summary>
        internal static float Overlap(GroundUnit a, GroundUnit b)
        {
            Vector2 fa = Flat2(a.transform.forward).normalized, fb = Flat2(b.transform.forward).normalized;
            Vector2 ra = new Vector2(fa.y, -fa.x), rb = new Vector2(fb.y, -fb.x);
            Vector2 ca = Flat2(a.transform.position) + ra * a.HullCentre.x + fa * a.HullCentre.y;
            Vector2 cb = Flat2(b.transform.position) + rb * b.HullCentre.x + fb * b.HullCentre.y;
            Vector2[] axes = { fa, ra, fb, rb };
            float min = float.MaxValue;
            foreach (Vector2 ax in axes)
            {
                float ea = Mathf.Abs(Vector2.Dot(fa, ax)) * a.HullSize.y * 0.5f + Mathf.Abs(Vector2.Dot(ra, ax)) * a.HullSize.x * 0.5f;
                float eb = Mathf.Abs(Vector2.Dot(fb, ax)) * b.HullSize.y * 0.5f + Mathf.Abs(Vector2.Dot(rb, ax)) * b.HullSize.x * 0.5f;
                float o = ea + eb - Mathf.Abs(Vector2.Dot(cb - ca, ax));
                if (o <= 0f) return 0f;
                min = Mathf.Min(min, o);
            }

            return min;
        }

        private sealed class Watch
        {
            public float maxTransient;
            public string worst = "none";
            public int steps;

            public void Sample(IReadOnlyList<GroundUnit> all, float t)
            {
                steps++;
                for (int i = 0; i < all.Count; i++)
                for (int j = i + 1; j < all.Count; j++)
                {
                    GroundUnit a = all[i], b = all[j];
                    if (a == null || b == null || !a.IsAlive || !b.IsAlive) continue;
                    float o = Overlap(a, b);
                    if (o <= maxTransient) continue;
                    maxTransient = o;
                    worst = $"t={t:0.00} {a.Definition.displayName}#{a.Serial} - {b.Definition.displayName}#{b.Serial} overlap {o:0.000} at {a.transform.position:F2} / {b.transform.position:F2}";
                }
            }
        }

        private static float SettledOverlap(IReadOnlyList<GroundUnit> all, out string what)
        {
            float worst = 0f;
            what = "none";
            for (int i = 0; i < all.Count; i++)
            for (int j = i + 1; j < all.Count; j++)
            {
                if (all[i] == null || all[j] == null || !all[i].IsAlive || !all[j].IsAlive) continue;
                float o = Overlap(all[i], all[j]);
                if (o > worst) { worst = o; what = $"{all[i].Definition.displayName}#{all[i].Serial} - {all[j].Definition.displayName}#{all[j].Serial} {o:0.000}"; }
            }

            return worst;
        }

        /// <summary>Runs until every unit is idle for 1 s (or <paramref name="max"/>), sampling hull overlap on every step.</summary>
        private static bool RunWatched(IReadOnlyList<GroundUnit> all, float max, Watch w, System.Action<float> each = null)
        {
            float settled = 0f;
            for (float t = 0f; t < max; t += Dt)
            {
                UnitSystemDriver.Tick(Dt);
                each?.Invoke(t);
                w.Sample(all, t);
                bool busy = all.Any(u => u != null && u.IsAlive && (u.Mover.IsMoving || GroupMovement.FormationOf(u) != null));
                settled = busy ? 0f : settled + Dt;
                if (settled > 1f) return true;
            }

            return false;
        }

        // ------------------------------------------------------------------ setup helpers

        private BaseController NpcBase(Vector3 position)
        {
            var spawner = new GameObject("Test Map Spawner");
            spawner.AddComponent<BaseSpawner>();
            created.Add(spawner);
            GameObject root = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(FoundationDir + "Tank Foundation.prefab"));
            root.name = "GeneratedBase_Tank_001";
            root.transform.SetParent(spawner.transform, false);
            root.transform.position = position;
            root.transform.localScale = Vector3.one * 6.5f;
            BaseController c = root.AddComponent<BaseController>();
            c.InitializeIdentity("BASE_TANK_001", "Tank Base");
            Assert.AreEqual(BaseConstruction.InitResult.Initialised, BaseConstruction.InitialiseBase(c, settings, null, out string e), e);
            Assert.AreEqual(NpcEnemyBases.PrepareResult.Converted, NpcEnemyBases.Prepare(c, out e), e);
            GroundNavigation.InvalidateObstacles();
            return c;
        }

        private GroundUnit Spawn(UnitDefinition d, Vector3 position, float yaw)
        {
            GameObject go = Object.Instantiate(d.prefab, position, Quaternion.Euler(0f, yaw, 0f));
            created.Add(go);
            GroundUnit u = go.GetComponent<GroundUnit>();
            u.Initialize(d, BaseController.PlayerOwnerId);
            u.Weapon.enabled = false;
            return u;
        }

        /// <summary>A mixed group of five (Panzer IV, King Tiger, M4 Sherman, Tiger I, Churchill IV) spread around <paramref name="centre"/>.</summary>
        private List<GroundUnit> MixedGroup(Vector3 centre, float yaw, bool weapons = false, UnitDefinition[] kinds = null)
        {
            kinds = kinds ?? mixed;
            var units = new List<GroundUnit>();
            Quaternion q = Quaternion.Euler(0f, yaw, 0f);
            for (int i = 0; i < kinds.Length; i++)
            {
                GroundUnit u = Spawn(kinds[i], centre + q * new Vector3((i % 3 - 1) * 1.8f, 0f, -(i / 3) * 1.8f), yaw);
                u.Weapon.enabled = weapons;
                object token = new object();
                Assert.IsTrue(TroopGroups.TryReserve(token));
                TroopGroups.Admit(u, token);
                units.Add(u);
            }

            return units;
        }

        private static Vector3 Away(BaseController b, Vector3 dir, float distance)
        {
            Vector3 p = b.transform.position + dir.normalized * distance;
            p.y = 0f;
            return p;
        }

        private UnitSelectionController NewSelection()
        {
            var go = new GameObject("Test Unit Selection");
            created.Add(go);
            return go.AddComponent<UnitSelectionController>();
        }

        private static string State(IEnumerable<GroundUnit> units) => string.Join("; ", units.Select(u =>
        {
            GroupMovement.Formation f = GroupMovement.FormationOf(u);
            return $"{u.Definition.displayName}#{u.Serial} at {u.transform.position:F2} yaw {u.transform.eulerAngles.y:0} moving {u.Mover.IsMoving} held {u.Mover.HullBlockedSeconds:0.0}s" +
                   (f != null ? $" formation leader {f.Leader:F1} arrived {f.LeaderArrived} slotErr {f.MaxSlotError:0.00} speed {f.CurrentSpeed:0.00}" : " no formation");
        })) + $" | blocks {VehicleHullSpacing.Blocks} slides {VehicleHullSpacing.Slides} nudges {VehicleHullSpacing.Nudges}";

        private static string Hulls(IEnumerable<GroundUnit> units) =>
            string.Join(", ", units.Select(u => $"{u.Definition.displayName} {u.HullSize.x:0.00}x{u.HullSize.y:0.00}"));

        // ------------------------------------------------------------------ tests

        [Test]
        public void MixedGroup_MovesInFourDirections_NoHullOverlap_WhileMovingOrSettled()
        {
            Vector3[] dirs = { Vector3.forward, Vector3.right, Vector3.back, Vector3.left };
            UnitSelectionController s = NewSelection();
            List<GroundUnit> g = MixedGroup(Vector3.zero, 0f);
            Debug.Log("[HullClearance] hulls: " + Hulls(g));
            var w = new Watch();
            foreach (Vector3 dir in dirs)
            {
                s.SelectGroup(TroopGroups.GroupOf(g[0]));
                Vector3 c = g.Aggregate(Vector3.zero, (a, u) => a + u.transform.position) / g.Count;
                Assert.IsTrue(s.CommandMove(c + dir * 30f), $"move {dir}");
                Assert.IsTrue(RunWatched(g, 120f, w), $"move {dir}: the group settled");
                float settled = SettledOverlap(g, out string what);
                Assert.AreEqual(0f, settled, $"move {dir}: settled formation has no hull overlap ({what})");
            }

            Debug.Log($"[HullClearance] mixed group, four directions: max transient overlap {w.maxTransient:0.000} ({w.worst}), steps {w.steps}");
            Assert.LessOrEqual(w.maxTransient, 0.001f, "no hull overlap while moving: " + w.worst);
        }

        [Test]
        public void TwoGroups_CrossThroughEachOther_NoHullOverlap_BothArrive()
        {
            UnitSelectionController s = NewSelection();
            List<GroundUnit> g1 = MixedGroup(new Vector3(0f, 0f, -15f), 0f);
            List<GroundUnit> g2 = MixedGroup(new Vector3(0f, 0f, 15f), 180f);
            var all = g1.Concat(g2).ToList();
            var w = new Watch();
            s.SelectGroup(TroopGroups.GroupOf(g1[0]));
            Assert.IsTrue(s.CommandMove(new Vector3(0f, 0f, 15f)));
            s.SelectGroup(TroopGroups.GroupOf(g2[0]));
            Assert.IsTrue(s.CommandMove(new Vector3(0f, 0f, -15f)));
            Assert.IsTrue(RunWatched(all, 180f, w), "both groups settled (no deadlock): " + State(all));
            Vector3 c1 = g1.Aggregate(Vector3.zero, (a, u) => a + u.transform.position) / 5f, c2 = g2.Aggregate(Vector3.zero, (a, u) => a + u.transform.position) / 5f;
            Assert.Less(Vector3.Distance(new Vector3(c1.x, 0f, c1.z), new Vector3(0f, 0f, 15f)), 3f, "group 1 arrived");
            Assert.Less(Vector3.Distance(new Vector3(c2.x, 0f, c2.z), new Vector3(0f, 0f, -15f)), 3f, "group 2 arrived");
            Assert.AreEqual(0f, SettledOverlap(all, out string what), "settled: " + what);
            Debug.Log($"[HullClearance] crossing groups: max transient overlap {w.maxTransient:0.000} ({w.worst})");
            Assert.LessOrEqual(w.maxTransient, 0.001f, "no hull overlap while crossing: " + w.worst);
        }

        [Test]
        public void MixedGroupAttack_FourApproachDirections_NoHullOverlap()
        {
            Vector3[] dirs = { Vector3.forward, Vector3.right, Vector3.back, Vector3.left };
            var w = new Watch();
            foreach (Vector3 dir in dirs)
            {
                BaseController b = NpcBase(Vector3.zero);
                BaseCombatState st = BaseCombatState.For(b);
                List<GroundUnit> g = MixedGroup(Away(b, dir, 70f), Mathf.Atan2(-dir.x, -dir.z) * Mathf.Rad2Deg, true, attackers);
                if (dir == Vector3.forward) Debug.Log("[HullClearance] attacker hulls: " + Hulls(g));
                Assert.AreEqual(5, GroupBaseAttack.Begin(g, st), $"direction {dir}");
                Assert.IsTrue(RunWatched(g, 150f, w), $"direction {dir}: settled at the attack position");
                Assert.AreEqual(0f, SettledOverlap(g, out string what), $"direction {dir}: settled attack formation: {what}");
                foreach (GroundUnit u in g) u.Remove();
                GroupBaseAttack.Clear();
                GroupMovement.Clear();
                TroopGroups.Clear();
                foreach (BaseSpawner sp in Object.FindObjectsByType<BaseSpawner>(FindObjectsInactive.Include))
                    if (sp.gameObject.name == "Test Map Spawner") Object.DestroyImmediate(sp.gameObject);
                GroundNavigation.InvalidateObstacles();
            }

            Debug.Log($"[HullClearance] mixed attack, four directions: max transient overlap {w.maxTransient:0.000} ({w.worst})");
            Assert.LessOrEqual(w.maxTransient, 0.001f, "no hull overlap during the approach: " + w.worst);
        }

        [Test]
        public void TwoMixedGroups_AttackOneBase_WithLossesOnTheWay_NoHullOverlap()
        {
            BaseController b = NpcBase(Vector3.zero);
            BaseCombatState st = BaseCombatState.For(b);
            List<GroundUnit> g1 = MixedGroup(Away(b, Vector3.back, 70f) + Vector3.left * 4f, 0f, true, attackers);
            List<GroundUnit> g2 = MixedGroup(Away(b, Vector3.back, 70f) + Vector3.right * 6f, 0f, true, attackers);
            var all = g1.Concat(g2).ToList();
            Assert.AreEqual(10, GroupBaseAttack.Begin(all, st));
            var w = new Watch();
            bool killed = false;
            Assert.IsTrue(RunWatched(all, 200f, w, t =>
            {
                if (killed || t < 8f) return;
                killed = true; // losses on the way: both formations re-lay out around the survivors
                g1[1].Health.TakeDamage(1e9f, null);
                g1[3].Health.TakeDamage(1e9f, null);
                g2[0].Health.TakeDamage(1e9f, null);
                g2[4].Health.TakeDamage(1e9f, null);
            }), "settled");
            Assert.IsTrue(killed);
            Assert.AreEqual(0f, SettledOverlap(all, out string what), "settled after losses: " + what);
            Debug.Log($"[HullClearance] two groups with losses: max transient overlap {w.maxTransient:0.000} ({w.worst})");
            Assert.LessOrEqual(w.maxTransient, 0.001f, "no hull overlap: " + w.worst);
        }

        [Test]
        public void Reinforcement_NewTroopJoinsTheGroupWithAVacancy_MembershipLabelsAndFormationStayConsistent()
        {
            UnitDefinition pz4 = attackers[0];
            BaseController home = NewBase("Tank");
            void ProduceNow(int n)
            {
                foreach (UnitCost c in pz4.costs) Grant(c.resource, c.amount * n);
                Queue(home, pz4, n);
                Produce(UnitProductionRules.GetQueue(home));
                Run(40f);
            }

            int G = pz4.groupSize;
            Assert.GreaterOrEqual(G, 3);
            ProduceNow(G);
            ProduceNow(3);
            Assert.AreEqual(2, TroopGroups.Groups.Count, "a full group + 3: two groups");
            TroopGroups.Group g1 = TroopGroups.Groups[0], g2 = TroopGroups.Groups[1];
            Assert.AreEqual(G, g1.Count);
            Assert.AreEqual(3, g2.Count);
            StringAssert.Contains(G + " ", GroupSelectionIndicator.CountLine(g1, out _));

            // A loss leaves a vacancy in group 1; the next troop produced joins group 1 (existing rule, unchanged).
            GroundUnit lost = g1.Members[2];
            lost.Health.TakeDamage(1e9f, null);
            Run(0.5f);
            Assert.AreEqual(G - 1, g1.Members.Count(m => m != null && m.IsAlive), "group 1 lost a vehicle");
            StringAssert.Contains((G - 1) + " ", GroupSelectionIndicator.CountLine(g1, out int alive4));
            Assert.AreEqual(G - 1, alive4, "the label count follows the loss");
            ProduceNow(1);
            GroundUnit reinforcement = UnitRegistry.All.Where(u => u != null && u.IsAlive).OrderByDescending(u => u.Serial).First();
            Assert.AreSame(g1, TroopGroups.GroupOf(reinforcement), "the reinforcement joined the group with the vacancy");
            Assert.AreEqual(2, TroopGroups.Groups.Count, "no new group");
            Assert.AreEqual(G, g1.Members.Count(m => m != null && m.IsAlive), "group 1 full again");
            Assert.AreEqual(3, g2.Count, "group 2 unchanged");
            StringAssert.Contains(G + " ", GroupSelectionIndicator.CountLine(g1, out int alive5));
            Assert.AreEqual(G, alive5, "the label count follows the reinforcement");
            Assert.AreEqual(GroupSelectionIndicator.NameOf(g1), GroupSelectionIndicator.LabelText(g1).Split('\n')[0], "same group name");

            // Selecting group 1 commands every current member (incl. the reinforcement) as ONE formation in the
            // symmetric layout for the full group, with no hull overlap.
            UnitSelectionController s = NewSelection();
            s.SelectGroup(g1);
            Assert.AreEqual(G, s.Selected.Count(u => u != null && u.IsAlive), "every current member selected");
            Assert.IsTrue(s.CommandMove(home.transform.position + new Vector3(25f, 0f, -35f)));
            GroupMovement.Formation f = GroupMovement.FormationOf(reinforcement);
            Assert.IsNotNull(f, "the reinforcement marches with the group");
            Assert.AreEqual(G, f.Members.Count);
            Assert.IsTrue(g1.Members.Where(m => m != null && m.IsAlive).All(m => GroupMovement.FormationOf(m) == f), "one formation for the whole group");
            GroupFormation.Spacing sp = GroupFormation.SpacingFor(f.Members);
            var expected = Enumerable.Range(0, G).Select(k => GroupFormation.SlotOffset(G, k, sp)).ToList();
            var actual = f.Offsets.ToList();
            Assert.AreEqual(G, actual.Count);
            foreach (Vector2 e in expected)
                Assert.Less(actual.Min(o => Vector2.Distance(o, e)), 1e-3f, $"slot {e}: the symmetric layout for {G}; actual {string.Join(" ", actual.Select(o => o.ToString("0.00")))}");
            Assert.AreEqual(G, actual.Select(o => (Mathf.RoundToInt(o.x * 100f), Mathf.RoundToInt(o.y * 100f))).Distinct().Count(), "one vehicle per slot");
            var w = new Watch();
            var all = UnitRegistry.All.Where(u => u != null && u.IsAlive).ToList();
            Assert.IsTrue(RunWatched(all, 120f, w), "settled");
            Assert.AreEqual(0f, SettledOverlap(all, out string what), "settled: " + what);
            Assert.LessOrEqual(w.maxTransient, 0.001f, "no overlap: " + w.worst);
        }
    }
}
