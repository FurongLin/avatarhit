using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

// Voice-task backend for ClawDrone: fly above the toy, lower the claw on the winch,
// close the fingers until they touch the visible mesh, carry it and lower it onto the destination,
// then hover there facing the user until the next command. A stare at the drone (or a palm raised toward it) before
// it puts the toy down stops it and asks what is wrong.
// A running task can also be corrected on the way, without stopping: another place for the toy until it lets go of it,
// another toy until it holds one (TryChangeDestination, TryChangeSource).
[DefaultExecutionOrder(100), DisallowMultipleComponent]
public class DroneMove : RobotTaskRunner
{
    public ClawDrone drone;

    [Header("Altitude")]
    [Tooltip("Minimum task flight and hovering height above the room floor. The winch handles picking and placing below it.")]
    public float cruiseHeight = 1.8f;
    [Tooltip("Before flying level, climb at least this far above the target; from higher up the drone flies level " +
        "(higher only when something is in the way).")]
    public float climbMargin = .4f;
    [Tooltip("Gap kept between the drone body and the ceiling.")]
    public float ceilingMargin = .15f;
    [Tooltip("Gap between the body underside and the top of the toy while lowering the claw.")]
    public float hoverClearance = .3f;
    [Tooltip("Gap between a carried toy and the destination before the winch lowers it.")]
    public float carryClearance = .2f;

    [Header("Grasp")]
    [Tooltip("Distance from a visible fingertip to the toy mesh that counts as contact, in metres.")]
    [Range(.003f, .03f)] public float fingerContactTolerance = .012f;
    public float placementClearance = .01f;
    public int maxGraspAttempts = 3;

    [Header("Timing")]
    public float stateTimeout = 25f;
    public float taskTimeout = 150f;

    [Header("After a task")]
    [Tooltip("Off: rise to cruise height where the task ended and wait there facing the user. On: fly back to the start position.")]
    public bool returnHomeAfterTask;

    [Header("Gaze correction")]
    [Tooltip("Staring at the drone this long during a task, until it starts to let go of the object, stops it and asks what is wrong. 0 turns it off.")]
    public float gazeDwellSeconds = 2f;
    [Tooltip("Head-gaze tolerance around the drone's outline, in degrees. Quest 3 has no eye tracking, so gaze is the head direction.")]
    public float gazeToleranceDegrees = 6f;
    [Tooltip("Show a filling \"Stop?\" meter above the drone while the user stares at it.")]
    public bool showGazeMeter = true;

    [Header("Manual flight (when idle)")]
    [Tooltip("I/K forward/back, J/L turn, U/O up/down, R/F lower/raise claw, G grab/release.")]
    public bool manualControl = true;

    const float DownwardTipFraction = .25f, WaypointTolerance = .03f, SameWaypoint = .05f, SourceMovedDistance = .12f;
    const float ManualTurnSpeed = 90f, ShortHop = .3f;
    // Glances away shorter than GazeGrace keep the stare; looking away for GazeRearm lets a new stare count.
    const float GazeGrace = .3f, GazeRearm = .5f, GazeMeterDelay = .5f;

    public override bool IsBusy => state != State.Idle;
    public override bool IsAwaitingCorrection => state == State.AwaitingCorrection;
    public override bool HoldsObject => IsBusy && grabbed;
    public override bool HasLetGo => IsBusy && released;
    public override Transform CurrentSource => source;
    public override Transform CurrentDestination => destination;
    public override bool IsWaitingForPredefinedCorrection => correctionHoldArmed && correctionHoldReached;
    public override bool IsPredefinedCorrectionHoldActive => correctionHoldArmed || nextCorrectionHoldSource != null;
    public override string CurrentPhase => state switch
    {
        State.Idle => completed ? "Completed" : string.IsNullOrEmpty(LastTaskError) ? "Waiting" : "Failed",
        State.FlyToSource => "Moving to Source",
        State.LowerClaw => "Approaching",
        State.CloseClaw => "Grasping",
        State.RaiseClaw or State.FlyToDestination => "Carrying",
        State.LowerToPlace or State.OpenClaw or State.RetractClaw => "Placing",
        State.AwaitingCorrection or State.HoldingForCorrection => "Waiting for User Correction",
        _ => "Finishing"
    };

    enum State { Idle, FlyToSource, LowerClaw, CloseClaw, RaiseClaw, FlyToDestination, LowerToPlace, OpenClaw, RetractClaw, RiseToWait, ReturnHome, AwaitingCorrection, HoldingForCorrection }
    State state;
    Transform source, destination, originalParent;
    Rigidbody body;
    RobotGraspGeometry graspGeometry;
    Vector3 originalScale, surfacePoint, homePosition, sourceCentre, placeHub;
    readonly List<Vector3> route = new List<Vector3>();
    Collider lastBlocker;
    bool grabbed, originalGravity, originalKinematic, released, planningRetractedClaw, droppingAtDestination;
    float startedAt, stateStartedAt, floorY, ceilingY, hubTargetY;
    int attempts, contactFrames;
    Transform nextCorrectionHoldSource;
    bool correctionHoldArmed, correctionHoldReached, movementReported, placementReported, completed;
    float holdStartedAt = -1f;
    Vector3 movementOrigin, clawMovementOrigin;

    // Gaze correction.
    float gazeTime, gazeAway, pausedAt;
    bool gazeArmed;
    DroneDialogUI dialog;

    // Manual grab is independent of voice tasks.
    Rigidbody manualBody;
    Transform manualParent;
    bool manualGravity, manualKinematic, manualMoving;

    void Awake()
    {
        if (!drone) drone = GetComponent<ClawDrone>();
        dialog = GetComponent<DroneDialogUI>();
        if (!dialog) dialog = gameObject.AddComponent<DroneDialogUI>();
        homePosition = transform.position;
        MeasureRoom();
    }

    // Finds the scene's drone and adds the task components to a generated drone that lacks them,
    // so voice tasks work even if Connect Drone to Voice Tasks was never run or the scene was not saved.
    public static DroneMove FindInScene(Transform player)
    {
        DroneMove mover = FindFirstObjectByType<DroneMove>();
        if (!mover)
        {
            ClawDrone existing = FindFirstObjectByType<ClawDrone>();
            GameObject root = existing ? existing.gameObject : null;
            if (!root)
                foreach (Transform candidate in FindObjectsByType<Transform>(FindObjectsSortMode.None))
                    if (candidate.Find("DroneBody") && candidate.Find("ClawHub")) { root = candidate.gameObject; break; }
            if (!root) return null;
            if (!root.GetComponent<ClawDrone>()) root.AddComponent<ClawDrone>();
            mover = root.AddComponent<DroneMove>();
            Debug.Log("[DroneMove] Attached drone task components to " + root.name + " at runtime.", root);
        }
        if (!mover.drone) mover.drone = mover.GetComponent<ClawDrone>();
        if (player)
        {
            if (!mover.player) mover.player = player;
            if (mover.drone && !mover.drone.user) mover.drone.user = player;
        }
        return mover;
    }

    void MeasureRoom()
    {
        // A toy or a box under the drone is not the room floor. Returning a toy from a box
        // must use the same flight altitude as the original trip.
        if (!TryRoomPlane("Floor", true, out floorY))
        {
            floorY = homePosition.y - 1.5f;
            float lowest = float.PositiveInfinity;
            foreach (RaycastHit hit in Physics.RaycastAll(transform.position, Vector3.down, 20f, ~0, QueryTriggerInteraction.Ignore))
                if (!IgnoredCollider(hit.collider) && !hit.rigidbody && hit.normal.y > .5f && hit.point.y < lowest)
                { lowest = hit.point.y; floorY = lowest; }
        }
        // No ceiling collider: assume a 3 m room. Not 3 m above the drone, or each climb raises the limit further
        // and it ends up above a ceiling that is only drawn.
        if (TryRoomPlane("Ceiling", false, out ceilingY)) return;
        if (RaycastIgnoringSelf(transform.position + Vector3.up * .5f, Vector3.up, 20f, out RaycastHit ceiling))
            ceilingY = ceiling.point.y;
        else ceilingY = floorY + 3f;
    }

    bool TryRoomPlane(string planeName, bool upperFace, out float height)
    {
        height = 0f; float largest = 0f;
        foreach (Collider shape in FindObjectsByType<Collider>(FindObjectsSortMode.None))
        {
            if (!shape.enabled || shape.isTrigger || shape.gameObject.scene != gameObject.scene ||
                shape.name != planeName || shape.attachedRigidbody) continue;
            Bounds bounds = shape.bounds;
            float area = bounds.size.x * bounds.size.z;
            if (area <= largest) continue;
            largest = area; height = upperFace ? bounds.max.y : bounds.min.y;
        }
        return largest > 0f;
    }

    float MaxAltitude => ceilingY - ceilingMargin - (drone.bodyCenter.y + drone.bodyHalfExtents.y);
    float CruiseAltitude => Mathf.Min(floorY + cruiseHeight, MaxAltitude);

    public override bool TryStartTask(Transform target, Transform place, Vector3 point)
    {
        if (IsBusy) return Reject("A drone task is already running.");
        if (!Ready(out string reason)) return Reject(reason);
        if (!target || !place || !Finite(point)) return Reject("Source or destination point is invalid.");
        Rigidbody candidate = target.GetComponentInParent<Rigidbody>();
        if (!candidate || candidate.isKinematic)
            return Reject("Source is not pickable (requires a non-kinematic Rigidbody).");
        target = candidate.transform;
        if (nextCorrectionHoldSource && target != nextCorrectionHoldSource)
            return Reject("The first task must use the configured wrong toy: " + nextCorrectionHoldSource.name + ".");
        if (!target.gameObject.activeInHierarchy || !place.gameObject.activeInHierarchy)
            return Reject("Source or destination is inactive.");
        if (target == transform || target.IsChildOf(transform) || transform.IsChildOf(target) ||
            place == target || place.IsChildOf(target))
            return Reject("Source belongs to the drone or contains the destination.");
        ReleaseManualGrab();
        // People often look at the drone while giving the command: a stare counts only after looking away once.
        ResetGaze(); gazeArmed = false;
        source = target; destination = place; body = candidate; surfacePoint = point;
        graspGeometry?.Dispose();
        graspGeometry = new RobotGraspGeometry(source, body);
        if (!graspGeometry.IsUsable)
        {
            reason = graspGeometry.Error;
            DiscardSource();
            return Reject(reason);
        }
        originalParent = source.parent; originalScale = source.localScale;
        originalGravity = body.useGravity; originalKinematic = body.isKinematic;
        grabbed = false; released = false; droppingAtDestination = false; attempts = 0;
        startedAt = Time.time; LastTaskError = string.Empty;
        MeasureRoom();
        if (!PlanToSource(out reason)) { DiscardSource(); return Reject(reason); }
        correctionHoldArmed = nextCorrectionHoldSource == source;
        nextCorrectionHoldSource = null;
        correctionHoldReached = movementReported = placementReported = completed = false;
        holdStartedAt = -1f;
        movementOrigin = transform.position; clawMovementOrigin = drone.clawHub.position;
        SetState(State.FlyToSource, "Flying to object");
        return true;
    }

    void Update()
    {
        if (dialog && !dialog.viewer && drone) dialog.viewer = drone.user ? drone.user : player;
        if (!IsBusy) { if (manualControl) ManualFlight(); return; }
        if (!Ready(out string reason)) { CancelTask(reason); return; }
        if (!released && (!source || !destination)) { CancelTask("Source or destination was removed."); return; }
        if (!movementReported && ((transform.position - movementOrigin).sqrMagnitude > .000001f ||
            (drone.clawHub.position - clawMovementOrigin).sqrMagnitude > .000001f))
        {
            movementReported = true;
            ReportMilestone(MilestoneKind.MovementStarted, source, destination);
        }
        // Waiting for the user's correction has no time limit.
        if (state == State.AwaitingCorrection || state == State.HoldingForCorrection) return;
        if (Time.time - startedAt > Mathf.Max(1f, taskTimeout)) { CancelTask("Drone task timed out."); return; }
        if (Time.time - stateStartedAt > Mathf.Max(1f, stateTimeout)) { CancelTask("Drone stalled during " + state + "."); return; }
        if (StaredAt()) { PauseForCorrection(); return; }

        switch (state)
        {
            case State.FlyToSource: UpdateFlyToSource(); break;
            case State.LowerClaw: UpdateLowerClaw(); break;
            case State.CloseClaw: UpdateCloseClaw(); break;
            case State.RaiseClaw: UpdateRaiseClaw(); break;
            case State.FlyToDestination: UpdateFlyToDestination(); break;
            case State.LowerToPlace: UpdateLowerToPlace(); break;
            case State.OpenClaw: UpdateOpenClaw(); break;
            case State.RetractClaw: UpdateRetractClaw(); break;
            case State.RiseToWait:
            case State.ReturnHome: if (FollowRoute()) Finish(); break;
        }
    }

    // ---------- Pick ----------

    bool PlanToSource(out string reason)
    {
        Bounds bounds = graspGeometry.Bounds;
        sourceCentre = bounds.center;
        float tipY = Mathf.Min(bounds.center.y, bounds.min.y + Mathf.Max(.02f, bounds.size.y * DownwardTipFraction));
        hubTargetY = Mathf.Max(bounds.max.y + .03f, tipY + drone.ClawTipDepth);
        float hubOffset = drone.WinchHeight - drone.minCableLength;
        float desired = Mathf.Max(bounds.max.y + hoverClearance - (drone.bodyCenter.y - drone.bodyHalfExtents.y),
            hubTargetY - hubOffset);
        drone.cableLength = drone.minCableLength;
        return PlanWithRetractedClaw(bounds.center, desired, hubTargetY, "object", out reason);
    }

    void UpdateFlyToSource()
    {
        drone.gripperOpen = 1f;
        // The requested cable length is a target; retraction needs time before horizontal flight.
        if (!drone.CableSettled) { drone.Hover(); return; }
        if (!FollowRoute()) return;
        if (Vector3.Distance(graspGeometry.Bounds.center, sourceCentre) > SourceMovedDistance)
        {
            if (!PlanToSource(out string reason)) CancelTask(reason);
            else Report("Object moved; following it");
            return;
        }
        if (!ClawPathClear(hubTargetY, .05f, 0f))
        { CancelTask("Something blocks the claw between the drone and the object."); return; }
        if (drone.GripperOpening < .95f) return;
        drone.cableLength = transform.position.y + drone.WinchHeight - hubTargetY;
        ReportMilestone(MilestoneKind.SourceApproached, source, destination);
        SetState(State.LowerClaw, "Lowering claw to object");
    }

    void UpdateLowerClaw()
    {
        if (!drone.CableSettled) return;
        drone.gripperOpen = 0f; contactFrames = 0;
        SetState(State.CloseClaw, "Closing claw; confirming finger contact");
    }

    void UpdateCloseClaw()
    {
        int contacts = FingerContacts();
        if (contacts >= 2)
        {
            // Stop at the toy's real size instead of closing through it.
            drone.gripperOpen = drone.GripperOpening;
            if (++contactFrames >= 2) Grab();
            return;
        }
        contactFrames = 0; drone.gripperOpen = 0f;
        if (drone.GripperOpening > .01f) return;
        if (Enclosed()) { Grab(); return; }
        if (++attempts >= Mathf.Max(1, maxGraspAttempts))
        { CancelTask("The claw closed without holding the object after " + attempts + " attempts."); return; }
        drone.gripperOpen = 1f; drone.cableLength = drone.minCableLength;
        if (!PlanToSource(out string reason)) { CancelTask(reason); return; }
        SetState(State.FlyToSource, "Missed the object; retrying (" + attempts + "/" + maxGraspAttempts + ")");
    }

    int FingerContacts()
    {
        int count = 0;
        for (int i = 0; i < drone.fingerTips.Length; i++)
            if (graspGeometry.Distance(drone.FingerTipPoint(i)) <= fingerContactTolerance ||
                graspGeometry.Distance(drone.FingerMidPoint(i)) <= fingerContactTolerance) count++;
        return count;
    }

    // A small toy can sit inside the closed fingers without touching all of them.
    bool Enclosed()
    {
        Bounds bounds = graspGeometry.Bounds;
        Vector3 hub = drone.clawHub.position;
        float tipY = drone.clawTip.position.y;
        return FlatDistance(bounds.center, hub) < .06f && tipY < bounds.center.y &&
            Mathf.Max(bounds.extents.x, bounds.extents.z) < .15f;
    }

    void Grab()
    {
        if (!body || body.isKinematic) { CancelTask("Source is no longer pickable."); return; }
        body.linearVelocity = Vector3.zero; body.angularVelocity = Vector3.zero;
        body.useGravity = false; body.isKinematic = true;
        source.SetParent(drone.clawHub, true); grabbed = true;
        ReportMilestone(MilestoneKind.SourceGrasped, source, destination);
        drone.cableLength = drone.minCableLength;
        SetState(State.RaiseClaw, "Object grabbed. Raising claw");
    }

    void UpdateRaiseClaw()
    {
        if (!drone.CableSettled) return;
        if (correctionHoldArmed)
        {
            HoldForPredefinedCorrection();
            return;
        }
        if (!PlanToDestination(out string reason)) { CancelTask(reason); return; }
        SetState(State.FlyToDestination, "Carrying object");
    }

    // ---------- Place ----------

    bool PlanToDestination(out string reason)
    {
        Bounds held = graspGeometry.Bounds;
        Vector3 hub = drone.clawHub.position;
        float hang = hub.y - held.min.y;
        placeHub = new Vector3(surfacePoint.x - (held.center.x - hub.x), surfacePoint.y + placementClearance + hang,
            surfacePoint.z - (held.center.z - hub.z));
        float hubOffset = drone.WinchHeight - drone.CableLength;
        float desired = surfacePoint.y + hang + carryClearance - hubOffset;
        if (!TryOverheadHover(placeHub, desired, placeHub.y, "destination", out Vector3 hover, out reason)) return false;
        return Plan(hover, out reason);
    }

    void UpdateFlyToDestination()
    {
        if (!FollowRoute()) return;
        if (!placementReported)
        {
            placementReported = true;
            ReportMilestone(MilestoneKind.PlacementStarted, source, destination);
        }
        // Only the winch descends from the overhead station. Check that motion with the held
        // Rigidbody's existing compound colliders, rather than a broad flight capsule.
        if (!PlacementPathClear(out string reason)) { DropAtDestination(reason); return; }
        drone.Hover();
        drone.cableLength = transform.position.y + drone.WinchHeight - placeHub.y;
        SetState(State.LowerToPlace, "Lowering object onto destination");
    }

    void UpdateLowerToPlace()
    {
        if (!PlacementPathClear(out string reason)) { DropAtDestination(reason); return; }
        if (!drone.CableSettled) return;
        drone.gripperOpen = 1f;
        SetState(State.OpenClaw, "Opening claw");
    }

    // Already over the destination: an occupied box or a rim stops the winch, not the transfer.
    // Freeze the actual cable length while opening; keep the toy's colliders and let gravity handle contact.
    void DropAtDestination(string reason)
    {
        droppingAtDestination = true;
        drone.Hover();
        drone.cableLength = drone.CableLength;
        drone.gripperOpen = 1f;
        SetState(State.OpenClaw, "Dropping object at destination: " + reason);
    }

    void UpdateOpenClaw()
    {
        if (!released && drone.GripperOpening >= .5f) Release();
        if (drone.GripperOpening < .95f) return;
        drone.cableLength = drone.minCableLength;
        SetState(State.RetractClaw, droppingAtDestination
            ? "Object released above destination. Retracting claw"
            : "Object placed. Retracting claw");
    }

    void Release(bool reportPlacement = true)
    {
        source.SetParent(originalParent, true);
        source.localScale = originalScale;
        RestoreBody(); grabbed = false; released = true;
        if (reportPlacement) ReportMilestone(MilestoneKind.ObjectReleased, source, destination);
        if (droppingAtDestination)
            Report("Object released above destination; physical landing is not yet confirmed");
    }

    void UpdateRetractClaw()
    {
        if (!drone.CableSettled) return;
        // Another task follows at once: no rising and turning to the user in between.
        if (!WaitsAfterTask) { Finish(); return; }
        if (returnHomeAfterTask)
        {
            if (Plan(homePosition, out _)) { SetState(State.ReturnHome, "Returning to start position"); return; }
        }
        else if (Plan(WaitPosition(), out _))
        {
            FaceUser();
            SetState(State.RiseToWait, "Turning to face you");
            return;
        }
        Finish();
    }

    // Stay above the spot where the task ended, but at cruise height at least so the drone
    // does not hide the boxes and toys from the user's view (and the next screenshot).
    Vector3 WaitPosition()
    {
        Vector3 wait = transform.position;
        wait.y = Mathf.Max(wait.y, CruiseAltitude);
        return wait;
    }

    void FaceUser()
    {
        Transform user = drone.user ? drone.user : player;
        if (user) drone.FaceDirection(user.position - transform.position);
    }

    // Releasing the yaw lets ClawDrone keep turning toward the user while it hovers idle.
    void Finish()
    {
        drone.ReleaseYaw(); drone.Hover();
        ReportMilestone(MilestoneKind.Completed, source, destination);
        Clear(); completed = true; Report("Task completed");
    }

    public override void ConfigureCorrectionHold(Transform firstSource)
    {
        nextCorrectionHoldSource = firstSource != null && firstSource.GetComponentInParent<Rigidbody>() != null
            ? firstSource.GetComponentInParent<Rigidbody>().transform : firstSource;
    }

    void HoldForPredefinedCorrection()
    {
        holdStartedAt = Time.time;
        drone.Hover();
        bool first = !correctionHoldReached;
        correctionHoldReached = true;
        SetState(State.HoldingForCorrection, "Holding " + source.name + "; waiting for user correction");
        if (first) ReportMilestone(MilestoneKind.WaitingForCorrection, source, destination);
    }

    void EndCorrectionHoldWait()
    {
        if (holdStartedAt < 0f) return;
        startedAt += Time.time - holdStartedAt;
        holdStartedAt = -1f;
    }

    public override void ReleaseCorrectionHold()
    {
        nextCorrectionHoldSource = null;
        correctionHoldArmed = correctionHoldReached = false;
        if (state != State.HoldingForCorrection) return;
        EndCorrectionHoldWait();
        SetState(State.RaiseClaw, "Continuing with the corrected task");
    }

    public override void ClearCorrectionHold()
    {
        ReleaseCorrectionHold();
        holdStartedAt = -1f;
    }

    // ---------- Gaze correction ----------

    // A stare at the drone before it lets go of the object means "wait, something is wrong". Once the claw opens
    // the task has as good as succeeded, and the drone turning to face the user draws the eye anyway.
    bool StaredAt()
    {
        Transform eye = drone.user ? drone.user : player;
        if (!StopsOnStare || gazeDwellSeconds <= 0f || !eye || state == State.OpenClaw || released)
        {
            ResetGaze();
            return false;
        }
        if (LooksAtDrone(eye))
        {
            gazeAway = 0f;
            if (gazeArmed) gazeTime += Time.deltaTime;
        }
        else
        {
            gazeAway += Time.deltaTime;
            if (gazeAway > GazeGrace) gazeTime = 0f;
            if (gazeAway > GazeRearm) gazeArmed = true;
        }
        if (dialog) dialog.SetGazeProgress(showGazeMeter && gazeTime > GazeMeterDelay ? gazeTime / gazeDwellSeconds : -1f);
        return gazeTime >= gazeDwellSeconds;
    }

    // The head points within the drone's outline (plus tolerance), and nearer the drone than where it is working:
    // looking at the toy (or the box) under a hovering drone is not looking at the drone.
    bool LooksAtDrone(Transform eye)
    {
        Vector3 toDrone = transform.TransformPoint(drone.bodyCenter) - eye.position;
        float distance = toDrone.magnitude;
        if (distance < .05f) return false;
        float angle = Vector3.Angle(eye.forward, toDrone);
        float radius = Mathf.Max(drone.bodyHalfExtents.x, drone.bodyHalfExtents.z);
        if (angle > Mathf.Atan2(radius, distance) * Mathf.Rad2Deg + gazeToleranceDegrees) return false;
        Vector3 workPoint = grabbed ? surfacePoint : sourceCentre;
        return Vector3.Angle(eye.forward, workPoint - eye.position) >= angle;
    }

    void ResetGaze()
    {
        gazeTime = gazeAway = 0f;
        if (dialog) dialog.SetGazeProgress(-1f);
    }

    // Stop in place, pull the claw up (still holding a grabbed object) and turn to the user; SceneVision asks what is wrong.
    void PauseForCorrection(string status = "Stopped because you looked at me; waiting for your correction")
    {
        if (state == State.HoldingForCorrection) EndCorrectionHoldWait();
        pausedAt = Time.time;
        ResetGaze(); gazeArmed = false;
        route.Clear(); drone.Hover(); drone.ReleaseYaw();
        if (!grabbed) drone.gripperOpen = 1f;
        drone.cableLength = drone.minCableLength;
        SetState(State.AwaitingCorrection, status);
        RequestCorrection();
    }

    // The same stop on request (a palm raised toward the drone), within the same window as a stare.
    public override bool TryPauseForCorrection(string status)
    {
        if (!IsBusy || state == State.AwaitingCorrection || state == State.OpenClaw || released) return false;
        PauseForCorrection(status);
        return true;
    }

    public override bool TryResumeTask()
    {
        if (state != State.AwaitingCorrection) return false;
        // The pause does not count toward the task time limit.
        startedAt += Time.time - pausedAt;
        ResetGaze(); gazeArmed = false;
        if (correctionHoldArmed && correctionHoldReached)
        {
            HoldForPredefinedCorrection();
            return true;
        }
        // Holding the object: wait for the claw to come up, then carry it on to the destination.
        if (grabbed) { SetState(State.RaiseClaw, "Continuing to the destination"); return true; }
        if (!PlanToSource(out string reason)) { CancelTask(reason); return false; }
        SetState(State.FlyToSource, "Continuing to the object");
        return true;
    }

    // ---------- Corrections on the way ----------

    // Another place for the object, up to the moment the claw lets go of it. Carrying it, the drone heads there from
    // where it is, keeping its speed; lowering it into the old place, it lifts it again first. Before it holds the object
    // (or while paused) the new place is simply used when the drone gets that far.
    public override bool TryChangeDestination(Transform place, Vector3 point)
    {
        if (!IsBusy || released || state == State.OpenClaw || state == State.RetractClaw || state == State.RiseToWait ||
            state == State.ReturnHome)
            return Refuse("The object has already been put down.");
        if (!place || !Finite(point) || !place.gameObject.activeInHierarchy || (source && (place == source || place.IsChildOf(source))))
            return Refuse("The new place is invalid.");
        Transform oldPlace = destination;
        Vector3 oldPoint = surfacePoint, oldHub = placeHub;
        destination = place; surfacePoint = point;
        if (state == State.FlyToDestination)
        {
            var oldRoute = new List<Vector3>(route);
            if (!PlanToDestination(out string reason))
            {
                destination = oldPlace; surfacePoint = oldPoint; placeHub = oldHub;
                route.Clear(); route.AddRange(oldRoute);
                return Refuse(reason);
            }
            stateStartedAt = Time.time;
            Report("Carrying object to the new destination");
        }
        else if (state == State.LowerToPlace)
        {
            drone.cableLength = drone.minCableLength;
            SetState(State.RaiseClaw, "Lifting the object for the new destination");
        }
        return true;
    }

    // Another object for the task, as long as the claw holds none: the drone heads for it from where it is, keeping its
    // speed (a paused task resumes toward it). The old one keeps its way when the new one cannot be reached.
    public override bool TryChangeSource(Transform target)
    {
        if (!IsBusy || grabbed || released) return Refuse("The drone already holds the object.");
        Rigidbody candidate = target ? target.GetComponentInParent<Rigidbody>() : null;
        if (!candidate || candidate.isKinematic) return Refuse("The new object is not pickable (requires a non-kinematic Rigidbody).");
        target = candidate.transform;
        if (target == source) return true;
        if (!target.gameObject.activeInHierarchy || target == transform || target.IsChildOf(transform) || transform.IsChildOf(target) ||
            (destination && (destination == target || destination.IsChildOf(target))))
            return Refuse("The new object belongs to the drone or contains the destination.");
        var geometry = new RobotGraspGeometry(target, candidate);
        if (!geometry.IsUsable)
        {
            string error = geometry.Error;
            geometry.Dispose();
            return Refuse(error);
        }
        Transform oldSource = source;
        Rigidbody oldBody = body;
        RobotGraspGeometry oldGeometry = graspGeometry;
        Vector3 oldCentre = sourceCentre;
        float oldHubY = hubTargetY, oldCable = drone.cableLength;
        var oldRoute = new List<Vector3>(route);
        source = target; body = candidate; graspGeometry = geometry;
        if (!PlanToSource(out string reason))
        {
            geometry.Dispose();
            source = oldSource; body = oldBody; graspGeometry = oldGeometry;
            sourceCentre = oldCentre; hubTargetY = oldHubY; drone.cableLength = oldCable;
            route.Clear(); route.AddRange(oldRoute);
            return Refuse(reason);
        }
        oldGeometry?.Dispose();
        // A different source is an explicit accepted correction; the one-task wrong-source gate is consumed.
        correctionHoldArmed = correctionHoldReached = false;
        if (state == State.HoldingForCorrection) EndCorrectionHoldWait();
        originalParent = source.parent; originalScale = source.localScale;
        originalGravity = body.useGravity; originalKinematic = body.isKinematic;
        attempts = 0; contactFrames = 0; droppingAtDestination = false;
        drone.gripperOpen = 1f;
        // Paused: it stays where it is until resumed, then plans to the new object.
        if (state == State.AwaitingCorrection) { route.Clear(); return true; }
        SetState(State.FlyToSource, "Flying to the new object");
        return true;
    }

    // ---------- Flight planning ----------

    bool PlanWithRetractedClaw(Vector3 location, float minimumHeight, float targetHubY, string targetName, out string reason)
    {
        // These routes start only after CableSettled. A previously lowered empty claw must
        // not make their future, retracted flight envelope appear to intersect floor toys.
        planningRetractedClaw = true;
        try
        {
            return TryOverheadHover(location, minimumHeight, targetHubY, targetName, out Vector3 hover, out reason) &&
                Plan(hover, out reason);
        }
        finally { planningRetractedClaw = false; }
    }

    bool TryOverheadHover(Vector3 location, float minimumHeight, float targetHubY, string targetName,
        out Vector3 hover, out string reason)
    {
        reason = null;
        float desired = Mathf.Max(floorY + Mathf.Max(0f, cruiseHeight), minimumHeight);
        hover = new Vector3(location.x, desired, location.z);
        if (desired > MaxAltitude + .001f)
        { reason = "Not enough ceiling clearance to hover above the " + targetName + "."; return false; }
        hover.y = ClearHoverY(hover, desired);
        if (float.IsNegativeInfinity(hover.y))
        { reason = "No clear overhead space above the " + targetName + "."; return false; }
        float cableNeeded = hover.y + drone.WinchHeight - targetHubY;
        if (cableNeeded > drone.maxCableLength + .001f)
        {
            reason = "The winch cannot reach the " + targetName + " from overhead (needs " +
                cableNeeded.ToString("F2") + " m, maximum " + drone.maxCableLength.ToString("F2") + " m).";
            return false;
        }
        return true;
    }

    // Waypoints: climb to cruise height first, fly level, then descend; climb higher or detour sideways
    // when blocked. A direct line is used only for short hops or when no climbing route exists.
    bool Plan(Vector3 goal, out string reason)
    {
        route.Clear(); reason = null; lastBlocker = null;
        Vector3 start = transform.position;
        Collider crowding = Overlapping(goal);
        if (crowding)
        {
            reason = "The drone (" + (drone.bodyHalfExtents.x * 2f).ToString("F1") + " m wide) does not fit above the target: too close to " +
                crowding.name + ". Choose a spot further from walls and shelves.";
            return false;
        }
        if (FlatDistance(start, goal) < ShortHop && Clear(start, goal)) { route.Add(goal); return true; }
        // Not above the start: a flight cut short (a candidate turned down on the way) would start the next one
        // higher each time, up to the ceiling and out of view.
        float cruise = Mathf.Max(CruiseAltitude, start.y, goal.y + Mathf.Max(0f, climbMargin));
        cruise = Mathf.Min(cruise, MaxAltitude);
        for (float y = cruise; y <= MaxAltitude + .001f; y += .3f)
        {
            Vector3 up = new Vector3(start.x, y, start.z), over = new Vector3(goal.x, y, goal.z);
            if (!Clear(start, up) || !Clear(over, goal)) continue;
            if (Clear(up, over)) { AddWaypoints(start, up, over, goal); return true; }
            Vector3 middle = (up + over) * .5f, across = Vector3.Cross(over - up, Vector3.up).normalized;
            foreach (float distance in new[] { .8f, 1.5f, 2.5f })
            foreach (float side in new[] { 1f, -1f })
            {
                Vector3 detour = middle + across * distance * side;
                if (Clear(up, detour) && Clear(detour, over))
                { AddWaypoints(start, up, detour, over, goal); return true; }
            }
        }
        if (Clear(start, goal)) { route.Add(goal); return true; }
        reason = "No clear overhead flight path to the target" + (lastBlocker ? "; blocked by " + ColliderPath(lastBlocker) : "") +
            " (cruise " + cruise.ToString("F2") + " m, ceiling limit " + MaxAltitude.ToString("F2") + " m).";
        return false;
    }

    // The waypoints, leaving out one where the drone already is: the drone stops at each waypoint, so re-planned on the
    // way at cruise height it would brake to a halt first. The goal is always kept.
    void AddWaypoints(Vector3 start, params Vector3[] points)
    {
        Vector3 previous = start;
        for (int i = 0; i < points.Length; i++)
        {
            if (i < points.Length - 1 && (points[i] - previous).sqrMagnitude < SameWaypoint * SameWaypoint) continue;
            route.Add(points[i]);
            previous = points[i];
        }
    }

    // First solid collider the body box overlaps at a root position, if any.
    Collider Overlapping(Vector3 rootPosition)
    {
        Quaternion orientation = drone.BodyOrientation;
        foreach (Collider shape in Physics.OverlapBox(rootPosition + orientation * drone.bodyCenter, drone.bodyHalfExtents,
            orientation, drone.obstacleLayers, QueryTriggerInteraction.Ignore))
            if (!IgnoredCollider(shape)) return shape;
        return null;
    }

    bool FollowRoute()
    {
        if (route.Count == 0) { drone.Hover(); return true; }
        Vector3 next = route[0];
        // Stop if something moved into the way; re-plan from here. Never look past the waypoint,
        // which was already checked and may sit just above the destination surface.
        Vector3 step = Vector3.ClampMagnitude(drone.Velocity * .25f, Vector3.Distance(transform.position, next));
        if (step.sqrMagnitude > .0001f && !Clear(transform.position, transform.position + step))
        {
            drone.Hover();
            if (!Plan(route[route.Count - 1], out string reason)) CancelTask(reason);
            return false;
        }
        Vector3 flat = next - transform.position; flat.y = 0f;
        if (flat.sqrMagnitude > .04f) drone.FaceDirection(flat);
        drone.FlyTo(next);
        if (Vector3.Distance(transform.position, next) > WaypointTolerance || !drone.Arrived) return false;
        route.RemoveAt(0);
        return route.Count == 0;
    }

    // Lowest safe height at goal's XZ, descending from the maximum altitude toward desired.
    float ClearHoverY(Vector3 goal, float desired)
    {
        Vector3 top = new Vector3(goal.x, MaxAltitude, goal.z);
        if (desired > top.y + .001f) return float.NegativeInfinity;
        if (desired >= top.y) return top.y;
        float blocked = BlockDistance(top, new Vector3(goal.x, desired, goal.z));
        if (float.IsPositiveInfinity(blocked)) return desired;
        float y = top.y - Mathf.Max(0f, blocked - .05f);
        return blocked < .05f ? float.NegativeInfinity : y;
    }

    bool Clear(Vector3 from, Vector3 to) => float.IsPositiveInfinity(BlockDistance(from, to));

    // Sweeps the body box and the hanging claw (with any held toy) from one root position to another.
    float BlockDistance(Vector3 from, Vector3 to)
    {
        Vector3 delta = to - from; float length = delta.magnitude;
        if (length < .0001f) return float.PositiveInfinity;
        Vector3 direction = delta / length;
        Quaternion orientation = drone.BodyOrientation;
        float best = float.PositiveInfinity;
        foreach (RaycastHit hit in Physics.BoxCastAll(from + orientation * drone.bodyCenter, drone.bodyHalfExtents,
            direction, orientation, length, drone.obstacleLayers, QueryTriggerInteraction.Ignore))
            if (!Ignored(hit) && hit.distance < best) { best = hit.distance; lastBlocker = hit.collider; }
        Vector3 hubOffset = drone.clawHub.position - transform.position;
        if (planningRetractedClaw) hubOffset.y = drone.WinchHeight - drone.minCableLength;
        float bottom = drone.ClawTipDepth;
        float radius = drone.clawRadius;
        if (grabbed && graspGeometry != null)
        {
            Bounds held = graspGeometry.Bounds;
            bottom = Mathf.Max(bottom, drone.clawHub.position.y - held.min.y);
            radius = Mathf.Max(radius, Mathf.Max(held.extents.x, held.extents.z) + .02f);
        }
        Vector3 capTop = from + hubOffset + Vector3.up * radius * .5f;
        Vector3 capBottom = from + hubOffset + Vector3.down * Mathf.Max(0f, bottom - radius);
        foreach (RaycastHit hit in Physics.CapsuleCastAll(capTop, capBottom, radius, direction, length,
            drone.obstacleLayers, QueryTriggerInteraction.Ignore))
            if (!Ignored(hit) && hit.distance < best) { best = hit.distance; lastBlocker = hit.collider; }
        return best;
    }

    // Sweeps the claw (and anything hanging below it) straight down until the hub reaches hubY.
    bool ClawPathClear(float hubY, float radius, float hangBelowHub)
    {
        Vector3 hub = drone.clawHub.position;
        float length = hub.y - hubY;
        if (length <= .01f) return true;
        foreach (RaycastHit hit in Physics.CapsuleCastAll(hub, hub + Vector3.down * hangBelowHub, radius, Vector3.down,
            length, drone.obstacleLayers, QueryTriggerInteraction.Ignore))
            if (!Ignored(hit)) return false;
        return true;
    }

    bool PlacementPathClear(out string reason)
    {
        reason = null;
        float distance = drone.clawHub.position.y - placeHub.y;
        if (distance <= .004f) return true;
        Physics.SyncTransforms();
        foreach (RaycastHit hit in body.SweepTestAll(Vector3.down, distance, QueryTriggerInteraction.Ignore))
        {
            if (Ignored(hit)) continue;
            // A tiny final contact is the support surface, not an obstruction on the way down.
            bool support = (hit.collider.transform == destination || hit.collider.transform.IsChildOf(destination)) &&
                hit.normal.y > .5f && hit.distance >= distance - .015f;
            if (support) continue;
            reason = "The winch lowering path is blocked by " + ColliderPath(hit.collider) + ".";
            return false;
        }
        if (ClawPathClear(placeHub.y, .05f, 0f)) return true;
        reason = "The claw lowering path is blocked above the destination.";
        return false;
    }

    static string ColliderPath(Collider collider)
    {
        if (!collider) return "unknown";
        string path = collider.name;
        for (Transform parent = collider.transform.parent; parent != null; parent = parent.parent)
            path = parent.name + "/" + path;
        return path;
    }

    // Initial overlaps (distance 0) are ignored so the drone can always move away from contact.
    bool Ignored(RaycastHit hit) => hit.distance <= 0f || IgnoredCollider(hit.collider);
    bool IgnoredCollider(Collider shape) => !shape || shape.transform.IsChildOf(transform) ||
        (source && shape.transform.IsChildOf(source)) || (manualBody && shape.transform.IsChildOf(manualBody.transform));

    bool RaycastIgnoringSelf(Vector3 origin, Vector3 direction, float distance, out RaycastHit result)
    {
        result = default; float best = float.PositiveInfinity;
        foreach (RaycastHit hit in Physics.RaycastAll(origin, direction, distance, ~0, QueryTriggerInteraction.Ignore))
        {
            if (IgnoredCollider(hit.collider) || hit.distance >= best) continue;
            best = hit.distance; result = hit;
        }
        return !float.IsPositiveInfinity(best);
    }

    // ---------- Manual flight ----------

    void ManualFlight()
    {
        // Letters typed into the voice panel must not fly the drone.
        if (!drone || !drone.IsReady || Keyboard.current == null || VoiceManager.KeyboardCaptured) return;
        Keyboard keys = Keyboard.current;
        float forward = (keys.iKey.isPressed ? 1f : 0f) - (keys.kKey.isPressed ? 1f : 0f);
        float turn = (keys.lKey.isPressed ? 1f : 0f) - (keys.jKey.isPressed ? 1f : 0f);
        float lift = (keys.uKey.isPressed ? 1f : 0f) - (keys.oKey.isPressed ? 1f : 0f);
        float winch = (keys.rKey.isPressed ? 1f : 0f) - (keys.fKey.isPressed ? 1f : 0f);
        if (turn != 0f) drone.FaceYaw(transform.eulerAngles.y + turn * ManualTurnSpeed * Time.deltaTime);
        if (forward != 0f || lift != 0f)
        {
            // Aim a little ahead so the drone cruises instead of braking every frame.
            Vector3 next = transform.position + (transform.forward * forward * drone.maxSpeed +
                Vector3.up * lift * drone.verticalSpeed) * .6f;
            next.y = Mathf.Min(next.y, MaxAltitude);
            if (Clear(transform.position, next)) drone.FlyTo(next);
            else drone.Hover();
            manualMoving = true;
        }
        else if (manualMoving)
        {
            manualMoving = false;
            Vector3 coast = transform.position + drone.Velocity * .25f;
            if (Clear(transform.position, coast)) drone.FlyTo(coast); else drone.Hover();
        }
        if (winch != 0f)
            drone.cableLength = Mathf.Clamp(drone.TargetCable + winch * drone.winchSpeed * Time.deltaTime,
                drone.minCableLength, drone.maxCableLength);
        if (keys.gKey.wasPressedThisFrame)
        {
            if (manualBody) { ReleaseManualGrab(); drone.gripperOpen = 1f; }
            else { drone.gripperOpen = 0f; TryManualGrab(); }
        }
    }

    void TryManualGrab()
    {
        float best = float.PositiveInfinity; Rigidbody found = null;
        foreach (Collider shape in Physics.OverlapSphere(drone.clawTip.position, .12f, ~0, QueryTriggerInteraction.Ignore))
        {
            Rigidbody candidate = shape.attachedRigidbody;
            if (!candidate || candidate.isKinematic || candidate.transform.IsChildOf(transform)) continue;
            float distance = Vector3.Distance(shape.ClosestPoint(drone.clawTip.position), drone.clawTip.position);
            if (distance < best) { best = distance; found = candidate; }
        }
        if (!found) { Report("Manual grab: nothing under the claw"); return; }
        manualBody = found; manualParent = found.transform.parent;
        manualGravity = found.useGravity; manualKinematic = found.isKinematic;
        found.linearVelocity = Vector3.zero; found.angularVelocity = Vector3.zero;
        found.useGravity = false; found.isKinematic = true;
        found.transform.SetParent(drone.clawHub, true);
        Report("Manual grab: holding " + found.name);
    }

    void ReleaseManualGrab()
    {
        if (!manualBody) return;
        manualBody.transform.SetParent(manualParent, true);
        manualBody.useGravity = manualGravity; manualBody.isKinematic = manualKinematic;
        manualBody = null; manualParent = null;
    }

    // ---------- Shared ----------

    bool Ready(out string reason)
    {
        if (!isActiveAndEnabled) reason = "DroneMove is disabled.";
        else if (!drone || !drone.isActiveAndEnabled || !drone.IsReady) reason = "ClawDrone is not ready. Regenerate or rebind the drone.";
        else { reason = null; return true; }
        return false;
    }

    void RestoreBody()
    {
        if (!body) return;
        body.useGravity = originalGravity; body.isKinematic = originalKinematic;
        if (!originalKinematic) { body.linearVelocity = Vector3.zero; body.angularVelocity = Vector3.zero; }
    }

    public override void CancelTask(string reason = "Task cancelled.")
    {
        if (!IsBusy) { ClearCorrectionHold(); return; }
        // Once the object is placed the task has succeeded; only the move to the waiting spot is cut short.
        if (released) { Finish(); return; }
        LastTaskError = reason;
        ReportMilestone(MilestoneKind.Failed, source, destination);
        // A cancelled carry releases where it is. Never teleport a physical toy back to its pickup pose.
        if (grabbed && source)
            Release(false);
        if (drone) { drone.Hover(); drone.ReleaseYaw(); drone.gripperOpen = 1f; drone.cableLength = drone.minCableLength; }
        Clear(); Report("Task failed: " + reason);
    }

    void Clear()
    {
        grabbed = false; released = false; droppingAtDestination = false; state = State.Idle; route.Clear();
        correctionHoldArmed = correctionHoldReached = completed = false;
        nextCorrectionHoldSource = null; holdStartedAt = -1f;
        destination = null; DiscardSource();
        ResetGaze();
    }

    void DiscardSource()
    {
        graspGeometry?.Dispose(); graspGeometry = null;
        source = null; body = null;
    }

    public override void SetHeadAttentionTarget(Transform target) { if (drone) drone.SetHeadAttentionTarget(target); }
    public override void ClearHeadAttentionTarget(Transform target) { if (drone) drone.ClearHeadAttentionTarget(target); }

    bool Reject(string reason) { completed = false; LastTaskError = reason; Report("Task failed: " + reason); return false; }
    // A correction that cannot be made: the running task carries on as it was, so nothing is reported as failed.
    bool Refuse(string reason) { LastTaskError = reason; return false; }
    void SetState(State next, string status) { state = next; stateStartedAt = Time.time; Report(status); }
    static float FlatDistance(Vector3 a, Vector3 b) { a.y = b.y = 0f; return Vector3.Distance(a, b); }
    static bool Finite(Vector3 p) => float.IsFinite(p.x) && float.IsFinite(p.y) && float.IsFinite(p.z);
    void OnDisable() { if (IsBusy) CancelTask("DroneMove was disabled."); ReleaseManualGrab(); }
}
