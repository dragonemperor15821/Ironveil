using System.Collections.Generic;
using System.Linq;
using Ironveil.Economy;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Ironveil.Construction.Tests
{
    /// <summary>
    /// Boxes 1 and 2 ownership rule: the Flak upgrade (BaseConstruction.TryUpgradeFlaks) and Flak construction
    /// (BaseConstruction.TryStartFlakConstruction) are available only on player-owned bases
    /// (BaseController.IsPlayerOwned); neutral and enemy bases get NotOwned, nothing is spent, and the menu shows
    /// an unavailable state with "Not your base" and no offer. Ownership changes use the existing
    /// BaseController.SetOwner / DebugOwnership API.
    /// </summary>
    public class FlakOwnershipTests
    {
        private const string ConfigPath = "Assets/Data/Economy/HomeBaseResourceConfig.asset";
        private const string Enemy = "ENEMY_1";
        private static readonly ResourceType[] Spendable = { ResourceType.Gold, ResourceType.Concrete, ResourceType.Iron, ResourceType.Aluminium };

        private readonly List<Object> _created = new List<Object>();
        private ConstructionSettings _settings;
        private BuildingDefinition _flak;
        private ResourceManager _resources;

        [SetUp]
        public void SetUp()
        {
            _settings = Resources.Load<ConstructionSettings>(ConstructionSettings.ResourcePath);
            _flak = _settings.BuildingCatalog.Get(BuildingType.Flak);
            _resources = ResourceManager.GetOrCreate();
            _created.Add(_resources.gameObject);
            Assert.IsTrue(_resources.Initialize(AssetDatabase.LoadAssetAtPath<HomeBaseResourceConfig>(ConfigPath)), _resources.LastError);
        }

        [TearDown]
        public void TearDown()
        {
            foreach (ResourceManager m in Object.FindObjectsByType<ResourceManager>(FindObjectsInactive.Include)) _created.Add(m.gameObject);
            foreach (BuildingInstance b in Object.FindObjectsByType<BuildingInstance>(FindObjectsInactive.Include))
                if (b.transform.parent == null) _created.Add(b.gameObject);
            foreach (Object o in _created) if (o != null) Object.DestroyImmediate(o);
            _created.Clear();
        }

        private BaseController NewBase(string id, string owner, float x)
        {
            GameObject root = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/BaseFoundations/Tank Foundation.prefab"));
            _created.Add(root);
            root.transform.position = new Vector3(x, 0f, 0f);
            root.transform.localScale = Vector3.one * 6.5f;
            BaseController c = root.AddComponent<BaseController>();
            c.InitializeIdentity(id, "Tank Base");
            Assert.AreEqual(BaseConstruction.InitResult.Initialised, BaseConstruction.InitialiseBase(c, _settings, null, out string e), e);
            c.SetOwner(owner);
            Assert.AreEqual(owner, c.OwnerId);
            return c;
        }

        private long[] Balances() => Spendable.Select(r => { Assert.IsTrue(_resources.TryGetBalance(r, out long v)); return v; }).ToArray();

        private FlakUpgradeResult Upgrade(BaseController b, int expected = 0) => BaseConstruction.TryUpgradeFlaks(b, _flak, _resources, expected);
        private FlakConstructionResult Build(BaseController b, int expected = 0) => BaseConstruction.TryStartFlakConstruction(b, _flak, _resources, expected);
        private FlakUpgradeQuote UpgradeQuote(BaseController b) => BaseConstruction.EvaluateFlakUpgrade(b, _flak, _resources);
        private FlakConstructionQuote BuildQuote(BaseController b) => BaseConstruction.EvaluateFlakConstruction(b, _flak, _resources);

        private static string Row(BaseMenuInfoPanel.Content c, string label)
        {
            foreach (KeyValuePair<string, string> r in c.rows) if (r.Key == label) return r.Value;
            return null;
        }

        // ------------------------------------------------------------------ owned

        [Test]
        public void PlayerOwnedBase_BothActionsWorkNormally()
        {
            BaseController b = NewBase("BASE_TANK_001", BaseController.PlayerOwnerId, 0f);
            Assert.AreEqual(FlakUpgradeResult.Available, UpgradeQuote(b).status);
            Assert.AreEqual(FlakConstructionResult.Available, BuildQuote(b).status);
            long[] before = Balances();
            Assert.AreEqual(FlakUpgradeResult.Upgraded, Upgrade(b, 1));
            Assert.AreEqual(before[0] - FlakUpgradeRules.GoldCostL1ToL2, Balances()[0]);
            Assert.AreEqual(2, b.GetComponent<BaseFlakDefence>().FlakLevel);
            Assert.AreEqual(FlakConstructionResult.Started, Build(b, 3));
            Assert.AreEqual(1, BaseConstruction.GetConstructionQueue(b).Count);
        }

        // ------------------------------------------------------------------ neutral / enemy

        [TestCase(BaseController.NeutralOwnerId)]
        [TestCase(Enemy)]
        public void NotOwnedBase_BothActionsBlocked_NothingSpent(string owner)
        {
            BaseController b = NewBase("BASE_TANK_002", owner, 0f);
            BaseFlakDefence d = b.GetComponent<BaseFlakDefence>();
            long[] before = Balances();

            FlakUpgradeQuote uq = UpgradeQuote(b);
            Assert.AreEqual(FlakUpgradeResult.NotOwned, uq.status);
            Assert.AreEqual(1, uq.currentLevel, "the level is still reported");
            Assert.AreEqual(FlakUpgradeResult.NotOwned, Upgrade(b));
            Assert.AreEqual(FlakUpgradeResult.NotOwned, Upgrade(b, 1), "with the menu's expected-level guard");

            FlakConstructionQuote cq = BuildQuote(b);
            Assert.AreEqual(FlakConstructionResult.NotOwned, cq.status);
            Assert.AreEqual(0, cq.flakNumber, "no turret number / price is offered");
            Assert.AreEqual(2, cq.builtCount);
            Assert.AreEqual(FlakConstructionResult.NotOwned, Build(b));
            Assert.AreEqual(FlakConstructionResult.NotOwned, Build(b, 3));

            CollectionAssert.AreEqual(before, Balances(), "no Gold, Concrete, Iron or Aluminium deducted");
            Assert.AreEqual(1, d.FlakLevel);
            Assert.AreEqual(2, d.ConstructedCount);
            Assert.AreEqual(0, d.ReservedCount, "no position reserved");
            Assert.IsTrue(BaseConstruction.GetConstructionQueue(b) == null || BaseConstruction.GetConstructionQueue(b).Count == 0, "nothing queued");
        }

        // ------------------------------------------------------------------ capture / loss

        [Test]
        public void Capturing_EnablesBoth_Losing_BlocksFurtherPurchases_StatePreserved()
        {
            BaseController b = NewBase("BASE_TANK_003", BaseController.NeutralOwnerId, 0f);
            BaseFlakDefence d = b.GetComponent<BaseFlakDefence>();
            Assert.AreEqual(FlakUpgradeResult.NotOwned, UpgradeQuote(b).status);

            Assert.IsTrue(DebugOwnership.TryAssignToPlayer(b, out string error), error);
            Assert.AreEqual(FlakUpgradeResult.Available, UpgradeQuote(b).status, "captured: upgrade available");
            Assert.AreEqual(FlakConstructionResult.Available, BuildQuote(b).status, "captured: construction available");
            Assert.AreEqual(FlakUpgradeResult.Upgraded, Upgrade(b, 1));
            Assert.AreEqual(FlakConstructionResult.Started, Build(b, 3));

            b.SetOwner(Enemy); // lost to an enemy
            long[] before = Balances();
            Assert.AreEqual(FlakUpgradeResult.NotOwned, Upgrade(b, 2), "lost: no further upgrade");
            Assert.AreEqual(FlakConstructionResult.NotOwned, Build(b, 4), "lost: no further construction");
            CollectionAssert.AreEqual(before, Balances(), "nothing spent after the loss");
            Assert.AreEqual(2, d.FlakLevel, "the Flak level bought stays with the base");
            Assert.AreEqual(1, BaseConstruction.GetConstructionQueue(b).Count, "existing construction behaviour unchanged: the paid order stays queued");

            Assert.IsTrue(DebugOwnership.TryAssignToPlayer(b, out error), error);
            Assert.AreEqual(FlakUpgradeResult.Available, UpgradeQuote(b).status, "recaptured");
            Assert.AreEqual(FlakConstructionResult.Available, BuildQuote(b).status);
            Assert.AreEqual(4, BuildQuote(b).flakNumber, "the queue is still counted after recapture");
        }

        [Test]
        public void OwnershipIsPerBase()
        {
            BaseController mine = NewBase("BASE_TANK_004", BaseController.PlayerOwnerId, 0f);
            BaseController theirs = NewBase("BASE_TANK_005", Enemy, 80f);
            Assert.AreEqual(FlakUpgradeResult.Upgraded, Upgrade(mine));
            Assert.AreEqual(FlakUpgradeResult.NotOwned, Upgrade(theirs));
            Assert.AreEqual(2, mine.GetComponent<BaseFlakDefence>().FlakLevel);
            Assert.AreEqual(1, theirs.GetComponent<BaseFlakDefence>().FlakLevel);
        }

        // ------------------------------------------------------------------ menu

        [Test]
        public void Menu_NotOwnedBase_ShowsUnavailable_NoOffer()
        {
            BaseController b = NewBase("BASE_TANK_006", BaseController.NeutralOwnerId, 0f);
            var rows = new List<KeyValuePair<string, string>>();

            FlakUpgradeOptionConfig upCfg = Resources.Load<FlakUpgradeOptionConfig>(FlakUpgradeOptionConfig.ResourcePath);
            FlakUpgradeQuote uq = UpgradeQuote(b);
            BaseMenuInfoPanel.Content up = BaseMenuFlakUpgradeOption.BuildContent(upCfg, uq, "Tank Base", b.BaseId, null, rows);
            Assert.AreEqual("FLAK UPGRADE UNAVAILABLE", up.title);
            StringAssert.Contains("you do not control this base", up.description);
            Assert.AreEqual("Not your base", Row(up, "Availability"));
            Assert.AreEqual("L1 of 4", Row(up, "Current level"));
            Assert.IsNull(Row(up, "Cost"), "no upgrade offer");
            Assert.IsNull(Row(up, "Next level"));
            Assert.IsFalse(BaseMenuFlakUpgradeOption.IsMaxLevelState(uq));
            Assert.AreEqual("Not your base", BaseMenuFlakUpgradeOption.AvailabilityText(uq));

            FlakBuildOptionConfig buildCfg = Resources.Load<FlakBuildOptionConfig>(FlakBuildOptionConfig.ResourcePath);
            FlakConstructionQuote cq = BuildQuote(b);
            BaseMenuInfoPanel.Content build = BaseMenuFlakBuildOption.BuildContent(buildCfg, cq, "Tank Base", b.BaseId, null, rows);
            Assert.AreEqual("TURRET CONSTRUCTION UNAVAILABLE", build.title);
            StringAssert.Contains("you do not control this base", build.description);
            Assert.AreEqual("Not your base", Row(build, "Availability"));
            Assert.IsNull(Row(build, "Concrete"), "no price offered");
            Assert.IsNull(Row(build, "Construction time"));
            Assert.AreEqual("2 / 28", Row(build, "Turrets"));

            // Captured: both menus offer their actions again.
            Assert.IsTrue(DebugOwnership.TryAssignToPlayer(b, out _));
            Assert.AreEqual("UPGRADE FLAKS TO L2", BaseMenuFlakUpgradeOption.BuildContent(upCfg, UpgradeQuote(b), "Tank Base", b.BaseId, null, rows).title);
            Assert.AreEqual("19 Gold", Row(BaseMenuFlakUpgradeOption.BuildContent(upCfg, UpgradeQuote(b), "Tank Base", b.BaseId, null, rows), "Cost"));
            Assert.AreEqual("BUILD 3RD BASE TURRET", BaseMenuFlakBuildOption.BuildContent(buildCfg, BuildQuote(b), "Tank Base", b.BaseId, null, rows).title);
        }
    }
}
