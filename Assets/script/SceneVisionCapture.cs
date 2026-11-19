using System.Collections;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

// Images of the user's view for the vision model, made without holding up the headset's frames: a camera of its own
// renders the view (the headset's camera is never retargeted, which made the headset flicker), the pixels come back
// from the GPU a few frames later (AsyncGPUReadback) and the JPEG and its Base64 are made on a worker thread. Only the
// render itself runs in the frame; the coroutines then act on the model's answer on the main thread again.
// Each accepted command or reply renders a new frame when its target search begins.
public partial class SceneVision
{
    public sealed class SpokenView : System.IDisposable
    {
        private ViewCapture capture;
        internal SpokenPointingRegion? PointingRegion { get; }

        internal SpokenView(ViewCapture capture, SpokenPointingRegion? region)
        {
            this.capture = capture;
            PointingRegion = region;
        }

        internal ViewCapture TakeCapture()
        {
            ViewCapture owned = capture;
            capture = null;
            return owned;
        }

        public void Dispose() => TakeCapture()?.Drop();
    }

    public readonly struct SpokenPointingRegion
    {
        public readonly Vector3 center;
        public readonly float radius, halfAngle;

        public SpokenPointingRegion(Vector3 center, float radius, float halfAngle)
        {
            this.center = center;
            this.radius = radius;
            this.halfAngle = halfAngle;
        }
    }

    // One image of the user's view: the rays of the camera that took it, where the drone was, and once ready the JPEG
    // as Base64. Its render texture lives until the image is shown on the debug panel or dropped. pointing: the user's
    // hand and ray are in it (pointingNote tells the model; pointedTarget is what the ray hit).
    internal sealed class ViewCapture
    {
        public CapturedView view;
        public string droneNote, pointingNote = string.Empty;
        public bool pointing, pointedIsBox;
        public Transform pointedTarget;
        public bool selectionRegionActive;
        public bool regionFromSpeechRelease, takenOnTalkRelease, pointingHit;
        public Vector3 selectionRegionCenter;
        public Vector3 pointingEndpoint;
        public float selectionRegionHalfAngle;
        public float takenAt;
        public RenderTexture texture;
        public int imageId;
        public Task<string> encoding;
        public string base64, error;
        bool readBack, dropped;

        public bool Done => base64 != null || error != null;

        // The GPU's copy of the pixels has arrived: the JPEG is made on a worker thread.
        public void OnReadback(AsyncGPUReadbackRequest request)
        {
            readBack = true;
            if (dropped)
            {
                DestroyTexture();
                return;
            }
            if (request.hasError)
                error = "the GPU did not return the image";
            else
            {
                byte[] pixels = request.GetData<byte>().ToArray();
                uint width = (uint)request.width, height = (uint)request.height;
                encoding = Task.Run(() => System.Convert.ToBase64String(
                    ImageConversion.EncodeArrayToJPG(pixels, GraphicsFormat.R8G8B8A8_UNorm, width, height, 0, JpegQuality)));
            }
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
    private Camera snapshotCamera;
    // Only the active request owns this capture. VoiceManager owns an unclaimed release frame until submission.
    private ViewCapture stepView;
    private SpokenPointingRegion? stepPointingRegion;
    private bool talking;

    public bool HandAndRayInView { get; set; } = true;
    public bool RayEndInWords { get; set; } = true;

    bool ShowsPointingToModel => speechWithGestures && gestures != null && HandAndRayInView;

    public SpokenView CaptureSpokenView()
    {
        if (!isActiveAndEnabled || captureCamera == null)
            return null;
        SpokenPointingRegion? region = GetSpokenPointingRegion();
        ViewCapture capture = TakeCapture(out string failure, region, takenOnTalkRelease: true);
        if (capture == null)
            Debug.LogWarning("[SceneVision] Release frame unavailable. " + failure);
        return capture != null || region.HasValue ? new SpokenView(capture, region) : null;
    }

    public SpokenPointingRegion? GetSpokenPointingRegion()
    {
        if (!ShowsPointingToModel || !UsePointingSelectionRegion || captureCamera == null ||
            !gestures.TryGetPointingFloorPoint(out Vector3 center))
            return null;
        if (gestures.TryGetPointingRay(out Ray ray) && NearestVisionHit(ray, out RaycastHit hit) &&
            TryBoxOf(hit.collider, out _))
            return null;
        float radius = gestures.SelectionRegionRadiusMeters;
        return new SpokenPointingRegion(center, radius, RegionHalfAngle(captureCamera.transform.position, center, radius));
    }

    // Keep the existing log column as an equivalent angle; the world-space radius controls the ring.
    static float RegionHalfAngle(Vector3 eye, Vector3 center, float radius) =>
        Mathf.Atan2(radius, Vector3.Distance(eye, center)) * Mathf.Rad2Deg;

    void DropCaptures()
    {
        stepView?.Drop();
        stepView = null;
        stepPointingRegion = null;
    }

    // Renders the user's view now into a texture of its own and asks the GPU for its pixels; null (and why) on failure.
    ViewCapture TakeCapture(out string failure, SpokenPointingRegion? spokenRegion = null, bool takenOnTalkRelease = false)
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
        float regionRadius = 0f, regionAngle = 0f;
        UserStudy predefinedStudy = FindFirstObjectByType<UserStudy>();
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
            predefinedStudy?.SuspendPredefinedHighlight();
            Vector3 rayEnd = Vector3.zero;
            bool rayHit = false;
            Transform aimedAt = null;
            bool aimedAtBox = false;
            bool hasFloorPoint = false;
            if (ShowsPointingToModel)
            {
                if (spokenRegion.HasValue && UsePointingSelectionRegion)
                {
                    SpokenPointingRegion recorded = spokenRegion.Value;
                    pointing = gestures.BeginPointingPicture(camera, null, false, out rayEnd, out rayHit,
                        recorded.center, recorded.radius);
                    regionCenter = recorded.center;
                    regionRadius = recorded.radius;
                    regionAngle = recorded.halfAngle;
                    hasFloorPoint = true;
                    regionActive = true;
                }
                else
                {
                    FindAimedAt(out aimedAt, out aimedAtBox);
                    hasFloorPoint = UsePointingSelectionRegion && gestures.TryGetPointingFloorPoint(out regionCenter);
                    pointing = gestures.BeginPointingPicture(camera, aimedAt != null && TrySeenBounds(aimedAt, out Bounds seen) ? seen : (Bounds?)null,
                        !UsePointingSelectionRegion, out rayEnd, out rayHit);
                    regionActive = pointing && hasFloorPoint && !aimedAtBox;
                    if (regionActive)
                    {
                        regionRadius = gestures.SelectionRegionRadiusMeters;
                        regionAngle = RegionHalfAngle(camera.transform.position, regionCenter, regionRadius);
                    }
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
                view = new CapturedView(camera, regionActive, regionCenter, regionRadius,
                    robotMove != null ? robotMove.transform : null),
                droneNote = DescribeDrone(camera),
                selectionRegionActive = regionActive,
                regionFromSpeechRelease = regionActive && spokenRegion.HasValue,
                takenOnTalkRelease = takenOnTalkRelease,
                selectionRegionCenter = regionCenter,
                selectionRegionHalfAngle = regionAngle,
                takenAt = Time.realtimeSinceStartup,
                texture = texture,
                imageId = texture.GetInstanceID()
            };
            if (pointing || capture.regionFromSpeechRelease)
                DescribePointing(capture, camera, aimedAt, aimedAtBox, rayEnd, rayHit, hasFloorPoint);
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
            predefinedStudy?.ResumePredefinedHighlight();
        }
    }

    IEnumerator FinishInitialCapture(System.Action<ViewCapture> done, string command)
    {
        ViewCapture capture = stepView;
        bool ready = false;
        if (capture != null)
            yield return FinishCapture(capture, ok => ready = ok, reportFailure: false);
        if (!ready)
        {
            capture = stepView = TakeCapture(out string failure, stepPointingRegion);
            if (capture == null)
            {
                LogCommandCannotExecute(command, failure);
                done(null);
                yield break;
            }
            yield return FinishCapture(capture, ok => ready = ok);
        }
        stepView = null;
        if (ready)
            LogInteraction("view", capture.takenOnTalkRelease ? "fresh image captured at talk release for this utterance" :
                "fresh image captured at vision step for this input");
        done(ready ? capture : null);
    }

    void UseCaptureForModel(ViewCapture capture, bool recordSourceRegion = true)
    {
        droneNote = capture.droneNote;
        pointingNote = capture.pointingNote;
        if (recordSourceRegion)
        {
            RecordSelectionRegion(capture.selectionRegionActive, capture.selectionRegionCenter,
                capture.selectionRegionHalfAngle, capture.view.SelectionRegionRadius);
            if (capture.selectionRegionActive)
                LogInteraction("selection_region", "center=" + capture.selectionRegionCenter.ToString("F3") + "; halfAngleDeg=" +
                    capture.selectionRegionHalfAngle.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) +
                    "; radiusM=" + capture.view.SelectionRegionRadius.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture) +
                    "; visibleTarget=" + (capture.pointedTarget ? capture.pointedTarget.name : "unknown") +
                    "; physicsHit=" + (capture.pointingHit ? "yes" : "no") + "; physicsEndpoint=" +
                    capture.pointingEndpoint.ToString("F3") + "; basis=" +
                    (capture.regionFromSpeechRelease ? "talk-release" : "capture-time"));
        }
        if (capture.pointing)
            LogInteraction("pointing_in_view", (capture.pointedTarget != null ? capture.pointedTarget.name : "nothing") +
                (capture.pointedIsBox ? " (box)" : string.Empty));
        RecordModelRequestContext(capture, destinationOnly: !recordSourceRegion);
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
        capture.pointingEndpoint = end;
        capture.pointingHit = hit;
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
            capture.pointingNote = "[Note: the bright green floor circle marks the user's broad search area " +
                (capture.regionFromSpeechRelease ? "at the release of the trigger for this utterance. " : "for this image. ") +
                "Start searching inside the circle, and look elsewhere in the visible image when the spoken description fits a toy there better. " +
                "Use any later corrections to distinguish nearby toys. The circle can be drawn across toys to make its boundary visible. " +
                "Treat the green line as a pointing cue, and use each toy's actual shape and color to identify it.]";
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
    IEnumerator FinishCapture(ViewCapture capture, System.Action<bool> done, bool reportFailure = true, bool showPreview = true)
    {
        while (!capture.Done)
        {
            capture.Poll();
            if (!capture.Done)
                yield return null;
        }
        if (capture.error != null)
        {
            if (reportFailure)
                LogCommandCannotExecute(currentCommand, "Scene capture failed: " + capture.error);
            else
                Debug.LogWarning("[SceneVision] Using a fresh view after capture failed. " + capture.error);
            capture.Drop();
            done(false);
            yield break;
        }
        if (showPreview && debugOverlay != null && capture.texture != null)
            debugOverlay.ShowCapture(capture.texture, captureCamera);
        capture.Drop();
        done(true);
    }
}
