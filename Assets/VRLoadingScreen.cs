using TMPro;
using Unity.Jobs;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Head-locked loading screen shown when the app starts. The scene keeps rendering behind
/// it, so first-use work (Vulkan pipeline compilation, texture uploads) happens while the
/// player sees a steady "Loading..." instead of stutter. It fades out once frame times have
/// been stable for a while, or after Max Duration.
///
/// Created automatically after the first scene loads. To tune it, add this component to any
/// object in the scene; to turn it off, add it and disable the component.
/// </summary>
public sealed class VRLoadingScreen : MonoBehaviour
{
    [Header("Timing")]
    [Tooltip("Always show at least this long, in seconds.")]
    [Min(0f)] public float minDuration = 2f;
    [Tooltip("Never show longer than this, in seconds, even if frames are still uneven.")]
    [Min(0.5f)] public float maxDuration = 15f;
    [Tooltip("Consecutive smooth frames required before fading out (72 is about 1 s on Quest).")]
    [Min(1)] public int stableFrames = 72;
    [Tooltip("A frame counts as smooth when it takes at most this multiple of the display's frame time.")]
    [Range(1f, 2f)] public float stableFrameTolerance = 1.3f;
    [Min(0f)] public float fadeDuration = 0.5f;

    [Header("Look")]
    public Color curtainColor = Color.black;
    public string message = "Loading";
    public Color textColor = new Color(1f, 1f, 1f, 0.85f);
    [Tooltip("Distance of the text in front of the eyes, in metres (inside the 0.3 m curtain).")]
    [Range(0.1f, 0.28f)] public float textDistance = 0.25f;

    [Header("Optional")]
    [Tooltip("Pipeline states recorded on device; warmed up while the loading screen is shown.")]
    public GraphicsStateCollection warmupCollection;
    [Tooltip("Also show in Play Mode in the Editor (it is meant for device builds).")]
    public bool showInEditor;

    private const float CurtainRadius = 0.3f;
    private Camera eye;
    private GameObject curtain;
    private Material curtainMaterial;
    private TextMeshPro label;
    private float startTime;
    private float fadeStart = -1f;
    private int stableCount;
    private JobHandle warmup;
    private bool warming;
    // Only the auto-created object is ours to delete; a placed component removes just itself.
    private bool ownsObject;

    // Runs once, after the first scene's Awake/OnEnable and before its first frame.
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void CreateAtStartup()
    {
        // The automatic one is for device builds; place the component to preview in the Editor.
        if (Application.isEditor) return;
        // A component placed in the scene (enabled or disabled) takes over the settings.
        if (FindAnyObjectByType<VRLoadingScreen>(FindObjectsInactive.Include) != null) return;
        new GameObject("VR Loading Screen (runtime)").AddComponent<VRLoadingScreen>().ownsObject = true;
    }

    private void Finish()
    {
        if (ownsObject) Destroy(gameObject);
        else Destroy(this);
    }

    private void Awake()
    {
        if (Application.isEditor && !showInEditor)
        {
            Destroy(this);
            return;
        }
        startTime = Time.realtimeSinceStartup;
        if (warmupCollection != null)
        {
            warmup = warmupCollection.WarmUp(default(JobHandle));
            warming = true;
        }
        TryAttach();
    }

    private void Update()
    {
        float now = Time.realtimeSinceStartup;
        float elapsed = now - startTime;
        // The XR camera may appear a frame late; keep looking until it does.
        if (curtain == null && !TryAttach())
        {
            if (elapsed > maxDuration) Finish();
            return;
        }
        if (fadeStart < 0f)
        {
            float frameBudget = 1f / DisplayRate();
            stableCount = Time.unscaledDeltaTime <= frameBudget * stableFrameTolerance ? stableCount + 1 : 0;
            bool warmedUp = !warming || warmup.IsCompleted;
            if (elapsed >= maxDuration || (elapsed >= minDuration && stableCount >= stableFrames && warmedUp))
                fadeStart = now;
            label.text = message + new string('.', 1 + (int)(elapsed * 2f) % 3);
            return;
        }
        float t = fadeDuration > 0f ? (now - fadeStart) / fadeDuration : 1f;
        SetOpacity(1f - t);
        if (t >= 1f) Finish();
    }

    private bool TryAttach()
    {
        eye = Camera.main;
        if (eye == null)
            foreach (Camera candidate in FindObjectsByType<Camera>(FindObjectsSortMode.None))
                if (candidate.isActiveAndEnabled && candidate.stereoTargetEye != StereoTargetEyeMask.None)
                {
                    eye = candidate;
                    break;
                }
        if (eye == null) return false;
        int layer = VisibleLayer(eye);

        // Inside-out sphere around the eyes: covers every direction, whatever the head does.
        curtain = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        curtain.name = "Loading curtain";
        curtain.layer = layer;
        DestroyImmediate(curtain.GetComponent<Collider>());
        curtain.transform.SetParent(eye.transform, false);
        curtain.transform.localScale = Vector3.one * (CurtainRadius * 2f);
        curtainMaterial = new Material(Resources.Load<Shader>("VRLoadingCurtain")) { hideFlags = HideFlags.HideAndDontSave };
        MeshRenderer renderer = curtain.GetComponent<MeshRenderer>();
        renderer.sharedMaterial = curtainMaterial;
        renderer.shadowCastingMode = ShadowCastingMode.Off;
        renderer.receiveShadows = false;

        GameObject text = new GameObject("Loading text") { layer = layer };
        text.transform.SetParent(curtain.transform.parent, false);
        text.transform.localPosition = new Vector3(0f, 0f, textDistance);
        label = text.AddComponent<TextMeshPro>();
        label.fontSize = 0.25f;
        label.alignment = TextAlignmentOptions.Center;
        label.textWrappingMode = TextWrappingModes.NoWrap;
        label.rectTransform.sizeDelta = new Vector2(0.4f, 0.08f);
        label.text = message;
        // Draw on top of the curtain, which itself ignores depth.
        Material textMaterial = label.fontMaterial;
        textMaterial.SetFloat("_ZTestMode", (float)CompareFunction.Always);
        textMaterial.renderQueue = (int)RenderQueue.Overlay + 1;
        SetOpacity(1f);
        return true;
    }

    private static int VisibleLayer(Camera camera)
    {
        if ((camera.cullingMask & 1) != 0) return 0;
        for (int i = 0; i < 32; i++)
            if ((camera.cullingMask & (1 << i)) != 0) return i;
        return 0;
    }

    private static float DisplayRate()
    {
        float rate = OVRPlugin.systemDisplayFrequency;
        return rate > 1f ? rate : 72f;
    }

    private void SetOpacity(float opacity)
    {
        opacity = Mathf.Clamp01(opacity);
        if (curtainMaterial != null)
            curtainMaterial.SetColor("_Color", new Color(curtainColor.r, curtainColor.g, curtainColor.b, curtainColor.a * opacity));
        if (label != null) label.color = new Color(textColor.r, textColor.g, textColor.b, textColor.a * opacity);
    }

    private void OnDestroy()
    {
        if (curtain != null) Destroy(curtain);
        if (label != null) Destroy(label.gameObject);
        if (curtainMaterial != null) Destroy(curtainMaterial);
    }
}
