using System.Collections.Generic;
using System.Linq;
using Ironveil.Economy;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Ironveil.BaseMenu.Tests
{
    /// <summary>Row 1 Boxes 3-6: option configs, artwork and the pure hover / status text of BaseMenuBuildingUpgradeOption.</summary>
    public class BuildingUpgradeOptionTests
    {
        private static BuildingUpgradeOptionConfig Load(BuildingType t) =>
            Resources.Load<BuildingUpgradeOptionConfig>(BuildingUpgradeOptionConfig.ResourcePathFor(t));

        private static string Row(BaseMenuInfoPanel.Content c, string label)
        {
            foreach (KeyValuePair<string, string> r in c.rows) if (r.Key == label) return r.Value;
            return null;
        }

        private static BuildingUpgradeQuote Quote(BuildingType type, int level, BuildingUpgradeResult status, long gold = 100)
        {
            var q = new BuildingUpgradeQuote
            {
                type = type, currentLevel = level, maxLevel = BuildingUpgradeRules.MaxLevel(type),
                nextLevel = BuildingUpgradeRules.NextLevel(type, level), status = status, goldBalance = gold, hasModel = true,
                concreteBalance = 1_300_000, ironBalance = 900_000, aluminiumBalance = 400_000, fuelBalance = 100_000,
                concreteCapacity = 1_320_000, ironCapacity = 911_000, aluminiumCapacity = 406_000, fuelCapacity = 102_000,
                missing = new List<KeyValuePair<ResourceType, long>>(), exceedsStorage = new List<KeyValuePair<ResourceType, long>>(),
            };
            BuildingUpgradeRules.TryGetUpgradeCost(type, level, out q.cost);
            return q;
        }

        [Test]
        public void Configs_ExistForBoxes3To6_WithEveryLevelImage()
        {
            int column = 2;
            foreach (BuildingType t in BuildingUpgradeRules.UpgradableTypes)
            {
                BuildingUpgradeOptionConfig c = Load(t);
                Assert.IsNotNull(c, t.ToString());
                Assert.AreEqual(t, c.buildingType);
                Assert.AreEqual(0, c.row, t + " is in Row 1");
                Assert.AreEqual(column++, c.column, t + " box");
                Assert.IsTrue(c.HasCompleteArtwork(), t + " artwork L1..max");
                int max = BuildingUpgradeRules.MaxLevel(t);
                Assert.AreEqual(max, c.artwork.Select(a => a.sprite).Distinct().Count(), t + ": one distinct image per level");
                foreach (BuildingUpgradeOptionConfig.LevelArtwork a in c.artwork)
                {
                    Assert.AreEqual(new Vector2(357, 281), a.sprite.rect.size, $"{t} L{a.level} image size (same as the Flak images)");
                    StringAssert.Contains($"Level {a.level} ", AssetDatabase.GetAssetPath(a.sprite));
                }
            }

            FlakUpgradeOptionConfig box1 = Resources.Load<FlakUpgradeOptionConfig>(FlakUpgradeOptionConfig.ResourcePath);
            FlakBuildOptionConfig box2 = Resources.Load<FlakBuildOptionConfig>(FlakBuildOptionConfig.ResourcePath);
            Assert.AreEqual(0, box1.column, "Box 1 untouched");
            Assert.AreEqual(1, box2.column, "Box 2 untouched");
        }

        [Test]
        public void Artwork_CellShowsCurrent_PreviewShowsNext_MaxShowsMax()
        {
            foreach (BuildingType t in BuildingUpgradeRules.UpgradableTypes)
            {
                BuildingUpgradeOptionConfig c = Load(t);
                int max = BuildingUpgradeRules.MaxLevel(t);
                for (int level = 1; level <= max; level++)
                {
                    Assert.AreSame(c.ArtworkForLevel(level), c.CellArtwork(level), $"{t} cell L{level}");
                    Assert.AreSame(c.ArtworkForLevel(level < max ? level + 1 : max), c.PreviewArtwork(level), $"{t} preview at L{level}");
                }

                Assert.AreSame(c.ArtworkForLevel(1), c.CellArtwork(0), "corrupt level reads as L1");
                Assert.AreSame(c.ArtworkForLevel(max), c.CellArtwork(max + 3));
            }
        }

        [Test]
        public void HoverContent_GoldBuilding()
        {
            BuildingUpgradeOptionConfig c = Load(BuildingType.MilitaryCentral);
            var rows = new List<KeyValuePair<string, string>>();
            BaseMenuInfoPanel.Content content = BaseMenuBuildingUpgradeOption.BuildContent(c, Quote(BuildingType.MilitaryCentral, 3, BuildingUpgradeResult.Available), "Tank Base", "BASE_TANK_001", false, null, rows);
            Assert.AreEqual("UPGRADE MILITARY CENTRAL TO L4", content.title);
            Assert.AreSame(c.ArtworkForLevel(4), content.preview, "hover shows the next level");
            Assert.AreEqual("L3 of 10", Row(content, "Current level"));
            Assert.AreEqual("L4", Row(content, "Next level"));
            Assert.AreEqual("5 Gold", Row(content, "Cost"));
            Assert.AreEqual("100", Row(content, "Your Gold"));
            Assert.AreEqual("Click to upgrade", Row(content, "Availability"));

            content = BaseMenuBuildingUpgradeOption.BuildContent(Load(BuildingType.BaseCommand), Quote(BuildingType.BaseCommand, 1, BuildingUpgradeResult.InsufficientGold, 3), null, "B", false, null, rows);
            Assert.AreEqual("7 Gold", Row(content, "Cost"));
            Assert.AreEqual("Need 4 more Gold", Row(content, "Availability"));
            StringAssert.Contains("Not enough Gold: 7 needed, 3 available", content.description);
        }

        [Test]
        public void HoverContent_MaxLevel()
        {
            BuildingUpgradeOptionConfig c = Load(BuildingType.PowerPlant);
            var rows = new List<KeyValuePair<string, string>>();
            BuildingUpgradeQuote q = Quote(BuildingType.PowerPlant, 10, BuildingUpgradeResult.AtMaximumLevel);
            Assert.IsTrue(BaseMenuBuildingUpgradeOption.IsMaxLevelState(q));
            Assert.IsFalse(BaseMenuBuildingUpgradeOption.IsMaxLevelState(Quote(BuildingType.PowerPlant, 9, BuildingUpgradeResult.Available)));
            BaseMenuInfoPanel.Content content = BaseMenuBuildingUpgradeOption.BuildContent(c, q, null, "B", false, null, rows);
            Assert.AreEqual("POWER PLANT AT MAX LEVEL", content.title);
            Assert.AreEqual("MAX LEVEL", Row(content, "Next level"));
            Assert.AreEqual("MAX LEVEL", Row(content, "Availability"));
            Assert.IsNull(Row(content, "Cost"));
            Assert.AreSame(c.ArtworkForLevel(10), content.preview);
        }

        [Test]
        public void HoverContent_Factory_ShowsMaterials_HomeBonus_AndStorageShortfall()
        {
            BuildingUpgradeOptionConfig c = Load(BuildingType.FactoryRefinery);
            var rows = new List<KeyValuePair<string, string>>();
            BaseMenuInfoPanel.Content content = BaseMenuBuildingUpgradeOption.BuildContent(c, Quote(BuildingType.FactoryRefinery, 1, BuildingUpgradeResult.Available), "Home Base", "HOME_BASE", true, null, rows);
            Assert.AreEqual("UPGRADE FACTORY TO L2", content.title);
            Assert.AreEqual("1,250,000 (you 1,300,000 / 1,320,000)", Row(content, "Concrete"));
            Assert.AreEqual("850,000 (you 900,000 / 911,000)", Row(content, "Iron"));
            Assert.AreEqual("390,000 (you 400,000 / 406,000)", Row(content, "Aluminium"));
            Assert.AreEqual("98,000 (you 100,000 / 102,000)", Row(content, "Fuel"));
            Assert.AreEqual("+20,000 C, +12,000 I, +8,000 A, +2,000 F", Row(content, "Home storage bonus"), "bonus at the NEXT level (L2)");
            Assert.IsNull(Row(content, "Your Gold"), "Factory costs no Gold");

            content = BaseMenuBuildingUpgradeOption.BuildContent(c, Quote(BuildingType.FactoryRefinery, 1, BuildingUpgradeResult.Available), "Tank", "BASE_TANK_001", false, null, rows);
            Assert.IsNull(Row(content, "Home storage bonus"), "only the Home Base gets the special bonus");

            BuildingUpgradeQuote q = Quote(BuildingType.FactoryRefinery, 3, BuildingUpgradeResult.StorageInsufficient);
            q.exceedsStorage.Add(new KeyValuePair<ResourceType, long>(ResourceType.Concrete, 110_000));
            content = BaseMenuBuildingUpgradeOption.BuildContent(c, q, "Home Base", "HOME_BASE", true, null, rows);
            Assert.AreEqual("Needs more storage", Row(content, "Availability"));
            StringAssert.Contains("Capture more bases", content.description);
            StringAssert.Contains("110,000 Concrete", content.description);
        }

        [Test]
        public void HoverContent_NotOwnedBase_ShowsUnavailable_NoPrice()
        {
            foreach (BuildingType t in BuildingUpgradeRules.UpgradableTypes)
            {
                BuildingUpgradeOptionConfig c = Load(t);
                var rows = new List<KeyValuePair<string, string>>();
                BaseMenuInfoPanel.Content content = BaseMenuBuildingUpgradeOption.BuildContent(c, Quote(t, 2, BuildingUpgradeResult.NotOwned), "Tank Base", "BASE_TANK_001", false, null, rows);
                Assert.AreEqual($"{c.displayName.ToUpperInvariant()} UPGRADE UNAVAILABLE", content.title, t.ToString());
                StringAssert.Contains("you do not control this base", content.description);
                Assert.AreEqual("L2 of " + BuildingUpgradeRules.MaxLevel(t), Row(content, "Current level"));
                Assert.AreEqual("Not your base", Row(content, "Availability"));
                Assert.IsNull(Row(content, "Cost"), "no price offered");
                Assert.IsNull(Row(content, "Concrete"));
                Assert.IsNull(Row(content, "Next level"));
                Assert.IsFalse(BaseMenuBuildingUpgradeOption.IsMaxLevelState(Quote(t, 2, BuildingUpgradeResult.NotOwned)));
            }
        }

        [Test]
        public void CostText_Formats()
        {
            Assert.AreEqual("5 Gold", BaseMenuBuildingUpgradeOption.CostText(BuildingUpgradeCost.FromGold(5)));
            Assert.AreEqual("1,250,000 Concrete, 850,000 Iron, 390,000 Aluminium, 98,000 Fuel",
                BaseMenuBuildingUpgradeOption.CostText(BuildingUpgradeCost.FromMaterials(1_250_000, 850_000, 390_000, 98_000)));
        }
    }
}
