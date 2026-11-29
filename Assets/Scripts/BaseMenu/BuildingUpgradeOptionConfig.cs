using System;
using UnityEngine;

/// <summary>
/// Base Management Menu: data for one Row 1 building upgrade option (Box 3 Factory / Refinery, Box 4 Military
/// Central, Box 5 Power Plant, Box 6 Base Command). One asset per building in Assets/UI/Resources
/// (IronveilFactoryUpgradeOption, IronveilMilitaryCentralUpgradeOption, IronveilPowerPlantUpgradeOption,
/// IronveilBaseCommandUpgradeOption).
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

    /// <summary>Resources path of the config asset for a building, or null for a type without an option.</summary>
    public static string ResourcePathFor(BuildingType type)
    {
        switch (type)
        {
            case BuildingType.FactoryRefinery: return "IronveilFactoryUpgradeOption";
            case BuildingType.MilitaryCentral: return "IronveilMilitaryCentralUpgradeOption";
            case BuildingType.PowerPlant: return "IronveilPowerPlantUpgradeOption";
            case BuildingType.BaseCommand: return "IronveilBaseCommandUpgradeOption";
            default: return null;
        }
    }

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

    /// <summary>True when every level L1..max of the building has artwork.</summary>
    public bool HasCompleteArtwork()
    {
        int max = BuildingUpgradeRules.MaxLevel(buildingType);
        if (max <= 0) return false;
        for (int level = 1; level <= max; level++)
            if (ArtworkForLevel(level) == null) return false;
        return true;
    }

    /// <summary>Cell artwork: the CURRENT level (clamped into the building's range).</summary>
    public Sprite CellArtwork(int currentLevel) => ArtworkForLevel(BuildingUpgradeRules.Sanitize(buildingType, currentLevel));

    /// <summary>Hover preview: the NEXT level, or the maximum level when fully upgraded.</summary>
    public Sprite PreviewArtwork(int currentLevel)
    {
        int level = BuildingUpgradeRules.Sanitize(buildingType, currentLevel);
        int next = BuildingUpgradeRules.NextLevel(buildingType, level);
        return ArtworkForLevel(next != 0 ? next : level);
    }
}
