using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Ironveil.Units.Tests
{
    /// <summary>
    /// Fix 8 (2026-12-18): normal fire never reaches beyond the firing range of an L1 base (Flak L1 band, 10); the special
    /// long-range engagements keep their full range. Every armed troop of the catalog, real weapons.
    /// </summary>
    public class NormalFiringRangeTests : UnitTestFixture
    {
        private const float Limit = 10f;
        private static readonly Vector3 Far = new Vector3(0f, 0f, 5000f);
        private static readonly UnitDomain[] Domains = { UnitDomain.Ground, UnitDomain.Helicopter, UnitDomain.Aircraft, UnitDomain.Rail, UnitDomain.Naval };

        /// <summary>The only engagements beyond the limit: (unitId's display name, domain) and their range.</summary>
        private static readonly Dictionary<(string, UnitDomain), float> Special = new Dictionary<(string, UnitDomain), float>
        {
            { ("Wirbelwind", UnitDomain.Helicopter), 16f },
            { ("Type 98 AA Tank", UnitDomain.Aircraft), 16f },
            { ("Panzerwerfer 42", UnitDomain.Rail), 20f },
            { ("M40 Gun Motor Carriage", UnitDomain.Naval), 20f },
        };

        private readonly Dictionary<UnitDomain, UnitDefinition> targets = new Dictionary<UnitDomain, UnitDefinition>();

        [TearDown]
        public void ForgetTargets() => targets.Clear();

        private static List<UnitDefinition> Armed => UnitCatalog.Load().units.Where(u => u.EngagesAnything).ToList();

        private GroundUnit Spawn(UnitDefinition d, string owner, Vector3 at)
        {
            GroundUnit u = Object.Instantiate(d.prefab, at, Quaternion.identity).GetComponent<GroundUnit>();
            created.Add(u.gameObject);
            u.Initialize(d, owner);
            return u;
        }

        /// <summary>A hostile that never shoots and survives everything, of the wanted domain.</summary>
        private GroundUnit Target(UnitDomain domain, Vector3 at)
        {
            if (!targets.TryGetValue(domain, out UnitDefinition d))
            {
                d = TestTroop("Range target " + domain, 1, 1f);
                d.domain = domain;
                d.armour = 1e7f;
                d.sightRangeSC = 0.01f;
                targets[domain] = d;
            }

            GroundUnit t = Spawn(d, "ENEMY_TEST", at);
            t.Weapon.enabled = false;
            t.Weapon.Configure(null, null, null); // no weapon of its own
            return t;
        }

        private static void Drop(params GroundUnit[] units)
        {
            foreach (GroundUnit u in units) if (u != null) Object.DestroyImmediate(u.gameObject);
            CombatProjectiles.Clear();
            UnitRegistry.Clear();
        }

        private static Vector3 Ahead(float d) => Far + new Vector3(0f, 0f, d);

        [Test]
        public void Limit_IsTheL1BaseRange_AndOnlyTheSpecialEngagementsExceedIt()
        {
            Assert.AreEqual(Limit, UnitCombatRules.NormalFiringRangeLimitSC);
            Assert.AreEqual(FlakLevelRanges.GetRangeSC(1).Maximum, UnitCombatRules.NormalFiringRangeLimitSC, "read from the Flak bands, no second value");
            var found = new Dictionary<(string, UnitDomain), float>();
            int capped = 0;
            foreach (UnitDefinition d in Armed)
            {
                foreach (UnitDomain domain in Domains.Where(d.Engages))
                {
                    float range = d.WeaponRangeSCAgainst(domain);
                    if (range > Limit) found[(d.displayName, domain)] = range;
                    if (!d.HasSpecialRangeAgainst(domain))
                        Assert.AreEqual(Mathf.Min(d.weaponRangeSC, Limit), range, $"{d.displayName} vs {domain}: normal, shorter ranges unchanged");
                    Assert.LessOrEqual(d.AcquisitionRangeUnityAgainst(domain), d.WeaponRangeUnityAgainst(domain), $"{d.displayName} vs {domain}: acquires nothing it may not fire at");
                }

                if (d.weaponRangeSC > Limit && d.Engages(UnitDomain.Ground)) capped++;
            }

            CollectionAssert.AreEquivalent(Special, found);
            Assert.Greater(capped, 0, "troops with a longer specified range exist (the reported case)");
        }

        [Test]
        public void EveryTroop_EveryTargetKind_FiresUpToItsRange_AndNeitherAcquiresNorFiresBeyond()
        {
            foreach (UnitDefinition d in Armed)
            {
                foreach (UnitDomain domain in Domains.Where(d.Engages))
                {
                    string n = $"{d.displayName} vs {domain}";
                    float range = d.WeaponRangeUnityAgainst(domain);

                    // Just outside: not acquired, not fired at; the firing check itself refuses it.
                    GroundUnit gun = Spawn(d, BaseController.PlayerOwnerId, Far);
                    GroundUnit t = Target(domain, Ahead(range + 0.05f));
                    Run(2f, 0.05f);
                    Assert.IsNull(gun.Weapon.Target, n + ": not acquired beyond its firing range");
                    Assert.IsFalse(gun.Weapon.InWeaponRange(t), n);
                    Assert.AreEqual(0, gun.Weapon.ShotsFired, n);
                    Drop(gun, t);
                    if (!d.CanFire) continue;

                    // Exactly at the boundary: inclusive, as before. On an attack order (some see less far than they shoot).
                    gun = Spawn(d, BaseController.PlayerOwnerId, Vector3.zero);
                    t = Target(domain, new Vector3(0f, 0f, range));
                    Assert.IsTrue(gun.Weapon.InWeaponRange(t), n + ": boundary inclusive");
                    Assert.IsTrue(gun.Weapon.SetForcedTarget(t), n);
                    Run(3f, 0.05f);
                    Assert.Greater(gun.Weapon.ShotsFired, 0, n + ": fires at its range");
                    Drop(gun, t);
                }
            }
        }

        [Test]
        public void AttackOrder_ClosesToTheLimit_BeforeTheFirstShot()
        {
            foreach (UnitDefinition d in Armed.Where(u => u.Engages(UnitDomain.Ground) && u.CanFire && u.weaponRangeSC > Limit))
            {
                GroundUnit gun = Spawn(d, BaseController.PlayerOwnerId, Far);
                GroundUnit t = Target(UnitDomain.Ground, Ahead(d.weaponRangeSC + 1f));
                Assert.IsTrue(gun.CommandAttack(t));
                for (int i = 0; i < 1200 && gun.Weapon.ShotsFired == 0; i++)
                {
                    UnitSystemDriver.Tick(0.05f);
                    float dist = Vector3.Distance(gun.transform.position, t.transform.position);
                    if (gun.Weapon.ShotsFired > 0) Assert.LessOrEqual(dist, Limit + 0.1f, d.displayName + ": first shot within the L1 range");
                }

                Assert.Greater(gun.Weapon.ShotsFired, 0, d.displayName + ": still closes in and fires");
                Drop(gun, t);
            }
        }

        [Test]
        public void Flaks_AreNormalTargets_ForEveryTroopThatCanAttackThem()
        {
            BaseController b = NewBase("Tank", 0f, Vector3.zero);
            b.SetOwner(BaseController.NpcEnemyOwnerId);
            FlakHealth flak = BaseCombatState.For(b).Flaks.First();
            Vector3 f = flak.transform.position;
            Vector3 away = new Vector3(f.x, 0f, f.z).normalized;
            FlakFireControl.Enabled = false;
            try
            {
                int n = 0;
                foreach (UnitDefinition d in Armed.Where(UnitCombatRules.CanAttackBases))
                {
                    n++;
                    float range = Mathf.Min(d.weaponRangeSC, Limit);
                    GroundUnit gun = Spawn(d, BaseController.PlayerOwnerId, new Vector3(f.x, 0f, f.z) + away * (range + 0.05f));
                    Assert.AreEqual(range, gun.Weapon.FlakWeaponRange, 1e-4f, d.displayName);
                    Assert.IsFalse(gun.Weapon.InWeaponRange(flak), d.displayName);
                    Run(1.5f, 0.05f);
                    Assert.IsNull(gun.Weapon.FlakTarget, d.displayName + ": Flak not acquired beyond its firing range");
                    Assert.AreEqual(0, gun.Weapon.ShotsFired, d.displayName);
                    gun.transform.position -= away * 0.1f;
                    Assert.IsTrue(gun.Weapon.InWeaponRange(flak), d.displayName + ": just inside");
                    Drop(gun);
                }

                Assert.Greater(n, 0);
            }
            finally { FlakFireControl.Enabled = true; }
        }

        [Test]
        public void MovingTarget_IsEngagedOnlyWhileInsideTheRange()
        {
            UnitDefinition comet = Armed.Single(u => u.displayName == "Comet"); // specified 12, sight 13
            UnitDefinition type98 = Armed.Single(u => u.displayName == "Type 98 AA Tank"); // special 16
            foreach ((UnitDefinition d, UnitDomain domain, float range) in new[] { (comet, UnitDomain.Ground, Limit), (type98, UnitDomain.Aircraft, 16f) })
            {
                GroundUnit gun = Spawn(d, BaseController.PlayerOwnerId, Far);
                GroundUnit t = Target(domain, Ahead(range + 3f));
                int inside = 0;
                for (int i = 0; i < 800; i++)
                {
                    // In from +3 to -3 and out again, 0.3 units per second x 2.
                    float k = i < 400 ? i / 400f : (800 - i) / 400f;
                    t.transform.position = Ahead(range + 3f - 6f * k);
                    float dist = Vector3.Distance(gun.transform.position, t.transform.position);
                    int before = gun.Weapon.ShotsFired;
                    UnitSystemDriver.Tick(0.05f);
                    int shots = gun.Weapon.ShotsFired - before;
                    if (dist > range) Assert.AreEqual(0, shots, $"{d.displayName}: no shot at {dist:0.00}");
                    else inside += shots;
                    if (dist > range + 0.001f) Assert.IsNull(gun.Weapon.Target, $"{d.displayName}: no target at {dist:0.00}");
                }

                Assert.Greater(inside, 0, d.displayName + ": fires while the target is inside");
                Drop(gun, t);
            }
        }

        [Test]
        public void HostileBeyondTheRange_DoesNotKeepATroopFromAFlakInRange()
        {
            BaseController b = NewBase("Tank", 0f, Vector3.zero);
            b.SetOwner(BaseController.NpcEnemyOwnerId);
            Vector3 f = BaseCombatState.For(b).Flaks.First().transform.position;
            Vector3 away = new Vector3(f.x, 0f, f.z).normalized;
            UnitDefinition comet = Armed.Single(u => u.displayName == "Comet");
            Vector3 at = new Vector3(f.x, 0f, f.z) + away * 6f;
            FlakFireControl.Enabled = false;
            try
            {
                GroundUnit gun = Spawn(comet, BaseController.PlayerOwnerId, at);
                Target(UnitDomain.Ground, at + away * 11.5f); // within sight 13, beyond the range
                Run(3f, 0.05f);
                Assert.IsNull(gun.Weapon.Target);
                Assert.IsNotNull(gun.Weapon.FlakTarget);
                Assert.Greater(gun.Weapon.ShotsFired, 0);
            }
            finally { FlakFireControl.Enabled = true; }
        }
    }
}
