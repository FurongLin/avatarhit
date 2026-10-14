using System.Collections;
using System.Text.RegularExpressions;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using UnityEngine.XR;
using Oculus.Voice.Dictation;
using Oculus.VoiceSDK.Utilities;
using Meta.Voice;
using Meta.WitAi.Data;
using Meta.WitAi.Dictation;
using Meta.WitAi.Requests;

public class VoiceManager : MonoBehaviour
{
    public AppDictationExperience dictation;
    public SceneVision sceneVision;

    [SerializeField] private float restartDelay = 1.0f;
    [SerializeField] private float commandSilenceDelay = 0.6f;
    [SerializeField] private float initializationTimeout = 15f;
    [SerializeField] private float requestTimeoutSeconds = 30f;
    [SerializeField] private float timeoutRetryDelay = 5f;
    [Header("Voice feedback")]
    [SerializeField] private bool showVoiceUI = true;
    [SerializeField] private float listeningLogInterval = 5f;
    private const string SimulatedCommand = "Put the bear on the bed";
    // Match an addressed name, not words such as "Leonard" or "Napoleon".
    private static readonly Regex WakeWordPattern = new Regex(
        @"^\s*(?:(?:hey|hi|hello|okay|ok|你好|嗨)[\s,，.!！:：-]+)*Leon(?![a-z0-9_])[\s,，.!！?？:：;；-]*(.*)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline);

    private bool ready;
    private bool activationRequested;
    private bool activating;
    private bool ownsDictationSession;
    private bool pauseRequested;
    private int consecutiveErrors;
    private float nextActivationTime;
    private float nextAudioStartTime;
    private float automaticResumeTime = -1f;
    private Coroutine setupRoutine;
    private Coroutine commandFlushRoutine;
    private string pendingVoiceCommand = string.Empty;
    private string pendingPartialTranscription = string.Empty;
    private bool awaitingFinalTranscription;
    private float lastSpeechTextTime;
    private AudioBuffer audioBuffer;
    private AppDictationExperience registeredDictation;
    private SceneVision registeredSceneVision;

    private Canvas voiceCanvas;
    private RectTransform voicePanel;
    private Text statusText;
    private Text commandText;
    private Text taskText;
    private string voiceStatus = "Initializing microphone...";
    private string taskFeedback = "Task: waiting for Leon + command\nObject: -\nDestination: -";
    private bool showingListening;
    private bool uiInHeadset;
    private float nextListeningLogTime;

    private void Awake()
    {
        if (dictation == null)
            dictation = GetComponent<AppDictationExperience>();
        if (sceneVision == null)
            sceneVision = GetComponent<SceneVision>();
    }

    private void OnEnable()
    {
        if (Application.isPlaying)
        {
            CreateVoiceUI();
            RegisterTaskFeedback();
            SetupVoice();
        }
    }

    private void Update()
    {
        // Space sends text through the same command path, without touching audio.
        if (Keyboard.current != null && Keyboard.current.spaceKey.wasPressedThisFrame)
            SendSimulatedCommand();

        // Stop only a failed SDK session; the AudioBuffer recorder stays alive.
        if (pauseRequested)
        {
            pauseRequested = false;
            if (dictation != null && dictation.isActiveAndEnabled)
            {
                var configuration = dictation.RuntimeDictationConfiguration;
                if (configuration?.dictationConfiguration != null)
                    configuration.dictationConfiguration.multiPhrase = false;
                try
                {
                    if (dictation.Active || dictation.IsRequestActive || dictation.MicActive)
                        dictation.Deactivate();
                }
                catch (System.Exception exception)
                {
                    Debug.LogWarning("[VoiceManager] Pausing failed dictation: " + exception.Message);
                }
            }
        }

        if (automaticResumeTime >= 0f && Time.realtimeSinceStartup >= automaticResumeTime)
        {
            automaticResumeTime = -1f;
            ForceReset();
        }

        if (ready && activationRequested && !activating &&
            Time.realtimeSinceStartup >= nextActivationTime)
            StartListening();

        RefreshVoiceFeedback();
    }

    private void SetupVoice()
    {
        if (dictation == null)
        {
            SetVoiceStatus("Voice unavailable - Space test is available");
            Debug.LogWarning("[VoiceManager] Dictation is not assigned. Space simulation is still available.");
            return;
        }
        if (setupRoutine != null)
            return;

        UnregisterEvents();
        RegisterEvents();
        CancelPendingSpeech();
        ready = false;
        SetVoiceStatus("Initializing microphone...");
        setupRoutine = StartCoroutine(PrepareListening());
    }

    private void RegisterEvents()
    {
        registeredDictation = dictation;
        dictation.DictationEvents.OnPartialTranscription.AddListener(OnPartialTranscription);
        dictation.DictationEvents.OnFullTranscription.AddListener(OnFullTranscription);
        dictation.DictationEvents.OnComplete.AddListener(OnRequestComplete);
        dictation.DictationEvents.OnError.AddListener(OnDictationError);
    }

    private void UnregisterEvents()
    {
        if (registeredDictation == null)
            return;
        registeredDictation.DictationEvents.OnPartialTranscription.RemoveListener(OnPartialTranscription);
        registeredDictation.DictationEvents.OnFullTranscription.RemoveListener(OnFullTranscription);
        registeredDictation.DictationEvents.OnComplete.RemoveListener(OnRequestComplete);
        registeredDictation.DictationEvents.OnError.RemoveListener(OnDictationError);
        registeredDictation = null;
    }

    private void RegisterTaskFeedback()
    {
        UnregisterTaskFeedback();
        if (sceneVision == null)
            return;
        registeredSceneVision = sceneVision;
        registeredSceneVision.TaskStatusChanged += SetTaskFeedback;
        if (!string.IsNullOrWhiteSpace(registeredSceneVision.LastTaskStatus))
            SetTaskFeedback(registeredSceneVision.LastTaskStatus);
    }

    private void UnregisterTaskFeedback()
    {
        if (registeredSceneVision != null)
            registeredSceneVision.TaskStatusChanged -= SetTaskFeedback;
        registeredSceneVision = null;
    }

    private void SetTaskFeedback(string feedback)
    {
        taskFeedback = feedback;
        if (taskText != null)
            taskText.text = feedback;
    }

    private IEnumerator PrepareListening()
    {
        // Let the SDK finish initialization before calling Activate.
        yield return null;
        float deadline = Time.realtimeSinceStartup + Mathf.Max(1f, initializationTimeout);
        string reason = "SDK is initializing";
        while (Time.realtimeSinceStartup < deadline)
        {
            if (TryPrepareAudio(out reason))
            {
                ready = true;
                consecutiveErrors = 0;
                setupRoutine = null;
                Restart();
                Debug.Log("[VoiceManager] Ready for continuous dictation. Space: " + SimulatedCommand);
                yield break;
            }
            yield return new WaitForSecondsRealtime(0.25f);
        }
        setupRoutine = null;
        SetVoiceStatus("Microphone unavailable - Space test is available");
        Debug.LogError("[VoiceManager] Audio initialization failed: " + reason +
            ". Space simulation remains available. Check the microphone and Wit configuration.");
    }

    private bool TryPrepareAudio(out string reason)
    {
        reason = "AppDictationExperience is missing or disabled";
        if (dictation == null || !dictation.isActiveAndEnabled)
            return false;
        reason = "microphone permission has not been granted";
        if (!MicPermissionsManager.HasMicPermission())
            return false;
        reason = "Wit configuration is missing";
        var configuration = dictation.RuntimeDictationConfiguration;
        if (configuration?.witConfiguration == null || configuration.dictationConfiguration == null)
            return false;

        // A recording can last 20 seconds; its request must not time out at 10.
        int timeoutMs = Mathf.CeilToInt(Mathf.Max(requestTimeoutSeconds, configuration.maxRecordingTime + 5f) * 1000f);
        configuration.overrideTimeoutMs = Mathf.Max(configuration.overrideTimeoutMs,
            Mathf.Max(configuration.witConfiguration.RequestTimeoutMs, timeoutMs));

        // SDK continues to the next phrase. We do NOT reset it after each text.
        configuration.dictationConfiguration.multiPhrase = true;
        if (dictation.HasPlatformIntegrations)
            return true;
        reason = "Wit dictation service has not initialized";
        var witDictation = dictation.GetComponent<WitDictation>();
        if (witDictation == null || !witDictation.isActiveAndEnabled)
            return false;

        try
        {
            if (audioBuffer == null)
                audioBuffer = AudioBuffer.Instance;
            reason = "audio buffer or microphone input is unavailable";
            if (audioBuffer == null || !audioBuffer.isActiveAndEnabled || !audioBuffer.IsInputAvailable)
                return false;
            reason = "audio sample rate is invalid";
            if (audioBuffer.AudioEncoding.samplerate <= 0 || audioBuffer.MicInput.AudioEncoding.samplerate <= 0)
                return false;

            // Check the ring buffer before SDK Activate/CreateMarker can use it.
            audioBuffer.CreateMarker();
            reason = "microphone is still starting or failed to record";
            // Hold one recorder registration while enabled, so phrase boundaries
            // cannot release/reopen the microphone. SDK owns its separate registration.
            if (!audioBuffer.IsRecording(this))
            {
                // A failed mic start clears recorder registrations. Retry slowly.
                if (Time.realtimeSinceStartup < nextAudioStartTime)
                    return false;
                nextAudioStartTime = Time.realtimeSinceStartup + Mathf.Max(1f, restartDelay);
                audioBuffer.StartRecording(this);
            }
            return audioBuffer.AudioState == VoiceAudioInputState.On && audioBuffer.MicInput.IsRecording;
        }
        catch (System.Exception exception)
        {
            reason = "audio buffer is not ready: " + exception.Message;
            return false;
        }
    }

    private void StartListening()
    {
        if (dictation == null || !dictation.isActiveAndEnabled)
            return;
        // An ongoing SDK phrase/session must never be activated again here.
        if (dictation.Active || dictation.IsRequestActive || dictation.MicActive)
        {
            activationRequested = false;
            return;
        }
        if (!TryPrepareAudio(out string reason))
        {
            ready = false;
            Debug.LogWarning("[VoiceManager] Waiting for audio: " + reason);
            SetupVoice();
            return;
        }

        activationRequested = false;
        activating = true;
        try
        {
            VoiceServiceRequest request = dictation.Activate(new VoiceServiceRequestEvents());
            if (request == null && !dictation.Active && !dictation.MicActive && !dictation.HasPlatformIntegrations)
                OnDictationError("activation", "SDK did not start a request.");
            else
            {
                ownsDictationSession = true;
            }
        }
        catch (System.Exception exception)
        {
            OnDictationError("activation", exception.Message);
        }
        finally
        {
            activating = false;
        }
    }

    private void OnPartialTranscription(string text)
    {
        if (!ready || !isActiveAndEnabled || string.IsNullOrWhiteSpace(text))
            return;
        text = text.Trim();
        if (text == pendingPartialTranscription)
            return;
        pendingPartialTranscription = text;
        awaitingFinalTranscription = true;
        lastSpeechTextTime = Time.realtimeSinceStartup;
        if (commandText != null)
            commandText.text = "Hearing: " + MergeTranscription(pendingVoiceCommand, text);
        RestartCommandFlushTimer();
        // A partial can revise away "Leon". Only final text can authorize a task.
    }

    private void OnFullTranscription(string text)
    {
        if (!ready || !isActiveAndEnabled || string.IsNullOrWhiteSpace(text))
            return;
        if (ready)
            consecutiveErrors = 0;
        text = text.Trim();
        // A new addressed command supersedes preceding background conversation.
        string merged = TryExtractWakeCommand(text, out _) &&
            !TryExtractWakeCommand(pendingVoiceCommand, out _)
            ? text : MergeTranscription(pendingVoiceCommand, text);
        bool changed = merged != pendingVoiceCommand || awaitingFinalTranscription;
        pendingVoiceCommand = merged;
        pendingPartialTranscription = string.Empty;
        awaitingFinalTranscription = false;
        if (commandText != null)
            commandText.text = "Hearing: " + pendingVoiceCommand;

        if (changed)
        {
            lastSpeechTextTime = Time.realtimeSinceStartup;
            RestartCommandFlushTimer();
        }
        // No Deactivate/Restart here: multiPhrase continues the dictation session.
    }

    private void RestartCommandFlushTimer()
    {
        if (commandFlushRoutine != null)
            StopCoroutine(commandFlushRoutine);
        commandFlushRoutine = StartCoroutine(FlushVoiceCommandAfterSilence());
    }

    private IEnumerator FlushVoiceCommandAfterSilence()
    {
        yield return new WaitForSecondsRealtime(Mathf.Max(0.05f, commandSilenceDelay));
        if (!ready || !isActiveAndEnabled)
        {
            ClearSpeechBuffer();
            commandFlushRoutine = null;
            yield break;
        }
        // New speech may have begun but its final result is still in transit.
        while (awaitingFinalTranscription)
        {
            if (Time.realtimeSinceStartup - lastSpeechTextTime >= Mathf.Max(1f, requestTimeoutSeconds))
            {
                ClearSpeechBuffer();
                if (commandText != null)
                    commandText.text = "Ignored incomplete speech. Say Leon + command.";
                commandFlushRoutine = null;
                yield break;
            }
            yield return new WaitForSecondsRealtime(0.1f);
        }
        string transcription = pendingVoiceCommand.Trim();
        ClearSpeechBuffer();
        commandFlushRoutine = null;
        if (string.IsNullOrWhiteSpace(transcription))
            yield break;
        if (!TryExtractWakeCommand(transcription, out string command))
        {
            if (commandText != null)
                commandText.text = "Ignored (say Leon first): " + transcription;
            Debug.Log("[VoiceManager] Speech ignored: no addressed Leon wake word.");
            yield break;
        }
        if (string.IsNullOrWhiteSpace(command))
        {
            if (commandText != null)
                commandText.text = "Leon heard. Say Leon followed by a command.";
            yield break;
        }
        ForwardCommand(command, "Voice (Leon)");
    }

    private static bool TryExtractWakeCommand(string text, out string command)
    {
        Match match = WakeWordPattern.Match(text ?? string.Empty);
        command = match.Success ? match.Groups[1].Value.Trim() : string.Empty;
        return match.Success;
    }

    private static string MergeTranscription(string previous, string incoming)
    {
        if (string.IsNullOrWhiteSpace(previous))
            return incoming.Trim();
        // SDK results may repeat the whole phrase or overlap the previous fragment.
        string[] before = Regex.Split(previous.Trim(), @"\s+");
        string[] after = Regex.Split(incoming.Trim(), @"\s+");
        int prefix = 0;
        while (prefix < before.Length && prefix < after.Length &&
               SameSpeechWord(before[prefix], after[prefix]))
            prefix++;
        if (prefix == before.Length)
            return incoming.Trim();
        if (prefix == after.Length)
            return previous;
        // A full addressed phrase may correct earlier words (e.g. beer -> bear).
        // Keep the latest version instead of adding a second "Leon ..." clause.
        if (TryExtractWakeCommand(previous, out _) && TryExtractWakeCommand(incoming, out _))
            return incoming.Trim();
        for (int overlap = System.Math.Min(before.Length, after.Length); overlap > 0; overlap--)
        {
            bool matches = true;
            for (int i = 0; i < overlap; i++)
                if (!SameSpeechWord(before[before.Length - overlap + i], after[i]))
                {
                    matches = false;
                    break;
                }
            if (matches)
                return previous.Trim() + " " + string.Join(" ", after, overlap, after.Length - overlap);
        }
        return previous.Trim() + " " + incoming.Trim();
    }

    private static bool SameSpeechWord(string first, string second)
    {
        const string punctuation = ",，.!！?？:：;；\"'";
        return string.Equals(first.Trim(punctuation.ToCharArray()), second.Trim(punctuation.ToCharArray()),
            System.StringComparison.OrdinalIgnoreCase);
    }

    private void ClearSpeechBuffer()
    {
        pendingVoiceCommand = string.Empty;
        pendingPartialTranscription = string.Empty;
        awaitingFinalTranscription = false;
    }

    private void CancelPendingSpeech()
    {
        if (commandFlushRoutine != null)
            StopCoroutine(commandFlushRoutine);
        commandFlushRoutine = null;
        ClearSpeechBuffer();
    }

    private void OnRequestComplete(VoiceServiceRequest request)
    {
        // Delay activation until SDK cleanup has finished. StartListening skips
        // an active multiPhrase session and resumes only if it actually ended.
        if (consecutiveErrors < 3)
            Restart();
    }

    private void OnDictationError(string error, string message)
    {
        Debug.LogWarning("[VoiceManager] Dictation event: " + error + " - " + message);
        CancelPendingSpeech();
        // Timeouts can occur without a usable transcription. Recover slowly,
        // keeping the physical microphone open rather than permanently pausing.
        if (error == "Request Error: " + Meta.WitAi.WitConstants.ERROR_CODE_TIMEOUT)
        {
            if (automaticResumeTime >= 0f || (!ready && consecutiveErrors >= 3))
                return;
            ready = false;
            activationRequested = false;
            pauseRequested = true;
            consecutiveErrors = 0;
            var configuration = dictation != null ? dictation.RuntimeDictationConfiguration : null;
            if (configuration?.dictationConfiguration != null)
                configuration.dictationConfiguration.multiPhrase = false;
            float delay = Mathf.Max(1f, timeoutRetryDelay);
            automaticResumeTime = Time.realtimeSinceStartup + delay;
            SetVoiceStatus("Speech timeout - retrying in " + delay.ToString("0") + "s");
            Debug.LogWarning("[VoiceManager] Speech request timed out. Retrying in " + delay.ToString("0") +
                "s without resetting the microphone. If this repeats, check the Wit service connection.");
            return;
        }
        consecutiveErrors++;
        if (consecutiveErrors >= 3)
        {
            ready = false;
            activationRequested = false;
            pauseRequested = true;
            automaticResumeTime = -1f;
            var configuration = dictation != null ? dictation.RuntimeDictationConfiguration : null;
            if (configuration?.dictationConfiguration != null)
                configuration.dictationConfiguration.multiPhrase = false;
            SetVoiceStatus("Voice paused: " + error);
            Debug.LogError("[VoiceManager] Voice retries stopped after 3 errors. Last error: " + error + " - " + message +
                ". Space simulation still works; use Resume Voice after fixing the cause.");
            return;
        }
        Restart();
    }

    public void Restart()
    {
        if (!isActiveAndEnabled || !ready)
            return;
        activationRequested = true;
        nextActivationTime = Time.realtimeSinceStartup + Mathf.Max(0.25f, restartDelay);
    }

    [ContextMenu("Send Simulated Command")]
    public void SendSimulatedCommand()
    {
        if (!Application.isPlaying)
        {
            Debug.LogWarning("[VoiceManager] Enter Play Mode before testing a command.");
            return;
        }
        ForwardCommand(SimulatedCommand, "Space simulation");
    }

    private void ForwardCommand(string text, string source)
    {
        if (registeredSceneVision != sceneVision)
            RegisterTaskFeedback();
        if (commandText != null)
            commandText.text = source + ": " + text;
        Debug.Log("[VoiceManager] " + source + ": " + text);
        if (sceneVision != null)
            sceneVision.FindObject(text);
        else
        {
            SetTaskFeedback("Task cannot start: SceneVision is not assigned.\nObject: unresolved\nDestination: unresolved");
            Debug.LogError("[VoiceManager] SceneVision is not assigned.");
        }
    }

    [ContextMenu("Resume Voice (no audio reset)")]
    public void ForceReset()
    {
        if (!Application.isPlaying)
            return;
        CancelPendingSpeech();
        consecutiveErrors = 0;
        automaticResumeTime = -1f;
        pauseRequested = false;
        if (!ready)
            SetupVoice();
        else
            Restart();
    }

    private void RefreshVoiceFeedback()
    {
        if (showVoiceUI && voiceCanvas == null)
            CreateVoiceUI();
        ConfigureVoiceUI();
        if (!ready || dictation == null || !dictation.isActiveAndEnabled)
        {
            if (ready)
                SetVoiceStatus("Voice unavailable - Space test is available");
            return;
        }

        // The held AudioBuffer alone does not mean the dictation service is listening.
        bool listening = dictation.MicActive && (dictation.HasPlatformIntegrations ||
            (audioBuffer != null && audioBuffer.AudioState == VoiceAudioInputState.On &&
             audioBuffer.MicInput.IsRecording));
        if (listening)
        {
            SetVoiceStatus("Listening... Say Leon + command", true);
            if (Time.realtimeSinceStartup >= nextListeningLogTime)
            {
                Debug.Log("[VoiceManager] Listening... (microphone active)");
                nextListeningLogTime = Time.realtimeSinceStartup + Mathf.Max(1f, listeningLogInterval);
            }
        }
        else
        {
            SetVoiceStatus(dictation.IsRequestActive ? "Processing speech..." : "Waiting to listen...");
        }
    }

    private void SetVoiceStatus(string status, bool listening = false)
    {
        // Log on entry to Listening and then at the configured interval.
        if (listening && !showingListening)
            nextListeningLogTime = Time.realtimeSinceStartup;
        showingListening = listening;
        voiceStatus = status;
        if (statusText == null)
            return;
        if (statusText.text != status)
            statusText.text = status;
        statusText.color = listening ? new Color(0.4f, 1f, 0.65f) : new Color(1f, 0.8f, 0.4f);
    }

    private void CreateVoiceUI()
    {
        if (!showVoiceUI)
            return;
        if (voiceCanvas != null)
        {
            voiceCanvas.gameObject.SetActive(true);
            return;
        }

        GameObject canvasObject = new GameObject("Voice Feedback UI", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler));
        canvasObject.layer = LayerMask.NameToLayer("UI");
        canvasObject.transform.SetParent(transform, false);
        voiceCanvas = canvasObject.GetComponent<Canvas>();
        uiInHeadset = false;
        voiceCanvas.renderMode = RenderMode.ScreenSpaceOverlay;
        voiceCanvas.sortingOrder = 100;
        CanvasScaler scaler = canvasObject.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1280f, 720f);
        scaler.matchWidthOrHeight = 0.5f;

        GameObject panelObject = new GameObject("Voice Panel", typeof(RectTransform), typeof(Image));
        panelObject.layer = canvasObject.layer;
        voicePanel = panelObject.GetComponent<RectTransform>();
        voicePanel.SetParent(canvasObject.transform, false);
        voicePanel.anchorMin = voicePanel.anchorMax = new Vector2(0f, 1f);
        voicePanel.pivot = new Vector2(0f, 1f);
        voicePanel.anchoredPosition = new Vector2(20f, -20f);
        voicePanel.sizeDelta = new Vector2(700f, 310f);
        Image background = panelObject.GetComponent<Image>();
        background.color = new Color(0.03f, 0.05f, 0.08f, 0.85f);
        background.raycastTarget = false;

        Font font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        statusText = CreateFeedbackText("Status", font, 26, new Vector2(16f, -12f), new Vector2(668f, 38f));
        commandText = CreateFeedbackText("Command", font, 23, new Vector2(16f, -54f), new Vector2(668f, 84f));
        commandText.text = "Say Leon + command.  Space: manual test";
        taskText = CreateFeedbackText("Task", font, 20, new Vector2(16f, -146f), new Vector2(668f, 152f));
        taskText.text = taskFeedback;
        SetVoiceStatus(voiceStatus, showingListening);
        ConfigureVoiceUI();
    }

    private Text CreateFeedbackText(string name, Font font, int size, Vector2 position, Vector2 dimensions)
    {
        GameObject textObject = new GameObject(name, typeof(RectTransform), typeof(Text));
        textObject.layer = voiceCanvas.gameObject.layer;
        RectTransform rect = textObject.GetComponent<RectTransform>();
        rect.SetParent(voicePanel, false);
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0f, 1f);
        rect.anchoredPosition = position;
        rect.sizeDelta = dimensions;
        Text label = textObject.GetComponent<Text>();
        label.font = font;
        label.fontSize = size;
        label.color = Color.white;
        label.supportRichText = false;
        label.alignment = TextAnchor.UpperLeft;
        label.horizontalOverflow = HorizontalWrapMode.Wrap;
        label.verticalOverflow = VerticalWrapMode.Truncate;
        label.raycastTarget = false;
        return label;
    }

    private void ConfigureVoiceUI()
    {
        if (voiceCanvas == null)
            return;
        if (voiceCanvas.gameObject.activeSelf != showVoiceUI)
            voiceCanvas.gameObject.SetActive(showVoiceUI);
        bool headset = XRSettings.enabled && XRSettings.isDeviceActive;
        if (headset == uiInHeadset)
            return;

        if (headset)
        {
            Camera camera = sceneVision != null ? sceneVision.captureCamera : null;
            if (camera == null)
                camera = Camera.main;
            if (camera == null)
                return;
            // Overlay canvases are not visible in VR. Follow the headset camera.
            voiceCanvas.renderMode = RenderMode.WorldSpace;
            voiceCanvas.worldCamera = camera;
            voiceCanvas.transform.SetParent(camera.transform, false);
            RectTransform rect = voiceCanvas.GetComponent<RectTransform>();
            rect.sizeDelta = voicePanel.sizeDelta;
            rect.localScale = Vector3.one * 0.001f;
            rect.localPosition = new Vector3(-0.25f, 0.35f, 1.2f);
            rect.localRotation = Quaternion.identity;
            voicePanel.anchoredPosition = Vector2.zero;
        }
        else
        {
            voiceCanvas.transform.SetParent(transform, false);
            voiceCanvas.transform.localScale = Vector3.one;
            voiceCanvas.renderMode = RenderMode.ScreenSpaceOverlay;
            voiceCanvas.worldCamera = null;
            voicePanel.anchoredPosition = new Vector2(20f, -20f);
        }
        uiInHeadset = headset;
    }

    private void OnDestroy()
    {
        if (voiceCanvas != null)
            Destroy(voiceCanvas.gameObject);
    }

    private void OnDisable()
    {
        UnregisterEvents();
        UnregisterTaskFeedback();
        StopAllCoroutines();
        setupRoutine = null;
        commandFlushRoutine = null;
        ClearSpeechBuffer();
        ready = false;
        activationRequested = false;
        activating = false;
        pauseRequested = false;
        SetVoiceStatus("Voice disabled");
        automaticResumeTime = -1f;
        if (voiceCanvas != null)
            voiceCanvas.gameObject.SetActive(false);
        // Release audio only when this component is disabled, not between phrases.
        try
        {
            if (ownsDictationSession && dictation != null && dictation.isActiveAndEnabled)
                dictation.Deactivate();
        }
        catch (System.Exception exception)
        {
            Debug.LogWarning("[VoiceManager] Dictation cleanup: " + exception.Message);
        }
        finally
        {
            try
            {
                if (audioBuffer != null && audioBuffer.IsRecording(this))
                    audioBuffer.StopRecording(this);
            }
            catch (System.Exception exception)
            {
                Debug.LogWarning("[VoiceManager] Audio cleanup: " + exception.Message);
            }
            audioBuffer = null;
            nextAudioStartTime = 0f;
            ownsDictationSession = false;
        }
    }
}
