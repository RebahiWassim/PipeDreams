using UnityEngine;

/// <summary>
/// Final exit door. Remains locked until all 11 books are collected, then swings open on [E] to win.
/// </summary>
public class ExitDoor : Interactable
{
    public Transform hinge;
    public Light statusLight;
    public Renderer statusIndicatorRenderer;
    public bool isUnlocked;
    public bool isOpen;
    public float openAngle = 100f;
    public float openSpeed = 160f;

    float currentAngle;
    bool victoryTriggered;

    void Awake()
    {
        if (hinge == null) hinge = transform;
        ApplyVisualStatus();
    }

    void Update()
    {
        if (hinge == null) return;
        float target = isOpen ? openAngle : 0f;
        currentAngle = Mathf.MoveTowards(currentAngle, target, openSpeed * Time.deltaTime);
        hinge.localRotation = Quaternion.Euler(0f, currentAngle, 0f);

        if (isOpen && !victoryTriggered && Mathf.Abs(currentAngle) >= Mathf.Abs(openAngle) * 0.65f)
        {
            victoryTriggered = true;
            if (GameManager.Instance != null)
                GameManager.Instance.TriggerVictory();
        }
    }

    public override string Prompt
    {
        get
        {
            if (isOpen) return "Exit Open";
            if (!isUnlocked)
            {
                int count = GameManager.Instance != null ? GameManager.Instance.CollectedBooks : 0;
                return $"Locked — Need 11 Books ({count}/11)";
            }
            return "Open Exit Door";
        }
    }

    public override void Interact(PlayerController player)
    {
        if (!isUnlocked)
        {
            int remaining = GameManager.Instance != null ? Mathf.Max(0, 11 - GameManager.Instance.CollectedBooks) : 11;
            GameManager.Instance?.ShowToast($"Exit locked — collect {remaining} more book(s).");
            return;
        }

        if (!isOpen)
        {
            isOpen = true;
            GameManager.Instance?.ShowToast("Escaping Level 2...");
        }
    }

    public void SetUnlocked(bool unlocked)
    {
        isUnlocked = unlocked;
        ApplyVisualStatus();
    }

    public void ResetDoor(bool unlocked)
    {
        isUnlocked = unlocked;
        isOpen = false;
        victoryTriggered = false;
        currentAngle = 0f;
        if (hinge != null) hinge.localRotation = Quaternion.identity;
        ApplyVisualStatus();
    }

    void ApplyVisualStatus()
    {
        Color stateColor = isUnlocked ? new Color(0.18f, 0.95f, 0.35f) : new Color(0.95f, 0.16f, 0.14f);
        if (statusLight != null) statusLight.color = stateColor;
        if (statusIndicatorRenderer != null && statusIndicatorRenderer.sharedMaterial != null)
        {
            Material mat = statusIndicatorRenderer.material;
            mat.color = stateColor;
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", stateColor);
            if (mat.HasProperty("baseColorFactor")) mat.SetColor("baseColorFactor", stateColor);
            if (mat.HasProperty("_EmissionColor")) mat.SetColor("_EmissionColor", stateColor * 2.5f);
            if (mat.HasProperty("emissiveFactor")) mat.SetColor("emissiveFactor", stateColor * 2.5f);
        }
    }
}
