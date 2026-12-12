using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Ironveil.Combat.Tests
{
    /// <summary>
    /// Combat Visuals - Flak mesh preparation (2026-12-09), edit mode: each of the four Flak prefabs is split into a fixed
    /// foundation, a rotating turret, an elevating barrel group and one muzzle per barrel; at rest it reproduces the original
    /// mesh exactly; only the turret and the barrels move (never the Flak root or its foundation); the muzzles point where
    /// the barrels point; and the prefab references (GUIDs, Flak.asset levels) stay valid.
    /// </summary>
    public class FlakWeaponRigTests
    {
        private readonly List<Object> created = new List<Object>();
        private BuildingDefinition flak;

        [SetUp]
        public void SetUp()
        {
            flak = Resources.Load<ConstructionSettings>(ConstructionSettings.ResourcePath).BuildingCatalog.Get(BuildingType.Flak);
            Assert.IsNotNull(flak);
        }

        [TearDown]
        public void TearDown()
        {
            foreach (Object o in created) if (o != null) Object.DestroyImmediate(o);
            created.Clear();
        }

        private GameObject Instance(int level)
        {
            var go = (GameObject)PrefabUtility.InstantiatePrefab(flak.GetPrefab(level));
            created.Add(go);
            return go;
        }

        private static FlakModelBuilder.Spec Spec(int level) => FlakModelBuilder.Specs.Single(s => s.level == level);

        [Test]
        public void EveryLevel_HasFoundationTurretBarrelsAndMuzzles([Values(1, 2, 3, 4)] int level)
        {
            GameObject prefab = flak.GetPrefab(level);
            Assert.AreEqual(Spec(level).prefab, AssetDatabase.GetAssetPath(prefab), "Flak.asset level " + level);
            Assert.IsNull(prefab.GetComponent<MeshRenderer>(), "the whole-model renderer is gone (no duplicate of the parts)");
            FlakWeaponRig rig = prefab.GetComponent<FlakWeaponRig>();
            Assert.IsNotNull(rig);
            Transform root = prefab.transform;
            Assert.IsNotNull(root.Find(FlakModelBuilder.FoundationName)?.GetComponent<MeshRenderer>(), "fixed foundation");
            Assert.AreSame(root.Find(FlakModelBuilder.TurretPivotName), rig.TurretYaw);
            Assert.IsNotNull(rig.TurretYaw.Find(FlakModelBuilder.TurretName)?.GetComponent<MeshRenderer>(), "turret mesh");
            Assert.AreSame(rig.TurretYaw.Find(FlakModelBuilder.GunPivotName), rig.GunElevation, "the barrels ride on the turret");
            Assert.IsNotNull(rig.GunElevation.Find(FlakModelBuilder.GunName)?.GetComponent<MeshRenderer>(), "barrel group mesh");
            Assert.AreEqual(level == 4 ? 3 : 2, rig.MuzzleCount, "one muzzle per barrel");
            for (int i = 0; i < rig.MuzzleCount; i++) Assert.AreSame(rig.GunElevation, rig.Muzzle(i).parent, "muzzles elevate with the barrels");
            Assert.AreEqual(Quaternion.identity, rig.TurretYaw.localRotation, "rest pose");
            Assert.AreEqual(Quaternion.identity, rig.GunElevation.localRotation);
        }

        [Test]
        public void AtRest_ReproducesTheOriginalMeshExactly([Values(1, 2, 3, 4)] int level)
        {
            Mesh original = FlakModelBuilder.SourceMeshOf(Spec(level));
            GameObject go = Instance(level);
            var cells = new HashSet<(long, long, long)>();
            Bounds parts = default;
            bool any = false;
            foreach (MeshFilter mf in go.GetComponentsInChildren<MeshFilter>())
            {
                foreach (Vector3 v in mf.sharedMesh.vertices)
                {
                    Vector3 p = go.transform.InverseTransformPoint(mf.transform.TransformPoint(v)); // mesh space of the FBX
                    cells.Add(Key(p));
                    if (!any) { parts = new Bounds(p, Vector3.zero); any = true; } else parts.Encapsulate(p);
                }
            }

            int missing = 0;
            foreach (Vector3 v in original.vertices)
            {
                bool found = false;
                (long x, long y, long z) k = Key(v);
                for (int dx = -1; dx <= 1 && !found; dx++)
                for (int dy = -1; dy <= 1 && !found; dy++)
                for (int dz = -1; dz <= 1 && !found; dz++)
                    found = cells.Contains((k.x + dx, k.y + dy, k.z + dz));
                if (!found) missing++;
            }

            Assert.AreEqual(0, missing, $"every original vertex is in place at rest ({original.vertexCount} checked)");
            Assert.AreEqual(original.bounds.min.x, parts.min.x, 1e-4f); Assert.AreEqual(original.bounds.max.x, parts.max.x, 1e-4f);
            Assert.AreEqual(original.bounds.min.y, parts.min.y, 1e-4f); Assert.AreEqual(original.bounds.max.y, parts.max.y, 1e-4f);
            Assert.AreEqual(original.bounds.min.z, parts.min.z, 1e-4f); Assert.AreEqual(original.bounds.max.z, parts.max.z, 1e-4f);
            int partTriangles = go.GetComponentsInChildren<MeshFilter>().Sum(m => m.sharedMesh.triangles.Length / 3);
            Assert.GreaterOrEqual(partTriangles, original.triangles.Length / 3, "no triangle lost (cut faces are capped)");
        }

        private static (long, long, long) Key(Vector3 p) =>
            ((long)Mathf.Floor(p.x * 2000f), (long)Mathf.Floor(p.y * 2000f), (long)Mathf.Floor(p.z * 2000f));

        [Test]
        public void Aiming_TurnsOnlyTheTurretAndBarrels_MuzzlesFollowTheTarget([Values(1, 2, 3, 4)] int level)
        {
            GameObject go = Instance(level);
            go.transform.position = new Vector3(5f, 0f, 3f);
            FlakWeaponRig rig = go.GetComponent<FlakWeaponRig>();
            Transform foundation = go.transform.Find(FlakModelBuilder.FoundationName);
            Quaternion rootRot = go.transform.rotation, foundationRot = foundation.rotation;
            Vector3 foundationPos = foundation.position;
            Vector3 restTip = rig.Muzzle(0).position;

            // A target off to the side at the muzzle height, far away: the turret must turn about 120 degrees.
            Vector3 fwd = rig.Muzzle(0).forward;
            Vector3 side = Quaternion.AngleAxis(120f, Vector3.up) * new Vector3(fwd.x, 0f, fwd.z).normalized;
            Vector3 target = rig.Muzzle(0).position + side * 400f;
            for (int i = 0; i < 400 && !rig.AimAt(target, 0.02f); i++) { }
            Assert.AreEqual(120f, Mathf.Abs(rig.Yaw), 1.5f, "turret turned toward the target");
            Assert.AreEqual(0f, rig.Elevation, 1f);
            for (int i = 0; i < rig.MuzzleCount; i++)
            {
                Transform m = rig.Muzzle(i);
                Assert.Less(Vector3.Angle(m.forward, target - m.position), 2f, $"muzzle {i + 1} points at the target");
            }

            Assert.AreEqual(rootRot, go.transform.rotation, "the Flak root never rotates");
            Assert.AreEqual(foundationRot, foundation.rotation, "the foundation never rotates");
            Assert.AreEqual(foundationPos, foundation.position);

            // A high target: the barrels elevate (tips rise), limited to the elevation range.
            rig.ResetPose();
            Assert.Less(Vector3.Distance(restTip, rig.Muzzle(0).position), 1e-5f, "reset restores the authored pose");
            Vector3 up = rig.Muzzle(0).position + fwd * 10f + Vector3.up * 10f; // 45 degrees above the barrel line
            for (int i = 0; i < 400 && !rig.AimAt(up, 0.02f); i++) { }
            Assert.Greater(rig.Elevation, 40f, "barrels elevated");
            Assert.Less(rig.Elevation, FlakModelBuilder.MaxElevation + 0.01f);
            Assert.Greater(rig.Muzzle(0).position.y, restTip.y + 0.001f, "the barrel tips rise");
            Assert.Greater(Vector3.Dot(rig.Muzzle(0).forward, Vector3.up), 0.5f, "the muzzle points upward");
            rig.SetPose(0f, 200f);
            Assert.AreEqual(FlakModelBuilder.MaxElevation, rig.Elevation, 1e-4f, "clamped");
            Assert.AreEqual(foundationRot, foundation.rotation);
        }

        [Test]
        public void References_StayValid()
        {
            Assert.AreEqual("a7117640cc68c364c9e22dcab487dbd3", AssetDatabase.AssetPathToGUID(Spec(1).prefab));
            Assert.AreEqual("5b89506d29c936e42b9527e6d14db296", AssetDatabase.AssetPathToGUID(Spec(2).prefab));
            Assert.AreEqual("6aca80d623f285245887de604db6575f", AssetDatabase.AssetPathToGUID(Spec(3).prefab));
            for (int level = 1; level <= 4; level++)
            {
                GameObject prefab = flak.GetPrefab(level);
                Assert.IsNotNull(prefab, "Flak.asset level " + level);
                Assert.AreEqual(Spec(level).fbx, AssetDatabase.GetAssetPath(PrefabUtility.GetCorrespondingObjectFromOriginalSource(prefab)),
                    "variant of the original model");
                Assert.IsTrue(prefab.GetComponentsInChildren<MeshRenderer>().All(r => r.sharedMaterial != null), "materials kept");
            }

            // The base prefabs that place the L6 Base Turret FBX directly keep referencing it.
            GameObject l6 = AssetDatabase.LoadAssetAtPath<GameObject>(Spec(4).fbx);
            Assert.IsNotNull(l6.GetComponentInChildren<MeshRenderer>(), "the FBX itself is untouched");
        }
    }
}
