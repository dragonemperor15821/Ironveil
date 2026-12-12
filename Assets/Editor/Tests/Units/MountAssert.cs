using NUnit.Framework;
using UnityEngine;

namespace Ironveil.Units.Tests
{
    /// <summary>
    /// Combat Visuals Stage 2 (2026-12-09): ballistic weapons (artillery, rocket launchers) ELEVATE their gun for the
    /// arc (WeaponPresentation). "The gun never rotates on the hull / mount" therefore means: no traverse (yaw) and no
    /// roll; only an upward pitch about the gun's own axle, never more than the weapon's launch elevation.
    /// </summary>
    public static class MountAssert
    {
        /// <summary>Asserts <paramref name="now"/> = <paramref name="rest"/> x (pitch up by 0..maxElevation degrees).</summary>
        public static void OnlyElevated(Quaternion rest, Quaternion now, float maxElevationDegrees, string message)
        {
            Quaternion delta = Quaternion.Inverse(rest) * now;
            Vector3 fwd = delta * Vector3.forward;
            Vector3 right = delta * Vector3.right;
            Assert.AreEqual(0f, fwd.x, 1e-4f, message + " (no traverse)");
            Assert.AreEqual(0f, Vector3.Angle(right, Vector3.right), 0.01f, message + " (no roll / traverse)");
            float pitchUp = Mathf.Atan2(fwd.y, fwd.z) * Mathf.Rad2Deg;
            Assert.GreaterOrEqual(pitchUp, -1e-3f, message + " (never depressed)");
            Assert.LessOrEqual(pitchUp, maxElevationDegrees + 0.01f, message + " (at most the launch elevation)");
        }

        /// <summary>Maximum elevation of a unit's weapon presentation (0 for a flat-firing weapon).</summary>
        public static float MaxElevation(GroundUnit u) =>
            u != null && u.Presentation != null ? u.Presentation.Profile.LaunchElevationDegrees : 0f;
    }
}
