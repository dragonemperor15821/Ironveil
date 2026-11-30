using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace Ironveil.BaseMenu.Tests
{
    /// <summary>Row 2 Boxes 1-3 in the Base Management Menu: configs, artwork, cells and the hover content (pure).</summary>
    public class Row2BuildingOptionTests
    {
        private static BuildingUpgradeQuote Quote(BuildingType type, int level, BuildingUpgradeResult status, long gold)
        {
            BuildingUpgradeRules.TryGetUpgradeCost(type, level, out BuildingUpgradeCost cost);
            return new BuildingUpgradeQuote
            {
                type = type, currentLevel = level, maxLevel = 3, nextLevel = BuildingUpgradeRules.NextLevel(type, level), status = status,
                goldBalance = gold, cost = cost, hasModel = level > 0,
                missing = new List<KeyValuePair<Ironveil.Economy.ResourceType, long>>(),
                exceedsStorage = new List<KeyValuePair<Ironveil.Economy.ResourceType, long>>()
            };
        }

        private static string Row(BaseMenuInfoPanel.Content c, string key) => c.rows.FirstOrDefault(r => r.Key == key).Value;

        [Test]
        public void Configs_Row2Boxes_CompleteArtwork_Positions()
        {
            int column = 0;
            foreach (BuildingType t in BuildingUpgradeRules.Row2Types)
            {
                var config = Resources.Load<BuildingUpgradeOptionConfig>(BuildingUpgradeOptionConfig.ResourcePathFor(t));
                Assert.IsNotNull(config, t.ToString());
                Assert.AreEqual(t, config.buildingType);
                Assert.AreEqual(BuildingUpgradeMode.SingleLevel, config.mode);
                Assert.AreEqual(1, config.row, "Row 2");
                Assert.AreEqual(column++, config.column, "Box order: Military Office, Group Extension, Resource Optimiser");
                Assert.IsTrue(config.HasCompleteArtwork(), t + ": L1..L3 artwork");
                Assert.AreSame(config.ArtworkForLevel(1), config.CellArtwork(0), "not built: the cell shows the L1 image");
                Assert.AreSame(config.ArtworkForLevel(1), config.PreviewArtwork(0), "hover preview: L1 (what is built)");
                Assert.AreSame(config.ArtworkForLevel(3), config.PreviewArtwork(2));
                Assert.AreSame(config.ArtworkForLevel(3), config.CellArtwork(3));
            }
        }

        [Test]
        public void NotBuilt_OffersFreeConstruction()
        {
            var config = Resources.Load<BuildingUpgradeOptionConfig>(BuildingUpgradeOptionConfig.ResourcePathFor(BuildingType.GroupExtension));
            BuildingUpgradeQuote q = Quote(BuildingType.GroupExtension, 0, BuildingUpgradeResult.Available, 10);
            Assert.IsTrue(BaseMenuBuildingUpgradeOption.IsNotBuiltState(q));
            var rows = new List<KeyValuePair<string, string>>();
            BaseMenuInfoPanel.Content c = BaseMenuBuildingUpgradeOption.BuildContent(config, q, "Home", "HOME_BASE", true, null, rows);
            Assert.AreEqual("BUILD GROUP EXTENSION (L1, FREE)", c.title);
            Assert.AreEqual("Not built (max L3)", Row(c, "Current level"));
            Assert.AreEqual("L1", Row(c, "Next level"));
            Assert.AreEqual("Free", Row(c, "Cost"));
            Assert.AreEqual("None (not built)", Row(c, "Effect now"));
            Assert.AreEqual("+1 group limit", Row(c, "Effect at L1"));
            Assert.AreEqual("Click to build (free)", Row(c, "Availability"));
            Assert.IsNotNull(Row(c, "All your bases"));
        }

        [TestCase(BuildingType.ResourceOptimiser, 23)]
        [TestCase(BuildingType.MilitaryOffice, 31)]
        [TestCase(BuildingType.GroupExtension, 39)]
        public void Upgrade_ShowsGoldCost_Effects_InsufficientGold(BuildingType type, long price)
        {
            var config = Resources.Load<BuildingUpgradeOptionConfig>(BuildingUpgradeOptionConfig.ResourcePathFor(type));
            var rows = new List<KeyValuePair<string, string>>();
            BaseMenuInfoPanel.Content ok = BaseMenuBuildingUpgradeOption.BuildContent(config, Quote(type, 1, BuildingUpgradeResult.Available, 100), null, "B", false, null, rows);
            Assert.AreEqual($"UPGRADE {config.displayName.ToUpperInvariant()} TO L2", ok.title);
            Assert.AreEqual("L1 of 3", Row(ok, "Current level"));
            Assert.AreEqual($"{price} Gold", Row(ok, "Cost"));
            Assert.AreEqual(BaseMenuBuildingUpgradeOption.EffectText(type, 1), Row(ok, "Effect now"));
            Assert.AreEqual(BaseMenuBuildingUpgradeOption.EffectText(type, 2), Row(ok, "Effect at L2"));

            BuildingUpgradeQuote poor = Quote(type, 1, BuildingUpgradeResult.InsufficientGold, price - 1);
            BaseMenuInfoPanel.Content short1 = BaseMenuBuildingUpgradeOption.BuildContent(config, poor, null, "B", false, null, rows);
            Assert.AreEqual("Need 1 more Gold", Row(short1, "Availability"));

            BaseMenuInfoPanel.Content max = BaseMenuBuildingUpgradeOption.BuildContent(config, Quote(type, 3, BuildingUpgradeResult.AtMaximumLevel, 100), null, "B", false, null, rows);
            Assert.AreEqual("MAX LEVEL", Row(max, "Next level"));
            Assert.IsTrue(BaseMenuBuildingUpgradeOption.IsMaxLevelState(Quote(type, 3, BuildingUpgradeResult.AtMaximumLevel, 100)));
        }

        [Test]
        public void EffectTexts_MatchTheApprovedEffects()
        {
            Assert.AreEqual("+3 group limit", BaseMenuBuildingUpgradeOption.EffectText(BuildingType.GroupExtension, 3));
            Assert.AreEqual("+1,500 military capacity", BaseMenuBuildingUpgradeOption.EffectText(BuildingType.MilitaryOffice, 3));
            StringAssert.Contains("Aluminium 1 Gold/h", BaseMenuBuildingUpgradeOption.EffectText(BuildingType.ResourceOptimiser, 2));
            StringAssert.Contains("Iron (rate pending)", BaseMenuBuildingUpgradeOption.EffectText(BuildingType.ResourceOptimiser, 1));
            StringAssert.DoesNotContain("Aluminium", BaseMenuBuildingUpgradeOption.EffectText(BuildingType.ResourceOptimiser, 1));
            StringAssert.Contains("Fuel", BaseMenuBuildingUpgradeOption.EffectText(BuildingType.ResourceOptimiser, 3));
            Assert.IsNull(BaseMenuBuildingUpgradeOption.EffectText(BuildingType.MilitaryCentral, 2), "Row 1 has no Row 2 effect row");
        }
    }
}
