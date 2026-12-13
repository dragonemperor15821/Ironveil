using System.Collections.Generic;
using UnityEngine;

/// <summary>Result of a capture order (<see cref="ConquestCapture.Order"/>).</summary>
public enum CaptureOrderResult
{
    /// <summary>The APC drives to the base entrance, enters, waits and captures.</summary>
    Accepted = 0,
    /// <summary>The unit is not an APC (Conquest Truck) of the player, or it is not ready for orders.</summary>
    NotAnApc,
    NoBase,
    /// <summary>The player's own base (nothing to capture).</summary>
    AlreadyOwned,
    /// <summary>The base still has surviving Flaks (it is being attacked / defended) or its owner's troops stand at it.</summary>
    NotNeutral,
    /// <summary>The base has no entrance reference (no BaseFoundation) or no route reaches the entrance.</summary>
    NoEntrance,
}

/// <summary>
/// APC (Conquest Truck) NEUTRAL BASE CAPTURE (2026-12-12, the agreed interaction):
///   1. the player selects an APC and clicks DIRECTLY on a base (its structures, BaseClickTest - no capture radius);
///   2. only a NEUTRAL base is accepted (<see cref="IsNeutral"/>): a base the player does not own, not the Home Base,
///      with no surviving Flak (every Flak destroyed, or none at all) and no troops of its owner at it. Any other base
///      is refused at once: no movement, no capture, and the notification "It can only capture neutral base"
///      (CaptureNotification: 2 s, fading, translucent, non-blocking);
///   3. the APC drives to the base ENTRANCE (UnitDeployment.TryGetExitRoute: the exit point on the entrance axis, the same
///      reference produced troops leave through), routed by GroundNavigation like any move order;
///   4. it drives in through the gate to the threshold inside the doors (the troop spawn point);
///   5. it waits there <see cref="WaitSeconds"/> (1-1.5 s; no visible timer);
///   6. the base is checked again (still neutral) and captured through the existing capture system
///      (SupportVehicleRules.TryCapture -> BaseController.AddCaptureProgress -> OwnerChanged); the APC disappears
///      (removed, no wreck);
///   7. the captured base starts like a newly created base: its destroyed Flak wrecks are cleared and the starting
///      complement of the initial building configuration (2 x Flak L1) is built (EnemyBaseSetup.ApplyFlakComplement).
/// Any other order given to the APC (move, attack, group march) cancels the capture order. The APC stays an ordinary
/// ground troop throughout: hostile Flaks see, target and fire at it (FlakFireControl), and it can be destroyed on the way.
/// Session state only; ticked by SupportVehicleSystem.
/// </summary>
public static class ConquestCapture
{
    /// <summary>Seconds the APC waits inside the base before the capture completes (within the agreed 1-1.5 s).</summary>
    public const float WaitSeconds = 1.25f;
    /// <summary>How close (world units, flat) the APC must come to the entrance / threshold point to count as arrived.</summary>
    public const float ArriveDistance = 0.35f;
    /// <summary>Minimum seconds between two route re-plans of an APC that stopped short of the entrance.</summary>
    public const float ReplanSeconds = 1f;
    /// <summary>The exact refusal text (user specification).</summary>
    public const string NotNeutralMessage = "It can only capture neutral base";

    public enum Phase { ToEntrance, Entering, Waiting }

    public sealed class Capture
    {
        public GroundUnit apc;
        public BaseController target;
        public TroopExitRoute route;
        /// <summary>Where the drive to the entrance ends: the exit point, or the edge of the base footprint on the entrance
        /// axis when the exit lies inside it (GroundNavigation keeps ordinary routes out of footprints).</summary>
        public Vector3 approach;
        public Phase phase;
        public float timer;
        public float replan;
        /// <summary>Seconds since the order (diagnostics, tests).</summary>
        public float elapsed;
        /// <summary>Order time at which the APC reached the entrance / threshold (-1 until then).</summary>
        public float reachedEntranceAt = -1f, enteredAt = -1f;
    }

    private static readonly Dictionary<GroundUnit, Capture> active = new Dictionary<GroundUnit, Capture>();
    private static readonly List<GroundUnit> done = new List<GroundUnit>(4);
    private static readonly List<Capture> finished = new List<Capture>(4);
    private static readonly List<Vector3> path = new List<Vector3>(2);
    private static bool advancing;

    /// <summary>Raised when an APC completed a capture, right before it disappears: (apc, base).</summary>
    public static event System.Action<GroundUnit, BaseController> Captured;
    /// <summary>Raised when a capture order was refused: (apc, base, reason).</summary>
    public static event System.Action<GroundUnit, BaseController, CaptureOrderResult> Refused;

    /// <summary>Captures completed this session (tests, debug).</summary>
    public static int Completed { get; private set; }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetForPlaySession()
    {
        Clear();
        Captured = null;
        Refused = null;
    }

    public static void Clear()
    {
        active.Clear();
        Completed = 0;
    }

    /// <summary>The capture order of <paramref name="apc"/>, or null.</summary>
    public static Capture Of(GroundUnit apc) => apc != null && active.TryGetValue(apc, out Capture c) ? c : null;

    public static int ActiveCount => active.Count;

    /// <summary>True for the player's APC (Conquest Truck, the base-conquest support vehicle).</summary>
    public static bool IsApc(GroundUnit u) =>
        u != null && u.Definition != null && u.Definition.supportRole == UnitSupportRole.BaseConquest;

    /// <summary>
    /// NEUTRAL for capture: not the player's, not the Home Base, no surviving Flak (every Flak destroyed or none; the
    /// base combat state when it exists, else the constructed count) and no live troops of its owner at it. Pure.
    /// </summary>
    public static bool IsNeutral(BaseController b, GroundUnit probe = null)
    {
        if (b == null || b.IsPlayerOwned || b.IsHomeBase) return false;
        return SupportVehicleRules.SurvivingTurrets(b) == 0 && SupportVehicleRules.DefendingTroops(b, probe) == 0;
    }

    /// <summary>
    /// Capture order for <paramref name="apc"/> on <paramref name="b"/> (the click on the base). Validated at once: only a
    /// neutral base is accepted; otherwise nothing moves and the refusal notification is shown.
    /// </summary>
    public static CaptureOrderResult Order(GroundUnit apc, BaseController b, bool notify = true)
    {
        CaptureOrderResult r = Validate(apc, b, out TroopExitRoute route);
        if (r != CaptureOrderResult.Accepted)
        {
            if (r == CaptureOrderResult.NotNeutral && notify) CaptureNotification.Show(NotNeutralMessage);
            Refused?.Invoke(apc, b, r);
            return r;
        }

        // Where an ordinary route to the entrance ends (GroundNavigation never ends a route inside a base footprint).
        GroundNavigation.PlanRoute(apc.transform.position, route.exit, apc.Definition.footprintRadius, path);
        Vector3 approach = path.Count > 0 ? path[path.Count - 1] : route.exit;
        approach.y = route.exit.y;
        path.Clear();

        // The order replaces whatever the APC was doing (group march, base formation slot, earlier capture).
        advancing = true;
        bool moving;
        try { moving = apc.CommandMove(approach, float.PositiveInfinity, route.yaw + 180f); }
        finally { advancing = false; }
        if (!moving && Flat(apc.transform.position, approach) > ArriveDistance)
            return CaptureOrderResult.NoEntrance; // no route to the entrance: nothing changes

        active[apc] = new Capture { apc = apc, target = b, route = route, approach = approach, phase = Phase.ToEntrance, replan = ReplanSeconds };
        return CaptureOrderResult.Accepted;
    }

    /// <summary>The order checks without side effects (tests, the selection controller).</summary>
    public static CaptureOrderResult Validate(GroundUnit apc, BaseController b, out TroopExitRoute route)
    {
        route = default;
        if (!IsApc(apc) || apc.OwnerId != BaseController.PlayerOwnerId || !apc.IsSelectable) return CaptureOrderResult.NotAnApc;
        if (b == null) return CaptureOrderResult.NoBase;
        if (b.IsPlayerOwned) return CaptureOrderResult.AlreadyOwned;
        if (!IsNeutral(b, apc)) return CaptureOrderResult.NotNeutral;
        if (!UnitDeployment.TryGetExitRoute(b, apc.Definition, out route)) return CaptureOrderResult.NoEntrance;
        return CaptureOrderResult.Accepted;
    }

    /// <summary>Any other order to the APC ends its capture order (GroundUnit order entry points call this).</summary>
    public static void Cancel(GroundUnit apc)
    {
        if (advancing || apc == null) return;
        active.Remove(apc);
    }

    /// <summary>Advances every capture order (SupportVehicleSystem.Tick, after the units moved).</summary>
    public static void Tick(float deltaSeconds)
    {
        if (active.Count == 0) return;
        float dt = Mathf.Max(0f, deltaSeconds);
        done.Clear();
        foreach (KeyValuePair<GroundUnit, Capture> kv in active)
        {
            Capture c = kv.Value;
            GroundUnit apc = c.apc;
            if (apc == null || !apc.IsAlive || c.target == null || c.target.IsPlayerOwned) { done.Add(kv.Key); continue; }
            c.elapsed += dt;
            switch (c.phase)
            {
                case Phase.ToEntrance:
                    if (Flat(apc.transform.position, c.approach) <= ArriveDistance)
                    {
                        // At the entrance: drive straight in along the entrance axis, through the gate, to the threshold
                        // inside the doors (the reverse of a produced troop's exit).
                        c.reachedEntranceAt = c.elapsed;
                        c.phase = Phase.Entering;
                        EnterPath(c);
                        apc.Mover.FollowPath(path, null, false);
                    }
                    else if (!apc.Mover.IsMoving && (c.replan -= dt) <= 0f)
                    {
                        // Stopped short (hull spacing, another vehicle at the gate): plan the drive to the entrance again.
                        c.replan = ReplanSeconds;
                        apc.Mover.MoveTo(c.approach, float.PositiveInfinity, c.route.yaw + 180f);
                    }
                    break;

                case Phase.Entering:
                    if (Flat(apc.transform.position, c.route.spawn) <= ArriveDistance && !apc.Mover.IsDriving)
                    {
                        c.enteredAt = c.elapsed;
                        c.phase = Phase.Waiting;
                        c.timer = WaitSeconds;
                    }
                    else if (!apc.Mover.IsMoving)
                    {
                        EnterPath(c);
                        apc.Mover.FollowPath(path, null, false);
                    }
                    break;

                case Phase.Waiting:
                    c.timer -= dt;
                    if (c.timer > 0f) break;
                    done.Add(kv.Key);
                    finished.Add(c);
                    break;
            }
        }

        foreach (GroundUnit u in done) active.Remove(u);
        done.Clear();
        // Completed outside the loop: the capture removes the APC (GroundUnit.Remove cancels its order).
        for (int i = 0; i < finished.Count; i++) Complete(finished[i]);
        finished.Clear();
    }

    /// <summary>The drive in: the exit point on the entrance axis (when the approach stopped short of it), then the threshold.</summary>
    private static void EnterPath(Capture c)
    {
        path.Clear();
        if (Flat(c.apc.transform.position, c.route.exit) > ArriveDistance &&
            Flat(c.apc.transform.position, c.route.spawn) > Flat(c.route.exit, c.route.spawn)) path.Add(c.route.exit);
        path.Add(c.route.spawn);
    }

    private static void Complete(Capture c)
    {
        GroundUnit apc = c.apc;
        BaseController b = c.target;
        // Checked again at the moment of capture: a base that is no longer neutral is never captured.
        if (!IsNeutral(b, apc))
        {
            CaptureNotification.Show(NotNeutralMessage);
            Refused?.Invoke(apc, b, CaptureOrderResult.NotNeutral);
            return;
        }

        BaseCaptureResult r = SupportVehicleRules.TryCapture(apc, b);
        if (r != BaseCaptureResult.Capturable)
        {
            Debug.LogWarning($"ConquestCapture: {b.BaseName} not captured ({r}).", b);
            return;
        }

        Completed++;
        RestoreStartingFlaks(b);
        Captured?.Invoke(apc, b);
        SupportVehicleSystem.NotifyCaptured(apc, b);
        apc.Remove(); // the APC is used up: it disappears (no wreck, no death)
    }

    /// <summary>
    /// The captured base starts like a newly created base: destroyed Flak wrecks are cleared and the initial building
    /// configuration's Flak complement (2 x L1) is built in its starting positions. True when it holds that complement.
    /// </summary>
    public static bool RestoreStartingFlaks(BaseController b)
    {
        BaseFlakDefence defence = BaseConstruction.GetDefence(b);
        if (defence == null) return false;
        BaseCombatState state = BaseCombatState.For(b);
        if (state != null)
        {
            var wrecks = new List<string>();
            foreach (FlakHealth f in state.Flaks)
                if (f != null && f.IsDestroyed && f.Instance != null && f.Instance.Slot != null) wrecks.Add(f.Instance.Slot.SlotId);
            foreach (string slotId in wrecks) defence.Demolish(slotId);
        }

        ConstructionSettings settings = ConstructionSettings.Load();
        int count = 2, level = 1;
        if (settings != null && settings.InitialConfig != null)
        {
            count = 0;
            foreach (InitialBuildingConfig.Entry e in settings.InitialConfig.Entries)
                if (e.type == BuildingType.Flak) { count += e.count; level = e.buildingLevel; }
        }

        if (defence.ConstructedCount > count) return true; // surviving Flaks are never removed (cannot happen: neutral)
        bool ok = EnemyBaseSetup.ApplyFlakComplement(b, new EnemyBaseFlakProfile(count, level), out string error);
        if (!ok) Debug.LogWarning($"ConquestCapture: {b.BaseName} starting Flaks not restored ({error}).", b);
        state?.Refresh(true);
        return ok;
    }

    private static float Flat(Vector3 a, Vector3 b)
    {
        float dx = a.x - b.x, dz = a.z - b.z;
        return Mathf.Sqrt(dx * dx + dz * dz);
    }
}
