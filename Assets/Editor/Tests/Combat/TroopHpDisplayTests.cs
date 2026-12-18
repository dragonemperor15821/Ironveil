using System.Collections.Generic;
using System.Linq;
using Ironveil.Units.Tests;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Ironveil.Combat.Tests
{
    /// <summary>
    /// Fix 5 (2026-12-18), edit mode: troop HP percentages (TroopHpDisplay + the shared FlakHpIndicators labels) while
    /// troops take damage and while Repair Cranes heal them, for every troop definition and repair category.
    /// </summary>
    public class TroopHpDisplayTests : UnitTestFixture
    {
        private const string Root = "Assets/Data/Units/WW2/";
        private Camera cam;
        private FlakHpIndicators labels;

        [SetUp]
        public void SetUpDisplay()
        {
            TroopHpDisplay.Clear();
            RepairCraneService.ClearAll();
            FogOfWar.InvalidateBases();
            FogOfWar.Recompute();
            var camera = new GameObject("Test HP Camera");
            var host = new GameObject("Test HP Labels");
            created.Add(camera);
            created.Add(host);
            cam = camera.AddComponent<Camera>();
            cam.fieldOfView = 50f;
            labels = host.AddComponent<FlakHpIndicators>();
        }

        [TearDown]
        public void TearDownDisplay()
        {
            TroopHpDisplay.Clear();
            RepairCraneService.ClearAll();
        }

        private GroundUnit Spawn(UnitDefinition d, Vector3 at, string owner = BaseController.PlayerOwnerId)
        {
            GroundUnit u = Object.Instantiate(d.prefab, at, Quaternion.identity).GetComponent<GroundUnit>();
            created.Add(u.gameObject);
            u.Initialize(d, owner);
            u.Weapon.enabled = false;
            return u;
        }

        private void LookAt(Vector3 p, float distance = 8f)
        {
            cam.transform.position = p + new Vector3(0f, 0.6f, -0.8f) * distance;
            cam.transform.LookAt(p);
        }

        private string Label(GroundUnit u)
        {
            TroopHpDisplay.Prune();
            labels.Rebuild(cam);
            return labels.Find(u.Health)?.Label;
        }

        private static void SetPercent(GroundUnit u, float percent) =>
            u.Health.TakeDamage(u.Health.CurrentHealth - u.Health.MaxHealth * percent / 100f, null);

        // ------------------------------------------------------------ combat damage

        [Test]
        public void Damage_ShowsTheRealPercentage_DroppingWithEveryHit_HiddenWhenDestroyed()
        {
            GroundUnit u = Spawn(def, Vector3.zero);
            LookAt(Vector3.zero);
            Assert.AreEqual(100, u.Health.HealthPercent);
            Assert.IsNull(Label(u), "an untouched troop shows nothing");

            u.Health.TakeDamage(u.Health.MaxHealth * 0.001f, null);
            Assert.AreEqual("99%", Label(u), "any damage is below 100%");
            SetPercent(u, 50f);
            Assert.AreEqual("50%", Label(u));
            SetPercent(u, 7.5f);
            Assert.AreEqual("7%", Label(u), "low health");
            SetPercent(u, 0.2f);
            Assert.AreEqual("1%", Label(u), "alive: never 0%");
            Assert.AreEqual(Mathf.FloorToInt(u.Health.CurrentHealth), Mathf.FloorToInt(u.Health.MaxHealth * 0.002f), "the display changes no HP");

            u.Health.TakeDamage(u.Health.CurrentHealth, null);
            labels.Rebuild(cam);
            Assert.IsNull(labels.Find(u.Health), "destroyed: gone at once");
            Assert.AreEqual(0, labels.VisibleCount);
            TroopHpDisplay.Prune();
            Assert.AreEqual(0, TroopHpDisplay.Entries.Count);
        }

        [Test]
        public void Label_Lingers5s_RestartedByFurtherDamage()
        {
            GroundUnit u = Spawn(def, Vector3.zero);
            LookAt(Vector3.zero);
            SetPercent(u, 80f);
            TroopHpDisplay.Tick(4f);
            Assert.AreEqual("80%", Label(u));
            SetPercent(u, 60f);
            TroopHpDisplay.Tick(4f);
            Assert.AreEqual("60%", Label(u), "another hit restarts the 5 s");
            TroopHpDisplay.Tick(1.1f);
            Assert.IsNull(Label(u));
            SetPercent(u, 40f);
            Assert.AreEqual("40%", Label(u), "shown again by the next hit");
        }

        [Test]
        public void RemovedDestroyedAndReplacedTroops_LeaveNoStaleLabel()
        {
            GroundUnit removed = Spawn(def, new Vector3(-1f, 0f, 0f)), destroyed = Spawn(def, Vector3.zero), kept = Spawn(def, new Vector3(1f, 0f, 0f));
            LookAt(Vector3.zero);
            SetPercent(removed, 30f);
            SetPercent(destroyed, 40f);
            SetPercent(kept, 70f);
            labels.Rebuild(cam);
            Assert.AreEqual(3, labels.VisibleCount);

            removed.Remove(); // despawned
            Object.DestroyImmediate(destroyed.gameObject); // scene / world gone
            labels.Rebuild(cam);
            CollectionAssert.AreEqual(new[] { "70%" }, labels.Visible.Select(e => e.Label).ToArray());
            Assert.AreSame(kept.Health, labels.Visible.Single().troop);
            Assert.AreEqual(1, labels.GetComponentsInChildren<UnityEngine.UI.Text>(false).Length, "no other label object is active");

            GroundUnit fresh = Spawn(def, Vector3.zero);
            Assert.IsNull(Label(fresh), "a new troop does not inherit a label");
        }

        // ------------------------------------------------------------ healing

        [Test]
        public void Healing_ShowsPlusAndRisingPercentage_To100_ThenHides()
        {
            BaseController b = NewBase("Tank");
            Grant(Ironveil.Economy.ResourceType.Gold, 1000);
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(b, BuildingType.RepairCrane));
            var zones = new List<RepairCraneZones.Zone>();
            RepairCraneZones.Collect(b, zones);
            Vector3 p = zones[0].centre;
            p.y = 0f;
            GroundUnit u = Spawn(def, p);
            LookAt(p);
            SetPercent(u, 50f);
            TroopHpDisplay.Tick(10f);
            Assert.IsNull(Label(u), "the combat label has expired");

            RepairCraneService.Tick(0.25f); // enters the zone
            RepairCraneService.Tick(0.02f); // one healing frame
            Assert.IsTrue(RepairHealingIndicators.IsShown(u.Health));
            Assert.AreEqual("50%", Label(u), "+ and percentage together");
            Vector3 plus = RepairHealingIndicators.Get(u.Health).transform.position;
            TroopHpDisplay.Entry entry = TroopHpDisplay.Entries.Single();
            Assert.Greater(entry.LabelPoint.y, plus.y, "the percentage stands above the +, not on it");

            int last = 50;
            for (int minute = 1; minute <= 24; minute++)
            {
                RepairCraneService.Tick(60f);
                Assert.AreEqual(u.Health.HealthPercent + "%", Label(u));
                Assert.Greater(u.Health.HealthPercent, last);
                last = u.Health.HealthPercent;
            }

            Assert.That(last, Is.InRange(97, 98), "2% per minute, unchanged");
            RepairCraneService.Tick(90f);
            Assert.AreEqual(u.Health.MaxHealth, u.Health.CurrentHealth);
            Assert.IsFalse(RepairHealingIndicators.IsShown(u.Health), "+ gone");
            Assert.AreEqual("100%", Label(u), "full health shown");
            TroopHpDisplay.Tick(5.1f);
            Assert.IsNull(Label(u));
        }

        [Test]
        public void Healing_AllocatesNothingPerFrame()
        {
            GroundUnit u = Spawn(def, Vector3.zero);
            LookAt(Vector3.zero);
            SetPercent(u, 50f);
            u.Health.Repair(1e-5f);
            labels.Rebuild(cam);
            long start = System.GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 200; i++) { u.Health.Repair(1e-6f); TroopHpDisplay.Tick(0.02f); }
            Assert.AreEqual(0, System.GC.GetAllocatedBytesForCurrentThread() - start);
            Assert.AreEqual(1, TroopHpDisplay.Entries.Count, "listed once however often its HP changes");
        }

        // ------------------------------------------------------------ several at once, categories

        [Test]
        public void ManyTroops_DamageAndHealingTogether_EachShowsItsOwn()
        {
            var units = new List<GroundUnit>();
            for (int i = 0; i < 40; i++) units.Add(Spawn(def, new Vector3((i % 8 - 3.5f) * 1.2f, 0f, (i / 8 - 2f) * 1.2f)));
            LookAt(Vector3.zero, 14f);
            for (int i = 0; i < units.Count; i++) SetPercent(units[i], 20.5f + i);
            for (int i = 0; i < units.Count; i += 2) units[i].Health.Repair(0.3f);
            labels.Rebuild(cam);
            Assert.AreEqual(40, labels.VisibleCount);
            for (int i = 0; i < units.Count; i++)
                Assert.AreEqual((20 + i + (i % 2 == 0 ? 30 : 0)) + "%", labels.Find(units[i].Health)?.Label, "troop " + i);
        }

        [Test]
        public void EveryTroopDefinition_AndEveryRepairCategory_ShowsItsPercentage()
        {
            UnitDefinition[] all = AssetDatabase.FindAssets("t:UnitDefinition", new[] { Root.TrimEnd('/') })
                .Select(g => AssetDatabase.LoadAssetAtPath<UnitDefinition>(AssetDatabase.GUIDToAssetPath(g))).Where(d => d.prefab != null).ToArray();
            Assert.GreaterOrEqual(all.Length, 30);
            foreach (UnitDefinition d in all) AssertShows(d, d.name);

            // Helicopters, aircraft, boats and trains have no troops yet: the same troop in each of those categories.
            foreach (RepairUnitCategory category in System.Enum.GetValues(typeof(RepairUnitCategory)))
            {
                UnitDefinition copy = Object.Instantiate(def);
                created.Add(copy);
                copy.repairCategory = category;
                AssertShows(copy, category.ToString());
            }
        }

        private void AssertShows(UnitDefinition d, string what)
        {
            GroundUnit u = Spawn(d, Vector3.zero);
            LookAt(Vector3.zero);
            SetPercent(u, 64.5f);
            Assert.AreEqual("64%", Label(u), what + " damaged");
            u.Health.Repair(0.1f);
            Assert.AreEqual("74%", Label(u), what + " healed");
            u.Remove();
            Assert.IsNull(Label(u), what + " removed");
        }

        // ------------------------------------------------------------ visibility, zoom, Flaks

        [Test]
        public void EnemyTroop_OnlyInFriendlyVision_AndSpeckSizedTroopsShowNothing()
        {
            GroundUnit enemy = Spawn(def, Vector3.zero, "ENEMY_TEST");
            LookAt(Vector3.zero);
            SetPercent(enemy, 50f);
            FogOfWar.Recompute();
            Assert.IsNull(Label(enemy), "in the fog: not given away");
            GroundUnit scout = Spawn(def, new Vector3(3f, 0f, 0f));
            FogOfWar.Recompute();
            Assert.AreEqual("50%", Label(enemy), "in friendly vision");

            SetPercent(scout, 50f);
            Assert.AreEqual("50%", Label(scout));
            LookAt(Vector3.zero, 600f);
            Assert.IsNull(Label(scout), "zoomed far out");
        }

        [Test]
        public void FlakAndTroopLabels_ShareOnePool_WithoutMixing()
        {
            BaseController b = NewBase("Tank");
            FlakHealth flak = BaseCombatState.For(b).Flaks[0];
            GroundUnit u = Spawn(def, flak.transform.position + Vector3.right);
            LookAt(flak.TopPoint);
            SetPercent(u, 33.5f);
            Assert.AreEqual("33%", Label(u));
            Assert.AreEqual("100%", labels.Find(flak)?.Label);
            Assert.IsNull(labels.Find(flak).troop);
            flak.TakeDamage(flak.CurrentHitPoints, null);
            Assert.AreEqual("33%", Label(u), "the Flak's label is gone, the troop's stays right");
            Assert.IsNull(labels.Find(flak));
        }
    }
}
