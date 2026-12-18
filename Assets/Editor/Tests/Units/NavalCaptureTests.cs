using System.Collections;
using System.Collections.Generic;
using System.Linq;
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
    /// Fix 6B (2026-12-18), geometry: the gate of a Naval-type base faces the river, and the ordinary route round the base
    /// led into it. Real foundations, a river along the front, an APC from every side of its own bank.
    /// </summary>
    public class NavalCaptureApproachTests : UnitTestFixture
    {
        private UnitDefinition truck;
        private BaseController target;
        private TroopExitRoute gate;
        private Vector3 approach;

        private void SetUpBase(string type, bool river)
        {
            truck = AssetDatabase.LoadAssetAtPath<UnitDefinition>("Assets/Data/Units/WW2/Support Vehicles/Conquest Truck.asset");
            target = NewBase(type, 0f, Vector3.zero);
            Assert.IsTrue(UnitDeployment.TryGetExitRoute(target, truck, out gate));
            Assert.Greater(gate.forward.z, 0.99f, "the gate faces +Z");
            // The measured strip at real Naval bases: the mover's water margin begins 0.30-0.55 beyond the exit point.
            if (river) GroundNavigation.TestWorld.water.Add(new Rect(-500f, gate.exit.z + 0.32f + truck.footprintRadius * 0.5f, 1000f, 3f));
            GroundNavigation.InvalidateObstacles();
            var way = new List<Vector3>();
            GroundNavigation.PlanRoute(gate.exit + gate.forward * 10f, gate.exit, truck.footprintRadius, way);
            approach = way[way.Count - 1];
        }

        private static float Flat(Vector3 a, Vector3 b) => Vector2.Distance(new Vector2(a.x, a.z), new Vector2(b.x, b.z));

        private bool Wet(Vector3 from, List<Vector3> way)
        {
            Vector3 a = from;
            foreach (Vector3 p in way)
            {
                for (float k = 0f; k <= 1f; k += 0.005f) if (GroundNavigation.IsWater(Vector3.Lerp(a, p, k), truck.footprintRadius * 0.5f)) return true;
                a = p;
            }

            return false;
        }

        [Test]
        public void RiverAtTheGate_RouteFollowsTheBaseEdge_DryToTheEntrance_FromEverySideOfItsBank(
            [Values("Naval", "Heli Naval", "Air Naval")] string type)
        {
            SetUpBase(type, true);
            int replaced = 0;
            var way = new List<Vector3>();
            for (int bearing = 90; bearing <= 270; bearing += 15)
            {
                Vector3 from = Quaternion.Euler(0f, bearing, 0f) * Vector3.forward * 14f;
                var ordinary = new List<Vector3>();
                GroundNavigation.PlanRoute(from, approach, truck.footprintRadius, ordinary);
                bool needed = Wet(from, ordinary);
                Assert.AreEqual(needed, ConquestCapture.PlanApproach(from, target, approach, truck.footprintRadius, way), $"{bearing}: replaced only when the route is wet");
                if (!needed) continue;
                replaced++;
                Assert.IsFalse(Wet(from, way), bearing + ": dry");
                Assert.Less(Flat(way[way.Count - 1], approach), 1e-3f, bearing + ": ends at the entrance");
                float footprint = GroundNavigation.BaseFootprintRadius(target);
                SupportVehicleRules.TryGetFootprint(target, out Vector2 c, out _);
                foreach (Vector3 p in way) Assert.Greater(Flat(p, new Vector3(c.x, 0f, c.y)), footprint + truck.footprintRadius, bearing + ": round the base, never through it");
            }

            Assert.Greater(replaced, 0, "this river makes ordinary routes fail (the reported case)");
        }

        [Test]
        public void NoRiver_OrdinaryRouteKept_EveryBaseType(
            [Values("Tank", "Heli", "Air", "Naval", "Rail", "Heli Naval", "Heli Rail", "Air Naval", "Air Rail")] string type)
        {
            SetUpBase(type, false);
            var way = new List<Vector3>();
            for (int bearing = 0; bearing < 360; bearing += 15)
                Assert.IsFalse(ConquestCapture.PlanApproach(Quaternion.Euler(0f, bearing, 0f) * Vector3.forward * 14f, target, approach, truck.footprintRadius, way), bearing.ToString());
        }

        [Test]
        public void OtherBank_NoWayAcross_OrdinaryRouteKept()
        {
            SetUpBase("Naval", true);
            var way = new List<Vector3>();
            Assert.IsFalse(ConquestCapture.PlanApproach(new Vector3(0f, 0f, 20f), target, approach, truck.footprintRadius, way));
            Assert.AreEqual(0, way.Count, "a river is never crossed");
        }
    }

    /// <summary>
    /// Fix 6B, real World Explorer: complete captures of every base type by a real APC that drives up from different sides,
    /// stepped by the game's own simulation step (UnitSystemDriver.Tick).
    /// </summary>
    public class NavalCapturePlayModeTests
    {
        private const string ScenePath = "Assets/Scenes/Ironveil - World Explorer.unity";
        private const float Dt = 0.05f;

        private static float Flat(Vector3 a, Vector3 b) => Vector2.Distance(new Vector2(a.x, a.z), new Vector2(b.x, b.z));

        private static bool Free(Vector3 p) =>
            GroundNavigation.TrySampleGround(p, out _, out _) && !GroundNavigation.IsWater(p, 0.4f) && !GroundNavigation.HitsObstacle(p, 0.34f, 0.1f);

        /// <summary>Drives a real APC to <paramref name="b"/> from <paramref name="start"/> and checks the whole capture.</summary>
        private static void CaptureFrom(BaseController b, Vector3 start, UnitDefinition truck, float timeout, string what)
        {
            foreach (FlakHealth f in BaseCombatState.For(b).Flaks.ToList()) f.TakeDamage(f.CurrentHitPoints + 1f, null);
            Assert.IsTrue(UnitDeployment.TryGetExitRoute(b, truck, out TroopExitRoute gate));
            GroundNavigation.TrySampleGround(start, out start.y, out _);
            GroundUnit apc = Object.Instantiate(truck.prefab, start, Quaternion.LookRotation(b.transform.position - start)).GetComponent<GroundUnit>();
            apc.Initialize(truck, BaseController.PlayerOwnerId);
            int captured = 0, owned = 0;
            System.Action<GroundUnit, BaseController> onCaptured = (u, c) => { if (c == b) captured++; };
            System.Action<BaseController, string, string> onOwner = (c, from, to) => { if (c == b) owned++; };
            ConquestCapture.Captured += onCaptured;
            BaseController.OwnerChanged += onOwner;
            try
            {
                Assert.AreEqual(CaptureOrderResult.Accepted, ConquestCapture.Order(apc, b), what);
                ConquestCapture.Capture order = ConquestCapture.Of(apc);
                float closest = float.MaxValue, inside = 0f, jump = 0f;
                Vector3 last = apc.transform.position;
                for (float t = 0f; t < timeout && !b.IsPlayerOwned; t += Dt)
                {
                    if (order.phase == ConquestCapture.Phase.Waiting) inside += Dt;
                    UnitSystemDriver.Tick(Dt);
                    if (b.IsPlayerOwned || apc == null) break;
                    Vector3 p = apc.transform.position;
                    jump = Mathf.Max(jump, Flat(last, p));
                    last = p;
                    closest = Mathf.Min(closest, Flat(p, gate.exit));
                    Assert.IsFalse(GroundNavigation.IsWater(p, 0.1f), what + ": never in the river");
                }

                Assert.IsTrue(b.IsPlayerOwned, $"{what}: captured (phase {order.phase}, APC {Flat(last, order.approach):0.0} from the entrance)");
                Assert.AreEqual(1, captured, what + ": captured once");
                Assert.AreEqual(1, owned, what + ": ownership changed once");
                Assert.Less(closest, 2f * ConquestCapture.ArriveDistance, what + ": drove to the entrance");
                Assert.LessOrEqual(Flat(last, gate.spawn), ConquestCapture.ArriveDistance, what + ": was inside the gate when it captured");
                Assert.That(inside, Is.InRange(1f, 1.5f), what + ": waited inside");
                Assert.LessOrEqual(jump, truck.SpeedUnity * Dt * 1.05f, what + ": drove all the way (no teleport)");
                Assert.IsFalse(UnitRegistry.All.Contains(apc), what + ": the APC is used up");
                BaseFlakDefence defence = BaseConstruction.GetDefence(b);
                Assert.AreEqual(2, defence.ConstructedCount, what);
                Assert.AreEqual(1, defence.FlakLevel, what);
                Assert.AreEqual(2, BaseCombatState.For(b).ActiveFlaks, what + ": two live L1 Flaks");
            }
            finally
            {
                ConquestCapture.Captured -= onCaptured;
                BaseController.OwnerChanged -= onOwner;
                ConquestCapture.Clear();
                if (apc != null && apc.IsAlive) apc.Remove();
            }
        }

        [UnityTest]
        [Timeout(900000)]
        public IEnumerator EveryBaseType_IsCapturedThroughItsGate_FromDifferentSides()
        {
            yield return new EnterPlayMode();
            LogAssert.ignoreFailingMessages = true;
            Scene scene = EditorSceneManager.LoadSceneInPlayMode(ScenePath, new LoadSceneParameters(LoadSceneMode.Single));
            yield return Ironveil.WorldGeneration.Tests.WorldGenerationTestUtil.WaitForFinalWorld(scene, ScenePath);
            float end = Time.realtimeSinceStartup + 240f;
            while (Object.FindAnyObjectByType<ExplorerWorldManager>()?.IsReady != true || !PlayerHomeBase.HasHomeBase)
            {
                if (Time.realtimeSinceStartup > end) Assert.Fail("World Explorer did not settle");
                yield return null;
            }

            for (int i = 0; i < 60; i++) yield return null;
            UnitSystemDriver.AutoTick = false;
            FlakFireControl.Enabled = false; // neighbouring enemy bases would shoot the lone APC: not the subject
            try
            {
                var truck = AssetDatabase.LoadAssetAtPath<UnitDefinition>("Assets/Data/Units/WW2/Support Vehicles/Conquest Truck.asset");
                BaseController[] all = Object.FindObjectsByType<BaseController>(FindObjectsInactive.Exclude)
                    .Where(b => b.OwnerId == BaseController.NpcEnemyOwnerId && b.GetComponent<BaseFoundation>() != null).OrderBy(b => b.BaseId).ToArray();
                var done = new SortedDictionary<string, int>();
                foreach (IGrouping<string, BaseController> type in all.GroupBy(b => b.GetComponent<BaseFoundation>().BaseType))
                {
                    // Naval types: every side of the base's own bank (the river is in front of the gate). Others: all round.
                    bool naval = type.Key.Contains("Naval");
                    int[] bearings = naval ? new[] { 90, 135, 180, 225, 270 } : new[] { 0, 90, 180, 270 };
                    var bases = new Queue<BaseController>(type);
                    int n = 0;
                    foreach (int bearing in bearings)
                    {
                        while (bases.Count > 0)
                        {
                            BaseController b = bases.Dequeue();
                            UnitDeployment.TryGetExitRoute(b, truck, out TroopExitRoute gate);
                            Vector3 start = b.transform.position + Quaternion.Euler(0f, bearing, 0f) * gate.forward * 10f;
                            if (!Free(start)) continue; // occupied on this side: the next base
                            CaptureFrom(b, start, truck, 90f, $"{b.BaseId} from {bearing}");
                            n++;
                            break;
                        }

                        yield return null;
                    }

                    done[type.Key] = n;
                    Assert.GreaterOrEqual(n, type.Key == "Air Rail" ? 2 : bearings.Length - 1, type.Key + ": captures made");
                }

                Assert.AreEqual(9, done.Count, "every base type");
                Debug.Log("[Fix 6B] captures: " + string.Join(", ", done.Select(d => d.Key + " " + d.Value)));
            }
            finally
            {
                UnitSystemDriver.AutoTick = true;
                FlakFireControl.Enabled = true;
            }

            yield return new ExitPlayMode();
        }
    }
}
