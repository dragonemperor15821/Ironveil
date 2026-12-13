using System.Collections.Generic;
using System.Text;
using Ironveil.Economy;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

/// <summary>
/// Cancel-production confirmation (2026-12-03). Clicking an item that is already IN PRODUCTION on the menu's base
/// (Box 2 while a Flak is under construction, a Row 3 box while that troop is being produced, the current item in the
/// Box 10 window) opens this prompt instead of adding another copy. It names the item, lists the 90% refund of what the
/// item actually paid and states that Gold spent on the queue fee or Half-Time Builds is not refunded.
///   CONFIRM CANCEL  ProductionQueueManager.CancelActive with the token shown, so a second confirm or a prompt left open
///                   after the item finished changes nothing (QueueChanged / NothingInProduction);
///   KEEP BUILDING   closes the prompt; nothing changes.
/// One prompt per menu canvas, built on first use, drawn above the menu and the Box 10 window. While it is open the
/// menu stays open (BaseMenuController.KeepOpen).
/// </summary>
public sealed class BaseMenuCancelPrompt
{
    public const string ObjectName = "Cancel Production Prompt";
    private const float Width = 420f;

    private static BaseMenuCancelPrompt instance;

    private readonly RectTransform root;
    private readonly Font font;
    private BaseController controller;
    private string token;
    private bool keptMenuOpen;

    public Text TitleText { get; }
    public Text BodyText { get; }
    public Button ConfirmButton { get; }
    public Button KeepButton { get; }
    public bool IsOpen => root != null && root.gameObject.activeSelf;
    public BaseController Base => controller;
    /// <summary>The item token the prompt was opened for (ProductionQueueManager.TryGetActive).</summary>
    public string Token => token;
    /// <summary>Result of the last confirm (tests).</summary>
    public ProductionQueueOperation LastOperation { get; private set; }

    /// <summary>The prompt on <paramref name="canvas"/> (created once); null without a canvas.</summary>
    public static BaseMenuCancelPrompt For(Canvas canvas)
    {
        if (canvas == null) return null;
        if (instance != null && instance.root != null && instance.root.parent == canvas.transform) return instance;
        instance = new BaseMenuCancelPrompt(canvas.transform);
        return instance;
    }

    /// <summary>The prompt if one was built and is still alive.</summary>
    public static BaseMenuCancelPrompt Current => instance != null && instance.root != null ? instance : null;

    private BaseMenuCancelPrompt(Transform canvas)
    {
        font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        var go = new GameObject(ObjectName, typeof(RectTransform)) { layer = 5 };
        root = (RectTransform)go.transform;
        root.SetParent(canvas, false);
        root.anchorMin = root.anchorMax = root.pivot = new Vector2(0.5f, 0.5f);
        Image back = go.AddComponent<Image>();
        back.color = BaseMenuInfoPanel.Steel;
        back.raycastTarget = true;
        Outline frame = go.AddComponent<Outline>();
        frame.effectColor = new Color(0.95f, 0.55f, 0.35f, 0.9f);
        frame.effectDistance = new Vector2(2f, -2f);

        TitleText = NewText("Title", BaseMenuInfoPanel.Gold, 18, FontStyle.Bold);
        BodyText = NewText("Body", BaseMenuInfoPanel.BodyText, 14, FontStyle.Normal);
        ConfirmButton = NewButton("Confirm Cancel", "CONFIRM CANCEL", Confirm, new Color(0.45f, 0.16f, 0.12f, 1f));
        KeepButton = NewButton("Keep Building", "KEEP BUILDING", Close, new Color(0.20f, 0.27f, 0.32f, 1f));
        go.SetActive(false);
    }

    /// <summary>
    /// Opens the prompt for what is in production on <paramref name="target"/>. False (nothing opened) when nothing is
    /// in production there.
    /// </summary>
    public bool Open(BaseController target)
    {
        if (root == null || !ProductionQueueManager.TryGetActive(target, out ProductionType type, out string label, out string activeToken, out _)) return false;
        controller = target;
        token = ProductionQueueManager.GetQueue(target).ActiveCancelToken; // unique per activation
        TitleText.text = "CANCEL " + label.ToUpperInvariant() + "?";
        BodyText.text = Describe(type, label, ProductionQueueManager.ActivePaid(target));
        root.gameObject.SetActive(true);
        root.SetAsLastSibling();
        if (BaseMenuController.Instance != null && !BaseMenuController.Instance.KeepOpen)
        {
            BaseMenuController.Instance.KeepOpen = true;
            keptMenuOpen = true;
        }

        Layout();
        return true;
    }

    /// <summary>Keeps an open prompt drawn above the menu and the queue window.</summary>
    public void BringToFront()
    {
        if (IsOpen) root.SetAsLastSibling();
    }

    /// <summary>The prompt's explanation (pure): the item, the 90% refund per resource and the Gold rule.</summary>
    public static string Describe(ProductionType type, string label, IReadOnlyList<KeyValuePair<ResourceType, long>> paid)
    {
        var sb = new StringBuilder();
        sb.Append(type == ProductionType.Troop ? "Stop producing " : "Stop building ").Append(label).Append(".\n");
        if (paid == null || paid.Count == 0) sb.Append("It paid no resources: nothing is refunded.");
        else
        {
            sb.Append("Refund (").Append(ProductionQueueManager.CancelRefundPercent).Append("% of materials; Military/Economy released in full): ");
            for (int i = 0; i < paid.Count; i++)
            {
                if (i > 0) sb.Append(", ");
                sb.Append(ResourceHudFormat.Amount(ProductionQueueManager.CancelRefund(paid[i].Key, paid[i].Value))).Append(' ').Append(paid[i].Key);
            }

            sb.Append(".");
        }

        sb.Append("\nGold spent on the queue fee or Half-Time Builds is not refunded. The rest of the queue continues.");
        return sb.ToString();
    }

    /// <summary>CONFIRM CANCEL: cancels exactly the item the prompt was opened for, then closes.</summary>
    public void Confirm()
    {
        if (!IsOpen) return;
        LastOperation = ProductionQueueManager.CancelActive(controller, token);
        Close();
    }

    /// <summary>KEEP BUILDING (or after a confirm): closes; nothing changes.</summary>
    public void Close()
    {
        if (root == null) return;
        root.gameObject.SetActive(false);
        if (keptMenuOpen && BaseMenuController.Instance != null) BaseMenuController.Instance.KeepOpen = false;
        keptMenuOpen = false;
        controller = null;
        token = null;
    }

    private void Layout()
    {
        const float pad = 16f, gap = 10f, buttonH = 40f;
        float inner = Width - 2f * pad, y = pad;
        y = Place(TitleText.rectTransform, pad, y, inner, Measure(TitleText, inner)) + gap;
        y = Place(BodyText.rectTransform, pad, y, inner, Measure(BodyText, inner)) + gap * 1.5f;
        float bw = (inner - gap) * 0.5f;
        Place((RectTransform)ConfirmButton.transform, pad, y, bw, buttonH);
        Place((RectTransform)KeepButton.transform, pad + bw + gap, y, bw, buttonH);
        y += buttonH + pad;
        root.sizeDelta = new Vector2(Width, Mathf.Ceil(y));
        root.anchoredPosition = Vector2.zero;
    }

    private static float Measure(Text text, float width)
    {
        if (string.IsNullOrEmpty(text.text)) return 0f;
        TextGenerationSettings settings = text.GetGenerationSettings(new Vector2(width, 0f));
        return Mathf.Ceil(text.cachedTextGeneratorForLayout.GetPreferredHeight(text.text, settings) / Mathf.Max(0.0001f, text.pixelsPerUnit)) + 4f;
    }

    private static float Place(RectTransform rect, float x, float y, float w, float h)
    {
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0f, 1f);
        rect.anchoredPosition = new Vector2(x, -y);
        rect.sizeDelta = new Vector2(w, h);
        return y + h;
    }

    private Text NewText(string name, Color color, int size, FontStyle style)
    {
        var go = new GameObject(name, typeof(RectTransform)) { layer = 5 };
        go.transform.SetParent(root, false);
        Text t = go.AddComponent<Text>();
        t.font = font;
        t.fontSize = size;
        t.fontStyle = style;
        t.color = color;
        t.alignment = TextAnchor.UpperLeft;
        t.horizontalOverflow = HorizontalWrapMode.Wrap;
        t.verticalOverflow = VerticalWrapMode.Overflow;
        t.raycastTarget = false;
        return t;
    }

    private Button NewButton(string name, string label, UnityAction onClick, Color fill)
    {
        var go = new GameObject(name, typeof(RectTransform)) { layer = 5 };
        go.transform.SetParent(root, false);
        Image image = go.AddComponent<Image>();
        image.color = fill;
        Outline border = go.AddComponent<Outline>();
        border.effectColor = new Color(0.80f, 0.65f, 0.32f, 0.55f);
        border.effectDistance = new Vector2(1f, -1f);
        Button button = go.AddComponent<Button>();
        button.targetGraphic = image;
        button.onClick.AddListener(onClick);
        Text text = NewText("Label", BaseMenuInfoPanel.BodyText, 15, FontStyle.Bold);
        text.transform.SetParent(go.transform, false);
        text.alignment = TextAnchor.MiddleCenter;
        text.text = label;
        var r = text.rectTransform;
        r.anchorMin = Vector2.zero; r.anchorMax = Vector2.one; r.offsetMin = r.offsetMax = Vector2.zero;
        return button;
    }
}
