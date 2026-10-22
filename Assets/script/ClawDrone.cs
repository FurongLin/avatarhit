using UnityEngine;

// Drone hardware: smooth flight, rotor spin, body tilt, winch cable and three-finger claw.
// Binds to the hierarchy made by Tools/Robots/Generate Claw Drone Robot.
// Only the DroneBody child tilts; the root stays upright so the cable always hangs vertically.
[DefaultExecutionOrder(110), DisallowMultipleComponent]
public class ClawDrone : MonoBehaviour
{
    [Header("Flight")]
    public float maxSpeed = 1.2f;
    public float verticalSpeed = .8f;
    public float acceleration = 2.5f;
    public float yawSpeed = 120f;
    [Range(0, 25)] public float maxTilt = 12f;
    public float hoverBob = .012f;
    public float rotorSpeed = 1800f;

    [Header("Collision volume (root space)")]
    public Vector3 bodyCenter = new Vector3(0f, .16f, 0f);
    public Vector3 bodyHalfExtents = new Vector3(.52f, .25f, .52f);
    [Tooltip("Radius of the hanging claw used for obstacle checks.")]
    public float clawRadius = .2f;
    public LayerMask obstacleLayers = ~0;

    [Header("Winch")]
    public float minCableLength = .12f;
    public float maxCableLength = 1.6f;
    public float winchSpeed = .45f;
    [Tooltip("Target cable length; the winch moves toward it at Winch Speed.")]
    public float cableLength = .4f;

    [Header("Claw")]
    [Range(0, 1)] public float gripperOpen = 1f;
    public float fingerOpenAngle = -30f;
    public float fingerClosedAngle = 20f;
    public float fingerSpeed = 90f;

    [Header("Attention")]
    public Transform user;
    public bool lookAtUser = true;

    [HideInInspector] public Transform body, winchOrigin, clawHub, clawTip;
    [HideInInspector] public Transform[] fingerPivots, fingerTips, rotors;
    [HideInInspector] public LineRenderer cable;

    public bool IsReady => body && winchOrigin && clawHub && clawTip && Valid(fingerPivots) && Valid(fingerTips);
    public float CableLength => actualCable;
    public float GripperOpening => actualGrip;
    public Vector3 Velocity => velocity;
    public bool IsFlying => hasFlightTarget;
    public Vector3 FlightTarget => flightTarget;
    public bool Arrived => !hasFlightTarget || ((flightTarget - transform.position).sqrMagnitude < .0001f && velocity.sqrMagnitude < .0004f);
    public bool CableSettled => Mathf.Abs(actualCable - TargetCable) < .004f;
    public float TargetCable => Mathf.Clamp(cableLength, minCableLength, maxCableLength);
    // Root-space height of the winch exit; cable length is measured downward from here.
    public float WinchHeight => winchOrigin ? transform.InverseTransformPoint(winchOrigin.position).y - bobOffset : -.08f;
    public float ClawTipDepth => clawHub && clawTip ? clawHub.position.y - clawTip.position.y : .2f;
    public Quaternion BodyOrientation => Quaternion.Euler(0f, transform.eulerAngles.y, 0f);

    public Transform HeadAttentionTarget { get; private set; }
    public void SetHeadAttentionTarget(Transform target) { HeadAttentionTarget = target; }
    public void ClearHeadAttentionTarget(Transform target) { if (HeadAttentionTarget == target) HeadAttentionTarget = null; }

    Vector3 velocity, flightTarget, bodyRestPosition;
    Quaternion bodyRestRotation;
    bool hasFlightTarget, hasYawTarget, bound;
    float yawTarget, actualCable, actualGrip = 1f, bobOffset, rotorAngle;

    void Reset() => Bind();
    void Awake() => Bind();

    public bool Bind()
    {
        body = transform.Find("DroneBody");
        winchOrigin = body ? body.Find("WinchOrigin") : null;
        clawHub = transform.Find("ClawHub");
        cable = GetComponent<LineRenderer>();
        if (!body || !clawHub || !winchOrigin) { bound = false; return false; }
        fingerPivots = new Transform[3]; fingerTips = new Transform[3];
        for (int i = 0; i < 3; i++)
        {
            fingerPivots[i] = clawHub.Find("FingerPivot_" + i);
            fingerTips[i] = fingerPivots[i] ? fingerPivots[i].Find("LowerTip") : null;
        }
        rotors = new Transform[4];
        for (int i = 0; i < 4; i++) rotors[i] = body.Find("RotorPivot_" + i);
        clawTip = clawHub.Find("ClawTip");
        if (!clawTip)
        {
            clawTip = new GameObject("ClawTip").transform;
            clawTip.SetParent(clawHub, false);
        }
        // The point the closed fingertips meet, used as the grasp reference.
        clawTip.localPosition = new Vector3(0f, -.2f, 0f);
        bodyRestPosition = body.localPosition; bodyRestRotation = body.localRotation;
        actualCable = Mathf.Max(minCableLength, transform.InverseTransformPoint(winchOrigin.position).y -
            transform.InverseTransformPoint(clawHub.position).y);
        cableLength = actualCable;
        yawTarget = transform.eulerAngles.y;
        bound = true;
        return IsReady;
    }

    public void FlyTo(Vector3 worldPosition)
    {
        flightTarget = worldPosition; hasFlightTarget = true;
    }

    public void Hover()
    {
        flightTarget = transform.position; hasFlightTarget = true; velocity = Vector3.zero;
    }

    public void FaceYaw(float worldYaw) { yawTarget = worldYaw; hasYawTarget = true; }
    public void FaceDirection(Vector3 direction)
    {
        direction.y = 0f;
        if (direction.sqrMagnitude > .0001f) FaceYaw(Quaternion.LookRotation(direction).eulerAngles.y);
    }
    public void ReleaseYaw() => hasYawTarget = false;
    public bool YawSettled => Mathf.Abs(Mathf.DeltaAngle(transform.eulerAngles.y, yawTarget)) < 3f;

    // World positions of a finger's tip end and middle, for contact checks.
    public Vector3 FingerTipPoint(int i) => fingerTips[i].TransformPoint(0f, -.5f, 0f);
    public Vector3 FingerMidPoint(int i) => fingerTips[i].position;

    void Update()
    {
        if (!bound && !Bind()) return;
        float dt = Time.deltaTime;
        if (dt <= 0f) return;
        Vector3 previousVelocity = velocity;
        UpdateFlight(dt);
        UpdateYaw(dt);
        UpdateBodyVisuals(dt, (velocity - previousVelocity) / dt);
        actualCable = Mathf.MoveTowards(actualCable, TargetCable, winchSpeed * dt);
        float range = Mathf.Max(1f, Mathf.Abs(fingerOpenAngle - fingerClosedAngle));
        actualGrip = Mathf.MoveTowards(actualGrip, Mathf.Clamp01(gripperOpen), fingerSpeed / range * dt);
    }

    void LateUpdate()
    {
        if (!IsReady) return;
        // The root never tilts, so root-space down is world down.
        Vector3 winch = transform.InverseTransformPoint(winchOrigin.position);
        clawHub.localPosition = new Vector3(winch.x, winch.y - actualCable, winch.z);
        clawHub.localRotation = Quaternion.identity;
        float angle = Mathf.Lerp(fingerClosedAngle, fingerOpenAngle, actualGrip);
        for (int i = 0; i < fingerPivots.Length; i++)
            fingerPivots[i].localRotation = Quaternion.Euler(angle, i * 360f / fingerPivots.Length, 0f);
        if (cable)
        {
            cable.useWorldSpace = false; cable.positionCount = 2;
            cable.SetPosition(0, winch); cable.SetPosition(1, clawHub.localPosition);
        }
    }

    void UpdateFlight(float dt)
    {
        if (!hasFlightTarget) { velocity = Vector3.MoveTowards(velocity, Vector3.zero, acceleration * dt); return; }
        Vector3 offset = flightTarget - transform.position;
        float distance = offset.magnitude;
        if (distance < .003f && velocity.magnitude < .05f)
        { transform.position = flightTarget; velocity = Vector3.zero; return; }
        // Brake so the drone stops at the target instead of overshooting.
        float speed = Mathf.Min(MaxSpeedAlong(offset), Mathf.Sqrt(2f * acceleration * distance));
        Vector3 desired = distance > .0001f ? offset / distance * speed : Vector3.zero;
        velocity = Vector3.MoveTowards(velocity, desired, acceleration * dt);
        Vector3 step = velocity * dt;
        if (step.sqrMagnitude >= offset.sqrMagnitude) { transform.position = flightTarget; velocity = Vector3.zero; }
        else transform.position += step;
    }

    float MaxSpeedAlong(Vector3 offset)
    {
        float horizontal = new Vector2(offset.x, offset.z).magnitude, vertical = Mathf.Abs(offset.y);
        if (vertical < .0001f) return maxSpeed;
        if (horizontal < .0001f) return verticalSpeed;
        float length = offset.magnitude;
        return Mathf.Min(maxSpeed * length / horizontal, verticalSpeed * length / vertical);
    }

    void UpdateYaw(float dt)
    {
        Transform look = HeadAttentionTarget ? HeadAttentionTarget :
            (!hasYawTarget && lookAtUser && user && velocity.sqrMagnitude < .01f ? user : null);
        float goal = yawTarget;
        if (look)
        {
            Vector3 toward = look.position - transform.position; toward.y = 0f;
            if (toward.sqrMagnitude > .01f) goal = Quaternion.LookRotation(toward).eulerAngles.y;
        }
        else if (!hasYawTarget) return;
        float yaw = Mathf.MoveTowardsAngle(transform.eulerAngles.y, goal, yawSpeed * dt);
        transform.rotation = Quaternion.Euler(0f, yaw, 0f);
    }

    void UpdateBodyVisuals(float dt, Vector3 acceleration)
    {
        // Lean into acceleration and travel like a real multirotor; purely visual.
        Vector3 lean = transform.InverseTransformDirection(velocity * .6f + acceleration * .15f);
        float pitch = Mathf.Clamp(lean.z * maxTilt, -maxTilt, maxTilt);
        float roll = Mathf.Clamp(-lean.x * maxTilt, -maxTilt, maxTilt);
        Quaternion tilt = Quaternion.Euler(pitch, 0f, roll);
        body.localRotation = Quaternion.Slerp(body.localRotation, tilt * bodyRestRotation, 1f - Mathf.Exp(-8f * dt));
        bobOffset = Mathf.Sin(Time.time * 2.4f) * hoverBob;
        body.localPosition = bodyRestPosition + Vector3.up * bobOffset;
        rotorAngle = Mathf.Repeat(rotorAngle + rotorSpeed * dt, 360f);
        for (int i = 0; i < rotors.Length; i++)
            if (rotors[i]) rotors[i].localRotation = Quaternion.Euler(0f, (i % 2 == 0 ? 1f : -1f) * rotorAngle, 0f);
    }

    static bool Valid(Transform[] parts)
    {
        if (parts == null || parts.Length < 3) return false;
        foreach (Transform part in parts) if (!part) return false;
        return true;
    }

    void OnDrawGizmosSelected()
    {
        Gizmos.color = new Color(0f, .9f, 1f, .5f);
        Gizmos.matrix = Matrix4x4.TRS(transform.position, BodyOrientation, Vector3.one);
        Gizmos.DrawWireCube(bodyCenter, bodyHalfExtents * 2f);
        Gizmos.matrix = Matrix4x4.identity;
        if (clawHub) Gizmos.DrawWireSphere(clawHub.position, clawRadius);
        if (hasFlightTarget) { Gizmos.color = Color.yellow; Gizmos.DrawLine(transform.position, flightTarget); }
    }
}
