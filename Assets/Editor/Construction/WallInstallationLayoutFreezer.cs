using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;
using P = WallInstallationProbe;

/// <summary>
/// Row 2 Boxes 4-6, Checkpoint 3: freezes the APPROVED wall-installation layout (Checkpoint 2 / 2b, approved
/// 2026-12-01) into Assets/Data/Construction/WallInstallationLayout.asset. Positions are computed once from the
/// approved angles, radial offsets, yaw offsets, scales and plinths on the measured wall, the wall seat is sampled
/// with the probe's support rule, and every placement is re-verified on all nine foundations (support >= 90 %,
/// 0.002 to existing geometry incl. the entrance corridor and hangars, 0.003 between installations, full animation
/// sweep). Reads the foundation prefabs only; never modifies them. ModularFoundationBuilder then builds the slots.
/// </summary>
public static class WallInstallationLayoutFreezer
{
    public const string AssetPath = ModularFoundationBuilder.DataDir + "/WallInstallationLayout.asset";

    public struct Approved
    {
        public BuildingType type;
        public float angle, radialOffset, yawOffset, plinthDepth;
    }

    public struct FamilySpec
    {
        public string layoutName;
        public BaseLayoutFamily family;
        public string probeFamily; // WallInstallationProbe.Families name of the representative foundation
        public float scale;
        public Approved[] items;   // Sight, Jammer, Detector
    }

    // Approved 2026-12-01 (Checkpoint 2B review + final Sight Tower corridor investigation).
    public static readonly FamilySpec[] ApprovedSpecs =
    {
        new FamilySpec { layoutName = "Ground", family = BaseLayoutFamily.Ground, probeFamily = "Ground", scale = 0.050f, items = new[]
        {
            new Approved { type = BuildingType.SightTower, angle = 27f, radialOffset = -0.003f },
            new Approved { type = BuildingType.JammerTower, angle = 36f, radialOffset = -0.003f },
            new Approved { type = BuildingType.Detector, angle = 76f, radialOffset = 0f },
        } },
        new FamilySpec { layoutName = "Heli", family = BaseLayoutFamily.GroundHeli, probeFamily = "Heli", scale = 0.050f, items = new[]
        {
            new Approved { type = BuildingType.SightTower, angle = 27f, radialOffset = -0.003f },
            new Approved { type = BuildingType.JammerTower, angle = 36f, radialOffset = -0.003f },
            new Approved { type = BuildingType.Detector, angle = 76f, radialOffset = 0f },
        } },
        new FamilySpec { layoutName = "Air", family = BaseLayoutFamily.Air, probeFamily = "Air", scale = 0.055f, items = new[]
        {
            // Sight Tower: 21.5 deg kept; radial offset -0.005 raises the entrance-corridor clearance (0.0032/0.0029 at -0.006).
            new Approved { type = BuildingType.SightTower, angle = 21.5f, radialOffset = -0.005f },
            new Approved { type = BuildingType.JammerTower, angle = 27f, radialOffset = -0.004f, plinthDepth = 0.022f },
            new Approved { type = BuildingType.Detector, angle = 48.5f, radialOffset = -0.003f, yawOffset = 5f, plinthDepth = 0.022f },
        } },
    };

    [MenuItem("Tools/IRONVEIL/Modular Bases/Freeze Approved Wall Installation Layout")]
    public static void FreezeFromMenu() => Debug.Log(Freeze());

    public static void FreezeBatch()
    {
        int code = 0;
        try
        {
            string log = Freeze();
            ModularFoundationBuilder.WriteOut("wall_freeze_report.txt", log);
            Debug.Log(log);
            if (log.Contains("FAIL")) code = 1;
        }
        catch (Exception e) { Debug.LogException(e); code = 1; }
        EditorApplication.Exit(code);
    }

    private static P.Envelope Envelope(BuildingType type, float scale)
    {
        InstallationModelBuilder.Kind kind = type == BuildingType.SightTower ? InstallationModelBuilder.Kind.SightTower
            : type == BuildingType.JammerTower ? InstallationModelBuilder.Kind.JammerTower : InstallationModelBuilder.Kind.Detector;
        P.Envelope l1 = P.BuildEnvelope(AssetDatabase.LoadAssetAtPath<GameObject>(InstallationModelBuilder.Find(kind, 1).PrefabPath), scale);
        P.Envelope l2 = P.BuildEnvelope(AssetDatabase.LoadAssetAtPath<GameObject>(InstallationModelBuilder.Find(kind, 2).PrefabPath), scale);
        return P.Union(l1, l2);
    }

    public static string Freeze()
    {
        var ci = CultureInfo.InvariantCulture;
        var log = new StringBuilder("=== Freeze approved wall installation layout ===\n");
        BuildingCatalog catalog = AssetDatabase.LoadAssetAtPath<BuildingCatalog>(ModularFoundationBuilder.CatalogPath);
        var families = new List<WallInstallationLayout.FamilyLayout>();
        int fails = 0;

        foreach (FamilySpec fs in ApprovedSpecs)
        {
            P.Family probeFamily = P.Families.First(f => f.name == fs.probeFamily);
            P.BaseGeometry g = P.LoadBase(probeFamily, catalog);
            var fl = new WallInstallationLayout.FamilyLayout
            {
                layoutName = fs.layoutName, family = fs.family, instanceScale = fs.scale, centre = g.centre, wallRadius = g.wallRadius,
                baseTypes = ModularFoundationBuilder.Bases.Where(b => b.family == fs.family).Select(b => b.baseType).ToArray(),
            };
            log.AppendLine($"--- {fs.layoutName} @ {fs.scale:F3} for [{string.Join(", ", fl.baseTypes)}]");
            log.Append(g.log);

            var envs = new Dictionary<BuildingType, P.Envelope>();
            var supports = new Dictionary<BuildingType, List<Vector2>>();
            for (int i = 0; i < fs.items.Length; i++)
            {
                Approved a = fs.items[i];
                P.Envelope env = Envelope(a.type, fs.scale);
                List<Vector2> support = null;
                if (a.plinthDepth > 0f) env = P.WithPlinth(env, a.plinthDepth, out support);
                envs[a.type] = env; supports[a.type] = support;

                float rad = a.angle * Mathf.Deg2Rad;
                float radius = g.wallRadius + a.radialOffset;
                Vector2 pr = g.centre + new Vector2(Mathf.Sin(rad), Mathf.Cos(rad)) * radius;
                float yawR = a.angle + a.yawOffset;
                // Symmetric reserved footprint (slot frame) covering the whole envelope (L1 + L2, sweeps, plinth).
                Vector2 footprint = new Vector2(2f * env.hull.Max(q => Mathf.Abs(q.x)), 2f * env.hull.Max(q => Mathf.Abs(q.y)));
                footprint = new Vector2(Mathf.Ceil(footprint.x * 10000f) / 10000f, Mathf.Ceil(footprint.y * 10000f) / 10000f);
                Vector2 topSize = Vector2.zero, bottomSize = Vector2.zero, plinthCentre = Vector2.zero;
                if (a.plinthDepth > 0f)
                {
                    var (top, bottom, c) = P.PlinthRects(env.baseHull, a.plinthDepth);
                    topSize = new Vector2(top[1].x - top[0].x, top[2].y - top[1].y);
                    bottomSize = new Vector2(bottom[1].x - bottom[0].x, bottom[2].y - bottom[1].y);
                    plinthCentre = c;
                }

                foreach (bool right in new[] { true, false })
                {
                    P.Placement pl = P.Evaluate(g, env, a.angle, right, a.radialOffset, a.yawOffset, support);
                    float plinthH = a.plinthDepth > 0f ? P.PlinthHeight : 0f;
                    var pos = new WallInstallationLayout.Position
                    {
                        slotId = WallInstallationLayout.SlotId(a.type, right), type = a.type, right = right, order = i + 1,
                        angleDegrees = a.angle, radialOffset = a.radialOffset, radius = radius, yawOffsetDegrees = a.yawOffset,
                        localPosition = new Vector3(right ? pr.x : 2f * g.centre.x - pr.x, pl.slotY + plinthH, pr.y),
                        yawDegrees = right ? yawR : -yawR,
                        localRotation = Quaternion.Euler(0f, right ? yawR : -yawR, 0f),
                        reservedFootprint = footprint, wallSeatY = pl.slotY, wallSupport = pl.support,
                        plinthDepth = a.plinthDepth, plinthHeight = plinthH, plinthTopSize = topSize, plinthBottomSize = bottomSize, plinthCentre = plinthCentre,
                    };
                    fl.positions.Add(pos);
                    log.AppendLine($"  {pos.slotId,-14} angle {a.angle,5:F1} off {a.radialOffset:+0.000;-0.000;0.000} yawOff {a.yawOffset:+0;-0;0} -> pos ({pos.localPosition.x.ToString("F5", ci)}, {pos.localPosition.y.ToString("F5", ci)}, {pos.localPosition.z.ToString("F5", ci)}) yaw {pos.yawDegrees:F2}; " +
                                   $"seat {pl.slotY:F5}{(a.plinthDepth > 0f ? $" + plinth {plinthH:F3} (depth {a.plinthDepth:F3})" : "")}; footprint {footprint.x:F4} x {footprint.y:F4}; support {pl.support:P1}; nearest {pl.clearance:F4} ({pl.nearest})" +
                                   (pl.failure != null ? "  FAIL " + pl.failure : ""));
                    if (pl.failure != null) fails++;
                }
            }

            fl.positions = fl.positions.OrderBy(p => p.order).ThenBy(p => p.right ? 0 : 1).ToList();
            bool valid = fl.Validate(out string err);
            log.AppendLine($"  structural self-check: {(valid ? "OK" : "FAIL " + err)}");
            if (!valid) fails++;
            g.sampler.Dispose();

            // Re-verify on every foundation of the family (Naval / Rail hangar variants included).
            foreach (var spec in ModularFoundationBuilder.Bases.Where(b => b.family == fs.family))
            {
                var vf = new P.Family { name = spec.baseType, foundation = spec.baseType + " Foundation", hangarNearZ = probeFamily.hangarNearZ };
                P.BaseGeometry vg = P.LoadBase(vf, catalog);
                var placed = new List<(string id, P.Placement p)>();
                float minClr = float.MaxValue, minSup = float.MaxValue, maxSeatDiff = 0f; string near = null;
                foreach (Approved a in fs.items)
                    foreach (bool right in new[] { true, false })
                    {
                        P.Placement pl = P.Evaluate(vg, envs[a.type], a.angle, right, a.radialOffset, a.yawOffset, supports[a.type]);
                        placed.Add((WallInstallationLayout.SlotId(a.type, right), pl));
                        if (pl.failure != null) { fails++; log.AppendLine($"  FAIL {spec.baseType} {WallInstallationLayout.SlotId(a.type, right)}: {pl.failure}"); }
                        if (pl.clearance < minClr) { minClr = pl.clearance; near = $"{WallInstallationLayout.SlotId(a.type, right)} -> {pl.nearest}"; }
                        minSup = Mathf.Min(minSup, pl.support);
                        fl.TryGet(WallInstallationLayout.SlotId(a.type, right), out var fp);
                        maxSeatDiff = Mathf.Max(maxSeatDiff, Mathf.Abs(pl.slotY - fp.wallSeatY));
                        if (Mathf.Abs(Mathf.Abs(pl.position.x - vg.centre.x) - Mathf.Abs(fp.localPosition.x - fl.centre.x)) > 1e-5f || Mathf.Abs(pl.position.y - fp.localPosition.z) > 1e-5f)
                        { fails++; log.AppendLine($"  FAIL {spec.baseType}: wall geometry differs from the representative foundation"); }
                    }

                float minGap = float.MaxValue; string gapPair = null;
                for (int i = 0; i < placed.Count; i++)
                    for (int j = i + 1; j < placed.Count; j++)
                    {
                        float d = P.Distance(placed[i].p.hull, placed[j].p.hull);
                        if (d < minGap) { minGap = d; gapPair = placed[i].id + "/" + placed[j].id; }
                    }
                bool ok = minGap >= P.InstallationGap;
                if (!ok) fails++;
                log.AppendLine($"  verify {spec.baseType,-11}: min support {minSup:P1}, min clearance to existing {minClr:F4} ({near}), min gap between installations {minGap:F4} ({gapPair}){(ok ? "" : " FAIL")}, seat height differs from the frozen value by <= {maxSeatDiff:F5}");
                vg.sampler.Dispose();
            }

            families.Add(fl);
        }

        WallInstallationLayout layout = AssetDatabase.LoadAssetAtPath<WallInstallationLayout>(AssetPath);
        if (layout == null)
        {
            layout = ScriptableObject.CreateInstance<WallInstallationLayout>();
            AssetDatabase.CreateAsset(layout, AssetPath);
        }

        layout.EditorSetFamilies(families);
        EditorUtility.SetDirty(layout);
        AssetDatabase.SaveAssets();
        log.AppendLine($"  saved {AssetPath}: {families.Count} family layouts, {families.Sum(f => f.positions.Count)} positions");
        log.AppendLine(fails == 0 ? "=== RESULT: all placements valid ===" : $"=== RESULT: {fails} FAIL ===");
        return log.ToString();
    }
}
