using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Base Management Menu: Row 1, Box 10 - the per-base SHARED production queue (Flaks and troops, one 300-item capacity).
///
/// Added by BaseMenuBootstrap next to BaseMenuView; independent of Boxes 1-9. The cell shows the queue artwork
/// (ProductionQueueOptionConfig.artwork; a text label until Queue.png is imported) and a strip with the capacity
/// ("125 / 300"), the state and the active unit's progress. Hovering shows a short summary in the shared info-panel
/// style; a click opens the docked BaseMenuProductionQueueWindow for the selected base. All rules and operations are
/// ProductionQueueManager's.
/// </summary>
[DisallowMultipleComponent]
[DefaultExecutionOrder(1033)] // after BaseMenuView (1020) has positioned the panel
[AddComponentMenu("")]
public sealed class BaseMenuProductionQueueOption : MonoBehaviour
{
    public const string IconName = "Production Queue Icon";
    public const string StripName = "Production Queue Strip";

    [Tooltip("Optional; when empty the config is loaded from Resources/" + ProductionQueueOptionConfig.ResourcePath + ".")]
    [SerializeField] private ProductionQueueOptionConfig configOverride;

    private ProductionQueueOptionConfig config;
    private BaseMenuView view;
    private BaseMenuCell cell;
    private Image icon;
    private Text placeholder;
    private RectTransform strip;
    private Text stripText;
    private Text stateText;
    private Image stripFill;
    private BaseMenuInfoPanel info;
    private BaseMenuProductionQueueWindow window;
    private bool hovered;
    private bool reportedMissing;
    private bool reportedNoArtwork;
    private readonly List<KeyValuePair<string, string>> rows = new List<KeyValuePair<string, string>>(6);

    public ProductionQueueOptionConfig Config => config;
    public BaseMenuCell Cell => cell;
    public Image Icon => icon;
    public Text Placeholder => placeholder;
    /// <summary>Cell strip, line 1: the capacity ("125 / 300").</summary>
    public Text StripText => stripText;
    /// <summary>Cell strip, line 2: the state ("RUNNING", "AUTO-PAUSED", ...).</summary>
    public Text StateText => stateText;
    /// <summary>Minimum font size of the cell strip (best fit never shrinks below it).</summary>
    public const int StripMinFontSize = 8;
    public BaseMenuInfoPanel Info => info;
    public BaseMenuProductionQueueWindow Window => window;

    private void OnEnable() => TryBind();

    private void OnDisable()
    {
        Unbind();
        info?.Hide();
        window?.Close();
    }

    private void OnDestroy()
    {
        Unbind();
        info?.Destroy();
        info = null;
        window?.Destroy();
        window = null;
        foreach (Component c in new Component[] { icon, placeholder, strip })
        {
            if (c == null) continue;
            if (Application.isPlaying) Destroy(c.gameObject);
            else DestroyImmediate(c.gameObject);
        }
    }

    // ------------------------------------------------------------------ binding

    public bool TryBind()
    {
        if (config == null)
            config = configOverride != null ? configOverride : Resources.Load<ProductionQueueOptionConfig>(ProductionQueueOptionConfig.ResourcePath);
        if (config == null)
        {
            if (!reportedMissing)
            {
                reportedMissing = true;
                Debug.LogError($"BaseMenuProductionQueueOption: config missing (Resources/{ProductionQueueOptionConfig.ResourcePath}); Row 1 Box 10 stays empty.", this);
            }

            return false;
        }

        if (config.artwork == null && !reportedNoArtwork)
        {
            reportedNoArtwork = true;
            Debug.LogWarning("BaseMenuProductionQueueOption: Box 10 artwork (Queue.png) is not imported yet; the cell shows a text label.", this);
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
                Debug.LogError($"BaseMenuProductionQueueOption: no menu slot at row {config.row}, column {config.column}.", this);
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

        if (cell != slot || (icon == null && placeholder == null))
        {
            cell = slot;
            PlaceCellContent();
            hovered = cell.IsHovered;
        }

        if (view.Canvas != null)
        {
            if (info == null) info = new BaseMenuInfoPanel(view.Canvas.transform);
            if (window == null) window = new BaseMenuProductionQueueWindow(view.Canvas.transform, config);
        }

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

    private void PlaceCellContent()
    {
        Rect px = view.Layout.GetSlotPixelRect(config.row, config.column);
        float pad = Mathf.Clamp01(config.cellPadding);
        float padX = px.width > 0f ? pad * px.height / px.width : 0f;
        Font font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");

        if (config.artwork != null)
        {
            RectTransform rect = NewRect(IconName, cell.Content);
            rect.anchorMin = new Vector2(padX, pad);
            rect.anchorMax = new Vector2(1f - padX, 1f - pad);
            icon = rect.gameObject.AddComponent<Image>();
            icon.sprite = config.artwork;
            icon.preserveAspect = true;
            icon.raycastTarget = false; // hover and clicks belong to the cell
        }
        else
        {
            RectTransform rect = NewRect(IconName, cell.Content);
            // Above the strip; half padding on top so the label keeps a readable height in small cells.
            rect.anchorMin = new Vector2(padX, 0.69f);
            rect.anchorMax = new Vector2(1f - padX, 1f - pad * 0.5f);
            placeholder = rect.gameObject.AddComponent<Text>();
            placeholder.font = font;
            placeholder.text = config.placeholderLabel;
            placeholder.alignment = TextAnchor.MiddleCenter;
            placeholder.color = BaseMenuInfoPanel.Gold;
            placeholder.fontStyle = FontStyle.Bold;
            placeholder.resizeTextForBestFit = true;
            placeholder.resizeTextMinSize = 6;
            placeholder.resizeTextMaxSize = 28;
            placeholder.raycastTarget = false;
        }

        // Strip: capacity and state on their own lines in light text on a dark, near-opaque background, with the
        // progress shown as a thin separate bar underneath (text never sits on the gold fill).
        strip = NewRect(StripName, cell.Content);
        strip.anchorMin = new Vector2(0.01f, 0.02f);
        strip.anchorMax = new Vector2(0.99f, 0.67f);
        Image back = strip.gameObject.AddComponent<Image>();
        back.color = new Color(0.02f, 0.03f, 0.04f, 0.94f);
        back.raycastTarget = false;
        RectTransform track = NewRect("Progress Track", strip);
        track.anchorMin = Vector2.zero;
        track.anchorMax = new Vector2(1f, 0.08f);
        Image trackImage = track.gameObject.AddComponent<Image>();
        trackImage.color = new Color(0.16f, 0.19f, 0.22f, 1f);
        trackImage.raycastTarget = false;
        RectTransform fill = NewRect("Fill", track);
        fill.anchorMin = Vector2.zero;
        fill.anchorMax = new Vector2(0f, 1f);
        stripFill = fill.gameObject.AddComponent<Image>();
        stripFill.color = BaseMenuInfoPanel.Gold;
        stripFill.raycastTarget = false;
        stripText = NewStripText("Capacity", font, new Vector2(0f, 0.54f), new Vector2(1f, 1f), BaseMenuInfoPanel.BodyText);
        stateText = NewStripText("State", font, new Vector2(0f, 0.09f), new Vector2(1f, 0.54f), BaseMenuInfoPanel.Gold);
    }

    private Text NewStripText(string name, Font font, Vector2 min, Vector2 max, Color color)
    {
        RectTransform rect = NewRect(name, strip);
        rect.anchorMin = min;
        rect.anchorMax = max;
        Text text = rect.gameObject.AddComponent<Text>();
        text.font = font;
        text.alignment = TextAnchor.MiddleCenter;
        text.color = color;
        text.fontStyle = FontStyle.Bold;
        text.resizeTextForBestFit = true;
        text.resizeTextMinSize = StripMinFontSize; // never shrinks into illegibility
        text.resizeTextMaxSize = 16;
        // Best fit only honours the width with Wrap + Truncate: the text then shrinks to the strip instead of spilling out.
        text.horizontalOverflow = HorizontalWrapMode.Wrap;
        text.verticalOverflow = VerticalWrapMode.Truncate;
        text.raycastTarget = false;
        return text;
    }

    private static RectTransform NewRect(string name, Transform parent)
    {
        var go = new GameObject(name, typeof(RectTransform));
        go.layer = 5;
        var rect = (RectTransform)go.transform;
        rect.SetParent(parent, false);
        rect.offsetMin = rect.offsetMax = Vector2.zero;
        return rect;
    }

    // ------------------------------------------------------------------ input

    private void OnCellHoverChanged(BaseMenuCell changed, bool isHovered)
    {
        if (changed != cell) return;
        hovered = isHovered;
        Refresh();
    }

    private void OnCellClicked(BaseMenuView.CellClick click)
    {
        if (click.cell == null || click.cell != cell) return;
        HandleClick(click.selected);
    }

    /// <summary>Opens the docked window for the menu's base on its CURRENT construction (tests call it directly).</summary>
    public void HandleClick(BaseContext selected)
    {
        BaseController controller = selected != null ? selected.Controller : null;
        if (controller == null || window == null) return;
        window.Open(controller);
        info?.Hide();
    }

    /// <summary>
    /// Opens the queue window for ONE production item (null = Flak) of <paramref name="controller"/>: the Box 2 / Row 3
    /// click on an item that already has production there. False when the window does not exist yet.
    /// </summary>
    public bool OpenFor(BaseController controller, UnitDefinition troop)
    {
        if (controller == null || window == null) return false;
        window.OpenFor(controller, troop);
        info?.Hide();
        return true;
    }

    /// <summary>Opens the window on the base's CURRENT construction (as Box 10 does). False without a window.</summary>
    public bool OpenCurrent(BaseController controller)
    {
        if (controller == null || window == null) return false;
        window.Open(controller);
        info?.Hide();
        return true;
    }

    /// <summary>Records the item a Box 2 / Row 3 click just produced or queued (Box 10's fallback context).</summary>
    public void Remember(BaseController controller, UnitDefinition troop) => window?.Remember(controller, troop);

    /// <summary>The Box 10 option of a menu (it lives on the BaseMenuView object), or null.</summary>
    public static BaseMenuProductionQueueOption Of(BaseMenuView view)
    {
        if (view == null) view = BaseMenuView.Instance;
        return view != null ? view.GetComponent<BaseMenuProductionQueueOption>() : null;
    }

    // ------------------------------------------------------------------ refresh

    private void LateUpdate()
    {
        if (view == null || cell == null) TryBind();
        Refresh();
    }

    public void Refresh()
    {
        if (config == null || cell == null || view == null || stripText == null) return;
        BaseMenuController controller = BaseMenuController.Instance;
        BaseContext selected = controller != null ? controller.SelectedContext : null;
        BaseController selectedBase = selected != null ? selected.Controller : null;
        BaseProductionQueue queue = ProductionQueueManager.GetQueue(selectedBase);

        stripText.text = CellCapacity(queue);
        stateText.text = FitStateWord(stateText, CellState(selectedBase, queue));
        float progress = ActiveProgress(selectedBase, queue);
        stripFill.rectTransform.anchorMax = new Vector2(progress, 1f);

        // The window belongs to one base: it closes when the menu closes or shows another base.
        if (window != null && window.IsOpen)
        {
            if (controller == null || !controller.IsMenuVisible || !ReferenceEquals(window.Base, selectedBase)) window.Close();
            else window.Refresh(view);
        }

        if (info == null) return;
        bool visible = hovered && view.IsShown && cell.IsHovered && (window == null || !window.IsOpen);
        if (!visible)
        {
            info.Hide();
            return;
        }

        info.Show(BuildContent(config, selectedBase, queue, rows), CellScreenRect(), view.PanelScreenRect, view.ScreenSize,
            BaseMenuFlakUpgradeOption.InfoWidth(view.PanelScreenRect.height));
    }

    /// <summary>"125 / 300  RUNNING" style one-line summary (pure).</summary>
    public static string CellSummary(BaseController controller, BaseProductionQueue queue) =>
        $"{CellCapacity(queue)}  {CellState(controller, queue)}";

    /// <summary>Compact form of a state word for narrow cells, or null when the word has none (pure).</summary>
    public static string CompactCellState(string state) => state == "AUTO-PAUSED" ? "A-PAUSED" : null;

    /// <summary>
    /// The state word if it fits the strip on one line at the minimum font size; otherwise its compact form. The
    /// font never shrinks below <see cref="StripMinFontSize"/>, so a narrow cell gets a shorter word, not tiny text.
    /// </summary>
    private static string FitStateWord(Text text, string state)
    {
        string compact = CompactCellState(state);
        if (compact == null) return state;
        Vector2 size = text.rectTransform.rect.size;
        if (size.x <= 0f || size.y <= 0f) return state; // not laid out yet
        TextGenerationSettings settings = text.GetGenerationSettings(size);
        settings.resizeTextForBestFit = false;
        settings.fontSize = StripMinFontSize;
        settings.horizontalOverflow = HorizontalWrapMode.Overflow;
        float width = text.cachedTextGeneratorForLayout.GetPreferredWidth(state, settings) / text.pixelsPerUnit;
        return width <= size.x ? state : compact;
    }

    /// <summary>Cell strip line 1: "125 / 300" (pure).</summary>
    public static string CellCapacity(BaseProductionQueue queue) => $"{(queue != null ? queue.UsedUnits : 0)} / {ProductionQueueRules.MaxUnits}";

    /// <summary>Cell strip line 2: the short state word (pure).</summary>
    public static string CellState(BaseController controller, BaseProductionQueue queue)
    {
        int used = queue != null ? queue.UsedUnits : 0;
        string state;
        if (controller != null && !controller.IsPlayerOwned) state = "NOT YOURS";
        else if (queue == null) state = "EMPTY";
        else
        {
            switch (queue.State)
            {
                case ProductionQueueState.Running: state = "RUNNING"; break;
                case ProductionQueueState.WaitingForExistingConstruction: state = "WAITING"; break;
                case ProductionQueueState.ManuallyPaused: state = "PAUSED"; break;
                case ProductionQueueState.AutomaticallyPaused:
                    state = queue.PauseReason == ProductionPauseReason.MaximumFlakCapacity ? "MAX FLAKS" : "AUTO-PAUSED";
                    break;
                default: state = used > 0 ? "RUNNING" : "EMPTY"; break;
            }
        }

        return state;
    }

    private static float ActiveProgress(BaseController controller, BaseProductionQueue queue)
    {
        if (queue == null || !queue.HasActive) return 0f;
        if (queue.ActiveType == ProductionType.Troop)
        {
            BaseUnitProduction.Order troop = TroopQueueAdapter.OrderOf(queue.ActiveToken);
            return troop != null ? troop.Progress : 0f;
        }

        BaseFlakConstruction construction = BaseConstruction.GetConstructionQueue(controller);
        if (construction == null) return 0f;
        foreach (BaseFlakConstruction.Order o in construction.Queue)
            if (o.SlotId == queue.ActiveToken) return o.Progress;
        return 0f;
    }

    /// <summary>Hover summary (pure; used by tests).</summary>
    public static BaseMenuInfoPanel.Content BuildContent(ProductionQueueOptionConfig config, BaseController controller, BaseProductionQueue queue,
        List<KeyValuePair<string, string>> rowBuffer)
    {
        rowBuffer.Clear();
        var content = new BaseMenuInfoPanel.Content
        {
            title = "PRODUCTION QUEUE",
            preview = config != null ? config.artwork : null,
            description = config != null ? config.description : string.Empty,
            rows = rowBuffer,
            footer = controller != null ? $"{controller.BaseName} ({controller.BaseId})\nClick to open the queue." : "Open the menu on a base to manage its queue.",
        };

        int used = queue != null ? queue.UsedUnits : 0;
        rowBuffer.Add(new KeyValuePair<string, string>("Capacity", $"{used} / {ProductionQueueRules.MaxUnits} (Flaks + troops, shared)"));
        rowBuffer.Add(new KeyValuePair<string, string>("Flaks", (queue != null ? queue.UsedFlakUnits : 0).ToString()));
        rowBuffer.Add(new KeyValuePair<string, string>("Troops", (queue != null ? queue.UsedTroopUnits : 0).ToString()));
        rowBuffer.Add(new KeyValuePair<string, string>("Orders", (queue != null ? queue.Orders.Count : 0).ToString()));
        rowBuffer.Add(new KeyValuePair<string, string>("Status", BaseMenuProductionQueueWindow.StatusLine(controller, queue)));
        rowBuffer.Add(new KeyValuePair<string, string>("Queue fee", $"Flaks: 1 Gold per {ProductionQueueRules.UnitsPerGold}; troops: none (paid in full)"));
        return content;
    }

    public Rect CellScreenRect()
    {
        Rect panel = view.PanelScreenRect;
        Rect px = view.Layout.GetSlotPixelRect(config.row, config.column);
        Vector2 art = view.Layout.artworkSize;
        float sx = panel.width / Mathf.Max(1f, art.x);
        float sy = panel.height / Mathf.Max(1f, art.y);
        return new Rect(panel.x + px.xMin * sx, panel.y + (art.y - px.yMax) * sy, px.width * sx, px.height * sy);
    }
}
