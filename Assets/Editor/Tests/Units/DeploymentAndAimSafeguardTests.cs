using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Ironveil.Units.Tests
{
    /// <summary>
    /// Approved decisions (2026-12-11) and their safeguards, measured with the independent hull test of
    /// HullClearanceTests (measured hull rectangles at actual headings):
    ///   T28 aiming beside neighbours - lateral clearance nudges allowed, capped against the T28's own measured hull, no
    ///   overlap, every shot aligned, no drift over repeated target changes, back on its spot afterwards, neighbours still.
    ///   Deployment exemption - crowded deployment of several mixed groups through one gate: no overlap involving a
    ///   deploying vehicle, parked vehicles never moved, the gate never stalls, every order deployed, each vehicle under
    ///   the normal hull rule from the moment it is Ready (and then marching with the others without overlap).
    /// </summary>
    public class DeploymentAndAimSafeguardTests : UnitTestFixture
    {
        private const float Dt = 0.05f;
        private const string T28Path = "Assets/Data/Units/WW2/Super Heavy Tank Destroyers/T28.asset";
        private const string Pz4Path = "Assets/Data/Units/WW2/Multipurpose Tanks/Panzer IV.asset";
        private const string ShermanPath = "Assets/Data/Units/WW2/Multipurpose Tanks/M4 Sherman.asset";
        private const string TigerPath = "Assets/Data/Units/WW2/Heavy Tanks/Tiger I.asset";
        private const string KingTigerPath = "Assets/Data/Units/WW2/Heavy Tanks/King Tiger.asset";

        private static UnitDefinition Load(string p)
        {
            var d = AssetDatabase.LoadAssetAtPath<UnitDefinition>(p);
            Assert.IsNotNull(d, p);
            return d;
        }

        [SetUp]
        public void SetUpSafeguards()
        {
            UnitSelectionController.AutoInput = false;
            GroupMovement.Clear();
            VehicleHullSpacing.ResetCounters();
        }

        [TearDown]
        public void TearDownSafeguards()
        {
            GroupMovement.Clear();
            UnitSelectionController.AutoInput = true;
            UnitEligibilityTable.Override = null;
            foreach (UnitSelectionController s in Object.FindObjectsByType<UnitSelectionController>(FindObjectsInactive.Include)) Object.DestroyImmediate(s.gameObject);
        }

        private GroundUnit Spawn(UnitDefinition d, string owner, Vector3 position, float yaw)
        {
            GameObject go = Object.Instantiate(d.prefab, position, Quaternion.Euler(0f, yaw, 0f));
            created.Add(go);
            GroundUnit u = go.GetComponent<GroundUnit>();
            u.Initialize(d, owner);
            u.Mover.SnapToGround();
            return u;
        }

        private GroundUnit Target(Vector3 position)
        {
            UnitDefinition d = Object.Instantiate(def);
            d.name = d.displayName = "Test Ground Target";
            d.armour = 1e6f;
            created.Add(d);
            GroundUnit u = Spawn(d, "ENEMY_GROUND", position, 0f);
            u.Weapon.enabled = false;
            return u;
        }

        private static List<GroundUnit> Alive() => UnitRegistry.All.Where(u => u != null && u.IsAlive).ToList();

        private static float MaxOverlap(IReadOnlyList<GroundUnit> all, System.Func<GroundUnit, GroundUnit, bool> pair, out string what)
        {
            float worst = 0f;
            what = "none";
            for (int i = 0; i < all.Count; i++)
            for (int j = i + 1; j < all.Count; j++)
            {
                GroundUnit a = all[i], b = all[j];
                if (a == null || b == null || !a.IsAlive || !b.IsAlive || !pair(a, b)) continue;
                float o = HullClearanceTests.Overlap(a, b);
                if (o <= worst) continue;
                worst = o;
                what = $"{a.Definition.displayName}#{a.Serial} ({a.State}) - {b.Definition.displayName}#{b.Serial} ({b.State}) {o:0.000} at {a.transform.position:F2} / {b.transform.position:F2}";
            }

            return worst;
        }

        // ------------------------------------------------------------------ T28

        private static float HullError(GroundUnit u, GroundUnit target)
        {
            Vector3 to = target.transform.position - u.transform.position;
            to.y = 0f;
            Vector3 f = u.transform.forward;
            f.y = 0f;
            return Vector3.Angle(f, to);
        }

        /// <summary>
        /// Targets appear one at a time at eight bearings around the formation, three cycles. Every shooter turns its whole
        /// vehicle onto each target and fires; measured on every step: hull overlap of each shooter, displacement from its
        /// starting spot; at each launch: hull alignment. Afterwards (no target) each shooter must be back on its spot.
        /// </summary>
        private void AimScenario(string label, List<GroundUnit> units, List<GroundUnit> shooters, UnitDefinition t28)
        {
            Assert.AreEqual(0f, MaxOverlap(units, (a, b) => true, out string start), label + ": formation starts clear: " + start);
            var homes = shooters.ToDictionary(u => u, u => Flat(u.transform.position));
            var neighbourStart = units.Where(u => !shooters.Contains(u)).ToDictionary(u => u, u => u.transform.position);
            Vector3 centre = units.Aggregate(Vector3.zero, (a, u) => a + u.transform.position) / units.Count;
            GroundUnit s0 = shooters[0];
            float cap = s0.Mover.MaxAimDisplacement;
            float minGap = float.MaxValue;
            foreach (GroundUnit sh in shooters) foreach (GroundUnit u in units) if (u != sh) minGap = Mathf.Min(minGap, VehicleHullSpacing.GapBetween(sh, u));
            Debug.Log($"[Safeguards] {label}: T28 hull {s0.HullSize.x:0.000} wide x {s0.HullSize.y:0.000} long; nearest neighbour gap {minGap:0.000}; hull centre offset {s0.HullCentre.magnitude:0.000}; displacement cap {cap:0.000} = half diagonal - half width + centre offset");
            Assert.AreEqual(0.5f * s0.HullSize.magnitude - 0.5f * s0.HullSize.x + s0.HullCentre.magnitude, cap, 1e-5f, "the cap follows the T28's own measured hull");
            Assert.Greater(cap, 0f);

            float range = s0.Weapon.WeaponRangeAgainst(s0);
            float[] bearings = { 90f, -90f, 180f, 45f, -135f, 0f, 135f, -45f };
            var fired = new HashSet<GroundUnit>();
            int shots = 0, unaligned = 0;
            float worstErr = 0f;
            GroundUnit current = null;
            System.Action<UnitWeapon, CombatProjectile> onLaunch = (w, p) =>
            {
                GroundUnit sh = w.GetComponent<GroundUnit>();
                shots++;
                fired.Add(sh);
                float err = HullError(sh, p.TargetUnit != null ? p.TargetUnit : current);
                worstErr = Mathf.Max(worstErr, err);
                if (err > t28.aimToleranceDegrees + 0.5f) unaligned++;
            };
            foreach (GroundUnit sh in shooters) sh.Weapon.ShotLaunched += onLaunch;
            float maxOverlap = 0f;
            string worst = "none";
            var perCycle = new List<float>();
            VehicleHullSpacing.ResetCounters();
            try
            {
                for (int cycle = 0; cycle < 3; cycle++)
                {
                    float cycleMax = 0f;
                    foreach (float b in bearings)
                    {
                        Vector3 dir = Quaternion.Euler(0f, b, 0f) * Vector3.forward;
                        current = Target(centre + dir * (0.6f * range));
                        fired.Clear();
                        for (float t = 0f; t < 30f && fired.Count < shooters.Count; t += Dt)
                        {
                            UnitSystemDriver.Tick(Dt);
                            float o = MaxOverlap(units, (x, y) => shooters.Contains(x) || shooters.Contains(y), out string what);
                            if (o > maxOverlap) { maxOverlap = o; worst = $"cycle {cycle} bearing {b}: {what}"; }
                            foreach (GroundUnit sh in shooters) cycleMax = Mathf.Max(cycleMax, Vector3.Distance(homes[sh], Flat(sh.transform.position)));
                        }

                        Assert.AreEqual(shooters.Count, fired.Count, $"{label} cycle {cycle} bearing {b}: every T28 completed its aim and fired; " +
                            string.Join("; ", shooters.Select(sh => $"{sh.name} yaw {sh.transform.eulerAngles.y:0.0} err {HullError(sh, current):0.0} displaced {sh.Mover.AimDisplacement:0.000} held {sh.Mover.HullBlockedSeconds:0.0}s")));
                        LandInFlightOnly();
                        current.Health.TakeDamage(1e9f, null); // the target is destroyed: the next one appears elsewhere
                        UnitSystemDriver.Tick(Dt);
                    }

                    perCycle.Add(cycleMax);
                }
            }
            finally { foreach (GroundUnit sh in shooters) sh.Weapon.ShotLaunched -= onLaunch; }

            for (float t = 0f; t < 5f; t += Dt) UnitSystemDriver.Tick(Dt);
            float rest = shooters.Max(sh => Vector3.Distance(homes[sh], Flat(sh.transform.position)));
            float settledOverlap = MaxOverlap(units, (a, b) => true, out string settledWhat);
            Debug.Log($"[Safeguards] {label}: {shots} shots, {unaligned} unaligned (worst hull error {worstErr:0.00} deg, tolerance {t28.aimToleranceDegrees}); " +
                      $"max displacement per cycle {string.Join(" / ", perCycle.Select(v => v.ToString("0.000")))} (cap {cap:0.000} = {cap / s0.HullSize.y:P0} of the hull length); " +
                      $"max overlap {maxOverlap:0.000} ({worst}); after the targets are gone {rest:0.000} from the spot; nudges {VehicleHullSpacing.Nudges}");
            Assert.AreEqual(0, unaligned, label + ": every shot left aligned");
            Assert.LessOrEqual(maxOverlap, 0.001f, label + ": no hull overlap while aiming: " + worst);
            Assert.AreEqual(0f, settledOverlap, label + ": none afterwards: " + settledWhat);
            Assert.LessOrEqual(perCycle.Max(), cap + 1e-3f, label + ": lateral adjustment within the cap");
            Assert.LessOrEqual(perCycle[2], perCycle[0] + 1e-3f, label + ": no accumulation over repeated target changes");
            Assert.LessOrEqual(rest, 0.02f, label + ": back on its formation spot once it has no target");
            foreach (KeyValuePair<GroundUnit, Vector3> kv in neighbourStart)
                Assert.AreEqual(0f, Vector3.Distance(kv.Value, kv.Key.transform.position), 1e-4f, label + ": " + kv.Key.name + " (neighbour) never moved");
        }

        private List<GroundUnit> Formation(IList<UnitDefinition> kinds, out GroupFormation.Spacing sp)
        {
            var probes = kinds.Select((k, i) => Spawn(k, BaseController.PlayerOwnerId, new Vector3(i * 10f, 0f, -200f), 0f)).ToList();
            sp = GroupFormation.SpacingFor(probes);
            foreach (GroundUnit u in probes) u.Remove();
            var units = new List<GroundUnit>();
            for (int k = 0; k < kinds.Count; k++)
            {
                Vector2 o = GroupFormation.SlotOffset(kinds.Count, k, sp);
                GroundUnit u = Spawn(kinds[k], BaseController.PlayerOwnerId, new Vector3(o.x, 0f, o.y), 0f);
                u.Weapon.enabled = false;
                units.Add(u);
            }

            return units;
        }

        [Test]
        public void T28Group_AllThreeAimFromTheirSlots_CappedNudge_NoOverlap_AlignedShots_NoDrift_ReturnToSlots()
        {
            UnitDefinition t28 = Load(T28Path);
            List<GroundUnit> units = Formation(new[] { t28, t28, t28 }, out GroupFormation.Spacing sp);
            Debug.Log($"[Safeguards] T28 group layout: lateral {sp.lateral:0.000}; slots {string.Join(" ", units.Select(u => Flat(u.transform.position).ToString("F2")))}");
            foreach (GroundUnit u in units) u.Weapon.enabled = true;
            AimScenario("T28 group of three", units, units, t28);
        }

        [Test]
        public void T28_InAMixedFormation_AimsBesideNeighbours_CappedNudge_NoOverlap_NeighboursStill()
        {
            UnitDefinition t28 = Load(T28Path);
            var kinds = new List<UnitDefinition> { Load(TigerPath), Load(KingTigerPath), Load(Pz4Path), Load(ShermanPath), t28, Load(TigerPath), Load(Pz4Path), Load(KingTigerPath), Load(ShermanPath) };
            List<GroundUnit> units = Formation(kinds, out _);
            Vector3 mid = units.Aggregate(Vector3.zero, (a, u) => a + u.transform.position) / units.Count;
            // The T28 goes to the slot nearest the middle (most neighbours around it).
            GroundUnit inner = units.OrderBy(u => Vector3.Distance(Flat(u.transform.position), Flat(mid))).First();
            GroundUnit t = units[4];
            Vector3 pi = inner.transform.position, pt = t.transform.position;
            inner.transform.position = pt;
            t.transform.position = pi;
            Assert.AreEqual(0f, MaxOverlap(units, (a, b) => true, out string swapped), "swapped layout clear: " + swapped);
            t.Weapon.enabled = true;
            AimScenario("T28 among mixed neighbours", units, new List<GroundUnit> { t }, t28);
        }

        private static void LandInFlightOnly()
        {
            for (int i = 0; i < 250 && CombatProjectiles.Active.Count > 0; i++) UnitSystemDriver.Tick(0.02f);
        }

        private static Vector3 Flat(Vector3 v) { v.y = 0f; return v; }

        // ------------------------------------------------------------------ deployment

        [Test]
        public void CrowdedDeployment_SeveralMixedGroups_NoOverlap_ParkedUnmoved_GateFlows_ThenNormalHullRule()
        {
            UnitDefinition pz4 = Load(Pz4Path), sherman = Load(ShermanPath), tiger = Load(TigerPath), king = Load(KingTigerPath);
            AllowAtTank(pz4, sherman, tiger, king);
            BaseController home = NewBase("Tank");
            var order = new (UnitDefinition d, int n)[] { (pz4, 12), (sherman, 5), (tiger, 4), (king, 3), (pz4, 3) };
            int total = 0;
            foreach ((UnitDefinition d, int k) in order)
            {
                foreach (UnitCost c in d.costs) Grant(c.resource, c.amount * k);
                Queue(home, d, k);
                total += k;
            }

            BaseUnitProduction line = UnitProductionRules.GetQueue(home);
            var readyAt = new Dictionary<GroundUnit, Vector3>();
            float mixOverlap = 0f;
            string mixWhat = "none";
            float deployOverlap = 0f, readyOverlap = 0f, atReady = 0f, parkedDrift = 0f, longestWait = 0f, wait = 0f;
            string deployWhat = "none", readyWhat = "none", atReadyWhat = "none", driftWhat = "none";
            int deployed = 0, notUnderRule = 0;
            float t = 0f;
            for (; t < 1500f; t += Dt)
            {
                int c = line.Count > 0 ? line.Tick(System.Math.Max(Dt, line.CurrentRemainingSeconds)) : 0;
                deployed += c;
                wait = c > 0 || line.Count == 0 ? 0f : wait + Dt;
                longestWait = Mathf.Max(longestWait, wait);
                UnitSystemDriver.Tick(Dt);
                List<GroundUnit> all = Alive();
                float o = MaxOverlap(all, (a, b) => a.State == UnitState.Deploying && b.State == UnitState.Deploying, out string w);
                if (o > deployOverlap) { deployOverlap = o; deployWhat = $"t={t:0.00} {w}"; }
                o = MaxOverlap(all, (a, b) => a.State != b.State, out w);
                if (o > mixOverlap) { mixOverlap = o; mixWhat = $"t={t:0.00} {w}"; }
                o = MaxOverlap(all, (a, b) => a.State == UnitState.Ready && b.State == UnitState.Ready, out w);
                if (o > readyOverlap) { readyOverlap = o; readyWhat = $"t={t:0.00} {w}"; }
                foreach (GroundUnit u in all)
                {
                    if (u.State != UnitState.Ready) continue;
                    if (!readyAt.TryGetValue(u, out Vector3 p0))
                    {
                        readyAt.Add(u, u.transform.position);
                        if (!VehicleHullSpacing.Applies(u)) notUnderRule++;
                        float worstHere = all.Where(v => v != u).Select(v => HullClearanceTests.Overlap(u, v)).DefaultIfEmpty(0f).Max();
                        if (worstHere > atReady) { atReady = worstHere; atReadyWhat = $"t={t:0.00} {u.Definition.displayName}#{u.Serial}"; }
                        continue;
                    }

                    float drift = Vector3.Distance(Flat(p0), Flat(u.transform.position));
                    if (drift > parkedDrift) { parkedDrift = drift; driftWhat = $"t={t:0.00} {u.Definition.displayName}#{u.Serial} moved {drift:0.000} while parked"; }
                }

                if (line.Count == 0 && all.All(u => u.State == UnitState.Ready)) break;
            }

            Debug.Log($"[Safeguards] crowded deployment: {deployed}/{total} deployed in {t:0.0} s, {TroopGroups.Groups.Count} groups; longest gate wait {longestWait:0.0} s; " +
                      $"overlap between deploying vehicles {deployOverlap:0.000} ({deployWhat}); deploying vs parked {mixOverlap:0.000} ({mixWhat}); between ready vehicles {readyOverlap:0.000} ({readyWhat}); " +
                      $"at the moment of becoming ready {atReady:0.000} ({atReadyWhat}); parked drift {parkedDrift:0.0000} ({driftWhat})");
            Assert.AreEqual(total, deployed, "production continued: every order deployed");
            Assert.AreEqual(0, line.Count, "queue empty");
            Assert.AreEqual(total, readyAt.Count, "every vehicle finished deploying");
            Assert.AreEqual(0, notUnderRule, "every vehicle is under the normal hull rule from the moment it is ready");
            Assert.GreaterOrEqual(TroopGroups.Groups.Count, 5, "several groups deployed through the one gate");
            Assert.Less(longestWait, 60f, "the gate never stalled");
            Assert.LessOrEqual(deployOverlap, 0.001f, "no overlap between deploying vehicles: " + deployWhat);
            Assert.LessOrEqual(mixOverlap, 0.001f, "no overlap between a deploying and a parked vehicle: " + mixWhat);
            Assert.LessOrEqual(readyOverlap, 0.001f, "no overlap between ready vehicles: " + readyWhat);
            Assert.LessOrEqual(atReady, 0.001f, "each vehicle leaves deployment clear of every hull: " + atReadyWhat);
            Assert.LessOrEqual(parkedDrift, 1e-4f, "newly deployed troops never pushed a parked vehicle: " + driftWhat);

            // Transition: the deployed groups now march off together under the normal hull rule.
            Assert.IsTrue(UnitDeployment.TryGetExitRoute(home, pz4, out TroopExitRoute route));
            var sel = new GameObject("Test Unit Selection").AddComponent<UnitSelectionController>();
            created.Add(sel.gameObject);
            int gi = 0;
            foreach (TroopGroups.Group g in TroopGroups.Groups.ToList())
            {
                sel.SelectGroup(g);
                Vector3 dest = route.exit + route.forward * 45f + route.right * ((gi++ - 2) * 14f);
                Assert.IsTrue(sel.CommandMove(dest), "march order for group " + gi);
            }

            float marchOverlap = 0f, settled = 0f;
            string marchWhat = "none";
            List<GroundUnit> field = Alive();
            for (float m = 0f; m < 240f && settled < 1f; m += Dt)
            {
                UnitSystemDriver.Tick(Dt);
                float o = MaxOverlap(field, (a, b) => true, out string w);
                if (o > marchOverlap) { marchOverlap = o; marchWhat = $"t={m:0.00} {w}"; }
                bool busy = field.Any(u => u.Mover.IsMoving || GroupMovement.FormationOf(u) != null);
                settled = busy ? 0f : settled + Dt;
            }

            Debug.Log($"[Safeguards] march-off after deployment: max overlap {marchOverlap:0.000} ({marchWhat}); settled {settled >= 1f}");
            Assert.GreaterOrEqual(settled, 1f, "every group arrived and settled");
            Assert.LessOrEqual(marchOverlap, 0.001f, "no overlap on the battlefield after deployment: " + marchWhat);
        }
    }
}
