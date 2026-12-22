using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// SCRATCH PROTOTYPE (Phase 3B). Draws light stand-ins for objects the Phase 3A manager classified LOD 3 (and LOD 2), and
/// keeps their original renderers out of the picture meanwhile. Only follows the manager's tiers; never changes them.
///
/// Originals: each substituted object gets a LODGroup on a separate host object (nothing is added to the game object). LOD 0
/// is the original renderers, LOD 1 is empty; forcing one or the other shows or skips them. Renderer.enabled,
/// forceRenderingOff, materials, property blocks, layers, bounds, transforms and colliders are never written, so concealment,
/// wreck removal, hover and click tests see exactly what they saw before.
///
/// Stand-ins: Graphics.RenderMeshInstanced, one batch per mesh, level and look (normal / concealed), one material for all. An object is substituted only
/// while the manager calls it Visible and the game itself draws it; that is checked again every frame. Anything doubtful
/// (destroyed Flak, unknown mesh, anything but an aircraft under a perspective camera, a see-through Ho 229) keeps its original.
/// </summary>
[DefaultExecutionOrder(2100)] // after AdaptiveRenderingManager
public sealed class AdaptiveStandIns : MonoBehaviour
{
    public enum Mode { Off, Lod3, Lod3AndLod2 }

    /// <summary>New LODGroups per frame; the remaining objects simply keep their original a little longer.</summary>
    private const int MaxNewGroupsPerFrame = 48;
    /// <summary>Instances per draw; the same number as forcemaxcount in the shaders, so no batch size ever needs a new program.</summary>
    private const int MaxPerDraw = 120;
    /// <summary>The first frames after the scene loads draw one stand-in out of sight; more than one in case a frame is not rendered.</summary>
    private const int WarmUpFrames = 3;
    /// <summary>Far below the world: beyond the far plane of every camera.</summary>
    internal static readonly Vector3 WarmUpPosition = new Vector3(0f, -100000f, 0f);
    /// <summary>Parts smaller than this share of the object are left out of an LOD 3 stand-in.</summary>
    private const float SmallPart = 0.3f;

    private sealed class Part
    {
        public MeshRenderer renderer;
        public int entry;
        public bool small;
        public Matrix4x4 matrix;
    }

    private sealed class Record
    {
        public Transform root;
        public AdaptiveObject source;
        public LODGroup group;
        public Part[] parts;
        public FlakHealth flak;
        public EnemyBaseConcealment concealment;
        public int shown, want, stamp;   // 0 = original, else 3 or 2
        public bool dark, moves;
    }

    private sealed class Batch
    {
        public Mesh mesh;
        public bool dark;
        public int triangles;
        public readonly List<Matrix4x4> still = new List<Matrix4x4>(64), moving = new List<Matrix4x4>(16);
    }

    public struct Stats
    {
        public int substituted, lod3, lod2, instances, batches, groups, skippedUnknown;
        public long triangles, originalTriangles;
        public float lastFrameMs, peakMs;
        public double totalMs;
        public int frames;
    }

    private static readonly int TintId = Shader.PropertyToID("_Tint");
    private static readonly List<MeshRenderer> buffer = new List<MeshRenderer>(32);

    private readonly Dictionary<Transform, Record> records = new Dictionary<Transform, Record>(1600);
    private readonly List<Record> active = new List<Record>(1600);
    private readonly Dictionary<Mesh, int> entryOf = new Dictionary<Mesh, int>();
    private readonly Dictionary<long, Batch> batches = new Dictionary<long, Batch>();
    private readonly List<Batch> batchList = new List<Batch>();
    private readonly List<Transform> dead = new List<Transform>();
    private StandInCatalogue catalogue;
    private MaterialPropertyBlock block;
    private Mode mode = Mode.Off;
    private int stamp, lastPass = -1, newGroups, warmUps;
    private bool stillDirty;
    /// <summary>Perspective camera (World Explorer): only aircraft are replaced; their stand-ins are made to be seen from every side.</summary>
    private bool aircraftOnly;
    private float nextSweep;
    private Stats stats;

    /// <summary>Test hook: false leaves the stand-ins undrawn, which shows what is really hidden.</summary>
    internal bool drawStandIns = true;

    public static AdaptiveStandIns Instance { get; private set; }
    /// <summary>Read by tests and the probe; the last frame's figures.</summary>
    public Stats Current => stats;
    public Mode CurrentMode => mode;
    internal bool WarmedUp => warmUps >= WarmUpFrames;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetForPlaySession() => Instance = null;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Create()
    {
        if (Instance != null) return;
        var host = new GameObject("Adaptive Stand-ins (prototype)");
        DontDestroyOnLoad(host);
        host.AddComponent<AdaptiveStandIns>().SetMode(DefaultMode);
    }

    /// <summary>Production: Stage A + Stage B (LOD 3 and LOD 2 stand-ins) from the start. In the scratch project only the probe switched them on.</summary>
    public const Mode DefaultMode = Mode.Lod3AndLod2;

    private void Awake()
    {
        Instance = this;
        catalogue = Resources.Load<StandInCatalogue>(StandInCatalogue.ResourcePath);
        block = new MaterialPropertyBlock();
        if (catalogue == null) return;
        for (int i = 0; i < catalogue.entries.Count; i++) if (catalogue.entries[i].source != null) entryOf[catalogue.entries[i].source] = i;
    }

    private void OnDisable() => SetMode(Mode.Off);

    /// <summary>Off restores every original and removes every LODGroup: the scene is then exactly Phase 3A.</summary>
    public void SetMode(Mode next)
    {
        if (next == mode) return;
        mode = next;
        lastPass = -1;
        if (mode == Mode.Off) RemoveEverything();
        stats.peakMs = 0f;
    }

    /// <summary>Test hook: is the original really switched off (its LODGroup on the empty level)? Read back from the renderers after a frame was drawn.</summary>
    internal bool OriginalIsDrawn(Transform root)
    {
        if (!records.TryGetValue(root, out Record r)) return true;
        foreach (Part p in r.parts) if (p.renderer != null && p.renderer.isVisible) return true;
        return false;
    }

    /// <summary>What is drawn for this object now: 0 = the original, 3 or 2 = that stand-in.</summary>
    public int ShownFor(Transform root) => root != null && records.TryGetValue(root, out Record r) ? r.shown : 0;

    private void LateUpdate()
    {
        if (!WarmedUp) WarmUp();
        if (mode == Mode.Off) return;
        long start = Stopwatch.GetTimestamp();
        AdaptiveRenderingManager m = AdaptiveRenderingManager.Instance;
        if (m == null || !m.isActiveAndEnabled || catalogue == null || !m.HasResults)
        {
            for (int i = active.Count - 1; i >= 0; i--) ShowOriginal(active[i]);
            active.Clear();
            return;
        }

        aircraftOnly = !m.LastView.orthographic;
        newGroups = 0;
        if (m.Cost.passes != lastPass && Follow(m)) lastPass = m.Cost.passes;
        CheckActive();
        if (Time.unscaledTime >= nextSweep) Sweep();
        BuildBatches();
        Draw();

        stats.lastFrameMs = (float)((Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency);
        stats.peakMs = Mathf.Max(stats.peakMs, stats.lastFrameMs);
        stats.totalMs += stats.lastFrameMs;
        stats.frames++;
    }

    /// <summary>
    /// WebGL builds a shader program at its first draw and the page waits for it (about 240 ms for the stand-in shader, all of it
    /// in getProgramParameter). Drawing one stand-in through the normal path while the scene is still loading moves that wait out
    /// of the first switch. A real draw needs exactly the one variant the stand-ins use, so nothing else is prepared.
    /// </summary>
    private void WarmUp()
    {
        warmUps++;
        if (catalogue == null || catalogue.standInMaterial == null) return;
        foreach (StandInCatalogue.Entry e in catalogue.entries)
        {
            if (e.lod3 == null) continue;
            block.Clear();
            block.SetFloat(TintId, 1f);
            Graphics.RenderMeshInstanced(Params(catalogue.standInMaterial), e.lod3, 0, new[] { Matrix4x4.Translate(WarmUpPosition) });
            return;
        }
    }

    // ---- which objects

    /// <summary>Takes over the tiers of the manager's latest pass. False when some objects must wait for the next frame.</summary>
    private bool Follow(AdaptiveRenderingManager m)
    {
        stamp++;
        bool complete = true;
        IReadOnlyList<AdaptiveBase> bases = m.Objects.Bases;
        for (int b = 0; b < bases.Count; b++)
        {
            IReadOnlyList<AdaptiveObject> objects = bases[b].Objects;
            for (int i = 0; i < objects.Count; i++) complete &= Take(objects[i]);
        }

        IReadOnlyList<AdaptiveObject> troops = m.Objects.Troops;
        for (int i = 0; i < troops.Count; i++) complete &= Take(troops[i]);
        for (int i = active.Count - 1; i >= 0; i--) if (active[i].stamp != stamp) { ShowOriginal(active[i]); RemoveActive(i); }
        return complete;
    }

    private bool Take(AdaptiveObject o)
    {
        if (o.Visibility != AdaptiveVisibility.Visible) return true;
        int want = o.Tier == RenderTier.Lod3 ? 3 : o.Tier == RenderTier.Lod2 && mode == Mode.Lod3AndLod2 ? 2 : 0;
        if (want == 0 || o.Root == null || (aircraftOnly && (o.Unit == null || o.Unit.Flight == null))) return true;
        if (!records.TryGetValue(o.Root, out Record r))
        {
            if (newGroups >= MaxNewGroupsPerFrame) return false;
            newGroups++;
            records.Add(o.Root, r = CreateRecord(o));
        }

        if (r.parts.Length == 0 || (want == 2 && !HasLod2(r))) return true; // no stand-in known: the original stays
        r.source = o;
        r.want = want;
        r.stamp = stamp;
        if (r.shown == 0)
        {
            if (!MayReplace(r)) return true;
            active.Add(r);
            r.group.ForceLOD(1); // the empty level
        }

        if (r.shown == want) return true;
        r.shown = want;
        r.moves = o.Kind == AdaptiveKind.Troop || (want == 2 && (o.Kind == AdaptiveKind.Flak || o.Kind == AdaptiveKind.Building));
        ReadMatrices(r);
        stillDirty = true;
        return true;
    }

    private bool HasLod2(Record r)
    {
        foreach (Part p in r.parts) if (catalogue.entries[p.entry].lod2 == null) return false;
        return true;
    }

    private Record CreateRecord(AdaptiveObject o)
    {
        var r = new Record { root = o.Root, source = o };
        o.Root.GetComponentsInChildren(false, buffer);
        var parts = new List<Part>(buffer.Count);
        foreach (MeshRenderer mr in buffer)
        {
            if (o.Kind == AdaptiveKind.Base && EnemyBaseConcealment.IsInfrastructure(mr.transform, o.Root)) continue;
            MeshFilter f = mr.GetComponent<MeshFilter>();
            if (f == null || f.sharedMesh == null || mr.sharedMaterial == null) continue;
            if (!entryOf.TryGetValue(f.sharedMesh, out int e)) { stats.skippedUnknown++; continue; } // keeps drawing itself
            float size = Vector3.Scale(mr.localBounds.size, mr.transform.lossyScale).magnitude;
            parts.Add(new Part { renderer = mr, entry = e, small = size < SmallPart * o.Diameter });
        }

        buffer.Clear();
        r.parts = parts.ToArray();
        if (o.Kind == AdaptiveKind.Flak) r.flak = o.Root.GetComponent<FlakHealth>();
        if (r.parts.Length == 0) return r;
        var host = new GameObject("Original");
        host.transform.SetParent(transform, false);
        r.group = host.AddComponent<LODGroup>();
        var renderers = new Renderer[r.parts.Length];
        for (int i = 0; i < renderers.Length; i++) renderers[i] = r.parts[i].renderer;
        r.group.SetLODs(new[] { new LOD(0.5f, renderers), new LOD(0.1f, System.Array.Empty<Renderer>()) });
        r.group.ForceLOD(0);
        stats.groups++;
        return r;
    }

    /// <summary>True only while the game itself draws the intact original.</summary>
    private static bool MayReplace(Record r)
    {
        if (r.root == null) return false;
        AdaptiveKind k = r.source.Kind;
        if (k == AdaptiveKind.Base || k == AdaptiveKind.Hangar) return true; // never hidden by the game, only darkened
        if (k == AdaptiveKind.Flak)
        {
            if (r.flak == null) r.flak = r.root.GetComponent<FlakHealth>();
            if (r.flak != null && r.flak.IsDestroyed) return false;
        }

        if (k == AdaptiveKind.Troop && r.source.Unit != null && r.source.Unit.Flight != null && r.source.Unit.Flight.IsTranslucent) return false; // only the original can be see-through
        return r.source.IsDrawnByGame && r.root.gameObject.activeInHierarchy;
    }

    private void CheckActive()
    {
        for (int i = active.Count - 1; i >= 0; i--)
        {
            Record r = active[i];
            if (!MayReplace(r)) { ShowOriginal(r); RemoveActive(i); continue; }
            bool dark = IsDark(r);
            if (dark != r.dark) { r.dark = dark; stillDirty = true; }
        }
    }

    private static bool IsDark(Record r)
    {
        AdaptiveKind k = r.source.Kind;
        if (k != AdaptiveKind.Base && k != AdaptiveKind.Hangar) return false;
        BaseController c = r.source.Base.Controller;
        if (c == null || c.IsPlayerOwned) return false;
        if (r.concealment == null) r.concealment = c.GetComponent<EnemyBaseConcealment>();
        return r.concealment != null && r.concealment.IsConcealed;
    }

    private void RemoveActive(int i)
    {
        active[i] = active[active.Count - 1];
        active.RemoveAt(active.Count - 1);
        stillDirty = true;
    }

    private void ShowOriginal(Record r)
    {
        r.shown = 0;
        if (r.group != null) r.group.ForceLOD(0);
        stillDirty = true;
    }

    /// <summary>Forgets objects that no longer exist.</summary>
    private void Sweep()
    {
        nextSweep = Time.unscaledTime + 2f;
        dead.Clear();
        foreach (KeyValuePair<Transform, Record> p in records) if (p.Key == null && p.Value.shown == 0) dead.Add(p.Key);
        foreach (Transform t in dead)
        {
            if (records[t].group != null) { Destroy(records[t].group.gameObject); stats.groups--; }
            records.Remove(t);
        }
    }

    private void RemoveEverything()
    {
        foreach (Record r in records.Values) if (r.group != null) DestroyImmediate(r.group.gameObject);
        records.Clear();
        active.Clear();
        batches.Clear();
        batchList.Clear();
        stats = default;
    }

    // ---- drawing

    private static void ReadMatrices(Record r)
    {
        foreach (Part p in r.parts) if (p.renderer != null) p.matrix = p.renderer.localToWorldMatrix;
    }

    private void BuildBatches()
    {
        for (int i = 0; i < batchList.Count; i++) { batchList[i].moving.Clear(); if (stillDirty) batchList[i].still.Clear(); }
        for (int i = 0; i < active.Count; i++)
        {
            Record r = active[i];
            if (r.moves) ReadMatrices(r);
            else if (!stillDirty) continue;
            foreach (Part p in r.parts)
            {
                if (r.shown == 3 && p.small) continue;
                Batch b = BatchFor(p, r.shown, r.dark);
                (r.moves ? b.moving : b.still).Add(p.matrix);
            }
        }

        stillDirty = false;
    }

    private Batch BatchFor(Part p, int level, bool dark)
    {
        long key = ((long)p.entry << 32) | (uint)((level == 2 ? 2 : 0) | (dark ? 1 : 0));
        if (batches.TryGetValue(key, out Batch b)) return b;
        StandInCatalogue.Entry e = catalogue.entries[p.entry];
        b = new Batch
        {
            mesh = level == 3 ? e.lod3 : e.lod2,
            triangles = level == 3 ? e.lod3Triangles : e.lod2Triangles,
            dark = dark,
        };
        batches.Add(key, b);
        batchList.Add(b);
        return b;
    }

    private void Draw()
    {
        stats.substituted = active.Count;
        stats.lod3 = stats.lod2 = stats.instances = stats.batches = 0;
        stats.triangles = 0;
        for (int i = 0; i < active.Count; i++) if (active[i].shown == 3) stats.lod3++; else stats.lod2++;
        for (int i = 0; i < batchList.Count; i++)
        {
            Batch b = batchList[i];
            if (!drawStandIns || b.still.Count + b.moving.Count == 0) continue;
            float tint = b.dark ? EnemyBaseConcealment.ConcealedDarkness : 1f;
            block.Clear();
            block.SetFloat(TintId, Mathf.GammaToLinearSpace(tint)); // the game darkens a colour property, which Unity converts
            RenderParams rp = Params(catalogue.standInMaterial);
            DrawAll(rp, b.mesh, b.still);
            DrawAll(rp, b.mesh, b.moving);
            int n = b.still.Count + b.moving.Count;
            stats.instances += n;
            stats.triangles += (long)n * b.triangles;
        }
    }

    private RenderParams Params(Material material) => new RenderParams(material)
    {
        matProps = block,
        shadowCastingMode = ShadowCastingMode.Off,
        receiveShadows = false,
        worldBounds = new Bounds(Vector3.zero, new Vector3(4000f, 2000f, 4000f)),
    };

    private void DrawAll(in RenderParams rp, Mesh mesh, List<Matrix4x4> matrices)
    {
        for (int from = 0; from < matrices.Count; from += MaxPerDraw)
        {
            Graphics.RenderMeshInstanced(rp, mesh, 0, matrices, Mathf.Min(MaxPerDraw, matrices.Count - from), from);
            stats.batches++;
        }
    }
}
