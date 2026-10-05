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
    public float grabDistance = 0.3f;
    public float ikSpeed = 2f;
    public float playerForwardDistance = 3f;

    private bool isGrabbed = false;


    void Start()
    {
        if (agent == null)
        {
            agent =
                GetComponent<NavMeshAgent>();
        }

        agent.autoBraking = true;
    }


    void Update()
    {
        UpdateAnimation();

        if (target == null)
            return;


        if (!isGrabbed)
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
        target = newTarget;
        destination = newDestination;

        isGrabbed = false;

        rightArmIK.weight = 0f;

        agent.isStopped = false;

        agent.SetDestination(
            target.position
        );

        Debug.Log(
            "Task started: " +
            target.name
        );
    }


    void MoveToTarget()
    {
        float distance =
            GetFlatDistance(
                transform.position,
                target.position
            );


        if (distance >
            interactDistance)
        {
            agent.isStopped = false;

            agent.SetDestination(
                target.position
            );

            rightArmIK.weight =
                Mathf.Lerp(
                    rightArmIK.weight,
                    0f,
                    Time.deltaTime * ikSpeed
                );
        }
        else
        {
            agent.isStopped = true;

            ReachAndGrab();
        }
    }


    void ReachAndGrab()
    {
        rightArmIK.weight =
            Mathf.Lerp(
                rightArmIK.weight,
                1f,
                Time.deltaTime * ikSpeed
            );


        rightHandTarget.position =
            Vector3.Lerp(
                rightHandTarget.position,
                target.position,
                Time.deltaTime * ikSpeed
            );


        float handDistance =
            Vector3.Distance(
                rightHand.position,
                target.position
            );


        if (handDistance <
            grabDistance)
        {
            GrabItem();
        }
    }


    void GrabItem()
    {
        isGrabbed = true;

        target.SetParent(
            rightHand,
            true
        );

        Debug.Log(
            "Grabbed: " +
            target.name
        );


        if (destination != null)
        {
            agent.isStopped = false;

            agent.SetDestination(
                destination.position
            );
        }
        else
        {
            ReturnToPlayer();
        }
    }


    void MoveToDestination()
    {
        if (destination == null)
        {
            ReturnToPlayer();
            return;
        }


        float distance =
            GetFlatDistance(
                transform.position,
                destination.position
            );


        if (distance >
            interactDistance)
        {
            agent.isStopped = false;

            agent.SetDestination(
                destination.position
            );
        }
        else
        {
            PlaceItem();
        }
    }


    void ReturnToPlayer()
    {
        if (player == null)
            return;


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
            agent.isStopped = false;

            agent.SetDestination(
                destinationPosition
            );
        }
        else
        {
            agent.isStopped = true;
        }
    }


    void PlaceItem()
    {
        agent.isStopped = true;

        agent.ResetPath();

        agent.velocity =
            Vector3.zero;


        target.SetParent(null);

        target.position =
            destination.position;


        Debug.Log(
            "Item placed at: " +
            destination.name
        );


        isGrabbed = false;

        target = null;

        destination = null;


        rightArmIK.weight = 0f;

        animator.SetFloat(
            "Speed",
            0f
        );
    }


    void UpdateAnimation()
    {
        if (animator == null ||
            agent == null)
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
}