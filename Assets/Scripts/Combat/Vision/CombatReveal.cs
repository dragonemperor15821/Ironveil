using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Combat Visuals Stage 3 (2026-12-09): temporary COMBAT REVEAL of an enemy base (approved values).
///
///   - Begins when one of the base's Flaks actually fires (<see cref="NotifyFlakFired"/>).
///   - While revealed, every further shot (<see cref="NotifyFlakFired"/>) or continued engagement
///     (<see cref="NotifyFlakEngaging"/>) of any of its Flaks resets the linger timer to <see cref="LingerSeconds"/>.
///     Engagement alone never starts a reveal.
///   - The base's Flaks and buildings become visible (EnemyBaseConcealment reveal source <see cref="Token"/>) and its
///     surroundings are lit within <see cref="Radius"/> of the base centre. Only that base is revealed, never a neighbour.
///   - <see cref="LingerSeconds"/> after the last shot / engagement the reveal ends and concealment returns. Nothing is
///     kept: no permanent scouting intelligence, and the reveal is independent of Sight Tower / troop vision.
///   - A Jammer-protected base stays concealed (EnemyBaseConcealment's jammer veto) and lights nothing. Its muzzle
///     flashes, projectiles and impacts are still drawn (transparent effects render after the fog pass and are never
///     hidden by concealment).
///
/// Called by FlakFireControl: every shot (NotifyFlakFired) and every scan with a held target (NotifyFlakEngaging).
/// </summary>
public static class CombatReveal
{
    public const float Radius = 12f;
    public const float LingerSeconds = 5f;

    /// <summary>Reveal source used in EnemyBaseConcealment (separate from FogOfWar.VisionToken).</summary>
    public static readonly object Token = new object();

    private static readonly Dictionary<BaseController, float> remaining = new Dictionary<BaseController, float>();
    private static readonly List<BaseController> scratch = new List<BaseController>(16);

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetForPlaySession() => remaining.Clear();

    /// <summary>Number of enemy bases currently under combat reveal.</summary>
    public static int ActiveCount => remaining.Count;

    /// <summary>A Flak of an enemy base fired: starts the reveal, or resets its linger timer.</summary>
    public static void NotifyFlakFired(FlakHealth flak) => Begin(OwnerOf(flak), true);

    /// <summary>A Flak of an enemy base keeps engaging: resets the linger timer of a running reveal (never starts one).</summary>
    public static void NotifyFlakEngaging(FlakHealth flak) => Begin(OwnerOf(flak), false);

    /// <summary>Base-level form of <see cref="NotifyFlakFired"/>.</summary>
    public static void NotifyBaseFired(BaseController b) => Begin(b, true);

    public static bool IsRevealing(BaseController b) => b != null && remaining.ContainsKey(b);

    /// <summary>Seconds left before concealment returns (0 when not revealing).</summary>
    public static float RemainingSeconds(BaseController b) => b != null && remaining.TryGetValue(b, out float t) ? t : 0f;

    private static void Begin(BaseController b, bool fired)
    {
        if (b == null || b.IsPlayerOwned) return;
        if (!fired && !remaining.ContainsKey(b)) return;
        remaining[b] = LingerSeconds;
        EnemyBaseConcealment c = EnemyBaseConcealment.For(b);
        if (c != null) c.SetRevealed(Token, true);
    }

    /// <summary>Advances the linger timers; ends reveals that ran out.</summary>
    public static void Tick(float deltaSeconds)
    {
        if (remaining.Count == 0 || !(deltaSeconds > 0f)) return;
        scratch.Clear();
        scratch.AddRange(remaining.Keys);
        foreach (BaseController b in scratch)
        {
            float t = remaining[b] - deltaSeconds;
            if (b == null || b.IsPlayerOwned || t <= 0f) End(b);
            else remaining[b] = t;
        }
    }

    /// <summary>Ends every reveal at once (tests, world regeneration).</summary>
    public static void Clear()
    {
        scratch.Clear();
        scratch.AddRange(remaining.Keys);
        foreach (BaseController b in scratch) End(b);
        remaining.Clear();
    }

    private static void End(BaseController b)
    {
        remaining.Remove(b);
        if (b == null) return;
        EnemyBaseConcealment c = b.GetComponent<EnemyBaseConcealment>();
        if (c != null) c.SetRevealed(Token, false);
    }

    /// <summary>Light circles of the running reveals (none for a jammed base).</summary>
    public static void AppendCircles(List<VisionCircle> circles)
    {
        foreach (KeyValuePair<BaseController, float> kv in remaining)
        {
            BaseController b = kv.Key;
            if (b == null) continue;
            EnemyBaseConcealment c = b.GetComponent<EnemyBaseConcealment>();
            if (c != null && c.IsJammed) continue;
            circles.Add(new VisionCircle { centre = b.transform.position, radius = Radius, kind = VisionSourceKind.CombatReveal, owner = b });
        }
    }

    private static BaseController OwnerOf(FlakHealth flak) => flak != null ? (flak.Base != null ? flak.Base : flak.GetComponentInParent<BaseController>(true)) : null;
}
