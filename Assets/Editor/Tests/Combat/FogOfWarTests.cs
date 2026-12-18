using System.Linq;
using Ironveil.Economy;
using Ironveil.Units.Tests;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Ironveil.Combat.Tests
{
    /// <summary>
    /// Combat Visuals Stage 3 (2026-12-09), edit mode: fog of war and friendly vision with the approved values
    /// (base 12 / Sight Tower L1 30 / L2 45 / troops their own sight range), enemy base reveal by footprint, Jammer veto,
    /// combat reveal (12 units, 5 s linger, reset by further fire / engagement, separate from scouting), and the fog
    /// texture contents (soft edge, combined sources, darkness outside vision, nothing remembered).
    /// </summary>
    public class FogOfWarTests : UnitTestFixture
    {
        private const string Root = "Assets/Data/Units/WW2/";

        [SetUp]
        public void SetUpFog()
        {
            EnemyBaseConcealment.DebugRevealAll = false;
            CombatReveal.Clear();
            FogOfWar.InvalidateBases();
        }

        [TearDown]
        public void TearDownFog()
        {
            CombatReveal.Clear();
            EnemyBaseConcealment.DebugRevealAll = false;
            foreach (BaseSpawner s in Object.FindObjectsByType<BaseSpawner>(FindObjectsInactive.Include))
                if (s.gameObject.name == "Test Map Spawner") Object.DestroyImmediate(s.gameObject);
            FogOfWar.InvalidateBases();
            FogOfWar.Recompute(); // nothing left: the next fixture starts dark
        }

        private BaseController EnemyBase(Vector3 position)
        {
            var spawner = new GameObject("Test Map Spawner");
            spawner.AddComponent<BaseSpawner>();
            created.Add(spawner);
            GameObject root = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(FoundationDir + "Tank Foundation.prefab"));
            root.name = "GeneratedBase_Tank_Fog";
            root.transform.SetParent(spawner.transform, false);
            root.transform.position = position;
            root.transform.localScale = Vector3.one * 6.5f;
            BaseController c = root.AddComponent<BaseController>();
            c.InitializeIdentity("BASE_TANK_FOG", "Tank Base");
            Assert.AreEqual(BaseConstruction.InitResult.Initialised, BaseConstruction.InitialiseBase(c, settings, null, out string e), e);
            Assert.IsTrue(EnemyBaseSetup.MakeEnemyBase(c, BaseController.NpcEnemyOwnerId, new EnemyBaseFlakProfile(2, 1), out e), e);
            return c;
        }

        private GroundUnit Troop(string relative, Vector3 position)
        {
            var d = AssetDatabase.LoadAssetAtPath<UnitDefinition>(Root + relative);
            Assert.IsNotNull(d, relative);
            GameObject go = Object.Instantiate(d.prefab, position, Quaternion.identity);
            created.Add(go);
            GroundUnit u = go.GetComponent<GroundUnit>();
            u.Initialize(d, BaseController.PlayerOwnerId);
            u.Weapon.enabled = false;
            return u;
        }

        private static VisionCircle Circle(Object owner) => FogOfWar.Circles.First(c => c.owner == owner);

        private void SightLevel(BaseController b, int level)
        {
            Grant(ResourceType.Gold, 1000);
            for (int l = BuildingUpgrades.CurrentLevel(b, BuildingType.SightTower); l < level; l++)
                Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(b, BuildingType.SightTower), "Sight Tower to L" + (l + 1));
            Assert.AreEqual(level, BuildingUpgrades.CurrentLevel(b, BuildingType.SightTower));
        }

        // ------------------------------------------------------------------ approved values

        [Test]
        public void ApprovedValues()
        {
            Assert.AreEqual(12f, FogOfWar.BaseRadiusFor(0));
            Assert.AreEqual(30f, FogOfWar.BaseRadiusFor(1));
            Assert.AreEqual(45f, FogOfWar.BaseRadiusFor(2));
            Assert.AreEqual(12f, CombatReveal.Radius);
            Assert.AreEqual(5f, CombatReveal.LingerSeconds);
            Assert.IsTrue(FogOfWar.IsScoutingVision(VisionSourceKind.Troop));
            Assert.IsFalse(FogOfWar.IsScoutingVision(VisionSourceKind.CombatReveal), "combat reveal is never scouting vision");
            Assert.IsFalse(FogOfWar.IsScoutingVision(VisionSourceKind.RevealedFootprint));
        }

        // ------------------------------------------------------------------ friendly vision sources

        [Test]
        public void PlayerBase_VisionFollowsSightTowerLevel_12_30_45()
        {
            BaseController b = NewBase("Tank", 0f, new Vector3(0f, 0f, 0f));
            FogOfWar.InvalidateBases();
            FogOfWar.Recompute();
            Assert.AreEqual(12f, Circle(b).radius);
            Assert.AreEqual(VisionSourceKind.Base, Circle(b).kind);
            Assert.IsTrue(FogOfWar.IsVisible(new Vector3(11.9f, 0f, 0f)));
            Assert.IsFalse(FogOfWar.IsVisible(new Vector3(12.5f, 0f, 0f)));

            SightLevel(b, 1);
            FogOfWar.Recompute();
            Assert.AreEqual(30f, Circle(b).radius);
            Assert.AreEqual(VisionSourceKind.SightTowerL1, Circle(b).kind);
            Assert.IsTrue(FogOfWar.IsVisible(new Vector3(0f, 0f, 29.9f)), "full circle, also behind the tower");
            Assert.IsTrue(FogOfWar.IsVisible(new Vector3(0f, 0f, -29.9f)));

            SightLevel(b, 2);
            FogOfWar.Recompute();
            Assert.AreEqual(45f, Circle(b).radius);
            Assert.IsTrue(FogOfWar.IsVisible(new Vector3(-31.8f, 0f, 31.8f)));
            Assert.IsFalse(FogOfWar.IsVisible(new Vector3(46f, 0f, 0f)));
        }

        // ------------------------------------------------------------------ Detector (radar): +10 on its own base (2026-12-18)

        private void BuildDetector(BaseController b)
        {
            Grant(ResourceType.Gold, 1000);
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(b, BuildingType.Detector));
        }

        private static void AssertLit(BaseController b, float radius, string message)
        {
            FogOfWar.Recompute();
            Assert.AreEqual(radius, Circle(b).radius, 1e-4f, message);
            Vector3 p = b.transform.position;
            foreach (Vector3 d in new[] { Vector3.right, Vector3.left, Vector3.forward, Vector3.back })
            {
                Assert.Greater(FogOfWar.SampleVisibility(p + d * (radius - 2f)), 0.99f, message + ": lit inside the radius");
                Assert.AreEqual(0f, FogOfWar.SampleVisibility(p + d * (radius + 2.5f)), message + ": dark beyond it");
            }
        }

        [Test]
        public void Detector_Adds10_ToEverySightTowerLevel_OnEveryBaseType(
            [Values("Tank", "Air", "Heli", "Naval", "Rail", "Air Naval", "Air Rail", "Heli Naval", "Heli Rail")] string type)
        {
            BaseController b = NewBase(type, 0f, Vector3.zero);
            FogOfWar.InvalidateBases();
            AssertLit(b, 12f, "no Detector");
            BuildDetector(b);
            AssertLit(b, 22f, "Detector");
            Assert.AreEqual(VisionSourceKind.Base, Circle(b).kind);
            SightLevel(b, 1);
            AssertLit(b, 40f, "Detector + Sight Tower L1");
            SightLevel(b, 2);
            AssertLit(b, 55f, "Detector + Sight Tower L2");
            Assert.AreEqual(BuildingUpgradeResult.AtMaximumLevel, BuildingUpgrades.TryUpgrade(b, BuildingType.Detector), "single level");
            AssertLit(b, 55f, "never added twice");
        }

        [Test]
        public void Detector_OnlyItsOwnBase_LostWithTheBuilding()
        {
            BaseController a = NewBase("Tank", 0f, new Vector3(-100f, 0f, 0f)), b = NewBase("Tank", 0f, new Vector3(100f, 0f, 0f));
            SightLevel(b, 1);
            BuildDetector(a);
            FogOfWar.InvalidateBases();
            AssertLit(a, 22f, "its own base");
            AssertLit(b, 30f, "the other base is unchanged");
            BuildDetector(b);
            AssertLit(b, 40f, "its own Detector");

            foreach (BuildingSlot slot in BuildingUpgrades.FindSlots(a, BuildingType.Detector)) BuildingPlacement.Remove(slot);
            AssertLit(a, 12f, "Detector destroyed");
            AssertLit(b, 40f, "the other base keeps its bonus");
            BuildDetector(a);
            AssertLit(a, 22f, "rebuilt");
        }

        [Test]
        public void Detector_OwnershipChange_VisionLostAndRegained()
        {
            BaseController b = NewBase("Tank", 0f, Vector3.zero);
            BuildDetector(b);
            FogOfWar.InvalidateBases();
            AssertLit(b, 22f, "owned");
            b.SetOwner(BaseController.NeutralOwnerId);
            FogOfWar.Recompute();
            Assert.IsFalse(FogOfWar.Circles.Any(c => c.owner == b), "a base the player lost gives no vision");
            Assert.AreEqual(0f, FogOfWar.SampleVisibility(new Vector3(15f, 0f, 0f)));
            b.SetOwner(BaseController.PlayerOwnerId);
            FogOfWar.InvalidateBases();
            AssertLit(b, 22f, "recaptured with its Detector standing");
        }

        [Test]
        public void Detector_Vision_RevealsEnemyBase_ButNeverThroughAJammer()
        {
            BaseController own = NewBase("Tank", 0f, Vector3.zero);
            BaseController enemy = EnemyBase(new Vector3(20f, 0f, 0f));
            EnemyBaseConcealment c = EnemyBaseConcealment.For(enemy);
            FogOfWar.InvalidateBases();
            FogOfWar.Recompute();
            Assert.IsTrue(c.IsConcealed, "outside 12");
            BuildDetector(own);
            FogOfWar.Recompute();
            Assert.IsTrue(c.IsVisibleToPlayer, "inside 22");
            c.SetJammed(this, true);
            FogOfWar.Recompute();
            Assert.IsTrue(c.IsConcealed, "a Jammer still hides it");
        }

        [Test]
        public void Troops_UseTheirOwnSightRange_AndSourcesCombine()
        {
            BaseController b = NewBase("Tank", 0f, new Vector3(0f, 0f, 0f));
            GroundUnit kingTiger = Troop("Heavy Tanks/King Tiger.asset", new Vector3(60f, 0f, 0f));
            GroundUnit t70 = Troop("Light Tanks/T-70.asset", new Vector3(0f, 0f, 80f));
            FogOfWar.InvalidateBases();
            FogOfWar.Recompute();

            Assert.AreEqual(kingTiger.Definition.SightRangeUnity, Circle(kingTiger).radius, 1e-4f);
            Assert.AreEqual(17f, Circle(kingTiger).radius, 1e-4f, "King Tiger sight 17 (unchanged)");
            Assert.AreEqual(9f, Circle(t70).radius, 1e-4f, "T-70 sight 9 (unchanged)");
            Assert.AreEqual(3, FogOfWar.Circles.Count(c => FogOfWar.IsScoutingVision(c.kind)), "base + 2 troops combine");

            Assert.IsTrue(FogOfWar.IsVisible(new Vector3(76f, 0f, 0f)), "inside the King Tiger's 17");
            Assert.IsFalse(FogOfWar.IsVisible(new Vector3(78f, 0f, 0f)));
            Assert.IsTrue(FogOfWar.IsVisible(new Vector3(0f, 0f, 88f)));
            Assert.IsTrue(FogOfWar.IsVisible(new Vector3(5f, 0f, 0f)), "the base's own 12");
            Assert.IsFalse(FogOfWar.IsVisible(new Vector3(30f, 0f, 0f)), "between sources: dark");

            // Dead or enemy troops give no vision.
            kingTiger.Health.TakeDamage(1e9f, null);
            FogOfWar.Recompute();
            Assert.IsFalse(FogOfWar.Circles.Any(c => c.owner == kingTiger), "a destroyed troop sees nothing");
        }

        [Test]
        public void TwoState_NothingIsRemembered()
        {
            NewBase("Tank", 0f, new Vector3(0f, 0f, 0f));
            GroundUnit scout = Troop("Light Tanks/T-70.asset", new Vector3(100f, 0f, 0f));
            FogOfWar.InvalidateBases();
            FogOfWar.Recompute();
            Assert.Greater(FogOfWar.SampleVisibility(new Vector3(100f, 0f, 0f)), 0.99f);
            scout.transform.position = new Vector3(160f, 0f, 0f);
            FogOfWar.Recompute();
            Assert.AreEqual(0f, FogOfWar.SampleVisibility(new Vector3(100f, 0f, 0f)), "left behind: dark again (no explored state)");
            Assert.Greater(FogOfWar.SampleVisibility(new Vector3(160f, 0f, 0f)), 0.99f);
        }

        [Test]
        public void FogTexture_SoftEdge_DarkOutside()
        {
            NewBase("Tank", 0f, new Vector3(0f, 0f, 0f));
            FogOfWar.InvalidateBases();
            FogOfWar.Recompute();
            Assert.IsNotNull(FogOfWar.Texture);
            Assert.AreEqual(FogOfWar.Resolution, FogOfWar.Texture.width);
            Assert.Greater(FogOfWar.SampleVisibility(new Vector3(0f, 0f, 0f)), 0.99f, "centre fully visible");
            Assert.Greater(FogOfWar.SampleVisibility(new Vector3(10f, 0f, 0f)), 0.99f, "inside the radius fully visible");
            float edge = FogOfWar.SampleVisibility(new Vector3(12f, 0f, 0f));
            Assert.That(edge, Is.InRange(0.2f, 0.8f), "soft edge at the radius");
            Assert.AreEqual(0f, FogOfWar.SampleVisibility(new Vector3(14f, 0f, 0f)), "dark past the edge");
            Assert.AreEqual(0f, FogOfWar.SampleVisibility(new Vector3(200f, 0f, 200f)));
        }

        // ------------------------------------------------------------------ enemy bases

        [Test]
        public void EnemyBase_RevealedWhenAnyPartOfItsFootprintEntersVision_EnemyGivesNoVision()
        {
            BaseController enemy = EnemyBase(new Vector3(0f, 0f, 0f));
            EnemyBaseConcealment c = EnemyBaseConcealment.For(enemy);
            float fp = c.FootprintRadius;
            Assert.That(fp, Is.InRange(2.5f, 6f), "measured base footprint radius");

            FogOfWar.InvalidateBases();
            FogOfWar.Recompute();
            Assert.IsTrue(c.IsConcealed, "no friendly source");
            Assert.IsFalse(FogOfWar.Circles.Any(x => x.owner == enemy && FogOfWar.IsScoutingVision(x.kind)), "an enemy base gives no friendly vision");
            Assert.IsFalse(FogOfWar.IsVisible(Vector3.zero));

            GroundUnit t70 = Troop("Light Tanks/T-70.asset", new Vector3(9f + fp + 0.5f, 0f, 0f)); // sight 9: just outside
            FogOfWar.Recompute();
            Assert.IsTrue(c.IsConcealed);

            t70.transform.position = new Vector3(9f + fp - 0.5f, 0f, 0f); // the footprint edge is now inside the sight circle
            FogOfWar.Recompute();
            Assert.IsTrue(c.IsVisibleToPlayer, "any part of the footprint in vision reveals the whole base");
            Assert.IsTrue(c.HiddenRenderers.All(r => r == null || !r.forceRenderingOff), "Flaks and buildings drawn");
            Assert.Greater(FogOfWar.SampleVisibility(Vector3.zero), 0.99f, "the whole footprint is lit, also beyond the sight circle");

            t70.transform.position = new Vector3(60f, 0f, 0f);
            FogOfWar.Recompute();
            Assert.IsTrue(c.IsConcealed, "vision left: concealed again (no permanent intelligence)");
        }

        [Test]
        public void Jammer_KeepsAnEnemyBaseConcealed_InVision()
        {
            BaseController enemy = EnemyBase(new Vector3(0f, 0f, 0f));
            EnemyBaseConcealment c = EnemyBaseConcealment.For(enemy);
            var jammer = new object();
            c.SetJammed(jammer, true);
            Troop("Light Tanks/T-70.asset", new Vector3(3f, 0f, 0f));
            FogOfWar.Recompute();
            Assert.IsTrue(c.IsConcealed, "Jammer L1 protection respected");
            Assert.IsFalse(FogOfWar.Circles.Any(x => x.kind == VisionSourceKind.RevealedFootprint), "a jammed base's footprint is not lit");
            c.SetJammed(jammer, false);
            FogOfWar.Recompute();
            Assert.IsTrue(c.IsVisibleToPlayer);
        }

        // ------------------------------------------------------------------ combat reveal

        [Test]
        public void CombatReveal_BeginsOnFire_Lingers5s_ResetByFireOrEngagement()
        {
            BaseController enemy = EnemyBase(new Vector3(0f, 0f, 0f));
            EnemyBaseConcealment c = EnemyBaseConcealment.For(enemy);
            FlakHealth[] flaks = enemy.GetComponentsInChildren<FlakHealth>();
            Assert.GreaterOrEqual(flaks.Length, 2);

            CombatReveal.NotifyFlakEngaging(flaks[0]);
            Assert.IsFalse(CombatReveal.IsRevealing(enemy), "engagement alone never starts a reveal");
            Assert.IsTrue(c.IsConcealed);

            CombatReveal.NotifyFlakFired(flaks[0]);
            Assert.IsTrue(CombatReveal.IsRevealing(enemy));
            Assert.IsTrue(c.IsVisibleToPlayer, "Flaks and buildings visible once a Flak fires");
            FogOfWar.Recompute();
            VisionCircle reveal = FogOfWar.Circles.Single(x => x.kind == VisionSourceKind.CombatReveal);
            Assert.AreEqual(12f, reveal.radius);
            Assert.IsTrue(FogOfWar.IsVisible(new Vector3(11.5f, 0f, 0f)), "surroundings lit within 12");
            Assert.IsFalse(FogOfWar.IsVisible(new Vector3(13f, 0f, 0f)));

            CombatReveal.Tick(4f);
            Assert.IsTrue(c.IsVisibleToPlayer);
            CombatReveal.NotifyFlakFired(flaks[1]); // another Flak fires: timer reset
            Assert.AreEqual(5f, CombatReveal.RemainingSeconds(enemy), 1e-4f);
            CombatReveal.Tick(4f);
            CombatReveal.NotifyFlakEngaging(flaks[0]); // continues engaging: timer reset
            CombatReveal.Tick(4.9f);
            Assert.IsTrue(c.IsVisibleToPlayer, "still within 5 s of the last engagement");
            CombatReveal.Tick(0.2f);
            Assert.IsFalse(CombatReveal.IsRevealing(enemy));
            Assert.IsTrue(c.IsConcealed, "concealment returns 5 s after combat ends");
            FogOfWar.Recompute();
            Assert.IsFalse(FogOfWar.IsVisible(Vector3.zero), "nothing kept: no permanent scouting");
        }

        [Test]
        public void CombatReveal_IsSeparateFromScouting_AndJammedBaseStaysConcealed()
        {
            BaseController enemy = EnemyBase(new Vector3(0f, 0f, 0f));
            EnemyBaseConcealment c = EnemyBaseConcealment.For(enemy);
            FlakHealth flak = enemy.GetComponentInChildren<FlakHealth>();

            // Scouting vision and combat reveal are separate reveal sources: ending one keeps the other.
            GroundUnit t70 = Troop("Light Tanks/T-70.asset", new Vector3(8f, 0f, 0f));
            FogOfWar.Recompute();
            CombatReveal.NotifyFlakFired(flak);
            CombatReveal.Tick(6f);
            Assert.IsFalse(CombatReveal.IsRevealing(enemy));
            Assert.IsTrue(c.IsVisibleToPlayer, "the troop still sees it");
            t70.transform.position = new Vector3(80f, 0f, 0f);
            FogOfWar.Recompute();
            Assert.IsTrue(c.IsConcealed);

            // Jammer-protected: firing reveals nothing and lights nothing.
            var jammer = new object();
            c.SetJammed(jammer, true);
            CombatReveal.NotifyFlakFired(flak);
            FogOfWar.Recompute();
            Assert.IsTrue(c.IsConcealed, "a jammed base stays concealed while firing");
            Assert.IsFalse(FogOfWar.Circles.Any(x => x.kind == VisionSourceKind.CombatReveal), "no light circle for a jammed base");
            Assert.IsFalse(FogOfWar.IsVisible(Vector3.zero));
        }
    }
}
