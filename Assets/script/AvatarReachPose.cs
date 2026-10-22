// LEGACY (ground robot / humanoid avatar): disabled - the voice tasks now drive the claw drone
// (DroneMove + ClawDrone). Add LEGACY_GROUND_ROBOT to Player Settings > Scripting Define Symbols to restore.
#if LEGACY_GROUND_ROBOT
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Animations.Rigging;

// The body rig evaluates before the existing arm rig. We never move bones in LateUpdate,
// which would move the shoulder after the hand IK has already solved its contact point.
[DisallowMultipleComponent]
[DefaultExecutionOrder(100)]
public class AvatarReachPose : MonoBehaviour
{
    public float maximumBendAngle = 85f;
    public float crouchLegFraction = 0.7f;
    public float poseSpeed = 4f;

    private Animator characterAnimator;
    private TwoBoneIKConstraint armIK;
    private RigBuilder rigBuilder;
    private Rig bodyRig;
    private RigLayer bodyLayer;
    private OverrideTransform hipsOffset;
    private Transform hips;
    private Quaternion neutralHipsLocalRotation;
    private Vector3 neutralShoulderPosition;
    private float armLength;
    private float torsoLength;
    private float maximumHipDrop;
    private float currentWeight;
    private float desiredWeight;
    private float currentAngle;
    private float currentHipDrop;
    private Vector3 reachGoal;
    private int lastReachFrame = -1;
    private readonly List<BendJoint> bendJoints = new List<BendJoint>();
    private readonly List<FootSupport> feet = new List<FootSupport>();

    private class BendJoint
    {
        public OverrideTransform constraint;
        public Quaternion boneRotationInModel;
        public float fraction;
    }

    private class FootSupport
    {
        public Transform foot;
        public Transform knee;
        public Transform target;
        public Transform hint;
        public float legLength;
        public float neutralFootHeight;
        public Quaternion neutralFootRotation;
    }

    public bool Initialize(Animator animator, TwoBoneIKConstraint rightArmIK)
    {
        if (bodyRig != null && characterAnimator == animator && armIK == rightArmIK)
            return rigBuilder != null && rigBuilder.isActiveAndEnabled;
        if (animator == null || rightArmIK == null || !animator.isHuman || animator.avatar == null || !animator.avatar.isValid)
        {
            Debug.LogWarning("AvatarReachPose needs a valid Humanoid Animator and the existing right-arm IK.");
            return false;
        }
        RigBuilder builder = animator.GetComponent<RigBuilder>();
        Rig armRig = rightArmIK.GetComponentInParent<Rig>();
        if (builder == null || !builder.isActiveAndEnabled || armRig == null)
        {
            Debug.LogWarning("AvatarReachPose needs the Animator's enabled RigBuilder and an existing arm Rig.");
            return false;
        }
        bool armRigRegistered = false;
        foreach (RigLayer layer in builder.layers)
            if (layer.rig == armRig && layer.active)
                armRigRegistered = true;
        if (!armRigRegistered || rightArmIK.data.root == null || rightArmIK.data.mid == null || rightArmIK.data.tip == null)
        {
            Debug.LogWarning("AvatarReachPose: the arm Rig must be active with its root, middle and tip bones assigned.");
            return false;
        }

        Transform hipBone = animator.GetBoneTransform(HumanBodyBones.Hips);
        Transform spineBone = animator.GetBoneTransform(HumanBodyBones.Spine);
        if (hipBone == null || spineBone == null || hipBone.parent == null)
        {
            Debug.LogWarning("AvatarReachPose: Humanoid hips/spine bones are unavailable.");
            return false;
        }

        RemoveOwnedRig();
        characterAnimator = animator;
        armIK = rightArmIK;
        rigBuilder = builder;
        hips = hipBone;
        neutralHipsLocalRotation = hips.localRotation;
        neutralShoulderPosition = animator.transform.InverseTransformPoint(rightArmIK.data.root.position);
        armLength = Vector3.Distance(rightArmIK.data.root.position, rightArmIK.data.mid.position) +
            Vector3.Distance(rightArmIK.data.mid.position, rightArmIK.data.tip.position);
        torsoLength = Vector3.Distance(hips.position, rightArmIK.data.root.position);
        if (armLength <= 0.01f)
        {
            Debug.LogWarning("AvatarReachPose: the arm bones have no usable measured length.");
            return false;
        }

        try
        {
            GameObject rigObject = new GameObject("Procedural Reach Body");
            rigObject.transform.SetParent(animator.transform, false);
            bodyRig = rigObject.AddComponent<Rig>();
            bodyRig.weight = 0f;
            hipsOffset = CreateBendJoint("Hips Hinge", hips, 0.7f);
            hipsOffset.data.positionWeight = 1f;

            Transform chest = animator.GetBoneTransform(HumanBodyBones.Chest);
            Transform upperChest = animator.GetBoneTransform(HumanBodyBones.UpperChest);
            CreateBendJoint("Spine Bend", spineBone, chest != null ? 0.18f : 0.3f);
            if (chest != null)
                CreateBendJoint("Chest Bend", chest, upperChest != null ? 0.1f : 0.12f);
            if (chest != null && upperChest != null)
                CreateBendJoint("Upper Chest Bend", upperChest, 0.02f);

            // Feet are solved after the pelvis moves, but still before the arm rig.
            bool leftLeg = AddFootSupport(true);
            bool rightLeg = AddFootSupport(false);
            maximumHipDrop = leftLeg && rightLeg
                ? Mathf.Min(feet[0].legLength, feet[1].legLength) * Mathf.Clamp(crouchLegFraction, 0f, 0.72f)
                : 0f;
            CaptureFootTargets();

            bodyLayer = new RigLayer(bodyRig, true);
            builder.layers.Insert(0, bodyLayer);
            if (!builder.Build())
                throw new System.InvalidOperationException("Could not build the procedural body rig.");
            currentWeight = desiredWeight = currentAngle = currentHipDrop = 0f;
            lastReachFrame = -1;
            return true;
        }
        catch (System.Exception exception)
        {
            Debug.LogWarning("AvatarReachPose initialization: " + exception.Message);
            RemoveOwnedRig();
            return false;
        }
    }

    public void ReachToward(Vector3 worldGoal, float weight)
    {
        if (bodyRig == null || !IsFinite(worldGoal) || float.IsNaN(weight) || float.IsInfinity(weight))
            return;
        if (currentWeight <= 0.001f && weight > 0f)
            CaptureFootTargets();
        reachGoal = worldGoal;
        desiredWeight = Mathf.Clamp01(weight);
        lastReachFrame = Time.frameCount;
    }

    public void ResetPose()
    {
        desiredWeight = 0f;
        lastReachFrame = -1;
    }

    private void Update()
    {
        if (bodyRig == null || characterAnimator == null || rigBuilder == null || !rigBuilder.isActiveAndEnabled)
            return;
        // Missing reach updates must not leave the character stuck in a bent pose.
        if (lastReachFrame < Time.frameCount - 1)
            desiredWeight = 0f;

        float speed = Mathf.Max(0.1f, poseSpeed);
        currentWeight = Mathf.MoveTowards(currentWeight, desiredWeight, speed * Time.deltaTime);
        Vector3 up = characterAnimator.transform.up;
        Vector3 neutralShoulder = characterAnimator.transform.TransformPoint(neutralShoulderPosition);
        float heightDifference = Vector3.Dot(neutralShoulder - reachGoal, up);
        float lowObject = desiredWeight > 0f
            ? Mathf.Clamp01((heightDifference - armLength * 0.45f) / Mathf.Max(0.01f, armLength * 1.5f))
            : 0f;
        float horizontalGap = Vector3.ProjectOnPlane(reachGoal - neutralShoulder, up).magnitude;
        float forwardShift = Mathf.Max(0f, horizontalGap - armLength * 0.85f);
        // The hinge is distributed across several joints; leave a small reach margin.
        float forwardLean = Mathf.Asin(Mathf.Clamp(forwardShift / Mathf.Max(0.01f, torsoLength), 0f, 0.98f)) *
            Mathf.Rad2Deg * 1.2f;
        float angleLimit = Mathf.Clamp(maximumBendAngle, 0f, 90f);
        float angle = Mathf.Min(angleLimit, Mathf.Max(lowObject * angleLimit, forwardLean));
        if (desiredWeight <= 0f)
            angle = 0f;
        currentAngle = Mathf.MoveTowards(currentAngle, angle, 90f * speed * Time.deltaTime);
        currentHipDrop = Mathf.MoveTowards(currentHipDrop, lowObject * maximumHipDrop,
            Mathf.Max(0.05f, maximumHipDrop) * speed * Time.deltaTime);

        Vector3 direction = Vector3.ProjectOnPlane(reachGoal - neutralShoulder, up);
        if (direction.sqrMagnitude < 0.0001f)
            direction = characterAnimator.transform.forward;
        direction.Normalize();
        Vector3 axisInModel = characterAnimator.transform.InverseTransformDirection(Vector3.Cross(up, direction).normalized);
        foreach (BendJoint joint in bendJoints)
        {
            Vector3 axisInBone = Quaternion.Inverse(joint.boneRotationInModel) * axisInModel;
            joint.constraint.data.rotation = Quaternion.AngleAxis(currentAngle * joint.fraction, axisInBone).eulerAngles;
        }

        // A small backward pelvis shift accompanies the knee bend. Feet keep their
        // captured support positions, and the NavMeshAgent root is never moved.
        Vector3 hipDelta = -up * currentHipDrop - direction * (currentHipDrop * 0.18f);
        hipsOffset.data.position = Quaternion.Inverse(neutralHipsLocalRotation) * hips.parent.InverseTransformVector(hipDelta);
        bodyRig.weight = currentWeight;
        // Our Update runs after AvatarMove.Update, before Animator evaluation.
        rigBuilder.SyncLayers();
    }

    private OverrideTransform CreateBendJoint(string name, Transform bone, float fraction)
    {
        GameObject jointObject = new GameObject(name);
        jointObject.transform.SetParent(bodyRig.transform, false);
        OverrideTransform constraint = jointObject.AddComponent<OverrideTransform>();
        constraint.data.constrainedObject = bone;
        constraint.data.sourceObject = null;
        constraint.data.space = OverrideTransformData.Space.Pivot;
        constraint.data.position = Vector3.zero;
        constraint.data.rotation = Vector3.zero;
        constraint.data.positionWeight = 0f;
        constraint.data.rotationWeight = 1f;
        constraint.weight = 1f;
        bendJoints.Add(new BendJoint
        {
            constraint = constraint,
            boneRotationInModel = Quaternion.Inverse(characterAnimator.transform.rotation) * bone.rotation,
            fraction = fraction
        });
        return constraint;
    }

    private bool AddFootSupport(bool left)
    {
        Transform thigh = characterAnimator.GetBoneTransform(left ? HumanBodyBones.LeftUpperLeg : HumanBodyBones.RightUpperLeg);
        Transform knee = characterAnimator.GetBoneTransform(left ? HumanBodyBones.LeftLowerLeg : HumanBodyBones.RightLowerLeg);
        Transform foot = characterAnimator.GetBoneTransform(left ? HumanBodyBones.LeftFoot : HumanBodyBones.RightFoot);
        if (thigh == null || knee == null || foot == null || !knee.IsChildOf(thigh) || !foot.IsChildOf(knee))
            return false;

        string side = left ? "Left" : "Right";
        GameObject constraintObject = new GameObject(side + " Foot Support");
        constraintObject.transform.SetParent(bodyRig.transform, false);
        Transform target = new GameObject(side + " Planted Foot Target").transform;
        target.SetParent(bodyRig.transform, false);
        Transform hint = new GameObject(side + " Knee Hint").transform;
        hint.SetParent(bodyRig.transform, false);
        float legLength = Vector3.Distance(thigh.position, knee.position) + Vector3.Distance(knee.position, foot.position);
        TwoBoneIKConstraint constraint = constraintObject.AddComponent<TwoBoneIKConstraint>();
        constraint.data.root = thigh;
        constraint.data.mid = knee;
        constraint.data.tip = foot;
        constraint.data.target = target;
        constraint.data.hint = hint;
        constraint.data.targetPositionWeight = 1f;
        constraint.data.targetRotationWeight = 1f;
        constraint.data.hintWeight = 1f;
        constraint.data.maintainTargetPositionOffset = false;
        constraint.data.maintainTargetRotationOffset = false;
        constraint.weight = 1f;
        feet.Add(new FootSupport
        {
            foot = foot,
            knee = knee,
            target = target,
            hint = hint,
            legLength = legLength,
            neutralFootHeight = characterAnimator.transform.InverseTransformPoint(foot.position).y,
            neutralFootRotation = Quaternion.Inverse(characterAnimator.transform.rotation) * foot.rotation
        });
        return true;
    }

    private void CaptureFootTargets()
    {
        if (characterAnimator == null)
            return;
        foreach (FootSupport support in feet)
        {
            // A reach may begin during the Walk -> Idle transition. Preserve the
            // current stance XZ, but plant a lifted walking foot at its neutral height.
            Vector3 stance = characterAnimator.transform.InverseTransformPoint(support.foot.position);
            stance.y = support.neutralFootHeight;
            support.target.SetPositionAndRotation(characterAnimator.transform.TransformPoint(stance),
                characterAnimator.transform.rotation * support.neutralFootRotation);
            support.hint.position = support.knee.position + characterAnimator.transform.forward * support.legLength * 0.5f;
        }
    }

    private void RemoveOwnedRig()
    {
        bool removedLayer = rigBuilder != null && bodyLayer != null && rigBuilder.layers.Remove(bodyLayer);
        if (removedLayer && rigBuilder.isActiveAndEnabled && characterAnimator != null && characterAnimator.isActiveAndEnabled)
        {
            try
            {
                rigBuilder.Build();
            }
            catch (System.Exception exception)
            {
                Debug.LogWarning("AvatarReachPose rig cleanup: " + exception.Message);
            }
        }
        if (bodyRig != null)
        {
            bodyRig.gameObject.SetActive(false);
            Destroy(bodyRig.gameObject);
        }
        bodyRig = null;
        bodyLayer = null;
        hipsOffset = null;
        bendJoints.Clear();
        feet.Clear();
    }

    private bool IsFinite(Vector3 point)
    {
        return !float.IsNaN(point.x) && !float.IsInfinity(point.x) &&
            !float.IsNaN(point.y) && !float.IsInfinity(point.y) &&
            !float.IsNaN(point.z) && !float.IsInfinity(point.z);
    }

    private void OnDisable()
    {
        ResetPose();
        currentWeight = currentAngle = currentHipDrop = 0f;
        if (bodyRig != null)
            bodyRig.weight = 0f;
    }

    private void OnDestroy()
    {
        RemoveOwnedRig();
    }
}
#endif
