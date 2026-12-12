using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Ironveil.WorldGeneration.Tests
{
    /// <summary>
    /// NPC Flak never reaches the Home Base troop deployment area. The Home Base is placed after the 350 standard (NPC)
    /// bases and only on a site whose every NPC base root is at least the preserved clearance reach 26 (BaseSpawner.HomeBaseClearanceFlakReach; previous L4 outer edge) + the
    /// deployment area radius (gate spawn, exit and the 98 original formation slots, widened by the largest vehicle) +
    /// the safety margin away. Checked on many seeds in the real World Explorer and on MainBuild's world:
    ///   - the clearance is exactly 26 + radius + margin, and the radius covers the REAL formation of the placed Home Base;
    ///   - every NPC base keeps the clearance (horizontal), and no Flak level L1-L4 of any NPC base can engage any
    ///     deployment point (3D, the band test Flak itself uses);
    ///   - the standard bases are still all there and still fill the map right up to the protected zone.
    /// Seeds 23757, 55433 and 71271 were measured before the fix with an NPC base 12.3, 5.9 and 2.6 units from a slot.
    /// </summary>
    public class HomeBaseFlakClearancePlayModeTests
    {
        private const string WorldExplorerPath = "Assets/Scenes/Ironveil - World Explorer.unity";
        private const string MainBuildPath = "Assets/Scenes/Ironveil - MainBuild.unity";
        private static readonly int[] Seeds = { 7919, 15838, 23757, 31676, 39595, 47514, 55433, 63352, 71271, 79190, 87109, 95028, 12345, 777, 424242 };

        private static float FlatDistance(Vector3 a, Vector3 b) { a.y = 0f; b.y = 0f; return Vector3.Distance(a, b); }

        private struct Result
        {
            public float minPivot;
            public float minSlot3D;
            public int nearRing;
        }

        private static Result AssertWorld(BaseSpawner spawner, string label)
        {
            BaseController home = PlayerHomeBase.Current;
            Assert.IsNotNull(home, label + ": a Home Base was placed (" + spawner.LastHomeBaseFailure + ")");
            BaseController[] npcs = Object.FindObjectsByType<BaseController>(FindObjectsInactive.Exclude)
                .Where(c => c != home && c.transform.IsChildOf(spawner.transform)).ToArray();
            Assert.AreEqual(350, npcs.Length, label + ": the 350 standard bases are all there");

            // Placement is pinned to the previous outer reach (26), independent of the corrected combat bands (L4 14-16).
            float reach = BaseSpawner.HomeBaseClearanceFlakReach;
            Assert.AreEqual(26f, reach, 1e-4f, "the preserved Home Base clearance reach");
            Assert.Less(FlakLevelRanges.GetRangeUnity(FlakUpgradeRules.MaxLevel).Maximum, reach, "every combat band (L4 outer edge 16) lies inside it");
            Assert.AreEqual(BaseSpawner.DefaultHomeBaseFlakSafetyMargin, spawner.HomeBaseFlakSafetyMargin, 1e-4f, label + ": scene margin");
            Assert.AreEqual(reach + spawner.LastHomeBaseDeploymentRadius + spawner.HomeBaseFlakSafetyMargin, spawner.LastHomeBaseNpcClearance, 1e-4f,
                label + ": clearance = preserved reach 26 + deployment radius + margin (unchanged placement)");

            // The REAL deployment area of the placed Home Base (the same geometry BaseFormation uses).
            UnitDeploymentSettings s = UnitDeploymentSettings.Current;
            VehicleMetrics m = VehicleMetrics.Largest();
            Assert.IsTrue(UnitDeployment.TryGetExitRoute(home, m.halfLength, s, out TroopExitRoute route), label + ": exit route");
            BaseFormation.Geometry g = BaseFormation.ComputeGeometry(s, m);
            var cells = new List<Vector3Int>();
            BaseFormation.BuildOriginalCells(route, g, s, cells);
            Assert.AreEqual(98, cells.Count, label + ": the original formation");
            var points = new List<Vector3> { route.spawn, route.exit };
            foreach (Vector3Int c in cells) points.Add(BaseFormation.CellPosition(route, g, c.x, c.y, c.z));
            float realRadius = points.Max(p => FlatDistance(p, home.transform.position)) + m.footprintRadius;
            Assert.LessOrEqual(realRadius, spawner.LastHomeBaseDeploymentRadius + 0.05f, label + ": the protected radius covers the real formation");

            var r = new Result { minPivot = float.MaxValue, minSlot3D = float.MaxValue };
            foreach (BaseController n in npcs)
            {
                Vector3 c = n.transform.position;
                float d = FlatDistance(c, home.transform.position);
                r.minPivot = Mathf.Min(r.minPivot, d);
                if (d < spawner.LastHomeBaseNpcClearance + 15f) r.nearRing++;
                Assert.GreaterOrEqual(d, spawner.LastHomeBaseNpcClearance - 1e-3f, $"{label}: {n.name} ({n.OwnerId}) inside the Home Base Flak clearance");
                foreach (Vector3 p in points)
                {
                    float d3 = Vector3.Distance(c, p) - m.footprintRadius;
                    r.minSlot3D = Mathf.Min(r.minSlot3D, d3);
                    for (int level = 1; level <= FlakUpgradeRules.MaxLevel; level++)
                        for (float h = 0f; h <= 1.5f; h += 0.5f)
                            Assert.IsFalse(FlakLevelRanges.CanEngage(level, c, p + Vector3.up * h),
                                $"{label}: {n.name} Flak L{level} could engage the deployment point {p:F2}");
                }
            }

            Assert.Greater(r.minSlot3D, reach + spawner.HomeBaseFlakSafetyMargin - 1e-3f, label + ": every deployment point beyond Flak reach + margin");
            Debug.Log($"[Home Base Flak clearance] {label}: Home {home.transform.position:F2}, radius {spawner.LastHomeBaseDeploymentRadius:0.00} (real {realRadius:0.00}), " +
                      $"clearance {spawner.LastHomeBaseNpcClearance:0.00}, nearest NPC base {r.minPivot:0.00}, nearest NPC base to a deployment point (3D, minus footprint) {r.minSlot3D:0.00}, " +
                      $"NPC bases within clearance + 15: {r.nearRing}");
            return r;
        }

        [UnityTest]
        [Timeout(900000)]
        public IEnumerator WorldExplorer_ManySeeds_NoNpcFlakReachesTheHomeBaseDeploymentArea()
        {
            yield return new EnterPlayMode();
            LogAssert.ignoreFailingMessages = true;
            try
            {
                Scene scene = EditorSceneManager.LoadSceneInPlayMode(WorldExplorerPath, new LoadSceneParameters(LoadSceneMode.Single));
                yield return WorldGenerationTestUtil.WaitForFinalWorld(scene, WorldExplorerPath);
                BaseSpawner spawner = Object.FindAnyObjectByType<BaseSpawner>();
                WorldGenerationPrototype generator = Object.FindAnyObjectByType<WorldGenerationPrototype>();
                Assert.IsNotNull(spawner); Assert.IsNotNull(generator);
                Assert.IsTrue(spawner.SpawnsPlayerHomeBase);

                var results = new List<Result> { AssertWorld(spawner, "startup world") };
                foreach (int seed in Seeds)
                {
                    Assert.IsTrue(generator.RegenerateBases(seed), "seed " + seed + ": exactly the 350 standard bases");
                    yield return null;
                    results.Add(AssertWorld(spawner, "seed " + seed));
                }

                // The standard bases still crowd right up to the protected zone (not pushed away or thinned out).
                Assert.Greater(results.Count(x => x.nearRing > 0), results.Count / 2, "NPC bases sit just outside the zone in most worlds");
                Debug.Log($"[Home Base Flak clearance] {results.Count} worlds: minimum NPC base distance {results.Min(x => x.minPivot):0.00}, " +
                          $"minimum deployment-point distance {results.Min(x => x.minSlot3D):0.00}");
            }
            finally
            {
                Time.timeScale = 1f;
            }

            yield return new ExitPlayMode();
        }

        [UnityTest]
        [Timeout(600000)]
        public IEnumerator MainBuild_InitialWorld_NoNpcFlakReachesTheHomeBaseDeploymentArea()
        {
            yield return new EnterPlayMode();
            LogAssert.ignoreFailingMessages = true;
            Scene scene = EditorSceneManager.LoadSceneInPlayMode(MainBuildPath, new LoadSceneParameters(LoadSceneMode.Single));
            yield return WorldGenerationTestUtil.WaitForFinalWorld(scene, MainBuildPath);
            BaseSpawner spawner = Object.FindAnyObjectByType<BaseSpawner>();
            Assert.IsNotNull(spawner);
            Assert.IsTrue(spawner.SpawnsPlayerHomeBase);
            AssertWorld(spawner, "MainBuild");
            yield return new ExitPlayMode();
        }
    }
}
