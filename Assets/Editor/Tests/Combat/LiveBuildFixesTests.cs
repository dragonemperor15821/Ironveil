using System.Collections.Generic;
using System.Linq;
using Ironveil.Units.Tests;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Ironveil.Combat.Tests
{
    /// <summary>
    /// Live-build fixes (2026-12-10), edit mode (automated verification only - not live gameplay):
    ///   1. base menu only for the player's own bases (every base type; enemy / neutral never)
    ///   2 + 4. compact, symmetric count-based formations (1..27), no hull overlap, moving and stationary, re-form on loss
    ///   3. Wespe: the troop side of the damage pipeline (real weapon fire -> death -> explosion + ash), and where a
    ///      Wespe group attack actually stands relative to the approved Flak bands (Flak firing itself does not exist)
    ///   5. always-visible group labels ("GROUP n" / "27 WESPE"), live counts
    ///   6. green selection area only under selected groups
    /// </summary>
    public class LiveBuildFixesTests : UnitTestFixture
    {
        private const string WespePath = "Assets/Data/Units/WW2/Artillery/Wespe.asset";
        private const string PanzerIVPath = "Assets/Data/Units/WW2/Multipurpose Tanks/Panzer IV.asset";
        private const float Dt = 0.05f;
        private static readonly string[] BaseTypes = { "Tank", "Air", "Heli", "Naval", "Rail", "Air Naval", "Air Rail", "Heli Naval", "Heli Rail" };

        private UnitDefinition wespe, panzer4;
        private int baseSerial;

        [SetUp]
        public void SetUpFixes()
        {
            wespe = AssetDatabase.LoadAssetAtPath<UnitDefinition>(WespePath);
            panzer4 = AssetDatabase.LoadAssetAtPath<UnitDefinition>(PanzerIVPath);
            Assert.IsNotNull(wespe);
            Assert.IsNotNull(panzer4);
            UnitSelectionController.AutoInput = false;
            GroupMovement.Clear();
            GroupBaseAttack.Clear();
            GroupReform.Clear();
            CombatRemains.Clear();
            TroopGroups.GroupLimitOverride = 20;
        }

        [TearDown]
        public void TearDownFixes()
        {
            GroupMovement.Clear();
            GroupBaseAttack.Clear();
            GroupReform.Clear();
            CombatRemains.Clear();
            UnitSelectionController.AutoInput = true;
            foreach (BaseSpawner s in Object.FindObjectsByType<BaseSpawner>(FindObjectsInactive.Include))
                if (s.gameObject.name == "Test Map Spawner") Object.DestroyImmediate(s.gameObject);
        }

        private GroundUnit Spawn(UnitDefinition d, Vector3 p, string owner = BaseController.PlayerOwnerId, float yaw = 0f)
        {
            GameObject go = Object.Instantiate(d.prefab, p, Quaternion.Euler(0f, yaw, 0f));
            created.Add(go);
            GroundUnit u = go.GetComponent<GroundUnit>();
            u.Initialize(d, owner);
            return u;
        }

        /// <summary><paramref name="n"/> troops of <paramref name="d"/> admitted to groups, loosely scattered round <paramref name="centre"/>.</summary>
        private List<GroundUnit> Troops(UnitDefinition d, int n, Vector3 centre)
        {
            var list = new List<GroundUnit>();
            for (int i = 0; i < n; i++)
            {
                GroundUnit u = Spawn(d, centre + new Vector3((i % 6) * 1.3f - 3f, 0f, -(i / 6) * 1.3f));
                object token = new object();
                Assert.IsTrue(TroopGroups.TryReserve(token, d));
                TroopGroups.Admit(u, token);
                list.Add(u);
            }

            return list;
        }

        private static float Flat(Vector3 a, Vector3 b) { a.y = b.y = 0f; return Vector3.Distance(a, b); }

        private static void Run(float seconds) { for (float t = 0f; t < seconds; t += Dt) UnitSystemDriver.Tick(Dt); }

        private static void RunUntilSettled(IEnumerable<GroundUnit> units, float max)
        {
            var list = units.ToList();
            float calm = 0f;
            for (float t = 0f; t < max && calm < 1f; t += Dt)
            {
                UnitSystemDriver.Tick(Dt);
                bool busy = list.Any(u => u != null && u.IsAlive && (u.Mover.IsMoving || GroupMovement.FormationOf(u) != null));
                calm = busy ? 0f : calm + Dt;
            }
        }

        private BaseController MapBase(string type, Vector3 position, string owner)
        {
            var spawner = new GameObject("Test Map Spawner");
            spawner.AddComponent<BaseSpawner>();
            created.Add(spawner);
            GameObject root = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(FoundationDir + type + " Foundation.prefab"));
            root.name = "GeneratedBase_" + type.Replace(" ", "") + "_001";
            root.transform.SetParent(spawner.transform, false);
            root.transform.position = position;
            root.transform.localScale = Vector3.one * 6.5f;
            BaseController c = root.AddComponent<BaseController>();
            c.InitializeIdentity("BASE_" + type.Replace(" ", "").ToUpperInvariant() + "_" + (++baseSerial).ToString("000"), type + " Base");
            Assert.AreEqual(BaseConstruction.InitResult.Initialised, BaseConstruction.InitialiseBase(c, settings, null, out string e), e);
            if (owner == BaseController.NpcEnemyOwnerId) Assert.AreEqual(NpcEnemyBases.PrepareResult.Converted, NpcEnemyBases.Prepare(c, out e), e);
            else if (owner != BaseController.NeutralOwnerId) c.SetOwner(owner);
            GroundNavigation.InvalidateObstacles();
            return c;
        }

        // ------------------------------------------------------------------ 1. base menu ownership

        [Test]
        public void BaseMenu_OpensOnlyForPlayerOwnedBases_EveryBaseType()
        {
            var host = new GameObject("Menu Test Host");
            created.Add(host);
            BaseHoverController hover = host.AddComponent<BaseHoverController>();
            hover.DebugLogging = false;
            hover.EnsureInitialized();
            BaseMenuController menu = host.AddComponent<BaseMenuController>();
            menu.Initialize(hover);
            menu.HoverActivationDelay = 0f;
            var camGo = new GameObject("Menu Test Camera");
            created.Add(camGo);
            Camera cam = camGo.AddComponent<Camera>();
            cam.pixelRect = new Rect(0, 0, 1600, 900);

            int checkedBases = 0;
            float x = 0f;
            foreach (string type in BaseTypes)
            {
                foreach (string owner in new[] { BaseController.PlayerOwnerId, BaseController.NpcEnemyOwnerId, BaseController.NeutralOwnerId })
                {
                    x += 400f;
                    BaseController b = MapBase(type, new Vector3(x, 0f, 0f), owner);
                    BaseInteractionTarget t = b.GetComponent<BaseInteractionTarget>();
                    if (t == null) { t = b.gameObject.AddComponent<BaseInteractionTarget>(); Assert.IsTrue(t.Bind(b, null)); }
                    camGo.transform.position = b.transform.position + new Vector3(0f, 40f, -40f);
                    camGo.transform.LookAt(b.transform.position);
                    Vector3 screen = cam.WorldToScreenPoint(b.transform.position);
                    hover.ProcessPointer(cam, screen, false);
                    Assert.IsNotNull(hover.CurrentTarget, $"{type}/{owner}: the hover still detects the base (hover itself unchanged)");
                    var sample = new BaseMenuController.PointerSample { valid = true, position = screen };
                    for (int i = 0; i < 6; i++) menu.Tick(0.2f, cam, sample);
                    bool expected = owner == BaseController.PlayerOwnerId;
                    Assert.AreEqual(expected, BaseMenuController.IsMenuAllowed(t), $"{type}/{owner}: ownership rule");
                    Assert.AreEqual(expected, menu.IsMenuVisible, $"{type}/{owner}: menu shown only for the player's own base");
                    // Move off: the next base starts from a closed menu.
                    hover.ProcessPointer(cam, new Vector2(2f, 2f), true);
                    for (int i = 0; i < 12; i++) menu.Tick(0.25f, cam, new BaseMenuController.PointerSample { valid = true, position = new Vector2(2f, 2f) });
                    checkedBases++;
                }
            }

            Assert.AreEqual(27, checkedBases, "9 base types x player / enemy / neutral");
        }

        [Test]
        public void BaseMenu_OpenMenu_ClosesWhenTheBaseStopsBeingThePlayers()
        {
            var host = new GameObject("Menu Test Host");
            created.Add(host);
            BaseHoverController hover = host.AddComponent<BaseHoverController>();
            hover.DebugLogging = false;
            hover.EnsureInitialized();
            BaseMenuController menu = host.AddComponent<BaseMenuController>();
            menu.Initialize(hover);
            menu.HoverActivationDelay = 0f;
            Camera cam = new GameObject("Menu Test Camera").AddComponent<Camera>();
            created.Add(cam.gameObject);
            cam.pixelRect = new Rect(0, 0, 1600, 900);
            BaseController b = MapBase("Tank", new Vector3(500f, 0f, 0f), BaseController.PlayerOwnerId);
            BaseInteractionTarget t = b.GetComponent<BaseInteractionTarget>();
            if (t == null) { t = b.gameObject.AddComponent<BaseInteractionTarget>(); Assert.IsTrue(t.Bind(b, null)); }
            cam.transform.position = b.transform.position + new Vector3(0f, 40f, -40f);
            cam.transform.LookAt(b.transform.position);
            Vector3 screen = cam.WorldToScreenPoint(b.transform.position);
            var sample = new BaseMenuController.PointerSample { valid = true, position = screen };
            hover.ProcessPointer(cam, screen, false);
            for (int i = 0; i < 6; i++) menu.Tick(0.2f, cam, sample);
            Assert.IsTrue(menu.IsMenuVisible, "own base: menu");
            b.SetOwner(BaseController.NpcEnemyOwnerId);
            menu.Tick(0.05f, cam, sample);
            Assert.IsFalse(menu.IsMenuVisible, "no longer the player's: closed at once");
        }

        // ------------------------------------------------------------------ 2 + 4. layouts

        [Test]
        public void Layouts_AreSymmetric_CountBased_AndCompact()
        {
            var expected = new Dictionary<int, int[]>
            {
                { 1, new[] { 1 } }, { 2, new[] { 2 } }, { 3, new[] { 3 } }, { 5, new[] { 2, 1, 2 } },
                { 7, new[] { 2, 3, 2 } }, { 12, new[] { 4, 4, 4 } }, { 27, new[] { 5, 6, 5, 6, 5 } },
            };
            foreach (var kv in expected) CollectionAssert.AreEqual(kv.Value, GroupFormation.RowsFor(kv.Key), $"layout of {kv.Key}");

            var sp = new GroupFormation.Spacing(0.52f, 0.75f);
            for (int n = 1; n <= 40; n++)
            {
                int[] rows = GroupFormation.RowsFor(n);
                Assert.AreEqual(n, rows.Sum(), $"{n}: every vehicle has a slot");
                CollectionAssert.AreEqual(rows, rows.Reverse().ToArray(), $"{n}: front-back symmetric");
                for (int r = 1; r < rows.Length; r++) Assert.LessOrEqual(Mathf.Abs(rows[r] - rows[r - 1]), 1, $"{n}: no ragged rows");
                var offs = Enumerable.Range(0, n).Select(k => GroupFormation.SlotOffset(n, k, sp)).ToList();
                Assert.AreEqual(0f, offs.Average(o => o.x), 1e-4f, $"{n}: centred left-right");
                Assert.AreEqual(0f, offs.Average(o => o.y), 1e-4f, $"{n}: centred front-back");
                foreach (Vector2 o in offs)
                    Assert.IsTrue(offs.Any(m => Vector2.Distance(m, new Vector2(-o.x, o.y)) < 1e-4f), $"{n}: mirror of {o} exists");
                for (int a = 0; a < n; a++)
                    for (int b = a + 1; b < n; b++)
                    {
                        Vector2 d = offs[a] - offs[b];
                        bool apartSideways = Mathf.Abs(d.x) >= sp.lateral - 1e-4f, apartRows = Mathf.Abs(d.y) >= sp.depth - 1e-4f;
                        Assert.IsTrue(apartSideways || apartRows, $"{n}: slots {a},{b} keep a full hull spacing in one direction");
                    }
            }
        }

        [Test]
        public void Spacing_FromMeasuredHulls_TighterThanTheOldPitch_NoHullOverlap()
        {
            List<GroundUnit> w = Troops(wespe, 3, new Vector3(0f, 0f, 0f));
            GroupFormation.Spacing sp = GroupFormation.SpacingFor(w);
            Vector2 hull = w[0].HullSize;
            Debug.Log($"[Spacing] Wespe hull {hull.x:0.000} x {hull.y:0.000}; spacing {sp.lateral:0.000} across, {sp.depth:0.000} rows (old 0.816 both)");
            Assert.Greater(hull.x, 0.2f);
            Assert.Greater(hull.y, 0.4f);
            Assert.AreEqual(hull.x + GroupFormation.LateralClearance, sp.lateral, 1e-4f);
            Assert.AreEqual(hull.y + GroupFormation.DepthClearance, sp.depth, 1e-4f);
            Assert.Less(sp.lateral, 0.816f);
            Assert.Less(sp.depth, 0.816f);
            float oldArea = 7 * 0.816f * 4 * 0.816f; // old 27-block: 7 columns x 4 rows of 0.816
            float newArea = GroupFormation.WidthOf(27, sp) * GroupFormation.RowsFor(27).Length * sp.depth;
            Debug.Log($"[Spacing] 27 Wespe block area {newArea:0.00} vs old {oldArea:0.00}");
            Assert.Less(newArea, oldArea * 0.8f, "a 27 group takes clearly less ground");
        }

        [Test]
        public void Groups_1_2_3_5_7_12_27_MoveAndStand_Symmetric_NoOverlap_SeparateBlocks()
        {
            int[] sizes = { 1, 2, 3, 5, 7, 12, 27 };
            foreach (int n in sizes)
            {
                UnitDefinition d = n == 27 ? wespe : n == 12 ? AssetDatabase.LoadAssetAtPath<UnitDefinition>("Assets/Data/Units/WW2/Tank Destroyers/M18 Hellcat.asset") : panzer4;
                Assert.IsNotNull(d);
                Assert.GreaterOrEqual(TroopGroups.GroupSizeOf(d), n, "one group of this size");
                List<GroundUnit> g = Troops(d, n, new Vector3(0f, 0f, 0f));
                var selection = new GameObject("Sel").AddComponent<UnitSelectionController>();
                created.Add(selection.gameObject);
                foreach (GroundUnit u in g) selection.Select(u, additive: true);
                Vector3 dest = new Vector3(30f, 0f, 20f);
                Assert.IsTrue(selection.CommandMove(dest), $"{n}: ordered");
                float minWhileMoving = float.MaxValue;
                for (float t = 0f; t < 120f; t += Dt)
                {
                    UnitSystemDriver.Tick(Dt);
                    if (g.All(u => !u.Mover.IsMoving && GroupMovement.FormationOf(u) == null)) break;
                    if (t > 6f) minWhileMoving = Mathf.Min(minWhileMoving, MinSpacing(g));
                }

                if (!g.All(u => !u.Mover.IsMoving))
                    foreach (GroundUnit u in g)
                        Debug.Log($"[Stuck {n}] {u.name} grp {TroopGroups.GroupOf(u)?.Number} at {u.transform.position} moving {u.Mover.IsMoving} formation {GroupMovement.FormationOf(u) != null} dest {u.Mover.Destination}");
                Assert.IsTrue(g.All(u => !u.Mover.IsMoving), $"{n}: arrived");
                Vector3 c = g.Aggregate(Vector3.zero, (a, u) => a + u.transform.position) / n;
                Vector3 fwd = g.Aggregate(Vector3.zero, (a, u) => a + u.transform.forward); // the formation's own heading
                fwd.y = 0f;
                fwd.Normalize();
                Vector3 right = new Vector3(fwd.z, 0f, -fwd.x);
                var local = g.Select(u => new Vector2(Vector3.Dot(u.transform.position - c, right), Vector3.Dot(u.transform.position - c, fwd))).ToList();
                foreach (Vector2 o in local)
                    Assert.IsTrue(local.Any(m => Vector2.Distance(m, new Vector2(-o.x, o.y)) < 0.12f), $"{n}: standing layout is mirror-symmetric ({o})");
                GroupFormation.Spacing sp = GroupFormation.SpacingFor(g);
                if (n > 1)
                {
                    Assert.Greater(MinSpacing(g), sp.lateral - 0.13f, $"{n}: at its slots (0.06 arrival tolerance each)");
                    Assert.Greater(MinSpacing(g), g.Max(u => u.HullSize.x) + 0.08f, $"{n}: hulls never touch standing");
                    if (minWhileMoving < float.MaxValue) Assert.Greater(minWhileMoving, g[0].HullSize.x, $"{n}: hulls never overlap side by side while moving");
                }

                Debug.Log($"[Layout] {n}: rows {string.Join("-", GroupFormation.RowsFor(n))}, min spacing standing {(n > 1 ? MinSpacing(g) : 0f):0.000}, moving {minWhileMoving:0.000}");
                foreach (GroundUnit u in g) u.Remove();
                TroopGroups.Clear();
                GroupMovement.Clear();
            }
        }

        [Test]
        public void TwoGroups_MovingTogether_NeverMerge()
        {
            List<GroundUnit> a = Troops(panzer4, 10, new Vector3(0f, 0f, 0f));
            List<GroundUnit> b = Troops(panzer4, 10, new Vector3(0f, 0f, -6f)).ToList();
            Assert.AreNotSame(TroopGroups.GroupOf(a[0]), TroopGroups.GroupOf(b[0]));
            var selection = new GameObject("Sel").AddComponent<UnitSelectionController>();
            created.Add(selection.gameObject);
            selection.SelectGroup(TroopGroups.GroupOf(a[0]));
            selection.SelectGroup(TroopGroups.GroupOf(b[0]), additive: true);
            Assert.IsTrue(selection.CommandMove(new Vector3(0f, 0f, 40f)));
            float closest = float.MaxValue;
            for (float t = 0f; t < 120f; t += Dt)
            {
                UnitSystemDriver.Tick(Dt);
                if (t > 8f) closest = Mathf.Min(closest, a.Min(x => b.Min(y => Flat(x.transform.position, y.transform.position))));
                if (a.Concat(b).All(u => !u.Mover.IsMoving && GroupMovement.FormationOf(u) == null)) break;
            }

            GroupFormation.Spacing sp = GroupFormation.SpacingFor(a);
            float standing = a.Min(x => b.Min(y => Flat(x.transform.position, y.transform.position)));
            Debug.Log($"[Groups] closest between groups while moving {closest:0.00}, standing {standing:0.00}, group gap {GroupFormation.GroupGap(sp):0.00}");
            Assert.GreaterOrEqual(standing, GroupFormation.GroupGap(sp) * 0.9f, "standing blocks keep their gap");
            Assert.Greater(closest, sp.lateral, "never mixed while moving");
        }

        [Test]
        public void IdleGroup_LosingVehicles_ReformsSymmetrically_LabelCountUpdatesAtOnce()
        {
            List<GroundUnit> g = Troops(panzer4, 7, Vector3.zero);
            TroopGroups.Group group = TroopGroups.GroupOf(g[0]);
            var selection = new GameObject("Sel").AddComponent<UnitSelectionController>();
            created.Add(selection.gameObject);
            selection.SelectGroup(group);
            Assert.IsTrue(selection.CommandMove(new Vector3(0f, 0f, 20f)));
            RunUntilSettled(g, 90f);
            selection.Indicator.Rebuild(null);
            Assert.AreEqual("7 PANZER IV", selection.Indicator.Labels.Single().count);

            g[0].Health.TakeDamage(1e9f, null);
            g[3].Health.TakeDamage(1e9f, null);
            selection.Indicator.Rebuild(null);
            Assert.AreEqual("5 PANZER IV", selection.Indicator.Labels.Single().count, "the label counts the loss the same frame");
            var alive = g.Where(u => u != null && u.IsAlive).ToList();
            Assert.AreEqual(5, alive.Count);
            RunUntilSettled(alive, 60f);
            Assert.GreaterOrEqual(GroupReform.Reformed, 1, "re-formed for the new count");
            Vector3 c = alive.Aggregate(Vector3.zero, (a, u) => a + u.transform.position) / alive.Count;
            Vector3 fwd = alive.Aggregate(Vector3.zero, (a, u) => a + u.transform.forward).normalized;
            Vector3 right = new Vector3(fwd.z, 0f, -fwd.x);
            var depthValues = alive.Select(u => Vector3.Dot(u.transform.position - c, fwd)).OrderByDescending(v => v).ToList();
            var depths = new List<int>();
            for (int i = 0; i < depthValues.Count; i++)
                if (i == 0 || depthValues[i - 1] - depthValues[i] > 0.2f) depths.Add(1); else depths[depths.Count - 1]++;
            Debug.Log($"[Reform] depths {string.Join(" ", depthValues.Select(v => v.ToString("0.00")))}");
            CollectionAssert.AreEqual(new[] { 2, 1, 2 }, depths, "five stand as 2-1-2");
            var local = alive.Select(u => new Vector2(Vector3.Dot(u.transform.position - c, right), Vector3.Dot(u.transform.position - c, fwd))).ToList();
            foreach (Vector2 o in local) Assert.IsTrue(local.Any(m => Vector2.Distance(m, new Vector2(-o.x, o.y)) < 0.12f), "symmetric after the loss");

            // A new vehicle joining shows up in the count at once.
            GroundUnit extra = Spawn(panzer4, new Vector3(4f, 0f, 0f));
            object token = new object();
            Assert.IsTrue(TroopGroups.TryReserve(token, panzer4));
            Assert.AreSame(group, TroopGroups.Admit(extra, token));
            selection.Indicator.Rebuild(null);
            Assert.AreEqual("6 PANZER IV", selection.Indicator.Labels.Single().count);
        }

        [Test]
        public void EngagingGroup_LosingVehicles_IsNotReformed_UntilIdleAgain()
        {
            List<GroundUnit> g = Troops(panzer4, 7, Vector3.zero);
            var selection = new GameObject("Sel").AddComponent<UnitSelectionController>();
            created.Add(selection.gameObject);
            selection.SelectGroup(TroopGroups.GroupOf(g[0]));
            Assert.IsTrue(selection.CommandMove(new Vector3(0f, 0f, 20f)));
            RunUntilSettled(g, 90f);
            UnitDefinition maus = AssetDatabase.LoadAssetAtPath<UnitDefinition>("Assets/Data/Units/WW2/Super Heavy Tanks/Panzer VIII Maus.asset");
            Assert.IsNotNull(maus);
            Vector3 c0 = g.Aggregate(Vector3.zero, (a, u) => a + u.transform.position) / g.Count;
            GroundUnit enemy = Spawn(maus, c0 + new Vector3(0f, 0f, 4f), BaseController.NpcEnemyOwnerId, 180f);
            enemy.Weapon.enabled = false;
            for (int i = 0; i < 20 && !g.Any(u => u.Weapon.Target != null); i++) UnitSystemDriver.Tick(Dt);
            Assert.IsTrue(g.Any(u => u.Weapon.Target != null), "the group engages the enemy");

            int reformed0 = GroupReform.Reformed;
            g[1].Health.TakeDamage(1e9f, null);
            g[5].Health.TakeDamage(1e9f, null);
            var alive = g.Where(u => u != null && u.IsAlive).ToList();
            var before = alive.Select(u => u.transform.position).ToList();
            // The enemy is kept alive with the existing repair call (it is the engagement under test, not a kill).
            for (float t = 0f; t < 3f && enemy != null && enemy.IsAlive; t += Dt) { UnitSystemDriver.Tick(Dt); enemy.Health.Repair(1f); }
            Assert.IsTrue(enemy != null && enemy.IsAlive, "still engaging for the whole check");
            Assert.AreEqual(reformed0, GroupReform.Reformed, "never re-formed while engaging");
            for (int i = 0; i < alive.Count; i++) Assert.Less(Flat(alive[i].transform.position, before[i]), 0.02f, "nobody moved while engaging");

            Object.DestroyImmediate(enemy.gameObject); // the engagement ends: idle again, the group closes ranks
            for (int i = 0; i < 4; i++) UnitSystemDriver.Tick(Dt);
            RunUntilSettled(alive, 60f);
            Assert.Greater(GroupReform.Reformed, reformed0, "re-formed once idle");
        }

        private static float MinSpacing(List<GroundUnit> g)
        {
            float best = float.MaxValue;
            for (int i = 0; i < g.Count; i++)
                for (int j = i + 1; j < g.Count; j++)
                    if (g[i] != null && g[j] != null && g[i].IsAlive && g[j].IsAlive) best = Mathf.Min(best, Flat(g[i].transform.position, g[j].transform.position));
            return best;
        }

        [Test]
        public void GroupAttack_UsesTheSymmetricLayout_AndStaysIntact()
        {
            BaseController b = MapBase("Tank", Vector3.zero, BaseController.NpcEnemyOwnerId);
            BaseCombatState s = BaseCombatState.For(b);
            List<GroundUnit> g = Troops(panzer4, 7, new Vector3(0f, 0f, -90f));
            Assert.AreEqual(7, GroupBaseAttack.Begin(g, s));
            GroupMovement.Formation f = GroupMovement.FormationOf(g[0]);
            Assert.IsNotNull(f);
            var depths = f.Offsets.Select(o => Mathf.Round(o.y * 100f)).GroupBy(v => v).OrderByDescending(x => x.Key).Select(x => x.Count()).ToArray();
            CollectionAssert.AreEqual(new[] { 2, 3, 2 }, depths, "seven attack as 2-3-2");
            int alone = 0;
            for (float t = 0f; t < 150f; t += Dt)
            {
                UnitSystemDriver.Tick(Dt);
                foreach (GroundUnit u in g) if (u.Mover.IsMoving && GroupMovement.FormationOf(u) == null) alone++;
            }

            Assert.AreEqual(0, alone, "never individual vehicles");
            Assert.Less(s.RemainingFlakHitPoints, 10_800f, $"firing on the base: alive {g.Count(u => u != null && u.IsAlive)}/7, " +
                $"Flak shots {FlakFireControl.Shots}, troop shots {g.Where(u => u != null).Sum(u => u.Weapon.ShotsFired)}, marching {g.Count(u => u != null && GroupMovement.FormationOf(u) != null)}, " +
                $"attacks {GroupBaseAttack.ActiveCount}, distances to the base centre {string.Join(" ", g.Where(u => u != null).Select(u => BaseCombatState.FlatDistance(u.transform.position, s.transform.position).ToString("0.0")))}");
        }

        // ------------------------------------------------------------------ 3. Wespe: damage pipeline + Flak band position

        [Test]
        public void Wespe_RealWeaponFire_Kills_Explosion_And_Ash_AtItsPosition()
        {
            // The only damage source to troops in the game today is troop fire (Flaks do not fire: no approved spec).
            GroundUnit target = Spawn(wespe, new Vector3(0f, 0f, 0f));
            target.Weapon.enabled = false;
            var shooters = Enumerable.Range(0, 5).Select(i => Spawn(panzer4, new Vector3(-2f + i, 0f, 8f), BaseController.NpcEnemyOwnerId, 180f)).ToList();
            Vector3 at = target.transform.position;
            float hp = target.Health.CurrentHealth;
            int created0 = CombatRemains.Created;
            float tt = 0f;
            for (; tt < 600f && target != null && target.IsAlive; tt += Dt) UnitSystemDriver.Tick(Dt);
            Debug.Log($"[Wespe] {hp} HP destroyed by 5 enemy Panzer IV in {tt:0.0} s of real fire");
            Assert.IsTrue(target == null || !target.IsAlive, "the Wespe dies when its HP reaches zero");
            Assert.AreEqual(created0 + 1, CombatRemains.Created, "ash remains");
            Assert.IsTrue(CombatRemains.TryGetNewest(out CombatRemains.Remains r));
            Assert.AreEqual(at.x, r.position.x, 1e-3f);
            Assert.AreEqual(at.z, r.position.z, 1e-3f);
            Assert.GreaterOrEqual(CombatEffects.Destructions, 1, "explosion");
        }

        [Test]
        public void WespeGroupAttack_StandingPosition_RelativeToTheApprovedFlakBands()
        {
            BaseController b = MapBase("Tank", Vector3.zero, BaseController.NpcEnemyOwnerId);
            BaseCombatState s = BaseCombatState.For(b);
            List<GroundUnit> g = Troops(wespe, 27, new Vector3(0f, 0f, -90f));
            Assert.AreEqual(27, GroupBaseAttack.Begin(g, s));
            RunUntilSettled(g, 200f);
            // The Flak engagement band comes from the FLAK level (FlakLevelRanges, read by BaseFlakDefence: L1 8-10 ...
            // L4 14-16, 3D from the base centre). FlakRangeTable is the older BASE-level table (base L1 = 12-16) used by
            // the Stage 2a crossfire layout; it is not the engagement band (corrected 2026-12-10).
            BaseFlakDefence defence = b.GetComponent<BaseFlakDefence>();
            FlakRangeBand l1 = FlakLevelRanges.GetRangeUnity(1);
            if (defence != null) Assert.AreEqual(l1.Minimum, FlakLevelRanges.GetRangeUnity(defence.FlakLevel).Minimum - 2f * (defence.FlakLevel - 1), 1e-4f);
            Assert.AreEqual(8f, l1.Minimum, 1e-4f, "approved L1 band 8-10");
            Assert.AreEqual(10f, l1.Maximum, 1e-4f);
            Vector3 centre = s.transform.position;
            float nearest = g.Min(u => (u.transform.position - centre).magnitude);
            float farthest = g.Max(u => (u.transform.position - centre).magnitude);
            int insideMin = g.Count(u => (u.transform.position - centre).magnitude < l1.Minimum);
            Debug.Log($"[Wespe band] Wespe range {wespe.WeaponRangeUnityAgainst(UnitDomain.Ground):0.0}; group stands {nearest:0.0}-{farthest:0.0} from the base centre (3D); Flak L1 band {l1}; {insideMin}/27 inside the L1 minimum");
            Assert.Pass($"measured: {insideMin}/27 inside the L1 minimum band");
        }

        // ------------------------------------------------------------------ 5 + 6. labels and selection area

        [Test]
        public void ShortNames_EveryTroopDefinition_HasOne_ShortAndUpperCase()
        {
            string[] guids = AssetDatabase.FindAssets("t:UnitDefinition", new[] { "Assets/Data/Units" });
            Assert.Greater(guids.Length, 30);
            var seen = new HashSet<string>();
            foreach (string guid in guids)
            {
                var d = AssetDatabase.LoadAssetAtPath<UnitDefinition>(AssetDatabase.GUIDToAssetPath(guid));
                Assert.IsTrue(TroopShortNames.HasEntry(d), d.unitId + " has a short name");
                string n = TroopShortNames.Of(d);
                Assert.LessOrEqual(n.Length, 14, d.unitId + ": short");
                Assert.IsTrue(seen.Add(n), n + " is unique");
                Debug.Log($"[ShortName] {d.displayName} -> {n}");
            }

            Assert.AreEqual("GPF", TroopShortNames.Of(AssetDatabase.LoadAssetAtPath<UnitDefinition>("Assets/Data/Units/WW2/Artillery/194mm GPF.asset")));
            Assert.AreEqual("WESPE", TroopShortNames.Of(wespe));
            Assert.AreEqual("PANZER IV", TroopShortNames.Of(panzer4));
        }

        [Test]
        public void Labels_EveryGroup_WithoutSelection_NameAndCount_SelectionAreaOnlyWhenSelected()
        {
            List<GroundUnit> a = Troops(wespe, 27, new Vector3(0f, 0f, 0f));
            List<GroundUnit> b = Troops(panzer4, 4, new Vector3(20f, 0f, 0f));
            TroopGroups.Group ga = TroopGroups.GroupOf(a[0]), gb = TroopGroups.GroupOf(b[0]);
            var selection = new GameObject("Sel").AddComponent<UnitSelectionController>();
            created.Add(selection.gameObject);
            var camGo = new GameObject("Label Camera");
            created.Add(camGo);
            Camera cam = camGo.AddComponent<Camera>();
            cam.pixelRect = new Rect(0, 0, 1600, 900);
            camGo.transform.position = new Vector3(10f, 30f, -25f);
            camGo.transform.LookAt(new Vector3(10f, 0f, 0f));

            selection.Indicator.Rebuild(cam);
            Assert.AreEqual(0, selection.Indicator.VisibleCount, "no selection: no green area");
            var labels = selection.Indicator.Labels.ToList();
            Assert.AreEqual(2, labels.Count, "every group labelled without being selected");
            Label(labels, ga, out var la);
            Assert.AreEqual("WESPE", la.name, "the troop's short name");
            Assert.AreEqual("PLAYER", la.owner, "first line: the owning player's name (2026-12-21)");
            Assert.AreEqual("27 WESPE", la.count);
            Assert.IsTrue(la.shown, "on screen");
            Assert.AreEqual(GroupSelectionIndicator.FriendlyLabel, la.colour, "friendly colour");
            Vector3 ca = a.Aggregate(Vector3.zero, (s, u) => s + u.transform.position) / a.Count;
            Assert.Less(Flat(la.anchor, ca), 0.01f, "above its own formation");
            Assert.Greater(la.anchor.y, ca.y + 0.3f);
            Label(labels, gb, out var lb);
            Assert.AreEqual("PANZER IV", lb.name);
            Assert.AreEqual("4 PANZER IV", lb.count);

            // Select A: green area under A only; select B instead: moves to B; deselect: gone.
            selection.SelectGroup(ga);
            selection.Indicator.Rebuild(cam);
            GroupSelectionIndicator.Entry e = selection.Indicator.Visible.Single();
            Assert.AreSame(ga, e.group);
            foreach (GroundUnit u in a) Assert.IsTrue(Inside(e.outline, u.transform.position), "the area surrounds every member");
            selection.SelectGroup(gb);
            selection.Indicator.Rebuild(cam);
            Assert.AreSame(gb, selection.Indicator.Visible.Single().group, "transferred to the newly selected group");
            selection.ClearSelection();
            selection.Indicator.Rebuild(cam);
            Assert.AreEqual(0, selection.Indicator.VisibleCount, "disappears on deselection");
            Assert.AreEqual(2, selection.Indicator.Labels.Count(), "labels stay");

            // Behind the camera: label hidden, still counted.
            camGo.transform.LookAt(new Vector3(10f, 30f, -60f));
            selection.Indicator.Rebuild(cam);
            Assert.IsTrue(selection.Indicator.Labels.All(l => !l.shown));
        }

        private static void Label(List<GroupSelectionIndicator.Label> labels, TroopGroups.Group g, out GroupSelectionIndicator.Label l)
        {
            l = labels.SingleOrDefault(x => x.group == g);
            Assert.IsNotNull(l);
        }

        private static bool Inside(List<Vector3> poly, Vector3 p)
        {
            bool inside = false;
            for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
            {
                if ((poly[i].z > p.z) != (poly[j].z > p.z) &&
                    p.x < (poly[j].x - poly[i].x) * (p.z - poly[i].z) / (poly[j].z - poly[i].z) + poly[i].x) inside = !inside;
            }

            return inside;
        }
    }
}
