using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Raycast -> UV -> soft brush into a double-buffered texture.
/// Targets require unique UV0 and a matching non-convex MeshCollider.
/// Each submesh has its own material and paint buffers.
/// One painter owns each target's buffers; other tools may use SharedTargets.
/// </summary>
public sealed class SimpleSprayPainter : MonoBehaviour
{
    [Header("Setup")]
    public Transform nozzle;
    public Shader brushShader;
    public MeshCollider[] paintableSurfaces;
    public LayerMask hitMask = ~0;
    [Tooltip("Use each target's imported base texture width and height for the paint buffers.")]
    public bool matchOriginalTextureSize = true;
    [Tooltip("Fallback size when there is no base texture, or automatic sizing is disabled.")]
    [Range(128, 2048)] public int resolution = 512;

    [Header("Spray")]
    public Color color = Color.yellow;
    [Min(0.01f)] public float maxDistance = 1.5f;
    [Tooltip("Standard deviation of the spray cone, in degrees. About 2x this angle is the visible edge.")]
    [Range(0.5f, 30f)] public float sprayAngle = 6f;
    [Tooltip("Paint accumulation per second at the reference distance. Trigger pressure scales this value.")]
    [Min(0f)] public float flow = 8f;
    [Tooltip("Distance at which flow applies unchanged; closer is denser, farther is fainter (inverse square).")]
    [Min(0.01f)] public float referenceDistance = 0.25f;
    [Tooltip("0 = smooth airbrush, 1 = paint arrives only as individual droplets.")]
    [Range(0f, 1f)] public float grain = 0.7f;
    [Tooltip("Droplet spread relative to the soft brush. 1 = original spread, 0.5 = half width. Also scales the overspray halo; does not change dot size or the soft brush.")]
    [Range(0.05f, 1f)] public float dropletSpread = 1f;
    [Tooltip("Droplet diameter in metres. Clamped to at least two texels of the target texture.")]
    [Min(0.0001f)] public float dropletSize = 0.002f;
    [Range(0.05f, 1f)] public float dropletOpacity = 0.5f;
    [Tooltip("Sparse droplets in a wider halo around the core.")]
    [Range(0f, 1f)] public float overspray = 0.15f;

    [Header("Spray effect")]
    [Tooltip("Root of the nozzle effect. All child particle systems follow the spray trigger and color.")]
    public Transform sprayEffect;
    public bool enableSprayEffect = true;

    private ParticleSystem[] sprayParticles;
    private float[] effectTimeRates;
    private float[] effectDistanceRates;
    private bool effectEmitting;
    private Color effectColor;

    [Header("Quest input")]
    public OVRInput.Controller controller = OVRInput.Controller.RTouch;
    [Range(0f, 0.99f)] public float triggerThreshold = 0.1f;

    [Header("Ray visualization")]
    [Tooltip("Direction in the Nozzle's local space. (0,0,1) is its blue +Z axis.")]
    public Vector3 localSprayDirection = Vector3.forward;
    public bool showSprayRay = true;
    public Shader rayShader;
    [Min(0.001f)] public float rayWidth = 0.005f;
    [Min(0.001f)] public float hitMarkerRadius = 0.015f;
    [SerializeField] private string rayStatus;
    [SerializeField] private float triggerPressure;

    private GameObject rayObject;
    private GameObject markerObject;
    private GameObject arrowObject;
    private LineRenderer rayLine;
    private LineRenderer hitMarker;
    private LineRenderer directionArrow;
    private Material rayMaterial;

    public sealed class Surface
    {
        public Material originalMaterial;
        public Material material;
        public Texture originalTexture;
        public int textureProperty;
        public RenderTexture front;
        public RenderTexture back;
    }

    public sealed class Target
    {
        public MeshRenderer renderer;
        public Surface[] surfaces;
        public int[] triangleToSubmesh;
        public Vector3[] vertices;
        public Vector2[] uvs;
        public int[] triangles;
    }

    // Shared painting buffers, with a separate registry of this component's allocations.
    public static readonly Dictionary<MeshCollider, Target> SharedTargets = new Dictionary<MeshCollider, Target>();
    private readonly Dictionary<MeshCollider, Target> targets = new Dictionary<MeshCollider, Target>();
    private Material brush;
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
    private static readonly int DropletSpread = Shader.PropertyToID("_DropletSpread");
    private static readonly int DropletSize = Shader.PropertyToID("_DropletSize");
    private static readonly int DropletOpacity = Shader.PropertyToID("_DropletOpacity");
    private static readonly int Overspray = Shader.PropertyToID("_Overspray");
    private static readonly int IsEraser = Shader.PropertyToID("_IsEraser");
    private static readonly int OriginalTex = Shader.PropertyToID("_OriginalTex");

    private void Awake()
    {
        if (sprayEffect == null) return;
        sprayParticles = sprayEffect.GetComponentsInChildren<ParticleSystem>(true);
        effectTimeRates = new float[sprayParticles.Length];
        effectDistanceRates = new float[sprayParticles.Length];
        effectColor = color;
        for (int i = 0; i < sprayParticles.Length; i++)
        {
            ParticleSystem particles = sprayParticles[i];
            var emission = particles.emission;
            // Cache the authored rates once so pressure never compounds across frames.
            effectTimeRates[i] = emission.rateOverTimeMultiplier;
            effectDistanceRates[i] = emission.rateOverDistanceMultiplier;
            var main = particles.main;
            main.playOnAwake = false;
            main.prewarm = false;
            main.startColor = color;
        }
        StopSprayEffect(true);
    }

    private void UpdateSprayEffect(bool spraying, float pressure)
    {
        if (sprayParticles == null) return;
        if (effectColor != color)
        {
            foreach (ParticleSystem particles in sprayParticles)
            {
                if (particles == null) continue;
                var main = particles.main;
                main.startColor = color;
            }
            effectColor = color;
        }
        if (!enableSprayEffect)
        {
            StopSprayEffect(true);
            return;
        }
        // Update while held as well as on trigger transitions, before Play can emit.
        float amount = spraying ? Mathf.Clamp01(pressure) : 0f;
        for (int i = 0; i < sprayParticles.Length; i++)
        {
            ParticleSystem particles = sprayParticles[i];
            if (particles == null) continue;
            var emission = particles.emission;
            emission.rateOverTimeMultiplier = effectTimeRates[i] * amount;
            emission.rateOverDistanceMultiplier = effectDistanceRates[i] * amount;
        }
        if (spraying == effectEmitting) return;
        effectEmitting = spraying;
        foreach (ParticleSystem particles in sprayParticles)
        {
            if (particles == null) continue;
            if (spraying) particles.Play(false);
            else particles.Stop(false, ParticleSystemStopBehavior.StopEmitting);
        }
    }

    private void StopSprayEffect(bool clear)
    {
        effectEmitting = false;
        if (sprayParticles == null) return;
        foreach (ParticleSystem particles in sprayParticles)
            if (particles != null)
                particles.Stop(false, clear ? ParticleSystemStopBehavior.StopEmittingAndClear
                    : ParticleSystemStopBehavior.StopEmitting);
    }

    private void Start()
    {
        if (brushShader == null || !brushShader.isSupported)
        {
            Debug.LogError("Assign the SimpleSprayBrush shader to SimpleSprayPainter.", this);
            enabled = false;
            return;
        }
        brush = new Material(brushShader);
        if (paintableSurfaces == null) return;
        foreach (MeshCollider collider in paintableSurfaces)
        {
            if (collider == null || SharedTargets.ContainsKey(collider)) continue;
            MeshRenderer renderer = collider.GetComponent<MeshRenderer>();
            MeshFilter filter = collider.GetComponent<MeshFilter>();
            Mesh mesh = collider.sharedMesh;
            if (mesh == null || renderer == null || filter == null || filter.sharedMesh != mesh)
            {
                Debug.LogWarning($"Spray target '{collider.name}' needs a MeshRenderer, MeshFilter " +
                    "and matching MeshCollider mesh on the same object.", collider);
                continue;
            }
            if (collider.convex || !mesh.isReadable)
            {
                Debug.LogWarning($"Spray target '{collider.name}': disable MeshCollider Convex " +
                    $"and enable model Read/Write. Convex={collider.convex}, Read/Write={mesh.isReadable}.", collider);
                continue;
            }
            Material[] materials = renderer.sharedMaterials;
            if (mesh.subMeshCount == 0 || materials.Length != mesh.subMeshCount ||
                mesh.uv.Length != mesh.vertexCount)
            {
                Debug.LogWarning($"Spray target '{collider.name}' needs UV0 and one material slot per submesh. " +
                    $"Submeshes={mesh.subMeshCount}, material slots={materials.Length}.", collider);
                continue;
            }
            bool trianglesOnly = true;
            int triangleCount = 0;
            for (int i = 0; i < mesh.subMeshCount; i++)
            {
                trianglesOnly &= mesh.GetTopology(i) == MeshTopology.Triangles;
                triangleCount += (int)mesh.GetIndexCount(i) / 3;
            }
            if (!trianglesOnly)
            {
                Debug.LogWarning($"Spray target '{collider.name}' requires triangle submeshes.", collider);
                continue;
            }
            Target target = new Target
            {
                renderer = renderer,
                surfaces = new Surface[mesh.subMeshCount],
                triangleToSubmesh = new int[triangleCount],
                vertices = mesh.vertices,
                uvs = mesh.uv,
                // Concatenates submeshes in order, matching RaycastHit.triangleIndex.
                triangles = mesh.triangles
            };
            int triangle = 0;
            for (int slot = 0; slot < mesh.subMeshCount; slot++)
            {
                // RaycastHit.triangleIndex addresses the mesh's flattened triangle list.
                int count = (int)mesh.GetIndexCount(slot) / 3;
                for (int i = 0; i < count; i++) target.triangleToSubmesh[triangle++] = slot;
                Surface surface = CreateSurface(materials[slot], collider, slot);
                target.surfaces[slot] = surface;
                if (surface != null) materials[slot] = surface.material;
            }
            renderer.sharedMaterials = materials;
            targets.Add(collider, target);
            SharedTargets.Add(collider, target);
        }
    }

    private Surface CreateSurface(Material original, MeshCollider collider, int slot)
    {
        if (original == null)
        {
            Debug.LogWarning($"Spray target '{collider.name}': material slot {slot} is empty.", collider);
            return null;
        }
        // Prefer Synty's actual albedo input over any compatibility properties.
        // HasTexture also checks the property type, unlike HasProperty.
        string propertyName = original.HasTexture("_Albedo_Map") ? "_Albedo_Map"
            : original.HasTexture("_BaseMap") ? "_BaseMap"
            : original.HasTexture("_MainTex") ? "_MainTex" : null;
        if (propertyName == null)
        {
            Debug.LogWarning($"Spray target '{collider.name}': material '{original.name}' " +
                $"(shader '{original.shader.name}') has no supported base texture property. " +
                "Expected _Albedo_Map, _BaseMap, or _MainTex. Available textures: " +
                string.Join(", ", original.GetTexturePropertyNames()), collider);
            return null;
        }
        int property = Shader.PropertyToID(propertyName);
        Vector2 tiling = original.GetTextureScale(property);
        Vector2 offset = original.GetTextureOffset(property);
        if (tiling != Vector2.one || offset != Vector2.zero)
        {
            Debug.LogWarning($"Spray target '{collider.name}': material '{original.name}', " +
                $"texture '{propertyName}' has Tiling {tiling}, Offset {offset}. " +
                "Set this texture's Tiling to (1,1) and Offset to (0,0).", collider);
            return null;
        }
        Texture originalTexture = original.GetTexture(property);
        int width = Mathf.Clamp(resolution, 128, 2048);
        int height = width;
        if (matchOriginalTextureSize && originalTexture != null)
        {
            width = Mathf.Max(1, originalTexture.width);
            height = Mathf.Max(1, originalTexture.height);
        }
        // Respect the device limit while preserving the source aspect ratio.
        float sizeScale = Mathf.Min(1f, (float)SystemInfo.maxTextureSize / Mathf.Max(width, height));
        width = Mathf.Max(1, Mathf.FloorToInt(width * sizeScale));
        height = Mathf.Max(1, Mathf.FloorToInt(height * sizeScale));
        Surface surface = new Surface
        {
            originalMaterial = original,
            material = new Material(original),
            originalTexture = originalTexture,
            textureProperty = property,
            front = CreateTexture(width, height),
            back = CreateTexture(width, height)
        };
        Blit(surface.originalTexture != null ? surface.originalTexture : Texture2D.whiteTexture, surface.front);
        surface.material.SetTexture(property, surface.front);
        return surface;
    }

    private RenderTexture CreateTexture(int width, int height)
    {
        RenderTexture texture = new RenderTexture(width, height, 0, RenderTextureFormat.ARGB32)
        {
            name = "Spray paint",
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Bilinear,
            useMipMap = false,
            antiAliasing = 1
        };
        texture.Create();
        return texture;
    }

    private void Update()
    {
        float pressure = OVRInput.Get(OVRInput.Axis1D.PrimaryIndexTrigger, controller);
        Spray(pressure, Time.deltaTime);
    }

    /// <summary>May also be called by another input source; disable this component's Update first.</summary>
    public void Spray(float pressure, float deltaTime)
    {
        triggerPressure = pressure;
        bool spraying = brush != null && pressure > triggerThreshold && deltaTime > 0f && flow > 0f && color.a > 0f;
        UpdateSprayEffect(spraying, pressure);
        if (!showSprayRay) HideRay();
        if (!showSprayRay && (brush == null || pressure <= triggerThreshold || deltaTime <= 0f)) return;
        Transform origin = nozzle != null ? nozzle : transform;
        Vector3 direction = GetSprayDirection(origin);
        bool hasHit = Physics.Raycast(origin.position, direction, out RaycastHit hit,
            maxDistance, hitMask, QueryTriggerInteraction.Ignore);
        Surface surface = null;
        Target hitTarget = null;
        rayStatus = "No hit within spray distance";
        Color rayColor = Color.yellow;
        // Raycast against all blocking layers first: an unlisted object still blocks paint.
        if (hasHit)
        {
            rayColor = Color.red;
            rayStatus = $"Blocked: {hit.collider.name} ({hit.distance:F2} m)";
            MeshCollider collider = hit.collider as MeshCollider;
            if (collider != null && SharedTargets.TryGetValue(collider, out Target target) &&
                target.renderer != null && target.renderer.enabled && !target.renderer.forceRenderingOff &&
                hit.triangleIndex >= 0 && hit.triangleIndex < target.triangleToSubmesh.Length)
            {
                int slot = target.triangleToSubmesh[hit.triangleIndex];
                surface = target.surfaces[slot];
                hitTarget = target;
                Vector2 hitUV = hit.textureCoord;
                if (surface != null && (hitUV.x < 0f || hitUV.x > 1f || hitUV.y < 0f || hitUV.y > 1f))
                {
                    surface = null;
                    rayStatus = $"UV outside 0-1: {collider.name}, UV {hitUV}";
                }
                else if (surface != null)
                {
                    rayColor = Color.green;
                    rayStatus = $"Paintable: {collider.name}, slot {slot}, {hit.distance:F2} m, UV {hitUV}";
                }
            }
        }
        if (showSprayRay) DrawRay(origin.position, direction, hasHit, hit, rayColor);
        if (!spraying || surface == null) return;
        if (!TryGetUVToWorld(hitTarget, hit, out Vector3 uToWorld, out Vector3 vToWorld))
        {
            rayStatus = $"Degenerate UVs on triangle {hit.triangleIndex}: {hit.collider.name}";
            return;
        }
        Vector2 uv = hit.textureCoord;

        brush.SetVector(BrushUV, new Vector4(uv.x, uv.y, 0f, 0f));
        brush.SetVector(UVToWorldU, uToWorld);
        brush.SetVector(UVToWorldV, vToWorld);
        brush.SetVector(SprayDir, direction);
        brush.SetVector(SeedOffset, Random.insideUnitSphere * 64f);
        brush.SetFloat(HitDistance, hit.distance);
        brush.SetFloat(Spread, Mathf.Tan(sprayAngle * Mathf.Deg2Rad));
        brush.SetFloat(Flow, Mathf.Max(0f, flow) * Mathf.Clamp01(pressure) * deltaTime);
        brush.SetFloat(ReferenceDistance, referenceDistance);
        brush.SetFloat(Incidence, Mathf.Abs(Vector3.Dot(direction, hit.normal)));
        brush.SetFloat(Grain, grain);
        brush.SetFloat(DropletSpread, Mathf.Clamp(dropletSpread, 0.05f, 1f));
        brush.SetFloat(DropletSize, dropletSize);
        brush.SetFloat(DropletOpacity, dropletOpacity);
        brush.SetFloat(Overspray, overspray);
        brush.SetFloat(IsEraser, 0f);
        brush.SetTexture(OriginalTex, surface.originalTexture != null ? surface.originalTexture : Texture2D.whiteTexture);
        // Color fields are authored in sRGB; the brush blends in the project's working space.
        brush.SetColor(BrushColor, QualitySettings.activeColorSpace == ColorSpace.Linear ? color.linear : color);
        RenderTexture previous = RenderTexture.active;
        Graphics.Blit(surface.front, surface.back, brush, 0);
        RenderTexture.active = previous;
        RenderTexture swap = surface.front;
        surface.front = surface.back;
        surface.back = swap;
        surface.material.SetTexture(surface.textureProperty, surface.front);
    }

    /// <summary>World offset per unit U and per unit V across the hit triangle.</summary>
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

    private Vector3 GetSprayDirection(Transform origin)
    {
        Vector3 localDirection = localSprayDirection.sqrMagnitude > 0.000001f
            ? localSprayDirection.normalized : Vector3.forward;
        return origin.TransformDirection(localDirection).normalized;
    }

    private LineRenderer CreateRayLine(string objectName, int pointCount)
    {
        GameObject obj = new GameObject(objectName) { hideFlags = HideFlags.DontSave, layer = 2 };
        LineRenderer line = obj.AddComponent<LineRenderer>();
        line.sharedMaterial = rayMaterial;
        line.useWorldSpace = true;
        line.positionCount = pointCount;
        line.numCapVertices = 4;
        line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        line.receiveShadows = false;
        return line;
    }

    private void DrawRay(Vector3 start, Vector3 direction, bool hasHit, RaycastHit hit, Color rayColor)
    {
        Vector3 end = hasHit ? hit.point : start + direction * maxDistance;
        Debug.DrawLine(start, end, rayColor, 0f, false);
        if (rayMaterial == null)
        {
            Shader shader = rayShader != null ? rayShader : Shader.Find("LabVR/SprayRay");
            if (shader == null || !shader.isSupported) return;
            rayMaterial = new Material(shader) { hideFlags = HideFlags.DontSave };
            rayLine = CreateRayLine("Spray direction (debug)", 2);
            rayObject = rayLine.gameObject;
            hitMarker = CreateRayLine("Spray hit (debug)", 24);
            markerObject = hitMarker.gameObject;
            hitMarker.loop = true;
            directionArrow = CreateRayLine("Spray direction arrow (debug)", 3);
            arrowObject = directionArrow.gameObject;
        }
        float width = Mathf.Max(0.001f, rayWidth);
        rayLine.enabled = true;
        rayLine.startWidth = rayLine.endWidth = width;
        rayLine.startColor = rayLine.endColor = rayColor;
        rayLine.SetPosition(0, start);
        rayLine.SetPosition(1, end);
        directionArrow.enabled = true;
        directionArrow.startWidth = directionArrow.endWidth = width;
        directionArrow.startColor = directionArrow.endColor = rayColor;
        Vector3 arrowSide = Vector3.Cross(direction, Vector3.up);
        if (arrowSide.sqrMagnitude < 0.001f) arrowSide = Vector3.Cross(direction, Vector3.right);
        float arrowLength = Mathf.Min(0.06f, Vector3.Distance(start, end) * 0.25f);
        Vector3 arrowTip = start + direction * Vector3.Distance(start, end) * 0.7f;
        arrowSide = arrowSide.normalized * arrowLength * 0.5f;
        directionArrow.SetPosition(0, arrowTip - direction * arrowLength + arrowSide);
        directionArrow.SetPosition(1, arrowTip);
        directionArrow.SetPosition(2, arrowTip - direction * arrowLength - arrowSide);
        // A yellow endpoint marks maximum range, not a surface hit.
        hitMarker.enabled = true;
        hitMarker.startWidth = hitMarker.endWidth = width;
        hitMarker.startColor = hitMarker.endColor = rayColor;
        Vector3 normal = hasHit ? hit.normal : -direction;
        Vector3 tangent = Vector3.Cross(normal, Vector3.up);
        if (tangent.sqrMagnitude < 0.001f) tangent = Vector3.Cross(normal, Vector3.right);
        tangent.Normalize();
        Vector3 bitangent = Vector3.Cross(normal, tangent);
        Vector3 center = end + normal * (hasHit ? 0.002f : 0f);
        for (int i = 0; i < hitMarker.positionCount; i++)
        {
            float angle = i * Mathf.PI * 2f / hitMarker.positionCount;
            hitMarker.SetPosition(i, center + (tangent * Mathf.Cos(angle) + bitangent * Mathf.Sin(angle))
                * Mathf.Max(0.001f, hitMarkerRadius));
        }
    }

    private void HideRay()
    {
        if (rayLine != null) rayLine.enabled = false;
        if (hitMarker != null) hitMarker.enabled = false;
        if (directionArrow != null) directionArrow.enabled = false;
    }

    private void OnDisable()
    {
        HideRay();
        StopSprayEffect(true);
    }

    private void OnDrawGizmos()
    {
        if (!showSprayRay || !isActiveAndEnabled || Application.isPlaying) return;
        Transform origin = nozzle != null ? nozzle : transform;
        Vector3 direction = GetSprayDirection(origin);
        Gizmos.color = Color.cyan;
        Gizmos.DrawSphere(origin.position, 0.008f);
        Gizmos.DrawRay(origin.position, direction * maxDistance);
        // Arrowhead makes the forward direction visible even before entering Play Mode.
        Vector3 tip = origin.position + direction * Mathf.Min(0.2f, maxDistance);
        Vector3 side = Vector3.Cross(direction, Vector3.up);
        if (side.sqrMagnitude < 0.001f) side = Vector3.Cross(direction, Vector3.right);
        side = side.normalized * 0.025f;
        Gizmos.DrawLine(tip, tip - direction * 0.05f + side);
        Gizmos.DrawLine(tip, tip - direction * 0.05f - side);
    }

    [ContextMenu("Clear Paint")]
    public void ClearPaint()
    {
        foreach (Target target in SharedTargets.Values)
            foreach (Surface surface in target.surfaces)
                if (surface != null)
                    Blit(surface.originalTexture != null ? surface.originalTexture : Texture2D.whiteTexture, surface.front);
    }

    private static void Blit(Texture source, RenderTexture destination)
    {
        RenderTexture previous = RenderTexture.active;
        Graphics.Blit(source, destination);
        RenderTexture.active = previous;
    }

    private void OnDestroy()
    {
        if (rayObject != null) Destroy(rayObject);
        if (markerObject != null) Destroy(markerObject);
        if (arrowObject != null) Destroy(arrowObject);
        if (rayMaterial != null) Destroy(rayMaterial);
        foreach (KeyValuePair<MeshCollider, Target> entry in targets)
        {
            Target target = entry.Value;
            if (SharedTargets.TryGetValue(entry.Key, out Target registered) && ReferenceEquals(registered, target))
                SharedTargets.Remove(entry.Key);
            Material[] materials = target.renderer != null ? target.renderer.sharedMaterials : null;
            for (int slot = 0; slot < target.surfaces.Length; slot++)
            {
                Surface surface = target.surfaces[slot];
                if (surface == null) continue;
                if (materials != null && slot < materials.Length && materials[slot] == surface.material)
                    materials[slot] = surface.originalMaterial;
                surface.front.Release();
                surface.back.Release();
                Destroy(surface.front);
                Destroy(surface.back);
                Destroy(surface.material);
            }
            if (materials != null) target.renderer.sharedMaterials = materials;
        }
        targets.Clear();
        if (brush != null) Destroy(brush);
    }
}
