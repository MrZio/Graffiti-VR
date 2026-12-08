using UnityEngine;

/// <summary>
/// Paint roller on the same UV2 targets as UV2SprayPainter / UV2StrokePainter. While the
/// roller cylinder presses on a surface, the band swept by its contact line is painted.
/// Holding the trigger near a surface locks the roller onto that surface's plane, so it
/// stays on the wall even though the hand cannot feel it. The cylinder's axis, width and
/// radius are fitted from the roller mesh bounds.
/// </summary>
[DisallowMultipleComponent]
public sealed class UV2RollerPainter : MonoBehaviour
{
    [Header("Roller cylinder")]
    [Tooltip("The rotating roller part, e.g. SM_Tool_Paint_Roller_01_Brush. Needs a MeshFilter.")]
    public MeshFilter roller;
    [Tooltip("Fit the fields below from the roller mesh bounds on Awake. Disable to tune by hand.")]
    public bool autoFit = true;
    [Tooltip("Cylinder centre in the roller's local space.")]
    public Vector3 localCenter;
    [Tooltip("Cylinder axis in the roller's local space.")]
    public Vector3 localAxis = Vector3.right;
    [Tooltip("Cylinder length in metres (world).")]
    [Min(0.001f)] public float width = 0.18f;
    [Tooltip("Cylinder radius in metres (world).")]
    [Min(0.001f)] public float radius = 0.025f;

    [Header("Contact")]
    [Tooltip("Include surfaces AND blockers. The roller's own colliders are ignored automatically.")]
    public LayerMask hitMask = ~0;
    [Tooltip("Which touched objects may receive paint.")]
    public LayerMask paintMask = ~0;
    [Tooltip("Paint while the roller surface is within this distance of a wall, in metres.")]
    [Min(0f)] public float contactDistance = 0.005f;
    [Tooltip("Also paint while the roller has sunk this far into a wall (hands have no physical stop).")]
    [Min(0.001f)] public float penetrationDepth = 0.05f;
    [Tooltip("Maximum angle between the roller axis and the wall. Beyond it only one end touches, so nothing is painted.")]
    [Range(0f, 60f)] public float maxTilt = 25f;
    [Tooltip("A jump longer than this (metres per frame) starts a new band instead of joining.")]
    [Min(0.01f)] public float maxJoinDistance = 0.25f;

    [Header("Surface lock (hold trigger)")]
    [Tooltip("Holding the trigger near a surface locks the roller onto its plane until release.")]
    public bool snapToSurface = true;
    [Tooltip("When the trigger is pressed, lock onto a surface whose gap to the roller is within this, in metres.")]
    [Min(0f)] public float snapAcquireDistance = 0.1f;
    [Tooltip("While locked, pulling the roller this far off the plane releases the lock, in metres.")]
    [Min(0.01f)] public float snapReleaseDistance = 0.25f;
    [Tooltip("While locked, show the roller model lying on the surface instead of following the hand exactly.")]
    public bool snapModel = true;

    [Header("Paint")]
    [Tooltip("Roller colour; alpha is per-frame opacity, so repeated passes build up coverage.")]
    public Color paintColor = new Color(0.85f, 0.2f, 0.2f, 0.6f);
    [Tooltip("Thickness of the band a stationary roller prints, in metres.")]
    [Min(0.001f)] public float contactPatch = 0.02f;
    [Range(0f, 1f)] public float edgeSoftness = 0.3f;
    [Tooltip("Metres either side of the wall plane that may receive paint.")]
    [Min(0.001f)] public float surfaceDepth = 0.02f;

    [Tooltip("Show the paint colour on the roller cylinder (replaces its material at runtime).")]
    public bool tintRoller = true;
    [Range(0f, 1f)] public float rollerSmoothness = 0.35f;

    [Header("Targets (used only when this tool creates a target first)")]
    [Range(128, 2048)] public int resolution = 1024;
    [Min(1)] public int maxTargets = 16;
    [Range(0f, 1f)] public float paintSmoothness = 0.25f;

    [Header("Input")]
    [Tooltip("Off: paints on contact, like a real roller. On: also needs the trigger held. " +
        "Either way, a locked roller (Surface lock) paints while the trigger is held.")]
    public bool requireTrigger;
    public OVRInput.Controller controller = OVRInput.Controller.RTouch;
    [Range(0f, 0.99f)] public float triggerThreshold = 0.1f;

    [Header("Debug")]
    [SerializeField] private string rayStatus;
    [SerializeField] private int initializedTargets;

    private const int RayCount = 12;
    private readonly UV2PaintClient client = new UV2PaintClient();
    private readonly RaycastHit[] contactHits = new RaycastHit[8];
    private Rigidbody ownBody;
    private Material brush;
    private bool wasPainting;
    private Vector3 lastA, lastB, lastNormal;
    private readonly UV2ToolTint tint = new UV2ToolTint();
    private bool locked;
    private Vector3 lockPoint, lockNormal;
    private string lockName;
    // Hand-driven local pose, restored each frame before the model is snapped onto the wall.
    private bool modelSnapped;
    private Vector3 handLocalPosition;
    private Quaternion handLocalRotation;

    private void Reset()
    {
        roller = GetComponentInChildren<MeshFilter>();
        // Synty's roller keeps the cylinder in a "_Brush" child; prefer it over the handle.
        foreach (MeshFilter filter in GetComponentsInChildren<MeshFilter>())
            if (filter.name.EndsWith("_Brush")) roller = filter;
        FitToRoller();
    }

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
        if (autoFit) FitToRoller();
    }

    /// <summary>Takes the longest bounds axis as the cylinder axis, the other two as its diameter.</summary>
    [ContextMenu("Fit To Roller Mesh")]
    public void FitToRoller()
    {
        if (roller == null || roller.sharedMesh == null) return;
        // Bounds are available even when the model is not Read/Write enabled.
        Bounds bounds = roller.sharedMesh.bounds;
        Vector3 size = Vector3.Scale(bounds.size, roller.transform.lossyScale);
        size = new Vector3(Mathf.Abs(size.x), Mathf.Abs(size.y), Mathf.Abs(size.z));
        int axis = size.x >= size.y && size.x >= size.z ? 0 : size.y >= size.z ? 1 : 2;
        localCenter = bounds.center;
        localAxis = axis == 0 ? Vector3.right : axis == 1 ? Vector3.up : Vector3.forward;
        width = size[axis];
        radius = 0.25f * (size[(axis + 1) % 3] + size[(axis + 2) % 3]);
    }

    // LateUpdate, so the controller anchor has already moved this frame.
    private void LateUpdate()
    {
        RestoreHandPose();
        if (brush != null) Step();
        client.SyncOverlays();
        // Only the cylinder takes the paint colour; handle and frame keep their look.
        if (tintRoller) tint.Apply(roller != null ? roller.GetComponent<Renderer>() : null, paintColor, rollerSmoothness);
        else tint.Restore();
    }

    private void Step()
    {
        bool trigger = OVRInput.Get(OVRInput.Axis1D.PrimaryIndexTrigger, controller) > triggerThreshold;
        Transform frame = roller != null ? roller.transform : transform;
        Vector3 center = frame.TransformPoint(localCenter);
        Vector3 axis = frame.TransformDirection(localAxis.sqrMagnitude > 0.000001f ? localAxis : Vector3.right).normalized;
        if (snapToSurface)
        {
            if (!trigger) locked = false;
            else if (!locked) TryLock(center, axis);
            if (locked)
            {
                RollLocked(center, axis);
                return;
            }
        }
        Roll(center, axis, (!requireTrigger || trigger) && paintColor.a > 0f);
    }

    /// <summary>Contact mode: paints where the roller actually touches a surface.</summary>
    private void Roll(Vector3 center, Vector3 axis, bool allowPaint)
    {
        if (!FindContact(center, axis, contactDistance, out RaycastHit hit))
        {
            rayStatus = "Roller not touching a surface";
            wasPainting = false;
            return;
        }
        // Only paint when the roller lies flat on the wall, not when a single end touches.
        if (Mathf.Abs(Vector3.Dot(axis, hit.normal)) > Mathf.Sin(maxTilt * Mathf.Deg2Rad))
        {
            rayStatus = $"Tilted against {hit.collider.name}; hold the roller flat";
            wasPainting = false;
            return;
        }
        PaintBand(hit.point, hit.normal, hit.collider, center, axis, allowPaint);
    }

    /// <summary>On trigger press: lock onto a nearby surface the roller lies roughly flat against.</summary>
    private void TryLock(Vector3 center, Vector3 axis)
    {
        if (!FindContact(center, axis, snapAcquireDistance, out RaycastHit hit))
        {
            rayStatus = "Trigger held, but no surface close enough to lock onto";
            return;
        }
        if (Mathf.Abs(Vector3.Dot(axis, hit.normal)) > Mathf.Sin(maxTilt * Mathf.Deg2Rad))
        {
            rayStatus = $"Too tilted to lock onto {hit.collider.name}; hold the roller flat";
            return;
        }
        if (!client.TryGetTarget(hit.collider, paintMask, false, out _, out string reason))
        {
            rayStatus = $"Cannot lock onto {hit.collider.name}. {reason}";
            return;
        }
        locked = true;
        lockPoint = hit.point;
        lockNormal = hit.normal;
        lockName = hit.collider.name;
        wasPainting = false;
    }

    /// <summary>
    /// Locked mode: the hand only steers the roller along the locked plane. Depth and tilt
    /// into the wall are ignored, so the roller cannot slip off or sink in.
    /// </summary>
    private void RollLocked(Vector3 center, Vector3 axis)
    {
        Vector3 n = lockNormal;
        float height = Vector3.Dot(center - lockPoint, n);
        if (height - radius > snapReleaseDistance)
        {
            locked = false;
            wasPainting = false;
            rayStatus = "Pulled away; surface lock released";
            return;
        }
        Vector3 flatAxis = axis - n * Vector3.Dot(axis, n);
        if (flatAxis.sqrMagnitude < 0.04f)
        {
            // Axis nearly perpendicular to the wall: no sensible contact line.
            rayStatus = $"Locked to {lockName}; turn the roller flat to paint";
            wasPainting = false;
            return;
        }
        flatAxis.Normalize();
        Vector3 onPlane = center - n * height;
        // Follow the real surface under the roller, so the lock carries across adjacent wall pieces.
        if (!ProbeSurface(onPlane, n, out RaycastHit hit))
        {
            SnapModel(center, axis, onPlane + n * radius, flatAxis);
            rayStatus = $"Locked to {lockName}; off the surface edge";
            wasPainting = false;
            return;
        }
        Vector3 snappedCenter = ProjectToPlane(onPlane, hit.point, n) + n * radius;
        SnapModel(center, axis, snappedCenter, flatAxis);
        PaintBand(hit.point, n, hit.collider, snappedCenter, flatAxis, paintColor.a > 0f);
        if (wasPainting) rayStatus = $"Locked, rolling on UV2: {hit.collider.name}";
    }

    /// <summary>Nearest surface facing the locked normal, straight under a point on the plane.</summary>
    private bool ProbeSurface(Vector3 onPlane, Vector3 normal, out RaycastHit best)
    {
        best = default;
        bool found = false;
        float probe = surfaceDepth + 0.05f;
        int count = Physics.RaycastNonAlloc(onPlane + normal * probe, -normal, contactHits, 2f * probe, hitMask, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < count; i++)
        {
            RaycastHit hit = contactHits[i];
            if (IsOwnCollider(hit.collider) || Vector3.Dot(hit.normal, normal) < 0.9f) continue;
            if (!found || hit.distance < best.distance)
            {
                best = hit;
                found = true;
            }
        }
        return found;
    }

    /// <summary>Shows the roller lying on the surface: rotate the axis into the plane, then move the cylinder onto it.</summary>
    private void SnapModel(Vector3 handCenter, Vector3 handAxis, Vector3 targetCenter, Vector3 targetAxis)
    {
        if (!snapModel) return;
        handLocalPosition = transform.localPosition;
        handLocalRotation = transform.localRotation;
        modelSnapped = true;
        Quaternion turn = Quaternion.FromToRotation(handAxis, targetAxis);
        Vector3 pivot = transform.position;
        Vector3 turnedCenter = pivot + turn * (handCenter - pivot);
        transform.SetPositionAndRotation(pivot + (targetCenter - turnedCenter), turn * transform.rotation);
    }

    private void RestoreHandPose()
    {
        if (!modelSnapped) return;
        transform.localPosition = handLocalPosition;
        transform.localRotation = handLocalRotation;
        modelSnapped = false;
    }

    /// <summary>Paints the band swept by the contact line (the roller axis projected onto the surface).</summary>
    private void PaintBand(Vector3 planePoint, Vector3 normal, Collider surface, Vector3 center, Vector3 axis, bool allowPaint)
    {
        client.maxTargets = maxTargets;
        client.resolution = resolution;
        client.smoothness = paintSmoothness;
        if (!client.TryGetTarget(surface, paintMask, allowPaint, out UV2PaintTarget target, out string reason))
        {
            rayStatus = $"Blocked: {surface.name}. {reason}";
            wasPainting = false;
            return;
        }
        rayStatus = $"Rolling on UV2: {surface.name}";
        if (!allowPaint)
        {
            wasPainting = false;
            return;
        }
        Vector3 half = axis * (width * 0.5f);
        Vector3 a = ProjectToPlane(center - half, planePoint, normal);
        Vector3 b = ProjectToPlane(center + half, planePoint, normal);
        bool join = wasPainting && Vector3.Distance((lastA + lastB) * 0.5f, (a + b) * 0.5f) <= maxJoinDistance &&
            Vector3.Dot(lastNormal, normal) > 0.9f;
        Vector3 prevA = join ? ProjectToPlane(lastA, planePoint, normal) : a;
        Vector3 prevB = join ? ProjectToPlane(lastB, planePoint, normal) : b;
        // Keep end correspondence if the roller was flipped end-for-end between frames.
        if (join && Vector3.Distance(prevA, a) + Vector3.Distance(prevB, b) > Vector3.Distance(prevA, b) + Vector3.Distance(prevB, a))
        {
            Vector3 swap = prevA;
            prevA = prevB;
            prevB = swap;
        }
        float bandRadius = contactPatch * 0.5f;
        client.batch.Clear();
        client.batch.Add(target);
        client.AddNearby(prevA, prevB, bandRadius + surfaceDepth, paintMask, hitMask);
        client.AddNearby(a, b, bandRadius + surfaceDepth, paintMask, hitMask);
        initializedTargets = client.Count;
        brush.SetColor("_BrushColor", QualitySettings.activeColorSpace == ColorSpace.Linear ? paintColor.linear : paintColor);
        brush.SetVector("_Quad0", prevA);
        brush.SetVector("_Quad1", prevB);
        brush.SetVector("_Quad2", a);
        brush.SetVector("_Quad3", b);
        brush.SetVector("_HitNormal", normal);
        brush.SetFloat("_StrokeRadius", bandRadius);
        brush.SetFloat("_StrokeSoftness", edgeSoftness);
        brush.SetFloat("_SurfaceDepth", surfaceDepth);
        client.DrawBatch(brush, UV2PaintTargets.RollerPass);
        lastA = a;
        lastB = b;
        lastNormal = normal;
        wasPainting = true;
    }

    private static Vector3 ProjectToPlane(Vector3 point, Vector3 planePoint, Vector3 normal) =>
        point - normal * Vector3.Dot(point - planePoint, normal);

    /// <summary>
    /// Rays fan out from the cylinder axis, perpendicular to it. Each starts behind the axis so a
    /// roller pushed into the wall still hits the wall's front face. The direction with the
    /// shortest hit points most directly into the wall.
    /// </summary>
    /// <param name="maxGap">Largest roller-to-surface gap that counts as contact.</param>
    private bool FindContact(Vector3 center, Vector3 axis, float maxGap, out RaycastHit best)
    {
        best = default;
        bool found = false;
        float bestGap = float.MaxValue;
        Vector3 u = Vector3.Cross(axis, Mathf.Abs(axis.y) < 0.9f ? Vector3.up : Vector3.right).normalized;
        Vector3 v = Vector3.Cross(axis, u);
        float length = penetrationDepth + radius + maxGap;
        for (int i = 0; i < RayCount; i++)
        {
            float angle = i * Mathf.PI * 2f / RayCount;
            Vector3 direction = u * Mathf.Cos(angle) + v * Mathf.Sin(angle);
            Vector3 start = center - direction * penetrationDepth;
            int count = Physics.RaycastNonAlloc(start, direction, contactHits, length, hitMask, QueryTriggerInteraction.Ignore);
            for (int h = 0; h < count; h++)
            {
                RaycastHit hit = contactHits[h];
                if (IsOwnCollider(hit.collider)) continue;
                // Gap between roller surface and wall along this ray; negative means pressed in.
                float gap = hit.distance - penetrationDepth - radius;
                if (gap < bestGap)
                {
                    bestGap = gap;
                    best = hit;
                    found = true;
                }
            }
        }
        return found;
    }

    private bool IsOwnCollider(Collider other) =>
        other.transform.IsChildOf(transform) || (ownBody != null && other.attachedRigidbody == ownBody);

    private void OnDisable()
    {
        // Leave the model in its hand pose, e.g. when VRToolManager switches tools.
        RestoreHandPose();
        locked = false;
        wasPainting = false;
    }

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
        Transform frame = roller != null ? roller.transform : transform;
        Vector3 center = frame.TransformPoint(localCenter);
        Vector3 axis = frame.TransformDirection(localAxis.sqrMagnitude > 0.000001f ? localAxis : Vector3.right).normalized;
        Vector3 half = axis * (width * 0.5f);
        // Cyan: fitted cylinder axis with its radius at both ends.
        Gizmos.color = Color.cyan;
        Gizmos.DrawLine(center - half, center + half);
        Gizmos.DrawWireSphere(center - half, radius);
        Gizmos.DrawWireSphere(center + half, radius);
    }
}
