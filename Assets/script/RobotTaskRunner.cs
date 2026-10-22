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

    protected void Report(string status)
    {
        Debug.Log("[" + GetType().Name + "] " + status, this);
        try { TaskStatusChanged?.Invoke(status); }
        catch (Exception exception) { Debug.LogWarning("Robot feedback: " + exception.Message, this); }
    }
}
