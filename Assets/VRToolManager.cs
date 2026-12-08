using UnityEngine;

public class VRToolManager : MonoBehaviour
{
    [Header("Strumenti (Figli di RightControllerAnchor)")]
    [Tooltip("Trascina qui tutti gli strumenti. L'ordine definisce il ciclo.")]
    public GameObject[] tools;

    [Header("Input Cambio Strumento")]
    [Tooltip("Pulsante B del controller destro")]
    public OVRInput.Button switchButton = OVRInput.Button.Two;

    private int currentToolIndex = 0;

    void Start()
    {
        // Se l'array è vuoto, evita errori
        if (tools.Length == 0) return;

        ApplyToolState();
    }

    void Update()
    {
        if (tools.Length == 0) return;

        // Pressione istantanea del pulsante B
        if (OVRInput.GetDown(switchButton, OVRInput.Controller.RTouch))
        {
            // Aritmetica modulare per iterare ciclicamente l'array
            currentToolIndex = (currentToolIndex + 1) % tools.Length;
            ApplyToolState();
        }
    }

    void ApplyToolState()
    {
        // Disattiva tutti gli strumenti tranne quello corrispondente all'indice corrente
        for (int i = 0; i < tools.Length; i++)
        {
            if (tools[i] != null)
            {
                tools[i].SetActive(i == currentToolIndex);
            }
        }
    }
}