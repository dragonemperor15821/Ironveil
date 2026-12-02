using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// What a future unit must expose to be repaired by Repair Cranes. No unit system exists yet; nothing in the game
/// implements this today (the tests use fakes).
/// </summary>
public interface IRepairableUnit
{
    string OwnerId { get; }
    RepairUnitCategory Category { get; }
    bool IsAlive { get; }
    /// <summary>Current health / maximum health, 0..1.</summary>
    float HealthFraction { get; }
    Vector3 Position { get; }
    /// <summary>Restores <paramref name="fractionOfMaxHealth"/> of the unit's maximum health (clamped by the unit).</summary>
    void Repair(float fractionOfMaxHealth);
}

/// <summary>
/// Seam for the future alliance system: answers whether two owners are allied. Not implemented anywhere yet; while
/// RepairCraneService.Alliances is null no owner is ever allied with another.
/// </summary>
public interface IAllianceRelations
{
    bool AreAllied(string ownerA, string ownerB);
}

/// <summary>
/// Row 2 Box 7: runtime Repair Crane repairs. A unit is repaired by ONE base at a time while it stays eligible:
///   - the base exists, is owned by the player and has not fallen (a Flak still stands; same rule as every base option);
///   - the base has Repair Cranes (level >= 1, read from the standing crane models);
///   - RepairCraneRules: own units at L1+, allied units at L2 only (never anyone else); boats only at a Naval base, trains
///     only at a Rail base (the base type's RepairServiceKind from the frozen RepairCraneLayout);
///   - the unit is alive, damaged and within the service radius (RepairCraneSettings) of the base centre.
/// Every Tick re-evaluates every session, so a base that is captured, destroyed, loses its cranes or changes its owner
/// stops repairing at once; BaseController.OwnerChanged / BaseDestroyed also cancel that base's sessions immediately.
/// Runtime only (no persistence): sessions are cleared at the start of every Play session.
/// </summary>
public static class RepairCraneService
{
    public enum EndReason { Completed, NoLongerEligible, Cancelled }

    /// <summary>Optional alliance source (the future alliance system). Null: nobody is allied.</summary>
    public static IAllianceRelations Alliances { get; set; }

    /// <summary>Raised when a session ends: (unit, base, eligibility at the end, reason).</summary>
    public static event Action<IRepairableUnit, BaseController, RepairEligibility, EndReason> SessionEnded;

    private static readonly Dictionary<IRepairableUnit, BaseController> Sessions = new Dictionary<IRepairableUnit, BaseController>();
    private static readonly List<IRepairableUnit> Scratch = new List<IRepairableUnit>();

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetForPlaySession()
    {
        Sessions.Clear();
        SessionEnded = null;
        Alliances = null;
    }

    public static int ActiveCount => Sessions.Count;

    public static bool IsRepairing(IRepairableUnit unit) => unit != null && Sessions.ContainsKey(unit);

    public static BaseController RepairingBase(IRepairableUnit unit) =>
        unit != null && Sessions.TryGetValue(unit, out BaseController b) ? b : null;

    // ------------------------------------------------------------------ eligibility

    public static RepairRelation ResolveRelation(string baseOwnerId, string unitOwnerId)
    {
        if (string.IsNullOrEmpty(baseOwnerId) || string.IsNullOrEmpty(unitOwnerId)) return RepairRelation.Other;
        if (string.Equals(baseOwnerId, unitOwnerId, StringComparison.Ordinal)) return RepairRelation.Own;
        IAllianceRelations alliances = Alliances;
        return alliances != null && alliances.AreAllied(baseOwnerId, unitOwnerId) ? RepairRelation.Allied : RepairRelation.Other;
    }

    /// <summary>The base type's special crane (Naval / Rail / None) from the project's frozen RepairCraneLayout.</summary>
    public static RepairServiceKind ServiceOf(BaseController controller)
    {
        BaseFoundation foundation = controller != null ? controller.GetComponent<BaseFoundation>() : null;
        ConstructionSettings settings = ConstructionSettings.Load();
        RepairCraneLayout layout = settings != null ? settings.RepairCraneLayout : null;
        return foundation != null && layout != null ? layout.ServiceFor(foundation.BaseType) : RepairServiceKind.None;
    }

    /// <summary>The base's Repair Crane level (0 = none), from the standing crane models.</summary>
    public static int CraneLevel(BaseController controller) =>
        controller != null ? BuildingUpgrades.CurrentLevel(controller, BuildingType.RepairCrane) : BuildingUpgradeRules.NotBuiltLevel;

    public static bool IsBaseAvailable(BaseController controller)
    {
        if (controller == null || !controller.IsPlayerOwned) return false;
        BaseFlakDefence defence = BaseConstruction.GetDefence(controller);
        return defence == null || defence.ConstructedCount > 0;
    }

    /// <summary>Full eligibility of one unit at one base right now (ignores whether it is already being repaired).</summary>
    public static RepairEligibility Evaluate(BaseController controller, IRepairableUnit unit)
    {
        if (!IsBaseAvailable(controller)) return RepairEligibility.BaseUnavailable;
        if (unit == null || !unit.IsAlive || unit.HealthFraction >= 1f) return RepairEligibility.InvalidUnit;
        RepairEligibility rule = RepairCraneRules.Evaluate(CraneLevel(controller), ServiceOf(controller), unit.Category,
            ResolveRelation(controller.OwnerId, unit.OwnerId));
        if (rule != RepairEligibility.Eligible) return rule;
        return IsInRange(controller, unit.Position) ? RepairEligibility.Eligible : RepairEligibility.OutOfRange;
    }

    public static bool IsInRange(BaseController controller, Vector3 worldPosition)
    {
        Transform root = controller.transform;
        Vector3 local = root.InverseTransformPoint(worldPosition);
        local.y = 0f;
        return local.magnitude <= RepairCraneSettings.Radius(Settings());
    }

    private static RepairCraneSettings Settings()
    {
        ConstructionSettings settings = ConstructionSettings.Load();
        return settings != null ? settings.RepairCraneSettings : null;
    }

    // ------------------------------------------------------------------ sessions

    /// <summary>Starts repairing <paramref name="unit"/> at <paramref name="controller"/> when it is eligible (one base per unit).</summary>
    public static RepairEligibility TryBeginRepair(BaseController controller, IRepairableUnit unit)
    {
        if (IsRepairing(unit)) return RepairEligibility.AlreadyRepairing;
        RepairEligibility result = Evaluate(controller, unit);
        if (result != RepairEligibility.Eligible) return result;
        EnsureSubscribed();
        Sessions[unit] = controller;
        RepairCraneDriver.EnsureRunning();
        return RepairEligibility.Eligible;
    }

    /// <summary>Stops repairing a unit (e.g. it left or was ordered away). False when it was not being repaired.</summary>
    public static bool StopRepair(IRepairableUnit unit) => End(unit, RepairEligibility.Eligible, EndReason.Cancelled);

    /// <summary>Ends every session of one base (owner change, destruction).</summary>
    public static int CancelBase(BaseController controller)
    {
        Scratch.Clear();
        foreach (KeyValuePair<IRepairableUnit, BaseController> s in Sessions)
            if (s.Value == controller || s.Value == null) Scratch.Add(s.Key);
        foreach (IRepairableUnit u in Scratch) End(u, RepairEligibility.BaseUnavailable, EndReason.Cancelled);
        int n = Scratch.Count;
        Scratch.Clear();
        return n;
    }

    /// <summary>Applies <paramref name="deltaSeconds"/> of repair to every eligible session and ends the rest.</summary>
    public static void Tick(float deltaSeconds)
    {
        if (Sessions.Count == 0 || deltaSeconds <= 0f) return;
        float amount = RepairCraneSettings.FractionPerSecond(Settings()) * deltaSeconds;
        Scratch.Clear();
        Scratch.AddRange(Sessions.Keys);
        foreach (IRepairableUnit unit in Scratch)
        {
            if (!Sessions.TryGetValue(unit, out BaseController controller)) continue;
            bool alive = unit != null && unit.IsAlive;
            if (alive && unit.HealthFraction >= 1f) { End(unit, RepairEligibility.InvalidUnit, EndReason.Completed); continue; }
            RepairEligibility now = Evaluate(controller, unit);
            if (now != RepairEligibility.Eligible) { End(unit, now, EndReason.NoLongerEligible); continue; }
            unit.Repair(amount);
            if (unit.HealthFraction >= 1f) End(unit, RepairEligibility.InvalidUnit, EndReason.Completed);
        }

        Scratch.Clear();
    }

    /// <summary>Test / teardown helper: ends every session without raising events.</summary>
    public static void ClearAll()
    {
        Sessions.Clear();
    }

    private static bool End(IRepairableUnit unit, RepairEligibility eligibility, EndReason reason)
    {
        if (unit == null || !Sessions.TryGetValue(unit, out BaseController controller)) return false;
        Sessions.Remove(unit);
        Action<IRepairableUnit, BaseController, RepairEligibility, EndReason> handlers = SessionEnded;
        if (handlers != null)
        {
            foreach (Delegate d in handlers.GetInvocationList())
            {
                try { ((Action<IRepairableUnit, BaseController, RepairEligibility, EndReason>)d)(unit, controller, eligibility, reason); }
                catch (Exception e) { Debug.LogException(e); }
            }
        }

        return true;
    }

    /// <summary>Idempotent: (re)subscribes the cancel handlers (BaseController clears its static events per Play session).</summary>
    private static void EnsureSubscribed()
    {
        BaseController.OwnerChanged -= OnOwnerChanged;
        BaseController.OwnerChanged += OnOwnerChanged;
        BaseController.BaseDestroyed -= OnBaseDestroyed;
        BaseController.BaseDestroyed += OnBaseDestroyed;
    }

    private static void OnOwnerChanged(BaseController controller, string previous, string next) => CancelBase(controller);

    private static void OnBaseDestroyed(BaseController controller) => CancelBase(controller);
}
