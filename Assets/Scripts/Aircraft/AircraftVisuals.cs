using UnityEngine;

/// <summary>What an aircraft drops when it attacks anything that is not in the air.</summary>
public enum AircraftBombs
{
    /// <summary>Anti-air aircraft: no bombs; they strafe with their guns.</summary>
    None = 0,
    /// <summary>A stick of small silver bombs per attack.</summary>
    Small = 1,
    /// <summary>Ho 229: one large silver bomb per attack.</summary>
    Large = 2,
}

/// <summary>
/// How each aircraft attacks, for PRESENTATION only (2026-12-20): damage, reload, range, targets and ammunition stay with
/// UnitDefinition / UnitWeapon. One attack of the weapon = one damage-carrying projectile, shown as a bomb or, against an
/// aircraft, not drawn itself: the two gun lines (AircraftEffects) show the attack. The other bombs of a small stick are
/// visual only.
/// </summary>
public static class AircraftVisuals
{
    public const string AntiAirClass = "Anti-Air";
    public const string StealthBomberId = "ho229";

    /// <summary>Bombs shown per attack, the damage-carrying one included.</summary>
    public const int StickBombs = 6;
    /// <summary>Seconds between the bombs of a stick.</summary>
    public const float StickInterval = 0.11f;
    public const float SmallBombLength = 0.17f, LargeBombLength = 0.4f;
    /// <summary>Seconds a bomb falls from flight altitude.</summary>
    public const float SmallFallSeconds = 0.75f, LargeFallSeconds = 0.9f;

    public static AircraftBombs BombsOf(UnitDefinition d) =>
        d == null || d.unitClass == AntiAirClass ? AircraftBombs.None
        : d.unitId == StealthBomberId ? AircraftBombs.Large : AircraftBombs.Small;

    /// <summary>Presentation of one attack of <paramref name="d"/> on an aircraft (<paramref name="air"/>) or anything else.</summary>
    public static WeaponVisualProfile ProfileFor(UnitDefinition d, bool air)
    {
        if (air) return WeaponVisuals.Profile(WeaponVisualClass.AircraftGuns);
        switch (BombsOf(d))
        {
            case AircraftBombs.Small: return WeaponVisuals.Profile(WeaponVisualClass.SmallBomb);
            case AircraftBombs.Large: return WeaponVisuals.Profile(WeaponVisualClass.LargeBomb);
            default: return WeaponVisuals.Profile(WeaponVisualClass.Autocannon);
        }
    }

    public static bool IsAir(UnitDomain d) => d == UnitDomain.Aircraft || d == UnitDomain.Helicopter;
}

/// <summary>
/// The culling camera read once (2026-12-21): the same test as CombatEffects.IsWorthDrawing, but the camera is asked once
/// per pass instead of once per aircraft, shadow or gun line (each question to the camera is a call into the engine, which
/// costs most in WebGL). Valid only for the pass that made it: take a new one every frame.
/// </summary>
internal readonly struct AircraftView
{
    public readonly bool valid, orthographic;
    private readonly Matrix4x4 worldToCamera, projection;
    private readonly float orthographicPixelsPerUnit;
    public readonly Vector3 position, forward;
    public readonly float pixelHeight, tanHalfFieldOfView, orthographicSize;

    private AircraftView(Camera cam)
    {
        valid = true;
        orthographic = cam.orthographic;
        worldToCamera = cam.worldToCameraMatrix;
        projection = cam.projectionMatrix;
        pixelHeight = cam.pixelHeight;
        orthographicSize = cam.orthographicSize;
        tanHalfFieldOfView = Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad);
        orthographicPixelsPerUnit = pixelHeight / Mathf.Max(1e-4f, 2f * orthographicSize);
        Transform t = cam.transform;
        position = t.position;
        forward = t.forward;
    }

    /// <summary>The culling camera of this frame (CombatEffects.View); not valid without one.</summary>
    public static AircraftView Now()
    {
        Camera cam = CombatEffects.View;
        return cam != null ? new AircraftView(cam) : default;
    }

    /// <summary>As CombatEffects.IsWorthDrawing: in front of the camera, within a margin of the view and big enough on screen.</summary>
    public bool IsWorthDrawing(Vector3 p, float size)
    {
        if (!valid) return false;
        Vector3 c = worldToCamera.MultiplyPoint3x4(p);
        float depth = -c.z;
        if (depth <= 0f) return false;
        float clipX = projection.m00 * c.x + projection.m01 * c.y + projection.m02 * c.z + projection.m03;
        float clipY = projection.m10 * c.x + projection.m11 * c.y + projection.m12 * c.z + projection.m13;
        float w = projection.m30 * c.x + projection.m31 * c.y + projection.m32 * c.z + projection.m33;
        if (w == 0f) return false;
        float x = clipX / w * 0.5f + 0.5f, y = clipY / w * 0.5f + 0.5f;
        if (x < -0.15f || x > 1.15f || y < -0.15f || y > 1.15f) return false;
        float pixelsPerUnit = orthographic ? orthographicPixelsPerUnit : pixelHeight / Mathf.Max(1e-4f, 2f * depth * tanHalfFieldOfView);
        return size * pixelsPerUnit >= CombatEffects.MinEffectPixels;
    }
}
