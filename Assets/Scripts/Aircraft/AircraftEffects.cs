using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Bombs and gun lines of every aircraft. VISUAL ONLY: no damage, no ammunition, no physics. A damage-carrying bomb is a
/// CombatProjectile that asks to be drawn here; the other bombs of a stick live only here.
///
/// Pooled by construction: falling bombs are entries of one reused list, all bombs of a size are drawn as instances of one
/// mesh, and all gun lines are rebuilt into one mesh per frame. No object is created or destroyed per bomb, line or attack.
/// What is off screen or smaller than a pixel or two is never added (CombatEffects.IsWorthDrawing).
/// </summary>
public static class AircraftEffects
{
    public const int MaxFallingBombs = 2000, MaxGunLines = 2000;
    /// <summary>Explosions of visual-only bombs per step; the rest just disappear into the smoke of the others.</summary>
    public const int MaxBombPuffsPerStep = 8;
    private const int MaxPerDraw = 120; // the stand-in shader's one batch size

    private struct Falling
    {
        public Vector3 position, velocity;
        public float gravity, left;
    }

    private struct Line
    {
        public Vector3 from, to;
        public float phase;
    }

    private static readonly List<Falling> falling = new List<Falling>(256);
    private static readonly List<Line> lines = new List<Line>(128);
    private static readonly List<Matrix4x4> small = new List<Matrix4x4>(256), large = new List<Matrix4x4>(32);
    private static AircraftEffectsHost host;

    /// <summary>Visual-only bombs in the air.</summary>
    public static int FallingBombs => falling.Count;
    /// <summary>Gun lines shown in the last step (two per attacking aircraft).</summary>
    public static int GunLines => lines.Count;
    public static int BombsDrawn => small.Count + large.Count;
    public static int BombsDropped { get; private set; }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    public static void Clear()
    {
        falling.Clear();
        lines.Clear();
        small.Clear();
        large.Clear();
        BombsDropped = 0;
    }

    /// <summary>Start of a step: the falling bombs move on; what is drawn is collected afresh.</summary>
    internal static void BeginStep(float deltaSeconds)
    {
        lines.Clear();
        small.Clear();
        large.Clear();
        int puffs = 0;
        for (int i = falling.Count - 1; i >= 0; i--)
        {
            Falling b = falling[i];
            b.left -= deltaSeconds;
            if (b.left <= 0f)
            {
                if (puffs < MaxBombPuffsPerStep) { puffs++; CombatEffects.BombPuff(b.position, 0.3f); }
                falling[i] = falling[falling.Count - 1];
                falling.RemoveAt(falling.Count - 1);
                continue;
            }

            b.velocity.y -= b.gravity * deltaSeconds;
            b.position += b.velocity * deltaSeconds;
            falling[i] = b;
            AddBomb(b.position, b.velocity, AircraftVisuals.SmallBombLength);
        }
    }

    /// <summary>One visual-only bomb, released at <paramref name="from"/>, carried on by the aircraft's speed and spread round the target.</summary>
    internal static void DropBomb(Vector3 from, Vector3 aircraftVelocity, Vector3 target, float fastest)
    {
        BombsDropped++;
        if (!Application.isPlaying || falling.Count >= MaxFallingBombs || !CombatEffects.IsWorthDrawing(from, AircraftVisuals.SmallBombLength * 2f)) return;
        const float seconds = AircraftVisuals.SmallFallSeconds;
        Vector2 spread = Random.insideUnitCircle * 0.7f;
        Vector3 flat = (target + new Vector3(spread.x, 0f, spread.y) - from) / seconds;
        flat.y = 0f;
        flat = Vector3.ClampMagnitude(Vector3.Lerp(flat, new Vector3(aircraftVelocity.x, 0f, aircraftVelocity.z) * 0.6f, 0.25f), fastest);
        float drop = Mathf.Max(0.5f, from.y - target.y);
        falling.Add(new Falling { position = from, velocity = flat, gravity = 2f * drop / (seconds * seconds), left = seconds });
        EnsureHost();
    }

    /// <summary>Adds one bomb to this step's picture.</summary>
    internal static void AddBomb(Vector3 position, Vector3 velocity, float length)
    {
        if (!Application.isPlaying || !CombatEffects.IsWorthDrawing(position, length)) return;
        Quaternion r = velocity.sqrMagnitude > 1e-6f ? Quaternion.LookRotation(velocity) : Quaternion.identity;
        (length > 0.3f ? large : small).Add(Matrix4x4.TRS(position, r, Vector3.one * length));
        EnsureHost();
    }

    /// <summary>The two gun lines of an aircraft attacking another one, for this step.</summary>
    internal static void ShowGunLines(GroundUnit u)
    {
        AircraftFlight f = u.Flight;
        // An aircraft the player cannot see does not give itself away.
        if (u.OwnerId != BaseController.PlayerOwnerId && (!StealthDetection.CanTarget(BaseController.PlayerOwnerId, u) || !FogOfWar.IsVisible(f.Position))) return;
        if (lines.Count + 2 > MaxGunLines) return;
        for (int side = 0; side < 2; side++)
            lines.Add(new Line { from = f.GunPoint(side), to = f.GunLineTarget + f.Attitude * Vector3.right * (side == 0 ? -0.05f : 0.05f), phase = f.Phase + side * 0.37f });
        EnsureHost();
    }

    private static void EnsureHost()
    {
        if (host != null || !Application.isPlaying) return;
        var go = new GameObject("Aircraft Effects");
        Object.DontDestroyOnLoad(go);
        host = go.AddComponent<AircraftEffectsHost>();
    }

    /// <summary>Draws what the last step collected.</summary>
    [AddComponentMenu("")]
    private sealed class AircraftEffectsHost : MonoBehaviour
    {
        private static readonly Bounds Everywhere = new Bounds(Vector3.zero, new Vector3(4000f, 2000f, 4000f));
        private readonly List<Vector3> vertices = new List<Vector3>(2048);
        private readonly List<Color32> colours = new List<Color32>(2048);
        private readonly List<Vector2> uvs = new List<Vector2>(2048);
        private readonly List<int> triangles = new List<int>(4096);
        private Mesh bomb, lineMesh;
        private Material bombMaterial, lineMaterial;
        private MaterialPropertyBlock block;
        private bool hadLines;

        private void Awake()
        {
            StandInCatalogue c = Resources.Load<StandInCatalogue>(StandInCatalogue.ResourcePath);
            bombMaterial = c != null ? c.standInMaterial : null; // instanced, coloured by its vertices, already warmed up
            CombatEffectsSettings s = CombatEffectsSettings.Load();
            lineMaterial = s != null ? s.smoke : null; // alpha-blended: visible on snow and on dark ground
            bomb = BuildBomb();
            lineMesh = new Mesh { name = "Aircraft Gun Lines" };
            lineMesh.MarkDynamic();
            block = new MaterialPropertyBlock();
            block.SetFloat("_Tint", 1f);
        }

        private void OnDestroy()
        {
            Destroy(bomb);
            Destroy(lineMesh);
        }

        private void LateUpdate()
        {
            DrawBombs(small);
            DrawBombs(large);
            DrawLines();
        }

        private void DrawBombs(List<Matrix4x4> at)
        {
            if (bombMaterial == null || at.Count == 0) return;
            var rp = new RenderParams(bombMaterial) { matProps = block, shadowCastingMode = ShadowCastingMode.Off, receiveShadows = false, worldBounds = Everywhere };
            for (int i = 0; i < at.Count; i += MaxPerDraw) Graphics.RenderMeshInstanced(rp, bomb, 0, at, Mathf.Min(MaxPerDraw, at.Count - i), i);
        }

        private void DrawLines()
        {
            if (lineMaterial == null || (lines.Count == 0 && !hadLines)) return;
            AircraftView view = AircraftView.Now(); // the camera, read once for all lines
            if (!view.valid) return;
            hadLines = lines.Count > 0;
            vertices.Clear();
            colours.Clear();
            uvs.Clear();
            triangles.Clear();
            Vector3 look = view.forward;
            bool orthographic = view.orthographic;
            float time = Time.time;
            float perPixel = orthographic ? 2f * view.orthographicSize / view.pixelHeight : 0f;
            float perspectivePixel = 2f * view.tanHalfFieldOfView / view.pixelHeight;
            for (int i = 0; i < lines.Count; i++)
            {
                Line l = lines[i];
                Vector3 along = l.to - l.from;
                float d = along.magnitude;
                if (d < 0.05f || !view.IsWorthDrawing((l.from + l.to) * 0.5f, d)) continue;
                along /= d;
                float pixel = orthographic ? perPixel : Vector3.Dot(l.from - view.position, look) * perspectivePixel;
                Vector3 side = Vector3.Cross(along, look).normalized * Mathf.Max(0.022f, 0.9f * pixel);
                Quad(l.from, l.to, side * 0.55f, new Color32(255, 196, 70, 120), new Color32(255, 226, 130, 90)); // the line itself
                const int dashes = 4;
                float length = Mathf.Min(0.75f, d * 0.22f);
                for (int k = 0; k < dashes; k++) // bright rounds running along it
                {
                    float a = Mathf.Repeat(time * 14f / d + (k + l.phase) / dashes, 1f) * (d + length) - length;
                    float b = Mathf.Min(d, a + length);
                    a = Mathf.Max(0f, a);
                    if (b > a) Quad(l.from + along * a, l.from + along * b, side, new Color32(255, 150, 30, 190), new Color32(255, 244, 190, 255));
                }
            }

            lineMesh.Clear();
            if (vertices.Count == 0) return;
            lineMesh.indexFormat = vertices.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16;
            lineMesh.SetVertices(vertices);
            lineMesh.SetColors(colours);
            lineMesh.SetUVs(0, uvs);
            lineMesh.SetTriangles(triangles, 0, false);
            lineMesh.bounds = Everywhere;
            Graphics.RenderMesh(new RenderParams(lineMaterial) { shadowCastingMode = ShadowCastingMode.Off, receiveShadows = false, worldBounds = Everywhere }, lineMesh, 0, Matrix4x4.identity);
        }

        private void Quad(Vector3 a, Vector3 b, Vector3 side, Color32 tail, Color32 head)
        {
            int n = vertices.Count;
            vertices.Add(a - side); vertices.Add(a + side); vertices.Add(b + side); vertices.Add(b - side);
            colours.Add(tail); colours.Add(tail); colours.Add(head); colours.Add(head);
            for (int i = 0; i < 4; i++) uvs.Add(new Vector2(0.5f, 0.5f)); // the opaque middle of the soft sprite
            triangles.Add(n); triangles.Add(n + 1); triangles.Add(n + 2);
            triangles.Add(n); triangles.Add(n + 2); triangles.Add(n + 3);
        }

        /// <summary>A silver bomb, one unit long, nose along +Z: a turned body and four fins.</summary>
        private static Mesh BuildBomb()
        {
            const int around = 8;
            var profile = new[] { new Vector2(0.5f, 0f), new Vector2(0.42f, 0.09f), new Vector2(0.25f, 0.155f), new Vector2(-0.08f, 0.16f), new Vector2(-0.34f, 0.07f), new Vector2(-0.5f, 0.045f) };
            var p = new List<Vector3>();
            var n = new List<Vector3>();
            var t = new List<int>();
            for (int i = 0; i < profile.Length; i++)
            for (int k = 0; k < around; k++)
            {
                float a = k * Mathf.PI * 2f / around;
                var radial = new Vector3(Mathf.Cos(a), Mathf.Sin(a), 0f);
                p.Add(radial * profile[i].y + Vector3.forward * profile[i].x);
                n.Add((radial + Vector3.forward * (i == 0 ? 3f : i < 3 ? 0.5f : i > 3 ? -0.35f : 0f)).normalized);
                if (i == 0) continue;
                int q = (i - 1) * around + k, r = (i - 1) * around + (k + 1) % around;
                t.AddRange(new[] { q, q + around, r, r, q + around, r + around });
            }

            for (int k = 0; k < 4; k++)
            {
                Quaternion turned = Quaternion.Euler(0f, 0f, 45f + 90f * k);
                int b = p.Count;
                p.Add(turned * new Vector3(0.04f, 0f, -0.28f)); p.Add(turned * new Vector3(0.2f, 0f, -0.4f));
                p.Add(turned * new Vector3(0.2f, 0f, -0.52f)); p.Add(turned * new Vector3(0.04f, 0f, -0.52f));
                for (int i = 0; i < 4; i++) n.Add(turned * Vector3.up);
                t.AddRange(new[] { b, b + 1, b + 2, b, b + 2, b + 3 });
            }

            var c = new Color32[p.Count];
            var s = new Vector2[p.Count];
            for (int i = 0; i < c.Length; i++) { c[i] = new Color32(206, 212, 220, 90); s[i] = new Vector2(0.62f, 1f); } // rgb, metallic; smoothness, occlusion
            var m = new Mesh { name = "Aircraft Bomb", vertices = p.ToArray(), normals = n.ToArray(), colors32 = c, uv = s, triangles = t.ToArray() };
            m.UploadMeshData(true);
            return m;
        }
    }
}
