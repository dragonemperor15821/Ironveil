using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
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
    /// Play Mode, REAL World Explorer gameplay: the five Row 6 artillery options of the real Base Management Menu on the
    /// Home Base. For each: the option sits in Row 6 at its box with its artwork; the card shows the shared eight
    /// statistics + range, sight, speed, reload and ammunition; a click charges the exact Iron, Aluminium, MP and Fuel;
    /// production completes after its exact time; the vehicle deploys on the real terrain; then, on real frames, it turns
    /// its WHOLE body onto a hostile TEST target behind it and fires only when aligned, and on a target switch (a second
    /// target at its side) turns its whole body again and fires aligned. Every frame: no turret, the weapon never rotates
    /// relative to the hull, no part has a yaw of its own.
    /// With the environment variable IRONVEIL_CAPTURE_DIR set, frames are rendered there for a visual review.
    /// </summary>
    public class ArtilleryGameplayPlayModeTests
    {
        private const string ScenePath = "Assets/Scenes/Ironveil - World Explorer.unity";
        private static readonly string[] DefinitionPaths =
        {
            "Assets/Data/Units/WW2/Artillery/Karl-Gerat.asset",
            "Assets/Data/Units/WW2/Artillery/Katyusha.asset",
            "Assets/Data/Units/WW2/Artillery/M7 Priest.asset",
            "Assets/Data/Units/WW2/Artillery/194mm GPF.asset",
            "Assets/Data/Units/WW2/Artillery/Wespe.asset",
        };

        private static string CaptureDir => System.Environment.GetEnvironmentVariable("IRONVEIL_CAPTURE_DIR");
        private Camera captureCam;
        private int frameNo;

        private static void Invoke(BaseMenuController c, string method, BaseInteractionTarget t) =>
            typeof(BaseMenuController).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(c, new object[] { t });

        private static IEnumerator Frames(int n)
        {
            int target = Time.frameCount + n + 1;
            while (Time.frameCount < target) yield return null;
        }

        private static IEnumerator WaitUntil(System.Func<bool> condition, float realSeconds, string what)
        {
            float end = Time.realtimeSinceStartup + realSeconds;
            while (!condition())
            {
                if (Time.realtimeSinceStartup > end) Assert.Fail("timed out: " + what);
                yield return null;
            }
        }

        private static long Bal(ResourceManager r, ResourceType t) { Assert.IsTrue(r.TryGetBalance(t, out long v)); return v; }

        private static float HullError(GroundUnit u, GroundUnit target)
        {
            Vector3 to = target.transform.position - u.transform.position;
            to.y = 0f;
            Vector3 f = u.transform.forward;
            f.y = 0f;
            return Vector3.Angle(f, to);
        }

        /// <summary>Twist of a transform about its parent's up axis (swing-twist decomposition), degrees.</summary>
        private static float LocalYaw(Transform t)
        {
            Quaternion q = t.localRotation;
            float m = Mathf.Sqrt(q.y * q.y + q.w * q.w);
            if (m < 1e-6f) return 0f;
            return Mathf.DeltaAngle(0f, 2f * Mathf.Atan2(q.y / m, q.w / m) * Mathf.Rad2Deg);
        }

        private static void AssertFixedGun(GroundUnit u, Quaternion gunRest, string phase)
        {
            Assert.IsNull(u.Turret.Turret, phase + ": no turret");
            Assert.AreEqual(0f, u.Turret.LocalYaw, phase + ": nothing traverses on the hull");
            MountAssert.OnlyElevated(gunRest, u.Turret.Gun.localRotation, MountAssert.MaxElevation(u), phase + ": the weapon never traverses relative to the hull (it only elevates)");
            Transform hull = u.Turret.Gun.parent;
            Assert.AreEqual("Hull", hull.name, phase);
            foreach (Transform part in new[] { hull.parent, hull, hull.Find("Running Gear"), u.Turret.Gun })
                Assert.AreEqual(0f, LocalYaw(part), 0.2f, phase + ": " + part.name + " has no yaw of its own");
        }

        private void Capture(string phase, Vector3 focus, float height)
        {
            if (string.IsNullOrEmpty(CaptureDir)) return;
            if (captureCam == null)
            {
                captureCam = new GameObject("Artillery Capture Camera").AddComponent<Camera>();
                captureCam.fieldOfView = 35f;
                captureCam.nearClipPlane = 0.05f;
                captureCam.farClipPlane = 500f;
                Camera main = Camera.main;
                if (main != null) { captureCam.clearFlags = main.clearFlags; captureCam.backgroundColor = main.backgroundColor; }
                captureCam.enabled = false;
            }

            captureCam.transform.position = focus + new Vector3(0f, height, -height * 0.35f);
            captureCam.transform.LookAt(focus);
            var rt = new RenderTexture(960, 540, 24) { antiAliasing = 4 };
            captureCam.targetTexture = rt;
            captureCam.Render();
            RenderTexture prev = RenderTexture.active;
            RenderTexture.active = rt;
            var tex = new Texture2D(960, 540, TextureFormat.RGB24, false);
            tex.ReadPixels(new Rect(0, 0, 960, 540), 0, 0);
            tex.Apply();
            RenderTexture.active = prev;
            captureCam.targetTexture = null;
            File.WriteAllBytes(Path.Combine(CaptureDir, $"{phase}_{frameNo++:0000}.png"), tex.EncodeToPNG());
            Object.Destroy(tex);
            rt.Release();
        }

        private static GroundUnit Target(UnitDefinition targetDef, Vector3 at)
        {
            if (GroundNavigation.TrySampleGround(at, out float h, out _)) at.y = h;
            GroundUnit t = Object.Instantiate(targetDef.prefab, at, Quaternion.identity).GetComponent<GroundUnit>();
            t.Initialize(targetDef, "ENEMY_GROUND_TEST");
            t.Weapon.enabled = false;
            t.Mover.SnapToGround();
            return t;
        }

        /// <summary>Engages <paramref name="target"/> until one aligned shot after the whole vehicle turned; returns the largest hull turn.</summary>
        private IEnumerator Engage(GroundUnit unit, GroundUnit target, Quaternion gunRest, string phase, float realLimit, System.Action<float> turned)
        {
            Quaternion start = unit.transform.rotation;
            Vector3 pos = unit.transform.position;
            // Combat Phase 1: only shots at THIS target count. The World Explorer's NPC enemy bases are hostile, and the
            // one next to the Home Base can be in a fresh troop's sight, so a shot at its Flak may come first.
            int shotsAtTarget = 0;
            System.Action<UnitWeapon, GroundUnit, float> onFired = (w, v, a) => { if (v == target) shotsAtTarget++; };
            unit.Weapon.Fired += onFired;
            float maxTurn = 0f, maxRate = 0f, prevYaw = unit.transform.eulerAngles.y;
            float end = Time.realtimeSinceStartup + realLimit;
            while (shotsAtTarget == 0)
            {
                if (Time.realtimeSinceStartup > end) Assert.Fail(phase + ": no aligned shot");
                yield return null;
                float yaw = unit.transform.eulerAngles.y;
                if (Time.deltaTime > 0f) maxRate = Mathf.Max(maxRate, Mathf.Abs(Mathf.DeltaAngle(prevYaw, yaw)) / Time.deltaTime);
                prevYaw = yaw;
                maxTurn = Mathf.Max(maxTurn, Quaternion.Angle(start, unit.transform.rotation));
                AssertFixedGun(unit, gunRest, phase);
                if (Time.frameCount % 4 == 0) Capture(phase, unit.transform.position, 6f);
            }

            unit.Weapon.Fired -= onFired;
            Assert.LessOrEqual(HullError(unit, target), unit.Definition.aimToleranceDegrees + 0.5f, phase + ": fired once its whole body was aligned");
            Assert.LessOrEqual(maxRate, unit.Definition.hullTurnDegreesPerSecond * 1.01f + 1f, phase + ": turned at the hull rate (never snapped)");
            Assert.Less(Vector3.Distance(pos, unit.transform.position), 0.01f, phase + ": aiming never moved the vehicle");
            for (int i = 0; i < 6; i++) { yield return null; Capture(phase, unit.transform.position, 6f); }
            turned(maxTurn);
        }

        [UnityTest]
        public IEnumerator Artillery_ProducedFromRow6_Deploy_AimWithTheWholeBody_SwitchTargets_InRealGameplay()
        {
            yield return new EnterPlayMode();
            LogAssert.ignoreFailingMessages = true;
            Scene scene = EditorSceneManager.LoadSceneInPlayMode(ScenePath, new LoadSceneParameters(LoadSceneMode.Single));
            yield return Ironveil.WorldGeneration.Tests.WorldGenerationTestUtil.WaitForFinalWorld(scene, ScenePath);
            BaseController home = null;
            int stable = 0;
            float start = Time.realtimeSinceStartup;
            while (stable < 30)
            {
                yield return null;
                if (Time.realtimeSinceStartup - start > 240f) Assert.Fail("World Explorer did not settle");
                home = Object.FindObjectsByType<BaseController>(FindObjectsInactive.Exclude).FirstOrDefault(c => c.IsHomeBase);
                BaseFlakDefence d = home != null ? BaseConstruction.GetDefence(home) : null;
                stable = d != null && d.InitialStateApplied && BaseMenuView.Instance != null && BaseMenuView.Instance.IsBuilt ? stable + 1 : 0;
            }

            BaseMenuController controller = BaseMenuController.Instance;
            BaseMenuView view = BaseMenuView.Instance;
            ResourceManager resources = ResourceManager.Instance;
            view.ScreenSizeOverride = new Vector2(1600f, 900f);
            controller.HoverExitGrace = 1e6f;
            Invoke(controller, "Open", home.GetComponent<BaseInteractionTarget>());
            yield return Frames(3);
            Assert.IsTrue(view.IsShown);
            const int artilleryRow = 5;
            Assert.AreEqual(BaseMenuCategory.Artillery, view.Layout.rows[artilleryRow].category, "Row 6 = Artillery");

            UnitDefinition targetDef = Object.Instantiate(AssetDatabase.LoadAssetAtPath<UnitDefinition>("Assets/Data/Units/WW2/Light Tanks/Panzerkampfwagen 35t.asset"));
            targetDef.name = targetDef.displayName = "Test Ground Target";
            targetDef.unitId = "test_ground_target";
            targetDef.armour = 1e6f;
            string[] cardLabels = BaseMenuUnitProductionOption.CardStatLabels.Concat(BaseMenuUnitProductionOption.HeavyCardExtraLabels)
                .Concat(new[] { BaseMenuUnitProductionOption.AmmunitionLabel }).ToArray();

            for (int i = 0; i < DefinitionPaths.Length; i++)
            {
                var def = AssetDatabase.LoadAssetAtPath<UnitDefinition>(DefinitionPaths[i]);
                Assert.IsNotNull(def, DefinitionPaths[i]);
                string n = def.displayName;
                BaseMenuUnitProductionOption option = Object.FindObjectsByType<BaseMenuUnitProductionOption>(FindObjectsInactive.Include)
                    .SingleOrDefault(o => o.Definition == def);
                Assert.IsNotNull(option, n + ": BaseMenuBootstrap adds the option");
                Assert.IsTrue(option.TryBind());
                Assert.AreSame(view.GetSlot(artilleryRow, view.Layout.rows[artilleryRow].firstSlotColumn + i), option.Cell, $"{n}: Row 6 Box {i + 1}");
                yield return Frames(2);
                Assert.IsTrue(option.Icon.gameObject.activeSelf, n + ": displayed at the Tank Home Base");
                Assert.AreSame(def.artwork, option.Icon.sprite);

                foreach (UnitCost c in def.costs) Assert.IsTrue(resources.Ledger.TryAddAboveCapacity(c.resource, c.amount, out _));
                UnitProductionQuote quote = UnitProductionRules.Evaluate(home, def, resources);
                Assert.AreEqual(UnitProductionResult.Available, quote.status, n + ": " + quote.status);
                var rows = new List<KeyValuePair<string, string>>();
                BaseMenuUnitProductionOption.BuildContent(def, quote, resources, home.BaseName, home.BaseId, null, rows);
                CollectionAssert.AreEqual(cardLabels, rows.Take(13).Select(r => r.Key).ToArray(), n + " card");

                long iron = Bal(resources, ResourceType.Iron), al = Bal(resources, ResourceType.Aluminium);
                long mp = Bal(resources, ResourceType.Military), fuel = Bal(resources, ResourceType.Fuel);
                option.Cell.Click();
                Assert.AreEqual(UnitProductionResult.Started, option.LastClickResult, n + ": " + option.LastFeedback);
                Assert.AreEqual(iron - def.CostOf(ResourceType.Iron), Bal(resources, ResourceType.Iron), n);
                Assert.AreEqual(al - def.CostOf(ResourceType.Aluminium), Bal(resources, ResourceType.Aluminium), n);
                Assert.AreEqual(mp - def.CostOf(ResourceType.Military), Bal(resources, ResourceType.Military), n + " MP");
                Assert.AreEqual(fuel - def.CostOf(ResourceType.Fuel), Bal(resources, ResourceType.Fuel), n + " Fuel");

                BaseUnitProduction queue = UnitProductionRules.GetQueue(home);
                GroundUnit unit = null;
                System.Action<BaseUnitProduction, GroundUnit> onProduced = (q, u) => unit = u;
                BaseUnitProduction.UnitProduced += onProduced;
                Assert.AreEqual(0, queue.Tick(def.productionSeconds - 0.25), n + ": not before its time");
                Assert.AreEqual(1, queue.Tick(0.25), n + $": {def.productionSeconds} s");
                BaseUnitProduction.UnitProduced -= onProduced;
                Assert.IsNotNull(unit);
                Assert.AreSame(def, unit.Definition);
                Time.timeScale = 8f;
                yield return WaitUntil(() => unit.State == UnitState.Ready, 150f, n + " deployment");
                Time.timeScale = 1f;
                Assert.AreSame(def, TroopGroups.GroupOf(unit).Kind, n + ": own group");
                Assert.AreEqual(def.groupSize, TroopGroups.GroupOf(unit).Size, n);
                Quaternion gunRest = unit.Presentation.GunRestRotation; // the mount's rest (the gun may already be elevated at a target)

                // Target behind: the whole vehicle swings round (~180 deg) and fires once aligned.
                Time.timeScale = 4f;
                Vector3 back = -unit.transform.forward;
                Vector3 right = unit.transform.right;
                GroundUnit behind = Target(targetDef, unit.transform.position + back * 6f);
                float turnBehind = 0f, turnSide = 0f;
                yield return Engage(unit, behind, gunRest, $"{def.unitId}_behind", 60f, t => turnBehind = t);
                Assert.Greater(turnBehind, 160f, n + ": the whole vehicle turned to the target behind it");

                // Target switch: the first target is gone, a new one at the side - the whole hull turns again.
                Object.Destroy(behind.gameObject);
                yield return null;
                GroundUnit side = Target(targetDef, unit.transform.position + right * 6f);
                yield return Engage(unit, side, gunRest, $"{def.unitId}_switch", 60f, t => turnSide = t);
                Assert.Greater(turnSide, 70f, n + ": switching targets turned the whole vehicle again");
                Assert.AreEqual(0f, unit.Turret.LocalYaw, n);
                Time.timeScale = 1f;
                Object.Destroy(side.gameObject);
                unit.Weapon.enabled = false; // the next troop is measured on its own
                yield return null;
            }

            controller.CloseImmediately();
            view.ScreenSizeOverride = null;
            Time.timeScale = 1f;
            if (captureCam != null) Object.Destroy(captureCam.gameObject);
            Object.Destroy(targetDef);
            yield return new ExitPlayMode();
        }
    }
}
