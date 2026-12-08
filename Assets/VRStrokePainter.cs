using UnityEngine;

/// <summary>
/// Continuous stroke painter for Marker and Eraser tools.
/// Relies on SimpleSprayPainter's SharedTargets to avoid double-buffer conflicts.
/// </summary>
public sealed class VRStrokePainter : MonoBehaviour
{
    public enum ToolMode { Marker, Eraser }

    [Header("Tool Settings")]
    public ToolMode mode = ToolMode.Marker;
    public Transform nozzle;
    public Shader brushShader;
    public LayerMask hitMask = ~0;
    public OVRInput.Controller controller = OVRInput.Controller.RTouch;

    [Header("Stroke Dynamics")]
    public Color paintColor = Color.black;
    [Tooltip("Maximum raycast distance to allow painting (in meters).")]
    public float maxDistance = 0.4f;
    [Tooltip("Radius of the stroke in meters.")]
    public float strokeRadius = 0.015f;
    public float triggerThreshold = 0.1f;

    [Tooltip("Distance in UV space before triggering interpolation steps. Lower is smoother but heavier.")]
    public float interpolationStep = 0.005f;

    private Material brushMaterial;
    private bool wasPainting = false;
    private Vector2 lastHitUV;
    private MeshCollider lastHitCollider;

    // Shader Properties mapping
    private static readonly int BrushUV = Shader.PropertyToID("_BrushUV");
    private static readonly int BrushColor = Shader.PropertyToID("_BrushColor");
    private static readonly int UVToWorldU = Shader.PropertyToID("_UVToWorldU");
    private static readonly int UVToWorldV = Shader.PropertyToID("_UVToWorldV");
    private static readonly int SprayDir = Shader.PropertyToID("_SprayDir");
    private static readonly int HitDistance = Shader.PropertyToID("_HitDistance");
    private static readonly int Spread = Shader.PropertyToID("_Spread");
    private static readonly int Flow = Shader.PropertyToID("_Flow");
    private static readonly int ReferenceDistance = Shader.PropertyToID("_ReferenceDistance");
    private static readonly int Incidence = Shader.PropertyToID("_Incidence");
    private static readonly int Grain = Shader.PropertyToID("_Grain");
    private static readonly int IsEraser = Shader.PropertyToID("_IsEraser");
    private static readonly int OriginalTex = Shader.PropertyToID("_OriginalTex");

    private void Start()
    {
        if (brushShader != null) brushMaterial = new Material(brushShader);
    }

    private void Update()
    {
        float pressure = OVRInput.Get(OVRInput.Axis1D.PrimaryIndexTrigger, controller);
        Transform origin = nozzle != null ? nozzle : transform;
        Vector3 direction = origin.forward;

        // Visual debug ray in Scene view
        Debug.DrawRay(origin.position, direction * maxDistance, (pressure > triggerThreshold) ? Color.green : Color.yellow);

        if (pressure <= triggerThreshold)
        {
            wasPainting = false;
            return;
        }

        if (Physics.Raycast(origin.position, direction, out RaycastHit hit, maxDistance, hitMask, QueryTriggerInteraction.Ignore))
        {
            MeshCollider collider = hit.collider as MeshCollider;

            // Access the global memory established by the Spray Can using strongly typed data
            if (collider != null && SimpleSprayPainter.SharedTargets.TryGetValue(collider, out SimpleSprayPainter.Target target))
            {
                ExecuteContinuousStroke(hit, target, pressure);
                return;
            }
        }

        wasPainting = false;
    }

    private void ExecuteContinuousStroke(RaycastHit hit, SimpleSprayPainter.Target target, float pressure)
    {
        Vector2 currentUV = hit.textureCoord;

        if (!TryGetUVToWorld(target, hit, out Vector3 uToWorld, out Vector3 vToWorld)) return;

        int slot = target.triangleToSubmesh[hit.triangleIndex];
        SimpleSprayPainter.Surface surface = target.surfaces[slot];
        if (surface == null) return;

        // Linear interpolation to guarantee a solid continuous line
        if (wasPainting && lastHitCollider == hit.collider)
        {
            float distance = Vector2.Distance(lastHitUV, currentUV);
            int steps = Mathf.Max(1, Mathf.CeilToInt(distance / interpolationStep));

            for (int i = 1; i <= steps; i++)
            {
                Vector2 lerpedUV = Vector2.Lerp(lastHitUV, currentUV, (float)i / steps);
                ApplyStamp(surface, lerpedUV, hit, uToWorld, vToWorld, pressure);
            }
        }
        else
        {
            ApplyStamp(surface, currentUV, hit, uToWorld, vToWorld, pressure);
        }

        lastHitUV = currentUV;
        lastHitCollider = hit.collider as MeshCollider;
        wasPainting = true;
    }

    private void ApplyStamp(SimpleSprayPainter.Surface surface, Vector2 targetUV, RaycastHit hit, Vector3 uToWorld, Vector3 vToWorld, float pressure)
    {
        float safeHitDist = Mathf.Max(0.01f, hit.distance);
        float activeSpread = strokeRadius / safeHitDist;

        brushMaterial.SetVector(BrushUV, new Vector4(targetUV.x, targetUV.y, 0f, 0f));
        brushMaterial.SetVector(UVToWorldU, uToWorld);
        brushMaterial.SetVector(UVToWorldV, vToWorld);
        brushMaterial.SetVector(SprayDir, (nozzle != null ? nozzle.forward : transform.forward));
        brushMaterial.SetFloat(HitDistance, safeHitDist);
        brushMaterial.SetFloat(Spread, activeSpread);
        brushMaterial.SetFloat(Flow, 50f * pressure * Time.deltaTime); // Solid core
        brushMaterial.SetFloat(ReferenceDistance, safeHitDist);
        brushMaterial.SetFloat(Incidence, 1f);
        brushMaterial.SetFloat(Grain, 0f); // Smooth line, no mist
        brushMaterial.SetFloat(IsEraser, (mode == ToolMode.Eraser) ? 1f : 0f);

        Texture baseTex = surface.originalTexture != null ? surface.originalTexture : Texture2D.whiteTexture;
        brushMaterial.SetTexture(OriginalTex, baseTex);
        brushMaterial.SetColor(BrushColor, QualitySettings.activeColorSpace == ColorSpace.Linear ? paintColor.linear : paintColor);

        RenderTexture previous = RenderTexture.active;
        Graphics.Blit(surface.front, surface.back, brushMaterial, 0);
        RenderTexture.active = previous;

        RenderTexture swap = surface.front;
        surface.front = surface.back;
        surface.back = swap;
        surface.material.SetTexture(surface.textureProperty, surface.front);
    }

    private bool TryGetUVToWorld(SimpleSprayPainter.Target target, RaycastHit hit, out Vector3 uToWorld, out Vector3 vToWorld)
    {
        uToWorld = vToWorld = Vector3.zero;
        int i = hit.triangleIndex * 3;
        if (i + 2 >= target.triangles.Length) return false;

        int a = target.triangles[i], b = target.triangles[i + 1], c = target.triangles[i + 2];
        Transform t = hit.collider.transform;

        Vector3 p0 = t.TransformPoint(target.vertices[a]);
        Vector3 e1 = t.TransformPoint(target.vertices[b]) - p0;
        Vector3 e2 = t.TransformPoint(target.vertices[c]) - p0;
        Vector2 d1 = target.uvs[b] - target.uvs[a];
        Vector2 d2 = target.uvs[c] - target.uvs[a];

        float det = d1.x * d2.y - d2.x * d1.y;
        if (Mathf.Abs(det) < 1e-12f) return false;

        uToWorld = (e1 * d2.y - e2 * d1.y) / det;
        vToWorld = (e2 * d1.x - e1 * d2.x) / det;
        return true;
    }
}