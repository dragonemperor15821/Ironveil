using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Ironveil.Construction.Tests
{
    /// <summary>
    /// ModularFoundationBuilder reproduces the approved foundation prefabs: building slots are PLACED with the Stage 3A
    /// footprints (L1 + the one higher model then imported) while they RESERVE the footprint of every registered level,
    /// and Flak slots take the frozen layout's footprint. Verified end to end by running the builder on an isolated
    /// project copy (all nine foundations byte-identical); these tests pin the inputs so the builder cannot drift.
    /// </summary>
    public class FoundationBuilderReconcileTests
    {
        private BuildingCatalog _catalog;

        [SetUp]
        public void SetUp()
        {
            _catalog = AssetDatabase.LoadAssetAtPath<BuildingCatalog>(ModularFoundationBuilder.CatalogPath);
        }

        [Test]
        public void PlacementFootprints_AreTheApprovedStage3ABasis()
        {
            Dictionary<BuildingType, Vector2> placement = ModularFoundationBuilder.SlotPlacementFootprints(_catalog, null);
            // Exact values the approved slot positions were computed from (reserved footprints at commit 820869f).
            AssertExact(new Vector2(0.19228517f, 0.20000009f), placement[BuildingType.FactoryRefinery], "Factory / Refinery");
            AssertExact(new Vector2(0.1818848f, 0.1512574f), placement[BuildingType.PowerPlant], "Power Plant");
            AssertExact(new Vector2(0.2f, 0.19910896f), placement[BuildingType.MilitaryCentral], "Military Central");
            CollectionAssert.AreEqual(new[] { 1, 5 }, ModularFoundationBuilder.Spec(BuildingType.FactoryRefinery).slotPlacementLevels);
            CollectionAssert.AreEqual(new[] { 1, 10 }, ModularFoundationBuilder.Spec(BuildingType.PowerPlant).slotPlacementLevels);
            CollectionAssert.AreEqual(new[] { 1, 10 }, ModularFoundationBuilder.Spec(BuildingType.MilitaryCentral).slotPlacementLevels);
            CollectionAssert.AreEqual(new[] { 1, 5 }, ModularFoundationBuilder.Spec(BuildingType.BaseCommand).slotPlacementLevels);
        }

        [Test]
        public void EveryFoundationSlot_ReservesTheBuildersFootprint_FlakSlotsTheFrozenLayoutFootprint()
        {
            Dictionary<BuildingType, Vector2> reserved = ModularFoundationBuilder.SlotFootprints(_catalog, null);
            FlakLayoutCatalog layouts = AssetDatabase.LoadAssetAtPath<FlakLayoutCatalog>(FlakLayoutFreezer.CatalogPath);
            WallInstallationLayout wallLayout = AssetDatabase.LoadAssetAtPath<WallInstallationLayout>(WallInstallationLayoutFreezer.AssetPath);
            Assert.IsNotNull(wallLayout, "frozen wall installation layout");
            foreach (ModularFoundationBuilder.BaseSpec spec in ModularFoundationBuilder.Bases)
            {
                GameObject foundation = AssetDatabase.LoadAssetAtPath<GameObject>(ModularFoundationBuilder.FoundationPath(spec.baseType));
                FlakDefensiveLayout layout = layouts.ForBaseType(spec.baseType);
                WallInstallationLayout.FamilyLayout wall = wallLayout.ForBaseType(spec.baseType);
                Assert.IsNotNull(layout, spec.baseType);
                Assert.IsNotNull(wall, spec.baseType);
                int flaks = 0, walls = 0;
                foreach (BuildingSlot slot in foundation.GetComponent<BaseBuildingState>().Slots)
                {
                    BuildingType type = slot.AcceptedTypes[0];
                    Vector2 expected;
                    if (type == BuildingType.RepairCrane)
                    {
                        // Row 2 Box 7: the frozen Repair Crane layout is the footprint authority, like the wall layout.
                        RepairCraneLayout cranes = AssetDatabase.LoadAssetAtPath<RepairCraneLayout>(RepairCraneBuilder.LayoutPath);
                        Assert.IsTrue(cranes.ForBaseType(spec.baseType).TryGet(slot.SlotId, out RepairCraneLayout.Position cp), slot.SlotId);
                        expected = cp.reservedFootprint;
                    }
                    else if (WallInstallationLayout.IsWallInstallation(type))
                    {
                        Assert.IsTrue(wall.TryGet(slot.SlotId, out WallInstallationLayout.Position p), slot.SlotId);
                        expected = p.reservedFootprint;
                        walls++;
                    }
                    else
                    {
                        expected = type == BuildingType.Flak ? layout.FlakFootprint : reserved[type];
                    }

                    AssertExact(expected, slot.ReservedFootprint, $"{spec.baseType} {slot.SlotId}");
                    if (type == BuildingType.Flak) flaks++;
                }

                Assert.AreEqual(28, flaks, spec.baseType);
                Assert.AreEqual(6, walls, spec.baseType);
            }
        }

        private static void AssertExact(Vector2 expected, Vector2 actual, string what)
        {
            Assert.AreEqual(expected.x, actual.x, 0f, what + " x");
            Assert.AreEqual(expected.y, actual.y, 0f, what + " y");
        }
    }
}
