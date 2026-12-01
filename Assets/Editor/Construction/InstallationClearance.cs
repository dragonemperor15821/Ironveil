using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Row 2 Boxes 4-6: clearance of a part that turns about a VERTICAL axis (mesh space: z up) against static geometry.
/// Both surfaces are sampled densely (every triangle subdivided until its sample spacing is at most
/// <c>spacing</c>); for every moving/static point pair the closest approach over the whole angle range is solved
/// exactly (a point on a circle against a fixed point), so a full 360 degree spin or a +-45 degree scan is covered
/// completely rather than in angle steps. The only approximation is the surface sampling: the true gap can be smaller
/// than the reported one by at most about one sample spacing. Editor only.
/// </summary>
public static class InstallationClearance
{
    /// <summary>Points on every triangle of <paramref name="mesh"/> (transformed by <paramref name="matrix"/>), spacing at most <paramref name="spacing"/>.</summary>
    public static List<Vector3> Sample(Mesh mesh, Matrix4x4 matrix, float spacing, Func<Vector3, bool> keep = null)
    {
        Vector3[] v = mesh.vertices;
        int[] t = mesh.triangles;
        var pts = new List<Vector3>();
        for (int i = 0; i < t.Length; i += 3)
        {
            Vector3 a = matrix.MultiplyPoint3x4(v[t[i]]), b = matrix.MultiplyPoint3x4(v[t[i + 1]]), c = matrix.MultiplyPoint3x4(v[t[i + 2]]);
            float longest = Mathf.Max((b - a).magnitude, (c - a).magnitude, (c - b).magnitude);
            int n = Mathf.Max(1, Mathf.CeilToInt(longest / spacing));
            for (int p = 0; p <= n; p++)
            {
                for (int q = 0; q <= n - p; q++)
                {
                    Vector3 x = a + (b - a) * (p / (float)n) + (c - a) * (q / (float)n);
                    if (keep == null || keep(x)) pts.Add(x);
                }
            }
        }

        return pts;
    }

    public struct Result
    {
        public float distance;
        public Vector3 movingPoint;
        public Vector3 staticPoint;
        public float angleAtClosest;
        public int movingSamples;
        public int staticSamples;
        public bool hasStatic;
    }

    /// <summary>
    /// Smallest distance between <paramref name="moving"/> (turned about the vertical axis through
    /// <paramref name="axis"/>, any angle in [<paramref name="minAngle"/>, <paramref name="maxAngle"/>] degrees; a span of
    /// 360 or more is a full spin) and <paramref name="statics"/>. All points in the same mesh-space frame (z up).
    /// </summary>
    public static Result SweptMinDistance(List<Vector3> moving, List<Vector3> statics, Vector2 axis, float minAngle, float maxAngle)
    {
        var result = new Result { distance = float.PositiveInfinity, movingSamples = moving.Count, staticSamples = statics.Count, hasStatic = statics.Count > 0 };
        if (moving.Count == 0 || statics.Count == 0) return result;
        bool full = maxAngle - minAngle >= 360f - 1e-4f;

        // Static points in polar form, sorted by height for a height-window search.
        int ns = statics.Count;
        var order = new int[ns];
        for (int i = 0; i < ns; i++) order[i] = i;
        Array.Sort(order, (x, y) => statics[x].z.CompareTo(statics[y].z));
        var sz = new float[ns]; var sr = new float[ns]; var sa = new float[ns];
        for (int k = 0; k < ns; k++)
        {
            Vector3 p = statics[order[k]];
            float dx = p.x - axis.x, dy = p.y - axis.y;
            sz[k] = p.z; sr[k] = Mathf.Sqrt(dx * dx + dy * dy); sa[k] = Mathf.Atan2(dy, dx) * Mathf.Rad2Deg;
        }

        float best = float.PositiveInfinity;
        foreach (Vector3 m in moving)
        {
            float mx = m.x - axis.x, my = m.y - axis.y;
            float mr = Mathf.Sqrt(mx * mx + my * my), ma = Mathf.Atan2(my, mx) * Mathf.Rad2Deg;
            float window = float.IsInfinity(best) ? float.MaxValue : best;
            int lo = LowerBound(sz, m.z - window);
            for (int k = lo; k < ns && sz[k] <= m.z + window; k++)
            {
                float dz = sz[k] - m.z;
                float dr = Mathf.Abs(sr[k] - mr);
                if (dr * dr + dz * dz >= best * best) continue; // even perfect alignment cannot beat the best
                float delta;
                if (full) delta = 0f;
                else
                {
                    float d = Mathf.DeltaAngle(ma, sa[k]); // the rotation that would align them
                    delta = d >= minAngle && d <= maxAngle ? 0f : Mathf.Min(Mathf.Abs(Mathf.DeltaAngle(d, minAngle)), Mathf.Abs(Mathf.DeltaAngle(d, maxAngle)));
                }

                float d2 = mr * mr + sr[k] * sr[k] - 2f * mr * sr[k] * Mathf.Cos(delta * Mathf.Deg2Rad) + dz * dz;
                float dist = Mathf.Sqrt(Mathf.Max(0f, d2));
                if (dist < best)
                {
                    best = dist;
                    result.movingPoint = m;
                    result.staticPoint = statics[order[k]];
                    float align = Mathf.DeltaAngle(ma, sa[k]);
                    result.angleAtClosest = full ? align : Mathf.Clamp(align, minAngle, maxAngle);
                    window = best;
                }
            }
        }

        result.distance = best;
        return result;
    }

    private static int LowerBound(float[] sorted, float value)
    {
        int lo = 0, hi = sorted.Length;
        while (lo < hi)
        {
            int mid = (lo + hi) >> 1;
            if (sorted[mid] < value) lo = mid + 1; else hi = mid;
        }

        return lo;
    }

    /// <summary>Highest surface height (z) of <paramref name="mesh"/> above (x, y), or null (vertical ray test, mesh space).</summary>
    public static float? HeightAt(Mesh mesh, Matrix4x4 matrix, Vector2 xy)
    {
        Vector3[] v = mesh.vertices;
        int[] t = mesh.triangles;
        float? best = null;
        for (int i = 0; i < t.Length; i += 3)
        {
            Vector3 a = matrix.MultiplyPoint3x4(v[t[i]]), b = matrix.MultiplyPoint3x4(v[t[i + 1]]), c = matrix.MultiplyPoint3x4(v[t[i + 2]]);
            float d = (b.y - c.y) * (a.x - c.x) + (c.x - b.x) * (a.y - c.y);
            if (Mathf.Abs(d) < 1e-12f) continue;
            float w1 = ((b.y - c.y) * (xy.x - c.x) + (c.x - b.x) * (xy.y - c.y)) / d;
            float w2 = ((c.y - a.y) * (xy.x - c.x) + (a.x - c.x) * (xy.y - c.y)) / d;
            float w3 = 1f - w1 - w2;
            if (w1 < -1e-6f || w2 < -1e-6f || w3 < -1e-6f) continue;
            float z = w1 * a.z + w2 * b.z + w3 * c.z;
            if (best == null || z > best.Value) best = z;
        }

        return best;
    }

    /// <summary>Least-squares circle centre (Kasa fit) of points projected on the horizontal plane.</summary>
    public static Vector2 CircleCentre(IList<Vector3> pts, out float radius)
    {
        double sx = 0, sy = 0, sxx = 0, syy = 0, sxy = 0, sxz = 0, syz = 0, sz = 0;
        int n = pts.Count;
        foreach (Vector3 p in pts)
        {
            double x = p.x, y = p.y, z = x * x + y * y;
            sx += x; sy += y; sxx += x * x; syy += y * y; sxy += x * y; sxz += x * z; syz += y * z; sz += z;
        }

        // Solve [sxx sxy sx; sxy syy sy; sx sy n] [D E F]^T = -[sxz syz sz]^T.
        double[,] A = { { sxx, sxy, sx }, { sxy, syy, sy }, { sx, sy, n } };
        double[] B = { -sxz, -syz, -sz };
        double[] s = Solve3(A, B);
        double cx = -s[0] / 2, cy = -s[1] / 2;
        radius = (float)Math.Sqrt(Math.Max(0, cx * cx + cy * cy - s[2]));
        return new Vector2((float)cx, (float)cy);
    }

    private static double[] Solve3(double[,] a, double[] b)
    {
        double det(double[,] m) =>
            m[0, 0] * (m[1, 1] * m[2, 2] - m[1, 2] * m[2, 1]) - m[0, 1] * (m[1, 0] * m[2, 2] - m[1, 2] * m[2, 0]) + m[0, 2] * (m[1, 0] * m[2, 1] - m[1, 1] * m[2, 0]);
        double d = det(a);
        var r = new double[3];
        for (int c = 0; c < 3; c++)
        {
            var m = (double[,])a.Clone();
            for (int row = 0; row < 3; row++) m[row, c] = b[row];
            r[c] = det(m) / d;
        }

        return r;
    }
}
