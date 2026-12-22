using UnityEngine;

/// <summary>
/// The only per-frame entry point of the unit system: ONE Update ticks every registered unit (movement, weapon,
/// turret) instead of several Update methods per unit. Created on demand when the first unit registers (nothing runs
/// in a session without units) and kept across scene loads, like RepairCraneDriver. It also hosts the
/// UnitSelectionController (player input for units).
///
/// A unit whose home base has been destroyed or deactivated (New World / base regeneration) is removed, because units
/// are session state of the world they were produced in.
/// </summary>
[AddComponentMenu("")]
public sealed class UnitSystemDriver : MonoBehaviour
{
    public const string HostName = "Unit System";

    private static UnitSystemDriver instance;

    /// <summary>TEST HOOK: when false, Update does not tick (tests call <see cref="Tick"/> with exact time steps).</summary>
    public static bool AutoTick = true;

    public static UnitSystemDriver Instance => instance;

    /// <summary>Simulated seconds this session.</summary>
    public static float Elapsed { get; private set; }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetForPlaySession()
    {
        instance = null;
        AutoTick = true;
        Elapsed = 0f;
        VehicleAnimator.ClearView();
    }

    public static void EnsureRunning()
    {
        if (instance != null || !Application.isPlaying) return;
        var go = new GameObject(HostName);
        DontDestroyOnLoad(go);
        instance = go.AddComponent<UnitSystemDriver>();
        go.AddComponent<UnitSelectionController>();
    }

    private void Update()
    {
        // Distance LOD for vehicle animation: one camera lookup per frame for every unit.
        VehicleAnimator.SetView(Camera.main);
        if (AutoTick) Tick(Time.deltaTime);
    }

    /// <summary>One simulation step of every unit. Allocation-free.</summary>
    public static void Tick(float deltaSeconds)
    {
        if (!(deltaSeconds >= 0f)) return;
        Elapsed += deltaSeconds;
        UnitRegistry.PruneDestroyed();
        UnitRegistry.InvalidateGrid(); // positions changed since the last step: at most one grid rebuild per step
        VehicleHullSpacing.BeginStep(deltaSeconds); // the hull rule's neighbour grid, rebuilt once per step
        GroupMovement.Tick(deltaSeconds); // group formations steer their members before the units move
        GroupBaseAttack.Tick(deltaSeconds); // group base attacks: in-range Flak choice, formation advance to the next Flak
        GroupReform.Tick(deltaSeconds); // idle groups that lost vehicles re-form into the symmetric layout for their count
        AircraftFuel.BeginStep(deltaSeconds); // before anybody moves: aircraft that ran dry fly on after a refill
        var all = UnitRegistry.All;
        for (int i = all.Count - 1; i >= 0; i--)
        {
            if (i >= all.Count) continue; // a unit removed earlier in this step
            GroundUnit u = all[i];
            if (u == null) continue;
            if (u.HomeBaseLost)
            {
                u.Remove();
                continue;
            }

            u.Tick(deltaSeconds);
        }

        AircraftOrders.Tick(deltaSeconds); // aircraft keep clear of each other in the air
        StealthDetection.Tick(); // undetected hostile stealth units are not drawn

        // The visible flight of aircraft, after they moved and fired and before the projectiles they launched are drawn.
        AircraftFlightSystem.Tick(deltaSeconds);

        // Row 8 support functions (Conquest Truck base capture), after the units moved; independent of combat. The
        // ammunition resupply (vehicles and bases) runs here too, whether or not anybody fires.
        SupportVehicleSystem.Tick(deltaSeconds);

        // Combat Visuals Stage 2: projectiles in flight advance after every unit moved and fired; arrivals apply damage.
        FlakFireControl.Tick(deltaSeconds); // Flaks scan, aim and fire at hostile ground troops and aircraft (approved FlakWeaponSpec)
        CombatProjectiles.Tick(deltaSeconds);

        // Destruction remains age with the simulation (5 s hold, fade, recycle).
        CombatRemains.Tick(deltaSeconds);
        FlakHealth.TickWrecks(deltaSeconds); // destroyed Flak wrecks share the remains' lifetime, then are no longer drawn
    }

    private void OnDestroy()
    {
        if (instance == this)
        {
            instance = null;
            VehicleAnimator.ClearView(); // no stale camera frustum outlives the driver that set it
        }
    }
}
