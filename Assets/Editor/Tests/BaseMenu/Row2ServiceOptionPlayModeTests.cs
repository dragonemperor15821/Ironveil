using System.Collections;
using System.Linq;
using System.Reflection;
using Ironveil.Economy;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Ironveil.BaseMenu.Tests
{
    /// <summary>
    /// Play Mode test of Row 2 Boxes 8-10 in the REAL Base Management Menu of World Explorer, on the Home Base:
    /// the three cells are bound to Row 2 columns 7-9; Box 8 opens the boost window and buys a Concrete boost (one
    /// charge, 2x, boosted storage); Box 9 halves the running Flak construction; Box 10 delivers the package once and
    /// shows its cooldown (a second click charges nothing). Then a scene switch to MainBuild keeps the boost and the
    /// cooldown (shared ResourceManager, runtime-only).
    /// </summary>
    public class Row2ServiceOptionPlayModeTests
    {
        private const string WorldExplorerPath = "Assets/Scenes/Ironveil - World Explorer.unity";
        private const string MainBuildPath = "Assets/Scenes/Ironveil - MainBuild.unity";
        private const float TimeoutSeconds = 240f;

        private static void Invoke(BaseMenuController c, string method, BaseInteractionTarget t) =>
            typeof(BaseMenuController).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(c, new object[] { t });

        private static IEnumerator Frames(int n)
        {
            int target = Time.frameCount + n + 1;
            float timeout = Time.realtimeSinceStartup + 10f;
            while (Time.frameCount < target)
            {
                if (Time.realtimeSinceStartup > timeout) Assert.Fail("frames did not advance");
                yield return null;
            }
        }

        private static long Bal(ResourceManager m, ResourceType r) { Assert.IsTrue(m.TryGetBalance(r, out long v)); return v; }

        [UnityTest]
        public IEnumerator Row2Boxes8To10_InTheRealMenu_SurviveASceneSwitch()
        {
            yield return new EnterPlayMode();
            LogAssert.ignoreFailingMessages = true;
            Scene scene = EditorSceneManager.LoadSceneInPlayMode(WorldExplorerPath, new LoadSceneParameters(LoadSceneMode.Single));
            yield return Ironveil.WorldGeneration.Tests.WorldGenerationTestUtil.WaitForFinalWorld(scene, WorldExplorerPath);

            float start = Time.realtimeSinceStartup;
            BaseController home = null;
            int stable = 0;
            while (stable < 30)
            {
                yield return null;
                if (Time.realtimeSinceStartup - start > TimeoutSeconds) Assert.Fail("World Explorer did not settle");
                home = PlayerHomeBase.HasHomeBase ? PlayerHomeBase.Current : null;
                bool ready = home != null && home.GetComponent<BaseInteractionTarget>() != null && home.GetComponent<BaseFlakDefence>() != null &&
                             home.GetComponent<BaseFlakDefence>().InitialStateApplied && BaseMenuView.Instance != null && BaseMenuView.Instance.IsBuilt &&
                             ResourceManager.Instance != null && ResourceManager.Instance.IsInitialized;
                stable = ready ? stable + 1 : 0;
            }

            BaseMenuController controller = BaseMenuController.Instance;
            BaseMenuView view = BaseMenuView.Instance;
            ResourceManager resources = ResourceManager.Instance;
            typeof(BaseMenuController).GetField("hoverExitGrace", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(controller, 1e6f);
            Time.timeScale = 0f; // no replenishment or construction progress while asserting

            BaseMenuServiceOption[] options = Object.FindObjectsByType<BaseMenuServiceOption>(FindObjectsInactive.Include);
            Assert.AreEqual(3, options.Length, "BaseMenuBootstrap adds Row 2 Boxes 8-10 once each");
            BaseMenuServiceOption boost = options.Single(o => o.Kind == Row2ServiceKind.ResourceBoosting);
            BaseMenuServiceOption half = options.Single(o => o.Kind == Row2ServiceKind.HalfTimeBuilds);
            BaseMenuServiceOption immediate = options.Single(o => o.Kind == Row2ServiceKind.ImmediateResources);
            for (int i = 0; i < 3; i++)
            {
                BaseMenuServiceOption o = new[] { boost, half, immediate }[i];
                Assert.IsTrue(o.TryBind(), o.Kind.ToString());
                Assert.AreSame(view.GetSlot(1, 7 + i), o.Cell, o.Kind + ": Row 2, column " + (7 + i));
                Assert.IsNotNull(o.Icon.sprite);
            }

            Invoke(controller, "Open", home.GetComponent<BaseInteractionTarget>());
            yield return Frames(2);
            Assert.AreSame(home, controller.SelectedContext.Controller);

            // ---- Box 8: the window opens for the Home Base; buying 2 hours of Concrete charges 2 Gold once.
            Assert.AreEqual("BOOST", boost.BadgeText.text);
            boost.Cell.Click();
            yield return Frames(1);
            Assert.IsTrue(boost.Window.IsOpen);
            Assert.AreSame(home, boost.Window.Base);
            BaseMenuResourceBoostWindow.ResourceRow concrete = boost.Window.RowFor(ResourceType.Concrete);
            concrete.hours = 2;
            long gold = Bal(resources, ResourceType.Gold);
            Assert.AreEqual(ResourceBoostResult.Boosted, boost.Window.Buy(concrete));
            Assert.AreEqual(gold - 2, Bal(resources, ResourceType.Gold), "1 Gold/h x 2 h, once");
            Assert.IsTrue(resources.Boosts.IsActive(ResourceType.Concrete));
            Assert.AreEqual(2, resources.Ledger.GetReplenishMultiplier(ResourceType.Concrete));
            Assert.IsTrue(resources.TryGetCapacity(ResourceType.Concrete, out long cap));
            Assert.AreEqual(ResourceBoostRules.BoostedCapacity(ResourceType.Concrete), cap);
            yield return Frames(1);
            StringAssert.StartsWith("2x ACTIVE", concrete.status.text);
            Assert.AreEqual("2x ACTIVE (1)", boost.BadgeText.text);
            boost.Window.Close();
            yield return Frames(1);

            // ---- Box 9: a running Flak construction is halved for the bracket price.
            Assert.AreEqual(FlakConstructionResult.Started, BaseConstruction.TryStartFlakConstruction(home));
            BaseFlakConstruction queue = BaseConstruction.GetConstructionQueue(home);
            double remaining = queue.CurrentRemainingSeconds;
            yield return Frames(1);
            Assert.AreEqual($"HALF - {HalfTimeBuildRules.GoldCost(remaining)} GOLD", half.BadgeText.text);
            gold = Bal(resources, ResourceType.Gold);
            half.Cell.Click();
            Assert.AreEqual(HalfTimeBuildResult.Accelerated, half.LastHalfTimeResult, half.LastFeedback);
            Assert.AreEqual(gold - HalfTimeBuildRules.GoldCost(remaining), Bal(resources, ResourceType.Gold));
            Assert.AreEqual(remaining / 2, queue.CurrentRemainingSeconds, 1e-6);
            half.Cell.Click();
            Assert.AreNotEqual(HalfTimeBuildResult.Accelerated, half.LastHalfTimeResult, "double click refused by the guard");
            Assert.AreEqual(remaining / 2, queue.CurrentRemainingSeconds, 1e-6);

            // ---- Box 10: the package once, then the cooldown.
            foreach (ResourceType r in new[] { ResourceType.Concrete, ResourceType.Iron, ResourceType.Aluminium, ResourceType.Fuel })
                if (Bal(resources, r) >= ImmediateResourcesRules.EligibilityThreshold) Assert.IsTrue(resources.TrySpend(r, Bal(resources, r) - 1_000_000));
            yield return Frames(1);
            Assert.AreEqual("BUY - 45 GOLD", immediate.BadgeText.text);
            gold = Bal(resources, ResourceType.Gold);
            long fuel = Bal(resources, ResourceType.Fuel);
            immediate.Cell.Click();
            Assert.AreEqual(ImmediateResourcesResult.Purchased, immediate.LastImmediateResult, immediate.LastFeedback);
            Assert.AreEqual(gold - 45, Bal(resources, ResourceType.Gold));
            Assert.AreEqual(fuel + 10_000_000, Bal(resources, ResourceType.Fuel));
            yield return Frames(1);
            StringAssert.StartsWith("WAIT ", immediate.BadgeText.text);
            Assert.AreEqual(BaseMenuServiceOption.UnavailableIconTint, immediate.Icon.color, "dimmed while unavailable");
            gold = Bal(resources, ResourceType.Gold);
            immediate.Cell.Click();
            Assert.AreNotEqual(ImmediateResourcesResult.Purchased, immediate.LastImmediateResult);
            Assert.AreEqual(gold, Bal(resources, ResourceType.Gold));

            // ---- Scene switch: the boost and the cooldown live on the shared ResourceManager.
            System.TimeSpan boostLeft = resources.Boosts.Remaining(ResourceType.Concrete);
            System.TimeSpan cooldownLeft = resources.ImmediateResourcesCooldown.Remaining;
            Scene main = EditorSceneManager.LoadSceneInPlayMode(MainBuildPath, new LoadSceneParameters(LoadSceneMode.Single));
            float until = Time.realtimeSinceStartup + 60f;
            while (!main.isLoaded && Time.realtimeSinceStartup < until) yield return null;
            yield return Frames(5);
            Assert.AreSame(resources, ResourceManager.Instance, "the same session manager after the scene switch");
            Assert.IsTrue(resources.Boosts.IsActive(ResourceType.Concrete), "boost kept");
            Assert.AreEqual(boostLeft, resources.Boosts.Remaining(ResourceType.Concrete), "time scale 0: not counted down");
            Assert.AreEqual(2, resources.Ledger.GetReplenishMultiplier(ResourceType.Concrete));
            Assert.IsTrue(resources.ImmediateResourcesCooldown.IsActive, "cooldown kept");
            Assert.AreEqual(cooldownLeft, resources.ImmediateResourcesCooldown.Remaining);

            Time.timeScale = 1f;
            yield return new ExitPlayMode();
        }
    }
}
