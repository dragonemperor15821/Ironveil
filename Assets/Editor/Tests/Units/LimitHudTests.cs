using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Ironveil.Economy;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Ironveil.Units.Tests
{
    /// <summary>
    /// Fix 7 (2026-12-18): GROUP LIMIT and BASE LIMIT show "current/maximum" from the live game state, at once after every
    /// change and without any counter of the HUD's own. Every assertion reads the HUD text directly after the change.
    /// </summary>
    public class LimitHudTests : UnitTestFixture
    {
        private ResourceHud hud;

        [SetUp]
        public void SetUpHud()
        {
            TroopGroups.GroupLimitOverride = null; // the real Group Limit (PlayerLimits)
            if (PlayerHomeBase.HasHomeBase) PlayerHomeBase.Release(PlayerHomeBase.Current);
            PlayerLimits.Attach();
            PlayerLimits.Recalculate();
            hud = ResourceHud.GetOrCreate();
            created.Add(hud.gameObject);
            hud.ViewportOverride = new Vector2(1920, 1080);
            hud.DpiOverride = 96f;
            hud.Bind(resources);
        }

        [TearDown]
        public void TearDownHud()
        {
            if (PlayerHomeBase.HasHomeBase) PlayerHomeBase.Release(PlayerHomeBase.Current);
            if (hud != null) { hud.Unbind(); Object.DestroyImmediate(hud.gameObject); }
            PlayerLimits.Detach();
        }

        private string Groups => hud.Item(ResourceHudEntry.GroupLimit).Value.text;
        private string Bases => hud.Item(ResourceHudEntry.BaseLimit).Value.text;

        private BaseController Home()
        {
            BaseController home = NewBase("Tank");
            Assert.IsTrue(PlayerHomeBase.TryDesignate(home, out string e), e);
            return home;
        }

        /// <summary>A produced troop joining a group (a new one after every 5).</summary>
        private GroundUnit Troop()
        {
            GroundUnit u = Object.Instantiate(def.prefab, new Vector3(5f, 0f, -50f), Quaternion.identity).GetComponent<GroundUnit>();
            created.Add(u.gameObject);
            u.Initialize(def, BaseController.PlayerOwnerId);
            u.Weapon.enabled = false;
            Assert.IsNotNull(TroopGroups.Admit(u, null));
            return u;
        }

        [Test]
        public void Groups_StartAtZero_CountUpToTheLimit_AndDownAgain()
        {
            Home();
            Assert.AreEqual("0/9", Groups);
            var troops = new List<GroundUnit>();
            for (int g = 1; g <= 9; g++)
            {
                for (int i = 0; i < 5; i++)
                {
                    troops.Add(Troop());
                    Assert.AreEqual(g + "/9", Groups, $"group {g}, troop {i + 1}: an incomplete group is a group, more members add none");
                }
            }

            Assert.AreEqual(0, TroopGroups.Available, "9/9 is really full");
            for (int g = 8; g >= 0; g--)
            {
                for (int i = 0; i < 4; i++) troops[g * 5 + i].Remove();
                Assert.AreEqual((g + 1) + "/9", Groups, "one troop left: still a group");
                troops[g * 5 + 4].Remove();
                Assert.AreEqual(g + "/9", Groups, "group gone");
            }
        }

        [Test]
        public void GroupExtension_RaisesTheMaximumOnly_AndLosingItsBaseLowersIt()
        {
            BaseController home = Home();
            BaseController other = NewBase("Air");
            Troop();
            for (int level = 1; level <= 3; level++)
            {
                Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(home, BuildingType.GroupExtension));
                Assert.AreEqual($"1/{9 + level}", Groups);
            }

            Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(other, BuildingType.GroupExtension));
            Assert.AreEqual("1/13", Groups);
            other.SetOwner(BaseController.NpcEnemyOwnerId);
            Assert.AreEqual("1/12", Groups);
            TroopGroups.Clear();
            Assert.AreEqual("0/12", Groups);
        }

        [Test]
        public void Bases_CountOwnedBases_CaptureLossRecapture_NeverTwice()
        {
            Home();
            Assert.AreEqual("1/10", Bases, "the Home Base counts as an owned base");
            BaseController a = NewBase("Naval"), b = NewBase("Rail");
            Assert.AreEqual("3/10", Bases);
            a.SetOwner(BaseController.PlayerOwnerId);
            Assert.AreEqual("3/10", Bases, "already owned");
            for (int i = 0; i < 3; i++)
            {
                a.SetOwner(BaseController.NpcEnemyOwnerId);
                Assert.AreEqual("2/10", Bases, "lost");
                a.SetOwner(BaseController.NeutralOwnerId);
                Assert.AreEqual("2/10", Bases, "enemy to neutral changes nothing for the player");
                a.AddCaptureProgress(100f); // the capture system's own call
                Assert.AreEqual("3/10", Bases, "recaptured");
            }

            Object.DestroyImmediate(b.gameObject); // no event in edit mode: noticed on the next read although it held no limit building
            hud.RefreshLimits();
            Assert.AreEqual("2/10", Bases);
        }

        [Test]
        public void BaseCommand_RaisesTheMaximum_ByTheExistingRules()
        {
            BaseController home = Home();
            BaseController a = NewBase("Tank");
            BuildingUpgrades.TryUpgrade(home, BuildingType.BaseCommand);
            Assert.AreEqual("2/10", Bases, "the Home Base's own Base Command adds nothing");
            BuildingUpgrades.TryUpgrade(a, BuildingType.BaseCommand);
            Assert.AreEqual("2/11", Bases);
            BuildingUpgrades.TryUpgrade(a, BuildingType.BaseCommand);
            Assert.AreEqual("2/11", Bases, "its level does not matter");
            a.SetOwner(BaseController.NpcEnemyOwnerId);
            Assert.AreEqual("1/10", Bases);
            a.SetOwner(BaseController.PlayerOwnerId);
            Assert.AreEqual("2/11", Bases, "recaptured: once");
        }

        [Test]
        public void FullAndExceededLimits_AreShownAsTheyAre()
        {
            Home();
            var more = new List<BaseController>();
            for (int i = 0; i < 10; i++) more.Add(NewBase("Tank"));
            Assert.AreEqual("11/10", Bases, "captures are not limited by any existing rule: the real count is shown");
            more[0].SetOwner(BaseController.NeutralOwnerId);
            Assert.AreEqual("10/10", Bases);
            hud.ViewportOverride = new Vector2(960, 600);
            hud.UpdateLayout(true);
            Assert.LessOrEqual(hud.Item(ResourceHudEntry.BaseLimit).WorstFillRatio(), 1f, "fits the smallest supported width");
        }

        [Test]
        public void NoHomeBase_LimitsStayUndefined_AndReturnWithOne()
        {
            BaseController a = NewBase("Tank");
            Assert.AreEqual(ResourceHudFormat.Unavailable, Groups);
            Assert.AreEqual(ResourceHudFormat.Unavailable, Bases);
            Assert.IsTrue(PlayerHomeBase.TryDesignate(a, out _));
            Assert.AreEqual("0/9", Groups);
            Assert.AreEqual("1/10", Bases);
            PlayerHomeBase.Release(a);
            Assert.AreEqual(ResourceHudFormat.Unavailable, Groups);
            Assert.AreEqual(ResourceHudFormat.Unavailable, Bases);
        }
    }

    /// <summary>Fix 7 in the real scenes: real groups, a real APC capture, destroyed bases, and scene changes.</summary>
    public class LimitHudPlayModeTests
    {
        private static string Text(ResourceHudEntry e) => ResourceHud.Instance.Item(e).Value.text;

        private static IEnumerator Load(string path)
        {
            Scene scene = EditorSceneManager.LoadSceneInPlayMode(path, new LoadSceneParameters(LoadSceneMode.Single));
            yield return Ironveil.WorldGeneration.Tests.WorldGenerationTestUtil.WaitForFinalWorld(scene, path);
            float end = Time.realtimeSinceStartup + 240f;
            while (!PlayerHomeBase.HasHomeBase || ResourceHud.Instance == null)
            {
                if (Time.realtimeSinceStartup > end) Assert.Fail(path + ": no Home Base");
                yield return null;
            }

            for (int i = 0; i < 60; i++) yield return null;
        }

        [UnityTest]
        [Timeout(900000)]
        public IEnumerator WorldExplorerAndMainBuild_CountsFollowTheGame()
        {
            yield return new EnterPlayMode();
            LogAssert.ignoreFailingMessages = true;
            yield return Load("Assets/Scenes/Ironveil - World Explorer.unity");
            UnitSystemDriver.AutoTick = false;
            FlakFireControl.Enabled = false;
            Assert.AreEqual("0/9", Text(ResourceHudEntry.GroupLimit));
            Assert.AreEqual("1/10", Text(ResourceHudEntry.BaseLimit));

            // A real APC capture (from its place at the entrance).
            var truck = AssetDatabase.LoadAssetAtPath<UnitDefinition>("Assets/Data/Units/WW2/Support Vehicles/Conquest Truck.asset");
            BaseController[] enemy = Object.FindObjectsByType<BaseController>(FindObjectsInactive.Exclude)
                .Where(b => b.OwnerId == BaseController.NpcEnemyOwnerId && b.GetComponent<BaseFoundation>() != null).OrderBy(b => b.BaseId).Take(4).ToArray();
            foreach (FlakHealth f in BaseCombatState.For(enemy[0]).Flaks.ToList()) f.TakeDamage(f.CurrentHitPoints + 1f, null);
            Assert.AreEqual("1/10", Text(ResourceHudEntry.BaseLimit), "neutral is not owned");
            Assert.IsTrue(UnitDeployment.TryGetExitRoute(enemy[0], truck, out TroopExitRoute gate));
            GroundUnit apc = Object.Instantiate(truck.prefab, gate.exit, Quaternion.LookRotation(-gate.forward)).GetComponent<GroundUnit>();
            apc.Initialize(truck, BaseController.PlayerOwnerId);
            TroopGroups.Admit(apc, null);
            Assert.AreEqual("1/9", Text(ResourceHudEntry.GroupLimit));
            Assert.AreEqual(CaptureOrderResult.Accepted, ConquestCapture.Order(apc, enemy[0]));
            for (float t = 0f; t < 30f && !enemy[0].IsPlayerOwned; t += 0.05f) UnitSystemDriver.Tick(0.05f);
            Assert.IsTrue(enemy[0].IsPlayerOwned);
            Assert.AreEqual("2/10", Text(ResourceHudEntry.BaseLimit), "in the same step as the capture");
            Assert.AreEqual("0/9", Text(ResourceHudEntry.GroupLimit), "the APC is used up: its group is gone");

            // Owned bases without any limit building are destroyed: one alone, then two under one parent.
            foreach (BaseController b in enemy.Skip(1)) b.SetOwner(BaseController.PlayerOwnerId);
            Assert.AreEqual("5/10", Text(ResourceHudEntry.BaseLimit));
            Object.Destroy(enemy[1].gameObject);
            yield return null;
            Assert.AreEqual("4/10", Text(ResourceHudEntry.BaseLimit));
            var parent = new GameObject("pair");
            enemy[2].transform.SetParent(parent.transform, true);
            enemy[3].transform.SetParent(parent.transform, true);
            Object.Destroy(parent);
            yield return null;
            Assert.AreEqual("2/10", Text(ResourceHudEntry.BaseLimit));

            // Another group, then another scene: nothing of the old world is counted.
            var tank = AssetDatabase.LoadAssetAtPath<UnitDefinition>("Assets/Data/Units/WW2/Light Tanks/Panzerkampfwagen 35t.asset");
            GroundUnit u = Object.Instantiate(tank.prefab, gate.exit, Quaternion.identity).GetComponent<GroundUnit>();
            u.Initialize(tank, BaseController.PlayerOwnerId);
            TroopGroups.Admit(u, null);
            Assert.AreEqual("1/9", Text(ResourceHudEntry.GroupLimit));
            // New World: the old bases and their troops go, the new Home Base comes.
            UnitSystemDriver.AutoTick = true; // the driver removes troops whose base is gone
            BaseController extra = Object.FindObjectsByType<BaseController>(FindObjectsInactive.Exclude).First(b => b.OwnerId == BaseController.NpcEnemyOwnerId);
            extra.SetOwner(BaseController.PlayerOwnerId);
            Assert.AreEqual("3/10", Text(ResourceHudEntry.BaseLimit));
            var world = Object.FindAnyObjectByType<ExplorerWorldManager>();
            for (float end = Time.realtimeSinceStartup + 240f; !world.IsReady && Time.realtimeSinceStartup < end;) yield return null;
            // The same call NewWorld() makes; its WaitForEndOfFrame never fires in batch mode.
            Assert.IsTrue(world.Generator.RegenerateBases(world.CurrentSeed + 1));
            Assert.IsTrue(PlayerHomeBase.HasHomeBase);
            for (int i = 0; i < 10; i++) yield return null;
            Assert.AreEqual("1/10", Text(ResourceHudEntry.BaseLimit), "New World");
            Assert.AreEqual(TroopGroups.Groups.Count + "/9", Text(ResourceHudEntry.GroupLimit), "New World");
            if (u != null) u.Remove(); // a troop placed by this test has no home base and stays
            Assert.AreEqual("0/9", Text(ResourceHudEntry.GroupLimit));
            u = Object.Instantiate(tank.prefab, PlayerHomeBase.Current.transform.position, Quaternion.identity).GetComponent<GroundUnit>();
            u.Initialize(tank, BaseController.PlayerOwnerId);
            TroopGroups.Admit(u, null);
            Assert.AreEqual("1/9", Text(ResourceHudEntry.GroupLimit));

            yield return Load("Assets/Scenes/Ironveil - MainBuild.unity");
            Assert.AreEqual("0/9", Text(ResourceHudEntry.GroupLimit), "MainBuild");
            Assert.AreEqual("1/10", Text(ResourceHudEntry.BaseLimit), "MainBuild");
            Assert.AreEqual(1, PlayerLimits.Calculate().ownedBases);

            UnitSystemDriver.AutoTick = true;
            FlakFireControl.Enabled = true;
            yield return new ExitPlayMode();
        }
    }
}
