using System;
using UnityEngine;

/// <summary>
/// Row 2 Boxes 4-6 (Jammer Tower, Sight Tower, Detector): continuous VISUAL-ONLY motion of an installation's moving
/// parts. Each part is a separate pivot transform inside the prefab (the prefab root, the static structure and every
/// other transform never move); the pivot turns about its own local up axis, which is the slot's up axis because
/// pivots carry no rotation of their own.
///
///   Spin - continuous rotation (Jammer rings, Detector dish): angle = phase * 360 + degreesPerSecond * t.
///   Scan - smooth left-right sweep (Sight Tower camera): angle = scanHalfAngle * sin(2 pi (t / scanPeriod + phase)),
///          so the motion slows to a stop and reverses without a jolt at both ends.
///
/// The phase comes from a stable hash of the base id and slot id (never UnityEngine.Random, so world generation and
/// any other random sequence are untouched): the same installation always starts at the same angle and neighbouring
/// installations do not move in lockstep. Uses scaled game time (a paused game freezes the motion). Parts whose
/// renderer is off-screen are skipped. No gameplay effect reads or depends on any of this.
/// </summary>
[DisallowMultipleComponent]
public sealed class InstallationAnimator : MonoBehaviour
{
    public enum Mode
    {
        Spin = 0,
        Scan = 1,
    }

    [Serializable]
    public struct Part
    {
        [Tooltip("Pivot transform (identity rotation in the prefab) placed on the rotation axis; only it is rotated.")]
        public Transform pivot;
        public Mode mode;
        [Tooltip("Spin: degrees per second (negative turns the other way).")]
        public float degreesPerSecond;
        [Tooltip("Scan: half of the sweep, degrees either side of the rest direction.")]
        public float scanHalfAngle;
        [Tooltip("Scan: seconds for one full left-right-left cycle.")]
        [Min(0.01f)] public float scanPeriod;
        [Tooltip("Optional renderer of the moving part: while it is off-screen the part is not updated.")]
        public Renderer visibilityRenderer;
    }

    // Agreed defaults (Row 2 Boxes 4-6 implementation breakdown).
    public const float JammerRingDegreesPerSecond = 30f;
    public const float JammerUpperRingDegreesPerSecond = -45f;
    public const float DetectorDishDegreesPerSecond = 20f;
    public const float SightScanHalfAngle = 45f;
    public const float SightScanPeriod = 6f;

    [SerializeField] private Part[] parts = new Part[0];
    [Tooltip("Animate parts even while off-screen (tests, previews).")]
    [SerializeField] private bool animateWhenInvisible;

    private Quaternion[] restRotations;
    private float phase01;
    private bool phaseResolved;

    public Part[] Parts => parts;
    public float Phase01 => phase01;

    /// <summary>Angle in degrees of a part at time <paramref name="time"/> with phase <paramref name="phase"/> (0..1). Pure.</summary>
    public static float AngleAt(Part part, float time, float phase)
    {
        switch (part.mode)
        {
            case Mode.Spin:
                return Mathf.Repeat(phase * 360f + part.degreesPerSecond * time, 360f);
            case Mode.Scan:
                float period = part.scanPeriod > 0.01f ? part.scanPeriod : 0.01f;
                return part.scanHalfAngle * Mathf.Sin(2f * Mathf.PI * (time / period + phase));
            default:
                return 0f;
        }
    }

    /// <summary>Stable phase in [0, 1) for a key (FNV-1a over the characters; identical on every platform and run).</summary>
    public static float PhaseFor(string key)
    {
        unchecked
        {
            uint h = 2166136261u;
            if (key != null)
            {
                foreach (char c in key)
                {
                    h ^= c;
                    h *= 16777619u;
                }
            }

            return (h & 0xFFFFFFu) / 16777216f;
        }
    }

    /// <summary>The phase key of this installation: "base id/slot id" when placed in a base slot, else its name.</summary>
    public string PhaseKey()
    {
        BaseController controller = GetComponentInParent<BaseController>();
        BuildingSlot slot = GetComponentInParent<BuildingSlot>();
        string baseId = controller != null ? controller.BaseId : string.Empty;
        string slotId = slot != null ? slot.SlotId : gameObject.name;
        return baseId + "/" + slotId;
    }

    /// <summary>Overrides the phase (tests, previews). Otherwise it is resolved from <see cref="PhaseKey"/> on first use.</summary>
    public void SetPhase(float phase)
    {
        phase01 = Mathf.Repeat(phase, 1f);
        phaseResolved = true;
    }

    private void EnsureInitialised()
    {
        if (restRotations == null || restRotations.Length != parts.Length)
        {
            restRotations = new Quaternion[parts.Length];
            for (int i = 0; i < parts.Length; i++)
                restRotations[i] = parts[i].pivot != null ? parts[i].pivot.localRotation : Quaternion.identity;
        }

        if (!phaseResolved)
        {
            phase01 = PhaseFor(PhaseKey());
            phaseResolved = true;
        }
    }

    /// <summary>Poses every part for time <paramref name="time"/> (regardless of visibility).</summary>
    public void ApplyAt(float time)
    {
        EnsureInitialised();
        for (int i = 0; i < parts.Length; i++) Apply(i, time);
    }

    private void Apply(int i, float time)
    {
        Transform pivot = parts[i].pivot;
        if (pivot == null) return;
        pivot.localRotation = restRotations[i] * Quaternion.AngleAxis(AngleAt(parts[i], time, phase01), Vector3.up);
    }

    private void Update()
    {
        EnsureInitialised();
        float t = Time.time;
        for (int i = 0; i < parts.Length; i++)
        {
            Renderer r = parts[i].visibilityRenderer;
            if (!animateWhenInvisible && r != null && !r.isVisible) continue;
            Apply(i, t);
        }
    }

#if UNITY_EDITOR
    /// <summary>Editor-only initialiser used by the installation prefab builder.</summary>
    public void EditorInitialize(Part[] newParts)
    {
        parts = newParts ?? new Part[0];
        restRotations = null;
    }
#endif
}
