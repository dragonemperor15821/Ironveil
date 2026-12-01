using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Row 2 Boxes 4-6, Checkpoint 2: placement probe for the paired wall installations (Sight Tower, Jammer Tower,
/// Detector; one of each on either side of the +Z entrance, order outward Sight -> Jammer -> Detector). Read-only:
/// nothing in the project is changed and no slot is created.
///
/// For every family (Ground = Tank, Heli, Air), scale (0.050 / 0.055 / 0.060) and angle on the wall centreline it
/// places each installation on BOTH sides (right at +theta, left mirrored; the models are not mirror-symmetric, so the
/// left side is checked on its own) and checks a conservative plan-view ENVELOPE: the convex hull of the static model,
/// the full 360 degree disc of every spinning part (Jammer rings, Detector dish) and the camera swept over its whole
/// +-45 degree scan, for L1 and L2 together (a slot holds L1, then L2). Checks:
///   corridor        |x - cx| < clearHalfWidth in front of the centre (the entrance / hangar approach);
///   hangar gap      z beyond frontLimitZ, and the nearest Naval/Rail hangar body;
///   reserved        the 7 interior slots' reserved footprints;
///   building mesh   every level's model of the 7 interior buildings, placed as BuildingPlacement places it;
///   flak            all 28 Flak slots with every Flak level's model (visual scale included);
///   helipad         the Helipad mesh (Heli family);
///   wall support    the base rests on the wall top (no overhang into the interior or outside);
///   wall sweep      no wall geometry rises into the moving parts' height;
/// then searches the ordered triples (Sight &lt; Jammer &lt; Detector) for clearance between the installations.
/// All lengths are base-root units (the base root has scale 1 here; at runtime 6.5).
/// </summary>
public static class WallInstallationProbe
{
    public static float[] Scales = { 0.050f, 0.055f, 0.060f };
    public const float AngleMin = 4f, AngleMax = 88f, AngleStep = 1f;
    public const float ObstacleMargin = 0.002f;   // minimum gap to anything existing
    public const float InstallationGap = 0.003f;  // minimum gap between two installations
    public const float SupportTolerance = 0.012f; // the wall top under the base may sit at most this far below it
    public static float MinSupport = 0.9f;
    /// <summary>Raised wall detail may sink this far into the installation's solid base block (hidden).</summary>
    public const float MaxEmbed = 0.004f;
    /// <summary>Radial offsets tried around the wall centreline (the same offset on both sides keeps the pair mirrored).</summary>
    public static readonly float[] RadialOffsets = { -0.009f, -0.006f, -0.003f, 0f, 0.003f, 0.006f, 0.009f };

    public struct Family
    {
        public string name, foundation;
        public float hangarNearZ; // nearest generated Naval/Rail hangar face (Stage 3A.1 measurement)
    }

    public static readonly Family[] Families =
    {
        new Family { name = "Ground", foundation = "Tank Foundation", hangarNearZ = 0.746f },
        new Family { name = "Heli", foundation = "Heli Foundation", hangarNearZ = 0.746f },
        new Family { name = "Air", foundation = "Air Foundation", hangarNearZ = 0.820f },
    };

    public static readonly (string name, InstallationModelBuilder.Kind kind)[] Types =
    {
        ("Sight Tower", InstallationModelBuilder.Kind.SightTower),
        ("Jammer Tower", InstallationModelBuilder.Kind.JammerTower),
        ("Detector", InstallationModelBuilder.Kind.Detector),
    };

    // ------------------------------------------------------------------ geometry helpers

    public sealed class Poly
    {
        public string name;
        public List<Vector2> pts; // convex, counter-clockwise (x, z)
        public Rect box;
        public Poly(string n, List<Vector2> p) { name = n; pts = p; box = Box(p); }
    }

    public static Rect Box(List<Vector2> p) => Rect.MinMaxRect(p.Min(q => q.x), p.Min(q => q.y), p.Max(q => q.x), p.Max(q => q.y));

    /// <summary>Gap between two boxes (0 when they touch or overlap): a lower bound of the polygon gap.</summary>
    public static float BoxGap(Rect a, Rect b) => Mathf.Max(0f, Mathf.Max(Mathf.Max(a.xMin - b.xMax, b.xMin - a.xMax), Mathf.Max(a.yMin - b.yMax, b.yMin - a.yMax)));

    /// <summary>Polygon gap, exact when the boxes are within <paramref name="exactWithin"/>, else the (smaller) box gap.</summary>
    public static float FastDistance(List<Vector2> a, Rect ab, List<Vector2> b, Rect bb, float exactWithin = 0.03f)
    {
        float g = BoxGap(ab, bb);
        return g > exactWithin ? g : Distance(a, b);
    }

    public static List<Vector2> Hull(IEnumerable<Vector2> input)
    {
        var p = input.Distinct().OrderBy(v => v.x).ThenBy(v => v.y).ToList();
        if (p.Count < 3) return p;
        var h = new List<Vector2>();
        float Cross(Vector2 o, Vector2 a, Vector2 b) => (a.x - o.x) * (b.y - o.y) - (a.y - o.y) * (b.x - o.x);
        foreach (var q in p) { while (h.Count >= 2 && Cross(h[h.Count - 2], h[h.Count - 1], q) <= 0) h.RemoveAt(h.Count - 1); h.Add(q); }
        int lower = h.Count + 1;
        for (int i = p.Count - 2; i >= 0; i--) { var q = p[i]; while (h.Count >= lower && Cross(h[h.Count - 2], h[h.Count - 1], q) <= 0) h.RemoveAt(h.Count - 1); h.Add(q); }
        h.RemoveAt(h.Count - 1);
        return h;
    }

    /// <summary>Signed distance between convex polygons: positive gap, or negative (penetration along the best SAT axis).</summary>
    public static float Distance(List<Vector2> a, List<Vector2> b)
    {
        float sep = float.NegativeInfinity;
        foreach (var poly in new[] { a, b })
        {
            for (int i = 0; i < poly.Count; i++)
            {
                Vector2 e = poly[(i + 1) % poly.Count] - poly[i];
                Vector2 n = new Vector2(e.y, -e.x).normalized;
                float minA = float.MaxValue, maxA = float.MinValue, minB = float.MaxValue, maxB = float.MinValue;
                foreach (var v in a) { float d = Vector2.Dot(v, n); minA = Mathf.Min(minA, d); maxA = Mathf.Max(maxA, d); }
                foreach (var v in b) { float d = Vector2.Dot(v, n); minB = Mathf.Min(minB, d); maxB = Mathf.Max(maxB, d); }
                sep = Mathf.Max(sep, Mathf.Max(minB - maxA, minA - maxB));
            }
        }

        if (sep <= 0f) return sep;
        float best = float.MaxValue;
        for (int i = 0; i < a.Count; i++)
            for (int j = 0; j < b.Count; j++)
            {
                best = Mathf.Min(best, PointSeg(a[i], b[j], b[(j + 1) % b.Count]));
                best = Mathf.Min(best, PointSeg(b[j], a[i], a[(i + 1) % a.Count]));
            }
        return best;
    }

    private static float PointSeg(Vector2 p, Vector2 a, Vector2 b)
    {
        Vector2 ab = b - a;
        float t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / Mathf.Max(1e-12f, ab.sqrMagnitude));
        return (a + ab * t - p).magnitude;
    }

    public static bool Inside(List<Vector2> poly, Vector2 p)
    {
        for (int i = 0; i < poly.Count; i++)
        {
            Vector2 a = poly[i], b = poly[(i + 1) % poly.Count];
            if ((b.x - a.x) * (p.y - a.y) - (b.y - a.y) * (p.x - a.x) < 0f) return false;
        }
        return true;
    }

    /// <summary>Unity yaw (degrees about +Y) of a local (x, z) point, then translation.</summary>
    public static Vector2 Place(Vector2 local, float yawDeg, Vector2 at)
    {
        float r = yawDeg * Mathf.Deg2Rad, c = Mathf.Cos(r), s = Mathf.Sin(r);
        return new Vector2(local.x * c + local.y * s, -local.x * s + local.y * c) + at;
    }

    public static List<Vector2> Place(List<Vector2> local, float yawDeg, Vector2 at) => local.Select(p => Place(p, yawDeg, at)).ToList();

    private static IEnumerable<Vector3> WorldVertices(GameObject root)
    {
        foreach (MeshRenderer r in root.GetComponentsInChildren<MeshRenderer>(true))
        {
            MeshFilter mf = r.GetComponent<MeshFilter>();
            if (mf == null || mf.sharedMesh == null) continue;
            Matrix4x4 m = r.transform.localToWorldMatrix;
            foreach (Vector3 v in mf.sharedMesh.vertices) yield return m.MultiplyPoint3x4(v);
        }
    }

    // ------------------------------------------------------------------ installation envelopes

    public sealed class Envelope
    {
        public List<Vector2> hull;      // everything incl. sweeps, slot frame (x, z)
        public List<Vector2> baseHull;  // the base footprint resting on the wall
        public float movingMinY;        // lowest point of any moving part above the slot
        public float height;
        public float spinRadius;        // largest sweep radius (info)
    }

    public static Envelope BuildEnvelope(GameObject prefab, float scale)
    {
        var go = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
        go.hideFlags = HideFlags.HideAndDontSave;
        go.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
        go.transform.localScale = Vector3.one * scale;
        var env = new Envelope { movingMinY = float.MaxValue };
        var all = new List<Vector2>();
        var statics = new List<Vector3>();
        var anim = go.GetComponent<InstallationAnimator>();
        var moving = new HashSet<Renderer>();
        foreach (var part in anim.Parts)
        {
            Vector3 pv = part.pivot.position;
            foreach (MeshRenderer r in part.pivot.GetComponentsInChildren<MeshRenderer>(true))
            {
                moving.Add(r);
                Matrix4x4 m = r.transform.localToWorldMatrix;
                Vector3[] v = r.GetComponent<MeshFilter>().sharedMesh.vertices;
                if (part.mode == InstallationAnimator.Mode.Spin)
                {
                    float rad = 0f;
                    foreach (Vector3 q in v)
                    {
                        Vector3 w = m.MultiplyPoint3x4(q);
                        rad = Mathf.Max(rad, new Vector2(w.x - pv.x, w.z - pv.z).magnitude);
                        env.movingMinY = Mathf.Min(env.movingMinY, w.y);
                    }

                    env.spinRadius = Mathf.Max(env.spinRadius, rad);
                    for (int i = 0; i < 64; i++)
                    {
                        float a = i / 64f * Mathf.PI * 2f;
                        all.Add(new Vector2(pv.x + Mathf.Cos(a) * rad / Mathf.Cos(Mathf.PI / 64f), pv.z + Mathf.Sin(a) * rad / Mathf.Cos(Mathf.PI / 64f)));
                    }
                }
                else
                {
                    var flat = new List<Vector2>();
                    foreach (Vector3 q in v)
                    {
                        Vector3 w = m.MultiplyPoint3x4(q);
                        flat.Add(new Vector2(w.x - pv.x, w.z - pv.z));
                        env.movingMinY = Mathf.Min(env.movingMinY, w.y);
                    }

                    var h = Hull(flat);
                    for (float ang = -part.scanHalfAngle; ang <= part.scanHalfAngle + 1e-3f; ang += 2.5f)
                        all.AddRange(h.Select(p => Place(p, ang, new Vector2(pv.x, pv.z))));
                }
            }
        }

        foreach (MeshRenderer r in go.GetComponentsInChildren<MeshRenderer>(true))
        {
            if (moving.Contains(r)) continue;
            Matrix4x4 m = r.transform.localToWorldMatrix;
            foreach (Vector3 q in r.GetComponent<MeshFilter>().sharedMesh.vertices) statics.Add(m.MultiplyPoint3x4(q));
        }

        float minY = statics.Min(p => p.y);
        all.AddRange(statics.Select(p => new Vector2(p.x, p.z)));
        env.hull = Hull(all);
        env.baseHull = Hull(statics.Where(p => p.y < minY + 0.02f * scale).Select(p => new Vector2(p.x, p.z)));
        env.height = WorldVertices(go).Max(p => p.y);
        UnityEngine.Object.DestroyImmediate(go);
        return env;
    }

    public static Envelope Union(Envelope a, Envelope b) => new Envelope
    {
        hull = Hull(a.hull.Concat(b.hull)),
        baseHull = Hull(a.baseHull.Concat(b.baseHull)),
        movingMinY = Mathf.Min(a.movingMinY, b.movingMinY),
        height = Mathf.Max(a.height, b.height),
        spinRadius = Mathf.Max(a.spinRadius, b.spinRadius),
    };

    // ------------------------------------------------------------------ mounting plinth (prefab-only, model untouched)

    /// <summary>Approved plinth height (base-root units): the model stands this far above the wall seat.</summary>
    public const float PlinthHeight = 0.005f;

    /// <summary>Plinth rectangles (slot frame, CCW): top = 95 % of the base box, bottom = the same width, radial depth <paramref name="depth"/>.</summary>
    public static (List<Vector2> top, List<Vector2> bottom, Vector2 centre) PlinthRects(List<Vector2> baseHull, float depth)
    {
        float x0 = baseHull.Min(q => q.x), x1 = baseHull.Max(q => q.x), z0 = baseHull.Min(q => q.y), z1 = baseHull.Max(q => q.y);
        Vector2 c = new Vector2((x0 + x1) / 2f, (z0 + z1) / 2f);
        float hw = (x1 - x0) * 0.475f, hd = (z1 - z0) * 0.475f, bd = Mathf.Min(depth / 2f, hd);
        List<Vector2> R(float a, float b) => new List<Vector2> { c + new Vector2(-a, -b), c + new Vector2(a, -b), c + new Vector2(a, b), c + new Vector2(-a, b) };
        return (R(hw, hd), R(hw, bd), c);
    }

    /// <summary>The envelope with the plinth corners added (every clearance check then includes the plinth).</summary>
    public static Envelope WithPlinth(Envelope env, float depth, out List<Vector2> supportFootprint)
    {
        var (top, bottom, _) = PlinthRects(env.baseHull, depth);
        supportFootprint = bottom;
        return new Envelope { hull = Hull(env.hull.Concat(top).Concat(bottom)), baseHull = env.baseHull, movingMinY = env.movingMinY, height = env.height, spinRadius = env.spinRadius };
    }

    // ------------------------------------------------------------------ the base: obstacles and wall

    public sealed class BaseGeometry
    {
        public Family family;
        public BaseFoundation foundation;
        public Vector2 centre;
        public float clearHalfWidth, frontLimitZ;
        public float wallRadius, wallInner, wallOuter, wallTop;
        public List<Poly> obstacles = new List<Poly>();
        public ModularFoundationGeometry.SurfaceSampler sampler;
        public string log;
    }

    private static Poly HullOf(string name, GameObject go) =>
        new Poly(name, Hull(WorldVertices(go).Select(v => new Vector2(v.x, v.z))));

    public static BaseGeometry LoadBase(Family f, BuildingCatalog catalog)
    {
        var g = new BaseGeometry { family = f };
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>($"Assets/Prefabs/BaseFoundations/{f.foundation}.prefab");
        var inst = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
        inst.hideFlags = HideFlags.HideAndDontSave;
        inst.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
        inst.transform.localScale = Vector3.one;
        g.foundation = inst.GetComponent<BaseFoundation>();
        var fp = g.foundation.FlakLayout;
        g.centre = fp.centre;
        g.clearHalfWidth = fp.clearHalfWidth;
        g.frontLimitZ = fp.frontLimitZ;
        var sb = new StringBuilder();

        // Corridor and hangar.
        g.obstacles.Add(new Poly("corridor", new List<Vector2> {
            new Vector2(g.centre.x - g.clearHalfWidth, g.centre.y), new Vector2(g.centre.x + g.clearHalfWidth, g.centre.y),
            new Vector2(g.centre.x + g.clearHalfWidth, g.centre.y + 3f), new Vector2(g.centre.x - g.clearHalfWidth, g.centre.y + 3f) }));
        const float hangarHalf = 0.1334f;
        g.obstacles.Add(new Poly("hangar", new List<Vector2> {
            new Vector2(g.centre.x - hangarHalf, f.hangarNearZ), new Vector2(g.centre.x + hangarHalf, f.hangarNearZ),
            new Vector2(g.centre.x + hangarHalf, f.hangarNearZ + 0.6f), new Vector2(g.centre.x - hangarHalf, f.hangarNearZ + 0.6f) }));

        var state = inst.GetComponent<BaseBuildingState>();
        int meshes = 0;
        foreach (BuildingSlot slot in state.Slots)
        {
            BuildingType type = slot.AcceptedTypes[0];
            if (WallInstallationLayout.IsWallInstallation(type)) continue; // the wall slots themselves (after Checkpoint 3)
            BuildingDefinition def = catalog.Get(type);
            if (type != BuildingType.Flak)
            {
                var rect = new ModularFoundationGeometry.Rect2(new Vector2(slot.transform.position.x, slot.transform.position.z), slot.ReservedFootprint, slot.transform.eulerAngles.y);
                g.obstacles.Add(new Poly($"reserved {slot.SlotId}", Hull(rect.Corners())));
            }

            foreach (var lm in def.Levels)
            {
                if (lm.prefab == null) continue;
                var b = (GameObject)PrefabUtility.InstantiatePrefab(lm.prefab);
                b.hideFlags = HideFlags.HideAndDontSave;
                b.transform.SetParent(slot.transform, false);
                b.transform.localPosition = Vector3.zero;
                b.transform.localRotation = Quaternion.Euler(0f, lm.facingYawOffset, 0f) * lm.prefab.transform.localRotation;
                b.transform.localScale = lm.prefab.transform.localScale * (slot.InstanceScale * def.GetVisualScale(lm.level));
                g.obstacles.Add(HullOf(type == BuildingType.Flak ? $"flak {slot.SlotId} L{lm.level}" : $"mesh {slot.SlotId} L{lm.level}", b));
                UnityEngine.Object.DestroyImmediate(b);
                meshes++;
            }
        }

        foreach (MeshRenderer r in inst.GetComponentsInChildren<MeshRenderer>(true).Where(r => r.name.Contains("landing_pad")))
        {
            g.obstacles.Add(HullOf("helipad", r.gameObject));
        }

        // Wall: radial height profile around the front (angles 10..70 both sides), plateau = within 0.012 of the top.
        g.sampler = new ModularFoundationGeometry.SurfaceSampler(prefab,
            t => t.GetComponent<BuildingSlot>() != null || t.GetComponent<ReservedFootprintMarker>() != null);
        var inner = new List<float>(); var outer = new List<float>(); var tops = new List<float>();
        for (float ang = -70f; ang <= 70f; ang += 5f)
        {
            if (Mathf.Abs(ang) < 10f) continue;
            float a = ang * Mathf.Deg2Rad;
            var prof = new List<(float r, float h)>();
            for (float r = 0.30f; r <= 0.60f; r += 0.002f)
            {
                float? h = g.sampler.HeightAt(g.centre + new Vector2(Mathf.Sin(a), Mathf.Cos(a)) * r);
                if (h.HasValue) prof.Add((r, h.Value));
            }

            float top = prof.Max(p => p.h);
            var plateau = prof.Where(p => p.h >= top - 0.012f).Select(p => p.r).ToList();
            inner.Add(plateau.Min()); outer.Add(plateau.Max()); tops.Add(top);
        }

        float Median(List<float> l) { var s = l.OrderBy(x => x).ToList(); return s[s.Count / 2]; }
        g.wallInner = Median(inner); g.wallOuter = Median(outer); g.wallTop = Median(tops);
        g.wallRadius = (g.wallInner + g.wallOuter) / 2f;
        sb.AppendLine($"  {f.name} ({f.foundation}): centre ({g.centre.x:F3}, {g.centre.y:F3}), corridor half-width {g.clearHalfWidth:F3}, frontLimitZ {g.frontLimitZ:F3}, hangar near face z {f.hangarNearZ:F3}");
        sb.AppendLine($"  wall top plateau r {g.wallInner:F3}-{g.wallOuter:F3} (centreline {g.wallRadius:F3}), top height {g.wallTop:F3}; obstacles: {g.obstacles.Count} ({meshes} building/Flak level models, reserved rects, corridor, hangar{(g.obstacles.Any(o => o.name == "helipad") ? ", helipad" : "")})");
        g.log = sb.ToString();
        UnityEngine.Object.DestroyImmediate(inst);
        return g;
    }

    // ------------------------------------------------------------------ one placement

    public sealed class Placement
    {
        public float angle, slotY, support, flatness, wallRise, clearance, radialOffset;
        public bool right;
        public Vector2 position;
        public float yaw;
        public List<Vector2> hull;
        public Rect box;
        public string failure; // null = valid
        public string nearest;
    }

    /// <param name="yawOffset">Extra yaw on top of the radial facing (mirrored on the left side, so the pair stays mirrored).</param>
    /// <param name="supportFootprint">Footprint that rests on the wall (slot frame); null = the model's own base (a mounting plinth's bottom otherwise).</param>
    public static Placement Evaluate(BaseGeometry g, Envelope env, float angle, bool right, float radialOffset = 0f, float yawOffset = 0f,
        List<Vector2> supportFootprint = null)
    {
        float a = angle * Mathf.Deg2Rad;
        var p = new Placement { angle = angle, right = right, radialOffset = radialOffset };
        Vector2 pr = g.centre + new Vector2(Mathf.Sin(a), Mathf.Cos(a)) * (g.wallRadius + radialOffset);
        p.position = right ? pr : new Vector2(2f * g.centre.x - pr.x, pr.y);
        p.yaw = right ? angle + yawOffset : -(angle + yawOffset);
        p.hull = Place(env.hull, p.yaw, p.position);
        p.box = Box(p.hull);
        var baseHull = Place(supportFootprint ?? env.baseHull, p.yaw, p.position);

        // Wall support: sample the base footprint.
        var hs = new List<float>(); int total = 0, miss = 0;
        GridSample(baseHull, 0.003f, q => { total++; float? h = g.sampler.HeightAt(q); if (h.HasValue) hs.Add(h.Value); else miss++; });
        if (hs.Count == 0) { p.failure = "wall support: nothing under the base"; return p; }
        // Seating height: the level that supports the most of the base, where nothing rises more than MaxEmbed into it.
        float hMax = hs.Max();
        p.slotY = hMax - MaxEmbed;
        p.support = hs.Count(h => h >= p.slotY - SupportTolerance) / (float)total;
        p.flatness = hMax - hs.Min();

        // Wall rising into the moving parts (anywhere under the envelope).
        float rise = float.MinValue;
        GridSample(p.hull, 0.005f, q => { float? h = g.sampler.HeightAt(q); if (h.HasValue) rise = Mathf.Max(rise, h.Value); });
        p.wallRise = rise - p.slotY;

        p.clearance = float.MaxValue;
        foreach (Poly o in g.obstacles)
        {
            float d = FastDistance(p.hull, p.box, o.pts, o.box);
            if (d < p.clearance) { p.clearance = d; p.nearest = o.name; }
        }

        if (p.support < MinSupport) p.failure = $"wall support {p.support:P0} (base overhangs the wall top)";
        else if (p.wallRise > env.movingMinY - ObstacleMargin) p.failure = $"wall geometry rises {p.wallRise:F3} into the moving parts (lowest {env.movingMinY:F3})";
        else if (p.clearance < ObstacleMargin) p.failure = Category(p.nearest) + (p.clearance < 0 ? " overlap" : $" too close ({p.clearance:F4})");
        return p;
    }

    private static string Category(string obstacle)
    {
        if (obstacle == null) return "?";
        if (obstacle.StartsWith("flak")) return "Flak (" + obstacle.Substring(5) + ")";
        if (obstacle.StartsWith("mesh")) return "building mesh (" + obstacle.Substring(5) + ")";
        if (obstacle.StartsWith("reserved")) return "reserved footprint (" + obstacle.Substring(9) + ")";
        return obstacle;
    }

    private static void GridSample(List<Vector2> poly, float step, Action<Vector2> f)
    {
        float x0 = poly.Min(q => q.x), x1 = poly.Max(q => q.x), z0 = poly.Min(q => q.y), z1 = poly.Max(q => q.y);
        for (float x = x0 + step * 0.5f; x < x1; x += step)
            for (float z = z0 + step * 0.5f; z < z1; z += step)
            {
                var q = new Vector2(x, z);
                if (Inside(poly, q)) f(q);
            }
    }

    // ------------------------------------------------------------------ the probe

    public sealed class Config
    {
        public string family, kind;
        public float scale;
        public float[] angles = new float[3]; // Sight, Jammer, Detector
        public float[] slotY = new float[6];  // R/L per type
        public float minObstacleClearance, minInstallationGap, wallRadius;
        public float[] radialOffsets = new float[3];
        public float[] support = new float[6];
        public string nearest;
    }

    public static void RunBatch()
    {
        int code = 0;
        try { Run(); }
        catch (Exception e) { Debug.LogException(e); code = 1; }
        EditorApplication.Exit(code);
    }

    public static void Run()
    {
        // Informational variants (never the requested matrix): ROW2B_SCALES "0.04,0.045", ROW2B_MINSUPPORT "0.8", ROW2B_FAMILIES "Air".
        string envScales = Environment.GetEnvironmentVariable("ROW2B_SCALES");
        if (!string.IsNullOrEmpty(envScales)) Scales = envScales.Split(',').Select(x => float.Parse(x, CultureInfo.InvariantCulture)).ToArray();
        string envSupport = Environment.GetEnvironmentVariable("ROW2B_MINSUPPORT");
        if (!string.IsNullOrEmpty(envSupport)) MinSupport = float.Parse(envSupport, CultureInfo.InvariantCulture);
        string envFamilies = Environment.GetEnvironmentVariable("ROW2B_FAMILIES");
        string outDir = Environment.GetEnvironmentVariable("ROW2B_OUT") ?? "Temp";
        Directory.CreateDirectory(outDir);
        var ci = CultureInfo.InvariantCulture;
        var catalog = ConstructionSettings.Load().BuildingCatalog;
        var report = new StringBuilder("Row 2 Boxes 4-6 - Checkpoint 2 wall placement probe (base-root units; runtime base scale 6.5)\n");
        report.AppendLine($"Margins: {ObstacleMargin} to existing geometry, {InstallationGap} between installations; base support >= {MinSupport:P0} within {SupportTolerance} of the slot height.");
        report.AppendLine("Envelope = convex hull of static model + 360 deg discs of spinning parts + camera swept over +-45 deg, L1 and L2 together (conservative).\n");
        var table = new StringBuilder("family,scale,type,angle,side,valid,failure,clearance,nearest,support,flatness,slotY\n");
        var configs = new List<Config>();

        // Envelopes per type and scale (L1 u L2).
        var envs = new Dictionary<(int, float), Envelope>();
        foreach (float sc in Scales)
            for (int t = 0; t < Types.Length; t++)
            {
                var l1 = BuildEnvelope(AssetDatabase.LoadAssetAtPath<GameObject>(InstallationModelBuilder.Find(Types[t].kind, 1).PrefabPath), sc);
                var l2 = BuildEnvelope(AssetDatabase.LoadAssetAtPath<GameObject>(InstallationModelBuilder.Find(Types[t].kind, 2).PrefabPath), sc);
                var u = Union(l1, l2);
                envs[(t, sc)] = u;
                float w = u.hull.Max(q => q.x) - u.hull.Min(q => q.x), d = u.hull.Max(q => q.y) - u.hull.Min(q => q.y);
                report.AppendLine($"Envelope {Types[t].name} @ {sc:F3}: {w:F4} x {d:F4} (x by z), height {u.height:F4} ({u.height * 6.5f:F3} world), sweep radius {u.spinRadius:F4}, lowest moving part {u.movingMinY:F4}");
            }

        foreach (Family f in Families.Where(x => string.IsNullOrEmpty(envFamilies) || envFamilies.Split(',').Contains(x.name)))
        {
            BaseGeometry g = LoadBase(f, catalog);
            report.AppendLine().AppendLine($"=== {f.name}").Append(g.log);
            foreach (float sc in Scales)
            {
                int n = Mathf.RoundToInt((AngleMax - AngleMin) / AngleStep) + 1;
                var R = new Placement[Types.Length, n];
                var L = new Placement[Types.Length, n];
                report.AppendLine($"--- {f.name} @ scale {sc:F3}");
                for (int t = 0; t < Types.Length; t++)
                {
                    Envelope env = envs[(t, sc)];
                    for (int i = 0; i < n; i++)
                    {
                        float ang = AngleMin + i * AngleStep;
                        // Best common radial offset: both sides valid, then the largest clearance; else keep the centreline result.
                        Placement bestR = null, bestL = null; float bestScore = float.NegativeInfinity;
                        foreach (float off in RadialOffsets)
                        {
                            var pr = Evaluate(g, env, ang, true, off);
                            var pl = Evaluate(g, env, ang, false, off);
                            bool ok = pr.failure == null && pl.failure == null;
                            float score = (ok ? 1000f : 0f) + Mathf.Min(pr.support, pl.support) + (ok ? Mathf.Min(pr.clearance, pl.clearance) : 0f) - Mathf.Abs(off);
                            if (off == 0f && bestR == null) { bestR = pr; bestL = pl; bestScore = score; }
                            if (score > bestScore) { bestR = pr; bestL = pl; bestScore = score; }
                        }

                        R[t, i] = bestR;
                        L[t, i] = bestL;
                        foreach (var p in new[] { R[t, i], L[t, i] })
                            table.AppendLine(string.Join(",", f.name, sc.ToString("F3", ci), Types[t].name, ang.ToString("F1", ci), p.right ? "R" : "L",
                                p.failure == null ? "1" : "0", "\"" + (p.failure ?? "") + "\"", p.clearance.ToString("F4", ci), p.nearest, p.support.ToString("F2", ci),
                                p.flatness.ToString("F4", ci), p.slotY.ToString("F4", ci)));
                    }

                    report.AppendLine($"  {Types[t].name,-12} valid (both sides): {Intervals(n, i => R[t, i].failure == null && L[t, i].failure == null)}");
                    report.AppendLine($"  {"",-12} by angle: {Reasons(n, i => R[t, i].failure ?? L[t, i].failure)}");
                }

                // Ordered triples.
                var valid = new List<int>[Types.Length];
                for (int t = 0; t < Types.Length; t++) valid[t] = Enumerable.Range(0, n).Where(i => R[t, i].failure == null && L[t, i].failure == null).ToList();
                var gapCache = new Dictionary<long, float>();
                float Gap(int ta, int ia, int tb, int ib)
                {
                    long key = ((long)(ta * 4 + tb) << 32) | (uint)(ia * 1000 + ib);
                    if (gapCache.TryGetValue(key, out float v)) return v;
                    v = Mathf.Min(FastDistance(R[ta, ia].hull, R[ta, ia].box, R[tb, ib].hull, R[tb, ib].box),
                                  FastDistance(L[ta, ia].hull, L[ta, ia].box, L[tb, ib].hull, L[tb, ib].box));
                    gapCache[key] = v;
                    return v;
                }
                Config compact = null, balanced = null;
                int count = 0;
                foreach (int s in valid[0])
                    foreach (int j in valid[1].Where(j => j > s))
                    {
                        float gSJ = Gap(0, s, 1, j);
                        if (gSJ < InstallationGap) continue;
                        foreach (int d in valid[2].Where(d => d > j))
                        {
                            float gJD = Gap(1, j, 2, d);
                            if (gJD < InstallationGap) continue;
                            float gSD = Gap(0, s, 2, d);
                            if (gSD < InstallationGap) continue;
                            count++;
                            float minGap = Mathf.Min(gSJ, Mathf.Min(gJD, gSD));
                            var idx = new[] { s, j, d };
                            float minObs = float.MaxValue; string near = null;
                            for (int t = 0; t < 3; t++)
                                foreach (var p in new[] { R[t, idx[t]], L[t, idx[t]] })
                                    if (p.clearance < minObs) { minObs = p.clearance; near = $"{Types[t].name} {(p.right ? "R" : "L")} -> {p.nearest}"; }
                            Config Make(string kind)
                            {
                                var c = new Config { family = f.name, kind = kind, scale = sc, minObstacleClearance = minObs, minInstallationGap = minGap, nearest = near, wallRadius = g.wallRadius };
                                for (int t = 0; t < 3; t++) { c.angles[t] = R[t, idx[t]].angle; c.slotY[2 * t] = R[t, idx[t]].slotY; c.slotY[2 * t + 1] = L[t, idx[t]].slotY; c.radialOffsets[t] = R[t, idx[t]].radialOffset; c.support[2 * t] = R[t, idx[t]].support; c.support[2 * t + 1] = L[t, idx[t]].support; }
                                return c;
                            }
                            float score = Mathf.Min(minObs, minGap);
                            if (compact == null || d < Mathf.RoundToInt((compact.angles[2] - AngleMin) / AngleStep) ||
                                (d == Mathf.RoundToInt((compact.angles[2] - AngleMin) / AngleStep) && score > Mathf.Min(compact.minObstacleClearance, compact.minInstallationGap)))
                                compact = Make("compact");
                            if (balanced == null || score > Mathf.Min(balanced.minObstacleClearance, balanced.minInstallationGap))
                                balanced = Make("balanced");
                        }
                    }

                report.AppendLine($"  ordered triples Sight < Jammer < Detector with gaps >= {InstallationGap}: {count}");
                foreach (var c in new[] { compact, balanced })
                {
                    if (c == null) continue;
                    configs.Add(c);
                    report.AppendLine($"  {c.kind,-9}: Sight {c.angles[0]:F1}, Jammer {c.angles[1]:F1}, Detector {c.angles[2]:F1} deg; radial offsets {string.Join("/", c.radialOffsets.Select(o => o.ToString("+0.000;-0.000")))}; support R/L {string.Join(" ", c.support.Select(x => x.ToString("P0")))}; min clearance to existing {c.minObstacleClearance:F4} ({c.nearest}); min gap between installations {c.minInstallationGap:F4}");
                }

                if (count == 0) report.AppendLine("  NO valid configuration at this scale.");
            }

            g.sampler.Dispose();
        }

        File.WriteAllText(Path.Combine(outDir, "probe_report.txt"), report.ToString());
        File.WriteAllText(Path.Combine(outDir, "probe_table.csv"), table.ToString());
        var json = new StringBuilder("[\n");
        json.Append(string.Join(",\n", configs.Select(c => string.Format(ci,
            "{{\"family\":\"{0}\",\"kind\":\"{1}\",\"scale\":{2},\"sight\":{3},\"jammer\":{4},\"detector\":{5},\"wallRadius\":{6},\"y\":[{7}],\"minClear\":{8},\"minGap\":{9},\"offsets\":[{10}]}}",
            c.family, c.kind, c.scale, c.angles[0], c.angles[1], c.angles[2], c.wallRadius, string.Join(",", c.slotY.Select(y => y.ToString("F5", ci))), c.minObstacleClearance, c.minInstallationGap, string.Join(",", c.radialOffsets.Select(o => o.ToString("F4", ci)))))));
        json.Append("\n]\n");
        File.WriteAllText(Path.Combine(outDir, "probe_configs.json"), json.ToString());
        Debug.Log(report.ToString());
    }

    private static string Intervals(int n, Func<int, bool> ok)
    {
        var parts = new List<string>();
        int start = -1;
        for (int i = 0; i <= n; i++)
        {
            bool v = i < n && ok(i);
            if (v && start < 0) start = i;
            if (!v && start >= 0) { parts.Add($"{AngleMin + start * AngleStep:F1}-{AngleMin + (i - 1) * AngleStep:F1}"); start = -1; }
        }
        return parts.Count == 0 ? "NONE" : string.Join(", ", parts);
    }

    private static string Reasons(int n, Func<int, string> reason)
    {
        var parts = new List<string>();
        int start = 0;
        string Key(string r) => r == null ? "OK" : System.Text.RegularExpressions.Regex.Replace(r, @"\s*(overlap|too close \([0-9.\-]+\)|[0-9]+%|rises [0-9.\-]+.*)$", "").Trim();
        for (int i = 1; i <= n; i++)
        {
            if (i < n && Key(reason(i)) == Key(reason(start))) continue;
            parts.Add($"{AngleMin + start * AngleStep:F1}-{AngleMin + (i - 1) * AngleStep:F1} {Key(reason(start))}");
            start = i;
        }
        return string.Join(" | ", parts);
    }
}
