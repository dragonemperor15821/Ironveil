using System;
using System.Collections.Generic;

namespace Ironveil.Economy
{
    /// <summary>
    /// Row 2 Box 8 (Resource Boosting): the approved boost rules. The single source of these values; prices live in
    /// ProductionAccelerationPricing (the Resource Optimiser integration).
    ///
    ///   Effect      2x production of ONE resource (each replenishment tick adds twice its amount)
    ///   Duration    whole hours, at most 15 hours remaining; an active boost can be extended up to that maximum
    ///   Storage     while boosted, the resource's storage limit is raised to its boosted capacity (approved:
    ///               "boost raises storage"); when the boost ends the normal limit returns, any balance above it is
    ///               kept and passive production pauses until spending brings the balance below it
    ///                 Concrete 1,500,000,000   Iron / Aluminium / Fuel 600,000,000
    ///   Start       refused while the resource is already at (or above) its boosted capacity
    /// </summary>
    public static class ResourceBoostRules
    {
        public const int MaxHours = 15;
        public const int ProductionMultiplier = 2;
        public static readonly TimeSpan MaxDuration = TimeSpan.FromHours(MaxHours);

        /// <summary>The boostable resources, in menu order.</summary>
        public static readonly IReadOnlyList<ResourceType> Resources = new[]
        {
            ResourceType.Concrete, ResourceType.Iron, ResourceType.Aluminium, ResourceType.Fuel,
        };

        public static bool IsBoostable(ResourceType resource) =>
            resource == ResourceType.Concrete || resource == ResourceType.Iron || resource == ResourceType.Aluminium || resource == ResourceType.Fuel;

        /// <summary>Storage limit of a boosted resource (0 for a resource that cannot be boosted).</summary>
        public static long BoostedCapacity(ResourceType resource)
        {
            switch (resource)
            {
                case ResourceType.Concrete: return 1_500_000_000;
                case ResourceType.Iron:
                case ResourceType.Aluminium:
                case ResourceType.Fuel: return 600_000_000;
                default: return 0;
            }
        }

        /// <summary>Whole hours that can still be bought with <paramref name="remaining"/> boost time left (0..15).</summary>
        public static int PurchasableHours(TimeSpan remaining)
        {
            if (remaining < TimeSpan.Zero) remaining = TimeSpan.Zero;
            if (remaining >= MaxDuration) return 0;
            return (int)((MaxDuration.Ticks - remaining.Ticks) / TimeSpan.TicksPerHour);
        }
    }

    /// <summary>Why a boost could not be applied (ResourceManager.EvaluateBoost / TryApplyBoost).</summary>
    public enum ResourceBoostStatus
    {
        Ok = 0,
        NotBoostable,
        NotConfigured,
        InvalidHours,
        /// <summary>The requested hours would take the remaining time above 15 hours.</summary>
        ExceedsMaximumDuration,
        /// <summary>The resource is already at (or above) its boosted storage capacity.</summary>
        AtBoostedCapacity,
    }

    /// <summary>Saveable state of one boost (for the future save system; nothing is persisted today).</summary>
    [Serializable]
    public struct ResourceBoostSnapshot
    {
        public ResourceType resource;
        /// <summary>Remaining boost time in gameplay ticks (TimeSpan ticks).</summary>
        public long remainingTicks;
    }

    /// <summary>
    /// Row 2 Box 8: the RUNTIME boost state of the player's resources (remaining boost time per resource, plus the normal
    /// storage limit the boost temporarily raises). Owned by the session's ResourceManager (DontDestroyOnLoad), so scene
    /// switches never reset it; a restart does, like the resources themselves. Time is the ledger's gameplay time:
    /// ResourceManager.Tick advances it, splitting the elapsed time at every expiry so production is doubled exactly
    /// until the boost ends. No persistence (approved): <see cref="Snapshot"/> / <see cref="Restore"/> are the seam for
    /// the future save system.
    /// </summary>
    public sealed class ResourceBoosts
    {
        private readonly long[] remainingTicks = new long[ResourceTypeRules.Count];
        private readonly long[] normalCapacity = new long[ResourceTypeRules.Count];
        private readonly bool[] hasNormalCapacity = new bool[ResourceTypeRules.Count];

        public bool IsActive(ResourceType resource) => ResourceTypeRules.IsDefined(resource) && remainingTicks[(int)resource] > 0;

        public TimeSpan Remaining(ResourceType resource) =>
            ResourceTypeRules.IsDefined(resource) ? TimeSpan.FromTicks(remainingTicks[(int)resource]) : TimeSpan.Zero;

        /// <summary>Whole hours that can still be bought for the resource (0 at the 15-hour maximum or for a non-boostable resource).</summary>
        public int PurchasableHours(ResourceType resource) =>
            ResourceBoostRules.IsBoostable(resource) ? ResourceBoostRules.PurchasableHours(Remaining(resource)) : 0;

        public int ActiveCount
        {
            get
            {
                int n = 0;
                foreach (ResourceType r in ResourceBoostRules.Resources) if (IsActive(r)) n++;
                return n;
            }
        }

        /// <summary>The storage limit the storage system set for the resource (without any boost).</summary>
        public bool TryGetNormalCapacity(ResourceType resource, out long capacity)
        {
            bool known = ResourceTypeRules.IsDefined(resource) && hasNormalCapacity[(int)resource];
            capacity = known ? normalCapacity[(int)resource] : 0;
            return known;
        }

        internal void SetNormalCapacity(ResourceType resource, long capacity)
        {
            normalCapacity[(int)resource] = capacity;
            hasNormalCapacity[(int)resource] = true;
        }

        internal void AddHours(ResourceType resource, int hours)
        {
            long added = hours * TimeSpan.TicksPerHour;
            long next = Math.Min(remainingTicks[(int)resource] + added, ResourceBoostRules.MaxDuration.Ticks);
            remainingTicks[(int)resource] = next;
        }

        /// <summary>Ticks until the earliest active boost ends, or long.MaxValue when none is active.</summary>
        internal long NextExpiryTicks()
        {
            long next = long.MaxValue;
            foreach (ResourceType r in ResourceBoostRules.Resources)
            {
                long t = remainingTicks[(int)r];
                if (t > 0 && t < next) next = t;
            }

            return next;
        }

        /// <summary>Counts every active boost down by <paramref name="ticks"/>; the ones that reach zero are added to <paramref name="expired"/>.</summary>
        internal void Advance(long ticks, List<ResourceType> expired)
        {
            if (ticks <= 0) return;
            foreach (ResourceType r in ResourceBoostRules.Resources)
            {
                int i = (int)r;
                if (remainingTicks[i] <= 0) continue;
                remainingTicks[i] = Math.Max(0, remainingTicks[i] - ticks);
                if (remainingTicks[i] == 0) expired?.Add(r);
            }
        }

        /// <summary>Every active boost, for a future save system.</summary>
        public List<ResourceBoostSnapshot> Snapshot()
        {
            var list = new List<ResourceBoostSnapshot>(4);
            foreach (ResourceType r in ResourceBoostRules.Resources)
                if (IsActive(r)) list.Add(new ResourceBoostSnapshot { resource = r, remainingTicks = remainingTicks[(int)r] });
            return list;
        }

        /// <summary>
        /// Replaces the remaining times from a snapshot (clamped to 0..15 hours). The caller (ResourceManager.RestoreBoosts)
        /// re-applies the multipliers and storage limits.
        /// </summary>
        internal void Restore(IEnumerable<ResourceBoostSnapshot> snapshot)
        {
            Array.Clear(remainingTicks, 0, remainingTicks.Length);
            if (snapshot == null) return;
            foreach (ResourceBoostSnapshot s in snapshot)
            {
                if (!ResourceBoostRules.IsBoostable(s.resource)) continue;
                remainingTicks[(int)s.resource] = Math.Max(0, Math.Min(s.remainingTicks, ResourceBoostRules.MaxDuration.Ticks));
            }
        }
    }

    /// <summary>
    /// A runtime cooldown counted in the ledger's gameplay time (Row 2 Box 10's global 3-day cooldown). Owned by the
    /// session's ResourceManager, so it survives scene switches and resets on restart (no persistence, approved).
    /// </summary>
    public sealed class RuntimeCooldown
    {
        private long remainingTicks;

        public bool IsActive => remainingTicks > 0;
        public TimeSpan Remaining => TimeSpan.FromTicks(remainingTicks);
        /// <summary>Remaining ticks, for a future save system.</summary>
        public long RemainingTicks => remainingTicks;

        public void Start(TimeSpan duration) => remainingTicks = Math.Max(0, duration.Ticks);

        public void Advance(long ticks)
        {
            if (ticks > 0 && remainingTicks > 0) remainingTicks = Math.Max(0, remainingTicks - ticks);
        }

        /// <summary>Restores a saved remaining time (future save system).</summary>
        public void Restore(long ticks) => remainingTicks = Math.Max(0, ticks);

        public void Clear() => remainingTicks = 0;
    }
}
