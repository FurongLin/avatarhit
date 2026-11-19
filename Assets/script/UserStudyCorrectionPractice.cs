using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

// A separate, disclosed rehearsal before each condition's formal trials. Only its initial demonstration task is scripted;
// corrections still use normal speech/pointing and perception. The expected destination never enters SceneVision.
public partial class UserStudy
{
    [Serializable]
    sealed class CorrectionPracticeConfiguration
    {
        public string targetToyPath, initialBoxPath, targetBoxPath;
    }

    readonly HashSet<Condition> correctionPracticeConditions = new HashSet<Condition>();
    Transform correctionPracticeToy, correctionPracticeInitialBox, correctionPracticeTargetBox;
    bool correctionPracticeChanged, correctionPracticePassed, correctionPracticeResultPending;
    string correctionPracticeResultDetail;
    int correctionPracticeAttempt;

    bool CorrectionPracticeActive => stage == Stage.CorrectionPracticeIntro || stage == Stage.CorrectionPractice ||
        stage == Stage.CorrectionPracticeDone;

    bool NeedsCorrectionPractice => !IsDebugMode && IsCorrection(condition) && !correctionPracticeConditions.Contains(condition);

    void BeginExperimentConditions()
    {
        ResetCorrectionPractice();
        Log("experiment_start", "Operation instructions completed; practise each condition before its formal tasks.");
        Choose(experimentOrder[0]);
    }

    void BeginConditionAfterIntroduction()
    {
        if (!NeedsCorrectionPractice)
        {
            BeginCommand();
            return;
        }
        stage = Stage.CorrectionPracticeIntro;
        ResetCorrectionPractice(false);
        taskTraceOpen = false;
        Log("practice_condition_start", "condition=" + Names[Index] + "; correction practice before this condition's formal tasks.");
        ShowCorrectionPracticeIntro();
    }

    void ResetCorrectionPractice(bool clearCompletedConditions = true)
    {
        vision?.AbortInteraction();
        voice?.DiscardStudySpeech();
        if (clearCompletedConditions) correctionPracticeConditions.Clear();
        correctionPracticeAttempt = 0;
        correctionPracticeToy = correctionPracticeInitialBox = correctionPracticeTargetBox = null;
        correctionPracticeChanged = correctionPracticePassed = correctionPracticeResultPending = false;
        correctionPracticeResultDetail = string.Empty;
    }

    bool ResolveCorrectionPractice(out string error)
    {
        error = null;
        var asset = Resources.Load<TextAsset>("CorrectionPractice");
        CorrectionPracticeConfiguration configuration;
        try { configuration = asset != null ? JsonUtility.FromJson<CorrectionPracticeConfiguration>(asset.text) : null; }
        catch (Exception exception)
        { error = "Cannot read correction practice configuration: " + exception.Message; return false; }
        if (configuration == null)
        { error = "The correction practice configuration is missing."; return false; }
        correctionPracticeToy = FindCorrectionPracticeObject(configuration.targetToyPath);
        correctionPracticeInitialBox = FindCorrectionPracticeObject(configuration.initialBoxPath);
        correctionPracticeTargetBox = FindCorrectionPracticeObject(configuration.targetBoxPath);
        if (!correctionPracticeToy || !correctionPracticeInitialBox || !correctionPracticeTargetBox ||
            correctionPracticeInitialBox == correctionPracticeTargetBox)
        { error = "Practice requires a toy and two distinct boxes in the current scene."; return false; }
        Rigidbody body = correctionPracticeToy.GetComponent<Rigidbody>();
        if (!body || body.isKinematic || !OwnsToyCollider(body))
        { error = "The practice toy must be movable."; return false; }
        if (predefinedTrials != null)
            foreach (var trial in predefinedTrials)
                if (trial.TargetToy == correctionPracticeToy)
                { error = "Practice must use a toy outside the formal task list."; return false; }
        if (!BoxPlacementGeometry.TryGetInterior(correctionPracticeInitialBox, out _, out _) ||
            !BoxPlacementGeometry.TryGetInterior(correctionPracticeTargetBox, out _, out _))
        { error = "The practice boxes need usable interiors."; return false; }
        return true;
    }

    Transform FindCorrectionPracticeObject(string path)
    {
        GameObject value = string.IsNullOrWhiteSpace(path) ? null : GameObject.Find(path);
        return value && value.scene == gameObject.scene ? value.transform : null;
    }

    void ShowCorrectionPracticeIntro()
    {
        stage = Stage.CorrectionPracticeIntro;
        reviewing = false;
        PauseGestures(true, false);
        ClearPredefinedTrial();
        ResetToys();
        voice?.DiscardStudySpeech();
        if (!ResolveCorrectionPractice(out string error))
        { ShowCorrectionPracticeUnavailable(error); return; }
        vision.Corrections = CorrectionsOf(condition);
        voice?.SetCommandInput(InputOf(condition));
        ApplyPointing();
        ApplyStrategies();
        ShowCorrectionPracticeHighlights();
        string text = "Practice only: not part of the 15 study tasks.\n" +
            "The drone will head for " + PracticeBoxName(correctionPracticeInitialBox) +
            ". Correct it to the marked " + PracticeBoxName(correctionPracticeTargetBox) + ".\n\n" + CorrectionPracticeControls();
        main.Show(Eye, hands, "Practice: " + DisplayName(condition), text,
            new StudyPanel.Button("Start practice", "The drone starts moving (F6)", Key.F6));
        ShowHud();
        Log("practice_instructions", "condition=" + Names[Index] + "; " + CorrectionPracticePrompt());
    }

    static string PracticeBoxName(Transform box) => box ? "box " + box.name.Substring(box.name.LastIndexOf('_') + 1).TrimStart('0') : "the marked box";

    string CorrectionPracticeControls()
    {
        string words = "\"No, " + PracticeBoxName(correctionPracticeTargetBox) + "\"";
        if (condition == Condition.PostHoc)
            return "Wait until it finishes. Hold a trigger, say " + words + ", then release.\n" +
                "After the corrected move, say \"yes\" or press Right.";
        if (condition == Condition.DuringNoFeedback)
            return "While it moves, hold a trigger, say " + words + ", then release.\n" +
                "It keeps moving and does not reply.";
        return "Hold a trigger to stop the drone.\nSay " + words + ", then release to continue.";
    }

    string CorrectionPracticePrompt() => DisplayName(condition) + "\nTarget toy: " +
        (correctionPracticeToy ? correctionPracticeToy.name : "unavailable") + "\nPractice goal: " +
        PracticeBoxName(correctionPracticeTargetBox) + ".";

    void ShowCorrectionPracticeHighlights()
    {
        if (predefinedHighlight == null) predefinedHighlight = new PredefinedTaskHighlight();
        if (predefinedDestinationHighlight == null)
            predefinedDestinationHighlight = new PredefinedTaskHighlight(PredefinedTaskHighlight.Kind.DestinationBox);
        predefinedHighlight.SetTarget(correctionPracticeToy);
        predefinedDestinationHighlight.SetTarget(correctionPracticeTargetBox);
    }

    void BeginCorrectionPractice()
    {
        // Cancel/reset callbacks cannot end a practice that has not started yet.
        stage = Stage.CorrectionPracticeIntro;
        ResetToys();
        voice?.DiscardStudySpeech();
        if (!ResolveCorrectionPractice(out string error))
        { ShowCorrectionPracticeUnavailable(error); return; }
        ShowCorrectionPracticeHighlights();
        correctionPracticeAttempt++;
        correctionPracticeChanged = correctionPracticePassed = correctionPracticeResultPending = false;
        stage = Stage.CorrectionPractice;
        main.Hide();
        PauseGestures(false, false);
        Log("practice_start", "condition=" + Names[Index] + "; attempt=" + correctionPracticeAttempt +
            "; " + CorrectionPracticePrompt() + "; scripted_initial_destination=" + PracticeBoxName(correctionPracticeInitialBox));
        if (!vision.TryStartCorrectionPractice(correctionPracticeToy, correctionPracticeInitialBox, out error))
            QueueCorrectionPracticeResult(false, error);
        ShowHud();
    }

    void TrackCorrectionPracticeInteraction(string kind, string detail)
    {
        if (stage == Stage.CorrectionPractice)
        {
            if (kind == "corrected") correctionPracticeChanged = true;
            if (kind == "cancelled") QueueCorrectionPracticeResult(false, "The practice was cancelled.");
        }
        Log(kind.StartsWith("practice_", StringComparison.Ordinal) ? kind : "practice_" + kind, detail);
    }

    void OnCorrectionPracticeFinished(bool succeeded, string detail)
    {
        if (succeeded && condition == Condition.PostHoc) return; // Practice the result check as well.
        QueueCorrectionPracticeResult(succeeded, detail);
    }

    void QueueCorrectionPracticeResult(bool succeeded, string detail)
    {
        if (stage != Stage.CorrectionPractice || correctionPracticeResultPending) return;
        correctionPracticePassed = succeeded && correctionPracticeChanged && vision != null &&
            vision.TaskSource == correctionPracticeToy && vision.TaskDestination == correctionPracticeTargetBox;
        correctionPracticeResultDetail = detail;
        correctionPracticeResultPending = true;
    }

    void UpdateCorrectionPractice()
    {
        if (stage != Stage.CorrectionPractice || !correctionPracticeResultPending) return;
        // Defer cleanup until the execution/confirmation callback has fully returned.
        stage = Stage.CorrectionPracticeDone;
        correctionPracticeResultPending = false;
        reviewing = false;
        PauseGestures(true, false);
        vision?.AbortInteraction();
        voice?.DiscardStudySpeech();
        ClearPredefinedHighlights();
        Log(correctionPracticePassed ? "practice_completed" : "practice_retry_needed",
            "condition=" + Names[Index] + "; attempt=" + correctionPracticeAttempt + "; " + correctionPracticeResultDetail);
        main.Show(Eye, hands, correctionPracticePassed ? "Practice complete" : "Try the practice again",
            correctionPracticePassed ? "You corrected the drone to the marked box. This practice is not part of your study results."
                : "Try again: correct the drone to " + PracticeBoxName(correctionPracticeTargetBox) + ".\n\n" +
                    CorrectionPracticeControls() + "\n\nAsk the researcher if you need help.",
            new StudyPanel.Button(correctionPracticePassed ? "Continue" : "Practice again",
                correctionPracticePassed ? "Start this condition's study tasks (F6)" : "Read the instructions and retry this practice (F6)", Key.F6));
        ShowHud();
    }

    void ShowCorrectionPracticeUnavailable(string error)
    {
        correctionPracticePassed = false;
        stage = Stage.CorrectionPracticeDone;
        PauseGestures(true, false);
        Log("practice_configuration_invalid", error);
        main.Show(Eye, hands, "Practice unavailable", "Please ask the researcher to check the practice setup.",
            new StudyPanel.Button("Retry", "Check the practice setup again (F6)", Key.F6));
        ShowHud();
    }

    void ContinueCorrectionPractice()
    {
        if (!correctionPracticePassed) { ShowCorrectionPracticeIntro(); return; }
        correctionPracticeConditions.Add(condition);
        Log("practice_condition_completed", "condition=" + Names[Index] + "; next: this condition's formal tasks; no formal trials recorded by practice.");
        ResetCorrectionPractice(false);
        BeginCommand();
    }
}
