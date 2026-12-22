using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Ironveil.Economy;
using Ironveil.Units.Tests;
using NUnit.Framework;
using UnityEngine;
using Debug = UnityEngine.Debug;
using Object = UnityEngine.Object;

namespace Ironveil.Aircraft.Tests
{
    /// <summary>
    /// 2026-12-21 (approved A-D): group health bars and owner names on every group label (aircraft and troops), the
    /// label's text rebuilt only on change, Repair Crane healing of damaged aircraft waiting at their own staging place
    /// (inside the real crane zones only), and the aircraft production base types. Edit mode, real assets.
    /// </summary>
    public class AircraftGroupLabelTests : UnitTestFixture
    {
        private const string Me = BaseController.PlayerOwnerId, Foe = "TEST_ENEMY";
        private const float Dt = 0.05f;
        private static readonly Vector3 Far = new Vector3(5000f, 0f, 5000f);
        private AircraftCatalog catalog;
        private UnitSelectionController selection;
        private Camera cam;

        [SetUp]
        public void SetUpLabels()
        {
            catalog = AircraftCatalog.Load();
            AircraftGroups.Clear();
            UnitAmmunition.Clear();
            FlakFireControl.Clear();
            RepairCraneService.ClearAll();
            OwnerNames.Clear();
            GroupSelectionIndicator.PointerOverride = new Vector2(-9999f, -9999f);
            GroupSelectionIndicator.DeclutterLabels = true;
            UnitSelectionController.AutoInput = false;
            selection = new GameObject("Sel").AddComponent<UnitSelectionController>();
            created.Add(selection.gameObject);
        }

        [TearDown]
        public void TearDownLabels()
        {
            UnitSelectionController.AutoInput = true;
            GroupSelectionIndicator.PointerOverride = null;
            GroupSelectionIndicator.DeclutterLabels = true;
            AircraftGroups.Clear();
            UnitAmmunition.Clear();
            FlakFireControl.Clear();
            RepairCraneService.ClearAll();
            OwnerNames.Clear();
            foreach (GroundUnit u in Object.FindObjectsByType<GroundUnit>(FindObjectsInactive.Include)) Object.DestroyImmediate(u.gameObject);
        }

        private GroundUnit Spawn(string id, Vector3 at, string owner = Me)
        {
            UnitDefinition d = catalog.Find(id);
            Assert.IsNotNull(d, id);
            GameObject go = Object.Instantiate(d.prefab, at, Quaternion.identity);
            created.Add(go);
            GroundUnit u = go.GetComponent<GroundUnit>();
            u.Initialize(d, owner);
            u.Mover.SnapToGround();
            u.Weapon.enabled = false;
            return u;
        }

        private List<GroundUnit> Flight(string id, int n, Vector3 at, string owner = Me)
        {
            var list = new List<GroundUnit>();
            for (int i = 0; i < n; i++)
            {
                GroundUnit u = Spawn(id, at + new Vector3(i % 3 * 3f, 0f, i / 3 * 3f), owner);
                Assert.IsNotNull(AircraftGroups.Admit(u, null));
                list.Add(u);
            }

            return list;
        }

        private void LookAt(Vector3 at, float height = 40f)
        {
            if (cam == null)
            {
                var go = new GameObject("Label Camera");
                created.Add(go);
                cam = go.AddComponent<Camera>();
                cam.pixelRect = new Rect(0, 0, 1600, 900);
            }

            cam.transform.position = at + new Vector3(0f, height, -height * 0.8f);
            cam.transform.LookAt(at);
        }

        private GroupSelectionIndicator.Label LabelOf(AircraftGroups.Group g)
        {
            selection.Indicator.Rebuild(cam);
            GroupSelectionIndicator.Label l = selection.Indicator.Labels.SingleOrDefault(x => x.aircraft == g);
            Assert.IsNotNull(l, "a label for the group");
            return l;
        }

        // ------------------------------------------------------------------ A. group health bars

        [Test]
        public void HealthBar_SumsTheLivingMembers_DamageToOneLeavesItsMates_DestroyAndRepairUpdateIt()
        {
            List<GroundUnit> f = Flight("p47", 5, Far);
            AircraftGroups.Group g = AircraftGroups.GroupOf(f[0]);
            LookAt(Far);
            float max = f[0].Health.MaxHealth;
            GroupSelectionIndicator.Label l = LabelOf(g);
            Assert.AreEqual(1f, l.health, 1e-5f, "full group");
            Assert.AreEqual(GroupSelectionIndicator.HealthBarWidth, l.FillWidth, 0.5f, "full bar");
            Assert.AreEqual(GroupSelectionIndicator.HealthHigh, l.HealthColour);

            f[0].Health.TakeDamage(max * 0.4f, null);
            l = LabelOf(g);
            Assert.AreEqual((5f * max - 0.4f * max) / (5f * max), l.health, 1e-5f, "summed current / summed maximum");
            Assert.AreEqual(5f * max - 0.4f * max, l.healthCurrent, 0.01f);
            Assert.AreEqual(5f * max, l.healthMax, 0.01f);
            foreach (GroundUnit mate in f.Skip(1)) Assert.AreEqual(max, mate.Health.CurrentHealth, "a mate keeps its own full health");
            Assert.AreEqual(Mathf.Round(GroupSelectionIndicator.HealthBarWidth * l.health), l.FillWidth, 0.5f, "the bar follows");

            f[1].Health.TakeDamage(max * 2f, null); // destroyed
            l = LabelOf(g);
            Assert.AreEqual("4 P-47 THUNDERBOLT", l.count);
            Assert.AreEqual((4f * max - 0.4f * max) / (4f * max), l.health, 1e-5f, "only the surviving members count");

            f[0].Health.Repair(0.25f);
            l = LabelOf(g);
            Assert.AreEqual((4f * max - 0.15f * max) / (4f * max), l.health, 1e-4f, "repairs show at once");

            foreach (GroundUnit u in f.Skip(2)) u.Health.TakeDamage(max * 0.9f, null);
            l = LabelOf(g);
            Assert.Less(l.health, 0.3f);
            Assert.AreEqual(GroupSelectionIndicator.HealthLow, l.HealthColour, "red when low");
        }

        [Test]
        public void HealthBar_TroopGroups_Too()
        {
            var troops = new List<GroundUnit>();
            for (int i = 0; i < 6; i++)
            {
                GameObject go = Object.Instantiate(def.prefab, Far + new Vector3(i * 1.5f, 0f, 0f), Quaternion.identity);
                created.Add(go);
                GroundUnit u = go.GetComponent<GroundUnit>();
                u.Initialize(def, Me);
                u.Weapon.enabled = false;
                object token = new object();
                Assert.IsTrue(TroopGroups.TryReserve(token, def));
                TroopGroups.Admit(u, token);
                troops.Add(u);
            }

            LookAt(Far);
            float max = troops[0].Health.MaxHealth;
            troops[2].Health.TakeDamage(max * 0.5f, null);
            selection.Indicator.Rebuild(cam);
            GroupSelectionIndicator.Label l = selection.Indicator.Labels.Single(x => x.group == TroopGroups.GroupOf(troops[0]));
            TroopGroups.Group g = TroopGroups.GroupOf(troops[2]);
            l = selection.Indicator.Labels.Single(x => x.group == g);
            int n = g.Members.Count(m => m != null && m.IsAlive);
            Assert.AreEqual((n * max - 0.5f * max) / (n * max), l.health, 1e-5f, "summed over its own members");
            Assert.AreEqual("PLAYER", l.owner);
            StringAssert.StartsWith($"<b>PLAYER</b>\n{n} ", l.Drawn);
            Assert.AreEqual(max * 0.5f, troops[2].Health.CurrentHealth, 0.01f);
            Assert.AreEqual(max, troops[3].Health.CurrentHealth);
        }

        // ------------------------------------------------------------------ B. owner names

        [Test]
        public void Labels_ShowTheOwningPlayersName_PerOwner_CompactAndRenamable()
        {
            List<GroundUnit> mine = Flight("p47", 3, Far);
            List<GroundUnit> foe = Flight("me109", 2, Far + new Vector3(25f, 0f, 0f), Foe);
            List<GroundUnit> npc = Flight("b29", 1, Far + new Vector3(-25f, 0f, 0f), BaseController.NpcEnemyOwnerId);
            LookAt(Far, 60f);
            GroupSelectionIndicator.Label a = LabelOf(AircraftGroups.GroupOf(mine[0]));
            GroupSelectionIndicator.Label b = LabelOf(AircraftGroups.GroupOf(foe[0]));
            GroupSelectionIndicator.Label c = LabelOf(AircraftGroups.GroupOf(npc[0]));
            Assert.AreNotSame(AircraftGroups.GroupOf(mine[0]), AircraftGroups.GroupOf(foe[0]), "owners never share a group");
            Assert.AreEqual(("PLAYER", Me), (a.owner, a.ownerId));
            Assert.AreEqual(("TEST ENEMY", Foe), (b.owner, b.ownerId));
            Assert.AreEqual("ENEMY", c.owner);
            Assert.AreEqual("<b>PLAYER</b>\n3 P-47 THUNDERBOLT", a.Drawn, "owner name, then the piece count");
            Assert.AreEqual("<b>TEST ENEMY</b>\n2 " + catalog.Find("me109").displayName.ToUpperInvariant(), b.Drawn);
            Assert.AreEqual(GroupSelectionIndicator.FriendlyLabel, a.colour);
            Assert.AreEqual(GroupSelectionIndicator.HostileLabel, b.colour);

            OwnerNames.Set(Me, "Commander Rhea of the Northern Front");
            a = LabelOf(AircraftGroups.GroupOf(mine[0]));
            Assert.LessOrEqual(a.owner.Length, OwnerNames.MaxLength, "shortened");
            StringAssert.StartsWith("<b>Commander Rhea…</b>\n3 ", a.Drawn);
            OwnerNames.Set(Me, null);
            Assert.AreEqual("PLAYER", LabelOf(AircraftGroups.GroupOf(mine[0])).owner, "default restored");
        }

        [Test]
        public void LabelText_IsRebuiltOnlyWhenItChanges_NotEveryFrame_AndHealthMovesOnlyTheBar()
        {
            List<GroundUnit> f = Flight("p47", 5, Far);
            AircraftGroups.Group g = AircraftGroups.GroupOf(f[0]);
            LookAt(Far);
            GroupSelectionIndicator.Label l = LabelOf(g);
            int builds = l.TextBuilds;
            for (int i = 0; i < 30; i++) { UnitSystemDriver.Tick(Dt); selection.Indicator.Rebuild(cam); }
            Assert.AreEqual(builds, l.TextBuilds, "30 frames, no rebuild");
            f[0].Health.TakeDamage(300f, null);
            selection.Indicator.Rebuild(cam);
            Assert.AreEqual(builds, l.TextBuilds, "damage changes the bar, not the text");
            Assert.Less(l.FillWidth, GroupSelectionIndicator.HealthBarWidth);
            f[4].Health.TakeDamage(1e6f, null);
            selection.Indicator.Rebuild(cam);
            Assert.AreEqual(builds + 1, l.TextBuilds, "a loss rebuilds it once");
            Assert.AreEqual("4 P-47 THUNDERBOLT", l.count);
        }

        [Test]
        public void Mass_300Aircraft_121Groups_And_40TroopGroups_LabelledWithBars_NoTextWorkWhenNothingChanged()
        {
            string[] ids = catalog.entries.Select(e => e.definition.unitId).ToArray();
            var all = new List<GroundUnit>();
            for (int i = 0; i < 300; i++)
            {
                // Per type in blocks, each block by itself, so every group fills up (like production at one base).
                int type = i % ids.Length, k = i / ids.Length;
                GroundUnit u = Spawn(ids[type], Far + new Vector3(type * 30f + k % 6 * 2f, 0f, k / 6 * 2f), i % 4 == 0 ? Foe : Me);
                AircraftGroups.Admit(u, null);
                all.Add(u);
            }

            var troopsAt = Far + new Vector3(0f, 0f, 60f);
            for (int i = 0; i < 40 * 5; i++)
            {
                GameObject go = Object.Instantiate(def.prefab, troopsAt + new Vector3(i % 40 * 6f, 0f, i / 40 * 1.5f), Quaternion.identity);
                created.Add(go);
                GroundUnit u = go.GetComponent<GroundUnit>();
                u.Initialize(def, Me);
                u.Weapon.enabled = false;
                object token = new object();
                if (TroopGroups.TryReserve(token, def)) TroopGroups.Admit(u, token);
            }

            LookAt(Far + new Vector3(140f, 0f, 30f), 260f);
            selection.Indicator.Rebuild(cam);
            int groups = AircraftGroups.Groups.Count + TroopGroups.Groups.Count;
            List<GroupSelectionIndicator.Label> labels = selection.Indicator.Labels.ToList();
            Assert.AreEqual(groups, labels.Count, "one label per group");
            Assert.IsTrue(labels.All(l => l.healthMax > 0f && l.health > 0.99f && !string.IsNullOrEmpty(l.owner)));
            Assert.IsTrue(labels.Where(l => l.aircraft != null).All(l => l.owner == OwnerNames.Of(l.aircraft.Members[0].OwnerId)), "each group's own owner");
            int shown = labels.Count(l => l.shown);
            for (int i = 0; i < 5; i++) selection.Indicator.Rebuild(cam); // warm
            int builds = labels.Sum(l => l.TextBuilds);
            var sw = Stopwatch.StartNew();
            long before = System.GC.GetAllocatedBytesForCurrentThread();
            const int Frames = 60;
            for (int i = 0; i < Frames; i++) selection.Indicator.Rebuild(cam);
            long bytes = System.GC.GetAllocatedBytesForCurrentThread() - before;
            double ms = sw.Elapsed.TotalMilliseconds / Frames;
            Assert.AreEqual(builds, labels.Sum(l => l.TextBuilds), "nothing changed: no text rebuilt");
            all[7].Health.TakeDamage(500f, null);
            selection.Indicator.Rebuild(cam);
            Assert.AreEqual(builds, labels.Sum(l => l.TextBuilds), "damage moves one bar, no text");
            Assert.IsFalse(AnyVisibleOverlap(labels, out string pair), "no visible overlap: " + pair);
            Debug.Log($"[GroupLabels] {AircraftGroups.Groups.Count} aircraft groups + {TroopGroups.Groups.Count} troop groups, {shown} on screen, {labels.Count(l => l.Visible)} drawn ({labels.Count(l => l.overlapHidden)} hidden by overlap): label pass incl. overlap rule {ms:F3} ms per frame (Editor), {bytes / Frames} bytes allocated per frame");
            Assert.AreEqual(0, bytes / Frames, "label pass and overlap rule allocate nothing per frame");
        }

        // ------------------------------------------------------------------ label overlap (2026-12-22)

        private List<GroundUnit> Crowd(int groups, Vector3 at, float spacing)
        {
            var all = new List<GroundUnit>();
            for (int i = 0; i < groups; i++)
            {
                // B-29 and Ho 229 fly in groups of one: one label per aircraft, packed on a small grid.
                GroundUnit u = Spawn(i % 2 == 0 ? "b29" : "ho229", at + new Vector3(i % 12 * spacing, 0f, i / 12 * spacing), i % 5 == 0 ? Foe : Me);
                AircraftGroups.Admit(u, null);
                all.Add(u);
            }

            return all;
        }

        private static bool AnyVisibleOverlap(List<GroupSelectionIndicator.Label> labels, out string detail)
        {
            detail = null;
            var vis = labels.Where(l => l.Visible).ToList();
            for (int i = 0; i < vis.Count; i++)
            for (int k = i + 1; k < vis.Count; k++)
                if (vis[i].ScreenRect.Overlaps(vis[k].ScreenRect)) { detail = vis[i].count + " / " + vis[k].count; return true; }
            return false;
        }

        [Test]
        public void Overlap_120Groups_FarZoomHidesOnlyOverlappingLabels_ZoomingInRestoresThem_UnitsUntouched()
        {
            List<GroundUnit> crowd = Crowd(120, Far, 3.2f);
            Vector3 middle = Far + new Vector3(11 * 3.2f * 0.5f, 0f, 9 * 3.2f * 0.5f);
            int lastVisible = -1;
            var visibleAt = new List<(float height, int visible)>();
            foreach (float height in new[] { 400f, 200f, 100f, 50f, 25f })
            {
                LookAt(middle, height);
                selection.Indicator.Rebuild(cam);
                List<GroupSelectionIndicator.Label> labels = selection.Indicator.Labels.ToList();
                Assert.AreEqual(120, labels.Count, "every group keeps its label (hidden labels are only not drawn)");
                Assert.IsFalse(AnyVisibleOverlap(labels, out string pair), $"height {height}: visible labels overlap ({pair})");
                Assert.IsTrue(labels.All(l => l.owner != null && l.count != null && l.healthMax > 0f), "name, count and bar data kept for every label");
                Assert.IsTrue(labels.Where(l => l.overlapHidden).All(l => !l.text.gameObject.activeSelf), "a hidden label is not drawn");
                int visible = labels.Count(l => l.Visible);
                visibleAt.Add((height, visible));
                Assert.GreaterOrEqual(visible, lastVisible, "zooming in never shows fewer labels");
                lastVisible = visible;
            }

            Debug.Log("[Declutter] visible labels by camera height: " + string.Join(", ", visibleAt.Select(v => $"{v.height:0}: {v.visible}/120")));
            Assert.Less(visibleAt[0].visible, 120, "far zoom: crowded labels are thinned");
            Assert.Greater(visibleAt[visibleAt.Count - 1].visible, visibleAt[0].visible * 2, "close zoom brings them back");
            Assert.IsTrue(crowd.All(u => u.gameObject.activeSelf && u.Flight.IsModelShown), "units are never hidden");
        }

        [Test]
        public void Overlap_SelectedAndHoveredGroupsWin_HostileAndDamagedBeforePlainOnes()
        {
            List<GroundUnit> crowd = Crowd(60, Far, 1.2f);
            Vector3 middle = Far + new Vector3(6f, 0f, 3f);
            LookAt(middle, 220f);
            selection.Indicator.Rebuild(cam);
            List<GroupSelectionIndicator.Label> labels = selection.Indicator.Labels.ToList();
            GroupSelectionIndicator.Label hidden = labels.First(l => l.overlapHidden && l.colour == GroupSelectionIndicator.FriendlyLabel);
            GroundUnit pick = hidden.aircraft.Members[0];

            selection.Select(pick);
            selection.Indicator.Rebuild(cam);
            Assert.IsTrue(hidden.selected && hidden.Visible, "a selected group's label is always placed first");
            selection.ClearSelection();
            selection.Indicator.Rebuild(cam);

            GroupSelectionIndicator.Label other = labels.First(l => l.overlapHidden && l != hidden);
            GroupSelectionIndicator.PointerOverride = other.screenPoint;
            selection.Indicator.Rebuild(cam);
            Assert.IsTrue(other.hovered && other.Visible, "the group under the cursor is shown");
            GroupSelectionIndicator.PointerOverride = new Vector2(-9999f, -9999f);

            GroupSelectionIndicator.Label plain = selection.Indicator.Labels.First(l => l.overlapHidden && l.colour == GroupSelectionIndicator.FriendlyLabel);
            GroundUnit hurt = plain.aircraft.Members[0];
            hurt.Health.TakeDamage(hurt.Health.MaxHealth * 0.8f, null);
            selection.Indicator.Rebuild(cam);
            Rect pr = plain.ScreenRect;
            List<GroupSelectionIndicator.Label> blockers = selection.Indicator.Labels.Where(l => l != plain && l.Visible && l.ScreenRect.Overlaps(pr)).ToList();
            Assert.IsTrue(plain.Visible || blockers.All(b => b.colour == GroupSelectionIndicator.HostileLabel || b.health < 0.5f),
                "a badly damaged group outranks every undamaged friendly neighbour (only hostile or damaged ones may still cover it)");
            int hostileShown = selection.Indicator.Labels.Count(l => l.colour == GroupSelectionIndicator.HostileLabel && l.Visible);
            int hostile = selection.Indicator.Labels.Count(l => l.colour == GroupSelectionIndicator.HostileLabel);
            int friendlyShown = selection.Indicator.Labels.Count(l => l.colour == GroupSelectionIndicator.FriendlyLabel && l.Visible);
            int friendly = selection.Indicator.Labels.Count(l => l.colour == GroupSelectionIndicator.FriendlyLabel);
            Debug.Log($"[Declutter] hostile shown {hostileShown}/{hostile}, friendly shown {friendlyShown}/{friendly}");
            Assert.GreaterOrEqual((float)hostileShown / hostile, (float)friendlyShown / friendly, "hostile groups are preferred");
        }

        [Test]
        public void Overlap_HidingAndRestoringFade_EnteringTheScreenDoesNot_NoFlickerWhenStill()
        {
            List<GroundUnit> crowd = Crowd(40, Far, 2.5f);
            Vector3 middle = Far + new Vector3(14f, 0f, 4f);
            LookAt(middle, 30f);
            selection.Indicator.Rebuild(cam, 0f);
            List<GroupSelectionIndicator.Label> labels = selection.Indicator.Labels.ToList();
            Assert.IsTrue(labels.Where(l => l.Visible).All(l => l.Alpha == 1f), "labels that arrive appear at once");
            Assert.IsTrue(labels.Where(l => l.shown && l.overlapHidden).All(l => l.Alpha == 0f), "...and crowded ones never pop in first");
            int visibleNear = labels.Count(l => l.Visible);
            var wasVisible = new HashSet<GroupSelectionIndicator.Label>(labels.Where(l => l.Visible));

            LookAt(middle, 300f); // zoom out: most labels start to fade
            selection.Indicator.Rebuild(cam, 0.05f);
            List<GroupSelectionIndicator.Label> fading = labels.Where(l => l.shown && l.overlapHidden && wasVisible.Contains(l)).ToList();
            Assert.Greater(fading.Count, 0);
            Assert.IsTrue(fading.All(l => l.Alpha > 0f && l.Alpha < 1f), "fading out, not cut");
            for (int i = 0; i < 10; i++) selection.Indicator.Rebuild(cam, 0.05f);
            Assert.IsTrue(fading.All(l => l.Alpha == 0f && !l.text.gameObject.activeSelf), "gone after the fade");

            var before = labels.Select(l => l.Visible).ToList();
            for (int i = 0; i < 30; i++) selection.Indicator.Rebuild(cam, 0.016f);
            CollectionAssert.AreEqual(before, labels.Select(l => l.Visible).ToList(), "nothing moves: the same labels stay");

            LookAt(middle, 30f); // zoom back in: restored smoothly
            selection.Indicator.Rebuild(cam, 0.05f);
            Assert.IsTrue(fading.Where(l => l.Visible).All(l => l.Alpha > 0f && l.Alpha < 1f), "fading back in");
            for (int i = 0; i < 10; i++) selection.Indicator.Rebuild(cam, 0.05f);
            Assert.AreEqual(visibleNear, labels.Count(l => l.Visible && l.Alpha == 1f), "all restored");
            Assert.IsNotNull(crowd);
        }

        // ------------------------------------------------------------------ individual HP percentages (2026-12-22)

        private FlakHpIndicators hp;

        private void Frame()
        {
            if (hp == null)
            {
                var host = new GameObject("Test HP Labels");
                created.Add(host);
                hp = host.AddComponent<FlakHpIndicators>();
            }

            hp.Selection = selection;
            selection.Indicator.HpLabels = hp;
            TroopHpDisplay.Prune();
            hp.Rebuild(cam);
            selection.Indicator.Rebuild(cam);
        }

        private static Rect BoxOf(FlakHpIndicators.Entry e)
        {
            Vector2 p = ((RectTransform)e.text.transform).anchoredPosition;
            return new Rect(p.x - e.text.preferredWidth * 0.5f, p.y, e.text.preferredWidth, e.text.preferredHeight);
        }

        private List<GroundUnit> TroopGroup(int n, Vector3 at)
        {
            var troops = new List<GroundUnit>();
            object token = new object();
            Assert.IsTrue(TroopGroups.TryReserve(token, def));
            for (int i = 0; i < n; i++)
            {
                GameObject go = Object.Instantiate(def.prefab, at + new Vector3(i * 1.5f, 0f, 0f), Quaternion.identity);
                created.Add(go);
                GroundUnit u = go.GetComponent<GroundUnit>();
                u.Initialize(def, Me);
                u.Weapon.enabled = false;
                TroopGroups.Admit(u, token);
                troops.Add(u);
            }

            return troops;
        }

        [Test]
        public void HpPercentages_NeverCoverAGroupLabel_AtAnyZoom_AircraftAndTroops_HpAndUnitsUntouched()
        {
            TroopHpDisplay.Clear();
            List<GroundUnit> air = Flight("p47", 5, Far);
            List<GroundUnit> troops = TroopGroup(5, Far + new Vector3(0f, 0f, -6f));
            var all = air.Concat(troops).ToList();
            foreach (GroundUnit u in all) u.Health.TakeDamage(u.Health.MaxHealth * 0.3f, null);
            var hpBefore = all.Select(u => u.Health.CurrentHealth).ToList();
            int shownTotal = 0, hiddenTotal = 0;
            var log = new List<string>();
            foreach (float height in new[] { 6f, 10f, 16f, 25f, 40f, 70f })
            {
                LookAt(Far + new Vector3(3f, 0f, -3f), height);
                Frame();
                List<Rect> groups = selection.Indicator.DrawnRects.ToList();
                Assert.Greater(groups.Count, 0, $"height {height}: group labels drawn");
                List<FlakHpIndicators.Entry> shown = hp.Visible.Where(e => e.troop != null).ToList();
                foreach (FlakHpIndicators.Entry e in shown)
                foreach (Rect g in groups)
                    Assert.IsFalse(BoxOf(e).Overlaps(g), $"height {height}: {e.Label} over a group label {g}");
                Assert.IsTrue(shown.All(e => e.text.gameObject.activeSelf));
                shownTotal += shown.Count;
                hiddenTotal += hp.HiddenByGroupLabels;
                log.Add($"{height:0}: {shown.Count} shown, {hp.HiddenByGroupLabels} hidden");
            }

            Debug.Log("[HpLabels] damaged aircraft + troops by camera height: " + string.Join(", ", log));
            Assert.Greater(shownTotal, 0, "percentages were really shown");
            Assert.Greater(hiddenTotal, 0, "some would have covered a group label");
            CollectionAssert.AreEqual(hpBefore, all.Select(u => u.Health.CurrentHealth).ToList(), "health untouched");
            Assert.IsTrue(all.All(u => u.gameObject.activeInHierarchy && u.IsAlive), "units untouched");
        }

        [Test]
        public void SelectedAndHoveredUnits_ShowTheirPercentage_EvenAtFullHealth_BesideTheModelWhenALabelIsAbove()
        {
            TroopHpDisplay.Clear();
            List<GroundUnit> air = Flight("p47", 3, Far);
            List<GroundUnit> troops = TroopGroup(3, Far + new Vector3(0f, 0f, -8f));
            LookAt(Far + new Vector3(3f, 0f, -4f), 12f);
            Frame();
            Assert.AreEqual(0, hp.Visible.Count(e => e.troop != null), "full health, nothing selected: no percentages (as before)");

            foreach (GroundUnit pick in new[] { air[1], troops[1] })
            {
                selection.ClearSelection();
                selection.Select(pick);
                Frame();
                FlakHpIndicators.Entry e = hp.Find(pick.Health);
                Assert.IsNotNull(e, pick.Definition.unitId + " selected: its percentage shows");
                Assert.AreEqual("100%", e.Label);
                Assert.IsTrue(e.priority);
                foreach (Rect g in selection.Indicator.DrawnRects) Assert.IsFalse(BoxOf(e).Overlaps(g), "never over a group label");
                Assert.AreEqual(selection.Selected.Count, hp.Visible.Count(x => x.troop != null && x.priority), "every selected unit with room shows");
            }

            selection.ClearSelection();
            foreach (GroundUnit pick in new[] { air[2], troops[0] })
            {
                Vector3 sp = cam.WorldToScreenPoint(pick.BodyPoint);
                GroupSelectionIndicator.PointerOverride = new Vector2(sp.x + 3f, sp.y - 2f);
                Frame();
                Assert.AreSame(pick.Health, hp.Hovered, "the unit under the cursor");
                FlakHpIndicators.Entry e = hp.Find(pick.Health);
                Assert.IsNotNull(e, pick.Definition.unitId + " hovered: its percentage shows");
                Assert.AreEqual("100%", e.Label);
                foreach (Rect g in selection.Indicator.DrawnRects) Assert.IsFalse(BoxOf(e).Overlaps(g), "never over a group label");
                Assert.AreEqual(1, hp.Visible.Count(x => x.troop != null), "only the hovered one");
            }

            GroupSelectionIndicator.PointerOverride = new Vector2(-9999f, -9999f);
            Frame();
            Assert.IsNull(hp.Hovered);
            Assert.AreEqual(0, hp.Visible.Count(x => x.troop != null), "gone when the cursor leaves");
        }

        [Test]
        public void ExtremeZoom_SelectedUnitsKeepTheirPercentage_OnlyWhereClear_OthersKeepTheSizeLimit()
        {
            TroopHpDisplay.Clear();
            List<GroundUnit> air = Flight("p47", 5, Far);
            List<GroundUnit> troops = TroopGroup(4, Far + new Vector3(0f, 0f, -30f));
            var all = air.Concat(troops).ToList();
            air[1].Health.TakeDamage(air[1].Health.MaxHealth * 0.4f, null);
            troops[2].Health.TakeDamage(troops[2].Health.MaxHealth * 0.5f, null);
            var hpBefore = all.Select(u => u.Health.CurrentHealth).ToList();
            Vector3 middle = Far + new Vector3(3f, 0f, -4f);

            // Far enough that every model is below the size limit: the damaged units (listed) show nothing - as before.
            LookAt(middle, 110f);
            Frame();
            foreach (GroundUnit u in all)
            {
                Vector3 sp = cam.WorldToScreenPoint(u.Health.DisplayEntry.LabelPoint);
                float px = Mathf.Abs(cam.WorldToScreenPoint(u.Health.DisplayEntry.LabelPoint + cam.transform.up * u.Health.DisplayEntry.Size).y - sp.y);
                Assert.Less(px, FlakHpIndicators.MinTroopPixels, u.name + " is below the size limit at this zoom");
            }
            Assert.AreEqual(0, hp.Visible.Count(e => e.troop != null), "unselected units keep the size limit");

            // Hovered only: still the size limit.
            Vector3 hs = cam.WorldToScreenPoint(air[3].BodyPoint);
            GroupSelectionIndicator.PointerOverride = new Vector2(hs.x, hs.y);
            Frame();
            Assert.AreEqual(0, hp.Visible.Count(e => e.troop != null), "a hovered (unselected) speck shows no percentage");
            GroupSelectionIndicator.PointerOverride = new Vector2(-9999f, -9999f);

            foreach (GroundUnit pick in new[] { air[0], troops[0] })
            {
                selection.ClearSelection();
                selection.Select(pick);
                Frame();
                List<FlakHpIndicators.Entry> shown = hp.Visible.Where(e => e.troop != null).ToList();
                var selectedHealth = selection.Selected.Select(u => u.Health).ToList();
                Assert.Greater(shown.Count, 0, pick.Definition.unitId + ": selected specks keep a percentage where it is clear");
                Assert.IsTrue(shown.All(e => selectedHealth.Contains(e.troop)), "only selected units below the limit");
                foreach (FlakHpIndicators.Entry e in shown)
                {
                    Assert.AreEqual(e.troop.HealthPercent + "%", e.Label, "the real percentage");
                    Vector3 sp = cam.WorldToScreenPoint(e.troop.DisplayEntry.LabelPoint);
                    Vector2 at = ((RectTransform)e.text.transform).anchoredPosition;
                    Assert.AreEqual(sp.x, at.x, 0.5f, "directly above or under its own unit (never moved aside)");
                    foreach (Rect g in selection.Indicator.DrawnRects) Assert.IsFalse(BoxOf(e).Overlaps(g), "never over a group label");
                    foreach (FlakHpIndicators.Entry o in shown)
                        if (o != e) Assert.IsFalse(FlakHpIndicators.LabelBox(at, e.percent, 1f).Overlaps(FlakHpIndicators.LabelBox(((RectTransform)o.text.transform).anchoredPosition, o.percent, 1f)), "never over another percentage");
                }

                GroundUnit worst = pick == air[0] ? air[1] : troops[2];
                Assert.IsNotNull(hp.Find(worst.Health), "the most damaged selected unit is placed first");
                Debug.Log($"[HpLabels] extreme zoom, {pick.Definition.unitId} group selected: {shown.Count} of {selection.Selected.Count} percentages shown");
            }

            // A dense selection: only the ones with room show; none overlap.
            selection.ClearSelection();
            List<GroundUnit> crowd = Crowd(36, Far + new Vector3(40f, 0f, 0f), 1.2f);
            foreach (GroundUnit u in crowd) selection.Select(u, true);
            LookAt(Far + new Vector3(46f, 0f, 2f), 110f);
            Frame();
            List<FlakHpIndicators.Entry> dense = hp.Visible.Where(e => e.troop != null).ToList();
            Assert.Greater(dense.Count, 0);
            Assert.Less(dense.Count, selection.Selected.Count, "not forced when there is no room");
            for (int i = 0; i < dense.Count; i++)
            {
                foreach (Rect g in selection.Indicator.DrawnRects) Assert.IsFalse(BoxOf(dense[i]).Overlaps(g), "dense: never over a group label");
                for (int k = i + 1; k < dense.Count; k++)
                    Assert.IsFalse(FlakHpIndicators.LabelBox(((RectTransform)dense[i].text.transform).anchoredPosition, dense[i].percent, 1f)
                        .Overlaps(FlakHpIndicators.LabelBox(((RectTransform)dense[k].text.transform).anchoredPosition, dense[k].percent, 1f)), "dense: never over each other");
            }

            Debug.Log($"[HpLabels] extreme zoom, {selection.Selected.Count} single-aircraft groups selected: {dense.Count} percentages shown");
            for (int i = 0; i < 5; i++) { hp.Rebuild(cam); selection.Indicator.Rebuild(cam, 0.016f); }
            long bytes0 = System.GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 30; i++) { hp.Rebuild(cam); selection.Indicator.Rebuild(cam, 0.016f); }
            long perFrame = (System.GC.GetAllocatedBytesForCurrentThread() - bytes0) / 30;
            Debug.Log($"[HpLabels] extreme zoom selection: {perFrame} bytes per frame");
            Assert.AreEqual(0, perFrame, "no allocation per frame");
            CollectionAssert.AreEqual(hpBefore, all.Select(u => u.Health.CurrentHealth).ToList(), "health untouched");
            Assert.IsTrue(all.Concat(crowd).All(u => u.gameObject.activeInHierarchy && u.IsAlive), "units untouched");
        }

        [Test]
        public void NearbySpots_KeepLabelsCloseToTheirGroup_PriorityOrderKept_NoOverlap()
        {
            List<GroundUnit> crowd = Crowd(80, Far, 2.4f);
            Vector3 middle = Far + new Vector3(13f, 0f, 7f);
            LookAt(middle, 120f);
            selection.Indicator.Rebuild(cam);
            List<GroupSelectionIndicator.Label> labels = selection.Indicator.Labels.ToList();
            Assert.IsFalse(AnyVisibleOverlap(labels, out string pair), pair);
            List<GroupSelectionIndicator.Label> moved = labels.Where(l => l.Visible && l.Offset != Vector2.zero).ToList();
            foreach (GroupSelectionIndicator.Label l in moved)
            {
                Assert.LessOrEqual(Mathf.Abs(l.Offset.x), l.ScreenRect.width * 0.56f, "at most about half a label sideways");
                Assert.LessOrEqual(l.Offset.y, l.ScreenRect.height * 1.01f, "at most one label up");
                Assert.GreaterOrEqual(l.Offset.y, 0f, "never down over the units");
            }

            // The priority order still decides: no hidden label outranks a shown one that it would have displaced at its own spot.
            GroupSelectionIndicator.Label top = labels.Where(l => l.shown).OrderByDescending(l => l.Priority).First();
            Assert.IsTrue(top.Visible && top.Offset == Vector2.zero, "the best-ranked label keeps its own spot");
            Debug.Log($"[Declutter] nearby spots: {labels.Count(l => l.Visible)} drawn of {labels.Count(l => l.shown)}, {moved.Count} of them on a nearby spot");

            // Still: nothing moves when nothing changes.
            var before = labels.Select(l => (l.Visible, l.Offset)).ToList();
            for (int i = 0; i < 20; i++) selection.Indicator.Rebuild(cam, 0.016f);
            CollectionAssert.AreEqual(before, labels.Select(l => (l.Visible, l.Offset)).ToList(), "stable");
            Assert.IsNotNull(crowd);
        }

        // ------------------------------------------------------------------ C. repair at home

        private (BaseController b, GroundUnit u) WaitingAtHome(string baseType = "Air", bool cranes = true, string id = "p47")
        {
            BaseController b = NewBase(baseType);
            Grant(ResourceType.Gold, 100000);
            Grant(ResourceType.Iron, 100000000);
            Grant(ResourceType.Aluminium, 100000000);
            Grant(ResourceType.Concrete, 100000000);
            if (cranes) Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(b, BuildingType.RepairCrane));
            RepairCraneZones.InvalidateCache();
            UnitDefinition d = catalog.Find(id);
            Vector3 slot = BaseAircraftProduction.StagingPosition(b, d, out float yaw);
            GroundUnit u = Spawn(id, slot);
            u.BeginDeployment(b, -1, new[] { slot }, yaw);
            u.Flight.SetStagingPlace(slot);
            AircraftGroups.Admit(u, b);
            for (int i = 0; i < 200 && u.State != UnitState.Ready; i++) Tick();
            Assert.AreEqual(UnitState.Ready, u.State, "deployed");
            Assert.IsFalse(RepairCraneService.IsInRange(b, u.Health.Position), "the staging place is outside every crane zone");
            return (b, u);
        }

        private static void Tick()
        {
            UnitSystemDriver.Tick(Dt);
            RepairCraneService.Tick(Dt);
        }

        private static void Run(float seconds) { for (float t = 0f; t < seconds - 1e-4f; t += Dt) Tick(); }

        [Test]
        public void Crane_DamagedAircraftWaitingAtHome_FliesOverTheZone_HealsAtTheCraneRate_AndReturns()
        {
            (BaseController b, GroundUnit u) = WaitingAtHome();
            Vector3 staging = u.Flight.StagingPlace;
            float max = u.Health.MaxHealth;
            u.Health.TakeDamage(max * 0.01f, null);
            Run(0.3f);
            Assert.IsTrue(AircraftCraneVisits.IsVisiting(u), "sent to the crane");
            Assert.IsTrue(AircraftCraneVisits.TryGetPoint(u, out Vector3 point));
            Assert.IsTrue(RepairCraneService.IsInRange(b, point), "the point lies in a real crane zone");
            float started = -1f, hpAtStart = 0f, t = 0f;
            for (; t < 120f && u.Health.HealthFraction < 1f; t += Dt)
            {
                Tick();
                if (started < 0f && RepairCraneService.IsRepairing(u.Health)) { started = t; hpAtStart = u.Health.CurrentHealth; }
                if (RepairCraneService.IsRepairing(u.Health)) Assert.IsTrue(RepairCraneService.IsInRange(b, u.Health.Position), "heals only inside the zone");
            }

            Assert.GreaterOrEqual(started, 0f, "repaired by the crane");
            Assert.AreEqual(1f, u.Health.HealthFraction, 1e-5f, "fully repaired");
            float rate = RepairCraneSettings.FractionPerSecond(settings.RepairCraneSettings);
            float expected = (max - hpAtStart) / (rate * max);
            Assert.AreEqual(expected, t - started, 0.6f, "at the configured crane rate (one session, never doubled)");
            Run(0.3f);
            Assert.IsFalse(AircraftCraneVisits.IsVisiting(u));
            Run(20f);
            Assert.Less(Vector2.Distance(new Vector2(u.transform.position.x, u.transform.position.z), new Vector2(staging.x, staging.z)), 0.2f, "back at its staging place");
            Assert.IsFalse(RepairCraneService.IsRepairing(u.Health));
        }

        [Test]
        public void Crane_NoHealing_WithoutCranes_AwayFromHome_OrForAnotherOwner_AndAnOrderEndsTheVisit()
        {
            // No cranes: stays, unhealed.
            (BaseController b0, GroundUnit plain) = WaitingAtHome(cranes: false);
            plain.Health.TakeDamage(100f, null);
            float hp = plain.Health.CurrentHealth;
            Run(5f);
            Assert.IsFalse(AircraftCraneVisits.IsVisiting(plain));
            Assert.AreEqual(hp, plain.Health.CurrentHealth, "no crane, no healing");

            // Travelling elsewhere: never sent, never healed.
            (BaseController b1, GroundUnit away) = WaitingAtHome();
            Assert.IsTrue(away.Mover.MoveTo(b1.transform.position + new Vector3(60f, 0f, 60f)));
            Run(1f);
            away.Health.TakeDamage(100f, null);
            hp = away.Health.CurrentHealth;
            Run(8f);
            Assert.IsFalse(AircraftCraneVisits.IsVisiting(away), "not at its staging place");
            Assert.AreEqual(hp, away.Health.CurrentHealth, "no automatic healing elsewhere");

            // A base the player does not own: no repair.
            (BaseController b2, GroundUnit lost) = WaitingAtHome();
            b2.SetOwner(Foe);
            lost.Health.TakeDamage(100f, null);
            hp = lost.Health.CurrentHealth;
            Run(5f);
            Assert.IsFalse(AircraftCraneVisits.IsVisiting(lost));
            Assert.AreEqual(hp, lost.Health.CurrentHealth);

            // An order during the visit ends it: no return trip, no healing out there.
            (BaseController b3, GroundUnit ordered) = WaitingAtHome();
            ordered.Health.TakeDamage(ordered.Health.MaxHealth * 0.3f, null);
            Run(0.3f);
            Assert.IsTrue(AircraftCraneVisits.IsVisiting(ordered));
            Vector3 there = b3.transform.position + new Vector3(-70f, 0f, 40f);
            Assert.IsTrue(ordered.CommandMove(there));
            Run(0.5f);
            Assert.IsFalse(AircraftCraneVisits.IsVisiting(ordered), "the player's order wins");
            Run(15f);
            hp = ordered.Health.CurrentHealth;
            Run(5f);
            Assert.AreEqual(hp, ordered.Health.CurrentHealth, "no healing away from the crane");
            Vector3 at = ordered.Mover.IsDriving ? ordered.Mover.Destination : ordered.transform.position;
            Assert.Less(Vector2.Distance(new Vector2(at.x, at.z), new Vector2(there.x, there.z)), 5f, "still where it was ordered (a formation place near the point)");
            Assert.Greater(Vector3.Distance(at, ordered.Flight.StagingPlace), 50f, "not sent back home");
        }

        [Test]
        public void Crane_ManyDamagedAircraft_OneSessionEach_SpreadOverTheZones_GroupBarRises()
        {
            BaseController b = NewBase("Air");
            Grant(ResourceType.Gold, 100000);
            Grant(ResourceType.Iron, 100000000);
            Grant(ResourceType.Aluminium, 100000000);
            Grant(ResourceType.Concrete, 100000000);
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(b, BuildingType.RepairCrane));
            RepairCraneZones.InvalidateCache();
            UnitDefinition d = catalog.Find("p47");
            var fleet = new List<GroundUnit>();
            for (int i = 0; i < 10; i++)
            {
                Vector3 slot = BaseAircraftProduction.StagingPosition(b, d, out float yaw);
                GroundUnit u = Spawn("p47", slot);
                u.BeginDeployment(b, -1, new[] { slot }, yaw);
                u.Flight.SetStagingPlace(slot);
                AircraftGroups.Admit(u, b);
                fleet.Add(u);
            }

            Run(3f);
            foreach (GroundUnit u in fleet) u.Health.TakeDamage(u.Health.MaxHealth * 0.2f, null);
            LookAt(b.transform.position, 60f);
            AircraftGroups.Group g = AircraftGroups.GroupOf(fleet[0]);
            float before = LabelOf(g).health;
            Run(20f);
            Assert.AreEqual(10, fleet.Count(AircraftCraneVisits.IsVisiting), "all ten go");
            Assert.AreEqual(fleet.Count(u => RepairCraneService.IsRepairing(u.Health)), RepairCraneService.ActiveCount, "one session per aircraft");
            Assert.AreEqual(10, RepairCraneService.ActiveCount, "all ten in a zone and repairing");
            int distinct = fleet.Select(u => { AircraftCraneVisits.TryGetPoint(u, out Vector3 p); return p.ToString("F2"); }).Distinct().Count();
            Assert.GreaterOrEqual(distinct, Mathf.Min(10, AircraftCraneVisits.Points(b).Count), "spread over the visit points");
            float hp = fleet[0].Health.CurrentHealth;
            Run(10f);
            float rate = RepairCraneSettings.FractionPerSecond(settings.RepairCraneSettings);
            Assert.AreEqual(rate * fleet[0].Health.MaxHealth * 10f, fleet[0].Health.CurrentHealth - hp, rate * fleet[0].Health.MaxHealth * 0.3f, "the crane rate, once");
            Assert.Greater(LabelOf(g).health, before, "the group bar rises with the repairs");
        }

        // ------------------------------------------------------------------ D. production base types

        [Test]
        public void Production_Aircraft_OnlyAtAirAirNavalAndAirRail_AirHeliStaysDisabled()
        {
            var allowed = new HashSet<TroopBaseType> { TroopBaseType.Air, TroopBaseType.AirNaval, TroopBaseType.AirRail };
            foreach (AircraftCatalog.Entry e in catalog.entries)
            foreach (TroopBaseType t in TroopBaseTypes.All)
                Assert.AreEqual(allowed.Contains(t), UnitEligibility.IsEligible(e.definition, t), $"{e.definition.unitId} at {t}");
            Assert.IsFalse(catalog.entries.Any(e => UnitEligibility.IsEligible(e.definition, TroopBaseType.AirHeli)), "Air Heli stays disabled");
        }
    }
}
