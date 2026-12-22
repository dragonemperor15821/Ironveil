using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// The player's aircraft groups: one aircraft type per group, filled to that type's configured group size, then a new group.
/// Independent of TroopGroups: aircraft are never counted in troop groups, troop capacity or the Group Limit, and never join a
/// ground formation. As with troops, a new aircraft only joins a group that still has a member near its base. No limit on the
/// number of aircraft groups has been specified, so none applies.
/// Ammunition is the members' own (UnitAmmunition), so every group has its own total.
/// </summary>
public static class AircraftGroups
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
        public UnitDefinition Kind { get; }
        public int Size => Mathf.Max(1, Kind.OwnGroupSize);
        public IReadOnlyList<GroundUnit> Members => members;
        public int Count => members.Count;

        public int AliveCount
        {
            get
            {
                int n = 0;
                for (int i = 0; i < members.Count; i++) if (members[i] != null && members[i].IsAlive) n++;
                return n;
            }
        }
    }

    private static readonly List<Group> groups = new List<Group>();
    private static readonly Dictionary<GroundUnit, Group> groupOf = new Dictionary<GroundUnit, Group>();
    private static bool subscribed;

    /// <summary>Raised when an aircraft joined or left a group.</summary>
    public static event Action Changed;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetForPlaySession()
    {
        UnitRegistry.Unregistered -= Leave;
        subscribed = false;
        Changed = null;
        Clear();
    }

    /// <summary>Groups in number order.</summary>
    public static IReadOnlyList<Group> Groups => groups;
    public static int AircraftCount => groupOf.Count;

    public static void Clear()
    {
        groups.Clear();
        groupOf.Clear();
    }

    public static Group GroupOf(GroundUnit unit) => !(unit is null) && groupOf.TryGetValue(unit, out Group g) ? g : null;

    /// <summary>Groups of <paramref name="kind"/>.</summary>
    public static int CountOf(UnitDefinition kind)
    {
        int n = 0;
        foreach (Group g in groups) if (g.Kind == kind) n++;
        return n;
    }

    /// <summary>Puts a produced aircraft into a group of its type at <paramref name="producer"/>, or a new one. Null for anything else than an aircraft.</summary>
    public static Group Admit(GroundUnit unit, BaseController producer)
    {
        if (unit == null || unit.Definition == null || !unit.Definition.IsAirborne) return null;
        if (groupOf.TryGetValue(unit, out Group current)) return current;
        if (!subscribed) { UnitRegistry.Unregistered += Leave; subscribed = true; }
        Group joined = null;
        foreach (Group g in groups)
            if (g.Kind == unit.Definition && g.Count < g.Size && IsLocal(g, unit, producer)) { joined = g; break; }
        if (joined == null)
        {
            int number = 1;
            while (groups.Exists(g => g.Number == number)) number++;
            joined = new Group(number, unit.Definition);
            groups.Add(joined);
            groups.Sort((a, b) => a.Number.CompareTo(b.Number));
        }

        joined.members.Add(unit);
        groupOf[unit] = joined;
        Changed?.Invoke();
        return joined;
    }

    private static bool IsLocal(Group g, GroundUnit unit, BaseController producer)
    {
        Vector3 at = producer != null ? producer.transform.position : unit.transform.position;
        float reach = UnitDeploymentSettings.Current.groupAssemblyRadius;
        foreach (GroundUnit m in g.members)
        {
            if (m == null || !m.IsAlive || m.OwnerId != unit.OwnerId) continue;
            Vector3 d = m.transform.position - at;
            if (d.x * d.x + d.z * d.z <= reach * reach) return true;
        }

        return false;
    }

    private static void Leave(GroundUnit unit)
    {
        if (unit is null || !groupOf.TryGetValue(unit, out Group g)) return;
        groupOf.Remove(unit);
        g.members.Remove(unit);
        if (g.members.Count == 0) groups.Remove(g);
        Changed?.Invoke();
    }
}
