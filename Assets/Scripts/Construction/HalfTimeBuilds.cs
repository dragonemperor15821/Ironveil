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

/// <summary>What a Half-Time Build acts on. Values are serialized; append only.</summary>
public enum ConstructionItemKind
{
    None = 0,
    Flak = 1,
    /// <summary>The troop in production at the head of a base's troop queue (BaseUnitProduction).</summary>
    Troop = 2,
    /// <summary>The aircraft in production at the head of a base's aircraft line (BaseAircraftProduction).</summary>
    Aircraft = 3,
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

    /// <summary>
    /// An aircraft in production at the same time as the Flak or troop above (the aircraft line runs beside the ground
    /// queue): the same purchase halves it too. Null when there is none, or when the aircraft itself is the item above.
    /// </summary>
    public string alsoLabel;
    public double alsoRemainingSeconds;
    public double alsoNewRemainingSeconds;

    public bool CanBuy => status == HalfTimeBuildResult.Available;
}

/// <summary>
/// Row 2 Box 9 - Half-Time Builds: spends Gold to halve the remaining time of the item currently under construction on
/// a base. Today that is the Flak at the head of the base's Flak construction queue (BaseFlakConstruction), which also
/// carries the unit the Box 10 production queue is building. Troops in production (Row 3) use EvaluateTroop /
/// TryAccelerateTroop: the same prices and halving, on the base's troop queue (<see cref="ConstructionItemKind.Troop"/>). Only the unit actually building is accelerated; orders waiting behind it keep
/// their full time.
///
/// AIRCRAFT (2026-12-23): a base's aircraft line (BaseAircraftProduction) runs beside its ground queue, so two items can be
/// in production at once. One Half-Time Build covers the BASE: it halves both, once each, for one price - the table price
/// of the longer remaining time.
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

    /// <summary>
    /// UNIVERSAL (2026-12-03): the item in production on the base, whichever it is - the Flak under construction or,
    /// when no Flak is building, the troop in production (the universal queue runs one item at a time). Same price
    /// table and halving for both. The aircraft in production is included beside it, or is the item when nothing else is.
    /// </summary>
    public static HalfTimeBuildQuote Evaluate(BaseController controller, ResourceManager resources)
    {
        HalfTimeBuildQuote ground = EvaluateGround(controller, resources);
        HalfTimeBuildQuote aircraft = EvaluateAircraft(controller, resources);
        if (aircraft.kind == ConstructionItemKind.None) return ground;
        if (ground.kind == ConstructionItemKind.None) return aircraft;

        ground.alsoLabel = aircraft.itemLabel;
        ground.alsoRemainingSeconds = aircraft.remainingSeconds;
        ground.alsoNewRemainingSeconds = aircraft.newRemainingSeconds;
        ground.waitingOrders += aircraft.waitingOrders;
        if (aircraft.goldCost > ground.goldCost)
        {
            ground.goldCost = aircraft.goldCost;
            if (ground.status == HalfTimeBuildResult.Available) ground.status = aircraft.status; // the higher price decides
        }

        return ground;
    }

    private static HalfTimeBuildQuote EvaluateGround(BaseController controller, ResourceManager resources)
    {
        HalfTimeBuildQuote flak = EvaluateFlak(controller, resources);
        if (flak.kind != ConstructionItemKind.None) return flak;
        HalfTimeBuildQuote troop = EvaluateTroop(controller, resources);
        return troop.kind != ConstructionItemKind.None ? troop : flak;
    }

    /// <summary>The aircraft in production only (read-only): the same prices, halving and refusals as for a troop.</summary>
    public static HalfTimeBuildQuote EvaluateAircraft(BaseController controller, ResourceManager resources)
    {
        var q = new HalfTimeBuildQuote();
        if (resources != null && resources.IsInitialized) resources.TryGetBalance(ResourceType.Gold, out q.goldBalance);

        BaseAircraftProduction line = BaseAircraftProduction.Of(controller);
        BaseAircraftProduction.Order head = line != null ? line.Current : null;
        if (head != null && head.RemainingSeconds > 0.0)
        {
            q.kind = ConstructionItemKind.Aircraft;
            q.itemLabel = head.Definition.displayName;
            q.remainingSeconds = head.RemainingSeconds;
            q.newRemainingSeconds = HalfTimeBuildRules.HalvedRemaining(q.remainingSeconds);
            q.goldCost = HalfTimeBuildRules.GoldCost(q.remainingSeconds);
            q.waitingOrders = line.Count - 1;
        }

        return WithStatus(q, controller, resources);
    }

    /// <summary>The Flak under construction only (the original Box 9 evaluation).</summary>
    public static HalfTimeBuildQuote EvaluateFlak(BaseController controller, ResourceManager resources)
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
        bool aircraft = q.kind == ConstructionItemKind.Aircraft || q.alsoLabel != null;
        if (q.kind == ConstructionItemKind.Troop && !aircraft) return TryAccelerateTroop(controller, resources);
        if (q.status != HalfTimeBuildResult.Available) return q.status;

        if (!resources.TrySpend(ResourceType.Gold, q.goldCost, out _)) return HalfTimeBuildResult.SpendFailed;
        bool ok = false;
        try
        {
            if (aircraft) ok = BaseAircraftProduction.Of(controller).TryHalveCurrentRemaining(out _, out _);
            if (q.kind == ConstructionItemKind.Flak) ok |= BaseConstruction.GetConstructionQueue(controller).TryHalveCurrentRemaining(out _, out _);
            if (q.kind == ConstructionItemKind.Troop) ok |= UnitProductionRules.GetQueue(controller).TryHalveCurrentRemaining(out _, out _);
        }
        catch (Exception e)
        {
            UnityEngine.Debug.LogException(e);
        }

        if (ok) return HalfTimeBuildResult.Accelerated;
        ResourceBoostPurchase.RefundGold(resources, q.goldCost);
        return HalfTimeBuildResult.AccelerateFailed;
    }

    // ------------------------------------------------------------------ troops (Row 3)

    public static HalfTimeBuildQuote EvaluateTroop(BaseController controller) => EvaluateTroop(controller, ResourceManager.Instance);

    /// <summary>
    /// What a Half-Time Build would do for the TROOP in production on the base (read-only): the same price table
    /// (<see cref="HalfTimeBuildRules.GoldCost"/>) and halving (<see cref="HalfTimeBuildRules.HalvedRemaining"/>) as
    /// buildings, read from the troop's CURRENT remaining time. Only the order in production qualifies: an order paused
    /// for group capacity has not started, and a finished unit waiting for the gate or formation space has no time left.
    /// </summary>
    public static HalfTimeBuildQuote EvaluateTroop(BaseController controller, ResourceManager resources)
    {
        var q = new HalfTimeBuildQuote();
        if (resources != null && resources.IsInitialized) resources.TryGetBalance(ResourceType.Gold, out q.goldBalance);

        BaseUnitProduction line = controller != null ? UnitProductionRules.GetQueue(controller) : null;
        BaseUnitProduction.Order head = line != null && line.CurrentInProduction ? line.Current : null;
        if (head != null && head.RemainingSeconds > 0.0)
        {
            q.kind = ConstructionItemKind.Troop;
            q.itemLabel = (head.Definition != null ? head.Definition.displayName : "Troop") + " #" + head.Number;
            q.remainingSeconds = head.RemainingSeconds;
            q.newRemainingSeconds = HalfTimeBuildRules.HalvedRemaining(q.remainingSeconds);
            q.goldCost = HalfTimeBuildRules.GoldCost(q.remainingSeconds);
            q.waitingOrders = line.Count - 1;
        }

        return WithStatus(q, controller, resources);
    }

    /// <summary>Whether the item in the quote can be accelerated now (troops and aircraft).</summary>
    private static HalfTimeBuildQuote WithStatus(HalfTimeBuildQuote q, BaseController controller, ResourceManager resources)
    {
        if (controller == null) { q.status = HalfTimeBuildResult.InvalidBase; return q; }
        if (!controller.IsPlayerOwned) { q.status = HalfTimeBuildResult.NotOwned; return q; }
        BaseFlakDefence defence = BaseConstruction.GetDefence(controller);
        if (defence != null && defence.InitialStateApplied && defence.ConstructedCount <= 0) { q.status = HalfTimeBuildResult.BaseDestroyed; return q; }
        if (q.kind == ConstructionItemKind.None) { q.status = HalfTimeBuildResult.NothingUnderConstruction; return q; }
        if (resources == null || !resources.IsInitialized || !resources.IsConfigured(ResourceType.Gold)) { q.status = HalfTimeBuildResult.NoResourceSystem; return q; }
        q.status = resources.CanSpend(ResourceType.Gold, q.goldCost) ? HalfTimeBuildResult.Available : HalfTimeBuildResult.InsufficientGold;
        return q;
    }

    public static HalfTimeBuildResult TryAccelerateTroop(BaseController controller) => TryAccelerateTroop(controller, ResourceManager.Instance);

    /// <summary>
    /// Buys one Half-Time Build for the troop in production: validate -> spend the Gold once -> halve that order's
    /// remaining time (BaseUnitProduction.TryHalveCurrentRemaining); a failure after payment refunds the Gold. Orders
    /// waiting behind it keep their full time; building Half-Time Builds are not affected.
    /// </summary>
    public static HalfTimeBuildResult TryAccelerateTroop(BaseController controller, ResourceManager resources)
    {
        HalfTimeBuildQuote q = EvaluateTroop(controller, resources);
        if (q.status != HalfTimeBuildResult.Available) return q.status;

        if (!resources.TrySpend(ResourceType.Gold, q.goldCost, out _)) return HalfTimeBuildResult.SpendFailed;
        bool ok;
        try
        {
            BaseUnitProduction line = UnitProductionRules.GetQueue(controller);
            ok = line != null && line.TryHalveCurrentRemaining(out _, out _);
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
