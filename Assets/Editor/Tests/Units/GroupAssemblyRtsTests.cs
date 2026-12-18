using System.Collections.Generic;
using System.Linq;
using Ironveil.Economy;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Ironveil.Units.Tests
{
    /// <summary>
    /// Row 3 gameplay completion (2026-12-03):
    ///   - troop GROUP ASSEMBLY: produced troops join the compatible incomplete group (mixed groups of 5 for the four light
    ///     tanks, dedicated groups of 27 for the Breda 501), incomplete groups are real groups (one Group Limit slot each),
    ///     the Group Limit holds production, a freed place resumes it, troops assemble beside their group-mates and join
    ///     a group that was ordered away;
    ///   - RTS CONTROLS through the real input path (UnitSelectionController.ProcessPointer): click, double-click (group),
    ///     drag box (drawn rectangle, multi-type, enemies excluded), UI exclusion, right-click move in group formations;
    ///   - troop HALF-TIME BUILDS: the actual production timer, the price table, refusals, the order behind, mixed queues,
    ///     building Half-Time untouched, and the Box 10 TROOPS tab button.
    /// </summary>
    public class GroupAssemblyRtsTests : UnitTestFixture
    {
        private const string BredaPath = "Assets/Data/Units/WW2/Light Troops/Breda 501.asset";
        private const string Bt7Path = "Assets/Data/Units/WW2/Light Tanks/BT-7.asset";
        private const string T70Path = "Assets/Data/Units/WW2/Light Tanks/T-70.asset";
        private const string TetrarchPath = "Assets/Data/Units/WW2/Light Tanks/Tetrarch.asset";

        private UnitDefinition breda, bt7, t70, tetrarch;
        private GameObject ground;
        private Camera cam;
        private RenderTexture camTarget;

        [SetUp]
        public void SetUpGroups()
        {
            breda = AssetDatabase.LoadAssetAtPath<UnitDefinition>(BredaPath);
            bt7 = AssetDatabase.LoadAssetAtPath<UnitDefinition>(Bt7Path);
            t70 = AssetDatabase.LoadAssetAtPath<UnitDefinition>(T70Path);
            tetrarch = AssetDatabase.LoadAssetAtPath<UnitDefinition>(TetrarchPath);
            Assert.IsNotNull(breda); Assert.IsNotNull(bt7); Assert.IsNotNull(t70); Assert.IsNotNull(tetrarch);
            UnitSelectionController.AutoInput = false;
        }

        [TearDown]
        public void TearDownGroups()
        {
            UnitSelectionController.AutoInput = true;
            if (camTarget != null) { cam.targetTexture = null; Object.DestroyImmediate(camTarget); }
            if (cam != null) Object.DestroyImmediate(cam.gameObject);
            if (ground != null) Object.DestroyImmediate(ground);
            foreach (UnitSelectionController s in Object.FindObjectsByType<UnitSelectionController>(FindObjectsInactive.Include)) Object.DestroyImmediate(s.gameObject);
        }

        // ------------------------------------------------------------ helpers

        private void GrantFor(UnitDefinition d, int n)
        {
            foreach (UnitCost c in d.costs) Grant(c.resource, c.amount * n);
        }

        private BaseUnitProduction ProduceNow(BaseController b, UnitDefinition d, int n)
        {
            GrantFor(d, n);
            Queue(b, d, n);
            BaseUnitProduction line = UnitProductionRules.GetQueue(b);
            Produce(line);
            return line;
        }

        private static void Kill(GroundUnit u) => u.Health.TakeDamage(1e6f, null);

        private static IEnumerable<GroundUnit> Of(UnitDefinition d) => UnitRegistry.All.Where(u => u != null && u.Definition == d);

        private UnitSelectionController NewSelection()
        {
            var go = new GameObject("Test Unit Selection");
            created.Add(go);
            return go.AddComponent<UnitSelectionController>();
        }

        /// <summary>A top-down camera over <paramref name="centre"/> rendering into a 1280x720 target, plus a ground collider.</summary>
        private Camera TopDown(Vector3 centre, float height = 30f)
        {
            if (ground == null)
            {
                ground = GameObject.CreatePrimitive(PrimitiveType.Plane);
                ground.name = "Test Ground";
                ground.transform.position = new Vector3(centre.x, 0f, centre.z);
                ground.transform.localScale = Vector3.one * 50f;
                ground.GetComponent<Renderer>().enabled = false;
            }

            cam = new GameObject("Test RTS Camera").AddComponent<Camera>();
            camTarget = new RenderTexture(1280, 720, 16);
            cam.targetTexture = camTarget;
            cam.transform.SetPositionAndRotation(centre + Vector3.up * height, Quaternion.Euler(90f, 0f, 0f));
            cam.fieldOfView = 50f;
            Physics.SyncTransforms();
            return cam;
        }

        private static Vector2 Screen(Camera c, Vector3 world) { Vector3 p = c.WorldToScreenPoint(world); return new Vector2(p.x, p.y); }

        private static void Click(UnitSelectionController s, Camera c, Vector2 at, bool overUI = false, bool additive = false)
        {
            s.ProcessPointer(c, new UnitSelectionController.PointerSample { position = at, left = true, overUI = overUI, additive = additive });
            s.ProcessPointer(c, new UnitSelectionController.PointerSample { position = at, left = false, overUI = overUI, additive = additive });
        }

        private static void RightClick(UnitSelectionController s, Camera c, Vector2 at, bool overUI = false)
        {
            s.ProcessPointer(c, new UnitSelectionController.PointerSample { position = at, right = true, overUI = overUI });
            s.ProcessPointer(c, new UnitSelectionController.PointerSample { position = at, right = false, overUI = overUI });
        }

        private static void Drag(UnitSelectionController s, Camera c, Vector2 from, Vector2 to, bool overUI = false, bool additive = false)
        {
            s.ProcessPointer(c, new UnitSelectionController.PointerSample { position = from, left = true, overUI = overUI, additive = additive });
            s.ProcessPointer(c, new UnitSelectionController.PointerSample { position = Vector2.Lerp(from, to, 0.5f), left = true, overUI = overUI, additive = additive });
            s.ProcessPointer(c, new UnitSelectionController.PointerSample { position = to, left = true, overUI = overUI, additive = additive });
            s.ProcessPointer(c, new UnitSelectionController.PointerSample { position = to, left = false, overUI = overUI, additive = additive });
        }

        private GroundUnit SpawnEnemy(Vector3 at)
        {
            GameObject go = Object.Instantiate(def.prefab, at, Quaternion.identity);
            created.Add(go);
            GroundUnit u = go.GetComponent<GroundUnit>();
            u.Initialize(def, "ENEMY_1");
            u.Weapon.enabled = false;
            return u;
        }

        // ------------------------------------------------------------ approved eligibility (user, 2026-12-03)

        /// <summary>Every real base type x every Row 3 troop with the project's eligibility table (no override): the four light
        /// tanks everywhere except the Heli bases, the Breda 501 at Tank Bases only. An ineligible request charges nothing
        /// and creates no order; an eligible one is charged exactly once and queued.</summary>
        [Test]
        public void Eligibility_AllNineBaseTypes_AllFiveTroops_IneligibleChargesNothingAndQueuesNothing()
        {
            string[] types = { "Tank", "Air", "Naval", "Rail", "Air Naval", "Air Rail", "Heli", "Heli Naval", "Heli Rail" };
            var lightAllowed = new HashSet<string> { "Tank", "Air", "Naval", "Rail", "Air Naval", "Air Rail" };
            UnitEligibilityTable.Override = null;
            foreach (UnitDefinition d in new[] { def, bt7, t70, tetrarch, breda })
            foreach (string type in types)
            {
                BaseController b = NewBase(type);
                GrantFor(d, 1);
                bool expected = d == breda ? type == "Tank" : lightAllowed.Contains(type);
                var before = d.costs.ToDictionary(c => c.resource, c => Bal(c.resource));
                UnitProductionResult r = UnitProductionRules.TryStartOnLine(b, d);
                string at = $"{d.displayName} at a {type} Base";
                if (expected)
                {
                    Assert.AreEqual(UnitProductionResult.Started, r, at);
                    foreach (UnitCost c in d.costs) Assert.AreEqual(before[c.resource] - c.amount, Bal(c.resource), at + " " + c.resource);
                    Assert.AreEqual(1, UnitProductionRules.GetQueue(b).Count, at);
                    UnitProductionRules.GetQueue(b).CancelAll();
                }
                else
                {
                    Assert.AreEqual(UnitProductionResult.BaseTypeNotAllowed, r, at);
                    Assert.AreEqual(UnitProductionResult.BaseTypeNotAllowed, UnitProductionRules.Evaluate(b, d, resources).status, at);
                    foreach (UnitCost c in d.costs) Assert.AreEqual(before[c.resource], Bal(c.resource), at + ": nothing charged (" + c.resource + ")");
                    BaseUnitProduction line = UnitProductionRules.GetQueue(b);
                    Assert.IsTrue(line == null || line.Count == 0, at + ": no queue order");
                }
            }

            // Air Heli: listed as excluded. No Air Heli base exists in the game, so it is checked in the table itself.
            foreach (UnitDefinition d in new[] { def, bt7, t70, tetrarch, breda })
                CollectionAssert.DoesNotContain(UnitEligibilityTable.Current.Find(d).eligibleBaseTypes, TroopBaseType.AirHeli, d.displayName);
        }

        // ------------------------------------------------------------ 1-3: Breda groups of 27

        [Test]
        public void Group1_TwoBredasProducedSeparately_OneGroupOf2_ThenFillTo27_28thStartsGroup2()
        {
            BaseController b = NewBase("Tank");
            ProduceNow(b, breda, 1);
            Run(5f);
            ProduceNow(b, breda, 1); // a separate order, produced later
            Assert.AreEqual(1, TroopGroups.Groups.Count, "two Bredas: ONE group");
            TroopGroups.Group g1 = TroopGroups.Groups[0];
            Assert.AreEqual(1, g1.Number);
            Assert.AreEqual(2, g1.Count, "2 / 27");
            Assert.AreSame(breda, g1.Kind, "a dedicated Breda group");
            Assert.AreEqual(27, g1.Size);
            Assert.AreEqual(1, TroopGroups.GroupsInUse, "an incomplete group takes ONE Group Limit slot");
            foreach (GroundUnit u in Of(breda)) Assert.AreSame(g1, TroopGroups.GroupOf(u), "same group identity");

            // 2. The next 25 fill that same group.
            ProduceNow(b, breda, 25);
            Assert.AreEqual(1, TroopGroups.Groups.Count);
            Assert.AreEqual(27, g1.Count, "27 / 27");
            Assert.AreEqual(1, TroopGroups.GroupsInUse, "a full group is still ONE slot");

            // 3. The 28th starts Group 2.
            ProduceNow(b, breda, 1);
            Assert.AreEqual(2, TroopGroups.Groups.Count);
            Assert.AreEqual(27, g1.Count);
            Assert.AreEqual(2, TroopGroups.Groups[1].Number);
            Assert.AreEqual(1, TroopGroups.Groups[1].Count, "Group 2: 1 / 27");
            Assert.AreSame(breda, TroopGroups.Groups[1].Kind);
        }

        // ------------------------------------------------------------ 4-5: mixed groups of 5

        [Test]
        public void Group4_DifferentLightTanks_FillOneMixedGroupOf5_SixthStartsANewGroup_BredaNeverMixed()
        {
            BaseController b = NewBase("Tank");
            ProduceNow(b, def, 2);
            Assert.AreEqual(1, TroopGroups.Groups.Count);
            ProduceNow(b, bt7, 2);
            Assert.AreEqual(1, TroopGroups.Groups.Count, "the BT-7s join the 35(t) group");
            ProduceNow(b, t70, 1);
            TroopGroups.Group mixed = TroopGroups.Groups.Single();
            Assert.IsNull(mixed.Kind, "a mixed group");
            Assert.AreEqual(5, mixed.Count, "5 / 5");
            CollectionAssert.AreEquivalent(new[] { def, def, bt7, bt7, t70 }, mixed.Members.Select(m => m.Definition).ToArray());

            // 5. A complete mixed group does not accept a sixth troop.
            ProduceNow(b, tetrarch, 1);
            Assert.AreEqual(2, TroopGroups.Groups.Count);
            Assert.AreEqual(5, mixed.Count, "the full group stays 5 / 5");
            Assert.AreEqual(1, TroopGroups.GroupOf(Of(tetrarch).Single()).Count, "the Tetrarch starts group 2");

            // A Breda never joins a mixed group with room.
            ProduceNow(b, breda, 1);
            Assert.AreEqual(3, TroopGroups.Groups.Count);
            Assert.AreSame(breda, TroopGroups.GroupOf(Of(breda).Single()).Kind);
            Assert.AreEqual(1, TroopGroups.GroupOf(Of(tetrarch).Single()).Count, "the mixed group with room did not take the Breda");
        }

        // ------------------------------------------------------------ 6-8: Group Limit

        [Test]
        public void Group6to8_IncompleteGroupsCountOnce_NineGroupsBlockATenth_FreedPlaceResumesProduction()
        {
            // 6. An incomplete group consumes exactly one slot.
            BaseController b = NewBase("Tank");
            ProduceNow(b, breda, 2);
            Assert.AreEqual(1, TroopGroups.GroupsInUse);
            Assert.AreEqual(25 + 8 * 27, TroopGroups.AvailableFor(breda), "25 places left in the group + 8 whole groups");

            // 7. Nine groups prevent creation of a tenth (one Breda group + 8 mixed groups = 9).
            object[] tokens = Enumerable.Range(0, 40).Select(_ => new object()).ToArray();
            for (int i = 0; i < 40; i++) Assert.IsTrue(TroopGroups.TryReserve(tokens[i], def), "mixed place " + (i + 1));
            Assert.AreEqual(9, TroopGroups.GroupsInUse);
            Assert.IsFalse(TroopGroups.TryReserve(new object(), tetrarch), "a 41st light tank needs a 10th group");
            Assert.AreEqual(25, TroopGroups.AvailableFor(breda), "Bredas still fit their incomplete group");
            foreach (object t in tokens) TroopGroups.ReleaseReservation(t);

            // 8. With the limit reached, production waits (queued, paid) and resumes when a place frees.
            TroopGroups.GroupLimitOverride = 2;
            ProduceNow(b, def, 5);  // group 2: 5 / 5 -> 2 groups in use
            Assert.AreEqual(2, TroopGroups.Groups.Count);
            GrantFor(bt7, 1);
            Queue(b, bt7, 1);
            BaseUnitProduction line = UnitProductionRules.GetQueue(b);
            Produce(line);
            Assert.AreEqual(BaseUnitProduction.ProductionState.WaitingForCapacity, line.State, "a 6th light tank would need a 3rd group");
            Assert.AreEqual(1, line.Count, "kept in the queue");
            Assert.AreEqual(2, TroopGroups.Groups.Count, "never exceeds the Group Limit");
            GroundUnit lost = Of(def).First();
            TroopGroups.Group mixed = TroopGroups.GroupOf(lost);
            Kill(lost);
            Assert.AreEqual(1, Produce(line), "resumes on its own when the mixed group has room again");
            Assert.AreSame(mixed, TroopGroups.GroupOf(Of(bt7).Single()), "the BT-7 joins the group that had room");
            Assert.AreEqual(5, mixed.Count);
            Assert.AreEqual(2, TroopGroups.Groups.Count);
        }

        // ------------------------------------------------------------ formation spawning

        [Test]
        public void Spawn_GroupMembersAssembleSideBySide_NoOverlap()
        {
            BaseController b = NewBase("Tank");
            // Interleaved production: Breda, light tank, Breda, light tank, Breda.
            foreach (UnitDefinition d in new[] { breda, def, breda, def, breda }) ProduceNow(b, d, 1);
            Run(30f);
            GroundUnit[] bredas = Of(breda).OrderBy(u => u.Serial).ToArray();
            GroundUnit[] tanks = Of(def).OrderBy(u => u.Serial).ToArray();
            Assert.AreEqual(3, bredas.Length); Assert.AreEqual(2, tanks.Length);
            float bredaSpread = MaxDistance(bredas), crossGap = MinDistance(bredas, tanks);
            float pitch = BaseFormation.For(b, false).Spacing.columnPitch;
            Assert.LessOrEqual(bredaSpread, 2.6f * pitch, $"the Bredas stand together (spread {bredaSpread:0.00}, pitch {pitch:0.00})");
            Assert.LessOrEqual(MaxDistance(tanks), 1.6f * pitch, "the two light tanks stand together");
            var all = UnitRegistry.All.Select(u => u.transform.position).ToList();
            Assert.IsTrue(NoneCloser(all, def.footprintRadius * 1.5f, out string detail), "no overlapping models: " + detail);
            Assert.Greater(crossGap, 0.5f * pitch);
        }

        private static float MaxDistance(IReadOnlyList<GroundUnit> u)
        {
            float m = 0f;
            for (int i = 0; i < u.Count; i++) for (int j = i + 1; j < u.Count; j++) m = Mathf.Max(m, Flat(u[i].transform.position - u[j].transform.position));
            return m;
        }

        private static float MinDistance(IReadOnlyList<GroundUnit> a, IReadOnlyList<GroundUnit> b)
        {
            float m = float.MaxValue;
            foreach (GroundUnit x in a) foreach (GroundUnit y in b) m = Mathf.Min(m, Flat(x.transform.position - y.transform.position));
            return m;
        }

        private static float Flat(Vector3 d) { d.y = 0f; return d.magnitude; }

        // ------------------------------------------------------------ 9-10: select and move a group

        [Test]
        public void Group9_ClickSelectsTheWholeGroup_OneIndicatorPerGroup_NoRingPerVehicle()
        {
            BaseController b = NewBase("Tank");
            ProduceNow(b, breda, 3);
            ProduceNow(b, def, 2);
            Run(30f);
            TroopGroups.Group bredaGroup = TroopGroups.GroupOf(Of(breda).First());
            UnitSelectionController s = NewSelection();
            Camera c = TopDown(Of(breda).First().transform.position);
            GroundUnit first = Of(breda).First();

            Click(s, c, Screen(c, first.transform.position));
            Assert.AreEqual(3, s.Selected.Count, "a single click selects the troop's whole group");
            CollectionAssert.AreEquivalent(bredaGroup.Members, s.Selected);
            CollectionAssert.AreEqual(new[] { bredaGroup }, s.SelectedGroups, "one logical selection: the group");
            Assert.IsTrue(s.Selected.All(u => u.IsSelected), "every member is selected");
            Assert.IsTrue(s.Selected.All(u => u.SelectionRing == null || !u.SelectionRing.gameObject.activeSelf), "no ring per vehicle");
            Assert.IsNotNull(s.Indicator, "the group indicator exists");
            s.Indicator.Rebuild(c);
            GroupSelectionIndicator.Entry entry = s.Indicator.Visible.Single();
            Assert.AreSame(bredaGroup, entry.group);
            Assert.AreEqual("BREDA 501\n3 BREDA 501", entry.label, "one label: the troop's short name, then its vehicle count (2026-12-10 format)");
            Assert.GreaterOrEqual(entry.outline.Count, 3, "an outline polygon");
            foreach (GroundUnit m in bredaGroup.Members)
                Assert.IsTrue(Inside(entry.outline, m.transform.position), m.name + " lies inside its group's outline");
            Click(s, c, Screen(c, first.transform.position));
            Assert.AreEqual(3, s.Selected.Count, "clicking again keeps the same group selected");

            s.SelectGroup(TroopGroups.GroupOf(Of(def).First()));
            CollectionAssert.AreEquivalent(Of(def).ToArray(), s.Selected, "SelectGroup selects the light-tank group");
            s.SelectGroup(bredaGroup, additive: true);
            Assert.AreEqual(5, s.Selected.Count, "Shift adds a group");
            s.Indicator.Rebuild(c);
            Assert.AreEqual(2, s.Indicator.VisibleCount, "one indicator per selected group");
            s.ClearSelection();
            s.Indicator.Rebuild(c);
            Assert.AreEqual(0, s.Indicator.VisibleCount, "nothing drawn without a selection");
        }

        /// <summary>True when <paramref name="p"/> lies inside the convex polygon (XZ, either winding).</summary>
        private static bool Inside(IReadOnlyList<Vector3> poly, Vector3 p)
        {
            int sign = 0;
            for (int i = 0; i < poly.Count; i++)
            {
                Vector3 a = poly[i], b = poly[(i + 1) % poly.Count];
                float cross = (b.x - a.x) * (p.z - a.z) - (b.z - a.z) * (p.x - a.x);
                int s = cross > 0f ? 1 : cross < 0f ? -1 : 0;
                if (s == 0) continue;
                if (sign == 0) sign = s;
                else if (s != sign) return false;
            }

            return true;
        }

        [Test]
        public void Group10_MoveCommand_MovesAllGroupMembersTogether_InFormation_AtSlowestSpeed()
        {
            BaseController b = NewBase("Tank");
            ProduceNow(b, def, 2);   // 35(t): speed 1.0
            ProduceNow(b, bt7, 2);   // BT-7: speed 1.5
            ProduceNow(b, tetrarch, 1); // 1.6
            Run(30f);
            TroopGroups.Group g = TroopGroups.Groups.Single();
            Assert.AreEqual(5, g.Count);
            UnitSelectionController s = NewSelection();
            s.SelectGroup(g);
            Vector3 destination = b.transform.position + new Vector3(0f, 0f, -25f);
            Assert.IsTrue(s.CommandMove(destination));

            float slowest = g.Members.Min(m => m.Mover.Speed);
            Assert.AreEqual(def.SpeedUnity, slowest, 1e-5f);
            GroupMovement.Formation f = GroupMovement.FormationOf(g.Members[0]);
            Assert.IsNotNull(f, "the group marches as one formation");
            Assert.IsTrue(g.Members.All(m => GroupMovement.FormationOf(m) == f), "every member in the same formation");
            Assert.AreEqual(slowest * GroupMovement.CruiseFactor, f.CruiseSpeed, 1e-5f, "the formation cruises below its slowest member");
            Vector3 leaderStart = f.Leader;
            Run(10f);
            Assert.Greater(Flat(f.Leader - leaderStart), 0.5f, "the leader set off along the shared route");
            foreach (GroundUnit m in g.Members)
                Assert.LessOrEqual(m.Mover.EffectiveSpeed, m.Mover.Speed + 1e-5f, m.name + " never exceeds its own speed");

            var destinations = f.Finals.ToList();
            float pitch = GroupFormation.PitchFor(g.Members);
            Assert.IsTrue(NoneCloser(destinations, pitch * 0.9f, out string detail), "no two troops share a destination: " + detail);
            Assert.IsTrue(g.HasAnchor);
            Assert.Less(Flat(g.AnchorPosition - destination), 0.01f, "the group's anchor is where it was sent");

            Run(60f);
            foreach (GroundUnit m in g.Members)
            {
                Assert.IsFalse(m.Mover.IsMoving, m.name + " arrived");
                Assert.Less(Flat(m.transform.position - destination), 2.5f * pitch, m.name + " stands in the group's block at the destination");
            }

            Assert.LessOrEqual(MaxDistance(g.Members), 3.2f * pitch, "the group stayed together");
            Assert.IsTrue(NoneCloser(g.Members.Select(m => m.transform.position).ToList(), pitch * 0.85f, out detail), detail);
        }

        [Test]
        public void Group_LaterTroopJoinsItsGroupWhereItWasSent()
        {
            BaseController b = NewBase("Tank");
            ProduceNow(b, breda, 2);
            Run(30f);
            TroopGroups.Group g = TroopGroups.Groups.Single();
            UnitSelectionController s = NewSelection();
            s.SelectGroup(g);
            Vector3 destination = b.transform.position + new Vector3(10f, 0f, -9f); // within the assembly radius (15)
            Assert.IsTrue(s.CommandMove(destination));
            Run(60f);

            ProduceNow(b, breda, 1);
            GroundUnit third = Of(breda).OrderBy(u => u.Serial).Last();
            Assert.AreSame(g, TroopGroups.GroupOf(third), "joins the incomplete group");
            Assert.AreEqual(3, g.Count);
            Run(90f);
            Assert.AreEqual(UnitState.Ready, third.State);
            Assert.Less(Flat(third.transform.position - destination), 3f * GroupFormation.PitchFor(g.Members), "drove out to its group");
            Assert.IsTrue(NoneCloser(g.Members.Select(m => m.transform.position).ToList(), GroupFormation.PitchFor(g.Members) * 0.85f, out string detail), detail);
        }

        // ------------------------------------------------------------ RTS controls (real input path)

        [Test]
        public void Rts_DragBox_SelectsMultipleTypes_ExcludesEnemies_DrawsTheRectangle()
        {
            BaseController b = NewBase("Tank");
            ProduceNow(b, def, 2);
            ProduceNow(b, breda, 2);
            Run(30f);
            GroundUnit[] mine = UnitRegistry.All.ToArray();
            Vector3 centre = mine.Aggregate(Vector3.zero, (acc, u) => acc + u.transform.position) / mine.Length;
            GroundUnit enemy = SpawnEnemy(centre + new Vector3(0.4f, 0f, 0.4f));
            UnitSelectionController s = NewSelection();
            Camera c = TopDown(centre);

            Vector2 min = new Vector2(float.MaxValue, float.MaxValue), max = new Vector2(float.MinValue, float.MinValue);
            foreach (GroundUnit u in mine) { Vector2 p = Screen(c, u.transform.position); min = Vector2.Min(min, p); max = Vector2.Max(max, p); }
            min -= Vector2.one * 20f; max += Vector2.one * 20f;
            Assert.IsTrue(new Rect(min, max - min).Contains(Screen(c, enemy.transform.position)), "the enemy is inside the rectangle too");

            s.ProcessPointer(c, new UnitSelectionController.PointerSample { position = min, left = true });
            s.ProcessPointer(c, new UnitSelectionController.PointerSample { position = max, left = true });
            Assert.IsTrue(s.IsBoxSelecting, "a left drag draws the selection rectangle");
            Assert.IsNotNull(s.SelectionBoxVisual);
            Assert.IsTrue(s.SelectionBoxVisual.gameObject.activeInHierarchy, "rectangle visible while dragging");
            Assert.AreEqual(max.x - min.x, s.SelectionBox.width, 0.01f);
            Assert.AreEqual(s.SelectionBox.size, s.SelectionBoxVisual.sizeDelta * s.SelectionBoxVisual.GetComponentInParent<Canvas>().scaleFactor);
            s.ProcessPointer(c, new UnitSelectionController.PointerSample { position = max, left = false });

            Assert.IsFalse(s.IsBoxSelecting);
            Assert.IsFalse(s.SelectionBoxVisual.gameObject.activeInHierarchy, "rectangle hidden after release");
            CollectionAssert.AreEquivalent(mine, s.Selected, "every friendly troop in the rectangle, both types");
            CollectionAssert.DoesNotContain(s.Selected, enemy, "enemy troops are never selected");
            Assert.IsTrue(s.Selected.Any(u => u.Definition == def) && s.Selected.Any(u => u.Definition == breda));

            // A small rectangle around one unit selects its whole group (groups are the unit of command); an empty
            // rectangle clears the selection.
            Vector2 one = Screen(c, mine[0].transform.position);
            Drag(s, c, one - Vector2.one * 8f, one + Vector2.one * 8f);
            CollectionAssert.AreEquivalent(TroopGroups.GroupOf(mine[0]).Members, s.Selected);
            Drag(s, c, new Vector2(5f, 5f), new Vector2(15f, 15f));
            Assert.AreEqual(0, s.Selected.Count);
        }

        [Test]
        public void Rts_UiPressesIgnored_SmallMovesAreClicks_RightClickMovesEverySelectedTroop()
        {
            BaseController b = NewBase("Tank");
            ProduceNow(b, def, 1);
            ProduceNow(b, bt7, 1);
            ProduceNow(b, breda, 2);
            Run(30f);
            GroundUnit[] mine = UnitRegistry.All.ToArray();
            Vector3 centre = mine.Aggregate(Vector3.zero, (acc, u) => acc + u.transform.position) / mine.Length;
            UnitSelectionController s = NewSelection();
            Camera c = TopDown(centre);

            // UI: a click or a drag that starts over UI never selects; a right click over UI never orders.
            Click(s, c, Screen(c, mine[0].transform.position), overUI: true);
            Assert.AreEqual(0, s.Selected.Count, "click over UI ignored");
            Drag(s, c, new Vector2(1f, 1f), new Vector2(1279f, 719f), overUI: true);
            Assert.AreEqual(0, s.Selected.Count, "drag starting over UI ignored");
            Assert.IsFalse(s.IsBoxSelecting);

            // A press that moves less than the threshold is a click, not a box.
            Vector2 p0 = Screen(c, mine[0].transform.position);
            s.ProcessPointer(c, new UnitSelectionController.PointerSample { position = p0, left = true });
            s.ProcessPointer(c, new UnitSelectionController.PointerSample { position = p0 + new Vector2(2f, 1f), left = true });
            Assert.IsFalse(s.IsBoxSelecting, "below the 4 px threshold");
            s.ProcessPointer(c, new UnitSelectionController.PointerSample { position = p0 + new Vector2(2f, 1f), left = false });
            CollectionAssert.AreEquivalent(TroopGroups.GroupOf(mine[0]).Members, s.Selected, "a click selects the troop's group");

            // Select all, then right click the ground: every selected troop gets an order, in group formations.
            Drag(s, c, new Vector2(1f, 1f), new Vector2(1279f, 719f));
            Assert.AreEqual(mine.Length, s.Selected.Count);
            int orders = 0;
            s.OrderIssued += (u, p) => orders++;
            Vector3 target = centre + new Vector3(6f, 0f, -6f);
            RightClick(s, c, Screen(c, target), overUI: true);
            Assert.AreEqual(0, orders, "a right click over UI never orders");
            RightClick(s, c, Screen(c, target));
            Assert.AreEqual(mine.Length, orders, "every selected troop received the move order");
            Assert.IsTrue(mine.All(u => GroupMovement.FormationOf(u) != null), "every troop marches in its group's formation");
            Assert.AreEqual(2, mine.Select(GroupMovement.FormationOf).Distinct().Count(), "one formation per group (mixed + Breda)");
            List<Vector3> destinations = mine.Select(u => { GroupMovement.Formation f = GroupMovement.FormationOf(u); return f.Finals[f.IndexOf(u)]; }).ToList();
            float pitch = GroupFormation.PitchFor(mine);
            // Destinations of two groups (different hulls): within a block the slots are its own lateral spacing apart,
            // so the bound is the narrower group's spacing (2026-12-10 compact, hull-based spacing).
            float minPitch = mine.GroupBy(TroopGroups.GroupOf).Min(gr => GroupFormation.PitchFor(gr.ToList()));
            Assert.IsTrue(NoneCloser(destinations, minPitch * 0.9f, out string detail), "no stacking: " + detail);
            Assert.Less(Flat(destinations.Aggregate(Vector3.zero, (a, d) => a + d) / destinations.Count - target), 2f * pitch, "around the clicked point");

            // Two groups (mixed + Breda) form two blocks: members of one group are closer to each other than to the other block's centre.
            Vector3 FinalOf(GroundUnit u) { GroupMovement.Formation f = GroupMovement.FormationOf(u); return f.Finals[f.IndexOf(u)]; }
            Vector3 mixedCentre = Avg(mine.Where(u => !TroopGroups.HasOwnGroups(u.Definition)).Select(FinalOf));
            Vector3 bredaCentre = Avg(mine.Where(u => u.Definition == breda).Select(FinalOf));
            Assert.Greater(Flat(mixedCentre - bredaCentre), pitch, "one block per group");
            Assert.AreEqual(mine.Length, s.Selected.Count, "the selection stays after the order");
        }

        private static Vector3 Avg(IEnumerable<Vector3> v) { Vector3 s = Vector3.zero; int n = 0; foreach (Vector3 x in v) { s += x; n++; } return s / Mathf.Max(1, n); }

        [Test]
        public void Rts_ClickSelectsOnlyFriendlyUnits_ClickOnGroundClears()
        {
            BaseController b = NewBase("Tank");
            ProduceNow(b, def, 1);
            Run(30f);
            GroundUnit mine = UnitRegistry.All.Single();
            GroundUnit enemy = SpawnEnemy(mine.transform.position + new Vector3(3f, 0f, 0f));
            UnitSelectionController s = NewSelection();
            Camera c = TopDown(mine.transform.position);
            Click(s, c, Screen(c, enemy.transform.position));
            Assert.AreEqual(0, s.Selected.Count, "an enemy is never selected");
            Click(s, c, Screen(c, mine.transform.position));
            CollectionAssert.AreEqual(new[] { mine }, s.Selected);
            Click(s, c, Screen(c, mine.transform.position + new Vector3(-6f, 0f, 4f)));
            Assert.AreEqual(0, s.Selected.Count, "a click on the ground clears the selection");
        }

        // ------------------------------------------------------------ troop Half-Time Builds

        [Test]
        public void HalfTime_50sAnd10sRemaining_ActualTimerHalved_PricedFromTable_OrderBehindUntouched()
        {
            BaseController b = NewBase("Tank");
            GrantFor(def, 2);
            Grant(ResourceType.Gold, 10);
            Queue(b, def, 2);
            BaseUnitProduction line = UnitProductionRules.GetQueue(b);
            line.Tick(5.0);
            Assert.AreEqual(50.0, line.CurrentRemainingSeconds, 1e-6, "50 s remaining");
            long gold = Bal(ResourceType.Gold);
            Assert.AreEqual(HalfTimeBuildResult.Accelerated, HalfTimeBuilds.TryAccelerateTroop(b, resources));
            Assert.AreEqual(gold - HalfTimeBuildRules.GoldCost(50.0), Bal(ResourceType.Gold));
            Assert.AreEqual(2, HalfTimeBuildRules.GoldCost(50.0), "under 10 minutes: 2 Gold");
            Assert.AreEqual(25.0, line.CurrentRemainingSeconds, 1e-6, "50 s -> 25 s");
            Assert.AreEqual(55.0, line.Queue[1].RemainingSeconds, 1e-6, "the queued order behind keeps its full time");
            Assert.AreEqual(0, line.Tick(24.9), "the ACTUAL timer: not finished at 24.9 s");
            Assert.AreEqual(1, line.Tick(0.2), "finished at 25 s");
            Assert.AreEqual(54.9, line.CurrentRemainingSeconds, 1e-6, "the 0.1 s left over from that tick went to the next troop");

            // 10 s remaining on the next order.
            line.Tick(line.CurrentRemainingSeconds - 10.0);
            Assert.AreEqual(10.0, line.CurrentRemainingSeconds, 1e-6);
            gold = Bal(ResourceType.Gold);
            Assert.AreEqual(HalfTimeBuildResult.Accelerated, HalfTimeBuilds.TryAccelerateTroop(b, resources));
            Assert.AreEqual(gold - 2, Bal(ResourceType.Gold));
            Assert.AreEqual(5.0, line.CurrentRemainingSeconds, 1e-6, "10 s -> 5 s");
            Assert.AreEqual(0, line.Tick(4.9), "the actual timer: 4.9 s is not enough");
            line.Tick(line.CurrentRemainingSeconds);
            Assert.AreEqual(0.0, line.CurrentRemainingSeconds, 1e-9, "built when the halved timer runs out");
            Assert.AreEqual(BaseUnitProduction.ProductionState.WaitingForGate, line.State, "the first troop still stands on the gate (no unit movement ran)");
            Run(10f);
            Assert.AreEqual(1, line.Tick(0.0), "deploys once the gate is clear");
        }

        [Test]
        public void HalfTime_PriceTable_UnderAndOver10Minutes()
        {
            BaseController b = NewBase("Tank");
            UnitDefinition nine = TestTroop("Nine Minute Troop", 1000, 540f);
            UnitDefinition eleven = TestTroop("Eleven Minute Troop", 1000, 660f);
            AllowAtTank(nine, eleven);
            Grant(ResourceType.Iron, 10000);
            Grant(ResourceType.Gold, 20);
            Queue(b, nine, 1);
            Queue(b, eleven, 1);
            BaseUnitProduction line = UnitProductionRules.GetQueue(b);
            line.Tick(0.0);
            HalfTimeBuildQuote q = HalfTimeBuilds.EvaluateTroop(b, resources);
            Assert.AreEqual(540.0, q.remainingSeconds, 1e-6);
            Assert.AreEqual(2, q.goldCost, "less than 10 minutes remaining: the table's 2 Gold");
            Assert.AreEqual(270.0, q.newRemainingSeconds, 1e-6);
            Assert.AreEqual(HalfTimeBuildResult.Accelerated, HalfTimeBuilds.TryAccelerateTroop(b, resources));
            Assert.AreEqual(270.0, line.CurrentRemainingSeconds, 1e-6);
            line.Tick(270.0);
            line.Tick(0.0);
            Assert.AreEqual(660.0, line.CurrentRemainingSeconds, 1e-6, "the 11-minute troop is next");
            Assert.AreEqual(4, HalfTimeBuilds.EvaluateTroop(b, resources).goldCost, "over 10 minutes: 4 Gold (same table as buildings)");
        }

        [Test]
        public void HalfTime_InsufficientGold_WaitingForCapacity_NotStarted_ChargeNothing()
        {
            BaseController b = NewBase("Tank");
            GrantFor(def, 2);
            Queue(b, def, 2);
            BaseUnitProduction line = UnitProductionRules.GetQueue(b);
            line.Tick(5.0);
            Assert.IsTrue(resources.TrySpend(ResourceType.Gold, Bal(ResourceType.Gold), out _));
            Assert.AreEqual(HalfTimeBuildResult.InsufficientGold, HalfTimeBuilds.TryAccelerateTroop(b, resources));
            Assert.AreEqual(50.0, line.CurrentRemainingSeconds, 1e-6, "unchanged");
            Assert.AreEqual(0, Bal(ResourceType.Gold));

            // Waiting for group capacity: not started, Half Time unavailable, nothing charged.
            line.CancelAll();
            Grant(ResourceType.Gold, 10);
            TroopGroups.GroupLimitOverride = 1;
            ProduceNow(b, def, 5);
            Assert.AreEqual(1, TroopGroups.Groups.Count);
            GrantFor(bt7, 1);
            Queue(b, bt7, 1);
            line.Tick(1.0);
            Assert.AreEqual(BaseUnitProduction.ProductionState.WaitingForCapacity, line.State);
            Assert.IsFalse(line.CurrentInProduction, "has not started construction");
            long gold = Bal(ResourceType.Gold);
            Assert.AreEqual(HalfTimeBuildResult.NothingUnderConstruction, HalfTimeBuilds.EvaluateTroop(b, resources).status);
            Assert.AreEqual(HalfTimeBuildResult.NothingUnderConstruction, HalfTimeBuilds.TryAccelerateTroop(b, resources));
            Assert.AreEqual(gold, Bal(ResourceType.Gold));
            Assert.AreEqual(55.0, line.CurrentRemainingSeconds, 1e-6);
        }

        [Test]
        public void HalfTime_MixedQueue_OnlyTheTroopInProduction_EachTypeInTurn_BuildingHalfTimeUnchanged()
        {
            BaseController b = NewBase("Tank");
            GrantFor(def, 1); GrantFor(breda, 1); GrantFor(bt7, 1);
            Grant(ResourceType.Gold, 20);
            Queue(b, def, 1); Queue(b, breda, 1); Queue(b, bt7, 1);
            BaseUnitProduction line = UnitProductionRules.GetQueue(b);
            line.Tick(15.0);
            Assert.AreEqual(HalfTimeBuildResult.Accelerated, HalfTimeBuilds.TryAccelerateTroop(b, resources));
            Assert.AreEqual(20.0, line.CurrentRemainingSeconds, 1e-6, "35(t): 40 s -> 20 s");
            Assert.AreEqual(35.0, line.Queue[1].RemainingSeconds, 1e-6, "Breda untouched");
            Assert.AreEqual(55.0, line.Queue[2].RemainingSeconds, 1e-6, "BT-7 untouched");
            Assert.AreSame(def, line.Current.Definition);

            Assert.AreEqual(1, line.Tick(20.0));
            Assert.AreSame(breda, line.Current.Definition, "production order preserved");
            line.Tick(5.0);
            Assert.AreEqual(HalfTimeBuildResult.Accelerated, HalfTimeBuilds.TryAccelerateTroop(b, resources));
            Assert.AreEqual(15.0, line.CurrentRemainingSeconds, 1e-6, "Breda: 30 s -> 15 s");
            Assert.AreEqual(55.0, line.Queue[1].RemainingSeconds, 1e-6, "BT-7 still untouched");

            // Universal Half-Time (2026-12-03): with no Flak under construction, Box 9 serves the troop in production with
            // the same mechanism: it halves the Breda again and nothing else.
            Assert.AreEqual(HalfTimeBuildResult.NothingUnderConstruction, HalfTimeBuilds.EvaluateFlak(b, resources).status);
            Assert.AreEqual(ConstructionItemKind.Troop, HalfTimeBuilds.Evaluate(b, resources).kind);
            Assert.AreEqual(HalfTimeBuildResult.Accelerated, HalfTimeBuilds.TryAccelerate(b, resources));
            Assert.AreEqual(7.5, line.CurrentRemainingSeconds, 1e-6);
            Assert.AreEqual(55.0, line.Queue[1].RemainingSeconds, 1e-6, "BT-7 still untouched");
        }
    }
}
