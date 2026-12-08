using UnityEngine;
using UnityEngine.UI;

[RequireComponent(typeof(LineRenderer))]
public class VRUIPointer : MonoBehaviour
{
    [Header("Pointer Settings")]
    public OVRInput.Controller controller = OVRInput.Controller.RTouch;
    public float defaultLength = 3.0f;
    public float laserThickness = 0.003f;
    public Color laserColor = new Color(1f, 1f, 1f, 0.6f);

    [Tooltip("Set this to 'UI' to avoid hitting walls with the laser.")]
    public LayerMask uiLayerMask = ~0;

    private LineRenderer visualLaser;
    private Material runtimeLaserMaterial;

    private void Start()
    {
        visualLaser = GetComponent<LineRenderer>();
        visualLaser.positionCount = 2;
        visualLaser.startWidth = laserThickness;
        visualLaser.endWidth = laserThickness;
        visualLaser.useWorldSpace = true;

        if (visualLaser.sharedMaterial == null)
        {
            Shader unlit = Shader.Find("LabVR/SprayRay");
            if (unlit != null && unlit.isSupported)
            {
                runtimeLaserMaterial = new Material(unlit);
                visualLaser.sharedMaterial = runtimeLaserMaterial;
            }
        }

        visualLaser.startColor = laserColor;
        visualLaser.endColor = laserColor;
    }

    private void OnDestroy()
    {
        if (runtimeLaserMaterial != null) Destroy(runtimeLaserMaterial);
    }

    private void Update()
    {
        Vector3 origin = transform.position;
        Vector3 direction = transform.forward;

        Ray ray = new Ray(origin, direction);

        // Shoot raycast targeting objects with Colliders on the specified layer mask.
        // The laser is shown only while it points at something on a Canvas.
        bool onCanvas = Physics.Raycast(ray, out RaycastHit hit, defaultLength, uiLayerMask) &&
            hit.collider.GetComponentInParent<Canvas>() != null;
        visualLaser.enabled = onCanvas;
        if (onCanvas)
        {
            visualLaser.SetPosition(0, origin);
            visualLaser.SetPosition(1, hit.point);

            // Trigger the UI Button if the user presses the index trigger
            if (OVRInput.GetDown(OVRInput.Button.PrimaryIndexTrigger, controller))
            {
                Button hitButton = hit.collider.GetComponent<Button>();
                if (hitButton != null)
                {
                    hitButton.onClick.Invoke();
                }
            }
        }
    }
}
