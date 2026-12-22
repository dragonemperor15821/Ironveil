using System;
using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

/// <summary>
/// What a unit must expose to be repaired by Repair Cranes (UnitHealth implements it; it registers itself with
/// RepairCraneService.Register so the automatic entry scan can find it).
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
///   - the unit is alive, damaged and inside one of the base's rectangular healing zones (RepairCraneZones: 8 x 4 tiles
///     per standing crane, refinement phase 2; it replaced the 1.25-base-width circle).
/// Rate: RepairCraneSettings, 2% of maximum health per minute (full repair in 50 minutes).
/// Healing feedback: SessionStarted / SessionEnded drive RepairHealingIndicators (a green + above units that expose an
/// IRepairIndicatorAnchor), shown only while a session is active.
/// Every Tick re-evaluates every session, so a base that is captured, destroyed, loses its cranes or changes its owner
/// stops repairing at once; BaseController.OwnerChanged / BaseDestroyed also cancel that base's sessions immediately.
///
/// AUTOMATIC ENTRY (Task 2 fix, 2026-12-03): registered units (Register; UnitHealth does it in OnEnable) are scanned
/// every <see cref="ScanIntervalSeconds"/>: a damaged, living unit that is not being repaired and stands in a healing
/// zone of a base where it is eligible starts a session by itself. Leaving the zone or reaching full health ends it
/// (the normal per-tick checks). One session per unit, so overlapping zones / several bases never stack: the rate is
/// always exactly the configured 2% per minute. Costs nothing. The scan runs AFTER the healing step, so a session
/// heals from the tick after it began, never for time spent outside the zone.
/// AIRCRAFT AT HOME (2026-12-21): before each scan AircraftCraneVisits sends damaged aircraft that wait at their own staging
/// place over a crane zone of their home base (and back when repaired); the zone test, rate and one-session rule are unchanged.
/// Runtime only (no persistence): sessions are cleared at the start of every Play session.
/// </summary>
public static class RepairCraneService
{
    public enum EndReason { Completed, NoLongerEligible, Cancelled }

    /// <summary>Optional alliance source (the future alliance system). Null: nobody is allied.</summary>
    public static IAllianceRelations Alliances { get; set; }

    /// <summary>Raised when a session starts (healing becomes active): (unit, base).</summary>
    public static event Action<IRepairableUnit, BaseController> SessionStarted;

    /// <summary>Raised when a session ends: (unit, base, eligibility at the end, reason).</summary>
    public static event Action<IRepairableUnit, BaseController, RepairEligibility, EndReason> SessionEnded;

    private static readonly Dictionary<IRepairableUnit, BaseController> Sessions = new Dictionary<IRepairableUnit, BaseController>();
    private static readonly List<IRepairableUnit> Scratch = new List<IRepairableUnit>();

    /// <summary>Seconds between automatic entry scans.</summary>
    public const float ScanIntervalSeconds = 0.25f;

    /// <summary>
    /// Cheap pre-check before the exact zone test: a unit farther than this from the base centre (base-root units,
    /// 1.0 = one base width) cannot be in any of its zones. Every crane zone of every base type lies within it (tested).
    /// </summary>
    public const float ScanRadiusBaseWidths = 2.5f;

    private static readonly List<IRepairableUnit> Units = new List<IRepairableUnit>();
    private static readonly HashSet<IRepairableUnit> UnitSet = new HashSet<IRepairableUnit>();
    private static readonly List<BaseController> CraneBases = new List<BaseController>();
    private static int craneBasesVersion = int.MinValue;
    private static float scanTimer;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetForPlaySession()
    {
        Sessions.Clear();
        Units.Clear();
        UnitSet.Clear();
        CraneBases.Clear();
        craneBasesVersion = int.MinValue;
        scanTimer = 0f;
        SessionEnded = null;
        SessionStarted = null;
        Alliances = null;
    }

    public static int ActiveCount => Sessions.Count;

    /// <summary>Units known to the automatic entry scan.</summary>
    public static int RegisteredCount => Units.Count;

    public static bool IsRegistered(IRepairableUnit unit) => unit != null && UnitSet.Contains(unit);

    /// <summary>Makes a unit known to the automatic entry scan (idempotent). UnitHealth calls it in OnEnable.</summary>
    public static void Register(IRepairableUnit unit)
    {
        if (unit == null || !UnitSet.Add(unit)) return;
        Units.Add(unit);
        RepairCraneDriver.EnsureRunning();
    }

    /// <summary>Forgets a unit and ends its session, if any (UnitHealth calls it in OnDisable).</summary>
    public static void Unregister(IRepairableUnit unit)
    {
        if (unit == null || !UnitSet.Remove(unit)) return;
        Units.Remove(unit);
        End(unit, RepairEligibility.InvalidUnit, EndReason.Cancelled);
    }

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
    public static int CraneLevel(BaseController controller) => RepairCraneZones.CraneLevel(controller); // cached per base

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

    /// <summary>Inside one of the base's rectangular crane healing zones (RepairCraneZones).</summary>
    public static bool IsInRange(BaseController controller, Vector3 worldPosition) =>
        controller != null && RepairCraneZones.IsInAnyZone(controller, worldPosition);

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
        RepairHealingIndicators.EnsureAttached();
        Action<IRepairableUnit, BaseController> started = SessionStarted;
        if (started != null)
        {
            foreach (Delegate d in started.GetInvocationList())
            {
                try { ((Action<IRepairableUnit, BaseController>)d)(unit, controller); }
                catch (Exception e) { Debug.LogException(e); }
            }
        }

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

    /// <summary>
    /// Applies <paramref name="deltaSeconds"/> of repair to every eligible session and ends the rest, then runs the
    /// automatic entry scan when it is due.
    /// </summary>
    public static void Tick(float deltaSeconds)
    {
        if (deltaSeconds <= 0f) return;
        Heal(deltaSeconds);
        if (Units.Count == 0) return;
        scanTimer -= deltaSeconds;
        if (scanTimer > 0f) return;
        scanTimer = ScanIntervalSeconds;
        AircraftCraneVisits.Scan(); // damaged aircraft waiting at home fly over their base's crane zone (2026-12-21)
        ScanForEntries();
    }

    /// <summary>
    /// Automatic entry: starts a session for every registered unit that is alive, damaged, not yet being repaired and
    /// inside a healing zone of a base where it is eligible (the first such base). Returns the sessions started.
    /// </summary>
    public static int ScanForEntries()
    {
        int started = 0;
        for (int i = Units.Count - 1; i >= 0; i--)
        {
            IRepairableUnit unit = Units[i];
            if (unit == null || (unit is Object o && o == null))
            {
                // Destroyed without OnDisable (edit-mode tools): forget it (swap-remove, no allocation).
                Units[i] = Units[Units.Count - 1];
                Units.RemoveAt(Units.Count - 1);
                UnitSet.Remove(unit);
                End(unit, RepairEligibility.InvalidUnit, EndReason.Cancelled);
                continue;
            }

            if (Sessions.ContainsKey(unit)) continue;
            if (!unit.IsAlive || unit.HealthFraction >= 1f) continue;
            RefreshCraneBases();
            Vector3 position = unit.Position;
            for (int b = 0; b < CraneBases.Count; b++)
            {
                BaseController controller = CraneBases[b];
                if (controller == null) continue;
                Vector3 local = controller.transform.InverseTransformPoint(position);
                if (local.x * local.x + local.z * local.z > ScanRadiusBaseWidths * ScanRadiusBaseWidths) continue;
                if (TryBeginRepair(controller, unit) == RepairEligibility.Eligible) { started++; break; }
            }
        }

        return started;
    }

    /// <summary>Bases with Repair Cranes, rebuilt only after a building changed somewhere (rare).</summary>
    private static void RefreshCraneBases()
    {
        if (craneBasesVersion == BuildingSlot.OccupancyVersion) return;
        craneBasesVersion = BuildingSlot.OccupancyVersion;
        CraneBases.Clear();
        foreach (BaseController c in Object.FindObjectsByType<BaseController>(FindObjectsInactive.Exclude))
            if (RepairCraneZones.CraneLevel(c) > BuildingUpgradeRules.NotBuiltLevel) CraneBases.Add(c);
    }

    private static void Heal(float deltaSeconds)
    {
        if (Sessions.Count == 0) return;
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

    /// <summary>Test / teardown helper: ends every session without raising events and forgets every unit.</summary>
    public static void ClearAll()
    {
        Sessions.Clear();
        Units.Clear();
        UnitSet.Clear();
        CraneBases.Clear();
        craneBasesVersion = int.MinValue;
        scanTimer = 0f;
        RepairCraneZones.InvalidateCache();
        RepairHealingIndicators.Detach();
        AircraftCraneVisits.Clear();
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
