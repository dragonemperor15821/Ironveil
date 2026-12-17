using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

/// <summary>
/// Phase 3A (2026-12-16): decides how much rendering detail every base model, hangar, building, Flak and troop should get,
/// from its size on screen. OBSERVATION ONLY: it reads the camera, transforms and renderer flags and keeps its own
/// records. It never writes to a game object, renderer, mesh, material, collider or transform, and no other system reads
/// its results yet.
///
/// Created automatically once per Play session, like BaseConstructionBootstrap (no scene objects, no changes to other
/// scripts). It follows the registries the game already keeps:
///   bases      BaseRegistry events (added, removed, world regenerated)
///   buildings  BuildingSlot.OccupancyVersion (constructed, upgraded, demolished), then one comparison per slot
///   troops     UnitRegistry.Version
///
/// One LateUpdate for everything, after the camera controllers have moved the camera. A pass runs at most every
/// updateInterval seconds. Troops are re-checked in every pass; bases and buildings only when the camera, a priority or the
/// world changed, or every idleRefreshInterval seconds. Large passes and registrations are spread over several frames.
/// </summary>
[DisallowMultipleComponent]
[DefaultExecutionOrder(2000)]
[AddComponentMenu("")]
public sealed class AdaptiveRenderingManager : MonoBehaviour
{
    public const string HostName = "Adaptive Rendering Manager";
    private const float CameraSearchInterval = 1f;
    private const int SlotSweepBasesPerFrame = 64;

    /// <summary>Cost of the manager, in milliseconds.</summary>
    public struct Timing
    {
        /// <summary>Last complete pass, all its frames together, and the running average.</summary>
        public float lastPass, averagePass;
        /// <summary>All work in the last frame, registration included.</summary>
        public float lastFrame;
        /// <summary>Registering bases, buildings and troops: total since the start, and the most in one frame.</summary>
        public float registrationTotal, registrationPeakFrame;
        /// <summary>Frames, complete passes, and passes that included the bases.</summary>
        public int frames, passes, basePasses;
        /// <summary>All work since the start.</summary>
        public double total;
    }

    private readonly AdaptiveObjectSet set = new AdaptiveObjectSet();
    private readonly List<BaseInteractionTarget> targets = new List<BaseInteractionTarget>(400);
    private readonly List<BaseController> toRegister = new List<BaseController>(400); // the next one is last
    private readonly Plane[] planes = new Plane[6];
    private AdaptiveRenderingSettings settings;
    private AdaptiveRenderingOverlay overlay;

    private bool basesDirty = true;
    private int baseStamp;
    private int troopVersion = -1;
    private int slotVersion = -1, slotSweep = -1;

    private Camera view;
    private float nextCameraSearch;

    // the pass being worked on
    private bool running, withBases, basesChanged;
    private int nextBase;
    private AdaptiveView pose, lastBasePose;
    private float nextPass, nextIdleRefresh;
    private float passMs;
    private AdaptiveCounts baseWork = new AdaptiveCounts(), baseDone = new AdaptiveCounts();
    private readonly AdaptiveCounts troopDone = new AdaptiveCounts(), published = new AdaptiveCounts();
    private Timing timing;

    public static AdaptiveRenderingManager Instance { get; private set; }

    public AdaptiveObjectSet Objects => set;
    /// <summary>Result of the last complete pass.</summary>
    public AdaptiveCounts Counts => published;
    public Timing Cost => timing;
    /// <summary>The camera pose of the last pass.</summary>
    public AdaptiveView LastView => pose;
    public bool HasResults => timing.passes > 0;
    /// <summary>Bases still waiting to be measured.</summary>
    public int PendingBases => toRegister.Count;
    public AdaptiveRenderingOverlay Overlay => overlay;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetForPlaySession() => Instance = null;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void CreateForPlaySession()
    {
        if (Instance != null) return;
        var host = new GameObject(HostName);
        DontDestroyOnLoad(host);
        host.AddComponent<AdaptiveRenderingManager>();
    }

    private void Awake()
    {
        if (Instance != null && Instance != this) { Destroy(this); return; }
        Instance = this;
        settings = AdaptiveRenderingSettings.Current;
    }

    private void OnEnable()
    {
        BaseRegistry.Registered += OnBaseRegistered;
        BaseRegistry.Unregistered += OnBaseUnregistered;
        basesDirty = true;
    }

    private void OnDisable()
    {
        BaseRegistry.Registered -= OnBaseRegistered;
        BaseRegistry.Unregistered -= OnBaseUnregistered;
    }

    private void OnDestroy()
    {
        if (Instance == this) Instance = null;
    }

    private void OnBaseRegistered(BaseInteractionTarget target) => basesDirty = true;
    private void OnBaseUnregistered(string id) => basesDirty = true;

    private void LateUpdate()
    {
        HandleOverlayKey();
        if (!settings.observe) return;
        long start = Stopwatch.GetTimestamp();
        if (FollowWorld())
        {
            float ms = Milliseconds(start);
            timing.registrationTotal += ms;
            timing.registrationPeakFrame = Mathf.Max(timing.registrationPeakFrame, ms);
        }

        long passStart = Stopwatch.GetTimestamp();
        if (running || (Time.unscaledTime >= nextPass && BeginPass())) ContinuePass(passStart);
        timing.lastFrame = Milliseconds(start);
        timing.total += timing.lastFrame;
        timing.frames++;
    }

    private static float Milliseconds(long since) => (float)((Stopwatch.GetTimestamp() - since) * 1000.0 / Stopwatch.Frequency);

    // ---- following the game's registries

    /// <summary>Brings the registered objects up to date. Returns true when something was added or removed.</summary>
    private bool FollowWorld()
    {
        bool changed = false;
        if (basesDirty)
        {
            basesDirty = false;
            changed = true;
            CompareBases();
            OnBaseListChanged();
        }

        for (int n = 0; toRegister.Count > 0 && n < settings.maxBasesRegisteredPerFrame; n++)
        {
            int next = toRegister.Count - 1;
            AdaptiveBase b = set.AddBase(toRegister[next]);
            toRegister.RemoveAt(next);
            if (b != null) b.seen = baseStamp;
            changed = true;
            OnBaseListChanged();
        }

        if (slotSweep < 0 && slotVersion != BuildingSlot.OccupancyVersion)
        {
            slotVersion = BuildingSlot.OccupancyVersion;
            slotSweep = 0;
        }

        for (int n = 0; slotSweep >= 0 && n < SlotSweepBasesPerFrame; n++)
        {
            if (slotSweep >= set.Bases.Count) { slotSweep = -1; break; }
            if (!set.SyncBuildings(set.Bases[slotSweep++])) continue;
            changed = true;
            basesChanged = true;
        }

        if (troopVersion != UnitRegistry.Version)
        {
            troopVersion = UnitRegistry.Version;
            set.SyncTroops(UnitRegistry.All);
            changed = true;
        }

        return changed;
    }

    /// <summary>Drops the bases that are gone and queues the new ones.</summary>
    private void CompareBases()
    {
        BaseRegistry.GetAll(targets);
        baseStamp++;
        toRegister.Clear();
        for (int i = 0; i < targets.Count; i++)
        {
            BaseController c = targets[i].Context.Controller;
            if (set.TryGet(c, out AdaptiveBase known)) known.seen = baseStamp;
            else if (c != null) toRegister.Add(c);
        }

        toRegister.Reverse();
        targets.Clear();
        for (int i = set.Bases.Count - 1; i >= 0; i--) if (set.Bases[i].seen != baseStamp) set.RemoveBase(set.Bases[i]);
    }

    /// <summary>Anything half-way through the list of bases starts again.</summary>
    private void OnBaseListChanged()
    {
        basesChanged = true;
        if (withBases) running = false;
        if (slotSweep > 0) slotSweep = 0;
    }

    // ---- classification passes

    private bool BeginPass()
    {
        Camera cam = FindView();
        if (cam == null || cam.pixelHeight <= 0) return false;
        float now = Time.unscaledTime;
        nextPass = now + settings.updateInterval;
        pose = AdaptiveView.Capture(cam, planes);
        bool prioritiesChanged = UpdateBasePriorities();
        withBases = basesChanged || prioritiesChanged || now >= nextIdleRefresh || !pose.SameAs(lastBasePose);
        if (withBases)
        {
            basesChanged = false;
            lastBasePose = pose;
            nextIdleRefresh = now + settings.idleRefreshInterval;
            baseWork.Clear();
            nextBase = 0;
        }

        passMs = 0f;
        running = true;
        return true;
    }

    private void ContinuePass(long since)
    {
        if (withBases)
        {
            IReadOnlyList<AdaptiveBase> bases = set.Bases;
            int budget = settings.maxObjectsPerFrame;
            while (nextBase < bases.Count && budget > 0)
            {
                AdaptiveBase b = bases[nextBase++];
                set.Classify(b, pose, settings, baseWork);
                budget -= b.objects.Count;
            }

            if (nextBase < bases.Count) { passMs += Milliseconds(since); return; }
            (baseDone, baseWork) = (baseWork, baseDone);
            withBases = false;
            timing.basePasses++;
        }

        IReadOnlyList<AdaptiveObject> troops = set.Troops;
        troopDone.Clear();
        for (int i = 0; i < troops.Count; i++) set.ClassifyTroop(troops[i], pose, settings, troopDone);

        published.Clear();
        published.Add(baseDone);
        published.Add(troopDone);
        running = false;
        passMs += Milliseconds(since);
        timing.lastPass = passMs;
        timing.averagePass = timing.passes == 0 ? passMs : Mathf.Lerp(timing.averagePass, passMs, 0.05f);
        timing.passes++;
    }

    /// <summary>Home Base, hovered or opened base, bases in combat. Returns true when any base's priority changed.</summary>
    private bool UpdateBasePriorities()
    {
        BaseHoverController hover = BaseHoverController.Instance;
        BaseMenuController menu = BaseMenuController.Instance;
        if (hover != null && hover.CurrentHover != null) Mark(hover.CurrentHover.Controller, AdaptivePriority.Hovered);
        if (menu != null && menu.SelectedContext != null) Mark(menu.SelectedContext.Controller, AdaptivePriority.Hovered);
        Mark(PlayerHomeBase.Current, AdaptivePriority.HomeBase);

        // In combat: a troop is ordered against the base or aims at one of its Flaks, or its Flaks have fired recently.
        BaseController last = null;
        IReadOnlyList<AdaptiveObject> troops = set.Troops;
        for (int i = 0; i < troops.Count; i++)
        {
            UnitWeapon w = troops[i].Unit != null ? troops[i].Unit.Weapon : null;
            if (w == null) continue;
            BaseController c = w.ForcedBase != null ? w.ForcedBase.Controller : w.FlakTarget != null ? w.FlakTarget.Base : null;
            if (ReferenceEquals(c, last)) continue;
            last = c;
            Mark(c, AdaptivePriority.Combat);
        }

        bool reveals = CombatReveal.ActiveCount > 0, changed = false;
        IReadOnlyList<AdaptiveBase> bases = set.Bases;
        for (int i = 0; i < bases.Count; i++)
        {
            AdaptiveBase b = bases[i];
            if (reveals && CombatReveal.IsRevealing(b.Controller)) b.nextPriority |= AdaptivePriority.Combat;
            if (b.priority != b.nextPriority) { b.priority = b.nextPriority; changed = true; }
            b.nextPriority = AdaptivePriority.None;
        }

        return changed;
    }

    private void Mark(BaseController controller, AdaptivePriority reason)
    {
        if (set.TryGet(controller, out AdaptiveBase b)) b.nextPriority |= reason;
    }

    private Camera FindView()
    {
        if (view != null && view.isActiveAndEnabled) return view;
        if (Time.unscaledTime < nextCameraSearch) return null;
        nextCameraSearch = Time.unscaledTime + CameraSearchInterval;
        view = Camera.main;
        return view;
    }

    // ---- diagnostics

    /// <summary>Shows or removes the diagnostic overlay. While it is off, no overlay component exists.</summary>
    public void SetOverlay(AdaptiveRenderingOverlay.Mode mode)
    {
        if (mode == AdaptiveRenderingOverlay.Mode.Off)
        {
            if (overlay != null) Destroy(overlay);
            overlay = null;
            return;
        }

        if (overlay == null) overlay = gameObject.AddComponent<AdaptiveRenderingOverlay>();
        overlay.Show(this, mode);
    }

    private void HandleOverlayKey()
    {
#if ENABLE_INPUT_SYSTEM
        Keyboard keyboard = Keyboard.current;
        if (keyboard == null || !keyboard.f9Key.wasPressedThisFrame) return;
        if (!settings.overlayInReleaseBuilds && !Application.isEditor && !UnityEngine.Debug.isDebugBuild) return;
        AdaptiveRenderingOverlay.Mode now = overlay != null ? overlay.Current : AdaptiveRenderingOverlay.Mode.Off;
        SetOverlay(now == AdaptiveRenderingOverlay.Mode.Boxes ? AdaptiveRenderingOverlay.Mode.Off : now + 1);
#endif
    }
}
