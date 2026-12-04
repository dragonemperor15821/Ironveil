namespace Ironveil.Economy
{
    /// <summary>
    /// Cancellation refunds (2026-12-03): credits a refund ABOVE storage capacity (approved exception: 950,000 + 100,000
    /// = 1,050,000) and keeps the Military / Economy "used" amount right: those points go back through
    /// <see cref="ResourceLedger.TryRelease"/> and the forfeited share is written off (<see cref="ResourceLedger.WriteOff"/>).
    /// </summary>
    public static class ResourceRefunds
    {
        /// <summary>Credits <paramref name="amount"/> of <paramref name="resource"/>, above capacity. False when refused.</summary>
        public static bool CreditAboveCapacity(ResourceManager resources, ResourceType resource, long amount)
        {
            if (amount <= 0) return true;
            if (resources == null || resources.Ledger == null) return false;
            if (ResourceLedger.TracksUsage(resource))
            {
                long released = resources.Ledger.TryRelease(resource, amount);
                long rest = amount - released; // only when less was recorded as used (e.g. spent before a ledger reset)
                return rest <= 0 || resources.Ledger.TryAddAboveCapacity(resource, rest, out _);
            }

            return resources.Ledger.TryAddAboveCapacity(resource, amount, out _);
        }

        /// <summary>The forfeited share of a cancellation: dropped from Military / Economy usage; nothing for other resources.</summary>
        public static void WriteOff(ResourceManager resources, ResourceType resource, long amount)
        {
            if (amount > 0 && resources != null && resources.Ledger != null && ResourceLedger.TracksUsage(resource))
                resources.Ledger.WriteOff(resource, amount);
        }

        /// <summary>Military / Economy used, or 0 (no ledger, other resource).</summary>
        public static long Used(ResourceManager resources, ResourceType resource) =>
            resources != null && resources.Ledger != null ? resources.Ledger.GetUsed(resource) : 0;
    }
}
