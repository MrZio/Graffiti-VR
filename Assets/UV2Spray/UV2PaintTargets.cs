using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

/// <summary>Paint storage for one MeshRenderer: premultiplied paint in UV2 plus its lit overlay.</summary>
public sealed class UV2PaintTarget
{
    public MeshRenderer source;
    public Mesh mesh;
    public RenderTexture paint;
    public RenderTexture coverage;
    /// <summary>Mean world-space width of one paint texel.</summary>
    public float texelWorld;
    public Material display;
    public GameObject overlayObject;
    public MeshRenderer overlay;
    internal readonly HashSet<UV2PaintClient> users = new HashSet<UV2PaintClient>();
}

/// <summary>
/// One tool's view of the shared UV2 targets: which targets it uses (Max Targets), and
/// the batch of targets a single stamp touches. Spray, marker and eraser all paint the same
/// textures, so one renderer shows every tool's strokes.
/// </summary>
public sealed class UV2PaintClient
{
    public int maxTargets = 16;
    public int resolution = 1024;
    public float smoothness = 0.25f;
    /// <summary>Targets the next DrawBatch call paints.</summary>
    public readonly List<UV2PaintTarget> batch = new List<UV2PaintTarget>();
    private readonly HashSet<UV2PaintTarget> used = new HashSet<UV2PaintTarget>();
    private readonly Collider[] nearby = new Collider[16];

    public int Count => used.Count;

    /// <summary>Validates a collider; with create, also allocates or joins its paint target.</summary>
    public bool TryGetTarget(Collider collider, LayerMask paintMask, bool create, out UV2PaintTarget target, out string reason)
    {
        target = null;
        if ((paintMask.value & (1 << collider.gameObject.layer)) == 0)
        {
            reason = "Layer excluded by Paint Mask.";
            return false;
        }
        if (!UV2PaintTargets.Validate(collider, out MeshRenderer renderer, out Mesh mesh, out reason)) return false;
        if (UV2PaintTargets.TryGetShared(renderer, out target))
        {
            if (target.mesh != mesh)
            {
                target = null;
                reason = "Mesh changed after painting; recreate the tool or re-enter Play Mode.";
                return false;
            }
        }
        // Preview/idle rays validate, but do not allocate textures or renderers.
        if (!create) return true;
        if (!used.Contains(target) && used.Count >= Mathf.Max(1, maxTargets))
        {
            target = null;
            reason = "Max Targets reached; increase it or release paint targets.";
            return false;
        }
        if (target == null) target = UV2PaintTargets.Create(renderer, mesh, resolution, smoothness);
        if (target == null)
        {
            reason = "Could not allocate paint texture.";
            return false;
        }
        used.Add(target);
        target.users.Add(this);
        return true;
    }

    /// <summary>
    /// Adds paintable targets within radius of segment a-b to the batch. Brushes often overlap
    /// adjacent wall pieces; without this the stroke stops at the object boundary.
    /// </summary>
    /// <param name="create">False only joins targets that already exist (e.g. an eraser).</param>
    public void AddNearby(Vector3 a, Vector3 b, float radius, LayerMask paintMask, LayerMask hitMask, bool create = true)
    {
        int count = Physics.OverlapCapsuleNonAlloc(a, b, radius, nearby, paintMask & hitMask, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < count; i++)
        {
            // Only mesh colliders can be targets; skip the rest silently instead of logging failures.
            if (!(nearby[i] is MeshCollider)) continue;
            if (TryGetTarget(nearby[i], paintMask, create, out UV2PaintTarget target, out _) &&
                target != null && !batch.Contains(target))
                batch.Add(target);
        }
    }

    /// <summary>Coarsest texel in the batch, so one droplet grid can serve every target.</summary>
    public float BatchTexelWorld()
    {
        float texel = 0f;
        foreach (UV2PaintTarget target in batch) texel = Mathf.Max(texel, target.texelWorld);
        return texel;
    }

    public void DrawBatch(Material material, int pass)
    {
        foreach (UV2PaintTarget target in batch) UV2PaintTargets.Draw(target, material, pass);
    }

    public void SyncOverlays()
    {
        foreach (UV2PaintTarget target in used) UV2PaintTargets.SyncOverlay(target);
    }

    public void ClearPaint()
    {
        foreach (UV2PaintTarget target in used)
            if (target.paint != null) UV2PaintTargets.ClearTexture(target.paint);
    }

    /// <summary>Stops using all targets; the last user frees a target's textures and overlay.</summary>
    public void Release()
    {
        foreach (UV2PaintTarget target in used)
        {
            target.users.Remove(this);
            if (target.users.Count == 0) UV2PaintTargets.Destroy(target);
        }
        used.Clear();
        batch.Clear();
    }
}

/// <summary>Registry of UV2 paint targets shared by all UV2 tools in the scene.</summary>
public static class UV2PaintTargets
{
    public const int SprayPass = 0, CoveragePass = 1, MarkerPass = 2, ErasePass = 3, RollerPass = 4;

    private static readonly Dictionary<MeshRenderer, UV2PaintTarget> shared = new Dictionary<MeshRenderer, UV2PaintTarget>();
    private static readonly Dictionary<Collider, string> failures = new Dictionary<Collider, string>();
    private static readonly HashSet<Mesh> validatedMeshes = new HashSet<Mesh>();
    private static Shader brushShader, displayShader;
    private static Material coverageMaterial;
    private static CommandBuffer commands;

    // Static state outlives Play Mode when domain reload is disabled.
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        shared.Clear();
        failures.Clear();
        validatedMeshes.Clear();
        coverageMaterial = null;
        commands = null;
    }

    /// <summary>Brush shader (Resources keeps it in player builds without manual assignment).</summary>
    public static Shader BrushShader
    {
        get
        {
            if (brushShader == null) brushShader = Resources.Load<Shader>("UV2SprayBrush");
            return brushShader;
        }
    }

    public static Shader DisplayShader
    {
        get
        {
            if (displayShader == null) displayShader = Resources.Load<Shader>("UV2SprayOverlay");
            return displayShader;
        }
    }

    public static bool ShadersSupported =>
        BrushShader != null && DisplayShader != null && BrushShader.isSupported && DisplayShader.isSupported;

    /// <summary>Clears cached validation failures, e.g. after fixing import settings.</summary>
    public static void RetryFailed()
    {
        failures.Clear();
        validatedMeshes.Clear();
    }

    internal static bool TryGetShared(MeshRenderer renderer, out UV2PaintTarget target) => shared.TryGetValue(renderer, out target);

    internal static bool Validate(Collider collider, out MeshRenderer renderer, out Mesh mesh, out string reason)
    {
        renderer = collider.GetComponent<MeshRenderer>();
        MeshCollider meshCollider = collider as MeshCollider;
        mesh = meshCollider != null ? meshCollider.sharedMesh : null;
        if (failures.TryGetValue(collider, out reason)) return false;
        MeshFilter filter = collider.GetComponent<MeshFilter>();
        if (meshCollider == null || meshCollider.convex || renderer == null || filter == null ||
            mesh == null || filter.sharedMesh != mesh)
            return Fail(collider, "Needs matching non-convex MeshCollider, MeshFilter and MeshRenderer on the same object.", out reason);
        if (!renderer.enabled || renderer.forceRenderingOff)
        {
            reason = "Source renderer is hidden.";
            return false;
        }
        // A batched renderer may have its UV2 repacked into a lightmap atlas at build time.
        if (renderer.isPartOfStaticBatch)
            return Fail(collider, "Disable only Batching Static on this target; UV2 overlay requires the original mesh UVs.", out reason);
        if (validatedMeshes.Contains(mesh)) return true;
        if (!mesh.isReadable)
            return Fail(collider, "Enable model Read/Write so UV2 can be validated.", out reason);
        Vector2[] uv = mesh.uv2;
        if (mesh.subMeshCount == 0 || uv.Length != mesh.vertexCount || mesh.normals.Length != mesh.vertexCount)
            return Fail(collider, "Missing UV2, triangles or normals. Enable Generate Lightmap UVs and import normals, then Apply.", out reason);
        for (int i = 0; i < uv.Length; i++)
            if (float.IsNaN(uv[i].x) || float.IsNaN(uv[i].y) || uv[i].x < 0f || uv[i].x > 1f || uv[i].y < 0f || uv[i].y > 1f)
                return Fail(collider, "UV2 must be finite and within 0-1.", out reason);
        for (int slot = 0; slot < mesh.subMeshCount; slot++)
        {
            if (mesh.GetTopology(slot) != MeshTopology.Triangles)
                return Fail(collider, "All submeshes must contain triangles.", out reason);
            int[] indices = mesh.GetTriangles(slot);
            for (int i = 0; i < indices.Length; i += 3)
            {
                Vector2 a = uv[indices[i + 1]] - uv[indices[i]], b = uv[indices[i + 2]] - uv[indices[i]];
                if (Mathf.Abs(a.x * b.y - a.y * b.x) < 1e-12f)
                    return Fail(collider, "UV2 contains zero-area triangles. Regenerate the lightmap UVs.", out reason);
            }
        }
        validatedMeshes.Add(mesh);
        return true;
    }

    private static bool Fail(Collider collider, string reason, out string result)
    {
        result = reason;
        failures[collider] = reason;
        Debug.LogWarning($"UV2 paint '{collider.name}': {reason}", collider);
        return false;
    }

    internal static UV2PaintTarget Create(MeshRenderer source, Mesh mesh, int resolution, float smoothness)
    {
        if (!ShadersSupported) return null;
        int size = Mathf.Clamp(resolution, 128, Mathf.Min(2048, SystemInfo.maxTextureSize));
        // Faint mist adds well under 1/255 per frame. In 8 bits, red rounds up while green rounds
        // to zero, so soft edges drift towards red. Half float keeps the premultiplied ratio.
        GraphicsFormat paintFormat = SystemInfo.IsFormatSupported(GraphicsFormat.R16G16B16A16_SFloat, GraphicsFormatUsage.Blend)
            ? GraphicsFormat.R16G16B16A16_SFloat : GraphicsFormat.R8G8B8A8_UNorm;
        GraphicsFormat coverageFormat = SystemInfo.IsFormatSupported(GraphicsFormat.R8_UNorm, GraphicsFormatUsage.Render)
            ? GraphicsFormat.R8_UNorm : GraphicsFormat.R8G8B8A8_UNorm;
        RenderTexture paint = CreateTexture($"UV2 paint: {source.name}", size, paintFormat, FilterMode.Bilinear);
        RenderTexture coverage = CreateTexture($"UV2 coverage: {source.name}", size, coverageFormat, FilterMode.Point);
        if (paint == null || coverage == null)
        {
            if (paint != null) Object.Destroy(paint);
            if (coverage != null) Object.Destroy(coverage);
            return null;
        }
        ClearTexture(paint);
        ClearTexture(coverage);
        if (coverageMaterial == null) coverageMaterial = new Material(BrushShader) { hideFlags = HideFlags.HideAndDontSave };
        Material display = new Material(DisplayShader) { hideFlags = HideFlags.HideAndDontSave };
        display.SetTexture("_PaintMap", paint);
        display.SetTexture("_CoverageMap", coverage);
        display.SetFloat("_Smoothness", smoothness);
        GameObject obj = new GameObject("UV2 spray overlay (runtime)") { hideFlags = HideFlags.DontSave, layer = source.gameObject.layer };
        obj.transform.SetParent(source.transform, false);
        obj.AddComponent<MeshFilter>().sharedMesh = mesh;
        MeshRenderer overlay = obj.AddComponent<MeshRenderer>();
        Material[] slots = new Material[mesh.subMeshCount];
        for (int i = 0; i < slots.Length; i++) slots[i] = display;
        overlay.sharedMaterials = slots;
        overlay.shadowCastingMode = ShadowCastingMode.Off;
        overlay.receiveShadows = true;
        overlay.lightProbeUsage = source.lightProbeUsage;
        overlay.reflectionProbeUsage = source.reflectionProbeUsage;
        overlay.probeAnchor = source.probeAnchor;
        overlay.renderingLayerMask = source.renderingLayerMask;
        UV2PaintTarget target = new UV2PaintTarget
        {
            source = source, mesh = mesh, paint = paint, coverage = coverage, display = display,
            overlayObject = obj, overlay = overlay,
            texelWorld = AverageTexelWorld(mesh, source.transform.localToWorldMatrix, size)
        };
        // Same rasterization as the brush, so covered texels are exactly the paintable ones.
        Draw(target, coverageMaterial, CoveragePass, coverage);
        SyncOverlay(target);
        shared.Add(source, target);
        return target;
    }

    internal static void Destroy(UV2PaintTarget target)
    {
        if (target.source != null && shared.TryGetValue(target.source, out UV2PaintTarget registered) && registered == target)
            shared.Remove(target.source);
        if (target.overlayObject != null) Object.Destroy(target.overlayObject);
        if (target.display != null) Object.Destroy(target.display);
        if (target.paint != null)
        {
            target.paint.Release();
            Object.Destroy(target.paint);
        }
        if (target.coverage != null)
        {
            target.coverage.Release();
            Object.Destroy(target.coverage);
        }
    }

    /// <summary>Rasterizes the target's real triangles into UV2 with the given brush pass.</summary>
    internal static void Draw(UV2PaintTarget target, Material material, int pass, RenderTexture destination = null)
    {
        if (target.source == null) return;
        RenderTexture rt = destination != null ? destination : target.paint;
        if (commands == null) commands = new CommandBuffer { name = "UV2 paint stamp" };
        commands.Clear();
        commands.SetRenderTarget(rt, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store);
        commands.SetViewport(new Rect(0, 0, rt.width, rt.height));
        for (int slot = 0; slot < target.mesh.subMeshCount; slot++)
            commands.DrawMesh(target.mesh, target.source.transform.localToWorldMatrix, material, slot, pass);
        RenderTexture previous = RenderTexture.active;
        try { Graphics.ExecuteCommandBuffer(commands); }
        finally { RenderTexture.active = previous; }
    }

    internal static void SyncOverlay(UV2PaintTarget target)
    {
        if (target.overlay == null) return;
        target.overlay.enabled = target.source != null && target.source.enabled && !target.source.forceRenderingOff;
        if (target.source == null) return;
        target.overlay.lightmapIndex = target.source.lightmapIndex;
        target.overlay.lightmapScaleOffset = target.source.lightmapScaleOffset;
    }

    /// <summary>Mean world-space width of one UV2 texel, from total world area over UV2 area.</summary>
    private static float AverageTexelWorld(Mesh mesh, Matrix4x4 localToWorld, int size)
    {
        Vector3[] vertices = mesh.vertices;
        Vector2[] uv = mesh.uv2;
        double worldArea = 0, uvArea = 0;
        for (int slot = 0; slot < mesh.subMeshCount; slot++)
        {
            int[] indices = mesh.GetTriangles(slot);
            for (int i = 0; i < indices.Length; i += 3)
            {
                int a = indices[i], b = indices[i + 1], c = indices[i + 2];
                Vector3 p0 = localToWorld.MultiplyPoint3x4(vertices[a]);
                worldArea += 0.5 * Vector3.Cross(localToWorld.MultiplyPoint3x4(vertices[b]) - p0,
                    localToWorld.MultiplyPoint3x4(vertices[c]) - p0).magnitude;
                Vector2 e1 = uv[b] - uv[a], e2 = uv[c] - uv[a];
                uvArea += 0.5 * Mathf.Abs(e1.x * e2.y - e1.y * e2.x);
            }
        }
        return uvArea > 0 ? (float)System.Math.Sqrt(worldArea / uvArea) / size : 0f;
    }

    private static RenderTexture CreateTexture(string name, int size, GraphicsFormat format, FilterMode filter)
    {
        RenderTexture texture = new RenderTexture(size, size, format, GraphicsFormat.None)
        {
            name = name,
            hideFlags = HideFlags.HideAndDontSave,
            wrapMode = TextureWrapMode.Clamp,
            filterMode = filter,
            useMipMap = false,
            antiAliasing = 1
        };
        if (texture.Create()) return texture;
        Object.Destroy(texture);
        return null;
    }

    internal static void ClearTexture(RenderTexture texture)
    {
        RenderTexture previous = RenderTexture.active;
        try
        {
            RenderTexture.active = texture;
            GL.Clear(false, true, Color.clear);
        }
        finally { RenderTexture.active = previous; }
    }
}
