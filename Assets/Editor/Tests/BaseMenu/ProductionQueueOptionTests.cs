using System.Collections.Generic;
using System.Linq;
using Ironveil.Economy;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace Ironveil.BaseMenu.Tests
{
    /// <summary>
    /// Row 1 Box 10: the option config, the pure cell / hover / status texts, and the docked window driven through its
    /// real uGUI buttons (Button.onClick) on a test canvas, with a real Tank foundation and the project ledger.
    /// </summary>
    public class ProductionQueueOptionTests
    {
        private const string ConfigPath = "Assets/Data/Economy/HomeBaseResourceConfig.asset";
        private readonly List<Object> _created = new List<Object>();
        private ConstructionSettings _settings;
        private ResourceManager _resources;
        private ProductionQueueOptionConfig _config;
        private BaseMenuProductionQueueWindow _window;

        [SetUp]
        public void SetUp()
        {
            _settings = Resources.Load<ConstructionSettings>(ConstructionSettings.ResourcePath);
            _resources = ResourceManager.GetOrCreate();
            _created.Add(_resources.gameObject);
            Assert.IsTrue(_resources.Initialize(AssetDatabase.LoadAssetAtPath<HomeBaseResourceConfig>(ConfigPath)), _resources.LastError);
            _config = Object.Instantiate(Resources.Load<ProductionQueueOptionConfig>(ProductionQueueOptionConfig.ResourcePath));
            _config.clickGuardSeconds = 0f; // tests click faster than a player
            _created.Add(_config);
            var canvasGo = new GameObject("Test Canvas", typeof(RectTransform), typeof(Canvas));
            _created.Add(canvasGo);
            _window = new BaseMenuProductionQueueWindow(canvasGo.transform, _config);
        }

        [TearDown]
        public void TearDown()
        {
            _window?.Destroy();
            foreach (ResourceManager m in Object.FindObjectsByType<ResourceManager>(FindObjectsInactive.Include)) _created.Add(m.gameObject);
            foreach (Object o in _created) if (o != null) Object.DestroyImmediate(o);
            _created.Clear();
        }

        private BaseController NewBase(string id, string owner = BaseController.PlayerOwnerId)
        {
            GameObject root = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/BaseFoundations/Tank Foundation.prefab"));
            _created.Add(root);
            root.transform.localScale = Vector3.one * 6.5f;
            BaseController c = root.AddComponent<BaseController>();
            c.InitializeIdentity(id, "Tank Base");
            Assert.AreEqual(BaseConstruction.InitResult.Initialised, BaseConstruction.InitialiseBase(c, _settings, null, out string e), e);
            c.SetOwner(owner);
            return c;
        }

        private long Gold() { Assert.IsTrue(_resources.TryGetBalance(ResourceType.Gold, out long g)); return g; }

        private static void Click(Button b)
        {
            Assert.IsTrue(b.interactable, b.name + " should be clickable");
            b.onClick.Invoke();
        }

        // ------------------------------------------------------------ config / cell

        [Test]
        public void Config_Box10_Row1Column9_ArtworkPendingQueuePng()
        {
            ProductionQueueOptionConfig c = Resources.Load<ProductionQueueOptionConfig>(ProductionQueueOptionConfig.ResourcePath);
            Assert.IsNotNull(c);
            Assert.AreEqual(0, c.row);
            Assert.AreEqual(9, c.column, "Box 10 = the last cell of Row 1");
            Assert.AreEqual("PRODUCTION QUEUE", c.placeholderLabel);
            if (c.artwork != null) StringAssert.EndsWith("IRONVEIL/UI/Queue/Queue.png", AssetDatabase.GetAssetPath(c.artwork), "only the user-provided Queue.png");
            else Assert.IsFalse(System.IO.File.Exists("Assets/IRONVEIL/UI/Queue/Queue.png"), "no artwork wired: Queue.png not imported (source missing)");

            // Boxes 1-9 keep their cells.
            Assert.AreEqual(0, Resources.Load<FlakUpgradeOptionConfig>(FlakUpgradeOptionConfig.ResourcePath).column);
            Assert.AreEqual(1, Resources.Load<FlakBuildOptionConfig>(FlakBuildOptionConfig.ResourcePath).column);
            int col = 2;
            foreach (BuildingType t in BuildingUpgradeRules.UpgradableTypes)
                Assert.AreEqual(col++, Resources.Load<BuildingUpgradeOptionConfig>(BuildingUpgradeOptionConfig.ResourcePathFor(t)).column);
            foreach (BuildingType t in BuildingUpgradeRules.MaxUpgradeTypes)
                Assert.AreEqual(col++, Resources.Load<BuildingUpgradeOptionConfig>(BuildingUpgradeOptionConfig.ResourcePathFor(t, BuildingUpgradeMode.Max)).column);
            Assert.AreEqual(9, col);
        }

        [Test]
        public void CellAndHoverTexts()
        {
            BaseController b = NewBase("BASE_TANK_001");
            Assert.AreEqual("0 / 300  EMPTY", BaseMenuProductionQueueOption.CellSummary(b, null));
            ProductionQueueManager.Pause(b);
            ProductionQueueManager.AddOrder(b, ProductionType.Flak, 125, _resources);
            ProductionQueueManager.Process(b);
            Assert.AreEqual("125 / 300  PAUSED", BaseMenuProductionQueueOption.CellSummary(b, ProductionQueueManager.GetQueue(b)));
            var rows = new List<KeyValuePair<string, string>>();
            BaseMenuInfoPanel.Content content = BaseMenuProductionQueueOption.BuildContent(_config, b, ProductionQueueManager.GetQueue(b), rows);
            Assert.AreEqual("PRODUCTION QUEUE", content.title);
            Assert.AreEqual("125 / 300 (Flaks + troops, shared)", rows.First(r => r.Key == "Capacity").Value);
            Assert.AreEqual("125", rows.First(r => r.Key == "Flaks").Value);
            Assert.AreEqual("0", rows.First(r => r.Key == "Troops").Value);
            Assert.AreEqual("MANUALLY PAUSED", rows.First(r => r.Key == "Status").Value);
            Assert.IsFalse(rows.Any(r => r.Key == "Production"), "no 'troops coming soon' row: troops share the queue");

            BaseController enemy = NewBase("BASE_TANK_002", "ENEMY_1");
            StringAssert.EndsWith("NOT YOURS", BaseMenuProductionQueueOption.CellSummary(enemy, null));
            Assert.AreEqual("NOT YOURS", BaseMenuProductionQueueOption.CellState(enemy, null));
            Assert.AreEqual("0 / 300", BaseMenuProductionQueueOption.CellCapacity(null));
        }

        [Test]
        public void StatusLines_DistinguishEveryState()
        {
            BaseController b = NewBase("BASE_TANK_001");
            Assert.AreEqual("QUEUE EMPTY", BaseMenuProductionQueueWindow.StatusLine(b, null));
            BaseController neutral = NewBase("BASE_TANK_002", BaseController.NeutralOwnerId);
            Assert.AreEqual("NOT YOUR BASE", BaseMenuProductionQueueWindow.StatusLine(neutral, null));

            ProductionQueueManager.AddOrder(b, ProductionType.Flak, 3, _resources);
            Assert.AreEqual(ProductionQueueState.Running, ProductionQueueManager.Process(b));
            Assert.AreEqual("RUNNING", BaseMenuProductionQueueWindow.StatusLine(b, ProductionQueueManager.GetQueue(b)));
            ProductionQueueManager.Pause(b);
            Assert.AreEqual("MANUALLY PAUSED", BaseMenuProductionQueueWindow.StatusLine(b, ProductionQueueManager.GetQueue(b)));
            ProductionQueueManager.Resume(b);

            BaseController box2 = NewBase("BASE_TANK_003");
            Assert.AreEqual(FlakConstructionResult.Started, BaseConstruction.TryStartFlakConstruction(box2));
            ProductionQueueManager.AddOrder(box2, ProductionType.Flak, 1, _resources);
            ProductionQueueManager.Process(box2);
            Assert.AreEqual("WAITING FOR EXISTING CONSTRUCTION", BaseMenuProductionQueueWindow.StatusLine(box2, ProductionQueueManager.GetQueue(box2)));

            BaseController poor = NewBase("BASE_TANK_004");
            ProductionQueueManager.AddOrder(poor, ProductionType.Flak, 1, _resources);
            Assert.IsTrue(_resources.TryGetBalance(ResourceType.Concrete, out long concrete));
            Assert.IsTrue(_resources.TrySpend(ResourceType.Concrete, concrete), "no Concrete left");
            ProductionQueueManager.Process(poor);
            StringAssert.StartsWith("AUTOMATICALLY PAUSED: INSUFFICIENT RESOURCES", BaseMenuProductionQueueWindow.StatusLine(poor, ProductionQueueManager.GetQueue(poor)));
        }

        [Test]
        public void Describe_ErrorsAndRefundReports()
        {
            Assert.AreEqual("QUEUE LIMIT REACHED: Flaks and troops share one queue of at most 300 items per base.", BaseMenuProductionQueueWindow.Describe(new ProductionQueueOperation { result = ProductionQueueResult.QueueLimitReached }, "x"));
            Assert.AreEqual("INSUFFICIENT GOLD for the queue fee.", BaseMenuProductionQueueWindow.Describe(new ProductionQueueOperation { result = ProductionQueueResult.InsufficientGold }, "x"));
            Assert.AreEqual("NOT YOUR BASE.", BaseMenuProductionQueueWindow.Describe(new ProductionQueueOperation { result = ProductionQueueResult.NotOwned }, "x"));
            Assert.AreEqual("Order added - queue fee 5 Gold.", BaseMenuProductionQueueWindow.Describe(new ProductionQueueOperation { result = ProductionQueueResult.Accepted, feeCharged = 5 }, "Order added"));
            StringAssert.EndsWith("Queue-fee refund: 2 Gold.", BaseMenuProductionQueueWindow.Describe(new ProductionQueueOperation { result = ProductionQueueResult.Removed, refundOwed = 2, refundCredited = 2 }, "Order removed"));
            StringAssert.Contains("1 of 3 Gold credited (2 not credited: Gold storage full)",
                BaseMenuProductionQueueWindow.Describe(new ProductionQueueOperation { result = ProductionQueueResult.Removed, refundOwed = 3, refundCredited = 1 }, "Order removed"));
        }

        // ------------------------------------------------------------ simplified window (selection bar)

        [Test]
        public void Window_SelectionBar_FeeUpdates_ConfirmQueues_CancelRefunds()
        {
            BaseController b = NewBase("BASE_TANK_001");
            ProductionQueueManager.Pause(b); // keeps the units unstarted for the cancellation check (API only; no pause button)
            _window.OpenFor(b, null); // contextual window (2026-12-12): opened for the Flak item
            Assert.IsTrue(_window.IsOpen);
            Assert.AreSame(b, _window.Base);
            Assert.AreEqual(10, _window.Quantity);
            Assert.AreEqual(1f, _window.QuantitySlider.minValue, "range starts at 1");
            Assert.AreEqual(300f, _window.QuantitySlider.maxValue, "range ends at the free capacity (300 on an empty queue)");
            Assert.IsTrue(_window.QuantitySlider.wholeNumbers);

            // Dragging the bar: quantity and fee follow.
            _window.QuantitySlider.value = 61;
            Assert.AreEqual(61, _window.Quantity);
            Assert.AreEqual("61x", _window.QuantityText.text);
            StringAssert.StartsWith("Gold price: 7 ", _window.FeeText.text, "1 Gold per 10, rounded up");
            Assert.AreEqual("OK", _window.AddButtonText.text, "OK / CANCEL / MAX, as in the reference window");
            _window.QuantitySlider.value = 300;
            StringAssert.StartsWith("Gold price: 30 ", _window.FeeText.text);
            _window.QuantitySlider.value = 1;
            StringAssert.StartsWith("Gold price: 1 ", _window.FeeText.text);
            Assert.AreEqual("OK", _window.AddButtonText.text);
            Assert.IsFalse(_window.Minus1.interactable, "never below 1");
            Click(_window.Plus1); Click(_window.Plus1);
            Assert.AreEqual(3, _window.Quantity, "fine adjustment");
            _window.SetQuantity(20);
            Assert.AreEqual(20f, _window.QuantitySlider.value, "the bar shows the selection");

            long gold = Gold();
            Click(_window.AddButton);
            Assert.AreEqual(ProductionQueueResult.Accepted, _window.LastOperation.result);
            Assert.AreEqual(gold - 2, Gold(), "20 units: 2 Gold");
            Assert.AreEqual("20 / 300 QUEUED", _window.CapacityText.text);
            StringAssert.StartsWith("Queued 20 Flaks - queue fee 2 Gold", _window.FeedbackText.text);
            Assert.AreEqual(280f, _window.QuantitySlider.maxValue, "the bar never offers more than the free capacity");
            StringAssert.StartsWith("Waiting: 20 Flaks - ", _window.QueuedText.text);
            Assert.IsTrue(_window.CancelButton.interactable);

            Click(_window.CancelButton);
            Assert.AreEqual(ProductionQueueResult.Removed, _window.LastOperation.result);
            Assert.AreEqual(gold, Gold(), "nothing started: the whole fee refunded (existing proportional rules)");
            StringAssert.Contains("Queue-fee refund: 2 Gold", _window.FeedbackText.text);
            Assert.AreEqual("0 / 300 QUEUED", _window.CapacityText.text);
            Assert.IsFalse(_window.CancelButton.interactable, "nothing left to cancel");
            _window.Close();
            Assert.IsFalse(_window.IsOpen);
        }

        [Test]
        public void Window_CancelKeepsTheFlakUnderConstruction()
        {
            BaseController b = NewBase("BASE_TANK_001");
            _window.OpenFor(b, null);
            _window.SetQuantity(5);
            Click(_window.AddButton);
            Assert.AreEqual(ProductionQueueState.Running, ProductionQueueManager.Process(b));
            Assert.AreEqual(1, BaseConstruction.GetConstructionQueue(b).Count, "one Flak handed to the construction system");
            Assert.AreEqual(4, ProductionQueueManager.QueuedUnits(b));
            _window.Refresh(null);
            Click(_window.CancelButton);
            Assert.AreEqual(0, ProductionQueueManager.QueuedUnits(b));
            Assert.AreEqual(1, BaseConstruction.GetConstructionQueue(b).Count, "the active Flak keeps building");
            Assert.AreEqual(1, ProductionQueueManager.UsedUnits(b));
        }

        [Test]
        public void Window_QueueLimit_And_NotYourBase()
        {
            BaseController b = NewBase("BASE_TANK_001");
            ProductionQueueManager.Pause(b);
            ProductionQueueManager.AddOrder(b, ProductionType.Flak, 295, _resources);
            _window.Open(b);
            _window.SetQuantity(50);
            Assert.AreEqual(5, _window.Quantity, "the selection stops at the free capacity");
            Click(_window.AddButton);
            Assert.AreEqual("300 / 300 QUEUED", _window.CapacityText.text);
            Assert.IsFalse(_window.AddButton.interactable);
            Assert.IsFalse(_window.QuantitySlider.interactable, "full queue: nothing to select");
            StringAssert.StartsWith("Queued 5 Flaks", _window.FeedbackText.text);
            Assert.AreEqual(ProductionQueueResult.QueueLimitReached, ProductionQueueManager.AddOrder(b, ProductionType.Flak, 1, _resources).result, "the manager enforces the limit too");

            BaseController enemy = NewBase("BASE_TANK_002", "ENEMY_1");
            _window.Open(enemy);
            Assert.AreEqual("NOT YOUR BASE", _window.StatusText.text);
            Assert.IsFalse(_window.AddButton.interactable);
            Assert.IsFalse(_window.CancelButton.interactable);
            Assert.IsFalse(_window.QuantitySlider.interactable);
            StringAssert.StartsWith("NOT YOUR BASE", _window.FeedbackText.text);
        }

        [Test]
        public void Window_InsufficientGold_ShowsTheFee_AndRefuses()
        {
            BaseController b = NewBase("BASE_TANK_001");
            Assert.IsTrue(_resources.TrySpend(ResourceType.Gold, Gold() - 2));
            _window.OpenFor(b, null);
            _window.SetQuantity(30);
            StringAssert.StartsWith("Gold price: 3 (you have 2)", _window.FeeText.text);
            Assert.IsFalse(_window.AddButton.interactable, "OK is disabled while the Gold price is short (the price shows in warning colour)");
            Assert.AreEqual(ProductionQueueResult.InsufficientGold, ProductionQueueManager.QueueItem(b, null, 30, _resources, -1).result,
                "and the queue itself refuses the order");
            Assert.AreEqual(2, Gold(), "nothing charged");
            Assert.AreEqual(0, ProductionQueueManager.UsedUnits(b));
        }

        [Test]
        public void Window_HasNoLegacyQueueManagementControls()
        {
            BaseController b = NewBase("BASE_TANK_001");
            _window.Open(b);
            string[] names = _window.Root.GetComponentsInChildren<Button>(true).Select(x => x.name).ToArray();
            // One shared queue (2026-12-12): no FLAKS / TROOPS tabs and no picker (contextual item). One quantity -/+, OK /
            // CANCEL / MAX, the item's CANCEL WAITING, cancel for the item in production, one cancel (X) per listed pending order
            // and one cancel for every pending item. No Half Time (2026-12-12: Row 2 Box 9 keeps it). Anything else (type buttons, +/-10/50 steppers, pause, edit rows) fails.
            CollectionAssert.AreEquivalent(new[]
                {
                    "Cancel Queued", "Close", "Confirm", "Cancel Window", "Max", "Cancel Item Waiting", "Minus 1", "Plus 1", "Cancel Current",
                    "Queue Row Cancel 1", "Queue Row Cancel 2", "Queue Row Cancel 3", "Queue Row Cancel 4", "Queue Row Cancel 5",
                }, names, "no type buttons, +/-10/50 steppers, pause button or per-order edit rows");
            foreach (string legacy in names)
                StringAssert.DoesNotMatch(@"(?i)(minus|plus) ?(10|50)\b|pause|resume|type|edit|remove order|move (up|down)", legacy, "legacy control returned");
            Assert.IsNull(_window.Root.GetComponentInChildren<ScrollRect>(true), "no order list");
            Assert.AreEqual(1, _window.Root.GetComponentsInChildren<Slider>(true).Length, "one quantity bar for Flaks and troops");
        }

        // ------------------------------------------------------------ one shared queue: picker, capacity, row cancels

        private UnitDefinition Panzer()
        {
            UnitDefinition d = AssetDatabase.LoadAssetAtPath<UnitDefinition>("Assets/Data/Units/WW2/Light Tanks/Panzerkampfwagen 35t.asset");
            Assert.IsNotNull(d);
            Assert.IsTrue(d.CanBeProduced);
            return d;
        }

        /// <summary>Starts troop orders through the real production rules (Home Base group limit 9).</summary>
        private BaseUnitProduction QueueTroops(BaseController b, UnitDefinition d, int n)
        {
            TroopGroups.Clear();
            TroopGroups.GroupLimitOverride = PlayerLimitRules.HomeBaseGroupLimit;
            for (int i = 0; i < n; i++) Assert.AreEqual(ProductionQueueResult.Accepted, ProductionQueueManager.AddTroopOrder(b, d, 1).result, $"order {i + 1}");
            return UnitProductionRules.GetQueue(b);
        }

        private void EndTroops(BaseController b)
        {
            b.SetOwner("ENEMY_1"); // cancels and refunds whatever is left, like an ownership change in play
            TroopGroups.Clear();
            TroopGroups.GroupLimitOverride = null;
        }

        [Test]
        public void NoTabs_NoPicker_ContextualItem_OneSharedCapacity()
        {
            BaseController b = NewBase("BASE_TANK_001");
            UnitDefinition pz = Panzer();
            var screen = new Vector2(1280, 720);
            var panel = new Rect(700, 100, 500, 520);

            // Box 10 on a base with nothing in production and nothing remembered: no item, OK disabled.
            _window.Open(b);
            _window.Refresh(null, screen, panel);
            Assert.IsFalse(_window.HasItem, "nothing to repeat yet");
            Assert.AreEqual(BaseMenuProductionQueueWindow.NoItemText, _window.CostText.text);
            Assert.IsFalse(_window.AddButton.interactable);

            // No tabs and no picker buttons anywhere in the window.
            foreach (Button button in _window.Root.GetComponentsInChildren<Button>(true))
            {
                StringAssert.DoesNotContain("Tab", button.name, "no tab buttons");
                StringAssert.DoesNotContain("Item Previous", button.name, "no picker");
                StringAssert.DoesNotContain("Item Next", button.name, "no picker");
                string label = button.GetComponentInChildren<Text>().text;
                Assert.AreNotEqual("FLAKS", label);
                Assert.AreNotEqual("TROOPS", label);
            }

            StringAssert.StartsWith("BUILD QUEUE - ", _window.TitleText.text);
            Assert.AreEqual("0 / 300 QUEUED", _window.CapacityText.text);
            StringAssert.StartsWith("Flaks and troops share this capacity", _window.CapacityBreakdownText.text);

            // Opened for Flak (the Box 2 click on a base with Flaks in production).
            _window.OpenFor(b, null);
            _window.Refresh(null, screen, panel);
            Assert.IsTrue(_window.IsFlakSelected);
            Assert.AreEqual("BUILD QUEUE: HOW OFTEN?\nFLAK (base turret)", _window.PickText.text);
            Assert.AreEqual("10x", _window.QuantityText.text);
            Assert.AreEqual("OK", _window.AddButtonText.text);
            Assert.AreEqual("CANCEL", _window.CancelWindowButton.GetComponentInChildren<Text>().text);
            Assert.AreEqual("300", _window.MaxButtonText.text, "MAX shows the free shared capacity");
            StringAssert.StartsWith("Gold price: 1 ", _window.CostText.text);
            Assert.AreEqual("Flak: nothing queued", _window.ItemStateText.text);
            Assert.IsFalse(_window.CancelItemButton.interactable, "nothing waiting: nothing to cancel");

            // Opened for a troop (the troop box click on a troop already in production).
            _window.OpenFor(b, pz);
            _window.Refresh(null, screen, panel);
            Assert.AreSame(pz, _window.SelectedTroop);
            Assert.AreEqual("BUILD QUEUE: HOW OFTEN?\n" + pz.displayName, _window.PickText.text);
            StringAssert.StartsWith("Gold price: ", _window.CostText.text);
            StringAssert.StartsWith("Each (paid when it starts): ", _window.LimitText.text);
            Assert.AreEqual(300, _window.MaxSelectable, "troops: the free shared capacity, never what the player can pay for");

            // MAX selects the whole free capacity; the price follows live: 1 Gold per 10, rounded up.
            Click(_window.MaxButton);
            Assert.AreEqual(300, _window.Quantity);
            _window.Refresh(null, screen, panel);
            Assert.AreEqual("300x", _window.QuantityText.text);
            StringAssert.StartsWith("Gold price: 30 ", _window.CostText.text);
            _window.SetQuantity(45);
            _window.Refresh(null, screen, panel);
            StringAssert.StartsWith("Gold price: 5 ", _window.CostText.text, "45 units cost 5 Gold, not 45");

            // CANCEL closes the window without queueing anything.
            Click(_window.CancelWindowButton);
            Assert.IsFalse(_window.IsOpen);
            Assert.AreEqual(0, ProductionQueueManager.UsedUnits(b));
        }

        [Test]
        public void Window_FlaksAndTroops_FillOneCapacity_AndEachRowCancels()
        {
            BaseController b = NewBase("BASE_TANK_001");
            UnitDefinition pz = Panzer();
            TroopGroups.Clear();
            TroopGroups.GroupLimitOverride = PlayerLimitRules.HomeBaseGroupLimit;
            ProductionQueueManager.Pause(b); // nothing starts: every item stays pending in the shared queue
            try
            {
                Assert.IsTrue(_resources.Ledger.TryAddAboveCapacity(ResourceType.Iron, 300000L * 10, out _));
                Assert.IsTrue(_resources.Ledger.TryAddAboveCapacity(ResourceType.Military, 12L * 10, out _));
                var screen = new Vector2(1920, 1080);
                var panel = new Rect(700, 100, 500, 520);
                _window.OpenFor(b, null);
                _window.SetQuantity(20);
                Click(_window.AddButton);
                Assert.AreEqual(ProductionQueueResult.Accepted, _window.LastOperation.result);
                _window.SelectTroop(pz);
                _window.SetQuantity(5);
                Click(_window.AddButton);
                Assert.AreEqual(ProductionQueueResult.Accepted, _window.LastOperation.result, _window.FeedbackText.text);
                _window.Refresh(null, screen, panel);

                Assert.AreEqual("25 / 300 QUEUED", _window.CapacityText.text, "20 Flaks + 5 troops in ONE capacity");
                Assert.AreEqual("Flaks and troops share this capacity: 20 Flaks, 5 troops", _window.CapacityBreakdownText.text);
                StringAssert.StartsWith("1. FLAK 20 × Flak #", _window.QueueRowTexts[0].text);
                Assert.AreEqual("2. TROOP 5 × " + pz.displayName + " - " + HalfTimeBuilds.FormatDuration(pz.productionSeconds * 5.0), _window.QueueRowTexts[1].text);
                Assert.IsTrue(_window.QueueRowCancelButtons[0].gameObject.activeSelf && _window.QueueRowCancelButtons[0].interactable);
                Assert.IsTrue(_window.QueueRowCancelButtons[1].gameObject.activeSelf && _window.QueueRowCancelButtons[1].interactable);
                Assert.IsFalse(_window.QueueRowCancelButtons[2].gameObject.activeSelf, "no third order: no X");
                Assert.AreEqual(275, _window.MaxSelectable, "a troop selection is limited only by the shared free capacity");

                // The troop row's X: refunds the 5 troops' queue fee (1 Gold); they paid no materials, none move.
                Assert.IsTrue(_resources.TryGetBalance(ResourceType.Iron, out long iron));
                long goldBeforeTroopCancel = Gold();
                Click(_window.QueueRowCancelButtons[1]);
                Assert.AreEqual(ProductionQueueResult.Removed, _window.LastOperation.result);
                Assert.IsTrue(_resources.TryGetBalance(ResourceType.Iron, out long ironAfter));
                Assert.AreEqual(iron, ironAfter, "pending troops paid no materials: nothing to give back");
                Assert.AreEqual(goldBeforeTroopCancel + 1, Gold(), "5 troops: their 1 Gold queue fee refunded");
                Assert.AreEqual(20, ProductionQueueManager.UsedUnits(b));

                // The Flak row's X: refunds the queue fee and frees the rest.
                long gold = Gold();
                _window.Refresh(null, screen, panel);
                Click(_window.QueueRowCancelButtons[0]);
                Assert.AreEqual(ProductionQueueResult.Removed, _window.LastOperation.result);
                Assert.AreEqual(gold + 2, Gold(), "20 Flaks: their 2 Gold queue fee refunded");
                Assert.AreEqual(0, ProductionQueueManager.UsedUnits(b));
                Assert.AreEqual("0 / 300 QUEUED", _window.CapacityText.text);
            }
            finally
            {
                EndTroops(b);
            }
        }

        [Test]
        public void SharedQueue_ShowsTroopProductionAndQueuedOrders_HalfTimeAndCancelWork()
        {
            BaseController b = NewBase("BASE_TANK_001");
            UnitDefinition pz = Panzer();
            BaseUnitProduction line = QueueTroops(b, pz, 3);
            try
            {
                line.Tick(5.0);
                Assert.IsTrue(line.CurrentInProduction);
                var screen = new Vector2(1280, 720);
                var panel = new Rect(700, 100, 500, 520);
                _window.Open(b);
                _window.Refresh(null, screen, panel);

                // Production + queue (no tab to switch: the queue below always shows everything).
                Assert.AreEqual("3 / 300 QUEUED", _window.CapacityText.text);
                Assert.AreEqual("Flaks and troops share this capacity: 0 Flaks, 3 troops", _window.CapacityBreakdownText.text);
                Assert.AreEqual("RUNNING", _window.StatusText.text);
                Assert.AreEqual("BUILDING: Panzerkampfwagen 35(t) #1 - 50s left", _window.ActiveText.text);
                Assert.AreSame(pz.artwork, _window.CurrentIcon.sprite);
                Assert.AreEqual("1. TROOP 1 × Panzerkampfwagen 35(t) - 55s", _window.QueueRowTexts[0].text);
                Assert.AreEqual("2. TROOP 1 × Panzerkampfwagen 35(t) - 55s", _window.QueueRowTexts[1].text);
                Assert.AreEqual(string.Empty, _window.QueueRowTexts[2].text);
                Assert.AreEqual("Waiting: 2 troops - " + HalfTimeBuilds.FormatDuration(110.0) + " in total", _window.QueuedText.text);

                // Half Time is NOT in the queue window (2026-12-12); it stays available through its own interface (Row 2
                // Box 9, BaseMenuServiceOption -> HalfTimeBuilds.TryAccelerate): the existing Gold table, current troop only.
                Assert.IsNull(_window.Root.Find("Half Time"), "no HALF TIME control in the queue window (2026-12-12)");
                Assert.IsFalse(_window.Root.GetComponentsInChildren<Text>(true).Any(t => t.text != null && t.text.ToUpperInvariant().Contains("HALF TIME")), "no HALF TIME text in the queue window");
                long gold = Gold();
                Assert.AreEqual(HalfTimeBuildResult.Accelerated, HalfTimeBuilds.TryAccelerate(b));
                Assert.AreEqual(gold - 2, Gold(), "2 Gold charged");
                Assert.AreEqual(25.0, line.CurrentRemainingSeconds, 1e-6);
                Assert.AreEqual(2, BaseMenuProductionQueueWindow.PendingTroopCount(b), "only the timer changed");

                // Cancel Queued Troops: the two waiting orders paid nothing (2026-12-12, no reservation), so no resource
                // moves; the troop in production finishes.
                Assert.IsTrue(_resources.TryGetBalance(ResourceType.Military, out long mp));
                Assert.IsTrue(_resources.TryGetBalance(ResourceType.Iron, out long iron));
                Click(_window.CancelButton);
                Assert.AreEqual(2, _window.LastTroopsCancelled);
                Assert.AreEqual(1, line.Count);
                Assert.AreEqual(0, BaseMenuProductionQueueWindow.PendingTroopCount(b));
                Assert.IsTrue(line.CurrentInProduction);
                Assert.AreEqual(25.0, line.CurrentRemainingSeconds, 1e-6, "the troop in production is untouched");
                Assert.IsTrue(_resources.TryGetBalance(ResourceType.Military, out long mpAfter));
                Assert.IsTrue(_resources.TryGetBalance(ResourceType.Iron, out long ironAfter));
                Assert.AreEqual(mp, mpAfter, "waiting troops reserved no MP");
                Assert.AreEqual(iron, ironAfter, "waiting troops paid no Iron");

                _window.Refresh(null, screen, panel);
                Assert.AreEqual(string.Empty, _window.QueueRowTexts[0].text, "no pending items left");
                StringAssert.StartsWith("BUILDING: Panzerkampfwagen 35(t) #1 - 25s", _window.ActiveText.text);
                Assert.IsFalse(_window.CancelButton.interactable, "nothing left to cancel");
            }
            finally
            {
                EndTroops(b);
            }
        }

        [Test]
        public void ConfirmFeeAndLimitLines_Pure()
        {
            Assert.AreEqual("QUEUE 10 FLAKS - 1 GOLD", BaseMenuProductionQueueWindow.ConfirmLabel(10));
            Assert.AreEqual("QUEUE 11 FLAKS - 2 GOLD", BaseMenuProductionQueueWindow.ConfirmLabel(11));
            StringAssert.StartsWith("Gold price: 30 (you have 9,000)", BaseMenuProductionQueueWindow.FeeLine(300, 9000));
            Assert.IsNull(BaseMenuProductionQueueWindow.LimitLine(3, 26), "#3..#28 all fit");
            StringAssert.StartsWith("Only 26 of 30 fit", BaseMenuProductionQueueWindow.LimitLine(3, 30));
            StringAssert.StartsWith("All 28 Flak positions", BaseMenuProductionQueueWindow.LimitLine(29, 5));
        }
    }
}
