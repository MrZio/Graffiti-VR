using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Central manager for the World Space UI.
/// Bridges UI interactions to the physical painting tools.
/// </summary>
public class VRUIManager : MonoBehaviour
{
    [Header("Tool References")]
    [Tooltip("Reference to the Spray Can script")]
    public SimpleSprayPainter sprayPainter;

    [Tooltip("Reference to the Paint Roller script")]
    public UV2RollerPainter rollerPainter;

    [Tooltip("Reference to the Marker/Eraser script")]
    public VRStrokePainter strokePainter;

    [Tooltip("UV2 spray can (optional)")]
    public UV2SprayPainter uv2SprayPainter;

    [Tooltip("UV2 marker (optional). UV2 erasers ignore colour and need no reference.")]
    public UV2StrokePainter uv2StrokePainter;

    [Tooltip("UV2 paint roller (optional). Keeps the roller's own opacity.")]
    public UV2RollerPainter uv2RollerPainter;

    [Header("UI Feedback")]
    [Tooltip("An optional UI image that changes color to show the active selection")]
    public Image activeColorIndicator;

    /// <summary>
    /// Updates the paint color of the tool currently in use only. VRToolManager hides the
    /// tools that are not selected, so a tool counts as current when it is active and enabled.
    /// </summary>
    /// <param name="newColor">The requested color from the UI button</param>
    public void SetActiveColor(Color newColor)
    {
        if (IsCurrent(sprayPainter)) sprayPainter.color = newColor;
        if (IsCurrent(strokePainter)) strokePainter.paintColor = newColor;
        if (IsCurrent(uv2SprayPainter)) uv2SprayPainter.color = newColor;
        if (IsCurrent(uv2StrokePainter)) uv2StrokePainter.paintColor = newColor;
        // Rollers keep their own opacity (it sets how fast a coat builds up).
        foreach (UV2RollerPainter roller in new[] { rollerPainter, uv2RollerPainter })
            if (IsCurrent(roller))
                roller.paintColor = new Color(newColor.r, newColor.g, newColor.b, roller.paintColor.a);

        if (activeColorIndicator != null)
        {
            activeColorIndicator.color = newColor;
        }

        Debug.Log($"[VRUIManager] Current tool color updated to: {newColor}");
    }

    private static bool IsCurrent(Behaviour tool) => tool != null && tool.isActiveAndEnabled;

    // After switching tools, show the new tool's own colour in the indicator.
    private void LateUpdate()
    {
        if (activeColorIndicator == null) return;
        Color? current = CurrentToolColor();
        if (current.HasValue) activeColorIndicator.color = new Color(current.Value.r, current.Value.g, current.Value.b, 1f);
    }

    private Color? CurrentToolColor()
    {
        if (IsCurrent(uv2SprayPainter)) return uv2SprayPainter.color;
        if (IsCurrent(uv2StrokePainter) && uv2StrokePainter.mode != UV2StrokePainter.ToolMode.Eraser) return uv2StrokePainter.paintColor;
        if (IsCurrent(uv2RollerPainter)) return uv2RollerPainter.paintColor;
        if (IsCurrent(rollerPainter)) return rollerPainter.paintColor;
        if (IsCurrent(sprayPainter)) return sprayPainter.color;
        if (IsCurrent(strokePainter)) return strokePainter.paintColor;
        return null;
    }
}