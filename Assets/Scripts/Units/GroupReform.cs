using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// SYMMETRIC FORMATIONS - membership changes (2026-12-10). A group standing idle that LOSES vehicles (destroyed,
/// removed) re-forms in place into the symmetric layout for its new count (GroupFormation.RowsFor), around its current
/// centre and facing its current mean direction, as one GroupMovement formation. A group that is marching already
/// re-forms on the move (GroupMovement.Relayout); a vehicle that JOINS a group drives to its new slot
/// (GroupFormation.JoinAnchoredGroup).
///
/// A group is NOT re-formed while any member is busy: under a group base attack, holding a forced target or base,
/// engaging (its weapon tracking an enemy troop or a Flak), parked in the Home Base assembly area (BaseFormation slot),
/// still marching / moving, or not ready (deploying). Checked every <see cref="CheckSeconds"/> by UnitSystemDriver.
/// </summary>
public static class GroupReform
{
    public const float CheckSeconds = 0.5f;

    private static readonly Dictionary<TroopGroups.Group, int> lastCount = new Dictionary<TroopGroups.Group, int>();
    private static readonly List<GroundUnit> members = new List<GroundUnit>(32);
    private static readonly List<GroupFormation.Assignment> plan = new List<GroupFormation.Assignment>(32);
    private static readonly List<TroopGroups.Group> stale = new List<TroopGroups.Group>(8);
    private static float timer;

    /// <summary>Groups re-formed this session (tests, debug).</summary>
    public static int Reformed { get; private set; }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetForPlaySession() => Clear();

    public static void Clear()
    {
        lastCount.Clear();
        timer = 0f;
        Reformed = 0;
    }

    /// <summary>
    /// A troop that never reached <paramref name="g"/> moved to another group at its base (TroopGroups.SettleArrival): not a
    /// loss, so the group is not re-formed for it.
    /// </summary>
    internal static void MemberTransferred(TroopGroups.Group g)
    {
        if (lastCount.TryGetValue(g, out int n) && n > g.Count) lastCount[g] = n - 1;
    }

    public static void Tick(float deltaSeconds)
    {
        if (!(deltaSeconds >= 0f)) return;
        timer -= deltaSeconds;
        if (timer > 0f) return;
        timer = CheckSeconds;

        IReadOnlyList<TroopGroups.Group> groups = TroopGroups.Groups;
        for (int i = 0; i < groups.Count; i++)
        {
            TroopGroups.Group g = groups[i];
            int count = g.Count;
            bool shrank = lastCount.TryGetValue(g, out int before) && count < before;
            if (shrank && count > 0 && !Reform(g)) continue; // busy: compare against the old count again next check
            lastCount[g] = count;
        }

        stale.Clear();
        foreach (TroopGroups.Group g in lastCount.Keys)
        {
            bool live = false;
            for (int i = 0; i < groups.Count && !live; i++) live = ReferenceEquals(groups[i], g);
            if (!live) stale.Add(g);
        }

        foreach (TroopGroups.Group g in stale) lastCount.Remove(g);
    }

    /// <summary>Re-forms an idle group into its symmetric layout; false when a member is busy (nothing done).</summary>
    private static bool Reform(TroopGroups.Group g)
    {
        members.Clear();
        Vector3 centre = Vector3.zero, facing = Vector3.zero;
        foreach (GroundUnit u in g.Members)
        {
            if (u == null || !u.IsAlive) continue;
            if (!u.IsSelectable || u.HoldsFormationAttack || GroupMovement.FormationOf(u) != null) return false;
            // Still parked in the home base's assembly area: that area has its own slot layout (BaseFormation), and
            // moving the survivors would release their reserved slots. Such a group is skipped for good.
            if (u.AssemblySlot >= 0) return true;
            if (u.Mover != null && u.Mover.IsMoving) return false;
            // Attacking or engaging (an ordered target, or its own weapon tracking an enemy or a Flak): never disturbed.
            if (u.Weapon != null && (u.Weapon.ForcedTarget != null || u.Weapon.ForcedBase != null ||
                                     u.Weapon.Target != null || u.Weapon.FlakTarget != null)) return false;
            members.Add(u);
            centre += u.transform.position;
            facing += u.transform.forward;
        }

        if (members.Count == 0) return true;
        centre /= members.Count;
        facing.y = 0f;
        Vector3 forward = facing.sqrMagnitude > 1e-6f ? facing.normalized : g.AnchorForward;
        Vector3 right = new Vector3(forward.z, 0f, -forward.x);
        GroupFormation.Spacing sp = GroupFormation.SpacingFor(members);
        GroupFormation.OrderBySlot(members, forward, right);
        float yaw = Mathf.Atan2(forward.x, forward.z) * Mathf.Rad2Deg;
        float slowest = float.PositiveInfinity;
        foreach (GroundUnit u in members) slowest = Mathf.Min(slowest, u.Mover != null ? u.Mover.Speed : float.PositiveInfinity);
        UnitDeploymentSettings s = UnitDeploymentSettings.Current;
        plan.Clear();
        for (int k = 0; k < members.Count; k++)
        {
            Vector2 o = GroupFormation.SlotOffset(members.Count, k, sp);
            Vector3 p = centre + right * o.x + forward * o.y;
            float r = members[k].Definition != null ? members[k].Definition.footprintRadius : 0.34f;
            if (UnitDeployment.IsGroundValid(p, r, s, out Vector3 grounded)) p = grounded;
            plan.Add(new GroupFormation.Assignment
            {
                unit = members[k], position = p, maxSpeed = slowest, yaw = yaw, reverse = false, group = g, block = 0,
                blockCentre = centre, forward = forward, offset = o, pitch = sp.lateral, depthPitch = sp.depth,
            });
        }

        g.SetAnchor(centre, forward);
        GroupMovement.Begin(plan);
        Reformed++;
        return true;
    }
}
