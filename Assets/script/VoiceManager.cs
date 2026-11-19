using System.Collections;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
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

public partial class VoiceManager : MonoBehaviour
{
    public AppDictationExperience dictation;
    public SceneVision sceneVision;

    public enum CommandInput { Voice, Gesture, AskAtStart, VoiceAndGesture }
    [Header("Command input")]
    [Tooltip("Ask At Start: the user study (UserStudy): a menu in front of the user chooses Voice, Gesture or Voice And " +
        "Gesture (touch a button, click it, or press 1 / 2 / 3) and counts the commands of each condition. Voice: hold a " +
        "trigger and speak (see Push To Talk). Gesture: point at a toy, then at a box, holding the finger still (hand " +
        "tracking, no microphone). " +
        "Voice And Gesture: both, and what the finger shows while the user speaks stands for \"this\" and \"there\". " +
        "Typing and the Space test work in every mode. Can be switched in Play mode.")]
    [SerializeField] private CommandInput commandInput = CommandInput.AskAtStart;
    [Tooltip("Reads the hands: gestures in the gesture modes, and fingertips pressing the study's buttons in every mode; " +
        "added at runtime when empty.")]
    [SerializeField] private HandGestureInput handGestures;
    // The running study (Ask At Start), which decides when commands count; and the scene's UserStudy, wherever it is,
    // whose strategies (microphone always open, view captured at release) apply in every mode.
    private UserStudy study, strategies;
    private bool strategiesSearched;
    private CommandInput activeInput;
    private bool dictationTurnedOff;
    // Commands, ignored speech and the like, for the study's log.
    public event System.Action<string, string> InteractionLogged;
    // A press of the trigger found the microphone silent (true), or a later one brought sound again (false): over Link
    // the headset microphone at times sends only silence after the headset slept, until it is taken off and put on again.
    public event System.Action<bool> MicrophoneTrouble;
    private bool microphoneTrouble;
    // The microphone is reopened then (realtime), and why: the headset was put on, or a press brought no sound.
    private float reopenMicrophoneAt = -1f;
    private string reopenReason = string.Empty;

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
    [Tooltip("Hold the trigger of either controller (F8 on the keyboard) while speaking and let go when done: only what " +
        "is said meanwhile is heard, as a command or an answer, without the name. A trigger pressed while its ray is on " +
        "a panel's button presses the button instead. Off: the microphone always listens and a command starts with " +
        "\"Leon\"; the right trigger then opens one command without the name.")]
    [SerializeField] private bool holdToTalk = true;
    [Tooltip("Without Hold To Talk: after the right trigger (F8), what the user says next, beginning within this many " +
        "seconds or while the trigger is held, is taken as a command, as after \"Leon\".")]
    [SerializeField] private float triggerListenSeconds = 8f;
    private float triggerUntil = -1f, buzzUntil = -1f, talkStartedAt, talkSeconds;
    // talkRefused: the trigger was pressed while the drone does not listen (the correction study's "correct afterwards");
    // that press stays unheard until it is let go.
    private bool speechByTrigger, talkHeld, talkRefused;
    private OVRInput.Controller talkControllers, buzzing;
    private PanelPointers pointers;
    private static readonly OVRInput.Controller[] TalkControllers = { OVRInput.Controller.LTouch, OVRInput.Controller.RTouch };
    // Why the next utterance needs no name: "trigger", or "Leon" said on its own.
    private string listenReason = "trigger";

    [Header("Wit.ai dictation (Speech Engine: Wit Ai)")]
    [Tooltip("Pause before the microphone listens again after a phrase or an error, in seconds.")]
    [SerializeField] private float restartDelay = 1.0f;
    [Tooltip("Silence after the last recognised words before the command is sent. Too short splits a sentence at a " +
        "thinking pause; the second half then has no wake word and is ignored.")]
    [SerializeField] private float commandSilenceDelay = 1.2f;
    [Tooltip("How long the microphone and Wit may take to get ready, in seconds.")]
    [SerializeField] private float initializationTimeout = 15f;
    [Tooltip("A Wit request gives up after this long; with either engine, so does speech whose words never arrive, in seconds.")]
    [SerializeField] private float requestTimeoutSeconds = 30f;
    [Tooltip("After a Wit timeout, wait this long before listening again, in seconds.")]
    [SerializeField] private float timeoutRetryDelay = 5f;
    [Tooltip("How often \"Listening...\" is written to the Console while Wit listens, in seconds.")]
    [SerializeField] private float listeningLogInterval = 5f;

    [Header("Voice feedback")]
    [Tooltip("The status panel (microphone, what was heard, the task) on the wall in the headset, top left on a flat screen.")]
    [SerializeField] private bool showVoiceUI = true;
    [Tooltip("In the headset the panel is pinned here by its top centre; panel pixels are 1 mm times the anchor's " +
        "scale. Found by name when empty; without it the panel follows the headset.")]
    [SerializeField] private Transform headsetAnchor;
    private const string HeadsetAnchorName = "Voice Panel Anchor";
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
    // "Leon" as Léon, Leone, Lyon, Lion, Leo, Lean, Lian or "Lee on"; accept those at the start of an utterance too,
    // also after a greeting or a filler ("um, Leon, ...").
    private static readonly Regex WakeWordPattern = new Regex(
        @"^\s*(?:(?:hey|hi|hello|okay|ok|um+|uh+|erm?|ah+|oh|so|and|well|你好|嗨|嗯|呃)[\s,，.!！:：…-]+)*" +
        @"(?:Leon|Léon|Leone|Lyon|Lion|Leo|Lean|Lian|Lee\s+on)(?![a-z0-9_])[\s,，.!！?？:：;；-]*(.*)$",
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
    private SceneVision.SpokenView spokenView;
    private bool previousSpeechPendingAtPress;
    private string speechTrialTraceId = string.Empty, discardedSpeechTrialTraceId = string.Empty;
    private string discardedSpeechDisposition = "discarded-before-clarification";
    private bool speechTraceOriginCaptured;
    private bool speechBeganDuringClarification;
    // The sentence being spoken stopped the drone as it began ("stop, ..."): its final text is what follows the stop.
    private bool stoppedWhileSpeaking;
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
    private string taskFeedback = "Task: waiting for a command\nObject: -\nDestination: -";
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
    // A questionnaire owns the triggers and keyboard until its submit press has been released.
    private bool questionnaireInputPaused, typingBeforeQuestionnaire;
    private bool QuestionnaireInputBlocked =>
        microphoneCheckActive || (study != null && study.isActiveAndEnabled &&
            (study.QuestionnaireActive || study.ParticipantSetupActive || study.MicrophoneCheckActive)) || questionnaireInputPaused;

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
            OVRManager.HMDMounted -= OnHeadsetPutOn;
            OVRManager.HMDMounted += OnHeadsetPutOn;
            OVRManager.HMDUnmounted -= OnMicrophoneCheckHeadsetRemoved;
            OVRManager.HMDUnmounted += OnMicrophoneCheckHeadsetRemoved;
            CreateVoiceUI();
            activeInput = commandInput;
            // The drone's hints say how to talk.
            if (sceneVision != null)
                sceneVision.HoldToTalk = holdToTalk;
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
            // Where the finger's beam chooses toys, the controllers' beams show only on the panels.
            pointers.ControllerRayOnPanelsOnly = gestures;
            if (gestures)
                SetupGestures(commandInput == CommandInput.VoiceAndGesture);
            if (commandInput == CommandInput.Gesture)
                TurnOffSpeech();
            else if (speechEngine == SpeechEngine.Whisper)
                SetupWhisper();
            else
                SetupVoice();
            if (commandInput == CommandInput.Voice)
                SetCommandText(holdToTalk ? "Hold a trigger and say your command; let go when you are done."
                    : "Say Leon + your command, or press the right trigger and speak.");
        }
    }

    private string TalkHint => holdToTalk ? "Hold a trigger and say the command" : "Say Leon + command";

    private UserStudy Strategies
    {
        get
        {
            if (strategies == null && (study != null || !strategiesSearched))
            {
                strategiesSearched = true;
                strategies = study != null ? study : FindStudy(false);
            }
            return strategies;
        }
    }

    // The study's strategy: the microphone opens at the start and stays open, muted except while a trigger is held
    // (Whisper with hold to talk only).
    private bool MicrophoneAlwaysOpen => holdToTalk && speechEngine == SpeechEngine.Whisper && Strategies != null &&
        Strategies.microphoneAlwaysOpen;

    // This object's UserStudy, else the scene's; with add, a new one when there is none.
    private UserStudy FindStudy(bool add)
    {
        UserStudy found = GetComponent<UserStudy>();
        if (found == null)
            found = FindFirstObjectByType<UserStudy>();
        if (found == null && add)
            found = gameObject.AddComponent<UserStudy>();
        return found;
    }

    // Quieter than this all through a press of a second or more: the microphone gives no sound at all, not soft speech
    // (speech reaches 0.01 and more; a dead Link headset microphone stays near 0.00001).
    private const float SilentMicrophoneLevel = .002f;

    // After a press without words: whether the microphone heard anything at all. Over Link the headset microphone sends
    // only silence at times once the headset has slept (taken off for a while), even with the microphone opened anew;
    // taking the headset off for a second and putting it on again brings the sound back (seen in the logs every time).
    // The microphone is reopened as well, and the study shows the participant what to do.
    private string NoWordsHeard()
    {
        if (whisper == null || talkSeconds < 1f || whisper.TalkPeak >= SilentMicrophoneLevel)
            return "No words heard. " + TalkHint + ".";
        string microphone = ShortDeviceName(whisper.MicrophoneInUse);
        Log("microphone_silent", microphone + ", peak " + whisper.TalkPeak.ToString("0.00000", System.Globalization.CultureInfo.InvariantCulture) +
            ", idle " + whisper.IdleLevel.ToString("0.00000", System.Globalization.CultureInfo.InvariantCulture));
        ScheduleMicrophoneReopen("no sound in a press", 0f);
        SetMicrophoneTrouble(true);
        return "No sound from the " + microphone + ": lift the headset off your face for a second, put it back on, then try again.";
    }

    // The headset was put on (again): its microphone over Link may have gone silent while it slept, so it is opened anew
    // once the headset is awake (the study's strategy Reopen Microphone When Put On; on without a study).
    private void OnHeadsetPutOn()
    {
        if (microphoneCheckActive)
            InvalidateMicrophoneCheck("The headset was put on. Test the microphone again after it wakes.");
        if (Strategies == null || Strategies.reopenMicrophoneWhenPutOn)
            ScheduleMicrophoneReopen("headset put on", 1.5f);
    }

    private void ScheduleMicrophoneReopen(string reason, float delay)
    {
        reopenReason = reason;
        reopenMicrophoneAt = Time.realtimeSinceStartup + delay;
    }

    // Not while a trigger is held: that would cut the words being said.
    private void UpdateMicrophoneReopen()
    {
        if (reopenMicrophoneAt < 0f || Time.realtimeSinceStartup < reopenMicrophoneAt || talkHeld || MicrophoneCheckRecording)
            return;
        reopenMicrophoneAt = -1f;
        if (speechEngine != SpeechEngine.Whisper || whisper == null || !whisper.isActiveAndEnabled || !whisper.IsListening)
            return;
        whisper.ReopenMicrophone();
        Debug.Log("[VoiceManager] Microphone opened anew: " + reopenReason);
        Log("microphone_reopened", reopenReason);
    }

    private void SetMicrophoneTrouble(bool trouble)
    {
        if (microphoneTrouble == trouble)
            return;
        microphoneTrouble = trouble;
        if (!trouble && whisper != null)
            Log("microphone_ok", ShortDeviceName(whisper.MicrophoneInUse) + ", peak " +
                whisper.TalkPeak.ToString("0.00000", System.Globalization.CultureInfo.InvariantCulture) + ", idle " +
                whisper.IdleLevel.ToString("0.00000", System.Globalization.CultureInfo.InvariantCulture));
        try { MicrophoneTrouble?.Invoke(trouble); }
        catch (System.Exception exception) { Debug.LogException(exception, this); }
    }

    // Before a condition is chosen: neither the microphone nor gestures give commands. The hands only press the
    // study's buttons.
    private void ShowStudyMenu()
    {
        if (study == null)
            study = FindStudy(true);
        strategies = study;
        TurnOffSpeech();
        EnableHandGestures();
        handGestures.PointerAlwaysShown = false;
        pointers.ControllerRayOnPanelsOnly = false;
        // A failing menu must not leave this component half set up.
        try { study.ShowMenu(this, sceneVision, handGestures); }
        catch (System.Exception exception) { Debug.LogException(exception, this); }
        SetCommandText("Choose Debug or Experiment on the panel (keys 1 / 2).");
    }

    // Update restarts this component in the new mode.
    public void SetCommandInput(CommandInput input)
    {
        commandInput = input;
        Debug.Log("[VoiceManager] Command input: " + input);
    }

    // Study page boundaries discard the previous utterance without reopening the microphone.
    // Use after completing/aborting the robot task; an active stopped task must not resume here.
    public void DiscardStudySpeech()
    {
        CancelPendingSpeech("discarded-before-study-context-change");
        stoppedWhileSpeaking = false;
        previousSpeechPendingAtPress = false;
        triggerUntil = -1f;
        talkHeld = talkRefused = false;
        talkControllers = OVRInput.Controller.None;
        StopBuzz();
        if (whisper != null)
            whisper.Talking = false;
        if (sceneVision != null)
        {
            sceneVision.UserSpeaking = false;
            RobotTaskRunner robot = sceneVision.robotMove;
            if (robot == null || (!robot.IsBusy && !robot.IsAwaitingCorrection))
                sceneVision.NoteTalkReleased(false);
        }
        // The trigger that pressed a page button stays unavailable for speech until released.
        microphoneRecoveryNeedsRelease = true;
        CloseTyping();
    }

    private void Log(string kind, string detail)
    {
        try { InteractionLogged?.Invoke(kind, detail); }
        catch (System.Exception exception) { Debug.LogException(exception, this); }
    }

    // No commands by voice (the menu, the gesture condition). With the microphone always open it stays open, muted, so
    // the next condition with voice needs no reconnecting; otherwise it closes.
    private void TurnOffSpeech()
    {
        if (dictation != null && dictation.enabled)
        {
            dictation.enabled = false;
            dictationTurnedOff = true;
        }
        if (MicrophoneAlwaysOpen)
        {
            KeepMicrophoneOpen();
            return;
        }
        if (whisper == null)
            whisper = GetComponent<WhisperSpeechInput>();
        if (whisper != null)
            whisper.enabled = false;
    }

    // Opens the microphone once (Whisper, muted until a trigger is held); later calls change nothing.
    private void KeepMicrophoneOpen()
    {
        if (whisper == null)
            whisper = GetComponent<WhisperSpeechInput>();
        if (whisper == null)
            whisper = gameObject.AddComponent<WhisperSpeechInput>();
        whisper.PushToTalk = true;
        whisper.MuteUnlessTalking = true;
        if (!talkHeld)
            whisper.Talking = false;
        if (!whisper.enabled)
            whisper.enabled = true;
    }

    // The microphone strategy as set now, also when switched in Play mode: kept open (and muted) in every mode, or
    // closed where nothing is said, as before.
    private void UpdateMicrophone()
    {
        if (speechEngine != SpeechEngine.Whisper)
            return;
        bool alwaysOpen = MicrophoneAlwaysOpen;
        if (whisper != null)
            whisper.MuteUnlessTalking = alwaysOpen;
        bool speaking = activeInput == CommandInput.Voice || activeInput == CommandInput.VoiceAndGesture;
        if (alwaysOpen && (whisper == null || !whisper.enabled))
            KeepMicrophoneOpen();
        else if (!alwaysOpen && !speaking && whisper != null && whisper.enabled)
            whisper.enabled = false;
    }

    // The hands, and the rays of the controllers and hands that press the study's panels from afar.
    private void EnableHandGestures()
    {
        if (handGestures == null)
            handGestures = GetComponent<HandGestureInput>();
        if (handGestures == null)
            handGestures = gameObject.AddComponent<HandGestureInput>();
        handGestures.TrackingStatusChanged -= OnTrackingStatusChanged;
        handGestures.TrackingStatusChanged += OnTrackingStatusChanged;
        handGestures.enabled = true;
        if (pointers == null)
            pointers = FindFirstObjectByType<PanelPointers>();
        if (pointers == null)
            pointers = gameObject.AddComponent<PanelPointers>();
    }

    private void OnTrackingStatusChanged(string detail) => Log("mixed_input_status", detail);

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
        // With the ray only (the study's Point With Ray Only), pointing goes with the words and chooses nothing itself.
        bool rayOnly = sceneVision != null && sceneVision.RayOnly;
        SetCommandText(!withSpeech ? "Point at a toy and hold, then at a box and hold."
            : holdToTalk ? (rayOnly ? "Hold a trigger and talk while you point." : "Hold a trigger and talk while you point, or point at a toy, then at a box.")
            : rayOnly ? "Say Leon + command and point while you speak." : "Say Leon + command and point while you speak, or point at a toy, then at a box.");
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
        whisper.PartialTranscribed -= OnWhisperPartial;
        whisper.CaptureRestarting -= OnMicrophoneCaptureRestarting;
        whisper.SpeechStarted += OnWhisperSpeechStarted;
        whisper.Transcribed += OnWhisperTranscribed;
        whisper.PartialTranscribed += OnWhisperPartial;
        whisper.CaptureRestarting += OnMicrophoneCaptureRestarting;
        stoppedWhileSpeaking = false;
        CancelPendingSpeech();
        whisperSegmentsInFlight = whisperSegmentsToDiscard = 0;
        whisper.PushToTalk = holdToTalk;
        whisper.MuteUnlessTalking = MicrophoneAlwaysOpen;
        whisper.Talking = false;
        // Already open (microphone always open): it stays as it is, with nothing to reconnect.
        whisper.enabled = true;
        ready = true;
    }

    private void OnWhisperSpeechStarted()
    {
        if (HandleMicrophoneCheckSpeechStarted()) return;
        whisperSegmentsInFlight++;
        if (QuestionnaireInputBlocked)
        {
            if (whisperSegmentsToDiscard == 0)
            {
                discardedSpeechTrialTraceId = InputTrialTraceId;
                discardedSpeechDisposition = "ignored-panel-input";
            }
            whisperSegmentsToDiscard++;
            return;
        }
        CaptureSpeechContext();
        awaitingFinalTranscription = true;
        lastSpeechTextTime = Time.realtimeSinceStartup;
        SetCommandText(string.IsNullOrEmpty(pendingVoiceCommand) ? "Hearing..." : "Hearing: " + pendingVoiceCommand + " ...");
    }

    // Whisper's quick guess at the words so far, while the user still speaks: shown at once, and a "stop" at its start
    // stops the drone at once, instead of after the whole sentence is transcribed (seconds later).
    private void OnWhisperPartial(string text)
    {
        if (HandleMicrophoneCheckPartial(text)) return;
        if (!ready || !isActiveAndEnabled || whisperSegmentsToDiscard > 0 || QuestionnaireInputBlocked)
            return;
        text = text.Trim();
        SetCommandText("Hearing: " + MergeTranscription(pendingVoiceCommand, text));
        if (stoppedWhileSpeaking || sceneVision == null || !sceneVision.StopsWhileSpeaking(text))
            return;
        stoppedWhileSpeaking = true;
        int discard = whisperSegmentsToDiscard;
        string originTrialTraceId = speechTrialTraceId;
        bool originCaptured = speechTraceOriginCaptured;
        SceneVision.SpokenView correctionView = TakeSpokenView();
        try
        {
            ForwardCommand("stop", "Voice stop (heard while speaking: \"" + text + "\")", false, text,
                originTrialTraceId, synthetic: true);
            // The stop's question drops earlier speech; this sentence may go on to say what to change.
            whisperSegmentsToDiscard = discard;
            speechTrialTraceId = originTrialTraceId;
            speechTraceOriginCaptured = originCaptured;
            if (ready && isActiveAndEnabled && !QuestionnaireInputBlocked)
            {
                spokenView = correctionView;
                correctionView = null;
            }
        }
        finally
        {
            correctionView?.Dispose();
        }
        SetCommandText("Hearing: " + text);
    }

    // Whisper returns a whole utterance at once; treat it like Wit's final transcription.
    private void OnWhisperTranscribed(string text)
    {
        if (HandleMicrophoneCheckFinal(text)) return;
        whisperSegmentsInFlight = Mathf.Max(0, whisperSegmentsInFlight - 1);
        if (whisperSegmentsToDiscard > 0)
        {
            // Speech that began before a clarification question must not become its answer.
            whisperSegmentsToDiscard--;
            if (!string.IsNullOrWhiteSpace(text))
                RecordUserInput(text, string.Empty, "Whisper final segment", true,
                    discardedSpeechDisposition, discardedSpeechTrialTraceId, textKind: "discarded-final-segment");
            if (whisperSegmentsToDiscard == 0) discardedSpeechTrialTraceId = string.Empty;
            return;
        }
        if (QuestionnaireInputBlocked)
        {
            if (!string.IsNullOrWhiteSpace(text))
                RecordUserInput(text, string.Empty, "Voice", true, "ignored-panel-input", speechTrialTraceId);
            ClearSpeechBuffer();
            return;
        }
        if (string.IsNullOrWhiteSpace(text))
        {
            awaitingFinalTranscription = whisperSegmentsInFlight > 0;
            if (!awaitingFinalTranscription && string.IsNullOrEmpty(pendingVoiceCommand) && commandFlushRoutine == null)
            {
                stoppedWhileSpeaking = false;
                ClearSpeechBuffer();
                // A press of the trigger with no words in it: say so, rather than leave "Listening" up.
                if (holdToTalk)
                    SetCommandText(NoWordsHeard());
                // A drone stopped to listen to that press carries on.
                if (sceneVision != null)
                    sceneVision.NoteNoWords();
            }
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
        if (UpdateMicrophoneCheck()) return;
        if (UpdateQuestionnaireInput())
        {
            RefreshVoiceFeedback();
            return;
        }
        UpdateMicrophone();
        UpdateMicrophoneReopen();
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

    // Do not switch commandInput: AskAtStart would reopen the mode menu and discard the questionnaire stage.
    // Keep tracking and panel rays enabled, but silently discard task speech and release the command text box.
    private bool UpdateQuestionnaireInput()
    {
        bool questionnaire = study != null && study.isActiveAndEnabled && (study.QuestionnaireActive || study.ParticipantSetupActive);
        if (questionnaire)
        {
            if (!questionnaireInputPaused)
            {
                questionnaireInputPaused = true;
                typingBeforeQuestionnaire = typing;
                CancelPendingSpeech();
                stoppedWhileSpeaking = false;
                triggerUntil = -1f;
                bool wasTalking = talkHeld;
                talkHeld = talkRefused = false;
                talkControllers = OVRInput.Controller.None;
                StopBuzz();
                if (sceneVision != null)
                {
                    sceneVision.UserSpeaking = false;
                    // The final result can be confirmed with a hand while a talk trigger is still held.
                    // Clear its old speech state only after the task is fully idle, without resuming a stopped task.
                    RobotTaskRunner robot = sceneVision.robotMove;
                    if (wasTalking && (robot == null || (!robot.IsBusy && !robot.IsAwaitingCorrection)))
                        sceneVision.NoteTalkReleased(false);
                }
                CloseTyping();
                if (textKeyboard != null)
                    textKeyboard.onTextInput -= OnTextInput;
                textKeyboard = null;
            }
            if (whisper != null)
            {
                whisper.Talking = false;
                whisper.PushToTalk = true;
                whisper.MuteUnlessTalking = true;
            }
            // DroneMove's manual keyboard controls also stay inactive while answers are being typed.
            KeyboardCaptured = true;
            return true;
        }
        if (!questionnaireInputPaused)
            return false;
        // A trigger used to submit must not become a new speech press on the following condition's panel.
        bool held = Keyboard.current != null && Keyboard.current.f8Key.isPressed;
        foreach (OVRInput.Controller controller in TalkControllers)
            held |= OVRInput.Get(OVRInput.Button.PrimaryIndexTrigger, controller);
        if (held)
            return true;
        questionnaireInputPaused = false;
        KeyboardCaptured = false;
        if (typingBeforeQuestionnaire && activeInput != CommandInput.AskAtStart)
            OpenTyping();
        typingBeforeQuestionnaire = false;
        return false;
    }

    // Hold to talk: the microphone hears while either trigger (F8) is held, unless the press went to a panel's button
    // (PanelPointers). Without it, the right trigger (F8) opens a command without the name; held, it keeps listening.
    // A short buzz answers the press, and a lighter one the release.
    private void UpdatePushToTalk()
    {
        if (WaitForMicrophoneRecoveryRelease()) return;
        float now = Time.realtimeSinceStartup;
        Keyboard keys = Keyboard.current;
        if (whisper != null)
            whisper.PushToTalk = holdToTalk;
        if (holdToTalk)
        {
            OVRInput.Controller held = OVRInput.Controller.None;
            foreach (OVRInput.Controller controller in TalkControllers)
                if (OVRInput.Get(OVRInput.Button.PrimaryIndexTrigger, controller) &&
                    (pointers == null || !pointers.PressesButton(controller)))
                    held |= controller;
            bool pressed = held != OVRInput.Controller.None || (keys != null && keys.f8Key.isPressed);
            // Correct afterwards (correction study): a press while the drone works is not heard at all, no buzz, nothing
            // recorded, also once it listens again, until the trigger is let go.
            if (pressed && (talkRefused || (!talkHeld && sceneVision != null && !sceneVision.ListensNow)))
            {
                if (!talkRefused)
                {
                    talkRefused = true;
                    SetCommandText("Not listening while the drone works: wait until it is done.");
                    Log("talk_ignored", "pressed while the drone works");
                }
                pressed = false;
                held = OVRInput.Controller.None;
            }
            else if (!pressed)
                talkRefused = false;
            SetTalking(pressed, held);
            // Wit's microphone cannot wait for the trigger: speech that begins while it is held, or just after, counts.
            if (talkHeld)
                triggerUntil = now + .5f;
        }
        else if (OVRInput.GetDown(OVRInput.RawButton.RIndexTrigger) || (keys != null && keys.f8Key.wasPressedThisFrame))
            ListenWithoutName();
        else if (triggerUntil >= now && (OVRInput.Get(OVRInput.RawButton.RIndexTrigger) || (keys != null && keys.f8Key.isPressed)))
            triggerUntil = Mathf.Max(triggerUntil, now + 1f);
        if (buzzUntil >= 0f && now >= buzzUntil)
            StopBuzz();
    }

    // Starts or ends talking (hold to talk), with the trigger(s) held; also for tests.
    public void SetTalking(bool talking, OVRInput.Controller held = OVRInput.Controller.None)
    {
        if (QuestionnaireInputBlocked)
            return;
        if (talking && !talkHeld)
        {
            TakeSpokenView()?.Dispose();
            // Transcription can merge presses. A combined utterance cannot use one press's release frame.
            previousSpeechPendingAtPress = SpeechInProgress;
            talkStartedAt = Time.realtimeSinceStartup;
            Buzz(held, .5f);
            SetCommandText("Listening: speak, then let go of the trigger.");
            Log("push_to_talk", held == OVRInput.Controller.None ? "key" : held.ToString());
            if (handGestures != null)
                Log("mixed_input_state", "talk pressed; " + handGestures.TrackingSummary);
            // Stop To Listen (correction study): the press itself stops the working drone, which turns to the user.
            if (sceneVision != null && activeInput != CommandInput.Gesture)
                sceneVision.NoteTalkPressed();
        }
        else if (!talking && talkHeld)
        {
            Buzz(talkControllers, .25f);
            talkSeconds = Time.realtimeSinceStartup - talkStartedAt;
            Log("talk_released", talkSeconds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " s");
            if (handGestures != null)
                Log("mixed_input_state", "talk released; " + handGestures.TrackingSummary);
            // Sound again after a silent microphone: the study takes its notice down.
            if (microphoneTrouble && whisper != null && whisper.TalkPeak >= SilentMicrophoneLevel)
                SetMicrophoneTrouble(false);
            bool speech = SpeechInProgress;
            if (holdToTalk && (activeInput == CommandInput.Voice || activeInput == CommandInput.VoiceAndGesture) &&
                speech && !previousSpeechPendingAtPress && whisperSegmentsToDiscard == 0 && !microphoneCheckActive &&
                sceneVision != null && (study == null || !study.isActiveAndEnabled || study.AcceptsCommands))
                spokenView = sceneVision.CaptureSpokenView();
            // A press too short for any sound to be recorded.
            if (!speech)
                SetCommandText(NoWordsHeard());
            if (sceneVision != null && activeInput != CommandInput.Gesture)
                sceneVision.NoteTalkReleased(speech);
        }
        talkHeld = talking;
        talkControllers = talking ? held : OVRInput.Controller.None;
        if (whisper != null)
            whisper.Talking = talking;
    }

    // What the user says next is a command without "Leon" (without hold to talk: the right trigger, F8, or a test).
    public void ListenWithoutName()
    {
        if (QuestionnaireInputBlocked)
            return;
        OpenListening("trigger");
        Buzz(OVRInput.Controller.RTouch, .4f);
    }

    private void Buzz(OVRInput.Controller controllers, float amplitude)
    {
        StopBuzz();
        foreach (OVRInput.Controller controller in TalkControllers)
            if ((controllers & controller) != 0)
                OVRInput.SetControllerVibration(.5f, amplitude, controller);
        buzzing = controllers;
        buzzUntil = controllers == OVRInput.Controller.None ? -1f : Time.realtimeSinceStartup + .12f;
    }

    private void StopBuzz()
    {
        foreach (OVRInput.Controller controller in TalkControllers)
            if ((buzzing & controller) != 0)
                OVRInput.SetControllerVibration(0f, 0f, controller);
        buzzing = OVRInput.Controller.None;
        buzzUntil = -1f;
    }

    // The next utterance, beginning within triggerListenSeconds, is a command as after "Leon".
    private void OpenListening(string reason)
    {
        listenReason = reason;
        triggerUntil = Time.realtimeSinceStartup + Mathf.Max(1f, triggerListenSeconds);
        SetCommandText("Listening: say your command (no need to say Leon).");
        Log(reason == "trigger" ? "push_to_talk" : "name_only", string.Empty);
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
        CancelPendingSpeech("discarded-before-clarification");
        SetVoiceStatus("Waiting for clarification - type or speak your answer");
    }

    private void CaptureSpeechContext()
    {
        if (!speechTraceOriginCaptured)
        {
            speechTraceOriginCaptured = true;
            speechTrialTraceId = InputTrialTraceId;
        }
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
        if (!ready || !isActiveAndEnabled || string.IsNullOrWhiteSpace(text) || QuestionnaireInputBlocked)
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
        if (microphoneCheckActive)
        {
            LogMicrophoneCheck("mic_check_ignored", "Non-Whisper input is not a microphone check result.", text);
            return;
        }
        if (!ready || !isActiveAndEnabled || string.IsNullOrWhiteSpace(text) || QuestionnaireInputBlocked)
        {
            if (!string.IsNullOrWhiteSpace(text))
                RecordUserInput(text, string.Empty, "Voice", true,
                    QuestionnaireInputBlocked ? "ignored-panel-input" : "ignored-input-inactive", speechTrialTraceId);
            return;
        }
        CaptureSpeechContext();
        consecutiveErrors = 0;
        text = text.Trim();
        // A new addressed command supersedes preceding background conversation.
        bool supersedes = TryExtractWakeCommand(text, out _) && !TryExtractWakeCommand(pendingVoiceCommand, out _);
        if (supersedes && !string.IsNullOrWhiteSpace(pendingVoiceCommand))
            RecordPendingSpeechDiscard("superseded-by-addressed-command");
        string merged = supersedes ? text : MergeTranscription(pendingVoiceCommand, text);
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
        if (!ready || !isActiveAndEnabled || QuestionnaireInputBlocked)
        {
            RecordPendingSpeechDiscard(QuestionnaireInputBlocked ? "ignored-panel-input" : "ignored-input-inactive");
            ClearSpeechBuffer();
            commandFlushRoutine = null;
            yield break;
        }
        // New speech may have begun but its final result is still in transit.
        while (awaitingFinalTranscription)
        {
            if (Time.realtimeSinceStartup - lastSpeechTextTime >= Mathf.Max(1f, requestTimeoutSeconds))
            {
                RecordPendingSpeechDiscard("discarded-incomplete-command");
                ClearSpeechBuffer();
                SetCommandText("Ignored incomplete speech. " + TalkHint + ".");
                commandFlushRoutine = null;
                yield break;
            }
            yield return new WaitForSecondsRealtime(0.1f);
        }
        if (QuestionnaireInputBlocked)
        {
            RecordPendingSpeechDiscard("ignored-panel-input");
            ClearSpeechBuffer();
            commandFlushRoutine = null;
            yield break;
        }
        string rawTranscription = pendingVoiceCommand.Trim();
        string originTrialTraceId = speechTrialTraceId;
        string transcription = rawTranscription;
        // The drone stopped as this sentence began: what follows "stop" is the correction, if anything ("no, not this"
        // stopped it and is the correction itself).
        if (stoppedWhileSpeaking)
        {
            stoppedWhileSpeaking = false;
            transcription = SceneVision.AfterStop(transcription);
        }
        bool clarificationReply = speechBeganDuringClarification &&
            sceneVision != null && sceneVision.AwaitsReply;
        // The trigger stands in for the name: held while speaking (hold to talk; Whisper then hears nothing else), or
        // pressed before or while speaking. So does "stop" while the drone works, as a stare or a raised palm needs no
        // name either, except with hold to talk, where all speech needs the trigger.
        bool byTrigger = speechByTrigger || Time.realtimeSinceStartup <= triggerUntil ||
            (holdToTalk && speechEngine == SpeechEngine.Whisper);
        bool stop = sceneVision != null && sceneVision.Stoppable && SceneVision.IsStopRequest(transcription);
        using (SceneVision.SpokenView commandView = TakeSpokenView())
        {
            ClearSpeechBuffer();
            commandFlushRoutine = null;
            if (string.IsNullOrWhiteSpace(transcription))
            {
                if (!string.IsNullOrWhiteSpace(rawTranscription))
                    RecordUserInput(rawTranscription, string.Empty, "Voice", true,
                        "handled-by-partial-stop", originTrialTraceId);
                yield break;
            }
            if (holdToTalk && !byTrigger)
            {
                RecordUserInput(rawTranscription, string.Empty, "Voice", true, "ignored-requires-trigger", originTrialTraceId);
                SetCommandText("Ignored (hold a trigger while you speak): " + transcription);
                Log("speech_ignored", transcription);
                yield break;
            }
            if (!TryResolveSpokenCommand(transcription, clarificationReply || byTrigger || stop, out string command))
            {
                RecordUserInput(rawTranscription, string.Empty, "Voice", true, "ignored-missing-wake-word", originTrialTraceId);
                SetCommandText("Ignored (say Leon first): " + transcription);
                // Keep what was heard, so missed wake words and split sentences can be diagnosed later.
                Debug.Log("[VoiceManager] Speech ignored: no addressed Leon wake word. Heard: \"" + transcription + "\"");
                Log("speech_ignored", transcription);
                yield break;
            }
            if (string.IsNullOrWhiteSpace(command))
            {
                RecordUserInput(rawTranscription, string.Empty, "Voice", true,
                    holdToTalk ? "ignored-name-only" : "wake-only", originTrialTraceId);
                if (holdToTalk)
                {
                    SetCommandText("Heard only the name: hold a trigger and say the command.");
                    Log("speech_ignored", transcription);
                    yield break;
                }
                // The name on its own, as people call a voice assistant and wait: listen for the command that follows,
                // and the drone shows that it heard.
                OpenListening("Leon");
                if (sceneVision != null)
                    sceneVision.AnswerName(triggerListenSeconds);
                yield break;
            }
            if (byTrigger)
                triggerUntil = -1f;
            ForwardCommand(command, stop ? "Voice stop" : clarificationReply ? "Voice clarification"
                : holdToTalk ? "Voice (trigger held)"
                : byTrigger && !TryExtractWakeCommand(transcription, out _) ? "Voice (after " + listenReason + ")" : "Voice (Leon)",
                true, rawTranscription, originTrialTraceId, releaseView: commandView);
        }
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

    private SceneVision.SpokenView TakeSpokenView()
    {
        SceneVision.SpokenView view = spokenView;
        spokenView = null;
        return view;
    }

    private void ClearSpeechBuffer()
    {
        pendingVoiceCommand = string.Empty;
        pendingPartialTranscription = string.Empty;
        awaitingFinalTranscription = false;
        speechContextCaptured = false;
        TakeSpokenView()?.Dispose();
        speechTraceOriginCaptured = false;
        speechTrialTraceId = string.Empty;
        speechBeganDuringClarification = false;
        speechByTrigger = false;
    }

    private void RecordPendingSpeechDiscard(string disposition)
    {
        if (!string.IsNullOrWhiteSpace(pendingVoiceCommand))
        {
            if (microphoneCheckActive)
                LogMicrophoneCheck("mic_check_discarded", disposition, pendingVoiceCommand);
            else
                RecordUserInput(pendingVoiceCommand, string.Empty, "Voice", true, disposition,
                    speechTrialTraceId, textKind: "discarded-final-buffer");
        }
    }

    private void CancelPendingSpeech(string disposition = "discarded-before-context-change")
    {
        RecordPendingSpeechDiscard(disposition);
        if (whisperSegmentsInFlight > 0)
        {
            discardedSpeechTrialTraceId = speechTrialTraceId;
            discardedSpeechDisposition = disposition;
        }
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

    // spoken: the words of a whole utterance, which may go to the vision model with the view held at its release.
    private void ForwardCommand(string text, string source, bool spoken = false, string originalText = null,
        string originTrialTraceId = null, bool synthetic = false, SceneVision.SpokenView releaseView = null)
    {
        if (microphoneCheckActive)
        {
            LogMicrophoneCheck("mic_check_ignored", "Typed and simulated inputs cannot execute a task during the check.", originalText ?? text);
            return;
        }
        if (QuestionnaireInputBlocked)
        {
            RecordUserInput(originalText ?? text, text, source, spoken, "ignored-panel-input", originTrialTraceId, synthetic);
            return;
        }
        if (registeredSceneVision != sceneVision)
            RegisterTaskFeedback();
        // In the study, commands count only while the participant is on one, not on a panel between them.
        if (study != null && study.isActiveAndEnabled && !study.AcceptsCommands)
        {
            RecordUserInput(originalText ?? text, text, source, spoken, "ignored-outside-trial", originTrialTraceId, synthetic);
            SetCommandText("Not now (finish the panel first): " + text);
            Debug.Log("[VoiceManager] Ignored outside a study command. " + source + ": " + text);
            Log("not_now", source + ": " + text);
            return;
        }
        SetCommandText(source + ": " + text);
        Debug.Log("[VoiceManager] " + source + ": " + text);
        string inputId = RecordUserInput(originalText ?? text, text, source, spoken,
            sceneVision != null ? "submitted" : "rejected-no-scene-vision", originTrialTraceId, synthetic);
        Log("command", source + ": " + text);
        if (sceneVision != null)
            sceneVision.ReceiveUserInput(text, spoken, inputId, releaseView);
        else
        {
            SetTaskFeedback("Task cannot start: SceneVision is not assigned.\nObject: unresolved\nDestination: unresolved");
            Debug.LogError("[VoiceManager] SceneVision is not assigned.");
        }
    }

    string InputTrialTraceId => study != null ? study.CurrentTrialTraceId
        : strategies != null ? strategies.CurrentTrialTraceId : string.Empty;

    // One authoritative record for each final merged utterance / typed command. Diagnostic command/corrected events
    // may repeat the wording, but never create another user_input. Partial-derived stops are separate input signals.
    string RecordUserInput(string text, string command, string source, bool spoken, string disposition,
        string originTrialTraceId = null, bool synthetic = false, string textKind = "final-utterance")
    {
        string id = "input-" + System.Guid.NewGuid().ToString("N");
        string receivedTrial = InputTrialTraceId;
        string modality = synthetic ? "speech-partial-signal" : spoken ? "speech"
            : source != null && source.StartsWith("Keyboard", System.StringComparison.Ordinal) ? "keyboard"
            : source == "Space simulation" ? "simulation" : "other";
        Log(synthetic ? "input_signal" : "user_input", JsonConvert.SerializeObject(new
        {
            input_id = id, text = text ?? string.Empty, command = command ?? string.Empty,
            source = modality, source_detail = source ?? string.Empty, spoken = spoken || synthetic, synthetic,
            disposition, text_kind = synthetic ? "partial-derived-signal" : textKind,
            trial_trace_id = originTrialTraceId ?? receivedTrial, received_trial_trace_id = receivedTrial
        }));
        return id;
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
        if (typing && !char.IsControl(character) && !QuestionnaireInputBlocked)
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
        string originalText = typedText;
        string text = originalText.Trim();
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
        ForwardCommand(text, clarifying ? "Keyboard clarification" : "Keyboard", originalText: originalText);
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
        if (QuestionnaireInputBlocked)
        {
            SetVoiceStatus(study != null && study.ParticipantSetupActive ? "Enter the participant number to continue" : "Complete the questionnaire to continue");
            return;
        }
        if (activeInput == CommandInput.AskAtStart)
        {
            SetVoiceStatus("Choose Debug or Experiment to begin");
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
        if (sceneVision != null && !sceneVision.ListensNow && !talkHeld)
        {
            SetVoiceStatus("Not listening while the drone works");
            return;
        }
        if (speechEngine == SpeechEngine.Whisper)
        {
            if (whisper == null)
                return;
            if (!whisper.IsListening)
                SetVoiceStatus(whisper.Status);
            else if (whisper.IsSpeaking)
                SetVoiceStatus(holdToTalk ? "Hearing... let go of the trigger when done " + LevelMeter(whisper.InputLevel,
                    whisper.SpeechLevel) : "Hearing...", true);
            else if (whisper.IsTranscribing)
                SetVoiceStatus("Transcribing (Whisper)...");
            else if (holdToTalk)
                SetVoiceStatus("Hold a trigger to talk (" + ShortDeviceName(whisper.MicrophoneInUse) + ") " +
                    LevelMeter(whisper.InputLevel, whisper.SpeechLevel));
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
            SetVoiceStatus(!holdToTalk ? "Listening... Say Leon + command" : talkHeld ? "Listening... let go of the trigger when done"
                : "Hold a trigger to talk", !holdToTalk || talkHeld);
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

    // The voice status / task diagnostics only. The drone's dialogue bubble is owned by DroneDialogUI and is not changed here.
    public void SetDebugUI(bool visible)
    {
        showVoiceUI = visible;
        if (visible)
            RefreshVoiceFeedback();
        else
            ConfigureVoiceUI();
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
        commandText.text = TalkHint + ", or type it below.";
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
        DisableMicrophoneCheck();
        OVRManager.HMDMounted -= OnHeadsetPutOn;
        OVRManager.HMDUnmounted -= OnMicrophoneCheckHeadsetRemoved;
        if (textKeyboard != null)
            textKeyboard.onTextInput -= OnTextInput;
        textKeyboard = null;
        CloseTyping();
        questionnaireInputPaused = typingBeforeQuestionnaire = false;
        UnregisterEvents();
        UnregisterTaskFeedback();
        if (handGestures != null)
        {
            handGestures.Recognized -= OnGestureRecognized;
            handGestures.TrackingStatusChanged -= OnTrackingStatusChanged;
            handGestures.PointerAlwaysShown = false;
            handGestures.enabled = false;
        }
        if (sceneVision != null)
        {
            sceneVision.SetGestureInput(null);
            sceneVision.UserSpeaking = false;
        }
        triggerUntil = -1f;
        StopBuzz();
        talkHeld = talkRefused = false;
        talkControllers = OVRInput.Controller.None;
        if (pointers != null)
            pointers.ControllerRayOnPanelsOnly = false;
        // Hand the dictation back as the menu or gesture mode found it, for a switch to voice.
        if (dictationTurnedOff && dictation != null)
            dictation.enabled = true;
        dictationTurnedOff = false;
        if (whisper != null)
        {
            whisper.SpeechStarted -= OnWhisperSpeechStarted;
            whisper.Transcribed -= OnWhisperTranscribed;
            whisper.PartialTranscribed -= OnWhisperPartial;
            whisper.CaptureRestarting -= OnMicrophoneCaptureRestarting;
            whisper.Talking = false;
            // With the microphone always open it stays open (muted) through a switch of mode.
            if (!MicrophoneAlwaysOpen || !Application.isPlaying)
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
