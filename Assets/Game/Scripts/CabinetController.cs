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

    [Header("Audio")]
    public AudioClip yankOpenClip;

    float currentAngle;
    PlayerController insidePlayer;
    bool wasConcealed;
    AudioSource cabinetAudio;

    public bool IsPlayerInside => insidePlayer != null;
    public Vector3 FrontStandPosition => transform.position + transform.forward * 1.05f;

    void Awake()
    {
        if (doorHinge == null) doorHinge = transform;
        UpdatePrompt();
    }

    void Update()
    {
        float target = isOpen ? openAngle : 0f;
        if (!Mathf.Approximately(currentAngle, target))
        {
            currentAngle = Mathf.MoveTowards(currentAngle, target, swingSpeed * Time.deltaTime);
            if (doorHinge != null)
                doorHinge.localRotation = Quaternion.Euler(0f, currentAngle, 0f);
        }

        PlayerController candidate = GameManager.Instance != null ? GameManager.Instance.player : null;
        bool playerInside = false;
        if (candidate != null && interiorTrigger != null && !candidate.IsDying)
        {
            // Fast planar distance pre-reject before matrix InverseTransformPoint on all 6 cabinets
            Vector3 diff = candidate.transform.position - transform.position;
            if (diff.x * diff.x + diff.z * diff.z <= 4.5f)
            {
                Vector3 localProbe = interiorTrigger.transform.InverseTransformPoint(candidate.transform.position + Vector3.up * 0.9f) - interiorTrigger.center;
                Vector3 half = interiorTrigger.size * 0.5f;
                playerInside = Mathf.Abs(localProbe.x) <= half.x
                            && Mathf.Abs(localProbe.y) <= half.y
                            && Mathf.Abs(localProbe.z) <= half.z;
            }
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
                insidePlayer.SetHidden(concealed, concealed ? this : null);
        }
    }

    public override string Prompt => isOpen ? "Close Cabinet" : "Open Cabinet";

    public override void Interact(PlayerController player)
    {
        isOpen = !isOpen;
        UpdatePrompt();
    }

    /// <summary>
    /// Called by SawRunnerAI when it sees the player enter/hide inside this cabinet (Granny-style).
    /// Immediately yanks the door open and removes player concealment.
    /// </summary>
    public void ForceOpenByChaser()
    {
        bool wasClosed = !isOpen;
        isOpen = true;
        UpdatePrompt();

        if (insidePlayer != null && wasConcealed)
        {
            wasConcealed = false;
            insidePlayer.SetHidden(false, null);
        }

        if (wasClosed && yankOpenClip != null)
        {
            if (cabinetAudio == null) cabinetAudio = GetComponent<AudioSource>();
            if (cabinetAudio == null) cabinetAudio = gameObject.AddComponent<AudioSource>();
            cabinetAudio.playOnAwake = false;
            cabinetAudio.loop = false;
            cabinetAudio.spatialBlend = 1f;
            cabinetAudio.rolloffMode = AudioRolloffMode.Logarithmic;
            cabinetAudio.minDistance = 2.0f;
            cabinetAudio.maxDistance = 22.0f;
            cabinetAudio.dopplerLevel = 0f;
            cabinetAudio.PlayOneShot(yankOpenClip, 0.95f);
        }
    }

    void UpdatePrompt()
    {
        prompt = isOpen ? "Close Cabinet" : "Open Cabinet";
    }

    void ClearInsidePlayer()
    {
        if (insidePlayer != null && wasConcealed)
            insidePlayer.SetHidden(false, null);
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
