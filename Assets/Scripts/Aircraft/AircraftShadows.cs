using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// The ground shadow of every aircraft, full-detail or stand-in, in every camera and pipeline: one instance of one quad,
/// 120 per draw call, all types together. It lies where the sun's ray through the aircraft meets the ground, so it moves
/// away from the aircraft as that climbs; it also grows a little, gets softer and paler with the altitude, narrows with the
/// bank, and is fainter for a see-through Ho 229. An aircraft that is not drawn (undetected stealth) has none.
///
/// Presentation only: no collider, light or shadow map; the aircraft's own shadow casting is switched off because it would be
/// a second shadow (and only ever existed close to the World Explorer's camera).
/// </summary>
[DefaultExecutionOrder(2200)] // after the units moved and AdaptiveStandIns
[AddComponentMenu("")]
public sealed class AircraftShadows : MonoBehaviour
{
    private const int MaxPerDraw = 120; // forcemaxcount in the shader
    private const float SampleSeconds = 0.15f;
    /// <summary>World length of the silhouettes' distance field on either side of the outline (AircraftShadowBuilder).</summary>
    public const float FieldWidth = 0.22f;
    public const float Strength = 0.85f, CloakedStrength = 0.5f;

    /// <summary>Where one aircraft's shadow lies; kept by its flight so that the ground is not asked every frame.</summary>
    public struct Ground
    {
        public bool known;
        public Vector3 point, normal;
        public float next;
    }

    private static AircraftShadows instance;
    private readonly List<Matrix4x4> matrices = new List<Matrix4x4>(256);
    private Mesh quad;
    private Material material;
    private int warmUps;

    /// <summary>Shadows drawn in the last frame.</summary>
    public static int Drawn { get; private set; }
    public static bool Enabled = true;
    public static bool Available => instance != null;
    internal static IReadOnlyList<Matrix4x4> Matrices => instance != null ? instance.matrices : null;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetForPlaySession()
    {
        instance = null;
        Drawn = 0;
        Enabled = true;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Create()
    {
        if (instance != null) return;
        AircraftCatalog c = AircraftCatalog.Load();
        if (c == null || c.shadowMaterial == null) return;
        var go = new GameObject("Aircraft Shadows");
        DontDestroyOnLoad(go);
        instance = go.AddComponent<AircraftShadows>();
        instance.material = c.shadowMaterial;
        instance.quad = BuildQuad();
    }

    private static Mesh BuildQuad()
    {
        var m = new Mesh
        {
            name = "Aircraft Shadow",
            vertices = new[] { new Vector3(-0.5f, 0f, -0.5f), new Vector3(-0.5f, 0f, 0.5f), new Vector3(0.5f, 0f, 0.5f), new Vector3(0.5f, 0f, -0.5f) },
            triangles = new[] { 0, 1, 2, 0, 2, 3 },
        };
        m.UploadMeshData(true);
        return m;
    }

    private void OnDestroy()
    {
        if (quad != null) Destroy(quad);
        if (instance == this) instance = null;
    }

    private void LateUpdate()
    {
        matrices.Clear();
        if (warmUps < 3)
        {
            // Builds the shader program while the scene is loading instead of at the first take-off (WebGL waits for it).
            warmUps++;
            matrices.Add(Matrix4x4.Translate(AdaptiveStandIns.WarmUpPosition));
            Draw();
            matrices.Clear();
        }

        if (Enabled) Collect();
        Drawn = matrices.Count;
        if (Drawn > 0) Draw();
    }

    private void Collect()
    {
        // The camera, the sun and the time are read once per frame, not once per aircraft.
        AircraftView view = AircraftView.Now();
        if (!view.valid) return;
        Vector3 sun = SunDirection();
        float now = Time.time;
        IReadOnlyList<GroundUnit> all = UnitRegistry.All;
        for (int i = 0; i < all.Count; i++)
        {
            GroundUnit u = all[i];
            if (u == null || u.Flight == null || !u.IsAlive) continue;
            if (TryPlace(u.Flight, sun, view, now, out Matrix4x4 m)) matrices.Add(m);
        }
    }

    /// <summary>Down along the sunlight; never flatter than about 24 degrees.</summary>
    public static Vector3 SunDirection()
    {
        Light sun = RenderSettings.sun;
        if (sun == null) return Vector3.down;
        Vector3 d = sun.transform.forward;
        if (d.y > -0.4f) d.y = -0.4f;
        return d.normalized;
    }

    private static bool TryPlace(AircraftFlight f, Vector3 sun, in AircraftView view, float now, out Matrix4x4 m)
    {
        m = default;
        AircraftCatalog.Entry shape = f.ShadowShape;
        if (shape == null) return false;
        Vector3 p = f.Position;
        ref Ground g = ref f.ShadowGround;
        float below = g.known ? p.y - HeightAt(g, p.x, p.z) : f.Altitude;
        Vector3 at = p + sun * (Mathf.Max(0f, below) / -sun.y);
        // off screen first: it is the cheaper question, and most aircraft of a large battle are answered by it
        if (!view.IsWorthDrawing(at, shape.shadowSize * 0.5f) || !f.IsModelShown) return false;
        if (!g.known || now >= g.next || (at - g.point).sqrMagnitude > 9f)
        {
            g.known = true;
            g.next = now + SampleSeconds * (0.8f + 0.4f * Mathf.Repeat(f.Phase, 1f)); // spread over the frames
            if (GroundNavigation.TrySampleGround(at, out float h, out Vector3 n))
            {
                g.point = new Vector3(at.x, h, at.z);
                g.normal = n.y > 0.3f ? n : Vector3.up;
            }
            else
            {
                g.point = new Vector3(at.x, p.y - f.Altitude, at.z);
                g.normal = Vector3.up;
            }

            if (f.TryLaunchFloor(at, out float floor, out Vector3 up) && floor > g.point.y)
            {
                g.point.y = floor;
                g.normal = up;
            }
        }

        // where the ray meets the plane of the ground there
        float down = Vector3.Dot(g.normal, sun);
        float along = Mathf.Max(0f, down < -0.05f ? Vector3.Dot(g.normal, g.point - p) / down : (p.y - g.point.y) / -sun.y);
        m = Shape(shape, p + sun * along, g.normal, f.Yaw, f.Bank, f.Pitch, along * -sun.y, f.VisualScale, f.Opacity);
        return true;
    }

    private static float HeightAt(in Ground g, float x, float z) =>
        g.point.y - (g.normal.x * (x - g.point.x) + g.normal.z * (z - g.point.z)) / g.normal.y;

    /// <summary>The instance of one shadow. Pure.</summary>
    public static Matrix4x4 Shape(AircraftCatalog.Entry shape, Vector3 at, Vector3 normal, float yaw, float bank, float pitch, float height, float scale, float opacity)
    {
        Quaternion r = Tilt(normal) * Turn(yaw);
        float size = shape.shadowSize * scale * (1f + 0.03f * Mathf.Min(height, 6f));
        Vector3 x = r * Vector3.right * (size * Mathf.Max(0.3f, Mathf.Cos(bank * Mathf.Deg2Rad)));
        Vector3 z = r * Vector3.forward * (size * Mathf.Max(0.5f, Mathf.Cos(pitch * Mathf.Deg2Rad)));
        float soft = Mathf.Clamp((0.012f + 0.018f * height) / FieldWidth, 0.04f, 0.45f);
        float strength = Strength / (1f + 0.04f * Mathf.Max(0f, height)) * Mathf.Lerp(CloakedStrength, 1f, Mathf.InverseLerp(AircraftFlight.CloakedOpacity, 1f, opacity));
        float lift = Mathf.Clamp(0.7f * height - 0.1f, 0.02f, 0.45f); // never as high as the aircraft: it must not darken itself
        at += normal * 0.015f;
        return new Matrix4x4(x, new Vector4(shape.shadowCell + lift, soft, strength, 0f), z, new Vector4(at.x, at.y, at.z, 1f));
    }

    /// <summary>Quaternion.Euler(0, <paramref name="yaw"/>, 0), worked out here instead of in the engine.</summary>
    private static Quaternion Turn(float yaw)
    {
        float half = yaw * 0.5f * Mathf.Deg2Rad;
        return new Quaternion(0f, Mathf.Sin(half), 0f, Mathf.Cos(half));
    }

    /// <summary>Quaternion.FromToRotation(Vector3.up, <paramref name="normal"/>) for a ground normal (never pointing down).</summary>
    private static Quaternion Tilt(Vector3 normal)
    {
        float length = normal.magnitude;
        if (length < 1e-6f) return Quaternion.identity;
        Vector3 n = normal / length;
        // half-way rotation: axis up x n, angle between them
        var q = new Quaternion(n.z, 0f, -n.x, 1f + n.y);
        float size = Mathf.Sqrt(q.x * q.x + q.z * q.z + q.w * q.w);
        return size < 1e-6f ? Quaternion.identity : new Quaternion(q.x / size, 0f, q.z / size, q.w / size);
    }

    private void Draw()
    {
        var rp = new RenderParams(material)
        {
            shadowCastingMode = ShadowCastingMode.Off,
            receiveShadows = false,
            lightProbeUsage = LightProbeUsage.Off,
            worldBounds = new Bounds(Vector3.zero, new Vector3(4000f, 2000f, 4000f)),
        };
        for (int from = 0; from < matrices.Count; from += MaxPerDraw)
            Graphics.RenderMeshInstanced(rp, quad, 0, matrices, Mathf.Min(MaxPerDraw, matrices.Count - from), from);
    }
}
