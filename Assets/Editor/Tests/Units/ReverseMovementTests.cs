using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Ironveil.Economy;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Ironveil.Units.Tests
{
    /// <summary>
    /// Reverse ground movement (2026-12-03): the pure rule (<see cref="GroundMover.WantsReverse"/>) and the group
    /// formation's single decision per order.
    /// </summary>
    public class ReverseMovementRuleTests
    {
        [Test]
        public void WantsReverse_ShortAndBehind_Only()
        {
            Vector3 f = Vector3.forward, o = Vector3.zero;
            Assert.IsTrue(GroundMover.WantsReverse(f, o, new Vector3(0f, 0f, -3f)), "straight behind, short");
            Assert.IsTrue(GroundMover.WantsReverse(f, o, Quaternion.Euler(0f, 50f, 0f) * new Vector3(0f, 0f, -3f)), "50 deg off behind");
            Assert.IsFalse(GroundMover.WantsReverse(f, o, Quaternion.Euler(0f, 70f, 0f) * new Vector3(0f, 0f, -3f)), "70 deg off behind: drive forward");
            Assert.IsFalse(GroundMover.WantsReverse(f, o, new Vector3(0f, 0f, 3f)), "ahead");
            Assert.IsFalse(GroundMover.WantsReverse(f, o, new Vector3(3f, 0f, 0f)), "to the side");
            Assert.IsFalse(GroundMover.WantsReverse(f, o, new Vector3(0f, 0f, -(GroundMover.ReverseMaxDistance + 0.1f))), "too far: turn round");
            Assert.IsTrue(GroundMover.WantsReverse(f, o, new Vector3(0f, 0f, -GroundMover.ReverseMaxDistance)), "at the limit");
            Assert.IsFalse(GroundMover.WantsReverse(f, o, new Vector3(0f, 0f, -0.01f)), "no move");
            Assert.IsTrue(GroundMover.WantsReverse(f, o, Quaternion.Euler(0f, 80f, 0f) * new Vector3(0f, 0f, -3f), GroundMover.GroupReverseConeDegrees), "wider group cone");
        }

        private readonly List<GameObject> created = new List<GameObject>();

        [TearDown]
        public void Clean()
        {
            foreach (GameObject g in created) if (g != null) Object.DestroyImmediate(g);
            created.Clear();
        }

        private GroundUnit Spawn(Vector3 p, float yaw)
        {
            UnitDefinition d = AssetDatabase.LoadAssetAtPath<UnitDefinition>("Assets/Data/Units/WW2/Light Tanks/BT-7.asset");
            GameObject go = (GameObject)PrefabUtility.InstantiatePrefab(d.prefab);
            created.Add(go);
            go.transform.SetPositionAndRotation(p, Quaternion.Euler(0f, yaw, 0f));
            GroundUnit u = go.GetComponent<GroundUnit>();
            u.Initialize(d, BaseController.PlayerOwnerId);
            return u;
        }

        [Test]
        public void GroupPlan_BehindAndShort_WholeOrderReverses_KeepsFacingAndSlotLayout()
        {
            var units = new List<GroundUnit>();
            for (int i = 0; i < 5; i++) units.Add(Spawn(new Vector3((i % 3) * 1.0f, 0f, (i / 3) * -1.0f), 0f));
            var plan = new List<GroupFormation.Assignment>();

            GroupFormation.Plan(units, new Vector3(1f, 0f, -4f), plan); // behind the facing, short
            Assert.AreEqual(5, plan.Count);
            Assert.IsTrue(plan.All(a => a.reverse), "one decision for the whole order: all reverse");
            // The block faces straight away from the direction of travel (rear first), i.e. still broadly the old facing.
            Vector3 sel = units.Aggregate(Vector3.zero, (s, u) => s + u.transform.position) / 5f;
            Vector3 away = sel - new Vector3(1f, 0f, -4f);
            float expectedYaw = Mathf.Atan2(away.x, away.z) * Mathf.Rad2Deg;
            Assert.IsTrue(plan.All(a => Mathf.Abs(Mathf.DeltaAngle(a.yaw, expectedYaw)) < 0.5f), "facing opposite to the travel direction");
            Assert.IsTrue(plan.All(a => Mathf.Abs(Mathf.DeltaAngle(a.yaw, 0f)) < GroundMover.ReverseConeDegrees), "within the reverse cone of the old facing");
            Assert.AreEqual(5, plan.Select(a => a.position).Distinct().Count(), "no shared destinations");
            // front row (largest z, i.e. the facing side) is filled first, exactly as in a forward order facing that way
            Vector3 c = plan.Aggregate(Vector3.zero, (s, a) => s + a.position) / 5f;
            Assert.Greater(plan[0].position.z, c.z, "first member stands in the front row (towards the facing)");

            GroupFormation.Plan(units, new Vector3(1f, 0f, 4f), plan); // ahead
            Assert.IsTrue(plan.All(a => !a.reverse), "ahead: forward");
            GroupFormation.Plan(units, new Vector3(1f, 0f, -12f), plan); // behind but far
            Assert.IsTrue(plan.All(a => !a.reverse), "far behind: turn round and drive forward");
            Assert.IsTrue(plan.All(a => Mathf.Abs(Mathf.DeltaAngle(a.yaw, 180f)) < 1f), "and face the way they go");

            // A scattered selection (facing all ways) never reverses as a group.
            for (int i = 0; i < 5; i++) units[i].transform.rotation = Quaternion.Euler(0f, i * 72f, 0f);
            GroupFormation.Plan(units, new Vector3(1f, 0f, -3f), plan);
            Assert.IsTrue(plan.All(a => !a.reverse), "no common facing: forward");
        }
    }

    /// <summary>
    /// Reverse movement in REAL World Explorer play mode, troops produced through the real production/deployment path:
    /// a single unit backs to a short order behind it at its own speed, keeps its facing, and its animator reads a
    /// negative speed (Breda wheels roll backwards); a long order behind still turns round; a whole group selected with
    /// the selection controller reverses together, keeps its facing and its slot layout, at the slowest member's speed.
    /// </summary>
    public class ReverseMovementPlayModeTests
    {
        private const string WorldExplorerPath = "Assets/Scenes/Ironveil - World Explorer.unity";
        private const float TimeoutSeconds = 240f;

        private static IEnumerator Frames(int n)
        {
            int target = Time.frameCount + n + 1;
            float timeout = Time.realtimeSinceStartup + 10f;
            while (Time.frameCount < target)
            {
                if (Time.realtimeSinceStartup > timeout) Assert.Fail("frames did not advance");
                yield return null;
            }
        }

        private static UnitDefinition Load(string path)
        {
            UnitDefinition d = AssetDatabase.LoadAssetAtPath<UnitDefinition>(path);
            Assert.IsNotNull(d, path);
            return d;
        }

        private static float Flat(Vector3 d) { d.y = 0f; return d.magnitude; }

        private static IEnumerator Settle(IEnumerable<GroundUnit> units, string what)
        {
            float start = Time.realtimeSinceStartup;
            // A group order is finished when its formation has completed (a member can stand still in its slot while the
            // formation waits for a straggler).
            while (units.Any(u => u.Mover.IsMoving || GroupMovement.FormationOf(u) != null))
            {
                if (Time.realtimeSinceStartup - start > 60f) Assert.Fail(what + ": did not arrive");
                yield return null;
            }
        }

        /// <summary>Samples the order until it arrives: reversing every moving frame, never faster than its effective speed.</summary>
        private sealed class Track
        {
            public float maxSpeedRatio, sumDistance, sumTime, maxYawChange, minWheelDelta = float.PositiveInfinity, maxSignedSpeed = float.NegativeInfinity;
            public int movingFrames, reversingFrames;
        }

        private static IEnumerator Follow(GroundUnit[] units, Dictionary<GroundUnit, Track> tracks)
        {
            var last = units.ToDictionary(u => u, u => u.transform.position);
            var yaw0 = units.ToDictionary(u => u, u => u.transform.eulerAngles.y);
            var wheel = units.ToDictionary(u => u, u => u.Animator.WheelCount > 0 ? u.Animator.WheelAngle(0) : 0f);
            float start = Time.realtimeSinceStartup;
            yield return null;
            while (units.Any(u => u.Mover.IsMoving))
            {
                if (Time.realtimeSinceStartup - start > 60f) Assert.Fail("reverse order did not arrive");
                float dt = Time.deltaTime;
                foreach (GroundUnit u in units)
                {
                    Track t = tracks[u];
                    float d = Flat(u.transform.position - last[u]);
                    last[u] = u.transform.position;
                    t.maxYawChange = Mathf.Max(t.maxYawChange, Mathf.Abs(Mathf.DeltaAngle(yaw0[u], u.transform.eulerAngles.y)));
                    if (d > 1e-5f && dt > 0f)
                    {
                        t.movingFrames++;
                        if (u.Mover.IsReversing) t.reversingFrames++;
                        t.maxSpeedRatio = Mathf.Max(t.maxSpeedRatio, d / dt / u.Mover.EffectiveSpeed);
                        t.sumDistance += d;
                        t.sumTime += dt;
                        t.maxSignedSpeed = Mathf.Max(t.maxSignedSpeed, u.Animator.SignedSpeed);
                    }

                    if (u.Animator.WheelCount > 0)
                    {
                        float w = u.Animator.WheelAngle(0);
                        t.minWheelDelta = Mathf.Min(t.minWheelDelta, w - wheel[u] == 0f ? t.minWheelDelta : w - wheel[u]);
                        wheel[u] = w;
                    }
                }

                yield return null;
            }
        }

        [UnityTest]
        [Timeout(600000)]
        public IEnumerator Reverse_Individual_And_Group_RealWorldExplorer()
        {
            yield return new EnterPlayMode();
            LogAssert.ignoreFailingMessages = true;
            Scene scene = EditorSceneManager.LoadSceneInPlayMode(WorldExplorerPath, new LoadSceneParameters(LoadSceneMode.Single));
            yield return Ironveil.WorldGeneration.Tests.WorldGenerationTestUtil.WaitForFinalWorld(scene, WorldExplorerPath);
            ExplorerWorldManager world = null;
            float t0 = Time.realtimeSinceStartup;
            while (world == null || !world.IsReady || !PlayerHomeBase.HasHomeBase)
            {
                if (Time.realtimeSinceStartup - t0 > TimeoutSeconds) Assert.Fail("World Explorer did not settle");
                yield return null;
                world = Object.FindAnyObjectByType<ExplorerWorldManager>();
            }

            yield return Frames(30);
            BaseController home = PlayerHomeBase.Current;
            foreach (ResourceType r in new[] { ResourceType.Iron, ResourceType.Aluminium, ResourceType.Fuel, ResourceType.Military, ResourceType.Gold })
                if (ResourceManager.Instance.IsConfigured(r)) ResourceManager.Instance.Ledger.TryAddAboveCapacity(r, 50_000_000, out _);

            UnitDefinition pz = Load("Assets/Data/Units/WW2/Light Tanks/Panzerkampfwagen 35t.asset");
            UnitDefinition bt7 = Load("Assets/Data/Units/WW2/Light Tanks/BT-7.asset");
            UnitDefinition t70 = Load("Assets/Data/Units/WW2/Light Tanks/T-70.asset");
            UnitDefinition tetrarch = Load("Assets/Data/Units/WW2/Light Tanks/Tetrarch.asset");
            UnitDefinition breda = Load("Assets/Data/Units/WW2/Light Troops/Breda 501.asset");
            foreach (UnitDefinition d in new[] { breda, pz, bt7, t70, tetrarch, pz })
                Assert.AreEqual(UnitProductionResult.Started, UnitProductionRules.TryStartOnLine(home, d), d.displayName);
            BaseUnitProduction line = UnitProductionRules.GetQueue(home);
            Time.timeScale = 8f;
            float ps = Time.realtimeSinceStartup;
            while (line.Count > 0 || UnitRegistry.All.Any(u => u != null && (u.State == UnitState.Deploying || u.Mover.IsMoving)))
            {
                if (Time.realtimeSinceStartup - ps > TimeoutSeconds) Assert.Fail("production did not settle");
                if (line.Count > 0 && line.CurrentInProduction) line.Tick(line.CurrentRemainingSeconds);
                yield return null;
            }

            GroundUnit[] mine = UnitRegistry.All.Where(u => u != null && u.OwnerId == BaseController.PlayerOwnerId).ToArray();
            Assert.AreEqual(6, mine.Length);
            foreach (GroundUnit u in mine) u.Weapon.enabled = false; // movement only
            UnitSelectionController selection = UnitSelectionController.Instance;
            Assert.IsNotNull(selection);
            TroopGroups.Group mixed = TroopGroups.Groups.Single(g => g.Kind == null);
            Assert.AreEqual(5, mixed.Count);
            GroundUnit bredaUnit = mine.Single(u => u.Definition == breda);

            // Everyone drives out into open ground, away from the base, in formation (forward order).
            Vector3 centre = mine.Aggregate(Vector3.zero, (a, u) => a + u.transform.position) / mine.Length;
            Vector3 away = centre - home.transform.position;
            away.y = 0f;
            away.Normalize();
            selection.SelectGroup(mixed);
            selection.SelectGroup(TroopGroups.GroupOf(bredaUnit), true);
            Assert.IsTrue(selection.CommandMove(centre + away * 10f));
            Assert.IsTrue(mine.All(u => !u.Mover.IsReversing), "a long order ahead drives forward");
            yield return Settle(mine, "drive out");
            Time.timeScale = 4f;

            // The animator only animates units in view and near the camera (LOD): hold the main camera over the troops.
            Object.FindAnyObjectByType<ExplorerCameraController>().enabled = false;
            Camera cam = Camera.main;
            Vector3 over = mine.Aggregate(Vector3.zero, (a, u) => a + u.transform.position) / mine.Length;
            cam.transform.position = over + Vector3.up * 14f - away * 10f;
            cam.transform.LookAt(over);
            yield return Frames(2);

            // ---------- 1. individual: a short order straight behind, given directly
            Vector3 back = -bredaUnit.transform.forward;
            float yawBefore = bredaUnit.transform.eulerAngles.y;
            Vector3 target = bredaUnit.transform.position + back * 3f;
            Assert.IsTrue(bredaUnit.CommandMove(target));
            Assert.IsTrue(bredaUnit.Mover.IsReversing, "short order behind: reverse");
            var tracks = mine.ToDictionary(u => u, u => new Track());
            yield return Follow(new[] { bredaUnit }, tracks);
            Track tb = tracks[bredaUnit];
            Debug.Log($"[Reverse] Breda single: frames {tb.movingFrames} reversing {tb.reversingFrames}, max speed x{tb.maxSpeedRatio:0.000}, mean {tb.sumDistance / tb.sumTime:0.000} (effective {bredaUnit.Mover.EffectiveSpeed}), max yaw change {tb.maxYawChange:0.0}, wheel delta min {tb.minWheelDelta:0.0}, animator speed max {tb.maxSignedSpeed:0.000}");
            Assert.Greater(tb.movingFrames, 10);
            Assert.AreEqual(tb.movingFrames, tb.reversingFrames, "reversing on every moving frame");
            Assert.LessOrEqual(tb.maxSpeedRatio, 1.02f, "never faster than its own speed");
            Assert.Greater(tb.sumDistance / tb.sumTime, bredaUnit.Mover.Speed * 0.8f, "backs at its own movement speed");
            Assert.Less(tb.maxYawChange, 5f, "keeps its facing (no 180 deg turn)");
            Assert.Less(Flat(bredaUnit.transform.position - target), 0.15f, "arrived");
            Assert.Less(Mathf.Abs(Mathf.DeltaAngle(yawBefore, bredaUnit.transform.eulerAngles.y)), 5f);
            Assert.Less(tb.maxSignedSpeed, 0f, "animator reads a negative (reverse) speed throughout");
            Assert.Less(tb.minWheelDelta, 0f, "Breda wheels roll backwards");

            // ---------- 2. through the selection controller: clicking one troop selects its whole group, which reverses
            GroundUnit bt = mixed.Members.Single(u => u.Definition == bt7);
            selection.Select(bt);
            Assert.AreEqual(mixed.Count, selection.Selected.Count, "selecting a troop selects its group");
            // The order goes to the GROUP: aim 2.5 straight behind its centre, so every member backs straight up.
            Vector3 gc = mixed.Members.Aggregate(Vector3.zero, (a, u) => a + u.transform.position) / mixed.Count;
            Vector3 gf = mixed.Members.Aggregate(Vector3.zero, (a, u) => a + u.transform.forward);
            gf.y = 0f;
            gf.Normalize();
            Vector3 btTarget = gc - gf * 2.5f;
            Assert.IsTrue(selection.CommandMove(btTarget));
            Assert.IsTrue(bt.Mover.IsReversing, "right-click order, behind and short: reverse");
            tracks[bt] = new Track();
            yield return Follow(new[] { bt }, tracks);
            yield return Settle(mixed.Members, "group reverse");
            Assert.AreEqual(tracks[bt].movingFrames, tracks[bt].reversingFrames);
            Assert.Less(tracks[bt].maxYawChange, 5f);
            Assert.Less(tracks[bt].maxSignedSpeed, 0f, "tracked animator reads reverse speed");
            Assert.LessOrEqual(tracks[bt].maxSpeedRatio, 1.02f);

            // Re-form the group facing one way (forward order) before the group checks.
            selection.SelectGroup(mixed);
            Vector3 mc = mixed.Members.Aggregate(Vector3.zero, (a, u) => a + u.transform.position) / mixed.Count;
            Assert.IsTrue(selection.CommandMove(mc + away * 4f));
            yield return Settle(mixed.Members, "re-form");

            // ---------- 3. group: a short order behind the group -> the whole group reverses and keeps its layout
            GroundUnit[] members = mixed.Members.ToArray();
            Vector3 f = members.Aggregate(Vector3.zero, (a, u) => a + u.transform.forward);
            f.y = 0f;
            f.Normalize();
            Vector3 c0 = members.Aggregate(Vector3.zero, (a, u) => a + u.transform.position) / members.Length;
            var offsets = members.ToDictionary(u => u, u => u.transform.position - c0);
            var yaws = members.ToDictionary(u => u, u => u.transform.eulerAngles.y);
            Assert.IsTrue(selection.CommandMove(c0 - f * 4f));
            Assert.IsTrue(members.All(u => u.Mover.IsReversing), "every member reverses");
            float limit = members.Min(u => u.Mover.Speed);
            Assert.IsTrue(members.All(u => Mathf.Approximately(u.Mover.EffectiveSpeed, limit)), "all at the slowest member's speed");
            foreach (GroundUnit u in members) tracks[u] = new Track();
            yield return Follow(members, tracks);
            Vector3 c1 = members.Aggregate(Vector3.zero, (a, u) => a + u.transform.position) / members.Length;
            foreach (GroundUnit u in members)
            {
                Track t = tracks[u];
                Debug.Log($"[Reverse] group {u.Definition.displayName}: reversing {t.reversingFrames}/{t.movingFrames}, max speed x{t.maxSpeedRatio:0.000} of {u.Mover.EffectiveSpeed}, yaw change {t.maxYawChange:0.0}, slot error {Flat((u.transform.position - c1) - offsets[u]):0.000}");
                Assert.AreEqual(t.movingFrames, t.reversingFrames, u.Definition.displayName + " reversed throughout");
                Assert.LessOrEqual(t.maxSpeedRatio, 1.02f, "never above the group speed");
                Assert.Less(Mathf.Abs(Mathf.DeltaAngle(yaws[u], u.transform.eulerAngles.y)), 5f, "keeps facing");
                Assert.Less(Flat((u.transform.position - c1) - offsets[u]), 0.3f, u.Definition.displayName + " keeps its place in the formation");
                Assert.Less(t.maxSignedSpeed, 0f);
            }

            Assert.AreEqual(4f, Vector3.Dot(c0 - c1, f), 0.3f, "the formation moved 4 back");
            Assert.AreEqual(5, members.Select(u => u.transform.position).Distinct().Count());

            // ---------- 4. a long order behind: turn round and drive forward (no long reversing)
            Assert.IsTrue(selection.CommandMove(c1 - f * 12f));
            Assert.IsTrue(members.All(u => !u.Mover.IsReversing), "long order behind: forward");
            yield return Settle(members, "long order");
            Vector3 f2 = members.Aggregate(Vector3.zero, (a, u) => a + u.transform.forward);
            f2.y = 0f;
            Assert.Less(Vector3.Dot(f2.normalized, f), -0.9f, "turned round to face the way they went");
            Time.timeScale = 1f;
        }
    }
}
