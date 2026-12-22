using System;
using System.Collections.Generic;
using Ironveil.Economy;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// The aircraft in the hangar menu: every AircraftCatalog entry in its printed slot (artwork, name, state strip), the shared
/// hover card, and the production window a click opens. Same conventions as the troop boxes of the base menu: an incomplete
/// specification is shown dimmed as "SPECS PENDING" with "UNRESOLVED" values and cannot be ordered; every order goes through
/// the production rules (BaseAircraftProduction), so the menu never spends or builds anything itself. The window lies inside
/// the menu, so the hangar menu's hover rules keep both open. Hidden for every other vehicle category.
/// </summary>
[DisallowMultipleComponent]
[AddComponentMenu("")]
public sealed class AircraftProductionMenu : MonoBehaviour
{
    public sealed class Slot
    {
        public AircraftCatalog.Entry entry;
        public RectTransform root;
        public Image icon;
        public Text name;
        public Text state;
        public Button button;
        internal GameObject stateRoot;
        public UnitDefinition Definition => entry.definition;
    }

    private static readonly Color Dark = new Color(0.04f, 0.06f, 0.08f, 0.82f);
    private const float ClickGuardSeconds = BaseMenuUnitProductionOption.ClickGuardSeconds;

    private readonly List<Slot> slots = new List<Slot>(16);
    private readonly List<KeyValuePair<string, string>> rows = new List<KeyValuePair<string, string>>(24);
    private VehicleMenuView view;
    private RectTransform content;
    private BaseMenuInfoPanel card;
    private BaseController shownBase;
    private float guardUntil;
    private string feedback = string.Empty;

    private RectTransform window;
    private Image windowArt, progressFill;
    private Text windowTitle, windowLabels, windowValues, windowState;

    public IReadOnlyList<Slot> Slots => slots;
    /// <summary>The aircraft whose production window is open, or null.</summary>
    public UnitDefinition Opened { get; private set; }
    public bool IsWindowOpen => Opened != null && window != null && window.gameObject.activeSelf;
    public Slot Hovered { get; private set; }
    public RectTransform Window => window;
    public Button ProduceButton { get; private set; }
    public Button CancelWaitingButton { get; private set; }
    public Button CancelActiveButton { get; private set; }
    public Button CloseButton { get; private set; }
    public string StateText => windowState != null ? windowState.text : string.Empty;
    public BaseController ShownBase => shownBase;

    public void Build(VehicleMenuView menuView, AircraftCatalog catalog)
    {
        view = menuView;
        content = Area("Aircraft", view.Panel, Vector2.zero, Vector2.one);
        if (catalog == null)
        {
            Debug.LogError($"AircraftProductionMenu: Resources/{AircraftCatalog.ResourcePath} is missing; the hangar menu stays empty.", this);
            return;
        }

        foreach (AircraftCatalog.Entry e in catalog.entries) if (e?.definition != null) slots.Add(BuildSlot(e));
        BuildWindow();
        card = new BaseMenuInfoPanel(view.Canvas.transform);
        content.gameObject.SetActive(false);
    }

    private void OnDestroy() => card?.Destroy();

    // ------------------------------------------------------------------ per frame

    /// <summary>Shows the aircraft of <paramref name="facility"/>'s base, or hides them (null, or not an aircraft hangar).</summary>
    public void Refresh(VehicleFacility facility, Vector2? pointer)
    {
        if (content == null) return;
        BaseController b = facility != null && facility.Category == VehicleMenuCategory.Aircraft ? facility.Target.Context.Controller : null;
        if (b != shownBase) // another base, or closed: the window belongs to the base it was opened at
        {
            shownBase = b;
            CloseWindow();
        }

        if (content.gameObject.activeSelf != (b != null)) content.gameObject.SetActive(b != null);
        Hovered = null;
        if (b == null)
        {
            card?.Hide();
            return;
        }

        foreach (Slot s in slots)
        {
            RefreshSlot(s, b);
            if (pointer.HasValue && !IsWindowOpen && ScreenRect(s.entry).Contains(pointer.Value)) Hovered = s;
        }

        if (Hovered != null) ShowCard(Hovered, b);
        else card.Hide();
        if (IsWindowOpen) RefreshWindow(b);
    }

    /// <summary>A slot's rectangle on the screen (pixels).</summary>
    public Rect ScreenRect(AircraftCatalog.Entry entry)
    {
        Rect a = VehicleMenuView.SlotAnchors((int)entry.role, entry.slot), p = view.ScreenRect;
        return new Rect(p.x + a.x * p.width, p.y + a.y * p.height, a.width * p.width, a.height * p.height);
    }

    private static UnitProductionQuote Quote(BaseController b, UnitDefinition d) => BaseAircraftProduction.Evaluate(b, d, ResourceManager.Instance);

    private static void RefreshSlot(Slot s, BaseController b)
    {
        UnitProductionQuote q = Quote(b, s.Definition);
        bool eligible = q.status != UnitProductionResult.BaseTypeNotAllowed;
        if (s.root.gameObject.activeSelf != eligible) s.root.gameObject.SetActive(eligible);
        if (!eligible) return;
        s.icon.color = BaseMenuUnitProductionOption.IsPending(q.status) ? BaseMenuUnitProductionOption.PendingTint : Color.white;
        BaseAircraftProduction line = BaseAircraftProduction.Of(b);
        string label = line?.Current != null && line.Current.Definition == s.Definition
            ? BaseMenuUnitProductionOption.ProgressLabel(line.Current.RemainingSeconds, q.queuedOfThisUnit - 1)
            : q.queuedOfThisUnit > 0 ? "QUEUED " + ResourceHudFormat.Amount(q.queuedOfThisUnit)
            : BaseMenuUnitProductionOption.PendingLabel(q.status);
        if (s.stateRoot.activeSelf != (label != null)) s.stateRoot.SetActive(label != null);
        if (label != null && s.state.text != label) s.state.text = label;
    }

    private void ShowCard(Slot s, BaseController b)
    {
        UnitProductionQuote q = Quote(b, s.Definition);
        AppendRows(s.Definition, ResourceManager.Instance, rows);
        rows.Add(new KeyValuePair<string, string>("Availability", BaseMenuUnitProductionOption.IsPending(q.status) || !q.CanStart ? StatusText(q) : "Click to open production"));
        card.Show(new BaseMenuInfoPanel.Content
        {
            title = s.Definition.displayName.ToUpperInvariant(),
            preview = s.Definition.artwork,
            description = s.Definition.CategoryPath,
            rows = rows,
            footer = b.name,
        }, ScreenRect(s.entry), view.ScreenRect, view.ScreenSize, BaseMenuFlakBuildOption.InfoWidth(view.ScreenRect.height));
    }

    // ------------------------------------------------------------------ text

    public static string StatusText(UnitProductionQuote q)
    {
        switch (q.status)
        {
            case UnitProductionResult.Available: return "Ready to produce.";
            case UnitProductionResult.ProductionQueueFull: return $"The aircraft line is full ({BaseAircraftProduction.MaxOrders}).";
            case UnitProductionResult.NotOwned: return "Unavailable: you do not control this base.";
            default: return BaseMenuUnitProductionOption.StatusText(q);
        }
    }

    /// <summary>All statistics of an aircraft; "UNRESOLVED" for every value the design has not supplied.</summary>
    public static void AppendRows(UnitDefinition d, ResourceManager res, List<KeyValuePair<string, string>> output)
    {
        output.Clear();
        void Row(string label, string value) => output.Add(new KeyValuePair<string, string>(label, value));
        string Spec(UnitSpecField field, string value) => BaseMenuUnitProductionOption.Spec(d, field, value);
        if (!d.IsResolved(UnitSpecField.Costs)) Row("Costs, MP", "UNRESOLVED");
        else
            foreach (UnitCost c in d.costs)
            {
                long balance = 0;
                if (res != null) res.TryGetBalance(c.resource, out balance);
                Row(BaseMenuUnitProductionOption.CostLabel(c.resource), $"{ResourceHudFormat.Amount(c.amount)} / {ResourceHudFormat.Amount(balance)}");
            }

        Row("Production time", Spec(UnitSpecField.ProductionTime, FlakBuildOptionConfig.FormatDuration(Mathf.RoundToInt(d.productionSeconds))));
        d.TryGetDamageBounds(out float special, out float normal);
        Row("Special damage", $"{ResourceHudFormat.Amount((long)special)} vs {d.EffectiveAgainstText}");
        Row("Normal damage", ResourceHudFormat.Amount((long)normal));
        Row("Armour", Spec(UnitSpecField.Armour, d.armour.ToString("0.##")));
        Row("Weapon range", Spec(UnitSpecField.WeaponRange, d.EffectiveWeaponRangeSC.ToString("0.#")));
        Row("Sight range", Spec(UnitSpecField.SightRange, d.sightRangeSC.ToString("0.#")));
        Row("Speed", Spec(UnitSpecField.Speed, d.speedSC.ToString("0.0#")));
        Row("Reload", Spec(UnitSpecField.Reload, d.reloadSeconds.ToString("0.##") + " s"));
        Row("Ammunition", d.UsesLimitedAmmunition ? d.AmmunitionText : BaseMenuUnitProductionOption.UnlimitedAmmunitionText);
        if (d.fuelConsumption > 0) Row("Fuel consumption", ResourceHudFormat.Amount(d.fuelConsumption));
        Row("Group size", Spec(UnitSpecField.GroupSize, d.groupSize.ToString()));
        if (d.stealth) Row("Ability", "Stealth");
        if (d.detectsStealth) Row("Ability", "Detects stealth");
    }

    // ------------------------------------------------------------------ production window

    /// <summary>A click on a slot: opens that aircraft's production window.</summary>
    public void Open(UnitDefinition definition)
    {
        if (shownBase == null || definition == null || Quote(shownBase, definition).status == UnitProductionResult.BaseTypeNotAllowed) return;
        Opened = definition;
        feedback = string.Empty;
        window.gameObject.SetActive(true);
        windowArt.sprite = definition.artwork;
        windowTitle.text = definition.displayName.ToUpperInvariant();
        card.Hide();
        RefreshWindow(shownBase);
    }

    public void CloseWindow()
    {
        Opened = null;
        feedback = string.Empty;
        if (window != null) window.gameObject.SetActive(false);
    }

    /// <summary>PRODUCE: orders one aircraft at the shown base. A second click within the guard time is ignored.</summary>
    public UnitProductionResult Produce()
    {
        if (!IsWindowOpen || shownBase == null || Time.realtimeSinceStartup < guardUntil) return UnitProductionResult.StaleRequest;
        UnitProductionResult r = BaseAircraftProduction.TryStart(shownBase, Opened);
        if (r == UnitProductionResult.Started) guardUntil = Time.realtimeSinceStartup + ClickGuardSeconds;
        UnitProductionQuote q = Quote(shownBase, Opened);
        q.status = r;
        feedback = r == UnitProductionResult.Started ? "Ordered." : StatusText(q);
        RefreshWindow(shownBase);
        return r;
    }

    private void RefreshWindow(BaseController b)
    {
        UnitProductionQuote q = Quote(b, Opened);
        BaseAircraftProduction line = BaseAircraftProduction.Of(b);
        bool active = line?.Current != null && line.Current.Definition == Opened;
        int waiting = q.queuedOfThisUnit - (active ? 1 : 0);
        AppendRows(Opened, ResourceManager.Instance, rows);
        windowLabels.text = string.Join("\n", rows.ConvertAll(r => r.Key));
        windowValues.text = string.Join("\n", rows.ConvertAll(r => r.Value));
        string state = active ? $"In production: {BaseMenuUnitProductionOption.ProgressLabel(line.Current.RemainingSeconds, waiting)}"
            : waiting > 0 ? $"{ResourceHudFormat.Amount(waiting)} waiting behind {line.Current.Definition.displayName}"
            : StatusText(q);
        windowState.text = feedback.Length > 0 && feedback != state ? feedback + "\n" + state : state;
        progressFill.rectTransform.anchorMax = new Vector2(active ? line.Current.Progress : 0f, 1f);
        ProduceButton.interactable = q.CanStart;
        CancelWaitingButton.interactable = waiting > 0;
        CancelActiveButton.interactable = active;
    }

    private void Cancel(bool activeOrder)
    {
        BaseAircraftProduction line = BaseAircraftProduction.Of(shownBase);
        if (line == null || Opened == null) return;
        feedback = activeOrder
            ? line.CancelActive(Opened) ? $"Cancelled; {ProductionQueueManager.CancelRefundPercent}% refunded." : string.Empty
            : $"{line.CancelWaiting(Opened)} waiting cancelled and refunded.";
        RefreshWindow(shownBase);
    }

    // ------------------------------------------------------------------ building

    private Slot BuildSlot(AircraftCatalog.Entry e)
    {
        Rect a = VehicleMenuView.SlotAnchors((int)e.role, e.slot);
        var s = new Slot { entry = e, root = Area(e.definition.displayName, content, a.min, a.max) };
        Image hit = s.root.gameObject.AddComponent<Image>();
        hit.color = Color.clear;
        s.button = s.root.gameObject.AddComponent<Button>();
        s.button.targetGraphic = hit;
        s.button.navigation = new Navigation { mode = Navigation.Mode.None };
        s.button.onClick.AddListener(() => Open(e.definition));
        s.icon = Picture("Artwork", s.root, new Vector2(0.04f, 0.27f), new Vector2(0.96f, 0.95f), Color.white);
        s.icon.sprite = e.definition.artwork;
        s.icon.preserveAspect = true;
        RectTransform strip = Picture("Name", s.root, new Vector2(0.03f, 0.04f), new Vector2(0.97f, 0.27f), Dark).rectTransform;
        s.name = Label("Text", strip, Vector2.zero, Vector2.one, TextAnchor.MiddleCenter, 16);
        s.name.text = e.definition.displayName;
        RectTransform state = Picture("State", s.root, new Vector2(0.03f, 0.72f), new Vector2(0.97f, 0.95f), Dark).rectTransform;
        s.stateRoot = state.gameObject;
        s.state = Label("Text", state, Vector2.zero, Vector2.one, TextAnchor.MiddleCenter, 14);
        s.state.color = BaseMenuInfoPanel.Gold;
        s.stateRoot.SetActive(false);
        return s;
    }

    private void BuildWindow()
    {
        Image frame = Picture("Production Window", content, new Vector2(0.2f, 0.05f), new Vector2(0.995f, 0.95f), BaseMenuInfoPanel.Gold);
        frame.raycastTarget = true; // the slots underneath are not clickable
        window = frame.rectTransform;
        Image body = Picture("Body", window, Vector2.zero, Vector2.one, new Color(BaseMenuInfoPanel.Steel.r, BaseMenuInfoPanel.Steel.g, BaseMenuInfoPanel.Steel.b, 1f));
        body.rectTransform.offsetMin = new Vector2(2f, 2f);
        body.rectTransform.offsetMax = new Vector2(-2f, -2f);
        windowTitle = Label("Title", window, new Vector2(0.03f, 0.89f), new Vector2(0.88f, 0.98f), TextAnchor.MiddleLeft, 26);
        windowTitle.color = BaseMenuInfoPanel.Gold;
        windowArt = Picture("Artwork", window, new Vector2(0.03f, 0.42f), new Vector2(0.38f, 0.87f), Color.white);
        windowArt.preserveAspect = true;
        windowLabels = Label("Labels", window, new Vector2(0.4f, 0.2f), new Vector2(0.65f, 0.87f), TextAnchor.UpperLeft, 17);
        windowLabels.color = BaseMenuInfoPanel.MutedText;
        windowLabels.fontStyle = FontStyle.Normal;
        windowValues = Label("Values", window, new Vector2(0.65f, 0.2f), new Vector2(0.99f, 0.87f), TextAnchor.UpperLeft, 17);
        windowValues.fontStyle = FontStyle.Normal;
        windowLabels.lineSpacing = windowValues.lineSpacing = 1.1f;
        windowLabels.horizontalOverflow = windowValues.horizontalOverflow = HorizontalWrapMode.Overflow; // one line per row keeps the columns aligned
        windowState = Label("State", window, new Vector2(0.03f, 0.2f), new Vector2(0.38f, 0.41f), TextAnchor.UpperLeft, 16);
        Image bar = Picture("Progress", window, new Vector2(0.03f, 0.15f), new Vector2(0.97f, 0.175f), Dark);
        progressFill = Picture("Fill", bar.rectTransform, Vector2.zero, new Vector2(0f, 1f), BaseMenuInfoPanel.Gold);
        ProduceButton = MakeButton("PRODUCE", new Vector2(0.03f, 0.03f), new Vector2(0.33f, 0.13f), () => Produce());
        CancelWaitingButton = MakeButton("CANCEL WAITING", new Vector2(0.35f, 0.03f), new Vector2(0.65f, 0.13f), () => Cancel(false));
        CancelActiveButton = MakeButton("CANCEL ACTIVE", new Vector2(0.67f, 0.03f), new Vector2(0.97f, 0.13f), () => Cancel(true));
        CloseButton = MakeButton("X", new Vector2(0.91f, 0.89f), new Vector2(0.98f, 0.975f), CloseWindow);
        window.gameObject.SetActive(false);
    }

    private Button MakeButton(string text, Vector2 min, Vector2 max, Action action)
    {
        Image back = Picture(text, window, min, max, BaseMenuInfoPanel.PreviewWell);
        back.raycastTarget = true;
        Button b = back.gameObject.AddComponent<Button>();
        b.targetGraphic = back;
        b.navigation = new Navigation { mode = Navigation.Mode.None };
        ColorBlock c = b.colors;
        c.highlightedColor = new Color(1.3f, 1.3f, 1.3f);
        c.disabledColor = new Color(0.5f, 0.5f, 0.5f, 0.6f);
        b.colors = c;
        b.onClick.AddListener(() => action());
        Label("Text", back.rectTransform, new Vector2(0.03f, 0.1f), new Vector2(0.97f, 0.9f), TextAnchor.MiddleCenter, 18).text = text;
        return b;
    }

    private static RectTransform Area(string name, Transform parent, Vector2 min, Vector2 max)
    {
        var go = new GameObject(name, typeof(RectTransform)) { layer = 5 };
        var r = (RectTransform)go.transform;
        r.SetParent(parent, false);
        r.anchorMin = min;
        r.anchorMax = max;
        r.offsetMin = r.offsetMax = Vector2.zero;
        return r;
    }

    private static Image Picture(string name, Transform parent, Vector2 min, Vector2 max, Color color)
    {
        Image i = Area(name, parent, min, max).gameObject.AddComponent<Image>();
        i.color = color;
        i.raycastTarget = false;
        return i;
    }

    private static Text Label(string name, Transform parent, Vector2 min, Vector2 max, TextAnchor anchor, int largest)
    {
        Text t = Area(name, parent, min, max).gameObject.AddComponent<Text>();
        t.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        t.alignment = anchor;
        t.color = BaseMenuInfoPanel.BodyText;
        t.fontStyle = FontStyle.Bold;
        t.resizeTextForBestFit = true;
        t.resizeTextMinSize = 6;
        t.resizeTextMaxSize = largest;
        t.raycastTarget = false;
        return t;
    }
}
