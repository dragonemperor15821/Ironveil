using System.Linq;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Ironveil.Units.Tests
{
    /// <summary>
    /// The aiming measurement of TankDestroyerGameplayPlayModeTests on fixed ground: all four tank destroyers, hull flat and
    /// tilted, targets all round, level with the hull and below it. Every first shot (the turret has just come within
    /// tolerance: the worst case) is within the game's 2 degrees, measured in the hull's frame.
    /// </summary>
    public class TankDestroyerSlopeAimTests : UnitTestFixture
    {
        private static readonly string[] Names = { "M18 Hellcat", "M10 Wolverine", "Jagdpanzer IV", "Jagdtiger" };

        private static float FlatError(GroundUnit u, GroundUnit t)
        {
            Vector3 a = u.Turret.Muzzle.forward, b = t.AimPoint - u.Turret.Muzzle.position;
            a.y = b.y = 0f;
            return Vector3.Angle(a, b);
        }

        private GroundUnit Make(UnitDefinition d, Vector3 at, string owner)
        {
            GroundUnit u = Object.Instantiate(d.prefab, at, Quaternion.identity).GetComponent<GroundUnit>();
            created.Add(u.gameObject);
            u.Initialize(d, owner);
            return u;
        }

        private static UnitDefinition Find(string name) => UnitCatalog.Load().units.Single(u => u.displayName == name);

        [Test]
        public void EveryFirstShot_IsWithinTheGamesTolerance_FlatAndSloped([ValueSource(nameof(Names))] string name, [Values(0f, 4f, 8f, 12f)] float tilt)
        {
            UnitDefinition d = Find(name);
            Assert.AreEqual(2f, d.aimToleranceDegrees, "the game's tolerance");
            UnitDefinition dummy = TestTroop("Slope target", 1, 1f);
            dummy.armour = 1e7f;
            int shots = 0;
            float worst = 0f, worstFlat = 0f;
            foreach (float height in new[] { 0f, -0.8f })
                for (int axis = 0; axis < 360; axis += 45)
                    for (int bearing = 15; bearing < 360; bearing += 45)
                    {
                        Vector3 at = new Vector3(500f, 0f, 500f), offset = Quaternion.Euler(0f, bearing, 0f) * Vector3.forward * 6f + Vector3.up * height;
                        Quaternion slope = Quaternion.AngleAxis(tilt, Quaternion.Euler(0f, axis, 0f) * Vector3.right);
                        GroundUnit gun = Make(d, at, BaseController.PlayerOwnerId), target = Make(dummy, at + offset, BaseController.NpcEnemyOwnerId);
                        target.Weapon.enabled = false;
                        bool fired = false;
                        gun.Weapon.ShotLaunched += (w, p) =>
                        {
                            if (fired) return;
                            fired = true;
                            Assert.AreEqual(tilt, Vector3.Angle(gun.Turret.Turret.parent.up, Vector3.up), 0.1f, "the hull lies on the slope");
                            worst = Mathf.Max(worst, TankDestroyerGameplayPlayModeTests.MuzzleError(gun, target));
                            worstFlat = Mathf.Max(worstFlat, FlatError(gun, target));
                        };
                        for (int i = 0; i < 400 && !fired; i++)
                        {
                            gun.Mover.TiltRoot.localRotation = slope;
                            target.transform.position = at + offset;
                            UnitSystemDriver.Tick(0.016f);
                        }

                        if (fired) shots++;
                        gun.Remove();
                        target.Remove();
                        CombatProjectiles.Clear();
                        UnitRegistry.Clear();
                    }

            Debug.Log($"[Slope aim] {name}, {tilt} deg: {shots} first shots, worst in the hull frame {worst:0.00}, on the flat plane {worstFlat:0.00}");
            Assert.AreEqual(128, shots, "it fires in every direction");
            Assert.LessOrEqual(worst, d.aimToleranceDegrees + TankDestroyerGameplayPlayModeTests.AimEpsilon);
            if (tilt >= 8f) Assert.Greater(worstFlat, 2.5f, "why the flat plane is the wrong reference: the old limit fails for correct shots");
        }

        /// <summary>The measurement is not blind: a turret turned away from its target is seen, flat and sloped.</summary>
        [Test]
        public void AMisalignedTurret_IsDetected([Values(0f, 10f)] float tilt, [Values(-5f, -2.5f, 2.5f, 5f)] float off)
        {
            GroundUnit gun = Make(Find("M18 Hellcat"), Vector3.zero, BaseController.PlayerOwnerId);
            GroundUnit target = Make(def, new Vector3(4f, 0f, 5f), BaseController.NpcEnemyOwnerId);
            gun.Mover.TiltRoot.localRotation = Quaternion.AngleAxis(tilt, Vector3.right);
            gun.Turret.Turret.localRotation = Quaternion.Euler(0f, gun.Turret.DesiredLocalYaw(target.AimPoint) + off, 0f);
            Assert.AreEqual(Mathf.Abs(off), TankDestroyerGameplayPlayModeTests.MuzzleError(gun, target), 0.05f);
        }
    }
}
