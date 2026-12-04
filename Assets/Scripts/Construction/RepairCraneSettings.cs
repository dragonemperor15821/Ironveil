using UnityEngine;

/// <summary>
/// Row 2 Box 7: the configurable Repair Crane gameplay values (read only by RepairCraneService / RepairCraneZones).
/// Referenced from ConstructionSettings; a missing asset falls back to the same defaults.
///
/// Refinement phase 2 (2026-12-02, approved values):
///   - Repair rate: 2% of a unit's maximum health per MINUTE (full repair from 0 in 50 minutes). Replaces 1%/s.
///   - Healing zone: a RECTANGLE per crane, 8 tiles long and 4 tiles wide, replacing the 1.25-base-width circle. It starts
///     at one end of the crane and runs along the crane's long axis around the base (never toward the entrance), on the
///     crane's open-bay side (RepairCraneZones).
///   - Tile size: a dedicated, configurable GAMEPLAY tile of 0.5 world units (metres), approved 2026-12-02, so the
///     8 x 4 tile zone measures 4 x 2 m. It is deliberately independent of the terrain mesh / heightmap resolution.
/// </summary>
[CreateAssetMenu(menuName = "IRONVEIL/Construction/Repair Crane Settings", fileName = "RepairCraneSettings")]
public sealed class RepairCraneSettings : ScriptableObject
{
    /// <summary>Approved: share of a unit's maximum health restored per minute (0.02 = full repair from 0 in 50 min).</summary>
    public const float DefaultRepairFractionPerMinute = 0.02f;
    /// <summary>Approved healing zone length (along the crane), in map tiles.</summary>
    public const float DefaultZoneLengthTiles = 8f;
    /// <summary>Approved healing zone breadth (across the crane), in map tiles.</summary>
    public const float DefaultZoneBreadthTiles = 4f;
    /// <summary>Approved gameplay tile size in world units (metres).</summary>
    public const float DefaultTileSizeWorldUnits = 0.5f;

    [Tooltip("Default 0.02 (2% per minute, full repair in 50 minutes): share of maximum health restored per minute, the same at L1 and L2 (L2 only adds allied units).")]
    [SerializeField, Range(0.0001f, 1f)] private float repairFractionPerMinute = DefaultRepairFractionPerMinute;
    [Tooltip("Healing zone length along the crane, in map tiles (default 8).")]
    [SerializeField, Min(0.1f)] private float zoneLengthTiles = DefaultZoneLengthTiles;
    [Tooltip("Healing zone breadth across the crane, in map tiles (default 4).")]
    [SerializeField, Min(0.1f)] private float zoneBreadthTiles = DefaultZoneBreadthTiles;
    [Tooltip("Gameplay tile size in world units / metres (default 0.5: the 8 x 4 tile zone is 4 x 2 m). Not tied to the terrain resolution.")]
    [SerializeField, Min(0.01f)] private float tileSizeWorldUnits = DefaultTileSizeWorldUnits;

    public float RepairFractionPerMinute => repairFractionPerMinute;
    public float RepairFractionPerSecond => repairFractionPerMinute / 60f;
    public float ZoneLengthTiles => zoneLengthTiles;
    public float ZoneBreadthTiles => zoneBreadthTiles;
    public float TileSizeWorldUnits => tileSizeWorldUnits;

    public static float FractionPerMinute(RepairCraneSettings s) => s != null ? s.repairFractionPerMinute : DefaultRepairFractionPerMinute;
    public static float FractionPerSecond(RepairCraneSettings s) => FractionPerMinute(s) / 60f;
    public static float LengthTiles(RepairCraneSettings s) => s != null ? s.zoneLengthTiles : DefaultZoneLengthTiles;
    public static float BreadthTiles(RepairCraneSettings s) => s != null ? s.zoneBreadthTiles : DefaultZoneBreadthTiles;

    /// <summary>Seconds for a full repair from 0 to 100% at the configured rate (3,000 s = 50 min by default).</summary>
    public static float SecondsForFullRepair(RepairCraneSettings s) => 1f / FractionPerSecond(s);

    /// <summary>World units per gameplay tile (the asset's value, or the approved 0.5 without an asset).</summary>
    public static float TileSize(RepairCraneSettings s) => s != null && s.tileSizeWorldUnits > 0f ? s.tileSizeWorldUnits : DefaultTileSizeWorldUnits;

#if UNITY_EDITOR
    public void EditorInitialize(float fractionPerMinute, float lengthTiles, float breadthTiles, float tileSize)
    {
        repairFractionPerMinute = fractionPerMinute;
        zoneLengthTiles = lengthTiles;
        zoneBreadthTiles = breadthTiles;
        tileSizeWorldUnits = tileSize;
    }
#endif
}
