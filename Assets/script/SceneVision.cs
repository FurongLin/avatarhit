using System.Collections;
using System.Text;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.Rendering;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

public class SceneVision : MonoBehaviour
{
    public Camera captureCamera;
    public AvatarMove avatarMove;
    [Header("Vision debug")]
    [SerializeField] private bool showVisionDebug = true;
    public event System.Action<string> TaskStatusChanged;
    public string LastTaskStatus { get; private set; } = "Task: Idle\nObject: Not selected\nDestination: Not selected";

    private bool isProcessing;
    private bool commandExecutionStarted;
    private bool commandFailureReported;
    private bool trackingAvatarTask;
    private UnityWebRequest activeRequest;
    private AvatarMove registeredAvatar;
    private VisionDebugOverlay debugOverlay;
    private string currentCommand;
    private string objectLabel = "Not selected";
    private string destinationLabel = "Not selected";
    private string objectHitName;
    private string destinationHitName;
    private string activeObjectDescription;
    private string activeDestinationDescription;

    private const int LabelMaxLength = 48;
    private const int ReasonMaxLength = 120;

    private const string OllamaUrl =
        "http://localhost:11434/api/generate";

    private const string ModelName =
        "qwen3.5:4b";


    [System.Serializable]
    public class VisionRequest
    {
        public string model;
        public string prompt;
        public string[] images;
        public bool stream;
        public bool think;
        public JObject format;
    }


    [System.Serializable]
    public class OllamaResponse
    {
        public string response;
    }


    [System.Serializable]
    public class VisionCommandResult
    {
        public bool canExecute;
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
        private Vector3 forward;

        public CapturedView(Camera camera)
        {
            forward = camera.cameraToWorldMatrix.MultiplyVector(Vector3.back).normalized;
            bottomLeft = camera.ViewportPointToRay(new Vector3(0f, 0f, 0f), Camera.MonoOrStereoscopicEye.Mono);
            bottomRight = camera.ViewportPointToRay(new Vector3(1f, 0f, 0f), Camera.MonoOrStereoscopicEye.Mono);
            topLeft = camera.ViewportPointToRay(new Vector3(0f, 1f, 0f), Camera.MonoOrStereoscopicEye.Mono);
            topRight = camera.ViewportPointToRay(new Vector3(1f, 1f, 0f), Camera.MonoOrStereoscopicEye.Mono);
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
        RegisterAvatarEvents();
    }


    void LateUpdate()
    {
        if (debugOverlay != null)
            debugOverlay.SetVisible(showVisionDebug);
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


    void RegisterAvatarEvents()
    {
        if (registeredAvatar == avatarMove)
            return;
        UnregisterAvatarEvents();
        registeredAvatar = avatarMove;
        if (registeredAvatar != null)
            registeredAvatar.TaskStatusChanged += OnAvatarTaskStatusChanged;
    }


    void UnregisterAvatarEvents()
    {
        if (registeredAvatar != null)
            registeredAvatar.TaskStatusChanged -= OnAvatarTaskStatusChanged;
        registeredAvatar = null;
    }


    void OnAvatarTaskStatusChanged(string status)
    {
        if (!trackingAvatarTask)
            return;
        if (debugOverlay != null)
            debugOverlay.ShowMessage(status);
        PublishTaskStatus(status, activeObjectDescription, activeDestinationDescription);
        if (status.StartsWith("Task failed:", System.StringComparison.Ordinal))
        {
            commandFailureReported = true;
            trackingAvatarTask = false;
        }
        else if (status == "Task completed")
        {
            trackingAvatarTask = false;
        }
    }


    public void FindObject(string userCommand)
    {
        Debug.Log(
            "SceneVision received command: " +
            userCommand
        );
        PublishTaskStatus("Command received. Checking the scene...", "Not selected", "Not selected");

        if (!isActiveAndEnabled)
        {
            Debug.LogWarning("SceneVision is disabled. Command cancelled.");
            LogCommandCannotExecute(userCommand, "SceneVision is disabled.", false);
            return;
        }
        if (captureCamera == null || avatarMove == null)
        {
            Debug.LogError("Assign SceneVision captureCamera and avatarMove in the Inspector.");
            LogCommandCannotExecute(userCommand, "Capture camera or AvatarMove is not assigned.", false);
            return;
        }
        if (string.IsNullOrWhiteSpace(userCommand))
        {
            Debug.LogWarning("Empty command. Nothing to process.");
            LogCommandCannotExecute(userCommand, "The command is empty.", false);
            return;
        }
        if (isProcessing || avatarMove.IsBusy)
        {
            Debug.LogWarning("A vision request or avatar task is already running. Please wait.");
            LogCommandCannotExecute(userCommand, "Another vision request or avatar task is already running.", false);
            return;
        }

        commandExecutionStarted = false;
        commandFailureReported = false;
        currentCommand = userCommand;
        objectLabel = destinationLabel = "Not selected";
        objectHitName = destinationHitName = null;
        PrepareDebugDisplay();
        RegisterAvatarEvents();
        isProcessing = true;
        StartCoroutine(
            CaptureScene(userCommand)
        );
    }


    IEnumerator CaptureScene(string userCommand)
    {
        Debug.Log("Capturing scene...");
        try
        {
            yield return new WaitForEndOfFrame();
            if (!TryCaptureImage(out string base64, out CapturedView capturedView))
                yield break;

            Debug.Log("Image captured.");
            yield return SendToVLM(base64, userCommand, capturedView);
        }
        finally
        {
            if (!commandExecutionStarted && !commandFailureReported)
                LogCommandCannotExecute(userCommand, "The avatar task could not be started.");
            isProcessing = false;
        }
    }


    bool TryCaptureImage(out string base64, out CapturedView capturedView)
    {
        base64 = null;
        capturedView = default;
        Camera camera = captureCamera;
        if (camera == null)
        {
            Debug.LogError("Capture camera is no longer available. Command cancelled.");
            LogCommandCannotExecute(currentCommand, "Capture camera is no longer available.");
            return false;
        }

        int width = 640;
        int height = 480;
        RenderTexture rt = null;
        Texture2D image = null;
        RenderTexture previousTarget = camera.targetTexture;
        RenderTexture previousActive = RenderTexture.active;
        StereoTargetEyeMask previousStereoTarget = camera.stereoTargetEye;
        int previousCullingMask = camera.cullingMask;
        try
        {
            rt = RenderTexture.GetTemporary(width, height, 24, RenderTextureFormat.ARGB32);
            image = new Texture2D(width, height, TextureFormat.RGB24, false);
            camera.targetTexture = rt;
            camera.stereoTargetEye = StereoTargetEyeMask.None;
            // The headset HUD is on UI: keep its text out of visual grounding.
            int uiLayer = LayerMask.NameToLayer("UI");
            if (uiLayer >= 0)
                camera.cullingMask &= ~(1 << uiLayer);

            if (GraphicsSettings.currentRenderPipeline != null)
            {
                // This project uses URP: submit a supported camera render request.
                RenderPipeline.StandardRequest renderRequest = new RenderPipeline.StandardRequest { destination = rt };
                if (!RenderPipeline.SupportsRenderRequest(camera, renderRequest))
                    throw new System.InvalidOperationException("The render pipeline does not support camera capture.");
                RenderPipeline.SubmitRenderRequest(camera, renderRequest);
            }
            else
            {
                camera.Render();
            }

            capturedView = new CapturedView(camera);
            RenderTexture.active = rt;
            image.ReadPixels(new Rect(0, 0, width, height), 0, 0);
            image.Apply();
            base64 = System.Convert.ToBase64String(image.EncodeToJPG(80));
            if (debugOverlay != null)
                debugOverlay.ShowCapture(base64, camera);
            return true;
        }
        catch (System.Exception exception)
        {
            Debug.LogError("Scene capture failed. Command cancelled: " + exception.Message);
            LogCommandCannotExecute(currentCommand, "Scene capture failed: " + exception.Message);
            return false;
        }
        finally
        {
            if (camera != null)
            {
                camera.targetTexture = previousTarget;
                camera.stereoTargetEye = previousStereoTarget;
                camera.cullingMask = previousCullingMask;
            }
            RenderTexture.active = previousActive;
            if (rt != null)
                RenderTexture.ReleaseTemporary(rt);
            if (image != null)
                Destroy(image);
        }
    }


    void OnDisable()
    {
        UnregisterAvatarEvents();
        if (isProcessing && !commandExecutionStarted)
        {
            Debug.LogWarning("SceneVision was disabled. Pending command cancelled.");
            LogCommandCannotExecute(currentCommand, "SceneVision was disabled before the task could start.");
        }
        ReleaseRequest(activeRequest, true);
        StopAllCoroutines();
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


    IEnumerator SendToVLM(
        string base64Image,
        string userCommand,
        CapturedView capturedView
    )
    {
        VisionRequest data =
            new VisionRequest
            {
                model = ModelName,

                prompt =
                    "You are controlling a robot in a virtual room. " +
                    "The supplied command is speech-recognition text and may contain misspelled or misheard words. " +
                    "First decide whether it is a clear request to pick up and move a physical object to a destination. " +
                    "Use the command context AND visible image to infer the intended source and destination. " +
                    "For example, 'beer' may mean 'bear' if only a bear is visible and that interpretation fits the task. " +
                    "This is an example, not a rule: if a beer and a bear are both plausible, reject the ambiguity. " +
                    "Speech correction must preserve explicit colors, object parts and spatial qualifiers. " +
                    "Treat those qualifiers as required constraints for BOTH the source and destination; " +
                    "do not drop or broaden them to make a nearby object or region fit the command. " +
                    "Do not require a wake word; it has already been handled before this request. " +
                    "Use the image itself; do not rely on Unity GameObject names. " +
                    "Ignore HUD overlays or text as physical objects. Accept polite requests such as " +
                    "'could you put the bear...' and 'please move...'. Discard fillers or irrelevant background words " +
                    "if one clear transfer instruction remains. A dropped or misheard action word is acceptable " +
                    "only when the moving intention and BOTH targets remain unambiguous. Do not require exact noun spelling, " +
                    "articles, or grammar when the image supports a single interpretation. " +
                    "Reject unrelated questions or conversation, greetings, noise, competing instructions, " +
                    "ambiguous references, missing source/destination, or any target that cannot be clearly located in the image. " +
                    "Do not invent an instruction, object, destination, or location to make the command executable. " +
                    "When rejecting, set canExecute=false, give a brief reason, use empty labels for unknown targets, " +
                    "and set all coordinates to 0 as unused placeholders. They will not be used for movement. " +
                    "When confident, set canExecute=true, give a brief reason and short visual descriptions " +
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
                    "Keep labels within 48 characters and reason within 120 characters. " +
                    "Return ONLY JSON with exactly these eight fields: " +
                    "{\"canExecute\":false,\"reason\":\"No clear move instruction\",\"objectLabel\":\"\",\"destinationLabel\":\"\"," +
                    "\"objectX\":0,\"objectY\":0,\"destinationX\":0,\"destinationY\":0}. " +
                    "Speech-recognition command: \"" + userCommand + "\".",

                images =
                    new string[]
                    {
                        base64Image
                    },

                stream = false,

                think = false,

                format = CreateCoordinateSchema()
            };

        VisionCommandResult result = null;
        // Invalid JSON gets one retry with the SAME image; never guess missing fields.
        for (int attempt = 0; attempt < 2; attempt++)
        {
            string json = JsonConvert.SerializeObject(data);
            byte[] body = Encoding.UTF8.GetBytes(json);
            UnityWebRequest request = new UnityWebRequest(OllamaUrl, "POST");
            activeRequest = request;
            try
            {
                request.timeout = 120;
                request.uploadHandler = new UploadHandlerRaw(body);
                request.downloadHandler = new DownloadHandlerBuffer();
                request.SetRequestHeader("Content-Type", "application/json");
                Debug.Log(attempt == 0 ? "Sending image to VLM..." : "Retrying invalid VLM JSON once...");
                PublishTaskStatus(attempt == 0 ? "Interpreting speech and visible targets..." : "Invalid model response. Retrying once...");
                if (debugOverlay != null)
                    debugOverlay.ShowMessage(attempt == 0 ? "Waiting for VLM points..." : "Retrying invalid VLM response...");

                yield return request.SendWebRequest();

                if (request.result != UnityWebRequest.Result.Success)
                {
                    Debug.LogError("VLM Error (HTTP " + request.responseCode + "): " +
                        request.error + ". Avatar task cancelled.");
                    LogCommandCannotExecute(userCommand, "VLM request failed (HTTP " + request.responseCode + "): " + request.error);
                    yield break;
                }

                try
                {
                    if (string.IsNullOrWhiteSpace(request.downloadHandler.text))
                        throw new System.FormatException("Ollama response is empty.");

                    OllamaResponse response = JsonUtility.FromJson<OllamaResponse>(request.downloadHandler.text);
                    if (response == null || string.IsNullOrWhiteSpace(response.response))
                        throw new System.FormatException("Ollama returned no VLM JSON.");

                    Debug.Log("===== RAW VLM RESPONSE =====\n" + response.response);
                    result = ParseVisionResult(response.response);
                }
                catch (System.Exception exception)
                {
                    if (attempt == 0)
                        Debug.LogWarning("Invalid VLM JSON: " + exception.Message + " Retrying once.");
                    else
                    {
                        Debug.LogError("Invalid VLM JSON. Avatar task cancelled: " + exception.Message);
                        LogCommandCannotExecute(userCommand, "Invalid model response: " + exception.Message);
                    }
                }
            }
            finally
            {
                ReleaseRequest(request);
            }

            if (result != null)
                break;
            data.prompt += " The previous output was invalid. Include EACH key exactly once: " +
                "canExecute, reason, objectLabel, destinationLabel, objectX, objectY, destinationX, destinationY. " +
                "canExecute must be boolean, reason/labels strings, and all coordinates numbers. " +
                "Reject noise or uncertain commands with canExecute=false; do not guess to fill the fields.";
        }

        if (result == null)
            yield break;

        objectLabel = string.IsNullOrEmpty(result.objectLabel) ? "Not selected" : result.objectLabel;
        destinationLabel = string.IsNullOrEmpty(result.destinationLabel) ? "Not selected" : result.destinationLabel;
        PublishTaskStatus("Model decision: " + result.reason);
        if (!result.canExecute)
        {
            LogCommandCannotExecute(userCommand, result.reason);
            yield break;
        }

        if (debugOverlay != null)
            debugOverlay.ShowModelPoints(new Vector2(result.objectX, result.objectY),
                new Vector2(result.destinationX, result.destinationY));

        Debug.Log("Object normalized coordinate: " + result.objectX + ", " + result.objectY);
        Debug.Log("Destination normalized coordinate: " + result.destinationX + ", " + result.destinationY);
        if (avatarMove == null)
        {
            Debug.LogError("AvatarMove is no longer available. Task cancelled.");
            LogCommandCannotExecute(userCommand, "AvatarMove is no longer available.");
            yield break;
        }

        bool objectFound = RaycastFromVLM(result.objectX, result.objectY, "OBJECT", capturedView, out RaycastHit objectHit);
        // Always inspect both points, even when the source cannot be picked up.
        bool destinationFound = RaycastFromVLM(result.destinationX, result.destinationY, "DESTINATION", capturedView, out RaycastHit destinationHit);
        if (objectFound)
            objectHitName = objectHit.rigidbody != null ? objectHit.rigidbody.transform.name : objectHit.transform.name;
        if (destinationFound)
            destinationHitName = destinationHit.rigidbody != null ? destinationHit.rigidbody.transform.name : destinationHit.transform.name;
        PublishTaskStatus("Object and destination raycasts checked.");
        if (!objectFound)
        {
            LogCommandCannotExecute(userCommand, "The selected object could not be reached by a scene raycast.");
            yield break;
        }

        Debug.Log("VLM OBJECT resolved to collider: " + objectHit.collider.transform.name +
            (objectHit.rigidbody != null
                ? "; Rigidbody root: " + objectHit.rigidbody.transform.name
                : "; no Rigidbody"));
        Rigidbody sourceBody = objectHit.rigidbody;
        if (sourceBody == null || sourceBody.isKinematic)
        {
            Debug.LogWarning("Hit object is not pickable: " + objectHit.transform.name);
            LogCommandCannotExecute(userCommand, "The selected object is not pickable (requires a non-kinematic Rigidbody).");
            yield break;
        }

        if (!destinationFound)
        {
            LogCommandCannotExecute(userCommand, "The selected destination could not be reached by a scene raycast.");
            yield break;
        }

        Transform source = sourceBody.transform;
        // Group compound furniture colliders, but static destinations need no Rigidbody.
        Transform destination = destinationHit.rigidbody != null
            ? destinationHit.rigidbody.transform : destinationHit.transform;
        Debug.Log("VLM DESTINATION resolved to: " + destination.name);
        Debug.Log("Parsed command targets - object: " + source.name +
            "; destination: " + destination.name);
        if (source == destination || destination.IsChildOf(source))
        {
            Debug.LogWarning("Source and destination resolve to the same object. Task cancelled.");
            LogCommandCannotExecute(userCommand, "Source and destination resolve to the same object. Choose a clear destination surface.");
            yield break;
        }
        if (avatarMove.IsBusy)
        {
            Debug.LogWarning("Avatar is already handling an object. Task cancelled.");
            LogCommandCannotExecute(userCommand, "The avatar is already handling another object.");
            yield break;
        }

        RegisterAvatarEvents();
        activeObjectDescription = TargetDescription(objectLabel, objectHitName);
        activeDestinationDescription = TargetDescription(destinationLabel, destinationHitName);
        trackingAvatarTask = true;
        if (avatarMove.TryStartTask(source, destination, destinationHit.point))
        {
            commandExecutionStarted = true;
            Debug.Log("Starting Avatar task...");
        }
        else
        {
            Debug.LogWarning("Avatar rejected the task. Check the AvatarMove error above.");
            trackingAvatarTask = false;
            LogCommandCannotExecute(userCommand, string.IsNullOrWhiteSpace(avatarMove.LastTaskError)
                ? "Avatar rejected the task. Check its rig and NavMesh configuration."
                : avatarMove.LastTaskError);
        }
    }

    private void LogCommandCannotExecute(string command, string reason, bool pendingCommand = true)
    {
        // An Avatar failure event may already have reported the exact failure.
        if (pendingCommand && commandFailureReported)
            return;
        if (pendingCommand)
        {
            commandFailureReported = true;
            if (debugOverlay != null)
                debugOverlay.ShowMessage("Cannot execute: " + reason);
        }
        Debug.LogError("Command could not be executed: \"" + command + "\". " + reason);
        PublishTaskStatus("Cannot execute: " + reason,
            pendingCommand ? TargetDescription(objectLabel, objectHitName) : "Not selected",
            pendingCommand ? TargetDescription(destinationLabel, destinationHitName) : "Not selected");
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
        out RaycastHit hit
    )
    {
        float viewportX =
            x / 1000f;

        float viewportY =
            1f - (y / 1000f);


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
            ray.direction * 20f,
            label == "OBJECT" ? new Color(1f, 0.55f, 0.1f) : Color.cyan,
            5f
        );


        // Debug canvases use UI; they must never become the selected object.
        int raycastLayers = Physics.DefaultRaycastLayers;
        int uiLayer = LayerMask.NameToLayer("UI");
        if (uiLayer >= 0)
            raycastLayers &= ~(1 << uiLayer);
        bool found = Physics.Raycast(
                ray,
                out hit,
                20f,
                raycastLayers,
                QueryTriggerInteraction.Ignore
            );
        if (debugOverlay != null)
            debugOverlay.ShowRaycastResult(label == "OBJECT", ray, found, hit);
        if (found)
        {
            Debug.Log(
                "===== " + label + " HIT =====\n" +
                "Object: " +
                hit.collider.transform.name +
                "\n" +
                "Hit Position: " +
                hit.point +
                "\n" +
                "Object Position: " +
                hit.transform.position
            );
            return true;
        }
        else
        {
            Debug.LogWarning(
                label + " raycast hit nothing within 20 metres. Avatar task cancelled."
            );
            return false;
        }
    }


    JObject CreateCoordinateSchema()
    {
        string[] fields = { "canExecute", "reason", "objectLabel", "destinationLabel",
            "objectX", "objectY", "destinationX", "destinationY" };
        JObject properties = new JObject
        {
            ["canExecute"] = new JObject { ["type"] = "boolean" },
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
                ["maximum"] = 1000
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


    VisionCommandResult ParseVisionResult(string json)
    {
        JObject values = JObject.Parse(json, new JsonLoadSettings
        {
            DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error
        });
        if (values.Count != 8)
            throw new System.FormatException("Expected exactly eight decision and coordinate fields.");
        JToken decision = values["canExecute"];
        if (decision == null || decision.Type != JTokenType.Boolean)
            throw new System.FormatException("Missing or non-boolean canExecute.");
        bool canExecute = decision.Value<bool>();
        return new VisionCommandResult
        {
            canExecute = canExecute,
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
        string text = value.Value<string>();
        if (text.Length > maxLength)
            throw new System.FormatException(field + " exceeds " + maxLength + " characters.");
        text = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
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
        if (coordinate < 0f || coordinate > 1000f)
            Debug.LogWarning(field + " is outside [0,1000]; clamping: " + coordinate);
        return Mathf.Clamp(coordinate, 0f, 1000f);
    }
}
