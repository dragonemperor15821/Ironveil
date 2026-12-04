using System.Collections.Generic;
using System.Text;
using Ironveil.Economy;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Base Management Menu: Row 1, Boxes 3-6 - building upgrades (Box 3 Factory / Refinery, Box 4 Military
/// Central, Box 5 Power Plant, Box 6 Base Command) - Row 2, Boxes 1-3 (Military Office, Group Extension, Resource
/// Optimiser: a free L1 construction while not built, then Gold upgrades to L3; the hover panel shows the building's
/// gameplay effect now and after the step) - and, in MAX mode, Boxes 7-9 (MAX Military Central, MAX Power
/// Plant, MAX Factory / Refinery: one purchase straight to the maximum level, BuildingUpgrades.EvaluateMax /
/// TryUpgradeToMax; the cell always shows the maximum level's image, with a MAXED OUT badge once reached).
/// One component per box, added by BaseMenuBootstrap next to BaseMenuView and configured with
/// <see cref="Configure"/>; independent of Boxes 1 and 2.
///
/// Same interaction as Box 1 (BaseMenuFlakUpgradeOption):
///   - the cell shows the selected base's CURRENT building level image; at the maximum level that image is
///     dimmed with a MAX LEVEL badge and there is no upgrade action;
///   - hovering shows a panel built from BuildingUpgrades.Evaluate: the NEXT level image, current / next level,
///     the price, the player's resources and availability;
///   - a click buys the upgrade through BuildingUpgrades.TryUpgrade, then the cell shows the new level.
/// The menu holds no prices or level rules (BuildingUpgradeRules owns them) and never touches models itself.
///
/// Purchases are protected against stale and duplicate clicks exactly like Box 1: the click passes the level the
/// cell was SHOWING as expectedCurrentLevel, a click for a base other than the one shown (or in the frame the shown
/// base or level changed) buys nothing, and after a purchase further clicks on that base are ignored for a short
/// guard time. Everything is refreshed from live state every frame.
/// </summary>
[DefaultExecutionOrder(1032)] // after BaseMenuView (1020) has positioned the panel
[AddComponentMenu("")]
public sealed class BaseMenuBuildingUpgradeOption : MonoBehaviour
{
    public const string IconNamePrefix = "Building Upgrade Icon ";
    public const string MaxBadgeNamePrefix = "Building Max Level Badge ";

    /// <summary>Icon tint at the maximum level (the artwork stays visible but reads as unavailable).</summary>
    public static readonly Color MaxLevelIconTint = BaseMenuFlakUpgradeOption.MaxLevelIconTint;

    [SerializeField] private BuildingType buildingType = BuildingType.FactoryRefinery;
    [SerializeField] private BuildingUpgradeMode mode = BuildingUpgradeMode.SingleLevel;
    [SerializeField] private bool configured;

    [Tooltip("Optional; when empty the config is loaded from Resources (BuildingUpgradeOptionConfig.ResourcePathFor).")]
    [SerializeField] private BuildingUpgradeOptionConfig configOverride;

    private BuildingUpgradeOptionConfig config;
    private BaseMenuView view;
    private BaseMenuCell cell;
    private Image icon;
    private RectTransform maxBadge;
    private Text maxBadgeText;
    private BaseMenuInfoPanel info;
    private bool hovered;
    private bool reportedMissing;
    private readonly List<KeyValuePair<string, string>> rows = new List<KeyValuePair<string, string>>(10);

    private ResourceManager subscribedResources;
    private bool subscribedEvents;

    private BaseController shownBase;
    private int shownLevel;
    private bool hasShown;
    private int shownChangedFrame = -1;

    private BaseController feedbackBase;
    private string feedback;

    private BaseController guardBase;
    private float guardUntil;

    private string shownKey;
    private BaseController shownKeyBase;

    public BuildingType BuildingType => buildingType;
    public BuildingUpgradeMode Mode => mode;
    public bool IsMax => mode == BuildingUpgradeMode.Max;
    public BuildingUpgradeOptionConfig Config => config;
    public BaseMenuCell Cell => cell;
    public Image Icon => icon;
    public BaseMenuInfoPanel Info => info;
    public RectTransform MaxBadge => maxBadge;
    public Text MaxBadgeText => maxBadgeText;

    /// <summary>The quote the cell and panel were last refreshed from.</summary>
    public BuildingUpgradeQuote CurrentQuote { get; private set; }

    /// <summary>The base the cell is showing (null when the menu has no base).</summary>
    public BaseController ShownBase => hasShown ? shownBase : null;

    /// <summary>The building level of <see cref="ShownBase"/> the cell is showing.</summary>
    public int ShownLevel => shownLevel;

    /// <summary>Result of the most recent click (Available when nothing has been clicked yet).</summary>
    public BuildingUpgradeResult LastClickResult { get; private set; } = BuildingUpgradeResult.Available;

    public string LastFeedback => feedback;

    /// <summary>Selects the building this component shows (BaseMenuBootstrap calls it right after AddComponent).</summary>
    public void Configure(BuildingType type, BuildingUpgradeOptionConfig overrideConfig = null) =>
        Configure(type, BuildingUpgradeMode.SingleLevel, overrideConfig);

    /// <summary>Selects the building and mode this component shows (Boxes 7-9: <see cref="BuildingUpgradeMode.Max"/>).</summary>
    public void Configure(BuildingType type, BuildingUpgradeMode newMode, BuildingUpgradeOptionConfig overrideConfig = null)
    {
        if (configured && type == buildingType && newMode == mode && overrideConfig == configOverride) return;
        buildingType = type;
        mode = newMode;
        configOverride = overrideConfig;
        configured = true;
        config = null;
        reportedMissing = false;
        TryBind();
    }

    /// <summary>The single-level option component for <paramref name="type"/> on <paramref name="host"/>, or null.</summary>
    public static BaseMenuBuildingUpgradeOption Find(GameObject host, BuildingType type) => Find(host, type, BuildingUpgradeMode.SingleLevel);

    /// <summary>The option component for <paramref name="type"/> and <paramref name="optionMode"/> on <paramref name="host"/>, or null.</summary>
    public static BaseMenuBuildingUpgradeOption Find(GameObject host, BuildingType type, BuildingUpgradeMode optionMode)
    {
        if (host == null) return null;
        foreach (BaseMenuBuildingUpgradeOption option in host.GetComponents<BaseMenuBuildingUpgradeOption>())
            if (option.configured && option.buildingType == type && option.mode == optionMode) return option;
        return null;
    }

    private void OnEnable()
    {
        TryBind();
        SubscribeEvents();
    }

    private void OnDisable()
    {
        Unbind();
        UnsubscribeResources();
        UnsubscribeEvents();
        info?.Hide();
    }

    private void OnDestroy()
    {
        Unbind();
        UnsubscribeResources();
        UnsubscribeEvents();
        info?.Destroy();
        info = null;
        DestroyUi(icon != null ? icon.gameObject : null);
        DestroyUi(maxBadge != null ? maxBadge.gameObject : null);
    }

    private static void DestroyUi(GameObject go)
    {
        if (go == null) return;
        if (Application.isPlaying) Destroy(go);
        else DestroyImmediate(go);
    }

    // ------------------------------------------------------------------ binding

    /// <summary>Finds the view, config and target cell; places the icon. Idempotent.</summary>
    public bool TryBind()
    {
        if (!configured) return false;
        if (config == null)
        {
            string path = BuildingUpgradeOptionConfig.ResourcePathFor(buildingType, mode);
            config = configOverride != null ? configOverride : path != null ? Resources.Load<BuildingUpgradeOptionConfig>(path) : null;
        }

        if (config == null || config.buildingType != buildingType || config.mode != mode || !config.HasCompleteArtwork())
        {
            if (!reportedMissing)
            {
                reportedMissing = true;
                Debug.LogError($"BaseMenuBuildingUpgradeOption: config or artwork missing for {buildingType} {mode} " +
                               $"(Resources/{BuildingUpgradeOptionConfig.ResourcePathFor(buildingType, mode)}); its Row 1 box stays empty.", this);
            }

            config = null;
            return false;
        }

        BaseMenuView target = GetComponent<BaseMenuView>();
        if (target == null) target = BaseMenuView.Instance;
        if (target == null || !target.IsBuilt) return false;

        BaseMenuCell slot = target.GetSlot(config.row, config.column);
        if (slot == null)
        {
            if (!reportedMissing)
            {
                reportedMissing = true;
                Debug.LogError($"BaseMenuBuildingUpgradeOption: no menu slot at row {config.row}, column {config.column} ({buildingType} {mode}).", this);
            }

            return false;
        }

        if (view != target)
        {
            Unbind();
            view = target;
            view.CellHoverChanged += OnCellHoverChanged;
            view.CellClicked += OnCellClicked;
        }

        if (cell != slot || icon == null)
        {
            cell = slot;
            PlaceIcon();
            hovered = cell.IsHovered;
            shownKey = null;
        }

        if (info == null && view.Canvas != null) info = new BaseMenuInfoPanel(view.Canvas.transform);
        return true;
    }

    private void Unbind()
    {
        if (view != null)
        {
            view.CellHoverChanged -= OnCellHoverChanged;
            view.CellClicked -= OnCellClicked;
        }

        view = null;
        hovered = false;
    }

    private void SubscribeEvents()
    {
        if (subscribedEvents) return;
        BaseBuildingLevels.Changed += OnLevelsChanged;
        BaseFlakDefence.Changed += OnDefenceChanged;
        BuildingPlacement.Changed += OnBuildingChanged;
        subscribedEvents = true;
    }

    private void UnsubscribeEvents()
    {
        if (!subscribedEvents) return;
        BaseBuildingLevels.Changed -= OnLevelsChanged;
        BaseFlakDefence.Changed -= OnDefenceChanged;
        BuildingPlacement.Changed -= OnBuildingChanged;
        subscribedEvents = false;
    }

    private void EnsureResourceSubscription()
    {
        ResourceManager current = ResourceManager.Instance;
        if (ReferenceEquals(current, subscribedResources)) return;
        UnsubscribeResources();
        if (current == null) return;
        current.ResourceChanged += OnResourceChanged;
        current.CapacityChanged += OnCapacityChanged;
        current.LedgerReset += OnLedgerReset;
        subscribedResources = current;
    }

    private void UnsubscribeResources()
    {
        if (!ReferenceEquals(subscribedResources, null) && subscribedResources != null)
        {
            subscribedResources.ResourceChanged -= OnResourceChanged;
            subscribedResources.CapacityChanged -= OnCapacityChanged;
            subscribedResources.LedgerReset -= OnLedgerReset;
        }

        subscribedResources = null;
    }

    private void OnLevelsChanged(BaseBuildingLevels levels, BuildingType type)
    {
        if (type == buildingType) shownKey = null;
    }

    private void OnDefenceChanged(BaseFlakDefence changed) => shownKey = null;

    private void OnBuildingChanged(BuildingSlot slot, BuildingType type)
    {
        if (type == buildingType) shownKey = null;
    }

    private void OnResourceChanged(ResourceChange change) => shownKey = null;

    private void OnCapacityChanged(ResourceCapacityChange change) => shownKey = null;

    private void OnLedgerReset() => shownKey = null;

    private void PlaceIcon()
    {
        DestroyUi(icon != null ? icon.gameObject : null);
        icon = null;

        GameObject go = new GameObject(IconNamePrefix + buildingType + (IsMax ? " MAX" : string.Empty), typeof(RectTransform));
        go.layer = 5;
        RectTransform rect = (RectTransform)go.transform;
        rect.SetParent(cell.Content, false);
        rect.pivot = new Vector2(0.5f, 0.5f);
        rect.offsetMin = Vector2.zero;
        rect.offsetMax = Vector2.zero;

        // Same padding rule as Boxes 1 and 2: a fraction of the cell height, as relative insets.
        Rect px = view.Layout.GetSlotPixelRect(config.row, config.column);
        float pad = Mathf.Clamp01(config.cellPadding);
        float padX = px.width > 0f ? pad * px.height / px.width : 0f;
        rect.anchorMin = new Vector2(padX, pad);
        rect.anchorMax = new Vector2(1f - padX, 1f - pad);

        icon = go.AddComponent<Image>();
        icon.sprite = config.CellArtwork(BuildingUpgradeRules.StartingLevelOf(config.buildingType));
        icon.type = Image.Type.Simple;
        icon.preserveAspect = true;
        icon.color = Color.white;
        icon.raycastTarget = false; // hover and clicks belong to the cell underneath

        PlaceMaxBadge();
    }

    private void PlaceMaxBadge()
    {
        DestroyUi(maxBadge != null ? maxBadge.gameObject : null);
        maxBadge = null;

        GameObject root = new GameObject(MaxBadgeNamePrefix + buildingType + (IsMax ? " MAX" : string.Empty), typeof(RectTransform));
        root.layer = 5;
        maxBadge = (RectTransform)root.transform;
        maxBadge.SetParent(cell.Content, false);
        maxBadge.anchorMin = new Vector2(0.02f, 0.03f); // UI refinement: wider, taller badge (larger best-fit text)
        maxBadge.anchorMax = new Vector2(0.98f, 0.34f);
        maxBadge.offsetMin = Vector2.zero;
        maxBadge.offsetMax = Vector2.zero;
        Image back = root.AddComponent<Image>();
        back.color = new Color(0.04f, 0.06f, 0.08f, 0.82f);
        back.raycastTarget = false;

        GameObject label = new GameObject("Label", typeof(RectTransform));
        label.layer = 5;
        RectTransform labelRect = (RectTransform)label.transform;
        labelRect.SetParent(maxBadge, false);
        labelRect.anchorMin = Vector2.zero;
        labelRect.anchorMax = Vector2.one;
        labelRect.offsetMin = new Vector2(2f, 0f);
        labelRect.offsetMax = new Vector2(-2f, 0f);
        maxBadgeText = label.AddComponent<Text>();
        maxBadgeText.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        maxBadgeText.alignment = TextAnchor.MiddleCenter;
        maxBadgeText.color = BaseMenuInfoPanel.Gold;
        maxBadgeText.fontStyle = FontStyle.Bold;
        maxBadgeText.resizeTextForBestFit = true;
        // Best fit picks the largest size that fits, so every label that fits at 6 renders exactly as before; the longest
        // label ("UPGRADE - 99 GOLD", Row 2 Boxes 4-6) can shrink below 6 instead of wrapping into a hidden second line.
        maxBadgeText.resizeTextMinSize = 4;
        maxBadgeText.resizeTextMaxSize = 40;
        maxBadgeText.raycastTarget = false;
        maxBadgeText.text = !string.IsNullOrEmpty(config.maxLevelLabel) ? config.maxLevelLabel : "MAX LEVEL";
        Outline outline = label.AddComponent<Outline>();
        outline.effectColor = new Color(0f, 0f, 0f, 0.9f);

        root.SetActive(false);
    }

    // ------------------------------------------------------------------ input

    private void OnCellHoverChanged(BaseMenuCell changed, bool isHovered)
    {
        if (changed != cell) return;
        hovered = isHovered;
        Refresh(true);
    }

    private void OnCellClicked(BaseMenuView.CellClick click)
    {
        if (click.cell == null || click.cell != cell) return; // another box: not ours
        HandleClick(click.selected);
    }

    /// <summary>
    /// A click on the cell for the menu's base <paramref name="selected"/>. Buys the upgrade through
    /// BuildingUpgrades.TryUpgrade when Evaluate allows it; otherwise only reports the status.
    /// </summary>
    public BuildingUpgradeResult HandleClick(BaseContext selected)
    {
        BaseController controller = selected != null && selected.Controller != null ? selected.Controller : null;
        BuildingUpgradeQuote quote = Quote(controller);
        BuildingUpgradeResult result;

        if (controller != null && ReferenceEquals(controller, guardBase) && Time.realtimeSinceStartup < guardUntil)
        {
            result = BuildingUpgradeResult.UpgradeInProgress; // a double click: ignored, the purchase message stays
        }
        else if (!hasShown || !ReferenceEquals(controller, shownBase) || Time.frameCount == shownChangedFrame)
        {
            result = BuildingUpgradeResult.LevelChanged;
            SetFeedback(controller, "The menu was still showing another base; nothing was bought.");
        }
        else if (!quote.CanUpgrade)
        {
            result = quote.status;
            SetFeedback(controller, StatusText(quote));
        }
        else
        {
            result = IsMax
                ? BuildingUpgrades.TryUpgradeToMax(controller, buildingType, shownLevel)
                : BuildingUpgrades.TryUpgrade(controller, buildingType, shownLevel);
            switch (result)
            {
                case BuildingUpgradeResult.Upgraded:
                    guardBase = controller;
                    guardUntil = Time.realtimeSinceStartup + (config != null ? config.clickGuardSeconds : 0f);
                    SetFeedback(controller, IsMax
                        ? $"{Name(config)} maxed out: L{quote.currentLevel} -> L{quote.nextLevel} for {CostText(quote.cost)}."
                        : buildingType == BuildingType.RepairCrane
                            ? quote.currentLevel == BuildingUpgradeRules.NotBuiltLevel
                                ? $"Built all {quote.installationCount} Repair Cranes (L1) for {CostText(quote.cost)}."
                                : $"Upgraded all {quote.installationCount} Repair Cranes to L{quote.nextLevel} for {CostText(quote.cost)}."
                        : BuildingUpgradeRules.IsPairedInstallation(buildingType)
                            ? BuildingUpgradeRules.IsSingleLevel(buildingType)
                                ? $"Built both {Name(config)} installations for {CostText(quote.cost)}: {Name(config)} active."
                            : quote.currentLevel == BuildingUpgradeRules.NotBuiltLevel
                                ? $"Built both {Name(config)} installations (L1) for {CostText(quote.cost)}."
                                : $"Upgraded both {Name(config)} installations to L{quote.nextLevel} for {CostText(quote.cost)}."
                        : quote.currentLevel == BuildingUpgradeRules.NotBuiltLevel
                            ? $"Built {Name(config)} L1 for free."
                            : $"Upgraded {Name(config)} to L{quote.nextLevel} for {CostText(quote.cost)}.");
                    break;
                case BuildingUpgradeResult.LevelChanged:
                    SetFeedback(controller, $"This base's {Name(config)} level had already changed; nothing was bought.");
                    break;
                default:
                    BuildingUpgradeQuote after = Quote(controller);
                    after.status = result;
                    SetFeedback(controller, "Upgrade failed: " + StatusText(after) + " Nothing was spent.");
                    break;
            }
        }

        LastClickResult = result;
        Refresh(true);
        return result;
    }

    /// <summary>The live quote this box shows: single-level (Boxes 3-6) or MAX (Boxes 7-9).</summary>
    private BuildingUpgradeQuote Quote(BaseController controller) =>
        IsMax ? BuildingUpgrades.EvaluateMax(controller, buildingType) : BuildingUpgrades.Evaluate(controller, buildingType);

    private void SetFeedback(BaseController controller, string text)
    {
        feedbackBase = controller;
        feedback = text;
    }

    // ------------------------------------------------------------------ refresh

    private void LateUpdate()
    {
        if (view == null || icon == null) TryBind();
        EnsureResourceSubscription();
        Refresh(false);
    }

    /// <summary>
    /// Re-reads the selected base and its upgrade quote; updates the cell artwork and shows, refreshes or hides
    /// the hover panel. Tests call it directly.
    /// </summary>
    public void Refresh(bool force)
    {
        if (config == null || cell == null || icon == null || view == null) return;

        BaseMenuController controller = BaseMenuController.Instance;
        BaseContext selected = controller != null ? controller.SelectedContext : null;
        BaseController selectedBase = selected != null && selected.Controller != null ? selected.Controller : null;
        BuildingUpgradeQuote quote = Quote(selectedBase);
        CurrentQuote = quote;

        Sprite art = config.CellArtwork(quote.currentLevel);
        if (art != null && icon.sprite != art) icon.sprite = art;
        bool atMax = IsMaxLevelState(quote);
        Color tint = atMax ? MaxLevelIconTint : Color.white;
        if (icon.color != tint) icon.color = tint;
        string badgeText = CellBadgeText(config, quote);
        bool badge = badgeText != null;
        if (maxBadge != null && maxBadge.gameObject.activeSelf != badge) maxBadge.gameObject.SetActive(badge);
        if (maxBadgeText != null && badge && maxBadgeText.text != badgeText) maxBadgeText.text = badgeText;

        if (!ReferenceEquals(selectedBase, shownBase) && !ReferenceEquals(feedbackBase, selectedBase))
        {
            feedback = null; // feedback belongs to the base it was made on
            feedbackBase = null;
        }

        if (!ReferenceEquals(selectedBase, shownBase) || quote.currentLevel != shownLevel) shownChangedFrame = Time.frameCount;
        shownBase = selectedBase;
        shownLevel = quote.currentLevel;
        hasShown = selectedBase != null;

        if (info == null) return;

        bool visible = hovered && view.IsShown && cell.IsHovered;
        if (!visible)
        {
            info.Hide();
            shownKey = null;
            return;
        }

        Rect panel = view.PanelScreenRect;
        Vector2 screen = view.ScreenSize;
        string limits = BuildingUpgradeRules.IsConstructible(buildingType) ? PlayerLimits.Current.ToString() : string.Empty;
        string key = $"{selected?.BaseId}|{quote.status}|{quote.currentLevel}|{limits}|{quote.goldBalance}|{quote.concreteBalance}|{quote.ironBalance}|" +
                     $"{quote.aluminiumBalance}|{quote.economyBalance}|{quote.concreteCapacity}|{quote.ironCapacity}|{quote.aluminiumCapacity}|{feedback}|{panel}|{screen}";
        if (!force && info.IsShown && key == shownKey && ReferenceEquals(selectedBase, shownKeyBase)) return;

        string shownFeedback = ReferenceEquals(feedbackBase, selectedBase) ? feedback : null;
        bool isHome = selectedBase != null && PlayerHomeBase.IsHomeBase(selectedBase);
        info.Show(BuildContent(config, quote, selected != null ? selected.BaseName : null, selected != null ? selected.BaseId : null,
            isHome, shownFeedback, rows), CellScreenRect(), panel, screen, BaseMenuFlakUpgradeOption.InfoWidth(panel.height));
        shownKey = key;
        shownKeyBase = selectedBase;
    }

    /// <summary>The target cell's rectangle in screen pixels (bottom-left origin).</summary>
    public Rect CellScreenRect()
    {
        Rect panel = view.PanelScreenRect;
        Rect px = view.Layout.GetSlotPixelRect(config.row, config.column);
        Vector2 art = view.Layout.artworkSize;
        float sx = panel.width / Mathf.Max(1f, art.x);
        float sy = panel.height / Mathf.Max(1f, art.y);
        return new Rect(panel.x + px.xMin * sx, panel.y + (art.y - px.yMax) * sy, px.width * sx, px.height * sy);
    }

    // ------------------------------------------------------------------ content (pure)

    /// <summary>Thousands-separated amount, culture independent (same format as the resource HUD).</summary>
    private static string N(long value) => ResourceHudFormat.Amount(value);

    private static string Name(BuildingUpgradeOptionConfig c) => c != null && !string.IsNullOrEmpty(c.displayName) ? c.displayName : "building";

    /// <summary>True when the quote's building exists and is at its maximum level (MAX LEVEL badge, no action). Pure.</summary>
    public static bool IsMaxLevelState(BuildingUpgradeQuote q)
    {
        return q.status != BuildingUpgradeResult.InvalidBase && q.status != BuildingUpgradeResult.NotInitialised &&
               q.status != BuildingUpgradeResult.NotUpgradable && q.maxLevel > 0 && q.currentLevel >= q.maxLevel;
    }

    /// <summary>Badge on a Row 2 cell while its building is not built.</summary>
    public const string NotBuiltBadge = "BUILD - FREE";

    /// <summary>
    /// True for a Row 2 building that is not built on the quote's base (level 0): L1 construction offered (free for
    /// Boxes 1-3, the paired installations' Gold price for Boxes 4-6). Pure.
    /// </summary>
    public static bool IsNotBuiltState(BuildingUpgradeQuote q)
    {
        return (BuildingUpgradeRules.IsConstructible(q.type) || BuildingUpgradeRules.IsGroupInstallation(q.type)) &&
               q.currentLevel == BuildingUpgradeRules.NotBuiltLevel &&
               q.status != BuildingUpgradeResult.InvalidBase && q.status != BuildingUpgradeResult.NotInitialised &&
               q.status != BuildingUpgradeResult.NotUpgradable;
    }

    /// <summary>
    /// The cell badge for a quote, or null for none. Boxes 1-3 and Row 1: "BUILD - FREE" while not built, the config's
    /// MAX LEVEL label at the maximum. Row 2 Boxes 4-6 (paired installations) always show their price-aware state:
    /// "BUILD - 39 GOLD" while not built, "UPGRADE - 99 GOLD" at L1, MAX LEVEL at L2 (prices from the quote); the single-level
    /// Detector shows "BUILD - 99 GOLD", then its config label "ACTIVE - MAX". Pure.
    /// </summary>
    public static string CellBadgeText(BuildingUpgradeOptionConfig config, BuildingUpgradeQuote q)
    {
        string maxLabel = config != null && !string.IsNullOrEmpty(config.maxLevelLabel) ? config.maxLevelLabel : "MAX LEVEL";
        if (BuildingUpgradeRules.IsGroupInstallation(q.type) && (config == null || !config.IsMax))
        {
            bool hasBase = q.status != BuildingUpgradeResult.InvalidBase && q.status != BuildingUpgradeResult.NotInitialised &&
                           q.status != BuildingUpgradeResult.NotUpgradable;
            if (!hasBase) return null;
            if (IsMaxLevelState(q)) return maxLabel;
            if (q.nextLevel <= 0 || q.cost.IsFree) return null;
            return $"{(IsNotBuiltState(q) ? "BUILD" : "UPGRADE")} - {CostText(q.cost).ToUpperInvariant()}";
        }

        if (IsNotBuiltState(q)) return NotBuiltBadge;
        return IsMaxLevelState(q) ? maxLabel : null;
    }

    /// <summary>
    /// Row 2 Box 7: where this base's cranes stand (refinement phase 2: along both sides of the base, behind the Flak
    /// defences, + the service crane). Pure.
    /// </summary>
    public static string CranePlacementText(RepairServiceKind service) =>
        service == RepairServiceKind.Naval ? "one along each side of the base and a dock crane in the water beside the Naval Hangar"
        : service == RepairServiceKind.Rail ? "one along each side of the base and a track crane beside the railway next to the Rail Hangar"
        : "one along each side of the base";

    /// <summary>
    /// Row 2 Box 7: what the base's Repair Cranes repair at <paramref name="level"/> (RepairCraneRules); "None (not built)"
    /// at level 0. Pure.
    /// </summary>
    public static string CraneEffectText(int level, RepairServiceKind service)
    {
        if (level <= BuildingUpgradeRules.NotBuiltLevel) return "None (not built)";
        var sb = new StringBuilder("Repairs your ground troops, helicopters, aircraft");
        if (service == RepairServiceKind.Naval) sb.Append(", boats");
        if (service == RepairServiceKind.Rail) sb.Append(", trains");
        if (RepairCraneRules.RepairsAllies(level)) sb.Append(" + allied units");
        return sb.ToString();
    }

    /// <summary>Row 2 Box 7: the base-type restriction line (boats only at Naval, trains only at Rail bases). Pure.</summary>
    public static string CraneRestrictionText(RepairServiceKind service) =>
        service == RepairServiceKind.Naval ? "Naval base: boats can be repaired here (trains only at Rail bases)."
        : service == RepairServiceKind.Rail ? "Rail base: trains can be repaired here (boats only at Naval bases)."
        : "Boats are repaired only at Naval bases, trains only at Rail bases.";

    /// <summary>Row 2 Boxes 4-7: the hover line explaining that one purchase covers every installation, or null. Pure.</summary>
    public static string PairText(BuildingUpgradeQuote q, string name)
    {
        if (q.type == BuildingType.RepairCrane)
        {
            int n = q.installationCount > 0 ? q.installationCount : RepairCraneLayout.CraneCount(q.repairService);
            string where = CranePlacementText(q.repairService);
            if (IsMaxLevelState(q)) return $"All {n} Repair Cranes ({where}) are fully upgraded.";
            if (q.currentLevel <= BuildingUpgradeRules.NotBuiltLevel) return $"One purchase builds ALL {n} Repair Cranes: {where} (L1).";
            return $"One purchase upgrades ALL {n} Repair Cranes together to L{q.nextLevel}; L2 also repairs allied units (alliances are not available yet).";
        }

        if (!BuildingUpgradeRules.IsPairedInstallation(q.type)) return null;
        bool single = BuildingUpgradeRules.IsSingleLevel(q.type);
        if (IsMaxLevelState(q))
            return single ? "Both installations, one on each side of the entrance, are active."
                : "Both installations, one on each side of the entrance, are fully upgraded.";
        if (single && q.currentLevel <= BuildingUpgradeRules.NotBuiltLevel)
            return $"One purchase builds BOTH installations: one {name} on each side of the entrance. Single level: no upgrade afterwards.";
        if (q.currentLevel <= BuildingUpgradeRules.NotBuiltLevel)
            return $"One purchase builds BOTH installations: one {name} on each side of the entrance (L1).";
        return $"One purchase upgrades BOTH {name} installations (each side of the entrance) together to L{q.nextLevel}.";
    }

    /// <summary>
    /// The gameplay effect of ONE Row 2 building at <paramref name="level"/> (PlayerLimitRules,
    /// ProductionAccelerationPricing); "None" when not built; null for other buildings. Pure.
    /// </summary>
    public static string EffectText(BuildingType type, int level)
    {
        if (!BuildingUpgradeRules.IsConstructible(type)) return null;
        if (level <= 0) return "None (not built)";
        switch (type)
        {
            case BuildingType.GroupExtension: return $"+{PlayerLimitRules.GroupLimitBonus(level)} group limit";
            case BuildingType.MilitaryOffice: return $"+{N(PlayerLimitRules.MilitaryCapacityBonus(level))} military capacity";
            case BuildingType.ResourceOptimiser:
            {
                var sb = new StringBuilder("Cheaper boost here: ");
                bool first = true;
                foreach (ResourceType r in new[] { ResourceType.Iron, ResourceType.Aluminium, ResourceType.Fuel })
                {
                    if (!ProductionAccelerationPricing.IsDiscountUnlocked(level, r)) continue;
                    if (!first) sb.Append(", ");
                    first = false;
                    long? rate = ProductionAccelerationPricing.DiscountedGoldPerHour(r);
                    long normal = ProductionAccelerationPricing.NormalGoldPerHour(r);
                    sb.Append(r).Append(rate.HasValue ? $" {rate.Value} Gold/h (normal {normal})" : $" (rate pending) {normal} Gold/h");
                }

                return sb.ToString();
            }
            default: return null;
        }
    }

    /// <summary>The player-wide total of a Row 2 effect across every owned base (PlayerLimits), or null when it is base-specific. Pure.</summary>
    public static string TotalEffectText(BuildingType type, PlayerLimitsSnapshot limits)
    {
        switch (type)
        {
            case BuildingType.GroupExtension: return $"+{limits.groupLimitBonus} group limit ({limits.groupExtensions} Group Extension{(limits.groupExtensions == 1 ? "" : "s")})";
            case BuildingType.MilitaryOffice: return $"+{N(limits.militaryCapacityBonus)} military capacity ({limits.militaryOffices} Military Office{(limits.militaryOffices == 1 ? "" : "s")})";
            default: return null;
        }
    }

    /// <summary>"5 Gold", "100 Economy, 15 Gold" or "1,250,000 Concrete, 850,000 Iron, 390,000 Aluminium, 98,000 Fuel". Pure.</summary>
    public static string CostText(BuildingUpgradeCost cost)
    {
        var sb = new StringBuilder();
        foreach (KeyValuePair<ResourceType, long> amount in cost.Amounts())
        {
            if (sb.Length > 0) sb.Append(", ");
            sb.Append(N(amount.Value)).Append(' ').Append(amount.Key);
        }

        return sb.Length > 0 ? sb.ToString() : "Free";
    }

    private static string AmountsText(List<KeyValuePair<ResourceType, long>> amounts)
    {
        var sb = new StringBuilder();
        if (amounts == null) return string.Empty;
        foreach (KeyValuePair<ResourceType, long> a in amounts)
        {
            if (sb.Length > 0) sb.Append(", ");
            sb.Append(N(a.Value)).Append(' ').Append(a.Key);
        }

        return sb.ToString();
    }

    /// <summary>One-line availability / status for a quote. Pure; used by tests.</summary>
    public static string StatusText(BuildingUpgradeQuote q)
    {
        switch (q.status)
        {
            case BuildingUpgradeResult.Available:
                if (q.type == BuildingType.RepairCrane)
                    return IsNotBuiltState(q) ? $"Available: click to build all {q.installationCount} Repair Cranes for {CostText(q.cost)}."
                        : $"Available: click to upgrade all {q.installationCount} Repair Cranes for {CostText(q.cost)}.";
                if (BuildingUpgradeRules.IsPairedInstallation(q.type))
                    return IsNotBuiltState(q) ? $"Available: click to build both installations for {CostText(q.cost)}."
                        : $"Available: click to upgrade both installations for {CostText(q.cost)}.";
                return IsNotBuiltState(q) ? "Available: click to build it for free." : "Available: click to upgrade.";
            case BuildingUpgradeResult.PairMismatch:
                return q.type == BuildingType.RepairCrane
                    ? "Unavailable: the Repair Cranes of this base are not all at the same level (one is missing or differs)."
                    : "Unavailable: the two installations are not at the same level (one side is missing or differs).";
            case BuildingUpgradeResult.Upgraded: return "Upgraded.";
            case BuildingUpgradeResult.InsufficientGold:
                return $"Not enough Gold: {N(q.cost.gold)} needed, {N(q.goldBalance)} available ({N(q.cost.gold - q.goldBalance)} short).";
            case BuildingUpgradeResult.InsufficientResources: return $"Not enough resources: {AmountsText(q.missing)} short.";
            case BuildingUpgradeResult.InsufficientEconomy:
                return $"INSUFFICIENT ECONOMY: {N(q.cost.economy)} needed, {N(q.economyBalance)} available ({N(q.cost.economy - q.economyBalance)} short).";
            case BuildingUpgradeResult.StorageInsufficient:
                return StorageRefusalText.Explain("this upgrade", q.exceedsStorage);
            case BuildingUpgradeResult.InvalidBase: return "Base destroyed: it no longer exists.";
            case BuildingUpgradeResult.BaseDestroyed: return "Base destroyed: it has no surviving Flak turrets.";
            case BuildingUpgradeResult.NotOwned: return "Unavailable: you do not control this base. Capture it to upgrade its buildings.";
            case BuildingUpgradeResult.NotInitialised: return "Unavailable: this base has no building slots.";
            case BuildingUpgradeResult.NotUpgradable: return "Unavailable: this building cannot be upgraded.";
            case BuildingUpgradeResult.BuildingMissing: return "Unavailable: the building is not standing on this base.";
            case BuildingUpgradeResult.AtMaximumLevel:
                return q.isMax ? $"MAXED OUT: already at L{q.currentLevel}, the maximum level."
                    : BuildingUpgradeRules.IsSingleLevel(q.type) ? "ACTIVE: single level, no further purchase."
                    : "MAX LEVEL: no further upgrade.";
            case BuildingUpgradeResult.ModelMissing: return $"Unavailable: no L{q.nextLevel} model is configured.";
            case BuildingUpgradeResult.NoResourceSystem: return "Unavailable: the resource system is not running.";
            case BuildingUpgradeResult.UpgradeInProgress: return "An upgrade on this base is in progress.";
            case BuildingUpgradeResult.LevelChanged: return "This building's level has changed.";
            case BuildingUpgradeResult.SpendFailed: return "The resources could not be spent.";
            case BuildingUpgradeResult.ReplacementFailed: return "The building could not be replaced; everything was restored.";
            default: return q.status.ToString();
        }
    }

    /// <summary>Short availability value for the hover panel's two-column row. Pure; used by tests.</summary>
    public static string AvailabilityText(BuildingUpgradeQuote q)
    {
        switch (q.status)
        {
            case BuildingUpgradeResult.Available:
                if (BuildingUpgradeRules.IsGroupInstallation(q.type) && !q.isMax)
                    return IsNotBuiltState(q) ? $"Click to build ({CostText(q.cost)})" : $"Click to upgrade ({CostText(q.cost)})";
                return q.isMax ? "Click to max out" : IsNotBuiltState(q) ? "Click to build (free)" : "Click to upgrade";
            case BuildingUpgradeResult.PairMismatch: return q.type == BuildingType.RepairCrane ? "Cranes mismatch" : "Pair mismatch";
            case BuildingUpgradeResult.InsufficientGold: return $"Need {N(q.cost.gold - q.goldBalance)} more Gold";
            case BuildingUpgradeResult.InsufficientEconomy: return "INSUFFICIENT ECONOMY";
            case BuildingUpgradeResult.InsufficientResources: return q.isMax ? "Need more Gold and Economy" : "Not enough resources";
            case BuildingUpgradeResult.StorageInsufficient: return "Needs more storage";
            case BuildingUpgradeResult.InvalidBase:
            case BuildingUpgradeResult.BaseDestroyed: return "Base destroyed";
            case BuildingUpgradeResult.AtMaximumLevel: return q.isMax ? "MAXED OUT" : BuildingUpgradeRules.IsSingleLevel(q.type) ? "ACTIVE (MAX)" : "MAX LEVEL";
            case BuildingUpgradeResult.ModelMissing: return "Model missing";
            case BuildingUpgradeResult.BuildingMissing: return "Building missing";
            case BuildingUpgradeResult.NotOwned: return "Not your base";
            case BuildingUpgradeResult.UpgradeInProgress: return "In progress";
            default: return "Unavailable";
        }
    }

    /// <summary>MAX rows (Boxes 7-9): target level, the complete price with the matching balances, availability.</summary>
    private static void AddMaxRows(BuildingUpgradeQuote q, bool hasBase, List<KeyValuePair<string, string>> rowBuffer)
    {
        bool offer = hasBase && q.nextLevel > 0 && q.status != BuildingUpgradeResult.NotOwned && q.status != BuildingUpgradeResult.BaseDestroyed &&
                     q.status != BuildingUpgradeResult.BuildingMissing;
        if (IsMaxLevelState(q))
        {
            rowBuffer.Add(new KeyValuePair<string, string>("Target level", "MAXED OUT"));
        }
        else if (hasBase)
        {
            rowBuffer.Add(new KeyValuePair<string, string>("Target level", "L" + q.maxLevel));
        }

        if (offer)
        {
            if (q.cost.economy > 0)
            {
                rowBuffer.Add(new KeyValuePair<string, string>("Economy", $"{N(q.cost.economy)} (you {N(q.economyBalance)})"));
                rowBuffer.Add(new KeyValuePair<string, string>("Gold", $"{N(q.cost.gold)} (you {N(q.goldBalance)})"));
            }
            else
            {
                rowBuffer.Add(new KeyValuePair<string, string>("Cost", $"{N(q.cost.gold)} Gold"));
                rowBuffer.Add(new KeyValuePair<string, string>("Your Gold", q.status == BuildingUpgradeResult.NoResourceSystem ? "unavailable" : N(q.goldBalance)));
            }
        }

        rowBuffer.Add(new KeyValuePair<string, string>("Availability", AvailabilityText(q)));
    }

    /// <summary>Hover text for a quote. Pure; used by tests.</summary>
    public static BaseMenuInfoPanel.Content BuildContent(BuildingUpgradeOptionConfig config, BuildingUpgradeQuote q, string baseName,
        string baseId, bool isHomeBase, string feedback, List<KeyValuePair<string, string>> rowBuffer)
    {
        rowBuffer.Clear();
        string name = Name(config);
        string upper = name.ToUpperInvariant();
        string identity = string.IsNullOrEmpty(baseName) ? baseId
            : string.IsNullOrEmpty(baseId) ? baseName
            : $"{baseName} ({baseId})";
        string footer = identity ?? string.Empty;
        if (!string.IsNullOrEmpty(feedback)) footer = string.IsNullOrEmpty(footer) ? feedback : feedback + "\n" + footer;

        var content = new BaseMenuInfoPanel.Content
        {
            preview = config != null ? config.PreviewArtwork(q.currentLevel) : null,
            rows = rowBuffer,
            footer = footer
        };

        bool hasBase = q.status != BuildingUpgradeResult.InvalidBase && q.status != BuildingUpgradeResult.NotInitialised &&
                       q.status != BuildingUpgradeResult.NotUpgradable;
        switch (q.status)
        {
            case BuildingUpgradeResult.InvalidBase:
                content.title = string.IsNullOrEmpty(baseId) ? "NO BASE SELECTED" : "BASE DESTROYED";
                content.description = string.IsNullOrEmpty(baseId) ? $"Open the menu on a base to upgrade its {name}." : "This base no longer exists.";
                break;
            case BuildingUpgradeResult.BaseDestroyed:
                content.title = "BASE DESTROYED";
                content.description = "This base has no surviving Flak turrets; its buildings cannot be upgraded.";
                break;
            case BuildingUpgradeResult.NotInitialised:
            case BuildingUpgradeResult.NotUpgradable:
            case BuildingUpgradeResult.ModelMissing:
            case BuildingUpgradeResult.NoResourceSystem:
            case BuildingUpgradeResult.BuildingMissing:
            case BuildingUpgradeResult.NotOwned:
            case BuildingUpgradeResult.PairMismatch:
                content.title = $"{upper} UPGRADE UNAVAILABLE";
                content.description = StatusText(q);
                break;
            case BuildingUpgradeResult.AtMaximumLevel:
                if (!q.isMax && BuildingUpgradeRules.IsSingleLevel(q.type))
                {
                    content.title = $"{upper} ACTIVE";
                    content.description = $"The {name} on this base is built and active. It has a single level: no further purchase is available.";
                    break;
                }

                content.title = q.isMax ? $"{upper} MAXED OUT" : $"{upper} AT MAX LEVEL";
                content.description = $"The {name} on this base is at L{q.currentLevel}, the highest level. No further upgrade is available.";
                break;
            default:
                content.title = q.isMax ? $"MAX {upper} TO L{q.maxLevel}"
                    : IsNotBuiltState(q) && BuildingUpgradeRules.IsSingleLevel(q.type) ? $"BUILD {upper} ({CostText(q.cost).ToUpperInvariant()})"
                    : IsNotBuiltState(q) ? $"BUILD {upper} (L1, {(q.cost.IsFree ? "FREE" : CostText(q.cost).ToUpperInvariant())})"
                    : $"UPGRADE {upper} TO L{q.nextLevel}";
                content.description = config != null ? config.description : string.Empty;
                if (q.status != BuildingUpgradeResult.Available)
                {
                    string reason = StatusText(q);
                    content.description = string.IsNullOrEmpty(content.description) ? reason : content.description + "\n" + reason;
                }

                break;
        }

        string pair = hasBase ? PairText(q, name) : null;
        if (pair != null) content.description = string.IsNullOrEmpty(content.description) ? pair : content.description + "\n" + pair;

        if (hasBase && !q.hasModel && q.type != BuildingType.FactoryRefinery && !BuildingUpgradeRules.IsConstructible(q.type) &&
            !BuildingUpgradeRules.IsGroupInstallation(q.type) &&
            q.status != BuildingUpgradeResult.BaseDestroyed && q.status != BuildingUpgradeResult.NotOwned)
        {
            // Stage 3B: an empty slot means L1, not yet built; the purchase places the new level's model in its slot.
            string note = q.nextLevel > 0
                ? $"Not yet built on this base: this upgrade constructs it at L{q.nextLevel} in its designated slot."
                : "Not yet built on this base.";
            content.description = string.IsNullOrEmpty(content.description) ? note : content.description + "\n" + note;
        }

        bool singleLevel = !q.isMax && BuildingUpgradeRules.IsSingleLevel(q.type);
        if (hasBase)
            rowBuffer.Add(new KeyValuePair<string, string>("Current level",
                singleLevel ? (IsNotBuiltState(q) ? "Not built (single level)" : "Active (single level)")
                : IsNotBuiltState(q) ? $"Not built (max L{q.maxLevel})" : $"L{q.currentLevel} of {q.maxLevel}"));
        if (hasBase && BuildingUpgradeRules.IsPairedInstallation(q.type))
            rowBuffer.Add(new KeyValuePair<string, string>("Installations", $"{BuildingUpgradeRules.SlotsPerBase(q.type)} (both sides of the entrance, one purchase)"));
        if (hasBase && q.type == BuildingType.RepairCrane)
            rowBuffer.Add(new KeyValuePair<string, string>("Cranes", $"{q.installationCount} ({(q.repairService == RepairServiceKind.None ? "both sides of the base" : "sides + " + (q.repairService == RepairServiceKind.Naval ? "dock" : "track"))}, one purchase)"));
        if (q.isMax)
        {
            AddMaxRows(q, hasBase, rowBuffer);
            return content;
        }

        if (IsMaxLevelState(q))
        {
            rowBuffer.Add(new KeyValuePair<string, string>("Next level", singleLevel ? "None (ACTIVE - MAX)" : "MAX LEVEL"));
        }
        else if (hasBase && q.nextLevel > 0 && q.status != BuildingUpgradeResult.NotOwned)
        {
            rowBuffer.Add(new KeyValuePair<string, string>("Next level", singleLevel ? "Active (only level)" : "L" + q.nextLevel));
            if (q.cost.IsFree)
            {
                rowBuffer.Add(new KeyValuePair<string, string>("Cost", "Free"));
            }
            else if (q.cost.IsGoldOnly)
            {
                rowBuffer.Add(new KeyValuePair<string, string>("Cost", $"{N(q.cost.gold)} Gold"));
            }
            else
            {
                foreach (KeyValuePair<ResourceType, long> amount in q.cost.Amounts())
                    rowBuffer.Add(new KeyValuePair<string, string>(amount.Key.ToString(), $"{N(amount.Value)} (you {N(q.Balance(amount.Key))} / {N(q.Capacity(amount.Key))})"));
            }

            if (q.type == BuildingType.FactoryRefinery && isHomeBase)
            {
                rowBuffer.Add(new KeyValuePair<string, string>("Home storage bonus",
                    $"+{N(BaseStorageRules.HomeBaseFactoryBonus(q.nextLevel, ResourceType.Concrete))} C, " +
                    $"+{N(BaseStorageRules.HomeBaseFactoryBonus(q.nextLevel, ResourceType.Iron))} I, " +
                    $"+{N(BaseStorageRules.HomeBaseFactoryBonus(q.nextLevel, ResourceType.Aluminium))} A, " +
                    $"+{N(BaseStorageRules.HomeBaseFactoryBonus(q.nextLevel, ResourceType.Fuel))} F"));
            }
        }

        if (hasBase && q.type == BuildingType.RepairCrane)
        {
            // Row 2 Box 7: what the cranes repair now and after the step (RepairCraneRules), and the base-type restriction.
            rowBuffer.Add(new KeyValuePair<string, string>("Repairs now", CraneEffectText(q.currentLevel, q.repairService)));
            if (q.nextLevel > 0 && q.status != BuildingUpgradeResult.NotOwned)
                rowBuffer.Add(new KeyValuePair<string, string>($"Repairs at L{q.nextLevel}", CraneEffectText(q.nextLevel, q.repairService)));
            content.description = string.IsNullOrEmpty(content.description) ? CraneRestrictionText(q.repairService)
                : content.description + "\n" + CraneRestrictionText(q.repairService);
        }

        if (hasBase && BuildingUpgradeRules.IsConstructible(q.type))
        {
            // Row 2: the building's gameplay effect on this base now and after the step, and (Group Extension, Military
            // Office) the player-wide total over every owned base.
            rowBuffer.Add(new KeyValuePair<string, string>("Effect now", EffectText(q.type, q.currentLevel)));
            if (q.nextLevel > 0 && q.status != BuildingUpgradeResult.NotOwned)
                rowBuffer.Add(new KeyValuePair<string, string>($"Effect at L{q.nextLevel}", EffectText(q.type, q.nextLevel)));
            string total = TotalEffectText(q.type, PlayerLimits.Current);
            if (total != null) rowBuffer.Add(new KeyValuePair<string, string>("All your bases", total));
        }

        if (q.cost.IsGoldOnly || q.type != BuildingType.FactoryRefinery)
            rowBuffer.Add(new KeyValuePair<string, string>("Your Gold", q.status == BuildingUpgradeResult.NoResourceSystem ? "unavailable" : N(q.goldBalance)));
        rowBuffer.Add(new KeyValuePair<string, string>("Availability", AvailabilityText(q)));
        return content;
    }
}
