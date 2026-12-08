using UnityEngine;

[RequireComponent(typeof(Rigidbody), typeof(Collider))]
public class VRGrabbableTool : MonoBehaviour
{
    [Header("Controller Anchors")]
    public Transform leftHandAnchor;
    public Transform rightHandAnchor;

    [Header("Interaction Settings")]
    public float grabDistance = 0.08f;
    public float gripThreshold = 0.5f;

    private Rigidbody toolRigidbody;
    private VRPhysicalPainterTool painterTool;

    private bool isCurrentlyGrabbed = false;
    private Transform activeHandTransform;
    private Vector3 localPositionOffset;
    private Quaternion localRotationOffset;

    private void Start()
    {
        toolRigidbody = GetComponent<Rigidbody>();
        painterTool = GetComponent<VRPhysicalPainterTool>();
    }

    private void Update()
    {
        if (leftHandAnchor == null || rightHandAnchor == null) return;

        bool attemptGrabLeft = OVRInput.Get(OVRInput.Axis1D.PrimaryHandTrigger, OVRInput.Controller.LTouch) > gripThreshold;
        bool attemptGrabRight = OVRInput.Get(OVRInput.Axis1D.PrimaryHandTrigger, OVRInput.Controller.RTouch) > gripThreshold;

        if (!isCurrentlyGrabbed)
        {
            // Evaluate proximity grab for both hands
            if (attemptGrabRight && Vector3.Distance(transform.position, rightHandAnchor.position) <= grabDistance)
            {
                ExecuteGrab(rightHandAnchor, OVRInput.Controller.RTouch);
            }
            else if (attemptGrabLeft && Vector3.Distance(transform.position, leftHandAnchor.position) <= grabDistance)
            {
                ExecuteGrab(leftHandAnchor, OVRInput.Controller.LTouch);
            }
        }
        else
        {
            // Evaluate release conditions
            bool releaseRight = activeHandTransform == rightHandAnchor && !attemptGrabRight;
            bool releaseLeft = activeHandTransform == leftHandAnchor && !attemptGrabLeft;

            if (releaseRight || releaseLeft)
            {
                ExecuteRelease();
            }
            else
            {
                UpdateKinematics();
            }
        }
    }

    private void ExecuteGrab(Transform handTransform, OVRInput.Controller assignedController)
    {
        isCurrentlyGrabbed = true;
        activeHandTransform = handTransform;
        toolRigidbody.isKinematic = true;

        // Compute local offsets to maintain a natural grip
        localPositionOffset = activeHandTransform.InverseTransformPoint(transform.position);
        localRotationOffset = Quaternion.Inverse(activeHandTransform.rotation) * transform.rotation;

        if (painterTool != null)
        {
            painterTool.isHeld = true;
            // Notify the painter which trigger to listen to
            painterTool.activeController = assignedController;
        }
    }

    private void ExecuteRelease()
    {
        isCurrentlyGrabbed = false;
        activeHandTransform = null;
        toolRigidbody.isKinematic = false;

        if (painterTool != null)
        {
            painterTool.isHeld = false;
            painterTool.activeController = OVRInput.Controller.None;
        }
    }

    private void UpdateKinematics()
    {
        transform.position = activeHandTransform.TransformPoint(localPositionOffset);
        transform.rotation = activeHandTransform.rotation * localRotationOffset;
    }
}