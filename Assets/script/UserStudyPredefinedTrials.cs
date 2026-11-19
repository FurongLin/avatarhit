using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using UnityEngine.InputSystem;

// Predefined tasks are an orchestration layer over the existing study, vision correction and drone states.
// Ground truth supplies participant instructions and evaluation only; it never selects the robot's object.
public partial class UserStudy
{
    [Header("Predefined trials")]
    [Tooltip("Use a validated, fixed sequence in both Debug and Experiment. Off restores the legacy per-condition tasks.")]
    public bool usePredefinedTasks = true;
    [Tooltip("Task JSON: schema 2 assigns three matched sets to the conditions; schema 1 shares one sequence. Empty loads Resources/PredefinedTasks.json. Frozen before starting.")]
    public TextAsset predefinedTaskSequence;

    PredefinedTaskSequence.ResolvedTrial[] predefinedTrials;
    PredefinedTaskSequence.ResolvedTrial[][] predefinedConditionTrials;
    StudyTask[][] predefinedConditionTasks;
    bool predefinedSequenceDebug;
    string predefinedTaskSetAssignment = string.Empty;
    PredefinedTaskSequence.ResolvedTrial activePredefinedTrial;
    PredefinedTaskHighlight predefinedHighlight;
    PredefinedTaskHighlight predefinedDestinationHighlight;
    StudyPanel predefinedDebugPanel;
    RobotTaskRunner predefinedRunner;
    bool predefinedTrialFailed, predefinedProcessingCorrection;
    string predefinedDebugText, predefinedFailure;
    string predefinedPlacementVerified = "NA";
    int predefinedAttempt;
    readonly Dictionary<string, int> predefinedAttempts = new Dictionary<string, int>();
    double pendingCorrectionOnset = -1;
    double commandStartedSeconds, firstTaskSeconds;
    double timelineSeconds;
    DateTime timelineUtc;
    bool timelineStarted;
    double trialStartTime = -1, firstMovementTime = -1, wrongApproachTime = -1, wrongGraspTime = -1;
    double userCorrectionTime = -1, correctionReceivedTime = -1, acknowledgementTime = -1;
    double targetGraspTime = -1, placementTime = -1, trialCompletionTime = -1;

    public string CurrentPredefinedTrialId => activePredefinedTrial?.Id ?? string.Empty;
    public string CurrentPredefinedTaskSetId => activePredefinedTrial?.TaskSetId ?? string.Empty;
    public string PredefinedTaskSetAssignment => predefinedTaskSetAssignment;
    int TrialsPerCondition => usePredefinedTasks && PredefinedTrialsFor(condition) != null
        ? PredefinedTrialsFor(condition).Length : commandsPerCondition;

    PredefinedTaskSequence.ResolvedTrial[] PredefinedTrialsFor(Condition about) => predefinedConditionTrials != null &&
        (int)about >= 0 && (int)about < predefinedConditionTrials.Length ? predefinedConditionTrials[(int)about] : null;

    StudyTask PredefinedTaskFor(Condition about, int number)
    {
        StudyTask[] tasks = predefinedConditionTasks != null && (int)about >= 0 && (int)about < predefinedConditionTasks.Length
            ? predefinedConditionTasks[(int)about] : null;
        return tasks != null && number >= 1 && number <= tasks.Length ? tasks[number - 1] : null;
    }
    public string CurrentPredefinedState
    {
        get
        {
            if (predefinedTrialFailed) return "Failed";
            if (trialCompletionTime >= 0) return "Completed";
            if (stage == Stage.TrialReady || predefinedRunner == null) return "Waiting";
            if (predefinedProcessingCorrection) return "Processing Correction";
            if (vision != null && vision.AwaitingReview) return "Waiting for User Correction";
            string phase = predefinedRunner.CurrentPhase;
            // A returned wrong toy finishes one robot task before the target follow-up starts.
            // Only the study's final completion may be displayed as a completed trial.
            if (phase == "Completed") return "Waiting";
            if (phase == "Moving to Source")
                return "Moving to Selected Toy";
            return phase;
        }
    }

    void StartTimeline()
    {
        timelineSeconds = Time.realtimeSinceStartupAsDouble;
        timelineUtc = DateTime.UtcNow;
        timelineStarted = true;
    }

    DateTime TimelineUtc(double at) => timelineStarted ? timelineUtc.AddSeconds(at - timelineSeconds) : DateTime.UtcNow;

    bool PreparePredefinedSequence(bool newSession)
    {
        if (!usePredefinedTasks) return true;
        if (predefinedTrials != null && !newSession && predefinedSequenceDebug == IsDebugMode)
        {
            foreach (var trial in predefinedTrials)
                if (!trial.IsAlive(out string error)) return PredefinedConfigurationError(error);
            return true;
        }
        if (newSession) predefinedAttempts.Clear();
        // Re-entering Experiment after Debug must use the initial layout for nearest-neighbour resolution too.
        if (newSession && startPoses.Count > 0) ResetPredefinedRoom();
        TextAsset configuration = predefinedTaskSequence != null ? predefinedTaskSequence : Resources.Load<TextAsset>("PredefinedTasks");
        if (configuration == null) return PredefinedConfigurationError("The predefined task JSON is missing.");
        Transform robot = vision != null && vision.robotMove != null ? vision.robotMove.transform : null;
        if (!PredefinedTaskSequence.TryResolve(gameObject.scene, configuration.text, robot, out var resolved, out string failure))
            return PredefinedConfigurationError(failure);
        predefinedTrials = resolved;
        predefinedSequenceDebug = IsDebugMode;
        bool grouped = PredefinedTaskSequence.UsesTaskSets(resolved);
        // Freeze the set assignment once for the session. Debug consistently maps A/B/C to X/Y/Z;
        // choosing those conditions lets the researcher inspect every set without altering an experiment.
        int assignmentNumber = IsDebugMode ? 1 : Mathf.Max(1, participantNumber);
        int[] setIndices = StudyLatinSquare.TaskSetIndicesFor(assignmentNumber);
        predefinedTaskSetAssignment = grouped ? "A=" + PredefinedTaskSequence.TaskSetIdAt(setIndices[0]) +
            "; B=" + PredefinedTaskSequence.TaskSetIdAt(setIndices[1]) +
            "; C=" + PredefinedTaskSequence.TaskSetIdAt(setIndices[2]) : "shared sequence";
        predefinedConditionTrials = new PredefinedTaskSequence.ResolvedTrial[Names.Length][];
        predefinedConditionTasks = new StudyTask[Names.Length][];
        for (int conditionIndex = 0; conditionIndex < Names.Length; conditionIndex++)
        {
            int correctionIndex = Array.IndexOf(CorrectionConditions, (Condition)conditionIndex);
            if (correctionIndex < 0) correctionIndex = Mathf.Clamp(conditionIndex, 0, 2);
            var selected = PredefinedTaskSequence.SelectTaskSet(resolved, setIndices[correctionIndex]);
            predefinedConditionTrials[conditionIndex] = selected;
            var tasks = new StudyTask[selected.Length];
            for (int i = 0; i < selected.Length; i++)
                tasks[i] = new StudyTask { instruction = selected[i].Instruction, toy = selected[i].TargetToy,
                    box = selected[i].DestinationBox };
            predefinedConditionTasks[conditionIndex] = tasks;
        }
        ConnectPredefinedRunner();
        Debug.Log("[UserStudy] Validated predefined sequence: " + configuration.name + ", " + resolved.Length +
            " configured trials; " + TrialsPerCondition + " per condition; " + predefinedTaskSetAssignment + ".", this);
        return true;
    }

    bool PredefinedConfigurationError(string error)
    {
        Debug.LogError("[UserStudy] Predefined task configuration: " + error, this);
        Log("predefined_configuration_invalid", error);
        PauseGestures(true, false);
        ClearPredefinedTrial();
        if (vision != null) vision.AbortInteraction();
        stage = Stage.ConfigurationError;
        main.Show(Eye, hands, "Task configuration unavailable", IsDebugMode ? error : "Please ask the researcher to check the task configuration.",
            new StudyPanel.Button("Back", "Return to mode selection", Key.F7));
        return false;
    }

    bool BeginPredefinedTrial()
    {
        int index = done[Index];
        var trials = PredefinedTrialsFor(condition);
        if (trials == null || index < 0 || index >= trials.Length)
            return PredefinedConfigurationError("The trial index is outside the fixed sequence.");
        activePredefinedTrial = trials[index];
        if (!activePredefinedTrial.IsValid(out string error)) return PredefinedConfigurationError(error);
        if (vision == null || !vision.ConfigurePredefinedTrial(activePredefinedTrial.TargetToy, activePredefinedTrial.DestinationBox))
            return PredefinedConfigurationError(vision != null ? vision.LastPredefinedError : "SceneVision is missing.");
        trialStartTime = commandStartedSeconds;
        firstMovementTime = wrongApproachTime = wrongGraspTime = userCorrectionTime = correctionReceivedTime = -1;
        acknowledgementTime = targetGraspTime = placementTime = trialCompletionTime = -1;
        predefinedTrialFailed = predefinedProcessingCorrection = false;
        predefinedFailure = string.Empty;
        predefinedPlacementVerified = "NA";
        pendingCorrectionOnset = -1;
        string attemptKey = Index + "/" + runs[Index] + "/" + activePredefinedTrial.Id;
        predefinedAttempts.TryGetValue(attemptKey, out int priorAttempts);
        predefinedAttempt = predefinedAttempts[attemptKey] = priorAttempts + 1;
        if (predefinedHighlight == null) predefinedHighlight = new PredefinedTaskHighlight();
        if (predefinedDestinationHighlight == null)
            predefinedDestinationHighlight = new PredefinedTaskHighlight(PredefinedTaskHighlight.Kind.DestinationBox);
        predefinedHighlight.SetTarget(activePredefinedTrial.TargetToy);
        predefinedDestinationHighlight.SetTarget(activePredefinedTrial.DestinationBox);
        Log("predefined_trial_start", PredefinedDescription());
        Debug.Log("[UserStudy] Trial " + PredefinedDescription(), this);
        return true;
    }

    void ShowPredefinedReady()
    {
        stage = Stage.TrialReady;
        PauseGestures(true, false);
        main.Show(Eye, hands, "Your task", PredefinedTaskPrompt() +
            "\n\nThe glowing outline and arrow mark your target. Put it in the marked box.",
            new StudyPanel.Button("Start task", "Then give the drone your command (F6)", Key.F6));
        RefreshPredefinedDebug();
    }

    string PredefinedTaskPrompt() => "Target toy: " + activePredefinedTrial.TargetToy.name +
        "\n" + activePredefinedTrial.Instruction;

    void StartPredefinedRobot()
    {
        if (!usePredefinedTasks || activePredefinedTrial == null || predefinedTrialFailed) return;
        if (!activePredefinedTrial.IsValid(out string error)) { FailPredefinedTrial(error); return; }
        stage = Stage.Command;
        main.Hide();
        PauseGestures(false, false);
        // Start opens normal speech/pointing input. Neither the expected toy nor an artificial wrong toy is sent
        // to the execution layer; the participant's command and existing perception resolve the actual task.
        Log("predefined_command_ready", "Waiting for the participant's command; no source override.");
        ShowHud();
        RefreshPredefinedDebug();
    }

    void ConnectPredefinedRunner()
    {
        RobotTaskRunner runner = vision != null ? vision.robotMove : null;
        if (runner == predefinedRunner) return;
        DisconnectPredefinedRunner();
        predefinedRunner = runner;
        if (runner == null) return;
        runner.TaskMilestoneReached += OnPredefinedMilestone;
    }

    void DisconnectPredefinedRunner()
    {
        if (predefinedRunner != null) predefinedRunner.TaskMilestoneReached -= OnPredefinedMilestone;
        predefinedRunner = null;
    }

    void ResetPredefinedRoom()
    {
        ClearPredefinedTrial();
        ResetToys();
    }

    void ClearPredefinedTrial()
    {
        ClearPredefinedHighlights();
        if (vision != null) vision.ClearPredefinedTrial();
        activePredefinedTrial = null;
        predefinedDebugPanel?.Hide();
        predefinedDebugText = null;
    }

    void ClearPredefinedHighlights()
    {
        predefinedHighlight?.Clear();
        predefinedDestinationHighlight?.Clear();
    }

    public void SuspendPredefinedHighlight()
    {
        predefinedHighlight?.Suspend();
        predefinedDestinationHighlight?.Suspend();
    }

    public void ResumePredefinedHighlight()
    {
        predefinedHighlight?.Resume();
        predefinedDestinationHighlight?.Resume();
    }

    void OnPredefinedMilestone(RobotTaskRunner.TaskMilestone milestone)
    {
        TrackTaskMilestone(milestone);
        if (!usePredefinedTasks || activePredefinedTrial == null || stage != Stage.Command || predefinedTrialFailed) return;
        bool target = milestone.source == activePredefinedTrial.TargetToy;
        switch (milestone.kind)
        {
            case RobotTaskRunner.MilestoneKind.MovementStarted:
                if (firstMovementTime < 0)
                {
                    firstMovementTime = milestone.timeSeconds;
                    Log("robot_first_movement", "source=" + (milestone.source != null ? milestone.source.name : "NA") +
                        "; destination=" + (milestone.destination != null ? milestone.destination.name : "NA"));
                }
                break;
            case RobotTaskRunner.MilestoneKind.SourceGrasped:
                if (target && targetGraspTime < 0) { targetGraspTime = milestone.timeSeconds; Log("target_toy_grasped", milestone.source.name); }
                break;
            case RobotTaskRunner.MilestoneKind.ObjectReleased:
                if (target && milestone.destination == activePredefinedTrial.DestinationBox && placementTime < 0)
                { placementTime = milestone.timeSeconds; Log("target_toy_placed", PredefinedDescription()); }
                break;
            case RobotTaskRunner.MilestoneKind.Failed:
                // A failed/cancelled attempt remains retryable through the original command flow.
                // Only invalid/missing predefined scene objects stop the trial itself.
                predefinedFailure = predefinedRunner.LastTaskError;
                predefinedProcessingCorrection = false;
                Log("robot_task_attempt_failed", predefinedFailure);
                break;
        }
        Debug.Log("[UserStudy] " + CurrentPredefinedTrialId + " " + milestone.kind + ": " +
            (milestone.source != null ? milestone.source.name : "NA") + " -> " +
            (milestone.destination != null ? milestone.destination.name : "NA"), this);
        RefreshPredefinedDebug();
    }

    void TrackPredefinedInteraction(string kind, string detail)
    {
        if (!usePredefinedTasks || activePredefinedTrial == null || stage != Stage.Command || predefinedTrialFailed) return;
        double now = Time.realtimeSinceStartupAsDouble;
        if (kind == "push_to_talk" && vision != null && vision.ListensNow && firstMovementTime >= 0)
            pendingCorrectionOnset = now;
        if (kind == "predefined_correction_received")
        {
            if (userCorrectionTime < 0) userCorrectionTime = pendingCorrectionOnset >= 0 ? pendingCorrectionOnset : now;
            if (correctionReceivedTime < 0) correctionReceivedTime = now;
            predefinedProcessingCorrection = true;
        }
        if (kind == "predefined_robot_acknowledgement" && acknowledgementTime < 0) acknowledgementTime = now;
        if (kind == "corrected" || kind == "predefined_correction_rejected" || kind == "correction_failed" || kind == "correction_unclear" ||
            kind == "no_change" || kind == "continued" || kind == "cancelled")
            predefinedProcessingCorrection = false;
        if (kind == "task_failed" || kind == "cannot_execute")
            predefinedFailure = detail;
        RefreshPredefinedDebug();
    }

    bool CanCompletePredefinedTrial()
    {
        if (!usePredefinedTasks) return true;
        bool valid = activePredefinedTrial != null && !predefinedTrialFailed && taskStarted;
        if (!valid) Log("predefined_completion_blocked", "No active successful task attempt is available.");
        return valid;
    }

    void CompletePredefinedTrial()
    {
        if (!usePredefinedTasks) return;
        trialCompletionTime = Time.realtimeSinceStartupAsDouble;
        if (vision != null && vision.TaskSource == activePredefinedTrial.TargetToy && vision.TaskDestination == activePredefinedTrial.DestinationBox)
        {
            bool inside = BoxPlacementGeometry.TryIsInside(activePredefinedTrial.TargetToy, activePredefinedTrial.DestinationBox, out string reason);
            predefinedPlacementVerified = inside ? "yes" : "no";
            Log("placement_verification", "inside=" + inside + (inside ? string.Empty : "; " + reason));
        }
        ClearPredefinedHighlights();
        predefinedDebugPanel?.Hide();
        Log("predefined_trial_completed", PredefinedDescription());
    }

    void FailPredefinedTrial(string reason)
    {
        if (predefinedTrialFailed) return;
        predefinedTrialFailed = true;
        ClearPredefinedHighlights();
        predefinedFailure = reason ?? "Unknown execution error.";
        Log("predefined_trial_failed", predefinedFailure);
        Debug.LogError("[UserStudy] " + CurrentPredefinedTrialId + ": " + predefinedFailure, this);
        if (vision != null) vision.AbortInteraction();
        stage = Stage.TrialReady;
        PauseGestures(true, false);
        if (!IsDebugMode)
            main.Show(Eye, hands, "Task stopped", "Please ask the researcher for assistance.");
        RefreshPredefinedDebug();
    }

    void UpdatePredefinedTrial()
    {
        if (!usePredefinedTasks && !CorrectionPracticeActive) { ClearPredefinedHighlights(); return; }
        predefinedHighlight?.Update();
        predefinedDestinationHighlight?.Update();
        if (!usePredefinedTasks || activePredefinedTrial == null) return;
        ConnectPredefinedRunner();
        if ((stage == Stage.Command || stage == Stage.TrialReady) && !predefinedTrialFailed &&
            !activePredefinedTrial.IsAlive(out string error)) FailPredefinedTrial(error);
        if (IsDebugMode) RefreshPredefinedDebug();
        else predefinedDebugPanel?.Hide();
    }

    void RefreshPredefinedDebug()
    {
        if (!IsDebugMode || activePredefinedTrial == null ||
            (stage != Stage.Command && stage != Stage.TrialReady && stage != Stage.CommandDone && stage != Stage.Break)) return;
        string text = PredefinedDescription() + "\nActual target: " + (predefinedRunner?.CurrentSource != null ? predefinedRunner.CurrentSource.name : "NA") +
            "\nState: " + CurrentPredefinedState + (string.IsNullOrEmpty(predefinedFailure) ? string.Empty : "\n" + predefinedFailure);
        if (predefinedDebugPanel == null)
        {
            predefinedDebugPanel = CreatePanel("Predefined Trial Debug", new Vector3(.48f, -.16f, .6f), 480f,
                new Vector2(1f, 0f), new Vector2(-20f, 20f), .9f);
            predefinedDebugPanel.Pressed += OnPredefinedDebugPressed;
        }
        if (predefinedDebugText == text && predefinedDebugPanel.Visible) return;
        predefinedDebugText = text;
        predefinedDebugPanel.Show(Eye, hands, "Trial debug", text,
            new StudyPanel.Button("Previous", "Previous trial (Page Up)", Key.PageUp),
            new StudyPanel.Button("Reset", "Restore current trial (Home)", Key.Home),
            new StudyPanel.Button("Next", "Next trial (Page Down)", Key.PageDown));
    }

    void OnPredefinedDebugPressed(int button)
    {
        if (!IsDebugMode || !usePredefinedTasks || predefinedTrials == null ||
            (stage != Stage.Command && stage != Stage.TrialReady && stage != Stage.CommandDone && stage != Stage.Break)) return;
        var trials = PredefinedTrialsFor(condition);
        if (trials == null || trials.Length == 0) return;
        int current = Array.IndexOf(trials, activePredefinedTrial);
        int next = current + (button == 0 ? -1 : button == 2 ? 1 : 0);
        next = (next + trials.Length) % trials.Length;
        Log("debug_trial_reset", "next=" + trials[next].Id);
        if (stage == Stage.Command || stage == Stage.TrialReady) WriteTrial("debug_reset");
        ClearPredefinedTrial();
        done[Index] = next;
        BeginCommand();
    }

    string PredefinedDescription() => activePredefinedTrial == null ? string.Empty :
        activePredefinedTrial.Id + ": Set=" + (string.IsNullOrEmpty(activePredefinedTrial.TaskSetId) ? "shared" : activePredefinedTrial.TaskSetId) +
        "; Assignment=" + predefinedTaskSetAssignment + "; Target=" + activePredefinedTrial.TargetPath +
        "; Box=" + activePredefinedTrial.DestinationPath;

    const string PredefinedEventHeader = ",trial_id,target_toy,wrong_toy,destination_box,trial_attempt,monotonic_s,trial_state,participant_number,latin_square_row,condition_order";
    const string PredefinedTrialHeader = ",trial_id,target_toy,wrong_toy,destination_box,trial_attempt,time_origin_utc," +
        "trial_start_s,robot_first_movement_s,wrong_toy_approach_s,wrong_toy_grasp_s,user_correction_s,correction_received_s," +
        "robot_acknowledgement_s,target_toy_grasp_s,placement_s,trial_completion_s,placement_verified,participant_number,latin_square_row,condition_order";

    void AppendPredefinedEventColumns(List<string> columns, bool inCommand)
    {
        bool active = usePredefinedTasks && activePredefinedTrial != null && inCommand;
        columns.Add(Csv(active ? activePredefinedTrial.Id : string.Empty));
        columns.Add(Csv(active ? activePredefinedTrial.TargetPath : string.Empty));
        columns.Add(string.Empty); // Legacy planned-Wrong column, unused by predefined tasks.
        columns.Add(Csv(active ? activePredefinedTrial.DestinationPath : string.Empty));
        columns.Add(active ? predefinedAttempt.ToString(CultureInfo.InvariantCulture) : string.Empty);
        columns.Add(Stamp(Time.realtimeSinceStartupAsDouble));
        columns.Add(Csv(active ? CurrentPredefinedState : string.Empty));
        columns.Add(LoggedParticipantNumber);
        columns.Add(LoggedLatinSquareRow);
        columns.Add(Csv(sessionConditionOrder));
    }

    string Stamp(double value) => value < 0 || !timelineStarted ? "NA" : (value - timelineSeconds).ToString("0.000000", CultureInfo.InvariantCulture);

    string PredefinedTrialColumns()
    {
        bool active = usePredefinedTasks && activePredefinedTrial != null;
        return "," + string.Join(",", new[] {
            Csv(active ? activePredefinedTrial.Id : string.Empty), Csv(active ? activePredefinedTrial.TargetPath : string.Empty),
            string.Empty, Csv(active ? activePredefinedTrial.DestinationPath : string.Empty),
            active ? predefinedAttempt.ToString(CultureInfo.InvariantCulture) : string.Empty,
            timelineUtc.ToString("yyyy-MM-ddTHH:mm:ss.ffffffZ", CultureInfo.InvariantCulture),
            active ? Stamp(trialStartTime) : "NA", active ? Stamp(firstMovementTime) : "NA",
            active ? Stamp(wrongApproachTime) : "NA", active ? Stamp(wrongGraspTime) : "NA",
            active ? Stamp(userCorrectionTime) : "NA", active ? Stamp(correctionReceivedTime) : "NA",
            active ? Stamp(acknowledgementTime) : "NA", active ? Stamp(targetGraspTime) : "NA",
            active ? Stamp(placementTime) : "NA", active ? Stamp(trialCompletionTime) : "NA", active ? predefinedPlacementVerified : "NA",
            LoggedParticipantNumber, LoggedLatinSquareRow, Csv(sessionConditionOrder) });
    }
}
