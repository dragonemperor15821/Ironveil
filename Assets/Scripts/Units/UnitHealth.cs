using System;
using UnityEngine;

/// <summary>
/// Hit points of a unit. Armour IS the hit-point pool (user decision 2026-12-03): maximum health = the definition's
/// armour, and every hit subtracts the attacker's full firepower. Implements the existing Repair Crane contract
/// (IRepairableUnit / IRepairIndicatorAnchor), so units are ready for repair sessions.
/// </summary>
[DisallowMultipleComponent]
public sealed class UnitHealth : MonoBehaviour, IRepairableUnit, IRepairIndicatorAnchor
{
    [SerializeField] private float maxHealth = 100f;
    [SerializeField] private float currentHealth = 100f;

    private GroundUnit unit;
    private TroopHpDisplay.Entry hpDisplay;

    /// <summary>Raised after damage was applied: (health, amount applied, attacker or null).</summary>
    public event Action<UnitHealth, float, GroundUnit> Damaged;
    /// <summary>Raised once when health reaches zero: (health, killer or null).</summary>
    public event Action<UnitHealth, GroundUnit> Died;

    public float MaxHealth => maxHealth;
    public float CurrentHealth => currentHealth;
    public GroundUnit Unit => unit;

    // Repair Cranes find units through this registry (automatic healing in a crane zone). Configure registers too, so a
    // unit is known even where OnEnable does not run (edit-mode tools); destroyed units are pruned by the scan.
    private void OnEnable() => RepairCraneService.Register(this);

    private void OnDisable() => RepairCraneService.Unregister(this);

    public void Configure(GroundUnit owner, float maximum)
    {
        unit = owner;
        maxHealth = Mathf.Max(1f, maximum);
        currentHealth = maxHealth;
        if (isActiveAndEnabled || !Application.isPlaying) RepairCraneService.Register(this);
    }

    /// <summary>Applies damage; returns the amount actually removed (0 when already dead).</summary>
    public float TakeDamage(float amount, GroundUnit attacker)
    {
        if (!(amount > 0f) || currentHealth <= 0f) return 0f;
        float applied = Mathf.Min(amount, currentHealth);
        currentHealth -= applied;
        TroopHpDisplay.NotifyChanged(this, ref hpDisplay);
        Damaged?.Invoke(this, applied, attacker);
        if (currentHealth <= 0f)
        {
            currentHealth = 0f;
            Died?.Invoke(this, attacker);
        }

        return applied;
    }

    // ------------------------------------------------------------------ IRepairableUnit / IRepairIndicatorAnchor

    public string OwnerId => unit != null ? unit.OwnerId : string.Empty;
    public RepairUnitCategory Category => unit != null && unit.Definition != null ? unit.Definition.repairCategory : RepairUnitCategory.GroundTroop;
    public bool IsAlive => currentHealth > 0f && this != null;
    public float HealthFraction => maxHealth > 0f ? currentHealth / maxHealth : 0f;
    /// <summary>Current / maximum HP as the displayed whole percentage, by the Flaks' rule (<see cref="FlakHealth.PercentOf"/>).</summary>
    public int HealthPercent => FlakHealth.PercentOf(currentHealth, maxHealth);
    public Vector3 Position => transform.position;
    public Transform IndicatorAnchor => this == null ? null : unit != null && unit.Flight != null ? unit.Flight.Body : transform;

    /// <summary>This troop's HP-label record (model size, label point), created on first use; does not list it for display.</summary>
    internal TroopHpDisplay.Entry DisplayEntry => hpDisplay ?? (hpDisplay = new TroopHpDisplay.Entry { health = this });

    public void Repair(float fractionOfMaxHealth)
    {
        if (!(fractionOfMaxHealth > 0f) || currentHealth <= 0f) return;
        if (currentHealth >= maxHealth) return;
        currentHealth = Mathf.Min(maxHealth, currentHealth + fractionOfMaxHealth * maxHealth);
        TroopHpDisplay.NotifyChanged(this, ref hpDisplay);
    }
}
