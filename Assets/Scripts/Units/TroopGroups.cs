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
/// Groups are filled in order (the lowest-numbered group of the troop's kind with room first); a new group is created
/// only when every group of that kind is full and the Group Limit allows another. Empty groups are dissolved. Session
/// state only (no save system).
///
/// RTS groups (2026-12-03): a group is also a unit of command. Selecting a group selects all its members
/// (UnitSelectionController.SelectGroup / double-click); a move order keeps each group together in one formation block
/// at its slowest member's speed (GroupFormation) and records the group's ANCHOR (destination and facing). A troop that
/// joins a group whose members were ordered away drives out to its place in that formation once it has left the base.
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

    /// <summary>Key of the shared default groups in the reservation counters (a Dictionary key cannot be null).</summary>
    private static readonly object DefaultKind = new object();

    private static readonly List<Group> groups = new List<Group>();
    private static readonly Dictionary<GroundUnit, Group> groupOf = new Dictionary<GroundUnit, Group>();
    /// <summary>Reservation token -> kind key (a UnitDefinition with its own group size, or DefaultKind).</summary>
    private static readonly Dictionary<object, object> reservations = new Dictionary<object, object>();
    private static readonly Dictionary<object, int> reservedPerKind = new Dictionary<object, int>();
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
        reservedPerKind.Clear();
    }

    /// <summary>Forgets every group, troop and reservation (tests, new world).</summary>
    public static void Clear()
    {
        groups.Clear();
        groupOf.Clear();
        reservations.Clear();
        reservedPerKind.Clear();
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
    /// The group a troop of <paramref name="definition"/> would join if it deployed now (the lowest-numbered group of its
    /// kind with room), or null when it would start a new group. Read-only; used to place it beside its group-mates.
    /// </summary>
    public static Group PeekGroupFor(UnitDefinition definition)
    {
        UnitDefinition kind = KindOf(definition);
        int per = SizeOfKind(kind);
        for (int i = 0; i < groups.Count; i++)
            if (ReferenceEquals(groups[i].Kind, kind) && groups[i].Count < per) return groups[i];
        return null;
    }

    private static int SizeOfKind(UnitDefinition kind) => kind != null ? Mathf.Max(1, kind.OwnGroupSize) : TroopsPerGroup;

    private static object Key(UnitDefinition kind) => kind != null ? (object)kind : DefaultKind;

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

    public static bool HasReservation(object token) => token != null && reservations.ContainsKey(token);

    /// <summary>Groups needed now: every existing group plus the new groups that reservations not fitting their kind's free places require.</summary>
    public static int GroupsInUse => GroupsRequired(null, false);

    /// <summary>
    /// How many more troops of <paramref name="definition"/> could enter production now: the free places left in the
    /// groups of its kind (after reservations) plus a full group's worth for every group the Group Limit still allows.
    /// </summary>
    public static int AvailableFor(UnitDefinition definition)
    {
        int? limit = GroupLimit;
        if (!limit.HasValue || limit.Value <= 0) return 0;
        UnitDefinition kind = KindOf(definition);
        int size = SizeOfKind(kind);
        CountKind(kind, out int kindGroups, out int kindMembers);
        reservedPerKind.TryGetValue(Key(kind), out int kindReserved);
        int needed = NewGroupsNeeded(kindGroups, kindMembers, kindReserved, size);
        long placesLeft = (long)(kindGroups + needed) * size - kindMembers - kindReserved;
        long freeGroups = Math.Max(0, limit.Value - GroupsRequired(null, false));
        return (int)Math.Min(int.MaxValue, Math.Max(0, placesLeft) + freeGroups * size);
    }

    /// <summary>Takes one capacity slot of the default group kind for <paramref name="token"/>. Idempotent.</summary>
    public static bool TryReserve(object token) => TryReserve(token, null);

    /// <summary>
    /// Takes one capacity slot for <paramref name="token"/> (an order of <paramref name="definition"/> entering production):
    /// accepted while every kind's groups, with this reservation, fit the Group Limit. Idempotent.
    /// </summary>
    public static bool TryReserve(object token, UnitDefinition definition)
    {
        if (token == null) return false;
        if (reservations.ContainsKey(token)) return true;
        Subscribe();
        UnitDefinition kind = KindOf(definition);
        if (!Fits(kind))
        {
            if (PruneDestroyed() == 0 || !Fits(kind)) return false;
        }

        object key = Key(kind);
        reservations.Add(token, key);
        reservedPerKind[key] = (reservedPerKind.TryGetValue(key, out int n) ? n : 0) + 1;
        Raise();
        return true;
    }

    /// <summary>Gives back the slot of an order that will not produce a troop (cancelled, refunded).</summary>
    public static void ReleaseReservation(object token)
    {
        if (token != null && DropReservation(token)) Raise();
    }

    private static bool DropReservation(object token)
    {
        if (!reservations.TryGetValue(token, out object key)) return false;
        reservations.Remove(token);
        if (reservedPerKind.TryGetValue(key, out int n))
        {
            if (n <= 1) reservedPerKind.Remove(key);
            else reservedPerKind[key] = n - 1;
        }

        return true;
    }

    private static bool Fits(UnitDefinition kind)
    {
        int? limit = GroupLimit;
        if (!limit.HasValue || limit.Value <= 0) return false;
        return GroupsRequired(kind, true) <= limit.Value;
    }

    /// <summary>
    /// Every existing group plus, per kind, the new groups needed for its reservations beyond its free places; with
    /// <paramref name="withExtra"/> one more reservation of <paramref name="extraKind"/> is counted. No allocation.
    /// </summary>
    private static int GroupsRequired(UnitDefinition extraKind, bool withExtra)
    {
        int total = groups.Count;
        object extraKey = Key(extraKind);
        bool extraCounted = false;
        foreach (KeyValuePair<object, int> kv in reservedPerKind)
        {
            UnitDefinition kind = kv.Key as UnitDefinition;
            int reserved = kv.Value;
            if (withExtra && ReferenceEquals(kv.Key, extraKey)) { reserved++; extraCounted = true; }
            CountKind(kind, out int g, out int m);
            total += NewGroupsNeeded(g, m, reserved, SizeOfKind(kind));
        }

        if (withExtra && !extraCounted)
        {
            CountKind(extraKind, out int g, out int m);
            total += NewGroupsNeeded(g, m, 1, SizeOfKind(extraKind));
        }

        return total;
    }

    private static int NewGroupsNeeded(int kindGroups, int kindMembers, int reserved, int size)
    {
        long room = (long)kindGroups * size - kindMembers;
        long over = reserved - Math.Max(0, room);
        return over <= 0 ? 0 : (int)((over + size - 1) / size);
    }

    private static void CountKind(UnitDefinition kind, out int groupCount, out int members)
    {
        groupCount = members = 0;
        for (int i = 0; i < groups.Count; i++)
        {
            if (!ReferenceEquals(groups[i].Kind, kind)) continue;
            groupCount++;
            members += groups[i].members.Count;
        }
    }

    // ------------------------------------------------------------------ membership

    /// <summary>
    /// A produced troop joins a group, converting <paramref name="token"/>'s reservation into membership: the
    /// lowest-numbered group of its kind with room, or a new group of that kind when all are full and the Group Limit
    /// allows it.
    /// </summary>
    public static Group Admit(GroundUnit unit, object token)
    {
        object reservedKey = null;
        if (token != null && reservations.TryGetValue(token, out reservedKey)) DropReservation(token);
        if (unit == null) { Raise(); return null; }
        Subscribe();
        if (groupOf.TryGetValue(unit, out Group existing) && existing != null) { Raise(); return existing; }

        UnitDefinition kind = reservedKey != null ? reservedKey as UnitDefinition : KindOf(unit.Definition);
        int per = SizeOfKind(kind);
        Group target = null;
        for (int i = 0; i < groups.Count && target == null; i++)
            if (ReferenceEquals(groups[i].Kind, kind) && groups[i].Count < per) target = groups[i];
        if (target == null)
        {
            int limit = GroupLimit ?? 0;
            if (groups.Count < limit)
            {
                target = new Group(LowestFreeNumber(), kind);
                groups.Add(target);
                groups.Sort((x, y) => x.Number.CompareTo(y.Number));
            }
        }

        if (target == null)
        {
            // Cannot happen while capacity is respected (a reservation guarantees room); never exceed a group or the limit.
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
        foreach (KeyValuePair<object, object> kv in reservations)
            if (kv.Key is BaseUnitProduction.Order o && !o.IsLive) scratchTokens.Add(kv.Key); // base destroyed without OnDestroy
        int removed = scratchTokens.Count;
        foreach (object t in scratchTokens) DropReservation(t);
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
