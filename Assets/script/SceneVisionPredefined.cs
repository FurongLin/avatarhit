using UnityEngine;

// Predefined references describe the participant's task and support logging. They are never model hints or
// replacements for the source/destination resolved from the participant's normal speech and pointing.
public partial class SceneVision
{
    Transform predefinedTargetToy, predefinedDestinationBox;
    bool predefinedTrialConfigured, predefinedFirstAttemptStarted, predefinedCorrectionAccepted;

    public bool PredefinedTrialActive => predefinedTrialConfigured;
    public bool PredefinedFirstAttemptStarted => predefinedFirstAttemptStarted;
    public bool PredefinedCorrectionAccepted => predefinedCorrectionAccepted;
    public Transform PredefinedTargetToy => predefinedTargetToy;
    public Transform PredefinedDestinationBox => predefinedDestinationBox;
    public string LastPredefinedError { get; private set; } = string.Empty;

    // Call after BeginTrial. This registers expected results only; starting a trial does not start a robot task.
    public bool ConfigurePredefinedTrial(Transform target, Transform box)
    {
        ResolveDrone();
        if (robotMove != null && robotMove.IsBusy)
        {
            LastPredefinedError = "Cancel the running robot task before configuring another predefined trial.";
            return false;
        }
        ClearPredefinedTrial();
        if (!ValidatePredefinedReferences(target, box, out string reason))
        {
            LastPredefinedError = reason;
            LogInteraction("predefined_configuration_invalid", reason);
            return false;
        }
        predefinedTargetToy = target;
        predefinedDestinationBox = box;
        predefinedTrialConfigured = true;
        // Predefined tasks use normal perception and input, without a scripted initial mistake.
        plannedToy = plannedBox = null;
        LogInteraction("predefined_trial_configured", "target=" + target.name + "; destination=" + box.name +
            "; selection=participant-input");
        return true;
    }

    public void ClearPredefinedTrial()
    {
        predefinedTargetToy = predefinedDestinationBox = null;
        predefinedTrialConfigured = predefinedFirstAttemptStarted = predefinedCorrectionAccepted = false;
        LastPredefinedError = string.Empty;
    }

    bool ValidatePredefinedReferences(Transform target, Transform box, out string reason)
    {
        reason = string.Empty;
        if (robotMove == null || !robotMove.isActiveAndEnabled)
            reason = "No active robot is available for the predefined trial.";
        else if (target == null || box == null)
            reason = "The predefined target toy and destination box are both required.";
        else if (target.gameObject.scene != gameObject.scene || box.gameObject.scene != gameObject.scene ||
            !target.gameObject.activeInHierarchy || !box.gameObject.activeInHierarchy)
            reason = "A predefined object is missing or inactive in the current scene.";
        else if (!IsPredefinedPickable(target))
            reason = "The predefined toy must be a movable Rigidbody root with an enabled physical collider.";
        else if (target == box || box.IsChildOf(target) || !TryBoxFloor(box, target, out _))
            reason = "The predefined destination has no usable box floor.";
        return reason.Length == 0;
    }

    static bool IsPredefinedPickable(Transform toy)
    {
        Rigidbody body = toy.GetComponent<Rigidbody>();
        if (body == null || body.isKinematic)
            return false;
        foreach (Collider part in toy.GetComponentsInChildren<Collider>())
            if (part.enabled && !part.isTrigger && part.attachedRigidbody == body)
                return true;
        return false;
    }

    void RecordPredefinedTaskStarted(Transform source, Transform destination)
    {
        if (!PredefinedTrialActive || predefinedFirstAttemptStarted)
            return;
        predefinedFirstAttemptStarted = true;
        LogInteraction("predefined_first_selection", "actual=" + NameOf(source) + "; destination=" + NameOf(destination) +
            "; selection=participant-input");
    }

    void AcceptPredefinedCorrection()
    {
        if (!PredefinedTrialActive)
            return;
        LastPredefinedError = string.Empty;
        if (!predefinedCorrectionAccepted)
        {
            predefinedCorrectionAccepted = true;
            LogInteraction("predefined_correction_accepted", "actual=" + NameOf(taskSource) +
                "; destination=" + NameOf(taskDestination));
        }
    }

    void SayCorrectionFeedback(string title, string detail = null, string hint = null)
    {
        Say(title, detail, hint);
        RecordPredefinedAcknowledgement(title);
    }

    void FlashCorrectionFeedback(string title, float seconds = 2.5f)
    {
        Flash(title, seconds);
        RecordPredefinedAcknowledgement(title);
    }

    void RecordPredefinedAcknowledgement(string feedback)
    {
        if (PredefinedTrialActive && !SilentExecution && robotMove != null && dialog != null)
            LogInteraction("predefined_robot_acknowledgement", feedback);
    }
}
