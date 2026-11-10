using System;
using UnityEngine;

// Shared task contract for every body SceneVision can command (ground robot, drone, ...).
public abstract class RobotTaskRunner : MonoBehaviour
{
    public Transform player;

    public abstract bool IsBusy { get; }
    public string LastTaskError { get; protected set; } = string.Empty;
    public event Action<string> TaskStatusChanged;

    public abstract bool TryStartTask(Transform target, Transform place, Vector3 surfacePoint);
    public abstract void CancelTask(string reason = "Task cancelled.");

    // Temporary eye contact during clarification questions.
    public virtual void SetHeadAttentionTarget(Transform target) { }
    public virtual void ClearHeadAttentionTarget(Transform target) { }

    // Pointing at a candidate without picking it up, to ask "is it this one?". Not a task: IsBusy stays false.
    public virtual bool TryShowTarget(Transform target) => false;
    public virtual bool IsShowingTarget => false;
    public virtual void StopShowing() { }

    // A running task the user stopped (e.g. by staring at the robot) waits here until resumed or cancelled.
    public event Action CorrectionRequested;
    public virtual bool IsAwaitingCorrection => false;
    public virtual bool TryResumeTask() => false;
    // Stops a running task the same way on request (e.g. a raised palm); false when there is nothing left to stop.
    public virtual bool TryPauseForCorrection(string status) => false;
    // Whether a stare at the robot stops its task (off in the correction study, where only the trigger does).
    public bool StopsOnStare { get; set; } = true;
    // Off: after putting the object down the robot finishes at once, without rising and turning to the user, because
    // another task follows straight away.
    public bool WaitsAfterTask { get; set; } = true;

    // Corrections of a running task without stopping it. A new place for the object (a running or paused task; false
    // once it has let go of the object), or a new object (only before it holds one). The paused task resumes with them.
    public virtual bool TryChangeDestination(Transform place, Vector3 surfacePoint) => false;
    public virtual bool TryChangeSource(Transform target) => false;
    // The running task's object is in the claw / has been put down.
    public virtual bool HoldsObject => false;
    public virtual bool HasLetGo => false;

    protected void Report(string status)
    {
        Debug.Log("[" + GetType().Name + "] " + status, this);
        try { TaskStatusChanged?.Invoke(status); }
        catch (Exception exception) { Debug.LogWarning("Robot feedback: " + exception.Message, this); }
    }

    protected void RequestCorrection()
    {
        try { CorrectionRequested?.Invoke(); }
        catch (Exception exception) { Debug.LogWarning("Robot correction: " + exception.Message, this); }
    }
}
