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
    [Tooltip("Ask one location-only question on the same image to refine the destination. " +
        "A numbered box is located from its visible sign and image coordinates.")]
    [SerializeField] private bool refinePointsWithShortQuestions = true;
    public bool UsePointingSelectionRegion { get; set; } = true;
    // The no-feedback condition applies to the whole trial, including its first instruction.
    bool SilentExecution => Corrections == CorrectionMode.WhileWorking;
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
    // Keep the 4:3 view and align to Qwen3.5's 16-pixel patches / 2x2 merge grid.
    // 2304x1728 preserves small-target detail at 3,888 visual tokens before backend resizing.
    private const int CaptureWidth = 2304;
    private const int CaptureHeight = 1728;
    private const int RequestTimeoutSeconds = 120;
    private const float CoordinateScale = 1000f;
    private const float RaycastDistance = 20f;
    private const string NotSelected = "Not selected";
    private static readonly char[] TerminalPunctuation = { '.', '!', '?', ',', '。', '！', '？' };


    private const string ModelKeepAlive = "60m";


    private const string SingleTargetChoicePolicy =
        "For every command and follow-up reply, locate exactly ONE most plausible movable source in the CURRENT image " +
        "using the full active request, latest words and visible pointing area. When the action and destination are known, " +
        "several matching toys are not a reason to ask which one: choose the best visual match. " +
        "If equally plausible, choose the one closest to the center of the pointing circle when present, otherwise the clearest visible match. " +
        "Do not return candidate lists or require a separate candidate confirmation. Never reuse a previous target's coordinates. ";
    private const string SingleTargetAmbiguityPolicy =
        "If a plausible matching source and the requested destination can be grounded, return canExecute=true with their " +
        "current image points. A follow-up answer refines the same action and destination unless explicitly changed. " +
        "Ask for missing action or destination only when it cannot be recovered from the active conversation. " +
        "If no plausible requested target is visible, return canExecute=false rather than inventing a target or point. ";

    private const string ApproximateSourcePolicy =
        "Try to locate the requested source exactly. If it cannot be located, choose the closest visible movable toy " +
        "that fits the description. Prefer the same category; when none is visible, prefer a similar shape or function. " +
        "Use the requested color, position and pointing to rank plausible matches. A shared color alone does not make " +
        "a clearly different object a close substitute. Put a point on the visible surface of the toy you actually chose. " +
        "Even an approximate category match must satisfy the requested spatial relations and landmark constraints; " +
        "a similar shape on the wrong side is not a substitute. " +
        "Use only that toy's actual category and color in its source label, keeping landmark names out of the label. " +
        "Keep the requested destination and report no source only when no plausible visible match exists. ";

    private const string SpatialRelationPolicy =
        "Apply the SAME spatial rules to EVERY toy category, whether it is the target or a landmark, and to destinations. " +
        "First resolve what moves, which landmarks are referenced, and whose viewpoint each relation uses. " +
        "A landmark is not the source unless the user asks to move it. Match the target and all stated landmarks together, " +
        "including their colors and locations; when landmarks repeat, choose the pair or group that best fits the WHOLE request. " +
        "Start in the pointing circle when present; a better match elsewhere in the visible image is valid. " +
        "Use the following spatial calibration for THIS image: " +
        "(1) Without an explicit viewpoint, horizontal relations to a named or held object use the USER/CAMERA viewpoint. " +
        "LEFT/RIGHT mean the user's horizontal left/right at that landmark; they do not use the landmark's own facing. " +
        "IN FRONT OF means the near ground side of the landmark, toward the user; BEHIND means its far ground side, away " +
        "from the user. Front-left/front-right/back-left/back-right combine BOTH horizontal constraints. Allow lateral " +
        "offset unless the user says directly or aligned. Compare floor positions and perspective, not just image centres: " +
        "a taller toy can extend higher in the image without being farther away; occlusion alone does not prove behind. " +
        "(2) 'You/your' refers to the flying DRONE; 'me/my' refers to the USER. Use the supplied captured drone axes for " +
        "your front/back/left/right, and the camera's horizontal facing for my front/back/left/right. Explicit 'from your " +
        "view', 'from my view', or another stated viewpoint overrides the default, also for relations around a named toy. " +
        "Use each landmark's current position in THIS image. A held toy uses the ground point beneath its current position " +
        "for horizontal relations; lifting it does not silently change the default viewpoint to the drone. " +
        "(3) Use a toy's OWN front/back/left/right only when its own facing or body part is explicitly requested. Infer " +
        "that facing from visible features such as a face, beak, vehicle front or light-emitting end, without assuming " +
        "every shape has a discernible heading. Its own left/right are as if facing the same way as that toy, so a toy " +
        "facing the user has reversed left/right. Do not invent an orientation for a symmetric or obscured toy. " +
        "(4) ABOVE/BELOW and OVER/UNDER describe physical height, not image top/bottom or floor depth, unless the user " +
        "explicitly requests image/screen positions. Directly under an airborne landmark means its ground projection. " +
        "For an existing on/on-top-of relation, look for visible support/contact; for a requested placement, locate the " +
        "visible support surface without requiring the source to be there already. INSIDE/OUTSIDE a box or region uses " +
        "its visible boundary; an inside destination is the interior region. Occlusion by a wall does not establish containment. " +
        "(5) NEAR/NEXT TO/BESIDE/ADJACENT and FAR FROM compare spatial separation from the stated reference, not color " +
        "or pixel size. CLOSER/FARTHER and NEAREST/FARTHEST use the named reference, otherwise the user/camera. " +
        "LEFTMOST/RIGHTMOST/FRONTMOST/BACKMOST and MIDDLE rank only the toys matching the other requested constraints; " +
        "frontmost/backmost mean nearest/farthest in the chosen viewpoint. BETWEEN uses all named bounding landmarks " +
        "and their intervening space; AMONG/IN THE MIDDLE OF uses the described group, not the whole image centre. " +
        "Keep all combined spatial constraints after applying the latest correction. Verify the chosen visible target " +
        "against the requested side, depth, height and landmarks before returning its image point. If no plausible target " +
        "fits the spatial relation, report it unlocated instead of selecting the landmark or an unrelated toy. ";

    private const string SingleTargetLocationPrompt =
        "Locate ONE transfer task in the current image using the active conversation. Latest user corrections override " +
        "earlier descriptions; preserve the action and destination unless the user changed them. " +
        "If action and destination are known, select the most plausible matching movable source, even when several match. " +
        "Do not list candidates or ask which one solely because multiple sources match. Start looking in the visible pointing circle " +
        "when present and use a better match elsewhere if needed. Do not invent a missing action, destination, object or coordinate. " +
        SpatialRelationPolicy + ApproximateSourcePolicy +
        "Return only JSON with canExecute, needsClarification, question, reason, objectLabel, destinationLabel, " +
        "objectX, objectY, destinationX, destinationY. Coordinates use 0-1000 from top-left; labels are at most 48 characters. " +
        "For a grounded transfer use canExecute=true, needsClarification=false, an empty question and current target points. " +
        "If the task cannot be grounded, use canExecute=false, explain why, use empty labels for missing targets and zero " +
        "for unused coordinates. Never substitute a guessed scene object for a missing visual location.";

    private const string SilentExecutionPolicy =
        "This condition executes without questions or candidate demonstrations. When the transfer action and destination " +
        "are supplied, choose the most plausible actual movable source using the latest words, pointing region and image, " +
        "even if several sources are plausible. Return canExecute=true, needsClarification=false and an empty question. " +
        "Never ask which one or ask for confirmation. Do not invent a missing action or destination; if no transfer can " +
        "be grounded, return canExecute=false, needsClarification=false with a reason and an empty question. ";

    private const string SystemPrompt =
        "You are controlling a robot in a virtual room. " +
        "Read the user and assistant messages as ONE continuing transfer task. The first user message supplies " +
        "the action and destination; later user replies refine or correct it, not replace it unless they give a new full task. " +
        "{sourceChoicePolicy}" +
        "LATEST USER CORRECTIONS OVERRIDE earlier misheard object names and qualifiers. Do not keep superseded ASR words " +
        "as extra requirements. Preserve every part of the task the user did not change, especially its action and destination. " +
        "An earlier rejection does not permanently exclude an object. A later explicit choice or confirmation can select it again. " +
        "A short reply does not need an action verb. Interpret it using the active task and locate one best matching target " +
        "again in the current image. 'Yes, pink teddy bear' keeps the previously requested destination, e.g. box number 2. " +
        "Do not ask the user to reconfirm an unchanged, explicitly named destination once it is identifiable in the image. " +
        "Resolve the latest confirmation BEFORE deciding whether the instruction can execute. Never reject a continuing task " +
        "because a previous transcript contained words the user has since corrected. " +
        "The supplied command is speech-recognition text and may contain misspelled or misheard words. " +
        "First decide whether it is a clear request to pick up and move a physical object to a destination. " +
        "Use the command context AND visible image to infer the intended source and destination. " +
        "For example, 'beer' may mean 'bear' if only a bear is visible and that interpretation fits the task. " +
        "This is an example, not a rule: weigh the active request and current image to choose the most plausible matching object. " +
        "Speech correction must preserve the ACTIVE request's colors, object parts and spatial qualifiers, " +
        "after applying the latest user corrections. " +
        "Treat those qualifiers as required constraints for BOTH the source and destination; " +
        "do not drop or broaden them to make a nearby object or region fit the command. " +
        SpatialRelationPolicy +
        "Do not require a wake word; it has already been handled before this request. " +
        "Use the image itself; do not rely on Unity GameObject names. " +
        "Ignore HUD overlays or text as physical objects. The quadcopter drone hovering in the air carries out the task and is " +
        "not a toy: never choose it as the object or the destination. Toy robots on the floor are ordinary toys. Accept polite requests such as " +
        "'could you put the bear...' and 'please move...'. Discard fillers or irrelevant background words " +
        "if one clear transfer instruction remains. A dropped or misheard action word is acceptable " +
        "only when the moving intention and destination are clear and the source follows the target-selection policy above. Do not require exact noun spelling, " +
        "articles, or grammar when the words and current image support a plausible transfer. " +
        "{ambiguityPolicy}" +
        "For example: user 'Put the bear into box number 2', then 'the pink teddy bear on the floor' means " +
        "'Put the pink teddy bear on the floor into box number 2'; locate that bear again in the current image. " +
        "The original box remains the destination; 'on the floor' describes the source's current location. " +
        "Reject unrelated questions or conversation, greetings, noise and competing instructions with " +
        "canExecute=false, needsClarification=false and an empty question. " +
        "Do not invent an instruction, object, destination, or location to make the command executable. " +
        "When rejecting, set canExecute=false, give a brief reason, use empty labels for unknown targets, " +
        "and set all coordinates to 0 as unused placeholders. They will not be used for movement. " +
        "When a plausible transfer has visible points, set canExecute=true, needsClarification=false, question empty, give a brief reason and short visual descriptions " +
        "in objectLabel and destinationLabel. Keep objectLabel to the chosen toy's own category and color. " +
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
        [JsonIgnore] public bool objectPointAdjusted;
        [JsonIgnore] public float rawObjectX, rawObjectY;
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
    internal struct CapturedView
    {
        private Ray bottomLeft;
        private Ray bottomRight;
        private Ray topLeft;
        private Ray topRight;
        private bool hasDroneReference;
        private Vector3 dronePosition, droneForward, droneRight;
        private Vector3 userPosition, userForward, userRight;
        private Vector3 forward;
        private bool hasSelectionRegion;
        private Vector3 selectionFloorCenter;
        private float selectionFloorRadius;
        private int imageWidth, imageHeight;

        public bool HasSelectionRegion => hasSelectionRegion;
        public float SelectionRegionRadius => selectionFloorRadius;
        public int ImageWidth => imageWidth > 0 ? imageWidth : CaptureWidth;
        public int ImageHeight => imageHeight > 0 ? imageHeight : CaptureHeight;
        public Vector3 CapturedUserPosition => userPosition;
        public Vector3 CapturedUserPlanarForward => userForward;
        public Vector3 CapturedUserPlanarRight => userRight;
        public bool HasCapturedDrone => hasDroneReference;
        public Vector3 CapturedDronePosition => dronePosition;
        public Vector3 CapturedDronePlanarForward => droneForward;
        public Vector3 CapturedDronePlanarRight => droneRight;

        public CapturedView(Camera camera, bool regionActive, Vector3 regionCenter, float regionRadius,
            Transform drone = null)
        {
            imageWidth = camera.targetTexture != null ? camera.targetTexture.width : CaptureWidth;
            imageHeight = camera.targetTexture != null ? camera.targetTexture.height : CaptureHeight;
            hasDroneReference = drone != null;
            dronePosition = drone != null ? drone.position : Vector3.zero;
            droneForward = droneRight = Vector3.zero;
            if (drone != null)
                GetPlanarAxes(drone, out droneForward, out droneRight);
            userPosition = camera.transform.position;
            GetPlanarAxes(camera.transform, out userForward, out userRight);
            forward = camera.cameraToWorldMatrix.MultiplyVector(Vector3.back).normalized;
            bottomLeft = camera.ViewportPointToRay(new Vector3(0f, 0f, 0f), Camera.MonoOrStereoscopicEye.Mono);
            bottomRight = camera.ViewportPointToRay(new Vector3(1f, 0f, 0f), Camera.MonoOrStereoscopicEye.Mono);
            topLeft = camera.ViewportPointToRay(new Vector3(0f, 1f, 0f), Camera.MonoOrStereoscopicEye.Mono);
            topRight = camera.ViewportPointToRay(new Vector3(1f, 1f, 0f), Camera.MonoOrStereoscopicEye.Mono);
            hasSelectionRegion = regionActive;
            selectionFloorCenter = regionCenter;
            selectionFloorRadius = regionActive ? Mathf.Max(.015f, regionRadius) : 0f;
            if (!HasValidDepth(bottomLeft) || !HasValidDepth(bottomRight) ||
                !HasValidDepth(topLeft) || !HasValidDepth(topRight))
                throw new System.InvalidOperationException("Invalid camera capture rays. Check the camera projection.");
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
            registeredRobot.TaskMilestoneReached += OnTaskFeedbackMilestone;
            registeredRobot.CorrectionRequested += OnCorrectionRequested;
        }
    }


    void UnregisterRobotEvents()
    {
        if (registeredRobot != null)
        {
            registeredRobot.TaskStatusChanged -= OnRobotTaskStatusChanged;
            registeredRobot.TaskMilestoneReached -= OnTaskFeedbackMilestone;
            registeredRobot.CorrectionRequested -= OnCorrectionRequested;
        }
        registeredRobot = null;
    }


    void OnRobotTaskStatusChanged(string status)
    {
        LogInteraction("robot_state", status);
        if (!trackingAvatarTask || tryingPlannedError)
            return;
        if (status == "Task completed" && hasCompletedPlaceFeedback)
            activeDestinationDescription = completedPlaceDescription;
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
        ClearPredefinedTrial();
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
        ClearInputTrace();
        PublishTaskStatus("Idle", NotSelected, NotSelected);
    }


    // VoiceManager supplies spoken words through the same fresh-image route as typed input.
    public void FindObject(string userCommand, bool spoken)
    {
        // Speech and typed replies share the same fresh-capture path; no earlier utterance image is claimed.
        FindObject(userCommand);
    }

    public void FindObject(string userCommand)
    {
        Debug.Log(
            "SceneVision received command: " +
            userCommand
        );
        if (!isActiveAndEnabled)
        {
            RecordInputDisposition("rejected", "scene-vision-disabled");
            Debug.LogWarning("SceneVision is disabled. Command cancelled.");
            LogCommandCannotExecute(userCommand, "SceneVision is disabled.", false);
            return;
        }
        ResolveDrone();
        if (captureCamera == null || robotMove == null)
        {
            RecordInputDisposition("rejected", captureCamera == null ? "capture-camera-missing" : "robot-missing");
            Debug.LogError("Assign SceneVision captureCamera, and add a claw drone (Tools/Generate Claw Drone Robot).");
            LogCommandCannotExecute(userCommand, captureCamera == null
                ? "Capture camera is not assigned." : "No claw drone found in the scene.", false);
            return;
        }
        if (string.IsNullOrWhiteSpace(userCommand))
        {
            RecordInputDisposition("rejected", "empty-command");
            Debug.LogWarning("Empty command. Nothing to process.");
            LogCommandCannotExecute(userCommand, "The command is empty.", false);
            return;
        }
        userCommand = userCommand.Trim();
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
        // Explicit resume/cancel replies to a task paused after a stare remain control operations.
        if (!isProcessing && robotMove.IsAwaitingCorrection && HandleCorrectionReply(userCommand))
            return;
        if (isProcessing || robotMove.IsBusy)
        {
            RecordInputDisposition("busy", isProcessing ? "vision-request-running" : "robot-task-running");
            Debug.LogWarning("A vision request or drone task is already running. Please wait.");
            LogInteraction("busy", userCommand);
            return;
        }

        if (IsUnscopedConfirmation(userCommand, IsAwaitingClarification))
        {
            LogInteraction("confirmation_without_context", userCommand);
            PublishTaskStatus("No active transfer to confirm. Please say what to move and where.");
            Flash("Please tell me what to move and where.");
            return;
        }

        if (!IsAwaitingClarification || IsNewTransferCommand(userCommand))
            ClearCorrectionEvidence();

        // Current pointing may describe the request, but never fixes a language command to an earlier entity.
        Pointed pointed = TakePointedTargets(userCommand);
        if (HasSpokenBoxDestination(userCommand))
        {
            // A spoken box label still needs visual grounding; an incidental point or older pin cannot resolve it.
            pointed.box = null;
            pointed.boxPoint = Vector3.zero;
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
        NotePointed(pointed);
        StartVisionStep(userCommand, CaptureAndAsk(userCommand), "Command received. Checking the scene...");
        Say("Let me see...");
    }


    // A pointing reply supplies current input evidence, never a cached physical selection.
    void ReacquirePointedReply(string reply)
    {
        if (isProcessing) return;
        string command;
        if (IsAwaitingClarification && !string.IsNullOrEmpty(PendingOriginalCommand))
            command = AppendClarification(reply);
        else
        {
            ForgetConversation();
            PendingOriginalCommand = reply;
            conversation.Add(new VisionMessage { role = "user", content = reply });
            command = reply;
        }
        StartVisionStep(command, CaptureAndAsk(command), "Reply received. Checking a fresh view...");
    }

    void StartVisionStep(string command, IEnumerator step, string status)
    {
        DropCaptures();
        stepView = receivingSpokenView?.TakeCapture();
        stepPointingRegion = receivingSpokenView?.PointingRegion;
        FreezeVisionStepInput();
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
        string stepInput = visionStepInputId;
        try
        {
            yield return step;
        }
        finally
        {
            if (!commandExecutionStarted && !commandFailureReported && !IsAwaitingClarification)
                LogCommandCannotExecute(userCommand, "The robot task could not be started.");
            isProcessing = false;
            DropCaptures();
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
            FinishVisionStepInput(stepInput);
        }
    }


    IEnumerator CaptureAndAsk(string userCommand)
    {
        ViewCapture capture = null;
        yield return FinishInitialCapture(value => capture = value, userCommand);
        if (capture == null)
            yield break;
        UseCaptureForModel(capture);
        yield return SendToVLM(capture, userCommand);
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
            @"^(?:(?:please|could you|can you|would you)\s+)*(?:put|place|move|take|bring|get|pick up|set)\b|^(?:请)?(?:把|将|拿|放|移动)",
            RegexOptions.IgnoreCase);
    }

    static bool IsUnscopedConfirmation(string words, bool awaitingClarification)
    {
        string text = (words ?? string.Empty).Trim().TrimEnd(TerminalPunctuation).Trim();
        return !awaitingClarification && (YesReply.IsMatch(text) || NoReply.IsMatch(text) || ContinueReply.IsMatch(text));
    }

    bool HasSpokenBoxDestination(string command)
    {
        bool explicitDestination = TryExplicitCorrectionDestination(command, out string destinationWords);
        return (explicitDestination || !BoxNumberIsSourceLocation(command)) &&
            HasNumberedBoxDescription(explicitDestination ? destinationWords : command);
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
        GetPlanarAxes(camera.transform, out Vector3 camForward, out Vector3 camRight);
        GetPlanarAxes(drone, out Vector3 facing, out Vector3 droneRight);
        float distance = Vector3.Distance(camera.transform.position, centre);
        string horizontalOutside = at.x < 0f ? "left of the image" : at.x > 1f ? "right of the image" : string.Empty;
        string verticalOutside = at.y < 0f ? "below the image" : at.y > 1f ? "above the image" : string.Empty;
        string outside = at.z <= 0f ? "behind the camera" : horizontalOutside +
            (horizontalOutside.Length > 0 && verticalOutside.Length > 0 ? " and " : string.Empty) + verticalOutside;
        string where = inView
            ? "is at x=" + Mathf.RoundToInt(at.x * CoordinateScale) + ", y=" + Mathf.RoundToInt((1f - at.y) * CoordinateScale) +
              " in this image (0-1000 from its top-left corner)"
            : "is not in this image (it is " + outside + ")";
        // Every condition uses the pose in this image, including a frame taken before a listening turn finishes.
        string directions = "The application supplies these approximate horizontal directions from that reference in this image: FRONT extends " +
            DescribeGroundHeading(facing, camForward, camRight) + "; BACK extends " +
            DescribeGroundHeading(-facing, camForward, camRight) + "; the drone's LEFT extends " +
            DescribeGroundHeading(-droneRight, camForward, camRight) + "; its RIGHT extends " +
            DescribeGroundHeading(droneRight, camForward, camRight) + ". ";
        string groundLocation = gestures != null ? "That ground reference is " + DescribeImagePoint(camera,
            new Vector3(drone.position.x, gestures.selectionFloorHeight, drone.position.z)) + ". " : string.Empty;
        return "[Spatial reference for THIS captured image: the flying drone the user talks to " + where + ", " +
            distance.ToString("0.0") + " m from the user. \"You\" and \"your\" refer to the DRONE; \"me\" and \"my\" " +
            "refer to the USER viewing the scene through this camera. For toys on the floor, use the ground point " +
            "directly below the drone as the reference origin. \"In front of you\" means the ground side along the drone's " +
            "horizontal facing direction; \"behind you\" means the opposite ground side. \"Under you\" means that ground " +
            "reference itself. " + groundLocation + directions + "Use these directions to resolve the requested side " +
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
            "For unqualified horizontal relations to this toy, use the same USER/CAMERA viewpoint as for any other " +
            "named landmark. Use drone directions only when the user explicitly requests that viewpoint. " +
            "If the user explicitly means the toy's own facing, use its visible face/orientation instead; " +
            "the toy's model axes are not supplied as evidence of its facing. Positions use 0-1000 image coordinates.]";
    }

    static string DescribeImagePoint(Camera camera, Vector3 world)
    {
        Vector3 at = camera.WorldToViewportPoint(world, Camera.MonoOrStereoscopicEye.Mono);
        if (at.z <= 0f || at.x < 0f || at.x > 1f || at.y < 0f || at.y > 1f)
            return "outside the image";
        return "x=" + Mathf.RoundToInt(at.x * CoordinateScale) + ", y=" + Mathf.RoundToInt((1f - at.y) * CoordinateScale);
    }

    // One orthonormal horizontal frame for capture metadata and prompt wording, including a nearly vertical gaze.
    static void GetPlanarAxes(Transform pose, out Vector3 planarForward, out Vector3 planarRight)
    {
        planarForward = Vector3.ProjectOnPlane(pose.forward, Vector3.up);
        if (planarForward.sqrMagnitude < .0001f)
            planarForward = Vector3.Cross(Vector3.ProjectOnPlane(pose.right, Vector3.up), Vector3.up);
        planarForward.Normalize();
        planarRight = Vector3.Cross(Vector3.up, planarForward).normalized;
    }

    // Wording only: include both components for an oblique heading, without filtering any candidate.
    static string DescribeGroundHeading(Vector3 direction, Vector3 cameraForward, Vector3 cameraRight)
    {
        float depth = Vector3.Dot(direction, cameraForward), side = Vector3.Dot(direction, cameraRight);
        string depthWords = depth < -.25f ? "toward the user/camera" : depth > .25f ? "away from the user/camera" : string.Empty;
        string sideWords = side < -.25f ? "toward the user's horizontal LEFT" : side > .25f ? "toward the user's horizontal RIGHT" : string.Empty;
        if (depthWords.Length == 0) return sideWords.Length > 0 ? sideWords :
            "in that drone-relative direction (its image direction is not reliably resolved from this camera view)";
        return depthWords + (sideWords.Length > 0 ? " and " + sideWords : string.Empty);
    }

    void BeginClarification(VisionCommandResult result)
    {
        if (SilentExecution)
        {
            IsAwaitingClarification = false;
            ClarificationQuestion = string.Empty;
            LogCommandCannotExecute(currentCommand, string.IsNullOrWhiteSpace(result.reason)
                ? "No executable target was resolved in the no-feedback condition." : result.reason);
            return;
        }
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
        if (SilentExecution)
        {
            LogCommandCannotExecute(currentCommand, "The model's answer could not be read: " + reason);
            return;
        }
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
        if (PredefinedTrialActive && robotMove != null && robotMove.IsBusy)
        {
            trackingAvatarTask = false;
            robotMove.CancelTask("Stopped: the predefined interaction was disabled.");
        }
        ClearPredefinedTrial();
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
        LogInteraction("source_selection_policy", SilentExecution
            ? "fresh-image single best match; no feedback" : "fresh-image single best match");
        return SystemPrompt.Replace("{sourceChoicePolicy}", SingleTargetChoicePolicy)
            .Replace("{ambiguityPolicy}", SilentExecution ? SilentExecutionPolicy : SingleTargetAmbiguityPolicy);
    }

    // Publish valid returned pixels even when the response will not execute or a retry is needed.
    void ShowReturnedModelPoints(VisionCommandResult result, ViewCapture capture)
    {
        bool hasObject = (!string.IsNullOrWhiteSpace(result.objectLabel) || result.objectX != 0f || result.objectY != 0f) &&
            result.objectX >= 0f && result.objectX <= CoordinateScale && result.objectY >= 0f && result.objectY <= CoordinateScale;
        bool hasDestination = (!string.IsNullOrWhiteSpace(result.destinationLabel) || result.destinationX != 0f || result.destinationY != 0f) &&
            result.destinationX >= 0f && result.destinationX <= CoordinateScale && result.destinationY >= 0f && result.destinationY <= CoordinateScale;
        if (debugOverlay != null && debugOverlay.IsShowingCapture(capture.imageId))
            debugOverlay.ShowModelPoints(hasObject ? new Vector2(result.objectX, result.objectY) : new Vector2(float.NaN, float.NaN),
                hasDestination ? new Vector2(result.destinationX, result.destinationY) : new Vector2(float.NaN, float.NaN));
        Rigidbody source = null;
        if (hasObject && RaycastFromVLM(result.objectX, result.objectY, "OBJECT", capture.view, null, out RaycastHit sourceHit, capture.imageId))
            source = WholeBody(sourceHit.collider);
        if (hasDestination)
            RaycastFromVLM(result.destinationX, result.destinationY, "DESTINATION", capture.view,
                source != null && !source.isKinematic ? source.transform : null, out _, capture.imageId);
    }

    bool SourcePointHitsPickableToy(CapturedView view, float x, float y)
    {
        if (!(x >= 0f && x <= CoordinateScale && y >= 0f && y <= CoordinateScale))
            return false;
        Ray ray = view.ViewportPointToRay(x / CoordinateScale, 1f - y / CoordinateScale);
        return TryToyAlong(ray, out _);
    }

    IEnumerator SendToVLM(ViewCapture capture, string userCommand)
    {
        string base64Image = capture.base64;
        CapturedView capturedView = capture.view;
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
        lastModelName = finalReply != null && !string.IsNullOrWhiteSpace(finalReply.model) ? finalReply.model : ModelDisplayName;
        RecordModelDecision(result, "parsed");
        ShowReturnedModelPoints(result, capture);
        AdjustNearSourcePoint(result, capturedView, capture.imageId);
        bool locatingKnownTransfer = false;
        bool numberedDestination = HasSpokenBoxDestination(PendingOriginalCommand);
        bool sourceLocated = result.canExecute;
        bool destinationRelocalized = false;
        if (!result.canExecute)
        {
            bool hasDestination = HasDestinationPoint(result);
            bool missingBoxOnRelease = capture.takenOnTalkRelease && numberedDestination &&
                (!hasDestination || !DestinationPointHitsBox(capturedView, result));
            bool severalMatches = Regex.IsMatch(result.reason + " " + result.question,
                @"\b(?:multiple|several|many)\b.+\b(?:visible|match(?:es|ing)?|toys|objects|bottles)\b", RegexOptions.IgnoreCase);
            bool sourceUnavailable = Regex.IsMatch(result.reason ?? string.Empty,
                @"\bno\b.*\bvisible\b|\bnot (?:visible|found)\b|\b(?:cannot|can't) (?:see|find|locate|identify)\b",
                RegexOptions.IgnoreCase);
            bool sourceOnFloor = PointHitsSceneFloor(capturedView, result.objectX, result.objectY);
            if (IsNewTransferCommand(PendingOriginalCommand) && (numberedDestination || hasDestination) &&
                (WantsClarification(result) || severalMatches || sourceUnavailable || missingBoxOnRelease || sourceOnFloor || result.objectPointAdjusted))
            {
                locatingKnownTransfer = true;
                if ((result.objectPointAdjusted || (!string.IsNullOrWhiteSpace(result.objectLabel) && (result.objectX > 0f || result.objectY > 0f))) &&
                    SourcePointHitsPickableToy(capturedView, result.objectX, result.objectY))
                {
                    result.canExecute = true;
                    result.needsClarification = false;
                    result.question = string.Empty;
                    result.reason = result.objectPointAdjusted ? "Kept the pickable source from a local pixel ray retry."
                        : "Kept the pickable source from the first response.";
                }
                else
                    yield return LocateTransferPoint(base64Image, capturedView, result, true, captureId: capture.imageId);
                sourceLocated = result.canExecute;
                if (sourceLocated && (!hasDestination || (numberedDestination && !DestinationPointHitsBox(capturedView, result))))
                {
                    destinationRelocalized = true;
                    yield return LocateTransferPoint(base64Image, capturedView, result, false, numberedDestination, capture.imageId);
                }
            }
            else if (WantsClarification(result))
            {
                yield return LocateSingleTarget(base64Image, capturedView, result, capture.imageId);
                sourceLocated = result.canExecute;
            }
        }

        // A physically usable hit is the selection even if the model described a different toy.
        if (result.canExecute && !SourcePointHitsPickableToy(capturedView, result.objectX, result.objectY))
        {
            locatingKnownTransfer = true;
            yield return LocateTransferPoint(base64Image, capturedView, result, true, captureId: capture.imageId);
            sourceLocated = result.canExecute;
        }

        if (refinePointsWithShortQuestions && result.canExecute && !locatingKnownTransfer)
        {
            PublishTaskStatus("Locating the destination precisely...");
            if (debugOverlay != null)
                debugOverlay.ShowMessage("Locating the destination precisely...");
            yield return RefineDestinationPoint(base64Image, result);
        }

        // A scene floor is not the requested destination. Re-ground it on the same image
        // before any final execution check, including typed/fresh captures without a release frame.
        bool requiresBox = numberedDestination || Regex.IsMatch(result.destinationLabel ?? string.Empty,
            @"\bbox(?:es)?\b|盒|箱", RegexOptions.IgnoreCase);
        if (sourceLocated && result.canExecute && !destinationRelocalized && DestinationPointHitsSceneFloor(capturedView, result))
        {
            locatingKnownTransfer = true;
            destinationRelocalized = true;
            LogInteraction("destination_point_retry", "The previous destination point reached the scene floor.");
            if (debugOverlay != null)
                debugOverlay.ShowMessage("Destination hit the room floor. Re-locating a new image point...");
            TryToyAlong(capturedView.ViewportPointToRay(result.objectX / CoordinateScale, 1f - result.objectY / CoordinateScale),
                out Transform ignoreSource);
            yield return LocateTransferPoint(base64Image, capturedView, result, false, requiresBox, capture.imageId, ignoreSource);
        }

        CapturedView? supplementaryDestinationView = null;
        if (sourceLocated && capture.takenOnTalkRelease && numberedDestination &&
            (!result.canExecute || !DestinationPointHitsBox(capturedView, result)))
        {
            locatingKnownTransfer = true;
            yield return LocateDestinationInCurrentView(result, view => supplementaryDestinationView = view);
        }

        lastModelLatencyMs = (Time.realtimeSinceStartup - modelStartedAt) * 1000f;
        lastModelObjectLabel = result.objectLabel ?? string.Empty;
        lastModelDestinationLabel = result.destinationLabel ?? string.Empty;
        lastModelObjectX = result.objectPointAdjusted ? result.rawObjectX : result.objectX;
        lastModelObjectY = result.objectPointAdjusted ? result.rawObjectY : result.objectY;
        lastModelDestinationX = result.destinationX;
        lastModelDestinationY = result.destinationY;
        RecordModelDecision(result, "resolved", supplementaryDestinationView.HasValue);
        if (locatingKnownTransfer && !result.canExecute)
        {
            LogCommandCannotExecute(userCommand, result.reason);
            yield break;
        }
        HandleDecision(result, userCommand, capturedView, supplementaryDestinationView);
    }

    IEnumerator LocateDestinationInCurrentView(VisionCommandResult result, System.Action<CapturedView> resolved)
    {
        result.canExecute = result.needsClarification = false;
        result.question = string.Empty;
        ViewCapture current = stepView = TakeCapture(out string captureFailure);
        if (current == null)
        {
            result.reason = captureFailure;
            yield break;
        }
        LogInteraction("view", "current image captured for destination localization");
        bool ready = false;
        yield return FinishCapture(current, ok => ready = ok, reportFailure: false, showPreview: false);
        stepView = null;
        if (!ready)
        {
            result.reason = "Destination capture failed: " + current.error;
            yield break;
        }
        UseCaptureForModel(current, recordSourceRegion: false);
        yield return LocateTransferPoint(current.base64, current.view, result, false, requireBox: true, captureId: current.imageId);
        if (result.canExecute)
            resolved(current.view);
    }


    IEnumerator LocateSingleTarget(string base64Image, CapturedView view, VisionCommandResult result, int captureId = 0)
    {
        PublishTaskStatus("Locating one target in the current image...");
        var reply = new ModelReply();
        string policy = SingleTargetLocationPrompt + (SilentExecution
            ? " This condition gives no feedback: do not ask a question; use needsClarification=false on failure." : string.Empty);
        yield return AskModel(BuildMessages(policy, base64Image), CreateCoordinateSchema(), reply);
        if (reply.failure != null || string.IsNullOrWhiteSpace(reply.text))
        {
            LogInteraction("single_target_localization_failed", reply.failure ?? "The model returned no usable target.");
            yield break;
        }
        try
        {
            VisionCommandResult located = ParseVisionResult(reply.text);
            if (!string.IsNullOrWhiteSpace(reply.model)) lastModelName = reply.model;
            RecordModelDecision(located, "single-target-parsed");
            AdjustNearSourcePoint(located, view, captureId);
            if (!located.canExecute || !SourcePointHitsPickableToy(view, located.objectX, located.objectY))
            {
                LogInteraction("single_target_localization_failed", located.reason);
                yield break;
            }
            result.canExecute = true;
            result.needsClarification = false;
            result.question = string.Empty;
            result.reason = located.reason;
            result.objectLabel = located.objectLabel;
            result.destinationLabel = located.destinationLabel;
            result.objectX = located.objectX; result.objectY = located.objectY;
            result.objectPointAdjusted = located.objectPointAdjusted;
            result.rawObjectX = located.rawObjectX; result.rawObjectY = located.rawObjectY;
            result.destinationX = located.destinationX; result.destinationY = located.destinationY;
            LogInteraction("single_target_localized", "The model supplied current image points for one transfer.");
        }
        catch (System.Exception exception)
        {
            LogInteraction("single_target_localization_failed", exception.Message);
        }
    }

    static bool HasDestinationPoint(VisionCommandResult result) => !string.IsNullOrWhiteSpace(result.destinationLabel) &&
        (result.destinationX > 0f || result.destinationY > 0f);

    bool DestinationPointHitsBox(CapturedView view, VisionCommandResult result, Transform ignore = null)
    {
        Ray ray = view.ViewportPointToRay(result.destinationX / CoordinateScale, 1f - result.destinationY / CoordinateScale);
        return NearestVisionHit(ray, out RaycastHit hit, ignore) && TryBoxOf(hit.collider, out _);
    }

    bool DestinationPointHitsSceneFloor(CapturedView view, VisionCommandResult result) =>
        PointHitsSceneFloor(view, result.destinationX, result.destinationY);

    bool PointHitsSceneFloor(CapturedView view, float x, float y)
    {
        if (!(x >= 0f && x <= CoordinateScale && y >= 0f && y <= CoordinateScale)) return false;
        Ray ray = view.ViewportPointToRay(x / CoordinateScale, 1f - y / CoordinateScale);
        return NearestVisionHit(ray, out RaycastHit hit) && IsSceneFloor(hit.collider);
    }

    IEnumerator LocateTransferPoint(string base64Image, CapturedView view, VisionCommandResult result, bool source,
        bool requireBox = false, int captureId = 0, Transform ignore = null)
    {
        string target = source ? "source toy" : "destination";
        PublishTaskStatus("Locating one " + target + " in the current image...");
        string prompt = source
            ? "Locate only the movable toy the user wants the drone to pick up. Use the latest description together with " +
              "any unchanged source requirements from the conversation. A referenced toy is a landmark unless the user wants it moved. " +
              "When several toys fit, pick ONE most plausible visible match, using the circle center to break ties when present, " +
              "or choosing the clearest visible match otherwise. An exact pointing ray or a unique match is unnecessary. " +
              "If the conversation gives no source description or pointing reference, do not invent a source. " +
              (view.HasSelectionRegion ? "Use the green floor circle as a starting area and choose a matching toy elsewhere in the image when it fits better. " : string.Empty) +
              "Return a point on an exposed surface of that toy and a short label with its category and visible colour. " +
              "The earlier source point did not provide a usable pickup. A floor or background hit is not a toy. " +
              "Give a different visible toy-surface point for another raycast. "
            : "Locate only the requested transfer destination. The latest user change overrides older destination descriptions. " +
              "When the requested destination is a numbered box, return a point at the center of its visible number sign. " +
              "The previous destination point may have reached the floor or background. Give a new point on the requested " +
              "destination itself, never on the room floor or ground plane. " +
              "Give a short label for the location you found. ";
        prompt += SpatialRelationPolicy + (source ? ApproximateSourcePolicy : string.Empty) +
            "Return JSON with found=true and " + PointWording +
            " for one visible match, or found=false and unused zero coordinates only if no plausible match is visible. " +
            "This is a localization request. The response contains coordinates and a label, not a question for the user.";
        JObject schema = PointSchema();
        ((JObject)schema["properties"])["label"] = new JObject { ["type"] = "string", ["maxLength"] = LabelMaxLength };
        ((JArray)schema["required"]).Add("label");
        var reply = new ModelReply();
        yield return AskModel(BuildMessages(prompt, base64Image), schema, reply);
        if (!string.IsNullOrWhiteSpace(reply.model)) lastModelName = reply.model;
        result.canExecute = result.needsClarification = false;
        result.question = string.Empty;
        result.reason = string.Empty;
        if (TryApplyTransferPoint(reply.text, view, result, source, captureId, ignore) && (!requireBox || DestinationPointHitsBox(view, result, ignore)))
        {
            result.canExecute = true;
            result.reason = "Located one visible " + target + ".";
            LogInteraction("single_target_localized", target + ": " + (source ? result.objectLabel : result.destinationLabel));
            yield break;
        }
        result.reason = reply.failure ?? (string.IsNullOrWhiteSpace(result.reason)
            ? "No usable image point for the requested " + target + "." : result.reason);
        LogInteraction("single_target_localization_failed", result.reason);
    }

    bool TryApplyTransferPoint(string text, CapturedView view, VisionCommandResult result, bool source,
        int captureId = 0, Transform ignore = null)
    {
        if (string.IsNullOrWhiteSpace(text))
            return false;
        try
        {
            JObject answer = JObject.Parse(NormalizeModelJson(text));
            string label = TraceText(answer, "label").Trim();
            bool hasPoint = TryReadPoint(answer, out float x, out float y);
            float rawX = x, rawY = y;
            bool sourceHit = false, destinationHit = false, floorHit = false;
            if (hasPoint)
            {
                if (debugOverlay != null && (captureId == 0 || debugOverlay.IsShowingCapture(captureId)))
                    debugOverlay.ShowModelPoint(source, new Vector2(x, y));
                bool hit = RaycastFromVLM(x, y, source ? "OBJECT" : "DESTINATION", view, source ? null : ignore, out RaycastHit pointHit, captureId);
                floorHit = hit && IsSceneFloor(pointHit.collider);
                if (source && answer.Value<bool?>("found") == true && (!hit || floorHit) &&
                    TrySourcePixelRetry(view, new Vector2(x, y), false, captureId, out Vector2 retried, out RaycastHit retryHit))
                {
                    x = retried.x; y = retried.y; pointHit = retryHit; hit = true; floorHit = false;
                }
                Rigidbody body = hit && source ? WholeBody(pointHit.collider) : null;
                sourceHit = body != null && !body.isKinematic;
                destinationHit = hit && !floorHit;
            }
            if (answer["found"]?.Type != JTokenType.Boolean || !answer.Value<bool>("found") ||
                label.Length == 0 || label.Length > LabelMaxLength || !hasPoint)
                return false;
            if (source)
            {
                if (!sourceHit)
                {
                    if (floorHit) result.reason = "The source point reached the room floor, not a pickable toy.";
                    return false;
                }
                result.objectX = x;
                result.objectY = y;
                result.objectLabel = label;
                result.objectPointAdjusted = x != rawX || y != rawY;
                result.rawObjectX = rawX; result.rawObjectY = rawY;
            }
            else
            {
                if (!destinationHit)
                {
                    result.reason = floorHit ? "The destination point reached the room floor, not the requested destination."
                        : "The destination point did not reach a scene surface.";
                    return false;
                }
                result.destinationX = x;
                result.destinationY = y;
                result.destinationLabel = label;
            }
            return true;
        }
        catch (System.Exception exception)
        {
            Debug.LogWarning("[SceneVision] Invalid single-target point response: " + exception.Message);
            return false;
        }
    }


    // Refine the placement point using the same image, keeping the original point on failure.
    IEnumerator RefineDestinationPoint(string base64Image, VisionCommandResult result)
    {
        string label = result.destinationLabel;
        if (string.IsNullOrWhiteSpace(label))
            yield break;
        var dialogue = new StringBuilder();
        foreach (VisionMessage turn in conversation)
            dialogue.Append(turn.role).Append(": ").AppendLine(turn.content);
        string question = "Refine only the transfer DESTINATION in this same image, keeping the source unchanged. " +
            "The previous destination label is \"" + label.Trim() + "\". Use the active dialogue below to recover its full " +
            "description; a shortened label does not replace the user's color, part or spatial constraints. " +
            "Latest explicit corrections override earlier details; preserve every unchanged destination requirement. " +
            "Active dialogue:\n" + dialogue + "\n" + SpatialRelationPolicy +
            (droneNote.Length > 0 ? droneNote + " " : string.Empty) +
            (pointingNote.Length > 0 ? pointingNote + " " : string.Empty) +
            "If it is a numbered box without a requested subregion, return the centre of its visible white number sign. " +
            "Otherwise return a visible point INSIDE the exact requested destination part or region, satisfying all " +
            "color and spatial qualifiers. A rim, border or side is not the whole object's centre. Avoid occluding toys. " +
            "Return JSON with found=true and one point as " + PointWording +
            ". If that destination or region is not visible, return found=false.";
        JObject answer = null;
        yield return AskAboutImage(question, base64Image, PointSchema(), reply => answer = reply);
        if (answer == null)
        {
            Debug.LogWarning("[SceneVision] Precise DESTINATION location failed; keeping the task point.");
            yield break;
        }
        try
        {
            if (answer.Value<bool?>("found") != true || !TryReadPoint(answer, out float x, out float y))
            {
                Debug.Log("[SceneVision] Precise DESTINATION location did not find \"" + label + "\"; keeping the task point.");
                yield break;
            }
            Debug.Log("[SceneVision] Precise DESTINATION point for \"" + label + "\": (" + result.destinationX + ", " +
                result.destinationY + ") -> (" + x + ", " + y + ")");
            result.destinationX = x;
            result.destinationY = y;
        }
        catch (System.Exception exception)
        {
            Debug.LogWarning("[SceneVision] Precise DESTINATION location returned invalid JSON (" + exception.Message + "); keeping the task point.");
        }
    }


    void HandleDecision(VisionCommandResult result, string userCommand, CapturedView capturedView,
        CapturedView? supplementaryDestinationView)
    {
        if (SilentExecution && !result.canExecute)
        {
            LogCommandCannotExecute(userCommand, string.IsNullOrWhiteSpace(result.reason)
                ? "No executable target was resolved in the no-feedback condition." : result.reason);
            return;
        }
        objectLabel = string.IsNullOrEmpty(result.objectLabel) ? NotSelected : result.objectLabel;
        destinationLabel = string.IsNullOrEmpty(result.destinationLabel) ? NotSelected : result.destinationLabel;
        PublishTaskStatus("Model decision: " + result.reason);
        if (!result.canExecute)
        {
            if (correctionStep && (!CorrectionAnswers || !WantsClarification(result)))
                LogCommandCannotExecute(userCommand, result.reason);
            else if (WantsClarification(result))
                BeginClarification(result);
            else
                LogCommandCannotExecute(userCommand, result.reason);
            return;
        }
        if (debugOverlay != null)
        {
            var objectPoint = new Vector2(result.objectX, result.objectY);
            if (supplementaryDestinationView.HasValue)
                debugOverlay.ShowCorrectionPoint(true, objectPoint);
            else
                debugOverlay.ShowModelPoints(objectPoint, new Vector2(result.destinationX, result.destinationY));
            if (result.objectPointAdjusted)
                debugOverlay.ShowRetriedSourcePoint(new Vector2(result.rawObjectX, result.rawObjectY), objectPoint);
        }
        if (robotMove == null)
        {
            LogCommandCannotExecute(userCommand, "The drone is no longer available.");
            return;
        }
        bool objectFound = RaycastFromVLM(result.objectX, result.objectY, "OBJECT", capturedView, null, out RaycastHit objectHit);
        Rigidbody sourceBody = objectFound ? WholeBody(objectHit.collider) : null;
        bool destinationFound = RaycastFromVLM(result.destinationX, result.destinationY, "DESTINATION", supplementaryDestinationView ?? capturedView,
            sourceBody != null && !sourceBody.isKinematic ? sourceBody.transform : null, out RaycastHit destinationHit);
        // A visually hit sign, side or rim belongs to that tray; never resolve a box from its spoken label.
        if (destinationFound && TryBoxOf(destinationHit.collider, out Transform hitBox) &&
            TryBoxFloor(hitBox, sourceBody != null ? sourceBody.transform : null, out RaycastHit boxFloor) &&
            !(destinationHit.normal.y >= 0.5f && destinationHit.point.y <= boxFloor.point.y + 0.05f))
        {
            destinationHit = boxFloor;
            if (debugOverlay != null)
                debugOverlay.ShowRaycastResult(false, new Ray(boxFloor.point + Vector3.up * 0.5f, Vector3.down), true,
                    boxFloor, hitBox.name + " (inside)");
        }
        if (objectFound) objectHitName = HitRootName(objectHit);
        if (destinationFound) destinationHitName = HitRootName(destinationHit);
        PublishTaskStatus("Object and destination raycasts checked.");
        if (!objectFound)
        {
            LogCommandCannotExecute(userCommand, "The selected object could not be reached by a scene raycast.");
            return;
        }
        bool heldToy = correctionStep && sourceBody != null && sourceBody.transform == taskSource && IsHeld(taskSource);
        if (sourceBody == null || (sourceBody.isKinematic && !heldToy))
        {
            LogCommandCannotExecute(userCommand, "The selected object is not pickable (requires a non-kinematic Rigidbody). Hit: " + objectHitName + ".");
            return;
        }
        if (!destinationFound)
        {
            LogCommandCannotExecute(userCommand, "The selected destination could not be reached by a scene raycast.");
            return;
        }
        if (IsSceneFloor(destinationHit.collider))
        {
            LogCommandCannotExecute(userCommand, "The destination point still reaches the room floor after localization.");
            return;
        }
        if (destinationHit.normal.y < 0.5f)
        {
            LogCommandCannotExecute(userCommand, "The destination point is on the side of " + WholeObject(destinationHit.collider).name +
                ", not on a surface to put things on. Please say the destination again.");
            return;
        }
        Transform source = sourceBody.transform;
        Transform destination = WholeObject(destinationHit.collider);
        Vector3 placePoint = destinationHit.point;
        if (correctionStep)
        {
            commandExecutionStarted = true;
            ApplyCorrection(source, destination, placePoint, "model");
            return;
        }
        if (TryStartRobotTask(source, destination, placePoint, out string reason))
            commandExecutionStarted = true;
        else
            LogCommandCannotExecute(userCommand, reason);
    }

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
        if (!PredefinedTrialActive && TakePlannedError(source, destination, placePoint, out Transform wrongToy, out Transform wrongBox, out Vector3 wrongPoint,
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
        ClearCompletedPlaceFeedback();
        RegisterRobotEvents();
        activeObjectDescription = TargetDescription(objectLabel, objectHitName);
        activeDestinationDescription = ResolvedPlaceDescription(destination);
        trackingAvatarTask = true;
        string previousTaskInput = taskInputId;
        FreezeTaskInput();
        if (!robotMove.TryStartTask(source, destination, placePoint))
        {
            taskInputId = previousTaskInput;
            trackingAvatarTask = false;
            reason = string.IsNullOrWhiteSpace(robotMove.LastTaskError)
                ? "Drone rejected the task. Check its hierarchy and flight space."
                : robotMove.LastTaskError;
            return false;
        }
        // Kept so a stare at the drone can reopen this task's conversation. The display stays empty while it
        // works, so reading it is never mistaken for a stare.
        RememberTask(source, destination, placePoint);
        RecordPredefinedTaskStarted(source, destination);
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

    // Box interiors are valid surfaces; the room's Floor and root ground Plane are not transfer destinations.
    bool IsSceneFloor(Collider collider)
    {
        if (collider == null || TryBoxOf(collider, out _)) return false;
        Rigidbody body = WholeBody(collider);
        if (body != null && !body.isKinematic) return false;
        for (Transform part = collider.transform; part != null; part = part.parent)
            if (Regex.IsMatch(part.name, @"^(?:floor|ground|plane)(?:$|[ _.(])", RegexOptions.IgnoreCase))
                return true;
        return false;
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
        out RaycastHit hit,
        int captureId = 0
    )
    {
        hit = default;
        if (!(x >= 0f && x <= CoordinateScale && y >= 0f && y <= CoordinateScale))
            return false;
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
        if (debugOverlay != null && (captureId == 0 || debugOverlay.IsShowingCapture(captureId)))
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
            label + " raycast hit nothing within " + RaycastDistance + " metres."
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
