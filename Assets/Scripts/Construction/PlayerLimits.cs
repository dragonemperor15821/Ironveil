using System;
using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

/// <summary>
/// Row 2: the approved gameplay effects of the Group Extension and the Military Office (the single source of these
/// values). Each building contributes per LEVEL, and every building on every base the player owns counts:
///   Group Extension   +1 maximum group limit per level      (L1 +1, L2 +2, L3 +3)
///   Military Office   +500 military capacity per level      (L1 +500, L2 +1,000, L3 +1,500)
/// The BASE group limit and the BASE military capacity are not finalized yet (HomeBaseResourceProfile leaves GroupLimit
/// unconfigured and Military without a capacity), so they are null here and nothing invents them: until they are set,
/// only the bonus totals exist and the effective values are reported as unknown.
/// </summary>
public static class PlayerLimitRules
{
    public const int GroupLimitPerLevel = 1;
    public const long MilitaryCapacityPerLevel = 500;

    /// <summary>Starting maximum group limit before any Group Extension. Not finalized: null.</summary>
    public static readonly int? BaseGroupLimit = null;

    /// <summary>Starting military capacity before any Military Office. Not finalized: null.</summary>
    public static readonly long? BaseMilitaryCapacity = null;

    /// <summary>Group limit bonus of ONE Group Extension at <paramref name="level"/> (0 when not built; levels above L3 count as L3).</summary>
    public static int GroupLimitBonus(int level) => Clamp(level) * GroupLimitPerLevel;

    /// <summary>Military capacity bonus of ONE Military Office at <paramref name="level"/> (0 when not built).</summary>
    public static long MilitaryCapacityBonus(int level) => Clamp(level) * MilitaryCapacityPerLevel;

    private static int Clamp(int level) => level <= 0 ? 0 : Math.Min(level, BuildingUpgradeRules.Row2MaxLevel);
}

/// <summary>The player's limits at one moment (PlayerLimits.Calculate). Plain data.</summary>
public struct PlayerLimitsSnapshot
{
    public int ownedBases;
    public int groupExtensions;
    public int groupLimitBonus;
    public int militaryOffices;
    public long militaryCapacityBonus;

    /// <summary>Base group limit + every Group Extension bonus, or null while the base value is not finalized.</summary>
    public int? EffectiveGroupLimit => PlayerLimitRules.BaseGroupLimit.HasValue ? PlayerLimitRules.BaseGroupLimit.Value + groupLimitBonus : (int?)null;

    /// <summary>Base military capacity + every Military Office bonus, or null while the base value is not finalized.</summary>
    public long? EffectiveMilitaryCapacity => PlayerLimitRules.BaseMilitaryCapacity.HasValue ? PlayerLimitRules.BaseMilitaryCapacity.Value + militaryCapacityBonus : (long?)null;

    public bool SameValues(PlayerLimitsSnapshot o) =>
        ownedBases == o.ownedBases && groupExtensions == o.groupExtensions && groupLimitBonus == o.groupLimitBonus &&
        militaryOffices == o.militaryOffices && militaryCapacityBonus == o.militaryCapacityBonus;

    public override string ToString() =>
        $"owned {ownedBases}, Group Extensions {groupExtensions} (+{groupLimitBonus} group limit), Military Offices {militaryOffices} (+{militaryCapacityBonus} military capacity)";
}

/// <summary>
/// Row 2: the player-wide limits fed by the Group Extension and the Military Office, ALWAYS recalculated from scratch
/// from the buildings standing on the bases the player currently owns - never incremented - so no bonus can be applied
/// twice (re-initialisation, repeated events, reloads of the scene or of a base, upgrades replacing models).
///
/// Recalculated when:
///   - a Group Extension or Military Office is placed, replaced (upgrade) or removed (BuildingPlacement.Changed);
///   - a base changes owner (BaseController.OwnerChanged) or falls (BaseController.BaseDestroyed);
///   - the Home Base changes (PlayerHomeBase.Changed, e.g. a New World);
///   - a base that contributed has been destroyed as a GameObject (detected when the limits are read).
///
/// Integration points (systems that do not exist yet; see PlayerLimitRules):
///   - the map's group system reads <see cref="Current"/>.EffectiveGroupLimit (or the bonus) to cap groups;
///   - once a base military capacity is finalized, it is applied to the ledger's Military capacity
///     (ResourceManager / TrySetCapacity), exactly like ResourceStorageExpansion applies storage;
///   - the HUD's GROUP LIMIT keeps showing "-" until a base group limit exists (no invented numbers).
/// </summary>
public static class PlayerLimits
{
    private static PlayerLimitsSnapshot current;
    private static readonly List<BaseController> contributors = new List<BaseController>();
    private static bool computed;
    private static bool attached;

    /// <summary>Raised after a recalculation changed any value.</summary>
    public static event Action<PlayerLimitsSnapshot> Changed;

    /// <summary>Number of recalculations performed (diagnostics / tests).</summary>
    public static int RecalculationCount { get; private set; }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        // The static events we listen to are reset at the same time (domain reload disabled), so re-attach lazily.
        Changed = null;
        attached = false;
        computed = false;
        contributors.Clear();
        current = default;
        RecalculationCount = 0;
    }

    /// <summary>The current limits (recalculated first when not computed yet or when a contributing base no longer exists).</summary>
    public static PlayerLimitsSnapshot Current
    {
        get
        {
            Attach();
            bool stale = !computed;
            for (int i = 0; i < contributors.Count && !stale; i++) if (contributors[i] == null) stale = true;
            if (stale) Recalculate();
            return current;
        }
    }

    /// <summary>Subscribes to the events that can change the limits (idempotent).</summary>
    public static void Attach()
    {
        if (attached) return;
        attached = true;
        BuildingPlacement.Changed += OnBuildingChanged;
        BaseController.OwnerChanged += OnOwnerChanged;
        BaseController.BaseDestroyed += OnBaseDestroyed;
        PlayerHomeBase.Changed += OnHomeBaseChanged;
    }

    /// <summary>Unsubscribes (tests).</summary>
    public static void Detach()
    {
        if (!attached) return;
        attached = false;
        BuildingPlacement.Changed -= OnBuildingChanged;
        BaseController.OwnerChanged -= OnOwnerChanged;
        BaseController.BaseDestroyed -= OnBaseDestroyed;
        PlayerHomeBase.Changed -= OnHomeBaseChanged;
        computed = false;
    }

    private static void OnBuildingChanged(BuildingSlot slot, BuildingType type)
    {
        if (type == BuildingType.GroupExtension || type == BuildingType.MilitaryOffice) Recalculate();
    }

    private static void OnOwnerChanged(BaseController controller, string previous, string next) => Recalculate();

    private static void OnBaseDestroyed(BaseController controller) => Recalculate();

    private static void OnHomeBaseChanged(BaseController home) => Recalculate();

    /// <summary>Rebuilds the limits from scratch and raises Changed when a value differs.</summary>
    public static PlayerLimitsSnapshot Recalculate()
    {
        PlayerLimitsSnapshot next = Calculate(contributors);
        RecalculationCount++;
        bool changed = !computed || !next.SameValues(current);
        current = next;
        computed = true;
        if (changed) RaiseChanged(next);
        return next;
    }

    /// <summary>
    /// Pure calculation over every active base the player owns: the sum of the Group Extension and Military Office bonuses
    /// of the models standing on those bases (each base has at most one of each, BuildingUpgrades.FindModel).
    /// </summary>
    public static PlayerLimitsSnapshot Calculate() => Calculate(null);

    private static PlayerLimitsSnapshot Calculate(List<BaseController> contributing)
    {
        contributing?.Clear();
        var snapshot = new PlayerLimitsSnapshot();
        foreach (BaseController controller in Object.FindObjectsByType<BaseController>(FindObjectsInactive.Exclude))
        {
            if (controller == null || !controller.IsPlayerOwned) continue;
            snapshot.ownedBases++;
            BuildingInstance ge = BuildingUpgrades.FindModel(controller, BuildingType.GroupExtension);
            BuildingInstance mo = BuildingUpgrades.FindModel(controller, BuildingType.MilitaryOffice);
            if (ge != null)
            {
                snapshot.groupExtensions++;
                snapshot.groupLimitBonus += PlayerLimitRules.GroupLimitBonus(ge.BuildingLevel);
            }

            if (mo != null)
            {
                snapshot.militaryOffices++;
                snapshot.militaryCapacityBonus += PlayerLimitRules.MilitaryCapacityBonus(mo.BuildingLevel);
            }

            if ((ge != null || mo != null) && contributing != null) contributing.Add(controller);
        }

        return snapshot;
    }

    private static void RaiseChanged(PlayerLimitsSnapshot snapshot)
    {
        Action<PlayerLimitsSnapshot> handlers = Changed;
        if (handlers == null) return;
        foreach (Delegate d in handlers.GetInvocationList())
        {
            try { ((Action<PlayerLimitsSnapshot>)d)(snapshot); }
            catch (Exception e) { Debug.LogException(e); }
        }
    }
}
