using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// The player's troop groups and troop CAPACITY. Three separate systems meet here:
///   1. the production queue (BaseUnitProduction): unlimited orders; it never consults this class to accept an order;
///   2. the Group Limit: how many groups the player may have (PlayerLimits.Current.EffectiveGroupLimit: 9 on a map
///      with a Home Base + Group Extension levels on owned bases; undefined without a Home Base);
///   3. the group size: how many troops one group holds.
///
/// Group kinds (user decisions 2026-12-03): a troop type with DEDICATED groups (UnitDefinition.FormsDedicatedGroups:
/// Breda 501, 27) forms its own groups, each holding only that type, up to its size. Every other type shares the MIXED
/// groups: any mix of them, up to the global UnitGroupSettings.unitsPerGroup (5) - Panzerkampfwagen 35(t), BT-7, T-70
/// and Tetrarch (confirmed group size 5 each). Every group, whatever its kind, counts against the one Group Limit, and
/// an incomplete group (2 / 27) is a real group: it takes one Group Limit slot and the next troop of its kind joins it.
///
/// A slot is taken when an order ENTERS production (the head order of a base's queue reserves it before its timer
/// runs; a finished unit waiting for formation space keeps it) and becomes group membership when the unit deploys. A
/// reservation is accepted while the groups needed by every troop and reservation - per kind: its existing groups plus
/// enough new groups for reservations that do not fit their free places - stay within the Group Limit. A slot is freed
/// only when a troop is destroyed or permanently removed (UnitRegistry.Unregistered) or a reserved order is cancelled /
/// refunded - never because a troop drives away from its base. Without a defined Group Limit nothing can be reserved:
/// orders stay queued, nothing enters production (user decision 2026-12-03).
///
/// Groups are filled in order (the lowest-numbered LOCAL group of the troop's kind with room first); a new group is
/// created only when every local group of that kind is full and the Group Limit allows another. Empty groups are
/// dissolved. Session state only (no save system).
///
/// ASSEMBLY RADIUS (2026-12-18): a produced troop only joins a group near its producing base (<see cref="IsLocal"/>,
/// UnitDeploymentSettings.groupAssemblyRadius = 15 world units); it never drives across the map to a distant group.
/// Reservations therefore remember their base and are placed, oldest first, into the groups that are local to it NOW
/// (<see cref="Place"/>); one that fits none counts as a new group. When the Group Limit has no room for that new group
/// the order waits (unpaid before it starts; a finished troop stays inside its base, <see cref="CanAdmit"/>). Calls
/// without a base (tests, tools) have no radius.
///
/// RTS groups (2026-12-03): a group is also a unit of command. Selecting a group selects all its members
/// (UnitSelectionController.SelectGroup / double-click); a move order keeps each group together in one formation block
/// at its slowest member's speed (GroupFormation) and records the group's ANCHOR (destination and facing). A troop that
/// joins a local group whose members were ordered away drives out to its place in that formation once it has left the
/// base (<see cref="SettleArrival"/>).
/// </summary>
public static class TroopGroups
{
    public sealed class Group
    {
        internal readonly List<GroundUnit> members = new List<GroundUnit>(8);

        internal Group(int number, UnitDefinition kind)
        {
            Number = number;
            Kind = kind;
        }

        /// <summary>1, 2, ... (the lowest free number is reused).</summary>
        public int Number { get; }
        /// <summary>The troop type of a dedicated group (its own group size), or null for a mixed group.</summary>
        public UnitDefinition Kind { get; }

        /// <summary>True once the group was ordered somewhere: new members join it at <see cref="AnchorPosition"/>.</summary>
        public bool HasAnchor { get; private set; }
        /// <summary>Where the group was last sent (the centre of its formation block).</summary>
        public Vector3 AnchorPosition { get; private set; }
        /// <summary>The direction the group faces at its anchor (XZ, normalised).</summary>
        public Vector3 AnchorForward { get; private set; } = Vector3.forward;

        public void SetAnchor(Vector3 position, Vector3 forward)
        {
            forward.y = 0f;
            AnchorPosition = position;
            AnchorForward = forward.sqrMagnitude > 1e-8f ? forward.normalized : Vector3.forward;
            HasAnchor = true;
        }

        /// <summary>Index of <paramref name="unit"/> in the group (its place in the formation block), or -1.</summary>
        public int IndexOf(GroundUnit unit) => members.IndexOf(unit);
        /// <summary>Troops this group holds: the type's own group size, or the global default.</summary>
        public int Size => SizeOfKind(Kind);
        public IReadOnlyList<GroundUnit> Members => members;
        public int Count => members.Count;
    }

    private static readonly List<Group> groups = new List<Group>();
    private static readonly Dictionary<GroundUnit, Group> groupOf = new Dictionary<GroundUnit, Group>();
    /// <summary>One order in production (or a test token), in the order they were taken.</summary>
    private sealed class Reservation
    {
        public object token;
        public UnitDefinition kind;
        /// <summary>The producing base (null: no base given, every group is local).</summary>
        public BaseController homeBase;
        public bool hasBase;
        // Results of the last Place():
        public Group group;
        /// <summary>1-based number of the NEW group this reservation needs (0 when it fits <see cref="group"/>).</summary>
        public int newGroup;
    }

    /// <summary>New groups the last Place() opened: one per kind and base, refilled up to the group size.</summary>
    private struct NewGroup
    {
        public UnitDefinition kind;
        public BaseController homeBase;
        public int count;
    }

    private static readonly List<Reservation> reservations = new List<Reservation>();
    private static readonly List<int> claimed = new List<int>();
    private static readonly List<NewGroup> newGroups = new List<NewGroup>();
    private static readonly List<object> scratchTokens = new List<object>();
    private static bool subscribed;

    /// <summary>TEST HOOK: replaces the player's Group Limit (null = PlayerLimits).</summary>
    public static int? GroupLimitOverride;

    /// <summary>Raised when troops, reservations or groups change (capacity may have been freed).</summary>
    public static event Action Changed;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetForPlaySession()
    {
        Changed = null;
        GroupLimitOverride = null;
        UnitRegistry.Unregistered -= OnUnregistered;
        subscribed = false;
        groups.Clear();
        groupOf.Clear();
        reservations.Clear();
    }

    /// <summary>Forgets every group, troop and reservation (tests, new world).</summary>
    public static void Clear()
    {
        groups.Clear();
        groupOf.Clear();
        reservations.Clear();
        Raise();
    }

    // ------------------------------------------------------------------ capacity

    /// <summary>The player's Group Limit, or null when it is not defined (no Home Base).</summary>
    public static int? GroupLimit => GroupLimitOverride ?? PlayerLimits.Current.EffectiveGroupLimit;

    /// <summary>The global (default) group size: troops per shared group (UnitGroupSettings, initially 5).</summary>
    public static int TroopsPerGroup => Mathf.Max(1, UnitGroupSettings.Current.unitsPerGroup);

    /// <summary>Troops per group for <paramref name="definition"/>: its confirmed own size, otherwise the global default.</summary>
    public static int GroupSizeOf(UnitDefinition definition) => SizeOfKind(KindOf(definition));

    /// <summary>True when the troop type forms dedicated groups (Breda 501); false for the mixed groups.</summary>
    public static bool HasOwnGroups(UnitDefinition definition) => KindOf(definition) != null;

    private static UnitDefinition KindOf(UnitDefinition definition) => definition != null && definition.FormsDedicatedGroups ? definition : null;

    /// <summary>
    /// The group a troop of <paramref name="definition"/> produced by <paramref name="homeBase"/> would join if it deployed
    /// now (the lowest-numbered local group of its kind with room), or null when it would start a new group. Read-only;
    /// used to place it beside its group-mates. Without a base every group counts.
    /// </summary>
    public static Group PeekGroupFor(UnitDefinition definition, BaseController homeBase = null)
    {
        UnitDefinition kind = KindOf(definition);
        int per = SizeOfKind(kind);
        for (int i = 0; i < groups.Count; i++)
            if (ReferenceEquals(groups[i].Kind, kind) && groups[i].Count < per && (homeBase == null || IsLocal(groups[i], homeBase))) return groups[i];
        return null;
    }

    // ------------------------------------------------------------------ assembly radius

    /// <summary>
    /// True when a troop produced by <paramref name="homeBase"/> may join <paramref name="group"/> (its kind and room are
    /// not checked). Flat world distances from the base root, against UnitDeploymentSettings.groupAssemblyRadius:
    ///   - a group standing entirely in this base's own assembly area is local, however far that area has grown;
    ///   - a group that was never ordered anywhere and stands (mostly) in this base's assembly area is local; one with
    ///     troops parked at ANOTHER base is not, so a group is never split between two bases;
    ///   - any other group is local when BOTH the centre of its troops in the field and its anchor (where a joining troop
    ///     would drive) are within the radius: a group passing by, leaving or still on its way is not.
    /// <paramref name="except"/>: a member that is not counted (the arriving troop itself).
    /// </summary>
    public static bool IsLocal(Group group, BaseController homeBase, GroundUnit except = null)
    {
        if (group == null || homeBase == null) return false;
        int here = 0, elsewhere = 0, field = 0;
        Vector3 centre = Vector3.zero;
        for (int i = 0; i < group.members.Count; i++)
        {
            GroundUnit u = group.members[i];
            if (u == null || !u.IsAlive || ReferenceEquals(u, except)) continue;
            if (u.AssemblySlot >= 0) { if (u.HomeBase == homeBase) here++; else elsewhere++; }
            else { field++; centre += u.transform.position; }
        }

        if (field == 0) return here > 0 && elsewhere == 0;
        if (!group.HasAnchor)
        {
            if (elsewhere > 0) return false;
            if (here > field) return true;
        }

        Vector3 origin = homeBase.transform.position;
        float radius = UnitDeploymentSettings.Current.groupAssemblyRadius;
        return WithinFlat(centre / field, origin, radius) && (!group.HasAnchor || WithinFlat(group.AnchorPosition, origin, radius));
    }

    private static bool WithinFlat(Vector3 a, Vector3 b, float radius)
    {
        float dx = a.x - b.x, dz = a.z - b.z;
        return dx * dx + dz * dz <= radius * radius;
    }

    /// <summary>
    /// Places every reservation, oldest first: into the lowest-numbered group of its kind that is local to its base and
    /// still has an unclaimed place, otherwise into a new group (shared by the reservations of one kind at one base).
    /// Recomputed on demand, because groups move. Fills <see cref="claimed"/> (per group) and <see cref="newGroups"/>.
    /// </summary>
    private static void Place()
    {
        claimed.Clear();
        newGroups.Clear();
        for (int i = 0; i < groups.Count; i++) claimed.Add(0);
        for (int r = 0; r < reservations.Count; r++)
        {
            Reservation res = reservations[r];
            res.group = null;
            res.newGroup = 0;
            int size = SizeOfKind(res.kind);
            for (int i = 0; i < groups.Count; i++)
            {
                Group g = groups[i];
                if (!ReferenceEquals(g.Kind, res.kind) || g.Count + claimed[i] >= size) continue;
                if (res.hasBase && !IsLocal(g, res.homeBase)) continue;
                claimed[i]++;
                res.group = g;
                break;
            }

            if (res.group != null) continue;
            for (int k = 0; k < newGroups.Count; k++)
            {
                NewGroup n = newGroups[k];
                if (!ReferenceEquals(n.kind, res.kind) || !ReferenceEquals(n.homeBase, res.homeBase) || n.count >= size) continue;
                n.count++;
                newGroups[k] = n;
                res.newGroup = k + 1;
                break;
            }

            if (res.newGroup > 0) continue;
            newGroups.Add(new NewGroup { kind = res.kind, homeBase = res.homeBase, count = 1 });
            res.newGroup = newGroups.Count;
        }
    }

    private static Reservation Find(object token)
    {
        if (token == null) return null;
        for (int i = 0; i < reservations.Count; i++) if (ReferenceEquals(reservations[i].token, token)) return reservations[i];
        return null;
    }

    /// <summary>
    /// A FINISHED order may deploy: its reservation still fits a local group, or the Group Limit still allows its new
    /// group (a group it counted on may have left the base meanwhile). False: the troop waits inside its base.
    /// <paramref name="group"/>: the group it will join, null for a new one. An unknown token is not held back.
    /// </summary>
    public static bool CanAdmit(object token, out Group group)
    {
        group = null;
        Reservation res = Find(token);
        if (res == null) return true;
        Place();
        group = res.group;
        return group != null || groups.Count + res.newGroup <= (GroupLimit ?? 0);
    }

    /// <summary>
    /// A produced troop has reached its assembly slot. If its group is still local it joins it there (driving to the
    /// group's anchor only when the group has left the assembly area). If the group was ordered away while the troop was
    /// leaving the gate, the troop stays at its base and moves to another local group with room, or to a new group; when
    /// the Group Limit allows neither it stays parked as a member and goes with the group's next order.
    /// </summary>
    public static void SettleArrival(GroundUnit unit)
    {
        Group g = GroupOf(unit);
        if (g == null) return;
        BaseController homeBase = unit.HomeBase;
        if (homeBase == null) { GroupFormation.JoinAnchoredGroup(unit); return; }

        bool othersInField = false, others = false;
        for (int i = 0; i < g.members.Count; i++)
        {
            GroundUnit u = g.members[i];
            if (u == null || !u.IsAlive || ReferenceEquals(u, unit)) continue;
            others = true;
            if (u.AssemblySlot < 0) othersInField = true;
        }

        if (!others) return; // alone: it is the group, and it stands at its base
        if (IsLocal(g, homeBase, unit))
        {
            if (othersInField) GroupFormation.JoinAnchoredGroup(unit);
            return;
        }

        Place();
        Group target = null;
        int size = SizeOfKind(g.Kind);
        for (int i = 0; i < groups.Count && target == null; i++)
            if (!ReferenceEquals(groups[i], g) && ReferenceEquals(groups[i].Kind, g.Kind) && groups[i].Count + claimed[i] < size && IsLocal(groups[i], homeBase))
                target = groups[i];
        if (target == null && groups.Count + newGroups.Count < (GroupLimit ?? 0)) target = AddGroup(g.Kind);
        if (target == null) return;

        g.members.Remove(unit);
        GroupReform.MemberTransferred(g);
        target.members.Add(unit);
        groupOf[unit] = target;
        Raise();
        for (int i = 0; i < target.members.Count; i++)
        {
            GroundUnit u = target.members[i];
            if (u == null || !u.IsAlive || ReferenceEquals(u, unit) || u.AssemblySlot >= 0) continue;
            GroupFormation.JoinAnchoredGroup(unit); // its new group stands in the field, within the radius
            break;
        }
    }

    private static Group AddGroup(UnitDefinition kind)
    {
        var g = new Group(LowestFreeNumber(), kind);
        groups.Add(g);
        groups.Sort((x, y) => x.Number.CompareTo(y.Number));
        return g;
    }

    private static int SizeOfKind(UnitDefinition kind) => kind != null ? Mathf.Max(1, kind.OwnGroupSize) : TroopsPerGroup;

    /// <summary>
    /// Group Limit x the GLOBAL group size (0 without a defined Group Limit): the troop capacity while every troop uses
    /// the default group size. Troops with their own group size are counted in groups: see <see cref="AvailableFor"/>.
    /// </summary>
    public static int Capacity
    {
        get
        {
            int? limit = GroupLimit;
            if (!limit.HasValue || limit.Value <= 0) return 0;
            return (int)Math.Min(int.MaxValue, (long)limit.Value * TroopsPerGroup);
        }
    }

    /// <summary>Troops in groups (deployed and alive).</summary>
    public static int TroopCount => groupOf.Count;

    /// <summary>Orders in production holding a capacity slot.</summary>
    public static int ReservedCount => reservations.Count;

    public static int Occupied => groupOf.Count + reservations.Count;

    /// <summary>Further DEFAULT-size troops that fit (Capacity - Occupied while every troop uses the default size).</summary>
    public static int Available => AvailableFor(null);

    public static IReadOnlyList<Group> Groups => groups;

    public static bool HasReservation(object token) => Find(token) != null;

    /// <summary>Groups needed now: every existing group plus the new groups that reservations fitting no local free place require.</summary>
    public static int GroupsInUse
    {
        get
        {
            Place();
            return groups.Count + newGroups.Count;
        }
    }

    /// <summary>
    /// How many more troops of <paramref name="definition"/> could enter production at <paramref name="homeBase"/> now: the
    /// free places left in its local groups of that kind (after reservations) plus a full group's worth for every group
    /// the Group Limit still allows. Without a base every group of the kind counts.
    /// </summary>
    public static int AvailableFor(UnitDefinition definition, BaseController homeBase = null)
    {
        int? limit = GroupLimit;
        if (!limit.HasValue || limit.Value <= 0) return 0;
        UnitDefinition kind = KindOf(definition);
        int size = SizeOfKind(kind);
        Place();
        long placesLeft = 0;
        for (int i = 0; i < groups.Count; i++)
        {
            int free = size - groups[i].Count - claimed[i];
            if (free > 0 && ReferenceEquals(groups[i].Kind, kind) && (homeBase == null || IsLocal(groups[i], homeBase))) placesLeft += free;
        }

        // Places in a new group already counted for this kind and base, while the Group Limit really has room for it.
        for (int k = 0; k < newGroups.Count && groups.Count + k + 1 <= limit.Value; k++)
            if (ReferenceEquals(newGroups[k].kind, kind) && (homeBase == null || ReferenceEquals(newGroups[k].homeBase, homeBase))) placesLeft += size - newGroups[k].count;
        long freeGroups = Math.Max(0, limit.Value - groups.Count - newGroups.Count);
        return (int)Math.Min(int.MaxValue, placesLeft + freeGroups * size);
    }

    /// <summary>Takes one capacity slot of the default group kind for <paramref name="token"/>. Idempotent.</summary>
    public static bool TryReserve(object token) => TryReserve(token, null);

    /// <summary>
    /// Takes one capacity slot for <paramref name="token"/> (an order of <paramref name="definition"/> entering production
    /// at <paramref name="homeBase"/>): accepted when it fits a local group's free place or the Group Limit allows its new
    /// group. Idempotent.
    /// </summary>
    public static bool TryReserve(object token, UnitDefinition definition, BaseController homeBase = null)
    {
        if (token == null) return false;
        if (Find(token) != null) return true;
        Subscribe();
        var res = new Reservation { token = token, kind = KindOf(definition), homeBase = homeBase, hasBase = homeBase != null };
        reservations.Add(res);
        if (!Fits(res) && (PruneDestroyed() == 0 || !Fits(res)))
        {
            reservations.Remove(res);
            return false;
        }

        Raise();
        return true;
    }

    /// <summary>Gives back the slot of an order that will not produce a troop (cancelled, refunded).</summary>
    public static void ReleaseReservation(object token)
    {
        Reservation res = Find(token);
        if (res != null && reservations.Remove(res)) Raise();
    }

    private static bool Fits(Reservation res)
    {
        int? limit = GroupLimit;
        if (!limit.HasValue || limit.Value <= 0 || groups.Count > limit.Value) return false;
        Place();
        return res.group != null || groups.Count + res.newGroup <= limit.Value;
    }

    // ------------------------------------------------------------------ membership

    /// <summary>
    /// A produced troop joins a group, converting <paramref name="token"/>'s reservation into membership: the
    /// lowest-numbered local group of its kind with room, or a new group of that kind when there is none and the Group
    /// Limit allows it.
    /// </summary>
    public static Group Admit(GroundUnit unit, object token)
    {
        Reservation res = Find(token);
        Group target = null;
        if (res != null)
        {
            Place();
            target = res.group;
            reservations.Remove(res);
        }

        if (unit == null) { Raise(); return null; }
        Subscribe();
        if (groupOf.TryGetValue(unit, out Group existing) && existing != null) { Raise(); return existing; }

        if (res == null) target = PeekGroupFor(unit.Definition, unit.HomeBase);
        if (target == null && groups.Count < (GroupLimit ?? 0)) target = AddGroup(res != null ? res.kind : KindOf(unit.Definition));
        if (target == null)
        {
            // Cannot happen while capacity is respected (CanAdmit holds a finished troop); never exceed a group or the limit.
            Debug.LogError($"TroopGroups: no group has room for {unit.name} and the Group Limit ({GroupLimit}) allows no new group; it is counted but ungrouped.", unit);
            groupOf[unit] = null;
            Raise();
            return null;
        }

        target.members.Add(unit);
        groupOf[unit] = target;
        Raise();
        return target;
    }

    public static Group GroupOf(GroundUnit unit) => unit != null && groupOf.TryGetValue(unit, out Group g) ? g : null;

    public static bool IsMember(GroundUnit unit) => unit != null && groupOf.ContainsKey(unit);

    /// <summary>Takes a troop out of its group and frees its capacity (destroyed or permanently removed).</summary>
    public static bool Remove(GroundUnit unit)
    {
        if (ReferenceEquals(unit, null) || !groupOf.TryGetValue(unit, out Group g)) return false;
        groupOf.Remove(unit);
        if (g != null)
        {
            g.members.Remove(unit);
            if (g.members.Count == 0) groups.Remove(g);
        }

        Raise();
        return true;
    }

    private static int LowestFreeNumber()
    {
        int n = 1;
        for (int i = 0; i < groups.Count; i++)
        {
            if (groups[i].Number == n) n++;
            else if (groups[i].Number > n) break;
        }

        return n;
    }

    /// <summary>Drops troops destroyed without an Unregister call (Unity null) and reservations of orders whose base is gone. Returns how many.</summary>
    private static int PruneDestroyed()
    {
        List<GroundUnit> dead = null;
        foreach (KeyValuePair<GroundUnit, Group> kv in groupOf)
            if (kv.Key == null || !kv.Key.IsAlive) (dead ??= new List<GroundUnit>()).Add(kv.Key);
        scratchTokens.Clear();
        foreach (Reservation r in reservations)
            if (r.token is BaseUnitProduction.Order o && !o.IsLive) scratchTokens.Add(r.token); // base destroyed without OnDestroy
        int removed = scratchTokens.Count;
        foreach (object t in scratchTokens) reservations.Remove(Find(t));
        scratchTokens.Clear();
        if (dead == null) return removed;
        foreach (GroundUnit u in dead) Remove(u);
        return dead.Count + removed;
    }

    private static void Subscribe()
    {
        if (subscribed) return;
        subscribed = true;
        UnitRegistry.Unregistered += OnUnregistered;
    }

    private static void OnUnregistered(GroundUnit unit) => Remove(unit);

    private static void Raise()
    {
        Action handlers = Changed;
        if (handlers == null) return;
        foreach (Delegate d in handlers.GetInvocationList())
        {
            try { ((Action)d)(); }
            catch (Exception e) { Debug.LogException(e); }
        }
    }
}
