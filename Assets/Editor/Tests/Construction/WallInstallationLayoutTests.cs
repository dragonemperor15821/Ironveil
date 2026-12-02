using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Ironveil.Construction.Tests
{
    /// <summary>
    /// Row 2 Boxes 4-6, Checkpoint 3: the frozen WallInstallationLayout and the six wall slots it adds to each of the
    /// nine foundations. Pins the approved values (Ground/Heli 0.050 S27/J36/D76; Air 0.055 S21.5/J27/D48.5, Detector yaw
    /// +5, 0.022 plinths) and proves the existing 7 interior and 28 Flak slots are unchanged and keep their order.
    /// </summary>
    public class WallInstallationLayoutTests
    {
        private static readonly string[] InteriorIds =
            { "BaseCommand", "MilitaryCentral", "PowerPlant", "FactoryRefinery", "ResourceOptimiser", "GroupExtension", "MilitaryOffice" };

        private WallInstallationLayout _layout;
        private FlakLayoutCatalog _flak;

        [SetUp]
        public void SetUp()
        {
            _layout = AssetDatabase.LoadAssetAtPath<WallInstallationLayout>(WallInstallationLayoutFreezer.AssetPath);
            _flak = AssetDatabase.LoadAssetAtPath<FlakLayoutCatalog>(FlakLayoutFreezer.CatalogPath);
            Assert.IsNotNull(_layout, "frozen layout asset");
        }

        private static GameObject Foundation(string baseType) =>
            AssetDatabase.LoadAssetAtPath<GameObject>(ModularFoundationBuilder.FoundationPath(baseType));

        [Test]
        public void BuildingType_ExistingValuesUnchanged_InstallationsAppended()
        {
            Assert.AreEqual(0, (int)BuildingType.BaseCommand);
            Assert.AreEqual(4, (int)BuildingType.Flak);
            Assert.AreEqual(7, (int)BuildingType.MilitaryOffice);
            Assert.AreEqual(8, (int)BuildingType.JammerTower);
            Assert.AreEqual(9, (int)BuildingType.SightTower);
            Assert.AreEqual(10, (int)BuildingType.Detector);
            Assert.AreEqual(11, (int)BuildingType.RepairCrane, "Row 2 Box 7 appended after the wall installations");
            Assert.AreEqual(12, System.Enum.GetValues(typeof(BuildingType)).Length);
            CollectionAssert.AreEqual(new[] { BuildingType.SightTower, BuildingType.JammerTower, BuildingType.Detector }, WallInstallationLayout.Order);
            Assert.IsTrue(WallInstallationLayout.IsWallInstallation(BuildingType.Detector));
            Assert.IsFalse(WallInstallationLayout.IsWallInstallation(BuildingType.Flak));
            Assert.AreEqual("SightTower_R", WallInstallationLayout.SlotId(BuildingType.SightTower, true));
            Assert.AreEqual("Detector_L", WallInstallationLayout.SlotId(BuildingType.Detector, false));
        }

        [Test]
        public void Layout_ThreeFamilies_StructurallyValid_CoverAllNineBaseTypes()
        {
            Assert.AreEqual(3, _layout.Families.Count);
            foreach (WallInstallationLayout.FamilyLayout f in _layout.Families)
                Assert.IsTrue(f.Validate(out string error), f.layoutName + ": " + error);
            foreach (ModularFoundationBuilder.BaseSpec spec in ModularFoundationBuilder.Bases)
            {
                WallInstallationLayout.FamilyLayout f = _layout.ForBaseType(spec.baseType);
                Assert.IsNotNull(f, spec.baseType);
                Assert.AreEqual(spec.family, f.family, spec.baseType);
                Assert.AreSame(f, _layout.ForFamily(spec.family), spec.baseType);
            }
        }

        [TestCase(BaseLayoutFamily.Ground, 0.050f, 27f, 36f, 76f, -0.003f, -0.003f, 0f, 0f, 0f, 0f)]
        [TestCase(BaseLayoutFamily.GroundHeli, 0.050f, 27f, 36f, 76f, -0.003f, -0.003f, 0f, 0f, 0f, 0f)]
        [TestCase(BaseLayoutFamily.Air, 0.055f, 21.5f, 27f, 48.5f, -0.005f, -0.004f, -0.003f, 5f, 0.022f, 0.022f)]
        public void Layout_HoldsTheApprovedValues(BaseLayoutFamily family, float scale, float sight, float jammer, float detector,
            float offSight, float offJammer, float offDetector, float detectorYaw, float jammerPlinth, float detectorPlinth)
        {
            WallInstallationLayout.FamilyLayout f = _layout.ForFamily(family);
            Assert.AreEqual(scale, f.instanceScale, 0f);
            void Expect(BuildingType t, float angle, float off, float yaw, float plinth)
            {
                foreach (bool right in new[] { true, false })
                {
                    Assert.IsTrue(f.TryGet(WallInstallationLayout.SlotId(t, right), out WallInstallationLayout.Position p));
                    Assert.AreEqual(angle, p.angleDegrees, 0f, t + " angle");
                    Assert.AreEqual(off, p.radialOffset, 0f, t + " offset");
                    Assert.AreEqual(yaw, p.yawOffsetDegrees, 0f, t + " yaw offset");
                    Assert.AreEqual(right ? angle + yaw : -(angle + yaw), p.yawDegrees, 1e-4f, t + " yaw");
                    Assert.AreEqual(plinth, p.plinthDepth, 0f, t + " plinth");
                    Assert.AreEqual(plinth > 0f ? WallInstallationProbe.PlinthHeight : 0f, p.plinthHeight, 0f, t + " plinth height");
                    Assert.AreEqual(p.wallSeatY + p.plinthHeight, p.localPosition.y, 1e-6f, t + " slot height = seat + plinth");
                    Assert.GreaterOrEqual(p.wallSupport, 0.9f, t + " support");
                }
            }

            Expect(BuildingType.SightTower, sight, offSight, 0f, 0f);
            Expect(BuildingType.JammerTower, jammer, offJammer, 0f, jammerPlinth);
            Expect(BuildingType.Detector, detector, offDetector, detectorYaw, detectorPlinth);
        }

        [Test]
        public void Layout_StructuralCheck_RejectsABrokenMirrorOrOrder()
        {
            WallInstallationLayout.FamilyLayout f = _layout.ForFamily(BaseLayoutFamily.Air);
            var broken = new WallInstallationLayout.FamilyLayout
            {
                layoutName = "copy", family = f.family, instanceScale = f.instanceScale, centre = f.centre, wallRadius = f.wallRadius,
                positions = new List<WallInstallationLayout.Position>(f.positions)
            };
            Assert.IsTrue(broken.Validate(out _));
            int i = broken.positions.FindIndex(p => p.slotId == "JammerTower_L");
            WallInstallationLayout.Position moved = broken.positions[i];
            moved.localPosition.z += 0.001f;
            broken.positions[i] = moved;
            Assert.IsFalse(broken.Validate(out string mirrorError));
            StringAssert.Contains("mirror", mirrorError);

            broken.positions = new List<WallInstallationLayout.Position>(f.positions);
            broken.positions.RemoveAt(0);
            Assert.IsFalse(broken.Validate(out _), "five positions");
        }

        [Test]
        public void EveryFoundation_HasSixWallSlots_BitIdenticalToTheLayout_AppendedAfterTheExisting35()
        {
            foreach (ModularFoundationBuilder.BaseSpec spec in ModularFoundationBuilder.Bases)
            {
                GameObject foundation = Foundation(spec.baseType);
                WallInstallationLayout.FamilyLayout f = _layout.ForBaseType(spec.baseType);
                List<BuildingSlot> slots = foundation.GetComponent<BaseBuildingState>().Slots.ToList();
                // Row 2 Box 7 appends its Repair Crane slots (2, or 3 on Naval / Rail bases) after the six wall slots.
                int cranes = slots.Count(s => s.Accepts(BuildingType.RepairCrane));
                Assert.AreEqual(41 + cranes, slots.Count, spec.baseType);
                Assert.AreEqual(41 + cranes, foundation.GetComponentsInChildren<BuildingSlot>(true).Length, spec.baseType);
                Assert.IsTrue(slots.Skip(41).All(s => s.Accepts(BuildingType.RepairCrane)) && cranes >= 2, spec.baseType + ": crane slots after the wall slots");
                Transform group = foundation.transform.Find(WallInstallationLayout.SlotGroupName);
                Assert.IsNotNull(group, spec.baseType);
                Assert.AreEqual(foundation.transform.childCount - 1, group.GetSiblingIndex(), spec.baseType + ": group is the last root child");
                Assert.AreEqual(0, group.GetComponentsInChildren<Renderer>(true).Length, spec.baseType + ": no renderers");

                List<BuildingSlot> wall = slots.Skip(35).Take(6).ToList();
                CollectionAssert.AreEqual(f.positions.Select(p => p.slotId).ToArray(), wall.Select(s => s.SlotId).ToArray(), spec.baseType);
                foreach (BuildingSlot s in wall)
                {
                    Assert.IsTrue(f.TryGet(s.SlotId, out WallInstallationLayout.Position p));
                    Assert.AreSame(group, s.transform.parent, s.SlotId);
                    Assert.IsTrue(SpawnerFootprintProbe.BitwiseEqual(p.localPosition, s.transform.localPosition), $"{spec.baseType} {s.SlotId} position");
                    Assert.AreEqual(p.localRotation, s.transform.localRotation, $"{spec.baseType} {s.SlotId} rotation");
                    Assert.AreEqual(Vector3.one, s.transform.localScale);
                    CollectionAssert.AreEqual(new[] { p.type }, s.AcceptedTypes);
                    Assert.AreEqual(f.instanceScale, s.InstanceScale, 0f);
                    Assert.AreEqual(p.reservedFootprint, s.ReservedFootprint);
                    Assert.IsFalse(s.GroundOnTerrain);
                    Assert.IsTrue(s.HasFoundationSupport);
                    Assert.IsFalse(s.IsOccupied);
                }
            }
        }

        [Test]
        public void EveryFoundation_Existing35Slots_UnchangedAndInOrder()
        {
            foreach (ModularFoundationBuilder.BaseSpec spec in ModularFoundationBuilder.Bases)
            {
                List<BuildingSlot> slots = Foundation(spec.baseType).GetComponent<BaseBuildingState>().Slots.Take(35).ToList();
                CollectionAssert.AreEqual(InteriorIds, slots.Take(7).Select(s => s.SlotId).ToArray(), spec.baseType + ": interior slots first, same order");
                Assert.IsTrue(slots.Take(7).All(s => s.AcceptedTypes.Length == 1 && s.InstanceScale == 0.2f && s.transform.parent.parent.name == "Building Anchors"));
                FlakDefensiveLayout flak = _flak.ForBaseType(spec.baseType);
                List<BuildingSlot> flakSlots = slots.Skip(7).ToList();
                Assert.AreEqual(28, flakSlots.Count(s => s.Accepts(BuildingType.Flak)), spec.baseType);
                foreach (BuildingSlot s in flakSlots)
                {
                    Assert.IsTrue(flak.TryGet(s.SlotId, out FlakDefensiveLayout.Position p), s.SlotId);
                    Assert.IsTrue(SpawnerFootprintProbe.BitwiseEqual(p.localPosition, s.transform.localPosition), $"{spec.baseType} {s.SlotId}");
                    Assert.AreEqual(p.localRotation, s.transform.localRotation, $"{spec.baseType} {s.SlotId}");
                }
            }
        }

        [Test]
        public void EveryFoundation_WallFootprints_ClearTheCorridor_TheHangarGap_AndEveryExistingSlot()
        {
            foreach (ModularFoundationBuilder.BaseSpec spec in ModularFoundationBuilder.Bases)
            {
                GameObject foundation = Foundation(spec.baseType);
                BaseFoundation bf = foundation.GetComponent<BaseFoundation>();
                List<BuildingSlot> slots = foundation.GetComponent<BaseBuildingState>().Slots.ToList();
                ModularFoundationGeometry.Rect2 RootRect(BuildingSlot s)
                {
                    Vector3 lp = foundation.transform.InverseTransformPoint(s.transform.position);
                    return new ModularFoundationGeometry.Rect2(new Vector2(lp.x, lp.z), s.ReservedFootprint, s.transform.eulerAngles.y);
                }

                List<BuildingSlot> wall = slots.Skip(35).Take(6).ToList();
                foreach (BuildingSlot w in wall)
                {
                    ModularFoundationGeometry.Rect2 r = RootRect(w);
                    float corridor = r.Corners().Min(k => Mathf.Abs(k.x - bf.FlakLayout.centre.x));
                    Assert.GreaterOrEqual(corridor, bf.FlakLayout.clearHalfWidth, $"{spec.baseType} {w.SlotId} corridor");
                    Assert.Less(r.Corners().Max(k => k.y), bf.FlakLayout.frontLimitZ, $"{spec.baseType} {w.SlotId} hangar gap");
                    foreach (BuildingSlot s in slots.Take(35))
                        Assert.Greater(ModularFoundationGeometry.Separation(r, RootRect(s)), 0f, $"{spec.baseType} {w.SlotId} vs {s.SlotId}");
                }
            }
        }

        [Test]
        public void FindSlot_ExistingTypesUnaffected_WallTypesFindTheRightSlot()
        {
            GameObject inst = (GameObject)PrefabUtility.InstantiatePrefab(Foundation("Air"));
            try
            {
                BaseController controller = inst.AddComponent<BaseController>();
                foreach (string id in InteriorIds)
                {
                    BuildingSlot s = inst.GetComponent<BaseBuildingState>().FindSlot(id);
                    Assert.AreSame(s, BuildingUpgrades.FindSlot(controller, s.AcceptedTypes[0]), id);
                }

                Assert.AreEqual("Flak_R1_01", BuildingUpgrades.FindSlot(controller, BuildingType.Flak).SlotId);
                foreach (BuildingType t in WallInstallationLayout.Order)
                    Assert.AreEqual(WallInstallationLayout.SlotId(t, true), BuildingUpgrades.FindSlot(controller, t).SlotId, t.ToString());
            }
            finally
            {
                Object.DestroyImmediate(inst);
            }
        }

        [Test]
        public void Plinth_OnlyAirJammerAndDetector_GeometryMatchesTheFrozenLayout()
        {
            foreach (WallInstallationLayout.FamilyLayout f in _layout.Families)
            {
                foreach (WallInstallationLayout.Position p in f.positions)
                {
                    bool expected = f.family == BaseLayoutFamily.Air && p.type != BuildingType.SightTower;
                    Assert.AreEqual(expected, p.HasPlinth, p.slotId);
                    Mesh mesh = WallInstallationPlinth.BuildMesh(p);
                    if (!expected) { Assert.IsNull(mesh, p.slotId); continue; }

                    Assert.AreEqual(0.022f, p.plinthDepth, 0f);
                    Assert.AreEqual(p.plinthBottomSize.y, 0.022f, 1e-6f, "bottom radial depth = plinth depth");
                    Assert.AreEqual(p.plinthTopSize.x, p.plinthBottomSize.x, 1e-6f, "same tangential width");
                    Bounds b = mesh.bounds;
                    Assert.AreEqual(0f, b.max.y, 1e-6f, "top at the slot origin (model feet)");
                    Assert.AreEqual(-(p.plinthHeight + WallInstallationPlinth.Embed), b.min.y, 1e-6f, "bottom sunk into the wall top");
                    Assert.AreEqual(p.plinthTopSize.x, b.size.x, 1e-5f);
                    Assert.AreEqual(p.plinthTopSize.y, b.size.z, 1e-5f);
                    Assert.AreEqual(p.plinthCentre.x, b.center.x, 1e-5f);
                    Assert.AreEqual(p.plinthCentre.y, b.center.z, 1e-5f);
                    // Inside the slot's reserved footprint (which was frozen with the plinth included).
                    Assert.LessOrEqual(Mathf.Abs(b.center.x) + b.extents.x, p.reservedFootprint.x * 0.5f + 1e-6f, p.slotId);
                    Assert.LessOrEqual(Mathf.Abs(b.center.z) + b.extents.z, p.reservedFootprint.y * 0.5f + 1e-6f, p.slotId);
                    Object.DestroyImmediate(mesh);
                }
            }
        }

        [Test]
        public void Plinth_Create_IsAChildOfTheSlot_NotAnOccupant()
        {
            GameObject inst = (GameObject)PrefabUtility.InstantiatePrefab(Foundation("Air"));
            try
            {
                WallInstallationLayout.FamilyLayout f = _layout.ForFamily(BaseLayoutFamily.Air);
                BaseBuildingState state = inst.GetComponent<BaseBuildingState>();
                Material wall = WallInstallationPlinth.FindWallMaterial(inst.transform);
                Assert.IsNotNull(wall);
                foreach (WallInstallationLayout.Position p in f.positions)
                {
                    BuildingSlot slot = state.FindSlot(p.slotId);
                    GameObject plinth = WallInstallationPlinth.Create(slot, p, wall);
                    if (!p.HasPlinth) { Assert.IsNull(plinth, p.slotId); continue; }
                    Assert.AreSame(slot.transform, plinth.transform.parent);
                    Assert.AreEqual(Vector3.zero, plinth.transform.localPosition);
                    Assert.AreEqual(Quaternion.identity, plinth.transform.localRotation);
                    Assert.AreEqual(Vector3.one, plinth.transform.localScale);
                    Assert.AreSame(wall, plinth.GetComponent<MeshRenderer>().sharedMaterial);
                    Assert.IsFalse(slot.IsOccupied, p.slotId);
                }
            }
            finally
            {
                Object.DestroyImmediate(inst);
            }
        }

        [Test]
        public void InitialConfiguration_LeavesEveryWallSlotEmpty()
        {
            BuildingCatalog catalog = AssetDatabase.LoadAssetAtPath<BuildingCatalog>(ModularFoundationBuilder.CatalogPath);
            InitialBuildingConfig config = AssetDatabase.LoadAssetAtPath<InitialBuildingConfig>(ModularFoundationBuilder.InitialConfigPath);
            foreach (string baseType in new[] { "Tank", "Heli", "Air" })
            {
                GameObject inst = (GameObject)PrefabUtility.InstantiatePrefab(Foundation(baseType));
                try
                {
                    BaseBuildingState state = inst.GetComponent<BaseBuildingState>();
                    Assert.IsTrue(state.ApplyInitialConfiguration(config, catalog, out string error), error);
                    Assert.AreEqual(3, state.OccupiedCount, baseType);
                    Assert.IsTrue(state.Slots.Skip(35).All(s => !s.IsOccupied), baseType);
                }
                finally
                {
                    Object.DestroyImmediate(inst);
                }
            }
        }
    }
}
