using UnityEngine;

/// <summary>
/// Row 2 Box 7: the configurable Repair Crane gameplay values. No existing system defines a repair rate or range (there is
/// no unit health system yet), so these approved defaults live here; they are read only by RepairCraneService.
/// Referenced from ConstructionSettings; a missing asset falls back to the same defaults.
/// </summary>
[CreateAssetMenu(menuName = "IRONVEIL/Construction/Repair Crane Settings", fileName = "RepairCraneSettings")]
public sealed class RepairCraneSettings : ScriptableObject
{
    /// <summary>Approved: share of a unit's maximum health restored per second (0.01 = full repair from 0 in 100 s).</summary>
    public const float DefaultRepairFractionPerSecond = 0.01f;
    /// <summary>Approved: a unit must stay within this distance of the base centre, in base-root units (1.0 = one base width; covers the hangar).</summary>
    public const float DefaultServiceRadius = 1.25f;

    [Tooltip("Default 0.01 (1%/s, full repair in 100 s): share of maximum health restored per second, the same at L1 and L2 (L2 only adds allied units).")]
    [SerializeField, Range(0.001f, 1f)] private float repairFractionPerSecond = DefaultRepairFractionPerSecond;
    [Tooltip("Default 1.25: repair range from the base centre in base-root units (the base is 1.0 wide; the hangars reach ~1.23).")]
    [SerializeField, Min(0.1f)] private float serviceRadius = DefaultServiceRadius;

    public float RepairFractionPerSecond => repairFractionPerSecond;
    public float ServiceRadius => serviceRadius;

    public static float FractionPerSecond(RepairCraneSettings s) => s != null ? s.repairFractionPerSecond : DefaultRepairFractionPerSecond;
    public static float Radius(RepairCraneSettings s) => s != null ? s.serviceRadius : DefaultServiceRadius;

#if UNITY_EDITOR
    public void EditorInitialize(float fraction, float radius)
    {
        repairFractionPerSecond = fraction;
        serviceRadius = radius;
    }
#endif
}
