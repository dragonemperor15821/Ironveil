using System;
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
    /// Shared edit-mode setup for troop capacity and formation tests: project resources, a flat test world
    /// (GroundNavigation.TestWorld; edit mode has no terrain), real base foundations, the Panzerkampfwagen 35(t)
    /// definition, and helpers that run production + unit movement until the lines settle.
    /// </summary>
    public abstract class UnitTestFixture
    {
        protected const string ConfigPath = "Assets/Data/Economy/HomeBaseResourceConfig.asset";
        protected const string DefinitionPath = "Assets/Data/Units/WW2/Light Tanks/Panzerkampfwagen 35t.asset";
        protected const string FoundationDir = "Assets/Prefabs/BaseFoundations/";

        protected readonly List<Object> created = new List<Object>();
        protected ConstructionSettings settings;
        protected ResourceManager resources;
        protected UnitDefinition def;
        private int nextX;

        [SetUp]
        public void BaseSetUp()
        {
            settings = Resources.Load<ConstructionSettings>(ConstructionSettings.ResourcePath);
            def = AssetDatabase.LoadAssetAtPath<UnitDefinition>(DefinitionPath);
            Assert.IsNotNull(def);
            UnitRegistry.Clear();
            CombatProjectiles.Clear(); // Combat Visuals Stage 2: no shell from an earlier test lands in this one
            CombatEffects.ResetCounters();
            UnitEligibilityTable.Override = null;
            GroundNavigation.TestWorld = new GroundNavigation.TestWorldOverride { bounds = new Rect(-100000f, -100000f, 200000f, 200000f) };
            GroundNavigation.Invalidate();
            TroopGroups.Clear();
            TroopUsage.Clear();
            TroopGroups.GroupLimitOverride = PlayerLimitRules.HomeBaseGroupLimit;
            BaseUnitProduction.UnitProduced += HoldFire;
            nextX = 0;
            resources = ResourceManager.GetOrCreate();
            created.Add(resources.gameObject);
            Assert.IsTrue(resources.Initialize(AssetDatabase.LoadAssetAtPath<HomeBaseResourceConfig>(ConfigPath)), resources.LastError);
        }

        [TearDown]
        public void BaseTearDown()
        {
            BaseUnitProduction.UnitProduced -= HoldFire;
            UnitEligibilityTable.Override = null;
            foreach (GroundUnit u in Object.FindObjectsByType<GroundUnit>(FindObjectsInactive.Include)) created.Add(u.gameObject);
            foreach (ResourceManager m in Object.FindObjectsByType<ResourceManager>(FindObjectsInactive.Include)) created.Add(m.gameObject);
            foreach (BuildingInstance b in Object.FindObjectsByType<BuildingInstance>(FindObjectsInactive.Include))
                if (b.transform.parent == null) created.Add(b.gameObject);
            foreach (Object o in created) if (o != null) Object.DestroyImmediate(o);
            created.Clear();
            CombatProjectiles.Clear();
            UnitRegistry.Clear();
            TroopGroups.Clear();
            TroopGroups.GroupLimitOverride = null;
            GroundNavigation.TestWorld = null;
            GroundNavigation.Invalidate();
        }

        /// <summary>Produced test tanks hold fire: hundreds of friendly tanks scanning each other only cost time here.</summary>
        private static void HoldFire(BaseUnitProduction line, GroundUnit unit) => unit.Weapon.enabled = false;

        protected BaseController NewBase(string type, float yaw = 0f, Vector3? position = null)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(FoundationDir + type + " Foundation.prefab");
            GameObject root = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
            created.Add(root);
            root.transform.position = position ?? new Vector3(300f * nextX, 0f, 0f);
            nextX++;
            root.transform.rotation = Quaternion.Euler(0f, yaw, 0f);
            root.transform.localScale = Vector3.one * 6.5f;
            BaseController c = root.AddComponent<BaseController>();
            c.InitializeIdentity("BASE_T_" + nextX, type + " Base");
            Assert.AreEqual(BaseConstruction.InitResult.Initialised, BaseConstruction.InitialiseBase(c, settings, null, out string e), e);
            c.SetOwner(BaseController.PlayerOwnerId);
            GroundNavigation.InvalidateObstacles();
            return c;
        }

        protected long Bal(ResourceType r) { Assert.IsTrue(resources.TryGetBalance(r, out long v)); return v; }

        protected void Grant(ResourceType r, long amount) =>
            Assert.IsTrue(resources.Ledger.TryAddAboveCapacity(r, amount, out ResourceTransactionResult result), result.ToString());

        /// <summary>Resources for <paramref name="n"/> Panzerkampfwagen 35(t) on top of the starting balances.</summary>
        protected void GrantTanks(int n)
        {
            Grant(ResourceType.Iron, 300000L * n);
            Grant(ResourceType.Aluminium, 15000L * n);
            Grant(ResourceType.Military, 12L * n);
            Grant(ResourceType.Fuel, 20L * n);
        }

        protected UnitDefinition TestTroop(string name, long ironCost, float seconds)
        {
            UnitDefinition d = Object.Instantiate(def);
            d.name = name;
            d.unitId = name.ToLowerInvariant().Replace(' ', '_');
            d.displayName = name;
            d.costs = new List<UnitCost> { new UnitCost(ResourceType.Iron, ironCost) };
            d.productionSeconds = seconds;
            created.Add(d);
            return d;
        }

        protected void AllowAtTank(params UnitDefinition[] units)
        {
            var table = ScriptableObject.CreateInstance<UnitEligibilityTable>();
            created.Add(table);
            foreach (UnitDefinition u in units)
                table.entries.Add(new UnitEligibilityTable.Entry { unit = u, eligibleBaseTypes = new List<TroopBaseType> { TroopBaseType.Tank } });
            UnitEligibilityTable.Override = table;
        }

        /// <summary>
        /// Combat Visuals Stage 2: shots are projectiles that apply their damage on arrival. Stops the shooters firing and
        /// steps until every shot in flight has landed (at most 5 s).
        /// </summary>
        protected static void LandInFlight(params GroundUnit[] shooters)
        {
            foreach (GroundUnit s in shooters) if (s != null) s.Weapon.enabled = false;
            for (int i = 0; i < 250 && CombatProjectiles.Active.Count > 0; i++) UnitSystemDriver.Tick(0.02f);
        }

        protected static void Run(float seconds, float step = 0.25f)
        {
            for (float t = 0f; t < seconds; t += step) UnitSystemDriver.Tick(step);
        }

        protected static void Queue(BaseController b, UnitDefinition d, int n)
        {
            for (int i = 0; i < n; i++) Assert.AreEqual(UnitProductionResult.Started, UnitProductionRules.TryStartOnLine(b, d), $"order {i + 1} of {n}");
        }

        protected static bool Settled(BaseUnitProduction line) =>
            line.Count == 0 || line.State == BaseUnitProduction.ProductionState.WaitingForCapacity ||
            line.State == BaseUnitProduction.ProductionState.WaitingForFormationSpace;

        /// <summary>
        /// Runs production and unit movement until every line is empty or settled (paused for capacity / waiting for
        /// formation space for several rounds). Returns the units deployed.
        /// </summary>
        protected static int Produce(params BaseUnitProduction[] lines)
        {
            int deployed = 0, settledRounds = 0;
            for (int guard = 0; guard < 100000 && settledRounds < 6; guard++)
            {
                int c = 0;
                foreach (BaseUnitProduction l in lines) c += l.Tick(Math.Max(0.5, l.CurrentRemainingSeconds));
                deployed += c;
                settledRounds = c == 0 && lines.All(Settled) ? settledRounds + 1 : 0;
                if (lines.All(l => l.Count == 0)) break;
                Run(1f);
            }

            return deployed;
        }

        /// <summary>True when no two points are closer than <paramref name="min"/> (grid-bucketed, linear time).</summary>
        protected static bool NoneCloser(IReadOnlyList<Vector3> points, float min, out string detail)
        {
            detail = null;
            var grid = new Dictionary<(int, int), List<int>>();
            for (int i = 0; i < points.Count; i++)
            {
                var key = (Mathf.FloorToInt(points[i].x / min), Mathf.FloorToInt(points[i].z / min));
                for (int dx = -1; dx <= 1; dx++)
                for (int dz = -1; dz <= 1; dz++)
                {
                    if (!grid.TryGetValue((key.Item1 + dx, key.Item2 + dz), out List<int> list)) continue;
                    foreach (int j in list)
                    {
                        Vector3 d = points[i] - points[j];
                        d.y = 0f;
                        if (d.magnitude < min) { detail = $"#{j} and #{i} are {d.magnitude:0.###} apart"; return false; }
                    }
                }

                if (!grid.TryGetValue(key, out List<int> own)) grid.Add(key, own = new List<int>());
                own.Add(i);
            }

            return true;
        }
    }
}
