using System.Collections;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

// Images of the user's view for the vision model, made without holding up the headset's frames: a camera of its own
// renders the view (the headset's camera is never retargeted, which made the headset flicker), the pixels come back
// from the GPU a few frames later (AsyncGPUReadback) and the JPEG and its Base64 are made on a worker thread. Only the
// render itself runs in the frame; the coroutines then act on the model's answer on the main thread again.
// With the study's "capture at release", VoiceManager has the view taken the moment the trigger is let go; it goes to
// the model only if those words turn out to be a command for it (FindObject with spoken), so a head turned while
// Whisper transcribes loses nothing. With voice and gestures together (HandAndRayInView), the pictures show the user's
// hand and pointing ray, drawn plainly but clear of what they point at, which has to stay visible, and the model is told
// what they are and what the ray hits; as people point at what they mean while they speak, a picture is also taken
// whenever the finger rests on a toy or box while the trigger is held, and the words go to the model with that one.
public partial class SceneVision
{
    // One image of the user's view: the rays of the camera that took it, where the drone was, and once ready the JPEG
    // as Base64. Its render texture lives until the image is shown on the debug panel or dropped. pointing: the user's
    // hand and ray are in it (pointingNote tells the model; pointedTarget is what the ray hit).
    private sealed class ViewCapture
    {
        public CapturedView view;
        public string droneNote, pointingNote = string.Empty;
        public bool pointing, pointedIsBox;
        public Transform pointedTarget;
        public bool selectionRegionActive;
        public Vector3 selectionRegionCenter;
        public float selectionRegionHalfAngle;
        public float takenAt;
        public RenderTexture texture;
        public Task<string> encoding;
        public string base64, error;
        bool readBack, dropped;

        public bool Done => base64 != null || error != null;

        // The GPU's copy of the pixels has arrived: the JPEG is made on a worker thread.
        public void OnReadback(AsyncGPUReadbackRequest request)
        {
            readBack = true;
            if (request.hasError)
                error = "the GPU did not return the image";
            else
            {
                byte[] pixels = request.GetData<byte>().ToArray();
                uint width = (uint)request.width, height = (uint)request.height;
                encoding = Task.Run(() => System.Convert.ToBase64String(
                    ImageConversion.EncodeArrayToJPG(pixels, GraphicsFormat.R8G8B8A8_UNorm, width, height, 0, JpegQuality)));
            }
            if (dropped)
                DestroyTexture();
        }

        // Called each frame while waiting, on the main thread.
        public void Poll()
        {
            if (Done || encoding == null || !encoding.IsCompleted)
                return;
            if (encoding.IsFaulted || encoding.IsCanceled)
                error = "the image could not be encoded: " + (encoding.Exception != null
                    ? encoding.Exception.GetBaseException().Message : "cancelled");
            else
                base64 = encoding.Result;
        }

        // Not needed any more: the render texture goes once the GPU has read it.
        public void Drop()
        {
            dropped = true;
            if (readBack)
                DestroyTexture();
        }

        void DestroyTexture()
        {
            if (texture == null)
                return;
            texture.Release();
            Object.Destroy(texture);
            texture = null;
        }
    }

    private const int JpegQuality = 80;
    // A view held at the trigger's release goes with the words only if they arrive within this many seconds.
    private const float HeldViewSeconds = 30f;

    private Camera snapshotCamera;
    // The view held at the last release of the trigger, and the one claimed by the words now being worked on.
    private ViewCapture heldView, stepView;
    // Taken while the trigger was held, the finger resting on a toy / on a box; and what it rested on for the last one.
    private ViewCapture toyView, boxView;
    private Transform pictureTarget;
    // The user holds a trigger to talk (VoiceManager: NoteTalkPressed / NoteTalkReleased).
    private bool talking;

    // Set by the user study (UserStudy strategies): with voice and gestures, the pictures for the model show the hand and
    // the ray; and say in words where the ray ends.
    public bool HandAndRayInView { get; set; } = true;
    public bool RayEndInWords { get; set; } = true;

    bool ShowsPointingToModel => speechWithGestures && gestures != null && HandAndRayInView;

    // Set by VoiceManager, the moment the trigger is let go (study strategy "capture at release").
    public void HoldViewForSpeech()
    {
        if (!isActiveAndEnabled || captureCamera == null)
            return;
        ViewCapture taken = TakeCapture(out string failure);
        if (taken == null)
        {
            Debug.LogWarning("[SceneVision] Could not hold the view at the trigger's release: " + failure);
            return;
        }
        heldView?.Drop();
        heldView = taken;
    }

    // The view for the words of an utterance: one taken while the finger rested on a toy as they were spoken (on a box
    // where the words are about a place, not a thing: "put the bear there"), else the one held at the trigger's release.
    // Null when there is none, or it is old.
    ViewCapture ClaimHeldView(string words)
    {
        bool place = words != null && PlaceDeixis.IsMatch(words) && !ToyDeixis.IsMatch(words);
        ViewCapture claimed = (place ? boxView ?? toyView : toyView ?? boxView) ?? heldView;
        foreach (ViewCapture other in new[] { heldView, toyView, boxView })
            if (other != null && other != claimed)
                other.Drop();
        heldView = toyView = boxView = null;
        pictureTarget = null;
        if (claimed != null && Time.realtimeSinceStartup - claimed.takenAt > HeldViewSeconds)
        {
            claimed.Drop();
            claimed = null;
        }
        return claimed;
    }

    // While the trigger is held: a picture each time the finger has rested SteadyPointSeconds on a toy or box it did not
    // rest on before, so the model sees the hand pointing even if it was lowered before the trigger was let go.
    void UpdatePointingPictures()
    {
        if (!talking || !ShowsPointingToModel || hoveredTarget == null || hoveredTarget == pictureTarget || gestures.HandMoving ||
            Time.time - hoverSince < SteadyPointSeconds || !gestures.IsPointing)
            return;
        ViewCapture taken = TakeCapture(out string failure);
        if (taken == null)
        {
            Debug.LogWarning("[SceneVision] Could not take the pointing picture: " + failure);
            return;
        }
        pictureTarget = hoveredTarget;
        if (hoveredBox)
        {
            boxView?.Drop();
            boxView = taken;
        }
        else
        {
            toyView?.Drop();
            toyView = taken;
        }
    }

    void DropPointingPictures()
    {
        toyView?.Drop();
        boxView?.Drop();
        toyView = boxView = null;
        pictureTarget = null;
    }

    void DropCaptures()
    {
        heldView?.Drop();
        stepView?.Drop();
        heldView = stepView = null;
        DropPointingPictures();
    }

    // Renders the user's view now into a texture of its own and asks the GPU for its pixels; null (and why) on failure.
    ViewCapture TakeCapture(out string failure)
    {
        failure = null;
        Camera eye = captureCamera;
        if (eye == null)
        {
            failure = "Capture camera is no longer available.";
            return null;
        }
        Camera camera = SnapshotCamera();
        var texture = new RenderTexture(CaptureWidth, CaptureHeight, 24, RenderTextureFormat.ARGB32) { name = "VLM capture" };
        bool pointing = false;
        bool regionActive = false;
        Vector3 regionCenter = Vector3.zero;
        float regionAngle = PointingSelectionRegionHalfAngleDegrees;
        RecordSelectionRegion(false, Vector3.zero, 0f, 0f);
        try
        {
            texture.Create();
            // The headset's eye as it is now, as one flat 4:3 picture; the headset HUD (layer UI) is left out.
            camera.transform.SetPositionAndRotation(eye.transform.position, eye.transform.rotation);
            camera.fieldOfView = eye.fieldOfView;
            camera.nearClipPlane = eye.nearClipPlane;
            camera.farClipPlane = eye.farClipPlane;
            camera.clearFlags = eye.clearFlags;
            camera.backgroundColor = eye.backgroundColor;
            int uiLayer = LayerMask.NameToLayer("UI");
            camera.cullingMask = uiLayer >= 0 ? eye.cullingMask & ~(1 << uiLayer) : eye.cullingMask;
            camera.targetTexture = texture;
            // The model sees the toys' own colours, not the pointing highlight; with the region strategy it sees the
            // user's hand and landing ring, without the ray (the render below is synchronous).
            highlight.Suspend();
            Vector3 rayEnd = Vector3.zero;
            bool rayHit = false;
            Transform aimedAt = null;
            bool aimedAtBox = false;
            bool hasFloorPoint = false;
            if (ShowsPointingToModel)
            {
                FindAimedAt(out aimedAt, out aimedAtBox);
                hasFloorPoint = UsePointingSelectionRegion && gestures.TryGetPointingFloorPoint(out regionCenter);
                pointing = gestures.BeginPointingPicture(camera, aimedAt != null && TrySeenBounds(aimedAt, out Bounds seen) ? seen : (Bounds?)null,
                    !UsePointingSelectionRegion, out rayEnd, out rayHit);
                if (pointing && hasFloorPoint && !aimedAtBox)
                {
                    regionActive = true;
                    regionAngle = Mathf.Clamp(PointingSelectionRegionHalfAngleDegrees, 1f, 30f);
                }
            }
            if (GraphicsSettings.currentRenderPipeline != null)
            {
                // This project uses URP: submit a supported camera render request.
                var request = new RenderPipeline.StandardRequest { destination = texture };
                if (!RenderPipeline.SupportsRenderRequest(camera, request))
                    throw new System.InvalidOperationException("The render pipeline does not support camera capture.");
                RenderPipeline.SubmitRenderRequest(camera, request);
            }
            else
                camera.Render();
            var capture = new ViewCapture
            {
                view = new CapturedView(camera, regionActive, regionCenter, regionAngle,
                    robotMove != null ? robotMove.transform : null,
                    returnedToy != null && IsHeld(returnedToy) ? returnedToy : taskSource),
                droneNote = DescribeDrone(camera),
                selectionRegionActive = regionActive,
                selectionRegionCenter = regionCenter,
                selectionRegionHalfAngle = regionAngle,
                takenAt = Time.realtimeSinceStartup,
                texture = texture
            };
            if (pointing)
                DescribePointing(capture, camera, aimedAt, aimedAtBox, rayEnd, rayHit, hasFloorPoint);
            else
                RecordSelectionRegion(false, Vector3.zero, 0f, 0f);
            AsyncGPUReadback.Request(texture, 0, TextureFormat.RGBA32, capture.OnReadback);
            return capture;
        }
        catch (System.Exception exception)
        {
            texture.Release();
            Destroy(texture);
            failure = "Scene capture failed: " + exception.Message;
            return null;
        }
        finally
        {
            camera.targetTexture = null;
            if (pointing)
                gestures.EndPointingPicture();
            highlight.Resume();
        }
    }

    void RecordSelectionRegion(bool active, Vector3 center, float halfAngle, float radius)
    {
        lastSelectionRegionActive = active;
        lastSelectionRegionCenter = active ? center : Vector3.zero;
        lastSelectionRegionHalfAngle = active ? halfAngle : 0f;
        lastSelectionRegionRadius = active ? radius : 0f;
    }

    // The toy or box the ray hits now, else the one the finger still rests on (jitter on a small toy).
    void FindAimedAt(out Transform target, out bool isBox)
    {
        target = null;
        isBox = false;
        if (gestures.TryGetPointingRay(out Ray ray) && NearestVisionHit(ray, out RaycastHit found))
        {
            Rigidbody body = WholeBody(found.collider);
            if (body != null && !body.isKinematic)
                target = body.transform;
            else if (TryBoxOf(found.collider, out Transform box))
            {
                target = box;
                isBox = true;
            }
        }
        if (target == null && hoveredTarget != null && Time.time - lastOnHovered < pointGraceSeconds)
        {
            target = hoveredTarget;
            isBox = hoveredBox;
        }
    }

    // Where the thing shows in the room, as a picture sees it.
    static bool TrySeenBounds(Transform target, out Bounds bounds)
    {
        bounds = default;
        bool found = false;
        foreach (Renderer part in target.GetComponentsInChildren<Renderer>())
        {
            if (!part.enabled)
                continue;
            if (found)
                bounds.Encapsulate(part.bounds);
            else
            {
                bounds = part.bounds;
                found = true;
            }
        }
        return found;
    }

    // Describe either the visible landing circle or (when that strategy is off) the pointing ray to the model.
    void DescribePointing(ViewCapture capture, Camera camera, Transform target, bool isBox, Vector3 end, bool hit,
        bool hasFloorPoint)
    {
        capture.pointing = true;
        capture.pointedTarget = target;
        capture.pointedIsBox = isBox;
        string where = string.Empty;
        if (RayEndInWords)
        {
            Vector3 at = camera.WorldToViewportPoint(end, Camera.MonoOrStereoscopicEye.Mono);
            where = at.z > 0f && at.x >= 0f && at.x <= 1f && at.y >= 0f && at.y <= 1f
                ? " at x=" + Mathf.RoundToInt(at.x * CoordinateScale) + ", y=" +
                  Mathf.RoundToInt((1f - at.y) * CoordinateScale) + " in this image (0-1000 from its top-left corner)"
                : " outside this image";
        }
        string intro = "[Note: the user's hand may be in this image, pointing with the index finger at what they mean. The " +
            "thin magenta line from the fingertip is the pointing ray. ";
        if (capture.selectionRegionActive)
        {
            float radius = Vector3.Distance(camera.transform.position, capture.selectionRegionCenter) *
                Mathf.Tan(capture.selectionRegionHalfAngle * Mathf.Deg2Rad);
            RecordSelectionRegion(true, capture.selectionRegionCenter, capture.selectionRegionHalfAngle, radius);
            capture.pointingNote = "[Note: the bright green floor circle is centred where the user's pointing ray intersects " +
                "the floor and shows a broad search area, not an exact selection. Its size stays the same during corrections. " +
                "No pointing ray is shown. Choose a movable toy whose floor footprint is inside the circle, using the spoken description " +
                "and all later corrections to distinguish nearby toys. A foreground toy does not become the target just because it blocks the centre. " +
                "Do not select a toy outside the circle. The floor intersection only centres the region; " +
                "it is not the selected object. If no suitable toy is inside the region, report that it cannot be identified. " +
                "The hand and circle are visual cues, not objects in the room.]";
            LogInteraction("selection_region", "center=" + capture.selectionRegionCenter.ToString("F3") + "; halfAngleDeg=" +
                capture.selectionRegionHalfAngle.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) +
                "; radiusM=" + radius.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture) +
                "; visibleTarget=" + (target ? target.name : "unknown") + "; physicsHit=" + (hit ? "yes" : "no") +
                "; physicsEndpoint=" + end.ToString("F3"));
        }
        else if (UsePointingSelectionRegion && !hasFloorPoint)
            capture.pointingNote = hit && target != null && isBox
                ? "[Note: the hand is visible, but no floor circle or pointing ray is shown because the ray does not intersect the configured floor plane. " +
                  "The ray hit " + FriendlyName(target) + ", which is the intended destination for words such as 'there' or 'that box', " +
                  "unless the spoken destination clearly names another box. The hand is not an object in the room.]"
                : "[Note: no floor circle or pointing ray is shown because the ray does not intersect the configured floor plane. " +
                  "Do not infer a selected toy from the hand alone; use the spoken description or ask the participant to point down at the floor.]";
        else if (UsePointingSelectionRegion && hit && target != null && isBox)
            capture.pointingNote = "[Note: no pointing ray is shown. The bright green floor circle is centred where the " +
                "ray intersects the floor and shows the pointing range. Treat " + FriendlyName(target) + " as the intended destination for " +
                "words such as 'there' or 'that box', unless the spoken destination clearly names another box. The hand " +
                "and circle are visual cues, not objects in the room.]";
        else if (target != null)
            capture.pointingNote = intro + "It stops just short of what it hits, so as not to cover it. Measured in the room, " +
                "it hits " + (isBox ? string.Empty : "the ") + FriendlyName(target) + where + ". This is exact: it is what " +
                "the user means if their words can fit it at all, even if a word was misheard. Only if the words clearly name " +
                "something else, follow the words. The hand and the line are not objects in the room.]";
        else
            capture.pointingNote = intro + (hit ? "The magenta dot where it ends lies on what it points at" + where + ". "
                : where.Length > 0 ? "It ends" + where + ". " : string.Empty) + "Words such as \"this\", \"that\", \"it\", " +
                "\"here\" or \"there\" mean what the ray points at, unless the words say otherwise. The hand, the ray and the " +
                "dot are not objects in the room.]";
    }

    // A camera of its own for the captures, never drawn by itself: only render requests use it, as one flat picture.
    Camera SnapshotCamera()
    {
        if (snapshotCamera != null)
            return snapshotCamera;
        var holder = new GameObject("VLM Capture Camera") { hideFlags = HideFlags.DontSave };
        holder.transform.SetParent(transform, false);
        snapshotCamera = holder.AddComponent<Camera>();
        snapshotCamera.enabled = false;
        holder.AddComponent<UnityEngine.Rendering.Universal.UniversalAdditionalCameraData>().allowXRRendering = false;
        return snapshotCamera;
    }

    // Waits for the JPEG of a capture; false (reported as the reason the command cannot go on) when it failed.
    IEnumerator FinishCapture(ViewCapture capture, System.Action<bool> done)
    {
        while (!capture.Done)
        {
            capture.Poll();
            if (!capture.Done)
                yield return null;
        }
        if (capture.error != null)
        {
            Debug.LogError("Scene capture failed. Command cancelled: " + capture.error);
            LogCommandCannotExecute(currentCommand, "Scene capture failed: " + capture.error);
            capture.Drop();
            done(false);
            yield break;
        }
        if (debugOverlay != null && capture.texture != null)
            debugOverlay.ShowCapture(capture.texture, captureCamera);
        capture.Drop();
        done(true);
    }
}
