using System.Collections.Generic;

namespace Ironveil.Combat.Tests
{
    /// <summary>
    /// TEST REFERENCE: the Flak choice of a group member exactly as it was before Phase 2D (commit ad3ffb5,
    /// UnitWeapon.PreferFlakInRange): every Flak measured on every call, nothing remembered. Never used by the game.
    /// </summary>
    internal static class ReferenceFlakSearch
    {
        /// <summary>The Flak the original code would engage after the call; <paramref name="changed"/> when it assigns one.</summary>
        public static FlakHealth Choose(GroundUnit u, FlakHealth groupTarget, out bool changed)
        {
            UnitWeapon w = u.Weapon;
            BaseCombatState b = w.ForcedBase;
            FlakHealth current = w.FlakTarget;
            changed = true;
            if (b != null && groupTarget != null && b.Owns(groupTarget) && Hostile(u, groupTarget) && w.InWeaponRange(groupTarget)) return groupTarget;
            changed = false;
            if (b == null || (current != null && StillValid(u, current) && w.InWeaponRange(current))) return current;
            IReadOnlyList<FlakHealth> flaks = b.Flaks;
            FlakHealth best = null;
            float bestD = float.MaxValue;
            for (int i = 0; i < flaks.Count; i++)
            {
                FlakHealth f = flaks[i];
                if (f == null || !Hostile(u, f)) continue;
                float d = BaseCombatState.FlatDistance(u.transform.position, f.transform.position);
                if (d <= w.FlakWeaponRange && d < bestD) { bestD = d; best = f; }
            }

            changed = best != null;
            return changed ? best : current;
        }

        private static bool Hostile(GroundUnit u, FlakHealth f) => f != null && f.CanBeAttacked && UnitCombatRules.IsHostile(u.OwnerId, f.OwnerId);

        private static bool StillValid(GroundUnit u, FlakHealth f) =>
            u.Weapon.CanAttackFlaks && Hostile(u, f) &&
            (u.Weapon.ForcedBase.Owns(f) || BaseCombatState.FlatDistance(u.transform.position, f.transform.position) <= u.Weapon.FlakAcquisitionRange);
    }
}
