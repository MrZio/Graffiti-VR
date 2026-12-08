using UnityEngine;

[RequireComponent(typeof(Rigidbody), typeof(Collider), typeof(LineRenderer))]
public class VRGrabbableScalableCube : MonoBehaviour
{
    [Header("Controller Anchors")]
    public Transform leftHand;
    public Transform rightHand;

    [Header("Grab & Throw Parameters")]
    public float grabDistanceThreshold = 0.08f;
    public float gripInputThreshold = 0.5f;
    public float throwBoost = 1.3f;

    [Header("Distance Grab (Telekinesis)")]
    public float maxDistanceGrabRange = 4.0f;
    public float sphereCastRadius = 0.18f;
    public float magneticPullSpeed = 12.0f;
    [Tooltip("Minimum distance from the hand a distance-grabbed cube settles at. Larger cubes settle farther (see Hand Clearance).")]
    public float magneticRestingDistance = 0.4f;

    [Header("Hold Distance")]
    [Tooltip("Gap kept between the hand and the cube's outer extent, so larger cubes are held farther away.")]
    public float handClearance = 0.15f;
    [Tooltip("While held in one hand, adjust the distance: right hand = right thumbstick up/down, " +
        "left hand = Y (farther) / X (closer). The left thumbstick always stays free for walking.")]
    public bool thumbstickDistance = true;
    [Tooltip("How fast the thumbstick changes the hold distance (relative to the current distance, per second).")]
    public float distanceAdjustSpeed = 1.5f;
    [Tooltip("Farthest the thumbstick can push a held cube, in metres.")]
    public float maxHoldDistance = 4.0f;
    [Range(0f, 0.9f)] public float thumbstickDeadZone = 0.2f;

    [Header("Scaling Limits")]
    public float minScale = 0.2f;
    public float maxScale = 2.5f;

    [Header("Bezier Laser Visuals")]
    public int bezierResolution = 20;
    public float laserThickness = 0.005f;
    public Color laserActiveColor = new Color(0.2f, 0.8f, 0.2f, 1f);
    public Color laserIdleColor = new Color(1f, 1f, 1f, 0.5f);
    public float arcCurveOffset = 0.5f; // Pulls the control point to create the arc

    private Rigidbody rb;
    private Collider col;
    private LineRenderer laserRenderer;

    private bool isGrabbedLeft = false;
    private bool isGrabbedRight = false;
    private int previousHandCount = 0;

    // 1-Hand Kinematics
    private Transform activeSingleHand;
    private Vector3 localPosOffset;
    private Quaternion localRotOffset;
    private bool isAttractingToHand = false;

    // 2-Hand Scaling
    private float initialHandsDistance;
    private Vector3 initialCubeScale;
    private Vector3 midPointOffset;

    // Discrete Derivatives
    private Vector3 previousPosition;
    private Quaternion previousRotation;
    private Vector3 smoothedVelocity;
    private Vector3 smoothedAngularVelocity;

    // GLOBAL MUTEX: Ensures only one cube is held per hand across the entire scene
    private static GameObject leftHandOwner = null;
    private static GameObject rightHandOwner = null;

    /// <summary>
    /// True while that hand holds a cube. The right thumbstick then adjusts the hold distance,
    /// so the right-hand teleport ignores it.
    /// </summary>
    public static bool IsHeldBy(OVRInput.Controller controller) =>
        controller == OVRInput.Controller.LTouch ? leftHandOwner != null :
        controller == OVRInput.Controller.RTouch && rightHandOwner != null;

    void Start()
    {
        rb = GetComponent<Rigidbody>();
        col = GetComponent<Collider>();
        laserRenderer = GetComponent<LineRenderer>();

        SetupLaserRenderer();

        previousPosition = transform.position;
        previousRotation = transform.rotation;
    }

    void SetupLaserRenderer()
    {
        laserRenderer.enabled = false;
        laserRenderer.positionCount = bezierResolution;
        laserRenderer.startWidth = laserThickness;
        laserRenderer.endWidth = laserThickness;
        laserRenderer.useWorldSpace = true;

        // Apply an alpha gradient (transparent at the hand, opaque at the tip)
        Gradient gradient = new Gradient();
        gradient.SetKeys(
            new GradientColorKey[] { new GradientColorKey(Color.white, 0.0f), new GradientColorKey(Color.white, 1.0f) },
            new GradientAlphaKey[] { new GradientAlphaKey(0.0f, 0.0f), new GradientAlphaKey(1.0f, 0.8f), new GradientAlphaKey(1.0f, 1.0f) }
        );
        laserRenderer.colorGradient = gradient;
    }

    void Update()
    {
        if (leftHand == null || rightHand == null) return;

        // 1. Evaluate Grab State and targeting for each hand
        UpdateHandGrabState(leftHand, OVRInput.Controller.LTouch, ref isGrabbedLeft, ref leftHandOwner, out bool leftWasDistance, out bool leftIsTargeted);
        UpdateHandGrabState(rightHand, OVRInput.Controller.RTouch, ref isGrabbedRight, ref rightHandOwner, out bool rightWasDistance, out bool rightIsTargeted);

        // 2. Render the Bezier Curve if targeted
        UpdateBezierLaserVisuals(leftIsTargeted, rightIsTargeted);

        int currentHandCount = (isGrabbedLeft ? 1 : 0) + (isGrabbedRight ? 1 : 0);

        // 3. State Transitions
        if (currentHandCount != previousHandCount)
        {
            bool triggeredByDistance = (currentHandCount == 1) && (leftWasDistance || rightWasDistance);
            OnStateTransition(previousHandCount, currentHandCount, triggeredByDistance);
            previousHandCount = currentHandCount;
        }

        // 4. Kinematic Execution
        if (currentHandCount == 1)
        {
            ExecuteOneHandKinematics();
            CalculateDiscreteDerivatives();
        }
        else if (currentHandCount == 2)
        {
            ExecuteTwoHandScaling();
            CalculateDiscreteDerivatives();
        }
    }

    void UpdateHandGrabState(Transform hand, OVRInput.Controller controller, ref bool isGrabbed, ref GameObject ownerRef, out bool grabbedFromDistance, out bool isTargeted)
    {
        grabbedFromDistance = false;
        isTargeted = false;
        float gripValue = OVRInput.Get(OVRInput.Axis1D.PrimaryHandTrigger, controller);

        if (!isGrabbed)
        {
            // Mutex Check: If the hand is already holding another cube, ignore this one
            if (ownerRef != null && ownerRef != gameObject) return;

            // TEST A: Proximity Grab (OBB Closest Point)
            Vector3 closestPoint = col.ClosestPoint(hand.position);
            float distToSurface = Vector3.Distance(hand.position, closestPoint);
            bool isCloseEnough = distToSurface <= grabDistanceThreshold;

            // TEST B: Distance Grab (SphereCast)
            Ray aimRay = new Ray(hand.position, hand.forward);
            RaycastHit[] hits = Physics.SphereCastAll(aimRay, sphereCastRadius, maxDistanceGrabRange);
            bool isRaycastHit = false;

            foreach (RaycastHit hit in hits)
            {
                if (hit.collider == col)
                {
                    isRaycastHit = true;
                    isTargeted = true;
                    break;
                }
            }

            if (gripValue > gripInputThreshold)
            {
                if (isCloseEnough)
                {
                    isGrabbed = true;
                    grabbedFromDistance = false;
                    ownerRef = gameObject; // Lock Mutex
                }
                else if (isRaycastHit)
                {
                    isGrabbed = true;
                    grabbedFromDistance = true;
                    ownerRef = gameObject; // Lock Mutex
                }
            }
        }
        else
        {
            // Release Object
            if (gripValue <= gripInputThreshold)
            {
                isGrabbed = false;
                if (ownerRef == gameObject) ownerRef = null; // Release Mutex
            }
        }
    }

    void UpdateBezierLaserVisuals(bool leftTargeted, bool rightTargeted)
    {
        bool isHeld = isGrabbedLeft || isGrabbedRight;

        if (!isHeld && (leftTargeted || rightTargeted))
        {
            Transform activeHand = leftTargeted ? leftHand : rightHand;
            laserRenderer.enabled = true;

            // Define the 3 control points for the Quadratic Bezier Curve
            Vector3 p0 = activeHand.position;
            Vector3 p2 = col.ClosestPoint(activeHand.position);

            float distance = Vector3.Distance(p0, p2);

            // p1 is projected forward, creating a natural sag/arc towards p2
            Vector3 p1 = p0 + (activeHand.forward * (distance * arcCurveOffset));

            // Calculate vertices along the curve
            for (int i = 0; i < bezierResolution; i++)
            {
                float t = i / (float)(bezierResolution - 1);
                Vector3 curvePoint = CalculateQuadraticBezierPoint(t, p0, p1, p2);
                laserRenderer.SetPosition(i, curvePoint);
            }

            // Set the solid color (alpha is handled by the gradient)
            laserRenderer.startColor = laserActiveColor;
            laserRenderer.endColor = laserActiveColor;
        }
        else
        {
            laserRenderer.enabled = false;
        }
    }

    Vector3 CalculateQuadraticBezierPoint(float t, Vector3 p0, Vector3 p1, Vector3 p2)
    {
        // B(t) = (1-t)^2 * P0 + 2(1-t)t * P1 + t^2 * P2
        float u = 1 - t;
        float tt = t * t;
        float uu = u * u;

        Vector3 p = uu * p0; // Term 1
        p += 2 * u * t * p1; // Term 2
        p += tt * p2;        // Term 3
        return p;
    }

    void OnStateTransition(int oldState, int newState, bool isDistanceGrab)
    {
        if (newState == 0)
        {
            // Drop state
            rb.isKinematic = false;

            // Unity 6+ uses linearVelocity. If using older Unity, change to rb.velocity
            rb.linearVelocity = smoothedVelocity * throwBoost;
            rb.angularVelocity = smoothedAngularVelocity;

            isAttractingToHand = false;
        }
        else if (newState == 1)
        {
            // 1-Hand Grab
            rb.isKinematic = true;
            activeSingleHand = isGrabbedLeft ? leftHand : rightHand;

            localPosOffset = activeSingleHand.InverseTransformPoint(transform.position);
            localRotOffset = Quaternion.Inverse(activeSingleHand.rotation) * transform.rotation;

            isAttractingToHand = (oldState == 0 && isDistanceGrab);

            if (oldState == 0)
            {
                previousPosition = transform.position;
                previousRotation = transform.rotation;
                smoothedVelocity = Vector3.zero;
                smoothedAngularVelocity = Vector3.zero;
            }
        }
        else if (newState == 2)
        {
            // 2-Hand Bimanual Scaling Initialization
            rb.isKinematic = true;
            isAttractingToHand = false;

            initialHandsDistance = Mathf.Max(Vector3.Distance(leftHand.position, rightHand.position), 0.001f);
            initialCubeScale = transform.localScale;

            Vector3 handsMidPoint = (leftHand.position + rightHand.position) * 0.5f;
            midPointOffset = transform.position - handsMidPoint;
        }
    }

    void ExecuteOneHandKinematics()
    {
        // Closest the cube's centre may come: its outer extent plus a gap, so big cubes stay out of the face.
        float minHoldDistance = HoldRadius() + handClearance;
        if (isAttractingToHand)
        {
            // Instead of Vector3.zero, we target a point forward along the local Z axis
            Vector3 targetLocalPos = new Vector3(0f, 0f, Mathf.Max(magneticRestingDistance, minHoldDistance));

            // Interpolate towards the new resting position
            localPosOffset = Vector3.Lerp(localPosOffset, targetLocalPos, magneticPullSpeed * Time.deltaTime);

            // Calculate the squared distance to avoid expensive square root operations
            if (Vector3.SqrMagnitude(localPosOffset - targetLocalPos) < 0.0001f)
            {
                localPosOffset = targetLocalPos; // Snap to exact target to prevent micro-jitters
                isAttractingToHand = false;      // Stop magnetic pull phase
            }
        }
        else if (thumbstickDistance)
        {
            AdjustHoldDistance(minHoldDistance);
        }

        // Apply local offset to the hand's world transform
        transform.position = activeSingleHand.TransformPoint(localPosOffset);
        transform.rotation = activeSingleHand.rotation * localRotOffset;
    }

    // Outer extent of the cube in world space (includes scaling and rotation).
    float HoldRadius() => col.bounds.extents.magnitude;

    // Slides the held cube along the hand-to-cube direction. Right hand: right thumbstick
    // up/down. Left hand: Y/X buttons, because the left thumbstick is always used for walking.
    void AdjustHoldDistance(float minHoldDistance)
    {
        float input;
        if (activeSingleHand == leftHand)
        {
            input = (OVRInput.Get(OVRInput.Button.Two, OVRInput.Controller.LTouch) ? 1f : 0f) -
                (OVRInput.Get(OVRInput.Button.One, OVRInput.Controller.LTouch) ? 1f : 0f);
            if (input == 0f) return;
        }
        else
        {
            Vector2 stick = OVRInput.Get(OVRInput.Axis2D.PrimaryThumbstick, OVRInput.Controller.RTouch);
            // Mostly-vertical input only, so a sideways snap turn does not move the cube.
            if (Mathf.Abs(stick.y) < thumbstickDeadZone || Mathf.Abs(stick.y) < Mathf.Abs(stick.x)) return;
            input = stick.y;
        }

        float distance = localPosOffset.magnitude;
        Vector3 direction = distance > 0.0001f ? localPosOffset / distance : Vector3.forward;
        // Proportional speed feels the same near and far; the 0.3 m floor keeps close cubes moving.
        float next = distance + input * distanceAdjustSpeed * Mathf.Max(distance, 0.3f) * Time.deltaTime;
        if (input < 0f)
            next = Mathf.Max(next, Mathf.Min(distance, minHoldDistance)); // never pull into the face
        else
            next = Mathf.Min(next, Mathf.Max(distance, maxHoldDistance));
        localPosOffset = direction * next;
    }

    void ExecuteTwoHandScaling()
    {
        float currentDistance = Vector3.Distance(leftHand.position, rightHand.position);
        float lambda = currentDistance / initialHandsDistance;

        float targetScaleScalar = Mathf.Clamp(initialCubeScale.x * lambda, minScale, maxScale);
        transform.localScale = new Vector3(targetScaleScalar, targetScaleScalar, targetScaleScalar);

        float effectiveLambda = targetScaleScalar / initialCubeScale.x;
        Vector3 handsMidPoint = (leftHand.position + rightHand.position) * 0.5f;
        transform.position = handsMidPoint + (midPointOffset * effectiveLambda);
    }

    void CalculateDiscreteDerivatives()
    {
        if (Time.deltaTime <= 0f) return;

        Vector3 instantVelocity = (transform.position - previousPosition) / Time.deltaTime;
        smoothedVelocity = Vector3.Lerp(smoothedVelocity, instantVelocity, 0.5f);

        Quaternion deltaRot = transform.rotation * Quaternion.Inverse(previousRotation);
        deltaRot.ToAngleAxis(out float angleInDegrees, out Vector3 rotAxis);
        if (angleInDegrees > 180f) angleInDegrees -= 360f;

        if (Mathf.Abs(angleInDegrees) > 0.01f && !float.IsNaN(rotAxis.x))
        {
            Vector3 instantAngularVel = (rotAxis * (angleInDegrees * Mathf.Deg2Rad)) / Time.deltaTime;
            smoothedAngularVelocity = Vector3.Lerp(smoothedAngularVelocity, instantAngularVel, 0.5f);
        }

        previousPosition = transform.position;
        previousRotation = transform.rotation;
    }
}