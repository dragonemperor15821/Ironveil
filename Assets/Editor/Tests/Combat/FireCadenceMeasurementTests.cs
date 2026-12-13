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
    /// Correction pass 2026-12-12, Task 2 (continuous fire): measures the ACTUAL shot timestamps of every armed troop
    /// definition in the project, one shooter at a time against a stationary, indestructible hostile ground target in
    /// range, through UnitSystemDriver.Tick (real aim, hull aim for casemates, projectiles). Compares each measured
    /// interval with the definition's own reloadSeconds (each weapon's per-shot cadence; the code has no separate magazine
    /// or reload mechanic). Any interval longer than the definition's cadence plus one simulation step would be an
    /// artificial cooldown. Edit mode; automated measurement, not live play.
    /// </summary>
    public class FireCadenceMeasurementTests : UnitTestFixture
    {
        private const float Dt = 0.02f;
        private float now;

        [SetUp]
        public void SetUpCadence()
        {
            UnitSelectionController.AutoInput = false;
            FlakFireControl.Enabled = false;
            GroupMovement.Clear();
            GroupBaseAttack.Clear();
            GroupReform.Clear();
            CombatProjectiles.Clear();
            CombatRemains.Clear();
            now = 0f;
        }

        [TearDown]
        public void TearDownCadence()
        {
            FlakFireControl.Enabled = true;
            CombatProjectiles.Clear();
            CombatRemains.Clear();
            GroupMovement.Clear();
            GroupBaseAttack.Clear();
            UnitSelectionController.AutoInput = true;
        }

        private static IEnumerable<UnitDefinition> ArmedTroops() =>
            AssetDatabase.FindAssets("t:UnitDefinition", new[] { "Assets/Data/Units" })
                .Select(g => AssetDatabase.LoadAssetAtPath<UnitDefinition>(AssetDatabase.GUIDToAssetPath(g)))
                .Where(d => d != null && d.prefab != null && d.EngagesAnything && d.Engages(UnitDomain.Ground))
                .OrderBy(d => d.displayName);

        private GroundUnit Spawn(UnitDefinition d, Vector3 p, string owner, Vector3 face)
        {
            Vector3 f = face - p; f.y = 0f;
            GameObject go = Object.Instantiate(d.prefab, p, Quaternion.LookRotation(f.sqrMagnitude > 0f ? f : Vector3.forward));
            created.Add(go);
            GroundUnit u = go.GetComponent<GroundUnit>();
            u.Initialize(d, owner);
            return u;
        }

        private GroundUnit Dummy(Vector3 p, Vector3 face)
        {
            UnitDefinition d = Object.Instantiate(def);
            d.name = d.displayName = "Cadence Target";
            d.armour = 1e12f;
            created.Add(d);
            GroundUnit u = Spawn(d, p, "ENEMY_GROUND", face);
            u.Weapon.enabled = false;
            return u;
        }

        private struct Result { public string name; public float reload; public int shots; public float min, median, max; public bool canFire; }

        private Result Measure(UnitDefinition d, float seconds)
        {
            var r = new Result { name = d.displayName, reload = d.reloadSeconds, canFire = d.CanFire };
            Vector3 at = new Vector3(5000f + Random.Range(-1f, 1f), 0f, 5000f);
            float range = d.WeaponRangeUnityAgainst(UnitDomain.Ground);
            float dist = Mathf.Max(1.5f, Mathf.Min(range, d.SightRangeUnity) * 0.6f);
            GroundUnit target = Dummy(at + new Vector3(0f, 0f, dist), at);
            GroundUnit shooter = Spawn(d, at, BaseController.PlayerOwnerId, target.transform.position);
            var times = new List<float>();
            shooter.Weapon.ShotLaunched += (w, p) => times.Add(now);
            shooter.CommandAttack(target);
            // Time from an integer step counter (a summed float clock drifts by milliseconds over a minute).
            int steps = Mathf.CeilToInt(seconds / Dt);
            for (int k = 1; k <= steps; k++) { now = (float)(k * (double)Dt); UnitSystemDriver.Tick(Dt); }
            r.shots = times.Count;
            var gaps = new List<float>();
            for (int i = 1; i < times.Count; i++) gaps.Add(times[i] - times[i - 1]);
            gaps.Sort();
            r.min = gaps.Count > 0 ? gaps[0] : 0f;
            r.median = gaps.Count > 0 ? gaps[gaps.Count / 2] : 0f;
            r.max = gaps.Count > 0 ? gaps[gaps.Count - 1] : 0f;
            shooter.Remove();
            target.Remove();
            return r;
        }

        [Test]
        public void EveryArmedTroop_FiresAtItsOwnDefinedCadence_NoExtraCooldown()
        {
            var report = new StringBuilder("[FireCadence] troop | defined reload s | shots | measured interval min/median/max s\n");
            var failures = new List<string>();
            int measured = 0;
            foreach (UnitDefinition d in ArmedTroops())
            {
                UnitRegistry.Clear();
                float seconds = d.CanFire ? Mathf.Clamp(d.reloadSeconds * 3f + 8f, 8f, 120f) : 8f;
                Result r = Measure(d, seconds);
                report.AppendLine($"{r.name} | {(r.canFire ? r.reload.ToString("0.##") : "none (holds fire)")} | {r.shots} | {r.min:0.00}/{r.median:0.00}/{r.max:0.00}");
                if (!r.canFire)
                {
                    if (r.shots != 0) failures.Add($"{r.name}: no confirmed reload but fired {r.shots}");
                    continue;
                }

                measured++;
                if (r.shots < 3) { failures.Add($"{r.name}: only {r.shots} shots in {seconds:0} s"); continue; }
                // Exactly the definition's cadence: never shorter, never longer than one step beyond it.
                if (r.min < r.reload - Dt - 1e-3f) failures.Add($"{r.name}: interval {r.min:0.000} < defined {r.reload}");
                if (r.max > r.reload + Dt + 1e-3f) failures.Add($"{r.name}: interval {r.max:0.000} > defined {r.reload} (extra cooldown)");
            }

            Debug.Log(report.ToString());
            Assert.GreaterOrEqual(measured, 20, "measured every ground-engaging armed troop (20 on 2026-12-12)");
            Assert.IsEmpty(failures, string.Join("; ", failures) + "\n" + report);
        }
    }
}
