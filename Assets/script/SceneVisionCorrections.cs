using System.Collections;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

// Correcting the drone in the correction study (UserStudy's three correction conditions, all with voice and pointing).
// AfterTask: it does not listen while it works; once it is done it asks whether that is right, and a correction makes
// it do the task again. WhileWorking: it listens while it works (trigger held) but neither stops, nor turns to the user,
// nor answers; a correction changes its target on the way. StopToListen: pressing the trigger while it works stops it
// at once and it turns to the user; once the words are in (trigger let go) it carries on toward the corrected target.
// A correction is said, pointing or not: "no, box 5", "not this one, that one", "put it there", "the pink bear"; the
// vision model is asked only about a toy or box described in words, in one short question that has to choose. A wrong
// toy the drone already holds, or has put down, goes back where it lay before it fetches the right one. Recognising
// words and asking the model take seconds: a correction said while the drone worked that is understood only once the toy
// is down, or once the task is done, is carried out then (the trial waits for it). Default is the behaviour before the
// study: "stop", a raised palm or a stare stops a task and the drone asks what is wrong. For each trial the study can
// plan a mistake (BeginTrial): the drone's first task takes another toy or box than it was given, so there is something
// to correct.
public partial class SceneVision
{
    public enum CorrectionMode { Default, AfterTask, WhileWorking, StopToListen }

    // Set by UserStudy for the condition being run.
    public CorrectionMode Corrections { get; set; }
    // After Task: the drone has finished and waits to hear whether that is right.
    public bool AwaitingReview { get; private set; }
    public bool IsReturningToy => returnedToy != null;
    // After Task: the user said (or the study's panel says) the result is right.
    public event System.Action ResultConfirmed;

    private struct Rest
    {
        public Transform surface;
        public Vector3 point;
    }

    private const string ListeningCause = "You pressed the trigger";
    // Stop To Listen: speech in a press whose words never arrive lets the drone carry on after this many seconds.
    private const float ListenWaitSeconds = 10f;
    private const string ListenHint = "Tell me what to change, then let go of the trigger";

    // The trial's planned mistake, for its first task.
    private Transform plannedToy, plannedBox;
    // Where each toy the drone took in this trial lay before (the middle of its underside, and what it lay on).
    private readonly Dictionary<Transform, Rest> rests = new Dictionary<Transform, Rest>();
    // Independent of the last successful task: unsuccessful corrections still refine the next attempt.
    private readonly List<string> correctionInstructions = new List<string>();
    // Freeze the dialogue before corrections begin. Successful corrections update taskHistory, so using it as
    // the next base would recursively repeat every earlier correction.
    private string correctionBaseHistory;
    private readonly List<VisionMessage> correctionBaseConversation = new List<VisionMessage>();
    private bool? correctionFindBox;
    // A wrong toy on its way back (returnedToy), and the corrected task that follows once it is down.
    private Transform returnedToy, followSource, followPlace;
    private Vector3 followPoint;
    // Stop To Listen: stopped by the trigger, listening; resumeAt: when to carry on if no words come.
    private bool listeningStop;
    private float resumeAt = -1f;
    // The vision step running works out a correction of the task, not a new command.
    private bool correctionStep;

    // A correction understood once the toy was already down: carried out once the task is done.
    private sealed class LateFix
    {
        public Transform toy, box;
        public Vector3 point;
        public string change, how, said, inputId;
    }
    private LateFix lateFix;
    // While Working / Stop To Listen: the task is done, but a correction is still being said or worked out; the trial
    // ends once it is in (finishWaitUntil at the latest; quietSince: nothing is being heard or worked out any more).
    private bool finishPending;
    private float finishWaitUntil, quietSince = -1f;
    private const float FinishWaitSeconds = 20f, QuietSeconds = .75f;

    // "box 5", "box number five", "number 5", "the fifth box", "5th box".
    private static readonly Regex BoxNumberInText = new Regex(
        @"\b(?:box(?:es)?\s*(?:number|no\.?)?|number)\s*#?\s*(?<n>\d{1,2}|one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve)\b" +
        @"|\b(?<n>first|second|third|fourth|fifth|sixth|seventh|eighth|ninth|tenth|eleventh|twelfth|\d{1,2}(?:st|nd|rd|th))\s+box\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    // A number on its own, perhaps after a no ("no, five"): with numbered boxes, a box. Not "one", mostly "that one".
    private static readonly Regex BareBoxNumber = new Regex(
        @"^(?:(?:no|nope|not|wrong|sorry|um+|uh+)[\s,.!]+)*(?:(?:in|into|to)\s+)?" +
        @"(?<n>\d{1,2}|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve)(?:[\s,.!]+please)?[\s,.!?]*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    // Words that show a toy with the finger in a correction ("not this one, that one"); "it" is the toy being moved.
    private static readonly Regex ToyDeixis = new Regex(@"\b(?:this|that|these|those)\b(?!\s+box)|(?:这|那)个(?![盒箱])",
        RegexOptions.IgnoreCase);
    private static readonly Regex AnotherToy = new Regex(@"\b(?:another|other|different)\s+(?:one|toy|object)\b|另一个|另一只",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    // Words that only reject, point, or carry the toy somewhere; what is left describes a toy or box for the model.
    private static readonly Regex CorrectionFiller = new Regex(
        @"\b(?:no|nope|nah|not|wrong|stop|wait|hold|on|sorry|oops|oh|um+|uh+|er+m?|hey|leon|ok|okay|please|actually|instead|" +
        @"again|yes|yeah|i|i'?m|mean|meant|want|wanted|said|say|it|it'?s|its|is|was|that'?s|this|that|these|those|one|ones|" +
        @"here|there|put|place|move|take|bring|get|drop|go|goes|should|be|in|into|to|inside|onto|at|the|a|an|box|boxes|number|" +
        @"thing)\b|\d+|[^\p{L}\s]+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    // An answer to "Is it right?" that says it is.
    private static readonly Regex RightReply = new Regex(
        @"^(?:(?:yes|yeah|yep|yup|right|correct|good|great|perfect|done|fine|ok|okay|sure|exactly|thanks|thank you|" +
        @"well done|good job|all good|that'?s (?:it|right|correct|good|fine|perfect|great)|it'?s (?:right|correct|good|fine|ok|okay)|" +
        @"是|是的|对|对的|没错|好的?|可以)[\s,.!]*)+$",
        RegexOptions.IgnoreCase);

    // ---------- What VoiceManager and UserStudy ask ----------

    // Whether a press of the trigger is heard now: in After Task not while the drone works out or carries out a task.
    public bool ListensNow => Corrections != CorrectionMode.AfterTask || !(isProcessing || (robotMove != null && robotMove.IsBusy));

    // A trial of the study begins: the last one's corrections are forgotten, and this one's mistake is planned.
    public void BeginTrial(Transform wrongToy, Transform wrongBox)
    {
        ClearInputTrace();
        ClearPredefinedTrial();
        ResetCorrections();
        ClearCorrectionEvidence();
        if (SilentExecution)
        {
            EndClarification();
            EndGesture();
        }
        rests.Clear();
        plannedToy = wrongToy;
        plannedBox = wrongBox;
        lastModelName = lastModelObjectLabel = lastModelDestinationLabel = string.Empty;
        lastModelLatencyMs = -1f;
        lastModelObjectX = lastModelObjectY = lastModelDestinationX = lastModelDestinationY = float.NaN;
        RecordSelectionRegion(false, Vector3.zero, 0f, 0f);
    }

    // The trigger pressed to talk: track this utterance; its image is captured when the words are submitted. Stop To
    // Listen: pressed while the drone works, it stops at once and turns to the user.
    public void NoteTalkPressed()
    {
        talking = true;
        wordsPending = false;
        if (Corrections != CorrectionMode.StopToListen || robotMove == null || !trackingAvatarTask || !robotMove.IsBusy)
            return;
        if (robotMove.IsAwaitingCorrection)
        {
            // Stopped already: it listens again (a question of its own stays up).
            resumeAt = -1f;
            if (listeningStop && !IsAwaitingClarification)
                SayCorrectionFeedback("Yes? I'm listening.", null, ListenHint);
            return;
        }
        // OnCorrectionRequested runs inside the call and turns the drone to the user.
        stopCause = ListeningCause;
        if (!robotMove.TryPauseForCorrection("Stopped: you pressed the trigger; listening"))
        {
            stopCause = null;
            Flash("Almost done!");
        }
    }

    // The trigger let go. Stop To Listen: without speech in the press
    // the drone carries on at once; with speech it waits for the words, and carries on if they never come.
    public void NoteTalkReleased(bool speech)
    {
        talking = false;
        wordsPending = speech && PointsWithRayOnly;
        if (!listeningStop || IsAwaitingClarification)
            return;
        if (!speech)
        {
            ResumeAfterListening("OK, carrying on.");
            return;
        }
        SayCorrectionFeedback("OK...");
        resumeAt = Time.time + ListenWaitSeconds;
    }

    // Whisper found no words in the press after all.
    public void NoteNoWords()
    {
        if (listeningStop && resumeAt >= 0f && !isProcessing && !IsAwaitingClarification)
            ResumeAfterListening("OK, carrying on.");
    }

    // After Task: the user (or the study's panel) says the result is right; the trial is done.
    public void ConfirmResult(string how = "the panel")
    {
        if (!AwaitingReview)
            return;
        if (isProcessing)
            CancelCorrectionStep(null);
        EndReview();
        ForgetConversation();
        LogInteraction("confirmed", how);
        Flash("Great!");
        try { ResultConfirmed?.Invoke(); }
        catch (System.Exception exception) { Debug.LogException(exception, this); }
    }

    // ---------- Each frame ----------

    void UpdateCorrections()
    {
        // In the correction study only the trigger stops a task (Stop To Listen), never a stare.
        if (robotMove != null)
            robotMove.StopsOnStare = Corrections == CorrectionMode.Default;
        if (finishPending)
        {
            // The words heard meanwhile led to nothing (no words, not a correction), or took too long: the trial ends.
            if (talking || UserSpeaking || isProcessing)
                quietSince = -1f;
            else if (quietSince < 0f)
                quietSince = Time.time;
            if ((quietSince >= 0f && Time.time - quietSince >= QuietSeconds) || Time.time >= finishWaitUntil)
                CompletePendingFinish(Time.time >= finishWaitUntil ? "waited too long" : "nothing to change");
        }
        if (!listeningStop)
            return;
        // The stopped task went away (cancelled, failed): nothing to listen for any more.
        if (robotMove == null || !robotMove.IsAwaitingCorrection)
        {
            listeningStop = false;
            resumeAt = -1f;
        }
        else if (resumeAt >= 0f && Time.time >= resumeAt && !isProcessing && !IsAwaitingClarification)
            ResumeAfterListening("OK, carrying on.");
    }

    // While the drone works on a task, is stopped to listen, or waits to hear whether it got it right, a correction comes
    // in words: pointing then only shows what they refer to.
    bool CorrectsByWords => Corrections != CorrectionMode.Default &&
        (AwaitingReview || finishPending || (trackingAvatarTask && robotMove != null && robotMove.IsBusy));

    // The drone answers a correction in words when stopped to listen (Stop To Listen) or after the task; While Working
    // it never does.
    bool CorrectionAnswers => !SilentExecution && (Corrections == CorrectionMode.StopToListen || AwaitingReview);

    // What the user can do now, for VoiceManager's status line.
    string CorrectionStatus => AwaitingReview ? "Done: say yes if it is right, or hold a trigger and correct it"
        : finishPending ? "Done: still hearing your correction"
        : Corrections == CorrectionMode.AfterTask ? "Working: it listens again once it is done"
        : Corrections == CorrectionMode.WhileWorking ? "Working: hold a trigger to correct it"
        : listeningStop ? "Stopped: tell it what to change" : "Working: hold a trigger to stop and correct it";

    // ---------- Words while it works or waits for the check ----------

    // Words to the drone while it works on a task or waits for the check: a correction, a yes or continue, a cancel.
    // False: no task to correct now; the words go the usual way (a new command, an answer to a question).
    bool TryCorrect(string text)
    {
        if (Corrections == CorrectionMode.Default || robotMove == null)
            return false;
        bool working = trackingAvatarTask && robotMove.IsBusy;
        if (!working && !AwaitingReview && !finishPending)
            return false;
        if (working && Corrections == CorrectionMode.AfterTask)
        {
            RecordInputDisposition("not-listening", "post-hoc-task-running");
            // Typed, or begun before the task started: it does not listen while it works.
            LogInteraction("not_listening", text);
            return true;
        }
        string plainReceived = AfterStop(text).TrimEnd(TerminalPunctuation).Trim();
        bool unchangedReply = RightReply.IsMatch(plainReceived) || ContinueReply.IsMatch(plainReceived) ||
            (YesReply.IsMatch(plainReceived) && !ToyDeixis.IsMatch(plainReceived));
        if (PredefinedTrialActive && !unchangedReply && !IsCancellation(AfterStop(text)))
            LogInteraction("predefined_correction_received", text);
        resumeAt = -1f;
        // Newer words replace a correction the model is still working out.
        if (isProcessing)
            CancelCorrectionStep(text);
        HandleCorrection(text);
        if (!isProcessing)
        {
            stepView?.Drop();
            stepView = null;
        }
        return true;
    }

    void HandleCorrection(string text)
    {
        Pointed pointed = TakePointedCorrection(text);
        string words = AfterStop(text);
        string plain = words.TrimEnd(TerminalPunctuation).Trim();
        bool shown = pointed.toy != null || pointed.box != null;
        if (IsCancellation(words) && plain.Length > 0)
        {
            CancelCorrectedTask(text);
            return;
        }
        // A yes or continue means that, wherever the finger happens to rest ("this one" with the finger is a correction).
        if (RightReply.IsMatch(plain) || ContinueReply.IsMatch(plain) || (YesReply.IsMatch(plain) && !ToyDeixis.IsMatch(plain)))
        {
            NoChange(text);
            return;
        }
        if (plain.Length > 0 && !IsStopRequest(text))
        {
            correctionInstructions.Add(words);
            LogInteraction("correction_context", "utterance=" + correctionInstructions.Count + "; " + words);
        }
        if (!shown)
        {
            if (plain.Length == 0 || IsStopRequest(text))
            {
                CorrectionUnclear(text);
                return;
            }
        }
        // A spoken box number is a visual description, not a lookup into the scene hierarchy.
        bool hasExplicitDestination = TryExplicitCorrectionDestination(words, out string destinationWords);
        bool sourceLocation = BoxNumberIsSourceLocation(words) && !hasExplicitDestination;
        bool numberedDestination = !sourceLocation && HasNumberedBoxDescription(hasExplicitDestination ? destinationWords : words);
        if (numberedDestination)
        {
            // Do not let an incidental pointing hit replace an explicitly spoken destination.
            pointed.box = null;
        }
        NotePointed(pointed);
        bool namesToy = NamesAnyToyKind(words);
        bool anotherToy = AnotherToy.IsMatch(words) || (namesToy &&
            Regex.IsMatch(words, @"\b(?:another|other|different)\b", RegexOptions.IgnoreCase));
        bool notThisToy = StartsWithNo.IsMatch(plain) || anotherToy;
        bool aboutBox = CorrectionWantsBox(words, sourceLocation, pointed.box != null, namesToy, anotherToy,
            correctionFindBox, stepView != null && stepView.pointedIsBox);
        correctionFindBox = aboutBox;
        LogInteraction("correction_intent", "target=" + (aboutBox ? "box" : "toy") +
            "; differentToy=" + anotherToy + "; words=" + words);
        BeginCorrectionConversation(words + PointingNote(pointed));
        if (hasExplicitDestination && namesToy && !sourceLocation)
            // Resolve both changed ends from this image, and apply only after both visual checks succeed.
            AskModelForCorrection(words, true, null, null, Vector3.zero, notThisToy, true);
        else if (aboutBox)
            AskModelForCorrection(words, true, taskSource, null, Vector3.zero, false);
        else
            // Every descriptive reply gets a fresh visual search, including a bare no with an active task.
            AskModelForCorrection(words, false, null, taskDestination, taskPlacePoint, notThisToy);
    }

    // Explicit toy language overrides an earlier box correction or an incidental pointing hit.
    // "There's another one" describes an object; "put it there" still describes a destination.
    static bool CorrectionWantsBox(string words, bool sourceLocation, bool hasBox, bool namesToy,
        bool anotherToy, bool? previousBox, bool pointedAtBox)
    {
        if (sourceLocation)
            return false;
        if (hasBox || MentionsBox.IsMatch(words) || HasNumberedBoxDescription(words))
            return true;
        if (PlaceDeixis.IsMatch(words) && Regex.IsMatch(words,
            @"\b(?:put|place|drop|move|take|bring)\b.*\b(?:here|there)\b(?:\s+please)?[\s,.!?]*$", RegexOptions.IgnoreCase))
            return true;
        if (namesToy || anotherToy || ToyDeixis.IsMatch(words))
            return false;
        if (PlaceDeixis.IsMatch(words))
            return true;
        return previousBox ?? pointedAtBox;
    }

    // What the finger showed for a correction, from just before its words began: a box where the words are about a
    // place ("there", "this box"), a toy where they show one ("this one, not that"); with neither, whatever it showed
    // last ("no!" while pointing at the right box), unless the words themselves describe what they mean ("no, the pink
    // one": the finger resting somewhere meanwhile means nothing). With the ray only, a word for what the toy is counts as
    // well ("no, the flashlight" with the ray on a flashlight), "there" also means the box behind a toy in front of it, and
    // the current pointing is described to the model without fixing its returned target.
    Pointed TakePointedCorrection(string text)
    {
        var pointed = new Pointed();
        float since = PointedSince;
        speechStartedAt = float.NegativeInfinity;
        wordsPending = false;
        if (!speechWithGestures || gestures == null)
            return pointed;
        bool toyShown = pointedToy != null && pointedToyAt >= since && !IsHeld(pointedToy);
        bool boxShown = pointedBox != null && pointedBoxAt >= since;
        bool aboutPlace = PlaceDeixis.IsMatch(text) || MentionsBox.IsMatch(text), aboutToy = ToyDeixis.IsMatch(text);
        if (rayOnly)
        {
            // In region mode the broad floor circle is evidence, not a hidden exact selection of the foreground toy.
            if (UsePointingSelectionRegion)
                return pointed;
            // "Put it there" with the ray on a toy standing in front of a box.
            if (!boxShown && toyShown && !aboutToy && PlaceDeixis.IsMatch(text) &&
                TryBoxAlong(pointedToyRay, taskSource, out Transform behind, out Vector3 floor))
            {
                pointed.box = behind;
                pointed.boxPoint = floor;
                return pointed;
            }
        }
        if (aboutPlace || aboutToy)
        {
            boxShown &= aboutPlace;
            toyShown &= aboutToy;
        }
        else if (DescribesTarget(AfterStop(text)))
        {
            toyShown = toyShown && rayOnly && NamesToy(text, pointedToy);
            boxShown = false;
        }
        else if (toyShown && boxShown)
        {
            if (pointedToyAt >= pointedBoxAt)
                boxShown = false;
            else
                toyShown = false;
        }
        if (toyShown)
        {
            pointed.toy = pointedToy;
            pointed.toyOffset = pointedToyOffset;
        }
        if (boxShown)
        {
            pointed.box = pointedBox;
            pointed.boxPoint = pointedBoxPoint;
            pointed.boxOffset = pointedBoxOffset;
        }
        return pointed;
    }

    // Recognise destination wording only. The model must locate the requested numbered box in the image.
    static bool HasNumberedBoxDescription(string text) => BoxNumberInText.IsMatch(text ?? string.Empty) ||
        BareBoxNumber.IsMatch((text ?? string.Empty).Trim());

    // A numbered destination is also a visual description; it no longer resolves to a box without an image request.
    static bool DescribesTarget(string text)
    {
        if (HasNumberedBoxDescription(text))
            return true;
        string rest = BoxNumberInText.Replace(text ?? string.Empty, " ");
        rest = CorrectionFiller.Replace(rest, " ");
        return Regex.IsMatch(rest, @"\p{L}{3,}");
    }

    // A numbered box can locate the source ("the bear next to box four"), without changing the requested destination.
    static bool BoxNumberIsSourceLocation(string words)
    {
        string text = words ?? string.Empty;
        if (Regex.IsMatch(text, @"\b(?:into|inside)\s+(?:the\s+)?box\b", RegexOptions.IgnoreCase))
            return false;
        return Regex.IsMatch(text,
            @"\b(?:next\s+to|close\s+to|adjacent\s+to|near|beside|behind|in\s+front\s+of|to\s+the\s+(?:left|right)\s+of|left\s+of|right\s+of|under|above)\s+(?:the\s+)?box\b",
            RegexOptions.IgnoreCase);
    }

    static bool TryExplicitCorrectionDestination(string words, out string destinationWords)
    {
        string text = Regex.Replace(words ?? string.Empty, @"\s+", " ");
        MatchCollection matches = Regex.Matches(text, @"\b(?:into|inside|to|in)\s+(?:the\s+)?box\b", RegexOptions.IgnoreCase);
        for (int i = matches.Count - 1; i >= 0; i--)
        {
            Match match = matches[i];
            string prefix = text.Substring(0, match.Index).TrimEnd();
            if (Regex.IsMatch(prefix, @"\b(?:next|adjacent|close)$", RegexOptions.IgnoreCase))
                continue;
            destinationWords = text.Substring(match.Index);
            return true;
        }
        destinationWords = string.Empty;
        return false;
    }

    bool NamesAnyToyKind(string words)
    {
        foreach (Shape shape in SceneToys())
            if (shape.root != null && NamesToy(words, shape.root))
                return true;
        return false;
    }

    // The task's conversation as it was, what the drone is doing (or did), and the correction: the model reads them as
    // one task, the latest words overriding. Returns the command for the model.
    string BeginCorrectionConversation(string reply)
    {
        if (correctionBaseHistory == null)
        {
            correctionBaseHistory = taskHistory ?? string.Empty;
            correctionBaseConversation.Clear();
            correctionBaseConversation.AddRange(taskConversation);
        }
        conversation.Clear();
        conversation.AddRange(correctionBaseConversation);
        PendingOriginalCommand = taskCommand.Length > 0 ? taskCommand : "Put the " + ToyWords + " into " + PlaceWords;
        clarificationHistory = correctionBaseHistory;
        for (int i = 0; i < correctionInstructions.Count - 1; i++)
        {
            conversation.Add(new VisionMessage { role = "user", content = correctionInstructions[i] });
            clarificationHistory += "\nUser correction: " + correctionInstructions[i];
        }
        ClarificationQuestion = AwaitingReview ? "I put the " + ToyWords + " into " + ReviewPlaceWords + "."
            : "I am taking the " + ToyWords + " to " + PlaceWords + ".";
        conversation.Add(new VisionMessage { role = "assistant", content = ClarificationQuestion });
        return AppendClarification(reply);
    }

    string ToyWords => objectLabel != NotSelected && objectLabel.Length > 0 ? objectLabel
        : taskSource != null ? FriendlyName(taskSource) : "object";
    string PlaceWords => ResolvedPlaceWords(taskDestination);

    bool hasCompletedPlaceFeedback;
    string completedPlaceWords = string.Empty, completedPlaceDescription = string.Empty;

    // A numbered scene box is authoritative for task feedback. Keep LastModelDestination* untouched for analysis.
    string ResolvedPlaceWords(Transform destination) => destination != null && IsBox(destination) ? FriendlyName(destination)
        : destinationLabel != NotSelected && !string.IsNullOrEmpty(destinationLabel) ? destinationLabel
        : destination != null ? FriendlyName(destination) : "the destination";

    string ResolvedPlaceDescription(Transform destination) => TargetDescription(ResolvedPlaceWords(destination),
        destination != null ? destination.name : destinationHitName);

    string ReviewPlaceWords => hasCompletedPlaceFeedback ? completedPlaceWords : ResolvedPlaceWords(taskDestination);

    void ClearCompletedPlaceFeedback()
    {
        hasCompletedPlaceFeedback = false;
        completedPlaceWords = completedPlaceDescription = string.Empty;
    }

    void OnTaskFeedbackMilestone(RobotTaskRunner.TaskMilestone milestone)
    {
        if (!trackingAvatarTask || milestone.kind != RobotTaskRunner.MilestoneKind.Completed || IsReturningToy) return;
        // The runner clears its targets before reporting "Task completed". Freeze the real completed destination
        // here, rather than a pending correction/follow-up or a label left by an earlier model response.
        completedPlaceWords = milestone.destination != null ? FriendlyName(milestone.destination) : "the destination";
        completedPlaceDescription = TargetDescription(completedPlaceWords, milestone.destination != null ? milestone.destination.name : null);
        hasCompletedPlaceFeedback = true;
    }

    // The model finds the toy (findBox: the box) the correction means, the other one kept as it is (keepToy or keepBox
    // with keepPoint). One short question about the picture, which has to choose: a small model locates one target far
    // better and faster than it works out the whole task again (it kept asking "which airplane?" instead), and While
    // Working the drone cannot ask. The same question in every condition, so they differ only in when and how.
    void AskModelForCorrection(string words, bool findBox, Transform keepToy, Transform keepBox, Vector3 keepPoint,
        bool notThisToy, bool findToyAfterBox = false)
    {
        correctionFindBox = findBox;
        correctionStep = true;
        StartVisionStep(words, FindCorrectedTarget(words, findBox, keepToy, keepBox, keepPoint, notThisToy, findToyAfterBox),
            "Correction: checking the scene...");
        if (CorrectionAnswers)
            SayCorrectionFeedback("Let me see...");
    }

    IEnumerator FindCorrectedTarget(string words, bool findBox, Transform keepToy, Transform keepBox, Vector3 keepPoint,
        bool notThisToy, bool findToyAfterBox)
    {
        ViewCapture capture = null;
        yield return FinishInitialCapture(ready => capture = ready, words);
        if (capture != null)
            yield return FindCorrectedTargetInCapture(capture, words, findBox, keepToy, keepBox, keepPoint, notThisToy, findToyAfterBox);
    }

    // Use the utterance image for the toy even if the box needs a separate view.
    IEnumerator FindCorrectedTargetInCapture(ViewCapture capture, string words, bool findBox, Transform keepToy,
        Transform keepBox, Vector3 keepPoint, bool notThisToy, bool findToyAfterBox = false, ViewCapture sourceCapture = null)
    {
        UseCaptureForModel(capture, recordSourceRegion: sourceCapture == null);
        float modelStartedAt = Time.realtimeSinceStartup;
        lastModelName = ModelDisplayName;
        float x = 0f, y = 0f;
        float modelX = 0f, modelY = 0f;
        Transform target = null;
        Vector3 point = Vector3.zero;
        string resolvedLabel = string.Empty, failureReason = "No matching visible target was identified.";
        bool found = false;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            JObject answer = null;
            string question = CorrectionQuestion(words, findBox, notThisToy);
            if (!findBox)
            {
                question += attempt == 0
                    ? " First look for a toy that fits the requested category and the stated descriptors. Return found=false if no exact match can be located."
                    : " The previous primary pixel-to-scene raycast failed: " + failureReason +
                      " A floor or background hit is not a pickup. Give a new primary point on a clearly visible toy " +
                      "interior surface, avoiding the failed pixel or rejected object. " + ApproximateSourcePolicy;
                question += " Describe the toy you actually select in both kind and label.";
            }
            else if (attempt > 0)
                question += " The previous pixel-to-scene check failed: " + failureReason +
                    " Re-locate the SAME requested target on its visibly exposed surface. Do not switch to a foreground distractor.";
            LogInteraction("correction_localization_attempt", "attempt=" + (attempt + 1) + "; words=" + words +
                (findBox ? string.Empty : "; source_search=" + (attempt == 0 ? "exact" : "approximate-allowed")));
            yield return AskAboutImage(question, capture.base64, findBox ? PointSchema() : CorrectionToySchema(), reply => answer = reply);
            found = false;
            try
            {
                bool hasPoint = answer != null && TryReadPoint(answer, out x, out y);
                modelX = x; modelY = y;
                found = hasPoint && answer.Value<bool?>("found") == true;
                RecordCorrectionModelDecision(answer, attempt + 1, findBox, found, x, y);
                if (hasPoint)
                {
                    if (findBox)
                    {
                        if (debugOverlay != null && debugOverlay.IsShowingCapture(capture.imageId))
                            debugOverlay.ShowCorrectionPoint(false, new Vector2(x, y));
                        RaycastFromVLM(x, y, "DESTINATION", capture.view, keepToy, out _, capture.imageId);
                        Ray ray = capture.view.ViewportPointToRay(x / CoordinateScale, 1f - y / CoordinateScale);
                        if (found && !TryBoxAlong(ray, keepToy, out target, out point))
                            failureReason = "The supplied point did not reach a numbered box.";
                        else if (!found)
                            failureReason = "The model did not identify a destination at the supplied point.";
                    }
                    else
                    {
                        resolvedLabel = TraceText(answer, "label").Trim();
                        LogInteraction("correction_primary_point", "pixel=" + new Vector2(x, y).ToString("F1") + "; label=" + resolvedLabel);
                        if (TryResolveCorrectionToy(answer, capture.view, notThisToy, out target, out Vector2 confirmedPixel,
                            out failureReason, capture.imageId))
                        {
                            x = confirmedPixel.x;
                            y = confirmedPixel.y;
                        }
                    }
                }
            }
            catch (System.Exception exception)
            {
                failureReason = "Unreadable correction target: " + exception.Message;
                Debug.LogWarning("[SceneVision] " + failureReason);
            }
            if (target != null || answer == null)
                break;
            if (attempt == 0 && debugOverlay != null && debugOverlay.IsShowingCapture(capture.imageId))
                debugOverlay.ShowMessage("Re-locating a new primary point: " + failureReason);
        }
        lastModelLatencyMs = (Time.realtimeSinceStartup - modelStartedAt) * 1000f;
        if (findBox)
        {
            lastModelDestinationX = x;
            lastModelDestinationY = y;
        }
        else
        {
            lastModelObjectX = modelX;
            lastModelObjectY = modelY;
            lastModelObjectLabel = resolvedLabel;
        }
        if (!findBox && target != null && notThisToy && target == taskSource)
        {
            failureReason = "The point selected an object the user had explicitly rejected.";
            target = null;
        }
        RecordCorrectionResolution(findBox, target, found, x, y, findBox || !found ? (Vector2?)null : new Vector2(modelX, modelY));
        if (target == null)
        {
            if (findBox && capture.takenOnTalkRelease)
            {
                LogInteraction("correction_destination_fallback", failureReason);
                ViewCapture current = stepView = TakeCapture(out string captureFailure);
                if (current == null)
                {
                    LogCommandCannotExecute(words, captureFailure);
                    yield break;
                }
                LogInteraction("view", "current image captured for destination correction");
                bool ready = false;
                yield return FinishCapture(current, ok => ready = ok, reportFailure: false, showPreview: !findToyAfterBox);
                stepView = null;
                if (ready)
                    yield return FindCorrectedTargetInCapture(current, words, true, keepToy, keepBox, keepPoint,
                        notThisToy, findToyAfterBox, capture);
                else
                    LogCommandCannotExecute(words, "Destination capture failed: " + current.error);
                yield break;
            }
            LogInteraction("correction_precision_failed", failureReason);
            LogCommandCannotExecute(words, failureReason);
            yield break;
        }
        LogInteraction("correction_target_resolved", (findBox ? "box=" : "toy=") + target.name + "; label=" + resolvedLabel);
        if (!findBox && resolvedLabel.Length > 0)
            objectLabel = resolvedLabel;
        if (findBox && findToyAfterBox)
        {
            // Do not apply the newly located destination until the source has also passed visual validation.
            correctionFindBox = false;
            yield return FindCorrectedTargetInCapture(sourceCapture ?? capture, words, false, null, target, point, notThisToy);
            yield break;
        }
        commandExecutionStarted = true;
        if (findBox)
            ApplyCorrection(keepToy, target, point, "model");
        else
            ApplyCorrection(target, keepBox, keepPoint, "model");
    }

    string CorrectionQuestion(string words, bool findBox, bool notThisToy)
    {
        bool done = AwaitingReview || finishPending || (robotMove != null && robotMove.HasLetGo);
        string doing = (done ? "The drone has just put the " + ToyWords + " into " : "The drone is taking the " + ToyWords + " to ") +
            (done ? ReviewPlaceWords : PlaceWords) + (taskCommand.Length > 0 ? " (the user's command was: \"" + taskCommand + "\")" : string.Empty) + ". ";
        string find = findBox
            ? "Find the box the user now wants the toy put into. Each box has a white sign above it that shows its number; " +
              "give the centre of that sign. "
            : "Find the object the user now wants moved" + (notThisToy ? ", which is a different physical toy from the drone's current selection, " +
                "but can have the same category or color" : string.Empty) +
              "; put ONLY the target's main object category in kind, e.g. 'bear' or 'robot'. Do not include spatial reference objects " +
              "in kind. Put its full color and spatial description in label. Return the primary point on a clearly VISIBLE " +
              "interior surface of that object, not its geometric centre if another toy covers it. " +
              "Return only ONE point. Avoid silhouettes, gaps and foreground objects. ";
        return "A user gives commands to a flying drone that moves toys into numbered boxes. " +
            (droneNote.Length > 0 ? droneNote + " " : string.Empty) + doing +
            "Earlier task dialogue: " + (correctionBaseHistory ?? taskHistory) + ". Correction utterances in order: " +
            string.Join(" | ", correctionInstructions) + ". Treat these as one continuing request. Preserve unchanged object " +
            "category, color, relative position and destination; the newest explicit correction replaces superseded details. " +
            "Earlier rejections are not a permanent blacklist; the user's later explicit choice can select the same object again. " +
            "For example, after 'the brown bear', a later 'the one in the middle' still means the brown bear in the middle, " +
            "not a nearby robot. Do not treat an incorrect object the drone selected as the user's intended object. " +
            "Now the user corrects it, saying: \"" + words + "\". " + find + SpatialRelationPolicy +
            "If a green circle is visible, start the search there, and use a clearer match elsewhere when it fits the request better. " +
            "Resolve the target using the accumulated spoken constraints and pointing. " +
            "Return JSON with found=true and the primary point as " + PointWording + ". If several toys could fit, choose the most " +
            "likely physical toy using the words and image, even when uncertain. Return found=false only when no plausible target " +
            "is visible. " +
            "Ignore text overlays as physical targets. Use the flying drone as a spatial reference only; toy robots remain " +
            "valid targets when the user asks for a robot." + (pointingNote.Length > 0 ? " " + pointingNote : string.Empty);
    }

    JObject CorrectionToySchema()
    {
        JObject schema = PointSchema();
        var properties = (JObject)schema["properties"];
        properties["label"] = new JObject { ["type"] = "string", ["maxLength"] = 96 };
        properties["kind"] = new JObject { ["type"] = "string", ["maxLength"] = 32 };
        ((JArray)schema["required"]).Add("label");
        ((JArray)schema["required"]).Add("kind");
        return schema;
    }

    bool TryResolveCorrectionToy(JObject answer, CapturedView view, bool notThisToy, out Transform target,
        out Vector2 confirmedPixel, out string reason, int captureId = 0)
    {
        target = null;
        confirmedPixel = Vector2.zero;
        reason = "The model did not provide a valid primary image point.";
        if (answer == null || !TryReadPoint(answer, out float x, out float y))
            return false;
        confirmedPixel = new Vector2(x, y);
        if (debugOverlay != null && (captureId == 0 || debugOverlay.IsShowingCapture(captureId)))
            debugOverlay.ShowCorrectionPoint(true, confirmedPixel);
        bool hit = RaycastFromVLM(x, y, "OBJECT", view, null, out RaycastHit primaryHit, captureId);
        if (answer.Value<bool?>("found") == true && (!hit || IsSceneFloor(primaryHit.collider)) &&
            TrySourcePixelRetry(view, confirmedPixel, notThisToy, captureId, out Vector2 retried, out RaycastHit retryHit))
        {
            confirmedPixel = retried; primaryHit = retryHit; hit = true;
        }
        Rigidbody body = hit ? WholeBody(primaryHit.collider) : null;
        Transform toy = body != null ? body.transform : null;
        string rejectReason = answer.Value<bool?>("found") != true ? "model-not-found"
            : !hit ? "no-hit" : body == null ? "no-rigidbody" : body.isKinematic ? "not-movable"
            : notThisToy && toy == taskSource ? "current-source-rejected" : string.Empty;
        bool accepted = rejectReason.Length == 0;
        string hitName = hit ? WholeObject(primaryHit.collider).name : "-";
        LogInteraction("correction_point_hit", "pixel=" + confirmedPixel.ToString("F1") + "; hit=" + hitName +
            "; label=" + TraceText(answer, "label") + "; accepted=" + accepted +
            "; rejectReason=" + (accepted ? "none" : rejectReason) + "; selection=primary-point" +
            (toy != null && view.HasSelectionRegion ? "; insideRegion=" + view.IsTargetInsideSelectionRegion(toy) : string.Empty));
        if (!accepted)
        {
            reason = "Primary point " + confirmedPixel.ToString("F1") + " reached " + hitName + " (" + rejectReason + ").";
            return false;
        }
        target = toy;
        reason = string.Empty;
        LogInteraction("correction_primary_selected", target.name + "; pixel=" + confirmedPixel.ToString("F1"));
        return true;
    }

    void ClearCorrectionEvidence()
    {
        correctionInstructions.Clear();
        correctionBaseHistory = null;
        correctionBaseConversation.Clear();
        correctionFindBox = null;
    }

    // ---------- Changing the task ----------

    // The task becomes "toy into box", each kept where null. While the drone works it changes on the way; after the task
    // (After Task) the drone does it again. how: pointing, words or model.
    void ApplyCorrection(Transform toy, Transform box, Vector3 point, string how)
    {
        correctionStep = false;
        Transform wantToy = toy != null ? toy : taskSource, wantBox = box != null ? box : taskDestination;
        Vector3 wantPoint = box != null ? point : taskPlacePoint;
        if (wantToy == null || wantBox == null)
        {
            ForgetConversation();
            CorrectionFailed("There is no task to correct.");
            return;
        }
        bool toyChanged = wantToy != taskSource, boxChanged = wantBox != taskDestination;
        string change = (toyChanged ? "toy " + NameOf(taskSource) + " -> " + wantToy.name : string.Empty) +
            (toyChanged && boxChanged ? ", " : string.Empty) +
            (boxChanged ? "box " + NameOf(taskDestination) + " -> " + wantBox.name : string.Empty);
        if (!toyChanged && !boxChanged)
        {
            // The toy or box it has (or had) already: nothing to change, but no yes either.
            ForgetConversation();
            LogInteraction("no_change", "the same " + (box != null ? "box " + wantBox.name : "toy " + wantToy.name) + " (" + how + ")");
            if (AwaitingReview)
                Say("That is where I put it. Is it right?", null, "Say yes if it is right; hold the trigger to correct me");
            else if (listeningStop)
                ResumeAfterListening("OK, carrying on.");
            CompletePendingFinish("the same target");
            return;
        }
        string said = "OK, " + (toyChanged && boxChanged ? "the " + FriendlyName(wantToy) + " into " + FriendlyName(wantBox)
            : toyChanged ? "the " + FriendlyName(wantToy) : FriendlyName(wantBox)) + "!";
        if (AwaitingReview)
        {
            Redo(wantToy, wantBox, wantPoint, change, how, said, "after the task");
            return;
        }
        // Said while the drone worked, understood only once the task was done: it is done again as corrected.
        if (finishPending)
        {
            LogInteraction("correction_too_late", change + " (" + how + "): understood once the task was done; doing it again");
            Redo(wantToy, wantBox, wantPoint, change, how, said, "after the task (said while working)");
            return;
        }
        // Understood once the toy is already down: done again as corrected once the task is finished.
        if (robotMove.HasLetGo)
        {
            ForgetConversation();
            lateFix = new LateFix { toy = wantToy, box = wantBox, point = wantPoint, change = change, how = how, said = said,
                inputId = CurrentInputId };
            LogInteraction("correction_too_late", change + " (" + how + "): the toy was already down; doing it again once done");
            if (CorrectionAnswers)
                Flash("OK, I'll do it again.");
            return;
        }
        string phase = listeningStop ? "stopped" : robotMove.HoldsObject ? "holding the toy" : "before picking the toy up";
        string previousTaskInput = taskInputId;
        Transform previousSource = robotMove.CurrentSource, previousDestination = robotMove.CurrentDestination;
        FreezeTaskInput();
        if (!ChangeRunningTask(wantToy, wantBox, wantPoint))
        {
            if (robotMove.CurrentSource == previousSource && robotMove.CurrentDestination == previousDestination)
                taskInputId = previousTaskInput;
            // The new toy or box cannot be reached from here: the task goes on as it was.
            ForgetConversation();
            CorrectionFailed(change + ": " + robotMove.LastTaskError);
            return;
        }
        Adopt(wantToy, wantBox, wantPoint, how != "model");
        AcceptPredefinedCorrection();
        LogInteraction("corrected", "while working (" + phase + "), " + how + ": " + change);
        if (listeningStop)
            ResumeAfterListening(said);
        else if (CorrectionAnswers)
            FlashCorrectionFeedback(said);
    }

    // Changes the running (or stopped) task on the way; false when it is too late.
    bool ChangeRunningTask(Transform wantToy, Transform wantBox, Vector3 wantPoint)
    {
        if (returnedToy != null)
        {
            // Taking a wrong toy back: the user wants that one after all, or another task to follow.
            if (wantToy != returnedToy)
            {
                SetFollowUp(wantToy, wantBox, wantPoint);
                return true;
            }
            if (!robotMove.TryChangeDestination(wantBox, wantPoint))
                return false;
            returnedToy = null;
            ClearFollowUp();
            return true;
        }
        if (wantToy == taskSource)
            return robotMove.TryChangeDestination(wantBox, wantPoint);
        if (!robotMove.HoldsObject)
        {
            if (!robotMove.TryChangeSource(wantToy))
                return false;
            RecordRest(wantToy);
            return wantBox == taskDestination || robotMove.TryChangeDestination(wantBox, wantPoint);
        }
        // The wrong toy is in the claw: back where it lay, then the right one.
        if (taskSource == null || !rests.TryGetValue(taskSource, out Rest rest) ||
            !robotMove.TryChangeDestination(rest.surface, rest.point))
            return false;
        returnedToy = taskSource;
        SetFollowUp(wantToy, wantBox, wantPoint);
        return true;
    }

    // After the task (After Task, or a correction that came too late for the way): the drone does it again as corrected;
    // a wrong toy it put down goes back first. phase: when, for the log.
    void Redo(Transform toy, Transform box, Vector3 point, string change, string how, string said, string phase)
    {
        Transform wrong = toy != taskSource ? taskSource : null;
        bool checking = Corrections == CorrectionMode.AfterTask;
        EndReview();
        finishPending = false;
        Adopt(toy, box, point, how != "model");
        AcceptPredefinedCorrection();
        LogInteraction("corrected", phase + ", " + how + ": " + change);
        bool started;
        string reason;
        if (wrong != null && rests.TryGetValue(wrong, out Rest rest))
        {
            returnedToy = wrong;
            SetFollowUp(toy, box, point);
            started = StartReturn(wrong, rest, out reason);
        }
        else
            started = TryStartRobotTask(toy, box, point, out reason);
        if (started)
        {
            if (CorrectionAnswers)
                FlashCorrectionFeedback(said);
            return;
        }
        returnedToy = null;
        ClearFollowUp();
        CorrectionFailed(reason);
        // Nothing moved: after the task the result is still to be checked; a late correction leaves the task as it was.
        if (checking)
        {
            AwaitingReview = true;
            AttendToUser();
        }
        else
            CommandFinished?.Invoke(true, "Task completed");
    }

    // The task is done (While Working, Stop To Listen): a correction understood once the toy was down is carried out now,
    // and one still being said or worked out holds the trial's end until it is in. True: the trial goes on.
    bool TakeLateCorrection()
    {
        if (Corrections != CorrectionMode.WhileWorking && Corrections != CorrectionMode.StopToListen)
            return false;
        if (lateFix != null)
        {
            LateFix fix = lateFix;
            lateFix = null;
            string previousInput = receivingInputId;
            receivingInputId = fix.inputId ?? string.Empty;
            try { Redo(fix.toy, fix.box, fix.point, fix.change, fix.how, fix.said, "after the task (said while working)"); }
            finally { receivingInputId = previousInput; }
            return true;
        }
        if (!talking && !UserSpeaking && !(isProcessing && correctionStep))
            return false;
        finishPending = true;
        finishWaitUntil = Time.time + FinishWaitSeconds;
        quietSince = -1f;
        LogInteraction("finish_waits", "the task is done; a correction is still being heard or worked out");
        return true;
    }

    // The trial waited for a correction that changed nothing after all: it ends now.
    void CompletePendingFinish(string why)
    {
        if (!finishPending)
            return;
        finishPending = false;
        LogInteraction("finish_done", why);
        Flash("Done!");
        CommandFinished?.Invoke(true, "Task completed");
    }

    // The trial's task is now this one: what the drone carries where, and the conversation the correction joined.
    void Adopt(Transform toy, Transform box, Vector3 point, bool nameThem)
    {
        if (toy != taskSource)
        {
            if (nameThem)
                objectLabel = FriendlyName(toy);
            objectHitName = toy.name;
        }
        if (box != taskDestination)
        {
            if (nameThem)
                destinationLabel = FriendlyName(box);
            destinationHitName = box.name;
        }
        taskSource = toy;
        taskDestination = box;
        taskPlacePoint = point;
        FreezeTaskInput();
        activeObjectDescription = TargetDescription(objectLabel, objectHitName);
        activeDestinationDescription = ResolvedPlaceDescription(box);
        if (conversation.Count > 0)
        {
            taskCommand = PendingOriginalCommand;
            taskHistory = clarificationHistory;
            taskConversation.Clear();
            taskConversation.AddRange(conversation);
        }
        ForgetConversation();
    }

    // Takes a wrong toy back to where it lay; the corrected task follows once it is down.
    bool StartReturn(Transform toy, Rest rest, out string reason)
    {
        RegisterRobotEvents();
        trackingAvatarTask = true;
        if (!robotMove.TryStartTask(toy, rest.surface, rest.point))
        {
            trackingAvatarTask = false;
            reason = robotMove.LastTaskError;
            return false;
        }
        LogInteraction("returning_toy", toy.name + " back where it lay");
        reason = null;
        return true;
    }

    // The wrong toy is back where it lay ("Task completed" of the return): the corrected task starts at once.
    void StartFollowUp()
    {
        Transform toy = followSource, box = followPlace;
        Vector3 point = followPoint;
        LogInteraction("toy_returned", NameOf(returnedToy) + " is back where it lay");
        returnedToy = null;
        ClearFollowUp();
        // A refused start is reported as the task's failure by the drone itself.
        if (!TryStartRobotTask(toy, box, point, out string reason))
            Debug.LogWarning("[SceneVision] The corrected task could not start: " + reason);
    }

    bool HasFollowUp => followSource != null && followPlace != null;

    void SetFollowUp(Transform toy, Transform box, Vector3 point)
    {
        followSource = toy;
        followPlace = box;
        followPoint = point;
        // No rising and turning to the user between taking the wrong toy back and fetching the right one.
        robotMove.WaitsAfterTask = false;
    }

    void ClearFollowUp()
    {
        followSource = followPlace = null;
        if (robotMove != null)
            robotMove.WaitsAfterTask = true;
    }

    // Where a toy lies now, unless known already for this trial: the middle of its underside, and what it lies on.
    void RecordRest(Transform toy)
    {
        if (toy == null || rests.ContainsKey(toy))
            return;
        bool found = false;
        Bounds bounds = default;
        foreach (Collider part in toy.GetComponentsInChildren<Collider>())
        {
            if (!part.enabled || part.isTrigger)
                continue;
            if (found)
                bounds.Encapsulate(part.bounds);
            else
            {
                bounds = part.bounds;
                found = true;
            }
        }
        if (!found)
            return;
        Transform surface = null;
        float nearest = float.PositiveInfinity;
        foreach (RaycastHit hit in Physics.RaycastAll(bounds.center, Vector3.down, bounds.extents.y + 1f, VisionLayers,
            QueryTriggerInteraction.Ignore))
        {
            if (hit.collider.transform.IsChildOf(toy) || IsRobotPart(hit.collider) || hit.distance >= nearest)
                continue;
            nearest = hit.distance;
            surface = WholeObject(hit.collider);
        }
        if (surface == null || surface == toy || surface.IsChildOf(toy))
            surface = toy.parent;
        if (surface != null)
            rests[toy] = new Rest { surface = surface, point = new Vector3(bounds.center.x, bounds.min.y, bounds.center.z) };
    }

    // ---------- Other answers ----------

    // "Yes", "continue", "it's fine": after the task, the result is right; stopped to listen, the drone carries on.
    void NoChange(string text)
    {
        if (AwaitingReview)
        {
            ConfirmResult("said \"" + text + "\"");
            return;
        }
        LogInteraction("no_change", text);
        if (listeningStop)
            ResumeAfterListening("OK, carrying on.");
        CompletePendingFinish("nothing to change");
    }

    // Words that do not say what to change ("no", "wrong box", "stop"): the drone asks where it answers, and carries on
    // without a word While Working. Stopped to listen, it stays stopped until it hears what to change.
    void CorrectionUnclear(string text)
    {
        LogInteraction("correction_unclear", text);
        CompletePendingFinish("correction unclear");
        if (!CorrectionAnswers)
            return;
        Say("What should I change?", null, AwaitingReview ? "Hold the trigger and tell me, you can point; or say yes if it is right"
            : "Hold the trigger and tell me, you can point; or say continue");
    }

    // "Cancel" while the drone works: the task is dropped (a toy in the claw goes back where it was) and the drone asks
    // for the next command. After the task there is nothing to cancel: it asks what to change (or, waiting for a late
    // correction, the trial ends as it is).
    void CancelCorrectedTask(string text)
    {
        if (finishPending)
        {
            LogInteraction("no_change", text);
            CompletePendingFinish("cancel after the task");
            return;
        }
        if (AwaitingReview)
        {
            CorrectionUnclear(text);
            return;
        }
        bool answers = CorrectionAnswers;
        LogInteraction("cancelled", text);
        ResetCorrections();
        trackingAvatarTask = false;
        robotMove.CancelTask("Cancelled by the user.");
        EndClarification();
        if (answers)
            Flash("OK, cancelled.");
        nextAskAt = Time.time + AskAfterFailure;
    }

    // Failed visual localization leaves an otherwise valid running task unchanged.
    // Explicit stop/cancel and physical movement failures do not use this continuation path.
    void CorrectionFailed(string reason, bool continueTask = false)
    {
        correctionStep = false;
        LogInteraction("correction_failed", reason);
        if (continueTask && trackingAvatarTask && robotMove != null && robotMove.IsBusy &&
            taskSource != null && taskDestination != null)
        {
            if (listeningStop)
            {
                ResumeAfterListening("I'll continue with the current toy.");
                // TryResumeTask may report a physical failure and cancel the task through its events.
                // Preserve that failure instead of replacing it with a recognition/continuation status.
                if (!trackingAvatarTask || !robotMove.IsBusy)
                    return;
            }
            if (trackingAvatarTask && robotMove.IsBusy && !robotMove.IsAwaitingCorrection)
            {
                LogInteraction("correction_kept_task", "No replacement resolved; continuing " + taskSource.name +
                    " -> " + taskDestination.name + "; reason=" + reason);
                PublishTaskStatus("Continuing with the current toy.");
                return;
            }
        }
        CompletePendingFinish("correction not made");
        PublishTaskStatus("Correction could not be applied: " + reason);
        if (!CorrectionAnswers)
            return;
        if (listeningStop)
            resumeAt = -1f;
        Say("Sorry, I didn't get that.", ShortText(reason, 100), AwaitingReview
            ? "Hold the trigger and tell me again, or say yes if it is right" : "Hold the trigger and tell me again, or say continue");
    }

    // A correction still being processed is dropped; newer words start their own fresh-image request.
    void CancelCorrectionStep(string words)
    {
        ReleaseRequest(activeRequest, true);
        StopAllCoroutines();
        visionStepInputId = string.Empty;
        DropCaptures();
        isProcessing = false;
        correctionStep = false;
        ForgetConversation();
    }

    // ---------- Stopping, listening, checking ----------

    // Stop To Listen: the drone stops facing the user and carries on, with the corrected target if there is one.
    void ResumeAfterListening(string message)
    {
        listeningStop = false;
        resumeAt = -1f;
        StopAttending();
        if (robotMove == null || !robotMove.IsAwaitingCorrection || !robotMove.TryResumeTask())
            return;
        FlashCorrectionFeedback(message, 2f);
        LogInteraction("resumed", message);
    }

    // After Task: the drone has finished; it turns to the user and asks whether that is right.
    void BeginReview()
    {
        AwaitingReview = true;
        AttendToUser();
        Say("Done! Is it right?", "I put the " + ToyWords + " into " + ReviewPlaceWords + ".",
            "Say yes if it is right; hold the trigger to correct me");
        LogInteraction("review", activeObjectDescription + " -> " + activeDestinationDescription);
    }

    void EndReview()
    {
        AwaitingReview = false;
        ClearCompletedPlaceFeedback();
        StopAttending();
    }

    // Everything of a correction in progress forgotten (a new trial, back to the menu).
    void ResetCorrections()
    {
        ClearCompletedPlaceFeedback();
        correctionBaseHistory = null;
        correctionBaseConversation.Clear();
        AwaitingReview = false;
        listeningStop = correctionStep = finishPending = false;
        resumeAt = -1f;
        returnedToy = null;
        lateFix = null;
        ClearFollowUp();
    }

    static string NameOf(Transform target) => target != null ? target.name : "-";
}
