using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Combat Phase 1 (2026-12-09): the INDEPENDENT hit points of one constructed Flak. Lives on the Flak's BuildingInstance
/// object, so it belongs to exactly that Flak and disappears with it (an upgrade replaces the Flak object, so the new
/// Flak starts at its new level's maximum).
///
///   - Maximum HP comes only from FlakHitPoints (by the Flak's own building level); current HP starts at the maximum.
///   - Damage is applied to this Flak only; nothing is shared with other Flaks or with the base.
///   - The Flak is destroyed exactly when its HP reaches zero. A destroyed Flak takes no further damage, is no longer a
///     target (CanBeAttacked false) and is shown as a darkened, tilted wreck for the destruction-remains lifetime only
///     (2026-12-11: no permanent wreck): it holds for CombatRemains.HoldSeconds with the ash, sinks into the ground
///     during the ash's CombatRemains.FadeSeconds fade, and its renderers are then switched off for good. It stays in
///     its slot: the planned position, the base's constructed count and the base's combat state still know it
///     (destroyed, not demolished) - only its visual is gone.
///   - A Flak whose level has no specified HP (outside L1..L4) is UNRESOLVED: it cannot take damage and is never a target.
///
/// Created on demand by <see cref="For"/> (BaseCombatState binds every Flak of its base). Concealment
/// (EnemyBaseConcealment) only changes rendering: a hidden Flak keeps its HP and can still be attacked.
/// </summary>
[DisallowMultipleComponent]
public sealed class FlakHealth : MonoBehaviour
{
    /// <summary>Wreck look: colour factor and tilt of a destroyed Flak.</summary>
    public const float WreckColourFactor = 0.18f;
    public const float WreckTiltDegrees = 14f;

    [SerializeField] private float maxHitPoints;
    [SerializeField] private float currentHitPoints;
    [SerializeField] private bool resolved;
    [SerializeField] private bool destroyed;

    // Wreck lifetime (simulation time, UnitSystemDriver -> TickWrecks).
    private static readonly List<FlakHealth> wrecks = new List<FlakHealth>(8);
    private float wreckAge;
    private Vector3 wreckScale;
    private bool wreckRemoved;

    private BuildingInstance instance;
    private BaseController controller;
    private Vector3 aimOffset;
    private float topHeight;
    private float modelHeight;
    private bool hasAimOffset;

    /// <summary>Raised after damage was applied: (flak, amount applied, attacker or null).</summary>
    public event Action<FlakHealth, float, GroundUnit> Damaged;
    /// <summary>Raised once when the Flak is destroyed: (flak, attacker or null).</summary>
    public event Action<FlakHealth, GroundUnit> Destroyed;

    /// <summary>Raised for every Flak destruction anywhere (BaseCombatState listens).</summary>
    public static event Action<FlakHealth, GroundUnit> AnyDestroyed;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetForPlaySession()
    {
        AnyDestroyed = null;
        wrecks.Clear();
    }

    public float MaxHitPoints => maxHitPoints;
    public float CurrentHitPoints => currentHitPoints;
    /// <summary>True when the Flak's level has a specified maximum HP (FlakHitPoints).</summary>
    public bool IsResolved => resolved;
    public bool IsDestroyed => destroyed;
    /// <summary>True once a destroyed Flak's wreck has finished its remains lifetime and is no longer drawn.</summary>
    public bool WreckRemoved => wreckRemoved;
    /// <summary>Seconds since destruction (simulation time), 0 while intact.</summary>
    public float WreckAge => wreckAge;
    /// <summary>True while the Flak can take damage and be targeted: HP specified, not destroyed, object alive.</summary>
    public bool CanBeAttacked => resolved && !destroyed && currentHitPoints > 0f && this != null && isActiveAndEnabled;
    public BuildingInstance Instance => instance;
    public int Level => instance != null ? instance.BuildingLevel : 0;
    public string SlotId => instance != null && instance.Slot != null ? instance.Slot.SlotId : null;
    /// <summary>The base this Flak belongs to.</summary>
    public BaseController Base => controller;
    /// <summary>The owner of the Flak's base (hostility is decided by the base's owner).</summary>
    public string OwnerId => controller != null ? controller.OwnerId : string.Empty;
    public float HealthFraction => maxHitPoints > 0f ? currentHitPoints / maxHitPoints : 0f;

    /// <summary>Point shots aim at: the centre of the Flak's model bounds (measured once; works while concealed).</summary>
    public Vector3 AimPoint
    {
        get
        {
            if (!hasAimOffset) MeasureAimOffset();
            return transform.TransformPoint(aimOffset);
        }
    }

    /// <summary>Point just above the top of the Flak's model (world; HP indicator anchor). Measured once, like <see cref="AimPoint"/>.</summary>
    public Vector3 TopPoint
    {
        get
        {
            if (!hasAimOffset) MeasureAimOffset();
            Vector3 c = transform.TransformPoint(aimOffset);
            return new Vector3(c.x, c.y + topHeight, c.z);
        }
    }

    /// <summary>World height of the Flak's model bounds (measured with <see cref="AimPoint"/>).</summary>
    public float ModelHeight
    {
        get
        {
            if (!hasAimOffset) MeasureAimOffset();
            return modelHeight;
        }
    }

    /// <summary>
    /// Current HP as a whole percentage for display: 100 only at full health; any damage shows at most 99 (rounded
    /// down) and a surviving Flak never shows 0 (at least 1); 0 once destroyed. Pure, from this Flak's own HP.
    /// </summary>
    public int HealthPercent => PercentOf(currentHitPoints, maxHitPoints);

    /// <summary>Display percentage of <paramref name="current"/> / <paramref name="max"/> (see <see cref="HealthPercent"/>). Pure.</summary>
    public static int PercentOf(float current, float max)
    {
        if (!(max > 0f) || !(current > 0f)) return 0;
        if (current >= max) return 100;
        int p = Mathf.FloorToInt(current / max * 100f);
        return Mathf.Clamp(p, 1, 99);
    }

    /// <summary>The FlakHealth of a Flak instance (added and initialised on first use). Null for a non-Flak building.</summary>
    public static FlakHealth For(BuildingInstance flak)
    {
        if (flak == null || flak.Type != BuildingType.Flak) return null;
        FlakHealth h = flak.GetComponent<FlakHealth>();
        if (h == null)
        {
            h = flak.gameObject.AddComponent<FlakHealth>();
            h.Initialise(flak);
        }
        else if (h.instance == null)
        {
            h.instance = flak;
            h.controller = flak.GetComponentInParent<BaseController>(true);
        }

        return h;
    }

    /// <summary>Sets the maximum HP from the Flak's level and fills current HP to it (construction / spawn).</summary>
    public void Initialise(BuildingInstance flak)
    {
        instance = flak;
        controller = flak != null ? flak.GetComponentInParent<BaseController>(true) : null;
        resolved = FlakHitPoints.TryGetMaxHitPoints(flak != null ? flak.BuildingLevel : 0, out float max);
        maxHitPoints = resolved ? max : 0f;
        currentHitPoints = maxHitPoints;
        if (destroyed && wrecks.Contains(this)) { wrecks.Remove(this); transform.localScale = wreckScale; }
        if (wreckRemoved)
        {
            // a re-initialised (intact again) Flak is drawn again; the hidden-wreck state never outlives destruction
            foreach (Renderer r in GetComponentsInChildren<Renderer>(true)) r.enabled = true;
            wreckRemoved = false;
        }

        destroyed = false;
        hasAimOffset = false;
    }

    /// <summary>
    /// Applies <paramref name="amount"/> damage to THIS Flak; returns the amount actually removed (0 when destroyed,
    /// unresolved or the amount is not positive). Destroys the Flak exactly when its HP reaches zero.
    /// </summary>
    public float TakeDamage(float amount, GroundUnit attacker)
    {
        if (!(amount > 0f) || !resolved || destroyed || currentHitPoints <= 0f) return 0f;
        float applied = Mathf.Min(amount, currentHitPoints);
        currentHitPoints -= applied;
        Damaged?.Invoke(this, applied, attacker);
        if (currentHitPoints <= 0f)
        {
            currentHitPoints = 0f;
            destroyed = true;
            ShowWreck();
            CombatRemains.FlakDestroyed(this); // explosion + 5 s ash remains at the Flak's position // explosion + 5 s ash remains at the Flak's position
            Destroyed?.Invoke(this, attacker);
            Action<FlakHealth, GroundUnit> any = AnyDestroyed;
            if (any != null)
            {
                foreach (Delegate d in any.GetInvocationList())
                {
                    try { ((Action<FlakHealth, GroundUnit>)d)(this, attacker); }
                    catch (Exception e) { Debug.LogException(e); }
                }
            }
        }

        return applied;
    }

    private void ShowWreck()
    {
        foreach (Renderer r in GetComponentsInChildren<Renderer>(true)) CombatTint.Darken(r, WreckColourFactor);
        // Tilted on its slot, as if knocked off its mount (rotation only: the planned position never changes).
        transform.localRotation = transform.localRotation * Quaternion.Euler(WreckTiltDegrees, 0f, WreckTiltDegrees * 0.5f);
        wreckAge = 0f;
        wreckScale = transform.localScale;
        wreckRemoved = false;
        if (!wrecks.Contains(this)) wrecks.Add(this);
    }

    /// <summary>
    /// Advances every wreck with the simulation (UnitSystemDriver, next to CombatRemains.Tick): full wreck while the ash
    /// holds, sinking into the ground while it fades, then not drawn at all - the same 5 s + 1 s lifetime as the remains.
    /// </summary>
    public static void TickWrecks(float deltaSeconds)
    {
        if (!(deltaSeconds > 0f) || wrecks.Count == 0) return;
        for (int i = wrecks.Count - 1; i >= 0; i--)
        {
            FlakHealth f = wrecks[i];
            if (f == null || !f.destroyed) { wrecks.RemoveAt(i); continue; }
            f.wreckAge += deltaSeconds;
            if (f.wreckAge <= CombatRemains.HoldSeconds) continue;
            float k = Mathf.Clamp01((f.wreckAge - CombatRemains.HoldSeconds) / CombatRemains.FadeSeconds);
            f.transform.localScale = new Vector3(f.wreckScale.x, f.wreckScale.y * Mathf.Max(0.02f, 1f - k), f.wreckScale.z);
            if (f.wreckAge < CombatRemains.TotalLifetime) continue;
            foreach (Renderer r in f.GetComponentsInChildren<Renderer>(true)) r.enabled = false;
            f.transform.localScale = f.wreckScale; // only the visual is gone; the object, slot and state stay
            f.wreckRemoved = true;
            wrecks.RemoveAt(i);
        }
    }

    /// <summary>Wrecks still visible (tests).</summary>
    public static int LiveWrecks => wrecks.Count;

    private void MeasureAimOffset()
    {
        hasAimOffset = true;
        Renderer[] rs = GetComponentsInChildren<Renderer>(true);
        if (rs.Length == 0) { aimOffset = Vector3.zero; topHeight = 0f; modelHeight = 0f; return; }
        Bounds b = rs[0].bounds;
        for (int i = 1; i < rs.Length; i++) b.Encapsulate(rs[i].bounds);
        aimOffset = transform.InverseTransformPoint(b.center);
        topHeight = b.extents.y;
        modelHeight = b.size.y;
    }
}
