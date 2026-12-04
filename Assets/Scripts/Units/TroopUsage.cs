using System.Collections.Generic;
using Ironveil.Economy;
using UnityEngine;

/// <summary>
/// HUD "used / total" for Military and Economy (2026-12-03): a produced troop keeps the Military (and any Economy) it
/// was paid with IN USE while it exists. When it is destroyed or permanently removed (UnitRegistry.Unregistered) those
/// points are released back to the balance, exactly once per troop (the record is removed on release).
/// BaseUnitProduction records each deployed troop with the price it actually paid.
/// </summary>
public static class TroopUsage
{
    private static readonly Dictionary<GroundUnit, List<UnitCost>> held = new Dictionary<GroundUnit, List<UnitCost>>();
    private static bool subscribed;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetForPlaySession()
    {
        UnitRegistry.Unregistered -= OnUnregistered;
        subscribed = false;
        held.Clear();
    }

    /// <summary>Troops whose usage is held (tests).</summary>
    public static int HeldCount => held.Count;

    /// <summary>Records what <paramref name="unit"/> paid; only Military / Economy amounts are held.</summary>
    public static void Track(GroundUnit unit, IReadOnlyList<UnitCost> paid)
    {
        if (unit == null || paid == null) return;
        var usage = new List<UnitCost>(2);
        foreach (UnitCost c in paid) if (c.amount > 0 && ResourceLedger.TracksUsage(c.resource)) usage.Add(c);
        if (usage.Count == 0) return;
        if (!subscribed) { UnitRegistry.Unregistered += OnUnregistered; subscribed = true; }
        held[unit] = usage;
    }

    /// <summary>Releases a troop's held usage now (destroyed / removed). Returns false when nothing was held.</summary>
    public static bool Release(GroundUnit unit)
    {
        if (unit is null || !held.TryGetValue(unit, out List<UnitCost> usage)) return false;
        held.Remove(unit);
        ResourceManager resources = ResourceManager.Instance;
        if (resources != null && resources.Ledger != null)
            foreach (UnitCost c in usage) resources.Ledger.TryRelease(c.resource, c.amount);
        return true;
    }

    /// <summary>Forgets every record without releasing anything (new world: the ledger is not reset there).</summary>
    public static void Clear() => held.Clear();

    private static void OnUnregistered(GroundUnit unit) => Release(unit);
}
