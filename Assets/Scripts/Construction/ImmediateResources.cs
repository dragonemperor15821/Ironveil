using System;
using System.Collections.Generic;
using Ironveil.Economy;

/// <summary>
/// Row 2 Box 10 - Immediate Resources: the approved emergency package (the single source of these values).
///   Price       45 Gold
///   Package     Concrete 40,000,000   Iron 40,000,000   Aluminium 40,000,000   Fuel 10,000,000
///   Eligible    only while EVERY one of Concrete, Iron, Aluminium and Fuel is below 10,000,000 (exactly 10M fails)
///   Cooldown    one purchase every 3 days, GLOBAL (the whole feature), counted in gameplay time
///   Storage     approved "grant above capacity": the full package is always added, even past the storage limit; the
///               excess is kept and passive production of that resource pauses until spending brings it below the limit
/// </summary>
public static class ImmediateResourcesRules
{
    public const long GoldPrice = 45;
    public const long EligibilityThreshold = 10_000_000;
    public static readonly TimeSpan Cooldown = TimeSpan.FromDays(3);

    /// <summary>The package, in display order.</summary>
    public static readonly IReadOnlyList<KeyValuePair<ResourceType, long>> Package = new[]
    {
        new KeyValuePair<ResourceType, long>(ResourceType.Concrete, 40_000_000),
        new KeyValuePair<ResourceType, long>(ResourceType.Iron, 40_000_000),
        new KeyValuePair<ResourceType, long>(ResourceType.Aluminium, 40_000_000),
        new KeyValuePair<ResourceType, long>(ResourceType.Fuel, 10_000_000),
    };

    public static long PackageAmount(ResourceType resource)
    {
        foreach (KeyValuePair<ResourceType, long> p in Package) if (p.Key == resource) return p.Value;
        return 0;
    }

    /// <summary>True while the balance is below the threshold (exactly 10,000,000 is NOT eligible).</summary>
    public static bool IsBelowThreshold(long balance) => balance < EligibilityThreshold;
}

/// <summary>Outcome of ImmediateResources.Evaluate / TryPurchase.</summary>
public enum ImmediateResourcesResult
{
    Available = 0,
    /// <summary>TryPurchase: 45 Gold paid, the full package granted, the cooldown started.</summary>
    Purchased,
    InvalidBase,
    NotOwned,
    BaseDestroyed,
    NoResourceSystem,
    /// <summary>The global 3-day cooldown is running.</summary>
    OnCooldown,
    /// <summary>At least one of the four resources is at or above 10,000,000.</summary>
    NotEligible,
    InsufficientGold,
    SpendFailed,
    /// <summary>The package could not be granted after payment; the Gold was refunded and no cooldown started.</summary>
    GrantFailed,
}

/// <summary>What one Immediate Resources purchase would do right now (read-only).</summary>
public struct ImmediateResourcesQuote
{
    public ImmediateResourcesResult status;
    public long goldBalance;
    public TimeSpan cooldownRemaining;
    /// <summary>Resources at or above the 10M threshold (they make the purchase unavailable).</summary>
    public List<ResourceType> overThreshold;

    public bool CanBuy => status == ImmediateResourcesResult.Available;
}

/// <summary>
/// Row 2 Box 10 - Immediate Resources: buys the emergency package. Player-wide (one shared ledger and one global
/// cooldown on ResourceManager, so scene switches never reset it); bought from an owned base's menu like every option.
///
/// Atomic transaction: validate (base, ownership, fallen base, cooldown, all four balances below 10M, the package
/// can be added, 45 Gold) -> spend 45 Gold once -> grant the complete package (ResourceManager.TryGrantAboveCapacity,
/// all or nothing) -> start the 3-day cooldown. If the grant fails the Gold is refunded and no cooldown starts, so
/// Gold is never taken without the package. The cooldown makes a second (double-click) purchase impossible.
/// </summary>
public static class ImmediateResources
{
    public static ImmediateResourcesQuote Evaluate(BaseController controller) => Evaluate(controller, ResourceManager.Instance);

    public static ImmediateResourcesQuote Evaluate(BaseController controller, ResourceManager resources)
    {
        var q = new ImmediateResourcesQuote { overThreshold = new List<ResourceType>(4) };
        bool ready = resources != null && resources.IsInitialized && resources.ImmediateResourcesCooldown != null;
        if (ready)
        {
            resources.TryGetBalance(ResourceType.Gold, out q.goldBalance);
            q.cooldownRemaining = resources.ImmediateResourcesCooldown.Remaining;
            foreach (KeyValuePair<ResourceType, long> p in ImmediateResourcesRules.Package)
                if (resources.TryGetBalance(p.Key, out long balance) && !ImmediateResourcesRules.IsBelowThreshold(balance))
                    q.overThreshold.Add(p.Key);
        }

        if (controller == null) { q.status = ImmediateResourcesResult.InvalidBase; return q; }
        if (!controller.IsPlayerOwned) { q.status = ImmediateResourcesResult.NotOwned; return q; }
        BaseFlakDefence defence = BaseConstruction.GetDefence(controller);
        if (defence != null && defence.ConstructedCount <= 0) { q.status = ImmediateResourcesResult.BaseDestroyed; return q; }
        if (!ready || !resources.IsConfigured(ResourceType.Gold)) { q.status = ImmediateResourcesResult.NoResourceSystem; return q; }
        foreach (KeyValuePair<ResourceType, long> p in ImmediateResourcesRules.Package)
            if (!resources.IsConfigured(p.Key)) { q.status = ImmediateResourcesResult.NoResourceSystem; return q; }
        if (resources.ImmediateResourcesCooldown.IsActive) { q.status = ImmediateResourcesResult.OnCooldown; return q; }
        if (q.overThreshold.Count > 0) { q.status = ImmediateResourcesResult.NotEligible; return q; }
        q.status = resources.CanSpend(ResourceType.Gold, ImmediateResourcesRules.GoldPrice)
            ? ImmediateResourcesResult.Available : ImmediateResourcesResult.InsufficientGold;
        return q;
    }

    public static ImmediateResourcesResult TryPurchase(BaseController controller) => TryPurchase(controller, ResourceManager.Instance);

    public static ImmediateResourcesResult TryPurchase(BaseController controller, ResourceManager resources)
    {
        ImmediateResourcesQuote q = Evaluate(controller, resources);
        if (q.status != ImmediateResourcesResult.Available) return q.status;

        foreach (KeyValuePair<ResourceType, long> p in ImmediateResourcesRules.Package)
            if (resources.Ledger.EvaluateAddAboveCapacity(p.Key, p.Value) != ResourceTransactionResult.Success)
                return ImmediateResourcesResult.GrantFailed; // nothing taken yet

        if (!resources.TrySpend(ResourceType.Gold, ImmediateResourcesRules.GoldPrice, out _)) return ImmediateResourcesResult.SpendFailed;

        bool granted;
        try
        {
            granted = !GrantFaultForTests && resources.TryGrantAboveCapacity(ImmediateResourcesRules.Package, out _);
        }
        catch (Exception e)
        {
            UnityEngine.Debug.LogException(e);
            granted = false;
        }
        finally
        {
            GrantFaultForTests = false;
        }

        if (!granted)
        {
            ResourceBoostPurchase.RefundGold(resources, ImmediateResourcesRules.GoldPrice);
            return ImmediateResourcesResult.GrantFailed;
        }

        resources.ImmediateResourcesCooldown.Start(ImmediateResourcesRules.Cooldown);
        return ImmediateResourcesResult.Purchased;
    }

    /// <summary>Test hook: makes the next grant fail once (the refund path). Off by default.</summary>
    public static bool GrantFaultForTests;

    /// <summary>Compact cooldown for the menu cell: "2d 23h" / "4h 05m" / "12m 30s" (pure).</summary>
    public static string FormatCooldownShort(TimeSpan remaining)
    {
        if (remaining <= TimeSpan.Zero) return "ready";
        long s = (long)Math.Ceiling(remaining.TotalSeconds - 1e-9);
        long d = s / 86400, h = s % 86400 / 3600, m = s % 3600 / 60, sec = s % 60;
        if (d > 0) return $"{d}d {h:00}h";
        if (h > 0) return $"{h}h {m:00}m";
        return $"{m}m {sec:00}s";
    }

    /// <summary>"2d 23h 59m" / "4h 05m" / "12m 30s" (pure).</summary>
    public static string FormatCooldown(TimeSpan remaining)
    {
        if (remaining <= TimeSpan.Zero) return "ready";
        long s = (long)Math.Ceiling(remaining.TotalSeconds - 1e-9);
        long d = s / 86400, h = s % 86400 / 3600, m = s % 3600 / 60, sec = s % 60;
        if (d > 0) return $"{d}d {h:00}h {m:00}m";
        if (h > 0) return $"{h}h {m:00}m";
        return $"{m}m {sec:00}s";
    }
}
