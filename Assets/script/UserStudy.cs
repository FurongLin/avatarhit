using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.InputSystem;

// The user study. Experiment shows each condition's instructions and correction practice before its five
// formal trials, following Condition Order automatically. Debug's
// menu lets the experimenter choose conditions freely. The conditions are done one after the
// other: by default the three correction conditions, each with voice and pointing together, which differ in when and
// how the participant corrects the drone: afterwards (it does not listen while it works; told what is wrong, it does
// the task again), on the way without feedback (it listens while it works but neither stops nor turns nor answers), and
// on the way with feedback (the trigger stops it at once, it turns to the participant, and carries on toward the
// corrected target once the trigger is let go). The earlier input conditions (voice only, gestures only, voice and
// gestures) are still here, only off the menu unless put back into the order. Each condition has commandsPerCondition
// trials; Debug offers the full introductions and pointing tutorial. After each trial a ready panel gives the
// next instruction without trial counts, and after a condition's last trial a break panel leads on to the next condition in the
// order. Experiment collects 25 Trust / Perceived Control / Raw NASA-TLX ratings on the existing page after each correction condition,
// then saves four headset choices and displays completion. Its End Experiment button
// requires confirmation. Debug's Menu button leads back at any time. A condition that starts afresh puts every toy
// back where it was when Play mode started. A trial can
// name the expected toy and box for instructions, highlighting and scoring. The participant's command and perception
// choose the actual task; the study does not force an initial mistake. Pointing can be shown (beam, highlight, tags) or
// not. Strategies the experimenter can switch at any time, also in Play mode: a pointing assist (none by default), the
// microphone kept open but muted until a trigger is held, a fresh view for each submitted input, and (with
// voice and gestures) the finger showing nothing but its ray, what it rests on going with the words and the vision
// model's answer instead of being chosen by resting it, and the participant's hand and pointing ray shown to the vision
// model in its picture.
// Key events and lightweight two-second state samples go to ExperimentData under the project (or the build's persistent data folder).
// VoiceManager (Command Input: Ask At Start) starts it; it finds this
// component anywhere in the scene. Experimenter keys: 1 / 2 / 3 in the menu, F6 / F7 for a panel's buttons (F6 also for
// Right while a result is checked), F9 twice for the menu. What the panels say, and how long new buttons wait before
// they can be pressed (so that one touch does not press two panels), are set on the Study UI Settings object
// (StudyUISettings).
[DisallowMultipleComponent]
public partial class UserStudy : MonoBehaviour
{
    // The correction conditions use voice and pointing together; the input conditions before them are kept for later.
    public enum Condition { Voice, Gesture, VoiceAndGesture, PostHoc, DuringNoFeedback, DuringWithFeedback }

    [Serializable]
    public class StudyTask
    {
        [Tooltip("Shown to the participant, e.g. \"Put the pink bear into box 2\". Empty: the participant chooses.")]
        public string instruction;
        [Tooltip("Optional: the toy meant. Another toy chosen by pointing counts as a pointing error, and the log says " +
            "whether this toy was the one moved.")]
        public Transform toy;
        [Tooltip("Optional: the box meant, likewise.")]
        public Transform box;
        // Retained only for serialized scene compatibility; UserStudy never supplies planned mistakes now.
        [HideInInspector]
        public Transform wrongToy;
        [HideInInspector]
        public Transform wrongBox;
    }

    [Tooltip("Debug identifier. Experiment asks for a positive participant number at every new session and sets P01, P02, etc.")]
    public string participantId = "P01";
    [Tooltip("Debug condition menu/order. Formal Experiment always assigns the three correction conditions by participant number: ABC, CAB, BCA.")]
    public Condition[] conditionOrder = { Condition.PostHoc, Condition.DuringNoFeedback, Condition.DuringWithFeedback };
    [Tooltip("Trials (tasks the drone has to finish) in each condition.")]
    [Range(1, 20)] public int commandsPerCondition = 5;
    [Tooltip("Minimum rest between conditions. Experiment shows the next condition's instructions automatically and " +
        "keeps Start dimmed for this long; Debug's break panel keeps Continue dimmed (0: when ready).")]
    [Range(0f, 600f)] public float breakSeconds;
    [Tooltip("When a condition starts afresh, put every toy back where it was when Play mode started, so each condition " +
        "begins with the same room.")]
    public bool resetToysForEachCondition = true;
    [Tooltip("Legacy per-condition instructions and expected toy/box references, used when predefined tasks are off. No planned mistake is injected.")]
    public StudyTask[] postHocTasks = new StudyTask[0], duringNoFeedbackTasks = new StudyTask[0],
        duringWithFeedbackTasks = new StudyTask[0];
    [Tooltip("Optional, per command of the earlier input conditions, likewise.")]
    public StudyTask[] voiceTasks = new StudyTask[0], gestureTasks = new StudyTask[0], voiceAndGestureTasks = new StudyTask[0];

    [Header("Pointing")]
    [Tooltip("Show the beam from the fingertip along the finger. Off: participants point without seeing where (with " +
        "Pointing Assist Guess, a rough point still chooses the nearest toy or box).")]
    public bool showPointingRay = true;
    [Tooltip("Show which toy or box the finger rests on (? or ↓ with a filling bar) before it is chosen. Off: " +
        "participants learn what was chosen only when the drone says so. Not with voice and gestures while Point With Ray " +
        "Only is on: nothing is chosen by the finger then.")]
    public bool showPointingTarget = true;

    [Header("Strategies (switch at any time, also in Play mode)")]
    [Tooltip("How a pointing finger chooses a toy or box. None: only what the finger's ray hits (the first version). " +
        "Near Miss: also one the ray passes within a few degrees of (SceneVision Point Tolerance Degrees for toys, Box " +
        "Snap Degrees for boxes). Guess: the toy or box nearest the finger's direction within SceneVision Guess Tolerance " +
        "Degrees, meant for pointing without the beam: a rough point still chooses something, wrong choices happen and " +
        "can be corrected.")]
    public SceneVision.PointingAssist pointingAssist = SceneVision.PointingAssist.None;
    [Tooltip("On: the microphone opens once at the start and stays open, muted (volume 0) except while a trigger is " +
        "held, so neither noise nor other people are heard and a press needs no reconnecting. Off: the microphone opens " +
        "when a condition with voice starts and closes in the menu and the gesture condition. Needs Hold To Talk " +
        "(VoiceManager) and Whisper.")]
    public bool microphoneAlwaysOpen = true;
    [Tooltip("Open the microphone anew 1.5 s after the headset is put on (and after a press of the trigger that brought no " +
        "sound): over Link the headset microphone at times sends only silence after the headset was taken off for a " +
        "while. If presses stay silent, the participant takes the headset off for a second and puts it on again (the Menu " +
        "panel says so). Off: the microphone is only reopened after a silent press.")]
    public bool reopenMicrophoneWhenPutOn = true;
    [Tooltip("With voice and gestures: pointing supplies evidence for a new image-grounded target search on every " +
        "command and reply, without dwell selection. Off retains the pointing tutorial and gesture-only dwell input.")]
    public bool pointWithRayOnly = true;
    [Header("VLM pointing region")]
    [Tooltip("With voice and gesture ray-only pointing, hide the visible ray and show a circle at its landing point. " +
        "The model must select a matching toy inside this region; the exact Unity ray hit does not decide the object.")]
    public bool usePointingSelectionRegion = true;
    [Tooltip("Fixed world-space radius of the pointing circle in metres, shared by initial commands and corrections. " +
        "The circle stays the same physical size at every pointing distance.")]
    [Min(.015f)] public float selectionRegionRadiusMeters = HandGestureInput.DefaultSelectionRegionRadiusMeters;
    // Retained only for scenes saved before the ring used a fixed world-space radius.
    [HideInInspector] public float selectionRegionHalfAngleDegrees = 15f;
    [Tooltip("World-space height of the floor plane used to centre the visible ring. The KidsRoom floor top is at 0.03 m.")]
    public float selectionFloorHeight = 0.03f;

    [Header("Trial display")]
    [Tooltip("Hide study progress and status text while a trial is running. Menu and result confirmation buttons remain visible.")]
    public bool hideTrialStatusText = true;
    [Tooltip("With voice and gestures together: the picture sent to the vision model shows the participant's hand and, " +
        "when the selection region is enabled, a green circle at the ray's landing point without the ray. Otherwise the " +
        "ray is shown thin and magenta. The model is told what the current hand or circle means. " +
        "A new picture is rendered when each command or descriptive reply starts its target search. " +
        "Off: the picture shows the room without these pointing cues.")]
    public bool handAndRayInView = true;
    [Tooltip("With Hand And Ray In View: describe current pointing coordinates when the pointing strategy permits them.")]
    public bool rayEndInWords = true;

    [Header("Panels")]
    [Tooltip("Where the menu and the other study panels appear in the headset: metres to the right, up and forward of " +
        "the eyes when shown. They stay there; changed in Play mode, they move at once.")]
    public Vector3 panelPlacement = new Vector3(0f, -.1f, .5f);
    [Tooltip("Where the Menu button appears during a condition: well to the left of the panels ahead (about 45°) and a " +
        "little below the eyes, within reach of the left hand. Its panel is 32 cm wide; the main one 42 cm.")]
    public Vector3 menuButtonPlacement = new Vector3(-.4f, -.15f, .38f);

    private const string DefaultLogFolder = "ExperimentData";
    [Tooltip("Root folder for logs, relative to the project in the Editor or persistent data in a build. " +
        "Debug and Experiment use separate subfolders. Empty or legacy '.' settings use ExperimentData.")]
    public string logFolder = DefaultLogFolder;

    [Tooltip("The object with the panels' texts and button delay (Study UI Settings). Empty: the first in the scene, " +
        "or the defaults.")]
    public StudyUISettings uiSettings;

    enum Stage { ModeSelect, Menu, ParticipantSetup, ConfigurationError, ExperimentIntro, Intro, Tutorial, TrialReady, Command, CommandDone, Transition, Break,
        QuestionnairePending, Questionnaire, Completed, MicrophoneCheck,
        CorrectionPracticeIntro, CorrectionPractice, CorrectionPracticeDone }
    enum InterfaceMode { Debug, Experiment }
    // The conditions' names in the logs, by Condition.
    static readonly string[] Names = { "Voice", "Gesture", "Voice + Gesture", "Post-hoc", "During (no feedback)", "During (feedback)" };
    static readonly Condition[] CorrectionConditions = { Condition.PostHoc, Condition.DuringNoFeedback, Condition.DuringWithFeedback };
    const int MaxMenuConditions = 4;
    // The Menu button asks again; without an answer it goes back to normal after this long.
    const float ConfirmSeconds = 6f;
    // A pointing hand held this long passes the tutorial's first step.
    const float TutorialPointSeconds = .5f;
    const int TutorialSteps = 3;

    struct ToyPose
    {
        public Rigidbody body;
        public Transform parent;
        public Vector3 position;
        public Quaternion rotation;
        public Vector3 scale;
        public bool gravity, kinematic;
    }

    [Serializable]
    sealed class ToySample
    {
        public string name;
        public float[] position;
        public float[] rotation;
    }

    [Serializable]
    sealed class ToySampleSet
    {
        public string scope;
        public ToySample[] toys;
    }

    struct LoggedToy
    {
        public Rigidbody body;
        public Renderer[] renderers;
    }

    VoiceManager voice;
    SceneVision vision;
    HandGestureInput hands;
    StudyPanel main, hud;
    StudyQuestionnairePanel questionnaire;
    StudyQuestionnaireWeb questionnaireWeb;
    StudyQuestionnaireResponse questionnaireResponse;
    readonly HashSet<Condition> questionnaireConditions = new HashSet<Condition>();
    string questionnaireDirectory, sessionParticipantId;
    Stage stage = Stage.ModeSelect;
    InterfaceMode interfaceMode = InterfaceMode.Experiment;
    Condition condition, nextCondition;
    Condition[] experimentOrder = Array.Empty<Condition>();
    int transitionFrame;
    bool experimentTransition;
    readonly int[] done = new int[Names.Length], runs = new int[Names.Length];
    int tutorialStep;
    bool confirmingExit, handsSeenShown;
    // The pointing tutorial ran (or was skipped) in this session: later conditions with pointing show their introduction.
    bool pointingPracticed;
    // Correct afterwards: the drone has finished and waits for the participant's check (Right √ beside Menu).
    bool reviewing;
    // A press of the trigger brought no sound: the Menu button panel says what to do until one brings sound again.
    bool microphoneNotice;
    float confirmAt, pointingSince = -1f;
    // The strategies as last applied, so a change during a condition is logged.
    bool strategiesApplied, appliedMicrophone, appliedHandAndRay, appliedRayEnd, appliedReopen, appliedRayOnly;
    bool appliedSelectionRegion;
    float appliedSelectionRegionRadius, appliedSelectionFloorHeight;
    SceneVision.PointingAssist appliedAssist;
    DateTime commandStartedClock;
    // For the command in progress: utterances and gesture commands given; toys and boxes chosen by pointing, how many
    // of them were not the ones meant, and how far the finger passed beside them; choices changed by pointing again or
    // saying no; ...
    int inputs, pointings, pointingErrors, changes, clarifications, failures, cancels, stops;
    float offsetSum;
    // ... and in the correction conditions: corrections made, too late, not understood; the seconds from the trial's
    // first task to its first correction; the drone's planned mistake.
    int corrections, lateCorrections, unclearCorrections;
    float firstCorrectionSeconds = -1f;
    bool taskStarted;
    Transform initialSource, initialDestination;
    DateTime firstTaskClock;
    string plannedError = string.Empty;
    string logSessionId = string.Empty;
    int eventNumber;
    long eventBytesWritten;
    float nextStateSampleAt;
    readonly List<ToyPose> startPoses = new List<ToyPose>();
    readonly List<LoggedToy> loggedToys = new List<LoggedToy>();
    StreamWriter events, trials;
    StudyDashboardReport dashboardReport;
    string eventLogPath, trialLogPath;
    readonly object excelExportLock = new object();
    readonly Dictionary<string, long> excelSnapshots = new Dictionary<string, long>();
    Task excelExports = Task.CompletedTask;

    // Spoken and typed commands count only while the participant is on a command, not on a panel.
    public bool AcceptsCommands => stage == Stage.Command || stage == Stage.CorrectionPractice;
    public bool IsDebugMode => interfaceMode == InterfaceMode.Debug;
    public bool QuestionnaireActive => stage == Stage.QuestionnairePending || stage == Stage.Questionnaire;

    Transform Eye => vision != null && vision.captureCamera != null ? vision.captureCamera.transform
        : Camera.main != null ? Camera.main.transform : null;
    int Index => (int)condition;

    void Awake()
    {
        EnsurePanels();
    }

    // The panels, made on first use: VoiceManager may show the menu from its OnEnable before this component's Awake.
    // The Menu button sits away to the left, apart from the panel ahead, within reach of the left hand.
    void EnsurePanels()
    {
        if (main != null)
            return;
        main = CreatePanel("Study Panel", panelPlacement, 420f, new Vector2(.5f, .5f), Vector2.zero, 1.4f);
        hud = CreatePanel("Study Menu Button", menuButtonPlacement, 320f, Vector2.zero, new Vector2(20f, 20f), 1.1f);
        main.Pressed += OnMainPressed;
        hud.Pressed += OnHudPressed;
        questionnaire = GetComponent<StudyQuestionnairePanel>();
        if (questionnaire == null)
            questionnaire = gameObject.AddComponent<StudyQuestionnairePanel>();
        questionnaire.SubmitRequested += OnQuestionnaireSubmitted;
        questionnaireWeb = GetComponent<StudyQuestionnaireWeb>();
        if (questionnaireWeb == null)
            questionnaireWeb = gameObject.AddComponent<StudyQuestionnaireWeb>();
        questionnaireWeb.RatingsReceived += OnWebRatingsAnswered;
    }

    StudyPanel CreatePanel(string panelName, Vector3 placement, float width, Vector2 anchor, Vector2 offset, float scale)
    {
        GameObject holder = new GameObject(panelName);
        holder.transform.SetParent(transform, false);
        StudyPanel panel = holder.AddComponent<StudyPanel>();
        panel.placement = placement;
        panel.width = width;
        panel.screenAnchor = anchor;
        panel.screenOffset = offset;
        panel.screenScale = scale;
        panel.pressDelaySeconds = Settings.buttonDelaySeconds;
        return panel;
    }

    // The texts and the button delay: uiSettings, else the first in the scene, else the defaults on this object.
    StudyUISettings Settings
    {
        get
        {
            if (uiSettings == null)
                uiSettings = FindFirstObjectByType<StudyUISettings>();
            if (uiSettings == null)
                uiSettings = gameObject.AddComponent<StudyUISettings>();
            return uiSettings;
        }
    }

    StudyUISettings.Texts Texts => Settings.texts;

    // VoiceManager in Ask At Start: at the start of Play mode, and again after Menu or a finished condition.
    public void ShowMenu(VoiceManager manager, SceneVision sceneVision, HandGestureInput handInput)
    {
        EnsurePanels();
        hands = handInput;
        if (voice != manager)
        {
            if (voice != null)
            {
                voice.InteractionLogged -= OnInteraction;
                voice.MicrophoneTrouble -= OnMicrophoneTrouble;
            }
            voice = manager;
            if (voice != null)
            {
                voice.InteractionLogged += OnInteraction;
                voice.MicrophoneTrouble += OnMicrophoneTrouble;
            }
        }
        if (vision != sceneVision)
        {
            Disconnect();
            vision = sceneVision;
            if (vision != null)
            {
                vision.CommandFinished += OnCommandFinished;
                vision.ResultConfirmed += OnResultConfirmed;
                vision.InteractionLogged += OnInteraction;
                vision.PracticeToyChosen += OnPracticeToy;
                vision.PracticeBoxChosen += OnPracticeBox;
                vision.TargetPointed += OnTargetPointed;
            }
        }
        if (startPoses.Count == 0)
            RememberToys();
        ConnectPredefinedRunner();
        confirmingExit = reviewing = false;
        PauseGestures(true, false);
        ApplyPointing();
        ApplyStrategies();
        hud.Hide();
        ShowModeSelector();
    }

    void ShowModeSelector()
    {
        EndStudyMicrophoneCheck();
        microphoneVerifiedForSession = false;
        EndParticipantSetup();
        participantSetupConfirmed = false;
        ClearPredefinedTrial();
        ResetCorrectionPractice();
        questionnaire.Hide();
        questionnaireWeb.Close();
        stage = Stage.ModeSelect;
        SetInterfaceMode(InterfaceMode.Experiment);
        PauseGestures(true, false);
        hud.Hide();
        main.Show(Eye, hands, "Choose a mode",
            "Debug: choose conditions freely with voice and vision diagnostics.\nExperiment: read the controls, then follow the conditions in order.",
            new StudyPanel.Button("Debug", "Show voice and vision diagnostics (1)", Key.Digit1),
            new StudyPanel.Button("Experiment", "Guided experiment in a fixed order (2)", Key.Digit2));
    }

    void ShowConditionMenu()
    {
        stage = Stage.Menu;
        Condition[] shown = MenuConditions();
        var buttons = new StudyPanel.Button[shown.Length + 1];
        for (int i = 0; i < shown.Length; i++)
            buttons[i] = MenuButton(shown[i], i);
        if (shown.Length < MaxMenuConditions)
            buttons[shown.Length] = new StudyPanel.Button("Change mode",
                "Return to mode selection (F7)", Key.F7);
        else
            Array.Resize(ref buttons, shown.Length);
        string modeName = interfaceMode == InterfaceMode.Debug ? "Debug" : "Experiment";
        main.Show(Eye, hands, Fill(Texts.menuTitle) + " — " + modeName, Fill(Texts.menuText), buttons);
    }

    // One operations page covers the conditions before the first trial, without activating them or moving toys.
    void StartExperimentIntroduction()
    {
        if (!participantSetupConfirmed)
        {
            ShowParticipantSetup();
            return;
        }
        if (!PreparePredefinedSequence(true))
            return;
        // Starting Experiment again is a new session, including its questionnaires.
        CloseLogs();
        questionnaire.Hide();
        questionnaireWeb.Close();
        questionnaireResponse = null;
        questionnaireConditions.Clear();
        experimentOrder = StudyConditions();
        foreach (Condition entry in experimentOrder)
        {
            done[(int)entry] = 0;
            runs[(int)entry] = 0;
        }
        pointingPracticed = false;
        experimentTransition = false;
        microphoneVerifiedForSession = false;
        stage = Stage.MicrophoneCheck;
        OpenLogs();
        Log("participant_registered", "participant=" + sessionParticipantId + "; number=" + LoggedParticipantNumber +
            "; latinSquareRow=" + LoggedLatinSquareRow + "; order=" + sessionConditionOrder);
        ShowStudyMicrophoneCheck();
    }

    void ShowExperimentIntroduction()
    {
        stage = Stage.ExperimentIntro;
        PauseGestures(true, false);
        hud.Hide();
        main.pressDelaySeconds = Settings.buttonDelaySeconds;
        string text = "Each condition starts with instructions and a practice, followed by five study tasks.\n\n" +
            "Hold a trigger to speak; release when finished. You may point while speaking.\n\n" +
            "You will complete three conditions.";
        main.Show(Eye, hands, Fill(Texts.experimentOperationsTitle), text,
            new StudyPanel.Button("Continue", "Read the first condition's instructions (F6)", Key.F6));
    }

    void SetInterfaceMode(InterfaceMode mode)
    {
        // Finish the old writers before a new mode can open its own session.
        if (interfaceMode != mode)
            CloseLogs();
        interfaceMode = mode;
        bool debug = mode == InterfaceMode.Debug;
        // This only toggles the experimenter's voice/VLM diagnostics. DroneDialogUI belongs to the drone
        // and stays independent, so hiding study status text never removes the robot's dialogue bubble.
        if (voice != null)
            voice.SetDebugUI(debug);
        if (vision != null)
            vision.SetDebugDisplay(debug);
        hideTrialStatusText = !debug;
        if (!debug && predefinedDebugPanel != null)
            predefinedDebugPanel.Hide();
        ApplyPointing();
        ApplyStrategies();
    }

    // A condition's button on the menu, with the key of its place in the order (1, 2, 3...).
    StudyPanel.Button MenuButton(Condition shown, int position)
    {
        string text = ButtonText(shown).Replace("{key}", (position + 1).ToString(CultureInfo.InvariantCulture));
        return new StudyPanel.Button(DisplayName(shown), Fill(text, shown), (Key)((int)Key.Digit1 + position));
    }

    // The full study order is independent of the debug menu's four-button limit.
    Condition[] StudyConditions()
    {
        if (!IsDebugMode && participantNumber > 0)
            return LatinSquareConditions(participantNumber);
        var shown = new List<Condition>();
        if (conditionOrder != null)
            foreach (Condition entry in conditionOrder)
                if ((int)entry >= 0 && (int)entry < Names.Length && !shown.Contains(entry))
                    shown.Add(entry);
        if (shown.Count > 0)
            return shown.ToArray();
        Match number = Regex.Match(participantId ?? string.Empty, @"\d+");
        int value = number.Success && int.TryParse(number.Value, out int parsed) && parsed > 0 ? parsed : 1;
        return LatinSquareConditions(value);
    }

    Condition[] MenuConditions()
    {
        Condition[] shown = StudyConditions();
        if (shown.Length > MaxMenuConditions)
            Array.Resize(ref shown, MaxMenuConditions);
        return shown;
    }

    Condition[] ActiveConditions() => IsDebugMode ? MenuConditions()
        : experimentOrder.Length > 0 ? experimentOrder : StudyConditions();

    // The first condition after the current one in the order (going round) that is not finished; false when all are.
    bool TryNextCondition(out Condition next)
    {
        Condition[] order = ActiveConditions();
        int at = Array.IndexOf(order, condition);
        for (int i = 1; i <= order.Length; i++)
        {
            next = order[(at + i + order.Length) % order.Length];
            if (next != condition && done[(int)next] < TrialsPerCondition)
                return true;
        }
        next = condition;
        return false;
    }

    void Choose(Condition chosen, bool automaticTransition = false)
    {
        if (!PreparePredefinedSequence(false))
            return;
        OpenLogs();
        condition = chosen;
        experimentTransition = !IsDebugMode && automaticTransition;
        // A finished condition chosen again starts again.
        if (done[Index] >= TrialsPerCondition)
            done[Index] = 0;
        bool fresh = done[Index] == 0;
        if (fresh)
            runs[Index]++;
        stage = Stage.Intro;
        reviewing = false;
        Log("condition_start", (fresh ? "from the first command" : "continuing at command " + (done[Index] + 1)) +
            "; " + DescribeCorrections(chosen) +
            "; pointing ray " + (showPointingRay ? "shown" : "hidden") + ", pointed target " + (showPointingTarget ? "shown" : "hidden") +
            "; " + DescribeStrategies());
        if (fresh && resetToysForEachCondition)
            ResetToys();
        ApplyPointing();
        if (vision != null)
            vision.Corrections = CorrectionsOf(chosen);
        voice.SetCommandInput(InputOf(chosen));
        // Pointing is practised once per session; the voice condition has no pointing, and where the finger only shows its
        // ray there is no choosing by pointing to practise.
        // Later Experiment conditions show a brief operation reminder; the full tutorial is only offered in Debug.
        if (!IsDebugMode || !NeedsPointingTutorial())
            ShowIntro();
        else
        {
            tutorialStep = 0;
            ShowTutorialStep(true);
        }
        ShowHud();
    }

    bool NeedsPointingTutorial() => condition != Condition.Voice && !RayOnly(condition) && !pointingPracticed;

    static bool IsCorrection(Condition shown) =>
        shown == Condition.PostHoc || shown == Condition.DuringNoFeedback || shown == Condition.DuringWithFeedback;

    // Voice and gestures together with the finger only showing its ray (Point With Ray Only).
    bool RayOnly(Condition shown) => pointWithRayOnly && InputOf(shown) == VoiceManager.CommandInput.VoiceAndGesture;

    static VoiceManager.CommandInput InputOf(Condition shown) =>
        shown == Condition.Voice ? VoiceManager.CommandInput.Voice
        : shown == Condition.Gesture ? VoiceManager.CommandInput.Gesture : VoiceManager.CommandInput.VoiceAndGesture;

    // How the drone takes corrections in a condition (SceneVisionCorrections).
    static SceneVision.CorrectionMode CorrectionsOf(Condition shown) =>
        shown == Condition.PostHoc ? SceneVision.CorrectionMode.AfterTask
        : shown == Condition.DuringNoFeedback ? SceneVision.CorrectionMode.WhileWorking
        : shown == Condition.DuringWithFeedback ? SceneVision.CorrectionMode.StopToListen : SceneVision.CorrectionMode.Default;

    static string DescribeCorrections(Condition shown)
    {
        switch (CorrectionsOf(shown))
        {
            case SceneVision.CorrectionMode.AfterTask:
                return "corrections after the task (not heard while the drone works; it then does the task again)";
            case SceneVision.CorrectionMode.WhileWorking:
                return "corrections while the drone works (heard; it neither stops nor turns nor answers)";
            case SceneVision.CorrectionMode.StopToListen:
                return "corrections while the drone works (the trigger stops it, it turns to the participant and carries on when let go)";
            default:
                return "corrections by stop, a raised palm or a stare";
        }
    }

    // The experimenter's choice of what the participant sees of their pointing.
    void ApplyPointing()
    {
        bool region = pointWithRayOnly && usePointingSelectionRegion && handAndRayInView;
        if (hands != null)
        {
            hands.showPointer = showPointingRay && !region;
            hands.ConfigureSelectionRegion(region, selectionRegionRadiusMeters, selectionFloorHeight);
        }
        if (vision != null)
            vision.ShowPointingFeedback = showPointingTarget;
    }

    // The pointing assist goes to SceneVision; VoiceManager reads the microphone strategy from here
    // itself. A change during a condition is logged.
    void ApplyStrategies()
    {
        bool regionInUse = pointWithRayOnly && usePointingSelectionRegion && handAndRayInView;
        if (vision != null)
        {
            vision.PointingHelp = pointingAssist;
            vision.RayOnly = pointWithRayOnly;
            vision.UsePointingSelectionRegion = regionInUse;
            vision.HandAndRayInView = handAndRayInView;
            vision.RayEndInWords = rayEndInWords;
        }
        if (hands != null)
        {
            hands.showPointer = showPointingRay && !regionInUse;
            hands.ConfigureSelectionRegion(regionInUse, selectionRegionRadiusMeters, selectionFloorHeight);
        }
        if (strategiesApplied && pointingAssist == appliedAssist && microphoneAlwaysOpen == appliedMicrophone &&
            handAndRayInView == appliedHandAndRay && rayEndInWords == appliedRayEnd &&
            reopenMicrophoneWhenPutOn == appliedReopen && pointWithRayOnly == appliedRayOnly &&
            usePointingSelectionRegion == appliedSelectionRegion &&
            Mathf.Approximately(selectionRegionRadiusMeters, appliedSelectionRegionRadius) &&
            Mathf.Approximately(selectionFloorHeight, appliedSelectionFloorHeight))
            return;
        if (strategiesApplied && stage != Stage.Menu)
            Log("strategies_changed", DescribeStrategies());
        strategiesApplied = true;
        appliedAssist = pointingAssist;
        appliedMicrophone = microphoneAlwaysOpen;
        appliedHandAndRay = handAndRayInView;
        appliedRayEnd = rayEndInWords;
        appliedReopen = reopenMicrophoneWhenPutOn;
        appliedRayOnly = pointWithRayOnly;
        appliedSelectionRegion = usePointingSelectionRegion;
        appliedSelectionRegionRadius = selectionRegionRadiusMeters;
        appliedSelectionFloorHeight = selectionFloorHeight;
    }

    string DescribeStrategies()
    {
        bool regionInUse = pointWithRayOnly && usePointingSelectionRegion && handAndRayInView;
        return "voice and pointing " + (pointWithRayOnly ? "with the ray only (no √; " +
                (regionInUse ? "VLM starts searching in a fixed " + Mathf.Max(.015f, selectionRegionRadiusMeters).ToString("0.00", CultureInfo.InvariantCulture) +
                    " m radius region centred on the floor projection; one best image-grounded target per input"
                    : "current pointing goes with the words and image") + ")"
                : "chooses by resting the finger (√)") +
            ", pointing assist " + pointingAssist + ", microphone " + (microphoneAlwaysOpen ? "always open (muted until a trigger is held)"
            : "opened per condition") + ", fresh view captured for every command and descriptive reply" +
            ", hand and ray " + (handAndRayInView ? "in the model's picture" + (rayEndInWords ? " (ray end also in words)" : string.Empty)
                : "not in the model's picture") + ", microphone " + (reopenMicrophoneWhenPutOn ? "reopened when the headset is put on"
                : "kept when the headset is put on");
    }

    // ---------- Before the commands ----------

    void ShowIntro()
    {
        stage = Stage.Intro;
        PauseGestures(true, false);
        main.pressDelaySeconds = experimentTransition ? Mathf.Max(Settings.buttonDelaySeconds, breakSeconds) : Settings.buttonDelaySeconds;
        string text = Fill(IsDebugMode ? IntroText()
            : Texts.experimentCommandControlsText + "\n\n" + ExperimentOperationText(condition));
        main.Show(Eye, hands, Fill(Texts.introTitle), text,
            Button(Texts.startButton, Texts.startButtonDetail, Key.F6));
    }

    // What the participant reads before the condition's trials (also on the pointing tutorial's last page); with the ray
    // only, the versions without choosing by pointing.
    string IntroText() => IntroText(condition);

    // Experiment's opening page and automatic condition changes use operations only. Debug keeps the full tutorials.
    string ExperimentOperationText(Condition about)
    {
        switch (about)
        {
            case Condition.PostHoc: return Texts.experimentPostHocControlsText;
            case Condition.DuringNoFeedback: return Texts.experimentDuringNoFeedbackControlsText;
            case Condition.DuringWithFeedback: return Texts.experimentDuringWithFeedbackControlsText;
            // Retain the optional earlier input conditions if an experimenter puts them back into Condition Order.
            default: return IntroText(about).Replace("{next}", string.Empty);
        }
    }

    string IntroText(Condition about)
    {
        bool rayOnly = RayOnly(about);
        switch (about)
        {
            case Condition.Voice: return Texts.introText;
            case Condition.Gesture: return Texts.gestureReadyText;
            case Condition.VoiceAndGesture: return rayOnly ? Texts.voiceAndGestureRayText : Texts.voiceAndGestureReadyText;
            case Condition.PostHoc: return rayOnly ? Texts.postHocRayIntroText : Texts.postHocIntroText;
            case Condition.DuringNoFeedback: return rayOnly ? Texts.duringNoFeedbackRayIntroText : Texts.duringNoFeedbackIntroText;
            default: return rayOnly ? Texts.duringWithFeedbackRayIntroText : Texts.duringWithFeedbackIntroText;
        }
    }

    // A hands-on tutorial in practice mode: the drone asks as in the study, but a toy and box pointed at only pass the
    // step; nothing moves.
    void ShowTutorialStep(bool place)
    {
        stage = Stage.Tutorial;
        PauseGestures(false, true);
        string title, text;
        StudyPanel.Button[] buttons = { Button(Texts.skipButton, Texts.skipButtonDetail, Key.F7) };
        switch (tutorialStep)
        {
            case 0:
                title = Texts.pointTitle;
                text = Texts.pointText + (handsSeenShown ? string.Empty : Line(Texts.noHandSeen));
                break;
            case 1:
                title = Texts.toyTitle;
                text = Texts.toyText;
                break;
            case 2:
                title = Texts.boxTitle;
                text = Texts.boxText;
                break;
            default:
                title = Texts.readyTitle;
                text = IntroText();
                buttons = new[]
                {
                    Button(Texts.startButton, Texts.startButtonDetail, Key.F6),
                    Button(Texts.practiceAgainButton, Texts.practiceAgainButtonDetail, Key.F7)
                };
                break;
        }
        if (place)
            main.Show(Eye, hands, Fill(title), Fill(text), buttons);
        else
            main.SetContent(Fill(title), Fill(text), buttons);
    }

    void OnPracticeToy(Transform toy)
    {
        if (stage != Stage.Tutorial)
            return;
        Log("practice_toy", toy.name);
        if (tutorialStep < 2)
        {
            tutorialStep = 2;
            ShowTutorialStep(false);
        }
    }

    void OnPracticeBox(Transform toy, Transform box)
    {
        if (stage != Stage.Tutorial)
            return;
        Log("practice_box", toy.name + " -> " + box.name);
        if (tutorialStep < TutorialSteps)
        {
            tutorialStep = TutorialSteps;
            ShowTutorialStep(false);
        }
    }

    // ---------- The commands ----------

    void BeginCommand()
    {
        // Finish any previous attempt's observation before its reset/cancel callbacks run.
        taskTraceOpen = false;
        if (usePredefinedTasks && !PreparePredefinedSequence(false))
            return;
        ClearPredefinedTrial();
        // Restore the toy layout at trial boundaries; the drone continues from its current position.
        if (usePredefinedTasks)
            ResetPredefinedRoom();
        stage = Stage.Command;
        experimentTransition = false;
        reviewing = false;
        PauseGestures(false, false);
        main.Hide();
        commandStartedSeconds = Time.realtimeSinceStartupAsDouble;
        commandStartedClock = TimelineUtc(commandStartedSeconds);
        nextStateSampleAt = Time.unscaledTime;
        inputs = pointings = pointingErrors = changes = clarifications = failures = cancels = stops = 0;
        corrections = lateCorrections = unclearCorrections = 0;
        firstCorrectionSeconds = -1f;
        taskStarted = false;
        initialSource = initialDestination = null;
        plannedError = string.Empty;
        offsetSum = 0f;
        StudyTask task = TaskFor(done[Index] + 1);
        BeginTaskTrace(task);
        // Forget prior corrections. The study no longer injects a planned toy or box error in either mode.
        if (vision != null)
            vision.BeginTrial(null, null);
        if (usePredefinedTasks && !BeginPredefinedTrial())
            return;
        Log("command_start", task != null ? Describe(task) : string.Empty);
        ShowHud();
        if (usePredefinedTasks)
            ShowPredefinedReady();
    }

    // The drone reports its task done. Correct afterwards: the trial ends only once the participant has checked the
    // result and said it is right (OnResultConfirmed); a correction makes the drone do it again first.
    void OnCommandFinished(bool succeeded, string detail)
    {
        if (stage == Stage.CorrectionPractice)
        {
            OnCorrectionPracticeFinished(succeeded, detail);
            return;
        }
        if (stage != Stage.Command || !succeeded || condition == Condition.PostHoc)
            return;
        FinishTrial();
    }

    void OnResultConfirmed()
    {
        if (stage == Stage.CorrectionPractice)
        {
            QueueCorrectionPracticeResult(true, "Participant confirmed the practice result.");
            return;
        }
        if (stage != Stage.Command || condition != Condition.PostHoc)
            return;
        reviewing = false;
        FinishTrial();
    }

    // A trial done: "n of 5 done" and Continue; after the condition's last, a break before the next condition in the
    // order, or the end when all are done.
    void FinishTrial()
    {
        if (!CanCompletePredefinedTrial())
            return;
        CompletePredefinedTrial();
        done[Index]++;
        WriteTrial("completed");
        stage = Stage.CommandDone;
        Log("command_done", done[Index] + " / " + TrialsPerCondition);
        PauseGestures(true, false);
        if (done[Index] < TrialsPerCondition)
            main.Show(Eye, hands, Fill(Texts.commandDoneTitle), Fill(Texts.commandDoneText),
                Button(Texts.continueButton, Texts.continueButtonDetail, Key.F6));
        else
        {
            Log("condition_done", Names[Index]);
            if (!IsDebugMode && IsCorrection(condition))
            {
                // Let the old task's completion callbacks finish before showing the form.
                stage = Stage.QuestionnairePending;
                transitionFrame = Time.frameCount;
                main.Hide();
                hud.Hide();
                return;
            }
            ContinueAfterCondition();
            return;
        }
        UpdateHud();
    }

    // Questionnaire submission reaches the same transition as the original condition completion.
    void ContinueAfterCondition()
    {
        if (TryNextCondition(out nextCondition))
        {
            if (!IsDebugMode)
            {
                // Keep the old correction mode until its completion callback's stack has unwound.
                stage = Stage.Transition;
                transitionFrame = Time.frameCount;
                Log("condition_transition", "next: " + Names[(int)nextCondition]);
                main.Hide();
                hud.Hide();
                return;
            }
            stage = Stage.Break;
            Log("break", "next: " + Names[(int)nextCondition]);
            main.Show(Eye, hands, Fill(Texts.breakTitle), Fill(Texts.breakText),
                Button(Texts.continueButton, Texts.continueButtonDetail, Key.F6));
        }
        else
        {
            if (!IsDebugMode)
            {
                bool allCorrectionFormsSaved = true;
                foreach (Condition entry in CorrectionConditions)
                    allCorrectionFormsSaved &= questionnaireConditions.Contains(entry);
                if (allCorrectionFormsSaved)
                    ShowQuestionnaire(true);
                else
                    CompleteExperiment();
                return;
            }
            bool several = MenuConditions().Length > 1;
            main.Show(Eye, hands, Fill(several ? Texts.allConditionsDoneTitle : Texts.conditionDoneTitle),
                Fill(several ? Texts.allConditionsDoneText : Texts.conditionDoneText),
                Button(Texts.backToMenuButton, Texts.backToMenuButtonDetail, Key.F6));
        }
        UpdateHud();
    }

    void ShowQuestionnaire(bool comparative)
    {
        stage = Stage.Questionnaire;
        reviewing = confirmingExit = false;
        PauseGestures(true, false);
        main.Hide();
        hud.Hide();
        Condition[] order = ActiveConditions();
        var metadata = new StudyQuestionnaireMetadata
        {
            participantId = sessionParticipantId,
            sessionId = logSessionId,
            interfaceMode = IsDebugMode ? "Debug" : "Experiment",
            condition = comparative ? "All conditions" : Names[Index],
            conditionRun = comparative ? 0 : runs[Index],
            conditionOrder = string.Join(" -> ", Array.ConvertAll(order, entry => Names[(int)entry])),
            conditionPosition = comparative ? 0 : Array.IndexOf(order, condition) + 1
        };
        questionnaireResponse = new StudyQuestionnaireResponse(metadata, comparative);
        questionnaire.pressDelaySeconds = Settings.buttonDelaySeconds;
        LogQuestionnaireEvent(comparative ? "comparative_questionnaire_start" : "condition_questionnaire_start",
            questionnaireResponse.QuestionnaireId);
        if (comparative)
            questionnaire.Show(Eye, hands, questionnaireResponse, "Compare the three methods");
        else
            OpenWebQuestion();
    }

    void OnQuestionnaireSubmitted()
    {
        if (stage != Stage.Questionnaire || questionnaireResponse == null)
            return;
        bool comparative = questionnaireResponse.Comparative;
        if (!StudyQuestionnaireCsvStore.TrySave(questionnaireDirectory, questionnaireResponse,
                out string path, out string error))
        {
            if (comparative)
                questionnaire.ShowSaveError();
            else
                questionnaireWeb.Complete(false, "Your response could not be saved. Please submit again or ask the researcher for help.");
            Debug.LogError("[UserStudy] Cannot save questionnaire: " + error);
            return;
        }
        LogQuestionnaireEvent(comparative ? "comparative_questionnaire_saved" : "condition_questionnaire_saved",
            questionnaireResponse.QuestionnaireId + "; " + Path.GetFileName(path));
        Debug.Log("[UserStudy] Questionnaire saved: " + path);
        QueueExcelExport(path);
        if (!comparative)
            questionnaireWeb.Complete(true, "Your responses have been saved. Please return to the experiment application to continue.");
        questionnaire.Hide();
        main.Hide();
        questionnaireResponse = null;
        if (comparative)
            CompleteExperiment(congratulate: true);
        else
        {
            questionnaireConditions.Add(condition);
            ContinueAfterCondition();
        }
    }

    void OpenWebQuestion()
    {
        if (questionnaireResponse == null || questionnaireResponse.Comparative) return;
        bool opened = questionnaireWeb.TryOpen(questionnaireResponse, out string error);
        questionnaire.Hide();
        string instructions = opened
            ? "Please complete all " + questionnaireResponse.QuestionCount + " questions in the web browser on this computer.\nYou may remove the headset. Return here after your answers are saved to continue."
            : "The questionnaire page could not be opened. Select Open browser to retry, or ask the researcher for help.";
        main.Show(Eye, hands, "Condition " + questionnaireResponse.ConditionId + " questionnaire",
            instructions + (opened ? "\n\n" + questionnaireWeb.Url : string.Empty), new StudyPanel.Button("Open browser"));
        if (opened)
            LogQuestionnaireEvent("condition_questionnaire_web_open", questionnaireResponse.QuestionnaireId);
        else
            Debug.LogError("[UserStudy] Cannot open web questionnaire: " + error);
    }

    void OnWebRatingsAnswered(IReadOnlyDictionary<string, int> ratings)
    {
        if (stage != Stage.Questionnaire || questionnaireResponse == null || questionnaireResponse.Comparative)
        {
            questionnaireWeb.Complete(false, "This questionnaire is no longer active.");
            return;
        }
        if (ratings == null || ratings.Count != questionnaireResponse.QuestionCount)
        {
            questionnaireWeb.Complete(false, "Please answer all " + questionnaireResponse.QuestionCount + " questions before submitting.");
            return;
        }
        foreach (StudyQuestionnaireQuestion question in questionnaireResponse.Questions)
            if (!ratings.TryGetValue(question.Id, out int rating) || !question.IsValidRating(rating))
            {
                questionnaireWeb.Complete(false, "Please select a valid answer for every question.");
                return;
            }
        for (int index = 0; index < questionnaireResponse.QuestionCount; index++)
            questionnaireResponse.SetRating(index, ratings[questionnaireResponse.Questions[index].Id]);
        OnQuestionnaireSubmitted();
    }

    void CompleteExperiment(bool congratulate = false)
    {
        stage = Stage.Completed;
        LogQuestionnaireEvent("experiment_complete", "all in-app experiment steps completed");
        hud.Hide();
        string message = Fill(Texts.experimentCompleteText);
        if (congratulate) message = "Congratulations!\n" + message;
        main.Show(Eye, hands, Fill(Texts.experimentCompleteTitle), message,
            Button(Texts.experimentFinishButton, Texts.experimentFinishButtonDetail, Key.F6));
    }

    // A separate event writer must not strand an already saved form or turn its web receipt into a failure.
    void LogQuestionnaireEvent(string kind, string detail)
    {
        try { Log(kind, detail); }
        catch (Exception exception)
        {
            Debug.LogWarning("[UserStudy] Questionnaire CSV remains saved; cannot update event log: " + exception.Message);
        }
        finally
        {
            // The questionnaire CSV has its own successful save even when the event writer is unavailable.
            if (kind == "condition_questionnaire_saved" || kind == "comparative_questionnaire_saved")
                PublishDashboard();
        }
    }

    // A toy or box chosen by pointing: how far off the finger was, and whether it was the one meant.
    void OnTargetPointed(Transform target, bool isBox, float offset)
    {
        if (stage != Stage.Command)
            return;
        pointings++;
        offsetSum += offset;
        StudyTask task = TaskFor(done[Index] + 1);
        Transform meant = task == null ? null : isBox ? task.box : task.toy;
        if (meant == null || target == meant)
            return;
        pointingErrors++;
        Log("pointing_error", (isBox ? "box " : "toy ") + target.name + " chosen, " + meant.name + " meant");
    }

    void OnMainPressed(int button)
    {
        switch (stage)
        {
            case Stage.ModeSelect:
                if (button == 0)
                {
                    SetInterfaceMode(InterfaceMode.Debug);
                    ShowConditionMenu();
                }
                else if (button == 1)
                {
                    SetInterfaceMode(InterfaceMode.Experiment);
                    StartExperimentIntroduction();
                }
                else
                    return;
                break;
            case Stage.ConfigurationError:
                ShowModeSelector();
                break;
            case Stage.ParticipantSetup:
                OnParticipantSetupPressed(button);
                break;
            case Stage.MicrophoneCheck:
                OnStudyMicrophoneCheckPressed(button);
                break;
            case Stage.ExperimentIntro:
                if (!microphoneVerifiedForSession) { ShowStudyMicrophoneCheck(); return; }
                BeginExperimentConditions();
                break;
            case Stage.CorrectionPracticeIntro:
                BeginCorrectionPractice();
                break;
            case Stage.CorrectionPracticeDone:
                ContinueCorrectionPractice();
                break;
            case Stage.Menu:
                Condition[] shown = MenuConditions();
                if (button >= 0 && button < shown.Length)
                    Choose(shown[button]);
                else if (button == shown.Length)
                    ShowModeSelector();
                break;
            case Stage.Intro:
                BeginConditionAfterIntroduction();
                break;
            case Stage.TrialReady:
                StartPredefinedRobot();
                break;
            case Stage.Break:
                Choose(nextCondition);
                break;
            case Stage.Tutorial:
                if (tutorialStep < TutorialSteps)
                {
                    Log("tutorial_skipped", "at step " + (tutorialStep + 1));
                    tutorialStep = TutorialSteps;
                    ShowTutorialStep(false);
                }
                else if (button == 0)
                {
                    Log("tutorial_done", string.Empty);
                    pointingPracticed = true;
                    BeginCommand();
                }
                else
                {
                    tutorialStep = 1;
                    ShowTutorialStep(false);
                }
                break;
            case Stage.CommandDone:
                if (done[Index] >= TrialsPerCondition)
                    ExitToMenu();
                else
                    BeginCommand();
                break;
            case Stage.Completed:
                ExitToMenu();
                break;
            case Stage.Questionnaire:
                if (button == 0)
                    OpenWebQuestion();
                break;
        }
    }

    // ---------- The Menu button ----------

    void ShowHud()
    {
        confirmingExit = false;
        bool hideText = hideTrialStatusText && stage == Stage.Command && !microphoneNotice;
        // Keep the HUD canvas and its Menu / result buttons visible; only blank its title and body during a trial.
        hud.Show(Eye, hands, hideText ? string.Empty : HudTitle(), hideText ? string.Empty : HudText(), HudButtons());
    }

    void UpdateHud()
    {
        confirmingExit = false;
        bool hideText = hideTrialStatusText && stage == Stage.Command && !microphoneNotice;
        // SetContent keeps the panel active and updates buttons even when the study text is blank.
        hud.SetContent(hideText ? string.Empty : HudTitle(), hideText ? string.Empty : HudText(), HudButtons());
    }

    // The microphone gave no sound: the small panel says what to do (it shows in every stage of a condition).
    void OnMicrophoneTrouble(bool trouble)
    {
        microphoneNotice = trouble;
        if (confirmingExit) return;
        if (CorrectionPracticeActive || stage == Stage.Intro || stage == Stage.Tutorial || stage == Stage.TrialReady || stage == Stage.Command ||
            stage == Stage.CommandDone || stage == Stage.Break)
            UpdateHud();
    }

    // Short enough for one line of the small panel; the condition and the instruction go below it.
    string HudTitle()
    {
        if (microphoneNotice)
            return Fill(Texts.microphoneTroubleTitle);
        if (CorrectionPracticeActive) return "Correction practice";
        return Fill(stage == Stage.Command ? (reviewing ? Texts.hudReviewTitle : Texts.hudCommandTitle)
            : stage == Stage.CommandDone || stage == Stage.Break ? Texts.hudDoneTitle
            : stage == Stage.Tutorial ? Texts.hudTutorialTitle : Texts.hudIntroTitle);
    }

    string HudText()
    {
        if (microphoneNotice)
            return MicrophoneRecoveryInstructions + "\nInput: " + (voice != null ? voice.MicrophoneDevice : "unavailable");
        if (CorrectionPracticeActive) return CorrectionPracticePrompt();
        if (usePredefinedTasks && activePredefinedTrial != null && (stage == Stage.Command || stage == Stage.TrialReady))
            return PredefinedTaskPrompt();
        return Fill(stage == Stage.Command ? Texts.hudCommandText : Texts.hudText);
    }

    // Menu; while the participant checks the drone's result (Correct afterwards), Right √ before it.
    StudyPanel.Button[] HudButtons()
    {
        StudyPanel.Button menu = IsDebugMode ? Button(Texts.menuButton, Texts.menuButtonDetail, Key.F9)
            : Button(Texts.experimentExitButton, Texts.experimentExitButtonDetail, Key.F9);
        var buttons = new List<StudyPanel.Button>();
        if (reviewing) buttons.Add(Button(Texts.rightButton, Texts.rightButtonDetail, Key.F6));
        buttons.Add(menu);
        if (microphoneNotice)
            buttons.Add(new StudyPanel.Button("Retry microphone", "Reopen the input, then hold a trigger and try again (F7)", Key.F7));
        return buttons.ToArray();
    }

    void OnHudPressed(int button)
    {
        if (!confirmingExit && microphoneNotice && button == (reviewing ? 2 : 1))
        {
            voice?.RetryMicrophone();
            Log("microphone_retry_requested", "participant requested input recovery; robot state unchanged");
            return;
        }
        if (!confirmingExit && reviewing && button == 0)
        {
            // Right confirms the completed result, as a spoken yes does.
            if (vision != null)
                vision.ConfirmResult("the Right button");
            return;
        }
        if (!confirmingExit)
        {
            confirmingExit = true;
            confirmAt = Time.unscaledTime;
            hud.SetContent(Fill(IsDebugMode ? Texts.confirmTitle : Texts.experimentExitTitle),
                Fill(IsDebugMode ? Texts.confirmText : Texts.experimentExitText),
                Button(IsDebugMode ? Texts.yesButton : Texts.experimentConfirmExitButton, Texts.yesButtonDetail, Key.F9),
                Button(IsDebugMode ? Texts.noButton : Texts.experimentKeepGoingButton, Texts.noButtonDetail, Key.F7));
            return;
        }
        if (button == 0)
            ExitToMenu();
        else
            UpdateHud();
    }

    // Leaves the condition; VoiceManager switches to Ask At Start, which shows the menu again.
    void ExitToMenu()
    {
        questionnaire.Hide();
        questionnaireWeb.Close();
        if (stage == Stage.Command || stage == Stage.TrialReady)
            WriteTrial("abandoned");
        Log(IsDebugMode ? "exit_to_menu" : "experiment_exit", done[Index] + " / " + TrialsPerCondition + " done in " + Names[Index]);
        stage = Stage.Menu;
        reviewing = false;
        ResetCorrectionPractice();
        ClearPredefinedTrial();
        if (vision != null)
        {
            vision.AbortInteraction();
            vision.Corrections = SceneVision.CorrectionMode.Default;
        }
        PauseGestures(true, false);
        main.Hide();
        hud.Hide();
        voice.SetCommandInput(VoiceManager.CommandInput.AskAtStart);
    }

    void Update()
    {
        UpdateParticipantSetup();
        UpdateStudyMicrophoneCheck();
        UpdatePredefinedTrial();
        UpdateCorrectionPractice();
        // The delay, placements and strategies as set now, also when changed during Play mode. The break between
        // conditions lasts at least breakSeconds.
        if (main != null)
        {
            hud.pressDelaySeconds = Settings.buttonDelaySeconds;
            main.pressDelaySeconds = stage == Stage.Break || (stage == Stage.Intro && experimentTransition)
                ? Mathf.Max(Settings.buttonDelaySeconds, breakSeconds) : Settings.buttonDelaySeconds;
            main.placement = panelPlacement;
            hud.placement = menuButtonPlacement;
        }
        if (stage == Stage.Transition && Time.frameCount > transitionFrame)
        {
            Choose(nextCondition, true);
            return;
        }
        if (stage == Stage.QuestionnairePending && Time.frameCount > transitionFrame)
        {
            ShowQuestionnaire(false);
            return;
        }
        if (QuestionnaireActive || ParticipantSetupActive || MicrophoneCheckActive)
            return;
        // The menu has room for four condition buttons; when all four slots are used, F7 still opens mode selection.
        if (stage == Stage.Menu && MenuConditions().Length >= MaxMenuConditions && Keyboard.current != null &&
            Keyboard.current.f7Key.wasPressedThisFrame)
        {
            ShowModeSelector();
            return;
        }
        ApplyStrategies();
        if (stage == Stage.Command && Time.unscaledTime >= nextStateSampleAt)
        {
            nextStateSampleAt = Time.unscaledTime + StudyEventLogPolicy.StateSampleSeconds;
            Log("state_sample", string.Empty);
        }
        // Correct afterwards: Right √ shows while the drone waits for the check, not while it does the task again.
        bool review = (stage == Stage.Command || stage == Stage.CorrectionPractice) && vision != null && vision.AwaitingReview;
        if (review != reviewing)
        {
            reviewing = review;
            UpdateHud();
        }
        if (confirmingExit && Time.unscaledTime - confirmAt > ConfirmSeconds)
            UpdateHud();
        if (stage != Stage.Tutorial || tutorialStep != 0 || hands == null)
            return;
        bool seen = hands.AnyHandTracked || hands.IsPointing;
        if (seen != handsSeenShown)
        {
            handsSeenShown = seen;
            ShowTutorialStep(false);
        }
        if (!hands.IsPointing)
            pointingSince = -1f;
        else if (pointingSince < 0f)
            pointingSince = Time.time;
        else if (Time.time - pointingSince >= TutorialPointSeconds)
        {
            Log("practice_point", string.Empty);
            tutorialStep = 1;
            ShowTutorialStep(false);
        }
    }

    void PauseGestures(bool paused, bool practice)
    {
        if (vision == null)
            return;
        vision.GesturePractice = practice;
        vision.GesturesPaused = paused;
    }

    // The experimenter's task for a trial of the current condition, if any.
    StudyTask TaskFor(int number) => TaskFor(condition, number);

    StudyTask TaskFor(Condition about, int number)
    {
        if (usePredefinedTasks)
            return PredefinedTaskFor(about, number);
        StudyTask[] tasks;
        switch (about)
        {
            case Condition.Voice: tasks = voiceTasks; break;
            case Condition.Gesture: tasks = gestureTasks; break;
            case Condition.VoiceAndGesture: tasks = voiceAndGestureTasks; break;
            case Condition.PostHoc: tasks = postHocTasks; break;
            case Condition.DuringNoFeedback: tasks = duringNoFeedbackTasks; break;
            default: tasks = duringWithFeedbackTasks; break;
        }
        return tasks != null && number >= 1 && number <= tasks.Length ? tasks[number - 1] : null;
    }

    // ---------- The texts ----------

    // A text of the panels with its placeholders filled in, for the current condition or the one given (the menu).
    string Fill(string text) => Fill(text, condition);

    string Fill(string text, Condition about)
    {
        int count = done[(int)about];
        string instruction = TaskFor(about, count + 1)?.instruction?.Trim();
        bool hasTask = !string.IsNullOrEmpty(instruction);
        // First the placeholders that bring in other texts, then those these may contain.
        return (text ?? string.Empty)
            .Replace("{progress}", count >= TrialsPerCondition ? Texts.allDone : count > 0 ? Texts.partlyDone : Texts.notStarted)
            .Replace("{ray}", showPointingRay ? Texts.rayShown : Texts.rayHidden)
            .Replace("{hold}", showPointingTarget ? Texts.holdWithBar : Texts.holdWithoutBar)
            .Replace("{next}", hasTask ? Line(Texts.nextTask) : string.Empty)
            .Replace("{task}", hasTask ? instruction : Texts.anyTask)
            .Replace("{total}", TrialsPerCondition.ToString(CultureInfo.InvariantCulture))
            .Replace("{done}", count.ToString(CultureInfo.InvariantCulture))
            .Replace("{n}", (count + 1).ToString(CultureInfo.InvariantCulture))
            .Replace("{condition}", DisplayName(about))
            .Replace("{nextCondition}", DisplayName(nextCondition))
            .Replace("{participant}", participantId)
            .Replace("{order}", string.Join(" → ", Array.ConvertAll(ActiveConditions(), DisplayName)));
    }

    // The name shown on the panels; the logs keep Names.
    string DisplayName(Condition shown)
    {
        switch (shown)
        {
            case Condition.Voice: return Texts.voiceName;
            case Condition.Gesture: return Texts.gestureName;
            case Condition.VoiceAndGesture: return Texts.voiceAndGestureName;
            case Condition.PostHoc: return Texts.postHocName;
            case Condition.DuringNoFeedback: return Texts.duringNoFeedbackName;
            default: return Texts.duringWithFeedbackName;
        }
    }

    // Below the name on the condition's menu button.
    string ButtonText(Condition shown)
    {
        switch (shown)
        {
            case Condition.Voice: return Texts.voiceButtonText;
            case Condition.Gesture: return Texts.gestureButtonText;
            case Condition.VoiceAndGesture: return Texts.voiceAndGestureButtonText;
            case Condition.PostHoc: return Texts.postHocButtonText;
            case Condition.DuringNoFeedback: return Texts.duringNoFeedbackButtonText;
            default: return Texts.duringWithFeedbackButtonText;
        }
    }

    StudyPanel.Button Button(string label, string detail, Key key)
    {
        return new StudyPanel.Button(Fill(label), Fill(detail), key);
    }

    // The text on a new line; nothing when it is empty.
    static string Line(string text)
    {
        return string.IsNullOrEmpty(text) ? string.Empty : "\n" + text;
    }

    static string Describe(StudyTask task)
    {
        return (task.instruction ?? string.Empty).Trim() +
            (task.toy != null || task.box != null ? " [" + Meant(task) + "]" : string.Empty) +
            (task.wrongToy != null || task.wrongBox != null
                ? " {planned error: " + (task.wrongToy != null ? task.wrongToy.name : "-") + " / " +
                  (task.wrongBox != null ? task.wrongBox.name : "-") + "}"
                : string.Empty);
    }

    static string Meant(StudyTask task)
    {
        return (task.toy != null ? task.toy.name : "any toy") + " -> " + (task.box != null ? task.box.name : "any box");
    }

    // ---------- The room ----------

    // Every movable toy where it lies at the start of Play mode, so each condition can begin with the same room.
    void RememberToys()
    {
        Transform drone = vision != null && vision.robotMove != null ? vision.robotMove.transform : null;
        foreach (Rigidbody body in FindObjectsByType<Rigidbody>(FindObjectsSortMode.None))
            if (!body.isKinematic && (drone == null || !body.transform.IsChildOf(drone)))
                startPoses.Add(new ToyPose
                {
                    body = body,
                    parent = body.transform.parent,
                    position = body.transform.localPosition,
                    rotation = body.transform.localRotation,
                    scale = body.transform.localScale,
                    gravity = body.useGravity,
                    kinematic = body.isKinematic
                });
        // Snapshot only whole movable objects with renderers. Keep the original reset list unchanged.
        foreach (ToyPose pose in startPoses)
        {
            Rigidbody body = pose.body;
            if (!OwnsToyCollider(body)) continue;
            bool grouped = false;
            for (Transform parent = body.transform.parent; parent != null; parent = parent.parent)
            {
                Rigidbody outer = parent.GetComponent<Rigidbody>();
                if (outer != null && !outer.isKinematic && OwnsToyCollider(outer))
                { grouped = true; break; }
            }
            if (grouped) continue;
            Renderer[] renderers = body.GetComponentsInChildren<Renderer>();
            if (renderers.Length > 0)
                loggedToys.Add(new LoggedToy { body = body, renderers = renderers });
        }
    }

    static bool OwnsToyCollider(Rigidbody body)
    {
        if (body == null) return false;
        foreach (Collider part in body.GetComponentsInChildren<Collider>())
            if (part.attachedRigidbody == body && !part.isTrigger)
                return true;
        return false;
    }

    void ResetToys()
    {
        // A toy the drone carries goes back to its own parent first.
        if (vision != null)
            vision.AbortInteraction();
        int moved = 0;
        foreach (ToyPose pose in startPoses)
        {
            if (pose.body == null)
                continue;
            Transform toy = pose.body.transform;
            if (toy.parent != pose.parent)
                toy.SetParent(pose.parent, false);
            if (!usePredefinedTasks && toy.localPosition == pose.position && toy.localRotation == pose.rotation)
                continue;
            if (usePredefinedTasks)
            {
                pose.body.isKinematic = pose.kinematic;
                pose.body.useGravity = pose.gravity;
                toy.localScale = pose.scale;
            }
            bool changed = toy.localPosition != pose.position || toy.localRotation != pose.rotation || toy.localScale != pose.scale;
            toy.localPosition = pose.position;
            toy.localRotation = pose.rotation;
            if (!pose.body.isKinematic)
            {
                pose.body.linearVelocity = Vector3.zero;
                pose.body.angularVelocity = Vector3.zero;
            }
            if (changed) moved++;
        }
        Physics.SyncTransforms();
        Log("toys_reset", moved + " of " + startPoses.Count + " toys moved back");
    }

    // ---------- The logs ----------

    void OnInteraction(string kind, string detail)
    {
        if (CorrectionPracticeActive)
        {
            TrackCorrectionPracticeInteraction(kind, detail);
            return;
        }
        TrackTaskTrace(kind, detail);
        TrackPredefinedInteraction(kind, detail);
        if (stage == Stage.Command)
            switch (kind)
            {
                case "command": inputs++; break;
                case "pointing_changed": case "rejected": changes++; break;
                case "clarification": case "candidate": clarifications++; break;
                case "cannot_execute": case "task_failed": failures++; break;
                case "cancelled": cancels++; break;
                case "stopped": stops++; break;
                case "task_started":
                    if (!taskStarted)
                    {
                        taskStarted = true;
                        initialSource = vision != null ? vision.TaskSource : null;
                        initialDestination = vision != null ? vision.TaskDestination : null;
                        firstTaskClock = TimelineUtc(Time.realtimeSinceStartupAsDouble);
                        firstTaskSeconds = Time.realtimeSinceStartupAsDouble;
                        Log("initial_selection", "source=" + (initialSource != null ? initialSource.name : "unknown") +
                            "; destination=" + (initialDestination != null ? initialDestination.name : "unknown"));
                    }
                    break;
                case "corrected":
                    corrections++;
                    if (firstCorrectionSeconds < 0f && taskStarted)
                        firstCorrectionSeconds = (float)(Time.realtimeSinceStartupAsDouble - firstTaskSeconds);
                    break;
                case "correction_too_late": lateCorrections++; break;
                case "correction_unclear": case "correction_failed": unclearCorrections++; break;
                case "planned_error": plannedError = detail; break;
            }
        Log(kind, detail);
    }

    static readonly Dictionary<string, string> CsvHeaderNames = new Dictionary<string, string>
    {
        ["participant"] = "参与者编号", ["session_id"] = "会话编号", ["condition"] = "实验条件",
        ["run"] = "该条件第几轮", ["trial"] = "试次编号", ["event_id"] = "事件序号",
        ["time_utc"] = "事件时间（UTC）", ["trial_elapsed_s"] = "试次开始后秒数", ["event"] = "事件类型",
        ["detail"] = "事件详情", ["utterance"] = "语音转写内容",
        ["user_position_x"] = "用户位置X（米）", ["user_position_y"] = "用户位置Y（米）", ["user_position_z"] = "用户位置Z（米）",
        ["user_rotation_x"] = "用户朝向四元数X", ["user_rotation_y"] = "用户朝向四元数Y", ["user_rotation_z"] = "用户朝向四元数Z", ["user_rotation_w"] = "用户朝向四元数W",
        ["drone_position_x"] = "无人机位置X（米）", ["drone_position_y"] = "无人机位置Y（米）", ["drone_position_z"] = "无人机位置Z（米）",
        ["drone_rotation_x"] = "无人机朝向四元数X", ["drone_rotation_y"] = "无人机朝向四元数Y", ["drone_rotation_z"] = "无人机朝向四元数Z", ["drone_rotation_w"] = "无人机朝向四元数W",
        ["drone_busy"] = "无人机是否正在执行任务（1是）", ["drone_awaiting_correction"] = "无人机是否等待纠正（1是）",
        ["source_name"] = "任务物体名称", ["source_position_x"] = "任务物体位置X（米）", ["source_position_y"] = "任务物体位置Y（米）", ["source_position_z"] = "任务物体位置Z（米）",
        ["source_rotation_x"] = "任务物体朝向四元数X", ["source_rotation_y"] = "任务物体朝向四元数Y", ["source_rotation_z"] = "任务物体朝向四元数Z", ["source_rotation_w"] = "任务物体朝向四元数W",
        ["destination_name"] = "目的地名称", ["destination_position_x"] = "目的地位置X（米）", ["destination_position_y"] = "目的地位置Y（米）", ["destination_position_z"] = "目的地位置Z（米）",
        ["destination_rotation_x"] = "目的地朝向四元数X", ["destination_rotation_y"] = "目的地朝向四元数Y", ["destination_rotation_z"] = "目的地朝向四元数Z", ["destination_rotation_w"] = "目的地朝向四元数W",
        ["ray_origin_x"] = "指向射线起点X（米）", ["ray_origin_y"] = "指向射线起点Y（米）", ["ray_origin_z"] = "指向射线起点Z（米）",
        ["ray_direction_x"] = "指向方向X", ["ray_direction_y"] = "指向方向Y", ["ray_direction_z"] = "指向方向Z",
        ["ray_hit_name"] = "射线命中的物体", ["ray_hit_x"] = "射线落点X（米）", ["ray_hit_y"] = "射线落点Y（米）", ["ray_hit_z"] = "射线落点Z（米）",
        ["selection_region_active"] = "本事件是否启用指向选区（1是）", ["selection_region_center_x"] = "选区中心X（米）", ["selection_region_center_y"] = "选区中心Y（米）", ["selection_region_center_z"] = "选区中心Z（米）",
        ["selection_region_half_angle_deg"] = "选区半角（度）", ["selection_region_radius_m"] = "选区半径（米）",
        ["model_name"] = "视觉模型名称", ["model_latency_ms"] = "模型请求耗时（毫秒）", ["model_object_label"] = "模型识别的物体描述",
        ["model_object_x"] = "模型物体点X（图像0至1000）", ["model_object_y"] = "模型物体点Y（图像0至1000）", ["model_destination_label"] = "模型识别的目的地描述",
        ["model_destination_x"] = "模型目的地点X（图像0至1000）", ["model_destination_y"] = "模型目的地点Y（图像0至1000）", ["toy_state_json"] = "关键时刻物体位姿（JSON；范围见说明）",
        ["command"] = "试次编号", ["started_utc"] = "试次开始时间（UTC）", ["seconds"] = "试次总耗时（秒）", ["result"] = "试次结果",
        ["inputs"] = "命令输入次数", ["pointings"] = "指向选择次数", ["pointing_errors"] = "错误指向次数", ["mean_pointing_offset_deg"] = "指向平均偏角（度）",
        ["changes"] = "目标更改次数", ["clarifications"] = "澄清次数", ["failures"] = "失败次数", ["cancels"] = "取消次数", ["stops"] = "停止次数",
        ["instruction"] = "给参与者的任务指令", ["meant"] = "预期物体与目的地", ["moved"] = "实际移动结果", ["toy_correct"] = "物体是否正确（yes/no）", ["box_correct"] = "目的地是否正确（yes/no）",
        ["planned_error"] = "预设错误", ["corrections"] = "纠正成功次数", ["late_corrections"] = "过晚到达的纠正次数", ["unclear_corrections"] = "未理解的纠正次数", ["first_correction_s"] = "首次纠正距任务开始秒数",
        ["initial_source_name"] = "首次执行选择的物体", ["initial_destination_name"] = "首次执行选择的目的地",
        ["initial_toy_correct"] = "首次选择物体是否正确（yes/no）", ["initial_box_correct"] = "首次选择目的地是否正确（yes/no）",
        ["initial_selection_error"] = "首次选择是否有错误（yes/no）",
        ["trial_uid"] = "本次试次尝试唯一ID", ["input_id"] = "用户输入或交互信号唯一ID",
        ["task_instruction"] = "本次任务原文（开始时冻结）", ["user_inputs_json"] = "按顺序收到的用户原话及处理状态（JSON）",
        ["selection_history_json"] = "意图、模型观察与实际执行选择轨迹（JSON）",
        ["final_source_name"] = "最后实际执行选择的玩具", ["final_destination_name"] = "最后实际执行选择的目的地",
        ["final_source_path"] = "最后实际执行玩具的原场景路径", ["final_destination_path"] = "最后实际执行目的地的场景路径",
        ["final_selection_status"] = "最后实际执行选择的状态（不代表落箱核验）",
        ["trial_id"] = "预定义试次ID", ["target_toy"] = "正确玩具路径", ["wrong_toy"] = "首次错误玩具路径",
        ["destination_box"] = "预定义目标箱路径", ["trial_attempt"] = "本试次尝试次数", ["monotonic_s"] = "会话统一时钟秒数",
        ["trial_state"] = "预定义任务状态", ["time_origin_utc"] = "统一时钟原点（UTC）",
        ["trial_start_s"] = "试次开始时刻（会话秒数）", ["robot_first_movement_s"] = "首次实际移动时刻（会话秒数）",
        ["wrong_toy_approach_s"] = "接近错误玩具时刻（会话秒数）", ["wrong_toy_grasp_s"] = "抓住错误玩具时刻（会话秒数）",
        ["user_correction_s"] = "首次纠正输入开始时刻（会话秒数）", ["correction_received_s"] = "首次收到纠正时刻（会话秒数）",
        ["robot_acknowledgement_s"] = "首次实际纠正确认反馈时刻（会话秒数）", ["target_toy_grasp_s"] = "抓住正确玩具时刻（会话秒数）",
        ["placement_s"] = "正确玩具在目标箱松爪时刻（会话秒数）", ["trial_completion_s"] = "试次完成时刻（会话秒数）",
        ["placement_verified"] = "完成时只读落箱核验（yes/no/NA；不改变松爪逻辑）",
        ["participant_number"] = "参与者序号", ["latin_square_row"] = "拉丁方行号（1至3）",
        ["schema_version"] = "问卷CSV结构版本", ["questionnaire_version"] = "问卷题目版本",
        ["mode"] = "运行模式（Debug/Experiment）", ["questionnaire_id"] = "问卷唯一编号",
        ["questionnaire_type"] = "问卷类型（条件后/最终比较）", ["condition_order"] = "本会话条件顺序",
        ["condition_position"] = "该条件在本会话中的顺序", ["question_id"] = "题目编号",
        ["question_category"] = "题目类别", ["question_text"] = "题目原文", ["response_type"] = "回答类型",
        ["rating"] = "原始评分（Trust/TLX 0至100；Control 1至7）", ["selected_option"] = "所选评分标签或条件选项",
        ["reverse_scored"] = "是否反向计分", ["scored_rating"] = "按反向规则处理后的分数",
        ["subscale_mean"] = "本问卷对应分量表计分均值", ["condition_id"] = "固定实验条件编号（A/B/C）",
        ["selected_condition"] = "比较题所选条件（与任务日志一致）", ["free_text"] = "网页开放题回答",
        ["answered_utc"] = "本题最后回答时间（UTC）", ["submitted_utc"] = "整份问卷提交时间（UTC）"
    };

    // Two horizontal title references; do not leave obsolete CSV copies in the log folder.
    static void WriteHeaderReferences(string folder, string eventHeader, string trialHeader)
    {
        WriteHorizontalHeaderReference(folder, "events", eventHeader);
        WriteHorizontalHeaderReference(folder, "commands", trialHeader);
    }

    static void WriteHorizontalHeaderReference(string folder, string fileType, string header)
    {
        string[] fields = header.Split(',');
        var chinese = new string[fields.Length];
        for (int i = 0; i < fields.Length; i++)
            chinese[i] = Csv(CsvHeaderNames.TryGetValue(fields[i], out string name) ? name : "其他字段");
        string contents = header + Environment.NewLine + string.Join(",", chinese) + Environment.NewLine;
        string temporary = Path.Combine(Path.GetTempPath(), "study-header-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.WriteAllText(temporary, contents, new UTF8Encoding(true));
            StudyExcelExport.WriteCsv(temporary, Path.Combine(folder, fileType + "_header_translation.xlsx"), 2);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    static string ResolveLogDirectory(string root, string configuredFolder)
    {
        string folder = (configuredFolder ?? string.Empty).Trim();
        if (folder.Length == 0 || folder.TrimEnd('/', '\\') == ".")
            folder = DefaultLogFolder;
        return Path.GetFullPath(Path.Combine(root, folder));
    }

    void OpenLogs()
    {
        if (events != null)
            return;
        try
        {
            string root = Application.isEditor ? Directory.GetParent(Application.dataPath).FullName : Application.persistentDataPath;
            string logRoot = ResolveLogDirectory(root, logFolder);
            string folder = Path.Combine(logRoot, IsDebugMode ? "Debug" : "Experiment");
            questionnaireDirectory = Path.Combine(folder, "Questionnaires");
            sessionParticipantId = participantId ?? string.Empty;
            CaptureParticipantLogMetadata();
            Directory.CreateDirectory(folder);
            string id = Regex.Replace(participantId ?? string.Empty, @"[^\w-]", "_");
            string stamp = DateTime.UtcNow.ToString("yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture);
            logSessionId = id + "_" + stamp;
            eventNumber = 0;
            string eventHeader = "participant,session_id,condition,run,trial,event_id,time_utc,trial_elapsed_s,event,detail,utterance," +
                "user_position_x,user_position_y,user_position_z,user_rotation_x,user_rotation_y,user_rotation_z,user_rotation_w," +
                "drone_position_x,drone_position_y,drone_position_z,drone_rotation_x,drone_rotation_y,drone_rotation_z,drone_rotation_w," +
                "drone_busy,drone_awaiting_correction,source_name,source_position_x,source_position_y,source_position_z," +
                "source_rotation_x,source_rotation_y,source_rotation_z,source_rotation_w,destination_name,destination_position_x," +
                "destination_position_y,destination_position_z,destination_rotation_x,destination_rotation_y,destination_rotation_z," +
                "destination_rotation_w,ray_origin_x,ray_origin_y,ray_origin_z,ray_direction_x,ray_direction_y,ray_direction_z," +
                "ray_hit_name,ray_hit_x,ray_hit_y,ray_hit_z,selection_region_active,selection_region_center_x," +
                "selection_region_center_y,selection_region_center_z,selection_region_half_angle_deg," +
                "selection_region_radius_m,model_name,model_latency_ms,model_object_label,model_object_x,model_object_y," +
                "model_destination_label,model_destination_x,model_destination_y,toy_state_json";
            string trialHeader = "participant,session_id,condition,run,command,started_utc,seconds,result,inputs,pointings,pointing_errors," +
                "mean_pointing_offset_deg,changes,clarifications,failures,cancels,stops,instruction,meant,moved,toy_correct,box_correct," +
                "planned_error,corrections,late_corrections,unclear_corrections,first_correction_s," +
                "initial_source_name,initial_destination_name,initial_toy_correct,initial_box_correct,initial_selection_error";
            eventHeader += PredefinedEventHeader;
            trialHeader += PredefinedTrialHeader;
            eventHeader += TaskTraceEventHeader;
            trialHeader += TaskTraceTrialHeader;
            eventCsvHeader = eventHeader;
            StartTimeline();
            eventLogPath = Path.Combine(folder, id + "_" + stamp + "_events.csv");
            trialLogPath = Path.Combine(folder, id + "_" + stamp + "_commands.csv");
            events = new StreamWriter(eventLogPath, false, new UTF8Encoding(true)) { AutoFlush = true };
            trials = new StreamWriter(trialLogPath, false, new UTF8Encoding(true)) { AutoFlush = true };
            events.WriteLine(eventHeader);
            eventBytesWritten = 3 + Encoding.UTF8.GetByteCount(eventHeader + Environment.NewLine);
            trials.WriteLine(trialHeader);
            try
            {
                WriteHeaderReferences(logRoot, eventHeader, trialHeader);
            }
            catch (Exception exception)
            {
                Debug.LogWarning("[UserStudy] Cannot update header references; CSV logging continues: " + exception.Message);
            }
            InitializeDashboard(logRoot);
            Debug.Log("[UserStudy] Logging to " + folder);
        }
        catch (Exception exception)
        {
            Debug.LogError("[UserStudy] Cannot write the study logs: " + exception.Message);
            CloseLogs();
        }
    }

    // One row per event: what happened, in which condition and command, and the seconds since the command began.
    void Log(string kind, string detail)
    {
        if (events == null || !StudyEventLogPolicy.ShouldKeepEvent(kind, eventBytesWritten))
            return;
        bool practice = CorrectionPracticeActive;
        bool inCondition = practice || stage == Stage.Intro || stage == Stage.Tutorial || stage == Stage.TrialReady || stage == Stage.Command ||
            stage == Stage.CommandDone || stage == Stage.Transition || stage == Stage.Break ||
            (QuestionnaireActive && questionnaireResponse != null && !questionnaireResponse.Comparative);
        bool completedEvent = kind == "command_done";
        bool inCommand = stage == Stage.Command || stage == Stage.TrialReady || completedEvent;
        int trial = completedEvent ? done[Index] : done[Index] + 1;
        var columns = new List<string>
        {
            Csv(sessionParticipantId), Csv(logSessionId), Csv(inCondition ? Names[Index] : string.Empty),
            inCondition && !practice ? runs[Index].ToString(CultureInfo.InvariantCulture) : string.Empty,
            inCommand ? trial.ToString(CultureInfo.InvariantCulture) : string.Empty,
            (++eventNumber).ToString(CultureInfo.InvariantCulture),
            TimelineUtc(Time.realtimeSinceStartupAsDouble).ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture),
            inCommand ? CommandSeconds : string.Empty, Csv(kind), Csv(detail),
            Csv(TraceUtterance(kind == "practice_user_input" ? "user_input" : kind, detail))
        };

        AddTransform(columns, Eye);
        Transform drone = vision != null && vision.robotMove != null ? vision.robotMove.transform : null;
        AddTransform(columns, drone);
        columns.Add(drone != null && vision.robotMove.IsBusy ? "1" : "0");
        columns.Add(drone != null && vision.robotMove.IsAwaitingCorrection ? "1" : "0");
        AddTransform(columns, vision != null ? vision.TaskSource : null, includeName: true);
        AddTransform(columns, vision != null ? vision.TaskDestination : null, includeName: true);

        Ray pointingRay = default;
        bool hasRay = hands != null && hands.TryGetPointingRay(out pointingRay);
        AddVector(columns, hasRay ? pointingRay.origin : (Vector3?)null);
        AddVector(columns, hasRay ? pointingRay.direction : (Vector3?)null);
        if (hasRay && Physics.Raycast(pointingRay, out RaycastHit pointingHit, 20f))
        {
            columns.Add(Csv(pointingHit.collider ? pointingHit.collider.transform.root.name : string.Empty));
            AddVector(columns, pointingHit.point);
        }
        else
        {
            columns.Add(string.Empty);
            AddVector(columns, null);
        }

        columns.Add(vision != null && vision.SelectionRegionActive ? "1" : "0");
        AddVector(columns, vision != null && vision.SelectionRegionActive ? (Vector3?)vision.SelectionRegionCenter : null);
        columns.Add(vision != null && vision.SelectionRegionActive ? Number(vision.SelectionRegionHalfAngleDegrees) : string.Empty);
        columns.Add(vision != null && vision.SelectionRegionActive ? Number(vision.SelectionRegionRadiusMeters) : string.Empty);
        columns.Add(Csv(vision != null ? vision.LastModelName : string.Empty));
        columns.Add(vision != null && vision.LastModelLatencyMs >= 0f ? Number(vision.LastModelLatencyMs) : string.Empty);
        columns.Add(Csv(vision != null ? vision.LastModelObjectLabel : string.Empty));
        columns.Add(vision != null ? NumberOrEmpty(vision.LastModelObjectX) : string.Empty);
        columns.Add(vision != null ? NumberOrEmpty(vision.LastModelObjectY) : string.Empty);
        columns.Add(Csv(vision != null ? vision.LastModelDestinationLabel : string.Empty));
        columns.Add(vision != null ? NumberOrEmpty(vision.LastModelDestinationX) : string.Empty);
        columns.Add(vision != null ? NumberOrEmpty(vision.LastModelDestinationY) : string.Empty);
        columns.Add(StudyEventLogPolicy.ShouldIncludeToyState(kind, eventBytesWritten) ? Csv(ToyStateJson()) : string.Empty);
        AppendPredefinedEventColumns(columns, inCommand);
        AppendTaskTraceEventColumns(columns, kind, detail, inCommand);
        string row = string.Join(",", columns.ToArray());
        try
        {
            events.WriteLine(row);
            eventBytesWritten += Encoding.UTF8.GetByteCount(row + Environment.NewLine);
        }
        catch (Exception exception)
        {
            // A failed event append must not strand an independently saved questionnaire or stop its transition.
            Debug.LogWarning("[UserStudy] Cannot append event log: " + exception.Message);
            return;
        }
        if (dashboardReport != null)
        {
            try { dashboardReport.RecordEvent(kind, row, eventCsvHeader); }
            catch (Exception exception) { Debug.LogWarning("[UserStudy] Cannot update dashboard events: " + exception.Message); }
        }
        if (kind == "command_done" || kind == "experiment_complete" || kind == "experiment_exit" || kind == "exit_to_menu")
        {
            PublishDashboard();
            if (kind != "command_done")
                QueueExcelExport(eventLogPath);
        }
    }

    static string Number(float value) => value.ToString("0.######", CultureInfo.InvariantCulture);
    static string NumberOrEmpty(float value) => float.IsNaN(value) || float.IsInfinity(value) ? string.Empty : Number(value);

    static void AddVector(List<string> columns, Vector3? value)
    {
        columns.Add(value.HasValue ? Number(value.Value.x) : string.Empty);
        columns.Add(value.HasValue ? Number(value.Value.y) : string.Empty);
        columns.Add(value.HasValue ? Number(value.Value.z) : string.Empty);
    }

    static void AddTransform(List<string> columns, Transform target, bool includeName = false)
    {
        if (includeName)
            columns.Add(Csv(target ? target.name : string.Empty));
        if (!target)
        {
            for (int i = 0; i < 7; i++) columns.Add(string.Empty);
            return;
        }
        AddVector(columns, target.position);
        Quaternion rotation = target.rotation;
        columns.Add(Number(rotation.x)); columns.Add(Number(rotation.y));
        columns.Add(Number(rotation.z)); columns.Add(Number(rotation.w));
    }

    string ToyStateJson()
    {
        var snapshots = new List<ToySample>();
        Camera view = vision != null && vision.captureCamera != null ? vision.captureCamera : Camera.main;
        Plane[] frustum = view != null ? GeometryUtility.CalculateFrustumPlanes(view) : null;
        Transform source = vision != null ? vision.TaskSource : null;
        Transform destination = vision != null ? vision.TaskDestination : null;
        foreach (LoggedToy toy in loggedToys)
        {
            if (!toy.body) continue;
            Transform target = toy.body.transform;
            bool relevant = source != null && (source == target || source.IsChildOf(target)) ||
                destination != null && (destination == target || destination.IsChildOf(target));
            bool inView = false;
            if (!relevant && frustum != null)
                foreach (Renderer renderer in toy.renderers)
                    if (renderer != null && renderer.enabled && renderer.gameObject.activeInHierarchy &&
                        (view.cullingMask & (1 << renderer.gameObject.layer)) != 0 &&
                        GeometryUtility.TestPlanesAABB(frustum, renderer.bounds))
                    { inView = true; break; }
            if (!relevant && !inView) continue;
            Vector3 position = target.position;
            Quaternion rotation = target.rotation;
            snapshots.Add(new ToySample
            {
                name = target.name,
                position = new[] { position.x, position.y, position.z },
                rotation = new[] { rotation.x, rotation.y, rotation.z, rotation.w }
            });
        }
        // Frustum membership is a candidate-visibility filter, not proof that an object is unoccluded.
        return JsonUtility.ToJson(new ToySampleSet { scope = "view-frustum-or-task-targets", toys = snapshots.ToArray() });
    }

    // Seconds since the command began, by the clock: Time.time lags behind it over long frames (a capture for the model)
    // and is reset when Play mode stops, when the last command is written as abandoned.
    string CommandSeconds => Math.Max(0d, Time.realtimeSinceStartupAsDouble - commandStartedSeconds).ToString("0.00", CultureInfo.InvariantCulture);

    // One row per command: how long it took, what it needed, and (for a finished one) what was moved where.
    void WriteTrial(string result)
    {
        if (trials == null)
            return;
        bool completed = result == "completed";
        int number = done[Index] + (completed ? 0 : 1);
        StudyTask task = TaskFor(number);
        // TaskSource may already describe an unexecuted follow-up while the old toy is returning.
        // Prefer the last observed non-return execution; never score a pending intent as the moved object.
        Transform movedToy = completed ? traceFinalSource : null;
        Transform movedBox = completed ? traceFinalDestination : null;
        string initialToyCorrect = traceInitialObserved ? traceInitialToyCorrect : string.Empty;
        string initialBoxCorrect = traceInitialObserved ? traceInitialBoxCorrect : string.Empty;
        string initialError = traceInitialObserved ? traceInitialError : string.Empty;
        string row = string.Join(",", new[]
        {
            Csv(sessionParticipantId),
            Csv(logSessionId),
            Csv(Names[Index]),
            runs[Index].ToString(CultureInfo.InvariantCulture),
            number.ToString(CultureInfo.InvariantCulture),
            commandStartedClock.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture),
            CommandSeconds,
            result,
            inputs.ToString(CultureInfo.InvariantCulture),
            pointings.ToString(CultureInfo.InvariantCulture),
            pointingErrors.ToString(CultureInfo.InvariantCulture),
            pointings > 0 ? (offsetSum / pointings).ToString("0.0", CultureInfo.InvariantCulture) : string.Empty,
            changes.ToString(CultureInfo.InvariantCulture),
            clarifications.ToString(CultureInfo.InvariantCulture),
            failures.ToString(CultureInfo.InvariantCulture),
            cancels.ToString(CultureInfo.InvariantCulture),
            stops.ToString(CultureInfo.InvariantCulture),
            Csv(task?.instruction),
            Csv(task != null && (task.toy != null || task.box != null) ? Meant(task) : string.Empty),
            Csv(completed ? TraceFinalMoveSummary() : string.Empty),
            Correct(task?.toy, movedToy, completed),
            Correct(task?.box, movedBox, completed),
            Csv(plannedError),
            corrections.ToString(CultureInfo.InvariantCulture),
            lateCorrections.ToString(CultureInfo.InvariantCulture),
            unclearCorrections.ToString(CultureInfo.InvariantCulture),
            firstCorrectionSeconds >= 0f ? firstCorrectionSeconds.ToString("0.00", CultureInfo.InvariantCulture) : string.Empty,
            Csv(traceInitialSourceName), Csv(traceInitialDestinationName),
            initialToyCorrect, initialBoxCorrect, initialError
        });
        row += PredefinedTrialColumns();
        row += TaskTraceTrialColumns();
        trials.WriteLine(row);
        taskTraceOpen = false;
        QueueExcelExport(trialLogPath);
        // Completed trials publish after command_done, so that event is included too.
        if (!completed)
            PublishDashboard();
    }

    // "yes" / "no" when the experimenter named what was meant and the command finished; empty otherwise.
    static string Correct(Transform meant, Transform moved, bool completed)
    {
        return meant == null || moved == null || !completed ? string.Empty : meant == moved ? "yes" : "no";
    }

    static string Csv(string value)
    {
        value = (value ?? string.Empty).Replace('\r', ' ').Replace('\n', ' ');
        return value.IndexOfAny(new[] { ',', '"' }) >= 0 ? "\"" + value.Replace("\"", "\"\"") + "\"" : value;
    }

    void InitializeDashboard(string logRoot)
    {
        try
        {
            TextAsset template = Resources.Load<TextAsset>("StudyDashboardTemplate");
            if (template == null)
                throw new FileNotFoundException("StudyDashboardTemplate resource is missing.");
            dashboardReport = new StudyDashboardReport(logRoot, IsDebugMode ? "debug" : "experiment", logSessionId, template.text);
            PublishDashboard();
        }
        catch (Exception exception)
        {
            // Report errors must never interrupt the primary CSV recording.
            Debug.LogWarning("[UserStudy] Cannot initialize the dashboard: " + exception.Message);
        }
    }

    void PublishDashboard()
    {
        if (dashboardReport == null)
            return;
        try { dashboardReport.Publish(); }
        catch (Exception exception) { Debug.LogWarning("[UserStudy] Cannot refresh the dashboard; CSV logging continues: " + exception.Message); }
    }

    // CSV is authoritative. Format copies off the interaction thread, with widths based only on titles.
    // A bounded snapshot keeps a still-open session from supplying partial or continually appended rows.
    void QueueExcelExport(string csvPath, int titleRows = 1)
    {
        if (string.IsNullOrEmpty(csvPath))
            return;
        try
        {
            long length = new FileInfo(csvPath).Length;
            lock (excelExportLock)
            {
                if (excelSnapshots.TryGetValue(csvPath, out long queuedLength) && queuedLength == length)
                    return;
                excelSnapshots[csvPath] = length;
                excelExports = excelExports.ContinueWith(_ =>
                {
                    lock (excelExportLock)
                        if (!excelSnapshots.TryGetValue(csvPath, out long latest) || latest != length)
                            return;
                    try { StudyExcelExport.WriteCsv(csvPath, titleRows: titleRows, maxBytes: length); }
                    catch (Exception exception)
                    {
                        lock (excelExportLock)
                            if (excelSnapshots.TryGetValue(csvPath, out long failedLength) && failedLength == length)
                                excelSnapshots.Remove(csvPath);
                        Debug.LogWarning("[UserStudy] Cannot update Excel reading copy; CSV remains saved: " + exception.Message);
                    }
                }, TaskScheduler.Default);
            }
        }
        catch (Exception exception)
        {
            Debug.LogWarning("[UserStudy] Cannot queue Excel reading copy; CSV remains saved: " + exception.Message);
        }
    }

    void CloseLogs()
    {
        events?.Dispose();
        trials?.Dispose();
        events = trials = null;
        eventCsvHeader = null;
        QueueExcelExport(trialLogPath);
        QueueExcelExport(eventLogPath);
        eventLogPath = trialLogPath = null;
        PublishDashboard();
        dashboardReport = null;
    }

    void Disconnect()
    {
        DisconnectPredefinedRunner();
        if (vision == null)
            return;
        vision.CommandFinished -= OnCommandFinished;
        vision.ResultConfirmed -= OnResultConfirmed;
        vision.InteractionLogged -= OnInteraction;
        vision.PracticeToyChosen -= OnPracticeToy;
        vision.PracticeBoxChosen -= OnPracticeBox;
        vision.TargetPointed -= OnTargetPointed;
    }

    void OnDestroy()
    {
        if (voice != null) voice.CancelMicrophoneCheck();
        EndParticipantSetup();
        if (stage == Stage.Command || stage == Stage.TrialReady)
            WriteTrial("abandoned");
        ClearPredefinedTrial();
        predefinedHighlight?.Dispose();
        predefinedDestinationHighlight?.Dispose();
        CloseLogs();
        if (voice != null)
        {
            voice.InteractionLogged -= OnInteraction;
            voice.MicrophoneTrouble -= OnMicrophoneTrouble;
        }
        Disconnect();
    }
}
