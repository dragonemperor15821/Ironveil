using System;
using UnityEngine;

/// <summary>Lifecycle of a deployed unit.</summary>
public enum UnitState
{
    /// <summary>Leaving the base: driving out of the entrance to its formation slot. Not selectable.</summary>
    Deploying = 0,
    /// <summary>In position (or under orders): selectable and commandable.</summary>
    Ready = 1,
    Dead = 2,
}

/// <summary>
/// The root of every deployable ground unit. Owns no behaviour of its own beyond orchestration: it binds the shared
/// parts (GroundMover, TurretAimer, UnitWeapon, UnitHealth) to the unit's UnitDefinition and ticks them from the single
/// UnitSystemDriver update. Vehicle specifics (stats, model, weapon, speeds) come only from the definition and prefab.
/// </summary>
[DisallowMultipleComponent]
public sealed class GroundUnit : MonoBehaviour
{
    [SerializeField] private UnitDefinition definition;
    [SerializeField] private string ownerId = BaseController.PlayerOwnerId;
    [SerializeField] private GroundMover mover;
    [SerializeField] private TurretAimer turret;
    [SerializeField] private UnitWeapon weapon;
    [SerializeField] private UnitHealth health;
    [SerializeField] private VehicleAnimator animator;
    private WeaponPresentation presentation;
    [Tooltip("Height of the aim point above the root (world units).")]
    [SerializeField] private float aimHeight = 0.15f;
    [Tooltip("Material of the selection ring (assigned by the prefab, so it is included in builds).")]
    [SerializeField] private Material selectionMaterial;

    private static int nextSerial = 1;
    private static Mesh ringMesh;

    private BaseController homeBase;
    private bool hasHomeBase;
    private Transform ring;
    private float chaseCooldown;

    /// <summary>Raised when the state changes (Deploying -> Ready, -> Dead).</summary>
    public event Action<GroundUnit, UnitState> StateChanged;

    public UnitDefinition Definition => definition;
    /// <summary>What this unit is as a target (its definition's domain: Ground for every existing troop).</summary>
    public UnitDomain Domain => definition != null ? definition.domain : UnitDomain.Ground;
    public string OwnerId => ownerId;
    public UnitState State { get; private set; } = UnitState.Deploying;
    public int Serial { get; private set; }
    public GroundMover Mover => mover;
    public TurretAimer Turret => turret;
    public UnitWeapon Weapon => weapon;
    public UnitHealth Health => health;
    /// <summary>Procedural animation (wheels, suspension, recoil); optional, null for a unit without one.</summary>
    public VehicleAnimator Animator => animator;
    /// <summary>Shot presentation (barrel tips, flashes, burst rounds, artillery elevation); added at Initialize.</summary>
    public WeaponPresentation Presentation => presentation;
    public bool IsAlive => State != UnitState.Dead && health != null && health.CurrentHealth > 0f && this != null;
    public bool IsSelectable => State == UnitState.Ready && IsAlive;
    public bool IsSelected { get; private set; }
    public Vector3 AimPoint => transform.position + Vector3.up * aimHeight;
    /// <summary>The visible flight of an aircraft (null for everything on the ground). Presentation only.</summary>
    public AircraftFlight Flight { get; private set; }
    /// <summary>Where the unit is SEEN: shots, labels and explosions go there. Every rule measures from the root (<see cref="AimPoint"/>).</summary>
    public Vector3 BodyPoint => Flight != null ? Flight.Position : AimPoint;
    /// <summary>
    /// The vehicle's measured size on the ground (x = width, y = length, world units), from its own meshes at
    /// Initialize. Used for formation spacing only; collision and navigation keep the definition's footprint radius.
    /// </summary>
    public Vector2 HullSize { get; private set; }
    /// <summary>Centre of the measured hull rectangle relative to the root, in the unit's own frame (x = right, y = forward).</summary>
    public Vector2 HullCentre { get; private set; }
    public Material SelectionMaterial { get => selectionMaterial; set => selectionMaterial = value; }
    public Transform SelectionRing => ring;

    /// <summary>The base that produced the unit.</summary>
    public BaseController HomeBase => homeBase;
    /// <summary>Formation slot reserved in front of the home base (-1 when the unit has left it).</summary>
    public int AssemblySlot { get; private set; } = -1;

    /// <summary>True when the producing base was destroyed or deactivated (New World): the unit is removed.</summary>
    public bool HomeBaseLost => hasHomeBase && (homeBase == null || !homeBase.gameObject.activeInHierarchy);

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetForPlaySession() => nextSerial = 1;

    /// <summary>Binds the parts (prefab references; GetComponent fallback) for the definition and owner, and registers the unit.</summary>
    public void Initialize(UnitDefinition def, string owner)
    {
        definition = def;
        ownerId = string.IsNullOrEmpty(owner) ? BaseController.PlayerOwnerId : owner;
        if (mover == null) mover = GetComponent<GroundMover>();
        if (turret == null) turret = GetComponent<TurretAimer>();
        if (weapon == null) weapon = GetComponent<UnitWeapon>();
        if (health == null) health = GetComponent<UnitHealth>();
        if (animator == null) animator = GetComponent<VehicleAnimator>();
        if (def == null || mover == null || turret == null || weapon == null || health == null)
            throw new InvalidOperationException($"{name}: a ground unit needs a definition, GroundMover, TurretAimer, UnitWeapon and UnitHealth.");

        Serial = nextSerial++;
        HullSize = MeasureHull(def.footprintRadius, out Vector2 hullCentre);
        HullCentre = hullCentre;
        mover.Configure(def.SpeedUnity, def.hullTurnDegreesPerSecond, def.footprintRadius);
        mover.ConfigureFlight(def.IsAirborne ? def.flightAltitude : 0f);
        turret.Configure(def.turretTurnDegreesPerSecond);
        weapon.Configure(this, def, turret);
        health.Configure(this, def.MaxHealth);
        if (animator != null) animator.Configure(weapon);
        // Combat Visuals Stage 2: shot presentation (barrels, flashes, burst rounds, artillery elevation), added at runtime.
        presentation = GetComponent<WeaponPresentation>();
        if (presentation == null) presentation = gameObject.AddComponent<WeaponPresentation>();
        presentation.Configure(this, turret, WeaponVisuals.For(def));
        weapon.BindPresentation(presentation);
        if (def.IsAirborne) Flight ??= new AircraftFlight(this); // once: it remembers the model's place in the prefab
        health.Died -= OnDied;
        health.Died += OnDied;
        mover.Arrived -= OnArrived;
        mover.Arrived += OnArrived;
        State = UnitState.Ready;
        UnitRegistry.Register(this);
    }

    /// <summary>Width and length of the unit's meshes in its own (yaw) frame; the footprint diameter without meshes.</summary>
    private Vector2 MeasureHull(float footprintRadius, out Vector2 centre)
    {
        centre = Vector2.zero;
        bool any = false;
        Vector3 min = Vector3.zero, max = Vector3.zero;
        Vector3 scale = transform.lossyScale;
        foreach (Renderer r in GetComponentsInChildren<Renderer>(true))
        {
            Mesh mesh = r is MeshRenderer ? r.GetComponent<MeshFilter>()?.sharedMesh : (r as SkinnedMeshRenderer)?.sharedMesh;
            if (mesh == null) continue;
            Bounds b = r is SkinnedMeshRenderer ? r.localBounds : mesh.bounds;
            for (int c = 0; c < 8; c++)
            {
                Vector3 corner = b.center + Vector3.Scale(b.extents, new Vector3((c & 1) == 0 ? -1 : 1, (c & 2) == 0 ? -1 : 1, (c & 4) == 0 ? -1 : 1));
                Vector3 local = Vector3.Scale(transform.InverseTransformPoint(r.transform.TransformPoint(corner)), scale);
                if (!any) { min = max = local; any = true; }
                else { min = Vector3.Min(min, local); max = Vector3.Max(max, local); }
            }
        }

        float fallback = Mathf.Max(0.1f, footprintRadius * 1.8f);
        if (!any) return new Vector2(fallback, fallback);
        centre = new Vector2((min.x + max.x) * 0.5f, (min.z + max.z) * 0.5f);
        return new Vector2(Mathf.Max(0.05f, max.x - min.x), Mathf.Max(0.05f, max.z - min.z));
    }

    /// <summary>Starts the exit sequence: not selectable until the unit reaches <paramref name="path"/>'s end and faces <paramref name="finalYaw"/>.</summary>
    public void BeginDeployment(BaseController producer, int assemblySlot, System.Collections.Generic.IList<Vector3> path, float finalYaw)
    {
        homeBase = producer;
        hasHomeBase = producer != null;
        AssemblySlot = assemblySlot;
        SetState(UnitState.Deploying);
        mover.FollowPath(path, finalYaw, false);
    }

    internal void Tick(float deltaSeconds)
    {
        if (State == UnitState.Dead) return;
        if (chaseCooldown > 0f) chaseCooldown -= deltaSeconds;
        if (Flight == null || (!Flight.IsRollingOut(deltaSeconds) && AircraftFuel.MayMove(this, deltaSeconds))) mover.Tick(deltaSeconds); // an aircraft leaves once it has taken off, and needs Fuel to travel
        if (weapon.enabled) weapon.Tick(deltaSeconds); // a disabled weapon holds fire (and leaves the turret alone)
        if (turret.IsFixedMount) UpdateHullAim();
        turret.Tick(deltaSeconds);
        if (animator != null) animator.Tick(deltaSeconds); // after movement, aim and fire: animates what happened this step
        if (presentation != null) presentation.Tick(deltaSeconds); // burst rounds, gun elevation
    }

    /// <summary>
    /// Fixed casemate gun (T28): the WHOLE vehicle aims. While the unit is ready, its weapon is active and it has a target,
    /// the mover is asked to face the yaw that points the fixed gun at it (the mover applies it only when not driving a
    /// leg, so movement and aiming never alternate); otherwise the request is cleared.
    /// </summary>
    private void UpdateHullAim()
    {
        if (State == UnitState.Ready && weapon.enabled && turret.HasTarget) mover.SetAimYaw(turret.DesiredWorldYaw);
        else mover.ClearAimYaw();
    }

    // ------------------------------------------------------------------ orders (player)

    /// <summary>Single-unit move order: reverses for a short move behind the hull (<see cref="GroundMover.WantsReverse"/>).</summary>
    public bool CommandMove(Vector3 destination) =>
        CommandMove(destination, float.PositiveInfinity, null, GroundMover.WantsReverse(transform.forward, transform.position, destination));

    /// <summary>
    /// Move order as part of a group formation (GroupFormation): at most <paramref name="maxSpeed"/> (the group's
    /// slowest member) and turning to <paramref name="yaw"/> on arrival.
    /// </summary>
    public bool CommandMove(Vector3 destination, float maxSpeed, float? yaw) => CommandMove(destination, maxSpeed, yaw, false);

    /// <summary>As above; <paramref name="reverse"/>: the order is driven in reverse (decided per group by GroupFormation).</summary>
    public bool CommandMove(Vector3 destination, float maxSpeed, float? yaw, bool reverse)
    {
        if (!IsSelectable) return false;
        ConquestCapture.Cancel(this); // another order ends an APC's capture order
        GroupMovement.Detach(this); // an individual order takes the unit out of any group formation
        GroupBaseAttack.Leave(this);
        weapon.ClearForcedTarget();
        LeaveFormation();
        return mover.MoveTo(destination, maxSpeed, yaw, reverse);
    }

    /// <summary>
    /// GroupMovement: the unit starts marching in a group formation (it gives up a forced target and its base formation
    /// slot; its mover is then steered every step by <see cref="FollowFormation"/>). Combat, health and targeting stay
    /// the unit's own: an auto-acquired target is still engaged while it marches.
    /// </summary>
    internal void BeginGroupMarch()
    {
        ConquestCapture.Cancel(this);
        weapon.ClearForcedTarget();
        LeaveFormation();
        mover.Stop();
    }

    /// <summary>GroupMovement: steer toward the unit's (moving) formation slot.</summary>
    internal void FollowFormation(Vector3 target, float maxSpeed, float yaw, bool reverse = false)
    {
        if (State != UnitState.Ready) return;
        mover.FollowTo(target, maxSpeed, yaw, reverse);
    }

    /// <summary>Attack order on a hostile unit: the turret engages it and the unit closes to weapon range.</summary>
    public bool CommandAttack(GroundUnit enemy)
    {
        if (!IsSelectable || !weapon.SetForcedTarget(enemy)) return false;
        ConquestCapture.Cancel(this);
        GroupBaseAttack.Leave(this);
        GroupMovement.Detach(this);
        LeaveFormation();
        ChaseForWeapon(enemy, weapon.WeaponRangeAgainst(enemy));
        return true;
    }

    /// <summary>
    /// Combat Phase 1: attack order on a hostile base - the weapon engages the base's surviving Flaks one after another
    /// (nearest first), and the unit closes to weapon range of each. False when this troop cannot damage Flaks
    /// (unresolved / zero firepower vs base) or the base has no attackable Flak.
    /// </summary>
    /// <summary>
    /// True while the unit is part of a GROUP base attack (GroupBaseAttack): it keeps its formation slot and never chases
    /// a Flak on its own; it fires at Flaks within its range.
    /// </summary>
    public bool HoldsFormationAttack { get; private set; }

    internal void SetFormationAttackHold(bool hold) => HoldsFormationAttack = hold;

    /// <summary>
    /// Single-troop attack order on a hostile base (closes to weapon range of the nearest Flak). Player orders on a
    /// selection go through <see cref="GroupBaseAttack.Begin"/>, which keeps each group in formation.
    /// </summary>
    public bool CommandAttackBase(BaseCombatState enemyBase)
    {
        GroupBaseAttack.Leave(this);
        if (!IsSelectable || !weapon.SetForcedBase(enemyBase)) return false;
        GroupMovement.Detach(this);
        LeaveFormation();
        chaseCooldown = 0f;
        if (weapon.FlakTarget != null) ChaseToward(weapon.FlakTarget.transform.position, weapon.FlakWeaponRange);
        return true;
    }

    /// <summary>Called by the weapon for a forced target: drive toward it while out of range, stop once in range.</summary>
    internal void ChaseForWeapon(GroundUnit enemy, float range)
    {
        if (enemy == null || State != UnitState.Ready) return;
        ChaseToward(enemy.transform.position, range);
    }

    /// <summary>Drive toward <paramref name="targetPosition"/> while farther than weapon range, stop once in range.</summary>
    internal void ChaseToward(Vector3 targetPosition, float range)
    {
        if (State != UnitState.Ready) return;
        Vector3 d = targetPosition - transform.position;
        d.y = 0f;
        if (d.magnitude <= range * 0.95f)
        {
            if (mover.IsMoving) mover.Stop();
            return;
        }

        if ((chaseCooldown > 0f || (Flight != null && Flight.WaitingForFuel)) && mover.IsMoving) return;
        chaseCooldown = 1f; // re-plan at most once a second
        mover.MoveTo(targetPosition - d.normalized * (range * 0.8f));
    }

    // ------------------------------------------------------------------ selection

    /// <summary>
    /// Marks the unit selected. <paramref name="showRing"/> = false when the unit is selected as part of a GROUP: the
    /// group's single indicator (GroupSelectionIndicator) is drawn instead of a ring per vehicle.
    /// </summary>
    public void SetSelected(bool selected, bool showRing = true)
    {
        bool ringWanted = selected && showRing;
        if (IsSelected == selected && (ring != null && ring.gameObject.activeSelf) == ringWanted) return;
        IsSelected = selected;
        if (ringWanted && ring == null) ring = CreateRing();
        if (ring != null) ring.gameObject.SetActive(ringWanted);
    }

    private Transform CreateRing()
    {
        if (ringMesh == null) ringMesh = BuildRingMesh(48, 0.86f, 1f);
        var go = new GameObject("Selection Ring");
        go.layer = gameObject.layer;
        Transform t = go.transform;
        t.SetParent(transform, false);
        float r = definition != null ? definition.footprintRadius * 1.15f : 0.4f;
        t.localPosition = new Vector3(0f, 0.02f, 0f);
        t.localScale = new Vector3(r, 1f, r);
        go.AddComponent<MeshFilter>().sharedMesh = ringMesh;
        var mr = go.AddComponent<MeshRenderer>();
        mr.sharedMaterial = selectionMaterial;
        mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        mr.receiveShadows = false;
        return t;
    }

    /// <summary>Flat annulus in XZ (inner/outer radius as fractions of 1), shared by every unit.</summary>
    public static Mesh BuildRingMesh(int segments, float inner, float outer)
    {
        var mesh = new Mesh { name = "Unit Selection Ring" };
        var v = new Vector3[segments * 2];
        var tris = new int[segments * 6];
        for (int i = 0; i < segments; i++)
        {
            float a = i * Mathf.PI * 2f / segments;
            float c = Mathf.Cos(a), s = Mathf.Sin(a);
            v[i * 2] = new Vector3(c * inner, 0f, s * inner);
            v[i * 2 + 1] = new Vector3(c * outer, 0f, s * outer);
            int n = (i + 1) % segments;
            int k = i * 6;
            tris[k] = i * 2; tris[k + 1] = n * 2; tris[k + 2] = i * 2 + 1;
            tris[k + 3] = i * 2 + 1; tris[k + 4] = n * 2; tris[k + 5] = n * 2 + 1;
        }

        mesh.vertices = v;
        mesh.triangles = tris;
        mesh.RecalculateNormals();
        mesh.RecalculateBounds();
        return mesh;
    }

    // ------------------------------------------------------------------ lifecycle

    private void OnArrived(GroundMover m)
    {
        if (State != UnitState.Deploying) return;
        SetState(UnitState.Ready);
        TroopGroups.SettleArrival(this); // a local group standing in the field: drive out to it; a distant one is never followed
    }

    private void OnDied(UnitHealth h, GroundUnit killer)
    {
        CombatRemains.TroopDestroyed(this); // explosion + 5 s ash remains at the exact death position, before removal
        SetState(UnitState.Dead);
        Remove();
    }

    private void SetState(UnitState state)
    {
        if (State == state) return;
        State = state;
        if (state != UnitState.Ready) SetSelected(false);
        StateChanged?.Invoke(this, state);
    }

    /// <summary>Gives the formation slot back to the home base (the unit took an order, died or was removed).</summary>
    private void LeaveFormation()
    {
        int slot = AssemblySlot;
        AssemblySlot = -1;
        if (slot < 0 || homeBase == null) return;
        BaseFormation formation = homeBase.GetComponent<BaseFormation>();
        if (formation != null) formation.Release(slot, this);
    }

    /// <summary>Takes the unit out of the game (death, lost home base).</summary>
    public void Remove()
    {
        ConquestCapture.Cancel(this);
        GroupBaseAttack.Leave(this);
        GroupMovement.Detach(this);
        LeaveFormation();
        SetSelected(false);
        UnitSelectionController.NotifyRemoved(this);
        UnitRegistry.Unregister(this);
        if (mover != null) mover.Stop();
        if (Application.isPlaying) Destroy(gameObject);
        else gameObject.SetActive(false);
    }

    private void OnDestroy()
    {
        LeaveFormation();
        UnitRegistry.Unregister(this);
        UnitSelectionController.NotifyRemoved(this);
    }
}
