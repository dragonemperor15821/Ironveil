using System;
using UnityEngine;

/// <summary>How a Row 1 building option upgrades: one level per purchase (Boxes 3-6) or straight to the maximum (Boxes 7-9).</summary>
public enum BuildingUpgradeMode
{
    SingleLevel = 0,
    Max = 1,
}

/// <summary>
/// Base Management Menu: data for one Row 1 building upgrade option (Box 3 Factory / Refinery, Box 4 Military
/// Central, Box 5 Power Plant, Box 6 Base Command). One asset per building in Assets/UI/Resources
/// (IronveilFactoryUpgradeOption, IronveilMilitaryCentralUpgradeOption, IronveilPowerPlantUpgradeOption,
/// IronveilBaseCommandUpgradeOption). Boxes 7-9 use the same asset type in MAX mode (IronveilMilitaryCentralMaxOption,
/// IronveilPowerPlantMaxOption, IronveilFactoryMaxOption).
///
/// Holds presentation only: the building, its cell, the artwork of each level and the hover description.
/// Prices, levels and availability are NOT stored here; they come from BuildingUpgradeRules through
/// BuildingUpgrades.Evaluate. Independent of the Flak options (Boxes 1 and 2).
/// </summary>
[CreateAssetMenu(menuName = "IRONVEIL/Building Upgrade Option", fileName = "IronveilBuildingUpgradeOption")]
public sealed class BuildingUpgradeOptionConfig : ScriptableObject
{
    [Serializable]
    public struct LevelArtwork
    {
        [Min(1)] public int level;
        [Tooltip("Menu image of this building level (rendered from the real model, 357 x 281, like the Flak images).")]
        public Sprite sprite;
    }

    [Tooltip("The building this option upgrades (must be one of BuildingUpgradeRules.UpgradableTypes).")]
    public BuildingType buildingType = BuildingType.FactoryRefinery;

    [Tooltip("SingleLevel: one level per purchase (Boxes 3-6). Max: one purchase straight to the maximum level (Boxes 7-9).")]
    public BuildingUpgradeMode mode = BuildingUpgradeMode.SingleLevel;

    [Tooltip("Name shown in the hover panel title.")]
    public string displayName = "Factory";

    [Tooltip("Artwork per level, L1 to the maximum. The cell shows the CURRENT level; the hover preview shows the NEXT level.")]
    public LevelArtwork[] artwork = new LevelArtwork[0];

    [Tooltip("Badge shown on the cell when the building is at its maximum level.")]
    public string maxLevelLabel = "MAX LEVEL";

    [Header("Menu cell (0-based)")]
    [Tooltip("Grid row of the option. 0 = Row 1 (Construction 1).")]
    [Min(0)] public int row = 0;
    [Tooltip("Grid column of the option. 2 = Box 3, 3 = Box 4, 4 = Box 5, 5 = Box 6.")]
    [Min(0)] public int column = 2;
    [Tooltip("Gap between the artwork and the painted cell edge, as a fraction of the cell height.")]
    [Range(0f, 0.3f)] public float cellPadding = 0.08f;

    [Header("Click")]
    [Tooltip("After a purchase, further clicks on the same base are ignored for this long (unscaled seconds), so a double click never buys two levels.")]
    [Min(0f)] public float clickGuardSeconds = 0.35f;

    [Header("Hover text")]
    [TextArea(2, 5)]
    public string description = string.Empty;

    /// <summary>Resources path of the config asset for a building and mode, or null when there is no such option.</summary>
    public static string ResourcePathFor(BuildingType type, BuildingUpgradeMode mode)
    {
        if (mode == BuildingUpgradeMode.SingleLevel) return ResourcePathFor(type);
        switch (type)
        {
            case BuildingType.MilitaryCentral: return "IronveilMilitaryCentralMaxOption";
            case BuildingType.PowerPlant: return "IronveilPowerPlantMaxOption";
            case BuildingType.FactoryRefinery: return "IronveilFactoryMaxOption";
            default: return null;
        }
    }

    /// <summary>Resources path of the single-level config asset for a building, or null for a type without an option.</summary>
    public static string ResourcePathFor(BuildingType type)
    {
        switch (type)
        {
            case BuildingType.FactoryRefinery: return "IronveilFactoryUpgradeOption";
            case BuildingType.MilitaryCentral: return "IronveilMilitaryCentralUpgradeOption";
            case BuildingType.PowerPlant: return "IronveilPowerPlantUpgradeOption";
            case BuildingType.BaseCommand: return "IronveilBaseCommandUpgradeOption";
            // Row 2, Boxes 1-3.
            case BuildingType.MilitaryOffice: return "IronveilMilitaryOfficeUpgradeOption";
            case BuildingType.GroupExtension: return "IronveilGroupExtensionUpgradeOption";
            case BuildingType.ResourceOptimiser: return "IronveilResourceOptimiserUpgradeOption";
            // Row 2, Boxes 4-6 (paired wall installations).
            case BuildingType.JammerTower: return "IronveilJammerTowerUpgradeOption";
            case BuildingType.SightTower: return "IronveilSightTowerUpgradeOption";
            case BuildingType.Detector: return "IronveilDetectorUpgradeOption";
            // Row 2, Box 7 (Repair Cranes).
            case BuildingType.RepairCrane: return "IronveilRepairCraneUpgradeOption";
            default: return null;
        }
    }

    [Tooltip("Row 2 Box 7: the cell shows the NEXT purchasable level's artwork (L1 while not built, L2 after L1, the maximum " +
             "level's artwork with the MAX badge once fully upgraded) instead of the current level. Off for every other option.")]
    public bool cellShowsNextLevel;

    /// <summary>Artwork registered for an exact level, or null.</summary>
    public Sprite ArtworkForLevel(int level)
    {
        if (artwork == null) return null;
        for (int i = 0; i < artwork.Length; i++)
        {
            if (artwork[i].level == level && artwork[i].sprite != null) return artwork[i].sprite;
        }

        return null;
    }

    /// <summary>True for a MAX option (Boxes 7-9).</summary>
    public bool IsMax => mode == BuildingUpgradeMode.Max;

    /// <summary>True when every level L1..max of the building has artwork (MAX options: the maximum level's artwork).</summary>
    public bool HasCompleteArtwork()
    {
        int max = BuildingUpgradeRules.MaxLevel(buildingType);
        if (max <= 0) return false;
        if (IsMax) return BuildingUpgradeRules.HasMaxUpgrade(buildingType) && ArtworkForLevel(max) != null;
        for (int level = 1; level <= max; level++)
            if (ArtworkForLevel(level) == null) return false;
        return true;
    }

    /// <summary>
    /// Cell artwork: the CURRENT level (clamped into the building's range); MAX options always show the maximum level.
    /// A Row 2 building that is not built yet (level 0) shows its L1 image (what the free construction builds).
    /// </summary>
    public Sprite CellArtwork(int currentLevel) =>
        IsMax ? ArtworkForLevel(BuildingUpgradeRules.MaxLevel(buildingType))
              : cellShowsNextLevel ? PreviewArtwork(currentLevel)
              : ArtworkForLevel(Mathf.Max(1, BuildingUpgradeRules.Sanitize(buildingType, currentLevel)));

    /// <summary>Hover preview: the NEXT level, or the maximum level when fully upgraded (MAX options: always the maximum level).</summary>
    public Sprite PreviewArtwork(int currentLevel)
    {
        if (IsMax) return ArtworkForLevel(BuildingUpgradeRules.MaxLevel(buildingType));
        int level = BuildingUpgradeRules.Sanitize(buildingType, currentLevel);
        int next = BuildingUpgradeRules.NextLevel(buildingType, level);
        return ArtworkForLevel(next != 0 ? next : level);
    }
}
