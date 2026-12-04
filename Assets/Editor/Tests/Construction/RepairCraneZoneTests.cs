using System.Collections.Generic;
using System.Linq;
using Ironveil.Economy;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Ironveil.Construction.Tests
{
    /// <summary>
    /// Refinement phase 2 (2026-12-02): Repair Crane perimeter placement on all nine foundations, the rectangular 8 x 4 tile
    /// healing zones (orientation from the crane, around the base and never toward the entrance), the map tile size,
    /// the 2%-per-minute rate, and the green healing indicator hook (shown only while healing is active).
    /// </summary>
    public class RepairCraneZoneTests
    {
        private const string ConfigPath = "Assets/Data/Economy/HomeBaseResourceConfig.asset";
        private static readonly string[] Foundations =
            { "Tank", "Naval", "Rail", "Heli", "Heli Naval", "Heli Rail", "Air", "Air Naval", "Air Rail" };

        private readonly List<Object> _created = new List<Object>();
        private ConstructionSettings _settings;
        private ResourceManager _resources;
        private int _nextX;

        private sealed class FakeUnit : IRepairableUnit, IRepairIndicatorAnchor
        {
            public string OwnerId { get; set; } = BaseController.PlayerOwnerId;
            public RepairUnitCategory Category { get; set; } = RepairUnitCategory.GroundTroop;
            public bool IsAlive { get; set; } = true;
            public float HealthFraction { get; set; } = 0.5f;
            public Vector3 Position { get => Anchor != null ? Anchor.position : position; set { position = value; if (Anchor != null) Anchor.position = value; } }
            private Vector3 position;
            public Transform Anchor;
            public Transform IndicatorAnchor => Anchor;
            public void Repair(float f) => HealthFraction = Mathf.Min(1f, HealthFraction + f);
        }

        [SetUp]
        public void SetUp()
        {
            _settings = Resources.Load<ConstructionSettings>(ConstructionSettings.ResourcePath);
            if (PlayerHomeBase.HasHomeBase) PlayerHomeBase.Release(PlayerHomeBase.Current);
            RepairCraneService.ClearAll();
            RepairCraneService.Alliances = null;
            ResourceStorageExpansion.Attach();
            _resources = ResourceManager.GetOrCreate();
            _created.Add(_resources.gameObject);
            Assert.IsTrue(_resources.Initialize(AssetDatabase.LoadAssetAtPath<HomeBaseResourceConfig>(ConfigPath)), _resources.LastError);
            _nextX = 0;
        }

        [TearDown]
        public void TearDown()
        {
            RepairCraneService.ClearAll();
            ResourceStorageExpansion.Detach();
            foreach (ResourceManager m in Object.FindObjectsByType<ResourceManager>(FindObjectsInactive.Include)) _created.Add(m.gameObject);
            foreach (BuildingInstance b in Object.FindObjectsByType<BuildingInstance>(FindObjectsInactive.Include))
                if (b.transform.parent == null) _created.Add(b.gameObject);
            foreach (Object o in _created) if (o != null) Object.DestroyImmediate(o);
            _created.Clear();
        }

        private BaseController NewBase(string foundation, float yaw = 0f)
        {
            GameObject root = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>($"Assets/Prefabs/BaseFoundations/{foundation} Foundation.prefab"));
            _created.Add(root);
            root.transform.SetPositionAndRotation(new Vector3(-6000f + 80f * _nextX++, 0f, 0f), Quaternion.Euler(0f, yaw, 0f));
            root.transform.localScale = Vector3.one * 6.5f;
            BaseController c = root.AddComponent<BaseController>();
            c.InitializeIdentity("ZONE_" + foundation.Replace(' ', '_') + "_" + _nextX, foundation);
            Assert.AreEqual(BaseConstruction.InitResult.Initialised, BaseConstruction.InitialiseBase(c, _settings, null, out string e), e);
            c.SetOwner(BaseController.PlayerOwnerId);
            return c;
        }

        private BaseController NewBaseWithCranes(string foundation, float yaw = 0f)
        {
            BaseController b = NewBase(foundation, yaw);
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(b, BuildingType.RepairCrane), foundation);
            return b;
        }

        private static Vector2 LocalXZ(BaseController b, Vector3 world)
        {
            Vector3 l = b.transform.InverseTransformPoint(world);
            return new Vector2(l.x, l.z);
        }

        private static IEnumerable<Vector2> FootprintCorners(BaseController b, BuildingSlot s, float grow = 0f)
        {
            Vector3 local = b.transform.InverseTransformPoint(s.transform.position);
            Quaternion rel = Quaternion.Inverse(b.transform.rotation) * s.transform.rotation;
            for (int k = 0; k < 4; k++)
            {
                Vector3 c = local + rel * new Vector3(((k & 1) == 0 ? -1f : 1f) * (s.ReservedFootprint.x * 0.5f + grow), 0f, ((k & 2) == 0 ? -1f : 1f) * (s.ReservedFootprint.y * 0.5f + grow));
                yield return new Vector2(c.x, c.z);
            }
        }

        private static bool RectsOverlap(Vector2[] a, Vector2[] b)
        {
            // Separating axis test for two convex quads.
            foreach (Vector2[] poly in new[] { a, b })
                for (int i = 0; i < 4; i++)
                {
                    Vector2 e = poly[(i + 1) % 4] - poly[i];
                    var n = new Vector2(-e.y, e.x);
                    float aMin = a.Min(p => Vector2.Dot(p, n)), aMax = a.Max(p => Vector2.Dot(p, n));
                    float bMin = b.Min(p => Vector2.Dot(p, n)), bMax = b.Max(p => Vector2.Dot(p, n));
                    if (aMax < bMin || bMax < aMin) return false;
                }

            return true;
        }

        private static Vector2[] Ordered(IEnumerable<Vector2> corners)
        {
            Vector2[] c = corners.ToArray();
            return new[] { c[0], c[1], c[3], c[2] };
        }

        // ------------------------------------------------------------ placement

        [Test]
        public void PerimeterCranes_StandAlongsideEveryVariant_OutsideTheWalls_BehindTheFlaks_ClearOfEverything()
        {
            foreach (string type in Foundations)
            {
                BaseController b = NewBase(type);
                BaseFoundation f = b.GetComponent<BaseFoundation>();
                BuildingSlot[] slots = b.GetComponentsInChildren<BuildingSlot>(true);
                foreach (BuildingSlot crane in slots.Where(s => s.SlotId == RepairCraneLayout.RightSlotId || s.SlotId == RepairCraneLayout.LeftSlotId))
                {
                    Vector2[] mine = Ordered(FootprintCorners(b, crane));
                    bool right = crane.SlotId == RepairCraneLayout.RightSlotId;
                    // Outside the wall and its snow apron, but close to it (validator surface sampler on the foundation).
                    using (var sampler = new ModularFoundationGeometry.SurfaceSampler(AssetDatabase.LoadAssetAtPath<GameObject>($"Assets/Prefabs/BaseFoundations/{type} Foundation.prefab"), t => t.name == "Helipad"))
                    {
                        Vector2 local = LocalXZ(b, crane.transform.position);
                        float localYaw = Mathf.DeltaAngle(b.transform.eulerAngles.y, crane.transform.eulerAngles.y);
                        sampler.SampleRect(new ModularFoundationGeometry.Rect2(local, crane.ReservedFootprint, localYaw), 9, out float under, out _);
                        Assert.LessOrEqual(under, 0.002f, $"{type} {crane.SlotId}: no wall or apron under the crane");
                        Vector2 radialDir = (local - f.FlakLayout.centre).normalized;
                        float craneAngle = Mathf.Atan2(radialDir.x, radialDir.y);
                        float apron = 0f;
                        for (float da = -6f; da <= 6.01f; da += 1f)
                            for (float r = 0.40f; r <= 0.70f; r += 0.0025f)
                            {
                                float a = craneAngle + da * Mathf.Deg2Rad;
                                float? h = sampler.HeightAt(f.FlakLayout.centre + new Vector2(Mathf.Sin(a), Mathf.Cos(a)) * r);
                                if (h.HasValue && h.Value > 0.002f) apron = Mathf.Max(apron, r);
                            }

                        float inner = (local - f.FlakLayout.centre).magnitude - crane.ReservedFootprint.y * 0.5f;
                        Assert.That(inner - apron, Is.InRange(0f, 0.02f), $"{type} {crane.SlotId}: close to the wall (inner edge {inner:F4}, apron edge {apron:F4})");
                    }

                    foreach (Vector2 c in mine)
                    {
                        Assert.Less(c.y, f.FlakLayout.frontLimitZ, $"{type} {crane.SlotId}: alongside the base, not in front of the entrance");
                        Assert.Greater(Mathf.Abs(c.x), f.FlakLayout.clearHalfWidth, $"{type}: never in the entrance approach");
                    }

                    // Follows the curved wall: long axis (slot X) tangent to the wall circle, open bay facing straight out.
                    Vector3 axis = b.transform.InverseTransformDirection(crane.transform.right);
                    Vector3 bayDir = b.transform.InverseTransformDirection(crane.transform.forward);
                    Vector2 radial = (LocalXZ(b, crane.transform.position) - f.FlakLayout.centre).normalized;
                    Assert.Less(Mathf.Abs(axis.x * radial.x + axis.z * radial.y), 0.01f, $"{type} {crane.SlotId}: tangent to the curved wall");
                    Assert.Greater(bayDir.x * radial.x + bayDir.z * radial.y, 0.999f, $"{type} {crane.SlotId}: open bay facing out from the wall");
                    // Behind the Flak arcs: no Flak / wall installation footprint closer than 0.01 base units.
                    foreach (BuildingSlot other in slots.Where(s => s != crane && !BaseInteractionTarget.IsCentralSlot(s)))
                        Assert.IsFalse(RectsOverlap(Ordered(FootprintCorners(b, crane, 0.005f)), Ordered(FootprintCorners(b, other, 0.005f))),
                            $"{type}: {crane.SlotId} too close to {other.SlotId}");
                    float lastFlakZ = slots.Where(s => s.Accepts(BuildingType.Flak) && (s.SlotId.StartsWith("Flak_R") == right))
                        .SelectMany(s => FootprintCorners(b, s)).Min(p => p.y);
                    Assert.Less(mine.Max(p => p.y), lastFlakZ, $"{type} {crane.SlotId}: after the Flak defences along the perimeter");
                }
            }
        }

        [Test]
        public void ServiceCranes_KeepTheirApprovedWaterAndTrackPositions()
        {
            RepairCraneLayout layout = _settings.RepairCraneLayout;
            // Moved only by the 1.25x size growth (world check: >= 0.025 inside the river, >= 0.0134 outside the rail
            // corridor, ~0.015 clear of each hangar on every generated Naval / Rail-family base).
            Assert.AreEqual(new Vector3(0.138f, 0f, 0.85f), layout.ForBaseType("Naval").serviceCrane.localPosition);
            Assert.AreEqual(new Vector3(0.128f, 0f, 0.92f), layout.ForBaseType("Air Naval").serviceCrane.localPosition);
            Assert.AreEqual(new Vector3(-0.154f, 0f, 1.029f), layout.ForBaseType("Rail").serviceCrane.localPosition);
            Assert.AreEqual(new Vector3(-0.164f, 0f, 1.103f), layout.ForBaseType("Air Rail").serviceCrane.localPosition);
            Vector2 fp = layout.ForBaseType("Naval").serviceCrane.reservedFootprint;
            Assert.AreEqual(0.1375f, fp.x, 1e-5f, "1.25x footprint length");
            Assert.AreEqual(0.0633f * 1.25f, fp.y, 2e-4f, "1.25x footprint depth");
            foreach (string t in new[] { "Naval", "Heli Naval", "Air Naval" })
                Assert.AreEqual(RepairCraneSeat.Water, layout.ForBaseType(t).serviceCrane.seat, t + ": the dock crane stays in the water");
            foreach (string t in new[] { "Rail", "Heli Rail", "Air Rail" })
                Assert.AreEqual(RepairCraneSeat.Terrain, layout.ForBaseType(t).serviceCrane.seat, t + ": the track crane stays beside the tracks");
            foreach (string t in new[] { "Tank", "Heli", "Air" }) Assert.AreEqual(2, layout.ForBaseType(t).CraneCount);
            foreach (string t in new[] { "Naval", "Rail", "Heli Naval", "Heli Rail", "Air Naval", "Air Rail" }) Assert.AreEqual(3, layout.ForBaseType(t).CraneCount);
        }

        // ------------------------------------------------------------ zones

        [Test]
        public void TileSize_IsTheDedicatedHalfMetreGameplayTile_ZoneIs4x2Metres()
        {
            Assert.AreEqual(0.5f, RepairCraneSettings.DefaultTileSizeWorldUnits, 0f, "approved gameplay tile");
            Assert.AreEqual(0.5f, _settings.RepairCraneSettings.TileSizeWorldUnits, 0f, "configured in the asset");
            Assert.AreEqual(0.5f, RepairCraneSettings.TileSize(_settings.RepairCraneSettings), 0f);
            Assert.AreEqual(0.5f, RepairCraneSettings.TileSize(null), 0f, "fallback without an asset");
            Assert.AreEqual(4f, RepairCraneSettings.LengthTiles(_settings.RepairCraneSettings) * RepairCraneSettings.TileSize(_settings.RepairCraneSettings), 1e-6f, "8 tiles = 4 m");
            Assert.AreEqual(2f, RepairCraneSettings.BreadthTiles(_settings.RepairCraneSettings) * RepairCraneSettings.TileSize(_settings.RepairCraneSettings), 1e-6f, "4 tiles = 2 m");
        }

        [Test]
        public void Zones_AreRectangles_8x4Tiles_AlongTheCrane_AroundTheBase_NotTowardTheEntrance()
        {
            float tile = RepairCraneSettings.TileSize(_settings.RepairCraneSettings);
            foreach (string type in Foundations)
            {
                BaseController b = NewBaseWithCranes(type, 23f * _nextX);
                var zones = new List<RepairCraneZones.Zone>();
                int n = RepairCraneZones.Collect(b, zones);
                Assert.AreEqual(_settings.RepairCraneLayout.ForBaseType(type).CraneCount, n, type + ": one zone per crane");
                BaseFoundation f = b.GetComponent<BaseFoundation>();
                foreach (RepairCraneZones.Zone z in zones)
                {
                    Assert.AreEqual(8f * tile, z.length, 1e-4f, type + " length 8 tiles");
                    Assert.AreEqual(4f * tile, z.breadth, 1e-4f, type + " breadth 4 tiles");
                    Assert.AreEqual(4f, z.length, 1e-4f, type + ": 4 m");
                    Assert.AreEqual(2f, z.breadth, 1e-4f, type + ": 2 m");
                    Assert.AreEqual(0f, Vector3.Dot(z.lengthAxis, z.breadthAxis), 1e-4f, "length and breadth perpendicular at the crane");
                    BuildingSlot slot = BuildingUpgrades.FindSlots(b, BuildingType.RepairCrane).First(s => s.SlotId == z.slotId);
                    Assert.AreEqual(1f, Mathf.Abs(Vector3.Dot(z.lengthAxis, slot.transform.right)), 1e-4f, "length follows the crane's long axis");
                    Assert.AreEqual(1f, Vector3.Dot(z.breadthAxis, slot.transform.forward), 1e-4f, "breadth through the crane's open bay");
                    Assert.IsTrue(z.Contains(slot.transform.position), "the zone starts at the crane and covers it");

                    var outline = new List<Vector3>();
                    z.GetOutline(outline);
                    bool perimeter = z.slotId == RepairCraneLayout.RightSlotId || z.slotId == RepairCraneLayout.LeftSlotId;
                    Assert.AreEqual(perimeter, z.curved, $"{type} {z.slotId}: perimeter zones follow the curved wall, service zones stay straight");
                    if (perimeter)
                    {
                        // A curved band hugging the wall: constant radii about the wall centre, 4 m of arc on its centre line.
                        Vector3 wallCentre = b.transform.TransformPoint(new Vector3(f.FlakLayout.centre.x, 0f, f.FlakLayout.centre.y));
                        float middle = (z.innerRadius + z.outerRadius) * 0.5f;
                        Assert.AreEqual(z.breadth, z.outerRadius - z.innerRadius, 1e-4f, "radial width 4 tiles");
                        Assert.AreEqual(z.length, Mathf.Abs(z.sweep) * middle, 1e-3f, "8 tiles of arc along the band's centre line");
                        Vector3 toCrane = slot.transform.position - wallCentre; toCrane.y = 0f;
                        Assert.AreEqual(toCrane.magnitude - slot.ReservedFootprint.y * b.transform.lossyScale.x * 0.5f, z.innerRadius, 1e-3f, "starts at the crane's wall-side edge");
                        for (int i = 0; i < outline.Count / 2; i++)
                        {
                            Vector3 d = outline[i] - wallCentre; d.y = 0f;
                            Assert.AreEqual(z.innerRadius, d.magnitude, 1e-3f, "the inner edge follows the wall curve");
                        }

                        Vector3 along = b.transform.InverseTransformDirection(z.lengthAxis);
                        Assert.Less(along.z, -0.9f, $"{type} {z.slotId}: runs toward the back of the base, never toward the entrance");
                        Assert.Less(LocalXZ(b, z.ArcPoint(1f, middle)).y, LocalXZ(b, z.ArcPoint(0f, middle)).y, $"{type} {z.slotId}: the band ends further back than it starts");
                        foreach (Vector3 c in outline)
                        {
                            Vector2 l = LocalXZ(b, c);
                            Assert.Less(l.y, f.FlakLayout.frontLimitZ, $"{type} {z.slotId}: never reaches the entrance approach");
                            Assert.Greater(Mathf.Abs(l.x), f.FlakLayout.clearHalfWidth, $"{type}: outside the entrance corridor");
                        }

                        // Inside / outside the band.
                        Assert.IsTrue(z.Contains(z.ArcPoint(0.5f, middle)), "band middle");
                        Assert.IsTrue(z.Contains(z.ArcPoint(0.97f, z.outerRadius - 0.05f)), "far outer corner");
                        Assert.IsFalse(z.Contains(z.ArcPoint(0.5f, z.outerRadius + 0.05f)), "just past the breadth");
                        Assert.IsFalse(z.Contains(z.ArcPoint(0.5f, z.innerRadius - 0.05f)), "on the wall side of the crane");
                        Assert.IsFalse(z.Contains(z.ArcPoint(1f + 0.05f / z.length, middle)), "just past the end of the arc");
                        Assert.IsFalse(z.Contains(z.ArcPoint(-0.05f / z.length, middle)), "in front of the crane");
                    }
                }

                // Unit positions: inside a zone -> in range; the old circle's points outside every zone -> out of range.
                Assert.IsTrue(RepairCraneService.IsInRange(b, zones[0].centre));
                Assert.IsFalse(RepairCraneService.IsInRange(b, b.transform.TransformPoint(new Vector3(0f, 0f, 0.6f))), type + ": in front of the entrance is not a healing zone");
                RepairCraneZones.Zone first = zones[0];
                float mid = (first.innerRadius + first.outerRadius) * 0.5f;
                Assert.IsFalse(RepairCraneService.IsInRange(b, first.ArcPoint(0.5f, first.outerRadius + 0.05f)), "just past the breadth");
                Assert.IsFalse(RepairCraneService.IsInRange(b, first.ArcPoint(1f + 0.05f / first.length, mid)), "just past the length");
            }
        }

        [Test]
        public void NoCranes_NoZones()
        {
            BaseController b = NewBase("Tank");
            var zones = new List<RepairCraneZones.Zone>();
            Assert.AreEqual(0, RepairCraneZones.Collect(b, zones), "zones exist only for standing cranes");
        }

        // ------------------------------------------------------------ rate and indicator

        [Test]
        public void HealingRate_TwoPercentPerMinute_FullRepairIn50Minutes()
        {
            BaseController b = NewBaseWithCranes("Tank");
            var zones = new List<RepairCraneZones.Zone>();
            RepairCraneZones.Collect(b, zones);
            var unit = new FakeUnit { HealthFraction = 0f, Position = zones[0].centre };
            Assert.AreEqual(RepairEligibility.Eligible, RepairCraneService.TryBeginRepair(b, unit));
            RepairCraneService.Tick(60f);
            Assert.AreEqual(0.02f, unit.HealthFraction, 1e-5f, "2% of max HP after one minute");
            for (int minute = 2; minute <= 49; minute++) RepairCraneService.Tick(60f);
            Assert.AreEqual(0.98f, unit.HealthFraction, 1e-4f, "98% after 49 minutes");
            Assert.IsTrue(RepairCraneService.IsRepairing(unit));
            RepairCraneService.Tick(60f);
            Assert.AreEqual(1f, unit.HealthFraction, 1e-4f, "full after 50 minutes");
            RepairCraneService.Tick(0.5f); // float rounding: the last few millionths
            Assert.IsFalse(RepairCraneService.IsRepairing(unit), "session completed");
        }

        [Test]
        public void HealingIndicator_OnlyWhileHealingIsActive()
        {
            BaseController b = NewBaseWithCranes("Naval");
            var zones = new List<RepairCraneZones.Zone>();
            RepairCraneZones.Collect(b, zones);
            var go = new GameObject("Fake Unit");
            go.transform.localScale = new Vector3(0.35f, 0.25f, 0.55f); // a scaled unit root: the + must stay uniform
            _created.Add(go);
            GameObject body = GameObject.CreatePrimitive(PrimitiveType.Cube);
            body.transform.SetParent(go.transform, false);
            var unit = new FakeUnit { Anchor = go.transform, HealthFraction = 0.5f };
            unit.Position = zones[0].centre;

            // Outside every zone: no session, no indicator.
            var outside = new FakeUnit { Anchor = new GameObject("Outside Unit").transform };
            _created.Add(outside.Anchor.gameObject);
            outside.Position = b.transform.TransformPoint(new Vector3(0f, 0f, 3f));
            Assert.AreEqual(RepairEligibility.OutOfRange, RepairCraneService.TryBeginRepair(b, outside));
            Assert.IsFalse(RepairHealingIndicators.IsShown(outside));

            // Ineligible (a train at a Naval base): none.
            var train = new FakeUnit { Anchor = new GameObject("Train").transform, Category = RepairUnitCategory.Train };
            _created.Add(train.Anchor.gameObject);
            train.Position = zones[0].centre;
            Assert.AreEqual(RepairEligibility.TrainsNeedRailBase, RepairCraneService.TryBeginRepair(b, train));
            Assert.IsFalse(RepairHealingIndicators.IsShown(train));

            // Healing: the green + appears above the unit.
            Assert.AreEqual(RepairEligibility.Eligible, RepairCraneService.TryBeginRepair(b, unit));
            Assert.IsTrue(RepairHealingIndicators.IsShown(unit), "shown while healing");
            RepairHealingIndicator indicator = RepairHealingIndicators.Get(unit);
            Assert.AreEqual("+", indicator.Glyph.text);
            Color glyph = indicator.Glyph.color;
            Assert.That(glyph.g, Is.GreaterThan(0.9f), "green"); Assert.That(glyph.r, Is.LessThan(0.4f)); Assert.That(glyph.b, Is.LessThan(0.4f));
            Assert.Greater(indicator.transform.position.y, body.GetComponent<Renderer>().bounds.max.y, "above the unit");
            Assert.IsFalse(indicator.transform.IsChildOf(go.transform), "not parented to the unit: never inherits its scale");
            Vector3 s = indicator.transform.lossyScale;
            Assert.AreEqual(s.x, s.y, 1e-5f, "uniform size"); Assert.AreEqual(s.x, s.z, 1e-5f);
            // Task 2 fix (2026-12-03): sized to the unit (0.25 tall, 0.55 long here), no longer a fixed 0.5-unit minimum.
            Assert.AreEqual(RepairHealingIndicator.GlyphHeightFor(0.25f, 0.55f), indicator.GlyphHeight, 1e-3f);
            Assert.AreEqual(indicator.GlyphHeight / RepairHealingIndicator.BaseGlyphHeight, s.x, 1e-4f);
            // Final adjustment: a dark outline (same glyph, larger, behind the green one, drawn first).
            Assert.IsNotNull(indicator.Outline, "outline glyph");
            Assert.AreEqual("+", indicator.Outline.text);
            Assert.IsTrue(indicator.Outline.transform.IsChildOf(indicator.transform));
            Assert.Less(indicator.Outline.color.grayscale, 0.15f, "dark outline");
            Assert.AreEqual(RepairHealingIndicator.OutlineScale, indicator.Outline.transform.localScale.x, 1e-5f);
            Assert.Greater(indicator.Outline.transform.localPosition.z, 0f, "behind the glyph (away from the camera)");
            Assert.Less(indicator.Outline.GetComponent<MeshRenderer>().sortingOrder, indicator.Glyph.GetComponent<MeshRenderer>().sortingOrder, "drawn before the glyph");
            Assert.AreEqual(1, RepairHealingIndicators.Count);

            // Leaving the zone ends healing: the indicator disappears in the same tick.
            unit.Position = b.transform.TransformPoint(new Vector3(0f, 0f, 3f));
            RepairCraneService.Tick(1f);
            Assert.IsFalse(RepairCraneService.IsRepairing(unit));
            Assert.IsFalse(RepairHealingIndicators.IsShown(unit), "gone as soon as healing stops");
            Assert.IsTrue(indicator == null, "destroyed");

            // Back in, healed to full: shown, then removed on completion.
            unit.Position = zones[0].centre;
            unit.HealthFraction = 0.995f;
            Assert.AreEqual(RepairEligibility.Eligible, RepairCraneService.TryBeginRepair(b, unit));
            Assert.IsTrue(RepairHealingIndicators.IsShown(unit));
            RepairCraneService.Tick(60f);
            Assert.IsFalse(RepairHealingIndicators.IsShown(unit), "healing complete: hidden");

            // Base captured mid-repair: hidden immediately.
            unit.HealthFraction = 0.5f;
            Assert.AreEqual(RepairEligibility.Eligible, RepairCraneService.TryBeginRepair(b, unit));
            b.SetOwner("ENEMY_1");
            Assert.IsFalse(RepairHealingIndicators.IsShown(unit), "base lost: hidden");
            Assert.AreEqual(0, RepairHealingIndicators.Count);
        }
    }
}
