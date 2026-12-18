using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Ironveil.Units.Tests
{
    /// <summary>
    /// Fix 8, balance correction (2026-12-19): whether a troop may fire at a base's Flak depends on its distance to that FLAK
    /// only (at most 10), never on its distance to the base centre. Every base type, every Flak position, single troops
    /// and groups; every shot checked.
    /// </summary>
    public class FlakFiringDistanceTests : UnitTestFixture
    {
        private const float Limit = 10f;
        private static readonly string[] Types = { "Tank", "Heli", "Air", "Naval", "Rail", "Heli Naval", "Heli Rail", "Air Naval", "Air Rail" };
        private readonly List<string> bad = new List<string>();
        private int shots, shotsFromOutside;

        [SetUp]
        public void SetUpDistance()
        {
            FlakFireControl.Enabled = false; // the attackers must survive: their own fire is the subject
            GroupMovement.Clear();
            GroupBaseAttack.Clear();
            bad.Clear();
            shots = shotsFromOutside = 0;
        }

        [TearDown]
        public void TearDownDistance()
        {
            FlakFireControl.Enabled = true;
            GroupBaseAttack.Clear();
            GroupMovement.Clear();
        }

        private static float Flat(Vector3 a, Vector3 b) => BaseCombatState.FlatDistance(a, b);
        private static Vector3 Around(Vector3 c, float degrees, float d) => c + Quaternion.Euler(0f, degrees, 0f) * Vector3.forward * d;
        private static UnitDefinition Unit(string name) => UnitCatalog.Load().units.Single(u => u.displayName == name);

        private BaseCombatState Enemy(string type, Vector3 at, bool allFlaks)
        {
            BaseController b = NewBase(type, 0f, at);
            if (allFlaks)
            {
                BaseFlakDefence defence = BaseConstruction.GetDefence(b);
                BuildingDefinition flak = settings.BuildingCatalog.Get(BuildingType.Flak);
                for (int i = 0; i < 40 && defence.FreeCount > 0; i++) defence.Construct(flak, defence.FlakLevel);
                Assert.AreEqual(0, defence.FreeCount, type + ": every Flak position built");
            }

            b.SetOwner(BaseController.NpcEnemyOwnerId);
            return BaseCombatState.For(b);
        }

        private GroundUnit Spawn(UnitDefinition d, Vector3 at, float yaw = 0f)
        {
            GroundUnit u = Object.Instantiate(d.prefab, at, Quaternion.Euler(0f, yaw, 0f)).GetComponent<GroundUnit>();
            created.Add(u.gameObject);
            u.Initialize(d, BaseController.PlayerOwnerId);
            u.Weapon.ShotLaunched += (w, p) =>
            {
                shots++;
                if (p.TargetFlak == null) return;
                float gun = Flat(u.transform.position, p.TargetFlak.transform.position);
                if (Flat(u.transform.position, p.TargetFlak.Base.transform.position) > Limit) shotsFromOutside++;
                if (gun > Mathf.Min(Limit, d.weaponRangeSC) + 1e-3f) bad.Add($"{d.displayName}: shot from {gun:0.00}");
            };
            return u;
        }

        private void Drop(params GroundUnit[] units)
        {
            foreach (GroundUnit u in units) if (u != null) Object.DestroyImmediate(u.gameObject);
            CombatProjectiles.Clear();
            UnitRegistry.Clear();
        }

        [Test]
        public void EveryBaseType_EveryFlakPosition_OnlyTheDistanceToTheFlakCounts([ValueSource(nameof(Types))] string type)
        {
            BaseCombatState s = Enemy(type, new Vector3(50f, 0f, 70f), true);
            Vector3 c = s.transform.position;
            GroundUnit gun = Spawn(Unit("Panzer IV"), c + Vector3.right * 40f); // range 10
            foreach (FlakHealth f in s.Flaks)
            {
                Vector3 outward = f.transform.position - c;
                outward.y = 0f;
                outward.Normalize();
                Vector3 at = f.transform.position;
                gun.transform.position = at + outward * (Limit - 0.01f);
                Assert.Greater(Flat(gun.transform.position, c), Limit + 1f, f.SlotId + ": well outside 10 of the base centre");
                Assert.IsTrue(gun.Weapon.InWeaponRange(f), f.SlotId + ": Flak in range");
                gun.transform.position = at + outward * (Limit + 0.05f);
                Assert.IsFalse(gun.Weapon.InWeaponRange(f), f.SlotId + ": Flak out of range");
            }
        }

        [Test]
        public void OutsideTenOfTheCentre_FlakInRange_IsAcquiredAndFiredAt_BeyondItIsNot([ValueSource(nameof(Types))] string type)
        {
            BaseCombatState s = Enemy(type, Vector3.zero, true);
            UnitDefinition d = Unit("Panzer IV");
            foreach (FlakHealth f in s.Flaks.Where((x, i) => i % 7 == 0).ToList())
            {
                Vector3 outward = new Vector3(f.transform.position.x, 0f, f.transform.position.z).normalized;
                GroundUnit gun = Spawn(d, outward * 25f);
                // Out to where every Flak is beyond 10: neither acquired nor fired at.
                float r = 10f;
                while (s.Flaks.Any(x => Flat(x.transform.position, outward * r) <= Limit)) r += 0.05f;
                gun.transform.position = outward * (r + 0.05f);
                Run(2f, 0.05f);
                Assert.IsNull(gun.Weapon.FlakTarget, f.SlotId + ": not acquired beyond 10");
                Assert.AreEqual(0, gun.Weapon.ShotsFired, f.SlotId);
                gun.transform.position = outward * (r - 0.2f);
                Assert.Greater(r - 0.2f, Limit + 1f);
                Run(4f, 0.05f);
                Assert.Greater(gun.Weapon.ShotsFired, 0, f.SlotId + ": acquired by itself and fired at from outside 10 of the centre");
                Drop(gun);
            }

            Assert.Greater(shotsFromOutside, 0);
            CollectionAssert.IsEmpty(bad);
        }

        [Test]
        public void AttackOrder_SingleTroop_ClosesToWeaponRange_ThenFires([ValueSource(nameof(Types))] string type)
        {
            BaseCombatState s = Enemy(type, Vector3.zero, false);
            foreach (string name in new[] { "Panzer IV", "Tetrarch", "Karl-Gerät", "Wespe" })
            {
                UnitDefinition d = UnitCatalog.Load().units.Single(u => u.displayName == name);
                if (!UnitCombatRules.CanAttackBases(d)) continue;
                for (int bearing = 0; bearing < 360; bearing += 60)
                {
                    foreach (float start in new[] { 25f, Limit + 0.5f })
                    {
                        GroundUnit gun = Spawn(d, Around(Vector3.zero, bearing, start), bearing + 180f);
                        Assert.IsTrue(gun.CommandAttackBase(s), name);
                        for (int i = 0; i < 2400 && gun.Weapon.ShotsFired == 0; i++) UnitSystemDriver.Tick(0.05f);
                        Assert.Greater(gun.Weapon.ShotsFired, 0, $"{name} from {bearing}, {start}: approached and fired");
                        Drop(gun);
                        foreach (FlakHealth f in s.Flaks) Assert.IsFalse(f.IsDestroyed);
                    }
                }
            }

            CollectionAssert.IsEmpty(bad);
        }

        [Test]
        public void GroupAttack_EveryVehicleFires_WithinWeaponRangeOfItsFlak([ValueSource(nameof(Types))] string type)
        {
            foreach ((string name, int count) in new[] { ("Panzer IV", 5), ("Wespe", 27) })
            {
                UnitDefinition d = Unit(name);
                foreach (int bearing in new[] { 0, 90, 200 })
                {
                    BaseCombatState s = Enemy(type, Vector3.zero, false);
                    Vector3 from = Around(Vector3.zero, bearing, 28f);
                    var units = new List<GroundUnit>();
                    for (int i = 0; i < count; i++)
                        units.Add(Spawn(d, from + new Vector3((i % 6 - 2.5f) * 0.9f, 0f, (i / 6) * 1.1f), bearing + 180f));
                    string n = $"{count} {name} from {bearing}";
                    Assert.AreEqual(count, GroupBaseAttack.Begin(units, s), n + ": all ordered " + string.Join(";", GroupBaseAttack.LastFailures.Select(x => x.reason)));
                    for (int i = 0; i < 2400 && units.Any(u => u.Weapon.ShotsFired == 0) && s.HasAttackableFlak; i++) UnitSystemDriver.Tick(0.05f);
                    Assert.AreEqual(0, units.Count(u => u.Weapon.ShotsFired == 0 && s.HasAttackableFlak), n + ": nobody is left unable to fire");
                    GroupBaseAttack.Clear();
                    GroupMovement.Clear();
                    Drop(units.ToArray());
                    Object.DestroyImmediate(s.gameObject);
                    GroundNavigation.InvalidateObstacles();
                }
            }

            CollectionAssert.IsEmpty(bad);
            Assert.Greater(shotsFromOutside, 0, "no longer forced within 10 of the base centre");
        }

        [Test]
        public void FieldTargets_AreNotAffectedByANearbyBase()
        {
            Enemy("Tank", Vector3.zero, false);
            UnitDefinition d = Unit("Panzer IV");
            UnitDefinition dummy = TestTroop("Field target", 1, 1f);
            dummy.armour = 1e7f;
            GroundUnit gun = Spawn(d, new Vector3(0f, 0f, 21f));
            GroundUnit t = Object.Instantiate(dummy.prefab, new Vector3(0f, 0f, 11.5f), Quaternion.identity).GetComponent<GroundUnit>();
            created.Add(t.gameObject);
            t.Initialize(dummy, BaseController.NpcEnemyOwnerId);
            t.Weapon.enabled = false;
            t.Weapon.Configure(null, null, null);
            Run(4f, 0.05f);
            Assert.AreSame(t, gun.Weapon.Target, "21 from the base centre, 9.5 from the target");
            Assert.Greater(gun.Weapon.ShotsFired, 0);
        }
    }
}
