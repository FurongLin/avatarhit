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

    public float grabDistance = 0.3f;
    public float interactDistance = 1.5f;
    public float ikSpeed = 3.0f;
    public float playerForwardDistance = 3.0f;
    public float lookAtItemDistance = 5.0f;

    private bool isGrabbed = false;

    public void StartTask(Transform newTarget, Transform newDestination)
    {
        target = newTarget;
        destination = newDestination;
        isGrabbed = false;

        Debug.Log(
            "New task: " +
            target.name +
            " -> " +
            destination.name
        );
    }

    void Start()
    {
        agent.autoBraking = true;
        rightArmIK.weight = 0f;
    }

    void Update()
    {
        UpdateAnimation();
        if (target == null)
            return;

        if (isGrabbed)
        {
            MoveToDestination();
        }
        else
        {
            float distance = GetFlatDistance(
                transform.position,
                target.position
            );

            if (distance > interactDistance)
            {
                MoveToTarget();
            }
            else
            {
                ReachAndGrab();
            }
        }


    }

    void MoveToTarget()
    {
        agent.isStopped = false;
        agent.SetDestination(target.position);

        rightArmIK.weight = Mathf.Lerp(
            rightArmIK.weight,
            0f,
            Time.deltaTime * ikSpeed
        );
    }

    void ReachAndGrab()
    {
        agent.isStopped = true;

        rightHandTarget.position = Vector3.Lerp(
            rightHandTarget.position,
            target.position,
            Time.deltaTime * ikSpeed
        );

        rightArmIK.weight = Mathf.Lerp(
            rightArmIK.weight,
            1f,
            Time.deltaTime * ikSpeed
        );

        float handDistance = Vector3.Distance(
            rightHand.position,
            target.position
        );

        if (handDistance < grabDistance)
        {
            GrabItem();
        }
    }

    void GrabItem()
    {
        isGrabbed = true;

        target.SetParent(rightHand, true);

        Debug.Log("Item grabbed");
    }

    void MoveToDestination()
    {
        float distance = GetFlatDistance(
            transform.position,
            destination.position
        );

        if (distance > interactDistance)
        {
            agent.isStopped = false;
            agent.SetDestination(destination.position);
        }
        else
        {
            PlaceItem();
        }
    }

    void UpdateAnimation()
    {
        animator.SetFloat(
            "Speed",
            agent.velocity.magnitude
        );
    }

    float GetFlatDistance(Vector3 a, Vector3 b)
    {
        a.y = 0;
        b.y = 0;

        return Vector3.Distance(a, b);
    }
    void PlaceItem()
    {
        agent.isStopped = true;

        target.SetParent(null);

        target.position = destination.position;

        Debug.Log("Item placed at: " + destination.name);

        isGrabbed = false;
        target = null;
        destination = null;

        rightArmIK.weight = 0f;
    }
}