using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>Combat Phase 1: who a base belongs to, as combat sees it (derived from BaseController.OwnerId).</summary>
public enum BaseAffiliation
{
    /// <summary>NEUTRAL: no owner (never hostile).</summary>
    Neutral = 0,
    /// <summary>The player's own base (PLAYER), the Home Base included.</summary>
    Player = 1,
    /// <summary>A game-generated NPC enemy base (NPC_ENEMY): not another human or AI player.</summary>
    NpcEnemy = 2,
    /// <summary>A base owned by another (future) enemy player: any other owner ID. Not simulated in this phase.</summary>
    EnemyPlayer = 3,
}

public static class BaseAffiliations
{
    public static BaseAffiliation OfOwner(string ownerId)
    {
        if (string.IsNullOrEmpty(ownerId) || ownerId == BaseController.NeutralOwnerId) return BaseAffiliation.Neutral;
        if (ownerId == BaseController.PlayerOwnerId) return BaseAffiliation.Player;
        if (ownerId == BaseController.NpcEnemyOwnerId) return BaseAffiliation.NpcEnemy;
        return BaseAffiliation.EnemyPlayer;
    }

    public static BaseAffiliation Of(BaseController b) => b != null ? OfOwner(b.OwnerId) : BaseAffiliation.Neutral;

    /// <summary>True for NPC enemy and enemy-player bases.</summary>
    public static bool IsEnemy(BaseController b)
    {
        BaseAffiliation a = Of(b);
        return a == BaseAffiliation.NpcEnemy || a == BaseAffiliation.EnemyPlayer;
    }
}

/// <summary>
/// A base's Flak complement: how many Flaks are constructed and their (shared, per-base) level. NPC enemy bases use
/// <see cref="NpcEnemyBases.StartingFlaks"/>; a future enemy player's base would pass whatever that player built.
/// </summary>
[Serializable]
public struct EnemyBaseFlakProfile
{
    [Min(0)] public int flakCount;
    [Min(1)] public int flakLevel;

    public EnemyBaseFlakProfile(int count, int level)
    {
        flakCount = count;
        flakLevel = level;
    }

    public override string ToString() => $"{flakCount} x L{flakLevel} Flak";
}

/// <summary>
/// General enemy-base setup (any category, any Flak complement). Uses only the EXISTING Flak systems: positions are the
/// approved FlakDefensiveLayout positions occupied in their default construction order (BaseFlakDefence.NextFreeSlot /
/// ConstructAtFlakLevel / LatestConstructedSlot), models, facing, scale and grounding come from BuildingPlacement and
/// FlakGrounding, and a level change uses BaseFlakDefence.ReplaceAllFlaks. Nothing here generates or moves a position.
/// </summary>
public static class EnemyBaseSetup
{
    /// <summary>
    /// Makes the base hold exactly <paramref name="profile"/>: missing Flaks are constructed in the next positions of the
    /// construction order, surplus ones (latest first) removed, and the shared level set. True on success.
    /// </summary>
    public static bool ApplyFlakComplement(BaseController controller, EnemyBaseFlakProfile profile, out string error)
    {
        error = string.Empty;
        BaseFlakDefence defence = BaseConstruction.GetDefence(controller);
        if (defence == null) { error = "base has no bound Flak defence"; return false; }
        if (profile.flakCount < 0 || profile.flakCount > defence.PlannedCount) { error = $"invalid Flak count {profile.flakCount}"; return false; }
        if (!FlakUpgradeRules.IsValidLevel(profile.flakLevel)) { error = $"invalid Flak level {profile.flakLevel}"; return false; }
        ConstructionSettings settings = ConstructionSettings.Load();
        BuildingDefinition flak = settings != null && settings.BuildingCatalog != null ? settings.BuildingCatalog.Get(BuildingType.Flak) : null;
        if (flak == null) { error = "no Flak definition"; return false; }

        while (defence.ConstructedCount > profile.flakCount)
        {
            BuildingSlot latest = defence.LatestConstructedSlot();
            if (latest == null || !defence.Demolish(latest.SlotId)) { error = "could not remove a surplus Flak"; return false; }
        }

        if (defence.FlakLevel != profile.flakLevel && defence.ConstructedCount > 0 &&
            !defence.ReplaceAllFlaks(flak, profile.flakLevel, out _, out error))
        {
            return false;
        }

        FlakGrounding.HeightQuery ground = BaseConstruction.FindTerrainQuery();
        while (defence.ConstructedCount < profile.flakCount)
        {
            // Level must equal the base's FlakLevel (all Flaks of a base share one level). With no Flak to replace, the
            // base level of an empty base stays at its starting level; profiles above L1 need at least one Flak first.
            if (defence.ConstructAtFlakLevel(flak, null, ground) == null) { error = "no free predefined Flak position"; return false; }
            if (defence.FlakLevel != profile.flakLevel && !defence.ReplaceAllFlaks(flak, profile.flakLevel, out _, out error)) return false;
        }

        BaseCombatState.For(controller)?.Refresh(true);
        return true;
    }

    /// <summary>
    /// Turns a base into an enemy base of <paramref name="affiliation"/> owned by <paramref name="ownerId"/> with the
    /// given Flak complement, its combat state and its concealment. Refuses the player's bases and the Home Base.
    /// </summary>
    public static bool MakeEnemyBase(BaseController controller, string ownerId, EnemyBaseFlakProfile profile, out string error)
    {
        error = string.Empty;
        if (controller == null) { error = "no base"; return false; }
        if (controller.IsHomeBase || controller.IsPlayerOwned) { error = "the player's bases are never enemy bases"; return false; }
        BaseAffiliation a = BaseAffiliations.OfOwner(ownerId);
        if (a != BaseAffiliation.NpcEnemy && a != BaseAffiliation.EnemyPlayer) { error = "not an enemy owner: " + ownerId; return false; }
        if (controller.OwnerId != ownerId)
        {
            if (controller.OwnerId == BaseController.NeutralOwnerId) controller.AssignGeneratedOwner(ownerId);
            else controller.SetOwner(ownerId);
        }

        if (!ApplyFlakComplement(controller, profile, out error)) return false;
        EnemyBaseConcealment.For(controller);
        return true;
    }
}

/// <summary>
/// Combat Phase 1: game-generated NPC enemy bases. Every generated MAP base (a GeneratedBase_* root under a BaseSpawner)
/// other than the player's Home Base becomes an NPC enemy base once its starting construction state is applied:
/// owner NPC_ENEMY, exactly <see cref="StartingFlaks"/> (2 x L1, which the existing InitialBuildingConfig already places
/// in construction-order positions 1 and 2, so nothing is rebuilt), a BaseCombatState and an EnemyBaseConcealment.
/// The Home Base keeps its owner and Flaks and only gets its BaseCombatState.
///
/// Driven by BaseFlakDefence.Changed (raised by BaseConstruction.InitialiseBase after the starting state), so base
/// generation, BaseSpawner and the construction bootstrap are unchanged and every (re)generation is covered. Play mode
/// only; idempotent (a converted base is never converted again).
/// </summary>
public static class NpcEnemyBases
{
    /// <summary>The NPC configuration: 2 Flaks, both L1. Only NPC code refers to it.</summary>
    public static readonly EnemyBaseFlakProfile StartingFlaks = new EnemyBaseFlakProfile(2, 1);

    private static bool subscribed;
    private static bool preparing; // ApplyFlakComplement may construct, which raises Changed again

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetForPlaySession() { subscribed = false; preparing = false; } // BaseFlakDefence clears its Changed event here

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Subscribe()
    {
        if (subscribed) return;
        BaseFlakDefence.Changed += OnDefenceChanged;
        subscribed = true;
    }

    private static void OnDefenceChanged(BaseFlakDefence defence)
    {
        if (!Application.isPlaying || defence == null || !defence.InitialStateApplied) return;
        BaseController controller = defence.GetComponent<BaseController>();
        if (controller == null) return;
        if (preparing || controller.GetComponent<BaseCombatState>() != null) return; // already prepared (later construct / demolish)
        preparing = true;
        try { Prepare(controller, out _); }
        finally { preparing = false; }
    }

    /// <summary>True when <paramref name="controller"/> is a generated map base (GeneratedBase_* root under a BaseSpawner).</summary>
    public static bool IsMapBase(BaseController controller)
    {
        if (controller == null) return false;
        for (Transform t = controller.transform; t != null; t = t.parent)
        {
            if (t.name.StartsWith(BaseConstructionBootstrap.GeneratedBasePrefix, StringComparison.Ordinal))
                return t.parent != null && t.parent.GetComponent<BaseSpawner>() != null;
        }

        return false;
    }

    public enum PrepareResult { NotAMapBase, NotInitialised, HomeBase, PlayerBase, AlreadyEnemy, Converted, Failed }

    /// <summary>
    /// Prepares one initialised base: the Home Base / player bases get their combat state only; a NEUTRAL map base becomes
    /// an NPC enemy base with <see cref="StartingFlaks"/>. A base already owned by an enemy is left as it is.
    /// </summary>
    public static PrepareResult Prepare(BaseController controller, out string error)
    {
        error = string.Empty;
        if (!IsMapBase(controller)) return PrepareResult.NotAMapBase;
        if (BaseConstruction.GetDefence(controller) == null) return PrepareResult.NotInitialised;
        if (controller.IsHomeBase) { BaseCombatState.For(controller); return PrepareResult.HomeBase; }
        if (controller.IsPlayerOwned) { BaseCombatState.For(controller); return PrepareResult.PlayerBase; }
        if (controller.OwnerId != BaseController.NeutralOwnerId) { BaseCombatState.For(controller); return PrepareResult.AlreadyEnemy; }
        if (!EnemyBaseSetup.MakeEnemyBase(controller, BaseController.NpcEnemyOwnerId, StartingFlaks, out error))
        {
            Debug.LogWarning($"NpcEnemyBases: {controller.BaseId}: {error}", controller);
            return PrepareResult.Failed;
        }

        return PrepareResult.Converted;
    }

    /// <summary>Every NPC enemy base currently in the scene.</summary>
    public static List<BaseController> FindAll()
    {
        var list = new List<BaseController>();
        foreach (BaseController b in UnityEngine.Object.FindObjectsByType<BaseController>(FindObjectsInactive.Exclude))
            if (BaseAffiliations.Of(b) == BaseAffiliation.NpcEnemy) list.Add(b);
        return list;
    }
}
