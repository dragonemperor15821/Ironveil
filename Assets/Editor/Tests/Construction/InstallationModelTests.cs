using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Ironveil.Construction.Tests
{
    /// <summary>
    /// Row 2 Boxes 4-6 installation models (Jammer Tower, Sight Tower, Detector; L1 and L2): the original FBX files are
    /// untouched, the split meshes lose and duplicate nothing, every moving part hangs from its own pivot on its rotation
    /// axis, the Detector dish clears the moved mast and the structure over a full 360 degree spin, the Sight Tower
    /// camera clears the tower over its whole +-45 degree scan, and InstallationAnimator moves only the pivots.
    /// The clearance checks re-measure the SAVED prefabs (their real transforms), independently of the builder's search.
    /// </summary>
    public class InstallationModelTests
    {
        private static readonly Quaternion ImportRotation = Quaternion.Euler(270f, 0f, 0f);

        private static IEnumerable<InstallationModelBuilder.Spec> Specs => InstallationModelBuilder.Specs;

        private static GameObject LoadPrefab(InstallationModelBuilder.Spec s) => AssetDatabase.LoadAssetAtPath<GameObject>(s.PrefabPath);

        /// <summary>Root-space point -> imported mesh space (z up).</summary>
        private static Vector3 ToMesh(Vector3 root) => Quaternion.Inverse(ImportRotation) * root;

        private static Matrix4x4 MeshSpaceMatrix(Transform root, Transform part) =>
            Matrix4x4.Rotate(Quaternion.Inverse(ImportRotation)) * root.worldToLocalMatrix * part.localToWorldMatrix;

        private static List<Vector3> SamplePart(Transform root, Transform part, System.Func<Vector3, bool> keep = null)
        {
            Mesh m = part.GetComponent<MeshFilter>().sharedMesh;
            return InstallationClearance.Sample(m, MeshSpaceMatrix(root, part), InstallationModelBuilder.SampleSpacing, keep);
        }

        // ------------------------------------------------------------------ originals and structure

        [TestCase("Level 1 Jammer Tower", "5b178301be78e848195eb9ff59e01aea")]
        [TestCase("Level 2 Jammer Tower", "c7700af3371652876d6593df560e970f")]
        [TestCase("Level 1 Sight Tower", "a0158464439798644bf761face05eb52")]
        [TestCase("Level 2 Sight Tower", "0e84c55f5e6ebcba41cf7902e785f5f0")]
        [TestCase("Level 1 Detector", "300c48d7323e81cab2629b2530a91efa")]
        [TestCase("Level 2 Detector", "0a4f99c3dc6cfd223c87e2d279a2a08f")]
        public void OriginalFbxIsByteIdenticalToTheTripoExport(string folder, string md5)
        {
            string guid = AssetDatabase.FindAssets("t:Model", new[] { "Assets/TripoModels/" + folder }).Single();
            byte[] bytes = File.ReadAllBytes(AssetDatabase.GUIDToAssetPath(guid));
            using (var h = MD5.Create())
                Assert.AreEqual(md5, string.Concat(h.ComputeHash(bytes).Select(b => b.ToString("x2"))), folder);
        }

        [Test]
        public void EveryPrefabHasAnIdentityRootAnAnimatorAndTheExpectedMovingParts()
        {
            var expected = new Dictionary<string, string[]>
            {
                { "Level 1 Jammer Tower", new[] { "Ring Pivot" } },
                { "Level 2 Jammer Tower", new[] { "Ring Lower Pivot", "Ring Upper Pivot" } },
                { "Level 1 Sight Tower", new[] { "Camera Pivot" } },
                { "Level 2 Sight Tower", new[] { "Camera Pivot" } },
                { "Level 1 Detector", new[] { "Dish Pivot" } },
                { "Level 2 Detector", new[] { "Dish Pivot" } },
            };
            foreach (var s in Specs)
            {
                GameObject p = LoadPrefab(s);
                Assert.IsNotNull(p, s.PrefabPath);
                Assert.AreEqual(Quaternion.identity, p.transform.localRotation, s.Folder + " root rotation");
                Assert.AreEqual(Vector3.one, p.transform.localScale, s.Folder + " root scale");
                Assert.IsNotNull(p.transform.Find("Static"), s.Folder + " Static");
                var anim = p.GetComponent<InstallationAnimator>();
                Assert.IsNotNull(anim, s.Folder + " animator");
                CollectionAssert.AreEqual(expected[s.Folder], anim.Parts.Select(x => x.pivot.name).ToArray(), s.Folder + " animated parts");
                foreach (var part in anim.Parts)
                {
                    Assert.AreSame(p.transform, part.pivot.parent, part.pivot.name + " hangs directly from the root");
                    Assert.AreEqual(Quaternion.identity, part.pivot.localRotation, part.pivot.name + " carries no rotation (turns about the slot's up axis)");
                    Assert.IsNotNull(part.visibilityRenderer, part.pivot.name + " renderer");
                    Assert.IsTrue(part.visibilityRenderer.transform.IsChildOf(part.pivot), part.pivot.name + " mesh is under its pivot");
                }

                if (s.kind == InstallationModelBuilder.Kind.Detector) Assert.IsNotNull(p.transform.Find("Mast"), s.Folder + " separate Mast");
            }
        }

        // ------------------------------------------------------------------ split integrity

        [Test]
        public void TheSplitAssignsEveryTriangleOnceAndKeepsTheSurfaceArea()
        {
            foreach (var s in Specs)
            {
                var a = InstallationModelBuilder.Analyse(s, false);
                Assert.AreEqual(a.source.TriangleCount, a.partOf.Length, s.Folder);
                Assert.IsTrue(a.partOf.All(x => x >= 0 && x < a.partNames.Count), s.Folder + ": every triangle in exactly one part");
                double original = InstallationModelBuilder.Area(a.original), split = InstallationModelBuilder.Area(a.source);
                Assert.AreEqual(original, split, original * 1e-5, s.Folder + ": the exact cuts keep the surface area");
                if (s.kind == InstallationModelBuilder.Kind.JammerTower)
                    Assert.AreEqual(a.original.TriangleCount, a.source.TriangleCount, s.Folder + ": the rings are separate pieces, nothing is cut");
            }
        }

        [Test]
        public void SavedPartMeshesMatchARebuildOfTheSplit()
        {
            foreach (var s in Specs.Where(x => !(x.kind == InstallationModelBuilder.Kind.SightTower && x.level == 1)))
            {
                var a = InstallationModelBuilder.Analyse(s, false);
                for (int p = 0; p < a.partNames.Count; p++)
                {
                    string name = a.partNames[p];
                    var pr = InstallationMeshSplitter.BuildPart(a.source, a.partOf, p, a.pivots[p], "check", true,
                        name == "Mast" ? a.plinthCopy : null, new Vector3(0f, 0f, InstallationModelBuilder.PlinthCopyLift));
                    Mesh saved = AssetDatabase.LoadAssetAtPath<Mesh>($"{s.SplitFolder}/{s.Folder} {name}.asset");
                    Assert.IsNotNull(saved, $"{s.Folder} {name} mesh asset");
                    Assert.AreEqual(pr.mesh.triangles.Length, saved.triangles.Length, $"{s.Folder} {name} triangles");
                    Assert.AreEqual(pr.mesh.vertexCount, saved.vertexCount, $"{s.Folder} {name} vertices");
                    Assert.AreEqual(0, pr.openChains, $"{s.Folder} {name}: every cut loop is closed and capped");
                    Assert.AreEqual(0, pr.fanFallbackLoops, $"{s.Folder} {name}: every cap is a clean planar triangulation");
                    Object.DestroyImmediate(pr.mesh);
                }
            }
        }

        // ------------------------------------------------------------------ pivots on their axes

        [Test]
        public void EveryPivotSitsOnItsRotationAxis()
        {
            foreach (var s in Specs.Where(x => !(x.kind == InstallationModelBuilder.Kind.SightTower && x.level == 1)))
            {
                var a = InstallationModelBuilder.Analyse(s, false);
                GameObject prefab = LoadPrefab(s);
                foreach (var part in prefab.GetComponent<InstallationAnimator>().Parts)
                {
                    string name = part.pivot.name.Replace(" Pivot", "");
                    Vector3 expected = InstallationModelBuilder.ToRoot(a.pivots[a.PartIndex(name)]);
                    Assert.That(Vector3.Distance(expected, part.pivot.localPosition), Is.LessThan(1e-4f), $"{s.Folder} {name} pivot position");

                    // The moving mesh is centred on the pivot: rings by circle fit, dish and camera by their cut (neck) circle.
                    Mesh m = part.visibilityRenderer.GetComponent<MeshFilter>().sharedMesh;
                    Vector3[] v = m.vertices;
                    List<Vector3> axisPts = s.kind == InstallationModelBuilder.Kind.JammerTower
                        ? v.ToList()
                        : v.Where(p => Mathf.Abs(p.z) < 1e-4f).ToList(); // the neck cut lies exactly on z = 0 (pivot plane)
                    Assert.That(axisPts.Count, Is.GreaterThan(2), $"{s.Folder} {name} axis points");
                    Vector2 c = InstallationClearance.CircleCentre(axisPts, out _);
                    Assert.That(c.magnitude, Is.LessThan(0.005f), $"{s.Folder} {name}: mesh centred on the pivot axis (offset {c.magnitude:F4})");
                }
            }
        }

        // ------------------------------------------------------------------ clearances (measured on the saved prefabs)

        [TestCase(1)]
        [TestCase(2)]
        [Timeout(600000)]
        public void DetectorDishClearsTheMastAndTheStructureOverAFull360(int level)
        {
            var s = InstallationModelBuilder.Find(InstallationModelBuilder.Kind.Detector, level);
            var a = InstallationModelBuilder.Analyse(s);
            GameObject prefab = LoadPrefab(s);
            Transform root = prefab.transform;
            Transform pivot = root.Find("Dish Pivot");
            Transform dish = pivot.Find("Dish");
            Transform mast = root.Find("Mast");
            Transform stat = root.Find("Static");
            Vector3 axis3 = ToMesh(pivot.localPosition);
            var axis = new Vector2(axis3.x, axis3.y);

            List<Vector3> dishPts = SamplePart(root, dish);
            List<Vector3> mastPts = SamplePart(root, mast);
            var vsMast = InstallationClearance.SweptMinDistance(dishPts, mastPts, axis, 0f, 360f);
            Assert.That(vsMast.distance, Is.GreaterThanOrEqualTo(InstallationModelBuilder.DetectorClearanceMargin),
                $"L{level} dish vs mast over 360 degrees: {vsMast.distance:F4}");

            float ignoreR = a.neckRadius + 0.03f, ignoreZ = a.neckZ - 0.06f;
            List<Vector3> statPts = SamplePart(root, stat, p => !(new Vector2(p.x - axis.x, p.y - axis.y).magnitude <= ignoreR && p.z >= ignoreZ));
            var vsStatic = InstallationClearance.SweptMinDistance(dishPts, statPts, axis, 0f, 360f);
            Assert.That(vsStatic.distance, Is.GreaterThanOrEqualTo(InstallationModelBuilder.DetectorClearanceMargin),
                $"L{level} dish vs structure over 360 degrees: {vsStatic.distance:F4}");

            Assert.That(a.mastOffset.magnitude, Is.LessThan(0.08f), $"L{level} mast moved only slightly ({a.mastOffset.magnitude:F4})");
            if (s.copyPlinth)
                Assert.That(a.mastFootSupported, Is.GreaterThanOrEqualTo(0.95f), $"L{level} moved pole stands on the (duplicated) plinth ({a.mastFootSupported:P0})");
            else // pole-only move on its own tapering buttress: the shift must stay within a fraction of the pole's width
                Assert.That(a.mastOffset.magnitude, Is.LessThanOrEqualTo(0.02f), $"L{level} pole shift on its buttress ({a.mastOffset.magnitude:F4})");
        }

        [TestCase(1)]
        [TestCase(2)]
        public void SightTowerCameraClearsTheTowerOverItsWholeScan(int level)
        {
            var s = InstallationModelBuilder.Find(InstallationModelBuilder.Kind.SightTower, level);
            GameObject prefab = LoadPrefab(s);
            Transform root = prefab.transform;
            Transform pivot = root.Find("Camera Pivot");
            Transform cam = pivot.Find("Camera");
            Vector3 axis3 = ToMesh(pivot.localPosition);
            List<Vector3> camPts = SamplePart(root, cam);
            float baseZ = axis3.z;
            List<Vector3> statPts = SamplePart(root, root.Find("Static"), p => p.z > baseZ + 0.004f);
            var r = InstallationClearance.SweptMinDistance(camPts, statPts, new Vector2(axis3.x, axis3.y),
                -InstallationAnimator.SightScanHalfAngle, InstallationAnimator.SightScanHalfAngle);
            Assert.IsTrue(!r.hasStatic || r.distance >= InstallationModelBuilder.SightClearanceMargin,
                $"L{level} camera scan clearance {r.distance:F4}");

            // The camera's neck stands on the roof: the roof is at most the allowed unevenness below any neck point.
            Mesh statMesh = root.Find("Static").GetComponent<MeshFilter>().sharedMesh;
            Matrix4x4 sm = MeshSpaceMatrix(root, root.Find("Static"));
            // Neck samples taken in the camera's own frame (as the builder does), then placed by the prefab's transforms.
            Mesh camMesh = cam.GetComponent<MeshFilter>().sharedMesh;
            Matrix4x4 cm = MeshSpaceMatrix(root, cam);
            var neck = InstallationClearance.Sample(camMesh, Matrix4x4.identity, InstallationModelBuilder.SampleSpacing, q => q.z < 0.003f)
                .Select(q => cm.MultiplyPoint3x4(q)).ToList();
            Assert.That(neck.Count, Is.GreaterThan(10), $"L{level} neck samples");
            foreach (Vector3 p in neck)
            {
                float? h = InstallationClearance.HeightAt(statMesh, sm, new Vector2(p.x, p.y));
                Assert.IsTrue(h.HasValue, $"L{level} roof under the camera neck");
                Assert.That(baseZ - h.Value, Is.LessThanOrEqualTo(InstallationModelBuilder.MaxMountFloat + 1e-4f), $"L{level} gap between the neck's base plane and the roof");
                Assert.That(h.Value - baseZ, Is.LessThanOrEqualTo(1e-3f), $"L{level} neck does not sink into the roof");
            }
        }

        // ------------------------------------------------------------------ animation

        [Test]
        public void SpinIsContinuousAndWraps()
        {
            var part = new InstallationAnimator.Part { mode = InstallationAnimator.Mode.Spin, degreesPerSecond = 30f };
            Assert.AreEqual(0f, InstallationAnimator.AngleAt(part, 0f, 0f), 1e-4f);
            Assert.AreEqual(90f, InstallationAnimator.AngleAt(part, 3f, 0f), 1e-3f);
            Assert.AreEqual(30f, InstallationAnimator.AngleAt(part, 13f, 0f), 1e-3f, "wraps at 360");
            Assert.AreEqual(180f, InstallationAnimator.AngleAt(part, 0f, 0.5f), 1e-3f, "phase offsets the start angle");
            var reverse = new InstallationAnimator.Part { mode = InstallationAnimator.Mode.Spin, degreesPerSecond = -45f };
            Assert.AreEqual(315f, InstallationAnimator.AngleAt(reverse, 1f, 0f), 1e-3f, "negative speed turns the other way");
        }

        [Test]
        public void ScanSweepsLeftAndRightAndReversesSmoothly()
        {
            var part = new InstallationAnimator.Part { mode = InstallationAnimator.Mode.Scan, scanHalfAngle = 45f, scanPeriod = 6f };
            float max = float.MinValue, min = float.MaxValue, prev = InstallationAnimator.AngleAt(part, 0f, 0f), maxStep = 0f;
            for (float t = 0.01f; t <= 12f; t += 0.01f)
            {
                float a = InstallationAnimator.AngleAt(part, t, 0f);
                max = Mathf.Max(max, a); min = Mathf.Min(min, a);
                maxStep = Mathf.Max(maxStep, Mathf.Abs(a - prev));
                prev = a;
            }

            Assert.AreEqual(45f, max, 0.01f, "reaches +45");
            Assert.AreEqual(-45f, min, 0.01f, "reaches -45");
            Assert.That(maxStep, Is.LessThanOrEqualTo(45f * 2f * Mathf.PI * 0.01f / 6f + 1e-3f), "no jump anywhere (continuous)");
            // Smooth reversal: the motion slows to a stop at both ends (tiny step around the extremes).
            float nearTop = Mathf.Abs(InstallationAnimator.AngleAt(part, 1.5f + 0.01f, 0f) - InstallationAnimator.AngleAt(part, 1.5f, 0f));
            float middle = Mathf.Abs(InstallationAnimator.AngleAt(part, 0.01f, 0f) - InstallationAnimator.AngleAt(part, 0f, 0f));
            Assert.That(nearTop, Is.LessThan(middle * 0.05f), "eases into the reversal");
            Assert.AreEqual(InstallationAnimator.AngleAt(part, 0.7f, 0f), InstallationAnimator.AngleAt(part, 6.7f, 0f), 1e-3f, "periodic");
        }

        [Test]
        public void PhaseIsDeterministicAndDiffersBetweenInstallations()
        {
            float a = InstallationAnimator.PhaseFor("BASE_TANK_001/JammerTower_R");
            Assert.AreEqual(a, InstallationAnimator.PhaseFor("BASE_TANK_001/JammerTower_R"), "same key, same phase");
            Assert.That(a, Is.GreaterThanOrEqualTo(0f).And.LessThan(1f));
            Assert.AreNotEqual(a, InstallationAnimator.PhaseFor("BASE_TANK_001/JammerTower_L"), "left and right differ");
            Assert.AreNotEqual(a, InstallationAnimator.PhaseFor("BASE_TANK_002/JammerTower_R"), "bases differ");
            var phases = Enumerable.Range(0, 200).Select(i => InstallationAnimator.PhaseFor($"BASE_{i:000}/Detector_R")).ToList();
            Assert.That(phases.Distinct().Count(), Is.GreaterThan(195), "well spread");
        }

        [Test]
        public void ApplyAtTurnsOnlyThePivotsAboutTheirUpAxis()
        {
            foreach (var s in Specs)
            {
                GameObject go = (GameObject)PrefabUtility.InstantiatePrefab(LoadPrefab(s));
                try
                {
                    var anim = go.GetComponent<InstallationAnimator>();
                    var before = go.GetComponentsInChildren<Transform>(true).ToDictionary(t => t, t => (t.localPosition, t.localRotation, t.localScale));
                    anim.SetPhase(0.25f);
                    anim.ApplyAt(3.7f);
                    var pivots = new HashSet<Transform>(anim.Parts.Select(p => p.pivot));
                    foreach (var kv in before)
                    {
                        Transform t = kv.Key;
                        Assert.AreEqual(kv.Value.localPosition, t.localPosition, $"{s.Folder} {t.name} position unchanged");
                        Assert.AreEqual(kv.Value.localScale, t.localScale, $"{s.Folder} {t.name} scale unchanged");
                        if (!pivots.Contains(t))
                        {
                            Assert.AreEqual(kv.Value.localRotation, t.localRotation, $"{s.Folder} {t.name} (not a pivot) does not move");
                            continue;
                        }

                        Assert.AreNotEqual(kv.Value.localRotation, t.localRotation, $"{s.Folder} {t.name} turned");
                        Assert.That(Vector3.Angle(t.localRotation * Vector3.up, Vector3.up), Is.LessThan(1e-3f), $"{s.Folder} {t.name} turns about its up axis only");
                    }

                    foreach (var part in anim.Parts)
                    {
                        float expected = InstallationAnimator.AngleAt(part, 3.7f, 0.25f);
                        float actual = Vector3.SignedAngle(Vector3.forward, part.pivot.localRotation * Vector3.forward, Vector3.up);
                        Assert.AreEqual(0f, Mathf.DeltaAngle(expected, actual), 1e-2f, $"{s.Folder} {part.pivot.name} angle");
                    }
                }
                finally { Object.DestroyImmediate(go); }
            }
        }

        [Test]
        public void AgreedSpeedsAreConfigured()
        {
            InstallationAnimator.Part[] P(InstallationModelBuilder.Kind k, int l) =>
                LoadPrefab(InstallationModelBuilder.Find(k, l)).GetComponent<InstallationAnimator>().Parts;
            Assert.AreEqual(30f, P(InstallationModelBuilder.Kind.JammerTower, 1)[0].degreesPerSecond);
            Assert.AreEqual(30f, P(InstallationModelBuilder.Kind.JammerTower, 2)[0].degreesPerSecond);
            Assert.AreEqual(-45f, P(InstallationModelBuilder.Kind.JammerTower, 2)[1].degreesPerSecond, "L2 upper ring counter-rotates");
            foreach (int l in new[] { 1, 2 })
            {
                var d = P(InstallationModelBuilder.Kind.Detector, l)[0];
                Assert.AreEqual(InstallationAnimator.Mode.Spin, d.mode); Assert.AreEqual(20f, d.degreesPerSecond);
                var c = P(InstallationModelBuilder.Kind.SightTower, l)[0];
                Assert.AreEqual(InstallationAnimator.Mode.Scan, c.mode); Assert.AreEqual(45f, c.scanHalfAngle); Assert.AreEqual(6f, c.scanPeriod);
            }
        }
    }
}
