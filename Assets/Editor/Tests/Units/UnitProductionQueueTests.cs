using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using Ironveil.Economy;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Ironveil.Units.Tests
{
    /// <summary>
    /// The troop production queue has NO size limit (user decision 2026-12-03, every troop type): a base queues as many
    /// units as the player can pay for, each charged in full when added; orders complete one at a time in FIFO order;
    /// the menu shows the whole queue; large queues stay O(1) per query; group capacity (UnitGroupSettings, 5) is
    /// separate and never limits production.
    /// </summary>
    public class UnitProductionQueueTests
    {
        private const string ConfigPath = "Assets/Data/Economy/HomeBaseResourceConfig.asset";
        private const string DefinitionPath = "Assets/Data/Units/WW2/Light Tanks/Panzerkampfwagen 35t.asset";
        private const string FoundationDir = "Assets/Prefabs/BaseFoundations/";

        private readonly List<Object> created = new List<Object>();
        private ConstructionSettings settings;
        private ResourceManager resources;
        private UnitDefinition def;
        private int nextX;

        [SetUp]
        public void SetUp()
        {
            settings = Resources.Load<ConstructionSettings>(ConstructionSettings.ResourcePath);
            def = AssetDatabase.LoadAssetAtPath<UnitDefinition>(DefinitionPath);
            Assert.IsNotNull(def);
            UnitRegistry.Clear();
            UnitEligibilityTable.Override = null;
            // Edit mode has no terrain and no Home Base: a flat test world, and the Home Base Group Limit (9 x 5 = 45 troops).
            GroundNavigation.TestWorld = new GroundNavigation.TestWorldOverride();
            GroundNavigation.Invalidate();
            TroopGroups.Clear();
            TroopGroups.GroupLimitOverride = PlayerLimitRules.HomeBaseGroupLimit;
            nextX = 0;
            resources = ResourceManager.GetOrCreate();
            created.Add(resources.gameObject);
            Assert.IsTrue(resources.Initialize(AssetDatabase.LoadAssetAtPath<HomeBaseResourceConfig>(ConfigPath)), resources.LastError);
        }

        [TearDown]
        public void TearDown()
        {
            UnitEligibilityTable.Override = null;
            foreach (GroundUnit u in Object.FindObjectsByType<GroundUnit>(FindObjectsInactive.Include)) created.Add(u.gameObject);
            foreach (ResourceManager m in Object.FindObjectsByType<ResourceManager>(FindObjectsInactive.Include)) created.Add(m.gameObject);
            foreach (BuildingInstance b in Object.FindObjectsByType<BuildingInstance>(FindObjectsInactive.Include))
                if (b.transform.parent == null) created.Add(b.gameObject);
            foreach (Object o in created) if (o != null) Object.DestroyImmediate(o);
            created.Clear();
            UnitRegistry.Clear();
            TroopGroups.Clear();
            TroopGroups.GroupLimitOverride = null;
            GroundNavigation.TestWorld = null;
            GroundNavigation.Invalidate();
        }

        // ------------------------------------------------------------ helpers

        private BaseController NewBase(string type)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(FoundationDir + type + " Foundation.prefab");
            GameObject root = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
            created.Add(root);
            root.transform.position = new Vector3(120f * nextX++, 0f, 0f);
            root.transform.localScale = Vector3.one * 6.5f;
            BaseController c = root.AddComponent<BaseController>();
            c.InitializeIdentity("BASE_Q_" + nextX, type + " Base");
            Assert.AreEqual(BaseConstruction.InitResult.Initialised, BaseConstruction.InitialiseBase(c, settings, null, out string e), e);
            c.SetOwner(BaseController.PlayerOwnerId);
            return c;
        }

        private long Bal(ResourceType r) { Assert.IsTrue(resources.TryGetBalance(r, out long v)); return v; }

        private void Grant(ResourceType r, long amount) =>
            Assert.IsTrue(resources.Ledger.TryAddAboveCapacity(r, amount, out ResourceTransactionResult result), result.ToString());

        /// <summary>A further troop type (same model, its own identity, cost and time), eligible at Tank bases.</summary>
        private UnitDefinition TestTroop(string name, long ironCost, float seconds)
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

        private void AllowAtTank(params UnitDefinition[] units)
        {
            var table = ScriptableObject.CreateInstance<UnitEligibilityTable>();
            created.Add(table);
            foreach (UnitDefinition u in units)
                table.entries.Add(new UnitEligibilityTable.Entry { unit = u, eligibleBaseTypes = new List<TroopBaseType> { TroopBaseType.Tank } });
            UnitEligibilityTable.Override = table;
        }

        private static void Run(float seconds, float step = 0.05f)
        {
            for (float t = 0f; t < seconds; t += step) UnitSystemDriver.Tick(step);
        }

        // ------------------------------------------------------------ the only limit: the shared queue (2026-12-12)

        [Test]
        public void OnlyTheSharedQueueLimits_TheProductionLineHasNoCapOfItsOwn()
        {
            // The troop line (UnitProductionRules) has no maximum of its own; the one limit is the shared Flak + troop
            // production queue (ProductionQueueRules.MaxUnits), reported as ProductionQueueFull.
            foreach (FieldInfo f in typeof(UnitProductionRules).GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static))
                StringAssert.DoesNotContain("max", f.Name.ToLowerInvariant(), "no maximum constant on the production rules: " + f.Name);
            foreach (UnitProductionResult r in Enum.GetValues(typeof(UnitProductionResult)))
            {
                var q = new UnitProductionQuote { status = r, missing = new List<KeyValuePair<ResourceType, long>>(), exceedsStorage = new List<KeyValuePair<ResourceType, long>>() };
                bool full = BaseMenuUnitProductionOption.StatusText(q).ToLowerInvariant().Contains("queue full");
                Assert.AreEqual(r == UnitProductionResult.ProductionQueueFull, full, r + ": only the shared-queue result says the queue is full");
            }

            var fullQuote = new UnitProductionQuote { status = UnitProductionResult.ProductionQueueFull };
            StringAssert.Contains("share one queue of 300", BaseMenuUnitProductionOption.StatusText(fullQuote));
            Assert.AreEqual("Queue full", BaseMenuUnitProductionOption.AvailabilityText(fullQuote));
        }

        [Test]
        public void ThreeHundredTanks_QueueAtOneBase_EachChargedInFullWhenAdded()
        {
            const int n = 300;
            Grant(ResourceType.Iron, 300000L * n);
            Grant(ResourceType.Aluminium, 15000L * n);
            Grant(ResourceType.Military, 12L * n);
            Grant(ResourceType.Fuel, 20L * n);
            BaseController b = NewBase("Tank");
            long iron = Bal(ResourceType.Iron), al = Bal(ResourceType.Aluminium), mp = Bal(ResourceType.Military), fuel = Bal(ResourceType.Fuel);

            for (int i = 0; i < n; i++)
            {
                Assert.AreEqual(UnitProductionResult.Started, UnitProductionRules.TryStartOnLine(b, def, expectedQueued: i), "order " + (i + 1));
                Assert.AreEqual(iron - 300000L * (i + 1), Bal(ResourceType.Iron), "charged when added, order " + (i + 1));
            }

            Assert.AreEqual(al - 15000L * n, Bal(ResourceType.Aluminium));
            Assert.AreEqual(mp - 12L * n, Bal(ResourceType.Military));
            Assert.AreEqual(fuel - 20L * n, Bal(ResourceType.Fuel));

            BaseUnitProduction queue = UnitProductionRules.GetQueue(b);
            Assert.AreEqual(n, queue.Count);
            Assert.AreEqual(n, queue.CountOf(def));
            Assert.AreEqual(55.0 * n, queue.QueueRemainingSeconds, 1e-6);
            Assert.AreEqual(1, queue.BatchCount);
            Assert.AreEqual(n, queue.GetBatch(0).count);
            CollectionAssert.AreEqual(Enumerable.Range(1, n).ToArray(), queue.Queue.Select(o => o.Number).ToArray(), "FIFO numbering");

            UnitProductionQuote q = UnitProductionRules.Evaluate(b, def);
            Assert.AreEqual(UnitProductionResult.Available, q.status, "still available: only resources can stop the player");
            Assert.AreEqual(n, q.queuedCount);
            Assert.AreEqual(55.0 * n, q.queueRemainingSeconds, 1e-6);

            queue.Tick(10.0);
            Assert.AreEqual(55.0 * n - 10.0, queue.QueueRemainingSeconds, 1e-6, "only the head progresses");
            Assert.AreEqual(n, queue.CancelAll());
            Assert.AreEqual(0, queue.Count);
            Assert.AreEqual(0.0, queue.QueueRemainingSeconds);
            Assert.AreEqual(0, queue.BatchCount);
            Assert.AreEqual(0, queue.CountOf(def));
        }

        [Test]
        public void Queueing_StopsOnlyWhenResourcesRunOut()
        {
            Grant(ResourceType.Iron, 300000L * 50);
            Grant(ResourceType.Aluminium, 15000L * 50);
            Grant(ResourceType.Military, 12L * 50);
            Grant(ResourceType.Fuel, 1000);
            Assert.IsTrue(resources.TrySpend(ResourceType.Fuel, Bal(ResourceType.Fuel) - (20 * 17 + 5), out _), "Fuel for exactly 17 tanks");
            BaseController b = NewBase("Tank");
            int started = 0;
            while (UnitProductionRules.TryStartOnLine(b, def) == UnitProductionResult.Started) started++;
            Assert.AreEqual(17, started);
            Assert.AreEqual(UnitProductionResult.InsufficientResources, UnitProductionRules.Evaluate(b, def).status);
            Assert.AreEqual(5, Bal(ResourceType.Fuel), "the refused order charged nothing");
            Assert.AreEqual(17, UnitProductionRules.GetQueue(b).Count);
        }

        // ------------------------------------------------------------ FIFO, every troop type

        [Test]
        public void MixedTroopTypes_ShareOneFifoQueue_AndDeployOneByOneInOrder()
        {
            UnitDefinition a = TestTroop("Test Troop A", 10, 5f);
            UnitDefinition c = TestTroop("Test Troop B", 10, 7f);
            AllowAtTank(a, c);
            BaseController b = NewBase("Tank");
            UnitDefinition[] order = { a, a, c, a };
            foreach (UnitDefinition d in order) Assert.AreEqual(UnitProductionResult.Started, UnitProductionRules.TryStartOnLine(b, d));

            BaseUnitProduction queue = UnitProductionRules.GetQueue(b);
            Assert.AreEqual(3, queue.BatchCount);
            Assert.AreEqual((a, 2), (queue.GetBatch(0).definition, queue.GetBatch(0).count));
            Assert.AreEqual((c, 1), (queue.GetBatch(1).definition, queue.GetBatch(1).count));
            Assert.AreEqual((a, 1), (queue.GetBatch(2).definition, queue.GetBatch(2).count));
            Assert.AreEqual(3, queue.CountOf(a));
            Assert.AreEqual(1, queue.CountOf(c));
            Assert.AreEqual(5 + 5 + 7 + 5, queue.QueueRemainingSeconds, 1e-9);

            var produced = new List<UnitDefinition>();
            void OnProduced(BaseUnitProduction q, GroundUnit u) { if (q == queue) produced.Add(u.Definition); }
            BaseUnitProduction.UnitProduced += OnProduced;
            try
            {
                for (int i = 0; i < order.Length; i++)
                {
                    Assert.AreEqual(1, queue.Tick(queue.CurrentRemainingSeconds), "one unit per completed timer, order " + (i + 1));
                    Assert.AreEqual(order.Length - i - 1, queue.Count);
                    Run(4f); // the unit drives out and clears the gate for the next one
                }
            }
            finally
            {
                BaseUnitProduction.UnitProduced -= OnProduced;
            }

            CollectionAssert.AreEqual(order, produced, "FIFO across troop types");
            Assert.AreEqual(4, UnitRegistry.Count, "deployed individually");
            Assert.AreEqual(0, queue.BatchCount);
            Assert.AreEqual(0, queue.CountOf(a));
        }

        [Test]
        public void TimerCarryOver_NeverSkipsTheGate_OneDeploymentPerClearGate()
        {
            UnitDefinition a = TestTroop("Test Troop A", 10, 5f);
            AllowAtTank(a);
            BaseController b = NewBase("Tank");
            for (int i = 0; i < 3; i++) Assert.AreEqual(UnitProductionResult.Started, UnitProductionRules.TryStartOnLine(b, a));
            BaseUnitProduction queue = UnitProductionRules.GetQueue(b);
            Assert.AreEqual(1, queue.Tick(15.0), "a long frame finishes every timer but only one unit fits on the gate");
            Assert.AreEqual(2, queue.Count);
            Assert.AreEqual(0.0, queue.CurrentRemainingSeconds, 1e-9, "the next order is ready and waits for the gate");
            Run(4f);
            Assert.AreEqual(1, queue.Tick(0.0));
        }

        // ------------------------------------------------------------ performance

        [Test]
        public void FiveThousandOrders_AddQueryAndCancel_StayFast()
        {
            const int n = 5000;
            UnitDefinition a = TestTroop("Test Troop A", 1, 55f);
            UnitDefinition c = TestTroop("Test Troop B", 1, 30f);
            AllowAtTank(a, c);
            BaseController b = NewBase("Tank");
            long iron = Bal(ResourceType.Iron);

            var watch = Stopwatch.StartNew();
            for (int i = 0; i < n; i++) Assert.AreEqual(UnitProductionResult.Started, UnitProductionRules.TryStartOnLine(b, i % 1000 == 999 ? c : a));
            long addMs = watch.ElapsedMilliseconds;

            BaseUnitProduction queue = UnitProductionRules.GetQueue(b);
            Assert.AreEqual(n, queue.Count);
            Assert.AreEqual(iron - n, Bal(ResourceType.Iron));
            Assert.AreEqual(5, queue.CountOf(c));
            Assert.AreEqual(n - 5, queue.CountOf(a));
            Assert.AreEqual(10, queue.BatchCount, "A x999, B, A x999, B, ...");
            Assert.AreEqual((n - 5) * 55.0 + 5 * 30.0, queue.QueueRemainingSeconds, 1e-6);

            watch.Restart();
            double sink = 0;
            for (int i = 0; i < 20000; i++)
            {
                sink += queue.QueueRemainingSeconds + queue.CountOf(a) + queue.Count + queue.CurrentRemainingSeconds;
                if (i % 20 == 0) sink += UnitProductionRules.Evaluate(b, a).queuedCount; // the menu's per-frame evaluation
            }

            long queryMs = watch.ElapsedMilliseconds;
            string label = BaseMenuUnitProductionOption.QueueOrderText(queue);
            Assert.Greater(sink, 0);

            watch.Restart();
            Assert.AreEqual(n, queue.CancelAll());
            long cancelMs = watch.ElapsedMilliseconds;
            Assert.AreEqual(iron, Bal(ResourceType.Iron), "every order refunded");

            UnityEngine.Debug.Log($"[UnitProductionQueueTests] {n} orders: add {addMs} ms, 20,000 queries {queryMs} ms, cancel {cancelMs} ms");
            Assert.Less(addMs, 3000, "adding orders");
            Assert.Less(queryMs, 1000, "per-frame queries do not scale with the queue");
            Assert.Less(cancelMs, 3000, "cancelling");
            StringAssert.Contains("+5 more batches, 2,001 units", label);
        }

        // ------------------------------------------------------------ menu

        [Test]
        public void Menu_ShowsTheWholeQueue_WithoutAnyMaximum()
        {
            UnitDefinition c = TestTroop("Test Troop B", 1, 30f);
            AllowAtTank(def, c);
            Grant(ResourceType.Iron, 300000L * 300);
            Grant(ResourceType.Aluminium, 15000L * 300);
            Grant(ResourceType.Military, 12L * 300);
            Grant(ResourceType.Fuel, 20L * 300);
            BaseController b = NewBase("Tank");
            for (int i = 0; i < 300; i++) Assert.AreEqual(UnitProductionResult.Started, UnitProductionRules.TryStartOnLine(b, def));
            BaseUnitProduction queue = UnitProductionRules.GetQueue(b);

            Assert.AreEqual("0:55  +299", BaseMenuUnitProductionOption.ProgressLabel(queue.CurrentRemainingSeconds, queue.Count - 1));
            Assert.AreEqual("0:42  +1,299", BaseMenuUnitProductionOption.ProgressLabel(41.2, 1299));
            Assert.AreEqual("300 × Panzerkampfwagen 35(t)", BaseMenuUnitProductionOption.QueueOrderText(queue));

            var rows = new List<KeyValuePair<string, string>>();
            BaseMenuInfoPanel.Content content = BaseMenuUnitProductionOption.BuildContent(def, UnitProductionRules.Evaluate(b, def), resources, "Tank Base", b.BaseId, null, rows, queue);
            string Row(string key) => content.rows.Single(r => r.Key == key).Value;
            Assert.AreEqual("Panzerkampfwagen 35(t): 55s left", Row("In production"));
            Assert.AreEqual("300 units, all done in 4h 35m 00s", Row("Queue"), "300 x 55 s");
            Assert.AreEqual("300 × Panzerkampfwagen 35(t)", Row("Queue order"));
            Assert.AreEqual("Click to produce", Row("Availability"), "a long queue never blocks production");
            Assert.IsFalse(content.rows.Any(r => r.Key == "Of this unit"), "only shown when other types are queued");

            Assert.AreEqual(UnitProductionResult.Started, UnitProductionRules.TryStartOnLine(b, c));
            content = BaseMenuUnitProductionOption.BuildContent(def, UnitProductionRules.Evaluate(b, def), resources, "Tank Base", b.BaseId, null, rows, queue);
            Assert.AreEqual("301 units, all done in 4h 35m 30s", Row("Queue"));
            Assert.AreEqual("300", Row("Of this unit"));
            Assert.AreEqual("1. 300 × Panzerkampfwagen 35(t)\n2. 1 × Test Troop B", Row("Queue order"));
        }

        // ------------------------------------------------------------ group capacity is separate

        [Test]
        public void GroupCapacity_IsFive_Configurable_AndNeverLimitsProduction()
        {
            UnitGroupSettings asset = Resources.Load<UnitGroupSettings>(UnitGroupSettings.ResourcePath);
            Assert.IsNotNull(asset, "Resources/IronveilUnitGroupSettings");
            Assert.AreSame(asset, UnitGroupSettings.Current);
            Assert.AreEqual(5, asset.unitsPerGroup, "initially 5 tanks per group");

            UnitDefinition a = TestTroop("Test Troop A", 1, 5f);
            AllowAtTank(a);
            BaseController b = NewBase("Tank");
            int saved = asset.unitsPerGroup;
            try
            {
                foreach (int capacity in new[] { 1, 5 })
                {
                    asset.unitsPerGroup = capacity;
                    for (int i = 0; i < 12; i++) Assert.AreEqual(UnitProductionResult.Started, UnitProductionRules.TryStartOnLine(b, a), $"group capacity {capacity}, order {i + 1}");
                }
            }
            finally
            {
                asset.unitsPerGroup = saved;
            }

            Assert.AreEqual(24, UnitProductionRules.GetQueue(b).Count, "the queue ignores group capacity");
        }
    }
}
