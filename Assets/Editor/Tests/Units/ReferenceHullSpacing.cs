using System.Collections.Generic;
using UnityEngine;

namespace Ironveil.Units.Tests
{
    /// <summary>
    /// REFERENCE, TESTS ONLY: the neighbour search and spacing check of VehicleHullSpacing as they were before the narrower
    /// search (commit 6ead14b), copied unchanged with their own grid, constants and geometry. HullSpacingEquivalenceTests
    /// holds the production search to exactly these decisions. Do not optimise this class; change it only when the spacing
    /// RULE itself is changed on purpose.
    /// </summary>
    internal static class ReferenceHullSpacing
    {
        public const float Clearance = 0.01f;
        public const float MaxSweepStep = 0.08f;
        public const float GridCell = 2f;
        private static readonly Dictionary<long, List<GroundUnit>> grid = new Dictionary<long, List<GroundUnit>>(128);
        private static readonly Stack<List<GroundUnit>> freeCells = new Stack<List<GroundUnit>>();
        private static readonly List<GroundUnit> nearby = new List<GroundUnit>(32);
        private static bool gridValid;
        private static int gridRegistryVersion = -1;
        private static float stepSeconds = 0.25f;
        private static float maxReach, maxDeployGap, movePad;

        /// <summary>Movement since the grid was built that the search allows for (test access).</summary>
        public static float MovePad { get { EnsureGrid(); return movePad; } }

        public static void BeginStep(float deltaSeconds)
        {
            gridValid = false;
            if (deltaSeconds > 0f) stepSeconds = deltaSeconds;
        }

        private static int GridCoord(float v) => Mathf.FloorToInt(v / GridCell);
        private static long GridKey(int x, int z) => ((long)x << 32) ^ (uint)z;

        private static void EnsureGrid()
        {
            if (gridValid && gridRegistryVersion == UnitRegistry.Version) return;
            gridValid = true;
            gridRegistryVersion = UnitRegistry.Version;
            foreach (List<GroundUnit> l in grid.Values) { l.Clear(); freeCells.Push(l); }
            grid.Clear();
            maxReach = 0f;
            maxDeployGap = 0f;
            float maxSpeed = 0f;
            IReadOnlyList<GroundUnit> all = UnitRegistry.All;
            for (int i = 0; i < all.Count; i++)
            {
                GroundUnit u = all[i];
                if (u == null || !u.IsAlive || u.HullSize.x <= 0f || u.HullSize.y <= 0f) continue;
                Vector3 p = u.transform.position;
                long key = GridKey(GridCoord(p.x), GridCoord(p.z));
                if (!grid.TryGetValue(key, out List<GroundUnit> list))
                {
                    list = freeCells.Count > 0 ? freeCells.Pop() : new List<GroundUnit>(8);
                    grid.Add(key, list);
                }

                list.Add(u);
                maxReach = Mathf.Max(maxReach, Reach(u));
                maxDeployGap = Mathf.Max(maxDeployGap, DeploymentFollowGap(u));
                if (u.Mover != null) maxSpeed = Mathf.Max(maxSpeed, u.Mover.Speed);
            }

            // Anyone may have moved this far since the grid was built (drive step plus clearance nudges / yields).
            movePad = 3f * maxSpeed * stepSeconds + 0.5f;
        }

        /// <summary>Every unit that may be within <see cref="Relevant"/> range of <paramref name="a"/> placed at <paramref name="around"/>.</summary>
        private static List<GroundUnit> Candidates(GroundUnit a, Vector3 around)
        {
            EnsureGrid();
            nearby.Clear();
            float r = Reach(a) + maxReach + Mathf.Max(Clearance, maxDeployGap) + MaxSweepStep + movePad;
            int minX = GridCoord(around.x - r), maxX = GridCoord(around.x + r);
            int minZ = GridCoord(around.z - r), maxZ = GridCoord(around.z + r);
            for (int x = minX; x <= maxX; x++)
            for (int z = minZ; z <= maxZ; z++)
                if (grid.TryGetValue(GridKey(x, z), out List<GroundUnit> list)) nearby.AddRange(list);
            return nearby;
        }

        private static Vector2 Forward(float yaw)
        {
            float r = yaw * Mathf.Deg2Rad;
            return new Vector2(Mathf.Sin(r), Mathf.Cos(r));
        }

        /// <summary>
        /// Separation of two oriented rectangles (centres, forward axes, size x = width, y = length): the largest gap along
        /// the four separating axes. Positive: apart by at least that much; negative: overlapping by that much (depth).
        /// </summary>
        public static float Gap(Vector2 ca, Vector2 fa, Vector2 sizeA, Vector2 cb, Vector2 fb, Vector2 sizeB)
        {
            Vector2 ra = new Vector2(fa.y, -fa.x), rb = new Vector2(fb.y, -fb.x);
            Vector2 d = cb - ca;
            float best = float.NegativeInfinity;
            for (int k = 0; k < 4; k++)
            {
                Vector2 ax = k == 0 ? fa : k == 1 ? ra : k == 2 ? fb : rb;
                float ea = Mathf.Abs(Vector2.Dot(fa, ax)) * sizeA.y * 0.5f + Mathf.Abs(Vector2.Dot(ra, ax)) * sizeA.x * 0.5f;
                float eb = Mathf.Abs(Vector2.Dot(fb, ax)) * sizeB.y * 0.5f + Mathf.Abs(Vector2.Dot(rb, ax)) * sizeB.x * 0.5f;
                float g = Mathf.Abs(Vector2.Dot(d, ax)) - ea - eb;
                if (g > best) best = g;
            }

            return best;
        }

        private static Vector2 HullCentre(GroundUnit u, Vector3 position, Vector2 forward)
        {
            Vector2 right = new Vector2(forward.y, -forward.x);
            return new Vector2(position.x, position.z) + right * u.HullCentre.x + forward * u.HullCentre.y;
        }

        /// <summary>Gap between <paramref name="a"/> placed at (<paramref name="position"/>, <paramref name="yaw"/>) and <paramref name="b"/> where it stands.</summary>
        public static float GapAt(GroundUnit a, Vector3 position, float yaw, GroundUnit b)
        {
            Vector2 fa = Forward(yaw), fb = Forward(b.transform.eulerAngles.y);
            return Gap(HullCentre(a, position, fa), fa, a.HullSize, HullCentre(b, b.transform.position, fb), fb, b.HullSize);
        }

        private static float Reach(GroundUnit u) => 0.5f * u.HullSize.magnitude + u.HullCentre.magnitude;

        /// <summary>True when the normal FIELD rule governs <paramref name="a"/>: a living field troop (Ready) with a measured hull.</summary>
        public static bool Applies(GroundUnit a) =>
            a != null && a.State == UnitState.Ready && a.HullSize.x > 0f && a.HullSize.y > 0f;

        /// <summary>True when <paramref name="a"/> is under the deployment safeguard (deploying, with a measured hull).</summary>
        public static bool InDeployment(GroundUnit a) =>
            a != null && a.State == UnitState.Deploying && a.IsAlive && a.HullSize.x > 0f && a.HullSize.y > 0f;

        private static bool Governed(GroundUnit a) => Applies(a) || InDeployment(a);

        /// <summary>
        /// Gap a deploying vehicle keeps behind <paramref name="leader"/> (an earlier deploying vehicle): the leader's half
        /// hull length plus twice its hull-centre offset, so the leader can pivot in place (into a corridor or its slot)
        /// without its swinging hull reaching the follower (a rotated rectangle stays within its half length of the unrotated
        /// one), plus <see cref="Clearance"/>.
        /// </summary>
        public static float DeploymentFollowGap(GroundUnit leader) =>
            0.5f * leader.HullSize.y + 2f * leader.HullCentre.magnitude + Clearance;

        private static bool Relevant(GroundUnit a, GroundUnit b, Vector3 around)
        {
            if (b == null || ReferenceEquals(a, b) || !b.IsAlive || b.Definition == null || a.Definition == null) return false;
            if (a.State == UnitState.Deploying)
            {
                // Deployment: held only by vehicles that started deploying before it (never by the parked formation).
                if (b.State != UnitState.Deploying || b.Serial >= a.Serial) return false;
            }
            else if (b.State != UnitState.Ready && b.State != UnitState.Deploying) return false; // field troops yield to deployment
            if (b.Definition.domain != a.Definition.domain) return false;
            if (b.HullSize.x <= 0f || b.HullSize.y <= 0f) return false;
            Vector3 d = b.transform.position - around;
            float r = Reach(a) + Reach(b) + ClearanceTo(a, b) + MaxSweepStep;
            return d.x * d.x + d.z * d.z < r * r;
        }

        private static float ClearanceTo(GroundUnit a, GroundUnit b) =>
            a.State == UnitState.Deploying ? DeploymentFollowGap(b) : Clearance;

        public static bool Allowed(GroundUnit a, Vector3 from, float fromYaw, Vector3 to, float toYaw, out GroundUnit blocker) =>
            Allowed(a, from, fromYaw, to, toYaw, Clearance, out blocker);

        private static bool Allowed(GroundUnit a, Vector3 from, float fromYaw, Vector3 to, float toYaw, float clearance, out GroundUnit blocker)
        {
            blocker = null;
            if (!Governed(a)) return true;
            List<GroundUnit> all = Candidates(a, to);
            for (int i = 0; i < all.Count; i++)
            {
                GroundUnit b = all[i];
                if (!Relevant(a, b, to)) continue;
                float after = GapAt(a, to, toYaw, b);
                if (after >= Mathf.Max(clearance, ClearanceTo(a, b))) continue;
                float before = GapAt(a, from, fromYaw, b);
                if (after >= before - 1e-5f) continue; // never closer than now: moving apart is always allowed
                blocker = b;
                return false;
            }

            return true;
        }
    }
}
