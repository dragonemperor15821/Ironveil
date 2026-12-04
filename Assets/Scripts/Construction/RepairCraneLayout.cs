using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>Which special repair crane a base type has in addition to its two perimeter cranes.</summary>
public enum RepairServiceKind
{
    /// <summary>Standard base: the two perimeter cranes only.</summary>
    None = 0,
    /// <summary>Naval base: a third crane stands in the water beside the Naval Hangar (boats can be repaired here).</summary>
    Naval = 1,
    /// <summary>Rail base: a third crane stands beside the railway tracks next to the Rail Hangar (trains can be repaired here).</summary>
    Rail = 2,
}

/// <summary>How a crane slot's model is seated after it is placed.</summary>
public enum RepairCraneSeat
{
    /// <summary>Terrain mean over the footprint, never below the foundation surface (FlakGrounding with foundation support).</summary>
    TerrainOrFoundation = 0,
    /// <summary>Terrain mean over the footprint only (off the foundation).</summary>
    Terrain = 1,
    /// <summary>The local river water surface, with a small draught (same rule as the Naval Hangar).</summary>
    Water = 2,
}

/// <summary>
/// Row 2 Box 7: the APPROVED, frozen Repair Crane positions. Planned capacity only: it never instantiates anything.
/// ModularFoundationBuilder creates the crane slots of every foundation from this asset, so a rebuild cannot drift.
///
/// Every base type has exactly one entry (matched on the exact base type name that BaseFoundation records, the same
/// identification WallInstallationLayout and the Flak layouts use). An entry holds:
///   - the two PERIMETER cranes, one each side of the base (the left one mirrors the right one about x = 0). Refinement
///     phase 2 (2026-12-02): they stand outside the side walls just behind the last Flak positions, TANGENT to the
///     circular wall (long axis along the curve), open bay facing straight out from the wall, healing zone a curved band
///     hugging the wall toward the back of the base (they used to stand in front, beside the entrance);
///   - the base's RepairServiceKind and, for Naval / Rail bases only, the one SERVICE crane: in the water beside the
///     Naval Hangar, or beside the tracks next to the Rail Hangar. The hangar of every route base stands at a fixed pose
///     relative to its main base (BaseSpawner places it from the measured hangar and base footprints), so the service
///     crane is a fixed base-local position too; its clearance to the water / track was verified on the generated world.
///
/// Coordinate convention (identical to WallInstallationLayout): base-ROOT local space, base-root units (runtime base scale
/// 6.5), +Z = front / entrance, +X = right looking out of the entrance, yaw about +Y. Model long axis = slot +X, the open
/// service bay faces slot +Z.
/// </summary>
[CreateAssetMenu(menuName = "IRONVEIL/Construction/Repair Crane Layout", fileName = "RepairCraneLayout")]
public sealed class RepairCraneLayout : ScriptableObject
{
    public const string SlotGroupName = "Repair Crane Slots";
    public const string RightSlotId = "RepairCrane_R";
    public const string LeftSlotId = "RepairCrane_L";
    public const string NavalSlotId = "RepairCrane_Naval";
    public const string RailSlotId = "RepairCrane_Rail";
    public const int PerimeterCranes = 2;

    public static string ServiceSlotId(RepairServiceKind kind) =>
        kind == RepairServiceKind.Naval ? NavalSlotId : kind == RepairServiceKind.Rail ? RailSlotId : null;

    /// <summary>Cranes per base: 2 on a standard base, 3 on a Naval or Rail base.</summary>
    public static int CraneCount(RepairServiceKind kind) => PerimeterCranes + (kind == RepairServiceKind.None ? 0 : 1);

    [Serializable]
    public struct Position
    {
        public string slotId;
        public Vector3 localPosition;
        public float yawDegrees;
        [Tooltip("Exact slot rotation (yaw only); authoritative for rebuilds.")]
        public Quaternion localRotation;
        [Tooltip("Reserved footprint (X by Z, slot frame) covering the L1 and L2 crane models at the entry's instance scale.")]
        public Vector2 reservedFootprint;
        public RepairCraneSeat seat;
        [Tooltip("Refinement phase 2: direction of the healing zone along the crane's long axis (slot X): +1 = slot +X, " +
                 "-1 = slot -X. Chosen so the zone runs around the base and away from the entrance. 0 is treated as +1.")]
        public float zoneDirection;

        [Tooltip("Refinement phase 2: the healing zone is a curved band that follows the circular base wall (perimeter " +
                 "cranes, which stand tangent to the wall). Off: a straight rectangle (Naval / Rail service cranes).")]
        public bool zoneFollowsWall;

        /// <summary>+1 or -1 (0 counts as +1).</summary>
        public float ZoneSign => zoneDirection < 0f ? -1f : 1f;
    }

    [Serializable]
    public sealed class Entry
    {
        public string layoutName;
        public string[] baseTypes = new string[0];
        public BaseLayoutFamily family;
        public RepairServiceKind service;
        [Tooltip("Instance scale of the perimeter cranes.")]
        public float perimeterScale;
        [Tooltip("Instance scale of the service crane (Naval / Rail only).")]
        public float serviceScale;
        public Position right;
        public Position left;
        public Position serviceCrane;

        public bool AppliesTo(string baseType)
        {
            foreach (string t in baseTypes) if (string.Equals(t, baseType, StringComparison.Ordinal)) return true;
            return false;
        }

        public int CraneCount => RepairCraneLayout.CraneCount(service);

        /// <summary>Positions in purchase order: right, left, then the service crane (when the base has one).</summary>
        public IEnumerable<Position> Positions()
        {
            yield return right;
            yield return left;
            if (service != RepairServiceKind.None) yield return serviceCrane;
        }

        public float ScaleOf(string slotId) => slotId == right.slotId || slotId == left.slotId ? perimeterScale : serviceScale;

        public bool TryGet(string slotId, out Position position)
        {
            foreach (Position p in Positions())
            {
                if (p.slotId == slotId) { position = p; return true; }
            }

            position = default;
            return false;
        }

        /// <summary>Structural self-check: slot ids, exact perimeter mirror, service crane present exactly for Naval / Rail.</summary>
        public bool Validate(out string error)
        {
            error = string.Empty;
            if (!(perimeterScale > 0f)) { error = $"{layoutName}: perimeter scale {perimeterScale}"; return false; }
            if (right.slotId != RightSlotId || left.slotId != LeftSlotId) { error = $"{layoutName}: perimeter slot ids {right.slotId}/{left.slotId}"; return false; }
            const float eps = 1e-5f;
            if (Mathf.Abs(right.localPosition.x + left.localPosition.x) > eps || Mathf.Abs(right.localPosition.z - left.localPosition.z) > eps ||
                Mathf.Abs(Mathf.DeltaAngle(right.yawDegrees, -left.yawDegrees)) > 1e-3f || right.reservedFootprint != left.reservedFootprint ||
                right.seat != left.seat || right.ZoneSign != -left.ZoneSign || right.zoneFollowsWall != left.zoneFollowsWall)
            {
                error = $"{layoutName}: perimeter cranes are not an exact mirror";
                return false;
            }

            if (right.localPosition.x <= 0f) { error = $"{layoutName}: right crane is not right of the entrance axis"; return false; }
            if (service == RepairServiceKind.None) return true;
            if (!(serviceScale > 0f)) { error = $"{layoutName}: service scale {serviceScale}"; return false; }
            if (serviceCrane.slotId != ServiceSlotId(service)) { error = $"{layoutName}: service slot id {serviceCrane.slotId} for {service}"; return false; }
            if (service == RepairServiceKind.Naval && serviceCrane.seat != RepairCraneSeat.Water) { error = $"{layoutName}: the Naval crane must stand in the water"; return false; }
            if (service == RepairServiceKind.Rail && serviceCrane.seat == RepairCraneSeat.Water) { error = $"{layoutName}: the Rail crane stands on the ground"; return false; }
            return true;
        }
    }

    [SerializeField] private List<Entry> entries = new List<Entry>();

    public IReadOnlyList<Entry> Entries => entries;

    public Entry ForBaseType(string baseType)
    {
        foreach (Entry e in entries) if (e != null && e.AppliesTo(baseType)) return e;
        return null;
    }

    /// <summary>The base type's special crane, or None when the type is unknown.</summary>
    public RepairServiceKind ServiceFor(string baseType)
    {
        Entry e = ForBaseType(baseType);
        return e != null ? e.service : RepairServiceKind.None;
    }

#if UNITY_EDITOR
    public void EditorSetEntries(List<Entry> newEntries)
    {
        entries = newEntries ?? new List<Entry>();
    }
#endif
}
