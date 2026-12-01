using System;
using Ironveil.Economy;

/// <summary>
/// Row 2 Box 9 - Half-Time Builds: the approved price table (the single source). The price is read from the CURRENT
/// remaining time at the moment of purchase:
///   remaining &lt;= 10 min          2 Gold
///   10 min &lt; remaining &lt;= 30     4 Gold
///   30 min &lt; remaining &lt;= 60     6 Gold
///   remaining &gt; 60 min           8 Gold
/// A purchase halves the current remaining time (not the original duration).
/// </summary>
public static class HalfTimeBuildRules
{
    public const double TenMinutes = 600.0;
    public const double ThirtyMinutes = 1800.0;
    public const double SixtyMinutes = 3600.0;

    /// <summary>Gold price for <paramref name="remainingSeconds"/> left; 0 when nothing is left (not purchasable).</summary>
    public static long GoldCost(double remainingSeconds)
    {
        if (!(remainingSeconds > 0.0)) return 0;
        if (remainingSeconds <= TenMinutes) return 2;
        if (remainingSeconds <= ThirtyMinutes) return 4;
        if (remainingSeconds <= SixtyMinutes) return 6;
        return 8;
    }

    /// <summary>The remaining time after one purchase.</summary>
    public static double HalvedRemaining(double remainingSeconds) => remainingSeconds > 0.0 ? remainingSeconds * 0.5 : 0.0;
}

/// <summary>What a Half-Time Build acts on. Extensible: troop construction will add its own kind.</summary>
public enum ConstructionItemKind
{
    None = 0,
    Flak = 1,
}

/// <summary>Outcome of HalfTimeBuilds.Evaluate / TryAccelerate.</summary>
public enum HalfTimeBuildResult
{
    Available = 0,
    /// <summary>TryAccelerate: the price was paid and the remaining time halved.</summary>
    Accelerated,
    InvalidBase,
    NotOwned,
    BaseDestroyed,
    /// <summary>Nothing is under construction on this base (an empty or paused queue with no unit building).</summary>
    NothingUnderConstruction,
    NoResourceSystem,
    InsufficientGold,
    SpendFailed,
    /// <summary>The timer could not be changed after payment; the Gold was refunded.</summary>
    AccelerateFailed,
}

/// <summary>What one Half-Time Build on one base would do right now (read-only).</summary>
public struct HalfTimeBuildQuote
{
    public HalfTimeBuildResult status;
    public ConstructionItemKind kind;
    /// <summary>"Flak #5" style label of the item under construction.</summary>
    public string itemLabel;
    public double remainingSeconds;
    public double newRemainingSeconds;
    public long goldCost;
    public long goldBalance;
    /// <summary>Orders waiting behind the item (not accelerated).</summary>
    public int waitingOrders;

    public bool CanBuy => status == HalfTimeBuildResult.Available;
}

/// <summary>
/// Row 2 Box 9 - Half-Time Builds: spends Gold to halve the remaining time of the item currently under construction on
/// a base. Today that is the Flak at the head of the base's Flak construction queue (BaseFlakConstruction), which also
/// carries the unit the Box 10 production queue is building; troop construction can add its own target kind later
/// (<see cref="ConstructionItemKind"/>). Only the unit actually building is accelerated; orders waiting behind it keep
/// their full time.
///
/// Transaction: validate (base, ownership, fallen base, an item with time left, Gold for the price at the CURRENT
/// remaining time) -> spend once -> halve the timer (BaseFlakConstruction.TryHalveCurrentRemaining); a failure after
/// payment refunds the Gold. Every purchase re-reads the remaining time, so repeated purchases always price and halve
/// from the updated timer and can never produce a negative or reset timer. Works whether the game or the Box 10 queue is
/// paused: the timer is changed directly and simply resumes from the new value.
/// </summary>
public static class HalfTimeBuilds
{
    public static HalfTimeBuildQuote Evaluate(BaseController controller) => Evaluate(controller, ResourceManager.Instance);

    public static HalfTimeBuildQuote Evaluate(BaseController controller, ResourceManager resources)
    {
        var q = new HalfTimeBuildQuote();
        if (resources != null && resources.IsInitialized) resources.TryGetBalance(ResourceType.Gold, out q.goldBalance);

        BaseFlakConstruction construction = controller != null ? BaseConstruction.GetConstructionQueue(controller) : null;
        BaseFlakConstruction.Order head = construction != null ? construction.Current : null;
        if (head != null && head.RemainingSeconds > 0.0)
        {
            q.kind = ConstructionItemKind.Flak;
            q.itemLabel = "Flak #" + head.FlakNumber;
            q.remainingSeconds = head.RemainingSeconds;
            q.newRemainingSeconds = HalfTimeBuildRules.HalvedRemaining(q.remainingSeconds);
            q.goldCost = HalfTimeBuildRules.GoldCost(q.remainingSeconds);
            q.waitingOrders = construction.Count - 1;
        }

        if (controller == null) { q.status = HalfTimeBuildResult.InvalidBase; return q; }
        if (!controller.IsPlayerOwned) { q.status = HalfTimeBuildResult.NotOwned; return q; }
        BaseFlakDefence defence = BaseConstruction.GetDefence(controller);
        if (defence != null && defence.ConstructedCount <= 0) { q.status = HalfTimeBuildResult.BaseDestroyed; return q; }
        if (q.kind == ConstructionItemKind.None) { q.status = HalfTimeBuildResult.NothingUnderConstruction; return q; }
        if (resources == null || !resources.IsInitialized || !resources.IsConfigured(ResourceType.Gold)) { q.status = HalfTimeBuildResult.NoResourceSystem; return q; }
        q.status = resources.CanSpend(ResourceType.Gold, q.goldCost) ? HalfTimeBuildResult.Available : HalfTimeBuildResult.InsufficientGold;
        return q;
    }

    public static HalfTimeBuildResult TryAccelerate(BaseController controller) => TryAccelerate(controller, ResourceManager.Instance);

    public static HalfTimeBuildResult TryAccelerate(BaseController controller, ResourceManager resources)
    {
        HalfTimeBuildQuote q = Evaluate(controller, resources);
        if (q.status != HalfTimeBuildResult.Available) return q.status;

        if (!resources.TrySpend(ResourceType.Gold, q.goldCost, out _)) return HalfTimeBuildResult.SpendFailed;
        bool ok;
        try
        {
            BaseFlakConstruction construction = BaseConstruction.GetConstructionQueue(controller);
            ok = construction != null && construction.TryHalveCurrentRemaining(out _, out _);
        }
        catch (Exception e)
        {
            UnityEngine.Debug.LogException(e);
            ok = false;
        }

        if (ok) return HalfTimeBuildResult.Accelerated;
        ResourceBoostPurchase.RefundGold(resources, q.goldCost);
        return HalfTimeBuildResult.AccelerateFailed;
    }

    /// <summary>"40m 00s" / "1h 05m" / "45s" (pure).</summary>
    public static string FormatDuration(double seconds)
    {
        if (!(seconds > 0.0)) return "0s";
        long s = (long)Math.Ceiling(seconds - 1e-9);
        long h = s / 3600, m = s % 3600 / 60, sec = s % 60;
        if (h > 0) return $"{h}h {m:00}m {sec:00}s";
        if (m > 0) return $"{m}m {sec:00}s";
        return $"{sec}s";
    }
}
