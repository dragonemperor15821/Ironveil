using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// GROUP BASE ATTACK (2026-12-10): an attack order on a hostile base keeps every troop GROUP together as one formation.
///
/// Root cause it replaces: GroundUnit.CommandAttackBase took each troop out of its group formation and drove it alone to
/// weapon range of the Flak nearest to it, so every vehicle of every group stopped at the same distance from the same
/// small Flak ring and the groups collapsed into one ring around the base.
///
/// Behaviour:
///   - The order is planned per group (ungrouped troops share one block, as in GroupFormation.Plan). The block keeps its
///     shape (GroupFormation slot layout, the members' current arrangement) and is marched by GroupMovement (one leader,
///     one route, the slowest member's pace, straggler wait).
///   - Attack position: the block faces the group's target Flak (the surviving Flak nearest the block) and stops when its
///     FRONT ROW is within the group's weapon range (the shortest Flak range among its members) of that Flak, with
///     <see cref="RangeMargin"/> to spare; the front row's outer vehicles are kept inside the range too.
///   - Every slot must stand on valid ground (slope, water, rails, base footprints - UnitDeployment.IsGroundValid) and
///     clear of the slots already given to other groups (groups stay separate). Candidate positions are tried around the
///     target Flak at <see cref="AngleStepDegrees"/> steps out to <see cref="MaxAngleDegrees"/> either side of the
///     direct approach. When no candidate keeps the whole formation valid, that group is NOT ordered and the failure is
///     reported (<see cref="LastFailures"/>, a warning); there is no fallback to individual vehicle positioning.
///   - Vehicles stay in their slots: a member out of range holds (GroundUnit.HoldsFormationAttack blocks the weapon's
///     individual chase) and fires only at Flaks it can reach (UnitWeapon.PreferFlakInRange).
///   - When none of a group's members can reach a surviving Flak any more (its target destroyed) and the group is not
///     marching, the group advances again as a formation toward the next Flak (at most every <see cref="ReplanSeconds"/>).
///   - The attack ends when the base has no attackable Flak, or per member when it is given another order or dies.
/// Ticked by UnitSystemDriver after GroupMovement. Session state only.
/// </summary>
public static class GroupBaseAttack
{
    /// <summary>The front row stops this fraction inside the group's weapon range.</summary>
    public const float RangeMargin = 0.9f;
    public const float AngleStepDegrees = 10f;
    public const float MaxAngleDegrees = 90f;
    /// <summary>Minimum seconds between two advances of the same group.</summary>
    public const float ReplanSeconds = 1f;

    public struct Failure
    {
        public TroopGroups.Group group;
        public int members;
        public string reason;
    }

    private sealed class Attack
    {
        public BaseCombatState target;
        public TroopGroups.Group group;
        public readonly List<GroundUnit> members = new List<GroundUnit>(8);
        public float replanTimer;
        public bool failedLastPlan;
    }

    private static readonly List<Attack> attacks = new List<Attack>(8);
    private static readonly List<Failure> failures = new List<Failure>(4);
    private static readonly List<GroupFormation.Assignment> plan = new List<GroupFormation.Assignment>(32);
    private static readonly List<Vector3> reserved = new List<Vector3>(64);
    private static readonly List<GroundUnit> scratch = new List<GroundUnit>(16);

    /// <summary>Groups that could not be given a formation firing position by the last order (empty when all were).</summary>
    public static IReadOnlyList<Failure> LastFailures => failures;

    public static int ActiveCount => attacks.Count;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetForPlaySession() => Clear();

    public static void Clear()
    {
        foreach (Attack a in attacks) foreach (GroundUnit u in a.members) if (u != null) u.SetFormationAttackHold(false);
        attacks.Clear();
        failures.Clear();
    }

    /// <summary>True when <paramref name="unit"/> is part of an active group base attack.</summary>
    public static bool IsAttacking(GroundUnit unit)
    {
        foreach (Attack a in attacks) if (a.members.Contains(unit)) return true;
        return false;
    }

    // ------------------------------------------------------------------ order

    /// <summary>
    /// Attack order on <paramref name="enemyBase"/> for <paramref name="units"/>. Troops that cannot damage Flaks are not
    /// ordered. Returns the number of troops ordered (0 when none could be: no attackable Flak, no capable troop, or no
    /// group found a valid formation position - see <see cref="LastFailures"/>).
    /// </summary>
    public static int Begin(IReadOnlyList<GroundUnit> units, BaseCombatState enemyBase)
    {
        failures.Clear();
        if (units == null || enemyBase == null || enemyBase.Controller == null) return 0;

        // Blocks: one per group (in group-number order), ungrouped troops together - only troops able to attack Flaks.
        var blocks = new List<KeyValuePair<TroopGroups.Group, List<GroundUnit>>>();
        for (int i = 0; i < units.Count; i++)
        {
            GroundUnit u = units[i];
            if (u == null || !u.IsSelectable || u.Weapon == null || !u.Weapon.CanAttackFlaks) continue;
            if (!UnitCombatRules.IsHostile(u.OwnerId, enemyBase.Controller.OwnerId)) continue;
            TroopGroups.Group g = TroopGroups.GroupOf(u);
            int k = blocks.FindIndex(b => ReferenceEquals(b.Key, g));
            if (k < 0) { blocks.Add(new KeyValuePair<TroopGroups.Group, List<GroundUnit>>(g, new List<GroundUnit>())); k = blocks.Count - 1; }
            blocks[k].Value.Add(u);
        }

        if (blocks.Count == 0 || enemyBase.NearestAttackableFlak(enemyBase.transform.position) == null) return 0;
        blocks.Sort((x, y) => (x.Key != null ? x.Key.Number : int.MaxValue).CompareTo(y.Key != null ? y.Key.Number : int.MaxValue));

        // Ordered troops leave any earlier group attack.
        foreach (var b in blocks) foreach (GroundUnit u in b.Value) Leave(u);

        reserved.Clear();
        ReserveOtherAttacks(null);
        int ordered = 0;
        int blockIndex = 0;
        plan.Clear();
        var started = new List<Attack>();
        foreach (var b in blocks)
        {
            int before = plan.Count;
            if (!PlanBlock(b.Value, b.Key, enemyBase, blockIndex, plan, out string reason))
            {
                failures.Add(new Failure { group = b.Key, members = b.Value.Count, reason = reason });
                Debug.LogWarning($"[GroupBaseAttack] {(b.Key != null ? "group " + b.Key.Number : "ungrouped troops")} ({b.Value.Count}): no formation firing position at {enemyBase.name} - {reason}. The group was not ordered.");
                continue;
            }

            for (int i = before; i < plan.Count; i++) reserved.Add(plan[i].position);
            var a = new Attack { target = enemyBase, group = b.Key };
            a.members.AddRange(b.Value);
            started.Add(a);
            blockIndex++;
        }

        if (plan.Count == 0) return 0;
        GroupMovement.Begin(plan); // members leave base formation slots and earlier orders (BeginGroupMarch)
        foreach (Attack a in started)
        {
            for (int i = a.members.Count - 1; i >= 0; i--)
            {
                GroundUnit u = a.members[i];
                if (GroupMovement.FormationOf(u) == null || !u.Weapon.SetForcedBase(enemyBase)) { a.members.RemoveAt(i); continue; }
                u.SetFormationAttackHold(true);
                ordered++;
            }

            a.replanTimer = ReplanSeconds;
            if (a.members.Count > 0) attacks.Add(a);
        }

        return ordered;
    }

    /// <summary>Takes <paramref name="unit"/> out of its group attack (another order, death, removal).</summary>
    public static void Leave(GroundUnit unit)
    {
        if (ReferenceEquals(unit, null)) return;
        for (int i = attacks.Count - 1; i >= 0; i--)
        {
            if (!attacks[i].members.Remove(unit)) continue;
            if (attacks[i].members.Count == 0) attacks.RemoveAt(i);
        }

        if (unit != null) unit.SetFormationAttackHold(false);
    }

    // ------------------------------------------------------------------ simulation

    public static void Tick(float deltaSeconds)
    {
        if (attacks.Count == 0 || !(deltaSeconds >= 0f)) return;
        for (int i = attacks.Count - 1; i >= 0; i--)
        {
            if (i >= attacks.Count) continue;
            Attack a = attacks[i];
            for (int m = a.members.Count - 1; m >= 0; m--)
            {
                GroundUnit u = a.members[m];
                if (u != null && u.IsAlive && u.State == UnitState.Ready && u.HoldsFormationAttack && u.Weapon.ForcedBase == a.target) continue;
                a.members.RemoveAt(m);
                if (u != null) u.SetFormationAttackHold(false);
            }

            if (a.members.Count == 0) { attacks.RemoveAt(i); continue; }
            if (a.target == null || a.target.NearestAttackableFlak(a.target.transform.position) == null)
            {
                foreach (GroundUnit u in a.members) u.SetFormationAttackHold(false);
                attacks.RemoveAt(i);
                continue;
            }

            bool anyInRange = false, marching = false;
            foreach (GroundUnit u in a.members)
            {
                u.Weapon.PreferFlakInRange();
                if (u.Weapon.FlakTarget != null && u.Weapon.InWeaponRange(u.Weapon.FlakTarget)) anyInRange = true;
                if (GroupMovement.FormationOf(u) != null) marching = true;
            }

            a.replanTimer -= deltaSeconds;
            if (anyInRange || marching || a.replanTimer > 0f) continue;
            a.replanTimer = ReplanSeconds;
            Advance(a);
        }
    }

    /// <summary>The group can reach no surviving Flak: march it, still as a formation, to a position on the next one.</summary>
    private static void Advance(Attack a)
    {
        reserved.Clear();
        ReserveOtherAttacks(a);
        scratch.Clear();
        scratch.AddRange(a.members);
        plan.Clear();
        if (!PlanBlock(scratch, a.group, a.target, 0, plan, out string reason))
        {
            if (!a.failedLastPlan)
                Debug.LogWarning($"[GroupBaseAttack] {(a.group != null ? "group " + a.group.Number : "ungrouped troops")}: no formation firing position for the next Flak - {reason}. The group holds.");
            a.failedLastPlan = true;
            return;
        }

        a.failedLastPlan = false;
        GroupMovement.Begin(plan);
        foreach (GroundUnit u in a.members)
        {
            u.Weapon.SetForcedBase(a.target);
            u.SetFormationAttackHold(true);
        }
    }

    private static void ReserveOtherAttacks(Attack except)
    {
        foreach (Attack other in attacks)
        {
            if (other == except) continue;
            foreach (GroundUnit u in other.members)
            {
                if (u == null) continue;
                GroupMovement.Formation f = GroupMovement.FormationOf(u);
                int i = f != null ? f.IndexOf(u) : -1;
                reserved.Add(i >= 0 ? f.Finals[i] : u.transform.position);
            }
        }
    }

    // ------------------------------------------------------------------ planning

    /// <summary>
    /// Plans one block's formation firing position (assignments appended to <paramref name="output"/>). False, with a
    /// reason, when no candidate around the target Flak keeps every slot on valid ground and clear of other groups.
    /// </summary>
    internal static bool PlanBlock(List<GroundUnit> units, TroopGroups.Group group, BaseCombatState enemyBase, int blockIndex,
                                   List<GroupFormation.Assignment> output, out string reason)
    {
        reason = null;
        int n = units.Count;
        if (n == 0) { reason = "no members"; return false; }
        Vector3 centre = Vector3.zero;
        float range = float.PositiveInfinity, slowest = float.PositiveInfinity, radius = 0.34f;
        foreach (GroundUnit u in units)
        {
            centre += u.transform.position;
            range = Mathf.Min(range, u.Weapon.FlakWeaponRange);
            slowest = Mathf.Min(slowest, u.Mover != null ? u.Mover.Speed : float.PositiveInfinity);
            if (u.Definition != null) radius = Mathf.Max(radius, u.Definition.footprintRadius);
        }

        centre /= n;
        FlakHealth flak = enemyBase.NearestAttackableFlak(centre);
        if (flak == null) { reason = "no attackable Flak"; return false; }
        if (!(range > 0f)) { reason = "no weapon range against Flaks"; return false; }

        GroupFormation.Spacing sp = GroupFormation.SpacingFor(units);
        GroupFormation.FrontRow(n, sp, out float frontDepth, out float halfFront); // front row ahead of the centre, its outer vehicles
        float reach = range * RangeMargin;
        if (halfFront >= reach) { reason = $"front row ({2f * halfFront:0.0}) wider than the weapon range ({range:0.0})"; return false; }
        float standoff = Mathf.Sqrt(reach * reach - halfFront * halfFront); // front-row centre distance keeping its corners in range

        Vector3 flakPos = flak.transform.position;
        Vector3 direct = flakPos - centre;
        direct.y = 0f;
        if (direct.sqrMagnitude < 1e-4f) { direct = flakPos - enemyBase.transform.position; direct.y = 0f; }
        direct = direct.sqrMagnitude > 1e-6f ? direct.normalized : Vector3.forward;

        UnitDeploymentSettings s = UnitDeploymentSettings.Current;
        var slots = new Vector3[n];
        var offsets = new Vector2[n];
        string lastReason = "every candidate position blocked";
        for (int step = 0; step * AngleStepDegrees <= MaxAngleDegrees; step++)
        {
            for (int sign = 1; sign >= -1; sign -= 2)
            {
                if (step == 0 && sign < 0) continue;
                Vector3 forward = Quaternion.Euler(0f, sign * step * AngleStepDegrees, 0f) * direct;
                Vector3 right = new Vector3(forward.z, 0f, -forward.x);
                Vector3 blockCentre = flakPos - forward * (standoff + frontDepth);
                scratchOrder.Clear();
                scratchOrder.AddRange(units);
                GroupFormation.OrderBySlot(scratchOrder, forward, right);
                bool ok = true;
                for (int k = 0; k < n && ok; k++)
                {
                    Vector3 p = GroupFormation.SlotPosition(blockCentre, forward, right, sp, n, k);
                    float r = scratchOrder[k].Definition != null ? scratchOrder[k].Definition.footprintRadius : radius;
                    if (!UnitDeployment.IsGroundValid(p, r, s, out Vector3 grounded)) { ok = false; lastReason = "formation slots on invalid ground (slope, water, rails or a base footprint)"; break; }
                    for (int j = 0; j < reserved.Count; j++)
                    {
                        Vector3 d = reserved[j] - grounded;
                        d.y = 0f;
                        float apart = GroupFormation.GroupGap(sp); // other groups keep a clear gap: never merged
                        if (d.sqrMagnitude < apart * apart) { ok = false; lastReason = "overlaps another group's position"; break; }
                    }

                    slots[k] = grounded;
                    Vector3 rel = p - blockCentre;
                    offsets[k] = new Vector2(Vector3.Dot(rel, right), Vector3.Dot(rel, forward));
                }

                if (!ok) continue;
                float yaw = Mathf.Atan2(forward.x, forward.z) * Mathf.Rad2Deg;
                Vector3 groundedCentre = blockCentre;
                if (GroundNavigation.TrySampleGround(blockCentre, out float h, out _)) groundedCentre.y = h;
                for (int k = 0; k < n; k++)
                {
                    output.Add(new GroupFormation.Assignment
                    {
                        unit = scratchOrder[k], position = slots[k], maxSpeed = slowest, yaw = yaw, reverse = false,
                        group = group, block = blockIndex, blockCentre = groundedCentre, forward = forward, pitch = sp.lateral, depthPitch = sp.depth,
                        offset = offsets[k],
                    });
                }

                if (group != null) group.SetAnchor(groundedCentre, forward);
                return true;
            }
        }

        reason = lastReason;
        return false;
    }

    private static readonly List<GroundUnit> scratchOrder = new List<GroundUnit>(16);
}
