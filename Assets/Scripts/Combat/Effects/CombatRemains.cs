using UnityEngine;

/// <summary>
/// DESTRUCTION EFFECTS (2026-12-10): when a troop dies or a Flak is destroyed, an explosion plays at the exact death
/// position and a patch of ash / scorched remains is left on the ground there. The remains are fully visible for
/// <see cref="HoldSeconds"/> (5 s), fade out over <see cref="FadeSeconds"/>, and are then recycled. Nothing is permanent.
///
/// Architecture (no growth, no obstruction):
///   - A FIXED pool of <see cref="Capacity"/> slots (plain structs). A death when every slot is live recycles the oldest
///     remains, so memory never grows and the oldest patch disappears first.
///   - No GameObject, Collider, Rigidbody or NavMesh object exists per remains: they are drawn each frame with
///     Graphics.RenderMesh (one shared quad, the CombatEffectsSettings ash material, a per-draw alpha). Physics picking,
///     selection, targeting, ground orders and pathfinding (GroundNavigation obstacles) never see them.
///   - Lifetimes advance with the simulation (UnitSystemDriver.Tick), so they follow game speed and pause, and are
///     testable in edit mode. Drawing happens only in play mode, only with the settings asset, and only for remains in
///     front of the camera and large enough on screen (CombatEffects.IsWorthDrawing).
///   - Cleared with the play session (and by <see cref="Clear"/>, e.g. a world reset).
/// Appearance: a flat quad lying on the ground slope at the death position (lifted <see cref="Lift"/> against
/// z-fighting) with a generated charcoal-and-ash texture (CombatEffectsAssetBuilder, "Effect Ash.png").
/// </summary>
public static class CombatRemains
{
    public const int Capacity = 192;
    public const float HoldSeconds = 5f;
    public const float FadeSeconds = 1f;
    public const float FadeInSeconds = 0.15f;
    public const float Lift = 0.03f;
    /// <summary>Remains diameter / a troop's footprint diameter.</summary>
    public const float TroopScorchScale = 2.6f; // 2.2 -> 2.6 (2026-12-11): readable at normal gameplay zoom
    /// <summary>Remains diameter / a Flak's horizontal size.</summary>
    public const float FlakScorchScale = 3.9f; // 3.5 -> 3.9 (2026-12-11)

    public struct Remains
    {
        public bool live;
        public Vector3 position;
        public Vector3 normal;
        public float yaw;
        public float diameter;
        public float age;
        public bool structure;
        public int serial;
    }

    private static readonly Remains[] slots = new Remains[Capacity];
    private static int serial;
    private static Mesh quad;
    private static MaterialPropertyBlock block;
    private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");

    /// <summary>Total remains created this session (counted even when nothing is drawn).</summary>
    public static int Created { get; private set; }
    /// <summary>Remains recycled early because the pool was full.</summary>
    public static int RecycledEarly { get; private set; }
    public static int LiveCount
    {
        get { int n = 0; for (int i = 0; i < Capacity; i++) if (slots[i].live) n++; return n; }
    }

    public static float TotalLifetime => HoldSeconds + FadeSeconds;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetForPlaySession() => Clear();

    public static void Clear()
    {
        for (int i = 0; i < Capacity; i++) slots[i] = default;
        Created = 0;
        RecycledEarly = 0;
    }

    /// <summary>Copy of slot <paramref name="index"/> (tests, debug).</summary>
    public static Remains Get(int index) => slots[index];

    /// <summary>The live remains created most recently (false when none is live).</summary>
    public static bool TryGetNewest(out Remains newest)
    {
        newest = default;
        int best = -1;
        for (int i = 0; i < Capacity; i++) if (slots[i].live && slots[i].serial > best) { best = slots[i].serial; newest = slots[i]; }
        return best >= 0;
    }

    /// <summary>Opacity of remains of <paramref name="age"/> seconds: fade in, 5 s hold, fade out, then 0.</summary>
    public static float AlphaAt(float age)
    {
        if (age < 0f || age >= TotalLifetime) return 0f;
        if (age < FadeInSeconds) return age / FadeInSeconds;
        if (age <= HoldSeconds) return 1f;
        return 1f - (age - HoldSeconds) / FadeSeconds;
    }

    // ------------------------------------------------------------------ events

    /// <summary>A troop died: explosion and remains at its position.</summary>
    public static void TroopDestroyed(GroundUnit unit)
    {
        if (unit == null) return;
        float footprint = unit.Definition != null ? unit.Definition.footprintRadius * 2f : 0.68f;
        Vector3 p = unit.Flight != null ? unit.BodyPoint : unit.transform.position;
        CombatEffects.Destruction(p + Vector3.up * footprint * 0.25f, footprint * 1.4f, false);
        if (unit.Flight != null) // the explosion is in the air, the ash lies on the ground
            p.y = GroundNavigation.TrySampleGround(p, out float ground, out _) ? ground : unit.transform.position.y - unit.Mover.Altitude;
        Spawn(p, footprint * TroopScorchScale, unit.transform.eulerAngles.y, false);
    }

    /// <summary>A Flak was destroyed: a larger explosion and remains at its position.</summary>
    public static void FlakDestroyed(FlakHealth flak)
    {
        if (flak == null) return;
        Vector3 p = flak.transform.position;
        float size = 1f;
        bool any = false;
        Bounds b = default;
        foreach (Renderer r in flak.GetComponentsInChildren<Renderer>(true))
        {
            if (!(r is MeshRenderer) && !(r is SkinnedMeshRenderer)) continue;
            if (!any) { b = r.bounds; any = true; } else b.Encapsulate(r.bounds);
        }

        if (any) size = Mathf.Max(b.size.x, b.size.z);
        CombatEffects.Destruction(p + Vector3.up * size * 0.3f, size * 2.2f, true);
        Spawn(p, size * FlakScorchScale, flak.transform.eulerAngles.y, true);
    }

    /// <summary>Places remains at <paramref name="position"/> (exact XZ; lying on the ground there). Returns the slot.</summary>
    public static int Spawn(Vector3 position, float diameter, float yaw, bool structure)
    {
        int slot = -1;
        int oldest = -1;
        float oldestAge = -1f;
        for (int i = 0; i < Capacity; i++)
        {
            if (!slots[i].live) { slot = i; break; }
            if (slots[i].age > oldestAge) { oldestAge = slots[i].age; oldest = i; }
        }

        if (slot < 0) { slot = oldest; RecycledEarly++; }
        Vector3 normal = Vector3.up;
        if (GroundNavigation.TrySampleGround(position, out float h, out Vector3 n))
        {
            normal = n.sqrMagnitude > 1e-6f ? n.normalized : Vector3.up;
            if (!structure) position.y = Mathf.Max(position.y, h); // troops: on the terrain; a Flak keeps its slot height
        }

        slots[slot] = new Remains
        {
            live = true, position = position, normal = normal, yaw = yaw + 37f * (serial % 7), diameter = Mathf.Max(0.05f, diameter),
            age = 0f, structure = structure, serial = ++serial,
        };
        Created++;
        CombatRemainsHost.Ensure();
        return slot;
    }

    /// <summary>Advances every remains (UnitSystemDriver.Tick); expired remains are recycled.</summary>
    public static void Tick(float deltaSeconds)
    {
        if (!(deltaSeconds > 0f)) return;
        for (int i = 0; i < Capacity; i++)
        {
            if (!slots[i].live) continue;
            slots[i].age += deltaSeconds;
            if (slots[i].age >= TotalLifetime) slots[i].live = false;
        }
    }

    // ------------------------------------------------------------------ drawing

    internal static void Draw(Material material)
    {
        if (material == null) return;
        if (quad == null) quad = BuildQuad();
        if (block == null) block = new MaterialPropertyBlock();
        var rp = new RenderParams(material) // the constructor: a default struct has renderingLayerMask 0 and URP drops it
        {
            shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off,
            receiveShadows = false,
            matProps = block,
        };
        for (int i = 0; i < Capacity; i++)
        {
            Remains r = slots[i];
            if (!r.live) continue;
            float a = AlphaAt(r.age);
            if (a <= 0f || !CombatEffects.IsWorthDrawing(r.position, r.diameter)) continue;
            block.SetColor(BaseColorId, new Color(1f, 1f, 1f, a));
            Quaternion rot = Quaternion.FromToRotation(Vector3.up, r.normal) * Quaternion.Euler(0f, r.yaw, 0f);
            Matrix4x4 m = Matrix4x4.TRS(r.position + r.normal * Lift, rot, new Vector3(r.diameter, 1f, r.diameter));
            Graphics.RenderMesh(rp, quad, 0, m);
        }
    }

    /// <summary>Unit quad in XZ (facing up), white vertex colours (the particle shader multiplies them).</summary>
    private static Mesh BuildQuad()
    {
        var m = new Mesh { name = "Combat Remains Quad" };
        m.vertices = new[] { new Vector3(-0.5f, 0f, -0.5f), new Vector3(-0.5f, 0f, 0.5f), new Vector3(0.5f, 0f, 0.5f), new Vector3(0.5f, 0f, -0.5f) };
        m.uv = new[] { new Vector2(0f, 0f), new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(1f, 0f) };
        m.colors = new[] { Color.white, Color.white, Color.white, Color.white };
        m.normals = new[] { Vector3.up, Vector3.up, Vector3.up, Vector3.up };
        m.triangles = new[] { 0, 1, 2, 0, 2, 3 };
        m.bounds = new Bounds(Vector3.zero, new Vector3(1f, 0.01f, 1f));
        return m;
    }
}

/// <summary>Draws <see cref="CombatRemains"/> every frame (play mode only; created with the first remains).</summary>
public sealed class CombatRemainsHost : MonoBehaviour
{
    public const string HostName = "Combat Remains";
    private static CombatRemainsHost instance;
    private Material material;

    internal static void Ensure()
    {
        if (instance != null || !Application.isPlaying) return;
        CombatEffectsSettings s = CombatEffectsSettings.Load();
        if (s == null || s.ash == null) return;
        var go = new GameObject(HostName);
        DontDestroyOnLoad(go);
        instance = go.AddComponent<CombatRemainsHost>();
        instance.material = s.ash;
    }

    private void LateUpdate() => CombatRemains.Draw(material);

    private void OnDestroy() { if (instance == this) instance = null; }
}
