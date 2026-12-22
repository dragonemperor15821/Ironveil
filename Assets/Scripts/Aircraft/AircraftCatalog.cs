using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>Rows of the aircraft menu, in the order printed on the artwork. Values are serialized; append only.</summary>
public enum AircraftRole
{
    AntiGround = 0,
    AntiAir = 1,
    AntiNaval = 2,
    AntiRail = 3,
    AntiBase = 4,
    Multipurpose = 5,
}

/// <summary>
/// Every producible aircraft and its place in the hangar menu, loaded from Resources/IronveilAircraftCatalog (written by
/// AircraftBuilder). Kept apart from UnitCatalog on purpose: that one fills the base menu and sizes the troop formations.
/// Which bases produce an aircraft is in the central UnitEligibilityTable, as for troops.
/// </summary>
public sealed class AircraftCatalog : ScriptableObject
{
    public const string ResourcePath = "IronveilAircraftCatalog";
    public const int SlotsPerRole = 8;

    [Serializable]
    public sealed class Entry
    {
        public UnitDefinition definition;
        public AircraftRole role;
        [Tooltip("1-based slot in the role's row.")]
        [Range(1, SlotsPerRole)] public int slot = 1;
        [Tooltip("Ground shadow: cell of the silhouette texture and its world width (AircraftShadowBuilder). 0 = none baked.")]
        public int shadowCell;
        public float shadowSize;
    }

    public List<Entry> entries = new List<Entry>();
    [Tooltip("See-through material of the stealth aircraft while it is not attacking (an asset, so builds contain its shader variant).")]
    public Material cloakedMaterial;
    [Tooltip("Material of the ground shadows (AircraftShadowBuilder).")]
    public Material shadowMaterial;

    public Material CloakedMaterialOf(UnitDefinition d) => d != null && d.stealth ? cloakedMaterial : null;

    private static AircraftCatalog cached;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetForPlaySession() => cached = null;

    /// <summary>The project catalog (null when the asset is missing).</summary>
    public static AircraftCatalog Load()
    {
        if (cached == null) cached = Resources.Load<AircraftCatalog>(ResourcePath);
        return cached;
    }

    /// <summary>The baked ground shadow of an aircraft, or null.</summary>
    public Entry ShadowOf(UnitDefinition d)
    {
        if (shadowMaterial != null) foreach (Entry e in entries) if (e != null && e.definition == d && e.shadowSize > 0f) return e;
        return null;
    }

    public UnitDefinition Find(string unitId)
    {
        foreach (Entry e in entries) if (e?.definition != null && e.definition.unitId == unitId) return e.definition;
        return null;
    }

    /// <summary>Rejects invalid definitions, an aircraft listed twice and two aircraft in one slot.</summary>
    public bool Validate(out string error)
    {
        error = null;
        var ids = new HashSet<string>();
        var slots = new HashSet<(AircraftRole, int)>();
        foreach (Entry e in entries)
        {
            if (e?.definition == null) { error = "null entry"; return false; }
            UnitDefinition d = e.definition;
            if (!d.Validate(out string invalid)) { error = d.name + ": " + invalid; return false; }
            if (!d.IsAirborne) { error = d.name + ": not an aircraft"; return false; }
            if (!ids.Add(d.unitId)) { error = d.unitId + " is listed twice"; return false; }
            if (e.slot < 1 || e.slot > SlotsPerRole || !slots.Add((e.role, e.slot))) { error = $"{d.name}: {e.role} slot {e.slot} is invalid or taken"; return false; }
        }

        return true;
    }
}
