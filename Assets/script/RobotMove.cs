// LEGACY (ground robot / humanoid avatar): disabled - the voice tasks now drive the claw drone
// (DroneMove + ClawDrone). Add LEGACY_GROUND_ROBOT to Player Settings > Scripting Define Symbols to restore.
#if LEGACY_GROUND_ROBOT
using System;
using UnityEngine;
using UnityEngine.AI;

[DefaultExecutionOrder(100), DisallowMultipleComponent]
public class RobotMove : RobotTaskRunner
{
    public NavMeshAgent agent;
    public MobileManipulator robot;
    [Tooltip("Preferred base distance; candidate positions are limited by the actual arm reach.")]
    public float approachDistance = .75f;
    [Tooltip("Coarse collider proximity only; visible finger contact is also required.")]
    [Range(.02f, .12f)] public float grabDistance = .06f;
    [Tooltip("Extra tolerance around the visible finger meshes, in metres.")]
    [Range(.001f, .01f)] public float fingerContactTolerance = .004f;
    [Tooltip("Reach slightly inside the visible surface before closing the fingers.")]
    [Range(.005f, .03f)] public float graspInset = .015f;
    public float placementClearance = .002f;
    public float reachTimeout = 20f;
    public float taskTimeout = 100f;
    public float liftHeight = .25f;
    public float interactDistance = 1.5f;
    public Vector3 carryToolPosition = new Vector3(-.52f, .85f, .22f);

    const float DefaultManipulationYaw = 45f;
    const float MinGrabDistance = .02f, MaxGrabDistance = .12f;
    const float PlacementPositionTolerance = .025f, PlacementAngleTolerance = 8f;
    const float StandingPointRejectRadius = .20f;

    public override bool IsBusy => state != State.Idle;

    enum State { Idle, ApproachSource, Reach, CloseGrip, Lift, ApproachDestination, Place, OpenGrip, Recover, Holding }
    State state;
    Transform source, destination, originalParent, previousHeldObject;
    Rigidbody body;
    Collider[] shapes;
    RobotGraspGeometry graspGeometry;
    Vector3 originalPosition, originalScale, placementPivot, gripOffset, liftPoint;
    Vector3 navigationGoal, standingPoint, lastBasePosition;
    Vector3 localContact;
    readonly Vector3[] rejectedStandingPoints = new Vector3[3];
    Quaternion originalRotation, gripRotation, carryRotation, graspRotation;
    bool grabbed, returnToPlayer, raised, hasPath, graspFromTop, originalGravity, originalKinematic, originalAgentRotation;
    bool armYawAligned, recoveryFolded;
    float startedAt, stateStartedAt, originalGripper;
    float bestReachGap, lastReachProgress, armYawTarget, recoveryYaw, manipulationYaw = DefaultManipulationYaw;
    int reachRetries, gripContactFrames;

    void Awake()
    {
        if (!agent) agent = GetComponent<NavMeshAgent>();
        if (!robot) robot = GetComponent<MobileManipulator>();
        lastBasePosition = transform.position;
    }

    public void StartTask(Transform target, Transform place)
    {
        BeginTask(target, place, place ? DefaultPoint(target, place) : Vector3.zero);
    }

    public void StartTask(Transform target, Transform place, Vector3 surfacePoint)
    {
        TryStartTask(target, place, surfacePoint);
    }

    public override bool TryStartTask(Transform target, Transform place, Vector3 surfacePoint)
    {
        if (!place) return Reject("Destination is missing.");
        return BeginTask(target, place, surfacePoint);
    }

    bool BeginTask(Transform target, Transform place, Vector3 point)
    {
        if (IsBusy) return Reject("A robot task is already running.");
        if (!Ready(out string reason)) return Reject(reason);
        if (!target || !Finite(point)) return Reject("Source or destination point is invalid.");
        Rigidbody candidate = target.GetComponentInParent<Rigidbody>();
        if (!candidate || candidate.isKinematic)
            return Reject("Source is not pickable (requires a non-kinematic Rigidbody).");
        target = candidate.transform;
        if (!target.gameObject.activeInHierarchy || (place && !place.gameObject.activeInHierarchy))
            return Reject("Source or destination is inactive.");
        if (target == robot.transform || target.IsChildOf(robot.transform) || robot.transform.IsChildOf(target) ||
            (place && (place == target || place.IsChildOf(target))))
            return Reject("Source belongs to the robot or contains the destination.");
        if (!place && !player) return Reject("Returning an object requires a player reference.");
        source = target; destination = place; body = candidate;
        shapes = source.GetComponentsInChildren<Collider>();
        graspGeometry?.Dispose();
        graspGeometry = new RobotGraspGeometry(source, body);
        if (!graspGeometry.IsUsable)
        {
            reason = graspGeometry.Error;
            DiscardSource();
            return Reject(reason);
        }
        reachRetries = 0; manipulationYaw = DefaultManipulationYaw;
        if (!GraspPoint(out Vector3 grasp))
        {
            DiscardSource();
            return Reject("Source has no visible mesh surface to grasp.");
        }
        Bounds bounds = OwnedBounds(source, body, out _);
        originalParent = source.parent; originalPosition = source.position;
        originalRotation = source.rotation; originalScale = source.localScale;
        originalGravity = body.useGravity; originalKinematic = body.isKinematic;
        placementPivot = point + new Vector3(source.position.x - bounds.center.x,
            source.position.y - bounds.min.y + Mathf.Max(0f, placementClearance), source.position.z - bounds.center.z);
        previousHeldObject = robot.heldObject; originalGripper = robot.gripperOpen;
        originalAgentRotation = agent && agent.updateRotation;
        robot.heldObject = source; robot.gripperOpen = 1f;
        returnToPlayer = !place; grabbed = false; raised = false;
        hasPath = false; startedAt = Time.time; LastTaskError = string.Empty;
        SetState(State.ApproachSource, "Approaching object");
        if (!Navigate(grasp)) return false;
        return true;
    }

    void Update()
    {
        if (!IsBusy) return;
        if (!Ready(out string reason)) { CancelTask(reason); return; }
        if (!source || (!returnToPlayer && !destination) || (returnToPlayer && !player))
        { CancelTask("Source or destination was removed."); return; }
        if (state != State.Holding && Time.time - startedAt > Mathf.Max(1f, taskTimeout))
        { CancelTask("Robot task timed out."); return; }
        if (state != State.ApproachSource && state != State.ApproachDestination && state != State.Holding &&
            Time.time - stateStartedAt > Mathf.Max(1f, reachTimeout))
        { CancelTask(state == State.Reach ? ReachFailure() : "The arm could not reach its target. " + robot.ArmMotionStatus); return; }

        switch (state)
        {
            case State.ApproachSource: UpdateApproachSource(); break;
            case State.Reach: UpdateReach(); break;
            case State.CloseGrip: UpdateCloseGrip(); break;
            case State.Lift: UpdateLift(); break;
            case State.ApproachDestination: UpdateApproachDestination(); break;
            case State.Place: UpdatePlace(); break;
            case State.OpenGrip: UpdateOpenGrip(); break;
            case State.Recover: UpdateRecover(); break;
            case State.Holding: Carry(); break;
        }
    }

    void UpdateApproachSource()
    {
        robot.MoveToHomePose();
        if (!GraspPoint(out Vector3 top)) { CancelTask("Source no longer has a solid grasp surface."); return; }
        if (!Navigate(top) || !Arrived() || !Face(top)) return;
        if (!GraspPoint(out Vector3 picked)) { CancelTask("Source surface was lost."); return; }
        StartSourceReach(picked);
    }

    void UpdateReach()
    {
        Vector3 contact = source.TransformPoint(localContact);
        if (!armYawAligned)
        {
            var yawJoint = robot.joints[0];
            Vector3 localDirection = yawJoint.pivot.parent.InverseTransformDirection(contact - yawJoint.pivot.position);
            armYawTarget = Mathf.Clamp(Mathf.Atan2(localDirection.x, localDirection.z) * Mathf.Rad2Deg,
                yawJoint.min, yawJoint.max);
            // Turn the arm turret before extending; hold the other joints.
            // The normal motor speed and collision guard still govern J1.
            robot.HoldCurrentArmPose(); robot.SetJointAngle(0, armYawTarget);
            if (Mathf.Abs(Mathf.DeltaAngle(yawJoint.actualAngle, armYawTarget)) >= 3f) return;
            armYawAligned = true; stateStartedAt = Time.time; ResetReachProgress();
            Report(raised ? "Reaching directly to object" : "Reaching above object");
        }
        Vector3 reach = contact + (raised ? Vector3.zero : Vector3.up * .20f);
        robot.ReachTo(reach, graspRotation, graspFromTop ? .2f : 0f);
        float gap = Vector3.Distance(robot.toolTip.position, reach);
        if (raised && gap <= .008f && SurfaceGap() <= GrabLimit && graspGeometry.Distance(robot.toolTip.position) <= .03f)
        {
            robot.HoldCurrentArmPose(); robot.gripperOpen = 0f; gripContactFrames = 0;
            SetState(State.CloseGrip, "Closing gripper; confirming visible finger contact");
        }
        else if (!raised && (gap <= .04f || Time.time - stateStartedAt >= 2f))
        { raised = true; ResetReachProgress(); Report("Lowering gripper to object"); }
        else
        {
            if (gap < bestReachGap - .005f) { bestReachGap = gap; lastReachProgress = Time.time; }
            if (Time.time - lastReachProgress > 3f) ReapproachSource();
        }
    }

    void UpdateCloseGrip()
    {
        robot.HoldCurrentArmPose();
        if (SurfaceGap() > GrabLimit || graspGeometry.Distance(robot.toolTip.position) > .04f)
        { CancelTask("Source moved away before the gripper could close."); return; }
        graspGeometry.FingerContact(robot, fingerContactTolerance, out bool leftContact, out bool rightContact);
        if (leftContact && rightContact)
        {
            // Stop at the object's real width instead of closing through it.
            robot.gripperOpen = robot.GripperOpening;
            if (++gripContactFrames >= 2) Grab();
        }
        else
        {
            gripContactFrames = 0; robot.gripperOpen = 0f;
            if (robot.GripperOpening <= .01f) ReapproachSource();
        }
    }

    void UpdateLift()
    {
        Vector3 liftGoal = raised ? CarryPoint() : liftPoint;
        robot.ReachTo(liftGoal, robot.transform.rotation * carryRotation, .05f);
        if (Vector3.Distance(robot.toolTip.position, liftGoal) > .04f) return;
        if (!raised) { raised = true; stateStartedAt = Time.time; }
        else { hasPath = false; SetState(State.ApproachDestination, "Carrying object"); }
    }

    void UpdateApproachDestination()
    {
        Carry();
        Vector3 goal = returnToPlayer ? player.position : PlacementToolPoint();
        if (!Navigate(goal) || !Arrived()) return;
        if (returnToPlayer)
        {
            if (FlatDistance(transform.position, player.position) > Mathf.Max(.5f, interactDistance))
                CancelTask("The NavMesh ends too far from the player.");
            else { StopBase(); SetState(State.Holding, "Holding object near player"); }
        }
        else if (Face(goal)) { StopBase(); SetState(State.Place, "Reaching to place object"); }
    }

    void UpdatePlace()
    {
        robot.ReachTo(PlacementToolPoint(), PlacementToolRotation());
        if (PlacementReached())
        { robot.HoldCurrentArmPose(); robot.gripperOpen = 1f; SetState(State.OpenGrip, "Opening gripper"); }
    }

    void UpdateOpenGrip()
    {
        robot.ReachTo(PlacementToolPoint(), PlacementToolRotation());
        if (robot.GripperOpening >= .95f && PlacementReached()) Release();
    }

    void UpdateRecover()
    {
        robot.MoveToHomePose();
        // Fold before turning the turret home so the extended forearm
        // does not sweep through the robot's head.
        if (!recoveryFolded) robot.SetJointAngle(0, recoveryYaw);
        bool settled = true;
        foreach (var joint in robot.joints)
            settled &= Mathf.Abs(Mathf.DeltaAngle(joint.actualAngle, joint.angle)) < 2f;
        if (settled && !recoveryFolded) { recoveryFolded = true; stateStartedAt = Time.time; }
        else if (settled && Time.time - stateStartedAt > .3f) { Clear(); Report("Task completed"); }
    }

    void LateUpdate()
    {
        Vector3 movement = transform.position - lastBasePosition; movement.y = 0f;
        if (robot && movement.sqrMagnitude > .000001f)
            robot.RollWheels(movement.magnitude * (Vector3.Dot(movement, transform.forward) < 0f ? -1f : 1f));
        lastBasePosition = transform.position;
    }

    void Grab()
    {
        if (!body || body.isKinematic) { CancelTask("Source is no longer pickable."); return; }
        graspGeometry.FingerContact(robot, fingerContactTolerance, out bool left, out bool right);
        if (!left || !right || SurfaceGap() > GrabLimit)
        { CancelTask("Visible finger contact was lost before attaching the object."); return; }
        Transform tip = robot.toolTip;
        gripOffset = Quaternion.Inverse(tip.rotation) * (source.position - tip.position);
        gripRotation = Quaternion.Inverse(tip.rotation) * source.rotation;
        carryRotation = Quaternion.Inverse(robot.transform.rotation) * tip.rotation;
        liftPoint = tip.position + Vector3.up * Mathf.Max(.1f, liftHeight);
        body.linearVelocity = Vector3.zero; body.angularVelocity = Vector3.zero;
        body.useGravity = false; body.isKinematic = true;
        source.SetParent(tip, true); grabbed = true; raised = false;
        SetState(State.Lift, "Lifting object");
    }

    void Release()
    {
        // The real arm must arrive first; never snap a remotely held object into place.
        source.SetParent(originalParent, true);
        source.localScale = originalScale;
        RestoreBody(); grabbed = false;
        recoveryFolded = false; recoveryYaw = robot.joints[0].actualAngle;
        SetState(State.Recover, "Object placed. Returning arm home");
    }

    float GrabLimit => Mathf.Clamp(grabDistance, MinGrabDistance, MaxGrabDistance);
    bool PlacementReached() => Vector3.Distance(source.position, placementPivot) <= PlacementPositionTolerance &&
        Quaternion.Angle(source.rotation, originalRotation) <= PlacementAngleTolerance;

    Vector3 CarryPoint() => robot.transform.TransformPoint(carryToolPosition);
    void Carry() => robot.ReachTo(CarryPoint(), robot.transform.rotation * carryRotation, .05f);
    Quaternion PlacementToolRotation() => originalRotation * Quaternion.Inverse(gripRotation);
    Vector3 PlacementToolPoint() => placementPivot - PlacementToolRotation() * gripOffset;

    void ResetReachProgress() { bestReachGap = float.PositiveInfinity; lastReachProgress = Time.time; }

    void StartSourceReach(Vector3 picked, bool useHover = true)
    {
        StopBase(); raised = !useHover; armYawAligned = false;
        Vector3 forward = picked - robot.transform.position; forward.y = 0f;
        Vector3 inward = graspFromTop ? Vector3.down : forward.normalized;
        armYawTarget = robot.joints[0].actualAngle;
        localContact = source.InverseTransformPoint(picked + inward * Mathf.Clamp(graspInset, .005f, .03f));
        graspRotation = graspFromTop || forward.sqrMagnitude < .0001f ?
            Quaternion.LookRotation(Vector3.down, robot.transform.forward) : Quaternion.LookRotation(forward.normalized, Vector3.up);
        ResetReachProgress(); SetState(State.Reach, "Aligning shoulder yaw with source");
    }

    string ReachFailure() => !armYawAligned ? "Shoulder yaw could not align. Yaw gap: " +
        Mathf.Abs(Mathf.DeltaAngle(robot.joints[0].actualAngle, armYawTarget)).ToString("F1") + " degrees. " + robot.ArmMotionStatus :
        "The gripper could not confirm two-finger contact. Collider gap: " + SurfaceGap().ToString("F3") +
        " m; visible mesh gap: " + (graspGeometry != null ? graspGeometry.Distance(robot.toolTip.position) : float.PositiveInfinity).ToString("F3") +
        " m; target gap: " + Vector3.Distance(robot.toolTip.position, source.TransformPoint(localContact)).ToString("F3") +
        " m. " + robot.ArmMotionStatus;

    void ReapproachSource()
    {
        if (reachRetries >= rejectedStandingPoints.Length) { CancelTask(ReachFailure()); return; }
        rejectedStandingPoints[reachRetries++] = standingPoint;
        manipulationYaw = reachRetries % 2 == 0 ? DefaultManipulationYaw : -DefaultManipulationYaw;
        robot.HoldCurrentArmPose(); robot.gripperOpen = 1f; gripContactFrames = 0; StopBase(); hasPath = false;
        SetState(State.ApproachSource, "Arm stalled; trying another floor approach (" + reachRetries + "/3). " + robot.ArmMotionStatus);
    }

    bool Navigate(Vector3 goal)
    {
        if (!hasPath || Vector3.Distance(goal, navigationGoal) > .15f)
        {
            var filter = new NavMeshQueryFilter { agentTypeID = agent.agentTypeID, areaMask = agent.areaMask };
            Vector3 localShoulder = robot.transform.InverseTransformPoint(robot.joints[1].pivot.position);
            // Side pickups permit any orientation. Downward pickups and placement
            // budget for the wrist behind the tip, using the intended tool direction.
            bool fixedOrientation = !returnToPlayer && (grabbed || graspFromTop);
            Vector3 toolForward = grabbed ? PlacementToolRotation() * Vector3.forward : Vector3.down;
            Vector3 reachTarget = fixedOrientation ? goal - toolForward * robot.WristToTipDistance : goal;
            float maxReach = (robot.ReachDistance - (fixedOrientation ? robot.WristToTipDistance : 0f)) * .95f;
            float height = reachTarget.y - (agent.nextPosition.y + localShoulder.y);
            float minimumDistance = Mathf.Max(.2f, agent.radius + .1f);
            float shoulderOffset = new Vector2(localShoulder.x, localShoulder.z).magnitude;
            float maximumDistance = returnToPlayer ? Mathf.Max(minimumDistance, interactDistance) :
                Mathf.Sqrt(Mathf.Max(0f, maxReach * maxReach - height * height)) + shoulderOffset;
            Vector3 toward = goal - transform.position; toward.y = 0f;
            float heading = Mathf.Atan2(-toward.x, -toward.z);
            float best = float.PositiveInfinity;
            NavMeshPath bestPath = null;
            for (int ring = 0; ring < 4; ring++)
            for (int i = 0; i < 12; i++)
            {
                if (!returnToPlayer && (Mathf.Abs(height) > maxReach || maximumDistance < minimumDistance)) continue;
                float distance = ring == 0 ? Mathf.Clamp(approachDistance, minimumDistance, maximumDistance) :
                    Mathf.Lerp(minimumDistance, maximumDistance, (ring - 1) * .5f);
                float angle = heading + i * Mathf.PI / 6f;
                Vector3 sample = new Vector3(reachTarget.x + Mathf.Sin(angle) * distance, agent.nextPosition.y,
                    reachTarget.z + Mathf.Cos(angle) * distance);
                if (!NavMesh.SamplePosition(sample, out NavMeshHit hit, .18f, filter) ||
                    Mathf.Abs(hit.position.y - agent.nextPosition.y) > .15f ||
                    FlatDistance(hit.position, goal) < minimumDistance) continue;
                bool rejected = false;
                if (!grabbed)
                    for (int previous = 0; previous < reachRetries; previous++)
                        rejected |= FlatDistance(hit.position, rejectedStandingPoints[previous]) < StandingPointRejectRadius;
                if (rejected) continue;
                Vector3 facing = goal - hit.position; facing.y = 0f;
                Quaternion rotation = ManipulationHeading(facing);
                Vector3 shoulder = hit.position + rotation * localShoulder;
                float armGap = Vector3.Distance(shoulder, reachTarget);
                if (!returnToPlayer && armGap > maxReach) continue;
                var path = new NavMeshPath();
                if (!agent.CalculatePath(hit.position, path) || path.status != NavMeshPathStatus.PathComplete) continue;
                float extensionError = armGap - maxReach * .8f;
                float cost = (returnToPlayer ? 0f : extensionError * extensionError) +
                    (hit.position - transform.position).sqrMagnitude * .04f;
                if (cost >= best) continue;
                best = cost; bestPath = path; standingPoint = hit.position;
            }
            if (bestPath == null || !agent.SetPath(bestPath))
            { CancelTask("No complete floor NavMesh path within the arm's reach."); return false; }
            navigationGoal = goal; hasPath = true;
        }
        if (!agent.pathPending && agent.hasPath && agent.pathStatus != NavMeshPathStatus.PathComplete)
        { CancelTask("The NavMesh path became incomplete."); return false; }
        agent.updateRotation = originalAgentRotation; agent.isStopped = false;
        return true;
    }

    bool Arrived() => hasPath && !agent.pathPending &&
        FlatDistance(transform.position, standingPoint) <= Mathf.Max(.08f, agent.stoppingDistance + .04f);

    bool Face(Vector3 point)
    {
        agent.isStopped = true; agent.updateRotation = false;
        Vector3 direction = point - transform.position; direction.y = 0f;
        if (direction.sqrMagnitude < .0001f) return true;
        Quaternion facing = ManipulationHeading(direction);
        transform.rotation = Quaternion.RotateTowards(transform.rotation, facing, Mathf.Max(20f, agent.angularSpeed) * Time.deltaTime);
        if (grabbed) Carry();
        return Quaternion.Angle(transform.rotation, facing) < 3f;
    }

    Quaternion ManipulationHeading(Vector3 direction) => direction.sqrMagnitude > .0001f ?
        Quaternion.LookRotation(direction) * Quaternion.Euler(0f, manipulationYaw, 0f) : transform.rotation;

    bool GraspPoint(out Vector3 point)
    {
        Physics.SyncTransforms();
        Bounds bounds = graspGeometry.Bounds;
        point = Vector3.zero; graspFromTop = false;
        if (!graspGeometry.IsUsable) return false;
        if (reachRetries % 2 == 1 || bounds.center.y < robot.joints[1].pivot.position.y - .15f)
        { graspFromTop = true; return TopPoint(out point); }
        // A horizontal side grip keeps tall toys reachable when placed on a bed.
        // Very low toys need a downward grip so the fingers clear the floor.
        float height = Mathf.Max(bounds.min.y + .05f, bounds.center.y);
        Vector3 direction = bounds.center - robot.transform.position; direction.y = 0f;
        if (bounds.size.y >= .12f && direction.sqrMagnitude > .0001f)
        {
            Vector3 centre = bounds.center; centre.y = height;
            float length = bounds.size.magnitude + .5f;
            if (graspGeometry.Raycast(new Ray(centre - direction.normalized * length, direction.normalized), length * 2f, out point))
                return true;
        }
        graspFromTop = true;
        return TopPoint(out point);
    }

    bool TopPoint(out Vector3 point)
    {
        Bounds bounds = graspGeometry.Bounds;
        // Prefer the centre of the visible toy over a small ear or decorative edge.
        Vector3 origin = new Vector3(bounds.center.x, bounds.max.y + .1f, bounds.center.z);
        if (graspGeometry.Raycast(new Ray(origin, Vector3.down), bounds.size.y + .2f, out point)) return true;
        point = Vector3.zero; float best = float.PositiveInfinity;
        for (int x = -1; x <= 1; x++) for (int z = -1; z <= 1; z++)
        {
            origin.x = bounds.center.x + bounds.extents.x * x * .6f;
            origin.z = bounds.center.z + bounds.extents.z * z * .6f;
            if (!graspGeometry.Raycast(new Ray(origin, Vector3.down), bounds.size.y + .2f, out Vector3 hit)) continue;
            float cost = (new Vector2(hit.x - bounds.center.x, hit.z - bounds.center.z)).sqrMagnitude;
            if (cost < best) { best = cost; point = hit; }
        }
        return !float.IsPositiveInfinity(best);
    }

    float SurfaceGap()
    {
        Physics.SyncTransforms(); float gap = float.PositiveInfinity;
        foreach (Collider shape in shapes)
        {
            if (!Solid(shape) || shape.attachedRigidbody != body) continue;
            if (shape is MeshCollider mesh && !mesh.convex)
            {
                Vector3 tip = robot.toolTip.position;
                Vector3[] aimPoints = { source.TransformPoint(localContact), shape.bounds.center };
                foreach (Vector3 aim in aimPoints)
                {
                    Vector3 direction = aim - tip;
                    if (direction.sqrMagnitude < .000001f) continue;
                    if (shape.Raycast(new Ray(tip, direction.normalized), out RaycastHit sideHit,
                        direction.magnitude + shape.bounds.size.magnitude))
                        gap = Mathf.Min(gap, Vector3.Distance(sideHit.point, tip));
                }
                Vector3 origin = tip + Vector3.up * .15f;
                if (shape.Raycast(new Ray(origin, Vector3.down), out RaycastHit hit, .3f))
                    gap = Mathf.Min(gap, Vector3.Distance(hit.point, tip));
            }
            else gap = Mathf.Min(gap, Vector3.Distance(robot.toolTip.position, shape.ClosestPoint(robot.toolTip.position)));
        }
        return gap;
    }

    static Bounds OwnedBounds(Transform root, Rigidbody owner, out bool found)
    {
        found = false; Bounds bounds = new Bounds();
        foreach (Collider shape in root.GetComponentsInChildren<Collider>())
        {
            if (!Solid(shape) || shape.attachedRigidbody != owner) continue;
            Encapsulate(ref bounds, ref found, shape.bounds);
        }
        return bounds;
    }

    static Vector3 DefaultPoint(Transform target, Transform place)
    {
        Rigidbody owner = place.GetComponentInParent<Rigidbody>();
        Transform root = owner ? owner.transform : place;
        Bounds bounds = new Bounds(); bool found = false;
        Rigidbody sourceBody = target ? target.GetComponentInParent<Rigidbody>() : null;
        foreach (Collider shape in root.GetComponentsInChildren<Collider>())
        {
            if (!Solid(shape) || shape.attachedRigidbody != owner ||
                (sourceBody && shape.attachedRigidbody == sourceBody)) continue;
            Encapsulate(ref bounds, ref found, shape.bounds);
        }
        return found ? new Vector3(bounds.center.x, bounds.max.y, bounds.center.z) : place.position;
    }

    bool Ready(out string reason)
    {
        if (!isActiveAndEnabled) reason = "RobotMove is disabled.";
        else if (!agent || !agent.isActiveAndEnabled || !agent.isOnNavMesh || !agent.updatePosition)
            reason = "Mobile mode needs an enabled agent on a baked NavMesh.";
        else if (!robot || !robot.isActiveAndEnabled || !robot.IsReady || !robot.toolTip) reason = "MobileManipulator is not ready.";
        else { reason = null; return true; }
        return false;
    }

    void StopBase()
    {
        if (!agent || !agent.isActiveAndEnabled || !agent.isOnNavMesh) return;
        agent.isStopped = true; agent.ResetPath(); agent.velocity = Vector3.zero;
    }

    void RestoreBody()
    {
        if (!body) return;
        body.useGravity = originalGravity; body.isKinematic = originalKinematic;
        if (!originalKinematic) { body.linearVelocity = Vector3.zero; body.angularVelocity = Vector3.zero; }
    }

    public override void CancelTask(string reason = "Task cancelled.")
    {
        if (!IsBusy) return;
        LastTaskError = reason; StopBase();
        if (grabbed && source)
        {
            source.SetParent(originalParent, true); source.SetPositionAndRotation(originalPosition, originalRotation);
            source.localScale = originalScale; RestoreBody();
        }
        if (robot) { robot.HoldCurrentArmPose(); robot.gripperOpen = originalGripper; }
        Clear(); Report("Task failed: " + reason);
    }

    void Clear()
    {
        StopBase();
        if (agent) agent.updateRotation = originalAgentRotation;
        if (robot) robot.heldObject = previousHeldObject;
        grabbed = false; hasPath = false; state = State.Idle;
        destination = null; DiscardSource();
    }

    void DiscardSource()
    {
        graspGeometry?.Dispose(); graspGeometry = null;
        source = null; body = null; shapes = null;
    }

    bool Reject(string reason) { LastTaskError = reason; Report("Task failed: " + reason); return false; }
    void SetState(State next, string status) { state = next; stateStartedAt = Time.time; Report(status); }
    public override void SetHeadAttentionTarget(Transform target) { if (robot) robot.SetHeadAttentionTarget(target); }
    public override void ClearHeadAttentionTarget(Transform target) { if (robot) robot.ClearHeadAttentionTarget(target); }
    static void Encapsulate(ref Bounds total, ref bool found, Bounds next)
    {
        if (found) total.Encapsulate(next); else total = next;
        found = true;
    }
    static bool Solid(Collider shape) => shape && shape.enabled && !shape.isTrigger && shape.gameObject.activeInHierarchy;
    static float FlatDistance(Vector3 a, Vector3 b) { a.y = b.y = 0f; return Vector3.Distance(a, b); }
    static bool Finite(Vector3 p) => float.IsFinite(p.x) && float.IsFinite(p.y) && float.IsFinite(p.z);
    void OnDisable() { if (IsBusy) CancelTask("RobotMove was disabled."); }
}
#endif
