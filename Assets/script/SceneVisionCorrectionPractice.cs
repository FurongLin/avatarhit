using UnityEngine;

// A disclosed demonstration task for correction practice. The intended/correct box remains in UserStudy;
// this API receives only the toy and the initial demonstration destination, never the expected answer.
public partial class SceneVision
{
    public bool TryStartCorrectionPractice(Transform toy, Transform initialBox, out string reason)
    {
        reason = null;
        if (Corrections != CorrectionMode.AfterTask && Corrections != CorrectionMode.WhileWorking &&
            Corrections != CorrectionMode.StopToListen)
        {
            reason = "Choose a correction condition before starting its practice.";
            return false;
        }
        ResolveDrone();
        if (robotMove != null && robotMove.IsBusy)
        {
            reason = "Finish or cancel the running robot task before starting correction practice.";
            return false;
        }
        if (isProcessing)
        {
            reason = "Wait for the current input to finish before starting correction practice.";
            return false;
        }
        if (!ValidatePredefinedReferences(toy, initialBox, out reason))
            return false;
        if (!TryBoxFloor(initialBox, toy, out RaycastHit floor))
        {
            reason = "The practice destination has no usable box floor.";
            return false;
        }

        // Discard a previous demonstration/review without treating it as a formal failed command.
        AbortInteraction();
        BeginTrial(null, null);
        ClearCorrectionPracticeContext();
        objectLabel = FriendlyName(toy);
        objectHitName = toy.name;
        destinationLabel = FriendlyName(initialBox);
        destinationHitName = initialBox.name;
        // StartTask remembers the actual task and the toy's rest pose, so normal spoken corrections,
        // returns, late corrections and AfterTask review all use their existing execution paths.
        if (StartTask(toy, initialBox, floor.point, out reason))
        {
            LogInteraction("correction_practice_started", "toy=" + toy.name + "; initial_destination=" + initialBox.name);
            return true;
        }

        AbortInteraction();
        BeginTrial(null, null);
        ClearCorrectionPracticeContext();
        return false;
    }

    void ClearCorrectionPracticeContext()
    {
        taskSource = taskDestination = null;
        taskPlacePoint = Vector3.zero;
        taskCommand = taskHistory = string.Empty;
        taskConversation.Clear();
        currentCommand = string.Empty;
        objectLabel = objectHitName = destinationLabel = destinationHitName = string.Empty;
        activeObjectDescription = activeDestinationDescription = NotSelected;
    }
}
