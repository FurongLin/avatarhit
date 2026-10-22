using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

// Voice-task backend for ClawDrone: fly above the toy, lower the claw on the winch,
// close the fingers until they touch the visible mesh, carry it and lower it onto the destination.
[DefaultExecutionOrder(100), DisallowMultipleComponent]
public class DroneMove : RobotTaskRunner
{
    public ClawDrone drone;

    [Header("Altitude")]
    [Tooltip("Preferred cruise height above the floor below the drone's start position.")]
    public float cruiseHeight = 1.8f;
    [Tooltip("Before flying level, climb at least this far above both the start and the target.")]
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
    public bool returnHomeAfterTask = true;

    [Header("Manual flight (when idle)")]
    [Tooltip("I/K forward/back, J/L turn, U/O up/down, R/F lower/raise claw, G grab/release.")]
    public bool manualControl = true;

    const float DownwardTipFraction = .25f, WaypointTolerance = .03f, SourceMovedDistance = .12f;
    const float ManualTurnSpeed = 90f, ShortHop = .3f;

    public override bool IsBusy => state != State.Idle;

    enum State { Idle, FlyToSource, LowerClaw, CloseClaw, RaiseClaw, FlyToDestination, LowerToPlace, OpenClaw, RetractClaw, ReturnHome }
    State state;
    Transform source, destination, originalParent;
    Rigidbody body;
    RobotGraspGeometry graspGeometry;
    Vector3 originalPosition, originalScale, surfacePoint, homePosition, sourceCentre, placeHub;
    Quaternion originalRotation;
    readonly List<Vector3> route = new List<Vector3>();
    Collider lastBlocker;
    bool grabbed, originalGravity, originalKinematic, released;
    float startedAt, stateStartedAt, floorY, ceilingY, hubTargetY;
    int attempts, contactFrames;

    // Manual grab is independent of voice tasks.
    Rigidbody manualBody;
    Transform manualParent;
    bool manualGravity, manualKinematic, manualMoving;

    void Awake()
    {
        if (!drone) drone = GetComponent<ClawDrone>();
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
        floorY = transform.position.y - 1.5f; ceilingY = transform.position.y + 3f;
        if (RaycastIgnoringSelf(transform.position, Vector3.down, 20f, out RaycastHit floor)) floorY = floor.point.y;
        if (RaycastIgnoringSelf(transform.position + Vector3.up * .5f, Vector3.up, 20f, out RaycastHit ceiling))
            ceilingY = ceiling.point.y;
        else ceilingY = Mathf.Max(ceilingY, floorY + 3f);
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
        if (!target.gameObject.activeInHierarchy || !place.gameObject.activeInHierarchy)
            return Reject("Source or destination is inactive.");
        if (target == transform || target.IsChildOf(transform) || transform.IsChildOf(target) ||
            place == target || place.IsChildOf(target))
            return Reject("Source belongs to the drone or contains the destination.");
        ReleaseManualGrab();
        source = target; destination = place; body = candidate; surfacePoint = point;
        graspGeometry?.Dispose();
        graspGeometry = new RobotGraspGeometry(source, body);
        if (!graspGeometry.IsUsable)
        {
            reason = graspGeometry.Error;
            DiscardSource();
            return Reject(reason);
        }
        originalParent = source.parent; originalPosition = source.position;
        originalRotation = source.rotation; originalScale = source.localScale;
        originalGravity = body.useGravity; originalKinematic = body.isKinematic;
        grabbed = false; released = false; attempts = 0;
        startedAt = Time.time; LastTaskError = string.Empty;
        MeasureRoom();
        if (!PlanToSource(out reason)) { DiscardSource(); return Reject(reason); }
        SetState(State.FlyToSource, "Flying to object");
        return true;
    }

    void Update()
    {
        if (!IsBusy) { if (manualControl) ManualFlight(); return; }
        if (!Ready(out string reason)) { CancelTask(reason); return; }
        if (!released && (!source || !destination)) { CancelTask("Source or destination was removed."); return; }
        if (Time.time - startedAt > Mathf.Max(1f, taskTimeout)) { CancelTask("Drone task timed out."); return; }
        if (Time.time - stateStartedAt > Mathf.Max(1f, stateTimeout)) { CancelTask("Drone stalled during " + state + "."); return; }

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
        Vector3 hover = new Vector3(bounds.center.x, desired, bounds.center.z);
        // Furniture beside the toy may keep the body higher; the winch makes up the difference.
        hover.y = ClearHoverY(hover, desired);
        if (float.IsNegativeInfinity(hover.y))
        { reason = "No open space above the object for the drone."; return false; }
        if (hover.y + drone.WinchHeight - hubTargetY > drone.maxCableLength)
        { reason = "The object is deeper than the winch can reach (" + drone.maxCableLength.ToString("F2") + " m)."; return false; }
        drone.cableLength = drone.minCableLength;
        return Plan(hover, out reason);
    }

    void UpdateFlyToSource()
    {
        drone.gripperOpen = 1f;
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
        drone.cableLength = drone.minCableLength;
        SetState(State.RaiseClaw, "Object grabbed. Raising claw");
    }

    void UpdateRaiseClaw()
    {
        if (!drone.CableSettled) return;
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
        Vector3 hover = new Vector3(placeHub.x, desired, placeHub.z);
        hover.y = ClearHoverY(hover, desired);
        if (float.IsNegativeInfinity(hover.y)) { reason = "No open space above the destination for the drone."; return false; }
        if (hover.y + drone.WinchHeight - placeHub.y > drone.maxCableLength)
        { reason = "The destination is deeper than the winch can reach."; return false; }
        return Plan(hover, out reason);
    }

    void UpdateFlyToDestination()
    {
        if (!FollowRoute()) return;
        Bounds held = graspGeometry.Bounds;
        float radius = Mathf.Max(.03f, Mathf.Min(held.extents.x, held.extents.z) * .8f);
        float hang = drone.clawHub.position.y - held.min.y;
        // Leave the last few centimetres unchecked: that is the destination surface itself.
        if (!ClawPathClear(placeHub.y + .03f, radius, Mathf.Max(0f, hang - radius)))
        { CancelTask("Something blocks lowering the object onto the destination."); return; }
        drone.cableLength = transform.position.y + drone.WinchHeight - placeHub.y;
        SetState(State.LowerToPlace, "Lowering object onto destination");
    }

    void UpdateLowerToPlace()
    {
        if (!drone.CableSettled) return;
        drone.gripperOpen = 1f;
        SetState(State.OpenClaw, "Opening claw");
    }

    void UpdateOpenClaw()
    {
        if (!released && drone.GripperOpening >= .5f) Release();
        if (drone.GripperOpening < .95f) return;
        drone.cableLength = drone.minCableLength;
        SetState(State.RetractClaw, "Object placed. Retracting claw");
    }

    void Release()
    {
        source.SetParent(originalParent, true);
        source.localScale = originalScale;
        RestoreBody(); grabbed = false; released = true;
    }

    void UpdateRetractClaw()
    {
        if (!drone.CableSettled) return;
        if (returnHomeAfterTask && Plan(homePosition, out _))
        {
            SetState(State.ReturnHome, "Returning to start position");
            return;
        }
        Finish();
    }

    void Finish()
    {
        drone.ReleaseYaw(); drone.Hover();
        Clear(); Report("Task completed");
    }

    // ---------- Flight planning ----------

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
        float cruise = Mathf.Max(CruiseAltitude, Mathf.Max(start.y, goal.y) + Mathf.Max(0f, climbMargin));
        cruise = Mathf.Min(cruise, MaxAltitude);
        for (float y = cruise; y <= MaxAltitude + .001f; y += .3f)
        {
            Vector3 up = new Vector3(start.x, y, start.z), over = new Vector3(goal.x, y, goal.z);
            if (!Clear(start, up) || !Clear(over, goal)) continue;
            if (Clear(up, over)) { route.AddRange(new[] { up, over, goal }); return true; }
            Vector3 middle = (up + over) * .5f, across = Vector3.Cross(over - up, Vector3.up).normalized;
            foreach (float distance in new[] { .8f, 1.5f, 2.5f })
            foreach (float side in new[] { 1f, -1f })
            {
                Vector3 detour = middle + across * distance * side;
                if (Clear(up, detour) && Clear(detour, over))
                { route.AddRange(new[] { up, detour, over, goal }); return true; }
            }
        }
        if (Clear(start, goal)) { route.Add(goal); return true; }
        reason = "No clear flight path to the target" + (lastBlocker ? "; blocked by " + lastBlocker.name : "") +
            " (cruise " + cruise.ToString("F2") + " m, ceiling limit " + MaxAltitude.ToString("F2") + " m).";
        return false;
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
        if (!IsBusy) return;
        LastTaskError = reason;
        if (grabbed && source)
        {
            source.SetParent(originalParent, true); source.SetPositionAndRotation(originalPosition, originalRotation);
            source.localScale = originalScale; RestoreBody();
        }
        if (drone) { drone.Hover(); drone.ReleaseYaw(); drone.gripperOpen = 1f; drone.cableLength = drone.minCableLength; }
        Clear(); Report("Task failed: " + reason);
    }

    void Clear()
    {
        grabbed = false; released = false; state = State.Idle; route.Clear();
        destination = null; DiscardSource();
    }

    void DiscardSource()
    {
        graspGeometry?.Dispose(); graspGeometry = null;
        source = null; body = null;
    }

    public override void SetHeadAttentionTarget(Transform target) { if (drone) drone.SetHeadAttentionTarget(target); }
    public override void ClearHeadAttentionTarget(Transform target) { if (drone) drone.ClearHeadAttentionTarget(target); }

    bool Reject(string reason) { LastTaskError = reason; Report("Task failed: " + reason); return false; }
    void SetState(State next, string status) { state = next; stateStartedAt = Time.time; Report(status); }
    static float FlatDistance(Vector3 a, Vector3 b) { a.y = b.y = 0f; return Vector3.Distance(a, b); }
    static bool Finite(Vector3 p) => float.IsFinite(p.x) && float.IsFinite(p.y) && float.IsFinite(p.z);
    void OnDisable() { if (IsBusy) CancelTask("DroneMove was disabled."); ReleaseManualGrab(); }
}
