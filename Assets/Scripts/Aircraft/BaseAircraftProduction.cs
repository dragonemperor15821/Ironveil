using System;
using System.Collections.Generic;
using Ironveil.Economy;
using UnityEngine;

/// <summary>
/// One base's aircraft line: first in, first out, one aircraft at a time, independent of the base's troop and Flak production
/// (it uses none of their 300 places, and they none of these). The same rules as for troops decide whether an order is
/// accepted (UnitProductionRules.Evaluate: complete specification, eligible base type, ownership, every cost including
/// Military; an aircraft's fuel consumption is not part of its price). An order is paid when it is placed. Cancelling a waiting order returns everything, cancelling the one in
/// production 90% (ProductionQueueManager.CancelRefund), and losing the base refunds the line, as with troops.
/// The aircraft in production is shown above the hangar (AircraftProductionDisplay). A finished one rolls out of the hangar,
/// takes off, joins an aircraft group (AircraftGroups) and circles at a staging place of its own in front of the base.
/// </summary>
[DisallowMultipleComponent]
[AddComponentMenu("")]
public sealed class BaseAircraftProduction : MonoBehaviour
{
    public sealed class Order
    {
        internal Order(UnitDefinition definition, List<UnitCost> paid)
        {
            Definition = definition;
            Paid = paid;
        }

        public UnitDefinition Definition { get; }
        public IReadOnlyList<UnitCost> Paid { get; }
        public double ElapsedSeconds { get; internal set; }
        public double RemainingSeconds => Math.Max(0.0, Definition.productionSeconds - ElapsedSeconds);
        public float Progress => Definition.productionSeconds <= 0f ? 1f : (float)Math.Min(1.0, ElapsedSeconds / Definition.productionSeconds);
    }

    public const int MaxOrders = ProductionQueueRules.MaxUnits;

    private readonly List<Order> orders = new List<Order>();
    private BaseController controller;
    private bool subscribed;

    /// <summary>Raised when an aircraft left the line: (line, aircraft).</summary>
    public static event Action<BaseAircraftProduction, GroundUnit> AircraftProduced;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetForPlaySession() => AircraftProduced = null;

    public IReadOnlyList<Order> Orders => orders;
    public int Count => orders.Count;
    public Order Current => orders.Count > 0 ? orders[0] : null;
    public int ProducedCount { get; private set; }
    public BaseController Controller => controller != null ? controller : controller = GetComponent<BaseController>();

    public int CountOf(UnitDefinition definition)
    {
        int n = 0;
        foreach (Order o in orders) if (o.Definition == definition) n++;
        return n;
    }

    public static BaseAircraftProduction Of(BaseController b) => b != null ? b.GetComponent<BaseAircraftProduction>() : null;

    // ------------------------------------------------------------------ orders

    /// <summary>What a start would do now. The queue figures are those of the aircraft line.</summary>
    public static UnitProductionQuote Evaluate(BaseController b, UnitDefinition definition, ResourceManager resources)
    {
        UnitProductionQuote q = UnitProductionRules.Evaluate(b, definition, resources);
        BaseAircraftProduction line = Of(b);
        q.queuedCount = line != null ? line.Count : 0;
        q.queuedOfThisUnit = line != null ? line.CountOf(definition) : 0;
        q.currentRemainingSeconds = line?.Current?.RemainingSeconds ?? 0.0;
        if (definition != null && !definition.IsAirborne) q.status = UnitProductionResult.NoDefinition;
        else if (q.status == UnitProductionResult.Available && q.queuedCount >= MaxOrders) q.status = UnitProductionResult.ProductionQueueFull;
        return q;
    }

    /// <summary>Orders and pays ONE aircraft. Anything but Started changes nothing.</summary>
    public static UnitProductionResult TryStart(BaseController b, UnitDefinition definition) => TryStart(b, definition, ResourceManager.Instance);

    public static UnitProductionResult TryStart(BaseController b, UnitDefinition definition, ResourceManager resources)
    {
        UnitProductionQuote q = Evaluate(b, definition, resources);
        if (q.status != UnitProductionResult.Available) return q.status;
        if (!UnitProductionRules.TryPay(b, definition, resources, out List<UnitCost> paid)) return UnitProductionResult.SpendFailed;
        BaseAircraftProduction line = Of(b);
        if (line == null) line = b.gameObject.AddComponent<BaseAircraftProduction>();
        line.Subscribe();
        line.orders.Add(new Order(definition, paid));
        line.enabled = true;
        AircraftProductionDisplay.Attach(line);
        return UnitProductionResult.Started;
    }

    /// <summary>
    /// Half-Time Builds (HalfTimeBuilds.TryAccelerate, which takes the payment): halves the CURRENT remaining time of the
    /// aircraft in production - the timer Tick runs on, so the menu, the countdown above the hangar and the take-off follow.
    /// Waiting orders keep their full time. False when nothing is in production.
    /// </summary>
    public bool TryHalveCurrentRemaining(out double remainingBefore, out double remainingAfter)
    {
        remainingBefore = remainingAfter = 0.0;
        Order o = Current;
        double remaining = o != null ? o.RemainingSeconds : 0.0;
        if (!(remaining > 0.0) || double.IsInfinity(remaining)) return false;
        remainingBefore = remaining;
        o.ElapsedSeconds = o.Definition.productionSeconds - HalfTimeBuildRules.HalvedRemaining(remaining);
        remainingAfter = o.RemainingSeconds;
        return true;
    }

    /// <summary>Cancels the waiting orders of <paramref name="definition"/> and returns all they cost. The one in production stays.</summary>
    public int CancelWaiting(UnitDefinition definition)
    {
        int n = 0;
        for (int i = orders.Count - 1; i >= 1; i--)
        {
            if (orders[i].Definition != definition) continue;
            RefundInFull(orders[i]);
            orders.RemoveAt(i);
            n++;
        }

        return n;
    }

    /// <summary>Cancels the aircraft in production if it is <paramref name="definition"/>; 90% of its price is returned.</summary>
    public bool CancelActive(UnitDefinition definition)
    {
        if (orders.Count == 0 || orders[0].Definition != definition) return false;
        ResourceManager resources = ResourceManager.Instance;
        foreach (UnitCost c in orders[0].Paid)
        {
            long back = ProductionQueueManager.CancelRefund(c.amount);
            ResourceRefunds.CreditAboveCapacity(resources, c.resource, back);
            ResourceRefunds.WriteOff(resources, c.resource, c.amount - back);
        }

        orders.RemoveAt(0);
        return true;
    }

    /// <summary>Everything paid, above the storage capacity if need be (like every queue cancellation): nothing is lost.</summary>
    private static void RefundInFull(Order o)
    {
        foreach (UnitCost c in o.Paid) ResourceRefunds.CreditAboveCapacity(ResourceManager.Instance, c.resource, c.amount);
    }

    private void CancelAll()
    {
        foreach (Order o in orders) RefundInFull(o);
        orders.Clear();
    }

    private void Subscribe()
    {
        if (subscribed) return;
        subscribed = true;
        BaseController.OwnerChanged += OnOwnerChanged;
    }

    private void OnDestroy() => BaseController.OwnerChanged -= OnOwnerChanged;

    private void OnOwnerChanged(BaseController b, string from, string to)
    {
        if (this == null) { BaseController.OwnerChanged -= OnOwnerChanged; return; } // destroyed without OnDestroy (edit mode)
        if (b == Controller && from == BaseController.PlayerOwnerId && to != from) CancelAll();
    }

    // ------------------------------------------------------------------ production

    private void Update()
    {
        if (orders.Count == 0) enabled = false;
        else Tick(Time.deltaTime);
    }

    /// <summary>Advances the line; returns the aircraft completed. Update calls it, tests call it directly.</summary>
    public int Tick(double seconds)
    {
        int done = 0;
        while (orders.Count > 0 && seconds >= 0.0)
        {
            Order o = orders[0];
            double need = o.RemainingSeconds;
            if (seconds + 1e-6 < need) { o.ElapsedSeconds += seconds; break; }
            seconds -= need;
            orders.RemoveAt(0);
            GroundUnit unit = Deploy(o.Definition);
            TroopUsage.Track(unit, o.Paid); // its Military stays in use until it is lost, as for troops
            ProducedCount++;
            done++;
            AircraftProduced?.Invoke(this, unit);
        }

        return done;
    }

    private GroundUnit Deploy(UnitDefinition definition)
    {
        BaseController b = Controller;
        Vector3 slot = StagingPosition(b, definition, out float yaw);
        Bounds hangar = NextHangar();
        Vector3 start = hangar.center, outward = b.transform.position - start;
        outward.y = 0f;
        // The hangars stand at the rim and open on the paved strip inside the base; without one it starts from the middle, facing the front.
        float door = outward.sqrMagnitude > 0.01f ? Mathf.Atan2(outward.x, outward.z) * Mathf.Rad2Deg : yaw;
        GameObject go = Instantiate(definition.prefab, start, Quaternion.Euler(0f, door, 0f), UnitDeployment.UnitsRoot());
        go.name = definition.displayName;
        GroundUnit unit = go.GetComponent<GroundUnit>();
        unit.Initialize(definition, b.OwnerId);
        unit.Mover.SnapToGround(); // to its altitude
        AircraftGroups.Admit(unit, b);
        unit.BeginDeployment(b, -1, new[] { slot }, yaw);
        unit.Flight.SetStagingPlace(slot);
        unit.Flight.BeginLaunch(new Vector3(start.x, hangar.min.y, start.z), b.transform.up, door, WaitForRunway());
        return unit;
    }

    /// <summary>Seconds until the aircraft that left the line before this one is out of the way (several finished in one step).</summary>
    private float WaitForRunway()
    {
        float wait = Mathf.Max(0f, runwayFreeAt - UnitSystemDriver.Elapsed);
        runwayFreeAt = UnitSystemDriver.Elapsed + wait + RunwaySeconds;
        return wait;
    }

    private const float RunwaySeconds = 1.2f;
    private float runwayFreeAt;

    /// <summary>World box of the hangar the next aircraft leaves from (they take turns); the middle of the base when none is registered.</summary>
    public Bounds NextHangar()
    {
        BaseController b = Controller;
        VehicleMenuController menu = VehicleMenuController.Instance;
        hangars.Clear();
        if (menu != null)
            foreach (VehicleFacility f in menu.Facilities)
                if (f != null && f.Category == VehicleMenuCategory.Aircraft && f.Target != null && f.Target.Context.Controller == b) hangars.Add(f);
        return hangars.Count > 0 ? hangars[ProducedCount % hangars.Count].Collider.bounds : new Bounds(b.transform.position, Vector3.zero);
    }

    private static readonly List<VehicleFacility> hangars = new List<VehicleFacility>(4);

    // ------------------------------------------------------------------ staging area

    /// <summary>Distance between two staging places: the circles of neighbours hardly meet.</summary>
    public const float StagingPitch = 3.4f;
    /// <summary>A place is taken while another aircraft's station is nearer than this.</summary>
    public const float StagingClearance = 2.7f;
    private const int StagingHalfWidth = 5, StagingRows = 60;

    /// <summary>
    /// A place of its own for a new aircraft, in the air in front of the base, where its ground troops assemble: the free one
    /// nearest to the middle of the front, in staggered rows with a little irregularity. The area grows outwards as it fills;
    /// aircraft already there are never moved. Places over another base or in range of a hostile Flak are passed over.
    /// </summary>
    public static Vector3 StagingPosition(BaseController b, UnitDefinition definition, out float yaw)
    {
        BaseFoundation foundation = b.GetComponent<BaseFoundation>();
        Vector3 front = foundation != null && foundation.FrontLocal.sqrMagnitude > 0f ? foundation.FrontLocal : Vector3.forward;
        Vector3 forward = b.transform.TransformDirection(front);
        forward.y = 0f;
        forward = forward.sqrMagnitude > 1e-6f ? forward.normalized : Vector3.forward;
        yaw = Mathf.Atan2(forward.x, forward.z) * Mathf.Rad2Deg;
        Vector3 right = Vector3.Cross(Vector3.up, forward);
        Vector3 origin = b.transform.position + forward * (GroundNavigation.BaseFootprintRadius(b) + 2.2f);
        Vector3 fallback = origin;
        bool hasFallback = false;
        // Rows of growing width and depth: ring n holds the places at most n columns aside or n rows ahead that ring n-1 lacks.
        for (int ring = 0; ring < StagingRows; ring++)
        for (int row = 0; row <= ring; row++)
        for (int c = 0; c <= 2 * StagingHalfWidth; c++)
        {
            int side = (c + 1) / 2 * (c % 2 == 0 ? 1 : -1); // middle first: 0, -1, 1, -2, 2 ...
            if (Mathf.Max(row, (Mathf.Abs(side) + 1) / 2) != ring) continue;
            int place = row * 31 + side * 7;
            float x = (side + (row % 2 == 0 ? 0f : 0.5f)) * StagingPitch + 0.3f * Mathf.Sin(place * 12.9898f);
            float z = row * StagingPitch * 0.87f + 0.3f * Mathf.Sin(place * 78.233f);
            Vector3 p = origin + right * x + forward * z;
            if (!IsFree(p, StagingClearance) || !GroundNavigation.TrySampleGround(p, out _, out _)) continue;
            if (!hasFallback) { fallback = p; hasFallback = true; }
            if (IsSafe(b, p)) return p;
        }

        return fallback;
    }

    private static bool IsSafe(BaseController own, Vector3 p)
    {
        IReadOnlyList<BaseCombatState> bases = BaseCombatState.All;
        for (int i = 0; i < bases.Count; i++)
        {
            BaseController b = bases[i] != null ? bases[i].Controller : null;
            if (b == null || b == own) continue;
            Vector3 d = b.transform.position - p;
            d.y = 0f;
            if (d.sqrMagnitude > 60f * 60f) continue;
            float keep = GroundNavigation.BaseFootprintRadius(b) + 1f;
            if (UnitCombatRules.IsHostile(own.OwnerId, b.OwnerId) && bases[i].HasAttackableFlak)
            {
                BaseFlakDefence defence = BaseConstruction.GetDefence(b);
                if (defence != null) keep = Mathf.Max(keep, defence.RangeUnity.Maximum + 1f);
            }

            if (d.sqrMagnitude < keep * keep) return false;
        }

        return true;
    }

    internal static bool IsFree(Vector3 p, float distance)
    {
        IReadOnlyList<GroundUnit> all = UnitRegistry.All;
        for (int i = 0; i < all.Count; i++)
        {
            GroundUnit u = all[i];
            if (u == null || !u.IsAlive || !u.Mover.IsAirborne) continue;
            Vector3 d = (u.Mover.IsDriving ? u.Mover.Destination : u.transform.position) - p;
            if (d.x * d.x + d.z * d.z < distance * distance) return false;
        }

        return true;
    }
}
