using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Runtime ammunition of every live unit with a finite ammunition capacity (Row 8, 2026-12-08). It reuses the Row 6
/// specification fields (<see cref="UnitDefinition.ammunitionCapacity"/> / <see cref="UnitDefinition.ammunitionUnit"/>)
/// as the limit, and holds only the CURRENT count of each unit:
///   - a unit that fires ammunition (Karl-Gerät 4 shells, Katyusha 20 salvos, 194 mm GPF 40 shells) starts FULL, which is
///     exactly how it behaves today;
///   - the ammunition vehicles start FULL too (Ammunition Support Tank 40 supply loads, Karl Ammunition Tank 4 Karl
///     shells); they are refilled only by a purchase at a player-owned base (<see cref="AmmunitionRefill"/>, Row 8 menu);
///   - a count never leaves 0..capacity (every add / remove is clamped), so individual ammunition limits always hold.
/// Replenishment (revision 2026-12-08) is driven by CONSUMPTION only: <see cref="TryConsume"/> raises <see cref="Consumed"/>
/// and immediately asks <see cref="SupportVehicleSystem.ReplenishAfterConsumption"/> to transfer the same number of
/// rounds from a near eligible carrier (1:1). Nothing regenerates on a timer.
/// Units without a capacity (every other troop, and the M7 Priest / Wespe "unlimited") have no entry and are never
/// supplied.
///
/// Consumption is NOT wired into combat yet: the Row 6 artillery still fires without spending ammunition (its firing
/// behaviour belongs to the upcoming combat implementation). <see cref="TryConsume"/> is the single hook that
/// implementation calls per shot; replenishment then follows automatically.
/// Session state only (no persistence until the save system; see <see cref="Snapshot"/>).
/// </summary>
public static class UnitAmmunition
{
    private static readonly Dictionary<GroundUnit, int> counts = new Dictionary<GroundUnit, int>(16);
    private static bool subscribed;

    /// <summary>Raised after a count changed: (unit, previous, current).</summary>
    public static event System.Action<GroundUnit, int, int> Changed;

    /// <summary>Raised when a unit consumed ammunition through <see cref="TryConsume"/>: (unit, rounds consumed), before any replenishment.</summary>
    public static event System.Action<GroundUnit, int> Consumed;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetForPlaySession()
    {
        counts.Clear();
        Changed = null;
        Consumed = null;
        subscribed = false;
    }

    /// <summary>Forgets every count (tests).</summary>
    public static void Clear() => counts.Clear();

    /// <summary>True when <paramref name="unit"/> has a finite ammunition capacity (an ammunition user or a carrier).</summary>
    public static bool HasCapacity(GroundUnit unit) => unit != null && unit.Definition != null && unit.Definition.ammunitionCapacity > 0;

    /// <summary>The unit's capacity (0 = no ammunition limit).</summary>
    public static int Capacity(GroundUnit unit) => HasCapacity(unit) ? unit.Definition.ammunitionCapacity : 0;

    /// <summary>The count a unit starts with: its full capacity (ammunition users and ammunition vehicles alike).</summary>
    public static int InitialCount(UnitDefinition def) => def != null && def.ammunitionCapacity > 0 ? def.ammunitionCapacity : 0;

    /// <summary>Current count (0 for a unit without a capacity).</summary>
    public static int Get(GroundUnit unit)
    {
        if (!HasCapacity(unit)) return 0;
        EnsureSubscribed();
        if (!counts.TryGetValue(unit, out int n))
        {
            n = InitialCount(unit.Definition);
            counts[unit] = n;
        }

        return n;
    }

    /// <summary>Rounds still missing to the capacity.</summary>
    public static int Missing(GroundUnit unit) => Capacity(unit) - Get(unit);

    /// <summary>Adds up to <paramref name="amount"/>, never above the capacity; returns what was actually added.</summary>
    public static int Add(GroundUnit unit, int amount)
    {
        if (amount <= 0 || !HasCapacity(unit)) return 0;
        int before = Get(unit);
        int added = Mathf.Min(amount, Capacity(unit) - before);
        if (added <= 0) return 0;
        Set(unit, before + added);
        return added;
    }

    /// <summary>Removes up to <paramref name="amount"/> (never below 0); returns what was actually removed.</summary>
    public static int Remove(GroundUnit unit, int amount)
    {
        if (amount <= 0 || !HasCapacity(unit)) return 0;
        int before = Get(unit);
        int removed = Mathf.Min(amount, before);
        if (removed <= 0) return 0;
        Set(unit, before - removed);
        return removed;
    }

    /// <summary>
    /// Spends exactly <paramref name="amount"/> rounds (one consumption event), or nothing when fewer are left. Then
    /// raises <see cref="Consumed"/> and replenishes immediately from near eligible carriers, 1 round per round consumed,
    /// limited by the carriers' remaining ammunition and this unit's capacity
    /// (<see cref="SupportVehicleSystem.ReplenishAfterConsumption"/>). The hook for ammunition use in combat: nothing in
    /// combat calls it yet. Ammunition vehicles do not consume (they transfer), so they are refused here.
    /// </summary>
    public static bool TryConsume(GroundUnit unit, int amount)
    {
        if (amount <= 0 || !HasCapacity(unit) || unit.Definition.IsSupportVehicle || Get(unit) < amount) return false;
        Remove(unit, amount);
        Consumed?.Invoke(unit, amount);
        SupportVehicleSystem.ReplenishAfterConsumption(unit, amount);
        return true;
    }

    /// <summary>Sets a count, clamped to 0..capacity (save-system restore, tests).</summary>
    public static void Set(GroundUnit unit, int value)
    {
        if (!HasCapacity(unit)) return;
        EnsureSubscribed();
        int before = counts.TryGetValue(unit, out int b) ? b : InitialCount(unit.Definition);
        int now = Mathf.Clamp(value, 0, Capacity(unit));
        counts[unit] = now;
        if (now != before) Changed?.Invoke(unit, before, now);
    }

    /// <summary>The counts of every live unit with a capacity (for a future save system; read-only copy).</summary>
    public static Dictionary<GroundUnit, int> Snapshot()
    {
        var copy = new Dictionary<GroundUnit, int>(counts.Count);
        foreach (KeyValuePair<GroundUnit, int> kv in counts) if (kv.Key != null) copy[kv.Key] = kv.Value;
        return copy;
    }

    private static readonly List<GroundUnit> pruneBuffer = new List<GroundUnit>(4);

    /// <summary>Drops the counts of destroyed units (removed from the registry without a callback).</summary>
    public static void PruneDestroyed()
    {
        pruneBuffer.Clear();
        foreach (GroundUnit u in counts.Keys) if (u == null) pruneBuffer.Add(u);
        foreach (GroundUnit u in pruneBuffer) counts.Remove(u);
        pruneBuffer.Clear();
    }

    private static void EnsureSubscribed()
    {
        if (subscribed) return;
        subscribed = true;
        UnitRegistry.Unregistered += u => counts.Remove(u);
    }
}
