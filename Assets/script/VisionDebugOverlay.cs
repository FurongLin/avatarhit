using UnityEngine;
using UnityEngine.UI;
using UnityEngine.XR;

// Optional diagnostics only. Image points belong to the frozen capture;
// world markers belong to the actual Physics.Raycast hit positions.
public class VisionDebugOverlay : MonoBehaviour
{
    private static readonly Color ObjectColor = new Color(1f, 0.55f, 0.15f);
    private static readonly Color DestinationColor = new Color(0.15f, 0.9f, 1f);
    private static readonly Color GoodColor = new Color(0.35f, 1f, 0.55f);
    private static readonly Color BadColor = new Color(1f, 0.4f, 0.4f);
    private static readonly Vector2 PanelSize = new Vector2(440f, 550f);
    private static readonly Vector2 ImageSize = new Vector2(408f, 306f);

    [Tooltip("The VLM screenshot and diagnostic panel is pinned to this world-space anchor (the wall behind the user's starting position in the study " +
        "scene). Found by name when empty; without it the panel follows the headset or uses a screen overlay.")]
    [SerializeField] private Transform headsetAnchor;
    private const string HeadsetAnchorName = "Vision Panel Anchor";

    private bool visible = true;
    private bool uiInWorldSpace;
    private bool uiCreationFailed;
    private Camera viewCamera;
    private Font font;
    private Canvas previewCanvas;
    private RectTransform previewPanel;
    private RawImage snapshotImage;
    // A copy of the image sent to the VLM, made on the GPU (no JPEG decoding in the frame).
    private RenderTexture snapshotTexture;
    private RectTransform objectPoint;
    private RectTransform destinationPoint;
    private Text objectCoordinates;
    private Text destinationCoordinates;
    private Text objectResult;
    private Text destinationResult;
    private Text messageText;
    private Text titleText;
    // Each image sent to the VLM gets the next number, so a new one shows as new even when the view did not change.
    private int captureNumber;
    private int captureImageId;
    private Canvas objectWorldMarker;
    private Canvas destinationWorldMarker;
    private Vector3 objectHitPoint;
    private Vector3 destinationHitPoint;

    // The image as rendered for the VLM (its JPEG is made from the same pixels), copied so the caller may free it.
    public void ShowCapture(Texture image, Camera camera)
    {
        ClearDisplay();
        viewCamera = camera;
        if (!CanShow() || !EnsureDisplay() || image == null)
            return;

        try
        {
            snapshotTexture = new RenderTexture(image.width, image.height, 0, RenderTextureFormat.ARGB32) { name = "VLM image preview" };
            Graphics.Blit(image, snapshotTexture);
            captureImageId = image.GetInstanceID();
            snapshotImage.texture = snapshotTexture;
            snapshotImage.enabled = true;
            captureNumber++;
            titleText.text = "VLM image #" + captureNumber + "  (" + System.DateTime.Now.ToString("HH:mm:ss") + ")";
            messageText.text = "Frozen image sent to the VLM. Waiting for its points...";
            ConfigurePreview();
            ApplyVisibility();
        }
        catch (System.Exception exception)
        {
            ReleaseSnapshot();
            messageText.text = "Capture preview unavailable: " + ShortText(exception.Message, 100);
            Debug.LogWarning("Vision debug preview: " + exception.Message);
        }
    }

    private void ReleaseSnapshot()
    {
        if (snapshotTexture == null)
            return;
        snapshotTexture.Release();
        Destroy(snapshotTexture);
        snapshotTexture = null;
    }

    public void ShowModelPoints(Vector2 objectCoords, Vector2 destinationCoords)
    {
        if (!CanShow() || !EnsureDisplay())
            return;
        try
        {
            // Each returned point is independent. A missing destination must not hide a usable
            // source point (or vice versa), and neither point may appear without its own image.
            bool hasImage = snapshotTexture != null;
            bool sourceValid = hasImage && IsImageCoordinate(objectCoords);
            bool destinationValid = hasImage && IsImageCoordinate(destinationCoords);
            objectPoint.gameObject.SetActive(sourceValid);
            destinationPoint.gameObject.SetActive(destinationValid);
            if (sourceValid) SetImagePoint(objectPoint, objectCoords);
            if (destinationValid) SetImagePoint(destinationPoint, destinationCoords);
            objectCoordinates.text = sourceValid
                ? "O  Object VLM: " + FormatImagePoint(objectCoords) + " / 0-1000"
                : "O  Object VLM: no legal image point";
            destinationCoordinates.text = destinationValid
                ? "D  Destination VLM: " + FormatImagePoint(destinationCoords) + " / 0-1000"
                : "D  Destination VLM: no legal image point";
            messageText.text = !hasImage ? "No frozen source image; VLM points are hidden."
                : sourceValid || destinationValid ? "VLM image points are predictions; physics hit results appear below."
                : "No legal VLM image points were returned.";
        }
        catch (System.Exception exception)
        {
            Debug.LogWarning("Vision debug points: " + exception.Message);
        }
    }

    // A localization retry replaces one point on the same frozen image. Keep the other
    // endpoint's coordinates and physics result; the caller checks the capture ID first.
    public void ShowModelPoint(bool isObject, Vector2 coordinates)
    {
        if (!CanShow() || !EnsureDisplay())
            return;
        ClearWorldMarker(isObject);
        RectTransform marker = isObject ? objectPoint : destinationPoint;
        Text coordinateText = isObject ? objectCoordinates : destinationCoordinates;
        Text resultText = isObject ? objectResult : destinationResult;
        string label = isObject ? "O  Object" : "D  Destination";
        string rayLabel = isObject ? "Object" : "Destination";
        bool valid = snapshotTexture != null && IsImageCoordinate(coordinates);
        marker.gameObject.SetActive(valid);
        if (valid) SetImagePoint(marker, coordinates);
        coordinateText.text = valid ? label + " VLM: " + FormatImagePoint(coordinates) + " / 0-1000"
            : label + " VLM: no legal image point";
        resultText.text = valid ? rayLabel + " raycast: waiting for physics result"
            : rayLabel + " raycast: no legal image point";
        resultText.color = isObject ? ObjectColor : DestinationColor;
        messageText.text = snapshotTexture == null ? "No frozen source image; VLM points are hidden."
            : "VLM image points are predictions; physics hit results appear below.";
    }

    // Only the ray actually used is marked. Keep its offset from the VLM prediction
    // explicit so the local retry is never presented as another model-generated point.
    public void ShowRetriedSourcePoint(Vector2 modelCoords, Vector2 rayCoords)
    {
        if (!CanShow() || !EnsureDisplay() || snapshotTexture == null ||
            !IsImageCoordinate(modelCoords) || !IsImageCoordinate(rayCoords))
            return;
        ShowModelPoint(true, rayCoords);
        objectCoordinates.text = "O  Ray retry: " + FormatImagePoint(rayCoords) + " | VLM: " + FormatImagePoint(modelCoords);
        messageText.text = "Source marker shows the local pixel ray retry, not a new VLM prediction.";
    }

    public void ShowCorrectionPoint(bool isObject, Vector2 coordinates)
    {
        if (!CanShow() || !EnsureDisplay() || snapshotTexture == null || !IsImageCoordinate(coordinates))
            return;
        ClearWorldMarker(true);
        ClearWorldMarker(false);
        SetImagePoint(isObject ? objectPoint : destinationPoint, coordinates);
        (isObject ? destinationPoint : objectPoint).gameObject.SetActive(false);
        objectCoordinates.text = isObject
            ? "O  VLM correction: " + FormatImagePoint(coordinates) + " / 0-1000"
            : "O  Source unchanged (not shown on this image)";
        destinationCoordinates.text = isObject
            ? "D  Destination unchanged (not shown on this image)"
            : "D  VLM correction: " + FormatImagePoint(coordinates) + " / 0-1000";
        objectResult.text = isObject ? "Object correction ray: waiting for physics result"
            : "Source ray: not checked on this destination image";
        objectResult.color = ObjectColor;
        destinationResult.text = isObject ? "Destination ray: not checked on this source image"
            : "Destination correction ray: waiting for physics result";
        destinationResult.color = DestinationColor;
        messageText.text = "VLM correction point is a prediction; it is not a verified target.";
    }

    // The caller keeps the original texture's ID even after GPU readback releases it.
    // Points from a source image must not be drawn over a later destination-only capture.
    public bool IsShowingCapture(int imageId) => imageId != 0 && imageId == captureImageId && snapshotTexture != null;

    public void ShowRaycastResult(bool isObject, Ray ray, bool found, RaycastHit hit, string wholeName = null)
    {
        if (!CanShow() || !EnsureDisplay())
            return;
        try
        {
            ClearWorldMarker(isObject);
            Text result = isObject ? objectResult : destinationResult;
            string label = isObject ? "OBJECT" : "DESTINATION";
            if (!found || hit.collider == null)
            {
                result.text = label + " MISS: no Collider\nRay origin: " + FormatWorldPoint(ray.origin);
                result.color = BadColor;
                return;
            }
            if (!IsFinite(hit.point))
            {
                result.text = label + " HIT has an invalid world position.";
                result.color = BadColor;
                return;
            }

            // Name the whole toy (or box) the hit belongs to; the collider that was actually hit is one of its parts.
            string colliderName = ShortText(hit.collider.transform.name, 32);
            string objectName = string.IsNullOrEmpty(wholeName) ? colliderName : ShortText(wholeName, 32);
            string partNote = objectName == colliderName ? "" : " (part: " + ShortText(colliderName, 16) + ")";
            Color color = isObject ? ObjectColor : DestinationColor;
            result.color = color;
            result.text = label + " HIT: " + objectName + partNote + "\n" + FormatWorldPoint(hit.point);
            if (isObject)
                result.text += hit.rigidbody != null ? " | Rigidbody: YES" : " | Rigidbody: NO";

            Canvas marker = CreateWorldMarker(label, objectName, partNote, color, isObject, hit.rigidbody != null ? objectName : null);
            marker.transform.position = hit.point;
            if (isObject)
            {
                objectWorldMarker = marker;
                objectHitPoint = hit.point;
            }
            else
            {
                destinationWorldMarker = marker;
                destinationHitPoint = hit.point;
            }
            BillboardMarker(marker, hit.point);
            ApplyVisibility();
        }
        catch (System.Exception exception)
        {
            Debug.LogWarning("Vision debug raycast: " + exception.Message);
        }
    }

    public void ShowMessage(string message)
    {
        if (CanShow() && EnsureDisplay())
            messageText.text = ShortText(message, 140);
    }

    public void ClearDisplay()
    {
        captureImageId = 0;
        ClearWorldMarker(true);
        ClearWorldMarker(false);
        if (snapshotImage != null)
        {
            snapshotImage.texture = null;
            snapshotImage.enabled = false;
        }
        ReleaseSnapshot();
        if (objectPoint != null)
            objectPoint.gameObject.SetActive(false);
        if (destinationPoint != null)
            destinationPoint.gameObject.SetActive(false);
        if (objectCoordinates != null)
            objectCoordinates.text = "O  Object VLM: waiting for coordinates";
        if (destinationCoordinates != null)
            destinationCoordinates.text = "D  Destination VLM: waiting for coordinates";
        if (objectResult != null)
        {
            objectResult.text = "Object raycast: not performed";
            objectResult.color = ObjectColor;
        }
        if (destinationResult != null)
        {
            destinationResult.text = "Destination raycast: not performed";
            destinationResult.color = DestinationColor;
        }
        if (messageText != null)
            messageText.text = string.Empty;
        uiCreationFailed = false;
    }

    public void SetVisible(bool show)
    {
        visible = show;
        ApplyVisibility();
    }

    private bool CanShow()
    {
        return visible && isActiveAndEnabled;
    }

    private bool EnsureDisplay()
    {
        if (previewCanvas != null)
            return snapshotImage != null && messageText != null;
        if (uiCreationFailed)
            return false;
        GameObject canvasObject = null;
        try
        {
            font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            canvasObject = CreateUIObject("Vision Debug Preview", transform, typeof(Canvas), typeof(CanvasScaler));
            previewCanvas = canvasObject.GetComponent<Canvas>();
            previewCanvas.renderMode = RenderMode.ScreenSpaceOverlay;
            previewCanvas.sortingOrder = 110;
            CanvasScaler scaler = canvasObject.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1280f, 720f);
            scaler.matchWidthOrHeight = 0.5f;

            previewPanel = CreateRect("Frozen Capture Panel", canvasObject.transform, PanelSize);
            Image background = previewPanel.gameObject.AddComponent<Image>();
            background.color = new Color(0.02f, 0.04f, 0.07f, 0.94f);
            background.raycastTarget = false;
            titleText = CreateText("Title", previewPanel, "VLM points on FROZEN capture", 18,
                new Vector2(16f, -12f), new Vector2(408f, 26f), Color.white);

            RectTransform imageRect = CreateRect("Exact VLM Image", previewPanel, ImageSize);
            SetTopLeft(imageRect, new Vector2(16f, -44f));
            snapshotImage = imageRect.gameObject.AddComponent<RawImage>();
            snapshotImage.raycastTarget = false;
            snapshotImage.enabled = false;
            objectPoint = CreateCrosshair("O", imageRect, ObjectColor, true);
            destinationPoint = CreateCrosshair("D", imageRect, DestinationColor, true);
            objectPoint.gameObject.SetActive(false);
            destinationPoint.gameObject.SetActive(false);

            objectCoordinates = CreateText("Object Coordinates", previewPanel, "O  Object VLM: waiting for coordinates", 14,
                new Vector2(16f, -356f), new Vector2(408f, 22f), ObjectColor);
            destinationCoordinates = CreateText("Destination Coordinates", previewPanel, "D  Destination VLM: waiting for coordinates", 14,
                new Vector2(16f, -380f), new Vector2(408f, 22f), DestinationColor);
            objectResult = CreateText("Object Hit", previewPanel, "Object raycast: not performed", 13,
                new Vector2(16f, -407f), new Vector2(408f, 48f), ObjectColor);
            destinationResult = CreateText("Destination Hit", previewPanel, "Destination raycast: not performed", 13,
                new Vector2(16f, -459f), new Vector2(408f, 48f), DestinationColor);
            messageText = CreateText("Diagnostic Message", previewPanel, string.Empty, 13,
                new Vector2(16f, -511f), new Vector2(408f, 34f), Color.white);
            uiInWorldSpace = false;
            ConfigurePreview();
            ApplyVisibility();
            return true;
        }
        catch (System.Exception exception)
        {
            uiCreationFailed = true;
            if (canvasObject != null)
                Destroy(canvasObject);
            previewCanvas = null;
            Debug.LogWarning("Vision debug UI unavailable: " + exception.Message);
            return false;
        }
    }

    private void ConfigurePreview()
    {
        if (previewCanvas == null || previewPanel == null)
            return;
        Camera camera = ViewingCamera();
        if (headsetAnchor == null)
        {
            GameObject found = GameObject.Find(HeadsetAnchorName);
            headsetAnchor = found != null ? found.transform : null;
        }
        bool headset = XRSettings.enabled && XRSettings.isDeviceActive && camera != null;
        bool worldSpace = camera != null && (headset || headsetAnchor != null);
        RectTransform rect = previewCanvas.GetComponent<RectTransform>();
        if (worldSpace)
        {
            // Prefer the fixed rear-wall anchor in the study scene. Its local -Z (the readable canvas front) faces the room.
            // If it is absent in another scene, follow the headset.
            Transform parent = headsetAnchor != null ? headsetAnchor : camera.transform;
            if (!uiInWorldSpace || previewCanvas.transform.parent != parent)
            {
                previewCanvas.renderMode = RenderMode.WorldSpace;
                previewCanvas.worldCamera = camera;
                previewCanvas.transform.SetParent(parent, false);
                rect.sizeDelta = PanelSize;
                rect.localScale = Vector3.one * 0.001f;
                rect.pivot = headsetAnchor != null ? new Vector2(0.5f, 1f) : new Vector2(0.5f, 0.5f);
                rect.localPosition = headsetAnchor != null ? Vector3.zero : new Vector3(0.38f, -0.25f, 1.4f);
                rect.localRotation = Quaternion.identity;
                previewPanel.anchorMin = previewPanel.anchorMax = new Vector2(0.5f, 0.5f);
                previewPanel.pivot = new Vector2(0.5f, 0.5f);
                previewPanel.anchoredPosition = Vector2.zero;
            }
        }
        else
        {
            previewCanvas.renderMode = RenderMode.ScreenSpaceOverlay;
            previewCanvas.worldCamera = null;
            previewCanvas.transform.SetParent(transform, false);
            rect.localScale = Vector3.one;
            rect.pivot = new Vector2(0.5f, 0.5f);
            previewPanel.anchorMin = previewPanel.anchorMax = new Vector2(1f, 0f);
            previewPanel.pivot = new Vector2(1f, 0f);
            previewPanel.anchoredPosition = new Vector2(-20f, 20f);
        }
        uiInWorldSpace = worldSpace;
    }

    private Canvas CreateWorldMarker(string label, string objectName, string partNote, Color color, bool isObject, string pickupName)
    {
        // Keep the hit fixed in world space even if this script lives on the camera rig.
        GameObject markerObject = CreateUIObject(label + " Physics Hit", null, typeof(Canvas));
        Canvas canvas = markerObject.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.WorldSpace;
        canvas.overrideSorting = true;
        canvas.sortingOrder = 120;
        canvas.worldCamera = ViewingCamera();
        RectTransform rect = markerObject.GetComponent<RectTransform>();
        rect.sizeDelta = new Vector2(300f, 80f);
        rect.localScale = Vector3.one * 0.001f;
        CreateCrosshair(isObject ? "O" : "D", rect, color, false);

        RectTransform labelPanel = CreateRect("Hit Label", rect, new Vector2(270f, isObject ? 68f : 48f));
        labelPanel.anchorMin = labelPanel.anchorMax = new Vector2(0.5f, 0.5f);
        labelPanel.pivot = new Vector2(isObject ? 1f : 0f, 0.5f);
        labelPanel.anchoredPosition = new Vector2(isObject ? -18f : 18f, 0f);
        Image background = labelPanel.gameObject.AddComponent<Image>();
        background.color = new Color(0.02f, 0.04f, 0.07f, 0.9f);
        background.raycastTarget = false;
        CreateText("Whole Object", labelPanel, label + " HIT" + partNote + "\n" + objectName, 15,
            new Vector2(6f, -4f), new Vector2(258f, 38f), color);
        if (isObject)
        {
            string bodyText = pickupName != null ? "Hit Rigidbody: " + ShortText(pickupName, 16) : "Rigidbody: NO (cannot pick up)";
            CreateText("Pickup Rigidbody", labelPanel, bodyText, 13,
                new Vector2(6f, -44f), new Vector2(258f, 20f), pickupName != null ? GoodColor : BadColor);
        }
        return canvas;
    }

    private RectTransform CreateCrosshair(string label, Transform parent, Color color, bool imagePoint)
    {
        RectTransform crosshair = CreateRect(label + " Point", parent, new Vector2(22f, 22f));
        crosshair.anchorMin = crosshair.anchorMax = imagePoint ? new Vector2(0f, 1f) : new Vector2(0.5f, 0.5f);
        crosshair.pivot = new Vector2(0.5f, 0.5f);
        crosshair.anchoredPosition = Vector2.zero;
        if (imagePoint)
        {
            // VLM image coordinates: an outline triangle centered on the selected point.
            CreateBar(crosshair, new Vector2(20.8f, 3f), color, 0f).anchoredPosition = new Vector2(0f, -6f);
            CreateBar(crosshair, new Vector2(20.8f, 3f), color, 60f).anchoredPosition = new Vector2(-5.2f, 3f);
            CreateBar(crosshair, new Vector2(20.8f, 3f), color, -60f).anchoredPosition = new Vector2(5.2f, 3f);
        }
        else
        {
            // Actual RaycastHit.point: an X for both source and destination.
            CreateBar(crosshair, new Vector2(22f, 3f), color, 45f);
            CreateBar(crosshair, new Vector2(22f, 3f), color, -45f);
        }
        if (imagePoint)
            CreateText("Point Letter", crosshair, label, 16, new Vector2(label == "O" ? -20f : 24f, 3f),
                new Vector2(22f, 24f), color);
        return crosshair;
    }

    private RectTransform CreateBar(Transform parent, Vector2 size, Color color, float angle)
    {
        RectTransform rect = CreateRect("Crosshair Bar", parent, size);
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f, 0.5f);
        rect.localRotation = Quaternion.Euler(0f, 0f, angle);
        Image bar = rect.gameObject.AddComponent<Image>();
        bar.color = color;
        bar.raycastTarget = false;
        return rect;
    }

    private GameObject CreateUIObject(string name, Transform parent, params System.Type[] components)
    {
        GameObject gameObject = new GameObject(name, typeof(RectTransform));
        gameObject.layer = LayerMask.NameToLayer("UI");
        gameObject.transform.SetParent(parent, false);
        foreach (System.Type component in components)
            gameObject.AddComponent(component);
        return gameObject;
    }

    private RectTransform CreateRect(string name, Transform parent, Vector2 size)
    {
        RectTransform rect = CreateUIObject(name, parent).GetComponent<RectTransform>();
        rect.sizeDelta = size;
        return rect;
    }

    private Text CreateText(string name, Transform parent, string value, int size, Vector2 position, Vector2 dimensions, Color color)
    {
        RectTransform rect = CreateRect(name, parent, dimensions);
        SetTopLeft(rect, position);
        Text text = rect.gameObject.AddComponent<Text>();
        text.font = font;
        text.fontSize = size;
        text.text = value;
        text.color = color;
        text.alignment = TextAnchor.UpperLeft;
        text.horizontalOverflow = HorizontalWrapMode.Wrap;
        text.verticalOverflow = VerticalWrapMode.Truncate;
        text.raycastTarget = false;
        text.supportRichText = false;
        return text;
    }

    private void SetTopLeft(RectTransform rect, Vector2 position)
    {
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0f, 1f);
        rect.anchoredPosition = position;
    }

    private void SetImagePoint(RectTransform marker, Vector2 coordinates)
    {
        // Image convention: top-left (0,0), bottom-right (1000,1000).
        marker.anchoredPosition = new Vector2(Mathf.Clamp(coordinates.x, 0f, 1000f) * ImageSize.x / 1000f,
            -Mathf.Clamp(coordinates.y, 0f, 1000f) * ImageSize.y / 1000f);
        marker.gameObject.SetActive(true);
    }

    private void BillboardMarker(Canvas marker, Vector3 hitPoint)
    {
        if (marker == null)
            return;
        marker.transform.position = hitPoint;
        Camera camera = ViewingCamera();
        if (camera == null)
            return;
        marker.worldCamera = camera;
        Vector3 direction = hitPoint - camera.transform.position;
        // Keep the world label readable at a distance without moving the hit point.
        marker.transform.localScale = Vector3.one * Mathf.Clamp(direction.magnitude * 0.001f, 0.001f, 0.02f);
        if (direction.sqrMagnitude > 0.0001f)
            marker.transform.rotation = Quaternion.LookRotation(direction, camera.transform.up);
    }

    private Camera ViewingCamera()
    {
        return viewCamera != null ? viewCamera : Camera.main;
    }

    private void ClearWorldMarker(bool isObject)
    {
        Canvas marker = isObject ? objectWorldMarker : destinationWorldMarker;
        if (marker != null)
        {
            marker.gameObject.SetActive(false);
            Destroy(marker.gameObject);
        }
        if (isObject)
            objectWorldMarker = null;
        else
            destinationWorldMarker = null;
    }

    private void ApplyVisibility()
    {
        bool show = CanShow();
        SetActive(previewCanvas, show);
        SetActive(objectWorldMarker, show);
        SetActive(destinationWorldMarker, show);
    }

    private void SetActive(Canvas canvas, bool show)
    {
        if (canvas != null && canvas.gameObject.activeSelf != show)
            canvas.gameObject.SetActive(show);
    }

    private string FormatImagePoint(Vector2 point)
    {
        return "(" + point.x.ToString("0") + ", " + point.y.ToString("0") + ")";
    }

    private string FormatWorldPoint(Vector3 point)
    {
        return "(" + point.x.ToString("0.00") + ", " + point.y.ToString("0.00") + ", " + point.z.ToString("0.00") + ")";
    }

    private string ShortText(string text, int limit)
    {
        if (string.IsNullOrWhiteSpace(text))
            return string.Empty;
        text = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return text.Length <= limit ? text : text.Substring(0, limit - 3) + "...";
    }

    private bool IsFinite(Vector2 point)
    {
        return !float.IsNaN(point.x) && !float.IsInfinity(point.x) &&
            !float.IsNaN(point.y) && !float.IsInfinity(point.y);
    }

    private bool IsImageCoordinate(Vector2 point)
    {
        return IsFinite(point) && point.x >= 0f && point.x <= 1000f && point.y >= 0f && point.y <= 1000f;
    }

    private bool IsFinite(Vector3 point)
    {
        return IsFinite(new Vector2(point.x, point.y)) && !float.IsNaN(point.z) && !float.IsInfinity(point.z);
    }

    private void LateUpdate()
    {
        if (!CanShow())
            return;
        ConfigurePreview();
        BillboardMarker(objectWorldMarker, objectHitPoint);
        BillboardMarker(destinationWorldMarker, destinationHitPoint);
    }

    private void OnEnable()
    {
        ApplyVisibility();
    }

    private void OnDisable()
    {
        SetActive(previewCanvas, false);
        SetActive(objectWorldMarker, false);
        SetActive(destinationWorldMarker, false);
    }

    private void OnDestroy()
    {
        ClearDisplay();
        if (previewCanvas != null)
            Destroy(previewCanvas.gameObject);
        previewCanvas = null;
    }
}
