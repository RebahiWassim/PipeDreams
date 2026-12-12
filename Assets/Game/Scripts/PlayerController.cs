using System.Collections;
using UnityEngine;

/// <summary>
/// First-person player controller with walk/sprint/crouch, flashlight, [E] interaction,
/// hiding state support for cabinets, and jumpscare death sequence.
/// </summary>
[RequireComponent(typeof(CharacterController))]
public class PlayerController : MonoBehaviour
{
    public Camera playerCamera;
    public Light flashlight;

    [Header("Movement")]
    public float walkSpeed = 3.1f;
    public float sprintSpeed = 5.2f;
    public float crouchSpeed = 1.5f;
    public float exhaustedSpeed = 2.1f;
    public float jumpForce = 5.2f;

    [Header("Stamina")]
    public float maxStamina = 100f;
    public float stamina = 100f;
    public float staminaDrain = 22f;
    public float staminaRecover = 16f;
    public float exhaustedRecover = 10f;
    public float exhaustedRecoverThreshold = 25f;

    [Header("Flashlight")]
    public float maxFlashlightBattery = 100f;
    public float flashlightBattery = 100f;
    public float batteryDrainPerSec = 0.65f;
    public float batteryRechargePerSec = 3.5f;
    public bool flashlightOn = true;

    [Header("Interaction")]
    public float interactRange = 3.2f;

    [Header("Audio")]
    public AudioSource footstepSource;
    public AudioClip[] footstepClips = new AudioClip[0];
    public float walkStepInterval = 0.48f;
    public float sprintStepInterval = 0.31f;
    public float crouchStepInterval = 0.68f;
    public float walkStepVolume = 0.45f;
    public float sprintStepVolume = 0.68f;
    public float crouchStepVolume = 0.20f;

    CharacterController cc;
    readonly RaycastHit[] sphereHitBuffer = new RaycastHit[32];
    readonly Collider[] overlapBuffer = new Collider[48];
    int interactionMask;
    string lastRawPrompt;
    string cachedFormattedPrompt = "";
    float pitch;
    float verticalSpeed;
    float bobTime;
    float stepTimer;
    int lastStepIndex = -1;
    float baseFlashlightIntensity = 5.5f;
    bool crouching;
    bool hidden;
    CabinetController currentCabinet;
    bool sprinting;
    bool isExhausted;
    bool isDying;
    Coroutine deathRoutine;

    public bool IsHidden => hidden;
    public CabinetController CurrentCabinet => currentCabinet;
    public bool IsSprinting => sprinting;
    public bool IsDying => isDying;
    public float Stamina01 => Mathf.Clamp01(stamina / Mathf.Max(1f, maxStamina));
    public float Battery01 => Mathf.Clamp01(flashlightBattery / Mathf.Max(1f, maxFlashlightBattery));
    public float Yaw => transform.eulerAngles.y;

    void Awake()
    {
        cc = GetComponent<CharacterController>();
        interactionMask = ~LayerMask.GetMask("Player", "Ignore Raycast");
        if (playerCamera == null) playerCamera = GetComponentInChildren<Camera>(true);
        if (flashlight != null) baseFlashlightIntensity = flashlight.intensity;
        if (footstepSource == null) footstepSource = GetComponent<AudioSource>();
        if (footstepSource == null) footstepSource = gameObject.AddComponent<AudioSource>();
        footstepSource.playOnAwake = false;
        footstepSource.loop = false;
        footstepSource.spatialBlend = 0f;
    }

    void Update()
    {
        GameManager gm = GameManager.Instance;
        if (gm == null || !gm.IsPlaying || isDying) return;

        if (Cursor.lockState != CursorLockMode.Locked)
        {
            if (Input.GetMouseButtonDown(0))
            {
                Cursor.lockState = CursorLockMode.Locked;
                Cursor.visible = false;
            }
            return;
        }

        HandleMouseLook(gm);
        HandleMovement();
        HandleFlashlight();
        HandleInteraction(gm);
    }

    void HandleMouseLook(GameManager gm)
    {
        float sens = gm.mouseSensitivity;
        float mx = Input.GetAxis("Mouse X") * sens;
        float my = Input.GetAxis("Mouse Y") * sens * (gm.invertY ? -1f : 1f);

        transform.Rotate(0f, mx, 0f);
        pitch = Mathf.Clamp(pitch - my, -80f, 75f);

        if (playerCamera != null)
        {
            playerCamera.fieldOfView = Mathf.Lerp(playerCamera.fieldOfView, gm.playerFov, Time.deltaTime * 10f);
        }
    }

    void HandleMovement()
    {
        bool crouchInput = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.C);
        if (!crouchInput && crouching)
        {
            if (Physics.Raycast(transform.position + Vector3.up * 1.0f, Vector3.up, 0.85f, interactionMask, QueryTriggerInteraction.Ignore))
                crouchInput = true;
        }
        crouching = crouchInput;

        float h = Input.GetAxisRaw("Horizontal");
        float v = Input.GetAxisRaw("Vertical");
        Vector3 move = transform.right * h + transform.forward * v;
        if (move.sqrMagnitude > 1f) move.Normalize();
        bool moving = move.sqrMagnitude > 0.02f;

        bool wantSprint = (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift)) && v > 0.1f && !crouching;
        if (wantSprint && moving && !isExhausted)
        {
            stamina = Mathf.Max(0f, stamina - staminaDrain * Time.deltaTime);
            if (stamina <= 0f) isExhausted = true;
        }
        else
        {
            float rec = isExhausted ? exhaustedRecover : staminaRecover;
            if (!moving) rec *= 1.35f;
            stamina = Mathf.Min(maxStamina, stamina + rec * Time.deltaTime);
            if (isExhausted && stamina >= exhaustedRecoverThreshold) isExhausted = false;
        }

        sprinting = wantSprint && moving && !isExhausted;
        float speed = crouching ? crouchSpeed : (sprinting ? sprintSpeed : (isExhausted ? exhaustedSpeed : walkSpeed));

        if (cc != null && cc.enabled)
        {
            bool grounded = cc.isGrounded;
            if (grounded && verticalSpeed < 0f) verticalSpeed = -1.5f;
            if (grounded && !crouching && Input.GetKeyDown(KeyCode.Space))
                verticalSpeed = jumpForce;

            verticalSpeed += Physics.gravity.y * Time.deltaTime;
            cc.Move((move * speed + Vector3.up * verticalSpeed) * Time.deltaTime);

            float targetHeight = crouching ? 1.15f : 1.8f;
            cc.height = Mathf.Lerp(cc.height, targetHeight, Time.deltaTime * 10f);
            cc.center = new Vector3(0f, cc.height * 0.5f, 0f);
        }

        if (playerCamera != null)
        {
            Vector3 lp = playerCamera.transform.localPosition;
            float targetY = crouching ? 0.92f : 1.56f;
            lp.y = Mathf.Lerp(lp.y, targetY, Time.deltaTime * 10f);

            if (cc != null && cc.isGrounded && moving)
            {
                bobTime += Time.deltaTime * speed * (sprinting ? 2.5f : 1.9f);
                lp.y += Mathf.Sin(bobTime) * (sprinting ? 0.022f : 0.012f);
                lp.x = Mathf.Cos(bobTime * 0.5f) * (sprinting ? 0.014f : 0.007f);
            }
            else
            {
                lp.x = Mathf.Lerp(lp.x, 0f, Time.deltaTime * 8f);
            }

            playerCamera.transform.localPosition = lp;
            playerCamera.transform.localRotation = Quaternion.Euler(pitch, 0f, -h * (sprinting ? 1.8f : 0.9f));
        }

        HandleFootsteps(cc != null && cc.isGrounded && moving);
    }

    void HandleFootsteps(bool groundedMoving)
    {
        if (!groundedMoving)
        {
            stepTimer = Mathf.Min(stepTimer, 0.14f);
            return;
        }

        stepTimer -= Time.deltaTime;
        if (stepTimer > 0f) return;

        stepTimer = crouching ? crouchStepInterval : (sprinting ? sprintStepInterval : walkStepInterval);
        if (footstepSource == null || footstepClips == null || footstepClips.Length == 0) return;

        int idx = Random.Range(0, footstepClips.Length);
        if (footstepClips.Length > 1 && idx == lastStepIndex)
            idx = (idx + 1) % footstepClips.Length;
        lastStepIndex = idx;

        AudioClip clip = footstepClips[idx];
        if (clip == null) return;

        float vol = crouching ? crouchStepVolume : (sprinting ? sprintStepVolume : walkStepVolume);
        footstepSource.pitch = Random.Range(0.96f, 1.05f) * (sprinting ? 1.05f : (crouching ? 0.98f : 1.0f));
        footstepSource.PlayOneShot(clip, vol);
    }

    void HandleFlashlight()
    {
        if (Input.GetKeyDown(KeyCode.F))
        {
            if (flashlightBattery > 2f || flashlightOn)
                flashlightOn = !flashlightOn;
        }

        if (flashlightOn && flashlightBattery > 0f)
        {
            flashlightBattery = Mathf.Max(0f, flashlightBattery - batteryDrainPerSec * Time.deltaTime);
            if (flashlightBattery <= 0f) flashlightOn = false;
        }
        else if (!flashlightOn && flashlightBattery < maxFlashlightBattery)
        {
            flashlightBattery = Mathf.Min(maxFlashlightBattery, flashlightBattery + batteryRechargePerSec * Time.deltaTime);
        }

        if (flashlight != null)
        {
            flashlight.enabled = flashlightOn && flashlightBattery > 0f;
            if (flashlight.enabled)
            {
                float flicker = flashlightBattery < 18f ? Random.Range(0.55f, 1.0f) : 1.0f;
                flashlight.intensity = baseFlashlightIntensity * flicker;
            }
            if (playerCamera != null)
                flashlight.transform.rotation = Quaternion.Slerp(flashlight.transform.rotation, playerCamera.transform.rotation, Time.deltaTime * 16f);
        }
    }

    void HandleInteraction(GameManager gm)
    {
        Interactable target = null;
        if (playerCamera != null)
        {
            Vector3 origin = playerCamera.transform.position;
            Vector3 dir = playerCamera.transform.forward;

            if (Physics.Raycast(origin, dir, out RaycastHit hit, interactRange, interactionMask, QueryTriggerInteraction.Ignore))
                target = hit.collider.GetComponent<Interactable>() ?? hit.collider.GetComponentInParent<Interactable>();

            if (target == null)
            {
                int hitCount = Physics.SphereCastNonAlloc(origin, 0.32f, dir, sphereHitBuffer, interactRange, interactionMask, QueryTriggerInteraction.Ignore);
                float bestDist = float.MaxValue;
                for (int i = 0; i < hitCount; i++)
                {
                    Collider col = sphereHitBuffer[i].collider;
                    if (col == null || col == cc || col.transform.IsChildOf(transform)) continue;
                    Interactable cand = col.GetComponent<Interactable>() ?? col.GetComponentInParent<Interactable>();
                    if (cand == null) continue;
                    if (IsSightBlockedToInteractable(origin, col, cand)) continue;
                    if (sphereHitBuffer[i].distance < bestDist)
                    {
                        bestDist = sphereHitBuffer[i].distance;
                        target = cand;
                    }
                }
            }

            // Proximity cone fallback so low books on tables/crates detect cleanly when standing beside them
            if (target == null)
            {
                int nearbyCount = Physics.OverlapSphereNonAlloc(origin, interactRange, overlapBuffer, interactionMask, QueryTriggerInteraction.Ignore);
                float bestScore = float.MaxValue;
                for (int i = 0; i < nearbyCount; i++)
                {
                    Collider col = overlapBuffer[i];
                    if (col == null || col == cc || col.transform.IsChildOf(transform)) continue;
                    Interactable cand = col.GetComponent<Interactable>() ?? col.GetComponentInParent<Interactable>();
                    if (cand == null) continue;
                    Vector3 toCand = col.bounds.center - origin;
                    float dist = toCand.magnitude;
                    if (dist < 0.05f || dist > interactRange) continue;
                    float angle = Vector3.Angle(dir, toCand / dist);
                    if (angle > 60f) continue;
                    if (IsSightBlockedToInteractable(origin, col, cand)) continue;
                    float score = dist + angle * 0.02f;
                    if (score < bestScore)
                    {
                        bestScore = score;
                        target = cand;
                    }
                }
            }
        }

        if (target != null)
        {
            string raw = target.Prompt;
            if (!ReferenceEquals(raw, lastRawPrompt) && raw != lastRawPrompt)
            {
                lastRawPrompt = raw;
                cachedFormattedPrompt = "[E] " + raw;
            }
            gm.SetPrompt(cachedFormattedPrompt);
            if (Input.GetKeyDown(KeyCode.E))
                target.Interact(this);
        }
        else
        {
            gm.SetPrompt("");
        }
    }

    bool IsSightBlockedToInteractable(Vector3 origin, Collider col, Interactable cand)
    {
        if (!Physics.Linecast(origin, col.bounds.center, out RaycastHit blockHit, interactionMask, QueryTriggerInteraction.Ignore))
            return false;
        if (blockHit.collider == col || blockHit.collider == cc || blockHit.collider.transform.IsChildOf(transform))
            return false;
        Interactable hitOwner = blockHit.collider.GetComponent<Interactable>() ?? blockHit.collider.GetComponentInParent<Interactable>();
        return hitOwner != cand;
    }

    public void SetHidden(bool value, CabinetController cabinet = null)
    {
        hidden = value;
        currentCabinet = value ? cabinet : null;
    }

    public void Teleport(Vector3 position, float yaw)
    {
        if (cc == null) cc = GetComponent<CharacterController>();
        if (cc != null) cc.enabled = false;
        transform.SetPositionAndRotation(position, Quaternion.Euler(0f, yaw, 0f));
        pitch = 0f;
        verticalSpeed = 0f;
        if (playerCamera != null)
            playerCamera.transform.localRotation = Quaternion.identity;
        if (cc != null) cc.enabled = true;
    }

    public void CancelDeath()
    {
        if (deathRoutine != null)
        {
            StopCoroutine(deathRoutine);
            deathRoutine = null;
        }
        isDying = false;
        hidden = false;
        currentCabinet = null;
    }

    public void ResetForRun(Vector3 position, float yaw, float battery)
    {
        CancelDeath();
        crouching = false;
        sprinting = false;
        isExhausted = false;
        stepTimer = 0.15f;
        stamina = maxStamina;
        flashlightBattery = Mathf.Clamp(battery, 0f, maxFlashlightBattery);
        flashlightOn = flashlightBattery > 2f;
        if (cc != null)
        {
            cc.height = 1.8f;
            cc.center = new Vector3(0f, 0.9f, 0f);
        }
        Teleport(position, yaw);
    }

    public void TriggerDeath(Transform killer)
    {
        if (isDying) return;
        isDying = true;
        hidden = false;
        currentCabinet = null;
        deathRoutine = StartCoroutine(DeathSequence(killer));
    }

    IEnumerator DeathSequence(Transform killer)
    {
        float elapsed = 0f;
        Vector3 lookTarget = killer != null ? killer.position + Vector3.up * 1.55f : transform.position + transform.forward;
        while (elapsed < 1.35f)
        {
            elapsed += Time.deltaTime;
            if (playerCamera != null)
            {
                Vector3 dir = (lookTarget - playerCamera.transform.position).normalized;
                if (dir.sqrMagnitude > 0.001f)
                {
                    playerCamera.transform.rotation = Quaternion.Slerp(
                        playerCamera.transform.rotation,
                        Quaternion.LookRotation(dir),
                        Time.deltaTime * 16f);
                }
            }
            yield return null;
        }
        deathRoutine = null;
        GameManager.Instance?.GameOver();
    }
}
