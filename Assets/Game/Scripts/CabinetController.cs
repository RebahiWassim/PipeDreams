using UnityEngine;

/// <summary>
/// Hiding cabinet with an outward-swinging hinged door that the player can open and close with [E].
/// Conceals the player when they are inside the cabinet bounds and the door is closed.
/// </summary>
public class CabinetController : Interactable
{
    public Transform doorHinge;
    public BoxCollider interiorTrigger;
    public bool isOpen;
    public float openAngle = -105f;
    public float swingSpeed = 280f;

    float currentAngle;
    PlayerController insidePlayer;
    bool wasConcealed;

    void Awake()
    {
        if (doorHinge == null) doorHinge = transform;
        UpdatePrompt();
    }

    void Update()
    {
        float target = isOpen ? openAngle : 0f;
        currentAngle = Mathf.MoveTowards(currentAngle, target, swingSpeed * Time.deltaTime);
        if (doorHinge != null)
            doorHinge.localRotation = Quaternion.Euler(0f, currentAngle, 0f);

        PlayerController candidate = GameManager.Instance != null ? GameManager.Instance.player : null;
        bool playerInside = false;
        if (candidate != null && interiorTrigger != null && !candidate.IsDying)
        {
            Vector3 localProbe = interiorTrigger.transform.InverseTransformPoint(candidate.transform.position + Vector3.up * 0.9f) - interiorTrigger.center;
            Vector3 half = interiorTrigger.size * 0.5f;
            playerInside = Mathf.Abs(localProbe.x) <= half.x
                        && Mathf.Abs(localProbe.y) <= half.y
                        && Mathf.Abs(localProbe.z) <= half.z;
        }

        if (playerInside)
        {
            insidePlayer = candidate;
        }
        else if (insidePlayer != null)
        {
            ClearInsidePlayer();
            return;
        }

        bool concealed = insidePlayer != null && !isOpen && Mathf.Abs(currentAngle) < 15f;
        if (concealed != wasConcealed)
        {
            wasConcealed = concealed;
            if (insidePlayer != null)
                insidePlayer.SetHidden(concealed);
        }
    }

    public override string Prompt => isOpen ? "Close Cabinet" : "Open Cabinet";

    public override void Interact(PlayerController player)
    {
        isOpen = !isOpen;
        UpdatePrompt();
    }

    void UpdatePrompt()
    {
        prompt = isOpen ? "Close Cabinet" : "Open Cabinet";
    }

    void ClearInsidePlayer()
    {
        if (insidePlayer != null && wasConcealed)
            insidePlayer.SetHidden(false);
        insidePlayer = null;
        wasConcealed = false;
    }

    public void ResetCabinet()
    {
        isOpen = false;
        currentAngle = 0f;
        if (doorHinge != null)
            doorHinge.localRotation = Quaternion.identity;
        ClearInsidePlayer();
        UpdatePrompt();
    }
}
