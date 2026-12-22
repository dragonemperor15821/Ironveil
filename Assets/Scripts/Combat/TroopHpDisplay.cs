using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Fix 5 (2026-12-18): WHICH troops show their HP percentage. A troop is listed from the moment its HP changes - damage in
/// combat and crane healing alike, both reported by UnitHealth itself, so there is one path for every troop category - and
/// stays listed for <see cref="LingerSeconds"/> after the last change. FlakHpIndicators draws the listed troops with the
/// Flaks' own labels (same canvas, pool, font and colours); the green + (RepairHealingIndicators) is untouched.
///
/// Nothing is stored about the HP: the label reads <see cref="UnitHealth.HealthPercent"/> when it is drawn. A dead, removed
/// or deactivated troop is dropped before the next draw. Troops whose HP does not change cost nothing: there is no scan over
/// the army, only over this list.
/// </summary>
public static class TroopHpDisplay
{
    /// <summary>How long the percentage stays after the last HP change (as long as the combat reveal lingers).</summary>
    public const float LingerSeconds = 5f;

    /// <summary>One listed troop and its model's size, measured once.</summary>
    public sealed class Entry
    {
        public UnitHealth health;
        internal bool listed;
        internal float remaining;
        private bool measured;
        private float topOffset;
        private float size;

        /// <summary>Larger horizontal extent or height of the model (world units).</summary>
        public float Size { get { Measure(); return size; } }

        /// <summary>Point the label sits on: the top of the model, or just above the green + while that is shown.</summary>
        public Vector3 LabelPoint
        {
            get
            {
                Measure();
                Vector3 p = health.Unit != null && health.Unit.Flight != null ? health.Unit.BodyPoint : health.transform.position;
                RepairHealingIndicator plus = RepairHealingIndicators.Get(health);
                float y = p.y + topOffset;
                if (plus != null) y = Mathf.Max(y, plus.transform.position.y + PlusHalfHeight * plus.GlyphHeight);
                return new Vector3(p.x, y, p.z);
            }
        }

        private void Measure()
        {
            if (measured) return;
            measured = true;
            float baseY = health.Unit != null && health.Unit.Flight != null ? health.Unit.BodyPoint.y : health.transform.position.y, top = baseY;
            foreach (Renderer r in health.GetComponentsInChildren<Renderer>())
            {
                if (!(r is MeshRenderer) && !(r is SkinnedMeshRenderer)) continue; // particles and lines are not the model
                Bounds b = r.bounds;
                top = Mathf.Max(top, b.max.y);
                size = Mathf.Max(size, Mathf.Max(b.size.y, Mathf.Max(b.size.x, b.size.z)));
            }

            topOffset = top - baseY;
        }
    }

    /// <summary>Upper arm of the drawn + above its centre, as a share of the glyph's line height.</summary>
    private const float PlusHalfHeight = 0.35f;

    private static readonly List<Entry> entries = new List<Entry>(64);

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetForPlaySession() => Clear();

    /// <summary>Troops listed now (call <see cref="Tick"/> or <see cref="Prune"/> first to drop the dead ones).</summary>
    public static IReadOnlyList<Entry> Entries => entries;

    public static void Clear()
    {
        for (int i = 0; i < entries.Count; i++) entries[i].listed = false;
        entries.Clear();
    }

    /// <summary>UnitHealth: this troop's HP just changed (damage or repair). Allocates only the first time for a troop.</summary>
    internal static void NotifyChanged(UnitHealth health, ref Entry entry)
    {
        if (!health.IsAlive) return; // destroyed by this hit: nothing to show
        if (entry == null) entry = new Entry { health = health };
        entry.remaining = LingerSeconds;
        if (entry.listed) return;
        entry.listed = true;
        entries.Add(entry);
        FlakHpIndicators.EnsureRunning();
    }

    /// <summary>Ages the list and drops expired, dead and removed troops (FlakHpIndicators, once per frame).</summary>
    public static void Tick(float deltaSeconds)
    {
        for (int i = entries.Count - 1; i >= 0; i--)
        {
            Entry e = entries[i];
            e.remaining -= deltaSeconds;
            if (e.remaining > 0f && IsPresent(e.health)) continue;
            e.listed = false;
            entries[i] = entries[entries.Count - 1];
            entries.RemoveAt(entries.Count - 1);
        }
    }

    /// <summary>Drops dead and removed troops without ageing the rest.</summary>
    public static void Prune() => Tick(0f);

    private static bool IsPresent(UnitHealth h) => h != null && h.IsAlive && h.gameObject.activeInHierarchy;

    /// <summary>
    /// True when this troop's HP may be shown: present and alive, and the player's own or standing in friendly vision (an
    /// enemy troop in the fog never gives itself away). Pure of the camera.
    /// </summary>
    public static bool MayShow(UnitHealth h) =>
        IsPresent(h) && (h.OwnerId == BaseController.PlayerOwnerId ||
                         (FogOfWar.IsVisible(h.Position) && StealthDetection.CanTarget(BaseController.PlayerOwnerId, h.Unit)));
}
