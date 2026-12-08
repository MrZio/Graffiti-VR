using UnityEngine;

[RequireComponent(typeof(LineRenderer))]
public class VRLinearTeleporter : MonoBehaviour
{
    [Header("Rig References")]
    [Tooltip("The root object of the player (e.g., [BuildingBlock] Camera Rig)")]
    public Transform cameraRigRoot;
    [Tooltip("The camera tracking the user's head (CenterEyeAnchor)")]
    public Transform centerEyeCamera;

    [Header("Input")]
    [Tooltip("Which controller aims the teleport?")]
    public OVRInput.Controller controller = OVRInput.Controller.RTouch;
    [Tooltip("How far forward the stick must be pushed to start aiming")]
    public float thumbstickAimThreshold = 0.5f;
    [Tooltip("How close to center the stick must return to execute teleport")]
    public float thumbstickExecuteThreshold = 0.1f;

    [Header("Teleport Physics")]
    public float maxTeleportDistance = 15.0f;
    [Tooltip("Maximum surface angle in degrees to be considered valid ground")]
    public float maxSlopeAngle = 30.0f;

    [Header("Laser Visuals")]
    public float laserThickness = 0.01f;
    public Color validTargetColor = new Color(0f, 1f, 0f, 0.8f);
    public Color invalidTargetColor = new Color(1f, 0f, 0f, 0.8f);

    private LineRenderer teleportLaser;
    private bool isAiming = false;
    private bool hasValidTarget = false;
    private Vector3 targetedPosition;

    void Start()
    {
        teleportLaser = GetComponent<LineRenderer>();
        teleportLaser.enabled = false;
        teleportLaser.positionCount = 2;
        teleportLaser.startWidth = laserThickness;
        teleportLaser.endWidth = laserThickness;

        // Setup a simple material for the laser
        if (teleportLaser.material == null || teleportLaser.material.name.Contains("Default"))
        {
            Shader unlit = Shader.Find("Sprites/Default");
            if (unlit != null) teleportLaser.material = new Material(unlit);
        }
    }

    void Update()
    {
        if (cameraRigRoot == null || centerEyeCamera == null) return;

        // While this hand holds a cube, its thumbstick adjusts the hold distance instead.
        if (VRGrabbableScalableCube.IsHeldBy(controller))
        {
            isAiming = false;
            hasValidTarget = false;
            teleportLaser.enabled = false;
            return;
        }

        // 1. Read the 2D axis of the thumbstick
        Vector2 stickInput = OVRInput.Get(OVRInput.Axis2D.PrimaryThumbstick, controller);

        // 2. State Machine: Enter Aiming State
        if (stickInput.y > thumbstickAimThreshold)
        {
            isAiming = true;
            UpdateAimingLaser();
        }
        // 3. State Machine: Execute Teleport on Release
        else if (isAiming && stickInput.magnitude < thumbstickExecuteThreshold)
        {
            isAiming = false;
            teleportLaser.enabled = false;

            if (hasValidTarget)
            {
                ExecuteTeleport();
            }
        }
        // 4. Cancel Aiming (e.g., pulling stick backwards)
        else if (isAiming && stickInput.y < 0f)
        {
            isAiming = false;
            teleportLaser.enabled = false;
            hasValidTarget = false;
        }
    }

    void UpdateAimingLaser()
    {
        teleportLaser.enabled = true;
        teleportLaser.SetPosition(0, transform.position);

        Ray aimRay = new Ray(transform.position, transform.forward);

        if (Physics.Raycast(aimRay, out RaycastHit hit, maxTeleportDistance))
        {
            teleportLaser.SetPosition(1, hit.point);

            // Validation: Calculate the angle between surface normal and absolute Up vector
            float surfaceAngle = Vector3.Angle(Vector3.up, hit.normal);

            // Protection: Do not teleport onto a cube you are currently holding
            bool isHeldCube = hit.rigidbody != null && hit.rigidbody.isKinematic;

            if (surfaceAngle <= maxSlopeAngle && !isHeldCube)
            {
                hasValidTarget = true;
                targetedPosition = hit.point;
                teleportLaser.startColor = validTargetColor;
                teleportLaser.endColor = validTargetColor;
            }
            else
            {
                hasValidTarget = false;
                teleportLaser.startColor = invalidTargetColor;
                teleportLaser.endColor = invalidTargetColor;
            }
        }
        else
        {
            // Ray hit nothing in range
            hasValidTarget = false;
            teleportLaser.SetPosition(1, transform.position + (transform.forward * maxTeleportDistance));
            teleportLaser.startColor = invalidTargetColor;
            teleportLaser.endColor = invalidTargetColor;
        }
    }

    void ExecuteTeleport()
    {
        // MATHEMATICAL OFFSET CALCULATION:
        // We must subtract the planar distance between the tracking head and the rig root.

        Vector3 headWorldPos = centerEyeCamera.position;
        Vector3 rigWorldPos = cameraRigRoot.position;

        // Compute horizontal offset (XZ plane only)
        Vector3 horizontalOffset = new Vector3(
            headWorldPos.x - rigWorldPos.x,
            0f,
            headWorldPos.z - rigWorldPos.z
        );

        // Final position ensures the user's HEAD ends up exactly above the targeted point
        Vector3 finalRigPosition = targetedPosition - horizontalOffset;

        // Apply translation
        cameraRigRoot.position = finalRigPosition;

        hasValidTarget = false;
    }
}