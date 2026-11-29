using System.Collections.Generic;
using System.Linq;
using Ironveil.Economy;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Ironveil.BaseMenu.Tests
{
    /// <summary>Row 1 Boxes 7-9: MAX option configs, artwork and the pure hover / status text in MAX mode.</summary>
    public class BuildingMaxUpgradeOptionTests
    {
        private static BuildingUpgradeOptionConfig LoadMax(BuildingType t) =>
            Resources.Load<BuildingUpgradeOptionConfig>(BuildingUpgradeOptionConfig.ResourcePathFor(t, BuildingUpgradeMode.Max));

        private static string Row(BaseMenuInfoPanel.Content c, string label)
        {
            foreach (KeyValuePair<string, string> r in c.rows) if (r.Key == label) return r.Value;
            return null;
        }

        private static BuildingUpgradeQuote MaxQuote(BuildingType type, int level, BuildingUpgradeResult status, long gold = 10_000, long economy = 1_000)
        {
            int max = BuildingUpgradeRules.MaxLevel(type);
            var q = new BuildingUpgradeQuote
            {
                type = type, isMax = true, currentLevel = level, maxLevel = max, nextLevel = level < max ? max : 0, status = status,
                goldBalance = gold, economyBalance = economy, hasModel = true,
                missing = new List<KeyValuePair<ResourceType, long>>(), exceedsStorage = new List<KeyValuePair<ResourceType, long>>(),
            };
            BuildingUpgradeRules.TryGetMaxUpgradeCost(type, level, out q.cost);
            return q;
        }

        private static BaseMenuInfoPanel.Content Content(BuildingType t, BuildingUpgradeQuote q) =>
            BaseMenuBuildingUpgradeOption.BuildContent(LoadMax(t), q, "Tank Base", "BASE_TANK_001", false, null, new List<KeyValuePair<string, string>>());

        [Test]
        public void MaxConfigs_Boxes7To9_Columns6To8_MaxArtwork()
        {
            var expected = new (BuildingType type, int column, string image, string name)[]
            {
                (BuildingType.MilitaryCentral, 6, "Level 10 Military Central.png", "Military Central"),
                (BuildingType.PowerPlant, 7, "Level 10 Power Plant.png", "Power Plant"),
                (BuildingType.FactoryRefinery, 8, "Level 5 Factory Refinery.png", "Factory"),
            };
            foreach (var e in expected)
            {
                BuildingUpgradeOptionConfig c = LoadMax(e.type);
                Assert.IsNotNull(c, e.type.ToString());
                Assert.AreEqual(BuildingUpgradeMode.Max, c.mode);
                Assert.AreEqual(e.type, c.buildingType);
                Assert.AreEqual(0, c.row, "Row 1");
                Assert.AreEqual(e.column, c.column, e.type + " column");
                Assert.AreEqual(e.name, c.displayName);
                Assert.AreEqual("MAXED OUT", c.maxLevelLabel);
                Assert.IsTrue(c.HasCompleteArtwork());
                int max = BuildingUpgradeRules.MaxLevel(e.type);
                StringAssert.EndsWith(e.image, AssetDatabase.GetAssetPath(c.ArtworkForLevel(max)));
                for (int level = 1; level <= max; level++)
                {
                    Assert.AreSame(c.ArtworkForLevel(max), c.CellArtwork(level), "MAX cell always shows the maximum level");
                    Assert.AreSame(c.ArtworkForLevel(max), c.PreviewArtwork(level));
                }
            }

            // Boxes 1-6 configs unchanged.
            int col = 2;
            foreach (BuildingType t in BuildingUpgradeRules.UpgradableTypes)
            {
                BuildingUpgradeOptionConfig single = Resources.Load<BuildingUpgradeOptionConfig>(BuildingUpgradeOptionConfig.ResourcePathFor(t));
                Assert.AreEqual(BuildingUpgradeMode.SingleLevel, single.mode, t.ToString());
                Assert.AreEqual(col++, single.column);
                Assert.AreSame(single, Resources.Load<BuildingUpgradeOptionConfig>(BuildingUpgradeOptionConfig.ResourcePathFor(t, BuildingUpgradeMode.SingleLevel)));
            }

            Assert.AreEqual(0, Resources.Load<FlakUpgradeOptionConfig>(FlakUpgradeOptionConfig.ResourcePath).column);
            Assert.AreEqual(1, Resources.Load<FlakBuildOptionConfig>(FlakBuildOptionConfig.ResourcePath).column);
            Assert.IsNull(BuildingUpgradeOptionConfig.ResourcePathFor(BuildingType.BaseCommand, BuildingUpgradeMode.Max));
        }

        [Test]
        public void Hover_GoldMax_ShowsTargetCostAndAvailability()
        {
            BaseMenuInfoPanel.Content c = Content(BuildingType.MilitaryCentral, MaxQuote(BuildingType.MilitaryCentral, 3, BuildingUpgradeResult.Available));
            Assert.AreEqual("MAX MILITARY CENTRAL TO L10", c.title);
            Assert.AreSame(LoadMax(BuildingType.MilitaryCentral).ArtworkForLevel(10), c.preview);
            Assert.AreEqual("L3 of 10", Row(c, "Current level"));
            Assert.AreEqual("L10", Row(c, "Target level"));
            Assert.AreEqual("50 Gold", Row(c, "Cost"));
            Assert.AreEqual("10,000", Row(c, "Your Gold"));
            Assert.AreEqual("Click to max out", Row(c, "Availability"));
            Assert.IsNull(Row(c, "Next level"), "MAX shows the target, not a single next level");

            c = Content(BuildingType.PowerPlant, MaxQuote(BuildingType.PowerPlant, 1, BuildingUpgradeResult.InsufficientGold, gold: 30));
            Assert.AreEqual("MAX POWER PLANT TO L10", c.title);
            Assert.AreEqual("Need 20 more Gold", Row(c, "Availability"));
            StringAssert.Contains("Not enough Gold: 50 needed, 30 available", c.description);
        }

        [Test]
        public void Hover_FactoryMax_ShowsEconomyAndGold_AndInsufficientEconomy()
        {
            BaseMenuInfoPanel.Content c = Content(BuildingType.FactoryRefinery, MaxQuote(BuildingType.FactoryRefinery, 2, BuildingUpgradeResult.Available));
            Assert.AreEqual("MAX FACTORY TO L5", c.title);
            Assert.AreEqual("L2 of 5", Row(c, "Current level"));
            Assert.AreEqual("L5", Row(c, "Target level"));
            Assert.AreEqual("75 (you 1,000)", Row(c, "Economy"));
            Assert.AreEqual("15 (you 10,000)", Row(c, "Gold"));
            Assert.IsNull(Row(c, "Concrete"), "no materials");
            Assert.IsNull(Row(c, "Home storage bonus"));

            BuildingUpgradeQuote q = MaxQuote(BuildingType.FactoryRefinery, 1, BuildingUpgradeResult.InsufficientEconomy, economy: 40);
            q.missing.Add(new KeyValuePair<ResourceType, long>(ResourceType.Economy, 60));
            c = Content(BuildingType.FactoryRefinery, q);
            Assert.AreEqual("INSUFFICIENT ECONOMY", Row(c, "Availability"));
            StringAssert.Contains("INSUFFICIENT ECONOMY: 100 needed, 40 available (60 short)", c.description);

            q = MaxQuote(BuildingType.FactoryRefinery, 1, BuildingUpgradeResult.InsufficientResources, gold: 5, economy: 40);
            Assert.AreEqual("Need more Gold and Economy", Row(Content(BuildingType.FactoryRefinery, q), "Availability"));
        }

        [Test]
        public void Hover_MaxedOut_NoOffer()
        {
            foreach (BuildingType t in BuildingUpgradeRules.MaxUpgradeTypes)
            {
                int max = BuildingUpgradeRules.MaxLevel(t);
                BuildingUpgradeQuote q = MaxQuote(t, max, BuildingUpgradeResult.AtMaximumLevel);
                Assert.IsTrue(BaseMenuBuildingUpgradeOption.IsMaxLevelState(q));
                BaseMenuInfoPanel.Content c = Content(t, q);
                Assert.AreEqual($"{LoadMax(t).displayName.ToUpperInvariant()} MAXED OUT", c.title);
                Assert.AreEqual("MAXED OUT", Row(c, "Target level"));
                Assert.AreEqual("MAXED OUT", Row(c, "Availability"));
                Assert.IsNull(Row(c, "Cost")); Assert.IsNull(Row(c, "Gold")); Assert.IsNull(Row(c, "Economy"));
                StringAssert.StartsWith("MAXED OUT", BaseMenuBuildingUpgradeOption.StatusText(q));
            }
        }

        [Test]
        public void Hover_NotOwned_AndMissingBuilding()
        {
            BaseMenuInfoPanel.Content c = Content(BuildingType.PowerPlant, MaxQuote(BuildingType.PowerPlant, 4, BuildingUpgradeResult.NotOwned));
            Assert.AreEqual("POWER PLANT UPGRADE UNAVAILABLE", c.title);
            Assert.AreEqual("Not your base", Row(c, "Availability"));
            Assert.IsNull(Row(c, "Cost"), "no offer on a base the player does not own");

            BuildingUpgradeQuote missing = MaxQuote(BuildingType.FactoryRefinery, 1, BuildingUpgradeResult.BuildingMissing);
            missing.hasModel = false;
            c = Content(BuildingType.FactoryRefinery, missing);
            Assert.AreEqual("FACTORY UPGRADE UNAVAILABLE", c.title);
            Assert.AreEqual("Building missing", Row(c, "Availability"));
            Assert.IsNull(Row(c, "Economy"));

            BuildingUpgradeQuote failed = MaxQuote(BuildingType.FactoryRefinery, 1, BuildingUpgradeResult.ReplacementFailed);
            StringAssert.Contains("could not be replaced", BaseMenuBuildingUpgradeOption.StatusText(failed));
        }

        [Test]
        public void CostText_IncludesEconomy()
        {
            BuildingUpgradeRules.TryGetMaxUpgradeCost(BuildingType.FactoryRefinery, 1, out BuildingUpgradeCost cost);
            Assert.AreEqual("100 Economy, 15 Gold", BaseMenuBuildingUpgradeOption.CostText(cost));
        }
    }
}
