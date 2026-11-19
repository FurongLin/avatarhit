using System;
using UnityEngine;

// Shared task contract for every body SceneVision can command (ground robot, drone, ...).
public abstract class RobotTaskRunner : MonoBehaviour
{
    public enum MilestoneKind
    {
        MovementStarted, SourceApproached, SourceGrasped, PlacementStarted, ObjectReleased,
        WaitingForCorrection, Completed, Failed
    }

    public readonly struct TaskMilestone
    {
        public readonly MilestoneKind kind;
        public readonly Transform source, destination;
        // Monotonic real time: unaffected by timeScale or wall-clock adjustments.
        public readonly double timeSeconds;

        public TaskMilestone(MilestoneKind kind, Transform source, Transform destination, double timeSeconds)
        {
            this.kind = kind;
            this.source = source;
            this.destination = destination;
            this.timeSeconds = timeSeconds;
        }
    }

    public Transform player;

    public abstract bool IsBusy { get; }
    public string LastTaskError { get; protected set; } = string.Empty;
    public event Action<string> TaskStatusChanged;
    public event Action<TaskMilestone> TaskMilestoneReached;
    public virtual Transform CurrentSource => null;
    public virtual Transform CurrentDestination => null;
    public virtual string CurrentPhase => IsBusy ? "Working" : "Waiting";

    public abstract bool TryStartTask(Transform target, Transform place, Vector3 surfacePoint);
    public abstract void CancelTask(string reason = "Task cancelled.");

    // Temporary eye contact during clarification questions.
    public virtual void SetHeadAttentionTarget(Transform target) { }
    public virtual void ClearHeadAttentionTarget(Transform target) { }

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

    // An optional, one-task study gate. It holds the first wrong toy after a normal grasp without triggering
    // the condition's listening pause, turning to the user, or acknowledgement. Only an accepted correction releases it.
    public virtual bool IsWaitingForPredefinedCorrection => false;
    public virtual bool IsPredefinedCorrectionHoldActive => false;
    public virtual void ConfigureCorrectionHold(Transform firstSource) { }
    public virtual void ReleaseCorrectionHold() { }
    public virtual void ClearCorrectionHold() { }

    protected void ReportMilestone(MilestoneKind kind, Transform source, Transform destination)
    {
        var milestone = new TaskMilestone(kind, source, destination, Time.realtimeSinceStartupAsDouble);
        try { TaskMilestoneReached?.Invoke(milestone); }
        catch (Exception exception) { Debug.LogWarning("Robot milestone: " + exception.Message, this); }
    }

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
