using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Ironveil.Combat.Tests
{
    /// <summary>
    /// Flak benchmarks on the REAL generated world (World Explorer: real terrain, real NPC map bases, real building and
    /// terrain line of sight) with the PRODUCTION Flak firing system and the approved FlakWeaponSpec. Automated, not
    /// live play: the simulation is stepped at 0.02 s by the test (UnitSystemDriver.AutoTick off) so it runs quickly.
    /// One base fires at a time (BaseFilterForTests) so each benchmark is measured without neighbour crossfire.
    /// Results are logged as [FlakBench] JSON lines; there is no pass mark on the percentages (they are reported).
    /// Explicit: long; run by name.
    /// </summary>
    [Explicit("benchmark: run by name")]
    public class FlakBenchmarkPlayModeTests
    {
        private const string ScenePath = "Assets/Scenes/Ironveil - World Explorer.unity";
        private const float Dt = 0.02f;
        private const string Pz35t = "Assets/Data/Units/WW2/Light Tanks/Panzerkampfwagen 35t.asset";
        private const string PanzerIV = "Assets/Data/Units/WW2/Multipurpose Tanks/Panzer IV.asset";
        private const string KingTiger = "Assets/Data/Units/WW2/Heavy Tanks/King Tiger.asset";
        private const string Wespe = "Assets/Data/Units/WW2/Artillery/Wespe.asset";

        private readonly List<GameObject> spawned = new List<GameObject>();

        private struct Bench { public string name, unit; public int count, flaks, level; public Bench(string n, string u, int c, int f, int l) { name = n; unit = u; count = c; flaks = f; level = l; } }

        [UnityTest, Timeout(7200000)]
        public IEnumerator Benchmarks_RealTerrain_MultipleBasesAndDirections()
        {
            yield return new EnterPlayMode();
            LogAssert.ignoreFailingMessages = true;
            Scene scene = EditorSceneManager.LoadSceneInPlayMode(ScenePath, new LoadSceneParameters(LoadSceneMode.Single));
            yield return Ironveil.WorldGeneration.Tests.WorldGenerationTestUtil.WaitForFinalWorld(scene, ScenePath);
            BaseController home = null;
            int stable = 0;
            float start = Time.realtimeSinceStartup;
            while (stable < 30)
            {
                yield return null;
                if (Time.realtimeSinceStartup - start > 240f) Assert.Fail("World Explorer did not settle");
                home = Object.FindObjectsByType<BaseController>(FindObjectsInactive.Exclude).FirstOrDefault(c => c.IsHomeBase);
                BaseFlakDefence d = home != null ? BaseConstruction.GetDefence(home) : null;
                stable = d != null && d.InitialStateApplied ? stable + 1 : 0;
            }

            UnitSystemDriver.AutoTick = false;
            UnitSelectionController.AutoInput = false;
            TroopGroups.GroupLimitOverride = 200;
            try
            {
                // Tank map bases spread over the world (deterministic choice: every k-th by id).
                List<BaseController> tankBases = Object.FindObjectsByType<BaseSpawner>(FindObjectsInactive.Exclude)
                    .SelectMany(sp => sp.GetComponentsInChildren<BaseController>(false))
                    .Where(b => NpcEnemyBases.IsMapBase(b) && b != home && b.OwnerId == BaseController.NpcEnemyOwnerId &&
                                b.GetComponent<BaseFoundation>() != null && b.GetComponent<BaseFoundation>().BaseType == "Tank")
                    .OrderBy(b => b.BaseId, System.StringComparer.Ordinal).ToList();
                Assert.Greater(tankBases.Count, 10);
                int baseCount = int.TryParse(System.Environment.GetEnvironmentVariable("FLAK_BENCH_BASES"), out int nb) ? nb : 3;
                var bases = Enumerable.Range(0, baseCount).Select(i => tankBases[(i * tankBases.Count) / baseCount + 1]).ToList();

                var benches = new List<Bench>
                {
                    new Bench("B1 2xL1 vs 5 Pz35t", Pz35t, 5, 2, 1),
                    new Bench("B2 8xL2 vs 10 PzIV", PanzerIV, 10, 8, 2),
                    new Bench("B3 14xL3 vs 10 PzIV", PanzerIV, 10, 14, 3),
                    new Bench("B4 28xL4 vs 45 KT", KingTiger, 45, 28, 4),
                    new Bench("X1 28xL4 vs 10 PzIV", PanzerIV, 10, 28, 4),
                    new Bench("X2 28xL4 vs 5 Pz35t", Pz35t, 5, 28, 4),
                    new Bench("X3 28xL4 vs 27 Wespe", Wespe, 27, 28, 4),
                };
                string only = System.Environment.GetEnvironmentVariable("FLAK_BENCH_ONLY");
                if (!string.IsNullOrEmpty(only)) benches = benches.Where(x => x.name.StartsWith(only)).ToList();

                foreach (BaseController b in bases)
                    foreach (Bench bench in benches)
                        for (int deg = 0; deg < 360; deg += 45)
                        {
                            RunOne(b, bench, deg);
                            yield return null;
                        }

                // Large battle (performance): 28 L4 Flaks vs 9 groups of 27 Wespe (243) crossing the band.
                bool done = false;
                foreach (BaseController pb in bases)
                    for (int deg = 0; deg < 360 && !done; deg += 45) { done = RunOne(pb, new Bench("P1 28xL4 vs 243 Wespe", Wespe, 243, 28, 4), deg, true); yield return null; }
            }
            finally
            {
                FlakFireControl.BaseFilterForTests = null;
                UnitSystemDriver.AutoTick = true;
                UnitSelectionController.AutoInput = true;
                TroopGroups.GroupLimitOverride = null;
            }

            yield return new ExitPlayMode();
        }

        /// <summary>Probe: Home Base assembly slots and gate area inside a neighbouring enemy base's Flak band.</summary>
        [UnityTest, Timeout(1800000)]
        public IEnumerator HomeBase_AssemblyArea_AgainstNeighbourFlakBands()
        {
            int worlds = int.TryParse(System.Environment.GetEnvironmentVariable("FLAK_PROBE_WORLDS"), out int w) ? w : 1;
            for (int run = 0; run < worlds; run++)
            {
                yield return new EnterPlayMode();
                LogAssert.ignoreFailingMessages = true;
                Scene scene = EditorSceneManager.LoadSceneInPlayMode(ScenePath, new LoadSceneParameters(LoadSceneMode.Single));
                yield return Ironveil.WorldGeneration.Tests.WorldGenerationTestUtil.WaitForFinalWorld(scene, ScenePath);
                BaseController home = null;
                int stable = 0;
                float start = Time.realtimeSinceStartup;
                while (stable < 30)
                {
                    yield return null;
                    if (Time.realtimeSinceStartup - start > 240f) Assert.Fail("World Explorer did not settle");
                    home = Object.FindObjectsByType<BaseController>(FindObjectsInactive.Exclude).FirstOrDefault(c => c.IsHomeBase);
                    BaseFlakDefence d = home != null ? BaseConstruction.GetDefence(home) : null;
                    stable = d != null && d.InitialStateApplied ? stable + 1 : 0;
                }

                foreach (Ironveil.Economy.ResourceType r in new[] { Ironveil.Economy.ResourceType.Iron, Ironveil.Economy.ResourceType.Aluminium, Ironveil.Economy.ResourceType.Fuel, Ironveil.Economy.ResourceType.Military, Ironveil.Economy.ResourceType.Gold })
                    if (Ironveil.Economy.ResourceManager.Instance.IsConfigured(r)) Ironveil.Economy.ResourceManager.Instance.Ledger.TryAddAboveCapacity(r, 50_000_000, out _);
                UnitDefinition pz = AssetDatabase.LoadAssetAtPath<UnitDefinition>(Pz35t);
                for (int k = 0; k < 6; k++) Assert.AreEqual(UnitProductionResult.Started, UnitProductionRules.TryStartOnLine(home, pz));
                BaseUnitProduction line = UnitProductionRules.GetQueue(home);
                FlakFireControl.Clear();
                int dead = 0;
                var deaths = new List<string>();
                System.Action<UnitHealth, GroundUnit> onDied = (h, by) => { dead++; deaths.Add(h.transform.position.ToString("0.0")); };
                var hooked = new HashSet<GroundUnit>();
                Time.timeScale = 8f;
                float ps = Time.realtimeSinceStartup;
                while (Time.realtimeSinceStartup - ps < 60f && (line.Count > 0 || UnitRegistry.All.Any(u => u != null && (u.State == UnitState.Deploying || u.Mover.IsMoving))))
                {
                    if (line.Count > 0 && line.CurrentInProduction) line.Tick(line.CurrentRemainingSeconds);
                    foreach (GroundUnit u in UnitRegistry.All) if (u != null && hooked.Add(u)) u.Health.Died += onDied;
                    yield return null;
                }

                float idle = Time.realtimeSinceStartup;
                while (Time.realtimeSinceStartup - idle < 5f) yield return null; // 40 game seconds parked at the Home Base
                Time.timeScale = 1f;
                int alive = UnitRegistry.All.Count(u => u != null && u.IsAlive && u.OwnerId == BaseController.PlayerOwnerId);
                var firing = BaseCombatState.All.Where(st => st != null && FlakFireControl.For(st) != null && FlakFireControl.For(st).Guns.Any(g => g.shots > 0))
                    .Select(st => $"{st.Controller.BaseId} at {Flat(st.Controller.transform.position - home.transform.position):0.0} from the Home Base (L{BaseConstruction.GetDefence(st.Controller).FlakLevel} band {BaseConstruction.GetDefence(st.Controller).RangeUnity})").ToList();
                float homeToNearest = BaseCombatState.All.Where(st => st != null && st.Controller != null && st.Controller != home).Min(st => Flat(st.Controller.transform.position - home.transform.position));
                Debug.Log($"[FlakProbe] world {run}: all {BaseCombatState.All.Count} bases active: Flak control {FlakFireControl.TickMilliseconds / Mathf.Max(1, FlakFireControl.Ticks):0.000} ms per tick over {FlakFireControl.Ticks} ticks, scans {FlakFireControl.Scans}, LOS checks {FlakFireControl.LineOfSightChecks}");
                Debug.Log($"[FlakProbe] world {run}: 6 Pz 35(t) produced at the Home Base; alive after deploying + 40 s parked: {alive}; destroyed {dead} at {string.Join(" ", deaths)}; Flak shots {FlakFireControl.Shots}; " +
                          $"firing bases: {(firing.Count > 0 ? string.Join("; ", firing) : "none")}; nearest enemy base centre {homeToNearest:0.0}");
                yield return new ExitPlayMode();
            }
        }

        private bool RunOne(BaseController b, Bench bench, float deg, bool performance = false)
        {
            foreach (GameObject go in spawned) if (go != null) Object.Destroy(go);
            spawned.Clear();
            GroupMovement.Clear(); GroupBaseAttack.Clear(); GroupReform.Clear(); CombatProjectiles.Clear(); FlakFireControl.Clear();
            for (int i = 0; i < 20; i++) UnitSystemDriver.Tick(Dt); // let removals settle

            UnitDefinition def = AssetDatabase.LoadAssetAtPath<UnitDefinition>(bench.unit);
            Assert.IsTrue(EnemyBaseSetup.ApplyFlakComplement(b, new EnemyBaseFlakProfile(0, 1), out string e), e); // fresh Flaks, full HP
            Assert.IsTrue(EnemyBaseSetup.ApplyFlakComplement(b, new EnemyBaseFlakProfile(bench.flaks, bench.level), out e), e);
            BaseCombatState state = BaseCombatState.For(b);
            state.Refresh(true);
            BaseFlakDefence defence = BaseConstruction.GetDefence(b);
            FlakRangeBand band = defence.RangeUnity;
            FlakFireControl.BaseFilterForTests = s => s == state;

            Vector3 centre = b.transform.position;
            Vector3 dir = Quaternion.Euler(0f, deg, 0f) * Vector3.forward;
            float startDist = band.Maximum + 7f + Mathf.Max(0, bench.count - 10) * (performance ? 0.12f : 0.35f);
            UnitDeploymentSettings ds = UnitDeploymentSettings.Current;
            var units = new List<GroundUnit>();
            int cols = Mathf.CeilToInt(Mathf.Sqrt(bench.count));
            Vector3 right = new Vector3(dir.z, 0f, -dir.x);
            for (int i = 0; i < bench.count; i++)
            {
                Vector3 p = centre + dir * (startDist + (i / cols) * 1.1f) + right * ((i % cols) - (cols - 1) / 2f) * 1.1f;
                if (!UnitDeployment.IsGroundValid(p, def.footprintRadius, ds, out Vector3 g)) continue; // water / steep: skipped
                GameObject go = Object.Instantiate(def.prefab, g, Quaternion.LookRotation(-dir));
                spawned.Add(go);
                GroundUnit u = go.GetComponent<GroundUnit>();
                u.Initialize(def, BaseController.PlayerOwnerId);
                object token = new object();
                if (!TroopGroups.TryReserve(token, def)) { Object.Destroy(go); continue; }
                TroopGroups.Admit(u, token);
                units.Add(u);
            }

            string head = $"\"bench\":\"{bench.name}\",\"base\":\"{b.BaseId}\",\"approach\":{deg.ToString(CultureInfo.InvariantCulture)}";
            if (units.Count < bench.count * 0.8f) { Debug.Log("[FlakBench] {" + head + ",\"skipped\":\"start area not valid ground\"}"); return false; }

            var sel = new GameObject("Bench Selection").AddComponent<UnitSelectionController>();
            spawned.Add(sel.gameObject);
            foreach (TroopGroups.Group grp in units.Select(TroopGroups.GroupOf).Distinct()) sel.SelectGroup(grp, true);
            sel.CommandMove(centre + dir * startDist);
            FlakFireControl.Enabled = false; // assembling outside the band: no fire
            Step(units, 90f, settle: true);
            FlakFireControl.Enabled = true;
            float closestStart = units.Where(u => u != null && u.IsAlive).Select(u => Flat(u.transform.position - centre)).DefaultIfEmpty(0f).Min();

            int ordered = GroupBaseAttack.Begin(units, state);
            string order = "attack";
            if (ordered == 0)
            {
                order = "move";
                float ring = state.Flaks.Average(f => Flat(f.transform.position - centre));
                sel.ClearSelection();
                foreach (TroopGroups.Group grp in units.Select(TroopGroups.GroupOf).Distinct()) sel.SelectGroup(grp, true);
                sel.CommandMove(centre + dir * (ring + Mathf.Max(def.WeaponRangeUnityAgainst(UnitDomain.Ground), 1f)));
            }

            FlakFireControl.Clear();
            float hp0 = units.Sum(u => u.Health.CurrentHealth);
            float damageTaken = 0f, minHpSeen = float.MaxValue;
            int healedTicks = 0;
            var lastHp = new Dictionary<GroundUnit, float>();
            foreach (GroundUnit u in units) { lastHp[u] = u.Health.CurrentHealth; u.Health.Damaged += (h, a, by) => damageTaken += a; }
            System.Action watch = () =>
            {
                foreach (GroundUnit u in units)
                {
                    if (u == null || !u.IsAlive) continue;
                    if (u.Health.CurrentHealth > lastHp[u] + 1e-3f) healedTicks++;
                    lastHp[u] = u.Health.CurrentHealth;
                }
            };
            var tickMs = new List<double>();
            float simulated = Step(units, 120f, settle: false, tickMs: tickMs, each: watch);
            int alive = units.Count(u => u != null && u.IsAlive);
            int killed = units.Count - alive;
            float removed = hp0 - units.Where(u => u != null && u.IsAlive).Sum(u => u.Health.CurrentHealth);
            var stand = units.Where(u => u != null && u.IsAlive).Select(u => Flat(u.transform.position - centre)).DefaultIfEmpty(0f).ToList();
            tickMs.Sort();
            string line = "{" + head + "," + string.Join(",",
                N("count", units.Count), N("killed", killed), N("casualty", killed / (float)units.Count), J("order", order),
                N("shots", FlakFireControl.Shots), N("launched", (float)FlakFireControl.DamageLaunched), N("applied", (float)FlakFireControl.DamageApplied),
                N("hpRemoved", removed), N("damageTaken", damageTaken), N("healedTicks", healedTicks), N("overkill", FlakFireControl.DamageLaunched > 0 ? 1f - (float)(FlakFireControl.DamageApplied / FlakFireControl.DamageLaunched) : 0f),
                N("losChecks", FlakFireControl.LineOfSightChecks), N("blockedBuilding", FlakFireControl.BlockedByBuildings), N("blockedTerrain", FlakFireControl.BlockedByTerrain),
                N("flakMsPerTick", FlakFireControl.Ticks > 0 ? (float)(FlakFireControl.TickMilliseconds / FlakFireControl.Ticks) : 0f),
                N("driverMsMean", tickMs.Count > 0 ? (float)tickMs.Average() : 0f), N("driverMsP95", tickMs.Count > 0 ? (float)tickMs[(int)(tickMs.Count * 0.95f)] : 0f),
                N("standMin", stand.Min()), N("standMax", stand.Max()), N("bandMin", band.Minimum), N("bandMax", band.Maximum),
                N("closestStart", closestStart), N("sim", simulated), N("flaksAlive", state.Flaks.Count(f => f.CanBeAttacked))) + "}";
            Debug.Log("[FlakBench] " + line);
            return true;
        }

        /// <summary>Steps the game at 0.02 s until the troops settle (or all die) and no shell is in flight.</summary>
        private static float Step(List<GroundUnit> units, float max, bool settle, List<double> tickMs = null, System.Action each = null)
        {
            float calm = 0f, t = 0f;
            for (; t < max; t += Dt)
            {
                long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
                UnitSystemDriver.Tick(Dt);
                each?.Invoke();
                if (tickMs != null) tickMs.Add((System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
                bool busy = units.Any(u => u != null && u.IsAlive && (u.Mover.IsMoving || GroupMovement.FormationOf(u) != null));
                if (!settle) busy |= CombatProjectiles.ActiveCount > 0;
                calm = busy ? 0f : calm + Dt;
                if (t > 2f && calm > (settle ? 1f : 3f)) break;
                if (units.All(u => u == null || !u.IsAlive) && CombatProjectiles.ActiveCount == 0) break;
            }

            return t;
        }

        private static float Flat(Vector3 v) { v.y = 0f; return v.magnitude; }
        private static string J(string k, string v) => $"\"{k}\":\"{v}\"";
        private static string N(string k, float v) => $"\"{k}\":{v.ToString("0.####", CultureInfo.InvariantCulture)}";
    }
}
