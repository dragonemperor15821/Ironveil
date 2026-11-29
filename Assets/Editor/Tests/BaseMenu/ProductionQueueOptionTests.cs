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
            Assert.AreEqual("125 / 300 units", rows.First(r => r.Key == "Capacity").Value);
            Assert.AreEqual("MANUALLY PAUSED", rows.First(r => r.Key == "Status").Value);
            Assert.AreEqual("Flak (troops coming soon)", rows.First(r => r.Key == "Production").Value);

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
            Assert.AreEqual("QUEUE LIMIT REACHED: at most 300 units per base.", BaseMenuProductionQueueWindow.Describe(new ProductionQueueOperation { result = ProductionQueueResult.QueueLimitReached }, "x"));
            Assert.AreEqual("INSUFFICIENT GOLD for the queue fee.", BaseMenuProductionQueueWindow.Describe(new ProductionQueueOperation { result = ProductionQueueResult.InsufficientGold }, "x"));
            Assert.AreEqual("NOT YOUR BASE.", BaseMenuProductionQueueWindow.Describe(new ProductionQueueOperation { result = ProductionQueueResult.NotOwned }, "x"));
            Assert.AreEqual("Order added - queue fee 5 Gold.", BaseMenuProductionQueueWindow.Describe(new ProductionQueueOperation { result = ProductionQueueResult.Accepted, feeCharged = 5 }, "Order added"));
            StringAssert.EndsWith("Queue-fee refund: 2 Gold.", BaseMenuProductionQueueWindow.Describe(new ProductionQueueOperation { result = ProductionQueueResult.Removed, refundOwed = 2, refundCredited = 2 }, "Order removed"));
            StringAssert.Contains("1 of 3 Gold credited (2 not credited: Gold storage full)",
                BaseMenuProductionQueueWindow.Describe(new ProductionQueueOperation { result = ProductionQueueResult.Removed, refundOwed = 3, refundCredited = 1 }, "Order removed"));
        }

        // ------------------------------------------------------------ window through its buttons

        [Test]
        public void Window_StepperFeeAddEditRemovePause_ThroughButtons()
        {
            BaseController b = NewBase("BASE_TANK_001");
            _window.Open(b);
            Assert.IsTrue(_window.IsOpen);
            Assert.AreSame(b, _window.Base);
            Assert.AreEqual(10, _window.Quantity);
            Assert.AreEqual(TroopTypeDisabledText, _window.TroopTypeButton.GetComponentInChildren<Text>().text);
            Assert.IsFalse(_window.TroopTypeButton.interactable, "troop production disabled in phase 1");

            Click(_window.Plus50); Click(_window.Plus1);
            Assert.AreEqual(61, _window.Quantity);
            StringAssert.StartsWith("Queue fee: 7 Gold for 61 units", _window.FeeText.text);
            StringAssert.Contains("estimate", _window.EstimateText.text);
            Click(_window.Minus50); Click(_window.Minus10); Click(_window.Minus10);
            Assert.AreEqual(1, _window.Quantity, "never below 1");
            Click(_window.Plus10); Click(_window.Plus10); Click(_window.Minus1);
            Assert.AreEqual(20, _window.Quantity);

            Click(_window.PauseButton); // keep the units unstarted for the edit checks
            Assert.AreEqual("RESUME", _window.PauseButtonText.text);
            long gold = Gold();
            Click(_window.AddButton);
            Assert.AreEqual(ProductionQueueResult.Accepted, _window.LastOperation.result);
            Assert.AreEqual(gold - 2, Gold(), "20 units: 2 Gold");
            Assert.AreEqual("20 / 300 units", _window.CapacityText.text);
            Assert.AreEqual("MANUALLY PAUSED", _window.StatusText.text);
            Assert.IsTrue(_window.Rows[0].root.gameObject.activeSelf);
            Assert.AreEqual("1. FLAK  20 left  (0 of 20 built)", _window.Rows[0].label.text);

            Click(_window.Rows[0].plus10);
            Assert.AreEqual("30 / 300 units", _window.CapacityText.text);
            Assert.AreEqual(gold - 3, Gold(), "+10: 1 more Gold");
            Click(_window.Rows[0].minus10);
            Assert.AreEqual(gold - 2, Gold(), "the 10-unit tranche removed: its 1 Gold back");
            Click(_window.Rows[0].remove);
            Assert.AreEqual(gold, Gold(), "everything refunded (nothing started)");
            StringAssert.Contains("Queue-fee refund: 2 Gold", _window.FeedbackText.text);
            Assert.IsFalse(_window.Rows[0].root.gameObject.activeSelf);
            Assert.AreEqual("0 / 300 units", _window.CapacityText.text);

            Click(_window.PauseButton);
            Assert.AreEqual("PAUSE", _window.PauseButtonText.text);
            _window.Close();
            Assert.IsFalse(_window.IsOpen);
        }

        private const string TroopTypeDisabledText = BaseMenuProductionQueueWindow.TroopsComingSoon;

        [Test]
        public void Window_QueueLimit_And_NotYourBase()
        {
            BaseController b = NewBase("BASE_TANK_001");
            ProductionQueueManager.Pause(b);
            ProductionQueueManager.AddOrder(b, ProductionType.Flak, 295, _resources);
            _window.Open(b);
            Click(_window.Plus50);
            Assert.AreEqual(5, _window.Quantity, "the stepper stops at the free capacity");
            Click(_window.AddButton);
            Assert.AreEqual("300 / 300 units", _window.CapacityText.text);
            Assert.IsFalse(_window.AddButton.interactable);
            StringAssert.StartsWith("Order added", _window.FeedbackText.text);
            Assert.AreEqual(ProductionQueueResult.QueueLimitReached, ProductionQueueManager.AddOrder(b, ProductionType.Flak, 1, _resources).result, "the manager enforces the limit too");

            BaseController enemy = NewBase("BASE_TANK_002", "ENEMY_1");
            _window.Open(enemy);
            Assert.AreEqual("NOT YOUR BASE", _window.StatusText.text);
            Assert.IsFalse(_window.AddButton.interactable);
            Assert.IsFalse(_window.PauseButton.interactable);
            StringAssert.StartsWith("NOT YOUR BASE", _window.FeedbackText.text);
        }
    }
}
