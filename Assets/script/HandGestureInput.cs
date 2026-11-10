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
// Pointing is easier to keep than to start, and outlasts a moment of unsure tracking (a finger hidden behind the hand),
// so the ray does not drop out; the ray goes through an adaptive filter, steady while the finger rests and quick when
// it moves. The fingertips, and the tips of controllers held in a hand, also press the study's panels by touch. With
// hands with controllers, a free hand is tracked while the other holds a controller. What a gesture means at the moment
// is SceneVision's decision; for its pictures for the vision model, the hand and its ray are drawn plainly for a moment,
// clear of what they point at (BeginPointingPicture).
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
    [Tooltip("Smoothing of the pointing ray while the finger is held still, in seconds: more holds it steadier on small " +
        "toys. A moving finger is followed much faster (an adaptive One Euro filter), so a new aim does not lag behind.")]
    [Range(0f, .5f)] public float pointerSteadiness = .2f;
    [Tooltip("Show a beam from the fingertip along the finger while a hand points, where pointing gives commands, with a " +
        "dot where it meets something. It turns yellow on something that can be chosen.")]
    public bool showPointer = true;
    [Tooltip("Show a bright horizontal floor ring centred where the pointing ray intersects the configured floor plane.")]
    public bool showSelectionRegion;
    [Range(1f, 30f)] public float selectionRegionHalfAngleDegrees = 15f;
    [Tooltip("World-space height of the room floor used to project the pointing ray. The KidsRoom floor top is at 0.03 m.")]
    public float selectionFloorHeight = 0.03f;

    [Header("Raised palm")]
    [Tooltip("Largest angle between the way the palm faces and the direction to the drone, in degrees.")]
    [Range(10f, 80f)] public float palmFacingDegrees = 45f;
    [Tooltip("The palm counts as raised up to this far below the eyes, in metres (the shoulders are about 0.25 m below).")]
    [Range(0f, .8f)] public float raisedBelowEyes = .35f;
    [Tooltip("A raised palm, thumbs up or thumbs down must be held this long to count, in seconds.")]
    [Range(.1f, 2f)] public float holdSeconds = .4f;

    [Header("Hands and controllers")]
    [Tooltip("Track a free hand while the other holds a controller (Meta's simultaneous hands and controllers, also over " +
        "Link): one hand can point while the other holds a trigger to talk. Off: the headset uses either both hands or " +
        "both controllers, as by default.")]
    public bool handsWithControllers = true;

    [Header("Testing without tracked hands")]
    [Tooltip("F1 raised palm, F2 (hold) point, F4 thumbs up, F5 thumbs down. F2 points along a tracked hand's index " +
        "finger, else from a tracked controller, else follows the mouse in a flat Game view, else the head.")]
    public bool simulateWithKeys = true;

    public event Action PalmRaised, ThumbsUp, ThumbsDown;
    // Every recognised gesture by name, for display.
    public event Action<string> Recognized;
    // Native request/recovery diagnostics; VoiceManager writes these into the study event log.
    public event Action<string> TrackingStatusChanged;

    public bool AnyHandTracked { get; private set; }
    public bool LeftHandTracked { get; private set; }
    public bool RightHandTracked { get; private set; }
    public bool MixedInputRequestAccepted => multimodalOn;
    // The pointing finger sweeps too fast for what it points at to be a choice.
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
    // Pointing starts with the index straighter than PointStraight and the other fingers curled past PointCurled, and
    // lasts while they stay within KeepStraight / KeepCurled: a finger that relaxes a little keeps its ray.
    const float PointStraight = 35f, PointCurled = 50f, KeepStraight = 50f, KeepCurled = 35f;
    const float FingersUpDegrees = 65f, ThumbDegrees = 45f, ThumbClearance = .03f;
    // A pose that drops out for less than ReleaseSeconds is still held; pointing also outlasts this long a hand the
    // tracking is unsure of, with its ray held still.
    const float ReleaseSeconds = .3f, UnsureSeconds = .5f;
    // The ray's filter (One Euro): how much the smoothing loosens per degree per second the ray turns, and the cutoff
    // (Hz) of that speed itself. Turning faster than SweepSpeed (degrees per second), the finger is sweeping.
    const float FilterBeta = .03f, SpeedCutoff = 1f, SweepSpeed = 120f;
    // The beam reaches this far when it hits nothing; hits nearer than OwnHandReach are the hand's own colliders.
    const float PointerReach = 10f, OwnHandReach = .03f;
    // A controller presses buttons this far in front of its tracked origin.
    const float ControllerTipOffset = .05f;
    // The beam widens with its length; the dot where it meets something keeps this angular size (degrees, as a radius).
    const float BeamWidth = .004f, BeamSpread = .006f, BeamStartAlpha = .45f, CursorDegrees = .45f, CursorMinRadius = .004f;
    // In a picture for the vision model the beam has this width and the dot this size, in this colour, and the hands are
    // opaque in this skin colour; they are drawn on PictureLayer (Default), which pictures include. Thin, as toys are only
    // some 20 pixels wide in a picture: a thick line and dot cover the very toy they point at.
    const float PictureBeamWidth = .006f, PictureBeamSpread = .007f, PictureDotScale = 1.2f;
    // The line stops this far (of the picture's width and height) from what it points at, as the picture sees it.
    const float PictureClearance = .012f;
    const int PictureLineSteps = 64;
    const int PictureLayer = 0;
    static readonly Color PictureColor = new Color(1f, 0f, 1f, 1f), PictureSkin = new Color(.86f, .7f, .58f, 1f);
    const float HandSearchInterval = 2f;
    // Retry briefly while XR starts, then back off without permanently abandoning reconnects.
    const float MultimodalRetrySeconds = 2f;
    const float MultimodalSlowRetrySeconds = 10f, MultimodalWarningSeconds = 30f;
    const int MultimodalFastTries = 10;
    static readonly Color BeamColor = new Color(1f, 1f, 1f, .9f), BeamOnTargetColor = new Color(1f, .82f, .2f, 1f);

    sealed class Hand
    {
        public OVRHand hand;
        public OVRSkeleton skeleton;
        // The hand's mesh as the user sees it (see-through), made opaque for a picture for the vision model.
        public Renderer skin;
        public bool right;
        public IList<OVRBone> boundBones;
        public readonly Transform[] joints = new Transform[JointCount];
        public readonly Vector3[] at = new Vector3[JointCount];
        public bool tracked, hasPointer, reported;
        public Pose pose;
        public float poseSince, poseLostAt = -1f, unsureSince = -1f;
        // How fast the filtered ray turns, in degrees per second.
        public float pointerSpeed;
        public Ray pointer;
    }

    readonly List<Hand> hands = new List<Hand>();
    float nextHandSearch, nextRigSearch;
    bool simulatedPointing, wasSimulatedPointing;
    Ray simulatedRay;
    OVRCameraRig rig;
    LineRenderer beam;
    LineRenderer selectionRing;
    GameObject cursor;
    Material cursorMaterial, pictureSkin;
    int beamShownFrame = -1;
    // While a picture for the vision model is taken: how the beam, the dot and the hands looked, to put back after it.
    bool inPicture, keptBeamOn, keptDotOn;
    float keptStartWidth, keptEndWidth;
    Color keptStartColor, keptEndColor, keptDotColor;
    Vector3 keptDotScale;
    readonly List<KeyValuePair<Renderer, Material>> keptSkins = new List<KeyValuePair<Renderer, Material>>();
    readonly List<Renderer> hiddenSkins = new List<Renderer>();
    // What the beam shows this frame: from the fingertip to where it ends, on a target or not, meeting something or not.
    Vector3 beamFrom, beamTo;
    bool beamOnTarget, beamHit;
    bool multimodalOn;
    int multimodalTries;
    float nextMultimodalTry, nextMultimodalWarning;
    ulong multimodalSession;

    void OnEnable()
    {
        OVRManager.HMDMounted += RecoverMixedInput;
        OVRManager.HMDAcquired += RecoverMixedInput;
        OVRManager.VrFocusAcquired += RecoverMixedInput;
        OVRManager.InputFocusAcquired += RecoverMixedInput;
        ResetMultimodalRequest();
        ConfigureMixedInputStartup();
    }

    void RecoverMixedInput()
    {
        ResetMultimodalRequest();
        nextHandSearch = 0f;
    }

    void OnApplicationFocus(bool focused)
    {
        if (focused)
            RecoverMixedInput();
    }

    void OnApplicationPause(bool paused)
    {
        if (!paused)
            RecoverMixedInput();
    }

    void ResetMultimodalRequest()
    {
        multimodalOn = false;
        multimodalTries = 0;
        nextMultimodalTry = nextMultimodalWarning = 0f;
        multimodalSession = 0;
    }

    void ConfigureMixedInputStartup()
    {
        OVRManager manager = OVRManager.instance;
        if (handsWithControllers && manager != null)
            manager.launchSimultaneousHandsControllersOnStartup = true;
    }

    public string TrackingSummary => "requested=" + handsWithControllers + "; requestAccepted=" + multimodalOn +
        "; leftHandTracked=" + LeftHandTracked + "; rightHandTracked=" + RightHandTracked +
        "; leftControllerConnected=" + OVRInput.IsControllerConnected(OVRInput.Controller.LTouch) +
        "; rightControllerConnected=" + OVRInput.IsControllerConnected(OVRInput.Controller.RTouch) +
        "; pointing=" + IsPointing;

    Transform Eye => head ? head : Camera.main ? Camera.main.transform : null;

    void Update()
    {
        float now = Time.time, dt = Time.deltaTime;
        UpdateMultimodal(Time.realtimeSinceStartup);
        if (dt <= 0f) return;
        FindHands(now);
        Transform eye = Eye;
        bool tracked = false;
        LeftHandTracked = RightHandTracked = false;
        foreach (Hand hand in hands)
        {
            UpdateHand(hand, eye, now, dt);
            tracked |= hand.tracked;
            LeftHandTracked |= hand.tracked && !hand.right;
            RightHandTracked |= hand.tracked && hand.right;
        }
        AnyHandTracked = tracked;
        Simulate();
        // Only the pointing finger's own sweep counts: not the other hand, nor the jitter of a hand held still.
        Hand pointing = simulatedPointing ? null : PointingHand();
        HandMoving = pointing != null && pointing.pointerSpeed > SweepSpeed;
    }

    // SceneVision draws the beam in frames where it judges what the finger is on; elsewhere, where pointing gives
    // commands, a plain beam shows along the finger to whatever it reaches. Either way it starts at the fingertip as it is
    // after this frame's tracking.
    void LateUpdate()
    {
        bool pointing = TryGetPointingRay(out Ray ray);
        if (pointing && showSelectionRegion && TryGetPointingFloorPoint(ray, out Vector3 floorPoint))
        {
            UpdateSelectionRing(floorPoint);
        }
        else if (selectionRing != null)
            selectionRing.enabled = false;

        if (!showPointer && !inPicture)
        {
            if (beam != null) beam.enabled = false;
            if (cursor != null) cursor.SetActive(false);
            return;
        }
        if (beamShownFrame != Time.frameCount && PointerAlwaysShown && pointing)
        {
            Vector3 end = PointerEnd(ray, out bool hit);
            ShowPointer(ray.origin, end, false, hit);
        }
        else if (beamShownFrame == Time.frameCount && pointing && beam)
        {
            beamFrom = ray.origin;
            DrawPointer();
        }
        bool shown = beamShownFrame == Time.frameCount;
        if (beam && beam.enabled != shown) beam.enabled = shown;
        if (cursor && cursor.activeSelf != (shown && beamHit)) cursor.SetActive(shown && beamHit);
    }

    // Hands with controllers needs the running XR session, which may start after OVRManager tried at startup.
    void UpdateMultimodal(float now)
    {
        OVRManager manager = OVRManager.instance;
        if (!handsWithControllers)
        {
            if (multimodalOn || (manager != null && manager.launchSimultaneousHandsControllersOnStartup))
                OVRInput.DisableSimultaneousHandsAndControllers();
            if (manager != null)
                manager.launchSimultaneousHandsControllersOnStartup = false;
            ResetMultimodalRequest();
            return;
        }
        ConfigureMixedInputStartup();
        if (manager == null || !(XRSettings.enabled && XRSettings.isDeviceActive))
        {
            ResetMultimodalRequest();
            return;
        }
        ulong session = manager.xrSession;
        if (session != multimodalSession)
        {
            ResetMultimodalRequest();
            multimodalSession = session;
        }
        if (multimodalOn || now < nextMultimodalTry)
            return;
        multimodalTries++;
        nextMultimodalTry = now + (multimodalTries < MultimodalFastTries ? MultimodalRetrySeconds : MultimodalSlowRetrySeconds);
        multimodalOn = OVRInput.EnableSimultaneousHandsAndControllers();
        if (multimodalOn)
            ReportTrackingStatus("Mixed input enable request accepted; session=" + session + "; attempt=" + multimodalTries, false);
        else if (multimodalTries >= MultimodalFastTries && now >= nextMultimodalWarning)
        {
            nextMultimodalWarning = now + MultimodalWarningSeconds;
            ReportTrackingStatus("Mixed input enable request not accepted yet; retrying every " +
                MultimodalSlowRetrySeconds + " seconds; session=" + session + "; attempt=" + multimodalTries, true);
        }
    }

    void ReportTrackingStatus(string detail, bool warning)
    {
        if (warning) Debug.LogWarning("[HandGestureInput] " + detail);
        else Debug.Log("[HandGestureInput] " + detail);
        try { TrackingStatusChanged?.Invoke(detail); }
        catch (Exception exception) { Debug.LogException(exception, this); }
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
            if (skeleton) hands.Add(new Hand { hand = found, skeleton = skeleton, skin = found.GetComponentInChildren<SkinnedMeshRenderer>(true) });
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
            hand.unsureSince = -1f;
            SetPose(hand, Pose.None, now);
            return;
        }
        for (int i = 0; i < JointCount; i++) hand.at[i] = hand.joints[i].position;
        hand.tracked = true;

        // Fast or half-hidden hands lose tracking confidence and their poses are not judged; pointing carries on for a
        // moment, with the ray held still, and as long as the index finger itself is seen well.
        bool pointing = hand.pose == Pose.Point;
        bool sure = eye && (source.IsDataHighConfidence ||
            (pointing && source.GetFingerConfidence(OVRHand.HandFinger.Index) == OVRHand.TrackingConfidence.High));
        Pose seen = Pose.None;
        if (sure)
        {
            hand.unsureSince = -1f;
            Vector3 palm = (hand.at[(int)Joint.Wrist] + hand.at[(int)Joint.MiddleBase]) * .5f;
            Vector3 target = palmTarget ? palmTarget.position : palm + (palm - eye.position);
            seen = Classify(hand.at, hand.right, eye.position, target, palmFacingDegrees, raisedBelowEyes, pointing);
        }
        else
        {
            if (hand.unsureSince < 0f) hand.unsureSince = now;
            if (pointing && now - hand.unsureSince < UnsureSeconds) seen = Pose.Point;
        }
        SetPose(hand, seen, now);
        if (sure && hand.pose == Pose.Point && seen == Pose.Point) UpdatePointer(hand, eye, dt);
        Report(hand, now);
    }

    // ---------- Poses ----------

    // What the hand shows, from its joints: a palm raised toward the target, a pointing index finger, thumbs up or down.
    // pointing: the hand pointed until now, and keeps pointing within looser limits.
    static Pose Classify(Vector3[] at, bool right, Vector3 eye, Vector3 target, float facingDegrees, float belowEyes, bool pointing)
    {
        float index = Bend(at, Joint.IndexBase, Joint.IndexTip), middle = Bend(at, Joint.MiddleBase, Joint.MiddleTip);
        float ring = Bend(at, Joint.RingBase, Joint.RingTip), little = Bend(at, Joint.LittleBase, Joint.LittleTip);
        float straight = pointing ? KeepStraight : PointStraight, curled = pointing ? KeepCurled : PointCurled;
        if (index < straight && middle > curled && ring > curled && little > curled) return Pose.Point;
        bool othersCurled = middle > CurledBend && ring > CurledBend && little > CurledBend;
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

    // The ray along the finger through a One Euro filter (Casiez et al. 2012): smoothed hard (pointerSteadiness) while
    // the finger rests, so it does not tremble across a small toy, and loosened the faster it turns, so a new aim does not
    // lag behind.
    void UpdatePointer(Hand hand, Transform eye, float dt)
    {
        if (!TryRawPointer(hand, eye, out Ray raw)) return;
        if (!hand.hasPointer || pointerSteadiness <= 0f)
        {
            hand.pointer = raw;
            hand.pointerSpeed = 0f;
            hand.hasPointer = true;
            return;
        }
        float speed = Vector3.Angle(hand.pointer.direction, raw.direction) / dt;
        hand.pointerSpeed = Mathf.Lerp(hand.pointerSpeed, speed, Follow(SpeedCutoff, dt));
        float follow = Follow(1f / (2f * Mathf.PI * pointerSteadiness) + FilterBeta * hand.pointerSpeed, dt);
        hand.pointer = new Ray(Vector3.Lerp(hand.pointer.origin, raw.origin, follow),
            Vector3.Slerp(hand.pointer.direction, raw.direction, follow));
    }

    // How far a low-pass filter with this cutoff (Hz) moves toward a new value in dt.
    static float Follow(float cutoff, float dt) => 1f / (1f + 1f / (2f * Mathf.PI * cutoff * dt));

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
        Hand best = PointingHand();
        if (best == null) return false;
        ray = best.pointer;
        return true;
    }

    Hand PointingHand()
    {
        Hand best = null;
        foreach (Hand hand in hands)
            if (hand.pose == Pose.Point && hand.hasPointer && (best == null || hand.poseSince > best.poseSince)) best = hand;
        return best;
    }

    public bool IsPointing => TryGetPointingRay(out _);

    // The hand shows a gesture (points, a raised palm, a thumb): PanelPointers gives it no ray then.
    public bool IsGesturing(OVRHand source)
    {
        foreach (Hand hand in hands)
            if (hand.hand == source) return hand.tracked && hand.pose != Pose.None;
        return false;
    }

    // The index fingertips of the tracked hands and the tips of the controllers held in a hand, for pressing buttons by
    // touch.
    public void GetIndexTips(List<Vector3> tips)
    {
        tips.Clear();
        foreach (Hand hand in hands)
            if (hand.tracked) tips.Add(hand.at[(int)Joint.IndexTip]);
        foreach (OVRInput.Controller controller in Controllers)
            if (TryController(controller, out Vector3 position, out Quaternion rotation))
                tips.Add(position + rotation * Vector3.forward * ControllerTipOffset);
    }

    // A beam from the hand to where it points, widening toward the end so it reads at any distance, with a dot of constant
    // apparent size where it meets something (hit). Yellow on something that can be chosen. It is on the UI layer, which
    // VLM captures and target raycasts skip.
    public void ShowPointer(Vector3 from, Vector3 to, bool onTarget, bool hit = true)
    {
        if (!showPointer) return;
        if (!beam) CreateBeam();
        if (!beam) return;
        beamFrom = from;
        beamTo = to;
        beamOnTarget = onTarget;
        beamHit = hit;
        beamShownFrame = Time.frameCount;
        DrawPointer();
    }

    public void ConfigureSelectionRegion(bool show, float halfAngleDegrees, float floorHeight)
    {
        showSelectionRegion = show;
        selectionRegionHalfAngleDegrees = Mathf.Clamp(halfAngleDegrees, 1f, 30f);
        selectionFloorHeight = floorHeight;
        if (!show && selectionRing != null)
            selectionRing.enabled = false;
    }

    public bool TryGetPointingFloorPoint(out Vector3 floorPoint)
    {
        floorPoint = default;
        return TryGetPointingRay(out Ray ray) && TryGetPointingFloorPoint(ray, out floorPoint);
    }

    bool TryGetPointingFloorPoint(Ray ray, out Vector3 floorPoint)
    {
        floorPoint = default;
        if (ray.direction.y >= -0.0001f)
            return false;

        float distance = (selectionFloorHeight - ray.origin.y) / ray.direction.y;
        if (distance <= 0f || distance > PointerReach)
            return false;

        floorPoint = ray.GetPoint(distance);
        floorPoint.y = selectionFloorHeight;
        return true;
    }

    void UpdateSelectionRing(Vector3 center)
    {
        if (selectionRing == null)
        {
            Shader shader = Shader.Find("Sprites/Default");
            if (!shader) shader = Shader.Find("Universal Render Pipeline/Unlit");
            if (!shader) return;
            GameObject holder = new GameObject("Point Selection Region");
            holder.layer = 0;
            selectionRing = holder.AddComponent<LineRenderer>();
            selectionRing.useWorldSpace = true;
            selectionRing.loop = true;
            selectionRing.positionCount = 96;
            selectionRing.numCornerVertices = 2;
            selectionRing.numCapVertices = 2;
            selectionRing.shadowCastingMode = ShadowCastingMode.Off;
            selectionRing.receiveShadows = false;
            selectionRing.material = new Material(shader);
            selectionRing.startColor = selectionRing.endColor = new Color(.12f, 1f, .08f, 1f);
        }

        Transform eye = Eye;
        Vector3 origin = eye ? eye.position : center;
        float distance = Vector3.Distance(origin, center);
        float radius = Mathf.Max(.015f, distance * Mathf.Tan(selectionRegionHalfAngleDegrees * Mathf.Deg2Rad));
        selectionRing.widthMultiplier = .04f;
        Vector3 ringCenter = center + Vector3.up * .012f;
        for (int i = 0; i < selectionRing.positionCount; i++)
        {
            float angle = 2f * Mathf.PI * i / selectionRing.positionCount;
            selectionRing.SetPosition(i, ringCenter + Vector3.right * (Mathf.Cos(angle) * radius) +
                Vector3.forward * (Mathf.Sin(angle) * radius));
        }
        selectionRing.enabled = true;
    }

    void DrawPointer()
    {
        float length = Vector3.Distance(beamFrom, beamTo);
        beam.SetPosition(0, beamFrom);
        beam.SetPosition(1, beamTo);
        beam.startWidth = BeamWidth;
        beam.endWidth = Mathf.Max(BeamWidth * 2f, length * BeamSpread);
        Color color = beamOnTarget ? BeamOnTargetColor : BeamColor;
        beam.startColor = new Color(color.r, color.g, color.b, BeamStartAlpha);
        beam.endColor = color;
        beam.enabled = true;
        if (!cursor) return;
        cursor.SetActive(beamHit);
        if (!beamHit) return;
        PlaceDot(1f);
        cursorMaterial.color = color;
    }

    // The dot where the beam meets something, at a constant apparent size (times scale), just in front of the surface so
    // none of it is inside what it rests on.
    void PlaceDot(float scale)
    {
        float length = Vector3.Distance(beamFrom, beamTo);
        Transform eye = Eye;
        float seen = eye ? Vector3.Distance(eye.position, beamTo) : length;
        float radius = scale * Mathf.Max(CursorMinRadius, seen * Mathf.Tan(CursorDegrees * Mathf.Deg2Rad));
        Vector3 back = length > 1e-4f ? (beamFrom - beamTo) / length : Vector3.zero;
        cursor.transform.SetPositionAndRotation(beamTo + back * radius, Quaternion.identity);
        float parentScale = cursor.transform.parent ? Mathf.Max(1e-4f, cursor.transform.parent.lossyScale.x) : 1f;
        cursor.transform.localScale = Vector3.one * (2f * radius / parentScale);
    }

    // For a VLM picture, optionally show the ray in magenta; the selection-region strategy hides it and keeps its floor
    // projection for the visible green circle. Tracked hands turn opaque. keepInSight keeps a target visible by stopping
    // the ray short (when shown) and hiding a hand in front. False when no hand points now.
    public bool BeginPointingPicture(Camera camera, Bounds? keepInSight, bool showRay, out Vector3 end, out bool hit)
    {
        end = default;
        hit = false;
        if (inPicture || !TryGetPointingRay(out Ray ray)) return false;
        if (!beam) CreateBeam();
        inPicture = true;
        keptBeamOn = beam != null && beam.enabled;
        // Keep the real ray endpoint for interpretation, and its floor projection for the visible region ring.
        beamFrom = ray.origin;
        beamTo = PointerEnd(ray, out beamHit);
        if (showSelectionRegion && TryGetPointingFloorPoint(ray, out Vector3 floorPoint))
            UpdateSelectionRing(floorPoint);
        else if (selectionRing != null)
            selectionRing.enabled = false;
        if (showRay && beam != null && keptBeamOn && beamShownFrame >= Time.frameCount - 1)
            beamFrom = ray.origin;
        end = beamTo;
        hit = beamHit;
        keptStartWidth = beam != null ? beam.startWidth : 0f;
        keptEndWidth = beam != null ? beam.endWidth : 0f;
        keptStartColor = beam != null ? beam.startColor : Color.white;
        keptEndColor = beam != null ? beam.endColor : Color.white;
        keptDotOn = cursor != null && cursor.activeSelf;
        keptDotScale = cursor != null ? cursor.transform.localScale : Vector3.one;
        keptDotColor = cursorMaterial != null ? cursorMaterial.color : Color.white;
        Rect clear = default;
        bool keepClear = keepInSight.HasValue && TryPictureRect(camera, keepInSight.Value, out clear);
        if (showRay && beam != null)
        {
            Vector3 drawnTo = beamTo;
            bool lineShown = !keepClear || TryStopShort(camera, beamFrom, beamTo, clear, out drawnTo);
            beam.SetPosition(0, beamFrom);
            beam.SetPosition(1, drawnTo);
            beam.startWidth = PictureBeamWidth;
            beam.endWidth = Mathf.Max(PictureBeamWidth, Vector3.Distance(beamFrom, drawnTo) * PictureBeamSpread);
            beam.startColor = beam.endColor = PictureColor;
            beam.gameObject.layer = PictureLayer;
            beam.enabled = lineShown;
            if (cursor)
            {
                cursor.layer = PictureLayer;
                bool dot = beamHit && !keepClear;
                cursor.SetActive(dot);
                if (dot) PlaceDot(PictureDotScale);
                cursorMaterial.color = PictureColor;
            }
        }
        else
        {
            if (beam != null) beam.enabled = false;
            if (cursor != null) cursor.SetActive(false);
        }
        if (!pictureSkin)
        {
            Shader lit = Shader.Find("Universal Render Pipeline/Lit");
            if (lit)
            {
                pictureSkin = new Material(lit) { name = "Hand for pictures" };
                pictureSkin.SetColor("_BaseColor", PictureSkin);
            }
        }
        keptSkins.Clear();
        hiddenSkins.Clear();
        foreach (Hand hand in hands)
        {
            if (!hand.tracked || !hand.skin || !hand.skin.enabled) continue;
            if (keepClear && TryPictureRect(camera, hand.skin.bounds, out Rect handRect) && handRect.Overlaps(clear))
            {
                hiddenSkins.Add(hand.skin);
                hand.skin.enabled = false;
            }
            else if (pictureSkin)
            {
                keptSkins.Add(new KeyValuePair<Renderer, Material>(hand.skin, hand.skin.sharedMaterial));
                hand.skin.sharedMaterial = pictureSkin;
            }
        }
        return true;
    }

    // Where a box of space lies in a picture (0..1), a little wider all round; false when it is all behind the camera.
    static bool TryPictureRect(Camera camera, Bounds bounds, out Rect rect)
    {
        rect = default;
        bool found = false;
        float minX = 0f, minY = 0f, maxX = 0f, maxY = 0f;
        for (int i = 0; i < 8; i++)
        {
            Vector3 corner = bounds.center + Vector3.Scale(bounds.extents,
                new Vector3((i & 1) == 0 ? -1f : 1f, (i & 2) == 0 ? -1f : 1f, (i & 4) == 0 ? -1f : 1f));
            Vector3 seen = camera.WorldToViewportPoint(corner, Camera.MonoOrStereoscopicEye.Mono);
            if (seen.z <= 0f) continue;
            minX = found ? Mathf.Min(minX, seen.x) : seen.x;
            minY = found ? Mathf.Min(minY, seen.y) : seen.y;
            maxX = found ? Mathf.Max(maxX, seen.x) : seen.x;
            maxY = found ? Mathf.Max(maxY, seen.y) : seen.y;
            found = true;
        }
        if (found)
            rect = Rect.MinMaxRect(minX - PictureClearance, minY - PictureClearance, maxX + PictureClearance, maxY + PictureClearance);
        return found;
    }

    // The point of the line nearest its end that the picture shows outside clear; false when all of it lies inside.
    static bool TryStopShort(Camera camera, Vector3 from, Vector3 to, Rect clear, out Vector3 stop)
    {
        for (int i = PictureLineSteps; i >= 0; i--)
        {
            stop = Vector3.Lerp(from, to, i / (float)PictureLineSteps);
            Vector3 seen = camera.WorldToViewportPoint(stop, Camera.MonoOrStereoscopicEye.Mono);
            if (seen.z > 0f && !clear.Contains(new Vector2(seen.x, seen.y)))
                return true;
        }
        stop = from;
        return false;
    }

    // Everything back as the user sees it, after the picture.
    public void EndPointingPicture()
    {
        if (!inPicture) return;
        inPicture = false;
        int uiLayer = Mathf.Max(0, LayerMask.NameToLayer("UI"));
        if (beam)
        {
            beam.gameObject.layer = uiLayer;
            beam.startWidth = keptStartWidth;
            beam.endWidth = keptEndWidth;
            beam.startColor = keptStartColor;
            beam.endColor = keptEndColor;
            beam.SetPosition(1, beamTo);
            beam.enabled = keptBeamOn;
        }
        if (cursor)
        {
            cursor.layer = uiLayer;
            if (beamHit && keptDotOn) PlaceDot(1f);
            else cursor.transform.localScale = keptDotScale;
            cursorMaterial.color = keptDotColor;
            cursor.SetActive(keptDotOn);
        }
        foreach (KeyValuePair<Renderer, Material> kept in keptSkins)
            if (kept.Key) kept.Key.sharedMaterial = kept.Value;
        keptSkins.Clear();
        foreach (Renderer skin in hiddenSkins)
            if (skin) skin.enabled = true;
        hiddenSkins.Clear();
    }

    // The first thing the ray reaches beyond the hand itself (hit), or PointerReach along it.
    static Vector3 PointerEnd(Ray ray, out bool hit)
    {
        int uiLayer = LayerMask.NameToLayer("UI");
        int layers = uiLayer >= 0 ? Physics.DefaultRaycastLayers & ~(1 << uiLayer) : Physics.DefaultRaycastLayers;
        float nearest = PointerReach;
        hit = false;
        foreach (RaycastHit found in Physics.RaycastAll(ray, PointerReach, layers, QueryTriggerInteraction.Ignore))
            if (found.distance > OwnHandReach && found.distance < nearest)
            {
                nearest = found.distance;
                hit = true;
            }
        return ray.GetPoint(nearest);
    }

    void CreateBeam()
    {
        Shader shader = Shader.Find("Sprites/Default");
        if (!shader) shader = Shader.Find("Universal Render Pipeline/Unlit");
        if (!shader) return;
        int uiLayer = Mathf.Max(0, LayerMask.NameToLayer("UI"));
        GameObject holder = new GameObject("Gesture Pointer");
        holder.layer = uiLayer;
        holder.transform.SetParent(transform, false);
        beam = holder.AddComponent<LineRenderer>();
        beam.useWorldSpace = true;
        beam.positionCount = 2;
        beam.numCapVertices = 2;
        beam.material = new Material(shader);
        beam.shadowCastingMode = ShadowCastingMode.Off;
        beam.receiveShadows = false;
        beam.enabled = false;
        // The dot: an unlit sphere without a collider, so neither rays nor the drone's flight checks meet it.
        cursor = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        DestroyImmediate(cursor.GetComponent<Collider>());
        cursor.name = "Gesture Pointer Dot";
        cursor.layer = uiLayer;
        cursor.transform.SetParent(holder.transform, true);
        MeshRenderer dot = cursor.GetComponent<MeshRenderer>();
        cursorMaterial = new Material(shader);
        dot.sharedMaterial = cursorMaterial;
        dot.shadowCastingMode = ShadowCastingMode.Off;
        dot.receiveShadows = false;
        cursor.SetActive(false);
    }

    // Where a tracked Touch controller held in a hand (not one put down) is and which way it points, in world space.
    bool TryController(OVRInput.Controller controller, out Vector3 position, out Quaternion rotation)
    {
        position = default;
        rotation = Quaternion.identity;
        if (!rig && Time.time >= nextRigSearch)
        {
            rig = FindFirstObjectByType<OVRCameraRig>();
            nextRigSearch = Time.time + HandSearchInterval;
        }
        if (!rig || !rig.trackingSpace || !ControllerInHand(controller) || !OVRInput.GetControllerPositionTracked(controller))
            return false;
        position = rig.trackingSpace.TransformPoint(OVRInput.GetLocalControllerPosition(controller));
        rotation = rig.trackingSpace.rotation * OVRInput.GetLocalControllerRotation(controller);
        return true;
    }

    // A Touch controller is connected and held: with hands with controllers, one put down is still tracked, not in use.
    public static bool ControllerInHand(OVRInput.Controller controller) =>
        OVRInput.IsControllerConnected(controller) && OVRInput.GetControllerIsInHandState(
            controller == OVRInput.Controller.LTouch ? OVRInput.Hand.HandLeft : OVRInput.Hand.HandRight) !=
        OVRInput.ControllerInHandState.ControllerNotInHand;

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
        OVRManager.HMDMounted -= RecoverMixedInput;
        OVRManager.HMDAcquired -= RecoverMixedInput;
        OVRManager.VrFocusAcquired -= RecoverMixedInput;
        OVRManager.InputFocusAcquired -= RecoverMixedInput;
        ResetMultimodalRequest();
        foreach (Hand hand in hands)
        {
            hand.tracked = hand.hasPointer = false;
            hand.pose = Pose.None;
            hand.poseLostAt = hand.unsureSince = -1f;
            hand.pointerSpeed = 0f;
        }
        AnyHandTracked = LeftHandTracked = RightHandTracked = HandMoving = simulatedPointing = wasSimulatedPointing = false;
        if (selectionRing) selectionRing.enabled = false;
        if (beam) beam.enabled = false;
        if (cursor) cursor.SetActive(false);
    }

    void OnDestroy()
    {
        EndPointingPicture();
        if (cursorMaterial) Destroy(cursorMaterial);
        if (pictureSkin) Destroy(pictureSkin);
        if (selectionRing)
        {
            Material ringMaterial = selectionRing.sharedMaterial;
            Destroy(selectionRing.gameObject);
            if (ringMaterial) Destroy(ringMaterial);
        }
        if (beam)
        {
            Destroy(beam.material);
            Destroy(beam.gameObject);
        }
    }
}
