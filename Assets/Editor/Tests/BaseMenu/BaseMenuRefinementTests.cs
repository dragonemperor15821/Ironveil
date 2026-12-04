using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace Ironveil.BaseMenu.Tests
{
    /// <summary>
    /// UI refinement phase 1 (2026-12-02): the enlarged Base Management Menu. Pure geometry with the project skin at
    /// common desktop resolutions (panel larger than before, aspect kept, always on screen, the hover information panel
    /// beside it without overlap wherever the screen is wide enough), text sizes of the information panel, and the
    /// cell hover / press feedback frame.
    /// </summary>
    public class BaseMenuRefinementTests
    {
        private static readonly Vector2[] Desktop =
        {
            new Vector2(1280, 720), new Vector2(1366, 768), new Vector2(1600, 900), new Vector2(1920, 1080),
            new Vector2(2560, 1440), new Vector2(3840, 2160),
        };

        private BaseMenuSkin _skin;
        private readonly List<Object> _created = new List<Object>();

        [SetUp]
        public void SetUp() => _skin = Resources.Load<BaseMenuSkin>(BaseMenuSkin.ResourcePath);

        [TearDown]
        public void TearDown()
        {
            foreach (Object o in _created) if (o != null) Object.DestroyImmediate(o);
            _created.Clear();
        }

        private static IEnumerable<Vector2> Anchors(Vector2 s)
        {
            yield return s * 0.5f;
            yield return new Vector2(s.x * 0.1f, s.y * 0.5f);
            yield return new Vector2(s.x * 0.9f, s.y * 0.5f);
            yield return new Vector2(s.x * 0.05f, s.y * 0.95f);
            yield return new Vector2(s.x * 0.95f, s.y * 0.05f);
        }

        private Vector2 OldSize(Vector2 screen) => BaseMenuView.ComputePanelSize(screen, _skin.layout.Aspect, 0.5f, _skin.maxScreenFraction, _skin.minHeightPixels);

        [Test]
        public void Skin_IsEnlarged_WithTheOldSizeAsReadableMinimum()
        {
            Assert.AreEqual(0.66f, _skin.screenHeightFraction, 1e-4f);
            Assert.AreEqual(0.5f, _skin.minimumHeightFraction, 1e-4f, "never smaller than before the refinement");
        }

        [Test]
        public void Panel_IsLargerThanBefore_AspectKept_OnScreen_AtEveryDesktopResolution()
        {
            foreach (Vector2 screen in Desktop)
            {
                Vector2 size = BaseMenuView.ComputeMenuSize(screen, _skin, _skin.layout.Aspect);
                Vector2 old = OldSize(screen);
                string at = $"{screen.x}x{screen.y}";
                Assert.Greater(size.y, old.y * 1.2f, at + ": at least 20% taller than before");
                Assert.AreEqual(_skin.layout.Aspect, size.x / size.y, 0.01f, at + ": artwork aspect kept (cells stay aligned)");
                foreach (Vector2 anchor in Anchors(screen))
                {
                    Rect r = BaseMenuView.ComputeNaturalPanel(screen, anchor, _skin, _skin.layout.Aspect);
                    Assert.GreaterOrEqual(r.xMin, 0f, at); Assert.GreaterOrEqual(r.yMin, 0f, at);
                    Assert.LessOrEqual(r.xMax, screen.x, at + " right edge"); Assert.LessOrEqual(r.yMax, screen.y, at + " top edge");
                }
            }
        }

        [Test]
        public void HoverPanel_FitsBesideTheMenu_WithoutOverlap_AtEveryDesktopResolution()
        {
            foreach (Vector2 screen in Desktop)
            {
                foreach (Vector2 anchor in Anchors(screen))
                {
                    Rect menu = BaseMenuView.ComputeNaturalPanel(screen, anchor, _skin, _skin.layout.Aspect);
                    float width = BaseMenuView.InfoPanelWidth(menu.height);
                    var size = new Vector2(width, Mathf.Min(screen.y - 24f, menu.height));
                    Rect cell = new Rect(menu.x + menu.width * 0.5f, menu.yMax - menu.height * 0.25f, 40f, 30f);
                    Rect info = BaseMenuInfoPanel.Place(screen, size, cell, menu, 12f, BaseMenuView.InfoPanelGapPixels);
                    string at = $"{screen.x}x{screen.y} base at {anchor}";
                    Assert.IsFalse(info.Overlaps(menu), $"{at}: info {info} over menu {menu}");
                    Assert.GreaterOrEqual(info.xMin, 0f, at); Assert.LessOrEqual(info.xMax, screen.x, at);
                }
            }
        }

        [Test]
        public void NarrowScreen_KeepsTheOldSize_NeverSmaller()
        {
            var screen = new Vector2(1024, 768);
            Vector2 size = BaseMenuView.ComputeMenuSize(screen, _skin, _skin.layout.Aspect);
            Assert.GreaterOrEqual(size.y, OldSize(screen).y, "1024x768: no smaller than before");
        }

        [Test]
        public void InfoPanel_WidthAndTextSizes_GrowWithTheMenu()
        {
            Assert.AreEqual(BaseMenuView.InfoPanelWidth(500f), BaseMenuFlakUpgradeOption.InfoWidth(500f), "one shared width for every option");
            float w1080 = BaseMenuView.InfoPanelWidth(BaseMenuView.ComputeMenuSize(new Vector2(1920, 1080), _skin, _skin.layout.Aspect).y);
            Assert.GreaterOrEqual(w1080, 440f, "1920x1080 hover panel is wider than the old 335 px");
            Assert.GreaterOrEqual(BaseMenuView.InfoPanelWidth(100f), 320f);
            Assert.LessOrEqual(BaseMenuView.InfoPanelWidth(5000f), 680f);

            var canvas = new GameObject("Canvas", typeof(RectTransform), typeof(Canvas));
            _created.Add(canvas);
            var panel = new BaseMenuInfoPanel(canvas.transform);
            var rows = new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>("Cost", "38 Gold") };
            panel.Show(new BaseMenuInfoPanel.Content { title = "UPGRADE", description = "Text", rows = rows }, new Rect(1400, 700, 50, 40),
                new Rect(300, 200, 1266, 713), new Vector2(1920, 1080), w1080);
            Assert.GreaterOrEqual(panel.Title.fontSize, 25, "title readable at 1080p");
            Assert.GreaterOrEqual(panel.Description.fontSize, 18, "body readable at 1080p");
            Assert.GreaterOrEqual(panel.Rows[0][1].fontSize, 18, "prices readable at 1080p");
            panel.Destroy();
        }

        [Test]
        public void InfoPanel_PreviewHeight_IsCappedToTheScreen()
        {
            var canvas = new GameObject("Canvas", typeof(RectTransform), typeof(Canvas));
            _created.Add(canvas);
            var tex = new Texture2D(64, 256);
            _created.Add(tex);
            Sprite tall = Sprite.Create(tex, new Rect(0, 0, 64, 256), Vector2.one * 0.5f);
            _created.Add(tall);
            var panel = new BaseMenuInfoPanel(canvas.transform);
            panel.Show(new BaseMenuInfoPanel.Content { title = "T", preview = tall }, new Rect(10, 10, 5, 5), new Rect(0, 0, 1, 1), new Vector2(1280, 720), 400f);
            float well = panel.Preview.transform.parent.GetComponent<LayoutElement>().preferredHeight;
            Assert.LessOrEqual(well, 720f * BaseMenuInfoPanel.PreviewMaxScreenFraction + 8.5f);
            panel.Destroy();
        }

        // ------------------------------------------------------------ cell feedback

        private BaseMenuCell NewCell(bool withOption)
        {
            var go = new GameObject("Cell", typeof(RectTransform));
            _created.Add(go);
            var content = new GameObject("Content", typeof(RectTransform));
            content.transform.SetParent(go.transform, false);
            if (withOption) new GameObject("Icon", typeof(RectTransform)).transform.SetParent(content.transform, false);
            BaseMenuCell cell = go.AddComponent<BaseMenuCell>();
            cell.Configure(0, 0, BaseMenuCellKind.Slot, new BaseMenuRowDefinition("Construction 1", BaseMenuRowKind.Construction, BaseMenuCategory.None, 0f, 1f, 0),
                (RectTransform)content.transform);
            return cell;
        }

        [Test]
        public void OptionCell_ShowsHoverFrame_AndClickFlash_EmptyCellShowsNothing()
        {
            BaseMenuCell option = NewCell(true);
            Assert.IsFalse(option.IsHighlighted);
            option.SetHovered(true);
            Assert.IsTrue(option.IsHighlighted, "hovered option cell is framed");
            Assert.AreEqual(BaseMenuCell.HoverFill, option.HoverFrame.GetComponent<Image>().color);
            Assert.AreEqual(4, option.HoverFrame.childCount, "four border edges");
            Assert.AreNotSame(option.Content, option.HoverFrame.parent, "the frame is not content: IsEmpty unaffected");
            Assert.IsFalse(option.IsEmpty);
            foreach (Graphic g in option.HoverFrame.GetComponentsInChildren<Graphic>(true)) Assert.IsFalse(g.raycastTarget, "never steals the pointer");

            option.Click();
            Assert.IsTrue(option.IsPressFlashing);
            Assert.AreEqual(BaseMenuCell.PressFill, option.HoverFrame.GetComponent<Image>().color, "brighter flash on click");
            option.SetHovered(false);
            Assert.IsTrue(option.IsHighlighted, "the flash finishes even when the pointer leaves");

            BaseMenuCell empty = NewCell(false);
            empty.SetHovered(true);
            empty.Click();
            Assert.IsFalse(empty.IsHighlighted, "empty cells give no feedback (nothing to do there)");
            Assert.IsNull(empty.HoverFrame);
        }
    }
}
