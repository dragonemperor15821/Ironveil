using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// The base types troop production distinguishes. Each value maps to the BaseFoundation.BaseType string BaseSpawner
/// uses ("Tank", "Heli Naval", ...). Hybrid bases are their own types with their own rules (no inheritance from their
/// parts). AirHeli is listed for the planned "Air Heli" base; no such base prefab exists in the project yet.
/// </summary>
public enum TroopBaseType
{
    Tank = 0,
    Heli = 1,
    Air = 2,
    Naval = 3,
    Rail = 4,
    HeliNaval = 5,
    HeliRail = 6,
    AirNaval = 7,
    AirRail = 8,
    AirHeli = 9,
}

public static class TroopBaseTypes
{
    public static readonly TroopBaseType[] All = (TroopBaseType[])Enum.GetValues(typeof(TroopBaseType));

    /// <summary>The BaseFoundation.BaseType string of a base type ("Heli Naval").</summary>
    public static string BaseTypeName(TroopBaseType type)
    {
        switch (type)
        {
            case TroopBaseType.HeliNaval: return "Heli Naval";
            case TroopBaseType.HeliRail: return "Heli Rail";
            case TroopBaseType.AirNaval: return "Air Naval";
            case TroopBaseType.AirRail: return "Air Rail";
            case TroopBaseType.AirHeli: return "Air Heli";
            default: return type.ToString();
        }
    }

    /// <summary>User-facing name ("Heli Naval Base").</summary>
    public static string DisplayName(TroopBaseType type) => BaseTypeName(type) + " Base";

    /// <summary>Parses a BaseFoundation.BaseType string (case and spacing tolerant).</summary>
    public static bool TryParse(string baseType, out TroopBaseType type)
    {
        type = TroopBaseType.Tank;
        if (string.IsNullOrWhiteSpace(baseType)) return false;
        string key = baseType.Replace(" ", string.Empty).Trim();
        if (key.EndsWith("Base", StringComparison.OrdinalIgnoreCase)) key = key.Substring(0, key.Length - 4);
        foreach (TroopBaseType t in All)
        {
            if (!string.Equals(BaseTypeName(t).Replace(" ", string.Empty), key, StringComparison.OrdinalIgnoreCase)) continue;
            type = t;
            return true;
        }

        return false;
    }

    /// <summary>The base type of a live base (its BaseFoundation), or false when it has none or an unknown one.</summary>
    public static bool TryGet(BaseController controller, out TroopBaseType type)
    {
        type = TroopBaseType.Tank;
        BaseFoundation f = controller != null ? controller.GetComponent<BaseFoundation>() : null;
        return f != null && TryParse(f.BaseType, out type);
    }
}

/// <summary>The single question every production path asks: may THIS base manufacture THIS unit?</summary>
public static class UnitEligibility
{
    public static bool IsEligible(UnitDefinition unit, TroopBaseType type)
    {
        UnitEligibilityTable table = UnitEligibilityTable.Current;
        return table != null && table.Allows(unit, type);
    }

    /// <summary>False for bases without a recognised base type (fail closed).</summary>
    public static bool IsEligible(BaseController controller, UnitDefinition unit) =>
        TroopBaseTypes.TryGet(controller, out TroopBaseType type) && IsEligible(unit, type);
}
