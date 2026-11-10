using System.Collections.Generic;
using UnityEngine;

// Validation-only stubs. No XR hardware, tracking, hands or drone behaviours are simulated.
// StudyPanel only requires a list of fingertip positions and the headset-presence property.
public sealed class HandGestureInput : MonoBehaviour
{
    public void GetIndexTips(List<Vector3> tips) { tips.Clear(); }
}

public sealed class OVRManager : MonoBehaviour
{
    public static OVRManager instance;
    public bool isUserPresent = true;
}
