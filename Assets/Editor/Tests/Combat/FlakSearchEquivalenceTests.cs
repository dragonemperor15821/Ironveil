using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Ironveil.Units.Tests;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools.Constraints;
using Is = UnityEngine.TestTools.Constraints.Is;
using Object = UnityEngine.Object;

namespace Ironveil.Combat.Tests
{
    /// <summary>
    /// Phase 2D (2026-12-16): group members skip Flak searches that cannot find anything. The choice must stay exactly the
    /// one of the original search (<see cref="ReferenceFlakSearch"/>), and whole attacks must replay identically with and
    /// without anything remembered.
    /// </summary>
    public class FlakSearchEquivalenceTests : UnitTestFixture
    {
        private const float Dt = 0.05f;
        private static readonly FieldInfo ClearBase = Field("clearBase"), OwnsBase = Field("ownsBase"), ScanTimer = Field("scanTimer");
        private static FieldInfo Field(string n) => typeof(UnitWeapon).GetField(n, BindingFlags.NonPublic | BindingFlags.Instance);

        [SetUp]
        public void SetUpSearch()
        {
            Assert.IsNotNull(ClearBase); Assert.IsNotNull(OwnsBase); Assert.IsNotNull(ScanTimer);
            UnitSelectionController.AutoInput = false;
            Clean();
        }

        [TearDown]
        public void TearDownSearch()
        {
            Clean();
            UnitSelectionController.AutoInput = true;
            RemoveSpawners();
        }

        // ------------------------------------------------------------------ helpers

        private static void Clean()
        {
            GroupBaseAttack.Clear(); GroupMovement.Clear(); CombatProjectiles.Clear(); CombatRemains.Clear();
            FlakFireControl.Clear(); GroupReform.Clear(); // the Flaks' staggered scans start the same way in every replay
        }

        private static void RemoveSpawners()
        {
            foreach (BaseSpawner s in Object.FindObjectsByType<BaseSpawner>(FindObjectsInactive.Include))
                if (s.gameObject.name == "Test Map Spawner") Object.DestroyImmediate(s.gameObject);
        }

        private BaseController Npc(Vector3 at, int flaks, int number = 1)
        {
            var spawner = new GameObject("Test Map Spawner");
            spawner.AddComponent<BaseSpawner>();
            created.Add(spawner);
            GameObject root = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(FoundationDir + "Tank Foundation.prefab"));
            root.name = "GeneratedBase_Tank_00" + number;
            root.transform.SetParent(spawner.transform, false);
            root.transform.position = at;
            root.transform.localScale = Vector3.one * 6.5f;
            BaseController c = root.AddComponent<BaseController>();
            c.InitializeIdentity("BASE_TANK_00" + number, "Tank Base " + number);
            Assert.AreEqual(BaseConstruction.InitResult.Initialised, BaseConstruction.InitialiseBase(c, settings, null, out string e), e);
            Assert.AreEqual(NpcEnemyBases.PrepareResult.Converted, NpcEnemyBases.Prepare(c, out e), e);
            Assert.IsTrue(EnemyBaseSetup.ApplyFlakComplement(c, new EnemyBaseFlakProfile(flaks, 1), out e), e);
            GroundNavigation.InvalidateObstacles();
            return c;
        }

        private GroundUnit Troop(string asset, Vector3 p)
        {
            UnitDefinition d = AssetDatabase.FindAssets("t:UnitDefinition").Select(AssetDatabase.GUIDToAssetPath)
                .Where(x => x.EndsWith("/" + asset + ".asset")).Select(AssetDatabase.LoadAssetAtPath<UnitDefinition>).First();
            GameObject go = Object.Instantiate(d.prefab, p, Quaternion.identity);
            created.Add(go);
            GroundUnit u = go.GetComponent<GroundUnit>();
            u.Initialize(d, BaseController.PlayerOwnerId);
            return u;
        }

        private BuildingDefinition FlakDefinition => settings.BuildingCatalog.Get(BuildingType.Flak);

        /// <summary>One call of the game's search, compared with the original one from the same state.</summary>
        private static bool SameAsReference(GroundUnit u, FlakHealth focus, out bool changed)
        {
            FlakHealth expected = ReferenceFlakSearch.Choose(u, focus, out changed);
            GroundUnit targetBefore = u.Weapon.Target;
            u.Weapon.PreferFlakInRange(focus);
            return ReferenceEquals(expected, u.Weapon.FlakTarget) && ReferenceEquals(u.Weapon.Target, changed ? null : targetBefore);
        }

        // ------------------------------------------------------------------ 1. same decision

        /// <summary>
        /// 27 troops of three ranges against 28 Flaks: small steps, jumps and positions exactly on a Flak's range limit, while
        /// Flaks are destroyed, removed, built and upgraded and the base changes hands.
        /// </summary>
        [Test]
        public void Choice_IsTheOriginalOne_WhileTheBaseKeepsChanging([Values(11, 12, 13)] int seed)
        {
            var rng = new System.Random(seed);
            float R(float a, float b) => a + (float)rng.NextDouble() * (b - a);
            Vector3 at = new Vector3(R(-900f, 900f), 0f, R(-900f, 900f));
            BaseController c = Npc(at, 28);
            BaseCombatState s = BaseCombatState.For(c);
            BaseFlakDefence def = BaseConstruction.GetDefence(c);
            var units = new List<GroundUnit>();
            foreach (string n in new[] { "Wespe", "Panzer IV", "M3 Lee" })
                for (int i = 0; i < 9; i++) units.Add(Troop(n, at + new Vector3(60f + i, 0f, 0f)));
            int checks = 0, different = 0, changes = 0, remembered = 0;
            string first = null;
            for (int round = 0; round < 4000; round++)
            {
                double ev = rng.NextDouble();
                if (ev < 0.03)
                {
                    List<FlakHealth> live = s.Flaks.Where(f => f.CanBeAttacked).ToList();
                    if (live.Count > 3) { FlakHealth f = live[rng.Next(live.Count)]; f.TakeDamage(f.CurrentHitPoints, null); }
                }
                else if (ev < 0.04) def.Demolish(s.Flaks[rng.Next(s.Flaks.Count)].SlotId);
                else if (ev < 0.05 && def.FreeCount > 0) def.Construct(FlakDefinition, def.FlakLevel);
                else if (ev < 0.055) def.ReplaceAllFlaks(FlakDefinition, def.FlakLevel % 4 + 1, out _, out _);
                else if (ev < 0.06) c.SetOwner(c.OwnerId == BaseController.NpcEnemyOwnerId ? BaseController.PlayerOwnerId : BaseController.NpcEnemyOwnerId);
                foreach (GroundUnit u in units) if (u.Weapon.ForcedBase == null) u.Weapon.SetForcedBase(s); // refused while the base is the player's
                IReadOnlyList<FlakHealth> all = s.Flaks;
                FlakHealth focus = rng.Next(4) == 0 ? null : all[rng.Next(all.Count)];
                foreach (GroundUnit u in units)
                {
                    int kind = rng.Next(10);
                    float a = R(0f, 6.2832f);
                    Vector3 dir = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)), p;
                    if (kind < 6) p = u.transform.position + dir * R(0f, 0.2f);
                    else if (kind == 6) p = at + dir * R(0f, 45f);
                    else
                    {
                        Vector3 q = all[rng.Next(all.Count)].transform.position;
                        p = new Vector3(q.x, 0f, q.z) + dir * (u.Weapon.FlakWeaponRange + R(-1f, 1f) * (kind == 7 ? 0f : kind == 8 ? 1e-4f : 0.02f));
                    }

                    u.transform.position = p;
                    if (ReferenceEquals(ClearBase.GetValue(u.Weapon), s)) remembered++;
                    checks++;
                    if (!SameAsReference(u, focus, out bool changed)) { different++; first ??= $"round {round}, {u.Definition.name} at {p}"; }
                    if (changed) changes++;
                    if (rng.Next(3) == 0) u.Weapon.Tick(Dt);
                }
            }

            Debug.Log($"[FlakSearch] seed {seed}: {checks} choices, {different} different, {changes} assigned a target, {remembered} with a remembered clearance");
            Assert.AreEqual(0, different, "first difference: " + first);
            Assert.Greater(changes, 1000);
            Assert.Greater(remembered, 1000);
        }

        /// <summary>A Flak built within range of a troop that had stopped searching is engaged at once.</summary>
        [Test]
        public void NewFlak_InsideTheClearedArea_IsEngagedAtOnce()
        {
            BaseController c = Npc(Vector3.zero, 2);
            BaseCombatState s = BaseCombatState.For(c);
            BaseFlakDefence def = BaseConstruction.GetDefence(c);
            int tried = 0;
            foreach (FlakDefensiveLayout.Position pos in def.Layout.InConstructionOrder())
            {
                BuildingSlot slot = def.GetSlot(pos.slotId);
                if (slot.IsOccupied) continue;
                GroundUnit u = Troop("Wespe", new Vector3(200f, 0f, 0f));
                float range = u.Weapon.FlakWeaponRange;
                // a point in range of the free position, out of range of every constructed Flak
                bool ok = false;
                for (int k = 0; k < 72 && !ok; k++)
                {
                    u.transform.position = slot.transform.position + Quaternion.Euler(0f, k * 5f, 0f) * Vector3.forward * (range - 0.4f);
                    ok = s.Flaks.All(f => BaseCombatState.FlatDistance(f.transform.position, u.transform.position) > range + 0.3f);
                }

                if (!ok) continue;
                Assert.IsTrue(u.Weapon.SetForcedBase(s));
                u.Weapon.PreferFlakInRange(null);
                Assert.AreSame(s, ClearBase.GetValue(u.Weapon), "nothing in range: remembered");
                Assert.IsNotNull(def.Construct(FlakDefinition, def.FlakLevel, pos.slotId));
                Assert.IsTrue(SameAsReference(u, null, out bool changed));
                Assert.IsTrue(changed);
                Assert.AreSame(slot.Occupant.gameObject, u.Weapon.FlakTarget.gameObject);
                def.Demolish(pos.slotId);
                tried++;
            }

            Assert.Greater(tried, 0, "no suitable free position");
        }

        /// <summary>A new order on another base drops everything remembered about the first one.</summary>
        [Test]
        public void NewOrder_OnAnotherBase_SearchesThatBase()
        {
            BaseCombatState far = BaseCombatState.For(Npc(Vector3.zero, 2)), near = BaseCombatState.For(Npc(new Vector3(200f, 0f, 0f), 2, 2));
            GroundUnit u = Troop("Wespe", near.Flaks[1].transform.position + new Vector3(3f, 0f, 0f));
            Assert.IsTrue(u.Weapon.SetForcedBase(far));
            u.Weapon.PreferFlakInRange(far.Flaks[0]);
            Assert.AreSame(far, ClearBase.GetValue(u.Weapon));
            Assert.IsTrue(u.Weapon.SetForcedBase(near));
            Assert.IsTrue(SameAsReference(u, near.Flaks[1], out bool changed));
            Assert.IsTrue(changed);
            Assert.AreSame(near.Flaks[1], u.Weapon.FlakTarget);
        }

        [Test]
        public void HasAttackableFlak_FollowsDestruction()
        {
            BaseCombatState s = BaseCombatState.For(Npc(Vector3.zero, 3));
            for (int left = 3; left > 0; left--)
            {
                Assert.IsTrue(s.HasAttackableFlak);
                Assert.IsNotNull(s.NearestAttackableFlak(Vector3.zero));
                FlakHealth f = s.Flaks.First(x => x.CanBeAttacked);
                f.TakeDamage(f.CurrentHitPoints, null);
            }

            Assert.IsFalse(s.HasAttackableFlak);
            Assert.IsNull(s.NearestAttackableFlak(Vector3.zero));
        }

        [Test]
        public void Search_AllocatesNothing_InAndOutOfRange()
        {
            BaseCombatState s = BaseCombatState.For(Npc(Vector3.zero, 28));
            GroundUnit u = Troop("Wespe", new Vector3(-60f, 0f, 0f));
            Assert.IsTrue(u.Weapon.SetForcedBase(s));
            FlakHealth focus = s.Flaks[0];
            Vector3 inRange = focus.transform.position + new Vector3(2f, 0f, 0f);
            Transform t = u.transform;
            u.Weapon.PreferFlakInRange(focus);
            Assert.That(() =>
            {
                for (int i = 0; i < 200; i++)
                {
                    t.position = i % 2 == 0 ? inRange : new Vector3(-60f - i * 0.1f, 0f, 0f);
                    u.Weapon.PreferFlakInRange(i % 3 == 0 ? focus : null);
                    if (!s.HasAttackableFlak) return;
                }
            }, Is.Not.AllocatingGCMemory());
        }

        // ------------------------------------------------------------------ 2. whole attacks

        /// <summary>
        /// Whole group attacks, step by step: position, heading, target, shots, reload, HP and formation of every vehicle and
        /// the HP of every Flak are the same with the remembered state and with a full search on every step. No shot ever
        /// leaves for a destroyed Flak, and a destroyed target is dropped on the next step.
        /// </summary>
        [Test, Timeout(900000)]
        public void WholeAttack_ReplaysIdentically_WithAndWithoutRememberedState(
            [Values("2 Flaks", "28 Flaks", "28 weak Flaks", "2 groups", "2 bases")] string scenario)
        {
            List<string> full = Attack(scenario, true, out _, out _);
            List<string> kept = Attack(scenario, false, out int destroyed, out int rememberedSteps);
            Debug.Log($"[FlakReplay] {scenario}: {kept.Count} steps, end {kept[kept.Count - 1]}, {rememberedSteps} vehicle steps without a search");
            for (int i = 0; i < Mathf.Min(full.Count, kept.Count); i++) Assert.AreEqual(full[i], kept[i], "step " + i);
            Assert.AreEqual(full.Count, kept.Count);
            Assert.Greater(rememberedSteps, 1000, "the march needs no searches");
            if (scenario != "28 Flaks") Assert.Greater(destroyed, 0);
        }

        private List<string> Attack(string scenario, bool forget, out int destroyed, out int rememberedSteps)
        {
            Clean();
            foreach (GroundUnit o in created.OfType<GameObject>().Where(x => x != null).Select(x => x.GetComponent<GroundUnit>()).Where(x => x != null).ToList())
            {
                UnitRegistry.Unregister(o);
                Object.DestroyImmediate(o.gameObject);
            }

            RemoveSpawners();
            bool weak = scenario == "28 weak Flaks" || scenario == "2 groups";
            var bases = new List<BaseCombatState> { BaseCombatState.For(Npc(Vector3.zero, scenario.StartsWith("2 ") && scenario != "2 groups" ? 2 : 28)) };
            if (scenario == "2 bases") bases.Add(BaseCombatState.For(Npc(new Vector3(0f, 0f, 200f), 2, 2)));
            List<FlakHealth> flaks = bases.SelectMany(b => b.Flaks).ToList();
            if (weak) foreach (FlakHealth f in flaks) f.TakeDamage(f.CurrentHitPoints - 1000f, null);

            var units = new List<GroundUnit>();
            int groups = scenario == "2 groups" || scenario == "2 bases" ? 2 : 1;
            int wrongShots = 0;
            for (int g = 0; g < groups; g++)
            {
                BaseCombatState target = bases[g % bases.Count];
                var block = new List<GroundUnit>();
                Vector3 start = target.transform.position + (scenario == "2 groups" && g == 1 ? new Vector3(0f, 0f, 45f) : new Vector3(-45f, 0f, 0f));
                for (int i = 0; i < 27; i++)
                {
                    GroundUnit u = Troop("Wespe", start + new Vector3(-(i / 9) * 1.6f, 0f, (i % 9 - 4) * 1.6f));
                    ScanTimer.SetValue(u.Weapon, (units.Count * 37 % 100) / 400f); // normally from the unit's serial, which differs between replays
                    u.Weapon.ShotLaunched += (w, shot) => { if (w.FlakTarget == null || !w.FlakTarget.CanBeAttacked) wrongShots++; };
                    block.Add(u);
                    units.Add(u);
                }

                Assert.AreEqual(27, GroupBaseAttack.Begin(block, target), string.Join(" ", GroupBaseAttack.LastFailures.Select(f => f.reason)));
            }

            var log = new List<string>();
            var deadTargets = new Dictionary<GroundUnit, FlakHealth>();
            rememberedSteps = 0;
            for (float t = 0f; t < 170f && bases.Any(b => b.IsDefended) && units.Any(u => u != null && u.IsAlive); t += Dt)
            {
                foreach (GroundUnit u in units)
                {
                    if (u == null) continue;
                    if (forget) { ClearBase.SetValue(u.Weapon, null); OwnsBase.SetValue(u.Weapon, null); }
                    else if (ClearBase.GetValue(u.Weapon) != null) rememberedSteps++;
                }

                UnitSystemDriver.Tick(Dt);
                ulong h = 1469598103934665603UL;
                void M(int v) { h ^= unchecked((uint)v); h *= 1099511628211UL; }
                void MF(float f) => M(System.BitConverter.SingleToInt32Bits(f));
                foreach (GroundUnit u in units)
                {
                    if (u == null || !u.IsAlive) { M(-7); continue; }
                    Vector3 p = u.transform.position;
                    Quaternion q = u.transform.rotation;
                    MF(p.x); MF(p.y); MF(p.z); MF(q.x); MF(q.y); MF(q.z); MF(q.w);
                    FlakHealth ft = u.Weapon.FlakTarget;
                    M(ft == null ? -1 : flaks.IndexOf(ft));
                    M(u.Weapon.ShotsFired); MF(u.Weapon.ReloadRemaining); MF(u.Turret.LocalYaw); MF(u.Health.CurrentHealth);
                    M(u.Weapon.ForcedBase == null ? 0 : 1); M(GroupMovement.FormationOf(u) == null ? 0 : 1);
                    // destroyed in this step (projectiles land after the weapons ran): gone by the next one
                    bool dead = ft != null && !ft.CanBeAttacked;
                    if (dead && deadTargets.TryGetValue(u, out FlakHealth before)) Assert.AreNotSame(before, ft, "still aiming at a destroyed Flak");
                    if (dead) deadTargets[u] = ft; else deadTargets.Remove(u);
                }

                foreach (FlakHealth f in flaks) MF(f.CurrentHitPoints);
                log.Add(h.ToString("x16") + $" destroyed {flaks.Count(f => f.IsDestroyed)}, alive {units.Count(u => u != null && u.IsAlive)}, shots {units.Where(u => u != null).Sum(u => u.Weapon.ShotsFired)}");
            }

            Assert.AreEqual(0, wrongShots, "shots launched without an attackable Flak");
            destroyed = flaks.Count(f => f.IsDestroyed);
            return log;
        }
    }
}
