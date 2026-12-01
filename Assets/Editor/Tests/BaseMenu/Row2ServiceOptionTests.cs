using System;
using System.Collections.Generic;
using System.Linq;
using Ironveil.Economy;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Ironveil.BaseMenu.Tests
{
    /// <summary>
    /// Row 2 Boxes 8-10 in the Base Management Menu: config assets and cells (Row 2, columns 7-9), artwork, badges and
    /// hover texts (prices, cooldown, eligibility, timers) and the Box 8 hours selector. Pure.
    /// </summary>
    public class Row2ServiceOptionTests
    {
        private static Row2ServiceOptionConfig Config(Row2ServiceKind k) =>
            Resources.Load<Row2ServiceOptionConfig>(Row2ServiceOptionConfig.ResourcePathFor(k));

        private static string Row(BaseMenuInfoPanel.Content c, string key) => c.rows.FirstOrDefault(r => r.Key == key).Value;

        [Test]
        public void Configs_Cells_Artwork()
        {
            string[] names = { "Resource Boosting", "Half-Time Builds", "Immediate Resources" };
            string[] paths = { "IronveilResourceBoostingOption", "IronveilHalfTimeBuildsOption", "IronveilImmediateResourcesOption" };
            CollectionAssert.AreEqual(new[] { Row2ServiceKind.ResourceBoosting, Row2ServiceKind.HalfTimeBuilds, Row2ServiceKind.ImmediateResources },
                Row2ServiceOptionConfig.Kinds);
            for (int i = 0; i < 3; i++)
            {
                Row2ServiceKind k = Row2ServiceOptionConfig.Kinds[i];
                Assert.AreEqual(paths[i], Row2ServiceOptionConfig.ResourcePathFor(k));
                Row2ServiceOptionConfig c = Config(k);
                Assert.IsNotNull(c, k.ToString());
                Assert.AreEqual(k, c.kind);
                Assert.AreEqual(names[i], c.displayName);
                Assert.AreEqual(1, c.row, "Row 2");
                Assert.AreEqual(7 + i, c.column, "Box 8..10 = columns 7..9");
                Assert.AreEqual(0.35f, c.clickGuardSeconds, 0f, "same double-click guard as the other Row 2 boxes");
                Assert.IsFalse(string.IsNullOrEmpty(c.description));
                Assert.IsNotNull(c.artwork, k + " artwork");
                Assert.AreEqual($"Assets/IRONVEIL/UI/{names[i]}/{names[i]}.png", AssetDatabase.GetAssetPath(c.artwork));
                Assert.AreEqual(357f, c.artwork.rect.width); Assert.AreEqual(281f, c.artwork.rect.height);
            }

            // Boxes 1-6 keep their cells (columns 0-5); column 6 (Box 7) stays free.
            foreach (BuildingType t in BuildingUpgradeRules.Row2Types.Concat(BuildingUpgradeRules.Row2InstallationTypes))
            {
                BuildingUpgradeOptionConfig c = Resources.Load<BuildingUpgradeOptionConfig>(BuildingUpgradeOptionConfig.ResourcePathFor(t));
                Assert.AreEqual(1, c.row);
                Assert.Less(c.column, 6, t.ToString());
            }
        }

        [Test]
        public void HalfTime_BadgeAndContent()
        {
            var q = new HalfTimeBuildQuote
            {
                status = HalfTimeBuildResult.Available, kind = ConstructionItemKind.Flak, itemLabel = "Flak #3",
                remainingSeconds = 2400, newRemainingSeconds = 1200, goldCost = 6, goldBalance = 100, waitingOrders = 2,
            };
            Assert.AreEqual("HALF - 6 GOLD", BaseMenuServiceOption.HalfTimeBadge(q));
            var rows = new List<KeyValuePair<string, string>>();
            BaseMenuInfoPanel.Content c = BaseMenuServiceOption.BuildHalfTimeContent(Config(Row2ServiceKind.HalfTimeBuilds), q, rows);
            Assert.AreEqual("HALF-TIME BUILD (6 GOLD)", c.title);
            Assert.AreEqual("Flak #3", Row(c, "Item"));
            Assert.AreEqual("40m 00s", Row(c, "Remaining"));
            Assert.AreEqual("6 Gold", Row(c, "Cost"));
            Assert.AreEqual("20m 00s", Row(c, "After purchase"));
            Assert.AreEqual("2 orders (not accelerated)", Row(c, "Waiting"));
            Assert.AreEqual("Click to halve (6 Gold)", Row(c, "Availability"));

            q.status = HalfTimeBuildResult.InsufficientGold; q.goldBalance = 4;
            Assert.AreEqual("HALF - 6 GOLD", BaseMenuServiceOption.HalfTimeBadge(q), "the price stays visible");
            Assert.AreEqual("Need 2 more Gold", BaseMenuServiceOption.HalfTimeAvailability(q));
            var none = new HalfTimeBuildQuote { status = HalfTimeBuildResult.NothingUnderConstruction };
            Assert.AreEqual("NO BUILD", BaseMenuServiceOption.HalfTimeBadge(none));
            Assert.AreEqual("Nothing under construction", Row(BaseMenuServiceOption.BuildHalfTimeContent(null, none, rows), "Availability"));
            Assert.IsNull(BaseMenuServiceOption.HalfTimeBadge(new HalfTimeBuildQuote { status = HalfTimeBuildResult.InvalidBase }));
            Assert.AreEqual("1h 05m 00s", HalfTimeBuilds.FormatDuration(3900));
            Assert.AreEqual("45s", HalfTimeBuilds.FormatDuration(45));
        }

        [Test]
        public void Immediate_BadgeAndContent()
        {
            var q = new ImmediateResourcesQuote { status = ImmediateResourcesResult.Available, goldBalance = 100, overThreshold = new List<ResourceType>() };
            Assert.AreEqual("BUY - 45 GOLD", BaseMenuServiceOption.ImmediateBadge(q));
            var rows = new List<KeyValuePair<string, string>>();
            BaseMenuInfoPanel.Content c = BaseMenuServiceOption.BuildImmediateContent(Config(Row2ServiceKind.ImmediateResources), q, rows);
            Assert.AreEqual("IMMEDIATE RESOURCES (45 GOLD)", c.title);
            Assert.AreEqual("+40,000,000", Row(c, "Concrete"));
            Assert.AreEqual("+40,000,000", Row(c, "Iron"));
            Assert.AreEqual("+40,000,000", Row(c, "Aluminium"));
            Assert.AreEqual("+10,000,000", Row(c, "Fuel"));
            Assert.AreEqual("45 Gold", Row(c, "Price"));
            StringAssert.StartsWith("Eligible", Row(c, "Eligibility"));
            StringAssert.StartsWith("Ready", Row(c, "Cooldown"));

            var cooldown = new ImmediateResourcesQuote
            {
                status = ImmediateResourcesResult.OnCooldown, cooldownRemaining = TimeSpan.FromDays(2) + TimeSpan.FromHours(23) + TimeSpan.FromMinutes(59),
                overThreshold = new List<ResourceType>(),
            };
            Assert.AreEqual("WAIT 2d 23h", BaseMenuServiceOption.ImmediateBadge(cooldown), "short enough to stay readable in the cell");
            Assert.AreEqual("4h 05m", ImmediateResources.FormatCooldownShort(TimeSpan.FromMinutes(245)));
            Assert.AreEqual("12m 30s", ImmediateResources.FormatCooldownShort(TimeSpan.FromSeconds(750)));
            Assert.AreEqual("2d 23h 59m remaining", Row(BaseMenuServiceOption.BuildImmediateContent(null, cooldown, rows), "Cooldown"));
            Assert.AreEqual("On cooldown", BaseMenuServiceOption.ImmediateAvailability(cooldown));

            var over = new ImmediateResourcesQuote { status = ImmediateResourcesResult.NotEligible, overThreshold = new List<ResourceType> { ResourceType.Iron } };
            Assert.AreEqual("NOT ELIGIBLE", BaseMenuServiceOption.ImmediateBadge(over));
            StringAssert.Contains("Iron", Row(BaseMenuServiceOption.BuildImmediateContent(null, over, rows), "Eligibility"));
            StringAssert.Contains("Iron at or above 10,000,000", BaseMenuServiceOption.ImmediateStatusText(over));
        }

        [Test]
        public void Boost_HoursSelector_RateTexts_StatusTexts()
        {
            Assert.AreEqual(1, BaseMenuResourceBoostWindow.ClampHours(0, 15));
            Assert.AreEqual(15, BaseMenuResourceBoostWindow.ClampHours(40, 15));
            Assert.AreEqual(3, BaseMenuResourceBoostWindow.ClampHours(5, 3), "never more than fits under 15 hours");
            Assert.AreEqual(1, BaseMenuResourceBoostWindow.ClampHours(5, 0), "nothing fits: button disabled, value 1");

            Assert.AreEqual("1 Gold/h", BaseMenuServiceOption.RateText(ProductionAccelerationPricing.Quote(0, ResourceType.Concrete, 1), ResourceType.Concrete));
            Assert.AreEqual("1 Gold/h (Resource Optimiser, normal 3)",
                BaseMenuServiceOption.RateText(ProductionAccelerationPricing.Quote(2, ResourceType.Aluminium, 1), ResourceType.Aluminium));
            StringAssert.Contains("rate pending", BaseMenuServiceOption.RateText(ProductionAccelerationPricing.Quote(1, ResourceType.Iron, 1), ResourceType.Iron));
            Assert.AreEqual("Inactive", BaseMenuServiceOption.BoostStatusText(null, ResourceType.Fuel));
            Assert.AreEqual("Inactive - 4 Gold/h", BaseMenuServiceOption.BoostHoverValue(null, ResourceType.Fuel, ProductionAccelerationPricing.Quote(0, ResourceType.Fuel, 1)));
            Assert.AreEqual("Stored 1,300,000 / 1,500,000,000 - normal limit 1,320,000",
                BaseMenuResourceBoostWindow.StorageLine(true, 1_300_000, 1_500_000_000, 1_320_000, 1_500_000_000));
            Assert.AreEqual("Stored 900,000 / 911,000 - boosted limit 600,000,000",
                BaseMenuResourceBoostWindow.StorageLine(false, 900_000, 911_000, 911_000, 600_000_000));

            var q = new ResourceBoostQuote { resource = ResourceType.Iron, purchasableHours = 3, hours = 5 };
            Assert.AreEqual("Iron: only 3 more hours fit under the 15-hour maximum.",
                BaseMenuResourceBoostWindow.StatusText(ResourceBoostResult.ExceedsMaximumDuration, q));
            Assert.AreEqual("Iron: already at the 15-hour maximum.", BaseMenuResourceBoostWindow.StatusText(ResourceBoostResult.MaximumDurationReached, q));
            Assert.IsNull(BaseMenuServiceOption.BoostBadge(null, null));
        }
    }
}
