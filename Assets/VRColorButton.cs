using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Modular behavior for UI color buttons.
/// Automatically tints its own sprite and notifies the VRUIManager when clicked.
/// </summary>
[RequireComponent(typeof(Button), typeof(Image))]
public class VRColorButton : MonoBehaviour
{
    [Header("Configuration")]
    public VRUIManager uiManager;
    public Color buttonColor = Color.white;

    private Button uiButton;
    private Image buttonImage;

    private void Start()
    {
        buttonImage = GetComponent<Image>();
        uiButton = GetComponent<Button>();

        // Automatically tint the button's image to visually match its functional color
        if (buttonImage != null)
        {
            buttonImage.color = buttonColor;
        }

        // Register the click event to send this button's color to the manager
        if (uiButton != null)
        {
            uiButton.onClick.AddListener(OnButtonClicked);
        }
    }

    private void OnButtonClicked()
    {
        if (uiManager != null)
        {
            uiManager.SetActiveColor(buttonColor);
        }
        else
        {
            Debug.LogWarning($"[VRColorButton] VRUIManager is missing on {gameObject.name}!");
        }
    }

    private void OnDestroy()
    {
        if (uiButton != null)
        {
            uiButton.onClick.RemoveListener(OnButtonClicked);
        }
    }
}