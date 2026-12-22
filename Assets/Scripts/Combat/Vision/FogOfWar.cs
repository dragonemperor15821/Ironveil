using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

/// <summary>Kind of a friendly vision source.</summary>
public enum VisionSourceKind
{
    /// <summary>A player base without a Sight Tower (local vision).</summary>
    Base,
    /// <summary>A player base with a Sight Tower L1.</summary>
    SightTowerL1,
    /// <summary>A player base with a Sight Tower L2.</summary>
    SightTowerL2,
    /// <summary>A friendly ground troop (its own sight range).</summary>
    Troop,
    /// <summary>An enemy base being revealed by friendly vision: its whole footprint is lit (never a scouting source).</summary>
    RevealedFootprint,
    /// <summary>Temporary combat reveal of an enemy base that fired (CombatReveal; never a scouting source).</summary>
    CombatReveal,
}

/// <summary>One circle of light in the fog (world XZ).</summary>
public struct VisionCircle
{
    public Vector3 centre;
    public float radius;
    public VisionSourceKind kind;
    public Object owner;
}

/// <summary>
/// Combat Visuals Stage 3 (2026-12-09): battlefield fog of war and friendly vision (approved values).
///
/// Vision sources (full circles, world XZ, measured from the source centre; several sources combine):
///   - player base without a Sight Tower ......... 12 units
///   - player base with Sight Tower L1 ........... 30 units
///   - player base with Sight Tower L2 ........... 45 units (the tower's left / right sweep stays visual only)
///   - Detector (radar) on a player base ........ +10 on that base's own radius above (22 / 40 / 55; approved 2026-12-18)
///   - friendly ground troop ..................... its own UnitDefinition sight range (5 - 17, unchanged)
/// Enemy bases never give friendly vision.
///
/// Two states: a point is visible (inside any circle) or dark. Nothing is remembered: leaving vision makes it dark again.
///
/// Enemy bases: a base becomes fully visible (EnemyBaseConcealment reveal source <see cref="VisionToken"/>) as soon as any
/// part of its footprint (radius <see cref="EnemyBaseConcealment.FootprintRadius"/>) is inside a friendly vision circle;
/// its whole footprint is then lit too. A Jammer keeps it concealed (EnemyBaseConcealment rule). Combat reveal
/// (CombatReveal) is a separate, temporary source with its own token: it never counts as Sight Tower / troop vision.
///
/// Rendering: a top-down R8 visibility texture (<see cref="Resolution"/>²) over the terrain, rebuilt on the CPU every
/// <see cref="UpdateInterval"/> s (only the area touched by circles is cleared / stamped), and one full-screen pass per game
/// camera (FogOfWarPass) that darkens every opaque surface outside vision. Transparent effects draw after it.
/// </summary>
public static class FogOfWar
{
    public const float BaseVisionRadius = 12f;
    public const float SightTowerL1Radius = 30f;
    public const float SightTowerL2Radius = 45f;
    /// <summary>Added to the vision radius of the player base a Detector (radar) stands on (approved 2026-12-18).</summary>
    public const float DetectorBonusRadius = 10f;
    /// <summary>Width of the soft vision edge (world units, centred on the radius).</summary>
    public const float EdgeWidth = 2f;
    public const int Resolution = 1024;
    public const float UpdateInterval = 0.1f;
    /// <summary>Colour factor of a dark (unseen) surface.</summary>
    public static readonly Color DarkColour = new Color(0.22f, 0.24f, 0.30f, 1f);

    /// <summary>Reveal source used for enemy bases seen by friendly vision (separate from combat reveal).</summary>
    public static readonly object VisionToken = new object();

    private static readonly List<VisionCircle> circles = new List<VisionCircle>(128);
    private static readonly List<BaseController> playerBases = new List<BaseController>(8);
    private static readonly Dictionary<BaseController, int> sightLevelCache = new Dictionary<BaseController, int>();
    private static readonly Dictionary<BaseController, bool> detectorCache = new Dictionary<BaseController, bool>();
    private static readonly Dictionary<BaseController, int> sightLevelVersion = new Dictionary<BaseController, int>();
    private static byte[] buffer;
    private static Texture2D texture;
    private static Rect worldRect = new Rect(-500f, -500f, 1000f, 1000f);
    private static RectInt dirty;
    private static bool hasDirty;
    private static float nextBaseScan = -1f;
    private static float clock;
    private static int recomputes;

    /// <summary>When false the fog is not drawn (vision and enemy base reveals keep working).</summary>
    public static bool Enabled = true;

    public static readonly int FogTexId = Shader.PropertyToID("_IronveilFogTex");
    public static readonly int FogRectId = Shader.PropertyToID("_IronveilFogRect");
    public static readonly int FogColourId = Shader.PropertyToID("_IronveilFogColour");

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetForPlaySession()
    {
        circles.Clear();
        playerBases.Clear();
        sightLevelCache.Clear();
        detectorCache.Clear();
        sightLevelVersion.Clear();
        hasDirty = false;
        nextBaseScan = -1f;
        clock = 0f;
        recomputes = 0;
        Enabled = true;
        if (buffer != null) System.Array.Clear(buffer, 0, buffer.Length);
    }

    /// <summary>Current light circles (friendly vision, lit revealed footprints, combat reveals).</summary>
    public static IReadOnlyList<VisionCircle> Circles => circles;
    public static Texture2D Texture => texture;
    public static Rect WorldRect => worldRect;
    public static int Recomputes => recomputes;

    /// <summary>Vision radius of a player base with the given Sight Tower level (0 = none).</summary>
    public static float BaseRadiusFor(int sightTowerLevel) =>
        sightTowerLevel >= 2 ? SightTowerL2Radius : sightTowerLevel == 1 ? SightTowerL1Radius : BaseVisionRadius;

    /// <summary>Vision radius of a player base with the given Sight Tower level and, when built, its Detector's bonus.</summary>
    public static float BaseRadiusFor(int sightTowerLevel, bool hasDetector) =>
        BaseRadiusFor(sightTowerLevel) + (hasDetector ? DetectorBonusRadius : 0f);

    public static VisionSourceKind BaseKindFor(int sightTowerLevel) =>
        sightTowerLevel >= 2 ? VisionSourceKind.SightTowerL2 : sightTowerLevel == 1 ? VisionSourceKind.SightTowerL1 : VisionSourceKind.Base;

    /// <summary>True for the kinds that are friendly scouting vision (they reveal enemy bases).</summary>
    public static bool IsScoutingVision(VisionSourceKind k) =>
        k == VisionSourceKind.Base || k == VisionSourceKind.SightTowerL1 || k == VisionSourceKind.SightTowerL2 || k == VisionSourceKind.Troop;

    /// <summary>Starts the play-mode host (fog texture updates and the render pass). No-op outside play mode.</summary>
    public static void EnsureRunning() => FogOfWarHost.EnsureRunning();

    /// <summary>True when <paramref name="position"/> is inside any light circle (exact, without the soft edge).</summary>
    public static bool IsVisible(Vector3 position)
    {
        for (int i = 0; i < circles.Count; i++)
        {
            VisionCircle c = circles[i];
            if (FlatDistance(c.centre, position) <= c.radius) return true;
        }

        return false;
    }

    /// <summary>Visibility 0..1 from the fog texture data at <paramref name="position"/> (0 outside the mapped world).</summary>
    public static float SampleVisibility(Vector3 position)
    {
        if (buffer == null) return 0f;
        float u = (position.x - worldRect.xMin) / worldRect.width;
        float v = (position.z - worldRect.yMin) / worldRect.height;
        if (u < 0f || v < 0f || u > 1f || v > 1f) return 0f;
        int x = Mathf.Clamp((int)(u * Resolution), 0, Resolution - 1);
        int y = Mathf.Clamp((int)(v * Resolution), 0, Resolution - 1);
        return buffer[y * Resolution + x] / 255f;
    }

    /// <summary>Visibility of an enemy base for the player through friendly vision (any part of its footprint in a scouting circle).</summary>
    public static bool FootprintInVision(Vector3 baseCentre, float footprintRadius, List<VisionCircle> scouting)
    {
        for (int i = 0; i < scouting.Count; i++)
        {
            VisionCircle c = scouting[i];
            if (FlatDistance(c.centre, baseCentre) <= c.radius + footprintRadius) return true;
        }

        return false;
    }

    private static readonly List<VisionCircle> scoutingScratch = new List<VisionCircle>(128);

    /// <summary>
    /// Rebuilds the vision: friendly sources, enemy base reveals, combat reveal circles, and the fog texture. Called by the
    /// host every <see cref="UpdateInterval"/> s; tests call it directly (edit mode included).
    /// </summary>
    public static void Recompute()
    {
        recomputes++;
        clock = Application.isPlaying ? Time.unscaledTime : clock + UpdateInterval;
        if (clock >= nextBaseScan || !Application.isPlaying)
        {
            ScanPlayerBases();
            nextBaseScan = clock + 1f;
        }

        circles.Clear();
        scoutingScratch.Clear();

        // Player bases (Home Base and any captured base).
        for (int i = playerBases.Count - 1; i >= 0; i--)
        {
            BaseController b = playerBases[i];
            if (b == null || !b.isActiveAndEnabled || !b.IsPlayerOwned) { playerBases.RemoveAt(i); continue; }
            ReadInstallations(b, out int level, out bool hasDetector);
            Add(scoutingScratch, b.transform.position, BaseRadiusFor(level, hasDetector), BaseKindFor(level), b);
        }

        // Friendly ground troops: their own sight range.
        IReadOnlyList<GroundUnit> units = UnitRegistry.All;
        for (int i = 0; i < units.Count; i++)
        {
            GroundUnit u = units[i];
            if (u == null || !u.isActiveAndEnabled || u.OwnerId != BaseController.PlayerOwnerId || !u.IsAlive) continue;
            UnitDefinition d = u.Definition;
            if (d == null || !(d.SightRangeUnity > 0f)) continue;
            Add(scoutingScratch, u.transform.position, d.SightRangeUnity, VisionSourceKind.Troop, u);
        }

        circles.AddRange(scoutingScratch);

        // Enemy bases: fully visible once any part of the footprint is in friendly vision (Jammers veto in the concealment).
        IReadOnlyList<EnemyBaseConcealment> enemies = EnemyBaseConcealment.All;
        for (int i = 0; i < enemies.Count; i++)
        {
            EnemyBaseConcealment c = enemies[i];
            if (c == null || c.Controller == null) continue;
            Vector3 centre = c.Controller.transform.position;
            bool seen = FootprintInVision(centre, c.FootprintRadius, scoutingScratch);
            c.SetRevealed(VisionToken, seen);
            if (seen && c.IsVisibleToPlayer)
                Add(circles, centre, c.FootprintRadius + EdgeWidth * 0.5f, VisionSourceKind.RevealedFootprint, c.Controller);
        }

        // Temporary combat reveals (never scouting vision; a jammed base lights nothing).
        CombatReveal.AppendCircles(circles);

        Stamp();
    }

    private static void Add(List<VisionCircle> list, Vector3 centre, float radius, VisionSourceKind kind, Object owner)
    {
        list.Add(new VisionCircle { centre = centre, radius = radius, kind = kind, owner = owner });
    }

    private static void ScanPlayerBases()
    {
        playerBases.Clear();
        foreach (BaseController b in Object.FindObjectsByType<BaseController>(FindObjectsInactive.Exclude))
        {
            if (b != null && b.IsPlayerOwned) playerBases.Add(b);
        }

        UpdateWorldRect();
    }

    /// <summary>Forces the next Recompute to rescan the player's bases (ownership changed, a base was generated).</summary>
    public static void InvalidateBases() => nextBaseScan = -1f;

    /// <summary>
    /// The base's Sight Tower level and whether its Detector stands (both installations), cached until any building slot
    /// changes (BuildingSlot.OccupancyVersion: construction, upgrade, removal).
    /// </summary>
    internal static void ReadInstallations(BaseController b, out int sightLevel, out bool hasDetector)
    {
        int version = BuildingSlot.OccupancyVersion;
        if (sightLevelVersion.TryGetValue(b, out int v) && v == version && sightLevelCache.TryGetValue(b, out sightLevel) &&
            detectorCache.TryGetValue(b, out hasDetector)) return;
        sightLevel = Mathf.Max(0, BuildingUpgrades.CurrentLevel(b, BuildingType.SightTower));
        hasDetector = BuildingUpgrades.CurrentLevel(b, BuildingType.Detector) > BuildingUpgradeRules.NotBuiltLevel;
        sightLevelCache[b] = sightLevel;
        detectorCache[b] = hasDetector;
        sightLevelVersion[b] = version;
    }

    private static void UpdateWorldRect()
    {
        Terrain[] terrains = Terrain.activeTerrains;
        if (terrains == null || terrains.Length == 0) return;
        bool any = false;
        float minX = 0, minZ = 0, maxX = 0, maxZ = 0;
        foreach (Terrain t in terrains)
        {
            if (t == null || t.terrainData == null) continue;
            Vector3 p = t.GetPosition();
            Vector3 s = t.terrainData.size;
            if (!any) { minX = p.x; minZ = p.z; maxX = p.x + s.x; maxZ = p.z + s.z; any = true; }
            else
            {
                minX = Mathf.Min(minX, p.x); minZ = Mathf.Min(minZ, p.z);
                maxX = Mathf.Max(maxX, p.x + s.x); maxZ = Mathf.Max(maxZ, p.z + s.z);
            }
        }

        if (!any) return;
        var r = new Rect(minX, minZ, Mathf.Max(1f, maxX - minX), Mathf.Max(1f, maxZ - minZ));
        if (r != worldRect)
        {
            worldRect = r;
            if (buffer != null) System.Array.Clear(buffer, 0, buffer.Length);
            hasDirty = false;
        }
    }

    private static void EnsureTexture()
    {
        if (buffer == null) buffer = new byte[Resolution * Resolution];
        if (texture == null)
        {
            texture = new Texture2D(Resolution, Resolution, TextureFormat.R8, false, true)
            {
                name = "Ironveil Fog Of War",
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.DontSave,
            };
        }
    }

    private static void Stamp()
    {
        EnsureTexture();
        // Clear what the previous circles touched, then stamp the current circles (max-combine with a soft edge).
        if (hasDirty)
        {
            for (int y = dirty.yMin; y < dirty.yMax; y++) System.Array.Clear(buffer, y * Resolution + dirty.xMin, dirty.width);
        }

        float texelX = worldRect.width / Resolution;
        float texelZ = worldRect.height / Resolution;
        int minX = Resolution, minY = Resolution, maxX = -1, maxY = -1;
        for (int i = 0; i < circles.Count; i++)
        {
            VisionCircle c = circles[i];
            float outer = c.radius + EdgeWidth * 0.5f;
            int x0 = Mathf.Max(0, Mathf.FloorToInt((c.centre.x - outer - worldRect.xMin) / texelX));
            int x1 = Mathf.Min(Resolution - 1, Mathf.CeilToInt((c.centre.x + outer - worldRect.xMin) / texelX));
            int y0 = Mathf.Max(0, Mathf.FloorToInt((c.centre.z - outer - worldRect.yMin) / texelZ));
            int y1 = Mathf.Min(Resolution - 1, Mathf.CeilToInt((c.centre.z + outer - worldRect.yMin) / texelZ));
            if (x0 > x1 || y0 > y1) continue;
            minX = Mathf.Min(minX, x0); minY = Mathf.Min(minY, y0); maxX = Mathf.Max(maxX, x1); maxY = Mathf.Max(maxY, y1);
            float invEdge = 1f / EdgeWidth;
            for (int y = y0; y <= y1; y++)
            {
                float wz = worldRect.yMin + (y + 0.5f) * texelZ - c.centre.z;
                int row = y * Resolution;
                for (int x = x0; x <= x1; x++)
                {
                    float wx = worldRect.xMin + (x + 0.5f) * texelX - c.centre.x;
                    float d = Mathf.Sqrt(wx * wx + wz * wz);
                    float v = (outer - d) * invEdge;
                    if (v <= 0f) continue;
                    byte b = v >= 1f ? (byte)255 : (byte)(v * 255f);
                    if (b > buffer[row + x]) buffer[row + x] = b;
                }
            }
        }

        hasDirty = maxX >= minX;
        if (hasDirty) dirty = new RectInt(minX, minY, maxX - minX + 1, maxY - minY + 1);

        texture.SetPixelData(buffer, 0);
        texture.Apply(false, false);
        Shader.SetGlobalTexture(FogTexId, texture);
        Shader.SetGlobalVector(FogRectId, new Vector4(worldRect.xMin, worldRect.yMin, 1f / worldRect.width, 1f / worldRect.height));
        Shader.SetGlobalColor(FogColourId, DarkColour);
    }

    private static float FlatDistance(Vector3 a, Vector3 b)
    {
        float dx = a.x - b.x, dz = a.z - b.z;
        return Mathf.Sqrt(dx * dx + dz * dz);
    }
}

/// <summary>Play-mode host: steps combat reveal timers, rebuilds the fog, and injects the fog pass into game cameras.</summary>
[AddComponentMenu("")]
public sealed class FogOfWarHost : MonoBehaviour
{
    public const string HostName = "Fog Of War";
    private static FogOfWarHost instance;
    private FogOfWarPass pass;
    private Material material;
    private float accumulator;

    public static FogOfWarHost Instance => instance;
    /// <summary>Game cameras the fog pass was enqueued for since the host started (test evidence).</summary>
    public static int PassesEnqueued { get; private set; }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetForPlaySession()
    {
        instance = null;
        PassesEnqueued = 0;
    }

    public static void EnsureRunning()
    {
        if (instance != null || !Application.isPlaying) return;
        var go = new GameObject(HostName);
        DontDestroyOnLoad(go);
        instance = go.AddComponent<FogOfWarHost>();
    }

    private void OnEnable()
    {
        Shader shader = Resources.Load<Shader>("IronveilFogOfWar");
        if (shader != null && shader.isSupported)
        {
            material = new Material(shader) { hideFlags = HideFlags.DontSave };
            pass = new FogOfWarPass(material);
        }
        else
        {
            Debug.LogWarning("[FogOfWar] fog shader missing or unsupported: vision works, the fog is not drawn.");
        }

        RenderPipelineManager.beginCameraRendering += OnBeginCamera;
        FogOfWar.Recompute();
    }

    private void OnDisable()
    {
        RenderPipelineManager.beginCameraRendering -= OnBeginCamera;
        if (material != null) Destroy(material);
    }

    private void OnDestroy()
    {
        if (instance == this) instance = null;
    }

    private void Update()
    {
        CombatReveal.Tick(Time.deltaTime);
        accumulator += Time.deltaTime;
        if (accumulator >= FogOfWar.UpdateInterval)
        {
            accumulator = 0f;
            FogOfWar.Recompute();
        }
    }

    private void OnBeginCamera(ScriptableRenderContext context, Camera cam)
    {
        if (pass == null || !FogOfWar.Enabled || cam == null || cam.cameraType != CameraType.Game) return;
        UniversalAdditionalCameraData data = cam.GetUniversalAdditionalCameraData();
        if (data == null || data.scriptableRenderer == null || data.renderType == CameraRenderType.Overlay) return;
        data.scriptableRenderer.EnqueuePass(pass);
        PassesEnqueued++;
    }
}

/// <summary>The fog full-screen pass (Render Graph): darkens opaque surfaces outside vision, before transparents.</summary>
public sealed class FogOfWarPass : ScriptableRenderPass
{
    private readonly Material material;

    private sealed class PassData
    {
        internal Material material;
    }

    public FogOfWarPass(Material material)
    {
        this.material = material;
        renderPassEvent = RenderPassEvent.AfterRenderingSkybox;
        ConfigureInput(ScriptableRenderPassInput.Depth);
        profilingSampler = new ProfilingSampler("Ironveil Fog Of War");
    }

    public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
    {
        UniversalResourceData resources = frameData.Get<UniversalResourceData>();
        if (material == null || !resources.cameraDepthTexture.IsValid() || !resources.activeColorTexture.IsValid()) return;
        using (IRasterRenderGraphBuilder builder = renderGraph.AddRasterRenderPass<PassData>("Ironveil Fog Of War", out PassData data, profilingSampler))
        {
            data.material = material;
            builder.UseTexture(resources.cameraDepthTexture);
            builder.SetRenderAttachment(resources.activeColorTexture, 0, AccessFlags.ReadWrite);
            builder.SetRenderFunc(static (PassData d, RasterGraphContext ctx) =>
                ctx.cmd.DrawProcedural(Matrix4x4.identity, d.material, 0, MeshTopology.Triangles, 3));
        }
    }
}
