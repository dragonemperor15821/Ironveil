using UnityEngine;

/// <summary>Drives RepairCraneService.Tick in Play mode. Created on the first repair session only; survives scene loads.</summary>
[AddComponentMenu("")]
public sealed class RepairCraneDriver : MonoBehaviour
{
    private static RepairCraneDriver _instance;

    public static void EnsureRunning()
    {
        if (_instance != null || !Application.isPlaying) return;
        var go = new GameObject("Repair Crane Service") { hideFlags = HideFlags.HideInHierarchy };
        DontDestroyOnLoad(go);
        _instance = go.AddComponent<RepairCraneDriver>();
    }

    private void Update()
    {
        RepairCraneService.Tick(Time.deltaTime);
    }

    private void OnDestroy()
    {
        if (_instance == this) _instance = null;
    }
}
