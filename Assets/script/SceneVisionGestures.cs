using System.Collections.Generic;
using System.Text.RegularExpressions;
using UnityEngine;

// Commands given by hand (VoiceManager's Command Input: Gesture), or by hand and voice together (Voice And Gesture).
// Pointing only: when free, the drone asks "Which one do you want?" and the user points at a toy, holding the finger
// still until the bar over its tag fills; then it asks "Where should I put it?" and the user points at a box the same
// way, which starts the task through the same path as a spoken command. Pointing at another toy changes the choice.
// Thumbs up / down answer the drone's questions (continue or yes / cancel or no), and a palm raised toward the drone
// during a task stops it as a stare (or "stop") does; then pointing at another toy or box changes the task. Targets
// come straight from the finger's ray; no image goes to the model. Without the beam, the toy or box nearest the
// finger's direction is taken as meant, so a rough point still chooses something and a wrong guess can be corrected.
// With voice as well, the toy or box the finger rests on while the user speaks stands for "this" and "there", and
// pointing answers the drone's spoken questions.
public partial class SceneVision
{
    [Header("Gesture commands")]
    [Tooltip("Hold the finger on a toy or a box this long to choose it.")]
    [SerializeField, Range(.2f, 3f)] private float pointDwellSeconds = 1f;
    [Tooltip("How far beside a toy the pointing ray may pass and still mean it, in degrees.")]
    [SerializeField, Range(1f, 15f)] private float pointToleranceDegrees = 5f;
    [Tooltip("A ray that passes within this many degrees of a box means that box.")]
    [SerializeField, Range(2f, 25f)] private float boxSnapDegrees = 10f;
    [Tooltip("Without the beam (HandGestureInput.showPointer off) people point less precisely: the toy or box nearest the " +
        "finger's direction within this many degrees counts as pointed at, so a rough point still chooses something. A " +
        "wrong guess is corrected by pointing again.")]
    [SerializeField, Range(5f, 30f)] private float guessToleranceDegrees = 15f;
    [Tooltip("On: only the numbered boxes can be pointed at as where a toy goes. Off: another surface that faces up " +
        "can be too, as a spoken destination can.")]
    [SerializeField] private bool pointToBoxesOnly = true;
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
    private bool speechWithGestures, gesturesPaused, gesturePractice, waitForRelease;
    // What stopped the running task, in the drone's words ("You said stop"); none: a stare.
    private string stopCause;
    private GestureStep gestureStep;
    private float hoverSince, askedAt, nextAskAt, speechStartedAt = float.NegativeInfinity;
    // refusedTarget: a box the drone could not use, not chosen again until the finger leaves it.
    private Transform gestureSource, hoveredTarget, refusedTarget;
    private bool hoveredBox;
    private Vector3 hoveredPoint;
    // The last toy and box the finger rested on, and when: "this" and "there" in what the user says.
    private Transform pointedToy, pointedBox;
    private Vector3 pointedBoxPoint;
    private float pointedToyAt = float.NegativeInfinity, pointedBoxAt = float.NegativeInfinity;
    private float pointedToyOffset, pointedBoxOffset;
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
        @"\b(?:here|there)\b|\b(?:this|that)\s+box\b|这里|那里|这儿|那儿|(?:这|那)个?[盒箱]", RegexOptions.IgnoreCase);
    private static readonly Regex ObjectDeixis = new Regex(
        @"\b(?:this|that|these|those|it)\b(?!\s+box)|(?:这|那)个(?![盒箱])|它", RegexOptions.IgnoreCase);
    // "Stop" and the like, alone or after the name.
    private static readonly Regex StopRequest = new Regex(
        @"^(?:(?:hey|ok|okay)[\s,]+)?(?:leon[\s,.!]*)?(?:please\s+)?(?:stop|wait|hold on|halt|freeze|停下?|停止|停一下|等一下|别动)" +
        @"(?:[\s,.!。！]+(?:stop|wait|please|now|it|there|leon))*[\s,.!?。！？]*$", RegexOptions.IgnoreCase);

    public bool UsesGestures => gestures != null;
    // What the user can do now, for VoiceManager's status line.
    public string GestureStatus { get; private set; } = string.Empty;
    // With voice as well, VoiceManager says while the user speaks: a choice by finger then waits for the words, which
    // may be about what the finger shows.
    public bool UserSpeaking { get; set; }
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

    // "Stop" and the like, alone or after the name.
    public static bool IsStopRequest(string text)
    {
        return StopRequest.IsMatch((text ?? string.Empty).Trim());
    }

    // Where the beam shows, people point precisely enough for the tight tolerances; without it, the wider guess.
    float ToyTolerance => gestures != null && !gestures.showPointer ? guessToleranceDegrees : pointToleranceDegrees;
    float BoxTolerance => gestures != null && !gestures.showPointer ? Mathf.Max(boxSnapDegrees, guessToleranceDegrees) : boxSnapDegrees;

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

    string NewCommandHint => !UsesGestures ? "Say Leon + a new command."
        : speechWithGestures ? "Point at a toy, or say Leon + a new command." : "Point at a toy for a new command.";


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
        UserSpeaking = waitForRelease = false;
        sceneBoxes.Clear();
        pointedToy = pointedBox = null;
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
        // No gesture is needed to get the drone's attention: when free, it asks for the next command by itself.
        else if (gestureStep == GestureStep.Idle && free && !waitForRelease && Time.time >= nextAskAt)
            BeginListening();
        // Nothing is chosen by hand while the drone still works out a command, which would race with its answer.
        bool choosing = !gesturesPaused && !isProcessing && (gestureStep != GestureStep.Idle || correcting || asking);
        if (choosing)
            UpdateChoice(correcting, asking);
        else if (shownMarks.Count > 0)
            ClearGestureMarks();
        GestureStatus = DescribeGestures(correcting);
    }

    bool FreeToAsk()
    {
        return isActiveAndEnabled && robotMove != null && !isProcessing && !robotMove.IsBusy &&
            !robotMove.IsAwaitingCorrection && !robotMove.IsShowingTarget && !IsAwaitingClarification;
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
                "Point at a toy" + hold + (speechWithGestures ? ", or say Leon + your command." : "."),
                practice);
    }


    // ---------- The other gestures ----------

    // A palm raised toward the drone stops a running task (palmStopsTask); while the drone asks, it repeats the question.
    void OnPalmRaised()
    {
        if (!isActiveAndEnabled || robotMove == null || isProcessing || robotMove.IsAwaitingCorrection)
            return;
        if (gestureStep != GestureStep.Idle)
        {
            PromptGestureStep();
            return;
        }
        if (!robotMove.IsBusy || !palmStopsTask)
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
        if (robotMove.IsAwaitingCorrection)
            FindObject("continue");
        else if (Touring || IsAwaitingClarification)
            FindObject("yes");
    }

    void OnThumbsDown()
    {
        if (!isActiveAndEnabled || robotMove == null || isProcessing)
            return;
        if (gestureStep == GestureStep.Marked)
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
    // as well), a toy or box answers.
    void UpdateChoice(bool correcting, bool asking)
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
        // A fast hand sweeps over things it does not mean: the finger has to rest.
        if (gestures.HandMoving)
            hoverSince = Time.time;
        else if (target != hoveredTarget)
        {
            hoveredTarget = target;
            hoveredBox = isBox;
            hoverSince = Time.time;
        }
        if (target == hoveredTarget)
            hoveredPoint = spot;
        if (refusedTarget != null && target != refusedTarget)
            refusedTarget = null;
        // Counted from the question at the earliest, so a finger that happened to rest somewhere is not taken at once.
        float held = hoveredTarget != null ? Mathf.Max(0f, Time.time - Mathf.Max(hoverSince, askedAt + FreshQuestionSeconds)) : 0f;
        if (hoveredTarget != null && held >= SteadyPointSeconds)
            RememberPointed(hoveredTarget, hoveredBox, hoveredPoint, pointing ? Offset(ray, hoveredTarget, hoveredBox) : 0f);
        // A box can be chosen once the toy is known; while the user speaks, the words decide what the finger meant.
        bool speaking = UserSpeaking && Time.time - speechStartedAt < MaxSpeechHold;
        bool choosable = hoveredTarget != null && hoveredTarget != refusedTarget &&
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
            gestures.ShowPointer(ray.origin, target != null ? spot : PointerEnd(ray), target != null || onSource);
        ShowGestureMarks(source, correcting, choosable ? held / pointDwellSeconds : -1f);
    }

    // The ray hits the toy, or passes within half the pointing tolerance of it.
    bool PointsAt(Ray ray, Transform toy)
    {
        if (NearestVisionHit(ray, out RaycastHit hit) && hit.collider.transform.IsChildOf(toy))
            return true;
        foreach (Shape shape in SceneToys())
            if (shape.root == toy && TryShapeBounds(shape, out Bounds bounds))
                return AngleOff(ray, bounds) <= pointToleranceDegrees * .5f;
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

    // A toy or box chosen by pointing, for the log and the study's pointing measures.
    void NotePointedChoice(Transform target, bool isBox, float offset)
    {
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
        Say("Sorry, I can't put it there.", ShortText(reason, 120), "Point at another box, or thumbs down to cancel");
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
    // somewhere by chance does not override what was said.
    Pointed TakePointedTargets(string text)
    {
        var pointed = new Pointed();
        if (!speechWithGestures || gestures == null)
            return pointed;
        float began = Time.time - speechStartedAt <= SpeechWindow ? speechStartedAt : Time.time;
        float since = began - PointBeforeSpeech;
        speechStartedAt = float.NegativeInfinity;
        bool refersToToy = ObjectDeixis.IsMatch(text);
        if (gestureStep == GestureStep.Marked && gestureSource != null && (refersToToy || !IsNewTransferCommand(text)))
        {
            pointed.toy = gestureSource;
            pointed.toyChosenBefore = true;
        }
        else if (refersToToy && pointedToy != null && pointedToyAt >= since)
        {
            pointed.toy = pointedToy;
            pointed.toyOffset = pointedToyOffset;
        }
        if (PlaceDeixis.IsMatch(text) && pointedBox != null && pointedBoxAt >= since)
        {
            pointed.box = pointedBox;
            pointed.boxPoint = pointedBoxPoint;
            pointed.boxOffset = pointedBoxOffset;
        }
        return pointed;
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

    // The toy a pointing ray means: the one it hits, or else the one it passes closest to within the tolerance (wider
    // without the beam).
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

    // Where a toy goes when the finger points along this ray: the box the ray reaches (past toys in front of it) or
    // passes nearest within the tolerance (wider without the beam), on its inside floor; with pointToBoxesOnly off, also
    // another surface that faces up.
    bool TryAimedPlace(Ray ray, Transform source, out Transform place, out Vector3 point)
    {
        if (TryBoxAlong(ray, source, out place, out point))
            return true;
        // A box whose floor could not be found is no place either.
        place = null;
        point = Vector3.zero;
        float best = float.PositiveInfinity;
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

    Vector3 PointerEnd(Ray ray)
    {
        return NearestVisionHit(ray, out RaycastHit hit) ? hit.point : ray.GetPoint(PointerReach);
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
    // is on and ↓ the box, with a bar that fills while the finger rests there (progress < 0: none). Without pointing
    // feedback only the choice is tagged. Rebuilt only when something changed.
    void ShowGestureMarks(Transform source, bool correcting, float progress)
    {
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
        if (correcting)
            return speechWithGestures ? "Stopped: say continue, or point at another toy or box"
                : "Stopped: thumbs up continues, point to change, thumbs down cancels";
        if (Touring)
            return speechWithGestures ? "Say yes or no, or point at the one you mean" : "Thumbs up: yes. Thumbs down: next one";
        if (IsAwaitingClarification)
            return speechWithGestures ? "Answer, or point at the one you mean" : "Thumbs up: yes. Thumbs down: cancel";
        if (gesturesPaused)
            return "Waiting for the next command";
        if (gestureStep == GestureStep.Listening)
            return speechWithGestures ? "Say Leon + command, or point at a toy and hold" : "Point at the toy to move and hold";
        if (gestureStep == GestureStep.Marked)
            return speechWithGestures ? "Point at a box and hold, or say where" : "Point at a box and hold";
        if (robotMove != null && robotMove.IsBusy)
            return speechWithGestures ? "Working (say stop to stop it)" : palmStopsTask ? "Working (raise a palm to stop it)" : "Working...";
        if (!gestures.AnyHandTracked)
            return gestures.simulateWithKeys ? "No hands seen (keys: F2 point, F4/F5 thumbs)" : "No hands seen: hold them up in view";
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
