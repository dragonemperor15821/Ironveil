using UnityEngine;

/// <summary>
/// Row 2 Box 7: seats a newly placed Repair Crane model (only its world Y changes; position, facing and scale stay as
/// placed):
///   TerrainOrFoundation / Terrain - FlakGrounding over the slot's reserved footprint through the world terrain provider
///                                   (perimeter cranes never go below the foundation apron; the Rail crane on the terrain);
///   Water                         - the Naval dock crane floats on the local river water surface (the nearest point of the
///                                   river route, whose Y is the water level) with a draught of WaterDraughtFraction of
///                                   the model height, the same rule BaseSpawner uses for the Naval Hangar.
/// Without a world (no terrain provider / river, e.g. tests) the model stays at the slot's frozen local height.
/// </summary>
public static class RepairCraneSeating
{
    /// <summary>Share of the crane model's height below the water line (BaseSpawner's MaxNavalHangarDraughtFraction).</summary>
    public const float WaterDraughtFraction = 0.1f;
    /// <summary>The river must pass within this many base widths of the slot to seat on it.</summary>
    public const float MaxRiverDistanceBaseUnits = 0.6f;

    public static bool Seat(BaseController controller, BuildingSlot slot, RepairCraneLayout.Position position)
    {
        if (controller == null || slot == null || slot.Occupant == null) return false;
        switch (position.seat)
        {
            case RepairCraneSeat.Water:
                return TrySeatOnWater(controller.transform, slot);
            default:
                FlakGrounding.HeightQuery ground = BaseConstruction.FindTerrainQuery();
                return ground != null && FlakGrounding.Ground(slot, controller.transform, ground, out _);
        }
    }

    private static bool TrySeatOnWater(Transform baseRoot, BuildingSlot slot)
    {
        Vector3 p = slot.transform.position;
        float best = float.PositiveInfinity, waterY = 0f;
        foreach (RiverGenerator river in Object.FindObjectsByType<RiverGenerator>(FindObjectsSortMode.None))
        {
            var route = river.GeneratedRoute;
            for (int i = 0; i + 1 < route.Count; i++)
            {
                Vector2 a = new Vector2(route[i].x, route[i].z), b = new Vector2(route[i + 1].x, route[i + 1].z), q = new Vector2(p.x, p.z);
                Vector2 ab = b - a;
                float t = ab.sqrMagnitude > 0f ? Mathf.Clamp01(Vector2.Dot(q - a, ab) / ab.sqrMagnitude) : 0f;
                float d = (a + ab * t - q).sqrMagnitude;
                if (d < best) { best = d; waterY = Mathf.Lerp(route[i].y, route[i + 1].y, t); }
            }
        }

        float limit = MaxRiverDistanceBaseUnits * baseRoot.lossyScale.x;
        if (float.IsInfinity(best) || best > limit * limit) return false;
        Transform model = slot.Occupant.transform;
        float height = 0f;
        foreach (Renderer r in model.GetComponentsInChildren<Renderer>()) height = Mathf.Max(height, r.bounds.size.y);
        model.position = new Vector3(model.position.x, waterY - height * WaterDraughtFraction, model.position.z);
        return true;
    }
}
