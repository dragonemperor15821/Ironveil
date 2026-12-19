using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Ironveil.Economy;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Ironveil.Units.Tests
{
    /// <summary>
    /// Fix 9 (2026-12-19), Play Mode in the real World Explorer: the real frame loop lowers a Katyusha group's ammunition
    /// line with every salvo, shows a red 0 when it is empty and the new total after a refill, next to an Ammunition
    /// Support Tank group and an unlimited Wespe group. With IRONVEIL_CAPTURE_DIR set, each state is rendered there at
    /// several zoom distances. The emptied group then drives to the Home Base and is refilled once inside the base resupply
    /// radius, without a shot, at the exact price (2026-12-19).
    /// </summary>
    public class GroupAmmunitionPlayModeTests
    {
        private const string ScenePath = "Assets/Scenes/Ironveil - World Explorer.unity";

        private static GroundUnit Spawn(UnitDefinition d, Vector3 p, string owner)
        {
            if (Physics.Raycast(new Vector3(p.x, 5000f, p.z), Vector3.down, out RaycastHit hit, 10000f, ~0, QueryTriggerInteraction.Ignore)) p.y = hit.point.y;
            GroundUnit u = Object.Instantiate(d.prefab, p, Quaternion.identity).GetComponent<GroundUnit>();
            u.Initialize(d, owner);
            return u;
        }

        private static List<GroundUnit> Group(string id, int n, Vector3 at)
        {
            UnitDefinition d = UnitCatalog.Load().units.Single(u => u.unitId == id);
            var list = new List<GroundUnit>();
            for (int i = 0; i < n; i++)
            {
                GroundUnit u = Spawn(d, at + new Vector3(i % 4 * 0.9f, 0f, -(i / 4) * 1.1f), BaseController.PlayerOwnerId);
                var token = new object();
                Assert.IsTrue(TroopGroups.TryReserve(token, d));
                Assert.IsNotNull(TroopGroups.Admit(u, token));
                list.Add(u);
            }

            return list;
        }

        private static GroupSelectionIndicator Indicator => Object.FindAnyObjectByType<GroupSelectionIndicator>();

        private static GroupSelectionIndicator.Label Label(GroundUnit u) => Indicator.Labels.Single(l => l.group == TroopGroups.GroupOf(u));

        private static void Capture(Camera cam, Vector3 at, string name)
        {
            string dir = System.Environment.GetEnvironmentVariable("IRONVEIL_CAPTURE_DIR");
            if (string.IsNullOrEmpty(dir)) return;
            Directory.CreateDirectory(dir);
            var rt = new RenderTexture(1600, 900, 24) { antiAliasing = 4 };
            RenderTexture previous = RenderTexture.active;
            cam.targetTexture = rt;
            foreach (float distance in new[] { 10f, 22f, 60f })
            {
                cam.transform.position = at - cam.transform.forward * distance;
                FlakHpIndicators.Instance.Rebuild(cam);
                Indicator.Rebuild(cam);
                Canvas[] canvases = { FlakHpIndicators.Instance.LabelCanvas, Indicator.LabelCanvas };
                foreach (Canvas c in canvases)
                {
                    if (c == null) continue;
                    c.renderMode = RenderMode.ScreenSpaceCamera;
                    c.worldCamera = cam;
                    c.planeDistance = cam.nearClipPlane + 0.05f;
                }

                Canvas.ForceUpdateCanvases();
                cam.Render();
                cam.Render(); // the first render into a new target can return stale memory in batch mode
                foreach (Canvas c in canvases)
                {
                    if (c == null) continue;
                    c.renderMode = RenderMode.ScreenSpaceOverlay;
                    c.worldCamera = null;
                }

                RenderTexture.active = rt;
                var tex = new Texture2D(1600, 900, TextureFormat.RGB24, false);
                tex.ReadPixels(new Rect(0, 0, 1600, 900), 0, 0);
                tex.Apply();
                File.WriteAllBytes(Path.Combine(dir, $"{name}_{distance:0}.png"), tex.EncodeToPNG());
                RenderTexture.active = previous;
                Object.Destroy(tex);
            }

            cam.targetTexture = null;
            rt.Release();
        }

        [UnityTest]
        public IEnumerator WorldExplorer_FiringEmptyAndRefill_ShowTheGroupsRealAmmunition()
        {
            yield return new EnterPlayMode();
            LogAssert.ignoreFailingMessages = true;
            Scene scene = EditorSceneManager.LoadSceneInPlayMode(ScenePath, new LoadSceneParameters(LoadSceneMode.Single));
            yield return Ironveil.WorldGeneration.Tests.WorldGenerationTestUtil.WaitForFinalWorld(scene, ScenePath);
            BaseController home = null;
            int stable = 0;
            float start = Time.realtimeSinceStartup;
            while (stable < 30)
            {
                yield return null;
                if (Time.realtimeSinceStartup - start > 240f) Assert.Fail("World Explorer did not settle");
                home = Object.FindObjectsByType<BaseController>(FindObjectsInactive.Exclude).FirstOrDefault(c => c.IsHomeBase);
                BaseFlakDefence d = home != null ? BaseConstruction.GetDefence(home) : null;
                stable = d != null && d.InitialStateApplied ? stable + 1 : 0;
            }

            TroopGroups.GroupLimitOverride = 9;
            Assert.IsTrue(SupportVehicleRules.TryGetFootprint(home, out Vector2 c2, out _));
            Vector3 at = new Vector3(c2.x - 1.5f, 0f, c2.y - UnitDeploymentSettings.Current.baseResupplyRadius - 5f); // outside the base's resupply
            List<GroundUnit> katyushas = Group("katyusha", 7, at);
            List<GroundUnit> tanks = Group("ammosupporttank", 3, at + new Vector3(-7f, 0f, 0f));
            List<GroundUnit> wespes = Group("wespe", 5, at + new Vector3(7f, 0f, 0f));
            foreach (GroundUnit u in wespes) u.Weapon.enabled = false;
            UnitDefinition tough = Object.Instantiate(UnitCatalog.Load().units.Single(u => u.unitId == "maus"));
            tough.armour = 1e8f;
            GroundUnit target = Spawn(tough, at + new Vector3(1.3f, 0f, -7f), BaseController.NpcEnemyOwnerId);
            target.Weapon.enabled = false;

            var cam = new GameObject("Ammunition Capture Camera").AddComponent<Camera>();
            cam.fieldOfView = 38f;
            cam.nearClipPlane = 0.05f;
            cam.farClipPlane = 2000f;
            cam.enabled = false;
            cam.transform.rotation = Quaternion.Euler(30f, 0f, 0f);
            Vector3 view = katyushas[0].transform.position + new Vector3(1.3f, 0f, 0f);

            yield return null;
            yield return new WaitForEndOfFrame();
            Assert.AreEqual("120", Label(tanks[0]).ammunition, "3 Ammunition Support Tanks x 40");
            Assert.IsNull(Label(wespes[0]).ammunition, "unlimited");
            katyushas[0].Health.TakeDamage(katyushas[0].Health.MaxHealth * 0.4f, null);
            katyushas[5].Health.TakeDamage(katyushas[5].Health.MaxHealth * 0.4f, null);
            Capture(cam, view, "1_full");

            float end = Time.realtimeSinceStartup + 120f;
            while (katyushas.Count(u => u.Weapon.ShotsFired > 0) < 4)
            {
                if (Time.realtimeSinceStartup > end) Assert.Fail("the Katyushas did not fire");
                yield return new WaitForEndOfFrame();
                int shots = katyushas.Sum(u => u.Weapon.ShotsFired);
                Assert.AreEqual((140 - shots).ToString(), Label(katyushas[0]).ammunition, "drops in the frame of the shot");
            }

            Capture(cam, view, "2_firing");
            foreach (GroundUnit u in katyushas) UnitAmmunition.Set(u, 0);
            yield return new WaitForEndOfFrame();
            int before = katyushas.Sum(u => u.Weapon.ShotsFired);
            end = Time.time + 17f; // longer than the 15 s reload
            while (Time.time < end)
            {
                yield return new WaitForEndOfFrame();
                Assert.AreEqual("0", Label(katyushas[0]).ammunition);
                Assert.AreEqual(GroupSelectionIndicator.NoAmmunitionLabel, Label(katyushas[0]).ammunitionColour);
            }

            Assert.AreEqual(before, katyushas.Sum(u => u.Weapon.ShotsFired), "empty: holds fire");
            Capture(cam, view, "3_empty");
            foreach (GroundUnit u in katyushas) u.Weapon.enabled = false;
            UnitAmmunition.Add(katyushas[2], 12);
            yield return null;
            yield return new WaitForEndOfFrame();
            Assert.AreEqual("12", Label(katyushas[0]).ammunition);
            Assert.AreEqual(GroupSelectionIndicator.AmmunitionLabel, Label(katyushas[0]).ammunitionColour);
            Capture(cam, view, "4_refilled");

            // Drive to the Home Base: no refill outside the radius, the whole group full inside it, without a shot.
            float radius = UnitDeploymentSettings.Current.baseResupplyRadius;
            var firstRefill = new Dictionary<GroundUnit, float>();
            System.Action<BaseController, GroundUnit, int> onRefill = (b, u, n) =>
            {
                Assert.AreSame(home, b);
                if (!firstRefill.ContainsKey(u)) firstRefill[u] = BaseCombatState.FlatDistance(u.transform.position, home.transform.position);
            };
            // Balances far above the storage limit: no income runs, so the deduction can be checked exactly.
            ResourceLedger ledger = ResourceManager.Instance.Ledger;
            foreach (KeyValuePair<ResourceType, long> c in AmmunitionRefillRules.CostPerUnit) Assert.IsTrue(ledger.TryAddAboveCapacity(c.Key, 20000000, out _));
            long[] held = AmmunitionRefillRules.CostPerUnit.Select(c => { ledger.TryGetBalance(c.Key, out long v); return v; }).ToArray();
            SupportVehicleSystem.BaseResupplied += onRefill;
            before = katyushas.Sum(u => u.Weapon.ShotsFired);
            foreach (GroundUnit u in katyushas) Assert.IsTrue(u.CommandMove(u.transform.position + new Vector3(0f, 0f, 10f)));
            end = Time.realtimeSinceStartup + 120f;
            while (Label(katyushas[0]).ammunition != "140")
            {
                if (Time.realtimeSinceStartup > end) Assert.Fail("not refilled at the Home Base: " + Label(katyushas[0]).ammunition);
                yield return new WaitForEndOfFrame();
                Assert.AreEqual(katyushas.Sum(UnitAmmunition.Get).ToString(), Label(katyushas[0]).ammunition, "label = the real sum, in the frame of the refill");
            }

            SupportVehicleSystem.BaseResupplied -= onRefill;
            Assert.AreEqual(7, firstRefill.Count);
            for (int i = 0; i < held.Length; i++)
            {
                KeyValuePair<ResourceType, long> c = AmmunitionRefillRules.CostPerUnit[i];
                Assert.IsTrue(ledger.TryGetBalance(c.Key, out long now));
                Assert.AreEqual(held[i] - 128 * c.Value, now, "128 rounds paid in " + c.Key);
            }

            foreach (float d in firstRefill.Values) Assert.That(d, Is.InRange(radius - 1.5f, radius), "refilled on entering the radius");
            Assert.AreEqual(before, katyushas.Sum(u => u.Weapon.ShotsFired), "nobody fired");
            Capture(cam, katyushas[0].transform.position + new Vector3(1.3f, 0f, 0f), "5_at_base");
            yield return new ExitPlayMode();
        }
    }
}
