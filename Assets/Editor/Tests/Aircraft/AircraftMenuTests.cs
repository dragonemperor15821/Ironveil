using System.Collections.Generic;
using System.Linq;
using Ironveil.Economy;
using Ironveil.Units.Tests;
using NUnit.Framework;
using UnityEngine;

namespace Ironveil.Aircraft.Tests
{
    /// <summary>The aircraft in the hangar menu: printed slots, names, artwork, production window, per-base state.</summary>
    public class AircraftMenuTests : UnitTestFixture
    {
        private VehicleMenuController menu;
        private Camera cam;
        private AircraftProductionMenu Aircraft => menu.Aircraft;

        [SetUp]
        public void SetUpMenu()
        {
            BaseRegistry.Clear();
            var hover = new GameObject("Hover").AddComponent<BaseHoverController>();
            hover.DebugLogging = false;
            menu = new GameObject("Menu").AddComponent<VehicleMenuController>();
            menu.Initialize(Resources.Load<VehicleMenuConfig>(VehicleMenuConfig.ResourcePath), hover);
            menu.View.ScreenSizeOverride = new Vector2(1600, 900);
            cam = new GameObject("Camera").AddComponent<Camera>();
            cam.pixelRect = new Rect(0, 0, 1600, 900);
            cam.farClipPlane = 5000f;
            created.Add(hover.gameObject);
            created.Add(cam.gameObject);
        }

        [TearDown]
        public void TearDownMenu()
        {
            menu.Shutdown();
            Object.DestroyImmediate(menu.gameObject);
            BaseRegistry.Clear();
            AircraftGroups.Clear();
            UnitEligibilityTable.Override = null;
        }

        private VehicleFacility Hangar(string type)
        {
            BaseController b = NewBase(type);
            BaseInteractionTarget t = b.gameObject.AddComponent<BaseInteractionTarget>();
            Assert.IsTrue(t.Bind(b, null));
            return menu.Facilities.First(f => f != null && f.Target == t);
        }

        /// <summary>The panel over the hangar, then the menu's aircraft content.</summary>
        private void Show(VehicleFacility f, Vector2? pointer = null)
        {
            cam.transform.position = f.Collider.bounds.center + new Vector3(0f, 20f, -20f);
            cam.transform.LookAt(f.Collider.bounds.center);
            Assert.IsTrue(menu.View.Show(f, cam));
            Aircraft.Refresh(f, pointer);
        }

        [Test]
        public void EveryAircraft_InItsRow_WithNameAndPicture_AtEveryAircraftBase()
        {
            foreach (string type in new[] { "Air", "Air Naval", "Air Rail" })
            {
                Show(Hangar(type));
                Assert.AreEqual(10, Aircraft.Slots.Count(s => s.root.gameObject.activeInHierarchy), type);
            }

            foreach (AircraftProductionMenu.Slot s in Aircraft.Slots)
            {
                Assert.AreEqual(s.Definition.displayName, s.name.text);
                Assert.AreSame(s.Definition.artwork, s.icon.sprite);
                Rect expected = VehicleMenuView.SlotAnchors((int)s.entry.role, s.entry.slot);
                Assert.AreEqual(expected.min, s.root.anchorMin);
                Assert.AreEqual(expected.max, s.root.anchorMax);
                Assert.Greater(expected.xMin, 337f / 1651f, "right of the printed category names");
            }

            var rows = new[] { "Il-2 Sturmovik,A-20 Havoc", "Me 109,Me 262", "B7A Ryusei", "Hawker Typhoon", "B-29 Superfortress,Ho 229", "P-47 Thunderbolt,P-38 Lightning" };
            for (int r = 0; r < rows.Length; r++)
                Assert.AreEqual(rows[r], string.Join(",", Aircraft.Slots.Where(s => (int)s.entry.role == r).OrderBy(s => s.entry.slot).Select(s => s.name.text)));
        }

        [Test]
        public void Hover_ShowsTheCardOfTheSlotUnderThePointer()
        {
            VehicleFacility f = Hangar("Air");
            Show(f);
            AircraftProductionMenu.Slot slot = Aircraft.Slots.Single(s => s.Definition.unitId == "p38");
            Show(f, Aircraft.ScreenRect(slot.entry).center);
            Assert.AreSame(slot, Aircraft.Hovered);
            Show(f, menu.View.ScreenRect.min - new Vector2(5f, 5f));
            Assert.IsNull(Aircraft.Hovered);
        }

        [Test]
        public void HiddenWithoutAHangar_AndWindowClosesWithTheMenuOrAnotherBase()
        {
            VehicleFacility a = Hangar("Air"), b = Hangar("Air");
            Show(a);
            Aircraft.Slots[0].button.onClick.Invoke();
            Assert.IsTrue(Aircraft.IsWindowOpen);
            Show(b);
            Assert.IsFalse(Aircraft.IsWindowOpen, "belongs to the base it was opened at");
            Aircraft.Slots[0].button.onClick.Invoke();
            Aircraft.Refresh(null, null);
            Assert.IsFalse(Aircraft.IsWindowOpen);
            Assert.IsFalse(Aircraft.Slots[0].root.gameObject.activeInHierarchy);
        }

        [Test]
        public void Click_OpensProduction_NothingPending_EveryAircraftCanBeOrdered()
        {
            foreach (ResourceType r in new[] { ResourceType.Iron, ResourceType.Aluminium, ResourceType.Military }) Grant(r, 10000000);
            Show(Hangar("Air"));
            foreach (AircraftProductionMenu.Slot s in Aircraft.Slots)
            {
                Assert.IsFalse(s.state.gameObject.activeInHierarchy, s.Definition.name + ": no SPECS PENDING");
                s.button.onClick.Invoke();
                Assert.AreSame(s.Definition, Aircraft.Opened);
                Assert.IsTrue(Aircraft.ProduceButton.interactable, s.Definition.name);
                var rows = new List<KeyValuePair<string, string>>();
                AircraftProductionMenu.AppendRows(s.Definition, resources, rows);
                Assert.IsFalse(rows.Any(r => r.Value == "UNRESOLVED"), s.Definition.name);
                Assert.AreEqual(s.Definition.fuelConsumption.ToString("N0", System.Globalization.CultureInfo.InvariantCulture), rows.Single(r => r.Key == "Fuel consumption").Value);
            }
        }

        [Test]
        public void Produce_OrdersAtTheShownBase_ShowsProgress_AndCancels()
        {
            UnitDefinition d = AircraftCatalog.Load().Find("p47");
            foreach (ResourceType r in new[] { ResourceType.Iron, ResourceType.Aluminium, ResourceType.Military }) Grant(r, 10000000);
            long iron = Bal(ResourceType.Iron);
            VehicleFacility f = Hangar("Air");
            BaseController b = f.Target.Context.Controller;
            Show(f);
            Aircraft.Open(d);
            Aircraft.ProduceButton.onClick.Invoke();
            Aircraft.ProduceButton.onClick.Invoke();
            Assert.AreEqual(1, BaseAircraftProduction.Of(b).Count, "a double click orders once");
            Assert.AreEqual(iron - 250000, Bal(ResourceType.Iron));
            Assert.AreEqual(UnitProductionResult.Started, BaseAircraftProduction.TryStart(b, d));
            Show(f);
            Assert.IsTrue(Aircraft.CancelActiveButton.interactable && Aircraft.CancelWaitingButton.interactable);
            StringAssert.Contains("In production", Aircraft.StateText);
            Aircraft.CancelWaitingButton.onClick.Invoke();
            Aircraft.CancelActiveButton.onClick.Invoke();
            Assert.AreEqual(0, BaseAircraftProduction.Of(b).Count);
            Assert.AreEqual(iron - 25000, Bal(ResourceType.Iron));
        }
    }
}
