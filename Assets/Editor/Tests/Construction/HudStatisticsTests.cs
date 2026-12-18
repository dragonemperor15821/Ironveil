using System.Collections.Generic;
using Ironveil.Economy;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Ironveil.Construction.Tests
{
    /// <summary>
    /// Refinement phase 2 (2026-12-02): the HUD statistics on real foundations with the project ledger.
    ///   Group Limit  9 on a map with a Home Base, +1 per Group Extension level on owned bases (PlayerLimits, never double-counted).
    ///   Base Limit   10 on a map with a Home Base, +1 per ADDITIONAL owned base with a Base Command (not per level; the Home Base is in the 10).
    ///   Military     +500 per Military Office level, +100 per Military Central level gained (credited once per purchase).
    ///   Economy      +100 per Power Plant level gained.
    /// Every change reaches the bound HUD immediately (no reopen, no frame).
    /// </summary>
    public class HudStatisticsTests
    {
        private const string ConfigPath = "Assets/Data/Economy/HomeBaseResourceConfig.asset";
        private readonly List<Object> _created = new List<Object>();
        private ConstructionSettings _settings;
        private ResourceManager _resources;
        private ResourceHud _hud;
        private int _nextX;

        [SetUp]
        public void SetUp()
        {
            _settings = Resources.Load<ConstructionSettings>(ConstructionSettings.ResourcePath);
            if (PlayerHomeBase.HasHomeBase) PlayerHomeBase.Release(PlayerHomeBase.Current);
            ResourceStorageExpansion.Attach();
            _resources = ResourceManager.GetOrCreate();
            Assert.IsTrue(_resources.Initialize(AssetDatabase.LoadAssetAtPath<HomeBaseResourceConfig>(ConfigPath)), _resources.LastError);
            _nextX = 0;
            PlayerLimits.Attach();
            PlayerLimits.Recalculate();
            _hud = ResourceHud.GetOrCreate();
            _hud.ViewportOverride = new Vector2(1920, 1080);
            _hud.DpiOverride = 96f;
            _hud.Bind(_resources);
        }

        [TearDown]
        public void TearDown()
        {
            if (PlayerHomeBase.HasHomeBase) PlayerHomeBase.Release(PlayerHomeBase.Current);
            ResourceStorageExpansion.Detach();
            if (_hud != null) _hud.Unbind();
            foreach (ResourceHud h in Object.FindObjectsByType<ResourceHud>(FindObjectsInactive.Include)) _created.Add(h.gameObject);
            foreach (ResourceManager m in Object.FindObjectsByType<ResourceManager>(FindObjectsInactive.Include)) _created.Add(m.gameObject);
            foreach (BuildingInstance b in Object.FindObjectsByType<BuildingInstance>(FindObjectsInactive.Include))
                if (b.transform.parent == null) _created.Add(b.gameObject);
            foreach (Object o in _created) if (o != null) Object.DestroyImmediate(o);
            _created.Clear();
            PlayerLimits.Recalculate();
        }

        private BaseController NewBase(string id, string owner = BaseController.PlayerOwnerId)
        {
            GameObject root = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/BaseFoundations/Tank Foundation.prefab"));
            _created.Add(root);
            root.transform.position = new Vector3(4000f + 80f * _nextX++, 0f, 0f);
            root.transform.localScale = Vector3.one * 6.5f;
            BaseController c = root.AddComponent<BaseController>();
            c.InitializeIdentity(id, "Tank Base");
            Assert.AreEqual(BaseConstruction.InitResult.Initialised, BaseConstruction.InitialiseBase(c, _settings, null, out string e), e);
            if (owner != null) c.SetOwner(owner);
            return c;
        }

        private BaseController NewHomeBase()
        {
            BaseController home = NewBase(PlayerHomeBase.HomeBaseId);
            Assert.IsTrue(PlayerHomeBase.TryDesignate(home, out string error), error);
            return home;
        }

        private long Bal(ResourceType r) { Assert.IsTrue(_resources.TryGetBalance(r, out long v)); return v; }
        private string HudText(ResourceHudEntry e) => _hud.Item(e).Value.text;

        private static void Upgrade(BaseController b, BuildingType type) =>
            Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(b, type), $"{type} on {b.BaseId}");

        // ------------------------------------------------------------ Group Limit

        [Test]
        public void GroupLimit_StartsAt9_OnAHomeBaseMap_AndEveryGroupExtensionLevelAddsOne()
        {
            Assert.IsNull(PlayerLimits.Current.EffectiveGroupLimit, "no Home Base: not defined");
            Assert.AreEqual("—", HudText(ResourceHudEntry.GroupLimit));

            BaseController home = NewHomeBase();
            Assert.AreEqual(9, PlayerLimits.Current.EffectiveGroupLimit);
            Assert.AreEqual("0/9", HudText(ResourceHudEntry.GroupLimit), "HUD updated by PlayerLimits.Changed");

            for (int level = 1; level <= 3; level++)
            {
                Upgrade(home, BuildingType.GroupExtension);
                Assert.AreEqual(9 + level, PlayerLimits.Current.EffectiveGroupLimit, "GE L" + level);
                Assert.AreEqual("0/" + (9 + level), HudText(ResourceHudEntry.GroupLimit), "immediately on the HUD");
            }

            // Repeated recalculations / events never double-count.
            PlayerLimits.Recalculate();
            PlayerLimits.Recalculate();
            Assert.AreEqual("0/12", HudText(ResourceHudEntry.GroupLimit));
            Assert.AreEqual(12, PlayerLimits.Current.EffectiveGroupLimit);
        }

        [Test]
        public void GroupLimit_CountsOwnedBasesOnly()
        {
            BaseController home = NewHomeBase();
            BaseController other = NewBase("BASE_TANK_002");
            Upgrade(other, BuildingType.GroupExtension);
            Assert.AreEqual("0/10", HudText(ResourceHudEntry.GroupLimit));
            long military = Bal(ResourceType.Military);
            Upgrade(other, BuildingType.MilitaryOffice);
            Assert.AreEqual(military + 500, Bal(ResourceType.Military));
            other.SetOwner("ENEMY_1");
            Assert.AreEqual(military + 500, Bal(ResourceType.Military), "approved: credited Military is permanent, losing the base keeps it");
            Assert.AreEqual("0/9", HudText(ResourceHudEntry.GroupLimit), "a lost base no longer contributes");
            Assert.IsNotNull(home);
        }

        // ------------------------------------------------------------ Base Limit

        [Test]
        public void BaseLimit_StartsAt10_AndEachPlacedBaseCommandAddsOne()
        {
            Assert.AreEqual("—", HudText(ResourceHudEntry.BaseLimit), "no Home Base: not defined");
            BaseController home = NewHomeBase();
            Assert.IsNull(BuildingUpgrades.FindModel(home, BuildingType.BaseCommand), "the Base Command slot starts empty (L1, not built)");
            Assert.AreEqual(10, PlayerLimits.Current.EffectiveBaseLimit);
            Assert.AreEqual("1/10", HudText(ResourceHudEntry.BaseLimit));

            Upgrade(home, BuildingType.BaseCommand); // L1 -> L2 places the Home Base's Base Command model
            Assert.IsNotNull(BuildingUpgrades.FindModel(home, BuildingType.BaseCommand));
            Assert.AreEqual("1/10", HudText(ResourceHudEntry.BaseLimit), "the Home Base is already in the starting 10: never counted twice");

            BaseController second = NewBase("BASE_TANK_002");
            Assert.AreEqual("2/10", HudText(ResourceHudEntry.BaseLimit), "an owned base without a Base Command does not qualify");
            Upgrade(second, BuildingType.BaseCommand);
            Assert.AreEqual("2/11", HudText(ResourceHudEntry.BaseLimit), "first additional qualifying base: +1");
            Upgrade(second, BuildingType.BaseCommand); // L2 -> L3: same base, no extra base limit
            Assert.AreEqual("2/11", HudText(ResourceHudEntry.BaseLimit), "its level does not matter");

            BaseController third = NewBase("BASE_TANK_003");
            Upgrade(third, BuildingType.BaseCommand);
            Assert.AreEqual("3/12", HudText(ResourceHudEntry.BaseLimit), "second additional qualifying base: +1");

            third.SetOwner("ENEMY_1");
            Assert.AreEqual("2/11", HudText(ResourceHudEntry.BaseLimit), "losing a qualifying base removes its contribution");
            Assert.AreEqual(11, PlayerLimits.Current.EffectiveBaseLimit);
            PlayerLimits.Recalculate();
            Assert.AreEqual("2/11", HudText(ResourceHudEntry.BaseLimit), "recalculation never double-counts");
        }

        // ------------------------------------------------------------ Military / Economy

        [Test]
        public void Military_MilitaryOfficeAdds500_MilitaryCentralAdds100_PerUpgrade_Immediately()
        {
            BaseController home = NewHomeBase();
            long start = Bal(ResourceType.Military);
            Assert.AreEqual(ResourceHudFormat.UsedOfTotal(0, start), HudText(ResourceHudEntry.Military));

            Upgrade(home, BuildingType.MilitaryOffice); // free L1 construction
            Assert.AreEqual(start + 500, Bal(ResourceType.Military));
            Assert.AreEqual(ResourceHudFormat.UsedOfTotal(0, start + 500), HudText(ResourceHudEntry.Military));
            Upgrade(home, BuildingType.MilitaryOffice); // L2
            Upgrade(home, BuildingType.MilitaryOffice); // L3
            Assert.AreEqual(start + 1_500, Bal(ResourceType.Military), "three Military Office levels: +1,500");

            Upgrade(home, BuildingType.MilitaryCentral); // L1 -> L2
            Assert.AreEqual(start + 1_600, Bal(ResourceType.Military));
            Assert.AreEqual(ResourceHudFormat.UsedOfTotal(0, start + 1_600), HudText(ResourceHudEntry.Military), "Military Central +100 on the HUD at once");

            Assert.AreEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgradeToMax(home, BuildingType.MilitaryCentral));
            Assert.AreEqual(start + 1_500 + 1_000, Bal(ResourceType.Military), "single upgrade + MAX = 1,000 for the full Military Central");

            Assert.AreNotEqual(BuildingUpgradeResult.Upgraded, BuildingUpgrades.TryUpgrade(home, BuildingType.MilitaryOffice), "already at max");
            Assert.AreEqual(start + 2_500, Bal(ResourceType.Military), "a refused purchase credits nothing");
        }

        [Test]
        public void Economy_PowerPlantAdds100_PerUpgrade_NotTheStoredResources()
        {
            BaseController home = NewHomeBase();
            long economy = Bal(ResourceType.Economy), concrete = Bal(ResourceType.Concrete), iron = Bal(ResourceType.Iron);
            Upgrade(home, BuildingType.PowerPlant); // L1 -> L2
            Assert.AreEqual(economy + 100, Bal(ResourceType.Economy));
            Assert.AreEqual(ResourceHudFormat.UsedOfTotal(0, economy + 100), HudText(ResourceHudEntry.Economy), "HUD at once");
            Upgrade(home, BuildingType.PowerPlant); // L2 -> L3
            Assert.AreEqual(economy + 200, Bal(ResourceType.Economy));
            Assert.AreEqual(concrete, Bal(ResourceType.Concrete), "Economy is not a stored resource");
            Assert.AreEqual(iron, Bal(ResourceType.Iron));

            // Other buildings grant nothing.
            Upgrade(home, BuildingType.GroupExtension);
            Upgrade(home, BuildingType.BaseCommand);
            Assert.AreEqual(economy + 200, Bal(ResourceType.Economy));
            Assert.AreEqual(0, BuildingStatGrants.AmountFor(BuildingType.FactoryRefinery, 1, 2));
            Assert.AreEqual(900, BuildingStatGrants.AmountFor(BuildingType.PowerPlant, 1, 10), "MAX from L1: 9 levels");
            Assert.AreEqual(500, BuildingStatGrants.AmountFor(BuildingType.MilitaryOffice, 0, 1));
        }

        [Test]
        public void Spending_Earning_AndBoostedValues_ReachTheHudImmediately()
        {
            NewHomeBase();
            Assert.IsTrue(_resources.TrySpend(ResourceType.Gold, 123));
            Assert.AreEqual(ResourceHudFormat.Amount(Bal(ResourceType.Gold)), HudText(ResourceHudEntry.Gold));
            Assert.IsTrue(_resources.TrySpend(ResourceType.Concrete, 50_000));
            Assert.AreEqual(ResourceHudFormat.Amount(Bal(ResourceType.Concrete)), HudText(ResourceHudEntry.Concrete));
            Assert.IsTrue(_resources.TryGrantAboveCapacity(new[] { new KeyValuePair<ResourceType, long>(ResourceType.Iron, 2_000_000) }, out _));
            Assert.AreEqual(ResourceHudFormat.Amount(Bal(ResourceType.Iron)), HudText(ResourceHudEntry.Iron), "above capacity: the real amount, no capacity shown");
            StringAssert.DoesNotContain("/", HudText(ResourceHudEntry.Iron));
        }
    }
}
