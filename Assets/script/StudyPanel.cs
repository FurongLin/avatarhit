using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using UnityEngine.XR;

// A panel of the user study: a title, a few lines of text and up to four buttons. In the headset it floats where it
// was placed (relative to the eyes when shown, within reach) and a button is pressed by touching it with a fingertip,
// or with a controller's tip; on a flat screen it is clicked with the mouse. A button can also have a key, for the
// experimenter. It sits on the UI layer, which VLM captures and target raycasts skip.
[DisallowMultipleComponent]
public class StudyPanel : MonoBehaviour
{
    public struct Button
    {
        public string label, detail;
        public Key key;

        public Button(string label, string detail = null, Key key = Key.None)
        {
            this.label = label;
            this.detail = detail;
            this.key = key;
        }
    }

    // The index of the pressed button.
    public event Action<int> Pressed;

    [Tooltip("Where the panel floats when shown: metres to the right, up and forward of the eyes, turned with the head " +
        "about the vertical only.")]
    public Vector3 placement = new Vector3(0f, -.2f, .45f);
    [Tooltip("Width in pixels, which are millimetres in the headset.")]
    public float width = 440f;
    [Tooltip("On a flat screen: the point of the screen (0..1) the panel is pinned to by the same point of itself, an " +
        "offset in reference pixels, and a scale.")]
    public Vector2 screenAnchor = new Vector2(.5f, .5f);
    public Vector2 screenOffset;
    public float screenScale = 1.4f;

    // Pixels; metres for touching: how near the surface a fingertip touches (front) or presses through (behind).
    const float ButtonHeight = 96f, TouchFront = .02f, TouchBehind = .05f, HoverFront = .1f;
    const int TitleSize = 24, BodySize = 16, LabelSize = 26, CrowdedLabelSize = 21, DetailSize = 13;
    // A pressed button shows for this long before it counts, so the user sees what they pressed.
    const float PressShowSeconds = .3f;
    static readonly Color PanelColor = new Color(.03f, .05f, .08f, .92f), DetailColor = new Color(.75f, .9f, 1f);
    static readonly Color ButtonColor = new Color(.16f, .3f, .48f), HoverColor = new Color(.3f, .5f, .78f);
    static readonly Color PressedColor = new Color(1f, .82f, .2f);

    Transform eye;
    HandGestureInput hands;
    Canvas canvas;
    RectTransform panel, row;
    Text title, body;
    Font font;
    readonly List<RectTransform> buttons = new List<RectTransform>();
    readonly List<Image> backgrounds = new List<Image>();
    readonly List<Text> labels = new List<Text>(), details = new List<Text>();
    readonly List<Vector3> tips = new List<Vector3>();
    Button[] specs = new Button[0];
    bool inHeadset, placed, armed;
    int touchedButton = -1, touchFrames, pressedButton = -1;
    float pressedAt = -1f;

    static bool Headset => XRSettings.enabled && XRSettings.isDeviceActive;

    public bool Visible => canvas != null && canvas.gameObject.activeSelf;

    // Shows the panel with this text and these buttons, placed afresh in front of the user.
    public void Show(Transform viewer, HandGestureInput handInput, string titleText, string bodyText, params Button[] buttonSpecs)
    {
        eye = viewer;
        hands = handInput;
        if (canvas == null)
            Build();
        SetContent(titleText, bodyText, buttonSpecs);
        canvas.gameObject.SetActive(true);
        ApplyMode(Headset);
    }

    // New text and buttons where the panel already is.
    public void SetContent(string titleText, string bodyText, params Button[] buttonSpecs)
    {
        if (canvas == null)
            Build();
        title.text = titleText ?? string.Empty;
        body.text = bodyText ?? string.Empty;
        body.gameObject.SetActive(!string.IsNullOrEmpty(bodyText));
        SetButtons(buttonSpecs);
        pressedAt = -1f;
        pressedButton = touchedButton = -1;
        touchFrames = 0;
        // A finger already on a button when it appears has to leave it before it can press.
        armed = false;
        Paint(-1);
    }

    public void Hide()
    {
        if (canvas != null)
            canvas.gameObject.SetActive(false);
    }

    // Presses a button as a touch does (also for automated tests).
    public void Press(int index)
    {
        if (index < 0 || index >= specs.Length || pressedAt >= 0f)
            return;
        pressedButton = index;
        pressedAt = Time.unscaledTime;
        Paint(-1);
    }

    void Update()
    {
        if (canvas == null || !canvas.gameObject.activeSelf)
            return;
        if (pressedAt >= 0f)
        {
            if (Time.unscaledTime - pressedAt < PressShowSeconds)
                return;
            int pressed = pressedButton;
            pressedAt = -1f;
            pressedButton = -1;
            Paint(-1);
            try { Pressed?.Invoke(pressed); }
            catch (Exception exception) { Debug.LogException(exception, this); }
            return;
        }
        if (Headset != inHeadset)
            ApplyMode(!inHeadset);
        int hovered = -1, touched = -1;
        if (inHeadset)
        {
            Place();
            if (placed && hands != null && hands.isActiveAndEnabled)
            {
                hands.GetIndexTips(tips);
                FindTouch(out hovered, out touched);
            }
        }
        else if (Mouse.current != null)
        {
            Vector2 pointer = Mouse.current.position.ReadValue();
            for (int i = 0; i < specs.Length; i++)
                if (RectTransformUtility.RectangleContainsScreenPoint(buttons[i], pointer, null))
                {
                    hovered = i;
                    if (Mouse.current.leftButton.wasPressedThisFrame)
                        touched = i;
                }
        }
        if (touched < 0)
            armed = true;
        // A touch counts when it holds for two frames, so a tracking jump does not press.
        touchFrames = touched >= 0 && touched == touchedButton ? touchFrames + 1 : touched >= 0 ? 1 : 0;
        touchedButton = touched;
        Keyboard keys = Keyboard.current;
        for (int i = 0; i < specs.Length; i++)
            if (keys != null && specs[i].key != Key.None && keys[specs[i].key].wasPressedThisFrame)
            {
                Press(i);
                return;
            }
        if (touched >= 0 && armed && (!inHeadset || touchFrames >= 2))
            Press(touched);
        else
            Paint(hovered);
    }

    // Where placement puts it once the headset is tracked. It stays there rather than following the head; taking the
    // headset off and putting it on again places it anew. Until the headset is tracked the eye sits at the rig's origin,
    // and nothing floats there or at the desk.
    void Place()
    {
        if (eye == null)
            return;
        if (OVRManager.instance != null && !OVRManager.instance.isUserPresent)
            placed = false;
        else if (!placed && eye.localPosition.sqrMagnitude > 1e-6f)
        {
            Vector3 forward = eye.forward;
            forward.y = 0f;
            forward = forward.sqrMagnitude > 1e-4f ? forward.normalized : Vector3.forward;
            Vector3 right = Vector3.Cross(Vector3.up, forward);
            Vector3 position = eye.position + right * placement.x + Vector3.up * placement.y + forward * placement.z;
            canvas.transform.SetPositionAndRotation(position, Quaternion.LookRotation(position - eye.position, Vector3.up));
            placed = true;
        }
        if (panel.gameObject.activeSelf != placed)
            panel.gameObject.SetActive(placed);
    }

    // A fingertip over a button and at its surface touches it; a little in front of it, hovers over it.
    void FindTouch(out int hovered, out int touched)
    {
        hovered = touched = -1;
        for (int i = 0; i < specs.Length; i++)
            foreach (Vector3 tip in tips)
            {
                // Button space is in pixels; the user's side of the panel is -z.
                Vector3 local = buttons[i].InverseTransformPoint(tip);
                if (!buttons[i].rect.Contains(new Vector2(local.x, local.y)))
                    continue;
                float depth = local.z * buttons[i].lossyScale.z;
                if (depth >= -TouchFront && depth <= TouchBehind)
                    touched = i;
                else if (depth < -TouchFront && depth >= -HoverFront)
                    hovered = i;
            }
    }

    void Paint(int hovered)
    {
        for (int i = 0; i < backgrounds.Count; i++)
            backgrounds[i].color = i == pressedButton ? PressedColor : i == hovered ? HoverColor : ButtonColor;
    }

    void ApplyMode(bool headset)
    {
        inHeadset = headset;
        placed = false;
        // In the headset it shows once placed in front of the user.
        panel.gameObject.SetActive(!headset);
        RectTransform rect = canvas.GetComponent<RectTransform>();
        if (headset)
        {
            canvas.renderMode = RenderMode.WorldSpace;
            canvas.worldCamera = eye != null ? eye.GetComponent<Camera>() : Camera.main;
            rect.sizeDelta = new Vector2(width, 300f);
            rect.localScale = Vector3.one * .001f;
            panel.anchorMin = panel.anchorMax = panel.pivot = new Vector2(.5f, .5f);
            panel.anchoredPosition = Vector2.zero;
            panel.localScale = Vector3.one;
        }
        else
        {
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.worldCamera = null;
            panel.anchorMin = panel.anchorMax = panel.pivot = screenAnchor;
            panel.anchoredPosition = screenOffset;
            panel.localScale = Vector3.one * screenScale;
        }
    }

    // ---------- Construction ----------

    void Build()
    {
        font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        // A scene root, so its size in the headset does not depend on the scale of whatever holds this component.
        GameObject canvasObject = new GameObject(name + " Canvas", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler));
        canvasObject.layer = UILayer;
        canvas = canvasObject.GetComponent<Canvas>();
        canvas.sortingOrder = 150;
        CanvasScaler scaler = canvasObject.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1280f, 720f);
        scaler.matchWidthOrHeight = .5f;

        panel = CreateImage("Panel", canvasObject.transform, new Vector2(width, 100f), PanelColor).rectTransform;
        VerticalLayoutGroup layout = panel.gameObject.AddComponent<VerticalLayoutGroup>();
        layout.padding = new RectOffset(18, 18, 14, 18);
        layout.spacing = 8f;
        layout.childAlignment = TextAnchor.UpperCenter;
        layout.childControlWidth = layout.childControlHeight = true;
        layout.childForceExpandWidth = true;
        layout.childForceExpandHeight = false;
        panel.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
        title = CreateText("Title", panel, TitleSize, Color.white, FontStyle.Bold);
        body = CreateText("Body", panel, BodySize, DetailColor, FontStyle.Normal);

        GameObject rowObject = new GameObject("Buttons", typeof(RectTransform), typeof(HorizontalLayoutGroup), typeof(LayoutElement));
        rowObject.layer = UILayer;
        row = rowObject.GetComponent<RectTransform>();
        row.SetParent(panel, false);
        HorizontalLayoutGroup buttonRow = rowObject.GetComponent<HorizontalLayoutGroup>();
        buttonRow.spacing = 10f;
        buttonRow.childControlWidth = buttonRow.childControlHeight = true;
        buttonRow.childForceExpandWidth = buttonRow.childForceExpandHeight = true;
        rowObject.GetComponent<LayoutElement>().preferredHeight = ButtonHeight;
        canvasObject.SetActive(false);
    }

    void SetButtons(Button[] buttonSpecs)
    {
        specs = buttonSpecs ?? new Button[0];
        while (buttons.Count < specs.Length)
            AddButton();
        int labelSize = specs.Length > 2 ? CrowdedLabelSize : LabelSize;
        for (int i = 0; i < buttons.Count; i++)
        {
            bool used = i < specs.Length;
            buttons[i].gameObject.SetActive(used);
            if (!used)
                continue;
            labels[i].text = specs[i].label ?? string.Empty;
            labels[i].fontSize = labelSize;
            details[i].text = specs[i].detail ?? string.Empty;
        }
        row.gameObject.SetActive(specs.Length > 0);
    }

    void AddButton()
    {
        Image back = CreateImage("Button", row, new Vector2(100f, ButtonHeight), ButtonColor);
        Text label = CreateText("Label", back.rectTransform, LabelSize, Color.white, FontStyle.Bold);
        label.alignment = TextAnchor.MiddleCenter;
        Stretch(label.rectTransform, new Vector2(0f, .42f), Vector2.one);
        Text detail = CreateText("Detail", back.rectTransform, DetailSize, DetailColor, FontStyle.Normal);
        Stretch(detail.rectTransform, new Vector2(0f, .04f), new Vector2(1f, .46f));
        buttons.Add(back.rectTransform);
        backgrounds.Add(back);
        labels.Add(label);
        details.Add(detail);
    }

    static Image CreateImage(string imageName, Transform parent, Vector2 size, Color color)
    {
        GameObject imageObject = new GameObject(imageName, typeof(RectTransform), typeof(Image));
        imageObject.layer = UILayer;
        RectTransform rect = imageObject.GetComponent<RectTransform>();
        rect.SetParent(parent, false);
        rect.sizeDelta = size;
        Image image = imageObject.GetComponent<Image>();
        image.color = color;
        image.raycastTarget = false;
        return image;
    }

    Text CreateText(string textName, Transform parent, int size, Color color, FontStyle style)
    {
        GameObject textObject = new GameObject(textName, typeof(RectTransform), typeof(Text));
        textObject.layer = UILayer;
        textObject.transform.SetParent(parent, false);
        Text text = textObject.GetComponent<Text>();
        text.font = font;
        text.fontSize = size;
        text.fontStyle = style;
        text.color = color;
        text.alignment = TextAnchor.UpperCenter;
        text.horizontalOverflow = HorizontalWrapMode.Wrap;
        text.verticalOverflow = VerticalWrapMode.Overflow;
        text.supportRichText = false;
        text.raycastTarget = false;
        return text;
    }

    static void Stretch(RectTransform rect, Vector2 anchorMin, Vector2 anchorMax)
    {
        rect.anchorMin = anchorMin;
        rect.anchorMax = anchorMax;
        rect.offsetMin = rect.offsetMax = Vector2.zero;
    }

    static int UILayer => Mathf.Max(0, LayerMask.NameToLayer("UI"));

    void OnDestroy()
    {
        if (canvas != null)
            Destroy(canvas.gameObject);
    }
}
