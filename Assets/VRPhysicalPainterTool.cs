using System.Collections.Generic;
using UnityEngine;

[RequireComponent(typeof(Rigidbody))]
public sealed class VRPhysicalPainterTool : MonoBehaviour
{
    public enum ToolMode { SprayCan, Marker, Eraser }

    [Header("Tool Setup")]
    public ToolMode toolMode = ToolMode.Marker;
    public Transform nozzle;
    public Shader brushShader;
    public MeshCollider[] paintableSurfaces;
    public LayerMask hitMask = ~0;

    [Header("State Variables (Set by Grab Script)")]
    public bool isHeld = false;
    public OVRInput.Controller activeController = OVRInput.Controller.None;

    [Header("Texture Resolution")]
    public bool matchOriginalTextureSize = true;
    [Range(128, 2048)] public int resolution = 512;

    [Header("Paint Settings")]
    public Color paintColor = Color.black;
    [Min(0.005f)] public float contactDistance = 0.08f;
    [Min(0.002f)] public float markerRadius = 0.015f;
    [Min(0f)] public float flow = 15f;
    [Min(0.01f)] public float referenceDistance = 0.25f;
    [Min(0.0001f)] public float dropletSize = 0.01f;
    [Range(0.05f, 1f)] public float dropletOpacity = 1.0f;
    public float triggerThreshold = 0.1f;

    [Header("Spray Specific Settings")]
    [Range(0.5f, 30f)] public float sprayAngle = 6f;
    [Range(0f, 1f)] public float grain = 0.7f;
    [Range(0f, 1f)] public float overspray = 0.15f;
    public float maxSprayDistance = 1.5f;

    [Header("Debug")]
    [SerializeField] private string debugRayStatus = "Idle";

    private sealed class Surface
    {
        public Material originalMaterial;
        public Material material;
        public Texture originalTexture;
        public int textureProperty;
        public RenderTexture front;
        public RenderTexture back;
    }

    private sealed class Target
    {
        public MeshRenderer renderer;
        public Surface[] surfaces;
        public int[] triangleToSubmesh;
        public Vector3[] vertices;
        public Vector2[] uvs;
        public int[] triangles;
    }

    // IL FIX CRUCIALE: Memoria statica globale condivisa tra TUTTI i tool della scena.
    private static readonly Dictionary<MeshCollider, Target> globalTargets = new Dictionary<MeshCollider, Target>();

    private Material brushMaterial;
    private Collider ownCollider;

    // Shader Properties
    private static readonly int BrushUV = Shader.PropertyToID("_BrushUV");
    private static readonly int BrushColor = Shader.PropertyToID("_BrushColor");
    private static readonly int UVToWorldU = Shader.PropertyToID("_UVToWorldU");
    private static readonly int UVToWorldV = Shader.PropertyToID("_UVToWorldV");
    private static readonly int SprayDir = Shader.PropertyToID("_SprayDir");
    private static readonly int SeedOffset = Shader.PropertyToID("_SeedOffset");
    private static readonly int HitDistance = Shader.PropertyToID("_HitDistance");
    private static readonly int Spread = Shader.PropertyToID("_Spread");
    private static readonly int Flow = Shader.PropertyToID("_Flow");
    private static readonly int ReferenceDistance = Shader.PropertyToID("_ReferenceDistance");
    private static readonly int Incidence = Shader.PropertyToID("_Incidence");
    private static readonly int Grain = Shader.PropertyToID("_Grain");
    private static readonly int DropletSize = Shader.PropertyToID("_DropletSize");
    private static readonly int DropletOpacity = Shader.PropertyToID("_DropletOpacity");
    private static readonly int Overspray = Shader.PropertyToID("_Overspray");
    private static readonly int IsEraser = Shader.PropertyToID("_IsEraser");
    private static readonly int OriginalTex = Shader.PropertyToID("_OriginalTex");

    private void Start()
    {
        ownCollider = GetComponent<Collider>();

        if (brushShader == null || !brushShader.isSupported)
        {
            Debug.LogError("[VRPhysicalPainterTool] Assign a valid SimpleSprayBrush shader!", this);
            enabled = false;
            return;
        }

        brushMaterial = new Material(brushShader);
        InitializeSurfaces();
    }

    private void Update()
    {
        if (!isHeld || activeController == OVRInput.Controller.None)
        {
            debugRayStatus = "Not held or ActiveController is None";
            return;
        }

        float currentMaxDistance = (toolMode == ToolMode.SprayCan) ? maxSprayDistance : contactDistance;
        Transform origin = nozzle != null ? nozzle : transform;

        Debug.DrawRay(origin.position, origin.forward * currentMaxDistance, Color.yellow);

        float triggerPressure = OVRInput.Get(OVRInput.Axis1D.PrimaryIndexTrigger, activeController);

        if (triggerPressure > triggerThreshold)
        {
            ExecutePaintOperation(triggerPressure, Time.deltaTime, currentMaxDistance);
        }
        else
        {
            debugRayStatus = $"Held (Waiting for Trigger, pressure={triggerPressure:F2})";
        }
    }

    private void ExecutePaintOperation(float pressure, float deltaTime, float activeDistance)
    {
        Transform origin = nozzle != null ? nozzle : transform;
        Vector3 direction = origin.forward;

        bool wasColliderEnabled = ownCollider != null && ownCollider.enabled;
        if (wasColliderEnabled) ownCollider.enabled = false;

        bool hasHit = Physics.Raycast(origin.position, direction, out RaycastHit hit, activeDistance, hitMask, QueryTriggerInteraction.Ignore);

        if (wasColliderEnabled) ownCollider.enabled = true;

        if (!hasHit)
        {
            debugRayStatus = "No hit within contact/spray distance";
            return;
        }

        MeshCollider collider = hit.collider as MeshCollider;

        // Cerca nel dizionario GLOBALE
        if (collider == null || !globalTargets.TryGetValue(collider, out Target target))
        {
            debugRayStatus = $"Hit non-paintable object: {hit.collider.name}";
            Debug.DrawLine(origin.position, hit.point, Color.red);
            return;
        }

        if (hit.triangleIndex < 0 || hit.triangleIndex >= target.triangleToSubmesh.Length)
        {
            debugRayStatus = $"Invalid triangleIndex on {collider.name} (Is Convex disabled?)";
            return;
        }

        int slot = target.triangleToSubmesh[hit.triangleIndex];
        Surface surface = target.surfaces[slot];
        if (surface == null) return;

        if (!TryGetUVToWorld(target, hit, out Vector3 uToWorld, out Vector3 vToWorld))
        {
            debugRayStatus = "Degenerate UVs on hit triangle";
            return;
        }

        Debug.DrawLine(origin.position, hit.point, Color.green);
        Vector2 uv = hit.textureCoord;
        debugRayStatus = $"PAINTING on {collider.name} at UV {uv}";

        float safeHitDist = Mathf.Max(0.005f, hit.distance);
        float activeSpread = (toolMode == ToolMode.SprayCan)
            ? Mathf.Tan(sprayAngle * Mathf.Deg2Rad)
            : (markerRadius / safeHitDist);

        float activeRefDist = (toolMode == ToolMode.SprayCan) ? referenceDistance : safeHitDist;
        float activeGrain = (toolMode == ToolMode.SprayCan) ? grain : 0f;
        float activeOverspray = (toolMode == ToolMode.SprayCan) ? overspray : 0f;
        float isEraserFloat = (toolMode == ToolMode.Eraser) ? 1f : 0f;

        brushMaterial.SetVector(BrushUV, new Vector4(uv.x, uv.y, 0f, 0f));
        brushMaterial.SetVector(UVToWorldU, uToWorld);
        brushMaterial.SetVector(UVToWorldV, vToWorld);
        brushMaterial.SetVector(SprayDir, direction);
        brushMaterial.SetVector(SeedOffset, Random.insideUnitSphere * 64f);
        brushMaterial.SetFloat(HitDistance, safeHitDist);
        brushMaterial.SetFloat(Spread, Mathf.Max(0.001f, activeSpread));
        brushMaterial.SetFloat(Flow, flow * Mathf.Clamp01(pressure) * deltaTime);
        brushMaterial.SetFloat(ReferenceDistance, activeRefDist);
        brushMaterial.SetFloat(Incidence, Mathf.Abs(Vector3.Dot(direction, hit.normal)));
        brushMaterial.SetFloat(Grain, activeGrain);
        brushMaterial.SetFloat(DropletSize, dropletSize);
        brushMaterial.SetFloat(DropletOpacity, dropletOpacity);
        brushMaterial.SetFloat(Overspray, activeOverspray);
        brushMaterial.SetFloat(IsEraser, isEraserFloat);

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

    private static bool TryGetUVToWorld(Target target, RaycastHit hit, out Vector3 uToWorld, out Vector3 vToWorld)
    {
        uToWorld = vToWorld = Vector3.zero;
        int i = hit.triangleIndex * 3;
        if (target == null || i + 2 >= target.triangles.Length) return false;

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

    private void InitializeSurfaces()
    {
        if (paintableSurfaces == null) return;
        foreach (MeshCollider collider in paintableSurfaces)
        {
            // Se un altro tool ha GIÀ inizializzato questo muro, salta la creazione per non sovrascrivere i buffer!
            if (collider == null || globalTargets.ContainsKey(collider)) continue;

            MeshRenderer renderer = collider.GetComponent<MeshRenderer>();
            MeshFilter filter = collider.GetComponent<MeshFilter>();
            Mesh mesh = collider.sharedMesh;

            if (mesh == null || renderer == null || filter == null || filter.sharedMesh != mesh) continue;

            Material[] materials = renderer.sharedMaterials;
            int triangleCount = 0;
            for (int i = 0; i < mesh.subMeshCount; i++) triangleCount += (int)mesh.GetIndexCount(i) / 3;

            Target target = new Target
            {
                renderer = renderer,
                surfaces = new Surface[mesh.subMeshCount],
                triangleToSubmesh = new int[triangleCount],
                vertices = mesh.vertices,
                uvs = mesh.uv,
                triangles = mesh.triangles
            };

            int triangle = 0;
            for (int slot = 0; slot < mesh.subMeshCount; slot++)
            {
                int count = (int)mesh.GetIndexCount(slot) / 3;
                for (int i = 0; i < count; i++) target.triangleToSubmesh[triangle++] = slot;

                Surface surface = CreateSurface(materials[slot], collider, slot);
                target.surfaces[slot] = surface;
                if (surface != null) materials[slot] = surface.material;
            }
            renderer.sharedMaterials = materials;
            globalTargets.Add(collider, target);
        }
    }

    private Surface CreateSurface(Material original, MeshCollider collider, int slot)
    {
        if (original == null) return null;
        string propertyName = original.HasTexture("_Albedo_Map") ? "_Albedo_Map"
            : original.HasTexture("_BaseMap") ? "_BaseMap"
            : original.HasTexture("_MainTex") ? "_MainTex" : null;

        if (propertyName == null) return null;

        int property = Shader.PropertyToID(propertyName);
        Texture originalTexture = original.GetTexture(property);
        int w = resolution, h = resolution;

        if (matchOriginalTextureSize && originalTexture != null)
        {
            w = Mathf.Max(1, originalTexture.width);
            h = Mathf.Max(1, originalTexture.height);
        }

        Surface surface = new Surface
        {
            originalMaterial = original,
            material = new Material(original),
            originalTexture = originalTexture,
            textureProperty = property,
            front = CreateTexture(w, h),
            back = CreateTexture(w, h)
        };

        RenderTexture previous = RenderTexture.active;
        Graphics.Blit(surface.originalTexture != null ? surface.originalTexture : Texture2D.whiteTexture, surface.front);
        RenderTexture.active = previous;

        surface.material.SetTexture(property, surface.front);
        return surface;
    }

    private RenderTexture CreateTexture(int width, int height)
    {
        RenderTexture texture = new RenderTexture(width, height, 0, RenderTextureFormat.ARGB32)
        {
            name = "Physical Paint Surface",
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Bilinear,
            useMipMap = false
        };
        texture.Create();
        return texture;
    }
}