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
    /// Box 10 UI polish: responsive docking at 1920x1080 / 1600x900 / 1280x720 / 1024x768 (with the real menu-panel
    /// geometry from BaseMenuView and the skin), measured text fit in every state at every dock width, disabled styling,
    /// stale feedback, the content-sized order list, the hover-panel row layout and the Box 10 cell strip.
    /// </summary>
    public class ProductionQueueLayoutTests
    {
        private const string ConfigPath = "Assets/Data/Economy/HomeBaseResourceConfig.asset";
        private static readonly Vector2[] Resolutions = { new Vector2(1920, 1080), new Vector2(1600, 900), new Vector2(1280, 720), new Vector2(1024, 768) };

        private readonly List<Object> _created = new List<Object>();
        private ConstructionSettings _settings;
        private ResourceManager _resources;
        private ProductionQueueOptionConfig _config;
        private BaseMenuSkin _skin;
        private Transform _canvas;

        [SetUp]
        public void SetUp()
        {
            _settings = Resources.Load<ConstructionSettings>(ConstructionSettings.ResourcePath);
            _skin = Resources.Load<BaseMenuSkin>(BaseMenuSkin.ResourcePath);
            _resources = ResourceManager.GetOrCreate();
            _created.Add(_resources.gameObject);
            Assert.IsTrue(_resources.Initialize(AssetDatabase.LoadAssetAtPath<HomeBaseResourceConfig>(ConfigPath)), _resources.LastError);
            _config = Object.Instantiate(Resources.Load<ProductionQueueOptionConfig>(ProductionQueueOptionConfig.ResourcePath));
            _config.clickGuardSeconds = 0f;
            _created.Add(_config);
            var canvasGo = new GameObject("Test Canvas", typeof(RectTransform), typeof(Canvas));
            _created.Add(canvasGo);
            _canvas = canvasGo.transform;
        }

        [TearDown]
        public void TearDown()
        {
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

        /// <summary>The menu panel exactly as BaseMenuView places it, for a base at <paramref name="anchor"/>.</summary>
        private Rect NaturalPanel(Vector2 screen, Vector2 anchor)
        {
            Vector2 size = BaseMenuView.ComputePanelSize(screen, _skin.layout.Aspect, _skin.screenHeightFraction, _skin.maxScreenFraction, _skin.minHeightPixels);
            return BaseMenuView.PlacePanel(screen, anchor, size, _skin.screenMarginPixels);
        }

        /// <summary>The panel after BaseMenuView applies the window's reserved left space (same rule as the view).</summary>
        private Rect ShiftedPanel(Rect natural, Vector2 screen, float reserve)
        {
            if (reserve > 0f && natural.x < reserve)
                natural.x = Mathf.Round(Mathf.Min(reserve, Mathf.Max(0f, screen.x - _skin.screenMarginPixels - natural.width)));
            return natural;
        }

        // ------------------------------------------------------------ docking

        [Test]
        public void Dock_AtEveryResolution_NeverOverPanel_InsideScreen_WithSpacing()
        {
            foreach (Vector2 screen in Resolutions)
            {
                foreach (Vector2 anchor in new[] { screen * 0.5f, new Vector2(screen.x * 0.2f, screen.y * 0.5f), new Vector2(screen.x * 0.85f, screen.y * 0.4f) })
                {
                    Rect natural = NaturalPanel(screen, anchor);
                    BaseMenuProductionQueueWindow.Dock d = BaseMenuProductionQueueWindow.ComputeDock(screen, natural);
                    Rect panel = ShiftedPanel(natural, screen, d.reserveLeft);
                    string at = $"{screen.x}x{screen.y}, base at {anchor}";
                    Assert.GreaterOrEqual(d.width, BaseMenuProductionQueueWindow.MinWidth, at);
                    Assert.GreaterOrEqual(d.x, BaseMenuProductionQueueWindow.ScreenMargin - 0.01f, at + " left margin");
                    Assert.LessOrEqual(d.x + d.width, screen.x - BaseMenuProductionQueueWindow.ScreenMargin + 0.01f, at + " right margin");
                    float gap = d.dockedRight ? d.x - panel.xMax : panel.xMin - (d.x + d.width);
                    Assert.GreaterOrEqual(gap, BaseMenuProductionQueueWindow.PanelGap - 0.5f, at + " never over the panel, spaced");
                    Assert.GreaterOrEqual(panel.xMin, 0f, at); Assert.LessOrEqual(panel.xMax, screen.x, at + " panel stays on screen");
                }
            }

            Rect p1920 = NaturalPanel(Resolutions[0], Resolutions[0] * 0.5f);
            Assert.IsTrue(BaseMenuProductionQueueWindow.ComputeDock(Resolutions[0], p1920).dockedRight, "1920x1080: side by side, panel untouched");
            Assert.AreEqual(0f, BaseMenuProductionQueueWindow.ComputeDock(Resolutions[0], p1920).reserveLeft);
            BaseMenuProductionQueueWindow.Dock d1024 = BaseMenuProductionQueueWindow.ComputeDock(Resolutions[3], NaturalPanel(Resolutions[3], Resolutions[3] * 0.5f));
            Assert.IsTrue(d1024.compact, "1024x768: compact window");
            Assert.Less(d1024.width, BaseMenuProductionQueueWindow.FullWidth);
        }

        // ------------------------------------------------------------ text fit in every state

        private static void AssertNoClippedText(BaseMenuProductionQueueWindow w, string state)
        {
            foreach (Text t in w.Root.GetComponentsInChildren<Text>(false))
            {
                if (string.IsNullOrEmpty(t.text)) continue;
                Rect r = t.rectTransform.rect;
                if (t.resizeTextForBestFit)
                {
                    // Buttons: the label fits at the minimum size at worst.
                    TextGenerationSettings s = t.GetGenerationSettings(new Vector2(r.width, 0f));
                    s.fontSize = t.resizeTextMinSize; s.resizeTextForBestFit = false;
                    s.horizontalOverflow = HorizontalWrapMode.Overflow;
                    float minW = t.cachedTextGeneratorForLayout.GetPreferredWidth(t.text, s) / t.pixelsPerUnit;
                    Assert.LessOrEqual(minW, r.width + 1f, $"{state}: button label '{t.text}' ({t.transform.parent.name}) does not fit {r.width}");
                    continue;
                }

                float need = BaseMenuProductionQueueWindow.MeasureHeight(t, r.width);
                Assert.LessOrEqual(need, r.height + 2.5f, $"{state}: '{t.name}' clipped ({need} > {r.height}) \"{t.text}\"");
            }
        }

        [Test]
        public void EveryState_AtEveryDockWidth_HasNoClippedText()
        {
            BaseController b = NewBase("BASE_TANK_001");
            BaseController enemy = NewBase("BASE_TANK_002", "ENEMY_1");
            var w = new BaseMenuProductionQueueWindow(_canvas, _config);
            try
            {
                foreach (Vector2 screen in Resolutions)
                {
                    Rect panel = NaturalPanel(screen, screen * 0.5f);
                    string res = $"{screen.x}x{screen.y}";

                    w.Open(b); w.Refresh(null, screen, panel);
                    AssertNoClippedText(w, res + " empty");

                    // Active Flak + waiting orders whose total exceeds the 28-Flak limit (long estimate warning).
                    if (ProductionQueueManager.GetQueue(b) == null || ProductionQueueManager.GetQueue(b).Orders.Count == 0)
                    {
                        ProductionQueueManager.AddOrder(b, ProductionType.Flak, 12, _resources);
                        ProductionQueueManager.Process(b);
                        ProductionQueueManager.AddOrder(b, ProductionType.Flak, 5, _resources);
                        ProductionQueueManager.AddOrder(b, ProductionType.Flak, 30, _resources);
                    }

                    w.Refresh(null, screen, panel);
                    AssertNoClippedText(w, res + " active + waiting");
                    StringAssert.Contains("+ 1 building", w.Rows[0].label.text);
                    StringAssert.EndsWith("built)", w.Rows[0].label.text, "complete row information");

                    ProductionQueueManager.Pause(b); w.Refresh(null, screen, panel);
                    AssertNoClippedText(w, res + " manually paused");
                    ProductionQueueManager.Resume(b);

                    w.Open(enemy); w.Refresh(null, screen, panel);
                    AssertNoClippedText(w, res + " not your base");
                    w.Open(b);
                    Assert.LessOrEqual(w.Root.sizeDelta.y, screen.y - 2f * BaseMenuProductionQueueWindow.ScreenMargin + 0.5f, res + " fits the screen height");
                }

                // Automatic pause with a long reason (finish the active Flak with no Concrete left).
                _resources.TryGetBalance(ResourceType.Concrete, out long concrete);
                _resources.TrySpend(ResourceType.Concrete, concrete);
                BaseConstruction.GetConstructionQueue(b).Tick(1e6);
                Assert.AreEqual(ProductionQueueState.AutomaticallyPaused, ProductionQueueManager.Process(b));
                foreach (Vector2 screen in Resolutions)
                {
                    w.Refresh(null, screen, NaturalPanel(screen, screen * 0.5f));
                    AssertNoClippedText(w, $"{screen.x}x{screen.y} automatically paused");
                }
            }
            finally
            {
                w.Destroy();
            }
        }

        [Test]
        public void EstimateWording_DoesNotClaimTheBaseCanNeverBuild()
        {
            string full = BaseMenuProductionQueueWindow.EstimateLine(40, 12);
            StringAssert.DoesNotContain("No further Flak", full);
            StringAssert.Contains("would pause until you edit or remove orders", full);
            string partial = BaseMenuProductionQueueWindow.EstimateLine(25, 10);
            StringAssert.Contains("Only 4 of these 10 fit the 28-Flak limit", partial);
            StringAssert.StartsWith("Estimated Flak cost (estimate", BaseMenuProductionQueueWindow.EstimateLine(3, 5));
        }

        // ------------------------------------------------------------ disabled styling

        [Test]
        public void DisabledControls_LookDisabled_AndAreNotInteractable()
        {
            BaseController mine = NewBase("BASE_TANK_001");
            BaseController enemy = NewBase("BASE_TANK_002", "ENEMY_1");
            var w = new BaseMenuProductionQueueWindow(_canvas, _config);
            try
            {
                w.Open(enemy);
                foreach (Button btn in new[] { w.AddButton, w.PauseButton, w.Minus50, w.Minus10, w.Minus1, w.Plus1, w.Plus10, w.Plus50, w.TroopTypeButton })
                {
                    Assert.IsFalse(btn.interactable, btn.name);
                    Assert.AreEqual(BaseMenuProductionQueueWindow.DisabledButtonColor, btn.targetGraphic.color, btn.name + " dark fill");
                    Assert.AreEqual(BaseMenuProductionQueueWindow.DisabledTextColor, btn.GetComponentInChildren<Text>().color, btn.name + " dim text");
                    Assert.IsFalse(btn.GetComponent<Outline>().enabled, btn.name + " no border");
                }

                w.Open(mine);
                Assert.IsTrue(w.AddButton.interactable);
                Assert.AreNotEqual(BaseMenuProductionQueueWindow.DisabledButtonColor, w.AddButton.targetGraphic.color, "enabled looks different");
                Assert.IsTrue(w.AddButton.GetComponent<Outline>().enabled);
                Assert.IsFalse(w.TroopTypeButton.interactable, "troops stay disabled");
                Assert.AreEqual(BaseMenuProductionQueueWindow.DisabledButtonColor, w.TroopTypeButton.targetGraphic.color);
            }
            finally
            {
                w.Destroy();
            }
        }

        // ------------------------------------------------------------ stale feedback

        [Test]
        public void Feedback_IsClearedWhenTheQueueAutoPauses()
        {
            BaseController b = NewBase("BASE_TANK_001");
            var w = new BaseMenuProductionQueueWindow(_canvas, _config);
            try
            {
                w.Open(b);
                w.AddButton.onClick.Invoke();
                StringAssert.StartsWith("Order added", w.FeedbackText.text);
                ProductionQueueManager.Process(b); // starts running: the message still agrees
                w.Refresh(null, new Vector2(1600, 900), NaturalPanel(new Vector2(1600, 900), new Vector2(800, 450)));
                StringAssert.StartsWith("Order added", w.FeedbackText.text);

                _resources.TryGetBalance(ResourceType.Concrete, out long concrete);
                _resources.TrySpend(ResourceType.Concrete, concrete);
                BaseConstruction.GetConstructionQueue(b).Tick(1e6);
                Assert.AreEqual(ProductionQueueState.AutomaticallyPaused, ProductionQueueManager.Process(b));
                w.Refresh(null, new Vector2(1600, 900), NaturalPanel(new Vector2(1600, 900), new Vector2(800, 450)));
                Assert.AreEqual(string.Empty, w.FeedbackText.text, "the old success message no longer contradicts the status");
                StringAssert.StartsWith("AUTOMATICALLY PAUSED", w.StatusText.text);
            }
            finally
            {
                w.Destroy();
            }
        }

        // ------------------------------------------------------------ content-sized list

        [Test]
        public void OrderList_CompactWhenEmpty_GrowsWithOrders_ScrollsBeyondTheLimit()
        {
            BaseController b = NewBase("BASE_TANK_001");
            ProductionQueueManager.Pause(b);
            var w = new BaseMenuProductionQueueWindow(_canvas, _config);
            try
            {
                Vector2 screen = new Vector2(1600, 900);
                Rect panel = NaturalPanel(screen, screen * 0.5f);
                w.Open(b); w.Refresh(null, screen, panel);
                float empty = w.Root.sizeDelta.y;
                Assert.IsTrue(w.EmptyText.gameObject.activeSelf, "empty-queue line");
                Assert.IsFalse(w.ListViewport.gameObject.activeSelf);

                ProductionQueueManager.AddOrder(b, ProductionType.Flak, 1, _resources);
                w.Refresh(null, screen, panel);
                float one = w.Root.sizeDelta.y;
                ProductionQueueManager.AddOrder(b, ProductionType.Flak, 1, _resources);
                w.Refresh(null, screen, panel);
                float two = w.Root.sizeDelta.y;
                Assert.Less(empty, one); Assert.Less(one, two, "grows with its content");

                for (int i = 0; i < 10; i++) ProductionQueueManager.AddOrder(b, ProductionType.Flak, 1, _resources);
                w.Refresh(null, screen, panel);
                float many = w.Root.sizeDelta.y;
                Assert.Greater(w.ListScroll.content.sizeDelta.y, w.ListViewport.rect.height + 1f, "12 orders exceed the visible list: it scrolls");
                Assert.IsTrue(w.ListScroll.verticalScrollbar.gameObject.activeSelf, "scrollbar shown");
                Assert.LessOrEqual(many, screen.y - 2f * BaseMenuProductionQueueWindow.ScreenMargin);
                Assert.IsTrue(w.Rows.Take(12).All(r => r.root.gameObject.activeSelf), "every order has a row (reachable by scrolling)");

                // Fixed elements keep their place whatever the list holds.
                ProductionQueueManager.RemoveOrder(b, ProductionQueueManager.GetQueue(b).Orders[0].id, _resources);
                Vector2 capacityPos = ((RectTransform)w.CapacityText.transform.parent).anchoredPosition;
                w.Refresh(null, screen, panel);
                Assert.AreEqual(capacityPos, ((RectTransform)w.CapacityText.transform.parent).anchoredPosition, "capacity bar stays put");
            }
            finally
            {
                w.Destroy();
            }
        }

        // ------------------------------------------------------------ hover row layout

        [Test]
        public void HoverRows_LabelNeverWraps_LongValueWrapsInItsArea()
        {
            var panel = new BaseMenuInfoPanel(_canvas);
            try
            {
                var rows = new List<KeyValuePair<string, string>>
                {
                    new KeyValuePair<string, string>("Status", "AUTOMATICALLY PAUSED: INSUFFICIENT RESOURCES: 31,500 Concrete short for Flak #4"),
                    new KeyValuePair<string, string>("Capacity", "45 / 300 units"),
                };
                panel.Show(new BaseMenuInfoPanel.Content { title = "PRODUCTION QUEUE", rows = rows }, new Rect(900, 600, 60, 40), new Rect(400, 225, 799, 450),
                    new Vector2(1600, 900), 300f);
                Text label = panel.Rows[0][0], value = panel.Rows[0][1];
                Assert.GreaterOrEqual(label.rectTransform.rect.width + 0.5f, label.preferredWidth, "the label keeps its full one-line width");
                Assert.AreEqual(1, Lines(label), "'Status' on one line (never 'St / at / us')");
                Assert.Greater(Lines(value), 1, "the long value wraps inside the value area");
                Assert.GreaterOrEqual(value.rectTransform.rect.height + 1f, Lines(value) * value.fontSize, "and the row is tall enough for it");
                Assert.AreEqual(1, Lines(panel.Rows[1][0])); Assert.AreEqual(1, Lines(panel.Rows[1][1]), "short rows look as before");
            }
            finally
            {
                panel.Destroy();
            }
        }

        private static int Lines(Text t)
        {
            var gen = new TextGenerator();
            gen.Populate(t.text, t.GetGenerationSettings(t.rectTransform.rect.size));
            return gen.lineCount;
        }

        // ------------------------------------------------------------ cell strip

        [Test]
        public void CellStrip_TwoLines_MinimumFontSize()
        {
            Assert.GreaterOrEqual(BaseMenuProductionQueueOption.StripMinFontSize, 8);
            BaseController b = NewBase("BASE_TANK_001");
            ProductionQueueManager.AddOrder(b, ProductionType.Flak, 3, _resources);
            ProductionQueueManager.Process(b);
            Assert.AreEqual("3 / 300", BaseMenuProductionQueueOption.CellCapacity(ProductionQueueManager.GetQueue(b)));
            Assert.AreEqual("RUNNING", BaseMenuProductionQueueOption.CellState(b, ProductionQueueManager.GetQueue(b)));
        }

        [Test]
        public void CellStrip_CompactStateOnlyForAutoPaused()
        {
            Assert.AreEqual("A-PAUSED", BaseMenuProductionQueueOption.CompactCellState("AUTO-PAUSED"));
            foreach (string word in new[] { "RUNNING", "WAITING", "PAUSED", "MAX FLAKS", "NOT YOURS", "EMPTY" })
                Assert.IsNull(BaseMenuProductionQueueOption.CompactCellState(word), word);
        }
    }
}
