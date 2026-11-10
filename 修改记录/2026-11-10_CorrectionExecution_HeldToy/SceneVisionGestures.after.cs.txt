using System.Collections.Generic;
using System.Text.RegularExpressions;
using UnityEngine;

// Commands given by hand (VoiceManager's Command Input: Gesture), or by hand and voice together (Voice And Gesture).
// Pointing only: when free, the drone asks "Which one do you want?" and the user points at a toy, holding the finger
// still until the bar over its tag fills; then it asks "Where should I put it?" and the user points at a box the same
// way, which starts the task through the same path as a spoken command. Pointing at another toy changes the choice.
// Thumbs up / down answer the drone's questions (continue or yes / cancel or no), and a palm raised toward the drone
// during a task stops it as a stare (or "stop") does; then pointing at another toy or box changes the task. Targets
// come straight from the finger's ray; no image goes to the model. By default only what the ray hits is pointed at;
// the study can switch on a pointing assist (PointingHelp) that also takes a toy or box the ray passes close beside.
// A finger that slips off its target for a moment (jitter on a small toy) still rests on it (pointGraceSeconds), and
// what it rests on lights up (TargetHighlight). With voice as well, the toy or box the finger rests on while the user
// speaks stands for "this" and "there", and pointing answers the drone's spoken questions; in the correction study,
// while the drone works, pointing only shows what the words of a correction refer to. With voice as well and the study's
// Point With Ray Only (RayOnly), the finger shows nothing but its ray: resting it chooses nothing by itself and lights
// nothing up, and the drone does not ask for a toy by itself. What the ray rests on goes with the words instead, and is
// exact where the vision model's reading of its picture is rough: "this" and "there" mean it, as does a word for what it
// is ("the flashlight" with the ray on a flashlight); with other words the model's answer decides, weighed with it
// (TrustRay).
public partial class SceneVision
{
    // How a pointing ray that passes beside everything is read. None: only what the ray hits counts, as in the first
    // version. NearMiss: also a toy or box it passes within pointToleranceDegrees / boxSnapDegrees of, and the one
    // already pointed at keeps the choice a little longer against tracking jitter. Guess: the toy or box nearest the
    // finger's direction within guessToleranceDegrees, for pointing without the beam: a rough point still chooses
    // something, and a wrong guess is corrected by pointing again.
    public enum PointingAssist { None, NearMiss, Guess }

    [Header("Gesture commands")]
    [Tooltip("Hold the finger on a toy or a box this long to choose it.")]
    [SerializeField, Range(.2f, 3f)] private float pointDwellSeconds = 1f;
    [Tooltip("Pointing assist Near Miss (set on UserStudy): how far beside a toy the pointing ray may pass and still " +
        "mean it, in degrees.")]
    [SerializeField, Range(1f, 15f)] private float pointToleranceDegrees = 5f;
    [Tooltip("Pointing assist Near Miss (set on UserStudy): a ray that passes within this many degrees of a box means " +
        "that box.")]
    [SerializeField, Range(2f, 25f)] private float boxSnapDegrees = 10f;
    [Tooltip("Pointing assist Guess (set on UserStudy), for pointing without the beam: the toy or box nearest the " +
        "finger's direction within this many degrees counts as pointed at, so a rough point still chooses something. A " +
        "wrong guess is corrected by pointing again.")]
    [SerializeField, Range(5f, 30f)] private float guessToleranceDegrees = 15f;
    [Tooltip("On: only the numbered boxes can be pointed at as where a toy goes. Off: another surface that faces up " +
        "can be too, as a spoken destination can.")]
    [SerializeField] private bool pointToBoxesOnly = true;
    [Tooltip("A finger that slips off the toy or box it rests on for less than this many seconds (tracking jitter, a " +
        "small toy, the edge of a box) still rests on it: its bar keeps filling. Nothing the ray has not hit is chosen.")]
    [SerializeField, Range(0f, .6f)] private float pointGraceSeconds = .25f;
    [Tooltip("Point With Ray Only (set on UserStudy): a point from the vision model within this many degrees of the toy or " +
        "box the ray rested on means that one: the ray says exactly which, the model's points are rough. A point further " +
        "away stands: the words named something else.")]
    [SerializeField, Range(0f, 15f)] private float rayAgreesDegrees = 5f;
    [Tooltip("A palm raised toward the drone during a task stops it and asks what is wrong, as a stare at it does.")]
    [SerializeField] private bool palmStopsTask = true;

    private enum GestureStep { Idle, Listening, Marked }

    // A toy or box and the colliders it is made of.
    private struct Shape
    {
        public Transform root;
        public Collider[] parts;
    }

    // What the finger showed for a spoken command; toyChosenBefore: the toy was chosen by pointing already.
    private struct Pointed
    {
        public Transform toy, box;
        public Vector3 boxPoint;
        public float toyOffset, boxOffset;
        public bool toyChosenBefore;
    }

    private HandGestureInput gestures;
    private bool speechWithGestures, gesturesPaused, gesturePractice, waitForRelease, rayOnly = true;
    // What stopped the running task, in the drone's words ("You said stop"); none: a stare.
    private string stopCause;
    private GestureStep gestureStep;
    private float hoverSince, askedAt, nextAskAt, speechStartedAt = float.NegativeInfinity;
    // refusedTarget: a box the drone could not use, not chosen again until the finger leaves it.
    private Transform gestureSource, hoveredTarget, refusedTarget;
    private bool hoveredBox;
    private Vector3 hoveredPoint;
    // When the ray last met the target the finger rests on; where it went since (if it slipped off), and when.
    private float lastOnHovered, pendingSince;
    private Transform pendingTarget;
    private readonly TargetHighlight highlight = new TargetHighlight();
    // The last toy and box the finger rested on, and when: "this" and "there" in what the user says.
    private Transform pointedToy, pointedBox;
    private Vector3 pointedBoxPoint;
    private float pointedToyAt = float.NegativeInfinity, pointedBoxAt = float.NegativeInfinity;
    private float pointedToyOffset, pointedBoxOffset;
    // The ray along which the finger last rested on a toy: "there" past a toy standing in front of a box.
    private Ray pointedToyRay;
    // Point With Ray Only: the trigger was let go and the words are still being transcribed: what the ray rests on now is
    // not about them. And what it rested on for the words being worked on, where they do not lean on it (TrustRay).
    private bool wordsPending;
    private Transform rayToy, rayBox;
    private Vector3 rayBoxPoint;
    private readonly List<Shape> sceneToys = new List<Shape>();
    private readonly List<Shape> sceneBoxes = new List<Shape>();
    private readonly List<Transform> wantedMarks = new List<Transform>(), shownMarks = new List<Transform>();
    private readonly List<string> wantedLabels = new List<string>(), shownLabels = new List<string>();

    // A finger resting this long on a toy or box points at it, as far as speech is concerned.
    private const float SteadyPointSeconds = .3f;
    // The finger may show the toy or box this long before the words begin; speech counts as begun this long after.
    private const float PointBeforeSpeech = 2f, SpeechWindow = 20f;
    // The drone asks for the next command this long after it became free, or after it said sorry.
    private const float AskAfterIdle = 1f, AskAfterFailure = 3f;
    // A finger already resting on something when the drone asks starts to count only this long after the question.
    private const float FreshQuestionSeconds = .5f;
    // Speech holds a choice by finger back for no longer than this, in case noise keeps the microphone busy.
    private const float MaxSpeechHold = 8f;
    // The target already pointed at keeps the choice up to this many times the tolerance, against tracking jitter.
    private const float PointStickiness = 1.6f;
    private const float PointerReach = 4f;
    private const string MarkedLabel = "√", PointedLabel = "?", PlaceLabel = "↓";
    // Words that leave the place ("there", "that box") or the toy ("this", "it") to the finger.
    private static readonly Regex PlaceDeixis = new Regex(
        @"\b(?:here|there)\b(?!['’]s\b|\s+(?:is|are|was|were)\b)|\b(?:this|that)\s+box\b|这里|那里|这儿|那儿|(?:这|那)个?[盒箱]", RegexOptions.IgnoreCase);
    private static readonly Regex ObjectDeixis = new Regex(
        @"\b(?:this|that|these|those|it)\b(?!\s+box)|(?:这|那)个(?![盒箱])|它", RegexOptions.IgnoreCase);
    // What else people call the toys, by the name the drone has for them (FriendlyName).
    private static readonly Dictionary<string, string[]> OtherNames = new Dictionary<string, string[]>
    {
        { "teddy", new[] { "bear", "teddies" } },
        { "sphere", new[] { "ball", "egg" } },
        { "airplane", new[] { "plane", "aeroplane", "aircraft", "jet" } },
        { "car", new[] { "truck", "vehicle" } },
        { "brick", new[] { "block", "lego" } },
        { "block", new[] { "brick", "cube", "lego" } },
        { "flashlight", new[] { "flash light", "torch" } },
        { "cup", new[] { "mug" } },
        { "plate", new[] { "dish", "disc" } },
        { "domino", new[] { "tile" } },
        { "crayons", new[] { "crayon", "pencil" } },
        { "train", new[] { "engine", "locomotive" } },
        { "top", new[] { "spinner" } }
    };
    // "Stop" and the like, alone or after the name.
    private static readonly Regex StopRequest = new Regex(
        @"^(?:(?:hey|ok|okay)[\s,]+)?(?:leon[\s,.!]*)?(?:please\s+)?(?:stop|wait|hold on|halt|freeze|停下?|停止|停一下|等一下|别动)" +
        @"(?:[\s,.!。！]+(?:stop|wait|please|now|it|there|leon))*[\s,.!?。！？]*$", RegexOptions.IgnoreCase);
    // The same words at the start of a longer sentence ("Stop, not this one"), with what follows them left out.
    private static readonly Regex StopStart = new Regex(
        @"^(?:(?:hey|ok|okay)[\s,]+)?(?:leon[\s,.!]*)?(?:please\s+)?(?:(?:stop|wait|hold on|halt|freeze)(?![a-z])" +
        @"(?:\s+(?:it|there|now|please|a (?:second|moment|sec)))?[\s,.!?]*|(?:停下?|停止|停一下|等一下|别动)[\s,，.!！。]*)+",
        RegexOptions.IgnoreCase);

    public bool UsesGestures => gestures != null;
    // What the user can do now, for VoiceManager's status line.
    public string GestureStatus { get; private set; } = string.Empty;
    // With voice as well, VoiceManager says while the user speaks: a choice by finger then waits for the words, which
    // may be about what the finger shows.
    public bool UserSpeaking { get; set; }
    // Set by VoiceManager: the user holds a trigger to talk, rather than saying "Leon" first; the hints say so.
    public bool HoldToTalk { get; set; }
    // The drone waits for an answer (with voice and gestures, also where the toy chosen by finger goes): speech needs
    // no "Leon" then.
    public bool AwaitsReply => IsAwaitingClarification ||
        (speechWithGestures && gestureStep == GestureStep.Marked && gestureSource != null);
    public event System.Action<Transform> PracticeToyChosen;
    public event System.Action<Transform, Transform> PracticeBoxChosen;
    // A toy or box chosen by pointing, for the study's pointing measures: whether it is a box, and how many degrees the
    // finger's ray passed beside it (0: through it).
    public event System.Action<Transform, bool, float> TargetPointed;
    // Show which toy or box the finger rests on (? or ↓ with a filling bar) before it is chosen; off, only the choice shows.
    public bool ShowPointingFeedback { get; set; } = true;
    // The drone carries out a task or works out a command: "stop" needs no name then.
    public bool Stoppable => isProcessing || (robotMove != null && robotMove.IsBusy && !robotMove.IsAwaitingCorrection);
    // Set by the user study (UserStudy.pointingAssist): whether a ray that misses still chooses what it passes beside.
    public PointingAssist PointingHelp { get; set; } = PointingAssist.None;

    // Set by the user study (UserStudy.pointWithRayOnly): with voice as well, the finger shows nothing but its ray. Resting
    // it chooses nothing by itself (no tags, bar or highlight; the beam neither bends nor turns yellow) and the drone does
    // not ask for a toy by itself; what the ray rests on goes with the words (TakePointedTargets, TrustRay). Off: choosing
    // by resting the finger (√).
    public bool RayOnly
    {
        get => rayOnly;
        set
        {
            if (rayOnly == value) return;
            rayOnly = value;
            // A choice by finger in progress goes, with the drone's question about it (gestures alone keep theirs).
            if (speechWithGestures && gestureStep != GestureStep.Idle)
            {
                EndGesture();
                EndClarification();
            }
        }
    }

    // With voice and gestures, the finger only showing its ray.
    bool PointsWithRayOnly => speechWithGestures && rayOnly;

    // "Stop" and the like, alone or after the name.
    public static bool IsStopRequest(string text)
    {
        return StopRequest.IsMatch((text ?? string.Empty).Trim());
    }

    // The start of a sentence still being spoken, while the drone works: "stop", "wait"... or, while it carries out a
    // task, "no" / "not this" / "wrong". It stops then, without waiting for the rest of the sentence. Not in the
    // correction study, where words never stop a task (only the trigger, in Stop To Listen): there only a command still
    // being worked out is dropped this way.
    public bool StopsWhileSpeaking(string heard)
    {
        string text = (heard ?? string.Empty).Trim();
        if (Corrections != CorrectionMode.Default && !isProcessing)
            return false;
        return Stoppable && (StopStart.IsMatch(text) || (!isProcessing && StartsWithNo.IsMatch(text)));
    }

    // What follows a leading "stop" ("Stop, not this one" -> "not this one"); empty when that was all.
    public static string AfterStop(string text)
    {
        return StopStart.Replace(text ?? string.Empty, string.Empty).Trim();
    }

    // How far beside a toy or box a ray may pass and still mean it, by the pointing assist: 0 (only a hit) without one.
    float ToyTolerance => PointingHelp == PointingAssist.Guess ? guessToleranceDegrees
        : PointingHelp == PointingAssist.NearMiss ? pointToleranceDegrees : 0f;
    float BoxTolerance => PointingHelp == PointingAssist.Guess ? Mathf.Max(boxSnapDegrees, guessToleranceDegrees)
        : PointingHelp == PointingAssist.NearMiss ? boxSnapDegrees : 0f;

    // Set by the user study: between commands the drone neither asks nor takes a choice by hand.
    public bool GesturesPaused
    {
        get => gesturesPaused;
        set
        {
            if (gesturesPaused == value) return;
            gesturesPaused = value;
            EndGesture();
            nextAskAt = Time.time + .3f;
        }
    }

    // Set by the gesture tutorial: a toy and a box chosen by hand are only reported; nothing moves.
    public bool GesturePractice
    {
        get => gesturePractice;
        set
        {
            if (gesturePractice == value) return;
            gesturePractice = value;
            waitForRelease = false;
            EndGesture();
        }
    }

    string NewCommandHint => !UsesGestures || PointsWithRayOnly
        ? (HoldToTalk ? "Hold a trigger and give a new command." : "Say Leon + a new command.")
        : !speechWithGestures ? "Point at a toy for a new command."
        : HoldToTalk ? "Point at a toy, or hold a trigger and give a new command." : "Point at a toy, or say Leon + a new command.";


    // VoiceManager connects the hand gestures in gesture mode (withSpeech: voice is on as well), and disconnects them
    // with null.
    public void SetGestureInput(HandGestureInput input, bool withSpeech = false)
    {
        speechWithGestures = input != null && withSpeech;
        if (gestures == input)
            return;
        if (gestures != null)
        {
            gestures.PalmRaised -= OnPalmRaised;
            gestures.ThumbsUp -= OnThumbsUp;
            gestures.ThumbsDown -= OnThumbsDown;
        }
        EndGesture();
        gestures = input;
        GestureStatus = string.Empty;
        UserSpeaking = waitForRelease = wordsPending = false;
        sceneBoxes.Clear();
        pointedToy = pointedBox = rayToy = rayBox = null;
        if (gestures == null)
            return;
        gestures.PalmRaised += OnPalmRaised;
        gestures.ThumbsUp += OnThumbsUp;
        gestures.ThumbsDown += OnThumbsDown;
        nextAskAt = Time.time + AskAfterIdle;
    }

    // VoiceManager, with voice and gestures together: the user began to speak.
    public void NoteSpeechStarted()
    {
        speechStartedAt = Time.time;
    }


    void UpdateGestures()
    {
        if (gestures == null)
            return;
        gestures.head = captureCamera != null ? captureCamera.transform : null;
        gestures.palmTarget = robotMove != null ? robotMove.transform : null;
        // No words on their way any more, whatever became of them.
        if (!UserSpeaking)
            wordsPending = false;
        bool correcting = robotMove != null && robotMove.IsAwaitingCorrection;
        // With voice as well, the drone's spoken questions can be answered by pointing; once stopped during a task,
        // pointing changes the task instead.
        bool asking = speechWithGestures && !isProcessing && IsAwaitingClarification && !correcting;
        bool free = !gesturesPaused && FreeToAsk();
        if (!free)
            nextAskAt = Mathf.Max(nextAskAt, Time.time + AskAfterIdle);
        // After a practice round the drone asks again once the hand is lowered, not straight into a finger still raised.
        if (waitForRelease && !gestures.IsPointing)
            waitForRelease = false;
        // A typed or spoken command, a task, a question in words or a pause for the study took over.
        if (gestureStep != GestureStep.Idle && !free)
            EndGesture();
        // No gesture is needed to get the drone's attention: when free, it asks for the next command by itself. Not where
        // the finger only shows its ray: the user then just talks, as with voice alone.
        else if (gestureStep == GestureStep.Idle && free && !waitForRelease && !PointsWithRayOnly && Time.time >= nextAskAt)
            BeginListening();
        // Nothing is chosen by hand while the drone still works out a command, which would race with its answer, nor
        // where the finger only shows its ray. In the correction study a correction is given in words: the finger then
        // only shows what "this" and "there" mean, as it does whenever the user talks (the pictures for the model show
        // where it points). With the ray only, what it rests on is followed all the time: it may show the toy just before
        // the trigger is pressed.
        bool byWords = CorrectsByWords;
        bool choosing = !PointsWithRayOnly && !gesturesPaused && !isProcessing && !byWords &&
            (gestureStep != GestureStep.Idle || correcting || asking);
        if (choosing)
            UpdateChoice(correcting, asking, true);
        else if (!gesturesPaused && speechWithGestures && (rayOnly || byWords || (talking && ShowsPointingToModel)))
            UpdateChoice(false, rayOnly && asking, false);
        else if (shownMarks.Count > 0)
            ClearGestureMarks();
        else
            highlight.Clear();
        GestureStatus = DescribeGestures(correcting);
    }

    bool FreeToAsk()
    {
        return isActiveAndEnabled && robotMove != null && !isProcessing && !robotMove.IsBusy &&
            !robotMove.IsAwaitingCorrection && !robotMove.IsShowingTarget && !IsAwaitingClarification && !AwaitingReview &&
            !finishPending;
    }


    // ---------- The drone asks ----------

    // As after "Leon": the drone turns to the user and asks which toy to move.
    void BeginListening()
    {
        EndClarification();
        EndGesture();
        sceneToys.Clear();
        objectLabel = destinationLabel = NotSelected;
        objectHitName = destinationHitName = null;
        SetGestureStep(GestureStep.Listening);
        askedAt = Time.time;
        AttendToUser();
        PromptGestureStep();
        PublishTaskStatus("Which one? Point at the toy to move.", NotSelected, NotSelected);
    }

    void PromptGestureStep()
    {
        string practice = gesturePractice ? "Practice: the drone will not move" : null;
        string hold = ShowPointingFeedback ? " and hold still until the bar fills" : " and keep your finger still";
        if (gestureStep == GestureStep.Marked)
            Say("Where should I put the " + objectLabel + "?",
                "Point at a box" + hold + (speechWithGestures ? ", or tell me." : "."),
                practice ?? "Point at another toy to change it; thumbs down to cancel");
        else
            Say("Which one do you want?",
                "Point at a toy" + hold + (!speechWithGestures ? "." : HoldToTalk ? ", or hold a trigger and tell me."
                    : ", or say Leon + your command."),
                practice);
    }


    // ---------- The other gestures ----------

    // A palm raised toward the drone stops a running task (palmStopsTask; not in the correction study, where only the
    // trigger may stop it); while the drone asks, it repeats the question.
    void OnPalmRaised()
    {
        if (!isActiveAndEnabled || robotMove == null || isProcessing || robotMove.IsAwaitingCorrection)
            return;
        if (gestureStep != GestureStep.Idle)
        {
            PromptGestureStep();
            return;
        }
        if (!robotMove.IsBusy || !palmStopsTask || Corrections != CorrectionMode.Default)
            return;
        StopForCorrection("You raised your hand");
    }

    // Stops the running task and asks what is wrong; why is what the drone noticed, e.g. "You said stop".
    void StopForCorrection(string why)
    {
        // OnCorrectionRequested runs inside the call and words the question by what stopped the drone.
        stopCause = why;
        if (!robotMove.TryPauseForCorrection("Stopped: " + why.ToLowerInvariant() + "; waiting for your correction"))
        {
            stopCause = null;
            Flash("Almost done!");
        }
    }

    // "Stop" while the drone still works out a command: the command is dropped.
    void CancelVisionStep()
    {
        ReleaseRequest(activeRequest, true);
        StopAllCoroutines();
        DropCaptures();
        isProcessing = false;
        EndClarification();
        LogInteraction("cancelled", "stop while the drone was working out the command");
        PublishTaskStatus("Cancelled. " + NewCommandHint, NotSelected, NotSelected);
        Flash("OK, stopped.");
        nextAskAt = Time.time + AskAfterFailure;
    }

    // "No" (spoken) to the toy chosen by finger: it is forgotten and the drone asks again which one.
    void RejectMarkedToy(string reply)
    {
        LogInteraction("rejected", "\"" + reply + "\" to the " + objectLabel + " (" + gestureSource.name + ")");
        EndGesture();
        Flash("Sorry! Which one then?", 2f);
        PublishTaskStatus("Cancelled. " + NewCommandHint, NotSelected, NotSelected);
        nextAskAt = Time.time + 1.5f;
    }

    void OnThumbsUp()
    {
        if (!isActiveAndEnabled || robotMove == null || isProcessing)
            return;
        // The same replies as spoken ones; pointing at a box itself starts a task, so there is nothing else to confirm.
        if (AwaitingReview && !IsAwaitingClarification)
            ConfirmResult("thumbs up");
        else if (robotMove.IsAwaitingCorrection)
            FindObject("continue");
        else if (Touring || IsAwaitingClarification)
            FindObject("yes");
    }

    void OnThumbsDown()
    {
        if (!isActiveAndEnabled || robotMove == null || isProcessing)
            return;
        if (AwaitingReview && !IsAwaitingClarification)
            FindObject("no");
        else if (gestureStep == GestureStep.Marked)
        {
            // Start over: the drone asks again which toy.
            LogInteraction("cancelled", "thumbs down after choosing the " + objectLabel);
            EndGesture();
            Flash("OK, cancelled.");
            PublishTaskStatus("Cancelled. " + NewCommandHint, NotSelected, NotSelected);
            nextAskAt = Time.time + AskAfterFailure;
        }
        else if (Touring)
            FindObject("no");
        else if (robotMove.IsAwaitingCorrection || IsAwaitingClarification)
            FindObject("cancel");
    }


    // ---------- Choosing by pointing ----------

    // While the drone waits for a choice by hand: what the finger rests on is chosen once held there pointDwellSeconds,
    // a toy first, then a box for it. Stopped during a task, a toy or box changes the task; asked in words (with voice
    // as well), a toy or box answers. Without dwell the finger only shows, lit up, what "this" and "there" refer to; with
    // the ray only, nothing lights up and the plain beam goes where the finger points (what it rests on still counts for
    // the words, and times the pictures for the model).
    void UpdateChoice(bool correcting, bool asking, bool dwell)
    {
        Transform source = correcting ? taskSource : gestureSource;
        // Once the toy is known, a finger on a box means the box, not a toy lying in or beside it.
        bool boxFirst = source != null || (asking && (pinnedSource != null || (Touring && tourForDestination)));
        bool pointing = gestures.TryGetPointingRay(out Ray ray);
        // Right after the toy is chosen the finger still rests on it: a box beside or behind it is not meant yet.
        bool onSource = pointing && source != null && PointsAt(ray, source);
        Transform target = null;
        bool isBox = false;
        Vector3 spot = Vector3.zero;
        if (pointing && !onSource)
        {
            Transform current = hoveredBox ? null : hoveredTarget;
            if (boxFirst && TryAimedPlace(ray, source, out Transform place, out Vector3 point))
            {
                target = place;
                isBox = true;
                spot = point;
            }
            else if (TryPointedToy(ray, current, out Transform toy, out Vector3 toySpot) && toy != source)
            {
                target = toy;
                spot = toySpot;
            }
            // A box before the toy is known: only an answer, or "there" in speech.
            else if (!boxFirst && (asking || speechWithGestures) && TryAimedPlace(ray, source, out place, out point))
            {
                target = place;
                isBox = true;
                spot = point;
            }
        }
        float now = Time.time;
        // A finger that slips off what it rests on for a moment (jitter on a small toy, the edge of a box) still rests
        // on it; one that moves on to something else counts from when it got there.
        if (target == hoveredTarget)
        {
            if (target != null)
            {
                lastOnHovered = now;
                hoveredPoint = spot;
            }
            pendingTarget = null;
        }
        else if (hoveredTarget != null && !gestures.HandMoving && now - lastOnHovered < pointGraceSeconds)
        {
            if (target != pendingTarget)
            {
                pendingTarget = target;
                pendingSince = now;
            }
        }
        else
        {
            hoverSince = target != null && target == pendingTarget ? pendingSince : now;
            hoveredTarget = target;
            hoveredBox = isBox;
            hoveredPoint = spot;
            lastOnHovered = now;
            pendingTarget = null;
        }
        // A fast sweep passes over things it does not mean: the finger has to rest.
        if (gestures.HandMoving)
            hoverSince = now;
        if (refusedTarget != null && hoveredTarget != refusedTarget)
            refusedTarget = null;
        // Counted from the question at the earliest, so a finger that happened to rest somewhere is not taken at once.
        float held = hoveredTarget != null ? Mathf.Max(0f, now - Mathf.Max(hoverSince, askedAt + FreshQuestionSeconds)) : 0f;
        if (hoveredTarget != null && held >= SteadyPointSeconds && !wordsPending)
        {
            RememberPointed(hoveredTarget, hoveredBox, hoveredPoint, pointing ? Offset(ray, hoveredTarget, hoveredBox) : 0f);
            if (pointing && !hoveredBox)
                pointedToyRay = ray;
        }
        // A box can be chosen once the toy is known; while the user speaks, the words decide what the finger meant.
        bool speaking = UserSpeaking && now - speechStartedAt < MaxSpeechHold;
        bool choosable = dwell && hoveredTarget != null && hoveredTarget != refusedTarget &&
            (!hoveredBox || source != null || asking) && !speaking;
        if (choosable && held >= pointDwellSeconds)
        {
            Transform chosen = hoveredTarget;
            bool chosenBox = hoveredBox;
            Vector3 point = hoveredPoint;
            float offset = Offset(ray, chosen, chosenBox);
            hoveredTarget = null;
            if (asking)
                ChoosePointedTarget(chosen, chosenBox, point, offset);
            else if (chosenBox)
                ChooseBox(chosen, point, correcting, offset);
            else
                ChooseToy(chosen, correcting, offset);
            return;
        }
        if (pointing)
        {
            // The beam goes where the finger points; with a pointing assist it bends to the target it chose.
            bool hit = NearestVisionHit(ray, out RaycastHit aimed);
            bool snapped = !PointsWithRayOnly && PointingHelp != PointingAssist.None && target != null;
            gestures.ShowPointer(ray.origin, snapped ? spot : hit ? aimed.point : ray.GetPoint(PointerReach),
                !PointsWithRayOnly && (hoveredTarget != null || onSource), hit || snapped);
        }
        if (dwell)
            ShowGestureMarks(source, correcting, choosable ? held / pointDwellSeconds : -1f);
        else
            highlight.Show(null, ShowPointingFeedback && !PointsWithRayOnly ? hoveredTarget : null, -1f);
    }

    // The ray hits the toy, or (with a pointing assist) passes within half its tolerance of it.
    bool PointsAt(Ray ray, Transform toy)
    {
        if (NearestVisionHit(ray, out RaycastHit hit) && hit.collider.transform.IsChildOf(toy))
            return true;
        if (ToyTolerance <= 0f)
            return false;
        foreach (Shape shape in SceneToys())
            if (shape.root == toy && TryShapeBounds(shape, out Bounds bounds))
                return AngleOff(ray, bounds) <= ToyTolerance * .5f;
        return false;
    }

    void RememberPointed(Transform target, bool isBox, Vector3 point, float offset)
    {
        if (isBox)
        {
            pointedBox = target;
            pointedBoxPoint = point;
            pointedBoxAt = Time.time;
            pointedBoxOffset = offset;
        }
        else
        {
            pointedToy = target;
            pointedToyAt = Time.time;
            pointedToyOffset = offset;
        }
    }

    // Degrees the ray passes beside the toy or box (0: through it).
    float Offset(Ray ray, Transform target, bool isBox)
    {
        foreach (Shape shape in isBox ? SceneBoxes() : SceneToys())
            if (shape.root == target && TryShapeBounds(shape, out Bounds bounds))
                return AngleOff(ray, bounds);
        return 0f;
    }

    // A toy or box chosen by pointing, for the log and the study's pointing measures; it flashes, so the user sees what
    // was taken (not with the ray only: then the drone itself shows what it took).
    void NotePointedChoice(Transform target, bool isBox, float offset)
    {
        if (!PointsWithRayOnly)
            highlight.Flash(target);
        LogInteraction(isBox ? "pointed_box" : "pointed_toy",
            target.name + (offset > 0f ? " (nearest, " + offset.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " deg off)" : " (hit)"));
        try { TargetPointed?.Invoke(target, isBox, offset); }
        catch (System.Exception exception) { Debug.LogException(exception, this); }
    }

    void ChooseToy(Transform toy, bool correcting, float offset)
    {
        if (correcting)
        {
            // Stopped with the wrong toy: this toy goes to the same place.
            NotePointedChoice(toy, false, offset);
            LogInteraction("pointing_changed", "toy " + (taskSource != null ? taskSource.name : "-") + " -> " + toy.name);
            if (taskDestination != null)
                ReplaceStoppedTask(toy, taskDestination, taskPlacePoint);
            return;
        }
        Transform previous = gestureSource;
        gestureSource = toy;
        objectLabel = FriendlyName(toy);
        objectHitName = toy.name;
        SetGestureStep(GestureStep.Marked);
        askedAt = Time.time;
        PromptGestureStep();
        if (gesturePractice)
        {
            PracticeToyChosen?.Invoke(toy);
            return;
        }
        NotePointedChoice(toy, false, offset);
        if (previous != null && previous != toy)
            LogInteraction("pointing_changed", "toy " + previous.name + " -> " + toy.name);
        PublishTaskStatus("Chose the " + objectLabel + ". Point at where it should go.");
    }

    void ChooseBox(Transform box, Vector3 point, bool correcting, float offset)
    {
        if (correcting)
        {
            // A box where it was going anyway only lets it carry on; another box changes where it goes.
            NotePointedChoice(box, true, offset);
            if (box == taskDestination)
                FindObject("continue");
            else if (taskSource != null)
            {
                LogInteraction("pointing_changed", "box " + (taskDestination != null ? taskDestination.name : "-") + " -> " + box.name);
                ReplaceStoppedTask(taskSource, box, point);
            }
            return;
        }
        if (gestureSource == null)
            return;
        if (gesturePractice)
        {
            Transform toy = gestureSource;
            highlight.Flash(box);
            EndGesture();
            Flash("Well done! That is how it works.", 3f);
            nextAskAt = Time.time + AskAfterFailure;
            waitForRelease = true;
            PracticeBoxChosen?.Invoke(toy, box);
            return;
        }
        NotePointedChoice(box, true, offset);
        StartGestureTask(gestureSource, box, point);
    }

    // The command by hand in words (said: the user's own words, with the targets pointed at), then the same start as a
    // spoken command. A refused start keeps the toy chosen, so pointing at another box can choose another place.
    void StartGestureTask(Transform source, Transform place, Vector3 point, string said = null)
    {
        objectLabel = FriendlyName(source);
        objectHitName = source.name;
        destinationLabel = FriendlyName(place);
        destinationHitName = place.name;
        string command = "Put the " + objectLabel + (IsBox(place) ? " into " : " on the ") + destinationLabel;
        string kind = said != null ? "Spoken and pointed" : "Gesture";
        Debug.Log("[SceneVision] " + kind + " command: " + command + (said != null ? " (said: \"" + said + "\")" : ""));
        // Spoken words were logged as the command already; here only what they came to with the finger.
        LogInteraction(said != null ? "spoken_and_pointed" : "command", kind + ": " + command);
        EndClarification();
        // Kept with the task, so after a stop a typed or spoken correction continues the same conversation.
        PendingOriginalCommand = command;
        conversation.Add(new VisionMessage { role = "user", content = command });
        currentCommand = command;
        commandExecutionStarted = commandFailureReported = false;
        PublishTaskStatus(kind + " command: " + command);
        if (TryStartRobotTask(source, place, point, out string reason))
        {
            commandExecutionStarted = true;
            EndGesture();
            // As at the end of a spoken command: the conversation stays with the task, the drone stops facing the user.
            EndClarification();
            return;
        }
        EndClarification();
        Debug.LogWarning("[SceneVision] " + kind + " command could not start: " + reason);
        PublishTaskStatus("Cannot execute: " + reason);
        // The drone's own refusal may have been reported already.
        if (!commandFailureReported)
        {
            commandFailureReported = true;
            LogInteraction("cannot_execute", reason);
            CommandFinished?.Invoke(false, reason);
        }
        gestureSource = source;
        SetGestureStep(GestureStep.Marked);
        refusedTarget = place;
        askedAt = Time.time;
        ForgetGestureMarks();
        AttendToUser();
        Say("Sorry, I can't put it there.", ShortText(reason, 120), PointsWithRayOnly ? "Tell me another box, or thumbs down to cancel"
            : "Point at another box, or thumbs down to cancel");
    }

    // Stopped and corrected by hand: the paused task is dropped (not failed) and the corrected one starts at once.
    void ReplaceStoppedTask(Transform source, Transform place, Vector3 point)
    {
        trackingAvatarTask = false;
        robotMove.CancelTask("Stopped for a correction.");
        StartGestureTask(source, place, point);
    }

    // With voice as well: pointing answers the drone's question as choosing one of the candidates it showed does. The
    // target stays pinned, and only the other one is left to the model.
    void ChoosePointedTarget(Transform target, bool isBox, Vector3 point, float offset)
    {
        string label = FriendlyName(target);
        if (isBox)
        {
            pinnedDestination = target;
            pinnedDestinationPoint = point;
            destinationLabel = label;
        }
        else
        {
            pinnedSource = target;
            objectLabel = label;
        }
        Debug.Log("[SceneVision] The user answered by pointing at " + target.name);
        NotePointedChoice(target, isBox, offset);
        RecordReply("(points at the " + label + ")");
        IsAwaitingClarification = false;
        EndTour();
        ClearGestureMarks();
        Say("OK, this one!", label);
        string command = "Original transfer command: " + PendingOriginalCommand + "\nClarification conversation:" + clarificationHistory;
        StartVisionStep(command, ChoiceStep(command, isBox), "Chosen by pointing: " + label);
    }

    void SetGestureStep(GestureStep step)
    {
        gestureStep = step;
    }

    // Forget the choice by hand in progress and its tags.
    void EndGesture()
    {
        SetGestureStep(GestureStep.Idle);
        gestureSource = hoveredTarget = null;
        ClearGestureMarks();
    }


    // ---------- Pointing while speaking ----------

    // What the finger showed for this spoken (or typed) command: the toy chosen by finger when the words go on from it,
    // and a toy or box the finger rested on from just before the words began, where the words leave the toy ("this",
    // "it") or the place ("here", "there") to the finger. A toy named in words is left to the model, so a finger resting
    // somewhere by chance does not override what was said. With the ray only, a word for what the toy is counts as well
    // ("the flashlight" with the ray on a flashlight: there may be fifteen, the ray says which), as does a command that
    // names no toy at all ("put into box 3"); "there" also means the box behind a toy in front of it; and what the words
    // do not lean on is kept to weigh against the model (TrustRay).
    Pointed TakePointedTargets(string text)
    {
        var pointed = new Pointed();
        rayToy = rayBox = null;
        if (!speechWithGestures || gestures == null)
            return pointed;
        float since = PointedSince;
        speechStartedAt = float.NegativeInfinity;
        wordsPending = false;
        bool refersToToy = ObjectDeixis.IsMatch(text), aboutPlace = PlaceDeixis.IsMatch(text);
        bool toyShown = pointedToy != null && pointedToyAt >= since, boxShown = pointedBox != null && pointedBoxAt >= since;
        if (!(rayOnly && UsePointingSelectionRegion) && gestureStep == GestureStep.Marked && gestureSource != null &&
            (refersToToy || !IsNewTransferCommand(text)))
        {
            pointed.toy = gestureSource;
            pointed.toyChosenBefore = true;
        }
        else if (!(rayOnly && UsePointingSelectionRegion) && toyShown && (refersToToy || (rayOnly && (NamesToy(text, pointedToy) ||
            (IsNewTransferCommand(text) && !DescribesTarget(text))))))
        {
            pointed.toy = pointedToy;
            pointed.toyOffset = pointedToyOffset;
        }
        if (aboutPlace && boxShown)
        {
            pointed.box = pointedBox;
            pointed.boxPoint = pointedBoxPoint;
            pointed.boxOffset = pointedBoxOffset;
        }
        else if (rayOnly && aboutPlace && toyShown && pointed.toy == null &&
            TryBoxAlong(pointedToyRay, null, out Transform behind, out Vector3 floor))
        {
            pointed.box = behind;
            pointed.boxPoint = floor;
        }
        if (rayOnly)
        {
            // A ray on a toy on the way to a box for "there" is not about that toy.
            rayToy = toyShown && pointed.toy == null && !aboutPlace ? pointedToy : null;
            if (boxShown && pointed.box == null)
            {
                rayBox = pointedBox;
                rayBoxPoint = pointedBoxPoint;
            }
        }
        return pointed;
    }

    // Since when the finger's resting counts for the words now being worked on: from just before they began.
    float PointedSince => (Time.time - speechStartedAt <= SpeechWindow ? speechStartedAt : Time.time) - PointBeforeSpeech;

    // The words call the toy what it is: "the flashlight" with the ray on a flashlight, "the bear" on a teddy.
    bool NamesToy(string text, Transform toy)
    {
        string name = FriendlyName(toy);
        if (Says(text, name))
            return true;
        if (OtherNames.TryGetValue(name, out string[] others))
            foreach (string other in others)
                if (Says(text, other))
                    return true;
        return false;
    }

    static bool Says(string text, string word)
    {
        return Regex.IsMatch(text, @"\b" + Regex.Escape(word) + @"(?:e?s)?\b", RegexOptions.IgnoreCase);
    }

    // The model's answer weighed with what the ray rested on for the words, where they do not lean on it. The ray says
    // exactly which one, the model's points are rough: a point on or close beside it means it. A point clearly elsewhere
    // stands: the words named something else.
    void TrustRay(VisionCommandResult result, CapturedView view)
    {
        if (!PointsWithRayOnly || view.HasSelectionRegion)
            return;
        if (pinnedSource == null && RayToyUsable && PointNear(result.objectX, result.objectY, view, rayToy))
            PinRayToy(result);
        if (pinnedDestination == null && rayBox != null && NumberedBox(result.destinationLabel) == null &&
            PointNear(result.destinationX, result.destinationY, view, rayBox))
        {
            pinnedDestination = rayBox;
            pinnedDestinationPoint = rayBoxPoint;
            result.destinationLabel = FriendlyName(rayBox);
            NotePointedChoice(rayBox, true, 0f);
        }
        // The toy is known and the box too: there is nothing left to ask about.
        if (!result.canExecute && WantsClarification(result) && pinnedSource != null &&
            (pinnedDestination != null || NumberedBox(result.destinationLabel) != null))
        {
            result.canExecute = true;
            result.needsClarification = false;
        }
    }

    bool RayToyUsable => rayToy != null && !rejectedTargets.Contains(rayToy) && !IsHeld(rayToy);

    void PinRayToy(VisionCommandResult result)
    {
        pinnedSource = rayToy;
        hasPinnedSourceRegionView = false;
        objectLabel = result.objectLabel = FriendlyName(rayToy);
        NotePointedChoice(rayToy, false, 0f);
    }

    // The model's point (0-1000) falls on the toy or box, or close beside it.
    bool PointNear(float x, float y, CapturedView view, Transform target)
    {
        if ((x <= 0f && y <= 0f) || target == null)
            return false;
        Collider[] parts = target.GetComponentsInChildren<Collider>();
        if (!TryShapeBounds(new Shape { root = target, parts = parts }, out Bounds bounds))
            return false;
        return AngleOff(view.ViewportPointToRay(x / CoordinateScale, 1f - y / CoordinateScale), bounds) <= rayAgreesDegrees;
    }

    // The drone asks after all: what the ray rested on is the first it shows.
    void ShowRayTargetFirst()
    {
        if (!PointsWithRayOnly || UsePointingSelectionRegion)
            return;
        Transform first = tourForDestination ? rayBox : RayToyUsable ? rayToy : null;
        if (first != null && first != pinnedSource && !rejectedTargets.Contains(first))
            tour.Add(new Candidate { label = FriendlyName(first), target = first, point = tourForDestination ? rayBoxPoint : Vector3.zero });
    }

    // "This one" while the drone shows a candidate, with the ray on another toy (box, when it shows boxes): that one.
    bool TryAnswerTourByRay(string text)
    {
        if (!PointsWithRayOnly || UsePointingSelectionRegion || !ToyDeixis.IsMatch(text))
            return false;
        float since = PointedSince;
        Transform shown = tourForDestination ? (pointedBoxAt >= since ? pointedBox : null) : (pointedToyAt >= since ? pointedToy : null);
        if (shown == null || shown == tour[tourIndex].target || rejectedTargets.Contains(shown))
            return false;
        speechStartedAt = float.NegativeInfinity;
        wordsPending = false;
        ChoosePointedTarget(shown, tourForDestination, tourForDestination ? pointedBoxPoint : Vector3.zero, 0f);
        return true;
    }

    // The targets the finger showed for spoken words, as choices by pointing (a toy chosen before was counted then).
    void NotePointed(Pointed pointed)
    {
        if (pointed.toy != null && !pointed.toyChosenBefore)
            NotePointedChoice(pointed.toy, false, pointed.toyOffset);
        if (pointed.box != null)
            NotePointedChoice(pointed.box, true, pointed.boxOffset);
    }

    // Tells the model what the finger showed, so the words that refer to it make sense.
    string PointingNote(Pointed pointed)
    {
        string note = string.Empty;
        if (pointed.toy != null)
            note += " [The user pointed at the object to move: the " + FriendlyName(pointed.toy) + ". Words such as " +
                "\"this\" or \"it\" mean that object. It is already identified; do not ask about it.]";
        if (pointed.box != null)
            note += " [The user pointed at the destination: " + FriendlyName(pointed.box) + ". Words such as \"here\" " +
                "or \"there\" mean it. It is already identified; do not ask about it.]";
        return note;
    }

    // The targets the finger showed are used as they are, as candidates the user chose are.
    void PinPointed(Pointed pointed)
    {
        NotePointed(pointed);
        if (pointed.toy != null)
        {
            pinnedSource = pointed.toy;
            hasPinnedSourceRegionView = false;
            objectLabel = FriendlyName(pointed.toy);
        }
        if (pointed.box != null)
        {
            pinnedDestination = pointed.box;
            pinnedDestinationPoint = pointed.boxPoint;
            destinationLabel = FriendlyName(pointed.box);
        }
    }


    // ---------- What the rays mean ----------

    // The toy a pointing ray means: the one it hits, or else (with a pointing assist) the one it passes closest to
    // within the assist's tolerance.
    bool TryPointedToy(Ray ray, Transform current, out Transform toy, out Vector3 spot)
    {
        toy = null;
        spot = Vector3.zero;
        if (NearestVisionHit(ray, out RaycastHit hit))
        {
            Rigidbody body = WholeBody(hit.collider);
            if (body != null && !body.isKinematic)
            {
                toy = body.transform;
                spot = hit.point;
                return true;
            }
        }
        if (ToyTolerance <= 0f)
            return false;
        float best = float.PositiveInfinity;
        foreach (Shape shape in SceneToys())
        {
            if (shape.root == null || IsHeld(shape.root) || !TryShapeBounds(shape, out Bounds bounds))
                continue;
            float angle = AngleOff(ray, bounds);
            if (shape.root == current)
                angle -= ToyTolerance * (PointStickiness - 1f);
            if (angle > ToyTolerance || angle >= best || !InSight(ray.origin, bounds, shape.root, false))
                continue;
            best = angle;
            toy = shape.root;
            spot = bounds.center;
        }
        return toy != null;
    }

    // Where a toy goes when the finger points along this ray: the box the ray reaches (past toys in front of it) or,
    // with a pointing assist, passes nearest within its tolerance, on its inside floor; with pointToBoxesOnly off, also
    // another surface that faces up.
    bool TryAimedPlace(Ray ray, Transform source, out Transform place, out Vector3 point)
    {
        if (TryBoxAlong(ray, source, out place, out point))
            return true;
        // A box whose floor could not be found is no place either.
        place = null;
        point = Vector3.zero;
        float best = float.PositiveInfinity;
        // Without a pointing assist only the box the ray reaches counts.
        if (BoxTolerance > 0f)
            foreach (Shape shape in SceneBoxes())
            {
                if (shape.root == null || !TryShapeBounds(shape, out Bounds bounds))
                    continue;
                float angle = AngleOff(ray, bounds);
                if (angle > BoxTolerance || angle >= best || !InSight(ray.origin, bounds, shape.root, true) ||
                    !TryBoxFloor(shape.root, source, out RaycastHit floor))
                    continue;
                best = angle;
                place = shape.root;
                point = floor.point;
            }
        if (place != null)
            return true;
        if (pointToBoxesOnly || !NearestVisionHit(ray, out RaycastHit hit) || hit.normal.y < 0.5f ||
            WholeBody(hit.collider) != null)
            return false;
        place = WholeObject(hit.collider);
        point = hit.point;
        return true;
    }

    // Degrees between a ray and the edge of a box of space; 0 when the ray goes through it.
    static float AngleOff(Ray ray, Bounds bounds)
    {
        Vector3 toward = bounds.center - ray.origin;
        float distance = toward.magnitude;
        if (distance < 1e-3f)
            return 0f;
        float radius = Mathf.Min(bounds.extents.magnitude * 0.8f, distance);
        return Mathf.Max(0f, Vector3.Angle(ray.direction, toward) - Mathf.Asin(radius / distance) * Mathf.Rad2Deg);
    }

    // Nothing solid stands between the hand and the thing; with pastToys, toys in front of it (a box) do not count.
    bool InSight(Vector3 from, Bounds bounds, Transform target, bool pastToys)
    {
        Vector3 toward = bounds.center - from;
        float open = toward.magnitude - bounds.extents.magnitude;
        if (open <= 0f)
            return true;
        foreach (RaycastHit hit in Physics.RaycastAll(new Ray(from, toward), open, VisionLayers, QueryTriggerInteraction.Ignore))
        {
            if (IsRobotPart(hit.collider) || hit.collider.transform.IsChildOf(target) ||
                (pastToys && WholeBody(hit.collider) != null))
                continue;
            return false;
        }
        return true;
    }

    bool IsHeld(Transform toy)
    {
        return robotMove != null && toy.IsChildOf(robotMove.transform);
    }

    static bool TryShapeBounds(Shape shape, out Bounds bounds)
    {
        bounds = default;
        bool found = false;
        foreach (Collider part in shape.parts)
        {
            if (part == null || !part.enabled || !part.gameObject.activeInHierarchy)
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

    // The movable toys with their colliders, gathered afresh for each command by hand.
    List<Shape> SceneToys()
    {
        if (sceneToys.Count == 0)
            GatherShapes(sceneToys, part =>
            {
                Rigidbody toy = WholeBody(part);
                return toy != null && !toy.isKinematic ? toy.transform : null;
            });
        return sceneToys;
    }

    // The numbered boxes with their parts, gathered once.
    List<Shape> SceneBoxes()
    {
        if (sceneBoxes.Count == 0)
            GatherShapes(sceneBoxes, part => TryBoxOf(part, out Transform box) ? box : null);
        return sceneBoxes;
    }

    static void GatherShapes(List<Shape> shapes, System.Func<Collider, Transform> owner)
    {
        var parts = new Dictionary<Transform, List<Collider>>();
        foreach (Collider part in FindObjectsByType<Collider>(FindObjectsSortMode.None))
        {
            Transform root = part.isTrigger ? null : owner(part);
            if (root == null)
                continue;
            if (!parts.TryGetValue(root, out List<Collider> list))
                parts[root] = list = new List<Collider>();
            list.Add(part);
        }
        foreach (KeyValuePair<Transform, List<Collider>> entry in parts)
            shapes.Add(new Shape { root = entry.Key, parts = entry.Value.ToArray() });
    }


    // ---------- Showing the choice ----------

    // Tags over what the finger chose: √ the chosen toy (? while the stopped drone asks about it), ? the toy the finger
    // is on and ↓ the box, with a bar that fills while the finger rests there (progress < 0: none); the things themselves
    // light up as well. Without pointing feedback only the choice is shown. The tags are rebuilt only when something
    // changed.
    void ShowGestureMarks(Transform source, bool correcting, float progress)
    {
        highlight.Show(correcting ? null : source, ShowPointingFeedback ? hoveredTarget : null, progress);
        wantedMarks.Clear();
        wantedLabels.Clear();
        if (source != null)
        {
            wantedMarks.Add(source);
            wantedLabels.Add(correcting ? PointedLabel : MarkedLabel);
        }
        int hovered = -1;
        if (ShowPointingFeedback && hoveredTarget != null && hoveredTarget != source)
        {
            hovered = wantedMarks.Count;
            wantedMarks.Add(hoveredTarget);
            wantedLabels.Add(hoveredBox ? PlaceLabel : PointedLabel);
        }
        DroneDialogUI display = Dialog();
        if (!SameMarks())
        {
            shownMarks.Clear();
            shownMarks.AddRange(wantedMarks);
            shownLabels.Clear();
            shownLabels.AddRange(wantedLabels);
            if (display != null)
            {
                display.ShowLabeledTags(wantedMarks, wantedLabels);
                if (source != null)
                    display.HighlightTag(0);
            }
        }
        if (display != null && hovered >= 0)
            display.SetTagProgress(hovered, progress);
    }

    bool SameMarks()
    {
        if (wantedMarks.Count != shownMarks.Count)
            return false;
        for (int i = 0; i < wantedMarks.Count; i++)
            if (wantedMarks[i] != shownMarks[i] || wantedLabels[i] != shownLabels[i])
                return false;
        return true;
    }

    void ClearGestureMarks()
    {
        if (shownMarks.Count > 0 && dialog != null)
            dialog.ClearTags();
        ForgetGestureMarks();
        highlight.Clear();
    }

    // The tags were changed elsewhere: show the gesture tags afresh next time.
    void ForgetGestureMarks()
    {
        shownMarks.Clear();
        shownLabels.Clear();
    }

    // What the user can do now, short enough for one line of VoiceManager's panel.
    string DescribeGestures(bool correcting)
    {
        if (isProcessing)
            return "Thinking...";
        if (Corrections != CorrectionMode.Default && (AwaitingReview || finishPending || (robotMove != null && robotMove.IsBusy)))
            return CorrectionStatus;
        if (correcting)
            return PointsWithRayOnly ? "Stopped: say continue, or tell me what to change"
                : speechWithGestures ? "Stopped: say continue, or point at another toy or box"
                : "Stopped: thumbs up continues, point to change, thumbs down cancels";
        if (Touring)
            return PointsWithRayOnly ? "Say yes or no, or tell me which one" : speechWithGestures
                ? "Say yes or no, or point at the one you mean" : "Thumbs up: yes. Thumbs down: next one";
        if (IsAwaitingClarification)
            return PointsWithRayOnly ? "Answer; you can point while you talk" : speechWithGestures
                ? "Answer, or point at the one you mean" : "Thumbs up: yes. Thumbs down: cancel";
        if (gesturesPaused)
            return "Waiting for the next command";
        if (gestureStep == GestureStep.Listening)
            return !speechWithGestures ? "Point at the toy to move and hold"
                : HoldToTalk ? "Hold a trigger and talk, or point at a toy and hold" : "Say Leon + command, or point at a toy and hold";
        if (gestureStep == GestureStep.Marked)
            return PointsWithRayOnly ? "Say where to put it" : speechWithGestures ? "Point at a box and hold, or say where" : "Point at a box and hold";
        if (robotMove != null && robotMove.IsBusy)
            return speechWithGestures ? "Working (say stop to stop it)" : palmStopsTask ? "Working (raise a palm to stop it)" : "Working...";
        if (!gestures.AnyHandTracked)
            return gestures.simulateWithKeys ? "No hands seen (keys: F2 point, F4/F5 thumbs)" : "No hands seen: hold them up in view";
        if (PointsWithRayOnly)
            return HoldToTalk ? "Hold a trigger and talk; point at what you mean" : "Say Leon + command; point at what you mean";
        return "Ready";
    }

    // How the drone names what it was shown by hand: Grid_Unit_05 is box 5, "Teddy (3)" a teddy.
    string FriendlyName(Transform target)
    {
        string name = target.name;
        if (IsBox(target))
        {
            string number = name.Substring(boxNamePrefix.Length).TrimStart('0');
            if (number.Length > 0)
                return "box " + number;
        }
        name = Regex.Replace(name, @"\s*\(\d+\)$", string.Empty);
        return Regex.Replace(name, @"(?<=[a-z])(?=[A-Z])|_", " ").Trim().ToLowerInvariant();
    }

    bool IsBox(Transform target)
    {
        return !string.IsNullOrEmpty(boxNamePrefix) && target.name.StartsWith(boxNamePrefix, System.StringComparison.Ordinal);
    }
}
