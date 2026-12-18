using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace Ironveil.BaseMenu.Tests
{
    /// <summary>
    /// The message shown over the empty troop boxes of the Heli types: which base types get it, its exact words, its place in
    /// the menu. The real menus of all nine captured base types are checked by CapturedBaseMenuPlayModeTests.
    /// </summary>
    public class TroopNoticeTests
    {
        private static readonly TroopBaseType[] Heli = { TroopBaseType.Heli, TroopBaseType.HeliNaval, TroopBaseType.HeliRail };
        private GameObject host;

        [TearDown]
        public void TearDown()
        {
            UnitEligibilityTable.Override = null;
            if (host != null) Object.DestroyImmediate(host);
        }

        private BaseMenuTroopNotice Build(out BaseMenuView view)
        {
            host = new GameObject("Notice Test Host");
            view = host.AddComponent<BaseMenuView>();
            Assert.IsTrue(view.EnsureBuilt());
            var notice = host.AddComponent<BaseMenuTroopNotice>();
            Assert.IsTrue(notice.TryBuild());
            return notice;
        }

        [Test]
        public void AppliesToTheThreeHeliTypes_AndToNoOtherBaseOfTheGame()
        {
            foreach (TroopBaseType type in TroopBaseTypes.All.Where(t => t != TroopBaseType.AirHeli)) // planned, no such base yet
                Assert.AreEqual(Heli.Contains(type), BaseMenuTroopNotice.AppliesTo(type), type.ToString());
        }

        [Test]
        public void HeliTypes_StillProduceNoTroop()
        {
            foreach (TroopBaseType t in Heli)
                foreach (UnitDefinition u in UnitCatalog.Load().units)
                    Assert.IsFalse(UnitEligibility.IsEligible(u, t), $"{t}: {u.displayName}");
        }

        [Test]
        public void FollowsTheEligibilityTable()
        {
            UnitEligibilityTable copy = Object.Instantiate(UnitEligibilityTable.Current);
            copy.entries[0].eligibleBaseTypes.Add(TroopBaseType.HeliRail);
            UnitEligibilityTable.Override = copy;
            Assert.IsFalse(BaseMenuTroopNotice.AppliesTo(TroopBaseType.HeliRail), "one eligible troop: no message");
            Assert.IsTrue(BaseMenuTroopNotice.AppliesTo(TroopBaseType.HeliNaval));
            UnitEligibilityTable.Override = null;
            Object.DestroyImmediate(copy);
        }

        [Test]
        public void NoBase_OrUnknownType_NoMessage()
        {
            Assert.IsFalse(BaseMenuTroopNotice.AppliesTo((BaseController)null));
            BaseMenuTroopNotice notice = Build(out _);
            notice.Refresh();
            Assert.IsFalse(notice.IsShown);
        }

        [Test]
        public void ExactMessage_CentredOnTheTroopBoxes_TakesNoClicks_CoversNoOtherOption()
        {
            BaseMenuTroopNotice notice = Build(out BaseMenuView view);
            Assert.AreEqual("Troop production not available for this base type yet.", notice.Text.text);
            Assert.IsTrue(notice.Banner.IsChildOf(view.Panel), "shown, hidden and scaled with the menu");
            Assert.IsFalse(notice.Banner.GetComponentsInChildren<Graphic>(true).Any(g => g.raycastTarget), "never blocks the menu");

            BaseMenuGridLayout layout = view.Layout;
            Assert.IsTrue(BaseMenuTroopNotice.TryGetBannerRect(layout, out Rect banner));
            Rect topLeft = layout.GetSlotPixelRect(2, 2), bottomRight = layout.GetSlotPixelRect(layout.RowCount - 1, layout.ColumnCount - 1);
            Assert.AreEqual((topLeft.xMin + bottomRight.xMax) * 0.5f, banner.center.x, 0.5f);
            Assert.AreEqual((topLeft.yMin + bottomRight.yMax) * 0.5f, banner.center.y, 0.5f);
            for (int r = 0; r < layout.RowCount; r++)
            {
                if (layout.rows[r].HasHeader) Assert.IsFalse(banner.Overlaps(layout.GetHeaderPixelRect(r)), "header " + r);
                else for (int c = 0; c < layout.ColumnCount; c++) Assert.IsFalse(banner.Overlaps(layout.GetSlotPixelRect(r, c)), $"building box {r},{c}");
            }

            Assert.IsFalse(banner.Overlaps(bottomRight), "Refill Ammunition");
        }

        [Test]
        public void WholeMessage_FitsOnOneLine_AtEveryResolution()
        {
            BaseMenuTroopNotice notice = Build(out BaseMenuView view);
            view.Panel.gameObject.SetActive(true);
            notice.Banner.gameObject.SetActive(true);
            foreach (Vector2 screen in new[] { new Vector2(1024, 768), new Vector2(1280, 720), new Vector2(1920, 1080), new Vector2(2560, 1440), new Vector2(3840, 2160) })
            {
                view.Panel.sizeDelta = BaseMenuView.ComputeMenuSize(screen, view.Skin, view.Layout.Aspect);
                Canvas.ForceUpdateCanvases();
                Text text = notice.Text;
                TextGenerator g = text.cachedTextGenerator;
                g.Invalidate();
                Assert.IsTrue(g.Populate(text.text, text.GetGenerationSettings(text.rectTransform.rect.size)));
                string at = $"{screen.x}x{screen.y}, font {g.fontSizeUsedForBestFit}";
                Assert.AreEqual(BaseMenuTroopNotice.Message.Length, g.characterCountVisible, at + ": nothing cut off");
                Assert.AreEqual(1, g.lineCount, at);
                Assert.GreaterOrEqual(g.fontSizeUsedForBestFit, 14, at + ": readable");
            }
        }
    }
}
