using UnityEditor;
using UnityEngine;

/// <summary>
/// Combat Phase 1: developer-only tools (no player-facing UI). "Reveal All Enemy Bases" shows the real Flaks and buildings
/// of every concealed enemy base (EnemyBaseConcealment.DebugRevealAll) until it is turned off or Play Mode ends; it is a
/// stand-in for the later Sight Tower vision. "Log Enemy Base Combat State" prints the combat state of every enemy base.
/// </summary>
public static class CombatDebugMenu
{
    private const string RevealPath = "Tools/IRONVEIL/Combat/Reveal All Enemy Bases";

    [MenuItem(RevealPath)]
    private static void ToggleReveal() => EnemyBaseConcealment.DebugRevealAll = !EnemyBaseConcealment.DebugRevealAll;

    [MenuItem(RevealPath, true)]
    private static bool ToggleRevealValidate()
    {
        Menu.SetChecked(RevealPath, EnemyBaseConcealment.DebugRevealAll);
        return Application.isPlaying;
    }

    [MenuItem("Tools/IRONVEIL/Combat/Log Enemy Base Combat State")]
    private static void LogState()
    {
        int npc = 0, defended = 0, eligible = 0;
        foreach (BaseCombatState s in BaseCombatState.All)
        {
            if (s == null || s.Controller == null || !BaseAffiliations.IsEnemy(s.Controller)) continue;
            npc++;
            if (s.IsDefended) defended++;
            if (s.IsEligibleForCapture) eligible++;
            if (s.DestroyedFlaks > 0)
                Debug.Log($"{s.Controller.BaseId}: {s.ActiveFlaks}/{s.TotalFlaks} Flaks active, {s.DestroyedFlaks} destroyed, " +
                          $"{s.RemainingFlakHitPoints:N0} HP left, eligible for capture: {s.IsEligibleForCapture}");
        }

        Debug.Log($"Enemy bases: {npc}, defended {defended}, eligible for capture {eligible}.");
    }

    [MenuItem("Tools/IRONVEIL/Combat/Log Enemy Base Combat State", true)]
    private static bool LogStateValidate() => Application.isPlaying;
}
