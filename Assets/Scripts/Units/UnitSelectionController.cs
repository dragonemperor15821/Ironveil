using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

/// <summary>
/// Player selection and orders for units (RTS controls; follows the Base Management Menu's input conventions):
///   - GROUPS ARE THE UNIT OF COMMAND (2026-12-03): a LEFT click (released within <see cref="DragThresholdPixels"/> of
///     the press, like BasePointerGesture) on one of the player's Ready troops selects its whole troop GROUP (Shift
///     adds); a troop without a group is selected on its own. A left click elsewhere clears the selection. A double
///     click does the same as a click. A selected group shows ONE indicator (GroupSelectionIndicator: an outline round
///     its members and its label) instead of a ring per vehicle;
///   - a LEFT DRAG (beyond the threshold) draws a selection rectangle and selects the groups of every Ready player
///     troop whose position lies inside it, of any type (Shift adds); enemy and neutral units are never selected. The camera no
///     longer pans with the left button, and the Base Management Menu never opens during a drag (its gesture sees the
///     drag), so the two do not compete;
///   - a RIGHT click (same threshold, so a camera right-drag never issues an order) on the ground sends the selection
///     there: ONE move order per group, which marches as a formation along one shared route (GroupMovement; blocks
///     from GroupFormation); a short order behind the group reverses it into place; on a hostile unit it orders an
///     attack (each vehicle engages individually);
///   - presses that start over UI (the menu, the HUD, the World Actions bar) are ignored, by both buttons.
/// Picking uses the units' trigger colliders; ground points come from the terrain colliders. Lives on the
/// UnitSystemDriver host; input is read once per frame here, never per unit.
/// </summary>
[DisallowMultipleComponent]
[AddComponentMenu("")]
public sealed class UnitSelectionController : MonoBehaviour
{
    public const float DragThresholdPixels = 4f;

    private static UnitSelectionController instance;
    private static readonly RaycastHit[] hits = new RaycastHit[32];

    private readonly List<GroundUnit> selected = new List<GroundUnit>(16);

    private readonly List<GroupFormation.Assignment> plan = new List<GroupFormation.Assignment>(32);
    private readonly List<TroopGroups.Group> selectedGroups = new List<TroopGroups.Group>(8);
    private static readonly List<GroundUnit> scratch = new List<GroundUnit>(32);

    private bool leftDown, rightDown, leftOverUI, rightOverUI, boxDragging;
    private Vector2 leftPress, rightPress, pointer;

    private Canvas boxCanvas;
    private RectTransform boxRect;

    /// <summary>Seconds of the former double-click group selection (a single click now selects the group).</summary>
    public const float DoubleClickSeconds = 0.35f;

    /// <summary>One frame of pointer input (live mouse in Update; tests pass synthetic samples to <see cref="ProcessPointer"/>).</summary>
    public struct PointerSample
    {
        public Vector2 position;
        public bool left;
        public bool right;
        public bool overUI;
        public bool additive;
    }

    /// <summary>True while a left drag draws the selection rectangle.</summary>
    public bool IsBoxSelecting => boxDragging;

    /// <summary>The rectangle being dragged, in screen pixels (bottom-left origin); empty when not dragging.</summary>
    public Rect SelectionBox => boxDragging ? ScreenRect(leftPress, pointer) : default;

    /// <summary>The on-screen rectangle drawn while dragging (created on the first drag).</summary>
    public RectTransform SelectionBoxVisual => boxRect;

    /// <summary>TEST HOOK: when false, live mouse input is ignored (tests call the Handle* methods).</summary>
    public static bool AutoInput = true;

    public static UnitSelectionController Instance => instance;
    public IReadOnlyList<GroundUnit> Selected => selected;

    /// <summary>Raised after the selection changed.</summary>
    public event Action<UnitSelectionController> SelectionChanged;
    /// <summary>Raised for every accepted order: (unit, destination or target position).</summary>
    public event Action<GroundUnit, Vector3> OrderIssued;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetForPlaySession()
    {
        instance = null;
        AutoInput = true;
    }

    private void Awake()
    {
        if (instance != null && instance != this) { Destroy(this); return; }
        instance = this;
        EnsureIndicator(); // group labels show from the start, before anything is selected
    }

    private void OnDestroy()
    {
        if (instance == this) instance = null;
    }

    internal static void NotifyRemoved(GroundUnit unit)
    {
        if (instance == null || unit == null) return;
        if (instance.selected.Remove(unit)) instance.SelectionChanged?.Invoke(instance);
    }

    private void Update()
    {
        if (!AutoInput) return;
#if ENABLE_INPUT_SYSTEM
        Mouse mouse = Mouse.current;
        if (mouse == null) return;
        ProcessPointer(Camera.main, new PointerSample
        {
            position = mouse.position.ReadValue(),
            left = mouse.leftButton.isPressed,
            right = mouse.rightButton.isPressed,
            overUI = EventSystem.current != null && EventSystem.current.IsPointerOverGameObject(),
            additive = Keyboard.current != null && (Keyboard.current.leftShiftKey.isPressed || Keyboard.current.rightShiftKey.isPressed),
        });
#endif
    }

    /// <summary>
    /// One frame of pointer input: left click / double click / drag box, right click order. Update feeds the live mouse;
    /// play-mode tests feed synthetic frames, so they exercise exactly the gameplay input path (thresholds, UI exclusion,
    /// the drawn rectangle).
    /// </summary>
    public void ProcessPointer(Camera cam, PointerSample sample)
    {
        pointer = sample.position;
        float threshold2 = DragThresholdPixels * DragThresholdPixels;

        if (sample.left && !leftDown) { leftPress = sample.position; leftOverUI = sample.overUI; boxDragging = false; }
        if (sample.left && leftDown && !leftOverUI && !boxDragging && (sample.position - leftPress).sqrMagnitude >= threshold2)
            boxDragging = true;
        if (!sample.left && leftDown && !leftOverUI)
        {
            if (boxDragging) HandleBoxSelect(cam, leftPress, sample.position, sample.additive);
            else if ((sample.position - leftPress).sqrMagnitude < threshold2) HandlePrimaryClick(cam, leftPress, sample.additive);
        }

        if (!sample.left) boxDragging = false;
        UpdateBoxVisual();

        if (sample.right && !rightDown) { rightPress = sample.position; rightOverUI = sample.overUI; }
        if (!sample.right && rightDown && !rightOverUI && (sample.position - rightPress).sqrMagnitude < threshold2)
            HandleSecondaryClick(cam, rightPress);
        leftDown = sample.left;
        rightDown = sample.right;
    }

    // ------------------------------------------------------------------ selection

    /// <summary>
    /// Left click at a screen position. Returns the unit clicked, or null (selection cleared unless additive). A troop
    /// in a group selects its whole group (one logical selection); an ungrouped troop is selected alone.
    /// </summary>
    public GroundUnit HandlePrimaryClick(Camera cam, Vector2 screen, bool additive = false)
    {
        GroundUnit unit = Pick(cam, screen);
        // APC capture (2026-12-12): with an APC selected, a click DIRECTLY on a base the player does not own is the
        // capture order (accepted only for a neutral base); the selection stays.
        if (unit == null && !additive && TryCommandCapture(cam, screen)) return null;
        if (unit != null && unit.IsSelectable && unit.OwnerId == BaseController.PlayerOwnerId)
        {
            TroopGroups.Group group = TroopGroups.GroupOf(unit);
            if (group != null)
            {
                SelectGroup(group, additive);
                return unit;
            }

            if (AircraftGroups.GroupOf(unit) != null) { Select(unit, additive); return unit; }

            if (!additive) ClearSelection(false);
            Add(unit);
            SelectionChanged?.Invoke(this);
            return unit;
        }

        if (!additive && selected.Count > 0)
        {
            ClearSelection(true);
        }

        return null;
    }

    /// <summary>Selects <paramref name="unit"/>: its whole group when it has one, otherwise the unit alone.</summary>
    public void Select(GroundUnit unit, bool additive = false)
    {
        if (unit == null || !unit.IsSelectable || unit.OwnerId != BaseController.PlayerOwnerId) return;
        TroopGroups.Group group = TroopGroups.GroupOf(unit);
        if (group != null) { SelectGroup(group, additive); return; }
        if (!additive) ClearSelection(false);
        AircraftGroups.Group flight = AircraftGroups.GroupOf(unit);
        if (flight != null) AddMembers(flight.Members); // an aircraft selects its whole aircraft group
        else Add(unit);
        SelectionChanged?.Invoke(this);
    }

    /// <summary>The distinct groups in the selection, in group-number order (ungrouped troops are not listed).</summary>
    public IReadOnlyList<TroopGroups.Group> SelectedGroups
    {
        get
        {
            selectedGroups.Clear();
            for (int i = 0; i < selected.Count; i++)
            {
                TroopGroups.Group g = TroopGroups.GroupOf(selected[i]);
                if (g != null && !selectedGroups.Contains(g)) selectedGroups.Add(g);
            }

            selectedGroups.Sort((a, b) => a.Number.CompareTo(b.Number));
            return selectedGroups;
        }
    }

    /// <summary>Selects every Ready member of <paramref name="group"/> (Shift adds to the selection).</summary>
    public void SelectGroup(TroopGroups.Group group, bool additive = false)
    {
        if (group == null) return;
        if (!additive) ClearSelection(false);
        for (int i = 0; i < group.Members.Count; i++)
        {
            GroundUnit u = group.Members[i];
            if (u != null && u.IsSelectable && u.OwnerId == BaseController.PlayerOwnerId) Add(u);
        }

        SelectionChanged?.Invoke(this);
    }

    /// <summary>
    /// Rectangle selection between two screen points: every Ready player troop whose position projects inside it (in
    /// front of the camera), any type. Without Shift it replaces the selection (an empty rectangle clears it). Returns
    /// how many units the rectangle selected.
    /// </summary>
    public int HandleBoxSelect(Camera cam, Vector2 a, Vector2 b, bool additive = false)
    {
        if (cam == null) return 0;
        Rect box = ScreenRect(a, b);
        scratch.Clear();
        IReadOnlyList<GroundUnit> all = UnitRegistry.All;
        for (int i = 0; i < all.Count; i++)
        {
            GroundUnit u = all[i];
            if (u == null || !u.IsSelectable || u.OwnerId != BaseController.PlayerOwnerId) continue;
            Vector3 sp = cam.WorldToScreenPoint(u.Flight != null ? u.BodyPoint : u.transform.position);
            if (sp.z > 0f && box.Contains(new Vector2(sp.x, sp.y))) scratch.Add(u);
        }

        if (!additive) ClearSelection(false);
        int before = selected.Count;
        for (int i = 0; i < scratch.Count; i++)
        {
            // A group is selected as a whole: every Ready member of a group touched by the rectangle.
            TroopGroups.Group g = TroopGroups.GroupOf(scratch[i]);
            if (g == null)
            {
                AircraftGroups.Group flight = AircraftGroups.GroupOf(scratch[i]);
                if (flight != null) AddMembers(flight.Members);
                else Add(scratch[i]);
                continue;
            }

            for (int k = 0; k < g.Members.Count; k++)
            {
                GroundUnit m = g.Members[k];
                if (m != null && m.IsSelectable && m.OwnerId == BaseController.PlayerOwnerId) Add(m);
            }
        }

        int n = selected.Count - (additive ? before : 0);
        scratch.Clear();
        SelectionChanged?.Invoke(this);
        return n;
    }

    private static Rect ScreenRect(Vector2 a, Vector2 b) => Rect.MinMaxRect(Mathf.Min(a.x, b.x), Mathf.Min(a.y, b.y), Mathf.Max(a.x, b.x), Mathf.Max(a.y, b.y));

    public void ClearSelection() => ClearSelection(true);

    private void ClearSelection(bool notify)
    {
        for (int i = 0; i < selected.Count; i++) if (selected[i] != null) selected[i].SetSelected(false);
        selected.Clear();
        if (notify) SelectionChanged?.Invoke(this);
    }

    private void AddMembers(IReadOnlyList<GroundUnit> members)
    {
        for (int i = 0; i < members.Count; i++)
        {
            GroundUnit u = members[i];
            if (u != null && u.IsSelectable && u.OwnerId == BaseController.PlayerOwnerId) Add(u);
        }
    }

    private readonly List<GroundUnit> troops = new List<GroundUnit>(64);
    private readonly List<GroundUnit> aircraft = new List<GroundUnit>(16);

    /// <summary>The selected troops; the selected aircraft go to <see cref="aircraft"/> (they never enter a troop formation).</summary>
    private IReadOnlyList<GroundUnit> SplitAircraft()
    {
        aircraft.Clear();
        for (int i = 0; i < selected.Count; i++) if (selected[i].Mover.IsAirborne) aircraft.Add(selected[i]);
        if (aircraft.Count == 0) return selected;
        troops.Clear();
        for (int i = 0; i < selected.Count; i++) if (!selected[i].Mover.IsAirborne) troops.Add(selected[i]);
        return troops;
    }

    private void Add(GroundUnit unit)
    {
        if (selected.Contains(unit)) return;
        selected.Add(unit);
        // A grouped troop is shown by its group's single indicator; only an ungrouped troop draws its own ring.
        unit.SetSelected(true, TroopGroups.GroupOf(unit) == null);
        EnsureIndicator();
    }

    /// <summary>
    /// The group indicators: always-visible group labels and the selected groups' green areas. Created with the
    /// controller (2026-12-10; it used to appear only with the first selection, so no labels showed before one).
    /// </summary>
    public GroupSelectionIndicator Indicator
    {
        get { EnsureIndicator(); return indicator; }
    }

    private GroupSelectionIndicator indicator;

    private void EnsureIndicator()
    {
        if (indicator != null) return;
        indicator = GetComponent<GroupSelectionIndicator>();
        if (indicator == null) indicator = gameObject.AddComponent<GroupSelectionIndicator>();
        indicator.Bind(this);
    }

    // ------------------------------------------------------------------ orders

    /// <summary>Right click: attack a hostile unit under the cursor, else a hostile base's Flaks, otherwise move to the ground point. True when an order was given.</summary>
    public bool HandleSecondaryClick(Camera cam, Vector2 screen)
    {
        Prune();
        if (selected.Count == 0 || cam == null) return false;
        GroundUnit picked = Pick(cam, screen);
        if (picked != null && UnitCombatRules.IsHostile(BaseController.PlayerOwnerId, picked.OwnerId))
        {
            bool any = false;
            foreach (GroundUnit u in selected)
                if (u.CommandAttack(picked)) { any = true; OrderIssued?.Invoke(u, picked.transform.position); }
            return any;
        }

        // APC capture: the selected APCs take a click directly on a base they could capture as their capture order
        // (refused, with the notification, unless the base is neutral). Other selected troops still attack a defended
        // hostile base below.
        bool captureOrder = TryCommandCapture(cam, screen);

        // A right click ON a hostile base's actual structures (BaseClickTest: its meshes, not the oversized base-menu
        // hover region) is an attack order on the base's Flaks; anywhere else - including open ground right next to a
        // base - is an ordinary ground move. A base click no troop can carry out issues nothing (never a move instead).
        BaseCombatState enemyBase = PickHostileBase(cam, screen);
        if (enemyBase != null) return CommandAttackBase(enemyBase) || captureOrder;
        if (captureOrder) return true;

        return TryGroundPoint(cam, screen, out Vector3 point) && CommandMove(point);
    }

    /// <summary>Result of the last capture order per click (tests): Accepted when at least one APC took it.</summary>
    public CaptureOrderResult LastCaptureResult { get; private set; } = CaptureOrderResult.NotAnApc;

    /// <summary>
    /// APC capture order from a click: when the selection holds an APC and the click hits a base the player does not own
    /// (BaseClickTest: its actual structures, no radius), every selected APC is ordered to capture it. True when the
    /// click was such a capture click (accepted or refused), so it never also becomes a move order.
    /// </summary>
    public bool TryCommandCapture(Camera cam, Vector2 screen)
    {
        Prune();
        if (cam == null || !HasSelectedApc()) return false;
        BaseController b = BaseClickTest.PickNonPlayerBase(cam.ScreenPointToRay(screen));
        if (b == null) return false;
        CommandCapture(b);
        return true;
    }

    private bool HasSelectedApc()
    {
        foreach (GroundUnit u in selected) if (ConquestCapture.IsApc(u)) return true;
        return false;
    }

    /// <summary>
    /// Orders every selected APC to capture <paramref name="b"/> (ConquestCapture.Order). A base that is not neutral is
    /// refused for all of them with ONE notification ("It can only capture neutral base"). Returns the overall result.
    /// </summary>
    public CaptureOrderResult CommandCapture(BaseController b)
    {
        Prune();
        CaptureOrderResult result = CaptureOrderResult.NotAnApc;
        bool notified = false;
        foreach (GroundUnit u in new List<GroundUnit>(selected))
        {
            if (!ConquestCapture.IsApc(u)) continue;
            CaptureOrderResult r = ConquestCapture.Order(u, b, !notified);
            if (r == CaptureOrderResult.NotNeutral) notified = true;
            if (r == CaptureOrderResult.Accepted) { result = r; OrderIssued?.Invoke(u, b.transform.position); }
            else if (result != CaptureOrderResult.Accepted) result = r;
        }

        LastCaptureResult = result;
        return result;
    }

    /// <summary>
    /// Attack order on a hostile base: every selected GROUP attacks as one formation (GroupBaseAttack - shape kept, front
    /// row stops at the group's weapon range, groups side by side). Troops that cannot damage Flaks are not ordered; a
    /// group with no valid formation position is reported (GroupBaseAttack.LastFailures), never sent vehicle by vehicle.
    /// True when at least one troop was ordered.
    /// </summary>
    public bool CommandAttackBase(BaseCombatState enemyBase)
    {
        Prune();
        if (enemyBase == null || selected.Count == 0) return false;
        IReadOnlyList<GroundUnit> ground = SplitAircraft();
        bool flying = false;
        foreach (GroundUnit u in aircraft)
            if (u.CommandAttackBase(enemyBase)) { flying = true; OrderIssued?.Invoke(u, enemyBase.transform.position); }
        if (ground.Count == 0 || GroupBaseAttack.Begin(ground, enemyBase) == 0) return flying;
        foreach (GroundUnit u in ground)
            if (u != null && u.HoldsFormationAttack && u.Weapon.ForcedBase == enemyBase) OrderIssued?.Invoke(u, enemyBase.transform.position);
        return true;
    }

    /// <summary>The combat state of the hostile (to the player) base whose actual structures are under a screen position, or null.</summary>
    public static BaseCombatState PickHostileBase(Camera cam, Vector2 screen) =>
        cam != null ? BaseClickTest.PickHostileBase(cam.ScreenPointToRay(screen)) : null;

    /// <summary>
    /// Sends the selection to <paramref name="destination"/>: GroupFormation lays out one block per troop group, side by
    /// side across the direction of travel, and GroupMovement marches each group as ONE formation along one shared
    /// route (a moving leader, fixed slots, the slowest member's pace). A short order behind the selection
    /// (GroundMover.WantsReverse) instead backs every member straight into its slot, keeping the block's shape and
    /// facing. The selection stays selected.
    /// </summary>
    public bool CommandMove(Vector3 destination)
    {
        Prune();
        if (selected.Count == 0) return false;
        IReadOnlyList<GroundUnit> ground = SplitAircraft();
        bool flying = aircraft.Count > 0 && AircraftOrders.Move(aircraft, destination, OrderIssued);
        if (ground.Count == 0) return flying;
        GroupFormation.Plan(ground, destination, plan);
        if (plan.Count == 0) return flying;
        bool any = flying;
        if (plan[0].reverse)
        {
            for (int i = 0; i < plan.Count; i++)
            {
                GroupFormation.Assignment a = plan[i];
                if (!a.unit.CommandMove(a.position, a.maxSpeed, a.yaw, true)) continue;
                any = true;
                OrderIssued?.Invoke(a.unit, a.position);
            }

            return any;
        }

        if (GroupMovement.Begin(plan) == 0) return flying;
        for (int i = 0; i < plan.Count; i++)
            if (GroupMovement.FormationOf(plan[i].unit) != null) OrderIssued?.Invoke(plan[i].unit, plan[i].position);
        return true;
    }

    // ------------------------------------------------------------------ selection rectangle (drawn while dragging)

    private void UpdateBoxVisual()
    {
        if (!boxDragging)
        {
            if (boxCanvas != null && boxCanvas.gameObject.activeSelf) boxCanvas.gameObject.SetActive(false);
            return;
        }

        if (boxCanvas == null) BuildBoxVisual();
        if (!boxCanvas.gameObject.activeSelf) boxCanvas.gameObject.SetActive(true);
        Rect r = ScreenRect(leftPress, pointer);
        float scale = boxCanvas.scaleFactor > 0f ? boxCanvas.scaleFactor : 1f;
        boxRect.anchoredPosition = r.position / scale;
        boxRect.sizeDelta = r.size / scale;
    }

    private void BuildBoxVisual()
    {
        var root = new GameObject("Unit Selection Box", typeof(RectTransform));
        root.transform.SetParent(transform, false);
        root.layer = 5; // UI
        boxCanvas = root.AddComponent<Canvas>();
        boxCanvas.renderMode = RenderMode.ScreenSpaceOverlay;
        boxCanvas.sortingOrder = 400; // above the world, below menus' own popups is irrelevant: no raycasts
        var rect = new GameObject("Box", typeof(RectTransform));
        rect.transform.SetParent(root.transform, false);
        rect.layer = 5;
        boxRect = (RectTransform)rect.transform;
        boxRect.anchorMin = boxRect.anchorMax = boxRect.pivot = Vector2.zero; // screen pixels from the bottom-left corner
        Image fill = rect.AddComponent<Image>();
        fill.color = new Color(0.35f, 1f, 0.45f, 0.12f);
        fill.raycastTarget = false;
        Edge(boxRect, new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0f, 1.5f)); // bottom
        Edge(boxRect, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0f, 1.5f)); // top
        Edge(boxRect, new Vector2(0f, 0f), new Vector2(0f, 1f), new Vector2(1.5f, 0f)); // left
        Edge(boxRect, new Vector2(1f, 0f), new Vector2(1f, 1f), new Vector2(1.5f, 0f)); // right
        root.SetActive(false);
    }

    private static void Edge(RectTransform parent, Vector2 min, Vector2 max, Vector2 thickness)
    {
        var go = new GameObject("Edge", typeof(RectTransform));
        go.transform.SetParent(parent, false);
        go.layer = 5;
        var r = (RectTransform)go.transform;
        r.anchorMin = min; r.anchorMax = max; r.pivot = new Vector2(0.5f, 0.5f);
        r.sizeDelta = thickness;
        r.anchoredPosition = Vector2.zero;
        Image img = go.AddComponent<Image>();
        img.color = new Color(0.45f, 1f, 0.55f, 0.95f);
        img.raycastTarget = false;
    }

    private void Prune()
    {
        for (int i = selected.Count - 1; i >= 0; i--)
            if (selected[i] == null || !selected[i].IsSelectable) { if (selected[i] != null) selected[i].SetSelected(false); selected.RemoveAt(i); }
    }

    // ------------------------------------------------------------------ picking

    /// <summary>The live unit under a screen position (nearest along the ray), or null.</summary>
    public static GroundUnit Pick(Camera cam, Vector2 screen)
    {
        if (cam == null) return null;
        Ray ray = cam.ScreenPointToRay(screen);
        int n = Physics.RaycastNonAlloc(ray, hits, cam.farClipPlane, ~0, QueryTriggerInteraction.Collide);
        GroundUnit best = null;
        float bestDistance = float.MaxValue;
        for (int i = 0; i < n; i++)
        {
            GroundUnit u = hits[i].collider.GetComponentInParent<GroundUnit>();
            if (u == null || !u.IsAlive || hits[i].distance >= bestDistance) continue;
            if (UnitCombatRules.IsHostile(BaseController.PlayerOwnerId, u.OwnerId) && !StealthDetection.CanTarget(BaseController.PlayerOwnerId, u)) continue;
            best = u;
            bestDistance = hits[i].distance;
        }

        return best != null ? best : PickAircraftNear(cam, screen);
    }

    /// <summary>Aircraft never hold still: a click that misses everything counts for one this close (share of the screen height).</summary>
    public const float AircraftClickTolerance = 0.025f;

    private static GroundUnit PickAircraftNear(Camera cam, Vector2 screen)
    {
        float reach = AircraftClickTolerance * cam.pixelHeight, nearest = reach * reach;
        GroundUnit best = null;
        IReadOnlyList<GroundUnit> all = UnitRegistry.All;
        for (int i = 0; i < all.Count; i++)
        {
            GroundUnit u = all[i];
            if (u == null || u.Flight == null || !u.IsAlive) continue;
            Vector3 at = cam.WorldToScreenPoint(u.BodyPoint);
            float d = ((Vector2)at - screen).sqrMagnitude;
            if (at.z <= 0f || d >= nearest) continue;
            if (UnitCombatRules.IsHostile(BaseController.PlayerOwnerId, u.OwnerId) && !StealthDetection.CanTarget(BaseController.PlayerOwnerId, u)) continue;
            best = u;
            nearest = d;
        }

        return best;
    }

    /// <summary>The terrain point under a screen position (non-trigger, non-unit colliders), or false.</summary>
    public static bool TryGroundPoint(Camera cam, Vector2 screen, out Vector3 point)
    {
        point = default;
        if (cam == null) return false;
        Ray ray = cam.ScreenPointToRay(screen);
        int n = Physics.RaycastNonAlloc(ray, hits, cam.farClipPlane, ~0, QueryTriggerInteraction.Ignore);
        float best = float.MaxValue;
        bool found = false;
        for (int i = 0; i < n; i++)
        {
            if (hits[i].distance >= best || hits[i].collider.GetComponentInParent<GroundUnit>() != null) continue;
            best = hits[i].distance;
            point = hits[i].point;
            found = true;
        }

        return found;
    }
}
