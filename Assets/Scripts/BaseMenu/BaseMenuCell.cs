using System;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

/// <summary>
/// Base Management Menu (Phase 1D): one interactive area of the menu grid.
///
/// Sits, invisible, over a painted cell of the artwork. Future building or
/// vehicle icons go under <see cref="Content"/> as separate UI elements; the
/// cell is empty while Content has no children. A left click raises
/// <see cref="Clicked"/> (never after a drag); nothing listens for gameplay
/// yet, so clicking an empty cell does nothing.
///
/// Pointer enter / exit raise <see cref="HoverChanged"/> so menu options can
/// show hover information (also on disable, when the panel hides under the
/// pointer).
///
/// UI refinement phase 1: a cell that holds an option shows visual feedback -
/// a gold frame with a faint fill while hovered and a brief brighter flash on
/// click. The frame is a sibling drawn after <see cref="Content"/> (never one
/// of its children, so <see cref="IsEmpty"/> is unaffected) and never takes
/// pointer input.
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(RectTransform))]
[AddComponentMenu("")]
public sealed class BaseMenuCell : MonoBehaviour, IPointerClickHandler, IPointerEnterHandler, IPointerExitHandler
{
    /// <summary>Same limit as BasePointerGesture / the Explorer camera pan threshold.</summary>
    public const float MaxClickTravelPixels = 4f;

    [SerializeField] private int row;
    [SerializeField] private int column;
    [SerializeField] private BaseMenuCellKind kind;
    [SerializeField] private BaseMenuCategory category = BaseMenuCategory.None;
    [SerializeField] private BaseMenuRowKind rowKind;
    [SerializeField] private string rowLabel = string.Empty;
    [SerializeField] private RectTransform content;

    public const string HoverFrameName = "Hover Frame";
    public static readonly Color HoverFill = new Color(0.80f, 0.65f, 0.32f, 0.14f);
    public static readonly Color PressFill = new Color(1f, 0.85f, 0.45f, 0.38f);
    public static readonly Color HoverEdge = new Color(0.95f, 0.78f, 0.40f, 0.95f);
    /// <summary>Unscaled seconds the click flash lasts.</summary>
    public const float PressFlashSeconds = 0.14f;

    private RectTransform hoverFrame;
    private Image hoverFillImage;
    private float pressedUntil = -1f;

    /// <summary>Raised on an intentional left click (press and release within MaxClickTravelPixels).</summary>
    public event Action<BaseMenuCell> Clicked;

    /// <summary>Raised when the pointer enters (true) or leaves (false) the cell.</summary>
    public event Action<BaseMenuCell, bool> HoverChanged;

    /// <summary>True while the pointer is over the cell.</summary>
    public bool IsHovered { get; private set; }

    public int Row => row;
    /// <summary>Grid column (for a header: 0, the first column it covers).</summary>
    public int Column => column;
    public BaseMenuCellKind Kind => kind;
    public BaseMenuCategory Category => category;
    public BaseMenuRowKind RowKind => rowKind;
    public string RowLabel => rowLabel;
    public RectTransform RectTransform => (RectTransform)transform;

    /// <summary>Parent for future icon / content elements (stretched over the cell).</summary>
    public RectTransform Content => content;

    /// <summary>True while no content element has been placed in the cell.</summary>
    public bool IsEmpty => content == null || content.childCount == 0;

    /// <summary>The hover / press feedback frame (null until first needed).</summary>
    public RectTransform HoverFrame => hoverFrame;

    /// <summary>True while the hover frame is visible.</summary>
    public bool IsHighlighted => hoverFrame != null && hoverFrame.gameObject.activeSelf;

    /// <summary>True during the click flash.</summary>
    public bool IsPressFlashing => pressedUntil >= 0f;

    public void Configure(int rowIndex, int columnIndex, BaseMenuCellKind cellKind, BaseMenuRowDefinition definition, RectTransform contentRoot)
    {
        row = rowIndex;
        column = columnIndex;
        kind = cellKind;
        rowKind = definition.kind;
        category = definition.category;
        rowLabel = definition.label;
        content = contentRoot;
    }

    public void OnPointerClick(PointerEventData eventData)
    {
        if (eventData == null || eventData.button != PointerEventData.InputButton.Left)
        {
            return;
        }

        if ((eventData.position - eventData.pressPosition).sqrMagnitude > MaxClickTravelPixels * MaxClickTravelPixels)
        {
            return;
        }

        Click();
    }

    public void OnPointerEnter(PointerEventData eventData)
    {
        SetHovered(true);
    }

    public void OnPointerExit(PointerEventData eventData)
    {
        SetHovered(false);
    }

    private void OnDisable()
    {
        SetHovered(false); // the panel hid under the pointer: no exit event comes
    }

    /// <summary>Sets the hover state and raises HoverChanged on a change (also used by tests).</summary>
    public void SetHovered(bool hovered)
    {
        if (IsHovered == hovered)
        {
            return;
        }

        IsHovered = hovered;
        UpdateFeedback();
        Action<BaseMenuCell, bool> handlers = HoverChanged;
        if (handlers == null)
        {
            return;
        }

        foreach (Action<BaseMenuCell, bool> handler in handlers.GetInvocationList())
        {
            try { handler(this, hovered); }
            catch (Exception exception) { Debug.LogException(exception, this); }
        }
    }

    /// <summary>Raises Clicked (also used by tests). Handler exceptions are logged, not propagated.</summary>
    public void Click()
    {
        if (!IsEmpty)
        {
            pressedUntil = Time.unscaledTime + PressFlashSeconds;
            UpdateFeedback();
        }

        Action<BaseMenuCell> handlers = Clicked;
        if (handlers == null)
        {
            return;
        }

        foreach (Action<BaseMenuCell> handler in handlers.GetInvocationList())
        {
            try { handler(this); }
            catch (Exception exception) { Debug.LogException(exception, this); }
        }
    }

    private void LateUpdate()
    {
        if (pressedUntil >= 0f && Time.unscaledTime >= pressedUntil)
        {
            pressedUntil = -1f;
            UpdateFeedback();
        }
        else if (IsHovered && IsEmpty == IsHighlighted)
        {
            UpdateFeedback(); // an option appeared in (or left) the hovered cell
        }
    }

    /// <summary>Shows the frame while an option cell is hovered or flashing; brighter fill during the flash.</summary>
    private void UpdateFeedback()
    {
        bool show = !IsEmpty && kind == BaseMenuCellKind.Slot && (IsHovered || pressedUntil >= 0f);
        if (!show)
        {
            if (hoverFrame != null && hoverFrame.gameObject.activeSelf) hoverFrame.gameObject.SetActive(false);
            return;
        }

        EnsureFrame();
        hoverFillImage.color = pressedUntil >= 0f ? PressFill : HoverFill;
        if (!hoverFrame.gameObject.activeSelf) hoverFrame.gameObject.SetActive(true);
        hoverFrame.SetAsLastSibling();
    }

    private void EnsureFrame()
    {
        if (hoverFrame != null) return;
        hoverFrame = NewFeedbackRect(HoverFrameName, transform);
        Stretch(hoverFrame, 0f);
        hoverFillImage = hoverFrame.gameObject.AddComponent<Image>();
        hoverFillImage.raycastTarget = false;
        // Four 2-pixel edges (a real border, not a filled outline).
        foreach ((string name, Vector2 min, Vector2 max, Vector2 size) in new[]
                 {
                     ("Top", new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0f, 2f)),
                     ("Bottom", new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0f, 2f)),
                     ("Left", new Vector2(0f, 0f), new Vector2(0f, 1f), new Vector2(2f, 0f)),
                     ("Right", new Vector2(1f, 0f), new Vector2(1f, 1f), new Vector2(2f, 0f)),
                 })
        {
            RectTransform edge = NewFeedbackRect(name, hoverFrame);
            edge.anchorMin = min; edge.anchorMax = max;
            edge.pivot = new Vector2(min.x == max.x ? min.x : 0.5f, min.y == max.y ? min.y : 0.5f);
            edge.sizeDelta = size;
            edge.anchoredPosition = Vector2.zero;
            Image image = edge.gameObject.AddComponent<Image>();
            image.color = HoverEdge;
            image.raycastTarget = false;
        }
    }

    private static RectTransform NewFeedbackRect(string name, Transform parent)
    {
        GameObject go = new GameObject(name, typeof(RectTransform));
        go.layer = 5;
        RectTransform rect = (RectTransform)go.transform;
        rect.SetParent(parent, false);
        return rect;
    }

    private static void Stretch(RectTransform rect, float inset)
    {
        rect.anchorMin = Vector2.zero; rect.anchorMax = Vector2.one;
        rect.offsetMin = new Vector2(inset, inset); rect.offsetMax = new Vector2(-inset, -inset);
    }

    public override string ToString()
    {
        return kind == BaseMenuCellKind.CategoryHeader
            ? $"Header r{row} '{rowLabel}'"
            : $"Slot r{row} c{column} ({rowLabel})";
    }
}
