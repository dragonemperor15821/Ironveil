using UnityEngine;

/// <summary>
/// Adaptive rendering configuration, at Resources/IronveilAdaptiveRendering (built-in defaults when the asset is missing).
/// Phase 3A: the tiers are classifications only; nothing is drawn differently.
///
/// Sizes are SCREEN PIXELS: the height on screen of the object's bounding sphere (see AdaptiveView.SizeInPixels), in the
/// camera's real output resolution. The same numbers therefore apply to MainBuild (orthographic) and to the World
/// Explorer (perspective).
/// </summary>
[CreateAssetMenu(menuName = "IRONVEIL/Rendering/Adaptive Rendering Settings", fileName = "IronveilAdaptiveRendering")]
public sealed class AdaptiveRenderingSettings : ScriptableObject
{
    public const string ResourcePath = "IronveilAdaptiveRendering";

    [Tooltip("Off: no classification work at all.")]
    public bool observe = true;

    [Header("Tier thresholds (pixels)")]
    [Tooltip("At least this tall: LOD 0 (full model).")]
    [Min(0f)] public float lod0MinPixels = 120f;
    [Tooltip("At least this tall: LOD 1 (reduced). Smaller than LOD 0's.")]
    [Min(0f)] public float lod1MinPixels = 40f;
    [Tooltip("At least this tall: LOD 2 (simplified). Anything smaller is LOD 3 (stand-in).")]
    [Min(0f)] public float lod2MinPixels = 12f;
    [Tooltip("An object changes tier only after passing a threshold by this fraction, so small camera movements never flip it back and forth.")]
    [Range(0f, 0.5f)] public float hysteresis = 0.1f;

    [Header("Focus and priority")]
    [Tooltip("Objects within this fraction of the screen height from the screen centre are in focus.")]
    [Range(0f, 1f)] public float focusRadius = 0.2f;
    [Tooltip("Size factor for objects in focus (1 = no effect).")]
    [Min(1f)] public float focusSizeFactor = 1.25f;
    [Tooltip("Tiers of extra detail for selected troops, the hovered base, the Home Base and anything in combat.")]
    [Range(0, 3)] public int priorityPromotion = 1;
    [Tooltip("Priority objects smaller than this gain nothing from more detail and are not promoted.")]
    [Min(0f)] public float priorityMinPixels = 4f;

    [Header("Update cost")]
    [Tooltip("Seconds between classification passes.")]
    [Min(0f)] public float updateInterval = 0.1f;
    [Tooltip("Bases and buildings are re-checked at least this often even when the camera and the world are still (picks up concealment changes).")]
    [Min(0f)] public float idleRefreshInterval = 1f;
    [Tooltip("Most base and building records classified in one frame; a larger pass continues in the next frame.")]
    [Min(1)] public int maxObjectsPerFrame = 2000;
    [Tooltip("Most new bases measured and registered in one frame.")]
    [Min(1)] public int maxBasesRegisteredPerFrame = 16;

    [Header("Diagnostics")]
    [Tooltip("Allow the F9 overlay in release builds. It is always available in the Editor and in development builds.")]
    public bool overlayInReleaseBuilds = false;

    private static AdaptiveRenderingSettings cached;
    private static AdaptiveRenderingSettings defaults;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetForPlaySession() => cached = null;

    /// <summary>The project settings, or built-in defaults.</summary>
    public static AdaptiveRenderingSettings Current
    {
        get
        {
            if (cached == null) cached = Resources.Load<AdaptiveRenderingSettings>(ResourcePath);
            if (cached != null) return cached;
            if (defaults == null)
            {
                defaults = CreateInstance<AdaptiveRenderingSettings>();
                defaults.hideFlags = HideFlags.HideAndDontSave;
            }

            return defaults;
        }
    }

    private void OnValidate()
    {
        lod1MinPixels = Mathf.Min(lod1MinPixels, lod0MinPixels);
        lod2MinPixels = Mathf.Min(lod2MinPixels, lod1MinPixels);
    }

    /// <summary>Smallest size of <paramref name="tier"/> in pixels (0 for LOD 3).</summary>
    public float MinPixels(RenderTier tier)
    {
        switch (tier)
        {
            case RenderTier.Lod0: return lod0MinPixels;
            case RenderTier.Lod1: return lod1MinPixels;
            case RenderTier.Lod2: return lod2MinPixels;
            default: return 0f;
        }
    }

    /// <summary>The tier of a size, without any memory of an earlier tier.</summary>
    public RenderTier TierFor(float pixels) =>
        pixels >= lod0MinPixels ? RenderTier.Lod0 :
        pixels >= lod1MinPixels ? RenderTier.Lod1 :
        pixels >= lod2MinPixels ? RenderTier.Lod2 : RenderTier.Lod3;

    /// <summary>
    /// The tier of a size for an object that is in <paramref name="current"/> now: it gains detail only when the size
    /// exceeds a threshold by the hysteresis margin, and loses it only when the size falls below one by that margin.
    /// </summary>
    public RenderTier TierFor(float pixels, RenderTier current)
    {
        RenderTier tier = TierFor(pixels);
        if (tier < current)
        {
            tier = TierFor(pixels / (1f + hysteresis));
            return tier < current ? tier : current;
        }

        if (tier > current)
        {
            tier = TierFor(pixels / (1f - hysteresis));
            return tier > current ? tier : current;
        }

        return current;
    }
}
