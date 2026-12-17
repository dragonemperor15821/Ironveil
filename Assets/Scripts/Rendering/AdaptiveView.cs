using UnityEngine;

/// <summary>
/// One camera pose, reduced to what classification needs. Works for both projections without knowing which game camera
/// controller is used: only the Camera component is read, never written.
///
/// Pixels per world unit:
///   orthographic  pixelHeight / (2 * orthographicSize)             (the distance does not matter)
///   perspective   pixelHeight / (2 * tan(fov / 2) * depth)         (depth = distance along the view direction)
/// Both are pixelHeight / 2 * projectionMatrix.m11, divided by the depth for a perspective camera.
/// </summary>
public struct AdaptiveView
{
    public Vector3 position, right, up, forward;
    public bool orthographic;
    public float pixelWidth, pixelHeight;
    public float nearClip;
    /// <summary>Pixels per world unit (orthographic), or pixels per world unit at depth 1 (perspective).</summary>
    public float pixelScale;
    public Matrix4x4 worldToCamera, projection;
    private Plane leftPlane, rightPlane, bottomPlane, topPlane, nearPlane, farPlane;

    public enum Overlap { Outside, Partial, Inside }

    /// <summary>Reads <paramref name="camera"/>. <paramref name="planes"/> is a caller-owned buffer of 6 (no allocation).</summary>
    public static AdaptiveView Capture(Camera camera, Plane[] planes)
    {
        Transform t = camera.transform;
        var v = new AdaptiveView
        {
            position = t.position,
            right = t.right,
            up = t.up,
            forward = t.forward,
            orthographic = camera.orthographic,
            pixelWidth = camera.pixelWidth,
            pixelHeight = camera.pixelHeight,
            nearClip = Mathf.Max(0.001f, camera.nearClipPlane),
            worldToCamera = camera.worldToCameraMatrix,
            projection = camera.projectionMatrix,
        };
        v.pixelScale = v.pixelHeight * 0.5f * Mathf.Abs(v.projection.m11);
        GeometryUtility.CalculateFrustumPlanes(v.projection * v.worldToCamera, planes);
        v.leftPlane = planes[0];
        v.rightPlane = planes[1];
        v.bottomPlane = planes[2];
        v.topPlane = planes[3];
        v.nearPlane = planes[4];
        v.farPlane = planes[5];
        return v;
    }

    /// <summary>True when both views would classify everything the same way.</summary>
    public bool SameAs(in AdaptiveView o) =>
        pixelHeight == o.pixelHeight && pixelWidth == o.pixelWidth && worldToCamera == o.worldToCamera && projection == o.projection;

    /// <summary>
    /// Height on screen, in pixels, of a sphere of <paramref name="diameter"/> around <paramref name="centre"/>. Independent
    /// of how the object or the camera is turned. A perspective camera inside the sphere sees it fill the screen.
    /// </summary>
    public float SizeInPixels(Vector3 centre, float diameter)
    {
        if (orthographic) return diameter * pixelScale;
        Vector3 d = centre - position;
        float size = diameter * pixelScale / Mathf.Max(Vector3.Dot(d, forward), nearClip);
        return d.sqrMagnitude <= diameter * diameter * 0.25f ? Mathf.Max(size, pixelHeight) : size;
    }

    /// <summary>Squared distance of a point from the screen centre, in pixels.</summary>
    public float SqrPixelsFromCentre(Vector3 point)
    {
        Vector3 d = point - position;
        float s = orthographic ? pixelScale : pixelScale / Mathf.Max(Vector3.Dot(d, forward), nearClip);
        float x = Vector3.Dot(d, right) * s, y = Vector3.Dot(d, up) * s;
        return x * x + y * y;
    }

    /// <summary>Sphere against the frustum. Never reports a sphere that touches the view as outside.</summary>
    public Overlap Test(Vector3 centre, float radius)
    {
        float d = Mathf.Min(leftPlane.GetDistanceToPoint(centre), rightPlane.GetDistanceToPoint(centre));
        if (d < -radius) return Overlap.Outside;
        d = Mathf.Min(d, Mathf.Min(bottomPlane.GetDistanceToPoint(centre), topPlane.GetDistanceToPoint(centre)));
        if (d < -radius) return Overlap.Outside;
        d = Mathf.Min(d, Mathf.Min(nearPlane.GetDistanceToPoint(centre), farPlane.GetDistanceToPoint(centre)));
        return d < -radius ? Overlap.Outside : d >= radius ? Overlap.Inside : Overlap.Partial;
    }

    /// <summary>
    /// Screen rectangle (pixels, origin bottom left) of a box given by its local bounds and matrix: the exact projected
    /// width and height of the rendering bounds. False when part of it is behind a perspective camera.
    /// </summary>
    public bool TryGetScreenRect(in Matrix4x4 localToWorld, Bounds local, out Rect rect)
    {
        rect = default;
        Matrix4x4 m = projection * worldToCamera * localToWorld;
        float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
        Vector3 c = local.center, e = local.extents;
        for (int i = 0; i < 8; i++)
        {
            Vector4 p = m * new Vector4(c.x + ((i & 1) == 0 ? -e.x : e.x), c.y + ((i & 2) == 0 ? -e.y : e.y), c.z + ((i & 4) == 0 ? -e.z : e.z), 1f);
            if (p.w <= 1e-5f) return false;
            float x = (p.x / p.w * 0.5f + 0.5f) * pixelWidth, y = (p.y / p.w * 0.5f + 0.5f) * pixelHeight;
            if (x < minX) minX = x;
            if (x > maxX) maxX = x;
            if (y < minY) minY = y;
            if (y > maxY) maxY = y;
        }

        rect = Rect.MinMaxRect(minX, minY, maxX, maxY);
        return true;
    }
}
