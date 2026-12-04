using UnityEngine;

/// <summary>
/// Troop GROUP capacity, at Resources/IronveilUnitGroupSettings (built-in defaults when the asset is missing):
/// how many units one troop group may hold (initially 5 tanks per group, user decision 2026-12-03).
///
/// Kept apart from production on purpose: the per-base production queue has no size limit and never reads this
/// value, and this value does not limit how many units can be queued or produced. It is also separate from the
/// player's Group Limit (how many groups the player may field: PlayerLimits / Group Extension). Groups themselves are
/// not implemented yet; this is their configurable capacity for when they are.
/// </summary>
[CreateAssetMenu(menuName = "IRONVEIL/Units/Group Settings", fileName = "IronveilUnitGroupSettings")]
public sealed class UnitGroupSettings : ScriptableObject
{
    public const string ResourcePath = "IronveilUnitGroupSettings";
    public const int DefaultUnitsPerGroup = 5;

    [Tooltip("Most units one troop group may hold. Does not affect the production queue.")]
    [Min(1)] public int unitsPerGroup = DefaultUnitsPerGroup;

    private static UnitGroupSettings cached;
    private static UnitGroupSettings defaults;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetForPlaySession() => cached = null;

    /// <summary>The project settings, or built-in defaults.</summary>
    public static UnitGroupSettings Current
    {
        get
        {
            if (cached == null) cached = Resources.Load<UnitGroupSettings>(ResourcePath);
            if (cached != null) return cached;
            if (defaults == null)
            {
                defaults = CreateInstance<UnitGroupSettings>();
                defaults.hideFlags = HideFlags.HideAndDontSave;
            }

            return defaults;
        }
    }
}
