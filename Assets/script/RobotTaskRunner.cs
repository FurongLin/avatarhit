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
