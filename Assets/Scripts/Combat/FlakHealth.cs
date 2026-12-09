using System;
using UnityEngine;

/// <summary>
/// Combat Phase 1 (2026-12-09): the INDEPENDENT hit points of one constructed Flak. Lives on the Flak's BuildingInstance
/// object, so it belongs to exactly that Flak and disappears with it (an upgrade replaces the Flak object, so the new
/// Flak starts at its new level's maximum).
///
///   - Maximum HP comes only from FlakHitPoints (by the Flak's own building level); current HP starts at the maximum.
///   - Damage is applied to this Flak only; nothing is shared with other Flaks or with the base.
///   - The Flak is destroyed exactly when its HP reaches zero. A destroyed Flak takes no further damage, is no longer a
///     target (CanBeAttacked false) and is shown as a darkened, tilted wreck. It stays in its slot: the planned
///     position, the base's constructed count and the base's combat state still know it (destroyed, not demolished).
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

    private BuildingInstance instance;
    private BaseController controller;
    private Vector3 aimOffset;
    private bool hasAimOffset;

    /// <summary>Raised after damage was applied: (flak, amount applied, attacker or null).</summary>
    public event Action<FlakHealth, float, GroundUnit> Damaged;
    /// <summary>Raised once when the Flak is destroyed: (flak, attacker or null).</summary>
    public event Action<FlakHealth, GroundUnit> Destroyed;

    /// <summary>Raised for every Flak destruction anywhere (BaseCombatState listens).</summary>
    public static event Action<FlakHealth, GroundUnit> AnyDestroyed;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetForPlaySession() => AnyDestroyed = null;

    public float MaxHitPoints => maxHitPoints;
    public float CurrentHitPoints => currentHitPoints;
    /// <summary>True when the Flak's level has a specified maximum HP (FlakHitPoints).</summary>
    public bool IsResolved => resolved;
    public bool IsDestroyed => destroyed;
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
    }

    private void MeasureAimOffset()
    {
        hasAimOffset = true;
        Renderer[] rs = GetComponentsInChildren<Renderer>(true);
        if (rs.Length == 0) { aimOffset = Vector3.zero; return; }
        Bounds b = rs[0].bounds;
        for (int i = 1; i < rs.Length; i++) b.Encapsulate(rs[i].bounds);
        aimOffset = transform.InverseTransformPoint(b.center);
    }
}
