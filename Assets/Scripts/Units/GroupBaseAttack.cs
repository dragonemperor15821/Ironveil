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
///   - Attack position (EVERY MEMBER IN RANGE, 2026-12-12): the block faces the group's target Flak (the surviving Flak
///     nearest the block) and stands so that EVERY slot - back row and outer vehicles included - is within the group's
///     weapon range (the shortest Flak range among its members) of that Flak, with <see cref="RangeMargin"/> to spare,
///     so every piece of the group fires. Root cause this replaces: the block used to stop with only its FRONT ROW in
///     range, so in a 27-piece Wespe group 16 rear vehicles held out of range and never fired (11 of 27 firing, 2.2
///     instead of 5.4 shots per second), which looked like a slow group cadence - worse as front pieces died. When no
///     candidate keeps the whole block in range on valid ground, the old front-row position is used (fallback).
///     Preferred above both (2026-12-12): a position where every slot reaches EVERY surviving Flak of the base, so the
///     group switches target where it stands when a Flak falls instead of re-marching (measured: ~27 s lost per Flak) -
///     tried first on the group's own side of the base (<see cref="OwnSideDegrees"/>).
///   - FLANKING (2026-12-12): when no own-side position reaches every Flak (e.g. both Flaks on the base's far edge, the
///     base footprint in the way), the every-Flak position is searched all round the Flaks, nearest to the approach side
///     first, BEFORE falling back to a one-Flak position (which costs a whole-block re-march per Flak). The block reaches
///     it by its ordinary march: GroundNavigation.PlanRoute detours the leader route round every base footprint with the
///     formation's half width, and every slot is checked on valid ground (base footprints excluded) and clear of other
///     groups - no teleport, no pathfinding bypass, no new combat mechanic.
///   - The march ends as soon as every member reaches a Flak - every surviving Flak when the plan covers them all -
///     (GroupMovement.HaltFormationOf): the block stops where it stands and fires. Root cause it fixes: the block drove on for 10+ s to its exact slots with every piece already in
///     range, and a fixed casemate cannot aim while driving - the group sat loaded and silent (1.9 instead of 5.4 shots/s).
///   - Every slot must stand on valid ground (slope, water, rails, base footprints - UnitDeployment.IsGroundValid) and
///     clear of the slots already given to other groups (groups stay separate). Candidate positions are tried around the
///     target Flak at <see cref="AngleStepDegrees"/> steps out to <see cref="MaxAngleDegrees"/> either side of the
///     direct approach. When no candidate keeps the whole formation valid, that group is NOT ordered and the failure is
///     reported (<see cref="LastFailures"/>, a warning); there is no fallback to individual vehicle positioning.
///   - Vehicles stay in their slots: a member out of range holds (GroundUnit.HoldsFormationAttack blocks the weapon's
///     individual chase) and fires only at Flaks it can reach (UnitWeapon.PreferFlakInRange) - the group's target Flak
///     first whenever it reaches it (focus fire, 2026-12-12), so whole volleys finish one Flak before the next.
///   - When a live member can reach no surviving Flak (its target destroyed, or it stands out of range) and the group is
///     not marching, the group advances again as a formation to a position where every member is in range of the next
///     Flak (at most every <see cref="ReplanSeconds"/>). A group on a fallback (front-row) position advances only when
///     none of its members can reach a Flak, as before, so it never re-marches to the same place. Reload timers belong to
///     each weapon and are never touched by a death, a re-plan or a march.
///   - The attack ends when the base has no attackable Flak, or per member when it is given another order or dies.
/// Ticked by UnitSystemDriver after GroupMovement. Session state only.
/// </summary>
public static class GroupBaseAttack
{
    /// <summary>The front row stops this fraction inside the group's weapon range.</summary>
    public const float RangeMargin = 0.9f;
    public const float AngleStepDegrees = 10f;
    public const float MaxAngleDegrees = 90f;
    /// <summary>
    /// The every-Flak position (pass 0) is used only when its block centre stays within this angle of the group's own
    /// approach bearing (seen from the base centre): a group never wraps round the base to the far side for it, so groups
    /// attacking from different directions keep their own sides (2026-12-12).
    /// </summary>
    public const float OwnSideDegrees = 60f;
    /// <summary>
    /// The every-Flak position (pass 0) keeps each slot this far (world units) inside the weapon range, not the 10% of
    /// <see cref="RangeMargin"/>: its march only ends once every member has been checked within its REAL range of every
    /// Flak (InWeaponRange), so the plan needs only the slot arrival tolerance, not a front-row safety margin.
    /// </summary>
    public const float AllFlaksReachMargin = 0.25f;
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
        /// <summary>The last plan kept every member in range of <see cref="planFlak"/> (false: front-row fallback).</summary>
        public bool allInRange;
        public FlakHealth planFlak;
        /// <summary>The last plan kept every slot in reach of EVERY surviving Flak (pass 0).</summary>
        public bool coversAllFlaks;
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
            if (!PlanBlock(b.Value, b.Key, enemyBase, blockIndex, plan, out string reason, out bool allInRange, out FlakHealth planFlak))
            {
                failures.Add(new Failure { group = b.Key, members = b.Value.Count, reason = reason });
                Debug.LogWarning($"[GroupBaseAttack] {(b.Key != null ? "group " + b.Key.Number : "ungrouped troops")} ({b.Value.Count}): no formation firing position at {enemyBase.name} - {reason}. The group was not ordered.");
                continue;
            }

            for (int i = before; i < plan.Count; i++) reserved.Add(plan[i].position);
            var a = new Attack { target = enemyBase, group = b.Key, allInRange = allInRange, planFlak = planFlak, coversAllFlaks = LastPlanPass == 0 };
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

            bool anyInRange = false, anyOut = false, marching = false;
            FlakHealth focus = GroupTarget(a);
            foreach (GroundUnit u in a.members)
            {
                u.Weapon.PreferFlakInRange(focus);
                bool inRange = u.Weapon.FlakTarget != null && u.Weapon.InWeaponRange(u.Weapon.FlakTarget);
                if (inRange) anyInRange = true;
                else anyOut = true;
                if (GroupMovement.FormationOf(u) != null) marching = true;
            }

            // Every member already reaches a Flak: the march has done its job - stop here and fire (2026-12-12). Root
            // cause this fixes: the block drove on for 10+ s to its exact slots while every piece was already in range,
            // and a fixed casemate (Wespe) cannot aim while it drives, so the group sat loaded and silent.
            if (marching && anyInRange && !anyOut && (!a.coversAllFlaks || ReachesEveryFlak(a)) && InFormationShape(a))
            {
                foreach (GroundUnit u in a.members) GroupMovement.HaltFormationOf(u);
                marching = false;
            }

            a.replanTimer -= deltaSeconds;
            // Every live member should be able to fire: advance when one cannot (its Flak destroyed or out of reach).
            // A fallback plan (front row only) already stands as close as the ground allows, so it advances only when
            // nobody can fire, exactly as before - unless the Flak it was planned on is gone.
            bool planStale = a.planFlak == null || !a.planFlak.CanBeAttacked;
            bool advance = !anyInRange || (anyOut && (a.allInRange || planStale));
            if (!advance || marching || a.replanTimer > 0f) continue;
            a.replanTimer = ReplanSeconds;
            Advance(a);
        }
    }

    /// <summary>
    /// The group's target Flak: the Flak its position was planned on while it stands, else the surviving Flak nearest the
    /// group's centre (null when none). Every member that reaches it fires at it (focus fire, UnitWeapon.PreferFlakInRange).
    /// </summary>
    private static FlakHealth GroupTarget(Attack a)
    {
        if (a.planFlak != null && a.planFlak.CanBeAttacked) return a.planFlak;
        Vector3 c = Vector3.zero;
        int n = 0;
        foreach (GroundUnit u in a.members) if (u != null) { c += u.transform.position; n++; }
        return n > 0 ? a.target.NearestAttackableFlak(c / n) : null;
    }

    /// <summary>
    /// True when every marching member stands within one slot spacing of its (moving) formation slot: the block halts only
    /// as a formation, never with a straggler still closing up from further away.
    /// </summary>
    private static bool InFormationShape(Attack a)
    {
        foreach (GroundUnit u in a.members)
        {
            GroupMovement.Formation f = GroupMovement.FormationOf(u);
            if (f == null) continue;
            int i = f.IndexOf(u);
            if (i < 0) continue;
            Vector3 d = u.transform.position - f.SlotOf(i);
            d.y = 0f;
            float tol = Mathf.Min(f.Pitch, f.DepthPitch > 0f ? f.DepthPitch : f.Pitch); // one slot: no straggler beyond a neighbour's place
            if (d.sqrMagnitude > tol * tol) return false;
        }

        return true;
    }

    /// <summary>True when every member is within weapon range of every surviving Flak of the target base.</summary>
    private static bool ReachesEveryFlak(Attack a)
    {
        IReadOnlyList<FlakHealth> flaks = a.target.Flaks;
        foreach (GroundUnit u in a.members)
            for (int i = 0; i < flaks.Count; i++)
                if (flaks[i] != null && flaks[i].CanBeAttacked && !u.Weapon.InWeaponRange(flaks[i])) return false;
        return true;
    }

    /// <summary>The group can reach no surviving Flak: march it, still as a formation, to a position on the next one.</summary>
    private static void Advance(Attack a)
    {
        reserved.Clear();
        ReserveOtherAttacks(a);
        scratch.Clear();
        scratch.AddRange(a.members);
        plan.Clear();
        if (!PlanBlock(scratch, a.group, a.target, 0, plan, out string reason, out bool allInRange, out FlakHealth planFlak))
        {
            if (!a.failedLastPlan)
                Debug.LogWarning($"[GroupBaseAttack] {(a.group != null ? "group " + a.group.Number : "ungrouped troops")}: no formation firing position for the next Flak - {reason}. The group holds.");
            a.failedLastPlan = true;
            return;
        }

        a.failedLastPlan = false;
        a.allInRange = allInRange;
        a.planFlak = planFlak;
        a.coversAllFlaks = LastPlanPass == 0;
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
    /// Pass 1 places the block so EVERY slot is within reach of the target Flak (<paramref name="allInRange"/> true);
    /// pass 2, only when pass 1 finds no valid candidate, is the earlier front-row position.
    /// </summary>
    internal static bool PlanBlock(List<GroundUnit> units, TroopGroups.Group group, BaseCombatState enemyBase, int blockIndex,
                                   List<GroupFormation.Assignment> output, out string reason, out bool allInRange, out FlakHealth targetFlak)
    {
        reason = null;
        allInRange = false;
        targetFlak = null;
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

        // Every slot in reach: the block centre may stand at most min_k(sqrt(reach^2 - x_k^2) + y_k) from the Flak (slot k
        // at lateral x_k, depth y_k ahead of the centre, the Flak straight ahead). Invalid when a slot is wider than the
        // reach or the front row would have to stand on the Flak itself.
        float allCentre = float.PositiveInfinity;
        for (int k = 0; k < n; k++)
        {
            Vector2 o = GroupFormation.SlotOffset(n, k, sp);
            if (Mathf.Abs(o.x) >= reach) { allCentre = float.NaN; break; }
            allCentre = Mathf.Min(allCentre, Mathf.Sqrt(reach * reach - o.x * o.x) + o.y);
        }

        bool allPossible = !float.IsNaN(allCentre) && allCentre - frontDepth > radius * 2f;
        targetFlak = flak;

        // Every slot in reach of EVERY surviving Flak of the base (2026-12-12), when the ground allows: the group then
        // switches to the next Flak where it stands instead of re-marching the whole block once the first one falls.
        flakPositions.Clear();
        foreach (FlakHealth f in enemyBase.Flaks) if (f != null && f.CanBeAttacked) flakPositions.Add(f.transform.position);
        Vector3 flakCentroid = Vector3.zero;
        foreach (Vector3 fp in flakPositions) flakCentroid += fp;
        if (flakPositions.Count > 0) flakCentroid /= flakPositions.Count;
        bool basePossible = flakPositions.Count > 1 && range > AllFlaksReachMargin;

        Vector3 flakPos = flak.transform.position;
        Vector3 direct = flakPos - centre;
        direct.y = 0f;
        if (direct.sqrMagnitude < 1e-4f) { direct = flakPos - enemyBase.transform.position; direct.y = 0f; }
        direct = direct.sqrMagnitude > 1e-6f ? direct.normalized : Vector3.forward;

        Vector3 approachSide = centre - enemyBase.transform.position;
        approachSide.y = 0f;
        approachSide = approachSide.sqrMagnitude > 1e-6f ? approachSide.normalized : -direct;
        float ownSideCos = Mathf.Cos(OwnSideDegrees * Mathf.Deg2Rad);
        Vector3 baseDirect = flakCentroid - centre;
        baseDirect.y = 0f;
        baseDirect = baseDirect.sqrMagnitude > 1e-6f ? baseDirect.normalized : direct;

        UnitDeploymentSettings s = UnitDeploymentSettings.Current;
        var slots = new Vector3[n];
        var offsets = new Vector2[n];
        string lastReason = "every candidate position blocked";
        // Pass 0: every slot in reach of every Flak - stage 0 on the group's own side, stage 1 FLANKING all round the
        // Flaks (nearest the approach side first); pass 1: every slot in reach of the nearest Flak; pass 2: front row.
        LastPlanNoDistance = LastPlanBlockedGround = LastPlanOffSide = 0;
        LastPlanFlanked = false;
        for (int stage = basePossible ? 0 : allPossible ? 2 : 3; stage < 4; stage++)
        {
        int pass = stage <= 1 ? 0 : stage - 1;
        bool flank = stage == 1;
        float maxAngle = flank ? 180f : MaxAngleDegrees;
        for (int step = 0; step * AngleStepDegrees <= maxAngle; step++)
        {
            for (int sign = 1; sign >= -1; sign -= 2)
            {
                if (step == 0 && sign < 0) continue;
                Vector3 forward = Quaternion.Euler(0f, sign * step * AngleStepDegrees, 0f) * (pass == 0 ? baseDirect : direct);
                Vector3 right = new Vector3(forward.z, 0f, -forward.x);
                Vector3 blockCentre;
                if (pass == 0)
                {
                    float d = CentreInReachOfAll(flakCentroid, forward, right, n, sp, range - AllFlaksReachMargin, frontDepth + radius * 2f);
                    if (float.IsNaN(d)) { LastPlanNoDistance++; continue; }
                    blockCentre = flakCentroid - forward * d;
                    Vector3 side = blockCentre - enemyBase.transform.position;
                    side.y = 0f;
                    bool ownSide = side.sqrMagnitude <= 1e-6f || Vector3.Dot(side.normalized, approachSide) >= ownSideCos;
                    if (!flank && !ownSide) { LastPlanOffSide++; continue; }
                    if (flank && ownSide) continue; // already tried (and blocked) in stage 0
                }
                else blockCentre = flakPos - forward * (pass == 1 ? allCentre : standoff + frontDepth);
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

                if (!ok) { if (pass == 0) LastPlanBlockedGround++; continue; }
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
                allInRange = pass <= 1;
                LastPlanPass = pass;
                LastPlanFlanked = flank;
                return true;
            }
        }
        }

        reason = lastReason;
        return false;
    }

    private static readonly List<GroundUnit> scratchOrder = new List<GroundUnit>(16);
    private static readonly List<Vector3> flakPositions = new List<Vector3>(8);

    /// <summary>Diagnostics: the pass of the last successful plan (0 all Flaks, 1 nearest Flak, 2 front row) and how many
    /// all-Flak candidates had no in-reach distance / were blocked by the ground (cumulative; tests reset them).</summary>
    internal static bool LastPlanFlanked;
    internal static int LastPlanPass = -1, LastPlanNoDistance, LastPlanBlockedGround, LastPlanOffSide;

    /// <summary>
    /// Farthest distance (from <paramref name="aim"/>, back along <paramref name="forward"/>) at which a block centre keeps
    /// EVERY slot within <paramref name="reach"/> (flat) of every position in <see cref="flakPositions"/>, but no closer than
    /// <paramref name="minDistance"/>; NaN when no such distance exists. Scans inward in 0.05 steps (farthest first, so
    /// the block stands as far out of the base as the reach allows).
    /// </summary>
    private static float CentreInReachOfAll(Vector3 aim, Vector3 forward, Vector3 right, int n, GroupFormation.Spacing sp, float reach, float minDistance)
    {
        float spread = 0f;
        foreach (Vector3 f in flakPositions) spread = Mathf.Max(spread, Flat(f - aim).magnitude);
        float r2 = reach * reach;
        for (float d = reach + spread; d >= minDistance; d -= 0.05f)
        {
            Vector3 c = aim - forward * d;
            bool ok = true;
            for (int k = 0; k < n && ok; k++)
            {
                Vector2 o = GroupFormation.SlotOffset(n, k, sp);
                Vector3 p = c + right * o.x + forward * o.y;
                foreach (Vector3 f in flakPositions)
                    if (Flat(f - p).sqrMagnitude > r2) { ok = false; break; }
            }

            if (ok) return d;
        }

        return float.NaN;
    }

    private static Vector3 Flat(Vector3 v) { v.y = 0f; return v; }
}
