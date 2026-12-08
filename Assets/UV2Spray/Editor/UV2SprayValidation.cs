using System;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>Run via Tools/Lab VR/Validate UV2 Spray, or -executeMethod UV2SprayValidation.Run.</summary>
public static class UV2SprayValidation
{
    [MenuItem("Tools/Lab VR/Validate UV2 Spray")]
    public static void Run()
    {
        string report;
        try
        {
            Shader brush = Resources.Load<Shader>("UV2SprayBrush");
            Shader overlay = Resources.Load<Shader>("UV2SprayOverlay");
            CheckShader(brush);
            CheckShader(overlay);
            CheckBrush(brush);
            string roof = CheckRoof();
            report = "PASS: C# imported; brush and overlay shader variants compiled; GPU UV2 orientation, " +
                "premultiplied accumulation, world transform, backface and hit-plane rejection checked.\n" + roof;
            Debug.Log(report);
        }
        catch (Exception exception)
        {
            report = "FAIL: " + exception;
            Debug.LogError(report);
            Directory.CreateDirectory("Temp");
            File.WriteAllText("Temp/UV2SprayValidation.txt", report);
            if (Application.isBatchMode) EditorApplication.Exit(1);
            throw;
        }
        Directory.CreateDirectory("Temp");
        File.WriteAllText("Temp/UV2SprayValidation.txt", report);
    }

    private static void CheckShader(Shader shader)
    {
        Require(shader != null && shader.isSupported, "Missing/unsupported shader.");
        Material material = new Material(shader);
        try
        {
            ShaderUtil.CompilePass(material, 0, true);
            if (shader.name.EndsWith("Overlay"))
            {
                material.EnableKeyword("LIGHTMAP_ON");
                material.EnableKeyword("DIRLIGHTMAP_COMBINED");
                material.EnableKeyword("_MAIN_LIGHT_SHADOWS_CASCADE");
                material.EnableKeyword("_ADDITIONAL_LIGHTS");
                ShaderUtil.CompilePass(material, 0, true);
                material.EnableKeyword("_CLUSTER_LIGHT_LOOP");
                ShaderUtil.CompilePass(material, 0, true);
                material.EnableKeyword("_SPRAY_DEBUG_LINE");
                ShaderUtil.CompilePass(material, 0, true);
            }
            foreach (var message in ShaderUtil.GetShaderMessages(shader))
                Require(message.severity != UnityEditor.Rendering.ShaderCompilerMessageSeverity.Error,
                    shader.name + ": " + message.message);
        }
        finally { UnityEngine.Object.DestroyImmediate(material); }
    }

    private static void CheckBrush(Shader shader)
    {
        // UV0 is deliberately collapsed, matching the Synty palette problem. UV2 has two
        // separate islands. Both represent adjacent halves of one physical plane.
        Mesh mesh = new Mesh { name = "UV2 spray validation split plane" };
        mesh.vertices = new[] {
            new Vector3(-0.5f,-0.5f,0), new Vector3(0,-0.5f,0), new Vector3(0,0.5f,0), new Vector3(-0.5f,0.5f,0),
            new Vector3(0,-0.5f,0), new Vector3(0.5f,-0.5f,0), new Vector3(0.5f,0.5f,0), new Vector3(0,0.5f,0) };
        mesh.normals = new[] {Vector3.back, Vector3.back, Vector3.back, Vector3.back, Vector3.back, Vector3.back, Vector3.back, Vector3.back};
        mesh.uv = new Vector2[8];
        mesh.uv2 = new[] {
            new Vector2(0.05f,0.05f), new Vector2(0.45f,0.05f), new Vector2(0.45f,0.95f), new Vector2(0.05f,0.95f),
            new Vector2(0.55f,0.05f), new Vector2(0.95f,0.05f), new Vector2(0.95f,0.95f), new Vector2(0.55f,0.95f) };
        mesh.triangles = new[] {0,2,1,0,3,2,4,6,5,4,7,6};
        RenderTexture rt = new RenderTexture(128, 128, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
        Material material = new Material(shader);
        CommandBuffer commands = new CommandBuffer();
        Texture2D cpu = new Texture2D(128, 128, TextureFormat.RGBA32, false, true);
        RenderTexture previous = RenderTexture.active;
        try
        {
            Require(rt.Create(), "RenderTexture allocation failed.");
            Vector3 shift = new Vector3(2, 3, 4);
            material.SetColor("_BrushColor", Color.red);
            material.SetVector("_Nozzle", shift + new Vector3(0, 0.2f, -0.25f));
            material.SetVector("_Direction", Vector3.forward);
            material.SetVector("_HitPoint", shift + new Vector3(0, 0.2f, 0));
            material.SetVector("_HitNormal", Vector3.back);
            material.SetFloat("_SurfaceDepth", 0.03f);
            material.SetFloat("_MaxDistance", 1.5f);
            material.SetFloat("_Spread", 0.2f);
            material.SetFloat("_Flow", 1f);
            material.SetFloat("_ReferenceDistance", 0.25f);
            material.SetFloat("_Grain", 0f);
            material.SetFloat("_DropletSpread", 1f);
            material.SetFloat("_DropletSize", 0.002f);
            material.SetFloat("_DropletOpacity", 0.5f);
            material.SetFloat("_Overspray", 0f);
            commands.SetRenderTarget(rt);
            commands.ClearRenderTarget(false, true, Color.clear);
            commands.DrawMesh(mesh, Matrix4x4.TRS(shift, Quaternion.identity, Vector3.one), material, 0, 0);
            Graphics.ExecuteCommandBuffer(commands);
            Read(rt, cpu);
            Color left = cpu.GetPixel(56, 87), right = cpu.GetPixel(71, 87);
            Require(left.a > 0.15f && right.a > 0.15f, "Brush did not cross the UV2 seam or world transform/UV orientation is wrong.");
            Require(cpu.GetPixel(56, 40).a < 0.01f, "UV2 brush vertically inverted.");
            Require(cpu.GetPixel(64, 87).a < 0.01f, "Brush wrote into the empty UV island gap.");
            Require(Mathf.Abs(left.r - left.a) < 0.01f && left.g < 0.01f, "Paint is not premultiplied RGBA.");
            commands.Clear();
            commands.SetRenderTarget(rt, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store);
            commands.DrawMesh(mesh, Matrix4x4.TRS(shift, Quaternion.identity, Vector3.one), material, 0, 0);
            Graphics.ExecuteCommandBuffer(commands);
            Read(rt, cpu);
            Require(cpu.GetPixel(56, 87).a > left.a + 0.05f, "Repeated spray did not accumulate.");
            material.SetVector("_HitPoint", shift + Vector3.forward);
            DrawClear(commands, mesh, material, rt, shift);
            Read(rt, cpu);
            Require(MaxAlpha(cpu) < 0.01f, "Hit-plane rejection failed.");
            material.SetVector("_HitPoint", shift);
            material.SetVector("_Direction", Vector3.back);
            material.SetVector("_Nozzle", shift + new Vector3(0, 0, 0.25f));
            DrawClear(commands, mesh, material, rt, shift);
            Read(rt, cpu);
            Require(MaxAlpha(cpu) < 0.01f, "Backface rejection failed.");
        }
        finally
        {
            RenderTexture.active = previous;
            commands.Release();
            rt.Release();
            UnityEngine.Object.DestroyImmediate(rt);
            UnityEngine.Object.DestroyImmediate(cpu);
            UnityEngine.Object.DestroyImmediate(material);
            UnityEngine.Object.DestroyImmediate(mesh);
        }
    }

    private static void DrawClear(CommandBuffer commands, Mesh mesh, Material material, RenderTexture rt, Vector3 shift)
    {
        commands.Clear();
        commands.SetRenderTarget(rt);
        commands.ClearRenderTarget(false, true, Color.clear);
        commands.DrawMesh(mesh, Matrix4x4.TRS(shift, Quaternion.identity, Vector3.one), material, 0, 0);
        Graphics.ExecuteCommandBuffer(commands);
    }

    private static void Read(RenderTexture rt, Texture2D cpu)
    {
        RenderTexture.active = rt;
        cpu.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0);
        cpu.Apply();
    }

    private static float MaxAlpha(Texture2D cpu)
    {
        float alpha = 0;
        foreach (Color pixel in cpu.GetPixels()) alpha = Mathf.Max(alpha, pixel.a);
        return alpha;
    }

    private static string CheckRoof()
    {
        Mesh mesh = AssetDatabase.LoadAssetAtPath<Mesh>("Assets/Synty/PolygonCity/Models/SM_Bld_Roof_Access_01.fbx");
        Require(mesh != null && mesh.isReadable, "Roof mesh missing or Read/Write disabled.");
        Vector2[] uv = mesh.uv2;
        Require(uv.Length == mesh.vertexCount, "Roof has no generated UV2.");
        foreach (Vector2 point in uv)
            Require(point.x >= 0 && point.x <= 1 && point.y >= 0 && point.y <= 1, "Roof UV2 outside 0-1.");
        int degenerate = 0;
        int[] indices = mesh.triangles;
        for (int i = 0; i < indices.Length; i += 3)
        {
            Vector2 a = uv[indices[i + 1]] - uv[indices[i]], b = uv[indices[i + 2]] - uv[indices[i]];
            if (Mathf.Abs(a.x * b.y - a.y * b.x) < 1e-12f) degenerate++;
        }
        Require(degenerate == 0, "Roof UV2 contains degenerate triangles: " + degenerate);
        return $"Roof imported UV2: {mesh.vertexCount} vertices, {indices.Length / 3} triangles, zero degenerate UV2 triangles.";
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
