using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Row 1 Boxes 3-6: the level of each upgradable building on ONE base (Factory / Refinery, Military Central,
/// Power Plant, Base Command), kept on the base root next to BaseBuildingState. Added on demand by
/// BuildingUpgrades; independent of the base level (BaseLevelInfo) and of the Flak level (BaseFlakDefence).
///
/// When the building's model stands in its slot (the Factory / Refinery always does), the model's
/// BuildingInstance.BuildingLevel is authoritative (storage reads it); the stored value mirrors it. A building
/// whose slot is empty (Military Central, Power Plant and Base Command on generated bases) is tracked here
/// only, starting at L1.
///
/// Levels are not persisted (approved: everything resets on every Play session, like Gold, resources and Flaks).
/// </summary>
[DisallowMultipleComponent]
[AddComponentMenu("")]
public sealed class BaseBuildingLevels : MonoBehaviour
{
    [Serializable]
    private struct Entry
    {
        public BuildingType type;
        public int level;
    }

    [Serializable]
    private struct PaidGold
    {
        public BuildingType type;
        public long gold;
    }

    [SerializeField] private List<Entry> levels = new List<Entry>();
    [SerializeField] private List<PaidGold> paidGold = new List<PaidGold>();

    /// <summary>Raised after a building level on this base changed: (base levels, building type).</summary>
    public static event Action<BaseBuildingLevels, BuildingType> Changed;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStaticEvents() => Changed = null;

    /// <summary>True while an upgrade on this base is running (re-entrant and duplicate purchases are refused).</summary>
    public bool IsUpgrading { get; internal set; }

    /// <summary>The stored level of <paramref name="type"/> (its starting level when never upgraded: L1, or 0 for Row 2).</summary>
    public int StoredLevel(BuildingType type)
    {
        for (int i = 0; i < levels.Count; i++)
            if (levels[i].type == type) return BuildingUpgradeRules.Sanitize(type, levels[i].level);
        return BuildingUpgradeRules.StartingLevelOf(type);
    }

    /// <summary>True when a level has been stored for <paramref name="type"/> (an upgrade was bought on this base).</summary>
    public bool HasStoredLevel(BuildingType type)
    {
        for (int i = 0; i < levels.Count; i++)
            if (levels[i].type == type) return true;
        return false;
    }

    /// <summary>Sets the stored level (clamped into the building's range). Does not touch any model.</summary>
    public void SetStoredLevel(BuildingType type, int level)
    {
        level = BuildingUpgradeRules.Sanitize(type, level);
        for (int i = 0; i < levels.Count; i++)
        {
            if (levels[i].type != type) continue;
            levels[i] = new Entry { type = type, level = level };
            return;
        }

        levels.Add(new Entry { type = type, level = level });
    }

    /// <summary>
    /// Gold really spent on COMPLETED single-level upgrades of <paramref name="type"/> on this base (0 when none). The MAX
    /// price of Military Central / Power Plant is reduced by it. Never derived from the level: a level that was not bought
    /// earns nothing.
    /// </summary>
    public long GoldPaidForUpgrades(BuildingType type)
    {
        for (int i = 0; i < paidGold.Count; i++)
            if (paidGold[i].type == type) return paidGold[i].gold;
        return 0;
    }

    /// <summary>BuildingUpgrades.TryUpgrade, once per completed purchase (after the price was spent and the model placed).</summary>
    internal void RecordPaidUpgrade(BuildingType type, long gold)
    {
        if (gold <= 0) return;
        for (int i = 0; i < paidGold.Count; i++)
        {
            if (paidGold[i].type != type) continue;
            paidGold[i] = new PaidGold { type = type, gold = paidGold[i].gold + gold };
            return;
        }

        paidGold.Add(new PaidGold { type = type, gold = gold });
    }

    public void NotifyChanged(BuildingType type)
    {
        Action<BaseBuildingLevels, BuildingType> handlers = Changed;
        if (handlers == null) return;
        foreach (Delegate d in handlers.GetInvocationList())
        {
            try { ((Action<BaseBuildingLevels, BuildingType>)d)(this, type); }
            catch (Exception e) { Debug.LogException(e, this); }
        }
    }
}
