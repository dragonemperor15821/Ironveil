using UnityEngine;

/// <summary>
/// Base Management Menu: presentation data for Row 1 Box 10, the production queue
/// (Assets/UI/Resources/IronveilProductionQueueOption.asset). Rules (capacity, fee, refunds) live in
/// ProductionQueueRules; every operation goes through ProductionQueueManager.
/// </summary>
[CreateAssetMenu(menuName = "IRONVEIL/Production Queue Option", fileName = "IronveilProductionQueueOption")]
public sealed class ProductionQueueOptionConfig : ScriptableObject
{
    public const string ResourcePath = "IronveilProductionQueueOption";

    [Tooltip("Box 10 artwork: the user-provided Queue.png (Assets/IRONVEIL/UI/Queue/Queue.png). While it is not imported the cell shows a text label.")]
    public Sprite artwork;

    [Tooltip("Text shown on the cell while no artwork is assigned.")]
    public string placeholderLabel = "PRODUCTION QUEUE";

    [Header("Menu cell (0-based)")]
    [Min(0)] public int row = 0;
    [Tooltip("9 = Box 10, the last box of Row 1.")]
    [Min(0)] public int column = 9;
    [Range(0f, 0.3f)] public float cellPadding = 0.08f;

    [Header("Window")]
    [Tooltip("Width of the docked queue window in screen pixels.")]
    [Min(280f)] public float windowWidth = 460f;
    [Tooltip("Gap between the menu panel and the docked window in screen pixels.")]
    [Min(0f)] public float windowGap = 8f;
    [Tooltip("Unused since the simplified queue window (2026-12-02, no order list); kept so existing assets load unchanged.")]
    [Range(1, 12)] public int visibleOrders = 6;

    [Header("Click")]
    [Tooltip("Repeated clicks on the same window control within this time (unscaled seconds) are ignored.")]
    [Min(0f)] public float clickGuardSeconds = 0.2f;

    [Header("Hover text")]
    [TextArea(2, 5)]
    public string description =
        "Queue Flaks and troops for this base. They share one queue of 300 items and are built one at a time. " +
        "Queue fee (Flaks only): 1 Gold per 10 (rounded up), refunded proportionally for unstarted Flaks you remove; " +
        "troops are paid in full when queued.";
}
