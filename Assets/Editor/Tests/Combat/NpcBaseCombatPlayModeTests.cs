using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Ironveil.Economy;
using Ironveil.Units.Tests;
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
    /// Play Mode, REAL World Explorer gameplay (Combat Phase 1, 2026-12-09):
    ///   1. The generated world: the Home Base stays the player's (2 x L1 Flak, 2,500,000 HP each); every other map base is
    ///      an NPC enemy base with exactly 2 x L1 Flaks in construction-order positions 1 and 2, 2,500,000 HP each,
    ///      concealed (darkened base model, buildings not rendered).
    ///   2. A Panzer IV group is produced at the Home Base through the normal production checks and deploys as a group.
    ///   3. The group is ordered to attack the nearest NPC enemy base (the right-click path: the base is picked under the
    ///      cursor with the hover picking): the troops approach and fire; each shot removes exactly the Panzer IV's
    ///      firepower vs base (750) from ONE Flak.
    ///   4. To keep the run short, each Flak's HP is lowered through the same damage API once the troops have hit it
    ///      (Flaks have 2,500,000 HP; a Panzer IV deals 750 per 2.5 s); the final shots that destroy it are real troop
    ///      fire. Flaks are destroyed one at a time; the base stays defended until the last one; then it is eligible for
    ///      capture (no capture happens) and the troops stop firing.
    /// With IRONVEIL_CAPTURE_DIR set, frames are rendered there (concealed, revealed during the attack, wrecks).
    /// </summary>
    public class NpcBaseCombatPlayModeTests
    {
        private const string ScenePath = "Assets/Scenes/Ironveil - World Explorer.unity";
        private const string PanzerIVPath = "Assets/Data/Units/WW2/Multipurpose Tanks/Panzer IV.asset";

        private static string CaptureDir => System.Environment.GetEnvironmentVariable("IRONVEIL_CAPTURE_DIR");
        private Camera captureCam;
        private int frameNo;

        private static IEnumerator WaitUntil(System.Func<bool> condition, float realSeconds, string what)
        {
            float end = Time.realtimeSinceStartup + realSeconds;
            while (!condition())
            {
                if (Time.realtimeSinceStartup > end) Assert.Fail("timed out: " + what);
                yield return null;
            }
        }

        private void Capture(string phase, Vector3 focus, float height)
        {
            if (string.IsNullOrEmpty(CaptureDir)) return;
            Directory.CreateDirectory(CaptureDir);
            if (captureCam == null)
            {
                captureCam = new GameObject("Combat Capture Camera").AddComponent<Camera>();
                captureCam.fieldOfView = 40f;
                captureCam.nearClipPlane = 0.1f;
                captureCam.farClipPlane = 1000f;
                Camera main = Camera.main;
                if (main != null) { captureCam.clearFlags = main.clearFlags; captureCam.backgroundColor = main.backgroundColor; }
                captureCam.enabled = false;
            }

            captureCam.transform.position = focus + new Vector3(0f, height, -height * 0.6f);
            captureCam.transform.LookAt(focus);
            var rt = new RenderTexture(1280, 720, 24) { antiAliasing = 4 };
            captureCam.targetTexture = rt;
            captureCam.Render();
            RenderTexture prev = RenderTexture.active;
            RenderTexture.active = rt;
            var tex = new Texture2D(1280, 720, TextureFormat.RGB24, false);
            tex.ReadPixels(new Rect(0, 0, 1280, 720), 0, 0);
            tex.Apply();
            RenderTexture.active = prev;
            captureCam.targetTexture = null;
            File.WriteAllBytes(Path.Combine(CaptureDir, $"{frameNo++:00}_{phase}.png"), tex.EncodeToPNG());
            Object.Destroy(tex);
            rt.Release();
        }

        /// <summary>
        /// True when attacking <paramref name="target"/> from <paramref name="home"/> involves only the target's own Flak: every
        /// other NPC base keeps its Flak reach (outer band edge) plus the troops' weapon range and a margin from the target, and
        /// its reach plus a margin from the straight route Home Base -> target.
        /// </summary>
        private static bool IsOneBaseFight(BaseController target, BaseController home, List<BaseController> npcBases, float troopRange)
        {
            Vector3 a = home.transform.position, b = target.transform.position;
            foreach (BaseController o in npcBases)
            {
                if (o == target) continue;
                BaseFlakDefence d = BaseConstruction.GetDefence(o);
                float reach = d != null ? d.RangeUnity.Maximum : FlakLevelRanges.GetRangeUnity(FlakUpgradeRules.MaxLevel).Maximum;
                Vector3 p = o.transform.position;
                if (BaseCombatState.FlatDistance(p, b) < reach + troopRange + 4f) return false;
                Vector3 ab = b - a, ap = p - a;
                ab.y = 0f; ap.y = 0f;
                float t = ab.sqrMagnitude > 1e-6f ? Mathf.Clamp01(Vector3.Dot(ap, ab) / ab.sqrMagnitude) : 0f;
                if ((ap - ab * t).magnitude < reach + 2f) return false;
            }

            return true;
        }

        /// <summary>
        /// Fails at once when no attacker is left (instead of waiting for a timeout), listing EVERY lost attacker: type,
        /// identity and serial, position at destruction, lethal hit and source, and the Flak shots and damage at that moment.
        /// </summary>
        private static void AssertAttackersLeft(List<GroundUnit> units, TroopLossLog losses)
        {
            if (units.Any(u => u != null && u.IsAlive)) return;
            Assert.Fail($"all {units.Count} attackers were destroyed before the base fell (NPC Flak shots {FlakFireControl.Shots}, damage applied {FlakFireControl.DamageApplied:0}):\n" +
                        losses.Report());
        }

        [UnityTest]
        public IEnumerator NpcEnemyBases_GroundGroupAttacksFlaks_DestroyedIndependently_DefendedUntilTheLast()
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

            // ---- 1. the generated world
            List<BaseController> mapBases = Object.FindObjectsByType<BaseSpawner>(FindObjectsInactive.Exclude)
                .SelectMany(sp => sp.GetComponentsInChildren<BaseController>(false))
                .Where(NpcEnemyBases.IsMapBase).ToList();
            Assert.AreEqual(BaseController.PlayerOwnerId, home.OwnerId, "the Home Base stays the player's");
            Assert.IsNull(home.GetComponent<EnemyBaseConcealment>());
            BaseCombatState homeState = BaseCombatState.For(home);
            Assert.AreEqual(2, homeState.TotalFlaks, "Home Base Flaks unchanged");
            Assert.IsTrue(homeState.Flaks.All(f => f.Level == 1 && f.MaxHitPoints == FlakHitPoints.L1 && f.CurrentHitPoints == FlakHitPoints.L1));
            List<BaseController> others = mapBases.Where(b => b != home).ToList();
            int npc = 0, revealedAtStart = 0;
            FogOfWar.Recompute();
            var scouting = FogOfWar.Circles.Where(v => FogOfWar.IsScoutingVision(v.kind) && v.kind != VisionSourceKind.RevealedFootprint).ToList();
            foreach (BaseController b in others)
            {
                Assert.AreEqual(BaseController.NpcEnemyOwnerId, b.OwnerId, b.BaseId + ": NPC enemy base");
                BaseFlakDefence d = BaseConstruction.GetDefence(b);
                Assert.IsNotNull(d, b.BaseId);
                Assert.AreEqual(2, d.ConstructedCount, b.BaseId + ": exactly 2 Flaks");
                Assert.AreEqual(1, d.FlakLevel, b.BaseId + ": L1");
                List<FlakDefensiveLayout.Position> order = d.Layout.InConstructionOrder();
                Assert.IsTrue(d.GetSlot(order[0].slotId).IsOccupied && d.GetSlot(order[1].slotId).IsOccupied, b.BaseId + ": positions 1 and 2");
                BaseCombatState s = b.GetComponent<BaseCombatState>();
                Assert.IsNotNull(s, b.BaseId);
                Assert.IsTrue(s.Flaks.All(f => f.Level == 1 && f.MaxHitPoints == FlakHitPoints.L1 && f.CurrentHitPoints == FlakHitPoints.L1), b.BaseId + ": L1 HP each");
                Assert.IsTrue(s.IsDefended && !s.IsEligibleForCapture, b.BaseId);
                EnemyBaseConcealment c = b.GetComponent<EnemyBaseConcealment>();
                Assert.IsNotNull(c, b.BaseId);
                // Combat Visuals Stage 3 (approved fog rule): an enemy base is revealed once any part of its footprint is in
                // the player's vision (the Home Base sees 12 without a Sight Tower); every other base starts concealed.
                bool inVision = FogOfWar.FootprintInVision(b.transform.position, c.FootprintRadius, scouting);
                Assert.AreEqual(!inVision, c.IsConcealed, b.BaseId + (inVision ? ": in vision, revealed" : ": concealed"));
                if (inVision) revealedAtStart++;
                else Assert.IsTrue(s.Flaks.All(f => f.GetComponentsInChildren<Renderer>(true).All(r => r.forceRenderingOff)), b.BaseId + ": Flaks not rendered");
                npc++;
            }

            Debug.Log($"[Combat Phase 1] map bases {mapBases.Count}: Home Base 1 (PLAYER), NPC enemy bases {npc}, revealed by Home Base vision at start {revealedAtStart}.");
            Assert.Greater(npc, 300, "every other map base is an NPC enemy base");

            // ---- 2. a Panzer IV group from the Home Base
            var pz4 = AssetDatabase.LoadAssetAtPath<UnitDefinition>(PanzerIVPath);
            ResourceManager resources = ResourceManager.Instance;
            var units = new List<GroundUnit>();
            System.Action<BaseUnitProduction, GroundUnit> onProduced = (q, u) => units.Add(u);
            BaseUnitProduction.UnitProduced += onProduced;
            for (int i = 0; i < 3; i++)
            {
                foreach (UnitCost cost in pz4.costs) Assert.IsTrue(resources.Ledger.TryAddAboveCapacity(cost.resource, cost.amount, out _));
                Assert.AreEqual(UnitProductionResult.Started, UnitProductionRules.TryStartOnLine(home, pz4));
            }

            BaseUnitProduction line = UnitProductionRules.GetQueue(home);
            Time.timeScale = 8f;
            float produceEnd = Time.realtimeSinceStartup + 240f;
            while (units.Count < 3 && Time.realtimeSinceStartup < produceEnd)
            {
                line.Tick(line.CurrentRemainingSeconds + 0.01);
                yield return null;
            }

            BaseUnitProduction.UnitProduced -= onProduced;
            Assert.AreEqual(3, units.Count, "produced");
            yield return WaitUntil(() => units.All(u => u.State == UnitState.Ready), 240f, "deployment");
            TroopGroups.Group group = TroopGroups.GroupOf(units[0]);
            Assert.IsTrue(units.All(u => TroopGroups.GroupOf(u) == group), "one Panzer IV group");
            var losses = new TroopLossLog(units); // every lost attacker is reported individually

            // ---- 3. attack order on the nearest NPC base that is a ONE-base fight (picked under the cursor like a right click).
            // Flak fires back, so a target whose attack area lies inside ANOTHER NPC base's Flak reach, or whose route from the
            // Home Base crosses another base's reach, would test crossfire instead (measured: a neighbour 12.2 from the target
            // destroyed the whole group at the target's blind spot). The target's own Flak stays live.
            float troopRange = units[0].Weapon.FlakWeaponRange;
            BaseController target = others
                .OrderBy(b => BaseCombatState.FlatDistance(b.transform.position, home.transform.position))
                .FirstOrDefault(b => IsOneBaseFight(b, home, others, troopRange));
            Assert.IsNotNull(target, "an NPC base outside every other NPC base's Flak reach, on a clear route from the Home Base");
            BaseCombatState state = BaseCombatState.For(target);
            Debug.Log($"[Combat Phase 1] target {target.BaseId} at {BaseCombatState.FlatDistance(target.transform.position, home.transform.position):0.0} from the Home Base.");
            Time.timeScale = 1f;
            Capture("concealed_target", target.transform.position, 45f);

            var selection = new GameObject("Combat Test Selection").AddComponent<UnitSelectionController>();
            selection.SelectGroup(group);
            Camera cam = Camera.main;
            Assert.IsNotNull(cam);
            cam.transform.position = target.transform.position + new Vector3(0f, 60f, -30f);
            cam.transform.LookAt(target.transform.position);
            Vector3 screen = cam.WorldToScreenPoint(target.transform.position);
            BaseCombatState picked = UnitSelectionController.PickHostileBase(cam, new Vector2(screen.x, screen.y));
            Assert.AreSame(state, picked, "the hostile base under the cursor is picked for a right-click order");
            Assert.IsTrue(selection.HandleSecondaryClick(cam, new Vector2(screen.x, screen.y)), "right click: attack order on the base");
            Assert.IsTrue(units.All(u => u.Weapon.ForcedBase == state), "every troop has the order");

            var hitsByFlak = new Dictionary<FlakHealth, int>();
            int badShots = 0;
            System.Action<UnitWeapon, FlakHealth, float> onFired = (w, f, applied) =>
            {
                hitsByFlak[f] = hitsByFlak.TryGetValue(f, out int n) ? n + 1 : 1;
                if (applied != 750f && f.CurrentHitPoints > 0f) badShots++;
            };
            // Combat Visuals Stage 2: shots are projectiles, so count shots LAUNCHED at each Flak too (a shell already in
            // flight when its Flak is destroyed still lands, harmlessly, on the wreck).
            var launchesByFlak = new Dictionary<FlakHealth, int>();
            System.Action<UnitWeapon, CombatProjectile> onLaunched = (w, p) =>
            {
                if (p != null && p.TargetFlak != null) launchesByFlak[p.TargetFlak] = launchesByFlak.TryGetValue(p.TargetFlak, out int n) ? n + 1 : 1;
            };
            foreach (GroundUnit u in units) { u.Weapon.FiredAtFlak += onFired; u.Weapon.ShotLaunched += onLaunched; }

            Time.timeScale = 6f;
            FlakHealth firstFlak = null;
            yield return WaitUntil(() => { AssertAttackersLeft(units, losses); return (firstFlak = state.Flaks.FirstOrDefault(f => hitsByFlak.ContainsKey(f))) != null; }, 600f, "troops approach and hit a Flak");
            FlakHealth secondFlak = state.Flaks.First(f => f != firstFlak);
            Assert.AreEqual(FlakHitPoints.L1 - 750f * hitsByFlak[firstFlak], firstFlak.CurrentHitPoints, 0.01f, "each hit = 750 on that Flak only");
            Assert.AreEqual(FlakHitPoints.L1, secondFlak.CurrentHitPoints, "the other Flak is untouched");
            EnemyBaseConcealment.DebugRevealAll = true;
            Capture("attack_revealed", target.transform.position, 45f);

            // ---- 4. destruction one at a time (real troop shots finish each Flak)
            firstFlak.TakeDamage(firstFlak.CurrentHitPoints - 3000f, null);
            yield return WaitUntil(() => { AssertAttackersLeft(units, losses); return firstFlak.IsDestroyed; }, 300f, "first Flak destroyed by troop fire");
            Assert.AreEqual(0f, firstFlak.CurrentHitPoints);
            Assert.IsFalse(secondFlak.IsDestroyed);
            Assert.IsTrue(state.IsDefended, "one surviving Flak: still defended");
            Assert.IsFalse(state.IsEligibleForCapture);
            Assert.AreEqual(1, state.DestroyedFlaks);
            int wreckLaunches = launchesByFlak[firstFlak];
            yield return WaitUntil(() => { AssertAttackersLeft(units, losses); return hitsByFlak.ContainsKey(secondFlak); }, 300f, "troops move on to the surviving Flak");
            Assert.AreEqual(wreckLaunches, launchesByFlak[firstFlak], "no shot fired at the destroyed Flak");
            Capture("first_destroyed", target.transform.position, 45f);

            secondFlak.TakeDamage(secondFlak.CurrentHitPoints - 3000f, null);
            yield return WaitUntil(() => { AssertAttackersLeft(units, losses); return secondFlak.IsDestroyed; }, 300f, "second Flak destroyed by troop fire");
            Assert.IsFalse(state.IsDefended);
            Assert.IsTrue(state.IsEligibleForCapture, "eligible only after the last Flak");
            Assert.AreEqual(BaseController.NpcEnemyOwnerId, target.OwnerId, "no capture in this phase");
            Assert.AreEqual(0, badShots, "every shot dealt exactly 750");
            // The target's Flak fires back during the approach, so a troop may be lost crossing its band; the survivors finish.
            List<GroundUnit> survivors = units.Where(u => u != null && u.IsAlive).ToList();
            Assert.Greater(survivors.Count, 0, "attackers survived to destroy the base");
            int shots = survivors.Sum(u => u.Weapon.ShotsFired);
            yield return new WaitForSeconds(5f);
            Assert.AreEqual(shots, survivors.Sum(u => u.Weapon.ShotsFired), "no Flak left: the troops stop firing");
            Assert.IsTrue(survivors.All(u => u.IsAlive && u.Weapon.ForcedBase == null), "the survivors' attack order is finished");
            Debug.Log($"[Combat Phase 1] attackers: {survivors.Count} of {units.Count} survived the target's Flak; NPC Flak shots {FlakFireControl.Shots}." +
                      (losses.Count > 0 ? "\nlosses:\n" + losses.Report() : ""));
            Capture("both_destroyed", target.transform.position, 45f);
            Debug.Log($"[Combat Phase 1] gameplay: hits {string.Join(", ", hitsByFlak.Select(kv => kv.Key.SlotId + "=" + kv.Value))}; base eligible for capture.");

            foreach (GroundUnit u in units) { u.Weapon.FiredAtFlak -= onFired; u.Weapon.ShotLaunched -= onLaunched; }
            losses.Dispose();
            EnemyBaseConcealment.DebugRevealAll = false;
            Time.timeScale = 1f;
            yield return new ExitPlayMode();
        }
    }
}
