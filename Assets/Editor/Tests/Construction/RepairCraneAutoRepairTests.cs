using System.Collections.Generic;
using Ironveil.Economy;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Ironveil.Construction.Tests
{
    /// <summary>
    /// Task 2 fix (2026-12-03): automatic Repair Crane healing. Registered units start healing by themselves when they are
    /// damaged and stand in a crane zone where they are eligible; they stop on leaving or at full health; ownership and
    /// unit-family rules apply; overlapping zones never stack the 2%-per-minute rate; real Panzerkampfwagen 35(t) and
    /// Breda 501 units register themselves and carry a + sized to them; healing and the indicator allocate nothing per frame.
    /// </summary>
    public class RepairCraneAutoRepairTests
    {
        private const string ConfigPath = "Assets/Data/Economy/HomeBaseResourceConfig.asset";
        private const string PanzerPath = "Assets/Data/Units/WW2/Light Tanks/Panzerkampfwagen 35t.asset";
        private const string BredaPath = "Assets/Data/Units/WW2/Light Troops/Breda 501.asset";
        private const float Scan = RepairCraneService.ScanIntervalSeconds;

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
            public Vector3 Position { get; set; }
            public Transform IndicatorAnchor => null;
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
            GroundNavigation.TestWorld = new GroundNavigation.TestWorldOverride { bounds = new Rect(-100000f, -100000f, 200000f, 200000f) };
            GroundNavigation.Invalidate();
            _nextX = 0;
        }

        [TearDown]
        public void TearDown()
        {
            foreach (GroundUnit u in Object.FindObjectsByType<GroundUnit>(FindObjectsInactive.Include)) _created.Add(u.gameObject);
            foreach (ResourceManager m in Object.FindObjectsByType<ResourceManager>(FindObjectsInactive.Include)) _created.Add(m.gameObject);
            foreach (BuildingInstance b in Object.FindObjectsByType<BuildingInstance>(FindObjectsInactive.Include))
                if (b.transform.parent == null) _created.Add(b.gameObject);
            foreach (Object o in _created) if (o != null) Object.DestroyImmediate(o);
            _created.Clear();
            RepairCraneService.ClearAll();
            ResourceStorageExpansion.Detach();
            GroundNavigation.TestWorld = null;
            GroundNavigation.Invalidate();
        }

        private BaseController NewBase(string foundation, bool cranes = true, Vector3? position = null)
        {
            GameObject root = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>($"Assets/Prefabs/BaseFoundations/{foundation} Foundation.prefab"));
            _created.Add(root);
            root.transform.position = position ?? new Vector3(-9000f + 120f * _nextX, 0f, 500f);
            _nextX++;
            root.transform.localScale = Vector3.one * 6.5f;
            BaseController c = root.AddComponent<BaseController>();
            c.InitializeIdentity("AUTO_" + foundation.Replace(' ', '_') + "_" + _nextX, foundation);
            Assert.AreEqual(BaseConstruction.InitResult.Initialised, BaseConstruction.InitialiseBase(c, _settings, null, out string e), e);
            c.SetOwner(BaseController.PlayerOwnerId);
            if (cranes) Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(c, BuildingType.RepairCrane), foundation);
            return c;
        }

        private static RepairCraneZones.Zone Zone(BaseController b, string slotId)
        {
            var zones = new List<RepairCraneZones.Zone>();
            RepairCraneZones.Collect(b, zones);
            foreach (RepairCraneZones.Zone z in zones) if (z.slotId == slotId) return z;
            Assert.Fail($"no zone {slotId} on {b.BaseId}");
            return default;
        }

        private static Vector3 Outside(BaseController b) => b.transform.TransformPoint(new Vector3(0f, 0f, 3.2f));

        private FakeUnit Fake(Vector3 at, float health = 0.5f, RepairUnitCategory category = RepairUnitCategory.GroundTroop)
        {
            var u = new FakeUnit { Position = at, HealthFraction = health, Category = category };
            RepairCraneService.Register(u);
            return u;
        }

        // ------------------------------------------------------------ entry / exit

        [Test]
        public void EntersZone_StartsByItself_LeavesZone_Stops_ReEntry_Restarts()
        {
            BaseController b = NewBase("Tank");
            Vector3 inZone = Zone(b, RepairCraneLayout.RightSlotId).centre;
            FakeUnit unit = Fake(Outside(b));

            RepairCraneService.Tick(Scan);
            Assert.IsFalse(RepairCraneService.IsRepairing(unit), "outside every zone: nothing starts");

            unit.Position = inZone;
            RepairCraneService.Tick(Scan);
            Assert.IsTrue(RepairCraneService.IsRepairing(unit), "entered a zone: healing starts without any order");
            Assert.AreSame(b, RepairCraneService.RepairingBase(unit));
            Assert.AreEqual(0.5f, unit.HealthFraction, 1e-6f, "no healing for the time before it entered");

            RepairCraneService.Tick(60f);
            Assert.AreEqual(0.52f, unit.HealthFraction, 1e-5f, "exactly 2% per minute");

            unit.Position = Outside(b);
            RepairCraneService.Tick(Scan);
            Assert.IsFalse(RepairCraneService.IsRepairing(unit), "left the zone: stopped");
            float h = unit.HealthFraction;
            RepairCraneService.Tick(60f);
            Assert.AreEqual(h, unit.HealthFraction, 1e-6f, "no healing outside");

            unit.Position = inZone;
            RepairCraneService.Tick(Scan);
            Assert.IsTrue(RepairCraneService.IsRepairing(unit), "back in the zone: healing restarts");
        }

        [Test]
        public void FullHealth_NeverStarts_AndStopsWhenFull_RestartsWhenDamagedAgain()
        {
            BaseController b = NewBase("Tank");
            Vector3 inZone = Zone(b, RepairCraneLayout.LeftSlotId).centre;
            FakeUnit full = Fake(inZone, 1f);
            FakeUnit nearlyFull = Fake(inZone, 0.99f);
            RepairCraneService.Tick(Scan);
            Assert.IsFalse(RepairCraneService.IsRepairing(full), "full health: no session");
            Assert.IsTrue(RepairCraneService.IsRepairing(nearlyFull));

            RepairCraneService.Tick(31f); // 1% needs 30 s
            Assert.AreEqual(1f, nearlyFull.HealthFraction, 1e-6f, "clamped at full");
            Assert.IsFalse(RepairCraneService.IsRepairing(nearlyFull), "full: stopped");
            RepairCraneService.Tick(Scan);
            Assert.IsFalse(RepairCraneService.IsRepairing(nearlyFull), "stays stopped while full");

            nearlyFull.HealthFraction = 0.7f; // damaged again while standing in the zone
            RepairCraneService.Tick(Scan);
            Assert.IsTrue(RepairCraneService.IsRepairing(nearlyFull));
        }

        [Test]
        public void DeadUnit_UnregisteredUnit_AndBaseWithoutCranes_NeverHeal()
        {
            BaseController withCranes = NewBase("Tank");
            BaseController noCranes = NewBase("Tank", cranes: false);
            FakeUnit dead = Fake(Zone(withCranes, RepairCraneLayout.RightSlotId).centre);
            dead.IsAlive = false;
            var unregistered = new FakeUnit { Position = Zone(withCranes, RepairCraneLayout.RightSlotId).centre };
            FakeUnit atNoCranes = Fake(noCranes.transform.TransformPoint(new Vector3(0.6f, 0f, 0f)));
            RepairCraneService.Tick(Scan);
            Assert.IsFalse(RepairCraneService.IsRepairing(dead));
            Assert.IsFalse(RepairCraneService.IsRepairing(unregistered), "only registered units are scanned");
            Assert.IsFalse(RepairCraneService.IsRepairing(atNoCranes));
            Assert.AreEqual(0, RepairCraneService.ActiveCount);
        }

        // ------------------------------------------------------------ ownership

        [Test]
        public void Ownership_EnemyUnitsNeverHealed_CapturedBaseStopsAndNeverRestarts()
        {
            BaseController b = NewBase("Tank");
            Vector3 inZone = Zone(b, RepairCraneLayout.RightSlotId).centre;
            FakeUnit enemy = Fake(inZone);
            enemy.OwnerId = "ENEMY_1";
            FakeUnit own = Fake(inZone);
            RepairCraneService.Tick(Scan);
            Assert.IsFalse(RepairCraneService.IsRepairing(enemy), "enemy units are never repaired");
            Assert.IsTrue(RepairCraneService.IsRepairing(own));

            b.SetOwner("ENEMY_1");
            Assert.IsFalse(RepairCraneService.IsRepairing(own), "base captured: stopped at once");
            RepairCraneService.Tick(Scan);
            Assert.IsFalse(RepairCraneService.IsRepairing(own), "an enemy base never heals the player's units");
            Assert.IsFalse(RepairCraneService.IsRepairing(enemy), "nor its own units (only player bases repair)");

            b.SetOwner(BaseController.PlayerOwnerId);
            RepairCraneService.Tick(Scan);
            Assert.IsTrue(RepairCraneService.IsRepairing(own), "recaptured: healing resumes");
        }

        [Test]
        public void Allies_HealedOnlyAtLevel2()
        {
            BaseController b = NewBase("Tank");
            RepairCraneService.Alliances = new AllyOf("ALLY_1");
            FakeUnit ally = Fake(Zone(b, RepairCraneLayout.RightSlotId).centre);
            ally.OwnerId = "ALLY_1";
            RepairCraneService.Tick(Scan);
            Assert.IsFalse(RepairCraneService.IsRepairing(ally), "L1 cranes repair own units only");
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(b, BuildingType.RepairCrane), "L2");
            RepairCraneService.Tick(Scan);
            Assert.IsTrue(RepairCraneService.IsRepairing(ally), "L2: allies too");
        }

        private sealed class AllyOf : IAllianceRelations
        {
            private readonly string ally;
            public AllyOf(string ally) { this.ally = ally; }
            public bool AreAllied(string a, string b) => a == ally || b == ally;
        }

        // ------------------------------------------------------------ overlapping cranes

        [Test]
        public void OverlappingZones_OneSession_RateNeverStacks()
        {
            // Two bases at the same place: every zone of one overlaps the matching zone of the other.
            Vector3 at = new Vector3(-20000f, 0f, 500f);
            BaseController a = NewBase("Tank", position: at);
            BaseController b = NewBase("Tank", position: at);
            Vector3 inBoth = Zone(a, RepairCraneLayout.RightSlotId).centre;
            Assert.IsTrue(RepairCraneService.IsInRange(a, inBoth) && RepairCraneService.IsInRange(b, inBoth), "inside both bases' zones");
            FakeUnit unit = Fake(inBoth, 0.2f);

            RepairCraneService.Tick(Scan);
            Assert.AreEqual(1, RepairCraneService.ActiveCount, "one session, never one per crane / base");
            for (int i = 0; i < 10; i++) RepairCraneService.Tick(Scan); // more scans never add a second session
            Assert.AreEqual(1, RepairCraneService.ActiveCount);
            float before = unit.HealthFraction;
            RepairCraneService.Tick(60f);
            Assert.AreEqual(before + 0.02f, unit.HealthFraction, 1e-5f, "still exactly 2% per minute");

            // The repairing base is captured: the unit continues at the other base (not both).
            BaseController first = RepairCraneService.RepairingBase(unit);
            first.SetOwner("ENEMY_1");
            RepairCraneService.Tick(Scan);
            Assert.IsTrue(RepairCraneService.IsRepairing(unit));
            Assert.AreNotSame(first, RepairCraneService.RepairingBase(unit));
        }

        // ------------------------------------------------------------ unit families

        [Test]
        public void Categories_TanksTroopsAircraftHelicopters_AnyBase_BoatsNaval_TrainsRail()
        {
            BaseController tank = NewBase("Tank");
            BaseController naval = NewBase("Naval");
            BaseController rail = NewBase("Rail");
            Vector3 tankZone = Zone(tank, RepairCraneLayout.RightSlotId).centre;
            Vector3 dock = Zone(naval, RepairCraneLayout.NavalSlotId).centre;
            Vector3 track = Zone(rail, RepairCraneLayout.RailSlotId).centre;

            FakeUnit ground = Fake(tankZone, 0.5f, RepairUnitCategory.GroundTroop); // tanks and troops
            FakeUnit heli = Fake(tankZone, 0.5f, RepairUnitCategory.Helicopter);
            FakeUnit plane = Fake(tankZone, 0.5f, RepairUnitCategory.Aircraft);
            FakeUnit boatAtTank = Fake(tankZone, 0.5f, RepairUnitCategory.Boat);
            FakeUnit trainAtTank = Fake(tankZone, 0.5f, RepairUnitCategory.Train);
            FakeUnit boatAtDock = Fake(dock, 0.5f, RepairUnitCategory.Boat);
            FakeUnit trainAtTrack = Fake(track, 0.5f, RepairUnitCategory.Train);
            FakeUnit trainAtDock = Fake(dock, 0.5f, RepairUnitCategory.Train);
            FakeUnit boatAtTrack = Fake(track, 0.5f, RepairUnitCategory.Boat);
            RepairCraneService.Tick(Scan);

            Assert.IsTrue(RepairCraneService.IsRepairing(ground), "tanks / troops");
            Assert.IsTrue(RepairCraneService.IsRepairing(heli), "helicopters");
            Assert.IsTrue(RepairCraneService.IsRepairing(plane), "aircraft");
            Assert.IsFalse(RepairCraneService.IsRepairing(boatAtTank), "boats need a Naval base");
            Assert.IsFalse(RepairCraneService.IsRepairing(trainAtTank), "trains need a Rail base");
            Assert.IsTrue(RepairCraneService.IsRepairing(boatAtDock), "boats at the Naval dock crane");
            Assert.AreSame(naval, RepairCraneService.RepairingBase(boatAtDock));
            Assert.IsTrue(RepairCraneService.IsRepairing(trainAtTrack), "trains at the Rail track crane");
            Assert.AreSame(rail, RepairCraneService.RepairingBase(trainAtTrack));
            Assert.IsFalse(RepairCraneService.IsRepairing(trainAtDock));
            Assert.IsFalse(RepairCraneService.IsRepairing(boatAtTrack));
        }

        // ------------------------------------------------------------ real units

        private GroundUnit SpawnReal(string definitionPath, Vector3 at, float damage)
        {
            UnitDefinition def = AssetDatabase.LoadAssetAtPath<UnitDefinition>(definitionPath);
            Assert.IsNotNull(def, definitionPath);
            GroundUnit unit = Object.Instantiate(def.prefab, at, Quaternion.identity).GetComponent<GroundUnit>();
            _created.Add(unit.gameObject);
            unit.Initialize(def, BaseController.PlayerOwnerId);
            unit.Weapon.enabled = false;
            unit.Health.TakeDamage(damage, null);
            return unit;
        }

        [TestCase(PanzerPath, 50f)]
        [TestCase(BredaPath, 15f)]
        public void RealUnit_RegistersItself_HealsAutomatically_IndicatorSizedToIt(string path, float damage)
        {
            BaseController b = NewBase("Tank");
            Vector3 inZone = Zone(b, RepairCraneLayout.RightSlotId).centre;
            inZone.y = 0f;
            GroundUnit unit = SpawnReal(path, inZone, damage);
            UnitHealth health = unit.Health;
            Assert.IsTrue(RepairCraneService.IsRegistered(health), "UnitHealth registers itself");
            Assert.AreEqual(0.5f, health.HealthFraction, 1e-5f);

            RepairCraneService.Tick(Scan);
            Assert.IsTrue(RepairCraneService.IsRepairing(health), "damaged real unit in the zone: healing");
            RepairCraneService.Tick(60f);
            Assert.AreEqual(0.52f, health.HealthFraction, 1e-4f, "2% of maximum health per minute");
            Assert.AreEqual(health.MaxHealth * 0.52f, health.CurrentHealth, 1e-3f);

            // The green + over the real unit: above it, about half a tank long, never larger than the unit.
            Assert.IsTrue(RepairHealingIndicators.IsShown(health));
            RepairHealingIndicator indicator = RepairHealingIndicators.Get(health);
            float top = float.MinValue, length = 0f;
            foreach (Renderer r in unit.GetComponentsInChildren<Renderer>())
            {
                top = Mathf.Max(top, r.bounds.max.y);
                length = Mathf.Max(length, Mathf.Max(r.bounds.size.x, r.bounds.size.z));
            }

            Assert.Greater(indicator.transform.position.y, top, "above the unit");
            Assert.That(indicator.GlyphHeight, Is.InRange(0.2f, 0.4f), "sized for a small vehicle");
            Assert.LessOrEqual(indicator.GlyphHeight, length, "never larger than the unit");
            Assert.Less(indicator.transform.position.y - top, 0.3f, "close above it");

            // Destroyed: unregistered (OnDisable in play mode; the next scan in edit mode), session and indicator gone.
            Object.DestroyImmediate(unit.gameObject);
            RepairCraneService.Tick(Scan);
            Assert.IsFalse(RepairCraneService.IsRegistered(health));
            Assert.AreEqual(0, RepairCraneService.ActiveCount);
            Assert.AreEqual(0, RepairHealingIndicators.Count);
        }

        [Test]
        public void ScanRadius_CoversEveryCraneZone_OfEveryBaseType()
        {
            foreach (string f in new[] { "Tank", "Naval", "Rail", "Heli", "Heli Naval", "Heli Rail", "Air", "Air Naval", "Air Rail" })
            {
                BaseController b = NewBase(f);
                var zones = new List<RepairCraneZones.Zone>();
                RepairCraneZones.Collect(b, zones);
                Assert.GreaterOrEqual(zones.Count, 2, f);
                foreach (RepairCraneZones.Zone z in zones)
                {
                    // The band / rectangle reaches at most half its length and its breadth from the centre.
                    Vector3 c = b.transform.InverseTransformPoint(z.centre);
                    float reach = (0.5f * z.length + z.breadth) / b.transform.lossyScale.x;
                    Assert.LessOrEqual(new Vector2(c.x, c.z).magnitude + reach, RepairCraneService.ScanRadiusBaseWidths,
                        $"{f} {z.slotId}: zone inside the scan radius");
                }
            }
        }

        // ------------------------------------------------------------ cost

        [Test]
        public void ActiveHealingAndScans_AllocateNothing_AndCostNothing()
        {
            BaseController b = NewBase("Tank");
            Vector3 inZone = Zone(b, RepairCraneLayout.RightSlotId).centre;
            inZone.y = 0f;
            GroundUnit real = SpawnReal(PanzerPath, inZone, 50f);
            FakeUnit fake = Fake(Zone(b, RepairCraneLayout.LeftSlotId).centre);
            for (int i = 0; i < 4; i++) RepairCraneService.Tick(Scan); // warm up: sessions, caches, indicator
            Assert.AreEqual(2, RepairCraneService.ActiveCount);
            RepairHealingIndicator indicator = RepairHealingIndicators.Get(real.Health);
            long[] before = new long[ResourceTypeRules.Count];
            for (int r = 0; r < before.Length; r++) _resources.TryGetBalance((ResourceType)r, out before[r]);

            long start = System.GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 200; i++)
            {
                RepairCraneService.Tick(0.02f); // healing every frame + a scan every 0.25 s
                indicator.Follow();
            }

            long allocated = System.GC.GetAllocatedBytesForCurrentThread() - start;
            Assert.AreEqual(0, allocated, "healing, scanning and the indicator allocate nothing per frame");
            for (int r = 0; r < before.Length; r++)
            {
                _resources.TryGetBalance((ResourceType)r, out long now);
                Assert.AreEqual(before[r], now, $"{(ResourceType)r}: repairs cost nothing");
            }

            Assert.IsTrue(RepairCraneService.IsRepairing(fake));
        }
    }
}
