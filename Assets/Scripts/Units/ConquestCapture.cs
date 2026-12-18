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
///      reference produced troops leave through), routed by GroundNavigation like any move order; where that route would
///      run into a river (Naval-type bases: their gate faces the water), round the edge of the base instead (PlanApproach);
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
        DriveToEntrance(apc, b, approach, route.yaw + 180f);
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
                        DriveToEntrance(apc, c.target, c.approach, c.route.yaw + 180f);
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

    /// <summary>Largest step (degrees) between two waypoints round the edge of the base.</summary>
    private const float EdgeStepDegrees = 8f;
    private static readonly List<Vector3> candidate = new List<Vector3>(48);

    /// <summary>
    /// Replaces the APC's ordinary route to the entrance (already ordered) when that route runs into a river and a dry one
    /// exists. Every other route stays exactly the one GroundNavigation planned.
    /// </summary>
    private static void DriveToEntrance(GroundUnit apc, BaseController b, Vector3 approach, float yaw)
    {
        if (PlanApproach(apc.transform.position, b, approach, apc.Definition.footprintRadius, path)) apc.Mover.FollowPath(path, yaw, true);
        path.Clear();
    }

    /// <summary>
    /// The way round a base whose gate faces a river (Naval, Heli Naval, Air Naval). GroundNavigation.PlanRoute does not
    /// know water and passes a base at a distance, which leads into the river there, where the mover stops. The dry ground
    /// at the gate is a strip along the base itself: drive to the base's edge and follow it to <paramref name="approach"/>,
    /// on the shorter side that stays dry. False (nothing to replace) when the ordinary route is dry, or no dry way round
    /// was found (e.g. the base is on the other bank: the ordinary route is kept and ends at the river).
    /// </summary>
    public static bool PlanApproach(Vector3 from, BaseController b, Vector3 approach, float radius, List<Vector3> output)
    {
        output.Clear();
        GroundNavigation.PlanRoute(from, approach, radius, candidate);
        if (IsDry(from, candidate, radius)) return false;
        if (!SupportVehicleRules.TryGetFootprint(b, out Vector2 centre, out float footprint)) return false;

        float edge = footprint + radius + 0.05f; // the same distance at which an ordinary route ends at a footprint
        Vector2 start = new Vector2(from.x, from.z) - centre;
        Vector2 gate = new Vector2(approach.x, approach.z) - centre;
        float distance = start.magnitude;
        if (distance < 1e-3f || gate.sqrMagnitude < 1e-6f) return false;
        float startAngle = Mathf.Atan2(start.y, start.x) * Mathf.Rad2Deg;
        float gateAngle = Mathf.Atan2(gate.y, gate.x) * Mathf.Rad2Deg;
        // Where the straight drive touches the edge (tangent), as an angle from the start's bearing.
        float tangent = distance > edge ? Mathf.Acos(edge / distance) * Mathf.Rad2Deg : 0f;

        float best = float.PositiveInfinity;
        for (int side = -1; side <= 1; side += 2)
        {
            float turn = Mathf.Repeat((gateAngle - startAngle) * side, 360f);
            float joined = Mathf.Min(tangent, turn);
            GroundNavigation.PlanRoute(from, EdgePoint(centre, edge, startAngle + side * joined, approach.y), radius, candidate);
            int steps = Mathf.CeilToInt((turn - joined) / EdgeStepDegrees);
            for (int i = 1; i < steps; i++)
                candidate.Add(EdgePoint(centre, edge, startAngle + side * Mathf.Lerp(joined, turn, i / (float)steps), approach.y));
            candidate.Add(approach);
            float length = Length(from, candidate);
            if (length >= best || !IsDry(from, candidate, radius)) continue;
            best = length;
            output.Clear();
            output.AddRange(candidate);
        }

        return output.Count > 0;
    }

    private static Vector3 EdgePoint(Vector2 centre, float edge, float degrees, float y) =>
        new Vector3(centre.x + Mathf.Cos(degrees * Mathf.Deg2Rad) * edge, y, centre.y + Mathf.Sin(degrees * Mathf.Deg2Rad) * edge);

    private static float Length(Vector3 from, List<Vector3> points)
    {
        float sum = 0f;
        for (int i = 0; i < points.Count; i++) sum += Flat(i == 0 ? from : points[i - 1], points[i]);
        return sum;
    }

    /// <summary>True when no part of the route is water to the mover (GroundMover stops at the same margin).</summary>
    private static bool IsDry(Vector3 from, List<Vector3> points, float radius)
    {
        for (int i = 0; i < points.Count; i++)
        {
            Vector3 a = i == 0 ? from : points[i - 1];
            int steps = Mathf.Max(1, Mathf.CeilToInt(Flat(a, points[i]) / 0.1f));
            for (int k = 1; k <= steps; k++)
                if (GroundNavigation.IsWater(Vector3.Lerp(a, points[i], k / (float)steps), radius * 0.5f)) return false;
        }

        return true;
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
