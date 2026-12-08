using UnityEngine;

public class VRSimpleLocomotion : MonoBehaviour
{
    [Header("Riferimento Vista")]
    public Transform centerEyeCamera;

    [Header("Movimento Continuo (Stick Sinistro)")]
    public float moveSpeed = 2.5f;

    [Header("Snap Turn (Stick Destro)")]
    public float snapAngle = 45f;
    public float stickThreshold = 0.6f;

    [Header("Fisica Gradini e Anti-Fessura")]
    [Tooltip("Layer del pavimento e degli ostacoli calpestabili (es. TeleportArea)")]
    public LayerMask groundLayer = ~0; // <- AGGIUNTA FONDAMENTALE

    [Tooltip("Altezza massima del cubo su cui puoi salire (in metri)")]
    public float maxStepHeight = 0.8f;
    [Tooltip("Raggio del volume dei piedi per coprire le fessure tra i cubi")]
    public float footRadius = 0.2f;
    [Tooltip("Velocità con cui sali sul cubo")]
    public float stepClimbSpeed = 10f;
    [Tooltip("Velocità di caduta quando scendi dal cubo")]
    public float gravityFallSpeed = 6f;
    [Tooltip("Distanza di blocco se il muro o il cubo è troppo alto")]
    public float bodyRadius = 0.3f;
    [Tooltip("Layers that block walking (walls, furniture). Exclude the player, hands and held tools.")]
    public LayerMask wallLayer = 1; // Default

    private bool canSnapTurn = true;

    void Start()
    {
        if (centerEyeCamera == null)
        {
            Camera cam = GetComponentInChildren<Camera>();
            if (cam != null) centerEyeCamera = cam.transform;
        }
    }

    void Update()
    {
        if (centerEyeCamera == null) return;

        HandleMovement();
        HandleSnapTurn();
        HandleVerticalStepAndGravity();
    }

    void HandleMovement()
    {
        Vector2 stick = OVRInput.Get(OVRInput.Axis2D.PrimaryThumbstick);
        if (stick.sqrMagnitude < 0.01f) return;

        Vector3 forward = centerEyeCamera.forward;
        Vector3 right = centerEyeCamera.right;
        forward.y = 0f;
        right.y = 0f;
        forward.Normalize();
        right.Normalize();

        Vector3 moveDir = (forward * stick.y + right * stick.x);
        float moveMagnitude = moveDir.magnitude * moveSpeed * Time.deltaTime;
        Vector3 moveDirNormalized = moveDir.normalized;

        Vector3 chestOrigin = new Vector3(centerEyeCamera.position.x, transform.position.y + maxStepHeight + 0.1f, centerEyeCamera.position.z);

        // Applichiamo la LayerMask anche qui, così non ti blocchi se avvicini un oggetto al petto
        if (Physics.Raycast(chestOrigin, moveDirNormalized, bodyRadius + moveMagnitude, wallLayer, QueryTriggerInteraction.Ignore))
        {
            return;
        }

        transform.position += moveDir * moveSpeed * Time.deltaTime;
    }

    void HandleSnapTurn()
    {
        Vector2 stick = OVRInput.Get(OVRInput.Axis2D.SecondaryThumbstick);

        if (Mathf.Abs(stick.x) > stickThreshold)
        {
            if (canSnapTurn)
            {
                float turn = Mathf.Sign(stick.x) * snapAngle;
                transform.Rotate(0f, turn, 0f, Space.World);
                canSnapTurn = false;
            }
        }
        else
        {
            canSnapTurn = true;
        }
    }

    void HandleVerticalStepAndGravity()
    {
        Vector3 rayOrigin = new Vector3(
            centerEyeCamera.position.x,
            transform.position.y + maxStepHeight,
            centerEyeCamera.position.z
        );

        // Applichiamo la LayerMask allo SphereCast: ora ignorerà mani, UI e tool!
        RaycastHit[] hits = Physics.SphereCastAll(rayOrigin, footRadius, Vector3.down, maxStepHeight + 10f, groundLayer);

        float highestValidGroundY = 0f;
        bool foundGround = false;

        foreach (RaycastHit hit in hits)
        {
            if (hit.collider.isTrigger) continue;

            if (hit.rigidbody != null && hit.rigidbody.isKinematic) continue;

            if (!foundGround || hit.point.y > highestValidGroundY)
            {
                highestValidGroundY = hit.point.y;
                foundGround = true;
            }
        }

        if (!foundGround) return;

        float currentRigY = transform.position.y;

        if (Mathf.Abs(highestValidGroundY - currentRigY) > 0.005f)
        {
            if (highestValidGroundY > currentRigY)
            {
                float newY = Mathf.Lerp(currentRigY, highestValidGroundY, stepClimbSpeed * Time.deltaTime);
                transform.position = new Vector3(transform.position.x, newY, transform.position.z);
            }
            else
            {
                float newY = Mathf.Max(highestValidGroundY, currentRigY - gravityFallSpeed * Time.deltaTime);
                transform.position = new Vector3(transform.position.x, newY, transform.position.z);
            }
        }
    }
}