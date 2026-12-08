using UnityEngine;

/// <summary>
/// Shows a tool's paint colour on part of its model (roller cylinder, spray can). Synty
/// palette materials take their colour from a texture and ignore a base colour, so the
/// renderer gets its own runtime material. With keepPattern, the UV2ToolTint shader keeps
/// the original texture's light/dark pattern in the paint colour; otherwise a plain URP Lit
/// colour is used. Restore() puts the original materials back.
/// </summary>
public sealed class UV2ToolTint
{
    private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
    private static readonly int BaseMapId = Shader.PropertyToID("_BaseMap");
    private static readonly int SmoothnessId = Shader.PropertyToID("_Smoothness");
    private static readonly int TintStrengthId = Shader.PropertyToID("_TintStrength");
    private static readonly string[] TextureProperties = { "_Albedo_Map", "_BaseMap", "_MainTex" };
    private Renderer target;
    private Material material;
    private Material[] originals;
    private bool patterned;

    /// <summary>Call every frame (or on change); cheap when nothing changed.</summary>
    /// <param name="keepPattern">Keep the original texture's pattern, tinted to the colour.</param>
    /// <param name="strength">With keepPattern: 0 = original look, 1 = fully paint-coloured.</param>
    /// <param name="slots">Material slots to tint; null or empty = all slots.</param>
    public void Apply(Renderer renderer, Color color, float smoothness, bool keepPattern = false, float strength = 1f, int[] slots = null)
    {
        if (renderer != target || (originals != null && keepPattern != patterned)) Restore();
        if (renderer == null) return;
        if (originals == null)
        {
            Material[] current = renderer.sharedMaterials;
            int first = slots != null && slots.Length > 0 ? slots[0] : 0;
            Material source = first >= 0 && first < current.Length ? current[first] : renderer.sharedMaterial;
            Vector2 scale = Vector2.one, offset = Vector2.zero;
            Texture texture = keepPattern ? FindTexture(source, out scale, out offset) : null;
            // Without a texture there is no pattern to keep; fall back to a plain colour.
            Shader shader = texture != null ? Resources.Load<Shader>("UV2ToolTint") : Shader.Find("Universal Render Pipeline/Lit");
            if (shader == null || !shader.isSupported) return;
            if (material != null) Object.Destroy(material);
            material = new Material(shader) { name = "Tool paint tint (runtime)", hideFlags = HideFlags.HideAndDontSave };
            if (texture != null)
            {
                material.SetTexture(BaseMapId, texture);
                material.SetTextureScale(BaseMapId, scale);
                material.SetTextureOffset(BaseMapId, offset);
            }
            patterned = keepPattern;
            target = renderer;
            originals = current;
            Material[] tinted = (Material[])current.Clone();
            bool all = slots == null || slots.Length == 0;
            for (int i = 0; i < tinted.Length; i++)
                if (all || System.Array.IndexOf(slots, i) >= 0) tinted[i] = material;
            renderer.sharedMaterials = tinted;
        }
        // Opaque: the model shows the hue; paint alpha is per-frame opacity, not transparency.
        Color shown = new Color(color.r, color.g, color.b, 1f);
        if (material.GetColor(BaseColorId) != shown) material.SetColor(BaseColorId, shown);
        if (material.GetFloat(SmoothnessId) != smoothness) material.SetFloat(SmoothnessId, smoothness);
        if (material.HasProperty(TintStrengthId) && material.GetFloat(TintStrengthId) != strength)
            material.SetFloat(TintStrengthId, strength);
    }

    private static Texture FindTexture(Material source, out Vector2 scale, out Vector2 offset)
    {
        scale = Vector2.one;
        offset = Vector2.zero;
        if (source == null) return null;
        foreach (string property in TextureProperties)
        {
            if (!source.HasTexture(property) || source.GetTexture(property) == null) continue;
            scale = source.GetTextureScale(property);
            offset = source.GetTextureOffset(property);
            return source.GetTexture(property);
        }
        return null;
    }

    public void Restore()
    {
        if (target != null && originals != null) target.sharedMaterials = originals;
        target = null;
        originals = null;
    }

    public void Dispose()
    {
        Restore();
        if (material != null) Object.Destroy(material);
        material = null;
    }
}
