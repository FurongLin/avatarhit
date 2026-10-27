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

    public enum CommandInput { Voice, Gesture, AskAtStart, VoiceAndGesture }
    [Header("Command input")]
    [Tooltip("Ask At Start: the user study (UserStudy): a menu in front of the user chooses Voice, Gesture or Voice And " +
        "Gesture (touch a button, click it, or press 1 / 2 / 3) and counts the commands of each condition. Voice: say " +
        "Leon + command. Gesture: point at a toy, then at a box, holding the finger still (hand tracking, no microphone). " +
        "Voice And Gesture: both, and what the finger shows while the user speaks stands for \"this\" and \"there\". " +
        "Typing and the Space test work in every mode. Can be switched in Play mode.")]
    [SerializeField] private CommandInput commandInput = CommandInput.AskAtStart;
    [Tooltip("Reads the hands: gestures in the gesture modes, and fingertips pressing the study's buttons in every mode; " +
        "added at runtime when empty.")]
    [SerializeField] private HandGestureInput handGestures;
    private UserStudy study;
    private CommandInput activeInput;
    private bool dictationTurnedOff;
    // Commands, ignored speech and the like, for the study's log.
    public event System.Action<string, string> InteractionLogged;

    private enum SpeechEngine { Whisper, WitAi }
    [Header("Speech recognition")]
    [Tooltip("Whisper runs locally (WhisperSpeechInput + WhisperServer); Wit.ai is Meta's cloud dictation.")]
    [SerializeField] private SpeechEngine speechEngine = SpeechEngine.Whisper;
    [SerializeField] private WhisperSpeechInput whisper;
    [Tooltip("With Whisper, wait this long after a transcribed utterance for the next one before acting, so a " +
        "sentence split at a long pause is joined. The utterance itself already ended after a pause.")]
    [SerializeField] private float whisperJoinDelay = 0.4f;
    private int whisperSegmentsInFlight;
    private int whisperSegmentsToDiscard;

    [Header("Push to talk")]
    [Tooltip("The right controller's trigger (F8 on the keyboard) opens a spoken command without the name: what the user " +
        "says next, beginning within this many seconds or while the trigger is held, is taken as a command, as after \"Leon\".")]
    [SerializeField] private float triggerListenSeconds = 8f;
    private float triggerUntil = -1f, buzzUntil = -1f;
    private bool speechByTrigger;

    [SerializeField] private float restartDelay = 1.0f;
    [Tooltip("Silence after the last recognised words before the command is sent. Too short splits a sentence at a " +
        "thinking pause; the second half then has no wake word and is ignored.")]
    [SerializeField] private float commandSilenceDelay = 1.2f;
    [SerializeField] private float initializationTimeout = 15f;
    [SerializeField] private float requestTimeoutSeconds = 30f;
    [SerializeField] private float timeoutRetryDelay = 5f;
    [Header("Voice feedback")]
    [SerializeField] private bool showVoiceUI = true;
    [Tooltip("In the headset the panel is pinned here by its top centre; panel pixels are 1 mm times the anchor's " +
        "scale. Found by name when empty; without it the panel follows the headset.")]
    [SerializeField] private Transform headsetAnchor;
    private const string HeadsetAnchorName = "Voice Panel Anchor";
    [SerializeField] private float listeningLogInterval = 5f;
    private const string SimulatedCommand = "Put the bear into the box number 2";
    private const int MaxConsecutiveErrors = 3;
    private const float PanelWidth = 700f;
    private const float PanelHeight = 356f, PanelHeightClarifying = 466f;
    private const float InputHeight = 36f;
    private const int MaxTypedLength = 200, VisibleTypedLength = 70;
    private const float TaskTextWidth = 668f;
    private const float TaskTextHeight = 152f, TaskTextHeightClarifying = 262f;
    private static readonly Vector2 PanelScreenOffset = new Vector2(20f, -20f);
    // Match an addressed name, not words such as "Leonard" or "Napoleon". Speech recognition often writes
    // "Leon" as Léon, Lyon, Lion, Leo, Lean or "Lee on"; accept those at the start of an utterance too.
    private static readonly Regex WakeWordPattern = new Regex(
        @"^\s*(?:(?:hey|hi|hello|okay|ok|你好|嗨)[\s,，.!！:：-]+)*(?:Leon|Léon|Lyon|Lion|Leo|Lean|Lee\s+on)(?![a-z0-9_])[\s,，.!！?？:：;；-]*(.*)$",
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
    private bool speechContextCaptured;
    private bool speechBeganDuringClarification;
    private float lastSpeechTextTime;
    private AudioBuffer audioBuffer;
    private AppDictationExperience registeredDictation;
    private SceneVision registeredSceneVision;

    private Canvas voiceCanvas;
    private RectTransform voicePanel;
    private Text statusText;
    private Text commandText;
    private Text taskText;
    private Text inputText;
    private Image inputBackground;
    private string voiceStatus = "Initializing microphone...";
    private string taskFeedback = "Task: waiting for Leon + command\nObject: -\nDestination: -";
    private bool showingListening;
    private bool uiInHeadset;
    private float nextListeningLogTime;

    // Keyboard reply box: works without an EventSystem by reading Keyboard.onTextInput.
    public static bool KeyboardCaptured { get; private set; }
    private Keyboard textKeyboard;
    private bool typing;
    private bool wasClarifying;
    private string typedText = string.Empty;
    private float nextBackspaceTime;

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
            activeInput = commandInput;
            if (commandInput == CommandInput.AskAtStart)
            {
                RegisterTaskFeedback();
                ShowStudyMenu();
                return;
            }
            // Ready for the first command: a closed box lets letters fly the drone and Space send the test command.
            OpenTyping();
            RegisterTaskFeedback();
            // The hands are read in every mode, so a fingertip can press the study's buttons; they give commands only
            // where gestures do.
            EnableHandGestures();
            bool gestures = commandInput != CommandInput.Voice;
            handGestures.PointerAlwaysShown = gestures;
            if (gestures)
                SetupGestures(commandInput == CommandInput.VoiceAndGesture);
            if (commandInput == CommandInput.Gesture)
                TurnOffSpeech();
            else if (speechEngine == SpeechEngine.Whisper)
                SetupWhisper();
            else
                SetupVoice();
        }
    }

    // Before a condition is chosen: neither the microphone nor gestures give commands. The hands only press the
    // study's buttons.
    private void ShowStudyMenu()
    {
        TurnOffSpeech();
        EnableHandGestures();
        handGestures.PointerAlwaysShown = false;
        if (study == null)
            study = GetComponent<UserStudy>();
        if (study == null)
            study = gameObject.AddComponent<UserStudy>();
        study.ShowMenu(this, sceneVision, handGestures);
        SetCommandText("Choose a condition on the panel in front of you (keys 1 / 2 / 3).");
    }

    // Update restarts this component in the new mode.
    public void SetCommandInput(CommandInput input)
    {
        commandInput = input;
        Debug.Log("[VoiceManager] Command input: " + input);
    }

    private void Log(string kind, string detail)
    {
        try { InteractionLogged?.Invoke(kind, detail); }
        catch (System.Exception exception) { Debug.LogException(exception, this); }
    }

    private void TurnOffSpeech()
    {
        if (dictation != null && dictation.enabled)
        {
            dictation.enabled = false;
            dictationTurnedOff = true;
        }
        if (whisper == null)
            whisper = GetComponent<WhisperSpeechInput>();
        if (whisper != null)
            whisper.enabled = false;
    }

    private void EnableHandGestures()
    {
        if (handGestures == null)
            handGestures = GetComponent<HandGestureInput>();
        if (handGestures == null)
            handGestures = gameObject.AddComponent<HandGestureInput>();
        handGestures.enabled = true;
    }

    // The gesture modes: HandGestureInput reads the hands and SceneVision runs the same task flow; without speech, no
    // microphone at all.
    private void SetupGestures(bool withSpeech)
    {
        handGestures.Recognized -= OnGestureRecognized;
        handGestures.Recognized += OnGestureRecognized;
        if (sceneVision != null)
            sceneVision.SetGestureInput(handGestures, withSpeech);
        else
            Debug.LogError("[VoiceManager] SceneVision is not assigned; gestures cannot give commands.");
        SetCommandText(withSpeech ? "Say Leon + command and point while you speak, or point at a toy, then at a box."
            : "Point at a toy and hold, then at a box and hold.");
        Debug.Log("[VoiceManager] Command input: " + (withSpeech ? "voice and hand gestures." : "hand gestures (no microphone)."));
    }

    private void OnGestureRecognized(string gesture)
    {
        SetCommandText("Gesture: " + gesture);
        Debug.Log("[VoiceManager] Gesture: " + gesture);
    }

    private void SetupWhisper()
    {
        // Keep Wit's dictation from opening the microphone as well.
        if (dictation != null)
            dictation.enabled = false;
        if (whisper == null)
            whisper = GetComponent<WhisperSpeechInput>();
        if (whisper == null)
            whisper = gameObject.AddComponent<WhisperSpeechInput>();
        whisper.SpeechStarted -= OnWhisperSpeechStarted;
        whisper.Transcribed -= OnWhisperTranscribed;
        whisper.SpeechStarted += OnWhisperSpeechStarted;
        whisper.Transcribed += OnWhisperTranscribed;
        CancelPendingSpeech();
        whisperSegmentsInFlight = whisperSegmentsToDiscard = 0;
        whisper.enabled = true;
        ready = true;
    }

    private void OnWhisperSpeechStarted()
    {
        whisperSegmentsInFlight++;
        CaptureSpeechContext();
        awaitingFinalTranscription = true;
        lastSpeechTextTime = Time.realtimeSinceStartup;
        SetCommandText(string.IsNullOrEmpty(pendingVoiceCommand) ? "Hearing..." : "Hearing: " + pendingVoiceCommand + " ...");
    }

    // Whisper returns a whole utterance at once; treat it like Wit's final transcription.
    private void OnWhisperTranscribed(string text)
    {
        whisperSegmentsInFlight = Mathf.Max(0, whisperSegmentsInFlight - 1);
        if (whisperSegmentsToDiscard > 0)
        {
            // Speech that began before a clarification question must not become its answer.
            whisperSegmentsToDiscard--;
            return;
        }
        if (string.IsNullOrWhiteSpace(text))
        {
            awaitingFinalTranscription = whisperSegmentsInFlight > 0;
            if (!awaitingFinalTranscription && string.IsNullOrEmpty(pendingVoiceCommand) && commandFlushRoutine == null)
                ClearSpeechBuffer();
            return;
        }
        OnFullTranscription(text);
        // A later utterance may already be on its way; the flush waits for it.
        awaitingFinalTranscription = whisperSegmentsInFlight > 0;
    }

    private void Update()
    {
        // The command input was switched in the Inspector: restart this component in the new mode.
        if (commandInput != activeInput)
        {
            enabled = false;
            enabled = true;
            return;
        }
        // Until a condition is chosen, keys 1 / 2 / 3 belong to the study's menu and nothing gives commands.
        if (activeInput == CommandInput.AskAtStart)
        {
            RefreshVoiceFeedback();
            return;
        }
        // With voice and gestures together, a choice by finger waits while the user speaks.
        if (sceneVision != null && activeInput == CommandInput.VoiceAndGesture)
            sceneVision.UserSpeaking = SpeechInProgress;
        if (activeInput != CommandInput.Gesture)
            UpdatePushToTalk();
        UpdateKeyboardEntry();
        // Space sends text through the same command path, without touching audio.
        if (!typing && Keyboard.current != null && Keyboard.current.spaceKey.wasPressedThisFrame)
            SendSimulatedCommand();

        // Stop only a failed SDK session; the AudioBuffer recorder stays alive.
        if (pauseRequested)
        {
            pauseRequested = false;
            PauseDictation();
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

    // The right trigger (F8) opens a command without the name; held, it keeps listening. A short buzz answers it.
    private void UpdatePushToTalk()
    {
        float now = Time.realtimeSinceStartup;
        Keyboard keys = Keyboard.current;
        if (OVRInput.GetDown(OVRInput.RawButton.RIndexTrigger) || (keys != null && keys.f8Key.wasPressedThisFrame))
            ListenWithoutName();
        else if (triggerUntil >= now && (OVRInput.Get(OVRInput.RawButton.RIndexTrigger) || (keys != null && keys.f8Key.isPressed)))
            triggerUntil = Mathf.Max(triggerUntil, now + 1f);
        if (buzzUntil >= 0f && now >= buzzUntil)
        {
            buzzUntil = -1f;
            OVRInput.SetControllerVibration(0f, 0f, OVRInput.Controller.RTouch);
        }
    }

    // What the user says next is a command without "Leon" (the right trigger, F8, or a test).
    public void ListenWithoutName()
    {
        triggerUntil = Time.realtimeSinceStartup + Mathf.Max(1f, triggerListenSeconds);
        SetCommandText("Listening: say your command (no need to say Leon).");
        Log("push_to_talk", string.Empty);
        OVRInput.SetControllerVibration(.5f, .4f, OVRInput.Controller.RTouch);
        buzzUntil = Time.realtimeSinceStartup + .12f;
    }

    private void PauseDictation()
    {
        if (dictation == null || !dictation.isActiveAndEnabled)
            return;
        DisableMultiPhrase();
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

    private void DisableMultiPhrase()
    {
        var configuration = dictation != null ? dictation.RuntimeDictationConfiguration : null;
        if (configuration?.dictationConfiguration != null)
            configuration.dictationConfiguration.multiPhrase = false;
    }

    private void SetCommandText(string text)
    {
        if (commandText != null)
            commandText.text = text;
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
        registeredSceneVision.ClarificationRequested += OnClarificationRequested;
        if (!string.IsNullOrWhiteSpace(registeredSceneVision.LastTaskStatus))
            SetTaskFeedback(registeredSceneVision.LastTaskStatus);
    }

    private void UnregisterTaskFeedback()
    {
        if (registeredSceneVision != null)
        {
            registeredSceneVision.TaskStatusChanged -= SetTaskFeedback;
            registeredSceneVision.ClarificationRequested -= OnClarificationRequested;
        }
        registeredSceneVision = null;
    }

    private void OnClarificationRequested(string question)
    {
        // Speech heard before the question must not become an unaddressed answer.
        CancelPendingSpeech();
        SetVoiceStatus("Waiting for clarification - type or speak your answer");
    }

    private void CaptureSpeechContext()
    {
        if (speechContextCaptured) return;
        speechContextCaptured = true;
        speechBeganDuringClarification = sceneVision != null && sceneVision.AwaitsReply;
        speechByTrigger = Time.realtimeSinceStartup <= triggerUntil;
        // What the finger shows from just before now may be what the words are about.
        if (sceneVision != null && activeInput == CommandInput.VoiceAndGesture)
            sceneVision.NoteSpeechStarted();
    }

    // Words are being heard, transcribed or waiting to be sent.
    private bool SpeechInProgress =>
        (whisper != null && whisper.isActiveAndEnabled && (whisper.IsSpeaking || whisper.IsTranscribing)) ||
        awaitingFinalTranscription || pendingVoiceCommand.Length > 0 || commandFlushRoutine != null;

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
                ownsDictationSession = true;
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
        CaptureSpeechContext();
        text = text.Trim();
        if (text == pendingPartialTranscription)
            return;
        pendingPartialTranscription = text;
        awaitingFinalTranscription = true;
        lastSpeechTextTime = Time.realtimeSinceStartup;
        SetCommandText("Hearing: " + MergeTranscription(pendingVoiceCommand, text));
        RestartCommandFlushTimer();
        // A partial can revise away "Leon". Only final text can authorize a task.
    }

    private void OnFullTranscription(string text)
    {
        if (!ready || !isActiveAndEnabled || string.IsNullOrWhiteSpace(text))
            return;
        CaptureSpeechContext();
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
        SetCommandText("Hearing: " + pendingVoiceCommand);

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
        yield return new WaitForSecondsRealtime(Mathf.Max(0.05f,
            speechEngine == SpeechEngine.Whisper ? whisperJoinDelay : commandSilenceDelay));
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
                SetCommandText("Ignored incomplete speech. Say Leon + command.");
                commandFlushRoutine = null;
                yield break;
            }
            yield return new WaitForSecondsRealtime(0.1f);
        }
        string transcription = pendingVoiceCommand.Trim();
        bool clarificationReply = speechBeganDuringClarification &&
            sceneVision != null && sceneVision.AwaitsReply;
        // The right trigger stands in for the name (pressed before or while speaking); so does "stop" while the drone
        // works, as a stare or a raised palm needs no name either.
        bool byTrigger = speechByTrigger || Time.realtimeSinceStartup <= triggerUntil;
        bool stop = sceneVision != null && sceneVision.Stoppable && SceneVision.IsStopRequest(transcription);
        ClearSpeechBuffer();
        commandFlushRoutine = null;
        if (string.IsNullOrWhiteSpace(transcription))
            yield break;
        if (!TryResolveSpokenCommand(transcription, clarificationReply || byTrigger || stop, out string command))
        {
            SetCommandText("Ignored (say Leon first): " + transcription);
            // Keep what was heard, so missed wake words and split sentences can be diagnosed later.
            Debug.Log("[VoiceManager] Speech ignored: no addressed Leon wake word. Heard: \"" + transcription + "\"");
            Log("speech_ignored", transcription);
            yield break;
        }
        if (string.IsNullOrWhiteSpace(command))
        {
            SetCommandText(byTrigger ? "Listening: say your command." : "Leon heard. Say Leon followed by a command.");
            yield break;
        }
        if (byTrigger)
            triggerUntil = -1f;
        ForwardCommand(command, stop ? "Voice stop" : clarificationReply ? "Voice clarification"
            : byTrigger && !TryExtractWakeCommand(transcription, out _) ? "Voice (trigger)" : "Voice (Leon)");
    }

    // The words after the name; withoutName (a reply, the trigger, or "stop"): all the words when the name is missing.
    private static bool TryResolveSpokenCommand(string text, bool withoutName, out string command)
    {
        if (TryExtractWakeCommand(text, out command))
            return true;
        command = withoutName ? (text ?? string.Empty).Trim() : string.Empty;
        return withoutName && command.Length > 0;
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
        speechContextCaptured = false;
        speechBeganDuringClarification = false;
        speechByTrigger = false;
    }

    private void CancelPendingSpeech()
    {
        if (commandFlushRoutine != null)
            StopCoroutine(commandFlushRoutine);
        commandFlushRoutine = null;
        ClearSpeechBuffer();
        whisperSegmentsToDiscard = whisperSegmentsInFlight;
    }

    private void OnRequestComplete(VoiceServiceRequest request)
    {
        // Delay activation until SDK cleanup has finished. StartListening skips
        // an active multiPhrase session and resumes only if it actually ended.
        if (consecutiveErrors < MaxConsecutiveErrors)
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
            if (automaticResumeTime >= 0f || (!ready && consecutiveErrors >= MaxConsecutiveErrors))
                return;
            ready = false;
            activationRequested = false;
            pauseRequested = true;
            consecutiveErrors = 0;
            DisableMultiPhrase();
            float delay = Mathf.Max(1f, timeoutRetryDelay);
            automaticResumeTime = Time.realtimeSinceStartup + delay;
            SetVoiceStatus("Speech timeout - retrying in " + delay.ToString("0") + "s");
            Debug.LogWarning("[VoiceManager] Speech request timed out. Retrying in " + delay.ToString("0") +
                "s without resetting the microphone. If this repeats, check the Wit service connection.");
            return;
        }
        consecutiveErrors++;
        if (consecutiveErrors >= MaxConsecutiveErrors)
        {
            ready = false;
            activationRequested = false;
            pauseRequested = true;
            automaticResumeTime = -1f;
            DisableMultiPhrase();
            SetVoiceStatus("Voice paused: " + error);
            Debug.LogError("[VoiceManager] Voice retries stopped after " + MaxConsecutiveErrors + " errors. Last error: " + error + " - " + message +
                ". Space simulation still works; use Resume Voice after fixing the cause.");
            return;
        }
        Restart();
    }

    public void Restart()
    {
        if (!isActiveAndEnabled || !ready)
            return;
        if (speechEngine == SpeechEngine.Whisper)
        {
            // Reconnects to (or restarts) the Whisper server and reopens the microphone.
            if (whisper != null)
                whisper.Restart();
            return;
        }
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
        // In the study, commands count only while the participant is on one, not on a panel between them.
        if (study != null && study.isActiveAndEnabled && !study.AcceptsCommands)
        {
            SetCommandText("Not now (finish the panel first): " + text);
            Debug.Log("[VoiceManager] Ignored outside a study command. " + source + ": " + text);
            Log("not_now", source + ": " + text);
            return;
        }
        SetCommandText(source + ": " + text);
        Debug.Log("[VoiceManager] " + source + ": " + text);
        Log("command", source + ": " + text);
        if (sceneVision != null)
            sceneVision.FindObject(text);
        else
        {
            SetTaskFeedback("Task cannot start: SceneVision is not assigned.\nObject: unresolved\nDestination: unresolved");
            Debug.LogError("[VoiceManager] SceneVision is not assigned.");
        }
    }

    private void UpdateKeyboardEntry()
    {
        Keyboard keys = Keyboard.current;
        if (keys != textKeyboard)
        {
            if (textKeyboard != null)
                textKeyboard.onTextInput -= OnTextInput;
            textKeyboard = keys;
            if (textKeyboard != null)
                textKeyboard.onTextInput += OnTextInput;
        }
        // Open the box automatically when the robot asks a question.
        bool clarifying = sceneVision != null && sceneVision.IsAwaitingClarification;
        if (clarifying && !wasClarifying)
            OpenTyping();
        wasClarifying = clarifying;
        if (keys == null)
            return;
        bool enter = keys.enterKey.wasPressedThisFrame || keys.numpadEnterKey.wasPressedThisFrame;
        if (!typing)
        {
            if (enter)
                OpenTyping();
            RefreshInputText();
            return;
        }
        if (keys.escapeKey.wasPressedThisFrame)
            CloseTyping();
        else if (enter)
            SubmitTyping();
        else
        {
            if (keys.backspaceKey.isPressed && typedText.Length > 0 && Time.unscaledTime >= nextBackspaceTime)
            {
                typedText = typedText.Substring(0, typedText.Length - 1);
                nextBackspaceTime = Time.unscaledTime + (keys.backspaceKey.wasPressedThisFrame ? 0.4f : 0.05f);
            }
            if (keys.ctrlKey.isPressed && keys.vKey.wasPressedThisFrame)
                AppendTyped(GUIUtility.systemCopyBuffer);
        }
        RefreshInputText();
    }

    private void OnTextInput(char character)
    {
        if (typing && !char.IsControl(character))
            AppendTyped(character.ToString());
    }

    private void AppendTyped(string text)
    {
        if (string.IsNullOrEmpty(text))
            return;
        text = text.Replace('\r', ' ').Replace('\n', ' ');
        typedText = (typedText + text).Substring(0, Mathf.Min(MaxTypedLength, typedText.Length + text.Length));
    }

    private void OpenTyping()
    {
        // A question arriving while the box is open must not wipe what is being typed.
        if (typing)
            return;
        typing = true;
        KeyboardCaptured = true;
        typedText = string.Empty;
        if (Keyboard.current != null)
            Keyboard.current.SetIMEEnabled(true);
    }

    private void CloseTyping()
    {
        typing = false;
        KeyboardCaptured = false;
        typedText = string.Empty;
        if (Keyboard.current != null)
            Keyboard.current.SetIMEEnabled(false);
    }

    private void SubmitTyping()
    {
        string text = typedText.Trim();
        bool clarifying = sceneVision != null && sceneVision.IsAwaitingClarification;
        // Stay open for the next command or reply; Esc frees the keys for manual flight and the Space test.
        typedText = string.Empty;
        if (text.Length == 0)
            return;
        // Typing already addresses the robot; accept an optional "Leon," prefix.
        Match wake = WakeWordPattern.Match(text);
        if (wake.Success && wake.Groups[1].Value.Trim().Length > 0)
            text = wake.Groups[1].Value.Trim();
        CancelPendingSpeech();
        ForwardCommand(text, clarifying ? "Keyboard clarification" : "Keyboard");
    }

    private void RefreshInputText()
    {
        if (inputText == null)
            return;
        if (!typing)
        {
            inputText.text = "Enter: type a command or reply.  Space: manual test";
            inputText.color = new Color(1f, 1f, 1f, 0.55f);
            inputBackground.color = new Color(1f, 1f, 1f, 0.06f);
            return;
        }
        string shown = typedText.Length > VisibleTypedLength
            ? "..." + typedText.Substring(typedText.Length - VisibleTypedLength) : typedText;
        bool caret = Mathf.Repeat(Time.unscaledTime, 1f) < 0.5f;
        inputText.text = typedText.Length == 0
            ? (caret ? "|" : " ") + " Type here, Enter to send, Esc for drone keys"
            : "> " + shown + (caret ? "|" : " ");
        inputText.color = typedText.Length == 0 ? new Color(1f, 1f, 1f, 0.55f) : Color.white;
        inputBackground.color = new Color(0.25f, 0.6f, 1f, 0.25f);
    }

    [ContextMenu("Resume Voice (no audio reset)")]
    public void ForceReset()
    {
        if (!Application.isPlaying || (activeInput != CommandInput.Voice && activeInput != CommandInput.VoiceAndGesture))
            return;
        CancelPendingSpeech();
        consecutiveErrors = 0;
        automaticResumeTime = -1f;
        pauseRequested = false;
        if (!ready)
        {
            if (speechEngine == SpeechEngine.Whisper)
                SetupWhisper();
            else
                SetupVoice();
        }
        else
            Restart();
    }

    private void RefreshVoiceFeedback()
    {
        if (showVoiceUI && voiceCanvas == null)
            CreateVoiceUI();
        ConfigureVoiceUI();
        if (activeInput == CommandInput.AskAtStart)
        {
            SetVoiceStatus("Choose a condition to begin");
            return;
        }
        // With voice as well, the line shows the microphone, except while the drone waits for a box to be shown.
        if (activeInput == CommandInput.Gesture || (activeInput == CommandInput.VoiceAndGesture && sceneVision != null &&
            sceneVision.AwaitsReply && !sceneVision.IsAwaitingClarification))
        {
            // Green while hands are tracked, as while the microphone listens.
            bool handsSeen = handGestures != null && handGestures.isActiveAndEnabled && handGestures.AnyHandTracked;
            SetVoiceStatus(sceneVision != null && sceneVision.UsesGestures ? sceneVision.GestureStatus
                : "Gestures unavailable: SceneVision is not assigned", handsSeen);
            return;
        }
        if (sceneVision != null && sceneVision.IsAwaitingClarification)
        {
            SetVoiceStatus("Waiting for clarification - type or speak your answer");
            return;
        }
        if (speechEngine == SpeechEngine.Whisper)
        {
            if (whisper == null)
                return;
            if (!whisper.IsListening)
                SetVoiceStatus(whisper.Status);
            else if (whisper.IsSpeaking)
                SetVoiceStatus("Hearing...", true);
            else if (whisper.IsTranscribing)
                SetVoiceStatus("Transcribing (Whisper)...");
            else if (Time.realtimeSinceStartup <= triggerUntil)
                SetVoiceStatus("Speak now (no need to say Leon) " + LevelMeter(whisper.InputLevel, whisper.SpeechLevel), true);
            else
                SetVoiceStatus("Listening: " + ShortDeviceName(whisper.MicrophoneInUse) + " " +
                    LevelMeter(whisper.InputLevel, whisper.SpeechLevel), true);
            return;
        }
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

    // "Headset Microphone (Oculus Virtual Audio Device)" -> "Headset Microphone".
    private static string ShortDeviceName(string device)
    {
        int detail = device.IndexOf(" (", System.StringComparison.Ordinal);
        return detail > 0 ? device.Substring(0, detail) : device;
    }

    // How loud the microphone hears, as a bar that is half full at the level that counts as speech: one that does
    // not move while the user talks means the wrong microphone.
    private static string LevelMeter(float level, float speech)
    {
        int filled = speech > 0f ? Mathf.Clamp(Mathf.RoundToInt(level / speech * 4f), 0, 8) : 0;
        return "[" + new string('|', filled) + new string('.', 8 - filled) + "]";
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
        voicePanel.anchoredPosition = PanelScreenOffset;
        voicePanel.sizeDelta = new Vector2(PanelWidth, PanelHeight);
        Image background = panelObject.GetComponent<Image>();
        background.color = new Color(0.03f, 0.05f, 0.08f, 0.85f);
        background.raycastTarget = false;

        Font font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        statusText = CreateFeedbackText("Status", font, 26, new Vector2(16f, -12f), new Vector2(TaskTextWidth, 38f));
        commandText = CreateFeedbackText("Command", font, 23, new Vector2(16f, -54f), new Vector2(TaskTextWidth, 84f));
        commandText.text = "Say Leon + command, or type it below.";
        taskText = CreateFeedbackText("Task", font, 20, new Vector2(16f, -146f), new Vector2(TaskTextWidth, TaskTextHeight));
        taskText.text = taskFeedback;

        // Input row pinned to the panel bottom, so it follows the clarifying height.
        GameObject inputObject = new GameObject("Keyboard Input", typeof(RectTransform), typeof(Image));
        inputObject.layer = canvasObject.layer;
        RectTransform inputRect = inputObject.GetComponent<RectTransform>();
        inputRect.SetParent(voicePanel, false);
        inputRect.anchorMin = inputRect.anchorMax = inputRect.pivot = Vector2.zero;
        inputRect.anchoredPosition = new Vector2(12f, 10f);
        inputRect.sizeDelta = new Vector2(TaskTextWidth + 8f, InputHeight);
        inputBackground = inputObject.GetComponent<Image>();
        inputBackground.raycastTarget = false;
        inputText = CreateFeedbackText("Input Text", font, 20, Vector2.zero, new Vector2(TaskTextWidth, InputHeight - 6f));
        inputText.rectTransform.SetParent(inputRect, false);
        inputText.rectTransform.anchoredPosition = new Vector2(8f, -7f);
        inputText.horizontalOverflow = HorizontalWrapMode.Overflow;
        RefreshInputText();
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
        // A 160-character question, its heading and reply hint need more room than normal task status.
        bool clarifying = sceneVision != null && sceneVision.IsAwaitingClarification;
        voicePanel.sizeDelta = new Vector2(PanelWidth, clarifying ? PanelHeightClarifying : PanelHeight);
        if (taskText != null)
            taskText.rectTransform.sizeDelta = new Vector2(TaskTextWidth, clarifying ? TaskTextHeightClarifying : TaskTextHeight);
        bool headset = XRSettings.enabled && XRSettings.isDeviceActive;
        if (headset && uiInHeadset)
            voiceCanvas.GetComponent<RectTransform>().sizeDelta = voicePanel.sizeDelta;
        if (headset == uiInHeadset)
            return;

        if (headset)
        {
            if (!AttachUIToHeadset())
                return;
        }
        else
            AttachUIToScreen();
        uiInHeadset = headset;
    }

    private bool AttachUIToHeadset()
    {
        Camera camera = sceneVision != null ? sceneVision.captureCamera : null;
        if (camera == null)
            camera = Camera.main;
        if (camera == null)
            return false;
        // Overlay canvases are not visible in VR. Pin the panel to the wall anchor (move or scale the anchor to
        // adjust it); without one, follow the headset camera.
        if (headsetAnchor == null)
        {
            GameObject found = GameObject.Find(HeadsetAnchorName);
            headsetAnchor = found != null ? found.transform : null;
        }
        voiceCanvas.renderMode = RenderMode.WorldSpace;
        voiceCanvas.worldCamera = camera;
        voiceCanvas.transform.SetParent(headsetAnchor != null ? headsetAnchor : camera.transform, false);
        RectTransform rect = voiceCanvas.GetComponent<RectTransform>();
        rect.sizeDelta = voicePanel.sizeDelta;
        rect.localScale = Vector3.one * 0.001f;
        rect.localRotation = Quaternion.identity;
        // On the wall the top edge stays put while the clarifying panel grows downward.
        rect.pivot = headsetAnchor != null ? new Vector2(0.5f, 1f) : new Vector2(0.5f, 0.5f);
        rect.localPosition = headsetAnchor != null ? Vector3.zero : new Vector3(-0.25f, 0.35f, 1.2f);
        voicePanel.anchoredPosition = Vector2.zero;
        return true;
    }

    private void AttachUIToScreen()
    {
        voiceCanvas.transform.SetParent(transform, false);
        voiceCanvas.transform.localScale = Vector3.one;
        voiceCanvas.GetComponent<RectTransform>().pivot = new Vector2(0.5f, 0.5f);
        voiceCanvas.renderMode = RenderMode.ScreenSpaceOverlay;
        voiceCanvas.worldCamera = null;
        voicePanel.anchoredPosition = PanelScreenOffset;
    }

    private void OnDestroy()
    {
        if (voiceCanvas != null)
            Destroy(voiceCanvas.gameObject);
    }

    private void OnDisable()
    {
        if (textKeyboard != null)
            textKeyboard.onTextInput -= OnTextInput;
        textKeyboard = null;
        CloseTyping();
        UnregisterEvents();
        UnregisterTaskFeedback();
        if (handGestures != null)
        {
            handGestures.Recognized -= OnGestureRecognized;
            handGestures.PointerAlwaysShown = false;
            handGestures.enabled = false;
        }
        if (sceneVision != null)
        {
            sceneVision.SetGestureInput(null);
            sceneVision.UserSpeaking = false;
        }
        triggerUntil = -1f;
        if (buzzUntil >= 0f)
            OVRInput.SetControllerVibration(0f, 0f, OVRInput.Controller.RTouch);
        buzzUntil = -1f;
        // Hand the dictation back as the menu or gesture mode found it, for a switch to voice.
        if (dictationTurnedOff && dictation != null)
            dictation.enabled = true;
        dictationTurnedOff = false;
        if (whisper != null)
        {
            whisper.SpeechStarted -= OnWhisperSpeechStarted;
            whisper.Transcribed -= OnWhisperTranscribed;
            whisper.enabled = false;
        }
        whisperSegmentsInFlight = whisperSegmentsToDiscard = 0;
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
