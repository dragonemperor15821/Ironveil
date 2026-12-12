using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Ironveil.Units.Tests
{
    /// <summary>
    /// Procedural animation of the five Row 3 troops (VehicleAnimator, 2026-12-03) on their REAL prefabs: idle stability,
    /// forward and reverse movement, turning, turret traverse and aim, firing recoil and the return to idle, the distance
    /// LOD and zero per-tick allocations. Wheel spin exists only where the model has separate wheels (Breda 501); the
    /// four tracked tanks have fused track + road-wheel shells and are checked to have none.
    /// </summary>
    public class VehicleAnimationTests : UnitTestFixture
    {
        private static readonly string[] Paths =
        {
            "Assets/Data/Units/WW2/Light Tanks/Panzerkampfwagen 35t.asset",
            "Assets/Data/Units/WW2/Light Tanks/BT-7.asset",
            "Assets/Data/Units/WW2/Light Tanks/T-70.asset",
            "Assets/Data/Units/WW2/Light Tanks/Tetrarch.asset",
            "Assets/Data/Units/WW2/Light Troops/Breda 501.asset",
        };

        [SetUp, TearDown]
        public void ResetViewer() => VehicleAnimator.ClearView();

        private static IEnumerable<UnitDefinition> All() => Paths.Select(p => AssetDatabase.LoadAssetAtPath<UnitDefinition>(p));

        private GroundUnit Spawn(UnitDefinition d, Vector3 at, string owner = BaseController.PlayerOwnerId)
        {
            GameObject go = Object.Instantiate(d.prefab, at, Quaternion.identity);
            created.Add(go);
            GroundUnit u = go.GetComponent<GroundUnit>();
            u.Initialize(d, owner);
            return u;
        }

        /// <summary>Moves the root like GroundMover does (position + yaw), then ticks the animator.</summary>
        private static void Step(GroundUnit u, float forward, float yawDegrees, float dt = 0.02f)
        {
            Transform t = u.transform;
            t.rotation = Quaternion.Euler(0f, t.eulerAngles.y + yawDegrees, 0f);
            t.position += t.forward * forward;
            u.Animator.Tick(dt);
        }

        private static string Pose(VehicleAnimator a)
        {
            var parts = new List<Transform> { a.Hull, a.RunningGear, a.Gun };
            for (int i = 0; i < a.WheelCount; i++) parts.Add(a.Wheel(i));
            return string.Join("|", parts.Select(p => p.localPosition.ToString("F6") + p.localRotation.ToString("F6")));
        }

        [Test]
        public void Prefabs_AllFive_HaveOneAnimator_BoundToTheirOwnParts_WheelsOnlyOnTheBreda()
        {
            foreach (UnitDefinition d in All())
            {
                VehicleAnimator[] animators = d.prefab.GetComponentsInChildren<VehicleAnimator>(true);
                Assert.AreEqual(1, animators.Length, d.displayName + ": exactly one animation system");
                Assert.AreEqual(0, d.prefab.GetComponentsInChildren<Animator>(true).Length, d.displayName + ": no Animator (no clips/rig exist)");
                VehicleAnimator a = animators[0];
                Assert.AreEqual("Hull", a.Hull.name); Assert.AreEqual("Running Gear", a.RunningGear.name); Assert.AreEqual("Gun", a.Gun.name);
                Assert.AreSame(d.prefab.GetComponent<TurretAimer>().Gun, a.Gun, d.displayName + ": recoils the gun the turret carries");
                bool breda = d.unitId == "breda501";
                Assert.AreEqual(!breda, a.IsTracked, d.displayName);
                Assert.AreEqual(breda ? 6 : 0, a.WheelCount, d.displayName + (breda ? ": six wheels" : ": tracked, no separate wheels in the model"));
                for (int i = 0; i < a.WheelCount; i++)
                {
                    Transform w = a.Wheel(i);
                    Assert.AreSame(a.RunningGear, w.parent, w.name);
                    Assert.Greater(w.GetComponent<MeshFilter>().sharedMesh.triangles.Length, 150, w.name + " has real wheel geometry");
                    Assert.Greater(a.WheelRadius(i), 0.03f, w.name); Assert.Less(a.WheelRadius(i), 0.08f, w.name);
                    // Each wheel sits at the bottom of the vehicle: its centre one radius above the ground (within a tolerance).
                    Assert.AreEqual(a.WheelRadius(i), d.prefab.transform.InverseTransformPoint(w.position).y, 0.02f, w.name + " touches the ground");
                }

                if (breda)
                {
                    Assert.AreEqual(3, Enumerable.Range(0, 6).Count(i => a.Wheel(i).name.StartsWith("Wheel L")), "three left wheels");
                    Assert.AreEqual(3, Enumerable.Range(0, 6).Count(i => a.Wheel(i).name.StartsWith("Wheel R")), "three right wheels");
                }
            }
        }

        [Test]
        public void Idle_NoMovement_PoseExactlyStable_NoWrites()
        {
            foreach (UnitDefinition d in All())
            {
                GroundUnit u = Spawn(d, new Vector3(0f, 0f, 0f));
                u.Weapon.enabled = false;
                string rest = Pose(u.Animator);
                Quaternion turret = u.Turret.Turret.localRotation;
                for (int i = 0; i < 300; i++) { u.Animator.Tick(0.02f); u.Turret.Tick(0.02f); }
                Assert.AreEqual(rest, Pose(u.Animator), d.displayName + ": idle pose unchanged after 6 s");
                Assert.AreEqual(turret, u.Turret.Turret.localRotation, d.displayName + ": turret stays forward with no target");
                Assert.IsTrue(u.Animator.IsAtRest);
                Object.DestroyImmediate(u.gameObject);
            }
        }

        [Test]
        public void Forward_Reverse_Turning_WheelsAndSuspension()
        {
            foreach (UnitDefinition d in All())
            {
                GroundUnit u = Spawn(d, Vector3.zero);
                u.Weapon.enabled = false;
                VehicleAnimator a = u.Animator;
                a.Tick(0.02f); // motion reference
                float speed = d.SpeedUnity;

                // Forward: wheels roll exactly distance / radius; the hull squats nose-up while speeding up, gear stays level.
                float maxPitch = 0f;
                for (int i = 0; i < 50; i++) { Step(u, speed * 0.02f, 0f); maxPitch = Mathf.Max(maxPitch, a.Pitch); }
                Assert.Greater(maxPitch, 0.2f, d.displayName + ": hull pitches nose-up when it moves off");
                Assert.LessOrEqual(maxPitch, 4.5f, d.displayName + ": subtle");
                Assert.AreEqual(Quaternion.identity, Quaternion.Inverse(u.transform.rotation) * a.RunningGear.rotation, d.displayName + ": running gear stays on the ground plane");
                for (int i = 0; i < a.WheelCount; i++)
                {
                    float expected = Mathf.Repeat(speed * 1f / a.WheelRadius(i) * Mathf.Rad2Deg, 360f);
                    Assert.AreEqual(0f, Mathf.DeltaAngle(expected, a.WheelAngle(i)), 0.5f, $"{a.Wheel(i).name}: rolled {speed:0.###} world units");
                }

                // Reverse (supported by the animator; GroundMover itself never reverses): the wheels roll backwards.
                float[] before = Enumerable.Range(0, a.WheelCount).Select(a.WheelAngle).ToArray();
                for (int i = 0; i < 10; i++) Step(u, -speed * 0.01f, 0f);
                for (int i = 0; i < a.WheelCount; i++) Assert.Less(Mathf.DeltaAngle(before[i], a.WheelAngle(i)), -1f, a.Wheel(i).name + " rolls backwards");

                // Pivot turn to the right: left wheels forward, right wheels backward (differential).
                before = Enumerable.Range(0, a.WheelCount).Select(a.WheelAngle).ToArray();
                for (int i = 0; i < 10; i++) Step(u, 0f, 1.5f);
                for (int i = 0; i < a.WheelCount; i++)
                {
                    float turned = Mathf.DeltaAngle(before[i], a.WheelAngle(i));
                    if (a.WheelSide(i) < 0f) Assert.Greater(turned, 0.5f, a.Wheel(i).name + ": outer (left) side rolls forward");
                    else Assert.Less(turned, -0.5f, a.Wheel(i).name + ": inner (right) side rolls backward");
                }

                // Driving through a right turn: the hull leans out (to the left = positive roll).
                float maxRoll = 0f;
                for (int i = 0; i < 40; i++) { Step(u, speed * 0.02f, 1.2f); maxRoll = Mathf.Max(maxRoll, a.Roll); }
                Assert.Greater(maxRoll, 0.05f, d.displayName + ": leans out of the turn");

                // Stopping: back to the exact rest pose and idle.
                for (int i = 0; i < 400 && !a.IsAtRest; i++) a.Tick(0.02f);
                Assert.IsTrue(a.IsAtRest, d.displayName + ": settles after stopping");
                Assert.AreEqual(Quaternion.identity, a.Hull.localRotation, d.displayName);
                Object.DestroyImmediate(u.gameObject);
            }
        }

        [Test]
        public void Turret_Traverses_AimsAtTheTarget_Fires_Recoils_ReturnsToIdle_OnlyWithAConfirmedReload()
        {
            foreach (UnitDefinition d in All())
            {
                UnitRegistry.Clear();
                GroundUnit u = Spawn(d, Vector3.zero);
                // Inside both weapon range and sight range (the Breda sees 7 but shoots 10), off to the side so the turret must traverse.
                float r = Mathf.Min(d.WeaponRangeUnity, d.SightRangeUnity) * 0.7f;
                GroundUnit enemy = Spawn(d, new Vector3(r * 0.8f, 0f, r * 0.6f), "ENEMY_1");
                enemy.Weapon.enabled = false;
                enemy.Health.Configure(enemy, 1e7f); // a target that survives several shots (one 35(t) shot kills a real one)
                VehicleAnimator a = u.Animator;
                Vector3 gunRest = a.Gun.localPosition;
                float maxRecoil = 0f;
                int shots = 0;
                u.Weapon.ShotLaunched += (w, p) => shots++; // the shot leaving the barrel (this test steps the parts directly, so projectiles do not fly)
                bool aimed = false;
                for (int i = 0; i < 400; i++)
                {
                    u.Weapon.Tick(0.02f); u.Turret.Tick(0.02f); a.Tick(0.02f);
                    aimed |= u.Turret.IsAimed(d.aimToleranceDegrees);
                    maxRecoil = Mathf.Max(maxRecoil, a.RecoilOffset);
                    if (shots > 0 && i > 100) break;
                }

                Assert.AreSame(enemy, u.Weapon.Target, d.displayName + " targets the enemy in range");
                Assert.IsTrue(aimed, d.displayName + ": turret traversed onto the target");
                Assert.AreEqual(u.Turret.DesiredLocalYaw(enemy.AimPoint), u.Turret.LocalYaw, d.aimToleranceDegrees, d.displayName + ": gun points at the target");
                Assert.AreEqual(0f, Vector3.Angle(u.Turret.Turret.forward, a.Gun.forward), 0.01f, d.displayName + ": gun stays aligned with the turret while recoiling");
                if (d.CanFire)
                {
                    Assert.Greater(shots, 0, d.displayName + " fires (confirmed reload)");
                    Assert.Greater(maxRecoil, a.RecoilDistance * 0.8f, d.displayName + ": gun recoils along its bore");
                }
                else
                {
                    Assert.AreEqual(0, shots, d.displayName + ": holds fire (reload unresolved)");
                    Assert.AreEqual(0f, maxRecoil, d.displayName + ": no recoil without a shot");
                }

                // The target dies: the turret returns forward and the gun to its exact rest position.
                enemy.Health.TakeDamage(1e9f, null);
                Assert.IsFalse(enemy.IsAlive, "target destroyed");
                for (int i = 0; i < 500; i++) { u.Weapon.Tick(0.02f); u.Turret.Tick(0.02f); a.Tick(0.02f); }
                Assert.AreEqual(0f, u.Turret.LocalYaw, 0.01f, d.displayName + ": turret back to forward");
                Assert.AreEqual(gunRest, a.Gun.localPosition, d.displayName + ": gun back at rest");
                Assert.IsTrue(a.IsAtRest, d.displayName + ": idle again");
                Object.DestroyImmediate(u.gameObject);
                Object.DestroyImmediate(enemy.gameObject);
            }
        }

        [Test]
        public void Lod_FarFromTheViewer_SkipsAndRests_NearAnimates_NoAllocations()
        {
            UnitDefinition breda = AssetDatabase.LoadAssetAtPath<UnitDefinition>(Paths[4]);
            GroundUnit u = Spawn(breda, Vector3.zero);
            u.Weapon.enabled = false;
            VehicleAnimator a = u.Animator;
            a.Tick(0.02f);
            VehicleAnimator.Viewer = new Vector3(0f, 10f, -10f);
            for (int i = 0; i < 20; i++) Step(u, 0.02f, 0f);
            Assert.IsFalse(a.LastTickSkipped, "near: animated");
            Assert.Greater(Mathf.Abs(a.WheelAngle(0)), 1f);

            VehicleAnimator.Viewer = u.transform.position + new Vector3(0f, 0f, VehicleAnimator.LodDistance + 5f);
            float angle = a.WheelAngle(0);
            for (int i = 0; i < 20; i++) Step(u, 0.02f, 0f);
            Assert.IsTrue(a.LastTickSkipped, "beyond the LOD distance: skipped");
            Assert.AreEqual(angle, a.WheelAngle(0), "no wheel work while far");
            Assert.AreEqual(Quaternion.identity, a.Hull.localRotation, "far: held at the rest attitude");

            // View culling: a camera looking away skips the unit; one looking at it animates it.
            var camGo = new GameObject("Test View Camera");
            created.Add(camGo);
            Camera cam = camGo.AddComponent<Camera>();
            cam.transform.position = u.transform.position + new Vector3(0f, 3f, -6f);
            cam.transform.rotation = Quaternion.LookRotation(-Vector3.forward); // facing away
            VehicleAnimator.SetView(cam);
            angle = a.WheelAngle(0);
            for (int i = 0; i < 10; i++) Step(u, 0.02f, 0f);
            Assert.IsTrue(a.LastTickSkipped, "outside the camera's view: skipped");
            Assert.AreEqual(angle, a.WheelAngle(0));
            cam.transform.LookAt(u.transform.position);
            VehicleAnimator.SetView(cam);
            for (int i = 0; i < 10; i++) Step(u, 0.02f, 0f);
            Assert.IsFalse(a.LastTickSkipped, "in view and near: animated");
            Assert.AreNotEqual(angle, a.WheelAngle(0));

            VehicleAnimator.ClearView();
            for (int i = 0; i < 50; i++) Step(u, 0.02f, 0.5f); // warm up
            long before = System.GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 2000; i++) Step(u, 0.02f, 0.5f);
            Assert.AreEqual(0, System.GC.GetAllocatedBytesForCurrentThread() - before, "no per-tick allocations");
        }
    }
}
