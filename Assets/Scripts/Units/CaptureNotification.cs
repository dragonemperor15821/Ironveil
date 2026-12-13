using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// On-screen gameplay notification (2026-12-12, APC capture refusal "It can only capture neutral base"):
///   - visible for exactly <see cref="VisibleSeconds"/> (real time: unaffected by the game speed), fully opaque at first
///     and fading out over the last <see cref="FadeSeconds"/>, then hidden;
///   - a translucent dark background behind the text;
///   - NON-BLOCKING: its own overlay canvas has no GraphicRaycaster and nothing is a raycast target, so clicks, the
///     cameras and the selection pass straight through and gameplay never pauses.
/// One instance, created on first use; a new message restarts the 2 seconds.
/// </summary>
[AddComponentMenu("")]
public sealed class CaptureNotification : MonoBehaviour
{
    public const string ObjectName = "Gameplay Notification";
    public const float VisibleSeconds = 2f;
    public const float FadeSeconds = 0.6f;
    /// <summary>Background: dark and translucent (alpha below 1) so the game stays visible behind it.</summary>
    public static readonly Color BackgroundColor = new Color(0.02f, 0.03f, 0.04f, 0.55f);
    public static readonly Color TextColor = new Color(1f, 0.93f, 0.78f, 1f);

    private static CaptureNotification instance;

    private CanvasGroup group;
    private Image background;
    private Text label;
    private float remaining;

    public static CaptureNotification Current => instance;
    public bool IsVisible => remaining > 0f && group != null && group.alpha > 0f;
    public string Message => label != null ? label.text : null;
    public float Alpha => group != null ? group.alpha : 0f;
    public float Remaining => remaining;
    public Image Background => background;
    public Text Label => label;
    public Canvas Canvas { get; private set; }

    /// <summary>Shows <paramref name="message"/> for <see cref="VisibleSeconds"/> (restarting the time when already shown).</summary>
    public static CaptureNotification Show(string message)
    {
        if (instance == null)
        {
            var go = new GameObject(ObjectName);
            if (Application.isPlaying) DontDestroyOnLoad(go);
            instance = go.AddComponent<CaptureNotification>();
            instance.Build();
        }

        instance.label.text = message;
        instance.remaining = VisibleSeconds;
        instance.group.alpha = 1f;
        instance.gameObject.SetActive(true);
        return instance;
    }

    /// <summary>Removes the notification object (tests).</summary>
    public static void DestroyInstance()
    {
        if (instance == null) return;
        if (Application.isPlaying) Destroy(instance.gameObject);
        else DestroyImmediate(instance.gameObject);
        instance = null;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetForPlaySession() => instance = null;

    /// <summary>Alpha at <paramref name="remainingSeconds"/> left (pure): 1, then a linear fade over the last FadeSeconds, 0 when over.</summary>
    public static float AlphaFor(float remainingSeconds) =>
        remainingSeconds <= 0f ? 0f : Mathf.Clamp01(remainingSeconds / FadeSeconds);

    private void Build()
    {
        Canvas = gameObject.AddComponent<Canvas>();
        Canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        Canvas.sortingOrder = 30000; // above the HUD and menus; it never takes input (no GraphicRaycaster)
        CanvasScaler scaler = gameObject.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.matchWidthOrHeight = 0.5f;
        group = gameObject.AddComponent<CanvasGroup>();
        group.interactable = false;
        group.blocksRaycasts = false;

        var panel = new GameObject("Background", typeof(RectTransform)) { layer = 5 };
        RectTransform rect = (RectTransform)panel.transform;
        rect.SetParent(transform, false);
        rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.78f);
        rect.pivot = new Vector2(0.5f, 0.5f);
        rect.sizeDelta = new Vector2(620f, 64f);
        background = panel.AddComponent<Image>();
        background.color = BackgroundColor;
        background.raycastTarget = false;

        var text = new GameObject("Message", typeof(RectTransform)) { layer = 5 };
        RectTransform t = (RectTransform)text.transform;
        t.SetParent(rect, false);
        t.anchorMin = Vector2.zero;
        t.anchorMax = Vector2.one;
        t.offsetMin = new Vector2(16f, 6f);
        t.offsetMax = new Vector2(-16f, -6f);
        label = text.AddComponent<Text>();
        label.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        label.fontSize = 28;
        label.fontStyle = FontStyle.Bold;
        label.alignment = TextAnchor.MiddleCenter;
        label.color = TextColor;
        label.raycastTarget = false;
        label.horizontalOverflow = HorizontalWrapMode.Overflow;
        Outline o = text.AddComponent<Outline>();
        o.effectColor = new Color(0f, 0f, 0f, 0.8f);
    }

    private void Update() => Advance(Time.unscaledDeltaTime);

    /// <summary>Advances the display by <paramref name="seconds"/> of real time (Update; tests drive it directly).</summary>
    public void Advance(float seconds)
    {
        if (remaining <= 0f) return;
        remaining = Mathf.Max(0f, remaining - Mathf.Max(0f, seconds));
        group.alpha = AlphaFor(remaining);
        if (remaining <= 0f) gameObject.SetActive(false);
    }

    private void OnDestroy()
    {
        if (instance == this) instance = null;
    }
}
