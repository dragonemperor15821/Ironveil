using UnityEngine;

/// <summary>
/// Troop deployment geometry shared by every ground unit, at Resources/IronveilUnitDeploymentSettings
/// (built-in defaults when the asset is missing).
///
/// Entrance values are BASE-ROOT units measured from the base's existing entrance reference, the Flak layout
/// (BaseFoundation.FlakLayout: entrance axis x = centre.x, front clear zone up to frontLimitZ, front = +Z), so they
/// follow every base type and orientation. Assembly values are world units in the entrance frame.
///
/// Measured 2026-12-03: both arena models have CLOSED gate doors baked into the wall mesh; their outer face sits
/// ~0.06 base units inside frontLimitZ on every variant (Tank family 0.436 vs 0.496, Air 0.514-0.526 vs 0.573).
/// Troops therefore emerge at the gate threshold (user decision): rear against the doors, then out along the axis.
/// </summary>
[CreateAssetMenu(menuName = "IRONVEIL/Units/Deployment Settings", fileName = "IronveilUnitDeploymentSettings")]
public sealed class UnitDeploymentSettings : ScriptableObject
{
    public const string ResourcePath = "IronveilUnitDeploymentSettings";

    [Header("Entrance (base-root units, relative to the Flak layout's frontLimitZ)")]
    [Tooltip("Outer face of the (closed) gate doors = frontLimitZ - this.")]
    [Min(0f)] public float doorSetbackLocal = 0.06f;
    [Tooltip("Gap between the doors and a freshly produced unit's rear.")]
    [Min(0f)] public float doorGapLocal = 0.004f;
    [Tooltip("Exit point (unit centre) = frontLimitZ + this + the unit's half length: clear of the entrance Flaks.")]
    [Min(0f)] public float exitClearanceLocal = 0.1f;

    [Header("Assembly area (world units, entrance frame)")]
    [Tooltip("Distance from the exit point to the first formation row.")]
    [Min(0f)] public float firstRowOffset = 0.9f;
    [Tooltip("Half width of the lane in front of the entrance that formation slots never use (keeps the entrance free).")]
    [Min(0f)] public float laneHalfWidth = 0.45f;
    [Min(0.1f)] public float columnSpacing = 0.8f;
    [Min(0.1f)] public float rowSpacing = 1.0f;
    [Tooltip("Primary formation: columns on each side of the lane.")]
    [Min(1)] public int columnsPerSide = 3;
    [Tooltip("Primary formation rows.")]
    [Min(1)] public int rows = 3;
    [Tooltip("Overflow: further columns per side / rows used when the primary formation is full or blocked.")]
    [Min(1)] public int overflowColumnsPerSide = 7;
    [Min(1)] public int overflowRows = 7;
    [Tooltip("Gap kept on each side of a vehicle (slot spacing, driving corridors, lane). Spacing is never below the largest " +
             "vehicle's size plus this. 0.045 keeps the original 98 positions for the Panzerkampfwagen 35(t).")]
    [Min(0f)] public float vehicleClearance = 0.045f;

    [Header("Group assembly (world units)")]
    [Tooltip("A produced troop joins an incomplete group only within this distance of its producing base (flat, from the " +
             "base centre); otherwise it stays at its base and forms a new group. 15 covers the whole original assembly " +
             "area (12.9) and stays below the typical distance to the next base. Not multiplied by the base scale.")]
    [Min(0f)] public float groupAssemblyRadius = 15f;

    [Header("Ammunition (world units)")]
    [Tooltip("A friendly base refills (sells) the ammunition of eligible troops within this distance (flat, from the base centre). " +
             "15 = the group assembly radius: the troops standing at the base, the whole original assembly area (12.9) " +
             "included. Not multiplied by the base scale.")]
    [Min(0f)] public float baseResupplyRadius = 15f;

    [Header("Dynamic overflow (no slot limit)")]
    [Tooltip("New formation slots validated per deployment attempt (spreads the work over frames; NOT a capacity limit).")]
    [Min(1)] public int maxSlotChecksPerAttempt = 128;
    [Tooltip("Seconds between attempts for a finished unit waiting for formation space (sooner when a slot is freed).")]
    [Min(0.05f)] public float formationRetrySeconds = 0.5f;

    [Header("Ground checks")]
    [Range(0f, 60f)] public float maxSlopeDegrees = 25f;
    [Tooltip("Extra clearance from river banks.")]
    [Min(0f)] public float waterMargin = 0.4f;
    [Tooltip("Extra clearance from rail corridors.")]
    [Min(0f)] public float railMargin = 0.3f;
    [Tooltip("Extra clearance from base footprints and hangars.")]
    [Min(0f)] public float obstacleMargin = 0.25f;
    [Tooltip("Sampling step along a path when checking it for water / rails.")]
    [Min(0.05f)] public float pathSampleStep = 0.25f;

    private static UnitDeploymentSettings cached;
    private static UnitDeploymentSettings defaults;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetForPlaySession() => cached = null;

    /// <summary>The project settings, or built-in defaults.</summary>
    public static UnitDeploymentSettings Current
    {
        get
        {
            if (cached == null) cached = Resources.Load<UnitDeploymentSettings>(ResourcePath);
            if (cached != null) return cached;
            if (defaults == null)
            {
                defaults = CreateInstance<UnitDeploymentSettings>();
                defaults.hideFlags = HideFlags.HideAndDontSave;
            }

            return defaults;
        }
    }
}
