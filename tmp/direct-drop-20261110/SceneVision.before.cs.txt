using System.Collections;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.Rendering;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

public partial class SceneVision : MonoBehaviour
{
    public Camera captureCamera;
    [UnityEngine.Serialization.FormerlySerializedAs("avatarMove")]
    [Tooltip("The claw drone (DroneMove). Found automatically when empty or inactive.")]
    public RobotTaskRunner robotMove;
    [Header("Vision debug")]
    [SerializeField] private bool showVisionDebug = true;
    [Header("Boxes")]
    [Tooltip("Scene objects whose name starts with this are boxes: a destination ray hitting any of their parts " +
        "(number sign, side, rim) places the object on the box's inside floor.")]
    [SerializeField] private string boxNamePrefix = "Grid_Unit_";
    [Header("Precise points")]
    [Tooltip("After the model decides what to move and where, ask it once more per target with a short, location-only " +
        "question on the same image. A small model locates far better this way than inside the long task prompt. A " +
        "box named by its number (\"box 3\") is never asked about: it is that box.")]
    [SerializeField] private bool refinePointsWithShortQuestions = true;
    public bool UsePointingSelectionRegion { get; set; } = true;
    public float PointingSelectionRegionHalfAngleDegrees { get; set; } = 15f;
    public bool AllowInitialRegionGuess { get; set; } = true;
    public bool ExecuteBestRegionCandidateOnMiss { get; set; } = true;
    private bool lastSelectionRegionActive;
    private Vector3 lastSelectionRegionCenter;
    private float lastSelectionRegionHalfAngle, lastSelectionRegionRadius;
    private string lastModelName = string.Empty, lastModelObjectLabel = string.Empty, lastModelDestinationLabel = string.Empty;
    private float lastModelLatencyMs = -1f, lastModelObjectX = float.NaN, lastModelObjectY = float.NaN,
        lastModelDestinationX = float.NaN, lastModelDestinationY = float.NaN;
    public bool SelectionRegionActive => lastSelectionRegionActive;
    public Vector3 SelectionRegionCenter => lastSelectionRegionCenter;
    public float SelectionRegionHalfAngleDegrees => lastSelectionRegionHalfAngle;
    public float SelectionRegionRadiusMeters => lastSelectionRegionRadius;
    public string LastModelName => lastModelName;
    public float LastModelLatencyMs => lastModelLatencyMs;
    public string LastModelObjectLabel => lastModelObjectLabel;
    public string LastModelDestinationLabel => lastModelDestinationLabel;
    public float LastModelObjectX => lastModelObjectX;
    public float LastModelObjectY => lastModelObjectY;
    public float LastModelDestinationX => lastModelDestinationX;
    public float LastModelDestinationY => lastModelDestinationY;
    public event System.Action<string> TaskStatusChanged;
    public event System.Action<string> ClarificationRequested;
    // A command ended, for the user study: true when the drone finished the task, false when it failed or could not start.
    public event System.Action<bool, string> CommandFinished;
    // Each step of the exchange by kind ("command", "clarification", "task_started", ...), for the study's log.
    public event System.Action<string, string> InteractionLogged;
    public string LastTaskStatus { get; private set; } = "Task: Idle\nObject: " + NotSelected + "\nDestination: " + NotSelected;
    public bool IsAwaitingClarification { get; private set; }
    public string PendingOriginalCommand { get; private set; } = string.Empty;
    public string ClarificationQuestion { get; private set; } = string.Empty;

    private bool isProcessing;
    private bool commandExecutionStarted;
    private bool commandFailureReported;
    private bool trackingAvatarTask;
    // The study's planned mistake is being started: the drone's refusal of it is not reported.
    private bool tryingPlannedError;
    private UnityWebRequest activeRequest;
    private RobotTaskRunner registeredRobot;
    private VisionDebugOverlay debugOverlay;
    private string currentCommand;
    private string objectLabel = NotSelected;
    private string destinationLabel = NotSelected;
    private string objectHitName;
    private string destinationHitName;
    private string activeObjectDescription;
    private string activeDestinationDescription;
    private string clarificationHistory = string.Empty;
    // Where the drone was in the latest capture, and what the user's hand and pointing ray in it are, for the model (see
    // DescribeDrone, DescribePointing).
    private string droneNote = string.Empty, pointingNote = string.Empty;
    private readonly List<VisionMessage> conversation = new List<VisionMessage>();
    private RobotTaskRunner attentionRobot;
    private Transform attentionTarget;

    private const int LabelMaxLength = 48;
    private const int ReasonMaxLength = 120;
    private const int QuestionMaxLength = 160;
    // Qwen-VL needs at least ~1024 image tokens to ground small targets; 1280x960 gives about 1200 (640x480 gave 300).
    private const int CaptureWidth = 1280;
    private const int CaptureHeight = 960;
    private const int RequestTimeoutSeconds = 120;
    private const float CoordinateScale = 1000f;
    private const float RaycastDistance = 20f;
    private const string NotSelected = "Not selected";
    private static readonly char[] TerminalPunctuation = { '.', '!', '?', ',', '。', '！', '？' };


    private const string ModelKeepAlive = "60m";


    private const string StrictSourceChoicePolicy =
        "A generic category is NOT a specific choice: with a pink bear and a brown bear visible, 'put the bear in box 2' " +
        "requires asking which bear. Do not prefer a typical color, the nearest object, or an example below. " +
        "Only a user's description or confirmation selects a candidate. ";
    private const string StrictAmbiguityPolicy =
        "For a move request with ambiguous references, multiple plausible objects/destinations, missing targets, " +
        "or a requested target/region you cannot clearly identify, set canExecute=false and needsClarification=true. " +
        "Ask a concise question in question, naming the uncertain object or destination and useful visible choices " +
        "such as color, left/right or near/far. Ask only ONE question about ONE unresolved target at a time: " +
        "clarify the source first if both targets are unclear, then ask only about the remaining destination. Never choose arbitrarily. ";
    private const string InitialRegionChoicePolicy =
        "This is the INITIAL command in a study with a deliberately broad green pointing region. If the action and destination " +
        "are clear and several movable toys inside the circle match a broad source description, choose the most plausible " +
        "matching toy using the words, pointing area and visible scene. The initial description need not uniquely identify one toy. " +
        "Do not ask which toy solely because several match, and do not invent missing colors or intentionally choose a wrong toy. ";
    private const string InitialRegionAmbiguityPolicy =
        "Ask for clarification when the moving action or destination is unresolved, no visible source inside the region fits " +
        "the request, or there is no plausible transfer task. Source ambiguity alone may be resolved with a best initial choice. " +
        "Later user corrections must refine this choice using their full description and unchanged destination. ";

    private const string SystemPrompt =
        "You are controlling a robot in a virtual room. " +
        "Read the user and assistant messages as ONE continuing transfer task. The first user message supplies " +
        "the action and destination; later user replies refine or correct it, not replace it unless they give a new full task. " +
        "{sourceChoicePolicy}" +
        "LATEST USER CORRECTIONS OVERRIDE earlier misheard object names and qualifiers. Do not keep superseded ASR words " +
        "as extra requirements. Preserve every part of the task the user did not change, especially its action and destination. " +
        "A short reply does not need an action verb. 'Yes' confirms the single candidate proposed in the immediately preceding " +
        "assistant question. 'Yes, pink teddy bear' confirms that bear and keeps the previously requested destination, e.g. box number 2. " +
        "If the question was a choice between multiple candidates, a bare 'yes' does not select one; ask which candidate. " +
        "Do not ask the user to reconfirm an unchanged, explicitly named destination once it is identifiable in the image. " +
        "Resolve the latest confirmation BEFORE deciding whether the instruction can execute. Never reject a continuing task " +
        "because a previous transcript contained words the user has since corrected. " +
        "The supplied command is speech-recognition text and may contain misspelled or misheard words. " +
        "First decide whether it is a clear request to pick up and move a physical object to a destination. " +
        "Use the command context AND visible image to infer the intended source and destination. " +
        "For example, 'beer' may mean 'bear' if only a bear is visible and that interpretation fits the task. " +
        "This is an example, not a rule: if a beer and a bear are both plausible, ask the user which one. " +
        "Speech correction must preserve the ACTIVE request's colors, object parts and spatial qualifiers, " +
        "after applying the latest user corrections. " +
        "Treat those qualifiers as required constraints for BOTH the source and destination; " +
        "do not drop or broaden them to make a nearby object or region fit the command. " +
        "Do not require a wake word; it has already been handled before this request. " +
        "Use the image itself; do not rely on Unity GameObject names. " +
        "Ignore HUD overlays or text as physical objects. The quadcopter drone hovering in the air carries out the task and is " +
        "not a toy: never choose it as the object or the destination. Toy robots on the floor are ordinary toys. Accept polite requests such as " +
        "'could you put the bear...' and 'please move...'. Discard fillers or irrelevant background words " +
        "if one clear transfer instruction remains. A dropped or misheard action word is acceptable " +
        "only when the moving intention and destination are clear and the source follows the target-selection policy above. Do not require exact noun spelling, " +
        "articles, or grammar when the image supports a single interpretation. " +
        "{ambiguityPolicy}" +
        "For example: user 'Put the bear into box number 2'; assistant 'Did you mean the pink teddy bear on the floor?'; " +
        "user 'Yes pink teddy bear' means 'Put the pink teddy bear on the floor into box number 2'. " +
        "The original box remains the destination; 'on the floor' describes the source's current location. " +
        "Reject unrelated questions or conversation, greetings, noise and competing instructions with " +
        "canExecute=false, needsClarification=false and an empty question. " +
        "Do not invent an instruction, object, destination, or location to make the command executable. " +
        "When rejecting, set canExecute=false, give a brief reason, use empty labels for unknown targets, " +
        "and set all coordinates to 0 as unused placeholders. They will not be used for movement. " +
        "When confident, set canExecute=true, needsClarification=false, question empty, give a brief reason and short visual descriptions " +
        "in objectLabel and destinationLabel. Labels are display text only. " +
        "Use normalized image coordinates from 0 to 1000. " +
        "The top-left corner of the image is (0, 0). " +
        "The bottom-right corner of the image is (1000, 1000). " +
        "Return the CENTER POINT of the source object. For the destination, select a clear, visible " +
        "point INSIDE the exact region requested by the user, satisfying every stated color, part and position. " +
        "A named color or subregion takes priority over the center of the whole destination object. " +
        "For a ring, border, rim or outer area, choose a point within the visible band itself; " +
        "the center of the whole object may belong to a different region and is not a valid substitute. " +
        "Only when no subregion is requested may you choose any clear point on the destination. " +
        "Choose a destination point away from the source and other objects that occlude the surface; " +
        "do not point at a toy sitting on the destination or an obstructed surface. " +
        "Before returning JSON, check the image pixels around your chosen destination coordinates: " +
        "they must visually match the requested color AND spatial region, not just the object category. " +
        "Keep the identifying color and region in destinationLabel when specified. A correct label with " +
        "coordinates in a different colored region is an incorrect answer. If the exact requested region " +
        "cannot be clearly identified in the image, return canExecute=false rather than another region. " +
        "All four coordinates MUST be between 0 and 1000. " +
        "Keep labels within 48 characters, reason within 120 characters, question within 160 characters. " +
        "Return ONLY JSON with exactly these ten fields: " +
        "{\"canExecute\":false,\"needsClarification\":false,\"question\":\"\",\"reason\":\"No clear move instruction\",\"objectLabel\":\"\",\"destinationLabel\":\"\"," +
        "\"objectX\":0,\"objectY\":0,\"destinationX\":0,\"destinationY\":0}.";

    private const string RetryHint =
        " The previous output was invalid. Include EACH key exactly once: " +
        "canExecute, needsClarification, question, reason, objectLabel, destinationLabel, objectX, objectY, destinationX, destinationY. " +
        "canExecute/needsClarification must be booleans, question/reason/labels strings, and all coordinates numbers. " +
        "Return one JSON object only, without Markdown fences or explanatory text. " +
        "Reject noise without asking. Preserve the same target-selection policy as the original request.";


    [System.Serializable]
    public class VisionRequest
    {
        public string model;
        public VisionMessage[] messages;
        public bool stream;
        public bool think;
        public JObject format;
        public JObject options;
        // How long Ollama keeps the model loaded after a request (default 5m). Reloading it later can fail
        // once VR and the Editor have taken the GPU memory.
        public string keep_alive = ModelKeepAlive;
    }


    [System.Serializable]
    public class VisionMessage
    {
        public string role;
        public string content;
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public string[] images;
    }


    [System.Serializable]
    public class OllamaResponse
    {
        public VisionMessage message;
    }


    [System.Serializable]
    public class VisionCommandResult
    {
        public bool canExecute;
        public bool needsClarification;
        public string question;
        public string reason;
        public string objectLabel;
        public string destinationLabel;
        public float objectX;
        public float objectY;
        public float destinationX;
        public float destinationY;
    }


    // Keep the view that produced the image: the headset may move during Ollama.
    private struct CapturedView
    {
        private Ray bottomLeft;
        private Ray bottomRight;
        private Ray topLeft;
        private Ray topRight;
        private Matrix4x4 worldToClip;
        private bool hasDroneReference, hasToyReference;
        private Vector3 dronePosition, droneForward, droneRight, referenceToyPosition;
        private Vector3 userPosition, userForward, userRight;
        private Vector3 forward;
        private bool hasSelectionRegion;
        private Ray selectionRegionAxis;
        private float selectionRegionHalfAngle;
        private Vector3 selectionFloorCenter;
        private float selectionFloorRadius;

        public bool HasSelectionRegion => hasSelectionRegion;
        public Vector3 SelectionRegionCenter => selectionFloorCenter;
        public Vector3 SearchAnchor => hasSelectionRegion ? selectionFloorCenter : hasToyReference ? referenceToyPosition : dronePosition;

        public CapturedView(Camera camera, bool regionActive, Vector3 regionCenter, float regionAngle,
            Transform drone = null, Transform referenceToy = null)
        {
            hasDroneReference = drone != null;
            hasToyReference = referenceToy != null;
            dronePosition = drone != null ? drone.position : Vector3.zero;
            droneForward = drone != null ? Vector3.ProjectOnPlane(drone.forward, Vector3.up).normalized : Vector3.zero;
            droneRight = drone != null ? Vector3.ProjectOnPlane(drone.right, Vector3.up).normalized : Vector3.zero;
            referenceToyPosition = referenceToy != null
                ? TrySeenBounds(referenceToy, out Bounds referenceBounds) ? referenceBounds.center : referenceToy.position
                : Vector3.zero;
            userPosition = camera.transform.position;
            userForward = Vector3.ProjectOnPlane(camera.transform.forward, Vector3.up).normalized;
            userRight = Vector3.ProjectOnPlane(camera.transform.right, Vector3.up).normalized;
            worldToClip = camera.projectionMatrix * camera.worldToCameraMatrix;
            forward = camera.cameraToWorldMatrix.MultiplyVector(Vector3.back).normalized;
            bottomLeft = camera.ViewportPointToRay(new Vector3(0f, 0f, 0f), Camera.MonoOrStereoscopicEye.Mono);
            bottomRight = camera.ViewportPointToRay(new Vector3(1f, 0f, 0f), Camera.MonoOrStereoscopicEye.Mono);
            topLeft = camera.ViewportPointToRay(new Vector3(0f, 1f, 0f), Camera.MonoOrStereoscopicEye.Mono);
            topRight = camera.ViewportPointToRay(new Vector3(1f, 1f, 0f), Camera.MonoOrStereoscopicEye.Mono);
            hasSelectionRegion = regionActive && Vector3.Dot(regionCenter - camera.transform.position, forward) > 0f;
            selectionRegionAxis = new Ray(camera.transform.position,
                hasSelectionRegion ? (regionCenter - camera.transform.position).normalized : forward);
            selectionRegionHalfAngle = Mathf.Clamp(regionAngle, 0f, 45f);
            selectionFloorCenter = regionCenter;
            selectionFloorRadius = Vector3.Distance(camera.transform.position, regionCenter) *
                Mathf.Tan(selectionRegionHalfAngle * Mathf.Deg2Rad);
            if (!HasValidDepth(bottomLeft) || !HasValidDepth(bottomRight) ||
                !HasValidDepth(topLeft) || !HasValidDepth(topRight))
                throw new System.InvalidOperationException("Invalid camera capture rays. Check the camera projection.");
        }

        public bool TryProjectPoint(Vector3 world, out Vector2 imagePoint)
        {
            imagePoint = default;
            Vector4 clip = worldToClip * new Vector4(world.x, world.y, world.z, 1f);
            if (!(clip.w > 0f) || float.IsInfinity(clip.w))
                return false;
            float x = (clip.x / clip.w + 1f) * .5f;
            float y = (clip.y / clip.w + 1f) * .5f;
            if (!(x >= 0f && x <= 1f && y >= 0f && y <= 1f))
                return false;
            imagePoint = new Vector2(x * CoordinateScale, (1f - y) * CoordinateScale);
            return true;
        }

        // Spatial ranking uses the pose captured with the image, not the pose after a model response.
        public bool TryMatchDirection(string reference, string direction, Vector3 candidate, out bool matches)
        {
            matches = false;
            if (reference != "user" && (!hasDroneReference || (reference == "toy" && !hasToyReference)))
                return false;
            Vector3 origin = reference == "user" ? userPosition : reference == "toy" ? referenceToyPosition : dronePosition;
            Vector3 ahead = reference == "user" ? userForward : droneForward;
            Vector3 right = reference == "user" ? userRight : droneRight;
            Vector3 axis = direction == "left" ? -right : direction == "right" ? right :
                direction == "back" ? -ahead : ahead;
            if (axis.sqrMagnitude < .5f)
                return false;
            matches = Vector3.Dot(Vector3.ProjectOnPlane(candidate - origin, Vector3.up), axis) > .03f;
            return true;
        }

        public Ray ViewportPointToRay(float x, float y)
        {
            Vector3 bottomOrigin = Vector3.Lerp(bottomLeft.origin, bottomRight.origin, x);
            Vector3 topOrigin = Vector3.Lerp(topLeft.origin, topRight.origin, x);
            // Scale directions to one camera-depth plane before interpolation.
            Vector3 bottomDirection = Vector3.Lerp(DepthDirection(bottomLeft), DepthDirection(bottomRight), x);
            Vector3 topDirection = Vector3.Lerp(DepthDirection(topLeft), DepthDirection(topRight), x);
            return new Ray(Vector3.Lerp(bottomOrigin, topOrigin, y),
                Vector3.Lerp(bottomDirection, topDirection, y).normalized);
        }

        public bool IsInsideSelectionRegion(float imageX, float imageY)
        {
            if (!hasSelectionRegion)
                return true;
            if (imageX < 0f || imageX > CoordinateScale || imageY < 0f || imageY > CoordinateScale)
                return false;
            Ray candidate = ViewportPointToRay(imageX / CoordinateScale, 1f - imageY / CoordinateScale);
            return Vector3.Angle(selectionRegionAxis.direction, candidate.direction) <= selectionRegionHalfAngle;
        }

        public bool IsTargetInsideSelectionRegion(Transform target)
        {
            if (!hasSelectionRegion)
                return true;
            if (target == null)
                return false;
            Vector3 centre = TrySeenBounds(target, out Bounds bounds) ? bounds.center : target.position;
            Vector3 offset = centre - selectionFloorCenter;
            offset.y = 0f;
            return offset.sqrMagnitude <= selectionFloorRadius * selectionFloorRadius;
        }

        private Vector3 DepthDirection(Ray ray)
        {
            return ray.direction / Vector3.Dot(ray.direction, forward);
        }

        private bool HasValidDepth(Ray ray)
        {
            float depth = Vector3.Dot(ray.direction, forward);
            return !float.IsNaN(depth) && !float.IsInfinity(depth) && depth > 0.0001f;
        }
    }


    void OnEnable()
    {
        ResolveDrone();
        RegisterRobotEvents();
    }


    void Start()
    {
        // Scene objects may not exist yet during OnEnable.
        ResolveDrone();
        RegisterRobotEvents();
        StartCoroutine(PrepareModel());
    }


    // Load the model now instead of at the first command, and report a load failure before anyone speaks.
    IEnumerator PreloadModel()
    {
        string json = JsonConvert.SerializeObject(new JObject { ["model"] = ModelName, ["keep_alive"] = ModelKeepAlive, ["messages"] = new JArray() });
        using (UnityWebRequest request = new UnityWebRequest(OllamaUrl, "POST"))
        {
            request.timeout = RequestTimeoutSeconds;
            request.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(json));
            request.downloadHandler = new DownloadHandlerBuffer();
            request.SetRequestHeader("Content-Type", "application/json");
            UnityWebRequestAsyncOperation sending = Send(request, out string refused);
            if (sending != null)
                yield return sending;
            if (refused == null && request.result == UnityWebRequest.Result.Success)
                Debug.Log("[SceneVision] VLM model " + ModelName + " is loaded on " + OllamaUrl + " and kept for " + ModelKeepAlive + ".");
            else
            {
                string why = refused ?? "HTTP " + request.responseCode + " " + request.error + OllamaErrorDetail(request);
                Debug.LogWarning("[SceneVision] Could not preload VLM model " + ModelName + " on " + OllamaUrl + ": " + why);
                // Say so before anyone speaks: no answer at all, or an error such as no such model on the server.
                ShowModelProblem(why, refused != null || request.responseCode == 0);
            }
        }
    }


    // Ollama puts the real reason in the response body, e.g. {"error":"memory layout cannot be allocated"}.
    static string OllamaErrorDetail(UnityWebRequest request)
    {
        string body = request.downloadHandler != null ? request.downloadHandler.text : null;
        if (string.IsNullOrWhiteSpace(body))
            return string.Empty;
        string message = body;
        try
        {
            JToken error = JObject.Parse(body)["error"];
            if (error != null) message = error.ToString();
        }
        catch (JsonException) { }
        message = message.Length > 200 ? message.Substring(0, 200) + "..." : message;
        bool memory = message.IndexOf("memory", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
            message.IndexOf("allocate", System.StringComparison.OrdinalIgnoreCase) >= 0;
        return " - Ollama: " + message + (memory
            ? " (not enough GPU/RAM to load the model: close other programs, or load the model before starting VR)"
            : string.Empty);
    }


    // Voice tasks are driven by the claw drone; replace a missing or disabled legacy robot reference.
    void ResolveDrone()
    {
        if (robotMove != null && robotMove.isActiveAndEnabled)
            return;
        DroneMove drone = DroneMove.FindInScene(captureCamera != null ? captureCamera.transform : null);
        if (drone == null)
            return;
        robotMove = drone;
        Debug.Log("[SceneVision] Voice tasks routed to drone: " + drone.name);
    }


    void LateUpdate()
    {
        if (debugOverlay != null)
            debugOverlay.SetVisible(showVisionDebug);
        highlight.Update();
    }

    // Controls only the VLM diagnostic overlay; the drone's dialogue display remains independent.
    public void SetDebugDisplay(bool visible)
    {
        showVisionDebug = visible;
        if (!visible)
        {
            if (debugOverlay != null)
                debugOverlay.SetVisible(false);
            return;
        }
        if (debugOverlay == null)
            debugOverlay = GetComponent<VisionDebugOverlay>();
        if (debugOverlay == null)
            debugOverlay = gameObject.AddComponent<VisionDebugOverlay>();
        debugOverlay.SetVisible(true);
        debugOverlay.ClearDisplay();
        debugOverlay.ShowMessage("Debug mode ready");
    }


    void PrepareDebugDisplay()
    {
        if (!showVisionDebug)
            return;
        if (debugOverlay == null)
            debugOverlay = GetComponent<VisionDebugOverlay>();
        if (debugOverlay == null)
            debugOverlay = gameObject.AddComponent<VisionDebugOverlay>();
        debugOverlay.SetVisible(true);
        debugOverlay.ClearDisplay();
        debugOverlay.ShowMessage("Capturing the image for VLM...");
    }


    void RegisterRobotEvents()
    {
        if (registeredRobot == robotMove)
            return;
        UnregisterRobotEvents();
        registeredRobot = robotMove;
        if (registeredRobot != null)
        {
            registeredRobot.TaskStatusChanged += OnRobotTaskStatusChanged;
            registeredRobot.CorrectionRequested += OnCorrectionRequested;
        }
    }


    void UnregisterRobotEvents()
    {
        if (registeredRobot != null)
        {
            registeredRobot.TaskStatusChanged -= OnRobotTaskStatusChanged;
            registeredRobot.CorrectionRequested -= OnCorrectionRequested;
        }
        registeredRobot = null;
    }


    void OnRobotTaskStatusChanged(string status)
    {
        LogInteraction("robot_state", status);
        if (!trackingAvatarTask || tryingPlannedError)
            return;
        if (debugOverlay != null)
            debugOverlay.ShowMessage(status);
        PublishTaskStatus(status, activeObjectDescription, activeDestinationDescription);
        if (status.StartsWith("Task failed:", System.StringComparison.Ordinal))
        {
            commandFailureReported = true;
            trackingAvatarTask = false;
            ResetCorrections();
            Flash("Sorry, I couldn't finish that.", 3f);
            nextAskAt = Time.time + AskAfterFailure;
            LogInteraction("task_failed", status.Substring("Task failed:".Length).Trim());
            CommandFinished?.Invoke(false, status);
        }
        else if (status == "Task completed")
        {
            // A wrong toy is back where it lay (a correction): the corrected task follows at once.
            if (HasFollowUp)
            {
                StartFollowUp();
                return;
            }
            trackingAvatarTask = false;
            LogInteraction("task_completed", activeObjectDescription + " -> " + activeDestinationDescription);
            // While Working / Stop To Listen: a correction that came too late for the way is carried out now, and one
            // still being said or worked out holds the trial's end.
            if (TakeLateCorrection())
                return;
            // After Task: the drone asks whether that is right; the study waits for the answer.
            if (Corrections == CorrectionMode.AfterTask)
                BeginReview();
            else
                Flash("Done!");
            // TaskSource and TaskDestination still name what was moved where.
            CommandFinished?.Invoke(true, status);
        }
    }


    void LogInteraction(string kind, string detail)
    {
        try { InteractionLogged?.Invoke(kind, detail ?? string.Empty); }
        catch (System.Exception exception) { Debug.LogException(exception, this); }
    }


    // Back to the study's menu: drop whatever the drone was doing, asking or about to ask, without reporting it as
    // a failed command.
    public void AbortInteraction()
    {
        trackingAvatarTask = false;
        ResetCorrections();
        ClearCorrectionEvidence();
        plannedToy = plannedBox = null;
        EndGesture();
        EndClarification();
        highlight.ClearAll();
        ReleaseRequest(activeRequest, true);
        StopAllCoroutines();
        DropCaptures();
        isProcessing = false;
        if (robotMove != null)
        {
            robotMove.StopShowing();
            if (robotMove.IsBusy)
                robotMove.CancelTask("Stopped: back to the menu.");
        }
        if (dialog != null)
        {
            dialog.Clear();
            dialog.ClearTags();
        }
        if (debugOverlay != null)
            debugOverlay.ClearDisplay();
        PublishTaskStatus("Idle", NotSelected, NotSelected);
    }


    // spoken: the words of an utterance (VoiceManager). The view held when its trigger was let go (study strategy
    // "capture at release") is claimed for them, and goes to the vision model only if these words start a vision step.
    public void FindObject(string userCommand, bool spoken)
    {
        // While the drone still works out a command, words cannot start another vision step ("stop" cancels it): the
        // running step keeps its own view.
        if (isProcessing)
        {
            FindObject(userCommand);
            return;
        }
        stepView?.Drop();
        stepView = spoken ? ClaimHeldView(userCommand) : null;
        FindObject(userCommand);
        if (isProcessing)
            return;
        // Stopped, answered without the model, or turned away: the view is not needed.
        stepView?.Drop();
        stepView = null;
    }

    public void FindObject(string userCommand)
    {
        Debug.Log(
            "SceneVision received command: " +
            userCommand
        );
        if (!isActiveAndEnabled)
        {
            Debug.LogWarning("SceneVision is disabled. Command cancelled.");
            LogCommandCannotExecute(userCommand, "SceneVision is disabled.", false);
            return;
        }
        ResolveDrone();
        if (captureCamera == null || robotMove == null)
        {
            Debug.LogError("Assign SceneVision captureCamera, and add a claw drone (Tools/Generate Claw Drone Robot).");
            LogCommandCannotExecute(userCommand, captureCamera == null
                ? "Capture camera is not assigned." : "No claw drone found in the scene.", false);
            return;
        }
        if (string.IsNullOrWhiteSpace(userCommand))
        {
            Debug.LogWarning("Empty command. Nothing to process.");
            LogCommandCannotExecute(userCommand, "The command is empty.", false);
            return;
        }
        userCommand = userCommand.Trim();
        string latestUserWords = userCommand;
        // The correction study: words while the drone works on a task, or waits to hear whether it got it right, correct
        // that task (SceneVisionCorrections).
        if (TryCorrect(userCommand))
            return;
        // "Stop" stops a running task and asks what is wrong, as a stare or a raised palm does; while the drone still
        // works out a command, it drops the command. During a question it cancels, as before.
        if (IsStopRequest(userCommand))
        {
            if (isProcessing)
            {
                CancelVisionStep();
                return;
            }
            if (robotMove.IsBusy && !robotMove.IsAwaitingCorrection)
            {
                StopForCorrection("You said stop");
                return;
            }
            if (gestureStep == GestureStep.Marked && gestureSource != null)
            {
                RejectMarkedToy(userCommand);
                return;
            }
            // Stopped already (by the start of this very sentence, a stare or a palm): "stop" changes nothing and is
            // not the correction the drone waits for.
            if (robotMove.IsAwaitingCorrection)
                return;
            if (!IsAwaitingClarification)
            {
                Flash("OK.");
                return;
            }
        }
        // With voice and gestures: "no" to the toy chosen by finger lets the user point again.
        if (!isProcessing && gestureStep == GestureStep.Marked && gestureSource != null && StartsWithNo.IsMatch(userCommand))
        {
            RejectMarkedToy(userCommand);
            return;
        }
        // Answers to the drone's own questions: a task it stopped after a stare, or candidates it is showing.
        if (!isProcessing && robotMove.IsAwaitingCorrection && HandleCorrectionReply(userCommand))
            return;
        if (!isProcessing && Touring && HandleTourReply(userCommand))
            return;
        if (isProcessing || robotMove.IsBusy)
        {
            Debug.LogWarning("A vision request or drone task is already running. Please wait.");
            LogInteraction("busy", userCommand);
            return;
        }

        if (IsUnscopedConfirmation(userCommand, IsAwaitingClarification))
        {
            LogInteraction("confirmation_without_context", userCommand);
            PublishTaskStatus("No pending candidate to confirm. Please say what to move and where.");
            Flash("Please tell me what to move and where.");
            return;
        }

        if (!IsAwaitingClarification || IsNewTransferCommand(userCommand))
            ClearCorrectionEvidence();

        // Voice and gestures together: what the finger showed stands in for "this" and "there". With both shown, the
        // targets are known and the model is not needed.
        Pointed pointed = TakePointedTargets(userCommand);
        if (pointed.toy != null && pointed.box != null && !IsCancellation(userCommand))
        {
            NotePointed(pointed);
            StartGestureTask(pointed.toy, pointed.box, pointed.boxPoint, userCommand);
            return;
        }
        // With the ray only: the ray on the toy and a box named by its number leave the model nothing to work out.
        if (PointsWithRayOnly && pointed.toy != null && !IsCancellation(userCommand) &&
            TryNumberedBoxIn(userCommand, pointed.toy, out Transform numbered, out Vector3 numberedFloor))
        {
            NotePointed(pointed);
            StartGestureTask(pointed.toy, numbered, numberedFloor, userCommand);
            return;
        }
        string shown = PointingNote(pointed);

        if (IsAwaitingClarification && IsCancellation(userCommand))
        {
            EndClarification();
            LogInteraction("cancelled", userCommand);
            PublishTaskStatus("Cancelled. " + NewCommandHint, NotSelected, NotSelected);
            if (debugOverlay != null)
                debugOverlay.ShowMessage("Task cancelled. " + NewCommandHint);
            Flash("OK, cancelled.");
            return;
        }
        if (IsAwaitingClarification && IsAmbiguousConfirmation(ClarificationQuestion, userCommand))
        {
            string previousQuestion = ClarificationQuestion;
            AppendClarification(userCommand);
            BeginClarification(new VisionCommandResult {
                needsClarification = true,
                question = "Please name one option. " + ShortText(previousQuestion, 130)
            });
            return;
        }
        if (IsAwaitingClarification && !IsNewTransferCommand(userCommand))
        {
            Debug.Log("[SceneVision] Continuing transfer: " + PendingOriginalCommand + "; latest reply: " + userCommand);
            userCommand = AppendClarification(userCommand + shown);
        }
        else
        {
            EndClarification();
            userCommand += shown;
            PendingOriginalCommand = userCommand;
            conversation.Add(new VisionMessage { role = "user", content = userCommand });
        }

        objectLabel = destinationLabel = NotSelected;
        PinPointed(pointed);
        // Only the latest user's words can pin a box. A robot's question in the dialogue is not an instruction.
        PinExplicitDestination(latestUserWords);
        StartVisionStep(userCommand, CaptureAndAsk(userCommand), "Command received. Checking the scene...");
        Say("Let me see...");
    }


    void StartVisionStep(string command, IEnumerator step, string status)
    {
        objectHitName = destinationHitName = null;
        PublishTaskStatus(status);
        commandExecutionStarted = false;
        commandFailureReported = false;
        currentCommand = command;
        PrepareDebugDisplay();
        RegisterRobotEvents();
        isProcessing = true;
        StartCoroutine(RunVisionStep(command, step));
    }


    // Every vision step ends the same way: report a command that could not start, and close the conversation
    // unless the drone is waiting for an answer. A correction of the task (SceneVisionCorrections) keeps the drone
    // facing the user and its words.
    IEnumerator RunVisionStep(string userCommand, IEnumerator step)
    {
        bool correction = correctionStep;
        try
        {
            yield return step;
        }
        finally
        {
            if (!commandExecutionStarted && !commandFailureReported && !IsAwaitingClarification)
                LogCommandCannotExecute(userCommand, "The robot task could not be started.");
            isProcessing = false;
            stepView?.Drop();
            stepView = null;
            if (!IsAwaitingClarification)
            {
                if (correction)
                {
                    correctionStep = false;
                    ForgetConversation();
                }
                else
                    EndClarification();
            }
        }
    }


    // The view to ask about: the one held when the trigger was let go on these words, else the view now. Waits for its
    // JPEG (made on a worker thread) before asking.
    IEnumerator CaptureAndAsk(string userCommand)
    {
        if (stepView != null)
        {
            float age = Time.realtimeSinceStartup - stepView.takenAt;
            Debug.Log("[SceneVision] Using the view held when the trigger was let go, " + age.ToString("0.0") + " s ago.");
            LogInteraction("view", "held at trigger release, " + age.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) +
                " s before the model was asked");
        }
        else
        {
            Debug.Log("Capturing scene...");
            stepView = TakeCapture(out string failure);
            if (stepView == null)
            {
                Debug.LogError(failure + " Command cancelled.");
                LogCommandCannotExecute(currentCommand, failure);
                yield break;
            }
        }
        // Kept in stepView while its JPEG is made, so a cancelled command still frees its texture (DropCaptures).
        ViewCapture capture = stepView;
        bool ready = false;
        yield return FinishCapture(capture, ok => ready = ok);
        stepView = null;
        if (!ready)
            yield break;
        // Where the drone was in this image goes to the model with it, and what the user's hand and ray in it are.
        droneNote = capture.droneNote;
        pointingNote = capture.pointingNote;
        if (capture.pointing)
            LogInteraction("pointing_in_view", (capture.pointedTarget != null ? capture.pointedTarget.name : "nothing") +
                (capture.pointedIsBox ? " (box)" : string.Empty));
        Debug.Log("Image captured.");
        yield return SendToVLM(capture.base64, userCommand, capture.view);
    }

    static bool IsCancellation(string text)
    {
        string command = text.Trim().TrimEnd(TerminalPunctuation).Trim();
        return Regex.IsMatch(command,
            @"^(?:cancel(?: the (?:task|command))?|never mind|nevermind|stop|forget it|取消|取消任务|算了|停止|不用了)$",
            RegexOptions.IgnoreCase);
    }

    string AppendClarification(string answer)
    {
        RecordReply(answer);
        IsAwaitingClarification = false;
        return "Original transfer command: " + PendingOriginalCommand +
            "\nClarification conversation:" + clarificationHistory;
    }

    static bool IsNewTransferCommand(string text)
    {
        return Regex.IsMatch(text,
            @"^(?:(?:please|could you|can you|would you)\s+)*(?:put|place|move|take|bring|pick up|set)\b|^(?:请)?(?:把|将|拿|放|移动)",
            RegexOptions.IgnoreCase);
    }

    static bool IsAmbiguousConfirmation(string question, string answer)
    {
        string reply = (answer ?? string.Empty).Trim().TrimEnd(TerminalPunctuation).Trim();
        bool onlyYes = Regex.IsMatch(reply,
            @"^(?:yes|yeah|yep|sure|ok|okay|correct|that'?s right|是|是的|对|对的|好的|没错)$",
            RegexOptions.IgnoreCase);
        return onlyYes && Regex.IsMatch(question ?? string.Empty,
            @"\bor\b|还是|或者|或是|二选一", RegexOptions.IgnoreCase);
    }

    static bool IsUnscopedConfirmation(string words, bool awaitingClarification)
    {
        string text = (words ?? string.Empty).Trim().TrimEnd(TerminalPunctuation).Trim();
        return !awaitingClarification && (YesReply.IsMatch(text) || NoReply.IsMatch(text) || ContinueReply.IsMatch(text));
    }

    void PinExplicitDestination(string command)
    {
        bool explicitDestination = TryExplicitCorrectionDestination(command, out string destinationWords);
        if ((!explicitDestination && BoxNumberIsSourceLocation(command)) ||
            !TryNumberedBoxIn(explicitDestination ? destinationWords : command, null, out Transform box, out Vector3 floor))
            return;
        pinnedDestination = box;
        pinnedDestinationPoint = floor;
        destinationLabel = FriendlyName(box);
        LogInteraction("destination_pinned", destinationLabel + "; source=explicit user destination");
    }

    bool WantsClarification(VisionCommandResult result)
    {
        return NeedsTargetClarification(result) || (conversation.Count > 1 && IsRecoverableClarificationRejection(result));
    }

    static bool NeedsTargetClarification(VisionCommandResult result)
    {
        if (result.canExecute) return false;
        if (result.needsClarification) return true;
        // Old eight-field model responses have no explicit clarification flag.
        // Rejecting a non-task or transport error must not open a conversation.
        string reason = result.reason ?? string.Empty;
        if (Regex.IsMatch(reason,
            @"unrelated|greeting|noise|no (?:clear )?(?:move|transfer|task) instruction|competing instructions|network|HTTP|empty command",
            RegexOptions.IgnoreCase)) return false;
        return Regex.IsMatch(reason,
            @"ambig|(?:unclear|uncertain) (?:which|target|object|source|destination|reference)|not clear which|cannot determine (?:which|the intended)|missing (?:source|destination|object|target)|(?:source|destination|target|object).*(?:missing|unspecified|not specified|not visible|not found|cannot be (?:clearly )?(?:located|identified))|cannot (?:clearly )?(?:locate|identify|see) (?:the |a |which )?(?:source|destination|target|object|requested region)|不明确|无法确定|多个.*(?:物体|目标|床|熊)",
            RegexOptions.IgnoreCase);
    }

    static bool IsRecoverableClarificationRejection(VisionCommandResult result)
    {
        if (result.canExecute || result.needsClarification) return false;
        string reason = result.reason ?? string.Empty;
        if (Regex.IsMatch(reason,
            @"unrelated|greeting|noise|competing instructions|network|HTTP",
            RegexOptions.IgnoreCase)) return false;
        return Regex.IsMatch(reason,
            @"invalid terms|does not (?:match|exist)|do not (?:match|exist)|no (?:clear )?(?:action|move|transfer|task)|lacks? (?:an? )?(?:action|verb)|missing (?:an? )?(?:action|verb)|not (?:a |an? )?(?:complete |clear )?(?:command|instruction)|cannot.*(?:identify|locate)|不匹配|不存在|没有.*(?:动作|指令)",
            RegexOptions.IgnoreCase);
    }

    VisionMessage[] BuildMessages(string systemPrompt, string base64Image)
    {
        var messages = new List<VisionMessage> { new VisionMessage { role = "system", content = systemPrompt } };
        for (int i = 0; i < conversation.Count; i++)
        {
            VisionMessage turn = conversation[i];
            bool withImage = i == conversation.Count - 1 && turn.role == "user" && !string.IsNullOrEmpty(base64Image);
            // Where the drone is in this image goes with it, for "next to you", "your left", and what the user's hand and
            // pointing ray in it are, for "this" and "there" (neither kept in the conversation).
            string notes = (droneNote.Length > 0 ? "\n" + droneNote : string.Empty) +
                (pointingNote.Length > 0 ? "\n" + pointingNote : string.Empty);
            messages.Add(new VisionMessage { role = turn.role,
                content = withImage ? turn.content + notes : turn.content,
                images = withImage ? new[] { base64Image } : null });
        }
        return messages.ToArray();
    }

    // This note is stored with the capture, so its reference frame stays with that image.
    // Describe ground directions explicitly: the airborne body's image position is not a floor depth reference.
    string DescribeDrone(Camera camera)
    {
        if (robotMove == null)
            return string.Empty;
        Transform drone = robotMove.transform;
        ClawDrone body = drone.GetComponent<ClawDrone>();
        Vector3 centre = body != null ? drone.TransformPoint(body.bodyCenter) : drone.position;
        Vector3 at = camera.WorldToViewportPoint(centre, Camera.MonoOrStereoscopicEye.Mono);
        bool inView = at.z > 0f && at.x >= 0f && at.x <= 1f && at.y >= 0f && at.y <= 1f;
        Vector3 camForward = Vector3.ProjectOnPlane(camera.transform.forward, Vector3.up).normalized;
        Vector3 camRight = Vector3.ProjectOnPlane(camera.transform.right, Vector3.up).normalized;
        Vector3 facing = Vector3.ProjectOnPlane(drone.forward, Vector3.up).normalized;
        Vector3 left = -Vector3.ProjectOnPlane(drone.right, Vector3.up).normalized;
        float distance = Vector3.Distance(camera.transform.position, centre);
        string where = inView
            ? "is at x=" + Mathf.RoundToInt(at.x * CoordinateScale) + ", y=" + Mathf.RoundToInt((1f - at.y) * CoordinateScale) +
              " in this image (0-1000 from its top-left corner)"
            : "is not in this image (it is " + (at.z <= 0f ? "behind the user" : Vector3.Dot(centre - camera.transform.position,
                camRight) < 0f ? "to the left of the image" : "to the right of the image") + ")";
        Vector3 towardUser = Vector3.ProjectOnPlane(camera.transform.position - drone.position, Vector3.up);
        // Pointing can capture a frame before the listening turn finishes. Only describe a
        // face-to-face frame when that captured pose supports it; this never blocks a task.
        bool faceToFace = Corrections == CorrectionMode.StopToListen && robotMove.IsAwaitingCorrection &&
            towardUser.sqrMagnitude > .01f && facing.sqrMagnitude > .01f && Vector3.Angle(facing, towardUser) <= 15f;
        string directions = faceToFace
            ? "The application has determined that the drone is facing the user in this captured image. Use this supplied " +
              "face-to-face reference directly; you do not need to infer the drone's heading from its appearance. " +
              "ROBOT FRONT is the floor side extending from the ground reference TOWARD THE USER. ROBOT BACK is the " +
              "opposite floor side, AWAY FROM THE USER. ROBOT LEFT is the user's right-hand side WHEN THE USER FACES " +
              "THE DRONE; ROBOT RIGHT is that user's left-hand side. These left/right relations use the face-to-face " +
              "reference, independently of any head turn or tilt in the image. "
            : "The application supplies these approximate horizontal directions from that reference in this image: FRONT extends " +
              DescribeGroundHeading(facing, camForward, camRight) + "; BACK extends " +
              DescribeGroundHeading(-facing, camForward, camRight) + "; the drone's LEFT extends " +
              DescribeGroundHeading(left, camForward, camRight) + "; its RIGHT extends " +
              DescribeGroundHeading(-left, camForward, camRight) + ". ";
        return "[Spatial reference for THIS captured image: the flying drone the user talks to " + where + ", " +
            distance.ToString("0.0") + " m from the user. \"You\" and \"your\" refer to the DRONE; \"me\" and \"my\" " +
            "refer to the USER viewing the scene through this camera. For toys on the floor, use the ground point " +
            "directly below the drone as the reference origin. \"In front of you\" means the ground side along the drone's " +
            "horizontal facing direction; \"behind you\" means the opposite ground side. \"Under you\" means that ground " +
            "reference itself. " + directions + "Use these directions to resolve the requested side " +
            "before locating the toy. Image top/bottom and generic foreground/background do not define the drone's " +
            "front/back. Return numerical target locations in the ORIGINAL IMAGE coordinates: x increases to the image's " +
            "right and y increases downward; follow the requested JSON field or array order. The robot-relative words " +
            "describe which object to select, while its point remains an image location. " +
            "This reference describes the drone at the moment THIS image was captured; use it for this " +
            "request even if the drone turns later.]" + DescribeHeldToyReference(camera);
    }

    // Captured with the image. A returning wrong toy can still be held after taskSource changes.
    string DescribeHeldToyReference(Camera camera)
    {
        if (robotMove == null || !robotMove.HoldsObject)
            return string.Empty;
        Transform held = returnedToy != null && IsHeld(returnedToy) ? returnedToy :
            taskSource != null && IsHeld(taskSource) ? taskSource : null;
        if (held == null)
            return string.Empty;
        Vector3 centre = TrySeenBounds(held, out Bounds bounds) ? bounds.center : held.position;
        string location = "projected centre " + DescribeImagePoint(camera, centre);
        if (gestures != null)
        {
            Vector3 ground = new Vector3(centre.x, gestures.selectionFloorHeight, centre.z);
            location += "; ground reference directly beneath it " + DescribeImagePoint(camera, ground);
        }
        return " [Held toy in THIS image: the drone holds the " + FriendlyName(held) + ", " + location + ". " +
            "If 'it' or 'this toy' has no other named or pointed referent, use this held toy. Use its CURRENT horizontal " +
            "position, not its former pickup position. It remains a spatial reference; 'another' selects a different toy. " +
            "For unqualified front/back/left/right of this toy, apply the supplied drone directions at the toy's ground " +
            "reference. If the user explicitly means the toy's own facing, use its visible face/orientation instead; " +
            "the toy's model axes are not supplied as evidence of its facing. Positions use 0-1000 image coordinates.]";
    }

    static string DescribeImagePoint(Camera camera, Vector3 world)
    {
        Vector3 at = camera.WorldToViewportPoint(world, Camera.MonoOrStereoscopicEye.Mono);
        if (at.z <= 0f || at.x < 0f || at.x > 1f || at.y < 0f || at.y > 1f)
            return "outside the image";
        return "x=" + Mathf.RoundToInt(at.x * CoordinateScale) + ", y=" + Mathf.RoundToInt((1f - at.y) * CoordinateScale);
    }

    // Wording only: include both components for an oblique heading, without filtering any candidate.
    static string DescribeGroundHeading(Vector3 direction, Vector3 cameraForward, Vector3 cameraRight)
    {
        float depth = Vector3.Dot(direction, cameraForward), side = Vector3.Dot(direction, cameraRight);
        string depthWords = depth < -.25f ? "toward the user/camera" : depth > .25f ? "away from the user/camera" : string.Empty;
        string sideWords = side < -.25f ? "toward the image's LEFT" : side > .25f ? "toward the image's RIGHT" : string.Empty;
        if (depthWords.Length == 0) return sideWords.Length > 0 ? sideWords :
            "in that drone-relative direction (its image direction is not reliably resolved from this camera view)";
        return depthWords + (sideWords.Length > 0 ? " and " + sideWords : string.Empty);
    }

    void BeginClarification(VisionCommandResult result)
    {
        IsAwaitingClarification = true;
        ClarificationQuestion = string.IsNullOrWhiteSpace(result.question)
            ? "Which object should I move? Describe its color or position."
            : result.question;
        conversation.Add(new VisionMessage { role = "assistant", content = ClarificationQuestion });
        LogInteraction("clarification", ClarificationQuestion);
        AttendToUser();
        LastTaskStatus = "Task: Waiting for clarification\nQuestion: " + ShortText(ClarificationQuestion, 160) +
            "\nReply with a color or position; say cancel to stop.";
        TaskStatusChanged?.Invoke(LastTaskStatus);
        ClarificationRequested?.Invoke(ClarificationQuestion);
        // The question itself as the bubble's title, the model's explanation around it in smaller text.
        string[] sentences = Regex.Split(ClarificationQuestion.Trim(), @"(?<=[.?!。？！])\s+");
        int asked = System.Array.FindIndex(sentences, sentence => sentence.EndsWith("?") || sentence.EndsWith("？"));
        if (asked < 0)
            asked = sentences.Length - 1;
        var others = new List<string>(sentences);
        others.RemoveAt(asked);
        Say(ShortText(sentences[asked], 90), ShortText(string.Join(" ", others), QuestionMaxLength),
            PointsWithRayOnly ? "Answer, pointing if you like; say cancel to stop"
                : speechWithGestures ? "Answer, or point at the one you mean; say cancel to stop"
                : "Reply by voice or keyboard; say cancel to stop");
        if (debugOverlay != null)
            debugOverlay.ShowMessage("Waiting for clarification: " + ShortText(ClarificationQuestion, 160));
        Debug.Log("[SceneVision] Waiting for user clarification: " + ClarificationQuestion);
    }

    void EndClarification()
    {
        EndTour();
        StopAttending();
        ForgetConversation();
        if (dialog != null)
        {
            dialog.ClearTags();
            dialog.Clear(true);
        }
    }

    // The exchange about the current command, without touching what the drone shows or which way it faces.
    void ForgetConversation()
    {
        IsAwaitingClarification = false;
        PendingOriginalCommand = string.Empty;
        ClarificationQuestion = string.Empty;
        clarificationHistory = string.Empty;
        conversation.Clear();
        pinnedSource = pinnedDestination = null;
        pinnedSourceRegionView = default;
        hasPinnedSourceRegionView = false;
        knownObject = knownDestination = null;
        rejectedTargets.Clear();
        rejectedLabels.Clear();
    }

    void StopAttending()
    {
        if (attentionRobot != null)
            attentionRobot.ClearHeadAttentionTarget(attentionTarget);
        attentionRobot = null;
        attentionTarget = null;
    }

    void RecoverFromInvalidResponse(string reason)
    {
        // A correction While Working is never asked about: the drone carries on as it was.
        if (correctionStep && !CorrectionAnswers)
        {
            LogCommandCannotExecute(currentCommand, "The model's answer could not be read.");
            return;
        }
        // Parsing failure is not cancellation: a second spoken answer still belongs
        // to the same pending transfer and its earlier user/assistant messages.
        Debug.LogWarning("[SceneVision] Model response could not be read; keeping the pending task. " + reason);
        BeginClarification(new VisionCommandResult {
            needsClarification = true,
            reason = "Model response format was invalid; original task kept.",
            question = string.IsNullOrWhiteSpace(ClarificationQuestion)
                ? "Please describe the object and destination again, or say cancel."
                : ClarificationQuestion
        });
    }


    void OnDisable()
    {
        UnregisterRobotEvents();
        ResetCorrections();
        EndGesture();
        EndClarification();
        highlight.ClearAll();
        if (isProcessing && !commandExecutionStarted)
        {
            Debug.LogWarning("SceneVision was disabled. Pending command cancelled.");
            LogCommandCannotExecute(currentCommand, "SceneVision was disabled before the task could start.");
        }
        ReleaseRequest(activeRequest, true);
        StopAllCoroutines();
        DropCaptures();
        isProcessing = false;
        if (debugOverlay != null)
        {
            debugOverlay.ClearDisplay();
            debugOverlay.SetVisible(false);
        }
    }


    void ReleaseRequest(UnityWebRequest request, bool abort = false)
    {
        // Clear ownership first: disabling and coroutine cleanup must not dispose twice.
        if (request == null || activeRequest != request)
            return;
        activeRequest = null;
        try
        {
            if (abort)
                request.Abort();
        }
        finally
        {
            request.Dispose();
        }
    }


    string TaskSystemPrompt(CapturedView view)
    {
        bool initialGuess = AllowInitialRegionGuess && view.HasSelectionRegion && !correctionStep &&
            string.IsNullOrEmpty(clarificationHistory);
        LogInteraction("source_selection_policy", initialGuess ? "initial broad-region best match" : "description and correction constraints");
        return SystemPrompt.Replace("{sourceChoicePolicy}", initialGuess ? InitialRegionChoicePolicy : StrictSourceChoicePolicy)
            .Replace("{ambiguityPolicy}", initialGuess ? InitialRegionAmbiguityPolicy : StrictAmbiguityPolicy);
    }

    // The visible ring is a floor disk. Test a resolved toy's footprint, so its raised head need not lie in a tiny image cone.
    bool SourcePointInsideRegion(CapturedView view, float x, float y)
    {
        if (!view.HasSelectionRegion)
            return true;
        if (x < 0f || x > CoordinateScale || y < 0f || y > CoordinateScale || float.IsNaN(x) || float.IsNaN(y))
            return false;
        Ray ray = view.ViewportPointToRay(x / CoordinateScale, 1f - y / CoordinateScale);
        return TryToyAlong(ray, out Transform toy) ? view.IsTargetInsideSelectionRegion(toy) : view.IsInsideSelectionRegion(x, y);
    }

    bool SourceSelectionInsideRegion(CapturedView view, Transform source, float x, float y)
    {
        return !view.HasSelectionRegion || (source != null
            ? view.IsTargetInsideSelectionRegion(source) : SourcePointInsideRegion(view, x, y));
    }

    bool TryPrepareRegionExecution(VisionCommandResult result, string command, CapturedView view)
    {
        if (!ExecuteBestRegionCandidateOnMiss || !view.HasSelectionRegion)
            return false;
        string transfer = string.IsNullOrWhiteSpace(PendingOriginalCommand) ? command : PendingOriginalCommand;
        if (!HasTransferAction(transfer))
            return false;
        Transform destination = pinnedDestination != null ? pinnedDestination : NumberedBox(result.destinationLabel);
        if (destination == null || !TryBoxFloor(destination, null, out RaycastHit floor))
            return false;
        string description = string.IsNullOrWhiteSpace(result.objectLabel) ? transfer : result.objectLabel;
        if (!TryRegionExecutionFallback(view, description, null, out Transform source, out string reason))
            return false;
        pinnedSource = source;
        pinnedSourceRegionView = view;
        hasPinnedSourceRegionView = true;
        pinnedDestination = destination;
        pinnedDestinationPoint = floor.point;
        objectLabel = result.objectLabel = FriendlyName(source);
        destinationLabel = result.destinationLabel = FriendlyName(destination);
        result.canExecute = true;
        result.needsClarification = false;
        result.question = string.Empty;
        result.reason = "Executing an uncertain source estimate inside the pointing region.";
        result.objectX = result.objectY = float.NaN;
        LogInteraction("source_estimate_execution", reason + "; destination=" + destination.name);
        return true;
    }

    static bool HasTransferAction(string command)
    {
        string text = (command ?? string.Empty).Trim();
        if (Regex.IsMatch(text, @"\b(?:don't|do not|never)\s+(?:put|place|move|take|bring|pick|set)\b|不要(?:移动|放|拿)|别(?:移动|放|拿)", RegexOptions.IgnoreCase) ||
            Regex.IsMatch(text, @"^(?:what|why|where|who|when|how|suppose|imagine)\b", RegexOptions.IgnoreCase))
            return false;
        return Regex.IsMatch(text, @"\b(?:put|place|move|take|bring|pick up|set)\b|把|将|移动|放进", RegexOptions.IgnoreCase);
    }

    IEnumerator SendToVLM(
        string base64Image,
        string userCommand,
        CapturedView capturedView
    )
    {
        VisionCommandResult result = null;
        ModelReply finalReply = null;
        string lastResponseError = string.Empty;
        float modelStartedAt = Time.realtimeSinceStartup;
        lastModelName = ModelDisplayName;
        lastModelLatencyMs = -1f;
        lastModelObjectLabel = lastModelDestinationLabel = string.Empty;
        lastModelObjectX = lastModelObjectY = lastModelDestinationX = lastModelDestinationY = float.NaN;
        // Invalid JSON gets one retry with the SAME image; never guess missing fields.
        for (int attempt = 0; attempt < 2; attempt++)
        {
            Debug.Log(attempt == 0 ? "Sending image to VLM (" + ModelDisplayName + ")..." : "Retrying invalid VLM JSON once...");
            PublishTaskStatus(attempt == 0 ? "Interpreting speech and visible targets..." : "Invalid model response. Retrying once...");
            if (debugOverlay != null)
                debugOverlay.ShowMessage(attempt == 0 ? "Waiting for VLM points..." : "Retrying invalid VLM response...");

            var reply = new ModelReply();
            string prompt = TaskSystemPrompt(capturedView);
            yield return AskModel(BuildMessages(attempt == 0 ? prompt : prompt + RetryHint, base64Image),
                CreateCoordinateSchema(), reply);
            finalReply = reply;

            if (reply.failure != null)
            {
                lastModelLatencyMs = (Time.realtimeSinceStartup - modelStartedAt) * 1000f;
                Debug.LogError("VLM Error (" + ModelDisplayName + "): " + reply.failure + ". Drone task cancelled.");
                LogCommandCannotExecute(userCommand, "VLM request failed: " + reply.failure);
                if (reply.unreachable)
                    ShowModelProblem(reply.failure, true);
                yield break;
            }

            try
            {
                if (reply.text == null)
                    throw new System.FormatException(reply.problem);
                Debug.Log("===== RAW VLM RESPONSE (" + reply.model + ") =====\n" + reply.text);
                result = ParseVisionResult(reply.text);
            }
            catch (System.Exception exception)
            {
                lastResponseError = exception.Message;
                if (attempt == 0)
                    Debug.LogWarning("Invalid VLM JSON: " + exception.Message + " Retrying once.");
                else
                    Debug.LogWarning("VLM response is still invalid after retry; the pending task will be kept.");
            }

            if (result != null)
                break;
        }

        if (result == null)
        {
            lastModelLatencyMs = (Time.realtimeSinceStartup - modelStartedAt) * 1000f;
            RecoverFromInvalidResponse(lastResponseError);
            yield break;
        }
        RememberEvidence(result, base64Image, capturedView);
        lastModelName = finalReply != null && !string.IsNullOrWhiteSpace(finalReply.model) ? finalReply.model : ModelDisplayName;
        // Before the short questions below, which look for any toy of that kind and would lose the one the ray is on.
        TrustRay(result, capturedView);

        // A source point outside the cone is replaced only by a point returned for a matching toy inside the green
        // region. If no such toy is found, ask the participant to point again instead of falling back to the exact ray.
        if (capturedView.HasSelectionRegion && result.canExecute &&
            !SourcePointInsideRegion(capturedView, result.objectX, result.objectY))
            yield return SelectSourceInsideRegion(base64Image, userCommand, capturedView, result);

        if (!result.canExecute)
            TryPrepareRegionExecution(result, userCommand, capturedView);

        // The long task prompt decides what to move and where; a small model then locates each target far more
        // accurately when asked one short location-only question (measured: boxes 2/8 -> 7/8, toys 7/8).
        if (refinePointsWithShortQuestions && result.canExecute)
        {
            PublishTaskStatus("Locating the object and destination precisely...");
            if (debugOverlay != null)
                debugOverlay.ShowMessage("Locating the object and destination precisely...");
            // A target the user picked from the drone's candidates needs no locating, nor a box named by its number.
            if (pinnedSource == null && !capturedView.HasSelectionRegion)
                yield return RefinePoint(base64Image, result, false);
            if (pinnedDestination == null && NumberedBox(result.destinationLabel) == null)
                yield return RefinePoint(base64Image, result, true);
            TrustRay(result, capturedView);
        }

        // An unclear target: find the likeliest candidates, so the drone can show them instead of only asking. Not for a
        // correction of a task: the drone cannot fly off to show them in the middle of it.
        tour.Clear();
        if (!result.canExecute && showCandidatesWithDrone && robotMove != null && WantsClarification(result) && !correctionStep)
            yield return FindCandidates(base64Image, capturedView, result);

        lastModelLatencyMs = (Time.realtimeSinceStartup - modelStartedAt) * 1000f;
        lastModelObjectLabel = result.objectLabel ?? string.Empty;
        lastModelDestinationLabel = result.destinationLabel ?? string.Empty;
        lastModelObjectX = result.objectX;
        lastModelObjectY = result.objectY;
        lastModelDestinationX = result.destinationX;
        lastModelDestinationY = result.destinationY;
        HandleDecision(result, userCommand, capturedView);
    }


    IEnumerator SelectSourceInsideRegion(string base64Image, string userCommand, CapturedView view, VisionCommandResult result)
    {
        string label = string.IsNullOrWhiteSpace(result.objectLabel) ? "the object described in the user's command" : result.objectLabel.Trim();
        string question = "The bright green circle is a pointing selection region. Find the movable toy that best matches " +
            "the source description \"" + label + "\" in this command: \"" + userCommand + "\". Return the centre point " +
            "of that toy only if its floor footprint is inside the green circle. Ignore all toys outside the circle. " +
            "If no matching movable toy is inside, return found=false. Return that centre as " + PointWording + ".";
        JObject answer = null;
        yield return AskAboutImage(question, base64Image, PointSchema(), value => answer = value);
        if (answer != null && answer.Value<bool?>("found") == true && TryReadPoint(answer, out float x, out float y) &&
            SourcePointInsideRegion(view, x, y))
        {
            result.objectX = x;
            result.objectY = y;
            LogInteraction("selection_region_selected", label + " at image point " +
                x.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + "," +
                y.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture));
            yield break;
        }
        result.canExecute = false;
        result.needsClarification = true;
        result.question = "I could not identify a matching toy inside the green pointing region. Could you point at the toy again?";
        result.reason = "No matching movable toy was identified inside the pointing selection region.";
        LogInteraction("selection_region_failed", "Could not find " + label + " inside the pointing region.");
    }


    // Asks for the centre of one labelled target on the same image and replaces the task prompt's point
    // when the model finds it. Any failure keeps the original point.
    IEnumerator RefinePoint(string base64Image, VisionCommandResult result, bool destination)
    {
        string label = destination ? result.destinationLabel : result.objectLabel;
        if (string.IsNullOrWhiteSpace(label))
            yield break;
        string question = "Find the " + label.Trim() + " in the image. " +
            (destination ? "If it is a numbered box, return the centre of the white sign that shows its number. " : "") +
            (pointingNote.Length > 0 ? "The user's hand and a thin magenta pointing line may be in the image; they are not " +
                "objects. " : "") +
            "Return JSON with found=true and the centre of " + (destination ? "it" : "that object") +
            " as " + PointWording + ". If it is not visible, return found=false.";
        JObject answer = null;
        yield return AskAboutImage(question, base64Image, PointSchema(), reply => answer = reply);
        string kind = destination ? "DESTINATION" : "OBJECT";
        if (answer == null)
        {
            Debug.LogWarning("[SceneVision] Precise " + kind + " location failed; keeping the task point.");
            yield break;
        }
        try
        {
            if (answer.Value<bool?>("found") != true || !TryReadPoint(answer, out float x, out float y))
            {
                Debug.Log("[SceneVision] Precise " + kind + " location did not find \"" + label + "\"; keeping the task point.");
                yield break;
            }
            Debug.Log("[SceneVision] Precise " + kind + " point for \"" + label + "\": (" +
                (destination ? result.destinationX + ", " + result.destinationY : result.objectX + ", " + result.objectY) +
                ") -> (" + x + ", " + y + ")");
            if (destination) { result.destinationX = x; result.destinationY = y; }
            else { result.objectX = x; result.objectY = y; }
        }
        catch (System.Exception exception)
        {
            Debug.LogWarning("[SceneVision] Precise " + kind + " location returned invalid JSON (" + exception.Message + "); keeping the task point.");
        }
    }


    void HandleDecision(VisionCommandResult result, string userCommand, CapturedView capturedView)
    {
        objectLabel = pinnedSource != null ? (objectLabel == NotSelected ? FriendlyName(pinnedSource) : objectLabel)
            : string.IsNullOrEmpty(result.objectLabel) ? NotSelected : result.objectLabel;
        destinationLabel = pinnedDestination != null ? FriendlyName(pinnedDestination)
            : string.IsNullOrEmpty(result.destinationLabel) ? NotSelected : result.destinationLabel;
        result.objectLabel = objectLabel;
        result.destinationLabel = destinationLabel;
        PublishTaskStatus("Model decision: " + result.reason);
        if (!result.canExecute)
        {
            // A correction the model cannot work out is asked about only where the drone answers (not While Working).
            if (correctionStep && (!CorrectionAnswers || !WantsClarification(result)))
            {
                LogCommandCannotExecute(userCommand, result.reason);
                return;
            }
            // Show the candidates with the drone when any were found; otherwise ask in words.
            if (WantsClarification(result) && tour.Count > 0)
                BeginTour(result);
            else if (WantsClarification(result))
                BeginClarification(result);
            else
                LogCommandCannotExecute(userCommand, result.reason);
            return;
        }

        CapturedView sourceView = pinnedSource != null && hasPinnedSourceRegionView
            ? pinnedSourceRegionView : capturedView;
        if (!SourceSelectionInsideRegion(sourceView, pinnedSource, result.objectX, result.objectY) &&
            !TryPrepareRegionExecution(result, userCommand, sourceView))
        {
            LogCommandCannotExecute(userCommand, "The selected object point is outside the pointing selection region.");
            return;
        }

        if (debugOverlay != null)
        {
            debugOverlay.ShowModelPoints(new Vector2(result.objectX, result.objectY),
                new Vector2(result.destinationX, result.destinationY));
            if (pinnedSource != null && (float.IsNaN(result.objectX) || float.IsNaN(result.objectY)))
                debugOverlay.ShowMessage("Executing selected source: " + pinnedSource.name + "; destination: " + destinationLabel);
        }

        Debug.Log("Object normalized coordinate: " + result.objectX + ", " + result.objectY);
        Debug.Log("Destination normalized coordinate: " + result.destinationX + ", " + result.destinationY);
        if (robotMove == null)
        {
            Debug.LogError("The drone is no longer available. Task cancelled.");
            LogCommandCannotExecute(userCommand, "The drone is no longer available.");
            return;
        }

        // A target the user picked from the drone's candidates is used as it is; only the other one is raycast.
        RaycastHit objectHit = default;
        bool objectFound = pinnedSource != null ||
            RaycastFromVLM(result.objectX, result.objectY, "OBJECT", capturedView, null, out objectHit);
        // The whole toy, whichever of its parts the ray hit.
        Rigidbody sourceBody = pinnedSource != null ? pinnedSource.GetComponent<Rigidbody>()
            : objectFound ? WholeBody(objectHit.collider) : null;
        if (pinnedSource == null && (sourceBody == null || sourceBody.isKinematic) &&
            TryPrepareRegionExecution(result, userCommand, capturedView))
        {
            objectFound = true;
            sourceBody = pinnedSource.GetComponent<Rigidbody>();
        }
        if (pinnedSource == null && PointsWithRayOnly && RayToyUsable && !capturedView.HasSelectionRegion)
        {
            // The model's point is on no toy: the one the ray rested on. On another toy, far from it: the words named that
            // one (TrustRay took it where it was close).
            if (sourceBody == null || sourceBody.isKinematic)
            {
                PinRayToy(result);
                objectFound = true;
                sourceBody = pinnedSource.GetComponent<Rigidbody>();
            }
            else if (sourceBody.transform != rayToy)
                LogInteraction("ray_overruled", "ray on " + rayToy.name + ", model chose " + sourceBody.name + " for \"" + result.objectLabel + "\"");
        }
        // A destination the user picked from the candidates, or a box named by its number: no ray needed.
        Transform fixedDestination = pinnedDestination;
        Vector3 fixedPoint = pinnedDestinationPoint;
        Transform namedBox = pinnedDestination == null ? NumberedBox(result.destinationLabel) : null;
        if (namedBox != null && TryBoxFloor(namedBox, sourceBody != null ? sourceBody.transform : null, out RaycastHit namedFloor))
        {
            fixedDestination = namedBox;
            fixedPoint = namedFloor.point;
            Debug.Log("[SceneVision] Destination \"" + result.destinationLabel + "\" is " + namedBox.name +
                ": placing on its inside floor at " + fixedPoint + ", without the model's point.");
        }
        // Always inspect both points, even when the source cannot be picked up. The destination ray looks
        // past the toy being moved, which may stand in front of its box.
        RaycastHit destinationHit = default;
        bool destinationFound = fixedDestination != null ||
            RaycastFromVLM(result.destinationX, result.destinationY, "DESTINATION", capturedView,
                sourceBody != null && !sourceBody.isKinematic ? sourceBody.transform : null, out destinationHit);
        // A ray that hits a box's number sign, side or rim means that box: put the object on its inside floor.
        // A hit on the inside floor itself keeps the exact VLM point.
        if (fixedDestination == null && destinationFound && TryBoxOf(destinationHit.collider, out Transform hitBox) &&
            TryBoxFloor(hitBox, sourceBody != null ? sourceBody.transform : null, out RaycastHit boxFloor) &&
            !(destinationHit.normal.y >= 0.5f && destinationHit.point.y <= boxFloor.point.y + 0.05f))
        {
            Debug.Log("[SceneVision] Destination ray hit " + hitBox.name + "/" + destinationHit.collider.name +
                "; placing on the box's inside floor at " + boxFloor.point + ".");
            destinationHit = boxFloor;
            if (debugOverlay != null)
                debugOverlay.ShowRaycastResult(false, new Ray(boxFloor.point + Vector3.up * 0.5f, Vector3.down), true, boxFloor,
                    hitBox.name + " (inside)");
        }
        if (objectFound)
            objectHitName = pinnedSource != null ? pinnedSource.name : HitRootName(objectHit);
        if (destinationFound)
            destinationHitName = fixedDestination != null ? fixedDestination.name : HitRootName(destinationHit);
        PublishTaskStatus("Object and destination raycasts checked.");
        if (!objectFound)
        {
            LogCommandCannotExecute(userCommand, "The selected object could not be reached by a scene raycast.");
            return;
        }

        Debug.Log("VLM OBJECT resolved to " +
            (pinnedSource != null ? "the candidate the user chose" : "collider: " + objectHit.collider.transform.name) +
            (sourceBody != null
                ? "; whole toy: " + sourceBody.transform.name
                : "; no Rigidbody"));
        // A correction that keeps the toy the drone holds: held, it is kinematic for now.
        bool heldToy = correctionStep && pinnedSource != null && pinnedSource == taskSource;
        if (sourceBody == null || (sourceBody.isKinematic && !heldToy))
        {
            Debug.LogWarning("Hit object is not pickable: " + objectHitName);
            LogCommandCannotExecute(userCommand, "The selected object is not pickable (requires a non-kinematic Rigidbody).");
            return;
        }
        if (pinnedSource == null && rejectedTargets.Contains(sourceBody.transform))
        {
            if (correctionStep && !CorrectionAnswers)
            {
                LogCommandCannotExecute(userCommand, "The model chose the toy the user had said no to.");
                return;
            }
            Debug.Log("[SceneVision] The model picked " + sourceBody.name + ", which the user already turned down; asking again.");
            BeginClarification(new VisionCommandResult
            {
                needsClarification = true,
                question = "That is the one you said no to. Which one do you want? Please describe it."
            });
            return;
        }

        if (!destinationFound)
        {
            LogCommandCannotExecute(userCommand, "The selected destination could not be reached by a scene raycast.");
            return;
        }

        // Things can only be put down on a surface that faces up, not on a wall or the side of a box.
        if (fixedDestination == null && destinationHit.normal.y < 0.5f)
        {
            LogCommandCannotExecute(userCommand, "The destination point is on the side of " + WholeObject(destinationHit.collider).name +
                ", not on a surface to put things on. Please say the destination again.");
            return;
        }

        Transform source = sourceBody.transform;
        // Group compound furniture and boxes, but static destinations need no Rigidbody.
        Transform destination = fixedDestination != null ? fixedDestination : WholeObject(destinationHit.collider);
        Vector3 placePoint = fixedDestination != null ? fixedPoint : destinationHit.point;
        Debug.Log("VLM DESTINATION resolved to: " + destination.name);
        Debug.Log("Parsed command targets - object: " + source.name +
            "; destination: " + destination.name);
        // A correction changes the running task (or does it again after the task) instead of starting a new one.
        if (correctionStep)
        {
            commandExecutionStarted = true;
            ApplyCorrection(source, destination, placePoint, "model");
            return;
        }
        if (TryStartRobotTask(source, destination, placePoint, out string reason))
        {
            commandExecutionStarted = true;
            Debug.Log("Starting robot task...");
        }
        else
        {
            Debug.LogWarning("Robot task not started: " + reason);
            LogCommandCannotExecute(userCommand, reason);
        }
    }


    // Hands a resolved object and destination to the drone; spoken and gesture commands both end here. So does the
    // study's planned mistake, on a trial's first task: another toy or box than the one given (see BeginTrial).
    bool TryStartRobotTask(Transform source, Transform destination, Vector3 placePoint, out string reason)
    {
        if (source == destination || destination.IsChildOf(source))
        {
            reason = "Source and destination resolve to the same object. Choose a clear destination surface.";
            return false;
        }
        if (robotMove.IsBusy)
        {
            reason = "The robot is already handling another object.";
            return false;
        }
        if (TakePlannedError(source, destination, placePoint, out Transform wrongToy, out Transform wrongBox, out Vector3 wrongPoint,
            out string error))
        {
            string keptObject = objectLabel, keptObjectHit = objectHitName, keptPlace = destinationLabel, keptPlaceHit = destinationHitName;
            if (wrongToy != source)
            {
                objectLabel = FriendlyName(wrongToy);
                objectHitName = wrongToy.name;
            }
            if (wrongBox != destination)
            {
                destinationLabel = FriendlyName(wrongBox);
                destinationHitName = wrongBox.name;
            }
            // A refusal of the planned task is not the command's failure: the task as given is tried next.
            tryingPlannedError = true;
            bool started = StartTask(wrongToy, wrongBox, wrongPoint, out reason);
            tryingPlannedError = false;
            if (started)
            {
                LogInteraction("planned_error", error);
                return true;
            }
            Debug.LogWarning("[SceneVision] The planned error could not start (" + reason + "); doing the task as given.");
            objectLabel = keptObject;
            objectHitName = keptObjectHit;
            destinationLabel = keptPlace;
            destinationHitName = keptPlaceHit;
        }
        return StartTask(source, destination, placePoint, out reason);
    }

    // The trial's planned mistake, taken once: another toy and / or box, where it differs from the one given and can
    // be used. False when there is none.
    bool TakePlannedError(Transform source, Transform destination, Vector3 placePoint, out Transform toy, out Transform box,
        out Vector3 point, out string what)
    {
        toy = source;
        box = destination;
        point = placePoint;
        what = null;
        Transform wrongToy = plannedToy, wrongBox = plannedBox;
        plannedToy = plannedBox = null;
        Rigidbody body = wrongToy != null ? wrongToy.GetComponentInParent<Rigidbody>() : null;
        if (body != null && !body.isKinematic && body.transform != source && !IsHeld(body.transform) &&
            !destination.IsChildOf(body.transform))
        {
            toy = body.transform;
            what = "toy " + source.name + " -> " + toy.name;
        }
        if (wrongBox != null && wrongBox != destination && !wrongBox.IsChildOf(toy) && TryBoxFloor(wrongBox, toy, out RaycastHit floor))
        {
            box = wrongBox;
            point = floor.point;
            what = (what != null ? what + ", " : string.Empty) + "box " + destination.name + " -> " + box.name;
        }
        return what != null;
    }

    bool StartTask(Transform source, Transform destination, Vector3 placePoint, out string reason)
    {
        RegisterRobotEvents();
        activeObjectDescription = TargetDescription(objectLabel, objectHitName);
        activeDestinationDescription = TargetDescription(destinationLabel, destinationHitName);
        trackingAvatarTask = true;
        if (!robotMove.TryStartTask(source, destination, placePoint))
        {
            trackingAvatarTask = false;
            reason = string.IsNullOrWhiteSpace(robotMove.LastTaskError)
                ? "Drone rejected the task. Check its hierarchy and flight space."
                : robotMove.LastTaskError;
            return false;
        }
        // Kept so a stare at the drone can reopen this task's conversation. The display stays empty while it
        // works, so reading it is never mistaken for a stare.
        RememberTask(source, destination, placePoint);
        LogInteraction("task_started", activeObjectDescription + " -> " + activeDestinationDescription);
        DroneDialogUI display = Dialog();
        if (display != null)
            display.Clear();
        reason = null;
        return true;
    }

    private void LogCommandCannotExecute(string command, string reason, bool pendingCommand = true)
    {
        // An Avatar failure event may already have reported the exact failure.
        if (pendingCommand && commandFailureReported)
            return;
        // A correction that cannot be made is not a failed command: the task goes on as it was.
        if (pendingCommand && correctionStep)
        {
            commandFailureReported = true;
            Debug.LogWarning("[SceneVision] Correction not made: \"" + command + "\". " + reason);
            CorrectionFailed(reason, true);
            return;
        }
        if (pendingCommand)
        {
            commandFailureReported = true;
            if (debugOverlay != null)
                debugOverlay.ShowMessage("Cannot execute: " + reason);
            Flash("Sorry, I can't do that.", 3f);
            nextAskAt = Time.time + AskAfterFailure;
            LogInteraction("cannot_execute", reason);
            CommandFinished?.Invoke(false, reason);
        }
        Debug.LogError("Command could not be executed: \"" + command + "\". " + reason);
        PublishTaskStatus("Cannot execute: " + reason,
            pendingCommand ? TargetDescription(objectLabel, objectHitName) : NotSelected,
            pendingCommand ? TargetDescription(destinationLabel, destinationHitName) : NotSelected);
    }


    void PublishTaskStatus(string status, string sourceDescription = null, string targetDescription = null)
    {
        string feedback = "Task: " + ShortText(status, 96) +
            "\nObject: " + (sourceDescription ?? TargetDescription(objectLabel, objectHitName)) +
            "\nDestination: " + (targetDescription ?? TargetDescription(destinationLabel, destinationHitName));
        if (LastTaskStatus == feedback)
            return;
        LastTaskStatus = feedback;
        TaskStatusChanged?.Invoke(feedback);
    }


    // The whole toy behind a hit part: the outermost movable Rigidbody above the collider. A Rigidbody that
    // only groups other bodies and has no colliders of its own (e.g. the "Toys" folder) is never a toy.
    static Rigidbody WholeBody(Collider collider)
    {
        Rigidbody body = collider != null ? collider.attachedRigidbody : null;
        if (body == null || body.isKinematic)
            return body;
        for (Transform parent = body.transform.parent; parent != null; parent = parent.parent)
        {
            Rigidbody outer = parent.GetComponent<Rigidbody>();
            if (outer != null && !outer.isKinematic && OwnsCollider(outer))
                body = outer;
        }
        return body;
    }

    static bool OwnsCollider(Rigidbody body)
    {
        foreach (Collider shape in body.GetComponentsInChildren<Collider>())
            if (shape.attachedRigidbody == body)
                return true;
        return false;
    }

    // The whole object a hit belongs to: the toy, an object marked to select as a whole, a scene-root group of
    // parts such as a box (Grid_Unit_02 for its Bottom_Board), or the collider itself.
    static Transform WholeObject(Collider collider)
    {
        Rigidbody body = WholeBody(collider);
        if (body != null)
            return body.transform;
        SelectAsWhole whole = collider.GetComponentInParent<SelectAsWhole>();
        if (whole != null)
            return whole.transform;
        Transform parent = collider.transform.parent;
        return parent != null && parent.parent == null ? parent : collider.transform;
    }

    static string HitRootName(RaycastHit hit)
    {
        return WholeObject(hit.collider).name;
    }

    // The box a hit belongs to, if any: a static object (no movable Rigidbody) whose whole object is named as a box.
    bool TryBoxOf(Collider collider, out Transform box)
    {
        box = null;
        if (collider == null || WholeBody(collider) != null || string.IsNullOrEmpty(boxNamePrefix))
            return false;
        Transform whole = WholeObject(collider);
        if (!whole.name.StartsWith(boxNamePrefix, System.StringComparison.Ordinal))
            return false;
        box = whole;
        return true;
    }

    // "box 3", "box number three", "the third box": the scene's box with that number (Grid_Unit_03), or null. Such a
    // destination needs neither a point from the model nor a second, precise question: it is that box.
    private static readonly Regex NumberedBoxLabel = new Regex(
        @"^\s*(?:(?:into|in|inside|to|onto)\s+)?(?:the\s+)?(?:box(?:\s+number|\s+no\.?)?\s*#?\s*(?<n>\w+)|(?<n>\w+)\s+box)\s*[.!]?\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly string[] CardinalWords =
        { "zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten", "eleven", "twelve" };
    private static readonly string[] OrdinalWords =
        { "zeroth", "first", "second", "third", "fourth", "fifth", "sixth", "seventh", "eighth", "ninth", "tenth", "eleventh", "twelfth" };

    Transform NumberedBox(string label)
    {
        if (string.IsNullOrEmpty(boxNamePrefix) || string.IsNullOrWhiteSpace(label))
            return null;
        Match match = NumberedBoxLabel.Match(label);
        if (!match.Success)
            return null;
        string word = match.Groups["n"].Value.ToLowerInvariant();
        int number = int.TryParse(Regex.Replace(word, "(st|nd|rd|th)$", string.Empty), out int digits) ? digits
            : System.Array.IndexOf(CardinalWords, word) > 0 ? System.Array.IndexOf(CardinalWords, word)
            : System.Array.IndexOf(OrdinalWords, word);
        if (number <= 0)
            return null;
        foreach (GameObject root in gameObject.scene.GetRootGameObjects())
            if (root.name.StartsWith(boxNamePrefix, System.StringComparison.Ordinal) &&
                int.TryParse(root.name.Substring(boxNamePrefix.Length), out int boxNumber) && boxNumber == number &&
                root.GetComponent<Rigidbody>() == null)
                return root.transform;
        return null;
    }

    // The middle of a box's inside floor (or the top of whatever already lies there), seen from straight above.
    static bool TryBoxFloor(Transform box, Transform ignore, out RaycastHit floor)
    {
        floor = default;
        Collider[] boards = box.GetComponentsInChildren<Collider>();
        if (boards.Length == 0)
            return false;
        Bounds extent = boards[0].bounds;
        foreach (Collider board in boards)
            extent.Encapsulate(board.bounds);
        Vector3 above = new Vector3(extent.center.x, extent.max.y + 0.5f, extent.center.z);
        bool found = false;
        foreach (RaycastHit hit in Physics.RaycastAll(above, Vector3.down, extent.size.y + 1f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
        {
            if (hit.normal.y < 0.5f || (ignore != null && hit.collider.transform.IsChildOf(ignore)))
                continue;
            if (!found || hit.distance < floor.distance)
            {
                floor = hit;
                found = true;
            }
        }
        return found;
    }


    string TargetDescription(string label, string hitName)
    {
        return string.IsNullOrEmpty(hitName) ? label : label + " (" + ShortText(hitName, 16) + ")";
    }


    string ShortText(string value, int maxLength)
    {
        string text = (value ?? string.Empty).Replace('\r', ' ').Replace('\n', ' ').Trim();
        return text.Length <= maxLength ? text : text.Substring(0, maxLength - 3) + "...";
    }


    bool RaycastFromVLM(
        float x,
        float y,
        string label,
        CapturedView capturedView,
        Transform ignore,
        out RaycastHit hit
    )
    {
        float viewportX =
            x / CoordinateScale;

        float viewportY =
            1f - (y / CoordinateScale);


        Debug.Log(
            label + " Unity viewport: " +
            viewportX +
            ", " +
            viewportY
        );


        Ray ray =
            capturedView.ViewportPointToRay(viewportX, viewportY);


        Debug.DrawRay(
            ray.origin,
            ray.direction * RaycastDistance,
            label == "OBJECT" ? new Color(1f, 0.55f, 0.1f) : Color.cyan,
            5f
        );


        // Nearest hit, looking past the ignored object (the toy being moved may stand in front of its box)
        // and the drone itself, which may hover in front of what the user means.
        bool found = false;
        hit = default;
        foreach (RaycastHit candidate in Physics.RaycastAll(ray, RaycastDistance, VisionLayers, QueryTriggerInteraction.Ignore))
        {
            if ((ignore != null && candidate.collider.transform.IsChildOf(ignore)) || IsRobotPart(candidate.collider))
                continue;
            if (!found || candidate.distance < hit.distance)
            {
                hit = candidate;
                found = true;
            }
        }
        if (debugOverlay != null)
            debugOverlay.ShowRaycastResult(label == "OBJECT", ray, found, hit, found ? WholeObject(hit.collider).name : null);
        if (found)
        {
            Debug.Log(
                "===== " + label + " HIT =====\n" +
                "Object: " +
                WholeObject(hit.collider).name +
                " (part: " + hit.collider.transform.name + ")" +
                "\n" +
                "Hit Position: " +
                hit.point +
                "\n" +
                "Object Position: " +
                hit.transform.position
            );
            return true;
        }
        Debug.LogWarning(
            label + " raycast hit nothing within " + RaycastDistance + " metres. Drone task cancelled."
        );
        return false;
    }


    JObject CreateCoordinateSchema()
    {
        string[] fields = { "canExecute", "needsClarification", "question", "reason", "objectLabel", "destinationLabel",
            "objectX", "objectY", "destinationX", "destinationY" };
        JObject properties = new JObject
        {
            ["canExecute"] = new JObject { ["type"] = "boolean" },
            ["needsClarification"] = new JObject { ["type"] = "boolean" },
            ["question"] = new JObject { ["type"] = "string", ["maxLength"] = QuestionMaxLength },
            ["reason"] = new JObject { ["type"] = "string", ["minLength"] = 1, ["maxLength"] = ReasonMaxLength },
            ["objectLabel"] = new JObject { ["type"] = "string", ["maxLength"] = LabelMaxLength },
            ["destinationLabel"] = new JObject { ["type"] = "string", ["maxLength"] = LabelMaxLength }
        };
        foreach (string field in new[] { "objectX", "objectY", "destinationX", "destinationY" })
        {
            properties[field] = new JObject
            {
                ["type"] = "number",
                ["minimum"] = 0,
                ["maximum"] = (int)CoordinateScale
            };
        }
        return new JObject
        {
            ["type"] = "object",
            ["properties"] = properties,
            ["required"] = new JArray(fields),
            ["additionalProperties"] = false
        };
    }


    static string NormalizeModelJson(string text)
    {
        text = (text ?? string.Empty).Trim().TrimStart('\uFEFF').Trim();
        if (text.StartsWith("```", System.StringComparison.Ordinal))
        {
            int lineEnd = text.IndexOf('\n');
            if (lineEnd < 0 || !text.EndsWith("```", System.StringComparison.Ordinal))
                throw new System.FormatException("Model returned an incomplete JSON code block.");
            string header = text.Substring(0, lineEnd).Trim();
            if (header != "```" && !string.Equals(header, "```json", System.StringComparison.OrdinalIgnoreCase))
                throw new System.FormatException("Model returned an unsupported code block.");
            int bodyStart = lineEnd + 1;
            int bodyLength = text.Length - 3 - bodyStart;
            if (bodyLength < 0)
                throw new System.FormatException("Model returned an empty JSON code block.");
            text = text.Substring(bodyStart, bodyLength).Trim().TrimStart('\uFEFF').Trim();
        }
        if (text.Length == 0)
            throw new System.FormatException("Model response is empty.");
        return text;
    }

    static bool TryReadPlainClarification(string text, out VisionCommandResult result)
    {
        result = null;
        if (string.IsNullOrWhiteSpace(text)) return false;
        text = text.Trim();
        if ("{[\"`<".IndexOf(text[0]) >= 0) return false;
        bool asking = text.IndexOf('?') >= 0 || text.IndexOf('？') >= 0 ||
            Regex.IsMatch(text,
                @"\b(?:please|could you|can you)\s+(?:clarify|specify|confirm|describe|tell)|请.*(?:说明|确认|选择|描述)|你指的是",
                RegexOptions.IgnoreCase);
        if (!asking) return false;
        // Natural-language output can only ask for clarification. It can never
        // authorize movement or supply invented object/destination coordinates.
        result = new VisionCommandResult {
            canExecute = false, needsClarification = true,
            question = Regex.Replace(text, @"\s+", " ").Trim(),
            reason = "Model requested clarification in text.",
            objectLabel = string.Empty, destinationLabel = string.Empty
        };
        return true;
    }

    VisionCommandResult ParseVisionResult(string json)
    {
        json = NormalizeModelJson(json);
        if (json[0] != '{')
        {
            if (TryReadPlainClarification(json, out VisionCommandResult clarification)) return clarification;
            throw new System.FormatException("Model returned text instead of a decision JSON object.");
        }
        JObject values = JObject.Parse(json, new JsonLoadSettings
        {
            DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error
        });
        bool hasClarificationFields = values["needsClarification"] != null || values["question"] != null;
        if (values.Count != (hasClarificationFields ? 10 : 8))
            throw new System.FormatException("Expected ten decision/coordinate fields (or eight legacy fields).");
        JToken decision = values["canExecute"];
        if (decision == null || decision.Type != JTokenType.Boolean)
            throw new System.FormatException("Missing or non-boolean canExecute.");
        bool canExecute = decision.Value<bool>();
        bool needsClarification = false;
        string question = string.Empty;
        if (hasClarificationFields)
        {
            if (values["needsClarification"] == null || values["needsClarification"].Type != JTokenType.Boolean)
                throw new System.FormatException("Missing or non-boolean needsClarification.");
            needsClarification = values["needsClarification"].Value<bool>();
            if (canExecute && needsClarification)
                throw new System.FormatException("A task cannot execute while awaiting clarification.");
            question = ReadText(values, "question", QuestionMaxLength, needsClarification);
        }
        return new VisionCommandResult
        {
            canExecute = canExecute,
            needsClarification = needsClarification,
            question = question,
            reason = ReadText(values, "reason", ReasonMaxLength, true),
            objectLabel = ReadText(values, "objectLabel", LabelMaxLength, canExecute),
            destinationLabel = ReadText(values, "destinationLabel", LabelMaxLength, canExecute),
            objectX = ReadCoordinate(values, "objectX"),
            objectY = ReadCoordinate(values, "objectY"),
            destinationX = ReadCoordinate(values, "destinationX"),
            destinationY = ReadCoordinate(values, "destinationY")
        };
    }


    string ReadText(JObject values, string field, int maxLength, bool requiredText)
    {
        JToken value = values[field];
        if (value == null || value.Type != JTokenType.String)
            throw new System.FormatException("Missing or non-string field: " + field);
        string text = Regex.Replace(value.Value<string>(), @"\s+", " ").Trim();
        // Questions and reasons are conversation content. Preserve their full text
        // for later confirmations; only the on-screen display is shortened.
        if (field != "reason" && field != "question" && text.Length > maxLength)
            throw new System.FormatException(field + " exceeds " + maxLength + " characters.");
        if (requiredText && string.IsNullOrEmpty(text))
            throw new System.FormatException("Empty required text: " + field);
        return text;
    }


    float ReadCoordinate(JObject values, string field)
    {
        JToken value = values[field];
        if (value == null || (value.Type != JTokenType.Integer && value.Type != JTokenType.Float))
            throw new System.FormatException("Missing or non-numeric coordinate: " + field);
        float coordinate = value.Value<float>();
        if (float.IsNaN(coordinate) || float.IsInfinity(coordinate))
            throw new System.FormatException("Non-finite coordinate: " + field);
        if (coordinate < 0f || coordinate > CoordinateScale)
            throw new System.FormatException(field + " is outside [0," + CoordinateScale + "].");
        return coordinate;
    }
}
