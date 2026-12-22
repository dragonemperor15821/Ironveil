using System;
using System.Collections.Generic;
using Ironveil.Economy;
using UnityEngine;

/// <summary>
/// Fuel used by the player's aircraft, taken from the player's one Fuel balance (no tanks, no second refill system).
///
/// Rate (user, 2026-12-20): UnitDefinition.fuelConsumption is Fuel per <see cref="SecondsPerConsumption"/> seconds of actual
/// travel, charged proportionally. Travel = the aircraft is on its way under an order, including the approach to a target out
/// of range. Circling, waiting, attack runs, dogfights and the flight from the hangar to the staging place use none.
///
/// Without Fuel (user, 2026-12-20) a travelling aircraft stops where it is and keeps its order; it circles there and uses
/// nothing. Waiting aircraft stand in line: after a refill the first ones whose next stretch is covered fly on (at most
/// <see cref="SecondsPerConsumption"/> seconds of travel, less if they are nearly there), so a small refill is not burnt by
/// everybody starting and stopping at once. The line is looked at only after the balance rose, else once a second.
/// </summary>
public static class AircraftFuel
{
    /// <summary>Seconds of travel that use UnitDefinition.fuelConsumption once.</summary>
    public const float SecondsPerConsumption = 5f;
    /// <summary>The balance is charged in whole units at most this often, not per aircraft and step.</summary>
    public const float ChargeInterval = 0.25f;
    private const float RetrySeconds = 1f;
    private const double Nothing = 1e-6;

    private static readonly List<GroundUnit> waiting = new List<GroundUnit>(32);
    private static double owed, available;
    private static bool limited;
    private static long lastBalance;
    private static float sinceCharge, sinceRetry;

    /// <summary>Fuel used by travelling player aircraft this session, charged or not yet charged.</summary>
    public static double TotalUsed { get; private set; }
    public static double Owed => owed;
    /// <summary>Aircraft standing still for want of Fuel.</summary>
    public static int Waiting => waiting.Count;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    public static void Clear()
    {
        waiting.Clear();
        owed = available = TotalUsed = 0.0;
        limited = false;
        lastBalance = 0;
        sinceCharge = sinceRetry = 0f;
    }

    /// <summary>True while <paramref name="u"/> has a journey under an order (also while it waits for Fuel on the way).</summary>
    public static bool HasJourney(GroundUnit u) => u != null && u.State == UnitState.Ready && u.Mover.IsAirborne && u.Mover.IsDriving;

    /// <summary>True while <paramref name="u"/> actually travels.</summary>
    public static bool IsTravelling(GroundUnit u) => HasJourney(u) && (u.Flight == null || !u.Flight.WaitingForFuel);

    /// <summary>Fuel one aircraft of this type uses in <paramref name="seconds"/> of travel. Pure.</summary>
    public static double For(UnitDefinition d, double seconds) => d != null && seconds > 0.0 ? d.fuelConsumption * seconds / SecondsPerConsumption : 0.0;

    /// <summary>Start of a step, before the units move: reads the balance once and lets waiting aircraft fly on after a refill.</summary>
    internal static void BeginStep(float deltaSeconds)
    {
        ResourceManager r = ResourceManager.Instance;
        long balance = 0;
        limited = r != null && r.TryGetBalance(ResourceType.Fuel, out balance);
        if (!limited)
        {
            while (waiting.Count > 0) Release(0); // no balance exists (isolated tests): nothing to wait for
            return;
        }

        available = balance - owed;
        bool refilled = balance > lastBalance;
        lastBalance = balance;
        if (waiting.Count == 0) return;
        sinceRetry += deltaSeconds;
        if (!refilled && sinceRetry < RetrySeconds) return;
        sinceRetry = 0f;
        if (available > Nothing) ServeLine();
    }

    /// <summary>
    /// Called by the aircraft before it moves. True: it may move this step, and the Fuel for it is booked. False: it stands still.
    /// </summary>
    internal static bool MayMove(GroundUnit u, float deltaSeconds)
    {
        AircraftFlight f = u.Flight;
        if (!HasJourney(u))
        {
            f.FuelUnderWay = false;
            if (f.WaitingForFuel) Release(waiting.IndexOf(u)); // stopped or lost its order
            return true;
        }

        if (f.WaitingForFuel) return false;
        double cost = For(u.Definition, deltaSeconds);
        if (cost <= 0.0) return true;
        if (u.OwnerId == BaseController.PlayerOwnerId && limited) // only the player has a Fuel balance
        {
            if (available <= Nothing || (!f.FuelUnderWay && waiting.Count > 0))
            {
                f.WaitingForFuel = true;
                f.FuelUnderWay = false;
                waiting.Add(u);
                sinceCharge = ChargeInterval; // the display shows the empty balance at once
                return false;
            }

            cost = Math.Min(cost, available); // the last step uses what is left: the balance ends at exactly zero
            available -= cost;
            owed += cost;
        }

        f.FuelUnderWay = true;
        f.FuelUsed += cost;
        if (u.OwnerId == BaseController.PlayerOwnerId) TotalUsed += cost;
        return true;
    }

    /// <summary>End of a step: takes the whole units owed from the player's balance (never more than is there).</summary>
    internal static void EndStep(float deltaSeconds)
    {
        sinceCharge += deltaSeconds;
        if (!limited || sinceCharge < ChargeInterval || owed < 1.0 - Nothing) return;
        sinceCharge = 0f;
        long whole = (long)Math.Floor(owed + Nothing);
        owed = Math.Max(0.0, owed - whole);
        ResourceManager r = ResourceManager.Instance;
        if (r == null || !r.TryGetBalance(ResourceType.Fuel, out long balance)) return;
        long take = Math.Min(whole, balance);
        if (take > 0) r.TrySpend(ResourceType.Fuel, take);
        if (r.TryGetBalance(ResourceType.Fuel, out balance)) lastBalance = balance;
    }

    /// <summary>First come, first served; what the aircraft already under way need next is set aside.</summary>
    private static void ServeLine()
    {
        for (int i = waiting.Count - 1; i >= 0; i--) if (!HasJourney(waiting[i]) || !waiting[i].IsAlive) Release(i);
        double free = available;
        IReadOnlyList<GroundUnit> all = UnitRegistry.All;
        for (int i = 0; i < all.Count && free > 0.0; i++)
            if (all[i] != null && all[i].Flight != null && all[i].OwnerId == BaseController.PlayerOwnerId && IsTravelling(all[i])) free -= NextStretch(all[i]);
        while (waiting.Count > 0)
        {
            double need = NextStretch(waiting[0]);
            if (need > free) return;
            free -= need;
            Release(0);
        }
    }

    private static double NextStretch(GroundUnit u)
    {
        GroundMover m = u.Mover;
        Vector3 to = m.Destination - u.transform.position;
        to.y = 0f;
        return For(u.Definition, Mathf.Min(SecondsPerConsumption, to.magnitude / Mathf.Max(0.1f, m.EffectiveSpeed)));
    }

    private static void Release(int i)
    {
        if (i < 0) return;
        GroundUnit u = waiting[i];
        waiting.RemoveAt(i);
        if (u == null || u.Flight == null) return;
        u.Flight.WaitingForFuel = false;
        u.Flight.FuelUnderWay = true; // it does not queue again behind the others
    }
}
