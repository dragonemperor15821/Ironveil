using UnityEngine;

/// <summary>
/// Combat Visuals Stage 2: the materials the combat effects draw with, kept in a Resources asset so the shaders are
/// included in builds (WebGL strips shaders nothing references). Built by Tools/IRONVEIL/Combat/Build Combat Effect
/// Assets (CombatEffectsAssetBuilder). Without the asset the effects simply do not draw; combat is unaffected.
/// </summary>
[CreateAssetMenu(menuName = "IRONVEIL/Combat/Combat Effects Settings", fileName = ResourceName)]
public sealed class CombatEffectsSettings : ScriptableObject
{
    public const string ResourceName = "IronveilCombatEffects";

    [Tooltip("Additive particles (muzzle flash, fireball, sparks), soft round sprite.")]
    public Material additive;
    [Tooltip("Alpha-blended particles (smoke, dust), soft round sprite.")]
    public Material smoke;
    [Tooltip("Additive projectile streak (LineRenderer), untextured.")]
    public Material streak;
    [Tooltip("Alpha-blended ash / scorched remains left where a troop or Flak was destroyed (CombatRemains).")]
    public Material ash;

    private static CombatEffectsSettings cached;
    private static bool looked;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetForPlaySession() { cached = null; looked = false; }

    public static CombatEffectsSettings Load()
    {
        if (!looked || cached == null)
        {
            looked = true;
            cached = Resources.Load<CombatEffectsSettings>(ResourceName);
        }

        return cached;
    }
}
