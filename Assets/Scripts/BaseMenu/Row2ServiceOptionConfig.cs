using UnityEngine;

/// <summary>The three Row 2 service options (Boxes 8-10).</summary>
public enum Row2ServiceKind
{
    /// <summary>Box 8: 2x production of one resource for up to 15 hours.</summary>
    ResourceBoosting = 0,
    /// <summary>Box 9: halve the remaining time of the item under construction.</summary>
    HalfTimeBuilds = 1,
    /// <summary>Box 10: the emergency resource package (45 Gold, global 3-day cooldown).</summary>
    ImmediateResources = 2,
}

/// <summary>
/// Base Management Menu: presentation data for one Row 2 service option (Box 8 Resource Boosting, Box 9 Half-Time
/// Builds, Box 10 Immediate Resources). One asset per option in Assets/UI/Resources (see <see cref="ResourcePathFor"/>).
/// Presentation only: prices, limits and availability come from ResourceBoostRules / ProductionAccelerationPricing,
/// HalfTimeBuildRules and ImmediateResourcesRules through their services.
/// </summary>
[CreateAssetMenu(menuName = "IRONVEIL/Row 2 Service Option", fileName = "IronveilRow2ServiceOption")]
public sealed class Row2ServiceOptionConfig : ScriptableObject
{
    public Row2ServiceKind kind = Row2ServiceKind.ResourceBoosting;

    [Tooltip("Name shown in the hover panel and window titles.")]
    public string displayName = "Resource Boosting";

    [Tooltip("Cell artwork and hover preview (357 x 281, like the other menu images).")]
    public Sprite artwork;

    [Header("Menu cell (0-based)")]
    [Tooltip("1 = Row 2.")]
    [Min(0)] public int row = 1;
    [Tooltip("7 = Box 8, 8 = Box 9, 9 = Box 10.")]
    [Min(0)] public int column = 7;
    [Range(0f, 0.3f)] public float cellPadding = 0.08f;

    [Header("Click")]
    [Tooltip("After a purchase, further clicks on the same base are ignored for this long (unscaled seconds), so a double click never buys twice.")]
    [Min(0f)] public float clickGuardSeconds = 0.35f;

    [Header("Window (Box 8)")]
    [Tooltip("Width of the docked boost window in screen pixels.")]
    [Min(260f)] public float windowWidth = 400f;

    [Header("Hover text")]
    [TextArea(2, 5)]
    public string description = string.Empty;

    /// <summary>Resources path of the config asset of a service option.</summary>
    public static string ResourcePathFor(Row2ServiceKind kind)
    {
        switch (kind)
        {
            case Row2ServiceKind.ResourceBoosting: return "IronveilResourceBoostingOption";
            case Row2ServiceKind.HalfTimeBuilds: return "IronveilHalfTimeBuildsOption";
            case Row2ServiceKind.ImmediateResources: return "IronveilImmediateResourcesOption";
            default: return null;
        }
    }

    /// <summary>The Row 2 Box 8..10 options, in box order.</summary>
    public static readonly Row2ServiceKind[] Kinds =
    {
        Row2ServiceKind.ResourceBoosting, Row2ServiceKind.HalfTimeBuilds, Row2ServiceKind.ImmediateResources,
    };
}
