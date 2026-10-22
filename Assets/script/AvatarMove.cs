// LEGACY (ground robot / humanoid avatar): disabled - the voice tasks now drive the claw drone
// (DroneMove + ClawDrone). Add LEGACY_GROUND_ROBOT to Player Settings > Scripting Define Symbols to restore.
#if LEGACY_GROUND_ROBOT
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.Animations.Rigging;

public class AvatarMove : MonoBehaviour
{
    public NavMeshAgent agent;

    public Transform target;
    public Transform destination;

    public Animator animator;

    public Transform rightHandTarget;
    public TwoBoneIKConstraint rightArmIK;
    public Transform rightHand;

    public Transform player;

    public float interactDistance = 1.5f;
    [Range(0.02f, 0.12f)] public float grabDistance = 0.08f;
    public float ikSpeed = 2f;
    public float playerForwardDistance = 3f;

    public float pickupApproachDistance = 0.35f;
    public float placementApproachDistance = 0.4f;
    public float handMoveSpeed = 0.8f;
    public float minimumReachTime = 0.55f;
    public float liftDuration = 0.8f;
    public float placementTolerance = 0.025f;
    public float navMeshSearchDistance = 2f;
    public float reachTimeout = 8f;
    public float taskTimeout = 60f;
    public float placementClearance = 0.002f;

    public bool IsBusy => taskActive || target != null;
    public event System.Action<string> TaskStatusChanged;
    public string LastTaskError { get; private set; } = string.Empty;

    private bool isGrabbed = false;
    private bool taskActive;
    private bool returnToPlayer;
    private bool waitingAtPlayer;
    private bool isLifting;
    private bool isPlacing;
    private bool isRecovering;
    private Vector3? requestedWalkingPoint;
    private Vector3 walkingPoint;
    private float taskStartTime;
    private float reachStartTime = -1f;

    private Transform originalParent;
    private Vector3 originalPosition;
    private Quaternion originalRotation;
    private Vector3 originalHandTargetPosition;
    private Quaternion originalHandTargetRotation;
    private Vector3 originalWorldScale;
    private Vector3 neutralShoulderLocalPosition;
    private Vector3 gripPivotOffset;
    private Quaternion gripRotationOffset;
    private Quaternion carryHandLocalRotation;
    private Vector3 liftStartHandPosition;
    private Vector3 placementPivot;
    private Quaternion placementRotation;
    private float manipulationStartTime;
    private float originalIKRotationWeight;
    private bool originalAgentRotation;
    private AvatarReachPose reachPose;
    private bool reachPoseReady;
    private Rigidbody carriedBody;
    private bool originalKinematic;
    private bool originalGravity;

    private Vector3 DestinationPosition => returnToPlayer ? player.position :
        placementPivot - (placementRotation * Quaternion.Inverse(gripRotationOffset)) * gripPivotOffset;
    private float ContactDistance => Mathf.Clamp(grabDistance, 0.02f, 0.12f);


    void Start()
    {
        ResolveReferences();
        // Serialized scenes may still contain the old 1.2 m setting.
        grabDistance = ContactDistance;
        if (agent != null)
            agent.autoBraking = true;

        if (target != null && !taskActive)
        {
            Transform initialTarget = target;
            target = null;
            StartTask(initialTarget, destination);
        }
    }


    void Update()
    {
        UpdateAnimation();

        if (!taskActive)
            return;

        if (isRecovering)
        {
            if (!ValidateReferences(out string recoveryReason) || !CheckAgent(out recoveryReason))
            {
                AbortTask(recoveryReason);
                return;
            }
            RecoverStandingPose();
            return;
        }

        if (target == null || (!returnToPlayer && destination == null))
        {
            AbortTask("Source or destination was removed.");
            return;
        }
        if (!ValidateReferences(out string reason) || !CheckAgent(out reason))
        {
            AbortTask(reason);
            return;
        }
        if (!waitingAtPlayer && Time.time - taskStartTime > Mathf.Max(1f, taskTimeout))
        {
            AbortTask("Task timed out. Check the NavMesh and whether the hand can reach the source.");
            return;
        }

        if (isLifting)
        {
            LiftItem();
        }
        else if (!isGrabbed)
        {
            MoveToTarget();
        }
        else
        {
            MoveToDestination();
        }
    }


    public void StartTask(
        Transform newTarget,
        Transform newDestination
    )
    {
        BeginTask(newTarget, newDestination, null);
    }

    public void StartTask(Transform newTarget, Transform newDestination, Vector3 surfacePoint)
    {
        TryStartTask(newTarget, newDestination, surfacePoint);
    }

    public bool TryStartTask(Transform newTarget, Transform newDestination, Vector3 surfacePoint)
    {
        if (newDestination == null)
            return RejectTask("Destination is missing.");
        if (!IsFinite(surfacePoint))
            return RejectTask("Destination surface point contains an invalid coordinate.");
        return BeginTask(newTarget, newDestination, surfacePoint);
    }

    bool BeginTask(Transform newTarget, Transform newDestination, Vector3? surfacePoint)
    {
        if (!isActiveAndEnabled || !gameObject.activeInHierarchy)
            return RejectTask("AvatarMove is disabled or inactive.");
        if (IsBusy)
            return RejectTask("An avatar task is already running.", true);
        if (newTarget == null)
            return RejectTask("Source object is missing.");
        // Direct callers may pass a child collider transform; move its physical root.
        Rigidbody sourceBody = newTarget.GetComponentInParent<Rigidbody>();
        if (sourceBody == null || sourceBody.isKinematic)
            return RejectTask("Source is not pickable (requires a non-kinematic Rigidbody).", true);
        newTarget = sourceBody.transform;
        if (!newTarget.gameObject.activeInHierarchy)
            return RejectTask("Source object is inactive.");
        if (newDestination != null && !newDestination.gameObject.activeInHierarchy)
            return RejectTask("Destination is inactive.");
        if (newTarget == transform || newTarget.IsChildOf(transform) || transform.IsChildOf(newTarget) ||
            (newDestination != null && (newDestination == newTarget || newDestination.IsChildOf(newTarget))))
            return RejectTask("Source belongs to the avatar or contains the destination.");
        if (newDestination == null && player == null)
            return RejectTask("Returning an object requires a player reference.");

        ResolveReferences();
        if (!ValidateReferences(out string reason) || !CheckAgent(out reason))
            return RejectTask(reason);

        Vector3 requestedPlacementPoint = surfacePoint ??
            (newDestination != null ? GetDefaultDestinationPoint(newTarget, newDestination) : Vector3.zero);

        if (reachPose == null)
            reachPose = animator.GetComponent<AvatarReachPose>();
        if (reachPose == null)
            reachPose = animator.gameObject.AddComponent<AvatarReachPose>();
        reachPoseReady = reachPose.Initialize(animator, rightArmIK);
        if (animator.isHuman && !reachPoseReady)
            return RejectTask("The humanoid body reach rig could not be initialized. Check its hips, spine and RigBuilder.");

        LastTaskError = string.Empty;
        target = newTarget;
        destination = newDestination;
        returnToPlayer = newDestination == null;
        originalParent = target.parent;
        originalPosition = target.position;
        originalRotation = target.rotation;
        originalWorldScale = target.lossyScale;
        originalHandTargetPosition = rightHandTarget.localPosition;
        originalHandTargetRotation = rightHandTarget.localRotation;
        originalIKRotationWeight = rightArmIK.data.targetRotationWeight;
        originalAgentRotation = agent.updateRotation;
        neutralShoulderLocalPosition = transform.InverseTransformPoint(rightArmIK.data.root.position);
        placementPivot = GetPlacementPosition(newTarget, requestedPlacementPoint);
        placementRotation = newTarget.rotation;
        grabDistance = ContactDistance;
        carriedBody = target.GetComponent<Rigidbody>();
        isGrabbed = false;
        taskActive = true;
        waitingAtPlayer = false;
        isLifting = isPlacing = isRecovering = false;
        requestedWalkingPoint = null;
        reachStartTime = -1f;
        taskStartTime = Time.time;
        rightArmIK.weight = 0f;

        if (!SetWalkingDestination(GetGraspPoint()))
            return false;

        Debug.Log("Task started: " + target.name);
        ReportTaskStatus("Task started");
        return true;
    }

    Vector3 GetPlacementPosition(Transform source, Vector3 hitPoint)
    {
        // Only offset the toy's collider bottom above the actual hit point.
        // No destination surface search or placement stability checks.
        Physics.SyncTransforms();
        Rigidbody body = source.GetComponent<Rigidbody>();
        Bounds bounds = new Bounds();
        bool found = false;
        foreach (Collider shape in source.GetComponentsInChildren<Collider>())
        {
            if (!shape.enabled || shape.isTrigger || !shape.gameObject.activeInHierarchy ||
                shape.attachedRigidbody != body)
                continue;
            if (found)
                bounds.Encapsulate(shape.bounds);
            else
                bounds = shape.bounds;
            found = true;
        }
        if (!found)
            return hitPoint + Vector3.up * Mathf.Max(0f, placementClearance);
        return new Vector3(hitPoint.x + source.position.x - bounds.center.x,
            hitPoint.y + source.position.y - bounds.min.y + Mathf.Max(0f, placementClearance),
            hitPoint.z + source.position.z - bounds.center.z);
    }

    Vector3 GetDefaultDestinationPoint(Transform source, Transform surface)
    {
        // The old two-argument API has no vision hit. Furniture pivots may be
        // outside their geometry, so use their own solid colliders as the hint.
        Rigidbody body = surface.GetComponentInParent<Rigidbody>();
        Transform root = body != null ? body.transform : surface;
        Bounds bounds = new Bounds();
        bool found = false;
        int uiLayer = LayerMask.NameToLayer("UI");
        foreach (Collider shape in root.GetComponentsInChildren<Collider>())
        {
            if (!shape.enabled || shape.isTrigger || !shape.gameObject.activeInHierarchy ||
                shape.gameObject.layer == uiLayer || shape.transform == source || shape.transform.IsChildOf(source) ||
                (body != null ? shape.attachedRigidbody != body : shape.attachedRigidbody != null))
                continue;
            if (found)
                bounds.Encapsulate(shape.bounds);
            else
                bounds = shape.bounds;
            found = true;
        }
        return found ? new Vector3(bounds.center.x, bounds.max.y, bounds.center.z) : surface.position;
    }

    void MoveToTarget()
    {
        Vector3 graspPoint = GetGraspPoint();
        float distance = GetFlatDistance(transform.position, graspPoint);
        float pickupDistance = Mathf.Max(0.15f, pickupApproachDistance);
        if (distance > pickupDistance && reachStartTime < 0f && !ReachedWalkingPoint(graspPoint))
        {
            if (!SetWalkingDestination(graspPoint))
                return;
            rightArmIK.weight = Mathf.MoveTowards(rightArmIK.weight, 0f, Time.deltaTime * ikSpeed);
            if (reachPoseReady)
                reachPose.ReachToward(graspPoint, 0f);
        }
        else
        {
            agent.isStopped = true;
            agent.updateRotation = false;
            ReachAndGrab();
        }
    }


    void ReachAndGrab()
    {
        if (reachStartTime < 0f)
        {
            reachStartTime = Time.time;
            Debug.Log("Reaching for: " + target.name);
            ReportTaskStatus("Picking up object");
        }
        Vector3 graspPoint = GetGraspPoint();
        FacePoint(graspPoint);
        animator.SetFloat("Speed", 0f);
        // Let the walking-to-idle blend finish before planting the feet to bend.
        if (Time.time - reachStartTime < 0.25f)
        {
            if (reachPoseReady)
                reachPose.ReachToward(graspPoint, 0f);
            return;
        }
        MoveHandToward(graspPoint, rightHand.rotation, 1f);
        float handDistance = DistanceToObjectSurface(rightHand.position);
        if (Time.time - reachStartTime >= Mathf.Max(0.2f, minimumReachTime) &&
            rightArmIK.weight >= 0.95f && handDistance <= ContactDistance)
        {
            GrabItem();
            return;
        }
        if (Time.time - reachStartTime > Mathf.Max(1f, reachTimeout))
            AbortTask("Hand cannot touch " + target.name + ". Surface gap: " + handDistance.ToString("F2") +
                " m. Check the body reach rig and whether the NavMesh permits a closer approach.");
    }


    void GrabItem()
    {
        // Recheck in case the source became stationary while the avatar approached.
        if (carriedBody == null || carriedBody.isKinematic)
        {
            AbortTask("Source is no longer pickable (requires a non-kinematic Rigidbody).");
            return;
        }
        // Preserve the actual contact pose. Never snap the object's pivot to the hand.
        gripPivotOffset = Quaternion.Inverse(rightHand.rotation) * (target.position - rightHand.position);
        gripRotationOffset = Quaternion.Inverse(rightHand.rotation) * target.rotation;
        carryHandLocalRotation = Quaternion.Inverse(transform.rotation) * rightHand.rotation;
        liftStartHandPosition = rightHand.position;
        manipulationStartTime = Time.time;
        isLifting = true;
        var armData = rightArmIK.data;
        armData.targetRotationWeight = 1f;
        rightArmIK.data = armData;
        rightHandTarget.rotation = rightHand.rotation;
        // Parenting alone does not stop gravity acting on a dynamic Rigidbody.
        if (carriedBody != null)
        {
            originalKinematic = carriedBody.isKinematic;
            originalGravity = carriedBody.useGravity;
            if (!carriedBody.isKinematic)
            {
                carriedBody.linearVelocity = Vector3.zero;
                carriedBody.angularVelocity = Vector3.zero;
            }
            carriedBody.isKinematic = true;
            carriedBody.useGravity = false;
        }
        isGrabbed = true;
        requestedWalkingPoint = null;

        target.SetParent(
            rightHand,
            true
        );

        Debug.Log(
            "Grabbed: " +
            target.name
        );
        ReportTaskStatus("Lifting object");
    }

    void LiftItem()
    {
        agent.isStopped = true;
        float progress = Mathf.Clamp01((Time.time - manipulationStartTime) / Mathf.Max(0.3f, liftDuration));
        Vector3 handGoal = Vector3.Lerp(liftStartHandPosition, CarryHandPosition(), Mathf.SmoothStep(0f, 1f, progress));
        MoveHandToward(handGoal, transform.rotation * carryHandLocalRotation, 1f - progress);
        if (progress >= 1f && Vector3.Distance(rightHand.position, handGoal) <= ContactDistance)
        {
            isLifting = false;
            agent.updateRotation = originalAgentRotation;
            ReportTaskStatus("Carrying object");
            SetWalkingDestination(returnToPlayer ? player.position + player.forward * playerForwardDistance : DestinationPosition);
        }
        else if (Time.time - manipulationStartTime > Mathf.Max(2f, reachTimeout))
            AbortTask("The hand could not lift the object into its carry pose.");
    }


    void MoveToDestination()
    {
        if (isPlacing)
        {
            ReachAndPlace();
            return;
        }
        MoveHandToward(CarryHandPosition(), transform.rotation * carryHandLocalRotation, 0f);
        if (returnToPlayer)
        {
            ReturnToPlayer();
            return;
        }


        float distance =
            GetFlatDistance(
                transform.position,
                DestinationPosition
            );


        if (distance > Mathf.Max(0.15f, placementApproachDistance) && !ReachedWalkingPoint(DestinationPosition))
        {
            SetWalkingDestination(DestinationPosition);
        }
        else
        {
            agent.isStopped = true;
            agent.updateRotation = false;
            isPlacing = true;
            manipulationStartTime = Time.time;
            ReportTaskStatus("Reaching to place object");
        }
    }


    void ReturnToPlayer()
    {
        if (player == null)
        {
            AbortTask("The player reference was removed while returning the object.");
            return;
        }


        Vector3 destinationPosition =
            player.position +
            player.forward *
            playerForwardDistance;


        float distance =
            GetFlatDistance(
                transform.position,
                destinationPosition
            );


        if (distance >
            interactDistance)
        {
            if (waitingAtPlayer)
                taskStartTime = Time.time;
            waitingAtPlayer = false;
            if (ReachedWalkingPoint(destinationPosition))
            {
                AbortTask("The NavMesh ends too far from the player return point.");
                return;
            }
            SetWalkingDestination(destinationPosition);
        }
        else
        {
            agent.isStopped = true;
            if (!waitingAtPlayer)
            {
                Debug.Log("Returned to player; holding: " + target.name);
                ReportTaskStatus("Holding object near player");
            }
            waitingAtPlayer = true;
        }
    }


    void PlaceItem()
    {
        // Release at the calculated surface pose without support/stability checks.
        agent.ResetPath();
        agent.isStopped = true;
        agent.velocity = Vector3.zero;
        target.SetParent(originalParent, true);
        target.SetPositionAndRotation(placementPivot, placementRotation);
        RestoreObjectScale();
        Physics.SyncTransforms();
        RestoreBody();
        isGrabbed = false;
        isPlacing = false;
        isRecovering = true;
        manipulationStartTime = Time.time;
        Debug.Log("Item placed on " + destination.name + " at " + placementPivot);
        ReportTaskStatus("Object placed. Returning to standing pose");
    }

    void ReachAndPlace()
    {
        agent.isStopped = true;
        Quaternion handRotation = placementRotation * Quaternion.Inverse(gripRotationOffset);
        Vector3 handGoal = placementPivot - handRotation * gripPivotOffset;
        FacePoint(handGoal);
        float elapsed = Time.time - manipulationStartTime;
        animator.SetFloat("Speed", 0f);
        if (elapsed < 0.25f)
        {
            MoveHandToward(CarryHandPosition(), transform.rotation * carryHandLocalRotation, 0f);
            return;
        }
        MoveHandToward(handGoal, handRotation, 1f);

        if (elapsed >= Mathf.Max(0.2f, minimumReachTime) &&
            Vector3.Distance(target.position, placementPivot) <= Mathf.Clamp(placementTolerance, 0.005f, 0.04f) &&
            Quaternion.Angle(target.rotation, placementRotation) <= 3f)
        {
            PlaceItem();
            return;
        }
        if (elapsed > Mathf.Max(1f, reachTimeout))
            AbortTask("The hand cannot reach the destination pose. Hand gap: " +
                Vector3.Distance(rightHand.position, handGoal).ToString("F2") +
                " m. A closer NavMesh approach is required; the object was not remotely placed.");
    }

    void RecoverStandingPose()
    {
        agent.isStopped = true;
        rightArmIK.weight = Mathf.MoveTowards(rightArmIK.weight, 0f, Mathf.Max(1f, ikSpeed) * Time.deltaTime);
        rightHandTarget.localPosition = Vector3.Lerp(rightHandTarget.localPosition, originalHandTargetPosition,
            Mathf.Clamp01(Time.deltaTime * Mathf.Max(1f, ikSpeed)));
        rightHandTarget.localRotation = Quaternion.Slerp(rightHandTarget.localRotation, originalHandTargetRotation,
            Mathf.Clamp01(Time.deltaTime * Mathf.Max(1f, ikSpeed)));
        if (reachPoseReady)
            reachPose.ReachToward(rightHandTarget.position, 0f);
        if (Time.time - manipulationStartTime >= 0.8f && rightArmIK.weight <= 0.001f)
        {
            ClearTask();
            ReportTaskStatus("Task completed");
        }
    }

    void MoveHandToward(Vector3 goal, Quaternion rotation, float bodyWeight)
    {
        rightArmIK.weight = Mathf.MoveTowards(rightArmIK.weight, 1f, Mathf.Max(1f, ikSpeed) * Time.deltaTime);
        rightHandTarget.position = Vector3.MoveTowards(rightHandTarget.position, goal,
            Mathf.Max(0.1f, handMoveSpeed) * Time.deltaTime);
        rightHandTarget.rotation = Quaternion.RotateTowards(rightHandTarget.rotation, rotation, 180f * Time.deltaTime);
        if (reachPoseReady)
            reachPose.ReachToward(goal, bodyWeight);
    }

    Vector3 CarryHandPosition()
    {
        float arm = ArmLength();
        return transform.TransformPoint(neutralShoulderLocalPosition) +
            transform.forward * (arm * 0.6f) - Vector3.up * (arm * 0.4f);
    }

    float ArmLength()
    {
        return Mathf.Max(0.1f, Vector3.Distance(rightArmIK.data.root.position, rightArmIK.data.mid.position) +
            Vector3.Distance(rightArmIK.data.mid.position, rightHand.position));
    }

    Vector3 GetGraspPoint()
    {
        Physics.SyncTransforms();
        Vector3 from = rightArmIK.data.root.position;
        Vector3 point = target.position;
        float nearest = float.PositiveInfinity;
        Rigidbody sourceBody = target.GetComponent<Rigidbody>();
        foreach (Collider shape in target.GetComponentsInChildren<Collider>())
        {
            if (!shape.enabled || shape.isTrigger || !shape.gameObject.activeInHierarchy ||
                (sourceBody != null && shape.attachedRigidbody != sourceBody))
                continue;
            if (!TryGetSurfacePoint(shape, from, out Vector3 candidate))
                continue;
            float distance = (candidate - from).sqrMagnitude;
            if (distance < nearest)
            {
                nearest = distance;
                point = candidate;
            }
        }
        return point;
    }

    float DistanceToObjectSurface(Vector3 handPoint)
    {
        Physics.SyncTransforms();
        float nearest = float.PositiveInfinity;
        Rigidbody sourceBody = target.GetComponent<Rigidbody>();
        foreach (Collider shape in target.GetComponentsInChildren<Collider>())
        {
            if (!shape.enabled || shape.isTrigger || !shape.gameObject.activeInHierarchy ||
                (sourceBody != null && shape.attachedRigidbody != sourceBody))
                continue;
            // A non-convex mesh's bounding box may contain empty space.
            Vector3 from = shape is MeshCollider mesh && !mesh.convex ? rightArmIK.data.root.position : handPoint;
            if (!TryGetSurfacePoint(shape, from, out Vector3 point))
                continue;
            nearest = Mathf.Min(nearest, Vector3.Distance(handPoint, point));
        }
        return nearest;
    }

    bool TryGetSurfacePoint(Collider shape, Vector3 from, out Vector3 point)
    {
        point = Vector3.zero;
        if (shape is BoxCollider || shape is SphereCollider || shape is CapsuleCollider ||
            shape is MeshCollider convexMesh && convexMesh.convex)
        {
            point = shape.ClosestPoint(from);
            return true;
        }
        if (!(shape is MeshCollider))
            return false;
        Bounds bounds = shape.bounds;
        Vector3[] offsets = { Vector3.zero, Vector3.up, Vector3.down, Vector3.left,
            Vector3.right, Vector3.forward, Vector3.back };
        float nearest = float.PositiveInfinity;
        bool found = false;
        foreach (Vector3 offset in offsets)
        {
            Vector3 direction = bounds.center + Vector3.Scale(bounds.extents, offset) * 0.8f - from;
            if (direction.sqrMagnitude < 0.000001f ||
                !shape.Raycast(new Ray(from, direction.normalized), out RaycastHit hit,
                    direction.magnitude + bounds.size.magnitude))
                continue;
            float distance = (hit.point - from).sqrMagnitude;
            if (distance >= nearest)
                continue;
            nearest = distance;
            point = hit.point;
            found = true;
        }
        return found;
    }

    void RestoreObjectScale()
    {
        // Preserve size even when the hand or original parent has a different scale.
        target.localScale = Vector3.one;
        Vector3 unitScale = target.lossyScale;
        target.localScale = new Vector3(
            Mathf.Abs(unitScale.x) > 0.00001f ? originalWorldScale.x / unitScale.x : 1f,
            Mathf.Abs(unitScale.y) > 0.00001f ? originalWorldScale.y / unitScale.y : 1f,
            Mathf.Abs(unitScale.z) > 0.00001f ? originalWorldScale.z / unitScale.z : 1f);
    }


    void UpdateAnimation()
    {
        if (animator == null ||
            agent == null || !agent.isActiveAndEnabled || !agent.isOnNavMesh)
            return;


        animator.SetFloat(
            "Speed",
            agent.velocity.magnitude
        );
    }


    float GetFlatDistance(
        Vector3 a,
        Vector3 b
    )
    {
        a.y = 0f;
        b.y = 0f;

        return Vector3.Distance(
            a,
            b
        );
    }

    void ResolveReferences()
    {
        if (agent == null)
            agent = GetComponent<NavMeshAgent>();
        if (animator == null)
            animator = GetComponentInChildren<Animator>();
        // Use the assigned right-arm constraint, never an arbitrary left/right constraint.
        if (rightArmIK != null)
        {
            if (rightHandTarget == null)
                rightHandTarget = rightArmIK.data.target;
            if (rightHand == null)
                rightHand = rightArmIK.data.tip;
        }
    }

    bool ValidateReferences(out string reason)
    {
        if (agent == null)
            reason = "NavMeshAgent reference is missing.";
        else if (animator == null)
            reason = "Animator reference is missing.";
        else if (rightArmIK == null)
            reason = "Right-arm IK reference is missing.";
        else if (rightHandTarget == null)
            reason = "Right-hand target reference is missing.";
        else if (rightHand == null)
            reason = "Right-hand reference is missing.";
        else if (!animator.isActiveAndEnabled)
            reason = "Animator is disabled or inactive.";
        else if (!rightArmIK.isActiveAndEnabled)
            reason = "Right-arm IK is disabled or inactive.";
        else if (rightArmIK.data.root == null || rightArmIK.data.mid == null)
            reason = "Right-arm IK root or middle bone is missing.";
        else if (rightArmIK.data.tip != rightHand)
            reason = "Right-hand reference does not match the IK tip.";
        else if (rightArmIK.data.target != rightHandTarget)
            reason = "Right-hand target does not match the IK target.";
        else
            reason = null;
        return reason == null;
    }

    bool CheckAgent(out string reason)
    {
        if (agent == null)
            reason = "NavMeshAgent reference is missing.";
        else if (!agent.isActiveAndEnabled)
            reason = "NavMeshAgent is disabled or inactive.";
        else if (!agent.isOnNavMesh)
            reason = "NavMeshAgent is not on a baked NavMesh.";
        else
            reason = null;
        return reason == null;
    }

    bool SetWalkingDestination(Vector3 worldPoint)
    {
        if (!IsFinite(worldPoint))
        {
            AbortTask("Navigation point is invalid.");
            return false;
        }
        if (!requestedWalkingPoint.HasValue || Vector3.Distance(requestedWalkingPoint.Value, worldPoint) > 0.2f)
        {
            // Project an elevated toy/table point to a nearby point at the agent's walking height.
            Vector3 direction = worldPoint - transform.position;
            direction.y = 0f;
            float standOff = returnToPlayer ? 0f : Mathf.Max(0.15f,
                isGrabbed ? placementApproachDistance : pickupApproachDistance);
            Vector3 approachPoint = worldPoint - direction.normalized * standOff;
            Vector3 groundPoint = new Vector3(approachPoint.x, agent.nextPosition.y, approachPoint.z);
            NavMeshQueryFilter filter = new NavMeshQueryFilter { agentTypeID = agent.agentTypeID, areaMask = agent.areaMask };
            if (!TryFindWalkingPath(groundPoint, worldPoint, filter, out Vector3 standingPoint, out NavMeshPath path) ||
                !agent.SetPath(path))
            {
                AbortTask("No reachable NavMesh standing point near " + worldPoint + ".");
                return false;
            }
            requestedWalkingPoint = worldPoint;
            walkingPoint = standingPoint;
        }
        if (!agent.pathPending && agent.hasPath && agent.pathStatus != NavMeshPathStatus.PathComplete)
        {
            AbortTask("The NavMesh path became incomplete.");
            return false;
        }
        agent.updateRotation = originalAgentRotation;
        agent.isStopped = false;
        return true;
    }

    bool TryFindWalkingPath(Vector3 preferredPoint, Vector3 handGoal, NavMeshQueryFilter filter,
        out Vector3 standingPoint, out NavMeshPath bestPath)
    {
        standingPoint = Vector3.zero;
        bestPath = null;
        float search = Mathf.Max(0.1f, navMeshSearchDistance);
        float bestDistance = float.PositiveInfinity;
        bool placingObject = isGrabbed && !returnToPlayer;
        // Sampling beneath a bed/table can otherwise choose its disconnected top.
        // Search nearby floor positions with complete paths, without moving the agent there.
        for (int ring = 0; ring <= 4; ring++)
        {
            int directions = ring == 0 ? 1 : 8;
            for (int i = 0; i < directions; i++)
            {
                float angle = i * Mathf.PI * 2f / directions;
                Vector3 sample = preferredPoint + new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * (search * ring / 4f);
                if (!NavMesh.SamplePosition(sample, out NavMeshHit hit, Mathf.Min(0.5f, search), filter) ||
                    Mathf.Abs(hit.position.y - agent.nextPosition.y) > Mathf.Max(0.15f, agent.height * 0.15f))
                    continue;
                float distance = (hit.position - preferredPoint).sqrMagnitude;
                if (placingObject)
                {
                    // Judge the shoulder AFTER walking and facing the hand goal,
                    // rather than favouring a nearby but poorly aligned floor point.
                    Vector3 facing = handGoal - hit.position;
                    facing.y = 0f;
                    Quaternion heading = facing.sqrMagnitude > 0.0001f
                        ? Quaternion.LookRotation(facing) : transform.rotation;
                    Vector3 shoulder = hit.position + heading * Vector3.Scale(neutralShoulderLocalPosition, transform.lossyScale);
                    distance = (handGoal - shoulder).sqrMagnitude + distance * 0.01f;
                }
                if (distance >= bestDistance)
                    continue;
                NavMeshPath path = new NavMeshPath();
                if (!agent.CalculatePath(hit.position, path) || path.status != NavMeshPathStatus.PathComplete)
                    continue;
                bestDistance = distance;
                standingPoint = hit.position;
                bestPath = path;
                if (ring == 0 && !placingObject)
                    return true;
            }
        }
        return bestPath != null;
    }

    bool ReachedWalkingPoint(Vector3 currentGoal)
    {
        return requestedWalkingPoint.HasValue && Vector3.Distance(requestedWalkingPoint.Value, currentGoal) <= 0.2f &&
            !agent.pathPending &&
            GetFlatDistance(transform.position, walkingPoint) <= Mathf.Max(0.1f, agent.stoppingDistance + 0.05f);
    }

    void FacePoint(Vector3 point)
    {
        Vector3 direction = point - transform.position;
        direction.y = 0f;
        if (direction.sqrMagnitude > 0.0001f)
            transform.rotation = Quaternion.RotateTowards(transform.rotation, Quaternion.LookRotation(direction),
                Mathf.Max(1f, agent.angularSpeed) * Time.deltaTime);
    }

    void RestoreBody()
    {
        if (carriedBody == null || !isGrabbed)
            return;
        carriedBody.useGravity = originalGravity;
        carriedBody.isKinematic = originalKinematic;
        if (!originalKinematic)
        {
            carriedBody.linearVelocity = Vector3.zero;
            carriedBody.angularVelocity = Vector3.zero;
        }
    }

    void AbortTask(string reason)
    {
        LastTaskError = reason;
        Debug.LogError("Avatar task cancelled: " + reason);
        if (agent != null && agent.isActiveAndEnabled && agent.isOnNavMesh)
        {
            agent.isStopped = true;
            agent.ResetPath();
        }
        if (isGrabbed && target != null)
        {
            target.SetParent(originalParent, true);
            target.SetPositionAndRotation(originalPosition, originalRotation);
            RestoreObjectScale();
        }
        RestoreBody();
        ClearTask();
        ReportTaskStatus("Task failed: " + reason);
    }

    bool RejectTask(string reason, bool warning = false)
    {
        LastTaskError = reason;
        if (warning)
            Debug.LogWarning("Avatar task rejected: " + reason);
        else
            Debug.LogError("Avatar task rejected: " + reason);
        ReportTaskStatus("Task failed: " + reason);
        return false;
    }

    void ReportTaskStatus(string status)
    {
        // UI callbacks must not interrupt the existing movement/physics cleanup.
        try
        {
            TaskStatusChanged?.Invoke(status);
        }
        catch (System.Exception exception)
        {
            Debug.LogWarning("Avatar task feedback: " + exception.Message);
        }
    }

    void ClearTask()
    {
        if (reachPoseReady)
            reachPose.ResetPose();
        if (rightArmIK != null)
        {
            rightArmIK.weight = 0f;
            var armData = rightArmIK.data;
            armData.targetRotationWeight = originalIKRotationWeight;
            rightArmIK.data = armData;
        }
        if (rightHandTarget != null)
        {
            rightHandTarget.localPosition = originalHandTargetPosition;
            rightHandTarget.localRotation = originalHandTargetRotation;
        }
        if (agent != null)
            agent.updateRotation = originalAgentRotation;
        if (animator != null)
            animator.SetFloat("Speed", 0f);
        isGrabbed = false;
        taskActive = false;
        waitingAtPlayer = false;
        isLifting = isPlacing = isRecovering = false;
        returnToPlayer = false;
        target = null;
        destination = null;
        requestedWalkingPoint = null;
        carriedBody = null;
        originalParent = null;
        reachStartTime = -1f;
    }

    bool IsFinite(Vector3 point)
    {
        return !float.IsNaN(point.x) && !float.IsInfinity(point.x) &&
            !float.IsNaN(point.y) && !float.IsInfinity(point.y) &&
            !float.IsNaN(point.z) && !float.IsInfinity(point.z);
    }

    void OnDisable()
    {
        if (taskActive)
            AbortTask("AvatarMove was disabled.");
    }
}
#endif
