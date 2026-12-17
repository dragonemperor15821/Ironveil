using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Ironveil.BaseMenu.Tests
{
    /// <summary>
    /// Row 2 Box 7 (Repair Crane) in the Base Management Menu: config asset and cell (Row 2, column 6), the L1 / L2 artwork,
    /// the cell image always showing the NEXT purchase (L1 -> L2 -> L2 with MAX LEVEL), the price-aware badges (BUILD - 100
    /// GOLD / UPGRADE - 200 GOLD / MAX LEVEL), the hover rows (crane count per base type, what the cranes repair now and next,
    /// the boat / train restriction). Plus the L10 Military Central model replacement. Pure.
    /// </summary>
    public class RepairCraneOptionTests
    {
        private const BuildingType Crane = BuildingType.RepairCrane;

        private static BuildingUpgradeOptionConfig Config() =>
            Resources.Load<BuildingUpgradeOptionConfig>(BuildingUpgradeOptionConfig.ResourcePathFor(Crane));

        private static BuildingUpgradeQuote Quote(int level, BuildingUpgradeResult status, long gold, RepairServiceKind service)
        {
            BuildingUpgradeRules.TryGetUpgradeCost(Crane, level, out BuildingUpgradeCost cost);
            return new BuildingUpgradeQuote
            {
                type = Crane, currentLevel = level, maxLevel = 2, nextLevel = BuildingUpgradeRules.NextLevel(Crane, level),
                status = status, goldBalance = gold, cost = cost, hasModel = level > 0,
                installationCount = RepairCraneLayout.CraneCount(service), repairService = service,
                missing = new List<KeyValuePair<Ironveil.Economy.ResourceType, long>>(),
                exceedsStorage = new List<KeyValuePair<Ironveil.Economy.ResourceType, long>>()
            };
        }

        private static string Row(BaseMenuInfoPanel.Content c, string key) => c.rows.FirstOrDefault(r => r.Key == key).Value;

        [Test]
        public void Config_Row2Box7_Column6_Artwork()
        {
            Assert.AreEqual("IronveilRepairCraneUpgradeOption", BuildingUpgradeOptionConfig.ResourcePathFor(Crane));
            Assert.IsNull(BuildingUpgradeOptionConfig.ResourcePathFor(Crane, BuildingUpgradeMode.Max), "no MAX option");
            BuildingUpgradeOptionConfig c = Config();
            Assert.IsNotNull(c);
            Assert.AreEqual(Crane, c.buildingType);
            Assert.AreEqual(BuildingUpgradeMode.SingleLevel, c.mode);
            Assert.AreEqual("Repair Crane", c.displayName);
            Assert.AreEqual(1, c.row, "Row 2");
            Assert.AreEqual(6, c.column, "Box 7 = column 6");
            Assert.AreEqual("MAX LEVEL", c.maxLevelLabel);
            Assert.AreEqual(0.08f, c.cellPadding, 0f);
            Assert.AreEqual(0.35f, c.clickGuardSeconds, 0f, "same double-click guard as the other Row 2 boxes");
            Assert.IsTrue(c.cellShowsNextLevel);
            Assert.IsTrue(c.HasCompleteArtwork());
            for (int level = 1; level <= 2; level++)
            {
                Sprite s = c.ArtworkForLevel(level);
                Assert.AreEqual($"Assets/IRONVEIL/UI/Repair Crane/Level {level} Repair Crane.png", AssetDatabase.GetAssetPath(s));
                Assert.AreEqual(357f, s.rect.width); Assert.AreEqual(281f, s.rect.height);
            }

            // Every other Row 2 option keeps its cell; nothing else uses column 6 or the next-level cell rule.
            foreach (BuildingType t in BuildingUpgradeRules.Row2Types.Concat(BuildingUpgradeRules.Row2InstallationTypes))
            {
                BuildingUpgradeOptionConfig o = Resources.Load<BuildingUpgradeOptionConfig>(BuildingUpgradeOptionConfig.ResourcePathFor(t));
                Assert.AreEqual(1, o.row);
                Assert.Less(o.column, 6, t.ToString());
                Assert.IsFalse(o.cellShowsNextLevel, t + " keeps the current-level cell image");
            }
        }

        [Test]
        public void CellArtwork_AdvancesL1_L2_Max_PreviewIsNext()
        {
            BuildingUpgradeOptionConfig c = Config();
            Sprite l1 = c.ArtworkForLevel(1), l2 = c.ArtworkForLevel(2);
            Assert.AreSame(l1, c.CellArtwork(0), "not built: the L1 crane (what the purchase builds)");
            Assert.AreSame(l2, c.CellArtwork(1), "after L1: the L2 crane (the next upgrade)");
            Assert.AreSame(l2, c.CellArtwork(2), "MAX: the L2 crane (with the MAX LEVEL badge)");
            Assert.AreSame(l1, c.PreviewArtwork(0));
            Assert.AreSame(l2, c.PreviewArtwork(1));
            Assert.AreSame(l2, c.PreviewArtwork(2));

            Assert.AreEqual("BUILD - 100 GOLD", BaseMenuBuildingUpgradeOption.CellBadgeText(c, Quote(0, BuildingUpgradeResult.Available, 500, RepairServiceKind.None)));
            Assert.AreEqual("UPGRADE - 200 GOLD", BaseMenuBuildingUpgradeOption.CellBadgeText(c, Quote(1, BuildingUpgradeResult.Available, 500, RepairServiceKind.Naval)));
            Assert.AreEqual("UPGRADE - 200 GOLD", BaseMenuBuildingUpgradeOption.CellBadgeText(c, Quote(1, BuildingUpgradeResult.InsufficientGold, 50, RepairServiceKind.Rail)), "price stays visible");
            Assert.AreEqual("MAX LEVEL", BaseMenuBuildingUpgradeOption.CellBadgeText(c, Quote(2, BuildingUpgradeResult.AtMaximumLevel, 500, RepairServiceKind.None)));
        }

        [Test]
        public void Hover_LevelCostDescription_CranesPerBase_Repairs()
        {
            BuildingUpgradeOptionConfig c = Config();
            var rows = new List<KeyValuePair<string, string>>();

            BaseMenuInfoPanel.Content build = BaseMenuBuildingUpgradeOption.BuildContent(c, Quote(0, BuildingUpgradeResult.Available, 500, RepairServiceKind.Naval), null, "B", false, null, rows);
            Assert.AreEqual("BUILD REPAIR CRANE (L1, 100 GOLD)", build.title);
            Assert.AreEqual("Not built (max L2)", Row(build, "Current level"));
            Assert.AreEqual("L1", Row(build, "Next level"));
            Assert.AreEqual("100 Gold", Row(build, "Cost"));
            Assert.AreEqual("3 (sides + dock, one purchase)", Row(build, "Cranes"));
            Assert.AreEqual("None (not built)", Row(build, "Repairs now"));
            Assert.AreEqual("Repairs your ground troops, helicopters, aircraft, boats", Row(build, "Repairs at L1"));
            Assert.AreEqual("Click to build (100 Gold)", Row(build, "Availability"));
            StringAssert.Contains("ALL 3 Repair Cranes", build.description);
            StringAssert.Contains("dock crane in the water beside the Naval Hangar", build.description);
            StringAssert.Contains("boats can be repaired here", build.description);
            Assert.AreSame(c.ArtworkForLevel(1), build.preview);

            BaseMenuInfoPanel.Content up = BaseMenuBuildingUpgradeOption.BuildContent(c, Quote(1, BuildingUpgradeResult.Available, 500, RepairServiceKind.Rail), null, "B", false, null, rows);
            Assert.AreEqual("UPGRADE REPAIR CRANE TO L2", up.title);
            Assert.AreEqual("L1 of 2", Row(up, "Current level"));
            Assert.AreEqual("200 Gold", Row(up, "Cost"));
            Assert.AreEqual("3 (sides + track, one purchase)", Row(up, "Cranes"));
            Assert.AreEqual("Repairs your ground troops, helicopters, aircraft, trains", Row(up, "Repairs now"));
            Assert.AreEqual("Repairs your ground troops, helicopters, aircraft, trains + allied units", Row(up, "Repairs at L2"));
            StringAssert.Contains("allied units", up.description);
            Assert.AreSame(c.ArtworkForLevel(2), up.preview);

            BaseMenuInfoPanel.Content std = BaseMenuBuildingUpgradeOption.BuildContent(c, Quote(0, BuildingUpgradeResult.Available, 500, RepairServiceKind.None), null, "B", false, null, rows);
            Assert.AreEqual("2 (both sides of the base, one purchase)", Row(std, "Cranes"));
            Assert.AreEqual("Repairs your ground troops, helicopters, aircraft", Row(std, "Repairs at L1"));
            StringAssert.Contains("Boats are repaired only at Naval bases, trains only at Rail bases.", std.description);

            BaseMenuInfoPanel.Content max = BaseMenuBuildingUpgradeOption.BuildContent(c, Quote(2, BuildingUpgradeResult.AtMaximumLevel, 500, RepairServiceKind.None), null, "B", false, null, rows);
            Assert.AreEqual("MAX LEVEL", Row(max, "Next level"));
            Assert.IsNull(Row(max, "Cost"), "no cost row at MAX");
            Assert.AreEqual("MAX LEVEL", Row(max, "Availability"));

            BaseMenuInfoPanel.Content poor = BaseMenuBuildingUpgradeOption.BuildContent(c, Quote(1, BuildingUpgradeResult.InsufficientGold, 150, RepairServiceKind.None), null, "B", false, null, rows);
            Assert.AreEqual("Need 50 more Gold", Row(poor, "Availability"));
            Assert.AreEqual("Cranes mismatch", BaseMenuBuildingUpgradeOption.AvailabilityText(Quote(1, BuildingUpgradeResult.PairMismatch, 500, RepairServiceKind.Naval)));
        }

        [Test]
        public void MilitaryCentralL10_NewModelReplacesEveryReference()
        {
            const string oldGuid = "ebb0e7e71cb490b41b0d25d910031981";
            const string newPath = "Assets/TripoModels/Level 10 Military Central Modified/tripo_convert_993ff82f-8494-4156-a62f-76b2363c1e32.fbx";
            string newGuid = AssetDatabase.AssetPathToGUID(newPath);
            Assert.IsFalse(string.IsNullOrEmpty(newGuid));
            BuildingDefinition mc = Resources.Load<ConstructionSettings>(ConstructionSettings.ResourcePath).BuildingCatalog.Get(BuildingType.MilitaryCentral);
            Assert.AreEqual(newPath, AssetDatabase.GetAssetPath(mc.GetPrefab(10)), "the definition builds L10 with the new model");
            Assert.AreEqual(10, BuildingUpgradeRules.MaxLevel(BuildingType.MilitaryCentral), "L10 stays the maximum");
            Assert.IsTrue(BuildingUpgradeRules.TryGetUpgradeCost(BuildingType.MilitaryCentral, 9, out BuildingUpgradeCost c9));
            Assert.AreEqual(5, c9.gold, "L9 -> L10 price unchanged");
            Assert.IsTrue(BuildingUpgradeRules.TryGetMaxUpgradeCost(BuildingType.MilitaryCentral, 1, out BuildingUpgradeCost max));
            Assert.AreEqual(50, max.gold, "MAX price unchanged");

            // The Phase 3B stand-in catalogue lists every original mesh as a lookup key (original -> stand-in); it does not place
            // the model, so it is not a consumer. It is still checked for the old model like every other file.
            const string standInCatalogue = "Assets/Phase3B/Generated/Resources/Phase3BStandIns.asset";
            var users = new List<string>();
            foreach (string path in Directory.GetFiles("Assets", "*.*", SearchOption.AllDirectories)
                         .Where(p => p.EndsWith(".prefab") || p.EndsWith(".unity") || p.EndsWith(".asset") || p.EndsWith(".mat")))
            {
                string text = File.ReadAllText(path);
                Assert.IsFalse(text.Contains(oldGuid), $"{path} still references the old L10 Military Central model");
                string unixPath = path.Replace('\\', '/');
                if (text.Contains(newGuid) && unixPath != standInCatalogue) users.Add(unixPath);
            }

            foreach (string expected in new[]
                     {
                         "Assets/Data/Construction/Definitions/MilitaryCentral.asset", "Assets/Scenes/Ironveil - MainBuild.unity",
                         "Assets/Scenes/Ironveil - HangarTest.unity", "Assets/Prefabs/Naval Base.prefab", "Assets/Prefabs/Air Rail Base.prefab",
                     })
                CollectionAssert.Contains(users, expected);
            Assert.AreEqual(11, users.Count, "definition + 8 original base prefabs + 2 scenes use the new model");
        }

        [Test]
        public void MilitaryCentralL10_OldModelRemoved_MenuArtworkIsNewRender()
        {
            Assert.IsFalse(AssetDatabase.IsValidFolder("Assets/TripoModels/Level 10 Military Central"), "obsolete L10 model folder removed");
            string oldFbx = AssetDatabase.GUIDToAssetPath("ebb0e7e71cb490b41b0d25d910031981"); // may be a stale cached path
            Assert.IsTrue(string.IsNullOrEmpty(oldFbx) || (!File.Exists(oldFbx) && AssetDatabase.LoadMainAssetAtPath(oldFbx) == null), "old L10 FBX no longer imported");

            const string artPath = "Assets/IRONVEIL/UI/Military Central/Level 10 Military Central.png";
            const string artGuid = "8af16b1631b3424a83b687c27430e257";
            Assert.AreEqual(artGuid, AssetDatabase.AssetPathToGUID(artPath), "artwork replaced in place, GUID kept");
            using (var sha = System.Security.Cryptography.SHA256.Create())
            {
                string hash = string.Concat(sha.ComputeHash(File.ReadAllBytes(artPath)).Select(b => b.ToString("x2")));
                Assert.AreEqual("5910d2b11dadc1a558e41af379692fedeef103377670e7e8c42c9869bb98895a", hash, "L10 menu image is the new-model render");
            }
            foreach (string option in new[] { "Assets/UI/Resources/IronveilMilitaryCentralUpgradeOption.asset", "Assets/UI/Resources/IronveilMilitaryCentralMaxOption.asset" })
                StringAssert.Contains(artGuid, File.ReadAllText(option), $"{option} still shows the L10 artwork");
        }
    }
}
