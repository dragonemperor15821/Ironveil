using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Central troop-to-base compatibility configuration: for every unit, the base types allowed to manufacture it.
/// Kept apart from UnitDefinition (statistics, costs, combat) so production rules never live in troop scripts or stat
/// assets. Shared by every producible unit type (ground troops now; aircraft, helicopters, naval units and trains later).
///
/// FAIL CLOSED: a unit without an entry, or with an empty list, can be produced nowhere. Rules for future units are
/// therefore never assumed: they stay unproducible until their eligible base types are entered here.
/// Loaded from Resources/IronveilUnitEligibility.
/// </summary>
[CreateAssetMenu(menuName = "IRONVEIL/Units/Unit Eligibility Table", fileName = "IronveilUnitEligibility")]
public sealed class UnitEligibilityTable : ScriptableObject
{
    public const string ResourcePath = "IronveilUnitEligibility";

    [Serializable]
    public sealed class Entry
    {
        public UnitDefinition unit;
        [Tooltip("Base types that may manufacture the unit. Every other base type is refused.")]
        public List<TroopBaseType> eligibleBaseTypes = new List<TroopBaseType>();

        public bool Allows(TroopBaseType type) => eligibleBaseTypes != null && eligibleBaseTypes.Contains(type);
    }

    public List<Entry> entries = new List<Entry>();

    private static UnitEligibilityTable cached;

    /// <summary>TEST HOOK: replaces the Resources table (null restores it).</summary>
    public static UnitEligibilityTable Override;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetForPlaySession()
    {
        cached = null;
        Override = null;
    }

    public static UnitEligibilityTable Current
    {
        get
        {
            if (Override != null) return Override;
            if (cached == null) cached = Resources.Load<UnitEligibilityTable>(ResourcePath);
            return cached;
        }
    }

    public Entry Find(UnitDefinition unit)
    {
        if (unit == null || entries == null) return null;
        foreach (Entry e in entries) if (e != null && e.unit == unit) return e;
        return null;
    }

    public bool Allows(UnitDefinition unit, TroopBaseType type)
    {
        Entry e = Find(unit);
        return e != null && e.Allows(type);
    }

    /// <summary>Base types that may produce <paramref name="unit"/> (empty when none or not configured).</summary>
    public void GetEligible(UnitDefinition unit, List<TroopBaseType> output)
    {
        output.Clear();
        Entry e = Find(unit);
        if (e?.eligibleBaseTypes == null) return;
        foreach (TroopBaseType t in e.eligibleBaseTypes) if (!output.Contains(t)) output.Add(t);
    }

    public bool Validate(out string error)
    {
        error = null;
        var seen = new HashSet<UnitDefinition>();
        foreach (Entry e in entries)
        {
            if (e == null || e.unit == null) { error = "entry without a unit"; break; }
            if (!seen.Add(e.unit)) { error = $"{e.unit.displayName} listed twice"; break; }
        }

        return error == null;
    }
}
