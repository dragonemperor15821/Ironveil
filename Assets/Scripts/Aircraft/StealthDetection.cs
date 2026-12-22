using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Stealth (Ho 229) and its detectors. A stealth unit is hidden from a hostile owner - not a target for weapons, Flaks or
/// attack orders, and not drawn for the player - unless a detector of that owner or of an ally covers it:
///   - a unit with UnitDefinition.detectsStealth (P-38), within its own sight range;
///   - a base with a Detector building, within the base's vision radius (the one FogOfWar uses, Detector bonus included).
/// Ordinary sight never detects it. Once covered it is an ordinary unit: same targeting, same damage.
/// </summary>
public static class StealthDetection
{
    private static readonly Dictionary<GroundUnit, Renderer[]> hidden = new Dictionary<GroundUnit, Renderer[]>();
    private static readonly List<GroundUnit> shown = new List<GroundUnit>(4);

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetForPlaySession() => hidden.Clear();

    /// <summary>May <paramref name="observer"/> see and attack <paramref name="target"/>? Always true for a unit without stealth.</summary>
    public static bool CanTarget(string observer, GroundUnit target)
    {
        if (target == null || target.Definition == null || !target.Definition.stealth) return true;
        return UnitCombatRules.IsFriendly(observer, target.OwnerId) || IsDetected(observer, target.transform.position);
    }

    /// <summary>True when a stealth detector of <paramref name="observer"/> or its allies covers <paramref name="position"/>.</summary>
    public static bool IsDetected(string observer, Vector3 position)
    {
        IReadOnlyList<GroundUnit> units = UnitRegistry.All;
        for (int i = 0; i < units.Count; i++)
        {
            GroundUnit u = units[i];
            if (u == null || u.Definition == null || !u.Definition.detectsStealth || !u.IsAlive) continue;
            if (Within(u.transform.position, position, u.Definition.SightRangeUnity) && UnitCombatRules.IsFriendly(observer, u.OwnerId)) return true;
        }

        IReadOnlyList<BaseCombatState> bases = BaseCombatState.All;
        for (int i = 0; i < bases.Count; i++)
        {
            BaseController b = bases[i] != null ? bases[i].Controller : null;
            if (b == null || !b.isActiveAndEnabled || !Within(b.transform.position, position, FogOfWar.BaseRadiusFor(int.MaxValue, true))) continue;
            if (!UnitCombatRules.IsFriendly(observer, b.OwnerId)) continue;
            FogOfWar.ReadInstallations(b, out int sightLevel, out bool hasDetector);
            if (hasDetector && Within(b.transform.position, position, FogOfWar.BaseRadiusFor(sightLevel, true))) return true;
        }

        return false;
    }

    private static bool Within(Vector3 a, Vector3 b, float radius)
    {
        float dx = a.x - b.x, dz = a.z - b.z;
        return dx * dx + dz * dz <= radius * radius;
    }

    /// <summary>Draws hostile stealth units only while the player detects them.</summary>
    public static void Tick()
    {
        IReadOnlyList<GroundUnit> units = UnitRegistry.All;
        for (int i = 0; i < units.Count; i++)
        {
            GroundUnit u = units[i];
            if (u == null || u.Definition == null || !u.Definition.stealth) continue;
            bool hide = !CanTarget(BaseController.PlayerOwnerId, u);
            if (hide == hidden.ContainsKey(u)) continue;
            if (hide) hidden[u] = u.GetComponentsInChildren<Renderer>(true);
            foreach (Renderer r in hidden[u]) if (r != null) r.forceRenderingOff = hide;
            if (!hide) hidden.Remove(u);
        }

        if (hidden.Count == 0) return;
        shown.Clear();
        foreach (GroundUnit u in hidden.Keys) if (u == null) shown.Add(u);
        foreach (GroundUnit u in shown) hidden.Remove(u);
    }
}
