using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Every producible troop type, loaded from Resources/IronveilUnitCatalog. The Base Management Menu adds one
/// production option per entry (at the entry's category row / box), so a new unit only needs a definition here.
/// </summary>
[CreateAssetMenu(menuName = "IRONVEIL/Units/Unit Catalog", fileName = "IronveilUnitCatalog")]
public sealed class UnitCatalog : ScriptableObject
{
    public const string ResourcePath = "IronveilUnitCatalog";

    public List<UnitDefinition> units = new List<UnitDefinition>();

    private static UnitCatalog cached;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetForPlaySession() => cached = null;

    /// <summary>The project catalog (null when the asset is missing).</summary>
    public static UnitCatalog Load()
    {
        if (cached == null) cached = Resources.Load<UnitCatalog>(ResourcePath);
        return cached;
    }

    public UnitDefinition Find(string unitId)
    {
        if (units == null || string.IsNullOrEmpty(unitId)) return null;
        foreach (UnitDefinition d in units) if (d != null && d.unitId == unitId) return d;
        return null;
    }

    /// <summary>Rejects catalogs with invalid entries, duplicate IDs or two units in one menu box.</summary>
    public bool Validate(out string error)
    {
        error = null;
        var ids = new HashSet<string>();
        var boxes = new HashSet<(BaseMenuCategory, int)>();
        if (units == null) { error = "no unit list"; return false; }
        foreach (UnitDefinition d in units)
        {
            if (d == null) { error = "null entry"; return false; }
            if (!d.Validate(out string e)) { error = d.name + ": " + e; return false; }
            if (!ids.Add(d.unitId)) { error = "duplicate unitId " + d.unitId; return false; }
            if (!boxes.Add((d.menuCategory, d.menuBox))) { error = $"two units in {d.menuCategory} box {d.menuBox}"; return false; }
        }

        return true;
    }
}
