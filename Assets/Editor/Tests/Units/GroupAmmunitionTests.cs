using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Ironveil.Units.Tests
{
    /// <summary>
    /// Fix 9 (2026-12-19): shots spend ammunition, and the group label shows the sum of what its living troops really hold
    /// (red "0" when empty, no line for troops without limited ammunition). The examples of the request use 30 and 50 per
    /// troop; no real troop has those capacities, so they run on copies of real definitions, next to the real 40 / 20 / 4.
    /// </summary>
    public class GroupAmmunitionTests : UnitTestFixture
    {
        private static readonly Vector3 Far = new Vector3(8000f, 0f, 8000f);
        private UnitSelectionController selection;
        private Camera cam;
        private FlakHpIndicators hp;

        [SetUp]
        public void SetUpAmmunition()
        {
            UnitAmmunition.Clear();
            TroopHpDisplay.Clear();
            FogOfWar.InvalidateBases();
            FogOfWar.Recompute();
            selection = New<UnitSelectionController>("Sel");
            hp = New<FlakHpIndicators>("HP");
            cam = New<Camera>("Cam");
            cam.pixelRect = new Rect(0, 0, 1600, 900);
            cam.fieldOfView = 40f;
            LookAt(Far, 12f);
        }

        [TearDown]
        public void TearDownAmmunition()
        {
            UnitAmmunition.Clear();
            TroopHpDisplay.Clear();
        }

        private T New<T>(string name) where T : Component
        {
            var go = new GameObject(name);
            created.Add(go);
            return go.AddComponent<T>();
        }

        private void LookAt(Vector3 p, float distance)
        {
            cam.transform.position = p + new Vector3(0f, 0.6f, -0.8f) * distance;
            cam.transform.LookAt(p);
        }

        private static UnitDefinition Catalog(string id) => UnitCatalog.Load().units.Single(u => u.unitId == id);

        private UnitDefinition Copy(string id, int capacity, int groupSize)
        {
            UnitDefinition d = Object.Instantiate(Catalog(id));
            d.ammunitionCapacity = capacity;
            d.groupSize = groupSize;
            d.dedicatedGroups = true;
            created.Add(d);
            return d;
        }

        private GroundUnit Spawn(UnitDefinition d, Vector3 at, bool fires = false, string owner = null)
        {
            GameObject go = Object.Instantiate(d.prefab, at, Quaternion.identity);
            created.Add(go);
            GroundUnit u = go.GetComponent<GroundUnit>();
            u.Initialize(d, owner ?? BaseController.PlayerOwnerId);
            u.Weapon.enabled = fires;
            return u;
        }

        private GroundUnit Join(UnitDefinition d, Vector3 at, bool fires = false)
        {
            GroundUnit u = Spawn(d, at, fires);
            var token = new object();
            Assert.IsTrue(TroopGroups.TryReserve(token, d));
            Assert.IsNotNull(TroopGroups.Admit(u, token));
            return u;
        }

        private List<GroundUnit> Group(UnitDefinition d, int n, bool fires = false)
        {
            var list = new List<GroundUnit>();
            for (int i = 0; i < n; i++) list.Add(Join(d, Far + new Vector3(i * 1.2f, 0f, 0f), fires));
            return list;
        }

        private GroupSelectionIndicator.Label Label(GroundUnit member)
        {
            TroopHpDisplay.Prune();
            hp.Rebuild(cam);
            selection.Indicator.HpLabels = hp;
            selection.Indicator.Rebuild(cam);
            TroopGroups.Group g = TroopGroups.GroupOf(member);
            return selection.Indicator.Labels.Single(l => l.group == g);
        }

        private string Ammo(GroundUnit member) => Label(member).ammunition;

        private GroundUnit Target(Vector3 at)
        {
            UnitDefinition d = Object.Instantiate(def);
            d.armour = 1e7f;
            created.Add(d);
            return Spawn(d, at, false, "ENEMY_GROUND");
        }

        // ------------------------------------------------------------ totals

        [Test]
        public void Total_OneTwoSevenTroopsOf30_30_60_210()
        {
            UnitDefinition d = Copy("katyusha", 30, 7);
            var g = new List<GroundUnit>();
            for (int i = 1; i <= 7; i++)
            {
                g.Add(Join(d, Far + new Vector3(i, 0f, 0f)));
                Assert.AreEqual((30 * i).ToString(), Ammo(g[0]), $"{i} troops, the newest joined with its own ammunition");
            }

            Assert.AreEqual(1, TroopGroups.Groups.Count);
            GroupSelectionIndicator.Label l = Label(g[0]);
            string[] lines = l.Drawn.Split('\n');
            Assert.AreEqual(3, lines.Length);
            StringAssert.Contains(l.owner, lines[0]); // first line: the owner's name (2026-12-21)
            StringAssert.Contains(l.count, lines[1]);
            StringAssert.Contains("210", lines[2], "the number is UNDER the group information");
            Assert.AreEqual(GroupSelectionIndicator.AmmunitionLabel, l.ammunitionColour);
        }

        [Test]
        public void AmmunitionTank_50Each_50_100_150_AndTheConfigured40Each_40_80_120()
        {
            foreach (int capacity in new[] { 50, 40 })
            {
                TroopGroups.Clear();
                UnitDefinition d = capacity == 40 ? Catalog("ammosupporttank") : Copy("ammosupporttank", capacity, 5);
                Assert.AreEqual(capacity, d.ammunitionCapacity);
                for (int i = 1; i <= 3; i++)
                    Assert.AreEqual((capacity * i).ToString(), Ammo(Join(d, Far + new Vector3(i, 0f, 0f))));
            }
        }

        [Test]
        public void Total_IsTheActualRemainder_NotCapacityTimesCount()
        {
            List<GroundUnit> g = Group(Catalog("gpf194"), 4);
            UnitAmmunition.Set(g[0], 7);
            UnitAmmunition.Set(g[1], 0);
            UnitAmmunition.Set(g[2], 39);
            Assert.AreEqual("86", Ammo(g[0]), "7 + 0 + 39 + 40");
        }

        // ------------------------------------------------------------ consumption

        [Test]
        public void Firing_OneTroop_ThenAllTroops_EveryShotLowersTheTotal()
        {
            List<GroundUnit> g = Group(Catalog("katyusha"), 3);
            Target(Far + new Vector3(1.2f, 0f, 6f));
            g[0].Weapon.enabled = true;
            int last = 60;
            for (int i = 0; i < 700; i++)
            {
                if (i == 350) foreach (GroundUnit u in g) u.Weapon.enabled = true;
                UnitSystemDriver.Tick(0.05f);
                int shots = g.Sum(u => u.Weapon.ShotsFired);
                Assert.AreEqual((60 - shots).ToString(), Ammo(g[0]), "the same step");
                if (i == 349) { Assert.Greater(shots, 0); Assert.AreEqual(shots, g[0].Weapon.ShotsFired, "one troop fired"); }
                last = 60 - shots;
            }

            Assert.IsTrue(g.All(u => u.Weapon.ShotsFired > 0), "all fired");
            Assert.AreEqual(last, g.Sum(UnitAmmunition.Get));
        }

        [Test]
        public void FiringAtAFlak_SpendsAmmunitionToo_AndStopsAtZero()
        {
            BaseController b = NewBase("Tank", 0f, Far);
            b.SetOwner(BaseController.NpcEnemyOwnerId);
            BaseCombatState s = BaseCombatState.For(b);
            FlakHealth flak = s.NearestAttackableFlak(Far + new Vector3(0f, 0f, -60f));
            Assert.IsNotNull(flak, "an attackable Flak");
            UnitDefinition tough = Copy("katyusha", 20, 8);
            tough.armour = 1e7f; // the Flaks fire back
            GroundUnit gun = Join(tough, flak.transform.position + new Vector3(0f, 0f, -5f), true);
            UnitAmmunition.Set(gun, 2);
            float before = flak.CurrentHitPoints;
            Run(80f, 0.05f);
            Assert.AreEqual(2, gun.Weapon.ShotsFired, "80 s at 15 s reload, but only two salvos");
            Assert.Less(flak.CurrentHitPoints, before);
            Assert.AreEqual("0", Ammo(gun));
        }

        // ------------------------------------------------------------ zero

        [Test]
        public void Empty_RedZero_HoldsFire_StaysWhileAlive_NormalAfterRefill_FiresAgain()
        {
            GroundUnit karl = Join(Catalog("karlgeraet"), Far, true);
            GroundUnit target = Target(Far + new Vector3(0f, 0f, 6f));
            Run(35f * 6f, 0.05f);
            Assert.AreEqual(4, karl.Weapon.ShotsFired, "exactly its 4 shells");
            Assert.AreSame(target, karl.Weapon.Target, "still tracks, holds fire");
            for (int i = 0; i < 3; i++)
            {
                GroupSelectionIndicator.Label l = Label(karl);
                Assert.AreEqual("0", l.ammunition);
                Assert.AreEqual(GroupSelectionIndicator.NoAmmunitionLabel, l.ammunitionColour);
                StringAssert.Contains("<color=#" + ColorUtility.ToHtmlStringRGB(GroupSelectionIndicator.NoAmmunitionLabel) + ">0</color>", l.Drawn);
                Assert.IsTrue(l.shown);
                Run(5f, 0.05f);
            }

            UnitAmmunition.Add(karl, 3);
            Assert.AreEqual("3", Ammo(karl));
            Assert.AreEqual(GroupSelectionIndicator.AmmunitionLabel, Label(karl).ammunitionColour, "normal again");
            Run(1f, 0.05f);
            Assert.AreEqual(5, karl.Weapon.ShotsFired, "fires again");
            Assert.AreEqual("2", Ammo(karl));
        }

        // ------------------------------------------------------------ refills

        [Test]
        public void Refill_PartialAndFull_ShowTheNewTotal_NotTheAmountAdded()
        {
            List<GroundUnit> g = Group(Catalog("ammosupporttank"), 2);
            UnitAmmunition.Set(g[0], 5);
            Assert.AreEqual("45", Ammo(g[0]));
            UnitAmmunition.Add(g[0], 10);
            Assert.AreEqual("55", Ammo(g[0]), "partial: the total, not 10");
            UnitAmmunition.Add(g[0], 1000);
            Assert.AreEqual("80", Ammo(g[0]), "full: the existing capacity still limits it");
        }

        [Test]
        public void TransferFromACarrier_BothGroupsShowTheirNewTotals()
        {
            GroundUnit carrier = Join(Catalog("ammosupporttank"), Far);
            GroundUnit gun = Join(Catalog("gpf194"), Far + new Vector3(0.9f, 0f, 0f));
            Assert.IsTrue(UnitAmmunition.TryConsume(gun, 3));
            Assert.AreEqual("40", Ammo(gun), "3 spent, 3 transferred");
            Assert.AreEqual("37", Ammo(carrier));
            UnitAmmunition.Set(carrier, 1);
            Assert.IsTrue(UnitAmmunition.TryConsume(gun, 3));
            Assert.AreEqual("38", Ammo(gun), "only one left to transfer");
            Assert.AreEqual("0", Ammo(carrier));
        }

        // ------------------------------------------------------------ group changes

        [Test]
        public void Joining_Destruction_Split_Merge_AlwaysTheRealSum()
        {
            UnitDefinition d = Catalog("katyusha"); // 8 per group
            List<GroundUnit> g = Group(d, 8);
            GroundUnit ninth = Join(d, Far + new Vector3(0f, 0f, 3f));
            for (int i = 0; i < 8; i++) UnitAmmunition.Set(g[i], i + 1); // 36
            UnitAmmunition.Set(ninth, 11);
            Assert.AreEqual("36", Ammo(g[0]));
            Assert.AreEqual("11", Ammo(ninth), "a second group: never counted twice");

            g[7].Health.TakeDamage(1e9f, null);
            Assert.AreEqual("28", Ammo(g[0]), "destroyed: no longer counted, the same frame");

            // Split and merge: g[6] leaves its group, two new troops fill that group, so g[6] joins the other one with the
            // rounds it still holds.
            Assert.IsTrue(TroopGroups.Remove(g[6]));
            Assert.AreEqual("21", Ammo(g[0]), "left: no longer counted here");
            GroundUnit new1 = Join(d, Far + new Vector3(0f, 0f, 5f)), new2 = Join(d, Far + new Vector3(1.2f, 0f, 5f));
            Assert.AreEqual("61", Ammo(g[0]), "21 + two new troops of 20");
            var token = new object();
            Assert.IsTrue(TroopGroups.TryReserve(token, d));
            Assert.AreSame(TroopGroups.GroupOf(ninth), TroopGroups.Admit(g[6], token));
            Assert.AreEqual("18", Ammo(ninth), "11 + 7");
            Assert.AreEqual("61", Ammo(g[0]));

            new1.Health.TakeDamage(1e9f, null);
            new2.Health.TakeDamage(1e9f, null);
            foreach (GroundUnit u in g.Take(6)) u.Health.TakeDamage(1e9f, null);
            Label(ninth);
            Assert.AreEqual(1, selection.Indicator.Labels.Count(), "a destroyed group leaves no number behind");
        }

        // ------------------------------------------------------------ eligibility

        [Test]
        public void EveryTroop_ShowsAmmunitionExactlyWhenItHasACapacity()
        {
            foreach (UnitDefinition d in UnitCatalog.Load().units.Where(u => u != null && u.prefab != null))
            {
                TroopGroups.Clear();
                GroundUnit u = Join(d, Far);
                GroupSelectionIndicator.Label l = Label(u);
                if (d.ammunitionCapacity > 0) Assert.AreEqual(d.ammunitionCapacity.ToString(), l.ammunition, d.displayName);
                else
                {
                    Assert.IsNull(l.ammunition, d.displayName + ": unlimited or unarmed");
                    Assert.AreEqual($"<b>{l.owner}</b>\n{l.count}", l.Drawn, d.displayName + ": its label is unchanged");
                }

                u.Remove();
            }
        }

        [Test]
        public void UnlimitedTroop_KeepsFiring_NothingShown()
        {
            GroundUnit wespe = Join(Catalog("wespe"), Far, true);
            Target(Far + new Vector3(0f, 0f, 6f));
            Run(wespe.Definition.reloadSeconds * 45f, 0.05f);
            Assert.Greater(wespe.Weapon.ShotsFired, 40);
            Assert.IsNull(Ammo(wespe));
        }

        // ------------------------------------------------------------ placement

        [Test]
        public void EveryZoom_SameTextSize_OnScreen_NeverOverAHealthPercentage()
        {
            List<GroundUnit> g = Group(Catalog("katyusha"), 8);
            foreach (GroundUnit u in g) u.Health.TakeDamage(u.Health.MaxHealth * 0.4f, null);
            Vector3 centre = g.Aggregate(Vector3.zero, (a, u) => a + u.transform.position) / g.Count;
            float height = -1f;
            int percentages = 0;
            foreach (float distance in new[] { 8f, 12f, 18f, 25f, 40f, 80f, 160f })
            {
                LookAt(centre, distance);
                GroupSelectionIndicator.Label l = Label(g[0]);
                Assert.IsTrue(l.shown, $"distance {distance}");
                Assert.AreEqual("160", l.ammunition);
                if (height < 0f) height = l.ScreenRect.height;
                Assert.AreEqual(height, l.ScreenRect.height, 0.01f, "fixed pixel size");
                foreach (FlakHpIndicators.Entry e in hp.Visible)
                {
                    percentages++;
                    Vector2 p = ((RectTransform)e.text.transform).anchoredPosition;
                    var r = new Rect(p.x - e.text.preferredWidth * 0.5f, p.y, e.text.preferredWidth, e.text.preferredHeight);
                    Assert.IsFalse(l.ScreenRect.Overlaps(r), $"distance {distance}: {l.ScreenRect} over {r}");
                }
            }

            Assert.Greater(percentages, 8, "health percentages were really on screen");
        }

        [Test]
        public void ClearOf_MovesUpOnlyWhenNeeded()
        {
            var label = new Rect(0, 100, 50, 40);
            Assert.AreEqual(100f, GroupSelectionIndicator.ClearOf(label, new List<Rect>()));
            Assert.AreEqual(100f, GroupSelectionIndicator.ClearOf(label, new List<Rect> { new Rect(60, 100, 20, 14), new Rect(0, 80, 50, 14) }));
            Assert.AreEqual(130f, GroupSelectionIndicator.ClearOf(label, new List<Rect> { new Rect(10, 120, 20, 10), new Rect(10, 95, 20, 14) }));
        }
    }
}
