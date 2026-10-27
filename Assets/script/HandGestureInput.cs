using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;
using UnityEngine.XR;

// Hand gestures for commanding the drone without speech (VoiceManager's Command Input: Gesture, or Voice And Gesture),
// read from the scene's OVRHand + OVRSkeleton (the Hand Tracking building blocks): an index finger pointing, an open
// palm raised toward the drone, and thumbs up / down, with either hand. Poses are judged from joint positions only
// (how far each finger is bent, which way the palm faces), so they suit any hand size and either skeleton format.
// The fingertips also press the study's panels by touch. What a gesture means at the moment is SceneVision's decision.
[DefaultExecutionOrder(150), DisallowMultipleComponent]
public class HandGestureInput : MonoBehaviour
{
    public enum PointingRay { IndexFinger, EyeThroughFingertip }

    [Tooltip("The user's head (centre eye). Falls back to the main camera.")]
    public Transform head;
    [Tooltip("What a raised palm has to face, normally the drone; SceneVision sets it.")]
    public Transform palmTarget;

    [Header("Pointing")]
    [Tooltip("IndexFinger: from the fingertip along the finger, from its knuckle through the tip. EyeThroughFingertip: " +
        "from the eye through the fingertip, steadier when the arm is raised in front of the face, but it follows the " +
        "gaze more than the finger.")]
    public PointingRay pointingRay = PointingRay.IndexFinger;
    [Tooltip("Smoothing time of the pointing ray in seconds; more is steadier but lags behind the hand.")]
    [Range(0f, .3f)] public float pointerSmoothing = .08f;
    [Tooltip("Show a beam from the fingertip along the finger while a hand points, where pointing gives commands. It " +
        "turns yellow on something that can be chosen.")]
    public bool showPointer = true;

    [Header("Raised palm")]
    [Tooltip("Largest angle between the way the palm faces and the direction to the drone, in degrees.")]
    [Range(10f, 80f)] public float palmFacingDegrees = 45f;
    [Tooltip("The palm counts as raised up to this far below the eyes, in metres (the shoulders are about 0.25 m below).")]
    [Range(0f, .8f)] public float raisedBelowEyes = .35f;
    [Tooltip("A raised palm, thumbs up or thumbs down must be held this long to count, in seconds.")]
    [Range(.1f, 2f)] public float holdSeconds = .4f;

    [Header("Testing without tracked hands")]
    [Tooltip("F1 raised palm, F2 (hold) point, F4 thumbs up, F5 thumbs down. F2 points along a tracked hand's index " +
        "finger, else from a tracked controller, else follows the mouse in a flat Game view, else the head.")]
    public bool simulateWithKeys = true;

    public event Action PalmRaised, ThumbsUp, ThumbsDown;
    // Every recognised gesture by name, for display.
    public event Action<string> Recognized;

    public bool AnyHandTracked { get; private set; }
    // A hand moves too fast for what it points at to be a choice.
    public bool HandMoving { get; private set; }
    // Set where pointing gives commands: the beam then shows whenever a hand points, not only where SceneVision
    // draws it.
    public bool PointerAlwaysShown { get; set; }
    // A ray that stands in for a pointing hand until it is cleared, for automated tests.
    public Ray? ScriptedPointing { get; set; }

    enum Pose { None, RaisedPalm, Point, ThumbUp, ThumbDown }
    enum Joint { Wrist, ThumbBase, ThumbTip, IndexBase, IndexTip, MiddleBase, MiddleTip, RingBase, RingTip, LittleBase, LittleTip }
    const int JointCount = 11;

    // Bases are the knuckles (proximal joints); the thumb's base is its middle joint.
    static readonly OVRSkeleton.BoneId[] OpenXRJoints =
    {
        OVRSkeleton.BoneId.XRHand_Wrist, OVRSkeleton.BoneId.XRHand_ThumbProximal, OVRSkeleton.BoneId.XRHand_ThumbTip,
        OVRSkeleton.BoneId.XRHand_IndexProximal, OVRSkeleton.BoneId.XRHand_IndexTip,
        OVRSkeleton.BoneId.XRHand_MiddleProximal, OVRSkeleton.BoneId.XRHand_MiddleTip,
        OVRSkeleton.BoneId.XRHand_RingProximal, OVRSkeleton.BoneId.XRHand_RingTip,
        OVRSkeleton.BoneId.XRHand_LittleProximal, OVRSkeleton.BoneId.XRHand_LittleTip
    };
    static readonly OVRSkeleton.BoneId[] OVRJoints =
    {
        OVRSkeleton.BoneId.Hand_WristRoot, OVRSkeleton.BoneId.Hand_Thumb2, OVRSkeleton.BoneId.Hand_ThumbTip,
        OVRSkeleton.BoneId.Hand_Index1, OVRSkeleton.BoneId.Hand_IndexTip,
        OVRSkeleton.BoneId.Hand_Middle1, OVRSkeleton.BoneId.Hand_MiddleTip,
        OVRSkeleton.BoneId.Hand_Ring1, OVRSkeleton.BoneId.Hand_RingTip,
        OVRSkeleton.BoneId.Hand_Pinky1, OVRSkeleton.BoneId.Hand_PinkyTip
    };
    static readonly OVRInput.Controller[] Controllers = { OVRInput.Controller.RTouch, OVRInput.Controller.LTouch };

    // Degrees a finger is bent away from the line wrist-knuckle: straight below StraightBend, curled above CurledBend.
    const float StraightBend = 30f, LooseStraightBend = 40f, CurledBend = 60f;
    const float FingersUpDegrees = 65f, ThumbDegrees = 45f, ThumbClearance = .03f;
    // Speeds in m/s: above MovingSpeed the hand is not choosing, above GlitchSpeed tracking jumped.
    const float MovingSpeed = .35f, GlitchSpeed = 8f, VelocitySmoothing = .03f;
    // A pose that drops out for less than ReleaseSeconds is still held.
    const float ReleaseSeconds = .3f;
    // The beam reaches this far when it hits nothing; hits nearer than OwnHandReach are the hand's own colliders.
    const float PointerReach = 3f, OwnHandReach = .03f;
    // A controller presses buttons this far in front of its tracked origin.
    const float ControllerTipOffset = .05f;
    const float BeamWidth = .003f, BeamSpread = .007f, HandSearchInterval = 2f;
    static readonly Color BeamColor = new Color(1f, 1f, 1f, .85f), BeamOnTargetColor = new Color(1f, .82f, .2f, 1f);

    sealed class Hand
    {
        public OVRHand hand;
        public OVRSkeleton skeleton;
        public bool right;
        public IList<OVRBone> boundBones;
        public readonly Transform[] joints = new Transform[JointCount];
        public readonly Vector3[] at = new Vector3[JointCount];
        public bool tracked, hasPointer, reported;
        public Pose pose;
        public float poseSince, poseLostAt = -1f;
        public Vector3 palm, velocity;
        public Ray pointer;
    }

    readonly List<Hand> hands = new List<Hand>();
    float nextHandSearch, nextRigSearch;
    bool simulatedPointing, wasSimulatedPointing;
    Ray simulatedRay;
    OVRCameraRig rig;
    LineRenderer beam;
    int beamShownFrame = -1;

    Transform Eye => head ? head : Camera.main ? Camera.main.transform : null;

    void Update()
    {
        float now = Time.time, dt = Time.deltaTime;
        if (dt <= 0f) return;
        FindHands(now);
        Transform eye = Eye;
        bool tracked = false, moving = false;
        foreach (Hand hand in hands)
        {
            UpdateHand(hand, eye, now, dt);
            tracked |= hand.tracked;
            moving |= hand.tracked && hand.velocity.magnitude > MovingSpeed;
        }
        AnyHandTracked = tracked;
        HandMoving = moving;
        Simulate();
    }

    // SceneVision draws the beam in frames where it judges what the finger is on; elsewhere, where pointing gives
    // commands, a plain beam shows along the finger to whatever it reaches.
    void LateUpdate()
    {
        if (beamShownFrame != Time.frameCount && PointerAlwaysShown && TryGetPointingRay(out Ray ray))
            ShowPointer(ray.origin, PointerEnd(ray), false);
        if (beam && beam.enabled && beamShownFrame != Time.frameCount) beam.enabled = false;
    }

    void FindHands(float now)
    {
        hands.RemoveAll(hand => !hand.hand || !hand.skeleton);
        if (hands.Count >= 2 || now < nextHandSearch) return;
        nextHandSearch = now + HandSearchInterval;
        foreach (OVRHand found in FindObjectsByType<OVRHand>(FindObjectsSortMode.None))
        {
            if (hands.Exists(hand => hand.hand == found)) continue;
            OVRSkeleton skeleton = found.GetComponent<OVRSkeleton>();
            if (skeleton) hands.Add(new Hand { hand = found, skeleton = skeleton });
        }
    }

    // Joint transforms for the skeleton's current format; OVRSkeleton makes new bones when the format changes.
    static bool Bind(Hand hand)
    {
        IList<OVRBone> bones = hand.skeleton.Bones;
        if (bones == null || bones.Count == 0) return false;
        if (bones == hand.boundBones && hand.joints[0]) return true;
        OVRSkeleton.SkeletonType type = hand.skeleton.GetSkeletonType();
        bool openXR = type == OVRSkeleton.SkeletonType.XRHandLeft || type == OVRSkeleton.SkeletonType.XRHandRight;
        hand.right = type == OVRSkeleton.SkeletonType.XRHandRight || type == OVRSkeleton.SkeletonType.HandRight;
        OVRSkeleton.BoneId[] ids = openXR ? OpenXRJoints : OVRJoints;
        hand.boundBones = null;
        for (int i = 0; i < JointCount; i++)
        {
            hand.joints[i] = null;
            foreach (OVRBone bone in bones)
                if (bone.Id == ids[i]) { hand.joints[i] = bone.Transform; break; }
            if (!hand.joints[i]) return false;
        }
        hand.boundBones = bones;
        return true;
    }

    void UpdateHand(Hand hand, Transform eye, float now, float dt)
    {
        OVRHand source = hand.hand;
        bool tracked = source.isActiveAndEnabled && source.IsTracked && source.IsDataValid && !source.IsSystemGestureInProgress &&
            hand.skeleton.IsInitialized && hand.skeleton.IsDataValid && Bind(hand);
        if (!tracked)
        {
            hand.tracked = false;
            SetPose(hand, Pose.None, now);
            return;
        }
        for (int i = 0; i < JointCount; i++) hand.at[i] = hand.joints[i].position;
        Vector3 palm = (hand.at[(int)Joint.Wrist] + hand.at[(int)Joint.MiddleBase]) * .5f;
        TrackSpeed(hand, palm, !hand.tracked, dt);
        hand.tracked = true;

        // Fast hands lose tracking confidence; their poses are not judged.
        Pose seen = Pose.None;
        if (source.IsDataHighConfidence && eye)
        {
            Vector3 target = palmTarget ? palmTarget.position : palm + (palm - eye.position);
            seen = Classify(hand.at, hand.right, eye.position, target, palmFacingDegrees, raisedBelowEyes);
        }
        SetPose(hand, seen, now);
        if (hand.pose == Pose.Point && seen == Pose.Point) UpdatePointer(hand, eye, dt);
        Report(hand, now);
    }

    // How fast the palm moves; a hand just found again, or a jump in tracking, has no speed to speak of.
    static void TrackSpeed(Hand hand, Vector3 palm, bool justFound, float dt)
    {
        Vector3 raw = (palm - hand.palm) / dt;
        hand.velocity = justFound || raw.magnitude > GlitchSpeed
            ? Vector3.zero : Vector3.Lerp(hand.velocity, raw, 1f - Mathf.Exp(-dt / VelocitySmoothing));
        hand.palm = palm;
    }

    // ---------- Poses ----------

    // What the hand shows, from its joints: a palm raised toward the target, a pointing index finger, thumbs up or down.
    static Pose Classify(Vector3[] at, bool right, Vector3 eye, Vector3 target, float facingDegrees, float belowEyes)
    {
        float index = Bend(at, Joint.IndexBase, Joint.IndexTip), middle = Bend(at, Joint.MiddleBase, Joint.MiddleTip);
        float ring = Bend(at, Joint.RingBase, Joint.RingTip), little = Bend(at, Joint.LittleBase, Joint.LittleTip);
        bool othersCurled = middle > CurledBend && ring > CurledBend && little > CurledBend;
        if (index < StraightBend && othersCurled) return Pose.Point;
        if (index > CurledBend && othersCurled)
        {
            Vector3 thumb = at[(int)Joint.ThumbTip] - at[(int)Joint.ThumbBase];
            float rise = at[(int)Joint.ThumbTip].y - at[(int)Joint.IndexBase].y;
            if (rise > ThumbClearance && Vector3.Angle(thumb, Vector3.up) <= ThumbDegrees) return Pose.ThumbUp;
            if (rise < -ThumbClearance && Vector3.Angle(thumb, Vector3.down) <= ThumbDegrees) return Pose.ThumbDown;
            return Pose.None;
        }
        if (index < StraightBend && middle < StraightBend && ring < LooseStraightBend && little < LooseStraightBend)
        {
            Vector3 wrist = at[(int)Joint.Wrist];
            Vector3 palm = (wrist + at[(int)Joint.MiddleBase]) * .5f;
            bool raised = palm.y >= eye.y - belowEyes;
            bool upright = Vector3.Angle(at[(int)Joint.MiddleBase] - wrist, Vector3.up) <= FingersUpDegrees;
            if (raised && upright && Vector3.Angle(PalmNormal(at, right), target - palm) <= facingDegrees) return Pose.RaisedPalm;
        }
        return Pose.None;
    }

    // How far a finger is bent, in degrees: about 0 when straight, over 90 when curled into the palm.
    static float Bend(Vector3[] at, Joint knuckle, Joint tip)
    {
        Vector3 wrist = at[(int)Joint.Wrist], baseJoint = at[(int)knuckle];
        return Vector3.Angle(baseJoint - wrist, at[(int)tip] - baseJoint);
    }

    // The way the palm faces: square to the index and little knuckles seen from the wrist, on the side the fingers curl to.
    static Vector3 PalmNormal(Vector3[] at, bool right)
    {
        Vector3 wrist = at[(int)Joint.Wrist];
        Vector3 index = at[(int)Joint.IndexBase] - wrist, little = at[(int)Joint.LittleBase] - wrist;
        return (right ? Vector3.Cross(little, index) : Vector3.Cross(index, little)).normalized;
    }

    // A pose that drops out briefly (tracking noise) is still held; a new one takes over once the old one is gone.
    static void SetPose(Hand hand, Pose seen, float now)
    {
        if (seen == hand.pose) { hand.poseLostAt = -1f; return; }
        if (hand.pose != Pose.None)
        {
            if (hand.poseLostAt < 0f) hand.poseLostAt = now;
            if (now - hand.poseLostAt < ReleaseSeconds) return;
        }
        hand.pose = seen;
        hand.poseSince = now;
        hand.poseLostAt = -1f;
        hand.reported = false;
        if (seen != Pose.Point) hand.hasPointer = false;
    }

    // Pointing counts at once; the others once held, and only again after the hand let go of them.
    void Report(Hand hand, float now)
    {
        if (hand.reported || hand.pose == Pose.None) return;
        if (hand.pose == Pose.Point) { hand.reported = true; Notify("pointing"); return; }
        if (now - hand.poseSince < holdSeconds) return;
        hand.reported = true;
        Raise(hand.pose);
    }

    void Raise(Pose pose)
    {
        switch (pose)
        {
            case Pose.RaisedPalm: Notify("palm raised", PalmRaised); break;
            case Pose.ThumbUp: Notify("thumbs up", ThumbsUp); break;
            case Pose.ThumbDown: Notify("thumbs down", ThumbsDown); break;
        }
    }

    void Notify(string gesture, Action handler = null)
    {
        try
        {
            Recognized?.Invoke(gesture);
            handler?.Invoke();
        }
        catch (Exception exception) { Debug.LogException(exception, this); }
    }

    void UpdatePointer(Hand hand, Transform eye, float dt)
    {
        if (!TryRawPointer(hand, eye, out Ray raw)) return;
        if (!hand.hasPointer || pointerSmoothing <= 0f)
        {
            hand.pointer = raw;
            hand.hasPointer = true;
            return;
        }
        float follow = 1f - Mathf.Exp(-dt / pointerSmoothing);
        hand.pointer = new Ray(Vector3.Lerp(hand.pointer.origin, raw.origin, follow),
            Vector3.Slerp(hand.pointer.direction, raw.direction, follow));
    }

    bool TryRawPointer(Hand hand, Transform eye, out Ray ray)
    {
        Vector3 tip = hand.at[(int)Joint.IndexTip];
        Vector3 direction = pointingRay == PointingRay.EyeThroughFingertip && eye
            ? tip - eye.position : tip - hand.at[(int)Joint.IndexBase];
        ray = new Ray(tip, direction);
        return direction.sqrMagnitude > 1e-6f;
    }

    // ---------- What SceneVision and the study's panels read ----------

    // The ray of the hand that started pointing last (smoothed), or the simulated one.
    public bool TryGetPointingRay(out Ray ray)
    {
        ray = default;
        if (simulatedPointing) { ray = simulatedRay; return true; }
        Hand best = null;
        foreach (Hand hand in hands)
            if (hand.pose == Pose.Point && hand.hasPointer && (best == null || hand.poseSince > best.poseSince)) best = hand;
        if (best == null) return false;
        ray = best.pointer;
        return true;
    }

    public bool IsPointing => TryGetPointingRay(out _);

    // The index fingertips of the tracked hands (or, without hands, the tips of tracked controllers), for pressing
    // buttons by touch.
    public void GetIndexTips(List<Vector3> tips)
    {
        tips.Clear();
        foreach (Hand hand in hands)
            if (hand.tracked) tips.Add(hand.at[(int)Joint.IndexTip]);
        if (tips.Count > 0) return;
        foreach (OVRInput.Controller controller in Controllers)
            if (TryController(controller, out Vector3 position, out Quaternion rotation))
                tips.Add(position + rotation * Vector3.forward * ControllerTipOffset);
    }

    // A thin beam from the hand to where it points, widening toward the end so the spot reads at any distance. It is on
    // the UI layer, which VLM captures and target raycasts skip.
    public void ShowPointer(Vector3 from, Vector3 to, bool onTarget)
    {
        if (!showPointer) return;
        if (!beam) beam = CreateBeam();
        if (!beam) return;
        beam.SetPosition(0, from);
        beam.SetPosition(1, to);
        beam.startWidth = BeamWidth;
        beam.endWidth = Mathf.Max(BeamWidth * 2f, Vector3.Distance(from, to) * BeamSpread);
        Color color = onTarget ? BeamOnTargetColor : BeamColor;
        beam.startColor = new Color(color.r, color.g, color.b, .1f);
        beam.endColor = color;
        beam.enabled = true;
        beamShownFrame = Time.frameCount;
    }

    // The first thing the ray reaches beyond the hand itself, or PointerReach along it.
    static Vector3 PointerEnd(Ray ray)
    {
        int uiLayer = LayerMask.NameToLayer("UI");
        int layers = uiLayer >= 0 ? Physics.DefaultRaycastLayers & ~(1 << uiLayer) : Physics.DefaultRaycastLayers;
        float nearest = PointerReach;
        foreach (RaycastHit hit in Physics.RaycastAll(ray, PointerReach, layers, QueryTriggerInteraction.Ignore))
            if (hit.distance > OwnHandReach && hit.distance < nearest) nearest = hit.distance;
        return ray.GetPoint(nearest);
    }

    LineRenderer CreateBeam()
    {
        Shader shader = Shader.Find("Sprites/Default");
        if (!shader) shader = Shader.Find("Universal Render Pipeline/Unlit");
        if (!shader) return null;
        GameObject holder = new GameObject("Gesture Pointer");
        holder.layer = Mathf.Max(0, LayerMask.NameToLayer("UI"));
        holder.transform.SetParent(transform, false);
        LineRenderer line = holder.AddComponent<LineRenderer>();
        line.useWorldSpace = true;
        line.positionCount = 2;
        line.numCapVertices = 2;
        line.material = new Material(shader);
        line.shadowCastingMode = ShadowCastingMode.Off;
        line.receiveShadows = false;
        line.enabled = false;
        return line;
    }

    // Where a tracked Touch controller is and which way it points, in world space.
    bool TryController(OVRInput.Controller controller, out Vector3 position, out Quaternion rotation)
    {
        position = default;
        rotation = Quaternion.identity;
        if (!rig && Time.time >= nextRigSearch)
        {
            rig = FindFirstObjectByType<OVRCameraRig>();
            nextRigSearch = Time.time + HandSearchInterval;
        }
        if (!rig || !rig.trackingSpace || !OVRInput.IsControllerConnected(controller) ||
            !OVRInput.GetControllerPositionTracked(controller))
            return false;
        position = rig.trackingSpace.TransformPoint(OVRInput.GetLocalControllerPosition(controller));
        rotation = rig.trackingSpace.rotation * OVRInput.GetLocalControllerRotation(controller);
        return true;
    }

    // ---------- Keys in place of hands ----------

    void Simulate()
    {
        simulatedPointing = ScriptedPointing.HasValue;
        if (simulatedPointing) simulatedRay = ScriptedPointing.Value;
        Keyboard keys = Keyboard.current;
        if (simulateWithKeys && keys != null)
        {
            if (keys.f1Key.wasPressedThisFrame) Raise(Pose.RaisedPalm);
            if (keys.f4Key.wasPressedThisFrame) Raise(Pose.ThumbUp);
            if (keys.f5Key.wasPressedThisFrame) Raise(Pose.ThumbDown);
            if (!simulatedPointing && keys.f2Key.isPressed)
            {
                simulatedPointing = true;
                simulatedRay = SimulatedRay();
            }
        }
        // "pointing" once when simulated pointing starts, as for a hand.
        if (simulatedPointing && !wasSimulatedPointing) Notify("pointing");
        wasSimulatedPointing = simulatedPointing;
    }

    // From the hand, not the eyes: along a tracked hand's index finger, else from a tracked controller; the mouse in a
    // flat Game view; the head's direction only when nothing else is there.
    Ray SimulatedRay()
    {
        Transform eye = Eye;
        foreach (Hand hand in hands)
            if (hand.tracked && TryRawPointer(hand, eye, out Ray finger)) return finger;
        foreach (OVRInput.Controller controller in Controllers)
            if (TryController(controller, out Vector3 position, out Quaternion rotation))
                return new Ray(position, rotation * Vector3.forward);
        Camera camera = eye ? eye.GetComponent<Camera>() : null;
        bool headset = XRSettings.enabled && XRSettings.isDeviceActive;
        if (!headset && camera && Mouse.current != null)
            return camera.ScreenPointToRay(Mouse.current.position.ReadValue());
        return eye ? new Ray(eye.position, eye.forward) : new Ray(Vector3.zero, Vector3.forward);
    }

    void OnDisable()
    {
        foreach (Hand hand in hands)
        {
            hand.tracked = hand.hasPointer = false;
            hand.pose = Pose.None;
            hand.poseLostAt = -1f;
        }
        AnyHandTracked = HandMoving = simulatedPointing = wasSimulatedPointing = false;
        if (beam) beam.enabled = false;
    }

    void OnDestroy()
    {
        if (!beam) return;
        Destroy(beam.material);
        Destroy(beam.gameObject);
    }
}
