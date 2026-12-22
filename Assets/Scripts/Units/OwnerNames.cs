using System.Collections.Generic;

/// <summary>
/// Display names of owners (2026-12-21, approved: group labels show the owning player's name).
/// The game has no player-name / account system yet, so every owner id has a default name:
///   PLAYER -> "PLAYER", NPC_ENEMY -> "ENEMY", NEUTRAL -> "NEUTRAL", any other id -> the id itself, upper case,
///   underscores as spaces ("FOE_T" -> "FOE T").
/// <see cref="Set"/> gives an owner a name of its own (a later profile or multiplayer system). Runtime only: nothing is
/// saved, and the names are cleared at the start of every Play session (see no-persistence rule).
/// Names are shortened to <see cref="MaxLength"/> characters so a label stays compact.
/// </summary>
public static class OwnerNames
{
    public const int MaxLength = 16;
    private static readonly Dictionary<string, string> Custom = new Dictionary<string, string>();
    private static readonly Dictionary<string, string> Defaults = new Dictionary<string, string>();

    /// <summary>Changes whenever a name is set or cleared (labels re-read names every frame anyway).</summary>
    public static int Version { get; private set; }

    [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetForPlaySession() => Clear();

    public static void Clear()
    {
        Custom.Clear();
        Version++;
    }

    /// <summary>Gives <paramref name="ownerId"/> a display name; null or blank restores the default.</summary>
    public static void Set(string ownerId, string name)
    {
        if (string.IsNullOrEmpty(ownerId)) return;
        if (string.IsNullOrWhiteSpace(name)) Custom.Remove(ownerId);
        else Custom[ownerId] = Compact(name.Trim());
        Version++;
    }

    /// <summary>The owner's display name (never null; "?" for an empty id). Cached: no allocation after the first call.</summary>
    public static string Of(string ownerId)
    {
        if (string.IsNullOrEmpty(ownerId)) return "?";
        if (Custom.TryGetValue(ownerId, out string name)) return name;
        if (Defaults.TryGetValue(ownerId, out name)) return name;
        name = Compact(DefaultOf(ownerId));
        Defaults[ownerId] = name;
        return name;
    }

    /// <summary>The default name of an owner id. Pure.</summary>
    public static string DefaultOf(string ownerId)
    {
        switch (ownerId)
        {
            case BaseController.PlayerOwnerId: return "PLAYER";
            case BaseController.NpcEnemyOwnerId: return "ENEMY";
            case BaseController.NeutralOwnerId: return "NEUTRAL";
            default: return ownerId.Replace('_', ' ').ToUpperInvariant();
        }
    }

    /// <summary>At most <see cref="MaxLength"/> characters (a longer name ends in "…"). Pure.</summary>
    public static string Compact(string name) =>
        name.Length <= MaxLength ? name : name.Substring(0, MaxLength - 1).TrimEnd() + "…";
}
