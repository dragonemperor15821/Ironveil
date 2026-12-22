using System;
using System.Collections.Generic;
using UnityEngine;

namespace Ironveil.Economy
{
    /// <summary>
    /// Fuel production from aircraft-capable bases (2026-12-22, approved Suggestion 1): every Air, Air Naval and Air Rail base
    /// the player owns adds <see cref="FuelPerSecondPerBase"/> = 100 Fuel per second to the player's Fuel production. With
    /// the 5-second production tick that is +500 Fuel per tick per base, set as the ledger's Fuel production bonus
    /// (ResourceLedger.TrySetReplenishBonus), so it runs through the existing production cycle:
    ///   - storage is unchanged: production stops at the Fuel limit as before (approved: no storage change);
    ///   - a Fuel boost (Row 2 Box 8, 2x) doubles the whole tick, configured amount and bonus alike;
    ///   - aircraft fuel consumption is unchanged.
    /// The bonus is rebuilt from the scene - never added to - whenever it can change: a base changes owner to or from the
    /// player (capture, loss, debug ownership), a player-owned base is destroyed (New World), or a new ledger is attached.
    /// Each base is counted once (by object, then by base id), so no base adds twice. Runtime only.
    /// </summary>
    public static class AirBaseFuelProduction
    {
        public const long FuelPerSecondPerBase = 100;

        /// <summary>The base types that add Fuel (the aircraft production types; Air Heli stays out).</summary>
        public static readonly TroopBaseType[] EligibleTypes = { TroopBaseType.Air, TroopBaseType.AirNaval, TroopBaseType.AirRail };

        public static bool IsAttached { get; private set; }
        /// <summary>Owned aircraft-capable bases counted by the last recalculation.</summary>
        public static int CountedBases { get; private set; }
        /// <summary>The bonus per production tick applied by the last recalculation.</summary>
        public static long BonusPerTick { get; private set; }
        public static int RecalculationCount { get; private set; }

        private static readonly HashSet<string> SeenIds = new HashSet<string>(StringComparer.Ordinal);
        private static readonly HashSet<BaseController> SeenBases = new HashSet<BaseController>();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetForPlaySession()
        {
            IsAttached = false;
            CountedBases = 0;
            BonusPerTick = 0;
            RecalculationCount = 0;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void AttachForPlaySession() => Attach();

        /// <summary>Subscribes to the recalculation triggers (idempotent). Play sessions attach automatically.</summary>
        public static void Attach()
        {
            Detach();
            BaseController.OwnerChanged += OnOwnerChanged;
            BaseController.BaseDestroyed += OnBaseDestroyed;
            ResourceManager.LedgerAttached += OnLedgerAttached;
            IsAttached = true;
        }

        public static void Detach()
        {
            BaseController.OwnerChanged -= OnOwnerChanged;
            BaseController.BaseDestroyed -= OnBaseDestroyed;
            ResourceManager.LedgerAttached -= OnLedgerAttached;
            IsAttached = false;
        }

        private static void OnOwnerChanged(BaseController b, string from, string to)
        {
            if (from == BaseController.PlayerOwnerId || to == BaseController.PlayerOwnerId) Recalculate();
        }

        private static void OnBaseDestroyed(BaseController b)
        {
            if (b != null && b.IsPlayerOwned) Recalculate(ResourceManager.Instance, b);
        }

        private static void OnLedgerAttached(ResourceManager manager) => Recalculate(manager);

        /// <summary>True for an Air, Air Naval or Air Rail base.</summary>
        public static bool IsEligible(BaseController b) =>
            b != null && TroopBaseTypes.TryGet(b, out TroopBaseType t) && Array.IndexOf(EligibleTypes, t) >= 0;

        /// <summary>Fuel per second added by <paramref name="ownedEligibleBases"/> bases. Pure.</summary>
        public static long FuelPerSecond(int ownedEligibleBases) => Math.Max(0, ownedEligibleBases) * FuelPerSecondPerBase;

        /// <summary>The bonus per production tick of <paramref name="intervalMilliseconds"/> for that many bases. Pure.</summary>
        public static long BonusPerTickFor(int ownedEligibleBases, long intervalMilliseconds) =>
            FuelPerSecond(ownedEligibleBases) * Math.Max(0, intervalMilliseconds) / 1000;

        /// <summary>Owned aircraft-capable bases in the scene, each once (<paramref name="exclude"/>: a base being destroyed).</summary>
        public static int CountOwned(BaseController exclude = null)
        {
            SeenIds.Clear();
            SeenBases.Clear();
            int n = 0;
            foreach (BaseController b in UnityEngine.Object.FindObjectsByType<BaseController>(FindObjectsInactive.Include))
            {
                if (b == null || ReferenceEquals(b, exclude) || !b.IsPlayerOwned || !IsEligible(b)) continue;
                if (!SeenBases.Add(b)) continue;
                if (!string.IsNullOrEmpty(b.BaseId) && !SeenIds.Add(b.BaseId)) continue; // one base, one bonus
                n++;
            }

            SeenIds.Clear();
            SeenBases.Clear();
            return n;
        }

        /// <summary>Rebuilds the Fuel bonus from the scene and sets it on the manager's ledger. False without an initialised manager.</summary>
        public static bool Recalculate(ResourceManager manager = null, BaseController exclude = null)
        {
            if (manager == null) manager = ResourceManager.Instance;
            if (manager == null || !manager.IsInitialized || manager.Ledger == null) return false;
            long interval = (long)Math.Round(HomeBaseResourceProfile.PrimaryReplenishInterval.TotalMilliseconds);
            if (manager.Config != null)
                foreach (ResourceConfigEntry e in manager.Config.Entries)
                    if (e.Resource == ResourceType.Fuel && e.Replenishes) interval = e.ReplenishIntervalMilliseconds;
            int n = CountOwned(exclude);
            long bonus = BonusPerTickFor(n, interval);
            if (!manager.Ledger.TrySetReplenishBonus(ResourceType.Fuel, bonus, out _)) return false;
            CountedBases = n;
            BonusPerTick = bonus;
            RecalculationCount++;
            return true;
        }
    }
}
