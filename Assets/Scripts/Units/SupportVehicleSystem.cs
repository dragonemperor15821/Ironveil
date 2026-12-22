using System.Collections.Generic;
using Ironveil.Economy;
using UnityEngine;

/// <summary>Why a Conquest Truck may or may not capture a base (<see cref="SupportVehicleRules.EvaluateCapture"/>).</summary>
public enum BaseCaptureResult
{
    Capturable = 0,
    NotAConquestVehicle,
    VehicleNotReady,
    NoBase,
    AlreadyOwned,
    /// <summary>The base belongs to an ally (alliances seam): it is not an enemy base.</summary>
    AlliedBase,
    /// <summary>The existing capture system (BaseController.AddCaptureProgress) assigns bases to the player only.</summary>
    OwnerCannotCapture,
    OutOfReach,
    /// <summary>The base still has surviving Flak turrets (BaseFlakDefence), its defenders.</summary>
    DefendedByTurrets,
    /// <summary>Live troops of the base's owner are at the base.</summary>
    DefendedByTroops,
    /// <summary>The player's Home Base is protected (BaseController refuses to give it away).</summary>
    HomeBaseProtected,
}

/// <summary>
/// Shared, pure rules of the Row 8 support vehicles (2026-12-08). Every distance is derived from existing project
/// geometry; none is a new tuning value:
///   - "at a base" (capture, ammunition refill purchase): within the base's solid footprint circle (GroundNavigation: the Flak ring,
///     the same circle a move order onto the base stops at) plus the vehicle's footprint radius plus ONE formation row
///     (UnitDeploymentSettings.rowSpacing): the vehicle is parked against the base;
///   - "near" another vehicle (ammunition transfer): footprints at most one formation row apart (both footprint radii plus
///     rowSpacing between the centres).
/// A base is DEFENDED while it has surviving Flak turrets (the existing "no surviving turrets" rule of BaseFlakDefence)
/// or while live troops of its owner stand at it. Who eliminated the defenders does not matter.
/// </summary>
public static class SupportVehicleRules
{
    /// <summary>Unit id of the Karl-Gerät, the only receiver of Karl shells.</summary>
    public const string KarlGeraetUnitId = "karlgeraet";

    private static readonly List<GroundUnit> buffer = new List<GroundUnit>(32);

    private static float RowSpacing
    {
        get
        {
            UnitDeploymentSettings s = UnitDeploymentSettings.Current;
            return s != null ? s.rowSpacing : 1f;
        }
    }

    private static float FootprintOf(GroundUnit u) => u != null && u.Definition != null ? u.Definition.footprintRadius : 0f;

    /// <summary>Reach (world units, centre to base footprint centre) of <paramref name="unit"/> to a base footprint of <paramref name="footprintRadius"/>.</summary>
    public static float BaseReach(GroundUnit unit, float footprintRadius) => footprintRadius + FootprintOf(unit) + RowSpacing;

    /// <summary>Centre-to-centre distance within which two vehicles are "near" for an ammunition transfer.</summary>
    public static float TransferReach(GroundUnit a, GroundUnit b) => FootprintOf(a) + FootprintOf(b) + RowSpacing;

    private static float Flat(Vector3 a, Vector3 b)
    {
        float dx = a.x - b.x, dz = a.z - b.z;
        return Mathf.Sqrt(dx * dx + dz * dz);
    }

    /// <summary>The base's footprint circle (centre and radius), as GroundNavigation's obstacle set records it.</summary>
    public static bool TryGetFootprint(BaseController b, out Vector2 centre, out float radius)
    {
        centre = default;
        radius = 0f;
        if (b == null) return false;
        IReadOnlyList<GroundNavigation.Circle> list = GroundNavigation.Obstacles;
        for (int i = 0; i < list.Count; i++)
        {
            if (!list[i].footprint || list[i].owner != b) continue;
            centre = list[i].centre;
            radius = list[i].radius;
            return true;
        }

        Vector3 p = b.transform.position;
        centre = new Vector2(p.x, p.z);
        radius = GroundNavigation.BaseFootprintRadius(b);
        return true;
    }

    /// <summary>True when <paramref name="unit"/> is parked at <paramref name="b"/> (within <see cref="BaseReach"/> of its footprint centre).</summary>
    public static bool IsAtBase(GroundUnit unit, BaseController b)
    {
        if (unit == null || !TryGetFootprint(b, out Vector2 c, out float r)) return false;
        Vector3 p = unit.transform.position;
        return Flat(p, new Vector3(c.x, 0f, c.y)) <= BaseReach(unit, r);
    }

    /// <summary>
    /// Surviving Flak turrets of the base (0 without a bound Flak defence): the constructed Flaks minus the DESTROYED ones
    /// (BaseCombatState). A destroyed Flak stays in its slot as a wreck (destroyed is not demolished), so the constructed
    /// count alone kept every destroyed base "defended" for ever and an APC could never capture it (2026-12-12 fix).
    /// </summary>
    public static int SurvivingTurrets(BaseController b)
    {
        BaseFlakDefence defence = BaseConstruction.GetDefence(b);
        if (defence == null) return 0;
        BaseCombatState state = b.GetComponent<BaseCombatState>();
        int destroyed = state != null ? state.DestroyedFlaks : 0;
        return Mathf.Max(0, defence.ConstructedCount - destroyed);
    }

    /// <summary>Live troops of the base's owner at the base (within the reach of a vehicle of <paramref name="probe"/>'s size).</summary>
    public static int DefendingTroops(BaseController b, GroundUnit probe)
    {
        if (b == null || !TryGetFootprint(b, out Vector2 c, out float r)) return 0;
        buffer.Clear();
        Vector3 centre = new Vector3(c.x, 0f, c.y);
        UnitRegistry.QueryRadius(centre, BaseReach(probe, r) + 1f, buffer);
        int n = 0;
        for (int i = 0; i < buffer.Count; i++)
        {
            GroundUnit u = buffer[i];
            if (u == null || u == probe || !u.IsAlive || u.OwnerId != b.OwnerId) continue;
            if (Flat(u.transform.position, centre) <= BaseReach(u, r)) n++;
        }

        buffer.Clear();
        return n;
    }

    /// <summary>True when <paramref name="b"/> has defenders left (surviving turrets or troops of its owner at it).</summary>
    public static bool IsDefended(BaseController b, GroundUnit probe) => SurvivingTurrets(b) > 0 || DefendingTroops(b, probe) > 0;

    /// <summary>Can <paramref name="truck"/> capture <paramref name="b"/> now? Pure (reads the world).</summary>
    public static BaseCaptureResult EvaluateCapture(GroundUnit truck, BaseController b)
    {
        if (truck == null || truck.Definition == null || truck.Definition.supportRole != UnitSupportRole.BaseConquest) return BaseCaptureResult.NotAConquestVehicle;
        if (!truck.IsAlive || truck.State != UnitState.Ready) return BaseCaptureResult.VehicleNotReady;
        if (b == null) return BaseCaptureResult.NoBase;
        if (b.OwnerId == truck.OwnerId) return BaseCaptureResult.AlreadyOwned;
        if (b.IsHomeBase) return BaseCaptureResult.HomeBaseProtected;
        // An enemy or a neutral base only: not an ally's (alliances seam; none exist while it is null).
        if (b.OwnerId != BaseController.NeutralOwnerId && !UnitCombatRules.IsHostile(truck.OwnerId, b.OwnerId)) return BaseCaptureResult.AlliedBase;
        if (truck.OwnerId != BaseController.PlayerOwnerId) return BaseCaptureResult.OwnerCannotCapture;
        if (!IsAtBase(truck, b)) return BaseCaptureResult.OutOfReach;
        if (SurvivingTurrets(b) > 0) return BaseCaptureResult.DefendedByTurrets;
        if (DefendingTroops(b, truck) > 0) return BaseCaptureResult.DefendedByTroops;
        return BaseCaptureResult.Capturable;
    }

    /// <summary>
    /// Captures <paramref name="b"/> through the EXISTING capture system (BaseController.AddCaptureProgress: full progress
    /// assigns the base to the player and raises OwnerChanged). Returns the evaluation; the base changed owner only when
    /// it was <see cref="BaseCaptureResult.Capturable"/>.
    /// </summary>
    public static BaseCaptureResult TryCapture(GroundUnit truck, BaseController b)
    {
        BaseCaptureResult r = EvaluateCapture(truck, b);
        if (r != BaseCaptureResult.Capturable) return r;
        b.AddCaptureProgress(100f - b.CaptureProgress);
        return b.OwnerId == truck.OwnerId ? BaseCaptureResult.Capturable : BaseCaptureResult.OwnerCannotCapture;
    }

    /// <summary>
    /// True for a live unit that anything may resupply at all: it fires a finite ammunition and is not an air unit, except
    /// an aircraft whose definition opts in (UnitDefinition.airResupply: Me 262, Ho 229). Ammunition vehicles are not receivers: their load is
    /// bought (<see cref="AmmunitionRefill"/>).
    /// </summary>
    public static bool CanBeResupplied(GroundUnit receiver) =>
        receiver != null && receiver.IsAlive && receiver.Definition != null && receiver.Definition.UsesLimitedAmmunition &&
        (receiver.Definition.airResupply ||
         (receiver.Definition.domain != UnitDomain.Helicopter && receiver.Definition.domain != UnitDomain.Aircraft));

    /// <summary>
    /// True when <paramref name="b"/> may refill <paramref name="receiver"/> (rules only; not range): a live base of the same
    /// or an allied owner. Never the Karl-Gerät (only its own ammunition vehicle), never from a neutral or enemy base.
    /// </summary>
    public static bool CanBaseSupply(BaseController b, GroundUnit receiver) =>
        b != null && b.isActiveAndEnabled && CanBeResupplied(receiver) && receiver.Definition.unitId != KarlGeraetUnitId &&
        UnitCombatRules.IsFriendly(b.OwnerId, receiver.OwnerId);

    /// <summary>The nearest base that may refill <paramref name="receiver"/> within UnitDeploymentSettings.baseResupplyRadius, or null.</summary>
    public static BaseController SupplyingBase(GroundUnit receiver)
    {
        if (!CanBeResupplied(receiver)) return null;
        BaseController best = null;
        float reach = UnitDeploymentSettings.Current.baseResupplyRadius;
        IReadOnlyList<GroundNavigation.Circle> list = GroundNavigation.Obstacles;
        for (int i = 0; i < list.Count; i++)
        {
            if (!list[i].footprint || !CanBaseSupply(list[i].owner, receiver)) continue;
            float d = Flat(receiver.transform.position, list[i].owner.transform.position);
            if (d > reach) continue;
            best = list[i].owner;
            reach = d;
        }

        return best;
    }

    /// <summary>
    /// True when <paramref name="receiver"/> may take ammunition from <paramref name="carrier"/> (role rules only; not range):
    /// a ready vehicle of the same or an allied owner.
    /// </summary>
    public static bool CanSupply(GroundUnit carrier, GroundUnit receiver)
    {
        if (carrier == null || carrier == receiver || !CanBeResupplied(receiver)) return false;
        UnitDefinition c = carrier.Definition, r = receiver.Definition;
        if (c == null || !c.IsAmmunitionCarrier) return false;
        if (!carrier.IsAlive || carrier.State != UnitState.Ready || !UnitCombatRules.IsFriendly(carrier.OwnerId, receiver.OwnerId)) return false;
        bool karl = r.unitId == KarlGeraetUnitId;
        // Karl shells go exclusively to the Karl-Gerät, and the Karl-Gerät takes only Karl shells from its own carrier.
        return c.supportRole == UnitSupportRole.KarlAmmunitionSupply ? karl : !karl;
    }

    /// <summary>True when <paramref name="carrier"/> and <paramref name="receiver"/> are near enough for a transfer.</summary>
    public static bool IsInTransferReach(GroundUnit carrier, GroundUnit receiver) =>
        carrier != null && receiver != null && Flat(carrier.transform.position, receiver.transform.position) <= TransferReach(carrier, receiver);

    /// <summary>
    /// Moves up to <paramref name="amount"/> rounds from <paramref name="carrier"/> to <paramref name="receiver"/> when the
    /// roles allow it and they are near: never more than the carrier holds, never above the receiver's capacity. One
    /// supply load or Karl shell refills one round of the receiver's own ammunition (no conversion). Returns the rounds moved.
    /// </summary>
    public static int TryTransfer(GroundUnit carrier, GroundUnit receiver, int amount)
    {
        if (amount <= 0 || !CanSupply(carrier, receiver) || !IsInTransferReach(carrier, receiver)) return 0;
        int n = Mathf.Min(amount, Mathf.Min(UnitAmmunition.Get(carrier), UnitAmmunition.Missing(receiver)));
        if (n <= 0) return 0;
        int moved = UnitAmmunition.Add(receiver, n);
        UnitAmmunition.Remove(carrier, moved);
        return moved;
    }

    /// <summary>
    /// A refill location for <paramref name="vehicle"/> (revision 2026-12-08): ANY base owned by the player that the vehicle
    /// is parked at. Enemy and neutral bases never qualify; no dedicated building is involved.
    /// </summary>
    public static bool IsRefillLocation(GroundUnit vehicle, BaseController b) =>
        vehicle != null && b != null && b.IsPlayerOwned && vehicle.OwnerId == b.OwnerId && IsAtBase(vehicle, b);
}

/// <summary>
/// Runs the Row 8 support functions, independently of combat, from the single unit step (UnitSystemDriver), once per
/// <see cref="StepSeconds"/>:
///   - Conquest Truck (APC): captures a neutral base through its capture order only (ConquestCapture, ticked every step).
///   - Ammunition resupply (2026-12-19): every unit missing rounds is refilled from near FRIENDLY suppliers (own or allied:
///     UnitCombatRules.IsFriendly), whether or not it fires, empty units included (<see cref="Resupply"/>):
///       a base, within UnitDeploymentSettings.baseResupplyRadius: every unit except the Karl-Gerät;
///       Ammunition Support Tank: supply loads, 1 per round, to every unit except the Karl-Gerät;
///       Karl Ammunition Tank: Karl shells to a Karl-Gerät only;
///       air units: from nobody, except aircraft with UnitDefinition.airResupply (Me 262, Ho 229): as an ordinary troop.
///     As before there is no transfer rate: what is needed and available moves at once. A shot asks for its round
///     immediately (UnitAmmunition.TryConsume), anything else follows on the next step.
/// A vehicle's load is finite and is deducted round by round; it was paid for when it was bought, so nothing is charged
/// again. A BASE has no ammunition stock: every round it supplies is PAID at the existing refill price (AmmunitionRefillRules)
/// by the owner of the troop that receives it, also at an allied base. What cannot be paid is not supplied. Only the player
/// has a resource balance, so a base supplies nobody else's troops. Ammunition vehicles are refilled only by purchase at a player-owned base (<see cref="AmmunitionRefill"/>).
/// </summary>
public static class SupportVehicleSystem
{
    /// <summary>Seconds between support steps (the default target-scan cadence of the weapons).</summary>
    public const float StepSeconds = 0.25f;

    private static float timer;
    private static readonly List<GroundUnit> buffer = new List<GroundUnit>(32);

    /// <summary>Raised after a base was captured by a Conquest Truck: (truck, base).</summary>
    public static event System.Action<GroundUnit, BaseController> BaseCaptured;
    /// <summary>Raised after ammunition moved: (carrier, receiver, rounds).</summary>
    public static event System.Action<GroundUnit, GroundUnit, int> AmmunitionTransferred;

    /// <summary>Raised after a base refilled a unit: (base, receiver, rounds).</summary>
    public static event System.Action<BaseController, GroundUnit, int> BaseResupplied;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetForPlaySession()
    {
        timer = 0f;
        BaseCaptured = null;
        AmmunitionTransferred = null;
        BaseResupplied = null;
    }

    public static void Tick(float deltaSeconds)
    {
        ConquestCapture.Tick(deltaSeconds); // APC capture orders (entrance, entry, 1.25 s wait): every step, exact timing
        timer -= Mathf.Max(0f, deltaSeconds);
        if (timer > 0f) return;
        timer += StepSeconds;
        if (timer <= 0f) timer = StepSeconds;
        Step();
    }

    /// <summary>One support step for every live unit: resupply and support vehicles (tests call it directly).</summary>
    public static void Step()
    {
        UnitAmmunition.PruneDestroyed();
        IReadOnlyList<GroundUnit> all = UnitRegistry.All;
        for (int i = 0; i < all.Count; i++)
        {
            GroundUnit u = all[i];
            if (u == null || !u.IsAlive || u.Definition == null) continue;
            if (u.Definition.UsesLimitedAmmunition) Resupply(u, int.MaxValue);
            if (u.Definition.supportRole == UnitSupportRole.BaseConquest) StepConquest(u);
        }
    }

    /// <summary>
    /// The APC (Conquest Truck) captures ONLY through its capture order (ConquestCapture: the player clicks directly on a
    /// neutral base; the APC drives to the entrance, enters, waits 1.25 s and disappears as the base changes owner).
    /// Parking next to a base no longer captures it (2026-12-12): that proximity capture bypassed the agreed sequence.
    /// Nothing to do per step here; the order is advanced by ConquestCapture.Tick.
    /// </summary>
    private static void StepConquest(GroundUnit truck)
    {
    }

    /// <summary>Raises <see cref="BaseCaptured"/> (ConquestCapture, when an APC completed a capture).</summary>
    internal static void NotifyCaptured(GroundUnit truck, BaseController b) => BaseCaptured?.Invoke(truck, b);

    /// <summary>
    /// The resource balance that pays for ammunition supplied to <paramref name="ownerId"/>'s troops: the player's, for the
    /// player's troops only. No other owner has one (null), and nobody is charged for somebody else's troops.
    /// </summary>
    public static ResourceManager PayerFor(string ownerId) => ownerId == BaseController.PlayerOwnerId ? ResourceManager.Instance : null;

    /// <summary>Sells up to <paramref name="wanted"/> rounds to the receiver at a base in reach; returns the rounds paid and supplied.</summary>
    private static int SupplyFromBase(GroundUnit receiver, int wanted)
    {
        ResourceManager payer = PayerFor(receiver.OwnerId);
        int rounds = AmmunitionRefill.AffordableRounds(payer, wanted);
        if (rounds <= 0) return 0;
        BaseController depot = SupportVehicleRules.SupplyingBase(receiver);
        if (depot == null || !AmmunitionRefill.TryPay(payer, rounds)) return 0;
        int added = UnitAmmunition.Add(receiver, rounds);
        Debug.Assert(added == rounds, "SupportVehicleSystem: every paid round must fit");
        BaseResupplied?.Invoke(depot, receiver, added);
        return added;
    }

    private static readonly System.Comparison<GroundUnit> nearestFirst = (a, b) =>
        (a.transform.position - origin).sqrMagnitude.CompareTo((b.transform.position - origin).sqrMagnitude);
    private static Vector3 origin;

    /// <summary>
    /// Automatic transfer after <paramref name="receiver"/> consumed <paramref name="consumed"/> rounds in ONE event: the
    /// same number of rounds (1:1) is supplied (<see cref="Resupply"/>). Returns the rounds transferred.
    /// </summary>
    public static int ReplenishAfterConsumption(GroundUnit receiver, int consumed) => Resupply(receiver, consumed);

    /// <summary>
    /// Supplies up to <paramref name="limit"/> rounds to <paramref name="receiver"/>, never more than it is missing: first
    /// from a friendly base in reach, as many rounds as the receiver's owner can pay; what is still missing from near eligible
    /// ammunition vehicles, nearest first, each giving at most what it holds. Returns the rounds supplied.
    /// </summary>
    public static int Resupply(GroundUnit receiver, int limit)
    {
        if (limit <= 0 || !SupportVehicleRules.CanBeResupplied(receiver)) return 0;
        int wanted = Mathf.Min(limit, UnitAmmunition.Missing(receiver));
        if (wanted <= 0) return 0;
        int total = SupplyFromBase(receiver, wanted);
        if (total >= wanted) return total;

        buffer.Clear();
        float largest = receiver.Definition.footprintRadius;
        IReadOnlyList<GroundUnit> all = UnitRegistry.All;
        for (int i = 0; i < all.Count; i++)
            if (all[i] != null && all[i].Definition != null && all[i].Definition.IsAmmunitionCarrier)
                largest = Mathf.Max(largest, all[i].Definition.footprintRadius);
        UnitRegistry.QueryRadius(receiver.transform.position, receiver.Definition.footprintRadius + largest + SupportVehicleRules.TransferReach(null, null) + 0.01f, buffer);
        origin = receiver.transform.position;
        buffer.Sort(nearestFirst);
        for (int i = 0; i < buffer.Count && total < wanted; i++)
        {
            GroundUnit carrier = buffer[i];
            if (carrier == null || UnitAmmunition.Get(carrier) <= 0) continue;
            int moved = SupportVehicleRules.TryTransfer(carrier, receiver, wanted - total);
            if (moved <= 0) continue;
            total += moved;
            AmmunitionTransferred?.Invoke(carrier, receiver, moved);
        }

        buffer.Clear();
        return total;
    }
}
