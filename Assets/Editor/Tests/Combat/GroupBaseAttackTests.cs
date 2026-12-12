using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Ironveil.Units.Tests;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Ironveil.Combat.Tests
{
    /// <summary>
    /// Production fixes (2026-12-10), edit mode:
    ///   1. GROUP base attack: every group stays one formation (shape kept, no vehicle leaves it), its front row stops at
    ///      the group's weapon range, groups stay separate, a group without a valid formation position is reported and
    ///      not ordered (never individual positioning).
    ///   2. BASE CLICK: only the base's actual structures are a base click; ground next to a base is a ground move.
    ///   3. DESTRUCTION: explosion + ash remains at the exact death position, 5 s hold, fade, recycle, fixed pool,
    ///      no GameObject / collider / obstacle.
    /// </summary>
    public class GroupBaseAttackTests : UnitTestFixture
    {
        private const string PanzerIVPath = "Assets/Data/Units/WW2/Multipurpose Tanks/Panzer IV.asset";
        private const float Dt = 0.05f;

        private UnitDefinition panzer4;
        private float range;

        [SetUp]
        public void SetUpAttack()
        {
            panzer4 = AssetDatabase.LoadAssetAtPath<UnitDefinition>(PanzerIVPath);
            Assert.IsNotNull(panzer4, PanzerIVPath);
            range = panzer4.WeaponRangeUnityAgainst(UnitDomain.Ground);
            UnitSelectionController.AutoInput = false;
            GroupMovement.Clear();
            GroupBaseAttack.Clear();
            CombatRemains.Clear();
            EnemyBaseConcealment.DebugRevealAll = false;
        }

        [TearDown]
        public void TearDownAttack()
        {
            GroupBaseAttack.Clear();
            GroupMovement.Clear();
            CombatRemains.Clear();
            UnitSelectionController.AutoInput = true;
            EnemyBaseConcealment.DebugRevealAll = false;
            foreach (BaseSpawner s in Object.FindObjectsByType<BaseSpawner>(FindObjectsInactive.Include))
                if (s.gameObject.name == "Test Map Spawner") Object.DestroyImmediate(s.gameObject);
        }

        // ------------------------------------------------------------------ helpers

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

        private GroundUnit Spawn(Vector3 position, float yaw = 0f)
        {
            GameObject go = Object.Instantiate(panzer4.prefab, position, Quaternion.Euler(0f, yaw, 0f));
            created.Add(go);
            GroundUnit u = go.GetComponent<GroundUnit>();
            u.Initialize(panzer4, BaseController.PlayerOwnerId);
            return u;
        }

        /// <summary>A group of <paramref name="n"/> Panzer IVs in a loose 2-row block around <paramref name="centre"/>.</summary>
        private List<GroundUnit> Group(Vector3 centre, int n, float yaw = 0f)
        {
            var units = new List<GroundUnit>();
            Quaternion q = Quaternion.Euler(0f, yaw, 0f);
            for (int i = 0; i < n; i++)
            {
                Vector3 p = centre + q * new Vector3((i % 3 - 1) * 1.6f, 0f, -(i / 3) * 1.6f);
                GroundUnit u = Spawn(p, yaw);
                object token = new object();
                Assert.IsTrue(TroopGroups.TryReserve(token));
                TroopGroups.Admit(u, token);
                units.Add(u);
            }

            Assert.IsTrue(units.All(u => TroopGroups.GroupOf(u) == TroopGroups.GroupOf(units[0])), "one group");
            return units;
        }

        private static Vector3 Away(BaseController b, Vector3 dir, float distance)
        {
            Vector3 p = b.transform.position + dir.normalized * distance;
            p.y = 0f;
            return p;
        }

        private static float Flat(Vector3 a, Vector3 b) => BaseCombatState.FlatDistance(a, b);

        /// <summary>
        /// Runs until every attacker has settled (no formation, not moving), checking the core invariant on EVERY step:
        /// a member of a group attack only moves as part of its formation - never on its own.
        /// </summary>
        private static void RunAttack(IEnumerable<GroundUnit> units, float maxSeconds, out int independentMoves)
        {
            independentMoves = 0;
            var list = units.ToList();
            float settledFor = 0f;
            for (float t = 0f; t < maxSeconds; t += Dt)
            {
                UnitSystemDriver.Tick(Dt);
                bool busy = false;
                foreach (GroundUnit u in list)
                {
                    if (u == null || !u.IsAlive) continue;
                    bool inFormation = GroupMovement.FormationOf(u) != null;
                    if (u.Mover.IsMoving && !inFormation) independentMoves++;
                    busy |= inFormation || u.Mover.IsMoving;
                }

                settledFor = busy ? 0f : settledFor + Dt;
                if (settledFor > 1f) return;
            }
        }

        private static float Highest(BaseCombatState s) => s.Flaks.Max(f => f.CurrentHitPoints);

        // ------------------------------------------------------------------ 1. group attack

        [Test]
        public void GroupAttack_KeepsFormation_StopsWhenEveryVehicleCanFire_NoVehicleLeaves()
        {
            BaseController b = NpcBase(Vector3.zero);
            BaseCombatState s = BaseCombatState.For(b);
            List<GroundUnit> g = Group(Away(b, Vector3.back, 90f), 5);

            Assert.AreEqual(5, GroupBaseAttack.Begin(g, s), "the whole group is ordered");
            Assert.AreEqual(0, GroupBaseAttack.LastFailures.Count);
            GroupMovement.Formation f = GroupMovement.FormationOf(g[0]);
            Assert.IsNotNull(f, "marching as a formation");
            Assert.IsTrue(g.All(u => GroupMovement.FormationOf(u) == f), "ONE formation for the whole group");
            Assert.IsTrue(g.All(u => u.HoldsFormationAttack && u.Weapon.ForcedBase == s), "every troop holds the base attack");
            var finals = g.Select(u => f.Finals[f.IndexOf(u)]).ToList();
            var offsets = g.Select(u => f.Offsets[f.IndexOf(u)]).ToList();
            Vector3 forward = f.Heading;

            RunAttack(g, 120f, out int independent);
            Assert.AreEqual(0, independent, "no vehicle ever moved outside its formation");

            // 2026-12-12: the march stops where EVERY vehicle reaches a Flak (it no longer drives on to the exact slots, where
            // a casemate could not aim). Shape kept: the block halts as one formation, so every vehicle stands at its planned
            // offset from the block's centre (the planned slots' centre), with the same tolerance as before.
            Vector3 standCentre = g.Aggregate(Vector3.zero, (a, u) => a + u.transform.position) / g.Count;
            Vector3 planCentre = finals.Aggregate(Vector3.zero, (a, p) => a + p) / finals.Count;
            for (int i = 0; i < g.Count; i++)
                Assert.Less(Flat(g[i].transform.position - standCentre, finals[i] - planCentre), 0.6f, $"vehicle {i} keeps its place in the formation");

            // EVERY vehicle (not only the front row, as before) within weapon range of its Flak; the block faces the base.
            float front = offsets.Max(o => o.y);
            FlakHealth target = s.NearestAttackableFlak(standCentre);
            for (int i = 0; i < g.Count; i++)
            {
                Assert.IsNotNull(g[i].Weapon.FlakTarget, $"vehicle {i} has a Flak target");
                Assert.LessOrEqual(Flat(g[i].transform.position, g[i].Weapon.FlakTarget.transform.position), range + 0.05f, $"vehicle {i} in range of its Flak");
            }

            Vector3 toFlak = target.transform.position - g[0].transform.position;
            toFlak.y = 0f;
            Assert.Greater(Vector3.Dot(toFlak.normalized, g[0].transform.forward), 0.7f, "faces the target");
            Assert.Less(s.RemainingFlakHitPoints, 10_800f, "the group is firing on the base");

            // Vehicles never step forward on their own: positions stay fixed while the attack continues. Fire is paused for
            // this check: at 5,400 HP (2026-12-12) five Panzer IVs destroy the target Flak in about 4 s, and the group then
            // rightly advances on the next Flak as a formation - which is not what this check is about.
            foreach (GroundUnit u in g) u.Weapon.enabled = false;
            Assert.Greater(s.ActiveFlaks, 0, "the base still stands for the hold check");
            var held = g.Select(u => u.transform.position).ToList();
            RunAttack(g, 10f, out independent);
            for (float t = 0f; t < 10f; t += Dt) UnitSystemDriver.Tick(Dt);
            Assert.AreEqual(0, independent);
            for (int i = 0; i < g.Count; i++) Assert.Less(Flat(g[i].transform.position, held[i]), 0.1f, $"vehicle {i} holds its slot");
            Debug.Log($"[GroupBaseAttack] range {range:0.00}, front row {front:0.00} ahead of centre, finals {string.Join(" ", finals.Select(p => Flat(p, target.transform.position).ToString("0.0")))}");
        }

        [Test]
        public void GroupAttack_FourApproachDirections_EachFormationApproachesFromItsOwnSide()
        {
            Vector3[] dirs = { Vector3.forward, Vector3.right, Vector3.back, Vector3.left };
            foreach (Vector3 dir in dirs)
            {
                BaseController b = NpcBase(Vector3.zero);
                BaseCombatState s = BaseCombatState.For(b);
                List<GroundUnit> g = Group(Away(b, dir, 85f), 5, Mathf.Atan2(-dir.x, -dir.z) * Mathf.Rad2Deg);
                Assert.AreEqual(5, GroupBaseAttack.Begin(g, s), $"direction {dir}");
                RunAttack(g, 120f, out int independent);
                Assert.AreEqual(0, independent, $"direction {dir}: no vehicle left its formation");
                Vector3 c = g.Aggregate(Vector3.zero, (a, u) => a + u.transform.position) / g.Count;
                Assert.Greater(Vector3.Dot((c - b.transform.position).normalized, dir), 0.5f, $"direction {dir}: stopped on its own side");
                float nearest = g.Min(u => s.Flaks.Min(f => Flat(u.transform.position, f.transform.position)));
                Assert.LessOrEqual(nearest, range + 0.05f, $"direction {dir}: front row in range");

                foreach (GroundUnit u in g) u.Remove();
                GroupBaseAttack.Clear();
                GroupMovement.Clear();
                TroopGroups.Clear();
                foreach (BaseSpawner sp in Object.FindObjectsByType<BaseSpawner>(FindObjectsInactive.Include))
                    if (sp.gameObject.name == "Test Map Spawner") Object.DestroyImmediate(sp.gameObject);
                GroundNavigation.InvalidateObstacles();
            }
        }

        [Test]
        public void GroupAttack_TwoGroups_StaySeparateFormations_NoRing()
        {
            BaseController b = NpcBase(Vector3.zero);
            BaseCombatState s = BaseCombatState.For(b);
            List<GroundUnit> g1 = Group(Away(b, Vector3.back, 90f) + Vector3.left * 3f, 5);
            List<GroundUnit> g2 = Group(Away(b, Vector3.back, 90f) + Vector3.right * 6f, 5);
            Assert.AreNotSame(TroopGroups.GroupOf(g1[0]), TroopGroups.GroupOf(g2[0]), "two groups");
            var all = g1.Concat(g2).ToList();

            Assert.AreEqual(10, GroupBaseAttack.Begin(all, s));
            Assert.AreEqual(2, GroupMovement.Active.Count, "one formation per group");
            Assert.AreNotSame(GroupMovement.FormationOf(g1[0]), GroupMovement.FormationOf(g2[0]));
            RunAttack(all, 150f, out int independent);
            Assert.AreEqual(0, independent);

            float pitch = GroupFormation.PitchFor(g1);
            float between = g1.Min(a => g2.Min(c => Flat(a.transform.position, c.transform.position)));
            Assert.GreaterOrEqual(between, pitch * 0.9f, "groups never overlap");
            Vector3 c1 = g1.Aggregate(Vector3.zero, (a, u) => a + u.transform.position) / 5f;
            Vector3 c2 = g2.Aggregate(Vector3.zero, (a, u) => a + u.transform.position) / 5f;
            float spread1 = g1.Max(u => Flat(u.transform.position, c1)), spread2 = g2.Max(u => Flat(u.transform.position, c2));
            Assert.Less(spread1, Flat(c1, c2), "group 1 stays a compact block");
            Assert.Less(spread2, Flat(c1, c2), "group 2 stays a compact block");

            // Not a ring: the ten vehicles do NOT all stand at the same distance from the base.
            var radii = all.Select(u => Flat(u.transform.position, b.transform.position)).ToList();
            Assert.Greater(radii.Max() - radii.Min(), pitch * 0.8f, "rows at different depths (formation, not a ring)");
        }

        [Test]
        public void GroupAttack_NoValidFormationPosition_IsReported_AndNothingIsOrdered()
        {
            BaseController b = NpcBase(Vector3.zero);
            BaseCombatState s = BaseCombatState.For(b);
            List<GroundUnit> g = Group(Away(b, Vector3.back, 90f), 5);
            // Water everywhere around the base except the start area: no formation can stand within weapon range.
            GroundNavigation.TestWorld.water.Add(new Rect(-80f, -80f, 160f, 160f));
            GroundNavigation.Invalidate();
            GroundNavigation.InvalidateObstacles();

            LogAssert.Expect(LogType.Warning, new Regex(@"\[GroupBaseAttack\].*no formation firing position"));
            Assert.AreEqual(0, GroupBaseAttack.Begin(g, s), "not ordered");
            Assert.AreEqual(1, GroupBaseAttack.LastFailures.Count, "the limitation is reported");
            Assert.AreEqual(5, GroupBaseAttack.LastFailures[0].members);
            StringAssert.Contains("invalid ground", GroupBaseAttack.LastFailures[0].reason);
            Assert.IsTrue(g.All(u => u.Weapon.ForcedBase == null && !u.HoldsFormationAttack && GroupMovement.FormationOf(u) == null),
                "no individual fallback: no troop got the order");
            for (float t = 0f; t < 5f; t += Dt) UnitSystemDriver.Tick(Dt);
            Assert.IsTrue(g.All(u => !u.Mover.IsMoving), "nobody drives off alone");
        }

        [Test]
        public void GroupAttack_FlakDestroyed_GroupMovesOnAsFormation_EndsWhenNoneLeft()
        {
            BaseController b = NpcBase(Vector3.zero);
            BaseCombatState s = BaseCombatState.For(b);
            foreach (FlakHealth f in s.Flaks) f.TakeDamage(f.CurrentHitPoints - 2250f, null); // three Panzer IV hits each
            List<GroundUnit> g = Group(Away(b, Vector3.left, 90f), 5);
            Assert.AreEqual(5, GroupBaseAttack.Begin(g, s));

            int independent = 0;
            for (float t = 0f; t < 240f && s.IsDefended; t += Dt)
            {
                UnitSystemDriver.Tick(Dt);
                foreach (GroundUnit u in g) if (u.Mover.IsMoving && GroupMovement.FormationOf(u) == null) independent++;
            }

            Assert.IsFalse(s.IsDefended, "both Flaks destroyed by the group");
            Assert.AreEqual(0, independent, "the group only ever moved as a formation, also between Flaks");
            Assert.AreEqual(2, CombatRemains.Created, "remains for both Flaks");
            for (float t = 0f; t < 1f; t += Dt) UnitSystemDriver.Tick(Dt);
            Assert.AreEqual(0, GroupBaseAttack.ActiveCount, "the attack ends with the last Flak");
            Assert.IsTrue(g.All(u => !u.HoldsFormationAttack));
        }

        [Test]
        public void GroupAttack_AnotherOrder_TakesOnlyThatTroopOut()
        {
            BaseController b = NpcBase(Vector3.zero);
            BaseCombatState s = BaseCombatState.For(b);
            List<GroundUnit> g = Group(Away(b, Vector3.back, 90f), 5);
            Assert.AreEqual(5, GroupBaseAttack.Begin(g, s));
            Assert.IsTrue(g[0].CommandMove(Away(b, Vector3.back, 120f)));
            Assert.IsFalse(g[0].HoldsFormationAttack);
            Assert.IsNull(g[0].Weapon.ForcedBase);
            Assert.IsTrue(g.Skip(1).All(u => u.HoldsFormationAttack && GroupMovement.FormationOf(u) != null), "the others keep attacking in formation");
        }

        // ------------------------------------------------------------------ 2. base click vs ground click

        private Camera TopCamera(Vector3 target)
        {
            var go = new GameObject("Test Click Camera");
            created.Add(go);
            Camera cam = go.AddComponent<Camera>();
            cam.pixelRect = new Rect(0f, 0f, 1280f, 720f);
            go.transform.position = target + new Vector3(0f, 60f, -30f);
            go.transform.LookAt(target);
            return cam;
        }

        private static Ray RayAt(Camera cam, Vector3 world) => new Ray(cam.transform.position, (world - cam.transform.position).normalized);

        [Test]
        public void BaseClick_OnFlakOrBaseModel_IsTheBase_OnNearbyGround_IsNot()
        {
            BaseController b = NpcBase(Vector3.zero);
            BaseCombatState s = BaseCombatState.For(b);
            Camera cam = TopCamera(b.transform.position);

            // Concealed (default): the base model is visible and clickable; hidden Flaks are not.
            Assert.AreSame(s, BaseClickTest.PickHostileBase(RayAt(cam, b.transform.position)), "the base model");
            EnemyBaseConcealment.DebugRevealAll = true;
            foreach (EnemyBaseConcealment c in Object.FindObjectsByType<EnemyBaseConcealment>(FindObjectsInactive.Include)) c.Apply(true);
            foreach (FlakHealth f in s.Flaks)
            {
                Vector3 top = f.transform.position + Vector3.up * 0.3f;
                Assert.AreSame(s, BaseClickTest.PickHostileBase(RayAt(cam, top)), "a revealed Flak is the base");
            }

            // Ground around the base: beyond the outermost structure in 16 directions -> never the base.
            float footprint = GroundNavigation.BaseFootprintRadius(b);
            int checkedPoints = 0;
            for (int i = 0; i < 16; i++)
            {
                Vector3 dir = Quaternion.Euler(0f, i * 22.5f, 0f) * Vector3.forward;
                Vector3 ground = Away(b, dir, footprint + 6f);
                Vector3 straightDown = ground + Vector3.up * 50f;
                Assert.IsNull(BaseClickTest.PickHostileBase(new Ray(straightDown, Vector3.down)), $"ground at {ground} (beside the base) is not the base");
                checkedPoints++;
            }

            Assert.AreEqual(16, checkedPoints);
            // The old base-menu hover region reached further out than the structures: the new test does not.
            Debug.Log($"[BaseClick] footprint radius {footprint:0.00}");
        }

        [Test]
        public void RightClick_OnBase_AttacksInFormation_OnNearbyGround_MovesWithoutAttacking()
        {
            BaseController b = NpcBase(Vector3.zero);
            BaseCombatState s = BaseCombatState.For(b);
            List<GroundUnit> g = Group(Away(b, Vector3.back, 90f), 5);
            var ground = GameObject.CreatePrimitive(PrimitiveType.Plane);
            created.Add(ground);
            ground.transform.localScale = Vector3.one * 100f;
            Physics.SyncTransforms();
            var selection = new GameObject("Test Selection").AddComponent<UnitSelectionController>();
            created.Add(selection.gameObject);
            selection.SelectGroup(TroopGroups.GroupOf(g[0]));

            // Ground right next to the base (just outside its structures): a move, no base attack, no forced target.
            float footprint = GroundNavigation.BaseFootprintRadius(b);
            Vector3 beside = Away(b, Vector3.back, footprint + 6f);
            Camera cam = TopCamera(beside);
            Vector3 screen = cam.WorldToScreenPoint(beside);
            Assert.IsNull(UnitSelectionController.PickHostileBase(cam, screen), "beside the base");
            Assert.IsTrue(selection.HandleSecondaryClick(cam, screen), "ground move issued");
            Assert.AreEqual(0, GroupBaseAttack.ActiveCount, "no base attack");
            Assert.IsTrue(g.All(u => u.Weapon.ForcedBase == null && !u.HoldsFormationAttack));
            Assert.IsNotNull(GroupMovement.FormationOf(g[0]), "an ordinary group move");

            // Directly on the base: a group base attack.
            cam = TopCamera(b.transform.position);
            screen = cam.WorldToScreenPoint(b.transform.position);
            Assert.AreSame(s, UnitSelectionController.PickHostileBase(cam, screen));
            Assert.IsTrue(selection.HandleSecondaryClick(cam, screen), "attack order");
            Assert.AreEqual(1, GroupBaseAttack.ActiveCount);
            Assert.IsTrue(g.All(u => u.Weapon.ForcedBase == s && u.HoldsFormationAttack && GroupMovement.FormationOf(u) == GroupMovement.FormationOf(g[0])));
        }

        // ------------------------------------------------------------------ 3. destruction effects

        [Test]
        public void TroopDeath_ExplosionAndRemains_AtExactPosition_FiveSecondHold_FadeThenRecycled()
        {
            GroundUnit u = Spawn(new Vector3(12.3f, 0f, -7.9f), 33f);
            Vector3 death = u.transform.position;
            int objectsBefore = Object.FindObjectsByType<GameObject>(FindObjectsInactive.Include).Length;
            u.Health.TakeDamage(u.Health.MaxHealth * 2f, null);
            Assert.AreEqual(UnitState.Dead, u.State);
            Assert.AreEqual(1, CombatEffects.Destructions, "explosion");
            Assert.AreEqual(death.x, CombatEffects.LastDestructionPosition.x, 1e-4f);
            Assert.AreEqual(death.z, CombatEffects.LastDestructionPosition.z, 1e-4f);
            Assert.IsTrue(CombatRemains.TryGetNewest(out CombatRemains.Remains r));
            Assert.AreEqual(death.x, r.position.x, 1e-4f, "remains at the exact death position");
            Assert.AreEqual(death.z, r.position.z, 1e-4f);
            Assert.Greater(r.diameter, 0.5f);
            Assert.LessOrEqual(Object.FindObjectsByType<GameObject>(FindObjectsInactive.Include).Length, objectsBefore,
                "no GameObject is created for the remains (edit mode: nothing for the explosion either)");
            Assert.IsFalse(GroundNavigation.HitsObstacle(death, 0.3f, 0f), "no navigation obstacle");
            Assert.IsFalse(Physics.Raycast(death + Vector3.up * 10f, Vector3.down, 20f), "no collider to hit");

            // Lifecycle through the simulation tick: fade in, fully visible to 5 s, fading 5-6 s, recycled after.
            float t = 0f;
            void Advance(float until) { while (t < until - 1e-4f) { UnitSystemDriver.Tick(Dt); t += Dt; } }
            Advance(0.5f);
            Assert.AreEqual(1f, CombatRemains.AlphaAt(Newest().age), 1e-4f, "fully visible");
            Advance(4.95f);
            Assert.AreEqual(1f, CombatRemains.AlphaAt(Newest().age), 1e-4f, "still fully visible just before 5 s");
            Advance(5.5f);
            float mid = CombatRemains.AlphaAt(Newest().age);
            Assert.That(mid, Is.InRange(0.3f, 0.7f), "fading after 5 s");
            Advance(5.95f);
            Assert.Less(CombatRemains.AlphaAt(Newest().age), 0.1f);
            Advance(6.1f);
            Assert.AreEqual(0, CombatRemains.LiveCount, "recycled after the fade");
        }

        private static CombatRemains.Remains Newest()
        {
            Assert.IsTrue(CombatRemains.TryGetNewest(out CombatRemains.Remains r), "remains still live");
            return r;
        }

        [Test]
        public void SimultaneousDeaths_EachGetsItsOwnRemains_PoolNeverGrows()
        {
            var units = new List<GroundUnit>();
            for (int i = 0; i < 12; i++) units.Add(Spawn(new Vector3(i * 3.1f, 0f, i * -1.7f)));
            var positions = units.Select(u => u.transform.position).ToList();
            foreach (GroundUnit u in units) u.Health.TakeDamage(1e9f, null); // the same step
            Assert.AreEqual(12, CombatEffects.Destructions);
            Assert.AreEqual(12, CombatRemains.LiveCount);
            var live = Enumerable.Range(0, CombatRemains.Capacity).Select(CombatRemains.Get).Where(x => x.live).ToList();
            foreach (Vector3 p in positions)
                Assert.IsTrue(live.Any(x => Mathf.Abs(x.position.x - p.x) < 1e-4f && Mathf.Abs(x.position.z - p.z) < 1e-4f), $"remains at {p}");

            // Far more deaths than slots: the pool stays at its capacity, the oldest are recycled first.
            for (int i = 0; i < CombatRemains.Capacity + 40; i++) CombatRemains.Spawn(new Vector3(i, 0f, 0f), 1f, 0f, false);
            Assert.AreEqual(CombatRemains.Capacity, CombatRemains.LiveCount);
            Assert.AreEqual(12 + 40, CombatRemains.RecycledEarly);
            for (float t = 0f; t < CombatRemains.TotalLifetime + 0.2f; t += Dt) UnitSystemDriver.Tick(Dt);
            Assert.AreEqual(0, CombatRemains.LiveCount, "all gone after their lifetime");
        }

        [Test]
        public void FlakDestroyed_ExplosionAndRemains_AtItsPosition_LargerThanATroops()
        {
            BaseController b = NpcBase(Vector3.zero);
            BaseCombatState s = BaseCombatState.For(b);
            FlakHealth f = s.Flaks[0];
            f.TakeDamage(f.CurrentHitPoints, null);
            Assert.IsTrue(f.IsDestroyed);
            Assert.AreEqual(1, CombatEffects.Destructions);
            Assert.IsTrue(CombatRemains.TryGetNewest(out CombatRemains.Remains r));
            Assert.IsTrue(r.structure);
            Assert.AreEqual(f.transform.position.x, r.position.x, 1e-4f);
            Assert.AreEqual(f.transform.position.z, r.position.z, 1e-4f);
            Assert.Greater(r.diameter, panzer4.footprintRadius * 2f * CombatRemains.TroopScorchScale, "a Flak leaves a larger patch");
            for (float t = 0f; t < CombatRemains.TotalLifetime + 0.2f; t += Dt) UnitSystemDriver.Tick(Dt);
            Assert.AreEqual(0, CombatRemains.LiveCount, "not permanent");
            Assert.AreEqual(1, s.DestroyedFlaks, "Flak combat state unchanged by the effect");
        }
    }
}
