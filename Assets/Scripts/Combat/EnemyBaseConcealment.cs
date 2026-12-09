using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Combat Phase 1 (2026-12-09): how an ENEMY base looks to the player.
///
/// CONCEALED (outside player vision, the default): the base appears as its existing empty base model, darkened
/// (CombatTint on the foundation / base-model renderers, hangars of the same generated root included). Its Flaks,
/// buildings and other infrastructure (everything under a BuildingInstance, plus any later infrastructure that is not
/// the base model) are not rendered at all: Renderer.forceRenderingOff, so no mesh, shadow or outline gives a position
/// away, while the objects stay active and fully functional (HP, targeting, damage, bounds used by hover picking).
///
/// REVEALED: everything is drawn as authored (wrecks keep their own wreck tint).
///
/// Vision seam for the later Sight Tower / Jammer phase (not implemented here): a source calls
/// <see cref="SetRevealed"/>(source, true) while it sees the base, and a Jammer calls <see cref="SetJammed"/>; the base
/// is visible while at least one reveal source exists and no jammer does. <see cref="DebugRevealAll"/> is a developer
/// override (Tools/IRONVEIL/Combat menu). No vision source exists yet, so every enemy base is concealed in play.
///
/// The player's own bases never get this component. Building changes (a construction or an upgrade swap on an enemy
/// base) are followed through BuildingSlot.OccupancyVersion, checked in LateUpdate (one integer compare per base).
/// </summary>
[DisallowMultipleComponent]
public sealed class EnemyBaseConcealment : MonoBehaviour
{
    /// <summary>Colour factor of the darkened base model while concealed.</summary>
    public const float ConcealedDarkness = 0.32f;

    private static bool debugRevealAll;
    private static readonly List<EnemyBaseConcealment> all = new List<EnemyBaseConcealment>(400);

    private readonly HashSet<object> revealers = new HashSet<object>();
    private readonly HashSet<object> jammers = new HashSet<object>();
    private readonly List<Renderer> baseModel = new List<Renderer>(32);
    private readonly List<Renderer> hidden = new List<Renderer>(32);
    private BaseController controller;
    private bool applied;
    private bool appliedConcealed;
    private int appliedVersion = -1;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetForPlaySession()
    {
        debugRevealAll = false;
        all.Clear();
    }

    /// <summary>Developer override: show every enemy base as revealed.</summary>
    public static bool DebugRevealAll
    {
        get => debugRevealAll;
        set
        {
            if (debugRevealAll == value) return;
            debugRevealAll = value;
            all.RemoveAll(c => c == null);
            foreach (EnemyBaseConcealment c in all) c.Apply(true);
        }
    }

    /// <summary>The concealment of an enemy base (added on first use; never for the player's bases).</summary>
    public static EnemyBaseConcealment For(BaseController controller)
    {
        if (controller == null || controller.IsPlayerOwned || controller.IsHomeBase) return null;
        EnemyBaseConcealment c = controller.GetComponent<EnemyBaseConcealment>();
        if (c == null) c = controller.gameObject.AddComponent<EnemyBaseConcealment>();
        c.controller = controller;
        all.RemoveAll(x => x == null);
        if (!all.Contains(c)) all.Add(c);
        c.Apply(true);
        return c;
    }

    public BaseController Controller => controller;
    public bool IsJammed => jammers.Count > 0;
    /// <summary>True while the player can see the base's real contents.</summary>
    public bool IsVisibleToPlayer => debugRevealAll || (revealers.Count > 0 && jammers.Count == 0) || (controller != null && controller.IsPlayerOwned);
    public bool IsConcealed => !IsVisibleToPlayer;
    /// <summary>Renderers currently hidden (buildings / infrastructure) and darkened (base model).</summary>
    public IReadOnlyList<Renderer> HiddenRenderers => hidden;
    public IReadOnlyList<Renderer> BaseModelRenderers => baseModel;

    /// <summary>Vision seam: <paramref name="source"/> (e.g. a Sight Tower) starts / stops seeing this base.</summary>
    public void SetRevealed(object source, bool revealed)
    {
        if (source == null) return;
        bool changed = revealed ? revealers.Add(source) : revealers.Remove(source);
        if (changed) Apply(false);
    }

    /// <summary>Vision seam: <paramref name="jammer"/> starts / stops protecting this base from being revealed.</summary>
    public void SetJammed(object jammer, bool jammed)
    {
        if (jammer == null) return;
        bool changed = jammed ? jammers.Add(jammer) : jammers.Remove(jammer);
        if (changed) Apply(false);
    }

    private void Awake()
    {
        if (controller == null) controller = GetComponent<BaseController>();
    }

    private void OnEnable()
    {
        all.RemoveAll(x => x == null);
        if (!all.Contains(this)) all.Add(this);
    }

    private void OnDisable() => all.Remove(this);

    private void OnDestroy() => Restore();

    private void LateUpdate()
    {
        // Buildings changed, or the base changed hands (a captured base is the player's: always visible).
        if (appliedVersion != BuildingSlot.OccupancyVersion || IsConcealed != appliedConcealed) Apply(false);
    }

    /// <summary>Re-applies the look (renderer sets are re-collected when buildings changed or when forced).</summary>
    public void Apply(bool force)
    {
        if (controller == null) controller = GetComponent<BaseController>();
        bool concealed = IsConcealed;
        bool layoutChanged = appliedVersion != BuildingSlot.OccupancyVersion;
        if (!force && applied && !layoutChanged && concealed == appliedConcealed) return;
        if (force || layoutChanged)
        {
            Restore();
            Collect();
        }

        appliedVersion = BuildingSlot.OccupancyVersion;
        foreach (Renderer r in hidden) if (r != null) r.forceRenderingOff = concealed;
        foreach (Renderer r in baseModel)
        {
            if (r == null) continue;
            if (concealed) CombatTint.Darken(r, ConcealedDarkness);
            else CombatTint.Clear(r);
        }

        applied = true;
        appliedConcealed = concealed;
    }

    /// <summary>Base model = renderers of the generated root that are not part of a building / infrastructure object.</summary>
    private void Collect()
    {
        baseModel.Clear();
        hidden.Clear();
        Transform root = GeneratedRoot(controller != null ? controller.transform : transform);
        foreach (Renderer r in root.GetComponentsInChildren<Renderer>(true))
        {
            if (IsInfrastructure(r.transform, root)) hidden.Add(r);
            else if (HasAnyMaterial(r)) baseModel.Add(r); // material-less helpers (the Reserved Footprint marker) draw nothing
        }
    }

    private static bool HasAnyMaterial(Renderer r)
    {
        foreach (Material m in r.sharedMaterials) if (m != null) return true;
        return false;
    }

    /// <summary>True for anything placed on the base (a BuildingInstance: Flaks, buildings, wall installations), not the base model itself.</summary>
    public static bool IsInfrastructure(Transform t, Transform root)
    {
        for (Transform c = t; c != null && c != root.parent; c = c.parent)
        {
            if (c.GetComponent<BuildingInstance>() != null) return true;
        }

        return false;
    }

    private void Restore()
    {
        foreach (Renderer r in hidden) if (r != null) r.forceRenderingOff = false;
        foreach (Renderer r in baseModel) if (r != null) CombatTint.Clear(r);
        applied = false;
    }

    /// <summary>The GeneratedBase_* root that holds the base (and a Naval/Rail hangar), else the base itself.</summary>
    public static Transform GeneratedRoot(Transform baseTransform)
    {
        for (Transform t = baseTransform; t != null; t = t.parent)
            if (t.name.StartsWith(BaseConstructionBootstrap.GeneratedBasePrefix, System.StringComparison.Ordinal)) return t;
        return baseTransform;
    }
}
