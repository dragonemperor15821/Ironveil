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

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetForPlaySession()
    {
        instance = null;
        AutoTick = true;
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
        UnitRegistry.PruneDestroyed();
        UnitRegistry.InvalidateGrid(); // positions changed since the last step: at most one grid rebuild per step
        GroupMovement.Tick(deltaSeconds); // group formations steer their members before the units move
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

        // Row 8 support functions (Conquest Truck base capture), after the units moved; independent of combat. Ammunition
        // transfer is not stepped: it follows each consumption (UnitAmmunition.TryConsume).
        SupportVehicleSystem.Tick(deltaSeconds);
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
