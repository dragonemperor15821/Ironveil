using UnityEngine;

/// <summary>
/// Runtime entry point to the construction data (loaded from Resources, the
/// same pattern as the Base Menu's FlakBuildOptionConfig): the building catalog,
/// the starting configuration (2 x L1 Flak + 1 x L1 Refinery) and the approved
/// Flak layouts. Data only.
/// </summary>
[CreateAssetMenu(menuName = "IRONVEIL/Construction/Construction Settings", fileName = "IronveilConstructionSettings")]
public sealed class ConstructionSettings : ScriptableObject
{
    public const string ResourcePath = "IronveilConstructionSettings";

    [SerializeField] private BuildingCatalog buildingCatalog;
    [SerializeField] private InitialBuildingConfig initialConfig;
    [SerializeField] private FlakLayoutCatalog flakLayouts;
    [Tooltip("Row 2 Boxes 4-6: the frozen wall-installation layout (mounting plinths of the paired installations).")]
    [SerializeField] private WallInstallationLayout wallInstallationLayout;
    [Tooltip("Row 2 Box 7: the frozen Repair Crane layout (2 perimeter cranes per base + the Naval / Rail service crane).")]
    [SerializeField] private RepairCraneLayout repairCraneLayout;
    [Tooltip("Row 2 Box 7: configurable repair values (proposed defaults).")]
    [SerializeField] private RepairCraneSettings repairCraneSettings;

    public BuildingCatalog BuildingCatalog => buildingCatalog;
    public InitialBuildingConfig InitialConfig => initialConfig;
    public FlakLayoutCatalog FlakLayouts => flakLayouts;
    public WallInstallationLayout WallInstallationLayout => wallInstallationLayout;
    public RepairCraneLayout RepairCraneLayout => repairCraneLayout;
    public RepairCraneSettings RepairCraneSettings => repairCraneSettings;
    public bool IsComplete => buildingCatalog != null && initialConfig != null && flakLayouts != null;

    private static ConstructionSettings cached;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetForPlaySession()
    {
        cached = null;
    }

    /// <summary>The project settings asset (Resources/IronveilConstructionSettings), or null.</summary>
    public static ConstructionSettings Load()
    {
        if (cached == null) cached = Resources.Load<ConstructionSettings>(ResourcePath);
        return cached;
    }

#if UNITY_EDITOR
    public void EditorInitialize(BuildingCatalog catalog, InitialBuildingConfig config, FlakLayoutCatalog layouts,
        WallInstallationLayout wallLayout = null)
    {
        buildingCatalog = catalog;
        initialConfig = config;
        flakLayouts = layouts;
        wallInstallationLayout = wallLayout;
    }

    public void EditorSetRepairCrane(RepairCraneLayout layout, RepairCraneSettings craneSettings)
    {
        repairCraneLayout = layout;
        repairCraneSettings = craneSettings;
    }
#endif
}
