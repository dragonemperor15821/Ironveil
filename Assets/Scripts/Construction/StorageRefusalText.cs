using System.Collections.Generic;
using System.Text;
using Ironveil.Economy;

/// <summary>
/// Task 2 fix (2026-12-03): the one explanation shown when a purchase is refused because a price does not fit the
/// player's storage (Flak construction, building upgrades, troop production). The HUD shows amounts only (no capacity),
/// so the message itself says which resource is over the limit and by how much, why that blocks the purchase, and how
/// storage grows: owning more bases and upgrading their Factory / Refinery (Row 1 Box 3; the Home Base's Factory adds a
/// special bonus, ResourceStorageExpansion), with a Resource Boost (Row 2 Box 8) raising the limits for a while.
/// </summary>
public static class StorageRefusalText
{
    public const string HowToExpand =
        "Capture more bases and upgrade their Factory / Refinery to expand storage (Row 1 Box 3; your Home Base's Factory adds a bonus). " +
        "A Resource Boost (Row 2 Box 8) raises the limits for a while.";

    /// <summary>
    /// "Storage too small: this turret's Iron price is 5,000 above your Iron storage limit. Production stops filling
    /// storage at that limit, so the price can never be collected. Capture more bases ...".
    /// </summary>
    /// <param name="subject">What was refused, e.g. "this turret", "this upgrade", "this unit".</param>
    /// <param name="overCapacity">Each resource whose price exceeds the storage limit, with the amount above it.</param>
    public static string Explain(string subject, IList<KeyValuePair<ResourceType, long>> overCapacity)
    {
        var sb = new StringBuilder("Storage too small: ");
        if (overCapacity == null || overCapacity.Count == 0)
        {
            sb.Append(subject).Append(" costs more than your storage can hold");
        }
        else
        {
            sb.Append(subject).Append(overCapacity.Count == 1 ? "'s price is " : "'s price is above your storage limit for ");
            if (overCapacity.Count == 1)
            {
                KeyValuePair<ResourceType, long> only = overCapacity[0];
                sb.Append(ResourceHudFormat.Amount(only.Value)).Append(' ').Append(only.Key)
                  .Append(" above your ").Append(only.Key).Append(" storage limit");
            }
            else
            {
                for (int i = 0; i < overCapacity.Count; i++)
                {
                    if (i > 0) sb.Append(i == overCapacity.Count - 1 ? " and " : ", ");
                    sb.Append(overCapacity[i].Key).Append(" (+").Append(ResourceHudFormat.Amount(overCapacity[i].Value)).Append(')');
                }
            }
        }

        sb.Append(". Production stops filling storage at the limit, so this price cannot be collected. ").Append(HowToExpand);
        return sb.ToString();
    }
}
