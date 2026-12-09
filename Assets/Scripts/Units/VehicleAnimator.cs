using UnityEngine;

/// <summary>
/// Procedural vehicle animation for the Row 3 troops (2026-12-03), in the same style as TurretAimer: transforms only,
/// no Animator, no clips, no bones (the Tripo models are single static meshes split into parts by TankModelBuilder),
/// ticked by GroundUnit after movement, weapon and turret (no Update of its own).
///
/// What each model supports (measured from its geometry):
///   - WHEELS (wheeled vehicles: Breda 501): every wheel is its own re-pivoted mesh; it spins about its axle by the
///     distance its side of the vehicle travelled (forward speed +/- yaw rate x half track), so pivot turns spin the two
///     sides in opposite directions and reversing spins them backwards.
///   - TRACKS (35(t), BT-7, T-70, Tetrarch): NOT animated. Each side's track and road wheels are one fused shell with
///     atlas-mapped UVs, so there is no separate wheel to spin and scrolling the texture would smear the atlas.
///   - SUSPENSION (all five): the hull (with turret and gun) pitches against the running gear when the vehicle speeds up
///     or slows down, leans out of turns and rocks back when the gun fires; a damped spring returns it to rest. The
///     running gear is counter-rotated so it stays on the ground.
///   - RECOIL (all five): the gun slides back along its bore on every shot and returns. Fired only by
///     UnitWeapon.Fired, so a unit that holds fire (unresolved reload) never recoils.
///   - IDLE: once the vehicle is still and the springs have settled, every part is set EXACTLY to its rest pose and the
///     component stops writing transforms (no jitter, no cost).
///
/// Performance: allocation-free per tick; one squared-distance check against <see cref="Viewer"/> and one frustum test
/// of the hull's bounds against <see cref="SetView"/>'s planes (both set ONCE per frame by UnitSystemDriver from the main
/// camera; deterministic, unlike Renderer.isVisible, which depends on what was rendered last frame). Beyond
/// <see cref="LodDistance"/> or outside the view the unit is snapped to rest and skipped. Never changes the root transform, so movement, formations,
/// targeting and the collider are unaffected.
/// </summary>
[DisallowMultipleComponent]
public sealed class VehicleAnimator : MonoBehaviour
{
    [SerializeField] private Transform hull;
    [SerializeField] private Transform runningGear;
    [SerializeField] private Transform gun;
    [Tooltip("Wheels (wheeled vehicles only): spin about their local X (axle) axis.")]
    [SerializeField] private Transform[] wheels = new Transform[0];
    [Tooltip("World radius of each wheel.")]
    [SerializeField] private float[] wheelRadii = new float[0];
    [Tooltip("Half the distance between the left and right wheels (world).")]
    [SerializeField] private float halfTrack = 0.1f;
    [SerializeField] private bool tracked = true;

    [Header("Suspension")]
    [Tooltip("Hull pitch (degrees) per world unit/s^2 of acceleration (nose up when accelerating).")]
    [SerializeField] private float pitchPerAcceleration = 3.5f;
    [Tooltip("Hull roll (degrees) per world unit/s^2 of lateral (turning) acceleration, outward.")]
    [SerializeField] private float rollPerLateral = 5f;
    [SerializeField] private float maxTiltDegrees = 3f;
    [SerializeField] private float springFrequency = 3.5f;
    [SerializeField, Range(0.2f, 1.2f)] private float springDamping = 0.55f;

    [Header("Recoil")]
    [Tooltip("Recoil travel as a fraction of the gun's length.")]
    [SerializeField] private float recoilFraction = 0.12f;
    [SerializeField] private float recoilSeconds = 0.45f;
    [Tooltip("Hull pitch kick (degrees, nose up) on each shot.")]
    [SerializeField] private float recoilPitchKick = 1.6f;

    /// <summary>Distance beyond which animation is skipped (world units). Shared by all vehicles.</summary>
    public static float LodDistance = 45f;

    /// <summary>Viewer position for the distance LOD, set once per frame by UnitSystemDriver (null: no LOD, e.g. tests).</summary>
    public static Vector3? Viewer;

    private static readonly Plane[] frustum = new Plane[6];
    private static bool hasFrustum;

    /// <summary>The viewing camera for this frame (null: no view culling). Allocation-free.</summary>
    public static void SetView(Camera cam)
    {
        hasFrustum = cam != null;
        Viewer = cam != null ? cam.transform.position : (Vector3?)null;
        if (hasFrustum) GeometryUtility.CalculateFrustumPlanes(cam, frustum);
    }

    /// <summary>Clears the view (no LOD, no culling).</summary>
    public static void ClearView()
    {
        hasFrustum = false;
        Viewer = null;
    }

    // rest pose
    private Quaternion hullRest = Quaternion.identity, gearRest = Quaternion.identity;
    private Vector3 gunRest;
    private float gunLength = 0.1f;
    private Quaternion[] wheelRest = new Quaternion[0];
    private float[] wheelAngle = new float[0];
    private float[] wheelSide = new float[0];
    private bool restCaptured;

    // motion state
    private Vector3 lastPosition;
    private float lastYaw;
    private float lastSpeed;
    private float smoothedSpeed;
    private bool hasLast;
    private float pitch, pitchVelocity, roll, rollVelocity;
    private float recoilTimer;
    private bool atRest = true;
    private Renderer hullRenderer;
    private UnitWeapon weapon;

    public Transform Hull => hull;
    public Transform RunningGear => runningGear;
    public Transform Gun => gun;
    public int WheelCount => wheels != null ? wheels.Length : 0;
    public Transform Wheel(int i) => wheels[i];
    public float WheelRadius(int i) => wheelRadii[i];
    public float WheelAngle(int i) => wheelAngle[i];
    public float WheelSide(int i) => wheelSide[i];
    public bool IsTracked => tracked;
    public float HalfTrack => halfTrack;
    public float Pitch => pitch;
    public float Roll => roll;
    public float RecoilOffset => gun != null ? Vector3.Dot(gunRest - gun.localPosition, Vector3.forward) : 0f;
    public float RecoilDistance => recoilFraction * gunLength;
    public bool IsAtRest => atRest;
    public bool LastTickSkipped { get; private set; }
    public float SignedSpeed => lastSpeed;

    /// <summary>Builder: binds the parts (prefab time).</summary>
    public void Bind(Transform hullT, Transform gearT, Transform gunT, Transform[] wheelTs, float[] radii, float halfTrackWorld, bool isTracked)
    {
        hull = hullT;
        runningGear = gearT;
        gun = gunT;
        wheels = wheelTs ?? new Transform[0];
        wheelRadii = radii ?? new float[0];
        halfTrack = Mathf.Max(0.001f, halfTrackWorld);
        tracked = isTracked;
    }

    /// <summary>GroundUnit.Initialize: rest pose, weapon hook, motion reference.</summary>
    public void Configure(UnitWeapon unitWeapon)
    {
        CaptureRest();
        if (weapon != null) { weapon.Fired -= OnFired; weapon.FiredAtFlak -= OnFiredAtFlak; }
        weapon = unitWeapon;
        if (weapon != null) { weapon.Fired += OnFired; weapon.FiredAtFlak += OnFiredAtFlak; }
        hullRenderer = hull != null ? hull.GetComponent<Renderer>() : null;
        hasLast = false;
        pitch = pitchVelocity = roll = rollVelocity = 0f;
        recoilTimer = 0f;
        ApplyRest();
    }

    private void OnDestroy()
    {
        if (weapon != null) { weapon.Fired -= OnFired; weapon.FiredAtFlak -= OnFiredAtFlak; }
    }

    private void CaptureRest()
    {
        if (restCaptured) return;
        restCaptured = true;
        if (hull != null) hullRest = hull.localRotation;
        if (runningGear != null) gearRest = runningGear.localRotation;
        if (gun != null)
        {
            gunRest = gun.localPosition;
            MeshFilter mf = gun.GetComponent<MeshFilter>();
            gunLength = mf != null && mf.sharedMesh != null ? Mathf.Max(0.01f, mf.sharedMesh.bounds.size.z) : 0.1f;
        }

        int n = WheelCount;
        wheelRest = new Quaternion[n];
        wheelAngle = new float[n];
        wheelSide = new float[n];
        for (int i = 0; i < n; i++)
        {
            wheelRest[i] = wheels[i] != null ? wheels[i].localRotation : Quaternion.identity;
            // Side from the wheel's position in the vehicle frame (+X = right).
            wheelSide[i] = wheels[i] != null && transform.InverseTransformPoint(wheels[i].position).x >= 0f ? 1f : -1f;
        }
    }

    private void OnFiredAtFlak(UnitWeapon w, FlakHealth flak, float damage) => OnFired(w, null, damage); // same recoil

    private void OnFired(UnitWeapon w, GroundUnit target, float damage)
    {
        recoilTimer = recoilSeconds;
        pitchVelocity += recoilPitchKick * springFrequency * 2f; // rock back (nose up)
        atRest = false;
    }

    /// <summary>One step after GroundUnit moved, aimed and fired.</summary>
    public void Tick(float deltaSeconds)
    {
        float dt = Mathf.Max(0f, deltaSeconds);
        Transform t = transform;
        Vector3 position = t.position;
        float yaw = t.eulerAngles.y;
        if (!hasLast || dt <= 0f)
        {
            lastPosition = position;
            lastYaw = yaw;
            lastSpeed = 0f;
            smoothedSpeed = 0f;
            hasLast = true;
            return;
        }

        Vector3 delta = position - lastPosition;
        delta.y = 0f;
        float speed = Vector3.Dot(delta, t.forward) / dt;           // signed: negative when reversing
        float yawRate = Mathf.DeltaAngle(lastYaw, yaw) / dt;        // degrees/s, + = turning right
        // Acceleration from a low-passed speed: the mover changes speed in one step, the body should not.
        float filtered = Mathf.Lerp(smoothedSpeed, speed, 1f - Mathf.Exp(-dt * 8f));
        float acceleration = (filtered - smoothedSpeed) / dt;
        smoothedSpeed = filtered;
        float distance = speed * dt;
        lastPosition = position;
        lastYaw = yaw;
        lastSpeed = speed;

        bool still = Mathf.Abs(speed) < 1e-4f && Mathf.Abs(yawRate) < 0.05f && Mathf.Abs(smoothedSpeed) < 1e-3f;
        if (still && atRest && recoilTimer <= 0f) { LastTickSkipped = false; return; } // idle: nothing to write

        if (!Visible())
        {
            // Distant or off-screen: no animation work; it comes back from the rest pose.
            if (!atRest) { pitch = pitchVelocity = roll = rollVelocity = 0f; recoilTimer = 0f; ApplyRest(); }
            LastTickSkipped = true;
            return;
        }

        LastTickSkipped = false;
        atRest = false;

        // Wheels: each side rolls the distance its side travelled (pivot turns: opposite directions).
        float yawRad = yawRate * Mathf.Deg2Rad;
        for (int i = 0; i < wheelAngle.Length; i++)
        {
            float sideDistance = distance + wheelSide[i] * -yawRad * halfTrack * dt;
            float r = i < wheelRadii.Length && wheelRadii[i] > 1e-4f ? wheelRadii[i] : 0.05f;
            wheelAngle[i] = Mathf.Repeat(wheelAngle[i] + sideDistance / r * Mathf.Rad2Deg, 360f);
            if (wheels[i] != null) wheels[i].localRotation = wheelRest[i] * Quaternion.Euler(wheelAngle[i], 0f, 0f);
        }

        // Suspension: damped springs toward the attitude the motion asks for (outward lean = roll toward the outside).
        float lateral = speed * yawRad; // centripetal acceleration (world units/s^2)
        float pitchTarget = Mathf.Clamp(acceleration * pitchPerAcceleration, -maxTiltDegrees, maxTiltDegrees); // + = nose up (Euler(-pitch))
        float rollTarget = Mathf.Clamp(lateral * rollPerLateral, -maxTiltDegrees, maxTiltDegrees);
        if (still) { pitchTarget = 0f; rollTarget = 0f; }
        Spring(ref pitch, ref pitchVelocity, pitchTarget, dt);
        Spring(ref roll, ref rollVelocity, rollTarget, dt);

        // Recoil: fast back (first 15%), eased return.
        float recoil = 0f;
        if (recoilTimer > 0f)
        {
            recoilTimer = Mathf.Max(0f, recoilTimer - dt);
            float k = 1f - recoilTimer / Mathf.Max(1e-3f, recoilSeconds);
            recoil = k < 0.15f ? k / 0.15f : 1f - Mathf.SmoothStep(0f, 1f, (k - 0.15f) / 0.85f);
        }

        Quaternion attitude = Quaternion.Euler(-pitch, 0f, roll);
        if (hull != null) hull.localRotation = hullRest * attitude;
        if (runningGear != null) runningGear.localRotation = gearRest * Quaternion.Inverse(attitude); // the running gear stays on the ground
        if (gun != null) gun.localPosition = gunRest - Vector3.forward * (recoil * recoilFraction * gunLength);

        // Settled: exact rest pose, then stop writing.
        if (still && recoilTimer <= 0f && Mathf.Abs(pitch) < 0.01f && Mathf.Abs(roll) < 0.01f &&
            Mathf.Abs(pitchVelocity) < 0.05f && Mathf.Abs(rollVelocity) < 0.05f)
        {
            pitch = pitchVelocity = roll = rollVelocity = 0f;
            ApplyRest();
        }
    }

    private void Spring(ref float x, ref float v, float target, float dt)
    {
        float w = springFrequency * 2f * Mathf.PI;
        // Semi-implicit Euler in small steps (stable for long frames).
        int steps = Mathf.Clamp(Mathf.CeilToInt(dt / 0.02f), 1, 8);
        float h = dt / steps;
        for (int s = 0; s < steps; s++)
        {
            v += (-2f * springDamping * w * v - w * w * (x - target)) * h;
            x += v * h;
        }

        x = Mathf.Clamp(x, -maxTiltDegrees * 1.5f, maxTiltDegrees * 1.5f);
    }

    private bool Visible()
    {
        if (hasFrustum && hullRenderer != null && !GeometryUtility.TestPlanesAABB(frustum, hullRenderer.bounds)) return false;
        if (!Viewer.HasValue) return true;
        Vector3 d = transform.position - Viewer.Value;
        return d.sqrMagnitude <= LodDistance * LodDistance;
    }

    private void ApplyRest()
    {
        if (hull != null) hull.localRotation = hullRest;
        if (runningGear != null) runningGear.localRotation = gearRest;
        if (gun != null) gun.localPosition = gunRest;
        for (int i = 0; i < wheelAngle.Length; i++)
            if (wheels[i] != null) wheels[i].localRotation = wheelRest[i] * Quaternion.Euler(wheelAngle[i], 0f, 0f); // wheels keep their angle
        atRest = true;
    }
}
