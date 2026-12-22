using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// What a base's aircraft line shows in the world: the aircraft in production, turning slowly above the hangar it will leave
/// from, with the time left and how many more are ordered. It only reads BaseAircraftProduction.Current, so consecutive
/// orders, cancellations, completion and the loss of the base need no bookkeeping here: the next aircraft simply takes the
/// place of the finished one, which rolls out of the hangar below (AircraftFlight.BeginLaunch).
/// </summary>
[DisallowMultipleComponent]
[AddComponentMenu("")]
public sealed class AircraftProductionDisplay : MonoBehaviour
{
    private const float TurnDegreesPerSecond = 24f;
    /// <summary>Below this size on screen (camera far away) nothing is shown: it would only be clutter.</summary>
    private const float MinPixels = 12f;

    private static Canvas canvas;
    private static Font font;

    private BaseAircraftProduction line;
    private Transform pivot, model;
    private MeshFilter filter;
    private MeshRenderer drawn;
    private Text label;
    private int shownSeconds = -1, shownWaiting = -1;

    /// <summary>The aircraft shown now, or null.</summary>
    public UnitDefinition Shown { get; private set; }
    public string LabelText => label != null ? label.text : string.Empty;
    public bool IsVisible => pivot != null && pivot.gameObject.activeSelf;
    public Vector3 Position => pivot != null ? pivot.position : Vector3.zero;

    internal static void Attach(BaseAircraftProduction owner)
    {
        if (!Application.isPlaying) return;
        if (!owner.TryGetComponent(out AircraftProductionDisplay d)) d = owner.gameObject.AddComponent<AircraftProductionDisplay>();
        d.line = owner;
        d.enabled = true;
    }

    private void LateUpdate()
    {
        BaseAircraftProduction.Order o = line != null ? line.Current : null;
        if (o == null || !o.Definition.IsAirborne)
        {
            Hide();
            Shown = null;
            enabled = false; // the next order switches it on again
            return;
        }

        if (pivot == null) Create();
        if (Shown != o.Definition) Take(o.Definition);
        Bounds hangar = line.NextHangar();
        float lift = 0.35f + o.Definition.footprintRadius * 0.6f;
        pivot.position = new Vector3(hangar.center.x, hangar.max.y + lift, hangar.center.z);
        pivot.rotation = Quaternion.Euler(0f, Time.time * TurnDegreesPerSecond, 0f);

        Camera cam = CombatEffects.View;
        Vector3 top = pivot.position + Vector3.up * 0.3f;
        bool visible = cam != null && CombatEffects.IsWorthDrawing(pivot.position, o.Definition.footprintRadius * 2f * CombatEffects.MinEffectPixels / MinPixels);
        if (pivot.gameObject.activeSelf != visible) pivot.gameObject.SetActive(visible);
        if (label.gameObject.activeSelf != visible) label.gameObject.SetActive(visible);
        if (!visible) return;
        Vector3 at = cam.WorldToScreenPoint(top);
        float scale = canvas.scaleFactor > 0f ? canvas.scaleFactor : 1f;
        ((RectTransform)label.transform).anchoredPosition = new Vector2(at.x, at.y) / scale;

        int seconds = Mathf.CeilToInt((float)o.RemainingSeconds), waiting = line.Count - 1;
        if (seconds == shownSeconds && waiting == shownWaiting) return; // the text changes once a second, not every frame
        shownSeconds = seconds;
        shownWaiting = waiting;
        label.text = $"{o.Definition.displayName}\n<size=17><b>{FlakBuildOptionConfig.FormatRemaining(seconds)}</b></size>" + (waiting > 0 ? $"\n+{waiting} in queue" : string.Empty);
    }

    /// <summary>The mesh and material of the aircraft's own prefab, so what is shown is what will fly out.</summary>
    private void Take(UnitDefinition d)
    {
        Shown = d;
        shownSeconds = -1;
        Transform source = d.prefab != null ? d.prefab.transform.Find("Airframe") : null;
        if (source == null) { filter.sharedMesh = null; return; }
        model.localPosition = source.localPosition;
        model.localRotation = source.localRotation;
        model.localScale = source.localScale;
        filter.sharedMesh = source.GetComponent<MeshFilter>().sharedMesh;
        drawn.sharedMaterial = source.GetComponent<MeshRenderer>().sharedMaterial;
    }

    private void Create()
    {
        pivot = new GameObject("Aircraft In Production").transform;
        model = new GameObject("Model").transform;
        model.SetParent(pivot, false);
        filter = model.gameObject.AddComponent<MeshFilter>();
        drawn = model.gameObject.AddComponent<MeshRenderer>();
        drawn.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        if (canvas == null)
        {
            var root = new GameObject("Aircraft Production Labels", typeof(RectTransform)) { layer = 5 };
            DontDestroyOnLoad(root);
            canvas = root.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 9; // under the group labels, the HUD and the menus
            font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        }

        var go = new GameObject("Aircraft Production Label", typeof(RectTransform)) { layer = 5 };
        go.transform.SetParent(canvas.transform, false);
        label = go.AddComponent<Text>();
        label.font = font;
        label.fontSize = 13;
        label.alignment = TextAnchor.LowerCenter;
        label.color = new Color(0.88f, 0.94f, 1f, 1f);
        label.raycastTarget = false;
        label.supportRichText = true;
        label.horizontalOverflow = HorizontalWrapMode.Overflow;
        label.verticalOverflow = VerticalWrapMode.Overflow;
        var outline = go.AddComponent<Outline>();
        outline.effectColor = new Color(0f, 0f, 0f, 0.9f);
        outline.effectDistance = new Vector2(1.2f, -1.2f);
        var rect = (RectTransform)go.transform;
        rect.anchorMin = rect.anchorMax = Vector2.zero;
        rect.pivot = new Vector2(0.5f, 0f);
        rect.sizeDelta = new Vector2(160f, 40f);
    }

    private void Hide()
    {
        if (pivot != null) pivot.gameObject.SetActive(false);
        if (label != null) label.gameObject.SetActive(false);
    }

    private void OnDisable() => Hide();

    private void OnDestroy()
    {
        if (pivot != null) Destroy(pivot.gameObject);
        if (label != null) Destroy(label.gameObject);
    }
}
