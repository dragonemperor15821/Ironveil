using System.Collections.Generic;
using System.Linq;
using Ironveil.Units.Tests;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Ironveil.Combat.Tests
{
    /// <summary>
    /// Live-verification follow-up (2026-12-11), edit mode: destruction remains last exactly fade-in ~0.15 s, 5 s full,
    /// ~1 s fade, then are recycled - for troops and Flaks, also many at once - and NOTHING permanent is left: a destroyed
    /// Flak's wreck holds with its ash, sinks during the fade and is then no longer drawn, while the Flak keeps its slot and
    /// destroyed state (the earlier session-long wreck is superseded).
    /// </summary>
    public class DestructionLifecycleTests : UnitTestFixture
    {
        private const string PanzerIVPath = "Assets/Data/Units/WW2/Multipurpose Tanks/Panzer IV.asset";
        private const float Dt = 0.025f;
        private UnitDefinition panzer4;

        [SetUp]
        public void SetUpLifecycle()
        {
            panzer4 = AssetDatabase.LoadAssetAtPath<UnitDefinition>(PanzerIVPath);
            Assert.IsNotNull(panzer4);
            CombatRemains.Clear();
            FlakFireControl.Clear();
            FlakFireControl.Enabled = false; // no Flak fire needed here: destructions are triggered directly
        }

        [TearDown]
        public void TearDownLifecycle()
        {
            FlakFireControl.Enabled = true;
            FlakFireControl.Clear();
            CombatRemains.Clear();
            foreach (BaseSpawner s in Object.FindObjectsByType<BaseSpawner>(FindObjectsInactive.Include))
                if (s.gameObject.name == "Test Map Spawner") Object.DestroyImmediate(s.gameObject);
        }

        private BaseController NpcBase(Vector3 position)
        {
            var spawner = new GameObject("Test Map Spawner");
            spawner.AddComponent<BaseSpawner>();
            created.Add(spawner);
            GameObject root = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(FoundationDir + "Tank Foundation.prefab"));
            root.name = "GeneratedBase_Tank_001";
            root.transform.SetParent(spawner.transform, false);
            root.transform.position = position;
            root.transform.localScale = Vector3.one * 6.5f;
            BaseController c = root.AddComponent<BaseController>();
            c.InitializeIdentity("BASE_TANK_001", "Tank Base");
            Assert.AreEqual(BaseConstruction.InitResult.Initialised, BaseConstruction.InitialiseBase(c, settings, null, out string e), e);
            Assert.AreEqual(NpcEnemyBases.PrepareResult.Converted, NpcEnemyBases.Prepare(c, out e), e);
            GroundNavigation.InvalidateObstacles();
            return c;
        }

        private GroundUnit Spawn(Vector3 p)
        {
            GameObject go = Object.Instantiate(panzer4.prefab, p, Quaternion.identity);
            created.Add(go);
            GroundUnit u = go.GetComponent<GroundUnit>();
            u.Initialize(panzer4, BaseController.PlayerOwnerId);
            u.Weapon.enabled = false;
            return u;
        }

        private static List<CombatRemains.Remains> Live() =>
            Enumerable.Range(0, CombatRemains.Capacity).Select(CombatRemains.Get).Where(r => r.live).ToList();

        private static void Step(float seconds) { for (float t = 0f; t < seconds - 1e-4f; t += Dt) UnitSystemDriver.Tick(Dt); }

        [Test]
        public void Troop_Remains_FadeIn_Hold5s_Fade1s_ThenNothingLeft()
        {
            GroundUnit u = Spawn(new Vector3(40f, 0f, 40f));
            Vector3 at = u.transform.position;
            u.Health.TakeDamage(1e9f, null);
            Assert.AreEqual(1, CombatEffects.Destructions, "one explosion");
            List<CombatRemains.Remains> live = Live();
            Assert.AreEqual(1, live.Count, "one remains");
            Assert.Less(Vector2.Distance(new Vector2(live[0].position.x, live[0].position.z), new Vector2(at.x, at.z)), 1e-3f, "at the exact death position");
            Assert.IsFalse(live[0].structure);

            Assert.AreEqual(0.15f, CombatRemains.FadeInSeconds, 1e-6f);
            Assert.AreEqual(5f, CombatRemains.HoldSeconds, 1e-6f);
            Assert.AreEqual(1f, CombatRemains.FadeSeconds, 1e-6f);
            Assert.AreEqual(0.5f, CombatRemains.AlphaAt(0.075f), 1e-3f, "half-way through the fade-in");
            Assert.AreEqual(1f, CombatRemains.AlphaAt(0.15f), 1e-6f, "fully visible after 0.15 s");
            Assert.AreEqual(1f, CombatRemains.AlphaAt(5f), 1e-6f, "fully visible for 5 s");
            Assert.AreEqual(0.5f, CombatRemains.AlphaAt(5.5f), 1e-3f, "half-way through the 1 s fade");
            Assert.AreEqual(0f, CombatRemains.AlphaAt(6f), 1e-6f, "gone at 6 s");

            Step(5.9f);
            Assert.AreEqual(1, Live().Count, "still fading at 5.9 s");
            Step(0.15f);
            Assert.AreEqual(0, Live().Count, "recycled after 6 s");
            Assert.IsTrue(u == null || !u.gameObject.activeInHierarchy || !u.IsAlive, "the troop object is gone");
            Assert.AreEqual(0, Object.FindObjectsByType<GroundUnit>(FindObjectsInactive.Exclude).Count(g => g.IsAlive && g.OwnerId == BaseController.PlayerOwnerId), "no wreck object left");
        }

        [Test]
        public void Flak_Wreck_HoldsWithTheAsh_SinksDuringTheFade_ThenIsNotDrawn_SlotAndStateKept()
        {
            BaseController b = NpcBase(Vector3.zero);
            BaseCombatState st = BaseCombatState.For(b);
            FlakHealth f = st.Flaks.First();
            string slot = f.SlotId;
            Renderer[] rs = f.GetComponentsInChildren<Renderer>(true);
            Assert.Greater(rs.Length, 0);
            Assert.IsTrue(rs.All(r => r.enabled), "intact Flak drawn");
            float scaleY = f.transform.localScale.y;

            f.TakeDamage(f.CurrentHitPoints, null);
            Assert.IsTrue(f.IsDestroyed);
            Assert.IsFalse(f.CanBeAttacked);
            Assert.IsTrue(rs.All(r => r.enabled && CombatTint.HasOverride(r)), "darkened wreck shown");
            Assert.AreEqual(1, Live().Count(r => r.structure), "Flak ash");
            Assert.AreEqual(1, FlakHealth.LiveWrecks);

            Step(4.9f);
            Assert.IsTrue(rs.All(r => r.enabled), "wreck still drawn while the ash holds");
            Assert.AreEqual(scaleY, f.transform.localScale.y, 1e-4f, "not sinking yet");
            Step(0.6f); // 5.5 s
            Assert.IsTrue(rs.All(r => r.enabled), "still drawn during the fade");
            Assert.AreEqual(scaleY * 0.5f, f.transform.localScale.y, scaleY * 0.06f, "sinking with the fade");
            Assert.IsFalse(f.WreckRemoved);
            Step(0.55f); // 6.05 s
            Assert.IsTrue(rs.All(r => !r.enabled), "no permanent wreck: nothing of the destroyed Flak is drawn");
            Assert.IsTrue(f.WreckRemoved);
            Assert.AreEqual(0, Live().Count, "ash recycled");
            Assert.AreEqual(0, FlakHealth.LiveWrecks);
            Assert.AreEqual(scaleY, f.transform.localScale.y, 1e-4f, "transform restored (only the visual is gone)");

            // The destroyed state and the predefined slot logic are unchanged.
            Assert.IsTrue(f != null && f.IsDestroyed && !f.CanBeAttacked, "still a destroyed Flak");
            Assert.AreEqual(slot, f.SlotId, "same slot");
            Assert.IsTrue(st.Flaks.Contains(f), "the base still lists it");
            Assert.AreEqual(1, st.Flaks.Count(x => x.IsDestroyed));
            Assert.AreSame(f, st.Flaks.First(x => x.SlotId == slot));
            Step(10f);
            Assert.IsTrue(rs.All(r => !r.enabled), "stays hidden");
        }

        [Test]
        public void ManySimultaneousDestructions_EachHasItsExplosionAndAsh_AllGoneAfterTheSameLifetime()
        {
            BaseController b = NpcBase(new Vector3(200f, 0f, 0f));
            BaseCombatState st = BaseCombatState.For(b);
            var troops = new List<GroundUnit>();
            for (int i = 0; i < 12; i++) troops.Add(Spawn(new Vector3((i % 4) * 1.5f, 0f, (i / 4) * 1.5f)));
            int explosions0 = CombatEffects.Destructions;
            foreach (GroundUnit u in troops) u.Health.TakeDamage(1e9f, null);
            foreach (FlakHealth f in st.Flaks) f.TakeDamage(f.CurrentHitPoints, null);
            int n = troops.Count + st.Flaks.Count;
            Assert.AreEqual(n, CombatEffects.Destructions - explosions0, "one explosion per destruction");
            Assert.AreEqual(n, Live().Count, "one remains per destruction");
            Step(3f);
            Assert.AreEqual(n, Live().Count, "all held");
            Assert.IsTrue(Live().All(r => CombatRemains.AlphaAt(r.age) == 1f), "all fully visible at 3 s");
            Step(2.5f);
            Assert.IsTrue(Live().All(r => Mathf.Abs(CombatRemains.AlphaAt(r.age) - 0.5f) < 0.05f), "all half-faded at 5.5 s");
            Step(0.55f);
            Assert.AreEqual(0, Live().Count, "all recycled after 6 s");
            Assert.AreEqual(0, FlakHealth.LiveWrecks, "no wreck left");
            Assert.IsTrue(st.Flaks.All(f => f.WreckRemoved && f.GetComponentsInChildren<Renderer>(true).All(r => !r.enabled)));
        }
    }
}
