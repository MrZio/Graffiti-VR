using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Independent spray tool: discovers hit MeshRenderers, stores premultiplied paint in UV2,
/// and displays it on a separate lit overlay. Shares targets with UV2StrokePainter via UV2PaintTargets.
/// </summary>
[DisallowMultipleComponent]
public sealed class UV2SprayPainter : MonoBehaviour
{
    [Header("Nozzle and detection")]
    public Transform nozzle;
    public Vector3 localSprayDirection = Vector3.forward;
    [Tooltip("Include surfaces AND blockers. Exclude the spray can and player colliders.")]
    public LayerMask hitMask = ~0;
    [Tooltip("Which of the nearest hit objects may receive paint. No per-object list is required.")]
    public LayerMask paintMask = ~0;
    [Min(0.01f)] public float maxDistance = 1.5f;

    [Header("Paint")]
    public Color color = Color.yellow;
    [Range(128, 2048)] public int resolution = 1024;
    [Tooltip("Maximum target textures used by this can. One 1024 target is about 9 MiB.")]
    [Min(1)] public int maxTargets = 16;
    [Range(0.5f, 30f)] public float sprayAngle = 6f;
    [Min(0f)] public float flow = 8f;
    [Min(0.01f)] public float referenceDistance = 0.25f;
    [Range(0f, 1f)] public float grain = 0.7f;
    [Range(0.05f, 1f)] public float dropletSpread = 0.5f;
    [Min(0.0001f)] public float dropletSize = 0.002f;
    [Range(0.05f, 1f)] public float dropletOpacity = 0.5f;
    [Range(0f, 1f)] public float overspray = 0.15f;
    [Tooltip("Metres either side of the hit plane that may receive paint. Smaller limits thin-wall bleed; larger allows curved surfaces.")]
    [Min(0.001f)] public float surfaceDepth = 0.03f;
    [Range(0f, 1f)] public float paintSmoothness = 0.25f;

    [Header("Input")]
    [Tooltip("Skip automatic Update input. Another component must call Spray(pressure, deltaTime).")]
    public bool externalInput;
    public bool readQuestTrigger = true;
    public OVRInput.Controller controller = OVRInput.Controller.RTouch;
    [Range(0f, 0.99f)] public float triggerThreshold = 0.1f;
    [Tooltip("Editor only: hold Space to spray without a headset (Game view needs keyboard focus).")]
    public bool editorSpaceToSpray = true;

    [Header("Optional effect and debug ray")]
    [Tooltip("Root of the nozzle particle effect. Empty = all particle systems under this object.")]
    public Transform sprayEffect;
    [Tooltip("Show the paint colour on the can model (replaces its material at runtime).")]
    public bool tintCan = true;
    [Tooltip("Can model to tint. Empty = the first mesh renderer under this object, outside Spray Effect.")]
    public Renderer canRenderer;
    [Range(0f, 1f)] public float canSmoothness = 0.6f;
    [Tooltip("Keep the can's printed pattern, recoloured to the paint colour. Off = plain colour.")]
    public bool keepCanPattern = true;
    [Tooltip("With Keep Can Pattern: 0 = original colours, 1 = fully paint-coloured pattern.")]
    [Range(0f, 1f)] public float canTintStrength = 0.85f;
    public bool showSprayRay = true;
    [Min(0.001f)] public float rayWidth = 0.004f;
    [SerializeField] private string rayStatus;
    [SerializeField] private float triggerPressure;
    [SerializeField] private int initializedTargets;

    private readonly UV2PaintClient client = new UV2PaintClient();
    private readonly UV2ToolTint tint = new UV2ToolTint();
    private Material brush;
    private LineRenderer ray;
    private Material rayMaterial;
    private ParticleSystem[] particles;
    private float[] particleTimeRates;
    private float[] particleDistanceRates;
    private bool emitting;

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
        // Without an explicit root, drive the can's own effect (e.g. a child FX_Graffiti_01).
        particles = (sprayEffect != null ? sprayEffect : transform).GetComponentsInChildren<ParticleSystem>(true);
        particleTimeRates = new float[particles.Length];
        particleDistanceRates = new float[particles.Length];
        for (int i = 0; i < particles.Length; i++)
        {
            var emission = particles[i].emission;
            particleTimeRates[i] = emission.rateOverTimeMultiplier;
            particleDistanceRates[i] = emission.rateOverDistanceMultiplier;
            var main = particles[i].main;
            main.playOnAwake = false;
            main.prewarm = false;
            particles[i].Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
        }
    }

    private void Update()
    {
        if (externalInput) return;
        float pressure = readQuestTrigger ? OVRInput.Get(OVRInput.Axis1D.PrimaryIndexTrigger, controller) : 0f;
#if UNITY_EDITOR && ENABLE_INPUT_SYSTEM
        if (editorSpaceToSpray && UnityEngine.InputSystem.Keyboard.current != null &&
            UnityEngine.InputSystem.Keyboard.current.spaceKey.isPressed) pressure = 1f;
#elif UNITY_EDITOR && ENABLE_LEGACY_INPUT_MANAGER
        if (editorSpaceToSpray && Input.GetKey(KeyCode.Space)) pressure = 1f;
#endif
        Spray(pressure, Time.deltaTime);
    }

    /// <summary>For custom input: enable externalInput, then call once per frame.</summary>
    public void Spray(float pressure, float deltaTime)
    {
        if (brush == null || !isActiveAndEnabled) return;
        triggerPressure = Mathf.Clamp01(pressure);
        bool spraying = triggerPressure > triggerThreshold && deltaTime > 0f && flow > 0f && color.a > 0f;
        UpdateEffect(spraying, triggerPressure);
        Transform origin = nozzle != null ? nozzle : transform;
        Vector3 localDirection = localSprayDirection.sqrMagnitude > 0.000001f ? localSprayDirection.normalized : Vector3.forward;
        Vector3 direction = origin.TransformDirection(localDirection).normalized;
        bool hasHit = Physics.Raycast(origin.position, direction, out RaycastHit hit,
            Mathf.Max(0.01f, maxDistance), hitMask, QueryTriggerInteraction.Ignore);
        Color rayColor = Color.yellow;
        rayStatus = "No hit within spray distance";
        UV2PaintTarget target = null;
        if (hasHit)
        {
            rayColor = Color.red;
            if (TryGetTarget(hit.collider, spraying, out target, out string reason))
            {
                rayColor = Color.green;
                rayStatus = $"Paintable UV2: {hit.collider.name}, {hit.distance:F2} m";
            }
            else rayStatus = $"Blocked: {hit.collider.name}. {reason}";
        }
        DrawRay(origin.position, hasHit ? hit.point : origin.position + direction * maxDistance, rayColor);
        if (!spraying || target == null) return;
        client.batch.Clear();
        client.batch.Add(target);
        // Visible reach: about 3 sigma of the core, or of the wider overspray halo.
        float sigma = hit.distance * Mathf.Tan(Mathf.Clamp(sprayAngle, 0.5f, 30f) * Mathf.Deg2Rad);
        float reach = 3f * sigma * Mathf.Max(1f, overspray > 0f ? 2.5f * dropletSpread : 0f);
        // Grazing sprays stretch the footprint along the surface.
        reach /= Mathf.Max(0.2f, Mathf.Abs(Vector3.Dot(direction, hit.normal)));
        client.AddNearby(hit.point, hit.point, Mathf.Min(reach, maxDistance) + surfaceDepth, paintMask, hitMask);
        initializedTargets = client.Count;
        // One droplet size for every target this frame. A size derived from each surface's own
        // texel density gives each UV island a different droplet grid, so dots break at seams.
        PrepareBrush(hit.point, hit.normal, origin.position, direction, triggerPressure, deltaTime,
            Mathf.Max(dropletSize, 2f * client.BatchTexelWorld()));
        client.DrawBatch(brush, UV2PaintTargets.SprayPass);
    }

    private bool TryGetTarget(Collider collider, bool create, out UV2PaintTarget target, out string reason)
    {
        client.maxTargets = maxTargets;
        client.resolution = resolution;
        client.smoothness = paintSmoothness;
        bool found = client.TryGetTarget(collider, paintMask, create, out target, out reason);
        initializedTargets = client.Count;
        return found;
    }

    private void PrepareBrush(Vector3 hitPoint, Vector3 hitNormal, Vector3 origin, Vector3 direction, float pressure, float deltaTime, float dropletWorldSize)
    {
        Color workingColor = QualitySettings.activeColorSpace == ColorSpace.Linear ? color.linear : color;
        brush.SetColor("_BrushColor", workingColor);
        brush.SetVector("_Nozzle", origin);
        brush.SetVector("_Direction", direction);
        brush.SetVector("_HitPoint", hitPoint);
        brush.SetVector("_HitNormal", hitNormal);
        brush.SetFloat("_SurfaceDepth", Mathf.Max(0.001f, surfaceDepth));
        brush.SetFloat("_MaxDistance", maxDistance);
        brush.SetFloat("_Spread", Mathf.Tan(Mathf.Clamp(sprayAngle, 0.5f, 30f) * Mathf.Deg2Rad));
        brush.SetFloat("_Flow", Mathf.Max(0f, flow) * pressure * Mathf.Min(deltaTime, 0.1f));
        brush.SetFloat("_ReferenceDistance", Mathf.Max(0.01f, referenceDistance));
        brush.SetFloat("_Grain", grain);
        brush.SetFloat("_DropletSpread", dropletSpread);
        brush.SetFloat("_DropletSize", Mathf.Max(0.0001f, dropletWorldSize));
        brush.SetFloat("_DropletOpacity", dropletOpacity);
        brush.SetFloat("_Overspray", overspray);
        // One seed per frame for all targets, so droplets line up across object boundaries.
        brush.SetVector("_Seed", Random.insideUnitSphere * 64f);
    }


    private void LateUpdate()
    {
        client.SyncOverlays();
        if (!tintCan)
        {
            tint.Restore();
            return;
        }
        if (canRenderer == null) canRenderer = FindCanRenderer();
        tint.Apply(canRenderer, color, canSmoothness, keepCanPattern, canTintStrength);
    }

    private Renderer FindCanRenderer()
    {
        foreach (MeshRenderer candidate in GetComponentsInChildren<MeshRenderer>(true))
            if (sprayEffect == null || !candidate.transform.IsChildOf(sprayEffect)) return candidate;
        return null;
    }

    private void UpdateEffect(bool spraying, float pressure)
    {
        if (particles == null) return;
        for (int i = 0; i < particles.Length; i++)
        {
            if (particles[i] == null) continue;
            var main = particles[i].main;
            main.startColor = color;
            var emission = particles[i].emission;
            emission.rateOverTimeMultiplier = particleTimeRates[i] * (spraying ? pressure : 0f);
            emission.rateOverDistanceMultiplier = particleDistanceRates[i] * (spraying ? pressure : 0f);
            if (spraying != emitting)
            {
                if (spraying) particles[i].Play(false);
                else particles[i].Stop(false, ParticleSystemStopBehavior.StopEmitting);
            }
        }
        emitting = spraying;
    }

    private void DrawRay(Vector3 start, Vector3 end, Color tint)
    {
        if (!showSprayRay)
        {
            if (ray != null) ray.enabled = false;
            return;
        }
        Debug.DrawLine(start, end, tint);
        if (ray == null)
        {
            Shader shader = Resources.Load<Shader>("UV2SprayOverlay");
            // The overlay shader has a vertex-color debug variant.
            rayMaterial = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            rayMaterial.EnableKeyword("_SPRAY_DEBUG_LINE");
            // The ray must neither be blocked by paint nor mark pixels as painted.
            rayMaterial.SetFloat("_StencilBit", 0f);
            rayMaterial.SetFloat("_StencilComp", (float)CompareFunction.Always);
            GameObject obj = new GameObject("UV2 spray ray (runtime)") { hideFlags = HideFlags.DontSave, layer = 2 };
            ray = obj.AddComponent<LineRenderer>();
            ray.sharedMaterial = rayMaterial;
            ray.positionCount = 2;
            ray.useWorldSpace = true;
            ray.shadowCastingMode = ShadowCastingMode.Off;
            ray.receiveShadows = false;
        }
        ray.enabled = true;
        ray.startWidth = ray.endWidth = Mathf.Max(0.001f, rayWidth);
        ray.startColor = ray.endColor = tint;
        ray.SetPosition(0, start);
        ray.SetPosition(1, end);
    }

    [ContextMenu("Clear Paint")]
    public void ClearPaint() => client.ClearPaint();

    [ContextMenu("Retry Failed Targets")]
    public void RetryFailedTargets() => UV2PaintTargets.RetryFailed();

    private void OnDisable()
    {
        if (ray != null) ray.enabled = false;
        UpdateEffect(false, 0f);
        if (particles != null)
            foreach (ParticleSystem particle in particles)
                if (particle != null) particle.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
    }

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
        if (ray != null) Destroy(ray.gameObject);
        if (rayMaterial != null) Destroy(rayMaterial);
        if (brush != null) Destroy(brush);
    }

    private void OnDrawGizmosSelected()
    {
        Transform origin = nozzle != null ? nozzle : transform;
        Vector3 direction = localSprayDirection.sqrMagnitude > 0.000001f ? localSprayDirection.normalized : Vector3.forward;
        Gizmos.color = Color.cyan;
        Gizmos.DrawRay(origin.position, origin.TransformDirection(direction) * maxDistance);
    }
}
