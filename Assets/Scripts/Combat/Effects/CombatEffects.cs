using UnityEngine;

/// <summary>What an impact hit (chooses the explosion style).</summary>
public enum ImpactSurface
{
    /// <summary>A vehicle: sparks, a small fireball and a smoke puff.</summary>
    Vehicle = 0,
    /// <summary>A base structure (Flak): a larger fireball, sparks and smoke.</summary>
    Structure = 1,
    /// <summary>The ground (artillery and rockets): a fireball, a dust burst and smoke.</summary>
    Ground = 2,
}

/// <summary>
/// Combat Visuals Stage 2 (2026-12-09): pooled, shared combat particle effects. There is ONE particle system per
/// effect layer for the whole world (muzzle flash, fireball, sparks, smoke, dust), and every effect is a handful of
/// particles EMITTED into those systems (ParticleSystem.Emit). Nothing is instantiated per shot, no system runs per
/// unit or per base, and a system with no live particles costs almost nothing.
///
/// Culling: an effect is emitted only when its position is in front of the camera, near the view, and its size covers
/// at least <see cref="MinEffectPixels"/> on screen (<see cref="IsWorthDrawing"/>); distant or off-screen fights cost
/// nothing. Counters (<see cref="MuzzleFlashes"/>, <see cref="Impacts"/>) are kept even when nothing is drawn (edit mode,
/// tests, culled), so presentation can be verified without rendering. The host is created in play mode only, on the
/// first effect, and only when the CombatEffectsSettings asset exists.
/// </summary>
public static class CombatEffects
{
    /// <summary>Smallest on-screen size (pixels) an effect must have to be emitted.</summary>
    public const float MinEffectPixels = 1.5f;

    private static CombatEffectsHost host;
    private static bool hostFailed;
    private static Camera view;
    private static int viewFrame = -1;

    public static int MuzzleFlashes { get; private set; }
    public static int Impacts { get; private set; }
    public static Vector3 LastImpactPosition { get; private set; }
    public static ImpactSurface LastImpactSurface { get; private set; }
    public static Vector3 LastMuzzleFlashPosition { get; private set; }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetForPlaySession()
    {
        host = null;
        hostFailed = false;
        view = null;
        ViewOverride = null;
        viewFrame = -1;
        ResetCounters();
    }

    public static void ResetCounters()
    {
        MuzzleFlashes = 0;
        Impacts = 0;
        LastImpactPosition = Vector3.zero;
        LastMuzzleFlashPosition = Vector3.zero;
        Destructions = 0;
        LastDestructionPosition = Vector3.zero;
    }

    /// <summary>
    /// Evidence / tooling hook: when set, effects are culled against this camera instead of Camera.main (gameplay
    /// captures render through their own camera). Null in normal play. Cleared when play mode starts.
    /// </summary>
    public static Camera ViewOverride { get; set; }

    /// <summary>The camera effects are culled against (Camera.main, looked up once per frame; or <see cref="ViewOverride"/>).</summary>
    public static Camera View
    {
        get
        {
            if (ViewOverride != null) return ViewOverride;
            if (viewFrame != Time.frameCount || (view == null && !ReferenceEquals(view, null)))
            {
                viewFrame = Time.frameCount;
                view = Camera.main;
            }

            return view;
        }
    }

    /// <summary>
    /// True when something of world size <paramref name="size"/> at <paramref name="p"/> would be visible: in front of the
    /// camera, within a margin of the view, and at least MinEffectPixels on screen. False without a camera.
    /// </summary>
    public static bool IsWorthDrawing(Vector3 p, float size)
    {
        Camera cam = View;
        if (cam == null) return false;
        Vector3 v = cam.WorldToViewportPoint(p);
        if (v.z <= 0f || v.x < -0.15f || v.x > 1.15f || v.y < -0.15f || v.y > 1.15f) return false;
        float pixelsPerUnit = cam.orthographic
            ? cam.pixelHeight / Mathf.Max(1e-4f, 2f * cam.orthographicSize)
            : cam.pixelHeight / Mathf.Max(1e-4f, 2f * v.z * Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad));
        return size * pixelsPerUnit >= MinEffectPixels;
    }

    private static CombatEffectsHost Host
    {
        get
        {
            if (host != null || hostFailed || !Application.isPlaying) return host;
            CombatEffectsSettings s = CombatEffectsSettings.Load();
            if (s == null || s.additive == null || s.smoke == null)
            {
                hostFailed = true;
                Debug.LogWarning("Combat effects: no CombatEffectsSettings (Resources/" + CombatEffectsSettings.ResourceName + "); effects are not drawn.");
                return null;
            }

            host = CombatEffectsHost.Create(s);
            return host;
        }
    }

    /// <summary>Muzzle flash (and smoke puff) at a barrel tip, facing <paramref name="direction"/>.</summary>
    public static void MuzzleFlash(Vector3 position, Vector3 direction, float flashSize, float smokeSize)
    {
        MuzzleFlashes++;
        LastMuzzleFlashPosition = position;
        if (!IsWorthDrawing(position, flashSize)) return;
        CombatEffectsHost h = Host;
        if (h == null) return;
        h.Flash(position, direction, flashSize);
        if (smokeSize > 0f) h.Smoke(position + direction * smokeSize * 0.4f, direction * 0.25f, smokeSize, 1);
    }

    /// <summary>Explosion at an impact point.</summary>
    public static void Impact(Vector3 position, Vector3 incoming, ImpactSurface surface, float size)
    {
        Impacts++;
        LastImpactPosition = position;
        LastImpactSurface = surface;
        if (!IsWorthDrawing(position, size)) return;
        CombatEffectsHost h = Host;
        if (h == null) return;
        h.Explosion(position, incoming, surface, size);
    }

    /// <summary>Destruction explosions played (troops and Flaks; counted even when nothing is drawn).</summary>
    public static int Destructions { get; private set; }
    public static Vector3 LastDestructionPosition { get; private set; }

    /// <summary>
    /// Explosion of a destroyed troop or Flak at <paramref name="position"/>: a large fireball burst with sparks and a
    /// rising smoke plume (<paramref name="structure"/>: the bigger Flak version).
    /// </summary>
    public static void Destruction(Vector3 position, float size, bool structure)
    {
        Destructions++;
        LastDestructionPosition = position;
        if (!IsWorthDrawing(position, size)) return;
        CombatEffectsHost h = Host;
        if (h == null) return;
        h.Explosion(position, Vector3.down, ImpactSurface.Structure, size);
        h.Explosion(position + Vector3.up * size * 0.35f, Vector3.down, ImpactSurface.Ground, size * 0.8f);
        h.Smoke(position + Vector3.up * size * 0.5f, Vector3.up * size * 0.35f, size * 1.4f, structure ? 6 : 4, 0.6f);
    }

    /// <summary>The small explosion of a visual-only bomb on the ground (kept light: many fall at once).</summary>
    public static void BombPuff(Vector3 position, float size)
    {
        if (!IsWorthDrawing(position, size)) return;
        CombatEffectsHost h = Host;
        if (h != null) h.SmallExplosion(position, size);
    }

    /// <summary>One rocket-trail smoke puff.</summary>
    public static void TrailPuff(Vector3 position, float size)
    {
        if (!IsWorthDrawing(position, size)) return;
        CombatEffectsHost h = Host;
        if (h == null) return;
        h.Smoke(position, Vector3.up * 0.05f, size, 1, 0.8f);
    }

    /// <summary>The streak material for projectile visuals (null without settings).</summary>
    public static Material StreakMaterial
    {
        get
        {
            CombatEffectsSettings s = CombatEffectsSettings.Load();
            return s != null ? s.streak : null;
        }
    }

    /// <summary>Live particle count of every layer (tests / diagnostics).</summary>
    public static int LiveParticles => host != null ? host.LiveParticles : 0;
}

/// <summary>Owner of the shared effect particle systems (play mode; see <see cref="CombatEffects"/>).</summary>
[AddComponentMenu("")]
public sealed class CombatEffectsHost : MonoBehaviour
{
    public const string HostName = "Combat Effects";

    private ParticleSystem flash, fire, sparks, smoke, dust;
    private System.Random rng = new System.Random(1234);

    public int LiveParticles =>
        (flash != null ? flash.particleCount : 0) + (fire != null ? fire.particleCount : 0) + (sparks != null ? sparks.particleCount : 0) +
        (smoke != null ? smoke.particleCount : 0) + (dust != null ? dust.particleCount : 0);

    internal static CombatEffectsHost Create(CombatEffectsSettings s)
    {
        var go = new GameObject(HostName);
        DontDestroyOnLoad(go);
        var h = go.AddComponent<CombatEffectsHost>();
        h.flash = MakeSystem(go.transform, "Muzzle Flash", s.additive, 400, false, Grow(1f, 0.55f), FadeOut(1f), 0f);
        h.fire = MakeSystem(go.transform, "Fireball", s.additive, 400, false, Grow(0.55f, 1.35f), FadeOut(0.9f), 0f);
        h.sparks = MakeSystem(go.transform, "Sparks", s.additive, 800, true, Grow(1f, 0.3f), FadeOut(1f), 0.35f);
        h.smoke = MakeSystem(go.transform, "Smoke", s.smoke, 1200, false, Grow(0.45f, 1.7f), FadeInOut(0.55f), -0.02f);
        h.dust = MakeSystem(go.transform, "Dust", s.smoke, 600, false, Grow(0.5f, 1.5f), FadeInOut(0.7f), 0.08f);
        return h;
    }

    private float R(float a, float b) => a + (float)rng.NextDouble() * (b - a);

    private Vector3 RandomDir()
    {
        Vector3 d = new Vector3(R(-1f, 1f), R(-1f, 1f), R(-1f, 1f));
        return d.sqrMagnitude > 1e-4f ? d.normalized : Vector3.up;
    }

    internal void Flash(Vector3 p, Vector3 dir, float size)
    {
        var e = new ParticleSystem.EmitParams();
        // Core flash plus two lobes pushed forward along the bore (elongated, directional look).
        for (int i = 0; i < 3; i++)
        {
            e.position = p + dir * (size * 0.35f * i);
            e.velocity = dir * size * 2f;
            e.startSize = size * (1f - 0.25f * i);
            e.startLifetime = 0.07f;
            e.startColor = i == 0 ? new Color(1f, 0.95f, 0.75f, 1f) : new Color(1f, 0.7f, 0.3f, 0.9f);
            e.rotation = R(0f, 360f);
            flash.Emit(e, 1);
        }
    }

    internal void Smoke(Vector3 p, Vector3 drift, float size, int count, float alpha = 0.55f)
    {
        var e = new ParticleSystem.EmitParams();
        for (int i = 0; i < count; i++)
        {
            e.position = p + RandomDir() * size * 0.15f;
            e.velocity = drift + Vector3.up * size * 0.35f + RandomDir() * size * 0.1f;
            e.startSize = size * R(0.8f, 1.2f);
            e.startLifetime = R(1.1f, 1.9f);
            float g = R(0.32f, 0.45f);
            e.startColor = new Color(g, g, g * 1.02f, alpha);
            e.rotation = R(0f, 360f);
            smoke.Emit(e, 1);
        }
    }

    internal void SmallExplosion(Vector3 p, float size)
    {
        var e = new ParticleSystem.EmitParams
        {
            position = p + Vector3.up * size * 0.2f, velocity = Vector3.up * size * 0.5f, startSize = size * R(0.8f, 1.2f), startLifetime = R(0.2f, 0.32f),
            startColor = new Color(1f, R(0.55f, 0.75f), 0.25f, 1f), rotation = R(0f, 360f),
        };
        fire.Emit(e, 1);
        Smoke(p + Vector3.up * size * 0.2f, Vector3.up * size * 0.2f, size, 1, 0.5f);
    }

    internal void Explosion(Vector3 p, Vector3 incoming, ImpactSurface surface, float size)
    {
        var e = new ParticleSystem.EmitParams();
        float fireScale = surface == ImpactSurface.Vehicle ? 0.8f : 1.1f;
        int fireCount = surface == ImpactSurface.Vehicle ? 2 : 4;
        for (int i = 0; i < fireCount; i++)
        {
            e.position = p + RandomDir() * size * 0.18f;
            e.velocity = RandomDir() * size * 0.6f + Vector3.up * size * 0.5f;
            e.startSize = size * fireScale * R(0.7f, 1.1f);
            e.startLifetime = R(0.22f, 0.38f);
            e.startColor = new Color(1f, R(0.55f, 0.75f), 0.25f, 1f);
            e.rotation = R(0f, 360f);
            fire.Emit(e, 1);
        }

        int sparkCount = surface == ImpactSurface.Ground ? 6 : 10;
        Vector3 back = incoming.sqrMagnitude > 1e-6f ? -incoming.normalized : Vector3.up;
        for (int i = 0; i < sparkCount; i++)
        {
            Vector3 d = (back + RandomDir() * 0.9f + Vector3.up * 0.4f).normalized;
            e.position = p;
            e.velocity = d * size * R(3f, 6f);
            e.startSize = size * R(0.06f, 0.11f);
            e.startLifetime = R(0.18f, 0.35f);
            e.startColor = new Color(1f, 0.8f, 0.45f, 1f);
            e.rotation = 0f;
            sparks.Emit(e, 1);
        }

        if (surface == ImpactSurface.Ground)
        {
            for (int i = 0; i < 6; i++)
            {
                e.position = p + RandomDir() * size * 0.2f;
                e.velocity = (Vector3.up * 1.4f + RandomDir() * 0.8f) * size;
                e.startSize = size * R(0.6f, 1f);
                e.startLifetime = R(0.8f, 1.3f);
                e.startColor = new Color(0.42f, 0.37f, 0.3f, 0.7f);
                e.rotation = R(0f, 360f);
                dust.Emit(e, 1);
            }
        }

        Smoke(p + Vector3.up * size * 0.2f, Vector3.up * size * 0.2f, size * 1.1f, surface == ImpactSurface.Vehicle ? 2 : 4);
    }

    private static ParticleSystem MakeSystem(Transform parent, string name, Material mat, int max, bool stretched,
                                             AnimationCurve size, Gradient colour, float gravity)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        var ps = go.AddComponent<ParticleSystem>();
        ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        var main = ps.main;
        main.loop = true;
        main.duration = 10f;
        main.playOnAwake = false;
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.maxParticles = max;
        main.gravityModifier = gravity;
        main.startSpeed = 0f;
        var emission = ps.emission;
        emission.enabled = false;
        var shape = ps.shape;
        shape.enabled = false;
        var sol = ps.sizeOverLifetime;
        sol.enabled = true;
        sol.size = new ParticleSystem.MinMaxCurve(1f, size);
        var col = ps.colorOverLifetime;
        col.enabled = true;
        col.color = new ParticleSystem.MinMaxGradient(colour);
        var r = go.GetComponent<ParticleSystemRenderer>();
        r.sharedMaterial = mat;
        r.renderMode = stretched ? ParticleSystemRenderMode.Stretch : ParticleSystemRenderMode.Billboard;
        if (stretched) { r.velocityScale = 0.06f; r.lengthScale = 1.5f; }
        r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        r.receiveShadows = false;
        r.alignment = ParticleSystemRenderSpace.View;
        ps.Play();
        return ps;
    }

    private static AnimationCurve Grow(float from, float to) => AnimationCurve.EaseInOut(0f, from, 1f, to);

    private static Gradient FadeOut(float startAlpha)
    {
        var g = new Gradient();
        g.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                  new[] { new GradientAlphaKey(startAlpha, 0f), new GradientAlphaKey(startAlpha * 0.7f, 0.5f), new GradientAlphaKey(0f, 1f) });
        return g;
    }

    private static Gradient FadeInOut(float peak)
    {
        var g = new Gradient();
        g.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                  new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(peak, 0.12f), new GradientAlphaKey(peak * 0.5f, 0.6f), new GradientAlphaKey(0f, 1f) });
        return g;
    }
}
