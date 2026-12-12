using System.Collections.Generic;
using System.Linq;
using System.Text;
using Ironveil.Units.Tests;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Ironveil.Combat.Tests
{
    /// <summary>
    /// 2026-12-12 correction pass: a full Wespe group against NPC bases, edit mode, real prefabs, real group base attack,
    /// real projectiles. Asserts the destruction times (L1 20 s ... L4 35 s), that every piece fires and that deaths never
    /// delay the survivors; the two Diagnostic_ tests log the cadence details.
    /// </summary>
    public class WespeBaseAttackSimulationTests : UnitTestFixture
    {
        private const string WespePath = "Assets/Data/Units/WW2/Artillery/Wespe.asset";
        private const float Dt = 0.05f;

        private UnitDefinition wespe;
        private readonly Dictionary<GroundUnit, List<float>> shots = new Dictionary<GroundUnit, List<float>>();
        private float now;

        [SetUp]
        public void SetUpSim()
        {
            wespe = AssetDatabase.LoadAssetAtPath<UnitDefinition>(WespePath);
            Assert.IsNotNull(wespe, WespePath);
            UnitSelectionController.AutoInput = false;
            GroupMovement.Clear();
            GroupBaseAttack.Clear();
            GroupReform.Clear();
            CombatRemains.Clear();
            FlakFireControl.Clear();
            EnemyBaseConcealment.DebugRevealAll = false;
            shots.Clear();
            now = 0f;
        }

        [TearDown]
        public void TearDownSim()
        {
            FlakFireControl.Enabled = true;
            GroupBaseAttack.Clear();
            GroupMovement.Clear();
            CombatRemains.Clear();
            UnitSelectionController.AutoInput = true;
            foreach (BaseSpawner s in Object.FindObjectsByType<BaseSpawner>(FindObjectsInactive.Include))
                if (s.gameObject.name == "Test Map Spawner") Object.DestroyImmediate(s.gameObject);
        }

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

        private List<GroundUnit> WespeGroup(Vector3 centre, int n)
        {
            var units = new List<GroundUnit>();
            for (int i = 0; i < n; i++)
            {
                Vector3 p = centre + new Vector3((i % 6 - 2.5f) * 0.9f, 0f, -(i / 6) * 1.0f);
                GameObject go = Object.Instantiate(wespe.prefab, p, Quaternion.identity);
                created.Add(go);
                GroundUnit u = go.GetComponent<GroundUnit>();
                u.Initialize(wespe, BaseController.PlayerOwnerId);
                object token = new object();
                Assert.IsTrue(TroopGroups.TryReserve(token, wespe), "group capacity for the Wespe");
                TroopGroups.Admit(u, token);
                units.Add(u);
                var list = new List<float>();
                shots[u] = list;
                u.Weapon.ShotLaunched += (w, p2) => list.Add(now);
            }

            return units;
        }

        private void Step()
        {
            UnitSystemDriver.Tick(Dt);
            now += Dt;
        }

        private static string Intervals(IEnumerable<List<float>> lists, float from, float to)
        {
            var all = new List<float>();
            foreach (List<float> l in lists)
            {
                var w = l.Where(t => t >= from && t <= to).ToList();
                for (int i = 1; i < w.Count; i++) all.Add(w[i] - w[i - 1]);
            }

            if (all.Count == 0) return "no intervals";
            all.Sort();
            return $"intervals n={all.Count} min {all[0]:0.00} median {all[all.Count / 2]:0.00} max {all[all.Count - 1]:0.00}";
        }

        [Test]
        public void Diagnostic_FullWespeGroup_FiringCadence_FlakFireOff()
        {
            FlakFireControl.Enabled = false;
            BaseController b = NpcBase(Vector3.zero);
            BaseCombatState s = BaseCombatState.For(b);
            List<GroundUnit> g = WespeGroup(new Vector3(0f, 0f, -45f), wespe.groupSize);
            Debug.Log($"[WespeSim] group of {g.Count}, one group: {g.All(u => TroopGroups.GroupOf(u) == TroopGroups.GroupOf(g[0]))}, flaks {s.TotalFlaks}, flak HP {string.Join(",", s.Flaks.Select(f => f.MaxHitPoints))}, flak radius {s.FlakRadius:0.00}, hull {g[0].HullSize}");
            Assert.AreEqual(g.Count, GroupBaseAttack.Begin(g, s), "whole group ordered");

            float firstShot = -1f;
            for (int i = 0; i < 4000 && firstShot < 0f; i++) { Step(); if (shots.Values.Any(l => l.Count > 0)) firstShot = now; }
            Assert.Greater(firstShot, 0f, "the group fired");
            for (int i = 0; i < 600; i++) Step(); // 30 s sustained
            float tA = now;
            int firedA = shots.Count(kv => kv.Value.Any(t => t >= firstShot));
            int shotsA = shots.Values.Sum(l => l.Count(t => t >= firstShot));
            var sb = new StringBuilder();
            foreach (GroundUnit u in g)
            {
                FlakHealth near = s.NearestAttackableFlak(u.transform.position); // null once the base has fallen (fast now)
                sb.Append($"{shots[u].Count(t => t >= firstShot)}@{(near != null ? BaseCombatState.FlatDistance(u.transform.position, near.transform.position).ToString("0.0") : "base down")} ");
            }
            Debug.Log($"[WespeSim] FULL: first shot {firstShot:0.00}s; in {tA - firstShot:0.0}s {firedA}/{g.Count} fired, {shotsA} shots = {shotsA / (tA - firstShot):0.00}/s (theory {g.Count / wespe.reloadSeconds:0.00}/s), {Intervals(shots.Values, firstShot, tA)}; per unit shots@distance {sb}; range {g[0].Weapon.FlakWeaponRange:0.00}");

            // Kill 12 pieces (front ones first: those nearest the target) and measure the survivors.
            var killed = g.OrderBy(u => BaseCombatState.FlatDistance(u.transform.position, s.transform.position)).Take(12).ToList();
            foreach (GroundUnit u in killed) u.Health.TakeDamage(1e9f, null);
            for (int i = 0; i < 600; i++) Step();
            float tB = now;
            var survivors = g.Where(u => u != null && u.IsAlive).ToList();
            int firedB = survivors.Count(u => shots[u].Any(t => t > tA));
            int shotsB = survivors.Sum(u => shots[u].Count(t => t > tA));
            Debug.Log($"[WespeSim] AFTER 12 DEATHS: {survivors.Count} alive, {firedB} fired, {shotsB} shots in {tB - tA:0.0}s = {shotsB / (tB - tA):0.00}/s (theory {survivors.Count / wespe.reloadSeconds:0.00}/s), {Intervals(survivors.Select(u => shots[u]), tA, tB)}; attacks {GroupBaseAttack.ActiveCount}, marching {survivors.Count(u => GroupMovement.FormationOf(u) != null)}, holding {survivors.Count(u => u.HoldsFormationAttack)}");
        }

        [Test]
        public void Diagnostic_FullWespeGroup_VsL1_FlakFireOn()
        {
            BaseController b = NpcBase(Vector3.zero);
            BaseCombatState s = BaseCombatState.For(b);
            List<GroundUnit> g = WespeGroup(new Vector3(0f, 0f, -45f), wespe.groupSize);
            float total = s.RemainingFlakHitPoints;
            Assert.AreEqual(g.Count, GroupBaseAttack.Begin(g, s));
            float firstLanded = -1f, destroyed = -1f;
            double landedDamage = 0;
            foreach (GroundUnit u in g) u.Weapon.FiredAtFlak += (w, f, d) => { if (firstLanded < 0f) firstLanded = now; landedDamage += d; };
            for (int i = 0; i < 6000 && destroyed < 0f; i++)
            {
                Step();
                if (s.ActiveFlaks == 0) destroyed = now;
                if (firstLanded > 0f && now - firstLanded > 120f) break;
            }

            int alive = g.Count(u => u != null && u.IsAlive);
            float window = (destroyed > 0f ? destroyed : now) - firstLanded;
            Debug.Log($"[WespeSim] FIRE ON: base HP {total}, first landed {firstLanded:0.00}s, destroyed {(destroyed > 0f ? (destroyed - firstLanded).ToString("0.00") + "s after first hit" : "NO")}, damage {landedDamage:0} in {window:0.0}s = {landedDamage / Mathf.Max(0.01f, window):0.0} DPS, alive {alive}/{g.Count}, Flak shots {FlakFireControl.Shots}");
        }


        [Test]
        public void Diagnostic_FullWespeGroup_PerSecondTrace()
        {
            FlakFireControl.Enabled = false;
            BaseCombatState s = BaseCombatState.For(NpcBase(Vector3.zero));
            List<GroundUnit> g = WespeGroup(new Vector3(0f, 0f, -45f), wespe.groupSize);
            GroupBaseAttack.LastPlanNoDistance = GroupBaseAttack.LastPlanBlockedGround = 0;
            Assert.AreEqual(g.Count, GroupBaseAttack.Begin(g, s));
            Debug.Log($"[WespeTrace] plan pass {GroupBaseAttack.LastPlanPass}, all-Flak candidates without distance {GroupBaseAttack.LastPlanNoDistance}, blocked by ground {GroupBaseAttack.LastPlanBlockedGround}; flaks at {string.Join(" ", s.Flaks.Select(f => (f.transform.position - s.transform.position).ToString("F2")))}; spacing {GroupFormation.SpacingFor(g).lateral:0.00}x{GroupFormation.SpacingFor(g).depth:0.00}");
            int fired0 = 0;
            for (int i = 0; i < 6000 && fired0 == 0; i++) { Step(); fired0 = shots.Values.Sum(l => l.Count); }
            var sb = new StringBuilder();
            for (int sec = 0; sec < 60 && s.ActiveFlaks > 0; sec++)
            {
                int before = shots.Values.Sum(l => l.Count);
                for (int i = 0; i < 20; i++) Step();
                var alive = g.Where(u => u != null && u.IsAlive).ToList();
                int marching = alive.Count(u => GroupMovement.FormationOf(u) != null);
                int hasTarget = alive.Count(u => u.Weapon.FlakTarget != null);
                int inRange = alive.Count(u => u.Weapon.FlakTarget != null && u.Weapon.InWeaponRange(u.Weapon.FlakTarget));
                int loaded = alive.Count(u => u.Weapon.ReloadRemaining <= 0f);
                int loadedInRangeNotAimed = alive.Count(u => u.Weapon.ReloadRemaining <= 0f && u.Weapon.FlakTarget != null && u.Weapon.InWeaponRange(u.Weapon.FlakTarget) && !u.Turret.IsAimed(wespe.aimToleranceDegrees));
                float maxErr = alive.Count == 0 ? 0f : alive.Max(u => u.Turret.AimErrorDegrees);
                int moving = alive.Count(u => u.Mover != null && u.Mover.IsMoving);
                sb.Append($"\n t+{sec + 1,2}s shots {shots.Values.Sum(l => l.Count) - before,2} | march {marching,2} moving {moving,2} target {hasTarget,2} inRange {inRange,2} loaded {loaded,2} loadedInRangeNotAimed {loadedInRangeNotAimed,2} maxAimErr {maxErr:0.0} | flaks {s.ActiveFlaks} HP {s.RemainingFlakHitPoints:0} attacks {GroupBaseAttack.ActiveCount}");
            }

            Debug.Log("[WespeTrace]" + sb);
        }

        // ------------------------------------------------------------------ asserting verification (2026-12-12)

        /// <summary>
        /// Runs a full Wespe group against a base until every Flak is destroyed. Returns the seconds from the moment the
        /// group stands in its firing position (its march over, every member attacking) to the destruction of the last
        /// Flak; <paramref name="fromFirstHit"/> is the same end measured from the first shell that landed (it includes
        /// the last part of the approach march, which depends on where the group started).
        /// </summary>
        private float DestroyTime(BaseCombatState s, List<GroundUnit> g, out int alive, out double damage, out float fromFirstHit, out float approach)
        {
            float begin = now;
            Assert.AreEqual(g.Count, GroupBaseAttack.Begin(g, s), "whole group ordered");
            float firstLanded = -1f, destroyed = -1f, inPosition = -1f;
            double landed = 0;
            foreach (GroundUnit u in g) u.Weapon.FiredAtFlak += (w, f, d) => { if (firstLanded < 0f) firstLanded = now; landed += d; };
            for (int i = 0; i < 8000 && destroyed < 0f; i++)
            {
                Step();
                if (inPosition < 0f && GroupBaseAttack.ActiveCount > 0 && g.All(u => u == null || !u.IsAlive || (u.HoldsFormationAttack && GroupMovement.FormationOf(u) == null)))
                    inPosition = now;
                if (s.ActiveFlaks == 0) destroyed = now;
                if (firstLanded > 0f && now - firstLanded > 180f) break;
            }

            alive = g.Count(u => u != null && u.IsAlive);
            damage = landed;
            Assert.Greater(firstLanded, 0f, "the group hit the base");
            Assert.Greater(destroyed, 0f, $"base not destroyed within 180 s of the first hit ({landed:0} damage landed, {s.RemainingFlakHitPoints:0} HP left)");
            Assert.Greater(inPosition, 0f, "the group reached its firing position");
            fromFirstHit = destroyed - firstLanded;
            approach = inPosition - begin;
            return destroyed - inPosition;
        }

        private BaseController EnemyBaseAtLevel(int level)
        {
            if (level == 1) return NpcBase(Vector3.zero);
            var spawner = new GameObject("Test Map Spawner");
            spawner.AddComponent<BaseSpawner>();
            created.Add(spawner);
            GameObject root = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(FoundationDir + "Tank Foundation.prefab"));
            root.name = "GeneratedBase_Tank_001";
            root.transform.SetParent(spawner.transform, false);
            root.transform.localScale = Vector3.one * 6.5f;
            BaseController c = root.AddComponent<BaseController>();
            c.InitializeIdentity("BASE_TANK_001", "Tank Base");
            Assert.AreEqual(BaseConstruction.InitResult.Initialised, BaseConstruction.InitialiseBase(c, settings, null, out string e), e);
            Assert.IsTrue(EnemyBaseSetup.MakeEnemyBase(c, BaseController.NpcEnemyOwnerId, new EnemyBaseFlakProfile(FlakHitPoints.ReferenceFlaksPerBase, level), out e), e);
            GroundNavigation.InvalidateObstacles();
            return c;
        }

        [TestCase(1, 20f)]
        [TestCase(2, 25f)]
        [TestCase(3, 30f)]
        [TestCase(4, 35f)]
        public void FullWespeGroup_DestroysTheBase_WithinTheTargetTime_FlakFireOff(int level, float target)
        {
            FlakFireControl.Enabled = false; // the full group stays intact: this measures the HP calibration itself
            BaseCombatState s = BaseCombatState.For(EnemyBaseAtLevel(level));
            Assert.IsTrue(s.Flaks.All(f => f.Level == level && FlakHitPoints.TryGetMaxHitPoints(level, out float hp) && f.MaxHitPoints == hp));
            // From the Flaks' side (+z): the HP calibration itself. The far side is a separate, geometry-limited case
            // (FullWespeGroup_VsL1_ApproachSide_FlakFireOff(-1)).
            List<GroundUnit> g = WespeGroup(new Vector3(0f, 0f, 45f), wespe.groupSize);
            float t = DestroyTime(s, g, out int alive, out double damage, out float fromHit, out float approach);
            Debug.Log($"[WespeSim] L{level} fire OFF: base HP {FlakHitPoints.ReferenceBaseHitPoints(level):0}, destroyed {t:0.00}s after the group stood in its firing position (target {target}; {fromHit:0.00}s after the first shell landed; approach march {approach:0.0}s from 45 away), damage {damage:0}, alive {alive}/{g.Count}");
            // L1 is the user's hard requirement (at most 20 s). L2-L4 use the same HP formula (reference DPS x target time);
            // whole 2,700-damage volleys land 5 s apart, so a level whose Flak HP is not a whole number of volleys
            // (L2 6,750 = 2.5, L4 9,450 = 3.5) needs one more volley per Flak: allowed here up to one reload over and
            // reported (see the log line), never hidden.
            if (level == 1) Assert.LessOrEqual(t, target, "L1: a full Wespe group destroys the base within 20 s");
            else Assert.LessOrEqual(t, target + wespe.reloadSeconds, $"L{level}: within {target} s plus at most one reload (volley quantisation)");
        }

        [TestCase(1f)]
        [TestCase(-1f)]
        public void FullWespeGroup_VsL1_ApproachSide_FlakFireOff(float side)
        {
            // The NPC base's two Flaks stand on its +z side: +1 attacks from that side, -1 from the far side (the -45 start
            // used by the other tests). Both must meet the 20 s requirement.
            FlakFireControl.Enabled = false;
            BaseCombatState s = BaseCombatState.For(NpcBase(Vector3.zero));
            List<GroundUnit> g = WespeGroup(new Vector3(0f, 0f, 45f * side), wespe.groupSize);
            GroupBaseAttack.LastPlanNoDistance = GroupBaseAttack.LastPlanBlockedGround = GroupBaseAttack.LastPlanOffSide = 0;
            float t = DestroyTime(s, g, out int alive, out double damage, out float fromHit, out float approach);
            Debug.Log($"[WespeSim] L1 from {(side > 0 ? "the Flaks' side (+z)" : "the far side (-z)")}: last plan pass {GroupBaseAttack.LastPlanPass}{(GroupBaseAttack.LastPlanFlanked ? " FLANKED" : "")} (all-Flak candidates: no distance {GroupBaseAttack.LastPlanNoDistance}, ground {GroupBaseAttack.LastPlanBlockedGround}, off side {GroupBaseAttack.LastPlanOffSide}), destroyed {t:0.00}s after the firing position ({fromHit:0.00}s after the first hit, approach {approach:0.0}s), alive {alive}/{g.Count}");
            Assert.LessOrEqual(t, 20f, side > 0 ? "L1 within 20 s" : "L1 within 20 s from the far side (flanking round the base)");
        }

        [Test]
        public void FullWespeGroup_VsL1_FlakFireOn_Reported()
        {
            BaseCombatState s = BaseCombatState.For(NpcBase(Vector3.zero));
            List<GroundUnit> g = WespeGroup(new Vector3(0f, 0f, 45f), wespe.groupSize);
            float t = DestroyTime(s, g, out int alive, out double damage, out float fromHit, out float approach);
            Debug.Log($"[WespeSim] L1 fire ON: destroyed {t:0.00}s after the group stood in its firing position ({fromHit:0.00}s after the first shell landed; approach {approach:0.0}s), damage {damage:0}, alive {alive}/{g.Count}, Flak shots {FlakFireControl.Shots}");
            // Reported, not asserted: with the Flaks firing back the group loses pieces, so it is no longer a FULL group
            // (the 20 s requirement is for a full group, asserted with fire off above).
            Assert.Pass($"fire ON: {t:0.00}s from the firing position, {alive}/{g.Count} alive");
        }

        [Test]
        public void FullWespeGroup_EveryPieceFires_AndDeathsNeverDelayTheSurvivors()
        {
            FlakFireControl.Enabled = false;
            BaseCombatState s = BaseCombatState.For(NpcBase(Vector3.zero));
            List<GroundUnit> g = WespeGroup(new Vector3(0f, 0f, -45f), wespe.groupSize);
            Assert.AreEqual(g.Count, GroupBaseAttack.Begin(g, s));

            // To the firing position, then until every piece has fired once.
            float firstShot = -1f, inPosition = -1f;
            for (int i = 0; i < 6000 && inPosition < 0f; i++)
            {
                Step();
                if (firstShot < 0f && shots.Values.Any(l => l.Count > 0)) firstShot = now;
                if (g.All(u => u.HoldsFormationAttack && GroupMovement.FormationOf(u) == null)) inPosition = now;
            }

            Assert.Greater(inPosition, 0f, "firing position reached");
            for (int i = 0; i < 400 && g.Any(u => !shots[u].Any(t => t >= inPosition)); i++) Step();
            Assert.IsTrue(g.All(u => shots[u].Any(t => t >= inPosition)), $"every Wespe fires: {g.Count(u => shots[u].Any(t => t >= inPosition))}/{g.Count}");
            float allFired = now;
            Debug.Log($"[WespeSim] in position {inPosition:0.00}s; all {g.Count} fired by {allFired:0.00}s (first shot of the group {firstShot:0.00}s)");
            Assert.LessOrEqual(allFired - inPosition, wespe.reloadSeconds + Dt, "from the firing position the whole group fires within one reload");

            // Kill 12 pieces (nearest the base first) between two volleys.
            var killed = g.OrderBy(u => BaseCombatState.FlatDistance(u.transform.position, s.transform.position)).Take(12).ToList();
            foreach (GroundUnit u in killed) u.Health.TakeDamage(1e9f, null);
            float tKill = now;
            var survivors = g.Where(u => u != null && u.IsAlive).ToList();
            Assert.AreEqual(g.Count - 12, survivors.Count);
            for (int i = 0; i < 300 && s.ActiveFlaks > 0; i++) Step(); // up to 15 s or until the base falls

            // Each survivor's next shot comes exactly one reload after its previous one (no reset, no added delay).
            int checkedUnits = 0;
            foreach (GroundUnit u in survivors)
            {
                List<float> l = shots[u];
                int next = l.FindIndex(x => x > tKill);
                if (next < 1) continue; // no target left before its next reload
                checkedUnits++;
                Assert.AreEqual(wespe.reloadSeconds, l[next] - l[next - 1], Dt * 1.01f, $"{u.name}: interval across the deaths");
            }

            Debug.Log($"[WespeSim] after 12 deaths: {checkedUnits}/{survivors.Count} survivors fired again, {Intervals(survivors.Select(u => shots[u]), firstShot, now)}");
            Assert.Greater(checkedUnits, survivors.Count / 2, "most survivors fired again across the deaths");
        }

        // ------------------------------------------------------------------ flanking matrix (2026-12-12)

        /// <summary>
        /// One attack scenario: a Wespe group (<paramref name="members"/> of the 27) starts 45 away on the Flaks' side (+1)
        /// or the far side (-1), with Flak return fire on or off. Throughout, records how close any vehicle centre comes to
        /// the base footprint circle (must stay outside: no route through the base) and the closest pair of vehicles.
        /// </summary>
        private string Scenario(float side, bool fireOn, int members, out float fromPosition, out int alive, out float clearOfFootprint, out float worstOverlap)
        {
            FlakFireControl.Enabled = fireOn;
            BaseController b = NpcBase(Vector3.zero);
            BaseCombatState s = BaseCombatState.For(b);
            List<GroundUnit> g = WespeGroup(new Vector3(0f, 0f, 45f * side), wespe.groupSize);
            for (int i = g.Count - 1; i >= members; i--) { g[i].Health.TakeDamage(1e9f, null); g.RemoveAt(i); } // earlier losses
            Step();
            GroundNavigation.Circle foot = GroundNavigation.Obstacles.First(c => c.owner == b && c.footprint);
            float clear = float.MaxValue, pair = 0f; // pair = worst oriented-hull penetration seen (0 = never overlapping)
            float begin = now, firstLanded = -1f, destroyed = -1f, inPosition = -1f;
            Assert.AreEqual(g.Count, GroupBaseAttack.Begin(g, s), "whole group ordered");
            foreach (GroundUnit u in g) u.Weapon.FiredAtFlak += (w, f, d) => { if (firstLanded < 0f) firstLanded = now; };
            GroupMovement.Formation f0 = GroupMovement.FormationOf(g[0]);
            if (f0 != null) Debug.Log($"[WespeRoute] {(side > 0 ? "+z" : "-z")} fire {fireOn} {members}: leader {f0.Leader} route {string.Join(" -> ", f0.Route.Select(p => $"({p.x:0.0},{p.z:0.0})"))}, cruise {f0.CruiseSpeed:0.00}");
            for (int i = 0; i < 8000 && destroyed < 0f; i++)
            {
                Step();
                var live = g.Where(u => u != null && u.IsAlive).ToList();
                for (int a = 0; a < live.Count; a++)
                {
                    Vector3 pa = live[a].transform.position;
                    clear = Mathf.Min(clear, Vector2.Distance(new Vector2(pa.x, pa.z), foot.centre) - foot.radius);
                    for (int c = a + 1; c < live.Count; c++) pair = Mathf.Max(pair, Ironveil.Units.Tests.HullClearanceTests.Overlap(live[a], live[c]));
                }

                if (inPosition < 0f && i % 200 == 0)
                {
                    GroupMovement.Formation fm = live.Select(GroupMovement.FormationOf).FirstOrDefault(x => x != null);
                    Debug.Log($"[WespeRoute] t {now - begin:0} s: " + (fm == null ? "no formation" :
                        $"leader ({fm.Leader.x:0.0},{fm.Leader.z:0.0}) leg {fm.Leg}/{fm.Route.Count} speed {fm.CurrentSpeed:0.00} maxSlotErr {fm.MaxSlotError:0.00} arrived {fm.LeaderArrived} moving {live.Count(u => u.Mover.IsMoving)} | " +
                        string.Join("; ", fm.Members.Select((u, k) => (u, k, e: Vector3.ProjectOnPlane(fm.SlotOf(k) - u.transform.position, Vector3.up).magnitude)).OrderByDescending(x => x.e).Take(3)
                            .Select(x => $"#{x.k} off ({fm.Offsets[x.k].x:0.00},{fm.Offsets[x.k].y:0.00}) err {x.e:0.00} fwdDot {Vector3.Dot(x.u.transform.forward, fm.Heading):0.00} speedCap {x.u.Mover.Speed:0.00}"))));
                }

                if (inPosition < 0f && GroupBaseAttack.ActiveCount > 0 && live.All(u => u.HoldsFormationAttack && GroupMovement.FormationOf(u) == null)) inPosition = now;
                if (s.ActiveFlaks == 0) destroyed = now;
                if (firstLanded > 0f && now - firstLanded > 180f) break;
            }

            alive = g.Count(u => u != null && u.IsAlive);
            Assert.Greater(destroyed, 0f, "base destroyed");
            Assert.Greater(inPosition, 0f, "firing position reached");
            fromPosition = destroyed - inPosition;
            clearOfFootprint = clear;
            worstOverlap = pair;
            string line = $"[WespeFlank] {(side > 0 ? "Flaks' side" : "far side")}, fire {(fireOn ? "ON" : "OFF")}, {members}/27 start: " +
                          $"plan pass {GroupBaseAttack.LastPlanPass}{(GroupBaseAttack.LastPlanFlanked ? " FLANKED" : "")}, destroyed {fromPosition:0.00}s after the firing position, " +
                          $"approach {inPosition - begin:0.0}s, first hit +{firstLanded - begin:0.0}s, survivors {alive}/{members}, Flak shots {FlakFireControl.Shots}, " +
                          $"closest to the base footprint {clear:0.00} (vehicle centre beyond its edge), worst hull overlap {pair:0.000}";
            Debug.Log(line);
            return line;
        }

        [TestCase(1f, false, 27)]
        [TestCase(-1f, false, 27)]
        [TestCase(1f, true, 27)]
        [TestCase(-1f, true, 27)]
        [TestCase(1f, false, 15)]
        [TestCase(-1f, false, 15)]
        [TestCase(1f, true, 15)]
        [TestCase(-1f, true, 15)]
        public void WespeAttack_FlankingMatrix_SideFireAndLosses(float side, bool fireOn, int members)
        {
            string line = Scenario(side, fireOn, members, out float t, out int alive, out float clear, out float pair);
            float r = wespe.footprintRadius;
            Assert.Greater(clear, r, "no vehicle ever enters the base footprint (route goes round it): " + line);
            Assert.LessOrEqual(pair, 0.001f, "vehicle hulls never overlap (collision avoidance kept; HullClearanceTests' oriented-hull test and tolerance): " + line);
            // The 20 s objective is for a FULL group with no return fire (reference DPS 27 x 100 / 5 s). A depleted group or
            // one losing pieces to return fire has proportionally less firepower: measured and reported, not asserted.
            if (!fireOn && members == wespe.groupSize) Assert.LessOrEqual(t, 20f, "full group, L1, within 20 s of the firing position: " + line);
        }
    }
}
