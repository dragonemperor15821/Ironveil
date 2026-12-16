using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Combat Phase 1 (2026-12-09): the combat state of ONE base, derived from its own Flaks (BaseFlakDefence slots, each
/// with an independent FlakHealth). General for any Flak count and level, and for every affiliation (player, NPC enemy,
/// future enemy players): nothing here knows the NPC configuration.
///
///   TotalFlaks      constructed Flaks on the base (destroyed ones included: destroyed is not demolished)
///   DestroyedFlaks  of those, the destroyed ones
///   ActiveFlaks     surviving Flaks (Total - Destroyed)
///   IsDefended      at least one surviving Flak
///   IsEligibleForCapture  not player-owned, not the Home Base, and every Flak it has is destroyed (ActiveFlaks == 0).
///                   Only the state: capture itself (Conquest Truck / APC) is a later phase.
///
/// The Flak list is rebuilt lazily when any slot's occupant changed (BuildingSlot.OccupancyVersion), so construction,
/// demolition and upgrades are followed without per-frame work. Every live state is registered for target scans.
/// </summary>
[DisallowMultipleComponent]
public sealed class BaseCombatState : MonoBehaviour
{
    private static readonly List<BaseCombatState> all = new List<BaseCombatState>(400);

    private readonly List<FlakHealth> flaks = new List<FlakHealth>(28);
    private BaseController controller;
    private BaseFlakDefence defence;
    private int boundVersion = -1;
    private bool wasDefended;
    private float flakRadius;
    // Flat (x, z) position of each Flak in the list, read when the list is built: a constructed Flak never moves.
    private readonly List<Vector2> flakPositions = new List<Vector2>(28);

    /// <summary>Raised when one of this base's Flaks is destroyed: (state, flak).</summary>
    public event Action<BaseCombatState, FlakHealth> FlakDestroyed;
    /// <summary>Raised for any base whose last surviving Flak was destroyed (it became eligible for capture).</summary>
    public static event Action<BaseCombatState> AnyBaseUndefended;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetForPlaySession()
    {
        AnyBaseUndefended = null;
        all.Clear();
        FlakHealth.AnyDestroyed -= OnAnyFlakDestroyed;
        subscribed = false;
    }

    private static bool subscribed;

    /// <summary>Every enabled base combat state (target scans).</summary>
    public static IReadOnlyList<BaseCombatState> All => all;

    public BaseController Controller => controller;
    public BaseFlakDefence Defence => defence;
    public BaseAffiliation Affiliation => BaseAffiliations.Of(controller);

    /// <summary>The combat state of a base (added on first use). Null for a base without a bound Flak defence.</summary>
    public static BaseCombatState For(BaseController controller)
    {
        if (controller == null) return null;
        BaseCombatState s = controller.GetComponent<BaseCombatState>();
        if (s == null)
        {
            if (BaseConstruction.GetDefence(controller) == null) return null;
            s = controller.gameObject.AddComponent<BaseCombatState>();
        }

        s.Bind();
        // OnEnable does not run for components added in edit mode (tools, edit-mode tests): register directly.
        if (s.isActiveAndEnabled || !Application.isPlaying) s.Register();
        return s;
    }

    private void Awake() => Bind();

    private void OnEnable() => Register();

    private void OnDisable() => all.Remove(this);

    private void Register()
    {
        all.RemoveAll(x => x == null);
        if (!all.Contains(this)) all.Add(this);
        FlakHpIndicators.EnsureRunning(); // Combat Visuals Stage 1: HP percentages (play mode only)
        FogOfWar.EnsureRunning(); // Combat Visuals Stage 3: fog of war and friendly vision (play mode only)
        if (!subscribed)
        {
            FlakHealth.AnyDestroyed += OnAnyFlakDestroyed;
            subscribed = true;
        }
    }

    private void Bind()
    {
        if (controller == null) controller = GetComponent<BaseController>();
        if (defence == null) defence = GetComponent<BaseFlakDefence>();
    }

    /// <summary>Rebuilds the Flak list when slots changed. Cheap when nothing changed.</summary>
    public void Refresh(bool force = false)
    {
        Bind();
        if (!force && boundVersion == BuildingSlot.OccupancyVersion) return;
        boundVersion = BuildingSlot.OccupancyVersion;
        flaks.Clear();
        flakPositions.Clear();
        FlakListVersion++;
        flakRadius = 0f;
        if (defence == null || defence.Layout == null) return;
        foreach (FlakDefensiveLayout.Position p in defence.Layout.InConstructionOrder())
        {
            BuildingSlot slot = defence.GetSlot(p.slotId);
            if (slot == null || !slot.IsOccupied || !slot.Occupant.gameObject.activeInHierarchy) continue;
            FlakHealth h = FlakHealth.For(slot.Occupant);
            if (h == null) continue;
            flaks.Add(h);
            Vector3 at = h.transform.position;
            flakPositions.Add(new Vector2(at.x, at.z));
            flakRadius = Mathf.Max(flakRadius, FlatDistance(transform.position, h.transform.position));
        }

        wasDefended = ActiveFlaksNoRefresh > 0;
    }

    /// <summary>This base's constructed Flaks in construction order (destroyed ones included).</summary>
    public IReadOnlyList<FlakHealth> Flaks { get { Refresh(); return flaks; } }

    /// <summary>Largest flat distance of a Flak from the base centre (target scans skip bases out of reach).</summary>
    public float FlakRadius { get { Refresh(); return flakRadius; } }

    public int TotalFlaks { get { Refresh(); return flaks.Count; } }

    public int DestroyedFlaks
    {
        get
        {
            Refresh();
            int n = 0;
            for (int i = 0; i < flaks.Count; i++) if (flaks[i] != null && flaks[i].IsDestroyed) n++;
            return n;
        }
    }

    public int ActiveFlaks { get { Refresh(); return ActiveFlaksNoRefresh; } }

    private int ActiveFlaksNoRefresh
    {
        get
        {
            int n = 0;
            for (int i = 0; i < flaks.Count; i++) if (flaks[i] != null && !flaks[i].IsDestroyed) n++;
            return n;
        }
    }

    /// <summary>True while at least one Flak of the base survives.</summary>
    public bool IsDefended => ActiveFlaks > 0;

    /// <summary>
    /// True when the base may be captured (later phase): not the player's, not the Home Base, and every Flak it has is
    /// destroyed. A base with surviving Flaks is never eligible, whatever their number.
    /// </summary>
    public bool IsEligibleForCapture =>
        controller != null && !controller.IsPlayerOwned && !controller.IsHomeBase && ActiveFlaks == 0;

    /// <summary>Total of the surviving Flaks' current HP.</summary>
    public float RemainingFlakHitPoints
    {
        get
        {
            Refresh();
            float hp = 0f;
            for (int i = 0; i < flaks.Count; i++) if (flaks[i] != null && !flaks[i].IsDestroyed) hp += flaks[i].CurrentHitPoints;
            return hp;
        }
    }

    /// <summary>The attackable Flak of this base nearest to <paramref name="from"/> (flat distance), or null.</summary>
    public FlakHealth NearestAttackableFlak(Vector3 from)
    {
        Refresh();
        FlakHealth best = null;
        float bestD = float.MaxValue;
        for (int i = 0; i < flaks.Count; i++)
        {
            FlakHealth f = flaks[i];
            if (f == null || !f.CanBeAttacked) continue;
            float d = FlatDistance(from, f.transform.position);
            if (d < bestD) { bestD = d; best = f; }
        }

        return best;
    }

    /// <summary>True when <paramref name="flak"/> is one of this base's Flaks.</summary>
    public bool Owns(FlakHealth flak) { Refresh(); return flak != null && flaks.Contains(flak); }

    /// <summary>
    /// Changes whenever the Flak list is rebuilt (a Flak built, removed or replaced). Lets a troop keep what it worked out
    /// from the list until the list changes. A destroyed Flak stays in the list: that does not change the version.
    /// Call <see cref="Refresh"/> (or read <see cref="Flaks"/>) first.
    /// </summary>
    internal int FlakListVersion { get; private set; }

    /// <summary>Flat (x, z) positions of <see cref="Flaks"/>, same order. Call <see cref="Refresh"/> first.</summary>
    internal List<Vector2> FlakPositions => flakPositions;

    /// <summary>True while at least one Flak can be attacked (the same answer as NearestAttackableFlak != null).</summary>
    public bool HasAttackableFlak
    {
        get
        {
            Refresh();
            for (int i = 0; i < flaks.Count; i++) if (flaks[i] != null && flaks[i].CanBeAttacked) return true;
            return false;
        }
    }

    public static float FlatDistance(Vector3 a, Vector3 b)
    {
        float dx = a.x - b.x, dz = a.z - b.z;
        return Mathf.Sqrt(dx * dx + dz * dz);
    }

    /// <summary>The state of the base a Flak belongs to (null when it has none).</summary>
    public static BaseCombatState Of(FlakHealth flak) =>
        flak != null && flak.Base != null ? flak.Base.GetComponent<BaseCombatState>() : null;

    private static void OnAnyFlakDestroyed(FlakHealth flak, GroundUnit attacker)
    {
        BaseCombatState s = Of(flak);
        if (s == null) return;
        s.FlakDestroyed?.Invoke(s, flak);
        bool defended = s.ActiveFlaks > 0;
        if (s.wasDefended && !defended)
        {
            Debug.Log($"{s.controller.BaseName} ({s.controller.BaseId}): every Flak destroyed; the base is undefended and eligible for capture.", s);
            AnyBaseUndefended?.Invoke(s);
        }

        s.wasDefended = defended;
    }
}
