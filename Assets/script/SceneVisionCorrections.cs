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
    private readonly HashSet<Transform> correctionRejectedSources = new HashSet<Transform>();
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
        public string change, how, said;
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
        @"here|there|put|place|move|take|bring|drop|go|goes|should|be|in|into|to|inside|onto|at|the|a|an|box|boxes|number|" +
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
        ResetCorrections();
        ClearCorrectionEvidence();
        rests.Clear();
        plannedToy = wrongToy;
        plannedBox = wrongBox;
        lastModelName = lastModelObjectLabel = lastModelDestinationLabel = string.Empty;
        lastModelLatencyMs = -1f;
        lastModelObjectX = lastModelObjectY = lastModelDestinationX = lastModelDestinationY = float.NaN;
        RecordSelectionRegion(false, Vector3.zero, 0f, 0f);
    }

    // The trigger pressed to talk: pictures of the pointing start afresh for these words (SceneVisionCapture). Stop To
    // Listen: pressed while the drone works, it stops at once and turns to the user.
    public void NoteTalkPressed()
    {
        talking = true;
        wordsPending = false;
        DropPointingPictures();
        if (Corrections != CorrectionMode.StopToListen || robotMove == null || !trackingAvatarTask || !robotMove.IsBusy)
            return;
        if (robotMove.IsAwaitingCorrection)
        {
            // Stopped already: it listens again (a question of its own stays up).
            resumeAt = -1f;
            if (listeningStop && !IsAwaitingClarification)
                Say("Yes? I'm listening.", null, ListenHint);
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

    // The trigger let go (the pictures taken meanwhile wait for the words). Stop To Listen: without speech in the press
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
        Say("OK...");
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
    bool CorrectionAnswers => Corrections == CorrectionMode.StopToListen || AwaitingReview;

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
            // Typed, or begun before the task started: it does not listen while it works.
            LogInteraction("not_listening", text);
            return true;
        }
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
            if (Regex.IsMatch(words, @"\b(?:actually|on second thoughts?|change my mind|go back|original one|previous one|after all)\b|还是原来|改回|之前那个", RegexOptions.IgnoreCase))
            {
                correctionRejectedSources.Clear();
                LogInteraction("correction_reconsidered", words);
            }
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
        // A box named by its number counts over one the finger happened to rest on.
        Transform toy = pointed.toy, box = pointed.box;
        Vector3 point = pointed.boxPoint;
        bool hasExplicitDestination = TryExplicitCorrectionDestination(words, out string destinationWords);
        bool sourceLocation = BoxNumberIsSourceLocation(words) && !hasExplicitDestination;
        if (!sourceLocation && TryNumberedBoxIn(hasExplicitDestination ? destinationWords : words, taskSource, out Transform numbered, out Vector3 floor))
        {
            box = numbered;
            point = floor;
            pointed.box = null;
        }
        NotePointed(pointed);
        bool namesToy = NamesAnyToyKind(words);
        bool anotherToy = AnotherToy.IsMatch(words) || (namesToy &&
            Regex.IsMatch(words, @"\b(?:another|other|different)\b", RegexOptions.IgnoreCase));
        bool notThisToy = StartsWithNo.IsMatch(plain) || anotherToy;
        bool aboutBox = CorrectionWantsBox(words, sourceLocation, box != null, namesToy, anotherToy,
            correctionFindBox, stepView != null && stepView.pointedIsBox);
        correctionFindBox = aboutBox;
        LogInteraction("correction_intent", "target=" + (aboutBox ? "box" : "toy") +
            "; differentToy=" + anotherToy + "; words=" + words);
        bool describes = DescribesTarget(words);
        // The picture for these words shows the finger's ray: what it points at can tell the model what "this" means.
        bool rayInView = stepView != null && stepView.pointing;
        BeginCorrectionConversation(words + PointingNote(pointed));
        if (describes && toy == null && !(aboutBox && box == null))
            // A toy described in words: the model finds it; the box stays, or is the one given.
            AskModelForCorrection(words, false, null, box != null ? box : taskDestination, box != null ? point : taskPlacePoint,
                notThisToy);
        else if (describes && box == null && aboutBox)
            // A box described in words ("the one on the left"): the model finds it; the toy stays, or is the one shown.
            AskModelForCorrection(words, true, toy != null ? toy : taskSource, null, Vector3.zero, false);
        else if (toy != null || box != null)
            ApplyCorrection(toy, box, point, shown ? "pointing" : "words");
        else if (rayInView)
        {
            // "No, this one" with the finger on the ray only in the picture: the model reads what it points at, a box
            // where the words are about a place or the ray met one, else a toy.
            bool boxMeant = aboutBox;
            if (boxMeant)
                AskModelForCorrection(words, true, taskSource, null, Vector3.zero, false);
            else
                AskModelForCorrection(words, false, null, taskDestination, taskPlacePoint, notThisToy);
        }
        else
        {
            ForgetConversation();
            CorrectionUnclear(text);
        }
    }

    // Explicit toy language overrides an earlier box correction or an incidental pointing hit.
    // "There's another one" describes an object; "put it there" still describes a destination.
    static bool CorrectionWantsBox(string words, bool sourceLocation, bool hasBox, bool namesToy,
        bool anotherToy, bool? previousBox, bool pointedAtBox)
    {
        if (sourceLocation)
            return false;
        if (hasBox || MentionsBox.IsMatch(words))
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
    // what the ray rested on is kept to weigh against the model's answer (PreferRay).
    Pointed TakePointedCorrection(string text)
    {
        var pointed = new Pointed();
        float since = PointedSince;
        speechStartedAt = float.NegativeInfinity;
        wordsPending = false;
        rayToy = rayBox = null;
        if (!speechWithGestures || gestures == null)
            return pointed;
        bool toyShown = pointedToy != null && pointedToyAt >= since && !IsHeld(pointedToy);
        bool boxShown = pointedBox != null && pointedBoxAt >= since;
        bool aboutPlace = PlaceDeixis.IsMatch(text) || MentionsBox.IsMatch(text), aboutToy = ToyDeixis.IsMatch(text);
        if (rayOnly)
        {
            rayToy = toyShown ? pointedToy : null;
            rayBox = boxShown ? pointedBox : null;
            rayBoxPoint = pointedBoxPoint;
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

    // "box 5", "number five", "the fifth box", "no, five": that numbered box and the middle of its inside floor.
    bool TryNumberedBoxIn(string text, Transform ignore, out Transform box, out Vector3 point)
    {
        box = null;
        point = Vector3.zero;
        Match match = BoxNumberInText.Match(text ?? string.Empty);
        if (!match.Success)
            match = BareBoxNumber.Match((text ?? string.Empty).Trim());
        if (!match.Success)
            return false;
        box = NumberedBox("box " + match.Groups["n"].Value);
        if (box == null || !TryBoxFloor(box, ignore, out RaycastHit floor))
        {
            box = null;
            return false;
        }
        point = floor.point;
        return true;
    }

    // Whether a correction describes a toy or box in words, once rejections, pointing words and box numbers are taken
    // out: "the pink one" -> "pink" does; "no, put it in box 5" does not.
    static bool DescribesTarget(string text)
    {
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
        ClarificationQuestion = AwaitingReview ? "I put the " + ToyWords + " into " + PlaceWords + "."
            : "I am taking the " + ToyWords + " to " + PlaceWords + ".";
        conversation.Add(new VisionMessage { role = "assistant", content = ClarificationQuestion });
        return AppendClarification(reply);
    }

    string ToyWords => objectLabel != NotSelected && objectLabel.Length > 0 ? objectLabel
        : taskSource != null ? FriendlyName(taskSource) : "object";
    string PlaceWords => destinationLabel != NotSelected && destinationLabel.Length > 0 ? destinationLabel
        : taskDestination != null ? FriendlyName(taskDestination) : "the destination";

    // The model finds the toy (findBox: the box) the correction means, the other one kept as it is (keepToy or keepBox
    // with keepPoint). One short question about the picture, which has to choose: a small model locates one target far
    // better and faster than it works out the whole task again (it kept asking "which airplane?" instead), and While
    // Working the drone cannot ask. The same question in every condition, so they differ only in when and how.
    void AskModelForCorrection(string words, bool findBox, Transform keepToy, Transform keepBox, Vector3 keepPoint, bool notThisToy)
    {
        correctionFindBox = findBox;
        if (!findBox && notThisToy && taskSource != null && correctionRejectedSources.Add(taskSource))
            LogInteraction("correction_source_rejected", taskSource.name);
        correctionStep = true;
        StartVisionStep(words, FindCorrectedTarget(words, findBox, keepToy, keepBox, keepPoint, notThisToy),
            "Correction: checking the scene...");
        if (CorrectionAnswers)
            Say("Let me see...");
    }

    IEnumerator FindCorrectedTarget(string words, bool findBox, Transform keepToy, Transform keepBox, Vector3 keepPoint,
        bool notThisToy)
    {
        // The picture held for these words (with the hand and ray, while the finger pointed), else the view now.
        ViewCapture capture = stepView;
        if (capture == null)
        {
            capture = stepView = TakeCapture(out string failure);
            if (capture == null)
            {
                LogCommandCannotExecute(words, failure);
                yield break;
            }
        }
        bool ready = false;
        yield return FinishCapture(capture, ok => ready = ok);
        stepView = null;
        if (!ready)
            yield break;
        droneNote = capture.droneNote;
        pointingNote = capture.pointingNote;
        if (capture.pointing)
            LogInteraction("pointing_in_view", (capture.pointedTarget != null ? capture.pointedTarget.name : "nothing") +
                (capture.pointedIsBox ? " (box)" : string.Empty));
        float modelStartedAt = Time.realtimeSinceStartup;
        lastModelName = ModelDisplayName;
        float x = 0f, y = 0f;
        Transform target = null;
        Vector3 point = Vector3.zero;
        string resolvedLabel = string.Empty, resolvedKind = string.Empty, failureReason = "No matching visible target was identified.";
        bool usedEstimate = false;
        bool found = false;
        var estimatePixels = new List<Vector2>();
        for (int attempt = 0; attempt < 2; attempt++)
        {
            JObject answer = null;
            string question = CorrectionQuestion(words, findBox, notThisToy);
            if (!findBox)
                question += RejectedToyReferences(capture.view, notThisToy);
            if (attempt > 0)
                question += " The previous pixel-to-scene check failed: " + failureReason +
                    " Re-locate the SAME requested target on its visibly exposed surface. Do not switch to a foreground distractor.";
            LogInteraction("correction_localization_attempt", "attempt=" + (attempt + 1) + "; words=" + words);
            yield return AskAboutImage(question, capture.base64, findBox ? PointSchema() : CorrectionToySchema(), reply => answer = reply);
            found = false;
            try
            {
                found = answer != null && answer.Value<bool?>("found") == true && TryReadPoint(answer, out x, out y);
                if (found)
                {
                    if (findBox)
                    {
                        Ray ray = capture.view.ViewportPointToRay(x / CoordinateScale, 1f - y / CoordinateScale);
                        if (!TryBoxAlong(ray, keepToy, out target, out point))
                            failureReason = "The supplied point did not reach a numbered box.";
                    }
                    else
                    {
                        resolvedLabel = (answer.Value<string>("label") ?? string.Empty).Trim();
                        resolvedKind = (answer.Value<string>("kind") ?? string.Empty).Trim();
                        estimatePixels.AddRange(CorrectionPixels(answer));
                        LogInteraction("correction_primary_point", "pixel=" + new Vector2(x, y).ToString("F1") + "; label=" + resolvedLabel);
                        if (TryResolveCorrectionToy(answer, capture.view, notThisToy, out target, out Vector2 confirmedPixel, out failureReason))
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
            if (target != null || !found)
                break;
        }
        lastModelLatencyMs = (Time.realtimeSinceStartup - modelStartedAt) * 1000f;
        if (findBox)
        {
            lastModelDestinationX = x;
            lastModelDestinationY = y;
        }
        else
        {
            lastModelObjectX = x;
            lastModelObjectY = y;
            lastModelObjectLabel = resolvedLabel;
        }
        PreferRay(findBox, notThisToy, found, x, y, capture.view, ref target, ref point);
        if (!findBox && target != null && notThisToy && target == taskSource)
        {
            failureReason = "The point selected an object the user had explicitly rejected.";
            target = null;
        }
        if (!findBox && ExecuteBestRegionCandidateOnMiss)
        {
            // User wording takes priority over a possibly incorrect model label.
            string description = CorrectionTargetDescription(resolvedKind);
            if (TryCorrectionExecutionFallback(capture.view, description, notThisToy ? taskSource : null,
                estimatePixels, out Transform estimated, out string estimateReason) &&
                (target == null || CorrectionConstraintScore(capture.view, estimated, description, false) <
                    CorrectionConstraintScore(capture.view, target, description, false)))
            {
                if (target != null)
                    LogInteraction("correction_description_reranked", "localized=" + target.name + "; better match=" + estimated.name);
                target = estimated;
                usedEstimate = true;
                resolvedLabel = FriendlyName(target);
                lastModelObjectLabel = resolvedLabel;
                lastModelObjectX = lastModelObjectY = float.NaN;
                LogInteraction("correction_estimate_execution", estimateReason + "; localizationMiss=" + failureReason);
            }
        }
        if (target == null)
        {
            LogInteraction("correction_precision_failed", failureReason);
            LogCommandCannotExecute(words, failureReason);
            yield break;
        }
        if (!usedEstimate)
            LogInteraction("correction_target_resolved", (findBox ? "box=" : "toy=") + target.name + "; label=" + resolvedLabel);
        if (!findBox && resolvedLabel.Length > 0)
            objectLabel = resolvedLabel;
        if (!findBox && !usedEstimate && debugOverlay != null)
        {
            Ray confirmedRay = capture.view.ViewportPointToRay(x / CoordinateScale, 1f - y / CoordinateScale);
            if (NearestVisionHit(confirmedRay, out RaycastHit confirmedHit) && WholeBody(confirmedHit.collider)?.transform == target)
            {
                debugOverlay.ShowCorrectionPoint(true, new Vector2(x, y));
                debugOverlay.ShowRaycastResult(true, confirmedRay, true, confirmedHit, target.name);
            }
        }
        commandExecutionStarted = true;
        if (findBox)
            ApplyCorrection(keepToy, target, point, "model");
        else
            ApplyCorrection(target, keepBox, keepPoint, usedEstimate ? "candidate estimate" : "model");
    }

    string CorrectionTargetDescription(string modelKind)
    {
        // In "another one in front of the robot", robot is a reference, not the toy to fetch.
        // Keep the latest explicitly named target category, including corrections that failed to localize.
        string description = TargetToyClause(taskCommand);
        string color = LastTargetColor(description);
        foreach (string instruction in correctionInstructions)
        {
            string targetWords = TargetToyClause(instruction);
            string explicitColor = LastTargetColor(targetWords);
            if (color.Length > 0 && Regex.IsMatch(targetWords,
                @"\b(?:not|except|without)\s+(?:the\s+)?" + Regex.Escape(color) + @"\b", RegexOptions.IgnoreCase))
                color = string.Empty;
            if (explicitColor.Length > 0)
                color = explicitColor;
            if (NamesAnyToyKind(targetWords))
                description = targetWords;
        }
        string categoryWords = NamesAnyToyKind(description) ? description : modelKind;
        return Regex.Replace(categoryWords ?? string.Empty,
            @"\b(?:pink|brown|white|cream|beige|red|orange|yellow|green|blue|purple|black|gray|grey)\b", string.Empty,
            RegexOptions.IgnoreCase) + " " + color;
    }

    string RejectedToyReferences(CapturedView view, bool notThisToy)
    {
        var notes = new List<string>();
        foreach (Transform toy in correctionRejectedSources)
        {
            if (toy == null) continue;
            Vector3 centre = TrySeenBounds(toy, out Bounds bounds) ? bounds.center : toy.position;
            if (!view.TryProjectPoint(centre, out Vector2 pixel)) continue;
            notes.Add(FriendlyName(toy) + " at (" + Mathf.RoundToInt(pixel.x) + "," + Mathf.RoundToInt(pixel.y) + ")" +
                (notThisToy && toy == taskSource ? " CURRENT toy: do not select it" : " previously rejected"));
        }
        return notes.Count == 0 ? string.Empty : " Rejection references (image x,y): " + string.Join("; ", notes) +
            ". Prefer a different toy satisfying the latest color and direction. Earlier rejections are historical: a new " +
            "explicit description can refer back to one of them, but never repeat a CURRENT toy explicitly rejected now.";
    }

    bool TryCorrectionDirection(out string reference, out string direction)
    {
        for (int i = correctionInstructions.Count - 1; i >= -1; i--)
        {
            string words = i < 0 ? taskCommand : correctionInstructions[i];
            if (TryDirectionWords(words, out reference, out direction))
                return true;
            // A new relation with an unresolved reference replaces an old relation; leave it to the image model.
            if (HasSpatialCorrection(words))
                break;
        }
        reference = direction = string.Empty;
        return false;
    }

    static bool HasSpatialCorrection(string words) => Regex.IsMatch(words ?? string.Empty,
        @"\b(?:front|ahead|behind|left|right|back|beside|between|near|under|above|below)\b|\bnext\s+to\b", RegexOptions.IgnoreCase);

    static bool TryDirectionWords(string words, out string reference, out string direction)
    {
        reference = direction = string.Empty;
        string text = words ?? string.Empty;
        string pattern =
            @"\b(?<side>in\s+front|ahead|behind|left|right|front|back)\b(?:\s+side)?(?:\s+of)?(?:\s+the)?\s+(?<who>you|me|it|drone|robot)\b",
            possessive = @"\b(?<who>my|your)\s+(?<side>left|right|front|back)\b";
        Match match = Match.Empty;
        foreach (Match candidate in Regex.Matches(text, pattern + "|" + possessive, RegexOptions.IgnoreCase))
            if (!Regex.IsMatch(text.Substring(0, candidate.Index), @"\b(?:not|except)\s+$", RegexOptions.IgnoreCase))
                match = candidate;
        if (!match.Success)
        {
            // An unqualified left/right correction uses the already supplied drone frame.
            match = Regex.Match(text, @"\b(?:on|to)\s+the\s+(?<side>left|right)\b(?!\s+(?:of|side))", RegexOptions.IgnoreCase);
            if (!match.Success) return false;
            if (Regex.IsMatch(text.Substring(0, match.Index), @"\b(?:not|except)\s+$", RegexOptions.IgnoreCase)) return false;
            reference = "robot";
        }
        else
        {
            string who = match.Groups["who"].Value.ToLowerInvariant();
            reference = who == "me" || who == "my" ? "user" : who == "it" ? "toy" : "robot";
        }
        string side = match.Groups["side"].Value.ToLowerInvariant();
        direction = side == "left" || side == "right" ? side : side == "behind" || side == "back" ? "back" : "front";
        return true;
    }

    static string TargetToyClause(string words)
    {
        return Regex.Split(words ?? string.Empty,
            @"\b(?:in\s+front\s+of|behind|(?:(?:on|to)\s+the\s+)?(?:left|right)(?:\s+side)?\s+of|next\s+to|near|beside|between|above|below|under|over|closest\s+to)\b",
            RegexOptions.IgnoreCase)[0];
    }

    // A correction with the ray only: the toy or box the ray rested on over the model's answer where that is nothing, or a
    // point on it or close beside it. A point clearly elsewhere stands, as for a command (TrustRay).
    void PreferRay(bool findBox, bool notThisToy, bool found, float x, float y, CapturedView view, ref Transform target, ref Vector3 point)
    {
        if (!PointsWithRayOnly || UsePointingSelectionRegion || view.HasSelectionRegion)
            return;
        Transform ray = findBox ? rayBox : RayToyUsable && !(notThisToy && rayToy == taskSource) ? rayToy : null;
        if (ray == null)
            return;
        if (target != null && target != ray && !(found && PointNear(x, y, view, ray)))
        {
            LogInteraction("ray_overruled", "ray on " + ray.name + ", model chose " + target.name);
            return;
        }
        if (target == ray)
            return;
        target = ray;
        if (findBox)
            point = rayBoxPoint;
        NotePointedChoice(ray, findBox, 0f);
    }

    // What the model is asked for a correction in words: what the drone does, what the user said, and which one to find;
    // several that match are no reason to give up.
    string CorrectionQuestion(string words, bool findBox, bool notThisToy)
    {
        bool done = AwaitingReview || finishPending || (robotMove != null && robotMove.HasLetGo);
        string doing = (done ? "The drone has just put the " + ToyWords + " into " : "The drone is taking the " + ToyWords + " to ") +
            PlaceWords + (taskCommand.Length > 0 ? " (the user's command was: \"" + taskCommand + "\")" : string.Empty) + ". ";
        string find = findBox
            ? "Find the box the user now wants the toy put into. Each box has a white sign above it that shows its number; " +
              "give the centre of that sign. "
            : "Find the object the user now wants moved" + (notThisToy ? ", which is a different physical toy from the drone's current selection, " +
                "but can have the same category or color" : string.Empty) +
              "; put ONLY the target's main object category in kind, e.g. 'bear' or 'robot'. Do not include spatial reference objects " +
              "in kind. Put its full color and spatial description in label. Return the primary point on a clearly VISIBLE " +
              "interior surface of that object, not its geometric centre if another toy covers it. Also return supportPoints " +
              "at TWO other distinct visible interior points on the SAME object. Avoid silhouettes, gaps and foreground objects. " +
              "supportPoints entries use " + (GeminiCoordinates ? "[y, x]" : "[x, y]") + " with 0-1000 coordinates. ";
        return "A user gives commands to a flying drone that moves toys into numbered boxes. " +
            (droneNote.Length > 0 ? droneNote + " " : string.Empty) + doing +
            "Earlier task dialogue: " + (correctionBaseHistory ?? taskHistory) + ". Correction utterances in order: " +
            string.Join(" | ", correctionInstructions) + ". Treat these as one continuing request. Preserve unchanged object " +
            "category, color, relative position and destination; the newest explicit correction replaces superseded details. " +
            "For example, after 'the brown bear', a later 'the one in the middle' still means the brown bear in the middle, " +
            "not a nearby robot. Do not treat an incorrect object the drone selected as the user's intended object. " +
            "Now the user corrects it, saying: \"" + words + "\". " + find +
            "If a green circle is visible, use it as a broad search area; its size does not change. Resolve the target using the accumulated " +
            "spoken constraints and pointing, without replacing it with whichever foreground object is closest to the circle centre. " +
            "Return JSON with found=true and the primary point as " + PointWording + ". If several toys could fit, choose the most " +
            "likely physical toy using the words and image, even when uncertain. Return found=false only when no plausible target " +
            "is visible. The application can execute an estimated candidate when pixel localization is uncertain. " +
            "Ignore text overlays as physical targets. Use the flying drone as a spatial reference only; toy robots remain " +
            "valid targets when the user asks for a robot." + (pointingNote.Length > 0 ? " " + pointingNote : string.Empty);
    }

    JObject CorrectionToySchema()
    {
        JObject schema = PointSchema();
        var properties = (JObject)schema["properties"];
        properties["label"] = new JObject { ["type"] = "string", ["maxLength"] = 96 };
        properties["kind"] = new JObject { ["type"] = "string", ["maxLength"] = 32 };
        properties["supportPoints"] = new JObject
        {
            ["type"] = "array", ["items"] = NumberArray(2), ["minItems"] = 2, ["maxItems"] = 2
        };
        ((JArray)schema["required"]).Add("label");
        ((JArray)schema["required"]).Add("kind");
        ((JArray)schema["required"]).Add("supportPoints");
        return schema;
    }

    bool TryResolveCorrectionToy(JObject answer, CapturedView view, bool notThisToy, out Transform target, out Vector2 confirmedPixel, out string reason)
    {
        target = null;
        confirmedPixel = Vector2.zero;
        reason = "The visible target points did not agree on one matching toy.";
        string label = (answer.Value<string>("label") ?? string.Empty).Trim();
        string kind = (answer.Value<string>("kind") ?? string.Empty).Trim();
        if (label.Length == 0 || kind.Length == 0 || !TryReadPoint(answer, out float x, out float y))
            return false;
        List<Vector2> points = CorrectionPixels(answer);
        var votes = new Dictionary<Transform, int>();
        var confirmedPixels = new Dictionary<Transform, Vector2>();
        var hitNotes = new List<string>();
        foreach (Vector2 pixel in points)
        {
            Ray ray = view.ViewportPointToRay(pixel.x / CoordinateScale, 1f - pixel.y / CoordinateScale);
            bool hit = TryToyAlong(ray, out Transform toy);
            string rejectReason = !hit ? "no-hit" : rejectedTargets.Contains(toy) ? "rejected-candidate" : notThisToy && toy == taskSource ? "current-source-rejected"
                : !view.IsTargetInsideSelectionRegion(toy) ? "outside-region" : ToyKindConflicts(kind, toy) ? "category-mismatch" : string.Empty;
            bool accepted = rejectReason.Length == 0;
            hitNotes.Add(pixel.ToString("F1") + " reached " + NameOf(toy) + (accepted ? " (matching)" : " (" + rejectReason + ")"));
            LogInteraction("correction_point_hit", "pixel=" + pixel.ToString("F1") + "; hit=" + NameOf(toy) +
                "; label=" + label + "; accepted=" + accepted + "; rejectReason=" + (accepted ? "none" : rejectReason));
            if (!accepted)
                continue;
            votes.TryGetValue(toy, out int count);
            votes[toy] = count + 1;
            if (count == 0)
                confirmedPixels[toy] = pixel;
        }
        foreach (KeyValuePair<Transform, int> vote in votes)
            if (vote.Value >= 2)
            {
                target = vote.Key;
                confirmedPixel = confirmedPixels[target];
                LogInteraction("correction_point_consensus", target.name + "; hits=" + vote.Value + "/" + points.Count);
                return true;
            }
        reason += " " + string.Join("; ", hitNotes);
        return false;
    }

    List<Vector2> CorrectionPixels(JObject answer)
    {
        var points = new List<Vector2>();
        if (TryReadPoint(answer, out float x, out float y))
            points.Add(new Vector2(x, y));
        if (answer["supportPoints"] is JArray support)
            foreach (JToken entry in support)
            {
                if (!(entry is JArray pair) || pair.Count != 2 || points.Count >= 3)
                    continue;
                float px = pair[GeminiCoordinates ? 1 : 0].Value<float>();
                float py = pair[GeminiCoordinates ? 0 : 1].Value<float>();
                if (!(px >= 0f && px <= CoordinateScale && py >= 0f && py <= CoordinateScale))
                    continue;
                var next = new Vector2(px, py);
                if (!points.Exists(existing => Vector2.Distance(existing, next) < 2f))
                    points.Add(next);
            }
        return points;
    }

    // Guard against a bear-labelled VLM pixel hitting a foreground robot collider. Unknown visual names stay with the VLM.
    bool ToyKindConflicts(string label, Transform target)
    {
        if (NamesToy(label, target))
            return false;
        foreach (Shape toy in SceneToys())
            if (toy.root != null && NamesToy(label, toy.root))
                return true;
        return false;
    }

    void ClearCorrectionEvidence()
    {
        correctionInstructions.Clear();
        correctionBaseHistory = null;
        correctionBaseConversation.Clear();
        correctionRejectedSources.Clear();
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
            lateFix = new LateFix { toy = wantToy, box = wantBox, point = wantPoint, change = change, how = how, said = said };
            LogInteraction("correction_too_late", change + " (" + how + "): the toy was already down; doing it again once done");
            if (CorrectionAnswers)
                Flash("OK, I'll do it again.");
            return;
        }
        string phase = listeningStop ? "stopped" : robotMove.HoldsObject ? "holding the toy" : "before picking the toy up";
        if (!ChangeRunningTask(wantToy, wantBox, wantPoint))
        {
            // The new toy or box cannot be reached from here: the task goes on as it was.
            ForgetConversation();
            CorrectionFailed(change + ": " + robotMove.LastTaskError);
            return;
        }
        Adopt(wantToy, wantBox, wantPoint, how != "model");
        LogInteraction("corrected", "while working (" + phase + "), " + how + ": " + change);
        if (listeningStop)
            ResumeAfterListening(said);
        else if (CorrectionAnswers)
            Flash(said);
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
                Flash(said);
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
            Redo(fix.toy, fix.box, fix.point, fix.change, fix.how, fix.said, "after the task (said while working)");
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
        activeObjectDescription = TargetDescription(objectLabel, objectHitName);
        activeDestinationDescription = TargetDescription(destinationLabel, destinationHitName);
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

    // Recognition uncertainty keeps a valid running task moving after candidate estimation is exhausted.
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

    // A correction the model is still working out is dropped: newer words (if any) take its place, with the view held
    // for them.
    void CancelCorrectionStep(string words)
    {
        ReleaseRequest(activeRequest, true);
        StopAllCoroutines();
        stepView?.Drop();
        stepView = words != null ? ClaimHeldView(words) : null;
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
        Flash(message, 2f);
        LogInteraction("resumed", message);
    }

    // After Task: the drone has finished; it turns to the user and asks whether that is right.
    void BeginReview()
    {
        AwaitingReview = true;
        AttendToUser();
        Say("Done! Is it right?", "I put the " + ToyWords + " into " + PlaceWords + ".",
            "Say yes or thumbs up if it is right; hold the trigger to correct me");
        LogInteraction("review", activeObjectDescription + " -> " + activeDestinationDescription);
    }

    void EndReview()
    {
        AwaitingReview = false;
        StopAttending();
    }

    // Everything of a correction in progress forgotten (a new trial, back to the menu).
    void ResetCorrections()
    {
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
