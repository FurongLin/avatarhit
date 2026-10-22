// LEGACY (ground robot / humanoid avatar): disabled - the voice tasks now drive the claw drone
// (DroneMove + ClawDrone). Add LEGACY_GROUND_ROBOT to Player Settings > Scripting Define Symbols to restore.
#if LEGACY_GROUND_ROBOT
// MobileManipulator - Unity procedural six-axis mobile manipulator.
// Exit Play mode, then component menu > Rebuild Robot to regenerate the model.
// +Z forward, +Y up. Root scale MUST be (1,1,1). Assign XR camera to User.
// Joint angles are TARGETS. Use SetJointAngle/SetJointTargets; do not rotate pivots directly.
// The collision guard stops motion; it is not a path planner or a rigid-body solver.
using System;
using System.Collections.Generic;
using UnityEngine;
#if UNITY_EDITOR
using UnityEditor;
using UnityEditor.SceneManagement;
#endif

[ExecuteAlways, DisallowMultipleComponent]
public class MobileManipulator : MonoBehaviour
{
    const int ModelVersion = 4;
    const int BodyGroup = -10, MastGroup = -11, HeadGroup = 10;
    const float UpperLength = .55f, ForearmLength = .48f;
    static readonly float[] Home = { 0f, -20f, 85f, 0f, 35f, 0f };

    [Serializable]
    public class RevoluteJoint
    {
        public string label;
        public Transform pivot;
        public Vector3 axis;
        public float min, max;
        [Range(-180, 180)] public float angle;
        [HideInInspector] public float actualAngle;
    }
    [Serializable]
    class CollisionPart
    {
        public BoxCollider box;
        public int group;
        public bool shaft;
    }

    [Header("Arm: six joint TARGET angles, degrees")]
    public RevoluteJoint[] joints;
    [Range(5, 120)] public float jointSpeed = 55f;
    [Header("Head: assign XR camera / Main Camera")]
    public Transform user;
    public bool lookAtUser = true;
    public float headTurnSpeed = 80f;
    [Range(0, 120)] public float maxHeadYaw = 95f;
    [Range(0, 70)] public float maxHeadPitch = 50f;
    [Range(0, 1)] public float gripperOpen = .7f;
    [Header("Collision guard (kinematic motion)")]
    public bool preventSelfCollision = true;
    public bool checkEnvironment = true;
    [Tooltip("Include walls, tables and floors. Exclude XR/player and held-object layers as appropriate.")]
    public LayerMask obstacleLayers = ~0;
    [Tooltip("Optional held object to exclude from environment checks while gripping.")]
    public Transform heldObject;
    [Tooltip("Joint-space subdivision; smaller reduces missed collisions, but costs more CPU.")]
    [Range(.1f, 2f)] public float collisionStepDegrees = .5f;
    public bool showCollisionVolumes = false;
    [SerializeField] string motionStatus = "Ready";
    public string MotionStatus { get { return motionStatus; } }
    public string ArmMotionStatus { get; private set; } = "Ready";
    public bool IsReady => ValidRig() && toolTip;
    public float GripperOpening => actualGrip;
    // A conversation may temporarily request eye contact without changing User / Look At User.
    public Transform HeadAttentionTarget { get; private set; }
    public void SetHeadAttentionTarget(Transform target) { HeadAttentionTarget = target; }
    public void ClearHeadAttentionTarget(Transform target)
    {
        if (HeadAttentionTarget == target) HeadAttentionTarget = null;
    }
    public float WristToTipDistance => IsReady ? Vector3.Distance(joints[4].pivot.position, toolTip.position) : 0f;
    public float ReachDistance
    {
        get
        {
            if (!IsReady) return 0f;
            float length = Vector3.Distance(joints[5].pivot.position, toolTip.position);
            for (int i = 1; i < 5; i++)
                length += Vector3.Distance(joints[i].pivot.position, joints[i + 1].pivot.position);
            return length;
        }
    }
    [HideInInspector] public Transform headYaw, headPitch, leftFinger, rightFinger, toolTip;
    [HideInInspector] public Transform[] wheels;
    [SerializeField, HideInInspector] Transform generated;
    [SerializeField, HideInInspector] Material shell, dark, metal, accent, eyes;
    [SerializeField, HideInInspector] List<CollisionPart> collisionParts = new List<CollisionPart>();
    [SerializeField, HideInInspector] int builtVersion;
    [SerializeField, HideInInspector] float actualYaw, actualPitch, actualGrip = .7f;
    readonly float[] trialAngles = new float[6];
    readonly float[] ikAngles = new float[6];
    readonly float[] ikJacobian = new float[36];
    readonly float[] ikMatrix = new float[36];
    readonly float[] ikError = new float[6];
    readonly float[] ikSolution = new float[6];
    readonly Collider[] nearby = new Collider[128];
    bool ready;

    void OnEnable() { ready = false; }
    void Start()
    {
        // Editor rebuild is explicit so loading an old scene never silently deletes its subtree.
        if (Application.isPlaying && (!generated || builtVersion != ModelVersion)) Build();
        if (Application.isPlaying && !user && Camera.main) user = Camera.main.transform;
    }
    bool ValidRig()
    {
        if (!generated || builtVersion != ModelVersion || joints == null || joints.Length != 6) return false;
        foreach (var j in joints) if (j == null || !j.pivot) return false;
        return headYaw && headPitch && leftFinger && rightFinger;
    }
    void LateUpdate()
    {
        if (!ValidRig()) { motionStatus = "Use component menu: Rebuild Robot"; return; }
        Vector3 s = transform.lossyScale;
        if ((s - Vector3.one).sqrMagnitude > .00001f)
        { motionStatus = "Set robot and parent scale to (1,1,1)"; return; }
        if (!ready) { ApplyAcceptedPose(); ready = true; }
        float dt = Application.isPlaying ? Mathf.Min(Time.deltaTime, .05f) : 1f / 30f;
        motionStatus = "Ready";
        // Only needed for environment broad-phase after external scripts move scene colliders.
        if (checkEnvironment) Physics.SyncTransforms();
        MoveArm(dt);
        MoveHead(dt);
        MoveGripper(dt);
    }

    public void SetJointAngle(int index, float degrees)
    {
        if (!ValidRig() || index < 0 || index >= 6 || float.IsNaN(degrees) || float.IsInfinity(degrees)) return;
        joints[index].angle = Mathf.Clamp(degrees, joints[index].min, joints[index].max);
    }
    public void SetJointTargets(float[] degrees)
    {
        if (degrees == null || degrees.Length != 6) return;
        for (int i = 0; i < 6; i++) SetJointAngle(i, degrees[i]);
    }
    public void HoldCurrentArmPose()
    {
        if (!ValidRig()) return;
        for (int i = 0; i < 6; i++) joints[i].angle = joints[i].actualAngle;
    }
    public void ReachTo(Vector3 worldPosition, Quaternion worldRotation, float orientationWeight = .2f)
    {
        if (!IsReady || !Finite(worldPosition) || !Finite(worldRotation)) return;
        float rotationLength = Mathf.Sqrt(Quaternion.Dot(worldRotation, worldRotation));
        if (!Finite(rotationLength) || rotationLength < .0001f) return;
        worldRotation = new Quaternion(worldRotation.x / rotationLength, worldRotation.y / rotationLength,
            worldRotation.z / rotationLength, worldRotation.w / rotationLength);
        for (int i = 0; i < 6; i++)
        {
            var joint = joints[i];
            if (!Finite(joint.actualAngle) || !Finite(joint.min) || !Finite(joint.max) ||
                joint.min > joint.max || !Finite(joint.axis) || joint.axis.sqrMagnitude < .0001f) return;
            ikAngles[i] = Mathf.Clamp(joint.actualAngle, joint.min, joint.max);
        }

        orientationWeight = Mathf.Clamp(orientationWeight, 0f, 1f);
        const float damping = .05f;
        try
        {
            // Trial poses are only forward-kinematics evaluations. Physical motion
            // remains governed by MoveArm's speed and collision checks in LateUpdate.
            for (int i = 0; i < 6; i++) ApplyJoint(i, ikAngles[i]);
            for (int iteration = 0; iteration < 12; iteration++)
            {
                Vector3 tipPosition = toolTip.position;
                Vector3 positionError = worldPosition - tipPosition;
                Quaternion delta = worldRotation * Quaternion.Inverse(toolTip.rotation);
                // Use the shortest rotation so equivalent quaternion signs agree.
                if (delta.w < 0f) delta = new Quaternion(-delta.x, -delta.y, -delta.z, -delta.w);
                Vector3 orientationError = new Vector3(delta.x, delta.y, delta.z);
                float sinHalfAngle = orientationError.magnitude;
                if (sinHalfAngle > .000001f)
                    orientationError *= 2f * Mathf.Atan2(sinHalfAngle, delta.w) / sinHalfAngle;
                else
                    orientationError *= 2f;
                if (!Finite(positionError) || !Finite(orientationError)) return;
                if (positionError.sqrMagnitude < .000025f &&
                    (orientationWeight == 0f || orientationError.sqrMagnitude < .0012f)) break;

                ikError[0] = positionError.x; ikError[1] = positionError.y; ikError[2] = positionError.z;
                ikError[3] = orientationError.x * orientationWeight;
                ikError[4] = orientationError.y * orientationWeight;
                ikError[5] = orientationError.z * orientationWeight;
                for (int column = 0; column < 6; column++)
                {
                    var joint = joints[column];
                    Vector3 axis = joint.pivot.TransformDirection(joint.axis).normalized;
                    Vector3 linear = Vector3.Cross(axis, tipPosition - joint.pivot.position);
                    if (!Finite(linear) || !Finite(axis)) return;
                    ikJacobian[column] = linear.x;
                    ikJacobian[6 + column] = linear.y;
                    ikJacobian[12 + column] = linear.z;
                    ikJacobian[18 + column] = axis.x * orientationWeight;
                    ikJacobian[24 + column] = axis.y * orientationWeight;
                    ikJacobian[30 + column] = axis.z * orientationWeight;
                }
                // Damped least squares: dTheta = J^T (J J^T + lambda^2 I)^-1 error.
                for (int row = 0; row < 6; row++)
                {
                    ikSolution[row] = ikError[row];
                    for (int column = 0; column < 6; column++)
                    {
                        float value = row == column ? damping * damping : 0f;
                        for (int joint = 0; joint < 6; joint++)
                            value += ikJacobian[row * 6 + joint] * ikJacobian[column * 6 + joint];
                        ikMatrix[row * 6 + column] = value;
                    }
                }
                if (!SolveIkSystem()) break;
                float largestStep = 0f;
                for (int joint = 0; joint < 6; joint++)
                {
                    float radians = 0f;
                    for (int row = 0; row < 6; row++) radians += ikJacobian[row * 6 + joint] * ikSolution[row];
                    if (!Finite(radians)) return;
                    float next = Mathf.Clamp(ikAngles[joint] + Mathf.Clamp(radians * Mathf.Rad2Deg, -10f, 10f),
                        joints[joint].min, joints[joint].max);
                    largestStep = Mathf.Max(largestStep, Mathf.Abs(next - ikAngles[joint]));
                    ikAngles[joint] = next;
                }
                for (int i = 0; i < 6; i++) ApplyJoint(i, ikAngles[i]);
                if (largestStep < .001f) break;
            }
        }
        finally
        {
            for (int i = 0; i < 6; i++) ApplyJoint(i, joints[i].actualAngle);
        }
        SetJointTargets(ikAngles);
    }
    bool SolveIkSystem()
    {
        // Partial-pivot Gaussian elimination in reusable six-by-six buffers.
        for (int column = 0; column < 6; column++)
        {
            int pivot = column;
            for (int row = column + 1; row < 6; row++)
                if (Mathf.Abs(ikMatrix[row * 6 + column]) > Mathf.Abs(ikMatrix[pivot * 6 + column])) pivot = row;
            float divisor = ikMatrix[pivot * 6 + column];
            if (!Finite(divisor) || Mathf.Abs(divisor) < .0000001f) return false;
            if (pivot != column)
            {
                for (int entry = column; entry < 6; entry++)
                {
                    float value = ikMatrix[column * 6 + entry];
                    ikMatrix[column * 6 + entry] = ikMatrix[pivot * 6 + entry];
                    ikMatrix[pivot * 6 + entry] = value;
                }
                float right = ikSolution[column]; ikSolution[column] = ikSolution[pivot]; ikSolution[pivot] = right;
            }
            for (int row = column + 1; row < 6; row++)
            {
                float factor = ikMatrix[row * 6 + column] / divisor;
                for (int entry = column; entry < 6; entry++)
                    ikMatrix[row * 6 + entry] -= factor * ikMatrix[column * 6 + entry];
                ikSolution[row] -= factor * ikSolution[column];
            }
        }
        for (int row = 5; row >= 0; row--)
        {
            float value = ikSolution[row];
            for (int column = row + 1; column < 6; column++) value -= ikMatrix[row * 6 + column] * ikSolution[column];
            ikSolution[row] = value / ikMatrix[row * 6 + row];
            if (!Finite(ikSolution[row])) return false;
        }
        return true;
    }
    static bool Finite(float value) { return !float.IsNaN(value) && !float.IsInfinity(value); }
    static bool Finite(Vector3 value) { return Finite(value.x) && Finite(value.y) && Finite(value.z); }
    static bool Finite(Quaternion value) { return Finite(value.x) && Finite(value.y) && Finite(value.z) && Finite(value.w); }
    [ContextMenu("Move To Home Pose")]
    public void MoveToHomePose() { SetJointTargets(Home); }

    void MoveArm(float dt)
    {
        ArmMotionStatus = "Ready";
        float sum = 0f;
        for (int i = 0; i < 6; i++)
        {
            var j = joints[i];
            if (float.IsNaN(j.angle) || float.IsInfinity(j.angle)) j.angle = j.actualAngle;
            j.angle = Mathf.Clamp(j.angle, j.min, j.max);
            trialAngles[i] = Mathf.MoveTowards(j.actualAngle, j.angle, Mathf.Max(0, jointSpeed) * dt);
            sum += Mathf.Abs(trialAngles[i] - j.actualAngle);
        }
        if (sum < .00001f) return;
        int steps = Mathf.Max(1, Mathf.CeilToInt(sum / Mathf.Max(.1f, collisionStepDegrees)));
        // Recompute remaining fraction so each sample has a bounded angular increment.
        for (int step = 0; step < steps; step++)
        {
            for (int i = 0; i < 6; i++)
                joints[i].pivot.localRotation = Quaternion.AngleAxis(
                    Mathf.Lerp(joints[i].actualAngle, trialAngles[i], 1f / (steps-step)), joints[i].axis);
            string reason;
            if (PoseBlocked(0, out reason))
            {
                for (int i = 0; i < 6; i++) ApplyJoint(i, joints[i].actualAngle);
                ArmMotionStatus = motionStatus = "Arm stopped: " + reason; return;
            }
            for (int i = 0; i < 6; i++)
                joints[i].actualAngle = Mathf.Lerp(joints[i].actualAngle, trialAngles[i], 1f / (steps-step));
        }
    }
    void MoveHead(float dt)
    {
        Transform target = HeadAttentionTarget ? HeadAttentionTarget : lookAtUser ? user : null;
        if (!target) return;
        Vector3 d = headYaw.parent.InverseTransformDirection(target.position - headYaw.position);
        if (d.sqrMagnitude < .0001f) return;
        float yaw = Mathf.Clamp(Mathf.Atan2(d.x,d.z)*Mathf.Rad2Deg,-maxHeadYaw,maxHeadYaw);
        float pitch = Mathf.Clamp(-Mathf.Atan2(d.y,new Vector2(d.x,d.z).magnitude)*Mathf.Rad2Deg,-maxHeadPitch,maxHeadPitch);
        yaw = Mathf.MoveTowards(actualYaw, yaw, Mathf.Max(0, headTurnSpeed)*dt);
        pitch = Mathf.MoveTowards(actualPitch, pitch, Mathf.Max(0, headTurnSpeed)*dt);
        float sum = Mathf.Abs(yaw-actualYaw)+Mathf.Abs(pitch-actualPitch);
        if (sum < .00001f) return;
        int steps = Mathf.Max(1,Mathf.CeilToInt(sum/Mathf.Max(.1f,collisionStepDegrees)));
        for (int k=0;k<steps;k++)
        {
            float y=Mathf.Lerp(actualYaw,yaw,1f/(steps-k));
            float p=Mathf.Lerp(actualPitch,pitch,1f/(steps-k));
            ApplyHead(y,p);
            string reason;
            if(PoseBlocked(1,out reason)) { ApplyHead(actualYaw,actualPitch); motionStatus="Head stopped: "+reason; return; }
            actualYaw=y; actualPitch=p;
        }
    }
    void MoveGripper(float dt)
    {
        float target=Mathf.MoveTowards(actualGrip,Mathf.Clamp01(gripperOpen),dt);
        if(Mathf.Abs(target-actualGrip)<.00001f) return;
        // <= 1mm jaw travel per sample.
        int steps=Mathf.Max(1,Mathf.CeilToInt(Mathf.Abs(target-actualGrip)*.07f/.001f));
        for(int k=0;k<steps;k++)
        {
            float g=Mathf.Lerp(actualGrip,target,1f/(steps-k)); ApplyGrip(g);
            string reason;
            if(PoseBlocked(2,out reason)) { ApplyGrip(actualGrip); motionStatus="Gripper stopped: "+reason; return; }
            actualGrip=g;
        }
    }
    void ApplyJoint(int i,float angle) { joints[i].pivot.localRotation=Quaternion.AngleAxis(angle,joints[i].axis); }
    void ApplyHead(float y,float p) { headYaw.localRotation=Quaternion.Euler(0,y,0); headPitch.localRotation=Quaternion.Euler(p,0,0); }
    void ApplyGrip(float g)
    {
        float halfGap=Mathf.Lerp(.020f,.090f,g);
        leftFinger.localPosition=new Vector3(-halfGap,0,.075f);
        rightFinger.localPosition=new Vector3(halfGap,0,.075f);
    }
    void ApplyAcceptedPose()
    {
        for(int i=0;i<6;i++) ApplyJoint(i,joints[i].actualAngle);
        ApplyHead(actualYaw,actualPitch); ApplyGrip(actualGrip);
    }
    static bool Changed(CollisionPart p,int mode)
    {
        return mode==1 ? p.group==HeadGroup : mode==2 ? p.group==4 : p.group>=1 && p.group<=4;
    }
    static bool Connected(CollisionPart a,CollisionPart b)
    {
        if(a.group==b.group) return true;
        // Adjacent links share a bearing interface; do not block their intended joint contact.
        if(a.group>=0 && a.group<=4 && b.group>=0 && b.group<=4 && Mathf.Abs(a.group-b.group)<=1) return true;
        if((a.group==BodyGroup && b.group==0)||(b.group==BodyGroup && a.group==0)) return true;
        if((a.group==MastGroup && b.group==HeadGroup)||(b.group==MastGroup && a.group==HeadGroup)) return true;
        return false;
    }
    bool PoseBlocked(int mode,out string reason)
    {
        reason="";
        if(preventSelfCollision)
            for(int i=0;i<collisionParts.Count;i++) for(int k=i+1;k<collisionParts.Count;k++)
            {
                var a=collisionParts[i]; var b=collisionParts[k];
                if(!a.box || !b.box || (!Changed(a,mode) && !Changed(b,mode)) || Connected(a,b)) continue;
                if(Intersect(a.box,b.box)) { reason=a.box.name+" / "+b.box.name; return true; }
            }
        if(!checkEnvironment) return false;
        foreach(var p in collisionParts)
        {
            if(!p.box || !Changed(p,mode)) continue;
            var t=p.box.transform;
            Vector3 half=Vector3.Scale(p.box.size*.5f,Abs(t.lossyScale));
            int n=Physics.OverlapBoxNonAlloc(t.TransformPoint(p.box.center),half,nearby,t.rotation,obstacleLayers,QueryTriggerInteraction.Ignore);
            // A full buffer might omit an obstacle: stop rather than silently accept the pose.
            if(n==nearby.Length) { reason="too many nearby colliders; narrow Obstacle Layers"; return true; }
            for(int i=0;i<n;i++)
            {
                var other=nearby[i]; if(!other || other.transform.IsChildOf(transform)) continue;
                if(heldObject && other.transform.IsChildOf(heldObject)) continue;
                if(Intersect(p.box,other)) { reason=p.box.name+" / "+other.name; return true; }
            }
        }
        return false;
    }
    static Vector3 Abs(Vector3 v) { return new Vector3(Mathf.Abs(v.x),Mathf.Abs(v.y),Mathf.Abs(v.z)); }
    static bool Intersect(Collider a,Collider b)
    {
        Vector3 direction; float depth;
        return Physics.ComputePenetration(a,a.transform.position,a.transform.rotation,b,b.transform.position,b.transform.rotation,out direction,out depth) && depth>.0001f;
    }
    public void RollWheels(float distanceMetres)
    {
        if(wheels==null) return;
        foreach(var w in wheels) if(w) w.Rotate(Vector3.right,distanceMetres/.145f*Mathf.Rad2Deg,Space.Self);
    }

    [ContextMenu("Rebuild Robot")]
    public void Build()
    {
#if UNITY_EDITOR
        if(!Application.isPlaying && EditorUtility.IsPersistent(this))
        { Debug.LogWarning("Rebuild a scene instance, then save it as a prefab.",this); return; }
#endif
        if(generated)
        {
            generated.gameObject.SetActive(false);
#if UNITY_EDITOR
            if(!Application.isPlaying) Undo.DestroyObjectImmediate(generated.gameObject); else Destroy(generated.gameObject);
#else
            Destroy(generated.gameObject);
#endif
        }
#if UNITY_EDITOR
        if(!Application.isPlaying) Undo.RecordObject(this,"Rebuild robot");
#endif
        EnsureMaterials(); collisionParts=new List<CollisionPart>();
        generated=Node("RobotGeometry_v2",transform,Vector3.zero);
        // Main body is 11cm thick, with a low 29.8cm top deck.
        Shape("Chassis",PrimitiveType.Cube,generated,new Vector3(0,.235f,0),new Vector3(.70f,.11f,.88f),shell);
        Shape("LowerFrame",PrimitiveType.Cube,generated,new Vector3(0,.178f,0),new Vector3(.59f,.035f,.76f),dark);
        Shape("TopDeck",PrimitiveType.Cube,generated,new Vector3(0,.294f,0),new Vector3(.65f,.008f,.83f),metal);
        Shape("FrontBumper",PrimitiveType.Cube,generated,new Vector3(0,.225f,.455f),new Vector3(.64f,.065f,.04f),dark);
        Shape("StatusLight",PrimitiveType.Cube,generated,new Vector3(0,.26f,.444f),new Vector3(.28f,.018f,.01f),eyes);
        Box(generated,"BaseClearance",new Vector3(0,.229f,0),new Vector3(.72f,.15f,.96f),BodyGroup,false);
        var physical=generated.gameObject.AddComponent<BoxCollider>(); physical.center=new Vector3(0,.229f,0); physical.size=new Vector3(.70f,.138f,.94f);
        wheels=new Transform[4]; int n=0;
        foreach(float x in new[]{-.405f,.405f}) foreach(float z in new[]{-.29f,.29f})
        {
            Transform w=Node("Wheel_"+n,generated,new Vector3(x,.145f,z)); wheels[n++]=w;
            Cylinder("Tyre",w,Vector3.zero,.29f,.10f,Vector3.right,dark);
            Cylinder("Hub",w,new Vector3(Mathf.Sign(x)*.053f,0,0),.16f,.012f,Vector3.right,metal);
            Shape("Spoke",PrimitiveType.Cube,w,new Vector3(Mathf.Sign(x)*.062f,0,0),new Vector3(.012f,.12f,.025f),accent);
            // Wheel clearance is fixed to the chassis, not the rotating cosmetic wheel.
            Box(generated,"WheelClearance_"+n,new Vector3(x,.145f,z),new Vector3(.125f,.30f,.30f),BodyGroup,false);
        }
        // Industrial anthropomorphic 6R chain: Y, X, X, Y, X, Y.
        // J4's axis passes through J5's centre; J5 and J6 intersect there (spherical wrist).
        joints=new RevoluteJoint[6];
        Transform j1=Joint(0,"J1_BaseYaw",generated,new Vector3(0,.345f,-.23f),Vector3.up,-180,180);
        Cylinder("Turntable",j1,Vector3.zero,.25f,.09f,Vector3.up,metal);
        Shape("ShoulderPedestal",PrimitiveType.Cube,j1,new Vector3(0,.075f,0),new Vector3(.16f,.15f,.15f),shell);
        Box(j1,"TurretClearance",new Vector3(0,.045f,0),new Vector3(.26f,.19f,.26f),0,false);
        Transform j2=Joint(1,"J2_ShoulderPitch",j1,new Vector3(0,.15f,0),Vector3.right,-100,110);
        Bearing(j2,.19f,.24f);
        Box(j2,"ShoulderClearance",Vector3.zero,new Vector3(.27f,.20f,.20f),1,true);
        Link(j2,UpperLength,.135f,.11f,"UpperArm",1);
        Transform j3=Joint(2,"J3_ElbowPitch",j2,new Vector3(0,UpperLength,0),Vector3.right,-155,155);
        Bearing(j3,.165f,.205f);
        Link(j3,ForearmLength,.115f,.095f,"Forearm",2);
        Box(j3,"ElbowClearance",Vector3.zero,new Vector3(.215f,.175f,.175f),2,true);
        Transform j4=Joint(3,"J4_ForearmRoll",j3,new Vector3(0,ForearmLength,0),Vector3.up,-180,180);
        Cylinder("RollBearing",j4,Vector3.zero,.125f,.07f,Vector3.up,metal);
        // Two side cheeks support the wrist pitch shaft, leaving a central clearance slot.
        foreach(float x in new[]{-.082f,.082f})
            Shape("WristYoke",PrimitiveType.Cube,j4,new Vector3(x,.065f,0),new Vector3(.026f,.13f,.085f),shell);
        Box(j4,"WristYokeClearance",new Vector3(0,.045f,0),new Vector3(.20f,.17f,.14f),2,true);
        Transform j5=Joint(4,"J5_WristPitch",j4,new Vector3(0,.105f,0),Vector3.right,-150,150);
        Cylinder("WristPitchBearing",j5,Vector3.zero,.095f,.18f,Vector3.right,metal);
        Shape("WristOutput",PrimitiveType.Cube,j5,new Vector3(0,.045f,0),new Vector3(.065f,.09f,.065f),shell);
        Box(j5,"WristClearance",new Vector3(0,.037f,0),new Vector3(.09f,.15f,.105f),3,true);
        Transform j6=Joint(5,"J6_ToolRoll",j5,new Vector3(0,.10f,0),Vector3.up,-180,180);
        Cylinder("ToolFlange",j6,Vector3.zero,.105f,.04f,Vector3.up,metal);
        // Gripper +Z maps to wrist +Y. The old +90 rotation pointed it back into the wrist.
        Transform grip=Node("Gripper",j6,new Vector3(0,.045f,0)); grip.localRotation=Quaternion.Euler(-90,0,0);
        Shape("Palm",PrimitiveType.Cube,grip,Vector3.zero,new Vector3(.22f,.065f,.075f),dark);
        Box(grip,"PalmClearance",Vector3.zero,new Vector3(.23f,.075f,.085f),4,true);
        leftFinger=Node("LeftFinger",grip,Vector3.zero); rightFinger=Node("RightFinger",grip,Vector3.zero);
        foreach(var f in new[]{leftFinger,rightFinger})
        {
            Shape("Finger",PrimitiveType.Cube,f,Vector3.zero,new Vector3(.028f,.05f,.13f),metal);
            Shape("RubberTip",PrimitiveType.Cube,f,new Vector3(0,0,.061f),new Vector3(.032f,.054f,.018f),dark);
            Box(f,"FingerClearance",Vector3.zero,new Vector3(.034f,.058f,.145f),4,true);
        }
        toolTip=Node("ToolTip",grip,new Vector3(0,0,.15f));
        // Head centre lowered from 0.93m to 0.55m; arm mounts at the rear.
        Shape("HeadMast",PrimitiveType.Cube,generated,new Vector3(0,.385f,.30f),new Vector3(.065f,.18f,.065f),metal);
        Box(generated,"MastClearance",new Vector3(0,.385f,.30f),new Vector3(.075f,.19f,.075f),MastGroup,false);
        headYaw=Node("HeadYaw",generated,new Vector3(0,.55f,.30f));
        Cylinder("NeckYaw",headYaw,new Vector3(0,-.085f,0),.10f,.045f,Vector3.up,metal);
        // Coincident yaw/pitch axes avoid a wide orbital sweep of the head.
        headPitch=Node("HeadPitch",headYaw,Vector3.zero);
        Shape("HeadShell",PrimitiveType.Cube,headPitch,Vector3.zero,new Vector3(.28f,.17f,.18f),shell);
        Shape("Face",PrimitiveType.Cube,headPitch,new Vector3(0,0,.097f),new Vector3(.245f,.13f,.018f),dark);
        foreach(float x in new[]{-.068f,.068f}) Shape("Eye",PrimitiveType.Sphere,headPitch,new Vector3(x,.017f,.112f),new Vector3(.045f,.045f,.018f),eyes);
        Shape("Mouth",PrimitiveType.Cube,headPitch,new Vector3(0,-.04f,.109f),new Vector3(.065f,.009f,.01f),accent);
        Box(headPitch,"HeadClearance",new Vector3(0,0,.012f),new Vector3(.30f,.19f,.23f),HeadGroup,true);
        actualYaw=actualPitch=0; actualGrip=Mathf.Clamp01(gripperOpen);
        builtVersion=ModelVersion; ready=true; ApplyAcceptedPose();
        motionStatus="Ready";
#if UNITY_EDITOR
        if(!Application.isPlaying)
        {
            PersistMaterials(); Undo.RegisterCreatedObjectUndo(generated.gameObject,"Rebuild robot");
            EditorUtility.SetDirty(this); PrefabUtility.RecordPrefabInstancePropertyModifications(this);
            if(gameObject.scene.IsValid()) EditorSceneManager.MarkSceneDirty(gameObject.scene);
        }
#endif
    }
    Transform Joint(int i,string label,Transform parent,Vector3 pos,Vector3 axis,float min,float max)
    {
        Transform t=Node(label,parent,pos);
        joints[i]=new RevoluteJoint{label=label,pivot=t,axis=axis,min=min,max=max,angle=Home[i],actualAngle=Home[i]}; return t;
    }
    void Bearing(Transform p,float diameter,float width)
    {
        Cylinder("JointShaft",p,Vector3.zero,diameter,width,Vector3.right,metal);
        foreach(float sign in new[]{-1f,1f}) Cylinder("BearingCap",p,new Vector3(sign*(width*.5f+.006f),0,0),diameter*.7f,.016f,Vector3.right,accent);
    }
    void Link(Transform p,float length,float width,float depth,string label,int group)
    {
        // Link covers stop short of bearing centres; cylinders form the mechanical interfaces.
        Shape(label,PrimitiveType.Cube,p,new Vector3(0,length*.5f,0),new Vector3(width,length-.10f,depth),shell);
        Shape(label+"Stripe",PrimitiveType.Cube,p,new Vector3(0,length*.5f,-depth*.5f-.004f),new Vector3(width*.42f,length-.18f,.008f),accent);
        Box(p,label+"Clearance",new Vector3(0,length*.5f,0),new Vector3(width+.02f,length+.02f,depth+.025f),group,true);
        // Extra trimmed shaft volumes test adjacent upper/forearm bodies without rejecting their shared elbow bearing.
        Box(p,label+"Shaft",new Vector3(0,length*.5f,0),new Vector3(width+.02f,length-.20f,depth+.025f),group,true,true);
    }
    void Box(Transform parent,string label,Vector3 centre,Vector3 size,int group,bool moving,bool shaft=false)
    {
        Transform t=Node(label,parent,centre); var b=t.gameObject.AddComponent<BoxCollider>(); b.size=size; b.isTrigger=true;
        // Proxies are query volumes, not physical arm joints; no Rigidbody is required.
        collisionParts.Add(new CollisionPart{box=b,group=group,shaft=shaft});
    }
    static Transform Node(string label,Transform parent,Vector3 position)
    {
        var t=new GameObject(label).transform; t.SetParent(parent,false); t.localPosition=position; t.gameObject.layer=parent.gameObject.layer; return t;
    }
    static Transform Shape(string label,PrimitiveType type,Transform parent,Vector3 pos,Vector3 scale,Material material)
    {
        var g=GameObject.CreatePrimitive(type); g.name=label; g.transform.SetParent(parent,false);
        g.layer=parent.gameObject.layer; g.transform.localPosition=pos; g.transform.localScale=scale;
        g.GetComponent<Renderer>().sharedMaterial=material;
        var c=g.GetComponent<Collider>(); c.enabled=false;
        if(Application.isPlaying) Destroy(c); else DestroyImmediate(c);
        return g.transform;
    }
    static void Cylinder(string label,Transform parent,Vector3 pos,float diameter,float length,Vector3 axis,Material m)
    {
        var t=Shape(label,PrimitiveType.Cylinder,parent,pos,new Vector3(diameter,length*.5f,diameter),m);
        t.localRotation=Quaternion.FromToRotation(Vector3.up,axis);
    }
    void EnsureMaterials()
    {
        if(!shell) shell=Mat("Robot_Shell",new Color(.78f,.83f,.85f),.25f);
        if(!dark) dark=Mat("Robot_Rubber",new Color(.035f,.05f,.065f),.1f);
        if(!metal) metal=Mat("Robot_Metal",new Color(.28f,.34f,.39f),.65f);
        if(!accent) accent=Mat("Robot_Teal",new Color(.02f,.52f,.57f),.3f);
        if(!eyes) eyes=Mat("Robot_Eyes",new Color(.12f,.85f,1f),.3f);
    }
    static Material Mat(string label,Color color,float smoothness)
    {
        bool srp=UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline!=null;
        Shader s=srp?Shader.Find("Universal Render Pipeline/Lit"):Shader.Find("Standard");
        if(!s) s=Shader.Find("HDRP/Lit"); if(!s) s=Shader.Find("Standard");
        var m=new Material(s){name=label};
        if(m.HasProperty("_BaseColor")) m.SetColor("_BaseColor",color);
        if(m.HasProperty("_Color")) m.SetColor("_Color",color);
        if(m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness",smoothness);
        if(m.HasProperty("_Glossiness")) m.SetFloat("_Glossiness",smoothness);
        return m;
    }
    void OnDrawGizmosSelected()
    {
        if(!showCollisionVolumes || collisionParts==null) return;
        Matrix4x4 old=Gizmos.matrix;
        foreach(var p in collisionParts) if(p.box)
        {
            Gizmos.matrix=p.box.transform.localToWorldMatrix;
            Gizmos.color=p.group==HeadGroup?Color.cyan:new Color(1,.65f,.1f,.7f);
            Gizmos.DrawWireCube(p.box.center,p.box.size);
        }
        Gizmos.matrix=old;
    }
#if UNITY_EDITOR
    void PersistMaterials()
    {
        const string folder="Assets/GeneratedRobotMaterials";
        if(!AssetDatabase.IsValidFolder(folder)) AssetDatabase.CreateFolder("Assets","GeneratedRobotMaterials");
        foreach(var m in new[]{shell,dark,metal,accent,eyes})
            if(m && !AssetDatabase.Contains(m)) AssetDatabase.CreateAsset(m,AssetDatabase.GenerateUniqueAssetPath(folder+"/"+m.name+".mat"));
        AssetDatabase.SaveAssets();
    }
    [MenuItem("Tools/Robots/Generate Mobile Manipulator")]
    static void GenerateMobileManipulator() { CreateRobot(); }
    [MenuItem("GameObject/Robots/Four Wheel 6DOF Robot",false,10)]
    static void CreateRobot()
    {
        var root=new GameObject("MobileManipulator"); Undo.RegisterCreatedObjectUndo(root,"Create Robot");
        var robot=Undo.AddComponent<MobileManipulator>(root); robot.Build();
        if(Camera.main) robot.user=Camera.main.transform;
        EditorUtility.SetDirty(robot); Selection.activeGameObject=root;
        if(SceneView.lastActiveSceneView) SceneView.lastActiveSceneView.FrameSelected();
    }
#endif
}
#endif
