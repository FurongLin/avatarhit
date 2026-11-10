using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

// The drone's own display: a speech bubble beside it, a tag over the thing it asks about when it cannot point at
// it (with a bar that fills while the user's finger rests on it), and a meter that fills while the user stares at
// it. Everything sits on the UI layer, which VLM captures and raycasts skip, and turns to face the user at a
// constant angular size so it reads the same near and far.
[DisallowMultipleComponent]
public class DroneDialogUI : MonoBehaviour
{
    [Tooltip("The user's head; the display faces it. Falls back to the main camera.")]
    public Transform viewer;
    [Tooltip("Height of the bubble's title text as seen by the user, in degrees.")]
    [Range(.5f, 3f)] public float titleDegrees = 1.5f;

    const int TitleSize = 44, DetailSize = 34, HintSize = 28, TagSize = 64;
    const float BubbleWidth = 560f, BubbleGap = .15f, MeterAbove = .45f, TagAbove = .08f;
    const float MinScale = .0004f, MaxScale = .004f, CurrentTagEmphasis = 1.35f;
    // How often the bubble's place is checked against walls, in seconds; things this near the eyes (the user's own
    // hands) do not hide it.
    const float SpotCheckSeconds = .15f, NearEye = .4f;
    // The centre and the four corners of the bubble, where a line from the eyes must reach it unhidden.
    static readonly Vector2[] SightPoints = { Vector2.zero, new Vector2(1f, 1f), new Vector2(1f, -1f), new Vector2(-1f, 1f), new Vector2(-1f, -1f) };
    static readonly Color PanelColor = new Color(.03f, .05f, .08f, .92f);
    static readonly Color DetailColor = new Color(.6f, .9f, 1f), HintColor = new Color(1f, 1f, 1f, .7f);
    static readonly Color TagNormal = new Color(1f, 1f, 1f, .9f), TagCurrent = new Color(1f, .82f, .2f);
    static readonly Color MeterColor = new Color(1f, .7f, .2f);

    sealed class Tag
    {
        public Transform target;
        public Renderer[] renderers;
        public RectTransform rect, progress, progressFill;
        public Image background, pointer;
        public Text label;
        public float emphasis = 1f;
    }

    // Where the bubble stands by the drone, as the user sees it.
    enum Spot { Right, Left, Above, Front }

    Transform root;
    Font font;
    ClawDrone drone;
    RectTransform bubble, panel, tail, meter, meterFill;
    Text title, detail, hint;
    readonly List<Tag> tags = new List<Tag>();
    float clearAt = -1f, nextSpotCheck;
    Spot spot = Spot.Right;
    bool bubbleOnLeft;
    readonly RaycastHit[] sightHits = new RaycastHit[16];
    readonly Collider[] overlaps = new Collider[16];

    public void Say(string titleText, string detailText = null, string hintText = null)
    {
        Build();
        clearAt = -1f;
        SetText(title, titleText); SetText(detail, detailText); SetText(hint, hintText);
        bubble.gameObject.SetActive(true);
        // A new message is placed clear of walls from its first frame.
        nextSpotCheck = 0f;
    }

    // A short acknowledgement that disappears by itself.
    public void Flash(string titleText, float seconds = 2f)
    {
        Say(titleText);
        clearAt = Time.time + seconds;
    }

    // Like Say, but closing the conversation (Clear(true)) leaves it: it stays until the drone says something else.
    public void Notice(string titleText, string detailText = null, string hintText = null)
    {
        Say(titleText, detailText, hintText);
        clearAt = float.PositiveInfinity;
    }

    // keepFlash leaves a running acknowledgement (e.g. "Sorry, I can't do that.") to time out by itself, and a notice.
    public void Clear(bool keepFlash = false)
    {
        if (keepFlash && clearAt >= 0f) return;
        clearAt = -1f;
        if (bubble) bubble.gameObject.SetActive(false);
    }

    // 0..1 while the user stares at the drone; negative hides the meter.
    public void SetGazeProgress(float fraction)
    {
        if (fraction < 0f) { if (meter) meter.gameObject.SetActive(false); return; }
        Build();
        meterFill.anchorMax = new Vector2(Mathf.Clamp01(fraction), 1f);
        meter.gameObject.SetActive(true);
    }

    // Tags "1", "2", ... over the targets, or the same text over each when given.
    public void ShowTags(IList<Transform> targets, string text = null)
    {
        var labels = new string[targets.Count];
        for (int i = 0; i < labels.Length; i++) labels[i] = text ?? (i + 1).ToString();
        ShowLabeledTags(targets, labels);
    }

    // A tag over each target with its own text; HighlightTag indexes them in the same order.
    public void ShowLabeledTags(IList<Transform> targets, IList<string> labels)
    {
        ClearTags();
        Build();
        for (int i = 0; i < targets.Count; i++)
            if (targets[i]) tags.Add(CreateTag(targets[i], labels[i]));
        HighlightTag(-1);
    }

    public void HighlightTag(int index)
    {
        for (int i = 0; i < tags.Count; i++)
        {
            Tag marker = tags[i];
            marker.background.color = marker.pointer.color = i == index ? TagCurrent : TagNormal;
            marker.emphasis = i == index ? CurrentTagEmphasis : 1f;
        }
    }

    // 0..1 in the bar above a tag while a finger rests on its target; negative hides the bar.
    public void SetTagProgress(int index, float fraction)
    {
        if (index < 0 || index >= tags.Count) return;
        Tag marker = tags[index];
        bool shown = fraction >= 0f;
        if (marker.progress.gameObject.activeSelf != shown) marker.progress.gameObject.SetActive(shown);
        if (shown) marker.progressFill.anchorMax = new Vector2(Mathf.Clamp01(fraction), 1f);
    }

    public void ClearTags()
    {
        foreach (Tag marker in tags)
            if (marker.rect) Destroy(marker.rect.gameObject);
        tags.Clear();
    }

    void LateUpdate()
    {
        if (clearAt >= 0f && Time.time >= clearAt) Clear();
        Transform eye = viewer ? viewer : Camera.main ? Camera.main.transform : null;
        if (!eye || !root) return;
        if (bubble.gameObject.activeSelf) PlaceBubble(eye);
        if (meter.gameObject.activeSelf) Place(meter, transform.position + Vector3.up * MeterAbove, eye, 1f);
        foreach (Tag marker in tags)
        {
            bool visible = marker.target && marker.target.gameObject.activeInHierarchy;
            if (marker.rect.gameObject.activeSelf != visible) marker.rect.gameObject.SetActive(visible);
            if (visible) Place(marker.rect, TagAnchor(marker, eye), eye, marker.emphasis);
        }
    }

    // Beside the drone at its own height: above it, a drone flying near the ceiling would push its words into it.
    // Where the bubble would cut into a wall (or anything solid), or something stands between it and the user's eyes,
    // it goes to the drone's other side; with both sides hidden (a corner), above the drone, and failing that between
    // the drone and the user. It keeps its place while that stays clear, and goes back beside the drone once a side is
    // clear again.
    void PlaceBubble(Transform eye)
    {
        if (!drone) drone = GetComponent<ClawDrone>();
        Vector3 centre = drone ? transform.TransformPoint(drone.bodyCenter) : transform.position;
        Vector3 away = centre - eye.position;
        Vector3 right = Vector3.Cross(Vector3.up, away);
        right = right.sqrMagnitude > 1e-6f ? right.normalized : eye.right;
        if (Time.time >= nextSpotCheck)
        {
            nextSpotCheck = Time.time + SpotCheckSeconds;
            spot = ClearestSpot(eye, centre, right);
        }
        Place(bubble, SpotPosition(spot, eye, centre, right, out _), eye, 1f);
        // The tail points back at the drone; in front of it there is none.
        tail.gameObject.SetActive(spot != Spot.Front);
        tail.anchoredPosition = spot == Spot.Above ? new Vector2(0f, -.5f * PanelHeight)
            : new Vector2((spot == Spot.Left ? .5f : -.5f) * BubbleWidth, 0f);
    }

    float PanelHeight => panel ? Mathf.Max(panel.rect.height, 60f) : 120f;

    // The bubble's place now while nothing hides it there; otherwise the first clear one of: the side it was on, the
    // other side, above, in front; with none clear, the one hidden least.
    Spot ClearestSpot(Transform eye, Vector3 centre, Vector3 right)
    {
        int now = Hidden(eye, spot, centre, right);
        if (now == 0 && spot != Spot.Above && spot != Spot.Front)
            return spot;
        Spot best = spot;
        int fewest = now;
        for (int i = 0; i < 4; i++)
        {
            Spot option = i == 0 ? (bubbleOnLeft ? Spot.Left : Spot.Right) : i == 1 ? (bubbleOnLeft ? Spot.Right : Spot.Left)
                : i == 2 ? Spot.Above : Spot.Front;
            int hidden = option == spot ? now : Hidden(eye, option, centre, right);
            if (hidden < fewest || hidden == 0)
            {
                best = option;
                fewest = hidden;
            }
            if (fewest == 0)
                break;
        }
        if (best == Spot.Left || best == Spot.Right)
            bubbleOnLeft = best == Spot.Left;
        return best;
    }

    // The bubble's centre at a spot, and its size there in metres.
    Vector3 SpotPosition(Spot where, Transform eye, Vector3 centre, Vector3 right, out Vector2 size)
    {
        float radius = drone ? Mathf.Max(drone.bodyHalfExtents.x, drone.bodyHalfExtents.z) : .5f;
        float distance = Vector3.Distance(eye.position, centre);
        size = new Vector2(BubbleWidth, PanelHeight) * ScaleAt(distance);
        switch (where)
        {
            case Spot.Left:
            case Spot.Right:
                return centre + (where == Spot.Left ? -right : right) * (radius + BubbleGap + size.x * .5f);
            case Spot.Above:
                return centre + Vector3.up * ((drone ? drone.bodyHalfExtents.y : .2f) + BubbleGap + size.y * .5f);
            default:
                // Halfway to the user (at least 0.6 m from the eyes), a little below the line to the drone.
                Vector3 toward = (centre - eye.position) / Mathf.Max(distance, 1e-3f);
                float near = Mathf.Min(Mathf.Max(.6f, distance * .5f), Mathf.Max(.3f, distance - radius - BubbleGap));
                size = new Vector2(BubbleWidth, PanelHeight) * ScaleAt(near);
                return eye.position + toward * near + Vector3.down * size.y * .6f;
        }
    }

    // How hidden the bubble would be at a spot: 5 when it would cut into something solid, plus one for each of its
    // centre and corners that something stands in front of, as the user looks at it. The drone, what it carries,
    // the user's own hands (near the eyes) and the UI do not count.
    int Hidden(Transform eye, Spot where, Vector3 centre, Vector3 right)
    {
        Vector3 position = SpotPosition(where, eye, centre, right, out Vector2 size);
        Vector3 toward = position - eye.position;
        if (toward.sqrMagnitude < 1e-4f)
            return 0;
        Quaternion facing = Quaternion.LookRotation(toward, Vector3.up);
        int hidden = 0;
        int count = Physics.OverlapBoxNonAlloc(position, new Vector3(size.x * .5f, size.y * .5f, .02f), overlaps, facing,
            SolidLayers, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < count; i++)
            if (Counts(overlaps[i]))
            {
                hidden += 5;
                break;
            }
        Vector3 across = facing * Vector3.right * size.x * .45f, up = facing * Vector3.up * size.y * .45f;
        foreach (Vector2 corner in SightPoints)
            if (Obstructed(eye.position, position + across * corner.x + up * corner.y))
                hidden++;
        return hidden;
    }

    bool Obstructed(Vector3 from, Vector3 to)
    {
        Vector3 line = to - from;
        float length = line.magnitude;
        if (length <= NearEye)
            return false;
        int count = Physics.RaycastNonAlloc(new Ray(from, line / length), sightHits, length - .02f, SolidLayers,
            QueryTriggerInteraction.Ignore);
        for (int i = 0; i < count; i++)
            if (sightHits[i].distance > NearEye && Counts(sightHits[i].collider))
                return true;
        return false;
    }

    // Not the drone itself (with what it carries) nor the user's tracked hands and controllers.
    bool Counts(Collider part)
    {
        return part && !part.transform.IsChildOf(transform) && !part.GetComponentInParent<OVRCameraRig>();
    }

    static int SolidLayers => Physics.DefaultRaycastLayers & ~(1 << UILayer);

    // Keep TitleSize pixels at titleDegrees from the eye, so text neither shrinks far away nor swells up close.
    void Place(RectTransform rect, Vector3 position, Transform eye, float emphasis)
    {
        Vector3 away = position - eye.position;
        rect.position = position;
        rect.localScale = Vector3.one * ScaleAt(away.magnitude) * emphasis;
        if (away.sqrMagnitude > 1e-4f) rect.rotation = Quaternion.LookRotation(away, Vector3.up);
    }

    float ScaleAt(float distance)
    {
        return Mathf.Clamp(distance * Mathf.Tan(titleDegrees * Mathf.Deg2Rad) / TitleSize, MinScale, MaxScale);
    }

    // Over the thing and a little toward the user, so a claw pointing down at it does not hide the tag.
    static Vector3 TagAnchor(Tag marker, Transform eye)
    {
        bool found = false; Bounds bounds = default;
        foreach (Renderer part in marker.renderers)
        {
            if (!part || !part.enabled || !part.gameObject.activeInHierarchy) continue;
            if (found) bounds.Encapsulate(part.bounds); else { bounds = part.bounds; found = true; }
        }
        if (!found) return marker.target.position + Vector3.up * TagAbove;
        Vector3 top = new Vector3(bounds.center.x, bounds.max.y + TagAbove, bounds.center.z);
        Vector3 toward = eye.position - top;
        toward.y = 0f;
        if (toward.sqrMagnitude > 1e-4f) top += toward.normalized * Mathf.Min(bounds.extents.x, bounds.extents.z);
        return top;
    }

    // ---------- Construction ----------

    void Build()
    {
        if (root) return;
        font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        root = new GameObject(name + " Display").transform;

        bubble = CreateCanvas("Bubble", new Vector2(BubbleWidth, 10f), new Vector2(.5f, .5f));
        // A diamond on the edge facing the drone makes the panel read as the drone speaking.
        tail = CreateImage("Tail", bubble, new Vector2(34f, 34f), PanelColor).rectTransform;
        tail.localRotation = Quaternion.Euler(0f, 0f, 45f);
        Image background = CreateImage("Panel", bubble, new Vector2(BubbleWidth, 10f), PanelColor);
        panel = background.rectTransform;
        VerticalLayoutGroup layout = background.gameObject.AddComponent<VerticalLayoutGroup>();
        layout.padding = new RectOffset(28, 28, 18, 22);
        layout.spacing = 6f;
        layout.childAlignment = TextAnchor.UpperCenter;
        layout.childControlWidth = layout.childControlHeight = true;
        layout.childForceExpandWidth = true;
        layout.childForceExpandHeight = false;
        background.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
        title = CreateText("Title", panel, TitleSize, Color.white, FontStyle.Bold);
        detail = CreateText("Detail", panel, DetailSize, DetailColor, FontStyle.Normal);
        hint = CreateText("Hint", panel, HintSize, HintColor, FontStyle.Italic);
        bubble.gameObject.SetActive(false);

        meter = CreateCanvas("Gaze Meter", new Vector2(240f, 74f), new Vector2(.5f, 0f));
        RectTransform meterPanel = CreateImage("Panel", meter, new Vector2(240f, 74f), PanelColor).rectTransform;
        meterPanel.anchorMin = meterPanel.anchorMax = meterPanel.pivot = new Vector2(.5f, 0f);
        Text stop = CreateText("Label", meterPanel, 30, Color.white, FontStyle.Bold);
        stop.text = "Stop?";
        Stretch(stop.rectTransform, new Vector2(0f, .45f), Vector2.one);
        RectTransform track = CreateImage("Track", meterPanel, Vector2.zero, new Color(1f, 1f, 1f, .2f)).rectTransform;
        Stretch(track, new Vector2(.08f, .14f), new Vector2(.92f, .34f));
        meterFill = CreateImage("Fill", track, Vector2.zero, MeterColor).rectTransform;
        Stretch(meterFill, Vector2.zero, new Vector2(0f, 1f));
        meter.gameObject.SetActive(false);
    }

    Tag CreateTag(Transform target, string text)
    {
        var marker = new Tag { target = target, renderers = target.GetComponentsInChildren<Renderer>() };
        marker.rect = CreateCanvas("Tag " + text + " " + target.name, new Vector2(100f, 150f), new Vector2(.5f, 0f));
        marker.pointer = CreateImage("Pointer", marker.rect, new Vector2(30f, 30f), TagNormal);
        marker.pointer.rectTransform.anchorMin = marker.pointer.rectTransform.anchorMax = new Vector2(.5f, 0f);
        marker.pointer.rectTransform.anchoredPosition = new Vector2(0f, 22f);
        marker.pointer.rectTransform.localRotation = Quaternion.Euler(0f, 0f, 45f);
        marker.background = CreateImage("Background", marker.rect, new Vector2(100f, 100f), TagNormal);
        RectTransform square = marker.background.rectTransform;
        square.anchorMin = square.anchorMax = square.pivot = new Vector2(.5f, 0f);
        square.anchoredPosition = new Vector2(0f, 22f);
        marker.label = CreateText("Number", square, TagSize, Color.black, FontStyle.Bold);
        marker.label.text = text;
        marker.label.alignment = TextAnchor.MiddleCenter;
        Stretch(marker.label.rectTransform, Vector2.zero, Vector2.one);
        marker.progress = CreateImage("Progress", marker.rect, new Vector2(100f, 16f), PanelColor).rectTransform;
        marker.progress.anchorMin = marker.progress.anchorMax = marker.progress.pivot = new Vector2(.5f, 0f);
        marker.progress.anchoredPosition = new Vector2(0f, 130f);
        marker.progressFill = CreateImage("Fill", marker.progress, Vector2.zero, TagCurrent).rectTransform;
        Stretch(marker.progressFill, Vector2.zero, new Vector2(0f, 1f));
        marker.progress.gameObject.SetActive(false);
        return marker;
    }

    RectTransform CreateCanvas(string canvasName, Vector2 size, Vector2 pivot)
    {
        GameObject canvasObject = new GameObject(canvasName, typeof(RectTransform), typeof(Canvas));
        canvasObject.layer = UILayer;
        canvasObject.transform.SetParent(root, false);
        Canvas canvas = canvasObject.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.WorldSpace;
        canvas.sortingOrder = 130;
        RectTransform rect = canvasObject.GetComponent<RectTransform>();
        rect.sizeDelta = size;
        rect.pivot = pivot;
        return rect;
    }

    Image CreateImage(string imageName, Transform parent, Vector2 size, Color color)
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

    static void SetText(Text text, string value)
    {
        text.text = value ?? string.Empty;
        text.gameObject.SetActive(!string.IsNullOrWhiteSpace(value));
    }

    static int UILayer => Mathf.Max(0, LayerMask.NameToLayer("UI"));

    void OnDisable()
    {
        Clear();
        SetGazeProgress(-1f);
        ClearTags();
    }

    void OnDestroy()
    {
        if (root) Destroy(root.gameObject);
    }
}
