using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Base Management Menu: the message over the empty troop boxes of a base type that cannot produce any troop (today
/// Heli, Heli Naval and Heli Rail). Added by BaseMenuBootstrap next to BaseMenuView.
///
/// Display only. WHETHER a type produces troops is read from the central UnitEligibilityTable, never decided here: the
/// message goes away by itself once a type gets its first eligible troop. It takes no pointer input and covers no
/// building box and no other option.
/// </summary>
[DefaultExecutionOrder(1030)] // after BaseMenuView (1020) has shown the panel
[DisallowMultipleComponent]
[AddComponentMenu("")]
public sealed class BaseMenuTroopNotice : MonoBehaviour
{
    public const string Message = "Troop production not available for this base type yet.";
    public const string ObjectName = "Troop Production Notice";

    /// <summary>Banner height, artwork pixels (a little more than one category row).</summary>
    private const float BannerHeight = 92f;
    /// <summary>Share of the width of the troop boxes the banner takes.</summary>
    private const float BannerWidthShare = 0.86f;

    private BaseMenuView view;
    private RectTransform banner;
    private Text text;

    private BaseController checkedBase;
    private bool checkedApplies;

    public RectTransform Banner => banner;
    public Text Text => text;
    public bool IsShown => banner != null && banner.gameObject.activeInHierarchy;

    /// <summary>True when no troop of the catalog may be produced at a base of <paramref name="type"/>.</summary>
    public static bool AppliesTo(TroopBaseType type)
    {
        UnitCatalog catalog = UnitCatalog.Load();
        if (catalog == null) return false;
        foreach (UnitDefinition unit in catalog.units)
            if (unit != null && UnitEligibility.IsEligible(unit, type)) return false;
        return true;
    }

    /// <summary>As above for a live base; false without a base or with an unknown base type.</summary>
    public static bool AppliesTo(BaseController controller) =>
        TroopBaseTypes.TryGet(controller, out TroopBaseType type) && AppliesTo(type);

    private void LateUpdate() => Refresh();

    private void OnDestroy()
    {
        if (banner == null) return;
        if (Application.isPlaying) Destroy(banner.gameObject);
        else DestroyImmediate(banner.gameObject);
    }

    /// <summary>Shows or hides the message for the base the menu is open for.</summary>
    public void Refresh()
    {
        if (banner == null && !TryBuild()) return;
        BaseMenuController menu = BaseMenuController.Instance;
        BaseContext selected = menu != null ? menu.SelectedContext : null;
        BaseController current = selected != null ? selected.Controller : null;
        if (!ReferenceEquals(current, checkedBase))
        {
            checkedBase = current;
            checkedApplies = AppliesTo(current);
        }

        if (banner.gameObject.activeSelf != checkedApplies) banner.gameObject.SetActive(checkedApplies);
    }

    /// <summary>Builds the banner inside the menu panel (it is hidden and scaled with it). False until the view is built.</summary>
    public bool TryBuild()
    {
        if (banner != null) return true;
        view = GetComponent<BaseMenuView>();
        if (view == null || !view.IsBuilt || !TryGetBannerRect(view.Layout, out Rect px)) return false;

        banner = NewRect(ObjectName, view.Panel);
        view.Layout.ToAnchors(px, out Vector2 min, out Vector2 max);
        banner.anchorMin = min;
        banner.anchorMax = max;
        banner.offsetMin = Vector2.zero;
        banner.offsetMax = Vector2.zero;
        Image frame = banner.gameObject.AddComponent<Image>();
        frame.color = BaseMenuInfoPanel.Gold;
        frame.raycastTarget = false;

        RectTransform body = NewRect("Body", banner);
        Stretch(body, 2f, 2f);
        Image bodyImage = body.gameObject.AddComponent<Image>();
        bodyImage.color = BaseMenuInfoPanel.Steel;
        bodyImage.raycastTarget = false;

        RectTransform label = NewRect("Text", banner);
        Stretch(label, 12f, 4f);
        text = label.gameObject.AddComponent<Text>();
        text.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        text.text = Message;
        text.alignment = TextAnchor.MiddleCenter;
        text.color = BaseMenuInfoPanel.BodyText;
        text.fontStyle = FontStyle.Bold;
        text.resizeTextForBestFit = true; // grows and shrinks with the menu panel
        text.resizeTextMinSize = 8;
        text.resizeTextMaxSize = 64;
        text.raycastTarget = false;

        banner.gameObject.SetActive(false);
        return true;
    }

    /// <summary>The banner in artwork pixels: centred on all the troop boxes (the slots of every category row). Pure.</summary>
    public static bool TryGetBannerRect(BaseMenuGridLayout layout, out Rect rect)
    {
        rect = default;
        bool any = false;
        for (int r = 0; layout != null && r < layout.RowCount; r++)
        {
            BaseMenuRowDefinition row = layout.rows[r];
            if (row.kind != BaseMenuRowKind.Category || row.firstSlotColumn >= layout.ColumnCount) continue;
            Rect first = layout.GetSlotPixelRect(r, row.firstSlotColumn), last = layout.GetSlotPixelRect(r, layout.ColumnCount - 1);
            rect = any
                ? Rect.MinMaxRect(Mathf.Min(rect.xMin, first.xMin), Mathf.Min(rect.yMin, first.yMin), Mathf.Max(rect.xMax, last.xMax), Mathf.Max(rect.yMax, last.yMax))
                : Rect.MinMaxRect(first.xMin, first.yMin, last.xMax, last.yMax);
            any = true;
        }

        if (!any) return false;
        Vector2 size = new Vector2(rect.width * BannerWidthShare, Mathf.Min(BannerHeight, rect.height));
        rect = new Rect(rect.center - size * 0.5f, size);
        return true;
    }

    private static RectTransform NewRect(string name, Transform parent)
    {
        var go = new GameObject(name, typeof(RectTransform)) { layer = 5 };
        var rect = (RectTransform)go.transform;
        rect.SetParent(parent, false);
        return rect;
    }

    private static void Stretch(RectTransform rect, float x, float y)
    {
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = new Vector2(x, y);
        rect.offsetMax = new Vector2(-x, -y);
    }
}
