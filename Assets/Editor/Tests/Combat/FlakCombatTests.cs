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
    /// Combat Phase 1 (2026-12-09), edit mode: Flak HP (official L1..L4 values, corrected 2026-12-09), independent damage and
    /// destruction, the base combat state for any Flak count, NPC enemy-base conversion on a generated map root, enemy-base
    /// concealment, and ground troops attacking Flaks with their EXISTING firepower vs base, reload and range.
    /// </summary>
    public class FlakCombatTests : UnitTestFixture
    {
        private const string PanzerIVPath = "Assets/Data/Units/WW2/Multipurpose Tanks/Panzer IV.asset";
        private const string TigerPath = "Assets/Data/Units/WW2/Heavy Tanks/Tiger I.asset";
        private const string SdKfzPath = "Assets/Data/Units/WW2/Anti-Rail/SdKfz 234-4 PaKwagen.asset";
        private const float Dt = 0.05f;

        private UnitDefinition panzer4;
        private BuildingDefinition flakDef;

        [SetUp]
        public void SetUpCombat()
        {
            panzer4 = AssetDatabase.LoadAssetAtPath<UnitDefinition>(PanzerIVPath);
            Assert.IsNotNull(panzer4, PanzerIVPath);
            flakDef = settings.BuildingCatalog.Get(BuildingType.Flak);
            UnitSelectionController.AutoInput = false;
            GroupMovement.Clear();
            EnemyBaseConcealment.DebugRevealAll = false;
        }

        [TearDown]
        public void TearDownCombat()
        {
            GroupMovement.Clear();
            UnitSelectionController.AutoInput = true;
            EnemyBaseConcealment.DebugRevealAll = false;
            foreach (BaseSpawner s in Object.FindObjectsByType<BaseSpawner>(FindObjectsInactive.Include))
                if (s.gameObject.name == "Test Map Spawner") Object.DestroyImmediate(s.gameObject);
        }

        // ------------------------------------------------------------------ helpers

        /// <summary>A NEUTRAL base under a test BaseSpawner as GeneratedBase_* (a generated map base), initialised.</summary>
        private BaseController MapBase(Vector3 position, out GameObject spawner)
        {
            spawner = new GameObject("Test Map Spawner");
            spawner.AddComponent<BaseSpawner>();
            created.Add(spawner);
            GameObject root = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(FoundationDir + "Tank Foundation.prefab"));
            root.name = "GeneratedBase_Tank_001";
            root.transform.SetParent(spawner.transform, false);
            root.transform.position = position;
            root.transform.localScale = Vector3.one * 6.5f;
            BaseController c = root.AddComponent<BaseController>();
            c.InitializeIdentity("BASE_TANK_001", "Tank Base");
            Assert.AreEqual(BaseConstruction.InitResult.Initialised, BaseConstruction.InitialiseBase(c, settings, null, out string e), e);
            Assert.AreEqual(BaseController.NeutralOwnerId, c.OwnerId);
            GroundNavigation.InvalidateObstacles();
            return c;
        }

        /// <summary>An NPC enemy base (converted through the production path).</summary>
        private BaseController NpcBase(Vector3 position)
        {
            BaseController c = MapBase(position, out _);
            Assert.AreEqual(NpcEnemyBases.PrepareResult.Converted, NpcEnemyBases.Prepare(c, out string e), e);
            return c;
        }

        private GroundUnit Spawn(UnitDefinition d, string owner, Vector3 position)
        {
            GameObject go = Object.Instantiate(d.prefab, position, Quaternion.identity);
            created.Add(go);
            GroundUnit u = go.GetComponent<GroundUnit>();
            u.Initialize(d, owner);
            return u;
        }

        /// <summary>A point <paramref name="distance"/> from <paramref name="flak"/>, straight out from the base centre.</summary>
        private static Vector3 Outside(BaseCombatState s, FlakHealth flak, float distance)
        {
            Vector3 dir = flak.transform.position - s.transform.position;
            dir.y = 0f;
            Vector3 p = flak.transform.position + dir.normalized * distance;
            p.y = 0f;
            return p;
        }

        private static void Run(float seconds)
        {
            for (float t = 0f; t < seconds; t += Dt) UnitSystemDriver.Tick(Dt);
        }

        private static void LeaveHp(FlakHealth f, float hp) => f.TakeDamage(f.CurrentHitPoints - hp, null);

        /// <summary>Distance out from <paramref name="flak"/> (away from the base centre) that stands 1 beyond the L1 Flak band.</summary>
        private static float BeyondL1Band(BaseCombatState s, FlakHealth flak)
        {
            Vector3 r = flak.transform.position - s.transform.position;
            r.y = 0f;
            return FlakLevelRanges.GetRangeUnity(1).Maximum + 1f - r.magnitude;
        }

        // ------------------------------------------------------------------ HP specification

        [Test]
        public void FlakHitPoints_OfficialValues_AllFourLevels()
        {
            Assert.AreEqual(4, FlakUpgradeRules.MaxLevel, "four Flak levels");
            Assert.IsTrue(FlakHitPoints.TryGetMaxHitPoints(1, out float l1));
            Assert.IsTrue(FlakHitPoints.TryGetMaxHitPoints(2, out float l2));
            Assert.IsTrue(FlakHitPoints.TryGetMaxHitPoints(3, out float l3));
            Assert.IsTrue(FlakHitPoints.TryGetMaxHitPoints(4, out float l4));
            Assert.AreEqual(5_400f, l1);
            Assert.AreEqual(6_750f, l2);
            Assert.AreEqual(8_100f, l3);
            Assert.AreEqual(9_450f, l4, "L4: the strongest level");
            for (int level = FlakUpgradeRules.MinLevel; level <= FlakUpgradeRules.MaxLevel; level++)
                Assert.IsTrue(FlakHitPoints.IsResolved(level), $"every valid level has HP (L{level})");
            Assert.IsFalse(FlakHitPoints.TryGetMaxHitPoints(0, out _));
            Assert.IsFalse(FlakHitPoints.TryGetMaxHitPoints(5, out _));
        }

        [Test]
        public void NpcBase_TwoL1Flaks_EachStartsAtFullHp_Independently_Total5M()
        {
            BaseCombatState s = BaseCombatState.For(NpcBase(Vector3.zero));
            Assert.AreEqual(2, s.TotalFlaks);
            foreach (FlakHealth f in s.Flaks)
            {
                Assert.AreEqual(1, f.Level);
                Assert.IsTrue(f.IsResolved);
                Assert.AreEqual(5_400f, f.MaxHitPoints);
                Assert.AreEqual(5_400f, f.CurrentHitPoints, "current HP starts at the maximum");
                Assert.IsTrue(f.CanBeAttacked);
            }

            Assert.AreNotSame(s.Flaks[0], s.Flaks[1], "each Flak has its own HP component");
            Assert.AreEqual(10_800f, s.RemainingFlakHitPoints, "combined Flak HP per NPC base");
        }

        [Test]
        public void Upgrade_NewFlaksTakeTheNewLevelsHp_FullyFilled()
        {
            BaseController b = NewBase("Tank"); // player-owned
            BaseFlakDefence d = BaseConstruction.GetDefence(b);
            BaseCombatState s = BaseCombatState.For(b);
            float[] expected = { 0f, 5_400f, 6_750f, 8_100f, 9_450f };
            for (int level = 2; level <= 4; level++)
            {
                s.Flaks[0].TakeDamage(1000f, null); // damaged before the upgrade: the new Flak still starts full
                Assert.IsTrue(d.ReplaceAllFlaks(flakDef, level, out int replaced, out string e), e);
                Assert.AreEqual(2, replaced);
                Assert.AreEqual(level, d.FlakLevel);
                Assert.AreEqual(2, s.TotalFlaks);
                foreach (FlakHealth f in s.Flaks)
                {
                    Assert.AreEqual(level, f.Level);
                    Assert.AreEqual(expected[level], f.MaxHitPoints, $"L{level} max HP");
                    Assert.AreEqual(expected[level], f.CurrentHitPoints, $"L{level}: the new Flak starts full");
                }
            }
        }

        [Test]
        public void L4Flak_TakesDamage_IsDestroyedExactlyAtZero_Independently()
        {
            BaseController b = MapBase(Vector3.zero, out _);
            Assert.IsTrue(EnemyBaseSetup.MakeEnemyBase(b, "ENEMY_PLAYER_4", new EnemyBaseFlakProfile(2, 4), out string e), e);
            BaseCombatState s = BaseCombatState.For(b);
            FlakHealth a = s.Flaks[0], other = s.Flaks[1];
            Assert.IsTrue(s.Flaks.All(f => f.Level == 4 && f.IsResolved && f.CanBeAttacked && f.MaxHitPoints == 9_450f && f.CurrentHitPoints == 9_450f));
            Assert.AreEqual(18_900f, s.RemainingFlakHitPoints);
            Assert.AreEqual(1000f, a.TakeDamage(1000f, null));
            Assert.AreEqual(8_450f, a.CurrentHitPoints);
            Assert.AreEqual(9_450f, other.CurrentHitPoints, "independent HP");
            LeaveHp(a, 1f);
            Assert.IsFalse(a.IsDestroyed);
            Assert.AreEqual(1f, a.TakeDamage(500f, null));
            Assert.IsTrue(a.IsDestroyed, "destroyed exactly at zero");
            Assert.IsFalse(a.CanBeAttacked);
            Assert.AreEqual(0f, a.TakeDamage(500f, null));
            Assert.IsTrue(s.IsDefended, "the other L4 Flak still defends");
            LeaveHp(other, 0f);
            Assert.IsTrue(s.IsEligibleForCapture);
        }

        [Test]
        public void L4Flak_IsTargetedAndDestroyedByTroopFire()
        {
            BaseController b = MapBase(Vector3.zero, out _);
            Assert.IsTrue(EnemyBaseSetup.MakeEnemyBase(b, "ENEMY_PLAYER_4", new EnemyBaseFlakProfile(2, 4), out string e), e);
            BaseCombatState s = BaseCombatState.For(b);
            FlakHealth near = s.Flaks[0];
            GroundUnit p4 = Spawn(panzer4, BaseController.PlayerOwnerId, Outside(s, near, 6f));
            var hits = new List<float>();
            p4.Weapon.FiredAtFlak += (w, f, applied) => { Assert.AreSame(near, f); hits.Add(applied); };
            Run(6f);
            Assert.AreSame(near, p4.Weapon.FlakTarget, "an L4 Flak is a valid target");
            Assert.Greater(hits.Count, 0);
            Assert.IsTrue(hits.All(h => h == 750f), "the troop's own firepower vs base");
            Assert.AreEqual(9_450f - 750f * hits.Count, near.CurrentHitPoints, 0.01f);
            LeaveHp(near, 1500f); // two more shots: real troop fire destroys it
            for (float t = 0f; t < 30f && !near.IsDestroyed; t += Dt) UnitSystemDriver.Tick(Dt);
            Assert.IsTrue(near.IsDestroyed, "destroyed by troop fire");
            Assert.AreEqual(9_450f, s.Flaks[1].CurrentHitPoints, "the other L4 Flak is untouched");
        }

        // ------------------------------------------------------------------ damage and destruction

        [Test]
        public void Damage_IsIndependentPerFlak_AndDestroysExactlyAtZero()
        {
            BaseCombatState s = BaseCombatState.For(NpcBase(Vector3.zero));
            FlakHealth a = s.Flaks[0], b = s.Flaks[1];
            int destroyedEvents = 0;
            a.Destroyed += (f, k) => destroyedEvents++;

            Assert.AreEqual(1000f, a.TakeDamage(1000f, null));
            Assert.AreEqual(4_400f, a.CurrentHitPoints);
            Assert.AreEqual(5_400f, b.CurrentHitPoints, "the other Flak is untouched");

            LeaveHp(a, 1f);
            Assert.AreEqual(1f, a.CurrentHitPoints);
            Assert.IsFalse(a.IsDestroyed, "1 HP left: not destroyed");
            Assert.IsTrue(a.CanBeAttacked);
            Assert.AreEqual(1f, a.TakeDamage(750f, null), "overkill removes only the remaining HP");
            Assert.AreEqual(0f, a.CurrentHitPoints);
            Assert.IsTrue(a.IsDestroyed, "destroyed exactly at zero");
            Assert.AreEqual(1, destroyedEvents);

            Assert.AreEqual(0f, a.TakeDamage(1000f, null), "a destroyed Flak takes no further damage");
            Assert.AreEqual(1, destroyedEvents, "destroyed once");
            Assert.IsFalse(a.CanBeAttacked, "and is no longer a target");
            Assert.IsFalse(b.IsDestroyed);
            Assert.AreEqual(5_400f, b.CurrentHitPoints, "the surviving Flak is unaffected");
            Assert.IsTrue(b.CanBeAttacked);
            Assert.IsNotNull(a.Instance, "destroyed, not demolished: the Flak stays in its slot");
            Assert.IsTrue(a.GetComponentsInChildren<Renderer>(true).All(CombatTint.HasOverride), "the wreck look is applied");
        }

        [Test]
        public void BaseState_DefendedUntilTheLastFlak_ThenEligibleForCapture()
        {
            BaseCombatState s = BaseCombatState.For(NpcBase(Vector3.zero));
            int undefended = 0;
            System.Action<BaseCombatState> onUndefended = x => { if (x == s) undefended++; };
            BaseCombatState.AnyBaseUndefended += onUndefended;
            try
            {
                Assert.AreEqual(2, s.TotalFlaks);
                Assert.AreEqual(2, s.ActiveFlaks);
                Assert.AreEqual(0, s.DestroyedFlaks);
                Assert.IsTrue(s.IsDefended);
                Assert.IsFalse(s.IsEligibleForCapture);

                LeaveHp(s.Flaks[0], 0f);
                Assert.AreEqual(1, s.DestroyedFlaks);
                Assert.AreEqual(1, s.ActiveFlaks);
                Assert.IsTrue(s.IsDefended, "one surviving Flak: still defended");
                Assert.IsFalse(s.IsEligibleForCapture);
                Assert.AreEqual(0, undefended);

                LeaveHp(s.Flaks[1], 0f);
                Assert.AreEqual(2, s.DestroyedFlaks);
                Assert.AreEqual(0, s.ActiveFlaks);
                Assert.AreEqual(2, s.TotalFlaks, "destroyed Flaks still belong to the base");
                Assert.IsFalse(s.IsDefended);
                Assert.IsTrue(s.IsEligibleForCapture, "eligible only after every Flak is destroyed");
                Assert.AreEqual(1, undefended);
                Assert.AreEqual(BaseController.NpcEnemyOwnerId, s.Controller.OwnerId, "no capture in this phase: the owner is unchanged");
            }
            finally
            {
                BaseCombatState.AnyBaseUndefended -= onUndefended;
            }
        }

        [TestCase(1)]
        [TestCase(3)]
        [TestCase(5)]
        [TestCase(28)]
        public void DifferentFlakCounts_UsePredefinedPositionsInOrder_AndNeedEveryFlakDestroyed(int count)
        {
            BaseController b = NpcBase(Vector3.zero);
            Assert.IsTrue(EnemyBaseSetup.ApplyFlakComplement(b, new EnemyBaseFlakProfile(count, 1), out string e), e);
            BaseFlakDefence d = BaseConstruction.GetDefence(b);
            BaseCombatState s = BaseCombatState.For(b);
            Assert.AreEqual(count, d.ConstructedCount);
            Assert.AreEqual(count, s.TotalFlaks);
            List<FlakDefensiveLayout.Position> order = d.Layout.InConstructionOrder();
            for (int i = 0; i < order.Count; i++)
                Assert.AreEqual(i < count, d.GetSlot(order[i].slotId).IsOccupied, $"position #{i + 1} ({order[i].slotId})");
            foreach (FlakHealth f in s.Flaks)
            {
                FlakDefensiveLayout.Position p;
                Assert.IsTrue(d.Layout.TryGet(f.SlotId, out p));
                Assert.AreEqual(p.localPosition.x, b.transform.InverseTransformPoint(f.Instance.Slot.transform.position).x, 1e-4f, "unchanged predefined position");
            }

            for (int i = 0; i < count; i++)
            {
                Assert.IsTrue(s.IsDefended, $"{count - i} surviving");
                Assert.IsFalse(s.IsEligibleForCapture);
                LeaveHp(s.Flaks[i], 0f);
            }

            Assert.IsFalse(s.IsDefended);
            Assert.IsTrue(s.IsEligibleForCapture);
        }

        [Test]
        public void ProfileWithAHigherLevel_EveryFlakAtThatLevelWithItsHp()
        {
            BaseController b = MapBase(Vector3.zero, out _);
            Assert.IsTrue(EnemyBaseSetup.MakeEnemyBase(b, "ENEMY_PLAYER_7", new EnemyBaseFlakProfile(3, 2), out string e), e);
            Assert.AreEqual(BaseAffiliation.EnemyPlayer, BaseAffiliations.Of(b), "a future enemy player's base");
            BaseCombatState s = BaseCombatState.For(b);
            Assert.AreEqual(3, s.TotalFlaks);
            Assert.IsTrue(s.Flaks.All(f => f.Level == 2 && f.MaxHitPoints == 6_750f && f.CurrentHitPoints == 6_750f));
        }

        [Test]
        public void PlayerBase_IsNeverEligibleForCapture_ItsFlaksHaveHpToo()
        {
            BaseController b = NewBase("Tank");
            BaseCombatState s = BaseCombatState.For(b);
            Assert.AreEqual(2, s.TotalFlaks);
            Assert.AreEqual(5_400f, s.Flaks[0].MaxHitPoints);
            foreach (FlakHealth f in s.Flaks) LeaveHp(f, 0f);
            Assert.IsFalse(s.IsEligibleForCapture, "the player's own base is never eligible");
            Assert.IsNull(b.GetComponent<EnemyBaseConcealment>());
        }

        // ------------------------------------------------------------------ NPC conversion

        [Test]
        public void NpcConversion_MapBaseBecomesNpcEnemy_TwoL1FlaksInFirstTwoPositions_Idempotent()
        {
            BaseController b = MapBase(Vector3.zero, out _);
            Assert.IsTrue(NpcEnemyBases.IsMapBase(b));
            Assert.AreEqual(NpcEnemyBases.PrepareResult.Converted, NpcEnemyBases.Prepare(b, out string e), e);
            Assert.AreEqual(BaseController.NpcEnemyOwnerId, b.OwnerId);
            Assert.AreEqual(BaseAffiliation.NpcEnemy, BaseAffiliations.Of(b));
            Assert.IsFalse(b.IsPlayerOwned);
            BaseFlakDefence d = BaseConstruction.GetDefence(b);
            Assert.AreEqual(2, d.ConstructedCount);
            Assert.AreEqual(1, d.FlakLevel);
            List<FlakDefensiveLayout.Position> order = d.Layout.InConstructionOrder();
            Assert.IsTrue(d.GetSlot(order[0].slotId).IsOccupied && d.GetSlot(order[1].slotId).IsOccupied, "construction-order positions 1 and 2");
            Assert.AreEqual(2, order.Take(2).Count(p => d.GetSlot(p.slotId).Occupant.BuildingLevel == 1));
            Assert.IsNotNull(b.GetComponent<BaseCombatState>());
            Assert.IsNotNull(b.GetComponent<EnemyBaseConcealment>());

            var before = order.Select(p => d.GetSlot(p.slotId).Occupant).ToList();
            Assert.AreEqual(NpcEnemyBases.PrepareResult.AlreadyEnemy, NpcEnemyBases.Prepare(b, out _));
            Assert.AreEqual(2, d.ConstructedCount, "no duplicate Flaks");
            CollectionAssert.AreEqual(before, order.Select(p => d.GetSlot(p.slotId).Occupant).ToList(), "the same Flak objects");
        }

        [Test]
        public void NpcConversion_LeavesPlayerAndNonMapBasesAlone()
        {
            BaseController player = MapBase(Vector3.zero, out _);
            player.SetOwner(BaseController.PlayerOwnerId);
            Assert.AreEqual(NpcEnemyBases.PrepareResult.PlayerBase, NpcEnemyBases.Prepare(player, out _));
            Assert.AreEqual(BaseController.PlayerOwnerId, player.OwnerId);
            Assert.IsNull(player.GetComponent<EnemyBaseConcealment>());

            BaseController loose = NewBase("Tank"); // not under a BaseSpawner
            loose.SetOwner(BaseController.NeutralOwnerId);
            Assert.AreEqual(NpcEnemyBases.PrepareResult.NotAMapBase, NpcEnemyBases.Prepare(loose, out _));
            Assert.AreEqual(BaseController.NeutralOwnerId, loose.OwnerId);
        }

        [Test]
        public void Hostility_NpcEnemyIsHostileToThePlayer_NeutralIsNot()
        {
            Assert.IsTrue(UnitCombatRules.IsHostile(BaseController.PlayerOwnerId, BaseController.NpcEnemyOwnerId));
            Assert.IsFalse(UnitCombatRules.IsHostile(BaseController.PlayerOwnerId, BaseController.NeutralOwnerId));
            Assert.AreEqual(BaseAffiliation.Player, BaseAffiliations.OfOwner(BaseController.PlayerOwnerId));
            Assert.AreEqual(BaseAffiliation.Neutral, BaseAffiliations.OfOwner(BaseController.NeutralOwnerId));
            Assert.AreEqual(BaseAffiliation.NpcEnemy, BaseAffiliations.OfOwner(BaseController.NpcEnemyOwnerId));
            Assert.AreEqual(BaseAffiliation.EnemyPlayer, BaseAffiliations.OfOwner("ENEMY_1"));
        }

        // ------------------------------------------------------------------ concealment

        [Test]
        public void Concealment_DarkenedEmptyModel_BuildingsNotRendered_ButFunctional_RevealAndJam()
        {
            BaseController b = NpcBase(Vector3.zero);
            EnemyBaseConcealment c = b.GetComponent<EnemyBaseConcealment>();
            BaseCombatState s = BaseCombatState.For(b);
            Assert.IsTrue(c.IsConcealed, "no vision source exists yet: concealed");
            Assert.Greater(c.HiddenRenderers.Count, 0);
            Assert.Greater(c.BaseModelRenderers.Count, 0);
            foreach (FlakHealth f in s.Flaks)
                Assert.IsTrue(f.GetComponentsInChildren<Renderer>(true).All(r => r.forceRenderingOff), "Flak not rendered while concealed");
            Assert.IsTrue(c.HiddenRenderers.All(r => r.forceRenderingOff), "no building rendered (Refinery included)");
            var notDark = c.BaseModelRenderers.Where(r => r.forceRenderingOff || !CombatTint.HasOverride(r))
                .Select(r => r.name + " [" + string.Join(",", r.sharedMaterials.Select(m => m != null ? m.shader.name : "null")) + "]").ToList();
            Assert.IsEmpty(notDark, "the base model is drawn, darkened: " + string.Join("; ", notDark));
            Assert.IsTrue(s.Flaks.All(f => f.gameObject.activeInHierarchy && f.CanBeAttacked), "hidden Flaks stay instantiated and attackable");
            Assert.AreEqual(1000f, s.Flaks[0].TakeDamage(1000f, null), "and take damage while hidden");

            object tower = new object(), jammer = new object();
            c.SetRevealed(tower, true);
            Assert.IsFalse(c.IsConcealed);
            Assert.IsTrue(c.HiddenRenderers.All(r => !r.forceRenderingOff), "revealed: buildings drawn");
            Assert.IsTrue(c.BaseModelRenderers.All(r => !CombatTint.HasOverride(r)), "revealed: base model as authored");
            c.SetJammed(jammer, true);
            Assert.IsTrue(c.IsConcealed, "a Jammer keeps the base concealed despite the reveal");
            c.SetJammed(jammer, false);
            c.SetRevealed(tower, false);
            Assert.IsTrue(c.IsConcealed);
            EnemyBaseConcealment.DebugRevealAll = true;
            Assert.IsFalse(c.IsConcealed);
            Assert.IsTrue(c.HiddenRenderers.All(r => !r.forceRenderingOff));
            EnemyBaseConcealment.DebugRevealAll = false;
            Assert.IsTrue(c.HiddenRenderers.All(r => r.forceRenderingOff));
        }

        // ------------------------------------------------------------------ troops attacking Flaks

        [Test]
        public void Troop_AutoAcquiresAHostileFlakInSight_ShotsUseItsFirepowerVsBase_AndReload()
        {
            BaseCombatState s = BaseCombatState.For(NpcBase(Vector3.zero));
            FlakHealth near = s.Flaks[0];
            // Within its own weapon range of the Flak but beyond the L1 band (8-10 from the base centre), so the Flaks cannot
            // answer and the test sees the troop's own fire only (the old 16-20 band put 0.6 x range in its blind spot).
            float d = BeyondL1Band(s, near);
            Assert.LessOrEqual(d, panzer4.WeaponRangeUnityAgainst(UnitDomain.Ground), "still within the Panzer IV's range");
            GroundUnit p4 = Spawn(panzer4, BaseController.PlayerOwnerId, Outside(s, near, d));
            Assert.IsTrue(p4.Weapon.CanAttackFlaks);
            var hits = new List<float>();
            p4.Weapon.FiredAtFlak += (w, f, applied) => { Assert.AreSame(near, f); hits.Add(applied); };
            Run(12f);
            Assert.AreSame(near, p4.Weapon.FlakTarget, "engages the nearest hostile Flak");
            Assert.Greater(hits.Count, 0, "fires at it");
            Assert.IsTrue(hits.All(h => h == 750f), "every shot = Panzer IV firepower vs base (750), no roll or multiplier");
            Assert.AreEqual(5_400f - 750f * hits.Count, near.CurrentHitPoints, 0.01f);
            Assert.AreEqual(5_400f, s.Flaks[1].CurrentHitPoints, "the other Flak is untouched");
            int maxShots = Mathf.FloorToInt(12f / panzer4.reloadSeconds) + 1;
            Assert.LessOrEqual(hits.Count, maxShots, "never faster than the 2.5 s reload");
            Assert.GreaterOrEqual(hits.Count, maxShots - 2, "fires on every reload once aimed");
        }

        [Test]
        public void Troop_WithUnresolvedOrNoBaseFirepower_NeverTargetsFlaks()
        {
            BaseCombatState s = BaseCombatState.For(NpcBase(Vector3.zero));
            var tiger = AssetDatabase.LoadAssetAtPath<UnitDefinition>(TigerPath);
            var sdkfz = AssetDatabase.LoadAssetAtPath<UnitDefinition>(SdKfzPath);
            Assert.IsNotNull(tiger);
            Assert.IsNotNull(sdkfz);
            GroundUnit t = Spawn(tiger, BaseController.PlayerOwnerId, Outside(s, s.Flaks[0], 4f));
            GroundUnit r = Spawn(sdkfz, BaseController.PlayerOwnerId, Outside(s, s.Flaks[0], 5f));
            Assert.IsFalse(t.Weapon.CanAttackFlaks, "Tiger I: firepower vs base unresolved");
            Assert.IsFalse(r.Weapon.CanAttackFlaks, "Anti-Rail specialist: no base damage");
            Assert.IsFalse(t.CommandAttackBase(s));
            Run(8f);
            Assert.IsNull(t.Weapon.FlakTarget);
            Assert.IsNull(r.Weapon.FlakTarget);
            Assert.AreEqual(10_800f, s.RemainingFlakHitPoints, "no damage");
        }

        [Test]
        public void Troop_NeverTargetsNeutralOrOwnFlaks()
        {
            BaseController own = NewBase("Tank", 0f, Vector3.zero);
            BaseCombatState s = BaseCombatState.For(own);
            GroundUnit p4 = Spawn(panzer4, BaseController.PlayerOwnerId, Outside(s, s.Flaks[0], 4f));
            Run(6f);
            Assert.IsNull(p4.Weapon.FlakTarget, "own base");
            own.SetOwner(BaseController.NeutralOwnerId);
            Run(6f);
            Assert.IsNull(p4.Weapon.FlakTarget, "neutral base");
            Assert.IsFalse(p4.CommandAttackBase(s));
            Assert.AreEqual(10_800f, s.RemainingFlakHitPoints);
        }

        [Test]
        public void AttackOrder_ApproachesFlak_DestroysIt_ThenTheNext_StopsWhenNoneLeft()
        {
            BaseCombatState s = BaseCombatState.For(NpcBase(Vector3.zero));
            FlakHealth first = s.Flaks[0];
            float range = panzer4.WeaponRangeUnityAgainst(UnitDomain.Ground);
            GroundUnit p4 = Spawn(panzer4, BaseController.PlayerOwnerId, Outside(s, first, range + 15f));
            LeaveHp(s.Flaks[0], 1500f); // two Panzer IV shots each (750): the destruction itself uses real troop damage
            LeaveHp(s.Flaks[1], 1500f);
            Assert.IsTrue(p4.CommandAttackBase(s));
            Assert.AreSame(s, p4.Weapon.ForcedBase);
            FlakHealth firstTarget = p4.Weapon.FlakTarget;
            Assert.AreSame(first, firstTarget, "the nearest surviving Flak first");
            Assert.IsTrue(p4.Mover.IsMoving, "out of range: approaches");

            var destroyedOrder = new List<FlakHealth>();
            foreach (FlakHealth f in s.Flaks) f.Destroyed += (x, k) => { destroyedOrder.Add(x); Assert.AreSame(p4, k); };
            float t = 0f;
            for (; t < 120f && !firstTarget.IsDestroyed; t += Dt) UnitSystemDriver.Tick(Dt);
            Assert.IsTrue(firstTarget.IsDestroyed, "destroyed by the troop");
            Assert.LessOrEqual(BaseCombatState.FlatDistance(p4.transform.position, first.transform.position), range + 0.01f, "it closed to weapon range");
            Assert.IsTrue(s.IsDefended, "the second Flak still defends the base");
            int shotsAtWreck = 0;
            p4.Weapon.FiredAtFlak += (w, f, a) => { if (f == firstTarget) shotsAtWreck++; };

            for (; t < 240f && s.IsDefended; t += Dt) UnitSystemDriver.Tick(Dt);
            Assert.IsFalse(s.IsDefended, "moved on to the next surviving Flak and destroyed it");
            Assert.IsTrue(s.IsEligibleForCapture);
            CollectionAssert.AreEqual(new[] { s.Flaks[0], s.Flaks[1] }, destroyedOrder, "one after the other, independently");
            Assert.AreEqual(0, shotsAtWreck, "never fires at a destroyed Flak");

            int shots = p4.Weapon.ShotsFired;
            Run(10f);
            Assert.AreEqual(shots, p4.Weapon.ShotsFired, "no Flak left: the troop stops firing");
            Assert.IsNull(p4.Weapon.FlakTarget);
            Assert.IsNull(p4.Weapon.ForcedBase, "the order ends");
        }

        [Test]
        public void Troop_PrefersHostileUnits_OverFlaks()
        {
            BaseCombatState s = BaseCombatState.For(NpcBase(Vector3.zero));
            Vector3 at = Outside(s, s.Flaks[0], 4f);
            GroundUnit p4 = Spawn(panzer4, BaseController.PlayerOwnerId, at);
            UnitDefinition dummy = Object.Instantiate(panzer4);
            created.Add(dummy);
            dummy.armour = 1e7f;
            GroundUnit enemy = Spawn(dummy, BaseController.NpcEnemyOwnerId, at + new Vector3(3f, 0f, 3f));
            enemy.Weapon.enabled = false;
            Run(4f);
            Assert.AreSame(enemy, p4.Weapon.Target, "a hostile unit in reach comes first");
            Assert.IsNull(p4.Weapon.FlakTarget);
            Assert.AreEqual(10_800f, s.RemainingFlakHitPoints);
        }
    }
}
