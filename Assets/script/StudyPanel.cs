using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using UnityEngine.XR;

// A panel of the user study: a title, instructions and an action row or a matrix of choices. In the headset it floats where it
// was placed (relative to the eyes when shown, within reach) and stays there. A button is pressed by touching it with a
// fingertip, or with a controller's tip, or from afar with a ray (PanelPointers: a controller's trigger, a hand's
// pinch); on a flat screen it is clicked with the mouse. A button can also have a key,
// for the experimenter. New buttons are dimmed and cannot be pressed for pressDelaySeconds, so the touch that pressed
// the previous panel's button does not press the next one too. It sits on the UI layer, which VLM captures and target
// raycasts skip.
[DisallowMultipleComponent]
public class StudyPanel : MonoBehaviour
{
    public struct Button
    {
        public string label, detail;
        public Key key;
        public bool enabled, selected;

        public Button(string label, string detail = null, Key key = Key.None, bool enabled = true, bool selected = false)
        {
            this.label = label;
            this.detail = detail;
            this.key = key;
            this.enabled = enabled;
            this.selected = selected;
        }
    }

    // Optional rows share exactly the same pointer, touch and mouse handling as the standard buttons.
    public struct Row
    {
        public string text;
        public Button[] buttons;
        public float labelWidth, height;

        public Row(string text, Button[] buttons, float labelWidth = 300f, float height = 96f)
        {
            this.text = text;
            this.buttons = buttons;
            this.labelWidth = labelWidth;
            this.height = height;
        }
    }

    sealed class RowView
    {
        public RectTransform root, choices;
        public Text text;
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
    [Tooltip("Seconds after new buttons show (or the panel is placed in front of the user) before they can be pressed, " +
        "by touch, click or key; they are dimmed until then. A finger still on a button by then has to leave it first.")]
    public float pressDelaySeconds = .6f;

    // Pixels; metres for touching: how near the surface a fingertip touches (front) or presses through (behind).
    const float ButtonHeight = 96f, TouchFront = .02f, TouchBehind = .05f, HoverFront = .1f;
    const int TitleSize = 24, BodySize = 16, LabelSize = 26, CrowdedLabelSize = 21, DetailSize = 13;
    // A pressed button shows for this long before it counts, so the user sees what they pressed.
    const float PressShowSeconds = .3f;
    static readonly Color PanelColor = new Color(.03f, .05f, .08f, .92f), DetailColor = new Color(.75f, .9f, 1f);
    static readonly Color ButtonColor = new Color(.16f, .3f, .48f), HoverColor = new Color(.3f, .5f, .78f);
    static readonly Color PressedColor = new Color(1f, .82f, .2f), WaitingColor = new Color(.09f, .15f, .23f);
    static readonly Color SelectedColor = new Color(.05f, .53f, .52f);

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
    readonly List<RowView> contentRows = new List<RowView>();
    Button[] specs = new Button[0];
    bool inHeadset, placed, armed;
    int touchedButton = -1, touchFrames, pressedButton = -1, rayButton = -1, rayFrame = -1;
    float pressedAt = -1f, shownAt;
    // Where the eyes were and looked (level) when placed, and the placement the panel stands at from there.
    Vector3 placedEye, placedForward, placedAt;
    static readonly List<StudyPanel> all = new List<StudyPanel>();

    static bool Headset => XRSettings.enabled && XRSettings.isDeviceActive;

    // New buttons can be pressed once they have shown for pressDelaySeconds.
    bool Ready => Time.unscaledTime - shownAt >= pressDelaySeconds;

    public bool Visible => canvas != null && canvas.gameObject.activeSelf;

    public void ShowRows(Transform viewer, HandGestureInput handInput, string titleText, string bodyText,
        Row[] rows, params Button[] footerButtons)
    {
        eye = viewer;
        hands = handInput;
        if (canvas == null)
            Build();
        SetRowsContent(titleText, bodyText, rows, footerButtons);
        canvas.gameObject.SetActive(true);
        ApplyMode(Headset);
    }

    // Choice indices are flattened in row order, followed by the footer's button indices.
    public void SetRowsContent(string titleText, string bodyText, Row[] rows, params Button[] footerButtons)
    {
        if (canvas == null)
            Build();
        rows = rows ?? new Row[0];
        footerButtons = footerButtons ?? new Button[0];
        var flattened = new List<Button>();
        foreach (Row content in rows)
            if (content.buttons != null)
                flattened.AddRange(content.buttons);
        flattened.AddRange(footerButtons);
        SetContent(titleText, bodyText, flattened.ToArray());
        while (contentRows.Count < rows.Length)
            AddContentRow();
        int index = 0;
        for (int i = 0; i < contentRows.Count; i++)
        {
            RowView view = contentRows[i];
            bool active = i < rows.Length;
            view.root.gameObject.SetActive(active);
            if (!active)
                continue;
            Row content = rows[i];
            view.root.SetSiblingIndex(2 + i);
            view.root.GetComponent<LayoutElement>().preferredHeight = content.height;
            view.text.text = content.text ?? string.Empty;
            view.text.gameObject.SetActive(!string.IsNullOrEmpty(content.text));
            view.text.GetComponent<LayoutElement>().preferredWidth = content.labelWidth;
            int count = content.buttons != null ? content.buttons.Length : 0;
            for (int choice = 0; choice < count; choice++, index++)
                buttons[index].SetParent(view.choices, false);
        }
        row.SetAsLastSibling();
        row.gameObject.SetActive(footerButtons.Length > 0);
        LayoutRebuilder.ForceRebuildLayoutImmediate(panel);
        Paint(-1);
    }

    // Updates instructions or progress without disarming buttons or moving the panel.
    public void SetBody(string bodyText)
    {
        if (body == null)
            return;
        body.text = bodyText ?? string.Empty;
        body.gameObject.SetActive(!string.IsNullOrEmpty(bodyText));
    }

    public void SetButtonState(int index, bool enabled, bool selected)
    {
        if (index < 0 || index >= specs.Length)
            return;
        specs[index].enabled = enabled;
        specs[index].selected = selected;
        Paint(-1);
    }

    public void RequireTouchRelease() => armed = false;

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
        foreach (RowView view in contentRows)
            view.root.gameObject.SetActive(false);
        title.text = titleText ?? string.Empty;
        body.text = bodyText ?? string.Empty;
        body.gameObject.SetActive(!string.IsNullOrEmpty(bodyText));
        SetButtons(buttonSpecs);
        pressedAt = -1f;
        pressedButton = touchedButton = -1;
        touchFrames = 0;
        Disarm();
        Paint(-1);
    }

    // The buttons wait pressDelaySeconds from now, and a finger already on one has to leave it before it can press.
    void Disarm()
    {
        shownAt = Time.unscaledTime;
        armed = false;
    }

    public void Hide()
    {
        if (canvas != null)
            canvas.gameObject.SetActive(false);
    }

    // Presses a button as a touch does (also for automated tests); not while the buttons still wait.
    public bool Press(int index)
    {
        if (!Visible || index < 0 || index >= specs.Length || !specs[index].enabled || pressedAt >= 0f || !Ready)
            return false;
        pressedButton = index;
        pressedAt = Time.unscaledTime;
        Paint(-1);
        return true;
    }

    // The panel nearest along the ray that it falls on in the headset, from the front, and the button there (-1: none).
    public static bool Raycast(Ray ray, out StudyPanel hit, out int button, out float distance)
    {
        hit = null;
        button = -1;
        distance = float.MaxValue;
        foreach (StudyPanel candidate in all)
            if (candidate && candidate.Hit(ray, out int under, out float along) && along < distance)
            {
                hit = candidate;
                button = under;
                distance = along;
            }
        return hit != null;
    }

    // The way the panel faces the user, for a ray's cursor.
    public Vector3 Facing => -panel.forward;

    // A ray is on this button this frame (PanelPointers runs before the panels): it shows as hovered.
    public void PointAt(int button)
    {
        rayButton = button;
        rayFrame = Time.frameCount;
    }

    bool Hit(Ray ray, out int button, out float distance)
    {
        button = -1;
        distance = 0f;
        if (!inHeadset || !placed || !Visible)
            return false;
        // The user's side is -z: a ray from there goes along +z.
        float along = Vector3.Dot(ray.direction, panel.forward);
        if (along <= 1e-4f)
            return false;
        distance = Vector3.Dot(panel.position - ray.origin, panel.forward) / along;
        if (distance <= 0f)
            return false;
        Vector3 point = ray.GetPoint(distance);
        Vector3 local = panel.InverseTransformPoint(point);
        if (!panel.rect.Contains(new Vector2(local.x, local.y)))
            return false;
        for (int i = 0; i < specs.Length; i++)
        {
            local = buttons[i].InverseTransformPoint(point);
            if (buttons[i].rect.Contains(new Vector2(local.x, local.y)))
                button = i;
        }
        return true;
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
            if (hovered < 0 && rayFrame == Time.frameCount)
                hovered = rayButton;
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
        // A touch while the buttons wait does not count, nor when it is still there once they are ready.
        else if (!Ready)
            armed = false;
        // A touch counts when it holds for two frames, so a tracking jump does not press.
        touchFrames = touched >= 0 && touched == touchedButton ? touchFrames + 1 : touched >= 0 ? 1 : 0;
        touchedButton = touched;
        Keyboard keys = Keyboard.current;
        for (int i = 0; i < specs.Length; i++)
            if (keys != null && specs[i].key != Key.None && keys[specs[i].key].wasPressedThisFrame && Press(i))
                return;
        if (touched >= 0 && armed && (!inHeadset || touchFrames >= 2))
            Press(touched);
        else
            Paint(hovered);
    }

    // Where placement puts it once the headset is tracked. It stays there rather than following the head; taking the
    // headset off and putting it on again places it anew. Until the headset is tracked the eye sits at the rig's origin,
    // and nothing floats there. Placement changed in Play mode moves it at once, from where the eyes were when placed.
    void Place()
    {
        if (eye == null)
            return;
        if (OVRManager.instance != null && !OVRManager.instance.isUserPresent)
            placed = false;
        else if (!placed && eye.localPosition.sqrMagnitude > 1e-6f)
        {
            placedEye = eye.position;
            placedForward = eye.forward;
            placedForward.y = 0f;
            placedForward = placedForward.sqrMagnitude > 1e-4f ? placedForward.normalized : Vector3.forward;
            StandAtPlacement();
            placed = true;
            // The user sees the buttons only now.
            Disarm();
        }
        else if (placed && placement != placedAt)
            StandAtPlacement();
        if (panel.gameObject.activeSelf != placed)
            panel.gameObject.SetActive(placed);
    }

    void StandAtPlacement()
    {
        Vector3 right = Vector3.Cross(Vector3.up, placedForward);
        Vector3 position = placedEye + right * placement.x + Vector3.up * placement.y + placedForward * placement.z;
        canvas.transform.SetPositionAndRotation(position, Quaternion.LookRotation(position - placedEye, Vector3.up));
        placedAt = placement;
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
        bool ready = Ready;
        for (int i = 0; i < backgrounds.Count; i++)
            backgrounds[i].color = i == pressedButton ? PressedColor
                : i >= specs.Length || !ready || !specs[i].enabled ? WaitingColor
                : specs[i].selected ? SelectedColor : i == hovered ? HoverColor : ButtonColor;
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
        all.Add(this);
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
            buttons[i].SetParent(row, false);
        }
        row.gameObject.SetActive(specs.Length > 0);
    }

    void AddContentRow()
    {
        var rootObject = new GameObject("Question Row", typeof(RectTransform), typeof(HorizontalLayoutGroup), typeof(LayoutElement));
        rootObject.layer = UILayer;
        RectTransform root = rootObject.GetComponent<RectTransform>();
        root.SetParent(panel, false);
        HorizontalLayoutGroup layout = rootObject.GetComponent<HorizontalLayoutGroup>();
        layout.spacing = 14f;
        layout.childControlWidth = layout.childControlHeight = true;
        layout.childForceExpandWidth = false;
        layout.childForceExpandHeight = true;
        Text text = CreateText("Statement", root, 20, Color.white, FontStyle.Normal);
        text.alignment = TextAnchor.MiddleLeft;
        LayoutElement textLayout = text.gameObject.AddComponent<LayoutElement>();
        textLayout.preferredWidth = 300f;
        textLayout.flexibleWidth = 0f;
        var choicesObject = new GameObject("Choices", typeof(RectTransform), typeof(HorizontalLayoutGroup), typeof(LayoutElement));
        choicesObject.layer = UILayer;
        RectTransform choices = choicesObject.GetComponent<RectTransform>();
        choices.SetParent(root, false);
        choicesObject.GetComponent<LayoutElement>().flexibleWidth = 1f;
        HorizontalLayoutGroup choicesLayout = choicesObject.GetComponent<HorizontalLayoutGroup>();
        choicesLayout.spacing = 6f;
        choicesLayout.childControlWidth = choicesLayout.childControlHeight = true;
        choicesLayout.childForceExpandWidth = choicesLayout.childForceExpandHeight = true;
        contentRows.Add(new RowView { root = root, choices = choices, text = text });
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
        all.Remove(this);
        if (canvas != null)
            Destroy(canvas.gameObject);
    }
}
