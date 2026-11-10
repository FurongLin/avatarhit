using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.XR;

// Rays for pressing the study's panels from afar, as in the headset's own menus: a controller held in a hand aims along
// itself and presses with its trigger; a free hand aims with the system's hand ray and presses by pinching thumb and
// index finger. Meta's ray and cursor (OVRRayHelper) draw them, on the UI layer, which VLM captures skip. A trigger
// pressed while its ray is on a button presses only that button, so VoiceManager does not take it as push to talk. A
// hand showing a gesture (pointing, a raised palm, a thumb) has no ray, and a hand's ray shows only on a panel, so
// pointing at toys looks as before. Where the finger's ray chooses toys and boxes, a controller's ray too shows only on
// a panel (ControllerRayOnPanelsOnly): a second beam across the room, which cannot choose anything, misleads.
[DefaultExecutionOrder(-50), DisallowMultipleComponent]
public class PanelPointers : MonoBehaviour
{
    [Tooltip("Meta's ray and cursor (Meta XR Core SDK, Prefabs/OVRRayHelper); found by itself in the Editor when empty.")]
    public OVRRayHelper rayPrefab;
    [Tooltip("A controller's ray shows wherever it points, as in the headset's menus; off: only on a panel. A hand's ray " +
        "shows only on a panel.")]
    public bool controllerRayAlways = true;
    [Tooltip("Tells which hand shows a gesture; found on this object or in the scene when empty.")]
    public HandGestureInput hands;

    const string RayPrefabPath = "Packages/com.meta.xr.sdk.core/Prefabs/OVRRayHelper.prefab";
    // Where the drawn ray starts in front of its origin, and its shortest length, in metres.
    const float RayStart = .05f, MinLength = .1f;
    // The cursor floats this far in front of the panel and is drawn after it (panels have sorting order 150). Meta made it
    // for menus about CursorFullSizeAt away (13 cm wide); nearer it shrinks with the distance, keeping its apparent size,
    // so it does not hide a button's text.
    const float CursorLift = .005f, CursorFullSizeAt = 2f;
    const int SortingOrder = 200;
    const float RigSearchInterval = 2f;

    sealed class Pointer
    {
        public OVRInput.Controller controller;   // LTouch or RTouch for a controller
        public OVRHand hand;                     // or a hand
        public Transform aim;                    // the ray: from its position along its forward
        public bool ownsAim;                     // made here, for a hand
        public OVRRayHelper ray;
        public Vector3 beamScale, cursorScale;
        public bool down, onButton;
    }

    readonly List<Pointer> pointers = new List<Pointer>();
    OVRCameraRig rig;
    float nextRigSearch;
    bool warnedNoPrefab;

    void Reset() => FindRayPrefab();

    void Awake()
    {
        FindRayPrefab();
        if (!hands) hands = GetComponent<HandGestureInput>();
        if (!hands) hands = FindFirstObjectByType<HandGestureInput>();
    }

    void FindRayPrefab()
    {
#if UNITY_EDITOR
        if (!rayPrefab) rayPrefab = UnityEditor.AssetDatabase.LoadAssetAtPath<OVRRayHelper>(RayPrefabPath);
#endif
    }

    // Set by VoiceManager where pointing with a finger gives commands: the controllers' rays then show only on a panel,
    // whatever controllerRayAlways says.
    public bool ControllerRayOnPanelsOnly { get; set; }

    // The controller's trigger is held for a button its ray was on when pressed, not for talking.
    public bool PressesButton(OVRInput.Controller controller)
    {
        foreach (Pointer pointer in pointers)
            if (!pointer.hand && pointer.controller == controller) return pointer.onButton;
        return false;
    }

    void Update()
    {
        if (!FindRig()) return;
        bool headset = XRSettings.enabled && XRSettings.isDeviceActive;
        foreach (Pointer pointer in pointers) UpdatePointer(pointer, headset);
    }

    void UpdatePointer(Pointer pointer, bool headset)
    {
        OVRHand hand = pointer.hand;
        bool usable = headset && (hand ? AimHand(pointer) : AimController(pointer));
        bool held = hand ? hand.GetFingerIsPinching(OVRHand.HandFinger.Index)
            : OVRInput.Get(OVRInput.Button.PrimaryIndexTrigger, pointer.controller);
        StudyPanel panel = null;
        int button = -1;
        float distance = 0f;
        if (usable) StudyPanel.Raycast(new Ray(pointer.aim.position, pointer.aim.forward), out panel, out button, out distance);
        if (!held) pointer.onButton = false;
        else if (!pointer.down && button >= 0)
        {
            // The press is the button's, also while the button still waits and refuses it.
            pointer.onButton = true;
            panel.Press(button);
        }
        pointer.down = held;
        if (button >= 0) panel.PointAt(button);
        float strength = !usable ? 0f : hand ? hand.GetFingerPinchStrength(OVRHand.HandFinger.Index)
            : OVRInput.Get(OVRInput.Axis1D.PrimaryIndexTrigger, pointer.controller);
        Draw(pointer, usable && (panel != null || (!hand && controllerRayAlways && !ControllerRayOnPanelsOnly)), panel,
            distance, held, strength);
    }

    // The system's hand ray, as the headset's menus use it, while the hand is free and shows no gesture. OVRHand gives
    // it in tracking space.
    bool AimHand(Pointer pointer)
    {
        OVRHand hand = pointer.hand;
        if (!hand.isActiveAndEnabled || !hand.IsTracked || !hand.IsDataValid || !hand.IsPointerPoseValid ||
            hand.IsSystemGestureInProgress || (hands && hands.IsGesturing(hand)))
            return false;
        Transform pose = hand.PointerPose;
        if (pose.parent) pointer.aim.SetPositionAndRotation(pose.position, pose.rotation);
        else pointer.aim.SetLocalPositionAndRotation(pose.localPosition, pose.localRotation);
        return true;
    }

    // A controller in a hand points along its anchor, which follows it.
    static bool AimController(Pointer pointer) =>
        HandGestureInput.ControllerInHand(pointer.controller) && OVRInput.GetControllerPositionTracked(pointer.controller);

    // As OVRRayHelper.UpdatePointerRay draws, from the scales kept when made: its own Start would read them back after
    // a first drawing had changed them.
    void Draw(Pointer pointer, bool shown, StudyPanel panel, float distance, bool held, float strength)
    {
        OVRRayHelper ray = pointer.ray;
        if (!ray) return;
        if (ray.gameObject.activeSelf != shown) ray.gameObject.SetActive(shown);
        if (!shown) return;
        float length = Mathf.Max(MinLength, panel ? distance : ray.DefaultLength);
        if (ray.Renderer)
        {
            // The ray's mesh is two units long along its y.
            Transform beam = ray.Renderer.transform;
            beam.localPosition = Vector3.forward * ((RayStart + length) * .5f);
            beam.localScale = new Vector3(pointer.beamScale.x, (length - RayStart) * .5f, pointer.beamScale.z);
            ray.Renderer.sharedMaterial = held && ray.PinchMaterial ? ray.PinchMaterial : ray.NormalMaterial;
        }
        bool onPanel = panel != null;
        if (!ray.Cursor) return;
        if (ray.Cursor.activeSelf != onPanel) ray.Cursor.SetActive(onPanel);
        if (!onPanel) return;
        Vector3 facing = panel.Facing;
        ray.Cursor.transform.SetPositionAndRotation(pointer.aim.position + pointer.aim.forward * distance + facing * CursorLift,
            Quaternion.LookRotation(facing));
        ray.Cursor.transform.localScale = Mathf.Lerp(1f, .5f, strength) * Mathf.Min(1f, distance / CursorFullSizeAt) *
            pointer.cursorScale;
        if (ray.CursorFill) ray.CursorFill.color = new Color(1f, 1f, 1f, strength);
    }

    // ---------- Construction ----------

    // A ray for each controller and each hand of the camera rig.
    bool FindRig()
    {
        if (rig && rig.trackingSpace) return true;
        if (Time.unscaledTime < nextRigSearch) return false;
        nextRigSearch = Time.unscaledTime + RigSearchInterval;
        Clear();
        rig = FindFirstObjectByType<OVRCameraRig>();
        if (!rig || !rig.trackingSpace) return false;
        Add(OVRInput.Controller.LTouch, null, rig.leftControllerAnchor);
        Add(OVRInput.Controller.RTouch, null, rig.rightControllerAnchor);
        foreach (OVRHand hand in FindObjectsByType<OVRHand>(FindObjectsSortMode.None))
        {
            Transform aim = new GameObject(hand.name + " Panel Ray").transform;
            aim.SetParent(rig.trackingSpace, false);
            Add(OVRInput.Controller.None, hand, aim);
        }
        return true;
    }

    void Add(OVRInput.Controller controller, OVRHand hand, Transform aim)
    {
        if (!aim) return;
        var pointer = new Pointer { controller = controller, hand = hand, aim = aim, ownsAim = hand != null };
        pointers.Add(pointer);
        if (!rayPrefab)
        {
            if (!warnedNoPrefab) Debug.LogWarning("[PanelPointers] No Ray Prefab: rays press the panels but are not drawn.");
            warnedNoPrefab = true;
            return;
        }
        OVRRayHelper ray = Instantiate(rayPrefab, aim, false);
        // Drawn here instead (see Draw); disabled before its Start.
        ray.enabled = false;
        ray.name = (hand ? hand.name : controller.ToString()) + " Ray";
        if (ray.Renderer) pointer.beamScale = ray.Renderer.transform.localScale;
        if (ray.Cursor) pointer.cursorScale = ray.Cursor.transform.localScale;
        int uiLayer = Mathf.Max(0, LayerMask.NameToLayer("UI"));
        foreach (Transform part in ray.GetComponentsInChildren<Transform>(true)) part.gameObject.layer = uiLayer;
        foreach (Renderer part in ray.GetComponentsInChildren<Renderer>(true))
        {
            part.sortingOrder = SortingOrder;
            part.shadowCastingMode = ShadowCastingMode.Off;
            part.receiveShadows = false;
        }
        ray.gameObject.SetActive(false);
        pointer.ray = ray;
    }

    void Clear()
    {
        foreach (Pointer pointer in pointers)
        {
            if (pointer.ray) Destroy(pointer.ray.gameObject);
            if (pointer.ownsAim && pointer.aim) Destroy(pointer.aim.gameObject);
        }
        pointers.Clear();
    }

    void OnDisable()
    {
        foreach (Pointer pointer in pointers)
        {
            pointer.down = pointer.onButton = false;
            if (pointer.ray) pointer.ray.gameObject.SetActive(false);
        }
    }

    void OnDestroy() => Clear();
}
