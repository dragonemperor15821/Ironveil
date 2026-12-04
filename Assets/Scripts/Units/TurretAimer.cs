using UnityEngine;

/// <summary>
/// Independent horizontal turret traverse. Only the Turret transform rotates, about its own vertical axis (yaw in
/// the hull's frame); the hull never turns to aim. The gun is a child of the turret, so it always stays mounted and
/// points along the turret's firing direction; there is no gun elevation (the vehicle and the combat rules have none).
/// Traverse is rate-limited (smooth), and because the aim is re-solved every tick in the hull frame, the turret keeps
/// its target while the hull drives and turns underneath it.
/// Ticked by GroundUnit (no Update of its own).
/// </summary>
[DisallowMultipleComponent]
public sealed class TurretAimer : MonoBehaviour
{
    [Tooltip("Rotates (yaw only). Its pivot is the turret ring centre.")]
    [SerializeField] private Transform turret;
    [Tooltip("Main gun, a child of the turret.")]
    [SerializeField] private Transform gun;
    [Tooltip("Barrel tip: shots start here, along its forward axis.")]
    [SerializeField] private Transform muzzle;
    [SerializeField] private float turnDegreesPerSecond = 60f;

    private float localYaw;
    private bool hasTarget;
    private Vector3 targetPoint;
    private Transform hull;

    public Transform Turret => turret;
    public Transform Gun => gun;
    public Transform Muzzle => muzzle;
    public float TurnDegreesPerSecond => turnDegreesPerSecond;

    /// <summary>Current turret yaw relative to the hull, -180..180.</summary>
    public float LocalYaw => localYaw;
    public bool HasTarget => hasTarget;
    public Vector3 TargetPoint => targetPoint;

    public void Bind(Transform turretTransform, Transform gunTransform, Transform muzzleTransform)
    {
        turret = turretTransform;
        gun = gunTransform;
        muzzle = muzzleTransform;
    }

    public void Configure(float degreesPerSecond)
    {
        turnDegreesPerSecond = Mathf.Max(1f, degreesPerSecond);
        hull = turret != null && turret.parent != null ? turret.parent : transform;
        localYaw = turret != null ? Mathf.DeltaAngle(0f, turret.localEulerAngles.y) : 0f;
    }

    public void AimAt(Vector3 worldPoint)
    {
        hasTarget = true;
        targetPoint = worldPoint;
    }

    /// <summary>No target: the turret returns to the hull's forward direction.</summary>
    public void ClearAim() => hasTarget = false;

    /// <summary>Yaw (hull frame) that points the gun at <paramref name="worldPoint"/>.</summary>
    public float DesiredLocalYaw(Vector3 worldPoint)
    {
        if (turret == null) return 0f;
        Transform frame = hull != null ? hull : turret.parent;
        Vector3 local = frame != null ? frame.InverseTransformPoint(worldPoint) - turret.localPosition : worldPoint - turret.position;
        if (local.x * local.x + local.z * local.z < 1e-10f) return localYaw;
        return Mathf.Atan2(local.x, local.z) * Mathf.Rad2Deg;
    }

    /// <summary>Degrees between where the gun points and the target (0 without a target).</summary>
    public float AimErrorDegrees => hasTarget ? Mathf.Abs(Mathf.DeltaAngle(localYaw, DesiredLocalYaw(targetPoint))) : 0f;

    public bool IsAimed(float toleranceDegrees) => hasTarget && AimErrorDegrees <= toleranceDegrees;

    /// <summary>World firing direction (the muzzle's forward, flattened by the absence of elevation).</summary>
    public Vector3 FiringDirection => muzzle != null ? muzzle.forward : (turret != null ? turret.forward : transform.forward);

    public Vector3 MuzzlePosition => muzzle != null ? muzzle.position : (turret != null ? turret.position : transform.position);

    public void Tick(float deltaSeconds)
    {
        if (turret == null) return;
        if (hull == null) hull = turret.parent != null ? turret.parent : transform;
        float desired = hasTarget ? DesiredLocalYaw(targetPoint) : 0f;
        localYaw = Mathf.MoveTowardsAngle(localYaw, desired, turnDegreesPerSecond * Mathf.Max(0f, deltaSeconds));
        localYaw = Mathf.DeltaAngle(0f, localYaw);
        turret.localRotation = Quaternion.Euler(0f, localYaw, 0f);
    }
}
