using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Ironveil.BaseMenu.Tests
{
    /// <summary>
    /// Row 2 Boxes 4-6 in the Base Management Menu (Jammer Tower, Sight Tower, Detector): config assets, cells, resource
    /// paths, the level images, price-aware badges and texts (Jammer / Sight: BUILD - 39 GOLD / UPGRADE - 99 GOLD / MAX LEVEL;
    /// Detector, single level with the L2 artwork: BUILD - 99 GOLD / ACTIVE - MAX), the hover content (both installations in
    /// one purchase, no effect rows) and the Boxes 1-3 regression. Pure.
    /// </summary>
    public class Row2InstallationOptionTests
    {
        private static readonly BuildingType[] Installations = { BuildingType.JammerTower, BuildingType.SightTower, BuildingType.Detector };
        private static readonly string[] Names = { "Jammer Tower", "Sight Tower", "Detector" };
        private const string DetectorArtPath = "Assets/IRONVEIL/UI/Detector/Level 2 Detector.png";

        private static BuildingUpgradeOptionConfig Config(BuildingType t) =>
            Resources.Load<BuildingUpgradeOptionConfig>(BuildingUpgradeOptionConfig.ResourcePathFor(t));

        private static BuildingUpgradeQuote Quote(BuildingType type, int level, BuildingUpgradeResult status, long gold)
        {
            BuildingUpgradeRules.TryGetUpgradeCost(type, level, out BuildingUpgradeCost cost);
            return new BuildingUpgradeQuote
            {
                type = type, currentLevel = level, maxLevel = BuildingUpgradeRules.MaxLevel(type), nextLevel = BuildingUpgradeRules.NextLevel(type, level),
                status = status, goldBalance = gold, cost = cost, hasModel = level > 0,
                missing = new List<KeyValuePair<Ironveil.Economy.ResourceType, long>>(),
                exceedsStorage = new List<KeyValuePair<Ironveil.Economy.ResourceType, long>>()
            };
        }

        private static string Row(BaseMenuInfoPanel.Content c, string key) => c.rows.FirstOrDefault(r => r.Key == key).Value;
        private static bool HasRow(BaseMenuInfoPanel.Content c, string key) => c.rows.Any(r => r.Key == key);

        [Test]
        public void ResourcePaths_Configs_Positions_Row2Columns3to5()
        {
            CollectionAssert.AreEqual(new[] { "IronveilJammerTowerUpgradeOption", "IronveilSightTowerUpgradeOption", "IronveilDetectorUpgradeOption" },
                Installations.Select(BuildingUpgradeOptionConfig.ResourcePathFor).ToArray());
            for (int i = 0; i < 3; i++)
            {
                Assert.AreEqual(BuildingUpgradeOptionConfig.ResourcePathFor(Installations[i]),
                    BuildingUpgradeOptionConfig.ResourcePathFor(Installations[i], BuildingUpgradeMode.SingleLevel));
                Assert.IsNull(BuildingUpgradeOptionConfig.ResourcePathFor(Installations[i], BuildingUpgradeMode.Max), "no MAX option");
                BuildingUpgradeOptionConfig c = Config(Installations[i]);
                Assert.IsNotNull(c, Installations[i].ToString());
                Assert.AreEqual($"Assets/UI/Resources/{BuildingUpgradeOptionConfig.ResourcePathFor(Installations[i])}.asset", AssetDatabase.GetAssetPath(c));
                Assert.AreEqual(Installations[i], c.buildingType);
                Assert.AreEqual(BuildingUpgradeMode.SingleLevel, c.mode);
                Assert.AreEqual(Names[i], c.displayName);
                Assert.AreEqual(1, c.row, "Row 2");
                Assert.AreEqual(3 + i, c.column, "Box 4..6 = columns 3..5");
                Assert.AreEqual(Installations[i] == BuildingType.Detector ? "ACTIVE - MAX" : "MAX LEVEL", c.maxLevelLabel);
                Assert.AreEqual(0.08f, c.cellPadding, 0f, "same as Boxes 1-3");
                Assert.AreEqual(0.35f, c.clickGuardSeconds, 0f, "same double-click guard as Boxes 1-3");
                StringAssert.Contains("one on each side of the entrance", c.description);
            }

            // Boxes 1-3 untouched: columns 0..2.
            int column = 0;
            foreach (BuildingType t in BuildingUpgradeRules.Row2Types)
            {
                Assert.AreEqual(1, Config(t).row);
                Assert.AreEqual(column++, Config(t).column);
            }
        }

        [Test]
        public void Artwork_JammerSightTwoLevels_DetectorSingleL2Image_357x281()
        {
            for (int i = 0; i < 2; i++)
            {
                BuildingUpgradeOptionConfig c = Config(Installations[i]);
                Assert.IsTrue(c.HasCompleteArtwork(), Names[i]);
                Assert.AreEqual(2, c.artwork.Length);
                for (int level = 1; level <= 2; level++)
                {
                    Sprite s = c.ArtworkForLevel(level);
                    Assert.AreEqual($"Assets/IRONVEIL/UI/{Names[i]}/Level {level} {Names[i]}.png", AssetDatabase.GetAssetPath(s));
                    Assert.AreEqual(357f, s.rect.width); Assert.AreEqual(281f, s.rect.height);
                    var imp = (TextureImporter)AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(s));
                    var reference = (TextureImporter)AssetImporter.GetAtPath("Assets/IRONVEIL/UI/Military Office/Level 1 Military Office.png");
                    Assert.AreEqual(reference.textureType, imp.textureType);
                    Assert.AreEqual(reference.spriteImportMode, imp.spriteImportMode);
                    Assert.AreEqual(reference.mipmapEnabled, imp.mipmapEnabled);
                    Assert.AreEqual(reference.textureCompression, imp.textureCompression, "same import settings as the Row 2 Box 1-3 images");
                }

                Assert.AreNotSame(c.ArtworkForLevel(1), c.ArtworkForLevel(2), "level-specific images");
                Assert.AreSame(c.ArtworkForLevel(1), c.CellArtwork(0), "not built: the cell shows L1");
                Assert.AreSame(c.ArtworkForLevel(1), c.PreviewArtwork(0), "hover preview while not built: L1");
                Assert.AreSame(c.ArtworkForLevel(1), c.CellArtwork(1));
                Assert.AreSame(c.ArtworkForLevel(2), c.PreviewArtwork(1), "hover preview at L1: L2");
                Assert.AreSame(c.ArtworkForLevel(2), c.CellArtwork(2));
                Assert.AreSame(c.ArtworkForLevel(2), c.PreviewArtwork(2), "at the maximum: L2");
            }

            // Detector: one level, shown with the existing L2 Detector image from the start; no L1 image is referenced.
            BuildingUpgradeOptionConfig d = Config(BuildingType.Detector);
            Assert.IsTrue(d.HasCompleteArtwork());
            Assert.AreEqual(1, d.artwork.Length);
            Sprite art = d.ArtworkForLevel(1);
            Assert.AreEqual(DetectorArtPath, AssetDatabase.GetAssetPath(art));
            Assert.AreEqual(357f, art.rect.width); Assert.AreEqual(281f, art.rect.height);
            Assert.IsNull(d.ArtworkForLevel(2));
            Assert.AreSame(art, d.CellArtwork(0), "not built: the cell already shows the L2 Detector image");
            Assert.AreSame(art, d.PreviewArtwork(0), "hover preview while not built");
            Assert.AreSame(art, d.CellArtwork(1), "built (active)");
            Assert.AreSame(art, d.PreviewArtwork(1));
            Assert.IsFalse(d.artwork.Any(a => AssetDatabase.GetAssetPath(a.sprite).Contains("Level 1 Detector")), "no L1 Detector artwork");
        }

        [TestCase(BuildingType.JammerTower)]
        [TestCase(BuildingType.SightTower)]
        public void NotBuilt_Build39Gold_BothSides_NoEffectRows(BuildingType t)
        {
            BuildingUpgradeOptionConfig c = Config(t);
            BuildingUpgradeQuote q = Quote(t, 0, BuildingUpgradeResult.Available, 1000);
            Assert.IsTrue(BaseMenuBuildingUpgradeOption.IsNotBuiltState(q));
            Assert.AreEqual("BUILD - 39 GOLD", BaseMenuBuildingUpgradeOption.CellBadgeText(c, q));
            var rows = new List<KeyValuePair<string, string>>();
            BaseMenuInfoPanel.Content content = BaseMenuBuildingUpgradeOption.BuildContent(c, q, "Home", "HOME_BASE", true, null, rows);
            string upper = c.displayName.ToUpperInvariant();
            Assert.AreEqual($"BUILD {upper} (L1, 39 GOLD)", content.title);
            Assert.AreSame(c.ArtworkForLevel(1), content.preview);
            StringAssert.Contains("builds BOTH installations", content.description);
            StringAssert.Contains("each side of the entrance", content.description);
            Assert.AreEqual("Not built (max L2)", Row(content, "Current level"));
            Assert.AreEqual("L1", Row(content, "Next level"));
            Assert.AreEqual("39 Gold", Row(content, "Cost"));
            Assert.AreEqual("2 (both sides of the entrance, one purchase)", Row(content, "Installations"));
            Assert.AreEqual("Click to build (39 Gold)", Row(content, "Availability"));
            Assert.AreEqual("1,000", Row(content, "Your Gold"));
            Assert.IsFalse(content.rows.Any(r => r.Key.StartsWith("Effect")), "no gameplay effect rows");
            Assert.IsFalse(HasRow(content, "All your bases"));
            StringAssert.DoesNotContain("designated slot", content.description, "no single-slot construction note");
            Assert.AreEqual("Available: click to build both installations for 39 Gold.", BaseMenuBuildingUpgradeOption.StatusText(q));
        }

        [TestCase(BuildingType.JammerTower)]
        [TestCase(BuildingType.SightTower)]
        public void Level1_Upgrade99Gold_PreviewL2_BothSidesTogether(BuildingType t)
        {
            BuildingUpgradeOptionConfig c = Config(t);
            BuildingUpgradeQuote q = Quote(t, 1, BuildingUpgradeResult.Available, 500);
            Assert.IsFalse(BaseMenuBuildingUpgradeOption.IsNotBuiltState(q));
            Assert.AreEqual("UPGRADE - 99 GOLD", BaseMenuBuildingUpgradeOption.CellBadgeText(c, q));
            var rows = new List<KeyValuePair<string, string>>();
            BaseMenuInfoPanel.Content content = BaseMenuBuildingUpgradeOption.BuildContent(c, q, null, "B", false, null, rows);
            Assert.AreEqual($"UPGRADE {c.displayName.ToUpperInvariant()} TO L2", content.title);
            Assert.AreSame(c.ArtworkForLevel(2), content.preview);
            StringAssert.Contains("upgrades BOTH", content.description);
            StringAssert.Contains("together to L2", content.description);
            Assert.AreEqual("L1 of 2", Row(content, "Current level"));
            Assert.AreEqual("L2", Row(content, "Next level"));
            Assert.AreEqual("99 Gold", Row(content, "Cost"));
            Assert.AreEqual("Click to upgrade (99 Gold)", Row(content, "Availability"));
            Assert.IsFalse(content.rows.Any(r => r.Key.StartsWith("Effect")));

            BuildingUpgradeQuote poor = Quote(t, 1, BuildingUpgradeResult.InsufficientGold, 98);
            Assert.AreEqual("UPGRADE - 99 GOLD", BaseMenuBuildingUpgradeOption.CellBadgeText(c, poor), "the price stays visible");
            BaseMenuInfoPanel.Content shortContent = BaseMenuBuildingUpgradeOption.BuildContent(c, poor, null, "B", false, null, rows);
            Assert.AreEqual("Need 1 more Gold", Row(shortContent, "Availability"));
            StringAssert.Contains("Not enough Gold: 99 needed, 98 available", shortContent.description);
        }

        [TestCase(BuildingType.JammerTower)]
        [TestCase(BuildingType.SightTower)]
        public void Level2_MaxLevel_NoFurtherPurchase(BuildingType t)
        {
            BuildingUpgradeOptionConfig c = Config(t);
            BuildingUpgradeQuote q = Quote(t, 2, BuildingUpgradeResult.AtMaximumLevel, 500);
            Assert.IsTrue(BaseMenuBuildingUpgradeOption.IsMaxLevelState(q));
            Assert.AreEqual("MAX LEVEL", BaseMenuBuildingUpgradeOption.CellBadgeText(c, q));
            var rows = new List<KeyValuePair<string, string>>();
            BaseMenuInfoPanel.Content content = BaseMenuBuildingUpgradeOption.BuildContent(c, q, null, "B", false, null, rows);
            Assert.AreEqual($"{c.displayName.ToUpperInvariant()} AT MAX LEVEL", content.title);
            Assert.AreSame(c.ArtworkForLevel(2), content.preview);
            Assert.AreEqual("L2 of 2", Row(content, "Current level"));
            Assert.AreEqual("MAX LEVEL", Row(content, "Next level"));
            Assert.AreEqual("MAX LEVEL", Row(content, "Availability"));
            Assert.IsFalse(HasRow(content, "Cost"), "no price offered");
            Assert.AreEqual($"The {c.displayName} on this base is at L2, the highest level. No further upgrade is available.\n" +
                            "Both installations, one on each side of the entrance, are fully upgraded.", content.description,
                "MAX LEVEL explanation kept, the level is stated once");
            Assert.AreEqual(1, System.Text.RegularExpressions.Regex.Matches(content.description, "L2").Count, "no repeated L2 wording");
        }

        [Test]
        public void Detector_NotBuilt_Build99Gold_BothSides_L2Artwork()
        {
            BuildingUpgradeOptionConfig c = Config(BuildingType.Detector);
            BuildingUpgradeQuote q = Quote(BuildingType.Detector, 0, BuildingUpgradeResult.Available, 1000);
            Assert.AreEqual(1, q.maxLevel); Assert.AreEqual(1, q.nextLevel); Assert.AreEqual(99, q.cost.gold);
            Assert.IsTrue(BaseMenuBuildingUpgradeOption.IsNotBuiltState(q));
            Assert.AreEqual("BUILD - 99 GOLD", BaseMenuBuildingUpgradeOption.CellBadgeText(c, q));
            var rows = new List<KeyValuePair<string, string>>();
            BaseMenuInfoPanel.Content content = BaseMenuBuildingUpgradeOption.BuildContent(c, q, "Home", "HOME_BASE", true, null, rows);
            Assert.AreEqual("BUILD DETECTOR (99 GOLD)", content.title);
            Assert.AreEqual(DetectorArtPath, AssetDatabase.GetAssetPath(content.preview));
            StringAssert.Contains("builds BOTH installations", content.description);
            StringAssert.Contains("each side of the entrance", content.description);
            StringAssert.Contains("Single level: no upgrade afterwards", content.description);
            StringAssert.DoesNotContain("L1", content.description);
            StringAssert.DoesNotContain("L1", content.title);
            Assert.AreEqual("Not built (single level)", Row(content, "Current level"));
            Assert.AreEqual("Active (only level)", Row(content, "Next level"));
            Assert.AreEqual("99 Gold", Row(content, "Cost"));
            Assert.AreEqual("2 (both sides of the entrance, one purchase)", Row(content, "Installations"));
            Assert.AreEqual("Click to build (99 Gold)", Row(content, "Availability"));
            Assert.IsFalse(content.rows.Any(r => r.Key.StartsWith("Effect")), "no gameplay effect rows");
            Assert.AreEqual("Available: click to build both installations for 99 Gold.", BaseMenuBuildingUpgradeOption.StatusText(q));

            BuildingUpgradeQuote poor = Quote(BuildingType.Detector, 0, BuildingUpgradeResult.InsufficientGold, 98);
            Assert.AreEqual("BUILD - 99 GOLD", BaseMenuBuildingUpgradeOption.CellBadgeText(c, poor), "the price stays visible");
            BaseMenuInfoPanel.Content shortContent = BaseMenuBuildingUpgradeOption.BuildContent(c, poor, null, "B", false, null, rows);
            Assert.AreEqual("Need 1 more Gold", Row(shortContent, "Availability"));
            StringAssert.Contains("Not enough Gold: 99 needed, 98 available", shortContent.description);
        }

        [Test]
        public void Detector_Built_ActiveMax_NoFurtherPurchase()
        {
            BuildingUpgradeOptionConfig c = Config(BuildingType.Detector);
            BuildingUpgradeQuote q = Quote(BuildingType.Detector, 1, BuildingUpgradeResult.AtMaximumLevel, 500);
            Assert.AreEqual(0, q.nextLevel, "no upgrade after construction");
            Assert.IsTrue(BaseMenuBuildingUpgradeOption.IsMaxLevelState(q));
            Assert.AreEqual("ACTIVE - MAX", BaseMenuBuildingUpgradeOption.CellBadgeText(c, q));
            var rows = new List<KeyValuePair<string, string>>();
            BaseMenuInfoPanel.Content content = BaseMenuBuildingUpgradeOption.BuildContent(c, q, null, "B", false, null, rows);
            Assert.AreEqual("DETECTOR ACTIVE", content.title);
            Assert.AreEqual(DetectorArtPath, AssetDatabase.GetAssetPath(content.preview));
            Assert.AreEqual("Active (single level)", Row(content, "Current level"));
            Assert.AreEqual("None (ACTIVE - MAX)", Row(content, "Next level"));
            Assert.AreEqual("ACTIVE (MAX)", Row(content, "Availability"));
            Assert.IsFalse(HasRow(content, "Cost"), "no price offered");
            Assert.AreEqual("The Detector on this base is built and active. It has a single level: no further purchase is available.\n" +
                            "Both installations, one on each side of the entrance, are active.", content.description);
            Assert.AreEqual("ACTIVE: single level, no further purchase.", BaseMenuBuildingUpgradeOption.StatusText(q));
        }

        [Test]
        public void Restrictions_NotOwned_Fallen_PairMismatch_NoBase()
        {
            BuildingUpgradeOptionConfig c = Config(BuildingType.Detector);
            var rows = new List<KeyValuePair<string, string>>();
            BuildingUpgradeQuote notOwned = Quote(BuildingType.Detector, 0, BuildingUpgradeResult.NotOwned, 500);
            BaseMenuInfoPanel.Content n = BaseMenuBuildingUpgradeOption.BuildContent(c, notOwned, null, "B", false, null, rows);
            Assert.AreEqual("DETECTOR UPGRADE UNAVAILABLE", n.title);
            Assert.AreEqual("Not your base", Row(n, "Availability"));
            Assert.IsFalse(HasRow(n, "Cost"));

            BuildingUpgradeQuote fallen = Quote(BuildingType.Detector, 1, BuildingUpgradeResult.BaseDestroyed, 500);
            Assert.AreEqual("BASE DESTROYED", BaseMenuBuildingUpgradeOption.BuildContent(c, fallen, null, "B", false, null, rows).title);

            BuildingUpgradeQuote mismatch = Quote(BuildingType.Detector, 0, BuildingUpgradeResult.PairMismatch, 500);
            BaseMenuInfoPanel.Content m = BaseMenuBuildingUpgradeOption.BuildContent(c, mismatch, null, "B", false, null, rows);
            Assert.AreEqual("DETECTOR UPGRADE UNAVAILABLE", m.title);
            StringAssert.Contains("not at the same level", m.description);
            Assert.AreEqual("Pair mismatch", Row(m, "Availability"));

            BuildingUpgradeQuote none = Quote(BuildingType.Detector, 0, BuildingUpgradeResult.InvalidBase, 0);
            Assert.IsNull(BaseMenuBuildingUpgradeOption.CellBadgeText(c, none), "no badge without a base");
        }

        [Test]
        public void Boxes1to3_And_Row1_TextsAndBadgesUnchanged()
        {
            var rows = new List<KeyValuePair<string, string>>();
            foreach (BuildingType t in BuildingUpgradeRules.Row2Types)
            {
                BuildingUpgradeOptionConfig c = Config(t);
                BuildingUpgradeQuote build = Quote(t, 0, BuildingUpgradeResult.Available, 100);
                Assert.AreEqual("BUILD - FREE", BaseMenuBuildingUpgradeOption.CellBadgeText(c, build));
                BaseMenuInfoPanel.Content b = BaseMenuBuildingUpgradeOption.BuildContent(c, build, null, "B", false, null, rows);
                Assert.AreEqual($"BUILD {c.displayName.ToUpperInvariant()} (L1, FREE)", b.title);
                Assert.AreEqual("Free", Row(b, "Cost"));
                Assert.AreEqual("Click to build (free)", Row(b, "Availability"));
                Assert.AreEqual(c.description, b.description, "no pair line");
                Assert.IsFalse(HasRow(b, "Installations"));
                Assert.AreEqual("Available: click to build it for free.", BaseMenuBuildingUpgradeOption.StatusText(build));

                BuildingUpgradeQuote l1 = Quote(t, 1, BuildingUpgradeResult.Available, 100);
                Assert.IsNull(BaseMenuBuildingUpgradeOption.CellBadgeText(c, l1), "no badge at L1 (unchanged)");
                Assert.AreEqual("Click to upgrade", Row(BaseMenuBuildingUpgradeOption.BuildContent(c, l1, null, "B", false, null, rows), "Availability"));
                Assert.AreEqual("MAX LEVEL", BaseMenuBuildingUpgradeOption.CellBadgeText(c, Quote(t, 3, BuildingUpgradeResult.AtMaximumLevel, 100)));
            }

            BuildingUpgradeOptionConfig military = Config(BuildingType.MilitaryCentral);
            Assert.IsNull(BaseMenuBuildingUpgradeOption.CellBadgeText(military, Quote(BuildingType.MilitaryCentral, 1, BuildingUpgradeResult.Available, 100)));
            Assert.AreEqual("MAX LEVEL", BaseMenuBuildingUpgradeOption.CellBadgeText(military, Quote(BuildingType.MilitaryCentral, 10, BuildingUpgradeResult.AtMaximumLevel, 100)));
            Assert.AreEqual(0, Config(BuildingType.MilitaryOffice).column);
            Assert.AreEqual("Click to upgrade", BaseMenuBuildingUpgradeOption.AvailabilityText(Quote(BuildingType.PowerPlant, 1, BuildingUpgradeResult.Available, 100)));
        }
    }
}
