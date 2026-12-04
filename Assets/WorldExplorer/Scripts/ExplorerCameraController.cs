using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

/// <summary>
/// IRONVEIL World Explorer camera: an elevated, oblique PERSPECTIVE RTS view (strategy-game style: the camera looks
/// across the base, facades and walls are visible and the near perimeter appears larger than the far one).
///
/// The camera always looks at a focus point on the terrain from a fixed pitch.
/// The visible area is defined by <see cref="VisibleSpan"/>, the vertical world
/// span in metres at the focus distance (perspective: distance = span / (2 tan(fov/2)); orthographic fallback:
/// orthographic size x 2), so the framing is identical at every browser resolution; only the visible width follows
/// the window aspect ratio. The camera is kept above the terrain under it (terrainClearance).
///
/// Controls (Input System):
///   WASD / arrow keys  move the focus relative to the view (Shift = faster)
///   mouse drag         pan; the ground point under the cursor stays under it
///   scroll wheel       zoom toward the cursor
///   Q / E              rotate in fixed steps around the focus
///   R                  reset to the initial framing
///
/// Before the initial world generation completes the camera holds a close view
/// of the world centre and ignores input. On completion (and after every New
/// World / R) it focuses on the player's Home Base (PlayerHomeBase), zoomed to
/// show the whole base; only on a map that has no Home Base does it fall back to
/// the generated base nearest the world centre. It never changes terrain or bases.
/// Explorer scene only; the game's RTSMainCamera is separate and unchanged.
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(Camera))]
public sealed class ExplorerCameraController : MonoBehaviour
{
    private const string GeneratedBasePrefix = "GeneratedBase_";

    [Header("References")]
    [Tooltip("World generator of this scene. Its GenerationCompleted event triggers the initial framing.")]
    [SerializeField] private WorldGenerationPrototype worldGenerator;
    [Tooltip("BaseSpawner whose GeneratedBase_* children are the placed bases.")]
    [SerializeField] private BaseSpawner baseSpawner;

    [Header("View")]
    [Tooltip("Perspective projection (oblique strategy view with depth). Off = the former orthographic map view.")]
    [SerializeField] private bool perspective = true;
    [Tooltip("Vertical field of view in degrees (perspective). Wider = stronger depth.")]
    [SerializeField, Range(20f, 70f)] private float fieldOfView = 38f;
    [Tooltip("Camera pitch below the horizon in degrees (how steeply the camera looks down).")]
    [SerializeField, Range(20f, 80f)] private float pitch = 30f;
    [Tooltip("Initial view direction in degrees (0 = looking north, +Z).")]
    [SerializeField] private float initialYaw = 45f;
    [Tooltip("Rotation per Q/E press in degrees.")]
    [SerializeField, Range(15f, 90f)] private float rotationStep = 45f;
    [SerializeField, Min(0.01f)] private float rotationSmoothTime = 0.15f;
    [Tooltip("Camera distance from the focus at the closest zoom. The distance grows with the zoom so the nearest visible ground never falls behind the near plane. Keep it below the URP shadow distance (50 m) to keep shadows at close zoom.")]
    [SerializeField, Min(5f)] private float baseDistance = 40f;
    [SerializeField, Min(0.01f)] private float nearClipPlane = 0.3f;
    [SerializeField, Min(10f)] private float farClipPlane = 1000f;
    [Tooltip("Perspective: minimum height of the camera above the terrain directly below it; the camera backs out along " +
             "its view ray when a hill would come closer (never changes pitch or yaw).")]
    [SerializeField, Min(0f)] private float terrainClearance = 1.5f;

    [Header("Zoom (visible vertical world span, metres)")]
    [SerializeField, Min(0.5f)] private float initialSpan = 10f;
    [SerializeField, Min(0.5f)] private float minSpan = 3f;
    [SerializeField, Min(1f)] private float maxSpan = 150f;
    [Tooltip("Fraction of the span removed per scroll notch (scroll input is normalised to 1 per notch).")]
    [SerializeField, Range(0.02f, 0.5f)] private float zoomStepPerNotch = 0.15f;
    [SerializeField, Min(0.01f)] private float zoomSmoothTime = 0.1f;

    [Header("Movement")]
    [Tooltip("Keyboard speed in visible spans (screen heights) per second, so movement feels the same at every zoom.")]
    [SerializeField, Min(0.05f)] private float keyboardSpeed = 0.8f;
    [SerializeField, Min(1f)] private float fastMultiplier = 3f;
    // RTS controls (2026-12-03): a LEFT drag draws the unit selection box (UnitSelectionController), so the left button
    // no longer pans the map (its old serialized "panWithLeftButton" value in scenes is ignored). Middle and right drags
    // pan as before; a right CLICK, below the drag threshold, is the move order.
    [SerializeField] private bool panWithMiddleButton = true;
    [SerializeField] private bool panWithRightButton = true;
    [Tooltip("Pointer movement (pixels) before a press becomes a pan, so a plain click stays a click for later UI.")]
    [SerializeField, Min(0f)] private float dragThresholdPixels = 4f;

    [Header("World and terrain")]
    [Tooltip("Used only when the generator's world bounds are unavailable.")]
    [SerializeField, Min(1f)] private float fallbackWorldHalfExtent = 450f;
    [Tooltip("Focus height used before the terrain exists or where it cannot be sampled.")]
    [SerializeField] private float fallbackFocusHeight = 12f;
    [SerializeField, Min(0.01f)] private float heightSmoothTime = 0.12f;

    [Header("Home Base")]
    [Tooltip("Frame the player's Home Base (PlayerHomeBase) on startup, New World and R. When the map should have a " +
             "Home Base but none is designated, the world centre is shown (never an arbitrary base).")]
    [SerializeField] private bool focusHomeBase = true;
    [Tooltip("Extra room around the Home Base when it is framed (1 = the base exactly fills the view).")]
    [SerializeField, Min(1f)] private float homeBaseFramingMargin = 1.35f;
    [Tooltip("Perspective: fraction of the viewport HEIGHT the complete Home Base footprint (walls, buildings, every one of " +
             "the 28 Flak positions, structure heights) fills at startup / New World / shared link / R.")]
    [SerializeField, Range(0.3f, 0.95f)] private float homeBaseFillHeight = 0.82f;
    [Tooltip("Perspective: largest fraction of the viewport WIDTH the Home Base may fill (the base is never clipped " +
             "sideways; on narrow windows this limit wins and the base fills less height).")]
    [SerializeField, Range(0.3f, 0.98f)] private float homeBaseMaxFillWidth = 0.92f;
    [Tooltip("Frame the Home Base from its FRONT (the entrance side, BaseFoundation.FrontLocal): its front Flaks and gate " +
             "are then always on the near side instead of hidden behind the far wall on bases generated facing away. " +
             "Off = the fixed initial yaw.")]
    [SerializeField] private bool faceHomeBaseFront = true;
    [Tooltip("Back the startup view out until the COMPLETE footprint also stays inside the view at every Q/E rotation. " +
             "Seen at 45 degrees the Flak arcs run along the view depth and the base projects ~17% taller than from the " +
             "front, so this lowers the startup fill from homeBaseFillHeight to about 0.72. Off: the startup fill is " +
             "exact; rotated views stay centred but their outermost rim / Flak allowances can touch the screen edge.")]
    [SerializeField] private bool keepWholeBaseInViewWhenRotating;

    private Camera cam;
    private bool subscribed;

    // View state. The camera transform is derived from these every frame.
    private Vector2 focusXZ;
    private float focusY;
    private float focusYVelocity;
    private float span;
    private float targetSpan;
    private float spanVelocity;
    private float yaw;
    private float targetYaw;
    private float yawVelocity;

    // Zoom-to-cursor anchor (screen point whose ground point is kept fixed while the zoom eases).
    private bool zoomAnchorActive;
    private Vector2 zoomAnchorScreen;

    // Mouse drag pan.
    private bool pointerDown;
    private bool dragging;
    // Set when a press begins over the UI; that press never pans, even after the
    // pointer leaves the UI, until every pan button is released.
    private bool pressStartedOverUI;
    private Vector2 pressScreen;
    private Vector3 dragGround;
    private float dragPlaneY;
    private Vector2 dragPointer;

    private Vector2 worldCenter;
    private float worldHalfX;
    private float worldHalfZ;

    /// <summary>True once the camera has been framed on the generated world.</summary>
    public bool IsFramed { get; private set; }
    /// <summary>Base focused by the last initial framing or ResetView (null before generation).</summary>
    public Transform FocusBase { get; private set; }
    /// <summary>True when the last framing focused on the player's Home Base.</summary>
    public bool FocusedHomeBase { get; private set; }
    /// <summary>Current focus point on the terrain.</summary>
    public Vector3 Focus => new Vector3(focusXZ.x, focusY, focusXZ.y);
    /// <summary>Current visible vertical world span in metres.</summary>
    public float VisibleSpan => span;
    /// <summary>Current view direction in degrees.</summary>
    public float Yaw => yaw;
    /// <summary>Raised after the initial framing and after every ResetView.</summary>
    public event Action<ExplorerCameraController> ViewReset;

    private void Awake()
    {
        cam = GetComponent<Camera>();
        cam.orthographic = !perspective;
        cam.fieldOfView = fieldOfView;
        cam.nearClipPlane = nearClipPlane;
        cam.farClipPlane = farClipPlane;
        if (baseSpawner == null) baseSpawner = FindAnyObjectByType<BaseSpawner>();
        if (worldGenerator == null) worldGenerator = FindAnyObjectByType<WorldGenerationPrototype>();
        ReadWorldBounds();

        // Close view of the world centre while the world generates (never the distant overview).
        focusXZ = worldCenter;
        focusY = fallbackFocusHeight;
        span = targetSpan = ClampSpan(initialSpan);
        yaw = targetYaw = initialYaw;
        ApplyPose();
    }

    private void OnEnable()
    {
        if (worldGenerator != null && !subscribed)
        {
            worldGenerator.GenerationCompleted += HandleGenerationCompleted;
            subscribed = true;
        }
    }

    private void OnDisable()
    {
        if (worldGenerator != null && subscribed)
        {
            worldGenerator.GenerationCompleted -= HandleGenerationCompleted;
            subscribed = false;
        }
        CancelPointer();
    }

    private void Start()
    {
        // Late subscriber: the generation may already have completed.
        if (!IsFramed && worldGenerator != null && worldGenerator.IsGenerationComplete)
        {
            ResetView();
        }
    }

    private void HandleGenerationCompleted(WorldGenerationPrototype generator)
    {
        ResetView();
    }

    /// <summary>
    /// Focuses on the player's Home Base with the initial rotation, zoomed out just enough to show the whole base
    /// (never closer than the initial span). On a map without a Home Base: the generated base nearest the world
    /// centre. Call again after the bases change (New World).
    /// </summary>
    public void ResetView()
    {
        ReadWorldBounds();
        yaw = targetYaw = initialYaw;
        float frameSpan = ClampSpan(initialSpan);
        FocusedHomeBase = false;
        BaseController home = focusHomeBase ? PlayerHomeBase.Current : null;
        bool fitHome = false;
        if (home != null && TryGetBaseBounds(home.transform, out Bounds homeBounds))
        {
            if (faceHomeBaseFront) yaw = targetYaw = FrontViewYaw(home.transform);
            FocusBase = home.transform;
            FocusedHomeBase = true;
            fitHome = true;
            frameSpan = ClampSpan(Mathf.Max(initialSpan, SpanToFit(homeBounds)));
            focusXZ = FocusPointCentring(homeBounds.center);
        }
        else if (focusHomeBase && baseSpawner != null && baseSpawner.SpawnsPlayerHomeBase)
        {
            // The map should have a Home Base: never substitute an arbitrary base.
            Debug.LogError("ExplorerCameraController: this map should have a Home Base, but none is designated " +
                           "(BaseSpawner: " + (baseSpawner.LastHomeBaseFailure ?? "no failure recorded") + "). Showing the world centre.", this);
            FocusBase = null;
            focusXZ = worldCenter;
        }
        else
        {
            FocusBase = FindBaseNearestCenter(out Vector3 basePoint);
            focusXZ = FocusBase != null ? new Vector2(basePoint.x, basePoint.z) : worldCenter;
        }

        ClampFocus();
        focusY = SampleTerrainHeight(focusXZ, fallbackFocusHeight);
        focusYVelocity = 0f;
        if (fitHome && perspective && TryFramePerspective(home.transform, out Vector2 fitFocus, out float fitSpan))
        {
            // Perspective: the complete footprint fills homeBaseFillHeight of the view, its projection centred.
            focusXZ = fitFocus;
            ClampFocus();
            focusY = SampleTerrainHeight(focusXZ, focusY);
            frameSpan = ClampSpan(fitSpan);
        }
        span = targetSpan = frameSpan;
        spanVelocity = 0f;
        yawVelocity = 0f;
        zoomAnchorActive = false;
        CancelPointer();
        IsFramed = true;
        ApplyPose();
        ViewReset?.Invoke(this);
    }

    /// <summary>Moves the focus to a world position, keeping zoom and rotation.</summary>
    public void FocusOn(Vector3 worldPoint)
    {
        focusXZ = new Vector2(worldPoint.x, worldPoint.z);
        ClampFocus();
        focusY = SampleTerrainHeight(focusXZ, focusY);
        focusYVelocity = 0f;
        zoomAnchorActive = false;
        CancelPointer();
        ApplyPose();
    }

    private void LateUpdate()
    {
        if (cam == null) return;
        if (!IsFramed)
        {
            ApplyPose();
            return;
        }

        float dt = Time.unscaledDeltaTime;
        HandleInput(dt);

        // Rotation eases toward the 45-degree step target around the focus.
        yaw = Mathf.SmoothDampAngle(yaw, targetYaw, ref yawVelocity, rotationSmoothTime, Mathf.Infinity, dt);

        // Zoom eases toward the target; the anchored ground point stays under the cursor.
        if (!Mathf.Approximately(span, targetSpan))
        {
            Vector3 before = default;
            bool anchored = zoomAnchorActive && TryGroundPoint(zoomAnchorScreen, focusY, out before);
            span = Mathf.SmoothDamp(span, targetSpan, ref spanVelocity, zoomSmoothTime, Mathf.Infinity, dt);
            if (Mathf.Abs(span - targetSpan) < targetSpan * 0.0005f) { span = targetSpan; spanVelocity = 0f; }
            if (anchored)
            {
                ApplyPose();
                if (TryGroundPoint(zoomAnchorScreen, focusY, out Vector3 after))
                {
                    focusXZ.x += before.x - after.x;
                    focusXZ.y += before.z - after.z;
                }
            }
        }
        else
        {
            zoomAnchorActive = false;
        }

        ClampFocus();

        // Follow the terrain height under the focus smoothly (hills, river valley).
        float terrainY = SampleTerrainHeight(focusXZ, focusY);
        focusY = Mathf.SmoothDamp(focusY, terrainY, ref focusYVelocity, heightSmoothTime, Mathf.Infinity, dt);

        if (dragging) ApplyDragPan();

        ApplyPose();
    }

    /// <summary>
    /// Moves the focus so the ground point grabbed at the press stays under the
    /// cursor. Runs after the height update so the vertical camera movement from
    /// terrain following is included in this frame's correction.
    /// </summary>
    private void ApplyDragPan()
    {
        ApplyPose();
        if (TryGroundPoint(dragPointer, dragPlaneY, out Vector3 current))
        {
            focusXZ.x += dragGround.x - current.x;
            focusXZ.y += dragGround.z - current.z;
            ClampFocus();
        }
    }

    private void HandleInput(float dt)
    {
#if ENABLE_INPUT_SYSTEM
        Keyboard keyboard = Keyboard.current;
        Mouse mouse = Mouse.current;

        if (keyboard != null)
        {
            if (keyboard.rKey.wasPressedThisFrame)
            {
                ResetView();
                return;
            }
            if (keyboard.qKey.wasPressedThisFrame) targetYaw -= rotationStep;
            if (keyboard.eKey.wasPressedThisFrame) targetYaw += rotationStep;

            float forward = 0f, right = 0f;
            if (keyboard.wKey.isPressed || keyboard.upArrowKey.isPressed) forward += 1f;
            if (keyboard.sKey.isPressed || keyboard.downArrowKey.isPressed) forward -= 1f;
            if (keyboard.dKey.isPressed || keyboard.rightArrowKey.isPressed) right += 1f;
            if (keyboard.aKey.isPressed || keyboard.leftArrowKey.isPressed) right -= 1f;
            if (forward != 0f || right != 0f)
            {
                // Movement follows the current view direction on the ground plane.
                float yawRad = yaw * Mathf.Deg2Rad;
                Vector2 fwd = new Vector2(Mathf.Sin(yawRad), Mathf.Cos(yawRad));
                Vector2 rgt = new Vector2(fwd.y, -fwd.x);
                Vector2 move = fwd * forward + rgt * right;
                if (move.sqrMagnitude > 1f) move.Normalize();
                float speed = keyboardSpeed * span;
                if (keyboard.leftShiftKey.isPressed || keyboard.rightShiftKey.isPressed) speed *= fastMultiplier;
                focusXZ += move * (speed * dt);
                zoomAnchorActive = false;
            }
        }

        if (mouse != null)
        {
            Vector2 pointer = mouse.position.ReadValue();
            bool panButton = (panWithMiddleButton && mouse.middleButton.isPressed) ||
                             (panWithRightButton && mouse.rightButton.isPressed);

            if (!panButton)
            {
                pressStartedOverUI = false;
            }
            else if (!pointerDown && !pressStartedOverUI && PointerOverUI())
            {
                pressStartedOverUI = true;
            }

            if (panButton && !pointerDown && !pressStartedOverUI)
            {
                // A press that starts over UI never pans the map (see pressStartedOverUI).
                if (PointerInsideView(pointer))
                {
                    pointerDown = true;
                    dragging = false;
                    pressScreen = pointer;
                    dragPlaneY = focusY;
                    if (!TryGroundPoint(pointer, dragPlaneY, out dragGround)) pointerDown = false;
                }
            }
            else if (!panButton && pointerDown)
            {
                CancelPointer();
            }

            if (pointerDown)
            {
                if (!dragging && (pointer - pressScreen).sqrMagnitude >= dragThresholdPixels * dragThresholdPixels)
                {
                    dragging = true;
                }
                if (dragging)
                {
                    // The pan itself is applied in LateUpdate after the height update (ApplyDragPan).
                    dragPointer = pointer;
                    zoomAnchorActive = false;
                }
            }

            float scroll = mouse.scroll.ReadValue().y;
            if (scroll != 0f && !PointerOverUI() && PointerInsideView(pointer))
            {
                float notches = Mathf.Clamp(scroll, -3f, 3f);
                targetSpan = ClampSpan(targetSpan * Mathf.Pow(1f - zoomStepPerNotch, notches));
                zoomAnchorActive = true;
                zoomAnchorScreen = pointer;
            }
        }
#endif
    }

    private void CancelPointer()
    {
        pointerDown = false;
        dragging = false;
    }

    private static bool PointerOverUI()
    {
        EventSystem eventSystem = EventSystem.current;
        return eventSystem != null && eventSystem.IsPointerOverGameObject();
    }

    private static bool PointerInsideView(Vector2 pointer)
    {
        return pointer.x >= 0f && pointer.y >= 0f && pointer.x <= Screen.width && pointer.y <= Screen.height;
    }

    /// <summary>Places the camera from the current view state.</summary>
    private void ApplyPose()
    {
        Quaternion rotation = Quaternion.Euler(pitch, yaw, 0f);
        Vector3 forward = rotation * Vector3.forward;
        Vector3 focus = new Vector3(focusXZ.x, focusY, focusXZ.y);
        float distance = CurrentDistance();
        if (perspective)
        {
            cam.orthographic = false;
            cam.fieldOfView = fieldOfView;
            // Keep the camera above the terrain below it: back out along the view ray (pitch and yaw unchanged).
            for (int i = 0; i < 3; i++)
            {
                Vector3 position = focus - forward * distance;
                float ground = SampleTerrainHeight(new Vector2(position.x, position.z), float.NegativeInfinity);
                float lack = ground + terrainClearance - position.y;
                if (lack <= 0f) break;
                distance += lack / Mathf.Max(0.05f, -forward.y);
            }
        }
        else
        {
            cam.orthographic = true;
            cam.orthographicSize = span * 0.5f;
        }

        transform.SetPositionAndRotation(focus - forward * distance, rotation);
    }

    /// <summary>
    /// Distance from the focus. Perspective: the distance at which the view shows <see cref="VisibleSpan"/> metres
    /// vertically at the focus. Orthographic: baseDistance plus the depth of the lower half of the view, so the
    /// nearest visible ground stays in front of the near plane at every zoom.
    /// </summary>
    private float CurrentDistance()
    {
        if (perspective) return span * 0.5f / Mathf.Tan(fieldOfView * 0.5f * Mathf.Deg2Rad);
        return baseDistance + span * 0.5f / Mathf.Tan(pitch * Mathf.Deg2Rad);
    }

    /// <summary>
    /// Perspective framing of the complete Home Base footprint at the initial rotation: chooses the camera position
    /// (on the view ray through the centre of the footprint's plan, the rotation pivot) so that the projection of every
    /// footprint point (<see cref="CollectFootprintPoints"/>), its larger half doubled, fills <see cref="homeBaseFillHeight"/> of the
    /// viewport height, or <see cref="homeBaseMaxFillWidth"/> of its width when that limit is reached first (optionally
    /// backing out until the footprint also stays inside the view at every Q/E rotation around the focus). Returns
    /// the ground focus under the view centre and the matching visible span; false when nothing can be measured.
    /// </summary>
    private bool TryFramePerspective(Transform root, out Vector2 focusPoint, out float frameSpan)
    {
        focusPoint = focusXZ;
        frameSpan = initialSpan;
        var points = new List<Vector3>(512);
        CollectFootprintPoints(root, points);
        if (points.Count == 0) return false;

        Quaternion rotation = Quaternion.Euler(pitch, yaw, 0f);
        Vector3 f = rotation * Vector3.forward, r = rotation * Vector3.right, u = rotation * Vector3.up;
        float tanV = Mathf.Tan(fieldOfView * 0.5f * Mathf.Deg2Rad);
        float aspect = Mathf.Max(0.1f, cam != null ? cam.aspect : 16f / 9f);
        float tanH = tanV * aspect;
        // Pivot: the centre of the footprint's PLAN (in the base's own frame), on the terrain. Q/E rotate around the
        // focus, so with the view centred on the plan centre every rotated view stays centred as well.
        Vector2 planMin = new Vector2(float.MaxValue, float.MaxValue), planMax = new Vector2(float.MinValue, float.MinValue);
        foreach (Vector3 p in points)
        {
            Vector3 l = root.InverseTransformPoint(p);
            planMin = Vector2.Min(planMin, new Vector2(l.x, l.z));
            planMax = Vector2.Max(planMax, new Vector2(l.x, l.z));
        }
        Vector2 planCentre = (planMin + planMax) * 0.5f;
        Vector3 centre = root.TransformPoint(new Vector3(planCentre.x, 0f, planCentre.y));
        centre.y = SampleTerrainHeight(new Vector2(centre.x, centre.z), centre.y);

        // Normalised projected extents (x / z, y / z) of all points for an eye at centre - f*d + r*sx + u*sy.
        void Extents(float d, float sx, float sy, out float minX, out float maxX, out float minY, out float maxY, out bool behind)
        {
            minX = minY = float.MaxValue; maxX = maxY = float.MinValue; behind = false;
            Vector3 eye = centre - f * d + r * sx + u * sy;
            foreach (Vector3 p in points)
            {
                Vector3 q = p - eye;
                float z = Vector3.Dot(q, f);
                if (z <= nearClipPlane) { behind = true; return; }
                float x = Vector3.Dot(q, r) / z, y = Vector3.Dot(q, u) / z;
                if (x < minX) minX = x; if (x > maxX) maxX = x;
                if (y < minY) minY = y; if (y > maxY) maxY = y;
            }
        }

        // For a distance (view centred on the plan centre, no offset): whether the footprint fits. Perspective makes the
        // near half larger, so the larger half of each axis is held within the fill fraction.
        bool Centre(float d, out float sx, out float sy, out bool fits)
        {
            sx = sy = 0f; fits = false;
            Extents(d, 0f, 0f, out float x0, out float x1, out float y0, out float y1, out bool b);
            if (b) return false;
            fits = 2f * Mathf.Max(-y0, y1) <= 2f * tanV * homeBaseFillHeight && 2f * Mathf.Max(-x0, x1) <= 2f * tanH * homeBaseMaxFillWidth;
            return true;
        }

        float lo = nearClipPlane, hi = farClipPlane;
        if (!Centre(hi, out _, out _, out bool fitsFar) || !fitsFar) return false;
        for (int i = 0; i < 40; i++)
        {
            float mid = (lo + hi) * 0.5f;
            if (Centre(mid, out _, out _, out bool ok) && ok) hi = mid; else lo = mid;
        }

        // The ground focus (rotation pivot) and focus distance of the centred composition at view-centre depth d.
        bool Pivot(float d, out Vector3 ground, out float t)
        {
            Centre(d, out float offX, out float offY, out _);
            Vector3 eyePos = centre - f * d + r * offX + u * offY;
            // March the centre ray down to the terrain (refined three times).
            float groundY = SampleTerrainHeight(new Vector2(centre.x, centre.z), centre.y);
            t = (groundY - eyePos.y) / f.y;
            for (int i = 0; i < 3; i++)
            {
                Vector3 g = eyePos + f * t;
                groundY = SampleTerrainHeight(new Vector2(g.x, g.z), groundY);
                t = (groundY - eyePos.y) / f.y;
            }
            ground = eyePos + f * t;
            return t > 0f;
        }

        // Optional (keepWholeBaseInViewWhenRotating): Q/E rotate around the focus without refitting, so the startup
        // distance can also be made large enough that the complete footprint stays inside the view (RotationSafeMargin
        // from every edge) at every yaw the camera passes through, sampled every 22.5 degrees.
        const float RotationSafeMargin = 0.02f;
        float limX = tanH * (1f - 2f * RotationSafeMargin), limY = tanV * (1f - 2f * RotationSafeMargin);
        bool SafeForRotation(float d)
        {
            if (!Pivot(d, out Vector3 ground, out float t)) return false;
            for (int k = 1; k < 16; k++)
            {
                Quaternion rk = Quaternion.Euler(pitch, yaw + k * 22.5f, 0f);
                Vector3 fk = rk * Vector3.forward, rkR = rk * Vector3.right, uk = rk * Vector3.up;
                Vector3 eye = ground - fk * t;
                foreach (Vector3 p in points)
                {
                    Vector3 q = p - eye;
                    float z = Vector3.Dot(q, fk);
                    if (z <= nearClipPlane) return false;
                    if (Mathf.Abs(Vector3.Dot(q, rkR)) > limX * z || Mathf.Abs(Vector3.Dot(q, uk)) > limY * z) return false;
                }
            }
            return true;
        }

        if (keepWholeBaseInViewWhenRotating && !SafeForRotation(hi))
        {
            float far = farClipPlane;
            if (SafeForRotation(far))
            {
                float a = hi;
                for (int i = 0; i < 40; i++)
                {
                    float mid = (a + far) * 0.5f;
                    if (SafeForRotation(mid)) far = mid; else a = mid;
                }
                hi = far;
            }
        }

        if (!Pivot(hi, out Vector3 focusGround, out float focusDistance)) return false;
        focusPoint = new Vector2(focusGround.x, focusGround.z);
        frameSpan = 2f * focusDistance * tanV;
        return true;
    }

    /// <summary>
    /// View yaw that looks at a base from its front: the camera stands on the entrance side (BaseFoundation.FrontLocal,
    /// +Z by convention, rotated with the base) and looks back across the base. The initial yaw when the base has no
    /// usable front direction.
    /// </summary>
    private float FrontViewYaw(Transform root)
    {
        BaseFoundation foundation = root.GetComponentInChildren<BaseFoundation>(true);
        Vector3 frontLocal = foundation != null && foundation.FrontLocal.sqrMagnitude > 1e-6f ? foundation.FrontLocal : Vector3.forward;
        Transform frame = foundation != null ? foundation.transform : root;
        Vector3 front = Vector3.ProjectOnPlane(frame.TransformDirection(frontLocal), Vector3.up);
        if (front.sqrMagnitude < 1e-6f) return initialYaw;
        Vector3 look = -front.normalized;
        return Mathf.Atan2(look.x, look.z) * Mathf.Rad2Deg;
    }

    /// <summary>
    /// The complete footprint of a base, naval / rail hangars excluded:
    ///   - every enabled mesh renderer's own box (8 corners in its own orientation: buildings, walls, Flaks); a large,
    ///     round-plan part (the arena / air structure: both plan axes at least 40% of the base width and within 20% of
    ///     each other) is taken as the cylinder inscribed in its box (48 points on its bottom and top rims), because its
    ///     box corners stick out about 1.4x beyond the circular wall on the diagonals;
    ///   - every building slot's reserved footprint, including ALL 28 Flak positions whether built or not, from the
    ///     slot surface up to a Flak-height allowance, so later construction never leaves the startup view.
    /// </summary>
    private static void CollectFootprintPoints(Transform root, List<Vector3> points)
    {
        var renderers = new List<Renderer>();
        Bounds all = default;
        bool any = false;
        foreach (Renderer renderer in root.GetComponentsInChildren<Renderer>(false))
        {
            if (!renderer.enabled || !(renderer is MeshRenderer || renderer is SkinnedMeshRenderer)) continue;
            if (UnderHangar(renderer.transform, root)) continue;
            renderers.Add(renderer);
            if (any) all.Encapsulate(renderer.bounds); else { all = renderer.bounds; any = true; }
        }
        if (!any) return;
        float baseWidth = Mathf.Max(all.size.x, all.size.z);

        foreach (Renderer renderer in renderers)
        {
            Bounds lb = renderer.localBounds;
            Matrix4x4 m = renderer.transform.localToWorldMatrix;
            // The local axis closest to world up is the part's height axis; the other two span its plan.
            Vector3[] axes = { m.MultiplyVector(Vector3.right), m.MultiplyVector(Vector3.up), m.MultiplyVector(Vector3.forward) };
            int upAxis = 0;
            for (int a = 1; a < 3; a++) if (Mathf.Abs(axes[a].normalized.y) > Mathf.Abs(axes[upAxis].normalized.y)) upAxis = a;
            int a1 = (upAxis + 1) % 3, a2 = (upAxis + 2) % 3;
            float w1 = axes[a1].magnitude * lb.size[a1], w2 = axes[a2].magnitude * lb.size[a2];
            bool roundPlan = w1 >= 0.4f * baseWidth && w2 >= 0.4f * baseWidth && Mathf.Max(w1, w2) <= 1.2f * Mathf.Min(w1, w2);
            if (roundPlan)
            {
                const int Rim = 24;
                for (int k = 0; k < Rim; k++)
                {
                    float ang = k * Mathf.PI * 2f / Rim;
                    for (int h = 0; h < 2; h++)
                    {
                        Vector3 local = lb.center;
                        local[a1] += Mathf.Cos(ang) * lb.extents[a1];
                        local[a2] += Mathf.Sin(ang) * lb.extents[a2];
                        local[upAxis] = h == 0 ? lb.min[upAxis] : lb.max[upAxis];
                        points.Add(m.MultiplyPoint3x4(local));
                    }
                }
                continue;
            }

            for (int i = 0; i < 8; i++)
            {
                points.Add(m.MultiplyPoint3x4(new Vector3(
                    (i & 1) == 0 ? lb.min.x : lb.max.x, (i & 2) == 0 ? lb.min.y : lb.max.y, (i & 4) == 0 ? lb.min.z : lb.max.z)));
            }
        }

        foreach (BuildingSlot slot in root.GetComponentsInChildren<BuildingSlot>(true))
        {
            if (UnderHangar(slot.transform, root)) continue;
            Vector2 fp = slot.ReservedFootprint;
            float height = Mathf.Max(fp.x, fp.y) * 1.2f; // Flak-height allowance (slot units = base-root units)
            for (int i = 0; i < 8; i++)
            {
                points.Add(slot.transform.TransformPoint(new Vector3(
                    ((i & 1) == 0 ? -0.5f : 0.5f) * fp.x, (i & 2) == 0 ? 0f : height, ((i & 4) == 0 ? -0.5f : 0.5f) * fp.y)));
            }
        }
    }

    /// <summary>Intersects the camera ray through a screen point with a horizontal plane.</summary>
    private bool TryGroundPoint(Vector2 screenPoint, float planeY, out Vector3 point)
    {
        Ray ray = cam.ScreenPointToRay(screenPoint);
        if (Mathf.Abs(ray.direction.y) < 1e-4f)
        {
            point = default;
            return false;
        }
        float t = (planeY - ray.origin.y) / ray.direction.y;
        point = ray.origin + ray.direction * t;
        return true;
    }

    private float SampleTerrainHeight(Vector2 xz, float fallback)
    {
        if (worldGenerator != null && worldGenerator.IsGenerated &&
            worldGenerator.TrySampleGeneratedTerrain(xz.x, xz.y, out float height, out _))
        {
            return height;
        }
        return fallback;
    }

    private void ReadWorldBounds()
    {
        if (worldGenerator != null)
        {
            Bounds bounds = worldGenerator.PrototypeWorldBounds;
            if (bounds.size.x > 1f && bounds.size.z > 1f)
            {
                worldCenter = new Vector2(bounds.center.x, bounds.center.z);
                worldHalfX = bounds.extents.x;
                worldHalfZ = bounds.extents.z;
                return;
            }
        }
        worldCenter = Vector2.zero;
        worldHalfX = worldHalfZ = fallbackWorldHalfExtent;
    }

    private void ClampFocus()
    {
        focusXZ.x = Mathf.Clamp(focusXZ.x, worldCenter.x - worldHalfX, worldCenter.x + worldHalfX);
        focusXZ.y = Mathf.Clamp(focusXZ.y, worldCenter.y - worldHalfZ, worldCenter.y + worldHalfZ);
    }

    private float ClampSpan(float value)
    {
        return Mathf.Clamp(value, minSpan, Mathf.Max(minSpan, maxSpan));
    }

    /// <summary>
    /// Deterministic choice of the generated base nearest the world centre:
    /// each base is located by the bounds of its renderers excluding its naval
    /// or rail hangar (the GeneratedBase_ roots themselves sit at the origin).
    /// Ties resolve by name. Runs only on framing, never per frame.
    /// </summary>
    private Transform FindBaseNearestCenter(out Vector3 basePoint)
    {
        basePoint = default;
        if (baseSpawner == null) return null;
        Transform parent = baseSpawner.transform;
        Transform best = null;
        float bestDistance = float.MaxValue;
        for (int i = 0; i < parent.childCount; i++)
        {
            Transform root = parent.GetChild(i);
            if (!root.gameObject.activeInHierarchy ||
                !root.name.StartsWith(GeneratedBasePrefix, StringComparison.Ordinal)) continue;
            if (!TryGetBasePoint(root, out Vector3 point)) continue;
            float distance = (new Vector2(point.x, point.z) - worldCenter).sqrMagnitude;
            if (distance < bestDistance - 1e-6f ||
                (Mathf.Abs(distance - bestDistance) <= 1e-6f && best != null &&
                 string.CompareOrdinal(root.name, best.name) < 0))
            {
                best = root;
                bestDistance = distance;
                basePoint = point;
            }
        }
        return best;
    }

    /// <summary>Vertical world span that shows the whole box at the framing rotation, with the framing margin.</summary>
    private float SpanToFit(Bounds bounds)
    {
        Quaternion rotation = Quaternion.Euler(pitch, yaw, 0f);
        Vector3 right = rotation * Vector3.right, up = rotation * Vector3.up;
        float halfRight = 0f, halfUp = 0f;
        for (int i = 0; i < 8; i++)
        {
            Vector3 d = Vector3.Scale(bounds.extents, new Vector3((i & 1) == 0 ? -1f : 1f, (i & 2) == 0 ? -1f : 1f, (i & 4) == 0 ? -1f : 1f));
            halfRight = Mathf.Max(halfRight, Mathf.Abs(Vector3.Dot(d, right)));
            halfUp = Mathf.Max(halfUp, Mathf.Abs(Vector3.Dot(d, up)));
        }
        float aspect = Mathf.Max(0.1f, cam != null ? cam.aspect : 16f / 9f);
        return 2f * Mathf.Max(halfUp, halfRight / aspect) * homeBaseFramingMargin;
    }

    /// <summary>
    /// Focus point (on the terrain) whose view ray passes through <paramref name="worldPoint"/>, so that point
    /// appears in the centre of the screen even though it sits above the ground.
    /// </summary>
    private Vector2 FocusPointCentring(Vector3 worldPoint)
    {
        Vector3 forward = Quaternion.Euler(pitch, yaw, 0f) * Vector3.forward;
        Vector2 xz = new Vector2(worldPoint.x, worldPoint.z);
        for (int i = 0; i < 2; i++) // the ground height depends on the point found: refine once
        {
            float groundY = SampleTerrainHeight(xz, worldPoint.y);
            Vector3 p = worldPoint + forward * ((groundY - worldPoint.y) / forward.y);
            xz = new Vector2(p.x, p.z);
        }
        return xz;
    }

    /// <summary>World bounds of a base's enabled mesh renderers, excluding any naval or rail hangar.</summary>
    private static bool TryGetBaseBounds(Transform root, out Bounds bounds)
    {
        bounds = default;
        bool any = false;
        foreach (Renderer renderer in root.GetComponentsInChildren<Renderer>(false))
        {
            if (!renderer.enabled || !(renderer is MeshRenderer || renderer is SkinnedMeshRenderer)) continue;
            if (UnderHangar(renderer.transform, root)) continue;
            if (!any) { bounds = renderer.bounds; any = true; }
            else bounds.Encapsulate(renderer.bounds);
        }
        return any;
    }

    private static bool TryGetBasePoint(Transform root, out Vector3 point)
    {
        Renderer[] renderers = root.GetComponentsInChildren<Renderer>(false);
        bool any = false;
        Bounds bounds = default;
        foreach (Renderer renderer in renderers)
        {
            if (UnderHangar(renderer.transform, root)) continue;
            if (!any) { bounds = renderer.bounds; any = true; }
            else bounds.Encapsulate(renderer.bounds);
        }
        point = any ? bounds.center : default;
        return any;
    }

    private static bool UnderHangar(Transform t, Transform root)
    {
        for (Transform p = t; p != null && p != root; p = p.parent)
        {
            if (p.name.IndexOf("Hangar", StringComparison.Ordinal) >= 0) return true;
        }
        return false;
    }
}
