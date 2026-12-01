using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Row 2 Boxes 4-6: the APPROVED, frozen wall-installation positions (Sight Tower, Jammer Tower, Detector; one of
/// each on either side of the +Z entrance, outward from the entrance in that order) for each base layout family.
/// Planned capacity only: it never instantiates anything. ModularFoundationBuilder creates the six wall slots of
/// every foundation from this asset, so a rebuild can never drift from the approved values.
///
/// Coordinate convention (identical to FlakDefensiveLayout and the foundation prefabs):
///   - base-ROOT local space, base-root units (runtime base scale 6.5);
///   - +Z = base front / entrance, +X = right looking out of the entrance, +Y = up;
///   - angleDegrees = angle of the slot from the front axis about the structure centre (right side positive);
///   - the left slot mirrors the right one about x = centre.x (x mirrored, z equal, yaw negated). Its height
///     follows the wall top on its own side (the Air wall is not symmetric in height);
///   - localPosition.y = the height the installation model stands on: the wall seat, plus the mounting plinth
///     height where a plinth is required (the plinth hangs below the slot origin; the model is never altered).
/// </summary>
[CreateAssetMenu(menuName = "IRONVEIL/Construction/Wall Installation Layout", fileName = "WallInstallationLayout")]
public sealed class WallInstallationLayout : ScriptableObject
{
    public const int RequiredPositions = 6;
    public const string SlotGroupName = "Wall Installation Slots";

    /// <summary>Installation order outward from the entrance.</summary>
    public static readonly BuildingType[] Order = { BuildingType.SightTower, BuildingType.JammerTower, BuildingType.Detector };

    public static bool IsWallInstallation(BuildingType type) =>
        type == BuildingType.SightTower || type == BuildingType.JammerTower || type == BuildingType.Detector;

    public static string SlotId(BuildingType type, bool right) => type + (right ? "_R" : "_L");

    [Serializable]
    public struct Position
    {
        public string slotId;
        public BuildingType type;
        public bool right;
        [Tooltip("1 = nearest the entrance (Sight Tower) .. 3 = outermost (Detector).")]
        public int order;
        public float angleDegrees;
        [Tooltip("Common radial offset from the measured wall centreline (same on both sides).")]
        public float radialOffset;
        public float radius;
        [Tooltip("Extra yaw on top of the radial facing (mirrored on the left).")]
        public float yawOffsetDegrees;
        public Vector3 localPosition;
        public float yawDegrees;
        [Tooltip("Exact slot rotation (yaw only); authoritative for rebuilds.")]
        public Quaternion localRotation;
        [Tooltip("Reserved footprint (X by Z, slot frame): L1 and L2 including every moving part's full sweep and the plinth.")]
        public Vector2 reservedFootprint;
        [Tooltip("Wall top height the installation (or its plinth) rests on.")]
        public float wallSeatY;
        [Tooltip("Fraction of the resting footprint supported by the wall top (measured when frozen).")]
        public float wallSupport;
        [Tooltip("Mounting plinth bottom depth (radial, base-root units); 0 = no plinth, the model rests on the wall.")]
        public float plinthDepth;
        public float plinthHeight;
        [Tooltip("Plinth top / bottom rectangles (X by Z, slot frame) and their centre; zero when there is no plinth.")]
        public Vector2 plinthTopSize;
        public Vector2 plinthBottomSize;
        public Vector2 plinthCentre;
        public bool HasPlinth => plinthDepth > 0f;
    }

    [Serializable]
    public sealed class FamilyLayout
    {
        public string layoutName;
        public BaseLayoutFamily family;
        public string[] baseTypes = new string[0];
        public float instanceScale;
        public Vector2 centre;
        public float wallRadius;
        public List<Position> positions = new List<Position>();

        public bool TryGet(string slotId, out Position position)
        {
            foreach (Position p in positions)
            {
                if (p.slotId == slotId) { position = p; return true; }
            }

            position = default(Position);
            return false;
        }

        public bool AppliesTo(string baseType)
        {
            foreach (string t in baseTypes) if (string.Equals(t, baseType, StringComparison.Ordinal)) return true;
            return false;
        }

        /// <summary>Structural self-check: six unique slots, one pair per type, exact mirror, order outward from the entrance.</summary>
        public bool Validate(out string error)
        {
            error = string.Empty;
            if (positions.Count != RequiredPositions) { error = $"{layoutName}: {positions.Count} positions (expected {RequiredPositions})"; return false; }
            if (!(instanceScale > 0f)) { error = $"{layoutName}: instance scale {instanceScale}"; return false; }
            for (int i = 0; i < Order.Length; i++)
            {
                BuildingType type = Order[i];
                if (!TryGet(SlotId(type, true), out Position r) || !TryGet(SlotId(type, false), out Position l))
                {
                    error = $"{layoutName}: missing pair for {type}";
                    return false;
                }

                if (r.type != type || l.type != type || !r.right || l.right || r.order != i + 1 || l.order != i + 1)
                {
                    error = $"{layoutName}: {type} pair has wrong type/side/order";
                    return false;
                }

                const float eps = 1e-5f;
                if (Mathf.Abs((r.localPosition.x - centre.x) + (l.localPosition.x - centre.x)) > eps ||
                    Mathf.Abs(r.localPosition.z - l.localPosition.z) > eps ||
                    Mathf.Abs(Mathf.DeltaAngle(r.yawDegrees, -l.yawDegrees)) > 1e-3f ||
                    r.angleDegrees != l.angleDegrees || r.radialOffset != l.radialOffset || r.yawOffsetDegrees != l.yawOffsetDegrees ||
                    r.reservedFootprint != l.reservedFootprint || r.plinthDepth != l.plinthDepth)
                {
                    error = $"{layoutName}: {type} pair is not an exact mirror";
                    return false;
                }

                if (r.localPosition.x <= centre.x) { error = $"{layoutName}: {type} right slot is not right of the entrance axis"; return false; }
                if (i > 0 && TryGet(SlotId(Order[i - 1], true), out Position prev) && !(prev.angleDegrees < r.angleDegrees))
                {
                    error = $"{layoutName}: order violated ({Order[i - 1]} {prev.angleDegrees} >= {type} {r.angleDegrees})";
                    return false;
                }
            }

            return true;
        }
    }

    [SerializeField] private List<FamilyLayout> families = new List<FamilyLayout>();

    public IReadOnlyList<FamilyLayout> Families => families;

    public FamilyLayout ForFamily(BaseLayoutFamily family)
    {
        foreach (FamilyLayout f in families) if (f != null && f.family == family) return f;
        return null;
    }

    public FamilyLayout ForBaseType(string baseType)
    {
        foreach (FamilyLayout f in families) if (f != null && f.AppliesTo(baseType)) return f;
        return null;
    }

#if UNITY_EDITOR
    public void EditorSetFamilies(List<FamilyLayout> newFamilies)
    {
        families = newFamilies ?? new List<FamilyLayout>();
    }
#endif
}
