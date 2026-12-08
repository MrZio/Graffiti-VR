using UnityEngine;

/// <summary>
/// Marker, eraser and airbrush on the same UV2 targets as UV2SprayPainter: auto-discovered
/// surfaces, no per-object list, and the original materials stay untouched. Marker and eraser
/// work on contact, stamping a world-space capsule from the previous contact point. The
/// airbrush paints a soft round spot from a distance and fills in between frames. All modes
/// stay continuous across UV seams and adjacent objects.
/// </summary>
[DisallowMultipleComponent]
public sealed class UV2StrokePainter : MonoBehaviour
{
    // Values are serialized; append new modes at the end.
    public enum ToolMode { Marker, Eraser, Airbrush }

    [Header("Tool")]
    public ToolMode mode = ToolMode.Marker;
    [Tooltip("Tip of the marker/eraser. The contact ray starts here.")]
    public Transform nozzle;
    public Vector3 localDirection = Vector3.forward;
    [Tooltip("Include surfaces AND blockers. Exclude the tool and player colliders.")]
    public LayerMask hitMask = ~0;
    [Tooltip("Which hit objects may receive strokes.")]
    public LayerMask paintMask = ~0;
    [Tooltip("Paint only while the tip is within this distance in front of a surface, in metres.")]
    [Min(0f)] public float contactDistance = 0.01f;
    [Tooltip("Also paint while the tip has sunk this far into a surface (hands have no physical stop).")]
    [Min(0.001f)] public float penetrationDepth = 0.05f;

    [Header("Stroke")]
    [Tooltip("Marker colour; alpha is per-frame opacity. Ignored by the eraser.")]
    public Color paintColor = Color.black;
    [Tooltip("Stroke radius in metres.")]
    [Min(0.001f)] public float strokeRadius = 0.015f;
    [Tooltip("Fraction of the radius used for the soft edge.")]
    [Range(0f, 1f)] public float edgeSoftness = 0.2f;
    [Tooltip("Metres either side of the touched surface that may receive the stroke.")]
    [Min(0.001f)] public float surfaceDepth = 0.02f;
    [Tooltip("A jump longer than this (metres per frame) starts a new line instead of joining.")]
    [Min(0.01f)] public float maxJoinDistance = 0.25f;

    [Header("Airbrush (Airbrush mode only)")]
    [Tooltip("Paint while a surface is within this distance of the nozzle, in metres.")]
    [Min(0.01f)] public float airMaxDistance = 0.4f;
    [Tooltip("Standard deviation of the spray cone in degrees. The visible spot is about 3x this; smaller is more concentrated.")]
    [Range(0.25f, 15f)] public float airSprayAngle = 2f;
    [Tooltip("Paint per second at the reference distance; trigger pressure scales it.")]
    [Min(0f)] public float airFlow = 6f;
    [Tooltip("Distance at which Air Flow applies unchanged; closer is denser, farther fainter (inverse square).")]
    [Min(0.01f)] public float airReferenceDistance = 0.2f;

    [Header("Model colour (Marker / Airbrush)")]
    [Tooltip("Show the ink colour on the tool model (replaces those material slots at runtime).")]
    public bool tintModel = true;
    [Tooltip("Marker model. Empty = the first mesh renderer under this object.")]
    public Renderer modelRenderer;
    [Tooltip("Material slots to tint; empty = all. Virtual Marker 1000: 0 Body, 1 Grip, 2 Tip.")]
    public int[] tintSlots = { 0, 2 };
    [Range(0f, 1f)] public float modelSmoothness = 0.4f;

    [Header("Targets (used only when this tool creates a target first)")]
    [Range(128, 2048)] public int resolution = 1024;
    [Min(1)] public int maxTargets = 16;
    [Range(0f, 1f)] public float paintSmoothness = 0.25f;

    [Header("Input")]
    [Tooltip("Skip automatic Update input. Another component must call Paint(pressure).")]
    public bool externalInput;
    public OVRInput.Controller controller = OVRInput.Controller.RTouch;
    [Range(0f, 0.99f)] public float triggerThreshold = 0.1f;

    [Header("Debug")]
    [SerializeField] private string rayStatus;
    [SerializeField] private float triggerPressure;
    [SerializeField] private int initializedTargets;

    private readonly UV2PaintClient client = new UV2PaintClient();
    private readonly UV2ToolTint tint = new UV2ToolTint();
    private readonly RaycastHit[] contactHits = new RaycastHit[8];
    private Rigidbody ownBody;
    private Material brush;
    private bool wasPainting;
    private Vector3 lastPoint;
    private Vector3 lastNormal;
    private Vector3 lastOrigin;
    private Vector3 lastDirection;

    private void Awake()
    {
        if (!UV2PaintTargets.ShadersSupported)
        {
            rayStatus = "UV2 spray shaders missing or unsupported. Keep the Resources folder.";
            Debug.LogError(rayStatus, this);
            enabled = false;
            return;
        }
        brush = new Material(UV2PaintTargets.BrushShader) { hideFlags = HideFlags.HideAndDontSave };
        ownBody = GetComponentInParent<Rigidbody>();
    }

    private void Update()
    {
        if (externalInput) return;
        Paint(OVRInput.Get(OVRInput.Axis1D.PrimaryIndexTrigger, controller));
    }

    /// <summary>For custom input: enable externalInput, then call once per frame.</summary>
    public void Paint(float pressure)
    {
        if (brush == null || !isActiveAndEnabled) return;
        triggerPressure = Mathf.Clamp01(pressure);
        bool painting = triggerPressure > triggerThreshold && (mode == ToolMode.Eraser || paintColor.a > 0f);
        Transform origin = nozzle != null ? nozzle : transform;
        Vector3 direction = origin.TransformDirection(
            localDirection.sqrMagnitude > 0.000001f ? localDirection.normalized : Vector3.forward).normalized;
        if (mode == ToolMode.Airbrush)
        {
            PaintAirbrush(painting, origin.position, direction);
            return;
        }
        // Contact test: a short ray through the tip, starting behind it so a tip pushed into the
        // wall still registers. The hit point is where the tip touches, not a distant ray hit.
        Vector3 rayStart = origin.position - direction * penetrationDepth;
        float rayLength = penetrationDepth + contactDistance;
        Debug.DrawRay(rayStart, direction * rayLength, painting ? Color.green : Color.yellow);
        UV2PaintTarget target = null;
        bool valid = false;
        // An eraser has nothing to remove on unpainted surfaces, so it never allocates targets.
        bool create = painting && mode == ToolMode.Marker;
        rayStatus = "Tip not touching a surface";
        if (TryGetContact(rayStart, direction, rayLength, out RaycastHit hit))
        {
            client.maxTargets = maxTargets;
            client.resolution = resolution;
            client.smoothness = paintSmoothness;
            valid = client.TryGetTarget(hit.collider, paintMask, create, out target, out string reason);
            // Negative gap means the tip is pushed into the surface.
            float gap = hit.distance - penetrationDepth;
            rayStatus = valid ? $"Touching UV2: {hit.collider.name}, gap {gap * 1000f:F0} mm"
                : $"Blocked: {hit.collider.name}. {reason}";
        }
        if (!painting || !valid)
        {
            wasPainting = false;
            return;
        }
        // Join to the previous contact unless the tip jumped or moved onto a differently facing surface.
        bool join = wasPainting && Vector3.Distance(lastPoint, hit.point) <= maxJoinDistance &&
            Vector3.Dot(lastNormal, hit.normal) > 0.9f;
        Vector3 start = join ? lastPoint : hit.point;
        client.batch.Clear();
        if (target != null) client.batch.Add(target);
        client.AddNearby(start, hit.point, strokeRadius + surfaceDepth, paintMask, hitMask, create);
        initializedTargets = client.Count;
        Color working = QualitySettings.activeColorSpace == ColorSpace.Linear ? paintColor.linear : paintColor;
        if (mode == ToolMode.Eraser) working = Color.white;
        brush.SetColor("_BrushColor", working);
        brush.SetVector("_StrokeStart", start);
        brush.SetVector("_StrokeEnd", hit.point);
        brush.SetVector("_HitNormal", hit.normal);
        brush.SetFloat("_StrokeRadius", strokeRadius);
        brush.SetFloat("_StrokeSoftness", edgeSoftness);
        brush.SetFloat("_SurfaceDepth", surfaceDepth);
        client.DrawBatch(brush, mode == ToolMode.Eraser ? UV2PaintTargets.ErasePass : UV2PaintTargets.MarkerPass);
        lastPoint = hit.point;
        lastNormal = hit.normal;
        wasPainting = true;
    }

    /// <summary>
    /// Soft round spot from a distance: the spray cone without droplets or overspray. Between
    /// frames the nozzle pose is interpolated in sub-stamps, so fast strokes stay continuous.
    /// </summary>
    private void PaintAirbrush(bool painting, Vector3 origin, Vector3 direction)
    {
        Debug.DrawRay(origin, direction * airMaxDistance, painting ? Color.green : Color.yellow);
        UV2PaintTarget target = null;
        bool valid = false;
        rayStatus = "No surface within airbrush range";
        if (TryGetContact(origin, direction, airMaxDistance, out RaycastHit hit))
        {
            client.maxTargets = maxTargets;
            client.resolution = resolution;
            client.smoothness = paintSmoothness;
            valid = client.TryGetTarget(hit.collider, paintMask, painting, out target, out string reason);
            rayStatus = valid ? $"Airbrush on UV2: {hit.collider.name}, {hit.distance:F2} m"
                : $"Blocked: {hit.collider.name}. {reason}";
        }
        if (!painting || !valid)
        {
            wasPainting = false;
            return;
        }
        float spread = Mathf.Tan(Mathf.Clamp(airSprayAngle, 0.25f, 15f) * Mathf.Deg2Rad);
        float sigma = Mathf.Max(0.001f, hit.distance * spread);
        bool join = wasPainting && Vector3.Distance(lastPoint, hit.point) <= maxJoinDistance &&
            Vector3.Dot(lastNormal, hit.normal) > 0.9f;
        // Sub-stamps every half sigma keep the line smooth; the frame's paint is split between them.
        int steps = join ? Mathf.Clamp(Mathf.CeilToInt(Vector3.Distance(lastPoint, hit.point) / (0.5f * sigma)), 1, 16) : 1;
        // Visible reach is about 3 sigma, stretched along the surface at grazing angles.
        float reach = 3f * sigma / Mathf.Max(0.2f, Mathf.Abs(Vector3.Dot(direction, hit.normal))) + surfaceDepth;
        client.batch.Clear();
        client.batch.Add(target);
        client.AddNearby(join ? lastPoint : hit.point, hit.point, reach, paintMask, hitMask);
        initializedTargets = client.Count;
        brush.SetColor("_BrushColor", QualitySettings.activeColorSpace == ColorSpace.Linear ? paintColor.linear : paintColor);
        brush.SetVector("_HitPoint", hit.point);
        brush.SetVector("_HitNormal", hit.normal);
        brush.SetFloat("_SurfaceDepth", surfaceDepth);
        brush.SetFloat("_MaxDistance", airMaxDistance + reach);
        brush.SetFloat("_Spread", spread);
        brush.SetFloat("_Flow", airFlow * triggerPressure * Mathf.Min(Time.deltaTime, 0.1f) / steps);
        brush.SetFloat("_ReferenceDistance", airReferenceDistance);
        // No grain and no overspray: the spray pass then paints only its smooth Gaussian core.
        brush.SetFloat("_Grain", 0f);
        brush.SetFloat("_Overspray", 0f);
        brush.SetFloat("_DropletSpread", 1f);
        brush.SetFloat("_DropletSize", 0.01f);
        brush.SetFloat("_DropletOpacity", 1f);
        for (int step = 1; step <= steps; step++)
        {
            float t = (float)step / steps;
            brush.SetVector("_Nozzle", join ? Vector3.Lerp(lastOrigin, origin, t) : origin);
            brush.SetVector("_Direction", join ? Vector3.Slerp(lastDirection, direction, t).normalized : direction);
            client.DrawBatch(brush, UV2PaintTargets.SprayPass);
        }
        lastPoint = hit.point;
        lastNormal = hit.normal;
        lastOrigin = origin;
        lastDirection = direction;
        wasPainting = true;
    }

    /// <summary>Nearest hit along the contact ray, ignoring the tool's own colliders.</summary>
    private bool TryGetContact(Vector3 start, Vector3 direction, float length, out RaycastHit nearest)
    {
        nearest = default;
        int count = Physics.RaycastNonAlloc(start, direction, contactHits, length, hitMask, QueryTriggerInteraction.Ignore);
        bool found = false;
        for (int i = 0; i < count; i++)
        {
            RaycastHit hit = contactHits[i];
            // The ray starts behind the tip, inside or near the tool body.
            if (hit.collider.transform.IsChildOf(transform) ||
                (ownBody != null && hit.collider.attachedRigidbody == ownBody)) continue;
            if (!found || hit.distance < nearest.distance)
            {
                nearest = hit;
                found = true;
            }
        }
        return found;
    }

    private void LateUpdate()
    {
        client.SyncOverlays();
        // An eraser has no ink colour, so it keeps its own look.
        if (!tintModel || mode == ToolMode.Eraser)
        {
            tint.Restore();
            return;
        }
        if (modelRenderer == null) modelRenderer = GetComponentInChildren<MeshRenderer>(true);
        tint.Apply(modelRenderer, paintColor, modelSmoothness, false, 1f, tintSlots);
    }

    private void OnDisable() => wasPainting = false;

    [ContextMenu("Clear Paint")]
    public void ClearPaint() => client.ClearPaint();

    [ContextMenu("Retry Failed Targets")]
    public void RetryFailedTargets() => UV2PaintTargets.RetryFailed();

    [ContextMenu("Release Paint Targets")]
    public void ReleasePaintTargets()
    {
        client.Release();
        initializedTargets = 0;
    }

    private void OnDestroy()
    {
        ReleasePaintTargets();
        tint.Dispose();
        if (brush != null) Destroy(brush);
    }

    private void OnDrawGizmosSelected()
    {
        Transform origin = nozzle != null ? nozzle : transform;
        Vector3 direction = localDirection.sqrMagnitude > 0.000001f ? localDirection.normalized : Vector3.forward;
        Vector3 worldDirection = origin.TransformDirection(direction);
        Gizmos.color = Color.cyan;
        if (mode == ToolMode.Airbrush)
        {
            // Cyan: airbrush range. Sphere: about the visible spot radius (3 sigma) at maximum range.
            Vector3 end = origin.position + worldDirection * airMaxDistance;
            Gizmos.DrawLine(origin.position, end);
            Gizmos.DrawWireSphere(end, 3f * airMaxDistance * Mathf.Tan(airSprayAngle * Mathf.Deg2Rad));
            return;
        }
        // Cyan: contact ray (from inside the tool to just past the tip). Sphere: stroke size at the tip.
        Gizmos.DrawRay(origin.position - worldDirection * penetrationDepth, worldDirection * (penetrationDepth + contactDistance));
        Gizmos.DrawWireSphere(origin.position, strokeRadius);
    }
}
