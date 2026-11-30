using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Ironveil.Construction.Tests
{
    /// <summary>
    /// Flak visual scaling: each Flak level's MODEL is enlarged by a visual-only multiplier (L1-L3 1.25, L4 1.12:
    /// the largest scales at which neighbouring Flaks in the fixed 28-position layout do not overlap and nothing
    /// enters the hangar gap). The slots (logical positions, facings, reserved footprints), the approved layout's
    /// 0.05 instance scale and every other building stay exactly as before.
    /// </summary>
    public class FlakVisualScaleTests
    {
        private const string FoundationPath = "Assets/Prefabs/BaseFoundations/Tank Foundation.prefab";
        private BuildingCatalog _catalog;
        private BuildingDefinition _flak;
        private GameObject _base;

        [SetUp]
        public void SetUp()
        {
            _catalog = Resources.Load<ConstructionSettings>(ConstructionSettings.ResourcePath).BuildingCatalog;
            _flak = _catalog.Get(BuildingType.Flak);
            _base = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(FoundationPath));
            _base.transform.localScale = Vector3.one * 6.5f;
        }

        [TearDown]
        public void TearDown()
        {
            if (_base != null) Object.DestroyImmediate(_base);
        }

        [Test]
        public void BuilderSpec_MatchesEveryDefinitionAsset_SoRegenerationPreservesVisualScales()
        {
            // ModularFoundationBuilder.EnsureDefinitions rewrites every definition from its specs: the spec's visual
            // scales must equal the approved asset values, level by level, for every building type.
            Assert.AreEqual(1.25f, ModularFoundationBuilder.FlakVisualScaleL1);
            Assert.AreEqual(1.25f, ModularFoundationBuilder.FlakVisualScaleL2);
            Assert.AreEqual(1.25f, ModularFoundationBuilder.FlakVisualScaleL3);
            Assert.AreEqual(1.12f, ModularFoundationBuilder.FlakVisualScaleL4);
            foreach (ModularFoundationBuilder.BuildingSpec spec in ModularFoundationBuilder.Buildings)
            {
                BuildingDefinition def = _catalog.Get(spec.type);
                Assert.IsNotNull(def, spec.type.ToString());
                Assert.AreEqual(spec.level1VisualScale > 0f ? spec.level1VisualScale : 1f, def.GetVisualScale(1), $"{spec.type} L1");
                for (int i = 0; i < spec.higherLevels.Length; i++)
                {
                    float specScale = spec.higherVisualScales != null && i < spec.higherVisualScales.Length ? spec.higherVisualScales[i] : 0f;
                    Assert.AreEqual(specScale > 0f ? specScale : 1f, def.GetVisualScale(spec.higherLevels[i]), $"{spec.type} L{spec.higherLevels[i]}");
                }
            }
        }

        [Test]
        public void FlakLevels_HaveTheApprovedVisualScales_OtherBuildingsUnchanged()
        {
            Assert.AreEqual(1.25f, _flak.GetVisualScale(1));
            Assert.AreEqual(1.25f, _flak.GetVisualScale(2));
            Assert.AreEqual(1.25f, _flak.GetVisualScale(3));
            Assert.AreEqual(1.12f, _flak.GetVisualScale(4));
            Assert.AreEqual(1f, _flak.GetVisualScale(99), "unregistered level");
            Assert.AreEqual(0.05f, _flak.InstanceScale, "logical Flak scale unchanged");
            foreach (BuildingDefinition d in _catalog.Definitions.Where(d => d.Type != BuildingType.Flak))
                foreach (var lv in d.Levels)
                    Assert.AreEqual(1f, d.GetVisualScale(lv.level), $"{d.Type} L{lv.level}");
        }

        [Test]
        public void PlacedFlak_ModelIsEnlarged_SlotPoseAndFootprintUnchanged()
        {
            BaseBuildingState state = _base.GetComponent<BaseBuildingState>();
            BuildingSlot slot = state.Slots.First(s => s.Accepts(BuildingType.Flak));
            Vector3 pos = slot.transform.localPosition;
            Quaternion rot = slot.transform.localRotation;
            Vector3 scale = slot.transform.localScale;
            Vector2 footprint = slot.ReservedFootprint;
            Assert.AreEqual(0.05f, slot.InstanceScale);

            foreach (var lv in _flak.Levels)
            {
                BuildingInstance b = BuildingPlacement.Place(slot, _flak, lv.level);
                Assert.IsNotNull(b, $"L{lv.level}");
                float expected = 0.05f * _flak.GetVisualScale(lv.level);
                Assert.AreEqual(lv.prefab.transform.localScale * expected, b.transform.localScale, $"L{lv.level} model scale");
                Assert.AreEqual(expected, b.transform.lossyScale.x / _base.transform.lossyScale.x, 1e-6f, $"L{lv.level} relative to base root");
                Assert.AreEqual(Vector3.zero, b.transform.localPosition, $"L{lv.level} model sits on the slot pivot");
                BuildingPlacement.Remove(slot);
            }

            Assert.AreEqual(pos, slot.transform.localPosition, "slot position");
            Assert.AreEqual(rot, slot.transform.localRotation, "slot rotation");
            Assert.AreEqual(scale, slot.transform.localScale, "slot scale");
            Assert.AreEqual(footprint, slot.ReservedFootprint, "reserved footprint");
            Assert.AreEqual(0.05f, slot.InstanceScale, "slot instance scale");
        }

        [Test]
        public void PlacedBuilding_KeepsItsScale()
        {
            BaseBuildingState state = _base.GetComponent<BaseBuildingState>();
            BuildingDefinition refinery = _catalog.Get(BuildingType.FactoryRefinery);
            BuildingSlot slot = state.Slots.First(s => s.Accepts(BuildingType.FactoryRefinery));
            BuildingInstance b = BuildingPlacement.Place(slot, refinery, 1);
            Assert.IsNotNull(b);
            Assert.AreEqual(refinery.GetPrefab(1).transform.localScale * slot.InstanceScale, b.transform.localScale);
        }
    }
}
