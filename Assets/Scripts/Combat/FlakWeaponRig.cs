using UnityEngine;

/// <summary>
/// Combat Visuals (Flak mesh preparation, 2026-12-09): the moving parts of a Flak model, built by
/// FlakModelBuilder from the single fused Tripo mesh of each Flak level:
///
///   Flak root (prefab root, the FBX node, import rotation X 270: local space = the imported mesh space, z up)
///     Flak Foundation          fixed (plinth and turret ring seat)
///     Turret Yaw               pivot on the turret's vertical axis (local z) at the ring cut
///       Flak Turret            rotates with the pivot
///       Gun Elevation          pivot on the barrels' horizontal trunnion axis at the turret front
///         Flak Guns            barrel group, elevates with the pivot
///         Muzzle 1..n          one firing point per barrel tip, local +Z along the barrel
///
/// At rest (both pivots at identity) the model looks exactly like the original mesh. Only the turret and the barrel
/// group move: the foundation and the Flak root are never rotated. The rig holds no weapon statistics: FlakFireControl
/// aims it (AimAt, at the approved FlakWeaponSpec turn rates and tolerance) and fires from its muzzles in turn.
/// </summary>
[DisallowMultipleComponent]
public sealed class FlakWeaponRig : MonoBehaviour
{
    /// <summary>Turret traverse speed (approved initial gameplay value 2026-12-11, FlakWeaponSpec).</summary>
    public const float TraverseDegreesPerSecond = FlakWeaponSpec.TraverseDegreesPerSecond;
    /// <summary>Barrel elevation speed (approved initial gameplay value 2026-12-11, FlakWeaponSpec).</summary>
    public const float ElevationDegreesPerSecond = FlakWeaponSpec.ElevationDegreesPerSecond;

    [SerializeField] private Transform turretYaw;
    [SerializeField] private Transform gunElevation;
    [SerializeField] private Transform[] muzzles = new Transform[0];
    [Tooltip("Barrel direction at rest, in the Flak root's local (mesh) space; horizontal.")]
    [SerializeField] private Vector3 restBarrelDirection = Vector3.right;
    [SerializeField] private float minElevation = -5f;
    [SerializeField] private float maxElevation = 60f;

    private float yaw;
    private float elevation;
    private float shownYaw, shownElevation;
    private bool showing;
    private int nextMuzzle;

    public Transform TurretYaw => turretYaw;
    public Transform GunElevation => gunElevation;
    public int MuzzleCount => muzzles != null ? muzzles.Length : 0;
    public Transform Muzzle(int i) => muzzles[i];
    public Vector3 RestBarrelDirection => restBarrelDirection;
    public float MinElevation => minElevation;
    public float MaxElevation => maxElevation;
    /// <summary>Current turret yaw from rest, degrees (positive = counter-clockwise seen from above in mesh space).</summary>
    public float Yaw => yaw;
    /// <summary>Current barrel elevation, degrees (positive = up).</summary>
    public float Elevation => elevation;

#if UNITY_EDITOR
    /// <summary>Editor (FlakModelBuilder): binds the generated parts.</summary>
    public void EditorInitialize(Transform yawPivot, Transform elevationPivot, Transform[] muzzlePoints, Vector3 restDirection,
        float minElev, float maxElev)
    {
        turretYaw = yawPivot;
        gunElevation = elevationPivot;
        muzzles = muzzlePoints;
        restBarrelDirection = new Vector3(restDirection.x, restDirection.y, 0f).normalized;
        minElevation = minElev;
        maxElevation = maxElev;
    }
#endif

    /// <summary>The next muzzle in turn (alternating barrels) and its firing direction (world).</summary>
    public Transform NextMuzzle(out Vector3 direction)
    {
        direction = Vector3.forward;
        if (MuzzleCount == 0) return null;
        Transform m = muzzles[nextMuzzle % muzzles.Length];
        nextMuzzle = (nextMuzzle + 1) % muzzles.Length;
        direction = m.forward;
        return m;
    }

    /// <summary>Yaw and elevation (degrees) that point the barrels at <paramref name="worldTarget"/>.</summary>
    public void SolveAim(Vector3 worldTarget, out float targetYaw, out float targetElevation)
    {
        // Yaw: in the root (mesh) frame, around local z through the turret pivot.
        Vector3 local = transform.InverseTransformPoint(worldTarget) - (turretYaw != null ? turretYaw.localPosition : Vector3.zero);
        Vector2 rest = new Vector2(restBarrelDirection.x, restBarrelDirection.y);
        Vector2 flat = new Vector2(local.x, local.y);
        targetYaw = flat.sqrMagnitude > 1e-10f ? Vector2.SignedAngle(rest, flat) : yaw;

        // Elevation: from the trunnion, horizontal distance vs height (mesh units; the root scale is uniform).
        Vector3 trunnion = turretYaw != null && gunElevation != null
            ? turretYaw.localPosition + Quaternion.AngleAxis(targetYaw, Vector3.forward) * gunElevation.localPosition
            : Vector3.zero;
        Vector3 d = transform.InverseTransformPoint(worldTarget) - trunnion;
        float horizontal = new Vector2(d.x, d.y).magnitude;
        targetElevation = Mathf.Clamp(Mathf.Atan2(d.z, Mathf.Max(horizontal, 1e-6f)) * Mathf.Rad2Deg, minElevation, maxElevation);
    }

    /// <summary>Turns the turret and elevates the barrels toward the target at the visual rates; true when aligned.</summary>
    public bool AimAt(Vector3 worldTarget, float deltaSeconds)
    {
        SolveAim(worldTarget, out float ty, out float te);
        yaw = Mathf.MoveTowardsAngle(yaw, ty, TraverseDegreesPerSecond * Mathf.Max(0f, deltaSeconds));
        elevation = Mathf.MoveTowards(elevation, te, ElevationDegreesPerSecond * Mathf.Max(0f, deltaSeconds));
        Apply();
        return Mathf.Abs(Mathf.DeltaAngle(yaw, ty)) <= FlakWeaponSpec.AimToleranceDegrees &&
               Mathf.Abs(elevation - te) <= FlakWeaponSpec.AimToleranceDegrees;
    }

    /// <summary>
    /// What is SEEN while firing at an aircraft: the barrels follow the visible aircraft, while <see cref="Yaw"/>,
    /// <see cref="Elevation"/> and the aligned test stay on its position in the rules. Call after <see cref="AimAt"/>.
    /// </summary>
    public void ShowAimAt(Vector3 worldPoint, float deltaSeconds)
    {
        if (!showing) { showing = true; shownYaw = yaw; shownElevation = elevation; }
        SolveAim(worldPoint, out float ty, out float te);
        float dt = Mathf.Max(0f, deltaSeconds);
        shownYaw = Mathf.MoveTowardsAngle(shownYaw, ty, 2f * TraverseDegreesPerSecond * dt);
        shownElevation = Mathf.MoveTowards(shownElevation, te, 2f * ElevationDegreesPerSecond * dt);
        Pose(shownYaw, shownElevation);
    }

    /// <summary>Sets the pose directly (degrees).</summary>
    public void SetPose(float yawDegrees, float elevationDegrees)
    {
        yaw = yawDegrees;
        elevation = Mathf.Clamp(elevationDegrees, minElevation, maxElevation);
        Apply();
    }

    /// <summary>Back to the authored rest pose (the original model's appearance).</summary>
    public void ResetPose() => SetPose(0f, 0f);

    private void Apply()
    {
        showing = false;
        Pose(yaw, elevation);
    }

    private void Pose(float yaw, float elevation)
    {
        if (turretYaw != null) turretYaw.localRotation = Quaternion.AngleAxis(yaw, Vector3.forward);
        if (gunElevation != null)
        {
            // Rotate about the horizontal axis perpendicular to the barrel so the tips rise for positive elevation.
            Vector3 axis = Vector3.Cross(Vector3.forward, restBarrelDirection).normalized; // z x dir: right-hand perpendicular
            gunElevation.localRotation = Quaternion.AngleAxis(-elevation, axis) ;
        }
    }
}
