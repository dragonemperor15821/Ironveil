using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Row 2 Boxes 4-6: splits one imported Tripo mesh into separate part meshes (static structure, moving parts) without
/// touching the FBX.
///
///   1. Optional exact cuts: <see cref="ClipHorizontal"/> splits every triangle that crosses a horizontal plane (inside
///      a vertical cylinder) exactly on the plane, interpolating all vertex attributes, so a part boundary is a clean
///      planar loop instead of a jagged triangle edge.
///   2. Every triangle goes to exactly one part (partOf[triangle]); UVs, normals and tangents are copied unchanged.
///      Vertices are welded by position only to find connectivity (Tripo meshes split vertices at UV seams).
///   3. Where a part was cut away from a neighbouring part, each open edge loop is closed by a flat cap: the loop is
///      triangulated by ear clipping in its own plane (no fan spikes), the cap faces outward from the part, and each cap
///      vertex keeps the texture coordinate of the boundary vertex it sits on.
/// Editor only. Coordinates are the imported MESH space (Unity's conversion of the FBX: x mirrored, z up, -y = front).
/// </summary>
public static class InstallationMeshSplitter
{
    private const float WeldScale = 1e5f;

    /// <summary>Read-only copy of a mesh's data plus position welding and triangle adjacency.</summary>
    public sealed class SourceMesh
    {
        public string name;
        public Vector3[] vertices;
        public Vector3[] normals;
        public Vector4[] tangents;
        public Vector2[] uv;
        public int[] triangles;
        public int[] weld;

        private Dictionary<long, List<int>> edgeTriangles;
        private List<int>[] neighbours;

        public int TriangleCount => triangles.Length / 3;
        public bool HasNormals => normals != null && normals.Length == vertices.Length;
        public bool HasTangents => tangents != null && tangents.Length == vertices.Length;
        public bool HasUv => uv != null && uv.Length == vertices.Length;

        public static SourceMesh From(Mesh mesh) =>
            FromArrays(mesh.name, mesh.vertices, mesh.normals, mesh.tangents, mesh.uv, mesh.triangles);

        public static SourceMesh FromArrays(string name, Vector3[] v, Vector3[] n, Vector4[] t, Vector2[] uv, int[] tris)
        {
            var s = new SourceMesh { name = name, vertices = v, normals = n, tangents = t, uv = uv, triangles = tris };
            var ids = new Dictionary<(long, long, long), int>();
            s.weld = new int[v.Length];
            for (int i = 0; i < v.Length; i++)
            {
                Vector3 p = v[i];
                var key = ((long)Math.Round(p.x * WeldScale), (long)Math.Round(p.y * WeldScale), (long)Math.Round(p.z * WeldScale));
                if (!ids.TryGetValue(key, out int id)) { id = ids.Count; ids.Add(key, id); }
                s.weld[i] = id;
            }

            return s;
        }

        public Vector3 Centroid(int tri) =>
            (vertices[triangles[3 * tri]] + vertices[triangles[3 * tri + 1]] + vertices[triangles[3 * tri + 2]]) / 3f;

        public static long EdgeKey(int a, int b) => a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;

        /// <summary>Triangles using each welded edge.</summary>
        public Dictionary<long, List<int>> EdgeTriangles
        {
            get
            {
                if (edgeTriangles != null) return edgeTriangles;
                edgeTriangles = new Dictionary<long, List<int>>();
                for (int t = 0; t < TriangleCount; t++)
                {
                    for (int e = 0; e < 3; e++)
                    {
                        int a = weld[triangles[3 * t + e]], b = weld[triangles[3 * t + (e + 1) % 3]];
                        if (a == b) continue;
                        long k = EdgeKey(a, b);
                        if (!edgeTriangles.TryGetValue(k, out List<int> list)) edgeTriangles.Add(k, list = new List<int>(2));
                        list.Add(t);
                    }
                }

                return edgeTriangles;
            }
        }

        /// <summary>Triangles sharing a welded edge with each triangle.</summary>
        public List<int>[] Neighbours
        {
            get
            {
                if (neighbours != null) return neighbours;
                neighbours = new List<int>[TriangleCount];
                for (int t = 0; t < TriangleCount; t++) neighbours[t] = new List<int>(3);
                foreach (List<int> list in EdgeTriangles.Values)
                    for (int i = 0; i < list.Count; i++)
                        for (int j = 0; j < list.Count; j++)
                            if (i != j && !neighbours[list[i]].Contains(list[j])) neighbours[list[i]].Add(list[j]);
                return neighbours;
            }
        }
    }

    // ------------------------------------------------------------------ exact horizontal cut

    /// <summary>
    /// Returns a copy of <paramref name="s"/> in which every triangle that crosses the plane z = <paramref name="z0"/> and
    /// whose centroid lies within <paramref name="radius"/> (horizontally) of <paramref name="centre"/> is split exactly on
    /// the plane. A vertex exactly on the plane counts as above it. Intersection points are computed from the edge's
    /// endpoints in a fixed (position) order, so neighbouring triangles get bit-identical points and stay welded.
    /// </summary>
    public static SourceMesh ClipHorizontal(SourceMesh s, float z0, Vector2 centre, float radius, out int splitTriangles) =>
        ClipAxis(s, 2, z0, c => new Vector2(c.x - centre.x, c.y - centre.y).magnitude <= radius, out splitTriangles);

    /// <summary>
    /// Exact cut by the axis-aligned plane (coordinate <paramref name="axis"/> = <paramref name="value"/>; 0 x, 1 y, 2 z) of
    /// every crossing triangle whose centroid passes <paramref name="region"/>. Same guarantees as <see cref="ClipHorizontal"/>.
    /// </summary>
    public static SourceMesh ClipAxis(SourceMesh s, int axis, float value, Func<Vector3, bool> region, out int splitTriangles)
    {
        float z0 = value;
        var v = new List<Vector3>(s.vertices);
        var n = s.HasNormals ? new List<Vector3>(s.normals) : null;
        var tg = s.HasTangents ? new List<Vector4>(s.tangents) : null;
        var uv = s.HasUv ? new List<Vector2>(s.uv) : null;
        var tris = new List<int>(s.triangles.Length + 64);
        splitTriangles = 0;
        var cache = new Dictionary<(int, int), int>();

        int Cut(int i, int j)
        {
            // Canonical endpoint order by position, so the same geometric edge always gives the same point.
            Vector3 pi = s.vertices[i], pj = s.vertices[j];
            bool swap = pi.x > pj.x || (pi.x == pj.x && (pi.y > pj.y || (pi.y == pj.y && pi.z > pj.z)));
            int a = swap ? j : i, b = swap ? i : j;
            if (cache.TryGetValue((a, b), out int idx)) return idx;
            Vector3 pa = s.vertices[a], pb = s.vertices[b];
            float t = (z0 - pa[axis]) / (pb[axis] - pa[axis]);
            Vector3 p = pa + (pb - pa) * t;
            p[axis] = z0;
            idx = v.Count;
            v.Add(p);
            if (n != null) n.Add(Vector3.Normalize(Vector3.Lerp(s.normals[a], s.normals[b], t)));
            if (tg != null) tg.Add(Vector4.Lerp(s.tangents[a], s.tangents[b], t));
            if (uv != null) uv.Add(Vector2.Lerp(s.uv[a], s.uv[b], t));
            cache.Add((a, b), idx);
            return idx;
        }

        void Emit(int a, int b, int c)
        {
            if (Vector3.Cross(v[b] - v[a], v[c] - v[a]).sqrMagnitude < 1e-16f) return; // degenerate sliver
            tris.Add(a); tris.Add(b); tris.Add(c);
        }

        for (int t = 0; t < s.TriangleCount; t++)
        {
            int i0 = s.triangles[3 * t], i1 = s.triangles[3 * t + 1], i2 = s.triangles[3 * t + 2];
            Vector3 c = s.Centroid(t);
            bool a0 = s.vertices[i0][axis] >= z0, a1 = s.vertices[i1][axis] >= z0, a2 = s.vertices[i2][axis] >= z0;
            bool inside = region(c);
            if (!inside || (a0 == a1 && a1 == a2))
            {
                tris.Add(i0); tris.Add(i1); tris.Add(i2);
                continue;
            }

            splitTriangles++;
            // Rotate so that vertex 'lone' is the one alone on its side; keep the winding.
            int lone, p, q;
            if (a0 != a1 && a0 != a2) { lone = i0; p = i1; q = i2; }
            else if (a1 != a0 && a1 != a2) { lone = i1; p = i2; q = i0; }
            else { lone = i2; p = i0; q = i1; }
            int mp = Cut(lone, p), mq = Cut(lone, q);
            Emit(lone, mp, mq);
            Emit(mp, p, q);
            Emit(mp, q, mq);
        }

        return SourceMesh.FromArrays(s.name, v.ToArray(), n?.ToArray(), tg?.ToArray(), uv?.ToArray(), tris.ToArray());
    }

    // ------------------------------------------------------------------ connectivity

    /// <summary>Connected components over welded edges; triangles failing <paramref name="filter"/> get -1.</summary>
    public static int[] Components(SourceMesh s, out int count, Func<int, bool> filter = null)
    {
        int[] comp = new int[s.TriangleCount];
        for (int i = 0; i < comp.Length; i++) comp[i] = -1;
        count = 0;
        var stack = new Stack<int>();
        for (int t = 0; t < comp.Length; t++)
        {
            if (comp[t] != -1 || (filter != null && !filter(t))) continue;
            comp[t] = count;
            stack.Push(t);
            while (stack.Count > 0)
            {
                int c = stack.Pop();
                foreach (int nb in s.Neighbours[c])
                {
                    if (comp[nb] != -1 || (filter != null && !filter(nb))) continue;
                    comp[nb] = count;
                    stack.Push(nb);
                }
            }

            count++;
        }

        return comp;
    }

    /// <summary>Flood fill from <paramref name="seeds"/> over welded edges, staying inside <paramref name="allowed"/>.</summary>
    public static HashSet<int> Grow(SourceMesh s, IEnumerable<int> seeds, Func<int, bool> allowed)
    {
        var set = new HashSet<int>();
        var stack = new Stack<int>();
        foreach (int t in seeds)
            if (allowed(t) && set.Add(t)) stack.Push(t);
        while (stack.Count > 0)
        {
            int c = stack.Pop();
            foreach (int nb in s.Neighbours[c])
                if (!set.Contains(nb) && allowed(nb)) { set.Add(nb); stack.Push(nb); }
        }

        return set;
    }

    // ------------------------------------------------------------------ part meshes

    public struct PartResult
    {
        public Mesh mesh;
        public int sourceTriangles;
        public int duplicatedTriangles;
        public int capTriangles;
        public int cutLoops;
        public int planarLoops;
        public int fanFallbackLoops;
        public int bentLoopsSplit;
        public int openChains;
        public float worstLoopNonPlanarity;
        public string loopNotes;
    }

    /// <summary>
    /// Builds the mesh of one part: its source triangles with all vertex attributes, positions minus
    /// <paramref name="pivot"/>, plus (when <paramref name="cap"/>) a flat cap over every loop of edges shared with another
    /// part. <paramref name="duplicates"/> (optional) are extra source triangles copied into this part as well (they stay in
    /// their own part too), offset by <paramref name="duplicateOffset"/>. The returned mesh is new and unsaved.
    /// </summary>
    public static PartResult BuildPart(SourceMesh s, int[] partOf, int part, Vector3 pivot, string meshName, bool cap,
        ICollection<int> duplicates = null, Vector3 duplicateOffset = default)
    {
        var result = new PartResult();
        var map = new Dictionary<int, int>();
        var v = new List<Vector3>();
        var n = new List<Vector3>();
        var tg = new List<Vector4>();
        var uv = new List<Vector2>();
        var tris = new List<int>();
        bool hasN = s.HasNormals, hasT = s.HasTangents, hasUv = s.HasUv;

        int AddVertex(int src, Vector3 offset)
        {
            int dst = v.Count;
            v.Add(s.vertices[src] + offset - pivot);
            if (hasN) n.Add(s.normals[src]);
            if (hasT) tg.Add(s.tangents[src]);
            if (hasUv) uv.Add(s.uv[src]);
            return dst;
        }

        int Map(int src)
        {
            if (map.TryGetValue(src, out int dst)) return dst;
            dst = AddVertex(src, Vector3.zero);
            map.Add(src, dst);
            return dst;
        }

        var cutEdges = new List<(int fromWeld, int toWeld, int fromVertex, int toVertex)>();
        for (int t = 0; t < s.TriangleCount; t++)
        {
            if (partOf[t] != part) continue;
            result.sourceTriangles++;
            for (int k = 0; k < 3; k++) tris.Add(Map(s.triangles[3 * t + k]));
            if (!cap) continue;
            for (int e = 0; e < 3; e++)
            {
                int va = s.triangles[3 * t + e], vb = s.triangles[3 * t + (e + 1) % 3];
                int a = s.weld[va], b = s.weld[vb];
                if (a == b) continue;
                bool samePartElsewhere = false, otherPart = false;
                foreach (int u in s.EdgeTriangles[SourceMesh.EdgeKey(a, b)])
                {
                    if (u == t) continue;
                    if (partOf[u] == part) samePartElsewhere = true; else otherPart = true;
                }

                if (otherPart && !samePartElsewhere) cutEdges.Add((a, b, va, vb));
            }
        }

        if (duplicates != null)
        {
            var dmap = new Dictionary<int, int>();
            foreach (int t in duplicates)
            {
                result.duplicatedTriangles++;
                for (int k = 0; k < 3; k++)
                {
                    int src = s.triangles[3 * t + k];
                    if (!dmap.TryGetValue(src, out int dst)) dmap.Add(src, dst = AddVertex(src, duplicateOffset));
                    tris.Add(dst);
                }
            }
        }

        if (cap && cutEdges.Count > 0) AddCaps(s, cutEdges, pivot, v, n, tg, uv, tris, hasN, hasT, hasUv, ref result);

        var mesh = new Mesh { name = meshName };
        if (v.Count > 65000) mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
        mesh.SetVertices(v);
        if (hasN) mesh.SetNormals(n);
        if (hasT) mesh.SetTangents(tg);
        if (hasUv) mesh.SetUVs(0, uv);
        mesh.SetTriangles(tris, 0, true);
        mesh.RecalculateBounds();
        result.mesh = mesh;
        return result;
    }

    private static void AddCaps(SourceMesh s, List<(int fromWeld, int toWeld, int fromVertex, int toVertex)> cutEdges, Vector3 pivot,
        List<Vector3> v, List<Vector3> n, List<Vector4> tg, List<Vector2> uv, List<int> tris, bool hasN, bool hasT, bool hasUv,
        ref PartResult result)
    {
        var outgoing = new Dictionary<int, List<int>>();
        for (int i = 0; i < cutEdges.Count; i++)
        {
            if (!outgoing.TryGetValue(cutEdges[i].fromWeld, out List<int> l)) outgoing.Add(cutEdges[i].fromWeld, l = new List<int>());
            l.Add(i);
        }

        var used = new bool[cutEdges.Count];
        for (int start = 0; start < cutEdges.Count; start++)
        {
            if (used[start]) continue;
            var loop = new List<int>();
            int cur = start;
            bool closed = false;
            while (true)
            {
                used[cur] = true;
                loop.Add(cur);
                if (cutEdges[cur].toWeld == cutEdges[start].fromWeld) { closed = true; break; }
                int next = -1;
                if (outgoing.TryGetValue(cutEdges[cur].toWeld, out List<int> cands))
                    foreach (int c in cands) if (!used[c]) { next = c; break; }
                if (next < 0) break;
                cur = next;
            }

            if (!closed || loop.Count < 3) { result.openChains++; continue; }
            result.cutLoops++;

            // Cap polygon = the loop REVERSED (the cap supplies the missing neighbours b -> a), as source vertex indices.
            var poly = new List<int>(loop.Count);
            for (int i = loop.Count - 1; i >= 0; i--) poly.Add(cutEdges[loop[i]].toVertex);

            Vector3 centre = Vector3.zero;
            foreach (int pv in poly) centre += s.vertices[pv];
            centre /= poly.Count;
            Vector3 normal = Vector3.zero; // Newell normal of the cap polygon
            for (int i = 0; i < poly.Count; i++)
            {
                Vector3 a = s.vertices[poly[i]], b = s.vertices[poly[(i + 1) % poly.Count]];
                normal += new Vector3((a.y - b.y) * (a.z + b.z), (a.z - b.z) * (a.x + b.x), (a.x - b.x) * (a.y + b.y));
            }

            normal = normal.sqrMagnitude > 1e-20f ? normal.normalized : Vector3.up;
            float nonPlanar = 0f;
            foreach (int pv in poly) nonPlanar = Mathf.Max(nonPlanar, Mathf.Abs(Vector3.Dot(s.vertices[pv] - centre, normal)));
            result.worstLoopNonPlanarity = Mathf.Max(result.worstLoopNonPlanarity, nonPlanar);
            if (nonPlanar > 0.005f)
            {
                Vector3 mn = Vector3.positiveInfinity, mx = Vector3.negativeInfinity;
                foreach (int pv in poly) { mn = Vector3.Min(mn, s.vertices[pv]); mx = Vector3.Max(mx, s.vertices[pv]); }
                result.loopNotes += $" [non-planar loop {nonPlanar:F3}: {poly.Count} verts, box ({mn.x:F3},{mn.y:F3},{mn.z:F3})-({mx.x:F3},{mx.y:F3},{mx.z:F3}), normal ({normal.x:F2},{normal.y:F2},{normal.z:F2})]";
            }

            if (nonPlanar > 0.002f && TrySplitBentLoop(s, poly, out List<int> polyA, out List<int> polyB))
            {
                // A loop bent over two exact cut planes (e.g. a horizontal and a vertical cut meeting at a corner): cap each
                // planar half separately; both halves close along the planes' intersection line.
                result.bentLoopsSplit++;
                CapPolygon(s, polyA, pivot, v, n, tg, uv, tris, hasN, hasT, hasUv, ref result);
                CapPolygon(s, polyB, pivot, v, n, tg, uv, tris, hasN, hasT, hasUv, ref result);
                continue;
            }

            CapPolygon(s, poly, pivot, v, n, tg, uv, tris, hasN, hasT, hasUv, ref result);
        }
    }

    /// <summary>
    /// Splits a loop whose vertices lie on exactly two planes (one horizontal at the loop's lowest z) into the two planar
    /// halves, joined along the intersection line. Fails when the loop is not of that form.
    /// </summary>
    private static bool TrySplitBentLoop(SourceMesh s, List<int> poly, out List<int> a, out List<int> b)
    {
        a = b = null;
        float minZ = float.MaxValue;
        foreach (int pv in poly) minZ = Mathf.Min(minZ, s.vertices[pv].z);
        int nv = poly.Count;
        var onA = new bool[nv];
        for (int i = 0; i < nv; i++) onA[i] = Mathf.Abs(s.vertices[poly[i]].z - minZ) < 1e-5f;
        int transitions = 0, startB = -1;
        for (int i = 0; i < nv; i++)
            if (onA[i] != onA[(i + 1) % nv]) { transitions++; if (onA[i]) startB = (i + 1) % nv; }
        if (transitions != 2 || startB < 0) return false;
        // Rotate so the loop starts with the B run; the A run follows.
        var B = new List<int>(); var A = new List<int>();
        int k = startB;
        while (!onA[k]) { B.Add(poly[k]); k = (k + 1) % nv; }
        while (onA[k]) { A.Add(poly[k]); k = (k + 1) % nv; }
        if (A.Count < 2 || B.Count < 1) return false;
        // Corner vertices = the A run's ends (on the horizontal plane AND the bent plane).
        var polyB = new List<int> { A[A.Count - 1] };
        polyB.AddRange(B);
        polyB.Add(A[0]);
        if (A.Count < 3 || polyB.Count < 3) return false;
        if (NonPlanarity(s, polyB) > 0.002f || NonPlanarity(s, A) > 0.002f) return false;
        a = A; b = polyB;
        return true;
    }

    private static float NonPlanarity(SourceMesh s, List<int> poly)
    {
        Vector3 c = Vector3.zero;
        foreach (int pv in poly) c += s.vertices[pv];
        c /= poly.Count;
        Vector3 nrm = Newell(s, poly);
        float m = 0f;
        foreach (int pv in poly) m = Mathf.Max(m, Mathf.Abs(Vector3.Dot(s.vertices[pv] - c, nrm)));
        return m;
    }

    private static Vector3 Newell(SourceMesh s, List<int> poly)
    {
        Vector3 normal = Vector3.zero;
        for (int i = 0; i < poly.Count; i++)
        {
            Vector3 a = s.vertices[poly[i]], b = s.vertices[poly[(i + 1) % poly.Count]];
            normal += new Vector3((a.y - b.y) * (a.z + b.z), (a.z - b.z) * (a.x + b.x), (a.x - b.x) * (a.y + b.y));
        }

        return normal.sqrMagnitude > 1e-20f ? normal.normalized : Vector3.up;
    }

    /// <summary>Flat cap over one polygon (source vertex indices, cap winding): ear clipping in its own plane.</summary>
    private static void CapPolygon(SourceMesh s, List<int> poly, Vector3 pivot, List<Vector3> v, List<Vector3> n, List<Vector4> tg,
        List<Vector2> uv, List<int> tris, bool hasN, bool hasT, bool hasUv, ref PartResult result)
    {
        Vector3 centre = Vector3.zero;
        foreach (int pv in poly) centre += s.vertices[pv];
        centre /= poly.Count;
        Vector3 normal = Newell(s, poly);
        {
            // 2D frame of the cap plane.
            Vector3 ax = Vector3.Cross(normal, Mathf.Abs(normal.z) < 0.9f ? Vector3.forward : Vector3.right).normalized;
            Vector3 ay = Vector3.Cross(normal, ax);
            var pts2 = new List<Vector2>(poly.Count);
            foreach (int pv in poly) { Vector3 d = s.vertices[pv] - centre; pts2.Add(new Vector2(Vector3.Dot(d, ax), Vector3.Dot(d, ay))); }

            int baseIndex = v.Count;
            foreach (int pv in poly)
            {
                v.Add(s.vertices[pv] - pivot);
                if (hasN) n.Add(normal);
                if (hasT) tg.Add(new Vector4(ax.x, ax.y, ax.z, 1f));
                if (hasUv) uv.Add(s.uv[pv]);
            }

            List<int> ears = EarClip(pts2);
            if (ears == null)
            {
                // Self-intersecting projection: fall back to a fan around the centre.
                result.fanFallbackLoops++;
                int c0 = v.Count;
                v.Add(centre - pivot);
                if (hasN) n.Add(normal);
                if (hasT) tg.Add(new Vector4(ax.x, ax.y, ax.z, 1f));
                if (hasUv) uv.Add(s.uv[poly[0]]);
                for (int i = 0; i < poly.Count; i++) AddOriented(tris, v, baseIndex + i, baseIndex + (i + 1) % poly.Count, c0, normal, ref result);
            }
            else
            {
                result.planarLoops++;
                for (int i = 0; i < ears.Count; i += 3)
                    AddOriented(tris, v, baseIndex + ears[i], baseIndex + ears[i + 1], baseIndex + ears[i + 2], normal, ref result);
            }
        }
    }

    private static void AddOriented(List<int> tris, List<Vector3> v, int a, int b, int c, Vector3 normal, ref PartResult result)
    {
        Vector3 cr = Vector3.Cross(v[b] - v[a], v[c] - v[a]);
        if (cr.sqrMagnitude < 1e-18f) return;
        if (Vector3.Dot(cr, normal) < 0f) { int t = b; b = c; c = t; }
        tris.Add(a); tris.Add(b); tris.Add(c);
        result.capTriangles++;
    }

    /// <summary>Ear clipping of a simple polygon (either winding). Returns index triples, or null if the polygon is not simple.</summary>
    public static List<int> EarClip(IList<Vector2> p)
    {
        int count = p.Count;
        var idx = new List<int>(count);
        for (int i = 0; i < count; i++) idx.Add(i);
        float area = 0f;
        for (int i = 0; i < count; i++) { Vector2 a = p[i], b = p[(i + 1) % count]; area += a.x * b.y - b.x * a.y; }
        float sign = area >= 0f ? 1f : -1f;
        var result = new List<int>((count - 2) * 3);
        int guard = 0;
        while (idx.Count > 3)
        {
            bool clipped = false;
            for (int i = 0; i < idx.Count; i++)
            {
                int ia = idx[(i + idx.Count - 1) % idx.Count], ib = idx[i], ic = idx[(i + 1) % idx.Count];
                Vector2 a = p[ia], b = p[ib], c = p[ic];
                float cross = (b.x - a.x) * (c.y - a.y) - (b.y - a.y) * (c.x - a.x);
                if (cross * sign <= 1e-12f) continue; // reflex or degenerate
                bool contains = false;
                foreach (int j in idx)
                {
                    if (j == ia || j == ib || j == ic) continue;
                    if (InTriangle(p[j], a, b, c)) { contains = true; break; }
                }

                if (contains) continue;
                result.Add(ia); result.Add(ib); result.Add(ic);
                idx.RemoveAt(i);
                clipped = true;
                break;
            }

            if (!clipped)
            {
                // Remove a degenerate (collinear) vertex if any, else give up.
                bool removed = false;
                for (int i = 0; i < idx.Count; i++)
                {
                    Vector2 a = p[idx[(i + idx.Count - 1) % idx.Count]], b = p[idx[i]], c = p[idx[(i + 1) % idx.Count]];
                    if (Mathf.Abs((b.x - a.x) * (c.y - a.y) - (b.y - a.y) * (c.x - a.x)) <= 1e-12f) { idx.RemoveAt(i); removed = true; break; }
                }

                if (!removed) return null;
            }

            if (++guard > 100000) return null;
        }

        result.Add(idx[0]); result.Add(idx[1]); result.Add(idx[2]);
        return result;
    }

    private static bool InTriangle(Vector2 pt, Vector2 a, Vector2 b, Vector2 c)
    {
        float d1 = (pt.x - b.x) * (a.y - b.y) - (a.x - b.x) * (pt.y - b.y);
        float d2 = (pt.x - c.x) * (b.y - c.y) - (b.x - c.x) * (pt.y - c.y);
        float d3 = (pt.x - a.x) * (c.y - a.y) - (c.x - a.x) * (pt.y - a.y);
        bool neg = d1 < 0 || d2 < 0 || d3 < 0, pos = d1 > 0 || d2 > 0 || d3 > 0;
        return !(neg && pos);
    }
}
