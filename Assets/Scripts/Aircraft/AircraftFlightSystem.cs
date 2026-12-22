using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Steps every aircraft's visible flight once per simulation step, after the units moved and fired (UnitSystemDriver).
/// How often an aircraft is flown follows the Adaptive Rendering Manager: every step in view, every second step when it is
/// tiny on screen, every sixth out of view. Orders, targeting, damage and fuel never depend on that.
/// </summary>
public static class AircraftFlightSystem
{
    public const int TinyEvery = 2, OutOfViewEvery = 6;

    /// <summary>Aircraft stepped last time, and how many of them were flown (the rest only collected their time).</summary>
    public static int Aircraft { get; private set; }
    public static int Flown { get; private set; }

    /// <summary>False: every aircraft is flown every step (measurements).</summary>
    public static bool UseDistanceRates = true;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetForPlaySession()
    {
        Aircraft = Flown = 0;
        UseDistanceRates = true;
    }

    public static void Tick(float deltaSeconds)
    {
        AircraftEffects.BeginStep(deltaSeconds);
        Aircraft = Flown = 0;
        AdaptiveRenderingManager manager = UseDistanceRates ? AdaptiveRenderingManager.Instance : null;
        IReadOnlyList<GroundUnit> all = UnitRegistry.All;
        for (int i = 0; i < all.Count; i++)
        {
            GroundUnit u = all[i];
            if (u == null || u.Flight == null || !u.IsAlive) continue;
            Aircraft++;
            int every = EveryFor(manager, u);
            if (every == 1) Flown++;
            u.Flight.Tick(deltaSeconds, every);
            if (u.Flight.ShowsGunLines) AircraftEffects.ShowGunLines(u);
        }

        AircraftFuel.EndStep(deltaSeconds);
    }

    private static int EveryFor(AdaptiveRenderingManager manager, GroundUnit u)
    {
        if (manager == null || !manager.HasResults || !manager.Objects.TryGet(u, out AdaptiveObject o)) return 1;
        return o.Visibility == AdaptiveVisibility.OutsideView ? OutOfViewEvery : o.Visibility == AdaptiveVisibility.Visible && o.Tier == RenderTier.Lod3 ? TinyEvery : 1;
    }
}
