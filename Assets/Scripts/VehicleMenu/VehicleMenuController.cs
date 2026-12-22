using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

/// <summary>
/// Vehicle production menu (phase 1): the shared hover state of every hangar. One instance per Play session, created
/// without scene changes; independent of troop production.
///
/// Rules: the pointer on a hangar opens its menu at once; on the hangar or the menu it stays; on another hangar it
/// switches directly (the panel is never hidden in between); over neither it closes after a short grace that only covers
/// crossing from the hangar to the menu. A pressed mouse button or a camera moving under the pointer never opens one.
///
/// Runs in LateUpdate after both camera controllers and before BaseHoverController (1000), so the base menu yields to the
/// hangar in the same frame and the two menus are never shown together.
/// </summary>
[DisallowMultipleComponent]
[DefaultExecutionOrder(990)]
[AddComponentMenu("")]
public sealed class VehicleMenuController : MonoBehaviour
{
    /// <summary>One frame of pointer input.</summary>
    public struct Pointer
    {
        public bool valid;
        public Vector2 position;
        public bool overUI;
        public bool pressed;
    }

    private readonly List<VehicleFacility> facilities = new List<VehicleFacility>(256);
    private readonly List<BaseInteractionTarget> scan = new List<BaseInteractionTarget>(512);
    private VehicleMenuConfig config;
    private VehicleMenuView view;
    private BaseHoverController baseHover;
    private bool subscribed;
    private float outside;
    private Camera lastCamera;
    private Matrix4x4 lastView;

    public static VehicleMenuController Instance { get; private set; }

    /// <summary>The hangar whose menu is shown, or null.</summary>
    public VehicleFacility Current { get; private set; }
    /// <summary>The hangar directly under the pointer, or null.</summary>
    public VehicleFacility Hovered { get; private set; }
    public bool IsOpen => Current != null;
    public VehicleMenuView View => view;
    /// <summary>Content of the aircraft hangars' menu.</summary>
    public AircraftProductionMenu Aircraft { get; private set; }
    public IReadOnlyList<VehicleFacility> Facilities => facilities;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetForPlaySession() => Instance = null;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void CreateForPlaySession()
    {
        if (Instance != null) return;
        var host = new GameObject("Vehicle Menu");
        DontDestroyOnLoad(host);
        host.AddComponent<VehicleMenuController>();
    }

    private void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }

        Instance = this;
        Initialize(Resources.Load<VehicleMenuConfig>(VehicleMenuConfig.ResourcePath), BaseHoverController.Instance);
    }

    /// <summary>Builds the view and adds hangar colliders to every registered base, now and later. Idempotent.</summary>
    public void Initialize(VehicleMenuConfig newConfig, BaseHoverController hover)
    {
        baseHover = hover;
        if (config == null)
        {
            config = newConfig;
            if (config == null)
            {
                Debug.LogError($"VehicleMenuController: Resources/{VehicleMenuConfig.ResourcePath} is missing; hangar menus are off.", this);
                return;
            }

            view = gameObject.AddComponent<VehicleMenuView>();
            view.Build(config);
            Aircraft = gameObject.AddComponent<AircraftProductionMenu>();
            Aircraft.Build(view, AircraftCatalog.Load());
        }

        Subscribe();
    }

    private void OnEnable()
    {
        if (config != null) Subscribe();
    }

    private void Subscribe()
    {
        if (subscribed) return;
        subscribed = true;
        BaseRegistry.Registered += OnBaseRegistered;
        BaseRegistry.GetAll(scan);
        foreach (BaseInteractionTarget b in scan) OnBaseRegistered(b);
        scan.Clear();
    }

    private void OnDisable() => Shutdown();

    /// <summary>Closes the menu, releases the base menu and stops listening. OnEnable starts again.</summary>
    public void Shutdown()
    {
        Close();
        Hovered = null;
        if (baseHover != null) baseHover.ExternalBlock = false;
        if (!subscribed) return;
        BaseRegistry.Registered -= OnBaseRegistered;
        subscribed = false;
    }

    private void OnDestroy()
    {
        if (Instance == this) Instance = null;
    }

    private void OnBaseRegistered(BaseInteractionTarget target)
    {
        facilities.RemoveAll(f => f == null); // bases of a replaced world
        VehicleFacility.Attach(target, config, facilities);
    }

    private void LateUpdate()
    {
        if (baseHover == null) baseHover = BaseHoverController.Instance;
        Tick(Time.unscaledDeltaTime, baseHover != null ? baseHover.ResolveCamera() : Camera.main, ReadPointer());
    }

    private static Pointer ReadPointer()
    {
        Pointer p = default;
#if ENABLE_INPUT_SYSTEM
        Mouse mouse = Mouse.current;
        if (mouse != null)
        {
            p.valid = true;
            p.position = mouse.position.ReadValue();
            p.pressed = mouse.leftButton.isPressed || mouse.rightButton.isPressed || mouse.middleButton.isPressed;
        }
#endif
        p.overUI = EventSystem.current != null && EventSystem.current.IsPointerOverGameObject();
        return p;
    }

    /// <summary>One step. LateUpdate calls it with live input; tests with synthetic input.</summary>
    public void Tick(float deltaTime, Camera cam, Pointer pointer)
    {
        if (view == null) return;
        bool camReady = cam != null && cam.isActiveAndEnabled;
        Matrix4x4 viewNow = camReady ? cam.projectionMatrix * cam.worldToCameraMatrix : Matrix4x4.identity;
        bool viewMoved = cam == lastCamera && viewNow != lastView;
        lastCamera = cam;
        lastView = viewNow;

        // Destroyed, disabled, or no longer the player's.
        if (!ReferenceEquals(Current, null) && (Current == null || !Current.IsAvailable)) Close();

        BaseMenuController baseMenu = BaseMenuController.Instance;
        bool baseWindowDocked = baseMenu != null && baseMenu.IsMenuVisible && baseMenu.KeepOpen;
        bool overMenu = pointer.valid && IsOpen && view.ContainsScreenPoint(pointer.position);
        Hovered = pointer.valid && !pointer.overUI && !overMenu && !baseWindowDocked && camReady && cam.pixelRect.Contains(pointer.position)
            ? VehicleFacilityPicker.Pick(facilities, cam.ScreenPointToRay(pointer.position), cam.farClipPlane)
            : null;

        if (Hovered != null && Hovered != Current && !pointer.pressed && !viewMoved)
        {
            Current = Hovered;
            if (baseMenu != null && baseMenu.IsMenuVisible) baseMenu.CloseImmediately();
        }

        if (IsOpen)
        {
            if (overMenu || Hovered == Current) outside = 0f;
            else if ((outside += Mathf.Max(0f, deltaTime)) > config.exitGrace) Close();
        }

        if (IsOpen && !view.Show(Current, camReady ? cam : null)) Close(); // off screen
        Aircraft.Refresh(Current, pointer.valid ? pointer.position : (Vector2?)null);
        if (baseHover != null) baseHover.ExternalBlock = IsOpen || Hovered != null;
    }

    public void Close()
    {
        Current = null;
        outside = 0f;
        if (view != null) view.Hide();
        if (Aircraft != null) Aircraft.Refresh(null, null);
    }
}
