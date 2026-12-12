using System.Collections.Generic;
using System.Linq;
using Ironveil.Economy;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Ironveil.Units.Tests
{
    /// <summary>
    /// ONE SHARED PRODUCTION QUEUE (user specification 2026-12-12): Flaks (all four levels) and every eligible troop
    /// share one queue and ONE capacity of 300 items per base; the APC / Conquest Truck never enter it. Verifies the
    /// specification's checks: only Flaks, only troops, a mix, exactly 300/300, item 301 refused, cancelling Flak and
    /// troop orders, completing mixed orders, capacity released exactly once, the exclusions, unchanged costs / times /
    /// boosts, rapid adds, and every base type.
    /// </summary>
    public class SharedProductionQueueTests : UnitTestFixture
    {
        private const string TruckPath = "Assets/Data/Units/WW2/Support Vehicles/Conquest Truck.asset";

        private static BaseProductionQueue Q(BaseController b) => ProductionQueueManager.GetQueue(b);
        private static int Used(BaseController b) => ProductionQueueManager.UsedUnits(b);

        /// <summary>A Tank base with full storage of the Flak materials and plenty of Gold.</summary>
        private BaseController RichBase(string type = "Tank")
        {
            BaseController b = NewBase(type);
            foreach (ResourceType r in new[] { ResourceType.Concrete, ResourceType.Iron, ResourceType.Aluminium })
            {
                resources.TryGetCapacity(r, out long cap);
                resources.TryGetBalance(r, out long bal);
                if (cap > bal) Grant(r, cap - bal);
            }

            Grant(ResourceType.Gold, 1000);
            return b;
        }

        /// <summary>A cheap troop (1 Iron) eligible at Tank bases, for capacity tests with hundreds of items.</summary>
        private UnitDefinition Cheap(string name = "Cheap Troop")
        {
            UnitDefinition d = TestTroop(name, 1, 10f);
            AllowAtTank(d);
            Grant(ResourceType.Iron, 1000);
            return d;
        }

        private static void FinishFlak(BaseController b)
        {
            BaseFlakConstruction c = BaseConstruction.GetConstructionQueue(b);
            Assert.IsNotNull(c.Current, "a Flak is building");
            c.Tick(c.Current.RemainingSeconds + 0.001);
        }

        // ------------------------------------------------------------ 1-5: Flaks, troops, a mix, 300/300, item 301

        [Test]
        public void OnlyFlaks_UseTheSharedCapacity()
        {
            BaseController b = RichBase();
            ProductionQueueManager.Pause(b);
            Assert.IsTrue(ProductionQueueManager.AddOrder(b, ProductionType.Flak, 120).Succeeded);
            Assert.AreEqual(120, Used(b));
            Assert.AreEqual(120, Q(b).UsedFlakUnits);
            Assert.AreEqual(0, Q(b).UsedTroopUnits);
        }

        [Test]
        public void OnlyTroops_UseTheSharedCapacity()
        {
            BaseController b = NewBase("Tank");
            UnitDefinition cheap = Cheap();
            ProductionQueueManager.Pause(b);
            Assert.AreEqual(ProductionQueueResult.Accepted, ProductionQueueManager.AddTroopOrder(b, cheap, 150).result);
            Assert.AreEqual(150, Used(b));
            Assert.AreEqual(0, Q(b).UsedFlakUnits);
            Assert.AreEqual(150, Q(b).UsedTroopUnits);
        }

        [Test]
        public void Mix_FlaksAndSeveralTroopTypes_Exactly300_Then301Refused_NothingCharged()
        {
            BaseController b = RichBase();
            UnitDefinition a = TestTroop("Troop A", 1, 10f), c = TestTroop("Troop C", 1, 20f);
            AllowAtTank(a, c);
            Grant(ResourceType.Iron, 1000);
            ProductionQueueManager.Pause(b);

            // The specification's example: 150 + 100 Flaks + 50 = 300.
            Assert.AreEqual(ProductionQueueResult.Accepted, ProductionQueueManager.AddTroopOrder(b, a, 150).result);
            Assert.IsTrue(ProductionQueueManager.AddOrder(b, ProductionType.Flak, 100).Succeeded);
            Assert.AreEqual(ProductionQueueResult.Accepted, ProductionQueueManager.AddTroopOrder(b, c, 50).result);
            Assert.AreEqual(300, Used(b), "150 + 100 Flaks + 50 = 300 / 300");
            Assert.AreEqual(100, Q(b).UsedFlakUnits);
            Assert.AreEqual(200, Q(b).UsedTroopUnits);
            Assert.AreEqual(0, Q(b).FreeUnits);

            // Item 301, of any kind, by any path: refused, nothing charged, nothing queued.
            long iron = Bal(ResourceType.Iron), gold = Bal(ResourceType.Gold);
            ProductionQueueOperation troop = ProductionQueueManager.AddTroopOrder(b, a, 1);
            Assert.AreEqual(ProductionQueueResult.QueueLimitReached, troop.result);
            Assert.AreEqual(UnitProductionResult.ProductionQueueFull, troop.troopStatus);
            Assert.AreEqual(ProductionQueueResult.QueueLimitReached, ProductionQueueManager.AddOrder(b, ProductionType.Flak, 1).result);
            Assert.AreEqual(ProductionQueueResult.QueueLimitReached, ProductionQueueManager.AddSingleFlak(b).result, "Box 2 path");
            int flakOrder = Q(b).Orders.First(o => o.type == ProductionType.Flak).id;
            Assert.AreEqual(ProductionQueueResult.QueueLimitReached, ProductionQueueManager.IncreaseOrder(b, flakOrder, 1).result);
            Assert.AreEqual(UnitProductionResult.ProductionQueueFull, ProductionQueueManager.EvaluateTroopAdd(b, a, 1, resources));
            Assert.AreEqual(iron, Bal(ResourceType.Iron), "nothing charged");
            Assert.AreEqual(gold, Bal(ResourceType.Gold), "no queue fee charged");
            Assert.AreEqual(300, Used(b));
        }

        [Test]
        public void AddingFlaksReducesTroopRoom_AndTroopsReduceFlakRoom()
        {
            BaseController b = RichBase();
            UnitDefinition cheap = Cheap();
            ProductionQueueManager.Pause(b);
            Assert.IsTrue(ProductionQueueManager.AddOrder(b, ProductionType.Flak, 250).Succeeded);
            Assert.AreEqual(ProductionQueueResult.QueueLimitReached, ProductionQueueManager.AddTroopOrder(b, cheap, 51).result, "only 50 places left");
            Assert.AreEqual(ProductionQueueResult.Accepted, ProductionQueueManager.AddTroopOrder(b, cheap, 50).result);
            Assert.AreEqual(300, Used(b));

            BaseController b2 = RichBase();
            ProductionQueueManager.Pause(b2);
            Assert.AreEqual(ProductionQueueResult.Accepted, ProductionQueueManager.AddTroopOrder(b2, cheap, 280).result);
            Assert.AreEqual(ProductionQueueResult.QueueLimitReached, ProductionQueueManager.AddOrder(b2, ProductionType.Flak, 21).result);
            Assert.IsTrue(ProductionQueueManager.AddOrder(b2, ProductionType.Flak, 20).Succeeded);
            Assert.AreEqual(300, Used(b2));
            Assert.AreEqual(300, Used(b), "each base has its own 300");
        }

        [Test]
        public void RapidAdds_NeverPast300_AccountingMatchesTheOrders()
        {
            BaseController b = RichBase();
            UnitDefinition cheap = Cheap();
            Grant(ResourceType.Gold, 10000);
            ProductionQueueManager.Pause(b);
            var rng = new System.Random(20261212);
            int accepted = 0;
            for (int i = 0; i < 400; i++)
            {
                int n = rng.Next(1, 40);
                ProductionQueueOperation op = rng.Next(2) == 0
                    ? ProductionQueueManager.AddOrder(b, ProductionType.Flak, n)
                    : ProductionQueueManager.AddTroopOrder(b, cheap, n);
                if (op.Succeeded) accepted += n;
                else Assert.AreEqual(ProductionQueueResult.QueueLimitReached, op.result, "only the limit refuses (" + op.result + ")");
                Assert.LessOrEqual(Used(b), ProductionQueueRules.MaxUnits, "never past 300");
                Assert.AreEqual(accepted, Used(b), "no duplicate or missing accounting");
            }

            Assert.AreEqual(accepted, Q(b).Orders.Sum(o => o.remaining));
            Assert.Greater(accepted, 290, "the queue filled up");

            // A stale view (two clicks made from the same picture) changes nothing the second time.
            BaseController b2 = RichBase();
            int shown = ProductionQueueManager.TroopsQueued(b2);
            Assert.AreEqual(ProductionQueueResult.Accepted, ProductionQueueManager.AddTroopOrder(b2, cheap, 5, shown).result);
            Assert.AreEqual(UnitProductionResult.StaleRequest, ProductionQueueManager.AddTroopOrder(b2, cheap, 5, shown).troopStatus);
            int usedShown = Used(b2);
            Assert.IsTrue(ProductionQueueManager.AddOrder(b2, ProductionType.Flak, 5, usedShown).Succeeded);
            Assert.AreEqual(ProductionQueueResult.QueueChanged, ProductionQueueManager.AddOrder(b2, ProductionType.Flak, 5, usedShown).result);
            Assert.AreEqual(10, Used(b2));
        }

        // ------------------------------------------------------------ 6-9: cancel, complete, capacity released

        [Test]
        public void CancelFlakOrder_ReleasesItsPlaces_RefundsTheQueueFee()
        {
            BaseController b = RichBase();
            UnitDefinition cheap = Cheap();
            ProductionQueueManager.Pause(b);
            ProductionQueueOperation flaks = ProductionQueueManager.AddOrder(b, ProductionType.Flak, 40);
            Assert.AreEqual(ProductionQueueResult.Accepted, ProductionQueueManager.AddTroopOrder(b, cheap, 260).result);
            Assert.AreEqual(300, Used(b));
            Assert.IsTrue(resources.TryGetCapacity(ResourceType.Gold, out long goldCap));
            Assert.IsTrue(resources.TrySpend(ResourceType.Gold, System.Math.Max(1, Bal(ResourceType.Gold) - goldCap + 100))); // room in the Gold storage for the refund
            long gold = Bal(ResourceType.Gold);
            ProductionQueueOperation cancel = ProductionQueueManager.RemoveOrder(b, flaks.orderId);
            Assert.AreEqual(ProductionQueueResult.Removed, cancel.result);
            Assert.AreEqual(gold + 4, Bal(ResourceType.Gold), "40 Flaks: their 4 Gold queue fee back (existing rule)");
            Assert.AreEqual(260, Used(b), "40 places released, once");
            Assert.AreEqual(ProductionQueueResult.Accepted, ProductionQueueManager.AddTroopOrder(b, cheap, 40).result, "the freed places take troops");
            Assert.AreEqual(300, Used(b));
        }

        [Test]
        public void CancelTroopOrder_ReleasesItsPlaces_RefundsThePriceInFull()
        {
            BaseController b = RichBase();
            ProductionQueueManager.Pause(b);
            GrantTanks(10);
            long iron = Bal(ResourceType.Iron), mil = Bal(ResourceType.Military);
            ProductionQueueOperation troops = ProductionQueueManager.AddTroopOrder(b, def, 10);
            Assert.AreEqual(ProductionQueueResult.Accepted, troops.result);
            Assert.IsTrue(ProductionQueueManager.AddOrder(b, ProductionType.Flak, 290).Succeeded);
            Assert.AreEqual(300, Used(b));

            ProductionQueueOperation cancel = ProductionQueueManager.RemoveOrder(b, troops.orderId);
            Assert.AreEqual(ProductionQueueResult.Removed, cancel.result);
            Assert.AreEqual(iron, Bal(ResourceType.Iron), "pending troops: full price back (existing rule)");
            Assert.AreEqual(mil, Bal(ResourceType.Military));
            Assert.AreEqual(290, Used(b));
            Assert.IsTrue(ProductionQueueManager.AddOrder(b, ProductionType.Flak, 10).Succeeded, "the freed places take Flaks");

            // Cancelling everything pending releases everything (nothing in production).
            ProductionQueueManager.CancelQueued(b);
            Assert.AreEqual(0, Used(b));
        }

        [Test]
        public void CancelItemInProduction_ReleasesOnePlace_NextItemStarts_90PercentRule()
        {
            BaseController b = RichBase();
            GrantTanks(2);
            Assert.AreEqual(ProductionQueueResult.Accepted, ProductionQueueManager.AddTroopOrder(b, def, 2).result);
            Assert.IsTrue(ProductionQueueManager.AddOrder(b, ProductionType.Flak, 3).Succeeded);
            BaseProductionQueue q = Q(b);
            Assert.AreEqual(ProductionType.Troop, q.ActiveType);
            Assert.AreEqual(5, Used(b), "1 troop in production + 1 troop + 3 Flaks pending");
            long iron = Bal(ResourceType.Iron);
            string token = q.ActiveCancelToken;
            ProductionQueueOperation op = ProductionQueueManager.CancelActive(b, token);
            Assert.AreEqual(ProductionQueueResult.Removed, op.result);
            // 2026-12-12 (no reservation): the next order STARTS at once and pays its own price, so it is subtracted here.
            Assert.AreEqual(iron + 300000L * 90 / 100 - 300000L, Bal(ResourceType.Iron), "90% of the materials (existing rule)");
            Assert.AreEqual(4, Used(b), "one place released");
            Assert.AreEqual(ProductionType.Troop, q.ActiveType, "the next item started");
            Assert.AreEqual(ProductionQueueResult.QueueChanged, ProductionQueueManager.CancelActive(b, token).result, "a repeated confirm cancels nothing");
            Assert.AreEqual(4, Used(b));
        }

        [Test]
        public void CompletingMixedOrders_ReleasesCapacity_OneItemAtATime()
        {
            BaseController b = RichBase();
            GrantTanks(2);
            Assert.IsTrue(ProductionQueueManager.AddOrder(b, ProductionType.Flak, 1).Succeeded);
            Assert.AreEqual(ProductionQueueResult.Accepted, ProductionQueueManager.AddTroopOrder(b, def, 2).result);
            ProductionQueueManager.Process(b);
            BaseProductionQueue q = Q(b);
            Assert.AreEqual(3, Used(b));
            Assert.AreEqual(ProductionType.Flak, q.ActiveType);

            FinishFlak(b);
            Assert.AreEqual(2, Used(b), "the finished Flak released its place");
            Assert.AreEqual(ProductionType.Troop, q.ActiveType);
            BaseUnitProduction line = UnitProductionRules.GetQueue(b);
            Assert.AreEqual(def.productionSeconds, line.CurrentRemainingSeconds, 0.01, "existing troop production time (minus the Flak's carried leftover)");

            Assert.AreEqual(1, line.Tick(line.CurrentRemainingSeconds));
            ProductionQueueManager.Process(b);
            Assert.AreEqual(1, Used(b), "the first troop released its place");
            line.Tick(line.CurrentRemainingSeconds);
            for (int i = 0; i < 40 && line.Count > 0; i++) { Run(1f); line.Tick(0.0); }
            ProductionQueueManager.Process(b);
            Assert.AreEqual(0, Used(b), "everything completed: the queue is empty");
            Assert.AreEqual(0, q.Orders.Count);
            Assert.IsFalse(q.HasActive);
        }

        // ------------------------------------------------------------ 10: APC / Conquest Truck excluded

        [Test]
        public void ApcAndConquestTruck_NeverUseTheSharedQueue()
        {
            UnitDefinition truck = AssetDatabase.LoadAssetAtPath<UnitDefinition>(TruckPath);
            Assert.IsNotNull(truck);
            Assert.IsFalse(ProductionQueueRules.UsesSharedQueue(truck), "Conquest Truck");
            UnitDefinition apc = TestTroop("APC", 1, 10f);
            Assert.AreEqual("apc", apc.unitId);
            Assert.IsFalse(ProductionQueueRules.UsesSharedQueue(apc), "APC (by unit ID)");
            UnitDefinition conquestRole = TestTroop("Other Conquest Vehicle", 1, 10f);
            conquestRole.supportRole = UnitSupportRole.BaseConquest;
            Assert.IsFalse(ProductionQueueRules.UsesSharedQueue(conquestRole), "any base-conquest vehicle");
            Assert.IsTrue(ProductionQueueRules.UsesSharedQueue(def), "an ordinary troop uses the queue");
            Assert.IsFalse(ProductionQueueRules.UsesSharedQueue(null));

            // Every other catalogued troop uses the shared queue.
            UnitCatalog catalog = Resources.Load<UnitCatalog>(UnitCatalog.ResourcePath);
            Assert.IsNotNull(catalog);
            var excluded = catalog.units.Where(u => u != null && !ProductionQueueRules.UsesSharedQueue(u)).Select(u => u.unitId).ToList();
            CollectionAssert.AreEqual(new[] { "conquesttruck" }, excluded, "only the Conquest Truck (the APC) is excluded");
        }

        [Test]
        public void DirectTroopLineStart_RefusesEveryQueueTroop_BeforeCharging_OnlyTheConquestTruckBypasses()
        {
            UnitCatalog catalog = Resources.Load<UnitCatalog>(UnitCatalog.ResourcePath);
            Assert.IsNotNull(catalog);
            List<UnitDefinition> units = catalog.units.Where(u => u != null).ToList();
            Assert.Greater(units.Count, 30, "the whole troop catalogue");
            BaseController b = RichBase();
            AllowAtTank(units.ToArray()); // eligible everywhere it is asked: only the shared-queue rule can refuse
            foreach (UnitDefinition u in units)
                foreach (UnitCost c in u.costs) Grant(c.resource, c.amount);

            int refused = 0;
            foreach (UnitDefinition u in units)
            {
                var before = System.Enum.GetValues(typeof(ResourceType)).Cast<ResourceType>()
                    .Where(r => resources.TryGetBalance(r, out _)).ToDictionary(r => r, Bal);
                BaseUnitProduction line = UnitProductionRules.GetQueue(b);
                int onLine = line != null ? line.Count : 0;
                UnitProductionResult result = UnitProductionRules.TryStart(b, u);
                if (u.unitId == "conquesttruck")
                {
                    Assert.AreEqual(UnitProductionResult.Started, result, "the Conquest Truck (the APC) keeps its direct production");
                    continue;
                }

                refused++;
                Assert.AreEqual(UnitProductionResult.UseSharedQueue, result, u.displayName + ": must go through the shared queue");
                foreach (KeyValuePair<ResourceType, long> kv in before)
                    Assert.AreEqual(kv.Value, Bal(kv.Key), u.displayName + ": nothing charged (" + kv.Key + ")");
                line = UnitProductionRules.GetQueue(b);
                Assert.AreEqual(onLine, line != null ? line.Count : 0, u.displayName + ": nothing put on the troop line");
            }

            Assert.AreEqual(units.Count - 1, refused, "every troop except the Conquest Truck");
            Assert.AreEqual(0, Used(b), "the shared queue is untouched");
        }

        /// <summary>
        /// Entry-point audit: a unit or a Flak is only ever created by its production line (UnitDeployment.TryDeploy from
        /// BaseUnitProduction, BaseFlakConstruction), and work reaches those lines only through these calls. Game code
        /// may use them only where listed, so nothing can bypass the shared 300-item capacity.
        /// </summary>
        [Test]
        public void EveryProductionEntryPoint_GoesThroughTheSharedQueue()
        {
            var allowed = new Dictionary<string, string[]>
            {
                // the shared queue's own hand-off of ONE already-counted item to the executors, and their definitions
                { ".Enqueue(", new[] { "Scripts/Construction/BaseConstruction.cs", "Scripts/Construction/FlakQueueAdapter.cs", "Scripts/Units/UnitProduction.cs" } },
                { "TryStartFlakConstruction(", new[] { "Scripts/Construction/BaseConstruction.cs", "Scripts/Construction/FlakQueueAdapter.cs" } },
                { "TryStartOnLine(", new[] { "Scripts/Units/UnitProduction.cs" } },
                // refuses every shared-queue troop itself; the menu calls it only for the Conquest Truck
                { "UnitProductionRules.TryStart(", new[] { "Scripts/BaseMenu/BaseMenuUnitProductionOption.cs" } },
            };
            string assets = Application.dataPath.Replace('\\', '/');
            var violations = new List<string>();
            int scanned = 0;
            foreach (string root in new[] { "Scripts", "WorldExplorer" })
            {
                string dir = System.IO.Path.Combine(assets, root);
                if (!System.IO.Directory.Exists(dir)) continue;
                foreach (string file in System.IO.Directory.GetFiles(dir, "*.cs", System.IO.SearchOption.AllDirectories))
                {
                    scanned++;
                    string rel = file.Replace('\\', '/').Substring(assets.Length + 1);
                    string[] lines = System.IO.File.ReadAllLines(file);
                    for (int i = 0; i < lines.Length; i++)
                    {
                        string code = lines[i].Trim();
                        if (code.StartsWith("//") || code.StartsWith("*")) continue;
                        int comment = code.IndexOf("//", System.StringComparison.Ordinal);
                        if (comment >= 0) code = code.Substring(0, comment);
                        foreach (KeyValuePair<string, string[]> rule in allowed)
                            if (code.Contains(rule.Key) && !rule.Value.Contains(rel))
                                violations.Add($"{rel}:{i + 1} calls {rule.Key}  ->  {lines[i].Trim()}");
                    }
                }
            }

            Assert.Greater(scanned, 100, "the game scripts were found");
            Assert.IsEmpty(violations, "production entry points outside the shared queue (route them through ProductionQueueManager):\n" + string.Join("\n", violations));

            // The menu's direct call is reached only for units that never use the shared queue.
            string menu = System.IO.File.ReadAllText(System.IO.Path.Combine(assets, "Scripts/BaseMenu/BaseMenuUnitProductionOption.cs"));
            int call = menu.IndexOf("UnitProductionRules.TryStart(", System.StringComparison.Ordinal);
            Assert.Greater(call, 0);
            int guard = menu.LastIndexOf("!ProductionQueueRules.UsesSharedQueue(definition)", call, System.StringComparison.Ordinal);
            Assert.Greater(guard, 0, "guarded by the exclusion rule");
            Assert.Less(call - guard, 400, "directly under it");
        }

        [Test]
        public void HoverAvailability_SaysQueueFull_At300_ExceptForTheConquestTruck()
        {
            UnitDefinition truck = AssetDatabase.LoadAssetAtPath<UnitDefinition>(TruckPath);
            BaseController b = RichBase();
            AllowAtTank(def, truck);
            foreach (UnitCost c in def.costs) Grant(c.resource, c.amount);
            foreach (UnitCost c in truck.costs) Grant(c.resource, c.amount);
            var rows = new List<KeyValuePair<string, string>>();
            string Availability(BaseMenuInfoPanel.Content content) => content.rows.Single(r => r.Key == "Availability").Value;
            string Troop(UnitDefinition u, int used) => Availability(BaseMenuUnitProductionOption.BuildContent(u,
                UnitProductionRules.Evaluate(b, u), resources, "Tank Base", b.BaseId, null, rows, UnitProductionRules.GetQueue(b), used));

            Assert.AreEqual(UnitProductionResult.Available, UnitProductionRules.Evaluate(b, def).status);
            Assert.AreEqual("Click to produce", Troop(def, 299));
            Assert.AreEqual("Queue full", Troop(def, 300), "a click would be refused: the hover says so");
            Assert.AreEqual("Click to produce", Troop(truck, 300), "the Conquest Truck never uses the shared queue");

            var config = ScriptableObject.CreateInstance<FlakBuildOptionConfig>();
            created.Add(config);
            var flak = new FlakConstructionQuote { status = FlakConstructionResult.Available };
            Assert.AreEqual("Click to build", Availability(BaseMenuFlakBuildOption.BuildContent(config, flak, "Tank Base", b.BaseId, null, rows, 299)));
            Assert.AreEqual("Queue full", Availability(BaseMenuFlakBuildOption.BuildContent(config, flak, "Tank Base", b.BaseId, null, rows, 300)));
            Assert.IsTrue(BaseMenuUnitProductionOption.SharedQueueFull(def, UnitProductionResult.Available, 300));
            Assert.IsFalse(BaseMenuUnitProductionOption.SharedQueueFull(def, UnitProductionResult.InsufficientResources, 300), "the more specific reason stays");
        }

        [Test]
        public void ConquestTruck_RefusedByTheSharedQueue_ProducedDirectly_EvenWhenTheQueueIsFull()
        {
            UnitDefinition truck = AssetDatabase.LoadAssetAtPath<UnitDefinition>(TruckPath);
            BaseController b = RichBase();
            AllowAtTank(truck);
            foreach (UnitCost c in truck.costs) Grant(c.resource, c.amount * 3);

            long iron = Bal(ResourceType.Iron);
            ProductionQueueOperation op = ProductionQueueManager.AddTroopOrder(b, truck, 1);
            Assert.AreEqual(ProductionQueueResult.ExcludedFromQueue, op.result, "never added to the shared queue");
            Assert.AreEqual(UnitProductionResult.NotInSharedQueue, op.troopStatus);
            Assert.AreEqual(iron, Bal(ResourceType.Iron), "nothing charged");
            Assert.AreEqual(0, Used(b));

            // Fill the shared queue; the truck's own direct production is unaffected and uses none of the 300 places.
            ProductionQueueManager.Pause(b);
            Assert.IsTrue(ProductionQueueManager.AddOrder(b, ProductionType.Flak, 300).Succeeded);
            var before = truck.costs.ToDictionary(c => c.resource, c => Bal(c.resource));
            Assert.AreEqual(UnitProductionResult.Started, UnitProductionRules.TryStart(b, truck));
            foreach (UnitCost c in truck.costs) Assert.AreEqual(before[c.resource] - c.amount, Bal(c.resource), "existing price: " + c.resource);
            Assert.AreEqual(300, Used(b), "the truck takes no shared place");
            BaseUnitProduction line = UnitProductionRules.GetQueue(b);
            Assert.AreEqual(truck.productionSeconds, line.QueueRemainingSeconds, 1e-6, "existing production time");
            Assert.IsNull(TroopQueueAdapter.OrderOf(Q(b).ActiveToken), "not tracked by the shared queue");
        }

        [Test]
        public void ConquestTruckOnTheLine_HoldsOnlyTroopOrders_FlaksKeepGoing()
        {
            UnitDefinition truck = AssetDatabase.LoadAssetAtPath<UnitDefinition>(TruckPath);
            BaseController b = RichBase();
            AllowAtTank(truck, def);
            foreach (UnitCost c in truck.costs) Grant(c.resource, c.amount);
            GrantTanks(1);
            Assert.AreEqual(UnitProductionResult.Started, UnitProductionRules.TryStart(b, truck));
            Assert.AreEqual(ProductionQueueResult.Accepted, ProductionQueueManager.AddTroopOrder(b, def, 1).result);
            Assert.IsTrue(ProductionQueueManager.AddOrder(b, ProductionType.Flak, 1).Succeeded);
            ProductionQueueManager.Process(b);
            BaseProductionQueue q = Q(b);
            Assert.IsTrue(q.HasActive, "the Flak behind the waiting troop starts");
            Assert.AreEqual(ProductionType.Flak, q.ActiveType);
            Assert.AreEqual(1, q.PendingTroops(), "the troop waits for the troop line (busy with the truck)");
            Assert.AreEqual(2, Used(b), "Flak in production + the pending troop; the truck uses no place");
        }

        // ------------------------------------------------------------ 11: costs, times, boosts unchanged

        [Test]
        public void CostsTimesAndHalfTime_Unchanged()
        {
            BaseController b = RichBase();
            GrantTanks(3);
            var before = def.costs.ToDictionary(c => c.resource, c => Bal(c.resource));
            long gold = Bal(ResourceType.Gold);
            Assert.AreEqual(ProductionQueueResult.Accepted, ProductionQueueManager.AddTroopOrder(b, def, 3).result);
            foreach (UnitCost c in def.costs) Assert.AreEqual(before[c.resource] - c.amount, Bal(c.resource), "troops: their unchanged price, paid by each one as it starts (one started, two wait)");
            Assert.AreEqual(gold, Bal(ResourceType.Gold), "troops: no queue fee");

            BaseUnitProduction line = UnitProductionRules.GetQueue(b);
            Assert.AreEqual(def.productionSeconds, line.CurrentRemainingSeconds, 1e-6, "troop production time");
            HalfTimeBuildQuote half = HalfTimeBuilds.Evaluate(b, resources);
            Assert.AreEqual(HalfTimeBuildResult.Available, half.status);
            Assert.AreEqual(HalfTimeBuildRules.GoldCost(def.productionSeconds), half.goldCost, "existing Half-Time price table");
            Assert.AreEqual(HalfTimeBuildResult.Accelerated, HalfTimeBuilds.TryAccelerate(b, resources));
            Assert.AreEqual(def.productionSeconds * 0.5, line.CurrentRemainingSeconds, 1e-6, "Half Time halves the item in production");

            // Flaks: the queue fee (1 Gold per 10) when added; the Flak's own price when it starts.
            BaseController f = RichBase();
            ProductionQueueManager.Pause(f);
            gold = Bal(ResourceType.Gold);
            Assert.AreEqual(2, ProductionQueueManager.AddOrder(f, ProductionType.Flak, 11).feeCharged);
            Assert.AreEqual(gold - 2, Bal(ResourceType.Gold));
            FlakConstructionQuote quote = BaseConstruction.EvaluateFlakConstruction(f);
            long concrete = Bal(ResourceType.Concrete);
            ProductionQueueManager.Resume(f);
            Assert.AreEqual(ProductionType.Flak, Q(f).ActiveType);
            Assert.AreEqual(concrete - quote.cost.concrete, Bal(ResourceType.Concrete), "the existing Flak price, charged when it starts");
            Assert.IsTrue(FlakConstructionRules.TryGetCost(quote.flakNumber, out FlakConstructionCost table));
            Assert.AreEqual(table.durationSeconds, BaseConstruction.GetConstructionQueue(f).Current.RemainingSeconds, 1e-6, "existing Flak time");
        }

        // ------------------------------------------------------------ 12: every base type

        [Test]
        public void EveryBaseType_OneSharedCapacity_EligibilityUnchanged()
        {
            UnitEligibilityTable table = UnitEligibilityTable.Current;
            Assert.IsNotNull(table);
            UnitCatalog catalog = Resources.Load<UnitCatalog>(UnitCatalog.ResourcePath);
            string[] types = { "Tank", "Air", "Heli", "Naval", "Rail", "Air Naval", "Air Rail", "Heli Naval", "Heli Rail" };
            foreach (string type in types)
            {
                BaseController b = RichBase(type);
                ProductionQueueManager.Pause(b);
                Assert.IsTrue(ProductionQueueManager.AddOrder(b, ProductionType.Flak, 299).Succeeded, type + ": Flaks queue at every base type");
                int eligible = 0;
                foreach (UnitDefinition u in catalog.units.Where(u => u != null && u.CanBeProduced && ProductionQueueRules.UsesSharedQueue(u)))
                {
                    foreach (UnitCost c in u.costs) Grant(c.resource, c.amount);
                    UnitProductionResult verdict = ProductionQueueManager.EvaluateTroopAdd(b, u, 1, resources);
                    bool allowed = UnitProductionRules.IsBaseTypeAllowed(b, u);
                    if (!allowed)
                    {
                        Assert.IsTrue(verdict == UnitProductionResult.BaseTypeNotAllowed || verdict == UnitProductionResult.ProductionRulesUndecided,
                            $"{type}: {u.displayName} keeps its base-type restriction ({verdict})");
                        continue;
                    }

                    eligible++;
                    Assert.IsTrue(verdict == UnitProductionResult.Available || verdict == UnitProductionResult.StorageInsufficient,
                        $"{type}: {u.displayName} fits the one free place ({verdict})");
                    if (verdict == UnitProductionResult.Available)
                        Assert.AreEqual(UnitProductionResult.ProductionQueueFull, ProductionQueueManager.EvaluateTroopAdd(b, u, 2, resources),
                            $"{type}: {u.displayName} x 2 exceeds the shared capacity");
                }

                Debug.Log($"[SharedProductionQueueTests] {type}: {eligible} queueable troop types, shared capacity {Used(b)} / 300");
                Assert.AreEqual(299, Used(b));
                ProductionQueueManager.CancelQueued(b);
                Assert.AreEqual(0, Used(b), type + ": all places released");
            }
        }
    }
}
