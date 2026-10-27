using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;
using UnityEngine.InputSystem;

// The user study: three conditions - voice only, gestures only (pointing), and voice and gestures together - with
// commandsPerCondition commands each that the participant gives the drone. A menu in front of the participant chooses
// the condition and shows which are done; an introduction comes first (for the conditions with gestures, a hands-on
// pointing tutorial in which nothing moves); after each task the drone finishes, "Command n of 5 done" waits until the
// participant continues; a Menu button beside them leads back at any time. A condition that starts afresh puts every toy
// back where it was when Play mode started. Pointing can be shown (beam, tags) or not; a command can name the toy and
// box meant, so that wrong choices by pointing are counted. Every step goes to CSV logs in StudyLogs/. VoiceManager
// (Command Input: Ask At Start) starts it. Experimenter keys: 1 / 2 / 3 in the menu, F6 / F7 for a panel's buttons, F9
// twice for the menu.
[DisallowMultipleComponent]
public class UserStudy : MonoBehaviour
{
    public enum Condition { Voice, Gesture, VoiceAndGesture }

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
    }

    [Tooltip("Written into the log file names and every row, e.g. P01. Its number also picks the suggested order of " +
        "the conditions (all six orders in turn).")]
    public string participantId = "P01";
    [Tooltip("Tasks the drone has to finish in each condition.")]
    [Range(1, 20)] public int commandsPerCondition = 5;
    [Tooltip("When a condition starts afresh, put every toy back where it was when Play mode started, so each condition " +
        "begins with the same room.")]
    public bool resetToysForEachCondition = true;
    [Tooltip("Optional, per command of a condition: the instruction shown to the participant, and the toy and box meant " +
        "(drag them from the scene).")]
    public StudyTask[] voiceTasks = new StudyTask[0], gestureTasks = new StudyTask[0], voiceAndGestureTasks = new StudyTask[0];

    [Header("Pointing")]
    [Tooltip("Show the beam from the fingertip along the finger. Off: participants point without seeing where; the toy " +
        "or box nearest the finger's direction (SceneVision guessToleranceDegrees) is taken as meant, so a rough point " +
        "still chooses something, wrong choices happen, and they can be corrected.")]
    public bool showPointingRay = true;
    [Tooltip("Show which toy or box the finger rests on (? or ↓ with a filling bar) before it is chosen. Off: " +
        "participants learn what was chosen only when the drone says so.")]
    public bool showPointingTarget = true;

    [Tooltip("Folder for the CSV logs: beside Assets in the Editor, in the persistent data path in a build.")]
    public string logFolder = "StudyLogs";

    enum Stage { Menu, Intro, Tutorial, Command, CommandDone }
    static readonly string[] Names = { "Voice", "Gesture", "Voice + Gesture" };
    static readonly Condition[][] Orders =
    {
        new[] { Condition.Voice, Condition.Gesture, Condition.VoiceAndGesture },
        new[] { Condition.Gesture, Condition.VoiceAndGesture, Condition.Voice },
        new[] { Condition.VoiceAndGesture, Condition.Voice, Condition.Gesture },
        new[] { Condition.Voice, Condition.VoiceAndGesture, Condition.Gesture },
        new[] { Condition.Gesture, Condition.Voice, Condition.VoiceAndGesture },
        new[] { Condition.VoiceAndGesture, Condition.Gesture, Condition.Voice }
    };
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
    }

    VoiceManager voice;
    SceneVision vision;
    HandGestureInput hands;
    StudyPanel main, hud;
    Stage stage = Stage.Menu;
    Condition condition;
    readonly int[] done = new int[3], runs = new int[3];
    int tutorialStep;
    bool confirmingExit, handsSeenShown;
    float confirmAt, pointingSince = -1f, commandStartedAt;
    DateTime commandStartedClock;
    // For the command in progress: utterances and gesture commands given; toys and boxes chosen by pointing, how many
    // of them were not the ones meant, and how far the finger passed beside them; choices changed by pointing again or
    // saying no; ...
    int inputs, pointings, pointingErrors, changes, clarifications, failures, cancels, stops;
    float offsetSum;
    readonly List<ToyPose> startPoses = new List<ToyPose>();
    StreamWriter events, trials;

    // Spoken and typed commands count only while the participant is on a command, not on a panel.
    public bool AcceptsCommands => stage == Stage.Command;

    Transform Eye => vision != null && vision.captureCamera != null ? vision.captureCamera.transform
        : Camera.main != null ? Camera.main.transform : null;
    int Index => (int)condition;

    void Awake()
    {
        main = CreatePanel("Study Panel", new Vector3(0f, -.1f, .5f), 420f, new Vector2(.5f, .5f), Vector2.zero, 1.4f);
        hud = CreatePanel("Study Menu Button", new Vector3(-.3f, -.38f, .34f), 250f, Vector2.zero, new Vector2(20f, 20f), 1.1f);
        main.Pressed += OnMainPressed;
        hud.Pressed += OnHudPressed;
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
        return panel;
    }

    // VoiceManager in Ask At Start: at the start of Play mode, and again after Menu or a finished condition.
    public void ShowMenu(VoiceManager manager, SceneVision sceneVision, HandGestureInput handInput)
    {
        hands = handInput;
        if (voice != manager)
        {
            if (voice != null) voice.InteractionLogged -= OnInteraction;
            voice = manager;
            if (voice != null) voice.InteractionLogged += OnInteraction;
        }
        if (vision != sceneVision)
        {
            Disconnect();
            vision = sceneVision;
            if (vision != null)
            {
                vision.CommandFinished += OnCommandFinished;
                vision.InteractionLogged += OnInteraction;
                vision.PracticeToyChosen += OnPracticeToy;
                vision.PracticeBoxChosen += OnPracticeBox;
                vision.TargetPointed += OnTargetPointed;
            }
        }
        if (startPoses.Count == 0)
            RememberToys();
        stage = Stage.Menu;
        confirmingExit = false;
        PauseGestures(true, false);
        ApplyPointing();
        hud.Hide();
        Condition[] order = SuggestedOrder();
        main.Show(Eye, hands, "Choose a condition",
            "Participant " + participantId + ". Suggested order: " +
            string.Join(" → ", Array.ConvertAll(order, chosen => Names[(int)chosen])) + ".",
            MenuButton(Condition.Voice, "Say \"Leon\" + command", Key.Digit1),
            MenuButton(Condition.Gesture, "Point at a toy, then a box", Key.Digit2),
            MenuButton(Condition.VoiceAndGesture, "Talk and point", Key.Digit3));
    }

    StudyPanel.Button MenuButton(Condition shown, string how, Key key)
    {
        int count = done[(int)shown];
        string progress = count >= commandsPerCondition ? "done √"
            : count > 0 ? count + " / " + commandsPerCondition + " done" : "not started";
        return new StudyPanel.Button(Names[(int)shown], how + "\n" + progress + "  (" + ((int)shown + 1) + ")", key);
    }

    void Choose(Condition chosen)
    {
        OpenLogs();
        condition = chosen;
        // A finished condition chosen again starts again.
        if (done[Index] >= commandsPerCondition)
            done[Index] = 0;
        bool fresh = done[Index] == 0;
        if (fresh)
            runs[Index]++;
        stage = Stage.Intro;
        Log("condition_start", (fresh ? "from the first command" : "continuing at command " + (done[Index] + 1)) +
            "; pointing ray " + (showPointingRay ? "shown" : "hidden") + ", pointed target " + (showPointingTarget ? "shown" : "hidden"));
        if (fresh && resetToysForEachCondition)
            ResetToys();
        ApplyPointing();
        voice.SetCommandInput(chosen == Condition.Voice ? VoiceManager.CommandInput.Voice
            : chosen == Condition.Gesture ? VoiceManager.CommandInput.Gesture : VoiceManager.CommandInput.VoiceAndGesture);
        if (chosen == Condition.Voice)
            ShowIntro();
        else
        {
            tutorialStep = 0;
            ShowTutorialStep(true);
        }
        ShowHud();
    }

    // The experimenter's choice of what the participant sees of their pointing.
    void ApplyPointing()
    {
        if (hands != null)
            hands.showPointer = showPointingRay;
        if (vision != null)
            vision.ShowPointingFeedback = showPointingTarget;
    }

    // ---------- Before the commands ----------

    void ShowIntro()
    {
        stage = Stage.Intro;
        PauseGestures(true, false);
        main.Show(Eye, hands, "Voice",
            "Talk to the drone. Start each command with its name, \"Leon\", or press the right trigger and then speak. " +
            "For example: \"Leon, put the pink bear into box 2.\" If it asks you something, just answer. If it does " +
            "something wrong, say \"stop\" and tell it what to change.\nYou will give " + commandsPerCondition + " commands." + NextTask(),
            new StudyPanel.Button("Start", "touch to begin  (F6)", Key.F6));
    }

    // A hands-on tutorial in practice mode: the drone asks as in the study, but a toy and box pointed at only pass the
    // step; nothing moves.
    void ShowTutorialStep(bool place)
    {
        stage = Stage.Tutorial;
        PauseGestures(false, true);
        StudyPanel.Button skip = new StudyPanel.Button("Skip tutorial", "(F7)", Key.F7);
        string title, text;
        StudyPanel.Button[] buttons = { skip };
        string hold = showPointingTarget
            ? "The bar above it fills up; when it is full, it is chosen."
            : "Keep pointing for about a second; the drone then tells you what it understood.";
        switch (tutorialStep)
        {
            case 0:
                title = "Tutorial 1 / 3: point";
                text = "Hold up one hand. Stretch your index finger and curl the other fingers into your palm, as when " +
                    "you point at something. " + (showPointingRay
                        ? "A thin ray comes out of your fingertip, along your finger."
                        : "You will not see where you point: aim with your finger as you naturally would.") +
                    (handsSeenShown ? string.Empty : "\n(No hand seen yet: hold your hand up in front of you.)");
                break;
            case 1:
                title = "Tutorial 2 / 3: choose a toy";
                text = "The drone asks \"Which one do you want?\" Point at any toy and keep your finger still. " + hold;
                break;
            case 2:
                title = "Tutorial 3 / 3: choose a box";
                text = "Now it asks \"Where should I put it?\" Point at one of the numbered boxes and keep still. " + hold +
                    " This is practice: the drone will not move.";
                break;
            default:
                title = "Ready!";
                text = "In the study, point at the toy, then at the box. If the drone took the wrong toy, point at the " +
                    "right one before you choose a box. If it goes to the wrong box, " +
                    (condition == Condition.VoiceAndGesture ? "say \"stop\", raise your palm" : "raise your palm") +
                    " or look at it, and point at the right box. When it asks you something: thumbs up = yes / continue, " +
                    "thumbs down = no / cancel." + (condition == Condition.VoiceAndGesture
                        ? "\nYou can also talk (say \"Leon\" first, or press the right trigger): \"Leon, put this into box " +
                          "3\" while pointing at a toy, or \"Leon, put the bear there\" while pointing at a box."
                        : string.Empty) + "\nYou will give " + commandsPerCondition + " commands." + NextTask();
                buttons = new[]
                {
                    new StudyPanel.Button("Start", "touch to begin  (F6)", Key.F6),
                    new StudyPanel.Button("Practice again", "(F7)", Key.F7)
                };
                break;
        }
        if (place)
            main.Show(Eye, hands, title, text, buttons);
        else
            main.SetContent(title, text, buttons);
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
        stage = Stage.Command;
        PauseGestures(false, false);
        main.Hide();
        commandStartedAt = Time.time;
        commandStartedClock = DateTime.Now;
        inputs = pointings = pointingErrors = changes = clarifications = failures = cancels = stops = 0;
        offsetSum = 0f;
        StudyTask task = TaskFor(done[Index] + 1);
        Log("command_start", task != null ? Describe(task) : string.Empty);
        UpdateHud();
    }

    void OnCommandFinished(bool succeeded, string detail)
    {
        if (stage != Stage.Command || !succeeded)
            return;
        done[Index]++;
        WriteTrial("completed");
        stage = Stage.CommandDone;
        Log("command_done", done[Index] + " / " + commandsPerCondition);
        PauseGestures(true, false);
        bool last = done[Index] >= commandsPerCondition;
        if (last)
            Log("condition_done", Names[Index]);
        main.Show(Eye, hands,
            last ? "All " + commandsPerCondition + " commands done √" : "Command " + done[Index] + " of " + commandsPerCondition + " done √",
            last ? "This condition is complete. Thank you!" : "Well done! Touch Continue when you are ready." + NextTask(),
            new StudyPanel.Button(last ? "Back to menu" : "Continue", "(F6)", Key.F6));
        UpdateHud();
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
            case Stage.Menu:
                Choose((Condition)button);
                break;
            case Stage.Intro:
                BeginCommand();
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
                    BeginCommand();
                }
                else
                {
                    tutorialStep = 1;
                    ShowTutorialStep(false);
                }
                break;
            case Stage.CommandDone:
                if (done[Index] >= commandsPerCondition)
                    ExitToMenu();
                else
                    BeginCommand();
                break;
        }
    }

    // ---------- The Menu button ----------

    void ShowHud()
    {
        confirmingExit = false;
        hud.Show(Eye, hands, HudTitle(), HudText(), HudButton());
    }

    void UpdateHud()
    {
        confirmingExit = false;
        hud.SetContent(HudTitle(), HudText(), HudButton());
    }

    string HudTitle()
    {
        string where = stage == Stage.Command ? "Command " + (done[Index] + 1) + " of " + commandsPerCondition
            : stage == Stage.CommandDone ? done[Index] + " of " + commandsPerCondition + " done"
            : stage == Stage.Tutorial ? "Tutorial" : "Introduction";
        return Names[Index] + "  ·  " + where;
    }

    string HudText()
    {
        if (stage != Stage.Command)
            return null;
        string instruction = TaskFor(done[Index] + 1)?.instruction;
        return string.IsNullOrWhiteSpace(instruction) ? "Give the drone your next command." : instruction.Trim();
    }

    static StudyPanel.Button HudButton()
    {
        return new StudyPanel.Button("Menu", "back to the menu  (F9)", Key.F9);
    }

    void OnHudPressed(int button)
    {
        if (!confirmingExit)
        {
            confirmingExit = true;
            confirmAt = Time.unscaledTime;
            hud.SetContent("Back to the menu?", "This condition stops here; the finished commands are kept.",
                new StudyPanel.Button("Yes, menu", "(F9)", Key.F9), new StudyPanel.Button("No", "(F7)", Key.F7));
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
        if (stage == Stage.Command)
            WriteTrial("abandoned");
        Log("exit_to_menu", done[Index] + " / " + commandsPerCondition + " done");
        stage = Stage.Menu;
        if (vision != null)
            vision.AbortInteraction();
        PauseGestures(true, false);
        main.Hide();
        hud.Hide();
        voice.SetCommandInput(VoiceManager.CommandInput.AskAtStart);
    }

    void Update()
    {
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

    // The experimenter's task for a command of the current condition, if any.
    StudyTask TaskFor(int number)
    {
        StudyTask[] tasks = condition == Condition.Voice ? voiceTasks : condition == Condition.Gesture ? gestureTasks : voiceAndGestureTasks;
        return tasks != null && number >= 1 && number <= tasks.Length ? tasks[number - 1] : null;
    }

    string NextTask()
    {
        string instruction = TaskFor(done[Index] + 1)?.instruction;
        return string.IsNullOrWhiteSpace(instruction) ? string.Empty : "\nNext: " + instruction.Trim();
    }

    static string Describe(StudyTask task)
    {
        return (task.instruction ?? string.Empty).Trim() +
            (task.toy != null || task.box != null ? " [" + Meant(task) + "]" : string.Empty);
    }

    static string Meant(StudyTask task)
    {
        return (task.toy != null ? task.toy.name : "any toy") + " -> " + (task.box != null ? task.box.name : "any box");
    }

    Condition[] SuggestedOrder()
    {
        Match number = Regex.Match(participantId ?? string.Empty, @"\d+");
        int index = number.Success && int.TryParse(number.Value, out int value) ? Mathf.Max(0, value - 1) % Orders.Length : 0;
        return Orders[index];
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
                    rotation = body.transform.localRotation
                });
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
            if (toy.localPosition == pose.position && toy.localRotation == pose.rotation)
                continue;
            toy.localPosition = pose.position;
            toy.localRotation = pose.rotation;
            if (!pose.body.isKinematic)
            {
                pose.body.linearVelocity = Vector3.zero;
                pose.body.angularVelocity = Vector3.zero;
            }
            moved++;
        }
        Physics.SyncTransforms();
        Log("toys_reset", moved + " of " + startPoses.Count + " toys moved back");
    }

    // ---------- The logs ----------

    void OnInteraction(string kind, string detail)
    {
        if (stage == Stage.Command)
            switch (kind)
            {
                case "command": inputs++; break;
                case "pointing_changed": case "rejected": changes++; break;
                case "clarification": case "candidate": clarifications++; break;
                case "cannot_execute": case "task_failed": failures++; break;
                case "cancelled": cancels++; break;
                case "stopped": stops++; break;
            }
        Log(kind, detail);
    }

    void OpenLogs()
    {
        if (events != null)
            return;
        try
        {
            string root = Application.isEditor ? Directory.GetParent(Application.dataPath).FullName : Application.persistentDataPath;
            string folder = Path.Combine(root, logFolder);
            Directory.CreateDirectory(folder);
            string id = Regex.Replace(participantId ?? string.Empty, @"[^\w-]", "_");
            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
            events = new StreamWriter(Path.Combine(folder, id + "_" + stamp + "_events.csv"), false, new UTF8Encoding(true)) { AutoFlush = true };
            events.WriteLine("participant,condition,run,command,time,seconds,event,detail");
            trials = new StreamWriter(Path.Combine(folder, id + "_" + stamp + "_commands.csv"), false, new UTF8Encoding(true)) { AutoFlush = true };
            trials.WriteLine("participant,condition,run,command,started,seconds,result,inputs,pointings,pointing_errors," +
                "mean_pointing_offset_deg,changes,clarifications,failures,cancels,stops,instruction,meant,moved,toy_correct,box_correct");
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
        if (events == null)
            return;
        bool inCondition = stage != Stage.Menu || kind == "condition_start" || kind == "exit_to_menu";
        bool inCommand = stage == Stage.Command;
        events.WriteLine(string.Join(",",
            Csv(participantId),
            Csv(inCondition ? Names[Index] : string.Empty),
            inCondition ? runs[Index].ToString(CultureInfo.InvariantCulture) : string.Empty,
            inCommand ? (done[Index] + 1).ToString(CultureInfo.InvariantCulture) : string.Empty,
            DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture),
            inCommand ? (Time.time - commandStartedAt).ToString("0.00", CultureInfo.InvariantCulture) : string.Empty,
            Csv(kind),
            Csv(detail)));
    }

    // One row per command: how long it took, what it needed, and (for a finished one) what was moved where.
    void WriteTrial(string result)
    {
        if (trials == null)
            return;
        bool completed = result == "completed";
        int number = done[Index] + (completed ? 0 : 1);
        StudyTask task = TaskFor(number);
        Transform movedToy = completed && vision != null ? vision.TaskSource : null;
        Transform movedBox = completed && vision != null ? vision.TaskDestination : null;
        trials.WriteLine(string.Join(",",
            Csv(participantId),
            Csv(Names[Index]),
            runs[Index].ToString(CultureInfo.InvariantCulture),
            number.ToString(CultureInfo.InvariantCulture),
            commandStartedClock.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            (Time.time - commandStartedAt).ToString("0.00", CultureInfo.InvariantCulture),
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
            Csv(completed ? (movedToy != null ? movedToy.name : "?") + " -> " + (movedBox != null ? movedBox.name : "?") : string.Empty),
            Correct(task?.toy, movedToy, completed),
            Correct(task?.box, movedBox, completed)));
    }

    // "yes" / "no" when the experimenter named what was meant and the command finished; empty otherwise.
    static string Correct(Transform meant, Transform moved, bool completed)
    {
        return meant == null || !completed ? string.Empty : meant == moved ? "yes" : "no";
    }

    static string Csv(string value)
    {
        value = (value ?? string.Empty).Replace('\r', ' ').Replace('\n', ' ');
        return value.IndexOfAny(new[] { ',', '"' }) >= 0 ? "\"" + value.Replace("\"", "\"\"") + "\"" : value;
    }

    void CloseLogs()
    {
        events?.Dispose();
        trials?.Dispose();
        events = trials = null;
    }

    void Disconnect()
    {
        if (vision == null)
            return;
        vision.CommandFinished -= OnCommandFinished;
        vision.InteractionLogged -= OnInteraction;
        vision.PracticeToyChosen -= OnPracticeToy;
        vision.PracticeBoxChosen -= OnPracticeBox;
        vision.TargetPointed -= OnTargetPointed;
    }

    void OnDestroy()
    {
        if (stage == Stage.Command)
            WriteTrial("abandoned");
        CloseLogs();
        if (voice != null)
            voice.InteractionLogged -= OnInteraction;
        Disconnect();
    }
}
